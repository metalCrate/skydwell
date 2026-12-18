# Automated review

Commit: e5ec63f56bcbcceaf311e305a7b6e91c717e3f0c

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

APPROVED

# Independent Recheck — Phase 3E Batch B16 (R3-D/E-1, audit #38)

**Candidate reviewed:** `e5ec63f56bcbcceaf311e305a7b6e91c717e3f0c` over previously reviewed `54dcd11b5808616a59d1776a12c8e750fc0834ab` (base `69baf54c310335615e0a0aa1a0a62fe3c89b5690`).
**Scope:** Resolution of review #637 findings B16-F1..F5 (agility sequencing, partitioned-ESA receive gain, world effective-receiver wiring, edge validation/predicates, emitted processing gain) plus regression check.

## Findings

**Findings: none.**

All five review #637 findings are resolved in the candidate:

- **B16-F1 (Medium) — emission-sequence scheduling:** `ApertureState.PrfScheduleStep` no longer advances per tick; `ApertureScheduler.Step` advances it only by emitted `count` (`SimCore/ApertureScheduler.cs:119-124`), explicit ESA dwells receive consecutive `base+count` indices (`:390-392`), and MSA/background search use the base index. Idle ticks do not consume sequence values. The new integration test `SchedulerEmissionSequenceCyclesAllAgileHopsAndJitterOffsetsAcrossCadences` (`SimTests/ApertureWaveformTests.cs:1135`) drives real `ApertureScheduler.Step` at a 120 Hz tick for 15/30/60 Hz cadences and asserts all 8 hop channels and 8 jitter offsets are visited; the old tick-indexed behavior would visit only one/few offsets and fail.
- **B16-F2 (Medium) — partitioned receive gain/gain-beamwidth conservation:** `WaveformEmitter` carries transient `RfEmission.BeamwidthScale`; `FrontEndReceiver.ComputeEffectiveReceiver` (`SimCore/FrontEndReceiver.cs:289-315`) widens RX half-beam by `scale` and scales both RX `MainlobeGainLin` and absolute `SidelobeGainLin` by `1/scale²`. The emitted partition already scales TX power and gain by `f`, and the new test `EsaPartitionedDwellScalesTwoWayPowerByFractionCubed` (`SimTests/FrontEndEccmTests.cs:1275`) verifies half-aperture/full-aperture Sinr ratio `0.5³ = 0.125`; `EffectiveReceiverAppliesAgileTuningAndPartitionGainScale` verifies tuned center/BW, sqrt(2) beam, and 0.5 receive gains (`:1245`).
- **B16-F3 (Medium) — world effective-receiver wiring:** `SimWorld.Rf` computes one `dwellRx = FrontEndReceiver.ComputeEffectiveReceiver(in radarRx, in radarTx)` per emitted dwell (`SimCore/SimWorld.Rf.cs:758`) and passes it to chaff-cell construction (`:760`, effective bandwidth/coherence in `BuildRadarTargetDescriptors`), target culling (`:769`), emission/jammer culling (`:786`), CCM evaluation (`:824`), and tracker fallback center frequency (`:836`). FE still receives the configured receiver and derives the identical effective receiver internally, avoiding double application. The new `RfCullingTests.EffectiveReceiverWidensAndScalesPartitionedEsaForCulling` (`SimTests/RfCullingTests.cs:763`) confirms an off-beam target is culled with configured full-aperture receiver but survives under the effective widened/scaled receiver.
- **B16-F4 (Low) — validation and shared predicates:** `ValidateWaveform` now rejects nonpositive lowest hop center and worst-case jittered duty (`PulseWidthS * PrfHz * 1.08 > 1`) (`SimCore/WaveformEmitter.cs:294-296`); shared `IsFrequencyAgilityActive`/`IsPriJitterActive` predicates (`:33-44`) gate FE retuning (`FrontEndReceiver.cs:292`), so flag-with-`HopSetSize<=1`/zero-bandwidth does not retune. The new validation test covers nonpositive hop center rejection in both emit and emitted-processing-gain paths, duty overflow rejection, and safe 0.9 nominal duty emitting 0.972 peak duty at +8% (`SimTests/ApertureWaveformTests.cs:1051`).
- **B16-F5 (Low) — emitted processing gain:** new public `WaveformEmitter.ComputeEmittedProcessingGainLin(in WaveformConfig, in ScheduledDwell)` (`SimCore/WaveformEmitter.cs:213`) computes gain from the actual emitted carrier bandwidth/PRF via shared `ComputeEmittedCarrier`; the config-only helper remains documented as nominal. The agile test now asserts emitted LPI gain `0.8*80MHz/8*0.005 = 40,000` versus config-only nominal `80MHz*0.005 = 400,000` (`SimTests/ApertureWaveformTests.cs:1038-1047`).

Documentation (`Docs/design/R3DE1_AGILITY_JITTER_SUBARRAY.md`, `Docs/CONTRACTS.md`) matches the implemented semantics, including dwell-emission sequencing, receive gain scaling, world wiring, validation bounds, and the nominal-vs-emitted processing-gain distinction. The disclosed RGPO/polarization limitations remain explicit modeling limitations, not hidden regressions.

## Verification performed

- Focused Release suites (`ApertureWaveformTests`, `FrontEndEccmTests`, `RfCullingTests`): **46 passed, 0 failed** (20 Aperture + 19 FE + 7 RfCulling; matches claimed counts).
- Full standard Release suite: **482 total / 478 passed / 4 skipped / 0 failed** (skips are the existing `SharedTableTests`).
- `SIM_INVARIANTS=true` full suite: **484 total / 480 passed / 4 skipped / 0 failed**.
- Reviewed diffs of source, tests, and docs; no config files changed in this commit (config-hash-affecting files untouched).

## Verification limits / not independently rerun

- `SimCli verify-configs` hash, Pk Monte Carlo outcome digest, allocation/timing benchmark, analyzer negative-fixture CLI runs, and `dotnet format --verify-no-changes` were not independently rerun in this recheck. The full test suite (including existing Pk/config/reference tests) passed, and the commit's only config-adjacent changes are simulator logic and tests; no source or config regression was observed.
- Reviewer did not modify repository source; only ordinary ignored build outputs were created by restore/build/test.
