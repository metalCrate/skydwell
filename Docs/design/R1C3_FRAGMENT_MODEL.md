# R1-C3 Fragment Ejection Velocity Model Note

Status: implemented in Phase 3E batch B13 (audit #39 in-scope part). Blast overpressure, target
aspect/vulnerability profiles and subsystem capability masks remain R3-C and are not modeled here.

## Scope

The prior `TerminalLethality` energy term used the tick-start radial closing speed only and modeled
an unswept annular belt centered at 90 degrees from weapon forward. Tail-chase detonations therefore
deposited almost no energy, and the fragment spray did not respond to relative velocity.

## Model

- **Ejection speed:** constant `TerminalLethality.DefaultFragEjectionVelocityMps = 1800.0 m/s`
  relative to the weapon body. It is not a `WarheadParameters` field in this slice, so the six-field
  replay header and multi-body snapshot layout are unchanged; an authored per-warhead value belongs
  to the R3-C capability schema.
- **CPA relative velocity:** from the linear sweeps over the tick,
  `v_w = (weaponEnd - weaponStart) / dt`, `v_t = (targetEnd - targetStart) / dt`, and
  `v_rel = v_w - v_t`; `|v_rel|` is the relative speed at the swept CPA. For an interior CPA this
  vector is perpendicular to the miss vector, so the tick-start radial closing scalar is not the
  impact speed. The legacy `closingSpeedMps` argument is still validated and used only as a
  fallback when both segment slopes are degenerate (`|v_rel| <= 1e-9`); otherwise segment slopes
  define the CPA state.
- **Dynamic belt tilt:** in the target frame a fragment velocity is `v_rel + v_frag`. With
  `fragForward = dot(v_rel, weaponForward)`, the belt axis tilts forward from abeam by
  `tilt = atan2(fragForward, V_frag)`: `beltAxisAngle = pi/2 - tilt`. A non-direct proximity hit
  requires `|angle(forward, targetDirectionAtCpa) - beltAxisAngle| <= FragConeHalfAngleRad`,
  with the existing cosine taper `coneFactor = cos((radialOffset / halfAngle) * pi/2)`. Direct skin
  hits (`miss <= TargetRadiusM`) keep `coneFactor = 1.0` regardless of belt angle. Positive forward
  relative velocity (head-on or tail-chase closure) sweeps the belt forward; negative forward
  relative velocity sweeps it backward.
- **Energy:** over the symmetric annular belt the mean-square relative fragment speed is
  `<|v_rel + V_frag f|^2> = |v_rel|^2 + V_frag^2` (the cross term averages to zero for a symmetric
  ring). `depositedEnergyJ = 0.5 * fragDensity * targetArea * (|v_rel|^2 + V_frag^2)`.
  `fragDensity`, `targetArea`, range singularity floor, solid angle and subsystem kill mapping are
  unchanged from the prior model.
- **Consequences:** tail-chase detonations gain the full `V_frag^2` term (1800 m/s) instead of a
  small radial closure, so low-closure tail chases can be lethal; high closure remains lethal for
  direct hits and for proximity geometry inside the swept belt. Blast overpressure, finite target
  aspect/cross-section, time-of-flight fragment transit and per-subsystem vulnerability masks are
  intentionally left to R3-C.

## Verification

- `TerminalLethalityTests.TailChaseVfragEnergyIsLethalAndUsesCpaRelativeSpeed`: weapon 400 m/s
  vs target 100 m/s at a 2.5 m abeam CPA (tick-start radial closure ~134 m/s, CPA relative speed
  300 m/s); asserts detonation, airframe destruction, energy above threshold and exact
  `0.5 * density * area * (300^2 + 1800^2)` within 1e-9 relative.
- `TerminalLethalityTests.FragBeltTiltsForwardWithClosingSpeed`: 80-degree target just outside a
  0.1 rad unswept belt; 500 m/s closure tilts the belt forward enough to detonate, 100 m/s closure
  does not; both are non-direct (miss 2.5 m > target radius 2 m).
