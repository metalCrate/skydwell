# Phase 1 readiness and validation

Phase 1 remains open under [the roadmap](../ROADMAP.md#phase-1-world-foundation-asset-baking--flight-model). No Phase 2 work started in this change.

## Evidence

- 2C-001. InertiaCouplingTests corrupts each schema 9 flag, both products, and both short and long payloads with consistent outer lengths.
- 2D-003. AerodynamicTablesTests corrupts a complete three-axis term after two constants, including the final grid value, axis metadata, count, rate and coefficient.
- ControlLawTests checks bake rejection of flat, rising and negative third gains. The baker also checks pressure ordering and knot count. Existing binary load rules are unchanged.
- AirframeTests solves the zero-side-force heading for a northbound ground velocity under both wind signs and calm air. It matches the geometric angle to 12 decimal places with negligible yaw moment. This checks steady geometry only, without an autopilot or sustained trimmed trajectory.
- StepResponseTests covers pitch and roll through Mach 2 on synthetic data with extended scheduling. The [1P limitations](PHASE_1P_ENERGY_AND_STEP_RESPONSE.md) still apply. A decreasing schedule can end too early and hold an excessive gain. No aircraft-specific maximum dynamic pressure is declared.
- The CLI and synthetic regression tests exercise performance calculations. Target agreement for two calibrated aircraft remains unverified. The frozen [P-51D draft](../../calibration/p51d/TARGETS.md) records two roll misses. The [F-16A research draft](../../calibration/f16a/TARGETS.md) is incomplete. Calibrated speed, climb, specific excess power and turn targets plus suitable supersonic data and step checks remain prerequisites for sign-off. No aircraft files or calibration changed.

## Local verification

- dotnet format --verify-no-changes passed with workspace loading warning. git diff --check passed.
- dotnet build -c Release passed with zero warnings and errors.
- dotnet test -c Release --no-build passed 285/285 including allocation, replay hash, RNG and scratch isolation gates.
- dotnet test -c Release -p:SimInvariants=true --artifacts-path (fresh temporary directory) passed 286/286.
- dotnet run --project SimCli -c Release -- verify-configs configs/ returned unchanged 0xff34a221fc8e9829.
- pwsh -NoProfile -File SimTests/VerifyAssetFileHandling.ps1 passed on Windows. Hosted CI was not run.
- No tick changes or new allocation measurement. Existing zero-allocation checks passed.

## Knowledge to record

SimCli/ConfigBaker.cs requires descending gains for new YAML. Docs/CONTRACTS.md distinguishes this from the legacy binary reader and from operating envelope coverage.
