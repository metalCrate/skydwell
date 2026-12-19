# Known issues delegated beyond the realism cleanup

Status: current

These items are deliberately deferred and are not implemented by the realism cleanup
(off-boresight antenna taper, missile fin hinge-moment derating, global tracker assignment,
and Cold War reference/test tightening). Each entry names the current limitation and where it
lives; implement it only under its own slice with its own verification.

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
