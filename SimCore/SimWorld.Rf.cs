using System;
using System.IO;
using SimCore.Contracts;

namespace SimCore;

public sealed partial class SimWorld
{
    public const int DefaultMaxTracksPerRadar = TrackerConfig.DefaultMaxTracks;
    public const int MaxTracksPerSlot = DefaultMaxTracksPerRadar;
    public const int MaxTrackPoolCapacity = 262144;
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
    private TrackSlot[]? trackArena;
    private int[]? slotTrackOffsets;
    private int[]? slotTrackCounts;
    private int[]? freeBlockOffsets;
    private int[]? freeBlockLengths;
    private int freeBlockCount;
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
    private Vec3d[]? ordnanceSeekerCuePositions;
    private Vec3d[]? ordnanceSeekerCueVelocities;
    private double[]? ordnanceSeekerCueTimes;
    private double[]? ordnanceSeekerCueMaxRanges;
    private double[]? ordnanceSeekerCueMaxAngles;
    private bool[]? ordnanceSeekerCueValid;
    private Vec3d[]? ownShipSensorPositionErrors;
    private Vec3d[]? ownShipSensorVelocityErrors;
    private Vec3d[]? ownShipSensorAttitudeErrors;

    private ITerrainService? rfTerrain;
    private string? rfTerrainPath;
    private bool rfTerrainIsDefault;
    private ulong rfCustomTerrainDigest;

    // Pre-allocated scratch / bus buffers (zero heap allocation per tick).
    private RfEmission[]? rfBusEmissions;
    private RfRadarMode[]? rfBusModes;
    private int rfBusCount;
    private int[]? rfEmittingSlots;
    private ScheduledDwell[]? rfEmittingDwells;
    private int[]? rfEmittingBusIndices;
    private int[]? rfEmittingProfileIndices;
    private int rfEmittingRadarCount;

    private RfEmission[]? rfFilteredEmissions;
    private RfEmission[]? rfSurvivingEmissions;
    private int[]? rfSurvivingIndices;
    private RfTargetDescriptor[]? rfTargetPool;
    private int rfTargetPoolCount;
    private RfTargetDescriptor[]? rfFilteredTargets;
    private double[]? rfSurvivingRxPower;
    private double[]? rfFilteredTargetRcs;
    private double[]? rfFilteredTargetLoss;
    private ScheduledDwell[]? rfDwellScratch;
    private DwellRequest[]? rfDwellRequestScratch;
    private RfDetection[]? rfDetectionScratch;
    private CcmOutcome[]? rfCcmOutcomeScratch;
    private RfTargetDescriptor[]? sarhTargetScratch;
    private SarhSeekerDiagnostics[]? sarhDiagnosticsScratch;
    private ChaffCloudDescriptor[]? rfChaffCloudScratch;
    private int rfChaffCloudCount;
    private double[]? rfInCellChaffScratch;
    private int[]? rfResolvedChaffScratch;

    public int TrackPoolCapacity => trackArena?.Length ?? 0;
    public int MaxRfTargetsPerStep => isMultiBody ? Entities.Generations.Length : 0;
    public int MaxRfDetectionsPerStep => isMultiBody ? Math.Max(16, Entities.Generations.Length * 4) : 0;

    private void AllocateRfPools(int entityCapacity, int trackPoolCapacity)
    {
        slotRadars = new RadarDefinition?[entityCapacity];
        slotRadarMounts = new SensorMountSpec[entityCapacity];
        slotRadarCommands = new RadarCommand[entityCapacity];
        slotApertureStates = new ApertureState[entityCapacity];
        trackArena = new TrackSlot[trackPoolCapacity];
        slotTrackOffsets = new int[entityCapacity];
        Array.Fill(slotTrackOffsets, -1);
        slotTrackCounts = new int[entityCapacity];
        freeBlockOffsets = new int[entityCapacity + 1];
        freeBlockLengths = new int[entityCapacity + 1];
        freeBlockCount = 0;
        if (trackPoolCapacity > 0)
        {
            freeBlockOffsets[0] = 0;
            freeBlockLengths[0] = trackPoolCapacity;
            freeBlockCount = 1;
        }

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
        ordnanceSeekerCuePositions = new Vec3d[entityCapacity];
        ordnanceSeekerCueVelocities = new Vec3d[entityCapacity];
        ordnanceSeekerCueTimes = new double[entityCapacity];
        ordnanceSeekerCueMaxRanges = new double[entityCapacity];
        ordnanceSeekerCueMaxAngles = new double[entityCapacity];
        ordnanceSeekerCueValid = new bool[entityCapacity];
        ownShipSensorPositionErrors = new Vec3d[entityCapacity];
        ownShipSensorVelocityErrors = new Vec3d[entityCapacity];
        ownShipSensorAttitudeErrors = new Vec3d[entityCapacity];

        rfTerrain = new PlanarTerrainService(
            new TerrainBounds(-1e9, -1e9, 1e9, 1e9), 0.0, 0.0, 0.0, SurfaceMaterialId.SoilDryFlat, 0.0);
        rfTerrainIsDefault = true;
        rfCustomTerrainDigest = 0UL;

        int busCap = Math.Max(16, entityCapacity * 4);
        rfBusEmissions = new RfEmission[busCap];
        rfBusModes = new RfRadarMode[busCap];
        rfEmittingSlots = new int[busCap];
        rfEmittingDwells = new ScheduledDwell[busCap];
        rfEmittingBusIndices = new int[busCap];
        rfEmittingProfileIndices = new int[busCap];

        rfFilteredEmissions = new RfEmission[busCap];
        rfSurvivingEmissions = new RfEmission[busCap];
        rfSurvivingIndices = new int[busCap];
        rfSurvivingRxPower = new double[busCap];
        rfTargetPool = new RfTargetDescriptor[entityCapacity];
        rfFilteredTargets = new RfTargetDescriptor[entityCapacity];
        rfFilteredTargetRcs = new double[entityCapacity];
        rfFilteredTargetLoss = new double[entityCapacity];
        rfDwellScratch = new ScheduledDwell[Math.Max(MaxDwellsPerRadar, MaxFusionCueRequests)];
        rfDwellRequestScratch = new DwellRequest[MaxFusionCueRequests];
        rfDetectionScratch = new RfDetection[Math.Max(busCap, entityCapacity)];
        rfCcmOutcomeScratch = new CcmOutcome[Math.Max(busCap, entityCapacity)];
        sarhTargetScratch = new RfTargetDescriptor[entityCapacity];
        sarhDiagnosticsScratch = new SarhSeekerDiagnostics[entityCapacity];
        rfChaffCloudScratch = new ChaffCloudDescriptor[entityCapacity];
        rfInCellChaffScratch = new double[entityCapacity];
        rfResolvedChaffScratch = new int[entityCapacity];
    }

    private static int ResolveTrackPoolCapacity(int entityCapacity, int? trackPoolCapacity)
    {
        if (trackPoolCapacity is int explicitCapacity)
        {
            if (explicitCapacity < 0 || explicitCapacity > MaxTrackPoolCapacity)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(trackPoolCapacity),
                    "Track pool capacity is outside the supported range.");
            }

            return explicitCapacity;
        }

        long defaultCapacity = Math.Max((long)entityCapacity * DefaultMaxTracksPerRadar, 256L);
        if (defaultCapacity > MaxTrackPoolCapacity)
        {
            throw new ArgumentOutOfRangeException(
                nameof(trackPoolCapacity),
                "Default track pool capacity is outside the supported range; pass an explicit trackPoolCapacity.");
        }

        return (int)defaultCapacity;
    }

    /// <summary>
    /// Reserves a contiguous radar track block. Returns -1 for a radar-less mount
    /// without touching the free list. Callers must run this before mutating the
    /// entity pool, slot sensors or RNG so arena exhaustion is side-effect free.
    /// </summary>
    private int ReserveRadarTrackBlock(RadarDefinition? radar)
    {
        if (radar is null)
        {
            return -1;
        }

        int count = radar.Tracker.ResolveMaxTracks();
        if (!TryAllocateTrackBlock(count, out int offset))
        {
            throw new InvalidOperationException(
                "Radar track pool exhausted: no free block can satisfy the contiguous track request.");
        }

        return offset;
    }

    private void RollBackReservedTrackBlock(RadarDefinition? radar, int offset)
    {
        if (radar is not null)
        {
            FreeTrackBlock(offset, radar.Tracker.ResolveMaxTracks());
        }
    }

    private bool TryAllocateTrackBlock(int count, out int offset)
    {
        if (count == 0)
        {
            offset = -1;
            return true;
        }

        offset = -1;
        if (count < 0 || trackArena is null || freeBlockOffsets is null || freeBlockLengths is null)
        {
            return false;
        }

        for (int i = 0; i < freeBlockCount; i++)
        {
            int blockLength = freeBlockLengths[i];
            if (blockLength < count)
            {
                continue;
            }

            offset = freeBlockOffsets[i];
            if (blockLength == count)
            {
                for (int j = i; j < freeBlockCount - 1; j++)
                {
                    freeBlockOffsets[j] = freeBlockOffsets[j + 1];
                    freeBlockLengths[j] = freeBlockLengths[j + 1];
                }

                freeBlockCount--;
            }
            else
            {
                freeBlockOffsets[i] = offset + count;
                freeBlockLengths[i] = blockLength - count;
            }

            return true;
        }

        return false;
    }

    private void FreeTrackBlock(int offset, int count)
    {
        if (count <= 0)
        {
            return;
        }

        if (offset < 0 || trackArena is null || count > trackArena.Length - offset ||
            freeBlockOffsets is null || freeBlockLengths is null)
        {
            throw new InvalidOperationException("Radar track block is outside the track arena.");
        }

        Array.Clear(trackArena, offset, count);
        int insert = 0;
        while (insert < freeBlockCount && freeBlockOffsets[insert] < offset)
        {
            insert++;
        }

        if (insert > 0 && freeBlockOffsets[insert - 1] + freeBlockLengths[insert - 1] > offset)
        {
            throw new InvalidOperationException("Radar track block overlaps a free block.");
        }

        if (insert < freeBlockCount && offset + count > freeBlockOffsets[insert])
        {
            throw new InvalidOperationException("Radar track block overlaps a free block.");
        }

        bool mergePrevious = insert > 0 &&
            freeBlockOffsets[insert - 1] + freeBlockLengths[insert - 1] == offset;
        bool mergeNext = insert < freeBlockCount && offset + count == freeBlockOffsets[insert];
        if (mergePrevious && mergeNext)
        {
            freeBlockLengths[insert - 1] += count + freeBlockLengths[insert];
            for (int j = insert; j < freeBlockCount - 1; j++)
            {
                freeBlockOffsets[j] = freeBlockOffsets[j + 1];
                freeBlockLengths[j] = freeBlockLengths[j + 1];
            }

            freeBlockCount--;
        }
        else if (mergePrevious)
        {
            freeBlockLengths[insert - 1] += count;
        }
        else if (mergeNext)
        {
            freeBlockOffsets[insert] = offset;
            freeBlockLengths[insert] += count;
        }
        else
        {
            if (freeBlockCount >= freeBlockOffsets.Length)
            {
                throw new InvalidOperationException("Radar free-block list capacity exceeded.");
            }

            for (int j = freeBlockCount; j > insert; j--)
            {
                freeBlockOffsets[j] = freeBlockOffsets[j - 1];
                freeBlockLengths[j] = freeBlockLengths[j - 1];
            }

            freeBlockOffsets[insert] = offset;
            freeBlockLengths[insert] = count;
            freeBlockCount++;
        }
    }

    private Span<TrackSlot> GetRadarTrackSpan(int slot)
    {
        int count = slotTrackCounts is null ? 0 : slotTrackCounts[slot];
        if (count <= 0)
        {
            return Span<TrackSlot>.Empty;
        }

        int offset = slotTrackOffsets![slot];
        if (trackArena is null || offset < 0 || offset > trackArena.Length - count)
        {
            throw new InvalidOperationException("Radar track block is outside the track arena.");
        }

        return trackArena.AsSpan(offset, count);
    }

    private void InitializeRadarAperture(uint idx, RadarDefinition? radar)
    {
        if (radar is null)
        {
            return;
        }

        double fraction = (idx * 0.6180339887498949) % 1.0;
        if (radar.Aperture.Steering == RfSteeringKind.Esa)
        {
            slotApertureStates![idx] = new ApertureState { SearchAccumS = fraction };
        }
        else
        {
            double searchPeriod = 1.0 / Math.Max(0.1, radar.Aperture.SearchRateHz);
            slotApertureStates![idx] = new ApertureState { SearchAccumS = fraction * searchPeriod };
        }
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
        RefreshEoIrEnvironments();
    }

    public void SetMultiBodyTerrain(ITerrainService terrain)
    {
        EnsureMultiBody();
        ArgumentNullException.ThrowIfNull(terrain);
        ulong digest = terrain switch
        {
            PlanarTerrainService => 0UL,
            IDeterministicTerrainDigest digestProvider => digestProvider.ComputeStateDigest(),
            _ => throw new ArgumentException(
                "Custom ITerrainService instances must implement IDeterministicTerrainDigest.",
                nameof(terrain)),
        };
        rfTerrain = terrain;
        rfTerrainPath = null;
        rfTerrainIsDefault = false;
        rfCustomTerrainDigest = digest;
        RefreshEoIrEnvironments();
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

        if (command.OverridePrfRegime && !Enum.IsDefined(command.PrfRegime))
        {
            throw new ArgumentOutOfRangeException(
                nameof(command),
                "PrfRegime must be a defined RfPrfRegime value when OverridePrfRegime is true.");
        }

        slotRadarCommands![handle.Index] = command;
    }

    public void BindOrdnanceToLauncherTrack(EntityHandle ordnanceHandle, EntityHandle launcherHandle, uint trackId)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(ordnanceHandle) || slotKind![ordnanceHandle.Index] != SimEntityKind.Ordnance ||
            ordnanceSetups![ordnanceHandle.Index].Definition.Guidance is null)
        {
            throw new ArgumentException("Handle does not reference a live guided ordnance.", nameof(ordnanceHandle));
        }

        if (!Entities.IsAlive(launcherHandle) || slotRadars![launcherHandle.Index] is null)
        {
            throw new ArgumentException("Launcher handle does not reference a live entity with a radar.", nameof(launcherHandle));
        }

        // Legacy launcher-track guidance requires a track id. A passive SARH
        // seeker only uses the launcher handle as a preferred-illuminator hint
        // (trackid is ignored), so zero is allowed there.
        if (trackId == 0 && ordnanceSetups![ordnanceHandle.Index]!.Definition.SarhSeeker is null)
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
            ordnanceSetups![ordnanceHandle.Index].Definition.Guidance is null)
        {
            throw new ArgumentException("Handle does not reference a live guided ordnance.", nameof(ordnanceHandle));
        }

        if (active && slotRadars![ordnanceHandle.Index] is null)
        {
            throw new ArgumentException("Ordnance does not have an onboard radar mounted.", nameof(ordnanceHandle));
        }

        if (active && ordnanceSetups![ordnanceHandle.Index]!.Definition.SarhSeeker is not null)
        {
            throw new InvalidOperationException("A passive SARH ordnance cannot use the active onboard seeker path.");
        }

        ordnanceUseActiveSeeker![ordnanceHandle.Index] = active;
        ordnanceSeekerTrackIds![ordnanceHandle.Index] = active ? seekerTrackId : 0u;
        ordnanceSeekerCueValid![ordnanceHandle.Index] = false;
    }

    /// <summary>
    /// Installs an optional INS/datalink-cued acquisition basket on a live guided ordnance with an
    /// onboard radar (passive SARH ordnance is rejected). When the active seeker has no explicit
    /// track id, the Firm or Coasting track closest in angle to the sensor-to-cue line of sight
    /// inside the range/angle basket is selected instead of the legacy first Firm slot. The cue is
    /// timestamped at the current tick and propagated linearly with its velocity. Calling
    /// <see cref="SetOrdnanceActiveSeeker"/> clears the basket.
    /// </summary>
    public void SetOrdnanceActiveSeekerBasket(
        EntityHandle ordnanceHandle,
        Vec3d cuePositionM,
        Vec3d cueVelocityMps,
        double maxRangeM,
        double maxAngleRad)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(ordnanceHandle) || slotKind![ordnanceHandle.Index] != SimEntityKind.Ordnance ||
            ordnanceSetups![ordnanceHandle.Index].Definition.Guidance is null)
        {
            throw new ArgumentException("Handle does not reference a live guided ordnance.", nameof(ordnanceHandle));
        }

        if (ordnanceSetups![ordnanceHandle.Index]!.Definition.SarhSeeker is not null)
        {
            throw new InvalidOperationException("A passive SARH ordnance does not use the active-seeker acquisition basket.");
        }

        if (slotRadars![ordnanceHandle.Index] is null)
        {
            throw new ArgumentException("Ordnance does not have an onboard radar mounted.", nameof(ordnanceHandle));
        }

        var basket = new SeekerAcquisitionBasket(cuePositionM, cueVelocityMps, maxRangeM, maxAngleRad, Tick * Dt);
        if (!double.IsFinite(basket.CuePositionM.X) || !double.IsFinite(basket.CuePositionM.Y) || !double.IsFinite(basket.CuePositionM.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(cuePositionM), "Seeker acquisition basket cue position must be finite.");
        }

        if (!double.IsFinite(basket.CueVelocityMps.X) || !double.IsFinite(basket.CueVelocityMps.Y) || !double.IsFinite(basket.CueVelocityMps.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(cueVelocityMps), "Seeker acquisition basket cue velocity must be finite.");
        }

        if (!double.IsFinite(basket.MaxRangeM) || basket.MaxRangeM <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRangeM), "Seeker acquisition basket range must be finite and positive.");
        }

        if (!double.IsFinite(basket.MaxAngleRad) || basket.MaxAngleRad <= 0.0 || basket.MaxAngleRad > Math.PI + 1e-12)
        {
            throw new ArgumentOutOfRangeException(nameof(maxAngleRad), "Seeker acquisition basket angle must be finite and in (0, pi].");
        }

        int idx = (int)ordnanceHandle.Index;
        ordnanceSeekerCuePositions![idx] = cuePositionM;
        ordnanceSeekerCueVelocities![idx] = cueVelocityMps;
        ordnanceSeekerCueTimes![idx] = basket.CueTimeS;
        ordnanceSeekerCueMaxRanges![idx] = maxRangeM;
        ordnanceSeekerCueMaxAngles![idx] = maxAngleRad;
        ordnanceSeekerCueValid![idx] = true;
    }

    /// <summary>Clears any installed active-seeker acquisition basket for the ordnance.</summary>
    public void ClearOrdnanceActiveSeekerBasket(EntityHandle ordnanceHandle)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(ordnanceHandle) || slotKind![ordnanceHandle.Index] != SimEntityKind.Ordnance)
        {
            throw new ArgumentException("Handle does not reference a live ordnance.", nameof(ordnanceHandle));
        }

        ordnanceSeekerCueValid![ordnanceHandle.Index] = false;
    }

    /// <summary>
    /// Installs an optional own-ship navigation/sensor error for all sensor inputs owned by a live
    /// entity (radar, RWR, EW pod, passive SARH seeker): world-frame position offset, velocity
    /// offset and attitude rotation vector in radians. Default/zero errors are exact and preserve
    /// legacy behavior. Use <see cref="ClearOwnShipSensorError"/> to remove them.
    /// </summary>
    public void SetOwnShipSensorError(EntityHandle ownerHandle, Vec3d positionErrorM, Vec3d velocityErrorMps, Vec3d attitudeErrorRad)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(ownerHandle))
        {
            throw new ArgumentException("Handle does not reference a live entity.", nameof(ownerHandle));
        }

        OwnShipSensorError.ValidateComponents(positionErrorM, velocityErrorMps, attitudeErrorRad);

        int idx = (int)ownerHandle.Index;
        ownShipSensorPositionErrors![idx] = positionErrorM;
        ownShipSensorVelocityErrors![idx] = velocityErrorMps;
        ownShipSensorAttitudeErrors![idx] = attitudeErrorRad;
    }

    /// <summary>Clears any own-ship sensor error injection for the live entity.</summary>
    public void ClearOwnShipSensorError(EntityHandle ownerHandle)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(ownerHandle))
        {
            throw new ArgumentException("Handle does not reference a live entity.", nameof(ownerHandle));
        }

        int idx = (int)ownerHandle.Index;
        ownShipSensorPositionErrors![idx] = default;
        ownShipSensorVelocityErrors![idx] = default;
        ownShipSensorAttitudeErrors![idx] = default;
    }

    private OwnShipSensorError GetOwnShipSensorError(int slot) =>
        new(ownShipSensorPositionErrors![slot], ownShipSensorVelocityErrors![slot], ownShipSensorAttitudeErrors![slot]);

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
            TrackerConfig trackerCfg = radarDef.Tracker;
            estimate = TrackerAndFusion.QueryOrdnanceTrackEstimate(
                GetRadarTrackSpan((int)radarOwner.Index),
                trackId,
                queryTimeS,
                in trackerCfg);
            return estimate.Valid;
        }

        estimate = default;
        return false;
    }

    /// <summary>
    /// Number of track slots reserved for a live radar owner, or zero for an invalid
    /// handle, a non-radar entity, or an inactive slot. Callers with capacities above
    /// <see cref="MaxTracksPerSlot"/> size their destination span from this value.
    /// </summary>
    public int GetRadarTrackCapacity(EntityHandle handle)
    {
        if (!isMultiBody || !Entities.IsAlive(handle) || slotRadars![handle.Index] is null)
        {
            return 0;
        }

        return slotTrackCounts![handle.Index];
    }

    public int GetActiveRadarTracks(EntityHandle radarOwner, Span<TrackSlot> destination)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(radarOwner) || slotRadars![radarOwner.Index] is null || IsRadarDisabled((int)radarOwner.Index))
        {
            return 0;
        }

        Span<TrackSlot> tracks = GetRadarTrackSpan((int)radarOwner.Index);
        int written = 0;
        for (int i = 0; i < tracks.Length && written < destination.Length; i++)
        {
            if (tracks[i].State != TrackLifecycleState.Dropped)
            {
                destination[written++] = tracks[i];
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
        out SensorMountSpec ewMount,
        out DircmSpec? dircm,
        out SensorMountSpec dircmMount)
    {
        radar = null;
        radarMount = default;
        rwr = null;
        rwrMount = default;
        ewPod = null;
        ewMount = default;
        dircm = null;
        dircmMount = default;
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
                case SensorMountKind.Dircm:
                    if (dircm is not null)
                    {
                        throw new ArgumentException("Duplicate DIRCM mount on single entity.", nameof(mounts));
                    }

                    if (!assets.Dircms.TryGetValue(path, out DircmSpec? dircmDef))
                    {
                        throw new ArgumentException("Mounted DIRCM asset not found in SimDefSet.", nameof(assets));
                    }

                    dircm = dircmDef;
                    dircmMount = m;
                    break;
                case SensorMountKind.Irst:
                case SensorMountKind.Maws:
                case SensorMountKind.Lwr:
                    // Reserved in 4B: passive IRST/MAWS/LWR behavior is deferred to Phase 4D.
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

    /// <summary>Diagnostics of the most recent SARH seeker tick (tests only; not hashed state).</summary>
    internal SarhSeekerDiagnostics GetSarhSeekerDiagnosticsForTest(EntityHandle ordnanceHandle) =>
        sarhDiagnosticsScratch![ordnanceHandle.Index];

    /// <summary>Most recently built RF target pool (tests only; not hashed state).</summary>
    internal ReadOnlySpan<RfTargetDescriptor> GetRadarTargetPoolForTest() =>
        rfTargetPool.AsSpan(0, rfTargetPoolCount);

    /// <summary>Most recently published RF bus emissions (tests only; not hashed state).</summary>
    internal ReadOnlySpan<RfEmission> GetRfBusEmissionsForTest() =>
        rfBusEmissions.AsSpan(0, rfBusCount);

    /// <summary>Dwell mode corresponding to each most recently published RF bus emission (tests only; not hashed state).</summary>
    internal ReadOnlySpan<RfRadarMode> GetRfBusModesForTest() =>
        rfBusModes.AsSpan(0, rfBusCount);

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
            OwnShipSensorError radarEmitError = GetOwnShipSensorError(i);
            OwnShipSensorError.Apply(in radarEmitError, ref radarPosM, ref velMps, ref radarToWorld);

            ApertureConfig apertureCfg = radar.Aperture;
            if (cmd.OverrideAzimuthHalfWidth || cmd.AzimuthHalfWidthRad > 0.0)
            {
                apertureCfg = apertureCfg with { AzimuthHalfWidthRad = cmd.AzimuthHalfWidthRad };
            }

            TrackerConfig trackerCfg = radar.Tracker;

            EntityHandle selfHandle = EntityHandle.Create((uint)i, Entities.Generations[i]);
            int reqCount = 0;
            bool usedDesignated = false;
            if (cmd.DesignatedTrackId != 0)
            {
                OrdnanceTrackEstimate est = TrackerAndFusion.QueryOrdnanceTrackEstimate(
                    GetRadarTrackSpan(i),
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

            if (slotFusionCueEnabled![i] && reqCount == 0)
            {
                reqCount = BuildCuedDwellRequests(
                    i,
                    radarPosM,
                    radarToWorld,
                    simTimeS,
                    in apertureCfg,
                    rfDwellRequestScratch!.AsSpan());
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

                ResolvedRadarProfile profile = radar.ResolveProfile(
                    rfDwellScratch![d].Mode, cmd.OverridePrfRegime, cmd.PrfRegime);
                WaveformConfig waveformCfg = profile.Waveform;
                WaveformEmitter.Emit(
                    in apertureCfg,
                    in waveformCfg,
                    in rfDwellScratch![d],
                    selfHandle,
                    radarPosM,
                    velMps,
                    out rfBusEmissions[rfBusCount]);
                rfBusModes![rfBusCount] = rfDwellScratch![d].Mode;

                rfEmittingSlots![rfEmittingRadarCount] = i;
                rfEmittingDwells![rfEmittingRadarCount] = rfDwellScratch[d];
                rfEmittingBusIndices![rfEmittingRadarCount] = rfBusCount;
                rfEmittingProfileIndices![rfEmittingRadarCount] = profile.ProfileIndex;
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

            ComputeSensorPose(posM, bodyToWorld, in slotEwPodMounts![i], out Vec3d ewPosM, out Quatd ewEmitToWorld);
            OwnShipSensorError ewEmitError = GetOwnShipSensorError(i);
            OwnShipSensorError.Apply(in ewEmitError, ref ewPosM, ref velMps, ref ewEmitToWorld);
            EntityHandle selfHandle = EntityHandle.Create((uint)i, Entities.Generations[i]);
            if (rfBusCount < rfBusEmissions!.Length &&
                EwJammerKernel.TryBuildEmission(in ewPod, in slotJammerStates![i], selfHandle, ewPosM, velMps, Dt, out RfEmission jamEmission))
            {
                rfBusModes![rfBusCount] = RfRadarMode.Rws;
                rfBusEmissions[rfBusCount++] = jamEmission;
            }
        }
    }

    private void StepMultiBodySensorsAndTrackers()
    {
        int capacity = Entities.Generations.Length;
        double simTimeS = Tick * Dt;
        ReadOnlySpan<RfEmission> busSpan = rfBusEmissions.AsSpan(0, rfBusCount);
        if (rfBusCount > 0)
        {
            RfCulling.ValidateEmissionList(busSpan);
        }

        // Chaff clouds are pure geometry snapshots of the active ballistic SoA state for this sensor tick.
        BuildChaffCloudDescriptors();
        ReadOnlySpan<ChaffCloudDescriptor> chaffClouds = rfChaffCloudScratch.AsSpan(0, rfChaffCloudCount);
#if SIM_INVARIANTS
        CheckChaffInvariants();
#endif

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

            if (!TryGetSlotKinematics(i, out Vec3d posM, out Vec3d platformVelMps, out Quatd bodyToWorld))
            {
                continue;
            }

            EntityHandle selfHandle = EntityHandle.Create((uint)i, Entities.Generations[i]);

            if (ewDef is not null && !IsEwDisabled(i))
            {
                FrontEndConfig ewFrontEnd = ewDef.FrontEnd;
                ComputeSensorPose(posM, bodyToWorld, in slotEwPodMounts![i], out Vec3d ewPosM, out Quatd ewToWorld);
                OwnShipSensorError ewError = GetOwnShipSensorError(i);
                Vec3d ewVelocityUnused = default;
                OwnShipSensorError.Apply(in ewError, ref ewPosM, ref ewVelocityUnused, ref ewToWorld);
                Vec3d ewBoresight = FrameRotation.Rotate(ewToWorld, new Vec3d(1.0, 0.0, 0.0));
                Vec3d ewUp = FrameRotation.Rotate(ewToWorld, new Vec3d(0.0, 0.0, 1.0));
                RfReceiverSpec ewRx = ewDef.Receiver;
                int ewOtherCount = CopyOtherEmissions(busSpan, selfHandle, ewRx.Role, rfFilteredEmissions!);
                int survCount = RfCulling.FilterEmissionsPrevalidated(
                    rfFilteredEmissions.AsSpan(0, ewOtherCount),
                    in ewRx,
                    ewPosM,
                    ewBoresight,
                    rfTerrain!,
                    rfSurvivingIndices!,
                    rfSurvivingRxPower!,
                    out _,
                    chaffClouds: chaffClouds);
                GatherSurvivingEmissions(rfFilteredEmissions!, rfSurvivingIndices.AsSpan(0, survCount), rfSurvivingEmissions!);
                int detCount = FrontEndReceiver.EvaluateRwrEsmPrevalidated(
                    rfSurvivingEmissions.AsSpan(0, survCount),
                    in ewRx,
                    in ewFrontEnd,
                    ewPosM,
                    ewBoresight,
                    rfSurvivingRxPower.AsSpan(0, survCount),
                    ref random[0],
                    rfDetectionScratch!,
                    coverage: RwrCoverage.FullSphere,
                    rwrUpWorld: ewUp,
                    quality: ewDef.Quality);
                // Identity-free EW latching: the pod's intercept receiver never feeds an emitter
                // EntityHandle into EwJammerKernel; only measured RF/bearing observables are used.
                for (int d = 0; d < detCount; d++)
                {
                    rfDetectionScratch![d] = rfDetectionScratch[d] with { Source = default, Target = default };
                }

                EwJammerKernel.Step(in ewDef, rfDetectionScratch.AsSpan(0, detCount), ewPosM, Dt, ref slotJammerStates![i], ewBoresight);
            }

            if (rwrDef is not null && !IsEwDisabled(i))
            {
                ComputeSensorPose(posM, bodyToWorld, in slotRwrMounts![i], out Vec3d rwrPosM, out Quatd rwrToWorld);
                OwnShipSensorError rwrError = GetOwnShipSensorError(i);
                Vec3d rwrVelocityUnused = default;
                OwnShipSensorError.Apply(in rwrError, ref rwrPosM, ref rwrVelocityUnused, ref rwrToWorld);
                Vec3d rwrBoresight = FrameRotation.Rotate(rwrToWorld, new Vec3d(1.0, 0.0, 0.0));
                Vec3d rwrUp = FrameRotation.Rotate(rwrToWorld, new Vec3d(0.0, 0.0, 1.0));
                RfReceiverSpec rwrRx = rwrDef.Receiver;
                FrontEndConfig rwrFrontEnd = rwrDef.FrontEnd;
                int rwrOtherCount = CopyOtherEmissions(busSpan, selfHandle, rwrRx.Role, rfFilteredEmissions!);
                int survCount = RfCulling.FilterEmissionsPrevalidated(
                    rfFilteredEmissions.AsSpan(0, rwrOtherCount),
                    in rwrRx,
                    rwrPosM,
                    rwrBoresight,
                    rfTerrain!,
                    rfSurvivingIndices!,
                    rfSurvivingRxPower!,
                    out _,
                    chaffClouds: chaffClouds);
                GatherSurvivingEmissions(rfFilteredEmissions!, rfSurvivingIndices.AsSpan(0, survCount), rfSurvivingEmissions!);
                int detCount = FrontEndReceiver.EvaluateRwrEsmPrevalidated(
                    rfSurvivingEmissions.AsSpan(0, survCount),
                    in rwrRx,
                    in rwrFrontEnd,
                    rwrPosM,
                    rwrBoresight,
                    rfSurvivingRxPower.AsSpan(0, survCount),
                    ref random[0],
                    rfDetectionScratch!,
                    coverage: rwrDef.Coverage,
                    rwrUpWorld: rwrUp,
                    quality: rwrDef.Quality);
                FeedRwrDetectionsToBearingPool(i, detCount, rwrPosM, platformVelMps, simTimeS, in rwrDef);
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
            OwnShipSensorError radarError = GetOwnShipSensorError(i);
            OwnShipSensorError.Apply(in radarError, ref radarPosM, ref velMps, ref radarToWorld);

            Span<TrackSlot> tracks = GetRadarTrackSpan(i);
            // Only a radar that emits no dwell this tick uses the base receiver's center frequency for its
            // empty-outcome coast step below. Every emitting dwell passes the resolved profile's effective
            // receiver center frequency to its own tracker step.
            RfReceiverSpec coastBaseRadarRx = radar.Receiver;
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
                    ResolvedRadarProfile profile = radar.ResolveProfileByIndex(rfEmittingProfileIndices![r]);
                    RfReceiverSpec radarRx = profile.Receiver;
                    FrontEndConfig radarFrontEnd = profile.FrontEnd;
                    CcmConfig radarCcm = profile.Ccm;
                    RfReceiverSpec dwellRx = FrontEndReceiver.ComputeEffectiveReceiver(in radarRx, in radarTx);

                    int targetCount = BuildRadarTargetDescriptors(i, selfHandle, rfTargetPool!, radarPosM, in radarTx, in dwellRx, in dwell);
                    if (targetCount > 0)
                    {
                        RfCulling.ValidateTargetList(rfTargetPool!.AsSpan(0, targetCount));
                    }

                    int survTargetCount = RfCulling.FilterTargetsPrevalidated(
                        rfTargetPool.AsSpan(0, targetCount),
                        in radarTx,
                        in dwellRx,
                        radarPosM,
                        dwell.BeamDirectionWorld,
                        rfTerrain!,
                        rfSurvivingIndices!,
                        rfFilteredTargetRcs!,
                        rfFilteredTargetLoss!,
                        out _,
                        chaffClouds: chaffClouds);
                    for (int k = 0; k < survTargetCount; k++)
                    {
                        rfFilteredTargets![k] = rfTargetPool![rfSurvivingIndices![k]];
                    }

                    int otherEmissionCount = CopyOtherEmissions(busSpan, selfHandle, radarRx.Role, rfFilteredEmissions!);
                    int survEmissionCount = RfCulling.FilterEmissionsPrevalidated(
                        rfFilteredEmissions.AsSpan(0, otherEmissionCount),
                        in dwellRx,
                        radarPosM,
                        dwell.BeamDirectionWorld,
                        rfTerrain!,
                        rfSurvivingIndices!,
                        Span<double>.Empty,
                        out _,
                        chaffClouds: chaffClouds);
                    GatherSurvivingEmissions(rfFilteredEmissions!, rfSurvivingIndices.AsSpan(0, survEmissionCount), rfSurvivingEmissions!);

                    Vec3d bodyForward = FrameRotation.Rotate(radarToWorld, new Vec3d(1.0, 0.0, 0.0));
                    double cosScan = Math.Clamp(
                        (bodyForward.X * dwell.BeamDirectionWorld.X) +
                        (bodyForward.Y * dwell.BeamDirectionWorld.Y) +
                        (bodyForward.Z * dwell.BeamDirectionWorld.Z),
                        -1.0, 1.0);
                    double scanAngleRad = Math.Acos(cosScan);

                    int detCount = FrontEndReceiver.EvaluateRadarTargetsPrevalidated(
                        rfFilteredTargets.AsSpan(0, survTargetCount),
                        rfSurvivingEmissions.AsSpan(0, survEmissionCount),
                        in radarTx,
                        in radarRx,
                        in radarFrontEnd,
                        radarPosM,
                        velMps,
                        dwell.BeamDirectionWorld,
                        scanAngleRad,
                        dwell.Mode,
                        rfFilteredTargetRcs.AsSpan(0, survTargetCount),
                        rfFilteredTargetLoss.AsSpan(0, survTargetCount),
                        chaffClouds,
                        ref random[0],
                        rfDetectionScratch!);

                    double expectedRangeRate = ResolveExpectedTrackRangeRate(tracks, slotRadarCommands![i].DesignatedTrackId, radarPosM, velMps, simTimeS, in trackerCfg);
                    uint designatedTrackId = slotRadarCommands![i].DesignatedTrackId;
                    EntityHandle designatedHint = ResolveDesignatedTargetHint(tracks, designatedTrackId, slotRadarCommands![i].DesignatedTargetHint);
                    bool designatedWithoutHint = designatedTrackId != 0 && designatedHint == default;
                    for (int d = 0; d < detCount; d++)
                    {
                        RfDetection rawDet = rfDetectionScratch![d];
                        bool hasExpected = DetectionHasExpectedTrackRangeRate(designatedHint, designatedWithoutHint, rawDet.Target);
                        rfDetectionScratch[d] = rawDet with
                        {
                            ExpectedTrackRangeRateMps = hasExpected ? expectedRangeRate : 0.0,
                            HasExpectedTrackRangeRate = hasExpected,
                        };
                    }
                    int outCount = CounterCountermeasureGate.Evaluate(
                        rfDetectionScratch.AsSpan(0, detCount),
                        in dwellRx,
                        in radarCcm,
                        rfCcmOutcomeScratch!);

                    // Emitting dwell: the tracker receives the resolved profile's effective receiver center
                    // frequency (profile receiver retuned by any active frequency agility), never the base one.
                    double profileTrackerCenterFrequencyHz = dwellRx.CenterFrequencyHz;
                    TrackerAndFusion.Step(
                        tracks,
                        rfCcmOutcomeScratch.AsSpan(0, outCount),
                        simTimeS,
                        radarPosM,
                        velMps,
                        profileTrackerCenterFrequencyHz,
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
                    coastBaseRadarRx.CenterFrequencyHz,
                    in trackerCfg,
                    ref slotNextTrackId![i]);
            }
        }

        // Phase 4B EO/IR layer: advance physical DIRCM turrets and evaluate blind IR seekers
        // before RF Barrier 5. IR ordnances get their angle-rate track from IrSeekerKernel and
        // are skipped by the RF tracker loop below.
        UpdateDircmAndIrSeekers(simTimeS);
        UpdateFusionAfterSensors(simTimeS);

        // Barrier 5: Update guided ordnance tracks strictly via TrackerAndFusion.QueryOrdnanceTrackEstimate.
        for (int w = 0; w < capacity; w++)
        {
            if (!Entities.Occupied[w] || pendingDespawn![w] || slotKind![w] != SimEntityKind.Ordnance ||
                ordnanceSetups![w].Definition.Guidance is null)
            {
                continue;
            }

            if (ordnanceSetups[w]!.Definition.SarhSeeker is { } sarhSpec)
            {
                UpdateSarhOrdnance(w, sarhSpec, simTimeS, chaffClouds);
                continue;
            }

            if (ordnanceSetups[w]!.Definition.IrSeeker is not null)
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

            Span<TrackSlot> sourceTracks = GetRadarTrackSpan((int)sourceOwner.Index);
            uint trackId;
            TrackerConfig sourceTracker = sourceRadar.Tracker;
            if (activeSeeker)
            {
                trackId = ordnanceSeekerTrackIds![w] != 0
                    ? ordnanceSeekerTrackIds[w]
                    : slotRadarCommands![w].DesignatedTrackId;
                if (trackId == 0 && ordnanceSeekerCueValid![w])
                {
                    if (TryGetSlotKinematics((int)sourceOwner.Index, out Vec3d seekerBodyPosM, out _, out Quatd seekerBodyToWorld))
                    {
                        ComputeSensorPose(seekerBodyPosM, seekerBodyToWorld, in slotRadarMounts![sourceOwner.Index], out Vec3d seekerSensorPosM, out Quatd seekerSensorToWorld);
                        OwnShipSensorError seekerError = GetOwnShipSensorError((int)sourceOwner.Index);
                        Vec3d seekerSensorVelocityUnused = default;
                        OwnShipSensorError.Apply(in seekerError, ref seekerSensorPosM, ref seekerSensorVelocityUnused, ref seekerSensorToWorld);
                        var basket = new SeekerAcquisitionBasket(
                            ordnanceSeekerCuePositions![w],
                            ordnanceSeekerCueVelocities![w],
                            ordnanceSeekerCueMaxRanges![w],
                            ordnanceSeekerCueMaxAngles![w],
                            ordnanceSeekerCueTimes![w]);
                        trackId = TrackerAndFusion.SelectBasketTrack(
                            sourceTracks,
                            simTimeS,
                            seekerSensorPosM,
                            in basket,
                            in sourceTracker);
                    }
                }
                else if (trackId == 0)
                {
                    for (int t = 0; t < sourceTracks.Length; t++)
                    {
                        ref readonly TrackSlot cand = ref sourceTracks[t];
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

            ordnanceTracks![w] = TrackerAndFusion.QueryOrdnanceTrackEstimate(
                sourceTracks,
                trackId,
                simTimeS,
                in sourceTracker);
        }
    }

    /// <summary>
    /// Builds one radar dwell's two-way target list: non-chaff airframes/ordnance/ballistics first, then the
    /// per-target in-cell chaff interference stamped onto those descriptors, then chaff clouds resolved outside
    /// every non-chaff target's range/angle/Doppler cell as independent competing scatterers. A single cloud is
    /// never both same-cell interference and a resolved descriptor on the same dwell.
    /// </summary>
    private int BuildRadarTargetDescriptors(
        int radarSlot,
        EntityHandle selfHandle,
        RfTargetDescriptor[] dest,
        Vec3d radarPosM,
        in RfEmission radarTx,
        in RfReceiverSpec radarRx,
        in ScheduledDwell dwell,
        ChaffBistaticCellSpec? bistaticCell = null)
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
                        PropulsionKind = afDef.PropulsionKind,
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
                            PropulsionKind = RfTargetPropulsionKind.Missile,
                        };
                    }

                    break;

                case SimEntityKind.Ballistic:
                    BallisticDefinition balDef = ballisticSetups![t]!.Definition;
                    BallisticState bs = ballisticStates![t];
                    if (balDef.Kind != BallisticKind.Chaff && balDef.Rcs is { } balRcs)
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
                            PropulsionKind = RfTargetPropulsionKind.None,
                        };
                    }

                    break;
            }
        }

        // Partition the tick's chaff clouds against every non-chaff target of this dwell. A cloud in-cell with
        // any non-chaff target is absorbed as that target's same-cell interference (single owner, nearest cell);
        // only clouds outside every target cell are emitted as independent resolved scatterers. Never both.
        ReadOnlySpan<ChaffCloudDescriptor> clouds = rfChaffCloudScratch.AsSpan(0, rfChaffCloudCount);
        if (clouds.Length > 0)
        {
            Span<double> inCellRcs = rfInCellChaffScratch.AsSpan(0, count);
            Span<int> resolvedIndices = rfResolvedChaffScratch.AsSpan(0, clouds.Length);
            double wavelengthM;
            RfBand chaffBand;
            int resolvedCount;
            if (bistaticCell is { } bistatic)
            {
                wavelengthM = bistatic.WavelengthM;
                chaffBand = bistatic.Band;
                resolvedCount = ChaffObscuration.PartitionInCellBistaticRcsM2(
                    dest.AsSpan(0, count), clouds, in bistatic, inCellRcs, resolvedIndices);
            }
            else
            {
                wavelengthM = RfMath.SpeedOfLightMps / radarTx.CenterFrequencyHz;
                chaffBand = radarTx.Band;
                double effectiveBandwidthHz = Math.Max(radarRx.BandwidthHz, radarTx.BandwidthHz);
                double cpiTimeS = Math.Max(1e-6, dwell.DwellS > 0.0 ? dwell.DwellS : 1e-3);
                var cell = new ChaffCellSpec
                {
                    RadarPosM = radarPosM,
                    WavelengthM = wavelengthM,
                    RangeHalfWidthM = 0.25 * RfMath.SpeedOfLightMps / Math.Max(1.0, effectiveBandwidthHz),
                    AngleHalfWidthRad = radarTx.Antenna.HalfBeamwidthRad,
                    DopplerHalfWidthHz = 1.0 / cpiTimeS,
                    HasDoppler = radarRx.Coherence == RfCoherenceMode.CoherentPulseDoppler,
                    Band = radarTx.Band,
                    CoherentIntegrationTimeS = cpiTimeS,
                };
                resolvedCount = ChaffObscuration.PartitionInCellRcsM2(
                    dest.AsSpan(0, count), clouds, in cell, inCellRcs, resolvedIndices);
            }

            for (int j = 0; j < count; j++)
            {
                dest[j] = dest[j] with { InCellChaffRcsM2 = inCellRcs[j] };
            }

            for (int r = 0; r < resolvedCount; r++)
            {
                ref readonly ChaffCloudDescriptor cloud = ref clouds[resolvedIndices[r]];
                if (count >= dest.Length)
                {
                    throw new InvalidOperationException("Radar target descriptor capacity exceeded by resolved chaff.");
                }

                // RfMath.QueryRcsM2 applies the aircraft-style BandResonanceMultiplier to every RcsProfile.
                // Resolved chaff is isotropic, so pre-compensate that multiplier here and supply the dipole
                // resonance at the actual carrier; QueryRcsM2 then returns exactly EffectiveRcsM2 * resonance.
                double resolvedRcs = ChaffObscuration.ResolvedChaffRcsM2(
                    cloud.EffectiveRcsM2,
                    RfMath.SpeedOfLightMps / wavelengthM,
                    cloud.DesignFrequencyHz,
                    cloud.ResonanceHalfWidthHz);
                double rcs = resolvedRcs / RfMath.BandResonanceMultiplier(chaffBand);
                dest[count++] = new RfTargetDescriptor
                {
                    Target = cloud.Cloud,
                    PositionM = cloud.PositionM,
                    VelocityMps = cloud.VelocityMps,
                    BodyToWorld = new Quatd(0.0, 0.0, 0.0, 1.0),
                    Rcs = new RcsProfile { NoseRcsM2 = rcs, BeamRcsM2 = rcs, TailRcsM2 = rcs },
                    PhysicalLengthM = ballisticSetups![(int)cloud.Cloud.Index]!.Definition.CaliberM,
                    SwerlingCase = 1,
                    PropulsionKind = RfTargetPropulsionKind.Chaff,
                };
            }
        }

        rfTargetPoolCount = count;
        return count;
    }

    /// <summary>
    /// Snapshots every active chaff cloud of the current ballistic SoA state once per sensor tick for the
    /// attenuation and resolution-cell kernels. Scratch only: rebuilt each tick, not hashed or copied.
    /// </summary>
    private void BuildChaffCloudDescriptors()
    {
        int capacity = Entities.Generations.Length;
        int count = 0;
        for (int t = 0; t < capacity; t++)
        {
            if (!Entities.Occupied[t] || pendingDespawn![t] || slotKind![t] != SimEntityKind.Ballistic)
            {
                continue;
            }

            BallisticDefinition def = ballisticSetups![t]!.Definition;
            if (def.Kind != BallisticKind.Chaff)
            {
                continue;
            }

            BallisticState bs = ballisticStates![t];
            if (!bs.Active || !(bs.Intensity > 0.0))
            {
                continue;
            }

            double radiusM = def.EvaluateCloudRadiusM(bs.FlightTimeS);
            double extinctionPerM = def.EvaluateChaffExtinctionCoeffPerM(bs.FlightTimeS, bs.Intensity);
            ChaffObscurationParameters? obscuration = def.Obscuration;
            rfChaffCloudScratch![count++] = new ChaffCloudDescriptor
            {
                Cloud = EntityHandle.Create((uint)t, Entities.Generations[t]),
                PositionM = bs.PositionM,
                VelocityMps = bs.VelocityMps,
                RadiusM = radiusM,
                EffectiveRcsM2 = def.PeakRcsM2 is { } peakRcs ? peakRcs * bs.Intensity : 0.0,
                ExtinctionCoeffPerM = extinctionPerM,
                DesignFrequencyHz = obscuration?.ResonanceFrequencyHz ?? 0.0,
                ResonanceHalfWidthHz = obscuration?.ResonanceHalfWidthHz ?? 0.0,
                DopplerSpreadMps = obscuration?.DopplerSpreadMps ?? 0.0,
            };
        }

        rfChaffCloudCount = count;
    }

    private static int CopyOtherEmissions(ReadOnlySpan<RfEmission> bus, EntityHandle selfHandle, RfReceiverRole receiverRole, RfEmission[] dest)
    {
        bool twoWayOnly = receiverRole == RfReceiverRole.TwoWayRadar;
        int count = 0;
        for (int i = 0; i < bus.Length; i++)
        {
            ref readonly RfEmission e = ref bus[i];
            if (e.Emitter == selfHandle)
            {
                continue;
            }

            if (twoWayOnly &&
                e.WaveformKind != RfWaveformKind.NoiseJammer &&
                e.WaveformKind != RfWaveformKind.DrfmRepeater &&
                e.WaveformKind != RfWaveformKind.PassiveReturn)
            {
                continue;
            }

            dest[count++] = e;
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

    /// <summary>
    /// Resolves the entity handle associated with a designated track: an explicit
    /// DesignatedTargetHint wins; otherwise the track's LastTargetHint is used. A legal
    /// DesignatedTrackId with a default hint must not silently disable expected-range-rate gating.
    /// </summary>
    internal static EntityHandle ResolveDesignatedTargetHint(ReadOnlySpan<TrackSlot> tracks, uint trackId, EntityHandle explicitHint)
    {
        if (explicitHint != default)
        {
            return explicitHint;
        }

        if (trackId == 0)
        {
            return default;
        }

        for (int i = 0; i < tracks.Length; i++)
        {
            if (tracks[i].TrackId == trackId && tracks[i].LastTargetHint != default)
            {
                return tracks[i].LastTargetHint;
            }
        }

        return default;
    }

    /// <summary>
    /// True when the expected track range-rate belongs on this detection: the designated
    /// track had no resolvable target handle (legacy whole-dwell association), or the
    /// detection targets the resolved designated handle.
    /// </summary>
    internal static bool DetectionHasExpectedTrackRangeRate(EntityHandle designatedHint, bool designatedWithoutHint, EntityHandle detectionTarget) =>
        designatedWithoutHint || (designatedHint != default && detectionTarget == designatedHint);

    private void ClearRfSlot(uint idx)
    {
        slotRadars![idx] = null;
        slotRadarMounts![idx] = default;
        slotRadarCommands![idx] = default;
        slotApertureStates![idx] = default;
        int trackOffset = slotTrackOffsets![idx];
        int trackCount = slotTrackCounts![idx];
        if (trackCount > 0 || trackOffset >= 0)
        {
            FreeTrackBlock(trackOffset, trackCount);
            slotTrackOffsets[idx] = -1;
            slotTrackCounts[idx] = 0;
        }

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
        ordnanceSeekerCuePositions![idx] = default;
        ordnanceSeekerCueVelocities![idx] = default;
        ordnanceSeekerCueTimes![idx] = 0.0;
        ordnanceSeekerCueMaxRanges![idx] = 0.0;
        ordnanceSeekerCueMaxAngles![idx] = 0.0;
        ordnanceSeekerCueValid![idx] = false;
        ownShipSensorPositionErrors![idx] = default;
        ownShipSensorVelocityErrors![idx] = default;
        ownShipSensorAttitudeErrors![idx] = default;
    }

    private void CopyRfTo(SimWorld destination)
    {
        if (trackArena is null || destination.trackArena is null || trackArena.Length != destination.trackArena.Length)
        {
            throw new InvalidOperationException("Snapshot track arena capacities do not match.");
        }

        slotRadars!.CopyTo(destination.slotRadars!, 0);
        slotRadarMounts!.CopyTo(destination.slotRadarMounts!, 0);
        // RadarCommand is a value struct, so the array copy preserves OverridePrfRegime and PrfRegime.
        slotRadarCommands!.CopyTo(destination.slotRadarCommands!, 0);
        slotApertureStates!.CopyTo(destination.slotApertureStates!, 0);
        trackArena.CopyTo(destination.trackArena, 0);
        slotTrackOffsets!.CopyTo(destination.slotTrackOffsets!, 0);
        slotTrackCounts!.CopyTo(destination.slotTrackCounts!, 0);
        freeBlockOffsets!.CopyTo(destination.freeBlockOffsets!, 0);
        freeBlockLengths!.CopyTo(destination.freeBlockLengths!, 0);
        destination.freeBlockCount = freeBlockCount;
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
        ordnanceSeekerCuePositions!.CopyTo(destination.ordnanceSeekerCuePositions!, 0);
        ordnanceSeekerCueVelocities!.CopyTo(destination.ordnanceSeekerCueVelocities!, 0);
        ordnanceSeekerCueTimes!.CopyTo(destination.ordnanceSeekerCueTimes!, 0);
        ordnanceSeekerCueMaxRanges!.CopyTo(destination.ordnanceSeekerCueMaxRanges!, 0);
        ordnanceSeekerCueMaxAngles!.CopyTo(destination.ordnanceSeekerCueMaxAngles!, 0);
        ordnanceSeekerCueValid!.CopyTo(destination.ordnanceSeekerCueValid!, 0);
        ownShipSensorPositionErrors!.CopyTo(destination.ownShipSensorPositionErrors!, 0);
        ownShipSensorVelocityErrors!.CopyTo(destination.ownShipSensorVelocityErrors!, 0);
        ownShipSensorAttitudeErrors!.CopyTo(destination.ownShipSensorAttitudeErrors!, 0);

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
            writer.Write(cmd.OverridePrfRegime);
            writer.Write((byte)cmd.PrfRegime);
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

            // Schema 17+: hash the slot's reserved arena offset and track count followed by
            // exactly its allocated slice in track order. Placement is semantically
            // relevant because allocation is first-fit; the free-block list is hashed once
            // after all slots in WriteMultiBodyHash.
            writer.Write(world.slotTrackOffsets![slot]);
            Span<TrackSlot> tracks = world.GetRadarTrackSpan(slot);
            writer.Write(tracks.Length);
            for (int t = 0; t < tracks.Length; t++)
            {
                ref readonly TrackSlot trk = ref tracks[t];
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

                bool extended = trk.Confidence != TrackConfidence.Nominal || trk.ContributorMask != 0UL ||
                                trk.LastFusedTick != 0u || trk.HasValidRange != !trk.IsAngleOnly;
                if (extended)
                {
                    writer.Write((byte)trk.Confidence);
                    writer.Write(trk.HasValidRange);
                    writer.Write(trk.ContributorMask);
                    writer.Write(trk.LastFusedTick);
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
            writer.Write(world.ordnanceSeekerCueValid![slot]);
            if (world.ordnanceSeekerCueValid[slot])
            {
                WriteVector(writer, world.ordnanceSeekerCuePositions![slot]);
                WriteVector(writer, world.ordnanceSeekerCueVelocities![slot]);
                writer.Write(world.ordnanceSeekerCueTimes![slot]);
                writer.Write(world.ordnanceSeekerCueMaxRanges![slot]);
                writer.Write(world.ordnanceSeekerCueMaxAngles![slot]);
            }
        }

        WriteVector(writer, world.ownShipSensorPositionErrors![slot]);
        WriteVector(writer, world.ownShipSensorVelocityErrors![slot]);
        WriteVector(writer, world.ownShipSensorAttitudeErrors![slot]);
    }

#if SIM_INVARIANTS
    private void CheckChaffInvariants()
    {
        if (rfChaffCloudCount < 0 || rfChaffCloudCount > rfChaffCloudScratch!.Length)
        {
            throw new InvalidOperationException("Chaff cloud scratch count out of bounds.");
        }

        for (int i = 0; i < rfChaffCloudCount; i++)
        {
            ref readonly ChaffCloudDescriptor cloud = ref rfChaffCloudScratch[i];
            if (!double.IsFinite(cloud.PositionM.X) || !double.IsFinite(cloud.PositionM.Y) || !double.IsFinite(cloud.PositionM.Z) ||
                !double.IsFinite(cloud.VelocityMps.X) || !double.IsFinite(cloud.VelocityMps.Y) || !double.IsFinite(cloud.VelocityMps.Z) ||
                !double.IsFinite(cloud.RadiusM) || cloud.RadiusM < 0.0 ||
                !double.IsFinite(cloud.EffectiveRcsM2) || cloud.EffectiveRcsM2 < 0.0 ||
                !double.IsFinite(cloud.ExtinctionCoeffPerM) || cloud.ExtinctionCoeffPerM < 0.0 ||
                !double.IsFinite(cloud.DesignFrequencyHz) || cloud.DesignFrequencyHz < 0.0 ||
                !double.IsFinite(cloud.ResonanceHalfWidthHz) || cloud.ResonanceHalfWidthHz < 0.0 ||
                !double.IsFinite(cloud.DopplerSpreadMps) || cloud.DopplerSpreadMps < 0.0)
            {
                throw new InvalidOperationException("Invalid SoA chaff cloud descriptor.");
            }

            if (cloud.DesignFrequencyHz > 0.0)
            {
                BallisticDefinition def = ballisticSetups![(int)cloud.Cloud.Index]!.Definition;
                ChaffObscurationParameters obscuration = def.Obscuration
                    ?? throw new InvalidOperationException("Chaff cloud has resonance without obscuration parameters.");
                if (cloud.RadiusM < obscuration.InitialRadiusM - 1e-9 || cloud.RadiusM > obscuration.MaxCloudRadiusM + 1e-9)
                {
                    throw new InvalidOperationException("Chaff cloud radius outside its bloom bounds.");
                }
            }
        }
    }

    private void CheckTrackArenaInvariants()
    {
        int capacity = Entities.Generations.Length;
        if (trackArena is null || slotTrackOffsets is null || slotTrackCounts is null ||
            freeBlockOffsets is null || freeBlockLengths is null ||
            slotTrackOffsets.Length != capacity || slotTrackCounts.Length != capacity ||
            freeBlockOffsets.Length != capacity + 1 || freeBlockLengths.Length != capacity + 1 ||
            freeBlockCount < 0 || freeBlockCount > freeBlockOffsets.Length)
        {
            throw new InvalidOperationException("Radar track arena structures are inconsistent.");
        }

        int arenaLength = trackArena.Length;
        int freeTotal = 0;
        for (int f = 0; f < freeBlockCount; f++)
        {
            int freeOffset = freeBlockOffsets[f];
            int freeLength = freeBlockLengths[f];
            if (freeLength <= 0 || freeOffset < 0 || freeLength > arenaLength - freeOffset)
            {
                throw new InvalidOperationException("Radar free-block list contains an invalid range.");
            }

            if (f > 0)
            {
                int previousOffset = freeBlockOffsets[f - 1];
                int previousEnd = previousOffset + freeBlockLengths[f - 1];
                if (freeOffset <= previousOffset || previousEnd >= freeOffset)
                {
                    throw new InvalidOperationException(
                        "Radar free blocks must be sorted, non-overlapping, and fully coalesced.");
                }
            }

            freeTotal += freeLength;
        }

        int allocatedTotal = 0;
        for (int slot = 0; slot < capacity; slot++)
        {
            int offset = slotTrackOffsets[slot];
            int count = slotTrackCounts[slot];
            bool inactive = !Entities.Occupied[slot] || pendingDespawn![slot];
            if (inactive)
            {
                if (offset != -1 || count != 0)
                {
                    throw new InvalidOperationException("Inactive slot must not own a radar track block.");
                }

                continue;
            }

            RadarDefinition? radar = slotRadars![slot];
            if (radar is null)
            {
                if (offset != -1 || count != 0)
                {
                    throw new InvalidOperationException("Radar-less slot must not own a radar track block.");
                }

                continue;
            }

            int expectedCount = radar.Tracker.ResolveMaxTracks();
            if (expectedCount < 1 || expectedCount > TrackerAndFusion.MaxTracks || count != expectedCount)
            {
                throw new InvalidOperationException("Active radar slot's track count does not match its configured capacity.");
            }

            if (offset < 0 || count > arenaLength - offset)
            {
                throw new InvalidOperationException("Active radar slot's track block lies outside the track arena.");
            }

            int end = offset + count;
            for (int prior = 0; prior < slot; prior++)
            {
                int priorCount = slotTrackCounts[prior];
                if (priorCount <= 0)
                {
                    continue;
                }

                int priorOffset = slotTrackOffsets[prior];
                if (offset < priorOffset + priorCount && priorOffset < end)
                {
                    throw new InvalidOperationException("Radar track blocks overlap.");
                }
            }

            for (int f = 0; f < freeBlockCount; f++)
            {
                int freeOffset = freeBlockOffsets[f];
                int freeEnd = freeOffset + freeBlockLengths[f];
                if (offset < freeEnd && freeOffset < end)
                {
                    throw new InvalidOperationException("Radar track block overlaps a free block.");
                }
            }

            allocatedTotal += count;
            for (int t = 0; t < count; t++)
            {
                ref readonly TrackSlot trk = ref trackArena[offset + t];
                if (trk.State != TrackLifecycleState.Dropped)
                {
                    TrackerAndFusion.AssertTrackInvariants(in trk, radar.Tracker.Kind);
                }
            }
        }

        if (allocatedTotal + freeTotal != arenaLength)
        {
            throw new InvalidOperationException("Radar track arena partition does not cover its full capacity.");
        }
    }

    private void CheckRfInvariants(int slot)
    {
        if (slotRadars![slot] is not null)
        {
            RadarCommand cmd = slotRadarCommands![slot];
            if (!Enum.IsDefined(cmd.Mode) ||
                (cmd.OverridePrfRegime && !Enum.IsDefined(cmd.PrfRegime)) ||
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

            RadarDefinition mountedRadar = slotRadars[slot]!;
            if (mountedRadar.Aperture.Steering == RfSteeringKind.Esa)
            {
                if (ap.SearchAccumS < 0.0 || ap.SearchAccumS >= 1.0)
                {
                    throw new InvalidOperationException("Invalid ESA SearchAccumS phase.");
                }
            }
            else
            {
                double maxSearchAccum = 1.0 / Math.Max(0.1, mountedRadar.Aperture.SearchRateHz);
                if (ap.SearchAccumS < -1e-12 || ap.SearchAccumS > maxSearchAccum + 1e-12)
                {
                    throw new InvalidOperationException("Invalid MSA SearchAccumS accumulator.");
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
