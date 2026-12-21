# F-16 high-q generic FBW gain-tail remediation

Status: independent manual review **APPROVED** implementation commit `36c8490dbc8d15837a354879839aedb46d67295d`; four Low evidence/bound improvements were made in child `de2ff0117ab82026cabcf580dd93a5a9a2fb11e5` and the focused recheck **APPROVED** that remediation with all four resolved. Reports: [round 1](review-track-a-36c8490.md) and its addendum. The reviewer was `track-a-reviewer`, an independent read-only OpenRouter DeepSeek subagent, not a Moldarium Pi run. The author does not self-approve.

## Objective, scope and approval

This is **Track A only** of the rejected six-stage Phase 4.5 proposal. Moldarium objective `f16-high-q-schedule-remediation` was registered as event **1581**. The user approved it by CLI as event **1582**, with the conditions recorded in accepted user decision `f16-high-q-schedule-remediation-approval-conditions` (event **1584**):

- Keep the candidate in memory, outside `configs/`, while testing. Promote the knots into the generator only if the extended tail passes the 20 s criteria.
- Keep the original `(1000 Pa, 1.0)` and `(50000 Pa, 0.35)` knots unchanged and extend only above 50 kPa.
- Check both untrimmed and trimmed high-q starts and check that low-altitude in-envelope stick authority does not become sluggish.
- If the slew-limited oscillation persists with a proper reciprocal tail, stop and log the trace. Do not add anti-windup or other controller mechanisms.

The implementation follows the approved promotion path: the candidate was first evaluated only by in-memory YAML replacement in temporary probes. It passed, so only the F-16 generator, its regenerated fixture, focused tests, expected configuration hash and fixture documentation changed. The original candidate was not placed in `configs/` before it passed.

**Hash correction.** The approval discussion quoted `config-set-hash=0x0e611e8b752f5590`, but that was already stale for the four-airframe tree. The verified baseline on this checkout was `0x8e492f2670a6bc3c`. The in-memory phase left it unchanged. After the permitted promotion the hash is `0xc70e8823db1bb9a4`, and the two pinned test expectations were updated. No schema or binary wire version changed.

## What changed

- [calibration/f16a/build_test_airframe.py](../../calibration/f16a/build_test_airframe.py): `GAIN_SCHEDULE` keeps its first two entries bit-for-bit and adds knots above the corner. The printed fixture metadata now discloses the full schedule.
- [configs/f16-test-airframe.yaml](../../configs/f16-test-airframe.yaml): regenerated deterministically with `python calibration/f16a/build_test_airframe.py`; the diff is only the schedule disclosure in `meta.estimates` and the six added schedule lines.
- [SimTests/F16HighQScheduleTests.cs](../../SimTests/F16HighQScheduleTests.cs): 24 black-box tests on the baked fixture, 8 high-q forced full-pull cases and 16 sea-level authority cases.
- [SimTests/F16TestAirframeTests.cs](../../SimTests/F16TestAirframeTests.cs): pins the eight schedule knots and the reciprocal values.
- [SimTests/ReferenceConfigTests.cs](../../SimTests/ReferenceConfigTests.cs) and [SimTests/SensorConfigTests.cs](../../SimTests/SensorConfigTests.cs): expected configuration hash updated.
- [calibration/f16a/TEST_AIRFRAME.md](../../calibration/f16a/TEST_AIRFRAME.md): living fixture documentation records the tail, checks and residual scope limits.

No `SimCore/`, `SimCli/`, aero table, propulsion, mode enum, actuator lag, feedback timing, anti-windup, structural or Slice 5 source changed.

## Candidate and rejected alternatives

All candidates used a test-only replacement of the F-16 YAML string, then `ConfigBaker.Bake` in memory. The anchored schedule is `(1 kPa, 1.0) -> (50 kPa, 0.35)`. The selected extension is:

| Dynamic pressure | Gain multiplier |
|---:|---:|
| 75 kPa | 0.233333333333 |
| 100 kPa | 0.175 |
| 150 kPa | 0.116666666667 |
| 200 kPa | 0.0875 |
| 250 kPa | 0.07 |
| 300 kPa | 0.0583333333333 |

This is `0.35 * 50000 / q` at every added knot. Generic schedule semantics still hold the last value above 300 kPa; that is an explicit finite-table edge, not a claim that 1/q scaling continues for unbounded q.

Three in-memory candidates were swept before selection:

- `0.35 * sqrt(50000 / q)` also removed the high-q limit cycle, but trimmed sea-level Mach 2.0 full pull overshot the 3.88 g shaped command by **17.04%**, above the proposed 15% screen. Not selected.
- `0.35 * (50000 / q)^1.5` also removed the limit cycle and was more conservative, but slowed the lower-q response more: for example untrimmed sea-level Mach 1.2 full-up took 0.767 s to reach 3.5 g versus 0.658 s for the selected tail, with a larger negative load-factor excursion on full reversals. Not selected.
- `0.35 * (50000 / q)` fixed the instability and met the authority checks with the smallest reasonable deviation from the scheduled gain. Selected and promoted.

These are bounded tuning experiments on a generic test FBW, not an F-16 gain design or a claim of optimality.

## Baseline: the anchored two-knot schedule

Setup: standard atmosphere, full throttle, full nose-up `PitchLin=+1` for 20 s at 120 Hz. `untrimmed` starts level at alpha 0. `trimmed` seeds attitude, surfaces, integral and measured load using the existing `PerformanceSolver.Turning(altitude, speed, 1.0)` equilibrium evaluation: damped Newton over the normal, lateral, longitudinal and pitch/roll/yaw moment residuals at fixed speed. These are trim seeds under full throttle, not a new runtime trim solver. The along-track residual is intentionally not zeroed by the fixed-speed `Turning` solve and is exposed as the signed `EnergyPoint.PsMps` diagnosis:

| Trim seed | Speed | Alpha | Pitch fraction | Signed tangential residual (`PsMps`) | Lookup flags |
|---|---:|---:|---:|---:|---|
| SL Mach 1.6 | 544.470 m/s | -1.044905 deg | 0.05849201 | +82.455932 | None |
| SL Mach 1.8 | 612.529 m/s | -1.104580 deg | 0.05746172 | -111.947567 | None |
| SL Mach 2.0 | 680.588 m/s | -1.147377 deg | 0.05672044 | -378.884290 | None |
| 3 km Mach 2.0 | 657.167 m/s | -1.067541 deg | 0.05810165 | -143.241782 | None |

Thus the seeds eliminate the initial attitude/load mismatch but are not steady-speed equilibria: full throttle accelerates at SL Mach 1.6 and decelerates at the higher cases. That is one reason q falls during every 20 s run (to about 83-119 kPa by the end); early cycles exercise the high initial q, while the late windows exercise the extended tail at much lower q. Tangential acceleration residual is not small enough to claim a full steady-flight trim.

With the old tail held at 0.35, every high-q start sustained a roughly 2 Hz oscillation:

| Start | Case | Initial q | Peak g (time) | Late 10-20 s g range | Elevator sign reversals |
|---|---|---:|---:|---:|---:|
| untrimmed | SL Mach 1.6 | 181.6 kPa | 16.34 g (1.80 s) | -9.38 to +15.27 g | 95 |
| untrimmed | SL Mach 1.8 | 229.8 kPa | 22.61 g (1.28 s) | -10.59 to +16.69 g | 95 |
| untrimmed | SL Mach 2.0 | 283.7 kPa | 26.13 g (0.95 s) | -13.35 to +19.63 g | 96 |
| untrimmed | 3 km Mach 2.0 | 196.3 kPa | 24.80 g (1.78 s) | -10.23 to +15.88 g | 78 |
| trimmed | SL Mach 1.6 | 181.6 kPa | 17.51 g (4.09 s) | -9.84 to +14.54 g | 86 |
| trimmed | SL Mach 1.8 | 229.8 kPa | 23.49 g (1.67 s) | -10.43 to +16.34 g | 94 |
| trimmed | SL Mach 2.0 | 283.7 kPa | 26.48 g (1.05 s) | -12.47 to +19.07 g | 97 |
| trimmed | 3 km Mach 2.0 | 196.3 kPa | 24.82 g (2.47 s) | -11.67 to +17.39 g | 84 |

Late-window pitch-rate magnitudes were about 51-61 deg/s. All runs were finite and raised no aero flag because the F-16 tables have no Mach axis; that absence is not validity evidence. The later 20 s values were oscillation phase snapshots, never settling evidence.

## Candidate result on the same eight cases

| Start | Case | Peak g | Trimmed overshoot vs 3.88 g | Late 10-20 s g range | Late max abs pitch rate | Elevator reversals | Last outside +/-0.25 g |
|---|---|---:|---:|---:|---:|---:|---:|
| untrimmed | SL Mach 1.6 | 5.55 g initial load | n/a | 3.834-3.865 g | 4.05 deg/s | 1 | 0.850 s |
| untrimmed | SL Mach 1.8 | 7.02 g initial load | n/a | 3.841-3.862 g | 3.66 deg/s | 1 | 0.908 s |
| untrimmed | SL Mach 2.0 | 8.67 g initial load | n/a | 3.841-3.862 g | 3.36 deg/s | 1 | 0.958 s |
| untrimmed | 3 km Mach 2.0 | 6.00 g initial load | n/a | 3.837-3.864 g | 3.42 deg/s | 1 | 0.842 s |
| trimmed | SL Mach 1.6 | 3.879 g | 0% | 3.834-3.864 g | 4.09 deg/s | 0 | 0.217 s |
| trimmed | SL Mach 1.8 | 3.874 g | 0% | 3.841-3.862 g | 3.70 deg/s | 0 | 0.333 s |
| trimmed | SL Mach 2.0 | 3.870 g | 0% | 3.840-3.862 g | 3.39 deg/s | 0 | 0.358 s |
| trimmed | 3 km Mach 2.0 | 3.874 g | 0% | 3.837-3.863 g | 3.45 deg/s | 0 | 0.150 s |

All eight are finite with `AeroRanges.None`. The final 5 s load-factor spans were 0.010-0.015 g. Peak elevator travel was about -0.031 to +0.113 fraction; the loop no longer approaches the rate-saturated limit cycle. The untrimmed peaks are aerodynamic launch loads at alpha=0 before the first corrective surface motion; they should not be described as controller overshoot or as eliminated by tuning. Only a trimmed or settled start avoids them. No anti-windup or actuator lag was added because the schedule alone removed the oscillation.

## Sea-level authority screen

Sea-level untrimmed starts, full throttle, comparing the original anchored tail with the selected extension over 20 s:

| Protocol | Peak g, old -> new | Overshoot vs 3.88 g, old -> new | Time to first 3.5 g, old -> new | Peak abs pitch rate, old -> new |
|---|---|---|---|---|
| Full-up from 1 g trim seed, M0.9-1.2 | 3.93-4.02 -> 3.89-4.01 g | 1.30-3.53% -> 0.36-3.33% | 0.125-0.333 -> 0.250-0.342 s | 10.53-12.08 -> 8.11-10.42 deg/s |
| Full-up from untrimmed level, M0.9-1.2 | 3.89-3.93 -> 3.89-3.93 g | 0.16-1.23% -> 0.30-1.31% | 0.475-0.500 -> 0.533-0.658 s | 5.41-7.73 -> 5.34-7.43 deg/s |
| Full down 0.5 s, then full up, M0.9-1.2 | 3.99-4.67 -> 3.89-4.10 g | 2.90-20.45% -> 0.37-5.74% | 0.658-0.883 -> 0.817-0.900 s | 15.85-19.08 -> 12.84-14.50 deg/s |
| Full down 1.0 s, then full up, M0.9-1.2 | 4.02-4.77 -> 3.90-4.12 g | 3.61-22.87% -> 0.43-6.30% | 1.150-1.350 -> 1.275-1.358 s | 16.17-18.90 -> 12.84-14.43 deg/s |

The tested initial q is 57.5-102.1 kPa; reversal motion briefly crosses that band. Mach 1.1-1.2 points cross Mach 1 numerically, but remain on this fixture's Mach-independent low-altitude aero; this is not a supersonic aero validation. All 16 new cases are finite, unflagged, and settle inside the +/-0.25 g band before 1.5 s. Full-up reversal sign changes drop to one from up to three; full-up steps have none. Rise times slow modestly, most visibly on the untrimmed Mach 1.2 full-up, but remain under 0.7 s to 3.5 g; all cases stay comfortably below the 15% overshoot screen. Peak pitch rates are lower in every reversal case. Overshoot is equal or lower in three protocols; untrimmed full-up rises slightly from 0.16-1.23% to 0.30-1.31%, still negligible compared with the screen. This is evidence against material sluggishness in this sampled band, not a formal handling-qualities rating.

## Verification evidence

All commands ran on Windows, 2026-12-21, from the repository root with temporary files under ignored `artifacts/f16-test-tmp/`.

| Check | Result |
|---|---|
| `python calibration/f16a/build_test_airframe.py` | Regenerated fixture deterministically; only schedule metadata and knots changed. |
| `dotnet build -c Release --no-restore` | Exit 0, 0 warnings, 0 errors. |
| `dotnet format --verify-no-changes --no-restore` | Exit 0 (workspace-load warning only). |
| `dotnet SimCli/bin/Release/net8.0/SimCli.dll verify-configs configs` | Exit 0: `atmospheres=1 terrains=1 config-set-hash=0xc70e8823db1bb9a4 airframes=4`. |
| `F16HighQScheduleTests` | 24 passed, 0 failed. |
| `F16TestAirframeTests` | 26 passed, 0 failed. |
| `ReferenceConfigTests`, `SensorConfigTests` | 23 and 4 passed. |
| `ControlLawTests`, `StepResponseTests`, `EngineResponseTests`, `FuelMassTests` | 12, 44, 3 and 9 passed. |
| Full standard suite, normal Release | 1110 total, 1106 passed, 0 failed, 4 existing local-CSV reference skips. |
| Build with `-p:SimInvariants=true`, full suite | 0 warnings/errors; 1116 total, 1112 passed, 0 failed, same 4 skips. Normal Release rebuilt afterward. |
| Review follow-up `de2ff01`: format, normal rebuild and focused tests | 0 warnings/errors; `F16HighQScheduleTests` 24/24 passed. Only test bounds/wording and docs changed after the full-suite evidence above. |

## Residual limits and review

- The fixture is still the approximate draft subsonic DAVE-ML/NESC test asset. High-q Mach 1.6-2.0 operation is outside its aerodynamic/propulsion validation basis; no supersonic data was added. Zero flags mean only that the declared alpha/beta/surface bounds were not crossed.
- The extension is a generic closed-loop robustness fix at high dynamic pressure. It does not make the NESC max-power thrust edge-hold realistic, add wave drag or AC shift, satisfy F-16 performance claims, or replace Track B/C work.
- The 300 kPa final knot is held above its pressure; sharp overspeed dives beyond the sampled region are not certified by this change.
- Untrimmed full stick still applies the initial alpha=0 lift load before the actuator moves. Trimming eliminates that launch transient; no runtime trim solver or spawn behavior change was made here.
- Independent review outcome and finding disposition are recorded in [review-track-a-36c8490.md](review-track-a-36c8490.md): approved at `36c8490`, all four Low follow-ups resolved and approved at `de2ff01`. This is a manual subagent review, not a claim of Pi review or user verification of every objective batch.
