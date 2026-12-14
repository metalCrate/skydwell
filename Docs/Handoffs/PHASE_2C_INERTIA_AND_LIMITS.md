# Phase 2C handoff

Airframes may carry I_xz (payload schema 9); zero keeps the old arithmetic and pack bytes. Control laws and the performance tool read surface limits and maximum angle of attack from the definition, still derived from the stations. P-51D peak roll rates are now frozen (2A-003). The F-16A draft states its supplied I_xz and still does not bake.

Still station-specific, left for slice C: the wing incidence columns of the roll trace and the construction of the limits.

## Verification

Windows x64, 2026-12-14, local only. `dotnet test -c Release` 162/162, fresh `SIM_INVARIANTS` build 163/163, format clean, `verify-configs` unchanged, eight analyzer fixtures as expected, `run-targets.py` left no content change. `VerifyAssetFileHandling.ps1` needs PowerShell 7 and was not run. Hosted CI has not run.

## Independent review

Moldarium review #154 approved `62c7a02c40a21935cb636fa68dc111ea6db325cb` ([report](review-154-a07e3557122f435a9c7acbcd7de01c5d.md)). 2A-003 is closed. The reviewer ran the Release suite (162/162), not the invariant build or analyzer fixtures. Open coverage gaps, Low, owner Claude Code:

| ID | Gap |
| --- | --- |
| 2C-001 | No malformed binary schema 9 payload test |
| 2C-002 | No allocation test of a tick with nonzero I_xz |
