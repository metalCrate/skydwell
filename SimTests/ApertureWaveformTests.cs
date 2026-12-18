using System;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class ApertureWaveformTests
{
    private static ApertureConfig MakeMsaTrackConfig() => MakeEsaConfig() with
    {
        Steering = RfSteeringKind.Msa,
        Antenna = new RfAntennaPattern { MainlobeGainLin = 2000.0, HalfBeamwidthRad = 0.05, SidelobeGainLin = 2.0 },
        MechanicalSlewRateRadps = 2.0,
        DwellBudgetSPerSec = 1.0,
        NominalDwellS = 0.001,
        RamDwellS = 0.005,
        TrackRateHz = 100.0,
        TerminalSttRateHz = 100.0,
    };

    private static WaveformConfig MakeWaveformConfig() => new()
    {
        Band = RfBand.X,
        WaveformKind = RfWaveformKind.PulseDopplerMprf,
        Coherence = RfCoherenceMode.CoherentPulseDoppler,
        PrfRegime = RfPrfRegime.Mprf,
        Polarization = RfPolarization.Horizontal,
        CenterFrequencyHz = 10.0e9,
        BandwidthHz = 50.0e6,
        PrfHz = 15_000.0,
        PulseWidthS = 2e-6,
        PeakPowerW = 500.0,
        SystemLossLin = 1.5,
    };

    private static Vec3d RotateLocal(Quatd bodyToWorld, double azRad, double elRad)
    {
        (double sinAz, double cosAz) = Math.SinCos(azRad);
        (double sinEl, double cosEl) = Math.SinCos(elRad);
        return FrameRotation.Rotate(bodyToWorld, new Vec3d(cosEl * cosAz, cosEl * sinAz, sinEl));
    }

    private static Vec3d Scaled(Vec3d v, double scale) => new(v.X * scale, v.Y * scale, v.Z * scale);

    private static double AngleBetween(Vec3d a, Vec3d b)
    {
        double dot = (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);
        return Math.Acos(Math.Clamp(dot, -1.0, 1.0));
    }

    [Theory]
    [InlineData(RfRadarMode.Stt)]
    [InlineData(RfRadarMode.Acm)]
    [InlineData(RfRadarMode.Ram)]
    public void MsaTerminalTrackDwellPublishesActualLaggingDishBoresight(RfRadarMode mode)
    {
        ApertureConfig msa = MakeMsaTrackConfig();
        var state = new ApertureState();
        Span<ScheduledDwell> dwells = stackalloc ScheduledDwell[4];
        var body = new Quatd(0, 0, Math.Sin(0.35), Math.Cos(0.35)); // 0.7 rad yaw
        const double dt = 0.01;
        const double targetLocalAz = 0.06;
        Vec3d targetPos = Scaled(RotateLocal(body, targetLocalAz, 0.0), 10_000.0);
        var target = EntityHandle.Create(7, 1);
        DwellRequest[] requests =
        [
            new DwellRequest
            {
                Target = target,
                TargetPosM = targetPos,
                RequestedMode = mode,
                Priority = 10,
                DesiredRateHz = 100.0,
            },
        ];

        int n = ApertureScheduler.Step(in msa, ref state, requests, default, body, dt, dwells);

        Assert.Equal(1, n);
        Assert.Equal(mode, dwells[0].Mode);
        Assert.Equal(target, dwells[0].Target);
        double expectedAz = msa.MechanicalSlewRateRadps * dt;
        Assert.Equal(expectedAz, state.AzimuthLocalRad, 12);
        Assert.Equal(0.0, state.ElevationLocalRad, 12);
        Assert.Equal(expectedAz, dwells[0].AzimuthLocalRad, 12);

        Vec3d expectedBeam = RotateLocal(body, state.AzimuthLocalRad, state.ElevationLocalRad);
        Vec3d targetDir = SimMath.SafeNormalize(targetPos);
        Vec3d beam = dwells[0].BeamDirectionWorld;
        Assert.Equal(expectedBeam.X, beam.X, 12);
        Assert.Equal(expectedBeam.Y, beam.Y, 12);
        Assert.Equal(expectedBeam.Z, beam.Z, 12);
        Assert.Equal(1.0, Math.Sqrt((beam.X * beam.X) + (beam.Y * beam.Y) + (beam.Z * beam.Z)), 12);

        // The dish lags the target by 0.04 rad, still inside the 0.05 rad half-beamwidth.
        // The old code emitted the exact target direction (zero reported pointing error).
        double lagRad = AngleBetween(beam, targetDir);
        Assert.InRange(lagRad, 0.039, 0.041);

        // WaveformEmitter carries the actual dish boresight onto the RF bus.
        WaveformConfig waveform = MakeWaveformConfig();
        WaveformEmitter.Emit(in msa, in waveform, in dwells[0], EntityHandle.Create(9, 1),
            default, new Vec3d(250, 0, 0), out RfEmission emission);
        Assert.Equal(beam.X, emission.BeamDirection.X, 12);
        Assert.Equal(beam.Y, emission.BeamDirection.Y, 12);
        Assert.Equal(beam.Z, emission.BeamDirection.Z, 12);
    }

    [Fact]
    public void MsaSamDwellPublishesActualLaggingDishBoresight()
    {
        ApertureConfig msa = MakeMsaTrackConfig();
        var state = new ApertureState();
        Span<ScheduledDwell> dwells = stackalloc ScheduledDwell[4];
        var body = new Quatd(0, 0, Math.Sin(0.35), Math.Cos(0.35));
        const double dt = 0.01;
        Vec3d targetPos = Scaled(RotateLocal(body, 0.06, 0.0), 10_000.0);
        var target = EntityHandle.Create(5, 1);
        DwellRequest[] requests =
        [
            new DwellRequest
            {
                Target = target,
                TargetPosM = targetPos,
                RequestedMode = RfRadarMode.Sam,
                Priority = 5,
                DesiredRateHz = 100.0,
            },
        ];

        int n = ApertureScheduler.Step(in msa, ref state, requests, default, body, dt, dwells);

        Assert.Equal(1, n);
        Assert.Equal(RfRadarMode.Sam, dwells[0].Mode);
        Assert.Equal(target, dwells[0].Target);
        Assert.Equal(0.02, state.AzimuthLocalRad, 12);
        Vec3d expectedBeam = RotateLocal(body, state.AzimuthLocalRad, state.ElevationLocalRad);
        Vec3d beam = dwells[0].BeamDirectionWorld;
        Assert.Equal(expectedBeam.X, beam.X, 12);
        Assert.Equal(expectedBeam.Y, beam.Y, 12);
        Assert.Equal(expectedBeam.Z, beam.Z, 12);
        double lagRad = AngleBetween(beam, SimMath.SafeNormalize(targetPos));
        Assert.InRange(lagRad, 0.039, 0.041);
    }

    [Fact]
    public void MsaSttWaitsForHalfBeamGateThenEmitsActualDishBoresight()
    {
        ApertureConfig msa = MakeMsaTrackConfig();
        var state = new ApertureState();
        Span<ScheduledDwell> dwells = stackalloc ScheduledDwell[4];
        var identity = new Quatd(0, 0, 0, 1);
        const double dt = 0.01;
        const double targetAz = 0.2;
        Vec3d targetPos = new(10_000.0 * Math.Cos(targetAz), 10_000.0 * Math.Sin(targetAz), 0.0);
        DwellRequest[] requests =
        [
            new DwellRequest
            {
                Target = EntityHandle.Create(1, 1),
                TargetPosM = targetPos,
                RequestedMode = RfRadarMode.Stt,
                Priority = 10,
                DesiredRateHz = 100.0,
            },
        ];

        // The dish advances 0.02 rad per tick. The gate opens on tick 8, when angErr = 0.04 <= 0.05.
        for (int tick = 1; tick <= 7; tick++)
        {
            int n = ApertureScheduler.Step(in msa, ref state, requests, default, identity, dt, dwells);
            Assert.Equal(0, n);
            Assert.Equal(0.02 * tick, state.AzimuthLocalRad, 10);
        }

        int emitted = ApertureScheduler.Step(in msa, ref state, requests, default, identity, dt, dwells);
        Assert.Equal(1, emitted);
        Assert.Equal(0.16, state.AzimuthLocalRad, 10);
        Vec3d beam = dwells[0].BeamDirectionWorld;
        Assert.Equal(Math.Cos(state.AzimuthLocalRad), beam.X, 10);
        Assert.Equal(Math.Sin(state.AzimuthLocalRad), beam.Y, 10);
        Assert.Equal(0.0, beam.Z, 12);
        double lagRad = AngleBetween(beam, SimMath.SafeNormalize(targetPos));
        Assert.InRange(lagRad, 0.039, 0.041);
    }

    [Fact]
    public void MsaSttConvergedTrackingPublishesTargetLos()
    {
        ApertureConfig msa = MakeMsaTrackConfig();
        var state = new ApertureState();
        Span<ScheduledDwell> dwells = stackalloc ScheduledDwell[4];
        var identity = new Quatd(0, 0, 0, 1);
        const double dt = 0.01;
        const double targetAz = 0.06;
        Vec3d targetPos = new(10_000.0 * Math.Cos(targetAz), 10_000.0 * Math.Sin(targetAz), 0.0);
        Vec3d targetDir = SimMath.SafeNormalize(targetPos);
        DwellRequest[] requests =
        [
            new DwellRequest
            {
                Target = EntityHandle.Create(1, 1),
                TargetPosM = targetPos,
                RequestedMode = RfRadarMode.Stt,
                Priority = 10,
                DesiredRateHz = 100.0,
            },
        ];

        ScheduledDwell last = default;
        int total = 0;
        for (int tick = 0; tick < 20; tick++)
        {
            int n = ApertureScheduler.Step(in msa, ref state, requests, default, identity, dt, dwells);
            Assert.Equal(1, n);
            last = dwells[0];
            total++;
        }

        Assert.Equal(20, total);
        Assert.Equal(targetAz, state.AzimuthLocalRad, 12);
        Assert.Equal(targetDir.X, last.BeamDirectionWorld.X, 12);
        Assert.Equal(targetDir.Y, last.BeamDirectionWorld.Y, 12);
        Assert.Equal(targetDir.Z, last.BeamDirectionWorld.Z, 12);
        Assert.True(AngleBetween(last.BeamDirectionWorld, targetDir) < 1e-12);
    }

    private static ApertureConfig MakeEsaConfig() => new()
    {
        Steering = RfSteeringKind.Esa,
        AngleTracker = RfAngleTrackerKind.Monopulse,
        Antenna = new RfAntennaPattern { MainlobeGainLin = 2000.0, HalfBeamwidthRad = 0.04, SidelobeGainLin = 2.0 },
        AzimuthHalfWidthRad = Math.PI / 3.0,
        ElevationHalfWidthRad = Math.PI / 9.0,
        BarCount = 4,
        MechanicalSlewRateRadps = 0.0,
        DwellBudgetSPerSec = 0.25, // 250 ms/s budget to test overload tradeoffs
        TotalTrModules = 1500,
        NominalDwellS = 0.005,
        RamDwellS = 0.025,
        SearchRateHz = 5.0,
        TrackRateHz = 8.0,
        TerminalSttRateHz = 40.0,
    };

    [Fact]
    public void MsaRasterScansAndLocksSttWithinSlewLimit()
    {
        var msa = MakeEsaConfig() with
        {
            Steering = RfSteeringKind.Msa,
            MechanicalSlewRateRadps = 1.5, // ~86 deg/s
            DwellBudgetSPerSec = 1.0,
            SearchRateHz = 10.0,
            TerminalSttRateHz = 25.0,
        };
        var state = new ApertureState();
        Span<ScheduledDwell> dwells = stackalloc ScheduledDwell[4];
        var identity = new Quatd(0, 0, 0, 1);

        int searchDwells = 0;
        byte maxBarSeen = 0;
        double maxAbsAzSeen = 0.0;
        for (int i = 0; i < 120; i++)
        {
            int n = ApertureScheduler.Step(in msa, ref state, ReadOnlySpan<DwellRequest>.Empty,
                new Vec3d(0, 0, 5000), identity, 1.0 / 60.0, dwells);
            searchDwells += n;
            if (state.CurrentBar > maxBarSeen)
            {
                maxBarSeen = state.CurrentBar;
            }

            if (Math.Abs(state.AzimuthLocalRad) > maxAbsAzSeen)
            {
                maxAbsAzSeen = Math.Abs(state.AzimuthLocalRad);
            }
        }

        Assert.True(searchDwells > 5);
        Assert.True(maxBarSeen >= 1, "Expected MSA raster to advance across multiple elevation bars.");
        Assert.True(maxAbsAzSeen > 0.5 && maxAbsAzSeen <= msa.AzimuthHalfWidthRad + 1e-9);

        // SAM request slews MSA onto target and emits SAM dwell for the target handle.
        DwellRequest[] samReq =
        [
            new DwellRequest
            {
                Target = EntityHandle.Create(5, 1),
                TargetPosM = new Vec3d(10_000 * Math.Cos(0.4), 10_000 * Math.Sin(0.4), 5000),
                RequestedMode = RfRadarMode.Sam,
                Priority = 5,
                DesiredRateHz = 5.0,
            },
        ];
        int samCount = 0;
        bool samAligned = false;
        for (int i = 0; i < 90; i++)
        {
            int n = ApertureScheduler.Step(in msa, ref state, samReq, new Vec3d(0, 0, 5000), identity, 1.0 / 60.0, dwells);
            for (int k = 0; k < n; k++)
            {
                if (dwells[k].Mode == RfRadarMode.Sam && dwells[k].Target == EntityHandle.Create(5, 1))
                {
                    samCount++;
                    if (Math.Abs(dwells[k].AzimuthLocalRad - 0.4) <= msa.Antenna.HalfBeamwidthRad + 1e-9)
                    {
                        samAligned = true;
                    }
                }
            }
        }
        Assert.InRange(samCount, 1, 6); // 5 Hz over <= 1.5 s: never bursts at 60 Hz after slewing
        Assert.True(samAligned);

        // Now request an STT lock 0.8 rad off-boresight: MSA must slew before emitting lock dwells.
        DwellRequest[] sttReq =
        [
            new DwellRequest
            {
                Target = EntityHandle.Create(1, 1),
                TargetPosM = new Vec3d(10_000 * Math.Cos(0.8), 10_000 * Math.Sin(0.8), 5000),
                RequestedMode = RfRadarMode.Stt,
                Priority = 10,
                DesiredRateHz = 25.0,
            },
        ];

        int sttCount = 0;
        for (int i = 0; i < 60; i++)
        {
            sttCount += ApertureScheduler.Step(in msa, ref state, sttReq, new Vec3d(0, 0, 5000), identity, 1.0 / 60.0, dwells);
        }

        Assert.True(sttCount > 5);
        Assert.Equal(0.8, state.AzimuthLocalRad, 2);
    }

    [Fact]
    public void EsaPrioritizesTerminalSeekerAtHighRateAndRespectsDwellBudget()
    {
        ApertureConfig esa = MakeEsaConfig();
        var state = new ApertureState();
        Span<ScheduledDwell> dwells = stackalloc ScheduledDwell[8];
        var identity = new Quatd(0, 0, 0, 1);

        DwellRequest[] requests =
        [
            new DwellRequest
            {
                Target = EntityHandle.Create(1, 1),
                TargetPosM = new Vec3d(15_000, 500, 5000),
                RequestedMode = RfRadarMode.Stt,
                Priority = 10,
                DesiredRateHz = 50.0, // 50 Hz active terminal seeker
                IsActiveTerminalSeeker = true,
            },
            new DwellRequest
            {
                Target = EntityHandle.Create(2, 1),
                TargetPosM = new Vec3d(40_000, -5000, 5000),
                RequestedMode = RfRadarMode.Tws,
                Priority = 2,
                DesiredRateHz = 5.0,
            },
            new DwellRequest
            {
                Target = EntityHandle.Create(3, 1),
                TargetPosM = new Vec3d(50_000, 10_000, 5000),
                RequestedMode = RfRadarMode.Ram,
                Priority = 5,
                DesiredRateHz = 2.0,
            },
        ];

        int sttCount = 0;
        int twsCount = 0;
        int ramCount = 0;
        for (int step = 0; step < 120; step++) // 1.0 s at 120 Hz
        {
            int n = ApertureScheduler.Step(in esa, ref state, requests, new Vec3d(0, 0, 5000), identity, 1.0 / 120.0, dwells);
            for (int k = 0; k < n; k++)
            {
                if (dwells[k].Mode == RfRadarMode.Stt)
                {
                    sttCount++;
                    // ESA keeps its commanded electronic beam on the target (no mechanical lag).
                    Vec3d targetDir = SimMath.SafeNormalize(new Vec3d(15_000, 500, 0));
                    Assert.Equal(targetDir.X, dwells[k].BeamDirectionWorld.X, 12);
                    Assert.Equal(targetDir.Y, dwells[k].BeamDirectionWorld.Y, 12);
                    Assert.Equal(targetDir.Z, dwells[k].BeamDirectionWorld.Z, 12);
                }
                else if (dwells[k].Mode == RfRadarMode.Tws)
                {
                    twsCount++;
                }
                else if (dwells[k].Mode == RfRadarMode.Ram)
                {
                    ramCount++;
                    Assert.Equal(esa.RamDwellS, dwells[k].DwellS, 9);
                }
            }
        }

        // High-rate 50 Hz terminal seeker gets priority; budget (0.25 s/s) caps total dwell time <= 0.25 s.
        Assert.True(sttCount >= 20, $"Expected >= 20 Hz STT/terminal dwells, got {sttCount}.");
        Assert.True(ramCount >= 1);
        Assert.True(state.UsedDwellSInWindow <= esa.DwellBudgetSPerSec + 1e-9);
    }

    [Fact]
    public void WaveformEmitterProducesValidEmissionsWithZeroAllocations()
    {
        ApertureConfig esa = MakeEsaConfig();
        var lpiWaveform = new WaveformConfig
        {
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.LpiAgile,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            PrfRegime = RfPrfRegime.Mprf,
            Polarization = RfPolarization.Horizontal,
            EccmFlags = RfEccmCapabilities.LpiWaveform | RfEccmCapabilities.FrequencyAgility,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 50.0e6,
            PrfHz = 15_000.0,
            PulseWidthS = 2e-6,
            HopSetSize = 64,
            PeakPowerW = 500.0,
            SystemLossLin = 1.5,
        };

        double gpLpi = WaveformEmitter.ComputeProcessingGainLin(in lpiWaveform, 0.005);
        Assert.Equal(50.0e6 * 0.005, gpLpi, 6);

        var nonCoh = lpiWaveform with { Coherence = RfCoherenceMode.NonCoherent, WaveformKind = RfWaveformKind.NonCoherentPulse };
        Assert.Equal(1.0, WaveformEmitter.ComputeProcessingGainLin(in nonCoh, 0.005), 9);

        var dwell = new ScheduledDwell
        {
            Target = EntityHandle.Create(1, 1),
            Mode = RfRadarMode.Tws,
            BeamDirectionWorld = new Vec3d(1, 0, 0),
            DwellS = 0.005,
            AllocatedTrFraction = 1.0,
            EffectiveGainLin = 2000.0,
        };

        WaveformEmitter.Emit(in esa, in lpiWaveform, in dwell, EntityHandle.Create(9, 1),
            new Vec3d(0, 0, 5000), new Vec3d(250, 0, 0), out RfEmission emission);
        Assert.Equal((500.0 * 2000.0) / 1.5, emission.ErpW, 6);
        Assert.Equal(64, emission.HopSetSize);
        Assert.Equal(15_000.0 * 2e-6, emission.DutyCycleLin, 9);

        // Zero-allocation gate for ApertureScheduler.Step (with non-empty requests) + WaveformEmitter.EmitBatch
        var state = new ApertureState();
        Span<ScheduledDwell> dwells = stackalloc ScheduledDwell[4];
        Span<RfEmission> emissions = stackalloc RfEmission[4];
        var identity = new Quatd(0, 0, 0, 1);
        DwellRequest[] allocRequests =
        [
            new DwellRequest { Target = EntityHandle.Create(1, 1), TargetPosM = new Vec3d(20_000, 0, 5000), RequestedMode = RfRadarMode.Tws, Priority = 5, DesiredRateHz = 10.0 },
        ];

        for (int i = 0; i < 16; i++)
        {
            int n = ApertureScheduler.Step(in esa, ref state, allocRequests, new Vec3d(0, 0, 5000), identity, 1.0 / 60.0, dwells);
            WaveformEmitter.EmitBatch(in esa, in lpiWaveform, dwells[..n], EntityHandle.Create(9, 1), new Vec3d(0, 0, 5000), new Vec3d(250, 0, 0), emissions);
        }

        int gen0Before = GC.CollectionCount(0);
        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
        {
            int n = ApertureScheduler.Step(in esa, ref state, allocRequests, new Vec3d(0, 0, 5000), identity, 1.0 / 60.0, dwells);
            WaveformEmitter.EmitBatch(in esa, in lpiWaveform, dwells[..n], EntityHandle.Create(9, 1), new Vec3d(0, 0, 5000), new Vec3d(250, 0, 0), emissions);
        }
        long bytesAfter = GC.GetAllocatedBytesForCurrentThread();
        int gen0After = GC.CollectionCount(0);
        Assert.Equal(0, bytesAfter - bytesBefore);
        Assert.Equal(gen0Before, gen0After);
    }

    [Fact]
    public void EsaEnforcesPriorityOrderingTotalTrModulesAndEmitterRejectsInvalidInputs()
    {
        // F1 & F2: Budget allows only 1 dwell (0.005 s); higher-priority request placed LAST must win,
        // and 6 concurrent requests must never exceed sum(AllocatedTrFraction) <= 1.0.
        ApertureConfig tightEsa = MakeEsaConfig() with { DwellBudgetSPerSec = 0.005, TotalTrModules = 100 };
        var state = new ApertureState();
        Span<ScheduledDwell> dwells = stackalloc ScheduledDwell[8];
        DwellRequest[] prioRequests =
        [
            new DwellRequest { Target = EntityHandle.Create(1, 1), TargetPosM = new Vec3d(20_000, 0, 5000), RequestedMode = RfRadarMode.Tws, Priority = 1, DesiredRateHz = 60.0 },
            new DwellRequest { Target = EntityHandle.Create(2, 1), TargetPosM = new Vec3d(20_000, 500, 5000), RequestedMode = RfRadarMode.Tws, Priority = 99, DesiredRateHz = 60.0 },
        ];
        int nPrio = ApertureScheduler.Step(in tightEsa, ref state, prioRequests, new Vec3d(0, 0, 5000), new Quatd(0, 0, 0, 1), 1.0 / 60.0, dwells);
        Assert.Equal(1, nPrio);
        Assert.Equal(EntityHandle.Create(2, 1), dwells[0].Target);

        ApertureConfig multiEsa = MakeEsaConfig() with { DwellBudgetSPerSec = 1.0, TotalTrModules = 12 };
        var multiState = new ApertureState();
        DwellRequest[] sixRequests =
        [
            new DwellRequest { Target = EntityHandle.Create(1, 1), TargetPosM = new Vec3d(20_000, 0, 5000), RequestedMode = RfRadarMode.Tws, Priority = 1, DesiredRateHz = 60.0 },
            new DwellRequest { Target = EntityHandle.Create(2, 1), TargetPosM = new Vec3d(20_000, 100, 5000), RequestedMode = RfRadarMode.Tws, Priority = 1, DesiredRateHz = 60.0 },
            new DwellRequest { Target = EntityHandle.Create(3, 1), TargetPosM = new Vec3d(20_000, 200, 5000), RequestedMode = RfRadarMode.Tws, Priority = 1, DesiredRateHz = 60.0 },
            new DwellRequest { Target = EntityHandle.Create(4, 1), TargetPosM = new Vec3d(20_000, 300, 5000), RequestedMode = RfRadarMode.Tws, Priority = 1, DesiredRateHz = 60.0 },
            new DwellRequest { Target = EntityHandle.Create(5, 1), TargetPosM = new Vec3d(20_000, 400, 5000), RequestedMode = RfRadarMode.Tws, Priority = 1, DesiredRateHz = 60.0 },
            new DwellRequest { Target = EntityHandle.Create(6, 1), TargetPosM = new Vec3d(20_000, 500, 5000), RequestedMode = RfRadarMode.Tws, Priority = 1, DesiredRateHz = 60.0 },
        ];
        int nMulti = ApertureScheduler.Step(in multiEsa, ref multiState, sixRequests, new Vec3d(0, 0, 5000), new Quatd(0, 0, 0, 1), 1.0 / 60.0, dwells);
        Assert.Equal(6, nMulti);
        double totalTrFrac = 0.0;
        for (int i = 0; i < nMulti; i++)
        {
            totalTrFrac += dwells[i].AllocatedTrFraction;
        }
        Assert.True(totalTrFrac <= 1.0 + 1e-12);

        // F3: WaveformEmitter.Emit rejects invalid ApertureConfig, invalid ScheduledDwell, and RfBand.None.
        var validWave = new WaveformConfig
        {
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.PulseDopplerMprf,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            PrfRegime = RfPrfRegime.Mprf,
            CenterFrequencyHz = 10e9,
            BandwidthHz = 2e6,
            PrfHz = 15_000.0,
            PulseWidthS = 2e-6,
            PeakPowerW = 1000.0,
            SystemLossLin = 1.5,
        };
        var validDwell = new ScheduledDwell
        {
            Target = EntityHandle.Create(1, 1),
            Mode = RfRadarMode.Tws,
            BeamDirectionWorld = new Vec3d(1, 0, 0),
            DwellS = 0.005,
            AllocatedTrFraction = 0.5,
            EffectiveGainLin = 1000.0,
        };

        ApertureConfig badSidelobe = multiEsa with { Antenna = multiEsa.Antenna with { SidelobeGainLin = double.NaN } };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WaveformEmitter.Emit(in badSidelobe, in validWave, in validDwell, EntityHandle.Create(1, 1), default, default, out _));

        ScheduledDwell zeroBeamDwell = validDwell with { BeamDirectionWorld = default };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WaveformEmitter.Emit(in multiEsa, in validWave, in zeroBeamDwell, EntityHandle.Create(1, 1), default, default, out _));

        WaveformConfig noneBandWave = validWave with { Band = RfBand.None };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WaveformEmitter.Emit(in multiEsa, in noneBandWave, in validDwell, EntityHandle.Create(1, 1), default, default, out _));

        // Redteam #12: reject reserved/post-v1 waveforms, unknown RfBand bits, and pulsed duty > 1.0
        WaveformConfig sarWave = validWave with { WaveformKind = RfWaveformKind.ReservedSar };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WaveformEmitter.Emit(in multiEsa, in sarWave, in validDwell, EntityHandle.Create(1, 1), default, default, out _));

        WaveformConfig badBandWave = validWave with { Band = (RfBand)(1 << 15) };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WaveformEmitter.Emit(in multiEsa, in badBandWave, in validDwell, EntityHandle.Create(1, 1), default, default, out _));

        WaveformConfig badDutyWave = validWave with { PrfHz = 100_000.0, PulseWidthS = 2e-5 };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WaveformEmitter.Emit(in multiEsa, in badDutyWave, in validDwell, EntityHandle.Create(1, 1), default, default, out _));

        // R2-D-8: explicit NCTR capability bits are valid on waveforms; bits above 0x7FF remain rejected.
        RfEccmCapabilities nctrCapabilities = RfEccmCapabilities.NctrHighRangeResolution | RfEccmCapabilities.NctrJetEngineModulation;
        WaveformConfig nctrWave = validWave with { EccmFlags = validWave.EccmFlags | nctrCapabilities };
        WaveformEmitter.Emit(in multiEsa, in nctrWave, in validDwell, EntityHandle.Create(1, 1), default, default, out RfEmission nctrEmission);
        Assert.Equal(nctrCapabilities, nctrEmission.EccmFlags & nctrCapabilities);
        WaveformConfig unknownEccmWave = validWave with { EccmFlags = (RfEccmCapabilities)(1 << 12) };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WaveformEmitter.Emit(in multiEsa, in unknownEccmWave, in validDwell, EntityHandle.Create(1, 1), default, default, out _));

        // Redteam #1, #10, #13: upfront validation atomicity, zero-width clamp, and large-dt search accumulator cap
        ApertureConfig msaZeroWidth = multiEsa with { Steering = RfSteeringKind.Msa, MechanicalSlewRateRadps = 1.0, AzimuthHalfWidthRad = 0.0, SearchRateHz = 5.0 };
        var st = default(ApertureState);
        DwellRequest[] badReqs = [new DwellRequest { Target = EntityHandle.Create(1, 1), TargetPosM = new Vec3d(double.NaN, 0, 0), RequestedMode = RfRadarMode.Rws }];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ApertureScheduler.Step(in msaZeroWidth, ref st, badReqs, default, new Quatd(0, 0, 0, 1), 0.1, new ScheduledDwell[1]));
        Assert.Equal(0, st.AzScanDir);
        Assert.Equal(0.0, st.BudgetWindowS);

        var outArr = new ScheduledDwell[1];
        Assert.Equal(1, ApertureScheduler.Step(in msaZeroWidth, ref st, [], default, new Quatd(0, 0, 0, 1), 5.0, outArr));
        Assert.Equal(0.0, st.AzimuthLocalRad);
        Assert.Equal(0, ApertureScheduler.Step(in msaZeroWidth, ref st, [], default, new Quatd(0, 0, 0, 1), 0.05, outArr)); // no burst!

        // #382 F1 & F2: ESA zero-width AzimuthLocalRad stays clamped at 0 and ESA short output buffer throws atomically
        ApertureConfig esaZeroWidth = multiEsa with { AzimuthHalfWidthRad = 0.0, SearchRateHz = 5.0 };
        var esaSt = default(ApertureState);
        DwellRequest[] twoReqs =
        [
            new DwellRequest { Target = EntityHandle.Create(1, 1), TargetPosM = new Vec3d(10_000, 0, 0), RequestedMode = RfRadarMode.Stt, Priority = 10 },
            new DwellRequest { Target = EntityHandle.Create(2, 1), TargetPosM = new Vec3d(10_000, 1000, 0), RequestedMode = RfRadarMode.Tws, Priority = 5 },
        ];
        Assert.Throws<ArgumentException>(() =>
            ApertureScheduler.Step(in esaZeroWidth, ref esaSt, twoReqs, default, new Quatd(0, 0, 0, 1), 0.1, outArr));
        Assert.Equal(0.0, esaSt.BudgetWindowS);
        Assert.Equal(0u, esaSt.PrfScheduleStep);

        Assert.Equal(1, ApertureScheduler.Step(in esaZeroWidth, ref esaSt, [], default, new Quatd(0, 0, 0, 1), 0.25, outArr));
        Assert.Equal(0.0, esaSt.AzimuthLocalRad);

        // #386 F1: MSA with >= 2 requests and 1-slot output buffer succeeds (emits at most 1 dwell)
        var msaOneSlotSt = default(ApertureState);
        Assert.Equal(1, ApertureScheduler.Step(in msaZeroWidth, ref msaOneSlotSt, twoReqs, default, new Quatd(0, 0, 0, 1), 0.1, outArr));
    }

    [Fact]
    public void MsaRejectsOutOfForSttAndSamWithoutSlewingRearward()
    {
        ApertureConfig msa = MakeEsaConfig() with
        {
            Steering = RfSteeringKind.Msa,
            MechanicalSlewRateRadps = 1.5,
            DwellBudgetSPerSec = 1.0,
            SearchRateHz = 10.0,
        };
        var identity = new Quatd(0, 0, 0, 1);
        Span<ScheduledDwell> dwells = stackalloc ScheduledDwell[4];
        EntityHandle rear = EntityHandle.Create(41, 1);
        EntityHandle high = EntityHandle.Create(42, 1);
        var sttState = new ApertureState();
        DwellRequest[] rearStt =
        [
            new DwellRequest
            {
                Target = rear,
                TargetPosM = Scaled(RotateLocal(identity, Math.PI, 0.0), 10_000.0),
                RequestedMode = RfRadarMode.Stt,
                Priority = 100,
                DesiredRateHz = 100.0,
            },
        ];
        for (int i = 0; i < 120; i++)
        {
            int n = ApertureScheduler.Step(in msa, ref sttState, rearStt, default, identity, 0.01, dwells);
            for (int j = 0; j < n; j++)
            {
                Assert.NotEqual(rear, dwells[j].Target);
            }

            Assert.InRange(sttState.AzimuthLocalRad, -msa.AzimuthHalfWidthRad - 1e-9, msa.AzimuthHalfWidthRad + 1e-9);
            Assert.InRange(sttState.ElevationLocalRad, -msa.ElevationHalfWidthRad - 1e-9, msa.ElevationHalfWidthRad + 1e-9);
        }

        var samState = new ApertureState();
        DwellRequest[] outOfForSam =
        [
            new DwellRequest
            {
                Target = high,
                TargetPosM = Scaled(RotateLocal(identity, 0.0, 1.0), 10_000.0),
                RequestedMode = RfRadarMode.Sam,
                Priority = 100,
                DesiredRateHz = 100.0,
            },
        ];
        for (int i = 0; i < 120; i++)
        {
            int n = ApertureScheduler.Step(in msa, ref samState, outOfForSam, default, identity, 0.01, dwells);
            for (int j = 0; j < n; j++)
            {
                Assert.NotEqual(high, dwells[j].Target);
            }

            Assert.InRange(samState.AzimuthLocalRad, -msa.AzimuthHalfWidthRad - 1e-9, msa.AzimuthHalfWidthRad + 1e-9);
            Assert.InRange(samState.ElevationLocalRad, -msa.ElevationHalfWidthRad - 1e-9, msa.ElevationHalfWidthRad + 1e-9);
        }
    }

    [Fact]
    public void EsaSkipsOutOfForRequestsAndSchedulesOnlyInFieldTargets()
    {
        ApertureConfig esa = MakeEsaConfig() with { DwellBudgetSPerSec = 1.0, TotalTrModules = 600, TrackRateHz = 10.0 };
        var identity = new Quatd(0, 0, 0, 1);
        Span<ScheduledDwell> dwells = stackalloc ScheduledDwell[4];
        EntityHandle inFor = EntityHandle.Create(51, 1);
        EntityHandle rear = EntityHandle.Create(52, 1);
        EntityHandle high = EntityHandle.Create(53, 1);
        DwellRequest[] requests =
        [
            new DwellRequest
            {
                Target = rear,
                TargetPosM = Scaled(RotateLocal(identity, Math.PI, 0.0), 10_000.0),
                RequestedMode = RfRadarMode.Stt,
                Priority = 100,
            },
            new DwellRequest
            {
                Target = high,
                TargetPosM = Scaled(RotateLocal(identity, 0.0, 1.0), 10_000.0),
                RequestedMode = RfRadarMode.Stt,
                Priority = 90,
            },
            new DwellRequest
            {
                Target = inFor,
                TargetPosM = Scaled(RotateLocal(identity, 0.06, 0.02), 10_000.0),
                RequestedMode = RfRadarMode.Tws,
                Priority = 10,
            },
        ];
        // At t=0.1 s both terminal STT and TWS cadences are due; only the in-FOR TWS target is scheduled.
        var state = new ApertureState();
        int n = ApertureScheduler.Step(in esa, ref state, requests, default, identity, 0.1, dwells);
        Assert.Equal(1, n);
        Assert.Equal(inFor, dwells[0].Target);
        Assert.Equal(0.06, state.AzimuthLocalRad, 12);
        Assert.Equal(0.02, state.ElevationLocalRad, 12);

        // With only out-of-FOR requests nothing is emitted and the electronic boresight does not jump rearward.
        var onlyOutState = new ApertureState();
        DwellRequest[] onlyOut = [requests[0], requests[1]];
        int m = ApertureScheduler.Step(in esa, ref onlyOutState, onlyOut, default, identity, 0.1, dwells);
        Assert.Equal(0, m);
        Assert.Equal(0.0, onlyOutState.AzimuthLocalRad, 12);
        Assert.Equal(0.0, onlyOutState.ElevationLocalRad, 12);

        // Same-class mixed pair: an out-of-FOR high-priority STT must not dilute the
        // sole in-FOR STT's T/R allocation (it receives all 600 modules, full gain).
        ApertureConfig esaMixed = MakeEsaConfig() with { DwellBudgetSPerSec = 1.0, TotalTrModules = 600 };
        EntityHandle inForStt = EntityHandle.Create(54, 1);
        DwellRequest[] mixedStt =
        [
            requests[0],
            new DwellRequest
            {
                Target = inForStt,
                TargetPosM = Scaled(RotateLocal(identity, 0.06, 0.02), 10_000.0),
                RequestedMode = RfRadarMode.Stt,
                Priority = 10,
            },
        ];
        var mixedState = new ApertureState();
        int mixedCount = ApertureScheduler.Step(in esaMixed, ref mixedState, mixedStt, default, identity, 0.1, dwells);
        Assert.Equal(1, mixedCount);
        Assert.Equal(inForStt, dwells[0].Target);
        Assert.Equal(1.0, dwells[0].AllocatedTrFraction, 12);
        Assert.Equal(esaMixed.Antenna.MainlobeGainLin, dwells[0].EffectiveGainLin, 12);
    }

    [Fact]
    public void MsaWideSectorSlewStaysInsideFieldOfRegard()
    {
        // Width 2.0 rad > pi/2: moving from +1.9 to -1.9 rad must take the direct path
        // through 0, not the wrapped shortest arc through the rear (+2.483 rad).
        ApertureConfig msa = MakeEsaConfig() with
        {
            Steering = RfSteeringKind.Msa,
            Antenna = MakeEsaConfig().Antenna with { HalfBeamwidthRad = 0.04, MainlobeGainLin = 2000.0 },
            AzimuthHalfWidthRad = 2.0,
            ElevationHalfWidthRad = 0.5,
            MechanicalSlewRateRadps = 1.5,
            DwellBudgetSPerSec = 1.0,
            BarCount = 1,
            SearchRateHz = 10.0,
            TerminalSttRateHz = 40.0,
        };
        var identity = new Quatd(0, 0, 0, 1);
        EntityHandle target = EntityHandle.Create(61, 1);
        DwellRequest[] requests =
        [
            new DwellRequest
            {
                Target = target,
                TargetPosM = Scaled(RotateLocal(identity, -1.9, 0.0), 10_000.0),
                RequestedMode = RfRadarMode.Stt,
                Priority = 10,
                DesiredRateHz = 60.0,
            },
        ];
        var state = new ApertureState { AzimuthLocalRad = 1.9, ElevationLocalRad = 0.0 };
        Span<ScheduledDwell> dwells = stackalloc ScheduledDwell[1];
        int emitted = 0;
        for (int i = 0; i < 80; i++)
        {
            emitted += ApertureScheduler.Step(in msa, ref state, requests, default, identity, 0.1, dwells);
            Assert.InRange(state.AzimuthLocalRad, -msa.AzimuthHalfWidthRad - 1e-12, msa.AzimuthHalfWidthRad + 1e-12);
        }

        Assert.True(state.AzimuthLocalRad < -1.85 && state.AzimuthLocalRad > -1.95,
            $"Expected dish to reach the in-FOR target at -1.9 rad, got {state.AzimuthLocalRad:E4} rad.");
        Assert.True(emitted > 0);
    }

    [Fact]
    public void EsaSearchPhaseStaggersSearchOnlyAndValidatesBounds()
    {
        ApertureConfig esa = MakeEsaConfig() with { SearchRateHz = 15.0, DwellBudgetSPerSec = 1.0 };
        var identity = new Quatd(0, 0, 0, 1);
        var dwells = new ScheduledDwell[1];
        var zeroState = new ApertureState();
        var halfState = new ApertureState { SearchAccumS = 0.5 };
        int firstZero = -1;
        int firstHalf = -1;
        int zeroCount = 0;
        int halfCount = 0;
        for (int i = 0; i < 8; i++)
        {
            int nZero = ApertureScheduler.Step(in esa, ref zeroState, [], default, identity, 1.0 / 120.0, dwells);
            int nHalf = ApertureScheduler.Step(in esa, ref halfState, [], default, identity, 1.0 / 120.0, dwells);
            if (nZero > 0)
            {
                zeroCount += nZero;
                if (firstZero < 0) firstZero = i;
            }

            if (nHalf > 0)
            {
                halfCount += nHalf;
                if (firstHalf < 0) firstHalf = i;
            }
        }

        Assert.Equal(1, zeroCount);
        Assert.Equal(1, halfCount);
        Assert.Equal(7, firstZero);
        Assert.Equal(3, firstHalf);
        Assert.Equal(0.0, zeroState.SearchAccumS);
        Assert.Equal(0.5, halfState.SearchAccumS);
        Assert.Equal(8.0 / 120.0, zeroState.SttAccumS, 12);
        Assert.Equal(zeroState.SttAccumS, halfState.SttAccumS);

        var badEsaPhase = new ApertureState { SearchAccumS = 1.0 };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ApertureScheduler.Step(in esa, ref badEsaPhase, [], default, identity, 1.0 / 120.0, dwells));
        var badEsaNegative = new ApertureState { SearchAccumS = -1e-9 };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ApertureScheduler.Step(in esa, ref badEsaNegative, [], default, identity, 1.0 / 120.0, dwells));

        ApertureConfig msa = MakeEsaConfig() with
        {
            Steering = RfSteeringKind.Msa,
            MechanicalSlewRateRadps = 1.5,
            SearchRateHz = 10.0,
            DwellBudgetSPerSec = 1.0,
        };
        var msaState = new ApertureState { SearchAccumS = 0.5 / 10.0 };
        int msaFirst = -1;
        for (int i = 0; i < 4; i++)
        {
            int n = ApertureScheduler.Step(in msa, ref msaState, [], default, identity, 1.0 / 60.0, dwells);
            if (n > 0 && msaFirst < 0) msaFirst = i;
        }

        Assert.Equal(2, msaFirst);
        Assert.Equal(1.0 / 60.0, msaState.SearchAccumS, 12);
        var badMsaAccum = new ApertureState { SearchAccumS = (1.0 / 10.0) + 1e-6 };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ApertureScheduler.Step(in msa, ref badMsaAccum, [], default, identity, 1.0 / 60.0, dwells));
    }

    [Fact]
    public void EsaExplicitRequestsKeepCadenceWhileSearchPhaseOnlyMovesBackgroundSearch()
    {
        ApertureConfig esa = MakeEsaConfig() with { SearchRateHz = 15.0, DwellBudgetSPerSec = 1.0 };
        var identity = new Quatd(0, 0, 0, 1);
        var dwells = new ScheduledDwell[8];
        DwellRequest[] requests =
        [
            new DwellRequest
            {
                Target = EntityHandle.Create(7, 1),
                TargetPosM = new Vec3d(10_000, 0, 5_000),
                RequestedMode = RfRadarMode.Tws,
                Priority = 5,
                DesiredRateHz = 15.0,
            },
        ];
        var zeroState = new ApertureState();
        var halfState = new ApertureState { SearchAccumS = 0.5 };
        var zeroExplicit = new System.Collections.Generic.List<int>();
        var halfExplicit = new System.Collections.Generic.List<int>();
        var zeroBackground = new System.Collections.Generic.List<RfRadarMode>();
        var halfBackground = new System.Collections.Generic.List<int>();
        for (int i = 0; i < 16; i++)
        {
            int nZero = ApertureScheduler.Step(in esa, ref zeroState, requests, new Vec3d(0, 0, 5000), identity, 1.0 / 120.0, dwells);
            for (int k = 0; k < nZero; k++)
            {
                if (dwells[k].Mode == RfRadarMode.Tws)
                {
                    zeroExplicit.Add(i);
                }
                else
                {
                    zeroBackground.Add(dwells[k].Mode);
                }
            }

            int nHalf = ApertureScheduler.Step(in esa, ref halfState, requests, new Vec3d(0, 0, 5000), identity, 1.0 / 120.0, dwells);
            for (int k = 0; k < nHalf; k++)
            {
                if (dwells[k].Mode == RfRadarMode.Tws)
                {
                    halfExplicit.Add(i);
                }
                else
                {
                    halfBackground.Add(i);
                }
            }
        }

        Assert.Equal(2, zeroExplicit.Count);
        Assert.Equal(7, zeroExplicit[0]);
        Assert.Equal(15, zeroExplicit[1]);
        Assert.Equal(2, halfExplicit.Count);
        Assert.Equal(7, halfExplicit[0]);
        Assert.Equal(15, halfExplicit[1]);
        Assert.Empty(zeroBackground);
        Assert.Equal(2, halfBackground.Count);
        Assert.Equal(3, halfBackground[0]);
        Assert.Equal(11, halfBackground[1]);
        Assert.Equal(0.0, zeroState.SearchAccumS);
        Assert.Equal(0.5, halfState.SearchAccumS);
        Assert.Equal(16.0 / 120.0, zeroState.SttAccumS, 12);
        Assert.Equal(zeroState.SttAccumS, halfState.SttAccumS);
    }

    [Fact]
    public void MsaTrackAccumAdvancesIndependentlyAndSearchRateFloorClampsBound()
    {
        ApertureConfig msa = MakeEsaConfig() with
        {
            Steering = RfSteeringKind.Msa,
            MechanicalSlewRateRadps = 2.0,
            AzimuthHalfWidthRad = 0.0,
            BarCount = 1,
            SearchRateHz = 10.0,
            TrackRateHz = 5.0,
            DwellBudgetSPerSec = 1.0,
        };
        var identity = new Quatd(0, 0, 0, 1);
        var dwells = new ScheduledDwell[2];
        DwellRequest[] sam =
        [
            new DwellRequest
            {
                Target = EntityHandle.Create(9, 1),
                TargetPosM = new Vec3d(10_000, 0, 5_000),
                RequestedMode = RfRadarMode.Sam,
                Priority = 5,
                DesiredRateHz = 5.0,
            },
        ];
        var state = new ApertureState { SearchAccumS = 0.03 };
        int first = ApertureScheduler.Step(in msa, ref state, sam, new Vec3d(0, 0, 5000), identity, 1.0 / 120.0, dwells);
        Assert.Equal(0, first);
        Assert.Equal(1.0 / 120.0, state.TrackAccumS, 12);
        Assert.Equal(0.03 + (1.0 / 120.0), state.SearchAccumS, 12);

        int samCount = 0;
        for (int i = 0; i < 30; i++)
        {
            int n = ApertureScheduler.Step(in msa, ref state, sam, new Vec3d(0, 0, 5000), identity, 1.0 / 120.0, dwells);
            for (int k = 0; k < n; k++)
            {
                if (dwells[k].Mode == RfRadarMode.Sam)
                {
                    samCount++;
                }
            }
        }

        Assert.InRange(samCount, 1, 3);
        Assert.InRange(state.TrackAccumS, 0.0, 0.2);

        // The MSA search period is clamped to Math.Max(0.1, SearchRateHz): a 0.05 Hz
        // configuration uses a 10 s period and accepts the boundary accumulator.
        ApertureConfig slow = msa with { SearchRateHz = 0.05 };
        var boundary = new ApertureState { SearchAccumS = 10.0 };
        int emitted = ApertureScheduler.Step(in slow, ref boundary, [], default, identity, 1.0 / 60.0, dwells);
        Assert.Equal(1, emitted);
        Assert.Equal(0.0, boundary.SearchAccumS, 12);
        var tooLarge = new ApertureState { SearchAccumS = 10.0 + 1e-6 };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ApertureScheduler.Step(in slow, ref tooLarge, [], default, identity, 1.0 / 60.0, dwells));
    }

    [Fact]
    public void FrequencyAgilityAndPriJitterModulateEmissionsDeterministically()
    {
        ApertureConfig aperture = MakeEsaConfig();
        WaveformConfig agile = MakeWaveformConfig() with
        {
            EccmFlags = RfEccmCapabilities.FrequencyAgility | RfEccmCapabilities.PriJitter,
            HopSetSize = 8,
            BandwidthHz = 80.0e6,
            PrfHz = 15_000.0,
        };
        var dwell = new ScheduledDwell
        {
            Target = EntityHandle.Create(1, 1),
            Mode = RfRadarMode.Stt,
            BeamDirectionWorld = new Vec3d(1, 0, 0),
            DwellS = 0.005,
            AllocatedTrFraction = 1.0,
            EffectiveGainLin = aperture.Antenna.MainlobeGainLin,
            ScheduleStep = 0,
            BeamwidthScale = 1.0,
        };
        double[] jitter = [-0.08, 0.03, -0.02, 0.06, -0.05, 0.02, -0.07, 0.08];
        double spacingHz = agile.BandwidthHz / agile.HopSetSize;
        double expectedChannelBw = 0.8 * spacingHz;
        for (int step = 0; step < agile.HopSetSize; step++)
        {
            WaveformEmitter.Emit(in aperture, in agile, dwell with { ScheduleStep = (uint)step },
                EntityHandle.Create(2, 1), default, default, out RfEmission emission);
            double expectedCenter = agile.CenterFrequencyHz + (((step % agile.HopSetSize) - (0.5 * (agile.HopSetSize - 1))) * spacingHz);
            Assert.Equal(expectedCenter, emission.CenterFrequencyHz, 3);
            Assert.Equal(expectedChannelBw, emission.BandwidthHz, 6);
            Assert.Equal(agile.PrfHz * (1.0 + jitter[step]), emission.PrfHz, 6);
            Assert.Equal(agile.PrfHz * (1.0 + jitter[step]) * agile.PulseWidthS, emission.DutyCycleLin, 12);
        }

        // Same schedule step is deterministic; a different step (mod hop count) changes the channel.
        WaveformEmitter.Emit(in aperture, in agile, dwell with { ScheduleStep = 8u },
            EntityHandle.Create(2, 1), default, default, out RfEmission repeat0);
        WaveformEmitter.Emit(in aperture, in agile, dwell with { ScheduleStep = 1u },
            EntityHandle.Create(2, 1), default, default, out RfEmission step1);
        WaveformEmitter.Emit(in aperture, in agile, dwell with { ScheduleStep = 9u },
            EntityHandle.Create(2, 1), default, default, out RfEmission repeat1);
        Assert.Equal(step1.CenterFrequencyHz, repeat1.CenterFrequencyHz, 3);
        Assert.Equal(step1.PrfHz, repeat1.PrfHz, 6);
        Assert.NotEqual(repeat0.CenterFrequencyHz, step1.CenterFrequencyHz);
        Assert.InRange(repeat0.CenterFrequencyHz, agile.CenterFrequencyHz - (0.5 * agile.BandwidthHz), agile.CenterFrequencyHz + (0.5 * agile.BandwidthHz));

        // Without the ECCM flags, emission stays nominal (flags are opt-in, not always-on).
        WaveformConfig plain = MakeWaveformConfig();
        WaveformEmitter.Emit(in aperture, in plain, dwell with { ScheduleStep = 3u },
            EntityHandle.Create(2, 1), default, default, out RfEmission nominal);
        Assert.Equal(plain.CenterFrequencyHz, nominal.CenterFrequencyHz, 6);
        Assert.Equal(plain.BandwidthHz, nominal.BandwidthHz, 6);
        Assert.Equal(plain.PrfHz, nominal.PrfHz, 6);

        // Emitted processing gain follows the actual hop channel, while the config-only
        // helper remains the nominal (full-band) gain for callers without a scheduled dwell.
        WaveformConfig lpi = MakeWaveformConfig() with
        {
            WaveformKind = RfWaveformKind.LpiAgile,
            EccmFlags = RfEccmCapabilities.FrequencyAgility,
            HopSetSize = 8,
            BandwidthHz = 80.0e6,
        };
        ScheduledDwell gainDwell = dwell with { ScheduleStep = 2u };
        double emittedGain = WaveformEmitter.ComputeEmittedProcessingGainLin(in lpi, in gainDwell);
        Assert.Equal(0.8 * 80.0e6 / 8 * 0.005, emittedGain, 6);
        Assert.Equal(80.0e6 * 0.005, WaveformEmitter.ComputeProcessingGainLin(in lpi, 0.005), 6);
    }

    [Fact]
    public void WaveformEmitterRejectsNonpositiveHopPlacementAndJitterDutyOverflow()
    {
        ApertureConfig aperture = MakeEsaConfig();
        var dwell = new ScheduledDwell
        {
            Target = EntityHandle.Create(1, 1),
            Mode = RfRadarMode.Stt,
            BeamDirectionWorld = new Vec3d(1, 0, 0),
            DwellS = 0.005,
            AllocatedTrFraction = 1.0,
            EffectiveGainLin = aperture.Antenna.MainlobeGainLin,
            ScheduleStep = 0,
            BeamwidthScale = 1.0,
        };
        // Lowest hop centre = 10 MHz - 3.5*10 MHz = -25 MHz (nonpositive channel).
        WaveformConfig negativeHop = MakeWaveformConfig() with
        {
            EccmFlags = RfEccmCapabilities.FrequencyAgility,
            HopSetSize = 8,
            CenterFrequencyHz = 10.0e6,
            BandwidthHz = 80.0e6,
        };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WaveformEmitter.Emit(in aperture, in negativeHop, in dwell, EntityHandle.Create(2, 1), default, default, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WaveformEmitter.ComputeEmittedProcessingGainLin(in negativeHop, in dwell));

        // Nominal duty = 1.0 would overflow the +8% jitter peak to 1.08.
        WaveformConfig dutyOverflow = MakeWaveformConfig() with
        {
            EccmFlags = RfEccmCapabilities.PriJitter,
            PrfHz = 10_000.0,
            PulseWidthS = 100e-6,
        };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WaveformEmitter.Emit(in aperture, in dutyOverflow, in dwell, EntityHandle.Create(2, 1), default, default, out _));

        // With a worst-case-safe nominal duty, +8% emitted duty stays at/below 1.
        WaveformConfig safeDuty = dutyOverflow with { PulseWidthS = 90e-6 };
        ScheduledDwell peakDwell = dwell with { ScheduleStep = 7u };
        WaveformEmitter.Emit(in aperture, in safeDuty, in peakDwell,
            EntityHandle.Create(2, 1), default, default, out RfEmission peakJitter);
        Assert.Equal(10_800.0, peakJitter.PrfHz, 6);
        Assert.InRange(peakJitter.DutyCycleLin, 0.0, 1.0);
        Assert.Equal(0.972, peakJitter.DutyCycleLin, 12);
    }

    [Fact]
    public void EsaPartitionedDwellsWidenBeamwidthInverseSqrtFraction()
    {
        ApertureConfig esa = MakeEsaConfig() with { TotalTrModules = 100, DwellBudgetSPerSec = 1.0 };
        var identity = new Quatd(0, 0, 0, 1);
        Span<ScheduledDwell> dwells = stackalloc ScheduledDwell[2];
        DwellRequest[] twoTracks =
        [
            new DwellRequest { Target = EntityHandle.Create(1, 1), TargetPosM = new Vec3d(10_000, 0, 5000), RequestedMode = RfRadarMode.Tws, Priority = 5, DesiredRateHz = 10.0 },
            new DwellRequest { Target = EntityHandle.Create(2, 1), TargetPosM = new Vec3d(10_000, 500, 5000), RequestedMode = RfRadarMode.Tws, Priority = 5, DesiredRateHz = 10.0 },
        ];
        var state = new ApertureState();
        int n = ApertureScheduler.Step(in esa, ref state, twoTracks, new Vec3d(0, 0, 5000), identity, 0.1, dwells);
        Assert.Equal(2, n);
        double expectedScale = 1.0 / Math.Sqrt(0.5);
        WaveformConfig waveform = MakeWaveformConfig();
        for (int i = 0; i < n; i++)
        {
            Assert.Equal(0.5, dwells[i].AllocatedTrFraction, 12);
            Assert.Equal(expectedScale, dwells[i].BeamwidthScale, 12);
            Assert.Equal(esa.Antenna.MainlobeGainLin * 0.5, dwells[i].EffectiveGainLin, 9);
            WaveformEmitter.Emit(in esa, in waveform, in dwells[i], EntityHandle.Create(9, 1), default, default, out RfEmission emission);
            Assert.Equal(esa.Antenna.HalfBeamwidthRad * expectedScale, emission.Antenna.HalfBeamwidthRad, 12);
            Assert.Equal(esa.Antenna.MainlobeGainLin * 0.5, emission.Antenna.MainlobeGainLin, 9);
        }

        // An unpartitioned ESA dwell keeps the full-aperture beamwidth.
        var singleState = new ApertureState();
        int one = ApertureScheduler.Step(in esa, ref singleState, [twoTracks[0]], new Vec3d(0, 0, 5000), identity, 0.1, dwells);
        Assert.Equal(1, one);
        Assert.Equal(1.0, dwells[0].AllocatedTrFraction, 12);
        Assert.Equal(1.0, dwells[0].BeamwidthScale, 12);
        WaveformEmitter.Emit(in esa, in waveform, in dwells[0], EntityHandle.Create(9, 1), default, default, out RfEmission fullAperture);
        Assert.Equal(esa.Antenna.HalfBeamwidthRad, fullAperture.Antenna.HalfBeamwidthRad, 12);
    }

    [Fact]
    public void SchedulerEmissionSequenceCyclesAllAgileHopsAndJitterOffsetsAcrossCadences()
    {
        ApertureConfig esa = MakeEsaConfig() with
        {
            TotalTrModules = 100,
            DwellBudgetSPerSec = 1.0,
            SearchRateHz = 15.0,
            TrackRateHz = 30.0,
            TerminalSttRateHz = 60.0,
        };
        WaveformConfig agile = MakeWaveformConfig() with
        {
            EccmFlags = RfEccmCapabilities.FrequencyAgility | RfEccmCapabilities.PriJitter,
            HopSetSize = 8,
            BandwidthHz = 80.0e6,
            PrfHz = 15_000.0,
        };
        var identity = new Quatd(0, 0, 0, 1);
        var dts = 1.0 / 120.0;
        double spacing = agile.BandwidthHz / agile.HopSetSize;
        double[] jitter = [-0.08, 0.03, -0.02, 0.06, -0.05, 0.02, -0.07, 0.08];
        ScheduledDwell[] dwells = new ScheduledDwell[4];

        (int Emitted, int Hops, int Jitters) RunCadence(RfRadarMode mode, double rateHz, int ticks)
        {
            var state = new ApertureState();
            DwellRequest[] requests = mode == RfRadarMode.Rws
                ? []
                : [
                    new DwellRequest
                    {
                        Target = EntityHandle.Create(7, 1),
                        TargetPosM = new Vec3d(10_000, 0, 0),
                        RequestedMode = mode,
                        Priority = 10,
                        DesiredRateHz = rateHz,
                    },
                ];
            bool[] seenHop = new bool[agile.HopSetSize];
            bool[] seenJitter = new bool[8];
            int emitted = 0;
            for (int tick = 0; tick < ticks; tick++)
            {
                int n = ApertureScheduler.Step(in esa, ref state, requests, default, identity, dts, dwells);
                for (int j = 0; j < n; j++)
                {
                    WaveformEmitter.Emit(in esa, in agile, in dwells[j], EntityHandle.Create(9, 1), default, default, out RfEmission em);
                    int hop = (int)Math.Round(((em.CenterFrequencyHz - agile.CenterFrequencyHz) / spacing) + (0.5 * (agile.HopSetSize - 1)));
                    Assert.InRange(hop, 0, agile.HopSetSize - 1);
                    seenHop[hop] = true;
                    int jitterIdx = -1;
                    for (int k = 0; k < jitter.Length; k++)
                    {
                        if (Math.Abs((em.PrfHz / agile.PrfHz) - (1.0 + jitter[k])) < 1e-12)
                        {
                            jitterIdx = k;
                            break;
                        }
                    }

                    Assert.InRange(jitterIdx, 0, 7);
                    seenJitter[jitterIdx] = true;
                    emitted++;
                }
            }

            int hopsSeen = 0;
            for (int k = 0; k < seenHop.Length; k++)
            {
                if (seenHop[k])
                {
                    hopsSeen++;
                }
            }

            int jittersSeen = 0;
            for (int k = 0; k < seenJitter.Length; k++)
            {
                if (seenJitter[k])
                {
                    jittersSeen++;
                }
            }

            return (emitted, hopsSeen, jittersSeen);
        }

        // 120 Hz world tick: 15 Hz search emits every 8 ticks, 30 Hz track every 4, 60 Hz STT every 2.
        // A tick-indexed sequence aliases these cadences; a dwell-emission sequence must visit every hop/jitter offset.
        (int searchEmitted, int searchHops, int searchJitters) = RunCadence(RfRadarMode.Rws, 15.0, 240);
        (int trackEmitted, int trackHops, int trackJitters) = RunCadence(RfRadarMode.Tws, 30.0, 120);
        (int sttEmitted, int sttHops, int sttJitters) = RunCadence(RfRadarMode.Stt, 60.0, 120);
        Assert.True(searchEmitted >= 24, $"Expected ~30 search dwells in 2 s at 15 Hz, got {searchEmitted}.");
        Assert.True(trackEmitted >= 24, $"Expected ~30 track dwells in 1 s at 30 Hz, got {trackEmitted}.");
        Assert.True(sttEmitted >= 50, $"Expected ~60 STT dwells in 1 s at 60 Hz, got {sttEmitted}.");
        Assert.Equal(8, searchHops);
        Assert.Equal(8, searchJitters);
        Assert.Equal(8, trackHops);
        Assert.Equal(8, trackJitters);
        Assert.Equal(8, sttHops);
        Assert.Equal(8, sttJitters);
    }
}
