using System;
using System.Runtime.CompilerServices;
using SimCore.Contracts;

namespace SimCore;

/// <summary>Fixed 9x9 normalized silhouette correlation template (81 floats, row-major).</summary>
[InlineArray(Size)]
public struct IirTemplate9x9 : IEquatable<IirTemplate9x9>
{
    public const int Size = 81;
    private float _element0;

    public bool Equals(IirTemplate9x9 other)
    {
        for (int i = 0; i < Size; i++)
        {
            if (BitConverter.SingleToInt32Bits(this[i]) != BitConverter.SingleToInt32Bits(other[i]))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is IirTemplate9x9 other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = 17;
            for (int i = 0; i < Size; i++)
            {
                hash = (hash * 31) + BitConverter.SingleToInt32Bits(this[i]);
            }

            return hash;
        }
    }

    public static bool operator ==(IirTemplate9x9 left, IirTemplate9x9 right) => left.Equals(right);

    public static bool operator !=(IirTemplate9x9 left, IirTemplate9x9 right) => !left.Equals(right);
}

/// <summary>One persistent point-regime blob track (8 slots maximum).</summary>
public readonly record struct IirBlobTrack
{
    public bool Valid { get; init; }
    public float U { get; init; }
    public float V { get; init; }
    public float Du { get; init; }
    public float Dv { get; init; }
    public float AreaPx { get; init; }
    public float Flux { get; init; }
    public float PeakFlux { get; init; }
    public float Compactness { get; init; }
    public float SpectralRatio { get; init; }
    public bool SpectralRatioValid { get; init; }
    public uint AgeFrames { get; init; }
    public uint MissedFrames { get; init; }
}

/// <summary>Fixed eight-slot point-regime multi-blob persistence store.</summary>
[InlineArray(8)]
public struct IirBlobTrackSlots : IEquatable<IirBlobTrackSlots>
{
    public const int Length = 8;
    private IirBlobTrack _element0;

    public bool Equals(IirBlobTrackSlots other)
    {
        for (int i = 0; i < Length; i++)
        {
            if (!this[i].Equals(other[i]))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is IirBlobTrackSlots other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = 17;
            for (int i = 0; i < Length; i++)
            {
                hash = (hash * 31) + this[i].GetHashCode();
            }

            return hash;
        }
    }

    public static bool operator ==(IirBlobTrackSlots left, IirBlobTrackSlots right) => left.Equals(right);

    public static bool operator !=(IirBlobTrackSlots left, IirBlobTrackSlots right) => !left.Equals(right);
}

/// <summary>
/// Complete mutable Gen 4 IIR seeker state: common seeker state plus the 9x9 normalized
/// silhouette template, eight point-blob tracks, saturation/NCC/AGC memory, optical t_go
/// filters, cadence phase and xoshiro128+ noise state. It is a value-only record struct so
/// world copy, clone, snapshot, equality and hashing have no hidden aliasing.
/// </summary>
public readonly record struct Gen4IirState
{
    public bool Initialized { get; init; }
    public IrSeekerPhase Phase { get; init; }
    public IrSeekerMode Mode { get; init; }
    public Vec3d GimbalDirBody { get; init; }
    public Vec3d LosDirWorld { get; init; }
    public Vec3d LosRateWorldRadps { get; init; }
    public Vec3d TrackCentroidDirBody { get; init; }
    public Vec3d LastCentroidErrorRd { get; init; }
    public double TrackSnr { get; init; }
    public double TrackFluxWm2 { get; init; }
    public double LockTimeS { get; init; }
    public double SimTimeS { get; init; }
    public double LastDtS { get; init; }
    public ulong TickCount { get; init; }
    public ulong FrameCount { get; init; }
    public uint CoastTriggerCount { get; init; }
    public uint BreakLockCount { get; init; }

    public bool NoiseRngInitialized { get; init; }
    public ulong NoiseState0 { get; init; }
    public ulong NoiseState1 { get; init; }
    public ulong NoiseSeed { get; init; }

    public int CadenceTicksRemaining { get; init; }
    public int CadencePeriodTicks { get; init; }
    public int CadencePhaseOffsetTicks { get; init; }
    public double LastFrameTimeS { get; init; }
    public double FrameDtS { get; init; }

    public double SaturationFraction { get; init; }
    public double AgcGain { get; init; }
    public double FramePeakFluxWm2 { get; init; }
    public double LastNcc { get; init; }
    public bool NccEvaluated { get; init; }
    public bool TemplateValid { get; init; }
    public IirTemplate9x9 Template { get; init; }
    public IirBlobTrackSlots Tracks { get; init; }
    public int TargetTrackIndex { get; init; }

    public bool HasPixelReference { get; init; }
    public double LastCentroidU { get; init; }
    public double LastCentroidV { get; init; }
    public double PixelVelU { get; init; }
    public double PixelVelV { get; init; }
    public double LastCentroidErrorPx { get; init; }
    public double LastDiameterPx { get; init; }
    public bool ResolvedRegime { get; init; }

    public double LastThetaRad { get; init; }
    public double ThetaFilteredRad { get; init; }
    public double ThetaRateFilteredRadps { get; init; }
    public bool ThetaFilterInitialized { get; init; }
    public double OpticalTgoS { get; init; }
    public bool OpticalTgoValid { get; init; }

    public bool InertialCoastActive { get; init; }
    public bool CoastBySaturation { get; init; }
    public bool CoastByNcc { get; init; }
    public double CoastElapsedS { get; init; }
    public double CoastStartTimeS { get; init; }
    public uint CoastClearFrames { get; init; }
    public uint BlobMissFrames { get; init; }
    public bool TentativeValid { get; init; }
    public float TentativeU { get; init; }
    public float TentativeV { get; init; }
    public uint TentativeHits { get; init; }
    public bool GimbalSlavingActive { get; init; }
    public bool GimbalAtLimit { get; init; }
    public bool SlewSaturated { get; init; }

    public bool HasSpectralReference { get; init; }
    public double SpectralReferenceRatio { get; init; }
    public double LastFluxMagnitude { get; init; }
    public double LastSpectralRatio { get; init; }
    public double PublishedClosingSpeedMps { get; init; }
    public ClosingSpeedSource PublishedClosingSource { get; init; }
}

/// <summary>Finite-only per-tick Gen 4 IIR diagnostics (never part of replay state).</summary>
public readonly record struct Gen4IirDiagnostics
{
    public bool FrameUpdated { get; init; }
    public bool FrameValid { get; init; }
    public bool Tone { get; init; }
    public double SaturationFraction { get; init; }
    public bool SaturationBreak { get; init; }
    public double Ncc { get; init; }
    public bool NccEvaluated { get; init; }
    public bool NccBreak { get; init; }
    public double AgcGainLin { get; init; }
    public bool AgcActive { get; init; }
    public double FramePeakFluxWm2 { get; init; }
    public double AngularDiameterRad { get; init; }
    public double DiameterPx { get; init; }
    public double ExpansionRateRadps { get; init; }
    public double OpticalTgoS { get; init; }
    public bool OpticalTgoValid { get; init; }
    public bool ResolvedRegime { get; init; }
    public int CclBlobCount { get; init; }
    public bool InertialCoasting { get; init; }
    public bool GimbalSlavingActive { get; init; }
    public bool GimbalAtLimit { get; init; }
    public bool SlewSaturated { get; init; }
    public bool CoastBySaturation { get; init; }
    public bool CoastByNcc { get; init; }
    public double CoastElapsedS { get; init; }
    public uint CoastTriggerCount { get; init; }
    public uint BreakLockCount { get; init; }
    public ulong FrameCount { get; init; }
    public double TrackSnr { get; init; }
    public double SpectralRatio { get; init; }
    public bool DualBandGateActive { get; init; }
    public int BackgroundRayCount { get; init; }
    public int ClusterPathQueryCount { get; init; }
    public double TargetCentroidU { get; init; }
    public double TargetCentroidV { get; init; }
    public double ClosingSpeedMps { get; init; }
    public ClosingSpeedSource ClosingSpeedSource { get; init; }
    public double VeilingGlarePeakWm2 { get; init; }
    public double SunGlarePeakWm2 { get; init; }
    public double FrameMedianWm2 { get; init; }
    public double FrameMadSigmaWm2 { get; init; }
    public double MaxBlobSnr { get; init; }
    public double MaxBlobMagnitudeWm2 { get; init; }
    public int MaxBlobAreaPx { get; init; }
    public double MaxBlobPeakWm2 { get; init; }
    public double ThresholdLevelWm2 { get; init; }
}

/// <summary>
/// Portable deterministic 64x64 imaging-infrared rasterizer and tracker backend. The default
/// implementation is <see cref="CpuIirRasterizer"/>; a future GPU backend may implement the same
/// contract, but the CPU path is the authoritative replay backend for Gen 4 IIR.
/// </summary>
public interface IIirRasterizer
{
    int Width { get; }
    int Height { get; }

    /// <summary>
    /// Evaluates one seeker tick. Returns true when an FPA frame was rasterized; false when the
    /// cadence skipped frame rendering and the prior track was propagated smoothly instead.
    /// </summary>
    bool Rasterize(
        in IrSeekerSpec spec,
        in Gen4IirState prior,
        ReadOnlySpan<RadiantPrimitive> primitives,
        ReadOnlySpan<DircmBeam> dircmBeams,
        in OpticalEnvironment environment,
        Vec3d sensorPositionM,
        Vec3d sensorVelocityMps,
        Quatd sensorBodyToWorld,
        double simTimeS,
        double dt,
        bool digitalHybridGnc,
        bool imuInsActive,
        Span<float> frameOutput,
        out Gen4IirState nextState,
        out Gen4IirDiagnostics diagnostics);

    /// <summary>Copies the most recently rasterized 64x64 radiance frame (W/m^2 per pixel) into <paramref name="destination"/>.</summary>
    int CopyLastFrameTo(Span<float> destination);
}
