# Phase 1D headless airframe handoff

The role 3 synthetic airframe uses one immutable right-wing definition mirrored about body Y, two stabilizers, and fuselage drag. The fixture parameters are synthetic and carry no airframe calibration claim. Each station samples the shared atmosphere at its transformed world position and gets local flow from air-relative CG velocity and body rotation. The body loads pass through the normal atmosphere and kinematics tick phase.

The slice uses bounded linear incidence coefficients, direct control deflections, constant diagonal inertia and linear throttle-to-thrust. It integrates ENU position and velocity and FRD rates with a normalized body-to-world quaternion. The terrain service supplies the CLI's initial height datum. No ground contact is resolved. Later slices own aerodynamic calibration, detailed propulsion, control laws, fuel changes and ground operations.

Flight snapshots use schema 2 and preserve the selected pack identities, velocity, attitude and body rates. The previous synthetic scaffold and its schema 1 hash path remain available. See [the airframe contract](../CONTRACTS.md#phase-1d-headless-airframe) for payload fields and replay details.

## Run the fixture

```text
dotnet run --project SimCli -c Release -- verify-configs configs/
dotnet run --project SimCli -c Release -- bake-configs configs/ artifacts/phase-1d-packs
dotnet run --project SimCli -c Release -- run-airframe artifacts/phase-1d-packs synthetic-airframe.simdef standard-atmosphere.simdef flat-grass.simdef 240
```

Independent review is pending.

## Verification

Windows x64, SDK 9.0.302, runtime .NET 8.0.25. Release build passed with zero warnings and errors, and Release tests passed 33/33. A fresh invariant artifact build passed 34/34. Format verification exited successfully with the existing workspace-loading warning. All eight isolated analyzer fixtures passed. The Windows asset file-handling fixture passed, including trailing separators, hard-link aliases, linked paths and opened-handle confinement.

The production CLI verification and disk bake agreed on config identity `0xff34a221fc8e9829`. Two independent 240-tick CLI invocations returned identical output:

```text
ticks=240 position-m=(0.05130475211264039,118.34348740620686,997.0967892160331) state-sha256=ABB6C342268B12D99EC8B7B0515D1EC696343E02D61988ED15E2C497DE5EC04D
```

The no-argument scaffold CLI preserved its 120-tick digest `61FDF05D1D20D9A578A8F9C799C339380A41F6002088B557BF443561EAC5EFED`. The warmed flight fixture measured zero thread allocations over 1,000 additional normal ticks. Hosted CI has not run on this local candidate.

## Response to independent review #53

- **1D-001 · Induced drag.** The explicit polar is C_D = C_D0 + k × (C_L − C_L0)². This is the increment-based convention already described in the [flight-model design](../design/SIMPLIFIED_FM.md#2-analytical-polars-and-compressibility). C_D0 is the configured baseline drag at zero effective incidence and includes any baseline lift contribution. The contract now spells out that convention and the test checks the full expected axial force at zero incidence with nonzero wing lift. The flight force calculation is unchanged.
- **1D-002 · Scratch compatibility.** The preallocated scratch API rejects incompatible worlds. It does not create worlds or attach a new configuration. The compatibility predicate already compares both selected pack paths together with timestep, config hash and capacities, so a scaffold destination cannot pass a flight copy. The contract now tells callers to provision a compatible flight world through the flight factory. The copy entry point explicitly rejects a null destination. Tests verify rejection of null, scaffold and differently configured flight destinations before mutation and retain the compatible copy test.

On Windows, the revised Release suite passed 35/35 and the clean invariant artifact build passed 36/36. Format verification passed with the existing workspace-loading warning. The packed 240-tick replay again produced `ABB6C342268B12D99EC8B7B0515D1EC696343E02D61988ED15E2C497DE5EC04D`. The two findings await independent recheck.

## Independent approval

Moldarium recheck #57 approved `7563a7786ff831b6c4a334ac88963ab84ba00eb1` and resolved 1D-001 and 1D-002. The [independent report](review-57-f2c5a15680d2471d91c21387cdf2bf3f.md) records the static verdict. The 35 Release tests, 36 invariant tests, and unchanged 240-tick digest were verified locally as recorded above.
