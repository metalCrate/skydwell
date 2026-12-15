# Phase 2H — 3-DOF Ballistic Solver (Projectiles, Chaff & Flares) Handoff

## 1. Summary

Implemented **Phase 2H** on top of the approved Phase 2G baseline (`e0cbcc7`):

- **Schema & Baker (`Docs/ORDNANCE_SCHEMA.md`, `Docs/CONTRACTS.md`, `Docs/ROADMAP.md`, `SimCore/SimDef.cs`, `SimCli/ConfigBaker.cs`):**
  - Added production role `5` (`SimDefRole.Ballistic`), section `1`, payload schema `1` for `role: ballistic` (`kind: projectile | chaff | flare`), preserving all existing `Atmosphere`, `Terrain`, `Airframe`, and `Ordnance` schemas and `ConfigSetHash`.
- **3-DOF Ballistic & Decoy Solver (`SimCore/BallisticDefinition.cs`, `SimCore/BallisticDynamics.cs`, `SimCore/SimWorld.cs`):**
  - Point-mass 3-DOF kinematics with `IAtmosphereService` density, speed of sound, and wind sampling, caliber-derived reference area $\pi (d/2)^2$, piecewise-linear $C_D(\text{Mach})$, and `-g` along `+Z`.
  - Deterministic Box-Muller Gaussian launch dispersion (`dispersion_rad`) via `SimWorld` RNG (`Xoroshiro128Plus`) preserving launch speed.
  - Decoy bloom area scaling (`1 + (bloom_area_multiplier - 1) * min(1, t / bloom_time_s)`), intensity ramp, and burnout (`Active = false`, `Intensity = 0` at `t >= burn_time_s`).
  - `SimWorld.CreateBallistic` and snapshot schema `10` across `CaptureSnapshot` / `TryRestoreSnapshot` / `CloneForScratch` / `ComputeStateHash`.
- **Tests (`SimTests/BallisticTests.cs`):**
  - 5 tests covering YAML/binary round-trip & validation, deterministic Gaussian launch dispersion, cold vs. hot air drag & bullet drop, chaff/flare bloom & burnout, and snapshot schema `10` + `0 B` / `0` Gen-0 allocation gate.

## 2. Local Verification Results

All checks ran after the final edit:
- `dotnet format --verify-no-changes`: **passed** (exit code 0).
- `dotnet build -c Release`: **passed** (`0` warnings, `0` errors).
- `dotnet test -c Release --no-build`: **passed** (`307` passed, `0` failed, `4` skipped private `SharedTableTests`).
- `dotnet test -c Release -p:SimInvariants=true`: **passed** (`308` passed, `0` failed, `4` skipped).
- `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/`: **passed** (`atmospheres=1 terrains=1 config-set-hash=0xff34a221fc8e9829 airframes=1`).

## Knowledge to record

- `SimCore` Phase 2H 3-DOF ballistic projectiles, chaff clouds, and flares use production role `5` (`SimDefRole.Ballistic`), section `1`, payload schema `1`, and snapshot schema `10`, with deterministic Box-Muller launch dispersion via `SimWorld` RNG and temperature/altitude-sensitive drag (`SimCore/BallisticDefinition.cs`, `SimCore/BallisticDynamics.cs`, `SimCore/SimWorld.cs`).
