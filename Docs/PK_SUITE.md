# Monte Carlo Pk suite (Phase 3 exit gate)

Date: 2026-12-17
Status: implemented in `SimCli/Pk*.cs` + `SimTests/PkMonteCarloSuiteTests.cs`; reviewed in Moldarium `#515` (changes requested) and recheck `#518` (approved, reviewed commit `51fe595141f5fc97547d33e147e060a3cdc2e574`; report `Docs/Handoffs/review-518-c6c1d15380de42b789c1303e714c19af.md`, report commit `7f7cf41df01d97829a70c8ec7f807ad327baf08a`).

This suite advances the Phase 3 exit gate "Monte Carlo $P_k$ suite runs in `< 30 s`, with zero allocations per measured
simulation substep" and demonstrates beaming / chaff / RGPO / VGPO / burn-through emerging from the real SimCore RF/EW
kernels rather than from stored outcomes. It is a dwell-level composition of the pure kernels, not a
`SimWorld.AdvanceSteps` scenario; the uncovered cases are listed at the end.

## Command

```powershell
dotnet run --project SimCli -c Release --no-build -- monte-carlo-pk          # 200 trials per row, 8 warm-up trials
dotnet run --project SimCli -c Release --no-build -- monte-carlo-pk <trials>
```

The command prints the Pk table, the scenario matrix, the computed exit-gate contrasts, the deterministic summary
(per-row seeds and outcome digest), the allocation evidence and the timing gate, then exits `0` only when both the
allocation gate and the `< 30 s` timing gate pass.

The harness lives in `SimCli` only; no `SimCore` contract or kernel was changed. `SimCore` exposes its internals to
`SimCli`, so the harness can drive `BallisticDynamics` and `BallisticSetup` directly for chaff kinematics.

## What is measured: kill criterion

For each independent, fixed-seed trial the radar runs a 2.0 s engagement of twenty STT updates at a 100 ms update
cadence, each emitting a 5 ms STT dwell, against a
constant-velocity aircraft (20.222 km initial slant range, radar stationary at 5 km altitude, aircraft at 8 km for
"look-up" rows or 3 km for "look-down" rows, 250 m/s). At the end of the engagement the **designated fire-control
track** is the aircraft track with the smallest `TrackId` that is still `Firm` or `Coasting`. A trial is a kill when
that track's `TrackerAndFusion.QueryOrdnanceTrackEstimate` at `t = 2.0 s` is within both terminal accuracy tolerances:

* position error `<= 100 m` (`LethalRadiusM`), and
* velocity error `<= 60 m/s` (`MaxVelocityErrorMps`).

These are the fire-control handoff tolerances for a radar-guided shot: a track that is lost, coasting on a walked-off
range/velocity, or too noisy to support a lead solution is a miss. `Pk = kills / trials`. Untracked trials are misses
and are excluded from the reported mean error columns (shown as `n/a`). The position-only error is also printed, so the
RGPO effect (position) and the VGPO effect (velocity) are visible separately.

Track gating uses a deliberately wide `GateGamma = 1e9` so the legacy rows follow the strongest return (the DRFM
return) instead of hiding the walk-off behind the tracker's own validation gate; ECM rejection is performed by the
Stage-4 gates. Both legacy and ECCM rows use the identical tracker configuration otherwise.

## Engagement loop: kernels composed per update (one emitted dwell)

All buffers (targets, emissions, detections, outcomes, tracks, chaff clouds) are preallocated per scenario and reused
for every trial and update. Per update (`t = 0.1, 0.2, ..., 2.0 s`) with a fixed-seed `Xoroshiro128Plus` stream:

1. **Chaff substep** (chaff rows only): advance every active `BallisticState` cloud by one update period (`0.1 s`) with
   `BallisticDynamics.Step`, release a fresh cloud at the target's mid-update position/velocity, and fine-step it
   through its bloom for half an update period (`5 x 10 ms`). Project the clouds into `ChaffCloudDescriptor` values
   (`EffectiveRcsM2 = peak_rcs_m2 * Intensity`) and call the shared `SimCore.ChaffObscuration.PartitionInCellRcsM2`
   kernel; its output is written to the aircraft `RfTargetDescriptor.InCellChaffRcsM2` for that dwell (the legacy
   `FrontEndConfig.ChaffInCellRcsM2` stays `0.0`). `PkChaff` has no `chaff_obscuration:` block, so its extinction is
   exactly unity and `RfCulling.FilterTargets` runs without a chaff span on the Pk path.
2. **Radar dwell substep** (one emitted dwell of `5 ms` per update):
   * `WaveformEmitter.Emit` produces the radar `RfEmission` from `ApertureConfig` + `WaveformConfig` + `ScheduledDwell`.
   * `RfCulling.FilterTargets` runs the 2-way culling funnel against the aircraft `RfTargetDescriptor` (aspect/band RCS
     via `RfMath.QueryRcsM2`, horizon/MDS/aperture/terrain) and `RfCulling.FilterEmissions` runs the 1-way funnel on
     the jamming bus (`TwoWayRadar` role).
   * `FrontEndReceiver.EvaluateRadarTargets` evaluates skin return, noise jamming power, look-down clutter/MLC notch,
     chaff in-cell power, Swerling $P_d$ draw, CFAR loss, Cramér–Rao/glint sigmas and the deception lookup.
   * `CounterCountermeasureGate.Evaluate` applies SLB/SLC, RGPO LeadingEdge, VGPO RangeDopplerConsistency and
     HOJ/angle-tracker rules. The expected track range rate is derived from the designated track's current estimate.
   * `TrackerAndFusion.Step` runs GNN association, 2-model CV/CA IMM, 2-of-3 initiation, coast and drop.
3. **EW substep** (DRFM rows only): `RfCulling.FilterEmissions` (RWR full-sphere `OneWayIntercept`) ->
   `FrontEndReceiver.EvaluateRwrEsm` -> `EwJammerKernel.Step` (driven only by those RWR intercepts) ->
   `EwJammerKernel.TryBuildEmission`, whose DRFM emission is placed on the radar bus for the **next** update (one-update
   causal latency, mirroring `SimWorld` barriers 2/3). The EW state machine is stepped at the 10 Hz update cadence with
   `dt = 0.1 s`.

The radar/ECM/RWR waveform, receiver, gate, tracker and geometry parameters are the shared constants in
`PkModel`/`PkScenarios.cs`; there is no outcome table and no branch on scenario name inside the engagement loop.

## Scenario matrix

`PkScenarioMatrix.Build` returns 19 rows. Each row has a fixed `Seed = MixSeed(seedBase + (index+1)*golden)`;
trial `i` uses `TrialSeed(rowSeed, i)`. Warm-up trials use indices `>= 0x4000_0000` and are excluded from both the
statistics and the measured allocation counters.

| id | case | radar / geometry | ECM / ECCM | mechanism exercised |
|---|---|---|---|---|
| `mprf-lookdown-headon` | baseline | coherent MPRF ESA, look-down, head-on nose aspect, clutter $\sigma^0=0.005$ | none | control; MLC notch does not apply to radial motion |
| `mprf-lookdown-beaming` | beaming | same, target beaming (velocity +Y, radial velocity ~0) | none | ground-referenced `MlcNotchHalfWidthMps = 25 m/s` skips the target |
| `noncoh-lookup-baseline` | chaff | non-coherent pulse radar (LPRF, $G_p=1$), look-up | none | non-Doppler control |
| `chaff-noncoh-lookup` | chaff | same + chaff corridor | chaff | no Doppler resolution: range-cell chaff is always in cell |
| `mprf-lookup-headon-nochaff` | chaff | coherent MPRF, look-up head-on | none | control (no clutter/notch at look-up) |
| `mprf-lookup-headon-chaff` | chaff | same + chaff corridor | chaff | chaff decelerates out of the target's Doppler cell -> not in cell |
| `mprf-lookup-beaming-nochaff` | chaff | coherent MPRF, look-up beaming | none | control: beaming alone does not hide above the horizon |
| `mprf-lookup-beaming-chaff` | chaff | same + chaff corridor | chaff | beaming target and chaff share the range-Doppler cell -> masks |
| `rgpo-legacy` | rgpo | coherent MPRF look-up head-on | DRFM RGPO from target RWR/EW pod; no ECCM | range return walked off at 200 m/s (max 1500 m) |
| `rgpo-leading-edge` | rgpo | same | `EccmFlags = LeadingEdge`, gate 50 m | walk-off beyond 50 m is rejected; track coasts bounded |
| `vgpo-legacy` | vgpo | coherent MPRF look-up head-on | DRFM VGPO from target RWR/EW pod; no ECCM | Doppler/range-rate walked off at 250 m/s² (max 1000 m/s) |
| `vgpo-rdc` | vgpo | same | `EccmFlags = RangeDopplerConsistency`, tol 20 m/s | walk-off beyond 20 m/s is rejected |
| `burnthrough-nojam-48km` | burn-through | coherent MPRF look-up head-on at 48 km | none | far-range control |
| `burnthrough-soj-48km` | burn-through | same at 48 km, stand-off noise jammer 80 km abeam | 1 kW, 20 MHz noise jammer built via `WaveformEmitter.Emit` | sidelobe-entry SOJ dominates; skin below detection |
| `burnthrough-soj-40km` | burn-through | 40 km | same SOJ | jammer still dominates |
| `burnthrough-soj-32km` | burn-through | 32 km | same SOJ | transition begins ($P_d$ low, angle accuracy poor) |
| `burnthrough-soj-26km` | burn-through | 26 km | same SOJ | mid-transition |
| `burnthrough-soj-20km` | burn-through | 20 km | same SOJ | skin echo overtakes jamming |
| `burnthrough-soj-14km` | burn-through | 14 km | same SOJ | inside burn-through |

### Chaff in-cell model

The harness routes same-cell membership through the same `SimCore.ChaffObscuration.PartitionInCellRcsM2` helper the
world uses, with a `ChaffCellSpec` of `RangeHalfWidthM = ChaffRangeCellHalfWidthM = c / (4 B) = 37.47 m`,
`AngleHalfWidthRad = pi` (no angular gating; the Pk radar is boresighted on the aircraft), and, for **coherent** rows
only, `DopplerHalfWidthHz = ChaffDopplerCellHalfWidthHz = 1000 Hz` with `DopplerSpreadMps = 0` (X-band resonance
scale `1.0`). A cloud counts when its slant range is within the range half-width and, for a coherent radar,
`2 * |v_chaff·los - v_aircraft·los| / lambda <= 1000 Hz`; a **non-coherent** radar has no Doppler resolution and
applies only the range-cell test. The sum of `30 m² * Intensity` over the aircraft-owned in-cell clouds is added as
`RfTargetDescriptor.InCellChaffRcsM2`; `FrontEndReceiver` then adds it with full coherent processing gain and CA-CFAR
desensitisation. Resolved (out-of-cell) Pk clouds are **not** added as competing Pk target descriptors in this slice,
so the scenario matrix and outcome digest are unchanged.
The chaff definition is the Phase 2H ballistic cloud (`0.2 kg`, `0.05 m` calibre, Cd 1.2, bloom 20 ms ×15 area, burn
10 s, peak RCS 30 m²). A fresh cloud is released at the mid-update target position/velocity so it is never exactly
co-moving with the aircraft when observed. Observed maxima for one trial: non-coherent head-on `90 m²` in cell,
MPRF head-on `0 m²` (chaff Doppler-slides out of the closing target's cell), MPRF beaming `600 m²` (whole corridor in
the same cell).

### Burn-through model

The stand-off jammer emission is built once per scenario through `WaveformEmitter.Emit` (X band, 10 GHz carrier,
20 MHz bandwidth, 1 kW peak transmitter power, 20 dB antenna gain, 1.2 system loss, i.e. `1000 * 100 / 1.2 ≈ 83.3 kW`
ERP-equivalent, positioned 80 km abeam at 90° from boresight). Each update the radar's `RfCulling.FilterEmissions(TwoWayRadar)` passes it through the sidelobe
aperture check and `FrontEndReceiver` adds its power through `SidelobeGainLin = 2.0`, scaled by
`min(1, B_rx/B_j) = 0.1` and one-way $R^{-2}$/atmosphere loss. The skin return is two-way $R^{-4}$ with processing gain
300, so the signal-to-jammer ratio grows as the target closes; $P_d$ (Swerling 1 via
`ComputeDetectionProbabilityPd`) and the measurement sigmas then follow from the same SINR. No burn-through threshold
is coded in the harness.

### RGPO / VGPO model

The EW pod (`PkEwPod`) has the RWR/ESM receiver and DRFM waveform of the world fixture (`drfm_repeater`, 500 W,
10 MHz pod bandwidth) and captures the target radar through its own RWR intercept. `EwJammerKernel` latches the
intercepted band/frequency/bandwidth/direction, emits during `Capture` (0.2 s) and walks off during `WalkOff`
(RGPO: `MaxRangeOffsetM = 1500`, `RangeWalkOffRateMps = 200`; VGPO: `MaxVelocityOffsetMps = 1000`,
`VelocityWalkOffRateMps2 = 250`). `TryBuildEmission` preserves the pod's `ActiveDeception`; `FrontEndReceiver` attaches
it to the skin detection only for the matching in-band `DrfmRepeater` emitter inside the Rx mainlobe, and
`CounterCountermeasureGate` either adds the offset to `RangeM` / shifts `DopplerHz` (legacy) or rejects the detection
when the enabled gate is exceeded. The harness never adds offsets itself.

## Determinism and allocation evidence

* `PkSuiteResult.OutcomeDigest` folds every trial's kill bit, tracked bit and terminal error bit patterns into an
  FNV-1a 64-bit digest, together with per-row seeds and digests. Two runs with the same options produce identical
  tables, digests and (for tracked rows) mean errors; changing `SeedBase` changes the digest and the measured kills.
* **Allocation counters.** Inside the measured pass, every substep is bracketed by
  `GC.GetAllocatedBytesForCurrentThread()`: `radar-dwell` (emit + culls + front-end + CCM + tracker),
  `ewr-ew` (RWR cull + ESM + `EwJammerKernel` + `TryBuildEmission`) and `chaff` (ballistic stepping + in-cell
  aggregation). The whole measured trial loop is additionally bracketed as `whole-measured-pass`, which also covers
  terminal evaluation and all harness bookkeeping. `AllocationGatePassed` requires all four to be `0 B`.
* **Allocating control.** After the measured pass, `PkAllocationControl.Run(4096)` performs 4096 substeps that each
  allocate a `double[8]`; the same counter must report nonzero bytes. Default output: `360448 B / 4096 substeps`
  (88 B per substep), so a zero on the simulation buckets is a proven live measurement rather than a dead counter.
* Warm-up: 8 whole trials per scenario are run before `ResetCounters`, so JIT compilation and first-use allocations
  are excluded; the measured counters only cover the 200 measured trials per row.

## Actual output (default 200 trials per row, Release, `--no-build`)

```
scenario                        case          trials  kills      Pk  95% CI (Wilson)   tracked  posErr(m)  velErr(m/s)
mprf-lookdown-headon            baseline         200    200   1.000  [0.981, 1.000]      200       22.8         19.1
mprf-lookdown-beaming           beaming          200      0   0.000  [0.000, 0.019]        0        n/a          n/a
noncoh-lookup-baseline          chaff            200    192   0.960  [0.923, 0.980]      200       44.6         31.5
chaff-noncoh-lookup             chaff            200      0   0.000  [0.000, 0.019]        0        n/a          n/a
mprf-lookup-headon-nochaff      chaff            200    200   1.000  [0.981, 1.000]      200        3.7          5.0
mprf-lookup-headon-chaff        chaff            200    200   1.000  [0.981, 1.000]      200        3.7          5.1
mprf-lookup-beaming-nochaff     chaff            200    200   1.000  [0.981, 1.000]      200        3.0          4.8
mprf-lookup-beaming-chaff       chaff            200      0   0.000  [0.000, 0.019]        0        n/a          n/a
rgpo-legacy                     rgpo             200      0   0.000  [0.000, 0.019]      200      181.0         93.1
rgpo-leading-edge               rgpo             200    200   1.000  [0.981, 1.000]      200       31.3         17.5
vgpo-legacy                     vgpo             200      0   0.000  [0.000, 0.019]      200      338.3        471.4
vgpo-rdc                        vgpo             200    194   0.970  [0.936, 0.986]      200       48.6         27.7
burnthrough-nojam-48km          burn-through     200    198   0.990  [0.964, 0.997]      200       31.8         21.8
burnthrough-soj-48km            burn-through     200      0   0.000  [0.000, 0.019]        0        n/a          n/a
burnthrough-soj-40km            burn-through     200      0   0.000  [0.000, 0.019]        9      675.5         21.3
burnthrough-soj-32km            burn-through     200      7   0.035  [0.017, 0.070]      129      368.2         23.6
burnthrough-soj-26km            burn-through     200     71   0.355  [0.292, 0.423]      199      129.2         28.5
burnthrough-soj-20km            burn-through     200    191   0.955  [0.917, 0.976]      200       51.6         31.5
burnthrough-soj-14km            burn-through     200    200   1.000  [0.981, 1.000]      200       22.6         21.4
```

Computed exit-gate contrasts (same run):

```
beaming / MLC notch:                          Pk(mprf-lookdown-headon)=1.000 - Pk(mprf-lookdown-beaming)=0.000              => delta=+1.000
chaff vs non-Doppler radar:                   Pk(noncoh-lookup-baseline)=0.960 - Pk(chaff-noncoh-lookup)=0.000             => delta=+0.960
chaff on MPRF: non-beaming vs beaming:        Pk(mprf-lookup-headon-chaff)=1.000 - Pk(mprf-lookup-beaming-chaff)=0.000     => delta=+1.000
chaff masking of a beaming target (look-up):  Pk(mprf-lookup-beaming-nochaff)=1.000 - Pk(mprf-lookup-beaming-chaff)=0.000  => delta=+1.000
RGPO: LeadingEdge vs legacy:                  Pk(rgpo-leading-edge)=1.000 - Pk(rgpo-legacy)=0.000                          => delta=+1.000
VGPO: RangeDopplerConsistency vs legacy:      Pk(vgpo-rdc)=0.970 - Pk(vgpo-legacy)=0.000                                   => delta=+0.970
burn-through: no-jammer far control vs jammed: Pk(burnthrough-nojam-48km)=0.990 - Pk(burnthrough-soj-48km)=0.000           => delta=+0.990
burn-through: inside vs outside:              Pk(burnthrough-soj-20km)=0.955 - Pk(burnthrough-soj-48km)=0.000              => delta=+0.955
```

Deterministic summary and gates (two consecutive runs):

```
scenarios=19 trials=3800 simulated-dwells=76000 outcome-digest=0x296e6cabdf19cdee
allocation: radar-dwell 0 B / 76000 substeps; ewr-ew 0 B / 16000 substeps; chaff 0 B / 12000 substeps;
            whole-measured-pass 0 B; allocating-control 360448 B / 4096 substeps
allocation-gate: PASS
timing: elapsed-ms=762.8 (run 1) / 745.4 (run 2), budget-ms=30000.0, timing-gate: PASS
```

The two runs were identical apart from the timing line. The 95% intervals are Wilson score intervals; they remain
nonzero at Pk=0 and Pk=1 (e.g. `[0.981, 1.000]` for 200/200 and `[0.000, 0.019]` for 0/200). The EW/DRFM rows and
chaff rows account for the substep totals: 19 radar rows, 4 DRFM rows and 3 chaff rows each with 20 updates × 200 trials.

## Tests

`SimTests/PkMonteCarloSuiteTests.cs` (xUnit; compiled by the normal Release build):

* `PkMatrixShowsBeamingChaffRgpoVgpoAndBurnThroughEmergingFromKernels` — runs 160 trials/row and asserts the
  qualitative contrasts above (baselines killed; beaming/MLC and chaff rows untracked; non-beaming MPRF control not
  masked by chaff; RGPO/VGPO legacy walked off with `TrackedTrials == trials` while ECCM rows keep bounded errors;
  burn-through monotone in range with a mid-transition row; all eight contrasts positive).
* `PkSuiteMeasuresZeroAllocatedBytesPerSubstepWithLiveAllocatingControl` — asserts `0 B` in every substep bucket and
  the whole measured pass, exact substep counts, nonzero allocating-control bytes and the timing gate.
* `PkSuiteIsDeterministicForAFixedSeedAndRespondsToTheSeed` — identical digests/kills/errors across two runs; a
  different `SeedBase` changes the digest and at least one row's kill count.
* `ChaffInCellRcsIsDerivedFromBallisticCorridorAndDopplerResolution` — pins the chaff in-cell model: non-coherent
  head-on > 0, MPRF head-on == 0, MPRF beaming > 100 m².
* `PkConfidenceIntervalsAreWilsonNonzeroAtBoundariesAndBracketPk` — pins nonzero Wilson interval width at 200/200 and
  0/200, bracketing for mixed results, and the vacuous interval for zero trials.
* `PkReportPrintsTableDeterministicSummaryAndGateEvidence` — report formatting, update-period/emitted-dwell wording,
  Wilson intervals and gate lines.

Run with `dotnet test -c Release --no-build --filter "FullyQualifiedName~PkMonteCarloSuiteTests"`.

## Exit-gate coverage and remaining gaps

Covered by this suite (emerging from the real kernels, measured Pk):

* Beaming: MPRF look-down target with zero ground radial velocity falls into the MLC notch; Pk collapses to 0.
* Chaff defeats a non-Doppler (non-coherent) radar and requires beaming against MPRF: in-cell power is derived from
  real `BallisticDynamics` clouds and range/Doppler cell resolution; masking collapses Pk only when the chaff shares
  the target's cell; the front-end adds it with processing gain and CFAR desensitisation.
* RGPO walks off a legacy range tracker (position error > 100 m) and is rejected by `LeadingEdge`; VGPO walks off a
  legacy Doppler/velocity tracker (velocity error > 200 m/s) and is rejected by `RangeDopplerConsistency`.
* Burn-through: skin $R^{-4}$ + processing gain overtakes stand-off noise jamming entering through the sidelobe;
  Pk rises monotonically from 0 at 48 km to 1.0 at 14 km, with a no-jammer far-range control at 0.99.
* Gate overheads: 19 rows × 200 trials × 20 updates × one emitted 5 ms dwell = 76,000 radar dwell substeps + 16,000 EW
  substeps + 12,000 chaff substeps in ~0.8 s (budget 30 s), with 0 B allocated in every measured substep bucket and across the measured pass;
  4096-substep allocating control reports 360,448 B.

Not covered / explicitly remaining gaps:

* **Not a full integrated `SimWorld` Pk.** The harness composes the kernels at the dwell level; it does not run
  `SimWorld.AdvanceSteps`, 6-DOF flight, autopilots, missile guidance, fuzing or warhead lethality. "Kill" is a
  terminal fire-control solution within position/velocity tolerances, not a warhead fuze event.
* **Pk chaff is masking-only and non-obscuring.** Slice 3F-1 moved same-cell partitioning and chaff path extinction
  into `SimCore` and wired `SimWorld` (per-target `InCellChaffRcsM2`, single-owner in-cell vs resolved partitioning,
  `DispenseChaff` + `ChaffDeployed`, shared helper in `PkEngagement`). This Pk matrix still applies only the in-cell
  scalar to the aircraft: resolved Pk clouds are not tracked as false targets and `PkChaff` has no
  `chaff_obscuration:` block (extinction unity). Chaff false-track capture is covered by world tests instead
  (`ChaffWorldTests`, `MultiBodyRfCombatTests`).
* **Chaff vs non-Doppler rows use a corridor** (one cloud per update) so that some cloud is always inside the range
  cell; a single burst would fly out of a non-Doppler radar's range cell as the aircraft maneuvers away.
* **Burn-through rows use stand-off noise jamming** (fixed 1 kW / 20 dB emitter, 80 km abeam, sidelobe entry via a
  raw `WaveformEmitter` emission). Self-screening noise through the RWR/`EwJammerKernel` pod and HOJ fallback are not
  in the Pk matrix; `EwJammerKernel` is exercised only by the RGPO/VGPO rows. No frequency-agile/spot-jammer or
  home-on-jam Pk row exists.
* **Conical-scan AM vs monopulse immunity, cross-eye, SLB/SLC, LPI RWR** are covered by pinned kernel tests in
  `FrontEndEccmTests`, not by Pk rows; the `Monopulse_SumDiff`/`Q_anom == 0.0` literal gate and RWR elevation
  coverage remain open as recorded in `SLICE_3E_3_FINDINGS_AND_OPEN_TASKS.md` §3.2.
* **Velocity tolerance is a modelling choice.** It is set to 60 m/s so clean baselines (whose short 2 s track history
  leaves cross-range velocity uncertain, especially for the non-coherent and low-SNR rows) pass, while legacy VGPO
  (~470 m/s error) fails. Position tolerance is 100 m; legacy RGPO lands at ~181 m and LeadingEdge at ~31 m.
* **Reference config packages** under `configs/reference/` (WWII conical-scan radars, Cold War MPRF fighter
  radar/platform and passive SARH missile, modern AESA/ARH/DRFM/RWR) are not consumed by this suite; all radar/EW
  parameters are inline in `PkScenarios.cs`, in the same style as the existing kernel tests.
