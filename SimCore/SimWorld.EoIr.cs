using System;
using System.IO;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Phase 4B electro-optical / infrared world layer: physical DIRCM turrets and blind
/// Gen 1-3 IR seeker scene assembly. The scene handed to <see cref="IrSeekerKernel"/> is
/// built exclusively from physical emission templates, flare burn states and the solar
/// disk; no entity identity, faction, afterburner label or flare-type flag is passed.
/// </summary>
public sealed partial class SimWorld
{
    private const double SunAngularRadiusRad = 0.00465;
    private const double GasConstantAirJPerKgK = 287.05287;
    private const double DenseCloudOpticalDepth = 6.9;

    private CloudVolumeField? eoIrCloudField;
    private Vec3d eoIrSunDirectionWorld = new(0.0, 0.0, 1.0);
    private RadiantPrimitive[]? eoIrPrimitiveScratch;
    private ThermalSourceProfile[]? eoIrThermalScratch;
    private OpticalEnvironment?[]? dircmEnvironments;
    private OpticalEnvironment?[]? irEnvironments;
    private CpuIirRasterizer? iirRasterizer;

    // Phase 4D-1 platform EO/IR & shared laser bus pools (preallocated, 0 B hot-path).
    private IrstSpec?[]? irstSpecs;
    private SensorMountSpec[]? irstMounts;
    private IrstState[]? irstStates;
    private IrstCommand[]? irstCommands;
    private IrstDiagnostics[]? irstDiagnostics;
    private MawsSpec?[]? mawsSpecs;
    private SensorMountSpec[]? mawsMounts;
    private MawsState[]? mawsStates;
    private MawsDiagnostics[]? mawsDiagnostics;
    private LwrSpec?[]? lwrSpecs;
    private SensorMountSpec[]? lwrMounts;
    private LwrState[]? lwrStates;
    private LwrDiagnostics[]? lwrDiagnostics;
    private LaserEmission[]? laserBus;
    private int[]? laserBusOwnerSlot;
    private LaserEmission[]? lwrVisibleLasers;
    private int laserBusCount;
    public int LaserBusCount => laserBusCount;
    private bool[]? dircmMawsCued;
    private OrdnanceNavState[]? ordnanceNavStates;
    private GuidanceChannelBank[]? ordnanceChannelBanks;

    private void AllocateEoIrPools(int entityCapacity)
    {
        eoIrPrimitiveScratch = new RadiantPrimitive[(entityCapacity * ThermalSignatureModel.MaxPrimitivesPerSource) + 8];
        eoIrThermalScratch = new ThermalSourceProfile[entityCapacity];
        dircmEnvironments = new OpticalEnvironment?[entityCapacity];
        irEnvironments = new OpticalEnvironment?[entityCapacity];
        iirRasterizer = new CpuIirRasterizer();
        irstSpecs = new IrstSpec?[entityCapacity];
        irstMounts = new SensorMountSpec[entityCapacity];
        irstStates = new IrstState[entityCapacity];
        irstCommands = new IrstCommand[entityCapacity];
        irstDiagnostics = new IrstDiagnostics[entityCapacity];
        mawsSpecs = new MawsSpec?[entityCapacity];
        mawsMounts = new SensorMountSpec[entityCapacity];
        mawsStates = new MawsState[entityCapacity];
        mawsDiagnostics = new MawsDiagnostics[entityCapacity];
        lwrSpecs = new LwrSpec?[entityCapacity];
        lwrMounts = new SensorMountSpec[entityCapacity];
        lwrStates = new LwrState[entityCapacity];
        lwrDiagnostics = new LwrDiagnostics[entityCapacity];
        laserBus = new LaserEmission[Math.Max(16, entityCapacity * 2)];
        laserBusOwnerSlot = new int[Math.Max(16, entityCapacity * 2)];
        lwrVisibleLasers = new LaserEmission[Math.Max(16, entityCapacity * 2)];
        laserBusCount = 0;
        dircmMawsCued = new bool[entityCapacity];
        ordnanceNavStates = new OrdnanceNavState[entityCapacity];
        ordnanceChannelBanks = new GuidanceChannelBank[entityCapacity];
    }

    private ulong IrstSeedForSlot(uint idx) => ((ulong)(idx + 1) * 0x51A7D0E14B29C3UL) ^ ConfigSetHash;

    private static void ResolveEoIr4D1Mounts(
        SimDefSet assets,
        System.Collections.Generic.IReadOnlyList<SensorMountSpec> mounts,
        out IrstSpec? irst,
        out SensorMountSpec irstMount,
        out MawsSpec? maws,
        out SensorMountSpec mawsMount,
        out LwrSpec? lwr,
        out SensorMountSpec lwrMount)
    {
        irst = null;
        irstMount = default;
        maws = null;
        mawsMount = default;
        lwr = null;
        lwrMount = default;
        for (int i = 0; i < mounts.Count; i++)
        {
            SensorMountSpec m = mounts[i];
            if (m.Kind is not (SensorMountKind.Irst or SensorMountKind.Maws or SensorMountKind.Lwr))
            {
                continue;
            }

            string path = SimDef.NormalizePackPath(m.AssetPath);
            switch (m.Kind)
            {
                case SensorMountKind.Irst:
                    if (irst is not null)
                    {
                        throw new ArgumentException("Duplicate IRST mount on single entity.", nameof(mounts));
                    }

                    if (!assets.Irsts.TryGetValue(path, out IrstSpec? irstDef))
                    {
                        throw new ArgumentException("Mounted IRST asset not found in SimDefSet.", nameof(assets));
                    }

                    irst = irstDef;
                    irstMount = m;
                    break;
                case SensorMountKind.Maws:
                    if (maws is not null)
                    {
                        throw new ArgumentException("Duplicate MAWS mount on single entity.", nameof(mounts));
                    }

                    if (!assets.MawsSystems.TryGetValue(path, out MawsSpec? mawsDef))
                    {
                        throw new ArgumentException("Mounted MAWS asset not found in SimDefSet.", nameof(assets));
                    }

                    maws = mawsDef;
                    mawsMount = m;
                    break;
                case SensorMountKind.Lwr:
                    if (lwr is not null)
                    {
                        throw new ArgumentException("Duplicate LWR mount on single entity.", nameof(mounts));
                    }

                    if (!assets.Lwrs.TryGetValue(path, out LwrSpec? lwrDef))
                    {
                        throw new ArgumentException("Mounted LWR asset not found in SimDefSet.", nameof(assets));
                    }

                    lwr = lwrDef;
                    lwrMount = m;
                    break;
            }
        }
    }

    private void InitializeEoIr4D1Slots(
        uint idx,
        SimDefSet assets,
        System.Collections.Generic.IReadOnlyList<SensorMountSpec> mounts)
    {
        ResolveEoIr4D1Mounts(assets, mounts, out IrstSpec? irst, out SensorMountSpec irstMount,
            out MawsSpec? maws, out SensorMountSpec mawsMount, out LwrSpec? lwr, out SensorMountSpec lwrMount);
        irstSpecs![idx] = irst;
        irstMounts![idx] = irstMount;
        irstStates![idx] = irst is null ? default : IrstKernel.InitializeState(IrstSeedForSlot(idx));
        irstCommands![idx] = default;
        irstDiagnostics![idx] = default;
        mawsSpecs![idx] = maws;
        mawsMounts![idx] = mawsMount;
        mawsStates![idx] = maws is null ? default : MawsKernel.InitializeState();
        mawsDiagnostics![idx] = default;
        lwrSpecs![idx] = lwr;
        lwrMounts![idx] = lwrMount;
        lwrStates![idx] = lwr is null ? default : LwrKernel.InitializeState();
        lwrDiagnostics![idx] = default;
        dircmMawsCued![idx] = false;
    }

    public void SetIrstCommand(EntityHandle handle, in IrstCommand command)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(handle) || irstSpecs![handle.Index] is null)
        {
            throw new ArgumentException("Handle does not reference a live platform with an IRST mount.", nameof(handle));
        }

        irstCommands![handle.Index] = command;
    }

    public bool TryGetIrstState(EntityHandle handle, out IrstState stateOut, out IrstDiagnostics diagnosticsOut)
    {
        if (isMultiBody && Entities.IsAlive(handle) && irstSpecs![handle.Index] is not null)
        {
            stateOut = irstStates![handle.Index];
            diagnosticsOut = irstDiagnostics![handle.Index];
            return true;
        }

        stateOut = default;
        diagnosticsOut = default;
        return false;
    }

    public bool TryGetMawsState(EntityHandle handle, out MawsState stateOut, out MawsDiagnostics diagnosticsOut)
    {
        if (isMultiBody && Entities.IsAlive(handle) && mawsSpecs![handle.Index] is not null)
        {
            stateOut = mawsStates![handle.Index];
            diagnosticsOut = mawsDiagnostics![handle.Index];
            return true;
        }

        stateOut = default;
        diagnosticsOut = default;
        return false;
    }

    public bool TryGetLwrState(EntityHandle handle, out LwrState stateOut, out LwrDiagnostics diagnosticsOut)
    {
        if (isMultiBody && Entities.IsAlive(handle) && lwrSpecs![handle.Index] is not null)
        {
            stateOut = lwrStates![handle.Index];
            diagnosticsOut = lwrDiagnostics![handle.Index];
            return true;
        }

        stateOut = default;
        diagnosticsOut = default;
        return false;
    }

    public ReadOnlySpan<LaserEmission> GetActiveLaserEmissions() =>
        laserBus is null ? ReadOnlySpan<LaserEmission>.Empty : laserBus.AsSpan(0, laserBusCount);

    public void SetGuidanceChannelSample(EntityHandle handle, GuidanceChannelSlot slot, in GuidanceChannelSample sample)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(handle) || slotKind![handle.Index] != SimEntityKind.Ordnance)
        {
            throw new ArgumentException("Handle does not reference a live ordnance entity.", nameof(handle));
        }

        if ((uint)slot >= 4)
        {
            throw new ArgumentOutOfRangeException(nameof(slot));
        }

        ordnanceChannelBanks![handle.Index][(int)slot] = sample;
    }

    public bool TryGetGuidanceChannelBank(EntityHandle handle, out GuidanceChannelBank bankOut)
    {
        if (isMultiBody && Entities.IsAlive(handle) && slotKind![handle.Index] == SimEntityKind.Ordnance &&
            ordnanceChannelBanks is not null)
        {
            bankOut = ordnanceChannelBanks[handle.Index];
            return true;
        }

        bankOut = default;
        return false;
    }

    public bool TryGetHybridGncEstimate(EntityHandle handle, out HybridGncEstimate estimateOut)
    {
        if (TryGetGuidanceChannelBank(handle, out GuidanceChannelBank bank))
        {
            estimateOut = HybridGncKernel.FuseChannels(in bank);
            return true;
        }

        estimateOut = default;
        return false;
    }

    public bool TryGetOrdnanceNavState(EntityHandle handle, out OrdnanceNavState navStateOut)
    {
        if (isMultiBody && Entities.IsAlive(handle) && slotKind![handle.Index] == SimEntityKind.Ordnance &&
            ordnanceNavStates is not null)
        {
            navStateOut = ordnanceNavStates[handle.Index];
            return true;
        }

        navStateOut = default;
        return false;
    }

    private ulong IirSeedForSlot(uint idx) => ((ulong)(idx + 1) * 0xD1B54A32D192ED03UL) ^ ConfigSetHash;

    /// <summary>
    /// Installs an optional optical cloud field used by DIRCM propagation and IR seeker
    /// path integration. Disable by passing null. Only entities with IR seekers or DIRCM
    /// mounts are affected; all existing RF/kinematic behavior is unchanged.
    /// </summary>
    public void SetEoIrCloudField(CloudVolumeField? clouds)
    {
        eoIrCloudField = clouds;
        RefreshEoIrEnvironments();
    }

    private void RefreshEoIrEnvironments()
    {
        if (dircmEnvironments is null || irEnvironments is null)
        {
            return;
        }

        Array.Clear(dircmEnvironments, 0, dircmEnvironments.Length);
        Array.Clear(irEnvironments, 0, irEnvironments.Length);
    }

    /// <summary>Sets the world sun direction (unit vector from receiver toward the sun).</summary>
    public void SetEoIrSunDirectionWorld(Vec3d directionWorld)
    {
        if (!double.IsFinite(directionWorld.X) || !double.IsFinite(directionWorld.Y) || !double.IsFinite(directionWorld.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(directionWorld), "Sun direction must be finite.");
        }

        double norm = Math.Sqrt((directionWorld.X * directionWorld.X) + (directionWorld.Y * directionWorld.Y) +
            (directionWorld.Z * directionWorld.Z));
        if (!(norm > 1e-9))
        {
            throw new ArgumentOutOfRangeException(nameof(directionWorld), "Sun direction must be nonzero.");
        }

        eoIrSunDirectionWorld = new Vec3d(directionWorld.X / norm, directionWorld.Y / norm, directionWorld.Z / norm);
        RefreshEoIrEnvironments();
    }

    private ulong DircmSeedForSlot(uint idx) => ((ulong)(idx + 1) * 0x9E3779B97F4A7C15UL) ^ ConfigSetHash;

    private void InitializeDircmSlot(uint idx, DircmSpec? spec, SensorMountSpec mount)
    {
        dircmSpecs![idx] = spec;
        dircmMounts![idx] = mount;
        dircmStates![idx] = spec is null ? default : DircmKernel.InitializeState(spec, DircmSeedForSlot(idx));
        dircmBeams![idx] = default;
        dircmDiagnostics![idx] = default;
        dircmCues![idx] = default;
    }

    /// <summary>
    /// Sets the external cue for a DIRCM turret. Cues carry an opaque token, world direction,
    /// range, victim passband and dome aspect only. Invalid cues release an engagement.
    /// </summary>
    public void SetDircmCue(EntityHandle handle, in DircmCue cue)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(handle) || dircmSpecs![handle.Index] is null)
        {
            throw new ArgumentException("Handle does not reference a live platform with a DIRCM mount.", nameof(handle));
        }

        if (!cue.Valid)
        {
            dircmCues![handle.Index] = default;
            return;
        }

        double norm = Math.Sqrt((cue.DirectionWorld.X * cue.DirectionWorld.X) +
            (cue.DirectionWorld.Y * cue.DirectionWorld.Y) + (cue.DirectionWorld.Z * cue.DirectionWorld.Z));
        if (!double.IsFinite(norm) || Math.Abs(norm - 1.0) > 1e-6 ||
            !double.IsFinite(cue.RangeM) || cue.RangeM <= 0.0 ||
            !double.IsFinite(cue.DomeCosineAlpha) || cue.DomeCosineAlpha < 0.0 || cue.DomeCosineAlpha > 1.0 ||
            (cue.VictimPassband & ~SpectralBandMask.AllRadiometric) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cue), "DIRCM cue must carry a unit direction, positive range, dome cosine in [0,1] and radiometric passband.");
        }

        dircmCues![handle.Index] = cue;
    }

    public void ClearDircmCue(EntityHandle handle) => SetDircmCue(handle, default);

    public bool TryGetDircmState(EntityHandle handle, out DircmState stateOut)
    {
        if (isMultiBody && Entities.IsAlive(handle) && dircmSpecs![handle.Index] is not null)
        {
            stateOut = dircmStates![handle.Index];
            return true;
        }

        stateOut = default;
        return false;
    }

    public bool TryGetDircmBeam(EntityHandle handle, out DircmBeam beamOut)
    {
        if (isMultiBody && Entities.IsAlive(handle) && dircmSpecs![handle.Index] is not null)
        {
            beamOut = dircmBeams![handle.Index];
            return true;
        }

        beamOut = default;
        return false;
    }

    public bool TryGetDircmDiagnostics(EntityHandle handle, out DircmDiagnostics diagnosticsOut)
    {
        if (isMultiBody && Entities.IsAlive(handle) && dircmSpecs![handle.Index] is not null)
        {
            diagnosticsOut = dircmDiagnostics![handle.Index];
            return true;
        }

        diagnosticsOut = default;
        return false;
    }

    public bool TryGetIrSeekerState(EntityHandle handle, out IrSeekerState stateOut, out IrSeekerDiagnostics diagnosticsOut)
    {
        if (isMultiBody && Entities.IsAlive(handle) && slotKind![handle.Index] == SimEntityKind.Ordnance &&
            ordnanceSetups![handle.Index].Definition.IrSeeker is not null)
        {
            stateOut = ordnanceIrStates![handle.Index];
            diagnosticsOut = ordnanceIrDiagnostics![handle.Index];
            return true;
        }

        stateOut = default;
        diagnosticsOut = default;
        return false;
    }

    public bool TryGetIrSeekerDiagnostics(EntityHandle handle, out IrSeekerDiagnostics diagnosticsOut)
    {
        if (isMultiBody && Entities.IsAlive(handle) && slotKind![handle.Index] == SimEntityKind.Ordnance &&
            ordnanceSetups![handle.Index].Definition.IrSeeker is not null)
        {
            diagnosticsOut = ordnanceIrDiagnostics![handle.Index];
            return true;
        }

        diagnosticsOut = default;
        return false;
    }

    private OpticalEnvironment BuildOpticalEnvironment(int slot, Vec3d positionM)
    {
        IAtmosphereService? atmosphere = null;
        // Every EO/IR receiver and emitter uses the world-configured optical terrain
        // (SetMultiBodyTerrain / default planar ground), not only airframes. Ordnance IR
        // seekers and pod-mounted DIRCM turrets are otherwise blind to ridges that already
        // occlude the RF world.
        ITerrainService? terrain = rfTerrain;
        if (slotKind![slot] == SimEntityKind.Airframe)
        {
            FlightSetup setup = airframeSetups![slot]!;
            atmosphere = setup.Atmosphere;
        }
        else if (slotKind[slot] == SimEntityKind.Ordnance)
        {
            atmosphere = ordnanceSetups![slot]!.Atmosphere;
        }
        else if (slotKind[slot] == SimEntityKind.Ballistic)
        {
            atmosphere = ballisticSetups![slot]!.Atmosphere;
        }

        return new OpticalEnvironment
        {
            Atmosphere = atmosphere,
            Terrain = terrain,
            Clouds = eoIrCloudField,
            SunDirectionWorld = eoIrSunDirectionWorld,
        };
    }

    private void UpdateDircmAndIrSeekers(double simTimeS)
    {
        int capacity = Entities.Generations.Length;
        laserBusCount = 0;

        // 1. Platform IRST (+ optional co-aligned LRF -> shared LaserEmission bus).
        for (int i = 0; i < capacity; i++)
        {
            if (!Entities.Occupied[i] || pendingDespawn![i] || irstSpecs![i] is not { } irstSpec)
            {
                continue;
            }

            if (slotKind![i] == SimEntityKind.Airframe &&
                (airframeKills![i] & SubsystemKills.AirframeDestroyed) != 0)
            {
                irstDiagnostics![i] = default;
                continue;
            }

            if (!TryGetSlotKinematics(i, out Vec3d platformPos, out _, out Quatd platformToWorld))
            {
                continue;
            }

            ComputeSensorPose(platformPos, platformToWorld, in irstMounts![i], out Vec3d sensorPos, out Quatd sensorToWorld);
            OpticalEnvironment env = irEnvironments![i] ??= BuildOpticalEnvironment(i, sensorPos);
            int primCount = BuildRadiantScene(i, sensorPos, simTimeS, in env);
            IrstKernel.Evaluate(
                irstSpec,
                in irstStates![i],
                in irstCommands![i],
                eoIrPrimitiveScratch!.AsSpan(0, primCount),
                in env,
                sensorPos,
                sensorToWorld,
                simTimeS,
                Dt,
                out IrstState nextIrst,
                out _,
                out LaserEmission lrfBeam,
                out IrstDiagnostics irstDiag);
            irstStates![i] = nextIrst;
            irstDiagnostics![i] = irstDiag;
            if (lrfBeam.Emitting && laserBusCount < laserBus!.Length)
            {
                laserBusOwnerSlot![laserBusCount] = i;
                laserBus[laserBusCount++] = lrfBeam;
            }
        }

        // 2. Platform MAWS + causal MAWS -> DIRCM cueing (with optional fine-track camera handoff).
        for (int i = 0; i < capacity; i++)
        {
            if (!Entities.Occupied[i] || pendingDespawn![i] || mawsSpecs![i] is not { } mawsSpec)
            {
                continue;
            }

            if (slotKind![i] == SimEntityKind.Airframe &&
                (airframeKills![i] & SubsystemKills.AirframeDestroyed) != 0)
            {
                mawsDiagnostics![i] = default;
                continue;
            }

            if (!TryGetSlotKinematics(i, out Vec3d platformPos, out _, out Quatd platformToWorld))
            {
                continue;
            }

            ComputeSensorPose(platformPos, platformToWorld, in mawsMounts![i], out Vec3d sensorPos, out Quatd sensorToWorld);
            OpticalEnvironment env = irEnvironments![i] ??= BuildOpticalEnvironment(i, sensorPos);
            int primCount = BuildRadiantScene(i, sensorPos, simTimeS, in env);
            ReadOnlySpan<RadiantPrimitive> prims = eoIrPrimitiveScratch!.AsSpan(0, primCount);
            MawsKernel.Evaluate(
                mawsSpec,
                in mawsStates![i],
                prims,
                in env,
                sensorPos,
                sensorToWorld,
                simTimeS,
                Dt,
                out MawsState nextMaws,
                out MawsDiagnostics mawsDiag);
            mawsStates![i] = nextMaws;
            mawsDiagnostics![i] = mawsDiag;

            // Causal MAWS -> DIRCM cueing when platform mounts both (never peeks at missile handle).
            if (dircmSpecs![i] is { } dSpec)
            {
                UpdateDircmCueFromMaws(i, dSpec, in nextMaws, prims, in env, platformPos, platformToWorld);
            }
        }

        // 3. DIRCM turrets (emitting Laser DIRCM beams also enter the shared LaserEmission bus).
        for (int i = 0; i < capacity; i++)
        {
            if (!Entities.Occupied[i] || pendingDespawn![i] || dircmSpecs![i] is not { } spec)
            {
                continue;
            }

            if (slotKind![i] == SimEntityKind.Airframe &&
                (airframeKills![i] & SubsystemKills.AirframeDestroyed) != 0)
            {
                dircmBeams![i] = default;
                dircmDiagnostics![i] = default;
                continue;
            }

            if (!TryGetSlotKinematics(i, out Vec3d platformPos, out _, out Quatd platformToWorld))
            {
                dircmBeams![i] = default;
                dircmDiagnostics![i] = default;
                continue;
            }

            ComputeSensorPose(platformPos, platformToWorld, in dircmMounts![i], out Vec3d turretPos, out Quatd turretToWorld);
            OpticalEnvironment environment = dircmEnvironments![i] ??= BuildOpticalEnvironment(i, turretPos);
            DircmKernel.Evaluate(
                spec,
                in dircmStates![i],
                in dircmCues![i],
                turretPos,
                turretToWorld,
                in environment,
                simTimeS,
                Dt,
                out DircmState nextState,
                out DircmBeam beam,
                out DircmDiagnostics diagnostics);
            dircmStates![i] = nextState;
            dircmBeams![i] = beam;
            dircmDiagnostics![i] = diagnostics;
            if (beam.Emitting && beam.Kind == DircmKind.Laser && laserBusCount < laserBus!.Length)
            {
                laserBusOwnerSlot![laserBusCount] = i;
                laserBus[laserBusCount++] = new LaserEmission
                {
                    Emitting = true,
                    OriginM = beam.OriginM,
                    DirectionWorld = beam.DirectionWorld,
                    Band = SpectralBand.MwirCont,
                    PeakPowerW = beam.PowerW,
                    DivergenceRad = beam.DivergenceRad,
                    PrfHz = 1000.0, // high-PRF/CW BeamRiderOrDircm
                    PulseWidthS = 0.001,
                };
            }
        }

        // 4. Platform LWRs consuming the shared physical LaserEmission bus. Each platform's
        // own co-mounted emitters are excluded world-side so a co-located LWR never warns on
        // its own LRF/DIRCM pulse; the kernel itself remains strictly blind.
        for (int i = 0; i < capacity; i++)
        {
            if (!Entities.Occupied[i] || pendingDespawn![i] || lwrSpecs![i] is not { } lwrSpec)
            {
                continue;
            }

            if (slotKind![i] == SimEntityKind.Airframe &&
                (airframeKills![i] & SubsystemKills.AirframeDestroyed) != 0)
            {
                lwrDiagnostics![i] = default;
                continue;
            }

            if (!TryGetSlotKinematics(i, out Vec3d platformPos, out _, out Quatd platformToWorld))
            {
                continue;
            }

            ComputeSensorPose(platformPos, platformToWorld, in lwrMounts![i], out Vec3d sensorPos, out Quatd sensorToWorld);
            OpticalEnvironment env = dircmEnvironments![i] ??= BuildOpticalEnvironment(i, sensorPos);

            int visibleCount = 0;
            for (int k = 0; k < laserBusCount; k++)
            {
                if (laserBusOwnerSlot![k] != i)
                {
                    lwrVisibleLasers![visibleCount++] = laserBus![k];
                }
            }

            LwrKernel.Evaluate(
                lwrSpec,
                in lwrStates![i],
                lwrVisibleLasers.AsSpan(0, visibleCount),
                in env,
                sensorPos,
                sensorToWorld,
                simTimeS,
                out LwrState nextLwr,
                out LwrDiagnostics lwrDiag);
            lwrStates![i] = nextLwr;
            lwrDiagnostics![i] = lwrDiag;
        }

        for (int w = 0; w < capacity; w++)
        {
            if (!Entities.Occupied[w] || pendingDespawn![w] || slotKind![w] != SimEntityKind.Ordnance ||
                ordnanceSetups![w].Definition.IrSeeker is not { } spec ||
                ordnanceSetups[w].Definition.Guidance is not { } guidance)
            {
                continue;
            }

            if (!TryGetSlotKinematics(w, out Vec3d sensorPos, out Vec3d sensorVel, out Quatd sensorToWorld))
            {
                ordnanceIrStates![w] = IrSeekerKernel.InitializeState(in spec, IirSeedForSlot((uint)w), w & 3);
                ordnanceTracks![w] = default;
                continue;
            }

            OpticalEnvironment environment = irEnvironments![w] ??= BuildOpticalEnvironment(w, sensorPos);
            int primitiveCount = BuildRadiantScene(w, sensorPos, simTimeS, in environment);
            ReadOnlySpan<RadiantPrimitive> primitives = eoIrPrimitiveScratch!.AsSpan(0, primitiveCount);
            ReadOnlySpan<DircmBeam> beams = dircmBeams!.AsSpan(0, capacity);
            bool digitalHybridGnc = guidance.GuidanceComputerKind == GuidanceComputerKind.DigitalHybridGnc;
            bool imuInsActive = (ordnanceGuidanceStates![w].ActiveNavSensors & NavSensorMask.ImuIns) != 0;
            bool tracked = IrSeekerKernel.Evaluate(
                in spec,
                in ordnanceIrStates![w],
                primitives,
                beams,
                in environment,
                sensorPos,
                sensorVel,
                sensorToWorld,
                simTimeS,
                Dt,
                out IrSeekerState nextState,
                out OrdnanceTrackEstimate estimate,
                out IrSeekerDiagnostics diagnostics,
                iirRasterizer,
                digitalHybridGnc,
                imuInsActive,
                IirSeedForSlot((uint)w),
                w & 3);
            ordnanceIrStates![w] = nextState;
            ordnanceIrDiagnostics![w] = diagnostics;
            if (tracked && estimate.Valid)
            {
                if (estimate.Kind == OrdnanceTrackKind.AngleRateOnly &&
                    !OrdnanceDynamics.AngleRateTrackHasUsablePnClosure(in estimate, guidance))
                {
                    estimate = default;
                }
            }
            else
            {
                estimate = default;
            }

            ordnanceTracks![w] = estimate;
        }
    }

    /// <summary>
    /// Builds the blind radiant-primitive scene for one IR seeker: every live airframe and
    /// ordnance with an authored thermal template, every burning/active physical flare, and
    /// (for daytime sun elevation) an opaque solar disk primitive. Identity labels never
    /// enter this method's output.
    /// </summary>
    private int BuildRadiantScene(int receiverSlot, Vec3d receiverPosM, double simTimeS, in OpticalEnvironment environment)
    {
        int capacity = Entities.Generations.Length;
        RadiantPrimitive[] primitives = eoIrPrimitiveScratch!;
        ThermalSourceProfile[] profiles = eoIrThermalScratch!;
        int primitiveCount = 0;
        int profileCount = 0;

        for (int t = 0; t < capacity; t++)
        {
            if (!Entities.Occupied[t] || pendingDespawn![t])
            {
                continue;
            }

            // An EO/IR sensor never sees its own host platform's thermal signature: airframe
            // MAWS/IRST must not treat own nozzle/plume/skin as a threat, and a seeker never
            // senses its own ordnance body. (Previously only ordnance receivers skipped self.)
            if (t == receiverSlot)
            {
                continue;
            }

            switch (slotKind![t])
            {
                case SimEntityKind.Airframe:
                    {
                        if ((airframeKills![t] & SubsystemKills.AirframeDestroyed) != 0)
                        {
                            break;
                        }

                        FlightSetup setup = airframeSetups![t]!;
                        if (setup.Definition.ThermalSource is not { } template)
                        {
                            break;
                        }

                        FlightState fs = airframeStates![t];
                        AtmosphereSample air = setup.Atmosphere.Sample(fs.PositionM, simTimeS);
                        double pressure = air.DensityKgM3 * GasConstantAirJPerKgK * air.TemperatureK;
                        double speed = Math.Sqrt((fs.VelocityMps.X * fs.VelocityMps.X) +
                            (fs.VelocityMps.Y * fs.VelocityMps.Y) + (fs.VelocityMps.Z * fs.VelocityMps.Z));
                        double mach = air.SpeedOfSoundMps > 1e-9 ? speed / air.SpeedOfSoundMps : 0.0;
                        double throttle = Math.Clamp(airframeInputs![t].ThrottleLin, 0.0, 1.0);
                        ThermalSourceProfile profile = template with
                        {
                            PositionM = fs.PositionM,
                            VelocityMps = fs.VelocityMps,
                            BodyToWorld = fs.BodyToWorld,
                            AmbientTemperatureK = air.TemperatureK,
                            AmbientPressurePa = pressure,
                            Mach = mach,
                            ThrottleLin = throttle,
                            AfterburnerOn = template.AfterburnerOn,
                        };
                        if (setup.Definition.HasDualRegimePropulsion)
                        {
                            // Dual-regime airframes emit from the engine's actual post-lag power fractions.
                            // The authored afterburner flag is ignored on that path. An empty tank still
                            // lets the stored fractions follow the command, but there is no combustion:
                            // the thermal profile is marked engine-out so the nozzle is cold and no
                            // plume is emitted while Mach skin heating remains.
                            DualRegimeState engine = fs.Engine;
                            bool hasFuel = FlightDynamics.Mass(setup.Definition, fs.FuelBurnedKg).HasFuel;
                            profile = profile with
                            {
                                EnginePowerDriven = true,
                                EngineDryPowerFrac = engine.DryPowerFrac,
                                EngineAbPowerFrac = engine.AbPowerFrac,
                                EngineNoFuel = !hasFuel,
                            };
                        }

                        profiles[profileCount++] = profile;
                        break;
                    }

                case SimEntityKind.Ordnance:
                    {
                        if (t == receiverSlot)
                        {
                            break;
                        }

                        OrdnanceSetup setup = ordnanceSetups![t]!;
                        if (setup.Definition.ThermalSource is not { } template)
                        {
                            break;
                        }

                        OrdnanceState os = ordnanceStates![t];
                        AtmosphereSample air = setup.Atmosphere.Sample(os.PositionM, simTimeS);
                        double pressure = air.DensityKgM3 * GasConstantAirJPerKgK * air.TemperatureK;
                        double thrust = Math.Max(0.0, setup.Definition.EvaluateThrustN(os.FlightTimeS, pressure));
                        double speed = Math.Sqrt((os.VelocityMps.X * os.VelocityMps.X) +
                            (os.VelocityMps.Y * os.VelocityMps.Y) + (os.VelocityMps.Z * os.VelocityMps.Z));
                        double mach = air.SpeedOfSoundMps > 1e-9 ? speed / air.SpeedOfSoundMps : 0.0;
                        if (!(thrust > 0.0) && mach <= 0.5)
                        {
                            break;
                        }

                        Vec3d forward = FrameRotation.Rotate(os.BodyToWorld, new Vec3d(1.0, 0.0, 0.0));
                        double halfLength = setup.Definition.ReferenceLengthM * 0.5;
                        profiles[profileCount++] = template with
                        {
                            PositionM = new Vec3d(
                                os.PositionM.X + (forward.X * halfLength),
                                os.PositionM.Y + (forward.Y * halfLength),
                                os.PositionM.Z + (forward.Z * halfLength)),
                            VelocityMps = os.VelocityMps,
                            BodyToWorld = os.BodyToWorld,
                            AmbientTemperatureK = air.TemperatureK,
                            AmbientPressurePa = pressure,
                            Mach = mach,
                            ThrottleLin = thrust > 0.0 ? 1.0 : 0.0,
                            RocketMotorThrustN = thrust,
                        };
                        break;
                    }

                case SimEntityKind.Ballistic:
                    {
                        BallisticSetup setup = ballisticSetups![t]!;
                        if (setup.Definition.FlareThermal is null)
                        {
                            break;
                        }

                        RadiantPrimitive flare = setup.Definition.EvaluateRadiantPrimitive(in ballisticStates![t]);
                        if (flare.TotalRadiometricIntensityWsr > 0.0)
                        {
                            primitives[primitiveCount++] = flare;
                        }

                        break;
                    }
            }
        }

        if (profileCount > 0)
        {
            int written = ThermalSignatureModel.EvaluatePrimitives(
                profiles.AsSpan(0, profileCount),
                receiverPosM,
                primitives.AsSpan(primitiveCount));
            primitiveCount += written;
        }

        // Solar disk as a physical opaque broadband emitter attenuated by the full optical
        // path. It is placed at the top of the same solar ray used by
        // OpticalPathIntegrator.ComputeSunTransmittance (not at a fixed 5 km stand-off), so
        // cloud decks above the receiver, terrain and clear-air slant extinction all affect
        // the primitive consistently with the solar transmittance helper. Below the horizon
        // no disk is emitted; night NearUV darkness then falls out of the optical environment
        // and the seeker's own sun/background test.
        if (eoIrSunDirectionWorld.Z > 0.0 && primitiveCount < primitives.Length && environment.Atmosphere is not null)
        {
            Vec3d solarEndpointM = OpticalPathIntegrator.ComputeSolarRayEndpoint(receiverPosM, in environment, out double distance);
            if (!(distance > 0.0))
            {
                return primitiveCount;
            }

            double omega = Math.PI * SunAngularRadiusRad * SunAngularRadiusRad;
            double area = omega * distance * distance;
            double intensityScale = distance * distance;
            SpectralBandValues values = default;
            values[(int)SpectralBand.Uvc] = environment.SunUvcIrradianceWm2 * intensityScale;
            values[(int)SpectralBand.NearUv] = environment.SunNearUvIrradianceWm2 * intensityScale;
            values[(int)SpectralBand.Swir] = environment.SunSwirIrradianceWm2 * intensityScale;
            values[(int)SpectralBand.MwirCont] = environment.SunMwirContIrradianceWm2 * intensityScale;
            values[(int)SpectralBand.MwirPlume] = environment.SunMwirPlumeIrradianceWm2 * intensityScale;
            values[(int)SpectralBand.Lwir] = environment.SunLwirIrradianceWm2 * intensityScale;
            primitives[primitiveCount++] = new RadiantPrimitive
            {
                PositionM = solarEndpointM,
                VelocityMps = default,
                ProjectedAreaM2 = area,
                RadiusM = distance * SunAngularRadiusRad,
                IsOpaqueSolid = true,
                IntensitiesWsr = values,
            };
        }

        return primitiveCount;
    }

    private static void WriteIrSeekerStateHash(BinaryWriter writer, in IrSeekerState state) =>
        IrSeekerKernel.WriteStateHash(in state, writer);

    private static void WriteDircmStateHash(in SimWorld world, int i, BinaryWriter writer)
    {
        if (world.dircmSpecs![i] is null)
        {
            return;
        }

        DircmKernel.WriteStateHash(in world.dircmStates![i], writer);
        DircmBeam beam = world.dircmBeams![i];
        writer.Write(beam.Valid);
        writer.Write(beam.Emitting);
        writer.Write((byte)beam.Kind);
        writer.Write((ushort)beam.EmissionBands);
        writer.Write(beam.PowerW);
        writer.Write(beam.DivergenceRad);
        WriteVector(writer, beam.OriginM);
        WriteVector(writer, beam.DirectionWorld);
        writer.Write(beam.RangeM);
        for (int band = 0; band < SpectralBands.Count; band++)
        {
            writer.Write(beam.OnDomeIrradianceWm2[band]);
        }

        writer.Write(beam.ModulatedAtReticle);
        writer.Write(beam.ModulationFrequencyHz);
        writer.Write(beam.ModulationPhaseOffsetRad);
    }

#if SIM_INVARIANTS
    private void CheckDircmInvariants(int i)
    {
        if (dircmSpecs![i] is not { } spec)
        {
            return;
        }

        DircmState state = dircmStates![i];
        DircmKernel.ValidateState(in state, spec);
        DircmBeam beam = dircmBeams![i];
        RequireFiniteVec3(beam.OriginM, "Nonfinite SoA DIRCM beam origin.");
        RequireFiniteVec3(beam.DirectionWorld, "Nonfinite SoA DIRCM beam direction.");
        if (!double.IsFinite(beam.RangeM) || beam.RangeM < 0.0 ||
            !double.IsFinite(beam.ModulationFrequencyHz) || !double.IsFinite(beam.ModulationPhaseOffsetRad) ||
            !double.IsFinite(beam.PowerW) || beam.PowerW < 0.0 ||
            !double.IsFinite(beam.DivergenceRad) || beam.DivergenceRad < 0.0 ||
            (beam.EmissionBands & ~SpectralBandMask.AllRadiometric) != 0)
        {
            throw new InvalidOperationException("Invalid SoA DIRCM beam scalar.");
        }

        if (beam.Emitting && (!(beam.PowerW > 0.0) || !(beam.DivergenceRad > 0.0) || beam.EmissionBands == SpectralBandMask.None))
        {
            throw new InvalidOperationException("Emitting DIRCM beam must carry finite positive power, divergence and radiometric bands.");
        }

        if (beam.Valid && !beam.Emitting)
        {
            throw new InvalidOperationException("A cued-victim delivered DIRCM beam must be emitting.");
        }

        for (int band = 0; band < SpectralBands.Count; band++)
        {
            double value = beam.OnDomeIrradianceWm2[band];
            if (!double.IsFinite(value) || value < 0.0)
            {
                throw new InvalidOperationException("Nonfinite or negative SoA DIRCM on-dome irradiance.");
            }

            if (!beam.Valid && value != 0.0)
            {
                throw new InvalidOperationException("Invalid DIRCM beam must carry zero on-dome irradiance.");
            }
        }
    }

    private void CheckEoIr4D1Invariants(int i)
    {
        if (irstSpecs![i] is not null)
        {
            IrstState s = irstStates![i];
            if (!double.IsFinite(s.FrameAccumulatorS) || s.FrameAccumulatorS < 0.0 ||
                !double.IsFinite(s.LrfCooldownRemainingS) || s.LrfCooldownRemainingS < 0.0 ||
                !double.IsFinite(s.LastDetection.RangeM) || !double.IsFinite(s.LastDetection.AzRad) ||
                !double.IsFinite(s.LastDetection.ElRad))
            {
                throw new InvalidOperationException("Invalid SoA IRST state.");
            }
        }

        if (mawsSpecs![i] is not null)
        {
            MawsState m = mawsStates![i];
            if (!double.IsFinite(m.FrameAccumulatorS) || m.FrameAccumulatorS < 0.0)
            {
                throw new InvalidOperationException("Invalid SoA MAWS state.");
            }
        }

        if (lwrSpecs![i] is not null)
        {
            LwrState l = lwrStates![i];
            if (l.ActiveCount < 0 || l.ActiveCount > LwrSpec.MaxWarnings || !double.IsFinite(l.LastEvaluateTimeS))
            {
                throw new InvalidOperationException("Invalid SoA LWR state.");
            }
        }

        if (slotKind![i] == SimEntityKind.Ordnance && ordnanceNavStates is not null)
        {
            OrdnanceNavState nav = ordnanceNavStates[i];
            RequireFiniteVec3(nav.InsDriftPositionM, "Nonfinite SoA ordnance INS drift position.");
            RequireFiniteVec3(nav.InsDriftVelocityMps, "Nonfinite SoA ordnance INS drift velocity.");
        }
    }
#endif

    private void UpdateDircmCueFromMaws(
        int slot,
        DircmSpec dSpec,
        in MawsState maws,
        ReadOnlySpan<RadiantPrimitive> primitives,
        in OpticalEnvironment env,
        Vec3d platformPos,
        Quatd platformToWorld)
    {
        DircmState currentDircm = dircmStates![slot];
        MawsSpec mSpec = mawsSpecs![slot]!;

        // 1. If already engaged via MAWS, check whether the active CueToken is still confirmed.
        if (currentDircm.Engaged && dircmMawsCued![slot])
        {
            uint activeToken = currentDircm.ActiveCueToken;
            for (int s = 0; s < mSpec.MaxThreatSlots; s++)
            {
                MawsThreatSlot ts = maws.Slots[s];
                if (ts.Active && ts.Confirmed && ts.CueToken == activeToken)
                {
                    dircmCues![slot] = new DircmCue
                    {
                        Valid = true,
                        DirectionWorld = ts.LosDirWorld,
                        RangeM = 4000.0,
                        VictimPassband = SpectralBandMask.None,
                        DomeCosineAlpha = 1.0,
                        CueToken = ts.CueToken,
                    };
                    return;
                }
            }

            // Active MAWS slot disappeared (e.g., post-handoff rocket motor burnout on UV-C MAWS).
            if (dSpec.HasFineTrackCamera)
            {
                ComputeSensorPose(platformPos, platformToWorld, in dircmMounts![slot], out Vec3d turretPos, out _);
                double cosFov = Math.Cos(dSpec.FineTrackFovRad);
                Vec3d refDir = currentDircm.CueDirectionWorld;
                double bestIrr = 0.0;
                Vec3d bestDir = default;
                double bestRange = 0.0;
                for (int p = 0; p < primitives.Length; p++)
                {
                    RadiantPrimitive prim = primitives[p];
                    double mwir = prim.GetIntensityWsr(SpectralBand.MwirCont) + prim.GetIntensityWsr(SpectralBand.MwirPlume);
                    if (!(mwir > 0.0))
                    {
                        continue;
                    }

                    Vec3d delta = new(prim.PositionM.X - turretPos.X, prim.PositionM.Y - turretPos.Y, prim.PositionM.Z - turretPos.Z);
                    double r = Math.Sqrt((delta.X * delta.X) + (delta.Y * delta.Y) + (delta.Z * delta.Z));
                    if (!(r > 1.0) || r > dSpec.FineTrackMaxRangeM)
                    {
                        continue;
                    }

                    Vec3d dir = new(delta.X / r, delta.Y / r, delta.Z / r);
                    double dot = (dir.X * refDir.X) + (dir.Y * refDir.Y) + (dir.Z * refDir.Z);
                    if (dot < cosFov)
                    {
                        continue;
                    }

                    OpticalPathResult path = OpticalPathIntegrator.Evaluate(in env, new OpticalPathRequest
                    {
                        FromM = turretPos,
                        ToM = prim.PositionM,
                        Bands = SpectralBandMask.MwirCont | SpectralBandMask.MwirPlume,
                        Target = prim,
                    });
                    if (path.Occluded || path.CloudOpticalDepth >= DenseCloudOpticalDepth)
                    {
                        continue;
                    }

                    double irr = ((prim.GetIntensityWsr(SpectralBand.MwirCont) * path.GetTransmittanceLin(SpectralBand.MwirCont)) +
                        (prim.GetIntensityWsr(SpectralBand.MwirPlume) * path.GetTransmittanceLin(SpectralBand.MwirPlume))) / (r * r);
                    if (irr >= dSpec.FineTrackMinIrradianceWm2 && irr > bestIrr)
                    {
                        bestIrr = irr;
                        bestDir = dir;
                        bestRange = r;
                    }
                }

                if (bestIrr > 0.0)
                {
                    dircmCues![slot] = new DircmCue
                    {
                        Valid = true,
                        DirectionWorld = bestDir,
                        RangeM = bestRange,
                        VictimPassband = SpectralBandMask.None,
                        DomeCosineAlpha = 1.0,
                        CueToken = activeToken,
                    };
                    return;
                }
            }

            // Release engagement (pre-burnout cue vanished, no fine-track camera, or below SNR).
            dircmCues![slot] = default;
            dircmMawsCued[slot] = false;
            return;
        }

        // 2. If turret is idle, acquire the first confirmed MAWS slot (1-target-per-turret).
        if (!currentDircm.Engaged)
        {
            for (int s = 0; s < mSpec.MaxThreatSlots; s++)
            {
                MawsThreatSlot ts = maws.Slots[s];
                if (ts.Active && ts.Confirmed)
                {
                    dircmMawsCued![slot] = true;
                    dircmCues![slot] = new DircmCue
                    {
                        Valid = true,
                        DirectionWorld = ts.LosDirWorld,
                        RangeM = 4000.0,
                        VictimPassband = SpectralBandMask.None,
                        DomeCosineAlpha = 1.0,
                        CueToken = ts.CueToken,
                    };
                    return;
                }
            }
        }
    }

    private void CopyEoIr4D1To(SimWorld destination)
    {
        irstSpecs!.CopyTo(destination.irstSpecs!, 0);
        irstMounts!.CopyTo(destination.irstMounts!, 0);
        irstStates!.CopyTo(destination.irstStates!, 0);
        irstCommands!.CopyTo(destination.irstCommands!, 0);
        irstDiagnostics!.CopyTo(destination.irstDiagnostics!, 0);
        mawsSpecs!.CopyTo(destination.mawsSpecs!, 0);
        mawsMounts!.CopyTo(destination.mawsMounts!, 0);
        mawsStates!.CopyTo(destination.mawsStates!, 0);
        mawsDiagnostics!.CopyTo(destination.mawsDiagnostics!, 0);
        lwrSpecs!.CopyTo(destination.lwrSpecs!, 0);
        lwrMounts!.CopyTo(destination.lwrMounts!, 0);
        lwrStates!.CopyTo(destination.lwrStates!, 0);
        lwrDiagnostics!.CopyTo(destination.lwrDiagnostics!, 0);
        laserBus!.CopyTo(destination.laserBus!, 0);
        laserBusOwnerSlot!.CopyTo(destination.laserBusOwnerSlot!, 0);
        lwrVisibleLasers!.CopyTo(destination.lwrVisibleLasers!, 0);
        destination.laserBusCount = laserBusCount;
        dircmMawsCued!.CopyTo(destination.dircmMawsCued!, 0);
        ordnanceNavStates!.CopyTo(destination.ordnanceNavStates!, 0);
        ordnanceChannelBanks!.CopyTo(destination.ordnanceChannelBanks!, 0);
    }

    private void ClearEoIr4D1Slot(uint idx)
    {
        irstSpecs![idx] = null;
        irstMounts![idx] = default;
        irstStates![idx] = default;
        irstCommands![idx] = default;
        irstDiagnostics![idx] = default;
        mawsSpecs![idx] = null;
        mawsMounts![idx] = default;
        mawsStates![idx] = default;
        mawsDiagnostics![idx] = default;
        lwrSpecs![idx] = null;
        lwrMounts![idx] = default;
        lwrStates![idx] = default;
        lwrDiagnostics![idx] = default;
        dircmMawsCued![idx] = false;
        ordnanceNavStates![idx] = default;
        ordnanceChannelBanks![idx] = default;
    }

    private static void WriteEoIr4D1StateHash(in SimWorld world, int i, BinaryWriter writer)
    {
        if (world.irstSpecs![i] is not null)
        {
            IrstKernel.WriteStateHash(in world.irstStates![i], writer);
            // Commanded cue/mode/fire also drive future IRST/LRF behavior, so hash them with
            // the rest of the multi-body state (the state only records the last evaluated mode).
            IrstCommand irstCmd = world.irstCommands![i];
            writer.Write((byte)irstCmd.Mode);
            writer.Write(irstCmd.CueDirectionWorld.X);
            writer.Write(irstCmd.CueDirectionWorld.Y);
            writer.Write(irstCmd.CueDirectionWorld.Z);
            writer.Write(irstCmd.FireLrf);
        }

        if (world.mawsSpecs![i] is not null)
        {
            MawsKernel.WriteStateHash(in world.mawsStates![i], writer);
        }

        if (world.lwrSpecs![i] is not null)
        {
            LwrKernel.WriteStateHash(in world.lwrStates![i], writer);
        }

        if (world.dircmSpecs![i] is not null)
        {
            writer.Write(world.dircmMawsCued![i]);
        }

        if (world.slotKind![i] == SimEntityKind.Ordnance)
        {
            HybridGncKernel.WriteNavStateHash(in world.ordnanceNavStates![i], writer);
            HybridGncKernel.WriteChannelBankHash(in world.ordnanceChannelBanks![i], writer);
        }
    }
}
