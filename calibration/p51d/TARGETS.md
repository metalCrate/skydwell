# P-51D draft calibration targets

The airframe [p51d_mustang.yaml](p51d_mustang.yaml) is `draft`. It stays outside `configs/`, so no default config or replay uses it.

```
python calibration/p51d/derive-thrust.py
dotnet build -c Release
python calibration/p51d/run-targets.py
```

[derive-thrust.py](derive-thrust.py) rebuilds the thrust table. [run-targets.py](run-targets.py) holds the points and masses, and writes the roll traces [200 kt, 1 g](roll-200kt-1g.csv) and [220 kt, 3 g](roll-220kt-3g.csv). All points are clean, standard atmosphere, maximum power unless noted.

## Where the numbers come from

| Kind | Values |
| --- | --- |
| Measured, checked against a transcription's page text | Climb rates, climb BHP, climb airspeeds and weights, level speeds, service ceiling 12,680 m and absolute ceiling 12,923 m (TSCEP5E-1908). Roll times (Sport Aviation, 1990) |
| Measured, as supplied and not checked | Surface areas, span, masses, fuel capacity and flow, stall speeds, maximum lift-to-drag, roll test mass of 8,900 lb |
| Derived | Thrust table low-Mach columns (BHP and fitted efficiency), inertia, CG shift, maximum static thrust |
| Estimated | Thrust table high-Mach columns, station offsets and lift data, drag partition, Mach curve, control travel, actuator rates, time constants |
| Unverified target | Sustained turn |

Indicated airspeed is taken as calibrated airspeed. The report corrects it for instrument error, not position error. The tool converts calibrated to true airspeed with the subsonic pitot relation. It does not report equivalent airspeed.

## Results, 2026-12-14

| Target | Tolerance | Result |
| --- | --- | --- |
| Level speed, 9 altitudes | ±3% | All pass, +0.5% to +2.6% |
| Climb rate, 10 altitudes to 10,668 m | ±8% | All pass, -2.8% to +6.4% (fitted, see below) |
| Climb at 63.25 m/s, 12,192 m (1.651 m/s) | none set | 1.7 m/s; best climb 1.8 m/s |
| Climb at 63.25 m/s, 12,680 m (0.508 m/s) | none set | 0.6 m/s; best climb 0.8 m/s |
| Service ceiling 12,680 m at 4,300 kg | none set | 12,769 m, +0.7% |
| Absolute ceiling 12,923 m | none set | 13,257 m, +2.6% |
| Power-off stall at 3,629 / 4,082 / 4,536 kg | ±3% | All pass, within 0.9% |
| Maximum lift-to-drag (14.6) | none set | 14.8, whole aircraft with tail |
| Sustained turn 16–18°/s | **information only** | 19.3°/s |
| Roll, 200 kt, 1 g, 360°: 71–75°/s | range | 66°/s average, 72°/s peak, fails |
| Roll, 220 kt, 3 g, 180°: 53–55°/s | range | 66°/s average, 73°/s peak, fails |

The climb fit used two numbers, the efficiency at sea level (0.76) and above 7,620 m (0.91), against these same climb rates. Climb and ceiling results are therefore calibration, not independent validation. The effective efficiency includes exhaust thrust.

The 3,629 kg stall is below the 3,833 kg zero-fuel mass. The tool removes the difference as mass only, marks it `configuration=mass-only` and refuses to roll it, because its inertia and CG are unknown.

## Roll

The 1 g roll starts wings level with throttle holding speed. The 3 g roll starts from a level 3 g left turn trimmed in lift and pitching moment, at full throttle, which cannot sustain it. Both use full aileron with pitch and yaw held.

- The 1 g average is low mainly because it includes the roll onset. The source gives times and not how they were started.
- Under 3 g the model loses no roll rate. Local wing incidence in the 3 g trace peaks at 7.5° against a 16° limit, so the wing stays linear. In that range a spanwise strip model also gives a rate independent of load, so finer span stations would not explain the measured 25–27% loss.
- One station per half-wing puts damping and aileron force at the same 2.5 m arm. A tapered wing has more damping and an outboard aileron a longer arm; the fitted aileron value absorbs the ratio, and roll acceleration is not validated.
- The source gives no cause for the loss. Pilot stick force, control stretch, wing twist and sideslip are candidates, of which the model has only the last. None was added, and no rate cap or load factor multiplier was used. The aileron stays at 0.025 rad.
- The actuator rate is in surface radians. With travel scaled to 0.025 rad the aileron reaches full in about 0.01 s, much faster than a stick.

## Other limitations

- **Thrust between table rows and columns is linear.** Climb points at other weights or speeds than the fitted ones interpolate.
- **One maximum-power table** and no propeller torque, slipstream or engine gyroscopics.

## Provisional reference baseline

Frozen 2026-12-14 on the user's decision, still `draft`. [P51dBaselineTests](../../SimTests/P51dBaselineTests.cs) holds the model's own results as regressions. Do not add further P-51D-specific compensating parameters. Outstanding:

- The climb targets calibrated the model and are not independent validation.
- The fitted propeller efficiency is an effective propulsion estimate.
- The service-to-absolute-ceiling interval is 488 m against 243 m, about twice the historical value.
- Roll response under load is unresolved.
- Several physical inputs lack verified historical provenance.

The regressions cover average roll rates, not the peak rates of the traces.

Revisit these when another aircraft or independent measurements give enough evidence of a shared solver deficiency.

## Citations

The catalog record of NTRS 19930085714, cited for the tail length, is NACA RM L6K21, a swept-tail semispan model, so it was removed. NTRS 20050028482 is NACA RM SL7L11 on a P-51H and does not list aileron deflection or propeller data in its abstract; it is kept with that limit. A reference to "NACA MR L5E05b" and one to wing-flow tests to Mach 0.78 were removed unchecked. The other citations were not checked.
