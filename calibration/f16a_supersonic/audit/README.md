# Track B2 numbers and disclosed-gaps audit — evidence index

Status: audit evidence, current (22 December 2026)

This directory holds the reproducible evidence for
[Docs/Handoffs/AUDIT_B2_NUMBERS_AND_DISCLOSED_GAPS.md](../../../Docs/Handoffs/AUDIT_B2_NUMBERS_AND_DISCLOSED_GAPS.md).
The audit read the committed B2 asset/evidence at HEAD `5b1c24df91716ed29b1207c279da7a851d6f6d1a`
(reviewed code/spec/evidence candidate `1fea07b1afef4c8c98cb504b14af6d083b2c4ce5`). It changed no
tracked B2 source, asset, spec, config or committed report. Everything here is either read-only
recomputation or a clearly labelled **new exploratory scratch probe** that is not part of the B2
acceptance suite.

## Contents

| Path | What it is |
| --- | --- |
| `scripts/quick_numbers.py` | Stdlib Python recomputation of the 10 km energy-height trapezoid, mean `Ps`, installed-thrust/drag budget, and ISA dynamic pressure for all 29 tuning scenarios. Run from the repository root. |
| `scripts/budget_sensitivity.py` | Drag decomposition from the authored wave-drag table and fixed-drag thrust/extra-drag sensitivity. Run from the repository root. |
| `scripts/thrust_vs_icas.py` | Model AB thrust at M1.0 versus the repo-held ICAS 2008 Fig. 4 visual estimates at 0–40 kft. Run from the repository root. |
| `results/quick_numbers.out.txt` | Output of `quick_numbers.py` (deterministic; no timestamps). |
| `results/budget_sensitivity.out.txt` | Output of `budget_sensitivity.py`. |
| `results/thrust_vs_icas.out.txt` | Output of `thrust_vs_icas.py`. |
| `results/transonic_budget_exact.txt` | Independent exact-solver + YAML recomputation of the 10 km budget, reference comparison and fixed-drag sensitivity (`propulsion-auditor` scratch run). |
| `results/envelope_rerun.sha256.txt` | Envelope rerun command and SHA-256 equality with the committed report. |
| `results/envelope_probe.txt` | Scratch C# probe calling internal `PerformanceSolver`/`FlightDynamics`: SL and 4.6 km sustained-turn values, bank versus force load factor, and gate/report checks. |
| `results/q_coverage.txt` | All 29 committed tuning scenarios ranked by initial dynamic pressure. |
| `results/trimmed_reversal_analysis.txt` | New scratch probe output for the trimmed 4.6 km M0.90 reversal (plus untrimmed control and trimmed M0.95/M1.00/M1.10 reproduction). |
| `results/highq_pull_analysis.txt` | New scratch probe output for six added full-stick pulls at q ≈ 76–111 kPa for baseline, winner, flat-tail and steep-tail candidates. |
| `probes/probe_rev_m090.tune.yaml` | Scratch copy of the tune spec with the reversal probe scenarios added and two baseline-violated gates widened so `eval` can run. **Exploratory only — original gate bounds are re-applied in the analysis.** |
| `probes/probe_highq_pull.tune.yaml` | Scratch copy of the tune spec with six high-q pull scenarios added and three baseline-violated lateral late-amplitude gates widened so `eval` can run. **Exploratory only.** |

## What is original committed evidence versus new probe evidence

- **Original, committed, unchanged:** `calibration/f16a_supersonic/ENVELOPE_ACCEPTANCE.md`,
  `evidence/tuning/*`, `evidence/known_bad/*`, `evidence/known_bad_gate_matrix.csv`,
  `f16a-supersonic.tune.yaml`, the generated asset, `simcli`/`AircraftTuner` binaries and tests.
- **New at audit time:** the SL turn value (the shipped runner never reports it); the four trimmed
  4.6 km probes; the six high-q pulls; the high-q reversal points. These were run against the
  committed Release binaries and an unmodified asset/spec copy in a scratch working area. They do
  not change any committed B2 pass/fail status, tuning cost or review verdict.

## Reproduction

From the repository root, with the already-built Release binaries:

```powershell
# 1. Committed envelope report is reproducible byte-for-byte.
dotnet SimCli/bin/Release/net8.0/SimCli.dll envelope artifacts/b2-packs-final f16a_supersonic.simdef 9300 calibration/f16a_supersonic/envelope-acceptance.yaml artifacts/b2-audit/rerun.md
Get-FileHash calibration/f16a_supersonic/ENVELOPE_ACCEPTANCE.md, artifacts/b2-audit/rerun.md -Algorithm SHA256

# 2. Root numerical checks (no build, no writes outside stdout).
python calibration/f16a_supersonic/audit/scripts/quick_numbers.py
python calibration/f16a_supersonic/audit/scripts/budget_sensitivity.py
python calibration/f16a_supersonic/audit/scripts/thrust_vs_icas.py

# 3. Scratch tuner probes (stdout only; `eval` writes no files).
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll eval calibration/f16a_supersonic/audit/probes/probe_rev_m090.tune.yaml
dotnet calibration/tools/AircraftTuner/bin/Release/net8.0/AircraftTuner.dll eval calibration/f16a_supersonic/audit/probes/probe_highq_pull.tune.yaml
```

`eval` on the two scratch specs prints relaxed-gate results because the frozen baseline itself
violates widened gates at the added conditions. The original numeric bounds were reapplied when
deriving every "fails original gate" statement in the audit report. The C# harnesses for
`envelope_probe.txt`, `transonic_budget_exact.txt` and trace extraction were audit-only scratch
projects (assembly name `SimTests` to use the existing internals-visible-to grants); they did not
rebuild or modify tracked projects. Full raw probe logs, scratch harness source, trace CSVs and
dumps remain in the git-ignored `artifacts/b2-audit/` working directory.

## Limits

- ICAS 2008 Fig. 4 and the NESC deck in `calibration/reference/F16_reference_additional_data/`
  (git-ignored external research material) are coarse/provisional comparative data, not flight
  test. ICAS is a Belgian F-16A/B MLU F100 study whose subvariant equivalence to an early PW-200
  is not established; its Fig. 4 points are visual estimates with a subjective ±1,000 lbf reading
  allowance. NESC is a 20,000 lbf static research deck limited to Mach ≤ 1.0. Agreement between
  them is useful corroboration, not proof of a true F-16A value.
- The user's "online-check note" is not committed; the 19–21.5 deg/s advisory band cannot be
  verified from the repository, and `19–21.5` does not appear in tracked files or the Moldarium
  events searched (1704/1705/1710/1712).
- High-q pulls at 1 km M1.25/M1.32 and SL M1.25 are outside the demonstrated level top-speed
  envelope and are best read as shallow-dive or beyond-envelope robustness probes.
