#!/usr/bin/env python3
"""External reference checks for f16a_nasa_reference. Model-to-model data only, no flight-test measurements."""
import json
import math
import pathlib
import re
import sys

HERE = pathlib.Path(__file__).resolve().parent
SLUG_KG, FOOT_M, LBF_N = 14.593903, 0.3048, 4.448222
SLUG_FT2 = SLUG_KG * FOOT_M ** 2


def trim_coefficients(trim, area_ft2):
    """Lift and drag coefficients of a level trim, using the atmosphere formulas of the UMN nlplant.c."""
    factor = 1 - 0.703e-5 * trim["altitude_ft"]
    density = 2.377e-3 * factor ** 4.14
    force = 0.5 * density * trim["true_airspeed_ft_s"] ** 2 * area_ft2
    alpha = math.radians(trim["alpha_deg"])
    weight = trim["mass_slug"] * trim["gravity_ft_s2"]
    return (weight - trim["thrust_lbf"] * math.sin(alpha)) / force, trim["thrust_lbf"] * math.cos(alpha) / force


def main():
    reference = json.loads((HERE / "reference.json").read_text(encoding="utf-8"))
    nesc = reference["nesc"]
    draft = (HERE / "f16a_nasa_reference.yaml").read_text(encoding="utf-8")
    failed = False
    for key, expected in [("mass_kg", nesc["mass_slug"] * SLUG_KG),
                          ("x_kg_m2", nesc["ixx_slug_ft2"] * SLUG_FT2),
                          ("y_kg_m2", nesc["iyy_slug_ft2"] * SLUG_FT2),
                          ("z_kg_m2", nesc["izz_slug_ft2"] * SLUG_FT2)]:
        found = float(re.search(rf"\b{key}: ([0-9.]+)", draft).group(1))
        ok = abs(found - expected) <= 0.0001 * expected
        failed |= not ok
        print(f"draft {key} {found} source {expected:.1f} {'ok' if ok else 'FAIL'}")
    area, span, chord = nesc["area_ft2"] * FOOT_M ** 2, nesc["span_ft"] * FOOT_M, nesc["mac_ft"] * FOOT_M
    print(f"area {area:.4f} m2, span {span:.3f} m, MAC {chord:.4f} m, aspect ratio {span ** 2 / area:.3f}")
    print(f"Izx {nesc['izx_slug_ft2'] * SLUG_FT2:.1f} kg m2 (not expressible)")
    trim = reference["umn_low_fidelity_trim"]
    lift, drag = trim_coefficients(trim, nesc["area_ft2"])
    print(f"UMN low-fidelity trim: {trim['altitude_ft'] * FOOT_M:.0f} m, {trim['true_airspeed_ft_s'] * FOOT_M:.1f} m/s, "
          f"thrust {trim['thrust_lbf'] * LBF_N:.0f} N, CL {lift:.4f}, CD {drag:.4f}, L/D {lift / drag:.2f}")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
