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

    private CloudVolumeField? eoIrCloudField;
    private Vec3d eoIrSunDirectionWorld = new(0.0, 0.0, 1.0);
    private RadiantPrimitive[]? eoIrPrimitiveScratch;
    private ThermalSourceProfile[]? eoIrThermalScratch;
    private OpticalEnvironment?[]? dircmEnvironments;
    private OpticalEnvironment?[]? irEnvironments;
    private CpuIirRasterizer? iirRasterizer;

    private void AllocateEoIrPools(int entityCapacity)
    {
        eoIrPrimitiveScratch = new RadiantPrimitive[(entityCapacity * 5) + 8];
        eoIrThermalScratch = new ThermalSourceProfile[entityCapacity];
        dircmEnvironments = new OpticalEnvironment?[entityCapacity];
        irEnvironments = new OpticalEnvironment?[entityCapacity];
        iirRasterizer = new CpuIirRasterizer();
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
                        profiles[profileCount++] = template with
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
                        double thrust = setup.Definition.EvaluateThrustN(os.FlightTimeS, pressure);
                        if (!(thrust > 0.0))
                        {
                            break;
                        }

                        double speed = Math.Sqrt((os.VelocityMps.X * os.VelocityMps.X) +
                            (os.VelocityMps.Y * os.VelocityMps.Y) + (os.VelocityMps.Z * os.VelocityMps.Z));
                        double mach = air.SpeedOfSoundMps > 1e-9 ? speed / air.SpeedOfSoundMps : 0.0;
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
                            ThrottleLin = 1.0,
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
#endif
}
