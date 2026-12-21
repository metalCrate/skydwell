using System;
using System.Collections.Generic;
using AircraftTuner.Model;
using SimCore;

namespace AircraftTuner.Engine;

/// <summary>Computes deterministic handling, control-use and diagnostic metrics from one flight trace.</summary>
internal static class MetricsCalculator
{
    private const double GravityMps2 = 9.80665;
    private const double Degree = Math.PI / 180.0;

    public static IReadOnlyDictionary<string, double> Compute(
        ScenarioRunResult run,
        EvaluationSpec evaluation,
        AirframeDefinition definition)
    {
        if (run.Samples.Count < 2)
        {
            throw new InvalidOperationException($"scenario '{run.Scenario.Id}' produced fewer than two samples");
        }

        var metrics = new Dictionary<string, double>(StringComparer.Ordinal);
        double duration = run.Samples[^1].TimeS;
        IReadOnlyList<FlightSample> samples = run.Samples;

        double[] loadFactor = Select(samples, s => s.LoadFactor);
        double[] pitchRate = Select(samples, s => s.PitchRateDps);
        double[] rollRate = Select(samples, s => s.RollRateDps);
        double[] yawRate = Select(samples, s => s.YawRateDps);
        double[] sideslip = Select(samples, s => s.SideslipDeg);
        double[] alpha = Select(samples, s => s.AlphaDeg);
        double[] times = Select(samples, s => s.TimeS);

        AddChannel(metrics, MetricCatalog.LoadFactor, times, loadFactor, evaluation, duration);
        AddChannel(metrics, MetricCatalog.PitchRate, times, pitchRate, evaluation, duration);
        AddChannel(metrics, MetricCatalog.RollRate, times, rollRate, evaluation, duration);
        AddChannel(metrics, MetricCatalog.YawRate, times, yawRate, evaluation, duration);
        AddChannel(metrics, MetricCatalog.Sideslip, times, sideslip, evaluation, duration);
        AddChannel(metrics, MetricCatalog.Alpha, times, alpha, evaluation, duration);

        int count = samples.Count;
        int stickSaturated = 0;
        int anySurfaceSaturated = 0;
        int pitchSaturated = 0;
        int rollSaturated = 0;
        int yawSaturated = 0;
        int finite = 1;
        foreach (FlightSample sample in samples)
        {
            if (sample.InputSaturated)
            {
                stickSaturated++;
            }

            bool pitchSat = Math.Abs(sample.PitchSurface) >= 0.995;
            bool rollSat = Math.Abs(sample.RollSurface) >= 0.995;
            bool yawSat = Math.Abs(sample.YawSurface) >= 0.995;
            if (pitchSat)
            {
                pitchSaturated++;
            }

            if (rollSat)
            {
                rollSaturated++;
            }

            if (yawSat)
            {
                yawSaturated++;
            }

            if (pitchSat || rollSat || yawSat)
            {
                anySurfaceSaturated++;
            }

            if (!IsFinite(sample))
            {
                finite = 0;
            }
        }

        ControlSystem? law = definition.Control;
        SurfaceLimits limits = definition.ControlLimits;
        double maxSlewUsage = 0.0;
        int slewSaturated = 0;
        int slewIntervals = 0;
        double pitchStep = law is null || limits.PitchRad <= 0 ? 0 : law.SlewRadPerS.X * run.DtS / limits.PitchRad;
        double rollStep = law is null || limits.RollRad <= 0 ? 0 : law.SlewRadPerS.Y * run.DtS / limits.RollRad;
        double yawStep = law is null || limits.YawRad <= 0 ? 0 : law.SlewRadPerS.Z * run.DtS / limits.YawRad;
        for (int index = 1; index < count; index++)
        {
            FlightSample previous = samples[index - 1];
            FlightSample current = samples[index];
            if (!previous.ControlInitialized)
            {
                continue;
            }

            slewIntervals++;
            double usage = Maximum(
                SlewUsage(current.PitchSurface - previous.PitchSurface, pitchStep),
                SlewUsage(current.RollSurface - previous.RollSurface, rollStep),
                SlewUsage(current.YawSurface - previous.YawSurface, yawStep));
            if (usage > maxSlewUsage)
            {
                maxSlewUsage = usage;
            }

            if (usage >= 0.999)
            {
                slewSaturated++;
            }
        }

        double sumPs = 0.0;
        double finalPs = 0.0;
        int psIntervals = 0;
        for (int index = 1; index < count; index++)
        {
            double dtInterval = samples[index].TimeS - samples[index - 1].TimeS;
            if (!(dtInterval > 0.0))
            {
                continue;
            }

            double dvdt = (samples[index].TrueAirspeedMps - samples[index - 1].TrueAirspeedMps) / dtInterval;
            double dhdt = (samples[index].AltitudeM - samples[index - 1].AltitudeM) / dtInterval;
            double ps = samples[index].TrueAirspeedMps * (dvdt + (GravityMps2 * dhdt));
            sumPs += ps;
            psIntervals++;
            if (index == count - 1)
            {
                finalPs = ps;
            }
        }

        metrics["state_finite"] = finite;
        metrics["aero_flags_none"] = run.Flags == AeroRanges.None ? 1.0 : 0.0;
        metrics["stick_saturation_fraction"] = (double)stickSaturated / count;
        metrics["surface_saturation_fraction"] = (double)anySurfaceSaturated / count;
        metrics["pitch_surface_saturation_fraction"] = (double)pitchSaturated / count;
        metrics["roll_surface_saturation_fraction"] = (double)rollSaturated / count;
        metrics["yaw_surface_saturation_fraction"] = (double)yawSaturated / count;
        metrics["max_slew_usage_fraction"] = maxSlewUsage;
        metrics["slew_saturation_fraction"] = slewIntervals == 0 ? 0.0 : (double)slewSaturated / slewIntervals;
        metrics["load_factor_target_attainment_ratio"] = run.Scenario.TargetLoadFactor is { } targetLoadFactor && targetLoadFactor > 0.0
            ? metrics["load_factor_max"] / targetLoadFactor
            : 1.0;
        metrics["mean_specific_excess_power_mps"] = psIntervals == 0 ? 0.0 : sumPs / psIntervals;
        metrics["final_specific_excess_power_mps"] = finalPs;

        foreach (string key in new List<string>(metrics.Keys))
        {
            metrics[key] = MetricCatalog.Normalize(metrics[key]);
        }

        return metrics;
    }

    private static void AddChannel(
        IDictionary<string, double> metrics,
        string channel,
        double[] times,
        double[] values,
        EvaluationSpec evaluation,
        double duration)
    {
        int count = values.Length;
        double initial = values[0];
        double minimum = values[0];
        double maximum = values[0];
        for (int index = 1; index < count; index++)
        {
            minimum = Math.Min(minimum, values[index]);
            maximum = Math.Max(maximum, values[index]);
        }

        double final = values[^1];
        double peakAbs = Math.Max(Math.Abs(minimum), Math.Abs(maximum));
        double amplitude = Math.Max(Math.Abs(maximum - initial), Math.Abs(minimum - initial));
        double peakToPeak = maximum - minimum;
        double floor = MetricCatalog.FloorOf(channel);

        double lateStart = duration - evaluation.LateWindowS;
        int lateFirst = count - 1;
        while (lateFirst > 0 && times[lateFirst - 1] >= lateStart - 1e-12)
        {
            lateFirst--;
        }

        int lateCount = count - lateFirst;
        double lateMin = values[lateFirst];
        double lateMax = values[lateFirst];
        for (int index = lateFirst + 1; index < count; index++)
        {
            lateMin = Math.Min(lateMin, values[index]);
            lateMax = Math.Max(lateMax, values[index]);
        }

        double latePeakToPeak = lateMax - lateMin;
        double lateAmplitudeRatio = latePeakToPeak / Math.Max(peakToPeak, floor);
        double lateResidual = LateQuadraticResidual(times, values, lateFirst);
        double lateResidualRatio = lateResidual / Math.Max(amplitude, floor);

        double band = Math.Max(evaluation.SettleBandFraction * amplitude, floor);
        int lastOutside = -1;
        for (int index = 0; index < count; index++)
        {
            if (Math.Abs(values[index] - final) > band)
            {
                lastOutside = index;
            }
        }

        double settlingTime = lastOutside < 0 ? 0.0 : times[lastOutside];

        double overshoot = 0.0;
        double direction = Math.Sign(final - initial);
        double change = Math.Abs(final - initial);
        if (direction != 0 && change > 0.1 * amplitude && change > floor)
        {
            double beyond = 0.0;
            foreach (double value in values)
            {
                double excess = direction * (value - final);
                if (excess > beyond)
                {
                    beyond = excess;
                }
            }

            overshoot = beyond / change;
        }

        double onsetTime = 0.0;
        double riseTime = 0.0;
        if (amplitude > floor)
        {
            double t5 = double.NaN;
            double t10 = double.NaN;
            double t90 = double.NaN;
            for (int index = 0; index < count; index++)
            {
                double deviation = Math.Abs(values[index] - initial);
                if (double.IsNaN(t5) && deviation >= 0.05 * amplitude)
                {
                    t5 = times[index];
                }

                if (double.IsNaN(t10) && deviation >= 0.10 * amplitude)
                {
                    t10 = times[index];
                }

                if (double.IsNaN(t90) && deviation >= 0.90 * amplitude)
                {
                    t90 = times[index];
                }
            }

            onsetTime = double.IsNaN(t5) ? duration : t5;
            double startRise = double.IsNaN(t10) ? 0.0 : t10;
            double endRise = double.IsNaN(t90) ? duration : t90;
            riseTime = Math.Max(0.0, endRise - startRise);
        }

        double lateThreshold = Math.Max(1e-9, 0.02 * Math.Max(latePeakToPeak, floor));
        int crossings = 0;
        int lastSign = 0;
        for (int index = lateFirst; index < count; index++)
        {
            double centred = values[index] - final;
            int sign = centred > lateThreshold ? 1 : centred < -lateThreshold ? -1 : 0;
            if (sign != 0 && lastSign != 0 && sign != lastSign)
            {
                crossings++;
            }

            if (sign != 0)
            {
                lastSign = sign;
            }
        }

        metrics[channel + "_initial"] = initial;
        metrics[channel + "_min"] = minimum;
        metrics[channel + "_max"] = maximum;
        metrics[channel + "_peak_abs"] = peakAbs;
        metrics[channel + "_final"] = final;
        metrics[channel + "_final_abs"] = Math.Abs(final);
        metrics[channel + "_amplitude"] = amplitude;
        metrics[channel + "_peak_to_peak"] = peakToPeak;
        metrics[channel + "_late_peak_to_peak"] = latePeakToPeak;
        metrics[channel + "_late_amplitude_ratio"] = lateAmplitudeRatio;
        metrics[channel + "_late_quadratic_residual_ratio"] = lateResidualRatio;
        metrics[channel + "_settling_time_s"] = settlingTime;
        metrics[channel + "_overshoot_ratio"] = overshoot;
        metrics[channel + "_onset_time_s"] = onsetTime;
        metrics[channel + "_rise_time_s"] = riseTime;
        metrics[channel + "_late_zero_crossings"] = crossings;
        _ = lateCount;
    }

    private static double LateQuadraticResidual(double[] times, double[] values, int first)
    {
        int count = values.Length - first;
        if (count < 3)
        {
            return 0.0;
        }

        double mean = 0.0;
        for (int index = first; index < times.Length; index++)
        {
            mean += times[index];
        }

        mean /= count;

        // Least-squares quadratic in centred time, solved with a 3x3 normal equation.
        double s0 = count;
        double s1 = 0.0;
        double s2 = 0.0;
        double s3 = 0.0;
        double s4 = 0.0;
        double y0 = 0.0;
        double y1 = 0.0;
        double y2 = 0.0;
        for (int index = first; index < times.Length; index++)
        {
            double x = times[index] - mean;
            double x2 = x * x;
            double y = values[index];
            s1 += x;
            s2 += x2;
            s3 += x2 * x;
            s4 += x2 * x2;
            y0 += y;
            y1 += x * y;
            y2 += x2 * y;
        }

        double[,] matrix =
        {
            { s0, s1, s2, y0 },
            { s1, s2, s3, y1 },
            { s2, s3, s4, y2 },
        };
        if (!Solve3(matrix, out double a, out double b, out double c))
        {
            return 0.0;
        }

        double worst = 0.0;
        for (int index = first; index < times.Length; index++)
        {
            double x = times[index] - mean;
            double fit = a + (b * x) + (c * x * x);
            worst = Math.Max(worst, Math.Abs(values[index] - fit));
        }

        return worst;
    }

    private static bool Solve3(double[,] matrix, out double a, out double b, out double c)
    {
        for (int column = 0; column < 3; column++)
        {
            int pivot = column;
            for (int row = column + 1; row < 3; row++)
            {
                if (Math.Abs(matrix[row, column]) > Math.Abs(matrix[pivot, column]))
                {
                    pivot = row;
                }
            }

            if (Math.Abs(matrix[pivot, column]) < 1e-15)
            {
                a = b = c = 0.0;
                return false;
            }

            if (pivot != column)
            {
                for (int k = 0; k < 4; k++)
                {
                    (matrix[column, k], matrix[pivot, k]) = (matrix[pivot, k], matrix[column, k]);
                }
            }

            for (int row = column + 1; row < 3; row++)
            {
                double factor = matrix[row, column] / matrix[column, column];
                for (int k = column; k < 4; k++)
                {
                    matrix[row, k] -= factor * matrix[column, k];
                }
            }
        }

        c = matrix[2, 3] / matrix[2, 2];
        b = (matrix[1, 3] - (matrix[1, 2] * c)) / matrix[1, 1];
        a = (matrix[0, 3] - (matrix[0, 1] * b) - (matrix[0, 2] * c)) / matrix[0, 0];
        return double.IsFinite(a) && double.IsFinite(b) && double.IsFinite(c);
    }

    private static double[] Select(IReadOnlyList<FlightSample> samples, Func<FlightSample, double> selector)
    {
        double[] values = new double[samples.Count];
        for (int index = 0; index < samples.Count; index++)
        {
            values[index] = selector(samples[index]);
        }

        return values;
    }

    private static double SlewUsage(double delta, double maximumStep) =>
        maximumStep <= 0.0 ? 0.0 : Math.Min(1.05, Math.Abs(delta) / maximumStep);

    private static double Maximum(double a, double b, double c) => Math.Max(a, Math.Max(b, c));

    private static bool IsFinite(FlightSample sample) =>
        double.IsFinite(sample.TimeS) && double.IsFinite(sample.AltitudeM) && double.IsFinite(sample.TrueAirspeedMps) &&
        double.IsFinite(sample.LoadFactor) && double.IsFinite(sample.PitchRateDps) && double.IsFinite(sample.RollRateDps) &&
        double.IsFinite(sample.YawRateDps) && double.IsFinite(sample.SideslipDeg) && double.IsFinite(sample.AlphaDeg) &&
        double.IsFinite(sample.PitchSurface) && double.IsFinite(sample.RollSurface) && double.IsFinite(sample.YawSurface) &&
        double.IsFinite(sample.InputPitch) && double.IsFinite(sample.InputRoll) && double.IsFinite(sample.InputYaw);

}
