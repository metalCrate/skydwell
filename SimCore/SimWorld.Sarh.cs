using System;
using SimCore.Contracts;

namespace SimCore;

public sealed partial class SimWorld
{
    /// <summary>
    /// Barrier 5 passive SARH update. Pure passive seekers consume only the
    /// published RF emission bus, physical target descriptors (with RCS and
    /// unified 3F-1 per-target in-cell chaff interference), terrain, atmosphere
    /// and the unified active-chaff cloud span. The launcher's TrackSlot is
    /// never read for a pure SARH seeker (RequireContinuousIllumination=true).
    /// Only a non-continuous seeker explicitly configured with
    /// MidcourseDatalinkEnabled=true and bound to a nonzero launcher track may
    /// use that launcher track as a midcourse datalink before terminal SARH lock
    /// (or while outside HandoffRangeM); once inside the handoff range the
    /// missile flies on its own seeker estimate. A non-continuous missile
    /// without datalink never reads launcher tracker state.
    /// The pure seeker estimate is a range-free <see cref="OrdnanceTrackKind.AngleRateOnly"/>
    /// track built by <see cref="SarhSeekerKernel.BuildEstimate"/> from observed
    /// LOS/rate and Doppler-derived closing speed only. The guidance definition's
    /// nominal closing speed is forwarded so angle-only missiles can emit zero
    /// measured closure and let <see cref="OrdnanceDynamics.StepGuided"/> use it.
    /// </summary>
    private void UpdateSarhOrdnance(int w, SarhSeekerSpec spec, double simTimeS, ReadOnlySpan<ChaffCloudDescriptor> chaffClouds)
    {
        EntityHandle self = EntityHandle.Create((uint)w, Entities.Generations[w]);
        EntityHandle preferred = default;
        EntityHandle boundOwner = ordnanceTrackOwners![w];
        if (boundOwner != default && Entities.IsAlive(boundOwner) && slotRadars![boundOwner.Index] is not null)
        {
            preferred = boundOwner;
        }

        SarhSeekerState prior = ordnanceSarhStates![w];
        RfReceiverSpec seekerRx = spec.Receiver;
        int targetCount = 0;
        Vec3d seekerPosM = ordnanceStates![w].PositionM;
        Vec3d seekerVelMps = ordnanceStates[w].VelocityMps;
        Quatd seekerBodyToWorld = ordnanceStates[w].BodyToWorld;
        OwnShipSensorError seekerError = GetOwnShipSensorError(w);
        OwnShipSensorError.Apply(in seekerError, ref seekerPosM, ref seekerVelMps, ref seekerBodyToWorld);

        // Build the seeker's physical target pool with the unified 3F-1
        // non-chaff/resolved-chaff partition. The cell uses the seeker's own
        // aperture/bandwidth at the missile position while the actual dwell
        // supplies the illumination waveform bandwidth and CPI.
        int illumIndex = SarhSeekerKernel.SelectIllumination(
            rfBusEmissions.AsSpan(0, rfBusCount),
            rfBusModes.AsSpan(0, rfBusCount),
            seekerRx,
            prior.Illuminator,
            preferred,
            spec.FloodIllumination);
        if (illumIndex >= 0)
        {
            RfEmission illumination = rfBusEmissions![illumIndex];
            RfRadarMode dwellMode = rfBusModes![illumIndex];
            // Range/angle/Doppler cell is receiver-local: use the seeker pattern
            // as the cell antenna, not the illuminator's transmit beamwidth.
            RfEmission cellTx = illumination with { Antenna = seekerRx.Antenna };
            ScheduledDwell cellDwell = new()
            {
                Target = default,
                Mode = dwellMode,
                BeamDirectionWorld = illumination.BeamDirection,
                DwellS = illumination.DwellS > 0.0 ? illumination.DwellS : 1e-3,
                AllocatedTrFraction = 1.0,
                EffectiveGainLin = illumination.Antenna.MainlobeGainLin,
            };
            // Bistatic chaff resolution cell: R1+R2 path range around transmitter and receiver,
            // receiver-referenced angle, and bistatic path-rate Doppler for cloud/target velocities.
            double cpiTimeS = Math.Max(1e-6, illumination.DwellS > 0.0 ? illumination.DwellS : 1e-3);
            double effectiveBandwidthHz = Math.Max(seekerRx.BandwidthHz, illumination.BandwidthHz);
            var bistaticCell = new ChaffBistaticCellSpec
            {
                TransmitterPosM = illumination.PositionM,
                TransmitterVelMps = illumination.VelocityMps,
                ReceiverPosM = seekerPosM,
                ReceiverVelMps = seekerVelMps,
                WavelengthM = RfMath.SpeedOfLightMps / illumination.CenterFrequencyHz,
                RangeHalfWidthM = 0.5 * RfMath.SpeedOfLightMps / Math.Max(1.0, effectiveBandwidthHz),
                AngleHalfWidthRad = seekerRx.Antenna.HalfBeamwidthRad,
                DopplerHalfWidthHz = 1.0 / cpiTimeS,
                HasDoppler = seekerRx.Coherence == RfCoherenceMode.CoherentPulseDoppler,
                Band = illumination.Band,
                CoherentIntegrationTimeS = cpiTimeS,
            };
            targetCount = BuildRadarTargetDescriptors(
                w,
                self,
                sarhTargetScratch!,
                seekerPosM,
                in cellTx,
                in seekerRx,
                in cellDwell,
                bistaticCell);
        }

        FrontEndConfig seekerFrontEnd = spec.FrontEnd;
        OrdnanceGuidanceDefinition? guidanceDefinition = ordnanceSetups![w]!.Definition.Guidance;
        double nominalClosingSpeedMps = guidanceDefinition?.NominalClosingSpeedMps ?? 0.0;
        _ = SarhSeekerKernel.EvaluateSarhSeeker(
            rfBusEmissions.AsSpan(0, rfBusCount),
            rfBusModes.AsSpan(0, rfBusCount),
            sarhTargetScratch.AsSpan(0, targetCount),
            rfTerrain!,
            spec,
            in prior,
            seekerPosM,
            seekerVelMps,
            seekerBodyToWorld,
            simTimeS,
            Dt,
            in seekerFrontEnd,
            chaffClouds,
            preferred,
            ref random[0],
            out SarhSeekerState next,
            out OrdnanceTrackEstimate seekerEstimate,
            out SarhSeekerDiagnostics diagnostics,
            nominalClosingSpeedMps);

        ordnanceSarhStates![w] = next;
        sarhDiagnosticsScratch![w] = diagnostics;
        OrdnanceTrackEstimate guidanceEstimate = seekerEstimate;

        // Optional midcourse datalink only when this missile explicitly has the
        // datalink capability and is non-continuous. Pure SARH and datalink-less
        // missiles never touch launcher track state here.
        if (spec.MidcourseDatalinkEnabled && !spec.RequireContinuousIllumination &&
            preferred != default && !IsRadarDisabled((int)preferred.Index))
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

        // An AngleRateOnly seeker track with zero measured closure is legitimate
        // when PN has a positive nominal fallback, and PurePursuit needs no closure.
        // Without either, feeding it to guidance would violate the angle-only PN
        // contract (throw in StepGuided or fail to reach handoff). Withhold just
        // the unusable guidance track so StepGuided coasts with zero steering; the
        // seeker state and diagnostics remain intact and tracking resumes as soon
        // as measured closure becomes positive again.
        if (guidanceEstimate.Valid && guidanceEstimate.Kind == OrdnanceTrackKind.AngleRateOnly &&
            !OrdnanceDynamics.AngleRateTrackHasUsablePnClosure(in guidanceEstimate, guidanceDefinition))
        {
            guidanceEstimate = default;
        }

        ordnanceTracks![w] = guidanceEstimate;
    }
}
