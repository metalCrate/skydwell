# R2-D-8 Gated NCTR Note

Status: **verified** in Phase 3E batch B25 (review #703 approved `66c55a4`, findings none);
**audit #10 is fully verified (17/35).** NCTR is now an explicit receiver capability gated by coherent
pulse-Doppler processing and the target's physical propulsion/class, rather than an unconditional
side effect of SNR and bandwidth/aspect.

## Problem

`FrontEndReceiver` previously reported `HighRangeResolution` for any detected target when
`snrLin >= 10` and `effBwHz >= 100 MHz`, otherwise `JetEngineModulation` when `|tgtToRadarLocal.X| >= 0.7`
— even for non-coherent WWII radars, piston aircraft, missiles, chaff or unclassified bodies.

## Model

- **Capabilities:** `RfEccmCapabilities` gains two explicit bits:
  `NctrHighRangeResolution = 1 << 9` and `NctrJetEngineModulation = 1 << 10`. YAML `eccm_flags`
  accepts `nctr_hrr`/`nctr_high_range_resolution` and `nctr_jem`/`nctr_jet_engine_modulation`.
  `SimDef`/`ConfigBaker`/`RfDefinitionValidation` and `WaveformEmitter.ValidateWaveform` (sharing
  `RfDefinitionValidation.AllEccmFlags`) accept the wider `0x7FF` mask; unknown bits above it
  remain rejected on both receiver and waveform ECCM flag lists. Existing assets without those
  flags have `None` NCTR capability, so
  the reference configs/config hash and Pk digest are unchanged.
- **Target class:** `RfTargetPropulsionKind { Unknown=0, PistonPropeller=1, Jet=2, Missile=3,
  Chaff=4, None=5 }` and `RfTargetDescriptor.PropulsionKind` (default `Unknown`, the safe no-NCTR
  default). Validation rejects undefined enum values in `FrontEndReceiver` and `RfCulling`.
  World target pool assignment: airframe targets inherit `AirframeDefinition.PropulsionKind`
  (default `Unknown`, opt-in authored), ordnance targets are `Missile`, ballistic targets are
  `None`, resolved chaff targets are `Chaff`. Pk target is `Jet`. Kernel callers can also set
  the descriptor directly.
- **Airframe authoring:** optional root YAML scalar `propulsion_kind: unknown|piston_propeller|
  jet|none` (aliases `piston`) on `role: airframe` bakes to optional role-local binary section
  id `11` for `Airframe` (flags=0, version=1, 1 byte enum); absent mapping leaves legacy packs
  byte-identical and defaults `Unknown`. `piston_propeller`, `jet`, and `none` are the airframe
  values; `missile`/`chaff`/unknown strings are rejected at bake. `AirframeDefinition` preserves
  the kind through its With-copy operations.
- **Gating in `EvaluateRadarTargets`:** after a detection draw succeeds, NCTR is computed only
  when `snrLin >= 10`, `rxEffective.Coherence == CoherentPulseDoppler`, and the target is a
  propelled aircraft class (`Jet` or `PistonPropeller`). Then:
  - `HighRangeResolution` iff receiver has `NctrHighRangeResolution` capability and
    `effBwHz >= 100e6` (higher priority, as before);
  - otherwise `JetEngineModulation` iff receiver has `NctrJetEngineModulation` capability, target
    is `Jet`, and nose/tail aspect `|tgtToRadarLocal.X| >= 0.7`.
  Piston props, missiles, chaff, `None`, and `Unknown` targets never receive JEM; missiles, chaff,
  `None`, and `Unknown` never receive HRR. Non-coherent receivers never receive either kind.
  Track fusion continues to refresh `TrackSlot.Nctr` from non-`None` detections; track-level
  classification persistence semantics are unchanged.
- **Reference assets:** the modern AESA reference asset does not include the new flags and its
  airframe omits `propulsion_kind`, so the shipped examples remain non-NCTR/Unknown by default;
  authors opt in by adding the capability flags and airframe propulsion kind. No reference YAML
  was changed.

## Verification

- `FrontEndEccmTests.NctrRequiresExplicitCapabilityCoherenceAndTargetClass`: with high-SNR
  nose-on target, JEM requires the JEM capability + coherent receiver + Jet target; no
  capability, non-coherent receiver, piston, missile, chaff, None and Unknown all yield `None`.
  HRR requires the HRR capability + coherent receiver + `>=100 MHz` effective bandwidth + Jet or
  PistonPropeller target; missile/chaff/None/Unknown, missing capability, non-coherent receiver,
  and 2 MHz narrowband sets yield `None`. Uses deterministic `BypassCfarThreshold` and clear-sky
  config to isolate NCTR gating.
- D2 fixture updates: `ReceiverModelsBurnThroughClutterNotchEclipsingBlindSpeedCfarAndGlint`
  now uses `MakeRadarRx(eccm: NctrJetEngineModulation)` and `MakeTarget` defaults
  `PropulsionKind = Jet` because the old expectation relied on universal JEM; it still asserts
  beam aspect `None` and nose-on high-SNR `JetEngineModulation`.
  `SensorConfigTests.CorruptedBinaryAndDanglingOrMismatchedMountsAreRejected` uses unknown ECCM bit
  `0x1000` instead of now-valid `0x0200`.
- `ReferenceConfigTests.AirframePropulsionKindOptionalSectionBakesAndLoadsLegacyUnknown`:
  modern AESA airframe without mapping loads `Unknown`; appended `propulsion_kind: jet` loads
  `Jet` with mass/mounts intact; `missile` and `warp` are rejected as `InvalidDataException`.
- `ApertureWaveformTests` (review F1 fix): `WaveformEmitter.Emit` accepts a waveform carrying
  `NctrHighRangeResolution | NctrJetEngineModulation` in `EccmFlags` and emits those flags, while
  bit `1 << 12` above `0x7FF` still throws `ArgumentOutOfRangeException`.
- `ReferenceConfigTests.WaveformAndReceiverNctrCapabilityFlagsBakeLoadAndEmit`: augmenting both
  `waveform.eccm_flags` and `receiver.eccm_flags` in `modern/aesa-radar.yaml` with `nctr_hrr,
  nctr_jem` bakes and loads a `RadarDefinition` carrying both bits on waveform and receiver;
  `WaveformEmitter.Emit` propagates them into the emission; an unknown flag name is rejected as
  `InvalidDataException`. `Docs/AIRFRAME_SCHEMA.md` documents optional root `propulsion_kind`
  (values, default Unknown, rejected strings, optional section 11).
- Lead gate: format pass; Release 0w/0e; ApertureWaveform 20/20; Reference 16/16; full standard
  502/498/0/4; SIM_INVARIANTS 504/500/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest
  `0xae489b757e6733c4` unchanged, allocation/timing PASS 1012.5 ms; analyzer fixtures pass;
  benchmark n=130 radars on mean 1.089 ms, p50 1.013, p99 1.840, max 12.732, alloc 15,144 B;
  off mean 0.134, p50 0.127, p99 0.209, alloc 4,640 B, gen0=0.
