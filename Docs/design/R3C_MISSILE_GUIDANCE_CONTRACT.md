# Range-free modular missile guidance contract

Status: current implementation contract for Slice 1 (audits #1, #2, #3, #5), independently approved in Moldarium review #1010 on `d3179b161ba2ad1ce99bcae0e1a496326ebcd001`, findings none; and Slice 2 (#23, passive SARH pure-observable migration), independently approved in re-review #1016 on `a151d31de64a89689421bcf2b4305c13a806cfbc`, findings none. Slice 2's original review #1014 on candidate `586483d7e61f19fabf7b25612727f3c4709bbe84` returned `changes_requested` (Medium zero-closure angle-track guidance abort/bypass, Low invariant omission, Low stale checklist wording); all three were fixed in `a151d31` and confirmed resolved by #1016 (outcome #1017, resolution #1019).

This design note fixes the additive contract used to simulate passive, range-free seekers alongside legacy
INS/GNSS/datalink guided ordnance. It changes no existing default: YAML assets that omit the new keys bake
byte-identical packs, and legacy guided worlds keep their existing guidance arithmetic and state-hash bytes.
Audit #4 (three-loop missile autopilot, wind-probe removal) remains separate work; audit #23 (SARH
pure-observable migration) is implemented on this contract in Slice 2 below and verified on `a151d31`.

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
  track with neither positive measured closure nor positive nominal fallback is rejected by `SetOrdnanceTrack`,
  by both `SIM_INVARIANTS` track sweeps, and defensively by `StepGuided`, not guessed from own-ship velocity.
  A Cartesian post-CPA track with no positive effective closing speed commands zero steering.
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

## Slice 2: passive SARH pure-observable seeker (#23)

`SarhSeekerKernel.EvaluateSarhSeeker` gains a trailing optional `double nominalClosingSpeedMps = 0.0`,
validated finite and `>= 0`. `SimWorld.UpdateSarhOrdnance` forwards
`OrdnanceGuidanceDefinition.Guidance?.NominalClosingSpeedMps ?? 0.0`. Closing speed is never constructed
from target-truth platform velocity projections or an un-noised LOS; the three cases are:

| Seeker configuration | `SarhSeekerState.ClosingSpeedMps` | Guidance input |
| --- | --- | --- |
| `RequireRearReference = true` | `Vc_est = clamp(max(0, -0.5 * (measuredPathRate - rearRefPathRateMps)))`, smoothed `0.6*Vc_est + 0.4*prior` on same-target updates | Measured closing speed |
| `RequireRearReference = false`, `nominalClosingSpeedMps > 0` | exactly `0.0` | `AngleRateOnly` track with zero measured closure; `StepGuided` uses `NominalClosingSpeedMps` for angle-only PN |
| `RequireRearReference = false`, `nominalClosingSpeedMps == 0` | `Vc_est = clamp(max(0, -0.5 * measuredPathRate))`, same smoothing | Front-dish-only Doppler approximate closure (default) |

For the rear-reference mixer beat, the direct-path carrier Doppler is deterministic and physical:
`f_d,ref = -(v_msl - v_tx) . u_tx->msl / lambda`, `rearRefPathRateMps = -lambda * f_d,ref`. It is computed
only after the existing rear-reference validity checks (MDS, SINR against noise plus in-band jamming,
horizon/terrain/atmosphere/chaff) pass; nonfinite results make the reference invalid. Subtracting that
reference path rate from the measured front-dish path rate cancels illuminator common-mode motion and yields
`-2 * Leg-2 closing speed` for a forward engagement. `SarhSeekerDiagnostics` gains trailing non-hashed
`RearReferencePathRateMps` for this reference leg. The flight-state illuminator/missile velocities are used
only for this direct-path reference observable and link geometry, never as target-truth guidance inputs.

`SarhSeekerKernel.BuildEstimate(in SarhSeekerState state, double simTimeS)` replaces the synthetic Cartesian
builder. It returns default outside `Locked`/`Coasting`; otherwise it propagates
`Normalize(RotateLos(LosDirWorld, LosRateWorldRadps, elapsed))` with
`elapsed = max(0, simTimeS - LastDetectTimeS)`, rejects nonfinite or non-unit directions and nonfinite
rate/closure, projects `LosRateWorldRadps` orthogonal to the propagated LOS, and returns
`OrdnanceTrackEstimate.FromAngleRate(losDir, losRate, state.ClosingSpeedMps)`. The estimate therefore has
`Kind = AngleRateOnly` and zero Cartesian position, velocity and acceleration; there is no synthetic 500 m
world point, no `DefaultAssumedRangeM`, and no own-ship velocity term. Missile position/velocity remain
physical link-geometry inputs to the seeker but are not passed to `BuildEstimate`.

`SarhSeekerState.RangeAssumedM` is retained only as a zero-valued field so multi-body snapshot schema `16`
and its layout stay unchanged; it no longer carries a nominal range. `SimWorld.UpdateSarhOrdnance` still
drives terminal guidance from the seeker's AngleRateOnly track, while the existing opt-in launcher Cartesian
midcourse datalink path is unchanged.

Zero measured closure is a legitimate seeker observation (for example a receding target, or a rear-reference
beat whose clamped closure is zero), so the seeker may be `Locked`/`Coasting` with `ClosingSpeedMps == 0.0`.
It is not by itself a guidance-valid angle-only PN track. Under a PN-like law (`PnApn` or `AngleOnlyPn`) with
neither positive measured closure nor positive `NominalClosingSpeedMps`, `SimWorld.UpdateSarhOrdnance` withholds
only the final guidance track: after the optional midcourse-datalink choice, `ordnanceTracks[w]` is set
invalid. The seeker state, lock/coast history and diagnostics remain intact, and tracking resumes as soon as
measured closure becomes positive again. `StepGuided` sees an invalid track and commands zero steering, so a
zero-closure angle-only PN track cannot abort the tick from inside the handoff cone and cannot run pre-latch
turn-in instead of handoff. A positive measured closure, a positive nominal fallback, or `PurePursuit` keeps
the `AngleRateOnly` track valid. The same `OrdnanceDynamics.AngleRateTrackHasUsablePnClosure` rule is shared
with `SetOrdnanceTrack` validation and both `SIM_INVARIANTS` single-body and multi-body sweeps; an injected
zero- or negative-closure angle-only PN track without positive nominal fallback fails the invariant check
instead of silently passing it. A regression test drives both `omniscient_hobs` and `lobl_fov_only` SARH flyouts
with nominal zero and a receding target: the seeker locks with zero measured closure, the guidance track is
withheld, steering rates stay zero, and no tick throws.

Review closure: the original Slice 2 candidate `586483d7e61f19fabf7b25612727f3c4709bbe84` was reviewed in
Moldarium request #1014 (run `9907c274c26440ff8640651b48ee9a71`, outcome #1015, verdict `changes_requested`,
report [review-1014](../Handoffs/review-1014-9907c274c26440ff8640651b48ee9a71.md)); the three findings were the
zero-closure guidance boundary, the missing invariant closure enforcement, and stale checklist wording described
above. Fix commit `a151d31de64a89689421bcf2b4305c13a806cfbc` was independently approved in re-review #1016
(run `25f7f3707ec94ed6abe63f5444e3b61b`, duration 176.2 s, verdict `approved`, findings none, outcome #1017
recorded automatically with no error, resolution #1019; report
[review-1016](../Handoffs/review-1016-25f7f3707ec94ed6abe63f5444e3b61b.md), SHA-256
`a71d10c1fcc8faecf5a3e9b585045b5cb4d960a99eea533bd8179d4fd8dadcda`). The reviewer independently reproduced
the normal and invariant suites, format, config hash, Pk digest/allocation/timing and the #1014 report digest in
the exported fix commit and confirmed all three prior findings resolved with no new findings. Lead gates on
`a151d31`: standard 543/539/0/4, invariants 549/545/0/4, focused `SarhSeekerTests` 27/27, config-set hash
`0x06f3ab1fa295bd4f`, Pk digest `0xae489b757e6733c4` unchanged with allocation/timing PASS. No source, test,
config, schema or hashed state changed between reviewed `a151d31` and the report/docs closure commit.

The illustrative `configs/reference/cold-war/sarh-missile.yaml` now sets
`guidance.nominal_closing_speed_mps: 950.0` (synthetic, not historical calibration) so the plain
non-rear-reference seeker uses pure angle-only guidance with nominal closure; config-set hash changes from
`0xf2e7be50c99d562e` to `0x06f3ab1fa295bd4f`, and `ReferenceConfigTests`/`SensorConfigTests` assert the new
value. Absent or zero nominal closure keeps the front-dish-only approximation. Closed-loop synthetic
fixtures use nominal `950.0`: the clear-LOS engagement destroys the target, and its no-warhead flyby control
records exact swept CPA `21.459449502631433 m` (inside the 22 m proximity radius; the warhead run's own
tracked minimum before despawn is `21.46 m`). Rear-reference kernel tests cover an airborne moving
illuminator, beat cancellation, and common-velocity-boost invariance.

## Compatibility and deferred scope

Existing twenty-field guidance definitions, untouched configs, packs, snapshots, and deterministic legacy
guided trajectories remain byte-identical. New standalone seeker dynamics and real passive SARH/IR sensors
are not added here; Slice 2 migrates the existing passive `SarhSeekerKernel` onto this contract and changes
the illustrative reference SARH asset's guidance closure value as described above. Additional roadmap
laws/modes (`TruePn`, `Apn`, `BeamRider`, `Clos`, `LoalInsCued`, `LoalDatalinkCued`, roll modes) are not
implemented by these slices.
