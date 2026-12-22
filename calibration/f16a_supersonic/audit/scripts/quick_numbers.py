"""Root audit quick recomputations for Track B2. Read-only over tracked files."""
import math, re, json, pathlib

ROOT = pathlib.Path(__file__).resolve().parents[4]
G0 = 9.80665
R = 287.05287
GAMMA = 1.4
R_EARTH = 6356766.0
RHO0 = 1.225

def isa_from_geometric(z_m):
    """ISA 1976 to 20 km; input geometric m, convert to geopotential as model does."""
    h = R_EARTH * z_m / (R_EARTH + z_m)
    if h <= 11000.0:
        T = 288.15 - 0.0065 * h
        p = 101325.0 * (T / 288.15) ** 5.255877
    else:
        T11 = 216.65
        p11 = 101325.0 * (T11 / 288.15) ** 5.255877
        T = T11
        p = p11 * math.exp(-G0 * (h - 11000.0) / (R * T))
    rho = p / (R * T)
    a = math.sqrt(GAMMA * R * T)
    return {"z": z_m, "h": h, "T": T, "p": p, "rho": rho, "a": a}

# 1) Transonic table from committed report
rows = []
for line in (ROOT / "calibration/f16a_supersonic/ENVELOPE_ACCEPTANCE.md").read_text(encoding="utf-8").splitlines():
    m = re.match(r"\|\s*(\d+)\s*\|\s*([\d.]+)\s*\|\s*([\d.]+)\s*\|\s*([\d.]+)\s*\|\s*([\d.]+)\s*\|\s*([\d.]+)\s*\|", line)
    if m:
        rows.append({"i": int(m.group(1)), "M": float(m.group(2)), "V": float(m.group(3)), "Ps": float(m.group(4)), "alpha": float(m.group(5)), "elev": float(m.group(6))})
assert len(rows) == 31, len(rows)
W = 9300.0 * G0
# excess thrust along path: T cos(alpha) - D = W sin(gamma) + m dV/dt ... at constant alt level Ps = (T cos a - D) V / W approximately.
# dt and average Ps from energy height: dHe = (V2^2 - V1^2)/(2g); dt = sum dHe * 0.5*(1/Ps1+1/Ps2)
dts = []
for i in range(len(rows) - 1):
    r1, r2 = rows[i], rows[i + 1]
    dHe = (r2["V"] ** 2 - r1["V"] ** 2) / (2 * G0)
    dt = dHe * 0.5 * (1 / r1["Ps"] + 1 / r2["Ps"])
    dts.append(dt)
dt_total = sum(dts)
dHe_total = sum((rows[i + 1]["V"] ** 2 - rows[i]["V"] ** 2) / (2 * G0) for i in range(len(rows) - 1))
Ps_min = min(rows, key=lambda r: r["Ps"])
Ps_max = max(rows, key=lambda r: r["Ps"])
# time-weighted average Ps using trapezoid in t: each interval has average Ps ~ dHe/dt (harmonic-like), total = dHe_total/dt_total
print("Transonic rows:", len(rows))
print(f"dt_total={dt_total:.9f} s; dHe_total={dHe_total:.4f} m; mean Ps (dHe/dt)={dHe_total/dt_total:.6f} m/s; overall range {min(r['Ps'] for r in rows):.6f}..{max(r['Ps'] for r in rows):.6f}")
print(f"min Ps row M={Ps_min['M']:.3f} V={Ps_min['V']:.3f} Ps={Ps_min['Ps']:.4f}; max Ps M={Ps_max['M']:.3f} Ps={Ps_max['Ps']:.4f}")
print("M      V        Ps       T_req_W*Ps/V [kN]")
for r in rows:
    if round(r["M"] * 100) in (90, 95, 100, 105, 110, 115, 120):
        print(f"{r['M']:.2f}  {r['V']:8.3f} {r['Ps']:8.4f}  {W * r['Ps'] / r['V'] / 1000:8.3f}")
# arithmetic mean and time-weighted mean via trapezoid of Ps over t interval (midpoint approx dHe/dt)
tweights = [dt / dt_total for dt in dts]
harmonic_intervals = [dHe / dt for dHe, dt in zip([(rows[i + 1]["V"] ** 2 - rows[i]["V"] ** 2) / (2 * G0) for i in range(len(rows) - 1)], dts)]
ps_avg_time = sum(0.5 * (dts[i] / dt_total) * (rows[i]["Ps"] + rows[i + 1]["Ps"]) for i in range(len(rows) - 1))
print(f"trapezoid time-average Ps from sample endpoints = {ps_avg_time:.6f} m/s")
print(f"arithmetic mean of 31 Ps samples = {sum(r['Ps'] for r in rows)/len(rows):.6f} m/s")

# 2) Parse generated asset thrust tables and RAM; independent recompute
text = (ROOT / "calibration/f16a_supersonic/generated/f16a_supersonic.yaml").read_text(encoding="utf-8")
def block_lines(name, nextname):
    start = text.index(name + ":")
    end = text.index(nextname + ":", start + len(name))
    return text[start:end]

# extract ab_max_thrust_table row for alt 10000
ab = block_lines("  ab_max_thrust_table", "  tsfc_ab_total_kg_per_n_s_table")
mach_line = re.search(r"mach:\s*\[([^\]]+)\]", ab).group(1)
ab_mach = [float(x) for x in mach_line.split(",")]
rowm = re.search(r"altitude_m:\s*10000,\s*thrust_n:\s*\[([^\]]+)\]", ab)
ab_10k = [float(x) for x in rowm.group(1).split(",")]
print("\nAB max thrust at 10 km [N]:", dict(zip(ab_mach, ab_10k)))
# RAM factors from generator
gen = (ROOT / "calibration/f16a_supersonic/build_supersonic_airframe.py").read_text(encoding="utf-8")
def py_list(name):
    m = re.search(re.escape(name) + r"\s*=\s*\[([^\]]+)\]", gen)
    return [float(x.strip()) for x in m.group(1).replace("\n", " ").split(",") if x.strip()]
ram_m = py_list("RAM_MACH")
ram_f = py_list("RAM_FACTOR")
print("RAM_MACH", ram_m)
print("RAM_FACTOR", ram_f)

def interp(xs, ys, x):
    if x <= xs[0]: return ys[0]
    if x >= xs[-1]: return ys[-1]
    for i in range(len(xs) - 1):
        if xs[i] <= x <= xs[i + 1]:
            f = (x - xs[i]) / (xs[i + 1] - xs[i])
            return ys[i] + f * (ys[i + 1] - ys[i])
    raise ValueError

print("\nIndependent transonic budget (assume thrust along velocity, D=T-W*Ps/V):")
mach_budget = [0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20]
for M in mach_budget:
    r = min(rows, key=lambda row: abs(row["M"] - M))
    at = isa_from_geometric(10000.0)
    q = 0.5 * at["rho"] * r["V"] ** 2
    T = interp(ab_mach, ab_10k, M)
    excess = W * r["Ps"] / r["V"]
    D = T - excess
    CL = W / (q * 27.870912)
    print(f"M={M:.2f} q={q/1000:7.3f} kPa CL={CL:.4f} T={T/1000:6.2f} kN excess={excess/1000:6.2f} kN Dres={D/1000:6.2f} kN CD={D/(q*27.870912):.5f}")

# 3) q for tune spec scenarios
tune = (ROOT / "calibration/f16a_supersonic/f16a-supersonic.tune.yaml").read_text(encoding="utf-8")
scen = []
split = None
cur = None
for line in tune.splitlines():
    if re.match(r"^  train:", line): split = "train"; continue
    if re.match(r"^  holdout:", line): split = "holdout"; continue
    if re.match(r"^[a-z]", line): split = None
    m = re.match(r"\s+- id: (train|holdout)_(\S+)", line)
    if m and split:
        cur = {"split": split, "id": m.group(0).strip()[2:]}
        scen.append(cur); continue
    if cur is not None:
        m = re.match(r"\s+(altitude_m|mach|protocol|trim):\s*(\S+)", line)
        if m:
            cur[m.group(1)] = m.group(2) if m.group(1) in ("protocol", "trim") else float(m.group(2))
# fix id from split lines: actual id is after '- id: '
scen = []
cur = None
for line in tune.splitlines():
    m = re.match(r"\s+- id: (train|holdout)_(\S+)", line)
    if m:
        cur = {"split": m.group(1), "id": m.group(0).strip()[6:]}
        scen.append(cur); continue
    if cur is not None:
        m = re.match(r"\s+(altitude_m|mach|protocol|trim):\s*(\S+)", line)
        if m:
            cur[m.group(1)] = m.group(2) if m.group(1) in ("protocol", "trim") else float(m.group(2))
for s in scen:
    at = isa_from_geometric(s["altitude_m"])
    s["q_kpa"] = 0.5 * at["rho"] * (s["mach"] * at["a"]) ** 2 / 1000
    s["TAS"] = s["mach"] * at["a"]
print("\nTune scenarios:", len(scen), "train", sum(1 for s in scen if s["split"] == "train"), "holdout", sum(1 for s in scen if s["split"] == "holdout"))
for s in sorted(scen, key=lambda s: -s["q_kpa"]):
    print(f"{s['split']:7s} {s['id']:45s} alt={s['altitude_m']:6.0f} M={s['mach']:.2f} q={s['q_kpa']:6.2f} kPa")
print("max q =", max(s["q_kpa"] for s in scen))
# q at 4.6 km M0.7541 and M0.9; SL top q
for alt, M in [(4600.0, 0.7541), (4600.0, 0.90), (0.0, 1.1752), (11000.0, 2.0260), (11000.0, 2.20)]:
    at = isa_from_geometric(alt)
    q = 0.5 * at["rho"] * (M * at["a"]) ** 2 / 1000
    print(f"q alt={alt:.0f} M={M:.4f}: TAS={M*at['a']:.3f} q={q:.4f} kPa a={at['a']:.3f} rho={at['rho']:.4f}")
