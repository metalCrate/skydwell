using System;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class ApertureWaveformTests
{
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
        for (int i = 0; i < 60; i++)
        {
            searchDwells += ApertureScheduler.Step(in msa, ref state, ReadOnlySpan<DwellRequest>.Empty,
                new Vec3d(0, 0, 5000), identity, 1.0 / 60.0, dwells);
        }

        Assert.True(searchDwells > 0);
        Assert.True(state.CurrentBar > 0 || state.AzScanDir != 0);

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

        // Zero-allocation gate for ApertureScheduler.Step + WaveformEmitter.EmitBatch
        var state = new ApertureState();
        Span<ScheduledDwell> dwells = stackalloc ScheduledDwell[4];
        Span<RfEmission> emissions = stackalloc RfEmission[4];
        var identity = new Quatd(0, 0, 0, 1);

        for (int i = 0; i < 16; i++)
        {
            int n = ApertureScheduler.Step(in esa, ref state, ReadOnlySpan<DwellRequest>.Empty, new Vec3d(0, 0, 5000), identity, 1.0 / 60.0, dwells);
            WaveformEmitter.EmitBatch(in esa, in lpiWaveform, dwells[..n], EntityHandle.Create(9, 1), new Vec3d(0, 0, 5000), new Vec3d(250, 0, 0), emissions);
        }

        int gen0Before = GC.CollectionCount(0);
        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
        {
            int n = ApertureScheduler.Step(in esa, ref state, ReadOnlySpan<DwellRequest>.Empty, new Vec3d(0, 0, 5000), identity, 1.0 / 60.0, dwells);
            WaveformEmitter.EmitBatch(in esa, in lpiWaveform, dwells[..n], EntityHandle.Create(9, 1), new Vec3d(0, 0, 5000), new Vec3d(250, 0, 0), emissions);
        }
        long bytesAfter = GC.GetAllocatedBytesForCurrentThread();
        int gen0After = GC.CollectionCount(0);
        Assert.Equal(0, bytesAfter - bytesBefore);
        Assert.Equal(gen0Before, gen0After);
    }
}
