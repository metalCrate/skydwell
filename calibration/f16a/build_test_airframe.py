#!/usr/bin/env python3
"""Build the approximate F-16 test airframe from the supplemental research CSVs.

This is a development tool, not a calibrated aircraft derivation.  It converts the
tabulated DAVE-ML subsonic aerodynamics and the NESC maximum-power deck already
extracted under calibration/reference/ into the project's table-airframe schema.
The tuned generic FBW values below are guesses for the test fixture.
"""
from __future__ import annotations

import csv
import math
import pathlib
import sys

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parent.parent
DATA = ROOT / "calibration" / "reference" / "F16_reference_additional_data"
DEFAULT_OUTPUT = ROOT / "configs" / "f16-test-airframe.yaml"

# Published NESC mass properties and reference geometry, with SI conversions.
MASS_KG = 9300.0
INERTIA = {"x_kg_m2": 12874.8, "y_kg_m2": 75673.6, "z_kg_m2": 85552.1, "xz_kg_m2": 1331.4}
AREA_M2 = 27.870912
SPAN_M = 9.144
CHORD_M = 3.450336
CG_MAC = 0.25
AERO_MRC_MAC = 0.35

# Generic FBW settings: engineering guesses tuned for this fixture, not F-16 gains.
# The two low-q knots stay anchored to the original fixture. Above 50 kPa the
# multiplier falls as 0.35 * 50000 / q so the closed loop does not get more
# aggressive in high-energy dives. This is generic test-law robustness, not an
# F-16 FLCS schedule or evidence of supersonic aero/propulsion fidelity.
THRUST_LAG_S = 0.5
ACTUATORS_RAD_PER_S = {"pitch": 1.0472, "roll": 1.3963, "yaw": 2.0944}
DAMPING_S = {"pitch": 2.4, "roll": 0.35, "yaw": 1.2}
GAIN_SCHEDULE = [
    (1000.0, 1.0),
    (50000.0, 0.35),
    (75000.0, 0.35 * 50000.0 / 75000.0),
    (100000.0, 0.35 * 50000.0 / 100000.0),
    (150000.0, 0.35 * 50000.0 / 150000.0),
    (200000.0, 0.35 * 50000.0 / 200000.0),
    (250000.0, 0.35 * 50000.0 / 250000.0),
    (300000.0, 0.35 * 50000.0 / 300000.0),
]
# Roll and yaw damping stay on the original fixture's two-knot schedule so the
# lateral loop keeps its pre-Track-A damping above 50 kPa. Only pitch damping and
# the load-factor proportional/integral path use the reciprocal high-q tail above.
LATERAL_GAIN_SCHEDULE = [(1000.0, 1.0), (50000.0, 0.35)]
LOAD_FACTOR = {
    "maximum_lin": 4.0,
    "minimum_lin": -1.0,
    "knee_lin": 0.5,
    "proportional_lin": 0.18,
    "integral_per_s": 0.8,
}
ANGLE_OF_ATTACK = {
    "maximum_deg": 25.0,
    "minimum_deg": -8.0,
    "knee_lin": 0.2,
    "gain_per_rad": 8.0,
}

ALPHA = [-10.0, -5.0, 0.0, 5.0, 10.0, 15.0, 20.0, 25.0, 30.0, 35.0, 40.0, 45.0]
BETA_SIGNED = [-30.0, -20.0, -10.0, 0.0, 10.0, 20.0, 30.0]
BETA_STATIC_SIGNED = [-30.0, -25.0, -20.0, -15.0, -10.0, -5.0, 0.0, 5.0, 10.0, 15.0, 20.0, 25.0, 30.0]
BETA_DENSE = [x / 2.0 for x in range(-60, 61)]
ELEVATOR_SOURCE = [-24.0, -12.0, 0.0, 12.0, 24.0]
# The solver's positive surface commands the aircraft in the direction of a
# positive stick input.  The DAVE-ML model uses the opposite sign convention
# for all three surfaces.
ELEVATOR_SOLVER = [-x for x in reversed(ELEVATOR_SOURCE)]
AILERON_SOLVER = [-20.0, 20.0]
RUDDER_SOLVER = [-30.0, 30.0]


def read(name: str) -> list[dict[str, str]]:
    with (DATA / name).open(newline="", encoding="utf-8") as handle:
        return list(csv.DictReader(handle))


def f(value: str | float) -> float:
    return float(value)


def n(value: float) -> str:
    if abs(value) < 5e-15:
        value = 0.0
    return format(value, ".12g")


def seq(values: list[float], per_line: int = 0) -> str:
    text = [n(value) for value in values]
    if per_line <= 0:
        return "[" + ", ".join(text) + "]"
    lines = []
    for start in range(0, len(text), per_line):
        lines.append("          " + ", ".join(text[start:start + per_line]) + ",")
    lines[-1] = lines[-1].rstrip(",")
    return "[\n" + "\n".join(lines) + "\n        ]"


def load_data() -> dict:
    d: dict = {}
    d["cz0"] = {f(r["alpha_deg"]): f(r["CZ0"]) for r in read("static_normal_force_subsonic.csv")}
    d["static"] = {}
    for r in read("static_lateral_subsonic.csv"):
        d["static"][f(r["beta_nonnegative_deg"]), f(r["alpha_deg"])] = (
            f(r["Cl0_at_positive_beta"]), f(r["Cn0_at_positive_beta_MRC35pctMAC"]))
    d["long"] = {}
    for r in read("longitudinal_control_subsonic.csv"):
        d["long"][f(r["elevator_deg"]), f(r["alpha_deg"])] = (f(r["CX0"]), f(r["Cm0_MRC35pctMAC"]))
    d["lat"] = {}
    for r in read("lateral_control_subsonic.csv"):
        d["lat"][f(r["beta_deg"]), f(r["alpha_deg"])] = (
            f(r["dCl_at_aileron_plus20deg"]), f(r["dCl_at_rudder_plus30deg"]),
            f(r["dCn_at_aileron_plus20deg"]), f(r["dCn_at_rudder_plus30deg"]))
    damping_names = ["CXq", "CYr", "CYp", "CZq", "Clr", "Clp", "Cmq", "Cnr", "Cnp"]
    d["damp"] = {name: {} for name in damping_names}
    for r in read("damping_subsonic.csv"):
        for name in damping_names:
            d["damp"][name][f(r["alpha_deg"])] = f(r[name])
    d["propulsion"] = read("propulsion_nesc_reference.csv")
    return d


def add(terms: list[str], coefficient: str, axes: list[tuple[str, list[float]]], values: list[float],
        rate: str | None = None, note: str | None = None) -> None:
    assert axes
    if note:
        terms.append(f"    # {note}\n")
    head = f"    - coefficient: {coefficient}\n"
    if rate:
        head += f"      rate: {rate}\n"
    if len(axes) == 1 and len(values) <= 28:
        variable, breaks = axes[0]
        suffix = "breakpoints_lin" if variable == "mach" else "breakpoints_deg"
        terms.append(head + f"      axes: [ {{ variable: {variable}, {suffix}: {seq(breaks)} }} ]\n"
                     f"      values: {seq(values)}\n")
        return
    axis_lines = []
    for variable, breaks in axes:
        suffix = "breakpoints_lin" if variable == "mach" else "breakpoints_deg"
        axis_lines.append(f"        - {{ variable: {variable}, {suffix}: {seq(breaks)} }}")
    # Keep the closing bracket on its own line after the indented wrapped values.
    rendered = seq(values, per_line=len(values) if len(values) <= 12 else 12).replace("\n        ]", "\n      ]")
    terms.append(head + "      axes:\n" + "\n".join(axis_lines) + "\n      values: " + rendered + "\n")


def build_aero(d: dict) -> str:
    terms: list[str] = []

    # --- Body-axis force coefficients, DAVE-ML (a la Garza) subsonic model. ---
    # CX = CX0(alpha, el) + q*c/(2V)*CXq(alpha), with solver elevator = -el.
    cx_base = []
    for a in ALPHA:
        for es in ELEVATOR_SOLVER:
            cx_base.append(d["long"][-es, a][0])
    add(terms, "cx", [("alpha", ALPHA), ("elevator", ELEVATOR_SOLVER)], cx_base, note="DAVE-ML CX0(alpha,el): solver elevator is negative source elevator.")
    add(terms, "cx", [("alpha", ALPHA)], [d["damp"]["CXq"][a] for a in ALPHA], rate="pitch", note="DAVE-ML CXq(alpha), multiplied by q*c/(2V).")

    # CY = -0.02*beta + 0.021*dail + 0.086*drdr + b/(2V)*(CYp*p + CYr*r).
    # dail = -aileron/20 and drdr = -rudder/30 in the solver's stick sign.
    add(terms, "cy", [("beta", [-30.0, 30.0])], [0.6, -0.6], note="DAVE-ML basic side force -0.02*beta_deg.")
    add(terms, "cy", [("aileron", AILERON_SOLVER)], [0.021, -0.021], note="DAVE-ML +0.021*dail, sign-converted to solver aileron.")
    add(terms, "cy", [("rudder", RUDDER_SOLVER)], [0.086, -0.086], note="DAVE-ML +0.086*drdr, sign-converted to solver rudder.")
    add(terms, "cy", [("alpha", ALPHA)], [d["damp"]["CYp"][a] for a in ALPHA], rate="roll", note="DAVE-ML CYp(alpha), multiplied by p*b/(2V).")
    add(terms, "cy", [("alpha", ALPHA)], [d["damp"]["CYr"][a] for a in ALPHA], rate="yaw", note="DAVE-ML CYr(alpha), multiplied by r*b/(2V).")

    # CZ = CZ0(alpha)*(1-(beta_rad)^2) - 0.19*el/25 + q*c/(2V)*CZq(alpha).
    cz_beta = []
    for a in ALPHA:
        for b in BETA_DENSE:
            cz_beta.append(d["cz0"][a] * (1.0 - math.radians(b) ** 2))
    add(terms, "cz", [("alpha", ALPHA), ("beta", BETA_DENSE)], cz_beta, note="APPROXIMATION: source CZ0(alpha)*(1-beta_rad^2) sampled on a half-degree beta grid and interpolated multilinearly.")
    add(terms, "cz", [("elevator", ELEVATOR_SOLVER)], [0.19 * es / 25.0 for es in ELEVATOR_SOLVER], note="DAVE-ML -0.19*el/25 with source el = -solver elevator, hence +0.19*solver_elevator/25.")
    add(terms, "cz", [("alpha", ALPHA)], [d["damp"]["CZq"][a] for a in ALPHA], rate="pitch", note="DAVE-ML CZq(alpha), multiplied by q*c/(2V).")

    # --- Moments about the source 35%-MAC aerodynamic reference. ---
    # CL = Cl0(alpha,beta) + dlda*dail + dldr*drdr + b/(2V)*(Clp*p + Clr*r).
    cl_base = []
    for a in ALPHA:
        for b in BETA_STATIC_SIGNED:
            cl0, _ = d["static"][abs(b), a]
            cl_base.append(cl0 if b >= 0 else -cl0)
    add(terms, "cl", [("alpha", ALPHA), ("beta", BETA_STATIC_SIGNED)], cl_base, note="DAVE-ML Cl0(alpha,|beta|), odd extension to negative beta on the source 5-degree |beta| knots.")
    cl_aileron = []
    cl_rudder = []
    for a in ALPHA:
        for b in BETA_SIGNED:
            dlda, dldr, _, _ = d["lat"][b, a]
            cl_aileron.extend([dlda, -dlda])
            cl_rudder.extend([dldr, -dldr])
    add(terms, "cl", [("alpha", ALPHA), ("beta", BETA_SIGNED), ("aileron", AILERON_SOLVER)], cl_aileron, note="DAVE-ML dlda(alpha,beta)*dail at solver aileron -20/+20 deg.")
    add(terms, "cl", [("alpha", ALPHA), ("beta", BETA_SIGNED), ("rudder", RUDDER_SOLVER)], cl_rudder, note="DAVE-ML dldr(alpha,beta)*drdr at solver rudder -30/+30 deg.")
    add(terms, "cl", [("alpha", ALPHA)], [d["damp"]["Clp"][a] for a in ALPHA], rate="roll", note="DAVE-ML Clp(alpha), multiplied by p*b/(2V).")
    add(terms, "cl", [("alpha", ALPHA)], [d["damp"]["Clr"][a] for a in ALPHA], rate="yaw", note="DAVE-ML Clr(alpha), multiplied by r*b/(2V).")

    # CM = Cm0(alpha,el) + q*c/(2V)*Cmq(alpha).  CG transfer is added by SimCore.
    cm_base = []
    for a in ALPHA:
        for es in ELEVATOR_SOLVER:
            cm_base.append(d["long"][-es, a][1])
    add(terms, "cm", [("alpha", ALPHA), ("elevator", ELEVATOR_SOLVER)], cm_base, note="DAVE-ML Cm0(alpha,el) at 35%-MAC MRC, sign-converted to solver elevator.")
    add(terms, "cm", [("alpha", ALPHA)], [d["damp"]["Cmq"][a] for a in ALPHA], rate="pitch", note="DAVE-ML Cmq(alpha), multiplied by q*c/(2V).")

    # CN = Cn0(alpha,beta) + dnda*dail + dndr*drdr + b/(2V)*(Cnp*p + Cnr*r).
    cn_base = []
    for a in ALPHA:
        for b in BETA_STATIC_SIGNED:
            _, cn0 = d["static"][abs(b), a]
            cn_base.append(cn0 if b >= 0 else -cn0)
    add(terms, "cn", [("alpha", ALPHA), ("beta", BETA_STATIC_SIGNED)], cn_base, note="DAVE-ML Cn0(alpha,|beta|), odd extension to negative beta on the source 5-degree |beta| knots.")
    cn_aileron = []
    cn_rudder = []
    for a in ALPHA:
        for b in BETA_SIGNED:
            _, _, dnda, dndr = d["lat"][b, a]
            cn_aileron.extend([dnda, -dnda])
            cn_rudder.extend([dndr, -dndr])
    add(terms, "cn", [("alpha", ALPHA), ("beta", BETA_SIGNED), ("aileron", AILERON_SOLVER)], cn_aileron, note="DAVE-ML dnda(alpha,beta)*dail at solver aileron -20/+20 deg.")
    add(terms, "cn", [("alpha", ALPHA), ("beta", BETA_SIGNED), ("rudder", RUDDER_SOLVER)], cn_rudder, note="DAVE-ML dndr(alpha,beta)*drdr at solver rudder -30/+30 deg.")
    add(terms, "cn", [("alpha", ALPHA)], [d["damp"]["Cnp"][a] for a in ALPHA], rate="roll", note="DAVE-ML Cnp(alpha), multiplied by p*b/(2V).")
    add(terms, "cn", [("alpha", ALPHA)], [d["damp"]["Cnr"][a] for a in ALPHA], rate="yaw", note="DAVE-ML Cnr(alpha), multiplied by r*b/(2V).")

    return "".join(terms)


def build_thrust(d: dict) -> str:
    rows = d["propulsion"]
    mach = sorted({f(r["mach"]) for r in rows})
    alt_ft = sorted({int(r["altitude_ft"]) for r in rows})
    lookup = {(f(r["mach"]), int(r["altitude_ft"])): (f(r["maximum_N"]), f(r["maximum_lbf"])) for r in rows}
    reference_lbf = lookup[(0.0, 0)][1]
    lines = []
    for alt in alt_ft:
        # The transcribed SI column is rounded to three decimals; normalize the
        # exact pound-force source column instead so the multipliers stay clean.
        multipliers = [lookup[(m, alt)][1] / reference_lbf for m in mach]
        altitude_m = alt * 0.3048
        lines.append(f"    - {{ altitude_m: {n(altitude_m)}, multiplier_lin: {seq(multipliers)} }}")
    return "\n".join(lines)


def build(output: pathlib.Path) -> None:
    d = load_data()
    mrc_offset_m = -(AERO_MRC_MAC - CG_MAC) * CHORD_M
    reference_lbf = f(next(row["maximum_lbf"] for row in d["propulsion"]
                           if f(row["mach"]) == 0.0 and int(row["altitude_ft"]) == 0))
    actuator = ACTUATORS_RAD_PER_S
    damping = DAMPING_S
    schedule = "\n".join(f"      - {{ dynamic_pressure_pa: {n(q)}, gain_multiplier_lin: {n(g)} }}" for q, g in GAIN_SCHEDULE)
    lateral_schedule = "\n".join(f"      - {{ dynamic_pressure_pa: {n(q)}, gain_multiplier_lin: {n(g)} }}" for q, g in LATERAL_GAIN_SCHEDULE)
    header = f"""# GENERATED by calibration/f16a/build_test_airframe.py. Do not hand-edit generated data.
# APPROXIMATE F-16 SUBSONIC RESEARCH/TEST FIXTURE -- NOT A FAITHFUL F-16A OR PRODUCTION AIRCRAFT.
# Sourced NESC mass properties/geometry; DAVE-ML (a la Garza) low-speed aerodynamic
# tables; NESC maximum-power deck over Mach 0-1.  Missing engine dynamics, actuator
# lag and flight-control gains are guessed/tuned for this fixture.  The aerodynamic
# model has no Mach dependence and is not validated for transonic/supersonic flight,
# high-alpha departure, stores or physical F-16 performance.
role: airframe
meta:
  schema_version: 1
  status: draft
  sources:
    - "NASA NESC F-16 check-case package, F16_S119_source / F16_prop.py: mass and inertia properties, 300 ft2 area, 30 ft span, 11.32 ft MAC, 25% MAC CG reference, and maximum-power deck (20,000 lbf static, Mach 0-1, 0-50,000 ft). Package URL: https://nescacademy.nasa.gov/workshop/FlightSim/2015/models/F16_package.zip; deck also transcribed in calibration/reference/F16_reference_additional_data/propulsion_nesc_reference.csv."
    - "Bruce Jackson, F-16 Subsonic Aerodynamics Model (a la Garza), DAVE-ML Mod K, 2011-01-28: https://www.daveml.org/examples/F16_aero.dml; based on Garza and Morelli, NASA TM-2003-212145. Values read from the supplemental transcriptions in calibration/reference/F16_reference_additional_data/ (static normal/lateral force, longitudinal/lateral control, damping)."
  estimates:
    - "thrust_lag_s={n(THRUST_LAG_S)} s is a guessed first-order engine spool lag, not from the NESC maximum-power deck. Only maximum power is modelled; idle, military/intermediate thrust, detailed fuel flow and Mach above 1 are out of scope."
    - "Actuator slew rates pitch={actuator['pitch']} rad/s, roll={actuator['roll']} rad/s, yaw={actuator['yaw']} rad/s are rounded values from the UMN low-fidelity research model, not the DAVE-ML aero source or a production F-16 actuator model; first-order actuator lag is omitted."
    - "Surface limits roll=20 deg, pitch=24 deg, yaw=30 deg are the DAVE-ML normalization/table limits used by the fixture; they are not claimed as production F-16 travel limits."
    - "The beta-squared normal-force factor in DAVE-ML CZ is approximated by multilinear interpolation of its sampled half-degree beta grid; all other tabulated terms use the source breakpoints."
    - "Generic FBW damping seconds pitch={damping['pitch']}, roll={damping['roll']}, yaw={damping['yaw']}; pitch gain schedule {GAIN_SCHEDULE}; lateral (roll/yaw damping only) gain schedule {LATERAL_GAIN_SCHEDULE}; load-factor law {LOAD_FACTOR}; angle-of-attack limiter {ANGLE_OF_ATTACK}. These are guessed/tuned test gains for SimCore's generic FBW, not F-16 FLCS laws or verified gain schedules."
    - "Fixed mass 9300 kg and fixed inertia at the NESC reference; no fuel burn, fuel-dependent inertia, CG schedule, stores or landing gear are modelled."
    - "The DAVE-ML aerodynamic coefficients are low-speed, gear-retracted, no-stores research data with no Mach dependence. The fixture uses them only as a subsonic test approximation and makes no transonic, supersonic or high-alpha departure-fidelity claim."
mass_kg: {n(MASS_KG)}
inertia: {{ x_kg_m2: {n(INERTIA['x_kg_m2'])}, y_kg_m2: {n(INERTIA['y_kg_m2'])}, z_kg_m2: {n(INERTIA['z_kg_m2'])}, xz_kg_m2: {n(INERTIA['xz_kg_m2'])} }}
maximum_thrust_n: {n(reference_lbf * 4.4482216152605)}
thrust_lag_s: {n(THRUST_LAG_S)}
propulsion_kind: jet
thrust_table:
  mach: {seq([0.0, 0.2, 0.4, 0.6, 0.8, 1.0])}
  rows:
{build_thrust(d)}
aerodynamics:
  reference: {{ area_m2: {n(AREA_M2)}, span_m: {n(SPAN_M)}, chord_m: {n(CHORD_M)} }}
  moment_reference: {{ x_m: {n(mrc_offset_m)}, y_m: 0.0, z_m: 0.0 }}
  surface_limits: {{ roll_deg: 20.0, pitch_deg: 24.0, yaw_deg: 30.0 }}
  alpha_range: {{ minimum_deg: -10.0, maximum_deg: 30.0 }}
  beta_range: {{ minimum_deg: -30.0, maximum_deg: 30.0 }}
  terms:
{build_aero(d)}control:
  mode: fbw
  actuators: {{ pitch_slew_rad_per_s: {n(actuator['pitch'])}, roll_slew_rad_per_s: {n(actuator['roll'])}, yaw_slew_rad_per_s: {n(actuator['yaw'])} }}
  damping: {{ pitch_s: {n(damping['pitch'])}, roll_s: {n(damping['roll'])}, yaw_s: {n(damping['yaw'])} }}
  gain_schedule:
{schedule}
  lateral_gain_schedule:
{lateral_schedule}
  load_factor: {{ maximum_lin: {n(LOAD_FACTOR['maximum_lin'])}, minimum_lin: {n(LOAD_FACTOR['minimum_lin'])}, knee_lin: {n(LOAD_FACTOR['knee_lin'])}, proportional_lin: {n(LOAD_FACTOR['proportional_lin'])}, integral_per_s: {n(LOAD_FACTOR['integral_per_s'])} }}
  angle_of_attack: {{ maximum_deg: {n(ANGLE_OF_ATTACK['maximum_deg'])}, minimum_deg: {n(ANGLE_OF_ATTACK['minimum_deg'])}, knee_lin: {n(ANGLE_OF_ATTACK['knee_lin'])}, gain_per_rad: {n(ANGLE_OF_ATTACK['gain_per_rad'])} }}
"""
    output.write_text(header, encoding="utf-8", newline="\n")
    print(f"wrote {output} ({output.stat().st_size} bytes)")


if __name__ == "__main__":
    target = pathlib.Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else DEFAULT_OUTPUT
    build(target)
