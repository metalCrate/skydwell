using System;
using System.IO;
using System.Linq;
using Xunit;

namespace RadarFitter.Tests;

public sealed class SampleSpecTests
{
    [Fact]
    public void SampleSpec_ValidatesAndEvaluatesAllFourAnchorKinds()
    {
        string radarBefore = File.ReadAllText(TestPaths.ColdWarRadarYaml);

        (int validateExit, string validateOut, string validateErr) = Cli.Run("validate-spec", TestPaths.SampleSpec);
        Assert.Equal(0, validateExit);
        Assert.Equal(string.Empty, validateErr);
        Assert.Contains("RadarFitter validate-spec: OK", validateOut, StringComparison.Ordinal);
        Assert.Contains("Parameters: 3 (linear=2, log10=1)", validateOut, StringComparison.Ordinal);
        Assert.Contains("Anchors: 5 (detection_range=1, pd_at_range=1, firm_track_range=2, track_rms_error=1)", validateOut, StringComparison.Ordinal);
        Assert.Contains("Warnings: none", validateOut, StringComparison.Ordinal);

        (int evalExit, string evalOut, string evalErr) = Cli.Run("eval", TestPaths.SampleSpec);
        Assert.Equal(0, evalExit);
        Assert.Equal(string.Empty, evalErr);
        Assert.Contains("Anchor ID", evalOut, StringComparison.Ordinal);
        Assert.Contains("detection-40nm", evalOut, StringComparison.Ordinal);
        Assert.Contains("beaming-notch", evalOut, StringComparison.Ordinal);
        Assert.Contains("firm-track-lookdown", evalOut, StringComparison.Ordinal);
        Assert.Contains("firm-track-coalt", evalOut, StringComparison.Ordinal);
        Assert.Contains("track-rms-5g", evalOut, StringComparison.Ordinal);
        Assert.Contains("Initial Loss -> Fitted Loss: 129.04286 -> -", evalOut, StringComparison.Ordinal);
        Assert.DoesNotContain(" n/a ", evalOut, StringComparison.Ordinal);
        Assert.DoesNotContain("error:", evalOut, StringComparison.Ordinal);
        Assert.DoesNotContain("* anchor notes:", evalOut, StringComparison.Ordinal);
        Assert.Contains("YAML patch: not produced by eval; run fit to generate calibrated values.", evalOut, StringComparison.Ordinal);
        Assert.Equal(radarBefore, File.ReadAllText(TestPaths.ColdWarRadarYaml));
    }

    [Fact]
    public void SampleSpec_DirectEvaluationIsDeterministicAcrossAllAnchorKinds()
    {
        FitSpec spec = FitSpecLoader.Load(TestPaths.SampleSpec);
        RadarSource source = RadarSource.Load(spec);
        CandidateRadar candidate = source.BuildCandidate(spec.Parameters, source.ReadInitialValues(spec.Parameters));
        var evaluator = new ScenarioEvaluator(spec);

        EvaluationResult first = evaluator.Evaluate(candidate);
        EvaluationResult second = new ScenarioEvaluator(spec).Evaluate(candidate);

        Assert.True(first.Valid, first.Error);
        Assert.Equal(string.Empty, second.Error);
        AnchorKind[] expectedKinds = [AnchorKind.DetectionRange, AnchorKind.PdAtRange, AnchorKind.FirmTrackRange, AnchorKind.FirmTrackRange, AnchorKind.TrackRmsError];
        Assert.Equal(expectedKinds, spec.Anchors.Select(a => a.Kind).ToArray());
        Assert.Equal(spec.Anchors.Count, first.Anchors.Count);
        Assert.Equal(16 + 1 + 14 + 14 + spec.Trials, first.EvaluationsUsed);
        Assert.Equal(first.EvaluationsUsed, second.EvaluationsUsed);
        Assert.Equal(BitConverter.DoubleToInt64Bits(first.Loss), BitConverter.DoubleToInt64Bits(second.Loss));
        Assert.Equal(129.04286, first.Loss, 4);

        for (int i = 0; i < first.Anchors.Count; i++)
        {
            AnchorResult anchor = first.Anchors[i];
            AnchorResult repeated = second.Anchors[i];
            Assert.True(double.IsFinite(anchor.SimValue), $"anchor {i} produced a non-finite value");
            Assert.Equal(BitConverter.DoubleToInt64Bits(anchor.SimValue), BitConverter.DoubleToInt64Bits(repeated.SimValue));
            Assert.Equal(0.0, anchor.AdditionalLoss, 15);
            Assert.Equal(string.Empty, anchor.Note);
        }

        AnchorResult detection = first.Anchors[0];
        Assert.InRange(detection.SimValue, 5000.0, 150000.0);
        Assert.Equal(106523.895264, detection.SimValue, 5);

        AnchorResult beaming = first.Anchors[1];
        Assert.InRange(beaming.SimValue, 0.0, 0.05);
        Assert.Equal(0.0, beaming.SimValue, 15);

        AnchorResult firmLookdown = first.Anchors[2];
        AnchorResult firmCoalt = first.Anchors[3];
        Assert.InRange(firmLookdown.SimValue, 30000.0, 120000.0);
        Assert.InRange(firmCoalt.SimValue, 5000.0, 150000.0);
        Assert.Equal(39129.638672, firmLookdown.SimValue, 4);
        Assert.Equal(58330.688477, firmCoalt.SimValue, 4);

        AnchorResult trackRms = first.Anchors[4];
        Assert.InRange(trackRms.SimValue, 1.0, 25000.0);
        Assert.Equal(173.384994, trackRms.SimValue, 4);

        double manualLoss = 0.0;
        for (int i = 0; i < spec.Anchors.Count; i++)
        {
            FitAnchor anchor = spec.Anchors[i];
            double residual = anchor.ComputeResidual(first.Anchors[i].SimValue);
            manualLoss += anchor.Weight * ((residual * residual) + first.Anchors[i].AdditionalLoss);
        }

        Assert.Equal(manualLoss, first.Loss, 10);
    }
}
