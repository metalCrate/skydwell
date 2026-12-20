using System;
using System.IO;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Gen 4 imaging-infrared seeker entry point. It owns the common <see cref="IrSeekerState"/>
/// mapping, deterministic state hashing/validation and calls the portable
/// <see cref="IIirRasterizer"/> (default <see cref="CpuIirRasterizer"/>) for the 64x64 pipeline.
/// </summary>
public static class Gen4IirKernel
{
    public const int FrameWidth = CpuIirRasterizer.N;
    public const int FrameHeight = CpuIirRasterizer.N;

    public static Gen4IirState InitializeState(in IrSeekerSpec spec, ulong noiseSeed = 0, int cadencePhaseTicks = 0)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.Kind != IrSeekerKind.Gen4Iir)
        {
            throw new ArgumentException("Gen4IirKernel requires IrSeekerKind.Gen4Iir.", nameof(spec));
        }

        spec.Validate();
        if (cadencePhaseTicks < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cadencePhaseTicks), "Cadence phase offset must be nonnegative.");
        }

        return new Gen4IirState
        {
            Initialized = true,
            Phase = IrSeekerPhase.Searching,
            Mode = IrSeekerMode.ImagingFpa,
            GimbalDirBody = new Vec3d(1.0, 0.0, 0.0),
            NoiseSeed = noiseSeed,
            CadenceTicksRemaining = cadencePhaseTicks,
            CadencePhaseOffsetTicks = cadencePhaseTicks,
            TargetTrackIndex = -1,
            PublishedClosingSource = ClosingSpeedSource.NominalConstant,
        };
    }

    public static bool Evaluate(
        in IrSeekerSpec spec,
        in IrSeekerState prior,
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
        ulong noiseSeed,
        int cadencePhaseTicks,
        IIirRasterizer? rasterizer,
        out IrSeekerState next,
        out OrdnanceTrackEstimate estimate,
        out IrSeekerDiagnostics diagnostics)
    {
        if (spec.Kind != IrSeekerKind.Gen4Iir)
        {
            throw new ArgumentException("Gen4IirKernel requires IrSeekerKind.Gen4Iir.", nameof(spec));
        }

        Gen4IirState priorIir = prior.Iir.Initialized && prior.Mode == IrSeekerMode.ImagingFpa
            ? prior.Iir
            : InitializeState(in spec, noiseSeed, cadencePhaseTicks);
        IIirRasterizer backend = rasterizer ?? CpuIirRasterizer.Shared;
        bool frameUpdated = backend.Rasterize(
            in spec,
            in priorIir,
            primitives,
            dircmBeams,
            in environment,
            sensorPositionM,
            sensorVelocityMps,
            sensorBodyToWorld,
            simTimeS,
            dt,
            digitalHybridGnc,
            imuInsActive,
            Span<float>.Empty,
            out Gen4IirState nextIir,
            out Gen4IirDiagnostics gd);

        bool tone = nextIir.Phase is IrSeekerPhase.Locked or IrSeekerPhase.Coasting &&
            !IsZero(nextIir.LosDirWorld);
        if (tone)
        {
            estimate = OrdnanceTrackEstimate.FromAngleRate(
                nextIir.LosDirWorld,
                nextIir.LosRateWorldRadps,
                nextIir.PublishedClosingSpeedMps,
                nextIir.PublishedClosingSource,
                nextIir.OpticalTgoValid && nextIir.PublishedClosingSource == ClosingSpeedSource.InsOrOpticalExpansion
                    ? nextIir.OpticalTgoS
                    : 0.0);
        }
        else
        {
            estimate = default;
        }

        double coastRemaining = nextIir.Phase == IrSeekerPhase.Coasting
            ? Math.Max(0.0, CpuIirRasterizer.MaxInertialCoastS - nextIir.CoastElapsedS)
            : 0.0;
        next = new IrSeekerState
        {
            Phase = nextIir.Phase,
            Mode = IrSeekerMode.ImagingFpa,
            GimbalDirBody = nextIir.GimbalDirBody,
            LosDirWorld = nextIir.LosDirWorld,
            LosRateWorldRadps = nextIir.LosRateWorldRadps,
            TrackCentroidDirBody = nextIir.TrackCentroidDirBody,
            LastCentroidErrorRd = nextIir.LastCentroidErrorRd,
            CoastRateMemoryWorldRadps = default,
            CoastAnchorLosDirWorld = default,
            CoolantRemainingS = 0.0,
            CoolantExhausted = false,
            CoastRemainingS = coastRemaining,
            CoastElapsedS = nextIir.CoastElapsedS,
            PostCoastHoldS = 0.0,
            TrackIrradianceWm2 = nextIir.LastFluxMagnitude,
            TrackInstantIrradianceWm2 = nextIir.LastFluxMagnitude,
            TrackSnr = nextIir.TrackSnr,
            LockTimeS = nextIir.LockTimeS,
            SimTimeS = nextIir.SimTimeS,
            LastDtS = nextIir.LastDtS,
            TickCount = nextIir.TickCount,
            CoastTriggerCount = nextIir.CoastTriggerCount,
            Iir = nextIir,
        };

        diagnostics = new IrSeekerDiagnostics
        {
            Mode = IrSeekerMode.ImagingFpa,
            Tone = tone,
            Snr = nextIir.TrackSnr,
            MwirIrradianceWm2 = nextIir.LastFluxMagnitude,
            SwirIrradianceWm2 = nextIir.ResolvedRegime && nextIir.LastSpectralRatio > 0.0 && nextIir.LastFluxMagnitude > 0.0
                ? nextIir.LastFluxMagnitude / nextIir.LastSpectralRatio
                : 0.0,
            NearUvContrastWm2 = 0.0,
            Ratio = nextIir.LastSpectralRatio,
            SunExcluded = false,
            IrccmCoasting = nextIir.Phase == IrSeekerPhase.Coasting,
            CoastRemainingS = coastRemaining,
            EffectiveNei = spec.NoiseEquivalentIrradianceWm2,
            JamIrradianceWm2 = 0.0,
            PrimitivesInField = primitives.Length,
            TrackedIrradianceWm2 = nextIir.LastFluxMagnitude,
            LampPullIrradianceWm2 = 0.0,
            Dazzled = gd.SaturationBreak,
            IrccmBrightnessJump = false,
            IrccmCentroidJump = false,
            CentroidJumpRad = 0.0,
            SpectralRejectedPrimitives = 0,
            CoastTriggerCount = nextIir.CoastTriggerCount,
            GimbalAtLimit = gd.GimbalAtLimit,
            SlewSaturated = gd.SlewSaturated,
            FrameUpdated = frameUpdated,
            SaturationFraction = gd.SaturationFraction,
            SaturationBreak = gd.SaturationBreak,
            Ncc = gd.Ncc,
            NccEvaluated = gd.NccEvaluated,
            NccBreak = gd.NccBreak,
            AgcGainLin = gd.AgcGainLin,
            AgcActive = gd.AgcActive,
            FramePeakFluxWm2 = gd.FramePeakFluxWm2,
            OpticalAngularDiameterRad = gd.AngularDiameterRad,
            OpticalDiameterPx = spec.IfovRad > 0.0 ? gd.AngularDiameterRad / spec.IfovRad : 0.0,
            OpticalExpansionRateRadps = gd.ExpansionRateRadps,
            OpticalTgoS = gd.OpticalTgoS,
            OpticalTgoValid = gd.OpticalTgoValid,
            ResolvedRegime = gd.ResolvedRegime,
            CclBlobCount = gd.CclBlobCount,
            InertialCoasting = gd.InertialCoasting,
            GimbalSlavingActive = gd.GimbalSlavingActive,
            InertialCoastBySaturation = gd.CoastBySaturation,
            InertialCoastByNcc = gd.CoastByNcc,
            BreakLockCount = gd.BreakLockCount,
            IirFrameCount = nextIir.FrameCount,
            TargetCentroidU = gd.TargetCentroidU,
            TargetCentroidV = gd.TargetCentroidV,
            SpectralRatio = gd.SpectralRatio,
            BackgroundRayCount = gd.BackgroundRayCount,
            ClusterPathQueryCount = gd.ClusterPathQueryCount,
            VeilingGlarePeakWm2 = gd.VeilingGlarePeakWm2,
            SunGlarePeakWm2 = gd.SunGlarePeakWm2,
            ClosingSpeedMps = gd.ClosingSpeedMps,
            ClosingSpeedSource = gd.ClosingSpeedSource,
            FrameMedianWm2 = gd.FrameMedianWm2,
            FrameMadSigmaWm2 = gd.FrameMadSigmaWm2,
            MaxBlobSnr = gd.MaxBlobSnr,
            MaxBlobMagnitudeWm2 = gd.MaxBlobMagnitudeWm2,
            MaxBlobAreaPx = gd.MaxBlobAreaPx,
            MaxBlobPeakWm2 = gd.MaxBlobPeakWm2,
            ThresholdLevelWm2 = gd.ThresholdLevelWm2,
        };

#if SIM_INVARIANTS
        IrSeekerKernel.ValidateState(in next, in spec);
#endif
        return tone;
    }

    /// <summary>Writes every mutable Gen 4 IIR state field in a fixed deterministic order.</summary>
    public static void WriteStateHash(in Gen4IirState state, BinaryWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.Write(state.Initialized);
        writer.Write((byte)state.Phase);
        writer.Write((byte)state.Mode);
        WriteVector(writer, state.GimbalDirBody);
        WriteVector(writer, state.LosDirWorld);
        WriteVector(writer, state.LosRateWorldRadps);
        WriteVector(writer, state.TrackCentroidDirBody);
        WriteVector(writer, state.LastCentroidErrorRd);
        writer.Write(state.TrackSnr);
        writer.Write(state.TrackFluxWm2);
        writer.Write(state.LockTimeS);
        writer.Write(state.SimTimeS);
        writer.Write(state.LastDtS);
        writer.Write(state.TickCount);
        writer.Write(state.FrameCount);
        writer.Write(state.CoastTriggerCount);
        writer.Write(state.BreakLockCount);

        writer.Write(state.NoiseRngInitialized);
        writer.Write(state.NoiseState0);
        writer.Write(state.NoiseState1);
        writer.Write(state.NoiseSeed);

        writer.Write(state.CadenceTicksRemaining);
        writer.Write(state.CadencePeriodTicks);
        writer.Write(state.CadencePhaseOffsetTicks);
        writer.Write(state.LastFrameTimeS);
        writer.Write(state.FrameDtS);

        writer.Write(state.SaturationFraction);
        writer.Write(state.AgcGain);
        writer.Write(state.FramePeakFluxWm2);
        writer.Write(state.LastNcc);
        writer.Write(state.NccEvaluated);
        writer.Write(state.TemplateValid);
        for (int i = 0; i < IirTemplate9x9.Size; i++)
        {
            writer.Write(state.Template[i]);
        }

        for (int t = 0; t < IirBlobTrackSlots.Length; t++)
        {
            IirBlobTrack track = state.Tracks[t];
            writer.Write(track.Valid);
            writer.Write(track.U);
            writer.Write(track.V);
            writer.Write(track.Du);
            writer.Write(track.Dv);
            writer.Write(track.AreaPx);
            writer.Write(track.Flux);
            writer.Write(track.PeakFlux);
            writer.Write(track.Compactness);
            writer.Write(track.SpectralRatio);
            writer.Write(track.SpectralRatioValid);
            writer.Write(track.AgeFrames);
            writer.Write(track.MissedFrames);
        }

        writer.Write(state.TargetTrackIndex);
        writer.Write(state.HasPixelReference);
        writer.Write(state.LastCentroidU);
        writer.Write(state.LastCentroidV);
        writer.Write(state.PixelVelU);
        writer.Write(state.PixelVelV);
        writer.Write(state.LastCentroidErrorPx);
        writer.Write(state.LastDiameterPx);
        writer.Write(state.ResolvedRegime);

        writer.Write(state.LastThetaRad);
        writer.Write(state.ThetaFilteredRad);
        writer.Write(state.ThetaRateFilteredRadps);
        writer.Write(state.ThetaFilterInitialized);
        writer.Write(state.OpticalTgoS);
        writer.Write(state.OpticalTgoValid);

        writer.Write(state.InertialCoastActive);
        writer.Write(state.CoastBySaturation);
        writer.Write(state.CoastByNcc);
        writer.Write(state.CoastElapsedS);
        writer.Write(state.CoastStartTimeS);
        writer.Write(state.CoastClearFrames);
        writer.Write(state.BlobMissFrames);
        writer.Write(state.TentativeValid);
        writer.Write(state.TentativeU);
        writer.Write(state.TentativeV);
        writer.Write(state.TentativeHits);
        writer.Write(state.GimbalSlavingActive);
        writer.Write(state.GimbalAtLimit);
        writer.Write(state.SlewSaturated);

        writer.Write(state.HasSpectralReference);
        writer.Write(state.SpectralReferenceRatio);
        writer.Write(state.LastFluxMagnitude);
        writer.Write(state.LastSpectralRatio);
        writer.Write(state.PublishedClosingSpeedMps);
        writer.Write((byte)state.PublishedClosingSource);
    }

    /// <summary>Validates Gen 4 IIR state consistency and finite-only masked fields.</summary>
    public static void ValidateState(in IrSeekerState state, in IrSeekerSpec spec)
    {
        if (spec is null)
        {
            throw new InvalidOperationException("IR seeker spec is null.");
        }

        if (spec.Kind != IrSeekerKind.Gen4Iir)
        {
            throw new InvalidOperationException("Gen 4 IIR state requires a Gen4Iir spec.");
        }

        Gen4IirState s = state.Iir;
        if (!s.Initialized)
        {
            throw new InvalidOperationException("Gen 4 IIR state is not initialized.");
        }

        if (s.Phase is not (IrSeekerPhase.Searching or IrSeekerPhase.Locked or IrSeekerPhase.Coasting or IrSeekerPhase.Lost))
        {
            throw new InvalidOperationException("Gen 4 IIR state has an undefined phase.");
        }

        if (s.Mode != IrSeekerMode.ImagingFpa || state.Mode != IrSeekerMode.ImagingFpa)
        {
            throw new InvalidOperationException("Gen 4 IIR state must be in ImagingFpa mode.");
        }

        double expectedCoastRemaining = s.Phase == IrSeekerPhase.Coasting ? Math.Max(0.0, CpuIirRasterizer.MaxInertialCoastS - s.CoastElapsedS) : 0.0;
        if (s.TickCount != state.TickCount || s.LockTimeS != state.LockTimeS || s.TrackSnr != state.TrackSnr ||
            s.CoastTriggerCount != state.CoastTriggerCount || s.SimTimeS != state.SimTimeS || s.LastDtS != state.LastDtS ||
            s.Phase != state.Phase || !SameVec(s.GimbalDirBody, state.GimbalDirBody) || !SameVec(s.LosDirWorld, state.LosDirWorld) ||
            !SameVec(s.LosRateWorldRadps, state.LosRateWorldRadps) || !SameVec(s.TrackCentroidDirBody, state.TrackCentroidDirBody) ||
            !SameVec(s.LastCentroidErrorRd, state.LastCentroidErrorRd) || s.CoastElapsedS != state.CoastElapsedS ||
            state.CoastRemainingS != expectedCoastRemaining || state.TrackIrradianceWm2 != s.LastFluxMagnitude ||
            state.TrackInstantIrradianceWm2 != s.LastFluxMagnitude || !IsZero(state.CoastRateMemoryWorldRadps) ||
            !IsZero(state.CoastAnchorLosDirWorld) || state.PostCoastHoldS != 0.0)
        {
            throw new InvalidOperationException("Gen 4 IIR common state mirror disagrees with its extension state.");
        }

        if (!IsFinite(s.GimbalDirBody) || Math.Abs(NormSq(s.GimbalDirBody) - 1.0) > 1e-6)
        {
            throw new InvalidOperationException("Gen 4 IIR gimbal direction must be a finite unit vector.");
        }

        if (AngleFromBoresight(s.GimbalDirBody) > spec.GimbalLimitRad + 1e-6)
        {
            throw new InvalidOperationException("Gen 4 IIR gimbal direction exceeds its mechanical limit.");
        }

        if (!IsFinite(s.LosDirWorld) || !IsFinite(s.LosRateWorldRadps) || !IsFinite(s.TrackCentroidDirBody) ||
            !IsFinite(s.LastCentroidErrorRd) || !double.IsFinite(s.TrackSnr) || !double.IsFinite(s.TrackFluxWm2) ||
            !double.IsFinite(s.LockTimeS) || !double.IsFinite(s.SimTimeS) || !double.IsFinite(s.LastDtS) ||
            !double.IsFinite(s.LastFrameTimeS) || !double.IsFinite(s.FrameDtS) || !double.IsFinite(s.SaturationFraction) ||
            !double.IsFinite(s.AgcGain) || !double.IsFinite(s.FramePeakFluxWm2) || !double.IsFinite(s.LastNcc) ||
            !double.IsFinite(s.LastCentroidU) || !double.IsFinite(s.LastCentroidV) || !double.IsFinite(s.PixelVelU) ||
            !double.IsFinite(s.PixelVelV) || !double.IsFinite(s.LastCentroidErrorPx) || !double.IsFinite(s.LastDiameterPx) ||
            !double.IsFinite(s.LastThetaRad) || !double.IsFinite(s.ThetaFilteredRad) || !double.IsFinite(s.ThetaRateFilteredRadps) ||
            !double.IsFinite(s.OpticalTgoS) || !double.IsFinite(s.CoastElapsedS) || !double.IsFinite(s.CoastStartTimeS) ||
            !double.IsFinite(s.SpectralReferenceRatio) || !double.IsFinite(s.LastFluxMagnitude) || !double.IsFinite(s.LastSpectralRatio) ||
            !double.IsFinite(s.PublishedClosingSpeedMps))
        {
            throw new InvalidOperationException("Gen 4 IIR state contains a non-finite scalar.");
        }

        if (s.TrackSnr < 0.0 || s.LockTimeS < 0.0 || s.SimTimeS < 0.0 || s.LastDtS < 0.0 || s.FrameDtS < 0.0 ||
            s.SaturationFraction < 0.0 || s.SaturationFraction > 1.0 || s.AgcGain < 0.0 || s.AgcGain > 1.0 ||
            s.FramePeakFluxWm2 < 0.0 || s.LastNcc < -1.0 || s.LastNcc > 1.0 || s.LastDiameterPx < 0.0 ||
            s.ThetaFilteredRad < 0.0 || s.OpticalTgoS < 0.0 || s.CoastElapsedS < 0.0 || s.CadenceTicksRemaining < 0 ||
            s.CadencePeriodTicks < 0 || s.CadencePhaseOffsetTicks < 0 || s.TargetTrackIndex < -1 || s.TargetTrackIndex >= IirBlobTrackSlots.Length ||
            s.PublishedClosingSpeedMps < 0.0 || s.BlobMissFrames > 3 || s.TentativeHits > 3 ||
            (s.TentativeValid && (!float.IsFinite(s.TentativeU) || !float.IsFinite(s.TentativeV))) ||
            (!s.TentativeValid && (s.TentativeHits != 0 || s.TentativeU != 0f || s.TentativeV != 0f)))
        {
            throw new InvalidOperationException("Gen 4 IIR state contains an out-of-domain scalar or counter.");
        }

        if (s.InertialCoastActive != (s.Phase == IrSeekerPhase.Coasting))
        {
            throw new InvalidOperationException("Gen 4 IIR inertial coast flag disagrees with phase.");
        }

        if (s.Phase is IrSeekerPhase.Locked or IrSeekerPhase.Coasting)
        {
            if (IsZero(s.LosDirWorld) || Math.Abs(NormSq(s.LosDirWorld) - 1.0) > 1e-6)
            {
                throw new InvalidOperationException("Tracked Gen 4 IIR state requires a unit LOS direction.");
            }
        }
        else if (!IsZero(s.LosDirWorld) || !IsZero(s.LosRateWorldRadps))
        {
            throw new InvalidOperationException("Untracked Gen 4 IIR state must carry zero LOS and LOS rate.");
        }

        if (s.Phase == IrSeekerPhase.Coasting && s.CoastTriggerCount == 0)
        {
            throw new InvalidOperationException("Gen 4 IIR coasting state requires a nonzero coast-trigger counter.");
        }

        if (s.HasPixelReference && (s.LastCentroidU < -0.5 || s.LastCentroidU > FrameWidth - 0.5 || s.LastCentroidV < -0.5 || s.LastCentroidV > FrameHeight - 0.5))
        {
            throw new InvalidOperationException("Gen 4 IIR pixel reference lies outside the 64x64 FPA.");
        }

        if (s.TemplateValid)
        {
            double norm = 0.0;
            bool finite = true;
            for (int i = 0; i < IirTemplate9x9.Size; i++)
            {
                float v = s.Template[i];
                if (!float.IsFinite(v))
                {
                    finite = false;
                }

                norm += v * v;
            }

            if (!finite || Math.Abs(norm - 1.0) > 1e-3)
            {
                throw new InvalidOperationException("Gen 4 IIR correlation template is not a finite unit vector.");
            }
        }

        for (int t = 0; t < IirBlobTrackSlots.Length; t++)
        {
            IirBlobTrack track = s.Tracks[t];
            if (!track.Valid)
            {
                continue;
            }

            if (!float.IsFinite(track.U) || !float.IsFinite(track.V) || !float.IsFinite(track.Du) || !float.IsFinite(track.Dv) ||
                !float.IsFinite(track.AreaPx) || !float.IsFinite(track.Flux) || !float.IsFinite(track.PeakFlux) ||
                !float.IsFinite(track.Compactness) || !float.IsFinite(track.SpectralRatio) ||
                track.AreaPx < 0f || track.AgeFrames == 0)
            {
                throw new InvalidOperationException("Gen 4 IIR point track slot contains invalid data.");
            }
        }

        if (!s.OpticalTgoValid && s.OpticalTgoS != 0.0)
        {
            throw new InvalidOperationException("Masked Gen 4 IIR optical t_go must be exactly zero.");
        }

        if (s.OpticalTgoValid && (!(s.OpticalTgoS >= CpuIirRasterizer.MinTgoS && s.OpticalTgoS <= CpuIirRasterizer.MaxTgoS)))
        {
            throw new InvalidOperationException("Gen 4 IIR optical t_go lies outside its valid clamp bounds.");
        }

        if (s.PublishedClosingSource is not (ClosingSpeedSource.NominalConstant or ClosingSpeedSource.InsOrOpticalExpansion))
        {
            throw new InvalidOperationException("Gen 4 IIR published an unsupported closing-speed source.");
        }

        if (s.PublishedClosingSource == ClosingSpeedSource.InsOrOpticalExpansion &&
            !s.OpticalTgoValid)
        {
            throw new InvalidOperationException("Optical-expansion provenance requires a valid t_go and nonnegative INS closing speed.");
        }

        if (s.PublishedClosingSource == ClosingSpeedSource.NominalConstant && s.PublishedClosingSpeedMps != 0.0)
        {
            throw new InvalidOperationException("NominalConstant Gen 4 closure must carry zero measured closing speed.");
        }
    }

    private static void WriteVector(BinaryWriter writer, Vec3d value)
    {
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
    }

    private static bool IsFinite(Vec3d v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static double NormSq(Vec3d v) => (v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z);

    private static bool IsZero(Vec3d v) => NormSq(v) < 1e-24;

    private static bool SameVec(Vec3d a, Vec3d b) => a.X == b.X && a.Y == b.Y && a.Z == b.Z;

    private static double AngleFromBoresight(Vec3d v)
    {
        double c = Math.Clamp(v.X, -1.0, 1.0);
        return Math.Acos(c);
    }
}
