# R3-D/E EW Pod Limits Note

Status: implemented in Phase 3E batch B26 for audit #15 / roadmap R3-D/E item 3 ("EW pod has
360° steering, simultaneous Tx/Rx, and hardcoded 0.5 s drop timer"). All four pod-limit
requirements are authored optionally; legacy pods keep full-sphere, simultaneous receive/transmit,
0.5 s hold and receiver antenna as transmit antenna, so reference/Pk behavior is unchanged.

## Problem

`EwJammerKernel` accepted any in-band, passband-overlapping intercept at any bearing, received
continuously while emitting, dropped a latch after a hardcoded `0.5 s` without intercepts, and
`TryBuildEmission` always used `Receiver.Antenna` as the transmit antenna pattern. There was no
way to model a pod with a limited angular field of view, no look-through while transmitting, a
different receive-hold timeout, or a separate transmit aperture/gain.

## Model

- **`EwPodLimits`** (record struct, `SimCore.RfDefinitions`):
  `FieldOfViewHalfAngleRad`, `ReceiveWhileTransmitting`, `HoldTimeoutS`, `TxAntenna`
  (`RfAntennaPattern`). `EwPodLimits.Legacy(in receiver)` = `(π, true, 0.5, receiver.Antenna)`.
  `Validate()` requires finite `FieldOfViewHalfAngleRad` in `(0, π]`, finite non-negative
  `HoldTimeoutS`, and a valid `TxAntenna` pattern. `EwPodDefinition.Limits` defaults to
  `Legacy(receiver)`; legacy constructors are unchanged.
- **Optional authoring:** `role: ew_pod` YAML may include a `pod_limits` mapping:
  - `field_of_view_half_angle_rad` (default π): receive angular FOR half-angle around the pod
    boresight;
  - `receive_while_transmitting` (default true): false disables look-through during emitting
    phases;
  - `hold_timeout_s` (default 0.5): intercept-hold timeout replacing the hardcoded `0.5 s`;
  - `tx_antenna` (optional `mainlobe_gain_lin`, `sidelobe_gain_lin`, `half_beamwidth_rad`):
    separate transmit pattern; omitted inherits the receiver antenna.
  It bakes to optional role-local binary **section 12** for role `EwPod` (flags=0, version=1,
  41 bytes: `f64 field_of_view_half_angle_rad`, `f64 hold_timeout_s`, `u8 receive_while_transmitting`
  strictly 0/1, then three `f64` `tx_antenna` `MainlobeGainLin`, `SidelobeGainLin`,
  `HalfBeamwidthRad`). Absent mapping emits no section, keeping legacy packs byte-identical;
  invalid values are converted to `InvalidDataException` for `BakeDirectory` path context;
  `SimDef` parses section 12 for `EwPod` alongside optional section 10 quality and rejects
  malformed lengths/flags. Section ids 10 (quality) and 12 (limits) are independent.
- **Kernel angular FOR:** `EwJammerKernel.Step` gains an optional trailing
  `Vec3d podBoresightWorld = default`. When `FieldOfViewHalfAngleRad < π` it normalizes the
  boresight (throws `ArgumentOutOfRangeException` if missing/invalid) and only considers intercepts
  whose measured `AzRad`/`ElRad` direction satisfies `dot(dir, boresight) >= cos(FOV half-angle)`.
  Full-sphere legacy pods ignore the boresight argument. World passes the mount/attitude-derived
  `ewBoresight`; the Pk synthetic harness uses legacy full-sphere pods from `PkEwPod.Create`.
- **Look-through:** when `ReceiveWhileTransmitting == false`, the pod cannot receive during the
  phases that emit — `Capture` and `WalkOff` (the phases `TryBuildEmission` emits for). Those
  ticks behave as an empty intercept list, so the existing hold timer advances; `Dump`/`Cooldown`
  are receive-only and may look through. Phase progression (`Capture → WalkOff → Dump → Cooldown`)
  is unchanged. Legacy pods (`true`) keep simultaneous receive/transmit.
- **Hold timeout:** the two no-intercept drop checks in `Capture`/`WalkOff` now use
  `state.TimeSinceInterceptS > limits.HoldTimeoutS` instead of hardcoded `0.5`.
- **Separate Tx antenna:** `TryBuildEmission` sets `RfEmission.Antenna = ewPod.Limits.TxAntenna`
  (default receiver antenna), so one-way jammer power/beamwidth calculations use the pod's
  transmit pattern while its intercept receiver continues to use `Receiver.Antenna`. Steering
  fields remain receiver-configured; emission still aims along the measured latched threat
  direction.
- **Reference assets:** `modern/drfm-pod.yaml` omits `pod_limits`; its legacy defaults keep config
  hash and Pk digest unchanged. Authors opt in by adding the mapping.

## Verification

- `FrontEndEccmTests.EwPodLimitsGateFieldOfViewLookThroughHoldTimeoutAndTxAntenna`: legacy pod
  limits are `(π, true, 0.5, Receiver.Antenna)`. Restricted pod `(0.3 rad, false, 0.05 s, custom Tx
  antenna)`: in-FOR detection latches `Capture` at 10.05 GHz, out-of-FOR alone stays `Idle`, missing
  boresight, `NaN` boresight, or `+Infinity` boresight throws (review F1 non-finite guard). During
  `Capture` with look-through disabled a stronger 10.2 GHz intercept does
  not refresh the latch; the legacy pod refreshes to 10.2 GHz. With no intercepts for 0.06 s the
  restricted pod drops to `Idle` while the legacy pod remains `Capture`. `TryBuildEmission` uses
  the custom Tx antenna for the restricted pod and the receiver antenna for the legacy pod.
  Invalid FOV `0` / `π+0.1` and negative hold timeout throw from `Validate()`.
- `ReferenceConfigTests.EwPodLimitsOptionalSectionBakesAndLoadsLegacyAndAuthored`: legacy
  `modern/drfm-pod.yaml` loads legacy limits; authored `pod_limits` loads `1.1 rad`, look-through
  `false`, `1.25 s`, custom Tx antenna `(50, 1.5, 0.25)` with receiver/waveform intact and a
  different pack length; a partial mapping `hold_timeout_s: 2.0` inherits full-sphere, look-through
  true and receiver antenna; negative hold timeout and FOV `4.0` throw `InvalidDataException`.
- Lead gate on `dbb9932`: format pass; Release 0w/0e; FE 29/29; Reference 17/17; full standard
  504/500/0/4; SIM_INVARIANTS 506/502/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest
  `0xae489b757e6733c4` unchanged, allocation/timing PASS 1044.3 ms; analyzer fixtures pass;
  benchmark n=130 radars on mean 1.055 ms, p50 1.002, p99 1.577, max 8.242, alloc 15,888 B;
  off mean 0.134, p50 0.126, p99 0.206, alloc 4,640 B, gen0=0.
