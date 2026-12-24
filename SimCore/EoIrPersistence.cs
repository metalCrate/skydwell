using System;
using System.Buffers.Binary;
using System.IO;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Binary persistence for the optional Phase 4B <c>thermal_source:</c> section (role-local
/// section 25 on airframe and ordnance packs). Stores the static template fields of
/// <see cref="ThermalSourceProfile"/>; runtime kinematic and atmospheric fields are filled
/// from the live entity each tick and are not persisted.
/// </summary>
public static class ThermalSourcePersistence
{
    public const int DoubleCount = 41;
    public const int PayloadBytes = 2 + (DoubleCount * sizeof(double));
    public const int V2PayloadBytes = PayloadBytes + 2 + (5 * sizeof(double));

    public static void Write(BinaryWriter writer, in ThermalSourceProfile p)
    {
        WriteV1Core(writer, in p);
    }

    public static void WriteV2(BinaryWriter writer, in ThermalSourceProfile p)
    {
        WriteV1Core(writer, in p);
        writer.Write((byte)p.SkinSegmentCount);
        writer.Write((byte)p.PlumeSegmentCount);
        writer.Write(p.SkinSideAreaM2);
        writer.Write(p.PlumeTaperRatio);
        writer.Write(p.PlumeFalloffExponent);
        writer.Write(p.WingSpanM);
        writer.Write(p.WingAreaM2);
    }

    private static void WriteV1Core(BinaryWriter writer, in ThermalSourceProfile p)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ThermalSignatureModel.ValidateProfile(in p);
        writer.Write((byte)p.Kind);
        writer.Write((byte)(p.AfterburnerOn ? 1 : 0));
        writer.Write(p.LengthM);
        writer.Write(p.FuselageRadiusM);
        writer.Write(p.NozzleExitAreaM2);
        writer.Write(p.NozzleEmissivity);
        writer.Write(p.NozzleIdleTemperatureK);
        writer.Write(p.NozzleMilTemperatureK);
        writer.Write(p.NozzleAfterburnerTemperatureK);
        writer.Write(p.NozzleCavityHalfAngleRad);
        writer.Write(p.NozzleCavityExponent);
        writer.Write(p.NozzleVentralMaskStart);
        writer.Write(p.NozzleVentralMaskEnd);
        writer.Write(p.NozzleVentralMaskStrength);
        writer.Write(p.PlumeMwirPlumeMilWsr);
        writer.Write(p.PlumeMwirPlumeAfterburnerWsr);
        writer.Write(p.PlumeSwirMilWsr);
        writer.Write(p.PlumeSwirAfterburnerWsr);
        writer.Write(p.PlumeMwirContMilWsr);
        writer.Write(p.PlumeMwirContAfterburnerWsr);
        writer.Write(p.PlumePressureExponent);
        writer.Write(p.PlumeAspectBase);
        writer.Write(p.PlumeLengthM);
        writer.Write(p.PlumeRadiusM);
        writer.Write(p.PlumeOcclusionStrength);
        writer.Write(p.SkinPlanformAreaM2);
        writer.Write(p.SkinFrontalAreaM2);
        writer.Write(p.SkinEmissivity);
        writer.Write(p.SkinRecoveryFactor);
        writer.Write(p.IntakeCompressorAreaM2);
        writer.Write(p.IntakeCompressorTemperatureK);
        writer.Write(p.IntakeEmissivity);
        writer.Write(p.IntakeHalfAngleRad);
        writer.Write(p.IntakeExponent);
        writer.Write(p.RocketMotorThrustN);
        writer.Write(p.RocketMotorReferenceThrustN);
        writer.Write(p.RocketUvcPeakWsr);
        writer.Write(p.RocketSwirPeakWsr);
        writer.Write(p.RocketMwirPlumePeakWsr);
        writer.Write(p.RocketMwirContPeakWsr);
        writer.Write(p.RocketLwirPeakWsr);
        writer.Write(p.RocketPlumeLengthM);
        writer.Write(p.RocketPlumeRadiusM);
    }

    public static ThermalSourceProfile Read(ReadOnlySpan<byte> payload) =>
        Read(payload, version: 1);

    public static ThermalSourceProfile Read(ReadOnlySpan<byte> payload, int version)
    {
        int expectedBytes = version == 2 ? V2PayloadBytes : PayloadBytes;
        if (version is not (1 or 2) || payload.Length != expectedBytes)
        {
            throw new InvalidDataException("Incompatible thermal source section length.");
        }

        byte rawKind = payload[0];
        byte rawAfterburner = payload[1];
        if (rawKind > (byte)ThermalSourceKind.RocketMotor || rawAfterburner > 1)
        {
            throw new InvalidDataException("Invalid thermal source kind or afterburner flag.");
        }

        int offset = 2;

        var profile = new ThermalSourceProfile
        {
            Kind = (ThermalSourceKind)rawKind,
            AfterburnerOn = rawAfterburner == 1,
            BodyToWorld = FrameRotation.BodyToWorld(0.0, 0.0, 0.0),
            AmbientTemperatureK = 288.15,
            AmbientPressurePa = 101_325.0,
            LengthM = NextDouble(payload, ref offset),
            FuselageRadiusM = NextDouble(payload, ref offset),
            NozzleExitAreaM2 = NextDouble(payload, ref offset),
            NozzleEmissivity = NextDouble(payload, ref offset),
            NozzleIdleTemperatureK = NextDouble(payload, ref offset),
            NozzleMilTemperatureK = NextDouble(payload, ref offset),
            NozzleAfterburnerTemperatureK = NextDouble(payload, ref offset),
            NozzleCavityHalfAngleRad = NextDouble(payload, ref offset),
            NozzleCavityExponent = NextDouble(payload, ref offset),
            NozzleVentralMaskStart = NextDouble(payload, ref offset),
            NozzleVentralMaskEnd = NextDouble(payload, ref offset),
            NozzleVentralMaskStrength = NextDouble(payload, ref offset),
            PlumeMwirPlumeMilWsr = NextDouble(payload, ref offset),
            PlumeMwirPlumeAfterburnerWsr = NextDouble(payload, ref offset),
            PlumeSwirMilWsr = NextDouble(payload, ref offset),
            PlumeSwirAfterburnerWsr = NextDouble(payload, ref offset),
            PlumeMwirContMilWsr = NextDouble(payload, ref offset),
            PlumeMwirContAfterburnerWsr = NextDouble(payload, ref offset),
            PlumePressureExponent = NextDouble(payload, ref offset),
            PlumeAspectBase = NextDouble(payload, ref offset),
            PlumeLengthM = NextDouble(payload, ref offset),
            PlumeRadiusM = NextDouble(payload, ref offset),
            PlumeOcclusionStrength = NextDouble(payload, ref offset),
            SkinPlanformAreaM2 = NextDouble(payload, ref offset),
            SkinFrontalAreaM2 = NextDouble(payload, ref offset),
            SkinEmissivity = NextDouble(payload, ref offset),
            SkinRecoveryFactor = NextDouble(payload, ref offset),
            IntakeCompressorAreaM2 = NextDouble(payload, ref offset),
            IntakeCompressorTemperatureK = NextDouble(payload, ref offset),
            IntakeEmissivity = NextDouble(payload, ref offset),
            IntakeHalfAngleRad = NextDouble(payload, ref offset),
            IntakeExponent = NextDouble(payload, ref offset),
            RocketMotorThrustN = NextDouble(payload, ref offset),
            RocketMotorReferenceThrustN = NextDouble(payload, ref offset),
            RocketUvcPeakWsr = NextDouble(payload, ref offset),
            RocketSwirPeakWsr = NextDouble(payload, ref offset),
            RocketMwirPlumePeakWsr = NextDouble(payload, ref offset),
            RocketMwirContPeakWsr = NextDouble(payload, ref offset),
            RocketLwirPeakWsr = NextDouble(payload, ref offset),
            RocketPlumeLengthM = NextDouble(payload, ref offset),
            RocketPlumeRadiusM = NextDouble(payload, ref offset),
        };
        if (version == 2)
        {
            byte skinSegs = payload[offset++];
            byte plumeSegs = payload[offset++];
            double skinSideArea = NextDouble(payload, ref offset);
            double plumeTaper = NextDouble(payload, ref offset);
            double plumeFalloff = NextDouble(payload, ref offset);
            double wingSpan = NextDouble(payload, ref offset);
            double wingArea = NextDouble(payload, ref offset);
            profile = profile with
            {
                SkinSegmentCount = skinSegs,
                PlumeSegmentCount = plumeSegs,
                SkinSideAreaM2 = skinSideArea,
                PlumeTaperRatio = plumeTaper,
                PlumeFalloffExponent = plumeFalloff,
                WingSpanM = wingSpan,
                WingAreaM2 = wingArea,
            };
        }

        ThermalSignatureModel.ValidateProfile(in profile);
        return profile;
    }

    private static double NextDouble(ReadOnlySpan<byte> payload, ref int offset)
    {
        double value = BitConverter.ToDouble(payload.Slice(offset, sizeof(double)));
        offset += sizeof(double);
        return value;
    }
}

/// <summary>
/// Binary persistence for the optional Phase 4B <c>ir_seeker:</c> section (role-local
/// ordnance section 24): kind, preferred mode, two reserved zero bytes and all 33 numeric
/// knobs of <see cref="IrSeekerSpec"/> in declaration order.
/// </summary>
public static class IrSeekerPersistence
{
    public const int DoubleCount = 33;
    public const int PayloadBytes = 4 + (DoubleCount * sizeof(double));

    public static void Write(BinaryWriter writer, IrSeekerSpec spec)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(spec);
        spec.Validate();
        writer.Write((byte)spec.Kind);
        writer.Write((byte)spec.PreferredMode);
        writer.Write((ushort)0);
        writer.Write(spec.NoiseEquivalentIrradianceWm2);
        writer.Write(spec.UncooledNoiseEquivalentIrradianceWm2);
        writer.Write(spec.CoolantDurationS);
        writer.Write(spec.SwirBlipNoiseCoefficientWm2);
        writer.Write(spec.MwirBlipNoiseCoefficientWm2);
        writer.Write(spec.NearUvBlipNoiseCoefficientWm2);
        writer.Write(spec.NearUvNoiseEquivalentIrradianceWm2);
        writer.Write(spec.FieldOfViewRad);
        writer.Write(spec.GimbalLimitRad);
        writer.Write(spec.MaxSlewRateRadps);
        writer.Write(spec.ReticleGainRadpsPerUnit);
        writer.Write(spec.AcquisitionSnrThreshold);
        writer.Write(spec.TrackSnrThreshold);
        writer.Write(spec.MaxLosRateRadps);
        writer.Write(spec.ReticleSpinHz);
        writer.Write(spec.DeadZoneRadius);
        writer.Write(spec.LinearZoneRadius);
        writer.Write(spec.IrccmBrightnessJumpEta);
        writer.Write(spec.IrccmBrightnessBaselineTauS);
        writer.Write(spec.IrccmCentroidStepRad);
        writer.Write(spec.IrccmCoastMinS);
        writer.Write(spec.IrccmCoastMaxS);
        writer.Write(spec.IrccmCoastDurationS);
        writer.Write(spec.IrccmNarrowGateRad);
        writer.Write(spec.IrccmCoastRateDecayPerS);
        writer.Write(spec.IrccmLampFrequencyToleranceHz);
        writer.Write(spec.TwoColorRatioThreshold);
        writer.Write(spec.TwoColorNoiseFloorWm2);
        writer.Write(spec.NearUvNegativeThresholdWm2);
        writer.Write(spec.NearUvDaylightThresholdWm2);
        writer.Write(spec.SunExclusionHalfAngleRad);
        writer.Write(spec.SunDazzleThresholdWm2);
        writer.Write(spec.LaserDazzleThresholdWm2);
    }

    public static IrSeekerSpec Read(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != PayloadBytes)
        {
            throw new InvalidDataException("Incompatible IR seeker section length.");
        }

        byte rawKind = payload[0];
        byte rawMode = payload[1];
        if (rawKind is < (byte)IrSeekerKind.Gen1Reticle or > (byte)IrSeekerKind.Gen4Iir ||
            payload[2] != 0 || payload[3] != 0)
        {
            throw new InvalidDataException("Invalid IR seeker kind or reserved bytes.");
        }

        var kind = (IrSeekerKind)rawKind;
        var preferredMode = (IrSeekerMode)rawMode;
        IrSeekerSpec defaults = IrSeekerSpec.Default(kind, preferredMode);
        int offset = 4;

        IrSeekerSpec spec = defaults with
        {
            NoiseEquivalentIrradianceWm2 = NextDouble(payload, ref offset),
            UncooledNoiseEquivalentIrradianceWm2 = NextDouble(payload, ref offset),
            CoolantDurationS = NextDouble(payload, ref offset),
            SwirBlipNoiseCoefficientWm2 = NextDouble(payload, ref offset),
            MwirBlipNoiseCoefficientWm2 = NextDouble(payload, ref offset),
            NearUvBlipNoiseCoefficientWm2 = NextDouble(payload, ref offset),
            NearUvNoiseEquivalentIrradianceWm2 = NextDouble(payload, ref offset),
            FieldOfViewRad = NextDouble(payload, ref offset),
            GimbalLimitRad = NextDouble(payload, ref offset),
            MaxSlewRateRadps = NextDouble(payload, ref offset),
            ReticleGainRadpsPerUnit = NextDouble(payload, ref offset),
            AcquisitionSnrThreshold = NextDouble(payload, ref offset),
            TrackSnrThreshold = NextDouble(payload, ref offset),
            MaxLosRateRadps = NextDouble(payload, ref offset),
            ReticleSpinHz = NextDouble(payload, ref offset),
            DeadZoneRadius = NextDouble(payload, ref offset),
            LinearZoneRadius = NextDouble(payload, ref offset),
            IrccmBrightnessJumpEta = NextDouble(payload, ref offset),
            IrccmBrightnessBaselineTauS = NextDouble(payload, ref offset),
            IrccmCentroidStepRad = NextDouble(payload, ref offset),
            IrccmCoastMinS = NextDouble(payload, ref offset),
            IrccmCoastMaxS = NextDouble(payload, ref offset),
            IrccmCoastDurationS = NextDouble(payload, ref offset),
            IrccmNarrowGateRad = NextDouble(payload, ref offset),
            IrccmCoastRateDecayPerS = NextDouble(payload, ref offset),
            IrccmLampFrequencyToleranceHz = NextDouble(payload, ref offset),
            TwoColorRatioThreshold = NextDouble(payload, ref offset),
            TwoColorNoiseFloorWm2 = NextDouble(payload, ref offset),
            NearUvNegativeThresholdWm2 = NextDouble(payload, ref offset),
            NearUvDaylightThresholdWm2 = NextDouble(payload, ref offset),
            SunExclusionHalfAngleRad = NextDouble(payload, ref offset),
            SunDazzleThresholdWm2 = NextDouble(payload, ref offset),
            LaserDazzleThresholdWm2 = NextDouble(payload, ref offset),
        };
        // Legacy section-24-only packs predate the scan-FOV / instantaneous-IFOV split and
        // used the single persisted field_of_view_rad for both roles. Keep those packs
        // loadable: the legacy value is the scan gate, and the IFOV defaults to the kind's
        // calibrated value unless the legacy gate was authored narrower than that default.
        // An optional section 26 is applied by SimDef.Load afterwards and overrides this.
        if (spec.IfovRad > spec.FieldOfViewRad)
        {
            spec = spec with { IfovRad = spec.FieldOfViewRad };
        }

        // Gen 4 derives IfovRad = 2*FieldOfViewRad/64. A section-24 baseline authored with a
        // custom scan FOV therefore only becomes consistent once the optional section 26
        // supplies the matching instantaneous IFOV (and section 27 supplies the Gen 4 knobs).
        // Keep that baseline provisional here so SimDef.Load can validate the combined spec
        // after sections 24/26/27 are read; legacy Gen 1-3 baselines remain fully validated.
        if (kind != IrSeekerKind.Gen4Iir)
        {
            try
            {
                spec.Validate();
            }
            catch (ArgumentException error)
            {
                throw new InvalidDataException("Invalid IR seeker section values.", error);
            }
        }

        return spec;
    }

    private static double NextDouble(ReadOnlySpan<byte> payload, ref int offset)
    {
        if (offset + sizeof(double) > payload.Length)
        {
            throw new InvalidDataException("Truncated IR seeker section.");
        }

        double value = BitConverter.ToDouble(payload.Slice(offset, sizeof(double)));
        offset += sizeof(double);
        return value;
    }
}

/// <summary>
/// Binary persistence for the optional Phase 4B hardening <c>ir_seeker.ifov_rad</c> detector
/// extension (role-local ordnance section 26): one little-endian f64 instantaneous detector
/// IFOV in radians. The optional section is emitted only when the effective IFOV differs from
/// the value section 24 alone reconstructs, min(kind default IFOV, persisted scan FOV), so legacy
/// section-24-only packs remain byte-compatible. Every non-default Gen 4 scan FOV emits it with
/// the derived pixel IFOV 2*FOV/64.
/// </summary>
public static class IrSeekerDetectorPersistence
{
    public const int PayloadBytes = sizeof(double);

    public static void Write(BinaryWriter writer, double ifovRad)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (!double.IsFinite(ifovRad) || ifovRad <= 0.0 || ifovRad > 0.5)
        {
            throw new ArgumentOutOfRangeException(nameof(ifovRad), "Instantaneous IFOV must be finite and in (0, 0.5] rad.");
        }

        writer.Write(ifovRad);
    }

    public static double Read(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != PayloadBytes)
        {
            throw new InvalidDataException("Incompatible IR seeker detector section length.");
        }

        double ifovRad = BitConverter.ToDouble(payload);
        if (!double.IsFinite(ifovRad) || ifovRad <= 0.0 || ifovRad > 0.5)
        {
            throw new InvalidDataException("Invalid IR seeker instantaneous IFOV.");
        }

        return ifovRad;
    }
}

/// <summary>
/// Binary persistence for the optional Phase 4C Gen 4 IIR capability section (role-local
/// ordnance section 27): a little-endian u16 capability mask, u16 zero reserved, then seven
/// little-endian f64 knobs in declaration order (60 bytes total). Emitted only for Gen 4 IIR
/// assets or when a non-default Gen 4 field is authored, so legacy Gen 1-3 packs stay byte-identical.
/// </summary>
public static class IirSeekerPersistence
{
    public const int DoubleCount = 7;
    public const int PayloadBytes = 4 + (DoubleCount * sizeof(double));

    public static void Write(BinaryWriter writer, IrSeekerSpec spec)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(spec);
        spec.Validate();
        writer.Write((ushort)spec.IirCapabilityFlags);
        writer.Write((ushort)0);
        writer.Write(spec.FpaUpdateHz);
        writer.Write(spec.SaturationIrradianceWm2);
        writer.Write(spec.NccBreakThreshold);
        writer.Write(spec.NccAdaptAlpha);
        writer.Write(spec.VeilingGlareRadiusPx);
        writer.Write(spec.VeilingGlareExponent);
        writer.Write(spec.AgcHeadroomRatio);
    }

    public static IrSeekerSpec Read(ReadOnlySpan<byte> payload, IrSeekerSpec baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        if (payload.Length != PayloadBytes)
        {
            throw new InvalidDataException("Incompatible IIR seeker section length.");
        }

        ushort rawFlags = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        ushort reserved = BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]);
        if (reserved != 0 || (rawFlags & ~(ushort)IirCapabilityFlags.DefinedMask) != 0)
        {
            throw new InvalidDataException("Invalid IIR seeker capability flags or reserved bytes.");
        }

        int offset = 4;
        var flags = (IirCapabilityFlags)rawFlags;
        IrSeekerSpec spec = baseline with
        {
            IirCapabilityFlags = flags,
            FpaUpdateHz = NextDouble(payload, ref offset),
            SaturationIrradianceWm2 = NextDouble(payload, ref offset),
            NccBreakThreshold = NextDouble(payload, ref offset),
            NccAdaptAlpha = NextDouble(payload, ref offset),
            VeilingGlareRadiusPx = NextDouble(payload, ref offset),
            VeilingGlareExponent = NextDouble(payload, ref offset),
            AgcHeadroomRatio = NextDouble(payload, ref offset),
        };

        try
        {
            spec.Validate();
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid IIR seeker section values.", error);
        }

        return spec;
    }

    private static double NextDouble(ReadOnlySpan<byte> payload, ref int offset)
    {
        // The payload length is validated once at entry (exactly 60 bytes), so every offset below
        // is in range; decode explicitly little-endian for architecture independence.
        double value = BinaryPrimitives.ReadDoubleLittleEndian(payload.Slice(offset, sizeof(double)));
        offset += sizeof(double);
        return value;
    }
}

/// <summary>Binary persistence for standalone <c>role: irst</c> packs (<see cref="SimDefRole.Irst"/> = 11).</summary>
public static class IrstPersistence
{
    public const int DoubleCount = 20;
    public const int PayloadBytes = 4 + (DoubleCount * sizeof(double));

    public static void Write(BinaryWriter writer, IrstSpec spec)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(spec);
        spec.Validate();
        writer.Write((ushort)spec.SpectralBandMask);
        writer.Write((byte)(spec.HasLrf ? 1 : 0));
        writer.Write((byte)spec.LrfBand);
        writer.Write(spec.AzimuthMinRad);
        writer.Write(spec.AzimuthMaxRad);
        writer.Write(spec.ElevationMinRad);
        writer.Write(spec.ElevationMaxRad);
        writer.Write(spec.SolarExclusionHalfAngleRad);
        writer.Write(spec.SolarExclusionMinTransmittance);
        writer.Write(spec.SearchFramePeriodS);
        writer.Write(spec.SttRateHz);
        writer.Write(spec.SttCueGateHalfAngleRad);
        writer.Write(spec.SensitivityThresholdWm2);
        writer.Write(spec.LookDownClutterFactor);
        writer.Write(spec.SearchAngleNoiseRad);
        writer.Write(spec.SttAngleNoiseRad);
        writer.Write(spec.LrfPeakPowerW);
        writer.Write(spec.LrfDivergenceRad);
        writer.Write(spec.LrfPointingJitterRad);
        writer.Write(spec.LrfCooldownS);
        writer.Write(spec.LrfMaxRangeM);
        writer.Write(spec.LrfMinReturnIrradianceWm2);
        writer.Write(spec.LrfSurfaceAlbedo);
    }

    public static IrstSpec Read(ReadOnlySpan<byte> payload, ushort schema)
    {
        if (schema != 1 || payload.Length != PayloadBytes)
        {
            throw new InvalidDataException("Incompatible IRST definition payload.");
        }

        ushort rawMask = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        byte rawHasLrf = payload[2];
        byte rawLrfBand = payload[3];
        if (rawHasLrf > 1 || rawLrfBand >= SpectralBands.Count)
        {
            throw new InvalidDataException("Invalid IRST flags or LRF band.");
        }

        int offset = 4;
        var spec = new IrstSpec
        {
            SpectralBandMask = (SpectralBandMask)rawMask,
            HasLrf = rawHasLrf == 1,
            LrfBand = (SpectralBand)rawLrfBand,
            AzimuthMinRad = NextDouble(payload, ref offset),
            AzimuthMaxRad = NextDouble(payload, ref offset),
            ElevationMinRad = NextDouble(payload, ref offset),
            ElevationMaxRad = NextDouble(payload, ref offset),
            SolarExclusionHalfAngleRad = NextDouble(payload, ref offset),
            SolarExclusionMinTransmittance = NextDouble(payload, ref offset),
            SearchFramePeriodS = NextDouble(payload, ref offset),
            SttRateHz = NextDouble(payload, ref offset),
            SttCueGateHalfAngleRad = NextDouble(payload, ref offset),
            SensitivityThresholdWm2 = NextDouble(payload, ref offset),
            LookDownClutterFactor = NextDouble(payload, ref offset),
            SearchAngleNoiseRad = NextDouble(payload, ref offset),
            SttAngleNoiseRad = NextDouble(payload, ref offset),
            LrfPeakPowerW = NextDouble(payload, ref offset),
            LrfDivergenceRad = NextDouble(payload, ref offset),
            LrfPointingJitterRad = NextDouble(payload, ref offset),
            LrfCooldownS = NextDouble(payload, ref offset),
            LrfMaxRangeM = NextDouble(payload, ref offset),
            LrfMinReturnIrradianceWm2 = NextDouble(payload, ref offset),
            LrfSurfaceAlbedo = NextDouble(payload, ref offset),
        };
        try
        {
            spec.Validate();
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid IRST definition values.", error);
        }

        return spec;
    }

    private static double NextDouble(ReadOnlySpan<byte> payload, ref int offset)
    {
        double value = BinaryPrimitives.ReadDoubleLittleEndian(payload.Slice(offset, sizeof(double)));
        offset += sizeof(double);
        return value;
    }
}

/// <summary>Binary persistence for standalone <c>role: maws</c> packs (<see cref="SimDefRole.Maws"/> = 12).</summary>
public static class MawsPersistence
{
    public const int DoubleCount = 10;

    /// <summary>Legacy schema-1 payload: header (4 bytes) plus ten little-endian doubles.</summary>
    public const int PayloadBytes = 4 + (DoubleCount * sizeof(double));

    /// <summary>Schema-2 payload: schema-1 layout followed by AzimuthMinRad and AzimuthMaxRad (two doubles).</summary>
    public const int Schema2PayloadBytes = PayloadBytes + (2 * sizeof(double));

    /// <summary>
    /// Writes the MAWS payload and returns the schema version used. Default full-azimuth specs
    /// remain byte-identical schema 1; any non-default azimuth/airframe mask writes schema 2.
    /// </summary>
    public static ushort Write(BinaryWriter writer, MawsSpec spec)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(spec);
        spec.Validate();
        bool extendedAzimuth = spec.AzimuthMinRad != -Math.PI || spec.AzimuthMaxRad != Math.PI;
        writer.Write((byte)spec.Kind);
        writer.Write((byte)spec.MaxThreatSlots);
        writer.Write((byte)spec.ConfirmHitsK);
        writer.Write((byte)spec.ConfirmWindowN);
        writer.Write(spec.ElevationMinRad);
        writer.Write(spec.ElevationMaxRad);
        writer.Write(spec.DetectionThresholdWm2);
        writer.Write(spec.LookDownClutterFactor);
        writer.Write(spec.CbiiMaxLosRateRadps);
        writer.Write(spec.CbiiMinGrowthRatePerS);
        writer.Write(spec.FramePeriodS);
        writer.Write(spec.DropTimeoutS);
        writer.Write(spec.AssociationGateRad);
        writer.Write(spec.SolarExclusionHalfAngleRad);
        if (extendedAzimuth)
        {
            writer.Write(spec.AzimuthMinRad);
            writer.Write(spec.AzimuthMaxRad);
            return 2;
        }

        return 1;
    }

    public static MawsSpec Read(ReadOnlySpan<byte> payload, ushort schema)
    {
        if (schema is not (1 or 2) || payload.Length != (schema == 1 ? PayloadBytes : Schema2PayloadBytes))
        {
            throw new InvalidDataException("Incompatible MAWS definition payload.");
        }

        int offset = 4;
        var spec = new MawsSpec
        {
            Kind = (MawsKind)payload[0],
            MaxThreatSlots = payload[1],
            ConfirmHitsK = payload[2],
            ConfirmWindowN = payload[3],
            ElevationMinRad = NextDouble(payload, ref offset),
            ElevationMaxRad = NextDouble(payload, ref offset),
            DetectionThresholdWm2 = NextDouble(payload, ref offset),
            LookDownClutterFactor = NextDouble(payload, ref offset),
            CbiiMaxLosRateRadps = NextDouble(payload, ref offset),
            CbiiMinGrowthRatePerS = NextDouble(payload, ref offset),
            FramePeriodS = NextDouble(payload, ref offset),
            DropTimeoutS = NextDouble(payload, ref offset),
            AssociationGateRad = NextDouble(payload, ref offset),
            SolarExclusionHalfAngleRad = NextDouble(payload, ref offset),
            AzimuthMinRad = schema == 2 ? NextDouble(payload, ref offset) : -Math.PI,
            AzimuthMaxRad = schema == 2 ? NextDouble(payload, ref offset) : Math.PI,
        };
        try
        {
            spec.Validate();
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid MAWS definition values.", error);
        }

        return spec;
    }

    private static double NextDouble(ReadOnlySpan<byte> payload, ref int offset)
    {
        double value = BinaryPrimitives.ReadDoubleLittleEndian(payload.Slice(offset, sizeof(double)));
        offset += sizeof(double);
        return value;
    }
}

/// <summary>Binary persistence for standalone <c>role: lwr</c> packs (<see cref="SimDefRole.Lwr"/> = 13).</summary>
public static class LwrPersistence
{
    public const int DoubleCount = 4;
    public const int PayloadBytes = 4 + (DoubleCount * sizeof(double));

    public static void Write(BinaryWriter writer, LwrSpec spec)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(spec);
        spec.Validate();
        writer.Write((ushort)spec.SpectralBandMask);
        writer.Write((byte)spec.QuadrantCount);
        writer.Write((byte)0);
        writer.Write(spec.ElevationHalfAngleRad);
        writer.Write(spec.SensitivityThresholdWm2);
        writer.Write(spec.MainlobeAngleMultiplier);
        writer.Write(spec.AerosolScatterGain);
    }

    public static LwrSpec Read(ReadOnlySpan<byte> payload, ushort schema)
    {
        if (schema != 1 || payload.Length != PayloadBytes || payload[3] != 0)
        {
            throw new InvalidDataException("Incompatible LWR definition payload.");
        }

        ushort rawMask = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        byte rawQuads = payload[2];
        int offset = 4;
        var spec = new LwrSpec
        {
            SpectralBandMask = (SpectralBandMask)rawMask,
            QuadrantCount = rawQuads,
            ElevationHalfAngleRad = NextDouble(payload, ref offset),
            SensitivityThresholdWm2 = NextDouble(payload, ref offset),
            MainlobeAngleMultiplier = NextDouble(payload, ref offset),
            AerosolScatterGain = NextDouble(payload, ref offset),
        };
        try
        {
            spec.Validate();
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid LWR definition values.", error);
        }

        return spec;
    }

    private static double NextDouble(ReadOnlySpan<byte> payload, ref int offset)
    {
        double value = BinaryPrimitives.ReadDoubleLittleEndian(payload.Slice(offset, sizeof(double)));
        offset += sizeof(double);
        return value;
    }
}
