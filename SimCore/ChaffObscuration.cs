using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Optional physical chaff-cloud volume, extinction, resonance and Doppler-spread parameters
/// attached to a <see cref="BallisticDefinition"/> of kind <see cref="BallisticKind.Chaff"/>.
/// Absent parameters keep legacy chaff as a pure resolved scatterer with unity path attenuation.
/// </summary>
public readonly record struct ChaffObscurationParameters(
    double InitialRadiusM,
    double MaxCloudRadiusM,
    double BloomTimeS,
    double ExtinctionCrossSectionM2PerKg,
    double BandExtinctionScale,
    double ResonanceFrequencyHz,
    double ResonanceHalfWidthHz,
    double DopplerSpreadMps)
{
    /// <summary>Number of little-endian f64 payload values of optional pack section id 7.</summary>
    public const int PayloadDoubleCount = 8;

    /// <summary>Exact payload length in bytes of optional pack section id 7 (version 1).</summary>
    public const int PayloadBytes = PayloadDoubleCount * sizeof(double);

    /// <summary>Validates the physical bounds; throws <see cref="ArgumentOutOfRangeException"/> on any violation.</summary>
    public void Validate()
    {
        if (!double.IsFinite(InitialRadiusM) || InitialRadiusM <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(InitialRadiusM), "Initial chaff cloud radius must be finite and positive.");
        }

        if (!double.IsFinite(MaxCloudRadiusM) || MaxCloudRadiusM < InitialRadiusM)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxCloudRadiusM), "Maximum chaff cloud radius must be finite and at least the initial radius.");
        }

        if (!double.IsFinite(BloomTimeS) || BloomTimeS <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(BloomTimeS), "Chaff cloud radius bloom time must be finite and positive.");
        }

        if (!double.IsFinite(ExtinctionCrossSectionM2PerKg) || ExtinctionCrossSectionM2PerKg < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(ExtinctionCrossSectionM2PerKg), "Extinction cross-section per kg must be finite and nonnegative.");
        }

        if (!double.IsFinite(BandExtinctionScale) || BandExtinctionScale < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(BandExtinctionScale), "Band extinction scale must be finite and nonnegative.");
        }

        if (!double.IsFinite(ResonanceFrequencyHz) || ResonanceFrequencyHz <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(ResonanceFrequencyHz), "Chaff dipole resonance frequency must be finite and positive.");
        }

        if (!double.IsFinite(ResonanceHalfWidthHz) || ResonanceHalfWidthHz <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(ResonanceHalfWidthHz), "Chaff dipole resonance half-width must be finite and positive.");
        }

        if (!double.IsFinite(DopplerSpreadMps) || DopplerSpreadMps < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(DopplerSpreadMps), "Chaff internal Doppler spread must be finite and nonnegative.");
        }
    }
}

/// <summary>
/// Blittable per-tick snapshot of one active chaff cloud used by the pure RF kernels.
/// Built by <see cref="SimWorld"/> from the ballistic SoA state; never persisted or hashed.
/// </summary>
public readonly struct ChaffCloudDescriptor
{
    /// <summary>Owning chaff entity handle, or <c>default</c> for synthetic/harness clouds.</summary>
    public EntityHandle Cloud { get; init; }
    public Vec3d PositionM { get; init; }
    public Vec3d VelocityMps { get; init; }

    /// <summary>Current bloomed cloud radius r(t) in metres (0 disables chord extinction).</summary>
    public double RadiusM { get; init; }

    /// <summary>Unbanded bloomy radar cross-section PeakRcsM2 * Intensity (0 for clouds with no peak RCS).</summary>
    public double EffectiveRcsM2 { get; init; }

    /// <summary>Volumetric extinction coefficient alpha (1/m) at the cloud centre for the current intensity/bloom.</summary>
    public double ExtinctionCoeffPerM { get; init; }

    /// <summary>Designed half-wave dipole resonance frequency; 0 disables resonance roll-off (unity coupling).</summary>
    public double DesignFrequencyHz { get; init; }

    /// <summary>Half-width at half maximum of the dipole resonance; required positive when DesignFrequencyHz &gt; 0.</summary>
    public double ResonanceHalfWidthHz { get; init; }

    /// <summary>One-sigma internal dipole radial-velocity spread used to widen the Doppler resolution cell (m/s).</summary>
    public double DopplerSpreadMps { get; init; }
}

/// <summary>
/// Receiver resolution-cell description for monostatic chaff partitioning. The cell is evaluated around
/// each non-chaff target: range gate, angular beamwidth and (for coherent pulse-Doppler waveforms) Doppler gate.
/// The carrier frequency used for dipole resonance is <c>SpeedOfLightMps / WavelengthM</c>; <see cref="Band"/>
/// is retained as cell metadata for callers and is not used to scale in-cell RCS. For coherent reception,
/// <see cref="CoherentIntegrationTimeS"/> controls in-cell chaff Doppler decorrelation; zero disables it.
/// </summary>
public readonly struct ChaffCellSpec
{
    public Vec3d RadarPosM { get; init; }
    public double WavelengthM { get; init; }
    public double RangeHalfWidthM { get; init; }
    public double AngleHalfWidthRad { get; init; }
    public double DopplerHalfWidthHz { get; init; }
    public bool HasDoppler { get; init; }
    public RfBand Band { get; init; }

    /// <summary>
    /// Coherent integration time (seconds) used to decorrelate in-cell chaff by its internal Doppler spread.
    /// Nonnegative; zero disables decorrelation for legacy callers. Ignored when <see cref="HasDoppler"/> is false.
    /// </summary>
    public double CoherentIntegrationTimeS { get; init; }
}

/// <summary>
/// Bistatic two-leg resolution-cell description for SARH chaff partitioning (R2-E item 3, #34/#14).
/// In-cell attribution uses the bistatic path range <c>R1+R2</c> (transmitter-to-scatterer plus
/// receiver-to-scatterer), receiver-referenced angular separation, and bistatic path-rate Doppler
/// <c>(v_c-v_tx).u1 + (v_c-v_rx).u2</c>. Dipole resonance still uses the illumination carrier
/// <c>SpeedOfLightMps / WavelengthM</c>; coherent chaff decorrelation still uses
/// <see cref="CoherentIntegrationTimeS"/>.
/// </summary>
public readonly struct ChaffBistaticCellSpec
{
    public Vec3d TransmitterPosM { get; init; }
    public Vec3d TransmitterVelMps { get; init; }
    public Vec3d ReceiverPosM { get; init; }
    public Vec3d ReceiverVelMps { get; init; }
    public double WavelengthM { get; init; }
    public double RangeHalfWidthM { get; init; }
    public double AngleHalfWidthRad { get; init; }
    public double DopplerHalfWidthHz { get; init; }
    public bool HasDoppler { get; init; }
    public RfBand Band { get; init; }
    public double CoherentIntegrationTimeS { get; init; }
}

/// <summary>
/// Pure, stateless, zero-allocation chaff physics kernels shared by <see cref="SimWorld"/> and the Pk harness:
/// dipole resonance, ray-cloud segment-chord extinction and resolution-cell partitioning.
/// </summary>
public static class ChaffObscuration
{
    /// <summary>Default cap on accumulated optical depth passed to <see cref="Math.Exp"/> (exp(60) ~ 1.1e26 loss).</summary>
    public const double DefaultMaxOpticalDepth = 60.0;

    /// <summary>
    /// Half-wave dipole resonance coupling in [0, 1]: unity at <paramref name="designFrequencyHz"/>,
    /// one half at +-<paramref name="halfWidthHz"/>, falling as 1/detuning^2 out of band.
    /// A nonpositive design frequency disables the roll-off and returns exactly 1.0.
    /// </summary>
    public static double ResonanceLin(double frequencyHz, double designFrequencyHz, double halfWidthHz)
    {
        if (!double.IsFinite(frequencyHz) || frequencyHz <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(frequencyHz));
        }

        if (!double.IsFinite(designFrequencyHz) || designFrequencyHz < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(designFrequencyHz));
        }

        if (!double.IsFinite(halfWidthHz) || halfWidthHz < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(halfWidthHz));
        }

        if (designFrequencyHz == 0.0)
        {
            return 1.0;
        }

        if (halfWidthHz == 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(halfWidthHz), "Resonance half-width must be positive when a design frequency is set.");
        }

        double detuning = (frequencyHz - designFrequencyHz) / halfWidthHz;
        return 1.0 / (1.0 + (detuning * detuning));
    }

    /// <summary>Validates one cloud descriptor; throws <see cref="ArgumentOutOfRangeException"/> on nonfinite or negative values.</summary>
    public static void ValidateCloud(in ChaffCloudDescriptor cloud)
    {
        if (!IsFinite(cloud.PositionM) || !IsFinite(cloud.VelocityMps))
        {
            throw new ArgumentOutOfRangeException(nameof(cloud), "Chaff cloud position and velocity must be finite.");
        }

        if (!double.IsFinite(cloud.RadiusM) || cloud.RadiusM < 0.0 ||
            !double.IsFinite(cloud.EffectiveRcsM2) || cloud.EffectiveRcsM2 < 0.0 ||
            !double.IsFinite(cloud.ExtinctionCoeffPerM) || cloud.ExtinctionCoeffPerM < 0.0 ||
            !double.IsFinite(cloud.DesignFrequencyHz) || cloud.DesignFrequencyHz < 0.0 ||
            !double.IsFinite(cloud.ResonanceHalfWidthHz) || cloud.ResonanceHalfWidthHz < 0.0 ||
            !double.IsFinite(cloud.DopplerSpreadMps) || cloud.DopplerSpreadMps < 0.0 ||
            (cloud.DesignFrequencyHz > 0.0 && cloud.ResonanceHalfWidthHz <= 0.0))
        {
            throw new ArgumentOutOfRangeException(nameof(cloud), "Chaff cloud radius, RCS, extinction, resonance and Doppler spread must be finite and nonnegative.");
        }
    }

    /// <summary>
    /// Effective resolved-chaff RCS after the dipole resonance at <paramref name="frequencyHz"/>:
    /// <c>effectiveRcsM2 * ResonanceLin(frequencyHz, designFrequencyHz, halfWidthHz)</c>. The caller must
    /// account for the radar RCS band multiplier separately where its RF path applies one.
    /// </summary>
    public static double ResolvedChaffRcsM2(double effectiveRcsM2, double frequencyHz, double designFrequencyHz, double halfWidthHz)
    {
        if (!double.IsFinite(effectiveRcsM2) || effectiveRcsM2 < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(effectiveRcsM2), "Effective chaff RCS must be finite and nonnegative.");
        }

        return effectiveRcsM2 * ResonanceLin(frequencyHz, designFrequencyHz, halfWidthHz);
    }

    /// <summary>
    /// Computes the chaff path loss factor L &gt;= 1.0 along the segment <paramref name="startM"/> -&gt; <paramref name="endM"/>
    /// at <paramref name="frequencyHz"/>: <c>L = exp(min(maxOpticalDepth, sum_i alpha_i * resonance_i(f) * chord_i))</c>.
    /// A cloud contributes only for the portion of the segment inside its sphere: the ray-sphere entry/exit
    /// parameters are clipped to [0, 1], so interior endpoints shorten the chord instead of counting the full
    /// sphere diameter. A zero-length segment contributes no chord. The owning cloud identified by
    /// <paramref name="excludeCloud"/> is skipped so a resolved chaff scatterer does not attenuate its own return.
    /// With no clouds, zero extinction, or no intersection the result is exactly 1.0.
    /// </summary>
    public static double ComputeChaffPathAttenuationLin(
        Vec3d startM,
        Vec3d endM,
        double frequencyHz,
        ReadOnlySpan<ChaffCloudDescriptor> clouds,
        double maxOpticalDepth = DefaultMaxOpticalDepth,
        EntityHandle excludeCloud = default)
    {
        if (!IsFinite(startM) || !IsFinite(endM))
        {
            throw new ArgumentOutOfRangeException(nameof(startM), "Chaff path endpoints must be finite.");
        }

        if (!double.IsFinite(frequencyHz) || frequencyHz <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(frequencyHz));
        }

        if (!double.IsFinite(maxOpticalDepth) || maxOpticalDepth <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxOpticalDepth));
        }

        if (clouds.Length == 0)
        {
            return 1.0;
        }

        // Validate every descriptor up front: the early optical-depth cap below
        // must not hide malformed trailing clouds from the kernel contract.
        for (int i = 0; i < clouds.Length; i++)
        {
            ValidateCloud(in clouds[i]);
        }

        double dx = endM.X - startM.X;
        double dy = endM.Y - startM.Y;
        double dz = endM.Z - startM.Z;
        double lengthSq = (dx * dx) + (dy * dy) + (dz * dz);
        double tau = 0.0;
        for (int i = 0; i < clouds.Length; i++)
        {
            ref readonly ChaffCloudDescriptor cloud = ref clouds[i];
            if (excludeCloud != default && cloud.Cloud == excludeCloud)
            {
                continue;
            }

            if (!(cloud.ExtinctionCoeffPerM > 0.0) || !(cloud.RadiusM > 0.0))
            {
                continue;
            }

            if (!(lengthSq > 0.0))
            {
                continue;
            }

            double ox = cloud.PositionM.X - startM.X;
            double oy = cloud.PositionM.Y - startM.Y;
            double oz = cloud.PositionM.Z - startM.Z;
            double tCenter = ((ox * dx) + (oy * dy) + (oz * dz)) / lengthSq;
            double px = ox - (dx * tCenter);
            double py = oy - (dy * tCenter);
            double pz = oz - (dz * tCenter);
            double distSq = (px * px) + (py * py) + (pz * pz);
            double radiusSq = cloud.RadiusM * cloud.RadiusM;
            if (distSq >= radiusSq)
            {
                continue;
            }

            double halfParam = Math.Sqrt((radiusSq - distSq) / lengthSq);
            double entry = Math.Max(0.0, tCenter - halfParam);
            double exit = Math.Min(1.0, tCenter + halfParam);
            if (!(exit > entry))
            {
                continue;
            }

            double chordM = (exit - entry) * Math.Sqrt(lengthSq);
            double resonance = ResonanceLin(frequencyHz, cloud.DesignFrequencyHz, cloud.ResonanceHalfWidthHz);
            tau += cloud.ExtinctionCoeffPerM * resonance * chordM;
            if (tau >= maxOpticalDepth)
            {
                return Math.Exp(maxOpticalDepth);
            }
        }

        if (!(tau > 0.0))
        {
            return 1.0;
        }

        return Math.Exp(tau < maxOpticalDepth ? tau : maxOpticalDepth);
    }

    /// <summary>
    /// Partitions chaff clouds against the non-chaff radar targets of one dwell.
    /// A cloud with positive effective RCS is attributed to the nearest in-cell target (single owner) and adds
    /// <c>EffectiveRcsM2 * ResonanceLin(c / WavelengthM, DesignFrequencyHz, ResonanceHalfWidthHz) * decorrelation</c>
    /// (where coherent in-cell chaff is decorrelated by its Doppler spread over the coherent integration time) to that
    /// target's in-cell interference RCS. A cloud that is in no
    /// target's range/angle/Doppler cell has its index appended to <paramref name="resolvedCloudIndices"/> so it can be
    /// exposed as an independent competing scatterer. A cloud is never both in-cell and resolved on the same dwell.
    /// Zero-RCS clouds are ignored here (they only contribute path extinction). Returns the resolved-cloud count.
    /// </summary>
    public static int PartitionInCellRcsM2(
        ReadOnlySpan<RfTargetDescriptor> nonChaffTargets,
        ReadOnlySpan<ChaffCloudDescriptor> clouds,
        in ChaffCellSpec cell,
        Span<double> inCellRcsPerTarget,
        Span<int> resolvedCloudIndices)
    {
        if (inCellRcsPerTarget.Length < nonChaffTargets.Length)
        {
            throw new ArgumentException("In-cell RCS buffer is smaller than the target list.", nameof(inCellRcsPerTarget));
        }

        if (resolvedCloudIndices.Length < clouds.Length)
        {
            throw new ArgumentException("Resolved-cloud buffer is smaller than the cloud list.", nameof(resolvedCloudIndices));
        }

        if (!IsFinite(cell.RadarPosM))
        {
            throw new ArgumentOutOfRangeException(nameof(cell), "Chaff cell radar position must be finite.");
        }

        if (!double.IsFinite(cell.WavelengthM) || cell.WavelengthM <= 0.0 ||
            !double.IsFinite(cell.RangeHalfWidthM) || cell.RangeHalfWidthM < 0.0 ||
            !double.IsFinite(cell.AngleHalfWidthRad) || cell.AngleHalfWidthRad < 0.0 || cell.AngleHalfWidthRad > Math.PI ||
            !double.IsFinite(cell.DopplerHalfWidthHz) || cell.DopplerHalfWidthHz < 0.0 ||
            !double.IsFinite(cell.CoherentIntegrationTimeS) || cell.CoherentIntegrationTimeS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(cell), "Chaff cell geometry must be finite with positive wavelength and nonnegative half-widths.");
        }

        for (int j = 0; j < nonChaffTargets.Length; j++)
        {
            ref readonly RfTargetDescriptor target = ref nonChaffTargets[j];
            if (!IsFinite(target.PositionM) || !IsFinite(target.VelocityMps))
            {
                throw new ArgumentOutOfRangeException(nameof(nonChaffTargets), "Target position and velocity must be finite.");
            }
        }

        for (int j = 0; j < nonChaffTargets.Length; j++)
        {
            inCellRcsPerTarget[j] = 0.0;
        }

        if (clouds.Length == 0)
        {
            return 0;
        }

        double carrierFrequencyHz = RfMath.SpeedOfLightMps / cell.WavelengthM;
        bool fullAngle = cell.AngleHalfWidthRad >= Math.PI - 1e-12;
        double cosHalfAngle = fullAngle ? -1.0 : Math.Cos(cell.AngleHalfWidthRad);
        double rangeHalfWidthM = cell.RangeHalfWidthM;
        double angleHalfWidthRad = cell.AngleHalfWidthRad;
        double dopplerHalfWidthHz = cell.DopplerHalfWidthHz;
        double wavelengthM = cell.WavelengthM;
        int resolvedCount = 0;

        for (int i = 0; i < clouds.Length; i++)
        {
            ref readonly ChaffCloudDescriptor cloud = ref clouds[i];
            ValidateCloud(in cloud);
            double resonance = ResonanceLin(carrierFrequencyHz, cloud.DesignFrequencyHz, cloud.ResonanceHalfWidthHz);
            double decorrelation = 1.0;
            if (cell.HasDoppler && cloud.DopplerSpreadMps > 0.0 && cell.CoherentIntegrationTimeS > 0.0)
            {
                decorrelation = Math.Min(
                    1.0,
                    1.0 / (1.0 + ((2.0 * cloud.DopplerSpreadMps * cell.CoherentIntegrationTimeS) / wavelengthM)));
            }

            double contribution = cloud.EffectiveRcsM2 * resonance * decorrelation;
            if (!(contribution > 0.0))
            {
                continue;
            }

            double cdx = cloud.PositionM.X - cell.RadarPosM.X;
            double cdy = cloud.PositionM.Y - cell.RadarPosM.Y;
            double cdz = cloud.PositionM.Z - cell.RadarPosM.Z;
            double cloudRangeM = Math.Sqrt((cdx * cdx) + (cdy * cdy) + (cdz * cdz));
            Vec3d cloudLos = SimMath.SafeNormalize(new Vec3d(cdx, cdy, cdz));
            double cloudRadialMps = ((cloud.VelocityMps.X * cdx) + (cloud.VelocityMps.Y * cdy) + (cloud.VelocityMps.Z * cdz)) /
                Math.Max(1.0, cloudRangeM);
            int owner = -1;
            double bestMetric = double.PositiveInfinity;

            for (int j = 0; j < nonChaffTargets.Length; j++)
            {
                ref readonly RfTargetDescriptor target = ref nonChaffTargets[j];
                double tdx = target.PositionM.X - cell.RadarPosM.X;
                double tdy = target.PositionM.Y - cell.RadarPosM.Y;
                double tdz = target.PositionM.Z - cell.RadarPosM.Z;
                double targetRangeM = Math.Sqrt((tdx * tdx) + (tdy * tdy) + (tdz * tdz));
                double rangeDiffM = Math.Abs(cloudRangeM - targetRangeM);
                if (rangeDiffM > rangeHalfWidthM)
                {
                    continue;
                }

                Vec3d targetLos = SimMath.SafeNormalize(new Vec3d(tdx, tdy, tdz));
                double dot = (cloudLos.X * targetLos.X) + (cloudLos.Y * targetLos.Y) + (cloudLos.Z * targetLos.Z);
                double angleNorm = 0.0;
                if (!fullAngle)
                {
                    if (dot < cosHalfAngle - 1e-12)
                    {
                        continue;
                    }

                    double clampedDot = dot > 1.0 ? 1.0 : (dot < -1.0 ? -1.0 : dot);
                    double angleRad = Math.Acos(clampedDot);
                    if (angleRad > angleHalfWidthRad + 1e-12)
                    {
                        continue;
                    }

                    angleNorm = angleHalfWidthRad > 0.0 ? angleRad / angleHalfWidthRad : 0.0;
                }

                double dopplerNorm = 0.0;
                if (cell.HasDoppler)
                {
                    double targetRadialMps = (target.VelocityMps.X * targetLos.X) +
                        (target.VelocityMps.Y * targetLos.Y) + (target.VelocityMps.Z * targetLos.Z);
                    double separationHz = 2.0 * Math.Abs(cloudRadialMps - targetRadialMps) / wavelengthM;
                    double limitHz = dopplerHalfWidthHz + ((2.0 * cloud.DopplerSpreadMps) / wavelengthM);
                    if (separationHz > limitHz)
                    {
                        continue;
                    }

                    dopplerNorm = limitHz > 0.0 ? separationHz / limitHz : 0.0;
                }

                double rangeNorm = rangeHalfWidthM > 0.0 ? rangeDiffM / rangeHalfWidthM : 0.0;
                double metric = (rangeNorm * rangeNorm) + (angleNorm * angleNorm) + (dopplerNorm * dopplerNorm);
                if (metric < bestMetric)
                {
                    bestMetric = metric;
                    owner = j;
                }
            }

            if (owner >= 0)
            {
                inCellRcsPerTarget[owner] += contribution;
            }
            else
            {
                resolvedCloudIndices[resolvedCount++] = i;
            }
        }

        return resolvedCount;
    }

    /// <summary>
    /// Bistatic counterpart of <see cref="PartitionInCellRcsM2"/> for SARH illumination/chaff cells.
    /// A cloud is in-cell with a target when its bistatic path range <c>R1+R2</c> is within
    /// <see cref="ChaffBistaticCellSpec.RangeHalfWidthM"/>, its direction from the receiver is inside
    /// the receiver cone (when not full-angle), and (when <see cref="ChaffBistaticCellSpec.HasDoppler"/>)
    /// the bistatic path-rate separation in Doppler Hz is within the cell plus dipole Doppler spread.
    /// Single-owner nearest-metric partitioning, resonance coupling, coherent decorrelation and
    /// resolved-cloud output mirror the monostatic kernel exactly; zero-RCS clouds are ignored here.
    /// </summary>
    public static int PartitionInCellBistaticRcsM2(
        ReadOnlySpan<RfTargetDescriptor> nonChaffTargets,
        ReadOnlySpan<ChaffCloudDescriptor> clouds,
        in ChaffBistaticCellSpec cell,
        Span<double> inCellRcsPerTarget,
        Span<int> resolvedCloudIndices)
    {
        if (inCellRcsPerTarget.Length < nonChaffTargets.Length)
        {
            throw new ArgumentException("In-cell RCS buffer is smaller than the target list.", nameof(inCellRcsPerTarget));
        }

        if (resolvedCloudIndices.Length < clouds.Length)
        {
            throw new ArgumentException("Resolved-cloud buffer is smaller than the cloud list.", nameof(resolvedCloudIndices));
        }

        if (!IsFinite(cell.TransmitterPosM) || !IsFinite(cell.TransmitterVelMps) ||
            !IsFinite(cell.ReceiverPosM) || !IsFinite(cell.ReceiverVelMps))
        {
            throw new ArgumentOutOfRangeException(nameof(cell), "Bistatic chaff cell endpoints and velocities must be finite.");
        }

        if (!double.IsFinite(cell.WavelengthM) || cell.WavelengthM <= 0.0 ||
            !double.IsFinite(cell.RangeHalfWidthM) || cell.RangeHalfWidthM < 0.0 ||
            !double.IsFinite(cell.AngleHalfWidthRad) || cell.AngleHalfWidthRad < 0.0 || cell.AngleHalfWidthRad > Math.PI ||
            !double.IsFinite(cell.DopplerHalfWidthHz) || cell.DopplerHalfWidthHz < 0.0 ||
            !double.IsFinite(cell.CoherentIntegrationTimeS) || cell.CoherentIntegrationTimeS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(cell), "Bistatic chaff cell geometry must be finite with positive wavelength and nonnegative half-widths.");
        }

        for (int j = 0; j < nonChaffTargets.Length; j++)
        {
            ref readonly RfTargetDescriptor target = ref nonChaffTargets[j];
            if (!IsFinite(target.PositionM) || !IsFinite(target.VelocityMps))
            {
                throw new ArgumentOutOfRangeException(nameof(nonChaffTargets), "Target position and velocity must be finite.");
            }
        }

        for (int j = 0; j < nonChaffTargets.Length; j++)
        {
            inCellRcsPerTarget[j] = 0.0;
        }

        if (clouds.Length == 0)
        {
            return 0;
        }

        Vec3d txPos = cell.TransmitterPosM;
        Vec3d rxPos = cell.ReceiverPosM;
        Vec3d txVel = cell.TransmitterVelMps;
        Vec3d rxVel = cell.ReceiverVelMps;
        double carrierFrequencyHz = RfMath.SpeedOfLightMps / cell.WavelengthM;
        bool fullAngle = cell.AngleHalfWidthRad >= Math.PI - 1e-12;
        double cosHalfAngle = fullAngle ? -1.0 : Math.Cos(cell.AngleHalfWidthRad);
        double rangeHalfWidthM = cell.RangeHalfWidthM;
        double angleHalfWidthRad = cell.AngleHalfWidthRad;
        double dopplerHalfWidthHz = cell.DopplerHalfWidthHz;
        double wavelengthM = cell.WavelengthM;
        int resolvedCount = 0;

        for (int i = 0; i < clouds.Length; i++)
        {
            ref readonly ChaffCloudDescriptor cloud = ref clouds[i];
            ValidateCloud(in cloud);
            double resonance = ResonanceLin(carrierFrequencyHz, cloud.DesignFrequencyHz, cloud.ResonanceHalfWidthHz);
            double decorrelation = 1.0;
            if (cell.HasDoppler && cloud.DopplerSpreadMps > 0.0 && cell.CoherentIntegrationTimeS > 0.0)
            {
                decorrelation = Math.Min(
                    1.0,
                    1.0 / (1.0 + ((2.0 * cloud.DopplerSpreadMps * cell.CoherentIntegrationTimeS) / wavelengthM)));
            }

            double contribution = cloud.EffectiveRcsM2 * resonance * decorrelation;
            if (!(contribution > 0.0))
            {
                continue;
            }

            Vec3d cloudToTx = new(cloud.PositionM.X - txPos.X, cloud.PositionM.Y - txPos.Y, cloud.PositionM.Z - txPos.Z);
            Vec3d cloudToRx = new(cloud.PositionM.X - rxPos.X, cloud.PositionM.Y - rxPos.Y, cloud.PositionM.Z - rxPos.Z);
            double cloudR1 = Length(cloudToTx);
            double cloudR2 = Length(cloudToRx);
            double cloudRangeSumM = cloudR1 + cloudR2;
            Vec3d cloudTxLos = SimMath.SafeNormalize(cloudToTx);
            Vec3d cloudRxLos = SimMath.SafeNormalize(cloudToRx);
            double cloudPathRateMps =
                (((cloud.VelocityMps.X - txVel.X) * cloudTxLos.X) +
                 ((cloud.VelocityMps.Y - txVel.Y) * cloudTxLos.Y) +
                 ((cloud.VelocityMps.Z - txVel.Z) * cloudTxLos.Z)) +
                (((cloud.VelocityMps.X - rxVel.X) * cloudRxLos.X) +
                 ((cloud.VelocityMps.Y - rxVel.Y) * cloudRxLos.Y) +
                 ((cloud.VelocityMps.Z - rxVel.Z) * cloudRxLos.Z));
            int owner = -1;
            double bestMetric = double.PositiveInfinity;

            for (int j = 0; j < nonChaffTargets.Length; j++)
            {
                ref readonly RfTargetDescriptor target = ref nonChaffTargets[j];
                Vec3d targetToTx = new(target.PositionM.X - txPos.X, target.PositionM.Y - txPos.Y, target.PositionM.Z - txPos.Z);
                Vec3d targetToRx = new(target.PositionM.X - rxPos.X, target.PositionM.Y - rxPos.Y, target.PositionM.Z - rxPos.Z);
                double targetR1 = Length(targetToTx);
                double targetR2 = Length(targetToRx);
                double rangeDiffM = Math.Abs(cloudRangeSumM - (targetR1 + targetR2));
                if (rangeDiffM > rangeHalfWidthM)
                {
                    continue;
                }

                Vec3d targetRxLos = SimMath.SafeNormalize(targetToRx);
                double rxDot = (cloudRxLos.X * targetRxLos.X) + (cloudRxLos.Y * targetRxLos.Y) + (cloudRxLos.Z * targetRxLos.Z);
                double angleNorm = 0.0;
                if (!fullAngle)
                {
                    if (rxDot < cosHalfAngle - 1e-12)
                    {
                        continue;
                    }

                    double clampedDot = rxDot > 1.0 ? 1.0 : (rxDot < -1.0 ? -1.0 : rxDot);
                    double angleRad = Math.Acos(clampedDot);
                    if (angleRad > angleHalfWidthRad + 1e-12)
                    {
                        continue;
                    }

                    angleNorm = angleHalfWidthRad > 0.0 ? angleRad / angleHalfWidthRad : 0.0;
                }

                double dopplerNorm = 0.0;
                if (cell.HasDoppler)
                {
                    Vec3d targetTxLos = SimMath.SafeNormalize(targetToTx);
                    double targetPathRateMps =
                        (((target.VelocityMps.X - txVel.X) * targetTxLos.X) +
                         ((target.VelocityMps.Y - txVel.Y) * targetTxLos.Y) +
                         ((target.VelocityMps.Z - txVel.Z) * targetTxLos.Z)) +
                        (((target.VelocityMps.X - rxVel.X) * targetRxLos.X) +
                         ((target.VelocityMps.Y - rxVel.Y) * targetRxLos.Y) +
                         ((target.VelocityMps.Z - rxVel.Z) * targetRxLos.Z));
                    double separationHz = Math.Abs(cloudPathRateMps - targetPathRateMps) / wavelengthM;
                    double limitHz = dopplerHalfWidthHz + ((2.0 * cloud.DopplerSpreadMps) / wavelengthM);
                    if (separationHz > limitHz)
                    {
                        continue;
                    }

                    dopplerNorm = limitHz > 0.0 ? separationHz / limitHz : 0.0;
                }

                double rangeNorm = rangeHalfWidthM > 0.0 ? rangeDiffM / rangeHalfWidthM : 0.0;
                double metric = (rangeNorm * rangeNorm) + (angleNorm * angleNorm) + (dopplerNorm * dopplerNorm);
                if (metric < bestMetric)
                {
                    bestMetric = metric;
                    owner = j;
                }
            }

            if (owner >= 0)
            {
                inCellRcsPerTarget[owner] += contribution;
            }
            else
            {
                resolvedCloudIndices[resolvedCount++] = i;
            }
        }

        return resolvedCount;
    }

    private static bool IsFinite(Vec3d v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static double Length(Vec3d v) => Math.Sqrt((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z));
}
