using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Zero-spooky-action cross-domain sensor cueing. Converts an own-ship
/// <see cref="Track3D"/> or isolated <see cref="BearingTrack"/> (state and covariance only)
/// into an <see cref="ApertureScheduler"/> <see cref="DwellRequest"/> whose angular basket
/// and range gate describe the physical uncertainty volume. Ground-truth positions are
/// never accepted by any overload.
/// </summary>
public static class CrossDomainCueing
{
    public const double DefaultMinInstrumentedRangeM = 1_000.0;
    public const double DefaultMaxInstrumentedRangeM = 300_000.0;
    public const double BearingCueNominalRangeM = 10_000.0;

    /// <summary>
    /// Cues a radar from a promoted/fused 3D track. A nominal ranged track requests a
    /// narrow R +/- 3 sigma_R gate; a ghost-ambiguous or range-less track requests the full
    /// instrumented range inside the angular basket.
    /// </summary>
    public static DwellRequest BuildDwellRequest(
        in Track3D track,
        Vec3d radarPosM,
        Quatd radarBodyToWorld,
        in ApertureConfig aperture,
        RfRadarMode mode = RfRadarMode.Stt,
        byte priority = 200,
        double desiredRateHz = 0.0,
        EntityHandle target = default,
        double minInstrumentedRangeM = DefaultMinInstrumentedRangeM,
        double maxInstrumentedRangeM = DefaultMaxInstrumentedRangeM)
    {
        ValidateCommon(radarPosM, radarBodyToWorld, in aperture, mode, priority, desiredRateHz, minInstrumentedRangeM, maxInstrumentedRangeM);
        if (!track.Valid || !IsFiniteVec(track.PositionM) || track.TrackId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(track), "Cue source Track3D must be valid with finite position.");
        }

        ValidateCovariance(track.Covariance, nameof(track));
        Vec3d rel = new(track.PositionM.X - radarPosM.X, track.PositionM.Y - radarPosM.Y, track.PositionM.Z - radarPosM.Z);
        double rangeM = Math.Sqrt((rel.X * rel.X) + (rel.Y * rel.Y) + (rel.Z * rel.Z));
        if (!(rangeM > 1e-6))
        {
            throw new ArgumentOutOfRangeException(nameof(track), "Cue target must be separated from the radar.");
        }

        ComputeTangentUncertainty(in track.Covariance, rel, rangeM, out double sigmaPsi, out double sigmaTheta);
        double halfAz = Math.Max(aperture.Antenna.HalfBeamwidthRad, 6.0 * sigmaPsi);
        double halfEl = Math.Max(aperture.Antenna.HalfBeamwidthRad, 6.0 * sigmaTheta);
        halfAz = ClampAzimuthHalfWidth(in aperture, halfAz);
        halfEl = ClampElevationHalfWidth(in aperture, halfEl);

        CueRangeGateM gate;
        if (track.HasValidRange && track.Confidence != TrackConfidence.TentativeGhostAmbiguous)
        {
            Vec3d u = new(rel.X / rangeM, rel.Y / rangeM, rel.Z / rangeM);
            double sigmaRange = Math.Sqrt(ProjectRadial(in track.Covariance, u));
            if (!double.IsFinite(sigmaRange) || sigmaRange < 0.0)
            {
                sigmaRange = 0.0;
            }

            gate = CueRangeGateM.Narrow(rangeM, sigmaRange);
        }
        else
        {
            gate = CueRangeGateM.Full(minInstrumentedRangeM, maxInstrumentedRangeM);
        }

        return new DwellRequest
        {
            Target = target,
            TargetPosM = track.PositionM,
            RequestedMode = mode,
            Priority = priority,
            DesiredRateHz = desiredRateHz,
            IsActiveTerminalSeeker = false,
            AzimuthHalfWidthRad = halfAz,
            ElevationHalfWidthRad = halfEl,
            MinRangeM = gate.MinRangeM,
            MaxRangeM = gate.MaxRangeM,
            FullInstrumentedRange = gate.FullInstrumentedRange,
            RangeGate = gate,
        };
    }

    /// <summary>
    /// Cues a radar from an isolated bearing-only track. A 2D IRST track produces a tight
    /// azimuth/elevation basket; a 1D RWR/ESM strobe produces a wide azimuth basket with
    /// the full radar elevation coverage. Unpromoted tracks always request full range.
    /// </summary>
    public static DwellRequest BuildDwellRequest(
        in BearingTrack track,
        Vec3d radarPosM,
        Quatd radarBodyToWorld,
        in ApertureConfig aperture,
        RfRadarMode mode = RfRadarMode.Stt,
        byte priority = 200,
        double desiredRateHz = 0.0,
        EntityHandle target = default,
        double minInstrumentedRangeM = DefaultMinInstrumentedRangeM,
        double maxInstrumentedRangeM = DefaultMaxInstrumentedRangeM)
    {
        ValidateCommon(radarPosM, radarBodyToWorld, in aperture, mode, priority, desiredRateHz, minInstrumentedRangeM, maxInstrumentedRangeM);
        if (track.TrackId == 0 || track.State == TrackLifecycleState.Dropped ||
            !double.IsFinite(track.PsiRad) || !double.IsFinite(track.ThetaRad) ||
            !double.IsFinite(track.LastUpdateTimeS) || track.LastUpdateTimeS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(track), "Cue source BearingTrack must be active with finite angular state.");
        }

        for (int k = 0; k < 16; k++)
        {
            if (!double.IsFinite(track.Covariance[k]))
            {
                throw new ArgumentOutOfRangeException(nameof(track), "BearingTrack covariance must be finite.");
            }
        }

        bool hasElevation = (track.MeasurementMask & MeasurementMask.Elevation) != 0;
        double azVar = track.Covariance[0];
        double elVar = hasElevation ? track.Covariance[(1 * 4) + 1] : 0.0;
        if (azVar < 0.0 || elVar < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(track), "BearingTrack angular variance must be nonnegative.");
        }

        double psi = track.PsiRad;
        double theta = hasElevation ? track.ThetaRad : 0.0;
        double cosTheta = Math.Cos(theta);
        double sinTheta = Math.Sin(theta);
        double cosPsi = Math.Cos(psi);
        double sinPsi = Math.Sin(psi);
        Vec3d losWorld = new(cosTheta * cosPsi, cosTheta * sinPsi, sinTheta);
        double nominalRangeM = track.HasValidRange && double.IsFinite(track.RangeM) && track.RangeM > 0.0
            ? track.RangeM
            : BearingCueNominalRangeM;
        Vec3d targetPosM = new(
            radarPosM.X + (losWorld.X * nominalRangeM),
            radarPosM.Y + (losWorld.Y * nominalRangeM),
            radarPosM.Z + (losWorld.Z * nominalRangeM));

        double halfAz = Math.Max(aperture.Antenna.HalfBeamwidthRad, 6.0 * Math.Sqrt(azVar));
        double halfEl;
        if (!hasElevation)
        {
            // 1D azimuth strobe: elevation is unobservable. Command the radar's full
            // elevation coverage (at least one 3 dB beam half-angle) as a bar search.
            halfEl = Math.Max(aperture.Antenna.HalfBeamwidthRad, aperture.ElevationHalfWidthRad > 0.0 ? aperture.ElevationHalfWidthRad : Math.PI * 0.5);
        }
        else
        {
            halfEl = Math.Max(aperture.Antenna.HalfBeamwidthRad, 6.0 * Math.Sqrt(elVar));
        }

        halfAz = ClampAzimuthHalfWidth(in aperture, halfAz);
        halfEl = ClampElevationHalfWidth(in aperture, halfEl);

        CueRangeGateM gate;
        if (track.HasValidRange && track.Confidence != TrackConfidence.TentativeGhostAmbiguous)
        {
            double sigmaRange = double.IsFinite(track.RangeSigmaM) && track.RangeSigmaM >= 0.0 ? track.RangeSigmaM : 0.0;
            gate = CueRangeGateM.Narrow(track.RangeM, sigmaRange);
        }
        else
        {
            gate = CueRangeGateM.Full(minInstrumentedRangeM, maxInstrumentedRangeM);
        }

        return new DwellRequest
        {
            Target = target,
            TargetPosM = targetPosM,
            RequestedMode = mode,
            Priority = priority,
            DesiredRateHz = desiredRateHz,
            IsActiveTerminalSeeker = false,
            AzimuthHalfWidthRad = halfAz,
            ElevationHalfWidthRad = halfEl,
            MinRangeM = gate.MinRangeM,
            MaxRangeM = gate.MaxRangeM,
            FullInstrumentedRange = gate.FullInstrumentedRange,
            RangeGate = gate,
        };
    }

    /// <summary>
    /// Converts an own-ship radar <see cref="TrackSlot"/> to the public <see cref="Track3D"/>
    /// snapshot and builds its cue basket. Ghost-ambiguous tracks request full range; they
    /// are only eligible for active radar verification.
    /// </summary>
    public static DwellRequest BuildDwellRequest(
        in TrackSlot track,
        in TrackerConfig config,
        double timestampS,
        Vec3d radarPosM,
        Quatd radarBodyToWorld,
        in ApertureConfig aperture,
        RfRadarMode mode = RfRadarMode.Stt,
        byte priority = 200,
        double desiredRateHz = 0.0,
        EntityHandle target = default,
        double minInstrumentedRangeM = DefaultMinInstrumentedRangeM,
        double maxInstrumentedRangeM = DefaultMaxInstrumentedRangeM)
    {
        Track3D snapshot = TrackerAndFusion.QueryTrack3D(in track, in config, timestampS, 0u);
        return BuildDwellRequest(in snapshot, radarPosM, radarBodyToWorld, in aperture, mode, priority, desiredRateHz, target,
            minInstrumentedRangeM, maxInstrumentedRangeM);
    }

    private static void ValidateCommon(
        Vec3d radarPosM,
        Quatd radarBodyToWorld,
        in ApertureConfig aperture,
        RfRadarMode mode,
        byte priority,
        double desiredRateHz,
        double minRangeM,
        double maxRangeM)
    {
        _ = priority;
        if (!IsFiniteVec(radarPosM))
        {
            throw new ArgumentOutOfRangeException(nameof(radarPosM));
        }

        if (!double.IsFinite(radarBodyToWorld.X) || !double.IsFinite(radarBodyToWorld.Y) ||
            !double.IsFinite(radarBodyToWorld.Z) || !double.IsFinite(radarBodyToWorld.W))
        {
            throw new ArgumentOutOfRangeException(nameof(radarBodyToWorld), "Radar attitude must be a finite unit quaternion.");
        }

        double normSq = (radarBodyToWorld.X * radarBodyToWorld.X) + (radarBodyToWorld.Y * radarBodyToWorld.Y) +
                        (radarBodyToWorld.Z * radarBodyToWorld.Z) + (radarBodyToWorld.W * radarBodyToWorld.W);
        if (Math.Abs(normSq - 1.0) > 1e-6)
        {
            throw new ArgumentOutOfRangeException(nameof(radarBodyToWorld), "Radar attitude must be a finite unit quaternion.");
        }

        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        if (!double.IsFinite(desiredRateHz) || desiredRateHz < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(desiredRateHz), "Desired rate must be finite and nonnegative.");
        }

        if (!double.IsFinite(minRangeM) || minRangeM < 0.0 || !double.IsFinite(maxRangeM) || maxRangeM <= 0.0 || maxRangeM < minRangeM)
        {
            throw new ArgumentOutOfRangeException(nameof(minRangeM), "Instrumented range bounds must be finite, nonnegative and ordered.");
        }

        if (!double.IsFinite(aperture.Antenna.HalfBeamwidthRad) || aperture.Antenna.HalfBeamwidthRad <= 0.0 ||
            !double.IsFinite(aperture.AzimuthHalfWidthRad) || aperture.AzimuthHalfWidthRad < 0.0 ||
            !double.IsFinite(aperture.ElevationHalfWidthRad) || aperture.ElevationHalfWidthRad < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(aperture), "Aperture beamwidth and field-of-regard bounds must be finite.");
        }
    }

    private static double ClampAzimuthHalfWidth(in ApertureConfig aperture, double halfWidthRad)
    {
        double limit = aperture.AzimuthHalfWidthRad > 0.0 ? aperture.AzimuthHalfWidthRad : Math.PI;
        double minimum = Math.Min(aperture.Antenna.HalfBeamwidthRad, limit);
        return Math.Clamp(halfWidthRad, minimum, limit);
    }

    private static double ClampElevationHalfWidth(in ApertureConfig aperture, double halfWidthRad)
    {
        double limit = aperture.ElevationHalfWidthRad > 0.0 ? aperture.ElevationHalfWidthRad : Math.PI * 0.5;
        double minimum = Math.Min(aperture.Antenna.HalfBeamwidthRad, limit);
        return Math.Clamp(halfWidthRad, minimum, limit);
    }

    private static void ComputeTangentUncertainty(in CovMatrix9 p, Vec3d rel, double rangeM, out double sigmaPsi, out double sigmaTheta)
    {
        double cosEl = Math.Sqrt((rel.X * rel.X) + (rel.Y * rel.Y)) / rangeM;
        double az = Math.Atan2(rel.Y, rel.X);
        double el = Math.Asin(Math.Clamp(rel.Z / rangeM, -1.0, 1.0));
        double sinAz = Math.Sin(az);
        double cosAz = Math.Cos(az);
        double sinEl = Math.Sin(el);
        double cosElExact = Math.Cos(el);
        _ = cosEl;
        Vec3d eAz = new(-sinAz, cosAz, 0.0);
        Vec3d eEl = new(-sinEl * cosAz, -sinEl * sinAz, cosElExact);
        double rho = Math.Max(1e-6, rangeM * Math.Abs(cosElExact));
        Vec3d hPsi = new(eAz.X / rho, eAz.Y / rho, eAz.Z / rho);
        Vec3d hTheta = new(eEl.X / rangeM, eEl.Y / rangeM, eEl.Z / rangeM);
        double azVar = Quadratic3(in p, hPsi);
        double elVar = Quadratic3(in p, hTheta);
        sigmaPsi = Math.Sqrt(Math.Max(0.0, azVar));
        sigmaTheta = Math.Sqrt(Math.Max(0.0, elVar));
    }

    private static double ProjectRadial(in CovMatrix9 p, Vec3d u) => Quadratic3(in p, u);

    private static double Quadratic3(in CovMatrix9 p, Vec3d v)
    {
        double sum = 0.0;
        for (int r = 0; r < 3; r++)
        {
            double vr = r == 0 ? v.X : (r == 1 ? v.Y : v.Z);
            for (int c = 0; c < 3; c++)
            {
                double vc = c == 0 ? v.X : (c == 1 ? v.Y : v.Z);
                sum += vr * p[(r * 9) + c] * vc;
            }
        }

        return sum;
    }

    private static void ValidateCovariance(in CovMatrix9 p, string name)
    {
        for (int k = 0; k < 81; k++)
        {
            if (!double.IsFinite(p[k]))
            {
                throw new ArgumentOutOfRangeException(name, "Track covariance must be finite.");
            }
        }
    }

    private static bool IsFiniteVec(Vec3d v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
}
