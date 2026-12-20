using System;
using System.IO;
using System.Numerics;
using SimCore.Contracts;

namespace SimCore;

/// <summary>DIRCM emitter class. <see cref="ArcLamp"/> is a modulated broadband lamp for reticle seekers; <see cref="Laser"/> is an unmodulated in-band beam.</summary>
public enum DircmKind : byte
{
    ArcLamp = 0,
    Laser = 1,
}

/// <summary>
/// Authored physical DIRCM turret description. This is platform configuration only; the
/// kernel never reads entity, faction or flare identity. All values are linear SI doubles
/// except angular rates and bounds which are radians and radians per second.
/// </summary>
public sealed class DircmSpec
{
    /// <summary>Lowest per-band transmittance below which an in-band path is treated as completely blocked (dense cumulus absolute loss threshold, tau_opt &gt;= ~7).</summary>
    public const double MinUsefulTransmittanceLin = DircmKernel.MinUsefulTransmittanceLin;

    public DircmKind Kind { get; init; } = DircmKind.ArcLamp;

    /// <summary>Passive radiometric response/emission bands only (Uvc..Lwir); laser-line and undefined flags are rejected. Nonzero.</summary>
    public SpectralBandMask EmissionBands { get; init; } = SpectralBandMask.Swir | SpectralBandMask.MwirCont;

    /// <summary>Total emitted power in watts, split equally across the bands in <see cref="EmissionBands"/>.</summary>
    public double PowerW { get; init; } = 1000.0;

    /// <summary>Full beam divergence theta_div in radians (about 1-3 mrad).</summary>
    public double DivergenceRad { get; init; } = 0.002;

    /// <summary>Stationary standard deviation sigma_jit of each AR(1) pointing-jitter axis in radians (about 0.2-0.8 mrad). Zero disables the stochastic term.</summary>
    public double JitterSigmaRad { get; init; } = 0.0004;

    /// <summary>AR(1) correlation time tau in seconds; phi = exp(-dt/tau). Must be finite and positive.</summary>
    public double JitterCorrelationTimeS { get; init; } = 0.05;

    /// <summary>Finite turret slew-rate limit in radians per second on each az/el axis.</summary>
    public double MaxSlewRateRadps { get; init; } = 3.0;

    /// <summary>Body-frame (FRD) turret field-of-regard azimuth minimum in radians; positive azimuth is right.</summary>
    public double AzimuthMinRad { get; init; } = -Math.PI / 3.0;

    /// <summary>Body-frame (FRD) turret field-of-regard azimuth maximum in radians; positive azimuth is right.</summary>
    public double AzimuthMaxRad { get; init; } = Math.PI / 3.0;

    /// <summary>Body-frame (FRD) turret field-of-regard elevation minimum in radians; positive elevation is up.</summary>
    public double ElevationMinRad { get; init; } = -Math.PI / 6.0;

    /// <summary>Body-frame (FRD) turret field-of-regard elevation maximum in radians; positive elevation is up.</summary>
    public double ElevationMaxRad { get; init; } = Math.PI / 3.0;

    /// <summary>Reticle/chopper modulation frequency in hertz. Required finite and positive for <see cref="DircmKind.ArcLamp"/>; required exactly zero for <see cref="DircmKind.Laser"/>.</summary>
    public double ModulationFrequencyHz { get; init; }

    /// <summary>Lamp modulation phase offset delta_phi_jam in radians (passed through to <see cref="DircmBeam.ModulationPhaseOffsetRad"/> for both kinds).</summary>
    public double ModulationPhaseOffsetRad { get; init; } = Math.PI;

    /// <summary>Optional narrow-FOV MWIR fine-track pointer/tracker camera (e.g., AN/AAQ-24 / ATIRCM). Default false for backward compatibility.</summary>
    public bool HasFineTrackCamera { get; init; }

    /// <summary>Half-angle FOV in radians of the fine-track MWIR camera when <see cref="HasFineTrackCamera"/> is true.</summary>
    public double FineTrackFovRad { get; init; } = 0.035;

    /// <summary>Maximum fine-track handoff retention range in metres against coasting MWIR skin signatures.</summary>
    public double FineTrackMaxRangeM { get; init; } = 8000.0;

    /// <summary>Minimum MWIR on-camera irradiance (W/m^2) required to maintain post-burnout fine track.</summary>
    public double FineTrackMinIrradianceWm2 { get; init; } = 1e-10;

    /// <summary>
    /// Validates every authored value. Throws <see cref="ArgumentOutOfRangeException"/> for
    /// non-finite or out-of-domain numbers, zero or undefined/laser-line emission flags, an
    /// undefined kind, inverted or out-of-domain field-of-regard bounds, or a modulation
    /// frequency that does not match the emitter kind.
    /// </summary>
    public void Validate()
    {
        if (Kind != DircmKind.ArcLamp && Kind != DircmKind.Laser)
        {
            throw new ArgumentOutOfRangeException(nameof(Kind), Kind, "DIRCM kind must be defined (ArcLamp or Laser).");
        }

        if (EmissionBands == SpectralBandMask.None)
        {
            throw new ArgumentOutOfRangeException(nameof(EmissionBands), "EmissionBands must be nonzero.");
        }

        if ((EmissionBands & ~SpectralBandMask.AllRadiometric) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(EmissionBands), EmissionBands, "EmissionBands may contain only defined radiometric passive bands (laser-line and undefined flags are not emittable).");
        }

        if (!double.IsFinite(PowerW) || PowerW <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(PowerW), PowerW, "PowerW must be finite and positive.");
        }

        if (!double.IsFinite(DivergenceRad) || DivergenceRad <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(DivergenceRad), DivergenceRad, "DivergenceRad must be finite and positive.");
        }

        if (!double.IsFinite(JitterSigmaRad) || JitterSigmaRad < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(JitterSigmaRad), JitterSigmaRad, "JitterSigmaRad must be finite and nonnegative.");
        }

        if (!double.IsFinite(JitterCorrelationTimeS) || JitterCorrelationTimeS <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(JitterCorrelationTimeS), JitterCorrelationTimeS, "JitterCorrelationTimeS must be finite and positive.");
        }

        if (!double.IsFinite(MaxSlewRateRadps) || MaxSlewRateRadps <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxSlewRateRadps), MaxSlewRateRadps, "MaxSlewRateRadps must be finite and positive.");
        }

        if (!double.IsFinite(AzimuthMinRad) || !double.IsFinite(AzimuthMaxRad) ||
            AzimuthMinRad < -Math.PI || AzimuthMaxRad > Math.PI || !(AzimuthMinRad < AzimuthMaxRad))
        {
            throw new ArgumentOutOfRangeException(nameof(AzimuthMinRad), "Azimuth bounds must be finite, within [-pi, pi], and satisfy AzimuthMinRad < AzimuthMaxRad.");
        }

        if (!double.IsFinite(ElevationMinRad) || !double.IsFinite(ElevationMaxRad) ||
            ElevationMinRad < -(Math.PI * 0.5) || ElevationMaxRad > Math.PI * 0.5 || !(ElevationMinRad < ElevationMaxRad))
        {
            throw new ArgumentOutOfRangeException(nameof(ElevationMinRad), "Elevation bounds must be finite, within [-pi/2, pi/2], and satisfy ElevationMinRad < ElevationMaxRad.");
        }

        if (!double.IsFinite(ModulationFrequencyHz))
        {
            throw new ArgumentOutOfRangeException(nameof(ModulationFrequencyHz), ModulationFrequencyHz, "ModulationFrequencyHz must be finite.");
        }

        if (Kind == DircmKind.ArcLamp && !(ModulationFrequencyHz > 0.0))
        {
            throw new ArgumentOutOfRangeException(nameof(ModulationFrequencyHz), ModulationFrequencyHz, "ArcLamp DIRCM requires a finite positive ModulationFrequencyHz.");
        }

        if (Kind == DircmKind.Laser && ModulationFrequencyHz != 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(ModulationFrequencyHz), ModulationFrequencyHz, "Laser DIRCM requires ModulationFrequencyHz == 0 (unmodulated beam).");
        }

        if (!double.IsFinite(ModulationPhaseOffsetRad))
        {
            throw new ArgumentOutOfRangeException(nameof(ModulationPhaseOffsetRad), ModulationPhaseOffsetRad, "ModulationPhaseOffsetRad must be finite.");
        }

        if (!double.IsFinite(FineTrackFovRad) || FineTrackFovRad <= 0.0 || FineTrackFovRad > Math.PI * 0.5)
        {
            throw new ArgumentOutOfRangeException(nameof(FineTrackFovRad), FineTrackFovRad, "FineTrackFovRad must be finite and in (0, pi/2].");
        }

        if (!double.IsFinite(FineTrackMaxRangeM) || FineTrackMaxRangeM <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(FineTrackMaxRangeM), FineTrackMaxRangeM, "FineTrackMaxRangeM must be finite and positive.");
        }

        if (!double.IsFinite(FineTrackMinIrradianceWm2) || FineTrackMinIrradianceWm2 <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(FineTrackMinIrradianceWm2), FineTrackMinIrradianceWm2, "FineTrackMinIrradianceWm2 must be finite and positive.");
        }
    }
}

/// <summary>
/// External angular cue handed to a DIRCM turret (in 4B an explicit test/platform cue; MAWS
/// wiring is 4D). It carries only a direction, range, the victim's spectral passband and
/// dome aspect: no entity identity is accepted by the kernel.
/// </summary>
public readonly struct DircmCue
{
    /// <summary>False releases any current engagement. Default (zero) cue is a release.</summary>
    public bool Valid { get; init; }

    /// <summary>World ENU direction from the turret toward the threat; need not be exactly unit (normalized on acceptance), zero/non-finite is rejected.</summary>
    public Vec3d DirectionWorld { get; init; }

    /// <summary>External range to the threat in metres; must be finite and positive for a valid cue.</summary>
    public double RangeM { get; init; }

    /// <summary>Victim seeker passband used for emission overlap. <see cref="SpectralBandMask.None"/> means unknown/all radiometric (no restriction).</summary>
    public SpectralBandMask VictimPassband { get; init; }

    /// <summary>
    /// cos(alpha_obs), the cosine of the angle between the incoming beam and the seeker dome axis,
    /// in [0, 1]. 1.0 is on-axis (no dome loss); 0.0 is a valid grazing rim incidence with
    /// T_dome = 0 (zero delivered irradiance), not an "unset" sentinel. Out-of-range or
    /// non-finite values reject the cue.
    /// </summary>
    public double DomeCosineAlpha { get; init; }

    /// <summary>Opaque external cue identifier; 0 is allowed (anonymous cue).</summary>
    public uint CueToken { get; init; }
}

/// <summary>
/// Complete deterministic DIRCM turret state (a value type: copying copies the engagement,
/// turret angles, AR(1) jitter, and RNG words). <c>default</c> is the idle uninitialized
/// state: disengaged, turret angles 0/0, zero jitter, RNG words zero with
/// <see cref="JitterRngInitialized"/> false. <see cref="DircmKernel.InitializeState"/> is the
/// canonical constructor.
/// </summary>
public readonly record struct DircmState
{
    /// <summary>True while an active threat cue is stored (including an anonymous token-0 cue).</summary>
    public bool Engaged { get; init; }

    /// <summary>Actual turret azimuth in the mount frame (FRD), radians; always inside the authored FOR bounds after initialization/evaluation.</summary>
    public double TurretAzimuthRad { get; init; }

    /// <summary>Actual turret elevation in the mount frame (FRD), radians (positive up); always inside the authored FOR bounds after initialization/evaluation.</summary>
    public double TurretElevationRad { get; init; }

    /// <summary>Stored active cue token; 0 when disengaged or when the active cue is anonymous.</summary>
    public uint ActiveCueToken { get; init; }

    /// <summary>Stored active cue direction in world ENU (unit); zero when disengaged.</summary>
    public Vec3d CueDirectionWorld { get; init; }

    /// <summary>Stored active cue range in metres; 0 when disengaged.</summary>
    public double CueRangeM { get; init; }

    /// <summary>Stored victim passband of the active cue; <see cref="SpectralBandMask.None"/> when disengaged.</summary>
    public SpectralBandMask CuePassband { get; init; }

    /// <summary>Stored cos(alpha_obs) of the active cue; 0 when disengaged.</summary>
    public double CueDomeCosineAlpha { get; init; }

    /// <summary>AR(1) pointing-jitter state along the turret azimuth tangent axis, radians.</summary>
    public double JitterXRad { get; init; }

    /// <summary>AR(1) pointing-jitter state along the turret elevation tangent axis, radians.</summary>
    public double JitterYRad { get; init; }

    /// <summary>First xorshift128+ word of the private deterministic jitter RNG; 0 when uninitialized.</summary>
    public ulong JitterRngState0 { get; init; }

    /// <summary>Second xorshift128+ word of the private deterministic jitter RNG; 0 when uninitialized.</summary>
    public ulong JitterRngState1 { get; init; }

    /// <summary>True once the RNG words have been seeded; false only for the untouched default state.</summary>
    public bool JitterRngInitialized { get; init; }
}

/// <summary>
/// Physical beam state of one turret on one tick. <see cref="Emitting"/>, <see cref="Kind"/>,
/// <see cref="OriginM"/>, <see cref="DirectionWorld"/>, <see cref="EmissionBands"/>,
/// <see cref="PowerW"/> and <see cref="DivergenceRad"/> describe the real emitted beam, while
/// <see cref="Valid"/> and <see cref="OnDomeIrradianceWm2"/> are a pre-baked diagnostic for the
/// single cued victim only. A seeker or any other receiver must evaluate its own geometry with
/// <see cref="DircmKernel.EvaluateReceiverLink"/> and must never consume
/// <see cref="OnDomeIrradianceWm2"/> as its own irradiance: that field is baked for the cued
/// victim's range, dome aspect and passband. A beam can be <see cref="Emitting"/> while
/// <see cref="Valid"/> is false (for example when the cue lies outside the field of regard,
/// the authored bands do not overlap the victim passband, or the cued victim's path is
/// blocked), and a receiver other than the cued victim can still be physically illuminated.
/// </summary>
public readonly record struct DircmBeam
{
    /// <summary>
    /// Cued-victim diagnostic: true only when the full chain for the cued victim delivered
    /// finite positive in-band irradiance on the cued victim's dome. It is not a physical
    /// emission flag; physical receivers gate on <see cref="Emitting"/> through
    /// <see cref="DircmKernel.EvaluateReceiverLink"/>.
    /// </summary>
    public bool Valid { get; init; }

    /// <summary>
    /// True iff the turret is engaged and emitting its physical beam this tick, independent of
    /// whether the cued victim's passband, aim or optical-path chain delivers any energy.
    /// False when disengaged/released and for a default beam.
    /// </summary>
    public bool Emitting { get; init; }

    public DircmKind Kind { get; init; }

    /// <summary>Turret mount base position in world ENU (metres).</summary>
    public Vec3d OriginM { get; init; }

    /// <summary>Unit world ENU direction of the actual turret aim after finite slew (not the cue direction when the turret lags).</summary>
    public Vec3d DirectionWorld { get; init; }

    /// <summary>Stored cue range from the turret to the threat in metres; 0 when disengaged.</summary>
    public double RangeM { get; init; }

    /// <summary>
    /// Cued-victim diagnostic only: per-band irradiance pre-baked on the cued victim's dome
    /// from the cue range, the cue dome cosine, the authored emission bands intersected with
    /// the victim passband, aim/jitter error and the cued path. Bands outside that overlap are
    /// exactly 0.0. It is not the irradiance at any other receiver (nor at the cued victim's
    /// dome when its passband excluded an authored band) and must NOT be used by IR seekers;
    /// call <see cref="DircmKernel.EvaluateReceiverLink"/> per receiver instead.
    /// </summary>
    public SpectralBandValues OnDomeIrradianceWm2 { get; init; }

    /// <summary>Authored emitter bands (always radiometric, never narrowed to the cued victim passband). <see cref="PowerW"/> is split equally across these bands.</summary>
    public SpectralBandMask EmissionBands { get; init; }

    /// <summary>Authored total emitted power in watts, split equally across the bands in <see cref="EmissionBands"/>.</summary>
    public double PowerW { get; init; }

    /// <summary>Authored full beam divergence theta_div in radians, used for the Gaussian pointing profile exp(-2 * offAxis^2 / theta_div^2) and the spot area (pi/4) * (range * theta_div)^2.</summary>
    public double DivergenceRad { get; init; }

    /// <summary>True only for an arc lamp with a positive modulation frequency; always false for a laser.</summary>
    public bool ModulatedAtReticle { get; init; }

    /// <summary>Modulation frequency in hertz (0 for laser beams).</summary>
    public double ModulationFrequencyHz { get; init; }

    /// <summary>Lamp modulation phase offset delta_phi_jam in radians, passed through from the spec.</summary>
    public double ModulationPhaseOffsetRad { get; init; }
}

/// <summary>
/// Result of one physical, causal per-receiver DIRCM link evaluation from an emitted
/// <see cref="DircmBeam"/> to one receiver dome, produced by
/// <see cref="DircmKernel.EvaluateReceiverLink"/>. Every numeric field is finite; fields for
/// stages that were not reached stay 0/false (see each field). <see cref="OnDomeIrradianceWm2"/>
/// is the irradiance actually delivered to this receiver, derived only from the beam's
/// physical fields and this receiver's geometry/path; it is never copied from the beam's
/// pre-baked cued-victim value.
/// </summary>
public readonly record struct DircmReceiverLink
{
    /// <summary>True when the beam was emitting and physically valid; false only for a non-emitting or physically invalid beam (in which case the whole link is default/zero).</summary>
    public bool Emitting { get; init; }

    /// <summary>True iff the path is unblocked and at least one band delivers finite positive irradiance on this receiver's dome; equals the return value of <see cref="DircmKernel.EvaluateReceiverLink"/>.</summary>
    public bool Illuminated { get; init; }

    /// <summary>True iff <see cref="OpticalPathIntegrator.Evaluate"/> was called for the beam-origin to receiver segment. False for non-emitting/invalid beams and for receivers rejected before the path call (behind/at the dome rim, outside the modeled beam cone, non-finite/non-positive range, or non-finite/zero spot area or coupling).</summary>
    public bool PathEvaluated { get; init; }

    /// <summary>True when the shared path integrator reported an obstruction (geometric horizon or optical terrain); delivered energy is zero.</summary>
    public bool BlockedByObstruction { get; init; }

    /// <summary>Obstruction reported by the path integrator (None/Horizon/Terrain); None when no path was evaluated or the path was clear.</summary>
    public OpticalObstruction Obstruction { get; init; }

    /// <summary>True when cloud optical depth was positive on this path and the maximum in-band transmittance fell below <see cref="DircmKernel.MinUsefulTransmittanceLin"/>: the beam is completely blocked.</summary>
    public bool BlockedByClouds { get; init; }

    /// <summary>True whenever the maximum in-band transmittance is below <see cref="DircmKernel.MinUsefulTransmittanceLin"/> (dense cloud or extreme clear-air extinction): the beam is completely blocked and delivered energy is zero.</summary>
    public bool BlockedByAttenuation { get; init; }

    /// <summary>Actual geometric range from the beam origin to the receiver in metres (not the beam's stored cue range); 0 when the beam is non-emitting/invalid or the range is not finite/positive.</summary>
    public double RangeM { get; init; }

    /// <summary>Angle in radians between the receiver direction from the beam origin and the beam's actual aim (<see cref="DircmBeam.DirectionWorld"/>), in [0, pi]; 0 when not reached.</summary>
    public double OffAxisAngleRad { get; init; }

    /// <summary>Gaussian pointing factor exp(-2 * offAxis^2 / divergence^2); exactly 0 outside the modeled cone (offAxis &gt; 4*divergence) or when it would be &lt;= 1e-15/underflow. 0 when not reached.</summary>
    public double PointingAttenuationLin { get; init; }

    /// <summary>Outward front-dome cosine -dot(u, domeNormal), where u is the unit direction from beam origin to receiver and domeNormal is body +X rotated by the receiver attitude; a value &lt;= 0 means the receiver lies outside the front hemisphere and is not illuminated.</summary>
    public double DomeCosineAlpha { get; init; }

    /// <summary>Dome transmission max(0, cosAlpha)^1.5 = <see cref="DircmKernel.ComputeDomeTransmission"/>(<see cref="DomeCosineAlpha"/>); exactly 0 at/behind the rim or when not reached.</summary>
    public double DomeTransmissionLin { get; init; }

    /// <summary>Cloud optical depth reported by the path integrator on this segment; 0 when no cloud extinction is present or no path was evaluated.</summary>
    public double CloudOpticalDepth { get; init; }

    /// <summary>Maximum transmittance over the beam's authored emission bands on this segment; 0 when no path was evaluated or the path is obstructed.</summary>
    public double PathTransmittanceLin { get; init; }

    /// <summary>
    /// Delivered per-band irradiance on this receiver's dome in W/m^2: (PowerW / count(EmissionBands)) * tau_b * pointing * dome / ((pi/4) * (RangeM * divergence)^2), using this receiver's actual range and the beam's authored emission bands (not the cued victim's passband). Bands that are not emitted, have non-positive transmittance, or are non-finite are exactly 0.0.
    /// </summary>
    public SpectralBandValues OnDomeIrradianceWm2 { get; init; }

    /// <summary>Sum of the six radiometric bands of <see cref="OnDomeIrradianceWm2"/> in W/m^2; 0 when not illuminated.</summary>
    public double TotalOnDomeIrradianceWm2
    {
        get
        {
            SpectralBandValues values = OnDomeIrradianceWm2;
            double total = 0.0;
            for (int bandIndex = 0; bandIndex < 6; bandIndex++)
            {
                total += values[bandIndex];
            }

            return total;
        }
    }
}

/// <summary>
/// Finite-only diagnostics for one DIRCM evaluation. Every field is 0/false when the
/// corresponding stage of the kill chain was not reached (for example <see cref="PathTransmittanceLin"/>
/// is 0 when no optical path was evaluated, and <see cref="OnDomeIrradianceTotalWm2"/> is 0
/// whenever the beam is invalid).
/// </summary>
public readonly record struct DircmDiagnostics
{
    /// <summary>True when a threat cue is stored after this tick.</summary>
    public bool Engaged { get; init; }

    /// <summary>True when this tick's Valid cue was accepted and stored (initial engagement or update of the active cue).</summary>
    public bool CueAccepted { get; init; }

    /// <summary>True when this tick's cue was a release (Valid == false) that ended a prior engagement.</summary>
    public bool CueReleased { get; init; }

    /// <summary>True when this tick's Valid cue was not accepted (either invalid fields or a competing token).</summary>
    public bool CueRejected { get; init; }

    /// <summary>True when a Valid cue named a different nonzero token while another nonzero token was active; the stored active cue is kept.</summary>
    public bool CueIgnoredCompetingToken { get; init; }

    /// <summary>True when a Valid cue carried non-finite/out-of-range fields (direction, range, dome cosine or passband flags) and was rejected.</summary>
    public bool CueRejectedInvalidFields { get; init; }

    /// <summary>Token of the active stored cue after this tick; 0 when disengaged.</summary>
    public uint ActiveCueToken { get; init; }

    /// <summary>Stored cue range in metres after this tick; 0 when disengaged.</summary>
    public double RangeM { get; init; }

    /// <summary>Raw unclamped azimuth of the stored cue direction in the mount frame (FRD), radians; 0 when disengaged.</summary>
    public double CueAzimuthRad { get; init; }

    /// <summary>Raw unclamped elevation of the stored cue direction in the mount frame (FRD), radians; 0 when disengaged.</summary>
    public double CueElevationRad { get; init; }

    /// <summary>Clamped slew target azimuth within the authored FOR, radians; equals the parked turret azimuth when disengaged.</summary>
    public double DesiredAzimuthRad { get; init; }

    /// <summary>Clamped slew target elevation within the authored FOR, radians; equals the parked turret elevation when disengaged.</summary>
    public double DesiredElevationRad { get; init; }

    /// <summary>Actual turret azimuth after this tick's finite slew, radians.</summary>
    public double TurretAzimuthRad { get; init; }

    /// <summary>Actual turret elevation after this tick's finite slew, radians.</summary>
    public double TurretElevationRad { get; init; }

    /// <summary>True when the raw stored cue direction lies inside the authored body-frame FOR (the indicator in the irradiance equation).</summary>
    public bool InFieldOfRegard { get; init; }

    /// <summary>True when the emission bands overlap the victim passband (or the passband is unknown/zero).</summary>
    public bool SpectralOverlap { get; init; }

    /// <summary>Emission bands actually propagated/deliverable: EmissionBands intersected with the victim passband (or all EmissionBands when unknown).</summary>
    public SpectralBandMask EffectiveEmissionBands { get; init; }

    /// <summary>True when the optical path was obstructed by the geometric Earth horizon or optical terrain.</summary>
    public bool BlockedByObstruction { get; init; }

    /// <summary>Optical obstruction reported by the path integrator (None / Horizon / Terrain); when the path endpoint is not representable the kernel reports Horizon with zero irradiance.</summary>
    public OpticalObstruction Obstruction { get; init; }

    /// <summary>True when cloud extinction is present on an in-band path whose maximum transmittance is below MinUsefulTransmittanceLin: the beam is completely blocked.</summary>
    public bool BlockedByClouds { get; init; }

    /// <summary>True whenever the maximum in-band transmittance is below MinUsefulTransmittanceLin (dense cloud or extreme clear-air extinction): the beam is completely blocked.</summary>
    public bool BlockedByAttenuation { get; init; }

    /// <summary>Maximum in-band cloud optical depth reported by the path integrator; 0 when no cloud extinction is present or no path was evaluated.</summary>
    public double CloudOpticalDepth { get; init; }

    /// <summary>True when OpticalPathIntegrator.Evaluate was called for the stored cue this tick.</summary>
    public bool PathEvaluated { get; init; }

    /// <summary>Selected in-band channel: the effective emission band with the largest transmittance (ties resolve to the lowest band index); Uvc when no path was evaluated.</summary>
    public SpectralBand SelectedBand { get; init; }

    /// <summary>Transmittance tau_b of the selected band (the maximum in-band transmittance); 0 when no path was evaluated or the path is obstructed.</summary>
    public double PathTransmittanceLin { get; init; }

    /// <summary>Tangent-plane magnitude sqrt(aimErrorAz^2 + aimErrorEl^2) of the angular miss of the actual turret aim from the stored cue direction, radians; 0 when disengaged.</summary>
    public double AimErrorRad { get; init; }

    /// <summary>Aim-error component along the actual aim's azimuth tangent axis (positive = cue is to the right of aim), radians.</summary>
    public double AimErrorAzimuthRad { get; init; }

    /// <summary>Aim-error component along the actual aim's elevation tangent axis (positive = cue is above aim), radians.</summary>
    public double AimErrorElevationRad { get; init; }

    /// <summary>AR(1) jitter state along the azimuth tangent axis this tick, radians.</summary>
    public double JitterXRad { get; init; }

    /// <summary>AR(1) jitter state along the elevation tangent axis this tick, radians.</summary>
    public double JitterYRad { get; init; }

    /// <summary>T_dome = max(0, cosAlphaObs)^1.5 for the stored cue (0 when disengaged).</summary>
    public double DomeTransmissionLin { get; init; }

    /// <summary>exp(-2 * deltaTheta_jit^2 / theta_div^2) where deltaTheta_jit^2 = (aimErrorAz + jitterX)^2 + (aimErrorEl + jitterY)^2; 0 when disengaged.</summary>
    public double PointingAttenuationLin { get; init; }

    /// <summary>Gaussian spot area (pi/4) * (R * theta_div)^2 in m^2; 0 when no irradiance was computed.</summary>
    public double SpotAreaM2 { get; init; }

    /// <summary>Total delivered on-dome irradiance summed over all in-band channels, W/m^2; exactly 0.0 when blocked/out of FOR/wrong band.</summary>
    public double OnDomeIrradianceTotalWm2 { get; init; }

    /// <summary>Delivered in-band (overlap-only) on-dome irradiance, W/m^2; equals <see cref="OnDomeIrradianceTotalWm2"/> because out-of-band energy is never delivered.</summary>
    public double OnDomeIrradianceInBandWm2 { get; init; }

    /// <summary>On-dome irradiance of the selected (highest-transmittance) band, W/m^2.</summary>
    public double OnDomeIrradiancePeakBandWm2 { get; init; }
}

/// <summary>
/// Pure, zero-allocation physical DIRCM kernel implementing the full kill chain of
/// EOIR_GUARDRAILS C-03 and EOIR_SPECIF_01 section 5.4:
/// <list type="number">
/// <item>Cueing: accepts only an external angular cue (<see cref="DircmCue"/>) or the stored
/// active cue; no entity, faction or flare state is read.</item>
/// <item>Turret field of regard and finite slew in the mount frame (FRD +X forward, +Y right,
/// +Z down; az = atan2(Y, X), el = atan2(-Z, sqrt(X^2 + Y^2)), positive el up). One active
/// threat per turret.</item>
/// <item>Optical propagation of the emission bands intersected with the victim passband through
/// the shared <see cref="OpticalPathIntegrator"/>.</item>
/// <item>On-dome irradiance with deterministic AR(1) pointing jitter, slew/aim error and
/// cos^1.5(alpha_obs) dome transmission.</item>
/// </list>
/// <para><b>Cue / token semantics (deterministic, documented):</b>
/// <see cref="DircmCue.Valid"/> == false releases any engagement (state returns to idle, beam
/// invalid/zero; the turret holds its last aim and the jitter process keeps running).
/// A Valid cue with non-finite/out-of-range fields is rejected and the previous stored
/// engagement (if any) continues unchanged. While engaged with a nonzero active token, a Valid
/// cue with a different nonzero token is ignored and the stored cue continues; this is the one
/// active threat per turret rule. A Valid cue with the same token, token 0 while a nonzero
/// token is active (the stored token is retained), or any Valid cue when idle or engaged only
/// anonymously, updates the stored direction/range/passband/dome cosine. Releasing (Valid ==
/// false) clears the token so a later cue with a new token is accepted.</para>
/// <para><b>Jitter:</b> every Evaluate call advances the private AR(1) process regardless of
/// engagement: x_t = phi*x_(t-1) + sigma*sqrt(1 - phi^2)*z_t with phi = exp(-dt/tau), using two
/// independent Box-Muller normals drawn from a xorshift128+ generator seeded through
/// SplitMix64. x (azimuth tangent axis) uses the cosine variate and y (elevation tangent axis)
/// the sine variate, consuming two 64-bit draws per tick. An uninitialized prior state
/// (JitterRngInitialized == false) seeds from <see cref="DefaultJitterSeed"/>. The jitter is
/// added to the slew/aim error in the tangent plane of the actual turret aim before the
/// Gaussian pointing-loss factor is applied.</para>
/// <para><b>Per-receiver links:</b> <see cref="Evaluate"/> emits the physical beam description
/// (<see cref="DircmBeam.Emitting"/>, <see cref="DircmBeam.EmissionBands"/>,
/// <see cref="DircmBeam.PowerW"/>, <see cref="DircmBeam.DivergenceRad"/>) alongside the
/// cued-victim diagnostic (<see cref="DircmBeam.Valid"/> and
/// <see cref="DircmBeam.OnDomeIrradianceWm2"/>). Every real receiver (IR seeker or otherwise)
/// must call <see cref="EvaluateReceiverLink"/> for its own irradiance; that evaluator is
/// causal and physical, uses only the actual aim/origin and this receiver's geometry and
/// optical path, and never reads the pre-baked cued-victim values.</para>
/// </summary>
public static class DircmKernel
{
    /// <summary>Absolute in-band transmittance floor: below this, an in-band path is treated as completely blocked (tau_opt &gt;= ~7).</summary>
    public const double MinUsefulTransmittanceLin = 1e-3;

    /// <summary>Deterministic fallback seed used when Evaluate receives a state whose private jitter RNG was never initialized.</summary>
    public const ulong DefaultJitterSeed = 0x44495243504A4954UL;

    /// <summary>Format tag written first by <see cref="WriteStateHash"/>.</summary>
    public const uint StateHashVersion = 1u;

    private const double QuaternionNormTolerance = 1e-6;
    private const double MinDirectionNorm = 1e-12;
    private const double UnitDirectionTolerance = 1e-6;

    /// <summary>
    /// Creates the deterministic idle state for a turret: private jitter RNG seeded from
    /// <paramref name="seed"/> (SplitMix64 -&gt; xorshift128+), zero jitter, not engaged, and the
    /// turret parked at the authored FOR position nearest 0/0 (exactly 0/0 whenever 0 lies
    /// inside the FOR, which is the case for the default spec).
    /// </summary>
    public static DircmState InitializeState(DircmSpec spec, ulong seed)
    {
        ArgumentNullException.ThrowIfNull(spec);
        spec.Validate();
        var seeder = new SplitMix64(seed);
        ulong state0 = seeder.NextUInt64();
        ulong state1 = seeder.NextUInt64();
        return new DircmState
        {
            Engaged = false,
            TurretAzimuthRad = Math.Clamp(0.0, spec.AzimuthMinRad, spec.AzimuthMaxRad),
            TurretElevationRad = Math.Clamp(0.0, spec.ElevationMinRad, spec.ElevationMaxRad),
            ActiveCueToken = 0u,
            CueDirectionWorld = default,
            CueRangeM = 0.0,
            CuePassband = SpectralBandMask.None,
            CueDomeCosineAlpha = 0.0,
            JitterXRad = 0.0,
            JitterYRad = 0.0,
            JitterRngState0 = state0,
            JitterRngState1 = state1,
            JitterRngInitialized = true,
        };
    }

    /// <summary>
    /// Evaluates one turret tick: cue acceptance/retention, body-frame FOR masking, finite slew,
    /// optical path propagation through clouds/horizon/terrain, band overlap, and the on-dome
    /// irradiance link budget. Returns true only when the emitted beam is valid (finite positive
    /// in-band irradiance delivered on the dome).
    /// </summary>
    /// <param name="spec">Authored turret specification; validated on every call.</param>
    /// <param name="prior">Previous turret state (a zero/default state is accepted as idle and uninitialized).</param>
    /// <param name="cue">External cue for this tick; <c>Valid == false</c> releases the engagement.</param>
    /// <param name="originM">Turret mount base position in world ENU metres.</param>
    /// <param name="mountToWorld">Unit quaternion rotating mount-frame FRD vectors into world ENU.</param>
    /// <param name="environment">Shared EO/IR optical environment (atmosphere, optional terrain and clouds).</param>
    /// <param name="simTimeS">Simulation time in seconds; validated finite (the kernel itself is memoryless in time).</param>
    /// <param name="dt">Nonnegative finite tick duration in seconds.</param>
    /// <param name="next">New turret state; all fields finite and within the authored FOR.</param>
    /// <param name="beam">Physical beam record. <see cref="DircmBeam.Emitting"/> is true whenever the turret is engaged; <see cref="DircmBeam.Valid"/> and <see cref="DircmBeam.OnDomeIrradianceWm2"/> are the cued-victim diagnostic and are invalid/zero whenever any stage of the cued chain blocks it. The physical fields (<see cref="DircmBeam.EmissionBands"/>, <see cref="DircmBeam.PowerW"/>, <see cref="DircmBeam.DivergenceRad"/>) always carry the authored spec values; other receivers must evaluate their own link with <see cref="EvaluateReceiverLink"/>.</param>
    /// <param name="diagnostics">Per-stage finite diagnostics.</param>
    public static bool Evaluate(
        DircmSpec spec,
        in DircmState prior,
        in DircmCue cue,
        Vec3d originM,
        Quatd mountToWorld,
        in OpticalEnvironment environment,
        double simTimeS,
        double dt,
        out DircmState next,
        out DircmBeam beam,
        out DircmDiagnostics diagnostics)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(environment);
        spec.Validate();
        // Validate every semantic field of the prior state. Turret angles are deliberately
        // the one exception: a prior parked outside the authored FOR (or a default-zero
        // prior for a ventral-only turret) is accepted and parked into the FOR below; the
        // produced next state is then a strict ValidateState postcondition.
        ValidatePriorStateForEvaluate(in prior, spec);

        if (!IsFinite(originM))
        {
            throw new ArgumentOutOfRangeException(nameof(originM), "Turret origin must be finite.");
        }

        if (!IsFinite(mountToWorld))
        {
            throw new ArgumentOutOfRangeException(nameof(mountToWorld), "Mount attitude must be a finite quaternion.");
        }

        double quaternionNormSquared = (mountToWorld.X * mountToWorld.X) + (mountToWorld.Y * mountToWorld.Y) +
            (mountToWorld.Z * mountToWorld.Z) + (mountToWorld.W * mountToWorld.W);
        if (!double.IsFinite(quaternionNormSquared) || Math.Abs(quaternionNormSquared - 1.0) > QuaternionNormTolerance)
        {
            throw new ArgumentOutOfRangeException(nameof(mountToWorld), "Mount attitude must be a unit quaternion.");
        }

        if (!double.IsFinite(simTimeS))
        {
            throw new ArgumentOutOfRangeException(nameof(simTimeS), "Simulation time must be finite.");
        }

        if (!double.IsFinite(dt) || dt < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(dt), "Tick duration must be finite and nonnegative.");
        }

        // ---- Prior state: stored-cue extraction (ValidatePriorStateForEvaluate above already
        // rejected non-finite, inconsistent RNG, stale disengaged and invalid stored-cue fields).
        if (!double.IsFinite(prior.TurretAzimuthRad) || !double.IsFinite(prior.TurretElevationRad) ||
            !double.IsFinite(prior.JitterXRad) || !double.IsFinite(prior.JitterYRad))
        {
            throw new InvalidOperationException("DIRCM prior state contains non-finite turret or jitter values.");
        }

        bool priorEngaged = prior.Engaged;
        Vec3d priorCueDir = default;
        double priorRangeM = 0.0;
        double priorDomeCosine = 0.0;
        SpectralBandMask priorPassband = SpectralBandMask.None;
        if (priorEngaged)
        {
            if (!IsFinite(prior.CueDirectionWorld))
            {
                throw new InvalidOperationException("DIRCM prior state is engaged with a non-finite stored cue direction.");
            }

            double storedNorm = Length(prior.CueDirectionWorld);
            if (!(storedNorm > 0.0) || !double.IsFinite(storedNorm))
            {
                throw new InvalidOperationException("DIRCM prior state is engaged with a zero stored cue direction.");
            }

            priorCueDir = new Vec3d(prior.CueDirectionWorld.X / storedNorm, prior.CueDirectionWorld.Y / storedNorm, prior.CueDirectionWorld.Z / storedNorm);
            if (!double.IsFinite(prior.CueRangeM) || prior.CueRangeM <= 0.0)
            {
                throw new InvalidOperationException("DIRCM prior state is engaged with a non-positive or non-finite stored cue range.");
            }

            if (!double.IsFinite(prior.CueDomeCosineAlpha) || prior.CueDomeCosineAlpha < 0.0 || prior.CueDomeCosineAlpha > 1.0)
            {
                throw new InvalidOperationException("DIRCM prior state is engaged with a stored dome cosine outside [0, 1].");
            }

            if ((prior.CuePassband & ~SpectralBandMask.AllRadiometric) != 0)
            {
                throw new InvalidOperationException("DIRCM prior state is engaged with a non-radiometric or undefined victim passband.");
            }

            priorRangeM = prior.CueRangeM;
            priorDomeCosine = prior.CueDomeCosineAlpha;
            priorPassband = prior.CuePassband;
        }

        // ---- AR(1) pointing jitter: always advanced, two independent Box-Muller normals per tick.
        ulong rngState0;
        ulong rngState1;
        if (prior.JitterRngInitialized && !(prior.JitterRngState0 == 0UL && prior.JitterRngState1 == 0UL))
        {
            rngState0 = prior.JitterRngState0;
            rngState1 = prior.JitterRngState1;
        }
        else
        {
            var seeder = new SplitMix64(DefaultJitterSeed);
            rngState0 = seeder.NextUInt64();
            rngState1 = seeder.NextUInt64();
        }

        NextGaussianPair(ref rngState0, ref rngState1, out double normalAz, out double normalEl);
        double decay = dt / spec.JitterCorrelationTimeS;
        double phi = Math.Exp(-decay);
        // 1 - phi^2 = 1 - exp(-2*decay), evaluated as 2*phi*sinh(decay) for small decay to avoid cancellation.
        double oneMinusPhiSquared = decay < 0.5 ? 2.0 * phi * Math.Sinh(decay) : 1.0 - (phi * phi);
        double innovationScale = spec.JitterSigmaRad * Math.Sqrt(Math.Max(0.0, oneMinusPhiSquared));
        double jitterX = (phi * prior.JitterXRad) + (innovationScale * normalAz);
        double jitterY = (phi * prior.JitterYRad) + (innovationScale * normalEl);
        if (!double.IsFinite(jitterX))
        {
            jitterX = 0.0;
        }

        if (!double.IsFinite(jitterY))
        {
            jitterY = 0.0;
        }

        // ---- Cue handling and the single-active-threat token rule.
        bool engaged;
        uint activeToken;
        Vec3d storedDir;
        double storedRangeM;
        SpectralBandMask storedPassband;
        double storedDomeCosine;
        bool cueAccepted = false;
        bool cueIgnoredCompeting = false;
        bool cueRejectedInvalid = false;
        bool cueReleased = false;

        if (!cue.Valid)
        {
            engaged = false;
            activeToken = 0u;
            storedDir = default;
            storedRangeM = 0.0;
            storedPassband = SpectralBandMask.None;
            storedDomeCosine = 0.0;
            cueReleased = priorEngaged;
        }
        else if (!TryNormalizeCueFields(in cue, out Vec3d cueDirUnit))
        {
            cueRejectedInvalid = true;
            engaged = priorEngaged;
            activeToken = priorEngaged ? prior.ActiveCueToken : 0u;
            storedDir = priorCueDir;
            storedRangeM = priorRangeM;
            storedPassband = priorPassband;
            storedDomeCosine = priorDomeCosine;
        }
        else if (priorEngaged && prior.ActiveCueToken != 0u && cue.CueToken != 0u && cue.CueToken != prior.ActiveCueToken)
        {
            // One active threat per turret: a competing confirmed cue is ignored, the stored cue continues.
            cueIgnoredCompeting = true;
            engaged = true;
            activeToken = prior.ActiveCueToken;
            storedDir = priorCueDir;
            storedRangeM = priorRangeM;
            storedPassband = priorPassband;
            storedDomeCosine = priorDomeCosine;
        }
        else
        {
            cueAccepted = true;
            engaged = true;
            storedDir = cueDirUnit;
            storedRangeM = cue.RangeM;
            storedPassband = cue.VictimPassband;
            storedDomeCosine = cue.DomeCosineAlpha;
            activeToken = priorEngaged && prior.ActiveCueToken != 0u && cue.CueToken == 0u
                ? prior.ActiveCueToken
                : cue.CueToken;
        }

        // ---- Turret field of regard (mount FRD frame), clamping, and finite slew.
        double parkedAz = Math.Clamp(prior.TurretAzimuthRad, spec.AzimuthMinRad, spec.AzimuthMaxRad);
        double parkedEl = Math.Clamp(prior.TurretElevationRad, spec.ElevationMinRad, spec.ElevationMaxRad);
        double cueAzimuthRad = 0.0;
        double cueElevationRad = 0.0;
        double desiredAzimuthRad = parkedAz;
        double desiredElevationRad = parkedEl;
        bool inFieldOfRegard = false;
        double nextAz;
        double nextEl;
        Vec3d cueLocal = default;

        if (engaged)
        {
            Quatd worldToMount = FrameRotation.Inverse(mountToWorld);
            cueLocal = FrameRotation.Rotate(worldToMount, storedDir);
            double horizontal = Math.Sqrt((cueLocal.X * cueLocal.X) + (cueLocal.Y * cueLocal.Y));
            cueAzimuthRad = Math.Atan2(cueLocal.Y, cueLocal.X);
            cueElevationRad = Math.Atan2(-cueLocal.Z, horizontal);
            if (!double.IsFinite(cueAzimuthRad))
            {
                cueAzimuthRad = 0.0;
            }

            if (!double.IsFinite(cueElevationRad))
            {
                cueElevationRad = 0.0;
            }

            inFieldOfRegard = cueAzimuthRad >= spec.AzimuthMinRad && cueAzimuthRad <= spec.AzimuthMaxRad &&
                cueElevationRad >= spec.ElevationMinRad && cueElevationRad <= spec.ElevationMaxRad;
            desiredAzimuthRad = Math.Clamp(cueAzimuthRad, spec.AzimuthMinRad, spec.AzimuthMaxRad);
            desiredElevationRad = Math.Clamp(cueElevationRad, spec.ElevationMinRad, spec.ElevationMaxRad);

            double maxStep = spec.MaxSlewRateRadps * dt;
            nextAz = Math.Clamp(parkedAz + Math.Clamp(desiredAzimuthRad - parkedAz, -maxStep, maxStep), spec.AzimuthMinRad, spec.AzimuthMaxRad);
            nextEl = Math.Clamp(parkedEl + Math.Clamp(desiredElevationRad - parkedEl, -maxStep, maxStep), spec.ElevationMinRad, spec.ElevationMaxRad);
            if (!double.IsFinite(nextAz))
            {
                nextAz = desiredAzimuthRad;
            }

            if (!double.IsFinite(nextEl))
            {
                nextEl = desiredElevationRad;
            }
        }
        else
        {
            nextAz = parkedAz;
            nextEl = parkedEl;
        }

        (double sinAz, double cosAz) = Math.SinCos(nextAz);
        (double sinEl, double cosEl) = Math.SinCos(nextEl);
        var aimLocal = new Vec3d(cosEl * cosAz, cosEl * sinAz, -sinEl);
        Vec3d aimWorld = FrameRotation.Rotate(mountToWorld, aimLocal);
        double aimWorldNorm = Length(aimWorld);
        if (double.IsFinite(aimWorldNorm) && aimWorldNorm > 0.0)
        {
            aimWorld = new Vec3d(aimWorld.X / aimWorldNorm, aimWorld.Y / aimWorldNorm, aimWorld.Z / aimWorldNorm);
        }
        else
        {
            aimWorld = new Vec3d(1.0, 0.0, 0.0);
        }

        // ---- Aim error in the actual-aim tangent plane, AR(1) jitter sum, pointing loss and dome transmission.
        double aimErrorAzimuthRad = 0.0;
        double aimErrorElevationRad = 0.0;
        double aimErrorRad = 0.0;
        double pointingAttenuationLin = 0.0;
        double domeTransmissionLin = 0.0;
        if (engaged)
        {
            // Tangent basis of the actual aim: e_az = d(aim)/d(az), e_el = d(aim)/d(el), both unit.
            var eastAz = new Vec3d(-sinAz, cosAz, 0.0);
            var eastEl = new Vec3d(-sinEl * cosAz, -sinEl * sinAz, -cosEl);
            double forward = Dot(cueLocal, aimLocal);
            aimErrorAzimuthRad = Math.Atan2(Dot(cueLocal, eastAz), forward);
            aimErrorElevationRad = Math.Atan2(Dot(cueLocal, eastEl), forward);
            if (!double.IsFinite(aimErrorAzimuthRad))
            {
                aimErrorAzimuthRad = 0.0;
            }

            if (!double.IsFinite(aimErrorElevationRad))
            {
                aimErrorElevationRad = 0.0;
            }

            aimErrorRad = Math.Sqrt((aimErrorAzimuthRad * aimErrorAzimuthRad) + (aimErrorElevationRad * aimErrorElevationRad));
            if (!double.IsFinite(aimErrorRad))
            {
                aimErrorRad = Math.PI * Math.Sqrt(2.0);
            }

            double missAzimuth = aimErrorAzimuthRad + jitterX;
            double missElevation = aimErrorElevationRad + jitterY;
            double missSquared = (missAzimuth * missAzimuth) + (missElevation * missElevation);
            double divergenceSquared = spec.DivergenceRad * spec.DivergenceRad;
            pointingAttenuationLin = Math.Exp(-2.0 * missSquared / divergenceSquared);
            if (!double.IsFinite(pointingAttenuationLin) || pointingAttenuationLin < 0.0)
            {
                pointingAttenuationLin = 0.0;
            }

            domeTransmissionLin = ComputeDomeTransmission(storedDomeCosine);
        }

        // ---- Spectral overlap, optical path, dense-attenuation gate and on-dome irradiance.
        SpectralBandMask emissionBands = spec.EmissionBands;
        SpectralBandMask effectiveBands = SpectralBandMask.None;
        bool spectralOverlap = false;
        if (engaged)
        {
            effectiveBands = storedPassband == SpectralBandMask.None ? emissionBands : emissionBands & storedPassband;
            spectralOverlap = effectiveBands != SpectralBandMask.None;
        }

        SpectralBandValues delivered = default;
        bool pathEvaluated = false;
        bool blockedByObstruction = false;
        bool blockedByClouds = false;
        bool blockedByAttenuation = false;
        OpticalObstruction obstruction = OpticalObstruction.None;
        double cloudOpticalDepth = 0.0;
        double pathTransmittanceLin = 0.0;
        SpectralBand selectedBand = SpectralBand.Uvc;
        double spotAreaM2 = 0.0;
        double totalIrradianceWm2 = 0.0;
        double peakBandIrradianceWm2 = 0.0;
        bool beamValid = false;

        if (engaged && inFieldOfRegard && spectralOverlap)
        {
            Vec3d targetM = new(
                originM.X + (storedDir.X * storedRangeM),
                originM.Y + (storedDir.Y * storedRangeM),
                originM.Z + (storedDir.Z * storedRangeM));
            if (!IsFinite(targetM))
            {
                // An unrepresentable endpoint lies far beyond any optical horizon: block deterministically.
                blockedByObstruction = true;
                obstruction = OpticalObstruction.Horizon;
            }
            else
            {
                var request = new OpticalPathRequest
                {
                    FromM = originM,
                    ToM = targetM,
                    Bands = effectiveBands,
                    Target = default,
                    IfovRad = spec.DivergenceRad,
                };
                OpticalPathResult path = OpticalPathIntegrator.Evaluate(environment, request);
                pathEvaluated = true;
                obstruction = path.Obstruction;
                cloudOpticalDepth = path.CloudOpticalDepth;
                if (path.Occluded)
                {
                    blockedByObstruction = true;
                }
                else
                {
                    double maxTransmittance = -1.0;
                    int bestBandIndex = -1;
                    for (int bandIndex = 0; bandIndex < 6; bandIndex++)
                    {
                        if ((effectiveBands & (SpectralBandMask)(1 << bandIndex)) == 0)
                        {
                            continue;
                        }

                        double tau = path.TransmittanceLin[bandIndex];
                        if (!double.IsFinite(tau) || tau < 0.0)
                        {
                            tau = 0.0;
                        }

                        if (tau > maxTransmittance)
                        {
                            maxTransmittance = tau;
                            bestBandIndex = bandIndex;
                        }
                    }

                    if (bestBandIndex < 0)
                    {
                        maxTransmittance = 0.0;
                        bestBandIndex = 0;
                    }

                    selectedBand = (SpectralBand)bestBandIndex;
                    pathTransmittanceLin = maxTransmittance;

                    // Dense attenuation: the best in-band transmittance below 1e-3 (tau_opt >= ~7) blocks the beam completely.
                    if (!(maxTransmittance >= MinUsefulTransmittanceLin))
                    {
                        blockedByAttenuation = true;
                        blockedByClouds = cloudOpticalDepth > 0.0;
                    }
                    else
                    {
                        double thetaDivergence = spec.DivergenceRad;
                        double spotDiameterM = storedRangeM * thetaDivergence;
                        double areaM2 = 0.25 * Math.PI * spotDiameterM * spotDiameterM;
                        if (areaM2 > 0.0 && double.IsFinite(areaM2))
                        {
                            spotAreaM2 = areaM2;
                            int emittingBandCount = 0;
                            for (int bandIndex = 0; bandIndex < 6; bandIndex++)
                            {
                                if ((emissionBands & (SpectralBandMask)(1 << bandIndex)) != 0)
                                {
                                    emittingBandCount++;
                                }
                            }

                            // P_b = PowerW / count(EmissionBands); the equal split is over the authored emission bands,
                            // so restricting delivery to the victim passband removes the non-overlapping share.
                            double powerPerBandW = spec.PowerW / emittingBandCount;
                            double coupling = pointingAttenuationLin * domeTransmissionLin / areaM2;
                            SpectralBandValues values = default;
                            double sumWm2 = 0.0;
                            double peakWm2 = 0.0;
                            if (coupling > 0.0 && double.IsFinite(coupling))
                            {
                                for (int bandIndex = 0; bandIndex < 6; bandIndex++)
                                {
                                    if ((effectiveBands & (SpectralBandMask)(1 << bandIndex)) == 0)
                                    {
                                        continue;
                                    }

                                    double tau = path.TransmittanceLin[bandIndex];
                                    if (!double.IsFinite(tau) || tau <= 0.0)
                                    {
                                        continue;
                                    }

                                    double irradianceWm2 = powerPerBandW * tau * coupling;
                                    if (!double.IsFinite(irradianceWm2) || irradianceWm2 <= 0.0)
                                    {
                                        continue;
                                    }

                                    values[bandIndex] = irradianceWm2;
                                    sumWm2 += irradianceWm2;
                                    if (irradianceWm2 > peakWm2)
                                    {
                                        peakWm2 = irradianceWm2;
                                    }
                                }
                            }

                            if (double.IsFinite(sumWm2) && double.IsFinite(peakWm2))
                            {
                                delivered = values;
                                totalIrradianceWm2 = sumWm2;
                                peakBandIrradianceWm2 = peakWm2;
                            }
                            else
                            {
                                delivered = default;
                                totalIrradianceWm2 = 0.0;
                                peakBandIrradianceWm2 = 0.0;
                            }
                        }

                        beamValid = totalIrradianceWm2 > 0.0;
                    }
                }
            }
        }

        next = new DircmState
        {
            Engaged = engaged,
            TurretAzimuthRad = nextAz,
            TurretElevationRad = nextEl,
            ActiveCueToken = engaged ? activeToken : 0u,
            CueDirectionWorld = engaged ? storedDir : default,
            CueRangeM = engaged ? storedRangeM : 0.0,
            CuePassband = engaged ? storedPassband : SpectralBandMask.None,
            CueDomeCosineAlpha = engaged ? storedDomeCosine : 0.0,
            JitterXRad = jitterX,
            JitterYRad = jitterY,
            JitterRngState0 = rngState0,
            JitterRngState1 = rngState1,
            JitterRngInitialized = true,
        };

        bool lampModulated = spec.Kind == DircmKind.ArcLamp && spec.ModulationFrequencyHz > 0.0;
        beam = new DircmBeam
        {
            Valid = beamValid,
            Emitting = engaged,
            Kind = spec.Kind,
            OriginM = originM,
            DirectionWorld = aimWorld,
            RangeM = engaged ? storedRangeM : 0.0,
            OnDomeIrradianceWm2 = delivered,
            EmissionBands = spec.EmissionBands,
            PowerW = spec.PowerW,
            DivergenceRad = spec.DivergenceRad,
            ModulatedAtReticle = lampModulated,
            ModulationFrequencyHz = spec.ModulationFrequencyHz,
            ModulationPhaseOffsetRad = spec.ModulationPhaseOffsetRad,
        };

        diagnostics = new DircmDiagnostics
        {
            Engaged = engaged,
            CueAccepted = cueAccepted,
            CueReleased = cueReleased,
            CueRejected = cueIgnoredCompeting || cueRejectedInvalid,
            CueIgnoredCompetingToken = cueIgnoredCompeting,
            CueRejectedInvalidFields = cueRejectedInvalid,
            ActiveCueToken = engaged ? activeToken : 0u,
            RangeM = engaged ? storedRangeM : 0.0,
            CueAzimuthRad = cueAzimuthRad,
            CueElevationRad = cueElevationRad,
            DesiredAzimuthRad = desiredAzimuthRad,
            DesiredElevationRad = desiredElevationRad,
            TurretAzimuthRad = nextAz,
            TurretElevationRad = nextEl,
            InFieldOfRegard = inFieldOfRegard,
            SpectralOverlap = spectralOverlap,
            EffectiveEmissionBands = effectiveBands,
            BlockedByObstruction = blockedByObstruction,
            Obstruction = obstruction,
            BlockedByClouds = blockedByClouds,
            BlockedByAttenuation = blockedByAttenuation,
            CloudOpticalDepth = cloudOpticalDepth,
            PathEvaluated = pathEvaluated,
            SelectedBand = selectedBand,
            PathTransmittanceLin = pathTransmittanceLin,
            AimErrorRad = aimErrorRad,
            AimErrorAzimuthRad = aimErrorAzimuthRad,
            AimErrorElevationRad = aimErrorElevationRad,
            JitterXRad = engaged ? jitterX : 0.0,
            JitterYRad = engaged ? jitterY : 0.0,
            DomeTransmissionLin = domeTransmissionLin,
            PointingAttenuationLin = pointingAttenuationLin,
            SpotAreaM2 = spotAreaM2,
            OnDomeIrradianceTotalWm2 = totalIrradianceWm2,
            OnDomeIrradianceInBandWm2 = totalIrradianceWm2,
            OnDomeIrradiancePeakBandWm2 = peakBandIrradianceWm2,
        };

        return beamValid;
    }

    /// <summary>
    /// Evaluates the physical, causal link from one emitted <see cref="DircmBeam"/> to one
    /// receiver dome and returns true iff <see cref="DircmReceiverLink.Illuminated"/> (positive
    /// finite delivered in-band energy on an unblocked path). This is the per-receiver
    /// irradiance model: it uses only the beam's physical fields (actual origin and aim,
    /// authored power, divergence and emission bands) and the receiver's own position, body
    /// attitude and optical path. It never reads <see cref="DircmBeam.Valid"/> or
    /// <see cref="DircmBeam.OnDomeIrradianceWm2"/>, and never uses <see cref="DircmBeam.RangeM"/>
    /// for the link budget. Zero allocations; safe to call once per emitting beam per receiver
    /// per tick.
    /// <para><b>Geometry:</b> the receiver dome normal is body +X rotated by
    /// <paramref name="receiverBodyToWorld"/>; u is the unit vector from the beam origin to the
    /// receiver. The outward front-dome cosine is alpha = -dot(u, domeNormal); the receiver must
    /// be in the front hemisphere (alpha &gt; 0) and receives T_dome = max(0, alpha)^1.5. The
    /// beam cone is measured about the actual aim <see cref="DircmBeam.DirectionWorld"/>:
    /// offAxis = acos(clamp(dot(u, aim))), pointing = exp(-2 * offAxis^2 / divergence^2),
    /// explicitly zero when offAxis &gt; 4*divergence or pointing &lt;= 1e-15/underflow.</para>
    /// <para><b>Link budget:</b> an on-axis receiver at actual range R receives
    /// P_b = PowerW / count(EmissionBands) per authored emission band (not narrowed to the cued
    /// victim passband) through tau_b of the shared path integrator, times pointing times
    /// T_dome divided by the Gaussian spot area (pi/4)*(R*divergence)^2.</para>
    /// <para><b>Path gate:</b> the optical path is evaluated from <see cref="DircmBeam.OriginM"/>
    /// to <paramref name="receiverPositionM"/> over <see cref="DircmBeam.EmissionBands"/>
    /// with target <c>default</c> and IFOV = divergence. A horizon/terrain obstruction sets
    /// <see cref="DircmReceiverLink.BlockedByObstruction"/>; otherwise the maximum in-band
    /// transmittance below <see cref="MinUsefulTransmittanceLin"/> sets
    /// <see cref="DircmReceiverLink.BlockedByAttenuation"/> (and
    /// <see cref="DircmReceiverLink.BlockedByClouds"/> when cloud optical depth is positive).
    /// Both gates deliver zero energy.</para>
    /// <para><b>Early rejection:</b> a non-emitting or physically invalid beam returns false with
    /// a default (all-zero) link and no path call. A physically valid emitting beam rejected
    /// before the path call (receiver at/behind the dome rim, outside the modeled cone,
    /// non-finite/non-positive range, or non-finite/zero spot area or coupling) returns false
    /// with <see cref="DircmReceiverLink.Emitting"/> true, the diagnostics reached so far, zero
    /// irradiance and <see cref="DircmReceiverLink.PathEvaluated"/> false. Non-finite
    /// intermediates are treated as zero.</para>
    /// </summary>
    /// <param name="beam">Emitted beam record from <see cref="Evaluate"/>. Only its physical fields are read.</param>
    /// <param name="receiverPositionM">Receiver dome/reference position in world ENU metres; must be finite.</param>
    /// <param name="receiverBodyToWorld">Receiver body-to-world attitude quaternion; must be finite and nonzero (normalized internally).</param>
    /// <param name="environment">Shared EO/IR optical environment for the beam-origin to receiver path; must be non-null.</param>
    /// <param name="link">Per-receiver link diagnostics and delivered on-dome irradiance; all fields finite, zero for unreached stages.</param>
    /// <exception cref="ArgumentNullException"><paramref name="environment"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="receiverPositionM"/> is non-finite, or <paramref name="receiverBodyToWorld"/> is non-finite or has zero norm. Validated before the beam state is inspected.</exception>
    public static bool EvaluateReceiverLink(
        in DircmBeam beam,
        Vec3d receiverPositionM,
        Quatd receiverBodyToWorld,
        in OpticalEnvironment environment,
        out DircmReceiverLink link)
    {
        link = default;
        ArgumentNullException.ThrowIfNull(environment);
        if (!IsFinite(receiverPositionM))
        {
            throw new ArgumentOutOfRangeException(nameof(receiverPositionM), "Receiver position must be finite.");
        }

        if (!IsFinite(receiverBodyToWorld))
        {
            throw new ArgumentOutOfRangeException(nameof(receiverBodyToWorld), "Receiver body attitude must be a finite quaternion.");
        }

        // Normalize the attitude robustly (scale by the largest component so huge finite
        // components cannot overflow the squared norm). A zero quaternion has no rotation.
        double maxQuatComponent = Math.Max(
            Math.Max(Math.Abs(receiverBodyToWorld.X), Math.Abs(receiverBodyToWorld.Y)),
            Math.Max(Math.Abs(receiverBodyToWorld.Z), Math.Abs(receiverBodyToWorld.W)));
        if (!(maxQuatComponent > 0.0))
        {
            throw new ArgumentOutOfRangeException(nameof(receiverBodyToWorld), "Receiver body attitude quaternion must be nonzero.");
        }

        double scaledX = receiverBodyToWorld.X / maxQuatComponent;
        double scaledY = receiverBodyToWorld.Y / maxQuatComponent;
        double scaledZ = receiverBodyToWorld.Z / maxQuatComponent;
        double scaledW = receiverBodyToWorld.W / maxQuatComponent;
        double scaledNorm = Math.Sqrt((scaledX * scaledX) + (scaledY * scaledY) + (scaledZ * scaledZ) + (scaledW * scaledW));
        var receiverBodyUnit = new Quatd(scaledX / scaledNorm, scaledY / scaledNorm, scaledZ / scaledNorm, scaledW / scaledNorm);

        // ---- Physical beam gate: a non-emitting or invalid beam carries no energy anywhere.
        if (!beam.Emitting)
        {
            return false;
        }

        double powerW = beam.PowerW;
        double divergenceRad = beam.DivergenceRad;
        SpectralBandMask emissionBands = beam.EmissionBands;
        if (!double.IsFinite(powerW) || !(powerW > 0.0) ||
            !double.IsFinite(divergenceRad) || !(divergenceRad > 0.0) ||
            emissionBands == SpectralBandMask.None ||
            (emissionBands & ~SpectralBandMask.AllRadiometric) != 0 ||
            !IsFinite(beam.OriginM) ||
            !TryNormalizeDirection(beam.DirectionWorld, out Vec3d aimDirection))
        {
            return false;
        }

        link = link with { Emitting = true };

        // ---- Receiver dome normal: body +X rotated into world ENU.
        Vec3d rotatedDomeAxis = FrameRotation.Rotate(receiverBodyUnit, new Vec3d(1.0, 0.0, 0.0));
        if (!TryNormalizeDirection(rotatedDomeAxis, out Vec3d domeNormal))
        {
            return false;
        }

        // ---- Actual range vector u and range.
        double dx = receiverPositionM.X - beam.OriginM.X;
        double dy = receiverPositionM.Y - beam.OriginM.Y;
        double dz = receiverPositionM.Z - beam.OriginM.Z;
        double rangeM = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        if (!double.IsFinite(rangeM) || !(rangeM > 0.0))
        {
            return false;
        }

        double ux = dx / rangeM;
        double uy = dy / rangeM;
        double uz = dz / rangeM;
        if (!double.IsFinite(ux) || !double.IsFinite(uy) || !double.IsFinite(uz))
        {
            return false;
        }

        link = link with { RangeM = rangeM };

        // ---- Front-dome cosine: incoming propagation is +u, outward dome normal is +X.
        double rawDomeCosine = -((ux * domeNormal.X) + (uy * domeNormal.Y) + (uz * domeNormal.Z));
        double domeCosineAlpha = double.IsFinite(rawDomeCosine) ? Math.Clamp(rawDomeCosine, -1.0, 1.0) : 0.0;
        double domeTransmissionLin = ComputeDomeTransmission(domeCosineAlpha);
        link = link with
        {
            DomeCosineAlpha = domeCosineAlpha,
            DomeTransmissionLin = domeTransmissionLin,
        };
        if (!(domeCosineAlpha > 0.0) || !(domeTransmissionLin > 0.0) || !double.IsFinite(domeTransmissionLin))
        {
            // At or behind the dome rim: no dome coupling, no path evaluation.
            return false;
        }

        // ---- Gaussian beam cone about the actual aim.
        double cosOffAxis = (ux * aimDirection.X) + (uy * aimDirection.Y) + (uz * aimDirection.Z);
        if (!double.IsFinite(cosOffAxis))
        {
            return false;
        }

        cosOffAxis = Math.Clamp(cosOffAxis, -1.0, 1.0);
        double offAxisAngleRad = Math.Acos(cosOffAxis);
        double pointingAttenuationLin = 0.0;
        if (offAxisAngleRad <= 4.0 * divergenceRad)
        {
            double ratio = offAxisAngleRad / divergenceRad;
            double gaussian = Math.Exp(-2.0 * ratio * ratio);
            if (double.IsFinite(gaussian) && gaussian > 1e-15)
            {
                pointingAttenuationLin = gaussian;
            }
        }

        link = link with
        {
            OffAxisAngleRad = offAxisAngleRad,
            PointingAttenuationLin = pointingAttenuationLin,
        };
        if (!(pointingAttenuationLin > 0.0))
        {
            // Outside the modeled cone (or pointing underflow): exactly zero, no path evaluation.
            return false;
        }

        // ---- Range attenuation at the receiver's actual range: Gaussian spot area and geometric coupling.
        double spotDiameterM = rangeM * divergenceRad;
        double spotAreaM2 = 0.25 * Math.PI * spotDiameterM * spotDiameterM;
        if (!(spotAreaM2 > 0.0) || !double.IsFinite(spotAreaM2))
        {
            // Distant/tiny geometries whose spot area overflows or underflows cannot deliver energy.
            return false;
        }

        double coupling = pointingAttenuationLin * domeTransmissionLin / spotAreaM2;
        if (!(coupling > 0.0) || !double.IsFinite(coupling))
        {
            return false;
        }

        // ---- Shared optical path from the beam origin to this receiver over the authored emission bands.
        var request = new OpticalPathRequest
        {
            FromM = beam.OriginM,
            ToM = receiverPositionM,
            Bands = emissionBands,
            Target = default,
            IfovRad = divergenceRad,
        };
        OpticalPathResult path = OpticalPathIntegrator.Evaluate(environment, request);
        double cloudOpticalDepth = double.IsFinite(path.CloudOpticalDepth) && path.CloudOpticalDepth > 0.0
            ? path.CloudOpticalDepth
            : 0.0;
        link = link with
        {
            PathEvaluated = true,
            Obstruction = path.Obstruction,
            CloudOpticalDepth = cloudOpticalDepth,
        };

        if (path.Occluded)
        {
            link = link with { BlockedByObstruction = true };
            return false;
        }

        // Maximum in-band transmittance over the authored emission bands.
        double maxTransmittance = -1.0;
        for (int bandIndex = 0; bandIndex < 6; bandIndex++)
        {
            if ((emissionBands & (SpectralBandMask)(1 << bandIndex)) == 0)
            {
                continue;
            }

            double tau = path.TransmittanceLin[bandIndex];
            if (!double.IsFinite(tau) || tau < 0.0)
            {
                tau = 0.0;
            }

            if (tau > maxTransmittance)
            {
                maxTransmittance = tau;
            }
        }

        if (!(maxTransmittance > 0.0))
        {
            maxTransmittance = 0.0;
        }

        link = link with { PathTransmittanceLin = maxTransmittance };

        // Dense attenuation: the best in-band transmittance below 1e-3 (tau_opt >= ~7) blocks the beam completely.
        if (!(maxTransmittance >= MinUsefulTransmittanceLin))
        {
            link = link with
            {
                BlockedByAttenuation = true,
                BlockedByClouds = cloudOpticalDepth > 0.0,
            };
            return false;
        }

        // ---- Per-band delivered irradiance: equal split of authored PowerW over the authored emission bands.
        int emittingBandCount = 0;
        for (int bandIndex = 0; bandIndex < 6; bandIndex++)
        {
            if ((emissionBands & (SpectralBandMask)(1 << bandIndex)) != 0)
            {
                emittingBandCount++;
            }
        }

        // emittingBandCount >= 1 because emissionBands is a nonzero radiometric-only mask.
        double powerPerBandW = powerW / emittingBandCount;
        SpectralBandValues values = default;
        double sumWm2 = 0.0;
        for (int bandIndex = 0; bandIndex < 6; bandIndex++)
        {
            if ((emissionBands & (SpectralBandMask)(1 << bandIndex)) == 0)
            {
                continue;
            }

            double tau = path.TransmittanceLin[bandIndex];
            if (!double.IsFinite(tau) || tau <= 0.0)
            {
                continue;
            }

            double irradianceWm2 = powerPerBandW * tau * coupling;
            if (!double.IsFinite(irradianceWm2) || irradianceWm2 <= 0.0)
            {
                continue;
            }

            values[bandIndex] = irradianceWm2;
            sumWm2 += irradianceWm2;
        }

        if (!double.IsFinite(sumWm2) || !(sumWm2 > 0.0))
        {
            values = default;
            sumWm2 = 0.0;
        }

        bool illuminated = sumWm2 > 0.0;
        link = link with
        {
            Illuminated = illuminated,
            OnDomeIrradianceWm2 = values,
        };
        return illuminated;
    }

    /// <summary>
    /// Seeker dome off-boresight transmission T_dome(alpha_obs) = max(0, cos alpha_obs)^1.5.
    /// Values at or above 1 return 1; zero, negative and non-finite values return 0.0.
    /// </summary>
    public static double ComputeDomeTransmission(double cosineAlphaObs)
    {
        if (!(cosineAlphaObs > 0.0))
        {
            return 0.0;
        }

        if (cosineAlphaObs >= 1.0)
        {
            return 1.0;
        }

        return Math.Pow(cosineAlphaObs, 1.5);
    }

    /// <summary>
    /// Writes every <see cref="DircmState"/> field to <paramref name="writer"/> in a fixed
    /// order (format tag first) for deterministic state hashing. Performs no allocations and
    /// does not flush or dispose the writer.
    /// </summary>
    public static void WriteStateHash(in DircmState state, BinaryWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.Write(StateHashVersion);
        writer.Write(state.Engaged);
        writer.Write(state.TurretAzimuthRad);
        writer.Write(state.TurretElevationRad);
        writer.Write(state.ActiveCueToken);
        writer.Write(state.CueDirectionWorld.X);
        writer.Write(state.CueDirectionWorld.Y);
        writer.Write(state.CueDirectionWorld.Z);
        writer.Write(state.CueRangeM);
        writer.Write((ushort)state.CuePassband);
        writer.Write(state.CueDomeCosineAlpha);
        writer.Write(state.JitterXRad);
        writer.Write(state.JitterYRad);
        writer.Write(state.JitterRngState0);
        writer.Write(state.JitterRngState1);
        writer.Write(state.JitterRngInitialized);
    }

    /// <summary>
    /// Validates the semantic content of a prior state accepted by <see cref="Evaluate"/>.
    /// Unlike <see cref="ValidateState"/> this permits finite turret angles outside the
    /// authored FOR so the caller can park them into range, and accepts the all-zero
    /// default state as an idle turret at the origin. RNG words, engagement flag, stored
    /// cue geometry, dome cosine and victim passband must all be internally consistent;
    /// stored victim passbands are radiometric-only (laser-line bits are rejected).
    /// </summary>
    private static void ValidatePriorStateForEvaluate(in DircmState prior, DircmSpec spec)
    {
        if (!double.IsFinite(prior.TurretAzimuthRad) || !double.IsFinite(prior.TurretElevationRad))
        {
            throw new InvalidOperationException("DIRCM prior state contains non-finite turret angles.");
        }

        if (!double.IsFinite(prior.JitterXRad) || !double.IsFinite(prior.JitterYRad))
        {
            throw new InvalidOperationException("DIRCM prior state contains non-finite jitter values.");
        }

        if (prior.JitterRngInitialized)
        {
            if (prior.JitterRngState0 == 0UL && prior.JitterRngState1 == 0UL)
            {
                throw new InvalidOperationException("DIRCM prior state marks the jitter RNG initialized but both state words are zero.");
            }
        }
        else if (prior.JitterRngState0 != 0UL || prior.JitterRngState1 != 0UL)
        {
            throw new InvalidOperationException("DIRCM prior state has non-zero jitter RNG words while marked uninitialized.");
        }

        if (prior.Engaged)
        {
            if (!IsFinite(prior.CueDirectionWorld))
            {
                throw new InvalidOperationException("DIRCM prior state is engaged with a non-finite stored cue direction.");
            }

            double norm = Length(prior.CueDirectionWorld);
            if (!double.IsFinite(norm) || Math.Abs(norm - 1.0) > UnitDirectionTolerance)
            {
                throw new InvalidOperationException("DIRCM prior state is engaged with a non-unit stored cue direction.");
            }

            if (!double.IsFinite(prior.CueRangeM) || prior.CueRangeM <= 0.0)
            {
                throw new InvalidOperationException("DIRCM prior state is engaged with a non-positive or non-finite stored cue range.");
            }

            if (!double.IsFinite(prior.CueDomeCosineAlpha) || prior.CueDomeCosineAlpha < 0.0 || prior.CueDomeCosineAlpha > 1.0)
            {
                throw new InvalidOperationException("DIRCM prior state is engaged with a stored dome cosine outside [0, 1].");
            }

            if ((prior.CuePassband & ~SpectralBandMask.AllRadiometric) != 0)
            {
                throw new InvalidOperationException("DIRCM prior state is engaged with a non-radiometric or undefined victim passband.");
            }
        }
        else if (prior.ActiveCueToken != 0u || prior.CueRangeM != 0.0 || prior.CuePassband != SpectralBandMask.None ||
            prior.CueDomeCosineAlpha != 0.0 || prior.CueDirectionWorld.X != 0.0 || prior.CueDirectionWorld.Y != 0.0 || prior.CueDirectionWorld.Z != 0.0)
        {
            throw new InvalidOperationException("DIRCM prior state is disengaged but still carries a token or stored cue fields.");
        }
    }

    /// <summary>
    /// Strict invariant check for a state produced by <see cref="InitializeState"/> or
    /// <see cref="Evaluate"/>. Throws <see cref="InvalidOperationException"/> when any numeric
    /// field is non-finite, the turret lies outside the authored FOR bounds, the jitter RNG
    /// words are inconsistent with the init flag, an engaged state has a non-unit/zero stored
    /// direction, non-positive range, dome cosine outside [0, 1] or undefined passband flags,
    /// or a disengaged state still carries a token or stored cue fields.
    /// </summary>
    public static void ValidateState(in DircmState state, DircmSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        spec.Validate();

        if (!double.IsFinite(state.TurretAzimuthRad) || !double.IsFinite(state.TurretElevationRad))
        {
            throw new InvalidOperationException("DIRCM state turret angles must be finite.");
        }

        if (state.TurretAzimuthRad < spec.AzimuthMinRad || state.TurretAzimuthRad > spec.AzimuthMaxRad)
        {
            throw new InvalidOperationException("DIRCM state turret azimuth is outside the authored FOR bounds.");
        }

        if (state.TurretElevationRad < spec.ElevationMinRad || state.TurretElevationRad > spec.ElevationMaxRad)
        {
            throw new InvalidOperationException("DIRCM state turret elevation is outside the authored FOR bounds.");
        }

        if (!double.IsFinite(state.JitterXRad) || !double.IsFinite(state.JitterYRad))
        {
            throw new InvalidOperationException("DIRCM state jitter values must be finite.");
        }

        if (state.JitterRngInitialized)
        {
            if (state.JitterRngState0 == 0UL && state.JitterRngState1 == 0UL)
            {
                throw new InvalidOperationException("DIRCM state marks the jitter RNG initialized but both state words are zero.");
            }
        }
        else if (state.JitterRngState0 != 0UL || state.JitterRngState1 != 0UL)
        {
            throw new InvalidOperationException("DIRCM state has non-zero jitter RNG words while marked uninitialized.");
        }

        if (state.Engaged)
        {
            if (!IsFinite(state.CueDirectionWorld))
            {
                throw new InvalidOperationException("DIRCM engaged state stored cue direction must be finite.");
            }

            double norm = Length(state.CueDirectionWorld);
            if (!double.IsFinite(norm) || Math.Abs(norm - 1.0) > UnitDirectionTolerance)
            {
                throw new InvalidOperationException("DIRCM engaged state stored cue direction must be a unit vector.");
            }

            if (!double.IsFinite(state.CueRangeM) || state.CueRangeM <= 0.0)
            {
                throw new InvalidOperationException("DIRCM engaged state stored cue range must be finite and positive.");
            }

            if (!double.IsFinite(state.CueDomeCosineAlpha) || state.CueDomeCosineAlpha < 0.0 || state.CueDomeCosineAlpha > 1.0)
            {
                throw new InvalidOperationException("DIRCM engaged state stored dome cosine must be finite and within [0, 1].");
            }

            if ((state.CuePassband & ~SpectralBandMask.AllRadiometric) != 0)
            {
                throw new InvalidOperationException("DIRCM engaged state stored passband contains non-radiometric or undefined flags.");
            }
        }
        else
        {
            if (state.ActiveCueToken != 0u || state.CueRangeM != 0.0 || state.CuePassband != SpectralBandMask.None ||
                state.CueDomeCosineAlpha != 0.0 || state.CueDirectionWorld.X != 0.0 || state.CueDirectionWorld.Y != 0.0 || state.CueDirectionWorld.Z != 0.0)
            {
                throw new InvalidOperationException("DIRCM disengaged state must not carry a token or stored cue fields.");
            }
        }
    }

    /// <summary>
    /// Validates the physical fields of a Valid cue and returns its normalized world
    /// direction. Rejects non-finite/zero directions, non-positive/non-finite ranges,
    /// dome cosines outside [0, 1], and undefined passband flags.
    /// </summary>
    private static bool TryNormalizeCueFields(in DircmCue cue, out Vec3d unitDirection)
    {
        unitDirection = default;
        if (!IsFinite(cue.DirectionWorld))
        {
            return false;
        }

        double normSquared = (cue.DirectionWorld.X * cue.DirectionWorld.X) + (cue.DirectionWorld.Y * cue.DirectionWorld.Y) + (cue.DirectionWorld.Z * cue.DirectionWorld.Z);
        if (!double.IsFinite(normSquared) || !(normSquared > MinDirectionNorm * MinDirectionNorm))
        {
            return false;
        }

        double norm = Math.Sqrt(normSquared);
        if (!double.IsFinite(norm) || !(norm > MinDirectionNorm))
        {
            return false;
        }

        if (!double.IsFinite(cue.RangeM) || cue.RangeM <= 0.0)
        {
            return false;
        }

        if (!double.IsFinite(cue.DomeCosineAlpha) || cue.DomeCosineAlpha < 0.0 || cue.DomeCosineAlpha > 1.0)
        {
            return false;
        }

        if ((cue.VictimPassband & ~SpectralBandMask.AllRadiometric) != 0)
        {
            return false;
        }

        unitDirection = new Vec3d(cue.DirectionWorld.X / norm, cue.DirectionWorld.Y / norm, cue.DirectionWorld.Z / norm);
        return IsFinite(unitDirection);
    }

    /// <summary>
    /// Draws two independent standard normals with the Box-Muller transform from two
    /// xorshift128+ outputs. The xorshift128+ transition is identical to
    /// <see cref="Xoroshiro128Plus"/>, carried as local words because that type's state
    /// setters are private. <paramref name="normal0"/> (azimuth axis) is the cosine variate,
    /// <paramref name="normal1"/> (elevation axis) the sine variate.
    /// </summary>
    private static void NextGaussianPair(ref ulong state0, ref ulong state1, out double normal0, out double normal1)
    {
        double uniform1 = NextUnitDouble(ref state0, ref state1);
        double uniform2 = NextUnitDouble(ref state0, ref state1);
        if (uniform1 < 1e-12)
        {
            uniform1 = 1e-12;
        }

        double radius = Math.Sqrt(-2.0 * Math.Log(uniform1));
        double angle = Math.Tau * uniform2;
        normal0 = radius * Math.Cos(angle);
        normal1 = radius * Math.Sin(angle);
    }

    private static double NextUnitDouble(ref ulong state0, ref ulong state1) =>
        (NextXoroshiroUInt64(ref state0, ref state1) >> 11) * (1.0 / (1UL << 53));

    private static ulong NextXoroshiroUInt64(ref ulong state0, ref ulong state1)
    {
        unchecked
        {
            ulong first = state0;
            ulong second = state1;
            ulong output = first + second;
            second ^= first;
            state0 = BitOperations.RotateLeft(first, 24) ^ second ^ (second << 16);
            state1 = BitOperations.RotateLeft(second, 37);
            return output;
        }
    }

    /// <summary>
    /// Normalizes a finite nonzero direction robustly (scaling by the largest component keeps
    /// intermediate squares from overflowing or underflowing) and returns false for zero or
    /// non-finite vectors. Zero allocations.
    /// </summary>
    private static bool TryNormalizeDirection(Vec3d direction, out Vec3d unit)
    {
        unit = default;
        if (!IsFinite(direction))
        {
            return false;
        }

        double maxAbs = Math.Max(Math.Abs(direction.X), Math.Max(Math.Abs(direction.Y), Math.Abs(direction.Z)));
        if (!(maxAbs > 0.0))
        {
            return false;
        }

        double sx = direction.X / maxAbs;
        double sy = direction.Y / maxAbs;
        double sz = direction.Z / maxAbs;
        double norm = Math.Sqrt((sx * sx) + (sy * sy) + (sz * sz));
        if (!double.IsFinite(norm) || !(norm > 0.0))
        {
            return false;
        }

        unit = new Vec3d(sx / norm, sy / norm, sz / norm);
        return IsFinite(unit);
    }

    private static bool IsFinite(Vec3d v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static bool IsFinite(Quatd q) =>
        double.IsFinite(q.X) && double.IsFinite(q.Y) && double.IsFinite(q.Z) && double.IsFinite(q.W);

    private static double Length(Vec3d v) => Math.Sqrt((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z));

    private static double Dot(Vec3d a, Vec3d b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);
}
