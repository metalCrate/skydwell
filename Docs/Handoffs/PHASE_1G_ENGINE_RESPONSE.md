# Phase 1G engine response lag handoff

Thrust can follow the commanded throttle through one opt-in first-order time constant. The first tick seeds the engine state from its command. The state is part of snapshots, scratch copies and state hashes. Airframe pack schema 4 carries the constant, and configurations without it still bake as schemas 1 to 3. The layout is in [CONTRACTS.md](../CONTRACTS.md), which now also records the Phase 1F schema 3 layout. Tests are in [EngineResponseTests.cs](../../SimTests/EngineResponseTests.cs).

Thrust variation with Mach and altitude, separate spool-up and spool-down rates, fuel-dependent mass and calibration remain later work. No default config changed.

## Verification

Windows x64, 2026-12-14, local only. Hosted CI has not run on this candidate.

| Command | Result |
|---|---|
| `dotnet format --verify-no-changes` | exit 0 |
| `dotnet build -c Release` | 0 warnings, 0 errors |
| `dotnet test -c Release --no-build` | 50/50 passed, including zero allocations over 1,000 warmed ticks with engine lag |
| `dotnet test -c Release -p:SimInvariants=true --artifacts-path <fresh directory>` | 51/51 passed |
| `dotnet run --project SimCli -c Release -- verify-configs configs/` | config set `0xff34a221fc8e9829` |
| Eight isolated analyzer fixture builds from bash | Clean built; the seven negative fixtures failed with their expected IDs |

A trailing-space fix for the formatter was made after the invariant, analyzer and replay runs; format, build and Release tests were rerun after it. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run.

CLI `run-airframe`, 240 ticks:

| Scenario | Digest | Result |
|---|---|---|
| Phase 1D default | `ABB6C342268B12D99EC8B7B0515D1EC696343E02D61988ED15E2C497DE5EC04D` | unchanged |
| Phase 1E extended | `6EAE6498578D344316B756E0A6F780A12C71B40E61502574AE3DEEA463A86712` | unchanged |
| Phase 1F lagged tails | `3CD1C0BA3D772B53B556D5B988C0863D71B985BEEE1E08E5A202969642A7466B` | matches a build of `a44ffdd` |
| Phase 1G, default airframe plus `thrust_lag_ms: 800` | `C8AF0473FCB18A33F45F627EA25F1C9C40E2790EAEEE1A9887D998E94F55BB45` | same across two runs |

## Independent approval

Moldarium review #69 approved `d2c6b026eacb2314ddba5255d1df57c3be1cb95c` with no open findings. The [independent report](review-69-a74f801cd7b44746851b80a94c54efa0.md) records the assessment. The reviewer used static inspection; the results above were verified locally. It noted the repeated `Spool` call per tick as a minor efficiency point, and that YAML finiteness checking for the thrust constant relies on a helper outside the diff.
