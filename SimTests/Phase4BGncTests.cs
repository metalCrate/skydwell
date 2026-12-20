using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class Phase4BGncTests
{
    private const double Dt = 1.0 / 120.0;
    private static readonly string[] PackFiles = ["air.simdef", "ord.simdef"];

    [Fact]
    public void LegacyNavigationSuitesMapToNavSensorBitsAndDefaultDigitalStateIsUnchanged()
    {
        (string suite, NavSensorMask expected)[] cases =
        [
            ("none", NavSensorMask.RollRateDamper),
            ("vertical_gyro", NavSensorMask.VerticalReference),
            ("ins", NavSensorMask.ImuIns | NavSensorMask.VerticalReference),
            ("ins_gnss", NavSensorMask.ImuIns | NavSensorMask.VerticalReference | NavSensorMask.Gnss),
        ];
        foreach ((string suite, NavSensorMask expected) in cases)
        {
            Assert.Equal(expected, NavSensorMapping.FromLegacy(ParseSuite(suite)));
            SimDefSet assets = LoadAssets($"  navigation_suite: {suite}");
            OrdnanceGuidanceDefinition guidance = assets.Ordnances["ord.simdef"].Guidance!;
            Assert.Equal(expected, guidance.InstalledNavSensors);
            Assert.Equal(GuidanceComputerKind.DigitalHybridGnc, guidance.GuidanceComputerKind);
            Assert.Equal(ClosingSpeedSource.None, guidance.ClosingSpeedSource);
        }

        Assert.Equal(NavSensorMask.RollRateDamper, NavSensorMapping.FromLegacy(OrdnanceNavigationSuite.None));
        Assert.Equal(
            NavSensorMask.ImuIns | NavSensorMask.VerticalReference | NavSensorMask.Gnss,
            NavSensorMapping.LegacyDefault);
        Assert.Equal(
            NavSensorMask.RollRateDamper | NavSensorMask.RateGyro3Axis | NavSensorMask.VerticalReference |
            NavSensorMask.ImuIns | NavSensorMask.Gnss | NavSensorMask.BaroAltimeter | NavSensorMask.RadarAltimeter,
            NavSensorMapping.DefinedMask);
    }

    [Fact]
    public void GuidanceComputerClosingSourceAndExplicitNavSensorsRoundTripThroughSection23()
    {
        byte[] legacy = ConfigBaker.Bake(BuildYaml(""));
        Assert.Equal(-1, FindSectionPayloadOffset(legacy, 23));

        string extras = """
              guidance_computer: analog_rate_loop
              closing_speed_source: nominal_constant
              nav_sensors: [roll_rate_damper, rate_gyro_3axis, vertical_reference, baro_altimeter]
            """;
        byte[] analogPack = ConfigBaker.Bake(BuildYaml(extras));
        int payloadOffset = FindSectionPayloadOffset(analogPack, 23);
        Assert.True(payloadOffset > 0);
        Assert.Equal((ushort)NavSensorMask.RollRateDamper | (ushort)NavSensorMask.RateGyro3Axis |
            (ushort)NavSensorMask.VerticalReference | (ushort)NavSensorMask.BaroAltimeter,
            BinaryPrimitives.ReadUInt16LittleEndian(analogPack.AsSpan(payloadOffset, 2)));
        Assert.Equal((byte)GuidanceComputerKind.AnalogRateLoop, analogPack[payloadOffset + 2]);
        Assert.Equal((byte)ClosingSpeedSource.NominalConstant, analogPack[payloadOffset + 3]);
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(analogPack.AsSpan(payloadOffset + 4, 2)));

        SimDefSet assets = LoadAssets(extras);
        OrdnanceGuidanceDefinition guidance = assets.Ordnances["ord.simdef"].Guidance!;
        Assert.Equal(GuidanceComputerKind.AnalogRateLoop, guidance.GuidanceComputerKind);
        Assert.Equal(ClosingSpeedSource.NominalConstant, guidance.ClosingSpeedSource);
        Assert.Equal(
            NavSensorMask.RollRateDamper | NavSensorMask.RateGyro3Axis | NavSensorMask.VerticalReference |
            NavSensorMask.BaroAltimeter,
            guidance.InstalledNavSensors);

        // Analog without explicit nav_sensors defaults to passive rollerons only (no gravity comp).
        SimDefSet analogDefault = LoadAssets("  guidance_computer: analog_rate_loop\n  closing_speed_source: nominal_constant");
        OrdnanceGuidanceDefinition analogGuidance = analogDefault.Ordnances["ord.simdef"].Guidance!;
        Assert.Equal(NavSensorMask.RollRateDamper, analogGuidance.InstalledNavSensors);

        // [] is an explicit "none" installation, distinct from omitting the key.
        SimDefSet explicitNone = LoadAssets("  nav_sensors: []");
        Assert.Equal(NavSensorMask.None, explicitNone.Ordnances["ord.simdef"].Guidance!.InstalledNavSensors);
        string allFlags = """
              nav_sensors: [none]
            """;
        Assert.Equal(NavSensorMask.None, LoadAssets(allFlags).Ordnances["ord.simdef"].Guidance!.InstalledNavSensors);

        // Unknown names and invalid combinations are rejected at bake time.
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildYaml("  nav_sensors: [warp_drive]")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildYaml("  nav_sensors: [none, gnss]")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildYaml("  guidance_computer: analog")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildYaml("  closing_speed_source: gps")));
        // Explicitly repeating the legacy default bits does not emit section 23 and keeps pack bytes identical.
        string explicitLegacy = """
              nav_sensors: [imu_ins, vertical_reference, gnss]
            """;
        Assert.Equal(legacy, ConfigBaker.Bake(BuildYaml(explicitLegacy)));
    }

    [Fact]
    public void GuidanceConstructorRejectsUndefinedSensorBitsAndAcceptsAnalogDefaults()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MakeGuidance(
            GuidanceComputerKind.AnalogRateLoop,
            (NavSensorMask)(1 << 7),
            ClosingSpeedSource.None));
        Assert.Throws<ArgumentOutOfRangeException>(() => MakeGuidance(
            GuidanceComputerKind.DigitalHybridGnc,
            NavSensorMask.None,
            (ClosingSpeedSource)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => MakeGuidance(
            (GuidanceComputerKind)7,
            null,
            ClosingSpeedSource.None));

        OrdnanceGuidanceDefinition digital = MakeGuidance(GuidanceComputerKind.DigitalHybridGnc, null, ClosingSpeedSource.None);
        Assert.Equal(NavSensorMapping.LegacyDefault, digital.InstalledNavSensors);
        OrdnanceGuidanceDefinition analog = MakeGuidance(GuidanceComputerKind.AnalogRateLoop, null, ClosingSpeedSource.NominalConstant);
        Assert.Equal(NavSensorMask.RollRateDamper, analog.InstalledNavSensors);
        Assert.Equal(ClosingSpeedSource.NominalConstant, analog.ClosingSpeedSource);
    }

    [Fact]
    public void AnalogLoopFiltersLosRateAndGravityCompIsGatedStrictlyOnActiveVerticalReference()
    {
        SimDefSet assets = LoadAssets("""
              guidance_computer: analog_rate_loop
              closing_speed_source: nominal_constant
              nominal_closing_speed_mps: 500.0
              nav_sensors: [roll_rate_damper, vertical_reference]
            """, terminalHz: 0.0);
        OrdnanceGuidanceDefinition guidance = assets.Ordnances["ord.simdef"].Guidance!;
        Assert.Equal(GuidanceComputerKind.AnalogRateLoop, guidance.GuidanceComputerKind);
        var initial = new OrdnanceState(new Vec3d(0, 0, 5000), new Vec3d(500, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0);
        SimWorld withVertical = SimWorld.CreateOrdnance(Dt, 77, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        SimWorld withoutVertical = SimWorld.CreateOrdnance(Dt, 77, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        withoutVertical.SetOrdnanceNavJammedMask(NavSensorMask.VerticalReference);
        // Two controls replayed from the same initial state and track sequence: neverJammed keeps
        // gravity compensation active throughout, while stillJammed repeats the one-tick jam below
        // and is never released. Both are compared against withVertical after its unjam.
        SimWorld neverJammed = SimWorld.CreateOrdnance(Dt, 77, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        SimWorld stillJammed = SimWorld.CreateOrdnance(Dt, 77, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        Assert.Equal(NavSensorMask.RollRateDamper | NavSensorMask.VerticalReference, withVertical.OrdnanceGuidanceState.ActiveNavSensors);
        Assert.Equal(NavSensorMask.RollRateDamper, withoutVertical.OrdnanceGuidanceState.ActiveNavSensors);
        Assert.Equal((ushort)NavSensorMask.VerticalReference, withoutVertical.OrdnanceGuidanceState.JammedMask);

        Vec3d firstRate = new(0.0, 0.02, 0.0);
        Vec3d secondRate = new(0.0, 0.06, 0.0);
        var track = OrdnanceTrackEstimate.FromAngleRate(new Vec3d(0.96, 0.0, 0.28), firstRate, 0.0, ClosingSpeedSource.NominalConstant);
        for (int i = 0; i < 24; i++)
        {
            Vec3d rate = i < 12 ? firstRate : secondRate;
            track = track with { LosRateRadpsWorld = rate };
            withVertical.SetOrdnanceTrack(track);
            withoutVertical.SetOrdnanceTrack(track);
            neverJammed.SetOrdnanceTrack(track);
            stillJammed.SetOrdnanceTrack(track);
            SimWorld.AdvanceSteps(ref withVertical, default, 1, Dt);
            SimWorld.AdvanceSteps(ref withoutVertical, default, 1, Dt);
            SimWorld.AdvanceSteps(ref neverJammed, default, 1, Dt);
            SimWorld.AdvanceSteps(ref stillJammed, default, 1, Dt);
            if (i == 0)
            {
                OrdnanceGuidanceState g = withVertical.OrdnanceGuidanceState;
                Assert.True(g.AnalogLosRateFilterInitialized);
                Assert.Equal(firstRate, g.AnalogFilteredLosRateWorld);
            }

            if (i == 11)
            {
                // Before the rate step the lag filter has settled on the first rate.
                Assert.Equal(firstRate.Y, withVertical.OrdnanceGuidanceState.AnalogFilteredLosRateWorld.Y, 10);
            }

            if (i == 12)
            {
                double filtered = withVertical.OrdnanceGuidanceState.AnalogFilteredLosRateWorld.Y;
                Assert.True(filtered > firstRate.Y && filtered < secondRate.Y,
                    $"Analog lag filter should interpolate toward the new LOS rate, got {filtered}.");
            }
        }

        // Gravity compensation adds +g to the vertical command only while VerticalReference is active.
        double zWith = withVertical.OrdnanceState.VelocityMps.Z;
        double zWithout = withoutVertical.OrdnanceState.VelocityMps.Z;
        Assert.True(zWith > zWithout + 0.05, $"Vertical reference should add gravity compensation: {zWith} vs {zWithout}.");
        Assert.Equal(NavSensorMask.RollRateDamper, withoutVertical.OrdnanceGuidanceState.ActiveNavSensors);
        Assert.Equal(NavSensorMask.RollRateDamper | NavSensorMask.VerticalReference, withVertical.OrdnanceGuidanceState.ActiveNavSensors);

        // Unjamming restores active bits immediately and gravity compensation resumes. The
        // absolute vertical velocity is dominated by the PN turn: even the never-jammed baseline
        // keeps accelerating downward (~0.2 m/s per tick here), so zAfterRelease is expected to be
        // below zAfterJam and zBefore. Recovery is therefore asserted against the never-jammed
        // twin at the same ticks, plus the still-jammed counterfactual that keeps diverging.
        double zBefore = withVertical.OrdnanceState.VelocityMps.Z;
        Assert.Equal(zBefore, neverJammed.OrdnanceState.VelocityMps.Z);
        Assert.Equal(zBefore, stillJammed.OrdnanceState.VelocityMps.Z);

        // Jam the vertical reference for exactly one tick: withVertical and stillJammed both lose
        // gravity compensation, while neverJammed keeps it. The jammed guidance command/fin leave
        // the baseline and the vertical velocity response differs materially from the twin.
        withVertical.SetOrdnanceNavJammedMask(NavSensorMask.VerticalReference);
        stillJammed.SetOrdnanceNavJammedMask(NavSensorMask.VerticalReference);
        SimWorld.AdvanceSteps(ref withVertical, default, 1, Dt);
        SimWorld.AdvanceSteps(ref stillJammed, default, 1, Dt);
        SimWorld.AdvanceSteps(ref neverJammed, default, 1, Dt);
        double zAfterJam = withVertical.OrdnanceState.VelocityMps.Z;
        double zStillJammedAfterJamTick = stillJammed.OrdnanceState.VelocityMps.Z;
        double zTwinAfterJamTick = neverJammed.OrdnanceState.VelocityMps.Z;
        Assert.Equal(zAfterJam, zStillJammedAfterJamTick);
        double jamOffset = zAfterJam - zTwinAfterJamTick;
        double jamTickDelta = zAfterJam - zBefore;
        double baselineJamTickDelta = zTwinAfterJamTick - zBefore;
        double jamCommandOffset = withVertical.OrdnanceGuidanceState.CmdRatePitchRadps -
            neverJammed.OrdnanceGuidanceState.CmdRatePitchRadps;
        double jamFinOffset = withVertical.OrdnanceGuidanceState.FinPitchRad -
            neverJammed.OrdnanceGuidanceState.FinPitchRad;
        Assert.True(jamCommandOffset > 0.1,
            $"Jamming the vertical reference should remove the gravity-compensation bias from the pitch command; offset={jamCommandOffset} rad/s.");
        Assert.True(jamFinOffset > 0.005,
            $"Jammed and never-jammed fin deflections should differ; offset={jamFinOffset} rad.");
        Assert.True(jamOffset > 0.005,
            $"The jammed tick should measurably perturb vertical velocity versus the never-jammed twin; offset={jamOffset} m/s.");
        Assert.True(Math.Abs(jamTickDelta - baselineJamTickDelta) > 0.005,
            $"Jammed per-tick vertical velocity change should differ from the baseline increment; jam={jamTickDelta}, baseline={baselineJamTickDelta}.");

        // Unjam and advance one tick. Active bits return immediately and the gravity-compensated
        // response rejoins the never-jammed baseline: the pitch command and fin deflection return
        // to within ~1e-3 of the twin, the per-tick vertical velocity change returns to the
        // baseline increment, and the velocity offset shrinks toward zero.
        withVertical.SetOrdnanceNavJammedMask(NavSensorMask.None);
        Assert.Equal(NavSensorMask.RollRateDamper | NavSensorMask.VerticalReference, withVertical.OrdnanceGuidanceState.ActiveNavSensors);
        SimWorld.AdvanceSteps(ref withVertical, default, 1, Dt);
        SimWorld.AdvanceSteps(ref neverJammed, default, 1, Dt);
        SimWorld.AdvanceSteps(ref stillJammed, default, 1, Dt);
        double zAfterRelease = withVertical.OrdnanceState.VelocityMps.Z;
        double zTwinAfterRelease = neverJammed.OrdnanceState.VelocityMps.Z;
        double zStillJammedAfterRelease = stillJammed.OrdnanceState.VelocityMps.Z;
        double releaseOffset = zAfterRelease - zTwinAfterRelease;
        double stillJammedOffset = zStillJammedAfterRelease - zTwinAfterRelease;
        double releaseTickDelta = zAfterRelease - zAfterJam;
        double baselineReleaseTickDelta = zTwinAfterRelease - zTwinAfterJamTick;
        double releaseCommandOffset = withVertical.OrdnanceGuidanceState.CmdRatePitchRadps -
            neverJammed.OrdnanceGuidanceState.CmdRatePitchRadps;
        double releaseFinOffset = withVertical.OrdnanceGuidanceState.FinPitchRad -
            neverJammed.OrdnanceGuidanceState.FinPitchRad;
        Assert.True(zAfterRelease < zAfterJam && zAfterJam < zBefore,
            $"The PN turn should continue driving z downward across the jam/release ticks (not a literal bend back above zBefore); before={zBefore}, afterJam={zAfterJam}, afterRelease={zAfterRelease}.");
        Assert.True(Math.Abs(releaseCommandOffset) < Math.Abs(jamCommandOffset) / 50.0,
            $"After release the pitch command should return to the never-jammed baseline; offset={releaseCommandOffset} rad/s versus jam offset {jamCommandOffset} rad/s.");
        Assert.True(Math.Abs(releaseFinOffset) < Math.Abs(jamFinOffset) / 5.0,
            $"After release the fin deflection should return to the never-jammed baseline; offset={releaseFinOffset} rad versus jam offset {jamFinOffset} rad.");
        Assert.True(Math.Abs(releaseTickDelta - baselineReleaseTickDelta) < Math.Abs(jamTickDelta - baselineJamTickDelta) / 4.0,
            $"After release the per-tick vertical velocity change should rejoin the baseline increment; release delta={releaseTickDelta}, baseline increment={baselineReleaseTickDelta}, jam deviation={jamTickDelta - baselineJamTickDelta}.");
        Assert.True(Math.Abs(releaseOffset) < Math.Abs(jamOffset),
            $"The released trajectory should move closer to the never-jammed velocity than the jammed tick; release offset={releaseOffset}, jam offset={jamOffset}.");
        Assert.True(Math.Abs(stillJammedOffset) > Math.Abs(jamOffset),
            $"Staying jammed should diverge further from the never-jammed twin; offset at jam tick={jamOffset}, after another tick={stillJammedOffset}.");
        Assert.True(Math.Abs(stillJammedOffset) > Math.Abs(releaseOffset) * 1.5,
            $"Releasing the jam should stay much closer to baseline than staying jammed; released offset={releaseOffset}, still-jammed offset={stillJammedOffset}.");

        // Four further ticks: the released velocity offset shrinks monotonically toward the
        // never-jammed baseline (the PN-driven downward trend is shared), while the still-jammed
        // counterfactual keeps moving away.
        double previousOffsetMagnitude = Math.Abs(releaseOffset);
        for (int post = 1; post <= 4; post++)
        {
            SimWorld.AdvanceSteps(ref withVertical, default, 1, Dt);
            SimWorld.AdvanceSteps(ref neverJammed, default, 1, Dt);
            SimWorld.AdvanceSteps(ref stillJammed, default, 1, Dt);
            double offset = withVertical.OrdnanceState.VelocityMps.Z - neverJammed.OrdnanceState.VelocityMps.Z;
            double offsetMagnitude = Math.Abs(offset);
            Assert.True(offsetMagnitude < previousOffsetMagnitude,
                $"Post-release tick {post}: velocity offset from the never-jammed twin should keep shrinking; previous={previousOffsetMagnitude}, current={offsetMagnitude} m/s.");
            Assert.True(offsetMagnitude < Math.Abs(jamOffset),
                $"Post-release tick {post}: velocity offset should stay below the jam-tick offset; offset={offsetMagnitude}, jamOffset={Math.Abs(jamOffset)} m/s.");
            previousOffsetMagnitude = offsetMagnitude;
        }

        double recoveredOffset = withVertical.OrdnanceState.VelocityMps.Z - neverJammed.OrdnanceState.VelocityMps.Z;
        double stillJammedPostOffset = stillJammed.OrdnanceState.VelocityMps.Z - neverJammed.OrdnanceState.VelocityMps.Z;
        Assert.True(Math.Abs(recoveredOffset) < 0.0005,
            $"Four ticks after release the vertical velocity should be back within 0.5 mm/s of the never-jammed baseline; offset={recoveredOffset} m/s.");
        Assert.True(Math.Abs(recoveredOffset) < Math.Abs(jamOffset) / 10.0,
            $"Four ticks after release the residual offset should be less than a tenth of the jam-tick deviation; residual={recoveredOffset}, jamOffset={jamOffset} m/s.");
        Assert.True(Math.Abs(stillJammedPostOffset) > Math.Abs(recoveredOffset) * 20.0,
            $"The still-jammed counterfactual should remain far below the never-jammed baseline; still-jammed offset={stillJammedPostOffset}, released offset={recoveredOffset} m/s.");
        Assert.Equal(NavSensorMask.RollRateDamper | NavSensorMask.VerticalReference, withVertical.OrdnanceGuidanceState.ActiveNavSensors);

        // Isolate the tick-level gravity compensation with two fresh worlds: identical
        // initial state and track, one with the vertical reference installed and one jammed.
        SimWorld freshRef = SimWorld.CreateOrdnance(Dt, 77, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        SimWorld freshJam = SimWorld.CreateOrdnance(Dt, 77, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        freshJam.SetOrdnanceNavJammedMask(NavSensorMask.VerticalReference);
        freshRef.SetOrdnanceTrack(track);
        freshJam.SetOrdnanceTrack(track);
        SimWorld.AdvanceSteps(ref freshRef, default, 24, Dt);
        SimWorld.AdvanceSteps(ref freshJam, default, 24, Dt);
        double gravityDelta = freshRef.OrdnanceState.VelocityMps.Z - freshJam.OrdnanceState.VelocityMps.Z;
        Assert.True(gravityDelta > 0.05,
            $"Expected one tick of gravity compensation (~g*dt=0.0817 m/s) with an active vertical reference, got {gravityDelta} m/s.");
        Assert.True(double.IsFinite(zAfterJam) && double.IsFinite(zAfterRelease) && double.IsFinite(recoveredOffset));
        Assert.True(withVertical.OrdnanceGuidanceState.AnalogLosRateFilterInitialized);
        Assert.Throws<ArgumentOutOfRangeException>(() => withVertical.SetOrdnanceNavJammedMask((NavSensorMask)(1 << 9)));
    }

    [Fact]
    public void DigitalHybridLoopKeepsLegacyFilterAndNavDefaults()
    {
        SimDefSet assets = LoadAssets("", terminalHz: 0.0);
        var initial = new OrdnanceState(new Vec3d(0, 0, 5000), new Vec3d(500, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0);
        SimWorld world = SimWorld.CreateOrdnance(Dt, 9, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        world.SetOrdnanceTrack(OrdnanceTrackEstimate.FromAngleRate(new Vec3d(0.96, 0, 0.28), new Vec3d(0, 0.02, 0), 350.0));
        SimWorld.AdvanceSteps(ref world, default, 5, Dt);
        Assert.Equal(NavSensorMapping.LegacyDefault, world.OrdnanceGuidanceState.ActiveNavSensors);
        Assert.Equal((ushort)0, world.OrdnanceGuidanceState.JammedMask);
        Assert.False(world.OrdnanceGuidanceState.AnalogLosRateFilterInitialized);
        Assert.Equal(default, world.OrdnanceGuidanceState.AnalogFilteredLosRateWorld);
        world.SetOrdnanceNavJammedMask(NavSensorMask.VerticalReference);
        Assert.Equal(NavSensorMask.ImuIns | NavSensorMask.Gnss, world.OrdnanceGuidanceState.ActiveNavSensors);
        world.SetOrdnanceNavJammedMask(NavSensorMask.None);
        Assert.Equal(NavSensorMapping.LegacyDefault, world.OrdnanceGuidanceState.ActiveNavSensors);
    }

    [Fact]
    public void AnalogRateLoopRejectsMultiSensorMountsAndDatalinkFusion()
    {
        SimDefSet assets = LoadAssets("""
              guidance_computer: analog_rate_loop
              nominal_closing_speed_mps: 500.0
            """);
        OrdnanceDefinition definition = assets.Ordnances["ord.simdef"];
        Assert.Equal(GuidanceComputerKind.AnalogRateLoop, definition.Guidance!.GuidanceComputerKind);
        var mount = new SensorMountSpec
        {
            Kind = SensorMountKind.Radar,
            AssetPath = "radar.simdef",
            OffsetBodyM = default,
            MountToBody = new Quatd(0, 0, 0, 1),
        };
        ArgumentException error = Assert.Throws<ArgumentException>(() => definition.WithSensorMounts([mount]));
        Assert.Contains("single inline seeker", error.Message, StringComparison.OrdinalIgnoreCase);

        // The datalink/fusion branch is distinct from the sensor-mount branch: an analog rate loop also
        // rejects a SARH seeker that enables midcourse datalink, even with no sensor mounts installed.
        static SarhSeekerSpec MakeSarh(bool midcourseDatalink) => new(
            new RfReceiverSpec
            {
                Role = RfReceiverRole.OneWayIntercept,
                Passband = RfBand.X,
                Coherence = RfCoherenceMode.CoherentPulseDoppler,
                AngleTracker = RfAngleTrackerKind.Monopulse,
                Steering = RfSteeringKind.Msa,
                Polarization = RfPolarization.Horizontal,
                EccmFlags = RfEccmCapabilities.None,
                CenterFrequencyHz = 10.0e9,
                BandwidthHz = 2.0e6,
                NoiseFigureLin = 3.0,
                MinDetectableSignalW = 1.0e-16,
                SystemLossLin = 2.0,
                Antenna = new RfAntennaPattern { MainlobeGainLin = 80.0, SidelobeGainLin = 0.3, HalfBeamwidthRad = 0.25 },
            },
            0.5,
            80.0,
            50.0,
            1.0,
            2.0,
            requireContinuousIllumination: false,
            requireRearReference: false,
            midcourseDatalinkEnabled: midcourseDatalink,
            handoffRangeM: 30000.0,
            rearReferenceAntenna: default);

        ArgumentException datalinkError = Assert.Throws<ArgumentException>(() => definition.WithSarhSeeker(MakeSarh(midcourseDatalink: true)));
        Assert.Contains("midcourse datalink", datalinkError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(definition.SarhSeeker);

        // An inline SARH seeker without midcourse datalink remains a valid single-channel analog fit.
        OrdnanceDefinition inlineSarh = definition.WithSarhSeeker(MakeSarh(midcourseDatalink: false));
        Assert.NotNull(inlineSarh.SarhSeeker);
        Assert.False(inlineSarh.SarhSeeker!.MidcourseDatalinkEnabled);

        // The same datalink-enabled SARH seeker is accepted by the digital hybrid computer; the
        // rejection is analog-loop-specific rather than a malformed seeker fixture.
        SimDefSet digitalAssets = LoadAssets("");
        OrdnanceDefinition digital = digitalAssets.Ordnances["ord.simdef"];
        Assert.Equal(GuidanceComputerKind.DigitalHybridGnc, digital.Guidance!.GuidanceComputerKind);
        Assert.Null(digital.SarhSeeker);
        OrdnanceDefinition digitalSarh = digital.WithSarhSeeker(MakeSarh(midcourseDatalink: true));
        Assert.NotNull(digitalSarh.SarhSeeker);
        Assert.True(digitalSarh.SarhSeeker!.MidcourseDatalinkEnabled);
    }

    [Fact]
    public void ClosingSpeedSourceSelectsNominalOrMeasuredClosureByProvenance()
    {
        SimDefSet analogAssets = LoadAssets("""
              guidance_computer: analog_rate_loop
              closing_speed_source: nominal_constant
              nominal_closing_speed_mps: 500.0
            """, terminalHz: 0.0);
        var initial = new OrdnanceState(new Vec3d(0, 0, 5000), new Vec3d(500, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0);
        SimWorld world = SimWorld.CreateOrdnance(Dt, 5, 4, 8, analogAssets, "ord.simdef", "air.simdef", in initial);
        var unit = new Vec3d(0.96, 0, 0.28);
        var rate = new Vec3d(0, 0.02, 0);
        // Passive IR emits zero Doppler closure and NominalConstant provenance; nominal speed is used.
        OrdnanceTrackEstimate nominal = OrdnanceTrackEstimate.FromAngleRate(unit, rate, 0.0, ClosingSpeedSource.NominalConstant);
        Assert.Equal(ClosingSpeedSource.NominalConstant, nominal.ClosingSpeedSource);
        world.SetOrdnanceTrack(nominal);
        SimWorld.AdvanceSteps(ref world, default, 2, Dt);
        Assert.True(world.OrdnanceGuidanceState.GuidanceInitialized);
        Assert.True(world.OrdnanceGuidanceState.HobsLatched,
            "A 500 m/s effective closure must clear the PN handoff closure gate.");

        // MeasuredDoppler with zero measured closure still falls back to the nominal speed.
        world.SetOrdnanceTrack(OrdnanceTrackEstimate.FromAngleRate(unit, rate, 0.0, ClosingSpeedSource.MeasuredDoppler));
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        Assert.Equal(ClosingSpeedSource.MeasuredDoppler, world.OrdnanceTrack.ClosingSpeedSource);
        Assert.True(world.OrdnanceGuidanceState.CmdRatePitchRadps > 0.0,
            "MeasuredDoppler with zero measured closure should fall back to the 500 m/s nominal PN command.");
        // None is the legacy default provenance and uses measured closure with nominal fallback.
        world.SetOrdnanceTrack(OrdnanceTrackEstimate.FromAngleRate(unit, rate, 350.0));
        Assert.Equal(ClosingSpeedSource.None, world.OrdnanceTrack.ClosingSpeedSource);
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        Assert.True(world.OrdnanceGuidanceState.CmdRatePitchRadps > 0.0,
            "Legacy None provenance with 350 m/s measured closure should still produce a PN pitch command.");

        // NominalConstant ignores a positive measured value: with nominal = 0 the track is unusable for PN.
        SimDefSet zeroNominal = LoadAssets("""
              guidance_computer: analog_rate_loop
              closing_speed_source: nominal_constant
              nominal_closing_speed_mps: 0.0
            """, terminalHz: 0.0);
        SimWorld zeroWorld = SimWorld.CreateOrdnance(Dt, 5, 4, 8, zeroNominal, "ord.simdef", "air.simdef", in initial);
        Assert.Throws<ArgumentOutOfRangeException>(() => zeroWorld.SetOrdnanceTrack(
            OrdnanceTrackEstimate.FromAngleRate(unit, rate, 350.0, ClosingSpeedSource.NominalConstant)));
        // Measured closure is accepted with zero nominal when provenance is MeasuredDoppler.
        zeroWorld.SetOrdnanceTrack(OrdnanceTrackEstimate.FromAngleRate(unit, rate, 350.0, ClosingSpeedSource.MeasuredDoppler));
        SimWorld.AdvanceSteps(ref zeroWorld, default, 1, Dt);
        Assert.True(zeroWorld.OrdnanceGuidanceState.GuidanceInitialized);
        Assert.Equal(ClosingSpeedSource.MeasuredDoppler, zeroWorld.OrdnanceTrack.ClosingSpeedSource);
        Assert.Equal(350.0, zeroWorld.OrdnanceTrack.ClosingSpeedMps);
        // With no positive nominal fallback the effective closure is the measured 350 m/s, which
        // is below the PN handoff closure gate at this speed: guidance stays in the pre-handoff
        // acquisition turn (cmd = -AoaKp * thetaObs with AoaKp = 5) instead of running PN.
        double thetaObs = Math.Acos(unit.X);
        Assert.False(zeroWorld.OrdnanceGuidanceState.HobsLatched,
            "Measured 350 m/s closure must not latch PN handoff at ~500 m/s speed.");
        Assert.Equal(-5.0 * thetaObs, zeroWorld.OrdnanceGuidanceState.CmdRatePitchRadps, 9);
        Assert.True(zeroWorld.OrdnanceGuidanceState.FinPitchRad < 0.0);
        Assert.True(zeroWorld.OrdnanceState.VelocityMps.Z < initial.VelocityMps.Z - 0.1,
            "The accepted measured-closure track must produce a real vertical velocity change, not a rejected/no-op guidance tick.");
        Assert.Throws<ArgumentOutOfRangeException>(() => zeroWorld.SetOrdnanceTrack(
            OrdnanceTrackEstimate.FromAngleRate(unit, rate, 0.0, ClosingSpeedSource.MeasuredDoppler)));
        Assert.Throws<ArgumentOutOfRangeException>(() => zeroWorld.SetOrdnanceTrack(
            OrdnanceTrackEstimate.FromAngleRate(unit, rate, 0.0, ClosingSpeedSource.InsOrOpticalExpansion)));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrdnanceTrackEstimate.FromAngleRate(unit, rate, 0.0, (ClosingSpeedSource)77));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.SetOrdnanceTrack(
            nominal with { ClosingSpeedSource = (ClosingSpeedSource)77 }));

        OrdnanceTrackEstimate reserved = OrdnanceTrackEstimate.FromAngleRate(unit, rate, 0.0, ClosingSpeedSource.InsOrOpticalExpansion);
        world.SetOrdnanceTrack(reserved);
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        Assert.True(world.OrdnanceGuidanceState.CmdRatePitchRadps > 0.0,
            "Reserved InsOrOpticalExpansion provenance with zero measured closure should use the 500 m/s nominal fallback.");

        // --- Fresh cold-start comparison: identical physical track, different closure provenance. ---
        // Both worlds start from the same initial state and receive the same LOS direction/rate;
        // only the closing speed source differs. NominalConstant selects the configured 500 m/s
        // (ignoring measured 350), while MeasuredDoppler selects the measured 350 m/s.
        SimWorld nominalCold = SimWorld.CreateOrdnance(Dt, 5, 4, 8, analogAssets, "ord.simdef", "air.simdef", in initial);
        SimWorld measuredCold = SimWorld.CreateOrdnance(Dt, 5, 4, 8, analogAssets, "ord.simdef", "air.simdef", in initial);
        nominalCold.SetOrdnanceTrack(OrdnanceTrackEstimate.FromAngleRate(unit, rate, 350.0, ClosingSpeedSource.NominalConstant));
        measuredCold.SetOrdnanceTrack(OrdnanceTrackEstimate.FromAngleRate(unit, rate, 350.0, ClosingSpeedSource.MeasuredDoppler));
        SimWorld.AdvanceSteps(ref nominalCold, default, 1, Dt);
        SimWorld.AdvanceSteps(ref measuredCold, default, 1, Dt);
        OrdnanceGuidanceState nominalColdGuidance = nominalCold.OrdnanceGuidanceState;
        OrdnanceGuidanceState measuredColdGuidance = measuredCold.OrdnanceGuidanceState;
        double nominalColdDvz = nominalCold.OrdnanceState.VelocityMps.Z - initial.VelocityMps.Z;
        double measuredColdDvz = measuredCold.OrdnanceState.VelocityMps.Z - initial.VelocityMps.Z;
        double nominalColdDvx = nominalCold.OrdnanceState.VelocityMps.X - initial.VelocityMps.X;
        double measuredColdDvx = measuredCold.OrdnanceState.VelocityMps.X - initial.VelocityMps.X;

        // The 500 m/s effective closure clears the PN handoff latch (speed * cos(min(handoff
        // cone, max AoA)) ~= 450 m/s at 500 m/s), so NominalConstant runs PN immediately with a
        // positive pitch command. Effective 350 m/s fails that gate, so MeasuredDoppler remains in
        // the pre-handoff acquisition turn: command = -AoaKp * thetaObs (negative, magnitude ~1.42).
        Assert.True(nominalColdGuidance.HobsLatched,
            "NominalConstant must use the configured 500 m/s closure, which clears the PN handoff gate.");
        Assert.False(measuredColdGuidance.HobsLatched,
            "MeasuredDoppler(350 m/s) must use the measured closure, which fails the PN handoff gate at ~500 m/s speed.");
        Assert.True(nominalColdGuidance.CmdRatePitchRadps > 0.5,
            $"NominalConstant PN pitch command should be positive and substantial; got {nominalColdGuidance.CmdRatePitchRadps} rad/s.");
        Assert.True(nominalColdGuidance.FinPitchRad > 0.0);
        Assert.Equal(-5.0 * thetaObs, measuredColdGuidance.CmdRatePitchRadps, 9);
        Assert.True(measuredColdGuidance.FinPitchRad < 0.0);
        Assert.True(nominalColdGuidance.CmdRatePitchRadps - measuredColdGuidance.CmdRatePitchRadps > 1.5,
            $"The two provenance tracks must produce materially different pitch commands; nominal={nominalColdGuidance.CmdRatePitchRadps}, measured={measuredColdGuidance.CmdRatePitchRadps} rad/s.");
        Assert.True(nominalColdDvz < 0.0 && measuredColdDvz < 0.0);
        Assert.True(measuredColdDvz < nominalColdDvz - 0.05,
            $"The measured-closure track must produce a different first-tick vertical velocity delta; nominal dvz={nominalColdDvz}, measured dvz={measuredColdDvz} m/s.");
        Assert.True(Math.Abs(nominalColdDvx - measuredColdDvx) > 1.0e-4,
            $"The measured-closure track must also differ in axial velocity delta; nominal dvx={nominalColdDvx}, measured dvx={measuredColdDvx} m/s.");

        // Attribution control 1: a constant-nominal configuration of 350 m/s reproduces the
        // MeasuredDoppler(350) trajectory exactly. The difference therefore comes from the
        // selected closure value, not from the provenance label or numerical noise.
        SimDefSet nominal350Assets = LoadAssets("""
              guidance_computer: analog_rate_loop
              closing_speed_source: nominal_constant
              nominal_closing_speed_mps: 350.0
            """, terminalHz: 0.0);
        SimWorld nominal350Cold = SimWorld.CreateOrdnance(Dt, 5, 4, 8, nominal350Assets, "ord.simdef", "air.simdef", in initial);
        nominal350Cold.SetOrdnanceTrack(OrdnanceTrackEstimate.FromAngleRate(unit, rate, 350.0, ClosingSpeedSource.NominalConstant));
        SimWorld.AdvanceSteps(ref nominal350Cold, default, 1, Dt);
        Assert.Equal(measuredCold.OrdnanceState.VelocityMps, nominal350Cold.OrdnanceState.VelocityMps);
        Assert.Equal(measuredColdGuidance.CmdRatePitchRadps, nominal350Cold.OrdnanceGuidanceState.CmdRatePitchRadps);
        Assert.Equal(measuredColdGuidance.FinPitchRad, nominal350Cold.OrdnanceGuidanceState.FinPitchRad);
        Assert.Equal(measuredColdGuidance.HobsLatched, nominal350Cold.OrdnanceGuidanceState.HobsLatched);

        // Attribution control 2: under NominalConstant the measured 350 m/s is ignored, so the
        // cold trajectory matches a zero-measured-closure track under the same 500 m/s nominal.
        SimWorld nominalIgnoredMeasured = SimWorld.CreateOrdnance(Dt, 5, 4, 8, analogAssets, "ord.simdef", "air.simdef", in initial);
        nominalIgnoredMeasured.SetOrdnanceTrack(OrdnanceTrackEstimate.FromAngleRate(unit, rate, 0.0, ClosingSpeedSource.NominalConstant));
        SimWorld.AdvanceSteps(ref nominalIgnoredMeasured, default, 1, Dt);
        Assert.Equal(nominalCold.OrdnanceState.VelocityMps, nominalIgnoredMeasured.OrdnanceState.VelocityMps);
        Assert.Equal(nominalColdGuidance.CmdRatePitchRadps, nominalIgnoredMeasured.OrdnanceGuidanceState.CmdRatePitchRadps);

        // Attribution control 3: MeasuredDoppler with zero measured closure falls back to the
        // configured 500 m/s nominal and therefore reproduces the NominalConstant PN trajectory.
        SimWorld measuredFallbackCold = SimWorld.CreateOrdnance(Dt, 5, 4, 8, analogAssets, "ord.simdef", "air.simdef", in initial);
        measuredFallbackCold.SetOrdnanceTrack(OrdnanceTrackEstimate.FromAngleRate(unit, rate, 0.0, ClosingSpeedSource.MeasuredDoppler));
        SimWorld.AdvanceSteps(ref measuredFallbackCold, default, 1, Dt);
        Assert.Equal(nominalCold.OrdnanceState.VelocityMps, measuredFallbackCold.OrdnanceState.VelocityMps);
        Assert.Equal(nominalColdGuidance.CmdRatePitchRadps, measuredFallbackCold.OrdnanceGuidanceState.CmdRatePitchRadps);

        // --- Latched PN-vs-PN comparison. ---
        // Warm both worlds with the same MeasuredDoppler(500 m/s) track so the PN handoff latch is
        // already engaged and both states are identical, then present NominalConstant(measured=350)
        // versus MeasuredDoppler(350) at the same geometry. Both tracks stay latched and run PN;
        // the only difference is effective closure (500 vs 350 m/s), so the PN acceleration command
        // and the resulting vertical velocity delta must scale accordingly.
        SimWorld nominalPn = SimWorld.CreateOrdnance(Dt, 5, 4, 8, analogAssets, "ord.simdef", "air.simdef", in initial);
        SimWorld measuredPn = SimWorld.CreateOrdnance(Dt, 5, 4, 8, analogAssets, "ord.simdef", "air.simdef", in initial);
        OrdnanceTrackEstimate warmTrack = OrdnanceTrackEstimate.FromAngleRate(unit, rate, 500.0, ClosingSpeedSource.MeasuredDoppler);
        nominalPn.SetOrdnanceTrack(warmTrack);
        measuredPn.SetOrdnanceTrack(warmTrack);
        SimWorld.AdvanceSteps(ref nominalPn, default, 1, Dt);
        SimWorld.AdvanceSteps(ref measuredPn, default, 1, Dt);
        Assert.Equal(nominalPn.OrdnanceState.VelocityMps, measuredPn.OrdnanceState.VelocityMps);
        Assert.True(nominalPn.OrdnanceGuidanceState.HobsLatched);
        double zWarm = nominalPn.OrdnanceState.VelocityMps.Z;
        nominalPn.SetOrdnanceTrack(OrdnanceTrackEstimate.FromAngleRate(unit, rate, 350.0, ClosingSpeedSource.NominalConstant));
        measuredPn.SetOrdnanceTrack(OrdnanceTrackEstimate.FromAngleRate(unit, rate, 350.0, ClosingSpeedSource.MeasuredDoppler));
        SimWorld.AdvanceSteps(ref nominalPn, default, 1, Dt);
        SimWorld.AdvanceSteps(ref measuredPn, default, 1, Dt);
        Assert.True(nominalPn.OrdnanceGuidanceState.HobsLatched);
        Assert.True(measuredPn.OrdnanceGuidanceState.HobsLatched);
        double nominalPnCmd = nominalPn.OrdnanceGuidanceState.CmdRatePitchRadps;
        double measuredPnCmd = measuredPn.OrdnanceGuidanceState.CmdRatePitchRadps;
        Assert.True(nominalPnCmd > 0.0 && measuredPnCmd > 0.0,
            $"Both latched PN tracks should issue positive pitch commands; nominal={nominalPnCmd}, measured={measuredPnCmd} rad/s.");
        Assert.True(nominalPnCmd - measuredPnCmd > 0.1,
            $"500 m/s PN closure must command materially more pitch acceleration than 350 m/s; nominal={nominalPnCmd}, measured={measuredPnCmd} rad/s.");
        Assert.True(nominalPnCmd > measuredPnCmd * 1.25,
            $"The PN command ratio should reflect the 500/350 closing-speed ratio; nominal={nominalPnCmd}, measured={measuredPnCmd} rad/s.");
        double nominalPnFin = nominalPn.OrdnanceGuidanceState.FinPitchRad;
        double measuredPnFin = measuredPn.OrdnanceGuidanceState.FinPitchRad;
        Assert.True(nominalPnFin - measuredPnFin > 0.005,
            $"The higher PN command must also drive a larger fin deflection; nominal={nominalPnFin}, measured={measuredPnFin} rad.");
        double nominalPnTickDz = nominalPn.OrdnanceState.VelocityMps.Z - zWarm;
        double measuredPnTickDz = measuredPn.OrdnanceState.VelocityMps.Z - zWarm;
        Assert.True(measuredPnTickDz < nominalPnTickDz - 0.005,
            $"The 350 m/s measured-closure track must end the PN tick with a more negative vertical velocity delta; nominal dz={nominalPnTickDz}, measured dz={measuredPnTickDz} m/s.");
        Assert.True(measuredPn.OrdnanceState.VelocityMps.Z < nominalPn.OrdnanceState.VelocityMps.Z - 0.005,
            $"The resulting vertical velocity must differ by more than 5 mm/s; nominal z={nominalPn.OrdnanceState.VelocityMps.Z}, measured z={measuredPn.OrdnanceState.VelocityMps.Z} m/s.");
    }

    private static OrdnanceNavigationSuite ParseSuite(string text) => text switch
    {
        "none" => OrdnanceNavigationSuite.None,
        "vertical_gyro" => OrdnanceNavigationSuite.VerticalGyro,
        "ins" => OrdnanceNavigationSuite.Ins,
        "ins_gnss" => OrdnanceNavigationSuite.InsGnss,
        _ => throw new ArgumentOutOfRangeException(nameof(text)),
    };

    private static OrdnanceGuidanceDefinition MakeGuidance(
        GuidanceComputerKind computer,
        NavSensorMask? navSensors,
        ClosingSpeedSource closingSource) =>
        new(
            25.0, 80.0, 4.0, 2.0, 24.0, 10.0, 0.03,
            6.0, 1.1, 0.35, 8.0, 0.2, 8.0, 1.3,
            400.0, 0.45, 6.0, 1.0471975511965976, 12.0, 5.0,
            OrdnanceNavigationSuite.InsGnss,
            OrdnanceGuidanceLaw.PnApn,
            OrdnanceHandoffMode.OmniscientHobs,
            500.0,
            0.0,
            navSensors,
            computer,
            closingSource);

    private static SimDefSet LoadAssets(string extraGuidance, double terminalHz = 80.0)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-gnc-assets-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string airYaml = Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml");
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(airYaml)));
            File.WriteAllBytes(Path.Combine(tempDir, "ord.simdef"), ConfigBaker.Bake(BuildYaml(extraGuidance, terminalHz)));
            return SimDef.LoadDirectory(tempDir, PackFiles);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string BuildYaml(string extraGuidance, double terminalHz = 80.0)
    {
        string extra = string.IsNullOrEmpty(extraGuidance) ? string.Empty : "\n" + extraGuidance.TrimEnd();
        return $"""
            role: ordnance
            launch_mass_kg: 85.0
            inertia_kgm2: [0.25, 42.0]
            reference:
              area_m2: 0.0127
              length_m: 2.87
            aero:
              cx_k_lin: 1.0
              dist_from_cm_to_stab_m: 0.25
              wdk_lin: [0.1, 0.2, 0.2]
              drag_curve:
                - [0.0, 0.25]
                - [0.8, 0.28]
                - [1.2, 0.65]
                - [3.0, 0.42]
            guidance:
              midcourse_hz: 25.0
              terminal_hz: {terminalHz.ToString(CultureInfo.InvariantCulture)}
              pn_gain: 4.0
              apn_gain: 2.0
              cn_alpha_per_rad: 24.0
              cn_max: 10.0
              induced_drag_k: 0.03
              fin_cn_per_rad: 6.0
              fin_arm_m: 1.1
              fin_max_rad: 0.35
              fin_rate_radps: 8.0
              tvc_max_rad: 0.2
              tvc_rate_radps: 8.0
              tvc_arm_m: 1.3
              max_accel_mps2: 400.0
              max_aoa_rad: 0.45
              max_rate_radps: 6.0
              handoff_cone_rad: 1.0471975511965976
              rate_kp: 12.0
              aoa_kp: 5.0{extra}
            """;
    }

    private static int FindSectionPayloadOffset(byte[] pack, ushort sectionId)
    {
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(14, 2));
        int offset = SimDef.HeaderSize;
        for (int i = 0; i < count; i++)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset, 2));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(offset + 8, 4));
            if (id == sectionId)
            {
                return offset + SimDef.SectionHeaderSize;
            }

            offset += SimDef.SectionHeaderSize + checked((int)length);
        }

        return -1;
    }
}
