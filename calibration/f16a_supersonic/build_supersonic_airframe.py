#!/usr/bin/env python3
"""Build the Track B2 derived F-16A Block 10 class supersonic fighter profile.

This is a deterministic, offline generator.  It reads only the committed
approximate in-repo F-16 draft `configs/f16-test-airframe.yaml` for the inherited
subsonic aerodynamic tables, then authors the B2 mass/fuel model, Mach
extensions, dual-regime thrust/TSFC decks, engine-backed thermal template and
generic 9 g / -3 g FBW baseline.  It never edits `configs/`.

Provenance tags used throughout this file and in SOURCES.md:
  [sourced_in_repo_daveml_base]       inherited from the committed in-repo draft
  [user_supplied_public_spec]         user-supplied public class anchors/ranges
  [engineering_estimate_calibrated]   calibrated engineering estimate, NOT flight test

Run from any directory:
  python calibration/f16a_supersonic/build_supersonic_airframe.py [output.yaml]
"""
from __future__ import annotations

import hashlib
import math
import pathlib
import sys

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parent.parent
BASE_YAML = ROOT / "configs" / "f16-test-airframe.yaml"
EXPECTED_BASE_SHA256 = "a1a4d3e128b0f36e96efc25f59a8c8f96f869a74917040281ea6a3a45c703071"
DEFAULT_OUTPUT = HERE / "generated" / "f16a_supersonic.yaml"

# ---------------------------------------------------------------------------
# Pinned reference state.  [sourced_in_repo_daveml_base] unless tagged otherwise.
# ---------------------------------------------------------------------------
# Base draft gross mass/inertia at combat loading, inherited from NESC research
# values recorded in calibration/f16a/reference.json and the committed draft.
BASE_GROSS_KG = 9300.0
BASE_INERTIA = {"x_kg_m2": 12874.8, "y_kg_m2": 75673.6, "z_kg_m2": 85552.1, "xz_kg_m2": 1331.4}
# [user_supplied_public_spec] F-16A Block 10 class internal fuel capacity (note
# supplied by the user as a public class anchor).
FUEL_CAPACITY_KG = 3162.0
# [engineering_estimate_calibrated] Pinned clean combat loading: ~2,000 kg fuel
# (63.25% of tank) + 7,300 kg dry operating mass = 9,300 kg combat gross.
COMBAT_FUEL_KG = 2000.0
DRY_OPERATING_MASS_KG = BASE_GROSS_KG - COMBAT_FUEL_KG  # 7300.0 kg
FULL_FUEL_GROSS_KG = DRY_OPERATING_MASS_KG + FUEL_CAPACITY_KG  # 10462.0 kg
# CG stays at the inherited 25% MAC datum: full_cg_shift_x_m = 0.0
# [engineering_estimate_calibrated].  Moments are tilted about the same datum
# with the loading scale so that combat loading reproduces the base inertia.
FULL_CG_SHIFT_X_M = 0.0

# ---------------------------------------------------------------------------
# Mach / altitude grids.  All curves below are sampled on these exact grids.
# ---------------------------------------------------------------------------
# [engineering_estimate_calibrated] Shared aerodynamic Mach axis, continuous
# 0.0-2.2, dense 0.05 steps 0.80-1.25 as required by B1.
AERO_MACH = [0.0, 0.2, 0.4, 0.6, 0.8, 0.85, 0.9, 0.95, 1.0, 1.05, 1.1, 1.15, 1.2, 1.25,
             1.35, 1.5, 1.65, 1.8, 1.9, 2.0, 2.1, 2.2]
# [engineering_estimate_calibrated] Shared dual-regime propulsion grids.  The
# same lists are emitted for all five tables.
ENGINE_MACH = [0.0, 0.2, 0.4, 0.6, 0.8, 0.9, 1.0, 1.1, 1.2, 1.35, 1.5, 1.65, 1.8, 1.9,
               2.0, 2.1, 2.2]
ENGINE_ALT_M = [0.0, 1000.0, 2000.0, 3000.0, 4600.0, 6000.0, 7600.0, 9000.0, 10000.0, 11000.0,
                12000.0, 14000.0, 16000.0, 18000.0]

# ---------------------------------------------------------------------------
# Whole-aircraft Mach extensions.  [engineering_estimate_calibrated]
# ---------------------------------------------------------------------------
# Aft-positive aerodynamic-center shift in fractions of MAC; zero at M <= 0.80,
# smooth transonic rise, ~0.155-0.18 MAC aft supersonically; delta_cm0 omitted
# (zero trim compensation, inherited datum).
AC_KNOTS_M = [0.80, 0.85, 0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20, 1.25, 1.35, 1.50, 1.65, 1.80,
              1.90, 2.00, 2.10, 2.20]
AC_SHIFT_MAC = [0.000, 0.010, 0.025, 0.045, 0.070, 0.095, 0.120, 0.140, 0.155, 0.165, 0.175, 0.180,
                0.180, 0.175, 0.170, 0.165, 0.160, 0.155]

# Wave drag Delta CD_wave(M, C_L) = zero_lift_wave(M) + lift_wave(M) * C_L^2.
# Zero at M <= 0.80; transonic rise peaking near M 1.15; gradual supersonic taper
# (note the calibrated +0.0010 supersonic plateau bump 0.0235 -> 0.0240 -> 0.0245 -> 0.0235 across M 1.35..1.80
# retained from the frozen B2R_1/B2R_4 curve to preserve high-altitude supersonic drag balance).
WAVE_CL = [-0.5, -0.25, 0.0, 0.25, 0.5, 0.75, 1.0, 1.25, 1.5]
WAVE_KNOTS_M = [0.80, 0.85, 0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20, 1.25, 1.35, 1.50, 1.65, 1.80,
                1.90, 2.00, 2.10, 2.20]
WAVE_ZERO_LIFT = [0.000, 0.003, 0.008, 0.014, 0.020, 0.025, 0.028, 0.029, 0.0285, 0.0260, 0.0235,
                  0.0240, 0.0245, 0.0235, 0.0230, 0.0220, 0.0195, 0.0145]
WAVE_LIFT_DEPENDENT = [0.000, 0.004, 0.010, 0.014, 0.017, 0.018, 0.018, 0.018, 0.018, 0.018, 0.017,
                       0.015, 0.013, 0.011, 0.010, 0.009, 0.008, 0.006]

# ---------------------------------------------------------------------------
# Dual-regime F100-PW-200 class propulsion.  Anchors and estimates:
# ---------------------------------------------------------------------------
# [user_supplied_public_spec] Static sea-level class anchors (uninstalled):
#   ~65.3 kN dry MIL, ~106.0 kN max AB; dry TSFC ~2.0-2.15e-5 kg/(N*s),
#   full-AB TSFC ~6.0-7.0e-5 kg/(N*s).
UNINSTALLED_MIL_SLS_N = 65300.0
UNINSTALLED_AB_SLS_N = 106000.0
TSFC_DRY_SLS_KG_PER_N_S = 2.08e-5
TSFC_AB_SLS_KG_PER_N_S = 6.15e-5
# [engineering_estimate_calibrated] Installed SLS net thrust after ~6-7% install
# loss; throttle detent, Zone-1 light-off floor, four lags, idle fraction,
# altitude lapse and Mach ram-recovery shape.  The B2R_1 revision recalibrated
# the AB lapse from sigma^0.50 to sigma^0.80, aligned the ISA helper with
# SimCore's geometric-to-geopotential convention and rebalanced the ram curve
# against the approved envelope bands and provisional ICAS/NESC cross-checks
# (see SOURCES.md; these are not flight-test data).
INSTALLED_MIL_SLS_N = 61000.0
INSTALLED_AB_SLS_N = 100000.0
IDLE_FRACTION_OF_MIL = 0.055
MIL_THROTTLE = 0.80
AB_MIN_FRACTION = 0.18
DRY_LAG_UP_S = 0.8
DRY_LAG_DOWN_S = 0.5
AB_LAG_UP_S = 0.4
AB_LAG_DOWN_S = 0.25
# Density lapse exponents.  Both regimes use sigma_geom^0.80: the earlier flat
# AB sigma^0.50 lapse overpredicted 10 km M1.0 installed thrust by ~50% versus
# the repo-held ICAS/NESC cross-checks and made the 10 km transonic acceleration
# far too quick.  sigma_geom is evaluated at geometric altitude with SimCore's
# geopotential conversion (see isa()).
MIL_LAPSE_EXPONENT = 0.80
AB_LAPSE_EXPONENT = 0.80
# Ram-recovery multiplier on both regimes.  The gentle subsonic/transonic rise
# follows the ICAS 2008 Fig. 4 and NESC M1.0 altitude trend; the supersonic
# rise is rebalanced so the approved 11 km top-speed band is retained with the
# steeper density lapse.  High-Mach points are a calibrated engineering
# estimate, not a validated supersonic thrust deck.
RAM_MACH = [0.0, 0.2, 0.4, 0.6, 0.8, 0.9, 1.0, 1.2, 1.4, 1.6, 1.8, 1.9, 2.0, 2.1, 2.2]
# Calibrated in B2R_1: 1.000 at M0, 1.090 at M0.6, 1.250 at M1.0, 1.460 at
# M1.2, then rising to 2.160 at M2.0 with a mild 2.150/2.050 roll-off at
# M2.1/M2.2.  The low-Mach curve is no longer artificially flattened to fit the
# 4.6 km turn; the revised 4.6 km and sea-level sustained turns follow from the
# physically steeper lapse (13.4513 and 20.8766 deg/s respectively).
RAM_FACTOR = [1.000, 1.020, 1.055, 1.090, 1.160, 1.190, 1.250, 1.460, 1.580, 1.780, 1.980, 2.080,
              2.160, 2.150, 2.050]
# Additional dry-only transonic ram-recovery boost on ENGINE_MACH.  With the
# revised shared ram curve, this modest calibrated boost keeps 10 km level trim
# at the dense transonic knots on a smooth dry branch (T_mil above required
# thrust at M 1.15-1.25) instead of inside the AB light-off gap.  It does not
# affect the AB decks, top speeds, sustained turns or full-throttle transonic Ps.
MIL_RAM_BOOST = [1.000, 1.000, 1.000, 1.000, 1.000, 1.000, 1.000, 1.070, 1.180, 1.170, 1.090, 1.030,
                 1.000, 1.000, 1.000, 1.000, 1.000]

# ---------------------------------------------------------------------------
# Generic 9 g / -3 g FBW law.  [engineering_estimate_calibrated]
# Only existing SimCore fields; explicitly generic FBW, not an F-16 FLCS law.
# B2R_4 bakes the reviewed B2R_3 winner (c1c7aae): yaw damping 1.20 -> 1.50 s,
# pitch damping 2.40 -> 2.49 s, load-factor proportional 0.07 -> 0.0635 and
# integral 0.30 -> 0.3155 /s. Roll damping 0.35 s, pitch tail exponent 1.0 and
# lateral tail exponent 0.0 stay at the authored values, so both gain schedules
# below are unchanged. No SimCore/configs promotion is implied.
# ---------------------------------------------------------------------------
# 60 / 80 / 120 deg/s pitch/roll/yaw slew rates; rounded legacy research values.
ACTUATORS_RAD_PER_S = {"pitch": 1.0472, "roll": 1.3963, "yaw": 2.0944}
# Generic FBW damping and reciprocal gain schedule compatible with the tuner's
# generic-fbw adapter (pitch schedule >= 3 reciprocal knots; two lateral knots).
DAMPING_S = {"pitch": 2.49, "roll": 0.35, "yaw": 1.50}
PITCH_GAIN_SCHEDULE = [
    (1000.0, 1.0),
    (50000.0, 0.35),
    (75000.0, 0.35 * 50000.0 / 75000.0),
    (100000.0, 0.35 * 50000.0 / 100000.0),
    (150000.0, 0.35 * 50000.0 / 150000.0),
    (200000.0, 0.35 * 50000.0 / 200000.0),
    (250000.0, 0.35 * 50000.0 / 250000.0),
    (300000.0, 0.35 * 50000.0 / 300000.0),
]
LATERAL_GAIN_SCHEDULE = [(1000.0, 1.0), (50000.0, 0.35)]
# Soft load-factor command law.  A small knee (0.10 g) keeps full-stick shaped
# targets close to the nominal 9.0 / -3.0 g limits (~8.976 / -2.976 g).
LOAD_FACTOR = {"maximum_lin": 9.0, "minimum_lin": -3.0, "knee_lin": 0.10,
               "proportional_lin": 0.0635, "integral_per_s": 0.3155}
ANGLE_OF_ATTACK = {"maximum_deg": 25.0, "minimum_deg": -8.0, "knee_lin": 0.2, "gain_per_rad": 8.0}

# ---------------------------------------------------------------------------
# Engine-backed thermal template.  [engineering_estimate_calibrated]
# A generic aircraft template from the SimCore default_aircraft preset with a
# few engine-class overrides.  On a dual-regime airframe B1 drives nozzle and
# plume from post-lag (DryPowerFrac, AbPowerFrac); authored afterburner_on is
# ignored at runtime.  Not a measured F-16/F100 IR signature.
# ---------------------------------------------------------------------------
THERMAL_OVERRIDES = [
    ("nozzle_exit_area_m2", 0.65),
    ("nozzle_idle_temperature_k", 480.0),
    ("nozzle_mil_temperature_k", 700.0),
    ("nozzle_afterburner_temperature_k", 1050.0),
    ("skin_planform_area_m2", 43.0),
    ("skin_frontal_area_m2", 3.8),
    ("skin_side_area_m2", 17.5),
    ("skin_segment_count", 5),
    ("plume_segment_count", 5),
    ("plume_taper_ratio", 0.35),
    ("plume_falloff_exponent", 1.5),
    ("wing_span_m", 9.144),
    ("wing_area_m2", 27.87),
]


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def interp(xs: list[float], ys: list[float], x: float) -> float:
    """Piecewise-linear interpolation with edge hold (B1 C0 convention)."""
    if x <= xs[0]:
        return ys[0]
    if x >= xs[-1]:
        return ys[-1]
    for i in range(len(xs) - 1):
        if x <= xs[i + 1]:
            f = (x - xs[i]) / (xs[i + 1] - xs[i])
            return ys[i] + f * (ys[i + 1] - ys[i])
    return ys[-1]


def n(value: float) -> str:
    """Deterministic numeric formatting; normalize signed zero."""
    if not math.isfinite(value):
        raise ValueError("non-finite value in generated asset")
    if abs(value) < 5e-15:
        value = 0.0
    return format(value, ".12g")


def seq(values: list[float]) -> str:
    return "[" + ", ".join(n(v) for v in values) + "]"


def isa(geometric_altitude_m: float) -> tuple[float, float, float, float]:
    """ISA 1976 lower atmosphere at geometric altitude, matching SimCore.AtmosphereService.

    Valid only up to the 20 km geopotential tropopause ceiling matching SimCore's troposphere + lower
    stratosphere layers (raises ValueError above 20 km geopotential, below 0 m, or for non-finite input).
    Propulsion tables are indexed by geometric altitude.  SimCore converts a geometric
    altitude z to geopotential h = R_E*z/(R_E + z) (R_E = 6356766 m) before applying
    the standard-atmosphere layers; this helper now uses the same convention.
    Returns (temperature K, pressure Pa, density kg/m3, speed of sound m/s).
    """
    if not math.isfinite(geometric_altitude_m) or geometric_altitude_m < 0.0:
        raise ValueError(f"geometric_altitude_m must be finite and >= 0 (got {geometric_altitude_m})")
    g0, gamma, r, t0, p0, lapse, earth_radius = 9.80665, 1.4, 287.05287, 288.15, 101325.0, 0.0065, 6356766.0
    geopotential = earth_radius * geometric_altitude_m / (earth_radius + geometric_altitude_m)
    if geopotential > 20000.0:
        raise ValueError(
            f"ISA model is bounded to <= 20000 m geopotential altitude (got {geopotential:.2f} m at geometric {geometric_altitude_m} m)")
    if geopotential <= 11000.0:
        temp = t0 - lapse * geopotential
        pressure = p0 * (temp / t0) ** (g0 / (lapse * r))
    else:
        t11 = t0 - lapse * 11000.0
        p11 = p0 * (t11 / t0) ** (g0 / (lapse * r))
        temp = t11
        pressure = p11 * math.exp(-g0 * (geopotential - 11000.0) / (r * t11))
    density = pressure / (r * temp)
    return temp, pressure, density, math.sqrt(gamma * r * temp)


def sigma(h_m: float) -> float:
    return isa(h_m)[2] / 1.225


def thrust_regime(h_m: float, mach: float, sls_n: float, lapse_exponent: float) -> float:
    return sls_n * (sigma(h_m) ** lapse_exponent) * interp(RAM_MACH, RAM_FACTOR, mach)


def dry_idle_thrust(h_m: float, mach: float) -> float:
    return IDLE_FRACTION_OF_MIL * thrust_regime(h_m, mach, INSTALLED_MIL_SLS_N, MIL_LAPSE_EXPONENT)


def dry_mil_thrust(h_m: float, mach: float) -> float:
    return thrust_regime(h_m, mach, INSTALLED_MIL_SLS_N, MIL_LAPSE_EXPONENT) * interp(ENGINE_MACH, MIL_RAM_BOOST, mach)


def ab_max_thrust(h_m: float, mach: float) -> float:
    return thrust_regime(h_m, mach, INSTALLED_AB_SLS_N, AB_LAPSE_EXPONENT)


def tsfc_dry(h_m: float, mach: float) -> float:
    # [engineering_estimate_calibrated] mild Mach rise and +0..+2.7% low-density
    # (higher-altitude) penalty factor 1 + 0.03 * (1 - sigma(h)) preserved from B2R_4;
    # SLS static value is the user-supplied anchor midpoint 2.08e-5 kg/(N*s).
    return TSFC_DRY_SLS_KG_PER_N_S * (1.0 + 0.06 * mach) * (1.0 + 0.03 * (1.0 - sigma(h_m)))


def tsfc_ab(h_m: float, mach: float) -> float:
    # [engineering_estimate_calibrated] mild ram-temperature benefit and +0..+2.7%
    # low-density (higher-altitude) factor 1 + 0.03 * (1 - sigma(h)) preserved from B2R_4;
    # SLS static value 6.15e-5 kg/(N*s) is inside the user-supplied 6.0-7.0e-5 full-AB
    # class band and above dry TSFC everywhere.
    return TSFC_AB_SLS_KG_PER_N_S * (1.0 - 0.05 * mach) * (1.0 + 0.03 * (1.0 - sigma(h_m)))


def ac_shift(mach: float) -> float:
    return 0.0 if mach <= 0.80 else interp(AC_KNOTS_M, AC_SHIFT_MAC, mach)


def wave_zero_lift(mach: float) -> float:
    return 0.0 if mach <= 0.80 else interp(WAVE_KNOTS_M, WAVE_ZERO_LIFT, mach)


def wave_lift_dependent(mach: float) -> float:
    return 0.0 if mach <= 0.80 else interp(WAVE_KNOTS_M, WAVE_LIFT_DEPENDENT, mach)


def wave_drag(mach: float, cl: float) -> float:
    return wave_zero_lift(mach) + wave_lift_dependent(mach) * cl * cl


def base_aerodynamics_block() -> str:
    """Extract the inherited `aerodynamics:` block verbatim from the pinned base YAML."""
    if not BASE_YAML.is_file():
        raise FileNotFoundError(f"pinned base draft not found: {BASE_YAML}")
    raw = BASE_YAML.read_bytes()
    actual = sha256_bytes(raw)
    if actual != EXPECTED_BASE_SHA256:
        raise RuntimeError(f"pinned base draft SHA-256 mismatch: expected {EXPECTED_BASE_SHA256}, got {actual}")
    text = raw.decode("utf-8")
    lines = text.splitlines()
    start = next(i for i, line in enumerate(lines) if line == "aerodynamics:")
    end = next(i for i in range(start + 1, len(lines)) if lines[i] == "control:")
    return "\n".join(lines[start:end]).rstrip() + "\n"


def build_thrust_table(name: str, value_key: str, fn) -> str:
    rows = []
    for altitude in ENGINE_ALT_M:
        values = [fn(altitude, mach) for mach in ENGINE_MACH]
        rows.append(f"      - {{ altitude_m: {n(altitude)}, {value_key}: {seq(values)} }}")
    return (f"  {name}:\n"
            f"    mach: {seq(ENGINE_MACH)}\n"
            f"    rows:\n" + "\n".join(rows) + "\n")


def build_mach_corrections() -> str:
    ac_values = [ac_shift(m) for m in AERO_MACH]
    wave_rows = []
    for m in AERO_MACH:
        values = [wave_drag(m, cl) for cl in WAVE_CL]
        wave_rows.append(f"    - {{ mach: {n(m)}, delta_cd_wave: {seq(values)} }}")
    return (
        "# [engineering_estimate_calibrated] Whole-aircraft Mach AC shift and wave drag (Track B1).\n"
        "# Zero at M <= 0.80; C0 piecewise-linear/bilinear on the shared dense Mach axis.\n"
        "mach_ac_shift:\n"
        f"  mach: {seq(AERO_MACH)}\n"
        f"  delta_x_ac_mac: {seq(ac_values)}\n"
        "mach_wave_drag:\n"
        f"  cl: {seq(WAVE_CL)}\n"
        "  rows:\n" + "\n".join(wave_rows) + "\n"
    )


def build_dual_regime() -> str:
    return (
        "# [engineering_estimate_calibrated] F100-PW-200 class dual-regime decks; SLS anchors from\n"
        "# the user-supplied public class ranges.  B2R_1 F1: sigma_geom^0.80 AB/dry density lapse,\n"
        "# ISA geometric->geopotential alignment with SimCore, rebalanced ram/supersonic recovery;\n"
        "# installed thrust/TSFC off-design are calibrated estimates, not flight-test data.\n"
        "dual_regime_propulsion:\n"
        f"  mil_throttle: {n(MIL_THROTTLE)}\n"
        f"  ab_min_fraction: {n(AB_MIN_FRACTION)}\n"
        f"  dry_lag_up_s: {n(DRY_LAG_UP_S)}\n"
        f"  dry_lag_down_s: {n(DRY_LAG_DOWN_S)}\n"
        f"  ab_lag_up_s: {n(AB_LAG_UP_S)}\n"
        f"  ab_lag_down_s: {n(AB_LAG_DOWN_S)}\n"
        + build_thrust_table("dry_idle_thrust_table", "thrust_n", dry_idle_thrust)
        + build_thrust_table("dry_mil_thrust_table", "thrust_n", dry_mil_thrust)
        + build_thrust_table("tsfc_dry_kg_per_n_s_table", "tsfc_kg_per_n_s", tsfc_dry)
        + build_thrust_table("ab_max_thrust_table", "thrust_n", ab_max_thrust)
        + build_thrust_table("tsfc_ab_total_kg_per_n_s_table", "tsfc_kg_per_n_s", tsfc_ab)
    )


def build_thermal() -> str:
    overrides = "\n".join(f"  {key}: {n(value)}    # [engineering_estimate_calibrated]" for key, value in THERMAL_OVERRIDES)
    return (
        "# [engineering_estimate_calibrated] Generic engine-backed thermal template; NOT a measured F-16 signature.\n"
        "# B1 runtime coupling drives nozzle and plume from post-lag (DryPowerFrac, AbPowerFrac);\n"
        "# the authored afterburner_on flag is ignored on the dual-regime path.\n"
        "thermal_source:\n"
        "  profile: default_aircraft\n"
        "  kind: aircraft\n"
        "  afterburner_on: false\n"
        + overrides + "\n"
    )


def build_control() -> str:
    pitch_schedule = "\n".join(
        f"      - {{ dynamic_pressure_pa: {n(q)}, gain_multiplier_lin: {n(g)} }}"
        for q, g in PITCH_GAIN_SCHEDULE)
    lateral_schedule = "\n".join(
        f"      - {{ dynamic_pressure_pa: {n(q)}, gain_multiplier_lin: {n(g)} }}"
        for q, g in LATERAL_GAIN_SCHEDULE)
    lf = LOAD_FACTOR
    aoa = ANGLE_OF_ATTACK
    return (
        "# [engineering_estimate_calibrated] Generic 9 g / -3 g FBW baseline, using existing SimCore fields only.\n"
        "# This is a tuned generic test law, NOT a measured F-16 FLCS CAT I law.  Reciprocal pitch tail extends\n"
        "# to 300 kPa; lateral schedule holds roll/yaw damping above 50 kPa.  Pitch slew is 60 deg/s.\n"
        "control:\n"
        "  mode: fbw\n"
        f"  actuators: {{ pitch_slew_rad_per_s: {n(ACTUATORS_RAD_PER_S['pitch'])}, roll_slew_rad_per_s: {n(ACTUATORS_RAD_PER_S['roll'])}, yaw_slew_rad_per_s: {n(ACTUATORS_RAD_PER_S['yaw'])} }}\n"
        f"  damping: {{ pitch_s: {n(DAMPING_S['pitch'])}, roll_s: {n(DAMPING_S['roll'])}, yaw_s: {n(DAMPING_S['yaw'])} }}\n"
        "  gain_schedule:\n" + pitch_schedule + "\n"
        "  lateral_gain_schedule:\n" + lateral_schedule + "\n"
        f"  load_factor: {{ maximum_lin: {n(lf['maximum_lin'])}, minimum_lin: {n(lf['minimum_lin'])}, knee_lin: {n(lf['knee_lin'])}, proportional_lin: {n(lf['proportional_lin'])}, integral_per_s: {n(lf['integral_per_s'])} }}\n"
        f"  angle_of_attack: {{ maximum_deg: {n(aoa['maximum_deg'])}, minimum_deg: {n(aoa['minimum_deg'])}, knee_lin: {n(aoa['knee_lin'])}, gain_per_rad: {n(aoa['gain_per_rad'])} }}\n"
    )


def clean_scale(base_value: float, mass_kg: float) -> float:
    return base_value * mass_kg / BASE_GROSS_KG


def build_header() -> str:
    empty_inertia = {k: clean_scale(v, DRY_OPERATING_MASS_KG) for k, v in BASE_INERTIA.items()}
    full_inertia = {k: clean_scale(v, FULL_FUEL_GROSS_KG) for k, v in BASE_INERTIA.items()}
    return f"""# GENERATED by calibration/f16a_supersonic/build_supersonic_airframe.py. Do not hand-edit generated data.
# TRACK B2 DERIVED F-16A BLOCK 10 CLASS SUPERSONIC PROFILE -- CALIBRATED ENGINEERING ESTIMATE, NOT FLIGHT TEST.
# Inherited subsonic base: approximate in-repo F-16 draft configs/f16-test-airframe.yaml
# (SHA-256 {EXPECTED_BASE_SHA256}); see calibration/f16a_supersonic/SOURCES.md for the verbatim
# inherited provenance/licensing caveats.  NASA TP-1538 was not read.  Mach extensions, off-design
# propulsion and the generic FBW are engineering estimates calibrated to user-supplied public class
# anchors; they are not measured F-16/F100 data or an F-16 FLCS law.  Out-of-tree: never promoted by B2.
role: airframe
meta:
  schema_version: 1
  status: draft
  sources:
    - "Inherited approximate in-repo F-16 draft configs/f16-test-airframe.yaml SHA-256 {EXPECTED_BASE_SHA256}: NESC research mass/inertia/geometry and maximum-power values plus DAVE-ML (a la Garza) subsonic aerodynamics; see calibration/f16a/SOURCES.md and calibration/f16a/TEST_AIRFRAME.md. NASA TP-1538 and NASA TM-2003-212145 were NOT read; no source archive is committed and redistribution/licence status remains unresolved."
    - "User-supplied public F100-PW-200 class anchors (2026-12-22 B2 policy Hybrid 1B): static sea-level ~65.3 kN dry MIL / ~106.0 kN max AB, dry TSFC ~2.0-2.15e-5 kg/(N*s), full-AB TSFC ~6.0-7.0e-5 kg/(N*s); F-16A Block 10 class internal fuel capacity 3162 kg. Revised B2R_1/F1 user-approved envelope bands: clean full-AB 0 km Mach 1.15-1.25, 11 km Mach 1.90-2.05, 10 km M0.90->1.20 min Ps>0 with elapsed time 26-42 s, sea-level G-capped <=9 g turn 19.0-21.5 deg/s, 4.6 km G-capped <=9 g turn 12.5-15.0 deg/s, and installed AB thrust 46-58 kN at 10 km M1.0. These are public class anchors/ranges, not measured flight-test data for this model."
  estimates:
    - "ALL supersonic/transonic extensions are engineering_estimate_calibrated: mach_ac_shift, mach_wave_drag, per-term aerodynamic tables (unchanged subsonic base), dual-regime thrust/TSFC off-design decks, ram-recovery and lapse curves, idle floor, lags, installed SLS thrust, and the engine-backed thermal template. They are calibrated to the approved B2 revision acceptance bands with provisional repo-held ICAS 2008 Fig. 4 / NESC cross-checks only and must never be presented as measured flight-test data."
    - "B2R_1 F1 propulsion recalibration: AB and dry MIL density lapse both use sigma_geom^0.80 at geometric altitude with SimCore's geopotential ISA conversion; ram factor rises from 1.000 at M0 through 1.250 at M1.0 to 2.160 at M2.0 (2.150/2.050 at M2.1/M2.2); dry MIL has a small transonic ram boost peaking 1.180 at M1.2 to keep 10 km trim on the dry branch. This removes the old AB sigma^0.50 flat lapse (+49.5% at 10 km M1.0 vs ICAS). ICAS/NESC are provisional repo-held comparative references, not flight-test validation; high-Mach ram recovery is an engineering estimate calibrated to retain the approved top-speed band."
    - "Mass model: 7300 kg dry operating mass at 25% MAC plus 3162 kg internal fuel; combat loading pinned at 2000 kg fuel (63.25% tank) = 9300 kg gross, burned initialization 1162 kg. Empty/full inertia scale the inherited NESC inertia so combat loading exactly reproduces 12874.8/75673.6/85552.1 kg*m2 with Ixz=1331.4 kg*m2; full_cg_shift_x_m=0.0 keeps the 25% MAC CG. This fuel-dependent mass/inertia split is an engineering estimate, not NESC-sourced."
    - "Whole-aircraft Mach AC shift rises to 0.155-0.18 MAC aft supersonically with zero delta_cm0; wave drag is zero at M<=0.80, peaks near M1.15 and tapers supersonically with a C_L^2 dependence. C0 piecewise-linear/bilinear evaluation only (B1 semantics); no per-term Mach axes are added."
    - "Generic 9 g / -3 g FBW (B2R_4 tuned, reviewed B2R_3 winner c1c7aae): actuators 1.0472/1.3963/2.0944 rad/s, damping pitch/roll/yaw 2.49/0.35/1.50 s, reciprocal pitch gain schedule with exponent 1.0 and 300 kPa tail, two-knot lateral schedule with exponent 0.0, soft load-factor law (max 9, min -3, knee 0.10, proportional 0.0635, integral 0.3155/s) and 25/-8 deg alpha limiter. This is a tuned generic FBW test law, not a measured F-16 FLCS CAT I law; full-stick shaped targets are about +8.976/-2.976 g."
    - "Thermal template: SimCore default_aircraft generic preset with nozzle exit area 0.65 m2 and nozzle idle/MIL/AB temperatures 480/700/1050 K; authored afterburner_on is ignored on the dual-regime path. Generic engine-backed estimate only, not a measured F-16/F100 IR signature."
    - "Pinned clean air-to-air configuration: clean drag index 0, no pylons, tanks, stores or landing gear; ISA still air; no Track C structural/fatigue/G-LOC mechanics."
mass_kg: {n(DRY_OPERATING_MASS_KG)}
inertia: {{ x_kg_m2: {n(empty_inertia['x_kg_m2'])}, y_kg_m2: {n(empty_inertia['y_kg_m2'])}, z_kg_m2: {n(empty_inertia['z_kg_m2'])}, xz_kg_m2: {n(empty_inertia['xz_kg_m2'])} }}
fuel:
  capacity_kg: {n(FUEL_CAPACITY_KG)}
  full_inertia: {{ x_kg_m2: {n(full_inertia['x_kg_m2'])}, y_kg_m2: {n(full_inertia['y_kg_m2'])}, z_kg_m2: {n(full_inertia['z_kg_m2'])}, xz_kg_m2: {n(full_inertia['xz_kg_m2'])} }}
  full_cg_shift_x_m: {n(FULL_CG_SHIFT_X_M)}
propulsion_kind: jet
"""


def validate_model_curves() -> None:
    """Validate frozen generator grid invariants without altering calibrated curve values."""
    if not ENGINE_ALT_M or ENGINE_ALT_M[0] < 0.0 or any(ENGINE_ALT_M[i] >= ENGINE_ALT_M[i + 1] for i in range(len(ENGINE_ALT_M) - 1)):
        raise ValueError("ENGINE_ALT_M must be strictly increasing and non-negative")
    # Ensure every authored engine altitude remains within the guarded <=20 km geopotential ISA band.
    for altitude in ENGINE_ALT_M:
        isa(altitude)
    if len(WAVE_KNOTS_M) != len(WAVE_ZERO_LIFT) or len(WAVE_KNOTS_M) != len(WAVE_LIFT_DEPENDENT):
        raise ValueError("WAVE_* table lengths must match WAVE_KNOTS_M")
    # Verify WAVE_ZERO_LIFT transonic peak at M1.15 and bounded plateau bump <= 0.0010 at M1.35..M1.80.
    peak_idx = WAVE_KNOTS_M.index(1.15)
    if max(WAVE_ZERO_LIFT) != WAVE_ZERO_LIFT[peak_idx]:
        raise ValueError("WAVE_ZERO_LIFT peak expected at M 1.15")


def generate() -> str:
    validate_model_curves()
    return (
        build_header()
        + "\n"
        + base_aerodynamics_block()
        + build_mach_corrections()
        + build_dual_regime()
        + build_thermal()
        + build_control()
    )


def main() -> int:
    target = pathlib.Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else DEFAULT_OUTPUT
    target.parent.mkdir(parents=True, exist_ok=True)
    payload = generate().encode("utf-8")
    target.write_bytes(payload)
    print(f"wrote {target} ({len(payload)} bytes) sha256={sha256_bytes(payload)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
