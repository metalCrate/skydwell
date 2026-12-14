# Phase 2B — aerodynamic representations decision

Requirements the user approved on 2026-12-14:

- Record an architecture decision and amend the locked specifications: replace the five-station requirement with one configured representation, dynamics, actuator constraints and control laws shared by human and AI pilots. Keep the station model supported, make representations exclusive, and decouple control limits and diagnostics from stations.
- Apply moment-reference transfers once, keep the legacy zero-product-of-inertia path, clamp out-of-range lookups with diagnostic flags, reject malformed data, stay deterministic and allocation-free, and document the damage limitation.
- Do not add planetary geodesy for Case 11. Keep the Mach 2 milestone open. Resolve the minor documentation findings and record the peak-roll coverage gap.
- No solver implementation in this phase, no F-16 calibration, no invented parameters and no dataset search. Keep the P-51D frozen.
