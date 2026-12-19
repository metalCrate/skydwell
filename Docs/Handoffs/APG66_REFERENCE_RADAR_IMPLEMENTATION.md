# AN/APG-66 reference radar implementation handoff

Status: current (implementation candidate pending independent review)

## Delivered scope and commit trail

This config/test/docs-only slice adds the provenance-tagged, modular Westinghouse AN/APG-66 air-to-air reference radar for an early F-16A Block 10 on `main` over base `764d3ff`. The worktree changes only the new radar asset and its five components, `SimTests/Apg66ConfigTests.cs`, pinned-hash updates in `SimTests/ReferenceConfigTests.cs` and `SimTests/SensorConfigTests.cs`, and documentation (`configs/reference/README.md`, `Docs/CONTRACTS.md`, `Docs/SENSOR_SCHEMA.md`, `Docs/ROADMAP.md`, `Docs/Tasks/PHASE_3E_REALISM_FIX_CHECKLIST.md`, `Docs/Tasks/PHASE_3E_LOG.md`, this handoff, and the independent review report). **No `SimCore/` or `SimCli/` source, test infrastructure, schema number, or existing `configs/reference/**` asset is modified.** No commit is pushed.

Moldarium objective `apg66-reference-radar` was approved as event **#1102**; session `apg66-radar-config`; batches **#1104–#1107**. The implementation candidate commit is the commit that adds this handoff; its full SHA and the independent review outcome are recorded in the closure bookkeeping and checklist. No source, test or config changes are made after the reviewed candidate.

## Baseline, provenance and exclusions

- **Modeled baseline `[MODEL]`:** an early-production F-16A Block 10 with the original AN/APG-66, before OCU/MLU and before APG-66(V)2. The cited public sources describe the APG-66 family, not a Block-10-specific datasheet, so selecting this early baseline is a modeling scope decision rather than a sourced hardware identification.
- **Sources (accessed 2026-12-19):** `[W]` Wikipedia "AN/APG-66", `https://en.wikipedia.org/wiki/AN/APG-66`; `[RT]` Radartutorial.eu "AN/APG-66", `https://www.radartutorial.eu/19.kartei/08.airborne/karte015.en.html`; `[GS]` GlobalSecurity.org "AN/APG-66 Radar System", `https://www.globalsecurity.org/military/systems/aircraft/systems/an-apg-66.htm`; `[TR]` "Info About the F-16 Fighting Falcon... Volume 3", `https://web.deu.edu.tr/atiksu/ana44/bilgi3.html` (tertiary summary mixing variants; used only for qualitative mode vocabulary).
- **Included air-to-air scope:** RWS, SAM (Situational Awareness Mode: one designated target tracked while scanning, i.e. single-target track-while-scan; not a surface-to-air missile mode), STT and ACM. Seven profiles: RWS MPRF/LPRF, SAM MPRF/LPRF, STT MPRF/LPRF and ACM LPRF.
- **Explicitly excluded:** multi-target TWS track files, VS, RAM, A2G, SAR, GMTI, ground mapping/Doppler beam-sharpening, CWI/SARH illumination, AMRAAM datalink, automatic geometry/aspect-driven PRF switching and bar interleaving. `[TR]` presents A2G and CWI as APG-66 family capabilities; `[W]` associates CW illumination with V3 and AMRAAM with OCU and calls APG-66T a multi-target TWS variant; `[RT]` lists TWS and ground mapping among V2 upgrades. None is claimed for this early baseline. `[GS]`'s "10 to 15 Megahertz" MPRF statement is treated as a unit inconsistency and is not used for a numeric field. Known issue 10 remains the reference for automatic switching/interleaving limitations.
- **Provenance tags:** every numeric block in the asset and its components is tagged `[SOURCE]` (public fact plus unit conversion), `[DERIVE]` (formula shown), or `[MODEL]` (Skydwell tuning/modeling assumption, not an APG-66 specification). `[W]`/`[RT]`/`[GS]`/`[TR]` are cited at the values they inform.

## Authored assets and modeled values

| Asset | Role and modeled content |
| --- | --- |
| `configs/radars/an-apg-66.yaml` | `role: radar`, base RWS MPRF waveform, seven `mode_profiles`, modular `ref:` components, no receiver/front-end/CCM per-profile overrides, no `imm:` tracker block. |
| `configs/components/radar/apg66/aperture.yaml` | `radar_aperture`: MSA, monopulse (`[MODEL]`), planar array 29 in x 19 in (`[SOURCE]` `[W]`) = 0.7366 m x 0.4826 m, physical area 0.35548316 m^2; modeled aperture efficiency 0.60; f = 9.8 GHz -> lambda = 0.0305910671 m; G = 4*pi*0.60*0.35548316/lambda^2 = 2864.12 -> `mainlobe_gain_lin: 2864.0` (34.57 dBi). Sidelobe -25 dBc model -> `9.06` linear absolute. Circular-equivalent Gaussian full 3 dB width sqrt(16*ln 2 / 2864.0) = 0.06222805 rad (3.565 deg); half-width 0.03111403 -> `half_beamwidth_rad: 0.03111` rad (1.783 deg). Search cone +/-60 deg per axis -> `azimuth_half_width_rad` and `elevation_half_width_rad` = pi/3 rad. |
| `configs/components/radar/apg66/waveform-mprf.yaml` | `rf_waveform`: X-band coherent `pulse_doppler_mprf`, vertical polarization inferred from horizontal radiating slots (`[MODEL]`), only `frequency_agility` ECCM (`[SOURCE]` `[W]`/`[RT]`), `hop_set_size: 4` (`[MODEL]`), center 9.8 GHz, total agile span 8.0 MHz (`[MODEL]`), PRF 12.5 kHz, pulse width 1.0 us, peak power 20 kW, system loss 1.6 linear (2.04 dB). Duty 1.25%. |
| `configs/components/radar/apg66/waveform-lprf.yaml` | `rf_waveform`: X-band coherent `pulse_doppler_lprf`; same modeled frequency-agile front end (four channels over 8.0 MHz at 9.8 GHz, only `frequency_agility`), PRF 2.0 kHz, pulse width 4.0 us, 20 kW, system loss 1.6. Duty 0.8%. Legacy coherent LPRF blind-speed notch applies around multiples of lambda*PRF/2 = 30.59 m/s with the inherited legacy +/-5 m/s half-width; that half-width is an engine default, not an APG-66 specification. |
| `configs/components/radar/apg66/receiver.yaml` | `rf_receiver`: `two_way_radar`, X band, coherent pulse-Doppler, monopulse, MSA, vertical (`[MODEL]`), `frequency_agility`; center 9.8 GHz, authored bandwidth 8.0 MHz agile span; noise figure 3.16 linear (5.0 dB, `[MODEL]`); minimum detectable signal 1.0e-17 W (`[MODEL]`, non-binding); receive loss 1.5 linear (1.76 dB); same antenna gain/sidelobe/half-beamwidth as the aperture. Authored receiver bandwidth is the wideband acquisition span; with agility active the engine retunes the effective receiver to the emitted 1.6 MHz channel. |
| `configs/components/radar/apg66/tracker.yaml` | `radar_tracker`: `kind: alpha_beta`, `max_tracks: 1`, tuned `alpha_gain: 0.60` / `beta_gain: 0.30`, `init_m: 1` / `init_n: 1`, `coast_threshold_s: 2.5`, `drop_threshold_s: 5.0`, `gate_gamma: 25.0`, `default_angle_range_m: 60000.0`, `accel_decay_tau_s: 1.5`; no `imm:` (engine writes the six fixed non-IMM defaults; alpha-beta uses q = 2.0 m^2/s^3 and initial velocity sigma 40.0 m/s). All tracker values are `[MODEL]` tuning, not sourced APG-66 constants. |

### Profiles and modeled waveform overrides

| # | Mode / selection | Base waveform | PRF (Hz) | Pulse width (s) | Duty | Rationale |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | RWS default (no override) | MPRF | 12500 | 1.0e-6 | 1.25% | Look-down MPRF default per `[W]`/`[GS]`; 20 Hz search, 5 ms dwell, 62.5 pulses. |
| 2 | RWS explicit LPRF override | LPRF | 2000 | 4.0e-6 | 0.8% | Pilot-selectable look-up LPRF; 10 pulses per 5 ms dwell. |
| 3 | SAM default | MPRF | 12500 | 1.0e-6 | 1.25% | Single designated target track-and-scan at 10 Hz; interleaves with RWS raster. |
| 4 | SAM explicit LPRF override | LPRF | 2000 | 4.0e-6 | 0.8% | Look-up track-and-scan. |
| 5 | STT default or explicit MPRF | MPRF | 15000 | 1.0e-6 | 1.5% | `[MODEL]` dedicated-track PRF raise: 75 pulses per 5 ms dwell, 40 Hz STT. |
| 6 | STT explicit LPRF override | LPRF | 2500 | 4.0e-6 | 1.0% | `[MODEL]` dedicated-track PRF raise: 12.5 pulses per 5 ms dwell. |
| 7 | ACM (only ACM profile) | LPRF | 4000 | 1.0e-6 | 0.4% | `[MODEL]` close-in 4 kHz / 1 us short pulse, 20 pulses per 5 ms dwell; real ACM 20x20 / 40x10 deg scan patterns are not modeled. |

Frequency agility uses four guard-spaced channels spanning the authored 8.0 MHz: spacing 2.0 MHz, emitted instantaneous bandwidth 0.8*2.0 = 1.6 MHz (nominal range resolution c/(2B) = 93.7 m), centers 9.797, 9.799, 9.801 and 9.803 GHz. `hop_set_size: 4` is a `[MODEL]` choice, not an exact hardware hop set: `[W]` attributes four operating frequencies to the Low-Power RF unit, `[TR]` says four within I/J band, while `[GS]` says 16 operating frequencies with the pilot selecting any four; no public hopping schedule exists. `[W]`/`[RT]`'s frequency agility is the only evidenced ECCM flag; no SLB/SLC, leading-edge, LPI, PRI-jitter, home-on-jam or NCTR capability is claimed, and no era-specific front-end/CCM thresholds are evidenced, so the optional stage components are omitted and inherit legacy defaults with bypass flags false.

### Engine-fit tracker, raster and gate decisions

These are the central non-obvious choices; see `aperture.yaml` and `tracker.yaml` for the same rationale next to the values.

- **Single co-altitude RWS raster bar (`bar_count: 1`), not four.** The engine's MSA `BarElevation` spaces authored bars linearly across the full elevation half-width and returns 0 when `bar_count <= 1`. With `bar_count: 4` over +/-60 deg, bars land at +/-60 deg and +/-20 deg, missing a 0 deg co-altitude target. `bar_count: 1` puts the single azimuth raster bar at 0 deg elevation so co-altitude RWS targets are illuminated. The +/-60 deg elevation half-width remains the steering/field-of-regard limit for SAM/STT designation; it is not rastered. The engine's coarse raster cannot sweep the full elevation cone without many bars and multi-second revisit, so this reference models only the co-altitude RWS case and does not claim full volumetric search. At 1.0 rad/s the 120 deg azimuth sweep takes 2.094 s; at 20 Hz the beam advances 0.05 rad (2.86 deg) per emitted dwell, inside the 3.565 deg full beamwidth. `dwell_budget_s_per_sec: 0.25` supports 20 Hz search x 5 ms (0.10) plus 10 Hz SAM x 5 ms (0.05), or 40 Hz STT x 5 ms (0.20).
- **Single-hit Firm initiation (`init_m: 1`, `init_n: 1`).** `TrackerAndFusion.Step` runs every 1/120 s simulation tick, including non-emitting ticks; its initiation window is tick-based and `init_n` is capped at 31 ticks (~0.258 s). An RWS revisit of ~2.094 s cannot be bridged by any M >= 2 setting, so the tracker would never promote an RWS track. Single-hit Firm initiation is therefore a documented `[MODEL]` engine-fit choice for every mode; false alarms are controlled by the inherited Pfa 1e-6, not by multi-hit confirmation. It is not a claim about historical APG-66 initiation logic.
- **Coast 2.5 s, drop 5.0 s.** The 2.5 s coast exceeds the ~2.094 s single-bar RWS revisit so a Firm track survives until the return sweep; 5.0 s tolerates one missed pass plus a revisit. STT/ACM refresh at 40 Hz and SAM at 10 Hz.
- **Tuned gains `alpha_gain: 0.60`, `beta_gain: 0.30`.** The engine defaults 0.45/0.15 are not used. These `[MODEL]` gains were tuned for live tracking at the 25-40 Hz STT/ACM cadence, the 10 Hz SAM cadence and the scanned RWS revisit. They are illustrative tracker tuning, not sourced APG-66 constants.
- **Association gate `gate_gamma: 25.0`, the upper end of the realistic 16.27-25.0 band.** This is far below the legacy 500.0 wide gate and matches the numeric bound the Cold War MPRF radar uses. For reference, chi-square(3) 99.9% is 16.266 and chi-square(4) 99.9% is 18.467. The engine's gating statistic includes a Doppler residual in addition to the three position-Mahalanobis terms. During live `Apg66ConfigTests` development, 16.27 rejected valid alpha-beta detections from the co-altitude target after about 0.37 s (the track then only coasted), while 25.0 tracks cleanly to the end of each run. The value is therefore `[MODEL]` tuning driven by measured engine behavior, not an APG-66 specification or a pure three-DOF 99.9% threshold.
- **One track slot.** `max_tracks: 1` keeps the early baseline single-target across RWS/SAM/STT/ACM; SAM tracks one designated target while scanning. Multi-target TWS track files are excluded.

## Independent audit findings and resolution

A read-only audit subagent reviewed the initial slice and returned "not ready" with High findings H1-H3, Medium M1-M3, Low L1-L5 and Info notes. All were addressed before the candidate commit:

| ID | Finding | Resolution in candidate |
| --- | --- | --- |
| H1 | `init_m: 2`/`init_n: 3` never reaches Firm for RWS because initiation is tick-based (max 31 ticks ~0.258 s) while the RWS revisit is ~2.094 s. | `init_m: 1`/`init_n: 1` with explicit engine-fit `[MODEL]` rationale; live tests assert Firm acquisition in RWS and dedicated/SAM modes. |
| H2 | `bar_count: 4` at +/-60 deg half-width places bars at +/-60/+/-20 deg and misses the co-altitude target. | `bar_count: 1`; single azimuth bar at 0 deg elevation, +/-60 deg elevation half-width retained only as SAM/STT steering limit; live RWS/dedicated tests exercise a 0 deg elevation target. |
| H3 | RWS revisit (~2.094 s) exceeds old coast 2.0 s/drop 4.0 s, so an RWS track cannot survive to the next sweep. | `coast_threshold_s: 2.5`, `drop_threshold_s: 5.0`; live RWS test checks a fresh detection on the return sweep and a Firm track after the revisit. |
| M1 | Provenance wording treated family-level CWI/ground-mode capabilities as APG-66 baseline capabilities or later upgrades; baseline was not clearly labeled a model selection. | Asset header rewritten: early Block-10 baseline is `[MODEL]`, public sources describe the family; variant details (`[W]` V3 CW/APG-66T TWS/OCU AMRAAM, `[RT]` V2 TWS/ground mapping, `[TR]` A2G/CWI) are explained as excluded family capabilities; only RWS/SAM/STT/ACM authored. |
| M2 | Handoff was missing and the README handoff link pointed to `../Docs/...`, which from `configs/reference/README.md` resolves under `configs/Docs/` and is broken. | This handoff added; README link corrected to `../../Docs/Handoffs/APG66_REFERENCE_RADAR_IMPLEMENTATION.md`. |
| M3 | Only static config tests existed; no live detection/tracking tests. | Added live mounted-radar tests for RWS MPRF across two sweeps and for STT MPRF/LPRF, ACM LPRF and SAM MPRF/LPRF acquisition. |
| L1 | `hop_set_size: 4` was presented as sourced even though sources conflict (`[W]` Low-Power RF unit four; `[TR]` four in I/J; `[GS]` 16 total/pilot picks four). | Retagged `[MODEL]` in both waveforms and asset header with the three-source conflict stated. |
| L2 | Gate 16.27 was described as 3-DOF chi-square although the engine statistic also includes a Doppler residual. | Initially documented as stricter four-term; live testing then showed 16.27 rejects valid detections in this alpha-beta setup. Final `gate_gamma: 25.0` is explicitly documented as the upper end of the allowed 16.27-25.0 band, with the chi-square reference values and Doppler-residual caveat stated. |
| L3 | Hop test only range-checked emissions; it did not verify all four hop centers, one per emission, mask == 15. | Zero-allocation test now maps each measured emission to exactly one of the four centers within 1 Hz, counts matches, builds a four-bit mask, and asserts every emission maps, no wrong centers, mask `0b1111`, hop set 4, and exact `frequency_agility` flags. |
| L4 | Docs overclaimed coverage/scope (`CONTRACTS` "all current reference radars", `SENSOR_SCHEMA`, README coverage wording). | Scoped wording corrected in README, CONTRACTS and SENSOR_SCHEMA; README describes exactly what the tests cover and the tracker/engine-fit limitations. |
| L5 | Tautological `InRange(16.27, 25)` assertion; stale beamwidth rounding comment; LPRF inherited notch undocumented. | Test pins `25.0` and asserts it stays far below legacy 500; beamwidth comments carry full precision 0.06222805 / half 0.03111403 -> stored 0.03111; LPRF comment documents the inherited legacy +/-5 m/s blind-speed notch around multiples of 30.59 m/s. |

Additional work beyond the initial audit: the live tests exposed that the synthetic test airframe has no autopilot and pitches/dives within a fraction of a second, causing beam loss unrelated to the radar config. The test harness therefore applies a small closed-loop pitch damper (`StabilizeAirframe`) to both airframes during the engagement; it is test-only and changes no SimCore/SimCli behavior. The RWS live test runs 270 ticks (2.25 s), enough to cover two sweeps and the ~2.094 s revisit gap. Dedicated STT/ACM tests assert final Firm state with fresh detection age <= 0.15 s and valid estimate; SAM tests allow the engine's legitimate RWS raster interleaving alongside dedicated SAM dwells, require at least one dedicated SAM-mode emission, require evidence that a dedicated SAM dwell refreshed the Firm target track within 50 ms, allow final Firm or Coasting, and require the track still be Firm (not past coast) at the end. These assertions prove live acquisition and refresh behavior without claiming continuous SAM freshness beyond what the engine produced in the short run.

## Compatibility and hashes

| Check | Before AN/APG-66 | After AN/APG-66 | Reason |
| --- | --- | --- | --- |
| Reference config-set hash | `0x78bf4a1c32afbbb1` | `0x14ca2c1a38d0f7b8` | `BakeDirectory` now emits one additional pack, `radars/an-apg-66.simdef`. |
| New pack SHA-256 | n/a | `7CFA4918A96C2AFFDE0E34EC74698BAC8D20EC504409BD38BE7B1295DB795EE2` | Hash of `radars/an-apg-66.simdef` from the final bake. |
| All 14 pre-existing packs | 14 packs present | Byte-identical | Verified by comparing SHA-256 of every `.simdef` against a pre-change bake (`.tmp-apg66-pre`, removed after verification): both root atmosphere/terrain/airframe packs and all `reference/wwii`, `reference/cold-war` and `reference/modern` packs are SAME; only generated `packs.txt` changes to list the new pack. |
| Multi-body schema | `18` | `18` | Config-only addition; no hash-stream or snapshot-schema change. |
| Default `monte-carlo-pk` digest | `0x6d20f4d89a5dd4c9` | `0x6d20f4d89a5dd4c9` | Legacy direct-mode behavior unchanged. |

Pinned hash constants updated in `SimTests/Apg66ConfigTests.cs` (`ExpectedApg66PackSha256`), `SimTests/ReferenceConfigTests.cs` (`ExpectedConfigSetHash`) and `SimTests/SensorConfigTests.cs` (inline expected config-set hash). Reference radar count is asserted as six (five under `configs/reference/` plus the new modular asset).

## Tests added and updated

`SimTests/Apg66ConfigTests.cs` now has 4 test methods (one `[Fact]`, one `[Theory]` with five cases) = **8 cases**:

- `Apg66ModularAssetBakesAndResolvesEveryAuthoredModeProfile` — keys, exact pack SHA-256, component files never standalone; aperture MSA/monopulse/bar 1/gain/sidelobe/beamwidth/rates; tracker alpha-beta single-slot gains 0.60/0.30, single-hit Firm, coast 2.5/drop 5.0, gate 25.0 below wide gate; only frequency agility + legacy stage defaults; receiver fields; all seven profiles resolved and checked for waveform kind/regime/PRF/pulse width/band/coherence/polarization/ECCM/hop set/center/bandwidth/peak power/loss/duty; TWS and RAM fallback to base; per-profile inheritance of receiver/front-end/CCM.
- `MountedApg66RwsMprfAndLprfSwitchCleanlyWithZeroWarmAllocations` — mounts the baked asset on a synthetic airframe, warms switching/bus paths, then alternates RWS MPRF and RWS LPRF every 12 steps over a 48-step measured window; zero managed allocations and zero Gen-0 collections; every emission has RWS mode, correct waveform kind/PRF for the active command window, emitted bandwidth 1.6 MHz, exactly one of the four hop centers, hop set 4, exact frequency-agility flag, and 20 kW peak.
- `MountedApg66RwsMprfDetectsAndRetainsFirmCoAltitudeTrackAcrossSweeps` — live RWS MPRF with pitch-stabilized co-altitude target 15 km ahead; expects sustained raster emissions, Firm target track, fresh detection on the return sweep (age <= 0.25 s at 2.25 s) and Firm state plus valid estimate in 14000-18000 m X at the end.
- `MountedApg66DedicatedAndTrackWhileScanProfilesAcquireCoAltitudeTarget` — five live cases: STT MPRF 15000 Hz, STT LPRF override 2500 Hz, ACM LPRF 4000 Hz, SAM MPRF 12500 Hz, SAM LPRF override 2000 Hz. Asserts per-emission waveform kind/PRF/regime, expected bus mode (with RWS interleave allowed only for SAM and at least one dedicated mode dwell required), Firm acquisition, final active target track, and the freshness/endurance checks described above.

The test-side pitch damper and expected-hash updates are the only changes outside the new test file; no existing test expectation otherwise changed. The focused `Apg66` filter selects all 8 cases.

## Verification gates on the candidate

All gates were run by the lead from the final worktree after the last code/config edit; commands use the repository's in-process xUnit runner (`Skydwell.XunitRunner.dll ... SimTests.dll`) because local VSTest is blocked by the sandbox.

| Gate | Result |
| --- | --- |
| `dotnet format --verify-no-changes --no-restore` | **exit 0**; workspace-load warning only (PowerShell native-stderr wrapper noise). |
| `dotnet build -c Release -m:1 -nodeReuse:false` | **0 warnings / 0 errors**. |
| Standard suite (normal Release) | **821 total / 817 passed / 0 failed / 4 skipped**; xunit 29.635 s, wall 29.707 s. The four pre-existing `SharedTableTests` skips require `SKYDWELL_REFERENCE_ROOT`. |
| `dotnet build -c Release -p:SimInvariants=true -m:1 -nodeReuse:false` | **0 warnings / 0 errors**. |
| Invariant suite | **827 total / 823 passed / 0 failed / 4 skipped**; xunit 30.835 s, wall 30.911 s. |
| Normal Release rebuilt after invariant run | **0 warnings / 0 errors**. |
| Focused `Apg66` tests after normal rebuild | **8 total / 8 passed / 0 failed / 0 skipped**; xunit 0.533 s, wall 0.648 s. |
| `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/` | **exit 0**: `atmospheres=1 terrains=1 config-set-hash=0x14ca2c1a38d0f7b8 airframes=3`. |
| `dotnet run --project SimCli -c Release --no-build -- monte-carlo-pk` | **exit 0**: `scenarios=19 trials=3800 simulated-dwells=76000 outcome-digest=0x6d20f4d89a5dd4c9`; allocation **PASS** — radar-dwell `0 B/76000`, ewr-ew `0 B/16000`, chaff `0 B/12000`, whole-measured-pass `0 B`, control `360448 B/4096`; timing **PASS** — elapsed `1063.9 ms` against `30000.0 ms` budget. |
| `git diff --check` | Clean (exit 0). |
| Scope | `SimCore/` and `SimCli/` unchanged; all 14 pre-existing packs byte-identical; foreign untracked `calibration/tools/` and `Docs/CALIBRATION_TOOLS.md` never staged. |

## Independent review and closure

Pending independent Moldarium review of the candidate commit. The review report, verdict, outcome ID and any finding dispositions are recorded here, in the [checklist](../Tasks/PHASE_3E_REALISM_FIX_CHECKLIST.md) and in the [append-only log](../Tasks/PHASE_3E_LOG.md) in the closure commit; earlier-round reports, if any, are retained. No push is performed.
