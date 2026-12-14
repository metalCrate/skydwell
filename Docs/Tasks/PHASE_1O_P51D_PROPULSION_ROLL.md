# Phase 1O — P-51D propulsion, ceiling and roll diagnosis

Requirements the user supplied on 2026-12-14:

- Keep the solver and wing calibration. Add thrust-table points from the TSCEP5E-1908 climb horsepower, keeping level speeds. Horsepower is sourced; efficiency, exhaust thrust and multipliers are derived.
- Add the 12,192 m and 12,680 m climb points and the absolute ceiling. Report best climb apart from climb at the reference speed, with thrust, drag, power, efficiency and trim.
- Reproduce both roll tests from stabilized conditions, record the time histories and investigate the two-half-wing approximation. No P-51-specific roll cap or load multiplier; keep the aileron value.
- Preserve passing tests, mark parameter provenance, keep the turn informational and do not invent inertia or fuel states below the zero-fuel mass.

Results are in [TARGETS.md](../../calibration/p51d/TARGETS.md).
