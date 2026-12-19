using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class FlareBallisticTests
{
    private const double Dt = 0.01;
    private const double GravityMps2 = 9.80665;

    [Fact]
    public void FlareThermalSectionRoundTripsAndLeavesLegacyPacksByteIdentical()
    {
        string thermalYaml = ThermalFlareYaml();
        string legacyYaml = ThermalFlareYaml(includeThermal: false);
        byte[] thermalBytes = ConfigBaker.Bake(thermalYaml);
        byte[] legacyBytes = ConfigBaker.Bake(legacyYaml);
        Assert.Equal(legacyBytes.Length + SimDef.SectionHeaderSize + FlareThermalParameters.PayloadBytes, thermalBytes.Length);
        Assert.Equal(88, FlareThermalParameters.PayloadBytes);
        Assert.Equal(11, FlareThermalParameters.PayloadDoubleCount);
        // Golden legacy flare pack baked from the pre-Phase-4A baseline commit abc04f4 with the exact
        // legacy YAML below (no flare_thermal block) via `SimCli bake-configs`. Comparing against
        // this checked-in baseline—not another call to the new baker—proves the legacy bytes and
        // their section layout (142 bytes, sections 1 and 4 only, no section 22) did not change.
        const string legacyBaselineBase64 =
            "U0tZREVGDQoBAAAABQABAHoAAAABAAEAAQAAAG4AAAADAAAAAAAA0D+amZmZmZmpP3sUrkfheoQ/AZqZmZmZmck/AAAAAAAAEEAAAAAAAAASQAAAAAAAAPA/AwAAAAAAAAAAAAAAMzMzMzMz4z8AAAAAAADwP2ZmZmZmZuY/AAAAAAAACEDNzMzMzMzsPw==";
        byte[] legacyBaseline = Convert.FromBase64String(legacyBaselineBase64);
        Assert.Equal(142, legacyBaseline.Length);
        Assert.Equal(legacyBaseline, legacyBytes);

        int section = thermalBytes.Length - SimDef.SectionHeaderSize - FlareThermalParameters.PayloadBytes;
        Assert.Equal(22, BitConverter.ToUInt16(thermalBytes, section));
        Assert.Equal(0, BitConverter.ToUInt16(thermalBytes, section + 2));
        Assert.Equal(1, BitConverter.ToUInt16(thermalBytes, section + 4));
        Assert.Equal(0, BitConverter.ToUInt16(thermalBytes, section + 6));
        Assert.Equal((uint)FlareThermalParameters.PayloadBytes, BitConverter.ToUInt32(thermalBytes, section + 8));

        SimDefSet set = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["thermal.simdef"] = thermalBytes,
            ["legacy.simdef"] = legacyBytes,
        });
        BallisticDefinition thermal = set.Ballistics["thermal.simdef"];
        BallisticDefinition legacy = set.Ballistics["legacy.simdef"];
        Assert.Equal(BallisticKind.Flare, thermal.Kind);
        Assert.NotNull(thermal.FlareThermal);
        FlareThermalParameters parameters = thermal.FlareThermal!.Value;
        Assert.Equal(0.08, parameters.RiseTimeS);
        Assert.Equal(4.5, parameters.BurnTimeS);
        Assert.Equal(0.35, parameters.MinMassFraction);
        Assert.Equal(80.0, parameters.ThrusterForceN);
        Assert.Equal(0.8, parameters.ThrusterBurnS);
        Assert.Equal(0.0, parameters.UvcPeakWsr);
        Assert.Equal(0.0, parameters.NearUvPeakWsr);
        Assert.Equal(120.0, parameters.SwirPeakWsr);
        Assert.Equal(60.0, parameters.MwirContPeakWsr);
        Assert.Equal(300.0, parameters.MwirPlumePeakWsr);
        Assert.Equal(80.0, parameters.LwirPeakWsr);
        Assert.Equal(560.0, parameters.TotalPeakWsr, 9);

        Assert.Null(legacy.FlareThermal);
        Assert.Equal(legacyBaseline, ConfigBaker.Bake(ThermalFlareYaml(includeThermal: false)));
        Assert.True(legacy.EvaluateActive(4.49));
        Assert.False(legacy.EvaluateActive(4.5));
        Assert.Equal(0.2, legacy.EvaluateIntensity(0.0), 12);
        Assert.Equal(1.0, legacy.EvaluateIntensity(2.0), 12);
        Assert.Equal(0.0, legacy.EvaluateIntensity(4.5));
        Assert.Equal(1.0, legacy.EvaluateMassFraction(2.0));
        Assert.Equal(0.0, legacy.EvaluateThrusterForceN(0.0));
        Assert.Equal(default, legacy.EvaluateRadiantPrimitive(new BallisticState(new Vec3d(0, 0, 1000), default, 1.0, true, 0.5)));
    }

    [Fact]
    public void FlareThermalBakeRejectsMalformedOrNonPositiveParameters()
    {
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ThermalFlareYaml(riseTimeS: 0.0)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ThermalFlareYaml(riseTimeS: -0.1)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ThermalFlareYaml(burnTimeS: 0.0)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ThermalFlareYaml(minMassFraction: 0.0)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ThermalFlareYaml(minMassFraction: 1.01)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ThermalFlareYaml(thrusterForceN: -1.0)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ThermalFlareYaml(thrusterForceN: 1.0, thrusterBurnS: 0.0)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ThermalFlareYaml(thrusterBurnS: -0.5)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ThermalFlareYaml(swirPeakWsr: -1.0)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ThermalFlareYaml(mwirPlumePeakWsr: -0.1)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ThermalFlareYaml(swirPeakWsr: 0.0, mwirContPeakWsr: 0.0, mwirPlumePeakWsr: 0.0, lwirPeakWsr: 0.0)));

        // Only flares may carry the block.
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ThermalFlareYaml().Replace("kind: flare", "kind: chaff", StringComparison.Ordinal)));

        // Unknown or missing YAML keys are rejected.
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ThermalFlareYaml(extraYaml: "  unknown_peak_w: 1.0\n")));
        string missingLwir = ThermalFlareYaml().Replace("  lwir_peak_wsr: 80\n", string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("lwir_peak_wsr", missingLwir, StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(missingLwir));
        string missingThruster = ThermalFlareYaml().Replace("  thruster_force_n: 80\n", string.Empty, StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(missingThruster));
    }

    [Fact]
    public void TamperedFlareThermalSectionIsRejectedOnLoad()
    {
        byte[] valid = ConfigBaker.Bake(ThermalFlareYaml());
        int section = valid.Length - SimDef.SectionHeaderSize - FlareThermalParameters.PayloadBytes;

        static SimDefSet Load(byte[] bytes, string fileName = "thermal.simdef") =>
            SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { [fileName] = bytes });

        Assert.NotNull(Load(valid).Ballistics["thermal.simdef"].FlareThermal);

        byte[] badVersion = (byte[])valid.Clone();
        badVersion[section + 4] = 2;
        Assert.Throws<InvalidDataException>(() => Load(badVersion));

        byte[] badFlags = (byte[])valid.Clone();
        badFlags[section + 2] = 1;
        Assert.Throws<InvalidDataException>(() => Load(badFlags));

        // Claim a 79-byte payload (one byte short) while keeping the pack header consistent, so the
        // parser reaches section 22's own payload-length/version check instead of failing on pack length.
        byte[] shortPayload = valid[..^1];
        BitConverter.GetBytes(79u).CopyTo(shortPayload, section + 8);
        BitConverter.GetBytes((uint)(shortPayload.Length - SimDef.HeaderSize)).CopyTo(shortPayload, 16);
        InvalidDataException shortError = Assert.Throws<InvalidDataException>(() => Load(shortPayload));
        Assert.Contains("Incompatible ballistic flare thermal section", shortError.Message, StringComparison.Ordinal);

        // A trailing byte with a consistent header passes section 22 and breaks section accounting.
        byte[] trailing = [.. valid, 0];
        BitConverter.GetBytes((uint)(trailing.Length - SimDef.HeaderSize)).CopyTo(trailing, 16);
        InvalidDataException trailingError = Assert.Throws<InvalidDataException>(() => Load(trailing));
        Assert.Contains("Missing definition or incorrect pack section count", trailingError.Message, StringComparison.Ordinal);

        // Section 22 is role-local to Ballistic packs: changing the header role byte is corrupt.
        byte[] wrongRole = (byte[])valid.Clone();
        BitConverter.GetBytes((ushort)SimDefRole.Atmosphere).CopyTo(wrongRole, 12);
        Assert.Throws<InvalidDataException>(() => Load(wrongRole));

        // Payload bytes are validated on read, not only on bake.
        byte[] zeroRise = (byte[])valid.Clone();
        BitConverter.GetBytes(0.0).CopyTo(zeroRise, section + SimDef.SectionHeaderSize);
        Assert.Throws<InvalidDataException>(() => Load(zeroRise));

        byte[] negativePeak = (byte[])valid.Clone();
        BitConverter.GetBytes(-5.0).CopyTo(negativePeak, section + SimDef.SectionHeaderSize + (7 * sizeof(double)));
        Assert.Throws<InvalidDataException>(() => Load(negativePeak));
    }

    [Fact]
    public void FlareEnvelopeMassBurnThrusterAndBlindPrimitiveFollowThePhysicalModel()
    {
        SimDefSet set = LoadWorldAssets();
        BallisticDefinition def = set.Ballistics["thermal.simdef"];
        FlareThermalParameters thermal = def.FlareThermal!.Value;

        Assert.Equal(0.0, thermal.EvaluateEnvelope(0.0));
        Assert.Equal(1.0 - Math.Exp(-1.0), thermal.EvaluateEnvelope(0.08), 12);
        Assert.InRange(thermal.EvaluateEnvelope(0.02), 0.0, thermal.EvaluateEnvelope(0.04));
        Assert.InRange(thermal.EvaluateEnvelope(0.04), 0.0, thermal.EvaluateEnvelope(0.08));
        Assert.InRange(thermal.EvaluateEnvelope(0.08), 0.0, thermal.EvaluateEnvelope(2.0));
        Assert.Equal(1.0, thermal.EvaluateEnvelope(2.0), 6);
        Assert.Equal(1.0, thermal.EvaluateEnvelope(3.825), 9);
        Assert.True(thermal.EvaluateEnvelope(4.0) > thermal.EvaluateEnvelope(4.2));
        Assert.True(thermal.EvaluateEnvelope(4.2) > thermal.EvaluateEnvelope(4.4));
        Assert.InRange(thermal.EvaluateEnvelope(4.4), 0.0, 0.1);
        Assert.Equal(0.0, thermal.EvaluateEnvelope(4.5));
        Assert.Equal(0.0, thermal.EvaluateEnvelope(5.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => thermal.EvaluateEnvelope(-0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => thermal.EvaluateEnvelope(double.NaN));

        Assert.True(def.EvaluateActive(0.0));
        Assert.True(def.EvaluateActive(4.49));
        Assert.False(def.EvaluateActive(4.5));
        Assert.False(def.EvaluateActive(5.0));
        Assert.Equal(0.0, def.EvaluateIntensity(0.0));
        Assert.Equal(thermal.EvaluateEnvelope(2.0), def.EvaluateIntensity(2.0), 12);
        Assert.Equal(0.0, def.EvaluateIntensity(4.5));
        Assert.Equal(0.0, def.EvaluateIntensity(6.0));

        Assert.Equal(1.0, def.EvaluateMassFraction(0.0));
        Assert.Equal(0.675, def.EvaluateMassFraction(2.25), 12);
        Assert.Equal(0.35, def.EvaluateMassFraction(4.5), 12);
        Assert.Equal(0.35, def.EvaluateMassFraction(9.0), 12);
        Assert.Throws<ArgumentOutOfRangeException>(() => def.EvaluateMassFraction(-1.0));
        Assert.Equal(80.0, def.EvaluateThrusterForceN(0.0));
        Assert.Equal(80.0, def.EvaluateThrusterForceN(0.799));
        Assert.Equal(0.0, def.EvaluateThrusterForceN(0.8));
        Assert.Equal(0.0, def.EvaluateThrusterForceN(1.0));

        BallisticDefinition coast = set.Ballistics["coast.simdef"];
        Assert.Equal(0.0, coast.EvaluateThrusterForceN(0.0));
        Assert.Equal(0.0, coast.EvaluateThrusterForceN(0.2));
        Assert.Equal(1.0, coast.EvaluateMassFraction(0.0));
        Assert.Equal(0.35, coast.EvaluateMassFraction(9.0));

        var state = new BallisticState(new Vec3d(100.0, -200.0, 5000.0), new Vec3d(150.0, 20.0, -10.0), 2.0, true, def.EvaluateIntensity(2.0));
        RadiantPrimitive primitive = def.EvaluateRadiantPrimitive(in state);
        Assert.Equal(state.PositionM, primitive.PositionM);
        Assert.Equal(state.VelocityMps, primitive.VelocityMps);
        double expectedArea = def.EvaluateAreaM2(2.0);
        Assert.Equal(expectedArea, primitive.ProjectedAreaM2, 12);
        Assert.Equal(Math.Sqrt(expectedArea / Math.PI), primitive.RadiusM, 12);
        Assert.False(primitive.IsOpaqueSolid);
        double envelope = thermal.EvaluateEnvelope(2.0);
        Assert.Equal(120.0 * envelope, primitive.GetIntensityWsr(SpectralBand.Swir), 9);
        Assert.Equal(60.0 * envelope, primitive.GetIntensityWsr(SpectralBand.MwirCont), 9);
        Assert.Equal(300.0 * envelope, primitive.GetIntensityWsr(SpectralBand.MwirPlume), 9);
        Assert.Equal(80.0 * envelope, primitive.GetIntensityWsr(SpectralBand.Lwir), 9);
        Assert.Equal(0.0, primitive.GetIntensityWsr(SpectralBand.Uvc));
        Assert.Equal(0.0, primitive.GetIntensityWsr(SpectralBand.NearUv));
        Assert.Equal(560.0 * envelope, primitive.TotalRadiometricIntensityWsr, 9);
        Assert.Equal(0.0, primitive.GetIntensityWsr(SpectralBand.Laser1064));
        Assert.Equal(0.0, primitive.GetIntensityWsr(SpectralBand.Laser1540));
        Assert.Equal(0.0, primitive.GetIntensityWsr(SpectralBand.Laser10600));

        // Envelope is zero at ignition and at/after burnout, so no live primitive exists at those instants.
        Assert.Equal(default, def.EvaluateRadiantPrimitive(new BallisticState(state.PositionM, state.VelocityMps, 0.0, true, 0.0)));
        Assert.Equal(default, def.EvaluateRadiantPrimitive(new BallisticState(state.PositionM, state.VelocityMps, 4.5, false, 0.0)));
        Assert.Equal(default, def.EvaluateRadiantPrimitive(new BallisticState(state.PositionM, state.VelocityMps, 8.0, false, 0.0)));
    }

    [Fact]
    public void FlareTwoColorRatioSeparatesMtvFromSpectralFlaresThroughTheOpticalIntegrator()
    {
        SimDefSet set = LoadWorldAssets();
        var environment = new OpticalEnvironment
        {
            Atmosphere = set.Atmospheres["air.simdef"],
            SunDirectionWorld = new Vec3d(0.0, 0.0, -1.0),
        };

        static OpticalPathResult EvaluateFlare(SimDefSet assets, OpticalEnvironment env, string key)
        {
            BallisticDefinition def = assets.Ballistics[key];
            var state = new BallisticState(new Vec3d(0.0, 0.0, 5000.0), new Vec3d(0.0, 0.0, 0.0), 2.0, true, def.EvaluateIntensity(2.0));
            RadiantPrimitive primitive = def.EvaluateRadiantPrimitive(in state);
            var request = new OpticalPathRequest
            {
                FromM = new Vec3d(0.0, 0.0, 4000.0),
                ToM = new Vec3d(0.0, 0.0, 5000.0),
                Bands = SpectralBandMask.Swir | SpectralBandMask.MwirCont | SpectralBandMask.MwirPlume,
                Target = primitive,
                IfovRad = 1.0e-3,
            };
            return OpticalPathIntegrator.Evaluate(env, request);
        }

        OpticalPathResult mtv = EvaluateFlare(set, environment, "mtv.simdef");
        OpticalPathResult spectral = EvaluateFlare(set, environment, "spectral.simdef");
        Assert.Equal(OpticalObstruction.None, mtv.Obstruction);
        Assert.Equal(BackgroundKind.Sky, mtv.Background);
        Assert.Equal(OpticalObstruction.None, spectral.Obstruction);

        double mtvRatio = OpticalPathIntegrator.ComputeTwoColorRatio(mtv);
        double spectralRatio = OpticalPathIntegrator.ComputeTwoColorRatio(spectral);
        Assert.True(mtvRatio >= 0.40 && mtvRatio <= 0.75,
            $"MTV ratio {mtvRatio}: E_SWIR={mtv.GetSignedContrastIrradianceWm2(SpectralBand.Swir)} E_MWIR_CONT={mtv.GetSignedContrastIrradianceWm2(SpectralBand.MwirCont)} E_MWIR_PLUME={mtv.GetSignedContrastIrradianceWm2(SpectralBand.MwirPlume)} bgSWIR={mtv.GetBackgroundRadianceWm2Sr(SpectralBand.Swir)} bgMWIR={mtv.GetBackgroundRadianceWm2Sr(SpectralBand.MwirCont)}");
        Assert.InRange(spectralRatio, 2.0, 5.0);
        Assert.True(mtv.GetSignedContrastIrradianceWm2(SpectralBand.Swir) > 0.0);
        Assert.True(mtv.GetSignedContrastIrradianceWm2(SpectralBand.MwirPlume) > 0.0);
        Assert.Equal(
            OpticalPathIntegrator.ComputeTwoColorRatio(
                mtv.GetSignedContrastIrradianceWm2(SpectralBand.MwirCont) + mtv.GetSignedContrastIrradianceWm2(SpectralBand.MwirPlume),
                mtv.GetSignedContrastIrradianceWm2(SpectralBand.Swir)),
            mtvRatio,
            12);
        Assert.True(spectral.GetSignedContrastIrradianceWm2(SpectralBand.MwirCont) > mtv.GetSignedContrastIrradianceWm2(SpectralBand.MwirCont));
        Assert.True(mtv.GetBackgroundPixelIrradianceWm2(SpectralBand.Swir) > 0.0);
    }

    [Fact]
    public void ThermalFlareDynamicsIntegrateMassBurnDragAndThrusterAlongAirRelativeVelocity()
    {
        SimDefSet set = LoadWorldAssets();
        AtmosphereService atmosphere = set.Atmospheres["air.simdef"];
        BallisticDefinition thrusterDef = set.Ballistics["thermal.simdef"];
        BallisticDefinition coastDef = set.Ballistics["coast.simdef"];
        BallisticDefinition legacyDef = set.Ballistics["legacy.simdef"];
        var thrusterSetup = new BallisticSetup(thrusterDef, atmosphere, "thermal.simdef", "air.simdef");
        var coastSetup = new BallisticSetup(coastDef, atmosphere, "coast.simdef", "air.simdef");
        var legacySetup = new BallisticSetup(legacyDef, atmosphere, "legacy.simdef", "air.simdef");

        var initial = new BallisticState(new Vec3d(0.0, 0.0, 5000.0), new Vec3d(300.0, 0.0, 0.0), 0.0, true, 0.0);
        const double dt = 0.01;
        AtmosphereSample sample = atmosphere.Sample(initial.PositionM, 0.0);
        Vec3d relative = new(initial.VelocityMps.X - sample.WindMps.X, initial.VelocityMps.Y - sample.WindMps.Y, initial.VelocityMps.Z - sample.WindMps.Z);
        double speedRel = Math.Sqrt((relative.X * relative.X) + (relative.Y * relative.Y) + (relative.Z * relative.Z));
        double mach = speedRel / sample.SpeedOfSoundMps;
        double cd = thrusterDef.EvaluateCd(mach);
        double area = thrusterDef.EvaluateAreaM2(0.0);
        double k = 0.5 * sample.DensityKgM3 * area * cd / thrusterDef.MassKg;
        double thrustAccel = thrusterDef.EvaluateThrusterForceN(0.0) / thrusterDef.MassKg;
        double terminal = Math.Sqrt(thrustAccel / k);
        Assert.True(speedRel < terminal, "Test geometry must sit below the thrust-drag terminal speed.");
        double expectedSpeed = terminal * Math.Tanh(Math.Atanh(speedRel / terminal) + (terminal * k * dt));
        Vec3d direction = new(relative.X / speedRel, relative.Y / speedRel, relative.Z / speedRel);
        var expectedVelocity = new Vec3d(
            sample.WindMps.X + (direction.X * expectedSpeed),
            sample.WindMps.Y + (direction.Y * expectedSpeed),
            sample.WindMps.Z + (direction.Z * expectedSpeed) - (GravityMps2 * dt));
        var expectedPosition = new Vec3d(
            initial.PositionM.X + (expectedVelocity.X * dt),
            initial.PositionM.Y + (expectedVelocity.Y * dt),
            initial.PositionM.Z + (expectedVelocity.Z * dt));

        BallisticState oneStep = BallisticDynamics.Step(thrusterSetup, in initial, 0.0, dt);
        Assert.Equal(expectedVelocity.X, oneStep.VelocityMps.X, 9);
        Assert.Equal(expectedVelocity.Y, oneStep.VelocityMps.Y, 9);
        Assert.Equal(expectedVelocity.Z, oneStep.VelocityMps.Z, 9);
        Assert.Equal(expectedPosition.X, oneStep.PositionM.X, 9);
        Assert.Equal(expectedPosition.Y, oneStep.PositionM.Y, 9);
        Assert.Equal(expectedPosition.Z, oneStep.PositionM.Z, 9);
        Assert.Equal(dt, oneStep.FlightTimeS, 12);
        Assert.True(oneStep.Active);
        Assert.Equal(thrusterDef.EvaluateIntensity(dt), oneStep.Intensity, 12);
        Assert.True(expectedSpeed > speedRel, "80 N thrust must initially overcome drag at this speed.");

        BallisticState coastStep = BallisticDynamics.Step(coastSetup, in initial, 0.0, dt);
        double expectedCoastSpeed = speedRel / (1.0 + (k * speedRel * dt));
        double expectedCoastX = sample.WindMps.X + (direction.X * expectedCoastSpeed);
        Assert.Equal(expectedCoastX, coastStep.VelocityMps.X, 9);
        Assert.True(coastStep.VelocityMps.X < oneStep.VelocityMps.X);

        BallisticState thrusterState = initial;
        BallisticState coastState = initial;
        BallisticState legacyState = initial;
        for (int i = 0; i < 120; i++)
        {
            double timeS = i * dt;
            thrusterState = BallisticDynamics.Step(thrusterSetup, in thrusterState, timeS, dt);
            coastState = BallisticDynamics.Step(coastSetup, in coastState, timeS, dt);
            legacyState = BallisticDynamics.Step(legacySetup, in legacyState, timeS, dt);
        }

        // Thruster burn ends at 0.8 s; after 1.2 s the boosted flare is still faster and farther downrange.
        Assert.True(thrusterState.FlightTimeS > 1.2);
        Assert.True(thrusterState.VelocityMps.X > coastState.VelocityMps.X);
        Assert.True(thrusterState.PositionM.X > coastState.PositionM.X);
        Assert.True(coastState.VelocityMps.X > 0.0);

        // Mass burn alone (mu < 1) raises drag acceleration relative to the constant-mass legacy flare.
        Assert.True(coastState.VelocityMps.X < legacyState.VelocityMps.X);
        Assert.True(coastState.PositionM.X < legacyState.PositionM.X);
        Assert.True(thrusterState.Active);
        Assert.Equal(thrusterDef.EvaluateIntensity(thrusterState.FlightTimeS), thrusterState.Intensity, 12);
    }

    [Fact]
    public void ThrustingFlareFromZeroWindRelativeSpeedUsesTheExactZeroSpeedDragLimit()
    {
        SimDefSet set = LoadWorldAssets();
        AtmosphereService atmosphere = set.Atmospheres["air.simdef"];
        BallisticDefinition def = set.Ballistics["thermal.simdef"];
        var setup = new BallisticSetup(def, atmosphere, "thermal.simdef", "air.simdef");
        const double dt = 0.01;
        var position = new Vec3d(0.0, 0.0, 5000.0);
        AtmosphereSample sample = atmosphere.Sample(position, 0.0);
        // Release exactly into the local wind: air-relative speed is zero while thrust is active.
        var initial = new BallisticState(position, sample.WindMps, 0.0, true, 0.0);
        double mu = def.EvaluateMassFraction(0.0);
        double effectiveMassKg = def.MassKg * mu;
        double area = def.EvaluateAreaM2(0.0);
        double k = 0.5 * sample.DensityKgM3 * area * def.EvaluateCd(0.0) / effectiveMassKg;
        double thrustAccel = def.EvaluateThrusterForceN(0.0) / effectiveMassKg;
        double terminal = Math.Sqrt(thrustAccel / k);
        // s(0) = 0 gives the exact limit s(dt) = s* tanh(s* k dt), strictly below undamped a_T*dt.
        double expectedSpeed = terminal * Math.Tanh(terminal * k * dt);
        Assert.True(k > 0.0 && expectedSpeed > 0.0);
        Assert.True(expectedSpeed < thrustAccel * dt);
        double windSpeed = Math.Sqrt((sample.WindMps.X * sample.WindMps.X) + (sample.WindMps.Y * sample.WindMps.Y) + (sample.WindMps.Z * sample.WindMps.Z));
        double dirX = windSpeed > 0.0 ? sample.WindMps.X / windSpeed : 1.0;
        double dirY = windSpeed > 0.0 ? sample.WindMps.Y / windSpeed : 0.0;
        double dirZ = windSpeed > 0.0 ? sample.WindMps.Z / windSpeed : 0.0;
        var expectedVelocity = new Vec3d(
            sample.WindMps.X + (dirX * expectedSpeed),
            sample.WindMps.Y + (dirY * expectedSpeed),
            sample.WindMps.Z + (dirZ * expectedSpeed) - (GravityMps2 * dt));
        var expectedPosition = new Vec3d(position.X + (expectedVelocity.X * dt), position.Y + (expectedVelocity.Y * dt), position.Z + (expectedVelocity.Z * dt));

        BallisticState next = BallisticDynamics.Step(setup, in initial, 0.0, dt);
        Assert.Equal(expectedVelocity.X, next.VelocityMps.X, 9);
        Assert.Equal(expectedVelocity.Y, next.VelocityMps.Y, 9);
        Assert.Equal(expectedVelocity.Z, next.VelocityMps.Z, 9);
        Assert.Equal(expectedPosition.X, next.PositionM.X, 9);
        Assert.Equal(expectedPosition.Y, next.PositionM.Y, 9);
        Assert.Equal(expectedPosition.Z, next.PositionM.Z, 9);
        Assert.True(next.Active);
        Assert.Equal(def.EvaluateIntensity(dt), next.Intensity, 12);

        // A second tick starts from a positive speed and must remain on the quadratic-drag trajectory.
        BallisticState second = BallisticDynamics.Step(setup, in next, dt, dt);
        double speedRel = Math.Sqrt(
            ((next.VelocityMps.X - sample.WindMps.X) * (next.VelocityMps.X - sample.WindMps.X)) +
            ((next.VelocityMps.Y - sample.WindMps.Y) * (next.VelocityMps.Y - sample.WindMps.Y)) +
            ((next.VelocityMps.Z - sample.WindMps.Z) * (next.VelocityMps.Z - sample.WindMps.Z)));
        Assert.True(speedRel > 0.0);
        Assert.True(second.FlightTimeS > 0.02 - 1e-12);
        Assert.True(double.IsFinite(second.VelocityMps.X) && double.IsFinite(second.VelocityMps.Y) && double.IsFinite(second.VelocityMps.Z));
    }

    [Fact]
    public void DispenseFlareEmitsCausalEventsAndSurvivesSnapshotScratchAndReplay()
    {
        SimDefSet assets = LoadWorldAssets();
        SimWorld worldA = SimWorld.CreateMultiBody(Dt, 33UL, 16, 64, assets.ConfigSetHash);
        SimWorld worldB = SimWorld.CreateMultiBody(Dt, 33UL, 16, 64, assets.ConfigSetHash);
        EntityHandle parentA = worldA.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, ParentInit(), faction: 1);
        EntityHandle parentB = worldB.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, ParentInit(), faction: 1);
        SimWorld.AdvanceSteps(ref worldA, default, 3, Dt);
        SimWorld.AdvanceSteps(ref worldB, default, 3, Dt);
        Span<byte> hashBefore = stackalloc byte[32];
        Span<byte> hashA = stackalloc byte[32];
        Span<byte> hashB = stackalloc byte[32];
        SimWorld.ComputeStateHash(in worldA, hashBefore);
        Assert.True(worldA.TryGetAirframeState(parentA, out FlightState parent, out _));
        var ejectionBody = new Vec3d(0.0, 0.0, -5.0);
        Vec3d ejectionWorld = FrameRotation.Rotate(parent.BodyToWorld, ejectionBody);
        Assert.InRange(ejectionWorld.Z, -5.01, -4.99);

        int spawned = worldA.DispenseFlare(assets, "thermal.simdef", "air.simdef", parentA, out EntityHandle firstFlare, flareCount: 4, releaseSpanS: 0.4, ejectionVelocityBodyMps: ejectionBody);
        int spawnedB = worldB.DispenseFlare(assets, "thermal.simdef", "air.simdef", parentB, out EntityHandle firstFlareB, flareCount: 4, releaseSpanS: 0.4, ejectionVelocityBodyMps: ejectionBody);
        Assert.Equal(4, spawned);
        Assert.Equal(4, spawnedB);
        Assert.NotEqual(default, firstFlare);
        Assert.Equal(3UL, worldA.Tick);
        SimWorld.ComputeStateHash(in worldA, hashA);
        SimWorld.ComputeStateHash(in worldB, hashB);
        Assert.Equal(hashA.ToArray(), hashB.ToArray());
        Assert.NotEqual(hashBefore.ToArray(), hashA.ToArray());

        var events = new CausalEvent[32];
        var eventsB = new CausalEvent[32];
        Assert.Equal(4, worldA.Events.Drain(events));
        Assert.Equal(4, worldB.Events.Drain(eventsB));
        Assert.Equal(0UL, worldA.Events.DroppedEventCount);
        Assert.Equal(firstFlare, events[0].Target);
        var handles = new HashSet<EntityHandle>();
        for (int i = 0; i < 4; i++)
        {
            CausalEvent evt = events[i];
            Assert.Equal(EventCode.FlareDeployed, evt.Code);
            Assert.Equal(ReasonCode.None, evt.Reason);
            Assert.Equal(3UL, evt.Tick);
            Assert.Equal(parentA, evt.Subject);
            Assert.True(handles.Add(evt.Target));
            Assert.True(worldA.TryGetBallisticState(evt.Target, out BallisticState flare));
            double fraction = i / 3.0;
            double trailS = fraction * 0.4;
            Assert.Equal(parent.PositionM.X - (parent.VelocityMps.X * trailS), flare.PositionM.X, 9);
            Assert.Equal(parent.PositionM.Y - (parent.VelocityMps.Y * trailS), flare.PositionM.Y, 9);
            Assert.Equal(parent.PositionM.Z - (parent.VelocityMps.Z * trailS), flare.PositionM.Z, 9);
            Assert.Equal(parent.VelocityMps.X + ejectionWorld.X, flare.VelocityMps.X, 9);
            Assert.Equal(parent.VelocityMps.Y + ejectionWorld.Y, flare.VelocityMps.Y, 9);
            Assert.Equal(parent.VelocityMps.Z + ejectionWorld.Z, flare.VelocityMps.Z, 9);
            Assert.Equal(0.0, flare.FlightTimeS);
            Assert.True(flare.Active);
            Assert.Equal(0.0, flare.Intensity);
            Assert.Equal(default, assets.Ballistics["thermal.simdef"].EvaluateRadiantPrimitive(in flare));
        }

        Assert.Equal(4, handles.Count);
        SimWorld.ComputeStateHash(in worldA, hashA);
        SimWorld.ComputeStateHash(in worldB, hashB);
        Assert.Equal(hashA.ToArray(), hashB.ToArray());

        // Snapshot / clone-for-scratch / restore parity while four thermal flares coast on their ODEs.
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in worldA);
        SimWorld scratch = SimWorld.CreateMultiBody(Dt, 0UL, 16, 64, assets.ConfigSetHash);
        SimWorld.CloneForScratch(in worldA, ref scratch);
        SimWorld.AdvanceSteps(ref worldA, default, 24, Dt);
        SimWorld.AdvanceSteps(ref scratch, default, 24, Dt);
        Span<byte> hashAfter = stackalloc byte[32];
        Span<byte> hashScratch = stackalloc byte[32];
        SimWorld.ComputeStateHash(in worldA, hashAfter);
        SimWorld.ComputeStateHash(in scratch, hashScratch);
        Assert.Equal(hashAfter.ToArray(), hashScratch.ToArray());
        Assert.True(worldA.TryGetBallisticState(firstFlare, out BallisticState live));
        Assert.InRange(live.FlightTimeS, 0.23, 0.25);
        Assert.True(live.Active);
        Assert.True(live.Intensity > 0.0);
        RadiantPrimitive livePrimitive = assets.Ballistics["thermal.simdef"].EvaluateRadiantPrimitive(in live);
        Assert.True(livePrimitive.TotalRadiometricIntensityWsr > 0.0);

        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref scratch));
        SimWorld.AdvanceSteps(ref scratch, default, 24, Dt);
        SimWorld.ComputeStateHash(in scratch, hashScratch);
        Assert.Equal(hashAfter.ToArray(), hashScratch.ToArray());
        SimWorld.AdvanceSteps(ref worldA, default, 500, Dt);
        SimWorld.AdvanceSteps(ref scratch, default, 500, Dt);
        SimWorld.ComputeStateHash(in worldA, hashA);
        SimWorld.ComputeStateHash(in scratch, hashScratch);
        Assert.Equal(hashA.ToArray(), hashScratch.ToArray());
        Assert.Equal(0UL, worldA.Events.DroppedEventCount);
        Assert.True(worldA.TryGetBallisticState(firstFlare, out BallisticState burntOut));
        Assert.False(burntOut.Active);
        Assert.Equal(0.0, burntOut.Intensity);
        Assert.Equal(default, assets.Ballistics["thermal.simdef"].EvaluateRadiantPrimitive(in burntOut));
    }

    [Fact]
    public void DispenseFlareValidatesEverythingBeforeMutatingSoFailuresLeaveHashAndRngIntact()
    {
        SimDefSet assets = LoadWorldAssets();
        SimWorld world = SimWorld.CreateMultiBody(Dt, 44UL, 16, 64, assets.ConfigSetHash);
        EntityHandle parent = world.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, ParentInit(), faction: 1);
        SimWorld.AdvanceSteps(ref world, default, 3, Dt);
        Span<byte> hashBefore = stackalloc byte[32];
        Span<byte> hashAfter = stackalloc byte[32];
        SimWorld.ComputeStateHash(in world, hashBefore);
        ulong rngBefore = world.GetRng1HashForTest();
        int occupiedBefore = CountOccupied(world);
        int eventsBefore = world.Events.Count;

        Assert.Throws<ArgumentException>(() => world.DispenseFlare(assets, "thermal.simdef", "air.simdef", default, out _));
        Assert.Throws<ArgumentException>(() => world.DispenseFlare(assets, "thermal.simdef", "air.simdef", EntityHandle.Create(15, 1), out _));
        Assert.Throws<ArgumentException>(() => world.DispenseFlare(assets, "missing.simdef", "air.simdef", parent, out _));
        Assert.Throws<ArgumentException>(() => world.DispenseFlare(assets, "thermal.simdef", "missing.simdef", parent, out _));
        Assert.Throws<ArgumentException>(() => world.DispenseFlare(assets, "chaff.simdef", "air.simdef", parent, out _));
        Assert.Throws<ArgumentException>(() => world.DispenseFlare(assets, "", "air.simdef", parent, out _));
        Assert.Throws<ArgumentException>(() => world.DispenseChaff(assets, "thermal.simdef", "air.simdef", parent, out _));
        Assert.Throws<ArgumentNullException>(() => world.DispenseFlare(null!, "thermal.simdef", "air.simdef", parent, out _));

        Assert.Throws<ArgumentOutOfRangeException>(() => world.DispenseFlare(assets, "thermal.simdef", "air.simdef", parent, out _, flareCount: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.DispenseFlare(assets, "thermal.simdef", "air.simdef", parent, out _, flareCount: -2));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.DispenseFlare(assets, "thermal.simdef", "air.simdef", parent, out _, flareCount: 17));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.DispenseFlare(assets, "thermal.simdef", "air.simdef", parent, out _, releaseSpanS: -0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.DispenseFlare(assets, "thermal.simdef", "air.simdef", parent, out _, releaseSpanS: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.DispenseFlare(assets, "thermal.simdef", "air.simdef", parent, out _, ejectionVelocityBodyMps: new Vec3d(0.0, double.NaN, 0.0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.DispenseFlare(assets, "thermal.simdef", "air.simdef", parent, out _, ejectionVelocityBodyMps: new Vec3d(0.0, 0.0, double.PositiveInfinity)));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.DispenseFlare(assets, "thermal.simdef", "air.simdef", parent, out _, flareCount: 2, releaseSpanS: double.MaxValue));

        SimWorld.ComputeStateHash(in world, hashAfter);
        Assert.Equal(hashBefore.ToArray(), hashAfter.ToArray());
        Assert.Equal(rngBefore, world.GetRng1HashForTest());
        Assert.Equal(occupiedBefore, CountOccupied(world));
        Assert.Equal(eventsBefore, world.Events.Count);
        Assert.Equal(3UL, world.Tick);

        // Entity capacity is preflighted before spawning any flare or consuming dispersion RNG.
        SimWorld tight = SimWorld.CreateMultiBody(Dt, 45UL, 2, 64, assets.ConfigSetHash);
        EntityHandle tightParent = tight.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, ParentInit(), faction: 1);
        Span<byte> tightBefore = stackalloc byte[32];
        Span<byte> tightAfter = stackalloc byte[32];
        SimWorld.ComputeStateHash(in tight, tightBefore);
        ulong tightRng = tight.GetRng1HashForTest();
        Assert.Throws<InvalidOperationException>(() => tight.DispenseFlare(assets, "dispersed.simdef", "air.simdef", tightParent, out _, flareCount: 2, applyDispersion: true));
        SimWorld.ComputeStateHash(in tight, tightAfter);
        Assert.Equal(tightBefore.ToArray(), tightAfter.ToArray());
        Assert.Equal(tightRng, tight.GetRng1HashForTest());
        Assert.Equal(1, CountOccupied(tight));
        Assert.Equal(1, tight.DispenseFlare(assets, "dispersed.simdef", "air.simdef", tightParent, out EntityHandle onlyFlare, applyDispersion: true));
        Assert.True(tight.TryGetBallisticState(onlyFlare, out _));
        Assert.Equal(2, CountOccupied(tight));

        // Event ring: a two-slot ring cannot accept a three-flare burst; nothing is spawned.
        SimWorld tinyEvents = SimWorld.CreateMultiBody(Dt, 46UL, 16, 2, assets.ConfigSetHash);
        EntityHandle tinyParent = tinyEvents.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, ParentInit(), faction: 1);
        Span<byte> ringBefore = stackalloc byte[32];
        Span<byte> ringAfter = stackalloc byte[32];
        SimWorld.ComputeStateHash(in tinyEvents, ringBefore);
        Assert.Throws<InvalidOperationException>(() => tinyEvents.DispenseFlare(assets, "thermal.simdef", "air.simdef", tinyParent, out _, flareCount: 3));
        SimWorld.ComputeStateHash(in tinyEvents, ringAfter);
        Assert.Equal(ringBefore.ToArray(), ringAfter.ToArray());
        Assert.Equal(1, CountOccupied(tinyEvents));
        Assert.Equal(0, tinyEvents.Events.Count);
        Assert.Equal(2, tinyEvents.DispenseFlare(assets, "thermal.simdef", "air.simdef", tinyParent, out _, flareCount: 2));
        Assert.Equal(2, tinyEvents.Events.Count);
        Assert.Equal(0UL, tinyEvents.Events.DroppedEventCount);
    }

    [Fact]
    public void WarmedFlareStepThermalSignaturesAndOpticalIntegratorAllocateNothingOverOneThousandTicks()
    {
        SimDefSet assets = LoadWorldAssets();
        SimWorld world = SimWorld.CreateMultiBody(Dt, 77UL, 16, 64, assets.ConfigSetHash);
        EntityHandle parent = world.SpawnAirframe(assets, "shooter.simdef", "air.simdef", null, ParentInit(), faction: 1);
        Assert.Equal(3, world.DispenseFlare(assets, "long.simdef", "air.simdef", parent, out EntityHandle firstLong, flareCount: 3, releaseSpanS: 0.1, ejectionVelocityBodyMps: new Vec3d(0.0, 0.0, -5.0)));
        SimWorld.AdvanceSteps(ref world, default, 20, Dt);

        var clouds = new CloudVolumeField(8);
        _ = clouds.Add(new Vec3d(1800.0, -400.0, 4900.0), new Vec3d(2400.0, 400.0, 5120.0), 1.0e-4);
        var environment = new OpticalEnvironment
        {
            Atmosphere = assets.Atmospheres["air.simdef"],
            Clouds = clouds,
            SunDirectionWorld = new Vec3d(0.3, 0.4, 0.8660254037844386),
        };
        BallisticDefinition longDef = assets.Ballistics["long.simdef"];
        var flareState = new BallisticState(new Vec3d(0.0, 0.0, 5000.0), new Vec3d(190.0, 0.0, 0.0), 1.5, true, longDef.EvaluateIntensity(1.5));
        RadiantPrimitive flarePrimitive = longDef.EvaluateRadiantPrimitive(in flareState);
        var request = new OpticalPathRequest
        {
            FromM = new Vec3d(0.0, 0.0, 5000.0),
            ToM = new Vec3d(5000.0, 0.0, 5000.0),
            Bands = SpectralBandMask.AllRadiometric | SpectralBandMask.AllLasers,
            Target = flarePrimitive,
            IfovRad = 1.0e-3,
        };
        ReadOnlySpan<ThermalSourceProfile> sources = new[] { ThermalSourceProfile.DefaultAircraft, ThermalSourceProfile.DefaultRocketMotor };
        Span<RadiantPrimitive> destination = stackalloc RadiantPrimitive[ThermalSignatureModel.MaxPrimitivesPerSource * 2];
        var observer = new Vec3d(1000.0, 200.0, 5200.0);
        for (int warm = 0; warm < 100; warm++)
        {
            _ = ThermalSignatureModel.EvaluatePrimitives(sources, observer, destination);
            _ = OpticalPathIntegrator.Evaluate(environment, request);
        }

        int gen0Before = GC.CollectionCount(0);
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int tick = 0; tick < 1000; tick++)
        {
            int count = ThermalSignatureModel.EvaluatePrimitives(sources, observer, destination);
            if (count != 3)
            {
                throw new InvalidOperationException("Unexpected primitive count.");
            }

            OpticalPathResult result = OpticalPathIntegrator.Evaluate(environment, request);
            if (!(result.GetBackgroundPixelIrradianceWm2(SpectralBand.Lwir) > 0.0))
            {
                throw new InvalidOperationException("Expected positive LWIR pixel background.");
            }
        }

        long allocatedAfterDirect = GC.GetAllocatedBytesForCurrentThread();
        int gen0AfterDirect = GC.CollectionCount(0);
        SimWorld.AdvanceSteps(ref world, default, 1000, Dt);
        long allocatedAfter = GC.GetAllocatedBytesForCurrentThread();
        int gen0After = GC.CollectionCount(0);
        Assert.True(allocatedAfterDirect == allocatedBefore, $"Direct kernels allocated {allocatedAfterDirect - allocatedBefore} bytes over 1000 iterations.");
        Assert.True(allocatedAfter == allocatedAfterDirect, $"World advance allocated {allocatedAfter - allocatedAfterDirect} bytes over 1000 ticks.");
        Assert.True(gen0Before == gen0AfterDirect && gen0Before == gen0After, $"Gen0 collections before/direct/after: {gen0Before}/{gen0AfterDirect}/{gen0After}");
        Assert.True(world.TryGetBallisticState(firstLong, out BallisticState active));
        Assert.True(active.Active);
        Assert.InRange(active.FlightTimeS, 9.9, 10.3);
        Assert.True(active.Intensity > 0.0);
    }

    private static FlightState ParentInit() => new(new Vec3d(0.0, 0.0, 5000.0), new Vec3d(200.0, 0.0, 0.0), new Quatd(0.0, 0.0, 0.0, 1.0), default);

    private static int CountOccupied(SimWorld world)
    {
        int occupied = 0;
        for (int i = 0; i < world.Entities.Generations.Length; i++)
        {
            if (world.Entities.Occupied[i])
            {
                occupied++;
            }
        }

        return occupied;
    }

    private static SimDefSet LoadWorldAssets()
    {
        string airYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"));
        string shooterYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        var set = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = ConfigBaker.Bake(airYaml),
            ["shooter.simdef"] = ConfigBaker.Bake(shooterYaml),
            ["thermal.simdef"] = ConfigBaker.Bake(ThermalFlareYaml()),
            ["coast.simdef"] = ConfigBaker.Bake(ThermalFlareYaml(thrusterForceN: 0.0, thrusterBurnS: 0.0)),
            // Source peaks are tuned so a 1 km night-sky link at 4-5 km altitude (including CO2
            // attenuation of the 4.3 um plume band) measures MTV R ~0.47 and spectral R ~4.4.
            ["mtv.simdef"] = ConfigBaker.Bake(ThermalFlareYaml(swirPeakWsr: 300.0, mwirContPeakWsr: 60.0, mwirPlumePeakWsr: 240.0, lwirPeakWsr: 100.0)),
            ["spectral.simdef"] = ConfigBaker.Bake(ThermalFlareYaml(swirPeakWsr: 65.0, mwirContPeakWsr: 80.0, mwirPlumePeakWsr: 600.0, lwirPeakWsr: 80.0)),
            ["legacy.simdef"] = ConfigBaker.Bake(ThermalFlareYaml(includeThermal: false)),
            ["long.simdef"] = ConfigBaker.Bake(ThermalFlareYaml(burnTimeS: 20.0, thrusterForceN: 40.0)),
            ["dispersed.simdef"] = ConfigBaker.Bake(ThermalFlareYaml(dispersionRad: 0.05)),
            ["chaff.simdef"] = ConfigBaker.Bake(ChaffYaml()),
        });
        set.VerifySensorMounts();
        return set;
    }

    private static string ThermalFlareYaml(
        double riseTimeS = 0.08,
        double burnTimeS = 4.5,
        double minMassFraction = 0.35,
        double thrusterForceN = 80.0,
        double thrusterBurnS = 0.8,
        double swirPeakWsr = 120.0,
        double mwirContPeakWsr = 60.0,
        double mwirPlumePeakWsr = 300.0,
        double lwirPeakWsr = 80.0,
        double dispersionRad = 0.01,
        bool includeThermal = true,
        string extraYaml = "")
    {
        string[] lines =
        [
            "role: ballistic",
            "kind: flare",
            "mass_kg: 0.25",
            "caliber_m: 0.05",
            "dispersion_rad: " + dispersionRad.ToString("R", CultureInfo.InvariantCulture),
            "cd_curve:",
            "  - [0.0, 0.6]",
            "  - [1.0, 0.7]",
            "  - [3.0, 0.9]",
            "decoy:",
            "  bloom_time_s: 0.2",
            "  bloom_area_multiplier: 4.0",
            "  burn_time_s: " + burnTimeS.ToString("R", CultureInfo.InvariantCulture),
            "  peak_intensity: 1.0",
        ];
        var builder = new System.Text.StringBuilder();
        foreach (string line in lines)
        {
            builder.Append(line).Append('\n');
        }

        if (includeThermal)
        {
            string[] thermalLines =
            [
                "flare_thermal:",
                "  rise_time_s: " + riseTimeS.ToString("R", CultureInfo.InvariantCulture),
                "  burn_time_s: " + burnTimeS.ToString("R", CultureInfo.InvariantCulture),
                "  min_mass_fraction: " + minMassFraction.ToString("R", CultureInfo.InvariantCulture),
                "  thruster_force_n: " + thrusterForceN.ToString("R", CultureInfo.InvariantCulture),
                "  thruster_burn_s: " + thrusterBurnS.ToString("R", CultureInfo.InvariantCulture),
                "  uvc_peak_wsr: 0",
                "  near_uv_peak_wsr: 0",
                "  swir_peak_wsr: " + swirPeakWsr.ToString("R", CultureInfo.InvariantCulture),
                "  mwir_cont_peak_wsr: " + mwirContPeakWsr.ToString("R", CultureInfo.InvariantCulture),
                "  mwir_plume_peak_wsr: " + mwirPlumePeakWsr.ToString("R", CultureInfo.InvariantCulture),
                "  lwir_peak_wsr: " + lwirPeakWsr.ToString("R", CultureInfo.InvariantCulture),
            ];
            foreach (string line in thermalLines)
            {
                builder.Append(line).Append('\n');
            }
        }

        builder.Append(extraYaml);
        return builder.ToString();
    }

    private static string ChaffYaml() => string.Create(CultureInfo.InvariantCulture, $"""
        role: ballistic
        kind: chaff
        mass_kg: 0.2
        caliber_m: 0.05
        dispersion_rad: 0.0
        cd_curve:
          - [0.0, 1.2]
          - [2.0, 1.2]
        decoy:
          bloom_time_s: 0.1
          bloom_area_multiplier: 15.0
          burn_time_s: 10.0
          peak_intensity: 1.0
        """);
}
