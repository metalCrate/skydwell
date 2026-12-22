# Envelope acceptance report

## Configuration

- airframe pack: `f16a_supersonic.simdef`
- airframe pack sha256: `1a19fefeb96ebc52b184b1ae65115ba191612c50c8eb426b2b84993c2aeb2d91`
- config-set hash: `0x117f1ecb0979ce3b`
- gross mass kg: 9300.00
- fuel kg: 2000.00 (tank capacity kg: 3162.00; fuel = clamp(gross - declared empty mass, 0, capacity))
- ballast kg: 0.00 (mass-only loading outside the tank: negative means mass removed from the declared empty airframe)
- declared max load factor: 9.00
- atmosphere: built-in ISA still air, sampled at each stated altitude; no wind or turbulence
- method: static bare-airframe performance from PerformanceSolver.ForGrossMass(airframe, gross mass); solved steady states only; no control laws, actuator dynamics, structural load limiting or fuel burn; full throttle for top-speed, transonic and turn gates, required-throttle trim for trim gates
- determinism: fixed sample order and invariant formatting; no timestamps, RNG or wall-clock inputs

## Gate `top_speed_sea_level` - PASS

- altitude m: 0.00
- bands: Mach 1.150 .. 1.250; dynamic pressure 93.800 .. 110.800 kPa (+/- 0.250 kPa); full-throttle |Ps| <= 0.0010 m/s
- maximum level speed TAS m/s: 399.909 (ISA still air: a = 340.294 m/s, rho = 1.2250 kg/m3)
- Mach: 1.1752 - band 1.150 .. 1.250 - PASS
- dynamic pressure kPa: 97.9552 - band 93.800 .. 110.800 +/- 0.250 - PASS
- full-throttle Ps at that speed m/s: -0.0000 - |Ps| <= 0.0010 - PASS
- alpha deg: -0.747; elevator %: 8.38; flyable: yes; out-of-range: None (diagnostic)
- flyable (alpha range and stick travel) - PASS
- result: PASS

## Gate `top_speed_high` - PASS

- altitude m: 11000.00
- bands: Mach 1.900 .. 2.050; TAS 560.600 .. 604.900 m/s (+/- 0.200 m/s); full-throttle |Ps| <= 0.0010 m/s
- maximum level speed TAS m/s: 597.974 (ISA still air: a = 295.154 m/s, rho = 0.3648 kg/m3)
- TAS m/s: 597.9745 - band 560.600 .. 604.900 +/- 0.200 - PASS
- Mach: 2.0260 - band 1.900 .. 2.050 - PASS
- dynamic pressure kPa: 65.2217 (diagnostic)
- full-throttle Ps at that speed m/s: -0.0000 - |Ps| <= 0.0010 - PASS
- alpha deg: -0.456; elevator %: 10.18; flyable: yes; out-of-range: None (diagnostic)
- flyable (alpha range and stick travel) - PASS
- result: PASS

## Gate `transonic_energy` - PASS

- altitude m: 10000.00 (ISA still air: a = 299.532 m/s, rho = 0.4135 kg/m3)
- samples: 31; Mach 0.900 .. 1.200; nominal step 0.0100; last sample pinned to to_mach
- full throttle (Turning(altitude, M*a, 1, previous point as seed)); require non-null, finite, Ps > 0 strictly and Ps >= floor 0.0000 m/s
- start trim at Mach 0.900 (TAS 269.58 m/s): status Trimmed, branch dry, throttle 0.34492, required 15003.4763 N, delivered 15003.4763 N, residual 2.62E-13, alpha 2.285 deg, elevator 14.87 % - PASS

| # | Mach | TAS m/s | Ps m/s | alpha deg | elevator % | out-of-range | result |
| ---: | ---: | ---: | ---: | ---: | ---: | --- | --- |
| 0 | 0.900 | 269.58 | 173.8339 | 2.193 | 14.61 | None | PASS |
| 1 | 0.910 | 272.57 | 174.6711 | 2.126 | 14.75 | None | PASS |
| 2 | 0.920 | 275.57 | 175.3948 | 2.061 | 14.88 | None | PASS |
| 3 | 0.930 | 278.56 | 176.0013 | 1.998 | 15.01 | None | PASS |
| 4 | 0.940 | 281.56 | 176.4868 | 1.937 | 15.12 | None | PASS |
| 5 | 0.950 | 284.56 | 176.8476 | 1.878 | 15.23 | None | PASS |
| 6 | 0.960 | 287.55 | 177.0508 | 1.822 | 15.42 | None | PASS |
| 7 | 0.970 | 290.55 | 177.1213 | 1.769 | 15.59 | None | PASS |
| 8 | 0.980 | 293.54 | 177.0552 | 1.716 | 15.75 | None | PASS |
| 9 | 0.990 | 296.54 | 176.8485 | 1.665 | 15.91 | None | PASS |
| 10 | 1.000 | 299.53 | 176.4971 | 1.616 | 16.06 | None | PASS |
| 11 | 1.010 | 302.53 | 175.8949 | 1.567 | 16.20 | None | PASS |
| 12 | 1.020 | 305.52 | 175.1518 | 1.520 | 16.33 | None | PASS |
| 13 | 1.030 | 308.52 | 174.2644 | 1.475 | 16.45 | None | PASS |
| 14 | 1.040 | 311.51 | 173.2292 | 1.430 | 16.57 | None | PASS |
| 15 | 1.050 | 314.51 | 172.0423 | 1.387 | 16.68 | None | PASS |
| 16 | 1.060 | 317.50 | 171.5250 | 1.344 | 16.79 | None | PASS |
| 17 | 1.070 | 320.50 | 170.8952 | 1.303 | 16.89 | None | PASS |
| 18 | 1.080 | 323.49 | 170.1505 | 1.263 | 16.98 | None | PASS |
| 19 | 1.090 | 326.49 | 169.2884 | 1.224 | 17.07 | None | PASS |
| 20 | 1.100 | 329.48 | 168.3064 | 1.185 | 17.15 | None | PASS |
| 21 | 1.110 | 332.48 | 168.1786 | 1.146 | 17.17 | None | PASS |
| 22 | 1.120 | 335.48 | 167.9771 | 1.108 | 17.18 | None | PASS |
| 23 | 1.130 | 338.47 | 167.7007 | 1.071 | 17.20 | None | PASS |
| 24 | 1.140 | 341.47 | 167.3481 | 1.034 | 17.21 | None | PASS |
| 25 | 1.150 | 344.46 | 166.9181 | 0.999 | 17.21 | None | PASS |
| 26 | 1.160 | 347.46 | 167.2539 | 0.963 | 17.16 | None | PASS |
| 27 | 1.170 | 350.45 | 167.5520 | 0.927 | 17.11 | None | PASS |
| 28 | 1.180 | 353.45 | 167.8120 | 0.893 | 17.06 | None | PASS |
| 29 | 1.190 | 356.44 | 168.0340 | 0.859 | 17.01 | None | PASS |
| 30 | 1.200 | 359.44 | 168.2175 | 0.826 | 16.96 | None | PASS |

- measured minimum Ps m/s: 166.9181 at Mach 1.150 - strictly positive and >= floor 0.0000 - PASS
- transonic acceleration time (energy-height trapezoid, Mach 0.900 -> 1.200, g = 9.80665 m/s2): 16.7766 s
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
| 0.800 | declared+dual+aero | Trimmed | dry | 0.23413 | 10164.456 | 10164.456 | 1.53E-12 | 3.197 | 14.72 | None | PASS |
| 0.850 | declared+aero | Trimmed | dry | 0.27199 | 11871.930 | 11871.930 | 6.66E-13 | 2.695 | 14.58 | None | PASS |
| 0.900 | declared+dual+aero | Trimmed | dry | 0.34492 | 15003.476 | 15003.476 | 2.62E-13 | 2.285 | 14.87 | None | PASS |
| 0.950 | declared+aero | Trimmed | dry | 0.44214 | 19282.321 | 19282.321 | 9.29E-14 | 1.947 | 15.46 | None | PASS |
| 1.000 | declared+always-1.0+dual+aero | Trimmed | dry | 0.55414 | 24381.088 | 24381.088 | 2.70E-14 | 1.667 | 16.25 | None | PASS |
| 1.050 | declared+aero | Trimmed | dry | 0.64668 | 29668.579 | 29668.579 | 4.74E-15 | 1.425 | 16.85 | None | PASS |
| 1.100 | declared+dual+aero | Trimmed | dry | 0.71771 | 34411.289 | 34411.289 | 9.48E-16 | 1.213 | 17.29 | None | PASS |
| 1.150 | declared+aero | Trimmed | dry | 0.75186 | 38247.833 | 38247.833 | 1.10E-15 | 1.020 | 17.32 | None | PASS |
| 1.200 | declared+dual+aero | Trimmed | dry | 0.76484 | 41204.814 | 41204.814 | 7.78E-15 | 0.841 | 17.05 | None | PASS |
| 1.250 | declared+aero | Trimmed | dry | 0.79164 | 42597.413 | 42597.413 | 3.05E-14 | 0.676 | 16.54 | None | PASS |

- knots passing: 10/10; worst residual: 1.53E-12 at Mach 0.800
- result: PASS

## Gate `sustained_turn` - PASS

- altitude m: 4600.00 (a = 322.169 m/s)
- load-factor cap: 9.0000 (declared max_load_factor 9.0000)
- turn-rate band deg/s: 14.0000 .. 17.0000
- method: BestSustainedTurnResult(altitude, cap), the capped full-throttle fastest sustained level turn
- turn rate deg/s: 14.8507 - band 14.0000 .. 17.0000 - PASS
- load factor (1/cos bank): 6.661072 - cap 9.0000 + 1E-06 - PASS
- load factor reported by EnergyPoint: 6.661072 - within cap + tolerance - PASS
- bank deg: 81.3658
- Ps m/s: 0.0003 - sustained (Ps >= 0) - PASS
- TAS m/s: 242.935; Mach: 0.7541
- alpha deg: 13.076; elevator %: 39.60; flyable: yes; out-of-range: None (diagnostic)
- legacy uncapped BestSustainedTurn(altitude) diagnostic (not gated): turn rate 14.8507 deg/s, load factor 6.6560, TAS 242.735 m/s, Mach 0.7534, alpha 13.087 deg, elevator 39.61 %
- result: PASS

## Gate `trim_probes` - PASS

- max residual: 1.00E-08; probes: 2 level, 2 turn
- branch = dry when throttle <= u_mil, otherwise ab; each probe must match its declared branch
- require non-null, status Trimmed, residual <= max_residual, required thrust == delivered thrust, delivered thrust == ThrustAtThrottle(throttle)

| kind | altitude m | Mach | load factor | expected branch | status | branch | throttle | required N | delivered N | residual | alpha deg | elevator % | out-of-range | result |
| --- | ---: | ---: | ---: | --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- | --- |
| level | 10000.0 | 0.900 | 1.00 | dry | Trimmed | dry | 0.34492 | 15003.476 | 15003.476 | 2.62E-13 | 2.285 | 14.87 | None | PASS |
| level | 10000.0 | 1.500 | 1.00 | ab | Trimmed | ab | 0.84758 | 58473.276 | 58473.276 | 5.66E-13 | 0.043 | 13.33 | None | PASS |
| turn | 4600.0 | 0.800 | 3.00 | dry | Trimmed | dry | 0.46321 | 30355.725 | 30355.725 | 1.02E-15 | 4.722 | 20.43 | None | PASS |
| turn | 4600.0 | 0.800 | 7.00 | ab | Trimmed | ab | 0.99737 | 94565.424 | 94565.424 | 3.53E-15 | 12.251 | 38.87 | None | PASS |

- probes passing: 4/4 (dry: 2, ab: 2; at least one of each branch required)
- result: PASS

## Gate `light_off_gap` - PASS

- probe: altitude m 10000.00, Mach 1.000
- probe TAS m/s: 299.532 (a = 299.532 m/s)
- engine at probe: u_mil = 0.8, ab_min_fraction = 0.18
- thrusts at probe N: T_idle = 1889.8124, T_mil = 34360.2254, T_min_ab = T_mil + ab_min * (T_ab_max - T_mil) = 42227.6785, T_ab_max = 78068.2981
- boundary commands: T_mil -> u_mil (dry side); T_min_ab -> u_mil (gap, projected to dry side); next representable double above T_min_ab -> AB branch strictly above u_mil; T_ab_max -> u = 1
- require status, throttle, branch and delivered thrust to match; cross-check DeliveredThrustN against ThrustAtThrottle(throttle); tolerances: match 1E-06 relative, cross-check 1E-09 relative

| case | required N | expected status | status | throttle (round-trip) | delivered N | cross-check N | expected delivered | branch | result |
| --- | ---: | --- | --- | ---: | ---: | ---: | --- | --- | --- |
| dry_midpoint | 18125.0189 | Trimmed | Trimmed | 0.39999999999999997 | 18125.0189 | 18125.0189 | required | dry | PASS |
| t_mil | 34360.2254 | Trimmed | Trimmed | 0.8 | 34360.2254 | 34360.2254 | T_mil | dry | PASS |
| gap_midpoint | 38293.9519 | AfterburnerLightOffGap | AfterburnerLightOffGap | 0.8 | 34360.2254 | 34360.2254 | T_mil | dry | PASS |
| t_min_ab | 42227.6785 | AfterburnerLightOffGap | AfterburnerLightOffGap | 0.8 | 34360.2254 | 34360.2254 | T_mil | dry | PASS |
| t_min_ab_next_up | 42227.6785 | Trimmed | Trimmed | 0.8000000000000002 | 42227.6785 | 42227.6785 | required | ab | PASS |
| t_ab_max | 78068.2981 | Trimmed | Trimmed | 1 | 78068.2981 | 78068.2981 | T_ab_max | ab | PASS |

- evidence rows passing: 6/6
- result: PASS

## Acceptance summary

| gate | result | failed checks |
| --- | --- | --- |
| `top_speed_sea_level` | PASS | none |
| `top_speed_high` | PASS | none |
| `transonic_energy` | PASS | none |
| `transonic_trim_knots` | PASS | none |
| `sustained_turn` | PASS | none |
| `trim_probes` | PASS | none |
| `light_off_gap` | PASS | none |

acceptance: PASS
