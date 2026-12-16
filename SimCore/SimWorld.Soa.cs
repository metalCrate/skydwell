using System;
using System.IO;
using SimCore.Contracts;

namespace SimCore;

public sealed partial class SimWorld
{
    private const uint MultiBodySchemaVersion = 11;

    private readonly bool isMultiBody;
    private readonly SimEntityKind[]? slotKind;
    private readonly byte[]? slotFaction;
    private readonly Vec3d[]? slotPrevPosM;

    private readonly FlightSetup?[]? airframeSetups;
    private readonly FlightState[]? airframeStates;
    private readonly PlayerInput[]? airframeInputs;
    private readonly SubsystemKills[]? airframeKills;

    private readonly OrdnanceSetup?[]? ordnanceSetups;
    private readonly OrdnanceState[]? ordnancePrevStates;
    private readonly OrdnanceState[]? ordnanceStates;
    private readonly OrdnanceGuidanceState[]? ordnanceGuidanceStates;
    private readonly OrdnanceTrackEstimate[]? ordnanceTracks;
    private readonly WarheadParameters[]? ordnanceWarheads;
    private readonly bool[]? ordnanceHasWarhead;
    private readonly EntityHandle[]? ordnanceOwners;

    private readonly BallisticSetup?[]? ballisticSetups;
    private readonly BallisticState[]? ballisticStates;
    private readonly EntityHandle[]? ballisticOwners;

    private Stream? failureReplayStream;

    private SimWorld(double dt, ulong seed, int entityCapacity, int eventCapacity, ulong configSetHash, bool multiBody)
        : this(dt, seed, entityCapacity, eventCapacity, configSetHash, null, default, null, default)
    {
        isMultiBody = multiBody;
        if (multiBody)
        {
            slotKind = new SimEntityKind[entityCapacity];
            slotFaction = new byte[entityCapacity];
            slotPrevPosM = new Vec3d[entityCapacity];

            airframeSetups = new FlightSetup?[entityCapacity];
            airframeStates = new FlightState[entityCapacity];
            airframeInputs = new PlayerInput[entityCapacity];
            airframeKills = new SubsystemKills[entityCapacity];

            ordnanceSetups = new OrdnanceSetup?[entityCapacity];
            ordnancePrevStates = new OrdnanceState[entityCapacity];
            ordnanceStates = new OrdnanceState[entityCapacity];
            ordnanceGuidanceStates = new OrdnanceGuidanceState[entityCapacity];
            ordnanceTracks = new OrdnanceTrackEstimate[entityCapacity];
            ordnanceWarheads = new WarheadParameters[entityCapacity];
            ordnanceHasWarhead = new bool[entityCapacity];
            ordnanceOwners = new EntityHandle[entityCapacity];

            ballisticSetups = new BallisticSetup?[entityCapacity];
            ballisticStates = new BallisticState[entityCapacity];
            ballisticOwners = new EntityHandle[entityCapacity];
        }
    }

    public bool IsMultiBody => isMultiBody;

    public static SimWorld CreateMultiBody(double dt, ulong seed, int entityCapacity, int eventCapacity, ulong configSetHash) =>
        new(dt, seed, entityCapacity, eventCapacity, configSetHash, multiBody: true);

    public void SetFailureReplayStream(Stream? stream) => failureReplayStream = stream;

    public SimEntityKind GetEntityKind(EntityHandle handle) =>
        isMultiBody && Entities.IsAlive(handle) ? slotKind![handle.Index] : SimEntityKind.None;

    public EntityHandle SpawnAirframe(
        SimDefSet assets,
        string airframeKey,
        string atmosphereKey,
        string? terrainKey,
        in FlightState initial,
        byte faction = 0)
    {
        EnsureMultiBody();
        ArgumentNullException.ThrowIfNull(assets);
        string frameKey = SimDef.NormalizePackPath(airframeKey);
        string airKey = SimDef.NormalizePackPath(atmosphereKey);
        if (!assets.Airframes.TryGetValue(frameKey, out AirframeDefinition? airframe))
        {
            throw new ArgumentException("Unknown airframe config key.", nameof(airframeKey));
        }

        if (!assets.Atmospheres.TryGetValue(airKey, out AtmosphereService? atmosphere))
        {
            throw new ArgumentException("Unknown atmosphere config key.", nameof(atmosphereKey));
        }

        ITerrainService? terrain = null;
        string? groundKey = null;
        if (terrainKey is not null)
        {
            groundKey = SimDef.NormalizePackPath(terrainKey);
            if (!assets.Terrains.TryGetValue(groundKey, out PlanarTerrainService? planar))
            {
                throw new ArgumentException("Unknown terrain config key.", nameof(terrainKey));
            }

            terrain = planar;
        }

        double capacityKg = airframe.Fuel?.CapacityKg ?? 0.0;
        if (!(initial.FuelBurnedKg >= 0.0 && initial.FuelBurnedKg <= capacityKg))
        {
            throw new ArgumentOutOfRangeException(nameof(initial), "Burned fuel must lie within the tank capacity.");
        }

        if (!Entities.TryAllocate(out EntityHandle handle))
        {
            throw new InvalidOperationException("Entity capacity exhausted.");
        }

        uint idx = handle.Index;
        ClearSoaSlot(idx);
        slotKind![idx] = SimEntityKind.Airframe;
        slotFaction![idx] = faction;
        airframeSetups![idx] = new FlightSetup(airframe, atmosphere, frameKey, airKey)
        {
            Terrain = terrain,
            TerrainPath = groundKey,
        };
        airframeStates![idx] = FlightDynamics.Prepare(initial);
        slotPrevPosM![idx] = airframeStates[idx].PositionM;
        return handle;
    }

    public EntityHandle SpawnOrdnance(
        SimDefSet assets,
        string ordnanceKey,
        string atmosphereKey,
        in OrdnanceState initial,
        EntityHandle owner = default,
        in WarheadParameters warhead = default,
        bool hasWarhead = false,
        byte faction = 0)
    {
        EnsureMultiBody();
        ArgumentNullException.ThrowIfNull(assets);
        string ordKey = SimDef.NormalizePackPath(ordnanceKey);
        string airKey = SimDef.NormalizePackPath(atmosphereKey);
        if (!assets.Ordnances.TryGetValue(ordKey, out OrdnanceDefinition? ordnanceDef))
        {
            throw new ArgumentException("Unknown ordnance config key.", nameof(ordnanceKey));
        }

        if (!assets.Atmospheres.TryGetValue(airKey, out AtmosphereService? atmosphere))
        {
            throw new ArgumentException("Unknown atmosphere config key.", nameof(atmosphereKey));
        }

        if (hasWarhead)
        {
            if (!double.IsFinite(warhead.ArmingDelayS) || warhead.ArmingDelayS < 0.0 ||
                !double.IsFinite(warhead.ProximityRadiusM) || warhead.ProximityRadiusM < 0.0 ||
                !double.IsFinite(warhead.FragConeHalfAngleRad) || warhead.FragConeHalfAngleRad <= 0.0 || warhead.FragConeHalfAngleRad > Math.PI * 0.5 ||
                !double.IsFinite(warhead.FragMassKg) || warhead.FragMassKg <= 0.0 ||
                !double.IsFinite(warhead.LethalEnergyThresholdJ) || warhead.LethalEnergyThresholdJ < 0.0 ||
                !double.IsFinite(warhead.TargetRadiusM) || warhead.TargetRadiusM < 0.0)
            {
                throw new ArgumentOutOfRangeException(nameof(warhead));
            }
        }

        if (!Entities.TryAllocate(out EntityHandle handle))
        {
            throw new InvalidOperationException("Entity capacity exhausted.");
        }

        uint idx = handle.Index;
        ClearSoaSlot(idx);
        slotKind![idx] = SimEntityKind.Ordnance;
        slotFaction![idx] = faction;
        ordnanceSetups![idx] = new OrdnanceSetup(ordnanceDef, atmosphere, ordKey, airKey);
        ordnanceStates![idx] = OrdnanceDynamics.Prepare(in initial);
        ordnanceWarheads![idx] = warhead;
        ordnanceHasWarhead![idx] = hasWarhead;
        ordnanceOwners![idx] = owner;
        slotPrevPosM![idx] = ordnanceStates[idx].PositionM;
        return handle;
    }

    public EntityHandle SpawnBallistic(
        SimDefSet assets,
        string ballisticKey,
        string atmosphereKey,
        in BallisticState initial,
        EntityHandle owner = default,
        bool applyDispersion = false,
        byte faction = 0)
    {
        EnsureMultiBody();
        ArgumentNullException.ThrowIfNull(assets);
        string balKey = SimDef.NormalizePackPath(ballisticKey);
        string airKey = SimDef.NormalizePackPath(atmosphereKey);
        if (!assets.Ballistics.TryGetValue(balKey, out BallisticDefinition? balDef))
        {
            throw new ArgumentException("Unknown ballistic config key.", nameof(ballisticKey));
        }

        if (!assets.Atmospheres.TryGetValue(airKey, out AtmosphereService? atmosphere))
        {
            throw new ArgumentException("Unknown atmosphere config key.", nameof(atmosphereKey));
        }

        if (!Entities.TryAllocate(out EntityHandle handle))
        {
            throw new InvalidOperationException("Entity capacity exhausted.");
        }

        uint idx = handle.Index;
        ClearSoaSlot(idx);
        slotKind![idx] = SimEntityKind.Ballistic;
        slotFaction![idx] = faction;
        ballisticSetups![idx] = new BallisticSetup(balDef, atmosphere, balKey, airKey);
        ballisticStates![idx] = BallisticDynamics.Prepare(balDef, in initial, applyDispersion, ref random[0]);
        ballisticOwners![idx] = owner;
        slotPrevPosM![idx] = ballisticStates[idx].PositionM;
        return handle;
    }

    public bool Despawn(EntityHandle handle)
    {
        if (!isMultiBody || !Entities.TryRelease(handle))
        {
            return false;
        }

        ClearSoaSlot(handle.Index);
        return true;
    }

    public void SetAirframeInput(EntityHandle handle, in PlayerInput nextInput)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(handle) || slotKind![handle.Index] != SimEntityKind.Airframe)
        {
            throw new ArgumentException("Handle does not reference a live airframe.", nameof(handle));
        }

        ValidateFinitePlayerInput(in nextInput);
        airframeInputs![handle.Index] = nextInput;
    }

    public void SetOrdnanceTrack(EntityHandle handle, in OrdnanceTrackEstimate track)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(handle) || slotKind![handle.Index] != SimEntityKind.Ordnance ||
            ordnanceSetups![handle.Index]?.Definition.Guidance is null)
        {
            throw new ArgumentException("Handle does not reference a live guided ordnance.", nameof(handle));
        }

        if (track.Valid && (
            !double.IsFinite(track.PositionM.X) || !double.IsFinite(track.PositionM.Y) || !double.IsFinite(track.PositionM.Z) ||
            !double.IsFinite(track.VelocityMps.X) || !double.IsFinite(track.VelocityMps.Y) || !double.IsFinite(track.VelocityMps.Z) ||
            !double.IsFinite(track.AccelerationMps2.X) || !double.IsFinite(track.AccelerationMps2.Y) || !double.IsFinite(track.AccelerationMps2.Z)))
        {
            throw new ArgumentOutOfRangeException(nameof(track), "Valid ordnance track estimates must be finite.");
        }

        ordnanceTracks![handle.Index] = track;
    }

    public bool TryGetAirframeState(EntityHandle handle, out FlightState flightState, out SubsystemKills kills)
    {
        if (isMultiBody && Entities.IsAlive(handle) && slotKind![handle.Index] == SimEntityKind.Airframe)
        {
            flightState = airframeStates![handle.Index];
            kills = airframeKills![handle.Index];
            return true;
        }

        flightState = default;
        kills = SubsystemKills.None;
        return false;
    }

    public bool TryGetOrdnanceState(EntityHandle handle, out OrdnanceState stateOut, out OrdnanceGuidanceState guidanceOut)
    {
        if (isMultiBody && Entities.IsAlive(handle) && slotKind![handle.Index] == SimEntityKind.Ordnance)
        {
            stateOut = ordnanceStates![handle.Index];
            guidanceOut = ordnanceGuidanceStates![handle.Index];
            return true;
        }

        stateOut = default;
        guidanceOut = default;
        return false;
    }

    public bool TryGetBallisticState(EntityHandle handle, out BallisticState stateOut)
    {
        if (isMultiBody && Entities.IsAlive(handle) && slotKind![handle.Index] == SimEntityKind.Ballistic)
        {
            stateOut = ballisticStates![handle.Index];
            return true;
        }

        stateOut = default;
        return false;
    }

    private void StepMultiBodyKinematics()
    {
        int capacity = Entities.Generations.Length;
        double timeS = Tick * Dt;
        for (int i = 0; i < capacity; i++)
        {
            if (!Entities.Occupied[i])
            {
                continue;
            }

            switch (slotKind![i])
            {
                case SimEntityKind.Airframe:
                    {
                        slotPrevPosM![i] = airframeStates![i].PositionM;
                        if ((airframeKills![i] & SubsystemKills.AirframeDestroyed) == 0)
                        {
                            PlayerInput effInput = (airframeKills[i] & SubsystemKills.EngineFailed) != 0
                                ? airframeInputs![i] with { ThrottleLin = 0.0 }
                                : airframeInputs![i];
                            airframeStates[i] = FlightDynamics.Step(airframeSetups![i]!, airframeStates[i], effInput, timeS, Dt, out _);
                        }

                        break;
                    }

                case SimEntityKind.Ordnance:
                    {
                        slotPrevPosM![i] = ordnanceStates![i].PositionM;
                        ordnancePrevStates![i] = ordnanceStates[i];
                        OrdnanceSetup setup = ordnanceSetups![i]!;
                        ordnanceStates[i] = setup.Definition.Guidance is not null
                            ? OrdnanceDynamics.StepGuided(setup, in ordnanceStates[i], in ordnanceGuidanceStates![i], in ordnanceTracks![i], timeS, Dt, out ordnanceGuidanceStates[i])
                            : OrdnanceDynamics.Step(setup, in ordnanceStates[i], timeS, Dt);
                        break;
                    }

                case SimEntityKind.Ballistic:
                    {
                        slotPrevPosM![i] = ballisticStates![i].PositionM;
                        ballisticStates[i] = BallisticDynamics.Step(ballisticSetups![i]!, in ballisticStates[i], timeS, Dt);
                        break;
                    }
            }
        }
    }

    private void ResolveMultiBodyFuzesAndLethality()
    {
        int capacity = Entities.Generations.Length;
        for (int w = 0; w < capacity; w++)
        {
            if (!Entities.Occupied[w] || slotKind![w] != SimEntityKind.Ordnance || !ordnanceHasWarhead![w])
            {
                continue;
            }

            EntityHandle wHandle = EntityHandle.Create((uint)w, Entities.Generations[w]);
            double flightStartS = Math.Max(0.0, ordnanceStates![w].FlightTimeS - Dt);
            Vec3d wForward = FrameRotation.Rotate(ordnanceStates[w].BodyToWorld, new Vec3d(1, 0, 0));

            bool anyDetonated = false;
            int bestTargetIdx = -1;
            LethalityOutcome bestOutcome = default;

            for (int t = 0; t < capacity; t++)
            {
                if (!Entities.Occupied[t] || slotKind[t] != SimEntityKind.Airframe ||
                    (airframeKills![t] & SubsystemKills.AirframeDestroyed) != 0)
                {
                    continue;
                }

                EntityHandle tHandle = EntityHandle.Create((uint)t, Entities.Generations[t]);
                if (ordnanceOwners![w] == tHandle)
                {
                    continue;
                }

                Vec3d relVel = new(
                    ordnanceStates[w].VelocityMps.X - airframeStates![t].VelocityMps.X,
                    ordnanceStates[w].VelocityMps.Y - airframeStates[t].VelocityMps.Y,
                    ordnanceStates[w].VelocityMps.Z - airframeStates[t].VelocityMps.Z);
                double closingSpeed = Math.Sqrt((relVel.X * relVel.X) + (relVel.Y * relVel.Y) + (relVel.Z * relVel.Z));

                LethalityOutcome outcome = TerminalLethality.Evaluate(
                    in ordnanceWarheads![w],
                    slotPrevPosM![w],
                    ordnanceStates[w].PositionM,
                    wForward,
                    slotPrevPosM[t],
                    airframeStates[t].PositionM,
                    flightStartS,
                    Dt,
                    closingSpeed,
                    ref random[1]);

                if (outcome.Detonated && (!anyDetonated || outcome.Cpa.FractionS < bestOutcome.Cpa.FractionS))
                {
                    anyDetonated = true;
                    bestTargetIdx = t;
                    bestOutcome = outcome;
                }
            }

            if (!anyDetonated)
            {
                continue;
            }

            EntityHandle hitTarget = EntityHandle.Create((uint)bestTargetIdx, Entities.Generations[bestTargetIdx]);
            airframeKills![bestTargetIdx] |= bestOutcome.Kills;

            var evt = new CausalEvent
            {
                Tick = Tick,
                Code = EventCode.FuzeTriggered,
                Reason = bestOutcome.Cpa.MissDistanceM <= ordnanceWarheads![w].TargetRadiusM ? ReasonCode.DirectImpact : ReasonCode.SweptCpa,
                Subject = wHandle,
                Target = hitTarget,
            };
            Events.TryAppend(in evt);

            if (bestOutcome.Kills == SubsystemKills.None && failureReplayStream is not null)
            {
                ReadOnlySpan<CausalEvent> singleEvt = [evt];
                TerminalLethality.WriteFailureReplay(
                    failureReplayStream,
                    ConfigSetHash,
                    Tick,
                    Dt,
                    ComputeRngStateHash(),
                    in ordnanceWarheads[w],
                    in bestOutcome,
                    in ordnancePrevStates![w],
                    in ordnanceStates[w],
                    slotPrevPosM![bestTargetIdx],
                    airframeStates![bestTargetIdx].PositionM,
                    singleEvt,
                    "Multi-body proximity miss with zero subsystem kills");
            }

            Despawn(wHandle);
        }
    }

#if SIM_INVARIANTS
    private void CheckMultiBodyInvariants()
    {
        int capacity = Entities.Generations.Length;
        for (int i = 0; i < capacity; i++)
        {
            if (!Entities.Occupied[i])
            {
                continue;
            }

            switch (slotKind![i])
            {
                case SimEntityKind.Airframe:
                {
                    FlightState fs = airframeStates![i];
                    RequireFiniteVec3(fs.PositionM, "Nonfinite SoA airframe position.");
                    RequireFiniteVec3(fs.VelocityMps, "Nonfinite SoA airframe velocity.");
                    RequireUnitQuat(fs.BodyToWorld, "Invalid SoA airframe quaternion.");
                    RequireFiniteVec3(fs.BodyRatesRadps, "Nonfinite SoA airframe body rates.");
                    if (!double.IsFinite(fs.FuelBurnedKg) || fs.FuelBurnedKg < 0.0 ||
                        FlightDynamics.Mass(airframeSetups![i]!.Definition, fs.FuelBurnedKg).MassKg <= 0.0)
                    {
                        throw new InvalidOperationException("Invalid SoA airframe mass or fuel.");
                    }

                    break;
                }

                case SimEntityKind.Ordnance:
                {
                    OrdnanceState os = ordnanceStates![i];
                    RequireFiniteVec3(os.PositionM, "Nonfinite SoA ordnance position.");
                    RequireFiniteVec3(os.VelocityMps, "Nonfinite SoA ordnance velocity.");
                    RequireUnitQuat(os.BodyToWorld, "Invalid SoA ordnance quaternion.");
                    RequireFiniteVec3(os.BodyRatesRadps, "Nonfinite SoA ordnance body rates.");
                    if (!double.IsFinite(os.FlightTimeS) || os.FlightTimeS < 0.0 ||
                        ordnanceSetups![i]!.Definition.EvaluateMassKg(os.FlightTimeS) <= 0.0)
                    {
                        throw new InvalidOperationException("Invalid SoA ordnance mass or flight time.");
                    }

                    if (ordnanceSetups[i]!.Definition.Guidance is not null)
                    {
                        OrdnanceGuidanceState gs = ordnanceGuidanceStates![i];
                        if (!double.IsFinite(gs.FinPitchRad) || !double.IsFinite(gs.FinYawRad) ||
                            !double.IsFinite(gs.TvcPitchRad) || !double.IsFinite(gs.TvcYawRad) ||
                            !double.IsFinite(gs.GuidanceElapsedS))
                        {
                            throw new InvalidOperationException("Nonfinite SoA ordnance guidance state.");
                        }
                    }

                    break;
                }

                case SimEntityKind.Ballistic:
                {
                    BallisticState bs = ballisticStates![i];
                    RequireFiniteVec3(bs.PositionM, "Nonfinite SoA ballistic position.");
                    RequireFiniteVec3(bs.VelocityMps, "Nonfinite SoA ballistic velocity.");
                    if (!double.IsFinite(bs.FlightTimeS) || bs.FlightTimeS < 0.0 ||
                        !double.IsFinite(bs.Intensity) || bs.Intensity < 0.0 ||
                        ballisticSetups![i]!.Definition.MassKg <= 0.0)
                    {
                        throw new InvalidOperationException("Invalid SoA ballistic state.");
                    }

                    break;
                }
            }
        }
    }
#endif

    private void CopyMultiBodyTo(SimWorld destination)
    {
        slotKind!.CopyTo(destination.slotKind!, 0);
        slotFaction!.CopyTo(destination.slotFaction!, 0);
        slotPrevPosM!.CopyTo(destination.slotPrevPosM!, 0);

        airframeSetups!.CopyTo(destination.airframeSetups!, 0);
        airframeStates!.CopyTo(destination.airframeStates!, 0);
        airframeInputs!.CopyTo(destination.airframeInputs!, 0);
        airframeKills!.CopyTo(destination.airframeKills!, 0);

        ordnanceSetups!.CopyTo(destination.ordnanceSetups!, 0);
        ordnanceStates!.CopyTo(destination.ordnanceStates!, 0);
        ordnanceGuidanceStates!.CopyTo(destination.ordnanceGuidanceStates!, 0);
        ordnanceTracks!.CopyTo(destination.ordnanceTracks!, 0);
        ordnanceWarheads!.CopyTo(destination.ordnanceWarheads!, 0);
        ordnanceHasWarhead!.CopyTo(destination.ordnanceHasWarhead!, 0);
        ordnanceOwners!.CopyTo(destination.ordnanceOwners!, 0);

        ballisticSetups!.CopyTo(destination.ballisticSetups!, 0);
        ballisticStates!.CopyTo(destination.ballisticStates!, 0);
        ballisticOwners!.CopyTo(destination.ballisticOwners!, 0);
    }

    private static void WriteMultiBodyHash(in SimWorld world, BinaryWriter writer)
    {
        writer.Write(world.SnapshotSchemaVersion);
        int capacity = world.Entities.Generations.Length;
        for (int i = 0; i < capacity; i++)
        {
            if (!world.Entities.Occupied[i])
            {
                continue;
            }

            writer.Write(i);
            writer.Write((byte)world.slotKind![i]);
            writer.Write(world.slotFaction![i]);
            WriteVector(writer, world.slotPrevPosM![i]);

            switch (world.slotKind[i])
            {
                case SimEntityKind.Airframe:
                    {
                        FlightSetup setup = world.airframeSetups![i]!;
                        writer.Write(setup.AirframePath);
                        writer.Write(setup.AtmospherePath);
                        writer.Write(setup.TerrainPath ?? string.Empty);
                        FlightState fs = world.airframeStates![i];
                        WriteVector(writer, fs.PositionM);
                        WriteVector(writer, fs.VelocityMps);
                        writer.Write(fs.BodyToWorld.X);
                        writer.Write(fs.BodyToWorld.Y);
                        writer.Write(fs.BodyToWorld.Z);
                        writer.Write(fs.BodyToWorld.W);
                        WriteVector(writer, fs.BodyRatesRadps);
                        writer.Write(fs.FuelBurnedKg);
                        writer.Write(fs.Thrust.Initialized);
                        writer.Write(fs.Thrust.ThrottleLin);
                        writer.Write((uint)world.airframeKills![i]);
                        PlayerInput pi = world.airframeInputs![i];
                        writer.Write(pi.PitchLin);
                        writer.Write(pi.RollLin);
                        writer.Write(pi.YawLin);
                        writer.Write(pi.ThrottleLin);
                        break;
                    }

                case SimEntityKind.Ordnance:
                    {
                        OrdnanceSetup setup = world.ordnanceSetups![i]!;
                        writer.Write(setup.OrdnancePath);
                        writer.Write(setup.AtmospherePath);
                        OrdnanceState os = world.ordnanceStates![i];
                        WriteVector(writer, os.PositionM);
                        WriteVector(writer, os.VelocityMps);
                        writer.Write(os.BodyToWorld.X);
                        writer.Write(os.BodyToWorld.Y);
                        writer.Write(os.BodyToWorld.Z);
                        writer.Write(os.BodyToWorld.W);
                        WriteVector(writer, os.BodyRatesRadps);
                        writer.Write(os.FlightTimeS);
                        writer.Write(world.ordnanceOwners![i].Raw);
                        writer.Write(world.ordnanceHasWarhead![i]);
                        if (world.ordnanceHasWarhead[i])
                        {
                            WarheadParameters wh = world.ordnanceWarheads![i];
                            writer.Write(wh.ArmingDelayS);
                            writer.Write(wh.ProximityRadiusM);
                            writer.Write(wh.FragConeHalfAngleRad);
                            writer.Write(wh.FragMassKg);
                            writer.Write(wh.LethalEnergyThresholdJ);
                            writer.Write(wh.TargetRadiusM);
                        }

                        if (setup.Definition.Guidance is not null)
                        {
                            OrdnanceGuidanceState gs = world.ordnanceGuidanceStates![i];
                            writer.Write(gs.FinPitchRad);
                            writer.Write(gs.FinYawRad);
                            writer.Write(gs.TvcPitchRad);
                            writer.Write(gs.TvcYawRad);
                            writer.Write(gs.GuidanceElapsedS);
                            writer.Write(gs.HobsLatched);
                            OrdnanceTrackEstimate trk = world.ordnanceTracks![i];
                            writer.Write(trk.Valid);
                            WriteVector(writer, trk.PositionM);
                            WriteVector(writer, trk.VelocityMps);
                            WriteVector(writer, trk.AccelerationMps2);
                        }

                        break;
                    }

                case SimEntityKind.Ballistic:
                    {
                        BallisticSetup setup = world.ballisticSetups![i]!;
                        writer.Write(setup.BallisticPath);
                        writer.Write(setup.AtmospherePath);
                        BallisticState bs = world.ballisticStates![i];
                        WriteVector(writer, bs.PositionM);
                        WriteVector(writer, bs.VelocityMps);
                        writer.Write(bs.FlightTimeS);
                        writer.Write(bs.Active);
                        writer.Write(bs.Intensity);
                        writer.Write(world.ballisticOwners![i].Raw);
                        break;
                    }
            }
        }
    }

    private void ClearSoaSlot(uint idx)
    {
        slotKind![idx] = SimEntityKind.None;
        slotFaction![idx] = 0;
        slotPrevPosM![idx] = default;

        airframeSetups![idx] = null;
        airframeStates![idx] = default;
        airframeInputs![idx] = default;
        airframeKills![idx] = SubsystemKills.None;

        ordnanceSetups![idx] = null;
        ordnanceStates![idx] = default;
        ordnanceGuidanceStates![idx] = default;
        ordnanceTracks![idx] = default;
        ordnanceWarheads![idx] = default;
        ordnanceHasWarhead![idx] = false;
        ordnanceOwners![idx] = default;

        ballisticSetups![idx] = null;
        ballisticStates![idx] = default;
        ballisticOwners![idx] = default;
    }

    private void EnsureMultiBody()
    {
        if (!isMultiBody)
        {
            throw new InvalidOperationException("World was not created with CreateMultiBody.");
        }
    }

    private static void ValidateFinitePlayerInput(in PlayerInput input)
    {
        if (!double.IsFinite(input.BrakeLin) || !double.IsFinite(input.ThrottleLin) ||
            !double.IsFinite(input.PitchLin) || !double.IsFinite(input.RollLin) || !double.IsFinite(input.YawLin))
        {
            throw new ArgumentOutOfRangeException(nameof(input));
        }
    }
}
