using System;
using System.IO;
using SimCore.Contracts;

namespace SimCore;

public sealed partial class SimWorld
{
    public const int MaxTracksPerSlot = 16;
    private const int MaxDwellsPerRadar = 16;

    private static readonly FrontEndConfig DefaultFrontEndConfig = new()
    {
        FalseAlarmProbabilityPfa = 1e-6,
        CfarReferenceCellsHalfN = 8,
        NonCoherentIntegrationsN = 1,
        MlcNotchHalfWidthMps = 25.0,
        BlindSpeedHalfWidthMps = 5.0,
        MonopulseSlopeKm = 1.6,
        GlintFactor = 0.25,
        LookDownClutterSigma0Lin = 1e-3,
        ChaffInCellRcsM2 = 0.0,
        OriginAltitudeM = 0.0,
    };

    private static readonly CcmConfig DefaultCcmConfig = new()
    {
        SlbGuardRatioLin = 4.0,
        SlcNullDepthLin = 0.01,
        LeadingEdgeRangeGateM = 75.0,
        RangeRateConsistencyTolMps = 40.0,
        ConicalScanAmSensitivityRad = 0.1,
        CrossEyeAngleScaleRad = 0.05,
        CrossEyePhaseAnomalyTolRad = 0.3,
    };

    private RadarDefinition?[]? slotRadars;
    private SensorMountSpec[]? slotRadarMounts;
    private RadarCommand[]? slotRadarCommands;
    private ApertureState[]? slotApertureStates;
    private TrackSlot[]? slotTracks;
    private uint[]? slotNextTrackId;

    private RwrDefinition?[]? slotRwrs;
    private SensorMountSpec[]? slotRwrMounts;
    private EwPodDefinition?[]? slotEwPods;
    private SensorMountSpec[]? slotEwPodMounts;
    private EwJammerState[]? slotJammerStates;

    private EntityHandle[]? ordnanceTrackOwners;
    private uint[]? ordnanceTrackIds;
    private uint[]? ordnanceSeekerTrackIds;
    private bool[]? ordnanceUseActiveSeeker;

    private ITerrainService? rfTerrain;
    private string? rfTerrainPath;
    private bool rfTerrainIsDefault;
    private ulong rfCustomTerrainDigest;

    // Pre-allocated scratch / bus buffers (zero heap allocation per tick).
    private RfEmission[]? rfBusEmissions;
    private int rfBusCount;
    private int[]? rfEmittingSlots;
    private ScheduledDwell[]? rfEmittingDwells;
    private int[]? rfEmittingBusIndices;
    private int rfEmittingRadarCount;

    private RfEmission[]? rfFilteredEmissions;
    private RfEmission[]? rfSurvivingEmissions;
    private int[]? rfSurvivingIndices;
    private RfTargetDescriptor[]? rfTargetPool;
    private RfTargetDescriptor[]? rfFilteredTargets;
    private ScheduledDwell[]? rfDwellScratch;
    private DwellRequest[]? rfDwellRequestScratch;
    private RfDetection[]? rfDetectionScratch;
    private CcmOutcome[]? rfCcmOutcomeScratch;

    private void AllocateRfPools(int entityCapacity)
    {
        slotRadars = new RadarDefinition?[entityCapacity];
        slotRadarMounts = new SensorMountSpec[entityCapacity];
        slotRadarCommands = new RadarCommand[entityCapacity];
        slotApertureStates = new ApertureState[entityCapacity];
        slotTracks = new TrackSlot[entityCapacity * MaxTracksPerSlot];
        slotNextTrackId = new uint[entityCapacity];
        for (int i = 0; i < entityCapacity; i++)
        {
            slotNextTrackId[i] = 1;
        }

        slotRwrs = new RwrDefinition?[entityCapacity];
        slotRwrMounts = new SensorMountSpec[entityCapacity];
        slotEwPods = new EwPodDefinition?[entityCapacity];
        slotEwPodMounts = new SensorMountSpec[entityCapacity];
        slotJammerStates = new EwJammerState[entityCapacity];

        ordnanceTrackOwners = new EntityHandle[entityCapacity];
        ordnanceTrackIds = new uint[entityCapacity];
        ordnanceSeekerTrackIds = new uint[entityCapacity];
        ordnanceUseActiveSeeker = new bool[entityCapacity];

        rfTerrain = new PlanarTerrainService(
            new TerrainBounds(-1e9, -1e9, 1e9, 1e9), 0.0, 0.0, 0.0, SurfaceMaterialId.SoilDryFlat, 0.0);
        rfTerrainIsDefault = true;
        rfCustomTerrainDigest = 0UL;

        int busCap = Math.Max(16, entityCapacity * 4);
        rfBusEmissions = new RfEmission[busCap];
        rfEmittingSlots = new int[busCap];
        rfEmittingDwells = new ScheduledDwell[busCap];
        rfEmittingBusIndices = new int[busCap];

        rfFilteredEmissions = new RfEmission[busCap];
        rfSurvivingEmissions = new RfEmission[busCap];
        rfSurvivingIndices = new int[busCap];
        rfTargetPool = new RfTargetDescriptor[entityCapacity];
        rfFilteredTargets = new RfTargetDescriptor[entityCapacity];
        rfDwellScratch = new ScheduledDwell[MaxDwellsPerRadar];
        rfDwellRequestScratch = new DwellRequest[1];
        rfDetectionScratch = new RfDetection[Math.Max(busCap, entityCapacity)];
        rfCcmOutcomeScratch = new CcmOutcome[Math.Max(busCap, entityCapacity)];
    }

    public void SetMultiBodyTerrain(SimDefSet assets, string terrainKey)
    {
        EnsureMultiBody();
        ArgumentNullException.ThrowIfNull(assets);
        string key = SimDef.NormalizePackPath(terrainKey);
        if (!assets.Terrains.TryGetValue(key, out PlanarTerrainService? planar))
        {
            throw new ArgumentException("Unknown terrain config key.", nameof(terrainKey));
        }

        rfTerrain = planar;
        rfTerrainPath = key;
        rfTerrainIsDefault = false;
        rfCustomTerrainDigest = 0UL;
    }

    public void SetMultiBodyTerrain(ITerrainService terrain)
    {
        EnsureMultiBody();
        ArgumentNullException.ThrowIfNull(terrain);
        ulong digest = terrain is PlanarTerrainService
            ? 0UL
            : ComputeCustomTerrainDigest(terrain);
        rfTerrain = terrain;
        rfTerrainPath = null;
        rfTerrainIsDefault = false;
        rfCustomTerrainDigest = digest;
    }

    private static ulong ComputeCustomTerrainDigest(ITerrainService terrain)
    {
        const ulong fnvOffset = 14695981039346656037UL;
        const ulong fnvPrime = 1099511628211UL;
        var visited = new System.Collections.Generic.Dictionary<object, int>(
            System.Collections.Generic.ReferenceEqualityComparer.Instance);
        var stack = new System.Collections.Generic.Stack<(string? FieldName, object? Obj)>();
        stack.Push((null, terrain));
        ulong state = fnvOffset;

        while (stack.Count > 0)
        {
            (string? fieldName, object? obj) = stack.Pop();
            if (fieldName is not null)
            {
                state = HashString(state, fieldName, fnvPrime);
            }

            if (obj is null)
            {
                state = MixU64(state, 0x9E3779B97F4A7C15UL, fnvPrime);
                continue;
            }

            Type type = obj.GetType();
            state = HashString(state, type.FullName ?? type.Name, fnvPrime);

            if (obj is string str)
            {
                state = HashString(state, str, fnvPrime);
                continue;
            }

            if (type.IsEnum)
            {
                ulong enumVal = Enum.GetUnderlyingType(type) == typeof(ulong)
                    ? Convert.ToUInt64(obj, System.Globalization.CultureInfo.InvariantCulture)
                    : unchecked((ulong)Convert.ToInt64(obj, System.Globalization.CultureInfo.InvariantCulture));
                state = MixU64(state, enumVal, fnvPrime);
                continue;
            }

            bool handledPrimitive = true;
            switch (obj)
            {
                case bool b:
                    state = MixU64(state, b ? 1UL : 0UL, fnvPrime);
                    break;
                case byte u8:
                    state = MixU64(state, u8, fnvPrime);
                    break;
                case sbyte i8:
                    state = MixU64(state, unchecked((ulong)(long)i8), fnvPrime);
                    break;
                case short i16:
                    state = MixU64(state, unchecked((ulong)(long)i16), fnvPrime);
                    break;
                case ushort u16:
                    state = MixU64(state, u16, fnvPrime);
                    break;
                case char ch:
                    state = MixU64(state, ch, fnvPrime);
                    break;
                case int i32:
                    state = MixU64(state, unchecked((ulong)(long)i32), fnvPrime);
                    break;
                case uint u32:
                    state = MixU64(state, u32, fnvPrime);
                    break;
                case long i64:
                    state = MixU64(state, unchecked((ulong)i64), fnvPrime);
                    break;
                case ulong u64:
                    state = MixU64(state, u64, fnvPrime);
                    break;
                case float f32:
                    state = MixU64(state, unchecked((uint)BitConverter.SingleToInt32Bits(f32)), fnvPrime);
                    break;
                case double f64:
                    state = MixU64(state, unchecked((ulong)BitConverter.DoubleToInt64Bits(f64)), fnvPrime);
                    break;
                case decimal dec:
                    {
                        Span<int> bits = stackalloc int[4];
                        decimal.GetBits(dec, bits);
                        for (int i = 0; i < 4; i++)
                        {
                            state = MixU64(state, unchecked((uint)bits[i]), fnvPrime);
                        }

                        break;
                    }
                case IntPtr ptr:
                    state = MixU64(state, unchecked((ulong)ptr.ToInt64()), fnvPrime);
                    break;
                case UIntPtr uptr:
                    state = MixU64(state, uptr.ToUInt64(), fnvPrime);
                    break;
                case Type typeObj:
                    state = HashString(state, typeObj.AssemblyQualifiedName ?? typeObj.FullName ?? typeObj.Name, fnvPrime);
                    break;
                case System.Reflection.Pointer:
                    state = MixU64(state, 0x504F494E54455200UL, fnvPrime);
                    break;
                case Delegate del:
                    {
                        Delegate[] list = del.GetInvocationList();
                        state = MixU64(state, unchecked((uint)list.Length), fnvPrime);
                        for (int i = list.Length - 1; i >= 0; i--)
                        {
                            Delegate sub = list[i];
                            stack.Push((null, sub.Method));
                            if (sub.Target is not null)
                            {
                                stack.Push((null, sub.Target));
                            }
                        }

                        break;
                    }
                default:
                    handledPrimitive = false;
                    break;
            }

            if (handledPrimitive)
            {
                continue;
            }

            if (!type.IsValueType)
            {
                if (visited.TryGetValue(obj, out int existingId))
                {
                    state = MixU64(state, 0xA5A5A5A5A5A5A5A5UL, fnvPrime);
                    state = MixU64(state, unchecked((uint)existingId), fnvPrime);
                    continue;
                }

                int newId = visited.Count;
                visited[obj] = newId;
                state = MixU64(state, 0x5555555555555555UL, fnvPrime);
                state = MixU64(state, unchecked((uint)newId), fnvPrime);
            }

            if (obj is System.Reflection.Emit.DynamicMethod dynObj)
            {
                state = HashString(state, dynObj.Name, fnvPrime);
                state = MixU64(state, dynObj.InitLocals ? 1UL : 0UL, fnvPrime);
                stack.Push((null, dynObj.ReturnType));
                System.Reflection.ParameterInfo[] pars = dynObj.GetParameters();
                state = MixU64(state, unchecked((uint)pars.Length), fnvPrime);
                for (int p = 0; p < pars.Length; p++)
                {
                    stack.Push((null, pars[p].ParameterType));
                }

                object? ilGen = typeof(System.Reflection.Emit.DynamicMethod)
                    .GetField("_ilGenerator", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    ?.GetValue(dynObj)
                    ?? typeof(System.Reflection.Emit.DynamicMethod)
                        .GetField("m_ilGenerator", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        ?.GetValue(dynObj);
                object? ilScope = null;
                object? ilLocalSig = null;
                Array? ilExceptions = null;
                int ilExceptionCount = 0;
                if (ilGen is System.Reflection.Emit.ILGenerator ig)
                {
                    int ilLen = ig.ILOffset;
                    state = MixU64(state, unchecked((uint)ilLen), fnvPrime);
                    byte[]? ilStream = null;
                    for (Type? igType = ig.GetType(); igType is not null; igType = igType.BaseType)
                    {
                        const System.Reflection.BindingFlags igf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
                        ilStream ??= (byte[]?)(igType.GetField("m_ILStream", igf)?.GetValue(ig)
                            ?? igType.GetField("_ILStream", igf)?.GetValue(ig));
                        ilScope ??= igType.GetField("m_scope", igf)?.GetValue(ig)
                            ?? igType.GetField("_scope", igf)?.GetValue(ig);
                        ilLocalSig ??= igType.GetField("m_localSignature", igf)?.GetValue(ig)
                            ?? igType.GetField("_localSignature", igf)?.GetValue(ig);
                        ilExceptions ??= (Array?)(igType.GetField("m_exceptions", igf)?.GetValue(ig)
                            ?? igType.GetField("_exceptions", igf)?.GetValue(ig));
                        object? excCountObj = igType.GetField("m_exceptionCount", igf)?.GetValue(ig)
                            ?? igType.GetField("_exceptionCount", igf)?.GetValue(ig);
                        if (excCountObj is int ec)
                        {
                            ilExceptionCount = ec;
                        }
                    }

                    if (ilStream is not null)
                    {
                        int count = Math.Min(ilLen, ilStream.Length);
                        for (int b = 0; b < count; b++)
                        {
                            state ^= ilStream[b];
                            state *= fnvPrime;
                        }
                    }
                }

                object? resolver = typeof(System.Reflection.Emit.DynamicMethod)
                    .GetField("_resolver", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    ?.GetValue(dynObj)
                    ?? typeof(System.Reflection.Emit.DynamicMethod)
                        .GetField("m_resolver", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        ?.GetValue(dynObj);
                object? activeScope = null;
                if (resolver is not null)
                {
                    byte[]? code = null;
                    for (Type? rType = resolver.GetType(); rType is not null && code is null; rType = rType.BaseType)
                    {
                        code = (byte[]?)(rType.GetField("m_code", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly)?.GetValue(resolver)
                            ?? rType.GetField("_code", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly)?.GetValue(resolver));
                    }

                    if (code is not null)
                    {
                        state = MixU64(state, unchecked((uint)code.Length), fnvPrime);
                        for (int b = 0; b < code.Length; b++)
                        {
                            state ^= code[b];
                            state *= fnvPrime;
                        }
                    }

                    byte[]? localSig = null;
                    Array? exceptions = null;
                    for (Type? rType = resolver.GetType(); rType is not null; rType = rType.BaseType)
                    {
                        const System.Reflection.BindingFlags rf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
                        localSig ??= (byte[]?)(rType.GetField("m_localSignature", rf)?.GetValue(resolver) ?? rType.GetField("_localSignature", rf)?.GetValue(resolver));
                        activeScope ??= rType.GetField("m_scope", rf)?.GetValue(resolver) ?? rType.GetField("_scope", rf)?.GetValue(resolver);
                        exceptions ??= (Array?)(rType.GetField("m_exceptions", rf)?.GetValue(resolver) ?? rType.GetField("_exceptions", rf)?.GetValue(resolver));
                    }

                    if (localSig is not null)
                    {
                        stack.Push((null, localSig));
                    }

                    if (exceptions is not null)
                    {
                        stack.Push((null, exceptions));
                    }
                }
                else
                {
                    activeScope = ilScope;
                    if (ilLocalSig is not null)
                    {
                        stack.Push((null, ilLocalSig));
                    }

                    if (ilExceptions is not null && ilExceptionCount > 0)
                    {
                        state = MixU64(state, unchecked((uint)ilExceptionCount), fnvPrime);
                        for (int ex = Math.Min(ilExceptionCount, ilExceptions.Length) - 1; ex >= 0; ex--)
                        {
                            stack.Push((null, ilExceptions.GetValue(ex)));
                        }
                    }
                }

                if (activeScope is not null)
                {
                    System.Collections.IList? tokens = null;
                    for (Type? sType = activeScope.GetType(); sType is not null && tokens is null; sType = sType.BaseType)
                    {
                        const System.Reflection.BindingFlags sf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
                        tokens = (System.Collections.IList?)(sType.GetField("m_tokens", sf)?.GetValue(activeScope) ?? sType.GetField("_tokens", sf)?.GetValue(activeScope));
                    }

                    if (tokens is not null)
                    {
                        state = MixU64(state, unchecked((uint)tokens.Count), fnvPrime);
                        for (int t = tokens.Count - 1; t >= 0; t--)
                        {
                            object? tok = tokens[t];
                            if (tok is RuntimeMethodHandle rmh)
                            {
                                System.Reflection.MethodBase? mb = System.Reflection.MethodBase.GetMethodFromHandle(rmh);
                                if (mb is not null)
                                {
                                    PushMethodMetadata(stack, mb);
                                }
                            }
                            else if (tok is RuntimeTypeHandle rth)
                            {
                                stack.Push((null, Type.GetTypeFromHandle(rth)));
                            }
                            else if (tok is RuntimeFieldHandle rfh)
                            {
                                System.Reflection.FieldInfo fi = System.Reflection.FieldInfo.GetFieldFromHandle(rfh);
                                stack.Push((null, fi));
                            }
                            else if (tok is not null && tok.GetType().Name is "GenericMethodInfo")
                            {
                                Type gt = tok.GetType();
                                const System.Reflection.BindingFlags gf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
                                object? mhObj = gt.GetField("m_methodHandle", gf)?.GetValue(tok) ?? gt.GetField("_methodHandle", gf)?.GetValue(tok);
                                object? ctxObj = gt.GetField("m_context", gf)?.GetValue(tok) ?? gt.GetField("_context", gf)?.GetValue(tok);
                                if (mhObj is RuntimeMethodHandle gmh && ctxObj is RuntimeTypeHandle gctx)
                                {
                                    System.Reflection.MethodBase? mb = System.Reflection.MethodBase.GetMethodFromHandle(gmh, gctx);
                                    if (mb is not null)
                                    {
                                        PushMethodMetadata(stack, mb);
                                    }
                                }
                            }
                            else if (tok is not null && tok.GetType().Name is "GenericFieldInfo")
                            {
                                Type gt = tok.GetType();
                                const System.Reflection.BindingFlags gf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
                                object? fhObj = gt.GetField("m_fieldHandle", gf)?.GetValue(tok) ?? gt.GetField("_fieldHandle", gf)?.GetValue(tok);
                                object? ctxObj = gt.GetField("m_context", gf)?.GetValue(tok) ?? gt.GetField("_context", gf)?.GetValue(tok);
                                if (fhObj is RuntimeFieldHandle gfh && ctxObj is RuntimeTypeHandle gctx)
                                {
                                    System.Reflection.FieldInfo fi = System.Reflection.FieldInfo.GetFieldFromHandle(gfh, gctx);
                                    stack.Push((null, fi));
                                }
                            }
                            else if (tok is null or string or byte[] or System.Reflection.MethodBase or System.Reflection.FieldInfo or System.Reflection.Emit.SignatureHelper)
                            {
                                stack.Push((null, tok));
                            }
                        }
                    }
                }

                continue;
            }

            if (obj is System.Reflection.MethodBase mbObj)
            {
                PushMethodMetadata(stack, mbObj);
                continue;
            }

            if (obj is System.Reflection.FieldInfo fiObj)
            {
                stack.Push((null, fiObj.DeclaringType));
                stack.Push((null, fiObj.Name));
                stack.Push((null, fiObj.MetadataToken));
                stack.Push((null, fiObj.FieldType));
                continue;
            }

            if (obj is System.Reflection.MemberInfo miObj)
            {
                stack.Push((null, miObj.DeclaringType));
                stack.Push((null, miObj.Name));
                stack.Push((null, miObj.MetadataToken));
                continue;
            }

            if (obj is System.Reflection.Emit.SignatureHelper sigObj)
            {
                stack.Push((null, sigObj.GetSignature()));
                continue;
            }

            if (obj is System.Reflection.Assembly asmObj)
            {
                state = HashString(state, asmObj.FullName ?? asmObj.GetName().Name ?? string.Empty, fnvPrime);
                state = MixU64(state, asmObj.IsDynamic ? 1UL : 0UL, fnvPrime);
                if (!asmObj.IsDynamic)
                {
                    state = HashString(state, asmObj.Location, fnvPrime);
                    state = MixU64(state, unchecked((uint)asmObj.ManifestModule.MDStreamVersion), fnvPrime);
                    state = MixU64(state, unchecked((uint)asmObj.GetTypes().Length), fnvPrime);
                }
                else
                {
                    state = HashString(state, asmObj.ManifestModule.ScopeName, fnvPrime);
                }

                if (asmObj.EntryPoint is not null)
                {
                    stack.Push((null, asmObj.EntryPoint));
                }

                continue;
            }

            if (obj is System.Reflection.Module modObj)
            {
                state = HashString(state, modObj.ScopeName, fnvPrime);
                state = MixU64(state, unchecked((uint)modObj.MetadataToken), fnvPrime);
                state = HashString(state, modObj.Assembly.FullName ?? string.Empty, fnvPrime);
                if (!modObj.Assembly.IsDynamic)
                {
                    state = HashString(state, modObj.ModuleVersionId.ToString("N"), fnvPrime);
                }

                continue;
            }

            if (obj is System.Reflection.ParameterInfo paramObj)
            {
                stack.Push((null, paramObj.Member));
                stack.Push((null, paramObj.MetadataToken));
                stack.Push((null, (int)paramObj.Attributes));
                stack.Push((null, paramObj.Name));
                stack.Push((null, paramObj.Position));
                stack.Push((null, paramObj.ParameterType));
                continue;
            }

            if (type.IsValueType &&
                Attribute.GetCustomAttribute(type, typeof(System.Runtime.CompilerServices.InlineArrayAttribute)) is System.Runtime.CompilerServices.InlineArrayAttribute inlineAttr)
            {
                System.Reflection.FieldInfo[] inlineFields = type.GetFields(
                    System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.DeclaredOnly);
                if (inlineFields.Length == 1)
                {
                    state = MixU64(state, unchecked((uint)inlineAttr.Length), fnvPrime);
                    object?[] elements = ExtractInlineArrayElements(obj, type, inlineFields[0].FieldType, inlineAttr.Length);
                    for (int i = elements.Length - 1; i >= 0; i--)
                    {
                        stack.Push((null, elements[i]));
                    }

                    continue;
                }
            }

            if (obj is Array arr)
            {
                state = MixU64(state, unchecked((uint)arr.Rank), fnvPrime);
                state = MixU64(state, unchecked((uint)arr.Length), fnvPrime);
                for (int d = 0; d < arr.Rank; d++)
                {
                    state = MixU64(state, unchecked((uint)arr.GetLowerBound(d)), fnvPrime);
                    state = MixU64(state, unchecked((uint)arr.GetLength(d)), fnvPrime);
                }

                if (arr.Length > 0)
                {
                    object?[] flat = new object?[arr.Length];
                    int idx = 0;
                    foreach (object? item in arr)
                    {
                        flat[idx++] = item;
                    }

                    for (int i = flat.Length - 1; i >= 0; i--)
                    {
                        stack.Push((null, flat[i]));
                    }
                }

                continue;
            }

            for (Type? cur = type; cur is not null && cur != typeof(object); cur = cur.BaseType)
            {
                System.Reflection.FieldInfo[] fields = cur.GetFields(
                    System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.DeclaredOnly);
                Array.Sort(fields, static (a, b) => string.CompareOrdinal(a.Name, b.Name));
                for (int i = fields.Length - 1; i >= 0; i--)
                {
                    if (type.IsValueType && fields[i].FieldType == type)
                    {
                        continue;
                    }

                    stack.Push((fields[i].Name, fields[i].GetValue(obj)));
                }
            }
        }

        return state;

        static object?[] ExtractInlineArrayElements(object boxed, Type structType, Type elemType, int length)
        {
            System.Reflection.MethodInfo? method = typeof(SimWorld)
                .GetMethod(nameof(ExtractInlineArrayElementsCore), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            System.Reflection.MethodInfo generic = method!.MakeGenericMethod(structType, elemType);
            return (object?[])generic.Invoke(null, [boxed, length])!;
        }

        static void PushMethodMetadata(
            System.Collections.Generic.Stack<(string? FieldName, object? Obj)> s,
            System.Reflection.MethodBase mb)
        {
            s.Push((null, mb.DeclaringType));
            s.Push((null, mb.Name));
            if (mb is not System.Reflection.Emit.DynamicMethod)
            {
                s.Push((null, mb.MetadataToken));
            }

            System.Reflection.ParameterInfo[] p = mb.GetParameters();
            s.Push((null, p.Length));
            for (int i = 0; i < p.Length; i++)
            {
                s.Push((null, p[i].ParameterType));
            }

            if (mb.IsGenericMethod)
            {
                Type[] ga = mb.GetGenericArguments();
                s.Push((null, ga.Length));
                for (int i = 0; i < ga.Length; i++)
                {
                    s.Push((null, ga[i]));
                }
            }
        }

        static ulong HashString(ulong state, string s, ulong prime)
        {
            state = MixU64(state, unchecked((uint)s.Length), prime);
            for (int i = 0; i < s.Length; i++)
            {
                state ^= s[i];
                state *= prime;
            }

            return state;
        }

        static ulong MixU64(ulong state, ulong value, ulong prime)
        {
            for (int b = 0; b < 8; b++)
            {
                state ^= (value >> (b * 8)) & 0xFFUL;
                state *= prime;
            }

            return state;
        }
    }

    private static object?[] ExtractInlineArrayElementsCore<TStruct, TElem>(object boxed, int length)
        where TStruct : struct
    {
        ref TStruct unboxed = ref System.Runtime.CompilerServices.Unsafe.Unbox<TStruct>(boxed);
        ReadOnlySpan<TElem> span = System.Runtime.InteropServices.MemoryMarshal.CreateReadOnlySpan(
            ref System.Runtime.CompilerServices.Unsafe.As<TStruct, TElem>(ref unboxed),
            length);
        object?[] result = new object?[length];
        for (int i = 0; i < length; i++)
        {
            result[i] = span[i];
        }

        return result;
    }

    public void SetRadarCommand(EntityHandle handle, in RadarCommand command)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(handle) || slotRadars![handle.Index] is null)
        {
            throw new ArgumentException("Handle does not reference a live entity with a mounted radar.", nameof(handle));
        }

        if (!Enum.IsDefined(command.Mode) ||
            !double.IsFinite(command.AzimuthCenterRad) ||
            !double.IsFinite(command.ElevationTiltRad) ||
            !double.IsFinite(command.AzimuthHalfWidthRad) || command.AzimuthHalfWidthRad < 0.0 || command.AzimuthHalfWidthRad > Math.PI)
        {
            throw new ArgumentOutOfRangeException(nameof(command));
        }

        slotRadarCommands![handle.Index] = command;
    }

    public void BindOrdnanceToLauncherTrack(EntityHandle ordnanceHandle, EntityHandle launcherHandle, uint trackId)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(ordnanceHandle) || slotKind![ordnanceHandle.Index] != SimEntityKind.Ordnance ||
            ordnanceSetups![ordnanceHandle.Index]?.Definition.Guidance is null)
        {
            throw new ArgumentException("Handle does not reference a live guided ordnance.", nameof(ordnanceHandle));
        }

        if (!Entities.IsAlive(launcherHandle) || slotRadars![launcherHandle.Index] is null)
        {
            throw new ArgumentException("Launcher handle does not reference a live entity with a radar.", nameof(launcherHandle));
        }

        if (trackId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(trackId), "Track ID must be non-zero.");
        }

        ordnanceTrackOwners![ordnanceHandle.Index] = launcherHandle;
        ordnanceTrackIds![ordnanceHandle.Index] = trackId;
    }

    public void SetOrdnanceActiveSeeker(EntityHandle ordnanceHandle, bool active, uint seekerTrackId = 0)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(ordnanceHandle) || slotKind![ordnanceHandle.Index] != SimEntityKind.Ordnance ||
            ordnanceSetups![ordnanceHandle.Index]?.Definition.Guidance is null)
        {
            throw new ArgumentException("Handle does not reference a live guided ordnance.", nameof(ordnanceHandle));
        }

        if (active && slotRadars![ordnanceHandle.Index] is null)
        {
            throw new ArgumentException("Ordnance does not have an onboard radar mounted.", nameof(ordnanceHandle));
        }

        ordnanceUseActiveSeeker![ordnanceHandle.Index] = active;
        ordnanceSeekerTrackIds![ordnanceHandle.Index] = active ? seekerTrackId : 0u;
    }

    public bool TryGetJammerState(EntityHandle handle, out EwJammerState stateOut)
    {
        if (isMultiBody && Entities.IsAlive(handle) && slotEwPods![handle.Index] is not null)
        {
            stateOut = slotJammerStates![handle.Index];
            return true;
        }

        stateOut = default;
        return false;
    }

    public bool TryGetRadarTrackEstimate(EntityHandle radarOwner, uint trackId, double queryTimeS, out OrdnanceTrackEstimate estimate)
    {
        if (isMultiBody && Entities.IsAlive(radarOwner) && slotRadars![radarOwner.Index] is { } radarDef && !IsRadarDisabled((int)radarOwner.Index))
        {
            int trackBase = (int)radarOwner.Index * MaxTracksPerSlot;
            TrackerConfig trackerCfg = radarDef.Tracker;
            estimate = TrackerAndFusion.QueryOrdnanceTrackEstimate(
                slotTracks.AsSpan(trackBase, MaxTracksPerSlot),
                trackId,
                queryTimeS,
                in trackerCfg);
            return estimate.Valid;
        }

        estimate = default;
        return false;
    }

    public int GetActiveRadarTracks(EntityHandle radarOwner, Span<TrackSlot> destination)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(radarOwner) || slotRadars![radarOwner.Index] is null || IsRadarDisabled((int)radarOwner.Index))
        {
            return 0;
        }

        int trackBase = (int)radarOwner.Index * MaxTracksPerSlot;
        int written = 0;
        for (int i = 0; i < MaxTracksPerSlot && written < destination.Length; i++)
        {
            if (slotTracks![trackBase + i].State != TrackLifecycleState.Dropped)
            {
                destination[written++] = slotTracks[trackBase + i];
            }
        }

        return written;
    }

    private static void ResolveMounts(
        SimDefSet assets,
        System.Collections.Generic.IReadOnlyList<SensorMountSpec> mounts,
        out RadarDefinition? radar,
        out SensorMountSpec radarMount,
        out RwrDefinition? rwr,
        out SensorMountSpec rwrMount,
        out EwPodDefinition? ewPod,
        out SensorMountSpec ewMount)
    {
        radar = null;
        radarMount = default;
        rwr = null;
        rwrMount = default;
        ewPod = null;
        ewMount = default;
        for (int i = 0; i < mounts.Count; i++)
        {
            SensorMountSpec m = mounts[i];
            string path = SimDef.NormalizePackPath(m.AssetPath);
            switch (m.Kind)
            {
                case SensorMountKind.Radar:
                    if (radar is not null)
                    {
                        throw new ArgumentException("Duplicate radar mount on single entity.", nameof(mounts));
                    }

                    if (!assets.Radars.TryGetValue(path, out RadarDefinition? r))
                    {
                        throw new ArgumentException("Mounted radar asset not found in SimDefSet.", nameof(assets));
                    }

                    radar = r;
                    radarMount = m;
                    break;
                case SensorMountKind.Rwr:
                    if (rwr is not null)
                    {
                        throw new ArgumentException("Duplicate RWR mount on single entity.", nameof(mounts));
                    }

                    if (!assets.Rwrs.TryGetValue(path, out RwrDefinition? rwrDef))
                    {
                        throw new ArgumentException("Mounted RWR asset not found in SimDefSet.", nameof(assets));
                    }

                    rwr = rwrDef;
                    rwrMount = m;
                    break;
                case SensorMountKind.EwPod:
                    if (ewPod is not null)
                    {
                        throw new ArgumentException("Duplicate EW pod mount on single entity.", nameof(mounts));
                    }

                    if (!assets.EwPods.TryGetValue(path, out EwPodDefinition? ewDef))
                    {
                        throw new ArgumentException("Mounted EW pod asset not found in SimDefSet.", nameof(assets));
                    }

                    ewPod = ewDef;
                    ewMount = m;
                    break;
            }
        }
    }

    private static Quatd MultiplyQuat(Quatd a, Quatd b) => new(
        (a.W * b.X) + (a.X * b.W) + (a.Y * b.Z) - (a.Z * b.Y),
        (a.W * b.Y) - (a.X * b.Z) + (a.Y * b.W) + (a.Z * b.X),
        (a.W * b.Z) + (a.X * b.Y) - (a.Y * b.X) + (a.Z * b.W),
        (a.W * b.W) - (a.X * b.X) - (a.Y * b.Y) - (a.Z * b.Z));

    private static Quatd QuatFromAzEl(double azRad, double elRad)
    {
        double halfAz = azRad * 0.5;
        double halfEl = -elRad * 0.5;
        Quatd qz = new(0.0, 0.0, Math.Sin(halfAz), Math.Cos(halfAz));
        Quatd qy = new(0.0, Math.Sin(halfEl), 0.0, Math.Cos(halfEl));
        return MultiplyQuat(qz, qy);
    }

    private static void ComputeSensorPose(Vec3d platformPosM, Quatd platformBodyToWorld, in SensorMountSpec mount, out Vec3d sensorPosM, out Quatd sensorToWorld)
    {
        if (mount.AssetPath is null)
        {
            sensorPosM = platformPosM;
            sensorToWorld = platformBodyToWorld;
            return;
        }

        Vec3d worldOff = FrameRotation.Rotate(platformBodyToWorld, mount.OffsetBodyM);
        sensorPosM = new Vec3d(platformPosM.X + worldOff.X, platformPosM.Y + worldOff.Y, platformPosM.Z + worldOff.Z);
        sensorToWorld = MultiplyQuat(platformBodyToWorld, mount.MountToBody);
    }

    private bool TryGetSlotKinematics(int slot, out Vec3d posM, out Vec3d velMps, out Quatd bodyToWorld)
    {
        switch (slotKind![slot])
        {
            case SimEntityKind.Airframe:
                if ((airframeKills![slot] & SubsystemKills.AirframeDestroyed) != 0)
                {
                    posM = default;
                    velMps = default;
                    bodyToWorld = default;
                    return false;
                }

                posM = airframeStates![slot].PositionM;
                velMps = airframeStates[slot].VelocityMps;
                bodyToWorld = airframeStates[slot].BodyToWorld;
                return true;

            case SimEntityKind.Ordnance:
                posM = ordnanceStates![slot].PositionM;
                velMps = ordnanceStates[slot].VelocityMps;
                bodyToWorld = ordnanceStates[slot].BodyToWorld;
                return true;

            case SimEntityKind.Ballistic:
                posM = ballisticStates![slot].PositionM;
                velMps = ballisticStates[slot].VelocityMps;
                bodyToWorld = new Quatd(0.0, 0.0, 0.0, 1.0);
                return true;

            default:
                posM = default;
                velMps = default;
                bodyToWorld = default;
                return false;
        }
    }

    internal OrdnanceTrackEstimate GetOrdnanceTrackForTest(EntityHandle ordnanceHandle) =>
        ordnanceTracks![ordnanceHandle.Index];

    private bool IsRadarDisabled(int slot) =>
        slotKind![slot] == SimEntityKind.Airframe &&
        (airframeKills![slot] & (SubsystemKills.RadarOffline | SubsystemKills.AirframeDestroyed)) != 0;

    private bool IsEwDisabled(int slot) =>
        slotKind![slot] == SimEntityKind.Airframe && (airframeKills![slot] & SubsystemKills.EwOffline) != 0;

    private void PublishMultiBodySignalBuses()
    {
        rfBusCount = 0;
        rfEmittingRadarCount = 0;
        int capacity = Entities.Generations.Length;
        double simTimeS = Tick * Dt;

        // Barrier 1: Radar ApertureScheduler + WaveformEmitter -> shared RfEmission bus.
        for (int i = 0; i < capacity; i++)
        {
            if (!Entities.Occupied[i] || pendingDespawn![i] || slotRadars![i] is not { } radar || IsRadarDisabled(i))
            {
                continue;
            }

            RadarCommand cmd = slotRadarCommands![i];
            if (!cmd.PowerOn || !TryGetSlotKinematics(i, out Vec3d posM, out Vec3d velMps, out Quatd bodyToWorld))
            {
                continue;
            }

            ComputeSensorPose(posM, bodyToWorld, in slotRadarMounts![i], out Vec3d radarPosM, out Quatd radarToWorld);

            ApertureConfig apertureCfg = radar.Aperture;
            if (cmd.OverrideAzimuthHalfWidth || cmd.AzimuthHalfWidthRad > 0.0)
            {
                apertureCfg = apertureCfg with { AzimuthHalfWidthRad = cmd.AzimuthHalfWidthRad };
            }

            WaveformConfig waveformCfg = radar.Waveform;
            TrackerConfig trackerCfg = radar.Tracker;

            EntityHandle selfHandle = EntityHandle.Create((uint)i, Entities.Generations[i]);
            int reqCount = 0;
            bool usedDesignated = false;
            if (cmd.DesignatedTrackId != 0)
            {
                int trackBase = i * MaxTracksPerSlot;
                OrdnanceTrackEstimate est = TrackerAndFusion.QueryOrdnanceTrackEstimate(
                    slotTracks.AsSpan(trackBase, MaxTracksPerSlot),
                    cmd.DesignatedTrackId,
                    simTimeS,
                    in trackerCfg);
                if (est.Valid)
                {
                    rfDwellRequestScratch![0] = new DwellRequest
                    {
                        Target = cmd.DesignatedTargetHint,
                        TargetPosM = est.PositionM,
                        RequestedMode = cmd.Mode,
                        Priority = 255,
                        DesiredRateHz = cmd.Mode is RfRadarMode.Stt or RfRadarMode.Acm or RfRadarMode.Ram
                            ? apertureCfg.TerminalSttRateHz
                            : apertureCfg.TrackRateHz,
                        IsActiveTerminalSeeker = slotKind![i] == SimEntityKind.Ordnance,
                    };
                    reqCount = 1;
                    usedDesignated = true;
                }
            }

            if (!usedDesignated && cmd.Mode is RfRadarMode.Stt or RfRadarMode.Sam or RfRadarMode.Acm or RfRadarMode.Ram)
            {
                double cosEl = Math.Cos(cmd.ElevationTiltRad);
                Vec3d localDir = new(cosEl * Math.Cos(cmd.AzimuthCenterRad), cosEl * Math.Sin(cmd.AzimuthCenterRad), Math.Sin(cmd.ElevationTiltRad));
                Vec3d worldDir = FrameRotation.Rotate(radarToWorld, localDir);
                rfDwellRequestScratch![0] = new DwellRequest
                {
                    Target = cmd.DesignatedTargetHint,
                    TargetPosM = new Vec3d(radarPosM.X + (worldDir.X * 10_000.0), radarPosM.Y + (worldDir.Y * 10_000.0), radarPosM.Z + (worldDir.Z * 10_000.0)),
                    RequestedMode = cmd.Mode,
                    Priority = 255,
                    DesiredRateHz = cmd.Mode is RfRadarMode.Stt or RfRadarMode.Acm or RfRadarMode.Ram
                        ? apertureCfg.TerminalSttRateHz
                        : apertureCfg.TrackRateHz,
                    IsActiveTerminalSeeker = slotKind![i] == SimEntityKind.Ordnance,
                };
                reqCount = 1;
            }

            Quatd scanFrameToWorld = reqCount == 0
                ? MultiplyQuat(radarToWorld, QuatFromAzEl(cmd.AzimuthCenterRad, cmd.ElevationTiltRad))
                : radarToWorld;

            int dwellCount = ApertureScheduler.Step(
                in apertureCfg,
                ref slotApertureStates![i],
                rfDwellRequestScratch.AsSpan(0, reqCount),
                radarPosM,
                scanFrameToWorld,
                Dt,
                rfDwellScratch!);

            for (int d = 0; d < dwellCount; d++)
            {
                if (rfBusCount >= rfBusEmissions!.Length)
                {
                    break;
                }

                if (reqCount == 0)
                {
                    rfDwellScratch![d] = rfDwellScratch[d] with { Mode = cmd.Mode };
                }

                WaveformEmitter.Emit(
                    in apertureCfg,
                    in waveformCfg,
                    in rfDwellScratch![d],
                    selfHandle,
                    radarPosM,
                    velMps,
                    out rfBusEmissions[rfBusCount]);

                rfEmittingSlots![rfEmittingRadarCount] = i;
                rfEmittingDwells![rfEmittingRadarCount] = rfDwellScratch[d];
                rfEmittingBusIndices![rfEmittingRadarCount] = rfBusCount;
                rfEmittingRadarCount++;
                rfBusCount++;
            }
        }

        // Barrier 2: Active EW pods emit from current EwJammerState (1-tick causal delay from prior intercepts).
        for (int i = 0; i < capacity; i++)
        {
            if (!Entities.Occupied[i] || pendingDespawn![i] || slotEwPods![i] is not { } ewPod || IsEwDisabled(i))
            {
                continue;
            }

            if (!TryGetSlotKinematics(i, out Vec3d posM, out Vec3d velMps, out Quatd bodyToWorld))
            {
                continue;
            }

            ComputeSensorPose(posM, bodyToWorld, in slotEwPodMounts![i], out Vec3d ewPosM, out _);
            EntityHandle selfHandle = EntityHandle.Create((uint)i, Entities.Generations[i]);
            if (rfBusCount < rfBusEmissions!.Length &&
                EwJammerKernel.TryBuildEmission(in ewPod, in slotJammerStates![i], selfHandle, ewPosM, velMps, Dt, out RfEmission jamEmission))
            {
                rfBusEmissions[rfBusCount++] = jamEmission;
            }
        }
    }

    private void StepMultiBodySensorsAndTrackers()
    {
        int capacity = Entities.Generations.Length;
        double simTimeS = Tick * Dt;
        ReadOnlySpan<RfEmission> busSpan = rfBusEmissions.AsSpan(0, rfBusCount);

        // Barrier 3: RWR / EW Pod receivers intercept bus (excluding self) and advance EwJammerState.
        for (int i = 0; i < capacity; i++)
        {
            if (!Entities.Occupied[i] || pendingDespawn![i])
            {
                continue;
            }

            RwrDefinition? rwrDef = slotRwrs![i];
            EwPodDefinition? ewDef = slotEwPods![i];
            if (rwrDef is null && ewDef is null)
            {
                continue;
            }

            if (!TryGetSlotKinematics(i, out Vec3d posM, out _, out Quatd bodyToWorld))
            {
                continue;
            }

            EntityHandle selfHandle = EntityHandle.Create((uint)i, Entities.Generations[i]);
            int otherCount = CopyOtherEmissions(busSpan, selfHandle, rfFilteredEmissions!);

            if (ewDef is not null && !IsEwDisabled(i))
            {
                ComputeSensorPose(posM, bodyToWorld, in slotEwPodMounts![i], out Vec3d ewPosM, out Quatd ewToWorld);
                Vec3d ewBoresight = FrameRotation.Rotate(ewToWorld, new Vec3d(1.0, 0.0, 0.0));
                RfReceiverSpec ewRx = ewDef.Receiver;
                int survCount = RfCulling.FilterEmissions(
                    rfFilteredEmissions.AsSpan(0, otherCount),
                    in ewRx,
                    ewPosM,
                    ewBoresight,
                    rfTerrain!,
                    rfSurvivingIndices!,
                    out _);
                GatherSurvivingEmissions(rfFilteredEmissions!, rfSurvivingIndices.AsSpan(0, survCount), rfSurvivingEmissions!);
                int detCount = FrontEndReceiver.EvaluateRwrEsm(
                    rfSurvivingEmissions.AsSpan(0, survCount),
                    in ewRx,
                    in DefaultFrontEndConfig,
                    ewPosM,
                    ref random[0],
                    rfDetectionScratch!);
                EwJammerKernel.Step(in ewDef, rfDetectionScratch.AsSpan(0, detCount), ewPosM, Dt, ref slotJammerStates![i]);
            }

            if (rwrDef is not null && !IsEwDisabled(i))
            {
                ComputeSensorPose(posM, bodyToWorld, in slotRwrMounts![i], out Vec3d rwrPosM, out Quatd rwrToWorld);
                Vec3d rwrBoresight = FrameRotation.Rotate(rwrToWorld, new Vec3d(1.0, 0.0, 0.0));
                RfReceiverSpec rwrRx = rwrDef.Receiver;
                int survCount = RfCulling.FilterEmissions(
                    rfFilteredEmissions.AsSpan(0, otherCount),
                    in rwrRx,
                    rwrPosM,
                    rwrBoresight,
                    rfTerrain!,
                    rfSurvivingIndices!,
                    out _);
                GatherSurvivingEmissions(rfFilteredEmissions!, rfSurvivingIndices.AsSpan(0, survCount), rfSurvivingEmissions!);
                int detCount = FrontEndReceiver.EvaluateRwrEsm(
                    rfSurvivingEmissions.AsSpan(0, survCount),
                    in rwrRx,
                    in DefaultFrontEndConfig,
                    rwrPosM,
                    ref random[0],
                    rfDetectionScratch!);
                for (int d = 0; d < detCount; d++)
                {
                    var evt = new CausalEvent
                    {
                        Tick = Tick,
                        Code = EventCode.RwrDetected,
                        Reason = ReasonCode.None,
                        Subject = selfHandle,
                        Target = rfDetectionScratch![d].Source,
                    };
                    StagePendingEvent(in evt);
                }
            }
        }

        // Barrier 4: Emitting radars cull, receive, arbitrate ECCM, and step TrackerAndFusion.
        // Inactive/silent radars still step TrackerAndFusion with empty outcomes to coast/drop tracks.
        for (int i = 0; i < capacity; i++)
        {
            if (!Entities.Occupied[i] || pendingDespawn![i] || slotRadars![i] is not { } radar)
            {
                continue;
            }

            if (!TryGetSlotKinematics(i, out Vec3d posM, out Vec3d velMps, out Quatd bodyToWorld))
            {
                continue;
            }

            ComputeSensorPose(posM, bodyToWorld, in slotRadarMounts![i], out Vec3d radarPosM, out Quatd radarToWorld);

            int trackBase = i * MaxTracksPerSlot;
            Span<TrackSlot> tracks = slotTracks.AsSpan(trackBase, MaxTracksPerSlot);
            RfReceiverSpec radarRx = radar.Receiver;
            TrackerConfig trackerCfg = radar.Tracker;
            bool emittedThisTick = false;

            if (!IsRadarDisabled(i))
            {
                for (int r = 0; r < rfEmittingRadarCount; r++)
                {
                    if (rfEmittingSlots![r] != i)
                    {
                        continue;
                    }

                    emittedThisTick = true;
                    EntityHandle selfHandle = EntityHandle.Create((uint)i, Entities.Generations[i]);
                    ref readonly ScheduledDwell dwell = ref rfEmittingDwells![r];
                    ref readonly RfEmission radarTx = ref rfBusEmissions![rfEmittingBusIndices![r]];

                    int targetCount = BuildRadarTargetDescriptors(i, selfHandle, rfTargetPool!);
                    int survTargetCount = RfCulling.FilterTargets(
                        rfTargetPool.AsSpan(0, targetCount),
                        in radarTx,
                        in radarRx,
                        radarPosM,
                        dwell.BeamDirectionWorld,
                        rfTerrain!,
                        rfSurvivingIndices!,
                        out _);
                    for (int k = 0; k < survTargetCount; k++)
                    {
                        rfFilteredTargets![k] = rfTargetPool![rfSurvivingIndices![k]];
                    }

                    int otherEmissionCount = CopyOtherEmissions(busSpan, selfHandle, rfFilteredEmissions!);
                    int survEmissionCount = RfCulling.FilterEmissions(
                        rfFilteredEmissions.AsSpan(0, otherEmissionCount),
                        in radarRx,
                        radarPosM,
                        dwell.BeamDirectionWorld,
                        rfTerrain!,
                        rfSurvivingIndices!,
                        out _);
                    GatherSurvivingEmissions(rfFilteredEmissions!, rfSurvivingIndices.AsSpan(0, survEmissionCount), rfSurvivingEmissions!);

                    Vec3d bodyForward = FrameRotation.Rotate(radarToWorld, new Vec3d(1.0, 0.0, 0.0));
                    double cosScan = Math.Clamp(
                        (bodyForward.X * dwell.BeamDirectionWorld.X) +
                        (bodyForward.Y * dwell.BeamDirectionWorld.Y) +
                        (bodyForward.Z * dwell.BeamDirectionWorld.Z),
                        -1.0, 1.0);
                    double scanAngleRad = Math.Acos(cosScan);

                    int detCount = FrontEndReceiver.EvaluateRadarTargets(
                        rfFilteredTargets.AsSpan(0, survTargetCount),
                        rfSurvivingEmissions.AsSpan(0, survEmissionCount),
                        in radarTx,
                        in radarRx,
                        in DefaultFrontEndConfig,
                        radarPosM,
                        velMps,
                        dwell.BeamDirectionWorld,
                        scanAngleRad,
                        dwell.Mode,
                        ref random[0],
                        rfDetectionScratch!);

                    double expectedRangeRate = ResolveExpectedTrackRangeRate(tracks, slotRadarCommands![i].DesignatedTrackId, radarPosM, velMps, simTimeS, in trackerCfg);
                    int outCount = CounterCountermeasureGate.Evaluate(
                        rfDetectionScratch.AsSpan(0, detCount),
                        in radarRx,
                        in DefaultCcmConfig,
                        expectedRangeRate,
                        0.0,
                        rfCcmOutcomeScratch!);

                    TrackerAndFusion.Step(
                        tracks,
                        rfCcmOutcomeScratch.AsSpan(0, outCount),
                        simTimeS,
                        radarPosM,
                        velMps,
                        radarRx.CenterFrequencyHz,
                        in trackerCfg,
                        ref slotNextTrackId![i]);
                }
            }

            if (!emittedThisTick)
            {
                TrackerAndFusion.Step(
                    tracks,
                    ReadOnlySpan<CcmOutcome>.Empty,
                    simTimeS,
                    radarPosM,
                    velMps,
                    radarRx.CenterFrequencyHz,
                    in trackerCfg,
                    ref slotNextTrackId![i]);
            }
        }

        // Barrier 5: Update guided ordnance tracks strictly via TrackerAndFusion.QueryOrdnanceTrackEstimate.
        for (int w = 0; w < capacity; w++)
        {
            if (!Entities.Occupied[w] || pendingDespawn![w] || slotKind![w] != SimEntityKind.Ordnance ||
                ordnanceSetups![w]?.Definition.Guidance is null)
            {
                continue;
            }

            bool activeSeeker = ordnanceUseActiveSeeker![w];
            EntityHandle sourceOwner = activeSeeker
                ? EntityHandle.Create((uint)w, Entities.Generations[w])
                : ordnanceTrackOwners![w];
            if (!Entities.IsAlive(sourceOwner) || slotRadars![sourceOwner.Index] is not { } sourceRadar || IsRadarDisabled((int)sourceOwner.Index))
            {
                ordnanceTracks![w] = default;
                continue;
            }

            int trackBase = (int)sourceOwner.Index * MaxTracksPerSlot;
            uint trackId;
            if (activeSeeker)
            {
                trackId = ordnanceSeekerTrackIds![w] != 0
                    ? ordnanceSeekerTrackIds[w]
                    : slotRadarCommands![w].DesignatedTrackId;
                if (trackId == 0)
                {
                    for (int t = 0; t < MaxTracksPerSlot; t++)
                    {
                        ref readonly TrackSlot cand = ref slotTracks![trackBase + t];
                        if (cand.State == TrackLifecycleState.Firm)
                        {
                            trackId = cand.TrackId;
                            break;
                        }
                    }
                }
            }
            else
            {
                trackId = ordnanceTrackIds![w];
            }

            if (trackId == 0)
            {
                ordnanceTracks![w] = default;
                continue;
            }

            TrackerConfig sourceTracker = sourceRadar.Tracker;
            ordnanceTracks![w] = TrackerAndFusion.QueryOrdnanceTrackEstimate(
                slotTracks.AsSpan(trackBase, MaxTracksPerSlot),
                trackId,
                simTimeS,
                in sourceTracker);
        }
    }

    private int BuildRadarTargetDescriptors(int radarSlot, EntityHandle selfHandle, RfTargetDescriptor[] dest)
    {
        int capacity = Entities.Generations.Length;
        int count = 0;
        for (int t = 0; t < capacity; t++)
        {
            if (!Entities.Occupied[t] || pendingDespawn![t] || t == radarSlot)
            {
                continue;
            }

            EntityHandle tHandle = EntityHandle.Create((uint)t, Entities.Generations[t]);
            switch (slotKind![t])
            {
                case SimEntityKind.Airframe:
                    if ((airframeKills![t] & SubsystemKills.AirframeDestroyed) != 0)
                    {
                        continue;
                    }

                    AirframeDefinition afDef = airframeSetups![t]!.Definition;
                    dest[count++] = new RfTargetDescriptor
                    {
                        Target = tHandle,
                        PositionM = airframeStates![t].PositionM,
                        VelocityMps = airframeStates[t].VelocityMps,
                        BodyToWorld = airframeStates[t].BodyToWorld,
                        Rcs = afDef.Rcs ?? new RcsProfile { NoseRcsM2 = 1.0, BeamRcsM2 = 5.0, TailRcsM2 = 2.0 },
                        PhysicalLengthM = 15.0,
                        SwerlingCase = 1,
                    };
                    break;

                case SimEntityKind.Ordnance:
                    OrdnanceDefinition ordDef = ordnanceSetups![t]!.Definition;
                    if (ordDef.Rcs is { } ordRcs)
                    {
                        OrdnanceState os = ordnanceStates![t];
                        dest[count++] = new RfTargetDescriptor
                        {
                            Target = tHandle,
                            PositionM = os.PositionM,
                            VelocityMps = os.VelocityMps,
                            BodyToWorld = os.BodyToWorld,
                            Rcs = ordRcs,
                            PhysicalLengthM = ordDef.ReferenceLengthM,
                            SwerlingCase = 1,
                        };
                    }

                    break;

                case SimEntityKind.Ballistic:
                    BallisticDefinition balDef = ballisticSetups![t]!.Definition;
                    BallisticState bs = ballisticStates![t];
                    if (balDef.Kind == BallisticKind.Chaff && bs.Active && balDef.PeakRcsM2 is { } peakRcs && bs.Intensity > 0.0)
                    {
                        double rcs = peakRcs * bs.Intensity;
                        dest[count++] = new RfTargetDescriptor
                        {
                            Target = tHandle,
                            PositionM = bs.PositionM,
                            VelocityMps = bs.VelocityMps,
                            BodyToWorld = new Quatd(0.0, 0.0, 0.0, 1.0),
                            Rcs = new RcsProfile { NoseRcsM2 = rcs, BeamRcsM2 = rcs, TailRcsM2 = rcs },
                            PhysicalLengthM = balDef.CaliberM,
                            SwerlingCase = 1,
                        };
                    }
                    else if (balDef.Kind != BallisticKind.Chaff && balDef.Rcs is { } balRcs)
                    {
                        dest[count++] = new RfTargetDescriptor
                        {
                            Target = tHandle,
                            PositionM = bs.PositionM,
                            VelocityMps = bs.VelocityMps,
                            BodyToWorld = new Quatd(0.0, 0.0, 0.0, 1.0),
                            Rcs = balRcs,
                            PhysicalLengthM = balDef.CaliberM,
                            SwerlingCase = 1,
                        };
                    }

                    break;
            }
        }

        return count;
    }

    private static int CopyOtherEmissions(ReadOnlySpan<RfEmission> bus, EntityHandle selfHandle, RfEmission[] dest)
    {
        int count = 0;
        for (int i = 0; i < bus.Length; i++)
        {
            if (bus[i].Emitter != selfHandle)
            {
                dest[count++] = bus[i];
            }
        }

        return count;
    }

    private static void GatherSurvivingEmissions(RfEmission[] source, ReadOnlySpan<int> indices, RfEmission[] dest)
    {
        for (int i = 0; i < indices.Length; i++)
        {
            dest[i] = source[indices[i]];
        }
    }

    private static double ResolveExpectedTrackRangeRate(
        ReadOnlySpan<TrackSlot> tracks,
        uint trackId,
        Vec3d radarPosM,
        Vec3d radarVelMps,
        double simTimeS,
        in TrackerConfig cfg)
    {
        if (trackId == 0)
        {
            return 0.0;
        }

        OrdnanceTrackEstimate est = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, trackId, simTimeS, in cfg);
        if (!est.Valid)
        {
            return 0.0;
        }

        Vec3d los = new(est.PositionM.X - radarPosM.X, est.PositionM.Y - radarPosM.Y, est.PositionM.Z - radarPosM.Z);
        double dist = Math.Sqrt((los.X * los.X) + (los.Y * los.Y) + (los.Z * los.Z));
        if (dist <= 1e-6)
        {
            return 0.0;
        }

        Vec3d relVel = new(est.VelocityMps.X - radarVelMps.X, est.VelocityMps.Y - radarVelMps.Y, est.VelocityMps.Z - radarVelMps.Z);
        return ((los.X * relVel.X) + (los.Y * relVel.Y) + (los.Z * relVel.Z)) / dist;
    }

    private void ClearRfSlot(uint idx)
    {
        slotRadars![idx] = null;
        slotRadarMounts![idx] = default;
        slotRadarCommands![idx] = default;
        slotApertureStates![idx] = default;
        Array.Clear(slotTracks!, (int)idx * MaxTracksPerSlot, MaxTracksPerSlot);
        slotNextTrackId![idx] = 1;

        slotRwrs![idx] = null;
        slotRwrMounts![idx] = default;
        slotEwPods![idx] = null;
        slotEwPodMounts![idx] = default;
        slotJammerStates![idx] = default;

        ordnanceTrackOwners![idx] = default;
        ordnanceTrackIds![idx] = 0;
        ordnanceSeekerTrackIds![idx] = 0;
        ordnanceUseActiveSeeker![idx] = false;
    }

    private void CopyRfTo(SimWorld destination)
    {
        slotRadars!.CopyTo(destination.slotRadars!, 0);
        slotRadarMounts!.CopyTo(destination.slotRadarMounts!, 0);
        slotRadarCommands!.CopyTo(destination.slotRadarCommands!, 0);
        slotApertureStates!.CopyTo(destination.slotApertureStates!, 0);
        slotTracks!.CopyTo(destination.slotTracks!, 0);
        slotNextTrackId!.CopyTo(destination.slotNextTrackId!, 0);

        slotRwrs!.CopyTo(destination.slotRwrs!, 0);
        slotRwrMounts!.CopyTo(destination.slotRwrMounts!, 0);
        slotEwPods!.CopyTo(destination.slotEwPods!, 0);
        slotEwPodMounts!.CopyTo(destination.slotEwPodMounts!, 0);
        slotJammerStates!.CopyTo(destination.slotJammerStates!, 0);

        ordnanceTrackOwners!.CopyTo(destination.ordnanceTrackOwners!, 0);
        ordnanceTrackIds!.CopyTo(destination.ordnanceTrackIds!, 0);
        ordnanceSeekerTrackIds!.CopyTo(destination.ordnanceSeekerTrackIds!, 0);
        ordnanceUseActiveSeeker!.CopyTo(destination.ordnanceUseActiveSeeker!, 0);

        destination.rfTerrain = rfTerrain;
        destination.rfTerrainPath = rfTerrainPath;
        destination.rfTerrainIsDefault = rfTerrainIsDefault;
        destination.rfCustomTerrainDigest = rfCustomTerrainDigest;
    }

    private static void WriteRfHash(in SimWorld world, int slot, BinaryWriter writer)
    {
        writer.Write(world.slotRadars![slot] is not null);
        if (world.slotRadars[slot] is not null)
        {
            RadarCommand cmd = world.slotRadarCommands![slot];
            writer.Write(cmd.PowerOn);
            writer.Write((byte)cmd.Mode);
            writer.Write(cmd.AzimuthCenterRad);
            writer.Write(cmd.ElevationTiltRad);
            writer.Write(cmd.AzimuthHalfWidthRad);
            writer.Write(cmd.OverrideAzimuthHalfWidth);
            writer.Write(cmd.DesignatedTrackId);
            writer.Write(cmd.DesignatedTargetHint.Raw);

            ApertureState ap = world.slotApertureStates![slot];
            writer.Write(ap.AzimuthLocalRad);
            writer.Write(ap.ElevationLocalRad);
            writer.Write(ap.CurrentBar);
            writer.Write(ap.AzScanDir);
            writer.Write(ap.SearchAccumS);
            writer.Write(ap.TrackAccumS);
            writer.Write(ap.SttAccumS);
            writer.Write(ap.BudgetWindowS);
            writer.Write(ap.UsedDwellSInWindow);
            writer.Write(ap.PrfScheduleStep);
            writer.Write(world.slotNextTrackId![slot]);

            int trackBase = slot * MaxTracksPerSlot;
            for (int t = 0; t < MaxTracksPerSlot; t++)
            {
                ref readonly TrackSlot trk = ref world.slotTracks![trackBase + t];
                writer.Write((byte)trk.State);
                if (trk.State == TrackLifecycleState.Dropped)
                {
                    continue;
                }

                writer.Write(trk.TrackId);
                writer.Write(trk.LastTargetHint.Raw);
                writer.Write(trk.LastUpdateTimeS);
                writer.Write(trk.LastDetectionTimeS);
                writer.Write(trk.HitHistoryMask);
                writer.Write(trk.HitCount);
                writer.Write(trk.WindowCount);
                writer.Write(trk.IsAngleOnly);
                writer.Write((byte)trk.Nctr);
                writer.Write(trk.LastAzRad);
                writer.Write(trk.LastElRad);
                writer.Write(trk.LastRangeRateMps);
                writer.Write(trk.ModeProbCv);
                writer.Write(trk.ModeProbCa);
                for (int k = 0; k < 9; k++)
                {
                    writer.Write(trk.CvState.X[k]);
                    writer.Write(trk.CaState.X[k]);
                }

                for (int k = 0; k < 81; k++)
                {
                    writer.Write(trk.CvState.P[k]);
                    writer.Write(trk.CaState.P[k]);
                }
            }
        }

        writer.Write(world.slotRwrs![slot] is not null);
        writer.Write(world.slotEwPods![slot] is not null);
        if (world.slotEwPods[slot] is not null)
        {
            EwJammerState js = world.slotJammerStates![slot];
            writer.Write((byte)js.Phase);
            writer.Write(js.PhaseElapsedS);
            writer.Write(js.TimeSinceInterceptS);
            writer.Write((ushort)js.LatchedBand);
            writer.Write(js.LatchedCenterFreqHz);
            writer.Write(js.LatchedBandwidthHz);
            writer.Write(js.LatchedEmitter.Raw);
            WriteVector(writer, js.LatchedThreatDirWorld);
            writer.Write(js.ActiveDeception.RangeOffsetM);
            writer.Write(js.ActiveDeception.DopplerOffsetMps);
            writer.Write(js.ActiveDeception.AmModDepth);
            writer.Write(js.ActiveDeception.CrossEyeGainRatio);
            writer.Write(js.ActiveDeception.CrossEyePhaseRad);
        }

        if (world.slotKind![slot] == SimEntityKind.Ordnance)
        {
            writer.Write(world.ordnanceTrackOwners![slot].Raw);
            writer.Write(world.ordnanceTrackIds![slot]);
            writer.Write(world.ordnanceSeekerTrackIds![slot]);
            writer.Write(world.ordnanceUseActiveSeeker![slot]);
        }
    }

#if SIM_INVARIANTS
    private void CheckRfInvariants(int slot)
    {
        if (slotRadars![slot] is not null)
        {
            RadarCommand cmd = slotRadarCommands![slot];
            if (!Enum.IsDefined(cmd.Mode) ||
                !double.IsFinite(cmd.AzimuthCenterRad) ||
                !double.IsFinite(cmd.ElevationTiltRad) ||
                !double.IsFinite(cmd.AzimuthHalfWidthRad) || cmd.AzimuthHalfWidthRad < 0.0 || cmd.AzimuthHalfWidthRad > Math.PI)
            {
                throw new InvalidOperationException("Invalid SoA RadarCommand.");
            }

            ApertureState ap = slotApertureStates![slot];
            if (!double.IsFinite(ap.AzimuthLocalRad) || !double.IsFinite(ap.ElevationLocalRad) ||
                !double.IsFinite(ap.SearchAccumS) || !double.IsFinite(ap.TrackAccumS) ||
                !double.IsFinite(ap.SttAccumS) || !double.IsFinite(ap.BudgetWindowS) ||
                !double.IsFinite(ap.UsedDwellSInWindow))
            {
                throw new InvalidOperationException("Invalid SoA ApertureState.");
            }

            int trackBase = slot * MaxTracksPerSlot;
            for (int t = 0; t < MaxTracksPerSlot; t++)
            {
                ref readonly TrackSlot trk = ref slotTracks![trackBase + t];
                if (trk.State != TrackLifecycleState.Dropped)
                {
                    TrackerAndFusion.AssertTrackInvariants(in trk);
                }
            }
        }

        if (slotEwPods![slot] is not null)
        {
            EwJammerState js = slotJammerStates![slot];
            if (!Enum.IsDefined(js.Phase) ||
                !double.IsFinite(js.PhaseElapsedS) || js.PhaseElapsedS < 0.0 ||
                !double.IsFinite(js.TimeSinceInterceptS) || js.TimeSinceInterceptS < 0.0 ||
                !double.IsFinite(js.LatchedCenterFreqHz) || !double.IsFinite(js.LatchedBandwidthHz) ||
                !double.IsFinite(js.ActiveDeception.RangeOffsetM) ||
                !double.IsFinite(js.ActiveDeception.DopplerOffsetMps) ||
                !double.IsFinite(js.ActiveDeception.AmModDepth) ||
                !double.IsFinite(js.ActiveDeception.CrossEyeGainRatio) ||
                !double.IsFinite(js.ActiveDeception.CrossEyePhaseRad))
            {
                throw new InvalidOperationException("Invalid SoA EwJammerState.");
            }

            RequireFiniteVec3(js.LatchedThreatDirWorld, "Nonfinite SoA jammer threat direction.");
        }
    }
#endif
}
