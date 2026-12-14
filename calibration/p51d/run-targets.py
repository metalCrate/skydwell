#!/usr/bin/env python3
"""Run the P-51D draft against its target sheet. Targets are unverified; see TARGETS.md."""
import pathlib
import re
import subprocess
import tempfile

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parents[1]
SIMCLI = ["dotnet", "run", "--project", str(ROOT / "SimCli"), "-c", "Release", "--no-build", "--"]
PACK = "p51d_mustang.simdef"
KT = 0.514444
MPH = 0.44704

# altitude m, gross mass kg, level TAS m/s
LEVEL = [(0, 4400, 167.6), (1524, 4391, 177.0), (3048, 4382, 186.4), (4572, 4373, 183.7), (6096, 4364, 188.2),
         (7620, 4354, 195.8), (7925, 4350, 197.6), (9144, 4341, 191.8), (10668, 4323, 182.0)]
# altitude m, gross mass kg, climb IAS mph, rate m/s
CLIMB = [(0, 4427, 165.0, 18.3), (1463, 4416, 165.0, 18.3), (3048, 4404, 165.0, 14.9), (4572, 4392, 159.5, 11.6),
         (4877, 4391, 158.5, 16.26), (5791, 4383, 158.0, 16.26), (6096, 4382, 158.0, 15.49), (7620, 4368, 156.5, 12.07),
         (9144, 4354, 151.5, 8.64), (10668, 4336, 146.5, 5.08), (12192, 4311, 141.5, 1.651), (12680, 4300, 141.5, 0.508)]
# Effective efficiency is thrust times true airspeed over shaft power.
BHP = {0: 1780, 1463: 1730, 3048: 1470, 4572: 1232, 4877: 1580, 5791: 1500, 6096: 1455, 7620: 1225, 9144: 1025,
       10668: 855, 12192: 700, 12680: 650}
# gross mass kg, power-off stall IAS m/s
STALL = [(3629, 42.02), (4082, 45.15), (4536, 47.38)]
# altitude m, gross mass kg, IAS kt, load factor, degrees, low and high deg/s. The test weight is not reported.
ROLL = [(3048, 4037, 200, 1, 360, 71, 75), (3048, 4037, 220, 3, 180, 53, 55)]


def run(*arguments):
    return subprocess.run(SIMCLI + [str(a) for a in arguments], check=True, capture_output=True, text=True).stdout


def fields(line):
    return dict(re.findall(r"([a-z0-9.@-]+)=(\S+)", line))


def number(found, key):
    return float(found[key]) if found.get(key, "none") != "none" else None


def row(name, got, target, tolerance=None, percent=True):
    if got is None:
        print(f"{name:34} {'none':>8} {target:>8}   no solution")
        return
    error = 100 * (got - target) / target
    verdict = "" if tolerance is None else ("ok" if abs(error) <= tolerance else "FAIL")
    print(f"{name:34} {got:8.1f} {target:8.1f} {error:+6.1f}% {verdict}")


def main():
    with tempfile.TemporaryDirectory() as work:
        packs = pathlib.Path(work) / "packs"
        source = pathlib.Path(work) / "source"
        source.mkdir()
        (source / "p51d_mustang.yaml").write_bytes((HERE / "p51d_mustang.yaml").read_bytes())
        run("bake-configs", source, packs)

        def performance(mass, point):
            header, line = run("performance", packs, PACK, mass, point).splitlines()
            return fields(header), fields(line)

        for altitude, mass, target in LEVEL:
            _, line = performance(mass, altitude)
            row(f"level TAS m/s @ {altitude} m", number(line, "level-tas-mps"), target, 3)
        for altitude, mass, ias, target in CLIMB:
            cas = f"{ias * MPH:.2f}"
            _, line = performance(mass, f"{altitude}@{cas}")
            got = number(line, f"climb-at-{cas}-cas-mps")
            # The ceiling rates are near zero, so a percentage tolerance does not apply to them.
            row(f"climb m/s @ {altitude} m", got, target, 8 if target > 4 else None)
            thrust, speed = number(line, "thrust-n"), number(line, "climb-tas-mps")
            print(f"    thrust {thrust:.0f} N, drag {line['drag-n']} N, {BHP[altitude]} BHP, efficiency "
                  f"{thrust * speed / (BHP[altitude] * 745.7):.3f}, alpha {line['climb-alpha-deg']} deg, "
                  f"elevator {line['climb-elevator-pct']}%, best climb {line.get('best-climb-mps')} m/s")
        for mass, target in STALL:
            _, line = performance(mass, 0)
            row(f"stall CAS m/s @ {mass} kg", number(line, "stall-cas-mps"), target, 3)
            print(f"    elevator needed {line.get('stall-elevator-pct')}%, slowest trim {line.get('min-trim-cas-mps')} m/s")
        header, line = performance(4300, 0)
        row("service ceiling m @ 4300 kg", number(header, "service-ceiling-m"), 12680)
        row("absolute ceiling m @ 4300 kg", number(header, "absolute-ceiling-m"), 12923)
        row("max lift-to-drag", number(header, "max-lift-to-drag"), 14.6)
        row("sustained turn deg/s (info only)", number(line, "turn-deg-per-s"), 17.0)
        for altitude, mass, kt, load, angle, low, high in ROLL:
            *trace, summary = run("roll", packs, PACK, mass, altitude, f"{kt * KT:.2f}", load, angle, "trace").splitlines()
            (HERE / f"roll-{kt}kt-{load}g.csv").write_text("\n".join(trace) + "\n", encoding="utf-8", newline="\n")
            out = fields(summary)
            got = number(out, "average-roll-deg-per-s")
            print(f"    peak {out.get('peak-roll-deg-per-s')} deg/s, {out.get('time-s')} s")
            verdict = "no solution" if got is None else ("ok" if low <= got <= high else "FAIL")
            print(f"roll deg/s {kt} kt {load} g {angle} deg: {got} (target {low}-{high}) {verdict}")


if __name__ == "__main__":
    main()
