# Phase 2A — P-51D baseline freeze and F-16A research reference

Requirements the user supplied on 2026-12-14:

- Freeze the P-51D calibration as a provisional baseline, keep it `draft`, record its limitations, keep its performance results as regressions and add no P-51D-specific compensating parameter.
- Start `f16a_nasa_reference` (`draft`, no production Block 10 claim) from the NASA NESC, TP-1538, TM-2003-212145, DAVE-ML, SimuPy Flight and University of Minnesota references.
- Produce a draft definition, targets, a source manifest, a provenance matrix, an external reference verification suite and a solver capability gap report. Compare the shared solver with the reference before any solver change. Report missing data instead of manufacturing it, and do not treat simulated trajectories as flight-test measurements.

Results are in [TARGETS.md](../../calibration/f16a/TARGETS.md). The solver comparison is open: it needs data not yet downloaded and a parameter decision.
