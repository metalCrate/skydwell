# R2-D-4 RWR/ESM Receiver Beam Pattern and Boresight Note

Status: **verified partial slice** as a further RWR/ESM physical-intercept slice in Phase 3E batch
B21 (review #675 approved `7640faf`, findings none). This B21 slice covers only the directional
receiver pattern and boresight; explicit elevation blind zones/azimuth-only were added in B22
(R2-D-5), noisy IFM/PDW measurement quality in B23 (R2-D-6), and identity-free EW latching in B24
(R2-D-7). Reference RWR/ESM and EW-pod assets still author full-sphere patterns (`HalfBeamwidthRad = pi`).

## Problem

The one-way RWR/ESM kernel always applied `rwrRx.Antenna.MainlobeGainLin` regardless of arrival
direction, while `RfCulling.FilterEmissionsCore` checked the receiver aperture only as a culling
gate but still cached mainlobe-gain power for off-axis arrivals. A directional receiver asset would
therefore overstate off-axis intercept sensitivity, and the world-provided RWR/EW boresight was
used for culling but not for received power.

## Model

- `RfCulling.ComputeReceiverGainTowardEmitter(in RfReceiverSpec receiver, Vec3d receiverBoresightWorld,
  Vec3d emitterPosM, Vec3d receiverPosM)`: full-sphere patterns (`HalfBeamwidthRad >= pi - 1e-9`)
  return `MainlobeGainLin`; otherwise the normalized receiver→emitter vector is dotted with the
  normalized receiver boresight and mainlobe gain applies only inside `HalfBeamwidthRad`, else
  absolute `SidelobeGainLin`. Missing/non-finite boresight or coincident positions fall back to
  sidelobe. Public kernel validation requires a finite nonzero boresight; the helper normalizes it
  before the cone test (non-unit vectors such as `(2,0,0)` are accepted and normalized). The
  defensive sidelobe fallback applies to direct helper calls with unvalidated zero/non-finite
  boresight or coincident positions.
- **RWR/ESM direct kernel:** public `EvaluateRwrEsm` gains an overload taking
  `Vec3d rwrBoresightWorld`; the legacy overload without boresight keeps local `+X` as documented
  default (orientation-independent for full-sphere reference assets). Direct power now uses
  `ComputeReceiverGainTowardEmitter` in addition to the B20 emitter transmit pattern, so both ends
  of the one-way link are directional.
- **Prevalidated world path:** internal `EvaluateRwrEsmPrevalidated` also takes
  `rwrBoresightWorld`. `RfCulling.FilterEmissionsCore` computes the actual receive gain/pattern
  power for the final MDS/aperture decision and writes that actual power (not the mainlobe upper
  bound) into the surviving RWR power cache; MDS-stage culls still count under
  `CulledByAperture` for directional receivers. `SimWorld.Rf` passes the mount/attitude-derived
  `rwrBoresight` and `ewBoresight` to both culling and kernel, so the RWR and EW-pod receivers use
  their actual pointing.
- **Full-sphere assets:** reference RWR/ESM and EW-pod receivers have `HalfBeamwidthRad = pi`, so
  behavior/digests are unchanged for shipped assets. Authored directional RWR assets (any
  `half_beamwidth_rad < pi`) now receive mainlobe gain only inside their cone. This B21 slice did not yet
  represent explicit elevation masks or azimuth-only quadrants; those were added by R2-D-5 (B22),
  PDW measurement quality by R2-D-6 (B23), and identity-free EW latching by R2-D-7 (B24).

## Verification

- `FrontEndEccmTests.RwrDirectionalReceiverUsesBoresightPatternForIntercept`: directional RWR
  receiver main100/sidelobe1/half-beam0.1 rad, emitter aimed at the RWR; boresight toward emitter
  gives SINR 100x the same emission with boresight orthogonal (sidelobe). Both links detected.
- `RfCullingTests.DirectionalRwrPrevalidatedCacheUsesReceiverBoresightPattern`: directional RWR
  cache on-axis vs off-axis boresight powers differ by exactly 100x; public direct kernel with the
  same two boresights gives the same 100x SINR ratio; prevalidated kernel consuming the on-axis
  cache reproduces direct SINR within 1e-12.
- Existing full-sphere RWR/EW fixtures and Pk digest remain unchanged.
- Lead gate: format pass; Release 0w/0e; full standard 492/488/0/4 (one cold first-run allocation
  flake in unrelated `AerodynamicTablesTests.EvaluationDoesNotAllocate` 992 B; isolated rerun and
  full rerun both pass with 0 bytes); SIM_INVARIANTS 494/490/0/4; config hash
  `0xf2e7be50c99d562e` unchanged; Pk digest `0xae489b757e6733c4` unchanged, alloc/timing PASS
  (1004.2 ms); analyzer fixtures pass; benchmark n=130 radars on mean 1.089 ms, p50 1.040,
  p99 1.786, max 8.516, alloc 15,144 B; radars off mean 0.130, p50 0.126, p99 0.192, alloc
  4,640 B, gen0=0.
