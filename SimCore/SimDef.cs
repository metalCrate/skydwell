using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography;

namespace SimCore;

public enum SimDefRole : ushort
{
    Atmosphere = 1,
    Terrain = 2,
    Airframe = 3,
    Ordnance = 4,
    Ballistic = 5,
    Dlz = 6,
    Radar = 7,
    Rwr = 8,
    EwPod = 9,
    Dircm = 10,
    Irst = 11,
    Maws = 12,
    Lwr = 13,
}

public sealed class SimDefSet
{
    internal SimDefSet(Dictionary<string, AtmosphereService> atmospheres,
        Dictionary<string, PlanarTerrainService> terrains, Dictionary<string, AirframeDefinition> airframes,
        Dictionary<string, OrdnanceDefinition> ordnances, Dictionary<string, BallisticDefinition> ballistics,
        Dictionary<string, DlzTable> dlzTables, Dictionary<string, RadarDefinition> radars,
        Dictionary<string, RwrDefinition> rwrs, Dictionary<string, EwPodDefinition> ewPods,
        Dictionary<string, DircmSpec> dircms, ulong configSetHash,
        Dictionary<string, IrstSpec>? irsts = null,
        Dictionary<string, MawsSpec>? mawsSystems = null,
        Dictionary<string, LwrSpec>? lwrs = null)
    {
        Atmospheres = new ReadOnlyDictionary<string, AtmosphereService>(atmospheres);
        Terrains = new ReadOnlyDictionary<string, PlanarTerrainService>(terrains);
        Airframes = new ReadOnlyDictionary<string, AirframeDefinition>(airframes);
        Ordnances = new ReadOnlyDictionary<string, OrdnanceDefinition>(ordnances);
        Ballistics = new ReadOnlyDictionary<string, BallisticDefinition>(ballistics);
        DlzTables = new ReadOnlyDictionary<string, DlzTable>(dlzTables);
        Radars = new ReadOnlyDictionary<string, RadarDefinition>(radars);
        Rwrs = new ReadOnlyDictionary<string, RwrDefinition>(rwrs);
        EwPods = new ReadOnlyDictionary<string, EwPodDefinition>(ewPods);
        Dircms = new ReadOnlyDictionary<string, DircmSpec>(dircms);
        Irsts = new ReadOnlyDictionary<string, IrstSpec>(irsts ?? new Dictionary<string, IrstSpec>(StringComparer.Ordinal));
        MawsSystems = new ReadOnlyDictionary<string, MawsSpec>(mawsSystems ?? new Dictionary<string, MawsSpec>(StringComparer.Ordinal));
        Lwrs = new ReadOnlyDictionary<string, LwrSpec>(lwrs ?? new Dictionary<string, LwrSpec>(StringComparer.Ordinal));
        ConfigSetHash = configSetHash;
    }

    public IReadOnlyDictionary<string, AtmosphereService> Atmospheres { get; }
    public IReadOnlyDictionary<string, PlanarTerrainService> Terrains { get; }
    public IReadOnlyDictionary<string, AirframeDefinition> Airframes { get; }
    public IReadOnlyDictionary<string, OrdnanceDefinition> Ordnances { get; }
    public IReadOnlyDictionary<string, BallisticDefinition> Ballistics { get; }
    public IReadOnlyDictionary<string, DlzTable> DlzTables { get; }
    public IReadOnlyDictionary<string, RadarDefinition> Radars { get; }
    public IReadOnlyDictionary<string, RwrDefinition> Rwrs { get; }
    public IReadOnlyDictionary<string, EwPodDefinition> EwPods { get; }
    public IReadOnlyDictionary<string, DircmSpec> Dircms { get; }
    public IReadOnlyDictionary<string, IrstSpec> Irsts { get; }
    public IReadOnlyDictionary<string, MawsSpec> MawsSystems { get; }
    public IReadOnlyDictionary<string, LwrSpec> Lwrs { get; }
    public ulong ConfigSetHash { get; }

    public void VerifySensorMounts()
    {
        foreach (var pair in Airframes)
        {
            VerifyMountList(pair.Key, pair.Value.SensorMounts);
        }

        foreach (var pair in Ordnances)
        {
            VerifyMountList(pair.Key, pair.Value.SensorMounts);
        }

        foreach (var pair in Ballistics)
        {
            VerifyMountList(pair.Key, pair.Value.SensorMounts);
        }
    }

    private void VerifyMountList(string ownerPath, IReadOnlyList<SensorMountSpec> mounts)
    {
        for (int i = 0; i < mounts.Count; i++)
        {
            SensorMountSpec mount = mounts[i];
            string target = SimDef.NormalizePackPath(mount.AssetPath);
            bool found = mount.Kind switch
            {
                SensorMountKind.Radar => Radars.ContainsKey(target),
                SensorMountKind.Rwr => Rwrs.ContainsKey(target),
                SensorMountKind.EwPod => EwPods.ContainsKey(target),
                SensorMountKind.Dircm => Dircms.ContainsKey(target),
                SensorMountKind.Irst => Irsts.ContainsKey(target),
                SensorMountKind.Maws => MawsSystems.ContainsKey(target),
                SensorMountKind.Lwr => Lwrs.ContainsKey(target),
                _ => false,
            };
            if (!found)
            {
                throw new InvalidDataException("Sensor mount does not resolve to a compatible asset.");
            }
        }
    }
}

public static class SimDef
{
    public const int HeaderSize = 20;
    public const int SectionHeaderSize = 12;
    public const int MaxPackBytes = 16 * 1024 * 1024;
    private static readonly SearchValues<char> InvalidPackPathCharacters = CreateInvalidPackPathCharacters();

    public static ReadOnlySpan<byte> Magic => "SKYDEF\r\n"u8;

    public static string NormalizePackPath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        int segmentStart = 0;
        bool needsSlashReplacement = false;
        for (int index = 0; index <= path.Length; index++)
        {
            char character = index < path.Length ? path[index] : '/';
            bool delimiter = index == path.Length || character == '/' || character == '\\';
            if (!delimiter)
            {
                continue;
            }

            if (index < path.Length && character == '\\')
            {
                needsSlashReplacement = true;
            }

            int length = index - segmentStart;
            if (length == 0)
            {
                throw new InvalidDataException("A pack path must be a normalized relative file path.");
            }

            ReadOnlySpan<char> part = path.AsSpan(segmentStart, length);
            if ((length == 1 && part[0] == '.') ||
                (length == 2 && part[0] == '.' && part[1] == '.') ||
                part[^1] == '.' || part[^1] == ' ' ||
                part.IndexOfAny(InvalidPackPathCharacters) >= 0)
            {
                throw new InvalidDataException("A pack path must be a normalized relative file path.");
            }

            segmentStart = index + 1;
        }

        return needsSlashReplacement ? path.Replace('\\', '/') : path;
    }

    private static SearchValues<char> CreateInvalidPackPathCharacters()
    {
        var invalid = new HashSet<char>();
        foreach (char character in Path.GetInvalidFileNameChars())
        {
            if (character != '/' && character != '\\')
            {
                invalid.Add(character);
            }
        }

        foreach (char character in "<>:\"|?*")
        {
            invalid.Add(character);
        }

        for (int value = 0; value <= char.MaxValue; value++)
        {
            char character = (char)value;
            if (char.IsControl(character))
            {
                invalid.Add(character);
            }
        }

        char[] characters = new char[invalid.Count];
        invalid.CopyTo(characters);
        return SearchValues.Create(characters);
    }

    public static SimDefSet LoadDirectory(string assetRoot, IEnumerable<string> packPaths)
    {
        string root = Path.GetFullPath(assetRoot);
        using var rootHandle = PackFileIdentity.OpenRoot(root);
        var packs = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var identities = new HashSet<PackFileIdentity>();
        foreach (string path in packPaths)
        {
            string normalized = NormalizePackPath(path);
            string fullPath = root;
            var parts = normalized.Split('/');
            for (int i = 0; i < parts.Length; i++)
            {
                fullPath = Path.Combine(fullPath, parts[i]);
                FileAttributes attributes = File.GetAttributes(fullPath);
                if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                    ((attributes & FileAttributes.Directory) != 0) != (i < parts.Length - 1))
                {
                    throw new InvalidDataException("Pack paths must remain within the asset root and identify regular files.");
                }
            }

            if (!paths.Add(normalized))
            {
                throw new InvalidDataException("Multiple entries identify the same pack path.");
            }

            using var stream = PackFileIdentity.OpenPack(rootHandle, normalized, out PackFileIdentity identity);
            if (!identities.Add(identity))
            {
                throw new InvalidDataException("Multiple entries identify the same pack file.");
            }
            if (stream.Length > MaxPackBytes)
            {
                throw new InvalidDataException("The pack exceeds the supported size.");
            }

            var bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1)
            {
                throw new InvalidDataException("The pack changed size during loading.");
            }

            packs.Add(normalized, bytes);
        }

        return LoadOrdered(Order(packs));
    }

    public static SimDefSet Load(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> packs)
    {
        var ordered = Order(packs);
        foreach (string path in new List<string>(ordered.Keys))
        {
            ordered[path] = ordered[path].ToArray();
        }

        return LoadOrdered(ordered);
    }

    private static SimDefSet LoadOrdered(SortedDictionary<string, ReadOnlyMemory<byte>> ordered)
    {
        var atmospheres = new Dictionary<string, AtmosphereService>(StringComparer.Ordinal);
        var terrains = new Dictionary<string, PlanarTerrainService>(StringComparer.Ordinal);
        var airframes = new Dictionary<string, AirframeDefinition>(StringComparer.Ordinal);
        var ordnances = new Dictionary<string, OrdnanceDefinition>(StringComparer.Ordinal);
        var ballistics = new Dictionary<string, BallisticDefinition>(StringComparer.Ordinal);
        var dlzTables = new Dictionary<string, DlzTable>(StringComparer.Ordinal);
        var radars = new Dictionary<string, RadarDefinition>(StringComparer.Ordinal);
        var rwrs = new Dictionary<string, RwrDefinition>(StringComparer.Ordinal);
        var ewPods = new Dictionary<string, EwPodDefinition>(StringComparer.Ordinal);
        var dircms = new Dictionary<string, DircmSpec>(StringComparer.Ordinal);
        var irsts = new Dictionary<string, IrstSpec>(StringComparer.Ordinal);
        var mawsSystems = new Dictionary<string, MawsSpec>(StringComparer.Ordinal);
        var lwrs = new Dictionary<string, LwrSpec>(StringComparer.Ordinal);
        foreach (var pack in ordered)
        {
            ReadOnlySpan<byte> payload = DefinitionPayload(pack.Value.Span, out SimDefRole role, out ushort schema,
                out ReadOnlySpan<byte> groundEffect, out ReadOnlySpan<byte> gear,
                out ReadOnlySpan<byte> rcsSection, out ReadOnlySpan<byte> mountsSection, out ReadOnlySpan<byte> peakRcsSection,
                out ReadOnlySpan<byte> seekerSection, out ReadOnlySpan<byte> chaffObscurationSection,
                out ReadOnlySpan<byte> unguidedAeroSection, out ReadOnlySpan<byte> rwrCoverageSection,
                out ReadOnlySpan<byte> rwrQualitySection, out ReadOnlySpan<byte> airframePropulsionSection,
                out ReadOnlySpan<byte> ewPodLimitsSection, out ReadOnlySpan<byte> seekerCcmSection,
                out ReadOnlySpan<byte> radarStageSection, out ReadOnlySpan<byte> frontEndSection,
                out ReadOnlySpan<byte> guidanceCapabilitySection, out ReadOnlySpan<byte> radarMaxTracksSection,
                out ReadOnlySpan<byte> finHingeSection, out ReadOnlySpan<byte> radarTrackerSection,
                out ReadOnlySpan<byte> radarModeProfilesSection, out ReadOnlySpan<byte> ballisticThermalSection,
                out ReadOnlySpan<byte> gncExtensionSection, out ReadOnlySpan<byte> irSeekerSection,
                out ReadOnlySpan<byte> thermalSourceSection, out ReadOnlySpan<byte> irSeekerDetectorSection,
                out ReadOnlySpan<byte> iirSeekerSection, out ReadOnlySpan<byte> airframeLateralScheduleSection,
                out ReadOnlySpan<byte> machAeroCorrectionsSection, out ReadOnlySpan<byte> dualRegimePropulsionSection,
                out ReadOnlySpan<byte> maxBatterySection);
            try
            {
                switch (role)
                {
                    case SimDefRole.Atmosphere:
                        atmospheres.Add(pack.Key, ReadAtmosphere(payload));
                        break;
                    case SimDefRole.Terrain:
                        terrains.Add(pack.Key, ReadTerrain(payload));
                        break;
                    case SimDefRole.Airframe:
                        AirframeDefinition airframe = ReadAirframe(payload, schema, airframeLateralScheduleSection,
                            machAeroCorrectionsSection, dualRegimePropulsionSection);
                        if (!groundEffect.IsEmpty)
                        {
                            airframe = airframe.WithGroundEffect(new GroundEffect(ReadDouble(ref groundEffect),
                                ReadDouble(ref groundEffect)));
                        }

                        if (!gear.IsEmpty)
                        {
                            airframe = airframe.WithGear(new LandingGear(ReadVector(ref gear), ReadVector(ref gear),
                                ReadDouble(ref gear), ReadDouble(ref gear), ReadDouble(ref gear), ReadDouble(ref gear),
                                ReadDouble(ref gear), ReadDouble(ref gear)));
                        }

                        if (!rcsSection.IsEmpty)
                        {
                            airframe = airframe.WithRcs(ReadRcsProfile(ref rcsSection));
                        }

                        if (!mountsSection.IsEmpty)
                        {
                            airframe = airframe.WithSensorMounts(ReadSensorMounts(mountsSection));
                        }

                        if (!airframePropulsionSection.IsEmpty)
                        {
                            byte propulsionRaw = airframePropulsionSection[0];
                            if (propulsionRaw > (byte)Contracts.RfTargetPropulsionKind.None)
                            {
                                throw new InvalidDataException("Invalid airframe radar propulsion kind.");
                            }

                            airframe = airframe.WithPropulsionKind((Contracts.RfTargetPropulsionKind)propulsionRaw);
                        }

                        if (!thermalSourceSection.IsEmpty)
                        {
                            airframe = airframe.WithThermalSource(ReadThermalSource(thermalSourceSection));
                        }

                        airframes.Add(pack.Key, airframe);
                        break;
                    case SimDefRole.Ordnance:
                        OrdnanceDefinition ordnance = ReadOrdnance(payload, schema, guidanceCapabilitySection);
                        IrSeekerSpec? stagedIrSeeker = null;
                        if (!maxBatterySection.IsEmpty)
                        {
                            double maxBatteryS = ReadDouble(ref maxBatterySection);
                            if (!double.IsFinite(maxBatteryS) || maxBatteryS <= 0.0)
                            {
                                throw new InvalidDataException("Ordnance battery lifetime must be finite and positive.");
                            }

                            ordnance = ordnance.WithMaxBatteryS(maxBatteryS);
                        }

                        if (!guidanceCapabilitySection.IsEmpty && ordnance.Guidance is null)
                        {
                            throw new InvalidDataException("Guidance capability section requires guided ordnance.");
                        }

                        if (!gncExtensionSection.IsEmpty)
                        {
                            if (ordnance.Guidance is null)
                            {
                                throw new InvalidDataException("GNC extension section requires guided ordnance.");
                            }

                            if (gncExtensionSection.Length != sizeof(ushort) + 4)
                            {
                                throw new InvalidDataException("Incompatible ordnance GNC extension section.");
                            }

                            ReadOnlySpan<byte> gncBytes = gncExtensionSection;
                            ushort rawNavSensors = BinaryPrimitives.ReadUInt16LittleEndian(gncBytes);
                            var rawComputer = (GuidanceComputerKind)gncBytes[2];
                            var rawClosingSource = (ClosingSpeedSource)gncBytes[3];
                            ushort reserved = BinaryPrimitives.ReadUInt16LittleEndian(gncBytes[4..]);
                            if (reserved != 0 ||
                                (rawNavSensors & ~(ushort)NavSensorMapping.DefinedMask) != 0 ||
                                rawComputer is not (GuidanceComputerKind.AnalogRateLoop or GuidanceComputerKind.DigitalHybridGnc) ||
                                rawClosingSource is not (ClosingSpeedSource.None or ClosingSpeedSource.MeasuredDoppler or
                                    ClosingSpeedSource.NominalConstant or ClosingSpeedSource.InsOrOpticalExpansion))
                            {
                                throw new InvalidDataException("Invalid ordnance GNC extension section.");
                            }

                            ordnance = ordnance.WithGuidance(ordnance.Guidance!.WithGncExtension(
                                (NavSensorMask)rawNavSensors, rawComputer, rawClosingSource));
                        }

                        if (!finHingeSection.IsEmpty)
                        {
                            if (ordnance.Guidance is null)
                            {
                                throw new InvalidDataException("Fin hinge reference section requires guided ordnance.");
                            }

                            ReadOnlySpan<byte> finHingeBytes = finHingeSection;
                            double finHingeQRefPa = ReadDouble(ref finHingeBytes);
                            if (!double.IsFinite(finHingeQRefPa) || finHingeQRefPa < 0.0)
                            {
                                throw new InvalidDataException("Ordnance fin hinge reference must be finite and non-negative.");
                            }

                            ordnance = ordnance.WithFinHingeQRefPa(finHingeQRefPa);
                        }

                        if (!rcsSection.IsEmpty)
                        {
                            ordnance = ordnance.WithRcs(ReadRcsProfile(ref rcsSection));
                        }

                        if (!mountsSection.IsEmpty)
                        {
                            ordnance = ordnance.WithSensorMounts(ReadSensorMounts(mountsSection));
                        }

                        if (!seekerSection.IsEmpty)
                        {
                            ordnance = ordnance.WithSarhSeeker(ReadSarhSeeker(seekerSection));
                        }

                        if (!irSeekerSection.IsEmpty)
                        {
                            // Section 24 is staged without combining into the ordnance yet: for
                            // Gen 4 it is a provisional baseline until sections 26/27 are read.
                            stagedIrSeeker = ReadIrSeeker(irSeekerSection);
                        }

                        if (!irSeekerDetectorSection.IsEmpty)
                        {
                            if (stagedIrSeeker is null)
                            {
                                throw new InvalidDataException("IR seeker detector section requires an IR seeker definition.");
                            }

                            double ifovRad = IrSeekerDetectorPersistence.Read(irSeekerDetectorSection);
                            stagedIrSeeker = stagedIrSeeker with { IfovRad = ifovRad };
                        }

                        if (!seekerCcmSection.IsEmpty)
                        {
                            if (seekerCcmSection.Length != (7 * sizeof(double)) + sizeof(byte))
                            {
                                throw new InvalidDataException("Incompatible SARH seeker CCM section.");
                            }

                            SarhSeekerSpec? seekerSpec = ordnance.SarhSeeker;
                            if (seekerSpec is null)
                            {
                                throw new InvalidDataException("SARH seeker CCM section requires a SARH seeker definition.");
                            }

                            ReadOnlySpan<byte> ccmBytes = seekerCcmSection;
                            double slb = ReadDouble(ref ccmBytes);
                            double slc = ReadDouble(ref ccmBytes);
                            double leadingEdgeGate = ReadDouble(ref ccmBytes);
                            double rangeRateTol = ReadDouble(ref ccmBytes);
                            double amSensitivity = ReadDouble(ref ccmBytes);
                            double crossEyeScale = ReadDouble(ref ccmBytes);
                            double phaseTol = ReadDouble(ref ccmBytes);
                            byte rawBypass = ccmBytes[0];
                            if (rawBypass > 1)
                            {
                                throw new InvalidDataException("SARH seeker CCM bypass flag must be 0 or 1.");
                            }

                            var ccm = new CcmConfig
                            {
                                SlbGuardRatioLin = slb,
                                SlcNullDepthLin = slc,
                                LeadingEdgeRangeGateM = leadingEdgeGate,
                                RangeRateConsistencyTolMps = rangeRateTol,
                                ConicalScanAmSensitivityRad = amSensitivity,
                                CrossEyeAngleScaleRad = crossEyeScale,
                                CrossEyePhaseAnomalyTolRad = phaseTol,
                                BypassCcmGates = rawBypass == 1,
                            };
                            ordnance = ordnance.WithSarhSeeker(seekerSpec.WithCcm(ccm));
                        }

                        if (!unguidedAeroSection.IsEmpty)
                        {
                            ordnance = ordnance.WithUnguidedCnAlphaPerRad(ReadDouble(ref unguidedAeroSection));
                        }

                        if (!frontEndSection.IsEmpty)
                        {
                            SarhSeekerSpec? seekerForFrontEnd = ordnance.SarhSeeker;
                            if (seekerForFrontEnd is null)
                            {
                                throw new InvalidDataException("SARH seeker front-end section requires a SARH seeker definition.");
                            }

                            ordnance = ordnance.WithSarhSeeker(seekerForFrontEnd.WithFrontEnd(ReadFrontEndSection(frontEndSection)));
                        }

                        if (!thermalSourceSection.IsEmpty)
                        {
                            ordnance = ordnance.WithThermalSource(ReadThermalSource(thermalSourceSection));
                        }

                        if (!iirSeekerSection.IsEmpty)
                        {
                            if (stagedIrSeeker is null)
                            {
                                throw new InvalidDataException("IIR seeker section requires an IR seeker definition.");
                            }

                            stagedIrSeeker = ReadIirSeeker(iirSeekerSection, stagedIrSeeker);
                        }

                        if (stagedIrSeeker is not null)
                        {
                            // Validate the fully assembled baseline + section 26 IFOV + section 27
                            // Gen 4 overlay once, at the end of the role-local IR section chain.
                            ordnance = ordnance.WithIrSeeker(stagedIrSeeker);
                        }

                        ordnances.Add(pack.Key, ordnance);
                        break;
                    case SimDefRole.Ballistic:
                        BallisticDefinition ballistic = ReadBallistic(payload);
                        if (!rcsSection.IsEmpty)
                        {
                            ballistic = ballistic.WithRcs(ReadRcsProfile(ref rcsSection));
                        }

                        if (!mountsSection.IsEmpty)
                        {
                            ballistic = ballistic.WithSensorMounts(ReadSensorMounts(mountsSection));
                        }

                        if (!peakRcsSection.IsEmpty)
                        {
                            ballistic = ballistic.WithPeakRcsM2(ReadDouble(ref peakRcsSection));
                        }

                        if (!chaffObscurationSection.IsEmpty)
                        {
                            ballistic = ballistic.WithChaffObscuration(ReadChaffObscuration(ref chaffObscurationSection));
                        }

                        if (!ballisticThermalSection.IsEmpty)
                        {
                            try
                            {
                                ballistic = ballistic.WithFlareThermal(ReadFlareThermal(ref ballisticThermalSection));
                            }
                            catch (ArgumentException error)
                            {
                                throw new InvalidDataException("Invalid ballistic flare thermal section.", error);
                            }
                        }

                        ballistics.Add(pack.Key, ballistic);
                        break;
                    case SimDefRole.Dlz:
                        dlzTables.Add(pack.Key, ReadDlz(payload));
                        break;
                    case SimDefRole.Radar:
                        RadarDefinition radar = ReadRadar(payload);
                        if (!radarMaxTracksSection.IsEmpty)
                        {
                            int maxTracks = BinaryPrimitives.ReadInt32LittleEndian(radarMaxTracksSection);
                            if (maxTracks < 1 || maxTracks > TrackerAndFusion.MaxTracks)
                            {
                                throw new InvalidDataException("Radar max_tracks is outside the supported range.");
                            }

                            Contracts.ApertureConfig maxTracksAperture = radar.Aperture;
                            WaveformConfig maxTracksWaveform = radar.Waveform;
                            Contracts.RfReceiverSpec maxTracksReceiver = radar.Receiver;
                            Contracts.TrackerConfig maxTracksTracker = radar.Tracker with { MaxTracks = maxTracks };
                            radar = new RadarDefinition(
                                in maxTracksAperture, in maxTracksWaveform, in maxTracksReceiver, in maxTracksTracker,
                                radar.FrontEnd, radar.Ccm);
                        }

                        if (!radarStageSection.IsEmpty)
                        {
                            const int StageBytes = (8 * sizeof(double)) + (2 * sizeof(int)) + 2 + (7 * sizeof(double)) + 1;
                            if (radarStageSection.Length != StageBytes)
                            {
                                throw new InvalidDataException("Incompatible radar front-end/CCM stage section.");
                            }

                            ReadOnlySpan<byte> stage = radarStageSection;
                            FrontEndConfig frontEnd = ReadFrontEndConfig(ref stage);
                            CcmConfig ccm = ReadCcmConfig(ref stage);
                            if (!stage.IsEmpty)
                            {
                                throw new InvalidDataException("Unexpected trailing bytes in radar stage section.");
                            }

                            Contracts.ApertureConfig aperture = radar.Aperture;
                            WaveformConfig waveform = radar.Waveform;
                            Contracts.RfReceiverSpec receiver = radar.Receiver;
                            Contracts.TrackerConfig tracker = radar.Tracker;
                            radar = new RadarDefinition(in aperture, in waveform, in receiver, in tracker, frontEnd, ccm);
                        }

                        if (!radarTrackerSection.IsEmpty)
                        {
                            const int TrackerTierBytes = sizeof(byte) + (2 * sizeof(double));
                            if (radarTrackerSection.Length != TrackerTierBytes)
                            {
                                throw new InvalidDataException("Incompatible radar tracker tier section.");
                            }

                            ReadOnlySpan<byte> tier = radarTrackerSection;
                            byte kindByte = tier[0];
                            tier = tier[1..];
                            double alphaGain = ReadDouble(ref tier);
                            double betaGain = ReadDouble(ref tier);
                            if (kindByte is not ((byte)Contracts.RadarTrackerKind.AlphaBeta or (byte)Contracts.RadarTrackerKind.RawBlip))
                            {
                                throw new InvalidDataException(
                                    "Radar tracker tier section must carry alpha_beta or raw_blip.");
                            }

                            // The encoded section carries concrete gains, never the C# raw-0.0 default
                            // sentinel: the baker emits resolved alpha-beta gains (and zero gains for
                            // raw_blip). Reject a hand-framed zero/partial-zero or out-of-range gain
                            // here so the wire format stays unambiguous.
                            if (kindByte == (byte)Contracts.RadarTrackerKind.AlphaBeta)
                            {
                                if (!IsValidWireAlphaBetaGain(alphaGain) || !IsValidWireAlphaBetaGain(betaGain))
                                {
                                    throw new InvalidDataException(
                                        "Alpha-beta radar tracker tier gains must be finite and within (0, 1].");
                                }
                            }
                            else if (alphaGain != 0.0 || betaGain != 0.0)
                            {
                                throw new InvalidDataException("Raw-blip radar tracker tier gains must be zero.");
                            }

                            Contracts.ApertureConfig tierAperture = radar.Aperture;
                            WaveformConfig tierWaveform = radar.Waveform;
                            Contracts.RfReceiverSpec tierReceiver = radar.Receiver;
                            Contracts.TrackerConfig tierTracker = radar.Tracker with
                            {
                                Kind = (Contracts.RadarTrackerKind)kindByte,
                                AlphaGain = alphaGain,
                                BetaGain = betaGain,
                            };
                            try
                            {
                                TrackerAndFusion.ValidateConfig(in tierTracker);
                            }
                            catch (ArgumentException error)
                            {
                                throw new InvalidDataException("Radar tracker tier gains are invalid for the section kind.", error);
                            }

                            radar = new RadarDefinition(
                                in tierAperture, in tierWaveform, in tierReceiver, in tierTracker, radar.FrontEnd, radar.Ccm);
                        }

                        if (!radarModeProfilesSection.IsEmpty)
                        {
                            RadarModeProfile[] modeProfiles = ReadRadarModeProfiles(radarModeProfilesSection);
                            try
                            {
                                radar = radar.WithModeProfiles(modeProfiles);
                            }
                            catch (ArgumentException error)
                            {
                                throw new InvalidDataException("Radar mode profiles section contains an invalid profile.", error);
                            }
                        }

                        radars.Add(pack.Key, radar);
                        break;
                    case SimDefRole.Rwr:
                        RwrDefinition rwr = ReadRwr(payload);
                        RwrCoverage rwrCov = RwrCoverage.FullSphere;
                        if (!rwrCoverageSection.IsEmpty)
                        {
                            if (rwrCoverageSection.Length != (2 * sizeof(double)) + sizeof(byte))
                            {
                                throw new InvalidDataException("Incompatible RWR elevation coverage section.");
                            }

                            ReadOnlySpan<byte> coverageBytes = rwrCoverageSection;
                            double minEl = ReadDouble(ref coverageBytes);
                            double maxEl = ReadDouble(ref coverageBytes);
                            byte rawHasEl = coverageBytes[0];
                            if (rawHasEl > 1)
                            {
                                throw new InvalidDataException("RWR elevation coverage has-elevation flag must be 0 or 1.");
                            }

                            bool hasEl = rawHasEl == 1;
                            rwrCov = new RwrCoverage(minEl, maxEl, hasEl);
                        }

                        RwrMeasurementQuality rwrQuality = RwrMeasurementQuality.Ideal;
                        if (!rwrQualitySection.IsEmpty)
                        {
                            if (rwrQualitySection.Length != 3 * sizeof(double))
                            {
                                throw new InvalidDataException("Incompatible RWR measurement quality section.");
                            }

                            ReadOnlySpan<byte> qualityBytes = rwrQualitySection;
                            rwrQuality = new RwrMeasurementQuality(
                                ReadDouble(ref qualityBytes),
                                ReadDouble(ref qualityBytes),
                                ReadDouble(ref qualityBytes));
                        }

                        if (!rwrCoverageSection.IsEmpty || !rwrQualitySection.IsEmpty || !frontEndSection.IsEmpty)
                        {
                            Contracts.RfReceiverSpec rwrReceiver = rwr.Receiver;
                            FrontEndConfig? rwrFrontEnd = frontEndSection.IsEmpty ? null : ReadFrontEndSection(frontEndSection);
                            rwr = new RwrDefinition(in rwrReceiver, rwrCov, rwrQuality, rwrFrontEnd);
                        }

                        rwrs.Add(pack.Key, rwr);
                        break;
                    case SimDefRole.EwPod:
                        EwPodDefinition ewPod = ReadEwPod(payload);
                        RwrMeasurementQuality ewQuality = RwrMeasurementQuality.Ideal;
                        if (!rwrQualitySection.IsEmpty)
                        {
                            if (rwrQualitySection.Length != 3 * sizeof(double))
                            {
                                throw new InvalidDataException("Incompatible EW pod measurement quality section.");
                            }

                            ReadOnlySpan<byte> ewQualityBytes = rwrQualitySection;
                            ewQuality = new RwrMeasurementQuality(
                                ReadDouble(ref ewQualityBytes),
                                ReadDouble(ref ewQualityBytes),
                                ReadDouble(ref ewQualityBytes));
                        }

                        Contracts.RfReceiverSpec ewReceiver = ewPod.Receiver;
                        EwPodLimits ewLimits = EwPodLimits.Legacy(in ewReceiver);
                        if (!ewPodLimitsSection.IsEmpty)
                        {
                            if (ewPodLimitsSection.Length != (2 * sizeof(double)) + sizeof(byte) + (3 * sizeof(double)))
                            {
                                throw new InvalidDataException("Incompatible EW pod limits section.");
                            }

                            ReadOnlySpan<byte> limitBytes = ewPodLimitsSection;
                            double fovRad = ReadDouble(ref limitBytes);
                            double holdTimeoutS = ReadDouble(ref limitBytes);
                            byte rawLookThrough = limitBytes[0];
                            if (rawLookThrough > 1)
                            {
                                throw new InvalidDataException("EW pod receive-while-transmitting flag must be 0 or 1.");
                            }

                            limitBytes = limitBytes[1..];
                            var txAntenna = new Contracts.RfAntennaPattern
                            {
                                MainlobeGainLin = ReadDouble(ref limitBytes),
                                SidelobeGainLin = ReadDouble(ref limitBytes),
                                HalfBeamwidthRad = ReadDouble(ref limitBytes),
                            };
                            ewLimits = new EwPodLimits(fovRad, rawLookThrough == 1, holdTimeoutS, txAntenna);
                        }

                        if (!rwrQualitySection.IsEmpty || !ewPodLimitsSection.IsEmpty || !frontEndSection.IsEmpty)
                        {
                            WaveformConfig ewWaveform = ewPod.Waveform;
                            EwJammerParams ewJammer = ewPod.Jammer;
                            FrontEndConfig? ewFrontEnd = frontEndSection.IsEmpty ? null : ReadFrontEndSection(frontEndSection);
                            ewPod = new EwPodDefinition(in ewReceiver, in ewWaveform, in ewJammer, ewQuality, ewLimits, ewFrontEnd);
                        }

                        ewPods.Add(pack.Key, ewPod);
                        break;
                    case SimDefRole.Dircm:
                        dircms.Add(pack.Key, ReadDircm(payload, schema));
                        break;
                    case SimDefRole.Irst:
                        irsts.Add(pack.Key, IrstPersistence.Read(payload, schema));
                        break;
                    case SimDefRole.Maws:
                        mawsSystems.Add(pack.Key, MawsPersistence.Read(payload, schema));
                        break;
                    case SimDefRole.Lwr:
                        lwrs.Add(pack.Key, LwrPersistence.Read(payload, schema));
                        break;
                    default:
                        throw new InvalidDataException("Unsupported production pack role.");
                }
            }
            catch (ArgumentException error)
            {
                throw new InvalidDataException("An asset definition has invalid values.", error);
            }
        }

        byte[] digest = Hash(ordered);
        ulong folded = BinaryPrimitives.ReadUInt64BigEndian(digest) ^
            BinaryPrimitives.ReadUInt64BigEndian(digest.AsSpan(8)) ^
            BinaryPrimitives.ReadUInt64BigEndian(digest.AsSpan(16)) ^
            BinaryPrimitives.ReadUInt64BigEndian(digest.AsSpan(24));
        return new SimDefSet(atmospheres, terrains, airframes, ordnances, ballistics, dlzTables, radars, rwrs, ewPods, dircms, folded, irsts, mawsSystems, lwrs);
    }

    public static byte[] ComputeConfigSetDigest(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> packs) => Hash(Order(packs));

    private static SortedDictionary<string, ReadOnlyMemory<byte>> Order(IReadOnlyDictionary<string, ReadOnlyMemory<byte>> packs)
    {
        var ordered = new SortedDictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        foreach (var pack in packs)
        {
            if (!ordered.TryAdd(NormalizePackPath(pack.Key), pack.Value))
            {
                throw new InvalidDataException("Duplicate normalized pack path.");
            }
        }

        if (ordered.Count == 0)
        {
            throw new InvalidDataException("The pack set is empty.");
        }

        return ordered;
    }

    private static byte[] Hash(SortedDictionary<string, ReadOnlyMemory<byte>> ordered)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> prefix = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(prefix, (uint)ordered.Count);
        sha.AppendData(prefix[..4]);
        foreach (ReadOnlyMemory<byte> pack in ordered.Values)
        {
            BinaryPrimitives.WriteUInt64BigEndian(prefix, (ulong)pack.Length);
            sha.AppendData(prefix);
            sha.AppendData(pack.Span);
        }

        return sha.GetHashAndReset();
    }

    private static ReadOnlySpan<byte> DefinitionPayload(ReadOnlySpan<byte> pack, out SimDefRole role, out ushort schema,
        out ReadOnlySpan<byte> groundEffect, out ReadOnlySpan<byte> gear,
        out ReadOnlySpan<byte> rcsSection, out ReadOnlySpan<byte> mountsSection, out ReadOnlySpan<byte> peakRcsSection,
        out ReadOnlySpan<byte> seekerSection, out ReadOnlySpan<byte> chaffObscurationSection,
        out ReadOnlySpan<byte> unguidedAeroSection, out ReadOnlySpan<byte> rwrCoverageSection,
        out ReadOnlySpan<byte> rwrQualitySection, out ReadOnlySpan<byte> airframePropulsionSection,
        out ReadOnlySpan<byte> ewPodLimitsSection, out ReadOnlySpan<byte> seekerCcmSection,
        out ReadOnlySpan<byte> radarStageSection, out ReadOnlySpan<byte> frontEndSection,
        out ReadOnlySpan<byte> guidanceCapabilitySection, out ReadOnlySpan<byte> radarMaxTracksSection,
        out ReadOnlySpan<byte> finHingeSection, out ReadOnlySpan<byte> radarTrackerSection,
        out ReadOnlySpan<byte> radarModeProfilesSection, out ReadOnlySpan<byte> ballisticThermalSection,
        out ReadOnlySpan<byte> gncExtensionSection, out ReadOnlySpan<byte> irSeekerSection,
        out ReadOnlySpan<byte> thermalSourceSection, out ReadOnlySpan<byte> irSeekerDetectorSection,
        out ReadOnlySpan<byte> iirSeekerSection, out ReadOnlySpan<byte> airframeLateralScheduleSection,
        out ReadOnlySpan<byte> machAeroCorrectionsSection, out ReadOnlySpan<byte> dualRegimePropulsionSection,
        out ReadOnlySpan<byte> maxBatterySection)
    {
        gear = default;
        groundEffect = default;
        rcsSection = default;
        mountsSection = default;
        peakRcsSection = default;
        seekerSection = default;
        chaffObscurationSection = default;
        unguidedAeroSection = default;
        rwrCoverageSection = default;
        rwrQualitySection = default;
        airframePropulsionSection = default;
        ewPodLimitsSection = default;
        seekerCcmSection = default;
        radarStageSection = default;
        frontEndSection = default;
        guidanceCapabilitySection = default;
        radarMaxTracksSection = default;
        finHingeSection = default;
        radarTrackerSection = default;
        radarModeProfilesSection = default;
        ballisticThermalSection = default;
        gncExtensionSection = default;
        irSeekerSection = default;
        thermalSourceSection = default;
        irSeekerDetectorSection = default;
        iirSeekerSection = default;
        airframeLateralScheduleSection = default;
        machAeroCorrectionsSection = default;
        dualRegimePropulsionSection = default;
        maxBatterySection = default;
        if (pack.Length < HeaderSize || pack.Length > MaxPackBytes || !pack[..8].SequenceEqual(Magic) ||
            BinaryPrimitives.ReadUInt16LittleEndian(pack[8..]) != 1 ||
            BinaryPrimitives.ReadUInt32LittleEndian(pack[16..]) != pack.Length - HeaderSize)
        {
            throw new InvalidDataException("Invalid or incompatible pack header.");
        }

        role = (SimDefRole)BinaryPrimitives.ReadUInt16LittleEndian(pack[12..]);
        if (role is not (SimDefRole.Atmosphere or SimDefRole.Terrain or SimDefRole.Airframe or SimDefRole.Ordnance or
            SimDefRole.Ballistic or SimDefRole.Dlz or SimDefRole.Radar or SimDefRole.Rwr or SimDefRole.EwPod or
            SimDefRole.Dircm or SimDefRole.Irst or SimDefRole.Maws or SimDefRole.Lwr))
        {
            throw new InvalidDataException("Unsupported production pack role.");
        }

        int count = BinaryPrimitives.ReadUInt16LittleEndian(pack[14..]);
        int previous = 0;
        ReadOnlySpan<byte> body = pack[HeaderSize..];
        ReadOnlySpan<byte> definition = default;
        schema = 0;
        for (int i = 0; i < count; i++)
        {
            if (body.Length < SectionHeaderSize)
            {
                throw new InvalidDataException("Truncated section header.");
            }

            int id = BinaryPrimitives.ReadUInt16LittleEndian(body);
            int flags = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
            int version = BinaryPrimitives.ReadUInt16LittleEndian(body[4..]);
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(body[8..]);
            if (id <= previous || flags > 1 || version == 0 || BinaryPrimitives.ReadUInt16LittleEndian(body[6..]) != 0 ||
                length > body.Length - SectionHeaderSize)
            {
                throw new InvalidDataException("Invalid section header.");
            }

            ReadOnlySpan<byte> payload = body.Slice(SectionHeaderSize, (int)length);
            if (id == 1)
            {
                if (flags != 1 || (version != 1 &&
                    (role != SimDefRole.Airframe || version is not (2 or 3 or 4 or 5 or 6 or 7 or 8 or 9 or 10)) &&
                    (role != SimDefRole.Ordnance || version != 2) &&
                    (role != SimDefRole.Dircm || version != 2) &&
                    (role != SimDefRole.Maws || version != 2)))
                {
                    throw new InvalidDataException("Incompatible definition section.");
                }

                definition = payload;
                schema = (ushort)version;
            }
            else if (id == 3 && role == SimDefRole.Airframe)
            {
                if (flags != 1 || version != 1 || payload.Length != 12 * sizeof(double))
                {
                    throw new InvalidDataException("Incompatible landing gear section.");
                }

                gear = payload;
            }
            else if (id == 2 && role == SimDefRole.Airframe)
            {
                if (flags != 1 || version != 1 || payload.Length != 2 * sizeof(double))
                {
                    throw new InvalidDataException("Incompatible ground effect section.");
                }

                groundEffect = payload;
            }
            else if (id == 4 && role is (SimDefRole.Airframe or SimDefRole.Ordnance or SimDefRole.Ballistic))
            {
                if (flags != 1 || version != 1 || payload.Length != 3 * sizeof(double))
                {
                    throw new InvalidDataException("Incompatible RCS section.");
                }

                rcsSection = payload;
            }
            else if (id == 5 && role is (SimDefRole.Airframe or SimDefRole.Ordnance or SimDefRole.Ballistic))
            {
                if (flags != 1 || version != 1 || payload.Length < sizeof(uint))
                {
                    throw new InvalidDataException("Incompatible sensor mounts section.");
                }

                mountsSection = payload;
            }
            else if (id == 6 && role == SimDefRole.Ballistic)
            {
                if (flags != 1 || version != 1 || payload.Length != sizeof(double))
                {
                    throw new InvalidDataException("Incompatible ballistic peak RCS section.");
                }

                peakRcsSection = payload;
            }
            else if (id == 7 && role == SimDefRole.Ordnance)
            {
                // Role-local optional ordnance passive SARH seeker section. It is
                // written as a required section (flags=1) so a loader that does not
                // understand SARH rejects the pack instead of silently falling back
                // to launcher-track guidance. Packs without it remain byte-identical.
                if (flags != 1 || version != 1)
                {
                    throw new InvalidDataException("Incompatible ordnance SARH seeker section.");
                }

                seekerSection = payload;
            }
            else if (id == 7 && role == SimDefRole.Ballistic)
            {
                if (flags != 0 || version != 1 || payload.Length != ChaffObscurationParameters.PayloadBytes)
                {
                    throw new InvalidDataException("Incompatible ballistic chaff obscuration section.");
                }

                chaffObscurationSection = payload;
            }
            else if (id == 8 && role == SimDefRole.Ordnance)
            {
                // Optional role-local unguided linear normal-force section (flags=0).
                if (flags != 0 || version != 1 || payload.Length != sizeof(double))
                {
                    throw new InvalidDataException("Incompatible ordnance unguided aero section.");
                }

                unguidedAeroSection = payload;
            }
            else if (id == 9 && role == SimDefRole.Rwr)
            {
                // Optional role-local RWR elevation coverage section (flags=0).
                if (flags != 0 || version != 1 || payload.Length != (2 * sizeof(double)) + sizeof(byte))
                {
                    throw new InvalidDataException("Incompatible RWR elevation coverage section.");
                }

                rwrCoverageSection = payload;
            }
            else if (id == 10 && role is (SimDefRole.Rwr or SimDefRole.EwPod))
            {
                // Optional role-local RWR IFM/PDW measurement quality section (flags=0).
                if (flags != 0 || version != 1 || payload.Length != 3 * sizeof(double))
                {
                    throw new InvalidDataException("Incompatible RWR measurement quality section.");
                }

                rwrQualitySection = payload;
            }
            else if (id == 11 && role == SimDefRole.Airframe)
            {
                // Optional airframe radar-signature metadata section (flags=0): target propulsion kind.
                if (flags != 0 || version != 1 || payload.Length != 1)
                {
                    throw new InvalidDataException("Incompatible airframe radar signature section.");
                }

                airframePropulsionSection = payload;
            }
            else if (id == 12 && role == SimDefRole.EwPod)
            {
                // Optional role-local EW pod limits section (flags=0): FOR, look-through,
                // hold timeout, and separate Tx antenna pattern.
                if (flags != 0 || version != 1 || payload.Length != (2 * sizeof(double)) + sizeof(byte) + (3 * sizeof(double)))
                {
                    throw new InvalidDataException("Incompatible EW pod limits section.");
                }

                ewPodLimitsSection = payload;
            }
            else if (id == 13 && role == SimDefRole.Ordnance)
            {
                // Optional role-local ordnance section 13 (flags=0): per-SARH-seeker CCM thresholds.
                if (flags != 0 || version != 1 || payload.Length != (7 * sizeof(double)) + sizeof(byte))
                {
                    throw new InvalidDataException("Incompatible SARH seeker CCM section.");
                }

                seekerCcmSection = payload;
            }
            else if (id == 14 && role == SimDefRole.Radar)
            {
                // Optional role-local radar stage config section (flags=0): front-end + CCM overrides.
                const int StageBytes = (8 * sizeof(double)) + (2 * sizeof(int)) + 2 + (7 * sizeof(double)) + 1;
                if (flags != 0 || version != 1 || payload.Length != StageBytes)
                {
                    throw new InvalidDataException("Incompatible radar front-end/CCM stage section.");
                }

                radarStageSection = payload;
            }
            else if (id == 15 && (role == SimDefRole.Rwr || role == SimDefRole.EwPod))
            {
                // Optional role-local RWR/EW-pod front-end section (flags=0): eight f64, two i32, two strict u8 bypass flags.
                const int FrontEndBytes = (8 * sizeof(double)) + (2 * sizeof(int)) + 2;
                if (flags != 0 || version != 1 || payload.Length != FrontEndBytes)
                {
                    throw new InvalidDataException("Incompatible RWR/EW-pod front-end section.");
                }

                frontEndSection = payload;
            }
            else if (id == 16 && role == SimDefRole.Ordnance)
            {
                // Optional role-local ordnance section 16 (flags=0): SARH seeker front-end overrides.
                const int FrontEndBytes = (8 * sizeof(double)) + (2 * sizeof(int)) + 2;
                if (flags != 0 || version != 1 || payload.Length != FrontEndBytes)
                {
                    throw new InvalidDataException("Incompatible SARH seeker front-end section.");
                }

                frontEndSection = payload;
            }
            else if (id == 17 && role == SimDefRole.Ordnance)
            {
                // Optional role-local ordnance section 17 (flags=0): modular guidance capabilities.
                if (flags != 0 || version != 1 || payload.Length != 4 + sizeof(double))
                {
                    throw new InvalidDataException("Incompatible ordnance guidance capability section.");
                }

                guidanceCapabilitySection = payload;
            }
            else if (id == 18)
            {
                // Optional role-local radar track-capacity section (flags=0, version=1, one LE i32).
                // Unlike unknown optional sections, id 18 on another role is corrupt, not ignorable.
                if (role != SimDefRole.Radar)
                {
                    throw new InvalidDataException("Radar max-tracks section is only valid for radar packs.");
                }

                if (flags != 0 || version != 1 || payload.Length != sizeof(int))
                {
                    throw new InvalidDataException("Incompatible radar max-tracks section.");
                }

                radarMaxTracksSection = payload;
            }
            else if (id == 19)
            {
                // Optional role-local ordnance section 19 (flags=0, version=1, one LE f64):
                // fin hinge-moment dynamic-pressure reference in Pa. On other roles it is corrupt.
                if (role != SimDefRole.Ordnance)
                {
                    throw new InvalidDataException("Ordnance fin hinge reference section is only valid for ordnance packs.");
                }

                if (flags != 0 || version != 1 || payload.Length != sizeof(double))
                {
                    throw new InvalidDataException("Incompatible ordnance fin hinge reference section.");
                }

                finHingeSection = payload;
            }
            else if (id == 20)
            {
                // Optional role-local radar tracker-tier section 20 (flags=0, version=1, 17 bytes:
                // one tier byte + LE f64 alpha gain + LE f64 beta gain). On other roles it is corrupt.
                if (role != SimDefRole.Radar)
                {
                    throw new InvalidDataException("Radar tracker tier section is only valid for radar packs.");
                }

                if (flags != 0 || version != 1 || payload.Length != sizeof(byte) + (2 * sizeof(double)))
                {
                    throw new InvalidDataException("Incompatible radar tracker tier section.");
                }

                radarTrackerSection = payload;
            }
            else if (id == 21)
            {
                // Optional role-local radar mode profiles section 21 (flags=0, version=1):
                // variable-length per-mode waveform and processing profiles. On other roles it is corrupt.
                if (role != SimDefRole.Radar)
                {
                    throw new InvalidDataException("Radar mode profiles section is only valid for radar packs.");
                }

                if (flags != 0 || version != 1 || payload.IsEmpty)
                {
                    throw new InvalidDataException("Incompatible radar mode profiles section.");
                }

                radarModeProfilesSection = payload;
            }
            else if (id == 22)
            {
                // Optional role-local ballistic section 22 (flags=0, version=1, 11 LE f64):
                // physical flare rise/burn envelope, mass burn, thruster and peak band intensities.
                // On other roles it is corrupt, like sections 18-21.
                if (role != SimDefRole.Ballistic)
                {
                    throw new InvalidDataException("Ballistic flare thermal section is only valid for ballistic packs.");
                }

                if (flags != 0 || version != 1 || payload.Length != FlareThermalParameters.PayloadBytes)
                {
                    throw new InvalidDataException("Incompatible ballistic flare thermal section.");
                }

                ballisticThermalSection = payload;
            }
            else if (id == 23)
            {
                // Optional role-local ordnance section 23 (flags=0, version=1, 6 bytes):
                // installed nav-sensor bitmask (LE u16), guidance-computer kind, closing-speed
                // source and two strict zero reserved bytes. On other roles it is corrupt.
                if (role != SimDefRole.Ordnance)
                {
                    throw new InvalidDataException("Ordnance GNC extension section is only valid for ordnance packs.");
                }

                if (flags != 0 || version != 1 || payload.Length != sizeof(ushort) + 4)
                {
                    throw new InvalidDataException("Incompatible ordnance GNC extension section.");
                }

                gncExtensionSection = payload;
            }
            else if (id == 24)
            {
                // Optional role-local ordnance section 24 (flags=0, version=1): blind IR seeker
                // definition. On other roles it is corrupt.
                if (role != SimDefRole.Ordnance)
                {
                    throw new InvalidDataException("IR seeker section is only valid for ordnance packs.");
                }

                if (flags != 0 || version != 1 || payload.IsEmpty)
                {
                    throw new InvalidDataException("Incompatible IR seeker section.");
                }

                irSeekerSection = payload;
            }
            else if (id == 25)
            {
                // Optional role-local airframe/ordnance section 25 (flags=0, version=1 or 2):
                // static thermal-source template. On other roles it is corrupt.
                if (role is not (SimDefRole.Airframe or SimDefRole.Ordnance))
                {
                    throw new InvalidDataException("Thermal source section is only valid for airframe or ordnance packs.");
                }

                bool validV1 = version == 1 && payload.Length == ThermalSourcePersistence.PayloadBytes;
                bool validV2 = version == 2 && payload.Length == ThermalSourcePersistence.V2PayloadBytes;
                if (flags != 0 || (!validV1 && !validV2))
                {
                    throw new InvalidDataException("Incompatible thermal source section.");
                }

                thermalSourceSection = payload;
            }
            else if (id == 26)
            {
                // Optional role-local ordnance section 26 (flags=0, version=1, 8 bytes): the
                // instantaneous detector IFOV override for an authored IR seeker. Legacy
                // section-24-only packs omit it and load the generation default.
                if (role != SimDefRole.Ordnance)
                {
                    throw new InvalidDataException("IR seeker detector section is only valid for ordnance packs.");
                }

                if (flags != 0 || version != 1 || payload.Length != IrSeekerDetectorPersistence.PayloadBytes)
                {
                    throw new InvalidDataException("Incompatible IR seeker detector section.");
                }

                irSeekerDetectorSection = payload;
            }
            else if (id == 27)
            {
                // Optional role-local ordnance section 27 (flags=0, version=1, 60 bytes):
                // Gen 4 composable IIR capability mask, reserved u16 and seven f64 knobs.
                if (role != SimDefRole.Ordnance)
                {
                    throw new InvalidDataException("IIR seeker section is only valid for ordnance packs.");
                }

                if (flags != 0 || version != 1 || payload.Length != IirSeekerPersistence.PayloadBytes)
                {
                    throw new InvalidDataException("Incompatible IIR seeker section.");
                }

                iirSeekerSection = payload;
            }
            else if (id == 28)
            {
                // Optional airframe section 28 (flags=0, version=1): independent
                // roll/yaw damping gain schedule. Legacy packs omit it and use the
                // pitch gain schedule for lateral damping as before.
                if (role != SimDefRole.Airframe)
                {
                    throw new InvalidDataException("Lateral gain schedule section is only valid for airframe packs.");
                }

                if (flags != 0 || version != 1 || payload.Length < sizeof(uint))
                {
                    throw new InvalidDataException("Incompatible airframe lateral gain schedule section.");
                }

                airframeLateralScheduleSection = payload;
            }
            else if (id == 29)
            {
                // Airframe section 29 (flags=1, version=1): whole-aircraft Mach corrections.
                if (role != SimDefRole.Airframe)
                {
                    throw new InvalidDataException("Mach corrections section is only valid for airframe packs.");
                }

                if (flags != 1 || version != 1 || payload.IsEmpty)
                {
                    throw new InvalidDataException("Incompatible airframe Mach corrections section.");
                }

                machAeroCorrectionsSection = payload;
            }
            else if (id == 30)
            {
                // Airframe section 30 (flags=1, version=1): dual-regime propulsion and TSFC tables.
                if (role != SimDefRole.Airframe)
                {
                    throw new InvalidDataException("Dual-regime propulsion section is only valid for airframe packs.");
                }

                if (flags != 1 || version != 1 || payload.IsEmpty)
                {
                    throw new InvalidDataException("Incompatible dual-regime propulsion section.");
                }

                dualRegimePropulsionSection = payload;
            }
            else if (id == 31)
            {
                // Optional role-local ordnance section 31 (flags=0, version=1, 8 bytes):
                // live battery lifetime in seconds. Omitted means unlimited (legacy).
                if (role != SimDefRole.Ordnance)
                {
                    throw new InvalidDataException("Ordnance battery section is only valid for ordnance packs.");
                }

                if (flags != 0 || version != 1 || payload.Length != sizeof(double))
                {
                    throw new InvalidDataException("Incompatible ordnance battery section.");
                }

                maxBatterySection = payload;
            }
            else if (flags == 1)
            {
                throw new InvalidDataException("Unknown required section.");
            }

            previous = id;
            body = body[(SectionHeaderSize + (int)length)..];
        }

        if (!body.IsEmpty || definition.IsEmpty)
        {
            throw new InvalidDataException("Missing definition or incorrect pack section count.");
        }

        return definition;
    }

    private static OrdnanceDefinition ReadOrdnance(
        ReadOnlySpan<byte> payload,
        ushort schema,
        ReadOnlySpan<byte> guidanceCapabilitySection)
    {
        if (schema is not (1 or 2))
        {
            throw new InvalidDataException("Unsupported ordnance payload schema.");
        }

        if (payload.Length < 10 * sizeof(double) + 2 * sizeof(uint))
        {
            throw new InvalidDataException("Truncated ordnance payload.");
        }

        double launchMass = ReadDouble(ref payload);
        double axialInertia = ReadDouble(ref payload);
        double transverseInertia = ReadDouble(ref payload);
        double area = ReadDouble(ref payload);
        double length = ReadDouble(ref payload);
        double cxK = ReadDouble(ref payload);
        double distFromCmToStab = ReadDouble(ref payload);
        Contracts.Vec3d wdK = ReadVector(ref payload);

        uint curveCount = ReadUInt32(ref payload);
        if (curveCount < 2 || (ulong)curveCount * 2 * sizeof(double) + sizeof(uint) > (ulong)payload.Length)
        {
            throw new InvalidDataException("Invalid ordnance drag curve count.");
        }

        var dragCurve = new OrdnanceDragPoint[curveCount];
        for (int i = 0; i < dragCurve.Length; i++)
        {
            dragCurve[i] = new OrdnanceDragPoint(ReadDouble(ref payload), ReadDouble(ref payload));
        }

        uint stageCount = ReadUInt32(ref payload);
        ulong stageBytes = (ulong)stageCount * 5 * sizeof(double);
        ulong expectedRemaining = schema == 2 ? stageBytes + 20 * sizeof(double) : stageBytes;
        if (expectedRemaining != (ulong)payload.Length)
        {
            throw new InvalidDataException("Invalid ordnance motor stage payload.");
        }

        var stages = new OrdnanceMotorStage[stageCount];
        for (int i = 0; i < stages.Length; i++)
        {
            stages[i] = new OrdnanceMotorStage(
                ReadDouble(ref payload),
                ReadDouble(ref payload),
                ReadDouble(ref payload),
                ReadDouble(ref payload),
                ReadDouble(ref payload));
        }

        OrdnanceGuidanceDefinition? guidance = null;
        if (schema == 2)
        {
            double midcourseHz = ReadDouble(ref payload);
            double terminalHz = ReadDouble(ref payload);
            double pnGain = ReadDouble(ref payload);
            double apnGain = ReadDouble(ref payload);
            double cnAlphaPerRad = ReadDouble(ref payload);
            double cnMax = ReadDouble(ref payload);
            double inducedDragK = ReadDouble(ref payload);
            double finCnPerRad = ReadDouble(ref payload);
            double finArmM = ReadDouble(ref payload);
            double finMaxRad = ReadDouble(ref payload);
            double finRateRadps = ReadDouble(ref payload);
            double tvcMaxRad = ReadDouble(ref payload);
            double tvcRateRadps = ReadDouble(ref payload);
            double tvcArmM = ReadDouble(ref payload);
            double maxAccelMps2 = ReadDouble(ref payload);
            double maxAoaRad = ReadDouble(ref payload);
            double maxRateRadps = ReadDouble(ref payload);
            double handoffConeRad = ReadDouble(ref payload);
            double rateKp = ReadDouble(ref payload);
            double aoaKp = ReadDouble(ref payload);

            OrdnanceNavigationSuite navigationSuite = OrdnanceNavigationSuite.InsGnss;
            OrdnanceGuidanceLaw guidanceLaw = OrdnanceGuidanceLaw.PnApn;
            OrdnanceHandoffMode handoffMode = OrdnanceHandoffMode.OmniscientHobs;
            double nominalClosingSpeedMps = 0.0;
            if (!guidanceCapabilitySection.IsEmpty)
            {
                ReadGuidanceCapabilities(
                    guidanceCapabilitySection,
                    out navigationSuite,
                    out guidanceLaw,
                    out handoffMode,
                    out nominalClosingSpeedMps);
            }

            guidance = new OrdnanceGuidanceDefinition(
                midcourseHz,
                terminalHz,
                pnGain,
                apnGain,
                cnAlphaPerRad,
                cnMax,
                inducedDragK,
                finCnPerRad,
                finArmM,
                finMaxRad,
                finRateRadps,
                tvcMaxRad,
                tvcRateRadps,
                tvcArmM,
                maxAccelMps2,
                maxAoaRad,
                maxRateRadps,
                handoffConeRad,
                rateKp,
                aoaKp,
                navigationSuite,
                guidanceLaw,
                handoffMode,
                nominalClosingSpeedMps);
        }

        return new OrdnanceDefinition(launchMass, axialInertia, transverseInertia, area, length,
            cxK, distFromCmToStab, wdK, dragCurve, stages, guidance);
    }

    private static void ReadGuidanceCapabilities(
        ReadOnlySpan<byte> payload,
        out OrdnanceNavigationSuite navigationSuite,
        out OrdnanceGuidanceLaw guidanceLaw,
        out OrdnanceHandoffMode handoffMode,
        out double nominalClosingSpeedMps)
    {
        byte navigationRaw = payload[0];
        byte lawRaw = payload[1];
        byte handoffRaw = payload[2];
        if (navigationRaw > (byte)OrdnanceNavigationSuite.InsGnss ||
            lawRaw > (byte)OrdnanceGuidanceLaw.PurePursuit ||
            handoffRaw > (byte)OrdnanceHandoffMode.LoblFovOnly ||
            payload[3] != 0)
        {
            throw new InvalidDataException("Invalid ordnance guidance capability enum or reserved byte.");
        }

        ReadOnlySpan<byte> remaining = payload[4..];
        nominalClosingSpeedMps = ReadDouble(ref remaining);
        navigationSuite = (OrdnanceNavigationSuite)navigationRaw;
        guidanceLaw = (OrdnanceGuidanceLaw)lawRaw;
        handoffMode = (OrdnanceHandoffMode)handoffRaw;
    }

    private static SarhSeekerSpec ReadSarhSeeker(ReadOnlySpan<byte> payload)
    {
        // Payload: kind byte, flags byte, RfReceiverSpec (77 bytes), six doubles,
        // rear-reference antenna (three doubles). Reject wrong lengths and all
        // unknown enum/flag values before constructing the immutable spec.
        const int ReceiverBytes = 1 + 4 + 1 + 1 + 1 + 1 + 4 + (5 * sizeof(double)) + (3 * sizeof(double));
        const int ExpectedBytes = 2 + ReceiverBytes + (6 * sizeof(double)) + (3 * sizeof(double));
        if (payload.Length != ExpectedBytes)
        {
            throw new InvalidDataException("Invalid ordnance SARH seeker payload length.");
        }

        var kind = (OrdnanceSeekerKind)ReadByte(ref payload);
        byte flags = ReadByte(ref payload);
        if (kind != OrdnanceSeekerKind.SemiActiveRadar)
        {
            throw new InvalidDataException("Unsupported ordnance SARH seeker kind.");
        }

        if ((flags & ~0x0F) != 0)
        {
            throw new InvalidDataException("Unknown ordnance SARH seeker flag bits.");
        }

        Contracts.RfReceiverSpec receiver;
        try
        {
            receiver = ReadReceiverSpec(ref payload);
        }
        catch (ArgumentOutOfRangeException error)
        {
            throw new InvalidDataException("Invalid ordnance SARH seeker receiver payload.", error);
        }

        double gimbalLimitRad = ReadDouble(ref payload);
        double dopplerGateHalfWidthMps = ReadDouble(ref payload);
        double minClosingSpeedMps = ReadDouble(ref payload);
        double coastDurationS = ReadDouble(ref payload);
        double dropThresholdS = ReadDouble(ref payload);
        double handoffRangeM = ReadDouble(ref payload);
        var rearAntenna = new Contracts.RfAntennaPattern
        {
            MainlobeGainLin = ReadDouble(ref payload),
            SidelobeGainLin = ReadDouble(ref payload),
            HalfBeamwidthRad = ReadDouble(ref payload),
        };
        try
        {
            return new SarhSeekerSpec(
                receiver,
                gimbalLimitRad,
                dopplerGateHalfWidthMps,
                minClosingSpeedMps,
                coastDurationS,
                dropThresholdS,
                (flags & 0x01) != 0,
                (flags & 0x02) != 0,
                (flags & 0x04) != 0,
                handoffRangeM,
                rearAntenna,
                null,
                (flags & 0x08) != 0);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid ordnance SARH seeker definition.", error);
        }
    }

    private static DircmSpec ReadDircm(ReadOnlySpan<byte> payload, ushort schema)
    {
        const int baseBytes = 4 + (11 * sizeof(double));
        const int fineTrackBytes = 1 + (3 * sizeof(double));
        bool hasFineTrackSchema = schema == 2;
        if ((schema != 1 && schema != 2) ||
            (schema == 1 && payload.Length != baseBytes) ||
            (schema == 2 && payload.Length != baseBytes + fineTrackBytes))
        {
            throw new InvalidDataException("Incompatible DIRCM definition payload.");
        }

        byte rawKind = payload[0];
        ushort rawBands = BinaryPrimitives.ReadUInt16LittleEndian(payload[1..]);
        if (payload[3] != 0 || rawKind > (byte)DircmKind.Laser)
        {
            throw new InvalidDataException("Invalid DIRCM kind or reserved byte.");
        }

        ReadOnlySpan<byte> doubles = payload[4..];
        double powerW = ReadDouble(ref doubles);
        double divergenceRad = ReadDouble(ref doubles);
        double jitterSigmaRad = ReadDouble(ref doubles);
        double jitterCorrelationTimeS = ReadDouble(ref doubles);
        double maxSlewRateRadps = ReadDouble(ref doubles);
        double azimuthMinRad = ReadDouble(ref doubles);
        double azimuthMaxRad = ReadDouble(ref doubles);
        double elevationMinRad = ReadDouble(ref doubles);
        double elevationMaxRad = ReadDouble(ref doubles);
        double modulationFrequencyHz = ReadDouble(ref doubles);
        double modulationPhaseOffsetRad = ReadDouble(ref doubles);

        bool hasFineTrack = false;
        double fineTrackFovRad = 0.035;
        double fineTrackMaxRangeM = 8000.0;
        double fineTrackMinIrradianceWm2 = 1e-10;
        if (hasFineTrackSchema)
        {
            if (doubles[0] > 1)
            {
                throw new InvalidDataException("Invalid DIRCM fine-track camera flag.");
            }

            hasFineTrack = doubles[0] == 1;
            doubles = doubles[1..];
            fineTrackFovRad = ReadDouble(ref doubles);
            fineTrackMaxRangeM = ReadDouble(ref doubles);
            fineTrackMinIrradianceWm2 = ReadDouble(ref doubles);
        }

        var spec = new DircmSpec
        {
            Kind = (DircmKind)rawKind,
            EmissionBands = (Contracts.SpectralBandMask)rawBands,
            PowerW = powerW,
            DivergenceRad = divergenceRad,
            JitterSigmaRad = jitterSigmaRad,
            JitterCorrelationTimeS = jitterCorrelationTimeS,
            MaxSlewRateRadps = maxSlewRateRadps,
            AzimuthMinRad = azimuthMinRad,
            AzimuthMaxRad = azimuthMaxRad,
            ElevationMinRad = elevationMinRad,
            ElevationMaxRad = elevationMaxRad,
            ModulationFrequencyHz = modulationFrequencyHz,
            ModulationPhaseOffsetRad = modulationPhaseOffsetRad,
            HasFineTrackCamera = hasFineTrack,
            FineTrackFovRad = fineTrackFovRad,
            FineTrackMaxRangeM = fineTrackMaxRangeM,
            FineTrackMinIrradianceWm2 = fineTrackMinIrradianceWm2,
        };
        try
        {
            spec.Validate();
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid DIRCM definition payload.", error);
        }

        return spec;
    }

    private static IrSeekerSpec ReadIrSeeker(ReadOnlySpan<byte> payload)
    {
        try
        {
            return IrSeekerPersistence.Read(payload);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid IR seeker section.", error);
        }
    }

    private static IrSeekerSpec ReadIirSeeker(ReadOnlySpan<byte> payload, IrSeekerSpec baseline)
    {
        try
        {
            return IirSeekerPersistence.Read(payload, baseline);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid IIR seeker section.", error);
        }
    }

    private static ThermalSourceProfile ReadThermalSource(ReadOnlySpan<byte> payload)
    {
        try
        {
            int version = payload.Length == ThermalSourcePersistence.V2PayloadBytes ? 2 : 1;
            return ThermalSourcePersistence.Read(payload, version);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid thermal source section.", error);
        }
    }

    private static BallisticDefinition ReadBallistic(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 2 + 3 * sizeof(double) + sizeof(uint))
        {
            throw new InvalidDataException("Truncated ballistic payload.");
        }

        var kind = (BallisticKind)payload[0];
        payload = payload[1..];
        double massKg = ReadDouble(ref payload);
        double caliberM = ReadDouble(ref payload);
        double dispersionRad = ReadDouble(ref payload);
        byte hasDecoy = payload[0];
        payload = payload[1..];

        BallisticDecoyParameters? decoy = null;
        if (hasDecoy == 1)
        {
            if (payload.Length < 4 * sizeof(double) + sizeof(uint))
            {
                throw new InvalidDataException("Truncated ballistic decoy payload.");
            }

            decoy = new BallisticDecoyParameters(
                ReadDouble(ref payload),
                ReadDouble(ref payload),
                ReadDouble(ref payload),
                ReadDouble(ref payload));
        }
        else if (hasDecoy != 0)
        {
            throw new InvalidDataException("Invalid ballistic decoy flag.");
        }

        uint curveCount = ReadUInt32(ref payload);
        if (curveCount < 2 || (ulong)curveCount * 2 * sizeof(double) != (ulong)payload.Length)
        {
            throw new InvalidDataException("Invalid ballistic drag curve payload.");
        }

        var cdCurve = new OrdnanceDragPoint[curveCount];
        for (int i = 0; i < cdCurve.Length; i++)
        {
            cdCurve[i] = new OrdnanceDragPoint(ReadDouble(ref payload), ReadDouble(ref payload));
        }

        return new BallisticDefinition(kind, massKg, caliberM, dispersionRad, cdCurve, decoy);
    }

    private static ChaffObscurationParameters ReadChaffObscuration(ref ReadOnlySpan<byte> payload)
    {
        if (payload.Length != ChaffObscurationParameters.PayloadBytes)
        {
            throw new InvalidDataException("Incompatible ballistic chaff obscuration payload length.");
        }

        var obscuration = new ChaffObscurationParameters(
            ReadDouble(ref payload),
            ReadDouble(ref payload),
            ReadDouble(ref payload),
            ReadDouble(ref payload),
            ReadDouble(ref payload),
            ReadDouble(ref payload),
            ReadDouble(ref payload),
            ReadDouble(ref payload));
        obscuration.Validate();
        return obscuration;
    }

    private static FlareThermalParameters ReadFlareThermal(ref ReadOnlySpan<byte> payload)
    {
        if (payload.Length != FlareThermalParameters.PayloadBytes)
        {
            throw new InvalidDataException("Incompatible ballistic flare thermal payload length.");
        }

        var thermal = new FlareThermalParameters(
            ReadDouble(ref payload),
            ReadDouble(ref payload),
            ReadDouble(ref payload),
            ReadDouble(ref payload),
            ReadDouble(ref payload),
            ReadDouble(ref payload),
            ReadDouble(ref payload),
            ReadDouble(ref payload),
            ReadDouble(ref payload),
            ReadDouble(ref payload),
            ReadDouble(ref payload));
        try
        {
            thermal.Validate();
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid ballistic flare thermal parameters.", error);
        }

        return thermal;
    }

    private static DlzTable ReadDlz(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 5 * sizeof(uint))
        {
            throw new InvalidDataException("Truncated DLZ payload.");
        }

        uint n0 = ReadUInt32(ref payload);
        uint n1 = ReadUInt32(ref payload);
        uint n2 = ReadUInt32(ref payload);
        uint n3 = ReadUInt32(ref payload);
        uint n4 = ReadUInt32(ref payload);
        if (n0 < 2 || n1 < 2 || n2 < 2 || n3 < 2 || n4 < 2)
        {
            throw new InvalidDataException("Invalid DLZ axis breakpoint counts.");
        }

        ulong expectedBytes;
        int totalCells;
        try
        {
            ulong axisCount = checked((ulong)n0 + n1 + n2 + n3 + n4);
            ulong cellCount = checked((ulong)n0 * n1 * n2 * n3 * n4);
            if (cellCount > DlzTable.MaxCells)
            {
                throw new InvalidDataException("DLZ cell count exceeds maximum supported size.");
            }

            ulong maxDoubles = (ulong)payload.Length / sizeof(double);
            if (n0 > maxDoubles || n1 > maxDoubles || n2 > maxDoubles || n3 > maxDoubles || n4 > maxDoubles)
            {
                throw new InvalidDataException("Invalid DLZ axis breakpoint counts.");
            }

            expectedBytes = checked(axisCount * sizeof(double) + cellCount * 3 * sizeof(double));
            totalCells = checked((int)cellCount);
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException("DLZ payload dimensions overflow supported bounds.", ex);
        }

        if (expectedBytes != (ulong)payload.Length)
        {
            throw new InvalidDataException("Invalid DLZ payload length.");
        }

        double[] a0 = ReadDoubleArray(ref payload, (int)n0);
        double[] a1 = ReadDoubleArray(ref payload, (int)n1);
        double[] a2 = ReadDoubleArray(ref payload, (int)n2);
        double[] a3 = ReadDoubleArray(ref payload, (int)n3);
        double[] a4 = ReadDoubleArray(ref payload, (int)n4);

        var cells = new DlzRangeBracket[totalCells];
        for (int i = 0; i < cells.Length; i++)
        {
            cells[i] = new DlzRangeBracket(
                ReadDouble(ref payload),
                ReadDouble(ref payload),
                ReadDouble(ref payload));
        }

        return new DlzTable(a0, a1, a2, a3, a4, cells);
    }

    private static double[] ReadDoubleArray(ref ReadOnlySpan<byte> payload, int count)
    {
        var values = new double[count];
        for (int i = 0; i < count; i++)
        {
            values[i] = ReadDouble(ref payload);
        }

        return values;
    }

    private static AtmosphereService ReadAtmosphere(ReadOnlySpan<byte> payload)
    {
        // Origin altitude, seed, gust flag, wind count; wind knots followed by optional gust data.
        if (payload.Length < 24)
        {
            throw new InvalidDataException("Truncated atmosphere definition.");
        }

        double origin = BinaryPrimitives.ReadDoubleLittleEndian(payload);
        ulong seed = BinaryPrimitives.ReadUInt64LittleEndian(payload[8..]);
        uint gustFlag = BinaryPrimitives.ReadUInt32LittleEndian(payload[16..]);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(payload[20..]);
        if (gustFlag > 1 || 24L + 32L * count + 88L * gustFlag != payload.Length)
        {
            throw new InvalidDataException("Invalid atmosphere payload length or flags.");
        }

        payload = payload[24..];
        var knots = new WindKnot[count];
        for (int i = 0; i < knots.Length; i++)
        {
            knots[i] = new WindKnot(ReadDouble(ref payload), ReadVector(ref payload));
        }

        GustField? gust = gustFlag == 0 ? null : new GustField(
            ReadVector(ref payload), ReadVector(ref payload), ReadDouble(ref payload), ReadDouble(ref payload),
            ReadVector(ref payload), seed);
        return new AtmosphereService(origin, knots, gust);
    }

    private static PlanarTerrainService ReadTerrain(ReadOnlySpan<byte> payload)
    {
        if (payload.Length != 65)
        {
            throw new InvalidDataException("Invalid terrain payload length.");
        }

        var bounds = new TerrainBounds(ReadDouble(ref payload), ReadDouble(ref payload),
            ReadDouble(ref payload), ReadDouble(ref payload));
        double height = ReadDouble(ref payload);
        double slopeX = ReadDouble(ref payload);
        double slopeY = ReadDouble(ref payload);
        double roughness = ReadDouble(ref payload);
        return new PlanarTerrainService(bounds, height, slopeX, slopeY, (Contracts.SurfaceMaterialId)payload[0], roughness);
    }

    private static AirframeDefinition ReadTableAirframe(ReadOnlySpan<byte> payload, ReadOnlySpan<byte> lateralSection,
        ReadOnlySpan<byte> machSection, ReadOnlySpan<byte> dualSection)
    {
        if (payload.Length < (8 * sizeof(double)) + 1)
        {
            throw new InvalidDataException("Invalid airframe payload length.");
        }

        double mass = ReadDouble(ref payload);
        Contracts.Vec3d inertia = ReadVector(ref payload);
        double thrust = ReadDouble(ref payload);
        double thrustLagS = ReadDouble(ref payload);
        double productXz = ReadDouble(ref payload);
        double fullProductXz = ReadDouble(ref payload);
        FuelSystem? fuel = null;
        if (ReadFlag(ref payload))
        {
            if (payload.Length < 6 * sizeof(double))
            {
                throw new InvalidDataException("Invalid airframe fuel data length.");
            }

            fuel = ReadFuel(ref payload);
        }

        ThrustTable? thrustTable = ReadFlag(ref payload) ? ReadThrustTable(ref payload) : null;
        AerodynamicTables tables = AerodynamicTables.Read(ref payload);
        ControlSystem? control = ReadFlag(ref payload) ? ReadControl(ref payload, lateralSection) : null;
        if (control is null && !lateralSection.IsEmpty)
        {
            throw new InvalidDataException("Lateral gain schedule section requires a configured control system.");
        }

        if (control is null && !payload.IsEmpty)
        {
            throw new InvalidDataException("Trailing data in the airframe definition.");
        }

        MachAeroCorrections? mach = machSection.IsEmpty ? null : ReadMachAeroCorrections(machSection);
        DualRegimePropulsion? dual = dualSection.IsEmpty ? null : ReadDualRegimePropulsion(dualSection);
        try
        {
            return new AirframeDefinition(mass, inertia, thrust, tables, thrustLagS, fuel, control, thrustTable, productXz,
                fullProductXz, dual, mach);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid airframe definition.", error);
        }
    }

    private static bool ReadFlag(ref ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty || payload[0] > 1)
        {
            throw new InvalidDataException("Invalid airframe flag.");
        }

        bool set = payload[0] == 1;
        payload = payload[1..];
        return set;
    }

    private static AirframeDefinition ReadAirframe(ReadOnlySpan<byte> payload, ushort schema,
        ReadOnlySpan<byte> lateralSection, ReadOnlySpan<byte> machSection, ReadOnlySpan<byte> dualSection)
    {
        if (schema == 10)
        {
            return ReadTableAirframe(payload, lateralSection, machSection, dualSection);
        }

        if (!machSection.IsEmpty)
        {
            throw new InvalidDataException("Whole-aircraft Mach corrections require a table airframe.");
        }

        if (!lateralSection.IsEmpty && schema < 6)
        {
            throw new InvalidDataException("Lateral gain schedule section requires a configured control system.");
        }

        const int massAndThrustBytes = 5 * sizeof(double);
        const int stationBytes = 10 * sizeof(double);
        const int baselineBytes = massAndThrustBytes + 4 * stationBytes;
        if (payload.Length < baselineBytes || (schema == 1 && payload.Length != baselineBytes))
        {
            throw new InvalidDataException("Invalid airframe payload length.");
        }

        double mass = ReadDouble(ref payload);
        Contracts.Vec3d inertia = ReadVector(ref payload);
        double thrust = ReadDouble(ref payload);
        AeroStation wing = ReadStation(ref payload);
        AeroStation horizontal = ReadStation(ref payload);
        AeroStation vertical = ReadStation(ref payload);
        AeroStation fuselage = ReadStation(ref payload);
        if (schema >= 2)
        {
            wing = ReadPolarExtension(ref payload, wing);
            horizontal = ReadPolarExtension(ref payload, horizontal);
            vertical = ReadPolarExtension(ref payload, vertical);
            fuselage = ReadPolarExtension(ref payload, fuselage);
        }

        double horizontalLagS = 0;
        double verticalLagS = 0;
        if (schema == 3)
        {
            if (payload.Length != 2 * sizeof(double))
            {
                throw new InvalidDataException("Invalid airframe tail airflow data length.");
            }

            horizontalLagS = ReadDouble(ref payload);
            verticalLagS = ReadDouble(ref payload);
            if (!(horizontalLagS > 0 || verticalLagS > 0))
            {
                throw new InvalidDataException("At least one tail airflow time constant must be positive in schema 3.");
            }
        }

        double thrustLagS = 0;
        if (schema == 4)
        {
            if (payload.Length != 3 * sizeof(double))
            {
                throw new InvalidDataException("Invalid airframe engine response data length.");
            }

            horizontalLagS = ReadDouble(ref payload);
            verticalLagS = ReadDouble(ref payload);
            thrustLagS = ReadDouble(ref payload);
            if (!(thrustLagS > 0))
            {
                throw new InvalidDataException("The thrust time constant must be positive in schema 4.");
            }
        }

        FuelSystem? fuel = null;
        if (schema == 5)
        {
            if (payload.Length != 9 * sizeof(double))
            {
                throw new InvalidDataException("Invalid airframe fuel data length.");
            }

            horizontalLagS = ReadDouble(ref payload);
            verticalLagS = ReadDouble(ref payload);
            thrustLagS = ReadDouble(ref payload);
            fuel = ReadFuel(ref payload);
        }

        ControlSystem? control = null;
        ThrustTable? thrustTable = null;
        bool totalLift = schema == 8;
        if (schema is 6 or 7 or 8 or 9)
        {
            const int prefixBytes = (3 * sizeof(double)) + 1;
            if (payload.Length < prefixBytes || payload[prefixBytes - 1] > 1)
            {
                throw new InvalidDataException("Invalid airframe control data header.");
            }

            horizontalLagS = ReadDouble(ref payload);
            verticalLagS = ReadDouble(ref payload);
            thrustLagS = ReadDouble(ref payload);
            bool hasFuel = payload[0] == 1;
            payload = payload[1..];
            if (hasFuel)
            {
                if (payload.Length < 6 * sizeof(double))
                {
                    throw new InvalidDataException("Invalid airframe fuel data length.");
                }

                fuel = ReadFuel(ref payload);
            }

            bool hasControl = true;
            if (schema is 7 or 8 or 9)
            {
                if (schema == 9)
                {
                    if (payload.IsEmpty || payload[0] > 1)
                    {
                        throw new InvalidDataException("Invalid airframe induced drag flag.");
                    }

                    totalLift = payload[0] == 1;
                    payload = payload[1..];
                }

                bool hasTable = true;
                if (schema is 8 or 9)
                {
                    if (payload.IsEmpty || payload[0] > 1)
                    {
                        throw new InvalidDataException("Invalid airframe thrust table flag.");
                    }

                    hasTable = payload[0] == 1;
                    payload = payload[1..];
                }

                if (hasTable)
                {
                    thrustTable = ReadThrustTable(ref payload);
                }

                if (payload.IsEmpty || payload[0] > 1)
                {
                    throw new InvalidDataException("Invalid airframe control flag.");
                }

                hasControl = payload[0] == 1;
                payload = payload[1..];
            }

            if (hasControl)
            {
                control = ReadControl(ref payload, lateralSection);
            }
            else if (!lateralSection.IsEmpty)
            {
                throw new InvalidDataException("Lateral gain schedule section requires a configured control system.");
            }
        }

        double productXz = 0;
        double fullProductXz = 0;
        if (schema == 9)
        {
            if (payload.Length != 2 * sizeof(double))
            {
                throw new InvalidDataException("Invalid airframe product of inertia data length.");
            }

            productXz = ReadDouble(ref payload);
            fullProductXz = ReadDouble(ref payload);
        }

        if (!payload.IsEmpty)
        {
            throw new InvalidDataException("Trailing data in the airframe definition.");
        }

        if (totalLift)
        {
            wing = wing with { TotalLiftInducedDrag = true };
            horizontal = horizontal with { TotalLiftInducedDrag = true };
            vertical = vertical with { TotalLiftInducedDrag = true };
        }

        DualRegimePropulsion? dual = dualSection.IsEmpty ? null : ReadDualRegimePropulsion(dualSection);
        try
        {
            return new AirframeDefinition(mass, inertia, thrust, wing, horizontal, vertical, fuselage,
                horizontalLagS, verticalLagS, thrustLagS, fuel, control, thrustTable, productXz, fullProductXz, dual);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid airframe definition.", error);
        }
    }

    private static double[] ReadDoubleArray(ref ReadOnlySpan<byte> bytes, uint count, string error)
    {
        const uint MaximumCount = 4_000_000;
        if (count > MaximumCount || count > (uint)(bytes.Length / sizeof(double)))
        {
            throw new InvalidDataException(error);
        }

        var values = new double[(int)count];
        for (int index = 0; index < values.Length; index++)
        {
            values[index] = ReadDouble(ref bytes);
        }

        return values;
    }

    private static MachAeroCorrections ReadMachAeroCorrections(ReadOnlySpan<byte> payload)
    {
        ReadOnlySpan<byte> bytes = payload;
        byte mask = ReadByte(ref bytes);
        if ((mask & ~0x07) != 0 || (mask & 0x03) == 0)
        {
            throw new InvalidDataException("Invalid airframe Mach corrections flags.");
        }

        bool hasAc = (mask & 0x01) != 0;
        bool hasWave = (mask & 0x02) != 0;
        bool allowStacking = (mask & 0x04) != 0;
        double[] acMachs = [];
        double[] deltaXAc = [];
        double[] deltaCm0 = [];
        if (hasAc)
        {
            uint count = ReadUInt32(ref bytes);
            if (count < 2 || count > 4096)
            {
                throw new InvalidDataException("Invalid airframe Mach AC-shift knot count.");
            }

            acMachs = ReadDoubleArray(ref bytes, count, "Truncated airframe Mach AC-shift section.");
            deltaXAc = ReadDoubleArray(ref bytes, count, "Truncated airframe Mach AC-shift section.");
            deltaCm0 = ReadDoubleArray(ref bytes, count, "Truncated airframe Mach AC-shift section.");
        }

        double[] waveMachs = [];
        double[] waveCls = [];
        double[] deltaCdWave = [];
        if (hasWave)
        {
            uint machCount = ReadUInt32(ref bytes);
            uint clCount = ReadUInt32(ref bytes);
            if (machCount < 2 || machCount > 4096 || clCount < 2 || clCount > 1024)
            {
                throw new InvalidDataException("Invalid airframe wave-drag table shape.");
            }

            long values = (long)machCount * clCount;
            if (values > 4_000_000)
            {
                throw new InvalidDataException("Airframe wave-drag table is too large.");
            }

            waveMachs = ReadDoubleArray(ref bytes, machCount, "Truncated airframe wave-drag section.");
            waveCls = ReadDoubleArray(ref bytes, clCount, "Truncated airframe wave-drag section.");
            deltaCdWave = ReadDoubleArray(ref bytes, (uint)values, "Truncated airframe wave-drag section.");
        }

        if (!bytes.IsEmpty)
        {
            throw new InvalidDataException("Trailing data in the airframe Mach corrections section.");
        }

        try
        {
            return new MachAeroCorrections(acMachs, deltaXAc, deltaCm0, waveMachs, waveCls, deltaCdWave, allowStacking);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid airframe Mach corrections.", error);
        }
    }

    private static DualRegimePropulsion ReadDualRegimePropulsion(ReadOnlySpan<byte> payload)
    {
        ReadOnlySpan<byte> bytes = payload;
        double milThrottle = ReadDouble(ref bytes);
        double abMinFraction = ReadDouble(ref bytes);
        double dryLagUp = ReadDouble(ref bytes);
        double dryLagDown = ReadDouble(ref bytes);
        double abLagUp = ReadDouble(ref bytes);
        double abLagDown = ReadDouble(ref bytes);
        uint machCount = ReadUInt32(ref bytes);
        uint altitudeCount = ReadUInt32(ref bytes);
        if (machCount < 2 || machCount > 4096 || altitudeCount < 2 || altitudeCount > 4096)
        {
            throw new InvalidDataException("Invalid dual-regime propulsion table shape.");
        }

        long expected = (long)machCount * altitudeCount;
        if (expected > 4_000_000)
        {
            throw new InvalidDataException("Dual-regime propulsion tables are too large.");
        }

        int count = (int)expected;
        double[] machs = ReadDoubleArray(ref bytes, machCount, "Truncated dual-regime propulsion section.");
        double[] altitudes = ReadDoubleArray(ref bytes, altitudeCount, "Truncated dual-regime propulsion section.");
        double[] idle = ReadDoubleArray(ref bytes, (uint)count, "Truncated dual-regime propulsion section.");
        double[] mil = ReadDoubleArray(ref bytes, (uint)count, "Truncated dual-regime propulsion section.");
        double[] tsfcDry = ReadDoubleArray(ref bytes, (uint)count, "Truncated dual-regime propulsion section.");
        double[] abMax = [];
        double[] tsfcAb = [];
        if (milThrottle < 1.0)
        {
            abMax = ReadDoubleArray(ref bytes, (uint)count, "Truncated dual-regime propulsion section.");
            tsfcAb = ReadDoubleArray(ref bytes, (uint)count, "Truncated dual-regime propulsion section.");
        }

        if (!bytes.IsEmpty)
        {
            throw new InvalidDataException("Trailing data in the dual-regime propulsion section.");
        }

        try
        {
            return new DualRegimePropulsion(milThrottle, abMinFraction, dryLagUp, dryLagDown, abLagUp, abLagDown,
                altitudes, machs, idle, mil, tsfcDry, abMax, tsfcAb);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid dual-regime propulsion section.", error);
        }
    }

    private static FuelSystem ReadFuel(ref ReadOnlySpan<byte> bytes) =>
        new(ReadDouble(ref bytes), ReadDouble(ref bytes), ReadVector(ref bytes), ReadDouble(ref bytes));

    private static ThrustTable ReadThrustTable(ref ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 2 * sizeof(uint))
        {
            throw new InvalidDataException("Invalid thrust table header.");
        }

        uint rows = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        uint columns = BinaryPrimitives.ReadUInt32LittleEndian(bytes[sizeof(uint)..]);
        bytes = bytes[(2 * sizeof(uint))..];
        // Bound both counts by the remaining bytes before multiplying or allocating.
        long available = bytes.Length / sizeof(double);
        if (rows > available || columns > available || columns + (rows * (columns + 1L)) > available)
        {
            throw new InvalidDataException("Invalid thrust table length.");
        }

        var machs = new double[columns];
        for (int column = 0; column < machs.Length; column++)
        {
            machs[column] = ReadDouble(ref bytes);
        }

        var altitudes = new double[rows];
        var multipliers = new double[(long)rows * columns];
        for (int row = 0; row < altitudes.Length; row++)
        {
            altitudes[row] = ReadDouble(ref bytes);
            for (int column = 0; column < machs.Length; column++)
            {
                multipliers[(row * machs.Length) + column] = ReadDouble(ref bytes);
            }
        }

        return new ThrustTable(altitudes, machs, multipliers);
    }

    private static ControlSystem ReadControl(ref ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> lateralSection)
    {
        const int prefixBytes = 1 + (6 * sizeof(double)) + sizeof(uint);
        if (bytes.Length < prefixBytes)
        {
            throw new InvalidDataException("Invalid airframe control data length.");
        }

        var mode = (ControlMode)bytes[0];
        bytes = bytes[1..];
        Contracts.Vec3d slew = ReadVector(ref bytes);
        Contracts.Vec3d damping = ReadVector(ref bytes);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        bytes = bytes[sizeof(uint)..];
        long lawBytes = mode == ControlMode.Fbw ? 9 * sizeof(double) : 0;
        if (bytes.Length != (2 * sizeof(double) * (long)count) + lawBytes)
        {
            throw new InvalidDataException("Invalid airframe control data length.");
        }

        var schedule = new GainKnot[count];
        for (int index = 0; index < schedule.Length; index++)
        {
            schedule[index] = new GainKnot(ReadDouble(ref bytes), ReadDouble(ref bytes));
        }

        LoadFactorLaw? load = null;
        AlphaLimit? alpha = null;
        if (mode == ControlMode.Fbw)
        {
            load = new LoadFactorLaw(ReadDouble(ref bytes), ReadDouble(ref bytes), ReadDouble(ref bytes),
                ReadDouble(ref bytes), ReadDouble(ref bytes));
            alpha = new AlphaLimit(ReadDouble(ref bytes), ReadDouble(ref bytes), ReadDouble(ref bytes), ReadDouble(ref bytes));
        }

        GainKnot[]? lateral = ReadLateralGainSchedule(lateralSection);
        if (lateral is null)
        {
            return new ControlSystem(mode, slew, damping, schedule, load, alpha);
        }

        try
        {
            return new ControlSystem(mode, slew, damping, schedule, load, alpha, lateral);
        }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("Invalid lateral gain schedule.", error);
        }
    }

    private static GainKnot[]? ReadLateralGainSchedule(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return null;
        }

        if (bytes.Length < sizeof(uint))
        {
            throw new InvalidDataException("Invalid airframe lateral gain schedule section.");
        }

        uint count = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        bytes = bytes[sizeof(uint)..];
        long expected = 2L * sizeof(double) * count;
        if (count < 2 || expected != bytes.Length)
        {
            throw new InvalidDataException("Invalid airframe lateral gain schedule length.");
        }

        var knots = new GainKnot[count];
        for (int index = 0; index < knots.Length; index++)
        {
            knots[index] = new GainKnot(ReadDouble(ref bytes), ReadDouble(ref bytes));
        }

        return knots;
    }

    private static AeroStation ReadPolarExtension(ref ReadOnlySpan<byte> bytes, AeroStation station)
    {
        const int prefixBytes = 1 + sizeof(uint);
        const int tripleBytes = 3 * sizeof(double);
        if (bytes.Length < prefixBytes || bytes[0] > 1)
        {
            throw new InvalidDataException("Invalid airframe polar extension header.");
        }

        bool hasStall = bytes[0] == 1;
        uint machCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes[1..]);
        bytes = bytes[prefixBytes..];
        if (machCount == 1 || (tripleBytes * ((long)machCount + (hasStall ? 1 : 0))) > bytes.Length)
        {
            throw new InvalidDataException("Invalid airframe polar extension length.");
        }

        StallPolar? stall = hasStall
            ? new StallPolar(ReadDouble(ref bytes), ReadDouble(ref bytes), ReadDouble(ref bytes))
            : null;
        MachPolar? mach = null;
        if (machCount != 0)
        {
            var knots = new MachKnot[checked((int)machCount)];
            for (int i = 0; i < knots.Length; i++)
            {
                knots[i] = new MachKnot(ReadDouble(ref bytes), ReadDouble(ref bytes), ReadDouble(ref bytes));
            }

            mach = new MachPolar(knots);
        }

        return station with { Stall = stall, Mach = mach };
    }

    private static AeroStation ReadStation(ref ReadOnlySpan<byte> bytes) =>
        new(ReadVector(ref bytes), ReadDouble(ref bytes), ReadDouble(ref bytes), ReadDouble(ref bytes),
            ReadDouble(ref bytes), ReadDouble(ref bytes), ReadDouble(ref bytes), ReadDouble(ref bytes));

    private static Contracts.Vec3d ReadVector(ref ReadOnlySpan<byte> bytes) =>
        new(ReadDouble(ref bytes), ReadDouble(ref bytes), ReadDouble(ref bytes));

    private static uint ReadUInt32(ref ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4)
        {
            throw new InvalidDataException("Truncated 32-bit integer.");
        }

        uint value = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        bytes = bytes[4..];
        return value;
    }

    private static int ReadInt32(ref ReadOnlySpan<byte> bytes) => unchecked((int)ReadUInt32(ref bytes));

    private static double ReadDouble(ref ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 8)
        {
            throw new InvalidDataException("Truncated 64-bit float.");
        }

        double value = BinaryPrimitives.ReadDoubleLittleEndian(bytes);
        bytes = bytes[8..];
        return value;
    }

    private static bool IsValidWireAlphaBetaGain(double gain) =>
        double.IsFinite(gain) && gain > 0.0 && gain <= 1.0;

    private static byte ReadByte(ref ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 1)
        {
            throw new InvalidDataException("Truncated byte.");
        }

        byte value = bytes[0];
        bytes = bytes[1..];
        return value;
    }

    private static ushort ReadUInt16(ref ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 2)
        {
            throw new InvalidDataException("Truncated 16-bit integer.");
        }

        ushort value = BinaryPrimitives.ReadUInt16LittleEndian(bytes);
        bytes = bytes[2..];
        return value;
    }

    private static Contracts.Quatd ReadQuat(ref ReadOnlySpan<byte> bytes) =>
        new(ReadDouble(ref bytes), ReadDouble(ref bytes), ReadDouble(ref bytes), ReadDouble(ref bytes));

    private static string ReadUtf8String(ref ReadOnlySpan<byte> bytes)
    {
        uint len = ReadUInt32(ref bytes);
        if (len > (uint)bytes.Length || len > 4096u)
        {
            throw new InvalidDataException("Invalid string length.");
        }

        string text = System.Text.Encoding.UTF8.GetString(bytes[..(int)len]);
        bytes = bytes[(int)len..];
        return text;
    }

    private static Contracts.RcsProfile ReadRcsProfile(ref ReadOnlySpan<byte> bytes) =>
        new()
        {
            NoseRcsM2 = ReadDouble(ref bytes),
            BeamRcsM2 = ReadDouble(ref bytes),
            TailRcsM2 = ReadDouble(ref bytes),
        };

    private static SensorMountSpec[] ReadSensorMounts(ReadOnlySpan<byte> bytes)
    {
        uint count = ReadUInt32(ref bytes);
        if (count > 256u)
        {
            throw new InvalidDataException("Too many sensor mounts.");
        }

        var mounts = new SensorMountSpec[(int)count];
        for (int i = 0; i < mounts.Length; i++)
        {
            var kind = (SensorMountKind)ReadByte(ref bytes);
            string assetPath = NormalizePackPath(ReadUtf8String(ref bytes));
            Contracts.Vec3d offset = ReadVector(ref bytes);
            Contracts.Quatd mountToBody = ReadQuat(ref bytes);
            mounts[i] = new SensorMountSpec
            {
                Kind = kind,
                AssetPath = assetPath,
                OffsetBodyM = offset,
                MountToBody = mountToBody,
            };
        }

        if (!bytes.IsEmpty)
        {
            throw new InvalidDataException("Unexpected trailing bytes in sensor mounts section.");
        }

        return mounts;
    }

    private static Contracts.RfAntennaPattern ReadAntennaPattern(ref ReadOnlySpan<byte> bytes) =>
        new()
        {
            MainlobeGainLin = ReadDouble(ref bytes),
            SidelobeGainLin = ReadDouble(ref bytes),
            HalfBeamwidthRad = ReadDouble(ref bytes),
        };

    private static Contracts.RfBand ReadRfBand(ref ReadOnlySpan<byte> bytes)
    {
        uint raw = ReadUInt32(ref bytes);
        if (raw > ushort.MaxValue)
        {
            throw new InvalidDataException("RF band mask exceeds 16-bit range.");
        }

        return (Contracts.RfBand)(ushort)raw;
    }

    private static Contracts.RfEccmCapabilities ReadEccmFlags(ref ReadOnlySpan<byte> bytes)
    {
        uint raw = ReadUInt32(ref bytes);
        if ((raw & ~0x7FFu) != 0u)
        {
            throw new InvalidDataException("Unknown ECCM capability bits.");
        }

        return (Contracts.RfEccmCapabilities)raw;
    }

    private static Contracts.RfReceiverSpec ReadReceiverSpec(ref ReadOnlySpan<byte> bytes) =>
        new()
        {
            Role = (Contracts.RfReceiverRole)ReadByte(ref bytes),
            Passband = ReadRfBand(ref bytes),
            Coherence = (Contracts.RfCoherenceMode)ReadByte(ref bytes),
            AngleTracker = (Contracts.RfAngleTrackerKind)ReadByte(ref bytes),
            Steering = (Contracts.RfSteeringKind)ReadByte(ref bytes),
            Polarization = (Contracts.RfPolarization)ReadByte(ref bytes),
            EccmFlags = ReadEccmFlags(ref bytes),
            CenterFrequencyHz = ReadDouble(ref bytes),
            BandwidthHz = ReadDouble(ref bytes),
            NoiseFigureLin = ReadDouble(ref bytes),
            MinDetectableSignalW = ReadDouble(ref bytes),
            SystemLossLin = ReadDouble(ref bytes),
            Antenna = ReadAntennaPattern(ref bytes),
        };

    private static Contracts.ApertureConfig ReadApertureConfig(ref ReadOnlySpan<byte> bytes) =>
        new()
        {
            Steering = (Contracts.RfSteeringKind)ReadByte(ref bytes),
            AngleTracker = (Contracts.RfAngleTrackerKind)ReadByte(ref bytes),
            Antenna = ReadAntennaPattern(ref bytes),
            AzimuthHalfWidthRad = ReadDouble(ref bytes),
            ElevationHalfWidthRad = ReadDouble(ref bytes),
            BarCount = ReadByte(ref bytes),
            MechanicalSlewRateRadps = ReadDouble(ref bytes),
            DwellBudgetSPerSec = ReadDouble(ref bytes),
            TotalTrModules = ReadUInt16(ref bytes),
            NominalDwellS = ReadDouble(ref bytes),
            RamDwellS = ReadDouble(ref bytes),
            SearchRateHz = ReadDouble(ref bytes),
            TrackRateHz = ReadDouble(ref bytes),
            TerminalSttRateHz = ReadDouble(ref bytes),
        };

    private static WaveformConfig ReadWaveformConfig(ref ReadOnlySpan<byte> bytes) =>
        new()
        {
            Band = ReadRfBand(ref bytes),
            WaveformKind = (Contracts.RfWaveformKind)ReadByte(ref bytes),
            Coherence = (Contracts.RfCoherenceMode)ReadByte(ref bytes),
            PrfRegime = (Contracts.RfPrfRegime)ReadByte(ref bytes),
            Polarization = (Contracts.RfPolarization)ReadByte(ref bytes),
            EccmFlags = ReadEccmFlags(ref bytes),
            CenterFrequencyHz = ReadDouble(ref bytes),
            BandwidthHz = ReadDouble(ref bytes),
            PrfHz = ReadDouble(ref bytes),
            PulseWidthS = ReadDouble(ref bytes),
            HopSetSize = ReadUInt16(ref bytes),
            PeakPowerW = ReadDouble(ref bytes),
            SystemLossLin = ReadDouble(ref bytes),
            Deception = new Contracts.RfDeceptionParams
            {
                RangeOffsetM = ReadDouble(ref bytes),
                DopplerOffsetMps = ReadDouble(ref bytes),
                AmModDepth = ReadDouble(ref bytes),
                CrossEyeGainRatio = ReadDouble(ref bytes),
                CrossEyePhaseRad = ReadDouble(ref bytes),
            },
        };

    private static Contracts.TrackerConfig ReadTrackerConfig(ref ReadOnlySpan<byte> bytes) =>
        new()
        {
            InitM = ReadByte(ref bytes),
            InitN = ReadByte(ref bytes),
            CoastThresholdS = ReadDouble(ref bytes),
            DropThresholdS = ReadDouble(ref bytes),
            GateGamma = ReadDouble(ref bytes),
            DefaultAngleRangeM = ReadDouble(ref bytes),
            AccelDecayTauS = ReadDouble(ref bytes),
            Imm = new Contracts.ImmModelParams
            {
                CvProcessNoiseM2ps3 = ReadDouble(ref bytes),
                CaProcessNoiseM2ps5 = ReadDouble(ref bytes),
                TransitionCvToCv = ReadDouble(ref bytes),
                TransitionCaToCa = ReadDouble(ref bytes),
                InitialVelSigmaMps = ReadDouble(ref bytes),
                InitialAccelSigmaMps2 = ReadDouble(ref bytes),
            },
        };

    private static EwJammerParams ReadJammerParams(ref ReadOnlySpan<byte> bytes) =>
        new()
        {
            CaptureTimeS = ReadDouble(ref bytes),
            RangeWalkOffRateMps = ReadDouble(ref bytes),
            VelocityWalkOffRateMps2 = ReadDouble(ref bytes),
            MaxRangeOffsetM = ReadDouble(ref bytes),
            MaxVelocityOffsetMps = ReadDouble(ref bytes),
            DumpDurationS = ReadDouble(ref bytes),
        };

    private static RadarDefinition ReadRadar(ReadOnlySpan<byte> payload)
    {
        Contracts.ApertureConfig aperture = ReadApertureConfig(ref payload);
        WaveformConfig waveform = ReadWaveformConfig(ref payload);
        Contracts.RfReceiverSpec receiver = ReadReceiverSpec(ref payload);
        Contracts.TrackerConfig tracker = ReadTrackerConfig(ref payload);
        if (!payload.IsEmpty)
        {
            throw new InvalidDataException("Unexpected trailing bytes in radar payload.");
        }

        return new RadarDefinition(in aperture, in waveform, in receiver, in tracker);
    }

    private static RadarModeProfile[] ReadRadarModeProfiles(ReadOnlySpan<byte> section)
    {
        ReadOnlySpan<byte> body = section;
        byte count = ReadByte(ref body);
        if (count < 1 || count > RadarDefinition.MaxModeProfiles)
        {
            throw new InvalidDataException("Radar mode profiles count must be in [1, 32].");
        }

        var profiles = new RadarModeProfile[count];
        for (int i = 0; i < profiles.Length; i++)
        {
            byte modeByte = ReadByte(ref body);
            byte overrideFlags = ReadByte(ref body);
            if (!Enum.IsDefined((Contracts.RfRadarMode)modeByte))
            {
                throw new InvalidDataException("Radar mode profiles section contains an undefined radar mode.");
            }

            if (overrideFlags > 0x07)
            {
                throw new InvalidDataException("Radar mode profiles section contains invalid override flags.");
            }

            WaveformConfig waveform = ReadWaveformConfig(ref body);
            Contracts.RfReceiverSpec receiver = default;
            FrontEndConfig frontEnd = default;
            CcmConfig ccm = default;
            if ((overrideFlags & 0x01) != 0)
            {
                receiver = ReadReceiverSpec(ref body);
            }

            if ((overrideFlags & 0x02) != 0)
            {
                frontEnd = ReadFrontEndConfig(ref body);
            }

            if ((overrideFlags & 0x04) != 0)
            {
                ccm = ReadCcmConfig(ref body);
            }

            profiles[i] = new RadarModeProfile
            {
                Mode = (Contracts.RfRadarMode)modeByte,
                Waveform = waveform,
                HasReceiverOverride = (overrideFlags & 0x01) != 0,
                Receiver = receiver,
                HasFrontEndOverride = (overrideFlags & 0x02) != 0,
                FrontEnd = frontEnd,
                HasCcmOverride = (overrideFlags & 0x04) != 0,
                Ccm = ccm,
            };
        }

        if (!body.IsEmpty)
        {
            throw new InvalidDataException("Unexpected trailing bytes in radar mode profiles section.");
        }

        return profiles;
    }

    private static FrontEndConfig ReadFrontEndSection(ReadOnlySpan<byte> section)
    {
        ReadOnlySpan<byte> body = section;
        FrontEndConfig config = ReadFrontEndConfig(ref body);
        if (!body.IsEmpty)
        {
            throw new InvalidDataException("Unexpected trailing bytes in front-end section.");
        }

        return config;
    }

    private static FrontEndConfig ReadFrontEndConfig(ref ReadOnlySpan<byte> body)
    {
        double pfa = ReadDouble(ref body);
        double mlcHalf = ReadDouble(ref body);
        double blindHalf = ReadDouble(ref body);
        double slope = ReadDouble(ref body);
        double glint = ReadDouble(ref body);
        double lookDown = ReadDouble(ref body);
        double chaffInCell = ReadDouble(ref body);
        double originAlt = ReadDouble(ref body);
        int cfarHalfN = ReadInt32(ref body);
        int nonCohN = ReadInt32(ref body);
        byte bypassCoherent = ReadByte(ref body);
        byte bypassCfar = ReadByte(ref body);
        if (bypassCoherent > 1 || bypassCfar > 1)
        {
            throw new InvalidDataException("Front-end bypass flags must be 0 or 1.");
        }

        return new FrontEndConfig
        {
            FalseAlarmProbabilityPfa = pfa,
            CfarReferenceCellsHalfN = cfarHalfN,
            NonCoherentIntegrationsN = nonCohN,
            MlcNotchHalfWidthMps = mlcHalf,
            BlindSpeedHalfWidthMps = blindHalf,
            MonopulseSlopeKm = slope,
            GlintFactor = glint,
            LookDownClutterSigma0Lin = lookDown,
            ChaffInCellRcsM2 = chaffInCell,
            OriginAltitudeM = originAlt,
            BypassCoherentFilter = bypassCoherent == 1,
            BypassCfarThreshold = bypassCfar == 1,
        };
    }

    private static CcmConfig ReadCcmConfig(ref ReadOnlySpan<byte> body)
    {
        double slb = ReadDouble(ref body);
        double slc = ReadDouble(ref body);
        double leadingEdgeGate = ReadDouble(ref body);
        double rangeRateTol = ReadDouble(ref body);
        double amSensitivity = ReadDouble(ref body);
        double crossEyeScale = ReadDouble(ref body);
        double phaseTol = ReadDouble(ref body);
        byte bypass = ReadByte(ref body);
        if (bypass > 1)
        {
            throw new InvalidDataException("CCM bypass flag must be 0 or 1.");
        }

        return new CcmConfig
        {
            SlbGuardRatioLin = slb,
            SlcNullDepthLin = slc,
            LeadingEdgeRangeGateM = leadingEdgeGate,
            RangeRateConsistencyTolMps = rangeRateTol,
            ConicalScanAmSensitivityRad = amSensitivity,
            CrossEyeAngleScaleRad = crossEyeScale,
            CrossEyePhaseAnomalyTolRad = phaseTol,
            BypassCcmGates = bypass == 1,
        };
    }

    private static RwrDefinition ReadRwr(ReadOnlySpan<byte> payload)
    {
        Contracts.RfReceiverSpec receiver = ReadReceiverSpec(ref payload);
        if (!payload.IsEmpty)
        {
            throw new InvalidDataException("Unexpected trailing bytes in rwr payload.");
        }

        return new RwrDefinition(in receiver);
    }

    private static EwPodDefinition ReadEwPod(ReadOnlySpan<byte> payload)
    {
        Contracts.RfReceiverSpec receiver = ReadReceiverSpec(ref payload);
        WaveformConfig waveform = ReadWaveformConfig(ref payload);
        EwJammerParams jammer = ReadJammerParams(ref payload);
        if (!payload.IsEmpty)
        {
            throw new InvalidDataException("Unexpected trailing bytes in ew_pod payload.");
        }

        return new EwPodDefinition(in receiver, in waveform, in jammer);
    }
}
