# Automated redteam

Commit: 81b1d2f010838ecba35db27cce561213986c303b

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

FINDINGS

# Adversarial review handoff — Phase 3B–3D RF/EW kernels

## Scope

Reviewed at snapshot `81b1d2f010838ecba35db27cce561213986c303b`:

- `SimCore/ApertureScheduler.cs`
- `SimCore/WaveformEmitter.cs`
- `SimCore/FrontEndReceiver.cs`
- `SimCore/CounterCountermeasureGate.cs`
- `SimCore/TrackerAndFusion.cs`
- `SimCore/RfContracts.cs`
- `SimTests/ApertureWaveformTests.cs`
- `SimTests/FrontEndEccmTests.cs`
- `SimTests/TrackerFusionTests.cs`
- `Docs/CONTRACTS.md`, plus related `RfMath.cs`/`RfCulling.cs` interactions

`Docs/Reports/RADAR_SPECIF_01.md` and `Docs/Reports/RADAR_SPECIF_02.md` are absent from this export, so radar-specific physical assertions could not be cross-checked against those documents.

## Findings

### 1. Medium — `ApertureScheduler.Step` mutates state before validating requests

`SimCore/ApertureScheduler.cs:59-70` initializes `AzScanDir`, advances/resets `BudgetWindowS`, and clears `UsedDwellSInWindow` before the request loop at `SimCore/ApertureScheduler.cs:72-81` validates request positions, rates, and modes. A malformed request therefore throws after changing persistent scheduler state, including resetting the dwell budget. The same pattern occurs for output capacity: `EmitDwell` checks `output.Length` only after state/budget mutation and earlier writes (`SimCore/ApertureScheduler.cs:521-536`), so a too-small output span leaves partially updated state and output.

### 2. Medium — FrontEndReceiver uses receiver beamwidth to choose transmitter mainlobe/sidelobe gain

`SimCore/FrontEndReceiver.cs:161-162` computes `cosHalfBeam` solely from `radarRx.Antenna.HalfBeamwidthRad`. That single `inMainlobe` decision is then used for both `tgtTxGain` and `tgtRxGain` at `SimCore/FrontEndReceiver.cs:217-220`. If `radarTx.Antenna` and `radarRx.Antenna` have different beamwidths, a target outside the transmitter mainlobe but inside the receiver mainlobe is incorrectly assigned the transmitter mainlobe gain, and vice versa. The transmit pattern should be evaluated with `radarTx.Antenna.HalfBeamwidthRad` separately from the receive pattern.

### 3. Medium — Deception fields are not validated; CCM can emit non-finite accepted outcomes

`SimCore/FrontEndReceiver.cs:701-714` does not validate `RfDeceptionParams` fields (or several other `RfEmission` fields such as `WaveformKind`, `Coherence`, `PrfRegime`, `DwellS`, `PrfHz`, `PulseWidthS`, and `Antenna.HalfBeamwidthRad`). At the CCM boundary, `SimCore/CounterCountermeasureGate.cs:65-72` validates only the core detection fields and never `d.Deception` when `HasDeception` is true. Consequently, a finite `RfDetection` with `HasDeception=true` and `Deception.RangeOffsetM=double.PositiveInfinity` reaches `SimCore/CounterCountermeasureGate.cs:115` and is accepted with `RangeM=double.PositiveInfinity`. Similarly, infinite `DopplerOffsetMps` or `AmModDepth` can produce non-finite Doppler or azimuth values at `SimCore/CounterCountermeasureGate.cs:134-173`. `FrontEndReceiver` can propagate such malformed deception data from a bus emission at `SimCore/FrontEndReceiver.cs:325-334`.

### 4. Medium — Deception lookup ignores frequency overlap and geometry and matches noise jammers

`SimCore/FrontEndReceiver.cs:325-334` sets `HasDeception` for any bus emission with `Emitter == t.Target` and `WaveformKind` of `DrfmRepeater` or `NoiseJammer`, without checking `HasFrequencyOverlap`, range, direction, or whether the emitter is actually a deception source for that target. An out-of-band noise jammer or an unrelated emission sharing the target's handle therefore tags a detection as deceptive and copies its `Deception` parameters, which CCM then applies at `SimCore/CounterCountermeasureGate.cs:102-173`. The dedicated frequency-overlap test at `SimTests/FrontEndEccmTests.cs:441-444` covers jammer/RWR loops but not this deception lookup.

### 5. Medium — Stage 3 measurement validity omits CW and creates Kind/Mask inconsistencies

At `SimCore/FrontEndReceiver.cs:371-375`, `rangeValid` excludes only `Vs` and `Hprf`, not `RfPrfRegime.Cw`. `WaveformEmitter.Emit` explicitly sets `PrfHz=0` and `DutyCycleLin=1` for CW (`SimCore/WaveformEmitter.cs:90-92,111`), yet `FrontEndReceiver` reports `MeasurementMask.Range` and a Cramér-Rao range sigma computed from bandwidth/dwell for a CW waveform. In addition, when a non-coherent receiver is used with `Vs` or `Hprf`, both `rangeValid` and `dopplerValid` are false but `measKind` is still `VelocityAngleOnly` with an angle-only mask. The `AngleOnlyStrobe` branch at `SimCore/FrontEndReceiver.cs:373-375` is unreachable because `draw >= pd` already continued at `SimCore/FrontEndReceiver.cs:343-346`. The expected CW/velocity semantics cannot be cross-checked because the referenced `RADAR_SPECIF_01/02` files are missing; the code behavior itself is verified.

### 6. Medium — `EvaluateRadarTargets` bypasses transmitter/receiver frequency compatibility and target MDS

`SimCore/FrontEndReceiver.cs:121-145` validates the transmitter and receiver individually, but never checks `(radarTx.Band & radarRx.Passband)` or `HasFrequencyOverlap(radarTx, radarRx)`. The target loop at `SimCore/FrontEndReceiver.cs:225-238` proceeds using `radarTx.Band` and the transmitter wavelength even when the receiver passband is disjoint, whereas `RfCulling.FilterTargets` performs this step-1 compatibility check. Also, `radarRx.MinDetectableSignalW` is used only in `EvaluateRwrEsm` (`SimCore/FrontEndReceiver.cs:525`) and by culling, never in the target detection path (`SimCore/FrontEndReceiver.cs:121-145,231-238`), so direct Stage 3 callers can obtain detections for a transmitter/receiver pair or sensitivity level that culling would reject.

### 7. Medium — Tracker initializes `Nctr` but never refreshes it on later detections

`SimCore/TrackerAndFusion.cs:316` assigns `trk.Nctr = det.Nctr` during `InitializeTrack`, but `UpdateTrackWithDetection` (`SimCore/TrackerAndFusion.cs:323-462`) never updates `trk.Nctr`. A track initiated from a low-SNR detection (`NctrKind.None`) permanently retains `None` even after later high-SNR JEM/HRR detections, and a changed classification is never propagated to the track slot.

### 8. Medium — Tracker frequency lookup omits `RfBand.K` and `RfBand.W`

`SimCore/TrackerAndFusion.cs:1289-1303` maps only `Vhf`, `Uhf`, `L`, `S`, `C`, `X`, `Ku`, and `Ka`. `RfBand.K` and `RfBand.W` fall through to the caller-supplied `sensorCenterFreqHz`, and all other bands use fixed nominal frequencies rather than the detection's actual transmitter frequency. K/W-band Doppler or mixed-band fusion will therefore use the wrong wavelength whenever the fallback does not equal the emitter frequency, scaling radial velocity (`SimCore/TrackerAndFusion.cs:293-296,448-450,1039-1042`) by the wavelength error.

### 9. Low — Tracker clamps a valid zero range measurement differently across paths

`Docs/CONTRACTS.md:260` states that a zero value on a measured axis is a valid observation. `SimCore/TrackerAndFusion.cs:283,367,902` clamps a measured `RangeM=0` to 1.0 m during initialization, full range-plus-angle updates, and full-position gating, while range-only updates (`SimCore/TrackerAndFusion.cs:401-404`) and partial-mask gating (`SimCore/TrackerAndFusion.cs:1009`) consume `det.RangeM` directly without that clamp. The same measurement is therefore treated as 0 m or 1 m depending on which axes accompany it.

### 10. Low — MSA azimuth tracking lacks angular wrapping and zero-width clamping

`SimCore/ApertureScheduler.cs:117-119,155-157` compute angular error and slew from raw `atan2` azimuth values without wrapping across ±π. A target crossing the ±π branch can appear nearly 2π away and cause long slews or failed lock. Separately, the raster boundary check at `SimCore/ApertureScheduler.cs:174` (and ESA background search at `SimCore/ApertureScheduler.cs:349`) is guarded by `AzimuthHalfWidthRad > 0.0`, so a valid configuration with zero half-width lets azimuth drift without bound under nonzero slew rate. `MoveToward` at `SimCore/ApertureScheduler.cs:510-518` also moves without shortest-angle wrapping.

### 11. Low — CCM validates detections lazily and can leave partially written outcomes on failure

`SimCore/CounterCountermeasureGate.cs:65-72` validates each detection inside the output-writing loop. If detection `i` is invalid, outcomes for `0..i-1` have already been written (`SimCore/CounterCountermeasureGate.cs:80-85` and later writes). This differs from the validate-all-inputs-upfront pattern used by `TrackerAndFusion` and makes failed calls non-atomic for caller-owned output spans.

### 12. Low — `WaveformEmitter` accepts reserved/post-v1 waveform kinds and unknown band bits

`SimCore/WaveformEmitter.cs:165-189` checks only `!Enum.IsDefined(w.WaveformKind)` and `w.Band == RfBand.None`. It therefore accepts `ReservedSar`, `ReservedGmti`, and `PassiveReturn` emissions despite the contract emission list at `Docs/CONTRACTS.md:786` and the post-v1 scope rule, and accepts arbitrary undefined bits in the `RfBand` flags enum. `ValidateWaveform` also does not enforce that `PulseWidthS * PrfHz <= 1` (duty is silently clamped at `SimCore/WaveformEmitter.cs:90-92`).

### 13. Low — MSA search accumulator can catch up after a large timestep and emit a burst

`SimCore/ApertureScheduler.cs:193-204` adds `dt` to `SearchAccumS` and subtracts only one `searchPeriod` per call. After a single large `dt` (or a paused/variable step greater than the search period), the leftover accumulator remains above the period and causes a dwell on many subsequent ticks, exceeding the configured search rate until the backlog drains. The tracker/STT accumulators cap accumulated time (`SimCore/ApertureScheduler.cs:122,147`), but the search accumulator does not.

### 14. Low — Receiver bandwidth below 1 Hz is silently changed for noise but not elsewhere

`SimCore/FrontEndReceiver.cs:144` (and `:489` for RWR) computes thermal noise using `Math.Max(1.0, radarRx.BandwidthHz)`, while validation at `SimCore/FrontEndReceiver.cs:667` permits any finite positive bandwidth and `HasFrequencyOverlap` at `SimCore/FrontEndReceiver.cs:624-625` uses the raw bandwidth. For a sub-1-Hz receiver, the noise floor and jammer spectral scaling are inconsistent with the configured passband and frequency-overlap calculation.

## Evidence and commands run

- `git log -1 --oneline` — exit 128: `fatal: not a git repository (or any of the parent directories): .git`. The export has no `.git`, so commit ancestry/diff attribution could not be verified.
- `find Docs -maxdepth 2 -type d -print` and `ls Docs/Reports` — exit 2 for `ls`: `ls: cannot access 'Docs/Reports': No such file or directory`; the two referenced `RADAR_SPECIF` files are absent.
- `dotnet --version` — exit 0: `9.0.302`. No build/test artifacts (`SimCore/bin`, `SimTests/bin`, `SimCore/obj`, `SimTests/obj`) are present in the export.
- Multiple read-only `grep`, `find`, `sed`, `nl`, and `ls` inspections were run against the scoped files to establish line references and verify the findings above; all returned exit 0 except the explicit missing-path checks noted above.
- I did **not** run `dotnet build`, `dotnet test`, `dotnet format`, or `verify-configs`: with no prebuilt artifacts, these would require restore/build writes and potentially network access, which the review constraints forbid. The caller-supplied test/build results therefore remain unverified independently.

## Verification limits

- No `.git` metadata in the snapshot; the stated commit hash and diff scope could not be independently confirmed.
- The radar specification reports referenced by the caller (`Docs/Reports/RADAR_SPECIF_01.md`, `RADAR_SPECIF_02.md`) are missing, so expected CW/range, CCM, and radar-baseline behavior could not be cross-checked against those documents.
- No test execution was performed for the same reason; findings are based on static code inspection and contract text in `Docs/CONTRACTS.md` and the core rules.

```findings
[
  {
    "severity": "medium",
    "title": "ApertureScheduler.Step mutates state before validating requests",
    "location": "SimCore/ApertureScheduler.cs:59"
  },
  {
    "severity": "medium",
    "title": "FrontEndReceiver uses receiver beamwidth for transmitter mainlobe/sidelobe selection",
    "location": "SimCore/FrontEndReceiver.cs:162"
  },
  {
    "severity": "medium",
    "title": "Deception fields are not validated; CCM can emit non-finite accepted outcomes",
    "location": "SimCore/CounterCountermeasureGate.cs:68"
  },
  {
    "severity": "medium",
    "title": "Deception emitter lookup ignores frequency overlap and geometry and matches noise jammers",
    "location": "SimCore/FrontEndReceiver.cs:325"
  },
  {
    "severity": "medium",
    "title": "Stage 3 measurement validity omits CW and creates Kind/Mask inconsistencies",
    "location": "SimCore/FrontEndReceiver.cs:371"
  },
  {
    "severity": "medium",
    "title": "EvaluateRadarTargets bypasses transmitter/receiver frequency compatibility and target MDS",
    "location": "SimCore/FrontEndReceiver.cs:121"
  },
  {
    "severity": "medium",
    "title": "Tracker initializes Nctr but never refreshes it on later detections",
    "location": "SimCore/TrackerAndFusion.cs:316"
  },
  {
    "severity": "medium",
    "title": "Tracker frequency lookup omits RfBand.K and RfBand.W",
    "location": "SimCore/TrackerAndFusion.cs:1289"
  },
  {
    "severity": "low",
    "title": "Tracker clamps a valid zero range measurement differently across paths",
    "location": "SimCore/TrackerAndFusion.cs:283"
  },
  {
    "severity": "low",
    "title": "MSA azimuth tracking lacks angular wrapping and zero-width clamping",
    "location": "SimCore/ApertureScheduler.cs:174"
  },
  {
    "severity": "low",
    "title": "CCM validates detections lazily and can leave partially written outcomes on failure",
    "location": "SimCore/CounterCountermeasureGate.cs:65"
  },
  {
    "severity": "low",
    "title": "WaveformEmitter accepts reserved/post-v1 waveform kinds and unknown band bits",
    "location": "SimCore/WaveformEmitter.cs:165"
  },
  {
    "severity": "low",
    "title": "MSA search accumulator can catch up after a large timestep and emit a burst",
    "location": "SimCore/ApertureScheduler.cs:193"
  },
  {
    "severity": "low",
    "title": "Receiver bandwidth below 1 Hz is silently changed for noise but not elsewhere",
    "location": "SimCore/FrontEndReceiver.cs:144"
  }
]
```
