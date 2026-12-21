# Approximate F-16 subsonic test airframe

Status: current

[f16-test-airframe.yaml](../../configs/f16-test-airframe.yaml) is a **draft, approximate research/test fixture**, not a calibrated F-16A and not a production flight model. It is separate from the rejected mass/inertia-only [NASA reference draft](f16a_nasa_reference.yaml), which remains unchanged. The synthetic airframe is still the only airframe with a production-style role elsewhere in the repository.

## What the fixture contains

| Block | Content | Provenance |
| --- | --- | --- |
| Mass and inertia | 9,300 kg; Ixx 12,874.8, Iyy 75,673.6, Izz 85,552.1, Ixz 1,331.4 kg m2 | NESC F-16 reference values already recorded in [reference.json](reference.json). Fixed mass/inertia; no fuel, stores or gear model. |
| Reference geometry and CG | Area 27.870912 m2, span 9.144 m, MAC 3.450336 m; actual CG 25% MAC | NESC 300 ft2, 30 ft and 11.32 ft converted to SI. |
| Moments | Tables about the DAVE-ML 35%-MAC aerodynamic reference; `moment_reference.x_m=-0.3450336` m from the 25%-MAC CG | SimCore moves the MRC moments to the CG once. Table Cm/Cn values contain no CG correction. |
| Subsonic aerodynamics | 22 terms over all six coefficients CX, CY, CZ, Cl, Cm, Cn: static tables, damping, elevator, aileron and rudder effects | All 18 DAVE-ML Mod K tables from Bruce Jackson's *F-16 Subsonic Aerodynamics Model (a la Garza)*, transcribed in the supplemental CSVs. |
| Propulsion | NESC maximum-power deck, six Mach knots 0-1 and six altitude knots 0-50,000 ft; static maximum 20,000 lbf = 89,964.4323 N; 0.5 s spool lag | Thrust deck from NESC `F16_prop.py` / `propulsion_nesc_reference.csv`. Spool lag is guessed. One maximum-power table with linear throttle only. |
| Control | Generic SimCore FBW; DAVE travel limits roll 20, pitch 24, yaw 30 deg | Gains, damping and limiter values are tuned guesses, not F-16 FLCS laws or production gain schedules. |

The generator is [build_test_airframe.py](build_test_airframe.py). It reads the ignored supplemental CSVs under `calibration/reference/F16_reference_additional_data/`; those files are external research material and are not committed. Running `python calibration/f16a/build_test_airframe.py` rewrites the committed YAML deterministically.

During this slice the public [DAVE-ML source](https://www.daveml.org/examples/F16_aero.dml) (206,643 bytes) and [NESC F-16 package](https://nescacademy.nasa.gov/workshop/FlightSim/2015/models/F16_package.zip) (1,473,876 bytes) were fetched to a temporary directory for checking. All 18 transcribed arrays matched the DAVE-ML tables exactly before conversion. Neither source archive is committed; redistribution/licence status is unresolved. The F-16C TP-3355 wind-tunnel digitizations and provisional NASA CR-158922 F-16A traces are not inputs.

## Explicit approximations and estimates

- **CZ normal-force incidence factor:** DAVE-ML evaluates `CZ0(alpha) * (1 - (beta_rad)^2)`, which is not a multilinear table. The fixture samples it every 0.5 deg of beta from -30 to 30 deg and interpolates linearly. All other table values use source breakpoints. The 14 in-limit DAVE-ML static check shots agree within 3e-5 in CZ and 2e-5 in the other coefficients; most of that tolerance is the CZ sampling error.
- **Engine lag:** `thrust_lag_s: 0.5` is guessed. Idle and military/intermediate power, fuel flow, afterburner light-up, inlet effects and Mach above 1 are not modelled. Only the maximum column is used.
- **Actuators:** slew rates 1.0472 pitch, 1.3963 roll and 2.0944 yaw rad/s are rounded from the UMN low-fidelity research model, not the DAVE-ML data. First-order actuator lag is omitted. Surface travel is the DAVE-ML normalization/table limit, not a claim about a production Block 10 aircraft.
- **Generic FBW:** damping pitch 2.4 s, roll 0.35 s, yaw 1.2 s; load-factor maximum 4, minimum -1, knee 0.5, proportional 0.18, integral 0.8 per second; angle-of-attack maximum 25 deg, minimum -8 deg, knee 0.2, gain 8 per rad. These were tuned in direct closed-loop SimCore flights for this fixture only. The original low-dynamic-pressure schedule knots (1,000 Pa, 1.0) and (50,000 Pa, 0.35) remain anchored. A Track A robustness extension now adds knots at 75, 100, 150, 200, 250 and 300 kPa following `multiplier = 0.35 * 50000 / q`; the generic table holds the last value above 300 kPa. This damps the high-q closed-loop oscillation without changing engine code, flight-control modes, actuators or aero data. It is a tuned generic test-law guard, not an F-16 FLCS schedule or supersonic-airframe validation.
- **Mass model:** fixed at the NESC reference values. No fuel burn, fuel-dependent inertia/CG, stores, leading/trailing-edge flaps, landing gear or ground effect.
- **Mach dependence:** the DAVE-ML aero model is low-speed and Mach-independent. The NESC thrust table extends to Mach 1, but that does not make the aerodynamic or control model valid there. This is not a transonic/supersonic, high-alpha departure or utility/performance validation.

## Declared ranges and what was exercised

The aerodynamic declaration is alpha -10 to 30 deg, beta -30 to 30 deg, with roll/pitch/yaw travel 20/24/30 deg. The FBW separately shapes commands with its 4/-1 g nominal load-factor law and 25/-8 deg incidence limiter. Those limits shape commands; they are not structural or departure guarantees.

The focused tests exercise sampled points, not every state in a flight envelope:

- Hands-off FBW from 1,000 m at 150 m/s and 130 m/s, 3,000 m at 180 m/s, and 8,000 m at 200 m/s settled near 1 g with no aerodynamic flag. These are slow initial points from which positive throttle accelerates the aircraft.
- At 3,000 m and 200 m/s, a 0.5 s full nose-up input reached 3.747 g, a 17.4 deg/s peak pitch rate and alpha 0.00 to 7.19 deg; a 0.25 s full nose-down input reached a minimum of -0.029 g with alpha -0.57 to 1.46 deg. Both runs ended at 1.004 g with pitch rate magnitude below 0.1 deg/s.
- At 3,000 m and 200 m/s, a 0.5 s full roll input reached a 129.2 deg/s roll-rate peak and 65.9 deg bank; releasing the stick left 0.39 deg/s residual roll rate and the generic FBW held 63.7 deg bank rather than auto-levelling. At 3,000 m and 180 m/s, a 0.6 stick-unit yaw doublet reached 6.35 deg sideslip, 24.9 deg/s yaw rate and 8.8 deg bank through coupling; it damped to 1.27 deg sideslip, 0.04 deg/s yaw rate and 1.005 g by the end of the 8 s run.
- `PerformanceSolver.Climb` at 1,000/3,000/6,000/8,000 m and 150/180/200/230 m/s, and banked turns at 3,000 m/180 m/s at 1.5 and 2 g and 6,000 m/200 m/s at 1.5 g, returned finite trimmed states with no aerodynamic lookup flags and alpha inside the declared range.
- [F16HighQScheduleTests.cs](../../SimTests/F16HighQScheduleTests.cs) adds 24 cases. Eight forced high-q runs hold full nose-up stick and full throttle for 20 s at sea-level Mach 1.6, 1.8 and 2.0 (initial q 181.6, 229.8 and 283.7 kPa) and 3 km Mach 2.0 (196.3 kPa), each from an untrimmed level start and from a `PerformanceSolver.Turning` trim seed. All were finite with no aero-range flag. Trimmed starts peaked at or below the 3.88 g shaped command; untrimmed starts had only the initial alpha=0 launch load (5.55-8.67 g) before the corrective response. During 10-20 s all eight stayed within 3.83-3.87 g with pitch-rate magnitude at most about 4.1 deg/s; the final 5 s span was at most 0.016 g, the last excursion outside the commanded band ended before 1.0 s, and elevator sign reversals were zero (trimmed) or one (untrimmed). These q values and the Mach-independent aero are outside the fixture's validated low-speed basis; the test is software robustness only.
- Sixteen sea-level step/reversal cases check that the extension does not make the normal subsonic region sluggish. From 3.88 g commanded, trimmed full-up pulls (Mach 0.9-1.2, q 57.5-102.1 kPa) peaked at 3.89-4.01 g, crossed 3.5 g in 0.25-0.34 s and overshot by at most 3.33%. Full-up from untrimmed level crossed 3.5 g in 0.53-0.66 s. Full nose-down stick for 0.5 or 1.0 s followed by full nose-up peaked at 3.89-4.12 g (overshoot 0.37-6.30%) with one elevator sign reversal; the unscheduled version reached 4.67-4.77 g (20-23% overshoot) at Mach 1.2. All sixteen cases remained finite, unflagged and settled within the +/-0.25 g band before 1.5 s. These are bounded regression checks, not MIL-STD handling-qualities certification.

## Diagnostic limits

The broad SimCli `performance` sweep is not an acceptance target. At full throttle the NESC maximum deck and the low-speed DAVE drag model are not a matched production propulsion/airframe pair: the CLI reports very optimistic climb and level-speed values, a low diagnostic ceiling, and some points with `out-of-range=Alpha` when it searches outside the declared aero range. Those values must not be quoted as F-16 performance. The `roll` CLI value (about 176 deg/s average, 267 deg/s peak at 3,000 m and 180 m/s TAS in the final check) is likewise a generic-FBW test response, not a production F-16 roll-rate claim. The `em` sweep happened to remain inside the declared alpha range for its sampled rows through 300 m/s, but rows above the intended low-speed test box are outside the model's aerodynamic basis and are not validation evidence.

## Checks

- `dotnet run --project SimCli -c Release -- verify-configs configs` baked the fixture: `atmospheres=1 terrains=1 config-set-hash=0xc70e8823db1bb9a4 airframes=4`. The earlier hash was `0x8e492f2670a6bc3c`; the change is the new F-16 control schedule. The proposed approval note quoted `0x0e611e8b752f5590`, which was already stale for this four-airframe tree; the actual pre-change hash was `0x8e492f2670a6bc3c`.
- [F16TestAirframeTests.cs](../../SimTests/F16TestAirframeTests.cs) contains 26 focused cases: provenance/mass/geometry/control block assertions, the NESC deck values, 14 DAVE-ML in-limit static check shots (including the single CG transfer), a right-roll aileron-authority check, four hands-off flights, pull/push, full roll, yaw doublet and performance trim/turn diagnostics. All 26 passed in the final focused run, as did the 24 new high-q/authority cases.
- [PHASE_F16_TEST_AIRFRAME.md](../../Docs/Handoffs/PHASE_F16_TEST_AIRFRAME.md) records the candidate, gate results and residual limitations.
- [F16_HIGH_Q_SCHEDULE_REMEDIATION.md](../../Docs/Handoffs/F16_HIGH_Q_SCHEDULE_REMEDIATION.md) records the approved Track A scope, before/after measurements, failed alternatives and residual limits of the gain-schedule extension.
