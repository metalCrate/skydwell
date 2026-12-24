using System.Globalization;
using SimCore;
using SimCore.Contracts;

namespace RadarViewer;

/// <summary>
/// Viewer-owned closed-loop radar demonstration. Every beam, return and track in
/// this file is produced by public SimCore kernels; the harness supplies synthetic
/// targets, tasking and display history. No simulator/world code is instrumented.
/// </summary>
public sealed class RadarDemoSim
{
    public const double Dt = 1.0 / 120.0;
    public const int TicksPerFrame = 4;
    public const double WarmupS = 9.2;
    private const double AutoLoopS = 90.0;
    public const double VectorHorizonS = 15.0;
    public const int MaxTracks = 24;
    private static readonly Vec3d RadarPositionM = new(0.0, 0.0, 5000.0);
    private static readonly Vec3d RadarVelocityMps = new(0.0, 0.0, 0.0);
    private static readonly Quatd Identity = new(0.0, 0.0, 0.0, 1.0);
    private static readonly EntityHandle RadarHandle = EntityHandle.Create(1, 1);
    private const ulong BaseSeed = 0x5241_4441_5231UL;
    // Slight per-slot rate spacing keeps electronic revisits from bunching
    // into a single tick. The scheduler then hands most targets a narrow
    // full-aperture beam instead of splitting the array many ways at once.
    private static readonly double[] AesaRateOffsetHz =
    [
        -1.63, -1.18, -0.71, -0.34, +0.12, +0.53,
        +0.97, +1.38, -1.41, -0.92, -0.48, +0.27,
        +0.76, +1.09, -0.19, -0.58, +0.05, +0.84,
        -1.02, +0.41, +1.24, -0.87, +0.62, -1.29,
    ];

    private readonly RadarPreset _preset;
    private ApertureState _aperture;
    private readonly TrackSlot[] _tracks = new TrackSlot[MaxTracks];
    private readonly ScheduledDwell[] _dwellScratch = new ScheduledDwell[MaxTracks + 2];
    private readonly DwellRequest[] _requests = new DwellRequest[MaxTracks + 2];
    private readonly RfDetection[] _detectionScratch = new RfDetection[MaxTracks * 2];
    private readonly CcmOutcome[] _outcomeScratch = new CcmOutcome[MaxTracks * 2];
    private readonly RfTargetDescriptor[] _targetScratch = new RfTargetDescriptor[MaxTracks];
    private readonly List<BeamFrame> _beams = new(512);
    private readonly List<ReturnFrame> _returns = new(512);
    private readonly TargetState[] _targets = [];

    private Xoroshiro128Plus _rng;
    private uint _nextTrackId;
    private bool _playing = true;
    private long _tick;
    private int _searchCursor;
    private long _totalBeams;
    private long _totalRawReturns;
    private long _totalAcceptedReturns;
    private long _totalRejectedReturns;
    private int _peakFirmTracks;
    private int _peakTentativeTracks;
    private int _peakCoastingTracks;
    private int _maxActiveTracks;
    private int _rawMainlobeReturns;
    private int _beamsWithReturns;
    private int _beamsWithMultipleReturns;
    private int _maxReturnsInBeam;

    public RadarDemoSim(string mode = RadarPresets.AesaId)
    {
        _preset = RadarPresets.Get(mode);
        _targets = TargetScript.Build(_preset.Id);
        Reset();
    }

    public string Mode => _preset.Id;
    public bool Playing
    {
        get => _playing;
        set => _playing = value;
    }

    public void Reset()
    {
        _aperture = new ApertureState();
        Array.Clear(_tracks);
        Array.Clear(_detectionScratch);
        Array.Clear(_outcomeScratch);
        _nextTrackId = 1;
        _rng = Xoroshiro128Plus.FromSeed(BaseSeed + (ulong)(_preset.IsEsa ? 17 : 43));
        _tick = 0;
        _searchCursor = 0;
        _totalBeams = 0;
        _totalRawReturns = 0;
        _totalAcceptedReturns = 0;
        _totalRejectedReturns = 0;
        _peakFirmTracks = 0;
        _peakTentativeTracks = 0;
        _peakCoastingTracks = 0;
        _maxActiveTracks = 0;
        _rawMainlobeReturns = 0;
        _beamsWithReturns = 0;
        _beamsWithMultipleReturns = 0;
        _maxReturnsInBeam = 0;
        _beams.Clear();
        _returns.Clear();
        TargetScript.Reset(_targets);

        // Start in steady state, as a viewer would when opened on a running scenario.
        int warmupTicks = (int)Math.Round(WarmupS / Dt);
        for (int i = 0; i < warmupTicks; i++)
        {
            StepTick();
        }
    }

    public void StepFrame()
    {
        if (GetTimeSeconds() >= AutoLoopS)
        {
            Reset();
            return;
        }

        for (int i = 0; i < TicksPerFrame; i++)
        {
            StepTick();
        }
    }

    public static string DescribePreset(string mode) => RadarPresets.Get(mode).Description;

    private void StepTick()
    {
        double nowS = _tick * Dt;
        int requestCount = BuildRequests(nowS);

        int dwellCount = ApertureScheduler.Step(
            in _preset.Aperture,
            ref _aperture,
            _requests.AsSpan(0, requestCount),
            RadarPositionM,
            Identity,
            Dt,
            _dwellScratch);

        bool emitted = false;
        for (int d = 0; d < dwellCount; d++)
        {
            ScheduledDwell dwell = _dwellScratch[d];
            if (!_preset.IsEsa && dwell.Mode == RfRadarMode.Rws)
            {
                // Viewer tasking commands multi-target TWS for the mechanical demo.
                // The MSA scheduler still emits its real physical bar raster.
                dwell = dwell with { Mode = RfRadarMode.Tws };
            }

            WaveformEmitter.Emit(
                in _preset.Aperture,
                in _preset.Waveform,
                in dwell,
                RadarHandle,
                RadarPositionM,
                RadarVelocityMps,
                out RfEmission tx);

            emitted = true;
            _totalBeams++;
            string kind = dwell.Mode == RfRadarMode.Rws && dwell.Target == default ? "search" : "track";
            _beams.Add(new BeamFrame(
                TimeS: nowS,
                AzRad: dwell.AzimuthLocalRad,
                ElRad: dwell.ElevationLocalRad,
                HalfWidthRad: tx.Antenna.HalfBeamwidthRad,
                DwellMs: dwell.DwellS * 1000.0,
                TrFraction: dwell.AllocatedTrFraction,
                Mode: ModeLabel(dwell.Mode),
                Kind: kind,
                TargetHandle: dwell.Target.Raw,
                ScheduleStep: dwell.ScheduleStep));

            if (kind == "search")
            {
                _searchCursor++;
            }

            int rawCount = EvaluateReturns(nowS, in tx, in dwell);
            if (rawCount == 0)
            {
                TrackerAndFusion.Step(
                    _tracks,
                    ReadOnlySpan<CcmOutcome>.Empty,
                    nowS,
                    RadarPositionM,
                    RadarVelocityMps,
                    tx.CenterFrequencyHz,
                    in _preset.Tracker,
                    ref _nextTrackId);
            }
        }

        if (!emitted)
        {
            TrackerAndFusion.Step(
                _tracks,
                ReadOnlySpan<CcmOutcome>.Empty,
                nowS,
                RadarPositionM,
                RadarVelocityMps,
                _preset.Receiver.CenterFrequencyHz,
                in _preset.Tracker,
                ref _nextTrackId);
        }

        // The target script advances after sensing, matching the usual sense-then-act split.
        TargetScript.Advance(_targets, Dt);

        _tick++;
        double frameNowS = _tick * Dt;
        PruneHistory(frameNowS);
        SampleTrackOccupancy(nowS + Dt);
    }

    private int EvaluateReturns(double nowS, in RfEmission tx, in ScheduledDwell dwell)
    {
        BuildTargetDescriptors(nowS);
        double beamDotForward = Math.Clamp(dwell.BeamDirectionWorld.X, -1.0, 1.0);
        double scanAngleRad = Math.Acos(beamDotForward);

        int rawCount = FrontEndReceiver.EvaluateRadarTargets(
            _targetScratch.AsSpan(0, _targets.Length),
            ReadOnlySpan<RfEmission>.Empty,
            in tx,
            in _preset.Receiver,
            in _preset.FrontEnd,
            RadarPositionM,
            RadarVelocityMps,
            dwell.BeamDirectionWorld,
            scanAngleRad,
            dwell.Mode,
            ref _rng,
            _detectionScratch);

        int outcomeCount = rawCount == 0
            ? 0
            : CounterCountermeasureGate.Evaluate(
                _detectionScratch.AsSpan(0, rawCount),
                in _preset.Receiver,
                in _preset.Ccm,
                _outcomeScratch);

        _totalRawReturns += rawCount;
        if (rawCount > 0)
        {
            _beamsWithReturns++;
        }

        if (rawCount > 1)
        {
            _beamsWithMultipleReturns++;
        }

        _maxReturnsInBeam = Math.Max(_maxReturnsInBeam, rawCount);
        double cosTxHalfBeam = Math.Cos(tx.Antenna.HalfBeamwidthRad);
        // Viewer-owned mainlobe qualification before the tracker: taper recoveries
        // outside the antenna footprint are still plotted as raw receiver returns,
        // but do not seed or update track files in this clean viewer scenario.
        int trackerOutcomeCount = 0;
        for (int i = 0; i < rawCount; i++)
        {
            RfDetection det = _detectionScratch[i];
            int targetIndex = (int)det.Target.Index - 100;
            bool insideFootprint = false;
            if ((uint)targetIndex < (uint)_targets.Length)
            {
                TargetState truth = _targets[targetIndex];
                Vec3d toTarget = SimMath.SafeNormalize(new Vec3d(
                    truth.PositionM.X - RadarPositionM.X,
                    truth.PositionM.Y - RadarPositionM.Y,
                    truth.PositionM.Z - RadarPositionM.Z));
                double cosPointer = (toTarget.X * dwell.BeamDirectionWorld.X) +
                                    (toTarget.Y * dwell.BeamDirectionWorld.Y) +
                                    (toTarget.Z * dwell.BeamDirectionWorld.Z);
                if (cosPointer >= cosTxHalfBeam)
                {
                    _rawMainlobeReturns++;
                    insideFootprint = true;
                }
            }

            bool accepted = i < outcomeCount && _outcomeScratch[i].Accepted;
            if (accepted)
            {
                _totalAcceptedReturns++;
            }
            else
            {
                _totalRejectedReturns++;
            }

            _returns.Add(new ReturnFrame(
                TimeS: nowS,
                AzRad: det.AzRad,
                ElRad: det.ElRad,
                RangeM: det.RangeM,
                SnrDb: ToDb(det.SnrLin),
                SinrDb: ToDb(det.SinrLin),
                DopplerHz: det.DopplerHz,
                Accepted: accepted,
                Mode: ModeLabel(dwell.Mode),
                TargetHandle: det.Target.Raw));

            if (accepted && (!_preset.TrackOnlyInsideFootprint || insideFootprint))
            {
                _outcomeScratch[trackerOutcomeCount++] = _outcomeScratch[i];
            }
        }

        if (rawCount > 0)
        {
            RfReceiverSpec dwellRx = FrontEndReceiver.ComputeEffectiveReceiver(in _preset.Receiver, in tx);
            TrackerAndFusion.Step(
                _tracks,
                _outcomeScratch.AsSpan(0, trackerOutcomeCount),
                nowS,
                RadarPositionM,
                RadarVelocityMps,
                dwellRx.CenterFrequencyHz,
                in _preset.Tracker,
                ref _nextTrackId);
        }

        return rawCount;
    }

    private int BuildRequests(double nowS)
    {
        int count = 0;
        for (int i = 0; i < _tracks.Length; i++)
        {
            ref TrackSlot trk = ref _tracks[i];
            if (trk.TrackId == 0 || trk.State == TrackLifecycleState.Dropped)
            {
                continue;
            }

            Track3D view = TrackerAndFusion.QueryTrack3D(in trk, in _preset.Tracker, nowS, (uint)_tick);
            if (!view.Valid)
            {
                continue;
            }

            byte priority = view.State switch
            {
                TrackLifecycleState.Firm => (byte)90,
                TrackLifecycleState.Tentative => (byte)60,
                _ => (byte)30,
            };
            double desiredRateHz = _preset.TrackRateHz + (_preset.IsEsa ? AesaRateOffsetHz[i] : 0.0);
            _requests[count++] = new DwellRequest
            {
                Target = trk.LastTargetHint,
                TargetPosM = view.PositionM,
                RequestedMode = RfRadarMode.Tws,
                Priority = priority,
                DesiredRateHz = desiredRateHz,
            };
        }

        if (_preset.IsEsa)
        {
            // A viewer-defined search fence keeps the radar looking for new targets
            // while track revisits consume the shared aperture budget.
            double azRad = RadarPresets.SurveyAzRad(_searchCursor);
            var sinCos = Math.SinCos(azRad);
            double rangeM = _preset.MaxRangeM;
            _requests[count++] = new DwellRequest
            {
                Target = default,
                TargetPosM = new Vec3d(
                    RadarPositionM.X + (rangeM * sinCos.Cos),
                    RadarPositionM.Y + (rangeM * sinCos.Sin),
                    RadarPositionM.Z),
                RequestedMode = RfRadarMode.Rws,
                Priority = 1,
                DesiredRateHz = _preset.SearchRateHz,
            };
        }

        return count;
    }

    private void BuildTargetDescriptors(double nowS)
    {
        for (int i = 0; i < _targets.Length; i++)
        {
            TargetState target = _targets[i];
            _targetScratch[i] = new RfTargetDescriptor
            {
                Target = EntityHandle.Create((uint)(i + 100), 1),
                PositionM = target.PositionM,
                VelocityMps = target.VelocityMps,
                BodyToWorld = target.BodyToWorld,
                Rcs = new RcsProfile { NoseRcsM2 = 4.0, BeamRcsM2 = 5.0, TailRcsM2 = 4.5 },
                PhysicalLengthM = target.RadarLengthM,
                SwerlingCase = 1,
                PropulsionKind = RfTargetPropulsionKind.Jet,
            };
        }
    }

    private void PruneHistory(double nowS)
    {
        double beamCutoff = nowS - _preset.BeamAfterglowS;
        while (_beams.Count > 0 && _beams[0].TimeS < beamCutoff)
        {
            _beams.RemoveAt(0);
        }

        double returnCutoff = nowS - _preset.ReturnAfterglowS;
        while (_returns.Count > 0 && _returns[0].TimeS < returnCutoff)
        {
            _returns.RemoveAt(0);
        }
    }

    private void SampleTrackOccupancy(double nowS)
    {
        int firm = 0;
        int tentative = 0;
        int coasting = 0;
        int active = 0;
        for (int i = 0; i < _tracks.Length; i++)
        {
            TrackLifecycleState state = _tracks[i].State;
            if (state == TrackLifecycleState.Dropped)
            {
                continue;
            }

            active++;
            if (state == TrackLifecycleState.Firm)
            {
                firm++;
            }
            else if (state == TrackLifecycleState.Tentative)
            {
                tentative++;
            }
            else if (state == TrackLifecycleState.Coasting)
            {
                coasting++;
            }
        }

        _maxActiveTracks = Math.Max(_maxActiveTracks, active);
        _peakFirmTracks = Math.Max(_peakFirmTracks, firm);
        _peakTentativeTracks = Math.Max(_peakTentativeTracks, tentative);
        _peakCoastingTracks = Math.Max(_peakCoastingTracks, coasting);
    }

    public RadarFrameDto BuildFrame()
    {
        double nowS = _tick * Dt;
        TrackFrame[] tracks = BuildTrackFrames();
        int firm = 0;
        int tentative = 0;
        int coasting = 0;
        foreach (TrackFrame track in tracks)
        {
            if (track.State == "firm")
            {
                firm++;
            }
            else if (track.State == "tentative")
            {
                tentative++;
            }
            else if (track.State == "coasting")
            {
                coasting++;
            }
        }

        int accepted = 0;
        int rejected = 0;
        foreach (ReturnFrame item in _returns)
        {
            if (item.Accepted)
            {
                accepted++;
            }
            else
            {
                rejected++;
            }
        }

        int searchBeams = 0;
        int trackBeams = 0;
        foreach (BeamFrame item in _beams)
        {
            if (item.Kind == "search")
            {
                searchBeams++;
            }
            else
            {
                trackBeams++;
            }
        }

        var stats = new FrameStatsDto(
            Beams: _beams.Count,
            SearchBeams: searchBeams,
            TrackBeams: trackBeams,
            AcceptedReturns: accepted,
            RejectedReturns: rejected,
            FirmTracks: firm,
            TentativeTracks: tentative,
            CoastingTracks: coasting,
            ActiveTracks: tracks.Length);

        return new RadarFrameDto(
            SchemaVersion: 1,
            Mode: _preset.Id,
            Preset: new RadarProfileDto(
                Id: _preset.Id,
                Name: _preset.Name,
                Eyebrow: _preset.Eyebrow,
                SteeringLabel: _preset.SteeringLabel,
                TechniqueLabel: _preset.TechniqueLabel,
                Description: _preset.Description,
                LimbLabel: _preset.LimbLabel,
                IsEsa: _preset.IsEsa,
                SectorHalfAngleRad: _preset.SectorHalfAngleRad,
                MaxRangeM: _preset.MaxRangeM,
                SearchRateHz: _preset.SearchRateHz,
                TrackRateHz: _preset.TrackRateHz,
                NominalDwellMs: _preset.Aperture.NominalDwellS * 1000.0,
                FullBeamwidthDeg: _preset.Aperture.Antenna.HalfBeamwidthRad * 2.0 * 180.0 / Math.PI,
                TrModules: _preset.IsEsa ? _preset.Aperture.TotalTrModules : 0,
                Bars: _preset.IsEsa ? 0 : _preset.Aperture.BarCount),
            Playing: _playing,
            SimTimeS: nowS,
            Tick: _tick,
            FrameDtS: TicksPerFrame * Dt,
            BeamAfterglowS: _preset.BeamAfterglowS,
            ReturnAfterglowS: _preset.ReturnAfterglowS,
            VectorHorizonS: VectorHorizonS,
            RangeRingsM: [20_000.0, 40_000.0, 60_000.0],
            Beams: _beams.ToArray(),
            Returns: _returns.ToArray(),
            Tracks: tracks,
            Truth: BuildTruthFrames(),
            Stats: stats);
    }

    private TrackFrame[] BuildTrackFrames()
    {
        double nowS = _tick * Dt;
        var output = new List<TrackFrame>(MaxTracks);
        for (int i = 0; i < _tracks.Length; i++)
        {
            ref TrackSlot trk = ref _tracks[i];
            if (trk.TrackId == 0 || trk.State == TrackLifecycleState.Dropped)
            {
                continue;
            }

            Track3D view = TrackerAndFusion.QueryTrack3D(in trk, in _preset.Tracker, nowS, (uint)_tick);
            if (!view.Valid || !IsFinite(view.PositionM) || !IsFinite(view.VelocityMps))
            {
                continue;
            }

            RelativePolar(view.PositionM, RadarPositionM, out double rangeM, out double azRad, out double elRad);
            output.Add(new TrackFrame(
                TrackId: view.TrackId,
                State: view.State.ToString().ToLowerInvariant(),
                TargetHint: trk.LastTargetHint.Index >= 99 ? (int)(trk.LastTargetHint.Index - 99) : 0,
                HitCount: trk.HitCount,
                WindowCount: trk.WindowCount,
                LastUpdateAgeS: nowS - trk.LastUpdateTimeS,
                LastDetectionAgeS: nowS - trk.LastDetectionTimeS,
                RangeM: rangeM,
                AzRad: azRad,
                ElRad: elRad,
                Filter: new FilterSnapshot(
                    view.PositionM.X, view.PositionM.Y,
                    view.Covariance[0], view.Covariance[1], view.Covariance[10],
                    _preset.Tracker.Kind == RadarTrackerKind.ImmKalman
                        ? new ModelSnapshot(trk.ModeProbCv, trk.ModeProbCa,
                            trk.CvState.X[0], trk.CvState.X[1], trk.CaState.X[0], trk.CaState.X[1])
                        : null),
                VelEastMps: view.VelocityMps.X,
                VelNorthMps: view.VelocityMps.Y,
                SpeedMps: Math.Sqrt((view.VelocityMps.X * view.VelocityMps.X) + (view.VelocityMps.Y * view.VelocityMps.Y))));
        }

        output.Sort(static (a, b) => a.TrackId.CompareTo(b.TrackId));
        return output.ToArray();
    }

    private TruthFrame[] BuildTruthFrames()
    {
        var output = new TruthFrame[_targets.Length];
        for (int i = 0; i < _targets.Length; i++)
        {
            TargetState target = _targets[i];
            RelativePolar(target.PositionM, RadarPositionM, out double rangeM, out double azRad, out double _);
            output[i] = new TruthFrame(
                Id: i + 1,
                Label: BuildScriptLabel(target.ScriptLabel),
                EastM: target.PositionM.X,
                NorthM: target.PositionM.Y,
                RangeM: rangeM,
                AzRad: azRad,
                VelEastMps: target.VelocityMps.X,
                VelNorthMps: target.VelocityMps.Y,
                SpeedMps: Math.Sqrt((target.VelocityMps.X * target.VelocityMps.X) + (target.VelocityMps.Y * target.VelocityMps.Y)),
                ScriptLabel: target.ScriptLabel);
        }

        return output;
    }

    public SimDiagnostics GetDiagnostics()
    {
        int firm = 0;
        int tentative = 0;
        int coasting = 0;
        int active = 0;
        for (int i = 0; i < _tracks.Length; i++)
        {
            TrackLifecycleState state = _tracks[i].State;
            if (state == TrackLifecycleState.Dropped)
            {
                continue;
            }

            active++;
            if (state == TrackLifecycleState.Firm)
            {
                firm++;
            }
            else if (state == TrackLifecycleState.Tentative)
            {
                tentative++;
            }
            else if (state == TrackLifecycleState.Coasting)
            {
                coasting++;
            }
        }

        return new SimDiagnostics(
            TotalBeams: _totalBeams,
            TotalRawReturns: _totalRawReturns,
            TotalAcceptedReturns: _totalAcceptedReturns,
            TotalRejectedReturns: _totalRejectedReturns,
            RawMainlobeReturns: _rawMainlobeReturns,
            BeamsWithReturns: _beamsWithReturns,
            BeamsWithMultipleReturns: _beamsWithMultipleReturns,
            MaxReturnsInBeam: _maxReturnsInBeam,
            CurrentActiveTracks: active,
            CurrentFirmTracks: firm,
            CurrentTentativeTracks: tentative,
            CurrentCoastingTracks: coasting,
            PeakActiveTracks: _maxActiveTracks,
            PeakFirmTracks: _peakFirmTracks,
            PeakTentativeTracks: _peakTentativeTracks,
            PeakCoastingTracks: _peakCoastingTracks);
    }

    public double GetTimeSeconds() => _tick * Dt;

    public string GetDeterminismFingerprint()
    {
        SimDiagnostics d = GetDiagnostics();
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{d.TotalBeams}|{d.TotalRawReturns}|{d.TotalAcceptedReturns}|{d.TotalRejectedReturns}|{d.CurrentActiveTracks}|{d.CurrentFirmTracks}|{d.CurrentCoastingTracks}|{GetTimeSeconds():F6}");
    }

    private static string BuildScriptLabel(string label) => label;

    private static string ModeLabel(RfRadarMode mode) => mode.ToString().ToUpperInvariant();

    private static double ToDb(double linear) => linear > 0.0 ? 10.0 * Math.Log10(linear) : double.NegativeInfinity;

    private static bool IsFinite(Vec3d value) =>
        double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Z);

    private static void RelativePolar(Vec3d targetPosM, Vec3d originM, out double rangeM, out double azRad, out double elRad)
    {
        double x = targetPosM.X - originM.X;
        double y = targetPosM.Y - originM.Y;
        double z = targetPosM.Z - originM.Z;
        double horizontal = Math.Sqrt((x * x) + (y * y));
        rangeM = Math.Sqrt((horizontal * horizontal) + (z * z));
        azRad = Math.Atan2(y, x);
        elRad = Math.Atan2(z, horizontal);
    }
}

public sealed record BeamFrame(
    double TimeS,
    double AzRad,
    double ElRad,
    double HalfWidthRad,
    double DwellMs,
    double TrFraction,
    string Mode,
    string Kind,
    ulong TargetHandle,
    uint ScheduleStep);

public sealed record ReturnFrame(
    double TimeS,
    double AzRad,
    double ElRad,
    double RangeM,
    double SnrDb,
    double SinrDb,
    double DopplerHz,
    bool Accepted,
    string Mode,
    ulong TargetHandle);

public sealed record ModelSnapshot(double Cv, double Ca, double CvEast, double CvNorth, double CaEast, double CaNorth);

public sealed record FilterSnapshot(double East, double North, double VarEast, double CovEN, double VarNorth, ModelSnapshot? Models);

public sealed record TrackFrame(
    FilterSnapshot Filter,
    uint TrackId,
    string State,
    int TargetHint,
    int HitCount,
    int WindowCount,
    double LastUpdateAgeS,
    double LastDetectionAgeS,
    double RangeM,
    double AzRad,
    double ElRad,
    double VelEastMps,
    double VelNorthMps,
    double SpeedMps);

public sealed record TruthFrame(
    double EastM,
    double NorthM,
    int Id,
    string Label,
    double RangeM,
    double AzRad,
    double VelEastMps,
    double VelNorthMps,
    double SpeedMps,
    string ScriptLabel);

public sealed record FrameStatsDto(
    int Beams,
    int SearchBeams,
    int TrackBeams,
    int AcceptedReturns,
    int RejectedReturns,
    int FirmTracks,
    int TentativeTracks,
    int CoastingTracks,
    int ActiveTracks);

public sealed record RadarProfileDto(
    string Id,
    string Name,
    string Eyebrow,
    string SteeringLabel,
    string TechniqueLabel,
    string Description,
    string LimbLabel,
    bool IsEsa,
    double SectorHalfAngleRad,
    double MaxRangeM,
    double SearchRateHz,
    double TrackRateHz,
    double NominalDwellMs,
    double FullBeamwidthDeg,
    int TrModules,
    int Bars);

public sealed record RadarFrameDto(
    int SchemaVersion,
    string Mode,
    RadarProfileDto Preset,
    bool Playing,
    double SimTimeS,
    long Tick,
    double FrameDtS,
    double BeamAfterglowS,
    double ReturnAfterglowS,
    double VectorHorizonS,
    double[] RangeRingsM,
    BeamFrame[] Beams,
    ReturnFrame[] Returns,
    TrackFrame[] Tracks,
    TruthFrame[] Truth,
    FrameStatsDto Stats);

public sealed record SimDiagnostics(
    long TotalBeams,
    long TotalRawReturns,
    long TotalAcceptedReturns,
    long TotalRejectedReturns,
    int RawMainlobeReturns,
    int BeamsWithReturns,
    int BeamsWithMultipleReturns,
    int MaxReturnsInBeam,
    int CurrentActiveTracks,
    int CurrentFirmTracks,
    int CurrentTentativeTracks,
    int CurrentCoastingTracks,
    int PeakActiveTracks,
    int PeakFirmTracks,
    int PeakTentativeTracks,
    int PeakCoastingTracks);
