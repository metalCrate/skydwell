using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

/// <summary>
/// Phase 4B physical DIRCM kernel tests. The tests here cover the full kill chain of
/// EOIR_GUARDRAILS C-03 / EOIR_SPECIF_01 section 5.4 without any world or entity state: the
/// kernel is driven only by an external <see cref="DircmCue"/> and the shared
/// <see cref="OpticalEnvironment"/>. Lamp/reticle seeker interactions live at the bottom of
/// this file and consume beams through <see cref="IrSeekerKernel"/>.
/// </summary>
public sealed class DircmTests
{
    private const double Dt = 0.01;
    private const double Divergence = 0.002;
    private static readonly Quatd IdentityMount = new(0.0, 0.0, 0.0, 1.0);
    private static readonly Vec3d TurretOrigin = new(0.0, 0.0, 1000.0);
    private static readonly Vec3d ForwardWorld = new(1.0, 0.0, 0.0);

    // ------------------------------------------------------------------ spec validation

    [Fact]
    public void SpecValidateAcceptsValidLampAndLaserAndRejectsInvalidValues()
    {
        // Defaults are a valid shape except that an ArcLamp default has zero modulation frequency, which is invalid.
        Assert.Throws<ArgumentOutOfRangeException>(() => new DircmSpec().Validate());

        var validLamp = new DircmSpec { Kind = DircmKind.ArcLamp, ModulationFrequencyHz = 40.0 };
        validLamp.Validate();
        Assert.Equal(DircmKind.ArcLamp, validLamp.Kind);
        Assert.Equal(SpectralBandMask.Swir | SpectralBandMask.MwirCont, validLamp.EmissionBands);
        Assert.Equal(1000.0, validLamp.PowerW);
        Assert.Equal(0.002, validLamp.DivergenceRad);
        Assert.Equal(0.0004, validLamp.JitterSigmaRad);
        Assert.Equal(0.05, validLamp.JitterCorrelationTimeS);
        Assert.Equal(3.0, validLamp.MaxSlewRateRadps);
        Assert.Equal(Math.PI, validLamp.ModulationPhaseOffsetRad);

        new DircmSpec { Kind = DircmKind.Laser, EmissionBands = SpectralBandMask.MwirCont, PowerW = 5.0, ModulationFrequencyHz = 0.0 }.Validate();
        new DircmSpec { Kind = DircmKind.Laser }.Validate();
        new DircmSpec { Kind = DircmKind.ArcLamp, ModulationFrequencyHz = 1e-6, JitterSigmaRad = 0.0 }.Validate();
        new DircmSpec { Kind = DircmKind.ArcLamp, EmissionBands = SpectralBandMask.AllRadiometric, ModulationFrequencyHz = 10.0, AzimuthMinRad = -Math.PI, AzimuthMaxRad = Math.PI, ElevationMinRad = -Math.PI / 2.0, ElevationMaxRad = Math.PI / 2.0 }.Validate();
        new DircmSpec { Kind = DircmKind.Laser, EmissionBands = SpectralBandMask.Uvc, JitterSigmaRad = 0.0 }.Validate();

        var invalid = new List<(string Name, DircmSpec Spec)>
        {
            ("undefined kind", new DircmSpec { Kind = (DircmKind)2, ModulationFrequencyHz = 40.0 }),
            ("kind 255", new DircmSpec { Kind = (DircmKind)255, ModulationFrequencyHz = 40.0 }),
            ("empty emission mask", new DircmSpec { EmissionBands = SpectralBandMask.None, ModulationFrequencyHz = 40.0 }),
            ("laser line 1064 emission", new DircmSpec { EmissionBands = SpectralBandMask.Laser1064, ModulationFrequencyHz = 40.0 }),
            ("laser line 1540 emission", new DircmSpec { EmissionBands = SpectralBandMask.Laser1540, ModulationFrequencyHz = 40.0 }),
            ("laser line 10600 emission", new DircmSpec { EmissionBands = SpectralBandMask.Laser10600, ModulationFrequencyHz = 40.0 }),
            ("radiometric plus laser emission", new DircmSpec { EmissionBands = SpectralBandMask.MwirCont | SpectralBandMask.Laser10600, ModulationFrequencyHz = 40.0 }),
            ("all incl lasers emission", new DircmSpec { EmissionBands = SpectralBandMask.All, ModulationFrequencyHz = 40.0 }),
            ("undefined emission flag", new DircmSpec { EmissionBands = (SpectralBandMask)(1 << 14), ModulationFrequencyHz = 40.0 }),
            ("out-of-range emission flag", new DircmSpec { EmissionBands = SpectralBandMask.MwirCont | (SpectralBandMask)(1 << 15), ModulationFrequencyHz = 40.0 }),
            ("zero power", new DircmSpec { PowerW = 0.0, ModulationFrequencyHz = 40.0 }),
            ("negative power", new DircmSpec { PowerW = -1.0, ModulationFrequencyHz = 40.0 }),
            ("NaN power", new DircmSpec { PowerW = double.NaN, ModulationFrequencyHz = 40.0 }),
            ("infinite power", new DircmSpec { PowerW = double.PositiveInfinity, ModulationFrequencyHz = 40.0 }),
            ("zero divergence", new DircmSpec { DivergenceRad = 0.0, ModulationFrequencyHz = 40.0 }),
            ("negative divergence", new DircmSpec { DivergenceRad = -0.001, ModulationFrequencyHz = 40.0 }),
            ("NaN divergence", new DircmSpec { DivergenceRad = double.NaN, ModulationFrequencyHz = 40.0 }),
            ("infinite divergence", new DircmSpec { DivergenceRad = double.PositiveInfinity, ModulationFrequencyHz = 40.0 }),
            ("negative jitter sigma", new DircmSpec { JitterSigmaRad = -1e-6, ModulationFrequencyHz = 40.0 }),
            ("NaN jitter sigma", new DircmSpec { JitterSigmaRad = double.NaN, ModulationFrequencyHz = 40.0 }),
            ("infinite jitter sigma", new DircmSpec { JitterSigmaRad = double.PositiveInfinity, ModulationFrequencyHz = 40.0 }),
            ("zero correlation time", new DircmSpec { JitterCorrelationTimeS = 0.0, ModulationFrequencyHz = 40.0 }),
            ("negative correlation time", new DircmSpec { JitterCorrelationTimeS = -0.05, ModulationFrequencyHz = 40.0 }),
            ("NaN correlation time", new DircmSpec { JitterCorrelationTimeS = double.NaN, ModulationFrequencyHz = 40.0 }),
            ("infinite correlation time", new DircmSpec { JitterCorrelationTimeS = double.PositiveInfinity, ModulationFrequencyHz = 40.0 }),
            ("zero slew rate", new DircmSpec { MaxSlewRateRadps = 0.0, ModulationFrequencyHz = 40.0 }),
            ("negative slew rate", new DircmSpec { MaxSlewRateRadps = -3.0, ModulationFrequencyHz = 40.0 }),
            ("NaN slew rate", new DircmSpec { MaxSlewRateRadps = double.NaN, ModulationFrequencyHz = 40.0 }),
            ("infinite slew rate", new DircmSpec { MaxSlewRateRadps = double.PositiveInfinity, ModulationFrequencyHz = 40.0 }),
            ("azimuth bounds equal", new DircmSpec { AzimuthMinRad = 0.2, AzimuthMaxRad = 0.2, ModulationFrequencyHz = 40.0 }),
            ("azimuth bounds inverted", new DircmSpec { AzimuthMinRad = Math.PI / 3.0, AzimuthMaxRad = -Math.PI / 3.0, ModulationFrequencyHz = 40.0 }),
            ("azimuth min below -pi", new DircmSpec { AzimuthMinRad = -Math.PI - 0.01, ModulationFrequencyHz = 40.0 }),
            ("azimuth max above pi", new DircmSpec { AzimuthMaxRad = Math.PI + 0.01, ModulationFrequencyHz = 40.0 }),
            ("azimuth min NaN", new DircmSpec { AzimuthMinRad = double.NaN, ModulationFrequencyHz = 40.0 }),
            ("azimuth max infinite", new DircmSpec { AzimuthMaxRad = double.PositiveInfinity, ModulationFrequencyHz = 40.0 }),
            ("elevation bounds equal", new DircmSpec { ElevationMinRad = 0.1, ElevationMaxRad = 0.1, ModulationFrequencyHz = 40.0 }),
            ("elevation bounds inverted", new DircmSpec { ElevationMinRad = Math.PI / 3.0, ElevationMaxRad = -Math.PI / 6.0, ModulationFrequencyHz = 40.0 }),
            ("elevation min below -pi/2", new DircmSpec { ElevationMinRad = -(Math.PI / 2.0) - 0.01, ModulationFrequencyHz = 40.0 }),
            ("elevation max above pi/2", new DircmSpec { ElevationMaxRad = (Math.PI / 2.0) + 0.01, ModulationFrequencyHz = 40.0 }),
            ("elevation min NaN", new DircmSpec { ElevationMinRad = double.NaN, ModulationFrequencyHz = 40.0 }),
            ("elevation max infinite", new DircmSpec { ElevationMaxRad = double.PositiveInfinity, ModulationFrequencyHz = 40.0 }),
            ("lamp zero modulation", new DircmSpec { Kind = DircmKind.ArcLamp, ModulationFrequencyHz = 0.0 }),
            ("lamp negative modulation", new DircmSpec { Kind = DircmKind.ArcLamp, ModulationFrequencyHz = -40.0 }),
            ("lamp NaN modulation", new DircmSpec { Kind = DircmKind.ArcLamp, ModulationFrequencyHz = double.NaN }),
            ("lamp infinite modulation", new DircmSpec { Kind = DircmKind.ArcLamp, ModulationFrequencyHz = double.PositiveInfinity }),
            ("laser nonzero modulation", new DircmSpec { Kind = DircmKind.Laser, ModulationFrequencyHz = 40.0 }),
            ("laser negative modulation", new DircmSpec { Kind = DircmKind.Laser, ModulationFrequencyHz = -1.0 }),
            ("laser NaN modulation", new DircmSpec { Kind = DircmKind.Laser, ModulationFrequencyHz = double.NaN }),
            ("NaN phase offset", new DircmSpec { ModulationFrequencyHz = 40.0, ModulationPhaseOffsetRad = double.NaN }),
            ("infinite phase offset", new DircmSpec { ModulationFrequencyHz = 40.0, ModulationPhaseOffsetRad = double.PositiveInfinity }),
        };

        foreach ((string name, DircmSpec spec) in invalid)
        {
            ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => spec.Validate());
            Assert.False(string.IsNullOrEmpty(error.Message), name);
        }

        // Invalid specs are also rejected at kernel entry points.
        var bad = new DircmSpec { Kind = DircmKind.ArcLamp, ModulationFrequencyHz = 0.0 };
        Assert.Throws<ArgumentOutOfRangeException>(() => DircmKernel.InitializeState(bad, 1UL));
        OpticalEnvironment environment = CreateEnvironment();
        Assert.Throws<ArgumentOutOfRangeException>(() => DircmKernel.Evaluate(bad, default, default, TurretOrigin, IdentityMount, environment, 0.0, Dt, out _, out _, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => DircmKernel.ValidateState(default, bad));
    }

    // ------------------------------------------------------------------ cue validation

    [Fact]
    public void MalformedValidCueIsRejectedWhileStoredEngagementContinues()
    {
        DircmSpec spec = CreateLamp();
        OpticalEnvironment environment = CreateEnvironment();
        DircmState initial = DircmKernel.InitializeState(spec, 17UL);

        // Invalid fields on a Valid-flagged cue are rejected while idle and leave the state idle.
        var malformed = new List<(string Name, DircmCue Cue)>
        {
            ("NaN direction", Cue(new Vec3d(double.NaN, 0.0, 0.0))),
            ("infinite direction", Cue(new Vec3d(1.0, 0.0, double.PositiveInfinity))),
            ("zero direction", Cue(new Vec3d(0.0, 0.0, 0.0))),
            ("zero range", Cue(ForwardWorld, rangeM: 0.0)),
            ("negative range", Cue(ForwardWorld, rangeM: -10.0)),
            ("NaN range", Cue(ForwardWorld, rangeM: double.NaN)),
            ("infinite range", Cue(ForwardWorld, rangeM: double.PositiveInfinity)),
            ("dome cosine above one", Cue(ForwardWorld, domeCosine: 1.0001)),
            ("dome cosine negative", Cue(ForwardWorld, domeCosine: -0.01)),
            ("dome cosine NaN", Cue(ForwardWorld, domeCosine: double.NaN)),
            ("undefined passband flag", Cue(ForwardWorld, passband: (SpectralBandMask)(1 << 15))),
            ("out-of-range passband flag", Cue(ForwardWorld, passband: SpectralBandMask.MwirCont | (SpectralBandMask)(1 << 14))),
        };

        foreach ((string name, DircmCue badCue) in malformed)
        {
            bool badValid = DircmKernel.Evaluate(spec, in initial, in badCue, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState next, out DircmBeam beam, out DircmDiagnostics diagnostics);
            Assert.False(badValid, name);
            Assert.False(beam.Valid, name);
            Assert.False(diagnostics.CueAccepted, name);
            Assert.True(diagnostics.CueRejected, name);
            Assert.True(diagnostics.CueRejectedInvalidFields, name);
            Assert.False(diagnostics.CueIgnoredCompetingToken, name);
            Assert.False(diagnostics.CueReleased, name);
            Assert.False(diagnostics.Engaged, name);
            Assert.False(next.Engaged, name);
            Assert.Equal(0u, next.ActiveCueToken);
            Assert.Equal(0.0, next.CueRangeM);
            Assert.Equal(default, next.CueDirectionWorld);
            Assert.Equal(SpectralBandMask.None, next.CuePassband);
            Assert.Equal(0.0, next.CueDomeCosineAlpha);
            Assert.NotEqual(initial.JitterRngState0, next.JitterRngState0); // jitter RNG advances every tick, even when idle
            Assert.True(next.JitterRngState1 != 0UL);
            AssertAllBandsZero(beam.OnDomeIrradianceWm2);
            Assert.Equal(0.0, diagnostics.OnDomeIrradianceTotalWm2);
            Assert.Equal(0.0, diagnostics.PathTransmittanceLin);
            Assert.False(diagnostics.PathEvaluated);
            Assert.False(diagnostics.InFieldOfRegard);
            Assert.False(diagnostics.SpectralOverlap);
            Assert.Equal(SpectralBandMask.None, diagnostics.EffectiveEmissionBands);
            DircmKernel.ValidateState(next, spec);
            AssertFiniteProperties(next);
            AssertFiniteProperties(beam);
            AssertFiniteProperties(diagnostics);
        }

        // A valid cue with a non-unit direction is normalized on acceptance.
        DircmCue nonUnit = Cue(new Vec3d(5.0, 0.0, 0.0), rangeM: 2000.0);
        bool accepted = DircmKernel.Evaluate(spec, in initial, in nonUnit, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState engagedState, out DircmBeam engagedBeam, out DircmDiagnostics engagedDiag);
        Assert.True(accepted);
        Assert.True(engagedDiag.CueAccepted);
        Assert.False(engagedDiag.CueRejected);
        Assert.True(engagedState.Engaged);
        Assert.Equal(new Vec3d(1.0, 0.0, 0.0), engagedState.CueDirectionWorld);
        AssertClose(1.0, Math.Sqrt((engagedBeam.DirectionWorld.X * engagedBeam.DirectionWorld.X) + (engagedBeam.DirectionWorld.Y * engagedBeam.DirectionWorld.Y) + (engagedBeam.DirectionWorld.Z * engagedBeam.DirectionWorld.Z)), 1e-14);
        DircmKernel.ValidateState(engagedState, spec);

        // A malformed Valid cue while already engaged is rejected and the stored cue keeps jamming.
        DircmCue badUpdate = Cue(new Vec3d(0.0, 1.0, 0.0), rangeM: double.NaN, token: 5u, domeCosine: 0.25);
        bool valid = DircmKernel.Evaluate(spec, in engagedState, in badUpdate, TurretOrigin, IdentityMount, in environment, Dt, Dt, out DircmState continuedState, out DircmBeam continuedBeam, out DircmDiagnostics continuedDiag);
        Assert.True(valid);
        Assert.True(continuedDiag.CueRejectedInvalidFields);
        Assert.True(continuedDiag.CueRejected);
        Assert.False(continuedDiag.CueAccepted);
        Assert.False(continuedDiag.CueReleased);
        Assert.True(continuedDiag.Engaged);
        Assert.True(continuedState.Engaged);
        Assert.Equal(engagedState.ActiveCueToken, continuedState.ActiveCueToken);
        Assert.Equal(engagedState.CueDirectionWorld, continuedState.CueDirectionWorld);
        Assert.Equal(engagedState.CueRangeM, continuedState.CueRangeM);
        Assert.Equal(engagedState.CueDomeCosineAlpha, continuedState.CueDomeCosineAlpha);
        Assert.Equal(engagedState.CuePassband, continuedState.CuePassband);
        Assert.True(continuedBeam.Valid);
        AssertClose(engagedDiag.OnDomeIrradianceTotalWm2, continuedDiag.OnDomeIrradianceTotalWm2, 1e-12);

        // Unknown passband (None) and a fully specified passband are both accepted forms; fields update.
        DircmCue passbandUpdate = Cue(new Vec3d(1.0, 0.0, 0.0), rangeM: 2500.0, passband: SpectralBandMask.MwirCont, token: 5u);
        valid = DircmKernel.Evaluate(spec, in continuedState, in passbandUpdate, TurretOrigin, IdentityMount, in environment, 2.0 * Dt, Dt, out DircmState updatedState, out DircmBeam updatedBeam, out DircmDiagnostics updatedDiag);
        Assert.True(valid);
        Assert.True(updatedDiag.CueAccepted);
        Assert.Equal(SpectralBandMask.MwirCont, updatedState.CuePassband);
        Assert.Equal(2500.0, updatedState.CueRangeM);
        Assert.Equal(SpectralBandMask.MwirCont, updatedDiag.EffectiveEmissionBands);
        Assert.Equal(0.0, BandValue(updatedBeam.OnDomeIrradianceWm2, SpectralBand.Swir));
        Assert.True(BandValue(updatedBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont) > 0.0);
        DircmKernel.ValidateState(updatedState, spec);

        // A release (Valid == false) clears the stored cue even if the other fields are garbage.
        var release = new DircmCue { Valid = false, DirectionWorld = new Vec3d(double.NaN, double.PositiveInfinity, 1.0), RangeM = double.NaN, DomeCosineAlpha = 7.0, CueToken = 5u };
        valid = DircmKernel.Evaluate(spec, in updatedState, in release, TurretOrigin, IdentityMount, in environment, 3.0 * Dt, Dt, out DircmState releasedState, out DircmBeam releasedBeam, out DircmDiagnostics releasedDiag);
        Assert.False(valid);
        Assert.False(releasedBeam.Valid);
        Assert.True(releasedDiag.CueReleased);
        Assert.False(releasedDiag.CueRejected);
        Assert.False(releasedDiag.CueAccepted);
        Assert.False(releasedDiag.Engaged);
        Assert.False(releasedState.Engaged);
        Assert.Equal(0u, releasedState.ActiveCueToken);
        Assert.Equal(default, releasedState.CueDirectionWorld);
        Assert.Equal(0.0, releasedState.CueRangeM);
        Assert.Equal(SpectralBandMask.None, releasedState.CuePassband);
        Assert.Equal(0.0, releasedState.CueDomeCosineAlpha);
        AssertAllBandsZero(releasedBeam.OnDomeIrradianceWm2);
        AssertFiniteProperties(releasedBeam);
        AssertFiniteProperties(releasedDiag);
        DircmKernel.ValidateState(releasedState, spec);

        // Releasing while already idle is not an error and not a transition.
        valid = DircmKernel.Evaluate(spec, in releasedState, default, TurretOrigin, IdentityMount, in environment, 4.0 * Dt, Dt, out DircmState stillIdle, out DircmBeam idleBeam, out DircmDiagnostics idleDiag);
        Assert.False(valid);
        Assert.False(idleDiag.CueReleased);
        Assert.False(idleDiag.Engaged);
        Assert.False(idleBeam.Valid);
        Assert.False(stillIdle.Engaged);
        AssertAllBandsZero(idleBeam.OnDomeIrradianceWm2);
        DircmKernel.ValidateState(stillIdle, spec);
    }

    // ------------------------------------------------------------------ zero allocation

    [Fact]
    public void EvaluateIsZeroAllocationOverWarmedTicks()
    {
        DircmSpec spec = CreateLamp(jitterSigmaRad: 0.0004);
        OpticalEnvironment environment = CreateEnvironment();
        DircmState state = DircmKernel.InitializeState(spec, 1234UL);
        DircmCue cue = Cue(ForwardWorld, rangeM: 2000.0, token: 9u);
        double simTime = 0.0;

        // Warm up JIT and every branch of the clear-air path.
        for (int i = 0; i < 64; i++)
        {
            DircmState prior = state;
            DircmKernel.Evaluate(spec, in prior, in cue, TurretOrigin, IdentityMount, in environment, simTime, Dt, out state, out _, out _);
            simTime += Dt;
        }

        int gen0Before = GC.CollectionCount(0);
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 512; i++)
        {
            DircmState prior = state;
            DircmKernel.Evaluate(spec, in prior, in cue, TurretOrigin, IdentityMount, in environment, simTime, Dt, out state, out _, out _);
            simTime += Dt;
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        int gen0 = GC.CollectionCount(0) - gen0Before;
        Assert.Equal(0L, allocated);
        Assert.Equal(0, gen0);

        // The dense-cloud branch also evaluates the optical path; it must be allocation-free too.
        var clouds = new CloudVolumeField(4);
        _ = clouds.Add(new Vec3d(-500.0, -500.0, 500.0), new Vec3d(500.0, 500.0, 620.0), 5.0e-4);
        OpticalEnvironment cloudy = CreateEnvironment(clouds);
        DircmCue cloudCue = Cue(ForwardWorld, rangeM: 2000.0, token: 9u);
        DircmState cloudState = DircmKernel.InitializeState(spec, 4321UL);
        for (int i = 0; i < 32; i++)
        {
            DircmState cloudPrior = cloudState;
            DircmKernel.Evaluate(spec, in cloudPrior, in cloudCue, new Vec3d(-800.0, 0.0, 560.0), IdentityMount, in cloudy, simTime, Dt, out cloudState, out _, out _);
            simTime += Dt;
        }

        gen0Before = GC.CollectionCount(0);
        allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 256; i++)
        {
            DircmState cloudPrior = cloudState;
            DircmKernel.Evaluate(spec, in cloudPrior, in cloudCue, new Vec3d(-800.0, 0.0, 560.0), IdentityMount, in cloudy, simTime, Dt, out cloudState, out _, out _);
            simTime += Dt;
        }

        allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        gen0 = GC.CollectionCount(0) - gen0Before;
        Assert.Equal(0L, allocated);
        Assert.Equal(0, gen0);
    }

    // ------------------------------------------------------------------ state/hash/value semantics

    [Fact]
    public void StateIsValueTypeWithFullHashCoverageAndStrictValidation()
    {
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<DircmState>());
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<DircmBeam>());
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<DircmDiagnostics>());
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<DircmCue>());
        Assert.True(typeof(DircmSpec).IsSealed);
        Assert.False(typeof(DircmSpec).IsValueType);

        DircmSpec spec = CreateLamp(jitterSigmaRad: 0.0004);
        OpticalEnvironment environment = CreateEnvironment();
        DircmState initial = DircmKernel.InitializeState(spec, 77UL);
        DircmKernel.ValidateState(initial, spec);
        DircmKernel.ValidateState(default, spec);
        Assert.False(initial.Engaged);
        Assert.Equal(0.0, initial.TurretAzimuthRad);
        Assert.Equal(0.0, initial.TurretElevationRad);
        Assert.Equal(0.0, initial.JitterXRad);
        Assert.Equal(0.0, initial.JitterYRad);
        Assert.True(initial.JitterRngInitialized);
        Assert.NotEqual(0UL, initial.JitterRngState0 | initial.JitterRngState1);

        DircmCue cue = Cue(new Vec3d(Math.Cos(0.02), Math.Sin(0.02), 0.0), rangeM: 2000.0, token: 5u);
        DircmState state = initial;
        DircmBeam beam = default;
        DircmDiagnostics diag = default;
        double simTime = 0.0;
        for (int i = 0; i < 8; i++)
        {
            DircmState prior = state;
            Assert.True(DircmKernel.Evaluate(spec, in prior, in cue, TurretOrigin, IdentityMount, in environment, simTime, Dt, out state, out beam, out diag));
            simTime += Dt;
            DircmKernel.ValidateState(state, spec);
        }

        Assert.True(state.Engaged);
        Assert.Equal(5u, state.ActiveCueToken);
        Assert.True(identityQuaternionNear(cue.DirectionWorld, state.CueDirectionWorld));
        Assert.True(state.JitterRngInitialized);

        // Value copy semantics: copies are independent snapshots.
        DircmState snapshot = state;
        DircmState copy = snapshot;
        DircmState mutated = copy with { ActiveCueToken = 999u, TurretAzimuthRad = 0.1 };
        Assert.Equal(snapshot, copy);
        Assert.Equal(5u, copy.ActiveCueToken);
        Assert.Equal(999u, mutated.ActiveCueToken);
        Assert.NotEqual(copy, mutated);
        Assert.Equal(snapshot, state);
        Assert.True(DircmKernel.Evaluate(spec, in snapshot, in cue, TurretOrigin, IdentityMount, in environment, simTime, Dt, out DircmState advanced, out _, out _));
        Assert.Equal(snapshot, state); // prior was passed by readonly reference and left untouched
        Assert.NotEqual(snapshot, advanced);
        Assert.Equal(copy, snapshot);

        // Hash covers every state field: changing any one field changes the digest bytes.
        byte[] baseHash = HashState(in state);
        Assert.Equal(100, baseHash.Length);
        Assert.Equal(baseHash, HashState(in state));
        Assert.NotEqual(baseHash, HashState(in initial));
        Assert.NotEqual(baseHash, HashState(in advanced));

        var variants = new List<(string Field, DircmState Variant)>
        {
            ("Engaged", state with { Engaged = false }),
            ("TurretAzimuthRad", state with { TurretAzimuthRad = state.TurretAzimuthRad + 0.001 }),
            ("TurretElevationRad", state with { TurretElevationRad = state.TurretElevationRad + 0.001 }),
            ("ActiveCueToken", state with { ActiveCueToken = 6u }),
            ("CueDirectionWorld", state with { CueDirectionWorld = new Vec3d(state.CueDirectionWorld.X, state.CueDirectionWorld.Y + 1e-9, state.CueDirectionWorld.Z) }),
            ("CueRangeM", state with { CueRangeM = state.CueRangeM + 1.0 }),
            ("CuePassband", state with { CuePassband = SpectralBandMask.MwirCont }),
            ("CueDomeCosineAlpha", state with { CueDomeCosineAlpha = state.CueDomeCosineAlpha - 0.1 }),
            ("JitterXRad", state with { JitterXRad = state.JitterXRad + 1e-9 }),
            ("JitterYRad", state with { JitterYRad = state.JitterYRad + 1e-9 }),
            ("JitterRngState0", state with { JitterRngState0 = state.JitterRngState0 ^ 1UL }),
            ("JitterRngState1", state with { JitterRngState1 = state.JitterRngState1 ^ 1UL }),
            ("JitterRngInitialized", state with { JitterRngState0 = 0UL, JitterRngState1 = 0UL, JitterRngInitialized = false }),
        };
        var digests = new HashSet<string>(StringComparer.Ordinal) { Convert.ToBase64String(baseHash) };
        foreach ((string field, DircmState variant) in variants)
        {
            byte[] digest = HashState(in variant);
            Assert.False(baseHash.AsSpan().SequenceEqual(digest), field);
            Assert.True(digests.Add(Convert.ToBase64String(digest)), field);
        }

        Assert.Throws<ArgumentNullException>(() => DircmKernel.WriteStateHash(in state, null!));

        // ValidateState accepts initialized/evaluated states and throws InvalidOperationException for corruption.
        DircmKernel.ValidateState(state, spec);
        DircmKernel.ValidateState(advanced, spec);
        DircmState[] corrupt =
        [
            state with { TurretAzimuthRad = double.NaN },
            state with { TurretElevationRad = double.PositiveInfinity },
            state with { TurretAzimuthRad = spec.AzimuthMaxRad + 0.01 },
            state with { TurretAzimuthRad = spec.AzimuthMinRad - 0.01 },
            state with { TurretElevationRad = spec.ElevationMaxRad + 0.01 },
            state with { TurretElevationRad = spec.ElevationMinRad - 0.01 },
            state with { JitterXRad = double.NaN },
            state with { JitterYRad = double.NegativeInfinity },
            state with { JitterRngInitialized = false },
            state with { JitterRngState0 = 0UL, JitterRngState1 = 0UL },
            state with { CueDirectionWorld = new Vec3d(0.0, 0.0, 0.0) },
            state with { CueDirectionWorld = new Vec3d(1.0, 1.0, 0.0) },
            state with { CueDirectionWorld = new Vec3d(double.NaN, 0.0, 0.0) },
            state with { CueRangeM = 0.0 },
            state with { CueRangeM = -1.0 },
            state with { CueRangeM = double.NaN },
            state with { CueDomeCosineAlpha = 1.5 },
            state with { CueDomeCosineAlpha = -0.1 },
            state with { CueDomeCosineAlpha = double.NaN },
            state with { CuePassband = (SpectralBandMask)(1 << 15) },
            state with { Engaged = false },
            state with { Engaged = false, ActiveCueToken = 0u },
        ];
        foreach (DircmState badState in corrupt)
        {
            Assert.Throws<InvalidOperationException>(() => DircmKernel.ValidateState(badState, spec));
        }

        // A disengaged state with zeroed stored fields is valid, and the RNG words may be zero when marked uninitialized.
        DircmState released = state with { Engaged = false, ActiveCueToken = 0u, CueDirectionWorld = default, CueRangeM = 0.0, CuePassband = SpectralBandMask.None, CueDomeCosineAlpha = 0.0 };
        DircmKernel.ValidateState(released, spec);
        DircmState unseeded = released with { JitterRngState0 = 0UL, JitterRngState1 = 0UL, JitterRngInitialized = false, JitterXRad = 0.0, JitterYRad = 0.0 };
        DircmKernel.ValidateState(unseeded, spec);
    }

    // ------------------------------------------------------------------ determinism

    [Fact]
    public void RepeatRunsAndResumedCopiesAreBitIdentical()
    {
        DircmSpec spec = CreateLamp(jitterSigmaRad: 0.0004);
        spec = new DircmSpec
        {
            Kind = spec.Kind,
            EmissionBands = spec.EmissionBands,
            PowerW = spec.PowerW,
            DivergenceRad = spec.DivergenceRad,
            JitterSigmaRad = spec.JitterSigmaRad,
            JitterCorrelationTimeS = spec.JitterCorrelationTimeS,
            MaxSlewRateRadps = 2.0,
            ModulationFrequencyHz = 40.0,
            ModulationPhaseOffsetRad = 0.75,
        };
        OpticalEnvironment environment = CreateEnvironment();
        DircmCue[] cues = BuildScriptedCues();
        const ulong Seed = 20261219UL;

        (DircmState[] statesA, DircmBeam[] beamsA, DircmDiagnostics[] diagsA, bool[] validA) = RunScript(spec, Seed, cues, environment);
        (DircmState[] statesB, DircmBeam[] beamsB, DircmDiagnostics[] diagsB, bool[] validB) = RunScript(spec, Seed, cues, environment);

        Assert.Equal(cues.Length, statesA.Length);
        for (int i = 0; i < cues.Length; i++)
        {
            Assert.Equal(statesA[i], statesB[i]);
            Assert.Equal(beamsA[i], beamsB[i]);
            Assert.Equal(diagsA[i], diagsB[i]);
            Assert.Equal(validA[i], validB[i]);
            Assert.Equal(validA[i], beamsA[i].Valid);
            DircmKernel.ValidateState(statesA[i], spec);
            AssertFiniteProperties(statesA[i]);
            AssertFiniteProperties(beamsA[i]);
            AssertFiniteProperties(diagsA[i]);
        }

        // Same-seed hash streams are byte-identical.
        Assert.Equal(HashStates(statesA), HashStates(statesB));

        // A value copy resumed halfway through the script continues bit-identically.
        DircmState resumed = statesA[59];
        for (int i = 60; i < cues.Length; i++)
        {
            DircmState prior = resumed;
            bool valid = DircmKernel.Evaluate(spec, in prior, in cues[i], TurretOrigin, IdentityMount, in environment, i * Dt, Dt, out resumed, out DircmBeam beam, out DircmDiagnostics diag);
            Assert.Equal(statesA[i], resumed);
            Assert.Equal(beamsA[i], beam);
            Assert.Equal(diagsA[i], diag);
            Assert.Equal(validA[i], valid);
        }

        // The script exercised acceptance, competing-token rejection, release, re-engagement and updates.
        Assert.True(diagsA[0].CueAccepted);
        Assert.True(diagsA[0].Engaged);
        Assert.Contains(diagsA, d => d.CueIgnoredCompetingToken);
        Assert.Contains(diagsA, d => d.CueReleased);
        Assert.Contains(diagsA, d => d.CueAccepted && d.ActiveCueToken == 22u);
        bool sawDeliveredEnergy = false;
        for (int i = 0; i < cues.Length; i++)
        {
            sawDeliveredEnergy |= validA[i] && diagsA[i].OnDomeIrradianceTotalWm2 > 0.0;
        }

        Assert.True(sawDeliveredEnergy);

        // A different seed yields different jitter and therefore a different state; a zero-sigma spec ignores the seed.
        (DircmState[] otherStates, _, _, _) = RunScript(spec, Seed + 1UL, cues, environment);
        Assert.NotEqual(statesA[1].JitterXRad, otherStates[1].JitterXRad);
        Assert.NotEqual(statesA[^1], otherStates[^1]);
        Assert.NotEqual(HashStates(statesA), HashStates(otherStates));

        DircmSpec deterministic = CreateLamp(jitterSigmaRad: 0.0);
        (DircmState[] zeroSigmaA, _, _, _) = RunScript(deterministic, Seed, cues, environment);
        (DircmState[] zeroSigmaB, _, _, _) = RunScript(deterministic, Seed + 1UL, cues, environment);
        Assert.All(zeroSigmaA, s => Assert.Equal(0.0, s.JitterXRad));
        Assert.All(zeroSigmaA, s => Assert.Equal(0.0, s.JitterYRad));
        for (int i = 0; i < cues.Length; i++)
        {
            // RNG words still differ, but every physical field (including the zero jitter) is identical.
            Assert.Equal(zeroSigmaA[i] with { JitterRngState0 = 0UL, JitterRngState1 = 0UL }, zeroSigmaB[i] with { JitterRngState0 = 0UL, JitterRngState1 = 0UL });
        }
    }

    // ------------------------------------------------------------------ golden RNG / AR(1)

    [Fact]
    public void JitterMatchesGoldenAr1SequenceFromSeedAndDefaultFallback()
    {
        const double Sigma = 0.0004;
        const double Tau = 0.05;
        DircmSpec spec = CreateLamp(jitterSigmaRad: Sigma);
        OpticalEnvironment environment = CreateEnvironment();
        const ulong Seed = 0xD1C30001UL;
        DircmState state = DircmKernel.InitializeState(spec, Seed);
        DircmCue cue = Cue(ForwardWorld, rangeM: 2000.0, token: 3u);

        // The seed initializes the private xorshift128+ exactly like Xoroshiro128Plus.FromSeed.
        var fromSeed = new SplitMix64(Seed);
        Assert.Equal(fromSeed.NextUInt64(), state.JitterRngState0);
        Assert.Equal(fromSeed.NextUInt64(), state.JitterRngState1);

        var expectedRng = Xoroshiro128Plus.FromSeed(Seed);
        double phi = Math.Exp(-Dt / Tau);
        double oneMinusPhiSquared = (Dt / Tau) < 0.5 ? 2.0 * phi * Math.Sinh(Dt / Tau) : 1.0 - (phi * phi);
        double innovation = Sigma * Math.Sqrt(Math.Max(0.0, oneMinusPhiSquared));

        double expectedX = 0.0;
        double expectedY = 0.0;
        for (int tick = 0; tick < 12; tick++)
        {
            double u1 = (expectedRng.NextUInt64() >> 11) * (1.0 / (1UL << 53));
            double u2 = (expectedRng.NextUInt64() >> 11) * (1.0 / (1UL << 53));
            double radius = Math.Sqrt(-2.0 * Math.Log(u1 < 1e-12 ? 1e-12 : u1));
            double angle = Math.Tau * u2;
            double zAz = radius * Math.Cos(angle);
            double zEl = radius * Math.Sin(angle);
            expectedX = (phi * expectedX) + (innovation * zAz);
            expectedY = (phi * expectedY) + (innovation * zEl);

            Assert.True(DircmKernel.Evaluate(spec, in state, in cue, TurretOrigin, IdentityMount, in environment, tick * Dt, Dt, out DircmState next, out DircmBeam beam, out DircmDiagnostics diag));
            state = next;
            Assert.Equal(expectedRng.State0, state.JitterRngState0);
            Assert.Equal(expectedRng.State1, state.JitterRngState1);
            Assert.Equal(expectedX, state.JitterXRad);
            Assert.Equal(expectedY, state.JitterYRad);
            Assert.Equal(expectedX, diag.JitterXRad);
            Assert.Equal(expectedY, diag.JitterYRad);
            Assert.Equal(0.0, diag.AimErrorRad);
            AssertClose(Math.Exp(-2.0 * ((expectedX * expectedX) + (expectedY * expectedY)) / (Divergence * Divergence)), diag.PointingAttenuationLin, 1e-13);
            Assert.True(Math.Abs(state.JitterXRad) > 0.0 || Math.Abs(state.JitterYRad) > 0.0);
            Assert.True(double.IsFinite(beam.OnDomeIrradianceWm2[(int)SpectralBand.MwirCont]));
        }

        // The default prior is idle with an uninitialized RNG: it deterministically uses DefaultJitterSeed and matches InitializeState(spec, DefaultJitterSeed).
        DircmState fallbackExpected = DircmKernel.InitializeState(spec, DircmKernel.DefaultJitterSeed);
        Assert.True(DircmKernel.Evaluate(spec, default, in cue, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState fromDefault, out _, out _));
        Assert.True(DircmKernel.Evaluate(spec, in fallbackExpected, in cue, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState fromExplicitFallback, out _, out _));
        Assert.Equal(fromExplicitFallback, fromDefault);
        Assert.True(fromDefault.Engaged);
        Assert.Equal(1u, fromDefault.JitterRngState0 == 0UL ? 0u : 1u);

        // A state flagged uninitialized with zero RNG words also falls back to DefaultJitterSeed.
        DircmState manuallyUnseeded = default(DircmState) with { TurretAzimuthRad = 0.0, TurretElevationRad = 0.0, JitterRngInitialized = false };
        Assert.True(DircmKernel.Evaluate(spec, in manuallyUnseeded, in cue, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState fromUnseeded, out _, out _));
        Assert.Equal(fromDefault.JitterXRad, fromUnseeded.JitterXRad);
        Assert.Equal(fromDefault.JitterYRad, fromUnseeded.JitterYRad);

        // Jitter keeps advancing while disengaged/released, deterministically.
        DircmState released = fromDefault;
        for (int tick = 0; tick < 5; tick++)
        {
            DircmState prior = released;
            Assert.False(DircmKernel.Evaluate(spec, in prior, default, TurretOrigin, IdentityMount, in environment, (tick + 1) * Dt, Dt, out released, out DircmBeam releasedBeam, out DircmDiagnostics releasedDiag));
            Assert.False(released.Engaged);
            Assert.False(releasedBeam.Valid);
            Assert.False(releasedDiag.Engaged);
            Assert.Equal(0.0, releasedDiag.JitterXRad);
            AssertAllBandsZero(releasedBeam.OnDomeIrradianceWm2);
        }

        Assert.True(released.JitterXRad != 0.0 || released.JitterYRad != 0.0); // AR(1) keeps running while disengaged
        Assert.NotEqual(fromDefault.JitterRngState0, released.JitterRngState0);
        Assert.True(DircmKernel.Evaluate(spec, in released, in cue, TurretOrigin, IdentityMount, in environment, 10.0 * Dt, Dt, out DircmState reengaged, out DircmBeam reengagedBeam, out _));
        Assert.True(reengagedBeam.Valid);
        Assert.True(reengaged.Engaged);
    }

    // ------------------------------------------------------------------ beam flags / band masks

    [Fact]
    public void LampAndLaserBeamFlagsAndBandMasksAreExact()
    {
        OpticalEnvironment environment = CreateEnvironment();
        DircmCue cue = Cue(ForwardWorld, rangeM: 2000.0, token: 1u);

        // Modulated arc lamp: broadband over its emission bands; SWIR + MWIR_Cont only.
        var lamp = new DircmSpec
        {
            Kind = DircmKind.ArcLamp,
            EmissionBands = SpectralBandMask.Swir | SpectralBandMask.MwirCont,
            PowerW = 200.0,
            DivergenceRad = Divergence,
            JitterSigmaRad = 0.0,
            ModulationFrequencyHz = 37.5,
            ModulationPhaseOffsetRad = 1.234,
        };
        DircmState lampState = DircmKernel.InitializeState(lamp, 5UL);
        Assert.True(DircmKernel.Evaluate(lamp, in lampState, in cue, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState lampNext, out DircmBeam lampBeam, out DircmDiagnostics lampDiag));
        Assert.True(lampBeam.Valid);
        Assert.Equal(DircmKind.ArcLamp, lampBeam.Kind);
        Assert.True(lampBeam.ModulatedAtReticle);
        Assert.Equal(37.5, lampBeam.ModulationFrequencyHz);
        Assert.Equal(1.234, lampBeam.ModulationPhaseOffsetRad);
        Assert.Equal(lamp.ModulationPhaseOffsetRad, lampBeam.ModulationPhaseOffsetRad);
        Assert.Equal(TurretOrigin, lampBeam.OriginM);
        Assert.Equal(2000.0, lampBeam.RangeM);
        Assert.Equal(ForwardWorld, lampBeam.DirectionWorld);
        Assert.True(lampDiag.SpectralOverlap);
        Assert.Equal(SpectralBandMask.Swir | SpectralBandMask.MwirCont, lampDiag.EffectiveEmissionBands);
        SpectralBandValues lampBands = lampBeam.OnDomeIrradianceWm2;
        for (int bandIndex = 0; bandIndex < SpectralBands.Count; bandIndex++)
        {
            var band = (SpectralBand)bandIndex;
            if (band == SpectralBand.Swir || band == SpectralBand.MwirCont)
            {
                Assert.True(lampBands[bandIndex] > 0.0, $"{band} must be emitted");
            }
            else
            {
                Assert.Equal(0.0, lampBands[bandIndex]);
            }
        }

        AssertClose(lampDiag.OnDomeIrradianceTotalWm2, lampBands[(int)SpectralBand.Swir] + lampBands[(int)SpectralBand.MwirCont], 1e-15);
        AssertClose(lampDiag.OnDomeIrradianceInBandWm2, lampDiag.OnDomeIrradianceTotalWm2, 0.0);
        AssertClose(lampDiag.OnDomeIrradiancePeakBandWm2, Math.Max(lampBands[(int)SpectralBand.Swir], lampBands[(int)SpectralBand.MwirCont]), 1e-15);
        DircmKernel.ValidateState(lampNext, lamp);

        // Unmodulated laser: single in-band channel, no reticle modulation, phase still passed through.
        var laser = new DircmSpec
        {
            Kind = DircmKind.Laser,
            EmissionBands = SpectralBandMask.MwirCont,
            PowerW = 5.0,
            DivergenceRad = Divergence,
            JitterSigmaRad = 0.0,
            ModulationFrequencyHz = 0.0,
            ModulationPhaseOffsetRad = Math.PI,
        };
        DircmState laserState = DircmKernel.InitializeState(laser, 5UL);
        Assert.True(DircmKernel.Evaluate(laser, in laserState, in cue, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState laserNext, out DircmBeam laserBeam, out DircmDiagnostics laserDiag));
        Assert.True(laserBeam.Valid);
        Assert.Equal(DircmKind.Laser, laserBeam.Kind);
        Assert.False(laserBeam.ModulatedAtReticle);
        Assert.Equal(0.0, laserBeam.ModulationFrequencyHz);
        Assert.Equal(Math.PI, laserBeam.ModulationPhaseOffsetRad);
        Assert.Equal(laser.ModulationPhaseOffsetRad, laserBeam.ModulationPhaseOffsetRad);
        SpectralBandValues laserBands = laserBeam.OnDomeIrradianceWm2;
        for (int bandIndex = 0; bandIndex < SpectralBands.Count; bandIndex++)
        {
            if (bandIndex == (int)SpectralBand.MwirCont)
            {
                Assert.True(laserBands[bandIndex] > 0.0);
            }
            else
            {
                Assert.Equal(0.0, laserBands[bandIndex]);
            }
        }

        AssertClose(laserDiag.OnDomeIrradianceTotalWm2, laserBands[(int)SpectralBand.MwirCont], 0.0);
        AssertClose(laserDiag.OnDomeIrradiancePeakBandWm2, laserBands[(int)SpectralBand.MwirCont], 0.0);
        Assert.Equal(SpectralBand.MwirCont, laserDiag.SelectedBand);
        DircmKernel.ValidateState(laserNext, laser);

        // A laser spec with a non-default phase passes its authored value through unchanged while remaining unmodulated.
        DircmSpec laserPhase = new DircmSpec
        {
            Kind = DircmKind.Laser,
            EmissionBands = SpectralBandMask.MwirCont,
            PowerW = 5.0,
            DivergenceRad = Divergence,
            JitterSigmaRad = 0.0,
            ModulationFrequencyHz = 0.0,
            ModulationPhaseOffsetRad = -0.6,
        };
        Assert.True(DircmKernel.Evaluate(laserPhase, in laserState, in cue, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out _, out DircmBeam laserPhaseBeam, out _));
        Assert.False(laserPhaseBeam.ModulatedAtReticle);
        Assert.Equal(-0.6, laserPhaseBeam.ModulationPhaseOffsetRad);
    }

    [Fact]
    public void WrongBandEmissionProducesZeroOverlapAndZeroIrradiance()
    {
        OpticalEnvironment environment = CreateEnvironment();
        DircmCue mwirVictim = Cue(ForwardWorld, rangeM: 2000.0, passband: SpectralBandMask.MwirCont, token: 1u);

        // An LWIR laser against an MWIR-only victim: no overlap energy at all.
        DircmSpec lwirLaser = CreateLaser(SpectralBandMask.Lwir, powerW: 50.0);
        DircmState lwirState = DircmKernel.InitializeState(lwirLaser, 9UL);
        bool valid = DircmKernel.Evaluate(lwirLaser, in lwirState, in mwirVictim, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState next, out DircmBeam beam, out DircmDiagnostics diag);
        Assert.False(valid);
        Assert.False(beam.Valid);
        Assert.True(diag.Engaged);
        Assert.True(next.Engaged);
        Assert.True(diag.CueAccepted);
        Assert.True(diag.InFieldOfRegard);
        Assert.False(diag.SpectralOverlap);
        Assert.Equal(SpectralBandMask.None, diag.EffectiveEmissionBands);
        Assert.False(diag.PathEvaluated);
        Assert.Equal(0.0, diag.PathTransmittanceLin);
        Assert.Equal(0.0, diag.OnDomeIrradianceTotalWm2);
        Assert.Equal(0.0, diag.OnDomeIrradianceInBandWm2);
        Assert.Equal(0.0, diag.OnDomeIrradiancePeakBandWm2);
        AssertAllBandsZero(beam.OnDomeIrradianceWm2);
        Assert.Equal(DircmKind.Laser, beam.Kind);
        Assert.False(beam.ModulatedAtReticle);
        Assert.Equal(0.0, beam.RangeM - 2000.0);
        DircmKernel.ValidateState(next, lwirLaser);
        AssertFiniteProperties(beam);
        AssertFiniteProperties(diag);

        // Mismatched radiometric passbands in both directions deliver nothing.
        DircmCue swirVictim = Cue(ForwardWorld, rangeM: 2000.0, passband: SpectralBandMask.Swir, token: 1u);
        DircmCue lwirVictim = Cue(ForwardWorld, rangeM: 2000.0, passband: SpectralBandMask.Lwir, token: 1u);
        DircmCue mwirPlumeVictim = Cue(ForwardWorld, rangeM: 2000.0, passband: SpectralBandMask.MwirPlume, token: 1u);
        DircmSpec mwirLaser = CreateLaser(SpectralBandMask.MwirCont, powerW: 20.0);

        foreach ((string name, DircmCue cue) in new List<(string, DircmCue)>
        {
            ("MWIR laser vs SWIR victim", swirVictim),
            ("MWIR laser vs LWIR victim", lwirVictim),
            ("MWIR laser vs MWIR_Plume-only victim", mwirPlumeVictim),
        })
        {
            bool ok = DircmKernel.Evaluate(mwirLaser, in lwirState, in cue, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out _, out DircmBeam blockedBeam, out DircmDiagnostics blockedDiag);
            Assert.False(ok, name);
            Assert.False(blockedBeam.Valid, name);
            Assert.False(blockedDiag.SpectralOverlap, name);
            Assert.False(blockedDiag.PathEvaluated, name);
            Assert.True(blockedDiag.InFieldOfRegard, name);
            Assert.Equal(SpectralBandMask.None, blockedDiag.EffectiveEmissionBands);
            AssertAllBandsZero(blockedBeam.OnDomeIrradianceWm2);
            Assert.Equal(0.0, blockedDiag.OnDomeIrradianceTotalWm2);
        }

        // A laser-line-only victim passband is not a radiometric victim passband: the cue
        // is rejected as invalid at the kernel boundary rather than treated as a wrong-band
        // but well-formed engagement.
        DircmCue laserLineVictim = Cue(ForwardWorld, rangeM: 2000.0, passband: SpectralBandMask.Laser1064, token: 1u);
        DircmState laserLineIdle = DircmKernel.InitializeState(mwirLaser, 1UL);
        bool laserLineAccepted = DircmKernel.Evaluate(mwirLaser, in laserLineIdle, in laserLineVictim, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState laserLineNext, out DircmBeam laserLineBeam, out DircmDiagnostics laserLineDiag);
        Assert.False(laserLineAccepted);
        Assert.False(laserLineBeam.Valid);
        Assert.False(laserLineDiag.CueAccepted);
        Assert.True(laserLineDiag.CueRejectedInvalidFields);
        Assert.False(laserLineNext.Engaged);
        Assert.Equal(SpectralBandMask.None, laserLineNext.CuePassband);
        AssertAllBandsZero(laserLineBeam.OnDomeIrradianceWm2);

        // An arc lamp restricted to MWIR_Cont is equally powerless against a SWIR-only victim.
        var mwirLamp = new DircmSpec
        {
            Kind = DircmKind.ArcLamp,
            EmissionBands = SpectralBandMask.MwirCont,
            PowerW = 1000.0,
            DivergenceRad = Divergence,
            JitterSigmaRad = 0.0,
            ModulationFrequencyHz = 40.0,
        };
        DircmState lampState = DircmKernel.InitializeState(mwirLamp, 9UL);
        Assert.False(DircmKernel.Evaluate(mwirLamp, in lampState, in swirVictim, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out _, out DircmBeam wrongLampBeam, out DircmDiagnostics wrongLampDiag));
        Assert.False(wrongLampBeam.Valid);
        Assert.False(wrongLampDiag.SpectralOverlap);
        AssertAllBandsZero(wrongLampBeam.OnDomeIrradianceWm2);
        Assert.Equal(0.0, wrongLampDiag.OnDomeIrradianceTotalWm2);
        Assert.True(wrongLampBeam.ModulatedAtReticle); // still a modulated lamp, but it delivers zero energy to this victim

        // Overlapping radiometric passbands deliver only the in-band energy.
        DircmCue overlapping = Cue(ForwardWorld, rangeM: 2000.0, passband: SpectralBandMask.MwirCont | SpectralBandMask.MwirPlume, token: 1u);
        Assert.True(DircmKernel.Evaluate(mwirLaser, in lwirState, in overlapping, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out _, out DircmBeam overlapBeam, out DircmDiagnostics overlapDiag));
        Assert.True(overlapBeam.Valid);
        Assert.True(overlapDiag.SpectralOverlap);
        Assert.Equal(SpectralBandMask.MwirCont, overlapDiag.EffectiveEmissionBands);
        SpectralBandValues overlapBands = overlapBeam.OnDomeIrradianceWm2;
        Assert.True(overlapBands[(int)SpectralBand.MwirCont] > 0.0);
        DircmState laserCueIdle = DircmKernel.InitializeState(mwirLaser, 11UL);
        DircmCue laserInPassband = Cue(ForwardWorld, rangeM: 2000.0, passband: SpectralBandMask.MwirCont | SpectralBandMask.Laser10600, token: 1u);
        Assert.False(DircmKernel.Evaluate(mwirLaser, in laserCueIdle, in laserInPassband, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out _, out DircmBeam laserCueBeam, out DircmDiagnostics laserCueDiag));
        Assert.False(laserCueDiag.CueAccepted);
        Assert.True(laserCueDiag.CueRejectedInvalidFields);
        Assert.False(laserCueBeam.Valid);
        AssertAllBandsZero(laserCueBeam.OnDomeIrradianceWm2);
        for (int bandIndex = 0; bandIndex < SpectralBands.Count; bandIndex++)
        {
            if (bandIndex != (int)SpectralBand.MwirCont)
            {
                Assert.Equal(0.0, overlapBands[bandIndex]);
            }
        }

        PathTransmittancePair(mwirLaser, overlapping, environment, out double tauMwir, out _);
        AssertCloseExpectedIrradiance(20.0, 1, tauMwir, 2000.0, Divergence, 1.0, overlapBands[(int)SpectralBand.MwirCont]);
    }

    // ------------------------------------------------------------------ analytic link budget

    [Fact]
    public void ClearAirLinkBudgetMatchesAnalyticFormula()
    {
        OpticalEnvironment environment = CreateEnvironment();
        DircmSpec spec = CreateLamp(); // 200 W split over SWIR + MWIR_Cont, sigma 0, 2 mrad divergence
        DircmCue cue = Cue(ForwardWorld, rangeM: 2000.0, token: 4u);
        DircmState initial = DircmKernel.InitializeState(spec, 42UL);
        Assert.True(DircmKernel.Evaluate(spec, in initial, in cue, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState state, out DircmBeam beam, out DircmDiagnostics diag));

        SpectralBandMask effective = SpectralBandMask.Swir | SpectralBandMask.MwirCont;
        double area = SpotArea(2000.0, Divergence);
        AssertClose(4.0 * Math.PI, area, 1e-15);
        AssertClose(area, diag.SpotAreaM2, 1e-15);
        Assert.Equal(0.0, diag.AimErrorRad);
        Assert.Equal(0.0, diag.JitterXRad);
        Assert.Equal(0.0, diag.JitterYRad);
        Assert.Equal(1.0, diag.PointingAttenuationLin);
        Assert.Equal(1.0, diag.DomeTransmissionLin);
        Assert.True(diag.PathEvaluated);
        Assert.False(diag.BlockedByObstruction);
        Assert.False(diag.BlockedByClouds);
        Assert.False(diag.BlockedByAttenuation);
        Assert.Equal(OpticalObstruction.None, diag.Obstruction);
        Assert.True(diag.InFieldOfRegard);

        OpticalPathResult path = EvaluatePath(environment, TurretOrigin, Offset(TurretOrigin, ForwardWorld, 2000.0), effective, Divergence);
        double tauSwir = path.GetTransmittanceLin(SpectralBand.Swir);
        double tauMwir = path.GetTransmittanceLin(SpectralBand.MwirCont);
        Assert.True(tauSwir > 0.5 && tauSwir < 1.0);
        Assert.True(tauMwir > 0.5 && tauMwir < 1.0);
        Assert.True(tauSwir < 1.0); // real atmosphere: not a unit-transmittance stub
        Assert.True(Math.Abs(tauSwir - tauMwir) > 1e-6);

        SpectralBandValues bands = beam.OnDomeIrradianceWm2;
        double expectedSwir = (200.0 / 2.0) * tauSwir / area;
        double expectedMwir = (200.0 / 2.0) * tauMwir / area;
        AssertClose(expectedSwir, bands[(int)SpectralBand.Swir], 1e-12);
        AssertClose(expectedMwir, bands[(int)SpectralBand.MwirCont], 1e-12);
        Assert.True(bands[(int)SpectralBand.Swir] > 5.0 && bands[(int)SpectralBand.MwirCont] > 5.0);

        // The spec example limit (5 W laser, 2 mrad, R = 2 km) lands in the documented 0.2-0.4 W/m^2 range.
        DircmSpec laser = CreateLaser(SpectralBandMask.MwirCont, powerW: 5.0);
        DircmState laserState = DircmKernel.InitializeState(laser, 42UL);
        Assert.True(DircmKernel.Evaluate(laser, in laserState, in cue, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out _, out DircmBeam laserBeam, out DircmDiagnostics laserDiag));
        double expectedLaser = 5.0 * tauMwir / area;
        AssertClose(expectedLaser, BandValue(laserBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-12);
        Assert.InRange(BandValue(laserBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 0.2, 0.45);
        AssertClose(expectedLaser, laserDiag.OnDomeIrradianceTotalWm2, 1e-12);
        AssertClose(expectedLaser, laserDiag.OnDomeIrradiancePeakBandWm2, 1e-12);
        Assert.Equal(SpectralBand.MwirCont, laserDiag.SelectedBand);

        // Diagnostics select the highest-transmittance band and report its tau as PathTransmittanceLin.
        SpectralBand expectedSelected = tauMwir >= tauSwir ? SpectralBand.MwirCont : SpectralBand.Swir;
        Assert.Equal(expectedSelected, diag.SelectedBand);
        AssertClose(Math.Max(tauSwir, tauMwir), diag.PathTransmittanceLin, 1e-15);
        AssertClose(expectedSwir + expectedMwir, diag.OnDomeIrradianceTotalWm2, 1e-12);
        AssertClose(diag.OnDomeIrradianceTotalWm2, diag.OnDomeIrradianceInBandWm2, 0.0);
        AssertClose(Math.Max(expectedSwir, expectedMwir), diag.OnDomeIrradiancePeakBandWm2, 1e-12);
        AssertClose(Math.Max(expectedSwir, expectedMwir), diag.OnDomeIrradiancePeakBandWm2, 1e-12);

        // Power split respects count(EmissionBands), not the number of overlapping bands: 300 W over 3 bands
        // with a 2-band passband gives P_b = 100 W for each overlap band (not 150 W).
        var threeBandLamp = new DircmSpec
        {
            Kind = DircmKind.ArcLamp,
            EmissionBands = SpectralBandMask.Swir | SpectralBandMask.MwirCont | SpectralBandMask.Lwir,
            PowerW = 300.0,
            DivergenceRad = Divergence,
            JitterSigmaRad = 0.0,
            ModulationFrequencyHz = 25.0,
        };
        DircmCue twoBandPass = Cue(ForwardWorld, rangeM: 2000.0, passband: SpectralBandMask.MwirCont | SpectralBandMask.Lwir, token: 4u);
        DircmState threeBandState = DircmKernel.InitializeState(threeBandLamp, 42UL);
        Assert.True(DircmKernel.Evaluate(threeBandLamp, in threeBandState, in twoBandPass, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out _, out DircmBeam threeBandBeam, out DircmDiagnostics threeBandDiag));
        Assert.True(threeBandBeam.Valid);
        Assert.Equal(SpectralBandMask.MwirCont | SpectralBandMask.Lwir, threeBandDiag.EffectiveEmissionBands);
        OpticalPathResult threeBandPath = EvaluatePath(environment, TurretOrigin, Offset(TurretOrigin, ForwardWorld, 2000.0), SpectralBandMask.MwirCont | SpectralBandMask.Lwir, Divergence);
        double expectedMwir3 = (300.0 / 3.0) * threeBandPath.GetTransmittanceLin(SpectralBand.MwirCont) / area;
        double expectedLwir3 = (300.0 / 3.0) * threeBandPath.GetTransmittanceLin(SpectralBand.Lwir) / area;
        AssertClose(expectedMwir3, BandValue(threeBandBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-12);
        AssertClose(expectedLwir3, BandValue(threeBandBeam.OnDomeIrradianceWm2, SpectralBand.Lwir), 1e-12);
        Assert.Equal(0.0, BandValue(threeBandBeam.OnDomeIrradianceWm2, SpectralBand.Swir));
        Assert.True(expectedMwir3 > 5.0 && expectedMwir3 < 10.0); // 100 W/band; a 2-band denominator (150 W/band) would exceed 10 W/m^2
        AssertClose(expectedMwir3 + expectedLwir3, threeBandDiag.OnDomeIrradianceTotalWm2, 1e-12);
    }

    [Fact]
    public void RangeTransmittanceAndDivergenceScalingMatchLinkBudget()
    {
        OpticalEnvironment environment = CreateEnvironment();
        DircmSpec spec = CreateLamp(); // 200 W over SWIR + MWIR_Cont, theta = 2 mrad, sigma 0
        SpectralBandMask effective = SpectralBandMask.Swir | SpectralBandMask.MwirCont;

        foreach (double range in new[] { 500.0, 1000.0, 2000.0, 4000.0, 8000.0 })
        {
            DircmCue cue = Cue(ForwardWorld, rangeM: range, token: 4u);
            DircmState state = DircmKernel.InitializeState(spec, 42UL);
            Assert.True(DircmKernel.Evaluate(spec, in state, in cue, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState next, out DircmBeam beam, out DircmDiagnostics diag));
            Assert.True(beam.Valid, $"range {range}");
            double area = SpotArea(range, Divergence);
            AssertClose(area, diag.SpotAreaM2, 1e-15);
            OpticalPathResult path = EvaluatePath(environment, TurretOrigin, Offset(TurretOrigin, ForwardWorld, range), effective, Divergence);
            foreach (SpectralBand band in new[] { SpectralBand.Swir, SpectralBand.MwirCont })
            {
                double expected = (200.0 / 2.0) * path.GetTransmittanceLin(band) / area;
                AssertClose(expected, BandValue(beam.OnDomeIrradianceWm2, band), 1e-12);
            }

            Assert.Equal(1.0, diag.PointingAttenuationLin);
            Assert.Equal(1.0, diag.DomeTransmissionLin);
            Assert.Equal(range, diag.RangeM);
            Assert.Equal(range, beam.RangeM);
            DircmKernel.ValidateState(next, spec);
        }

        // 1/R^2: with the same transmittance, doubling range quarters the irradiance. Compare exact analytic ratios.
        double tau1000 = EvaluatePath(environment, TurretOrigin, Offset(TurretOrigin, ForwardWorld, 1000.0), effective, Divergence).GetTransmittanceLin(SpectralBand.MwirCont);
        double tau4000 = EvaluatePath(environment, TurretOrigin, Offset(TurretOrigin, ForwardWorld, 4000.0), effective, Divergence).GetTransmittanceLin(SpectralBand.MwirCont);
        DircmState init1000 = DircmKernel.InitializeState(spec, 42UL);
        Assert.True(DircmKernel.Evaluate(spec, in init1000, Cue(ForwardWorld, rangeM: 1000.0, token: 4u), TurretOrigin, IdentityMount, in environment, 0.0, Dt, out _, out DircmBeam beam1000, out _));
        Assert.True(DircmKernel.Evaluate(spec, in init1000, Cue(ForwardWorld, rangeM: 4000.0, token: 4u), TurretOrigin, IdentityMount, in environment, 0.0, Dt, out _, out DircmBeam beam4000, out _));
        double e1000 = BandValue(beam1000.OnDomeIrradianceWm2, SpectralBand.MwirCont);
        double e4000 = BandValue(beam4000.OnDomeIrradianceWm2, SpectralBand.MwirCont);
        AssertClose((tau4000 / tau1000) * (1000.0 * 1000.0) / (4000.0 * 4000.0), e4000 / e1000, 1e-12);
        Assert.InRange(tau4000, 0.5, tau1000); // extinction only reduces tau with range

        // Doubling the divergence quarters the on-dome irradiance (spot area scales as theta^2).
        var wide = new DircmSpec
        {
            Kind = DircmKind.ArcLamp,
            EmissionBands = SpectralBandMask.Swir | SpectralBandMask.MwirCont,
            PowerW = 200.0,
            DivergenceRad = 0.004,
            JitterSigmaRad = 0.0,
            ModulationFrequencyHz = 40.0,
        };
        DircmState wideState = DircmKernel.InitializeState(wide, 42UL);
        Assert.True(DircmKernel.Evaluate(wide, in wideState, Cue(ForwardWorld, rangeM: 1000.0, token: 4u), TurretOrigin, IdentityMount, in environment, 0.0, Dt, out _, out DircmBeam wideBeam, out DircmDiagnostics wideDiag));
        AssertClose(e1000 / 4.0, BandValue(wideBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-12);
        AssertClose(SpotArea(1000.0, 0.004), wideDiag.SpotAreaM2, 1e-15);

        // Small-range guards: degenerate spot areas never divide by zero or emit non-finite values.
        foreach (double tiny in new[] { 1e-200, 1e-160, 5e-324 })
        {
            DircmState tinyState = DircmKernel.InitializeState(spec, 42UL);
            bool valid = DircmKernel.Evaluate(spec, in tinyState, Cue(ForwardWorld, rangeM: tiny, token: 4u), TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState tinyNext, out DircmBeam tinyBeam, out DircmDiagnostics tinyDiag);
            AssertFiniteProperties(tinyNext);
            AssertFiniteProperties(tinyBeam);
            AssertFiniteProperties(tinyDiag);
            AssertAllBandsFinite(tinyBeam.OnDomeIrradianceWm2);
            if (!valid)
            {
                Assert.False(tinyBeam.Valid);
                AssertAllBandsZero(tinyBeam.OnDomeIrradianceWm2);
                Assert.Equal(0.0, tinyDiag.OnDomeIrradianceTotalWm2);
            }

            DircmKernel.ValidateState(tinyNext, spec);
        }
    }

    // ------------------------------------------------------------------ dome attenuation

    [Fact]
    public void DomeTransmissionFollowsCosinePowerAndRimGivesZero()
    {
        Assert.Equal(1.0, DircmKernel.ComputeDomeTransmission(1.0));
        Assert.Equal(1.0, DircmKernel.ComputeDomeTransmission(2.0));
        Assert.Equal(1.0, DircmKernel.ComputeDomeTransmission(double.PositiveInfinity));
        Assert.Equal(0.0, DircmKernel.ComputeDomeTransmission(0.0));
        Assert.Equal(0.0, DircmKernel.ComputeDomeTransmission(-0.5));
        Assert.Equal(0.0, DircmKernel.ComputeDomeTransmission(double.NaN));
        Assert.Equal(0.0, DircmKernel.ComputeDomeTransmission(double.NegativeInfinity));
        AssertClose(Math.Pow(0.5, 1.5), DircmKernel.ComputeDomeTransmission(0.5), 0.0);
        AssertClose(0.35355339059327373, DircmKernel.ComputeDomeTransmission(0.5), 1e-15);
        AssertClose(0.125, DircmKernel.ComputeDomeTransmission(0.25), 1e-15);
        AssertClose(Math.Pow(0.8, 1.5), DircmKernel.ComputeDomeTransmission(0.8), 1e-15);
        Assert.True(DircmKernel.ComputeDomeTransmission(0.5) < DircmKernel.ComputeDomeTransmission(0.8));
        Assert.True(DircmKernel.ComputeDomeTransmission(0.8) < DircmKernel.ComputeDomeTransmission(0.99));

        OpticalEnvironment environment = CreateEnvironment();
        DircmSpec spec = CreateLamp(); // sigma 0, on-axis aim
        double area = SpotArea(2000.0, Divergence);
        OpticalPathResult path = EvaluatePath(environment, TurretOrigin, Offset(TurretOrigin, ForwardWorld, 2000.0), SpectralBandMask.Swir | SpectralBandMask.MwirCont, Divergence);
        double tauSwir = path.GetTransmittanceLin(SpectralBand.Swir);
        double tauMwir = path.GetTransmittanceLin(SpectralBand.MwirCont);
        double expectedSwirOnAxis = 100.0 * tauSwir / area;
        double expectedMwirOnAxis = 100.0 * tauMwir / area;

        DircmState onAxis = DircmKernel.InitializeState(spec, 11UL);
        Assert.True(DircmKernel.Evaluate(spec, in onAxis, Cue(ForwardWorld, rangeM: 2000.0, token: 2u, domeCosine: 1.0), TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState onAxisNext, out DircmBeam onAxisBeam, out DircmDiagnostics onAxisDiag));
        AssertClose(expectedSwirOnAxis, BandValue(onAxisBeam.OnDomeIrradianceWm2, SpectralBand.Swir), 1e-12);
        AssertClose(expectedMwirOnAxis, BandValue(onAxisBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-12);
        Assert.Equal(1.0, onAxisDiag.DomeTransmissionLin);

        // cos(alpha_obs) = 0.5 -> T_dome = 0.5^1.5; every band scales by exactly that factor.
        DircmState offAxis = DircmKernel.InitializeState(spec, 11UL);
        Assert.True(DircmKernel.Evaluate(spec, in offAxis, Cue(ForwardWorld, rangeM: 2000.0, token: 2u, domeCosine: 0.5), TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState offAxisNext, out DircmBeam offAxisBeam, out DircmDiagnostics offAxisDiag));
        double tHalf = Math.Pow(0.5, 1.5);
        AssertClose(tHalf, offAxisDiag.DomeTransmissionLin, 0.0);
        Assert.Equal(tHalf, offAxisDiag.DomeTransmissionLin);
        AssertClose(expectedSwirOnAxis * tHalf, BandValue(offAxisBeam.OnDomeIrradianceWm2, SpectralBand.Swir), 1e-12);
        AssertClose(expectedMwirOnAxis * tHalf, BandValue(offAxisBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-12);
        AssertClose(onAxisDiag.OnDomeIrradianceTotalWm2 * tHalf, offAxisDiag.OnDomeIrradianceTotalWm2, 1e-12);
        Assert.Equal(1.0, offAxisDiag.PointingAttenuationLin);
        Assert.True(offAxisBeam.Valid);
        DircmKernel.ValidateState(offAxisNext, spec);

        // cos(alpha_obs) = 0.25 -> 0.125; 0.8 -> 0.8^1.5.
        foreach (double cosAlpha in new[] { 0.25, 0.8, 0.99 })
        {
            DircmState state = DircmKernel.InitializeState(spec, 11UL);
            Assert.True(DircmKernel.Evaluate(spec, in state, Cue(ForwardWorld, rangeM: 2000.0, token: 2u, domeCosine: cosAlpha), TurretOrigin, IdentityMount, in environment, 0.0, Dt, out _, out DircmBeam beam, out DircmDiagnostics diag));
            double factor = Math.Pow(cosAlpha, 1.5);
            AssertClose(factor, diag.DomeTransmissionLin, 1e-15);
            AssertClose(expectedMwirOnAxis * factor, BandValue(beam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-12);
        }

        // Grazing dome rim: a valid, accepted, in-FOR cue with T_dome = 0 delivers exactly zero and is not a valid beam.
        DircmState rim = DircmKernel.InitializeState(spec, 11UL);
        bool rimValid = DircmKernel.Evaluate(spec, in rim, Cue(ForwardWorld, rangeM: 2000.0, token: 2u, domeCosine: 0.0), TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState rimNext, out DircmBeam rimBeam, out DircmDiagnostics rimDiag);
        Assert.False(rimValid);
        Assert.False(rimBeam.Valid);
        Assert.True(rimDiag.CueAccepted);
        Assert.True(rimDiag.Engaged);
        Assert.True(rimDiag.InFieldOfRegard);
        Assert.True(rimDiag.SpectralOverlap);
        Assert.True(rimDiag.PathEvaluated);
        Assert.Equal(0.0, rimDiag.DomeTransmissionLin);
        Assert.Equal(1.0, rimDiag.PointingAttenuationLin);
        Assert.Equal(0.0, rimDiag.OnDomeIrradianceTotalWm2);
        Assert.Equal(0.0, rimDiag.OnDomeIrradianceInBandWm2);
        Assert.Equal(0.0, rimDiag.OnDomeIrradiancePeakBandWm2);
        AssertAllBandsZero(rimBeam.OnDomeIrradianceWm2);
        Assert.True(rimNext.Engaged);
        DircmKernel.ValidateState(rimNext, spec);
    }

    // ------------------------------------------------------------------ AR(1) jitter statistics

    [Fact]
    public void JitterAttenuationMatchesAr1StatisticsAndTheory()
    {
        const double Sigma = 0.0004;
        const double Theta = Divergence;
        OpticalEnvironment environment = CreateEnvironment();
        DircmSpec noisy = CreateLamp(jitterSigmaRad: Sigma);
        DircmSpec quiet = CreateLamp(jitterSigmaRad: 0.0);
        DircmCue cue = Cue(ForwardWorld, rangeM: 2000.0, token: 4u);
        SpectralBandMask effective = SpectralBandMask.Swir | SpectralBandMask.MwirCont;
        double area = SpotArea(2000.0, Theta);
        OpticalPathResult path = EvaluatePath(environment, TurretOrigin, Offset(TurretOrigin, ForwardWorld, 2000.0), effective, Theta);
        double baseSwir = 100.0 * path.GetTransmittanceLin(SpectralBand.Swir) / area;
        double baseMwir = 100.0 * path.GetTransmittanceLin(SpectralBand.MwirCont) / area;
        double baseTotal = baseSwir + baseMwir;

        // Sigma = 0: the AR(1) process stays exactly at zero, pointing attenuation is exactly one.
        DircmState quietState = DircmKernel.InitializeState(quiet, 31415UL);
        for (int i = 0; i < 200; i++)
        {
            DircmState prior = quietState;
            Assert.True(DircmKernel.Evaluate(quiet, in prior, in cue, TurretOrigin, IdentityMount, in environment, i * Dt, Dt, out quietState, out DircmBeam quietBeam, out DircmDiagnostics quietDiag));
            Assert.Equal(0.0, quietState.JitterXRad);
            Assert.Equal(0.0, quietState.JitterYRad);
            Assert.Equal(1.0, quietDiag.PointingAttenuationLin);
            AssertClose(baseTotal, quietDiag.OnDomeIrradianceTotalWm2, 1e-12);
            AssertClose(baseMwir, BandValue(quietBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-12);
        }

        // Sigma > 0: deterministic, nonzero jitter; each tick's attenuation is exactly exp(-2*delta^2/theta^2).
        const int Ticks = 20000;
        DircmState noisyState = DircmKernel.InitializeState(noisy, 271828UL);
        double sumAttenuation = 0.0;
        double sumJitterSquared = 0.0;
        double sumJitterSquaredX = 0.0;
        double sumJitterSquaredY = 0.0;
        int nonzeroJitterTicks = 0;
        for (int i = 0; i < Ticks; i++)
        {
            DircmState prior = noisyState;
            Assert.True(DircmKernel.Evaluate(noisy, in prior, in cue, TurretOrigin, IdentityMount, in environment, i * Dt, Dt, out noisyState, out DircmBeam beam, out DircmDiagnostics diag));
            Assert.True(beam.Valid);
            Assert.Equal(0.0, diag.AimErrorRad);
            Assert.Equal(0.0, diag.AimErrorAzimuthRad);
            Assert.Equal(0.0, diag.AimErrorElevationRad);
            double jx = diag.JitterXRad;
            double jy = diag.JitterYRad;
            Assert.Equal(noisyState.JitterXRad, jx);
            Assert.Equal(noisyState.JitterYRad, jy);
            Assert.True(double.IsFinite(jx) && double.IsFinite(jy));
            if (jx != 0.0 || jy != 0.0)
            {
                nonzeroJitterTicks++;
            }

            double deltaSquared = (jx + diag.AimErrorAzimuthRad) * (jx + diag.AimErrorAzimuthRad) + (jy + diag.AimErrorElevationRad) * (jy + diag.AimErrorElevationRad);
            double expectedAttenuation = Math.Exp(-2.0 * deltaSquared / (Theta * Theta));
            AssertClose(expectedAttenuation, diag.PointingAttenuationLin, 1e-12);
            Assert.True(diag.PointingAttenuationLin <= 1.0);
            AssertClose(baseMwir * expectedAttenuation, BandValue(beam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-11);
            AssertClose(baseTotal * expectedAttenuation, diag.OnDomeIrradianceTotalWm2, 1e-11);
            sumAttenuation += diag.PointingAttenuationLin;
            sumJitterSquaredX += jx * jx;
            sumJitterSquaredY += jy * jy;
            sumJitterSquared += deltaSquared;
        }

        Assert.True(nonzeroJitterTicks > Ticks - 5);
        double meanAttenuation = sumAttenuation / Ticks;
        double meanJx2 = sumJitterSquaredX / Ticks;
        double meanJy2 = sumJitterSquaredY / Ticks;

        // For independent stationary N(0, sigma^2) axes, E[exp(-2*(x^2+y^2)/theta^2)] = 1 / (1 + 4*sigma^2/theta^2).
        double theoreticalMeanAttenuation = 1.0 / (1.0 + (4.0 * Sigma * Sigma / (Theta * Theta)));
        Assert.InRange(meanAttenuation, theoreticalMeanAttenuation - 0.02, theoreticalMeanAttenuation + 0.02);
        Assert.InRange(meanAttenuation, 0.84, 0.89);
        Assert.True(meanAttenuation < 1.0);
        Assert.True(meanAttenuation < theoreticalMeanAttenuation + 0.02);

        // AR(1) stationary variance: each axis has variance sigma^2 and the axes are uncorrelated.
        Assert.InRange(meanJx2, 0.85 * Sigma * Sigma, 1.15 * Sigma * Sigma);
        Assert.InRange(meanJy2, 0.85 * Sigma * Sigma, 1.15 * Sigma * Sigma);
        AssertClose(2.0 * Sigma * Sigma, sumJitterSquared / Ticks, 0.2);

        // Positive jitter strictly lowers the mean attenuation relative to the sigma = 0 turret.
        double meanQuiet = 1.0;
        Assert.True(meanAttenuation < meanQuiet);
        Assert.True(meanAttenuation * baseTotal < baseTotal);

        // Correlation time matters: a much shorter tau decorrelates faster and a much longer tau freezes the jitter.
        DircmSpec slowJitter = new DircmSpec
        {
            Kind = DircmKind.ArcLamp,
            EmissionBands = SpectralBandMask.Swir | SpectralBandMask.MwirCont,
            PowerW = 200.0,
            DivergenceRad = Theta,
            JitterSigmaRad = Sigma,
            JitterCorrelationTimeS = 100.0,
            MaxSlewRateRadps = 3.0,
            ModulationFrequencyHz = 40.0,
        };
        DircmState slowState = DircmKernel.InitializeState(slowJitter, 271828UL);
        Assert.True(DircmKernel.Evaluate(slowJitter, in slowState, in cue, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState slowNext1, out _, out DircmDiagnostics slowDiag1));
        Assert.True(DircmKernel.Evaluate(slowJitter, in slowNext1, in cue, TurretOrigin, IdentityMount, in environment, Dt, Dt, out DircmState slowNext2, out _, out DircmDiagnostics slowDiag2));
        // With tau = 100 s the per-tick innovation sigma*sqrt(1 - phi^2) is only ~0.014*sigma, so the state barely moves in one tick.
        Assert.True(Math.Abs(slowDiag2.JitterXRad - slowDiag1.JitterXRad) < 0.1 * Sigma);
        Assert.True(Math.Abs(slowNext2.JitterYRad - slowNext1.JitterYRad) < 0.1 * Sigma);
        Assert.True(Math.Abs(slowNext2.JitterXRad) < 2.0 * Sigma);
        Assert.True(Math.Abs(slowNext2.JitterYRad) < 2.0 * Sigma);
    }

    // ------------------------------------------------------------------ slew lag

    [Fact]
    public void SlewLagCreatesAimErrorAndAttenuatesBeam()
    {
        OpticalEnvironment environment = CreateEnvironment();
        double theta = Divergence;
        const double CueAz = 0.004;
        double cosAz = Math.Cos(CueAz);
        double sinAz = Math.Sin(CueAz);
        var cueDirection = new Vec3d(cosAz, sinAz, 0.0);
        DircmCue cue = Cue(cueDirection, rangeM: 2000.0, token: 8u);

        // Slow turret: 0.2 rad/s, dt 0.01 -> at most 2 mrad per tick, exactly one beam width.
        var spec = new DircmSpec
        {
            Kind = DircmKind.ArcLamp,
            EmissionBands = SpectralBandMask.Swir | SpectralBandMask.MwirCont,
            PowerW = 200.0,
            DivergenceRad = theta,
            JitterSigmaRad = 0.0,
            JitterCorrelationTimeS = 0.05,
            MaxSlewRateRadps = 0.2,
            ModulationFrequencyHz = 40.0,
        };
        double area = SpotArea(2000.0, theta);
        SpectralBandMask effective = SpectralBandMask.Swir | SpectralBandMask.MwirCont;
        Vec3d target = Offset(TurretOrigin, cueDirection, 2000.0);
        OpticalPathResult path = EvaluatePath(environment, TurretOrigin, target, effective, theta);
        double tauSwir = path.GetTransmittanceLin(SpectralBand.Swir);
        double tauMwir = path.GetTransmittanceLin(SpectralBand.MwirCont);
        double fullSwir = 100.0 * tauSwir / area;
        double fullMwir = 100.0 * tauMwir / area;

        // Tick 1: the turret has slewed only 2 mrad of the 4 mrad cue; the 2 mrad residual is one beam width,
        // so the Gaussian pointing factor is exp(-2).
        DircmState state = DircmKernel.InitializeState(spec, 1UL);
        Assert.True(DircmKernel.Evaluate(spec, in state, in cue, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState tick1, out DircmBeam beam1, out DircmDiagnostics diag1));
        Assert.True(beam1.Valid);
        AssertClose(0.002, tick1.TurretAzimuthRad, 0.0);
        Assert.Equal(0.002, tick1.TurretAzimuthRad);
        Assert.Equal(0.0, tick1.TurretElevationRad);
        AssertClose(CueAz, diag1.CueAzimuthRad, 1e-12);
        AssertClose(CueAz, diag1.DesiredAzimuthRad, 1e-12);
        AssertClose(0.002, diag1.AimErrorAzimuthRad, 1e-9);
        AssertClose(0.0, diag1.AimErrorElevationRad, 1e-12);
        AssertClose(0.002, diag1.AimErrorRad, 1e-9);
        AssertClose(Math.Exp(-2.0), diag1.PointingAttenuationLin, 1e-9);
        AssertClose(Math.Exp(-2.0), Math.Exp(-2.0 * diag1.AimErrorRad * diag1.AimErrorRad / (theta * theta)), 1e-9);
        AssertClose(fullSwir * Math.Exp(-2.0), BandValue(beam1.OnDomeIrradianceWm2, SpectralBand.Swir), 1e-8);
        AssertClose(fullMwir * Math.Exp(-2.0), BandValue(beam1.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-8);
        Assert.True(tick1.TurretAzimuthRad <= 0.2 * Dt);

        // Tick 2: the remaining 2 mrad is exactly reachable; the turret lands on the cue and the beam is full power.
        Assert.True(DircmKernel.Evaluate(spec, in tick1, in cue, TurretOrigin, IdentityMount, in environment, Dt, Dt, out DircmState tick2, out DircmBeam beam2, out DircmDiagnostics diag2));
        Assert.True(beam2.Valid);
        AssertClose(CueAz, tick2.TurretAzimuthRad, 1e-12);
        Assert.True(diag2.AimErrorRad < 1e-12);
        Assert.True(diag2.PointingAttenuationLin > 1.0 - 1e-12);
        AssertClose(fullSwir, BandValue(beam2.OnDomeIrradianceWm2, SpectralBand.Swir), 1e-10);
        AssertClose(fullMwir, BandValue(beam2.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-10);
        Assert.True(BandValue(beam2.OnDomeIrradianceWm2, SpectralBand.MwirCont) > BandValue(beam1.OnDomeIrradianceWm2, SpectralBand.MwirCont));

        // Further ticks hold the aim and keep full irradiance.
        DircmState settled = tick2;
        for (int i = 2; i < 12; i++)
        {
            DircmState prior = settled;
            Assert.True(DircmKernel.Evaluate(spec, in prior, in cue, TurretOrigin, IdentityMount, in environment, i * Dt, Dt, out settled, out DircmBeam held, out DircmDiagnostics heldDiag));
            Assert.True(held.Valid);
            AssertClose(fullMwir, BandValue(held.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-12);
            Assert.True(heldDiag.AimErrorRad < 1e-12);
            AssertClose(1.0, heldDiag.PointingAttenuationLin, 1e-12);
        }

        DircmKernel.ValidateState(settled, spec);

        // Elevation slew: a cue 3 mrad above the aim moves the elevation axis by 2 mrad in one tick; the residual
        // 1 mrad produces a positive elevation aim error and exp(-2*(0.001/0.002)^2) = exp(-0.5) attenuation.
        DircmCue upCue = Cue(new Vec3d(Math.Cos(0.003), 0.0, -Math.Sin(0.003)), rangeM: 2000.0, token: 8u);
        DircmState upState = DircmKernel.InitializeState(spec, 1UL);
        Assert.True(DircmKernel.Evaluate(spec, in upState, in upCue, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState upTick1, out DircmBeam upBeam, out DircmDiagnostics upDiag));
        Assert.True(upBeam.Valid);
        AssertClose(0.003, upDiag.CueElevationRad, 1e-12);
        AssertClose(0.002, upTick1.TurretElevationRad, 0.0);
        Assert.Equal(0.002, upTick1.TurretElevationRad);
        AssertClose(0.001, upDiag.AimErrorElevationRad, 1e-9);
        AssertClose(0.0, upDiag.AimErrorAzimuthRad, 1e-12);
        AssertClose(0.001, upDiag.AimErrorRad, 1e-9);
        AssertClose(Math.Exp(-0.5), upDiag.PointingAttenuationLin, 1e-8);
        AssertClose(-Math.Sin(0.002), upBeam.DirectionWorld.Z, 1e-12); // actual aim is only 2 mrad up
        AssertClose(1.0, Math.Sqrt((upBeam.DirectionWorld.X * upBeam.DirectionWorld.X) + (upBeam.DirectionWorld.Y * upBeam.DirectionWorld.Y) + (upBeam.DirectionWorld.Z * upBeam.DirectionWorld.Z)), 1e-12);
        Assert.True(upBeam.DirectionWorld.Z < 0.0); // FRD +Z is down, so up is negative Z
        double upArea = SpotArea(2000.0, theta);
        double upTauMwir = EvaluatePath(environment, TurretOrigin, Offset(TurretOrigin, new Vec3d(Math.Cos(0.003), 0.0, -Math.Sin(0.003)), 2000.0), effective, theta).GetTransmittanceLin(SpectralBand.MwirCont);
        AssertClose(100.0 * upTauMwir / upArea * upDiag.PointingAttenuationLin, BandValue(upBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-11);

        // Large slew lag: a 0.5 rad cue is still in FOR, but after one 2 mrad step the pointing factor underflows to zero.
        DircmCue farCue = Cue(new Vec3d(Math.Cos(0.5), Math.Sin(0.5), 0.0), rangeM: 2000.0, token: 8u);
        DircmState farState = DircmKernel.InitializeState(spec, 1UL);
        bool farValid = DircmKernel.Evaluate(spec, in farState, in farCue, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState farNext, out DircmBeam farBeam, out DircmDiagnostics farDiag);
        Assert.False(farValid);
        Assert.False(farBeam.Valid);
        Assert.True(farDiag.Engaged);
        Assert.True(farDiag.InFieldOfRegard);
        Assert.True(farDiag.SpectralOverlap);
        Assert.True(farDiag.PathEvaluated);
        AssertClose(0.002, farNext.TurretAzimuthRad, 0.0);
        AssertClose(0.5, farDiag.DesiredAzimuthRad, 1e-12);
        Assert.True(farDiag.AimErrorRad > 0.49 && farDiag.AimErrorRad < 0.5);
        Assert.Equal(0.0, farDiag.PointingAttenuationLin);
        Assert.Equal(0.0, farDiag.OnDomeIrradianceTotalWm2);
        AssertAllBandsZero(farBeam.OnDomeIrradianceWm2);
        AssertFiniteProperties(farDiag);
        DircmKernel.ValidateState(farNext, spec);

        // The lagging turret keeps slewing at exactly the finite rate until it reaches the cue.
        DircmState slewState = farNext;
        double previousAz = slewState.TurretAzimuthRad;
        for (int i = 1; i <= 300; i++)
        {
            DircmKernel.Evaluate(spec, in slewState, in farCue, TurretOrigin, IdentityMount, in environment, i * Dt, Dt, out DircmState slewNext, out _, out DircmDiagnostics slewDiag);
            double step = slewNext.TurretAzimuthRad - previousAz;
            Assert.True(step >= 0.0);
            Assert.True(step <= (0.2 * Dt) + 1e-15);
            if (slewNext.TurretAzimuthRad < 0.5 - 1e-9)
            {
                AssertClose(0.2 * Dt, step, 1e-9);
            }

            double expectedPointing = Math.Exp(-2.0 * slewDiag.AimErrorRad * slewDiag.AimErrorRad / (0.002 * 0.002));
            AssertClose(expectedPointing, slewDiag.PointingAttenuationLin, 1e-9);
            if (0.5 - slewNext.TurretAzimuthRad > 0.06)
            {
                // More than 30 beam widths off target: the Gaussian pointing factor underflows to exactly zero.
                Assert.Equal(0.0, slewDiag.PointingAttenuationLin);
                Assert.Equal(0.0, slewDiag.OnDomeIrradianceTotalWm2);
            }
            else
            {
                // Within ~30 beam widths the delivered irradiance is tiny (possibly subnormal) but never negative or non-finite.
                Assert.True(slewDiag.OnDomeIrradianceTotalWm2 >= 0.0 && double.IsFinite(slewDiag.OnDomeIrradianceTotalWm2));
            }

            previousAz = slewNext.TurretAzimuthRad;
            slewState = slewNext;
            DircmKernel.ValidateState(slewState, spec);
        }

        AssertClose(0.5, slewState.TurretAzimuthRad, 1e-12);
        Assert.True(DircmKernel.Evaluate(spec, in slewState, in farCue, TurretOrigin, IdentityMount, in environment, 4.0, Dt, out _, out DircmBeam arrivedBeam, out DircmDiagnostics arrivedDiag));
        Assert.True(arrivedBeam.Valid);
        Assert.True(arrivedDiag.AimErrorRad < 1e-9);
    }

    // ------------------------------------------------------------------ FOR / clamping / grounding

    [Fact]
    public void OutOfForCueBlocksBeamAndClampsTurretWhileSlewingWithinFor()
    {
        OpticalEnvironment environment = CreateEnvironment();
        DircmSpec spec = CreateLamp(); // default FOR: az [-60, 60] deg, el [-30, 60] deg; slew 3 rad/s -> 0.03 rad/tick
        Assert.Equal(-Math.PI / 3.0, spec.AzimuthMinRad);
        Assert.Equal(Math.PI / 3.0, spec.AzimuthMaxRad);
        Assert.Equal(-Math.PI / 6.0, spec.ElevationMinRad);
        Assert.Equal(Math.PI / 3.0, spec.ElevationMaxRad);

        // Azimuth beyond the FOR: +80 deg. The desired target clamps to the +60 deg boundary, the turret slews
        // finitely toward it, but the cue itself is outside the FOR, so the irradiance is exactly zero.
        double cueAz = 80.0 * Math.PI / 180.0;
        var azCueDir = new Vec3d(Math.Cos(cueAz), Math.Sin(cueAz), 0.0);
        DircmCue azCue = Cue(azCueDir, rangeM: 2000.0, token: 3u);
        DircmState state = DircmKernel.InitializeState(spec, 21UL);
        for (int i = 0; i < 100; i++)
        {
            bool valid = DircmKernel.Evaluate(spec, in state, in azCue, TurretOrigin, IdentityMount, in environment, i * Dt, Dt, out DircmState next, out DircmBeam beam, out DircmDiagnostics diag);
            Assert.False(valid);
            Assert.False(beam.Valid);
            Assert.False(diag.InFieldOfRegard);
            Assert.True(diag.Engaged);
            Assert.True(diag.CueAccepted);
            Assert.True(diag.SpectralOverlap);
            Assert.False(diag.PathEvaluated);
            Assert.False(diag.BlockedByObstruction);
            Assert.False(diag.BlockedByClouds);
            Assert.False(diag.BlockedByAttenuation);
            Assert.Equal(0.0, diag.PathTransmittanceLin);
            Assert.Equal(0.0, diag.OnDomeIrradianceTotalWm2);
            Assert.Equal(0.0, diag.OnDomeIrradianceInBandWm2);
            Assert.Equal(0.0, diag.OnDomeIrradiancePeakBandWm2);
            AssertAllBandsZero(beam.OnDomeIrradianceWm2);
            AssertClose(cueAz, diag.CueAzimuthRad, 1e-12);
            AssertClose(spec.AzimuthMaxRad, diag.DesiredAzimuthRad, 0.0);
            Assert.Equal(spec.AzimuthMaxRad, diag.DesiredAzimuthRad);
            Assert.Equal(0.0, diag.DesiredElevationRad);
            Assert.True(diag.AimErrorRad > 0.3); // still far from the cue while outside the FOR
            Assert.True(next.TurretAzimuthRad >= 0.0 && next.TurretAzimuthRad <= spec.AzimuthMaxRad);
            Assert.True(next.TurretAzimuthRad >= state.TurretAzimuthRad - 1e-15);
            Assert.True(next.TurretAzimuthRad - state.TurretAzimuthRad <= (spec.MaxSlewRateRadps * Dt) + 1e-12);
            if (i == 0)
            {
                Assert.Equal(0.03, next.TurretAzimuthRad);
            }

            state = next;
            DircmKernel.ValidateState(state, spec);
            AssertFiniteProperties(beam);
            AssertFiniteProperties(diag);
        }

        // After enough ticks the turret parks on the +60 deg FOR boundary, never beyond it, still with zero beam.
        Assert.Equal(spec.AzimuthMaxRad, state.TurretAzimuthRad);
        Assert.Equal(0.0, state.TurretElevationRad);
        Assert.True(state.Engaged);
        Assert.False(DircmKernel.Evaluate(spec, in state, in azCue, TurretOrigin, IdentityMount, in environment, 2.0, Dt, out DircmState parked, out DircmBeam parkedBeam, out DircmDiagnostics parkedDiag));
        Assert.False(parkedBeam.Valid);
        Assert.False(parkedDiag.InFieldOfRegard);
        AssertAllBandsZero(parkedBeam.OnDomeIrradianceWm2);
        Assert.Equal(spec.AzimuthMaxRad, parked.TurretAzimuthRad);
        Assert.True(parkedDiag.AimErrorRad > 0.3);

        // Elevation below the FOR: -45 deg clamps to the -30 deg boundary and still delivers exactly zero.
        double downEl = -45.0 * Math.PI / 180.0;
        var downCueDir = new Vec3d(Math.Cos(downEl), 0.0, -Math.Sin(downEl));
        DircmCue downCue = Cue(downCueDir, rangeM: 2000.0, token: 3u);
        DircmState downState = DircmKernel.InitializeState(spec, 21UL);
        bool downValid = DircmKernel.Evaluate(spec, in downState, in downCue, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState downNext, out DircmBeam downBeam, out DircmDiagnostics downDiag);
        Assert.False(downValid);
        Assert.False(downDiag.InFieldOfRegard);
        Assert.False(downBeam.Valid);
        AssertClose(downEl, downDiag.CueElevationRad, 1e-12);
        Assert.Equal(spec.ElevationMinRad, downDiag.DesiredElevationRad);
        Assert.Equal(-0.03, downNext.TurretElevationRad);
        Assert.Equal(0.0, downNext.TurretAzimuthRad);
        AssertAllBandsZero(downBeam.OnDomeIrradianceWm2);
        for (int i = 1; i < 60; i++)
        {
            DircmState downPrior = downNext;
            DircmKernel.Evaluate(spec, in downPrior, in downCue, TurretOrigin, IdentityMount, in environment, i * Dt, Dt, out downNext, out downBeam, out DircmDiagnostics downLoopDiag);
            Assert.False(downBeam.Valid);
            Assert.False(downLoopDiag.InFieldOfRegard);
            AssertAllBandsZeroIn(downBeam.OnDomeIrradianceWm2);
        }

        Assert.Equal(spec.ElevationMinRad, downNext.TurretElevationRad);

        // A ventral-only turret (downward FOR): InitializeState parks on the nearest valid elevation and ValidateState accepts it.
        var ventral = new DircmSpec
        {
            Kind = DircmKind.ArcLamp,
            EmissionBands = SpectralBandMask.MwirCont,
            PowerW = 500.0,
            DivergenceRad = Divergence,
            JitterSigmaRad = 0.0,
            MaxSlewRateRadps = 3.0,
            ElevationMinRad = -Math.PI / 2.0,
            ElevationMaxRad = -Math.PI / 6.0,
            ModulationFrequencyHz = 40.0,
        };
        DircmState ventralState = DircmKernel.InitializeState(ventral, 21UL);
        Assert.Equal(0.0, ventralState.TurretAzimuthRad);
        Assert.Equal(-Math.PI / 6.0, ventralState.TurretElevationRad);
        DircmKernel.ValidateState(ventralState, ventral);

        // Threat directly above a ventral-only turret: out of FOR -> zero jamming.
        DircmCue aboveCue = Cue(new Vec3d(0.0, 0.0, -1.0), rangeM: 1500.0, token: 13u);
        for (int i = 0; i < 20; i++)
        {
            bool valid = DircmKernel.Evaluate(ventral, in ventralState, in aboveCue, TurretOrigin, IdentityMount, in environment, i * Dt, Dt, out DircmState vNext, out DircmBeam vBeam, out DircmDiagnostics vDiag);
            Assert.False(valid);
            Assert.False(vBeam.Valid);
            Assert.False(vDiag.InFieldOfRegard);
            Assert.True(vDiag.Engaged);
            Assert.True(vDiag.SpectralOverlap);
            Assert.Equal(-Math.PI / 6.0, vDiag.DesiredElevationRad);
            AssertClose(Math.PI / 2.0, vDiag.CueElevationRad, 1e-12);
            Assert.Equal(-Math.PI / 6.0, vNext.TurretElevationRad); // already parked at the nearest FOR boundary
            Assert.Equal(0.0, vDiag.OnDomeIrradianceTotalWm2);
            AssertAllBandsZero(vBeam.OnDomeIrradianceWm2);
            ventralState = vNext;
            DircmKernel.ValidateState(ventralState, ventral);
        }

        // A default-zero prior is accepted for the ventral-only spec: the turret is parked into the FOR before slewing.
        DircmCue downCue2 = Cue(new Vec3d(Math.Cos(0.7), 0.0, Math.Sin(0.7)), rangeM: 1500.0, token: 13u); // el = -0.7 rad, inside ventral FOR [-pi/2, -pi/6]
        bool fromDefault = DircmKernel.Evaluate(ventral, default, in downCue2, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState vDefaultNext, out DircmBeam vDefaultBeam, out DircmDiagnostics vDefaultDiag);
        Assert.True(vDefaultDiag.InFieldOfRegard);
        Assert.True(vDefaultDiag.CueAccepted);
        AssertClose(-0.7, vDefaultDiag.DesiredElevationRad, 1e-12);
        AssertClose(-0.7, vDefaultDiag.CueElevationRad, 1e-12);
        Assert.True(vDefaultNext.TurretElevationRad >= -Math.PI / 2.0 && vDefaultNext.TurretElevationRad <= -Math.PI / 6.0);
        Assert.True(vDefaultNext.TurretElevationRad <= -Math.PI / 6.0);
        AssertClose(-Math.PI / 6.0 - 0.03, vDefaultNext.TurretElevationRad, 1e-12); // parked at the FOR boundary, then slews 3 rad/s * 0.01 s downward toward the cue
        DircmKernel.ValidateState(vDefaultNext, ventral);
        AssertFiniteProperties(vDefaultBeam);
        AssertFiniteProperties(vDefaultDiag);

        // In-FOR but far off the current aim: the turret slews 0.03 rad per tick, and once settled on the +50 deg
        // cue the beam is valid with the analytic clear-air irradiance.
        double inForAz = 50.0 * Math.PI / 180.0;
        var inForDir = new Vec3d(Math.Cos(inForAz), Math.Sin(inForAz), 0.0);
        DircmCue inForCue = Cue(inForDir, rangeM: 2000.0, token: 14u);
        DircmState inForState = DircmKernel.InitializeState(spec, 22UL);
        int ticksToSettle = 0;
        DircmBeam lastBeam = default;
        DircmDiagnostics lastDiag = default;
        for (int i = 0; i < 40; i++)
        {
            DircmState inForPrior = inForState;
            DircmKernel.Evaluate(spec, in inForPrior, in inForCue, TurretOrigin, IdentityMount, in environment, i * Dt, Dt, out inForState, out lastBeam, out lastDiag);
            DircmKernel.ValidateState(inForState, spec);
            if (i == 0)
            {
                Assert.False(lastBeam.Valid); // 50 deg lag is far outside the 2 mrad beam
                Assert.Equal(0.03, inForState.TurretAzimuthRad);
                Assert.True(lastDiag.InFieldOfRegard);
                Assert.True(lastDiag.Engaged);
                Assert.Equal(0.0, lastDiag.OnDomeIrradianceTotalWm2);
                AssertAllBandsZero(lastBeam.OnDomeIrradianceWm2);
            }

            if (lastBeam.Valid && ticksToSettle == 0)
            {
                ticksToSettle = i + 1;
            }
        }

        Assert.True(ticksToSettle > 1);
        Assert.True(lastBeam.Valid);
        Assert.True(lastDiag.InFieldOfRegard);
        AssertClose(inForAz, inForState.TurretAzimuthRad, 1e-12);
        AssertClose(inForAz, lastDiag.DesiredAzimuthRad, 1e-12);
        Assert.True(lastDiag.AimErrorRad < 1e-12);
        AssertClose(1.0, lastDiag.PointingAttenuationLin, 1e-12);
        double inForArea = SpotArea(2000.0, Divergence);
        OpticalPathResult inForPath = EvaluatePath(environment, TurretOrigin, Offset(TurretOrigin, inForDir, 2000.0), SpectralBandMask.Swir | SpectralBandMask.MwirCont, Divergence);
        AssertClose(100.0 * inForPath.GetTransmittanceLin(SpectralBand.Swir) / inForArea, BandValue(lastBeam.OnDomeIrradianceWm2, SpectralBand.Swir), 1e-12);
        AssertClose(100.0 * inForPath.GetTransmittanceLin(SpectralBand.MwirCont) / inForArea, BandValue(lastBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-12);
    }

    [Fact]
    public void BodyFrameMountRotationAndElevationSignConvention()
    {
        OpticalEnvironment environment = CreateEnvironment();
        DircmSpec spec = CreateLamp(); // sigma 0, slew 3 rad/s
        // Fast slew variant so a single tick reaches any target used here.
        var fast = new DircmSpec
        {
            Kind = DircmKind.ArcLamp,
            EmissionBands = SpectralBandMask.Swir | SpectralBandMask.MwirCont,
            PowerW = 200.0,
            DivergenceRad = Divergence,
            JitterSigmaRad = 0.0,
            JitterCorrelationTimeS = 0.05,
            MaxSlewRateRadps = 100.0,
            ModulationFrequencyHz = 40.0,
        };
        double area = SpotArea(2000.0, Divergence);
        SpectralBandMask effective = SpectralBandMask.Swir | SpectralBandMask.MwirCont;

        // Baseline: identity mount, cue along world +X -> local +X, az = el = 0.
        DircmState baseState = DircmKernel.InitializeState(spec, 31UL);
        Assert.True(DircmKernel.Evaluate(spec, in baseState, Cue(ForwardWorld, rangeM: 2000.0, token: 1u), TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState baseNext, out DircmBeam baseBeam, out DircmDiagnostics baseDiag));
        Assert.True(baseBeam.Valid);
        Assert.Equal(ForwardWorld, baseBeam.DirectionWorld);
        Assert.Equal(0.0, baseDiag.CueAzimuthRad);
        Assert.Equal(0.0, baseDiag.CueElevationRad);
        AssertClose(0.0, baseNext.TurretAzimuthRad, 0.0);
        AssertClose(0.0, baseNext.TurretElevationRad, 0.0);

        // Mount yawed +90 deg about world Z: mount +X (forward) points along world +Y, mount +Y along world -X.
        var yaw90 = new Quatd(0.0, 0.0, Math.Sin(Math.PI / 4.0), Math.Cos(Math.PI / 4.0));
        DircmCue worldPlusY = Cue(new Vec3d(0.0, 1.0, 0.0), rangeM: 2000.0, token: 1u);
        DircmState yawState = DircmKernel.InitializeState(fast, 31UL);
        Assert.True(DircmKernel.Evaluate(fast, in yawState, in worldPlusY, TurretOrigin, yaw90, in environment, 0.0, Dt, out DircmState yawNext, out DircmBeam yawBeam, out DircmDiagnostics yawDiag));
        Assert.True(yawBeam.Valid);
        AssertClose(0.0, yawDiag.CueAzimuthRad, 1e-12); // world +Y is ahead of the yawed airframe
        AssertClose(0.0, yawDiag.CueElevationRad, 1e-12);
        Assert.True(yawDiag.InFieldOfRegard);
        AssertClose(0.0, yawNext.TurretAzimuthRad, 1e-12);
        AssertClose(0.0, yawNext.TurretElevationRad, 1e-12);
        AssertClose(0.0, yawBeam.DirectionWorld.X, 1e-12);
        AssertClose(1.0, yawBeam.DirectionWorld.Y, 1e-12);
        AssertClose(0.0, yawBeam.DirectionWorld.Z, 1e-12);
        OpticalPathResult yawPath = EvaluatePath(environment, TurretOrigin, Add(TurretOrigin, new Vec3d(0.0, 2000.0, 0.0)), effective, Divergence);
        AssertClose(100.0 * yawPath.GetTransmittanceLin(SpectralBand.MwirCont) / area, BandValue(yawBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-12);
        AssertClose(BandValue(baseBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), BandValue(yawBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-12);
        AssertClose(baseDiag.OnDomeIrradianceTotalWm2, yawDiag.OnDomeIrradianceTotalWm2, 1e-12);

        // World +X seen from the same yawed mount is on the airframe's right-rear quarter: local az = -90 deg, outside the default FOR.
        DircmCue worldPlusX = Cue(ForwardWorld, rangeM: 2000.0, token: 1u);
        DircmState yawBlind = DircmKernel.InitializeState(fast, 31UL);
        bool blindValid = DircmKernel.Evaluate(fast, in yawBlind, in worldPlusX, TurretOrigin, yaw90, in environment, 0.0, Dt, out DircmState blindNext, out DircmBeam blindBeam, out DircmDiagnostics blindDiag);
        Assert.False(blindValid);
        Assert.False(blindBeam.Valid);
        Assert.False(blindDiag.InFieldOfRegard);
        AssertClose(-Math.PI / 2.0, blindDiag.CueAzimuthRad, 1e-12);
        AssertClose(0.0, blindDiag.CueElevationRad, 1e-12);
        Assert.Equal(-Math.PI / 3.0, blindDiag.DesiredAzimuthRad);
        Assert.Equal(0.0, blindDiag.OnDomeIrradianceTotalWm2);
        AssertAllBandsZero(blindBeam.OnDomeIrradianceWm2);
        Assert.True(blindDiag.Engaged);
        DircmKernel.ValidateState(blindNext, fast);

        // Elevation sign: positive elevation means up, which is world -Z for the identity mount (FRD +Z is down).
        DircmCue elevated = Cue(new Vec3d(Math.Cos(0.3), 0.0, -Math.Sin(0.3)), rangeM: 2000.0, token: 1u);
        DircmState elState = DircmKernel.InitializeState(fast, 31UL);
        Assert.True(DircmKernel.Evaluate(fast, in elState, in elevated, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState elNext, out DircmBeam elBeam, out DircmDiagnostics elDiag));
        Assert.True(elBeam.Valid);
        AssertClose(0.3, elDiag.CueElevationRad, 1e-12);
        AssertClose(0.3, elDiag.DesiredElevationRad, 1e-12);
        AssertClose(0.3, elDiag.TurretElevationRad, 1e-12);
        AssertClose(0.0, elDiag.CueAzimuthRad, 1e-12);
        AssertClose(0.0, elNext.TurretAzimuthRad, 1e-12);
        AssertClose(0.3, elNext.TurretElevationRad, 1e-12);
        Assert.True(elBeam.DirectionWorld.Z < 0.0);
        AssertClose(-Math.Sin(0.3), elBeam.DirectionWorld.Z, 1e-12);
        AssertClose(Math.Cos(0.3), elBeam.DirectionWorld.X, 1e-12);
        Assert.True(elDiag.InFieldOfRegard);
        Assert.True(elDiag.AimErrorRad < 1e-12);
        OpticalPathResult elPath = EvaluatePath(environment, TurretOrigin, Offset(TurretOrigin, new Vec3d(Math.Cos(0.3), 0.0, -Math.Sin(0.3)), 2000.0), effective, Divergence);
        AssertClose(100.0 * elPath.GetTransmittanceLin(SpectralBand.Swir) / area, BandValue(elBeam.OnDomeIrradianceWm2, SpectralBand.Swir), 1e-11);
        AssertClose(100.0 * elPath.GetTransmittanceLin(SpectralBand.MwirCont) / area, BandValue(elBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-11);

        // Negative elevation (down) points toward world +Z.
        DircmCue depressed = Cue(new Vec3d(Math.Cos(0.4), 0.0, Math.Sin(0.4)), rangeM: 2000.0, token: 1u);
        DircmState depState = DircmKernel.InitializeState(fast, 31UL);
        Assert.True(DircmKernel.Evaluate(fast, in depState, in depressed, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out _, out DircmBeam depBeam, out DircmDiagnostics depDiag));
        Assert.True(depBeam.Valid);
        AssertClose(-0.4, depDiag.CueElevationRad, 1e-12);
        AssertClose(-0.4, depDiag.TurretElevationRad, 1e-12);
        Assert.True(depBeam.DirectionWorld.Z > 0.0);
        AssertClose(Math.Sin(0.4), depBeam.DirectionWorld.Z, 1e-12);
        Assert.True(depDiag.InFieldOfRegard);

        // A 30 deg crane-up cue still points the beam above the horizon; the aim tracks the cue in world space.
        DircmCue steep = Cue(new Vec3d(Math.Cos(0.5), 0.0, -Math.Sin(0.5)), rangeM: 2000.0, token: 1u);
        DircmState steepState = DircmKernel.InitializeState(fast, 31UL);
        Assert.True(DircmKernel.Evaluate(fast, in steepState, in steep, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out _, out DircmBeam steepBeam, out DircmDiagnostics steepDiag));
        Assert.True(steepBeam.Valid);
        AssertClose(-Math.Sin(0.5), steepBeam.DirectionWorld.Z, 1e-10);
        AssertClose(Math.Cos(0.5), steepBeam.DirectionWorld.X, 1e-10);
        AssertClose(0.5, steepDiag.CueElevationRad, 1e-10);
        Assert.True(steepDiag.AimErrorRad < 1e-10);
    }

    // ------------------------------------------------------------------ single active threat / token policy

    [Fact]
    public void SingleActiveThreatTokenPolicyIgnoresCompetingCuesAndReleasesCleanly()
    {
        OpticalEnvironment environment = CreateEnvironment();
        // Fast slew (100 rad/s -> 1 rad per tick) so a new in-FOR threat is acquired in one tick for clean analytic checks.
        var spec = new DircmSpec
        {
            Kind = DircmKind.ArcLamp,
            EmissionBands = SpectralBandMask.Swir | SpectralBandMask.MwirCont,
            PowerW = 200.0,
            DivergenceRad = Divergence,
            JitterSigmaRad = 0.0,
            JitterCorrelationTimeS = 0.05,
            MaxSlewRateRadps = 100.0,
            ModulationFrequencyHz = 40.0,
        };
        double area2000 = SpotArea(2000.0, Divergence);
        SpectralBandMask effective = SpectralBandMask.Swir | SpectralBandMask.MwirCont;
        OpticalPathResult pathA = EvaluatePath(environment, TurretOrigin, Offset(TurretOrigin, ForwardWorld, 2000.0), effective, Divergence);
        double expectedA = 100.0 * pathA.GetTransmittanceLin(SpectralBand.MwirCont) / area2000;
        double expectedTotalA = 100.0 * (pathA.GetTransmittanceLin(SpectralBand.Swir) + pathA.GetTransmittanceLin(SpectralBand.MwirCont)) / area2000;

        DircmState state = DircmKernel.InitializeState(spec, 55UL);
        DircmCue cueA = Cue(ForwardWorld, rangeM: 2000.0, token: 11u);

        // Initial engagement on token 11.
        Assert.True(DircmKernel.Evaluate(spec, in state, in cueA, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState tick1, out DircmBeam beam1, out DircmDiagnostics diag1));
        Assert.True(diag1.CueAccepted);
        Assert.True(diag1.Engaged);
        Assert.Equal(11u, diag1.ActiveCueToken);
        Assert.Equal(11u, tick1.ActiveCueToken);
        Assert.True(tick1.Engaged);
        Assert.True(beam1.Valid);
        AssertClose(expectedA, BandValue(beam1.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-12);
        state = tick1;

        // A second confirmed threat (different nonzero token 22, different direction/range) is ignored while token 11 is active.
        double az22 = 20.0 * Math.PI / 180.0;
        var dir22 = new Vec3d(Math.Cos(az22), Math.Sin(az22), 0.0);
        DircmCue cueB = Cue(dir22, rangeM: 2500.0, token: 22u, domeCosine: 0.25, passband: SpectralBandMask.Lwir);
        for (int i = 0; i < 20; i++)
        {
            bool valid = DircmKernel.Evaluate(spec, in state, in cueB, TurretOrigin, IdentityMount, in environment, (i + 1) * Dt, Dt, out DircmState next, out DircmBeam beam, out DircmDiagnostics diag);
            Assert.True(valid);
            Assert.True(diag.CueRejected);
            Assert.True(diag.CueIgnoredCompetingToken);
            Assert.False(diag.CueRejectedInvalidFields);
            Assert.False(diag.CueAccepted);
            Assert.False(diag.CueReleased);
            Assert.True(diag.Engaged);
            Assert.Equal(11u, diag.ActiveCueToken);
            Assert.Equal(11u, next.ActiveCueToken);
            Assert.Equal(state.CueDirectionWorld, next.CueDirectionWorld);
            Assert.Equal(ForwardWorld, next.CueDirectionWorld);
            Assert.Equal(2000.0, next.CueRangeM);
            Assert.Equal(1.0, next.CueDomeCosineAlpha);
            Assert.Equal(SpectralBandMask.None, next.CuePassband);
            Assert.Equal(2000.0, diag.RangeM);
            AssertClose(0.0, diag.CueAzimuthRad, 0.0);
            AssertClose(0.0, diag.DesiredAzimuthRad, 0.0);
            AssertClose(0.0, next.TurretAzimuthRad, 0.0);
            AssertClose(0.0, next.TurretElevationRad, 0.0);
            Assert.True(beam.Valid);
            AssertClose(expectedA, BandValue(beam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-12);
            Assert.Equal(0.0, BandValue(beam.OnDomeIrradianceWm2, SpectralBand.Lwir));
            AssertClose(expectedTotalA, diag.OnDomeIrradianceTotalWm2, 1e-12);
            DircmKernel.ValidateState(next, spec);
            state = next;
        }

        // Same token 11 with an updated range/dome cosine is accepted and replaces the stored cue.
        DircmCue cueAUpdate = Cue(ForwardWorld, rangeM: 3000.0, token: 11u, domeCosine: 0.5);
        Assert.True(DircmKernel.Evaluate(spec, in state, in cueAUpdate, TurretOrigin, IdentityMount, in environment, 0.3, Dt, out DircmState updated, out DircmBeam updatedBeam, out DircmDiagnostics updatedDiag));
        Assert.True(updatedDiag.CueAccepted);
        Assert.False(updatedDiag.CueRejected);
        Assert.Equal(11u, updated.ActiveCueToken);
        Assert.Equal(3000.0, updated.CueRangeM);
        Assert.Equal(0.5, updated.CueDomeCosineAlpha);
        AssertClose(Math.Pow(0.5, 1.5), updatedDiag.DomeTransmissionLin, 0.0);
        OpticalPathResult path3000 = EvaluatePath(environment, TurretOrigin, Offset(TurretOrigin, ForwardWorld, 3000.0), effective, Divergence);
        double expected3000 = 100.0 * path3000.GetTransmittanceLin(SpectralBand.MwirCont) / SpotArea(3000.0, Divergence) * Math.Pow(0.5, 1.5);
        AssertClose(expected3000, BandValue(updatedBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-11);
        Assert.True(updatedBeam.Valid);
        state = updated;

        // An anonymous (token 0) update while token 11 is active is not a competing cue: it updates the stored
        // direction/range/passband/dome cosine but the stored active token is retained.
        DircmCue anonymousUpdate = Cue(new Vec3d(Math.Cos(0.2), Math.Sin(0.2), 0.0), rangeM: 1800.0, passband: SpectralBandMask.MwirCont, token: 0u, domeCosine: 1.0);
        Assert.True(DircmKernel.Evaluate(spec, in state, in anonymousUpdate, TurretOrigin, IdentityMount, in environment, 0.31, Dt, out DircmState anon, out DircmBeam anonBeam, out DircmDiagnostics anonDiag));
        Assert.True(anonDiag.CueAccepted);
        Assert.False(anonDiag.CueRejected);
        Assert.Equal(11u, anon.ActiveCueToken);
        Assert.Equal(11u, anonDiag.ActiveCueToken);
        Assert.Equal(1800.0, anon.CueRangeM);
        AssertClose(0.2, anonDiag.DesiredAzimuthRad, 1e-12);
        AssertClose(0.2, anon.TurretAzimuthRad, 1e-12);
        Assert.Equal(SpectralBandMask.MwirCont, anon.CuePassband);
        Assert.Equal(SpectralBandMask.MwirCont, anonDiag.EffectiveEmissionBands);
        Assert.True(anonBeam.Valid);
        Assert.Equal(0.0, BandValue(anonBeam.OnDomeIrradianceWm2, SpectralBand.Swir));
        double expectedAnon = 100.0 * EvaluatePath(environment, TurretOrigin, Offset(TurretOrigin, anon.CueDirectionWorld, 1800.0), SpectralBandMask.MwirCont, Divergence).GetTransmittanceLin(SpectralBand.MwirCont) / SpotArea(1800.0, Divergence);
        AssertClose(expectedAnon, BandValue(anonBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-11);
        state = anon;

        // Release: Valid == false clears the engagement and the token; the beam is invalid with zero irradiance.
        double heldAz = state.TurretAzimuthRad;
        double heldEl = state.TurretElevationRad;
        var release = new DircmCue { Valid = false, CueToken = 11u };
        Assert.False(DircmKernel.Evaluate(spec, in state, in release, TurretOrigin, IdentityMount, in environment, 0.32, Dt, out DircmState released, out DircmBeam releasedBeam, out DircmDiagnostics releasedDiag));
        Assert.True(releasedDiag.CueReleased);
        Assert.False(releasedDiag.Engaged);
        Assert.False(releasedDiag.CueAccepted);
        Assert.False(releasedDiag.CueRejected);
        Assert.Equal(0u, releasedDiag.ActiveCueToken);
        Assert.Equal(0.0, releasedDiag.RangeM);
        Assert.False(releasedDiag.InFieldOfRegard);
        Assert.False(releasedDiag.SpectralOverlap);
        Assert.Equal(SpectralBandMask.None, releasedDiag.EffectiveEmissionBands);
        Assert.False(releasedDiag.PathEvaluated);
        Assert.False(releasedBeam.Valid);
        AssertAllBandsZero(releasedBeam.OnDomeIrradianceWm2);
        Assert.Equal(0.0, releasedBeam.RangeM);
        Assert.False(released.Engaged);
        Assert.Equal(0u, released.ActiveCueToken);
        Assert.Equal(default, released.CueDirectionWorld);
        Assert.Equal(0.0, released.CueRangeM);
        Assert.Equal(0.0, released.CueDomeCosineAlpha);
        Assert.Equal(SpectralBandMask.None, released.CuePassband);
        AssertClose(heldAz, released.TurretAzimuthRad, 0.0); // turret holds its last aim
        AssertClose(heldEl, released.TurretElevationRad, 0.0);
        Assert.True(heldAz > 0.19); // anonymous update had slewed to +0.2 rad before the release
        DircmKernel.ValidateState(released, spec);
        state = released;

        // After release a new token is accepted and the turret slews to it in one tick at 100 rad/s.
        Assert.False(DircmKernel.Evaluate(spec, in state, in cueB, TurretOrigin, IdentityMount, in environment, 0.33, Dt, out DircmState reengaged, out DircmBeam reengagedBeam, out DircmDiagnostics reengagedDiag));
        Assert.True(reengagedDiag.CueAccepted);
        Assert.True(reengagedDiag.Engaged);
        Assert.Equal(22u, reengagedDiag.ActiveCueToken);
        Assert.Equal(22u, reengaged.ActiveCueToken);
        Assert.True(reengaged.Engaged);
        AssertClose(az22, reengagedDiag.CueAzimuthRad, 1e-12);
        AssertClose(az22, reengaged.TurretAzimuthRad, 1e-12);
        Assert.False(reengagedBeam.Valid); // accepted and tracked, but the LWIR-only victim shares no band with the SWIR/MWIR lamp
        Assert.Equal(SpectralBandMask.Lwir, reengaged.CuePassband);
        Assert.Equal(SpectralBandMask.None, reengagedDiag.EffectiveEmissionBands); // lamp emits SWIR/MWIR_Cont, this threat's victim passes LWIR only
        Assert.False(reengagedDiag.SpectralOverlap);
        Assert.True(reengagedDiag.CueAccepted);
        AssertAllBandsZero(reengagedBeam.OnDomeIrradianceWm2);
        Assert.False(reengagedBeam.Valid);
        DircmKernel.ValidateState(reengaged, spec);
        state = reengaged;

        // Same new token with an overlapping passband now delivers energy at the new direction/range.
        DircmCue cueBFull = Cue(dir22, rangeM: 2500.0, token: 22u, domeCosine: 1.0, passband: SpectralBandMask.MwirCont | SpectralBandMask.Swir);
        Assert.True(DircmKernel.Evaluate(spec, in state, in cueBFull, TurretOrigin, IdentityMount, in environment, 0.34, Dt, out DircmState bState, out DircmBeam bBeam, out DircmDiagnostics bDiag));
        Assert.True(bDiag.CueAccepted);
        Assert.True(bDiag.SpectralOverlap);
        Assert.Equal(22u, bState.ActiveCueToken);
        Assert.True(bBeam.Valid);
        OpticalPathResult pathB = EvaluatePath(environment, TurretOrigin, Offset(TurretOrigin, dir22, 2500.0), effective, Divergence);
        AssertClose(100.0 * pathB.GetTransmittanceLin(SpectralBand.MwirCont) / SpotArea(2500.0, Divergence), BandValue(bBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-11);
        AssertClose(100.0 * pathB.GetTransmittanceLin(SpectralBand.Swir) / SpotArea(2500.0, Divergence), BandValue(bBeam.OnDomeIrradianceWm2, SpectralBand.Swir), 1e-11);
        state = bState;

        // An initial anonymous engagement (token 0) is allowed, and since no nonzero token is active a later
        // confirmed nonzero token takes over the turret.
        DircmState fresh = DircmKernel.InitializeState(spec, 55UL);
        DircmCue anonymousFirst = Cue(new Vec3d(Math.Cos(0.1), Math.Sin(0.1), 0.0), rangeM: 2000.0, token: 0u);
        Assert.True(DircmKernel.Evaluate(spec, in fresh, in anonymousFirst, TurretOrigin, IdentityMount, in environment, 0.0, Dt, out DircmState anonState, out DircmBeam anonFirstBeam, out DircmDiagnostics anonFirstDiag));
        Assert.True(anonFirstDiag.CueAccepted);
        Assert.True(anonState.Engaged);
        Assert.Equal(0u, anonState.ActiveCueToken);
        Assert.True(anonFirstBeam.Valid);
        Assert.True(DircmKernel.Evaluate(spec, in anonState, in cueA, TurretOrigin, IdentityMount, in environment, Dt, Dt, out DircmState takeover, out DircmBeam takeoverBeam, out DircmDiagnostics takeoverDiag));
        Assert.True(takeoverDiag.CueAccepted);
        Assert.False(takeoverDiag.CueIgnoredCompetingToken);
        Assert.Equal(11u, takeover.ActiveCueToken);
        AssertClose(0.0, takeover.TurretAzimuthRad, 1e-12);
        Assert.True(takeoverBeam.Valid);
        AssertClose(expectedA, BandValue(takeoverBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-12);

        // Two missiles from opposite hemispheres against one turret: the first confirmed cue holds the turret; the
        // second is ignored and receives no beam. Releasing the first allows the second to be engaged.
        DircmCue opposite = Cue(new Vec3d(-1.0, 0.0, 0.0), rangeM: 1500.0, token: 99u);
        Assert.False(DircmKernel.Evaluate(spec, in anonState, in opposite, TurretOrigin, IdentityMount, in environment, Dt, Dt, out DircmState stillAnon, out DircmBeam stillAnonBeam, out DircmDiagnostics stillAnonDiag));
        // Anonymous active engagement is not token-protected; the nonzero confirmed cue replaces it rather than being ignored.
        Assert.True(stillAnonDiag.CueAccepted);
        Assert.Equal(99u, stillAnon.ActiveCueToken);
        Assert.False(stillAnonDiag.InFieldOfRegard); // directly behind is outside the default +/-60 deg FOR
        Assert.False(stillAnonBeam.Valid);
        AssertAllBandsZero(stillAnonBeam.OnDomeIrradianceWm2);
        Assert.False(DircmKernel.Evaluate(spec, in stillAnon, in cueA, TurretOrigin, IdentityMount, in environment, 2.0 * Dt, Dt, out DircmState held, out DircmBeam heldBeam, out DircmDiagnostics heldDiag));
        Assert.True(heldDiag.CueIgnoredCompetingToken);
        Assert.Equal(99u, held.ActiveCueToken);
        Assert.Equal(1500.0, held.CueRangeM);
        AssertAllBandsZero(heldBeam.OnDomeIrradianceWm2);
        Assert.False(heldBeam.Valid);
        Assert.False(DircmKernel.Evaluate(spec, in held, default, TurretOrigin, IdentityMount, in environment, 3.0 * Dt, Dt, out DircmState freed, out _, out DircmDiagnostics freedDiag));
        Assert.True(freedDiag.CueReleased);
        Assert.False(freed.Engaged);
        // The parked turret was at the +60 deg boundary, so the +X cue needs two ticks to slew back; after that the
        // second threat is served with the full analytic irradiance.
        DircmState secondServed = freed;
        DircmBeam secondBeam = default;
        DircmDiagnostics secondDiag = default;
        for (int i = 0; i < 4; i++)
        {
            DircmState prior = secondServed;
            DircmKernel.Evaluate(spec, in prior, in cueA, TurretOrigin, IdentityMount, in environment, (4 + i) * Dt, Dt, out secondServed, out secondBeam, out secondDiag);
            DircmKernel.ValidateState(secondServed, spec);
        }

        Assert.True(secondDiag.CueAccepted);
        Assert.Equal(11u, secondServed.ActiveCueToken);
        AssertClose(0.0, secondServed.TurretAzimuthRad, 1e-12);
        Assert.True(secondDiag.AimErrorRad < 1e-12);
        Assert.True(secondBeam.Valid);
        AssertClose(expectedA, BandValue(secondBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-12);
    }

    // ------------------------------------------------------------------ clouds / obstruction

    [Fact]
    public void DenseCumulusBlocksBeamCompletelyWhileClearPathAndOffAxisCloudPass()
    {
        // Same cumulus wall as EoIrEnvironmentTests.DenseCumulusIsOpticallyOpaqueInEveryBandWhileXBandRadarStaysTransparent:
        // LWC 0.5 g/m^3, 120 m thick, spanning x in [-500, 500], z in [500, 620].
        var clouds = new CloudVolumeField(4);
        _ = clouds.Add(new Vec3d(-500.0, -500.0, 500.0), new Vec3d(500.0, 500.0, 620.0), 5.0e-4);
        var offAxisClouds = new CloudVolumeField(4);
        _ = offAxisClouds.Add(new Vec3d(-500.0, 5000.0, 500.0), new Vec3d(500.0, 6000.0, 620.0), 5.0e-4);

        OpticalEnvironment clear = CreateEnvironment();
        OpticalEnvironment cloudy = CreateEnvironment(clouds);
        OpticalEnvironment offAxis = CreateEnvironment(offAxisClouds);

        var origin = new Vec3d(-800.0, 0.0, 560.0);
        const double Range = 2000.0;
        DircmCue cue = Cue(ForwardWorld, rangeM: Range, token: 6u);

        // Verify the cloud wall really is optically thick for the in-band channels along this ray.
        var fromM = origin;
        var toM = new Vec3d(1200.0, 0.0, 560.0);
        foreach (SpectralBand band in new[] { SpectralBand.Swir, SpectralBand.MwirCont })
        {
            Assert.True(clouds.ComputeOpticalDepth(fromM, toM, band) >= 7.0);
            Assert.True(clouds.ComputePathTransmittance(fromM, toM, band) < 1e-3);
        }

        Assert.True(clouds.ComputeRfPathTransmittanceLin(fromM, toM, 10.0e9) > 0.99); // radar symmetry note: RF stays transparent

        DircmSpec spec = CreateLamp(); // 200 W over SWIR + MWIR_Cont, sigma 0
        double area = SpotArea(Range, Divergence);

        // Clear path at the same geometry: beam is valid with the analytic clear-air irradiance.
        DircmState clearState = DircmKernel.InitializeState(spec, 61UL);
        bool clearValid = DircmKernel.Evaluate(spec, in clearState, in cue, origin, IdentityMount, in clear, 0.0, Dt, out DircmState clearNext, out DircmBeam clearBeam, out DircmDiagnostics clearDiag);
        Assert.True(clearValid);
        Assert.True(clearBeam.Valid);
        Assert.True(clearDiag.PathEvaluated);
        Assert.False(clearDiag.BlockedByClouds);
        Assert.False(clearDiag.BlockedByAttenuation);
        Assert.Equal(0.0, clearDiag.CloudOpticalDepth);
        OpticalPathResult clearPath = EvaluatePath(clear, origin, toM, SpectralBandMask.Swir | SpectralBandMask.MwirCont, Divergence);
        double clearSwir = 100.0 * clearPath.GetTransmittanceLin(SpectralBand.Swir) / area;
        double clearMwir = 100.0 * clearPath.GetTransmittanceLin(SpectralBand.MwirCont) / area;
        AssertClose(clearSwir, BandValue(clearBeam.OnDomeIrradianceWm2, SpectralBand.Swir), 1e-12);
        AssertClose(clearMwir, BandValue(clearBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-12);
        AssertClose(clearSwir + clearMwir, clearDiag.OnDomeIrradianceTotalWm2, 1e-12);
        DircmKernel.ValidateState(clearNext, spec);

        // Dense cloud in the path: completely blocked. Every band exactly 0.0, beam invalid, diagnostics flags set.
        DircmState cloudState = DircmKernel.InitializeState(spec, 61UL);
        bool cloudValid = DircmKernel.Evaluate(spec, in cloudState, in cue, origin, IdentityMount, in cloudy, 0.0, Dt, out DircmState cloudNext, out DircmBeam cloudBeam, out DircmDiagnostics cloudDiag);
        Assert.False(cloudValid);
        Assert.False(cloudBeam.Valid);
        Assert.True(cloudDiag.Engaged);
        Assert.True(cloudNext.Engaged);
        Assert.True(cloudDiag.CueAccepted);
        Assert.True(cloudDiag.InFieldOfRegard);
        Assert.True(cloudDiag.SpectralOverlap);
        Assert.True(cloudDiag.PathEvaluated);
        Assert.True(cloudDiag.BlockedByClouds);
        Assert.True(cloudDiag.BlockedByAttenuation);
        Assert.False(cloudDiag.BlockedByObstruction);
        Assert.Equal(OpticalObstruction.None, cloudDiag.Obstruction);
        Assert.True(cloudDiag.CloudOpticalDepth >= 7.0);
        Assert.True(cloudDiag.PathTransmittanceLin < 1e-3);
        Assert.True(cloudDiag.PathTransmittanceLin > 0.0);
        Assert.Equal(0.0, cloudDiag.OnDomeIrradianceTotalWm2);
        Assert.Equal(0.0, cloudDiag.OnDomeIrradianceInBandWm2);
        Assert.Equal(0.0, cloudDiag.OnDomeIrradiancePeakBandWm2);
        AssertAllBandsZero(cloudBeam.OnDomeIrradianceWm2);
        Assert.Equal(0.0, cloudDiag.PointingAttenuationLin - 1.0);
        Assert.True(cloudNext.Engaged);
        Assert.Equal(6u, cloudNext.ActiveCueToken);
        Assert.Equal(0.0, cloudNext.TurretAzimuthRad); // turret still tracks the (unservable) cue
        DircmKernel.ValidateState(cloudNext, spec);
        AssertFiniteProperties(cloudBeam);
        AssertFiniteProperties(cloudDiag);

        // It stays blocked for a whole engagement, with the turret tracking the cue and zero delivered energy every tick.
        for (int i = 1; i < 40; i++)
        {
            bool valid = DircmKernel.Evaluate(spec, in cloudNext, in cue, origin, IdentityMount, in cloudy, i * Dt, Dt, out DircmState next, out DircmBeam beam, out DircmDiagnostics diag);
            Assert.False(valid);
            Assert.True(diag.BlockedByClouds);
            Assert.True(diag.BlockedByAttenuation);
            Assert.Equal(0.0, diag.OnDomeIrradianceTotalWm2);
            AssertAllBandsZero(beam.OnDomeIrradianceWm2);
            cloudNext = next;
            DircmKernel.ValidateState(cloudNext, spec);
        }

        // A cloud that does not intersect the ray has no effect: same irradiance as clear air.
        DircmState offState = DircmKernel.InitializeState(spec, 61UL);
        Assert.True(DircmKernel.Evaluate(spec, in offState, in cue, origin, IdentityMount, in offAxis, 0.0, Dt, out _, out DircmBeam offBeam, out DircmDiagnostics offDiag));
        Assert.True(offBeam.Valid);
        Assert.False(offDiag.BlockedByClouds);
        Assert.False(offDiag.BlockedByAttenuation);
        Assert.Equal(0.0, offDiag.CloudOpticalDepth);
        AssertClose(clearSwir, BandValue(offBeam.OnDomeIrradianceWm2, SpectralBand.Swir), 1e-12);
        AssertClose(clearMwir, BandValue(offBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont), 1e-12);

        // A thinner cloud (LWC 5e-6 -> cloud optical depth ~0.7-0.75 along the 1 km in-cloud chord) is not "dense":
        // the beam is attenuated but still delivered.
        var thinClouds = new CloudVolumeField(4);
        _ = thinClouds.Add(new Vec3d(-500.0, -500.0, 500.0), new Vec3d(500.0, 500.0, 620.0), 5.0e-6);
        OpticalEnvironment thin = CreateEnvironment(thinClouds);
        DircmState thinState = DircmKernel.InitializeState(spec, 61UL);
        Assert.True(DircmKernel.Evaluate(spec, in thinState, in cue, origin, IdentityMount, in thin, 0.0, Dt, out _, out DircmBeam thinBeam, out DircmDiagnostics thinDiag));
        Assert.True(thinBeam.Valid);
        Assert.False(thinDiag.BlockedByClouds);
        Assert.False(thinDiag.BlockedByAttenuation);
        Assert.True(thinDiag.CloudOpticalDepth > 0.0);
        Assert.True(thinDiag.PathTransmittanceLin > 1e-3);
        double thinMwir = BandValue(thinBeam.OnDomeIrradianceWm2, SpectralBand.MwirCont);
        Assert.True(thinMwir > 0.0 && thinMwir < clearMwir);
        OpticalPathResult thinPath = EvaluatePath(thin, origin, toM, SpectralBandMask.Swir | SpectralBandMask.MwirCont, Divergence);
        AssertClose(100.0 * thinPath.GetTransmittanceLin(SpectralBand.MwirCont) / area, thinMwir, 1e-12);
        AssertClose(100.0 * thinPath.GetTransmittanceLin(SpectralBand.Swir) / area, BandValue(thinBeam.OnDomeIrradianceWm2, SpectralBand.Swir), 1e-12);
    }

    [Fact]
    public void HorizonTerrainAndEndpointOverflowBlockBeamWhileStateStaysFinite()
    {
        OpticalEnvironment clear = CreateEnvironment();
        DircmSpec spec = CreateLamp(); // sigma 0

        // Geometric Earth horizon: a 1000 km horizontal link from 50 m altitude cannot exist optically.
        var lowOrigin = new Vec3d(0.0, 0.0, 50.0);
        DircmCue horizonCue = Cue(ForwardWorld, rangeM: 1_000_000.0, token: 17u);
        DircmState horizonState = DircmKernel.InitializeState(spec, 71UL);
        bool horizonValid = DircmKernel.Evaluate(spec, in horizonState, in horizonCue, lowOrigin, IdentityMount, in clear, 0.0, Dt, out DircmState horizonNext, out DircmBeam horizonBeam, out DircmDiagnostics horizonDiag);
        Assert.False(horizonValid);
        Assert.False(horizonBeam.Valid);
        Assert.True(horizonDiag.Engaged);
        Assert.True(horizonDiag.InFieldOfRegard);
        Assert.True(horizonDiag.SpectralOverlap);
        Assert.True(horizonDiag.PathEvaluated);
        Assert.True(horizonDiag.BlockedByObstruction);
        Assert.Equal(OpticalObstruction.Horizon, horizonDiag.Obstruction);
        Assert.False(horizonDiag.BlockedByClouds);
        Assert.False(horizonDiag.BlockedByAttenuation);
        Assert.Equal(0.0, horizonDiag.PathTransmittanceLin);
        Assert.Equal(0.0, horizonDiag.OnDomeIrradianceTotalWm2);
        Assert.Equal(0.0, horizonDiag.OnDomeIrradianceInBandWm2);
        AssertAllBandsZero(horizonBeam.OnDomeIrradianceWm2);
        Assert.False(horizonDiag.PointingAttenuationLin < 1.0); // aim is exactly on cue; the horizon, not pointing, is what blocks
        Assert.Equal(1.0, horizonDiag.PointingAttenuationLin);
        DircmKernel.ValidateState(horizonNext, spec);
        AssertFiniteProperties(horizonBeam);
        AssertFiniteProperties(horizonDiag);

        // Terrain obstruction is reported separately from the horizon.
        OpticalEnvironment terrainEnvironment = CreateEnvironment(terrain: new OccludingTerrain());
        DircmState terrainState = DircmKernel.InitializeState(spec, 71UL);
        bool terrainValid = DircmKernel.Evaluate(spec, in terrainState, Cue(ForwardWorld, rangeM: 2000.0, token: 17u), TurretOrigin, IdentityMount, in terrainEnvironment, 0.0, Dt, out DircmState terrainNext, out DircmBeam terrainBeam, out DircmDiagnostics terrainDiag);
        Assert.False(terrainValid);
        Assert.False(terrainBeam.Valid);
        Assert.True(terrainDiag.PathEvaluated);
        Assert.True(terrainDiag.BlockedByObstruction);
        Assert.Equal(OpticalObstruction.Terrain, terrainDiag.Obstruction);
        Assert.False(terrainDiag.BlockedByClouds);
        Assert.False(terrainDiag.BlockedByAttenuation);
        Assert.Equal(0.0, terrainDiag.PathTransmittanceLin);
        Assert.Equal(0.0, terrainDiag.OnDomeIrradianceTotalWm2);
        AssertAllBandsZero(terrainBeam.OnDomeIrradianceWm2);
        DircmKernel.ValidateState(terrainNext, spec);
        AssertFiniteProperties(terrainBeam);
        AssertFiniteProperties(terrainDiag);

        // An overflowing far endpoint (huge finite origin + huge finite range -> non-finite target) is blocked
        // deterministically as a horizon obstruction; nothing non-finite leaks into state, beam or diagnostics.
        var hugeOrigin = new Vec3d(1e308, 0.0, 1000.0);
        DircmCue hugeCue = Cue(ForwardWorld, rangeM: 1e308, token: 17u);
        DircmState hugeState = DircmKernel.InitializeState(spec, 71UL);
        bool hugeValid = DircmKernel.Evaluate(spec, in hugeState, in hugeCue, hugeOrigin, IdentityMount, in clear, 0.0, Dt, out DircmState hugeNext, out DircmBeam hugeBeam, out DircmDiagnostics hugeDiag);
        Assert.False(hugeValid);
        Assert.False(hugeBeam.Valid);
        Assert.True(hugeDiag.Engaged);
        Assert.True(hugeDiag.InFieldOfRegard);
        Assert.True(hugeDiag.BlockedByObstruction);
        Assert.Equal(OpticalObstruction.Horizon, hugeDiag.Obstruction);
        Assert.False(hugeDiag.PathEvaluated);
        Assert.Equal(0.0, hugeDiag.PathTransmittanceLin);
        Assert.Equal(0.0, hugeDiag.OnDomeIrradianceTotalWm2);
        AssertAllBandsZero(hugeBeam.OnDomeIrradianceWm2);
        AssertFiniteProperties(hugeNext);
        AssertFiniteProperties(hugeBeam);
        AssertFiniteProperties(hugeDiag);
        DircmKernel.ValidateState(hugeNext, spec);
    }

    // ------------------------------------------------------------------ DIRCM lamp / laser vs IR seeker integration
    //
    // These tests close the EOIR_GUARDRAILS C-03 kill chain across the two Phase 4B kernels:
    // DircmKernel produces the physical beam from turret optics and the shared OpticalEnvironment,
    // and IrSeekerKernel consumes that beam on the victim's dome. The scene is a blind physical
    // engagement at 5 km altitude, night sun, range 1500 m: sensor at (0, 0, 5000) m looking along
    // body +X, a hot target RadiantPrimitive at (1500, 0, 5000) m, and a DIRCM turret mounted on the
    // target aircraft pointing back at the inbound seeker. No identity, faction or missile-type
    // information crosses the kernel boundary.

    private const double IrRangeM = 1500.0;
    private const double IrAltitudeM = 5000.0;
    private const ulong IrLampSeed = 0x49524C414D50UL;
    private static readonly Quatd FacingMissile = new(0.0, 0.0, 1.0, 0.0); // yaw pi: turret local +X -> world -X

    [Fact]
    public void LampAtReticleSpinFrequencyBreaksGen1AndGen2LockWhileLampOffStaysLocked()
    {
        const int Ticks = 200;
        RadiantPrimitive target = CreateIrTarget();
        OpticalEnvironment environment = CreateIrEnvironment();
        var turretOrigin = new Vec3d(IrRangeM, 0.0, IrAltitudeM);
        (IrSeekerKind Kind, SpectralBandMask VictimBand, string Label)[] cases =
        [
            (IrSeekerKind.Gen1Reticle, SpectralBandMask.Swir, "Gen1"),
            (IrSeekerKind.Gen2Rosette, SpectralBandMask.MwirCont, "Gen2"),
        ];

        foreach ((IrSeekerKind kind, SpectralBandMask victimBand, string label) in cases)
        {
            IrSeekerSpec seeker = IrSeekerSpec.Default(kind);
            double reticleSpinHz = seeker.ReticleSpinHz;
            Assert.Equal(kind == IrSeekerKind.Gen1Reticle ? 100.0 : 275.0, reticleSpinHz);
            Assert.Equal(2.0, seeker.IrccmLampFrequencyToleranceHz);
            SpectralBand seekerBand = kind == IrSeekerKind.Gen1Reticle ? SpectralBand.Swir : SpectralBand.MwirCont;
            SpectralBand crossBand = kind == IrSeekerKind.Gen1Reticle ? SpectralBand.MwirCont : SpectralBand.Swir;
            DircmSpec lampSpec = CreateLamp(modulationFrequencyHz: reticleSpinHz);
            DircmCue cue = Cue(new Vec3d(-1.0, 0.0, 0.0), rangeM: IrRangeM, passband: victimBand, domeCosine: 1.0, token: 7u);

            // ---- Lamp off (no beams at all): the seeker acquires on the first tick and tracks all the way.
            IrRun off = RunIrScenario(seeker, target, environment, lampSpec: null, turretOrigin, FacingMissile, cue, Ticks);
            for (int i = 0; i < Ticks; i++)
            {
                Assert.True(off.Tracked[i], $"{label} lamp-off tick {i} must hold a tone");
                Assert.True(off.Diagnostics[i].Tone, $"{label} lamp-off tick {i}");
                Assert.Equal(IrSeekerPhase.Locked, off.States[i].Phase);
                Assert.True(off.Estimates[i].Valid, $"{label} lamp-off tick {i} estimate");
                Assert.True(off.Diagnostics[i].Snr >= seeker.TrackSnrThreshold);
                Assert.True(off.Diagnostics[i].TrackedIrradianceWm2 > 0.0);
                Assert.Equal(0.0, off.Diagnostics[i].JamIrradianceWm2);
                Assert.Equal(0.0, off.Diagnostics[i].LampPullIrradianceWm2);
                Assert.False(off.Diagnostics[i].Dazzled);
                Assert.False(off.Diagnostics[i].IrccmCoasting);
                Assert.False(off.Diagnostics[i].GimbalAtLimit);
                // Undisturbed gimbal stays caged on the +X boresight (the target is dead ahead).
                Assert.True(off.States[i].GimbalDirBody.X > 0.999999, $"{label} lamp-off gimbal tick {i}");
                Assert.True(Math.Abs(off.States[i].GimbalDirBody.Y) < 1e-12);
                Assert.True(Math.Abs(off.States[i].GimbalDirBody.Z) < 1e-12);
                Assert.Equal(0, off.BeamPresent[i] ? 1 : 0);
            }

            Assert.Equal(IrSeekerPhase.Locked, off.FinalState.Phase);
            Assert.Equal((ulong)Ticks, off.FinalState.TickCount);
            AssertClose(Ticks * Dt, off.FinalState.LockTimeS, 1e-12);
            Assert.False(off.FinalDiagnostics.Dazzled);

            // ---- Arc lamp modulated at the reticle spin frequency: in-band energy lands on the dome and
            // the reticle-frequency pull vector drives the gimbal off the target; the target leaves the IFOV
            // and the lock is declared Lost within a few ticks.
            IrRun on = RunIrScenario(seeker, target, environment, lampSpec, turretOrigin, FacingMissile, cue, Ticks);
            int firstLost = -1;
            for (int i = 0; i < Ticks; i++)
            {
                Assert.True(on.BeamPresent[i], $"{label} lamp-on tick {i}");
                DircmBeam beam = on.Beams[i];
                Assert.True(beam.Valid, $"{label} lamp-on beam tick {i}");
                Assert.Equal(DircmKind.ArcLamp, beam.Kind);
                Assert.True(beam.ModulatedAtReticle);
                Assert.Equal(reticleSpinHz, beam.ModulationFrequencyHz);
                Assert.Equal(turretOrigin, beam.OriginM);
                Assert.True(beam.RangeM > 0.0);
                double bandIrradiance = BandValue(beam.OnDomeIrradianceWm2, seekerBand);
                Assert.True(bandIrradiance > 5.0, $"{label} in-band lamp irradiance {bandIrradiance:R} W/m^2 at tick {i}");
                Assert.Equal(0.0, BandValue(beam.OnDomeIrradianceWm2, crossBand)); // victim passband is respected: only its band is filled
                AssertClose(bandIrradiance, on.Diagnostics[i].JamIrradianceWm2, 1e-12);
                Assert.True(on.Diagnostics[i].JamIrradianceWm2 > 5.0);
                Assert.False(on.Diagnostics[i].Dazzled); // an arc lamp is reticle-coupled, not a laser dazzle source

                if (firstLost < 0 && on.States[i].Phase == IrSeekerPhase.Lost)
                {
                    firstLost = i;
                }

                if (firstLost < 0)
                {
                    // Still tracking: the lamp has not yet pulled the gimbal far enough for the target to leave the IFOV.
                    Assert.True(on.Tracked[i], $"{label} tick {i} before loss");
                    Assert.True(on.Diagnostics[i].Tone);
                    Assert.Equal(IrSeekerPhase.Locked, on.States[i].Phase);
                    Assert.True(on.Estimates[i].Valid);
                }
                else
                {
                    // At and after the loss tick the seeker holds no tone and produces no valid track estimate.
                    Assert.False(on.Tracked[i], $"{label} tick {i} after loss");
                    Assert.False(on.Diagnostics[i].Tone);
                    Assert.False(on.Estimates[i].Valid);
                    Assert.Equal(IrSeekerPhase.Lost, on.States[i].Phase);
                    Assert.False(on.Diagnostics[i].IrccmCoasting);
                    Assert.False(on.Diagnostics[i].Dazzled);
                }

                if (i == 0 || i == firstLost)
                {
                    // Before the gimbal has been deflected out of the lamp's FOV the full in-band lamp irradiance
                    // contributes to the reticle pull vector (LampPullIrradianceWm2 is the vector magnitude input).
                    AssertClose(bandIrradiance, on.Diagnostics[i].LampPullIrradianceWm2, 1e-12);
                }
            }

            Assert.True(firstLost >= 1, $"{label}: the seeker must first acquire the target before the lamp breaks the lock");
            Assert.InRange(firstLost, 1, 10);
            Assert.Equal(IrSeekerPhase.Locked, on.States[0].Phase);
            Assert.True(on.Tracked[0]);
            Assert.True(on.Estimates[0].Valid);
            Assert.True(on.Diagnostics[0].SlewSaturated); // the lamp pull commands the gimbal at its slew limit
            AssertClose(bandValueAt(on, 0, seekerBand), on.Diagnostics[0].LampPullIrradianceWm2, 1e-12);

            // Lost is terminal for the remainder of the run: the lamp keeps the gimbal parked off the target.
            for (int i = firstLost; i < Ticks; i++)
            {
                Assert.Equal(IrSeekerPhase.Lost, on.States[i].Phase);
                Assert.False(on.Tracked[i]);
                Assert.False(on.Diagnostics[i].Tone);
                Assert.False(on.Estimates[i].Valid);
            }

            Assert.Equal(IrSeekerPhase.Lost, on.FinalState.Phase);
            Assert.False(on.FinalTracked);
            Assert.False(on.FinalEstimate.Valid);
            Assert.Equal(0.0, on.FinalState.LockTimeS); // lock time accumulated before the break was reset
            // The gimbal was pulled more than a full seeker field of view off the +X boresight and then held there.
            double deflectionRad = OffBoresightAngle(on.FinalState.GimbalDirBody);
            Assert.True(deflectionRad > seeker.FieldOfViewRad, $"{label}: gimbal deflection {deflectionRad:R} rad must exceed the {seeker.FieldOfViewRad:R} rad seeker FOV");
            Assert.Equal(on.States[firstLost].GimbalDirBody, on.FinalState.GimbalDirBody);

            // Lamp off vs lamp on are genuinely different worlds for the seeker.
            Assert.NotEqual(off.FinalState, on.FinalState);
            Assert.True(on.FinalState.LockTimeS < off.FinalState.LockTimeS);
            for (int i = 0; i < Ticks; i++)
            {
                Assert.Equal(IrSeekerPhase.Locked, off.States[i].Phase);
            }

            for (int i = firstLost; i < Ticks; i++)
            {
                Assert.NotEqual(IrSeekerPhase.Locked, on.States[i].Phase);
            }
        }

        // The helper builds a literal beam for the assertion above.
        static double bandValueAt(IrRun run, int tick, SpectralBand band) => BandValue(run.Beams[tick].OnDomeIrradianceWm2, band);
    }

    [Fact]
    public void LampModulationMustMatchReticleSpinToBeTreatedAsReticleModulation()
    {
        const int Ticks = 200;
        RadiantPrimitive target = CreateIrTarget();
        OpticalEnvironment environment = CreateIrEnvironment();
        var turretOrigin = new Vec3d(IrRangeM, 0.0, IrAltitudeM);
        (IrSeekerKind Kind, SpectralBandMask VictimBand, string Label)[] cases =
        [
            (IrSeekerKind.Gen1Reticle, SpectralBandMask.Swir, "Gen1"),
            (IrSeekerKind.Gen2Rosette, SpectralBandMask.MwirCont, "Gen2"),
        ];

        foreach ((IrSeekerKind kind, SpectralBandMask victimBand, string label) in cases)
        {
            IrSeekerSpec seeker = IrSeekerSpec.Default(kind);
            double spin = seeker.ReticleSpinHz;
            double tolerance = seeker.IrccmLampFrequencyToleranceHz;
            SpectralBand seekerBand = kind == IrSeekerKind.Gen1Reticle ? SpectralBand.Swir : SpectralBand.MwirCont;
            DircmCue cue = Cue(new Vec3d(-1.0, 0.0, 0.0), rangeM: IrRangeM, passband: victimBand, domeCosine: 1.0, token: 7u);
            IrRun off = RunIrScenario(seeker, target, environment, lampSpec: null, turretOrigin, FacingMissile, cue, Ticks);
            for (int i = 0; i < Ticks; i++)
            {
                Assert.Equal(IrSeekerPhase.Locked, off.States[i].Phase);
            }

            // ---- Wrong modulation frequency (far off the spin frequency, or just outside the +/- tolerance):
            // the lamp is a valid, strong in-band jammer (JamIrradiance > 0) but it is NOT reticle-coupled.
            double[] nonReticleFrequencies =
            [
                spin * 0.5,
                spin - tolerance - 1.0,
                spin + tolerance + 1.0,
            ];
            foreach (double frequency in nonReticleFrequencies)
            {
                IrRun run = RunIrScenario(seeker, target, environment, CreateLamp(modulationFrequencyHz: frequency), turretOrigin, FacingMissile, cue, Ticks);
                for (int i = 0; i < Ticks; i++)
                {
                    DircmBeam beam = run.Beams[i];
                    Assert.True(run.BeamPresent[i]);
                    Assert.True(beam.Valid, $"{label} {frequency} Hz tick {i}");
                    Assert.True(beam.ModulatedAtReticle); // the lamp itself is modulated, just not at the spin frequency
                    Assert.Equal(frequency, beam.ModulationFrequencyHz);
                    double bandIrradiance = BandValue(beam.OnDomeIrradianceWm2, seekerBand);
                    Assert.True(bandIrradiance > 5.0);
                    Assert.True(run.Diagnostics[i].JamIrradianceWm2 > 5.0);
                    AssertClose(bandIrradiance, run.Diagnostics[i].JamIrradianceWm2, 1e-12);
                    Assert.Equal(0.0, run.Diagnostics[i].LampPullIrradianceWm2); // not treated as reticle modulation
                    Assert.False(run.Diagnostics[i].Dazzled);
                    Assert.False(run.Diagnostics[i].SlewSaturated);
                    Assert.True(run.Tracked[i]);
                    Assert.True(run.Diagnostics[i].Tone);
                    Assert.False(run.Diagnostics[i].IrccmCoasting);
                    Assert.Equal(IrSeekerPhase.Locked, run.States[i].Phase);
                    Assert.True(run.States[i].GimbalDirBody.X > 0.999999);
                    // Physically the beam only adds in-band jam; the seeker trajectory is tick-for-tick identical to lamp off.
                    Assert.Equal(off.States[i], run.States[i]);
                    Assert.Equal(off.Tracked[i], run.Tracked[i]);
                    Assert.Equal(off.Estimates[i], run.Estimates[i]);
                    IrSeekerDiagnostics baselineDiagnostics = off.Diagnostics[i];
                    Assert.Equal(baselineDiagnostics with { JamIrradianceWm2 = run.Diagnostics[i].JamIrradianceWm2 }, run.Diagnostics[i]);
                }

                Assert.Equal(off.FinalState, run.FinalState);
                Assert.Equal(0.0, run.FinalState.LockTimeS - off.FinalState.LockTimeS);
                Assert.Equal(IrSeekerPhase.Locked, run.FinalState.Phase);
            }

            // ---- Just inside the +/- tolerance on both sides: the same lamp IS reticle-coupled and breaks the lock.
            double[] reticleFrequencies =
            [
                spin + tolerance - 0.25,
                spin - tolerance + 0.25,
            ];
            foreach (double frequency in reticleFrequencies)
            {
                IrRun run = RunIrScenario(seeker, target, environment, CreateLamp(modulationFrequencyHz: frequency), turretOrigin, FacingMissile, cue, Ticks);
                double bandIrradiance = BandValue(run.Beams[0].OnDomeIrradianceWm2, seekerBand);
                Assert.True(run.Beams[0].Valid);
                Assert.True(bandIrradiance > 5.0);
                AssertClose(bandIrradiance, run.Diagnostics[0].LampPullIrradianceWm2, 1e-12);
                Assert.True(run.Diagnostics[0].SlewSaturated);
                int firstLost = -1;
                for (int i = 0; i < Ticks; i++)
                {
                    if (firstLost < 0 && run.States[i].Phase == IrSeekerPhase.Lost)
                    {
                        firstLost = i;
                    }
                }

                Assert.InRange(firstLost, 1, 10);
                Assert.Equal(IrSeekerPhase.Lost, run.FinalState.Phase);
                Assert.False(run.FinalTracked);
                Assert.Equal(0.0, run.FinalState.LockTimeS);
                Assert.NotEqual(off.FinalState, run.FinalState);
            }

            // ---- Gate on ModulatedAtReticle: a strong in-band lamp beam whose flag is cleared still lands as
            // jam energy in the seeker's band, but produces no pull vector and no track perturbation.
            IrRun unmodulated = RunIrScenario(
                seeker,
                target,
                environment,
                CreateLamp(modulationFrequencyHz: spin),
                turretOrigin,
                FacingMissile,
                cue,
                Ticks,
                beamMap: (_, beam) => beam with { ModulatedAtReticle = false });
            for (int i = 0; i < Ticks; i++)
            {
                DircmBeam beam = unmodulated.Beams[i];
                Assert.True(beam.Valid);
                Assert.False(beam.ModulatedAtReticle);
                Assert.Equal(spin, beam.ModulationFrequencyHz);
                double bandIrradiance = BandValue(beam.OnDomeIrradianceWm2, seekerBand);
                Assert.True(bandIrradiance > 5.0);
                AssertClose(bandIrradiance, unmodulated.Diagnostics[i].JamIrradianceWm2, 1e-12);
                Assert.Equal(0.0, unmodulated.Diagnostics[i].LampPullIrradianceWm2);
                Assert.Equal(IrSeekerPhase.Locked, unmodulated.States[i].Phase);
                Assert.Equal(off.States[i], unmodulated.States[i]);
                IrSeekerDiagnostics baselineDiagnostics = off.Diagnostics[i];
                Assert.Equal(baselineDiagnostics with { JamIrradianceWm2 = unmodulated.Diagnostics[i].JamIrradianceWm2 }, unmodulated.Diagnostics[i]);
            }

            // ---- Zero emitted power: even a cued-victim Valid, reticle-frequency, ModulatedAtReticle arc-lamp
            // record with an apparently strong pre-baked OnDomeIrradianceWm2 cannot move the seeker when its
            // physical emitted PowerW is zero. This is the zero-power limit (DircmSpec rejects PowerW <= 0 at
            // the source); it also proves the receiver no longer trusts the cued-victim diagnostic field.
            IrRun zeroPower = RunIrScenario(
                seeker,
                target,
                environment,
                CreateLamp(modulationFrequencyHz: spin),
                turretOrigin,
                FacingMissile,
                cue,
                Ticks,
                beamMap: (_, beam) => beam with { PowerW = 0.0 });
            for (int i = 0; i < Ticks; i++)
            {
                DircmBeam beam = zeroPower.Beams[i];
                Assert.True(beam.Valid);
                Assert.True(beam.Emitting);
                Assert.Equal(0.0, beam.PowerW);
                Assert.True(beam.ModulatedAtReticle);
                Assert.Equal(spin, beam.ModulationFrequencyHz);
                Assert.True(BandValue(beam.OnDomeIrradianceWm2, seekerBand) > 5.0);
                Assert.Equal(0.0, zeroPower.Diagnostics[i].JamIrradianceWm2);
                Assert.Equal(0.0, zeroPower.Diagnostics[i].LampPullIrradianceWm2);
                Assert.False(zeroPower.Diagnostics[i].Dazzled);
                Assert.Equal(off.States[i], zeroPower.States[i]);
                Assert.Equal(off.Diagnostics[i], zeroPower.Diagnostics[i]);
                Assert.Equal(off.Estimates[i], zeroPower.Estimates[i]);
                Assert.Equal(off.Tracked[i], zeroPower.Tracked[i]);
            }

            Assert.Equal(off.FinalState, zeroPower.FinalState);
            Assert.Equal(IrSeekerPhase.Locked, zeroPower.FinalState.Phase);
        }
    }

    [Fact]
    public void WrongBandLaserBeamIsIgnoredWhileInBandLaserDazzles()
    {
        const int PreLockTicks = 10;
        const int Ticks = 60;
        RadiantPrimitive target = CreateIrTarget();
        OpticalEnvironment environment = CreateIrEnvironment();
        var turretOrigin = new Vec3d(IrRangeM, 0.0, IrAltitudeM);
        (IrSeekerKind Kind, SpectralBandMask VictimBand, string Label)[] cases =
        [
            (IrSeekerKind.Gen1Reticle, SpectralBandMask.Swir, "Gen1"),
            (IrSeekerKind.Gen2Rosette, SpectralBandMask.MwirCont, "Gen2"),
        ];

        foreach ((IrSeekerKind kind, SpectralBandMask victimBand, string label) in cases)
        {
            IrSeekerSpec seeker = IrSeekerSpec.Default(kind);
            SpectralBand seekerBand = kind == IrSeekerKind.Gen1Reticle ? SpectralBand.Swir : SpectralBand.MwirCont;
            DircmCue cue = Cue(new Vec3d(-1.0, 0.0, 0.0), rangeM: IrRangeM, passband: victimBand, domeCosine: 1.0, token: 7u);

            // Baseline: no beams, the seeker is locked before the laser is switched on at tick 10.
            IrRun baseline = RunIrScenario(seeker, target, environment, lampSpec: null, turretOrigin, FacingMissile, cue, Ticks);
            for (int i = 0; i < Ticks; i++)
            {
                Assert.True(baseline.Tracked[i]);
                Assert.Equal(IrSeekerPhase.Locked, baseline.States[i].Phase);
                Assert.Equal(0, baseline.BeamPresent[i] ? 1 : 0);
            }

            // ---- Lasers emitting outside the victim's passband: the DircmKernel intersects emission with the
            // victim passband, so an LWIR (or SWIR against an MWIR-only victim) laser is an invalid, all-zero beam.
            SpectralBandMask[] wrongBands = kind == IrSeekerKind.Gen1Reticle
                ? [SpectralBandMask.Lwir, SpectralBandMask.MwirCont]
                : [SpectralBandMask.Lwir, SpectralBandMask.Swir];
            foreach (SpectralBandMask wrongEmission in wrongBands)
            {
                DircmSpec wrongLaser = CreateLaser(emissionBands: wrongEmission, powerW: 50.0);
                IrRun ignored = RunIrScenario(seeker, target, environment, wrongLaser, turretOrigin, FacingMissile, cue, Ticks, lampStartTick: PreLockTicks);
                for (int i = 0; i < Ticks; i++)
                {
                    // Seeker state, tone, estimate and every diagnostic are bit-identical to the no-beam run.
                    Assert.Equal(baseline.States[i], ignored.States[i]);
                    Assert.Equal(baseline.Diagnostics[i], ignored.Diagnostics[i]);
                    Assert.Equal(baseline.Estimates[i], ignored.Estimates[i]);
                    Assert.Equal(baseline.Tracked[i], ignored.Tracked[i]);

                    if (i < PreLockTicks)
                    {
                        Assert.False(ignored.BeamPresent[i]);
                        continue;
                    }

                    Assert.True(ignored.BeamPresent[i]);
                    DircmBeam beam = ignored.Beams[i];
                    Assert.False(beam.Valid, $"{label} wrong-band laser ({wrongEmission}) must not form a beam");
                    Assert.Equal(DircmKind.Laser, beam.Kind);
                    Assert.False(beam.ModulatedAtReticle);
                    AssertAllBandsZero(beam.OnDomeIrradianceWm2);
                    Assert.Equal(0.0, BandValue(beam.OnDomeIrradianceWm2, seekerBand));
                    Assert.Equal(0.0, ignored.Diagnostics[i].JamIrradianceWm2);
                    Assert.Equal(0.0, ignored.Diagnostics[i].LampPullIrradianceWm2);
                    Assert.False(ignored.Diagnostics[i].Dazzled);
                    Assert.True(ignored.Tracked[i]);
                    Assert.Equal(IrSeekerPhase.Locked, ignored.States[i].Phase);

                    // DIRCM side: engaged and in FOR, but no spectral overlap -> optical path never queried, zero energy.
                    DircmDiagnostics ld = ignored.LampDiagnostics[i];
                    Assert.True(ld.Engaged);
                    Assert.True(ld.CueAccepted);
                    Assert.True(ld.InFieldOfRegard);
                    Assert.False(ld.SpectralOverlap);
                    Assert.Equal(SpectralBandMask.None, ld.EffectiveEmissionBands);
                    Assert.False(ld.PathEvaluated);
                    Assert.False(ld.BlockedByObstruction);
                    Assert.False(ld.BlockedByClouds);
                    Assert.False(ld.BlockedByAttenuation);
                    Assert.Equal(0.0, ld.OnDomeIrradianceTotalWm2);
                    Assert.Equal(0.0, ld.OnDomeIrradiancePeakBandWm2);
                }

                Assert.Equal(IrSeekerPhase.Locked, ignored.FinalState.Phase);
                Assert.Equal(baseline.FinalState, ignored.FinalState);
            }

            // ---- In-band laser control: the same 50 W laser emitting in the victim's band lands ~6.7-6.9 W/m^2
            // on the dome (>= LaserDazzleThresholdWm2 = 1e-3) and is NOT reticle-coupled: Dazzled=true, lock Lost.
            DircmSpec inBandLaser = CreateLaser(emissionBands: victimBand, powerW: 50.0);
            IrRun dazzle = RunIrScenario(seeker, target, environment, inBandLaser, turretOrigin, FacingMissile, cue, Ticks, lampStartTick: PreLockTicks);
            for (int i = 0; i < PreLockTicks; i++)
            {
                Assert.False(dazzle.BeamPresent[i]);
                Assert.Equal(baseline.States[i], dazzle.States[i]);
                Assert.Equal(baseline.Diagnostics[i], dazzle.Diagnostics[i]);
                Assert.Equal(IrSeekerPhase.Locked, dazzle.States[i].Phase);
            }

            for (int i = PreLockTicks; i < Ticks; i++)
            {
                DircmBeam beam = dazzle.Beams[i];
                Assert.True(dazzle.BeamPresent[i]);
                Assert.True(beam.Valid, $"{label} in-band laser ({victimBand}) tick {i}");
                Assert.Equal(DircmKind.Laser, beam.Kind);
                Assert.False(beam.ModulatedAtReticle);
                double bandIrradiance = BandValue(beam.OnDomeIrradianceWm2, seekerBand);
                Assert.True(bandIrradiance > seeker.LaserDazzleThresholdWm2, $"{label} laser in-band irradiance {bandIrradiance:R} W/m^2");
                Assert.True(bandIrradiance > 1.0);
                AssertClose(bandIrradiance, dazzle.Diagnostics[i].JamIrradianceWm2, 1e-12);
                Assert.True(dazzle.Diagnostics[i].Dazzled);
                Assert.Equal(0.0, dazzle.Diagnostics[i].LampPullIrradianceWm2); // a laser is not reticle-coupled
                Assert.True(dazzle.Diagnostics[i].Dazzled && dazzle.Diagnostics[i].JamIrradianceWm2 >= seeker.LaserDazzleThresholdWm2);
                Assert.Equal(IrSeekerPhase.Lost, dazzle.States[i].Phase);
                Assert.False(dazzle.Tracked[i]);
                Assert.False(dazzle.Diagnostics[i].Tone);
                Assert.False(dazzle.Estimates[i].Valid);
                Assert.NotEqual(baseline.States[i], dazzle.States[i]);
            }

            Assert.Equal(IrSeekerPhase.Locked, baseline.States[PreLockTicks - 1].Phase);
            Assert.Equal(IrSeekerPhase.Locked, dazzle.States[PreLockTicks - 1].Phase);
            Assert.Equal(IrSeekerPhase.Lost, dazzle.States[PreLockTicks].Phase); // first laser tick breaks the existing lock
            Assert.Equal(0.0, dazzle.FinalState.LockTimeS);
            Assert.Equal(IrSeekerPhase.Lost, dazzle.FinalState.Phase);
            Assert.False(dazzle.FinalTracked);
        }
    }

    [Fact]
    public void OutOfForTurretBeamIsIgnoredWhileCoveredTurretBreaksLock()
    {
        const int Ticks = 120;
        RadiantPrimitive target = CreateIrTarget();
        OpticalEnvironment environment = CreateIrEnvironment();
        var turretOrigin = new Vec3d(IrRangeM, 0.0, IrAltitudeM);
        (IrSeekerKind Kind, SpectralBandMask VictimBand, string Label)[] cases =
        [
            (IrSeekerKind.Gen1Reticle, SpectralBandMask.Swir, "Gen1"),
            (IrSeekerKind.Gen2Rosette, SpectralBandMask.MwirCont, "Gen2"),
        ];

        foreach ((IrSeekerKind kind, SpectralBandMask victimBand, string label) in cases)
        {
            IrSeekerSpec seeker = IrSeekerSpec.Default(kind);
            double spin = seeker.ReticleSpinHz;
            DircmCue cue = Cue(new Vec3d(-1.0, 0.0, 0.0), rangeM: IrRangeM, passband: victimBand, domeCosine: 1.0, token: 7u);
            IrRun baseline = RunIrScenario(seeker, target, environment, lampSpec: null, turretOrigin, FacingMissile, cue, Ticks);
            for (int i = 0; i < Ticks; i++)
            {
                Assert.True(baseline.Tracked[i]);
                Assert.Equal(IrSeekerPhase.Locked, baseline.States[i].Phase);
            }

            // ---- Turret whose field of regard does not include the threat bearing: the cue lies at local azimuth 0
            // but the turret can only look between +0.3 rad and +1.0 rad, so it parks on the +0.3 rad stop and the
            // threat is outside its FOR. Engaged, spectrally overlapping, but zero beam and no seeker effect.
            var narrowSpec = new DircmSpec
            {
                Kind = DircmKind.ArcLamp,
                EmissionBands = SpectralBandMask.Swir | SpectralBandMask.MwirCont,
                PowerW = 200.0,
                DivergenceRad = Divergence,
                JitterSigmaRad = 0.0,
                JitterCorrelationTimeS = 0.05,
                MaxSlewRateRadps = 3.0,
                AzimuthMinRad = 0.3,
                AzimuthMaxRad = 1.0,
                ElevationMinRad = -Math.PI / 6.0,
                ElevationMaxRad = Math.PI / 3.0,
                ModulationFrequencyHz = spin,
                ModulationPhaseOffsetRad = Math.PI,
            };
            narrowSpec.Validate();
            IrRun outOfFor = RunIrScenario(seeker, target, environment, narrowSpec, turretOrigin, FacingMissile, cue, Ticks);
            for (int i = 0; i < Ticks; i++)
            {
                Assert.True(outOfFor.BeamPresent[i]);
                DircmBeam beam = outOfFor.Beams[i];
                Assert.False(beam.Valid, $"{label} out-of-FOR beam tick {i}");
                Assert.Equal(DircmKind.ArcLamp, beam.Kind);
                Assert.True(beam.ModulatedAtReticle);
                Assert.Equal(spin, beam.ModulationFrequencyHz);
                AssertAllBandsZero(beam.OnDomeIrradianceWm2);

                // Seeker state, tone, estimate and diagnostics are identical to the no-beam run.
                Assert.Equal(baseline.States[i], outOfFor.States[i]);
                Assert.Equal(baseline.Diagnostics[i], outOfFor.Diagnostics[i]);
                Assert.Equal(baseline.Estimates[i], outOfFor.Estimates[i]);
                Assert.Equal(baseline.Tracked[i], outOfFor.Tracked[i]);
                Assert.True(outOfFor.Tracked[i]);
                Assert.Equal(IrSeekerPhase.Locked, outOfFor.States[i].Phase);

                DircmDiagnostics ld = outOfFor.LampDiagnostics[i];
                Assert.True(ld.CueAccepted);
                Assert.True(ld.Engaged);
                Assert.False(ld.InFieldOfRegard); // inside the FOR this lamp at the reticle frequency would break the lock (below)
                Assert.True(ld.SpectralOverlap);
                Assert.Equal(victimBand, ld.EffectiveEmissionBands); // emission intersected with the victim's passband
                Assert.False(ld.PathEvaluated);
                Assert.False(ld.BlockedByObstruction);
                Assert.False(ld.BlockedByClouds);
                Assert.False(ld.BlockedByAttenuation);
                Assert.False(ld.CueRejected);
                AssertClose(0.0, ld.CueAzimuthRad, 1e-12);
                AssertClose(0.0, ld.CueElevationRad, 1e-12);
                Assert.Equal(narrowSpec.AzimuthMinRad, ld.DesiredAzimuthRad);
                Assert.Equal(narrowSpec.AzimuthMinRad, ld.TurretAzimuthRad); // parked at the nearest FOR boundary, never reaching the cue
                Assert.Equal(0.0, ld.TurretElevationRad);
                Assert.True(ld.AimErrorRad > 0.29 && ld.AimErrorRad < 0.31);
                Assert.Equal(0.0, ld.PathTransmittanceLin);
                Assert.Equal(0.0, ld.PointingAttenuationLin); // exp(-2*(0.3/0.002)^2) underflows
                Assert.Equal(0.0, ld.OnDomeIrradianceTotalWm2);
                Assert.Equal(0.0, ld.OnDomeIrradiancePeakBandWm2);
                Assert.True(ld.DomeTransmissionLin > 0.0); // the dome itself is fine; the turret simply cannot look there
            }

            Assert.Equal(IrSeekerPhase.Locked, outOfFor.FinalState.Phase);
            Assert.Equal(baseline.FinalState, outOfFor.FinalState);

            // ---- Control: the same lamp, mount, cue and spin frequency with a full default FOR (0 rad covered)
            // forms a valid beam and breaks the lock within a few ticks. FOR coverage is the only difference.
            IrRun covered = RunIrScenario(seeker, target, environment, CreateLamp(modulationFrequencyHz: spin), turretOrigin, FacingMissile, cue, Ticks);
            Assert.True(covered.Beams[0].Valid);
            Assert.True(covered.LampDiagnostics[0].InFieldOfRegard);
            Assert.True(BandValue(covered.Beams[0].OnDomeIrradianceWm2, kind == IrSeekerKind.Gen1Reticle ? SpectralBand.Swir : SpectralBand.MwirCont) > 5.0);
            Assert.True(covered.Diagnostics[0].LampPullIrradianceWm2 > 5.0);
            int firstLost = -1;
            for (int i = 0; i < Ticks; i++)
            {
                if (firstLost < 0 && covered.States[i].Phase == IrSeekerPhase.Lost)
                {
                    firstLost = i;
                }
            }

            Assert.InRange(firstLost, 1, 10);
            Assert.Equal(IrSeekerPhase.Lost, covered.FinalState.Phase);
            Assert.False(covered.FinalTracked);
            Assert.Equal(0.0, covered.FinalState.LockTimeS);
            Assert.NotEqual(baseline.FinalState, covered.FinalState);
        }
    }

    [Fact]
    public void DenseCumulusBetweenTurretAndVictimBlocksLampSoSeekerMatchesNoBeamRun()
    {
        const int Ticks = 200;
        RadiantPrimitive target = CreateIrTarget();
        OpticalEnvironment clear = CreateIrEnvironment();

        // Cumulus slab between the offset turret and the victim: LWC 0.5 g/m^3, x in [500, 800] m, y in [5, 22] m,
        // z in [4900, 5100] m. The turret sits 20 m to the side of the target aircraft at (1500, 20, 5000) m and aims
        // at the seeker at the origin; its beam passes through the slab (at x ~ 500..800 m it is at y ~ 9..13 m).
        // The target's own line of sight to the seeker is along y = 0 and stays clear of the slab (y >= 5 m).
        var clouds = new CloudVolumeField(4);
        _ = clouds.Add(new Vec3d(500.0, 5.0, 4900.0), new Vec3d(800.0, 22.0, 5100.0), 5.0e-4);
        OpticalEnvironment cloudy = CreateIrEnvironment(clouds);
        var turretOffset = new Vec3d(IrRangeM, 20.0, IrAltitudeM);
        var toSeeker = new Vec3d(-IrRangeM, -20.0, 0.0);
        double turretToSeekerM = Math.Sqrt((IrRangeM * IrRangeM) + (20.0 * 20.0));
        var aimDirection = new Vec3d(toSeeker.X / turretToSeekerM, toSeeker.Y / turretToSeekerM, 0.0);
        double yaw = Math.Atan2(aimDirection.Y, aimDirection.X);
        var aimMount = new Quatd(0.0, 0.0, Math.Sin(yaw * 0.5), Math.Cos(yaw * 0.5));

        // Sanity: the slab is optically thick in the two in-band channels along the turret -> seeker ray.
        foreach (SpectralBand band in new[] { SpectralBand.Swir, SpectralBand.MwirCont })
        {
            Assert.True(clouds.ComputeOpticalDepth(turretOffset, new Vec3d(0.0, 0.0, IrAltitudeM), band) >= 7.0);
            Assert.True(clouds.ComputePathTransmittance(turretOffset, new Vec3d(0.0, 0.0, IrAltitudeM), band) < 1e-3);
        }

        (IrSeekerKind Kind, SpectralBandMask VictimBand, string Label)[] cases =
        [
            (IrSeekerKind.Gen1Reticle, SpectralBandMask.Swir, "Gen1"),
            (IrSeekerKind.Gen2Rosette, SpectralBandMask.MwirCont, "Gen2"),
        ];

        foreach ((IrSeekerKind kind, SpectralBandMask victimBand, string label) in cases)
        {
            IrSeekerSpec seeker = IrSeekerSpec.Default(kind);
            double spin = seeker.ReticleSpinHz;
            SpectralBand seekerBand = kind == IrSeekerKind.Gen1Reticle ? SpectralBand.Swir : SpectralBand.MwirCont;
            DircmCue cue = Cue(aimDirection, rangeM: turretToSeekerM, passband: victimBand, domeCosine: 1.0, token: 7u);

            // Cloudy air, lamp off: the target's own LOS (y = 0) is clear of the slab, so the seeker still locks and tracks.
            IrRun baseline = RunIrScenario(seeker, target, cloudy, lampSpec: null, turretOffset, aimMount, cue, Ticks);
            for (int i = 0; i < Ticks; i++)
            {
                Assert.True(baseline.Tracked[i], $"{label} cloudy baseline tick {i}");
                Assert.True(baseline.Diagnostics[i].Tone);
                Assert.Equal(IrSeekerPhase.Locked, baseline.States[i].Phase);
                Assert.True(baseline.Estimates[i].Valid);
                Assert.True(baseline.Diagnostics[i].Snr >= seeker.TrackSnrThreshold);
                Assert.Equal(0.0, baseline.Diagnostics[i].JamIrradianceWm2);
            }

            // Cloudy air, lamp firing at the reticle spin frequency: the turret aims correctly and all turret-side
            // geometry is in order, but dense cumulus blocks the beam completely. The seeker sees nothing at all:
            // its state, tone, estimate and every diagnostic are identical to the no-beam baseline on every tick.
            IrRun blocked = RunIrScenario(seeker, target, cloudy, CreateLamp(modulationFrequencyHz: spin), turretOffset, aimMount, cue, Ticks);
            for (int i = 0; i < Ticks; i++)
            {
                Assert.Equal(baseline.States[i], blocked.States[i]);
                Assert.Equal(baseline.Diagnostics[i], blocked.Diagnostics[i]);
                Assert.Equal(baseline.Estimates[i], blocked.Estimates[i]);
                Assert.Equal(baseline.Tracked[i], blocked.Tracked[i]);
                Assert.True(blocked.Tracked[i]);
                Assert.Equal(IrSeekerPhase.Locked, blocked.States[i].Phase);
                Assert.Equal(0.0, blocked.Diagnostics[i].JamIrradianceWm2);
                Assert.Equal(0.0, blocked.Diagnostics[i].LampPullIrradianceWm2);
                Assert.False(blocked.Diagnostics[i].Dazzled);

                Assert.True(blocked.BeamPresent[i]);
                DircmBeam beam = blocked.Beams[i];
                Assert.False(beam.Valid, $"{label} beam through dense cumulus must be invalid at tick {i}");
                Assert.Equal(DircmKind.ArcLamp, beam.Kind);
                Assert.True(beam.ModulatedAtReticle);
                Assert.Equal(spin, beam.ModulationFrequencyHz);
                AssertAllBandsZero(beam.OnDomeIrradianceWm2);

                DircmDiagnostics ld = blocked.LampDiagnostics[i];
                Assert.True(ld.CueAccepted);
                Assert.True(ld.Engaged);
                Assert.True(ld.InFieldOfRegard);
                Assert.True(ld.SpectralOverlap);
                Assert.True(ld.PathEvaluated);
                Assert.True(ld.BlockedByClouds);
                Assert.True(ld.BlockedByAttenuation);
                Assert.False(ld.BlockedByObstruction);
                Assert.Equal(OpticalObstruction.None, ld.Obstruction);
                Assert.True(ld.CloudOpticalDepth >= 7.0);
                Assert.True(ld.PathTransmittanceLin > 0.0 && ld.PathTransmittanceLin < DircmKernel.MinUsefulTransmittanceLin);
                Assert.Equal(1.0, ld.PointingAttenuationLin); // aimed exactly on the cue: the cloud, not pointing, is what blocks
                Assert.Equal(1.0, ld.DomeTransmissionLin);
                Assert.Equal(0.0, ld.OnDomeIrradianceTotalWm2);
                Assert.Equal(0.0, ld.OnDomeIrradianceInBandWm2);
                Assert.Equal(0.0, ld.OnDomeIrradiancePeakBandWm2);
            }

            Assert.Equal(baseline.FinalState, blocked.FinalState);
            Assert.Equal(IrSeekerPhase.Locked, blocked.FinalState.Phase);

            // ---- Clear-air control at the exact same offset-turret geometry: the lamp is inside the seeker FOV and
            // at the reticle spin frequency, so it pulls the gimbal on the first tick and differs from the baseline.
            // This proves the cloud is the only reason the shielded run above is a no-op.
            IrRun clearControl = RunIrScenario(seeker, target, clear, CreateLamp(modulationFrequencyHz: spin), turretOffset, aimMount, cue, Ticks);
            Assert.True(clearControl.Beams[0].Valid);
            double clearBandIrradiance = BandValue(clearControl.Beams[0].OnDomeIrradianceWm2, seekerBand);
            Assert.True(clearBandIrradiance > 5.0);
            Assert.False(clearControl.LampDiagnostics[0].BlockedByClouds);
            Assert.False(clearControl.LampDiagnostics[0].BlockedByAttenuation);
            Assert.Equal(0.0, clearControl.LampDiagnostics[0].CloudOpticalDepth);
            Assert.True(clearControl.LampDiagnostics[0].InFieldOfRegard);
            Assert.True(clearControl.LampDiagnostics[0].PathEvaluated);
            // The cued-victim beam diagnostic was baked with the cue's dome cosine 1.0, while the actual
            // seeker sees the slightly offset turret off its body +X dome axis. The receiver link therefore
            // applies the true geometry and path independently of that pre-baked number.
            Assert.True(DircmKernel.EvaluateReceiverLink(
                clearControl.Beams[0],
                new Vec3d(0.0, 0.0, IrAltitudeM),
                new Quatd(0.0, 0.0, 0.0, 1.0),
                in clear,
                out DircmReceiverLink receiverLink));
            double receiverBandIrradiance = BandValue(receiverLink.OnDomeIrradianceWm2, seekerBand);
            Assert.True(receiverBandIrradiance > 5.0);
            Assert.InRange(receiverLink.DomeCosineAlpha, 0.999, 1.0);
            Assert.True(receiverLink.DomeTransmissionLin < 1.0);
            Assert.True(clearBandIrradiance > receiverBandIrradiance, "Cued-victim diagnostic assumes dome cosine 1.0 at the offset turret geometry.");
            AssertClose(receiverBandIrradiance, clearControl.Diagnostics[0].JamIrradianceWm2, 1e-12);
            AssertClose(receiverBandIrradiance, clearControl.Diagnostics[0].LampPullIrradianceWm2, 1e-12);
            Assert.True(clearControl.Diagnostics[0].LampPullIrradianceWm2 > 5.0);
            Assert.NotEqual(baseline.States[0], clearControl.States[0]);
            Assert.True(clearControl.States[0].Phase == IrSeekerPhase.Locked);
            Assert.True(Math.Abs(clearControl.States[0].GimbalDirBody.Y) > 1e-3, "the clear-air lamp pull must deflect the gimbal off +X on the first tick");
            Assert.True(Math.Abs(baseline.States[0].GimbalDirBody.Y) < 1e-12);
        }
    }

    // ------------------------------------------------------------------ test helpers

    private static DircmSpec CreateLamp(double modulationFrequencyHz = 40.0, double jitterSigmaRad = 0.0, double powerW = 200.0, SpectralBandMask emissionBands = SpectralBandMask.Swir | SpectralBandMask.MwirCont) => new()
    {
        Kind = DircmKind.ArcLamp,
        EmissionBands = emissionBands,
        PowerW = powerW,
        DivergenceRad = Divergence,
        JitterSigmaRad = jitterSigmaRad,
        JitterCorrelationTimeS = 0.05,
        MaxSlewRateRadps = 3.0,
        ModulationFrequencyHz = modulationFrequencyHz,
        ModulationPhaseOffsetRad = Math.PI,
    };

    private static DircmSpec CreateLaser(SpectralBandMask emissionBands = SpectralBandMask.MwirCont, double powerW = 5.0, double jitterSigmaRad = 0.0) => new()
    {
        Kind = DircmKind.Laser,
        EmissionBands = emissionBands,
        PowerW = powerW,
        DivergenceRad = Divergence,
        JitterSigmaRad = jitterSigmaRad,
        JitterCorrelationTimeS = 0.05,
        MaxSlewRateRadps = 3.0,
        ModulationFrequencyHz = 0.0,
        ModulationPhaseOffsetRad = Math.PI,
    };

    private static DircmCue Cue(Vec3d directionWorld, double rangeM = 2000.0, SpectralBandMask passband = SpectralBandMask.None, double domeCosine = 1.0, uint token = 0u, bool valid = true) => new()
    {
        Valid = valid,
        DirectionWorld = directionWorld,
        RangeM = rangeM,
        VictimPassband = passband,
        DomeCosineAlpha = domeCosine,
        CueToken = token,
    };

    private static OpticalEnvironment CreateEnvironment(CloudVolumeField? clouds = null, ITerrainService? terrain = null) => new()
    {
        Atmosphere = new AtmosphereService(0.0, ReadOnlySpan<WindKnot>.Empty),
        Terrain = terrain,
        Clouds = clouds,
        SunDirectionWorld = new Vec3d(0.0, 0.0, 1.0),
    };

    // ---- DIRCM vs IR seeker integration helpers ----

    private sealed class IrRun
    {
        public IrSeekerState[] States = Array.Empty<IrSeekerState>();
        public bool[] Tracked = Array.Empty<bool>();
        public OrdnanceTrackEstimate[] Estimates = Array.Empty<OrdnanceTrackEstimate>();
        public IrSeekerDiagnostics[] Diagnostics = Array.Empty<IrSeekerDiagnostics>();
        public DircmBeam[] Beams = Array.Empty<DircmBeam>();
        public DircmDiagnostics[] LampDiagnostics = Array.Empty<DircmDiagnostics>();
        public bool[] BeamPresent = Array.Empty<bool>();
        public IrSeekerState FinalState => States[^1];
        public IrSeekerDiagnostics FinalDiagnostics => Diagnostics[^1];
        public bool FinalTracked => Tracked[^1];
        public OrdnanceTrackEstimate FinalEstimate => Estimates[^1];
    }

    private static RadiantPrimitive CreateIrTarget(double rangeM = IrRangeM)
    {
        // Blind physical emitter: a hot airframe seen against a night sky from 1500 m at 5 km altitude.
        // Intensities are chosen so both the Gen1 SWIR and Gen2 MWIR seekers acquire and track with margin.
        return new RadiantPrimitive
        {
            PositionM = new Vec3d(rangeM, 0.0, IrAltitudeM),
            VelocityMps = new Vec3d(-250.0, 0.0, 0.0),
            ProjectedAreaM2 = 8.0,
            RadiusM = 4.0,
            IsOpaqueSolid = false,
        }
        .WithIntensityWsr(SpectralBand.Swir, 200.0)
        .WithIntensityWsr(SpectralBand.MwirCont, 400.0)
        .WithIntensityWsr(SpectralBand.MwirPlume, 100.0);
    }

    private static OpticalEnvironment CreateIrEnvironment(CloudVolumeField? clouds = null) => new()
    {
        Atmosphere = new AtmosphereService(0.0, ReadOnlySpan<WindKnot>.Empty),
        Clouds = clouds,
        SunDirectionWorld = new Vec3d(0.0, 0.0, -1.0), // night: sun below the horizon, away from every line of sight
    };

    /// <summary>
    /// Runs one deterministic engagement: the seeker at (0, 0, 5000) m with identity body orientation (+X boresight)
    /// observes a single target primitive. If <paramref name="lampSpec"/> is supplied the DIRCM turret is stepped
    /// through DircmKernel every tick from <paramref name="lampStartTick"/> onward and its beam is handed to
    /// IrSeekerKernel; otherwise no beams are passed at all. Before the lamp starts, the seeker also receives no beam.
    /// </summary>
    private static IrRun RunIrScenario(
        IrSeekerSpec seekerSpec,
        RadiantPrimitive target,
        OpticalEnvironment environment,
        DircmSpec? lampSpec,
        Vec3d turretOrigin,
        Quatd turretMount,
        DircmCue cue,
        int ticks,
        int lampStartTick = 0,
        Func<int, DircmBeam, DircmBeam>? beamMap = null)
    {
        var run = new IrRun
        {
            States = new IrSeekerState[ticks],
            Tracked = new bool[ticks],
            Estimates = new OrdnanceTrackEstimate[ticks],
            Diagnostics = new IrSeekerDiagnostics[ticks],
            Beams = new DircmBeam[ticks],
            LampDiagnostics = new DircmDiagnostics[ticks],
            BeamPresent = new bool[ticks],
        };
        var sensorPositionM = new Vec3d(0.0, 0.0, IrAltitudeM);
        var sensorVelocityMps = new Vec3d(250.0, 0.0, 0.0);
        IrSeekerState seeker = IrSeekerKernel.InitializeState(in seekerSpec);
        DircmState lamp = lampSpec is null ? default : DircmKernel.InitializeState(lampSpec, IrLampSeed);
        var primitives = new[] { target };
        var beamScratch = new DircmBeam[1];

        for (int i = 0; i < ticks; i++)
        {
            double t = i * Dt;
            bool beamActive = lampSpec is not null && i >= lampStartTick;
            if (beamActive)
            {
                DircmState prior = lamp;
                DircmKernel.Evaluate(lampSpec!, in prior, in cue, turretOrigin, turretMount, in environment, t, Dt, out lamp, out DircmBeam beam, out run.LampDiagnostics[i]);
                if (beamMap is not null)
                {
                    beam = beamMap(i, beam);
                }

                beamScratch[0] = beam;
                run.Beams[i] = beam;
            }

            run.BeamPresent[i] = beamActive;
            ReadOnlySpan<RadiantPrimitive> primitiveSpan = primitives;
            ReadOnlySpan<DircmBeam> beamSpan = beamScratch.AsSpan(0, beamActive ? 1 : 0);
            run.Tracked[i] = IrSeekerKernel.Evaluate(
                in seekerSpec,
                in seeker,
                primitiveSpan,
                beamSpan,
                in environment,
                sensorPositionM,
                sensorVelocityMps,
                IdentityMount,
                t,
                Dt,
                out run.States[i],
                out run.Estimates[i],
                out run.Diagnostics[i]);
            seeker = run.States[i];
        }

        return run;
    }

    private static double OffBoresightAngle(Vec3d direction) =>
        Math.Atan2(Math.Sqrt((direction.Y * direction.Y) + (direction.Z * direction.Z)), direction.X);

    private static OpticalPathResult EvaluatePath(in OpticalEnvironment environment, Vec3d fromM, Vec3d toM, SpectralBandMask bands, double ifovRad) =>
        OpticalPathIntegrator.Evaluate(environment, new OpticalPathRequest
        {
            FromM = fromM,
            ToM = toM,
            Bands = bands,
            Target = default,
            IfovRad = ifovRad,
        });

    private static Vec3d Scale(Vec3d vector, double factor) => new(vector.X * factor, vector.Y * factor, vector.Z * factor);

    private static Vec3d Add(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    private static Vec3d Offset(Vec3d origin, Vec3d direction, double rangeM) => new(origin.X + (direction.X * rangeM), origin.Y + (direction.Y * rangeM), origin.Z + (direction.Z * rangeM));

    private static double SpotArea(double rangeM, double divergenceRad)
    {
        double diameter = rangeM * divergenceRad;
        return 0.25 * Math.PI * diameter * diameter;
    }

    private static double BandValue(SpectralBandValues values, SpectralBand band)
    {
        SpectralBandValues copy = values;
        return copy[(int)band];
    }

    private static void AssertAllBandsZero(SpectralBandValues values)
    {
        SpectralBandValues copy = values;
        for (int bandIndex = 0; bandIndex < SpectralBands.Count; bandIndex++)
        {
            Assert.Equal(0.0, copy[bandIndex]);
        }
    }

    private static void AssertAllBandsZeroIn(SpectralBandValues values) => AssertAllBandsZero(values);

    private static void AssertAllBandsFinite(SpectralBandValues values)
    {
        SpectralBandValues copy = values;
        for (int bandIndex = 0; bandIndex < SpectralBands.Count; bandIndex++)
        {
            Assert.True(double.IsFinite(copy[bandIndex]), $"band {bandIndex} must be finite");
            Assert.True(copy[bandIndex] >= 0.0, $"band {bandIndex} must be nonnegative");
        }
    }

    private static void AssertFiniteProperties<T>(T value)
    {
        foreach (PropertyInfo property in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            object? propertyValue = property.GetValue(value);
            string label = $"{typeof(T).Name}.{property.Name}";
            switch (propertyValue)
            {
                case double number:
                    Assert.True(double.IsFinite(number), $"{label} must be finite");
                    break;
                case Vec3d vector:
                    Assert.True(double.IsFinite(vector.X) && double.IsFinite(vector.Y) && double.IsFinite(vector.Z), $"{label} must be finite");
                    break;
                case SpectralBandValues bands:
                    for (int bandIndex = 0; bandIndex < SpectralBands.Count; bandIndex++)
                    {
                        Assert.True(double.IsFinite(bands[bandIndex]), $"{label}[{bandIndex}] must be finite");
                    }

                    break;
            }
        }
    }

    private static void AssertClose(double expected, double actual, double relativeTolerance)
    {
        if (double.IsNaN(expected) || double.IsNaN(actual) || double.IsInfinity(expected) || double.IsInfinity(actual))
        {
            Assert.Fail($"Expected finite values for comparison, got {expected:R} and {actual:R}.");
        }

        double scale = Math.Max(Math.Abs(expected), Math.Abs(actual));
        if (scale == 0.0)
        {
            Assert.Equal(expected, actual);
            return;
        }

        double error = Math.Abs(expected - actual);
        Assert.True(error <= relativeTolerance * scale + 1e-300, $"expected {expected:R}, actual {actual:R}, relative error {error / scale:R}");
    }

    private static void AssertCloseExpectedIrradiance(double powerW, int emissionBandCount, double tau, double rangeM, double divergenceRad, double cosAlpha, double actual)
    {
        double area = SpotArea(rangeM, divergenceRad);
        double expected = (powerW / emissionBandCount) * tau / area * Math.Pow(cosAlpha, 1.5);
        AssertClose(expected, actual, 1e-11);
    }

    private static void PathTransmittancePair(DircmSpec spec, DircmCue cue, OpticalEnvironment environment, out double firstTau, out double secondTau)
    {
        SpectralBandMask bands = cue.VictimPassband == SpectralBandMask.None ? spec.EmissionBands : spec.EmissionBands & cue.VictimPassband;
        int first = -1;
        int second = -1;
        for (int bandIndex = 0; bandIndex < 6; bandIndex++)
        {
            if ((bands & (SpectralBandMask)(1 << bandIndex)) == 0)
            {
                continue;
            }

            if (first < 0)
            {
                first = bandIndex;
            }
            else if (second < 0)
            {
                second = bandIndex;
            }
        }

        Vec3d target = Offset(TurretOrigin, cue.DirectionWorld, cue.RangeM);
        OpticalPathResult result = EvaluatePath(environment, TurretOrigin, target, bands, spec.DivergenceRad);
        firstTau = first >= 0 ? result.TransmittanceLin[first] : 0.0;
        secondTau = second >= 0 ? result.TransmittanceLin[second] : 0.0;
    }

    private static byte[] HashState(in DircmState state)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        DircmKernel.WriteStateHash(in state, writer);
        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] HashStates(DircmState[] states)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        foreach (DircmState state in states)
        {
            DircmKernel.WriteStateHash(in state, writer);
        }

        writer.Flush();
        return stream.ToArray();
    }

    private static bool identityQuaternionNear(Vec3d expectedUnit, Vec3d actualUnit) =>
        Math.Abs(expectedUnit.X - actualUnit.X) < 1e-12 && Math.Abs(expectedUnit.Y - actualUnit.Y) < 1e-12 && Math.Abs(expectedUnit.Z - actualUnit.Z) < 1e-12;

    private static DircmCue[] BuildScriptedCues()
    {
        var cues = new List<DircmCue>();
        var dir30 = new Vec3d(Math.Cos(0.4), Math.Sin(0.4), 0.0);
        var dirNeg = new Vec3d(Math.Cos(-0.3), Math.Sin(-0.3), 0.35);
        for (int i = 0; i < 20; i++)
        {
            cues.Add(Cue(ForwardWorld, rangeM: 2000.0, token: 11u));
        }

        for (int i = 0; i < 20; i++)
        {
            cues.Add(Cue(dir30, rangeM: 2500.0, token: 22u, domeCosine: 0.5, passband: SpectralBandMask.MwirCont));
        }

        for (int i = 0; i < 5; i++)
        {
            cues.Add(default);
        }

        for (int i = 0; i < 25; i++)
        {
            cues.Add(Cue(dir30, rangeM: 2500.0, token: 22u, domeCosine: 0.8, passband: SpectralBandMask.MwirCont | SpectralBandMask.Swir));
        }

        for (int i = 0; i < 15; i++)
        {
            cues.Add(Cue(dirNeg, rangeM: 1800.0, token: 0u, domeCosine: 0.6));
        }

        for (int i = 0; i < 20; i++)
        {
            cues.Add(Cue(ForwardWorld, rangeM: 3000.0, token: 22u, domeCosine: 0.9, passband: SpectralBandMask.MwirCont));
        }

        cues.Add(Cue(new Vec3d(Math.Cos(1.4), Math.Sin(1.4), 0.0), rangeM: 1200.0, token: 33u)); // out of FOR for the default spec
        cues.Add(Cue(new Vec3d(Math.Cos(0.1), Math.Sin(0.1), -0.05), rangeM: 1500.0, token: 22u, domeCosine: 0.7));
        return cues.ToArray();
    }

    private static (DircmState[] States, DircmBeam[] Beams, DircmDiagnostics[] Diagnostics, bool[] Valid) RunScript(DircmSpec spec, ulong seed, DircmCue[] cues, OpticalEnvironment environment)
    {
        var states = new DircmState[cues.Length];
        var beams = new DircmBeam[cues.Length];
        var diagnostics = new DircmDiagnostics[cues.Length];
        var valid = new bool[cues.Length];
        DircmState state = DircmKernel.InitializeState(spec, seed);
        for (int i = 0; i < cues.Length; i++)
        {
            valid[i] = DircmKernel.Evaluate(spec, in state, in cues[i], TurretOrigin, IdentityMount, in environment, i * Dt, Dt, out states[i], out beams[i], out diagnostics[i]);
            state = states[i];
        }

        return (states, beams, diagnostics, valid);
    }

    /// <summary>Terrain stub that blocks every optical line of sight, for the terrain-obstruction branch.</summary>
    private sealed class OccludingTerrain : ITerrainService
    {
        public TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM) => Blocked();

        public TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM, HorizonModel horizon) =>
            horizon == HorizonModel.OpticalGeometric ? Blocked() : default;

        public SurfaceSample SampleSurface(double xM, double yM) => new()
        {
            HeightM = 0.0,
            Normal = new Vec3d(0.0, 0.0, 1.0),
            MaterialId = SurfaceMaterialId.Grassland,
            LocalRoughnessSigmaHM = 0.0,
        };

        private static TerrainRayHit Blocked() => new()
        {
            Occluded = true,
            HitPosM = new Vec3d(500.0, 0.0, 1000.0),
            HitNormal = new Vec3d(0.0, 0.0, 1.0),
            HitDistanceM = 500.0,
            MaterialId = SurfaceMaterialId.Grassland,
        };
    }
}
