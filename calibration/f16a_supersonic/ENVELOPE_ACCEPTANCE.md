# Envelope acceptance report

## Configuration

- airframe pack: `f16a_supersonic.simdef`
- airframe pack sha256: `ea4b9f8b272608b60bd01c60f61aff998e050f8597bd8e5030adf614138150dc`
- config-set hash: `0xabb752e25aeeb6b8`
- gross mass kg: 9300.00
- fuel kg: 2000.00 (tank capacity kg: 3162.00; fuel = clamp(gross - declared empty mass, 0, capacity))
- ballast kg: 0.00 (mass-only loading outside the tank: negative means mass removed from the declared empty airframe)
- declared max load factor: 9.00
- atmosphere: built-in ISA still air, sampled at each stated altitude; no wind or turbulence
- method: static bare-airframe performance from PerformanceSolver.ForGrossMass(airframe, gross mass); solved steady states only; no control laws, actuator dynamics, structural load limiting or fuel burn; full throttle for top-speed and transonic gates, the capped full-throttle fastest sustained turn for turn gates (force Nz from FlightDynamics.Evaluate at the solved turn state), baked-deck sampling cross-checked against ThrustAtThrottle for installed-thrust gates, full dry military thrust for dry-MIL sanity probes, and required-throttle trim for trim gates
- determinism: fixed sample order and invariant formatting; no timestamps, RNG or wall-clock inputs

## Gate `top_speed_sea_level` - PASS

- altitude m: 0.00
- bands: Mach 1.150 .. 1.250; dynamic pressure 93.800 .. 110.800 kPa (+/- 0.250 kPa); full-throttle |Ps| <= 0.0010 m/s
- maximum level speed TAS m/s: 400.326 (ISA still air: a = 340.294 m/s, rho = 1.2250 kg/m3)
- Mach: 1.1764 - band 1.150 .. 1.250 - PASS
- dynamic pressure kPa: 98.1597 - band 93.800 .. 110.800 +/- 0.250 - PASS
- full-throttle Ps at that speed m/s: -0.0000 - |Ps| <= 0.0010 - PASS
- alpha deg: -0.748; elevator %: 8.38; flyable: yes; out-of-range: None (diagnostic)
- flyable (alpha range and stick travel) - PASS
- result: PASS

## Gate `top_speed_high` - PASS

- altitude m: 11000.00
- bands: Mach 1.900 .. 2.050; TAS 560.600 .. 604.900 m/s (+/- 0.200 m/s); full-throttle |Ps| <= 0.0010 m/s
- maximum level speed TAS m/s: 585.185 (ISA still air: a = 295.154 m/s, rho = 0.3648 kg/m3)
- TAS m/s: 585.1852 - band 560.600 .. 604.900 +/- 0.200 - PASS
- Mach: 1.9826 - band 1.900 .. 2.050 - PASS
- dynamic pressure kPa: 62.4616 (diagnostic)
- full-throttle Ps at that speed m/s: -0.0000 - |Ps| <= 0.0010 - PASS
- alpha deg: -0.417; elevator %: 10.43; flyable: yes; out-of-range: None (diagnostic)
- flyable (alpha range and stick travel) - PASS
- result: PASS

## Gate `transonic_energy` - PASS

- altitude m: 10000.00 (ISA still air: a = 299.532 m/s, rho = 0.4135 kg/m3)
- samples: 31; Mach 0.900 .. 1.200; nominal step 0.0100; last sample pinned to to_mach
- full throttle (Turning(altitude, M*a, 1, previous point as seed)); require non-null, finite, Ps > 0 strictly and Ps >= floor 0.0000 m/s
- elapsed time (energy-height trapezoid over the samples): band 26.0000 .. 42.0000 s; g = 9.80665 m/s2
- start trim at Mach 0.900 (TAS 269.58 m/s): status Trimmed, branch dry, throttle 0.37059, required 15003.4763 N, delivered 15003.4763 N, residual 2.62E-13, alpha 2.285 deg, elevator 14.87 % - PASS

| # | Mach | TAS m/s | Ps m/s | alpha deg | elevator % | out-of-range | result |
| ---: | ---: | ---: | ---: | ---: | ---: | --- | --- |
| 0 | 0.900 | 269.58 | 103.3692 | 2.229 | 14.71 | None | PASS |
| 1 | 0.910 | 272.57 | 102.8802 | 2.161 | 14.85 | None | PASS |
| 2 | 0.920 | 275.57 | 102.2653 | 2.095 | 14.98 | None | PASS |
| 3 | 0.930 | 278.56 | 101.5210 | 2.030 | 15.11 | None | PASS |
| 4 | 0.940 | 281.56 | 100.6434 | 1.968 | 15.22 | None | PASS |
| 5 | 0.950 | 284.56 | 99.6289 | 1.907 | 15.33 | None | PASS |
| 6 | 0.960 | 287.55 | 98.4443 | 1.851 | 15.51 | None | PASS |
| 7 | 0.970 | 290.55 | 97.1147 | 1.796 | 15.68 | None | PASS |
| 8 | 0.980 | 293.54 | 95.6363 | 1.742 | 15.85 | None | PASS |
| 9 | 0.990 | 296.54 | 94.0051 | 1.690 | 16.00 | None | PASS |
| 10 | 1.000 | 299.53 | 92.2170 | 1.640 | 16.15 | None | PASS |
| 11 | 1.010 | 302.53 | 91.2746 | 1.590 | 16.29 | None | PASS |
| 12 | 1.020 | 305.52 | 90.2011 | 1.542 | 16.42 | None | PASS |
| 13 | 1.030 | 308.52 | 88.9929 | 1.496 | 16.54 | None | PASS |
| 14 | 1.040 | 311.51 | 87.6465 | 1.450 | 16.65 | None | PASS |
| 15 | 1.050 | 314.51 | 86.1583 | 1.405 | 16.76 | None | PASS |
| 16 | 1.060 | 317.50 | 85.3494 | 1.362 | 16.87 | None | PASS |
| 17 | 1.070 | 320.50 | 84.4378 | 1.320 | 16.96 | None | PASS |
| 18 | 1.080 | 323.49 | 83.4209 | 1.279 | 17.05 | None | PASS |
| 19 | 1.090 | 326.49 | 82.2965 | 1.239 | 17.14 | None | PASS |
| 20 | 1.100 | 329.48 | 81.0618 | 1.200 | 17.22 | None | PASS |
| 21 | 1.110 | 332.48 | 80.6915 | 1.160 | 17.24 | None | PASS |
| 22 | 1.120 | 335.48 | 80.2572 | 1.121 | 17.25 | None | PASS |
| 23 | 1.130 | 338.47 | 79.7577 | 1.083 | 17.26 | None | PASS |
| 24 | 1.140 | 341.47 | 79.1918 | 1.046 | 17.27 | None | PASS |
| 25 | 1.150 | 344.46 | 78.5582 | 1.010 | 17.27 | None | PASS |
| 26 | 1.160 | 347.46 | 78.7006 | 0.973 | 17.22 | None | PASS |
| 27 | 1.170 | 350.45 | 78.8149 | 0.937 | 17.17 | None | PASS |
| 28 | 1.180 | 353.45 | 78.9009 | 0.902 | 17.11 | None | PASS |
| 29 | 1.190 | 356.44 | 78.9586 | 0.867 | 17.06 | None | PASS |
| 30 | 1.200 | 359.44 | 78.9877 | 0.834 | 17.01 | None | PASS |

- measured minimum Ps m/s: 78.5582 at Mach 1.150 - strictly positive and >= floor 0.0000 - PASS
- transonic acceleration time (energy-height trapezoid, Mach 0.900 -> 1.200, g = 9.80665 m/s2): 33.1699 s - band 26.0000 .. 42.0000 s - PASS
- samples passing: 31/31
- result: PASS

## Gate `transonic_trim_knots` - PASS

- altitude m: 10000.00 (a = 299.532 m/s)
- declared trim_knots: 0.800, 0.850, 0.900, 0.950, 1.000, 1.050, 1.100, 1.150, 1.200, 1.250
- dual-regime Mach knots in [0.800, 1.250]: 0.800, 0.900, 1.000, 1.100, 1.200
- aero Mach knots (wave + ac) in [0.800, 1.250]: 0.800, 0.850, 0.900, 0.950, 1.000, 1.050, 1.100, 1.150, 1.200, 1.250
- evaluated knots: 10 (sorted; merged within 1E-09; Mach 1.000 always included)
- require TrimLevelEquilibrium non-null, status Trimmed, residual <= 1.00E-08, required thrust == delivered thrust

| Mach | source | status | branch | throttle | required N | delivered N | residual | alpha deg | elevator % | out-of-range | result |
| ---: | --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- | --- |
| 0.800 | declared+dual+aero | Trimmed | dry | 0.24336 | 10164.456 | 10164.456 | 1.53E-12 | 3.197 | 14.72 | None | PASS |
| 0.850 | declared+aero | Trimmed | dry | 0.28774 | 11871.930 | 11871.930 | 6.66E-13 | 2.695 | 14.58 | None | PASS |
| 0.900 | declared+dual+aero | Trimmed | dry | 0.37059 | 15003.476 | 15003.476 | 2.62E-13 | 2.285 | 14.87 | None | PASS |
| 0.950 | declared+aero | Trimmed | dry | 0.47637 | 19282.321 | 19282.321 | 9.27E-14 | 1.947 | 15.46 | None | PASS |
| 1.000 | declared+always-1.0+dual+aero | Trimmed | dry | 0.59878 | 24381.088 | 24381.088 | 2.66E-14 | 1.667 | 16.25 | None | PASS |
| 1.050 | declared+aero | Trimmed | dry | 0.68085 | 29668.579 | 29668.579 | 4.62E-15 | 1.425 | 16.85 | None | PASS |
| 1.100 | declared+dual+aero | Trimmed | dry | 0.73895 | 34411.289 | 34411.289 | 9.46E-16 | 1.213 | 17.29 | None | PASS |
| 1.150 | declared+aero | Trimmed | dry | 0.75150 | 38247.833 | 38247.833 | 1.04E-15 | 1.020 | 17.32 | None | PASS |
| 1.200 | declared+dual+aero | Trimmed | dry | 0.74526 | 41204.814 | 41204.814 | 7.89E-15 | 0.841 | 17.05 | None | PASS |
| 1.250 | declared+aero | Trimmed | dry | 0.75778 | 42597.413 | 42597.413 | 3.09E-14 | 0.676 | 16.54 | None | PASS |

- knots passing: 10/10; worst residual: 1.53E-12 at Mach 0.800
- result: PASS

## Gate `sustained_turn_sea_level` - PASS

- altitude m: 0.00 (a = 340.294 m/s)
- load-factor cap: 9.0000 (declared max_load_factor 9.0000)
- turn-rate band deg/s: 19.0000 .. 21.5000
- force Nz plausible diagnostic band g: 1.0000 .. 9.5000 (diagnostic cross-check; the cap is gated on bank-derived load factor)
- method: BestSustainedTurnResult(altitude, cap), the capped full-throttle fastest sustained level turn; bank-g = 1/cos(bank); force Nz = -ForceBodyN.Z/(m*g) from FlightDynamics.Evaluate(def, atmosphere, solver.State(altitude, point), {ThrottleLin=1, PitchLin, RollLin, YawLin}, 0)
- turn rate deg/s: 20.8766 - band 19.0000 .. 21.5000 - PASS
- bank-g (1/cos(bank)): 7.002075 - cap 9.0000 + 1E-06 - PASS
- load factor reported by EnergyPoint: 7.002075 - within cap + tolerance - PASS
- force Nz = -Fz/(m*g) at solved trim point (full throttle): 6.546739 g - plausible diagnostic band 1.0000 .. 9.5000 g - PASS (Fz = -597074.69 N, m*g = 91201.85 N; diagnostic cross-check, not the cap quantity)
- bank deg: 81.7892
- Ps m/s: 0.0005 - sustained (Ps >= 0) - PASS
- TAS m/s: 180.415; Mach: 0.5302
- alpha deg: 14.993; elevator %: 45.95; flyable: yes; out-of-range: None (diagnostic)
- flyable (alpha range and stick travel) - PASS
- legacy uncapped BestSustainedTurn(altitude) diagnostic (not gated): turn rate 20.8766 deg/s, load factor 7.0021, TAS 180.415 m/s, Mach 0.5302, alpha 14.993 deg, elevator 45.95 %
- result: PASS

## Gate `sustained_turn_mid_altitude` - PASS

- altitude m: 4600.00 (a = 322.169 m/s)
- load-factor cap: 9.0000 (declared max_load_factor 9.0000)
- turn-rate band deg/s: 12.5000 .. 15.0000
- force Nz plausible diagnostic band g: 1.0000 .. 9.5000 (diagnostic cross-check; the cap is gated on bank-derived load factor)
- method: BestSustainedTurnResult(altitude, cap), the capped full-throttle fastest sustained level turn; bank-g = 1/cos(bank); force Nz = -ForceBodyN.Z/(m*g) from FlightDynamics.Evaluate(def, atmosphere, solver.State(altitude, point), {ThrottleLin=1, PitchLin, RollLin, YawLin}, 0)
- turn rate deg/s: 13.4513 - band 12.5000 .. 15.0000 - PASS
- bank-g (1/cos(bank)): 5.243835 - cap 9.0000 + 1E-06 - PASS
- load factor reported by EnergyPoint: 5.243835 - within cap + tolerance - PASS
- force Nz = -Fz/(m*g) at solved trim point (full throttle): 4.952045 g - plausible diagnostic band 1.0000 .. 9.5000 g - PASS (Fz = -451635.62 N, m*g = 91201.85 N; diagnostic cross-check, not the cap quantity)
- bank deg: 79.0064
- Ps m/s: 0.0004 - sustained (Ps >= 0) - PASS
- TAS m/s: 208.935; Mach: 0.6485
- alpha deg: 13.873; elevator %: 40.19; flyable: yes; out-of-range: None (diagnostic)
- flyable (alpha range and stick travel) - PASS
- legacy uncapped BestSustainedTurn(altitude) diagnostic (not gated): turn rate 13.4513 deg/s, load factor 5.2393, TAS 208.735 m/s, Mach 0.6479, alpha 13.887 deg, elevator 40.20 %
- result: PASS

## Gate `installed_thrust_ab` - PASS

- scope: installed full-afterburner thrust T_ab_max at fixed off-anchor points, sampled from the baked DualRegimePropulsion deck and cross-checked against ThrustAtThrottle; T_mil (dry) reported as a diagnostic
- method: T_ab_max = DualRegimePropulsion.Sample(altitude, Mach).abMaxThrustN; T_mil = Sample(altitude, Mach).milThrustN; cross-check ThrustAtThrottle(altitude, Mach*a, 1) against T_ab_max and ThrustAtThrottle(altitude, Mach*a, u_mil) against T_mil within 1E-09 relative; the absolute band is gated on T_ab_max in kN
- reference caveat: ICAS 2008 Fig. 4 installed-thrust values are provisional repo-held coarse visual estimates from a screenshot (Belgian F-16A/B MLU F100, subsonic validated only), not flight-test truth; NESC values are a repo-held research reference deck, not flight test. They are cross-checks only.
- dual-regime engine at sample points: u_mil = 0.8, ab_min_fraction = 0.18
- 11 km ratio gate: model/ICAS <= max_ratio_to_icas; the objective's no-+60% runaway ceiling is ratio 1.600, so the declared ratio gate is the tighter cross-check

| point | altitude m | Mach | TAS m/s | T_ab_max kN | ThrustAtThrottle(1) kN | T_mil dry kN | ThrustAtThrottle(u_mil) kN | ICAS central kN | model/ICAS | NESC ref kN | model/NESC | result |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| ten_km | 10000.0 | 1.000 | 299.532 | 52.4313 | 52.4313 | 31.9831 | 31.9831 | 52.2100 | 1.0042 | 53.9300 | 0.9722 | PASS |
| eleven_km | 11000.0 | 1.000 | 295.154 | 47.4293 | 47.4293 | 28.9319 | 28.9319 | 45.6400 | 1.0392 | 46.8700 | 1.0119 | PASS |

- ten_km (10000.0 m, Mach 1.000, TAS 299.532 m/s): T_ab_max = 52.4313 kN - band 46.000 .. 58.000 kN - PASS
  - ICAS central 52.2100 kN -> model/ICAS ratio 1.0042 (diagnostic cross-check, not gated); NESC reference 53.9300 kN -> model/NESC ratio 0.9722 (diagnostic)
  - cross-check: DualRegimePropulsion.Sample T_ab_max 52431.2525 N vs ThrustAtThrottle(1) 52431.2525 N (|diff| 0.000000 N <= 0.000052 N) - PASS; T_mil dry diagnostic 31.9831 kN vs ThrustAtThrottle(u_mil) 31983.0640 N (|diff| 0.000000 N <= 0.000032 N) - PASS
- eleven_km (11000.0 m, Mach 1.000, TAS 295.154 m/s): T_ab_max = 47.4293 kN - band 36.000 .. 52.000 kN - PASS
  - ICAS central 45.6400 kN -> model/ICAS ratio 1.0392 - gate <= 1.1500 (objective no-+60% runaway ceiling ratio 1.600; declared ratio gate is tighter) - PASS; NESC reference 46.8700 kN -> model/NESC ratio 1.0119 (diagnostic)
  - cross-check: DualRegimePropulsion.Sample T_ab_max 47429.2628 N vs ThrustAtThrottle(1) 47429.2628 N (|diff| 0.000000 N <= 0.000047 N) - PASS; T_mil dry diagnostic 28.9319 kN vs ThrustAtThrottle(u_mil) 28931.8503 N (|diff| 0.000000 N <= 0.000029 N) - PASS
- points passing: 2/2
- result: PASS

## Gate `dry_mil_sanity` - PASS

- scope: reported + sanity-checked off-design dry (military, no afterburner) probes; these are sanity logs, not headline acceptance targets
- method: full dry military thrust T_mil from DualRegimePropulsion.Sample(altitude, Mach); level-flight required thrust T_req from TrimLevelEquilibrium(altitude, Mach*a); dry Ps = (T_mil - T_req) * V / (m*g), m*g = 91201.85 N
- dry MIL level top speed: highest Mach in 0.500 .. 2.200 where T_mil - T_req crosses from positive to negative (bisection on TrimLevelEquilibrium required thrust; dry branch, no AB)
- dry MIL level top speed: TAS 405.288 m/s, Mach 1.37314 - band 1.100 .. 1.600 - PASS
- dry MIL root trim: status AfterburnerLightOffGap, branch dry, throttle 0.80000, T_mil 42037.5351 N, T_req 42037.5351 N, |T_mil - T_req| 0.000000 N <= 0.042038 N - PASS; alpha 0.622 deg, elevator 16.64 %, flyable: yes, out-of-range: None; dry branch - PASS; flyable - PASS
- AB high top speed at 11000.0 m: Mach 1.98265; dry MIL top Mach 1.37314 < AB top Mach 1.98265 (margin 0.60950) - PASS

| altitude m | Mach | TAS m/s | T_mil kN | T_req kN | dry Ps m/s | Ps floor m/s | trim status | branch | throttle | flyable | out-of-range | result |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- | --- | ---: | --- | --- | --- |
| 6000.0 | 0.900 | 284.81 | 44.265 | 24.123 | 62.901 | 30.000 | Trimmed | dry | 0.41478 | yes | None | PASS |
| 6000.0 | 1.000 | 316.45 | 46.497 | 41.530 | 17.236 | 5.000 | Trimmed | dry | 0.70956 | yes | None | PASS |
| 7500.0 | 0.900 | 279.19 | 38.670 | 19.859 | 57.583 | 25.000 | Trimmed | dry | 0.38820 | yes | None | PASS |
| 7500.0 | 1.000 | 310.21 | 40.620 | 33.869 | 22.961 | 5.000 | Trimmed | dry | 0.65931 | yes | None | PASS |
| 9000.0 | 0.900 | 273.46 | 33.564 | 16.615 | 50.820 | 20.000 | Trimmed | dry | 0.37251 | yes | None | PASS |
| 9000.0 | 1.000 | 303.85 | 35.256 | 27.708 | 25.146 | 10.000 | Trimmed | dry | 0.61877 | yes | None | PASS |

- dry Ps probes passing: 6/6 (each requires Trimmed dry level trim, flyable, finite dry Ps >= declared floor)
- result: PASS

## Gate `trim_probes` - PASS

- max residual: 1.00E-08; probes: 2 level, 2 turn
- branch = dry when throttle <= u_mil, otherwise ab; each probe must match its declared branch
- require non-null, status Trimmed, residual <= max_residual, required thrust == delivered thrust, delivered thrust == ThrustAtThrottle(throttle)

| kind | altitude m | Mach | load factor | expected branch | status | branch | throttle | required N | delivered N | residual | alpha deg | elevator % | out-of-range | result |
| --- | ---: | ---: | ---: | --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- | --- |
| level | 10000.0 | 0.900 | 1.00 | dry | Trimmed | dry | 0.37059 | 15003.476 | 15003.476 | 2.62E-13 | 2.285 | 14.87 | None | PASS |
| level | 10000.0 | 1.500 | 1.00 | ab | Trimmed | ab | 0.87611 | 58473.276 | 58473.276 | 5.66E-13 | 0.043 | 13.33 | None | PASS |
| turn | 4600.0 | 0.800 | 3.00 | dry | Trimmed | dry | 0.48064 | 30355.725 | 30355.725 | 3.96E-15 | 4.722 | 20.43 | None | PASS |
| turn | 4600.0 | 0.800 | 6.00 | ab | Trimmed | ab | 0.97692 | 76959.059 | 76959.059 | 9.79E-15 | 10.555 | 37.26 | None | PASS |

- probes passing: 4/4 (dry: 2, ab: 2; at least one of each branch required)
- result: PASS

## Gate `light_off_gap` - PASS

- probe: altitude m 10000.00, Mach 1.000
- probe TAS m/s: 299.532 (a = 299.532 m/s)
- engine at probe: u_mil = 0.8, ab_min_fraction = 0.18
- thrusts at probe N: T_idle = 1759.0685, T_mil = 31983.0640, T_min_ab = T_mil + ab_min * (T_ab_max - T_mil) = 35663.7379, T_ab_max = 52431.2525
- boundary commands: T_mil -> u_mil (dry side); T_min_ab -> u_mil (gap, projected to dry side); next representable double above T_min_ab -> AB branch strictly above u_mil; T_ab_max -> u = 1
- require status, throttle, branch and delivered thrust to match; cross-check DeliveredThrustN against ThrustAtThrottle(throttle); tolerances: match 1E-06 relative, cross-check 1E-09 relative

| case | required N | expected status | status | throttle (round-trip) | delivered N | cross-check N | expected delivered | branch | result |
| --- | ---: | --- | --- | ---: | ---: | ---: | --- | --- | --- |
| dry_midpoint | 16871.0663 | Trimmed | Trimmed | 0.40000000000000013 | 16871.0663 | 16871.0663 | required | dry | PASS |
| t_mil | 31983.0640 | Trimmed | Trimmed | 0.8 | 31983.0640 | 31983.0640 | T_mil | dry | PASS |
| gap_midpoint | 33823.4010 | AfterburnerLightOffGap | AfterburnerLightOffGap | 0.8 | 31983.0640 | 31983.0640 | T_mil | dry | PASS |
| t_min_ab | 35663.7379 | AfterburnerLightOffGap | AfterburnerLightOffGap | 0.8 | 31983.0640 | 31983.0640 | T_mil | dry | PASS |
| t_min_ab_next_up | 35663.7379 | Trimmed | Trimmed | 0.8000000000000002 | 35663.7379 | 35663.7379 | required | ab | PASS |
| t_ab_max | 52431.2525 | Trimmed | Trimmed | 1 | 52431.2525 | 52431.2525 | T_ab_max | ab | PASS |

- evidence rows passing: 6/6
- result: PASS

## Acceptance summary

| gate | result | failed checks |
| --- | --- | --- |
| `top_speed_sea_level` | PASS | none |
| `top_speed_high` | PASS | none |
| `transonic_energy` | PASS | none |
| `transonic_trim_knots` | PASS | none |
| `sustained_turn_sea_level` | PASS | none |
| `sustained_turn_mid_altitude` | PASS | none |
| `installed_thrust_ab` | PASS | none |
| `dry_mil_sanity` | PASS | none |
| `trim_probes` | PASS | none |
| `light_off_gap` | PASS | none |

acceptance: PASS
