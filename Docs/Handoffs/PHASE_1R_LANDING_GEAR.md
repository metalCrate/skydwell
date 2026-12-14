# Phase 1R landing gear

Phase 1 basic ground operations per ROADMAP and MILSIM_R_OTHER. See CONTRACTS for limits. Synthetic tests only. No aircraft data, calibration or production fixture changes. No physical validation.

Local verification on Windows

- dotnet format --verify-no-changes passed after whitespace correction, workspace loading warning.
- dotnet build -c Release passed with zero warnings and errors.
- dotnet test -c Release --no-build passed 274/274 including allocation, replay hash, RNG and scratch isolation.
- dotnet test -c Release -p:SimInvariants=true --artifacts-path (fresh temporary directory) passed 275/275.
- dotnet run --project SimCli -c Release -- verify-configs configs/ returned 0xff34a221fc8e9829.
- Gear test measured 0 allocated bytes over 20 two-substep ticks. Checked snapshot continuation and equivalence to two 120 Hz steps. No hosted CI.

## Knowledge to record

Gear is opt-in through section 3 and snapshot schema 7. Terrain is shared with ground effect but either can be enabled alone. See SimCore/FlightDynamics.cs, SimCore/SimWorld.cs and Docs/CONTRACTS.md.

## Response to review 197

- 1R-001 preserved gear in table copies and tested all three transformations.
- 1R-002 added the optional mapping to AIRFRAME_SCHEMA.
- 1R-003 pinned snapshot schema and isolated both commands in hash tests.
- 1R-004 checked drag magnitude and moment, mirrored and sloped contacts, substep cap and section and scalar validation. Clamp before integer conversion to avoid overflow for large dt.
- Same local commands passed after fixes. Release 277/277, invariant 278/278, same config hash and format workspace warning. Pending independent recheck.
