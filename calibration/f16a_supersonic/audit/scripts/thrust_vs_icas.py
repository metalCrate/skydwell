import re, pathlib
ROOT = pathlib.Path(__file__).resolve().parents[4]
g = (ROOT / "calibration/f16a_supersonic/generated/f16a_supersonic.yaml").read_text(encoding="utf-8")
seg = g[g.index("  ab_max_thrust_table"):g.index("  tsfc_ab_total_kg_per_n_s_table")]
eng_m = [float(x) for x in re.search(r"mach:\s*\[([^\]]+)\]", seg).group(1).split(",")]
rows = []
for line in seg.splitlines():
    m = re.search(r"altitude_m:\s*([\d.]+),\s*thrust_n:\s*\[([^\]]+)\]", line)
    if m:
        rows.append((float(m.group(1)), [float(x) for x in m.group(2).split(",")]))
def interp(xs, ys, x):
    if x <= xs[0]: return ys[0]
    if x >= xs[-1]: return ys[-1]
    for i in range(len(xs) - 1):
        if xs[i] <= x <= xs[i + 1]:
            f = (x - xs[i]) / (xs[i + 1] - xs[i]); return ys[i] + f * (ys[i + 1] - ys[i])
def Tmodel(alt, M):
    return interp([a for a, _ in rows], [interp(eng_m, T, M) for _, T in rows], alt) / 1000
icas = {0: 126.77, 10000: 104.53, 20000: 80.07, 30000: 57.83, 40000: 37.81}
print("M1.0 installed AB thrust, model vs repo-held ICAS 2008 Fig.4 visual estimate (kN)")
for ft, k in icas.items():
    alt = ft * 0.3048
    tm = Tmodel(alt, 1.0)
    print(f"{ft:6d} ft ({alt:8.1f} m): model={tm:6.2f}  ICAS={k:6.2f}  ratio={tm/k:.3f}  diff={tm-k:+6.2f}")
print("\nOther Mach at ~30k ft (9144 m) and ~10 km (10000 m):")
for alt, label in [(9144, "30k ft"), (10000, "10 km")]:
    print(label, {M: round(Tmodel(alt, M), 2) for M in (0.9, 1.0, 1.1, 1.2, 1.4, 1.8)})
