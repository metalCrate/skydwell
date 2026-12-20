# Known issues delegated beyond the realism cleanup

Status: current

These items are deliberately deferred and are not implemented by the realism cleanup
or the radar mode-profile slice (examples include off-boresight antenna taper, missile fin
hinge-moment derating, global tracker assignment, Cold War reference/test tightening, and
automatic PRF-regime switching/bar interleaving). Each entry names the current limitation and
where it lives; implement it only under its own slice with its own verification.

## Delegated known issues

1. **Unwired `SubsystemKills` effects** (`SimCore/SimWorld.Soa.cs`, `SimCore/SimWorld.Rf.cs`).
   `PilotIncapacitated` is never checked, so an incapacitated pilot still flies and commands
   radar. `EngineFailed` only zeroes `ThrottleLin`, leaving idle spool-down thrust and fuel
   burn active. `IsEwDisabled` does not check `AirframeDestroyed`.
2. **Magic midcourse datalink (`D7`)** (`SimCore/SimWorld.Rf.cs:447-471`).
   `BindOrdnanceToLauncherTrack` reads the launcher `TrackSlot` directly without an RF link
   budget, rear-antenna cone, terrain LOS, jamming, or message latency/dropouts.
3. **Airframe structural G-limits** (`SimCore/FlightDynamics.cs`, `SimCore/ControlLaws.cs`).
   There is no over-G structural failure (`AirframeDestroyed`) and no airframe aeroelastic
   blowdown or flutter.
4. **Specular multipath / ground bounce** (`SimCore/RfContracts.cs`, `SimCore/FrontEndReceiver.cs`).
   `ArrivalKind.SpecularMultipath` is declared, but Lloyd's mirror low-altitude interference is
   not populated in culling or the receiver.
5. **RWR/ESM dynamic range, blanking and deinterleaving** (`SimCore/RfContracts.cs`,
   `SimCore/FrontEndReceiver.cs`). The model assumes infinite dynamic range, zero
   pulse-on-pulse collision loss, and zero high-power receiver blanking/recovery time.
6. **DRFM latency/saturation and radar mode/frequency settling** (`SimCore/EwJammerKernel.cs`,
   `SimCore/ApertureScheduler.cs`, `SimCore/WaveformEmitter.cs`). There is zero internal DRFM
   processing delay, phase noise or saturation, and radar mode/synthesizer switching is
   instantaneous.
7. **Rocket motor thrust-time curve, dynamic CG/inertia shift and 2D Mach × AoA drag**
   (`SimCore/OrdnanceDynamics.cs`, `SimCore/AerodynamicTables.cs`). Mass flow is constant,
   CG/inertia during burn is simplified, and the drag polar is 1D Mach-only.
8. **Chaff wind shear, settling and polarization (`D3`)** (`SimCore/ChaffObscuration.cs`).
   Chaff uses symmetric radial bloom without wind-shear ellipsoidal stretch, settling, or a
   polarization scattering matrix.
9. **Performance note — dense large-scale tracker association** (`SimCore/TrackerAndFusion.cs`).
   Exact global assignment is implemented for each connected component with at most 32 tracks
   and 32 detections; a larger single component deliberately falls back to deterministic greedy
   association on that component. Optimizing dense `100×100`–`256×256` single-dwell association
   latency (and an exact large-component solver) is deferred.
10. **Automatic PRF switching & HPRF/MPRF/LPRF interleaving** (`SimCore/SimWorld.Rf.cs`,
    `SimCore/RfDefinitions.cs`). Real multi-mode fighter radars (e.g. APG-66/APG-68/APG-63)
    can automatically interleave HPRF/MPRF bars or switch PRF regimes based on antenna
    depression/look-down geometry and target aspect. Currently PRF profile selection is
    explicit via `RadarCommand.OverridePrfRegime`/`PrfRegime` or the mode's authored default
    profile (`RadarDefinition.ResolveProfile`); automatic geometry/aspect-driven switching and
    bar interleaving are not implemented, and A2G/SAR/GMTI modes remain out of scope. Authored
    per-mode radar profiles are documented in [CONTRACTS](../CONTRACTS.md#radar-mode-profiles)
    and [SENSOR_SCHEMA](../SENSOR_SCHEMA.md#role-radar).
11. **SARH illumination (CWI / ICWI / PDI) vs. generic STT tracking** (`SimCore/SimWorld.Sarh.cs`,
    `SimCore/SarhSeekerKernel.cs`, `SimCore/RfDefinitions.cs`). Single-Target Track (`Stt`) is
    currently treated as sufficient to illuminate any in-band SARH seeker. Real radars separate
    tracking (`Stt`) from SARH illumination hardware and waveforms—Continuous Wave Illumination
    (CWI), Interrupted CWI (ICWI), or compatible Pulse-Doppler Illumination (PDI) (e.g., early
    F-16A Block 10/15 AN/APG-66 supports STT without CWI, whereas F-16A ADF added a dedicated
    CW illuminator for AIM-7). Future work should gate SARH illumination on explicit radar
    illumination capability/waveform compatibility (including optional simultaneous track + CWI
    emission) so non-illuminator STT radars cannot guide SARH missiles and RWRs can distinguish
    STT lock from active CW/PDI missile-launch illumination.
12. **DIRCM AR(1) pointing jitter not propagated to causal per-receiver links**
    (`SimCore/DircmKernel.cs:829-885, 1077, 1274-1292`, `SimCore/IrSeekerKernel.cs:253`).
    `DircmKernel.Evaluate` applies AR(1) pointing jitter (`DircmSpec.JitterSigmaRad`) to the
    cued-victim diagnostic `OnDomeIrradianceWm2`, while `beam.DirectionWorld` carries the
    unjittered slewed turret aim per `Docs/CONTRACTS.md:1812`. As a result,
    `DircmKernel.EvaluateReceiverLink` evaluates off-axis pointing against unjittered aim and
    live world receivers do not experience pointing jitter. Propagating jitter onto
    `beam.DirectionWorld` (or carrying jittered aim on `DircmBeam`) is deferred to a follow-up
    slice.
13. **Gen 2 IRCCM brightness step-ratio `dt`-sensitivity and pre-tick `dircmCues` hashing**
    (`SimCore/IrSeekerKernel.cs:840-848`, `SimCore/SimWorld.EoIr.cs:482-508`).
    `IrccmBrightnessMinStepRatio = 0.15` separates smooth closure (`~dt / tau`) from flare
    ignition cleanly at `dt = 1/120 s`–`0.01 s` (`tau = 0.10 s`), but at coarser steps
    (`dt >= 0.015 s`, e.g., `1/60 s`) `dt / tau >= 0.15` and smooth-closure false-coast
    suppression weakens. Additionally, `WriteDircmStateHash` hashes `dircmStates` and
    `dircmBeams` but omits pending `dircmCues` set via `SetDircmCue` before the next tick
    (though `CopyMultiBodyTo` copies `dircmCues`).
