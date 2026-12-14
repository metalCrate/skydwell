# Phase 1F tail airflow lag handoff

The horizontal and vertical stabilizers have independent, opt-in first-order lag on local incidence. The first valid airflow sample initializes each filter, zero flow preserves its memory, and direct control offsets stay immediate. The filter state is part of snapshots, scratch copies and state hashes.

Airframe pack schema 3 carries the two time constants. The loader still accepts schemas 1 and 2, and the baker emits them for configurations without lag. The synthetic test asset is [lagged-airframe.yaml](../../SimTests/TailFixtures/lagged-airframe.yaml). Numeric tail-load checks are in [TailAirflowTests.cs](../../SimTests/TailAirflowTests.cs).

Calibration, propulsion response and fuel-dependent mass remain later work. No calibration values changed.

## Verification

Windows x64, 2026-12-14, local only. Hosted CI has not run on this candidate.

| Command | Result |
|---|---|
| `dotnet format --verify-no-changes` | exit 0, with the existing workspace-loading warning |
| `dotnet build -c Release` | 0 warnings, 0 errors |
| `dotnet test -c Release --no-build` | 47/47 passed, including snapshot restore, scratch isolation and zero allocations over 1,000 warmed lagged ticks |
| `dotnet test -c Release -p:SimInvariants=true --artifacts-path <fresh directory>` | 48/48 passed |
| `dotnet run --project SimCli -c Release -- verify-configs configs/` | config set `0xff34a221fc8e9829` |
| Eight isolated analyzer fixture builds | Clean built; Linq, Random, Clock, ExplicitConcat failed with RS0030; Interpolation with SKY001; Add and AddAssign with SKY002 |

`Verify.ps1` and `VerifyAssetFileHandling.ps1` require PowerShell 7, which is not installed here. The analyzer fixtures were built one by one from bash with the same exit-code and diagnostic-ID expectations. The file-handling script was not run; this change does not touch pack file opening or link checks.

CLI `run-airframe`, 240 ticks, standard atmosphere and flat grass:

| Baseline | Digest | Result |
|---|---|---|
| Phase 1D, default config set | `ABB6C342268B12D99EC8B7B0515D1EC696343E02D61988ED15E2C497DE5EC04D` | unchanged |
| Phase 1E, extended airframe | `6EAE6498578D344316B756E0A6F780A12C71B40E61502574AE3DEEA463A86712` | unchanged |

The extended config set identity is also unchanged at `0xab72b849b8f1ee80`.

## Independent approval

Moldarium review #62 approved `a44ffddc47a6c059d1f21c6e2f189144e327e216` with no open findings. [Round 1](review-62-72e9d294a2ec47ff8baa44b900667bb8.md) requested changes: 1F-001 (High, snapshot filter state) and 1F-002 (Low, loader validation of time constants). The author disputed both with code excerpts, without changing the code, and the [recheck](review-62-5c1c5dc480634747b826718ac0f5a8e9.md) by the same model dismissed them. The reviewer used static inspection; the results above were verified locally. A crafted schema 3 pack with a negative time constant has no dedicated loader test.
