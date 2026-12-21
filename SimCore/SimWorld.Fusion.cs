using System;
using System.IO;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Phase 4D-2 cross-domain fusion world layer: isolated per-platform 4-state bearing
/// track pools, blind multi-ship triangulation, era-gated tactical datalink packet rings,
/// zero-rewind OOSM + Fast CI fusion into radar track slots, and opt-in cross-domain radar
/// cue baskets. All pools are preallocated; the hot path performs no managed allocations.
/// </summary>
public sealed partial class SimWorld
{
    public const int MaxBearingTracksPerSlot = 16;
    public const int MaxDatalinkPacketsPerSlot = 64;
    private const int WorldMaxTriangulationStrobes = 64;
    private const int WorldMaxTriangulationCandidates = 2048;
    private const int WorldMaxTriangulationTracks = 2048;
    private const int MaxFusionCueRequests = 32;

    private BearingTrackPool[]? slotBearingPools;
    private DatalinkSpec?[]? slotDatalinkSpecs;
    private DatalinkState[]? slotDatalinkStates;
    private DatalinkPacketRing[]? slotDatalinkRings;
    private bool[]? slotFusionCueEnabled;

    private BearingStrobeObservation[]? fusionStrobeScratch;
    private TriangulationCandidate[]? fusionCandidateScratch;
    private Track3D[]? fusionTriangulatedScratch;
    private int fusionTriangulatedTrackCount;
    private DatalinkTrackPacket[]? fusionDuePacketScratch;
    private Vec3d[]? fusionSlotPositions;
    private Vec3d[]? fusionSlotVelocities;
    private Quatd[]? fusionSlotOrientations;
    private bool[]? fusionSlotPoseValid;

    private void AllocateFusionPools(int entityCapacity)
    {
        slotBearingPools = new BearingTrackPool[entityCapacity];
        slotDatalinkSpecs = new DatalinkSpec?[entityCapacity];
        slotDatalinkStates = new DatalinkState[entityCapacity];
        slotDatalinkRings = new DatalinkPacketRing[entityCapacity];
        slotFusionCueEnabled = new bool[entityCapacity];
        for (int i = 0; i < entityCapacity; i++)
        {
            slotBearingPools[i] = new BearingTrackPool(MaxBearingTracksPerSlot);
            slotDatalinkRings[i] = new DatalinkPacketRing(MaxDatalinkPacketsPerSlot);
        }

        fusionStrobeScratch = new BearingStrobeObservation[Math.Min(WorldMaxTriangulationStrobes, Math.Max(2, entityCapacity * 4))];
        fusionCandidateScratch = new TriangulationCandidate[WorldMaxTriangulationCandidates];
        fusionTriangulatedScratch = new Track3D[WorldMaxTriangulationTracks];
        fusionTriangulatedTrackCount = 0;
        fusionDuePacketScratch = new DatalinkTrackPacket[MaxDatalinkPacketsPerSlot];
        fusionSlotPositions = new Vec3d[entityCapacity];
        fusionSlotVelocities = new Vec3d[entityCapacity];
        fusionSlotOrientations = new Quatd[entityCapacity];
        fusionSlotPoseValid = new bool[entityCapacity];
    }

    /// <summary>
    /// Configures a live platform's tactical datalink. The link is programmatic (no
    /// configs/ changes) and resets that node's ring/state. A node index maps to one bit of
    /// the 64-bit <see cref="DatalinkTrackPacket.ContributorMask"/>; capacities above 64
    /// platform slots cannot carry datalinks.
    /// </summary>
    public void SetDatalink(EntityHandle handle, DatalinkSpec spec)
    {
        EnsureMultiBody();
        ArgumentNullException.ThrowIfNull(spec);
        if (!Entities.IsAlive(handle) || pendingDespawn![handle.Index])
        {
            throw new ArgumentException("Datalink handle must reference a live platform.", nameof(handle));
        }

        if (handle.Index >= 64)
        {
            throw new InvalidOperationException("Datalink contributor masks support at most 64 platform slots.");
        }

        DatalinkKernel.ValidateSpec(spec);
        DatalinkSpec effective = spec with { Role = spec.Role };
        slotDatalinkSpecs![handle.Index] = effective;
        slotDatalinkRings![handle.Index]!.Clear();
        ulong bit = 1UL << (int)handle.Index;
        slotDatalinkStates![handle.Index] = new DatalinkState
        {
            Configured = true,
            NodeBitIndex = handle.Index,
            NextPacketId = 1u,
            TxAccumulatorS = 0.0,
            LocalContributorMask = bit,
        };
        if (slotRadars![handle.Index] is not null)
        {
            Span<TrackSlot> tracks = GetRadarTrackSpan((int)handle.Index);
            for (int t = 0; t < tracks.Length; t++)
            {
                if (tracks[t].State != TrackLifecycleState.Dropped)
                {
                    tracks[t].ContributorMask |= bit;
                }
            }
        }
    }

    /// <summary>Removes a platform's datalink and clears its pending receive ring.</summary>
    public void ClearDatalink(EntityHandle handle)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(handle) || handle.Index >= slotDatalinkSpecs!.Length)
        {
            throw new ArgumentException("Datalink handle must reference a live platform.", nameof(handle));
        }

        slotDatalinkSpecs![handle.Index] = null;
        slotDatalinkStates![handle.Index] = default;
        slotDatalinkRings![handle.Index]!.Clear();
    }

    public bool TryGetDatalinkState(EntityHandle handle, out DatalinkState stateOut)
    {
        if (isMultiBody && Entities.IsAlive(handle) && handle.Index < slotDatalinkStates!.Length && slotDatalinkSpecs![handle.Index] is not null)
        {
            stateOut = slotDatalinkStates[handle.Index];
            return true;
        }

        stateOut = default;
        return false;
    }

    /// <summary>Copies the sorted pending datalink packets for a receiver; returns copied count.</summary>
    public int GetDatalinkPackets(EntityHandle receiver, Span<DatalinkTrackPacket> destination)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(receiver) || receiver.Index >= slotDatalinkRings!.Length)
        {
            return 0;
        }

        ReadOnlySpan<DatalinkTrackPacket> pending = slotDatalinkRings[receiver.Index]!.Packets;
        int count = Math.Min(pending.Length, destination.Length);
        pending[..count].CopyTo(destination);
        return count;
    }

    /// <summary>Returns a live platform's isolated bearing-track pool (full fixed capacity).</summary>
    public ReadOnlySpan<BearingTrack> GetBearingTracks(EntityHandle owner)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(owner) || owner.Index >= slotBearingPools!.Length)
        {
            return ReadOnlySpan<BearingTrack>.Empty;
        }

        return slotBearingPools[owner.Index]!.AsSpan();
    }

    /// <summary>Copies the most recent blind triangulation results; returns copied count.</summary>
    public int GetTriangulatedTracks(Span<Track3D> destination)
    {
        EnsureMultiBody();
        int count = Math.Min(fusionTriangulatedTrackCount, destination.Length);
        if (count > 0)
        {
            fusionTriangulatedScratch.AsSpan(0, count).CopyTo(destination);
        }

        return count;
    }

    /// <summary>
    /// Opt-in: when enabled on a live radar platform, idle aperture scheduling builds
    /// <see cref="DwellRequest"/> cue baskets strictly from that platform's own
    /// <see cref="BearingTrack"/> pool and fused <see cref="TrackSlot"/> estimates.
    /// </summary>
    public void SetCrossDomainCueing(EntityHandle radarOwner, bool enabled)
    {
        EnsureMultiBody();
        if (!Entities.IsAlive(radarOwner) || slotRadars![radarOwner.Index] is null)
        {
            throw new ArgumentException("Cross-domain cueing requires a live platform with a radar.", nameof(radarOwner));
        }

        slotFusionCueEnabled![radarOwner.Index] = enabled;
    }

    private void ClearFusionSlot(uint idx)
    {
        slotBearingPools![idx]!.Clear();
        slotDatalinkSpecs![idx] = null;
        slotDatalinkStates![idx] = default;
        slotDatalinkRings![idx]!.Clear();
        slotFusionCueEnabled![idx] = false;
    }

    private void CopyFusionTo(SimWorld destination)
    {
        int capacity = Entities.Generations.Length;
        if (destination.slotBearingPools is null || destination.slotDatalinkRings is null ||
            destination.slotBearingPools.Length != capacity)
        {
            throw new InvalidOperationException("Snapshot fusion pool capacities do not match.");
        }

        for (int i = 0; i < capacity; i++)
        {
            destination.slotBearingPools[i]!.CopyFrom(slotBearingPools![i]!.AsSpan());
            destination.slotDatalinkSpecs![i] = slotDatalinkSpecs![i];
            destination.slotDatalinkStates![i] = slotDatalinkStates![i];
            destination.slotDatalinkRings![i]!.CopyFrom(slotDatalinkRings![i]!.Packets);
            destination.slotFusionCueEnabled![i] = slotFusionCueEnabled![i];
        }

        destination.fusionTriangulatedTrackCount = fusionTriangulatedTrackCount;
        if (fusionTriangulatedTrackCount > 0)
        {
            fusionTriangulatedScratch.AsSpan(0, fusionTriangulatedTrackCount)
                .CopyTo(destination.fusionTriangulatedScratch.AsSpan(0, fusionTriangulatedTrackCount));
        }
    }

    private static bool HasFusionHashState(in SimWorld world)
    {
        if (world.slotDatalinkSpecs is null || world.slotBearingPools is null)
        {
            return false;
        }

        if (world.fusionTriangulatedTrackCount != 0)
        {
            return true;
        }

        int capacity = world.Entities.Generations.Length;
        for (int i = 0; i < capacity; i++)
        {
            if (world.slotDatalinkSpecs[i] is not null || world.slotFusionCueEnabled![i])
            {
                return true;
            }

            ReadOnlySpan<BearingTrack> tracks = world.slotBearingPools[i]!.AsSpan();
            for (int k = 0; k < tracks.Length; k++)
            {
                if (tracks[k].State != TrackLifecycleState.Dropped)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void WriteFusionHash(in SimWorld world, BinaryWriter writer)
    {
        if (!HasFusionHashState(in world))
        {
            return;
        }

        writer.Write((byte)0xA5u);
        int capacity = world.Entities.Generations.Length;
        for (int i = 0; i < capacity; i++)
        {
            writer.Write(world.slotDatalinkSpecs![i] is not null);
            if (world.slotDatalinkSpecs[i] is { } spec)
            {
                WriteDatalinkSpecHash(spec, writer);
            }

            DatalinkState ds = world.slotDatalinkStates![i];
            writer.Write(ds.Configured);
            writer.Write(ds.NodeBitIndex);
            writer.Write(ds.NextPacketId);
            writer.Write(ds.TxAccumulatorS);
            writer.Write(ds.PacketsSent);
            writer.Write(ds.PacketsReceived);
            writer.Write(ds.PacketsFused);
            writer.Write(ds.PacketsSkippedRumor);
            writer.Write(ds.PacketsDroppedStale);
            writer.Write(ds.LastFusedTick);
            writer.Write(ds.LocalContributorMask);
            writer.Write(world.slotFusionCueEnabled![i]);

            ReadOnlySpan<DatalinkTrackPacket> ring = world.slotDatalinkRings![i]!.Packets;
            writer.Write(ring.Length);
            for (int p = 0; p < ring.Length; p++)
            {
                WriteDatalinkPacketHash(in ring[p], writer);
            }

            ReadOnlySpan<BearingTrack> bearing = world.slotBearingPools![i]!.AsSpan();
            writer.Write(bearing.Length);
            for (int b = 0; b < bearing.Length; b++)
            {
                WriteBearingTrackHash(in bearing[b], writer);
            }
        }

        writer.Write(world.fusionTriangulatedTrackCount);
        for (int t = 0; t < world.fusionTriangulatedTrackCount; t++)
        {
            WriteTrack3DHash(in world.fusionTriangulatedScratch![t], writer);
        }
    }

    private static void WriteDatalinkSpecHash(DatalinkSpec spec, BinaryWriter writer)
    {
        writer.Write((byte)spec.Kind);
        writer.Write((byte)spec.Role);
        writer.Write(spec.CadenceS);
        writer.Write(spec.LatencyS);
        writer.Write(spec.QuantizationM);
        writer.Write(spec.MaxLatencyS);
        writer.Write(spec.SupportsThreeDimensionalFusion);
        writer.Write(spec.SupportsPeerMesh);
        writer.Write(spec.SupportsRelay);
        writer.Write(spec.Directional);
        writer.Write(spec.MainlobeHalfAngleRad);
        writer.Write(spec.OmniEsmDetectable);
        writer.Write(spec.SharesBearingStrobes);
        writer.Write(spec.CenterFrequencyHz);
        writer.Write(spec.SteeringVectorOnly);
        writer.Write(spec.QuantizedSaOnly);
    }

    // Hash stream only: WriteFusionHash feeds this deterministically into ComputeStateHash.
    // This is not a persisted snapshot/serialization format and has no reader counterpart;
    // state snapshots copy DatalinkTrackPacket structs in memory, so adding fields here
    // needs no reader or schema-version bump.
    private static void WriteDatalinkPacketHash(in DatalinkTrackPacket p, BinaryWriter writer)
    {
        writer.Write(p.PacketId);
        writer.Write(p.SenderId);
        writer.Write((byte)p.Kind);
        writer.Write((byte)p.SenderRole);
        writer.Write(p.TimestampTick);
        writer.Write(p.TimestampS);
        writer.Write(p.StateTimestampS);
        writer.Write(p.DeliveryTick);
        writer.Write(p.PositionM.X);
        writer.Write(p.PositionM.Y);
        writer.Write(p.PositionM.Z);
        writer.Write(p.VelocityMps.X);
        writer.Write(p.VelocityMps.Y);
        writer.Write(p.VelocityMps.Z);
        writer.Write(p.AccelerationMps2.X);
        writer.Write(p.AccelerationMps2.Y);
        writer.Write(p.AccelerationMps2.Z);
        for (int k = 0; k < 81; k++)
        {
            writer.Write(p.Covariance[k]);
        }

        writer.Write(p.ContributorMask);
        writer.Write(p.LastFusedTick);
        writer.Write(p.HasAcceleration);
        writer.Write(p.HasValidRange);
        writer.Write((byte)p.Confidence);
        writer.Write(p.TrackId);
        writer.Write(p.QuantizationM);
    }

    private static void WriteBearingTrackHash(in BearingTrack t, BinaryWriter writer)
    {
        writer.Write(t.TrackId);
        writer.Write(t.ShipId);
        writer.Write((byte)t.State);
        writer.Write((byte)t.Domain);
        writer.Write(t.BandMask);
        writer.Write((byte)t.MeasurementMask);
        writer.Write((byte)t.Confidence);
        writer.Write(t.HasValidRange);
        writer.Write(t.Promoted);
        writer.Write(t.SupportsOwnShipPassiveRanging);
        writer.Write(t.PsiRad);
        writer.Write(t.ThetaRad);
        writer.Write(t.PsiDotRadps);
        writer.Write(t.ThetaDotRadps);
        for (int k = 0; k < 16; k++)
        {
            writer.Write(t.Covariance[k]);
        }

        writer.Write(t.LastUpdateTimeS);
        writer.Write(t.CreatedTimeS);
        writer.Write(t.UpdateCount);
        writer.Write(t.RangeM);
        writer.Write(t.RangeSigmaM);
        writer.Write(t.FrequencyHz);
        writer.Write(t.FrequencySigmaHz);
        writer.Write(t.PriS);
        WriteVector(writer, t.ObserverPosM);
        WriteVector(writer, t.ObserverVelMps);
        WriteVector(writer, t.BaselineObserverPosM);
        writer.Write(t.BaselinePsiRad);
        writer.Write(t.BaselineThetaRad);
        writer.Write(t.DeltaSPerpM);
        writer.Write(t.PreviousAzStepRad);
        writer.Write(t.CurvatureSign);
        writer.Write(t.CurvatureMonotonic);
    }

    private static void WriteTrack3DHash(in Track3D t, BinaryWriter writer)
    {
        writer.Write(t.TrackId);
        writer.Write(t.Valid);
        writer.Write((byte)t.State);
        writer.Write((byte)t.Confidence);
        writer.Write((byte)t.SourceDomain);
        writer.Write((byte)t.MeasurementMask);
        writer.Write(t.HasValidRange);
        writer.Write(t.HasAcceleration);
        WriteVector(writer, t.PositionM);
        WriteVector(writer, t.VelocityMps);
        WriteVector(writer, t.AccelerationMps2);
        for (int k = 0; k < 81; k++)
        {
            writer.Write(t.Covariance[k]);
        }

        writer.Write(t.ContributorMask);
        writer.Write(t.LastFusedTick);
        writer.Write(t.TimestampTick);
        writer.Write(t.TimestampS);
    }

    private void UpdateFusionAfterSensors(double simTimeS)
    {
        RefreshFusionPoses();
        FeedIrstToBearingPools(simTimeS);
        FeedMawsToBearingPools(simTimeS);
        RunFusionTriangulation(simTimeS);
        StepFusionDatalinks(simTimeS);
    }

    private void RefreshFusionPoses()
    {
        int capacity = Entities.Generations.Length;
        for (int i = 0; i < capacity; i++)
        {
            fusionSlotPoseValid![i] = false;
            if (Entities.Occupied[i] && !pendingDespawn![i] &&
                TryGetSlotKinematics(i, out Vec3d pos, out Vec3d vel, out Quatd att))
            {
                fusionSlotPositions![i] = pos;
                fusionSlotVelocities![i] = vel;
                fusionSlotOrientations![i] = att;
                fusionSlotPoseValid[i] = true;
            }
        }
    }

    private bool CanShareDatalinkLink(int sender, int receiver, out uint hops)
    {
        hops = 0u;
        if (sender == receiver ||
            slotFaction![sender] != slotFaction[receiver] ||
            !fusionSlotPoseValid![sender] || !fusionSlotPoseValid[receiver] ||
            slotDatalinkSpecs![sender] is not { } senderSpec ||
            slotDatalinkSpecs[receiver] is not { } receiverSpec)
        {
            return false;
        }

        if (!DatalinkKernel.CanExchange(senderSpec, receiverSpec))
        {
            return false;
        }

        if (DatalinkKernel.HasLink(
                senderSpec,
                fusionSlotPositions![sender],
                fusionSlotOrientations![sender],
                fusionSlotPositions![receiver],
                fusionSlotOrientations![receiver],
                rfTerrain!))
        {
            hops = 1u;
            return true;
        }

        if (senderSpec.SupportsRelay)
        {
            int capacity = Entities.Generations.Length;
            for (int relay = 0; relay < capacity; relay++)
            {
                if (relay == sender || relay == receiver ||
                    slotFaction[relay] != slotFaction[sender] ||
                    !fusionSlotPoseValid[relay] ||
                    slotDatalinkSpecs[relay] is not { } relaySpec ||
                    !relaySpec.SupportsRelay)
                {
                    continue;
                }

                if (!DatalinkKernel.CanExchange(senderSpec, relaySpec) ||
                    !DatalinkKernel.CanExchange(relaySpec, receiverSpec))
                {
                    continue;
                }

                if (DatalinkKernel.HasLink(
                        senderSpec,
                        fusionSlotPositions[sender],
                        fusionSlotOrientations[sender],
                        fusionSlotPositions[relay],
                        fusionSlotOrientations[relay],
                        rfTerrain!) &&
                    DatalinkKernel.HasLink(
                        relaySpec,
                        fusionSlotPositions[relay],
                        fusionSlotOrientations[relay],
                        fusionSlotPositions[receiver],
                        fusionSlotOrientations[receiver],
                        rfTerrain!))
                {
                    hops = 2u;
                    return true;
                }
            }
        }

        return false;
    }

    private void FeedIrstToBearingPools(double simTimeS)
    {
        int capacity = Entities.Generations.Length;
        uint tick = (uint)Tick;
        for (int i = 0; i < capacity; i++)
        {
            if (!Entities.Occupied[i] || pendingDespawn![i] || irstSpecs![i] is not { } spec)
            {
                continue;
            }

            if (slotKind![i] == SimEntityKind.Airframe &&
                (airframeKills![i] & SubsystemKills.AirframeDestroyed) != 0)
            {
                continue;
            }

            if (!TryGetSlotKinematics(i, out Vec3d platformPos, out Vec3d platformVel, out Quatd platformToWorld))
            {
                continue;
            }

            IrstDiagnostics diag = irstDiagnostics![i];
            // A silent IRST tick (cadence not elapsed) carries forward the previous detection in
            // LastDetection for diagnostics only. Re-ingesting it here would advance angular
            // rates/DeltaSPerpM with no new measurement, over-contract radar tracks, and could
            // promote a stale LRF false-short return once diagnostics reset on the next tick.
            if (!diag.FrameExecuted)
            {
                continue;
            }

            DetectionMeasurement det = irstStates![i].LastDetection;
            if (!diag.Detected || (det.Mask & MeasurementMask.Azimuth) == 0)
            {
                continue;
            }

            ComputeSensorPose(platformPos, platformToWorld, in irstMounts![i], out Vec3d sensorPos, out Quatd sensorToWorld);
            double azBody = det.AzRad;
            double elBody = (det.Mask & MeasurementMask.Elevation) != 0 ? det.ElRad : 0.0;
            double cosEl = Math.Cos(elBody);
            Vec3d localFrd = new(cosEl * Math.Cos(azBody), cosEl * Math.Sin(azBody), -Math.Sin(elBody));
            Vec3d world = FrameRotation.Rotate(sensorToWorld, localFrd);
            double worldAz = Math.Atan2(world.Y, world.X);
            double worldEl = Math.Asin(Math.Clamp(world.Z, -1.0, 1.0));
            double sigmaAz = Math.Sqrt(Math.Max(det.AzVarRad2, 1e-10));
            bool hasEl = (det.Mask & MeasurementMask.Elevation) != 0;
            double sigmaEl = hasEl ? Math.Sqrt(Math.Max(det.ElVarRad2, 1e-10)) : 0.0;
            BearingStrobeObservation obs = new()
            {
                ShipId = (uint)i + 1u,
                ShipPosM = sensorPos,
                ShipVelMps = platformVel,
                AzRad = worldAz,
                ElRad = hasEl ? worldEl : 0.0,
                AzSigmaRad = sigmaAz,
                ElSigmaRad = sigmaEl,
                Mask = det.Mask & (MeasurementMask.Azimuth | MeasurementMask.Elevation),
                Domain = SensorDomain.Irst,
                BandMask = (uint)spec.SpectralBandMask,
                TimestampS = simTimeS,
                TimestampTick = tick,
                SupportsOwnShipPassiveRanging = spec.SupportsOwnShipPassiveRanging,
            };
            BearingTrackPool pool = slotBearingPools![i]!;
            int idx = pool.Update(in obs, tick);
            if (idx < 0)
            {
                continue;
            }

            bool validLrfRange = (det.Mask & MeasurementMask.Range) != 0 &&
                                 det.RangeM > 0.0 &&
                                 !diag.LrfFalseShortReturn;
            if (validLrfRange)
            {
                uint promotedId = pool.AsSpan()[idx].TrackId;
                if (pool.TryPromoteWithActiveRange(
                        idx,
                        det.RangeM,
                        Math.Sqrt(Math.Max(det.RangeVarM2, 1e-6)),
                        simTimeS,
                        tick,
                        promotedId,
                        out Track3D promoted))
                {
                    PersistPromotedTrackSlot(i, in promoted, simTimeS, tick);
                }
                else if (slotRadars![i] is not null)
                {
                    // A repeat LRF frame on an already-promoted bearing track is still a valid
                    // angular measurement for the corresponding radar TrackSlot.
                    ApplyIrstBearingToRadarTracks(i, sensorPos, worldAz, worldEl, hasEl, sigmaAz, sigmaEl, simTimeS, tick);
                }
            }
            else if (slotRadars![i] is not null)
            {
                ApplyIrstBearingToRadarTracks(i, sensorPos, worldAz, worldEl, hasEl, sigmaAz, sigmaEl, simTimeS, tick);
            }
        }
    }

    private void PersistPromotedTrackSlot(int slot, in Track3D promoted, double simTimeS, uint tick)
    {
        if (slotRadars![slot] is not { } radar)
        {
            return;
        }

        Span<TrackSlot> tracks = GetRadarTrackSpan(slot);
        if (tracks.Length == 0)
        {
            return;
        }

        int best = -1;
        double bestDistSq = double.PositiveInfinity;
        TrackerConfig trackerCfg = radar.Tracker;
        for (int t = 0; t < tracks.Length; t++)
        {
            ref readonly TrackSlot trk = ref tracks[t];
            if (trk.State is not (TrackLifecycleState.Firm or TrackLifecycleState.Coasting) || trk.TrackId == 0)
            {
                continue;
            }

            Track3D snap = TrackerAndFusion.QueryTrack3D(in trk, in trackerCfg, simTimeS, tick);
            if (!snap.Valid)
            {
                continue;
            }

            double dx = snap.PositionM.X - promoted.PositionM.X;
            double dy = snap.PositionM.Y - promoted.PositionM.Y;
            double dz = snap.PositionM.Z - promoted.PositionM.Z;
            double distSq = (dx * dx) + (dy * dy) + (dz * dz);
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                best = t;
            }
        }

        if (best >= 0 && bestDistSq > 5_000.0 * 5_000.0)
        {
            best = -1;
        }

        int target = best;
        Track3D toWrite = promoted;
        if (best >= 0)
        {
            // Update the matching local track in place, preserving its identity and any
            // network provenance so a later datalink cycle still applies the rumor filter.
            toWrite.TrackId = tracks[best].TrackId;
            toWrite.ContributorMask = tracks[best].ContributorMask;
            toWrite.LastFusedTick = tracks[best].LastFusedTick;
        }
        else
        {
            for (int t = 0; t < tracks.Length; t++)
            {
                if (tracks[t].State == TrackLifecycleState.Dropped)
                {
                    target = t;
                    break;
                }
            }

            if (target < 0)
            {
                return;
            }

            uint newId = slotNextTrackId![slot]++;
            if (newId == 0u)
            {
                newId = slotNextTrackId[slot]++;
            }

            toWrite.TrackId = newId;
        }

        toWrite.Valid = true;
        toWrite.State = TrackLifecycleState.Firm;
        toWrite.Confidence = TrackConfidence.Nominal;
        toWrite.HasValidRange = true;
        TrackerAndFusion.WriteTrack3D(ref tracks[target], in toWrite, in trackerCfg, tick, simTimeS);
    }

    private void ApplyIrstBearingToRadarTracks(
        int slot,
        Vec3d sensorPosM,
        double worldAz,
        double worldEl,
        bool hasElevation,
        double sigmaAz,
        double sigmaEl,
        double simTimeS,
        uint tick)
    {
        RadarDefinition? radar = slotRadars![slot];
        if (radar is null)
        {
            return;
        }

        Span<TrackSlot> tracks = GetRadarTrackSpan(slot);
        if (tracks.Length == 0)
        {
            return;
        }

        TrackerConfig cfg = radar.Tracker;
        int best = -1;
        double bestScore = double.PositiveInfinity;
        for (int t = 0; t < tracks.Length; t++)
        {
            ref readonly TrackSlot trk = ref tracks[t];
            if (trk.State is not (TrackLifecycleState.Firm or TrackLifecycleState.Coasting) ||
                trk.Confidence == TrackConfidence.TentativeGhostAmbiguous ||
                !(trk.HasValidRange || !trk.IsAngleOnly))
            {
                continue;
            }

            Track3D snap = TrackerAndFusion.QueryTrack3D(in trk, in cfg, simTimeS, tick);
            if (!snap.Valid)
            {
                continue;
            }

            Vec3d rel = new(snap.PositionM.X - sensorPosM.X, snap.PositionM.Y - sensorPosM.Y, snap.PositionM.Z - sensorPosM.Z);
            double rangeSq = (rel.X * rel.X) + (rel.Y * rel.Y) + (rel.Z * rel.Z);
            if (!(rangeSq > 1.0))
            {
                continue;
            }

            double range = Math.Sqrt(rangeSq);
            double predAz = Math.Atan2(rel.Y, rel.X);
            double predEl = Math.Asin(Math.Clamp(rel.Z / range, -1.0, 1.0));
            double dAz = WrapAnglePiLocal(worldAz - predAz);
            double dEl = hasElevation ? worldEl - predEl : 0.0;
            double score = (dAz * dAz) / (sigmaAz * sigmaAz);
            if (hasElevation && sigmaEl > 0.0)
            {
                score += (dEl * dEl) / (sigmaEl * sigmaEl);
            }

            if (score < bestScore)
            {
                bestScore = score;
                best = t;
            }
        }

        if (best >= 0 && bestScore <= 400.0)
        {
            TrackerAndFusion.ApplyBearingOnlyUpdate(
                ref tracks[best],
                sensorPosM,
                worldAz,
                worldEl,
                hasElevation,
                sigmaAz,
                sigmaEl,
                simTimeS,
                in cfg);
        }
    }

    private void FeedMawsToBearingPools(double simTimeS)
    {
        int capacity = Entities.Generations.Length;
        uint tick = (uint)Tick;
        for (int i = 0; i < capacity; i++)
        {
            if (!Entities.Occupied[i] || pendingDespawn![i] || mawsSpecs![i] is null)
            {
                continue;
            }

            if (slotKind![i] == SimEntityKind.Airframe &&
                (airframeKills![i] & SubsystemKills.AirframeDestroyed) != 0)
            {
                continue;
            }

            if (!TryGetSlotKinematics(i, out Vec3d platformPos, out Vec3d platformVel, out _))
            {
                continue;
            }

            MawsState state = mawsStates![i];
            for (int s = 0; s < MawsSpec.MaxSlots; s++)
            {
                MawsThreatSlot threat = state.Slots[s];
                if (!threat.Active)
                {
                    continue;
                }

                Vec3d u = SimMath.SafeNormalize(threat.LosDirWorld);
                double lenSq = (u.X * u.X) + (u.Y * u.Y) + (u.Z * u.Z);
                if (!(lenSq > 0.5))
                {
                    continue;
                }

                const double MawsAngleSigmaRad = 0.02;
                BearingStrobeObservation obs = new()
                {
                    ShipId = (uint)i + 1u,
                    ShipPosM = platformPos,
                    ShipVelMps = platformVel,
                    AzRad = Math.Atan2(u.Y, u.X),
                    ElRad = Math.Asin(Math.Clamp(u.Z, -1.0, 1.0)),
                    AzSigmaRad = MawsAngleSigmaRad,
                    ElSigmaRad = MawsAngleSigmaRad,
                    Mask = MeasurementMask.Azimuth | MeasurementMask.Elevation,
                    Domain = SensorDomain.Maws,
                    BandMask = (uint)threat.Passband,
                    TimestampS = simTimeS,
                    TimestampTick = tick,
                    SupportsOwnShipPassiveRanging = false,
                };
                slotBearingPools![i]!.Update(in obs, tick);
            }
        }
    }

    private void FeedRwrDetectionsToBearingPool(
        int slot,
        int detectionCount,
        Vec3d observerPosM,
        Vec3d observerVelMps,
        double simTimeS,
        in RwrDefinition rwrDef)
    {
        if (detectionCount <= 0 || slotBearingPools![slot] is not { } pool)
        {
            return;
        }

        uint tick = (uint)Tick;
        for (int d = 0; d < detectionCount; d++)
        {
            RfDetection det = rfDetectionScratch![d];
            if ((det.Mask & MeasurementMask.Azimuth) == 0 || !double.IsFinite(det.AzRad))
            {
                continue;
            }

            bool hasEl = (det.Mask & MeasurementMask.Elevation) != 0;
            double sigma = Math.Max(1e-4, det.AngleSigmaRad);
            double freq = det.CenterFrequencyHz > 0.0 && double.IsFinite(det.CenterFrequencyHz) ? det.CenterFrequencyHz : 0.0;
            double freqSigma = rwrDef.Quality.FrequencySigmaHz > 0.0
                ? rwrDef.Quality.FrequencySigmaHz
                : Math.Max(1.0, freq * 1e-6);
            double pri = det.PrfHz > 0.0 && double.IsFinite(det.PrfHz) ? 1.0 / det.PrfHz : 0.0;
            BearingStrobeObservation obs = new()
            {
                ShipId = (uint)slot + 1u,
                ShipPosM = observerPosM,
                ShipVelMps = observerVelMps,
                AzRad = det.AzRad,
                ElRad = hasEl ? Math.Clamp(det.ElRad, -Math.PI * 0.5, Math.PI * 0.5) : 0.0,
                AzSigmaRad = sigma,
                ElSigmaRad = hasEl ? sigma : 0.0,
                Mask = det.Mask & (MeasurementMask.Azimuth | MeasurementMask.Elevation),
                Domain = SensorDomain.Rwr,
                BandMask = (uint)det.Band,
                FrequencyHz = freq,
                FrequencySigmaHz = freqSigma,
                PriS = pri,
                TimestampS = simTimeS,
                TimestampTick = tick,
                SupportsOwnShipPassiveRanging = rwrDef.SupportsOwnShipPassiveRanging,
            };
            pool.Update(in obs, tick);
        }
    }

    private void RunFusionTriangulation(double simTimeS)
    {
        int capacity = Entities.Generations.Length;
        fusionTriangulatedTrackCount = 0;
        Span<ulong> seenClusters = stackalloc ulong[64];
        int seenCount = 0;
        int maxNodes = Math.Min(capacity, 64);

        for (int anchor = 0; anchor < maxNodes; anchor++)
        {
            if (!Entities.Occupied[anchor] || pendingDespawn![anchor] || !fusionSlotPoseValid![anchor] ||
                slotDatalinkSpecs![anchor] is not { SharesBearingStrobes: true })
            {
                continue;
            }

            ulong clusterMask = 1UL << anchor;
            int nodeCount = 1;
            for (int peer = 0; peer < maxNodes; peer++)
            {
                if (peer == anchor || !Entities.Occupied[peer] || pendingDespawn![peer] || !fusionSlotPoseValid[peer] ||
                    slotDatalinkSpecs[peer] is not { SharesBearingStrobes: true })
                {
                    continue;
                }

                if (CanShareDatalinkLink(anchor, peer, out _) && CanShareDatalinkLink(peer, anchor, out _))
                {
                    clusterMask |= 1UL << peer;
                    nodeCount++;
                }
            }

            if (nodeCount < 2)
            {
                continue;
            }

            bool duplicateCluster = false;
            for (int s = 0; s < seenCount; s++)
            {
                if (seenClusters[s] == clusterMask)
                {
                    duplicateCluster = true;
                    break;
                }
            }

            if (duplicateCluster)
            {
                continue;
            }

            seenClusters[seenCount++] = clusterMask;
            int strobeCount = 0;
            for (int i = 0; i < maxNodes && strobeCount < fusionStrobeScratch!.Length; i++)
            {
                if ((clusterMask & (1UL << i)) == 0UL)
                {
                    continue;
                }

                ReadOnlySpan<BearingTrack> tracks = slotBearingPools![i]!.AsSpan();
                for (int t = 0; t < tracks.Length && strobeCount < fusionStrobeScratch.Length; t++)
                {
                    ref readonly BearingTrack trk = ref tracks[t];
                    if (trk.State == TrackLifecycleState.Dropped)
                    {
                        continue;
                    }

                    bool hasEl = (trk.MeasurementMask & MeasurementMask.Elevation) != 0;
                    double varAz = trk.Covariance[0];
                    double varEl = hasEl ? trk.Covariance[5] : 0.0;
                    if (!(varAz > 0.0) || (hasEl && !(varEl > 0.0)))
                    {
                        continue;
                    }

                    fusionStrobeScratch[strobeCount++] = new BearingStrobeObservation
                    {
                        ShipId = (uint)i + 1u,
                        ShipPosM = trk.ObserverPosM,
                        ShipVelMps = trk.ObserverVelMps,
                        AzRad = trk.PsiRad,
                        ElRad = hasEl ? trk.ThetaRad : 0.0,
                        AzSigmaRad = Math.Sqrt(varAz),
                        ElSigmaRad = hasEl ? Math.Sqrt(varEl) : 0.0,
                        Mask = trk.MeasurementMask & (MeasurementMask.Azimuth | MeasurementMask.Elevation),
                        Domain = trk.Domain,
                        BandMask = trk.BandMask,
                        FrequencyHz = trk.FrequencyHz,
                        FrequencySigmaHz = trk.FrequencySigmaHz,
                        PriS = trk.PriS,
                        HasAngularRate = trk.UpdateCount >= 2u,
                        AzRateRadps = trk.PsiDotRadps,
                        ElRateRadps = trk.ThetaDotRadps,
                        TimestampS = trk.LastUpdateTimeS,
                        TimestampTick = (uint)Tick,
                        SupportsOwnShipPassiveRanging = trk.SupportsOwnShipPassiveRanging,
                    };
                }
            }

            if (strobeCount < 2)
            {
                continue;
            }

            ReadOnlySpan<BearingStrobeObservation> strobes = fusionStrobeScratch.AsSpan(0, strobeCount);
            int candidateCount = TriangulationKernel.TriangulateStrobes(strobes, fusionCandidateScratch!);
            for (int c = 0; c < candidateCount && fusionTriangulatedTrackCount < fusionTriangulatedScratch!.Length; c++)
            {
                TriangulationCandidate cand = fusionCandidateScratch![c];
                uint id = 0x80000000u | (uint)(fusionTriangulatedTrackCount + 1);
                if (TriangulationKernel.TryPromoteCandidate(in cand, id, out Track3D promoted))
                {
                    promoted.TimestampS = simTimeS;
                    promoted.TimestampTick = (uint)Tick;
                    fusionTriangulatedScratch[fusionTriangulatedTrackCount++] = promoted;
                }
            }
        }
    }

    private void StepFusionDatalinks(double simTimeS)
    {
        int capacity = Entities.Generations.Length;
        uint tick = (uint)Tick;
        for (int sender = 0; sender < capacity; sender++)
        {
            if (slotDatalinkSpecs![sender] is not { } senderSpec || !fusionSlotPoseValid![sender])
            {
                continue;
            }

            ref DatalinkState senderState = ref slotDatalinkStates![sender];
            if (!senderState.Configured)
            {
                continue;
            }

            senderState.TxAccumulatorS += Dt;
            if (senderState.TxAccumulatorS + 1e-12 < senderSpec.CadenceS)
            {
                continue;
            }

            senderState.TxAccumulatorS -= senderSpec.CadenceS;
            if (senderState.TxAccumulatorS < 0.0)
            {
                senderState.TxAccumulatorS = 0.0;
            }

            bool senderTransmitted = false;
            if (slotRadars![sender] is { } radar)
            {
                ulong senderBit = 1UL << sender;
                TrackerConfig trackerCfg = radar.Tracker;
                Span<TrackSlot> tracks = GetRadarTrackSpan(sender);
                for (int t = 0; t < tracks.Length; t++)
                {
                    ref readonly TrackSlot trk = ref tracks[t];
                    if (trk.State is not (TrackLifecycleState.Firm or TrackLifecycleState.Coasting) ||
                        trk.TrackId == 0 || trk.Confidence != TrackConfidence.Nominal)
                    {
                        continue;
                    }

                    Track3D snap = TrackerAndFusion.QueryTrack3D(in trk, in trackerCfg, simTimeS, tick);
                    if (!snap.Valid || !snap.HasValidRange)
                    {
                        continue;
                    }

                    // The state is predicted to simTimeS, while LastDetectionTimeS is the last
                    // true measurement (onboard radar or a datalink source that has not been
                    // superseded). Send both: StateTimestampS tells the receiver where OOSM
                    // propagation starts, TimestampS/Tick keep rumor suppression, stale aging
                    // and coast-to-drop provenance honest.
                    double sourceTimeS = trk.LastDetectionTimeS;
                    if (!double.IsFinite(sourceTimeS) || sourceTimeS < 0.0 || sourceTimeS > simTimeS + 1e-9)
                    {
                        sourceTimeS = simTimeS;
                    }

                    uint sourceTick = SourceTickFor(sourceTimeS, tick);
                    if (TransmitDatalinkTrack(
                            sender,
                            senderSpec,
                            ref senderState,
                            in snap,
                            trk.ContributorMask | senderBit,
                            trk.TrackId,
                            trk.LastFusedTick,
                            sourceTimeS,
                            simTimeS,
                            sourceTick,
                            tick))
                    {
                        senderTransmitted = true;
                    }
                }
            }
            else
            {
                // A radar-less platform has no TrackSlot storage, but a promoted bearing track
                // with range (LRF or datalink promotion) is a sendable 3D track. Its promoted
                // state is anchored at LastUpdateTimeS, so that time is both the source and
                // state timestamp; receivers OOSM-propagate from there to the current time.
                ulong senderBit = 1UL << sender;
                BearingTrackPool pool = slotBearingPools![sender]!;
                ReadOnlySpan<BearingTrack> bearingTracks = pool.AsSpan();
                for (int t = 0; t < bearingTracks.Length; t++)
                {
                    ref readonly BearingTrack btrk = ref bearingTracks[t];
                    if (btrk.State is not (TrackLifecycleState.Firm or TrackLifecycleState.Coasting) ||
                        !btrk.Promoted || !btrk.HasValidRange ||
                        btrk.Confidence != TrackConfidence.Nominal)
                    {
                        continue;
                    }

                    double sourceTimeS = btrk.LastUpdateTimeS;
                    if (!double.IsFinite(sourceTimeS) || sourceTimeS < 0.0 || sourceTimeS > simTimeS + 1e-9)
                    {
                        sourceTimeS = simTimeS;
                    }

                    uint sourceTick = SourceTickFor(sourceTimeS, tick);
                    if (!pool.TryGetPromotedTrack3D(t, sourceTick, out Track3D snap) ||
                        !snap.Valid || !snap.HasValidRange)
                    {
                        continue;
                    }

                    if (TransmitDatalinkTrack(
                            sender,
                            senderSpec,
                            ref senderState,
                            in snap,
                            snap.ContributorMask | senderBit,
                            snap.TrackId,
                            snap.LastFusedTick,
                            sourceTimeS,
                            sourceTimeS,
                            sourceTick,
                            tick))
                    {
                        senderTransmitted = true;
                    }
                }
            }

            if (senderTransmitted)
            {
                EmitDatalinkEsmIntercepts(sender, senderSpec, simTimeS, tick);
            }
        }

        for (int receiver = 0; receiver < capacity; receiver++)
        {
            if (slotDatalinkSpecs![receiver] is null || slotDatalinkRings![receiver] is null)
            {
                continue;
            }

            ref DatalinkState receiverState = ref slotDatalinkStates![receiver];
            if (!receiverState.Configured)
            {
                continue;
            }

            ReceiveDatalinkPackets(simTimeS, receiver, ref receiverState);
        }
    }

    private bool TransmitDatalinkTrack(
        int sender,
        DatalinkSpec senderSpec,
        ref DatalinkState senderState,
        in Track3D snap,
        ulong contributorMask,
        uint trackId,
        uint lastFusedTick,
        double sourceTimeS,
        double stateTimeS,
        uint sourceTick,
        uint tick)
    {
        if (!snap.Valid || !snap.HasValidRange || snap.Confidence != TrackConfidence.Nominal)
        {
            return false;
        }

        bool eraLimited = senderSpec.QuantizedSaOnly || senderSpec.SteeringVectorOnly ||
                          !senderSpec.SupportsThreeDimensionalFusion;
        CovMatrix9 packetCov = snap.Covariance;
        if (eraLimited)
        {
            double grid = Math.Max(1.0, senderSpec.QuantizationM);
            double pVar = (grid * grid) / 12.0;
            packetCov = default;
            packetCov[0] = pVar;
            packetCov[(1 * 9) + 1] = pVar;
            packetCov[(2 * 9) + 2] = pVar;
            packetCov[(3 * 9) + 3] = 1e4;
            packetCov[(4 * 9) + 4] = 1e4;
            packetCov[(5 * 9) + 5] = 1e4;
            packetCov[(6 * 9) + 6] = 1e2;
            packetCov[(7 * 9) + 7] = 1e2;
            packetCov[(8 * 9) + 8] = 1e2;
        }

        DatalinkTrackPacket packet = new()
        {
            PacketId = senderState.NextPacketId++,
            SenderId = (uint)sender + 1u,
            Kind = senderSpec.Kind,
            SenderRole = senderSpec.Role,
            TimestampTick = sourceTick,
            TimestampS = sourceTimeS,
            StateTimestampS = stateTimeS,
            PositionM = snap.PositionM,
            VelocityMps = eraLimited ? default : snap.VelocityMps,
            AccelerationMps2 = eraLimited ? default : snap.AccelerationMps2,
            Covariance = packetCov,
            ContributorMask = contributorMask,
            LastFusedTick = lastFusedTick,
            HasAcceleration = !eraLimited && snap.HasAcceleration,
            HasValidRange = !eraLimited,
            Confidence = TrackConfidence.Nominal,
            TrackId = trackId,
            QuantizationM = senderSpec.QuantizationM,
        };
        packet = DatalinkKernel.Quantize(in packet, senderSpec.QuantizationM);
        if (eraLimited)
        {
            // Keep non-3D legacy packets free of velocity/acceleration content after quantization.
            packet.VelocityMps = default;
            packet.AccelerationMps2 = default;
        }

        uint latencyTicks = senderSpec.LatencyS <= 0.0
            ? 0u
            : (uint)Math.Max(1.0, Math.Ceiling((senderSpec.LatencyS / Dt) - 1e-9));
        int capacity = Entities.Generations.Length;
        for (int receiver = 0; receiver < capacity; receiver++)
        {
            // Radar-less platforms can still receive era-appropriate SA/bearing links; the
            // receiver's own link spec decides whether it fuses or only consumes SA.
            if (receiver == sender || slotDatalinkSpecs![receiver] is null)
            {
                continue;
            }

            if (!CanShareDatalinkLink(sender, receiver, out uint hops))
            {
                continue;
            }

            DatalinkTrackPacket queued = packet;
            queued.DeliveryTick = tick + (latencyTicks * hops);
            if (slotDatalinkRings![receiver]!.TryEnqueue(in queued))
            {
                senderState.PacketsSent++;
            }
        }

        return true;
    }

    private uint SourceTickFor(double sourceTimeS, uint fallbackTick)
    {
        if (!double.IsFinite(sourceTimeS) || sourceTimeS <= 0.0)
        {
            return 0u;
        }

        if (!(Dt > 0.0) || !double.IsFinite(Dt))
        {
            return fallbackTick;
        }

        double rawTick = Math.Round(sourceTimeS / Dt, MidpointRounding.AwayFromZero);
        if (!double.IsFinite(rawTick) || rawTick <= 0.0)
        {
            return 0u;
        }

        uint resolved = rawTick >= uint.MaxValue ? uint.MaxValue : (uint)rawTick;
        return resolved > fallbackTick ? fallbackTick : resolved;
    }

    private void ReceiveDatalinkPackets(double simTimeS, int receiverSlot, ref DatalinkState receiverState)
    {
        DatalinkPacketRing ring = slotDatalinkRings![receiverSlot]!;
        if (ring.Count == 0)
        {
            return;
        }

        uint tick = (uint)Tick;
        int due = ring.PopDue(tick, fusionDuePacketScratch!);
        if (due == 0)
        {
            return;
        }

        DatalinkSpec receiverSpec = slotDatalinkSpecs![receiverSlot]!;
        if (!receiverSpec.SupportsThreeDimensionalFusion)
        {
            receiverState.PacketsReceived += (uint)due;
            return;
        }

        ulong ownBit = 1UL << receiverSlot;
        if (slotRadars![receiverSlot] is not { } radar)
        {
            // A radar-less platform has no TrackSlot storage, but it can still consume 3D
            // datalink tracks by promoting a matching bearing-only track through promotion
            // gate 4 (angular Mahalanobis gate <= 9.21). The bearing pool carries the promoted
            // range/confidence state for subsequent cueing or sharing.
            for (int p = 0; p < due; p++)
            {
                ref readonly DatalinkTrackPacket packet = ref fusionDuePacketScratch![p];
                receiverState.PacketsReceived++;
                if (packet.Kind is not (DatalinkKind.Link16 or DatalinkKind.MadlIfdl) ||
                    packet.Confidence == TrackConfidence.TentativeGhostAmbiguous)
                {
                    continue;
                }

                if (!OosmPropagator.TryForwardPropagate(in packet, simTimeS, tick, out Track3D propagated))
                {
                    receiverState.PacketsDroppedStale++;
                    continue;
                }

                TryPromoteBearingFromDatalink(receiverSlot, in packet, in propagated, simTimeS, tick);
            }

            return;
        }

        Span<TrackSlot> tracks = GetRadarTrackSpan(receiverSlot);
        TrackerConfig cfg = radar.Tracker;
        for (int p = 0; p < due; p++)
        {
            ref readonly DatalinkTrackPacket packet = ref fusionDuePacketScratch![p];
            receiverState.PacketsReceived++;
            if (packet.Kind is not (DatalinkKind.Link16 or DatalinkKind.MadlIfdl) ||
                packet.Confidence == TrackConfidence.TentativeGhostAmbiguous)
            {
                continue;
            }

            // Propagate the out-of-sequence measurement to the current time before any spatial
            // association so a fast target on a high-latency link is compared at its propagated
            // position rather than spawning a duplicate track from its stale position. Stale
            // packets are discarded here, before they can touch a local track.
            if (!OosmPropagator.TryForwardPropagate(in packet, simTimeS, tick, out Track3D propagated))
            {
                receiverState.PacketsDroppedStale++;
                continue;
            }

            // Preserve the original measurement/source timestamp on the propagated metadata.
            // The kinematic state is at simTimeS, while TimestampS/Tick stay the source time so
            // fusion/adoption can carry honest provenance into outgoing packets and expiry.
            propagated.TimestampS = packet.TimestampS;
            propagated.TimestampTick = packet.TimestampTick;
            TryPromoteBearingFromDatalink(receiverSlot, in packet, in propagated, simTimeS, tick);

            if (tracks.Length == 0)
            {
                continue;
            }

            int best = -1;
            double bestDistSq = double.PositiveInfinity;
            for (int t = 0; t < tracks.Length; t++)
            {
                ref readonly TrackSlot trk = ref tracks[t];
                if (trk.State is not (TrackLifecycleState.Firm or TrackLifecycleState.Coasting) ||
                    trk.TrackId == 0 || trk.Confidence != TrackConfidence.Nominal)
                {
                    continue;
                }

                Track3D localSnap = TrackerAndFusion.QueryTrack3D(in trk, in cfg, simTimeS, tick);
                if (!localSnap.Valid)
                {
                    continue;
                }

                double dx = localSnap.PositionM.X - propagated.PositionM.X;
                double dy = localSnap.PositionM.Y - propagated.PositionM.Y;
                double dz = localSnap.PositionM.Z - propagated.PositionM.Z;
                double distSq = (dx * dx) + (dy * dy) + (dz * dz);
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    best = t;
                }
            }

            if (best >= 0 && bestDistSq > 20_000.0 * 20_000.0)
            {
                best = -1;
            }

            if (best >= 0)
            {
                ref TrackSlot localSlot = ref tracks[best];
                Track3D local = TrackerAndFusion.QueryTrack3D(in localSlot, in cfg, simTimeS, tick);
                ulong localMask = local.ContributorMask | ownBit;
                if (FastCi.ShouldSkipFusion(localMask, localSlot.LastFusedTick, packet.ContributorMask, packet.TimestampTick))
                {
                    receiverState.PacketsSkippedRumor++;
                    continue;
                }

                local.ContributorMask = localMask;
                local.LastFusedTick = localSlot.LastFusedTick;
                local.TimestampS = localSlot.LastDetectionTimeS;
                local.TimestampTick = SourceTickFor(localSlot.LastDetectionTimeS, tick);
                propagated.LastFusedTick = Math.Max(propagated.LastFusedTick, packet.LastFusedTick);
                Track3D fused = FastCi.Fuse(in local, in propagated, local.HasAcceleration && propagated.HasAcceleration);
                fused.TrackId = localSlot.TrackId;
                fused.State = TrackLifecycleState.Firm;
                fused.Confidence = TrackConfidence.Nominal;
                fused.HasValidRange = true;
                fused.TimestampTick = SourceTickFor(fused.TimestampS, tick);
                fused.ContributorMask |= ownBit;
                fused.LastFusedTick = Math.Max(localSlot.LastFusedTick, Math.Max(packet.LastFusedTick, packet.TimestampTick));
                TrackerAndFusion.WriteTrack3D(ref localSlot, in fused, in cfg, tick, simTimeS);
                localSlot.ContributorMask |= ownBit;
                localSlot.LastFusedTick = fused.LastFusedTick;
                receiverState.PacketsFused++;
                receiverState.LastFusedTick = fused.LastFusedTick;
                receiverState.LocalContributorMask |= fused.ContributorMask;
                continue;
            }

            int free = -1;
            for (int t = 0; t < tracks.Length; t++)
            {
                if (tracks[t].State == TrackLifecycleState.Dropped)
                {
                    free = t;
                    break;
                }
            }

            if (free < 0)
            {
                continue;
            }

            uint newId = slotNextTrackId![receiverSlot]++;
            if (newId == 0u)
            {
                newId = slotNextTrackId[receiverSlot]++;
            }

            Track3D newTrack = propagated;
            newTrack.TrackId = newId;
            newTrack.State = TrackLifecycleState.Firm;
            newTrack.Confidence = TrackConfidence.Nominal;
            newTrack.HasValidRange = true;
            newTrack.ContributorMask = packet.ContributorMask | ownBit;
            newTrack.LastFusedTick = Math.Max(packet.LastFusedTick, packet.TimestampTick);
            newTrack.TimestampS = packet.TimestampS;
            newTrack.TimestampTick = packet.TimestampTick;
            TrackerAndFusion.WriteTrack3D(ref tracks[free], in newTrack, in cfg, tick, simTimeS);
            tracks[free].ContributorMask = newTrack.ContributorMask;
            tracks[free].LastFusedTick = newTrack.LastFusedTick;
            receiverState.PacketsFused++;
            receiverState.LastFusedTick = newTrack.LastFusedTick;
            receiverState.LocalContributorMask |= newTrack.ContributorMask;
        }
    }

    private void TryPromoteBearingFromDatalink(
        int receiverSlot,
        in DatalinkTrackPacket packet,
        in Track3D propagated,
        double simTimeS,
        uint tick)
    {
        if (packet.Kind is not (DatalinkKind.Link16 or DatalinkKind.MadlIfdl) ||
            packet.Confidence != TrackConfidence.Nominal ||
            !packet.HasValidRange)
        {
            return;
        }

        BearingTrackPool pool = slotBearingPools![receiverSlot]!;
        ReadOnlySpan<BearingTrack> tracks = pool.AsSpan();
        if (tracks.Length == 0)
        {
            return;
        }

        // Promotion gate 4 is evaluated against the OOSM-propagated state at simTimeS so the
        // angular gate compares like-for-like with a bearing observation updated this tick.
        DatalinkTrackPacket current = packet with
        {
            TimestampS = simTimeS,
            TimestampTick = tick,
            StateTimestampS = simTimeS,
            PositionM = propagated.PositionM,
            VelocityMps = propagated.VelocityMps,
            AccelerationMps2 = propagated.AccelerationMps2,
            Covariance = propagated.Covariance,
            HasValidRange = true,
            HasAcceleration = propagated.HasAcceleration,
        };
        for (int t = 0; t < tracks.Length; t++)
        {
            ref readonly BearingTrack trk = ref tracks[t];
            if (trk.State == TrackLifecycleState.Dropped || trk.Promoted)
            {
                continue;
            }

            if (pool.TryPromoteFromDatalink(t, in current, trk.TrackId, out _))
            {
                break;
            }
        }
    }

    private void EmitDatalinkEsmIntercepts(int senderSlot, DatalinkSpec senderSpec, double simTimeS, uint tick)
    {
        int capacity = Entities.Generations.Length;
        Vec3d senderPos = fusionSlotPositions![senderSlot];
        Quatd senderAtt = fusionSlotOrientations![senderSlot];
        EntityHandle senderHandle = EntityHandle.Create((uint)senderSlot, Entities.Generations[senderSlot]);
        byte senderFaction = slotFaction![senderSlot];
        RfBand band = ClassifyDatalinkBand(senderSpec.CenterFrequencyHz);
        double priS = senderSpec.CadenceS > 0.0 ? senderSpec.CadenceS : 1.0;
        double wavelengthM = RfMath.SpeedOfLightMps / senderSpec.CenterFrequencyHz;
        double txEirpW = senderSpec.Kind == DatalinkKind.Link16 ? 200.0 : 50.0;

        for (int rx = 0; rx < capacity; rx++)
        {
            if (rx == senderSlot || !Entities.Occupied[rx] || pendingDespawn![rx] ||
                !fusionSlotPoseValid![rx] || slotFaction[rx] == senderFaction ||
                slotRwrs![rx] is not { } rwrDef)
            {
                continue;
            }

            if (slotKind![rx] == SimEntityKind.Airframe &&
                (airframeKills![rx] & (SubsystemKills.AirframeDestroyed | SubsystemKills.EwOffline)) != 0)
            {
                continue;
            }

            RfReceiverSpec rwrRx = rwrDef.Receiver;
            if ((rwrRx.Passband & band) == 0)
            {
                continue;
            }

            double tuningHalfBandwidthHz = rwrRx.BandwidthHz * 0.5;
            if (!double.IsFinite(tuningHalfBandwidthHz) || tuningHalfBandwidthHz <= 0.0 ||
                Math.Abs(senderSpec.CenterFrequencyHz - rwrRx.CenterFrequencyHz) > tuningHalfBandwidthHz)
            {
                continue;
            }

            ComputeSensorPose(
                fusionSlotPositions[rx],
                fusionSlotOrientations![rx],
                in slotRwrMounts![rx],
                out Vec3d rxPos,
                out Quatd rwrToWorld);
            if (!DatalinkKernel.IsEsmDetectable(senderSpec, senderPos, senderAtt, rxPos, rfTerrain!))
            {
                continue;
            }

            double dx = senderPos.X - rxPos.X;
            double dy = senderPos.Y - rxPos.Y;
            double dz = senderPos.Z - rxPos.Z;
            double distSq = (dx * dx) + (dy * dy) + (dz * dz);
            if (!(distSq > 0.0) || !double.IsFinite(distSq))
            {
                continue;
            }

            double horiz = Math.Sqrt((dx * dx) + (dy * dy));
            double az = Math.Atan2(dy, dx);
            double el = Math.Atan2(dz, horiz);
            if (rwrDef.Coverage.HasElevationMeasurement &&
                (el < rwrDef.Coverage.MinElevationRad - 1e-12 || el > rwrDef.Coverage.MaxElevationRad + 1e-12))
            {
                continue;
            }

            double invDist = 1.0 / Math.Sqrt(distSq);
            Vec3d toEmitter = new(dx * invDist, dy * invDist, dz * invDist);
            Vec3d rwrBoresight = FrameRotation.Rotate(rwrToWorld, new Vec3d(1.0, 0.0, 0.0));
            double cosAngle = (rwrBoresight.X * toEmitter.X) + (rwrBoresight.Y * toEmitter.Y) + (rwrBoresight.Z * toEmitter.Z);
            RfAntennaPattern rwrAntenna = rwrRx.Antenna;
            double rxGainLin = RfCulling.EvaluateAntennaGainLin(in rwrAntenna, cosAngle);
            double pathGainLin = RfMath.ComputeOneWayPathGainLin(senderPos, rxPos, wavelengthM);
            double rxPowerW = (txEirpW * rxGainLin * pathGainLin) / rwrRx.SystemLossLin;
            if (!double.IsFinite(rxPowerW) || rxPowerW < rwrRx.MinDetectableSignalW)
            {
                continue;
            }

            bool hasEl = rwrDef.Coverage.HasElevationMeasurement;
            double freqSigma = rwrDef.Quality.FrequencySigmaHz > 0.0
                ? rwrDef.Quality.FrequencySigmaHz
                : Math.Max(1.0, senderSpec.CenterFrequencyHz * 1e-6);
            const double EsmAngleSigmaRad = 0.05;
            BearingStrobeObservation obs = new()
            {
                ShipId = (uint)rx + 1u,
                ShipPosM = rxPos,
                ShipVelMps = fusionSlotVelocities![rx],
                AzRad = az,
                ElRad = hasEl ? el : 0.0,
                AzSigmaRad = EsmAngleSigmaRad,
                ElSigmaRad = hasEl ? EsmAngleSigmaRad : 0.0,
                Mask = hasEl ? (MeasurementMask.Azimuth | MeasurementMask.Elevation) : MeasurementMask.Azimuth,
                Domain = SensorDomain.Rwr,
                BandMask = (uint)band,
                FrequencyHz = senderSpec.CenterFrequencyHz,
                FrequencySigmaHz = freqSigma,
                PriS = priS,
                TimestampS = simTimeS,
                TimestampTick = tick,
                SupportsOwnShipPassiveRanging = rwrDef.SupportsOwnShipPassiveRanging,
            };
            slotBearingPools![rx]!.Update(in obs, tick);

            var evt = new CausalEvent
            {
                Tick = Tick,
                Code = EventCode.RwrDetected,
                Reason = ReasonCode.None,
                Subject = EntityHandle.Create((uint)rx, Entities.Generations[rx]),
                Target = senderHandle,
            };
            StagePendingEvent(in evt);
        }
    }

    private static RfBand ClassifyDatalinkBand(double frequencyHz)
    {
        if (frequencyHz >= 12.0e9)
        {
            return RfBand.Ku;
        }

        if (frequencyHz >= 8.0e9)
        {
            return RfBand.X;
        }

        if (frequencyHz >= 2.0e9)
        {
            return RfBand.S;
        }

        if (frequencyHz >= 1.0e9)
        {
            return RfBand.L;
        }

        return RfBand.Vhf;
    }

    internal int BuildCuedDwellRequests(
        int radarSlot,
        Vec3d radarPosM,
        Quatd radarToWorld,
        double simTimeS,
        in ApertureConfig aperture,
        Span<DwellRequest> destination)
    {
        int count = 0;
        if (destination.Length == 0 || slotBearingPools![radarSlot] is not { } pool)
        {
            return 0;
        }

        ReadOnlySpan<BearingTrack> bearing = pool.AsSpan();
        for (int t = 0; t < bearing.Length && count < destination.Length; t++)
        {
            ref readonly BearingTrack trk = ref bearing[t];
            if (trk.State == TrackLifecycleState.Dropped || trk.Promoted)
            {
                continue;
            }

            destination[count++] = CrossDomainCueing.BuildDwellRequest(
                in trk,
                radarPosM,
                radarToWorld,
                in aperture,
                RfRadarMode.Stt,
                priority: 220,
                desiredRateHz: aperture.TerminalSttRateHz,
                target: default);
        }

        if (slotRadars![radarSlot] is { } radar)
        {
            Span<TrackSlot> tracks = GetRadarTrackSpan(radarSlot);
            TrackerConfig cfg = radar.Tracker;
            for (int t = 0; t < tracks.Length && count < destination.Length; t++)
            {
                ref readonly TrackSlot trk = ref tracks[t];
                if (trk.State is not (TrackLifecycleState.Firm or TrackLifecycleState.Coasting) || trk.TrackId == 0)
                {
                    continue;
                }

                Track3D snap = TrackerAndFusion.QueryTrack3D(in trk, in cfg, simTimeS, (uint)Tick);
                if (!snap.Valid)
                {
                    continue;
                }

                destination[count++] = CrossDomainCueing.BuildDwellRequest(
                    in snap,
                    radarPosM,
                    radarToWorld,
                    in aperture,
                    RfRadarMode.Stt,
                    priority: 210,
                    desiredRateHz: aperture.TerminalSttRateHz,
                    target: trk.LastTargetHint);
            }
        }

        return count;
    }

    private static double WrapAnglePiLocal(double rad)
    {
        double wrapped = (rad + Math.PI) % (2.0 * Math.PI);
        if (wrapped < 0.0)
        {
            wrapped += 2.0 * Math.PI;
        }

        return wrapped - Math.PI;
    }

#if SIM_INVARIANTS
    private void CheckFusionInvariants()
    {
        int capacity = Entities.Generations.Length;
        if (slotBearingPools is null || slotDatalinkSpecs is null || slotDatalinkStates is null ||
            slotDatalinkRings is null || slotFusionCueEnabled is null ||
            slotBearingPools.Length != capacity || slotDatalinkRings.Length != capacity)
        {
            throw new InvalidOperationException("Fusion pools are not allocated with the entity capacity.");
        }

        if (fusionTriangulatedTrackCount < 0 || fusionTriangulatedTrackCount > fusionTriangulatedScratch!.Length)
        {
            throw new InvalidOperationException("Triangulated track scratch count is out of range.");
        }

        for (int i = 0; i < capacity; i++)
        {
            ReadOnlySpan<BearingTrack> tracks = slotBearingPools[i]!.AsSpan();
            for (int k = 0; k < tracks.Length; k++)
            {
                ref readonly BearingTrack trk = ref tracks[k];
                if (trk.State == TrackLifecycleState.Dropped)
                {
                    continue;
                }

                if (!Enum.IsDefined(trk.Domain) || !Enum.IsDefined(trk.Confidence) || !Enum.IsDefined(trk.State) ||
                    !double.IsFinite(trk.PsiRad) || !double.IsFinite(trk.ThetaRad) ||
                    !double.IsFinite(trk.PsiDotRadps) || !double.IsFinite(trk.ThetaDotRadps) ||
                    !double.IsFinite(trk.LastUpdateTimeS) || trk.LastUpdateTimeS < 0.0 ||
                    !double.IsFinite(trk.CreatedTimeS) || trk.CreatedTimeS < 0.0 ||
                    !double.IsFinite(trk.DeltaSPerpM) || trk.DeltaSPerpM < 0.0 ||
                    !double.IsFinite(trk.RangeM) || !double.IsFinite(trk.RangeSigmaM) ||
                    !double.IsFinite(trk.ObserverPosM.X) || !double.IsFinite(trk.ObserverPosM.Y) || !double.IsFinite(trk.ObserverPosM.Z) ||
                    !double.IsFinite(trk.ObserverVelMps.X) || !double.IsFinite(trk.ObserverVelMps.Y) || !double.IsFinite(trk.ObserverVelMps.Z))
                {
                    throw new InvalidOperationException("Invalid SoA bearing track state or timestamps.");
                }

                if (!trk.HasValidRange && trk.RangeM != 0.0)
                {
                    throw new InvalidOperationException("Unpromoted bearing track must carry finite zero range.");
                }

                if ((trk.MeasurementMask & MeasurementMask.Range) != 0)
                {
                    throw new InvalidOperationException("Bearing track measurement mask must exclude Range.");
                }

                AssertCovariance4Spd(in trk.Covariance, "BearingTrack");
            }

            DatalinkState ds = slotDatalinkStates[i];
            if (ds.Configured != (slotDatalinkSpecs[i] is not null) ||
                !double.IsFinite(ds.TxAccumulatorS) || ds.TxAccumulatorS < 0.0)
            {
                throw new InvalidOperationException("Invalid per-slot datalink state.");
            }

            ReadOnlySpan<DatalinkTrackPacket> packets = slotDatalinkRings[i]!.Packets;
            for (int p = 0; p < packets.Length; p++)
            {
                ref readonly DatalinkTrackPacket pk = ref packets[p];
                if (!Enum.IsDefined(pk.Kind) || !Enum.IsDefined(pk.SenderRole) || !Enum.IsDefined(pk.Confidence) ||
                    !double.IsFinite(pk.TimestampS) || pk.TimestampS < 0.0 ||
                    !double.IsFinite(pk.QuantizationM) || pk.QuantizationM < 0.0 ||
                    !double.IsFinite(pk.PositionM.X) || !double.IsFinite(pk.PositionM.Y) || !double.IsFinite(pk.PositionM.Z) ||
                    !double.IsFinite(pk.VelocityMps.X) || !double.IsFinite(pk.VelocityMps.Y) || !double.IsFinite(pk.VelocityMps.Z) ||
                    !double.IsFinite(pk.AccelerationMps2.X) || !double.IsFinite(pk.AccelerationMps2.Y) || !double.IsFinite(pk.AccelerationMps2.Z))
                {
                    throw new InvalidOperationException("Invalid pending datalink packet.");
                }

                if (p > 0)
                {
                    DatalinkTrackPacket prev = packets[p - 1];
                    if (DatalinkPacketRing.Compare(in prev, in pk) > 0)
                    {
                        throw new InvalidOperationException("Datalink packet ring is not sorted by (DeliveryTick, SenderId).");
                    }
                }

                AssertCovariance9Spd(in pk.Covariance, "DatalinkTrackPacket");
            }
        }

        for (int t = 0; t < fusionTriangulatedTrackCount; t++)
        {
            ref readonly Track3D trk = ref fusionTriangulatedScratch![t];
            if (!trk.Valid || trk.TrackId == 0 || !Enum.IsDefined(trk.Confidence) || !Enum.IsDefined(trk.State) ||
                !double.IsFinite(trk.TimestampS) || trk.TimestampS < 0.0 ||
                !double.IsFinite(trk.PositionM.X) || !double.IsFinite(trk.PositionM.Y) || !double.IsFinite(trk.PositionM.Z) ||
                !double.IsFinite(trk.VelocityMps.X) || !double.IsFinite(trk.VelocityMps.Y) || !double.IsFinite(trk.VelocityMps.Z))
            {
                throw new InvalidOperationException("Invalid world triangulated track.");
            }

            AssertCovariance9Spd(in trk.Covariance, "Triangulated Track3D");
        }
    }

    private static void AssertCovariance4Spd(in CovMatrix4 p, string name)
    {
        for (int k = 0; k < 16; k++)
        {
            if (!double.IsFinite(p[k]))
            {
                throw new InvalidOperationException("Fusion covariance is non-finite.");
            }
        }

        for (int r = 0; r < 4; r++)
        {
            for (int c = r + 1; c < 4; c++)
            {
                if (Math.Abs(p[(r * 4) + c] - p[(c * 4) + r]) > 1e-9 * (1.0 + Math.Abs(p[(r * 4) + c])))
                {
                    throw new InvalidOperationException("Fusion covariance is not symmetric.");
                }
            }
        }

        for (int r = 0; r < 4; r++)
        {
            double diag = p[(r * 4) + r];
            if (!(diag > 0.0))
            {
                throw new InvalidOperationException("Fusion covariance is not positive definite.");
            }

            for (int c = r + 1; c < 4; c++)
            {
                double scale = Math.Sqrt(p[(r * 4) + r] * p[(c * 4) + c]);
                if (Math.Abs(p[(r * 4) + c]) >= scale)
                {
                    throw new InvalidOperationException("Fusion covariance violates positivity.");
                }
            }
        }

        // Deterministic Cholesky positivity check without heap allocation.
        Span<double> l = stackalloc double[16];
        for (int i = 0; i < 4; i++)
        {
            for (int j = 0; j <= i; j++)
            {
                double sum = p[(i * 4) + j];
                for (int k = 0; k < j; k++)
                {
                    sum -= l[(i * 4) + k] * l[(j * 4) + k];
                }

                if (i == j)
                {
                    if (!(sum > 0.0) || !double.IsFinite(sum))
                    {
                        throw new InvalidOperationException("Fusion covariance is not strictly SPD.");
                    }

                    l[(i * 4) + i] = Math.Sqrt(sum);
                }
                else
                {
                    l[(i * 4) + j] = sum / l[(j * 4) + j];
                }
            }
        }
    }

    private static void AssertCovariance9Spd(in CovMatrix9 p, string name)
    {
        for (int k = 0; k < 81; k++)
        {
            if (!double.IsFinite(p[k]))
            {
                throw new InvalidOperationException("Fusion covariance is non-finite.");
            }
        }

        for (int r = 0; r < 9; r++)
        {
            for (int c = r + 1; c < 9; c++)
            {
                if (Math.Abs(p[(r * 9) + c] - p[(c * 9) + r]) > 1e-8 * (1.0 + Math.Abs(p[(r * 9) + c])))
                {
                    throw new InvalidOperationException("Fusion covariance is not symmetric.");
                }
            }
        }

        Span<double> l = stackalloc double[81];
        for (int i = 0; i < 9; i++)
        {
            for (int j = 0; j <= i; j++)
            {
                double sum = p[(i * 9) + j];
                for (int k = 0; k < j; k++)
                {
                    sum -= l[(i * 9) + k] * l[(j * 9) + k];
                }

                if (i == j)
                {
                    if (!(sum > 0.0) || !double.IsFinite(sum))
                    {
                        throw new InvalidOperationException("Fusion covariance is not strictly SPD.");
                    }

                    l[(i * 9) + i] = Math.Sqrt(sum);
                }
                else
                {
                    l[(i * 9) + j] = sum / l[(j * 9) + j];
                }
            }
        }
    }
#endif
}
