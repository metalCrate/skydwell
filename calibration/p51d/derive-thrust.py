#!/usr/bin/env python3
"""Rebuild the thrust table of p51d_mustang.yaml.

Sourced: brake horsepower and indicated airspeed of the WEP climb, TSCEP5E-1908 (see TARGETS.md).
Derived: the low-Mach columns, from an effective efficiency (propeller plus exhaust thrust) that rises linearly
with altitude. Its two end values were fitted to the climb rates, so climb is calibration and not validation.
Estimated: the columns at higher Mach, carried over from the first draft, which match the level speeds.
"""
import math
import pathlib
import re

HERE = pathlib.Path(__file__).resolve().parent
AIRFRAME = HERE / "p51d_mustang.yaml"
MAXIMUM_THRUST_N = 21000
MACH = [0.0, 0.20, 0.30, 0.45, 0.60, 0.70, 0.80]
EFFICIENCY_SEA_LEVEL, EFFICIENCY_HIGH, HIGH_ALTITUDE_M = 0.76, 0.91, 7620

# altitude m: BHP, indicated airspeed mph. 7925 and 12800 m are interpolated and extrapolated from their neighbors.
CLIMB = {0: (1780, 165), 1463: (1730, 165), 3048: (1470, 165), 4572: (1232, 159.5), 4877: (1580, 158.5),
         5791: (1500, 158), 6096: (1455, 158), 7620: (1225, 156.5), 7925: (1185, 155.5), 9144: (1025, 151.5),
         10668: (855, 146.5), 12192: (700, 141.5), 12680: (650, 141.5), 12800: (638, 141.5)}

# First-draft multipliers, the base for the columns kept as they were.
BASE = {0: [1.000, 0.705, 0.497, 0.347, 0.251, 0.189, 0.131], 3048: [0.790, 0.587, 0.458, 0.345, 0.274, 0.209, 0.140],
        4572: [0.660, 0.502, 0.386, 0.301, 0.242, 0.185, 0.125], 6096: [0.690, 0.620, 0.471, 0.313, 0.236, 0.180, 0.120],
        7925: [0.570, 0.503, 0.388, 0.290, 0.234, 0.188, 0.122], 10668: [0.400, 0.337, 0.266, 0.195, 0.158, 0.124, 0.081],
        12800: [0.240, 0.214, 0.165, 0.121, 0.096, 0.075, 0.050]}


def interpolate(x, xs, ys):
    if x <= xs[0]:
        return ys[0]
    for i in range(1, len(xs)):
        if x <= xs[i]:
            return ys[i - 1] + (ys[i] - ys[i - 1]) * (x - xs[i - 1]) / (xs[i] - xs[i - 1])
    return ys[-1]


def atmosphere(altitude):
    """International standard atmosphere up to 20 km: speed of sound and pressure."""
    temperature = max(288.15 - 0.0065 * altitude, 216.65)
    pressure = 101325 * (max(288.15 - 0.0065 * min(altitude, 11000), 216.65) / 288.15) ** 5.25588
    if altitude > 11000:
        pressure *= math.exp(-9.80665 * (altitude - 11000) / (287.05287 * 216.65))
    return math.sqrt(1.4 * 287.05287 * temperature), pressure


def true_airspeed(altitude, cas):
    sound, pressure = atmosphere(altitude)
    impact = 101325 * ((1 + 0.2 * (cas / 340.294) ** 2) ** 3.5 - 1)
    return sound * math.sqrt(5 * ((impact / pressure + 1) ** (2 / 7) - 1))


def row(altitude):
    bhp, ias = CLIMB[altitude]
    speed = true_airspeed(altitude, ias * 0.44704)
    mach = speed / atmosphere(altitude)[0]
    efficiency = interpolate(altitude, [0, HIGH_ALTITUDE_M], [EFFICIENCY_SEA_LEVEL, EFFICIENCY_HIGH])
    needed = efficiency * bhp * 745.7 / speed / MAXIMUM_THRUST_N
    altitudes = sorted(BASE)
    values = [interpolate(altitude, altitudes, [BASE[a][i] for a in altitudes]) for i in range(len(MACH))]
    # The two columns around the climb Mach number follow constant power, scaled so the line between them
    # passes through the needed value. Below Mach 0.3 the columns at 0.45 and above are left alone.
    low, high = (1, 2) if mach <= MACH[2] else (2, 3)
    shape = [needed * mach / MACH[i] for i in (low, high)]
    scale = needed / interpolate(mach, [MACH[low], MACH[high]], shape)
    for i in ([1, 2] if high == 2 else [1, 2, 3]):
        values[i] = scale * needed * mach / MACH[i]
    return values


def main():
    lines = ["thrust_table:", f"  mach: [{', '.join(f'{m:.2f}' for m in MACH)}]", "  rows:"]
    for altitude in CLIMB:
        lines.append(f"    - {{ altitude_m: {altitude}, multiplier_lin: [{', '.join(f'{v:.3f}' for v in row(altitude))}] }}")
    text = AIRFRAME.read_text(encoding="utf-8")
    text, count = re.subn(r"thrust_table:\n.*?(?=control:\n)", "\n".join(lines) + "\n", text, flags=re.S)
    if count != 1:
        raise SystemExit("The airframe file has no single thrust table to replace.")
    AIRFRAME.write_text(text, encoding="utf-8", newline="\n")
    print("\n".join(lines))


if __name__ == "__main__":
    main()
