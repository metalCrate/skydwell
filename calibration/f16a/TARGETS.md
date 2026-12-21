# F-16A NASA reference targets

[f16a_nasa_reference.yaml](f16a_nasa_reference.yaml) is `draft` and **incomplete**: `SimCli` rejects it, by intent. It is a research configuration and claims no Block 10 production fidelity. See [SOURCES.md](SOURCES.md) and [SOLVER_GAPS.md](SOLVER_GAPS.md).

```
python calibration/f16a/verify-reference.py
```

[verify-reference.py](verify-reference.py) checks the draft's values against the NESC figures in [reference.json](reference.json) and computes the trim point's coefficients. It runs apart from the `SimTests` suite.

## Targets

All are model-to-model. None is an independent flight-test measurement. No tolerance is set.

| Target | Value | Solver result |
| --- | --- | --- |
| UMN low fidelity, level trim at 4,572 m, 152.4 m/s, CG 30% MAC | thrust 9,433 N, elevator -2.46°, alpha 4.47° | none: no airframe to run |
| Same point, derived | C_L 0.362, C_D 0.0376, L/D 9.61 | none |
| NESC F-16 check cases 11, 12, 13.1–13.4, 15, 16 | datasets not downloaded | none |
| DAVE-ML static check values | inside the package, not downloaded | none |

The trim point is from a different configuration than the NESC one (CG 30% against 25% MAC, mass 0.05% lower). It is a sanity point, not an NESC target.

## Missing data

1. The NESC F-16 package: aerodynamic, engine, inertia and control models with their static check values.
2. The NESC check-case time histories.
3. A licence or distribution statement for both.
4. TP-1538 and TM-2003-212145.

The numerical aerodynamic and propulsion datasets are the user's to supply. No station split is to be invented; the table representation of [ADR 0003](../../Docs/adr/0003-aerodynamic-representations.md) is not yet implemented.

## Reference configuration and Case 11

Supplied by the user on 2026-12-14 and not checked against the NESC datasets.

- Aerodynamic moment reference 35% MAC, CG 25% MAC, no lateral or vertical CG offset.
- I_xz = 1,331.4 kg·m², positive as ∫xz dm; the UMN equations of motion use the same sign.
- Case 11: 3,051.96 m MSL, true airspeed 172.42 m/s, course 45°, US Standard Atmosphere 1976, no wind, zero angular rates, straight and level, 180 s, stability augmentation off, trimmed before integration.
- NASA flies it on a rotating WGS-84 ellipsoid with J2 gravity. Any version here is a **flat-Earth adaptation** for internal verification, with no tolerance against the NASA trajectory.

## Separate approximate test fixture — 2026-12-21

The targets above belong to the rejected research draft and none is newly claimed as met. The separate [approximate F-16 subsonic test fixture](TEST_AIRFRAME.md) uses available DAVE-ML/NESC data plus explicit guesses for engine lag and generic FBW gains. Its focused checks are fixture acceptance only; they are not production F-16 performance, NESC trajectory validation, or a tolerance against the UMN sanity point.
