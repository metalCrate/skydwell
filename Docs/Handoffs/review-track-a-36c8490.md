# Independent review — F-16 high-q FBW gain-tail remediation (Track A)

**Reviewer:** `track-a-reviewer`, an independent read-only subagent; model `deepseek/deepseek-v4.1-flash-1214`. This is a manual independent review, not a Moldarium Pi `review_run` outcome.

**Reviewed commit:** `36c8490dbc8d15837a354879839aedb46d67295d`
**Baseline:** `59f10da76306925b3dfd68d583e0ddfd2b73d0b0`
**Scope:** F-16 generic FBW dynamic-pressure gain-schedule tail and its tests, generator output, hash pins and fixture documentation.
**Verdict:** **APPROVED** — no blocking findings. Four Low findings concern documentation accuracy and test tightness, not the adequacy of the remediation.

## What the reviewer checked

- The commit changes exactly seven files: generator, generated F-16 YAML, living fixture documentation, new high-q tests, existing schedule assertion, and two aggregate hash pins. No `SimCore/`, `SimCli/`, aero, propulsion, schema, mode, lag, timing or anti-windup source changed. Pre-existing unrelated `AGENTS.md`, `tools/radar-viewer/`, and uncommitted handoff files are outside the commit.
- Regenerating with `python calibration/f16a/build_test_airframe.py <temp>` produced the same 46,123 bytes and SHA-256 `0E597CAE728C94E5472DB1A78EA5C4461514D8EDB0C8C0D4C38ED50403861C6F` as the working fixture; normalized text equals `HEAD:configs/f16-test-airframe.yaml`. The YAML diff is only the six added knots and expanded metadata estimate.
- `(1000 Pa, 1.0)` and `(50000 Pa, 0.35)` are unchanged. Every added value approximates `0.35 * 50000 / q`; YAML rounding differs from exact Python values by at most about `3e-13`. Last-knot hold semantics are unchanged.
- `verify-configs configs` returned `config-set-hash=0xc70e8823db1bb9a4 airframes=4`. Running the unchanged CLI on an extracted parent `configs/` tree returned `0x8e492f2670a6bc3c airframes=4`. Both pinned expectations are correctly updated. The approval note's `0x0e611e8b752f5590` was stale; the handoff's hash correction is verified.

## Evidence examined and independently reproduced

The reviewer read the diff/tests/docs and ran read-only diagnostics against existing Release artifacts:

- `F16HighQScheduleTests`: **24 passed, 0 failed, 0 skipped**.
- A temporary harness outside the repository referenced the existing `SimCore`/`SimCli` DLLs and archived old/new config trees. It reproduced the test loop and metrics for all eight high-q and sixteen authority cases without modifying repository files; temporary files were removed.
- The reviewer did not independently rerun build, format, full suite or invariants; those are author-reported in the handoff.

The tests are non-vacuous and distinguish settling from a favorable endpoint:

- The old schedule independently reproduced the failure: high-q peaks 16.34-26.48 g, late 10-20 s ranges about 19-27 g wide, pitch rates about 51-61 deg/s, 78-97 elevator sign reversals, and last-outside-band at 18-21 s. These fail late bounds, rate cap, reversal cap and settling time by wide margins.
- The new schedule reproduced all eight candidate rows: untrimmed launch peaks 5.5488/7.0228/8.6701/6.0000 g at `t=0.00833 s` with elevator exactly zero; trimmed peaks 3.8785/3.8740/3.8702/3.8738 g. Across all eight, late g is 3.8344-3.8645 g, late pitch-rate magnitude 3.364-4.089 deg/s, final-five-second span 0.01000-0.01506 g, reversals zero trimmed or one untrimmed, and last excursion outside +/-0.25 g at 0.150-0.958 s. Flags and trim flags are `None`; sampled states are finite.
- `PerformanceSolver.Turning` level trim seeds were independently confirmed: alpha about -1.045 to -1.147 deg, pitch fraction about 0.0567-0.0585, essentially zero pitch rate. Seeding FBW integral and measured load at that equilibrium is consistent with zero-error steady state; tangential acceleration remains and is disclosed.
- Old/new authority values matched the handoff except Low finding F1. The checks reject sluggishness and overshoot: old full-reversal Mach 1.2 peaks of 4.6735/4.7675 g exceed the new peak and minimum-g bounds, while new reversals remain bounded with 12.84-14.50 deg/s peak rates and one sign change. All sixteen new cases settle inside the band before 1.5 s.

## Findings at reviewed commit

1. **F1 — Low — handoff numerical inaccuracies.** The handoff reported peak elevator travel “about −0.022 to +0.113”; the minimum across the eight runs is **−0.03129** (untrimmed SL Mach 2.0 at `t=0.025 s`), maximum +0.1127. Full-up-untrimmed new peak pitch rate was listed as `5.38-7.55 deg/s`; reproduced values are **5.341-7.430** (`5.34-7.43`). The phrase “overshoot/damping is equal or better” was slightly overstated: that protocol's overshoot rises from 0.16-1.23% to 0.30-1.31%, though peak rates are lower and other protocols improve. Correct before treating the handoff as exact evidence; acceptance conclusion unaffected.
2. **F2 — Low — effective overshoot cap tighter than documented.** `SimTests/F16HighQScheduleTests.cs`: `peak.G` was capped at 4.13 g, implying only **6.44%** overshoot relative to 3.88 g, not the adjacent 15% allowance. The new worst case 4.1243 g leaves only 0.0057 g margin. This is brittle, not permissive. Raise the peak upper bound to align with 15% (old Mach 1.2 still fails at 4.67 g) or document the intentionally tighter regression screen.
3. **F3 — Low — trim residuals not reported numerically.** The handoff correctly gave the trim method and noted residual tangential acceleration but omitted magnitudes. Record the solver's convergence residual or tangential/specific-excess-power values if A1 is claimed complete.
4. **F4 — Low — “subsonic” label includes supersonic Mach.** Test comments and fixture/handoff text called the Mach 0.9-1.2 authority screen subsonic; Mach 1.1 and 1.2 are supersonic. Relabel it as low-altitude/in-envelope authority or qualify the Mach range; preserve the explicit caveat that the fixture aero is Mach-independent.

## Approval conditions, limits and outcome

Promotion does not contradict event 1584: the accepted conditions expressly permit promoting knots into the generator if the 20 s criteria pass, and that result was independently reproduced. Updating the pinned test/hash after promotion is necessary; the anchored values remain pinned unchanged. Whether the candidate was tested strictly in memory before the implementation commit cannot be proven from Git history and rests on author evidence.

Full-stick high-q runs bleed energy: q falls from initial 181.6-283.7 kPa to **82.9-118.6 kPa** by 20 s. High-q stress is the early transient; late windows exercise the tail around 83-119 kPa, not sustained >150 kPa. Nothing directly exercises the >300 kPa hold plateau. This is consistent with stated limits, but “20 s at q = …” should be read as initial q.

These are sampled robustness tests of an approximate, Mach-independent draft fixture, not supersonic aero/propulsion validation or handling-qualities certification. No blocking code, scope, schema or acceptance defect was found. Follow-up disposition of F1-F4 is recorded in the addendum after the fixes.

## Addendum — focused recheck of findings

**Reviewer:** `track-a-reviewer`, independent read-only subagent; model `deepseek/deepseek-v4.1-flash-1214`.
**Original reviewed commit:** `36c8490dbc8d15837a354879839aedb46d67295d`.
**Remediation commit checked:** `de2ff0117ab82026cabcf580dd93a5a9a2fb11e5` (parent `36c8490db`).
**Verdict:** **APPROVED — all four Low findings resolved; no new blocking issue in the delta.**

The delta adds the handoff and review report, updates `PHASE_F16_TEST_AIRFRAME.md` status, and changes only test wording/bounds and fixture documentation. No runtime, generator, generated YAML, hash or schedule change was introduced. The reviewer inspected the full delta, ran the rebuilt `F16HighQScheduleTests` assembly (**24 passed, 0 failed, 0 skipped**) and independently recomputed the four trim seeds with a temporary harness outside the repository. Temporary files were removed; no repository file was edited by the reviewer.

- **F1 — resolved.** Elevator travel now reports `-0.031 to +0.113`, matching reproduced extrema `-0.03129` and `+0.1127`. Full-up-untrimmed rate range is `5.34-7.43 deg/s`, matching `5.341-7.430`. Overshoot wording now states that untrimmed full-up rises slightly from `0.16-1.23%` to `0.30-1.31%`, while the other three protocols are equal or lower; peak rates are lower in every reversal case. These statements agree with reproduced metrics.
- **F2 — resolved.** The peak bound is now `CommandedG * 1.15` (4.462 g), consistent with the 15% overshoot assertion. New worst case 4.1243 g has about 0.338 g margin. Old Mach 1.2 reversal peaks 4.6735/4.7675 g still fail; new 24/24 cases pass.
- **F3 — resolved.** The trim-seed table is numerically correct. Independent recomputation returned exactly: SL M1.6 `PsMps=+82.455932`; SL M1.8 `-111.947567`; SL M2.0 `-378.884290`; 3 km M2.0 `-143.241782`, with pitch fractions and alpha values matching and `flags=None`. The handoff explains these are fixed-speed normal/lateral/moment trim seeds, that along-track residual is not zeroed, and that tangential acceleration is not small. It also records q falls to about 83-119 kPa by 20 s, with high-q stress concentrated early.
- **F4 — resolved.** Authority test renamed `SeaLevelStickAuthorityAndDampingArePreserved`. Test comments, handoff and fixture documentation now call it sea-level/low-altitude authority, explicitly note Mach 0.9-1.2 crosses Mach 1 numerically and disclaim supersonic validation. No stale old-name references remain.

The responsive documentation and robustness-bound changes address all Low findings without weakening the tests' ability to reject the original high-q limit cycle or unscheduled Mach 1.2 reversal overshoot. No further remediation is required for this scope.
