# Phase 1I replay gates handoff

[FlightReplayGateTests.cs](../../SimTests/Baselines/FlightReplayGateTests.cs) pins six state digests for one scripted maneuver: throttle steps, pitch, roll and yaw inputs, starting with a 6 m/s sink. The digests are recorded from the solver as approved through Phase 1H. No solver code, asset or default config changed.

The gates cover the packs' bytes and names, the replayed flight state and the hashed extension state. They are not calibration checks: they detect change, not correctness.

The digests were recorded on Windows x64 with .NET 8. They have not been checked on another platform, and hosted CI runs only the asset pipeline tests, so these gates run locally.

## Verification

Windows x64, 2026-12-14. `dotnet test -c Release` passed 65/65 on two runs, and a fresh `SIM_INVARIANTS` build passed 66/66 with the same digests. Format verification, `verify-configs` and the eight analyzer fixtures passed. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run.

## Independent approval

Moldarium review #84 approved `7d79b6d4be200fc5d9f388944131251b71c71789` with no open findings. The [independent report](review-84-287129e2356e4578968e05a6af430883.md) records the assessment. The reviewer used static inspection and could not validate the digest values; those were verified by local runs. It noted, without blocking, that the gates do not run in hosted CI.
