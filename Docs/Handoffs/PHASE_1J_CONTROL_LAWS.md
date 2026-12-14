# Phase 1J control laws handoff

An airframe can opt into direct, stability-augmented or fly-by-wire control. Every tuning value is in the airframe pack (schema 6); deflection limits are the existing station control limits. The model and layout are in [CONTRACTS.md](../CONTRACTS.md), the laws in [ControlLaws.cs](../../SimCore/ControlLaws.cs), tests in [ControlLawTests.cs](../../SimTests/ControlLawTests.cs). A `fly-by-wire` replay gate was added to the frozen set; the six earlier digests are unchanged.

The tuning values in the tests are synthetic and picked for the 1,000 kg trainer. They are not stability-analyzed across the envelope: load-factor tracking is checked at one speed and pull, and the angle-of-attack boundary at one low speed. The boundaries shape the command and can be overshot. Virtual Instructor, runtime mode switching, control compression and the Mach 0.25 to 2.0 step-response gate remain later work. No default config changed.

[REFERENCE_AIRFRAMES.md](../research/REFERENCE_AIRFRAMES.md) now records the user's decisions on the calibration prerequisites.

## Verification

Windows x64, 2026-12-14, local only. `dotnet test -c Release` passed 75/75, including zero allocations over 1,000 warmed fly-by-wire ticks, and a fresh `SIM_INVARIANTS` build passed 76/76. Format verification, `verify-configs` and the eight analyzer fixtures passed. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run. Hosted CI has not run.

## Independent review

Pending.
