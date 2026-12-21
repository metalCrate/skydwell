# F-16A reference: source manifest and provenance

Read 2026-12-14. No data file is committed. All values come from research simulation models, not flight test.

## Manifest

| Source | State | Licence seen |
| --- | --- | --- |
| [NESC bodies page](https://nescacademy.nasa.gov/flightsim/2015/bodies) | Read through a page-fetch tool | None |
| [NESC check-case page](https://nescacademy.nasa.gov/flightsim/2015) | Read through a page-fetch tool. Lists F-16 cases 11, 12, 13.1–13.4, 15 and 16 | None |
| [F16_package.zip](https://nescacademy.nasa.gov/workshop/FlightSim/2015/models/F16_package.zip) (1,473,876 bytes) | **Not downloaded** | Not seen |
| NESC case datasets, such as [Atmos_11](https://nescacademy.nasa.gov/src/flightsim/Datasets/Atmos_11_TrimCheckSubsonicF16.zip) (1,073,945 bytes) | **Not downloaded** | Not seen |
| [DAVE-ML F-16 aerodynamics page](https://www.daveml.org/examples/F16_aero.html) | Read: table structure and ranges, no values | None |
| [NASA SimuPy Flight](https://github.com/nasa/simupy-flight) | Repository front page read | NASA Open Source Agreement 1.3 |
| [Russell, Non-linear F-16 Simulation, 1.0, 2003](https://dept.aem.umn.edu/~./faculty/balas/darpa_sec/software/F16Manual.pdf), University of Minnesota | Read pages rendered as images. Aero table files are not in it | None seen |
| [NASA TP-1538](https://ntrs.nasa.gov/citations/19800005879), 1979 | **Not read**: fetch timed out | — |
| [NASA TM-2003-212145](https://ntrs.nasa.gov/citations/20030013626) | **Not read**: fetch timed out, download refused (403) | — |

## Configurations, not to be mixed

| Configuration | Aerodynamics | Mass, CG | Notes |
| --- | --- | --- | --- |
| **NESC** (this reference) | Not confirmed. The DAVE-ML example is Morelli's adaptation of Stevens and Lewis, alpha -10° to 45°, no Mach | 637.26 slug, 25% MAC | Aero reference CG 35% MAC in the DAVE-ML example |
| UMN low fidelity | Stevens and Lewis, alpha -10° to 45° | 636.94 slug, 30% MAC in the code | Source of the one trim point |
| UMN high fidelity | NASA TP-1538 Table III with leading edge flap, alpha -20° to 90° | as above | Not used |

## Parameter provenance

| Quantity | Value | Source | In the draft |
| --- | --- | --- | --- |
| Mass | 637.26 slug = 9,300 kg | NESC | yes |
| Ixx, Iyy, Izz | 9,496 / 55,814 / 63,100 slug·ft² = 12,874.8 / 75,673.6 / 85,552.1 kg·m² | NESC; UMN code agrees | yes |
| Izx | 982 slug·ft² = 1,331 kg·m² | NESC; UMN code agrees | yes |
| Area, span, MAC | 300 ft², 30 ft, 11.32 ft = 27.87 m², 9.14 m, 3.45 m | NESC (the page prints the span unit as ft²) | no whole-aircraft key |
| CG | 25% MAC | NESC | no MAC datum in the schema |
| Surface limits | elevator ±25°, aileron ±21.5°, rudder ±30° | UMN. DAVE-ML elevator table spans ±24° | no: other configuration, needs stations |
| Actuators | lag 0.0495 s; 60 / 80 / 120 °/s elevator, aileron, rudder | UMN | no: other configuration |
| Thrust | input limited to 1,000–19,000 lbf, 10,000 lbf/s | UMN. This is a saturation limit, not an engine model | no |
| Engine tables | unknown | NESC package, not downloaded | no |
| Aerodynamic tables | unknown values | NESC package, not downloaded | no |

## Update for the approximate test fixture — 2026-12-21

The manifest above records the rejected mass/inertia-only NASA reference draft. It remains unchanged. The separate [approximate F-16 subsonic test fixture](TEST_AIRFRAME.md) now uses supplemental public research data under the git-ignored `calibration/reference/` directory.

On 2026-12-21 the official DAVE-ML [F-16 aero source](https://www.daveml.org/examples/F16_aero.dml) and the [NESC F-16 package](https://nescacademy.nasa.gov/workshop/FlightSim/2015/models/F16_package.zip) were fetched to a temporary directory for verification. Their claims to be licence-reviewed or committed are still false; the archives remain external. The test fixture's sources, guesses and limits are itemized in [TEST_AIRFRAME.md](TEST_AIRFRAME.md), not in the draft's table above.
