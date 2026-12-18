# ARH Active-Seeker INS-Cued Acquisition Basket Note

Status: **Closed (v1-complete) for audit #8 / R3-X ARH basket work** under the scoped decision in
[PHASE_3E_B1_B77_EVALUATION.md](../Reports/PHASE_3E_B1_B77_EVALUATION.md). Retained verified
work: Phase 3E batch B34 added the optional INS/datalink-cued acquisition basket
(review #760 approved `818deba`, findings none), extended by B35 basket hardening
(Coasting-track eligibility, passive-SARH API rejection, precise exception parameter names and
precedence tests; review #764 approved `49cd6bd`, findings none). The active ARH seeker now has an
optional acquisition basket that replaces the first-Firm fallback when installed; Firm **or
Coasting** tracks are eligible using the same extrapolation/drop checks, passive SARH ordnance is
rejected at basket installation with `InvalidOperationException`, and invalid basket arguments
report their own parameter name. This satisfies the accepted v1 capability. The seeker still uses
the full radar `TrackSlot`/IMM tracks owned by the missile's onboard radar rather than a dedicated
lightweight active-seeker tracker, has no authored basket/datalink coupling or INS error model in
YAML, and adds no multi-target cue ambiguity beyond nearest-angle selection; cue installation is
an explicit runtime API. Those limitations are explicitly deferred post-v1 refinements, not
implemented by this closure.

## Problem

An active-radar (ARH) missile with `SetOrdnanceActiveSeeker(handle, true)` and no explicit
`seekerTrackId` took the designated radar track id or, when that was zero, the **first Firm track
slot** of its own onboard radar regardless of where the INS/datalink cue predicted the target.
Any Firm track elsewhere in the scan volume could capture the seeker.

## Model

- `SeekerAcquisitionBasket(Vec3d CuePositionM, Vec3d CueVelocityMps, double MaxRangeM,
  double MaxAngleRad, double CueTimeS)` is a public value record. The cue position is propagated
  linearly with the cue velocity to the query time: `cueNow = CuePositionM + CueVelocityMps *
  (queryTimeS - CueTimeS)`.
- `TrackerAndFusion.SelectBasketTrack(ReadOnlySpan<TrackSlot> tracks, double queryTimeS,
  Vec3d sensorPosM, in SeekerAcquisitionBasket basket, in TrackerConfig config)` returns the
  `TrackId` of the **Firm** track with the smallest angle between the sensor-to-track vector and
  the sensor-to-propagated-cue line of sight, subject to track slant range `<= MaxRangeM` and
  angle `<= MaxAngleRad` (with a `1e-12` rad tolerance). Exact angle ties keep the lowest track
  index. Tentative and Dropped tracks are excluded; Coasting tracks use the same bounded-decay
  extrapolation and drop checks as weapon queries. When no track qualifies (or the cue lies at the
  sensor), it returns zero. Invalid geometry, non-positive range, angle outside `(0, pi]`,
  non-finite inputs or `queryTimeS < CueTimeS` throw `ArgumentOutOfRangeException`; track
  estimates use the existing `QueryOrdnanceTrackEstimate` extrapolation and drop thresholds.
- Runtime API on `SimWorld`:
  - `SetOrdnanceActiveSeekerBasket(EntityHandle ordnance, Vec3d cuePositionM, Vec3d
    cueVelocityMps, double maxRangeM, double maxAngleRad)` validates a live guided ordnance with
    an onboard radar and finite geometry/bounds, timestamps the cue at the current `Tick * Dt`,
    and stores it for that ordnance. Passive SARH ordnance (a SARH seeker) is rejected with
    `InvalidOperationException` like `SetOrdnanceActiveSeeker`; missing onboard radar is an
    `ArgumentException`; non-finite cue position/velocity, non-positive range or angle outside
    `(0, pi]` report `cuePositionM`/`cueVelocityMps`/`maxRangeM`/`maxAngleRad` respectively.
  - `ClearOrdnanceActiveSeekerBasket(EntityHandle ordnance)` removes it.
  - `SetOrdnanceActiveSeeker(...)` always clears any installed basket (install the basket after
    enabling the active seeker).
- World selection in `SimWorld.Rf` barrier 5: when the active seeker has no explicit
  `seekerTrackId`/designated id and a basket is installed, the selector runs against the
  missile's own radar tracks with the missile radar's actual sensor pose
  (`ComputeSensorPose` of the onboard radar mount) and `TrackerConfig`; a zero result leaves the
  ordnance track invalid for that tick instead of falling back to another Firm track. With no
  basket installed, the legacy designated/first-Firm fallback is unchanged.
- **State/snapshot schema 15 at B34 (current schema 16 since B37 adds own-ship sensor error state):** the six basket arrays (cue position, cue velocity, cue time,
  max range, max angle, valid flag) are allocated per entity slot, cloned in `CloneForScratch`,
  copied by `CopyRfTo`, cleared in `ClearSoaSlot`, and written in `WriteRfHash` (valid flag always,
  geometry only when valid). `MultiBodySchemaVersion` moved `14 -> 15`; the SARH snapshot test
  assertion was updated `14 -> 15` (D2 layout change). Old snapshots are rejected by the schema
  check. Reference assets, config hash, Pk digest and all non-basket run behavior are unchanged.
- **Deferred post-v1 refinements (not implemented by this v1 closure):** dedicated lightweight
  active-seeker tracker option (ARH still uses the onboard radar's full `TrackerAndFusion`
  tracks/IMM), authoring/automatic INS cue from datalink/launcher track or INS error injection,
  and multi-target cue ambiguity beyond nearest-angle selection (Coasting tracks are included in
  basket selection by B35).

## Verification

- `SeekerBasketTests.BasketSelectsClosestFirmTrackInsideAngleAndRangeAroundPropagatedCue`:
  sensor at origin, cue `(1000,0,0)` moving `+100 m/s` Y from t=1 to t=2; among Firm tracks at
  `(1000,260,0)`, `(1000,80,0)`, Tentative `(1000,100,0)`, `(1000,500,0)` and
  `(2000,100,0)`, selects track 2 (~0.02 rad) rather than track 1 (~0.159 rad) or tentative
  track 3; a 0.01 rad cone rejects track 2 (about 0.02 rad), while a 0.18 rad cone accepts
  track 1 when it is the only track; cue propagation selects track 7 at t=2 (cue at Y=100,
  angle ~0.095 rad inside 0.1) but not at t=1 (cue at Y=0, angle ~0.192 rad); range exactly at
  1500 m passes while 1499 m rejects; equal-angle tracks choose the lower index; invalid
  range/angle/query-before-cue throw.
- `MultiBodyRfCombatTests.ActiveOnboardSeekerTracksTargetWithoutLauncherBinding` extended: after
  normal active-seeker acquisition, a basket far from the only Firm track suppresses acquisition
  (`Valid=false`), a basket around the predicted target position/velocity restores it, snapshot
  schema 15 restores into scratch with identical state hash, explicit `seekerTrackId` and radar
  `DesignatedTrackId` each take precedence over an installed far basket, clearing the basket
  restores the legacy first-Firm fallback, and zero-range/zero-angle baskets throw.
- `SarhSeekerTests.SarhWorldSnapshotScratchHashInvariantsAndZeroAllocation` now also asserts that
  installing an active-seeker acquisition basket on a passive SARH missile throws
  `InvalidOperationException`.
- `SeekerBasketTests` additionally covers Coasting-track eligibility (a Coasting track at the
  cue is selected while Dropped/Tentative alternatives are excluded).
- B34 lead gate: format pass; Release 0w/0e; SeekerBasketTests 1/1 and active-seeker world test
  pass; full standard 513/509/0/4; SIM_INVARIANTS 515/511/0/4; config hash unchanged
  `0xf2e7be50c99d562e`; Pk digest `0xae489b757e6733c4` unchanged, allocation/timing PASS 844.8 ms;
  analyzer fixtures pass; benchmark on mean 1.091 ms, p50 1.024, p99 1.828, allocation
  17,008 B on / 3,712 B off, gen0=0.
- B35 lead gate: format pass; Release 0w/0e; SeekerBasketTests, active-seeker world test and
  SARH snapshot test pass; full standard 513/509/0/4; SIM_INVARIANTS 515/511/0/4; config hash
  unchanged; Pk digest unchanged, allocation/timing PASS 809.7 ms; analyzer fixtures pass;
  benchmark n=130 radars on mean 1.073 ms, p50 1.018, p99 1.741, max 7.990, allocation
  15,144 B; off mean 0.131, p50 0.126, p99 0.203, allocation 4,640 B, gen0=0.
