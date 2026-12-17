# Phase 3F Implementation Requirements Handoff — Physical Passive SARH Seeker & Unified Chaff Obscuration

Date: 2026-12-17
Baseline: `5b0afa7` (`Docs/Reports/SARH_AND_CHAFF_CURRENT_STATE.md`)
Design Basis: [RADAR_SPECIF_01.md](../Reports/RADAR_SPECIF_01.md), [RADAR_SPECIF_02.md](../Reports/RADAR_SPECIF_02.md), [SARH_AND_CHAFF_CURRENT_STATE.md](../Reports/SARH_AND_CHAFF_CURRENT_STATE.md)

## 1. Purpose & Problem Statement

`SARH_AND_CHAFF_CURRENT_STATE.md` establishes three architectural gaps in the v1 RF/weapons pipeline that prevent physically faithful tandem SARH + chaff-obscuration simulation:

1. **No physical SARH seeker:** `BindOrdnanceToLauncherTrack` (`SimCore/SimWorld.Rf.cs`) copies the launcher radar's `TrackSlot` estimate directly in Barrier 5 (`QueryOrdnanceTrackEstimate`). There is no passive missile receiver, no illuminator beam-on-target requirement, no bistatic `tx -> target -> missile` link budget, no target-to-missile terrain/horizon LOS check, no seeker gimbal/antenna/Doppler gate, and no missile-side lock/coast lifecycle.
2. **Split, non-physical chaff model:** `SimWorld` models chaff solely as separate `RfTargetDescriptor` scatterers (`DefaultFrontEndConfig.ChaffInCellRcsM2 = 0.0`), while `SimCli/PkEngagement.cs` models chaff solely as an additive monostatic `ChaffInCellRcsM2` interference scalar. Neither emits `EventCode.ChaffDeployed`, and there is no dispenser/corridor model in `SimWorld`.
3. **Zero path attenuation/obscuration:** Neither chaff path attenuates an RF propagation leg. Obscuring `target -> missile` LOS has zero effect today, and obscuring `radar -> target` LOS only acts indirectly if the launcher radar drops its own track.

This handoff specifies the requirements to implement **first-principles passive SARH** and **unified physical chaff scattering + path extinction** inside `SimCore` while preserving zero-allocation ticks, strict RF bus causality (no cross-entity internal state reads), and deterministic replay hashing.

---

## 2. Core Architectural Principles (Non-Negotiable)

1. **Strict RF Bus Causality (No Spooky Action):** A SARH missile must **never** read the illuminator's internal `TrackSlot`, target ground-truth position, or launcher lock state directly. It may only consume:
   - emissions published on `rfBusEmissions` (carrying illuminator position, boresight/beam direction, power, antenna pattern, frequency/bandwidth, PRF/CW regime, and ECCM flags);
   - physical propagation geometry (`illuminator -> target` and `target -> missile`) through terrain, 4/3-Earth horizon, atmosphere, and chaff clouds;
   - optionally, its own inertial/midcourse datalink state if configured for midcourse-to-SARH handoff.
2. **Single Unified Chaff Physics (No Double Counting):** One `BallisticKind.Chaff` entity model must drive:
   - **Propagation path extinction** along any RF ray (`tx -> target` and `target -> rx`) that intersects an active cloud volume;
   - **Same-cell additive interference** (`ChaffInCellRcsM2` / bistatic equivalent) when clouds fall inside the target's range-Doppler-angle resolution cell;
   - **Resolved competing scatterer returns** (`RfTargetDescriptor`) *only* for clouds resolved outside the target's cell (never double-counting the same cloud energy as both same-cell interference and a resolved false target on the same dwell).
3. **Zero-Allocation Hot Path & Determinism:** All new per-ordnance SARH state, chaff extinction/cell scratch buffers, and dispenser state must be pre-allocated fixed-capacity SoA arrays or `stackalloc` spans (`0 B` / `0 Gen-0` per warmed `SimWorld.AdvanceSteps` tick), deterministic across `CopyTo` / `ComputeStateHash` / `CloneForScratch`, and covered by `#if SIM_INVARIANTS` finite/norm/bounds sweeps.

---

## 3. Requirement Area A — Physical Passive SARH Seeker

### A.1 Schema & Contracts (`SimCore/RfContracts.cs`, `SimCore/OrdnanceDefinition.cs`, `SimCore/SimDef.cs`, `SimCli/ConfigBaker.cs`, `Docs/ORDNANCE_SCHEMA.md`, `Docs/CONTRACTS.md`)

1. **Explicit Seeker Kind (`OrdnanceSeekerKind : byte`):**
   - `None = 0` (unguided)
   - `LauncherTrackDatalink = 1` (existing `BindOrdnanceToLauncherTrack` command/datalink handoff)
   - `ActiveRadar = 2` (existing onboard `SensorMountKind.Radar` via `SetOrdnanceActiveSeeker`)
   - `SemiActiveRadar = 3` (new passive bistatic SARH receiver)
2. **Passive SARH Seeker Definition (`SarhSeekerSpec` / `seeker:` block on `ordnance` YAML, or `SensorMountKind.SarhSeeker`):**
   - `RfReceiverSpec Receiver` (band, center frequency/agile passband, bandwidth, noise figure, `MinDetectableSignalW`, `Antenna` mainlobe gain / half-beamwidth / `SidelobeGainLin`, `AngleTracker`: `ConicalScan` or `Monopulse`, `EccmFlags`).
   - `double GimbalLimitRad` — maximum off-boresight look angle from missile `+X` body axis (`(0, pi/2]`).
   - `double DopplerGateHalfWidthMps` — bistatic radial-velocity tracking gate half-width around tracked target Doppler (rejects stationary/slow clutter and decelerating chaff outside the gate).
   - `double MinClosingSpeedMps` — optional minimum bistatic closing velocity / MLC notch floor.
   - `double CoastDurationS` and `double DropThresholdS` — seeker lock coast and drop timers when illumination or SNR drops below threshold.
   - `bool RequireContinuousIllumination` — when `true` (pure SARH), missile drops lock after `CoastDurationS` without valid bistatic return; when `false` with midcourse datalink, missile can fly midcourse on launcher datalink before terminal SARH acquisition (`handoff_range_m` / `t_go`).
   - `bool RequireRearReference` — optional real-world CW/HPRF SARH rear-reference check (requires `illuminator -> missile` direct sidelobe/rear-antenna reception within seeker dynamic range to establish Doppler zero-reference).
   - Strict validation in `ConfigBaker.Bake` (`Fields` + `ValidateYamlStructure` + `SimDef.Load` round-trip) and raw binary validation in `SimDef.Read*`.

### A.2 Bistatic Illumination & Target-to-Missile Link Budget (`SimCore/RfMath.cs`, `SimCore/RfCulling.cs`, `SimCore/FrontEndReceiver.cs`)

1. **Illuminator Eligibility (Barrier 1):**
   - Illuminator radar must be `PowerOn`, not `RadarOffline`/`AirframeDestroyed`, and emitting a compatible-band/frequency dwell on `rfBusEmissions` (`RfRadarMode.Stt`, `RfRadarMode.Ram`, or `RfPrfRegime.Cw` / `Hprf` illumination waveform).
   - Note: `WaveformEmitter` already supports `RfWaveformKind.ContinuousWave` and `RfWaveformKind.PulseDopplerHprf` (`SimCore/WaveformEmitter.cs`); verify CW continuous emission cadence in `ApertureScheduler` so an `Stt` + `Cw` illuminator publishes every RF tick (or maintains continuous illumination duty) without coasting a silent radar as "illuminating."
2. **Two-Leg Bistatic Culling & Link Budget (`EvaluateSarhSeeker` kernel, decoupled from `SimWorld`):**
   - **Leg 1 (`Illuminator -> Target`):**
     - Off-boresight angle from `emission.BeamWorldDir` to `targetPosM - txPosM` evaluated against `emission.Antenna` (`MainlobeGainLin` vs. `SidelobeGainLin` — so if the illuminator breaks lock or slews away, `txGainLin` collapses!).
     - 4/3-Earth RF horizon (`RfMath.ComputeRadioHorizonM`), `terrain.RaycastLos(txPosM, targetPosM)`, atmospheric loss $L_{\text{atm},1}$, and **Leg 1 chaff extinction** $L_{\text{chaff},1}$.
   - **Leg 2 (`Target -> Missile Seeker`):**
     - Check seeker gimbal limit (`angle(missileForward, targetPosM - missilePosM) <= GimbalLimitRad`) and seeker antenna pattern (`rxGainLin`).
     - 4/3-Earth RF horizon, `terrain.RaycastLos(targetPosM, missilePosM)`, atmospheric loss $L_{\text{atm},2}$, and **Leg 2 chaff extinction** $L_{\text{chaff},2}$.
   - **Bistatic Received Power:**
     - Call `RfMath.ComputeBistaticReceivedPowerW(txPowerW, txGainLin, rxGainLin, wavelengthM, bistaticRcsM2, txPosM, targetPosM, missilePosM, totalLossLin)` where `totalLossLin = systemLoss * L_atm1 * L_atm2 * L_chaff1 * L_chaff2`.
     - Compute bistatic radial velocity / Doppler shift:
       $$v_{r,\text{bistatic}} = (\vec{v}_{\text{tgt}} - \vec{v}_{\text{tx}})\cdot\hat{u}_{\text{tx}\to\text{tgt}} + (\vec{v}_{\text{tgt}} - \vec{v}_{\text{msl}})\cdot\hat{u}_{\text{msl}\to\text{tgt}}$$
       (accounting for ground-referenced clutter Doppler along Leg 2 for look-down MLC notch + sidelobe clutter).
     - Apply coherent processing gain, CA-CFAR desensitization (including bistatic in-cell chaff + in-band jammers arriving at the seeker antenna), Swerling $P_d$ draw (`SimRng`), and Cramér–Rao angle + Doppler sigmas (and conical-scan AM vs. monopulse/DRFM CCM via `CounterCountermeasureGate` if applicable).
3. **Seeker Track & Guidance Consumption (Barrier 5 & `OrdnanceDynamics`):**
   - Add fixed-capacity per-ordnance SARH runtime state (`SarhSeekerState`: `Locked`, `Coasting`, `Lost`, latched `IlluminatorHandle`, `CenterFrequencyHz`, `LastDetectTimeS`, seeker `TrackSlot` / `OrdnanceTrackEstimate`, seeker angle/rate estimate).
   - Note on angle-only CW SARH: CW illumination has **no range measurement** (`MeasurementMask.Azimuth | MeasurementMask.Elevation | MeasurementMask.Doppler`), whereas PN/APN in `OrdnanceDynamics.StepGuided` uses LOS rate $\vec{\omega}_{\text{LOS}}$ and closing speed (`t_go`). Ensure SARH seeker track either:
     - updates `TrackSlot` via `VelocityAngleOnly` + range-free PN LOS-rate/closing-velocity estimation (when CW/HPRF), or
     - uses bistatic range + Doppler + angle when pulsed MPRF/LPRF illumination is used,
     - and explicitly sets `ordnanceTracks[w].Valid = false` (or `SarhLostLock`) once `CoastDurationS` expires so `StepGuided` stops steering rather than coasting indefinitely on a stale launcher track!

---

## 4. Requirement Area B — Unified Physical Chaff Obscuration & Scattering

### B.1 Physical Chaff Cloud Volume & Dispenser Model (`SimCore/BallisticDefinition.cs`, `SimCore/BallisticDynamics.cs`, `SimCore/SimWorld.Soa.cs`)

1. **Volumetric Bloom & Extinction Parameters on `BallisticDefinition` (optional `chaff_obscuration:` block, backward-compatible with existing `configs/`):**
   - `double InitialRadiusM`, `double MaxCloudRadiusM` (blooming from `InitialRadiusM` to `MaxCloudRadiusM` over `bloom_time_s`, e.g., 1 m $\to$ 15–30 m).
   - `double ExtinctionCrossSectionM2PerKg` or `double PeakOpticalDepth` / `BandExtinctionScale` (frequency-dependent dipole resonance: half-wave dipole attenuation peaks near designed RF band and drops off out-of-band).
   - `double DopplerSpreadMps` — internal dipole velocity dispersion (broadens chaff Doppler spectrum around cloud bulk velocity).
2. **World Dispenser & Causal Event:**
   - Add a deterministic `DispenseChaff` / `CountermeasureCommand` hook on `SimWorld` (spawning configurable burst/corridor clouds with ejection velocity relative to parent platform, inheriting parent velocity + ejection impulse, and emitting `EventCode.ChaffDeployed` in Phase 6).

### B.2 Ray-Cloud Extinction Kernel (Both Legs) (`SimCore/RfMath.cs`, `SimCore/RfCulling.cs`)

1. **Pure Span Kernel (`ComputeChaffPathAttenuationLin`):**
   - Given ray segment $A \to B$, carrier frequency $f$, and active chaff clouds `ReadOnlySpan<ChaffCloudDescriptor>`:
   - Perform fast AABB / bounding-sphere segment intersection against each active cloud $(C_i, r_i(t))$ (zero heap allocations).
   - For each intersected cloud, compute chord length $L_{\text{chord}} = 2\sqrt{\max(0, r_i^2 - d_\perp^2)}$ inside the sphere, effective density $\propto \text{Intensity}_i / r_i^3$, and band-weighted optical depth contribution $\Delta \tau_i$.
   - Return linear attenuation factor $L_{\text{chaff}} = \exp\left(\min(\tau_{\max}, \sum_i \Delta \tau_i)\right) \ge 1.0$.
2. **Leg Application:**
   - **Monostatic radar (`FilterTargets` / `EvaluateRadarTargets`):** apply $L_{\text{chaff}}(\text{radar} \to \text{target})^2$ to the 2-way path loss.
   - **SARH (`EvaluateSarhSeeker`):** apply $L_{\text{chaff},1}(\text{illuminator} \to \text{target})$ to Leg 1 and $L_{\text{chaff},2}(\text{target} \to \text{missile})$ to Leg 2 independently.
   - **1-way RWR/ESM / Jammer (`FilterEmissions`):** apply $L_{\text{chaff}}(\text{tx} \to \text{rx})$ along the 1-way link (optional/consistent when a dense chaff corridor sits directly on the LOS).

### B.3 Non-Double-Counted Cell Interference vs. Resolved Scatterer (`SimCore/SimWorld.Rf.cs`, `SimCore/FrontEndReceiver.cs`, `SimCli/PkEngagement.cs`)

1. **Resolution-Cell Partitioning per Receiver Dwell:**
   - For each active chaff cloud and each non-chaff target on a given radar/SARH dwell:
     - Determine if the cloud lies inside the target's **angle + range + Doppler resolution cell** ($\Delta \theta \le \theta_{3\text{dB}}$, $\Delta R \le c/(2B)$ for range-gated waveforms, and $|\Delta f_d| \le \Delta f_{\text{cell}} + \Delta f_{\text{spread}}$ for coherent Doppler waveforms).
     - **If in-cell with a target:** aggregate its effective RCS (`PeakRcsM2 * Intensity * bandResonance`) into that target's per-target `inCellChaffRcsM2` (passed to `FrontEndReceiver` instead of the single world-wide `DefaultFrontEndConfig.ChaffInCellRcsM2 = 0.0`!), lowering target SINR / $P_d$ and inflating Cramér–Rao noise.
     - **If resolved outside all targets' cells:** keep it as an independent `RfTargetDescriptor` competing scatterer (can create false detections/tracks and seduce GNN).
     - **Strict invariant:** A single chaff cloud must **never** be counted as both in-cell interference and a resolved competing scatterer for the same target on the same dwell.
2. **Pk Harness Alignment (`SimCli/PkEngagement.cs`):**
   - Route `PkEngagement` through the same unified chaff cell/extinction helpers in `SimCore` (keeping `monte-carlo-pk` fast and zero-alloc) so Pk results and `SimWorld` engagements obey identical physics.

---

## 5. Recommended Vertical Implementation Slices

Following Skydwell's vertical slice discipline (each slice contract-locked in `Docs/CONTRACTS.md`, verified with `dotnet format`, `Release`, `SimInvariants=true`, `verify-configs`, and independently reviewed in Moldarium):

1. **Slice 3F-1 — Unified Chaff Extinction & In-Cell Partitioning Kernel + `SimWorld` Wiring:**
   - Add `ChaffCloudDescriptor`, `ComputeChaffPathAttenuationLin`, per-target `inCellChaffRcsM2` partitioning (no double counting), optional `chaff_obscuration:` schema fields (zero change to existing `configs/`), `DispenseChaff` + `EventCode.ChaffDeployed`, and `PkEngagement` alignment.
   - Tests: ray-cloud chord extinction (in-band vs. out-of-band), two-way $L_{\text{chaff}}^2$ monostatic attenuation, in-cell SINR masking vs. resolved false-track non-double-counting, `0 B` / `0 Gen-0` warmed tick gate.
2. **Slice 3F-2 — Passive SARH Seeker Kernel (`SarhSeekerKernel`) & Schema:**
   - Add `OrdnanceSeekerKind`, `SarhSeekerSpec` (`seeker:` YAML block), strict `ConfigBaker`/`SimDef` validation, and pure span-based `EvaluateSarhSeeker` (illuminator beam-on-target check, Leg 1 & Leg 2 LOS/horizon/atmosphere/chaff extinction, bistatic `ComputeBistaticReceivedPowerW`, bistatic Doppler gate + MLC clutter, Swerling $P_d$, Cramér–Rao noise, and seeker lock/coast/drop lifecycle).
   - Tests: analytical bistatic link budget parity, illuminator power-off / slew-off lock loss, Leg 1 chaff obscuration breaking lock, Leg 2 chaff obscuration breaking lock independently, Doppler-gate chaff rejection, `0 B` / `0 Gen-0` gate.
3. **Slice 3F-3 — `SimWorld` SARH Integration, Snapshot/Hash, & Tandem Closed-Loop Scenarios:**
   - Wire `SarhSeekerState` SoA arrays into `SimWorld.Rf.cs` / `SimWorld.Soa.cs` (init, clear, `CopyTo`, `ComputeStateHash`, `CloneForScratch`, `#if SIM_INVARIANTS`), Barrier 5 SARH seeker update, and `StepGuided` lock-loss behavior.
   - Tests: closed-loop Cold War MPRF/CW fighter + SARH missile intercept vs. target dispensing chaff (verifying both: (a) radar $\to$ target chaff screen breaks lock, and (b) target $\to$ missile chaff screen breaks lock even when launcher radar still has clear LOS to target), snapshot/resume bit-exact `ComputeStateHash`, and `0 B` / `0 Gen-0` warmed combat tick gate.

---

## 6. Acceptance Gates for Closure

1. **Tandem Question Answered by Physics:** Automated closed-loop `SimWorld` tests demonstrate independently that:
   - Obscuring **only** `illuminator -> target` with chaff breaks SARH lock and causes missile miss;
   - Obscuring **only** `target -> missile` with chaff breaks SARH lock and causes missile miss *even while the launcher radar maintains a firm monostatic track*;
   - Clear LOS on both legs with non-obscuring off-axis chaff succeeds (or competes via Doppler-gated / GNN physics).
2. **No Double Counting:** Unit + world tests verify a cloud in-cell contributes to `inCellChaffRcsM2` *or* resolved `RfTargetDescriptor`, never both on the same dwell.
3. **Determinism & Performance:** `CopyTo` + resume produces bit-identical `ComputeStateHash`; warmed combat ticks allocate `0 B` / `0 Gen-0`; `WorldBenchmark` stays within budget.
4. **Full Suite & Config Compatibility:** `dotnet format --verify-no-changes`, `dotnet build -c Release`, `dotnet test -c Release --no-build`, `dotnet test -c Release -p:SimInvariants=true`, `verify-configs configs/`, and `verify-configs configs/reference/` (plus a new illustrative Cold War SARH missile config in `configs/reference/cold-war/`) all pass.

---

## 7. Addendum — Emitted Boresight Fidelity for Mechanical STT/SAM Dwells

Adds Requirement Area C to the Phase 3F scope and amends Area A.2 Leg 1. This is required scope. It incorporates only item 1 of the follow-up review note; turnaround bar-elevation snapping (item 2) is intentionally not in scope because it is a negligible/realistic abstraction at current bar spacing and slew rates.

### C.1 STT / SAM dwells must emit the dish's actual boresight, not the target `worldDir`

**Defect at baseline `5b0afa7`.** In `SimCore/ApertureScheduler.cs`, `StepMsa` computes `worldDir` from the exact target position (`ComputeLocalAngles`, lines 137 and 176), slews `state.AzimuthLocalRad` / `state.ElevationLocalRad` toward the target at `MechanicalSlewRateRadps`, then gates dwell emission on `angErr <= config.Antenna.HalfBeamwidthRad`. When that gate passes, lines 158 and 188 pass `worldDir` as `BeamDirectionWorld` into `EmitDwell`. `WaveformEmitter.Emit` copies it to `RfEmission.BeamDirection` (`SimCore/WaveformEmitter.cs:108`). A dish that is still lagging the target therefore publishes its beam as exactly on the target. The same function already performs the correct conversion for mechanical raster at `SimCore/ApertureScheduler.cs:233-234`.

**Required behavior:**

1. In the MSA STT/ACM/RAM branch (`ApertureScheduler.cs:132-161`) and the MSA SAM branch (`ApertureScheduler.cs:166-195`), after the slew update compute:
   ```csharp
   Vec3d beamWorld = FrameRotation.Rotate(
       platformBodyToWorld,
       LocalAnglesToUnitVec(state.AzimuthLocalRad, state.ElevationLocalRad));
   ```
   and pass `beamWorld` to `EmitDwell` as `BeamDirectionWorld`. Continue passing the actual `state.AzimuthLocalRad` / `state.ElevationLocalRad` as the reported angles.
2. Do not alter slew rates, the `angErr <= HalfBeamwidthRad` gate, accumulator/cadence, dwell budget, selected mode, dwell duration, or allocated gain/TR fraction. A dwell is still not emitted when the target is outside the dish's half-beamwidth. The change is pointing truth only.
3. Electronic steering (`StepEsa`) must keep using the commanded electronic beam direction (`worldDir` for scheduled track requests); an ideal ESA beam has no mechanical lag and must not be replaced by a slewed dish vector. Mechanical raster stays as already implemented.
4. RF bus contract: `ScheduledDwell.BeamDirectionWorld` → `RfEmission.BeamDirection` is the centre of the actual transmitted beam in world coordinates. It is not the target LOS, not a receiver boresight, and not the target-to-missile direction. `RfEmission.PositionM` remains the transmitting platform position.

### C.2 Who consumes the emitted boresight — SARH receiver considerations

The corrected `BeamDirection` is the illuminator's transmitted pointing. A SARH missile can carry multiple receive apertures and need not have any aperture co-boresighted with the illuminator. Every receive path must compute its own geometry; do not collapse them into one "receiver" assumption:

- **Main passive SARH seeker channel(s)** — gimballed dish or body-mounted/strapdown, conical-scan or monopulse sum/difference channels, CW/HPRF/pulsed waveforms: use the illuminator's actual emission (position, `BeamDirection`, `Antenna`) for the transmitter-to-target illumination geometry. Use the missile seeker's own mounting, body attitude, gimbal state, and receive pattern for collecting the target-scattered return. Never use the illuminator's mechanical `AzimuthLocalRad` / `ElevationLocalRad` as seeker angles, and never assume the seeker boresight equals the illuminator boresight.
- **Rear/sidelobe reference, guard, or auxiliary channels** — optional `RequireRearReference`, sidelobe blanking/cancellation, or an ESM receiver on the missile: model each as an independent receiver on the missile with its own position, orientation, and pattern. For the direct illuminator-to-missile reference/leakage path, evaluate transmitter gain from the actual emitted `BeamDirection` and `Antenna`; do not substitute target LOS or the main seeker's look direction.
- **Target or third-party RWR/ESM:** likewise receives the actual beam geometry. At baseline, RWR interception uses the receiver antenna gain toward the emitter and `ErpW` only (`FrontEndReceiver.cs:691-697`) and does not apply the transmitter pattern. This addendum corrects the published descriptor, not RWR detection logic. Any future pattern-aware RWR/ESM or SARH consumer must read `RfEmission.BeamDirection` and `RfEmission.Antenna` rather than recomputing an on-target beam from positions.
- **One-way versus two-way accounting:** the dish lag reduces the illuminator's transmit gain toward whatever is illuminated or listening. A monostatic radar uses the same dish on transmit and receive, hence up to roughly twice the one-way dB loss. A SARH missile's main receive path does not pass the target-scattered return back through the illuminator dish: only Leg 1 carries the illuminator pointing roll-off; the seeker's own receive roll-off belongs to Leg 2. Do not copy a "6 dB two-way" penalty onto Leg 2 or into every SARH receiver.

### C.3 Pointing-loss caveat under the current antenna pattern

At baseline `RfAntennaPattern` contains only peak `MainlobeGainLin`, `HalfBeamwidthRad`, and absolute `SidelobeGainLin`; `FrontEndReceiver`/`RfCulling` make a binary mainlobe/sidelobe selection and apply a scan-loss taper only for ESA (`FrontEndReceiver.cs:236-239,306-310`). The boresight correction therefore restores the true off-axis angle and the RF-bus descriptor, but by itself does **not** create the gradual ~3 dB one-way / ~6 dB two-way intra-mainlobe pointing loss quoted in the review note: an MSA target with `angErr <= HalfBeamwidthRad` is still inside the flat modeled mainlobe. The required minimum for this addendum is the truthful boresight and its use by the geometry in C.2; implementation and tests must not claim a gain gradient the model does not implement. If the job also wants that gradient, it needs a single shared one-way off-axis gain roll-off (peak on boresight, half power at `HalfBeamwidthRad`, floor at the declared sidelobe/clamp) applied consistently to MSA transmit/receive and to SARH/reference/RWR transmitter-gain evaluations — not a second ad hoc loss inside one receiver.

### C.4 Verification requirements

1. **Scheduler unit tests for both MSA branches:** for a lagging high-G/crossing-style request where `0 < angErr <= HalfBeamwidthRad`, assert the emitted `ScheduledDwell.BeamDirectionWorld` equals `FrameRotation.Rotate(platformBodyToWorld, LocalAnglesToUnitVec(state.AzimuthLocalRad, state.ElevationLocalRad))` (unit length, finite), differs from the exact target LOS by the measured `angErr`, and includes body rotation correctly. Cover `RfRadarMode.Stt`/`Acm`/`Ram` and `RfRadarMode.Sam`.
2. **Converged case:** once dish slew catches the target, emitted beam matches target LOS within tolerance, so ordinary steady tracking is unchanged.
3. **Gate boundary:** when `angErr > HalfBeamwidthRad`, no STT/SAM dwell is emitted (existing hard drop remains); no stale or target-pointed beam is published on that tick.
4. **Bus contract:** `RfEmission.BeamDirection` equals the emitted dwell's actual boresight for the tick, including on a rotating-shooter geometry where body-frame dish angles and world beam differ.
5. **ESA regression:** ESA scheduled STT/SAM dwells still emit the commanded electronic beam direction; ESA scan loss and mechanical raster are unchanged.
6. **Receiver geometry tests in Slice 3F-2:** exercise a main seeker and a separately oriented rear/reference receiver; show that Leg 1 / direct reference transmitter geometry uses the actual illuminator emission boresight, each receiver uses its own aperture pose/pattern, and illuminator dish lag is not double-counted on Leg 2.
7. All existing closure gates in Section 6 remain in force, including `0 B` / `0 Gen-0` warmed ticks, deterministic replay, and independent review.
