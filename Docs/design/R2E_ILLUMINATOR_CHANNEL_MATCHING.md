# R2-E Illuminator Channel Matching and Flood/HOJ Bypass Note

Status: **verified** in Phase 3E batch B30 (review #738 approved `dc55eff`, findings none),
completing the R2-E item 3 illuminator frequency/channel-code matching requirement and the
remaining audit #34 open item (after B27 seeker DRFM/CCM, B28 per-seeker CCM authoring and B29
bistatic chaff cell). **Audit #34 is fully verified (19/35).** Seeker-side HOJ/SLC gate fallback
remains an optional disclosed extension, not an audit #34 requirement.

## Problem

`SarhSeekerKernel.IsIlluminatorEligible` accepted any radar emission whose frequency interval
overlapped the seeker receiver's tuned passband. With a wide receiver passband, a hostile radar on
an unrelated channel (different centre frequency) could be selected as illuminator when it
overlapped the receiver — or captured a latched seeker — merely by appearing first on the bus or
by preferred-handle ordering. There was no explicit flood/HOJ illumination mode to deliberately
accept an unmatched channel.

## Model

- **Tuned channel match:** after the existing eligibility checks (live eligible radar mode/waveform,
  valid finite power/frequency/bandwidth, passband band+frequency overlap), an illuminator is
  accepted only when
  `|emission.CenterFrequencyHz - seekerReceiver.CenterFrequencyHz| <= max(1.0, emission.BandwidthHz)`.
  The seeker's tuned carrier must lie within one emission channel bandwidth of the illuminator
  centre. A radar 6 MHz away with a 2 MHz emission channel is rejected even inside a wide 20 MHz
  receiver passband; an emission within one channel bandwidth (e.g. 1.9 MHz offset) remains
  eligible. The check is independent of emitter identity/order; latching does not keep an
  otherwise-ineligible hostile emitter eligible.
- **Explicit flood/HOJ bypass:** `SarhSeekerSpec.FloodIllumination` (default false; optional last
  constructor argument `bool floodIllumination = false`, preserved by `WithCcm`) sets flag bit 3
  (`0x08`) in the existing SRH seeker section-7 `flags` byte; payload length stays 151 bytes and
  legacy flags (`0x00..0x07`) are unchanged. Optional YAML `seeker.flood_illumination: true`
  authors it. When true, the tuned-centre check is skipped and any otherwise-eligible in-passband
  emission may illuminate (explicit flood/HOJ mode); when false the tuned channel match applies.
- **Kernel/API:** `IsIlluminatorEligible(emission, mode, seekerReceiver, bool allowUnmatchedChannel = false)`
  and `SelectIllumination(bus, modes, receiver, latched, preferred, bool allowUnmatchedChannel = false)`
  gain an optional trailing bypass flag, so source-compatible callers keep the strict tuned-channel
  behaviour. `EvaluateSarhSeeker` and `SimWorld.UpdateSarhOrdnance` pass `spec.FloodIllumination`
  so the seeker kernel and the chaff target-pool builder select the same illuminator.
  `SimDef.ReadSarhSeeker` accepts flags mask `0x0F` and maps bit 3 to `FloodIllumination`;
  bits 4..7 remain rejected. `ConfigBaker` accepts optional boolean `seeker.flood_illumination`
  (default false; invalid scalar fails bake) and writes it through `SarhSeekerSpec.FlagsByte`.
- **Unchanged:** reference assets omit `flood_illumination` and keep matched centres
  (`mprf-fighter-radar` 9.5 GHz, `sarh-missile` seeker 9.5 GHz; modern AESA 10 GHz / ARH seeker
  10 GHz but ARH uses active-radar path). SARH kernel target return budget, chaff partition,
  CCM/DRFM processing, world layout, config hash and Pk digest are unchanged.
- **Optional extension still open:** seeker-side HOJ/SLC gate fallback is not enabled
  (noise-power Js fields remain zero on the seeker gate input; noise continues to act through
  physical SINR). All audit #34 items — steered seeker receive pattern, noise-jammer
  horizon/terrain/atmosphere/chaff path constraints and rear-reference jamming, DRFM/CCM
  processing, bistatic chaff cell and tuned channel matching — are now implemented.

## Verification

- `SarhSeekerTests.IlluminatorChannelMatchingRequiresTunedCenterUnlessFloodEnabled`:
  wide receiver `(10.0 GHz, 20 MHz)`; `desired` emission at 10.0 GHz/2 MHz eligible; `nearTuned`
  at 10.0019 GHz eligible; `hostile` at 10.006 GHz (overlaps passband, 6 MHz > 2 MHz channel)
  ineligible, but eligible with `allowUnmatchedChannel: true`. `SelectIllumination([hostile, desired])`
  returns the desired index with no bypass; a previously latched hostile emitter is not retained;
  preferred desired wins; bypass returns the first hostile. `EvaluateSarhSeeker` on the two-radar
  bus reports `Illuminator = desired` for a strict spec and `Illuminator = hostile` for a spec
  constructed with `floodIllumination: true` (same RNG seed, bypassed CFAR).
- `ReferenceConfigTests.SarhSeekerFloodIlluminationFlagBakesAndLoads`: legacy
  `cold-war/sarh-missile.yaml` loads `FloodIllumination=false`; injecting
  `seeker.flood_illumination: true` bakes a same-length pack that loads `true` with receiver,
  gimbal and CCM defaults intact; `maybe` is rejected as `InvalidDataException`.
- Lead gate on B30 candidate: format pass; Release 0w/0e; SarhSeeker 22/22; Reference 19/19; full
  standard 509/505/0/4; SIM_INVARIANTS 511/507/0/4; config hash `0xf2e7be50c99d562e` unchanged;
  Pk digest `0xae489b757e6733c4` unchanged, allocation/timing PASS 836.3 ms; analyzer fixtures
  pass; benchmark n=130 radars on mean 1.085 ms, p50 1.024, p99 1.779, max 7.723, alloc 15,144 B;
  off mean 0.130, p50 0.126, p99 0.197, alloc 4,640 B, gen0=0.
