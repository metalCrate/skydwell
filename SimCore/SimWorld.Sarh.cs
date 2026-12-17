using System;
using SimCore.Contracts;

namespace SimCore;

public sealed partial class SimWorld
{
    /// <summary>
    /// Collects active chaff clouds for the provisional 3F-2 path-extinction
    /// shim. This is replaced by the 3F-1 unified chaff descriptor/kernel when
    /// the branches merge; only active, positive-intensity chaff entities with
    /// a physical position participate.
    /// </summary>
    private int BuildSarhChaffScratch()
    {
        int count = 0;
        int capacity = Entities.Generations.Length;
        for (int t = 0; t < capacity; t++)
        {
            if (!Entities.Occupied[t] || pendingDespawn![t] || slotKind![t] != SimEntityKind.Ballistic)
            {
                continue;
            }

            BallisticDefinition balDef = ballisticSetups![t]!.Definition;
            BallisticState bs = ballisticStates![t];
            if (balDef.Kind != BallisticKind.Chaff || !bs.Active || bs.Intensity <= 0.0)
            {
                continue;
            }

            sarhChaffScratch![count++] = SarhChaffExtinction.FromBallistic(in bs, balDef);
        }

        return count;
    }

    /// <summary>
    /// Barrier 5 passive SARH update. Pure passive seekers consume only the
    /// published RF emission bus, physical target descriptors (with RCS),
    /// terrain, atmosphere and active chaff clouds. The launcher's TrackSlot is
    /// never read for a pure SARH seeker (RequireContinuousIllumination=true).
    /// A non-continuous seeker with a separately bound launcher may use the
    /// launcher track as a midcourse datalink before terminal SARH lock (or
    /// while outside HandoffRangeM); once terminal lock is established the
    /// missile flies on its own seeker estimate.
    /// </summary>
    private void UpdateSarhOrdnance(int w, SarhSeekerSpec spec, double simTimeS, int chaffCount)
    {
        EntityHandle self = EntityHandle.Create((uint)w, Entities.Generations[w]);
        int rawTargetCount = BuildRadarTargetDescriptors(w, self, sarhTargetScratch!);
        int targetCount = 0;
        for (int t = 0; t < rawTargetCount; t++)
        {
            RfTargetDescriptor descriptor = sarhTargetScratch![t];
            int targetIndex = (int)descriptor.Target.Index;
            if (targetIndex >= 0 && targetIndex < Entities.Generations.Length &&
                slotKind![targetIndex] == SimEntityKind.Ballistic &&
                ballisticSetups![targetIndex]!.Definition.Kind == BallisticKind.Chaff)
            {
                // Resolved chaff false returns are owned by the 3F-1
                // partition/GNN work. In this slice active chaff clouds affect
                // both propagation legs (extinction); they are never also
                // inserted as independent seeker targets.
                continue;
            }

            sarhTargetScratch[targetCount++] = descriptor;
        }

        EntityHandle preferred = default;
        EntityHandle boundOwner = ordnanceTrackOwners![w];
        if (boundOwner != default && Entities.IsAlive(boundOwner) && slotRadars![boundOwner.Index] is not null)
        {
            preferred = boundOwner;
        }

        SarhSeekerState prior = ordnanceSarhStates![w];
        _ = SarhSeekerKernel.EvaluateSarhSeeker(
            rfBusEmissions.AsSpan(0, rfBusCount),
            rfBusModes.AsSpan(0, rfBusCount),
            sarhTargetScratch.AsSpan(0, targetCount),
            rfTerrain!,
            spec,
            in prior,
            ordnanceStates![w].PositionM,
            ordnanceStates[w].VelocityMps,
            ordnanceStates[w].BodyToWorld,
            simTimeS,
            Dt,
            in DefaultFrontEndConfig,
            sarhChaffScratch.AsSpan(0, chaffCount),
            0.0,
            preferred,
            ref random[0],
            out SarhSeekerState next,
            out OrdnanceTrackEstimate seekerEstimate,
            out SarhSeekerDiagnostics diagnostics);

        ordnanceSarhStates![w] = next;
        sarhDiagnosticsScratch![w] = diagnostics;
        OrdnanceTrackEstimate guidanceEstimate = seekerEstimate;

        // Optional midcourse datalink for a non-continuous seeker only. Pure
        // SARH worlds never touch launcher track state here.
        if (!spec.RequireContinuousIllumination && preferred != default && !IsRadarDisabled((int)preferred.Index))
        {
            uint trackId = ordnanceTrackIds![w];
            RadarDefinition? sourceRadar = slotRadars![preferred.Index];
            OrdnanceTrackEstimate datalinkEstimate = default;
            if (sourceRadar is not null && trackId != 0)
            {
                int trackBase = (int)preferred.Index * MaxTracksPerSlot;
                TrackerConfig sourceTracker = sourceRadar.Tracker;
                datalinkEstimate = TrackerAndFusion.QueryOrdnanceTrackEstimate(
                    slotTracks.AsSpan(trackBase, MaxTracksPerSlot),
                    trackId,
                    simTimeS,
                    in sourceTracker);
            }

            bool useDatalink = false;
            if (datalinkEstimate.Valid)
            {
                if (!seekerEstimate.Valid)
                {
                    useDatalink = true;
                }
                else if (spec.HandoffRangeM > 0.0)
                {
                    double dx = datalinkEstimate.PositionM.X - ordnanceStates![w].PositionM.X;
                    double dy = datalinkEstimate.PositionM.Y - ordnanceStates[w].PositionM.Y;
                    double dz = datalinkEstimate.PositionM.Z - ordnanceStates[w].PositionM.Z;
                    double datalinkRangeSq = (dx * dx) + (dy * dy) + (dz * dz);
                    useDatalink = datalinkRangeSq > spec.HandoffRangeM * spec.HandoffRangeM;
                }
            }

            if (useDatalink)
            {
                guidanceEstimate = datalinkEstimate;
            }
        }

        ordnanceTracks![w] = guidanceEstimate;
    }
}
