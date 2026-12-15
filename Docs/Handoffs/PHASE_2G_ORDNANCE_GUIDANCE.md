# Phase 2G — Guided Ordnance (Aero Lift, Fin Steering, TVC & PN/APN Autopilot) Handoff

## 1. Summary

Implemented **Phase 2G** on top of the approved Phase 2F baseline (`a2f0a03`):

- **Schema & Baker (`Docs/ORDNANCE_SCHEMA.md`, `Docs/CONTRACTS.md`, `SimCore/SimDef.cs`, `SimCli/ConfigBaker.cs`):**
  - Added optional `guidance:` mapping to `role: ordnance`, baking to production role `4`, section `1`, payload schema `2` (schema `1` bytes followed by 20 little-endian `f64` parameters).
  - Unguided schema `1` packs and snapshot schema `8` remain byte-identical.
  - Also fixed the Phase 2F review `#240` low finding in `SimCli/ConfigBaker.cs` (`ArgumentException` from `OrdnanceDefinition` / `OrdnanceGuidanceDefinition` wrapped in `InvalidDataException` so `BakeDirectory` reports the offending file path).
- **Aerodynamics, Autopilot, TVC & Guidance (`SimCore/OrdnanceDefinition.cs`, `SimCore/OrdnanceDynamics.cs`):**
  - Bounded normal force $C_N = C_{N,\max} \tanh(C_{N,\alpha} \sin\alpha / C_{N,\max})$ opposing body crossflow at `-dist_from_cm_to_stab_m`, with induced drag `induced_drag_k * Cn_total^2` added to `cx_k * Cd(Mach)`.
  - Rate-limited, clamped fin steering and TVC gimbal (`thrust * cos(theta)` axial, `thrust * sin(theta)` lateral with `sinc` vector normalization, torque at `-tvc_arm_m`).
  - Canonical drift-free guidance clocks (`midcourse_hz` in `[20, 30]` Hz; `terminal_hz` in `[50, 100]` Hz when estimated $t_{\text{go}} < 2\text{ s}$).
  - HOBS turn-in in the LOS plane with body `+Z` collinear fallback and permanent anti-loop latch (`HobsLatched`) once $\theta_{\text{obs}} \le \theta_{\text{handoff}}$ and closure exceeds `speed * cos(min(handoff_cone_rad, max_aoa_rad))`.
  - PN/APN guidance with `+1 g` gravity compensation (disabled post-CPA when `closingSpeed <= 0` so missed ordnance drops ballistically), and a fixed-gain `rate_kp` inner rate-damping loop with aerodynamic trim feedforward and control-authority normalization.
- **World & Snapshot (`SimCore/SimWorld.cs`):**
  - Added world-owned `OrdnanceTrackEstimate` (`SetOrdnanceTrack`), `OrdnanceGuidanceState`, and snapshot schema `9` across `CaptureSnapshot` / `TryRestoreSnapshot` / `CloneForScratch` / `ComputeStateHash`.
- **Tests (`SimTests/GuidedOrdnanceTests.cs`):**
  - 9 tests covering schema `2` round-trip & file-path error reporting, `cn_alpha` weathercock restoring & high-G induced-drag speed bleed (`> 50 m/s`), isolated TVC-only nose turn without fins, stationary (`< 5 m`), 200 m/s crossing (`< 5 m`), 5 G maneuvering (`< 10 m`), 120° HOBS intercept (`< 10 m`) + post-CPA ballistic drop, canonical 25/80 Hz clock switching, and snapshot schema `9` + `0 B` / `0` Gen-0 allocation gate.

## 2. Local Verification Results

All checks ran after the final edit:
- `dotnet format --verify-no-changes`: **passed** (exit code 0).
- `dotnet build -c Release`: **passed** (`0` warnings, `0` errors).
- `dotnet test -c Release --no-build`: **passed** (`301` passed, `0` failed, `4` skipped private NESC/reference tests).
- `dotnet test -c Release -p:SimInvariants=true`: **passed** (`302` passed, `0` failed, `4` skipped).
- `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/`: **passed** (`atmospheres=1 terrains=1 config-set-hash=0xff34a221fc8e9829 airframes=1`).

## Knowledge to record

- `SimCore` Phase 2G guided ordnance uses production role `4`, section `1`, payload schema `2` (20 `f64` guidance/aero/TVC parameters after schema `1`), and snapshot schema `9`, reading a world-owned `OrdnanceTrackEstimate` on canonical `20–30 Hz` midcourse / `50–100 Hz` terminal (`t_go < 2 s`) clocks while leaving unguided schema `1` and snapshot `8` unchanged (`SimCore/SimDef.cs`, `SimCore/SimWorld.cs`, `SimCore/OrdnanceDynamics.cs`).
