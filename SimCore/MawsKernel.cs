using System;
using System.IO;
using System.Runtime.CompilerServices;
using SimCore.Contracts;

namespace SimCore;

public enum MawsKind : byte
{
    UvcSolarBlind = 1,
    IrStaring = 2,
}

/// <summary>
/// Authored Missile Approach Warning System (MAWS) specification.
/// Strictly blind: consumes only RadiantPrimitive spans and OpticalEnvironment.
/// </summary>
public sealed class MawsSpec
{
    public const int MaxSlots = 8;
    public const double DefaultUvcDetectionThresholdWm2 = 1.8e-8;
    public const double DefaultIrDetectionThresholdWm2 = 3.5e-7;

    public MawsKind Kind { get; init; } = MawsKind.UvcSolarBlind;

    /// <summary>Active threat table capacity (4..8 slots).</summary>
    public int MaxThreatSlots { get; init; } = 6;

    /// <summary>Body-frame FRD elevation minimum in radians (positive up; creates nadir blind cone).</summary>
    public double ElevationMinRad { get; init; } = -Math.PI / 4.0;

    /// <summary>Body-frame FRD elevation maximum in radians (positive up; creates zenith blind cone).</summary>
    public double ElevationMaxRad { get; init; } = Math.PI / 4.0;

    /// <summary>
    /// Body-frame FRD azimuth minimum in radians (atan2(Y, X), positive right). Defaults to
    /// -pi (full 360-degree azimuth coverage) so legacy YAML/binary packs remain valid.
    /// </summary>
    public double AzimuthMinRad { get; init; } = -Math.PI;

    /// <summary>
    /// Body-frame FRD azimuth maximum in radians. Defaults to +pi (full 360-degree azimuth
    /// coverage); tighter bounds model aperture/airframe blind sectors.
    /// </summary>
    public double AzimuthMaxRad { get; init; } = Math.PI;

    /// <summary>
    /// Override minimum in-band irradiance / contrast (W/m^2) for UV-C or IR detection.
    /// Zero selects the calibrated kind-specific default: <see cref="DefaultUvcDetectionThresholdWm2"/>
    /// for <see cref="MawsKind.UvcSolarBlind"/> or <see cref="DefaultIrDetectionThresholdWm2"/> for
    /// <see cref="MawsKind.IrStaring"/>.
    /// </summary>
    public double DetectionThresholdWm2 { get; init; }

    /// <summary>Look-down background clutter factor applied to IrStaring detections against non-sky backgrounds.</summary>
    public double LookDownClutterFactor { get; init; } = 0.45;

    /// <summary>CBII angular cross-rate limit |theta_dot| (rad/s) for IrStaring.</summary>
    public double CbiiMaxLosRateRadps { get; init; } = 0.015;

    /// <summary>CBII minimum relative irradiance growth rate E_dot / E (1/s) for IrStaring.</summary>
    public double CbiiMinGrowthRatePerS { get; init; } = 0.05;

    /// <summary>K-of-N confirmation hits required for IrStaring CBII (default 3-of-5).</summary>
    public int ConfirmHitsK { get; init; } = 3;

    public int ConfirmWindowN { get; init; } = 5;

    /// <summary>Evaluation period in seconds (0.4 s with 3-of-5 CBII yields 1.2-2.4 s confirmation latency).</summary>
    public double FramePeriodS { get; init; } = 0.4;

    /// <summary>Track coast timeout in seconds when no hit is observed (defaults to >2 missed 0.3 s frames).</summary>
    public double DropTimeoutS { get; init; } = 0.65;

    /// <summary>Angular association gate in radians for matching primitives to existing threat slots.</summary>
    public double AssociationGateRad { get; init; } = 0.08;

    /// <summary>Solar-disk angular exclusion half-angle (radians) for IrStaring to prevent solar disk confirmation.</summary>
    public double SolarExclusionHalfAngleRad { get; init; } = 3.0 * Math.PI / 180.0;

    public void Validate()
    {
        if (Kind != MawsKind.UvcSolarBlind && Kind != MawsKind.IrStaring)
        {
            throw new ArgumentOutOfRangeException(nameof(Kind), Kind, "MAWS kind must be UvcSolarBlind or IrStaring.");
        }

        if (MaxThreatSlots < 4 || MaxThreatSlots > MaxSlots)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxThreatSlots), MaxThreatSlots, "MaxThreatSlots must be in the documented 4-8 slot band.");
        }

        if (!double.IsFinite(ElevationMinRad) || !double.IsFinite(ElevationMaxRad) ||
            ElevationMinRad < -Math.PI * 0.5 || ElevationMaxRad > Math.PI * 0.5 ||
            !(ElevationMinRad < ElevationMaxRad))
        {
            throw new ArgumentOutOfRangeException(nameof(ElevationMinRad), "Invalid MAWS elevation FOR bounds.");
        }

        if (!double.IsFinite(AzimuthMinRad) || !double.IsFinite(AzimuthMaxRad) ||
            AzimuthMinRad < -Math.PI || AzimuthMaxRad > Math.PI || !(AzimuthMinRad < AzimuthMaxRad))
        {
            throw new ArgumentOutOfRangeException(nameof(AzimuthMinRad), "Invalid MAWS azimuth FOR bounds.");
        }

        if (!double.IsFinite(DetectionThresholdWm2) || DetectionThresholdWm2 < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(DetectionThresholdWm2), "DetectionThresholdWm2 must be finite and nonnegative (0 uses the calibrated kind default).");
        }

        if (!double.IsFinite(LookDownClutterFactor) || LookDownClutterFactor < 0.3 - 1e-12 || LookDownClutterFactor > 0.6 + 1e-12)
        {
            throw new ArgumentOutOfRangeException(nameof(LookDownClutterFactor), "LookDownClutterFactor must be in the documented 0.3-0.6 band.");
        }

        if (!double.IsFinite(CbiiMaxLosRateRadps) || CbiiMaxLosRateRadps <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(CbiiMaxLosRateRadps), "CbiiMaxLosRateRadps must be finite and positive.");
        }

        if (!double.IsFinite(CbiiMinGrowthRatePerS) || CbiiMinGrowthRatePerS <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(CbiiMinGrowthRatePerS), "CbiiMinGrowthRatePerS must be finite and positive.");
        }

        if (ConfirmHitsK < 1 || ConfirmWindowN < ConfirmHitsK || ConfirmWindowN > 16)
        {
            throw new ArgumentOutOfRangeException(nameof(ConfirmHitsK), "ConfirmHitsK/N must satisfy 1 <= K <= N <= 16.");
        }

        if (!double.IsFinite(FramePeriodS) || FramePeriodS <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(FramePeriodS), "FramePeriodS must be finite and positive.");
        }

        if (!double.IsFinite(DropTimeoutS) || DropTimeoutS <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(DropTimeoutS), "DropTimeoutS must be finite and positive.");
        }

        if (!double.IsFinite(AssociationGateRad) || AssociationGateRad <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(AssociationGateRad), "AssociationGateRad must be finite and positive.");
        }

        double minSolarRad = 3.0 * Math.PI / 180.0;
        double maxSolarRad = 5.0 * Math.PI / 180.0;
        if (!double.IsFinite(SolarExclusionHalfAngleRad) ||
            SolarExclusionHalfAngleRad < minSolarRad - 1e-12 ||
            SolarExclusionHalfAngleRad > maxSolarRad + 1e-12)
        {
            throw new ArgumentOutOfRangeException(nameof(SolarExclusionHalfAngleRad), "SolarExclusionHalfAngleRad must be in the documented 3-5 degree band.");
        }
    }

    public static double EffectiveDetectionThresholdWm2(MawsSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.DetectionThresholdWm2 > 0.0)
        {
            return spec.DetectionThresholdWm2;
        }

        return spec.Kind == MawsKind.UvcSolarBlind
            ? DefaultUvcDetectionThresholdWm2
            : DefaultIrDetectionThresholdWm2;
    }
}

public struct MawsThreatSlot
{
    public bool Active { get; set; }
    public bool Confirmed { get; set; }
    public uint CueToken { get; set; }
    public Vec3d LosDirWorld { get; set; }
    public double LastIrradianceWm2 { get; set; }
    public double LastUpdateTimeS { get; set; }
    public double FirstSeenTimeS { get; set; }
    public int HitWindowBits { get; set; }
    public int WindowCount { get; set; }
    public SpectralBandMask Passband { get; set; }
}

[InlineArray(MawsSpec.MaxSlots)]
public struct MawsThreatBuffer
{
    private MawsThreatSlot _element0;
}

public struct MawsState
{
    public uint NextCueToken { get; set; }
    public double FrameAccumulatorS { get; set; }
    public MawsThreatBuffer Slots { get; set; }
}

public readonly record struct MawsDiagnostics
{
    public int EvaluatedPrimitives { get; init; }
    public int RejectedFor { get; init; }
    public int RejectedSun { get; init; }
    public int RejectedThreshold { get; init; }
    public int RejectedCbii { get; init; }
    public int ConfirmedCount { get; init; }
    public bool FrameExecuted { get; init; }
}

/// <summary>
/// Blind UV-C solar-blind and IR staring MAWS kernel.
/// Uses Body FRD (+X forward, +Y right, +Z down; positive elevation UP is -Z).
/// Zero entity, faction, flare, or ThermalSourceKind fields cross this boundary.
/// </summary>
public static class MawsKernel
{
    public static MawsState InitializeState() => new() { NextCueToken = 1 };

    public static void Evaluate(
        MawsSpec spec,
        in MawsState prior,
        ReadOnlySpan<RadiantPrimitive> primitives,
        in OpticalEnvironment environment,
        Vec3d sensorPosM,
        Quatd sensorBodyToWorld,
        double simTimeS,
        double dt,
        out MawsState nextState,
        out MawsDiagnostics diagnostics)
    {
        ArgumentNullException.ThrowIfNull(spec);
        spec.Validate();

        ArgumentNullException.ThrowIfNull(environment);

        if (!IsFiniteUnitQuat(sensorBodyToWorld))
        {
            throw new ArgumentOutOfRangeException(nameof(sensorBodyToWorld), "MAWS sensor attitude must be a finite unit quaternion.");
        }

        if (!double.IsFinite(prior.FrameAccumulatorS) || prior.FrameAccumulatorS < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(prior), "MAWS FrameAccumulatorS must be finite and nonnegative.");
        }

        if (!IsFiniteVec3(sensorPosM) || !double.IsFinite(simTimeS) || !double.IsFinite(dt) || dt < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(dt), "MAWS sensor position, simTimeS, and dt must be finite (dt >= 0).");
        }

        nextState = prior;
        if (nextState.NextCueToken == 0)
        {
            nextState.NextCueToken = 1;
        }

        double acc = nextState.FrameAccumulatorS + dt;
        if (acc < spec.FramePeriodS - 1e-12)
        {
            nextState.FrameAccumulatorS = acc;
            int keptConfirmed = 0;
            for (int s = 0; s < spec.MaxThreatSlots; s++)
            {
                if (nextState.Slots[s].Active && nextState.Slots[s].Confirmed)
                {
                    keptConfirmed++;
                }
            }

            diagnostics = new MawsDiagnostics { ConfirmedCount = keptConfirmed, FrameExecuted = false };
            return;
        }

        double remainder = acc - spec.FramePeriodS;
        nextState.FrameAccumulatorS = remainder >= spec.FramePeriodS ? remainder % spec.FramePeriodS : Math.Max(0.0, remainder);

        int evalCount = 0;
        int rejFor = 0;
        int rejSun = 0;
        int rejThresh = 0;
        int rejCbii = 0;
        double thresholdWm2 = MawsSpec.EffectiveDetectionThresholdWm2(spec);

        SpectralBandMask bands = spec.Kind == MawsKind.UvcSolarBlind
            ? SpectralBandMask.Uvc
            : (SpectralBandMask.MwirCont | SpectralBandMask.MwirPlume);

        bool sunActive = false;
        Vec3d sunUnitWorld = default;
        if (spec.Kind == MawsKind.IrStaring &&
            TryNormalize(environment.SunDirectionWorld, out sunUnitWorld) &&
            sunUnitWorld.Z > 0.0)
        {
            double sunTau = OpticalPathIntegrator.ComputeSunTransmittance(SpectralBand.MwirCont, sensorPosM, in environment);
            // Any physically transmitted solar flux (including moderate haze with
            // sunTau ~0.005) must keep the solar-disk exclusion active; a 0.01 floor
            // let a 60 W/m^2 solar-disk primitive into the CBII classifier.
            sunActive = double.IsFinite(sunTau) && sunTau > 0.0;
        }

        // Per-slot best match arrays prevent same-frame multi-primitive slot collisions.
        // slotGate stays fixed at AssociationGateRad so every primitive from one target
        // associates with the same slot; slotBestAngle tracks only the best candidate seen.
        Span<bool> slotMatched = stackalloc bool[MawsSpec.MaxSlots];
        Span<double> slotGate = stackalloc double[MawsSpec.MaxSlots];
        Span<double> slotBestAngle = stackalloc double[MawsSpec.MaxSlots];
        Span<double> slotBestIrr = stackalloc double[MawsSpec.MaxSlots];
        Span<Vec3d> slotBestLos = stackalloc Vec3d[MawsSpec.MaxSlots];
        slotMatched.Clear();
        for (int s = 0; s < MawsSpec.MaxSlots; s++)
        {
            slotGate[s] = spec.AssociationGateRad;
            slotBestAngle[s] = double.PositiveInfinity;
        }

        // Track unmatched detections to populate free slots after all associations finish.
        const int MaxPendingNew = MawsSpec.MaxSlots;
        Span<Vec3d> pendingLos = stackalloc Vec3d[MaxPendingNew];
        Span<double> pendingIrr = stackalloc double[MaxPendingNew];
        int pendingCount = 0;

        Quatd worldToBody = FrameRotation.Inverse(sensorBodyToWorld);

        for (int i = 0; i < primitives.Length; i++)
        {
            RadiantPrimitive prim = primitives[i];
            if (!IsFiniteVec3(prim.PositionM))
            {
                continue;
            }

            double rawIntensity = spec.Kind == MawsKind.UvcSolarBlind
                ? prim.GetIntensityWsr(SpectralBand.Uvc)
                : prim.GetIntensityWsr(SpectralBand.MwirCont) + prim.GetIntensityWsr(SpectralBand.MwirPlume);

            if (!(rawIntensity > 0.0) || !double.IsFinite(rawIntensity))
            {
                continue;
            }

            evalCount++;
            Vec3d toTarget = Sub(prim.PositionM, sensorPosM);
            double rangeM = Norm(toTarget);
            if (!(rangeM > 1.0) || !double.IsFinite(rangeM))
            {
                continue;
            }

            Vec3d losWorld = Scale(toTarget, 1.0 / rangeM);
            Vec3d losBody = FrameRotation.Rotate(worldToBody, losWorld);
            double horiz = Math.Sqrt((losBody.X * losBody.X) + (losBody.Y * losBody.Y));
            // Body FRD: +X forward, +Y right, +Z down => positive elevation UP is -Z.
            double az = Math.Atan2(losBody.Y, losBody.X);
            double el = Math.Atan2(-losBody.Z, horiz);
            if (az < spec.AzimuthMinRad || az > spec.AzimuthMaxRad ||
                el < spec.ElevationMinRad || el > spec.ElevationMaxRad)
            {
                rejFor++;
                continue;
            }

            if (sunActive)
            {
                double sunAngle = Math.Acos(Math.Clamp(Dot(losWorld, sunUnitWorld), -1.0, 1.0));
                if (sunAngle <= spec.SolarExclusionHalfAngleRad)
                {
                    rejSun++;
                    continue;
                }
            }

            OpticalPathResult path = OpticalPathIntegrator.Evaluate(in environment, new OpticalPathRequest
            {
                FromM = sensorPosM,
                ToM = prim.PositionM,
                Bands = bands,
                Target = prim,
            });

            if (path.Occluded)
            {
                continue;
            }

            double irradiance;
            if (spec.Kind == MawsKind.UvcSolarBlind)
            {
                irradiance = (prim.GetIntensityWsr(SpectralBand.Uvc) * path.GetTransmittanceLin(SpectralBand.Uvc)) /
                    (rangeM * rangeM);
            }
            else
            {
                double directMwir = ((prim.GetIntensityWsr(SpectralBand.MwirCont) * path.GetTransmittanceLin(SpectralBand.MwirCont)) +
                    (prim.GetIntensityWsr(SpectralBand.MwirPlume) * path.GetTransmittanceLin(SpectralBand.MwirPlume))) /
                    (rangeM * rangeM);
                double contrastMwir = Math.Abs(
                    path.GetSignedContrastIrradianceWm2(SpectralBand.MwirCont) +
                    path.GetSignedContrastIrradianceWm2(SpectralBand.MwirPlume));
                // Use signed contrast when positive/meaningful (clutter-aware); fall back when
                // tiny point-source pixel area under-represents intensity against cold sky.
                bool isLookDown = path.Background is BackgroundKind.Terrain
                    or BackgroundKind.Water
                    or BackgroundKind.CloudDeck
                    or BackgroundKind.EarthLimb;
                irradiance = Math.Max(contrastMwir, directMwir);
                if (isLookDown)
                {
                    irradiance *= spec.LookDownClutterFactor;
                }
            }

            if (!double.IsFinite(irradiance) || irradiance < thresholdWm2)
            {
                rejThresh++;
                continue;
            }

            // Associate with nearest active slot in the prior state without mutating it in place.
            // Because slotGate never shrinks during the frame, a second primitive from the same
            // target associates with the same slot (picking the best candidate) instead of
            // spawning a duplicate threat slot.
            int matchIdx = FindBestSlot(in prior, spec.MaxThreatSlots, losWorld, slotGate);
            if (matchIdx >= 0)
            {
                double angle = Math.Acos(Math.Clamp(Dot(prior.Slots[matchIdx].LosDirWorld, losWorld), -1.0, 1.0));
                if (!slotMatched[matchIdx] || angle < slotBestAngle[matchIdx] ||
                    (Math.Abs(angle - slotBestAngle[matchIdx]) < 1e-6 && irradiance > slotBestIrr[matchIdx]))
                {
                    slotMatched[matchIdx] = true;
                    slotBestAngle[matchIdx] = angle;
                    slotBestIrr[matchIdx] = irradiance;
                    slotBestLos[matchIdx] = losWorld;
                }
            }
            else
            {
                // First-frame multi-primitive target: cluster unmatched primitives against
                // pending detections already collected this frame using the same association
                // gate, so one new target consumes exactly one slot/CueToken.
                int pendingMatch = -1;
                for (int p = 0; p < pendingCount; p++)
                {
                    double pendingAngle = Math.Acos(Math.Clamp(Dot(pendingLos[p], losWorld), -1.0, 1.0));
                    if (pendingAngle <= spec.AssociationGateRad)
                    {
                        pendingMatch = p;
                        break;
                    }
                }

                if (pendingMatch >= 0)
                {
                    if (irradiance > pendingIrr[pendingMatch])
                    {
                        pendingLos[pendingMatch] = losWorld;
                        pendingIrr[pendingMatch] = irradiance;
                    }
                }
                else if (pendingCount < MaxPendingNew)
                {
                    pendingLos[pendingCount] = losWorld;
                    pendingIrr[pendingCount] = irradiance;
                    pendingCount++;
                }
            }
        }

        int confirmMask = (1 << spec.ConfirmWindowN) - 1;
        MawsThreatBuffer slotsBuf = nextState.Slots;

        // Update all active slots ONCE per frame (pushing 0 misses for unupdated slots).
        for (int s = 0; s < spec.MaxThreatSlots; s++)
        {
            MawsThreatSlot slot = slotsBuf[s];
            if (!slot.Active)
            {
                continue;
            }

            if (slotMatched[s])
            {
                Vec3d newLos = slotBestLos[s];
                double newIrr = slotBestIrr[s];
                double slotDt = Math.Max(spec.FramePeriodS * 0.5, simTimeS - slot.LastUpdateTimeS);
                double dot = Math.Clamp(Dot(slot.LosDirWorld, newLos), -1.0, 1.0);
                double losRate = Math.Acos(dot) / slotDt;
                double relGrowth = slot.LastIrradianceWm2 > 0.0
                    ? (newIrr - slot.LastIrradianceWm2) / (slot.LastIrradianceWm2 * slotDt)
                    : 0.0;

                bool hit = true;
                if (spec.Kind == MawsKind.IrStaring)
                {
                    hit = losRate < spec.CbiiMaxLosRateRadps && relGrowth > spec.CbiiMinGrowthRatePerS;
                    if (!hit)
                    {
                        rejCbii++;
                    }
                }

                slot.HitWindowBits = ((slot.HitWindowBits << 1) | (hit ? 1 : 0)) & confirmMask;
                slot.WindowCount = Math.Min(spec.ConfirmWindowN, slot.WindowCount + 1);
                slot.LosDirWorld = newLos;
                slot.LastIrradianceWm2 = newIrr;
                slot.LastUpdateTimeS = simTimeS;
                slot.Passband = bands;
                slot.Confirmed = spec.Kind == MawsKind.UvcSolarBlind
                    ? true
                    : CountBits(slot.HitWindowBits) >= spec.ConfirmHitsK;
                slotsBuf[s] = slot;
            }
            else
            {
                // Push a 0 miss into the K-of-N window for unupdated slots.
                slot.HitWindowBits = (slot.HitWindowBits << 1) & confirmMask;
                slot.WindowCount = Math.Min(spec.ConfirmWindowN, slot.WindowCount + 1);
                if (spec.Kind == MawsKind.IrStaring)
                {
                    slot.Confirmed = CountBits(slot.HitWindowBits) >= spec.ConfirmHitsK;
                }

                if ((simTimeS - slot.LastUpdateTimeS) > spec.DropTimeoutS)
                {
                    slotsBuf[s] = default;
                }
                else
                {
                    slotsBuf[s] = slot;
                }
            }
        }

        // Insert unmatched detections into free slots.
        for (int p = 0; p < pendingCount; p++)
        {
            int freeIdx = -1;
            for (int s = 0; s < spec.MaxThreatSlots; s++)
            {
                if (!slotsBuf[s].Active)
                {
                    freeIdx = s;
                    break;
                }
            }

            if (freeIdx < 0)
            {
                break;
            }

            bool immediateConfirm = spec.Kind == MawsKind.UvcSolarBlind;
            slotsBuf[freeIdx] = new MawsThreatSlot
            {
                Active = true,
                Confirmed = immediateConfirm,
                CueToken = nextState.NextCueToken++,
                LosDirWorld = pendingLos[p],
                LastIrradianceWm2 = pendingIrr[p],
                LastUpdateTimeS = simTimeS,
                FirstSeenTimeS = simTimeS,
                HitWindowBits = immediateConfirm ? 1 : 0,
                WindowCount = 1,
                Passband = bands,
            };
        }

        nextState.Slots = slotsBuf;

        int confirmed = 0;
        for (int s = 0; s < spec.MaxThreatSlots; s++)
        {
            if (slotsBuf[s].Active && slotsBuf[s].Confirmed)
            {
                confirmed++;
            }
        }

        diagnostics = new MawsDiagnostics
        {
            EvaluatedPrimitives = evalCount,
            RejectedFor = rejFor,
            RejectedSun = rejSun,
            RejectedThreshold = rejThresh,
            RejectedCbii = rejCbii,
            ConfirmedCount = confirmed,
            FrameExecuted = true,
        };
    }

    public static void WriteStateHash(in MawsState state, BinaryWriter writer)
    {
        writer.Write(state.NextCueToken);
        writer.Write(state.FrameAccumulatorS);
        for (int i = 0; i < MawsSpec.MaxSlots; i++)
        {
            MawsThreatSlot s = state.Slots[i];
            writer.Write(s.Active);
            writer.Write(s.Confirmed);
            writer.Write(s.CueToken);
            writer.Write(s.LosDirWorld.X);
            writer.Write(s.LosDirWorld.Y);
            writer.Write(s.LosDirWorld.Z);
            writer.Write(s.LastIrradianceWm2);
            writer.Write(s.LastUpdateTimeS);
            writer.Write(s.FirstSeenTimeS);
            writer.Write(s.HitWindowBits);
            writer.Write(s.WindowCount);
            writer.Write((ushort)s.Passband);
        }
    }

    private static int FindBestSlot(in MawsState state, int count, Vec3d losWorld, ReadOnlySpan<double> maxAngles)
    {
        int best = -1;
        double bestAngle = double.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            if (!state.Slots[i].Active)
            {
                continue;
            }

            double angle = Math.Acos(Math.Clamp(Dot(state.Slots[i].LosDirWorld, losWorld), -1.0, 1.0));
            if (angle <= maxAngles[i] && angle < bestAngle)
            {
                bestAngle = angle;
                best = i;
            }
        }

        return best;
    }

    private static int CountBits(int value)
    {
        int c = 0;
        while (value != 0)
        {
            c += value & 1;
            value >>= 1;
        }

        return c;
    }

    private static bool TryNormalize(Vec3d v, out Vec3d unit)
    {
        if (!IsFiniteVec3(v))
        {
            unit = default;
            return false;
        }

        double n = Norm(v);
        if (!(n > 1e-9) || !double.IsFinite(n))
        {
            unit = default;
            return false;
        }

        unit = Scale(v, 1.0 / n);
        return true;
    }

    private static bool IsFiniteVec3(Vec3d v) =>
        double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static bool IsFiniteUnitQuat(Quatd q)
    {
        if (!double.IsFinite(q.X) || !double.IsFinite(q.Y) || !double.IsFinite(q.Z) || !double.IsFinite(q.W))
        {
            return false;
        }

        double normSq = (q.X * q.X) + (q.Y * q.Y) + (q.Z * q.Z) + (q.W * q.W);
        return Math.Abs(normSq - 1.0) <= 1e-6;
    }

    private static double Dot(Vec3d a, Vec3d b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);
    private static Vec3d Sub(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    private static Vec3d Scale(Vec3d v, double s) => new(v.X * s, v.Y * s, v.Z * s);
    private static double Norm(Vec3d v) => Math.Sqrt((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z));
}
