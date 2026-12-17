using System;
using System.Text;

namespace SimCli;

/// <summary>Human-readable table and deterministic summary for a <see cref="PkSuiteResult"/>.</summary>
public static class PkReport
{
    public static string Format(PkSuiteResult result)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Monte Carlo Pk suite - deterministic fixed-seed RF/EW fire-control kill probability");
        sb.AppendLine(FormattableString.Invariant(
            $"seed-base=0x{result.SeedBase:x16} trials-per-scenario={result.Trials} warmup-trials={result.WarmupTrials}"));
        sb.AppendLine(FormattableString.Invariant(
            $"kill-criterion=terminal Firm/Coasting track on the aircraft, |pos error| <= {result.LethalRadiusM:F1} m and |vel error| <= {result.MaxVelocityErrorMps:F1} m/s; untracked trial = miss"));
        sb.AppendLine(FormattableString.Invariant(
            $"model=update-period {1000.0 * PkModel.DwellPeriodS:F1} ms with emitted STT dwell {1000.0 * PkModel.RadarDwellS:F1} ms ({PkModel.DwellCount} updates, evaluate at {PkModel.EngagementEndS:F1} s), X-band {PkModel.RadarFrequencyHz / 1e9:F1} GHz {PkModel.RadarBandwidthHz / 1e6:F1} MHz, 2-of-3 IMM tracker (coast {PkModel.TrackerCoastThresholdS:F1} s, drop {PkModel.TrackerDropThresholdS:F1} s)"));
        sb.AppendLine();

        sb.AppendLine("Pk table");
        sb.AppendLine("scenario                        case          trials  kills      Pk  95% CI (Wilson)   tracked  posErr(m)  velErr(m/s)");
        for (int i = 0; i < result.Scenarios.Length; i++)
        {
            PkScenarioResult row = result.Scenarios[i];
            string pos = row.TrackedTrials > 0 ? row.MeanPosErrorM.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) : "n/a";
            string vel = row.TrackedTrials > 0 ? row.MeanVelErrorMps.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) : "n/a";
            sb.AppendLine(FormattableString.Invariant(
                $"{row.Id,-30}  {row.Case,-12}  {row.Trials,6}  {row.Kills,5}  {row.Pk,6:F3}  [{row.PkCi95Low,5:F3}, {row.PkCi95High,5:F3}]  {row.TrackedTrials,7}  {pos,9}  {vel,11}"));
        }

        sb.AppendLine();
        sb.AppendLine("scenario matrix");
        for (int i = 0; i < result.Scenarios.Length; i++)
        {
            PkScenarioResult row = result.Scenarios[i];
            sb.AppendLine(FormattableString.Invariant($"  {row.Id}: {row.Description}"));
        }

        sb.AppendLine();
        sb.AppendLine("exit-gate contrasts (computed from measured Pk, no expected outcome is stored in the harness)");
        for (int i = 0; i < result.Contrasts.Length; i++)
        {
            PkContrast c = result.Contrasts[i];
            sb.AppendLine(FormattableString.Invariant(
                $"  {c.Label}: Pk({c.HighId})={c.HighPk:F3} - Pk({c.LowId})={c.LowPk:F3} => delta={c.Delta:+0.000;-0.000;0.000}"));
        }

        sb.AppendLine();
        sb.AppendLine("deterministic summary");
        sb.AppendLine(FormattableString.Invariant(
            $"  scenarios={result.Scenarios.Length} trials={result.Trials * result.Scenarios.Length} simulated-dwells={result.RadarDwellSubsteps} outcome-digest=0x{result.OutcomeDigest:x16}"));
        for (int i = 0; i < result.Scenarios.Length; i++)
        {
            PkScenarioResult row = result.Scenarios[i];
            sb.AppendLine(FormattableString.Invariant(
                $"  {row.Id,-30} seed=0x{row.Seed:x16} kills={row.Kills}/{row.Trials} tracked={row.TrackedTrials} digest=0x{row.OutcomeDigest:x16}"));
        }

        sb.AppendLine();
        sb.AppendLine(FormattableString.Invariant(
            $"allocation: radar-dwell {result.RadarDwellAllocBytes} B / {result.RadarDwellSubsteps} substeps; ewr-ew {result.EwrEwAllocBytes} B / {result.EwrEwSubsteps} substeps; chaff {result.ChaffAllocBytes} B / {result.ChaffSubsteps} substeps; whole-measured-pass {result.MeasuredTotalAllocBytes} B; allocating-control {result.ControlAllocBytes} B / {result.ControlSubsteps} substeps"));
        sb.AppendLine(FormattableString.Invariant(
            $"allocation-gate: {(result.AllocationGatePassed ? "PASS" : "FAIL")} (zero bytes per measured substep and across the measured pass; control is nonzero, so the counter is proven live)"));
        sb.AppendLine(FormattableString.Invariant(
            $"timing: elapsed-ms={result.ElapsedMs:F1} budget-ms={result.TimingBudgetMs:F1} timing-gate: {(result.TimingGatePassed ? "PASS" : "FAIL")}"));
        return sb.ToString();
    }
}
