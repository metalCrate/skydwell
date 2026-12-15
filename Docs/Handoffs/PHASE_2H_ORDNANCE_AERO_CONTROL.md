# Phase 2H ordnance aero and control corrections handoff

Corrective schema 3 / snapshot schema 10 slice on synthetic fixtures. It supersedes the Phase 2G guided schema 2 /
snapshot schema 9 contract and the inverted direct-force TVC autopilot. The contract is in
[CONTRACTS.md](../CONTRACTS.md#phase-2h-ordnance-aerodynamic-control-and-guidance-corrections) and
[ORDNANCE_SCHEMA.md](../ORDNANCE_SCHEMA.md).

Locked decisions implemented:

- Schema 1 unguided ordnance keeps its payload bytes and snapshot schema 8. Guided ordnance bakes and loads payload
  schema 3 and snapshot schema 10; schema 2 is rejected as superseded (`Superseded ordnance schema 2.`).
- Body normal force is `cn_max * tanh(cn_alpha * sin(alpha) / cn_max)` bounded at high AoA; fin coefficient is
  `cn_delta * sin(delta)/delta` on the fin deflection vector; induced drag is `induced_drag_lin * |CN_total|^2`.
  Fin and TVC forces both use the tail lever-arm cross product.
- HOBS turn-in commands acceleration perpendicular to body forward in the LOS plane with body +Z as the deterministic
  degenerate fallback. The first handoff requires positive closure and velocity direction within a 60-degree LOS cone;
  the turn-in-to-PN transition latches `TurnInLatched` permanently, and non-positive closure after latching outputs zero
  command so a passed CPA does not re-enter turn-in. The 60-degree handoff cone was added after the first positive
  closing-speed crossing at about 90 degrees heading error gave near-zero PN command and failed the 120-degree
  closed-loop turn-in; the anti-loop latch and zero post-CPA command are unchanged.
- `AtmosphereSample.PressurePa` is exposed by the atmosphere service. Ordnance thrust uses
  `T_vac - (T_vac - T_sl) * (PressurePa / 101325)` floored at 0 N with no pressure clamp. Fin/TVC angles and their
  initialization flags plus `TurnInLatched` are in `OrdnanceState`, snapshot schema 10 and the guided state hash.
  `NextGuidanceTimeS` advances on its scheduled grid from the previous scheduled time and skips missed grid intervals:
  25 Hz over 4 s on a 120 Hz tick performs 100 updates with next time 4.0 s; 75 Hz over 0.4 s performs 30 updates
  with next time 0.4 s.

Author choices open to revision: the autopilot adds world gravity compensation `(0, 0, +9.80665)` to the commanded
inertial acceleration and an aerodynamic trim feedforward moment to hold desired incidence; fins get first actuator
claim with TVC taking residual moment during thrust; attitude gain `10/s` and rate time constant `0.04 s` are synthetic
fixture values. No aircraft calibration, `configs/` or `calibration/` files changed.

## Closed-loop tests written first

`SimTests/OrdnanceClosedLoopTests.cs` and the guided fixture were written before the solver implementation. Current
gates:

- Stationary offset target and crossing target intercept in boost with swept CPA miss below 5 m.
- Maneuvering target (`20 m/s^2` lateral acceleration) intercepts during post-burnout coast after 6 s with swept CPA
  miss below 10 m and fin steering active.
- Burnout high-G turn loses more than 1 m/s of speed versus straight coast and has nonzero fin deflection, proving
  induced-drag energy bleed and coast steering.
- 120-degree off-boresight launch with negative initial closing turns in, latches, passes the target and leaves
  `TurnInLatched` true with zero command after the pass; no turn-in reactivation.
- Anchored cadence at 25 Hz midcourse and 75 Hz terminal on 120 Hz ticks with exact expected update counts and next
  times.
- Independent guidance tests cover Pn/Apn commands, soft limit, turn-in geometry/180 fallback/latch, normal force and
  fin formulas, high-AoA bounds, corrected autopilot signs, fin/TVC disk slew, schema 2 rejection, YAML/binary
  corruption, snapshot schema 10 state equality, track handling, pressure floor and zero-allocation guided tick.

## Local verification

Windows x64, 2026-12-15, local only.

| Command | Result |
| --- | --- |
| `dotnet format --verify-no-changes` | Pass with workspace loading warning |
| `dotnet build -c Release` | Pass, 0 warnings, 0 errors |
| `dotnet test -c Release --no-build` | 314 passed, 4 skipped, 0 failed |
| `dotnet test -c Release -p:SimInvariants=true --artifacts-path <fresh temp>` | 316 passed, 4 skipped, 0 failed |
| `dotnet run --project SimCli -c Release -- verify-configs configs/` | `atmospheres=1 terrains=1 config-set-hash=0xff34a221fc8e9829 airframes=1 ordnances=0` (unchanged) |
| Analyzer fixtures | `Verify.ps1` needs PowerShell 7, unavailable; each fixture built separately: `Clean` succeeded; `Linq`, `Random`, `Clock`, `ExplicitConcat` failed `RS0030`; `Interpolation` `SKY001`; `Add`/`AddAssign` `SKY002` |
| Guided allocation test | 0 allocated bytes per substep and 0 Gen 0 collections over 1,000 warmed ticks |

Existing flight replay digest gates, RNG vectors, allocation gates, snapshot/scratch tests, schema 1 pack length (249
bytes) and unguided schema 8 snapshot behavior stayed green. Hosted CI and `VerifyAssetFileHandling.ps1` (needs
PowerShell 7) were not run.

## Coverage added

- Bound normal force, induced drag and fin force/moment formulas, including 120-degree incidence bounds.
- Corrected attitude/rate autopilot: fin and TVC deflection signs rotate the nose toward commanded acceleration;
  gravity compensation and trim feedforward; vector slew bounded inside fin/TVC disks.
- HOBS turn-in command geometry, deterministic body +Z fallback, 60-degree closure handoff, post-CPA latch/no-U-turn.
- Schema 3 bake/load and documented examples; schema 2 rejection; schema 4 rejection; invalid YAML and binary
  corruption; new guidance/aerodynamic validation and guided state bounds.
- Pressure field and thrust floor at `2 p0`, `10 p0` and vacuum; anchored 25/75 Hz schedules.
- Fin and turn-in state parity in guided state hashing, snapshots, scratch cloning and zero-allocation tick.

## Knowledge to record

- Guided ordnance payload schema 3 replaces rejected schema 2 and uses snapshot schema 10; schema 1/8 remain unchanged
  for unguided ordnance. (category: decision, files: SimCore/SimDef.cs, SimCore/SimWorld.cs, SimCli/ConfigBaker.cs)
- Ordnance normal force is bounded by `cn_max * tanh(...)` with induced drag from total CN and fin steering; HOBS
  turn-in latches after positive closure within the handoff cone to prevent post-CPA loops. (category: specification,
  files: SimCore/OrdnanceDynamics.cs, Docs/CONTRACTS.md)

## Review fixes

[Review #228](review-228-ed77739f712d4101b63609f46463608a.md) requested changes on `e88b2cf2f33cfe43114f8b495f157ae9d954d9f8`:

| ID | Severity | Owner | Fix |
| --- | --- | --- | --- |
| 2H-001 | Medium | Pi | Guided `Prepare` validation now checks finiteness of every TVC/fin angle explicitly and uses negated `<=` disk comparisons, so NaN angles cannot bypass bounds. Added NaN tests for TVC pitch/yaw and fin pitch/yaw. |

IDs and severities assigned by the author. Release tests 314 passed and 4 skipped, invariant build 316 passed and 4 skipped, format clean, `verify-configs` unchanged. [Recheck #230](review-230-e5edaea1d1e84690a4960fbe163b33a4.md) approved `fd6e9761ea7fc5231c2bb74e94dfc77af07741a7` and closed 2H-001 with no open findings.

## Independent review

[Review #228](review-228-ed77739f712d4101b63609f46463608a.md) requested changes; [Recheck #230](review-230-e5edaea1d1e84690a4960fbe163b33a4.md) approved `fd6e9761ea7fc5231c2bb74e94dfc77af07741a7` with no open findings.
