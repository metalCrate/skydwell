# SARH and chaff — current implementation state

> **Historical baseline snapshot (pre-Phase 3F).** This note records the implementation at `5b0afa7` / `d0da3a5`, before the Phase 3F work. It is superseded for current behavior by the merged Phase 3F implementation and [PHASE_3F_SARH_AND_CHAFF_OBSCURATION.md](../Handoffs/PHASE_3F_SARH_AND_CHAFF_OBSCURATION.md), `Docs/CONTRACTS.md` and `Docs/ORDNANCE_SCHEMA.md`. Keep this text as the design-baseline evidence; do not cite its gaps as current.

Date: 2026-12-17
Repository state: `d0da3a5` (local `main`, 16 commits ahead of `origin/main`)
Audience: lead design agent for the tandem SARH + chaff-obscuration work

This is a description of what the simulator actually does today, not a design proposal. Line references are to the files at the state above.

## 1. Bottom line

- **There is no physical SARH implementation today.** There is a generic guided-ordnance autopilot that can consume a `OrdnanceTrackEstimate` from either (a) a bound launcher radar track, or (b) an active radar mounted on the missile. Path (a) is the only launcher-track/SARH-like path; it receives the launcher's already-formed track estimate and does not model a passive receiver, illumination geometry, or a target-to-missile leg. No ordnance YAML has a SARH seeker type.
- **Chaff exists in two separate, non-overlapping forms:** (a) the world path injects each active chaff cloud into every radar's two-way target list as an independent passive scatterer that can be detected and tracked; (b) the receiver/Pk path accepts a scalar `ChaffInCellRcsM2` additive interference term for an aircraft target. `SimWorld` always uses (a) and hardcodes the scalar to `0.0`; the Monte Carlo Pk harness uses (b) only, with chaff clouds simulated inside the harness rather than as world entities.
- **Neither path makes chaff attenuate or block a propagation path.** The only chaff effects are extra competing scatterer returns (world) or extra same-cell interference at the monostatic radar receiver (Pk/kernel scalar). There is no radar-to-target chaff extinction/attenuation, and no target-to-missile path of any kind. The tandem question ("is obscuring radar→target LOS enough, or must target→missile LOS also be obscured?") cannot be represented by the current code without new path/seeker modelling.

## 2. How SARH is represented now

### 2.1 Guided ordnance is generic; there is no seeker-kind field

`OrdnanceDefinition` contains an optional generic `OrdnanceGuidanceDefinition` (autopilot limits, PN/APN gains, fin/TVC parameters, midcourse/terminal guidance rates, hand-off cone). It has no SARH/ARH/IR seeker type, no passive receiver definition, and no illumination requirement. `OrdnanceDynamics.StepGuided` is the same controller regardless of how the track estimate was obtained.

Runtime wiring lives in `SimWorld` as four per-entity arrays (`SimCore/SimWorld.Rf.cs:50-53`, allocated at `:100-103`, cleared at `:1039-1042`, copied for scratch at `:1060-1063`, and included in the RF hash at `:1159-1162`):

| Field | Meaning |
| --- | --- |
| `ordnanceTrackOwners[w]` | Launcher handle bound to ordnance slot `w` |
| `ordnanceTrackIds[w]` | Launcher radar `TrackId` to follow |
| `ordnanceUseActiveSeeker[w]` | `false` = launcher-track handoff; `true` = own active radar |
| `ordnanceSeekerTrackIds[w]` | Optional explicit track ID when using the active onboard seeker |

### 2.2 The launcher-track path (current SARH stand-in)

`SimWorld.BindOrdnanceToLauncherTrack(ordnance, launcher, trackId)` (`SimCore/SimWorld.Rf.cs:202-223`) only validates that:

- `ordnance` is a live guided ordnance;
- `launcher` is a live entity with a mounted radar; and
- `trackId != 0`.

It stores the launcher handle and track ID. It does **not** require the launcher radar to be transmitting, does not allocate a seeker, and does not inspect geometry. Binding is independent of `SetOrdnanceActiveSeeker`; with the active flag left `false` (the default), the launcher binding is used.

Every sensor tick, Barrier 5 (`SimCore/SimWorld.Rf.cs:811-867`) updates each guided ordnance as follows:

1. `activeSeeker = ordnanceUseActiveSeeker[w]` (`:820`).
2. If not active, `sourceOwner = ordnanceTrackOwners[w]` (`:821-823`).
3. If the source entity is dead/missing, has no radar, or `IsRadarDisabled(sourceOwner.Index)` is true, `ordnanceTracks[w]` is set to `default` (`:824-828`). `IsRadarDisabled` (`:432-434`) is only about airframe subsystem kills (`RadarOffline` or `AirframeDestroyed`) on an airframe; a silent `PowerOn=false` radar is not "disabled" by that predicate.
4. `trackId = ordnanceTrackIds[w]` (`:852`).
5. The estimate is copied from the launcher radar's track buffer using `TrackerAndFusion.QueryOrdnanceTrackEstimate(launcherTracks, trackId, simTimeS, launcherTrackerConfig)` (`:862-866`).

`QueryOrdnanceTrackEstimate` (`SimCore/TrackerAndFusion.cs:203-270`) returns a value only when:

- the requested `TrackId` exists in the launcher's fixed `16`-slot track buffer and its state is `Firm` or `Coasting` (`:229-232`);
- the query time is not earlier than `LastUpdateTimeS` (`:242-246`); and
- `queryTimeS - LastDetectionTimeS < DropThresholdS` (`:248-251`).

Otherwise it returns `default` (`Valid == false`). Between detections it extrapolates position/velocity/acceleration with bounded exponential acceleration decay (`:253-267`).

Consequences of this implementation:

- The missile sees exactly what the launcher's tracker sees. If the launcher track is on chaff (because GNN associated that track with a chaff detection) or on another object, the bound missile follows that estimate.
- The bound `trackId` does not automatically retarget. Once its track is dropped, the reference is invalid; there is no reacquisition or hand-off to another track without rebinding.
- Turning the launcher radar's transmitter off does not immediately invalidate an existing firm track: the launcher tracker coasts until `CoastThresholdS`/`DropThresholdS`, and Barrier 5 keeps querying it. Despawning the launcher or killing its radar invalidates `ordnanceTracks[w]` immediately on the next Barrier 5 pass.
- There is no illumination cone, transmit-power requirement, missile-to-launcher datalink geometry, target-to-missile reflection geometry, passive antenna gain, receiver sensitivity, Doppler gate, or seeker SNR.
- `SetOrdnanceTrack` (`SimCore/SimWorld.Soa.cs:316-334`) is also available as a public direct estimate injection hook for guided ordnance; it bypasses sensors entirely and is not specific to SARH.

### 2.3 The active onboard seeker path (what "ARH" uses)

`SetOrdnanceActiveSeeker(ordnance, active, seekerTrackId = 0)` (`SimCore/SimWorld.Rf.cs:225-241`) requires an onboard `Radar` sensor mount on the missile when `active == true`. It sets `ordnanceUseActiveSeeker[w]` and the optional track ID.

In Barrier 5 (`:820-866`), when active is true:

- `sourceOwner` is the ordnance itself, using its own mounted radar and its own track buffer;
- explicit `seekerTrackId` wins if nonzero; otherwise the missile radar command's `DesignatedTrackId` is used; otherwise the first `Firm` track in slot order is chosen;
- the estimate is again produced only through `TrackerAndFusion.QueryOrdnanceTrackEstimate` on the missile's own tracks.

An ordnance with an onboard radar is treated like any other radar in Barrier 1 (`SimCore/SimWorld.Rf.cs:446-559`): it must be commanded `PowerOn` and runs `ApertureScheduler.Step` + `WaveformEmitter.Emit`, then normal radar culling/reception/CCM/tracking. So ARH today is a full active radar seeker mounted on the missile (transmit + receive + track), not a lightweight terminal seeker model. The modern reference ARH config uses this path (`configs/reference/modern/arh-missile.yaml`, `arh-seeker.yaml`).

### 2.4 How guidance consumes the estimate

Tick order (`SimCore/SimWorld.cs:244-252`) is:

1. `StepAtmosphereAndKinematics()` — moves airframes, ordnance, and chaff.
2. `ResolveFuzesAndLethality()`.
3. `PublishSignalBuses()` — radar and EW emissions.
4. `StepSensorsAndTrackers()` — RWR/EW, radar detection/tracking, and Barrier 5 ordnance-track update.
5. `FlushLifecycleAndLog()`.

Guided ordnance kinematics (`SimCore/SimWorld.Soa.cs:404-412`) call `OrdnanceDynamics.StepGuided(..., in ordnanceTracks[i], timeS, Dt, ...)`. Because kinematics runs before sensors, the missile consumes the `ordnanceTracks[i]` estimate stored at the end of the previous sensor update (one-tick causal delay).

Inside `StepGuided` (`SimCore/OrdnanceDynamics.cs:101-...`):

- If `track.Valid`, it computes line-of-sight, range, relative velocity, closing speed, and `t_go = range / closingSpeed` when closing (`:138-151`).
- Guidance updates at `terminal_hz` when `t_go < 2 s`, otherwise `midcourse_hz`; between updates it holds the previous rate commands (`:153-166`).
- If the track is invalid or range is effectively zero at an update, it sets commanded pitch/yaw rates to zero (`:168-172`). There is no separate "SARH lost lock" state, no immediate zeroing between scheduled updates, and no terminal fuze logic tied to seeker lock. The missile continues to fly under thrust/aerodynamics with zero commanded steering.
- With a valid track it performs HOBS turn-in below `handoff_cone_rad` with a latch (`:175-195`), then PN/APN with gravity compensation and target-acceleration term (`:196-232`). If the track becomes valid again later, the same generic controller resumes from the stored guidance state.

Tests exercising this area: `SimTests/MultiBodyRfCombatTests.cs:405` (`ClosedLoopMissileInterceptsTargetViaTrackerSnapshotParityAndZeroAlloc`, binds a launched missile to a launcher radar firm track and expects intercept), `:601` (`DespawnedLauncherInvalidatesTrackAndTerrainAffectsStateHash`), and `:768` (`ActiveOnboardSeekerTracksTargetWithoutLauncherBinding`).

## 3. How chaff works now

### 3.1 Two distinct chaff mechanisms

| | World path (`SimWorld`) | Same-cell scalar path (`FrontEndReceiver` / Pk harness) |
| --- | --- | --- |
| Where active | `SimCore/SimWorld.Rf.cs` | `SimCore/FrontEndReceiver.cs:407-423`; driven by `SimCli/PkEngagement.cs` |
| Chaff representation | One `SimEntityKind.Ballistic` entity per cloud with `BallisticKind.Chaff` | No entities in `PkEngagement`; a private array of `BallisticState` clouds inside the harness |
| Effect on radar | Each active cloud becomes an extra `RfTargetDescriptor` in the two-way target list and can yield its own detections/tracks | A scalar RCS (`ChaffInCellRcsM2`) added as interference power to each aircraft target's SINR |
| Can create detections by itself | Yes — a cloud is a target scatterer with its own RCS | No — it only reduces SINR/`Pd` of the aircraft return; no chaff detection is produced |
| Active in `SimWorld`? | Yes, canonical path | No; `DefaultFrontEndConfig.ChaffInCellRcsM2 = 0.0` at `SimCore/SimWorld.Rf.cs:12-24` |
| Double counting | Avoided in world because scalar is zero | Pk harness passes scalar and does not put chaff into `targetPool` |

### 3.2 Shared 3-DOF chaff cloud model (used by both)

A chaff cloud is an ordinary ballistic/decoy entity/assets:

- Asset definition: `role: ballistic`, `kind: chaff`, required `decoy:` block (`bloom_time_s`, `bloom_area_multiplier`, `burn_time_s`, `peak_intensity`), drag curve `cd_curve`, and optional positive `peak_rcs_m2`. `BallisticDefinition` validates these (`SimCore/BallisticDefinition.cs:62-142`; RCS attachment `:50-60`).
- `SpawnBallistic` (`SimCore/SimWorld.Soa.cs:242-291`) creates a world entity from an initial `BallisticState`. The world does not automatically dispense chaff from an aircraft; callers/tests spawn clouds explicitly. `EventCode.ChaffDeployed` exists in the enum (`SimCore/Contracts.cs:57`) but is not emitted anywhere in the current implementation.
- Motion (`BallisticDynamics.Step`, `SimCore/BallisticDynamics.cs:47-79`): 3-DOF point mass; air-relative quadratic drag with analytical step, wind, gravity; reference area `π(caliber/2)^2` grows linearly toward `bloom_area_multiplier` over `bloom_time_s` (`BallisticDefinition.EvaluateAreaM2`, `:184-198`).
- State (`BallisticState`): position, velocity, flight time, `Active`, `Intensity`. For decoys, `Active = flight_time < burn_time_s`; `Intensity = peak_intensity * (0.2 + 0.8 * min(1, flight_time/bloom_time_s))` until burnout, then `0` (`SimCore/BallisticDefinition.cs:200-229`). `SpawnBallistic` recomputes `Active`/`Intensity` from the definition.
- Important distinction: `bloom_area_multiplier` scales the aerodynamic drag area used by `BallisticDynamics`; it does **not** multiply the RCS. RCS bloom is the separate `Intensity` ramp from `0.2*PeakIntensity` to `PeakIntensity`.
- Typical fixture/reference values: `mass 0.2 kg`, `caliber 0.05 m`, `Cd 1.2`, `bloom_time 0.1 s` in world tests (Pk harness uses `0.02 s` and `10 ms` release fine-steps), `bloom_area_multiplier 15`, `burn_time 10 s`, `peak_rcs_m2 30 m²`, `dispersion 0`. The Pk harness also uses 1.0 peak intensity.

### 3.3 World path — chaff as separate passive scatterers

`SimWorld.BuildRadarTargetDescriptors` (`SimCore/SimWorld.Rf.cs:870-958`) builds the two-way target list for **each emitting radar** (airframe radar or active ordnance radar):

- For every occupied `Ballistic` slot whose definition is `Chaff` with `bs.Active`, `PeakRcsM2` present, and `bs.Intensity > 0`, a target descriptor is added (`:922-938`) with:
  - `PositionM = bs.PositionM`, `VelocityMps = bs.VelocityMps`;
  - `RcsProfile` with all three aspects equal to `PeakRcsM2 * bs.Intensity` (isotropic aspect profile; normal `RfMath.QueryRcsM2` band resonance multiplier still applies, and `RfCulling` applies the radar's frequency/band overlap test);
  - `PhysicalLengthM = caliber_m` (0.05 m), `SwerlingCase = 1`, identity orientation, `Target = chaff handle`.
- Other ballistic non-chaff objects with an `Rcs` profile use the ordinary path; chaff without `peak_rcs_m2` contributes no descriptor.

Then the normal radar pipeline runs for that dwell (`SimCore/SimWorld.Rf.cs:682-808`):

1. `RfCulling.FilterTargetsPrevalidated` filters all targets (aircraft, ordnance with RCS, chaff) through band overlap, range/horizon/MDS with atmospheric loss, aperture/sidelobe gain, and terrain LOS raycast (`SimCore/RfCulling.cs:328-...`). In the world this is done per surviving target, so each cloud is culled individually by its own range, RCS, aspect, and beam position.
2. `FrontEndReceiver.EvaluateRadarTargetsPrevalidated` evaluates each surviving target separately with skin-return power, clutter/MLC, blind speeds/eclipsing, additive jamming, and the scalar `ChaffInCellRcsM2`. In `SimWorld` that scalar is always `0.0`. Each target gets its own Swerling draw and detection; chaff can be detected even when the aircraft is not, and vice versa.
3. `CounterCountermeasureGate.Evaluate` applies generic SLB/SLC/LeadingEdge/RangeDopplerConsistency/angle/scalar deception rules. It has **no chaff-specific classifier or filter**; a chaff detection is just a detection whose `Target` is the chaff handle.
4. `TrackerAndFusion.Step` associates all accepted detections by Mahalanobis gate + deterministic GNN, updates existing tracks, initiates new M-of-N tracks, and coasts/drops tracks. A chaff detection may (a) be associated to an existing track (if it is the closest gated detection), (b) initiate or maintain a separate track on the chaff cloud, or (c) both aircraft and chaff may be tracked simultaneously. The world test `DespawnedLauncherInvalidatesTrackAndTerrainAffectsStateHash` (`SimTests/MultiBodyRfCombatTests.cs:601-638`) explicitly verifies that an active chaff cloud appears as a separate radar scatterer track.

What the world path does **not** do:

- It never sets `FrontEndConfig.ChaffInCellRcsM2` nonzero. There is no public world API to feed a same-cell chaff scalar; the private static default is used in Barrier 4.
- It does not aggregate several clouds into one bin, compute a chaff-to-target RCS ratio, or apply a CFAR masking term to the aircraft return. Multiple clouds are simply multiple target descriptors.
- It does not occlude/attenuate the radar→target path. The only LOS test is `terrain.RaycastLos(radarPosM, target.PositionM)`; chaff positions are not consulted by `RfCulling`, `FrontEndReceiver`, or the terrain service.
- It does not emit a `PassiveReturn` `RfEmission`: `RfWaveformKind.PassiveReturn` is a reserved enum value (10), `WaveformEmitter.ValidateWaveform` rejects it (`SimCore/WaveformEmitter.cs:165-175`), and no world code creates one. The `FilterEmissions` role filter accepts `PassiveReturn` on `TwoWayRadar` and `RfCullingTests` manually feeds one, but the actual canonical world chaff path is the target-descriptor path described above. RWR/ESM therefore never receives chaff returns today.
- Chaff has no dispenser/corridor deployment, no cloud-cloud interaction, no multi-cloud bulk RCS interference, no angular masking, no Doppler-spread distribution relative to a parent, and no chaff-specific track-rejection logic.

### 3.4 Scalar same-cell chaff path — kernels and Pk harness only

`FrontEndConfig.ChaffInCellRcsM2` (`SimCore/FrontEndReceiver.cs:19`) is validated nonnegative/finite (`:871`). Inside `EvaluateRadarTargetsCore`, for each surviving target at range `R` with target path `totalLoss` (`SimCore/FrontEndReceiver.cs:407-424`):

```text
chaffPowerW = ComputeTwoWayReceivedPowerW(
    radarTx.PeakPowerW,
    radarTx.MainlobeGainLin * esaScanGainScale,
    radarRx.MainlobeGainLin * esaScanGainScale,
    wavelength,
    ChaffInCellRcsM2,
    R,
    totalLoss) * processingGain

signalProcessedW = skinPowerW * processingGain
interferenceW    = thermalNoiseW + totalJamNoiseW + clutterPowerW + chaffPowerW
sinrLin          = signalProcessedW / (cfarLossLin * interferenceW)
```

So in this path chaff is additive interference at the aircraft's range, using the aircraft target's mainlobe gains/scan loss/path loss, with the same coherent processing gain as skin, and then CA-CFAR loss applies. It does not enter culling or horizon checks and does not create its own detections; it lowers SINR and therefore `Pd`, and degrades Cramér–Rao/glint measurement sigmas via SINR. `FrontEndEccmTests` pins that CA-CFAR chaff reduces SINR and that same-cell S/C is invariant across 10× processing gain (`SimTests/FrontEndEccmTests.cs:166-185`).

The Monte Carlo Pk harness is the only production caller that populates this scalar:

- `PkEngagement` owns `BallisticState[] chaffStates` (capacity 64) and a `PkChaff` definition (0.2 kg, 0.05 m, Cd 1.2, bloom 0.02 s ×15 area, burn 10 s, peak intensity 1, peak RCS 30 m², dispersion 0) (`SimCli/PkEngagement.cs:98-103,281-282`; `SimCli/PkScenarios.cs:419-446`).
- On each 100 ms Pk update, `UpdateChaff` advances existing clouds by one update period, releases a fresh cloud at the target's mid-update position/velocity, ages it through 5×10 ms bloom steps, and appends it (`SimCli/PkEngagement.cs:451-481`). This is a dispenser corridor built inside the harness, not in `SimWorld`.
- `ComputeInCellChaffRcs` sums `PeakRcsM2 * Intensity` over active clouds whose slant range is within `ChaffRangeCellHalfWidthM = c/(4B) = 37.47 m` of the target. For coherent MPRF rows only, it additionally requires Doppler separation `2*|v_chaff·los - v_aircraft·los|/λ <= ChaffDopplerCellHalfWidthHz = 1000 Hz` (`SimCli/PkScenarios.cs:100-104`; `SimCli/PkEngagement.cs:487-524`). Non-coherent rows apply the range cell only.
- The resulting scalar is passed to `FrontEndReceiver.EvaluateRadarTargets` as `FrontEndConfig.ChaffInCellRcsM2` (`SimCli/PkEngagement.cs:366`). The Pk harness has only the aircraft in its radar target list, so all chaff effect is the scalar SINR reduction on that aircraft track. It does not model chaff-as-separate-track capture.
- Pk evidence (default matrix): full chaff corridor makes non-coherent baseline Pk drop 0.960→0.000; MPRF look-up head-on stays 1.000 because chaff decelerates out of the target Doppler cell (max in-cell RCS 0); MPRF look-up beaming no-chaff 1.000→0.000 with chaff (in-cell RCS ~600 m²), reported in `Docs/PK_SUITE.md` and `SimTests/PkMonteCarloSuiteTests.cs:189-204`. These are fire-control track-accuracy Pk values, not missile fuze kills.

### 3.5 Chaff summary of missing pieces relevant to tandem work

- No physical cloud attenuation/extinction along a propagation path; no path-integrated optical depth for chaff.
- No chaff angular extent, beam filling, or directive scattering model; world clouds are point targets; Pk scalar is omnidirectional/mainlobe-at-target.
- No per-link scatter geometry: same `ChaffInCellRcsM2` formula is monostatic radar receive at target range; there is no launcher→target→missile bistatic return, no missile receiver range/Doppler cell, no seeker antenna/gate.
- No automatic dispenser or `ChaffDeployed` causal event; no world corridor model.
- No way in `SimWorld` to enable same-cell scalar masking; no unified model that includes both separate chaff tracks and additive same-cell interference without double counting.

## 4. What this means for the tandem SARH + chaff-obscuration design

The design question to settle is not just "how much chaff RCS is in a cell," but **which physical link is obscured and which receiver loses its measurement**:

| Link | Current representation |
| --- | --- |
| Launcher radar → target → launcher radar | Modelled as normal monostatic radar target return in `RfCulling`/`FrontEndReceiver`. Terrain LOS + range/MDS/aperture cull apply. Chaff does not attenuate this path; chaff is either a separate target scatterer (world) or additive same-cell interference at the radar (Pk scalar). |
| Launcher radar → target (outbound illumination) | Standard radar transmit gain/path is folded into the two-way monostatic link. No separate illumination-only state or beam geometry is exposed to ordnance. |
| Target → missile (SARH reflected return to passive seeker) | **Not modelled at all.** There is no seeker receiver, no target→missile path, no bistatic link budget in world, no missile-side SNR/Pd, no seeker gate. `RfMath.ComputeBistaticReceivedPowerW` exists as a pure kernel (tested in `RfCullingTests`) but is unused by `SimWorld`. |
| Missile guidance | Consumes launcher `TrackSlot` extrapolation via `ordnanceTracks[w]`; no knowledge of chaff clouds or missile-side measurements. |

Therefore, with today's code:

- Obscuring the target→missile LOS alone would have **zero effect** on a launcher-bound missile, because no target→missile return exists; guidance follows the launcher track estimate until that track becomes invalid by the launcher's own tracker rules.
- Chaff can currently break a launcher-bound missile only indirectly: if it causes the launcher radar to lose/drop the bound `TrackId`, or if the launcher tracker associates that track with a chaff cloud and walks it away. The former can happen via separate-track/GNN competition in `SimWorld`; in the Pk harness scalar chaff can only lower aircraft `Pd` until the target track coasts/drops. The latter (track capture by chaff) exists only as generic GNN association in `SimWorld`, not in the Pk harness.
- Modelling "either radar→target LOS or target→missile LOS is enough to break missile track" requires at least: a passive SARH receiver/seeker state on the missile; a target-return path evaluated at the missile using its own geometry/antenna/SNR/Doppler gates (illumination leg and reflection/target→missile leg); chaff interaction on each leg independently; and a missile-level track/lock validity that guidance actually consumes. Those are new design slices.

### 4.1 Touch points to settle in design

1. **Seeker data model:** explicit passive SARH seeker definition on ordnance (or separate seeker asset) with receiver parameters such as frequency/band, antenna/FOV, sensitivity, gate/Doppler continuity, and required illumination source; distinguish it from active onboard radar.
2. **Runtime state and replay:** per-ordnance passive seeker/illumination state arrays in `SimWorld.Rf.cs` alongside `ordnanceUseActiveSeeker`; update clear/copy/hash/snapshot/invariant paths. Any new state affects replay hashes; multi-radar hash changes are already intentional from Slice 3E-3.
3. **Illumination and receive path:** define whether a launcher's existing `RfEmission` illuminates the target and how reflected energy reaches the seeker. `SimWorld` currently publishes only active radar/EW emissions; there is no reflected-return bus. Decide between explicit bistatic evaluation at the seeker vs. an extension of the bus. `RfMath.ComputeBistaticReceivedPowerW` already provides `R_tx^-2 R_rx^-2`.
4. **Chaff representation on both legs:** choose whether chaff is (a) spatially resolved clouds with path/beam/Doppler geometry for each leg, (b) an aggregated same-cell RCS scalar per receiver, or (c) a hybrid. The current world separate-scatterer path and Pk scalar path must not be combined naively or chaff is double counted. The scalar path is shaped around monostatic radar→target range and mainlobe gain, not around a missile receiver.
5. **Track/lock lifecycle:** define what "breaks track of the missile" means operationally: launcher track invalid, seeker SNR/Pd below gate, seeker lost-lock/coast timer, or terminal guidance zero? Current `StepGuided` only distinguishes `track.Valid` and otherwise commands zero at the next guidance update; it has no SARH lock state and no reacquisition rules. HOBS latch persists in state once set.
6. **Pk/test consequence:** the current Pk suite measures launcher fire-control track accuracy only (no missile entity). A missile-level tandem test likely needs either a closed-loop guided-ordnance world scenario or a new Pk metric that asks whether the missile's seeker track/guidance validity survives; the current Pk matrix has no SARH missile or target→missile leg.

## 5. Quick code map

| Topic | Primary code |
| --- | --- |
| Guided autopilot / PN/APN / track consumption | `SimCore/OrdnanceDynamics.cs:101-...` (`StepGuided`), `SimCore/OrdnanceDefinition.cs:39-154` |
| Launcher binding / active seeker toggle | `SimCore/SimWorld.Rf.cs:202-241` |
| Guided ordnance track update (Barrier 5) | `SimCore/SimWorld.Rf.cs:811-867` |
| Track extrapolation/lifecycle | `SimCore/TrackerAndFusion.cs:21-197` (`Step`), `:203-270` (`QueryOrdnanceTrackEstimate`) |
| Tick ordering | `SimCore/SimWorld.cs:232-325`; ordnance kinematics at `SimCore/SimWorld.Soa.cs:376-423` |
| Chaff world entities / motion | `SimCore/SimWorld.Soa.cs:242-291`; `SimCore/BallisticDynamics.cs:12-79`; `SimCore/BallisticDefinition.cs:184-229` |
| Chaff target injection + radar pipeline | `SimCore/SimWorld.Rf.cs:870-958`, `:682-808`; `SimCore/RfCulling.cs:328-...`; `SimCore/FrontEndReceiver.cs:295-556`; `SimCore/TrackerAndFusion.cs:21-197` |
| Chaff same-cell scalar | `SimCore/FrontEndReceiver.cs:407-424`; `SimCore/SimWorld.Rf.cs:12-24` (always zero) |
| Pk chaff corridor & scalar | `SimCli/PkEngagement.cs:451-524`, `:366`; `SimCli/PkScenarios.cs:100-104,419-446`; `Docs/PK_SUITE.md` |
| CCM gates (no chaff classifier) | `SimCore/CounterCountermeasureGate.cs:31-239` |
| Reference ARH/other configs | `configs/reference/README.md`; no SARH asset exists |
