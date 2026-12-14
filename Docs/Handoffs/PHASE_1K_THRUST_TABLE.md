# Phase 1K thrust table handoff

An airframe can scale maximum thrust by an optional table of multipliers over geometric altitude and Mach, applied to the spooled throttle. Airframe pack schema 7 carries it; airframes without a table bake as before. `IAtmosphereService` gained `GeometricAltitudeM` so the table uses mean-sea-level altitude when the world origin is raised. Behavior and layout are in [CONTRACTS.md](../CONTRACTS.md), tests in [ThrustTableTests.cs](../../SimTests/ThrustTableTests.cs). A `thrust table` replay gate was added; the seven earlier digests are unchanged.

[AIRFRAME_SCHEMA.md](../AIRFRAME_SCHEMA.md) lists the accepted airframe keys, and a test bakes its example. It records one gap for calibration: the baker rejects the `meta` provenance block that the asset rules require.

All table values are synthetic. No default config changed.

## Verification

Windows x64, 2026-12-14, local only. `dotnet test -c Release` passed 91/91, including zero allocations over 1,000 warmed ticks with a table, and a fresh `SIM_INVARIANTS` build passed 92/92. Format verification, `verify-configs` and the eight analyzer fixtures passed. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run. Hosted CI has not run.

## Independent approval

Moldarium review #105 approved `e98dfdbc5f36da063394eac54c54d587830307be` with no open findings. The [independent report](review-105-7c9c13511b3147f8bb7f5a4cece9aefb.md) records the assessment. The reviewer used static inspection; the results above were verified locally.
