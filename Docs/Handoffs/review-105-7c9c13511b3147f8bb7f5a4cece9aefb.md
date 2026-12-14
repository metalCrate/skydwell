# Automated review

Commit: e98dfdbc5f36da063394eac54c54d587830307be

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (low)

APPROVED

## Scope

Reviewed the supplied diff for the Phase 1K altitude/Mach thrust table implementation, airframe schema 7, schema reference documentation, and related tests. Focus areas: table interpolation and edge clamping, validation, binary layout and backward compatibility, thrust/fuel behavior, replay-state implications, and documentation compliance.

## Findings

No blocking correctness, regression, or task-compliance findings.

- `SimCore/ThrustTable.cs` implements bilinear interpolation with strict increasing-axis validation, nonnegative Mach, finite nonnegative multipliers, and clamping at grid edges without extrapolation.
- `SimCore/FlightDynamics.cs` applies the multiplier to the spooled throttle after engine lag, uses CG air-relative speed over local speed of sound for Mach, and uses geometric MSL altitude through `IAtmosphereService.GeometricAltitudeM`. Fuel remains driven by throttle rather than the multiplier.
- `SimCore/SimDef.cs` and `SimCli/ConfigBaker.cs` consistently implement schema 7 layout: existing base/stations, lag constants, fuel flag/values, thrust table, then control flag/optional control block. Existing schema paths are unchanged when no table is present.
- `SimCore/WorldServiceContracts.cs` and `SimCore/AtmosphereService.cs` add the altitude hook with a source-compatible default implementation and raised-origin behavior.
- `SimTests/ThrustTableTests.cs` covers falling/rising Mach curves, interpolation/clamping, raised-origin altitude, spooled-throttle scaling, unchanged fuel flow, schema baking/loading, invalid table rejection, non-allocation over warmed ticks, and the documented schema example.
- `Docs/CONTRACTS.md`, `Docs/AIRFRAME_SCHEMA.md`, and the task/handoff documents describe the implemented behavior and acknowledged gaps consistently with the task.

## Evidence

- Table evaluation and validation: `SimCore/ThrustTable.cs`
- Runtime application: `SimCore/FlightDynamics.cs`
- Schema 7 write/read layout: `SimCli/ConfigBaker.cs`, `SimCore/SimDef.cs`
- Altitude contract and implementation: `SimCore/WorldServiceContracts.cs`, `SimCore/AtmosphereService.cs`
- Tests and replay gate: `SimTests/ThrustTableTests.cs`, `SimTests/Baselines/FlightReplayGateTests.cs`
- Documentation: `Docs/CONTRACTS.md`, `Docs/AIRFRAME_SCHEMA.md`, `Docs/Tasks/PHASE_1K_THRUST_TABLE.md`, `Docs/Handoffs/PHASE_1K_THRUST_TABLE.md`

## Verification limits

I did not run commands or tests; only the supplied diff was reviewed. The handoff reports Windows local test passes (`91/91`, invariant build `92/92`) and notes that `VerifyAssetFileHandling.ps1` and hosted CI were not run. The outer `SimDef.Load` exception-wrapping code is outside the supplied diff, so constructor validation error conversion was not independently inspected; the added tests target that behavior.
