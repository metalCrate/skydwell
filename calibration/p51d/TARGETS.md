# P-51D draft calibration targets

The airframe [p51d_mustang.yaml](p51d_mustang.yaml) is `draft`. It stays outside `configs/`, so no default config or replay uses it. **No target or value here has been checked against a primary document.** The user supplied them in two AI review notes on 2026-12-14.

```
dotnet build -c Release
python calibration/p51d/run-targets.py
```

[run-targets.py](run-targets.py) holds the points and masses. All are clean, standard atmosphere, maximum power unless noted.

## Speeds

Indicated airspeed is taken as calibrated airspeed: no position or instrument error is modeled. The tool converts calibrated to true airspeed with the subsonic pitot relation. It does not report equivalent airspeed.

## Results, 2026-12-14

| Target | Tolerance | Result |
| --- | --- | --- |
| Level speed, 9 altitudes | ±3% | All pass, +0.5% to +2.6% |
| Climb rate, 7 altitudes | ±8% | 6 pass. 5,791 m is 10.4% low |
| Power-off stall at 3,629 / 4,082 / 4,536 kg | ±3% | All pass, within 0.9% |
| Maximum lift-to-drag (14.6) | none set | 14.8, whole aircraft with tail |
| Service ceiling 12,680 m at 4,300 kg (0.508 m/s) | none set | 11,963 m, 5.7% low |
| Sustained turn 16–18°/s | **information only** | 19.4°/s |
| Roll, 200 kt, 1 g, 360°: 71–75°/s | range | 67°/s, fails |
| Roll, 220 kt, 3 g, 180°: 53–55°/s | range | 66°/s, fails |

The absolute ceiling given as 12,923 m is not checked by the tool. The stall needs 68–83% of the elevator travel, so it is set by the wing and not by the elevator.

## Limitations of the solver

- **Roll at speed and load.** Roll rate grows in proportion to airspeed. There is no stick force, control-system stretch or wing twist, so no aileron value can meet both roll targets. 0.025 rad is left as supplied.
- **One station per half-wing.** Roll damping comes from the local airflow at that station, including angular velocity, with no spanwise integration.
- **Thrust between table rows is linear.** The table has no rows at the supercharger critical altitudes. At 5,791 m the multiplier near Mach 0.3 interpolates to about 0.45, and the climb target implies about 0.49. At 1,463 m the climb passes but is 5.5% low. Sourced brake horsepower at both altitudes is needed for new rows; the values were not adjusted.
- **One maximum-power table** and no propeller torque, slipstream or engine gyroscopics.

## Citations

The catalog record of NTRS 19930085714, cited for the tail length, is NACA RM L6K21, a swept-tail semispan model, so it was removed. NTRS 20050028482 is NACA RM SL7L11 on a P-51H and does not list aileron deflection or propeller data in its abstract; it is kept with that limit. A reference to "NACA MR L5E05b" and one to wing-flow tests to Mach 0.78 were removed unchecked. The other citations were not checked.
