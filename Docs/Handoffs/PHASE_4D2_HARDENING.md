# Phase 4D-2 Hardening — Honest IRST/LRF Tick Gating, Source Timestamps, OOSM Ordering and World Exit Gates

Status: current — implementation and verification gates complete; independent Moldarium review round 3 pending after fixing round-2 findings.

## Scope and baseline

- Objective: `phase-4d2-hardening`, registered at Moldarium event `1415` and approved at event `1416`; criteria `c1_irst_silent_tick_and_lrf_promotion`, `c2_world_rumor_oosm_and_expiry_timestamps`, `c3_oosm_assoc_radarless_and_low_fixes`, `c4_world_and_exit_gate_tests`, `c5_docs_gates_and_review`.
- Baseline: `main@5bc51a9` (Phase 4D-2 acceptance and handoff). Work is on `main`; do not push.
- Scope: production fixes in `SimCore/SimWorld.Fusion.cs` and `SimCore/TrackerAndFusion.cs`; world/exit-gate tests in `SimTests/Phase4D2HardeningTests.cs`, `SimTests/Phase4D2TrackerLowLevelTests.cs`, `SimTests/Phase4D2CueingTrackerWorldTests.cs`, and `SimTests/Phase4D2BearingTriangulationTests.cs`; contract wording in `Docs/CONTRACTS.md`. `configs/` is untouched.

## Production changes

### c1 — IRST silent-tick gate and persistent LRF promotion

- `SimWorld.Fusion.cs` `FeedIrstToBearingPools` now returns to the next slot whenever `IrstDiagnostics.FrameExecuted` is false. A silent cadence tick carries forward `irstStates[i].LastDetection` only for diagnostics; it is never re-ingested into the bearing pool or radar tracks.
- Valid executed `has_lrf` frames with `MeasurementMask.Range`, positive `RangeM`, and `LrfFalseShortReturn == false` call `BearingTrackPool.TryPromoteWithActiveRange`; the returned `Track3D` is no longer discarded. `PersistPromotedTrackSlot` updates an existing local radar track within 5 km in place (preserving `TrackId`, `ContributorMask`, and `LastFusedTick`) or allocates the first dropped slot with a new track ID from the radar slot counter and writes the promoted estimate through `TrackerAndFusion.WriteTrack3D`.
- A blind LRF shot or terrain/cloud-short return is never promoted on its executed tick (`diag.Detected == false` or `LrfFalseShortReturn == true`) or on the following silent tick (skipped before any `LastDetection` read). Repeated valid LRF frames on an already-promoted bearing track fall back to bearing-only updates of the radar track.

### c2 — Source timestamps through cyclic datalink meshes

- `StepFusionDatalinks` now stamps outgoing packets with `TimestampS = trk.LastDetectionTimeS` and `TimestampTick = round(LastDetectionTimeS / Dt)` (clamped to the current tick), not `LastUpdateTimeS` which advances on every coast prediction. `LastDetectionTimeS` is the last true measurement (onboard radar, passive IRST update, LRF, or a preserved datalink source).
- Outgoing packets carry a separate `DatalinkTrackPacket.StateTimestampS`: `simTimeS` for radar tracks (their `PositionM`/`VelocityMps` are predicted to send time) and the bearing measurement time `LastUpdateTimeS` for radar-less promoted-track packets. Kernel callers with `StateTimestampS == 0` keep the legacy behavior of propagating from `TimestampS`; negative and NaN state timestamps are rejected. `StateTimestampS` is in-memory state: snapshots copy packet structs by value, while `WriteDatalinkPacketHash` is a hash-only deterministic digest stream with no reader or persisted format version (a comment in `SimWorld.Fusion.cs` documents this).
- `TrackerAndFusion.WriteTrack3D` gains an optional trailing `stateTimeS`: `LastUpdateTimeS = stateTimeS` and `LastDetectionTimeS = track.TimestampS`. Legacy explicit-promotion callers that omit `stateTimeS` keep the prior both-equal behavior. World fusion and adoption pass `stateTimeS = simTimeS`.
- In `ReceiveDatalinkPackets`, the local snapshot is stamped with `LastDetectionTimeS` / its derived tick, and the OOSM-propagated track is stamped with the original `packet.TimestampS` / `packet.TimestampTick` before Fast CI. The fused `TimestampS` is the newer of local and incoming source timestamps; adoption uses the packet source timestamp. `LastDetectionTimeS` is therefore never overwritten with `simTimeS` on datalink-only fusion/adoption, while `LastUpdateTimeS` remains the current state time.
- `FastCi.ShouldSkipFusion` sees raw source ticks, OOSM staleness ages from the preserved source timestamp (`6 s` fighter, `15 s` AWACS/GCI), and `TrackerAndFusion.Step` coast-to-drop expiry uses `LastDetectionTimeS`, so dead tracks eventually drop in a silent cyclic mesh. `OosmPropagator.TryForwardPropagate` propagates kinematics from `StateTimestampS` to `currentTimeS` while rejecting stale packets by `TimestampS` age; a coasted packet is therefore advanced only over its actual link/state delay, not twice from its older source time.

### c3 — OOSM ordering, radar-less datalinks, and low-level tracker fixes

- `ReceiveDatalinkPackets` now runs `OosmPropagator.TryForwardPropagate` to `simTimeS` before spatial association and discards stale packets immediately (`PacketsDroppedStale`). Local-track association compares against the propagated `PositionM`; stale packets never touch a local track.
- `StepFusionDatalinks` no longer skips a platform solely because `slotRadars[slot]` is null. Radar-less platforms can receive era-limited SA packets (`VoiceGciWw2`, `ColdWarGciLink4`, still excluded from 3D fusion/OOSM) and can receive Link16/MADL 3D tracks; radar-less listeners with no `TrackSlot` storage promote a matching unpromoted bearing track through `BearingTrackPool.TryPromoteFromDatalink` against the OOSM-propagated state. Radar-equipped receivers also evaluate that gate for their own unpromoted bearing tracks. Radar-less platforms can also originate packets from an active nominal promoted bearing track with a valid range through `BearingTrackPool.TryGetPromotedTrack3D`; that state is anchored at `LastUpdateTimeS`, so `StateTimestampS = TimestampS = LastUpdateTimeS` and the receiver OOSM-propagates from the bearing measurement time. A live radar-less relay node participates in Link16 2-hop routes when `CanExchange` and both leg LOS checks pass.
- `WriteTrack3D` zeroes non-applicable axes for non-IMM tiers (`AlphaBeta`: acceleration `X[6..8]`; `RawBlip`: velocity `X[3..5]` and acceleration `X[6..8]`) so `AssertTrackInvariants` never sees stale tier axes after LRF promotion or datalink import.
- `ApplyAngularScalarUpdate` recomputes the sensor-relative position vector and range after the azimuth scalar update before linearizing and applying the elevation scalar update; radial variance restoration remains anchored to the original LOS.

## Tests added or strengthened

- `SimTests/Phase4D2HardeningTests.cs`:
  - `ThreeNodeSilentCyclicMeshSuppressesRumorKeepsCovarianceAndExpiresTracks`: live 3-node Link16 cyclic mesh, then radar silence across 8 s; asserts `PacketsSkippedRumor` grows, covariance SPD/non-collapsing/growing, `LastDetectionTimeS` frozen while `LastUpdateTimeS` advances, pending coasted packets have `StateTimestampS > TimestampS + 0.5` and survive a snapshot capture/restore round trip, `PacketsDroppedStale > 0` after the 6 s cutoff (fixture drop threshold 9 s), and all three nodes have zero active tracks after the drop threshold.
  - `ValidLrfPromotionWritesRadarTrackSlotAndSilentTicksDoNotReingestLastDetection`: an off-axis radar emitter first creates an RWR bearing track (ID 1), so the executed LRF frame creates the promoted IRST bearing track (ID 2) and allocates radar `TrackSlot` ID 1 from the radar counter; the following silent tick leaves bearing `UpdateCount`, `DeltaSPerpM`, `LastUpdateTimeS`, angular covariance, and range unchanged while the track coasts with `LastDetectionTimeS` preserved.
  - `LrfFalseShortReturnNeverPromotesOnExecutedOrFollowingSilentTick`: blind STT LRF terrain return; asserts `LrfFalseShortReturn`, stale `LastDetection` retaining `Range` on the next silent tick, and zero bearing/radar tracks on both ticks.
  - `Link16TwoHopRelayCarriesTracksBetweenBeyondHorizonEndsAndFailsWithoutLiveRelay`: radar-equipped A/C separated by 1,200 km at 8 km altitude (beyond the 4/3-Earth horizon), live radar-less midpoint relay B, and out-of-LOS relay negative control with zero packets.
  - `RadarLessSingleShipIrstRwrWorldCreatesOnlyUnpromotedBearingTracks`: radar-less IRST+RWR ship with zero track capacity/slots, unpromoted IRST and RWR bearing tracks only.
  - `RadarLessIrstFighterPromotesBearingTrackFromLink16Datalink`: radar-less IRST fighter receives a 3D Link16 packet and its unpromoted IRST bearing track becomes promoted with the datalink range while remaining radar-slot-less; it then originates Link16 packets from that promoted track to a second radar-less listener (asserting `PacketsSent > 0`, `PacketsReceived > 0`, pending-packet `StateTimestampS == TimestampS`, and that the sender's own contributor bit `1UL << receiver.Index` is set), with zero 3D fusion on either radar-less node.
  - `ColdWarGciLink4HubReachesRadarlessFightersButPeerFightersAreBlocked`: AWACS/GCI hub SA packets received by two radar-less fighters with zero fusion, plus radar-equipped peer fighters exchanging zero packets.
  - `NonLevelPitchedBankedIrstConvertsFrdToEnuAndCuesWorldBearing`: non-level yaw/pitch/roll IRST platform with a non-coplanar body target; asserts world bearing matches geometry, differs from body-frame detection angles, and generates matching `CrossDomainCueing` dwell requests.
- `OosmPropagatesFromStateTimestampWhileStalenessAgesFromSourceTimestamp`: kernel-level proof that a packet with state at `t=2.0 s` and source at `t=0.0 s` propagates `0.5 s` to `t=2.5 s` (not `2.5 s`), that its source timestamp still expires at the 6 s fighter cutoff, that `StateTimestampS == 0` keeps legacy propagation, and that state time older than source time, negative, or NaN is rejected.
- `SimTests/Phase4D2TrackerLowLevelTests.cs`: `WriteTrack3D` tier axis zeroing plus state/source timestamp separation for `AlphaBeta`/`RawBlip` (including `Step` under `SIM_INVARIANTS`), and `ApplyBearingOnlyUpdate` elevation error `< 0.05 rad` after a large azimuth correction where stale `rel` would leave a large error, with radial variance preserved and covariance SPD.
- `SimTests/Phase4D2CueingTrackerWorldTests.cs`: `WorldFusionEnforcesCoalitionConnectivityMadlForEraPayloadsEsmAndCueTargets` now makes mA/mB transmit real MADL packets, adds a Ku-band (15 GHz) RWR fixture, and asserts off-axis blindness vs. on-axis bearing-track detection and `EventCode.RwrDetected` events. Fixture tracker drop threshold is 9 s so the 6 s OOSM stale window is observable before expiry.
- `SimTests/Phase4D2BearingTriangulationTests.cs`: direct `BearingTrackPool.TryPromoteFromTriangulation` test for promotion outputs, `TentativeGhostAmbiguous`/`Nominal` preservation, invalid/out-of-range/already-promoted rejection, and slot metadata.

## Verification evidence (normal Release and SimInvariants)

| Gate | Command | Result |
| --- | --- | --- |
| Formatting | `dotnet format --verify-no-changes --no-restore` | exit 0 (workspace-load warning only) |
| Release build | `dotnet build -c Release --nologo -v:minimal` | 0 warnings, 0 errors |
| Release runner | `dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll SimTests/bin/Release/net8.0/SimTests.dll` | `RESULT total=1052 passed=1048 failed=0 skipped=4 xunit_seconds=53.755 wall_seconds=53.828` |
| Invariants build | `dotnet build -c Release -p:SimInvariants=true --nologo -v:minimal` | 0 warnings, 0 errors |
| Invariants runner | same runner after invariants build | `RESULT total=1058 passed=1054 failed=0 skipped=4 xunit_seconds=54.514 wall_seconds=54.602` |
| Restore normal Release | `dotnet build -c Release --nologo -v:minimal` | 0 warnings, 0 errors |
| Config gate | `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/` | `atmospheres=1 terrains=1 config-set-hash=0x0e611e8b752f5590 airframes=3` |

The 4 skipped tests are the existing shared-table CSV reference tests (`SKYDWELL_REFERENCE_ROOT` unset). The hardening pass adds 13 test cases over the 1,039-case Phase 4D-2 baseline (1,052 normal; 1,058 with invariants compiled). One earlier full invariants run hit a transient `Apg66ConfigTests.MountedApg66RwsMprfAndLprfSwitchCleanlyWithZeroWarmAllocations` failure (9864 B); the isolated APG-66 suite and the immediately rerun full suite both passed with zero failures, consistent with a JIT/concurrent-load allocation flake unrelated to the fusion changes.

## Independent review history

- Original Phase 4D-2 acceptance: rounds `1404` → `1405` (8 findings), `1406` → `1407` (3), `1408` → `1409` (1), `1410` → `1411` (approved, zero findings) on reviewed SHA `19823207fe93ce18decf30f97cb7853ddd6d47c7`; reports preserved under `Docs/Handoffs/review-*.md`.
- Round 1: committed SHA `4387c4a645644204a6881fbeaf3036d1ad11ac0b`; request `1428`; run `b249347dec534a239c5bb5acbca02f77`; outcome `1430`; verdict **changes_requested** (4 findings: 1 high, 1 medium, 2 low); report preserved at `Docs/Handoffs/review-1428-b249347dec534a239c5bb5acbca02f77.md`.
- Round-1 fixes: added `StateTimestampS` and state-time OOSM propagation; radar-less promoted-track origination; independent-ID LRF assertion using a prior RWR track; initial-azimuth geometry assertion.
- Round 2: committed SHA `9767bad2c0a43cfcfed5ca98bdd66a50201e8a40`; request `1434`; run `6a70503b074748d2b1770cd291456591`; outcome `1435`; verdict **changes_requested** (3 findings: 1 high, 2 low); report preserved at `Docs/Handoffs/review-1434-6a70503b074748d2b1770cd291456591.md`.
- Round-2 fixes: documented `WriteDatalinkPacketHash` as a hash-only stream with no reader/schema (and added a snapshot-roundtrip check for `StateTimestampS`); rejected NaN/negative `StateTimestampS` before the legacy-zero fallback; asserted the sender's own contributor bit in the radar-less origination test. Full gates rerun on the fixed working tree; round-3 independent review is pending the fix commit SHA.

## Knowledge to record

- `Docs/CONTRACTS.md` §"Phase 4D-2 hardening pass (post-acceptance)" is the authoritative contract for silent-tick IRST gating, LRF TrackSlot persistence, source-vs-state timestamp separation, OOSM-before-association ordering, radar-less datalink participation, and lower-tier tracker invariants.
- `TrackSlot.LastUpdateTimeS` is state time (advances on coasting); `LastDetectionTimeS` is the source measurement timestamp used for outgoing packets, staleness aging, and coast-to-drop expiry. Datalink-only fusion must never refresh `LastDetectionTimeS` to `simTimeS`.
- `DatalinkTrackPacket.TimestampS`/`TimestampTick` are source provenance; `StateTimestampS` is the time the carried kinematic payload is valid (`simTimeS` for coasted radar packets, bearing update time for radar-less promoted tracks, `0` falls back to `TimestampS`, negative/NaN rejected). OOSM propagation uses the state timestamp; rumor suppression and stale cutoffs use the source timestamp. `StateTimestampS` is in-memory only; `WriteDatalinkPacketHash` is a hash digest, not a snapshot serializer, so no reader/schema bump is required.
- Radar-less platforms originate packets from nominal promoted bearing tracks with valid range via `BearingTrackPool.TryGetPromotedTrack3D`; their promoted state is anchored at `LastUpdateTimeS`, so they send `StateTimestampS = TimestampS = LastUpdateTimeS` and receivers OOSM-propagate from there.
- A silent `IrstDiagnostics.FrameExecuted == false` tick must never be fed into `BearingTrackPool`; `irstStates[i].LastDetection` can retain an LRF false-short range after `LrfFalseShortReturn` resets on the next tick.
