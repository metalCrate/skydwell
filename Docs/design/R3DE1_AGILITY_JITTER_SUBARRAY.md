# R3-D/E-1 Frequency Agility, PRI Jitter, and Partitioned-ESA Beamwidth Note

Status: implemented in Phase 3E batch B16 (audit #38 in-scope part). Polarization mismatch loss
remains deferred to Future per D3. Tracker tiers, asymmetric antenna patterns/taper, per-radar
configs and EW pod limits remain separate R3-D/E slices.

## Problem

`RfEccmCapabilities.FrequencyAgility` and `PriJitter` existed in schema/configs but no kernel read
them; every ESA scheduled dwell emitted the full-aperture antenna beamwidth even when T/R modules
were partitioned among concurrent dwells.

## Model

- **Schedule metadata:** `ScheduledDwell` gains `ScheduleStep` (`u32`, the aperture's existing
  monotonic `ApertureState.PrfScheduleStep`) and `BeamwidthScale` (`double`, 1 for full aperture;
  legacy manually constructed dwells leaving 0 are treated as 1). No persistent or replay schema
  changes: `ScheduledDwell` is transient aperture output, and existing state/snapshot fields are
  unchanged.
- **FrequencyAgility:** when the waveform has the flag, `HopSetSize > 1`, and positive
  `BandwidthHz`, the total emitted bandwidth is treated as `HopSetSize` guard-spaced channels.
  Channel spacing is `bandwidth / HopSetSize`; channel centre is
  `center + ((step mod HopSetSize) - (HopSetSize-1)/2) * spacing`; instantaneous emission bandwidth
  is `0.8 * spacing` (20% guard). The emitted `RfEmission.CenterFrequencyHz`, `BandwidthHz`,
  detection/Doppler wavelength and RWR/DRFM latches therefore carry the actual hopped channel.
  `FrontEndReceiver` retunes to an agile transmitter's emitted channel (`rxEffective` centre =
  emitted centre, bandwidth = emitted instantaneous bandwidth) for own-target detection, jammer
  spectral-overlap and deception frequency checks. A narrowband reactive jammer latched to a
  previous channel is out of band on a later hop; a co-channel jammer still injects full noise.
  Schedule-step indexing is deterministic and repeats modulo `HopSetSize`.
- **PriJitter:** when the waveform has the flag and is not CW with positive `PrfHz`, emitted PRF
  is staggered deterministically by `ScheduleStep mod 8`: offsets
  `[-8%, +3%, -2%, +6%, -5%, +2%, -7%, +8%]` relative to nominal. Duty cycle, emission `PrfHz`,
  coherent processing gain (`PRF * dwell`), LPRF blind-speed ambiguity, RWR/DRFM latched PRF and
  tracker detections all carry the actual staggered value. A target exactly at the nominal LPRF
  blind speed can therefore fall outside the narrower blind-speed band on a jittered dwell.
  PRI jitter is deterministic from schedule step, not stochastic. The EW/DRFM kernel latches the
  actual emission centre/bandwidth/PRF through RWR detections; pulse-by-pulse predictive RGPO
  scheduling is not modeled (walk-off remains time-based), which is a limitation of the existing
  DRFM state model rather than a dead ECCM flag.
- **ESA sub-array beamwidth:** for explicit ESA dwells, `AllocatedTrFraction = allocTr/TotalTrModules`
  already scales emitted power and mainlobe gain; the scheduler now sets
  `BeamwidthScale = 1/sqrt(trFraction)` and `WaveformEmitter` emits
  `Antenna.HalfBeamwidthRad = apertureHalfBeamwidth * scale` (clamped to π) plus the transient
  `RfEmission.BeamwidthScale = scale`. A half-aperture dwell therefore widens the transmit beam by
  sqrt(2) while its emitted gain falls by 0.5. `FrontEndReceiver` applies the same transient scale
  to its effective receive antenna half-beamwidth (main/side classification), so target detection
  uses the widened beam on both transmit and receive; receive antenna gains keep their configured
  patterns while transmit power/gain carry the T/R partitioning factor. Unpartitioned ESA dwells
  and MSA dwells use scale 1 and keep full-aperture beamwidth. Scan-loss, sidelobe floor and
  detection geometry consume the emitted (widened) beamwidth; legacy emissions with transient
  `BeamwidthScale` 0/1 keep the configured receive pattern.
- **Opt-in:** flags absent leave CentreFrequencyHz, BandwidthHz, PrfHz, duty cycle and half-beam
  unchanged; Pk radar configs have no ECCM flags, so Pk digest remains B15 baseline
  `0xae489b757e6733c4`.

## Verification

- `ApertureWaveformTests.FrequencyAgilityAndPriJitterModulateEmissionsDeterministically`: 8-step
  hop grid across 80 MHz with 8 MHz channels and staggered PRFs; deterministic repeat modulo hop
  count; nominal behavior without flags.
- `ApertureWaveformTests.EsaPartitionedDwellsWidenBeamwidthInverseSqrtFraction`: two equal-priority
  TWS requests with 100 T/R modules each receive 50%, emit half gain and sqrt(2) beamwidth;
  unpartitioned request keeps full gain/beamwidth.
- `FrontEndEccmTests.FrequencyAgilityRetunesReceiverAndRejectsStaleNarrowbandJammerLatch`: actual
  hop channel9.985GHz/8MHz; stale narrowband jammer at9.995GHz/8MHz gives zero JS and unchanged
  SINR; co-channel jammer at9.985GHz degrades SINR.
- `FrontEndEccmTests.PriJitterBreaksNominalLprfBlindSpeed`: 600 m/s target against nominal
  PRF2000Hz (v_unamb30m/s, exact multiple) is blind, while ScheduleStep7 (+8%, emitted2160Hz,
  v_unamb32.4m/s, nearest blind speed distance15.6m/s > half-width15m/s) is detected.
- `ReferenceConfigTests.ModernRwrEsmInterceptsAesaWhileDrfmPodCapturesAndWalksOff`: modern AESA
  with agility+jitter is causally intercepted; RWR/DRFM latch an actual hop-grid centre (not
  nominal10GHz) and the0.8*15.625MHz=12.5MHz instantaneous channel bandwidth; RGPO walk-off still
  proceeds. This updates the previous exact-center/500MHz expectation under revised D2.
