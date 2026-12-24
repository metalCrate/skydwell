using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

// Track B2 (B2_5): independent contract coverage for the committed derived F-16A-class supersonic
// profile at calibration/f16a_supersonic/generated/f16a_supersonic.yaml. The asset lives out of
// tree and is never a configs/ pack. These tests fly the real asset (not synthetic fixtures)
// against the standard atmosphere and verify that Mach corrections, dual-regime propulsion and
// the engine-backed EO/IR thermal template are active together:
//   1. asset load, deck presence, combat loading, supersonic warm-up and the live radiant scene;
//   2. warmed-tick allocation gates in single-body CreateFlight and multi-body worlds;
//   3. bit-identical twin state hashes, CloneForScratch identity and scratch isolation;
//   4. schema-19 (single-body dual-regime) and schema-20 (multi-body dual-regime) snapshots.
// Mach corrections carry no snapshot state of their own (B1 semantics), so the single-body B2
// world uses the dual-regime flight schema 19 and the multi-body B2 world uses schema 20; both
// hash and snapshot the post-lag engine power fractions.
public sealed class B2FighterContractTests
{
    private const double Dt = 1.0 / 120;
    private const string B2Key = "f16a_supersonic.simdef";
    private const string AtmosphereKey = "standard-atmosphere.simdef";

    // Pinned combat loading from calibration/f16a_supersonic/SOURCES.md: dry operating mass
    // 7300 kg plus 2000 kg of the 3162 kg tank gives the 9300 kg combat gross mass. FlightState
    // counts fuel burned since full tanks, so the world starts at 3162 - 2000 = 1162 kg burned.
    private const double EmptyMassKg = 7300.0;
    private const double FuelCapacityKg = 3162.0;
    private const double CombatFuelBurnedKg = 1162.0;

#if SIM_INVARIANTS
    private const uint ExpectedBuildId = 2;
#else
    private const uint ExpectedBuildId = 1;
#endif

    // Rear observer 200 m directly astern of the live aircraft, in clear window; the sun sits
    // below the horizon so the scene holds only the aircraft's nozzle, plume and skin primitives.
    private const double RearObserverRangeM = 200.0;

    private static readonly PlayerInput DryInput = new() { ThrottleLin = 0.4 };
    private static readonly PlayerInput AbInput = new() { ThrottleLin = 1.0 };
    private static readonly PlayerInput AbPitchInput = new() { ThrottleLin = 1.0, PitchLin = 0.10 };
    private static readonly PlayerInput DryPitchInput = new() { ThrottleLin = 0.35, PitchLin = -0.08 };

    private static readonly PlayerInput WingDryInput = new() { ThrottleLin = 0.6 };
    private static readonly PlayerInput WingAbInput = new() { ThrottleLin = 0.92 };
    private static readonly PlayerInput WingAbPitchInput = new() { ThrottleLin = 0.92, PitchLin = 0.06 };
    private static readonly PlayerInput WingDryPitchInput = new() { ThrottleLin = 0.55, PitchLin = -0.04 };

    // B1 allocation-gate warm-up shape: dry -> afterburner -> dry -> afterburner.
    private static readonly (PlayerInput Input, int Steps)[] WarmupPhases =
    [
        (DryInput, 60), (AbInput, 180), (DryInput, 60), (AbInput, 60),
    ];

    // Pitch-stick phases after warm-up: both regimes and the FBW control state are exercised.
    private static readonly (PlayerInput Input, int Steps)[] FlightPhases =
    [
        (AbPitchInput, 90), (DryPitchInput, 45),
    ];

    // Multi-body twin warm-up/flight: the lead runs the full afterburner schedule and the wingman
    // flies a partial afterburner schedule, so one world hashes two different engine histories.
    private static readonly (PlayerInput LeadInput, PlayerInput WingInput, int Steps)[] MultiWarmupPhases =
    [
        (DryInput, WingDryInput, 60), (AbInput, WingAbInput, 180), (DryInput, WingDryInput, 60), (AbInput, WingAbInput, 60),
    ];

    private static readonly (PlayerInput LeadInput, PlayerInput WingInput, int Steps)[] MultiFlightPhases =
    [
        (AbPitchInput, WingAbPitchInput, 90), (DryPitchInput, WingDryPitchInput, 45),
    ];

    // ---- 1. load, decks, combat flight and live EO/IR coupling -------------------------------

    [Fact]
    public void B2FighterLoadsWithActiveMachDualAndThermalCoupling()
    {
        string yaml = File.ReadAllText(B2FixturePath());
        byte[] pack = ConfigBaker.Bake(yaml);
        byte[] atmospherePack = ConfigBaker.Bake(File.ReadAllText(AtmosphereFixturePath()));
        Assert.Equal(pack, ConfigBaker.Bake(yaml));
        SimDefSet assets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            [B2Key] = pack,
            [AtmosphereKey] = atmospherePack,
        });
        Assert.Single(assets.Airframes);
        Assert.Single(assets.Atmospheres);
        AirframeDefinition definition = assets.Airframes[B2Key];

        // The three B2 capabilities are all present on the loaded definition.
        Assert.True(definition.HasMachCorrections);
        Assert.True(definition.HasDualRegimePropulsion);
        Assert.True(definition.ThermalSource is not null);
        Assert.Equal(ControlMode.Fbw, definition.Control!.Mode);
        Assert.True(definition.Fuel is not null);

        // Aerodynamics: the inherited 22-term whole-aircraft deck covers all six coefficients.
        string[] aeroTerms = AeroTermCoefficients(yaml);
        Assert.Equal(22, aeroTerms.Length);
        Assert.Equal(
            "cx,cx,cy,cy,cy,cy,cy,cz,cz,cz,cl,cl,cl,cl,cl,cm,cm,cn,cn,cn,cn,cn",
            string.Join(",", aeroTerms));
        AerodynamicTables aero = definition.Aerodynamics!;
        Assert.Equal(27.870912, aero.Reference.AreaM2, 9);
        Assert.Equal(9.144, aero.Reference.SpanM, 9);
        Assert.Equal(3.450336, aero.Reference.ChordM, 9);
        Assert.True(aero.Limits.RollRad > 0.0 && aero.Limits.PitchRad > 0.0 && aero.Limits.YawRad > 0.0);

        // Mach corrections: AC shift and wave drag on the dense transonic band, no term stacking.
        MachAeroCorrections mach = definition.MachCorrections!;
        Assert.True(mach.HasAcShift);
        Assert.True(mach.HasWaveDrag);
        Assert.False(mach.AllowMachTermStacking);
        Assert.Equal(22, mach.AcMachs.Length);
        Assert.Equal(22, mach.WaveMachs.Length);
        foreach (double knot in new[] { 0.80, 0.85, 0.90, 0.95, 1.00, 1.05, 1.10, 1.15, 1.20, 1.25, 2.20 })
        {
            Assert.Contains(mach.AcMachs.ToArray(), value => Math.Abs(value - knot) < 1e-12);
            Assert.Contains(mach.WaveMachs.ToArray(), value => Math.Abs(value - knot) < 1e-12);
        }

        // Dual-regime propulsion: complete afterburner decks on the shared 17 x 14 grid, SI TSFC.
        DualRegimePropulsion dual = definition.DualRegimePropulsion!;
        Assert.True(dual.HasAfterburnerTables);
        Assert.Equal(0.80, dual.MilThrottle);
        Assert.Equal(0.18, dual.AbMinFraction);
        Assert.Equal(0.8, dual.DryLagUpS);
        Assert.Equal(0.5, dual.DryLagDownS);
        Assert.Equal(0.4, dual.AbLagUpS);
        Assert.Equal(0.25, dual.AbLagDownS);
        Assert.Equal(17, dual.Machs.Length);
        Assert.Equal(14, dual.AltitudesM.Length);
        // The five sampled decks are stored flattened on the shared 17 Mach x 14 altitude grid.
        Assert.Equal(238, dual.DryIdleThrustN.Length);
        Assert.Equal(238, dual.DryMilThrustN.Length);
        Assert.Equal(238, dual.TsfcDryKgPerNs.Length);
        Assert.Equal(238, dual.AbMaxThrustN.Length);
        Assert.Equal(238, dual.TsfcAbTotalKgPerNs.Length);
        dual.Sample(5000.0, 1.2, out double idle, out double mil, out double tsfcDry, out double abMax, out double tsfcAb);
        Assert.True(idle > 0.0 && mil > idle && abMax > mil);
        Assert.True(tsfcDry > 0.0 && tsfcAb > tsfcDry);
        // TSFC is stored in SI kg/(N*s): mass flow is TSFC times thrust at the matching endpoint.
        Assert.Equal(tsfcDry * mil, dual.MassFlowKgPerS(5000.0, 1.2, 1.0, 0.0), 9);
        Assert.Equal(tsfcAb * abMax, dual.MassFlowKgPerS(5000.0, 1.2, 1.0, 1.0), 9);
        // Legacy single-regime thrust fields are absent; the dual decks are the only propulsion.
        Assert.Equal(0.0, definition.MaximumThrustN);
        Assert.Equal(0.0, definition.ThrustLagS);
        Assert.Null(definition.ThrustTable);

        // Mass, fuel and the pinned combat gross loading of 9300 kg.
        Assert.Equal(EmptyMassKg, definition.MassKg);
        Assert.Equal(FuelCapacityKg, definition.Fuel!.Value.CapacityKg);
        Assert.Equal(0.0, definition.Fuel!.Value.MaximumFlowKgPerS);
        Assert.Equal(0.0, definition.Fuel!.Value.FullCgShiftXM);
        Vec3d emptyInertia = definition.InertiaKgM2;
        Vec3d fullInertia = definition.Fuel!.Value.FullInertiaKgM2;
        Assert.InRange(emptyInertia.X, 10106.0, 10106.1);
        Assert.InRange(emptyInertia.Y, 59399.7, 59399.8);
        Assert.InRange(emptyInertia.Z, 67153.7, 67153.9);
        Assert.InRange(fullInertia.X, 14483.4, 14483.5);
        Assert.InRange(fullInertia.Y, 85128.7, 85128.8);
        Assert.InRange(fullInertia.Z, 96241.5, 96241.6);
        Assert.Equal(9300.0, EmptyMassKg + (FuelCapacityKg - CombatFuelBurnedKg));

        // Authored thermal template: engine-backed aircraft template with afterburner_on: false.
        // The runtime profile turns on EnginePowerDriven for the dual-regime path; the authored
        // afterburner flag stays false and never drives this asset's scene.
        ThermalSourceProfile thermal = definition.ThermalSource!.Value;
        Assert.Equal(ThermalSourceKind.Aircraft, thermal.Kind);
        Assert.False(thermal.AfterburnerOn);
        Assert.False(thermal.EnginePowerDriven);
        Assert.Equal(0.65, thermal.NozzleExitAreaM2);
        Assert.Equal(480.0, thermal.NozzleIdleTemperatureK);
        Assert.Equal(700.0, thermal.NozzleMilTemperatureK);
        Assert.Equal(1050.0, thermal.NozzleAfterburnerTemperatureK);
        Assert.True(thermal.NozzleIdleTemperatureK < thermal.NozzleMilTemperatureK);
        Assert.True(thermal.NozzleMilTemperatureK < thermal.NozzleAfterburnerTemperatureK);
        Assert.True(thermal.PlumeSwirMilWsr > thermal.PlumeSwirAfterburnerWsr);
        Assert.True(thermal.PlumeMwirPlumeAfterburnerWsr > thermal.PlumeMwirPlumeMilWsr);

        // --- single-body flight: the real asset warms up supersonic with both regimes active ---
        FlightState initial = CombatInitial();
        AtmosphereService atmosphere = assets.Atmospheres[AtmosphereKey];
        SimWorld single = SimWorld.CreateFlight(Dt, 1, 16, 16, assets, B2Key, AtmosphereKey, initial);
        Assert.Equal(0UL, single.Tick);
        AdvanceSingle(ref single, WarmupPhases);
        Assert.Equal(360UL, single.Tick);
        FlightState singleState = single.AirframeState;
        Assert.True(singleState.Engine.Initialized);
        // Warm-up ends 0.5 s after the last afterburner selection: dry ~0.816, AB ~0.751, both still moving.
        Assert.InRange(singleState.Engine.DryPowerFrac, 0.75, 0.90);
        Assert.InRange(singleState.Engine.AbPowerFrac, 0.70, 0.85);
        Assert.True(singleState.FuelBurnedKg > CombatFuelBurnedKg);
        Assert.True(FuelCapacityKg - singleState.FuelBurnedKg > 0.0);
        Assert.True(MassKg(in singleState) < 9300.0 && MassKg(in singleState) > 9000.0);
        double singleMach = MachAt(in singleState, atmosphere, single.Tick * Dt);
        Assert.True(singleMach > 1.0, $"Single-body B2 warm-up should stay supersonic; got Mach {singleMach:R}.");

        // --- multi-body live EO/IR: post-lag engine fractions drive the radiant scene ---
        SimWorld multi = SimWorld.CreateMultiBody(Dt, 37UL, 8, 32, assets.ConfigSetHash);
        (EntityHandle lead, EntityHandle wing) = SpawnB2Pair(assets, multi);
        multi.SetEoIrSunDirectionWorld(new Vec3d(0, 0, -1));
        OpticalEnvironment environment = NightEnvironment(assets);

        // Dry (military) command first: the engine lags the command and evolves in both fractions.
        var dryCommand = new PlayerInput { ThrottleLin = 0.75 };
        ApplyInputs(multi, lead, wing, dryCommand, dryCommand);
        SimWorld.AdvanceSteps(ref multi, default, 90, Dt);
        FlightState partial = StateOf(multi, lead);
        Assert.True(partial.Engine.Initialized);
        // The first tick seeds the engine at the commanded dry fraction (0.75 / mil_throttle 0.80); AB stays off.
        Assert.Equal(0.75 / 0.80, partial.Engine.DryPowerFrac, 12);
        Assert.Equal(0.0, partial.Engine.AbPowerFrac);
        double partialMach = MachAt(in partial, atmosphere, multi.Tick * Dt);
        Assert.True(partialMach > 1.0, $"Dry warm-up should still be supersonic; got Mach {partialMach:R}.");

        // Full afterburner command for 60 ticks: the actual fractions trail the (1, 1) command.
        ApplyInputs(multi, lead, wing, AbInput, AbInput);
        SimWorld.AdvanceSteps(ref multi, default, 60, Dt);
        FlightState transient = StateOf(multi, lead);
        double expectedDry = partial.Engine.DryPowerFrac + ((1.0 - partial.Engine.DryPowerFrac) * (1.0 - Math.Exp(-60 * Dt / 0.8)));
        double expectedAbFromDry = 1.0 - Math.Exp(-60 * Dt / 0.4);
        Assert.Equal(expectedDry, transient.Engine.DryPowerFrac, 12);
        Assert.Equal(expectedAbFromDry, transient.Engine.AbPowerFrac, 12);
        Assert.InRange(transient.Engine.DryPowerFrac, 0.95, 0.99);
        Assert.True(transient.Engine.AbPowerFrac > 0.65 && transient.Engine.AbPowerFrac < 0.75);

        double transientTimeS = multi.Tick * Dt;
        Vec3d transientObserver = RearObserver(in transient);
        FlightState transientWing = StateOf(multi, wing);
        RadiantPrimitive[] transientScene = CaptureRadiantScene(multi, transientObserver, transientTimeS, environment);
        Assert.Equal(26, transientScene.Length);
        ThermalSourceProfile transientProfile = LiveProfile(definition, in transient, atmosphere, transientTimeS, throttleLin: 1.0);
        Assert.True(transientProfile.EnginePowerDriven);
        Assert.False(transientProfile.EngineNoFuel);
        Assert.False(transientProfile.AfterburnerOn);
        Assert.Equal(transient.Engine.DryPowerFrac, transientProfile.EngineDryPowerFrac, 12);
        Assert.Equal(transient.Engine.AbPowerFrac, transientProfile.EngineAbPowerFrac, 12);
        ComparePrimitives(ExpectedPairScene(definition, in transient, in transientWing, atmosphere, transientTimeS, 1.0, 1.0, transientObserver),
            transientScene, 1e-9);
        RadiantPrimitive transientPlume = FindLeadPlume(transientScene, in transient);
        RadiantPrimitive transientNozzle = FindOpaque(transientScene, NozzlePosition(in transient, definition));

        // Run out to full afterburner: the scene must follow the engine to the hot endpoint.
        SimWorld.AdvanceSteps(ref multi, default, 240, Dt);
        FlightState fullAb = StateOf(multi, lead);
        Assert.InRange(fullAb.Engine.DryPowerFrac, 0.99, 1.0);
        Assert.InRange(fullAb.Engine.AbPowerFrac, 0.99, 1.0);
        double fullAbTimeS = multi.Tick * Dt;
        Vec3d fullAbObserver = RearObserver(in fullAb);
        FlightState fullAbWing = StateOf(multi, wing);
        RadiantPrimitive[] fullAbScene = CaptureRadiantScene(multi, fullAbObserver, fullAbTimeS, environment);
        Assert.Equal(26, fullAbScene.Length);
        ThermalSourceProfile fullAbProfile = LiveProfile(definition, in fullAb, atmosphere, fullAbTimeS, throttleLin: 1.0);
        Assert.True(fullAbProfile.EnginePowerDriven);
        Assert.False(fullAbProfile.EngineNoFuel);
        ComparePrimitives(ExpectedPairScene(definition, in fullAb, in fullAbWing, atmosphere, fullAbTimeS, 1.0, 1.0, fullAbObserver),
            fullAbScene, 1e-9);
        RadiantPrimitive fullAbPlume = FindLeadPlume(fullAbScene, in fullAb);
        RadiantPrimitive fullAbNozzle = FindOpaque(fullAbScene, NozzlePosition(in fullAb, definition));
        double fullAbMach = MachAt(in fullAb, atmosphere, fullAbTimeS);
        Assert.True(fullAbMach > 1.0, $"Full-afterburner B2 flight should be supersonic; got Mach {fullAbMach:R}.");
        Assert.True(fullAbPlume.GetIntensityWsr(SpectralBand.MwirPlume) > 0.0);
        Assert.True(fullAbPlume.GetIntensityWsr(SpectralBand.MwirPlume) > transientPlume.GetIntensityWsr(SpectralBand.MwirPlume));
        Assert.True(fullAbPlume.GetIntensityWsr(SpectralBand.Swir) < transientPlume.GetIntensityWsr(SpectralBand.Swir));
        Assert.True(fullAbNozzle.GetIntensityWsr(SpectralBand.MwirCont) > transientNozzle.GetIntensityWsr(SpectralBand.MwirCont));

        // Back to dry at the military detent: the afterburner decays and the plume turns SWIR-rich.
        var militaryCommand = new PlayerInput { ThrottleLin = 0.8 };
        ApplyInputs(multi, lead, wing, militaryCommand, militaryCommand);
        SimWorld.AdvanceSteps(ref multi, default, 300, Dt);
        FlightState military = StateOf(multi, lead);
        Assert.InRange(military.Engine.DryPowerFrac, 0.99, 1.0);
        Assert.InRange(military.Engine.AbPowerFrac, 0.0, 0.01);
        double militaryTimeS = multi.Tick * Dt;
        Vec3d militaryObserver = RearObserver(in military);
        FlightState militaryWing = StateOf(multi, wing);
        RadiantPrimitive[] militaryScene = CaptureRadiantScene(multi, militaryObserver, militaryTimeS, environment);
        Assert.Equal(26, militaryScene.Length);
        ThermalSourceProfile militaryProfile = LiveProfile(definition, in military, atmosphere, militaryTimeS, throttleLin: 0.8);
        Assert.True(militaryProfile.EnginePowerDriven);
        Assert.False(militaryProfile.EngineNoFuel);
        Assert.False(militaryProfile.AfterburnerOn);
        ComparePrimitives(ExpectedPairScene(definition, in military, in militaryWing, atmosphere, militaryTimeS, 0.8, 0.8, militaryObserver),
            militaryScene, 1e-9);
        RadiantPrimitive militaryPlume = FindLeadPlume(militaryScene, in military);
        RadiantPrimitive militaryNozzle = FindOpaque(militaryScene, NozzlePosition(in military, definition));
        // The engine-driven military scene is SWIR-rich and cooler than full afterburner; the authored
        // afterburner_on: false flag would have produced a dry idle scene instead.
        Assert.True(militaryPlume.GetIntensityWsr(SpectralBand.Swir) > fullAbPlume.GetIntensityWsr(SpectralBand.Swir));
        Assert.True(fullAbPlume.GetIntensityWsr(SpectralBand.MwirPlume) > militaryPlume.GetIntensityWsr(SpectralBand.MwirPlume));
        Assert.True(fullAbNozzle.GetIntensityWsr(SpectralBand.MwirCont) > militaryNozzle.GetIntensityWsr(SpectralBand.MwirCont));
        AssertLiveThermalProfile(militaryProfile, military, definition);
        AssertLiveThermalProfile(fullAbProfile, fullAb, definition);

        // The wingman received identical commands and stayed in formation with the same engine state.
        FlightState wingFinal = StateOf(multi, wing);
        Assert.Equal(military.Engine, wingFinal.Engine);
        Assert.True(wingFinal.FuelBurnedKg > CombatFuelBurnedKg);
        Assert.True(military.FuelBurnedKg > fullAb.FuelBurnedKg);
        Assert.True(FuelCapacityKg - military.FuelBurnedKg > 0.0);
        Assert.True(MassKg(in military) < 9300.0 && MassKg(in military) > 9000.0);
        Assert.NotEqual(military.PositionM, wingFinal.PositionM);
    }

    // ---- 2. warmed-tick allocation gates ------------------------------------------------------

    [Fact]
    public void B2FighterWarmedTicksAllocateNothingInSingleAndMultiBody()
    {
        (AirframeDefinition definition, SimDefSet assets) = LoadB2();
        Assert.True(definition.HasMachCorrections);
        Assert.True(definition.HasDualRegimePropulsion);
        Assert.NotNull(definition.ThermalSource);

        FlightState initial = CombatInitial();
        AtmosphereService atmosphere = assets.Atmospheres[AtmosphereKey];
        var measured = new (PlayerInput Input, int Steps)[] { (AbInput, 120), (DryInput, 60), (AbInput, 60) };
        var results = new List<string>();
        foreach (string mode in new[] { "single", "multi" })
        {
            bool single = mode == "single";
            SimWorld world;
            EntityHandle[] handles;
            if (single)
            {
                world = SimWorld.CreateFlight(Dt, 1, 16, 16, assets, B2Key, AtmosphereKey, initial);
                handles = [];
            }
            else
            {
                world = SimWorld.CreateMultiBody(Dt, 3003UL, 8, 64, assets.ConfigSetHash);
                (EntityHandle lead, EntityHandle wing) = SpawnB2Pair(assets, world);
                handles = [lead, wing];
                world.SetEoIrSunDirectionWorld(new Vec3d(0, 0, -1));
            }

            foreach ((PlayerInput input, int steps) in WarmupPhases)
            {
                foreach (EntityHandle handle in handles)
                {
                    world.SetAirframeInput(handle, input);
                }

                SimWorld.AdvanceSteps(ref world, single ? input : default, steps, Dt);
            }

            // Before the measured window: confirm the asset really is flying supersonic with the
            // dual-regime engine lit and fuel remaining, and that its thermal profile is live.
            // Warm-up ends 0.5 s after the last afterburner selection: dry ~0.816, AB ~0.751.
            // Multi-body scene construction is warmed here too; it never sits inside the window.
            FlightState[] preStates = single ? [world.AirframeState] : [StateOf(world, handles[0]), StateOf(world, handles[1])];
            double preTimeS = world.Tick * Dt;
            foreach (FlightState preState in preStates)
            {
                Assert.True(preState.Engine.Initialized);
                Assert.InRange(preState.Engine.DryPowerFrac, 0.75, 0.90);
                Assert.InRange(preState.Engine.AbPowerFrac, 0.70, 0.85);
                double preMach = MachAt(in preState, atmosphere, preTimeS);
                Assert.True(preMach > 1.0, $"{mode}: expected supersonic warm-up state, got Mach {preMach:R}.");
                Assert.True(preState.FuelBurnedKg > CombatFuelBurnedKg && preState.FuelBurnedKg < FuelCapacityKg);
            }

            FlightState preLead = preStates[0];
            ThermalSourceProfile preProfile = LiveProfile(definition, in preLead, atmosphere, preTimeS, throttleLin: 1.0);
            Assert.True(preProfile.EnginePowerDriven);
            Assert.False(preProfile.EngineNoFuel);
            if (!single)
            {
                Vec3d preObserver = RearObserver(in preLead);
                RadiantPrimitive[] preScene = CaptureRadiantScene(world, preObserver, preTimeS, NightEnvironment(assets));
                Assert.Equal(26, preScene.Length);
                ComparePrimitives(ExpectedPairScene(definition, in preLead, in preStates[1], atmosphere, preTimeS, 1.0, 1.0, preObserver),
                    preScene, 1e-9);
            }

            // Drain pending garbage from warm-up and earlier worlds before opening the measured
            // window; the generated-code counters are process-wide while the byte counter is
            // per-thread. A clean warmed tick must move neither. For multi-body worlds the window
            // includes the allocation-free per-entity SetAirframeInput calls that select the dry
            // versus afterburner regime for each measured phase.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            int gen0Before = GC.CollectionCount(0);
            long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
            foreach ((PlayerInput input, int steps) in measured)
            {
                foreach (EntityHandle handle in handles)
                {
                    world.SetAirframeInput(handle, input);
                }

                SimWorld.AdvanceSteps(ref world, single ? input : default, steps, Dt);
            }

            long bytes = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
            int gen0 = GC.CollectionCount(0) - gen0Before;
            Assert.Equal(600UL, world.Tick);

            // Everything below is outside the measured window.
            FlightState[] finals = single ? [world.AirframeState] : [StateOf(world, handles[0]), StateOf(world, handles[1])];
            FlightState final = finals[0];
            double finalTimeS = world.Tick * Dt;
            double finalMach = MachAt(in final, atmosphere, finalTimeS);
            results.Add(FormattableString.Invariant(
                $"{mode}: bytes={bytes} gen0={gen0} tick={world.Tick} mach={finalMach:0.####} dry={final.Engine.DryPowerFrac:0.####} ab={final.Engine.AbPowerFrac:0.####} fuelBurnedKg={final.FuelBurnedKg:0.####}"));
            Assert.True(bytes == 0, $"{mode}: warmed B2 ticks allocated {bytes} bytes ({string.Join("; ", results)}).");
            Assert.True(gen0 == 0, $"{mode}: warmed B2 ticks triggered {gen0} gen-0 collections ({string.Join("; ", results)}).");

            // The measured dry -> afterburner -> dry -> afterburner history left both fractions
            // evolving (the final 60 afterburner ticks lift AB from ~0.135 back to ~0.752) with
            // fuel remaining.
            foreach (FlightState state in finals)
            {
                Assert.True(state.Engine.Initialized);
                Assert.InRange(state.Engine.AbPowerFrac, 0.70, 0.85);
                Assert.InRange(state.Engine.DryPowerFrac, 0.75, 0.90);
                Assert.True(state.FuelBurnedKg > CombatFuelBurnedKg);
                Assert.True(FuelCapacityKg - state.FuelBurnedKg > 0.0);
                double mach = MachAt(in state, atmosphere, finalTimeS);
                Assert.True(mach > 1.0, $"{mode}: measured ticks should stay supersonic; got Mach {mach:R}.");
            }

            // Live thermal coupling after the measured window: engine-driven profile, fuel present,
            // and the real radiant scene still matches the post-lag fractions.
            ThermalSourceProfile finalProfile = LiveProfile(definition, in final, atmosphere, finalTimeS, throttleLin: 1.0);
            Assert.True(finalProfile.EnginePowerDriven);
            Assert.False(finalProfile.EngineNoFuel);
            Assert.Equal(final.Engine.DryPowerFrac, finalProfile.EngineDryPowerFrac, 12);
            Assert.Equal(final.Engine.AbPowerFrac, finalProfile.EngineAbPowerFrac, 12);
            if (!single)
            {
                Vec3d finalObserver = RearObserver(in final);
                RadiantPrimitive[] finalScene = CaptureRadiantScene(world, finalObserver, finalTimeS, NightEnvironment(assets));
                Assert.Equal(26, finalScene.Length);
                Assert.True(FindLeadPlume(finalScene, in final).GetIntensityWsr(SpectralBand.MwirPlume) > 0.0);
                ComparePrimitives(ExpectedPairScene(definition, in final, in finals[1], atmosphere, finalTimeS, 1.0, 1.0, finalObserver),
                    finalScene, 1e-9);
            }
        }

        Assert.Equal(2, results.Count);
        Assert.True(results[0].StartsWith("single: bytes=0 gen0=0 ", StringComparison.Ordinal), string.Join("; ", results));
        Assert.True(results[1].StartsWith("multi: bytes=0 gen0=0 ", StringComparison.Ordinal), string.Join("; ", results));
    }

    // ---- 3. twin hashes, clone identity and scratch isolation --------------------------------

    [Fact]
    public void B2FighterTwinWorldsHashCloneAndScratchIsolation()
    {
        (AirframeDefinition definition, SimDefSet assets) = LoadB2();
        Assert.True(definition.HasMachCorrections);
        Assert.True(definition.HasDualRegimePropulsion);
        FlightState initial = CombatInitial();

        // --- single-body twins ---
        SimWorld singleA = SimWorld.CreateFlight(Dt, 1, 16, 16, assets, B2Key, AtmosphereKey, initial);
        SimWorld singleB = SimWorld.CreateFlight(Dt, 1, 16, 16, assets, B2Key, AtmosphereKey, initial);
        AdvanceSingle(ref singleA, WarmupPhases);
        AdvanceSingle(ref singleB, WarmupPhases);
        Assert.Equal(360UL, singleA.Tick);
        Assert.Equal(360UL, singleB.Tick);
        AdvanceSingle(ref singleA, FlightPhases);
        AdvanceSingle(ref singleB, FlightPhases);
        Assert.Equal(495UL, singleA.Tick);
        Assert.Equal(495UL, singleB.Tick);

        FlightState singleState = singleA.AirframeState;
        Assert.True(singleState.Engine.Initialized);
        Assert.InRange(singleState.Engine.AbPowerFrac, 0.10, 0.60);
        Assert.InRange(singleState.Engine.DryPowerFrac, 0.50, 0.90);
        Assert.True(singleState.Control.Initialized);
        Assert.NotEqual(0.0, singleState.Control.PitchLin);
        Assert.True(singleState.FuelBurnedKg > CombatFuelBurnedKg);

        string singleDigest = Hex(Digest(in singleA));
        Assert.Equal(singleDigest, Hex(Digest(in singleB)));
        Assert.Equal(singleDigest, Hex(Digest(in singleA)));

        SimWorld singleClone = SimWorld.CreateFlight(Dt, 0, 16, 16, assets, B2Key, AtmosphereKey, initial);
        SimWorld.CloneForScratch(in singleA, ref singleClone);
        Assert.Equal(singleDigest, Hex(Digest(in singleClone)));
        Assert.Equal(singleA.Tick, singleClone.Tick);
        FlightState singleCloneState = singleClone.AirframeState;
        Assert.Equal(singleState, singleCloneState);
        Assert.Equal(singleState.Engine, singleCloneState.Engine);
        Assert.Equal(singleState.Control, singleCloneState.Control);

        // Different input on the source: the clone must stay bit-identical to the pre-divergence state.
        var singleDivergence = new PlayerInput { ThrottleLin = 0.55, PitchLin = -0.20, RollLin = 0.15 };
        SimWorld.AdvanceSteps(ref singleA, singleDivergence, 40, Dt);
        Assert.Equal(535UL, singleA.Tick);
        string singleDiverged = Hex(Digest(in singleA));
        Assert.NotEqual(singleDigest, singleDiverged);
        Assert.Equal(495UL, singleClone.Tick);
        Assert.Equal(singleDigest, Hex(Digest(in singleClone)));
        Assert.Equal(singleCloneState, singleClone.AirframeState);
        Assert.Equal(singleDigest, Hex(Digest(in singleB)));
        // Replaying the same divergence on the clone converges bit-exactly with the source.
        SimWorld.AdvanceSteps(ref singleClone, singleDivergence, 40, Dt);
        Assert.Equal(535UL, singleClone.Tick);
        Assert.Equal(singleDiverged, Hex(Digest(in singleClone)));
        Assert.Equal(singleA.AirframeState, singleClone.AirframeState);
        Assert.Equal(singleA.AirframeState.Engine, singleClone.AirframeState.Engine);

        // --- multi-body twins: lead on full afterburner, wingman on partial afterburner ---
        SimWorld multiA = SimWorld.CreateMultiBody(Dt, 3003UL, 8, 64, assets.ConfigSetHash);
        SimWorld multiB = SimWorld.CreateMultiBody(Dt, 3003UL, 8, 64, assets.ConfigSetHash);
        (EntityHandle leadA, EntityHandle wingA) = SpawnB2Pair(assets, multiA);
        (EntityHandle leadB, EntityHandle wingB) = SpawnB2Pair(assets, multiB);
        AdvanceMulti(ref multiA, leadA, wingA, MultiWarmupPhases);
        AdvanceMulti(ref multiB, leadB, wingB, MultiWarmupPhases);
        AdvanceMulti(ref multiA, leadA, wingA, MultiFlightPhases);
        AdvanceMulti(ref multiB, leadB, wingB, MultiFlightPhases);
        Assert.Equal(495UL, multiA.Tick);
        Assert.Equal(495UL, multiB.Tick);

        FlightState leadState = StateOf(multiA, leadA);
        FlightState wingState = StateOf(multiA, wingA);
        Assert.True(leadState.Engine.Initialized && wingState.Engine.Initialized);
        Assert.InRange(leadState.Engine.AbPowerFrac, 0.10, 0.60);
        Assert.InRange(wingState.Engine.AbPowerFrac, 0.05, 0.35);
        Assert.InRange(leadState.Engine.DryPowerFrac, 0.50, 0.90);
        Assert.InRange(wingState.Engine.DryPowerFrac, 0.65, 0.95);
        Assert.True(leadState.Engine.AbPowerFrac > wingState.Engine.AbPowerFrac);
        Assert.True(wingState.Engine.DryPowerFrac > leadState.Engine.DryPowerFrac);
        Assert.True(leadState.FuelBurnedKg > CombatFuelBurnedKg && wingState.FuelBurnedKg > CombatFuelBurnedKg);
        Assert.True(leadState.FuelBurnedKg > wingState.FuelBurnedKg);
        Assert.True(leadState.Control.Initialized && wingState.Control.Initialized);
        Assert.NotEqual(leadState.PositionM, wingState.PositionM);
        Assert.True(wingState.PositionM.Z > leadState.PositionM.Z);

        string multiDigest = Hex(Digest(in multiA));
        Assert.Equal(multiDigest, Hex(Digest(in multiB)));
        Assert.Equal(multiDigest, Hex(Digest(in multiA)));

        SimWorld multiClone = SimWorld.CreateMultiBody(Dt, 0UL, 8, 64, assets.ConfigSetHash);
        SimWorld.CloneForScratch(in multiA, ref multiClone);
        Assert.Equal(multiDigest, Hex(Digest(in multiClone)));
        Assert.Equal(multiA.Tick, multiClone.Tick);
        FlightState cloneLead = StateOf(multiClone, leadA);
        FlightState cloneWing = StateOf(multiClone, wingA);
        Assert.Equal(leadState, cloneLead);
        Assert.Equal(wingState, cloneWing);
        Assert.Equal(leadState.Engine, cloneLead.Engine);
        Assert.Equal(wingState.Engine, cloneWing.Engine);

        var leadDivergence = new PlayerInput { ThrottleLin = 0.3, PitchLin = -0.18, RollLin = 0.10 };
        var wingDivergence = new PlayerInput { ThrottleLin = 1.0, PitchLin = 0.20, YawLin = 0.05 };
        ApplyInputs(multiA, leadA, wingA, leadDivergence, wingDivergence);
        SimWorld.AdvanceSteps(ref multiA, default, 40, Dt);
        Assert.Equal(535UL, multiA.Tick);
        string multiDiverged = Hex(Digest(in multiA));
        Assert.NotEqual(multiDigest, multiDiverged);
        // The scratch clone is untouched, including both per-entity engine fractions and inputs.
        Assert.Equal(495UL, multiClone.Tick);
        Assert.Equal(multiDigest, Hex(Digest(in multiClone)));
        Assert.Equal(cloneLead, StateOf(multiClone, leadA));
        Assert.Equal(cloneWing, StateOf(multiClone, wingA));
        // The untouched twin stays at the pre-divergence digest.
        Assert.Equal(multiDigest, Hex(Digest(in multiB)));
        // Replaying the same per-entity inputs on the clone converges bit-exactly with the source.
        ApplyInputs(multiClone, leadA, wingA, leadDivergence, wingDivergence);
        SimWorld.AdvanceSteps(ref multiClone, default, 40, Dt);
        Assert.Equal(535UL, multiClone.Tick);
        Assert.Equal(multiDiverged, Hex(Digest(in multiClone)));
        Assert.Equal(StateOf(multiA, leadA), StateOf(multiClone, leadA));
        Assert.Equal(StateOf(multiA, wingA), StateOf(multiClone, wingA));
    }

    // ---- 4. schema-19/20 snapshots: restore, clone, fractions and continued dynamics ---------

    [Fact]
    public void B2FighterSnapshotRoundTripsPreserveStateHashAndDynamics()
    {
        (AirframeDefinition definition, SimDefSet assets) = LoadB2();
        Assert.True(definition.HasMachCorrections && definition.HasDualRegimePropulsion);
        FlightState initial = CombatInitial();

        // --- single-body B2: dual-regime flight snapshot schema 19 (Mach adds no state) ---
        SimWorld world = SimWorld.CreateFlight(Dt, 1, 16, 16, assets, B2Key, AtmosphereKey, initial);
        AdvanceSingle(ref world, WarmupPhases);
        AdvanceSingle(ref world, FlightPhases);
        Assert.Equal(495UL, world.Tick);
        FlightState capturedState = world.AirframeState;
        Assert.True(capturedState.Engine.Initialized);
        // Mixed dry -> afterburner -> dry history at capture: neither fraction is at an endpoint.
        Assert.InRange(capturedState.Engine.AbPowerFrac, 0.10, 0.60);
        Assert.InRange(capturedState.Engine.DryPowerFrac, 0.50, 0.90);
        Assert.True(capturedState.Control.Initialized);
        Assert.NotEqual(0.0, capturedState.Control.PitchLin);
        Assert.True(capturedState.FuelBurnedKg > CombatFuelBurnedKg);

        string captured = Hex(Digest(in world));
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        SimSnapshotHeader header = snapshot.Header;
        Assert.Equal(19u, header.SchemaVersion);
        Assert.Equal(ExpectedBuildId, header.BuildId);
        Assert.Equal(495UL, header.Tick);
        Assert.Equal(assets.ConfigSetHash, header.ConfigSetHash);
        Assert.Equal(captured, Hex(Digest(in world)));

        // Fresh compatible world restores the full state and hashes identically; repeated hash is stable.
        SimWorld restored = SimWorld.CreateFlight(Dt, 0, 16, 16, assets, B2Key, AtmosphereKey, initial);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref restored));
        Assert.Equal(495UL, restored.Tick);
        Assert.Equal(captured, Hex(Digest(in restored)));
        Assert.Equal(capturedState, restored.AirframeState);
        Assert.Equal(capturedState.Engine, restored.AirframeState.Engine);
        Assert.Equal(capturedState.Control, restored.AirframeState.Control);
        SimSnapshot restoredSnapshot = SimWorld.CaptureSnapshot(in restored);
        Assert.Equal(19u, restoredSnapshot.Header.SchemaVersion);
        Assert.Equal(header.RngStateHash, restoredSnapshot.Header.RngStateHash);
        Assert.Equal(captured, Hex(Digest(in restored)));

        // A schema-19 world with a different engine history is overwritten completely, fractions included.
        SimWorld otherHistory = SimWorld.CreateFlight(Dt, 1, 16, 16, assets, B2Key, AtmosphereKey, initial);
        SimWorld.AdvanceSteps(ref otherHistory, DryInput, 100, Dt);
        Assert.NotEqual(captured, Hex(Digest(in otherHistory)));
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref otherHistory));
        Assert.Equal(495UL, otherHistory.Tick);
        Assert.Equal(captured, Hex(Digest(in otherHistory)));
        Assert.Equal(capturedState, otherHistory.AirframeState);
        Assert.Equal(capturedState.Engine, otherHistory.AirframeState.Engine);

        SimWorld clone = SimWorld.CreateFlight(Dt, 0, 16, 16, assets, B2Key, AtmosphereKey, initial);
        SimWorld.CloneForScratch(in world, ref clone);
        Assert.Equal(captured, Hex(Digest(in clone)));
        Assert.Equal(capturedState, clone.AirframeState);

        // Schema isolation: a schema-19 single-body snapshot is never accepted by a multi-body world.
        SimWorld freshMulti = SimWorld.CreateMultiBody(Dt, 0UL, 8, 64, assets.ConfigSetHash);
        Assert.Equal(18u, SimWorld.CaptureSnapshot(in freshMulti).Header.SchemaVersion);
        Assert.False(SimWorld.TryRestoreSnapshot(in snapshot, ref freshMulti));
        Assert.Equal(0UL, freshMulti.Tick);

        var continuation = new (PlayerInput Input, int Steps)[] { (AbPitchInput, 60), (DryPitchInput, 45), (AbInput, 30) };
        foreach ((PlayerInput input, int steps) in continuation)
        {
            SimWorld.AdvanceSteps(ref world, input, steps, Dt);
            SimWorld.AdvanceSteps(ref restored, input, steps, Dt);
            SimWorld.AdvanceSteps(ref otherHistory, input, steps, Dt);
            SimWorld.AdvanceSteps(ref clone, input, steps, Dt);
            string digest = Hex(Digest(in world));
            Assert.Equal(digest, Hex(Digest(in restored)));
            Assert.Equal(digest, Hex(Digest(in otherHistory)));
            Assert.Equal(digest, Hex(Digest(in clone)));
        }

        Assert.Equal(630UL, world.Tick);
        Assert.Equal(630UL, restored.Tick);
        Assert.Equal(630UL, otherHistory.Tick);
        Assert.Equal(630UL, clone.Tick);
        string singleFinal = Hex(Digest(in world));
        Assert.NotEqual(captured, singleFinal);
        FlightState singleFinalState = world.AirframeState;
        Assert.True(singleFinalState.Engine.Initialized);
        Assert.True(singleFinalState.Engine.AbPowerFrac > 0.30);
        Assert.InRange(singleFinalState.Engine.AbPowerFrac, 0.0, 1.0);
        Assert.True(singleFinalState.Engine.DryPowerFrac > 0.60);
        Assert.True(singleFinalState.FuelBurnedKg > capturedState.FuelBurnedKg);
        Assert.True(FuelCapacityKg - singleFinalState.FuelBurnedKg > 0.0);
        Assert.Equal(singleFinalState, clone.AirframeState);

        // --- multi-body B2: dual-regime snapshot schema 20 with per-entity engine fractions ---
        SimWorld multi = SimWorld.CreateMultiBody(Dt, 3003UL, 8, 64, assets.ConfigSetHash);
        (EntityHandle lead, EntityHandle wing) = SpawnB2Pair(assets, multi);
        AdvanceMulti(ref multi, lead, wing, MultiWarmupPhases);
        AdvanceMulti(ref multi, lead, wing, MultiFlightPhases);
        Assert.Equal(495UL, multi.Tick);

        FlightState leadState = StateOf(multi, lead);
        FlightState wingState = StateOf(multi, wing);
        Assert.True(leadState.Engine.Initialized && wingState.Engine.Initialized);
        Assert.InRange(leadState.Engine.AbPowerFrac, 0.10, 0.60);
        Assert.InRange(wingState.Engine.AbPowerFrac, 0.05, 0.35);
        Assert.InRange(leadState.Engine.DryPowerFrac, 0.50, 0.90);
        Assert.InRange(wingState.Engine.DryPowerFrac, 0.65, 0.95);
        Assert.True(leadState.FuelBurnedKg > CombatFuelBurnedKg && wingState.FuelBurnedKg > CombatFuelBurnedKg);

        string multiCaptured = Hex(Digest(in multi));
        SimSnapshot multiSnapshot = SimWorld.CaptureSnapshot(in multi);
        SimSnapshotHeader multiHeader = multiSnapshot.Header;
        Assert.Equal(20u, multiHeader.SchemaVersion);
        Assert.Equal(ExpectedBuildId, multiHeader.BuildId);
        Assert.Equal(495UL, multiHeader.Tick);
        Assert.Equal(assets.ConfigSetHash, multiHeader.ConfigSetHash);
        Assert.Equal(multiCaptured, Hex(Digest(in multi)));

        // Documented schema-20 bootstrap: restore into an empty multi-body world (schema 18 -> 20).
        SimWorld bootstrap = SimWorld.CreateMultiBody(Dt, 0UL, 8, 64, assets.ConfigSetHash);
        Assert.Equal(18u, SimWorld.CaptureSnapshot(in bootstrap).Header.SchemaVersion);
        Assert.True(SimWorld.TryRestoreSnapshot(in multiSnapshot, ref bootstrap));
        Assert.Equal(495UL, bootstrap.Tick);
        Assert.Equal(multiCaptured, Hex(Digest(in bootstrap)));
        Assert.Equal(20u, SimWorld.CaptureSnapshot(in bootstrap).Header.SchemaVersion);
        Assert.Equal(leadState, StateOf(bootstrap, lead));
        Assert.Equal(wingState, StateOf(bootstrap, wing));
        Assert.Equal(leadState.Engine, StateOf(bootstrap, lead).Engine);
        Assert.Equal(wingState.Engine, StateOf(bootstrap, wing).Engine);

        // A populated schema-20 world with a different dual-regime history is restored over completely.
        SimWorld otherMulti = SimWorld.CreateMultiBody(Dt, 3003UL, 8, 64, assets.ConfigSetHash);
        (EntityHandle otherLead, EntityHandle otherWing) = SpawnB2Pair(assets, otherMulti);
        var otherPhases = new (PlayerInput LeadInput, PlayerInput WingInput, int Steps)[] { (DryInput, WingAbInput, 120) };
        AdvanceMulti(ref otherMulti, otherLead, otherWing, otherPhases);
        Assert.Equal(120UL, otherMulti.Tick);
        Assert.Equal(20u, SimWorld.CaptureSnapshot(in otherMulti).Header.SchemaVersion);
        Assert.NotEqual(multiCaptured, Hex(Digest(in otherMulti)));
        Assert.True(SimWorld.TryRestoreSnapshot(in multiSnapshot, ref otherMulti));
        Assert.Equal(495UL, otherMulti.Tick);
        Assert.Equal(multiCaptured, Hex(Digest(in otherMulti)));
        Assert.Equal(leadState, StateOf(otherMulti, lead));
        Assert.Equal(wingState, StateOf(otherMulti, wing));

        SimWorld multiClone = SimWorld.CreateMultiBody(Dt, 0UL, 8, 64, assets.ConfigSetHash);
        SimWorld.CloneForScratch(in multi, ref multiClone);
        Assert.Equal(multiCaptured, Hex(Digest(in multiClone)));
        Assert.Equal(20u, SimWorld.CaptureSnapshot(in multiClone).Header.SchemaVersion);
        Assert.Equal(leadState, StateOf(multiClone, lead));
        Assert.Equal(wingState, StateOf(multiClone, wing));

        // Schema isolation: a schema-20 multi-body snapshot is never accepted by a single-body world.
        SimWorld freshSingle = SimWorld.CreateFlight(Dt, 0, 16, 16, assets, B2Key, AtmosphereKey, initial);
        Assert.Equal(19u, SimWorld.CaptureSnapshot(in freshSingle).Header.SchemaVersion);
        Assert.False(SimWorld.TryRestoreSnapshot(in multiSnapshot, ref freshSingle));
        Assert.Equal(0UL, freshSingle.Tick);

        var multiContinuation = new (PlayerInput LeadInput, PlayerInput WingInput, int Steps)[]
        {
            (AbInput, WingAbInput, 45), (DryPitchInput, WingDryPitchInput, 45), (AbPitchInput, WingAbPitchInput, 30),
        };
        foreach ((PlayerInput leadInput, PlayerInput wingInput, int steps) in multiContinuation)
        {
            ApplyInputs(multi, lead, wing, leadInput, wingInput);
            ApplyInputs(bootstrap, lead, wing, leadInput, wingInput);
            ApplyInputs(otherMulti, lead, wing, leadInput, wingInput);
            ApplyInputs(multiClone, lead, wing, leadInput, wingInput);
            SimWorld.AdvanceSteps(ref multi, default, steps, Dt);
            SimWorld.AdvanceSteps(ref bootstrap, default, steps, Dt);
            SimWorld.AdvanceSteps(ref otherMulti, default, steps, Dt);
            SimWorld.AdvanceSteps(ref multiClone, default, steps, Dt);
            string digest = Hex(Digest(in multi));
            Assert.Equal(digest, Hex(Digest(in bootstrap)));
            Assert.Equal(digest, Hex(Digest(in otherMulti)));
            Assert.Equal(digest, Hex(Digest(in multiClone)));
        }

        Assert.Equal(615UL, multi.Tick);
        Assert.Equal(615UL, bootstrap.Tick);
        Assert.Equal(615UL, otherMulti.Tick);
        Assert.Equal(615UL, multiClone.Tick);
        string multiFinal = Hex(Digest(in multi));
        Assert.NotEqual(multiCaptured, multiFinal);
        FlightState finalLead = StateOf(multi, lead);
        FlightState finalWing = StateOf(multi, wing);
        Assert.True(finalLead.Engine.AbPowerFrac > 0.30);
        Assert.True(finalWing.Engine.AbPowerFrac > 0.15);
        Assert.True(finalLead.Engine.DryPowerFrac > 0.60);
        Assert.True(finalWing.Engine.DryPowerFrac > 0.70);
        Assert.True(finalLead.FuelBurnedKg > leadState.FuelBurnedKg);
        Assert.True(finalWing.FuelBurnedKg > wingState.FuelBurnedKg);
        Assert.Equal(finalLead, StateOf(multiClone, lead));
        Assert.Equal(finalWing, StateOf(multiClone, wing));
        Assert.NotEqual(singleFinal, multiFinal);
    }

    // ---- helpers ------------------------------------------------------------------------------

    private static string B2FixturePath() => Path.Combine(AppContext.BaseDirectory, "B2Fixtures", "f16a_supersonic.yaml");

    private static string AtmosphereFixturePath() => Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml");

    private static (AirframeDefinition Definition, SimDefSet Set) LoadB2()
    {
        byte[] pack = ConfigBaker.Bake(File.ReadAllText(B2FixturePath()));
        byte[] atmosphere = ConfigBaker.Bake(File.ReadAllText(AtmosphereFixturePath()));
        SimDefSet set = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            [B2Key] = pack,
            [AtmosphereKey] = atmosphere,
        });
        return (set.Airframes[B2Key], set);
    }

    // Pinned combat loading at 5000 m: 9300 kg gross (7300 kg dry + 2000 kg remaining fuel), supersonic north (+Y).
    private static FlightState CombatInitial() =>
        new(new Vec3d(0, 0, 5000), new Vec3d(0, 420, 0), FrameRotation.BodyToWorld(0, 0, 0), default) { FuelBurnedKg = CombatFuelBurnedKg };

    private static (EntityHandle Lead, EntityHandle Wing) SpawnB2Pair(SimDefSet assets, SimWorld world)
    {
        EntityHandle lead = world.SpawnAirframe(assets, B2Key, AtmosphereKey, null, CombatInitial(), faction: 1);
        FlightState wingInitial = new(new Vec3d(60, 1200, 5100), new Vec3d(0, 435, 0), FrameRotation.BodyToWorld(0, 0, 0), default)
        {
            FuelBurnedKg = CombatFuelBurnedKg,
        };
        EntityHandle wing = world.SpawnAirframe(assets, B2Key, AtmosphereKey, null, in wingInitial, faction: 2);
        return (lead, wing);
    }

    private static void AdvanceSingle(ref SimWorld world, (PlayerInput Input, int Steps)[] phases)
    {
        foreach ((PlayerInput input, int steps) in phases)
        {
            SimWorld.AdvanceSteps(ref world, input, steps, Dt);
        }
    }

    private static void AdvanceMulti(ref SimWorld world, EntityHandle lead, EntityHandle wing,
        (PlayerInput LeadInput, PlayerInput WingInput, int Steps)[] phases)
    {
        foreach ((PlayerInput leadInput, PlayerInput wingInput, int steps) in phases)
        {
            ApplyInputs(world, lead, wing, leadInput, wingInput);
            SimWorld.AdvanceSteps(ref world, default, steps, Dt);
        }
    }

    private static void ApplyInputs(SimWorld world, EntityHandle lead, EntityHandle wing, PlayerInput leadInput, PlayerInput wingInput)
    {
        world.SetAirframeInput(lead, leadInput);
        world.SetAirframeInput(wing, wingInput);
    }

    private static FlightState StateOf(SimWorld world, EntityHandle handle)
    {
        Assert.True(world.TryGetAirframeState(handle, out FlightState state, out _), "Expected a live B2 airframe state.");
        return state;
    }

    private static double MassKg(in FlightState state) => EmptyMassKg + (FuelCapacityKg - state.FuelBurnedKg);

    private static double MachAt(in FlightState state, AtmosphereService atmosphere, double simTimeS)
    {
        AtmosphereSample air = atmosphere.Sample(state.PositionM, simTimeS);
        double speed = Math.Sqrt((state.VelocityMps.X * state.VelocityMps.X) + (state.VelocityMps.Y * state.VelocityMps.Y) +
            (state.VelocityMps.Z * state.VelocityMps.Z));
        return air.SpeedOfSoundMps > 1e-9 ? speed / air.SpeedOfSoundMps : 0.0;
    }

    private static Vec3d RearObserver(in FlightState state) =>
        new(state.PositionM.X, state.PositionM.Y - RearObserverRangeM, state.PositionM.Z);

    private static Vec3d NozzlePosition(in FlightState state, AirframeDefinition definition)
    {
        Vec3d forward = FrameRotation.Rotate(state.BodyToWorld, new Vec3d(1, 0, 0));
        double halfLength = definition.ThermalSource!.Value.LengthM * 0.5;
        return new(
            state.PositionM.X - (forward.X * halfLength),
            state.PositionM.Y - (forward.Y * halfLength),
            state.PositionM.Z - (forward.Z * halfLength));
    }

    private static void AssertLiveThermalProfile(ThermalSourceProfile profile, in FlightState state, AirframeDefinition definition)
    {
        Assert.True(profile.EnginePowerDriven);
        Assert.False(profile.EngineNoFuel);
        Assert.Equal(definition.ThermalSource!.Value.AfterburnerOn, profile.AfterburnerOn);
        Assert.Equal(state.Engine.DryPowerFrac, profile.EngineDryPowerFrac, 12);
        Assert.Equal(state.Engine.AbPowerFrac, profile.EngineAbPowerFrac, 12);
    }

    private static string[] AeroTermCoefficients(string yaml)
    {
        var coefficients = new List<string>();
        const string prefix = "    - coefficient: ";
        foreach (string line in yaml.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.StartsWith(prefix, StringComparison.Ordinal))
            {
                coefficients.Add(line[prefix.Length..]);
            }
        }

        return coefficients.ToArray();
    }

    private static byte[] Digest(in SimWorld world)
    {
        var digest = new byte[32];
        SimWorld.ComputeStateHash(in world, digest);
        return digest;
    }

    private static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexString(bytes);

    private static OpticalEnvironment NightEnvironment(SimDefSet assets) => new()
    {
        Atmosphere = assets.Atmospheres[AtmosphereKey],
        SunDirectionWorld = new Vec3d(0, 0, -1),
    };

    // Reconstructs the runtime profile exactly as SimWorld.BuildRadiantScene does from the live
    // state, so the real scene can be compared against the engine-driven oracle. Mirrors
    // EoIrLiveCouplingTests.LiveProfile, against the B2 asset's own thermal template.
    private static ThermalSourceProfile LiveProfile(AirframeDefinition definition, in FlightState state,
        AtmosphereService atmosphere, double simTimeS, double throttleLin)
    {
        ThermalSourceProfile template = definition.ThermalSource!.Value;
        AtmosphereSample air = atmosphere.Sample(state.PositionM, simTimeS);
        double pressure = air.DensityKgM3 * 287.05287 * air.TemperatureK;
        double speed = Math.Sqrt((state.VelocityMps.X * state.VelocityMps.X) + (state.VelocityMps.Y * state.VelocityMps.Y) +
            (state.VelocityMps.Z * state.VelocityMps.Z));
        double mach = air.SpeedOfSoundMps > 1e-9 ? speed / air.SpeedOfSoundMps : 0.0;
        ThermalSourceProfile profile = template with
        {
            PositionM = state.PositionM,
            VelocityMps = state.VelocityMps,
            BodyToWorld = state.BodyToWorld,
            AmbientTemperatureK = air.TemperatureK,
            AmbientPressurePa = pressure,
            Mach = mach,
            ThrottleLin = Math.Clamp(throttleLin, 0.0, 1.0),
            AfterburnerOn = template.AfterburnerOn,
        };
        if (definition.HasDualRegimePropulsion)
        {
            bool hasFuel = definition.Fuel is { } tank && Math.Max(tank.CapacityKg - state.FuelBurnedKg, 0.0) > 0.0;
            profile = profile with
            {
                EnginePowerDriven = true,
                EngineDryPowerFrac = state.Engine.DryPowerFrac,
                EngineAbPowerFrac = state.Engine.AbPowerFrac,
                EngineNoFuel = !hasFuel,
            };
        }

        return profile;
    }

    private static RadiantPrimitive[] Evaluate(ThermalSourceProfile profile, Vec3d observer)
    {
        Span<RadiantPrimitive> buffer = stackalloc RadiantPrimitive[ThermalSignatureModel.MaxPrimitivesPerSource];
        int count = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in profile), observer, buffer);
        Assert.InRange(count, 0, buffer.Length);
        return buffer[..count].ToArray();
    }

    // Both B2 aircraft in the multi-body pair emit a nozzle, plume and skin primitive (three each,
    // in entity order); the lead's plume sits within a few metres of its own position while the
    // wingman is more than a kilometre away, so the lead's plume is unambiguous.
    private static RadiantPrimitive[] ExpectedPairScene(AirframeDefinition definition, in FlightState leadState, in FlightState wingState,
        AtmosphereService atmosphere, double simTimeS, double leadThrottleLin, double wingThrottleLin, Vec3d observer)
    {
        ThermalSourceProfile leadProfile = LiveProfile(definition, in leadState, atmosphere, simTimeS, leadThrottleLin);
        ThermalSourceProfile wingProfile = LiveProfile(definition, in wingState, atmosphere, simTimeS, wingThrottleLin);
        return [.. Evaluate(leadProfile, observer), .. Evaluate(wingProfile, observer)];
    }

    private static RadiantPrimitive FindLeadPlume(RadiantPrimitive[] primitives, in FlightState leadState)
    {
        double leadX = leadState.PositionM.X;
        double leadY = leadState.PositionM.Y;
        RadiantPrimitive[] matches = Array.FindAll(primitives,
            primitive => !primitive.IsOpaqueSolid &&
                Math.Abs(primitive.PositionM.X - leadX) <= 100.0 &&
                Math.Abs(primitive.PositionM.Y - leadY) <= 100.0);
        Assert.NotEmpty(matches);
        SpectralBandValues total = default;
        double totalArea = 0.0;
        for (int i = 0; i < matches.Length; i++)
        {
            SpectralBandValues v = matches[i].IntensitiesWsr;
            for (int b = 0; b < 6; b++)
            {
                total[b] += v[b];
            }

            totalArea += matches[i].ProjectedAreaM2;
        }

        return matches[0] with { ProjectedAreaM2 = totalArea, IntensitiesWsr = total };
    }

    private static RadiantPrimitive FindOpaque(RadiantPrimitive[] primitives, Vec3d positionM) =>
        Assert.Single(primitives, primitive => primitive.IsOpaqueSolid &&
            Math.Abs(primitive.PositionM.X - positionM.X) <= 1e-9 &&
            Math.Abs(primitive.PositionM.Y - positionM.Y) <= 1e-9 &&
            Math.Abs(primitive.PositionM.Z - positionM.Z) <= 1e-9);

    private static void ComparePrimitives(RadiantPrimitive[] expected, RadiantPrimitive[] actual, double relativeTolerance)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int index = 0; index < expected.Length; index++)
        {
            Assert.Equal(expected[index].IsOpaqueSolid, actual[index].IsOpaqueSolid);
            Assert.Equal(expected[index].PositionM.X, actual[index].PositionM.X, 9);
            Assert.Equal(expected[index].PositionM.Y, actual[index].PositionM.Y, 9);
            Assert.Equal(expected[index].PositionM.Z, actual[index].PositionM.Z, 9);
            Assert.Equal(expected[index].ProjectedAreaM2, actual[index].ProjectedAreaM2, 9);
            foreach (SpectralBand band in new[]
                     { SpectralBand.Uvc, SpectralBand.NearUv, SpectralBand.Swir, SpectralBand.MwirCont, SpectralBand.MwirPlume, SpectralBand.Lwir })
            {
                double want = expected[index].GetIntensityWsr(band);
                double got = actual[index].GetIntensityWsr(band);
                Assert.True(Math.Abs(want - got) <= relativeTolerance * Math.Max(1.0, Math.Abs(want)),
                    $"primitive[{index}] {(actual[index].IsOpaqueSolid ? "opaque" : "plume")} {band}: expected {want:R}, got {got:R}.");
            }
        }
    }

    // Captures the real private SimWorld.BuildRadiantScene output without touching world state,
    // following EoIrLiveCouplingTests: the radiant scene builder is internal to SimWorld and has
    // no public test seam, so the existing contract suite invokes it reflectively.
    private static RadiantPrimitive[] CaptureRadiantScene(SimWorld world, Vec3d receiverPosM, double simTimeS,
        OpticalEnvironment environment)
    {
        MethodInfo build = typeof(SimWorld).GetMethod("BuildRadiantScene", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("SimWorld.BuildRadiantScene was not found.");
        object?[] arguments = [7, receiverPosM, simTimeS, environment];
        int count = (int)(build.Invoke(world, arguments)
            ?? throw new InvalidOperationException("SimWorld.BuildRadiantScene returned null."));
        FieldInfo scratchField = typeof(SimWorld).GetField("eoIrPrimitiveScratch", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("SimWorld.eoIrPrimitiveScratch was not found.");
        var scratch = (RadiantPrimitive[])(scratchField.GetValue(world)
            ?? throw new InvalidOperationException("The world's EO/IR primitive scratch buffer is not allocated."));
        Assert.InRange(count, 0, scratch.Length);
        return scratch.AsSpan(0, count).ToArray();
    }
}
