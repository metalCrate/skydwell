# R-74M2 / RVV-MD2 ballpark ordnance config — implementation handoff

Status: physical drag/motor calibration commit `1c2508f` (superseded prior Round 2 approval `#1793` on `f5c63c2`); pending independent re-review.

## Scope and objective

Moldarium objective `r74m2-ballpark-config` was registered as event `1779` and approved by the user as event `1783` (batches `1785`–`1789`). This slice delivers a complete, bakeable ballpark `role: ordnance` YAML asset at `configs/ordnance/r74m2.yaml` (`ordnance/r74m2.simdef`), focused verification in `SimTests/R74M2ConfigTests.cs`, and intentional pinned-inventory/hash updates in `SimTests/B1LegacyGoldenTests.cs`, `SimTests/ReferenceConfigTests.cs`, and `SimTests/SensorConfigTests.cs`.

All parameters in `configs/ordnance/r74m2.yaml` are approximate modeling inputs intended to place the asset in the stated physical class, not a calibrated reproduction of manufacturer data. This slice makes no edits to `SimCore/` or `SimCli/`, keeps `ir_seeker.midcourse_datalink: false`, and leaves LOAL and pre-launch gimbal cueing unimplemented.

## User target sheet vs `[MODEL]` ballpark choices

The R-74M2 asset separates user-supplied 2026-12-22 family baseline targets from `[MODEL]` engineering choices used where manufacturer data or engine fields are absent.

| Parameter | Value / setting | Provenance |
| --- | --- | --- |
| `launch_mass_kg` | `117.0` kg | User target sheet |
| `reference.length_m` | `3.10` m | User target sheet |
| `reference.area_m2` | `0.0227` m² (`pi * (0.170 m / 2)^2`) | User target sheet (`170 mm` diameter) |
| `max_battery_s` | `40.0` s | User target sheet (`~35–40 s` class) |
| `guidance.max_accel_mps2` | `588.399` m/s² (`60 * 9.80665`) | User target sheet (`~50–60 g` peak) |
| `guidance.max_aoa_rad` | `0.6981317007977318` rad (`40 deg`) | User target sheet (`~40 deg` controlled AoA) |
| `guidance.handoff_cone_rad` / `ir_seeker.gimbal_limit_rad` | `1.3089969389957472` rad (`±75 deg`) | User target sheet |
| `ir_seeker.kind` / `preferred_mode` / `capability_preset` | `gen4_iir` / `imaging_fpa` / `advanced_multi_blob_dual_band` | User target sheet (Gen 4 dual-band IIR) |
| `ir_seeker.max_slew_rate_radps` | `1.0471975511965976` rad/s (`~60 deg/s`) | User target sheet |
| `ir_seeker.fpa_update_hz` / `guidance.terminal_hz` | `60.0` Hz (`guidance.midcourse_hz: 0.0`) | User target sheet |
| `motor.stages[0].burn_time_s` | `6.5` s (`delay_s: 0.0`) | User target sheet (stretched solid motor) |
| `inertia_kgm2` | `[0.36, 72.0]` kg·m² | `[MODEL]` slender-body estimate (~+11 kg vs R-74M) |
| `aero` (`cx_k_lin`, `dist_from_cm_to_stab_m`, `wdk_lin`, `drag_curve`) | `1.0`, `0.25` m, `[0.12, 0.25, 0.25]`, 10-point physical `Cd0` curve peaking at `0.98` (`M 1.15`) and tapering monotonically to `0.82`/`0.68`/`0.59`/`0.52`/`0.45` at `M 1.5`/`2.0`/`2.5`/`3.0`/`4.0` | `[MODEL]` slender cropped-fin supersonic wave-drag curve (no unphysical high-Mach drag wall) |
| `motor.stages[0]` mass & thrust | `28.0` kg propellant (`89.0` kg dry), `9900.0` N SL / `10500.0` N vac (`Isp_vac ≈ 248.6 s`, `68.25 kN·s` total impulse) | `[MODEL]` composite tactical solid motor; peak Mach rises naturally with altitude (`~M 2.13` at `100 m`, `~M 2.55` at `5 km`, `~M 3.19` at `11.1 km`) |
| `guidance` control & GNC | `pn_gain: 4.0`, `apn_gain: 2.0`, `cn_alpha_per_rad: 24.0`, `cn_max: 10.0`, `induced_drag_k: 0.08`, `fin_*`, `tvc_max_rad: 0.18`, `max_rate_radps: 6.0`, `rate_kp: 12.0`, `aoa_kp: 5.0`, `ins`, `angle_only_pn`, `lobl_fov_only`, `nominal_closing_speed_mps: 700.0`, `digital_hybrid_gnc`, `ins_or_optical_expansion`, `[roll_rate_damper, imu_ins, vertical_reference]` | `[MODEL]` high-AoA/TVC WVR GNC defaults without GNSS |
| `ir_seeker` radiometric & IRCCM | `field_of_view_rad: 0.0305432619099008` (`1.75 deg` half-angle / `3.5 deg` full FOV; `ifov_rad = 2*FOV/64`), `coolant_duration_s: 0.0` (closed-cycle), Gen 4 NEI/BLIP/IRCCM/NCC/AGC defaults | `[MODEL]` Gen 4 IIR defaults with dual-band and IRCCM parameters explicit |

## Engine limits and deferred follow-ons

The MilSim ordnance schema and Gen 4 IIR kernel impose five structural boundaries on this ballpark asset:

- **No separate fin-span or warhead fields.** `role: ordnance` has no dedicated fin-span or warhead properties; the `434 mm` cropped fin span and warhead mass are represented only through `launch_mass_kg`, `reference.area_m2`, aero/guidance limits, and YAML comments.
- **Fixed 64×64 FPA geometry.** `gen4_iir` derives `IfovRad = 2 * FieldOfViewRad / 64` for a square `64×64` imaging array.
- **Scalar flight-time battery.** `max_battery_s: 40.0` is a step-aligned flight-time cutoff (`SimCore` section `31`), not an electrical, voltage, thermal, or guidance-quality model.
- **No LOAL or midcourse datalink (`r74m2-ir-loal`, event `1765`).** `ir_seeker.midcourse_datalink` is explicitly `false` and `guidance.handoff_mode` is `lobl_fov_only`; IR midcourse INS/datalink fusion remains an unapproved proposal-only follow-on.
- **No pre-launch gimbal cueing (`r74m2-ir-gimbal-cueing`, event `1764`).** Off-axis pre-launch seeker cueing/initial slave state remains an unapproved proposal-only follow-on; the seeker starts caged along body `+X`.

## Config inventory and hash transition

Adding `configs/ordnance/r74m2.yaml` intentionally advances the `configs/` inventory from `16` to `17` `.simdef` packs and updates `ConfigSetHash` from `0x9e3ec49cd3871533` to `0x2f4fb5ed70f418f2` (initial ballpark), then to **`0xc39bf38f8520837c`** after replacing the unphysical high-Mach drag wall with a monotonically decaying supersonic `Cd0` curve and `Isp_vac ≈ 248.6 s` motor.

- `ordnance/r74m2.simdef` bakes deterministically to `894` bytes (SHA-256 `7E7F12E71472D6A62C84748A176C1A07D2E7153E0EB3BA9326BC30EDD0DBA61C`).
- `packs.txt` changes from `527` bytes (SHA-256 `432AADFC7CE4A5D6D13FA46903B804FA4D8C56F7C5C1ADD5D36FB10677070190`) to `549` bytes (SHA-256 `E74875B95EB63C4EB5E2EBF009D0F5A49C2556834B5EFAE374D4F7EA7DB65218`).
- All `16` pre-existing `.simdef` packs retain their exact frozen byte lengths and SHA-256 digests. In `SimTests/B1LegacyGoldenTests.cs`, airframe trajectory positions are unchanged and only the `ConfigSetHash`-dependent trajectory and snapshot digests were refreshed. `SimTests/ReferenceConfigTests.cs` updates the ordnance count from `2` to `3` and adds `ordnance/r74m2.simdef`, and `SimTests/SensorConfigTests.cs` updates the pinned `ConfigSetHash`.

**Note for `daily-audit-cleanup-20261222` (events `1782` / `1784`):** criterion `c4_docs_gates_and_review` of `daily-audit-cleanup-20261222` was registered against the pre-R-74M2 baseline (`0x9e3ec49cd3871533`) and requires leaving `configs/` untouched. Preserve the new `17`-pack `configs/` baseline at **`0xc39bf38f8520837c`** without further `configs/` edits.

## Validation evidence

All gates below reflect the current `0xc39bf38f8520837c` config set after `1c2508f` (`R74M2ConfigTests` contributes 2 `[Fact]` cases inside the full suite; the 4 skipped cases are the pre-existing `SharedTableTests` requiring `SKYDWELL_REFERENCE_ROOT`). Online NuGet restore currently hits pre-existing `NU1903` (`YamlDotNet 16.3.0`, `GHSA-r5w3-c3gf-w53h`) on `SimCli.csproj`, so local builds use `-p:NuGetAudit=false` without modifying any `.csproj`.

| Gate | Result |
| --- | --- |
| `dotnet format --verify-no-changes --no-restore` | exit 0 (only known workspace-load warning) |
| `dotnet build -c Release -p:NuGetAudit=false -m:1 -nodeReuse:false --nologo` | succeeded, 0 warnings, 0 errors |
| Full Release suite via `Skydwell.XunitRunner.dll` (independent skeptic run on `1c2508f`) | **1436 total, 1432 passed, 0 failed, 4 skipped** (`xunit_seconds=74.406`, `wall_seconds=74.513`) |
| `-p:SimInvariants=true` Release build & suite via `Skydwell.XunitRunner.dll` | build 0 warnings / 0 errors; 1442 total, 1437 passed, 1 transient flake (`TrackerKernelCapacityTests`, passed 10/10 isolated), 4 skipped; normal Release rebuilt afterward (0 warnings, 0 errors) |
| `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/` | exit 0: `atmospheres=1 terrains=1 config-set-hash=0xc39bf38f8520837c airframes=4` |

## Independent review

- **Round 1 (`#1790` / run `93abce99a05d40078cf93ed21b1a6752` / outcome `#1791` on `c5fc2d4cb75ffa5998586c41d4232f415fbb6c77`):** `changes_requested` (`SCOPE: continue`), 1 medium finding (peak-speed test m/s bounds vs Mach 2.5–3.0 class) and 2 low findings (FOV comment wording, missing explicit `midcourse_datalink: false` assertion). Report preserved at [review-1790-93abce99a05d40078cf93ed21b1a6752.md](review-1790-93abce99a05d40078cf93ed21b1a6752.md). All three findings were addressed in candidate commit `f5c63c2160707a0a4b86710798d9db888f1ccf08`.
- **Round 2 (`#1793` / run `2bc839df7ee147048ef6e65cc131ae6f` / outcome `#1794` on `f5c63c2160707a0a4b86710798d9db888f1ccf08`):** `approved` (findings `[]`) at the time, recorded by docs-only closure commit `8122848c3a48af8a362d8c532f093de5640b30be` in [review-1793-2bc839df7ee147048ef6e65cc131ae6f.md](review-1793-2bc839df7ee147048ef6e65cc131ae6f.md) (SHA-256 `2cfa5331c90a5d13fe5246a4bfc9003e865c70184b45202e6c2e71d0802f3752`). **Superseded** by physical calibration commit `1c2508fa042354957b24a1fe9fb9039bf7e91a53`, which replaced the high-Mach drag wall with a monotonically decaying supersonic `Cd0` curve and `Isp_vac ≈ 248.6 s` motor.
- **Skeptic review of `1c2508f` (fresh read-only `flash` subagent, 2026-12-23):** `CHANGES REQUESTED` — physics, golden/hash diffs, and scope verified clean; flagged stale Round 2 approval/hash/timing text in this handoff and minor `R74M2ConfigTests` gaps (fixed in the follow-up commit). Formal Moldarium Pi re-review remains pending for the updated scope.

## Repository hygiene

Pre-existing unrelated dirty paths (` M AGENTS.md` and `?? tools/radar-viewer/`) were left untouched, unstaged, and uncommitted. No remote push was performed.
