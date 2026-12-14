# Phase 1H fuel burn and mass properties handoff

An airframe can opt into fuel. Mass, principal inertia and the longitudinal CG follow the remaining fuel, station arms are measured from the moving CG, and an empty tank stops thrust. Burned fuel is part of snapshots, scratch copies and state hashes. Airframe pack schema 5 carries the fuel definition; configurations without it bake as before. The model and layout are in [CONTRACTS.md](../CONTRACTS.md), tests in [FuelMassTests.cs](../../SimTests/FuelMassTests.cs).

All values are synthetic. No reference aircraft data was requested or used, and no default config changed. Per the user's constraint, real reference data waits for the start of the first reference airframe calibration.

## Verification

Windows x64, 2026-12-14, local only. Hosted CI has not run on this candidate.

| Command | Result |
|---|---|
| `dotnet format --verify-no-changes` | exit 0 |
| `dotnet test -c Release` | 59/59 passed, including zero allocations over 1,000 warmed fuelled ticks |
| `dotnet test -c Release -p:SimInvariants=true --artifacts-path <fresh directory>` | 60/60 passed |
| `dotnet run --project SimCli -c Release -- verify-configs configs/` | config set `0xff34a221fc8e9829` |
| Eight isolated analyzer fixture builds from bash | Clean built; the seven negative fixtures failed with their expected IDs |

`VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run.

CLI `run-airframe`, 240 ticks:

| Scenario | Digest | Result |
|---|---|---|
| Phase 1D default | `ABB6C342268B12D99EC8B7B0515D1EC696343E02D61988ED15E2C497DE5EC04D` | unchanged |
| Phase 1E extended | `6EAE6498578D344316B756E0A6F780A12C71B40E61502574AE3DEEA463A86712` | unchanged |
| Phase 1F lagged tails | `3CD1C0BA3D772B53B556D5B988C0863D71B985BEEE1E08E5A202969642A7466B` | unchanged |
| Phase 1G engine lag | `C8AF0473FCB18A33F45F627EA25F1C9C40E2790EAEEE1A9887D998E94F55BB45` | unchanged |
| Phase 1H, default airframe plus synthetic fuel | `34D5B9851DBC33DFCF5537C8B12D1CAC57CD03CC1544A6E19C7B559684D7EB3E` | same across two runs |

The 1H scenario adds 200 kg capacity, 0.5 kg/s full-throttle flow, full inertia (2000, 2500, 4000) and a 0.1 m full-fuel CG shift.

## Independent approval

Moldarium review #76 approved `26f184105f9a12f2e221fc552008e645a8713a76` with no open findings. The [independent report](review-76-c8bb4ce3fd97469e96c0b754552c1d3d.md) records the assessment. The reviewer used static inspection; the results above were verified locally. It noted, without blocking, that the baker leaves some fuel value checks to pack loading.
