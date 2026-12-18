# R2-E Bistatic Chaff Resolution Cell Note

Status: **verified slice** of R2-E / audit #34/#14 in Phase 3E batch B29 (review #731 approved
`edcfc34`, findings none; bistatic chaff resolution cell partitioning for the SARH seeker target
pool). Illuminator matching by tuned frequency/channel code with explicit flood/HOJ bypass was
subsequently implemented in B30 (`Docs/design/R2E_ILLUMINATOR_CHANNEL_MATCHING.md`, review #738);
only optional seeker-side HOJ/SLC gate fallback remains an extension. **All audit #34 scope is
implemented; audit #34 is fully verified (19/35).**

## Problem

The SARH seeker target pool reused `ChaffObscuration.PartitionInCellRcsM2`, a monostatic
receiver-centred partition: cloud/target range difference was measured only from the missile,
angle was receiver-referenced, and Doppler separation used monostatic two-way radial velocity
`2*|v_rad_diff|/lambda`. For a bistatic illuminator-target-missile geometry the measured cell is
set by the total path range `R1+R2` and the path-rate `(v-v_tx).u1 + (v-v_rx).u2`, not by
missile-centred monostatic range/radial velocity. A cloud displaced toward the transmitter could
therefore be misclassified as in-cell (or vice versa), and a cloud with zero receiver-radial
velocity difference but nonzero transmitter-leg path-rate difference could be misclassified in a
large-bistatic-angle engagement.

## Model

- **`ChaffBistaticCellSpec`** (`SimCore.ChaffObscuration`): `TransmitterPosM`, `TransmitterVelMps`,
  `ReceiverPosM`, `ReceiverVelMps`, `WavelengthM`, `RangeHalfWidthM`, `AngleHalfWidthRad`,
  `DopplerHalfWidthHz`, `HasDoppler`, `Band`, `CoherentIntegrationTimeS`.
- **`ChaffObscuration.PartitionInCellBistaticRcsM2(nonChaffTargets, clouds, cell, inCellRcsPerTarget,
  resolvedCloudIndices)`** validates buffers/endpoints/geometry/targets exactly like the monostatic
  kernel, zeroes `inCellRcsPerTarget`, validates each cloud through `ValidateCloud` (including
  zero-RCS clouds, which still contribute no in-cell/resolved output), then for each positive-RCS
  cloud:
  - dipole resonance `ResonanceLin(c/WavelengthM, design, halfWidth)` and coherent decorrelation
    `min(1, 1/(1 + 2*DopplerSpread*CPI/lambda))` (when Doppler enabled) give the same
    `contribution = EffectiveRcsM2 * resonance * decorrelation` as monostatic;
  - cloud bistatic path range is `R1c+R2c = |p_c-p_tx| + |p_c-p_rx|`; each target's is
    `R1t+R2t`; range mismatch is `|(R1c+R2c)-(R1t+R2t)| <= RangeHalfWidthM`. (The bistatic cell is
    expressed in total path length `L=R1+R2`, whose two-way delay is `L/c`; pulse bandwidth `B`
    resolves a path-length interval `c/B`, so the cell half-width is `c/(2B)=0.5*c/B_eff` with
    effective bandwidth `max(seeker bandwidth, illumination bandwidth)`. The monostatic cell is
    expressed in geometric range `R=L/2`, so its half-width is half as large: `c/(4B)=0.25*c/B`.
    For collocated transmitter and receiver the two cells are equivalent.)
  - angle is receiver-referenced: cloud direction from the missile vs target direction from the
    missile; within `AngleHalfWidthRad` (or full-angle when near pi);
  - when `HasDoppler`: cloud path rate `(v_c-v_tx).u1c + (v_c-v_rx).u2c`, target path rate
    `(v_t-v_tx).u1t + (v_t-v_rx).u2t`; separation in Hz is `|pathRate_c-pathRate_t|/lambda` and
    must be within `DopplerHalfWidthHz + 2*DopplerSpreadMps/lambda` (the same internal-spread
    widening as the monostatic cell);
  - nearest normalized metric `(rangeNorm^2 + angleNorm^2 + dopplerNorm^2)` chooses a single owner;
    a cloud outside every target cell is appended to `resolvedCloudIndices`. A cloud is never both
    in-cell and resolved.
- **World wiring:** `SimWorld.UpdateSarhOrdnance` builds `ChaffBistaticCellSpec` from the selected
  illumination (`PositionM`, `VelocityMps`, `CenterFrequencyHz`, `Band`, `DwellS`), the missile
  state (`PositionM`, `VelocityMps`), the seeker receiver (antenna half-beamwidth, coherence,
  bandwidth) and the same effective-bandwidth/CPI conventions as the monostatic cell, and passes
  it through the optional `bistaticCell` parameter of `BuildRadarTargetDescriptors`. Radar dwells
  keep the existing monostatic `ChaffCellSpec` path unchanged; resolved chaff descriptor RCS uses
  the bistatic cell's wavelength/band. The seeker still adds `InCellChaffRcsM2` to its SINR at the
  target's bistatic range/gains with coherent processing gain; path extinction on both legs is
  unchanged (`ComputeChaffPathAttenuationLin`).
- **Subsequent B30 completion:** tuned frequency/channel-code illuminator matching with explicit
  flood/HOJ bypass is implemented in B30 (`Docs/design/R2E_ILLUMINATOR_CHANNEL_MATCHING.md`).
  Seeker-side HOJ/SLC gate fallback remains an optional extension; per-radar front-end
  configuration remains #14.

## Verification

- New `ChaffObscurationTests.BistaticPartitionUsesTwoLegRangeAndPathRateDoppler`:
  - Geometry 1 (tx origin, receiver 500 m cross-track, target 20 km): co-located co-moving cloud
    is in-cell with 30 m² un-decorrelated contribution (design=carrier, coherent CPI 0 disables
    decorrelation/Doppler spread). A cloud 51 m toward the transmitter is outside the 60 m bistatic
    range-sum half-width (range sum differs by ~102 m) and is resolved; the monostatic
    receiver-centred cell with the same 60 m half-width keeps it in-cell (~51 m range difference),
    demonstrating the bistatic change.
  - Geometry 2 (tx origin, receiver at `(0,10000,0)`, target at `(20000,0,0)`): a cloud with
    velocity offset 60 m/s perpendicular to the receiver LOS has zero receiver-radial separation
    (monostatic cell puts it in-cell with 30 m²) but a nonzero bistatic path-rate difference
    `delta.u1 + delta.u2 = 26.83 m/s` (`894 Hz` at 3 cm), outside the 500 Hz gate, so the bistatic
    partition resolves it as an independent scatterer with zero in-cell RCS.
- Lead gate on B29 candidate: format pass; Release 0w/0e; full standard 507/503/0/4;
  SIM_INVARIANTS 509/505/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest
  `0xae489b757e6733c4` unchanged, allocation/timing PASS 945.7 ms; analyzer fixtures pass;
  benchmark n=130 radars on mean 1.164 ms, p50 1.117, p99 2.220, max 8.359, alloc 15,144 B;
  off mean 0.130, p50 0.126, p99 0.190, alloc 4,640 B, gen0=0.
- Unit kernel coverage is direct; world wiring (`UpdateSarhOrdnance` -> optional `bistaticCell`
  -> `PartitionInCellBistaticRcsM2`) is verified by code inspection/existing SARH world tests,
  not a new dedicated world-level chaff-geometry assertion. No reference assets/configs changed.
