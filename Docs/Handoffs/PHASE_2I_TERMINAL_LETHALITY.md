# Phase 2I — Terminal Lethality Handoff

## 1. Summary

Implemented **Phase 2I** on top of the approved Phase 2H baseline (`852d56c`):

- **Decoupled Evaluation Module (`SimCore/TerminalLethality.cs`, `Docs/CONTRACTS.md`, `Docs/ROADMAP.md`):**
  - `TerminalLethality.ComputeSweptCpa`: analytical linear-segment swept CPA over `[0, dt]` (exact for constant-velocity Mach 5 head-on closure at both `120 Hz` and `25 Hz`).
  - `TerminalLethality.Evaluate`: enforces `ArmingDelayS`, `ProximityRadiusM`, directional `FragConeHalfAngleRad` off-boresight check and cosine cone profile, inverse-square fragment areal density, deposited energy, and deterministic `SubsystemKills` (`AirframeDestroyed`, `EngineFailed`, `RadarOffline`, `EwOffline`, `PilotIncapacitated`) with zero managed allocations.
  - `TerminalLethality.WriteFailureReplay`: emits deterministic `SKYDWELL_REPLAY_V1` `.replay` diagnostic dumps on failing shots.
- **Tests (`SimTests/TerminalLethalityTests.cs`):**
  - 5 tests covering Mach 5 head-on swept CPA (`< 1e-3 m` at `120 Hz` and `25 Hz`), arming delay gating, directional frag-cone rejection & range scaling, deterministic subsystem kills + `0 B` / `0` Gen-0 allocation gate, and `.replay` failure dump.

## Knowledge to record

- `SimCore` Phase 2I terminal lethality is a decoupled evaluation module (`TerminalLethality`) using linear-segment swept CPA, arming delay, directional frag-cone density, discrete `SubsystemKills`, and deterministic `SKYDWELL_REPLAY_V1` `.replay` failure dumps (`SimCore/TerminalLethality.cs`, `Docs/CONTRACTS.md`).
