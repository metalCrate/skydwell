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
    Ordnance = 4
}

public sealed class SimDefSet
{
    internal SimDefSet(Dictionary<string, AtmosphereService> atmospheres,
        Dictionary<string, PlanarTerrainService> terrains, Dictionary<string, AirframeDefinition> airframes,
        Dictionary<string, OrdnanceDefinition> ordnances, ulong configSetHash)
    {
        Atmospheres = new ReadOnlyDictionary<string, AtmosphereService>(atmospheres);
        Terrains = new ReadOnlyDictionary<string, PlanarTerrainService>(terrains);
        Airframes = new ReadOnlyDictionary<string, AirframeDefinition>(airframes);
        Ordnances = new ReadOnlyDictionary<string, OrdnanceDefinition>(ordnances);
        ConfigSetHash = configSetHash;
    }

    public IReadOnlyDictionary<string, AtmosphereService> Atmospheres { get; }
    public IReadOnlyDictionary<string, PlanarTerrainService> Terrains { get; }
    public IReadOnlyDictionary<string, AirframeDefinition> Airframes { get; }
    public IReadOnlyDictionary<string, OrdnanceDefinition> Ordnances { get; }
    public ulong ConfigSetHash { get; }
}

public static class SimDef
{
    public const int HeaderSize = 20;
    public const int SectionHeaderSize = 12;
    public const int MaxPackBytes = 16 * 1024 * 1024;
    private static readonly SearchValues<char> InvalidPathCharacters = SearchValues.Create("<>:\"|?*");

    public static ReadOnlySpan<byte> Magic => "SKYDEF\r\n"u8;

    public static string NormalizePackPath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string normalized = path.Replace('\\', '/');
        foreach (string part in normalized.Split('/'))
        {
            if (part.Length == 0 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.AsSpan().IndexOfAny(InvalidPathCharacters) >= 0)
            {
                throw new InvalidDataException("A pack path must be a normalized relative file path.");
            }

            foreach (char character in part)
            {
                if (char.IsControl(character))
                {
                    throw new InvalidDataException("A pack path must not contain control characters.");
                }
            }
        }

        return normalized;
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
        foreach (var pack in ordered)
        {
            ReadOnlySpan<byte> payload = DefinitionPayload(pack.Value.Span, out SimDefRole role, out ushort schema,
                out ReadOnlySpan<byte> groundEffect, out ReadOnlySpan<byte> gear);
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
                        AirframeDefinition airframe = ReadAirframe(payload, schema);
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

                        airframes.Add(pack.Key, airframe);
                        break;
                    case SimDefRole.Ordnance:
                        ordnances.Add(pack.Key, ReadOrdnance(payload, schema));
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
        return new SimDefSet(atmospheres, terrains, airframes, ordnances, folded);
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
        out ReadOnlySpan<byte> groundEffect, out ReadOnlySpan<byte> gear)
    {
        gear = default;
        groundEffect = default;
        if (pack.Length < HeaderSize || pack.Length > MaxPackBytes || !pack[..8].SequenceEqual(Magic) ||
            BinaryPrimitives.ReadUInt16LittleEndian(pack[8..]) != 1 ||
            BinaryPrimitives.ReadUInt32LittleEndian(pack[16..]) != pack.Length - HeaderSize)
        {
            throw new InvalidDataException("Invalid or incompatible pack header.");
        }

        role = (SimDefRole)BinaryPrimitives.ReadUInt16LittleEndian(pack[12..]);
        if (role is not (SimDefRole.Atmosphere or SimDefRole.Terrain or SimDefRole.Airframe or SimDefRole.Ordnance))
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
                bool validVersion;
                if (role == SimDefRole.Airframe)
                {
                    validVersion = version is >= 1 and <= 10;
                }
                else if (role == SimDefRole.Ordnance)
                {
                    if (version == 2)
                    {
                        throw new InvalidDataException("Superseded ordnance schema 2.");
                    }

                    validVersion = version is 1 or 3;
                }
                else
                {
                    validVersion = version == 1;
                }

                if (flags != 1 || !validVersion)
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

    private static AirframeDefinition ReadTableAirframe(ReadOnlySpan<byte> payload)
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
        ControlSystem? control = ReadFlag(ref payload) ? ReadControl(ref payload) : null;
        if (control is null && !payload.IsEmpty)
        {
            throw new InvalidDataException("Trailing data in the airframe definition.");
        }

        return new AirframeDefinition(mass, inertia, thrust, tables, thrustLagS, fuel, control, thrustTable, productXz,
            fullProductXz);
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

    private static AirframeDefinition ReadAirframe(ReadOnlySpan<byte> payload, ushort schema)
    {
        if (schema == 10)
        {
            return ReadTableAirframe(payload);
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
                control = ReadControl(ref payload);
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

        return new AirframeDefinition(mass, inertia, thrust, wing, horizontal, vertical, fuselage,
            horizontalLagS, verticalLagS, thrustLagS, fuel, control, thrustTable, productXz, fullProductXz);
    }

    private static OrdnanceDefinition ReadOrdnance(ReadOnlySpan<byte> payload, ushort schema)
    {
        const int prefixBytes = 10 * sizeof(double);
        if (payload.Length < prefixBytes + sizeof(uint))
        {
            throw new InvalidDataException("Invalid ordnance payload length.");
        }

        double mass = ReadDouble(ref payload);
        double inertiaAxial = ReadDouble(ref payload);
        double inertiaTransverse = ReadDouble(ref payload);
        double referenceArea = ReadDouble(ref payload);
        double referenceLength = ReadDouble(ref payload);
        double cxK = ReadDouble(ref payload);
        double distance = ReadDouble(ref payload);
        var damping = new Contracts.Vec3d(ReadDouble(ref payload), ReadDouble(ref payload), ReadDouble(ref payload));
        uint knotCount = BinaryPrimitives.ReadUInt32LittleEndian(payload);
        payload = payload[sizeof(uint)..];
        if (knotCount is < 2 or > OrdnanceDragCurve.MaximumKnots ||
            payload.Length < (long)knotCount * (2 * sizeof(double)))
        {
            throw new InvalidDataException("Invalid ordnance drag curve length.");
        }

        var knots = new OrdnanceDragKnot[knotCount];
        for (int index = 0; index < knots.Length; index++)
        {
            knots[index] = new OrdnanceDragKnot(ReadDouble(ref payload), ReadDouble(ref payload));
        }

        if (payload.IsEmpty || payload[0] > 1)
        {
            throw new InvalidDataException("Invalid ordnance motor flag.");
        }

        bool hasMotor = payload[0] == 1;
        payload = payload[1..];
        OrdnanceMotor? motor = null;
        if (hasMotor)
        {
            if (payload.Length < sizeof(uint))
            {
                throw new InvalidDataException("Invalid ordnance motor data length.");
            }

            uint stageCount = BinaryPrimitives.ReadUInt32LittleEndian(payload);
            payload = payload[sizeof(uint)..];
            long expectedLength = ((long)stageCount * (5 * sizeof(double))) +
                (schema == 3 ? (7 * sizeof(double)) + 1 + (9 * sizeof(double)) : 0);
            if (stageCount is < 1 or > OrdnanceMotor.MaximumStages || payload.Length != expectedLength)
            {
                throw new InvalidDataException("Invalid ordnance motor stage count or length.");
            }

            var stages = new OrdnanceMotorStage[stageCount];
            for (int index = 0; index < stages.Length; index++)
            {
                stages[index] = new OrdnanceMotorStage(ReadDouble(ref payload), ReadDouble(ref payload),
                    ReadDouble(ref payload), ReadDouble(ref payload), ReadDouble(ref payload));
            }

            motor = new OrdnanceMotor(stages);
        }

        OrdnanceAerodynamics? aerodynamics = null;
        OrdnanceGuidance? guidance = null;
        if (schema == 3)
        {
            if (payload.Length != (7 * sizeof(double)) + 1 + (9 * sizeof(double)))
            {
                throw new InvalidDataException("Invalid ordnance schema 3 data length.");
            }

            aerodynamics = new OrdnanceAerodynamics(ReadDouble(ref payload), ReadDouble(ref payload),
                ReadDouble(ref payload), ReadDouble(ref payload), ReadDouble(ref payload), ReadDouble(ref payload),
                ReadDouble(ref payload));
            var mode = (GuidanceMode)payload[0];
            payload = payload[1..];
            guidance = new OrdnanceGuidance(mode, ReadDouble(ref payload), ReadDouble(ref payload),
                ReadDouble(ref payload), ReadDouble(ref payload), ReadDouble(ref payload), ReadDouble(ref payload),
                ReadDouble(ref payload), ReadDouble(ref payload), ReadDouble(ref payload));
        }

        if (!payload.IsEmpty)
        {
            throw new InvalidDataException("Trailing data in the ordnance definition.");
        }

        return new OrdnanceDefinition(mass, inertiaAxial, inertiaTransverse, referenceArea, referenceLength, cxK,
            new OrdnanceDragCurve(knots), distance, damping, motor, guidance, aerodynamics);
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

    private static ControlSystem ReadControl(ref ReadOnlySpan<byte> bytes)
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

        return new ControlSystem(mode, slew, damping, schedule, load, alpha);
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

    private static double ReadDouble(ref ReadOnlySpan<byte> bytes)
    {
        double value = BinaryPrimitives.ReadDoubleLittleEndian(bytes);
        bytes = bytes[8..];
        return value;
    }
}
