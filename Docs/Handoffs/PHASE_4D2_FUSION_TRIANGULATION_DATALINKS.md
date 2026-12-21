# Phase 4D-2 — Cross-Domain Fusion (`BearingTrack`, Blind Triangulation, Fast CI), Zero-Rewind OOSM, Era-Gated Datalinks & Cued Radar Baskets

Status: current — approved by independent Moldarium review outcome `1411`; post-acceptance hardening pass recorded in `Docs/Handoffs/PHASE_4D2_HARDENING.md`.

## Scope and review history

- Task spec: `Docs/Tasks/PHASE_4D2_FUSION_TRIANGULATION_DATALINKS.md`; objective `phase-4d2-fusion-triangulation-datalinks`, approved at Moldarium event `1402`.
- Implementation commit: `04d452d7385b0dc6cf12d42d2481228eaf9aaa32` (on top of `cb27578` / `581a8ac`). Adds `FusionContracts.cs`, `BearingTrackPool.cs`, `TriangulationKernel.cs`, `DatalinkAndFastCi.cs`, `CrossDomainCueing.cs`, `SimWorld.Fusion.cs`, wires tracker/RF/aperture/SOA integration, adds `Phase4D2BearingTriangulationTests.cs`, `Phase4D2DatalinkKernelTests.cs`, `Phase4D2CueingTrackerWorldTests.cs`, and updates `Docs/CONTRACTS.md`, `Docs/SENSOR_SCHEMA.md`, and `Docs/design/PHASE_4_EOIR_ARCHITECTURE.md` in the same commit. `configs/` is untouched.
- Independent review round 1 — `review-1404-ece35b89d6074e04865efe9d1e29da91`, request `1404`, run `ece35b89d6074e04865efe9d1e29da91`, outcome `1405`: **`changes_requested`**, 8 findings (2 High, 4 Medium, 2 Low). Report preserved at `Docs/Handoffs/review-1404-ece35b89d6074e04865efe9d1e29da91.md`.
- Round-1 fix commit `56c145775e81cc560f03e6fb5587253cf1afab2c`: addressed all 8 findings.
- Independent review round 2 — `review-1406-7b11eaff560647ce9f30be6153544f86`, request `1406`, run `7b11eaff560647ce9f30be6153544f86`, outcome `1407`: **`changes_requested`**, 3 findings (Medium). Report preserved at `Docs/Handoffs/review-1406-7b11eaff560647ce9f30be6153544f86.md`.
- Round-2 fix commit `8eeb00eac58249eb31ff2f47c102db53d8b5f759`: addressed all 3 findings.
- Independent review round 3 — `review-1408-cb972024c0314b9f8f3f9bf1513a0f23`, request `1408`, run `cb972024c0314b9f8f3f9bf1513a0f23`, outcome `1409`: **`changes_requested`**, 1 finding (Medium). Report preserved at `Docs/Handoffs/review-1408-cb972024c0314b9f8f3f9bf1513a0f23.md`.
- Round-3 fix commit `19823207fe93ce18decf30f97cb7853ddd6d47c7`: addressed the frequency-tuning finding.
- Independent review round 4 — `review-1410-1a52eafaa8274353bb2cd5a825aca4b7`, request `1410`, run `1a52eafaa8274353bb2cd5a825aca4b7`, outcome `1411`: **`approved`**, zero findings. Report preserved at `Docs/Handoffs/review-1410-1a52eafaa8274353bb2cd5a825aca4b7.md`. Reviewed code SHA is `19823207fe93ce18decf30f97cb7853ddd6d47c7`; this final docs-only commit commits the approved report and this handoff. No push.

## What was implemented

- **Isolated 4-state `BearingTrackPool`** (`SimCore/BearingTrackPool.cs`): fixed-capacity world-ENU tangent-state pool `[\psi, \theta, \dot{\psi}, \dot{\theta}]` with symmetric SPD 4×4 Joseph-form covariance, `HasValidRange == false` / zero finite range fields for unpromoted tracks, signature/domain gating, and four explicit promotion gates: active radar/LRF range, validated triangulation, angularly gated 3D datalink (`d_ang^2 <= 9.21`), and opt-in own-ship passive ranging (`SupportsOwnShipPassiveRanging && DeltaSPerpM >= 1500 m`). Repeated passive updates associate into already-promoted slots and preserve promotion/range/confidence state instead of exhausting the fixed pool.
- **Sequential angular Joseph updates on promoted `TrackSlot`s** (`SimCore/TrackerAndFusion.cs`): `ApplyBearingOnlyUpdate` contracts cross-range variance while preserving radial variance `u^T P u`; `TrackConfidence.TentativeGhostAmbiguous` blocks weapon-track queries and selection while remaining usable for radar verification cueing; `TrackSlot` carries additive `Confidence`, `HasValidRange`, `ContributorMask`, and `LastFusedTick`.
- **Blind 3-pass multi-ship triangulation** (`SimCore/TriangulationKernel.cs`): zero-allocation skew-line CPA with `5 <= psi_cross <= 175 deg`, GDOP `sigma_pos <= 0.25 min(R_A, R_B)`, `chi2_perp <= 6.63`, domain/band/frequency/PRI compatibility; Pass 2 3rd-ship confirmation `chi2_2 <= 9.21` with consensus dedupe `max(50 m, 4 max(sigmaPos))`; Pass 3 angular-rate resolution enforcing `|v| <= 1200 m/s` on both unique and ambiguous 2-ship pairings and preserving unresolved ambiguity as `TentativeGhostAmbiguous`.
- **Scale-invariant `FastCi` & rumor filter** (`SimCore/DatalinkAndFastCi.cs`): double-precision `CovMatrix9`, `S = diag(100,100,100,20,20,20,5,5,5)`, `omega in [0.05, 0.95]`, Cholesky symmetry/regularization (`eps * S_i^2` for covariances; dimensionally consistent `eps / S_i^2` when inverting fused information matrix `Y_f`), and `ContributorMask`/`LastFusedTick` echo suppression.
- **Zero-rewind OOSM** (`SimCore/DatalinkAndFastCi.cs`): stale cutoff `6 s` fighter / `15 s` AWACS/GCI, analytic `F_CV(dt)` + damped stale acceleration (`tau_a = 2.0 s`), `Q_man(dt)` with `q_man = 625 m^2/s^5`.
- **Era-gated datalinks** (`SimCore/DatalinkAndFastCi.cs`, `SimCore/SimWorld.Fusion.cs`): `DatalinkKernel`/`DatalinkSpec` for `VoiceGciWw2`, `ColdWarGciLink4`, `Link16`, `MadlIfdl`; deterministic `DatalinkPacketRing` ordered by `(DeliveryTick, SenderId)`. World exchange and bearing-strobe triangulation enforce same-faction coalition membership, relay-to-endpoint compatibility, RF 4/3-Earth horizon + terrain LOS, MADL bilateral body-FRD directional FOR, and live same-faction relay rules. `VoiceGciWw2`/`ColdWarGciLink4` transmit quantized position-only SA/steering payloads (`HasValidRange = false`, zero velocity/acceleration) and never enter 3D IMM/OOSM. On-cadence Link-16 transmissions (even with no friendly receiver) emit opposing-faction RWR/ESM bearing tracks and `RwrDetected` events gated by RWR damage state, passband, receiver tuning window (`|f_tx - f_rx| <= BW_rx / 2`), elevation coverage, antenna pattern, and Friis sensitivity.
- **Cross-domain cued `DwellRequest` baskets** (`SimCore/CrossDomainCueing.cs`, `SimCore/ApertureScheduler.cs`): `6 * sigma` angular sector clamped to aperture FOR; `FullInstrumentedRange = true` when `!HasValidRange` or `TentativeGhostAmbiguous`; narrow `R ± 3 sigma_R` gate for promoted `Nominal` tracks; scheduler validates and forwards cue fields. `BuildCuedDwellRequests` never passes the radar's own handle as `Target`.
- **World persistence & determinism**: all pools/rings preallocated and wired into `CopyMultiBodyTo`, `CloneForScratch`, `CaptureSnapshot`/`TryRestoreSnapshot`, `WriteMultiBodyHash`, `ClearFusionSlot`, and `#if SIM_INVARIANTS` (`CheckFusionInvariants`).

## Final verification evidence (commit `19823207fe93ce18decf30f97cb7853ddd6d47c7`)

- `dotnet format --verify-no-changes --no-restore`: PASS (exit 0).
- `dotnet build -c Release --nologo -v:minimal`: PASS — 0 warnings, 0 errors.
- Release runner `dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll SimTests/bin/Release/net8.0/SimTests.dll`: `RESULT total=1039 passed=1035 failed=0 skipped=4 xunit_seconds=55.134 wall_seconds=55.205` (+38 tests vs. 1,001-test baseline; all pre-existing tests pass).
- `dotnet build -c Release -p:SimInvariants=true --nologo -v:minimal`: PASS — 0 warnings, 0 errors.
- SimInvariants runner: `RESULT total=1045 passed=1041 failed=0 skipped=4 xunit_seconds=53.02 wall_seconds=53.117`.
- Restored normal Release build (`dotnet build -c Release`): PASS — 0 warnings, 0 errors.
- `dotnet run --project SimCli -c Release -- verify-configs configs/`: PASS — `atmospheres=1 terrains=1 config-set-hash=0x0e611e8b752f5590 airframes=3` (`configs/` untouched).
- Allocation/determinism: `SimWorldFusionRunsZeroAllocWithTwinDeterminismCloneAndSnapshotParity` verifies `0 B` / `0 Gen-0` over 1,000 warmed ticks with active IRST/RWR `BearingTrack`s, 3-ship Link-16 mesh, triangulation, OOSM + Fast CI, and cued radar dwells; bit-identical twin `ComputeStateHash`, `CloneForScratch` isolation, and `CaptureSnapshot`/`TryRestoreSnapshot` parity (schema `18u`). `TriangulationAndBearingPoolWarmPathsAllocateZeroBytes` and `DatalinkPacketRingWarmEnqueuePopHasZeroAllocations` also assert `0 B`.

## Review findings resolved across rounds

| Round | Finding | Resolution |
| --- | --- | --- |
| 1404 #1 | Promoted bearing slots never associated/recycled, exhausting fixed pool | `BearingTrackPool.Update` associates into promoted slots and preserves promotion/range/confidence state; `PromotedBearingTrackReusesSlotAcrossRepeatedUpdatesWithoutExhaustingPool` covers 30 updates in a capacity-4 pool. |
| 1404 #2 | Strobe sharing bypassed datalink connectivity, relay, LOS and MADL FOR | `RunFusionTriangulation` builds symmetric same-faction connected clusters via `CanShareDatalinkLink` (`CanExchange`, `HasLink` with RF horizon/terrain/MADL FOR, live same-faction relay). |
| 1404 #3 | Datalink ESM emission was an unused pure helper | `StepFusionDatalinks` calls `EmitDatalinkEsmIntercepts`, feeding opposing RWR bearing pools and `RwrDetected` events; fixed RF band bitmask `(uint)det.Band` in RWR feeding too. |
| 1404 #4 | No coalition/network membership gate on world datalink/strobe sharing | `CanShareDatalinkLink` requires same `slotFaction` for direct links and relay nodes; cross-faction Link-16 test asserts 0 packets and 0 triangulated tracks. |
| 1404 #5 | Voice GCI and Cold War Link-4A sent full 3D kinematic packets | Era-limited senders emit quantized position-only packets (`HasValidRange = false`, zero velocity/acceleration, SA variance); test asserts payload and `PacketsFused == 0`. |
| 1404 #6 | Cued dwell requests used the radar platform's own handle as `Target` | `BuildCuedDwellRequests` uses `default` for blind bearing tracks and `trk.LastTargetHint` for radar tracks; test asserts never self handle. |
| 1404 #7 | `ApertureScheduler` accepted unordered or zero-max cue range gates | Scheduler validates `MinRangeM > 0` requires `MaxRangeM >= MinRangeM`, `FullInstrumentedRange` requires `MaxRangeM > 0`, and consistent `RangeGate`; covered by `ApertureSchedulerRejectsInconsistentCueRangeGates`. |
| 1404 #8 | `FastCi` XML remarks misstated regularization scaling | Corrected XML remarks and `Docs/CONTRACTS.md` to document `eps * S^2` for covariances and `eps / S^2` for fused information matrix. |
| 1406 #1 | ESM interception suppressed unless a friendly receiver enqueued a packet | `senderTransmitted` is set when a valid burst is transmitted on cadence, independent of friendly delivery; lone Link-16 test asserts `PacketsSent == 0` yet ESM detected. |
| 1406 #2 | Datalink ESM injection bypassed RWR receiver pattern, band, sensitivity, damage gates | Added damage (`AirframeDestroyed | EwOffline`), passband, tuning, mount pose/elevation, antenna gain, and one-way Friis `MinDetectableSignalW` checks. |
| 1406 #3 | Relay path skipped compatibility and used sender spec for both legs | Relay loop checks `CanExchange(senderSpec, relaySpec) && CanExchange(relaySpec, receiverSpec)` and passes `relaySpec` to the second `HasLink` leg. |
| 1408 #1 | Datalink ESM injection ignored RWR frequency tuning window | Added `|sender.CenterFrequencyHz - rwr.CenterFrequencyHz| <= rwr.BandwidthHz * 0.5` gate and detuned same-passband L-band RWR negative-control fixture/assertion. |

## Knowledge to record

- `Docs/CONTRACTS.md` §"Phase 4D-2 Cross-Domain Fusion" is the authoritative API, math, persistence, and world-wiring contract for `BearingTrackPool`, `TriangulationKernel`, `FastCi`, `OosmPropagator`, `DatalinkKernel`/`DatalinkPacketRing`, `CrossDomainCueing`, and `ApertureScheduler` cue pass-through.
- `FastCi.TryInvertSpdCore(..., isInformationMatrix: true)` must use inverse-scale regularization `eps / S_i^2` when inverting the fused information matrix `Y_f`; using covariance-scale `eps * S_i^2` (`+0.01 m^2` on position diagonals) collapses fused position estimates toward the origin.
- Triangulation angular-rate resolution (`|v| <= 1200 m/s`) applies to unique as well as ambiguous 2-ship pairings.
- Promoted bearing tracks remain in the fixed pool and must continue associating into their slot; promotion must not permanently consume pool capacity.
