# Phase 1N — Induced drag basis and calibration diagnostics

Requirements the user supplied on 2026-12-14, from a second AI review of the P-51D draft:

- Add a versioned induced drag calculation on total lift, keeping legacy aircraft and replay compatibility.
- Report aerodynamic stall separately from elevator saturation, plus maximum lift-to-drag, trim attitude, surface use and roll damping.
- Run targets at individual aircraft masses, distinguish indicated from equivalent airspeed, and add roll and stall validation.
- Keep wing camber and incidence limit; use aileron 0.025 and elevator 0.30 rad as initial values.
- Remove or correct erroneous citations, keep the aircraft `draft`, and document what the solver cannot reproduce instead of bending aircraft values.

Targets and results are in [TARGETS.md](../../calibration/p51d/TARGETS.md).
