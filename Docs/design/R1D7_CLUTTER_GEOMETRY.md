# R1-D7 Ground-Intersection Clutter Geometry Note

Status: implemented in Phase 3E batch B15 (audit #36 in-scope part). Heightfield/sloped-terrain
clutter geometry and detailed sidelobe footprint integration remain R4/heightfield work.

## Problem

`FrontEndReceiver` previously enabled look-down clutter whenever `losUnit.Z < -1e-4`: a target only
10 m below a 10 km-high radar received full ground clutter at the target's slant range even when the
beam was 10 km above ground, while a low radar looking slightly upward received none even when its
mainlobe cone illuminated ground.

## Model

- **Flat ground geometry.** Ground is the world `z = 0` horizontal plane; radar height above ground
  is `h = radarPosM.Z`. Emission/receive scan-loss factors and existing mainlobe gains are retained.
- **Mainlobe cone intersection.** Let `el_b = asin(clamp(boresight.Z,-1,1))` and
  `h_beam = min(tx.Antenna.HalfBeamwidthRad, rx.Antenna.HalfBeamwidthRad)`. Ground is illuminated
  only when the lower cone edge `el_b - h_beam < 0`. The patch ray is the boresight when it already
  points downward (`el_b < 0`), otherwise the lower cone edge; ground-intercept slant range is
  `R_g = h / (-ray.Z)`. The patch exists only when `R_g <= RfMath.ComputeRadioHorizonM(h + originAlt,
  originAlt)`. Near-level high-altitude beams whose downward ray would hit ground beyond radio
  horizon therefore produce no clutter.
- **Ground patch power.** Range cell `c/(2*max(rx,tx bandwidth))`; patch RCS
  `sigma0 * (2*R_g*rx.HalfBeamwidthRad) * rangeCell`; two-way power is evaluated at `R_g` with
  radar/ground average-altitude P.676 atmosphere and two-way chaff chord extinction from the
  chaffClouds span (`L_chaff^2`), using radar system loss and mainlobe/scan gains. The target's own
  cached/chaff loss is not reused for ground clutter.
- **Range-cell gating.** A mainlobe ground patch at `R_g` contributes clutter to a target only when
  its slant range lies within one range cell (`|range - R_g| <= rangeCell`). Range-separated
  targets are not mainlobe-clutter-swamped by a patch in another cell.
- **Coherent MLC.** When a ground patch exists and coherent filtering is enabled, a target whose
  ground-referenced radial velocity lies within `MlcNotchHalfWidthMps` is rejected by the
  range-independent moving-target notch (as before). A coherent target outside the notch receives
  the sidelobe-clutter floor `rawGroundClutterW * (rx.SidelobeGainLin/rx.MainlobeGainLin) *
  pulseCompGain` only when it is in the patch's range cell.
- **Non-coherent clutter.** A non-coherent target in the patch's range cell receives
  `rawGroundClutterW * processingGain`; targets outside that cell receive none.
- **Disable switches.** `LookDownClutterSigma0Lin == 0` or `BypassCoherentFilter == true` disables
  clutter as before. `OriginAltitudeM` shifts both radar and ground altitudes for atmosphere but
  does not change flat-ground height above ground.
- **Deferred / not modeled.** Sloped or heightfield terrain (`PlanarTerrainService` slopes/mountains),
  detailed antenna-cone footprint integration across range, terrain-masked patch visibility, and
  sidelobe clutter from ground outside the mainlobe patch range cell remain R4 heightfield/terrain
  work. SARH seeker clutter is a separate bi-static kernel and not changed by R1-D7.

## Verification / baseline effect

- New `FrontEndEccmTests.GroundClutterUsesConeGroundIntersectionAndRangeCell`: 10 km radar looking
  10 m down at a 1 km target has identical SINR with sigma0 .02 vs 0 (old code injected clutter at
  target range); 10 m radar with +0.02 rad boresight and 0.05 rad half-beam (lower edge -0.03 rad)
  illuminates ground at ~333 m, and a same-range-cell target has SINR reduced by >1000x vs sigma0 0.
- `FrontEndEccmTests` existing look-down MLC/notch/look-up tests still pass unchanged.
- `RfCullingTests.PrevalidatedRadarPipelineMatchesPublicPipelineAcrossCullBranches` fixture previously
  used stationary targets with a 10 m-high horizontal beam; under the new cone geometry those
  targets fall in the ground-clutter Doppler notch, so that culling-parity fixture sets
  `LookDownClutterSigma0Lin = 0` (range-cell clutter geometry is covered by FE tests).
- Monte-Carlo Pk intentionally changes because its look-down scenarios now use ground-intercept
  clutter geometry and range-cell gating: 19 scenarios / 3800 trials / 76000 dwells; outcome digest
  `0x296e6cabdf19cdee` -> `0xae489b757e6733c4`; allocation PASS, timing PASS. No Pk test pins a
  constant digest; self-consistency/reproducibility and Pk thresholds pass.
