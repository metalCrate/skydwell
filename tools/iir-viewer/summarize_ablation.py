#!/usr/bin/env python3
"""Validate and summarize an IIR Viewer --ablation-full CSV into readable Markdown tables.

Usage:
  python tools/iir-viewer/summarize_ablation.py tools/iir-viewer/ablation_loo_single.csv \
      tools/iir-viewer/ABLATION_LOO_SINGLE_SUMMARY.md
"""
from __future__ import annotations

import collections
import csv
import math
import pathlib
import sys

EXPECTED_COLS = [
    "aspect", "afterburner", "flare_mode", "behavior", "dircm", "caps_mask", "caps_names",
    "outcome", "failure_detail", "target_destroyed", "fuze_triggered", "battery_expired",
    "target_kills", "cpa_time_s", "min_range_m", "sim_time_s", "rendered_frames",
    "target_track_frames", "flare_lock_frames", "untracked_frames", "miss_memory_frames",
    "target_track_fraction", "terminal_target_track_fraction", "flare_lock_fraction",
    "cpa_missile_speed_mps", "final_missile_speed_mps", "flares_dispensed", "first_flare_release_s",
    "ever_locked", "ever_resolved", "coast_sat", "coast_ncc", "peak_target_roll_rate_radps",
    "max_missile_g_load", "max_missile_lateral_g_load", "cpa_missile_lateral_g_load",
    "max_plane_g_load", "max_plane_normal_g_load", "cpa_peak_gimbal_deg",
    "cpa_peak_gimbal_slew_deg_s", "cpa_peak_los_rate_deg_s", "cpa_peak_cmd_rate_radps",
    "cpa_fin_saturated",
]

BITS = [
    (1, "LocalBg"),
    (2, "Agc"),
    (4, "Ncc"),
    (8, "MultiBlob"),
    (16, "OptTgo"),
    (32, "InsCoast"),
    (64, "DualBand"),
]

OUTCOMES = [
    "Hit",
    "Hit_Sublethal",
    "Miss_FlareSeduced",
    "Miss_LostTrack",
    "Miss_G_Limited",
    "Miss_OnTarget",
    "Miss_SeekerRate",
    "Miss_DircmSaturation",
    "Miss_LowEnergy",
    "Miss_BatteryExpired",
]


def mask_label(mask: int) -> str:
    if mask == 0:
        return "None (0)"
    if mask == 127:
        return "All (127)"
    for bit, name in BITS:
        if mask == bit:
            return f"Only {name} ({mask})"
    for bit, name in BITS:
        if mask == (127 & ~bit):
            return f"All - {name} ({mask})"
    return f"Mask {mask}"


def pct(n: int, d: int) -> str:
    return f"{(100.0 * n / d):.1f}%" if d else "0.0%"


def fmt_group_table(rows: list[dict[str, str]], key_fn, title: str, order=None) -> list[str]:
    groups: dict[str, list[dict[str, str]]] = collections.defaultdict(list)
    for r in rows:
        groups[key_fn(r)].append(r)
    keys = order if order is not None else sorted(groups.keys())
    lines = [
        f"## {title}",
        "",
        "| Group | N | Hit | Flare | LostTrack | G-Lim | OnTgt | SeekerRate | Avg TgtTrk | Avg TermTrk | Avg FlareLk | Med CPA m |",
        "| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |",
    ]
    for k in keys:
        g = groups.get(k, [])
        if not g:
            continue
        c = collections.Counter(r["outcome"] for r in g)
        n = len(g)
        avg_tt = sum(float(r["target_track_fraction"]) for r in g) / n
        avg_term = sum(float(r["terminal_target_track_fraction"]) for r in g) / n
        avg_fl = sum(float(r["flare_lock_fraction"]) for r in g) / n
        cpas = sorted(float(r["min_range_m"]) for r in g)
        med_cpa = cpas[n // 2]
        lines.append(
            f"| {k} | {n} | {c['Hit']} ({pct(c['Hit'], n)}) | {c['Miss_FlareSeduced']} ({pct(c['Miss_FlareSeduced'], n)}) "
            f"| {c['Miss_LostTrack']} ({pct(c['Miss_LostTrack'], n)}) | {c['Miss_G_Limited']} | {c['Miss_OnTarget']} | {c['Miss_SeekerRate']} "
            f"| {avg_tt:.1%} | {avg_term:.1%} | {avg_fl:.1%} | {med_cpa:.1f} |"
        )
    lines.append("")
    return lines


def validate_and_summarize(csv_path: pathlib.Path, out_path: pathlib.Path) -> None:
    with csv_path.open(encoding="utf-8-sig", newline="") as f:
        reader = csv.DictReader(f)
        if reader.fieldnames != EXPECTED_COLS:
            raise ValueError(f"Column mismatch: got {len(reader.fieldnames or [])} cols: {reader.fieldnames}")
        rows = list(reader)

    if not rows:
        raise ValueError("CSV is empty")

    seen = set()
    for i, r in enumerate(rows, start=2):
        key = (r["aspect"], r["afterburner"], r["flare_mode"], r["behavior"], r["dircm"], r["caps_mask"])
        if key in seen:
            raise ValueError(f"Duplicate key at line {i}: {key}")
        seen.add(key)
        if r["outcome"] not in OUTCOMES:
            raise ValueError(f"Unknown outcome at line {i}: {r['outcome']}")
        for num in ("cpa_time_s", "min_range_m", "target_track_fraction", "terminal_target_track_fraction", "flare_lock_fraction"):
            v = float(r[num])
            if not math.isfinite(v) or v < 0.0:
                raise ValueError(f"Bad numeric {num}={v} at line {i}")
        rendered = int(r["rendered_frames"])
        tt = int(r["target_track_frames"])
        fl = int(r["flare_lock_frames"])
        ut = int(r["untracked_frames"])
        if tt + fl + ut != rendered:
            raise ValueError(f"Frame partition mismatch at line {i}: {tt}+{fl}+{ut} != {rendered}")

    n = len(rows)
    masks = sorted({int(r["caps_mask"]) for r in rows})
    by_mask: dict[int, list[dict[str, str]]] = collections.defaultdict(list)
    by_scenario_mask: dict[tuple[str, str, str, str, str], dict[int, dict[str, str]]] = collections.defaultdict(dict)
    for r in rows:
        m = int(r["caps_mask"])
        by_mask[m].append(r)
        skey = (r["aspect"], r["afterburner"], r["flare_mode"], r["behavior"], r["dircm"])
        by_scenario_mask[skey][m] = r

    all_hits = sum(1 for r in by_mask.get(127, []) if r["outcome"] == "Hit")
    none_hits = sum(1 for r in by_mask.get(0, []) if r["outcome"] == "Hit")

    lines: list[str] = [
        "# IIR Viewer Ablation Summary (`loo_and_single`)",
        "",
        f"- **Source CSV:** `{csv_path.as_posix()}`",
        f"- **Validation:** PASS — {n} unique combinations, {len(EXPECTED_COLS)} columns, {len(masks)} capability masks × {len(by_scenario_mask)} engagement scenarios.",
        "- **Engagement grid:** 3 aspects (`rear`, `front`, `side`) × 2 AB (`off`, `on`) × 3 flares (`none`, `bursts`, `interval`) × 4 behaviors (`straight`, `turn_away`, `turn_toward`, `roll_pitch`) × 2 DIRCM (`off`, `on`) = 144 scenarios/mask.",
        "- **Caveat:** `dircm=on` uses a viewer-owned synthetic stationary pod at `(1200, 30, 5000)` that is truth-cued on the missile's own `Locked && Tone` state and cleared after 3 `InertialCoasting` frames. Treat `dircm=on` as a synthetic saturation-halo stress test, not a closed-loop MAWS→DIRCM engagement.",
        "",
        "## Capability Ablation: `All` vs `All - 1` (Leave-One-Out)",
        "",
        "| Mask | N | Hit | ΔHit vs All | Flare | LostTrack | G-Lim | OnTgt | SeekerRate | Avg TgtTrk | Avg FlareLk |",
        "| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |",
    ]

    loo_order = [127] + [127 & ~b for b, _ in BITS]
    for m in loo_order:
        if m not in by_mask:
            continue
        g = by_mask[m]
        c = collections.Counter(r["outcome"] for r in g)
        gn = len(g)
        dh = c["Hit"] - all_hits
        dh_str = "ref" if m == 127 else f"{dh:+d}"
        avg_tt = sum(float(r["target_track_fraction"]) for r in g) / gn
        avg_fl = sum(float(r["flare_lock_fraction"]) for r in g) / gn
        lines.append(
            f"| {mask_label(m)} | {gn} | {c['Hit']} ({pct(c['Hit'], gn)}) | {dh_str} | {c['Miss_FlareSeduced']} "
            f"| {c['Miss_LostTrack']} | {c['Miss_G_Limited']} | {c['Miss_OnTarget']} | {c['Miss_SeekerRate']} | {avg_tt:.1%} | {avg_fl:.1%} |"
        )
    lines.append("")

    lines += [
        "## Capability Ablation: `None` vs `Only 1` (Single Capability)",
        "",
        "| Mask | N | Hit | ΔHit vs None | Flare | LostTrack | G-Lim | OnTgt | SeekerRate | Avg TgtTrk | Avg FlareLk |",
        "| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |",
    ]
    single_order = [0] + [b for b, _ in BITS]
    for m in single_order:
        if m not in by_mask:
            continue
        g = by_mask[m]
        c = collections.Counter(r["outcome"] for r in g)
        gn = len(g)
        dh = c["Hit"] - none_hits
        dh_str = "ref" if m == 0 else f"{dh:+d}"
        avg_tt = sum(float(r["target_track_fraction"]) for r in g) / gn
        avg_fl = sum(float(r["flare_lock_fraction"]) for r in g) / gn
        lines.append(
            f"| {mask_label(m)} | {gn} | {c['Hit']} ({pct(c['Hit'], gn)}) | {dh_str} | {c['Miss_FlareSeduced']} "
            f"| {c['Miss_LostTrack']} | {c['Miss_G_Limited']} | {c['Miss_OnTarget']} | {c['Miss_SeekerRate']} | {avg_tt:.1%} | {avg_fl:.1%} |"
        )
    lines.append("")

    # Overall outcome counts
    overall = collections.Counter(r["outcome"] for r in rows)
    lines += [
        "## Overall Outcome Distribution",
        "",
        "| Outcome | Count | Share |",
        "| --- | ---: | ---: |",
    ]
    for o in OUTCOMES:
        if overall[o] > 0:
            lines.append(f"| `{o}` | {overall[o]} | {pct(overall[o], n)} |")
    lines.append("")

    lines += fmt_group_table(rows, lambda r: r["aspect"], "Breakdown by Aspect", ["rear", "front", "side"])
    lines += fmt_group_table(rows, lambda r: r["afterburner"], "Breakdown by Afterburner", ["off", "on"])
    lines += fmt_group_table(rows, lambda r: r["flare_mode"], "Breakdown by Flare Mode", ["none", "bursts", "interval"])
    lines += fmt_group_table(rows, lambda r: r["behavior"], "Breakdown by Target Behavior", ["straight", "turn_away", "turn_toward", "roll_pitch"])
    lines += fmt_group_table(rows, lambda r: r["dircm"], "Breakdown by DIRCM Pod (synthetic)", ["off", "on"])

    # Exact flips for All - 1 vs All
    lines += [
        "## Leave-One-Out Flip Counts (`All - 1` vs `All`)",
        "",
        "| Removed Capability | Hit→Miss | Miss→Hit | Net ΔHit | Flare flips (non-flare→Flare / Flare→non-flare) |",
        "| --- | ---: | ---: | ---: | --- |",
    ]
    for bit, name in BITS:
        m = 127 & ~bit
        h2m = m2h = nf2f = f2nf = 0
        for skey, mdict in by_scenario_mask.items():
            if 127 not in mdict or m not in mdict:
                continue
            base = mdict[127]["outcome"]
            alt = mdict[m]["outcome"]
            if base == "Hit" and alt != "Hit":
                h2m += 1
            elif base != "Hit" and alt == "Hit":
                m2h += 1
            if base != "Miss_FlareSeduced" and alt == "Miss_FlareSeduced":
                nf2f += 1
            elif base == "Miss_FlareSeduced" and alt != "Miss_FlareSeduced":
                f2nf += 1
        lines.append(f"| `{name}` | {h2m} | {m2h} | {m2h - h2m:+d} | +{nf2f} / -{f2nf} |")
    lines.append("")

    out_path.write_text("\n".join(lines), encoding="utf-8")
    print(f"OK: validated {n} rows ({len(EXPECTED_COLS)} cols), wrote {out_path}")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        print(__doc__)
        raise SystemExit(2)
    validate_and_summarize(pathlib.Path(sys.argv[1]), pathlib.Path(sys.argv[2]))
