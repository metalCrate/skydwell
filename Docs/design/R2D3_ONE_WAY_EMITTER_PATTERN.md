# R2-D-3 One-Way Emitter Beam Pattern Note

Status: **verified partial slice** as the first RWR/ESM physical-intercept slice in Phase 3E batch
B20 (review #668 approved `8eee96c`, findings none). This B20 slice covered only the one-way
emitter beam pattern; later batches completed receiver pattern/boresight (B21), elevation blind
cones and azimuth-only (B22), noisy IFM/PDW measurement quality (B23) and identity-free EW
latching (B24). Audit #12 is fully verified at B23; #24 is pending B24 approval.

## Problem

One-way intercept power (RWR/ESM and jammer pre-filtering) used `RfEmission.ErpW`, which always
applies the emitter's mainlobe gain regardless of where its beam points. A radar illuminating a
different direction was therefore intercepted at full mainlobe strength, eliminating realistic
20-40 dB sidelobe attenuation.

## Model

- `RfCulling.ComputeEmitterGainTowardReceiver(in RfEmission emission, Vec3d receiverPosM)` is the
  shared one-way transmit-pattern helper: a full-sphere pattern (`HalfBeamwidthRad >= pi - 1e-9`)
  returns `MainlobeGainLin` for every direction; otherwise the normalized `BeamDirection` is
  dotted with the unit emitter-to-receiver vector and the mainlobe gain applies only when
  `dot >= cos(HalfBeamwidthRad)`, else the absolute `SidelobeGainLin` applies. Missing, zero or
  non-finite aiming vectors, or coincident positions, fall back to the sidelobe gain (never
  isotropic mainlobe ERP).
- **RWR/ESM direct kernel:** public `FrontEndReceiver.EvaluateRwrEsm` has no chaff parameter and
  computes one-way received power as `PeakPowerW * emitterGain * rwrRxGain *
  (lambda/(4*pi*R))^2 / (rwrLoss * L_atm * emitter.SystemLossLin)`; the previous direct formula
  used `ErpW = PeakPowerW*MainGain/SystemLoss` with unit transmit gain. A radar aimed at the RWR is
  received at mainlobe strength; an off-axis or unaimed emission is attenuated by
  `SidelobeGainLin/MainlobeGainLin` (e.g. 1000/10 = 20 dB in the regression). `L_chaff` is not
  applied by the direct kernel; it enters only the prevalidated world/jammer paths described below.
- **Pre-validated world path:** `RfCulling.FilterEmissionsCore` computes the same actual emitter
  gain for its free-space/atmosphere/MDS checks and writes the resulting received power into the
  RWR precomputed cache consumed by `EvaluateRwrEsmPrevalidated`. Thus world RWR intercepts and
  direct kernel calls agree, and a beam aimed away whose true sidelobe link is below MDS is culled
  at the MDS stage rather than surviving on mainlobe ERP. For the prevalidated RWR cache the
  one-way power includes `rwrLoss * L_atm * L_chaff` (chaff extinction supplied by the world
  `chaffClouds` span) and `emitter.SystemLossLin`; only the direct-public kernel omits chaff.
  Existing full-sphere/isotropic test
  emitter patterns (`HalfBeamwidthRad = pi`) keep mainlobe gain everywhere.
- **Shared jammer pattern:** the two-way radar noise-jammer path now calls the same helper for
  jammer transmit gain toward the victim radar, replacing the duplicated local aiming code with
  identical semantics. Its existing B10 tests remain green.
- **Completed in later batches:** RWR receiver pointing/boresight and directional pattern (B21),
  elevation blind cones and azimuth-only flag (B22), noisy IFM/PDW measurement quality (B23), and
  identity-free EW latching by measured RF/bearing with `LatchedEmitter` removed (B24). Reference
  assets remain full-sphere/ideal by choice.

## Verification

- `FrontEndEccmTests.RwrOneWayInterceptUsesEmitterBeamPatternTowardReceiver`: emitter at 10 km,
  main gain 1000 / sidelobe 10 / half-beam 0.1 rad, RWR full-sphere gain 4; aimed at RWR gives
  SINR ratio 100x versus aimed away; zero/missing BeamDirection equals sidelobe result. Both
  main and sidelobe links exceed MDS so the test measures pattern attenuation, not detection loss.
- `RfCullingTests.OneWayCullingEvaluatesActualEmitterBeamGainNotMainlobeErp`: 1 W emitter with the
  same pattern at 10 km; aimed emission survives; beam aimed away computes gain 10 (main would be
  1000), true sidelobe power is below the RWR MDS and is culled by range/horizon/MDS with zero
  survivors and no terrain raycast for the culled emission.
- D2 fixture correction: `FrontEndEccmTests.EccmGatesHandleSlbSlcRgpoVgpoConicalScanMonopulseCrossEyeHojAndLpiRwr`
  previously created `stdEm` with no `BeamDirection`; under the physical pattern an unaimed emitter
  is sidelobe, so the fixture now sets `BeamDirection = (-1,0,0)` toward the RWR at origin. The
  LPI penalty assertion is unchanged in intent/outcome.
- Lead gate: format pass; Release 0w/0e; full standard 490/486/0/4; SIM_INVARIANTS 492/488/0/4;
  config hash `0xf2e7be50c99d562e` unchanged; Pk digest `0xae489b757e6733c4` unchanged,
  allocation/timing PASS 955.9 ms; analyzer fixtures pass; benchmark n130 on mean 1.113 ms,
  p50 1.042, p99 1.807, max 8.289, alloc 15,144 B; off mean 0.133, p50 0.127, p99 0.195,
  alloc 4,640 B, gen0=0.
