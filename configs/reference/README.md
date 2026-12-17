# Reference configuration packages (Roadmap Phase 3)

These authoring YAML packages are the **illustrative reference configs** for the
Roadmap Phase 3 "Reference configs" deliverable. They are baked and validated by
the existing `SimCli` `ConfigBaker`/`SimDef` pipeline (no new YAML schema or binary
pack section is introduced by this directory).

> **Provenance and calibration:** every number in these files is an illustrative,
> synthetic authoring value. None of it is a historical calibration, a measured
> system characteristic, or backed by a primary source. `meta.estimates` on the
> airframes says the same thing in machine-readable form. Do not cite these files
> as historical performance data.

Verify and bake the whole `configs/` root (mount paths are relative to that root):

```text
dotnet run --project SimCli -c Release -- verify-configs configs/
```

At the time of writing that prints
`atmospheres=1 terrains=1 config-set-hash=0xed8afce1c998f5e1 airframes=3`
(the current CLI summary only prints those fields; `SimTests/ReferenceConfigTests.cs`
asserts the complete inventory: 5 radars, 1 RWR/ESM, 1 EW pod and 1 ordnance pack).
The sensor mount `asset:` paths are pack keys relative to `configs/`, so bake with
`configs/` as the source root rather than this subdirectory.

## Inventory

| Package | File | Baked pack key | Role / traits exercised |
| --- | --- | --- | --- |
| WWII | `wwii/freya-1940.yaml` | `reference/wwii/freya-1940.simdef` | `radar`: MSA mechanical search, non-coherent LPRF pulse, VHF band, `conical_scan` angle tracking, AM-jammable |
| WWII | `wwii/wuerzburg-riese-1943.yaml` | `reference/wwii/wuerzburg-riese-1943.simdef` | `radar`: MSA mechanical acquisition/track, non-coherent LPRF pulse, UHF band, `conical_scan` angle tracking, AM-jammable |
| Cold War | `cold-war/mprf-fighter.yaml` | `reference/cold-war/mprf-fighter.simdef` | `airframe`: synthetic fighter platform carrying the MPRF radar (RCS + radar mount) |
| Cold War | `cold-war/mprf-fighter-radar.yaml` | `reference/cold-war/mprf-fighter-radar.simdef` | `radar`: MSA mechanically scanned, coherent MPRF pulse-Doppler, X band, monopulse, limited ECCM (`slb`, `leading_edge`) |
| Modern | `modern/aesa-fighter.yaml` | `reference/modern/aesa-fighter.simdef` | `airframe`: synthetic low-observable fighter platform mounting AESA radar, RWR/ESM and DRFM pod |
| Modern | `modern/aesa-radar.yaml` | `reference/modern/aesa-radar.simdef` | `radar`: ESA/AESA, monopulse, wideband frequency-agile LPI (`lpi_agile`, hop set 32), full modern ECCM flag set, 1200 T/R modules |
| Modern | `modern/rwr-esm.yaml` | `reference/modern/rwr-esm.simdef` | `rwr`: wideband one-way intercept, multi-band passband, full-sphere (engine limit), no ECCM assertion |
| Modern | `modern/drfm-pod.yaml` | `reference/modern/drfm-pod.simdef` | `ew_pod`: one-way intercept receiver, `drfm_repeater` coherent MPRF deception waveform with AM/range/velocity offsets, RGPO/VGPO walk-off then dump |
| Modern | `modern/arh-seeker.yaml` | `reference/modern/arh-seeker.simdef` | `radar`: small X-band ESA active radar seeker (monopulse, MPRF, 256 T/R modules) |
| Modern | `modern/arh-missile.yaml` | `reference/modern/arh-missile.simdef` | `ordnance`: guided 6-DOF missile with motor, RCS and an onboard `radar` sensor mount to the ARH seeker |

## What is modelled, and what is not

### WWII: Freya / Würzburg-Riese conical scan

Both sets are `role: radar` with `steering: msa`, `kind: non_coherent_pulse`,
`coherence: non_coherent`, `prf_regime: lprf` and `angle_tracker: conical_scan` on
both the aperture and the receiver, with no ECCM flags. `CounterCountermeasureGate`
therefore applies the conical-scan AM angle bias to these receivers, while the
monopulse receivers in the later packages are immune (see
`ReferenceConfigTests.WorldWarTwoConicalScanRadarsAreAmBiasedWhileMonopulseIsImmune`).

Simplifications are deliberate and illustrative:

- Freya is modelled as a VHF set, Würzburg-Riese as a UHF set; the round centre
  frequencies, powers, gains, noise figures and timing values are illustrative.
- Both use a single elevation bar at zero elevation (`bar_count: 1`,
  `elevation_half_width_rad: 0.0`), i.e. they search/track in the azimuth plane.
  The engine's MSA raster has no separate track-while-scan elevation pattern beyond
  `bar_count`; real lobe-switching / conical-scan mechanics are not a detailed
  servo model.
- WWII package assets are radar definitions only. No fake ground-station airframe
  is shipped; world tests mount them on a clearly synthetic test carrier platform
  defined inline in `SimTests/ReferenceConfigTests.cs`.

### Cold War: MPRF fighter radar is present; SARH missile is intentionally absent

`cold-war/mprf-fighter.yaml` and `cold-war/mprf-fighter-radar.yaml` provide the
"Cold War MPRF fighter" half of the Roadmap entry: a synthetic fighter platform
with an MSA, coherent MPRF pulse-Doppler X-band radar using monopulse angle
tracking and limited ECCM (`slb`, `leading_edge`). The radar is tracked in world
tests and is distinguishable from the modern AESA/LPI set and the WWII
non-coherent sets.

**This package does not contain a SARH missile, and nothing here should be read as
SARH support.** A semi-active radar homing missile carries a passive radar
receiver/seeker that homes on reflected energy from the launcher's illumination.
The engine currently has:

- guided ordnance with an onboard **active** radar seeker (`sensor_mounts` +
  `SetOrdnanceActiveSeeker`), which is what the modern ARH missile uses; and
- `BindOrdnanceToLauncherTrack`, which only hands the launcher radar's track
  estimate to guidance as a midcourse datalink-like input. It is not an onboard
  passive seeker and does not model illumination, reflected-energy reception, or
  semi-active homing.

Labelling the launcher-track path as "SARH" would therefore misrepresent the
physics. The Cold War SARH missile remains blocked on an explicit passive-seeker /
launcher-illumination model and schema decision (new seeker definition and
runtime state, not just a YAML label). No Cold War RWR asset is included either.

### Modern: AESA fighter + ARH missile + DRFM pod + RWR/ESM

`modern/aesa-fighter.yaml` mounts all three modern sensors: `aesa-radar.simdef`
(radar), `rwr-esm.simdef` (rwr) and `drfm-pod.simdef` (ew_pod). The RWR/ESM and DRFM
receiver are the engine's existing `role: rwr` / `role: ew_pod` standalone assets.

- **AESA radar:** ESA dwell/T-R scheduling (`total_tr_modules: 1200`), monopulse,
  wideband `lpi_agile` waveform with `hop_set_size: 32`, and the full ECCM flag set
  (SLB, SLC, leading edge, range-Doppler consistency, phase anomaly, frequency
  agility, LPI waveform, PRI jitter, home-on-jam). The wide bandwidth, hop count,
  power and aperture numbers are illustrative.
- **RWR/ESM:** one `role: rwr` asset models both warning and ESM with a wide
  multi-band passband and a full-sphere antenna. The current schema has only a
  circular half-beamwidth and no era-specific elevation coverage mask or separate
  ESM role, so those are engine limits, not claimed capabilities.
- **DRFM pod:** `drfm_repeater` with coherent MPRF emission and illustrative AM,
  range and velocity deception offsets. RGPO/VGPO walk-off rates, maxima and dump
  duration are illustrative; the engine's leading-edge / range-Doppler-consistency
  gates may reject the deception against the AESA radar (burn-through is expected
  from the link budget; the pod still captures and walks off in world tests).
- **ARH missile:** a guided `role: ordnance` body with motor, RCS and one onboard
  `radar` mount pointing at `modern/arh-seeker.simdef`. The ARH behaviour is the
  engine's active-seeker path: the scenario powers the missile's mounted radar and
  calls `SimWorld.SetOrdnanceActiveSeeker(missile, true)`. The missile then tracks
  the target from its own radar's tracks and needs no launcher binding. The seeker
  radar is a separate small-aperture asset with its own illustrative MPRF waveform,
  track filters and terminal rate. This is active radar homing, not SARH.
- **Airframes:** both reference fighter airframes reuse the synthetic station
  geometry from `configs/synthetic-airframe.yaml` with illustrative mass/thrust
  scaling, RCS profiles and sensor mount offsets. Their flight dynamics are
  placeholders and are not calibrated; only the RCS/mount fit is relevant to the
  RF reference scenarios.

## Tracker tuning note

`TrackerConfig.InitM`/`InitN` count tracker updates (simulation ticks), not radar
dwells. Reference trackers therefore size `init_n` to cover their dwell cadence
(e.g. Freya's 10 Hz search cadence with 3 hits and a 25-update window; 30 Hz STT
sets with 2 hits in 9; the modern 60 Hz sets with 2 hits in 5) and use a wide
association gate (`gate_gamma: 500`) so the first track update can bridge the
closing-speed prediction uncertainty of a new track. These are illustrative
reference settings tuned to exercise the engine paths, not operational tracker
designs. Changing a radar's dwell rate may require resizing `init_n`.
