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
5. A decision on how station parameters are to be obtained, or on adding a tabulated whole-aircraft aerodynamic model to the solver. Neither is made here.
