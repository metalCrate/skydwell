"""Root audit: drag decomposition and thrust-lapse sensitivity for 10 km transonic gate."""
import math, re, pathlib
ROOT = pathlib.Path(__file__).resolve().parents[4]
G0 = 9.80665; R = 287.05287; RHO0 = 1.225; R_E = 6356766.0

def isa(z):
    h = R_E * z / (R_E + z)
    if h <= 11000:
        T = 288.15 - 0.0065 * h
        p = 101325.0 * (T / 288.15) ** 5.255877
    else:
        T = 216.65
        p = 101325.0 * (T / 288.15) ** 5.255877 * math.exp(-G0 * (h - 11000) / (R * T))
    return p / (R * T), math.sqrt(1.4 * R * T)

# report rows
rows = []
for line in (ROOT / "calibration/f16a_supersonic/ENVELOPE_ACCEPTANCE.md").read_text(encoding="utf-8").splitlines():
    m = re.match(r"\|\s*(\d+)\s*\|\s*([\d.]+)\s*\|\s*([\d.]+)\s*\|\s*([\d.]+)\s*\|\s*([\d.]+)\s*\|\s*([\d.]+)\s*\|", line)
    if m:
        rows.append({"M": float(m.group(2)), "V": float(m.group(3)), "Ps": float(m.group(4)), "alpha": float(m.group(5))})
assert len(rows) == 31
W = 9300 * G0
rho10, a10 = isa(10000.0)
# engine table at 10km
text = (ROOT / "calibration/f16a_supersonic/generated/f16a_supersonic.yaml").read_text(encoding="utf-8")
seg = text[text.index("  ab_max_thrust_table"):text.index("  tsfc_ab_total_kg_per_n_s_table")]
eng_m = [float(x) for x in re.search(r"mach:\s*\[([^\]]+)\]", seg).group(1).split(",")]
eng_T = [float(x) for x in re.search(r"altitude_m:\s*10000,\s*thrust_n:\s*\[([^\]]+)\]", seg).group(1).split(",")]

def interp(xs, ys, x):
    if x <= xs[0]: return ys[0]
    if x >= xs[-1]: return ys[-1]
    for i in range(len(xs) - 1):
        if xs[i] <= x <= xs[i + 1]:
            f = (x - xs[i]) / (xs[i + 1] - xs[i]); return ys[i] + f * (ys[i + 1] - ys[i])
    raise ValueError(x)

# generator wave drag constants
gen = (ROOT / "calibration/f16a_supersonic/build_supersonic_airframe.py").read_text(encoding="utf-8")
def pylist(name):
    return [float(x.strip()) for x in re.search(re.escape(name) + r"\s*=\s*\[([^\]]+)\]", gen).group(1).replace("\n", " ").split(",") if x.strip()]
WKM = pylist("WAVE_KNOTS_M"); WZL = pylist("WAVE_ZERO_LIFT"); WLD = pylist("WAVE_LIFT_DEPENDENT")
S = 27.870912
print(f"ISA 10 km rho={rho10:.6f} a={a10:.4f}")
print("\nDFT budget: total CD from D=T-W*Ps/V; wave CD from authored table at CL=W/(qS); base CD = total - wave")
print("M     T_kN   ex_kN   D_kN   q_kPa  CL      CDtot   CDwave  CDbase  wave_kN  T-T0")
T0 = None
for r in rows:
    M, V, Ps = r["M"], r["V"], r["Ps"]
    q = 0.5 * rho10 * V * V
    T = interp(eng_m, eng_T, M)
    if T0 is None: T0 = T
    excess = W * Ps / V
    D = T - excess
    CL = W / (q * S)
    wave = interp(WKM, WZL, M) + interp(WKM, WLD, M) * CL * CL
    cd = D / (q * S); cdbase = cd - wave
    if round(M * 100) in (90, 92, 94, 96, 98, 100, 102, 104, 106, 108, 110, 112, 114, 116, 118, 120):
        print(f"{M:.2f} {T/1000:6.2f} {excess/1000:6.2f} {D/1000:6.2f} {q/1000:6.3f} {CL:.4f} {cd:.5f} {wave:.5f} {cdbase:.5f} {wave*q*S/1000:7.2f}")

print("\nDrag rise summary M0.90 -> M1.15:")
def at(M):
    r = min(rows, key=lambda r: abs(r["M"] - M)); q = 0.5*rho10*r["V"]**2; T = interp(eng_m, eng_T, r["M"]); D = T - W*r["Ps"]/r["V"]; CL=W/(q*S); wave=interp(WKM,WZL,r["M"])+interp(WKM,WLD,r["M"])*CL*CL
    return q, T, D, CL, wave, D/(q*S), wave*q*S
for M in (0.9, 1.0, 1.15):
    q,T,D,CL,wave,cd,wkn = at(M)
    print(f"M{M:.2f}: T={T/1000:.3f} kN D={D/1000:.3f} kN qS={q*S/1000:.2f} kN CL={CL:.4f} waveCD={wave:.5f} waveDrag={wkn/1000:.3f} kN totalCD={cd:.5f} baseCD={cd-wave:.5f}")

# Sensitivity: replace installed AB thrust with ICAS 2008 Fig 4 interpolated value at 10 km (~32,808 ft)
# Fig 4 rows: (alt_ft, M, kN)
fig4 = [(30000,0.6,40.03),(30000,1.0,57.83),(30000,1.4,75.62),(30000,1.8,84.52),
        (40000,0.6,24.47),(40000,1.0,37.81),(40000,1.4,53.38),(40000,1.8,60.05),(40000,2.0,62.28)]
# convert to at 10 km by linear interpolation in altitude between 30k and 40k ft, then Mach between listed points (within each altitude)
# First get at each 30k/40k M? M lists differ: 30k has 0.6,1.0,1.4,1.8; 40k has 0.6,1.0,1.4,1.8,2.0. For M<=1.2 only 0.6,1.0,1.4 matter both.
def fig4_at(alt_ft, M):
    out = []
    for alt in (30000, 40000):
        pts = sorted((m, t) for a, m, t in fig4 if a == alt)
        out.append(interp([p[0] for p in pts], [p[1] for p in pts], M))
    mm = (alt_ft - 30000) / 10000
    return out[0] + mm * (out[1] - out[0])
ALT10_FT = 10000.0 / 0.3048
print(f"\nICAS 2008 Fig.4 interpolated at 10 km ({ALT10_FT:.0f} ft):")
for M in (0.9, 0.95, 1.0, 1.05, 1.1, 1.15, 1.2):
    print(f"  M{M:.2f}: {fig4_at(ALT10_FT, M):.2f} kN")

def dt_with_thrust_fn(Tfn, label):
    dts=[]; pslist=[]
    for i in range(len(rows)-1):
        r1,r2=rows[i],rows[i+1]
        # reuse D from baseline at each sample
        def calc(r):
            q=0.5*rho10*r["V"]**2; D=interp(eng_m,eng_T,r["M"])-W*r["Ps"]/r["V"]
            T=Tfn(r["M"]); ps=(T-D)*r["V"]/W; return ps
        p1,p2=calc(r1),calc(r2)
        dHe=(r2["V"]**2-r1["V"]**2)/(2*G0)
        dts.append(dHe*0.5*(1/p1+1/p2)); pslist += [p1,p2]
    dt=sum(dts); mean=(rows[-1]["V"]**2-rows[0]["V"]**2)/(2*G0)/dt
    print(f"{label:55s} dt={dt:7.3f} s  meanPs={mean:7.2f} m/s  Ps range {min(pslist):.2f}..{max(pslist):.2f}")

print("\nSensitivity, holding model drag fixed (only AB thrust changed):")
dt_with_thrust_fn(lambda M: interp(eng_m,eng_T,M), "model AB thrust (baseline, check)")
for F in (0.55,0.60,0.65,0.70,0.75):
    dt_with_thrust_fn(lambda M,F=F: interp(eng_m,eng_T,M)*F, f"model AB thrust x {F:.2f}")
dt_with_thrust_fn(lambda M: 50000.0, "constant T=50 kN")
dt_with_thrust_fn(lambda M: 55000.0, "constant T=55 kN")
dt_with_thrust_fn(lambda M: fig4_at(ALT10_FT,M) * 1000.0, "ICAS Fig.4 interpolated T(M) at 10 km")
for delta in (5.0, 10.0, 15.0, 20.0):
    dt_with_thrust_fn(lambda M,d=delta: interp(eng_m,eng_T,M)-d*1000.0, f"model thrust minus {delta:.0f} kN")
# What uniform extra drag (kN) would be needed with model thrust? use constant extra drag
def dt_with_extra_drag(dk):
    dts=[]
    for i in range(len(rows)-1):
        r1,r2=rows[i],rows[i+1]
        def calc(r):
            q=0.5*rho10*r["V"]**2; D=interp(eng_m,eng_T,r["M"])-W*r["Ps"]/r["V"]+dk*1000
            return (interp(eng_m,eng_T,r["M"])-D)*r["V"]/W
        p1,p2=calc(r1),calc(r2)
        dHe=(r2["V"]**2-r1["V"]**2)/(2*G0)
        dts.append(dHe*0.5*(1/p1+1/p2))
    return sum(dts)
print("\nExtra uniform drag needed with model thrust to reach dt 25/30/35 s:")
for target in (25.0,30.0,35.0):
    lo,hi=0.0,30.0
    for _ in range(60):
        mid=(lo+hi)/2
        if dt_with_extra_drag(mid) < target: lo=mid
        else: hi=mid
    print(f"  dt={target:.0f} s -> extra drag ~{hi:.1f} kN")
