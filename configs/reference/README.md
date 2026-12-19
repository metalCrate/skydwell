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
`atmospheres=1 terrains=1 config-set-hash=0x78bf4a1c32afbbb1 airframes=3`
(the current CLI summary only prints those fields; `SimTests/ReferenceConfigTests.cs`
asserts the complete inventory: 5 radars, 1 RWR/ESM, 1 EW pod and 2 ordnance packs).
The previous hash with the pre-tier WWII packs was `0x4d45631092f45cc8`.
The hash moved because the two WWII packs changed. Freya's fixed 90-byte base
tracker payload changed: `init_m`/`init_n` went from `3`/`25` to `1`/`1`, and its
omitted `imm:` now bakes the six fixed non-IMM defaults (`cv_process_noise_m2ps3: 2.0`,
`ca_process_noise_m2ps5: 20.0`, `transition_cv_to_cv: 0.96`, `transition_ca_to_ca: 0.92`,
`initial_vel_sigma_mps: 40.0`, `initial_accel_sigma_mps2: 20.0`) instead of the
previously authored `5.0`, `25.0`, `0.97`, `0.93`, `40.0`, `10.0`; Freya also adds
section `20`. Würzburg-Riese's base payload is unchanged (`init_m: 2`/`init_n: 9` and
its authored `imm` values are kept, now inert) while it adds section `18`
(`max_tracks: 1`) and section `20`. Cold War/Modern radar packs are byte-identical.
The sensor mount `asset:` paths are pack keys relative to `configs/`, so bake with
`configs/` as the source root rather than this subdirectory.

## Inventory

| Package | File | Baked pack key | Role / traits exercised |
| --- | --- | --- | --- |
| WWII | `wwii/freya-1940.yaml` | `reference/wwii/freya-1940.simdef` | `radar`: MSA mechanical search, non-coherent LPRF pulse, VHF band, `conical_scan` angle tracking, AM-jammable; `raw_blip` tracker with `init_m: 1`/`init_n: 1` and default 16-slot capacity |
| WWII | `wwii/wuerzburg-riese-1943.yaml` | `reference/wwii/wuerzburg-riese-1943.simdef` | `radar`: MSA mechanical acquisition/track, non-coherent LPRF pulse, UHF band, `conical_scan` angle tracking, AM-jammable; `raw_blip` tracker with `init_m: 2`/`init_n: 9` and `max_tracks: 1` |
| Cold War | `cold-war/mprf-fighter.yaml` | `reference/cold-war/mprf-fighter.simdef` | `airframe`: synthetic fighter platform carrying the MPRF radar (RCS + radar mount) |
| Cold War | `cold-war/mprf-fighter-radar.yaml` | `reference/cold-war/mprf-fighter-radar.simdef` | `radar`: MSA mechanically scanned, coherent MPRF pulse-Doppler, X band, monopulse, limited ECCM (`slb`, `leading_edge`) |
| Cold War | `cold-war/sarh-missile.yaml` | `reference/cold-war/sarh-missile.simdef` | `ordnance`: guided 6-DOF passive SARH missile with inline `seeker:` receiver/spec (X-band, gimbal, Doppler gate, coast/drop lifecycle, continuous illumination) |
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

Both WWII radars author `tracker.kind: raw_blip`, so they no longer run the digital
9-state IMM or extrapolate tracks. The tracker stores only the last plotted world
position with zero velocity/acceleration and a diagonal position covariance; a
Range+Az+El detection overwrites that plot, an angle-only detection keeps the last
plotted position and records the measured angles, and a query returns the last
plotted position with zero velocity/acceleration until the track drops. GNN
gating/initiation and the `coast_threshold_s`/`drop_threshold_s` lifecycle still
apply. Freya sets `init_m: 1`/`init_n: 1` (first hit is Firm) and omits `max_tracks`
(default 16-slot capacity). Würzburg-Riese keeps `init_m: 2`/`init_n: 9` (Firm only
after the second hit in the initiation window), authors `max_tracks: 1` so only one
track slot exists, and keeps an inert `imm:` block. Both emit optional radar section
`20` with kind `raw_blip` and zero gains; Freya omits `imm:` and bakes the fixed
schema-valid non-IMM defaults. No shipped reference asset uses `alpha_beta`; that
tier is available for authoring and is covered by the tracker-tier tests.

Simplifications are deliberate and illustrative:

- Freya is modelled as a VHF set, Würzburg-Riese as a UHF set; the round centre
  frequencies, powers, gains, noise figures and timing values are illustrative.
- Both use a single elevation bar at zero elevation (`bar_count: 1`,
  `elevation_half_width_rad: 0.0`), i.e. they search/track in the azimuth plane.
  The engine's MSA raster has no separate track-while-scan elevation pattern beyond
  `bar_count`; real lobe-switching / conical-scan mechanics are not a detailed
  servo model. Under the R1-D5 FOR rule, zero elevation width is an exact-boresight
  steering limit: these radars cannot designate off-plane STT/SAM targets unless
  `elevation_half_width_rad` is widened or a dedicated elevation gimbal is modeled
  in R3-D/E. Co-altitude/boresight-elevation tracks are unaffected.
- WWII package assets are radar definitions only. No fake ground-station airframe
  is shipped; world tests mount them on a clearly synthetic test carrier platform
  defined inline in `SimTests/ReferenceConfigTests.cs`.

### Cold War: MPRF fighter radar + passive SARH missile

`cold-war/mprf-fighter.yaml` and `cold-war/mprf-fighter-radar.yaml` provide the
"Cold War MPRF fighter" half of the Roadmap entry: a synthetic fighter platform
with an MSA, coherent MPRF pulse-Doppler X-band radar using monopulse angle
tracking and limited ECCM (`slb`, `leading_edge`). The radar is tracked in world
tests and is distinguishable from the modern AESA/LPI set and the WWII
non-coherent sets. Its aperture also declares `elevation_half_width_rad: 0.0`
(single elevation bar): under R1-D5 it can designate only targets at boresight
elevation; off-plane STT/SAM requires widening that width or the R3-D/E dedicated
elevation gimbal.

`cold-war/sarh-missile.yaml` provides the matching passive semi-active radar
homing missile. It is a guided `role: ordnance` body with an inline `seeker:`
block selecting `OrdnanceSeekerKind.SemiActiveRadar` (serialized as optional
ordnance pack section 7). The seeker is an independent passive receiver
(`role: one_way_intercept`) tuned to the illuminator's ~9.5 GHz X-band carrier.
It never reads the launcher's `TrackSlot`; each tick it evaluates the actual
emitted illuminator boresight/antenna toward the target (Leg 1) and its own
receive aperture toward the target-scattered return (Leg 2) through terrain,
4/3-Earth horizon, atmosphere and unified chaff path extinction. A separate rear-reference antenna pattern can gate lock
(`require_rear_reference`) and `require_continuous_illumination` selects pure
SARH versus an optional launcher-track midcourse datalink with `handoff_range_m`.
The plain non-rear-reference asset sets the illustrative
`guidance.nominal_closing_speed_mps: 950.0`, so the passive seeker supplies a
pure angle/angle-rate track and the guidance law uses that nominal closure
instead of the front-dish-only Doppler speed approximation (see
`Docs/CONTRACTS.md`, SARH seeker observable contract).

As with the ARH asset, all seeker numbers are illustrative. The reference SARH
asset is not tested against historical engagement envelopes; `SimTests/SarhSeekerTests.cs`
exercises analytical link parity, lock/coast/drop lifecycle, gimbal/rear-reference
gating and closed-loop world engagements using synthetic fixtures. No Cold War RWR
asset is included.

### Modern: AESA fighter + ARH missile + DRFM pod + RWR/ESM

`modern/aesa-fighter.yaml` mounts all three modern sensors: `aesa-radar.simdef`
(radar), `rwr-esm.simdef` (rwr) and `drfm-pod.simdef` (ew_pod). The RWR/ESM and DRFM
receiver are the engine's existing `role: rwr` / `role: ew_pod` standalone assets.

- **AESA radar:** ESA dwell/T-R scheduling (`total_tr_modules: 1200`), monopulse,
  wideband `lpi_agile` waveform with `hop_set_size: 32`, and the full ECCM flag set
  (SLB, SLC, leading edge, range-Doppler consistency, phase anomaly, frequency
  agility, LPI waveform, PRI jitter, home-on-jam). The wide bandwidth, hop count,
  power and aperture numbers are illustrative. The optional explicit NCTR
  capability flags (`nctr_hrr`/`nctr_jem`) are intentionally omitted from this
  reference asset, and `aesa-fighter.yaml` omits `propulsion_kind` (targets default
  Unknown), so the shipped reference engagement reports no NCTR classification;
  authors opt in by adding the flags and target propulsion kind.
  This radar asset also omits `front_end`/`ccm` stage overrides, so it inherits the
  canonical legacy world-radar defaults; the RWR, EW pod and SARH seeker reference assets
  likewise omit their optional `front_end` mappings and inherit legacy front-end defaults.
  Per-asset stage config authoring exists for era-specific assets, but no era-tuned
  reference profile is shipped yet.
- **RWR/ESM:** one `role: rwr` asset models both warning and ESM with a wide
  multi-band passband and a full-sphere antenna. The schema now supports an
  optional `elevation_coverage` mapping (local min/max elevation blind cones and
  a `has_elevation_measurement` azimuth-only flag), but this reference asset
  deliberately omits it and remains full-sphere. The schema also supports an
  optional `measurement_quality` mapping (IFM frequency/bandwidth/PRI sigmas), but
  this reference asset omits it and keeps ideal measurements; there is still no
  separate ESM role or built-in era-calibrated quality profiles, but EW threat
  latching is identity-free (measured RF/bearing cells only; `LatchedEmitter` removed
  in schema 14), so the remaining reference limits are the full-sphere ideal
  receiver and illustrative (not calibrated) parameters.
- **DRFM pod:** `drfm_repeater` with coherent MPRF emission and illustrative AM,
  range and velocity deception offsets. The asset omits `measurement_quality` and
  therefore uses the legacy ideal IFM/PDW receiver; authors may add that mapping to
  model realistic pod intercept errors. It also omits `pod_limits`, so it keeps the
  legacy full-360° receive FOR, simultaneous receive/transmit, 0.5 s intercept hold
  and receiver antenna as transmit pattern; authors may add `pod_limits` for a
  restricted FOR, no look-through while emitting, a configurable hold timeout and a
  separate Tx antenna. RGPO/VGPO walk-off rates, maxima and dump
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
dwells, and apply to every tracker tier. The Cold War and Modern radars omit
`tracker.kind` and remain on the default `imm_kalman` tier: they size `init_n` to
cover their dwell cadence (the Cold War MPRF radar uses 2 hits in 9 and the modern
sets use 2 hits in 5) and use a wide association gate (`gate_gamma: 500`; the Cold
War MPRF radar uses the strict 3D chi-square gate `gate_gamma: 25.0`) so the first
track update can bridge the closing-speed prediction uncertainty of a new track.

The WWII radars use `kind: raw_blip`, which never extrapolates: Freya's first plot
is Firm (`init_m: 1`/`init_n: 1`, default 16-slot capacity), while Würzburg-Riese
needs 2 hits in 9 updates and is limited to one track slot (`max_tracks: 1`). An
`alpha_beta` radar defaults to `alpha_gain: 0.45`/`beta_gain: 0.15`; its optional
`imm:` block is used only for `cv_process_noise_m2ps3` (prediction variance
inflation) and `initial_vel_sigma_mps` (initial velocity variance), with defaults
2.0 and 40.0 when omitted. `raw_blip` ignores `imm:` entirely. These are
illustrative reference settings tuned to exercise the engine paths, not
operational tracker designs. Changing a radar's dwell rate may require resizing
`init_n`.
