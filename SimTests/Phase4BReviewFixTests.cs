using System;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

/// <summary>
/// Lead regression facts for the independent Phase 4B review findings: DIRCM victim
/// passbands must be radiometric-only (laser-line bits are not valid victim passbands),
/// and Evaluate must reject an invalid prior state instead of silently accepting it.
/// </summary>
public sealed class Phase4BReviewFixTests
{
    private const double Dt = 1.0 / 120.0;

    private static DircmSpec LaserSpec() => new()
    {
        Kind = DircmKind.Laser,
        EmissionBands = SpectralBandMask.MwirCont,
        PowerW = 5.0,
        DivergenceRad = 0.002,
        JitterSigmaRad = 0.0,
        JitterCorrelationTimeS = 0.05,
        MaxSlewRateRadps = 3.0,
        ModulationFrequencyHz = 0.0,
    };

    private static OpticalEnvironment Environment() => new()
    {
        Atmosphere = new AtmosphereService(0.0, ReadOnlySpan<WindKnot>.Empty),
        SunDirectionWorld = new Vec3d(0.0, 0.0, 1.0),
    };

    [Fact]
    public void DircmRejectsLaserLineVictimPassbandAndAcceptsRadiometricPassband()
    {
        DircmSpec spec = LaserSpec();
        OpticalEnvironment environment = Environment();
        DircmState initial = DircmKernel.InitializeState(spec, 17UL);
        var origin = new Vec3d(0.0, 0.0, 5000.0);
        var identity = new Quatd(0.0, 0.0, 0.0, 1.0);
        var badCue = new DircmCue
        {
            Valid = true,
            DirectionWorld = new Vec3d(1.0, 0.0, 0.0),
            RangeM = 1000.0,
            VictimPassband = SpectralBandMask.Laser1064,
            DomeCosineAlpha = 1.0,
            CueToken = 7u,
        };

        // A laser-line bit is not a radiometric victim passband: the cue is rejected as
        // invalid at the kernel boundary, not only by the world cue setter.
        bool acceptedLaserPassband = DircmKernel.Evaluate(
            spec, in initial, in badCue, origin, identity, in environment, 0.0, Dt,
            out DircmState rejectedState, out DircmBeam rejectedBeam, out DircmDiagnostics rejectedDiag);
        Assert.False(acceptedLaserPassband);
        Assert.False(rejectedDiag.CueAccepted);
        Assert.True(rejectedDiag.CueRejectedInvalidFields);
        Assert.False(rejectedState.Engaged);
        Assert.Equal(0u, rejectedState.ActiveCueToken);
        Assert.False(rejectedBeam.Valid);
        DircmKernel.ValidateState(in rejectedState, spec);

        // The same cue with an ordinary radiometric passband is accepted and engages.
        DircmCue goodCue = badCue with { VictimPassband = SpectralBandMask.MwirCont, CueToken = 8u };
        bool acceptedRadiometric = DircmKernel.Evaluate(
            spec, in initial, in goodCue, origin, identity, in environment, 0.0, Dt,
            out DircmState engagedState, out _, out DircmDiagnostics engagedDiag);
        Assert.True(acceptedRadiometric);
        Assert.True(engagedDiag.CueAccepted);
        Assert.False(engagedDiag.CueRejectedInvalidFields);
        Assert.True(engagedState.Engaged);
        Assert.Equal(SpectralBandMask.MwirCont, engagedState.CuePassband);
        DircmKernel.ValidateState(in engagedState, spec);
    }

    [Fact]
    public void DircmValidateStateAndEvaluateRejectCorruptedPriorState()
    {
        DircmSpec spec = LaserSpec();
        OpticalEnvironment environment = Environment();
        DircmState initial = DircmKernel.InitializeState(spec, 23UL);
        var origin = new Vec3d(0.0, 0.0, 5000.0);
        var identity = new Quatd(0.0, 0.0, 0.0, 1.0);
        var goodCue = new DircmCue
        {
            Valid = true,
            DirectionWorld = new Vec3d(1.0, 0.0, 0.0),
            RangeM = 1000.0,
            VictimPassband = SpectralBandMask.MwirCont,
            DomeCosineAlpha = 1.0,
            CueToken = 9u,
        };
        Assert.True(DircmKernel.Evaluate(
            spec, in initial, in goodCue, origin, identity, in environment, 0.0, Dt,
            out DircmState engaged, out _, out _));

        // Stored cue passband with a laser-line bit is invalid state, not merely an
        // undefined-bit case.
        DircmState laserPassbandPrior = engaged with { CuePassband = SpectralBandMask.Laser1064 };
        Assert.Throws<InvalidOperationException>(() => DircmKernel.ValidateState(in laserPassbandPrior, spec));
        Assert.Throws<InvalidOperationException>(() => DircmKernel.Evaluate(
            spec, in laserPassbandPrior, default, origin, identity, in environment, Dt, Dt,
            out _, out _, out _));

        // A produced state must satisfy the strict postcondition: ValidateState rejects an
        // out-of-FOR turret. For a prior, Evaluate deliberately allows finite out-of-FOR
        // angles so it can park them into the authored FOR before slewing.
        DircmState outOfForPrior = initial with { TurretAzimuthRad = spec.AzimuthMaxRad + 0.01 };
        Assert.Throws<InvalidOperationException>(() => DircmKernel.ValidateState(in outOfForPrior, spec));
        _ = DircmKernel.Evaluate(
            spec, in outOfForPrior, in goodCue, origin, identity, in environment, 0.0, Dt,
            out DircmState parked, out _, out DircmDiagnostics parkedDiag);
        Assert.True(parkedDiag.CueAccepted);
        Assert.True(parked.Engaged);
        Assert.InRange(parked.TurretAzimuthRad, spec.AzimuthMinRad, spec.AzimuthMaxRad);
        DircmKernel.ValidateState(in parked, spec);

        // RNG words inconsistent with the initialized flag are rejected as corrupted prior.
        DircmState inconsistentRng = initial with { JitterRngInitialized = false, JitterRngState0 = 123UL };
        Assert.Throws<InvalidOperationException>(() => DircmKernel.Evaluate(
            spec, in inconsistentRng, in goodCue, origin, identity, in environment, 0.0, Dt,
            out _, out _, out _));

        // Disengaged prior carrying stale stored cue fields is rejected as corrupted prior.
        DircmState staleDisengaged = initial with { CueRangeM = 500.0 };
        Assert.Throws<InvalidOperationException>(() => DircmKernel.Evaluate(
            spec, in staleDisengaged, in goodCue, origin, identity, in environment, 0.0, Dt,
            out _, out _, out _));

        // The engaged state produced by Evaluate is itself valid and can advance.
        DircmKernel.ValidateState(in engaged, spec);
        Assert.True(DircmKernel.Evaluate(
            spec, in engaged, in goodCue, origin, identity, in environment, Dt, Dt,
            out DircmState next, out _, out _));
        DircmKernel.ValidateState(in next, spec);
    }
}
