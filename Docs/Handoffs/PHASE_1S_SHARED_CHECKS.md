# Phase 1S shared flight-model checks

The approved development path separates shared mechanism verification from aircraft acceptance. The [Phase 1 readiness assessment](PHASE_1_READINESS.md) still applies. F-16-specific research is suspended. The F-16A stays draft and the P-51D stays frozen. No calibration or production code changed.

## Reproduce

Run from the checkout in PowerShell with the supplied CSV directories under calibration/reference.

```powershell
$env:SKYDWELL_REFERENCE_ROOT = (Resolve-Path calibration/reference).Path
dotnet test -c Release --filter FullyQualifiedName~SharedTableTests
```

Without the variable the four local checks report skipped and the synthetic test runs. With the variable set, missing or changed files fail. SHA-256 pins the exact CSV bytes including line endings. Keep the archives outside Git. No PDF or supplied script is needed.

## Scope

- Synthetic inputs exercise a Mach and elevator cross term with signed pitch rates through Mach 2 and a flagged query above the edge. The analytic function checks interpolation, axis order and rate selection. It makes no prediction about transonic airflow.
- TP-3355 Figure 31 uses three separate digitized Mach series on the conventional model reference. The horizontal input is the digitized coordinate. No common-reference lateral coefficients enter this test.
- CR-158922 uses 24 provisional three-point traces. Page, test, run, configuration, coefficient, angle and Mach stay separate. Ambiguous symbols cannot establish physical acceptance.
- The additional subsonic research tables exercise pitch damping versus angle of attack and twelve separate fixed-angle elevator curves. No engine tables or visual thrust estimates enter the checks.

The Cm slot serves as a scalar lookup output only. No physical conversion to pitching moment, geometry, forces, trim or a common aircraft is implied. Each reference check evaluates every knot and an interior point against arithmetic on that same curve. Twelve decimal places checks numerical arithmetic only. Digitization uncertainty and source accuracy remain independent of that tolerance.

## Deferred research

Retain requirements for configuration-matched transonic and supersonic control and damping, installed propulsion and fuel flow, mass and CG envelope, control schedules, and independent speed, climb and turn targets. Preserve source, axis, normalization, moment reference, uncertainty and licensing distinctions. No full-envelope or production validation is claimed.

## Local verification

- dotnet format --verify-no-changes passed with workspace loading warning. dotnet build -c Release passed without warnings or errors.
- dotnet test -c Release --no-build passed 290/290 with references, including replay hash, RNG, scratch and zero-allocation gates. No new tick allocation measurement.
- dotnet test -c Release -p:SimInvariants=true --artifacts-path (fresh temporary directory) passed 291/291 with references.
- dotnet run --project SimCli -c Release -- verify-configs configs/ returned unchanged 0xff34a221fc8e9829.
- Without the variable, the focused suite passed one and skipped four. Hosted CI was not run.

## Knowledge to record

SimTests/SharedTableTests.cs exercises isolated scalar inputs. Docs/ROADMAP.md retains separate aircraft acceptance gates. Further aircraft-specific research is deferred by user direction.
