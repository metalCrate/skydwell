# Range-free modular missile guidance contract

Status: current implementation contract for Slice 1 (audits #1, #2, #3, #5); independently approved in Moldarium review #1010 on `d3179b161ba2ad1ce99bcae0e1a496326ebcd001`, findings none.

This design note fixes the additive contract used to simulate passive, range-free seekers alongside legacy
INS/GNSS/datalink guided ordnance. It changes no existing default: YAML assets that omit the new keys bake
byte-identical packs, and legacy guided worlds keep their existing guidance arithmetic and state-hash bytes.
Audit #4 (three-loop missile autopilot, wind-probe removal) and #23 (SARH pure-observable migration) remain
separate work; this contract is the guidance input they build on.

## Track contract (`OrdnanceTrackEstimate`)

`OrdnanceTrackKind : byte` has `Cartesian3D = 0` and `AngleRateOnly = 1`. The unchanged four-argument
constructor `OrdnanceTrackEstimate(bool Valid, Vec3d PositionM, Vec3d VelocityMps, Vec3d AccelerationMps2)`
sets `Kind = Cartesian3D` and all new fields to zero. The trailing fields are `Kind`, `LosDirWorld` (unit
world direction from missile to target), `LosRateRadpsWorld` (inertial world LOS angular rate), and
`ClosingSpeedMps` (optional measured closing speed; zero means unmeasured).

`OrdnanceTrackEstimate.FromAngleRate(losDirWorld, losRateRadpsWorld, closingSpeedMps = 0.0)` returns a valid
`AngleRateOnly` estimate with zero Cartesian position, velocity, and acceleration. It rejects nonfinite
vectors, a non-unit or near-zero direction (`| |u|² - 1 | > 1e-6`), and nonfinite closing speed. Negative
closing speed is allowed to represent receding geometry; guidance treats only positive measured closure as
available closing speed.

For a valid `AngleRateOnly` track, guidance takes LOS direction, LOS rate, and measured closing speed only
from those angle-track fields. It must not read the missile's `state.PositionM` or `state.VelocityMps` to
synthesize `range`, `relVel`, or `tGo`. `PnApn` on such a track is angle-only PN with zero APN; `PurePursuit`
uses only LOS direction. A Cartesian track retains the existing relative-position derivation of LOS direction,
relative velocity, closing speed, and `tGo = range / closingSpeed` only when closing speed exceeds 1 m/s.

## Navigation, law, and handoff capabilities

`OrdnanceGuidanceDefinition` keeps its existing twenty-argument constructor, which defaults the four new
properties below to legacy values. A second constructor appends them in the same order. Unknown enum values
and nonfinite or negative nominal closing speed are rejected at construction.

| Property | YAML key / values | Default |
| --- | --- | --- |
| `NavigationSuite` | `navigation_suite`: `none`, `vertical_gyro`, `ins`, `ins_gnss` | `InsGnss` |
| `GuidanceLaw` | `guidance_law`: `pn_apn`, `angle_only_pn`, `pure_pursuit` | `PnApn` |
| `HandoffMode` | `handoff_mode`: `omniscient_hobs`, `lobl_fov_only` | `OmniscientHobs` |
| `NominalClosingSpeedMps` | `nominal_closing_speed_mps`: finite `>= 0` | `0.0` |

`OrdnanceNavigationSuite : byte` has `None = 0`, `VerticalGyro = 1`, `Ins = 2`, `InsGnss = 3`.
Only `None` lacks a vertical/horizon reference and therefore lacks gravity compensation. For PN-like laws
the existing world-frame gravity-compensation term `+(0, 0, 9.80665)` is added to the commanded acceleration
if and only if `NavigationSuite != None`. The three equipped suites share the same vertical-reference
compensation in this slice; #13/Slice 2+ navigation error dynamics are not claimed. `None` keeps the physical
`-g` integration in `StepGuided`, so a zero-LOS-rate level missile droops, whereas `VerticalGyro` commands the
upward 1 g compensation.

`OrdnanceGuidanceLaw : byte` has `PnApn = 0`, `AngleOnlyPn = 1`, and `PurePursuit = 2`.

- `PnApn` retains legacy PN + APN for Cartesian tracks. For `AngleRateOnly` it falls back to angle-only PN
  with zero APN.
- `AngleOnlyPn` always uses zero APN. Its acceleration command before gravity compensation is
  `a_cmd = N * Vc * (omega_LOS x u_LOS)`, with `N = PnGain`. For `AngleRateOnly`, `Vc` is measured
  `track.ClosingSpeedMps` when positive, otherwise `NominalClosingSpeedMps`. For `Cartesian3D`, geometric
  positive closing speed is used when available, otherwise the nominal fallback. A valid `AngleRateOnly` PN
  track with neither positive measured closure nor positive nominal fallback is rejected by `SetOrdnanceTrack`
  and defensively by `StepGuided`, not guessed from own-ship velocity. A Cartesian post-CPA track with no
  positive effective closing speed commands zero steering.
- `PurePursuit` turns the nose toward `losDirWorld` using the existing body-axis turn law with angular error
  `thetaObs = acos(clamp(forwardBodyX . u_LOS))`, rate `min(MaxRateRadps, AoaKp * thetaObs)`, and pitch/yaw
  clamped to `+-MaxRateRadps`. It needs no range, `tGo`, or closing speed, ignores post-CPA closure cut-off,
  and adds no gravity-compensation acceleration. `PnGain` may be zero only for `PurePursuit`; `PnApn` and
  `AngleOnlyPn` require a finite positive `PnGain`.

`OrdnanceHandoffMode : byte` has `OmniscientHobs = 0` and `LoblFovOnly = 1`.

- `OmniscientHobs` keeps the legacy 360-degree pre-handoff turn-in and permanent `HobsLatched` behavior. The
  anti-loop latch condition is unchanged for Cartesian `PnApn`. For an angle-only handoff, measured positive
  closing speed (or nominal fallback when measured is not positive) substitutes for geometric closing speed
  in that condition.
- `LoblFovOnly` has no 360-degree turn-in. At each guidance update, if `thetaObs > HandoffConeRad`, pitch and
  yaw rate commands are zero and the missile cannot turn toward the outside-cone target. Inside
  `HandoffConeRad`, guidance runs immediately with the configured law; leaving the cone returns to zero
  command. `HobsLatched` is not set by this mode.

## Guidance update clocks

`midcourse_hz` and `terminal_hz` are finite and in `[0.0, 240.0]` Hz. Legacy assets remain inside the old
narrower ranges. A positive rate uses the existing accumulated-elapsed scheduling and `1e-12 s` tolerance.
`0.0` means a continuous analog seeker: the guidance law executes on every physics substep `dt`, elapsed
phase is reset to zero, and no `1 / 0` period is formed. A low-rate midcourse datalink (for example 2 Hz)
uses the same positive-rate scheduler.

Cartesian PN/APN keeps the legacy `tGo < 2 s ? terminalHz : midcourseHz` switch. `AngleRateOnly` tracks have
no `tGo` and use `terminalHz` directly. `PurePursuit` also uses `terminalHz` directly because it requires no
`tGo`. An invalid track still zeroes the rate command at the next scheduled update.

## YAML and binary schema

The four YAML keys are optional inside `guidance:`. Missing keys take the defaults above. Unknown keys and
invalid enum spellings fail `ConfigBaker.Bake`, which round-trips the pack through `SimDef.Load`.

Legacy packs keep payload schema `2` and emit no new section, so their bytes and all existing config hashes
are unchanged. When any of the four values is non-default, baking appends optional role-local ordnance
**section 17** (`flags = 0` optional so older readers skip it, `version = 1`, exactly 12 bytes):
`navigation_suite u8`, `guidance_law u8`, `handoff_mode u8`, reserved `u8` (must be zero), and little-endian
`f64 nominal_closing_speed_mps`. Loading rejects an extension on unguided ordnance, wrong length/flags/version,
nonzero reserved byte, unknown enum values, and nonfinite or negative nominal closing speed. Base guidance
payload parsing is unchanged and absent section 17 loads legacy defaults.

## State, hashing, and invariants

The track's new fields travel with the existing struct copy in single-body `CopyTo` and multi-body SoA array
copy. State hashing keeps the legacy field prefix unchanged and appends `Kind`, `LosDirWorld`,
`LosRateRadpsWorld`, and `ClosingSpeedMps` only when any new field is non-default. Thus legacy state hashes
remain bit-identical, while changing any meaningful angle-track field changes the hash.

In `SIM_INVARIANTS` builds, both single-body and multi-body sweeps validate all new fields on a valid
`AngleRateOnly` track: `LosDirWorld` must be finite with squared norm within `1e-6` of `1`, and
`LosRateRadpsWorld` / `ClosingSpeedMps` must be finite; unknown `Kind` bytes are rejected. Public
`SetOrdnanceTrack` also rejects unknown kinds and invalid angle-track payloads before storing them.

## Compatibility and deferred scope

Existing twenty-field guidance definitions, configs, packs, snapshots, and deterministic legacy guided
trajectories must remain byte-identical. New standalone seeker dynamics and real passive SARH/IR sensors are
not added here; `SarhSeekerKernel` keeps its current synthetic estimate until Slice 2 (#23) migrates it onto
this contract. Additional roadmap laws/modes (`TruePn`, `Apn`, `BeamRider`, `Clos`, `LoalInsCued`,
`LoalDatalinkCued`, roll modes) are not implemented by this slice.
