# Phase 1E station polar handoff

The synthetic model uses optional, per-station post-stall continuation and Mach knots. Schema 1 asset behavior and the Phase 1D example remain the control. The schema 2 test asset is [extended-airframe.yaml](../../SimTests/PolarFixtures/extended-airframe.yaml). It is synthetic and separate from the default config set.

The test suite checks the lift and drag values at the critical angle, midpoint and residual plateau; continuity at the critical angle; both signs of incidence; low, intermediate and high Mach values; local sound-speed effects in the normal flight load path; immutable mirrored wing coefficients; unsupported pack schema and malformed extension rejection; deterministic tick replay; and warmed step allocation.

A full flight-envelope model and calibrated coefficients remain later work. The Mach knot model here controls lift increment and additive wave drag. It can supply either effect independently. Tail airflow lag, propulsion lag and fuel-dependent mass are outside this ticket.

Independent review is pending.

## Verification

Windows x64, SDK 9.0.302 and runtime .NET 8.0.25. Release build passed with zero warnings and errors. Release tests passed 41/41 and a fresh invariant artifact build passed 42/42. The eight isolated analyzer fixtures passed. The Windows asset file-handling fixture passed, and format verification exited successfully with the existing workspace-loading warning.

On the normal default configuration set, baked config identity stayed `0xff34a221fc8e9829` and the approved 240-tick Phase 1D replay stayed `ABB6C342268B12D99EC8B7B0515D1EC696343E02D61988ED15E2C497DE5EC04D`. Staging the extended fixture alongside the defaults produced config identity `0xab72b849b8f1ee80`. Two independent 240-tick CLI calls returned `6EAE6498578D344316B756E0A6F780A12C71B40E61502574AE3DEEA463A86712` for the extended airframe. The default CLI launch stays below activation of the extension in that scenario. Targeted station tests exercise the post-stall regime, and the flight integration tests use a controlled sound speed to exercise Mach interpolation. The extended flight allocation fixture measured zero thread allocations over 1,000 warmed ticks. Hosted CI has not run on this local candidate.

## Independent approval

Moldarium review #59 approved `91663f696da8e1b302635bfafc613b13462e8a9d` with no blocking findings. The [independent report](review-59-f97cb41bafb843c1a195c271414f3e05.md) records the compatibility, polar, and integration assessment. Separate numeric flight-load assertions for each tail extension remain a non-blocking coverage observation. The reviewer used static inspection; the Release, invariant, replay and allocation results above were verified locally.
