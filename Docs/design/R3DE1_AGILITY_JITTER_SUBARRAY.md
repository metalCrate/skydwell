# R3-D/E-1 Frequency Agility, PRI Jitter, and Partitioned-ESA Beamwidth Note

Status: implemented in Phase 3E batch B16 (audit #38 in-scope part); review #637 findings B16-F1..F5
addressed in the recheck candidate. Polarization mismatch loss remains deferred to Future per D3.
Tracker tiers, asymmetric antenna patterns/taper, per-radar configs and EW pod limits remain separate
R3-D/E slices.

## Problem

`RfEccmCapabilities.FrequencyAgility` and `PriJitter` existed in schema/configs but no kernel read
them; every ESA scheduled dwell emitted the full-aperture antenna beamwidth even when T/R modules
were partitioned among concurrent dwells. Tick-indexed sequencing also aliased with normal dwell
cadences (15/30/60 Hz at a 120 Hz world tick): a counter incremented every tick repeats the same
modulo-8 jitter/PRI and modulo-hop channel values on emitted dwells unless it advances per emission.

## Model

- **Emission-sequence metadata (transient, no persistent schema change):** `ScheduledDwell` gains
  `ScheduleStep` and `BeamwidthScale`. `ApertureState.PrfScheduleStep` is now a **dwell-emission
  sequence counter**: it advances by the number of dwells actually emitted on a `Step` (`+= count`
  only when `count > 0`) and does not advance on idle ticks. All dwells emitted in the same tick
  receive consecutive indices (`base + count`); a single MSA dwell gets the base index. The stored
  state field type/layout is unchanged (snapshot continues to serialize the `u32` counter), but its
  value now counts emitted dwells rather than scheduler ticks. This removes cadence aliasing: at a
  120 Hz world tick, 15 Hz search (emit every 8 ticks), 30 Hz track (every 4), and 60 Hz STT
  (every 2) all cycle through every hop channel and every jitter offset. `BeamwidthScale` is 1 for
  full aperture/MSA/ESA background search; explicit partitioned ESA dwells set `1/sqrt(trFraction)`.
  Legacy manually constructed dwells leaving `ScheduleStep=0`/`BeamwidthScale=0` behave as index 0
  and full aperture (`<=0` treated as 1); finite `0 < scale < 1` is rejected.
- **FrequencyAgility:** active only when the waveform has the flag, `HopSetSize > 1`, and finite
  positive `BandwidthHz` (shared `WaveformEmitter.IsFrequencyAgilityActive` predicate for both
  `WaveformConfig` and emitted `RfEmission`). `BandwidthHz` is the total `HopSetSize`-channel hop
  span; spacing `B/H`; channel centre
  `f0 + ((step mod H) - (H-1)/2) * spacing`; instantaneous emission bandwidth `0.8 * spacing` (20%
  guard). Validation rejects a configuration whose lowest hop centre
  `f0 - (H-1)/2 * spacing` is nonpositive. The emitted `RfEmission.CenterFrequencyHz`,
  `BandwidthHz`, detection/Doppler wavelength and RWR/DRFM latches carry the actual hopped channel.
  `FrontEndReceiver.ComputeEffectiveReceiver` retunes to the emitted channel (centre and
  instantaneous bandwidth) only when the shared active predicate is true: a flag set with
  `HopSetSize<=1` or zero bandwidth does not retune. A narrowband reactive jammer latched to a
  previous channel is out of band on a later hop; a co-channel jammer still injects full noise.
- **PriJitter:** active only when the waveform has the flag, is not CW, and has finite positive
  `PrfHz` (`WaveformEmitter.IsPriJitterActive`). Emitted PRF is staggered deterministically by
  emission sequence mod 8: offsets `[-8%, +3%, -2%, +6%, -5%, +2%, -7%, +8%]` relative to nominal.
  Validation rejects waveforms whose worst-case peak duty `PulseWidthS * PrfHz * 1.08 > 1`.
  Duty cycle, emission `PrfHz`, coherent processing gain (`PRF * dwell`), LPRF blind-speed
  ambiguity, RWR/DRFM latched PRF and tracker detections all carry the actual staggered value. A
  target exactly at the nominal LPRF blind speed can fall outside the narrower blind-speed band on
  a jittered dwell. `WaveformEmitter.ComputeEmittedProcessingGainLin(in waveform, in dwell)` returns
  processing gain for the actual emitted carrier bandwidth/PRF; the config-only
  `ComputeProcessingGainLin(in waveform, double dwellS)` remains the nominal helper for callers
  without a scheduled dwell (e.g. the LPI time-bandwidth baseline). PRI jitter is deterministic
  schedule stagger, not stochastic. The EW/DRFM kernel latches the actual emission
  centre/bandwidth/PRF through RWR detections; pulse-by-pulse predictive RGPO scheduling is not
  modeled (walk-off remains time-based), an explicit limitation of the existing DRFM state model
  rather than a dead ECCM flag.
- **ESA sub-array beamwidth and gain:** for explicit ESA dwells,
  `AllocatedTrFraction = allocTr/TotalTrModules = f` already scales emitted `PeakPowerW` by `f` and
  emitted mainlobe gain by `f`. The scheduler sets `BeamwidthScale = 1/sqrt(f)`; `WaveformEmitter`
  emits `Antenna.HalfBeamwidthRad = apertureHalfBeamwidth * scale` (clamped to pi) and transient
  `RfEmission.BeamwidthScale = scale`. `FrontEndReceiver.ComputeEffectiveReceiver` applies the
  transient factor to the receive pattern: half-beamwidth scales by `scale` (wider), and both
  receive `MainlobeGainLin` and absolute `SidelobeGainLin` scale by
  `1/scale^2 = f`. Thus a half-aperture dwell has a sqrt(2)-wider transmit and receive beam, half
  transmit power, half transmit mainlobe gain, and half receive main/sidelobe gain; two-way skin
  power scales as `f^3` (transmit power `f` x transmit gain `f` x receive gain `f`), conserving the
  aperture gain-beamwidth product and avoiding overstating jamming sensitivity. Unpartitioned ESA
  and MSA dwells use scale 1 and keep full-aperture patterns. Scan-loss, sidelobe floor and
  detection geometry consume the widened beamwidth; legacy emissions with transient
  `BeamwidthScale` 0/1 keep configured receive patterns.
- **World wiring:** `SimWorld.Rf` computes one `dwellRx = FrontEndReceiver.ComputeEffectiveReceiver
  (in radarRx, in radarTx)` per emitted dwell and uses it consistently for target culling
  (`RfCulling.FilterTargetsPrevalidated`), emission/jammer culling
  (`RfCulling.FilterEmissionsPrevalidated`), chaff partitioning cells
  (`BuildRadarTargetDescriptors`: effective bandwidth, widened `AngleHalfWidthRad` from emission),
  `CounterCountermeasureGate.Evaluate` wavelength, and the tracker fallback centre frequency. The
  public `FrontEndReceiver` overloads still receive the configured receiver and derive the same
  effective receiver internally from the emitted transmitter, so external callers and world calls
  agree. `RfCullingTests.EffectiveReceiverWidensAndScalesPartitionedEsaForCulling` proves a target
  outside the configured 0.05 rad receive beam is culled with configured `radarRx` but survives
  with the effective sqrt(2)-widened half-aperture receiver for an agile/partitioned emission.
- **Opt-in:** flags absent leave centre/bandwidth/PRF/duty/half-beam unchanged; Pk radar configs have
  no ECCM flags, so Pk digest remains B15 baseline `0xae489b757e6733c4`.

## Verification

- `ApertureWaveformTests.FrequencyAgilityAndPriJitterModulateEmissionsDeterministically`: 8-step
  hop grid across 80 MHz with 8 MHz channels and staggered PRFs; deterministic repeat modulo hop
  count; nominal behavior without flags; emitted vs nominal LPI processing gain.
- `ApertureWaveformTests.WaveformEmitterRejectsNonpositiveHopPlacementAndJitterDutyOverflow`:
  nonpositive lowest hop centre rejected in `Emit` and `ComputeEmittedProcessingGainLin`; nominal
  duty 1.0 rejected under +8% jitter; 0.9 nominal duty emits +8% peak duty 0.972.
- `ApertureWaveformTests.EsaPartitionedDwellsWidenBeamwidthInverseSqrtFraction`: two equal-priority
  TWS requests with 100 T/R modules each receive 50%, emit half gain and sqrt(2) beamwidth;
  unpartitioned request keeps full gain/beamwidth.
- `ApertureWaveformTests.SchedulerEmissionSequenceCyclesAllAgileHopsAndJitterOffsetsAcrossCadences`:
  real `ApertureScheduler.Step` at 120 Hz ticks; 15 Hz search, 30 Hz TWS, 60 Hz STT all emit enough
  dwells to visit all 8 hop centres and all 8 jitter offsets (tick-indexed aliasing would fail).
- `FrontEndEccmTests.FrequencyAgilityRetunesReceiverAndRejectsStaleNarrowbandJammerLatch`: actual
  hop channel 9.985 GHz/8 MHz; stale narrowband jammer at 9.995 GHz/8 MHz gives zero JS and
  unchanged SINR; co-channel jammer at 9.985 GHz degrades SINR.
- `FrontEndEccmTests.PriJitterBreaksNominalLprfBlindSpeed`: 600 m/s target against nominal
  PRF 2000 Hz (v_unamb 30 m/s, exact multiple) is blind, while ScheduleStep7 (+8%, emitted 2160 Hz,
  v_unamb 32.4 m/s, nearest blind speed distance 15.6 m/s > half-width 15 m/s) is detected.
- `FrontEndEccmTests.EsaSubarrayBeamwidthWidensReceivePatternForDetection`: near target inside the
  sqrt(2)-widened receive beam, outside the configured 0.05 rad beam; widened-RX Sinr >100x.
- `FrontEndEccmTests.EffectiveReceiverAppliesAgileTuningAndPartitionGainScale`: tuned centre/BW,
  halfbeam sqrt(2), receive main/side gains 0.5; inactive hop configuration stays unchanged.
- `FrontEndEccmTests.EsaPartitionedDwellScalesTwoWayPowerByFractionCubed`: half-aperture emission
  gives half-aperture Sinr ratio 0.5^3 = 0.125 versus full aperture.
- `RfCullingTests.EffectiveReceiverWidensAndScalesPartitionedEsaForCulling`: configured full-aperture
  receiver culls the off-beam target; effective agile/partitioned receiver survives.
- `ReferenceConfigTests.ModernRwrEsmInterceptsAesaWhileDrfmPodCapturesAndWalksOff`: modern AESA
  with agility+jitter is causally intercepted; RWR/DRFM latch an actual hop-grid centre (not
  nominal 10 GHz) and the `0.8*15.625MHz=12.5MHz` instantaneous channel bandwidth; RGPO walk-off
  still proceeds. This updates the previous exact-center/500MHz expectation under revised D2.
