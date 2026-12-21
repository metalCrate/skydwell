#!/usr/bin/env python3
"""Validate truth-classified IIR ablation telemetry without importing SimCore.

Usage: python tools/iir-viewer/verify_ablation.py tools/iir-viewer/ablation_all_vs_none.csv
Exit 0 means all 144 combinations are present and every row satisfies the documented
sampling, fraction, CPA and diagnostic-outcome invariants.
"""
from __future__ import annotations

import collections
import csv
import math
import pathlib
import sys

COLUMNS = [
    "aspect", "afterburner", "flare_mode", "behavior", "caps_mode", "caps_mask", "caps_names",
    "outcome", "target_destroyed", "fuze_triggered", "target_kills", "cpa_time_s", "min_range_m",
    "sim_time_s", "rendered_frames", "target_track_frames", "flare_lock_frames", "untracked_frames",
    "miss_memory_frames", "target_track_fraction", "flare_lock_fraction", "final_missile_speed_mps",
    "flares_dispensed", "first_flare_release_s", "ever_locked", "ever_resolved", "coast_sat",
    "coast_ncc", "peak_target_roll_rate_radps", "max_missile_g_load", "max_plane_g_load",
    "max_missile_lateral_g_load", "max_plane_normal_g_load",
]
OUTCOMES = {"Hit", "Miss_OnTarget", "Miss_FlareSeduced", "Miss_LostTrack"}
ASPECTS = {"rear", "front", "side"}
AFTERBURNERS = {"on", "off"}
FLARES = {"none", "bursts", "interval"}
BEHAVIORS = {"straight", "turn_away", "turn_toward", "roll_pitch"}
CAPS = {"all": "127", "none": "0"}


def validate(path: pathlib.Path) -> list[dict[str, str]]:
    with path.open(encoding="utf-8-sig", newline="") as stream:
        reader = csv.DictReader(stream)
        if reader.fieldnames != COLUMNS:
            raise ValueError(f"CSV columns differ from the documented 33-column schema: {reader.fieldnames}")
        rows = list(reader)
    expected_keys = {
        (aspect, ab, flare, behavior, capability)
        for aspect in ASPECTS for ab in AFTERBURNERS for flare in FLARES
        for behavior in BEHAVIORS for capability in CAPS
    }
    seen: set[tuple[str, str, str, str, str]] = set()
    for line, row in enumerate(rows, start=2):
        def check(condition: bool, message: str) -> None:
            if not condition:
                raise ValueError(f"line {line}: {message}; row={row}")

        key = tuple(row[name] for name in ("aspect", "afterburner", "flare_mode", "behavior", "caps_mode"))
        check(key in expected_keys, f"unexpected combination {key}")
        check(key not in seen, f"duplicate combination {key}")
        seen.add(key)
        check(row["caps_mask"] == CAPS[row["caps_mode"]], "capability mask does not match mode")
        check(row["outcome"] in OUTCOMES, "unknown outcome")
        check(row["target_destroyed"] in {"0", "1"} and row["fuze_triggered"] in {"0", "1"}, "non-boolean outcome flag")
        check((row["outcome"] == "Hit") == (row["target_destroyed"] == "1"), "Hit and target_destroyed disagree")
        cpa_t, min_range, sim_t = (float(row[n]) for n in ("cpa_time_s", "min_range_m", "sim_time_s"))
        check(math.isfinite(cpa_t) and math.isfinite(sim_t) and cpa_t >= 0.0, "invalid CPA/sim time")
        check(cpa_t <= sim_t + 1e-4, "CPA occurs after run termination")
        check(math.isfinite(min_range) and min_range >= 0.0, "invalid minimum range")
        rendered, target, flare, untracked, memory = (
            int(row[n]) for n in ("rendered_frames", "target_track_frames", "flare_lock_frames", "untracked_frames", "miss_memory_frames")
        )
        check(rendered > 0 and min(target, flare, untracked, memory) >= 0, "invalid frame count")
        check(target + flare + untracked == rendered, "exclusive frame classes do not partition rendered frames")
        check(memory <= untracked, "miss-memory predictions must be excluded into untracked frames")
        target_fraction = float(row["target_track_fraction"])
        flare_fraction = float(row["flare_lock_fraction"])
        check(abs(target_fraction - target / rendered) <= 6e-6, "target fraction disagrees with frame counts")
        check(abs(flare_fraction - flare / rendered) <= 6e-6, "flare fraction disagrees with frame counts")
        expected = "Hit" if row["target_destroyed"] == "1" else (
            "Miss_FlareSeduced" if flare > target and flare_fraction >= 0.25 else
            "Miss_OnTarget" if target_fraction >= 0.50 else "Miss_LostTrack"
        )
        check(row["outcome"] == expected, f"outcome {row['outcome']} disagrees with diagnostic rule ({expected})")
    check(seen == expected_keys, f"missing {len(expected_keys - seen)} combinations")
    return rows


def main() -> int:
    if len(sys.argv) != 2:
        print(__doc__)
        return 2
    path = pathlib.Path(sys.argv[1])
    rows = validate(path)
    print(f"PASS: {path} has {len(rows)} unique combinations and {len(COLUMNS)} columns")
    for capability in ("all", "none"):
        selected = [row for row in rows if row["caps_mode"] == capability]
        outcomes = collections.Counter(row["outcome"] for row in selected)
        frames = sum(int(row["rendered_frames"]) for row in selected)
        target = sum(int(row["target_track_frames"]) for row in selected)
        flare = sum(int(row["flare_lock_frames"]) for row in selected)
        print(f"{capability}: " + " ".join(f"{name}={outcomes[name]}" for name in sorted(OUTCOMES)))
        print(f"  rendered={frames} target_frames={target} ({target/frames:.3%}) flare_frames={flare} ({flare/frames:.3%})")
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except ValueError as error:
        print(f"FAIL: {error}", file=sys.stderr)
        raise SystemExit(1)
