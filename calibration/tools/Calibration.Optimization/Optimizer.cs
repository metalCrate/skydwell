using System;

namespace Calibration.Optimization;

/// <summary>
/// Selects the deterministic bounded minimization strategy used by <see cref="Optimizer.Fit"/>.
/// </summary>
public enum OptimizerMethod
{
    /// <summary>
    /// Compass/coordinate pattern search: a sweep walks the axes in order and immediately accepts
    /// the first strictly improving neighbour of each axis (positive step tried before negative);
    /// the step is halved when a full sweep finds no improvement.
    /// </summary>
    PatternSearch,

    /// <summary>
    /// Bounded Nelder-Mead simplex search (alpha = 1, gamma = 2, rho = 0.5, sigma = 0.5) in which
    /// every reflected, expanded, contracted and shrunk vertex is projected into the unit cube.
    /// </summary>
    NelderMead,

    /// <summary>
    /// Coarse pattern search over roughly 40% of each start's budget, followed by Nelder-Mead
    /// refinement from the best point the pattern search found, using the rest of that budget.
    /// </summary>
    Hybrid,
}

/// <summary>
/// Configuration for one <see cref="Optimizer.Fit"/> call. Invalid values are rejected by
/// <see cref="Optimizer.Fit"/> with an <see cref="ArgumentOutOfRangeException"/>.
/// </summary>
public sealed class OptimizerOptions
{
    /// <summary>Gets the minimization strategy. Defaults to <see cref="OptimizerMethod.Hybrid"/>.</summary>
    public OptimizerMethod Method { get; init; } = OptimizerMethod.Hybrid;

    /// <summary>
    /// Gets the hard total number of objective evaluations shared by all starts. Must be at
    /// least 1. Defaults to 160.
    /// </summary>
    public int MaxEvaluations { get; init; } = 160;

    /// <summary>
    /// Gets the number of extra deterministic starts attempted after the initial start. Must be
    /// non-negative. Defaults to 2.
    /// </summary>
    public int Restarts { get; init; } = 2;

    /// <summary>
    /// Gets the tolerance. Nelder-Mead stops when the loss spread between its best and worst
    /// vertex is at most this value multiplied by the larger of 1 and the absolute best loss;
    /// pattern search stops once its step is smaller than this value. Must be finite and greater
    /// than zero. Defaults to 1.0e-4.
    /// </summary>
    public double Tolerance { get; init; } = 1.0e-4;
}

/// <summary>
/// Immutable outcome of one <see cref="Optimizer.Fit"/> call.
/// </summary>
public sealed class OptimizationResult
{
    /// <summary>
    /// Gets a fresh array holding the best point found, with every component in [0,1].
    /// </summary>
    public double[] BestUnit { get; init; } = Array.Empty<double>();

    /// <summary>
    /// Gets the loss at <see cref="BestUnit"/>. This is <see cref="double.PositiveInfinity"/>
    /// when every evaluation returned a non-finite value.
    /// </summary>
    public double BestLoss { get; init; }

    /// <summary>
    /// Gets the total number of objective calls made. Never exceeds
    /// <see cref="OptimizerOptions.MaxEvaluations"/>.
    /// </summary>
    public int EvaluationsUsed { get; init; }

    /// <summary>
    /// Gets the number of extra restarts (starts after start 0) that were actually begun, from 0
    /// through <see cref="OptimizerOptions.Restarts"/>.
    /// </summary>
    public int RestartsRun { get; init; }

    /// <summary>
    /// Gets the strategy that was run, copied from <see cref="OptimizerOptions.Method"/>.
    /// </summary>
    public OptimizerMethod Method { get; init; }
}

/// <summary>
/// Deterministic, budget-bounded, derivative-free minimization over the unit cube [0,1]^d.
/// The optimizer is self-contained: it has no dependency on SimCore, no randomness source other
/// than its own SplitMix64 restart stream, and no clock or threading.
/// </summary>
public static class Optimizer
{
    // Pattern search starts with this step in unit parameter space and halves it after every
    // sweep that finds no strictly improving neighbour.
    private const double InitialPatternStep = 0.25;

    // Offset of each non-start vertex of the initial Nelder-Mead simplex along one axis.
    private const double SimplexStep = 0.05;

    // Standard Nelder-Mead coefficients: reflection, expansion, contraction and shrink.
    private const double Alpha = 1.0;
    private const double Gamma = 2.0;
    private const double Rho = 0.5;
    private const double Sigma = 0.5;

    // Nelder-Mead also stops once its simplex diameter (largest pairwise vertex distance) is at
    // most 1.0e-12; squared distances avoid the square root and are compared against this floor.
    private const double DiameterSquaredFloor = 1.0e-24;

    // Hybrid split: the coarse pattern-search phase receives the nearest integer to 2/5 (40%) of
    // the start's budget, and Nelder-Mead receives everything that is left of that budget.
    private const int HybridShareNumerator = 2;
    private const int HybridShareDenominator = 5;

    // Scale that maps the top 53 bits of a SplitMix64 draw into [0, 1): 1 / 2^53.
    private const double RestartScale = 1.0 / 9007199254740992.0;

    /// <summary>
    /// Minimizes objective over u in [0,1]^dimensions using bounded pattern search, bounded
    /// Nelder-Mead, or hybrid.
    /// </summary>
    /// <param name="dimensions">Number of unit-cube coordinates; must be at least 1.</param>
    /// <param name="options">Optimizer configuration; must not be null and must hold valid values.</param>
    /// <param name="seed">Seed for the deterministic SplitMix64 streams that derive restart points.</param>
    /// <param name="objective">
    /// Loss function to minimize; must not be null. It is always handed a fresh array whose
    /// components are inside [0,1]. Non-finite results (NaN and both infinities) are treated as
    /// positive infinity.
    /// </param>
    /// <param name="initialUnit">
    /// Optional first start, clamped and copied into the unit cube. NaN components become 0.5,
    /// positive infinity becomes 1.0 and negative infinity becomes 0.0. When null, start 0 is the
    /// centre of the cube (all coordinates 0.5).
    /// </param>
    /// <returns>The best point found, its loss, the evaluation count and the restart count.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="dimensions"/> is less than 1, <paramref name="options"/> is
    /// null or holds an unsupported method, a non-positive MaxEvaluations, a negative Restarts or
    /// a non-finite or non-positive Tolerance, <paramref name="objective"/> is null, or
    /// <paramref name="initialUnit"/> is non-null with a length other than
    /// <paramref name="dimensions"/>.
    /// </exception>
    /// <remarks>
    /// Start 0 is <paramref name="initialUnit"/> (clamped and copied) or the cube centre; restart
    /// r = 1..Restarts is a deterministic SplitMix64 point derived from the seed, r and the
    /// dimension. Every started start receives a fair share of the remaining budget:
    /// perStart = remaining / remainingStarts (integer division), at least 1, so the total never
    /// exceeds <see cref="OptimizerOptions.MaxEvaluations"/>. The overall best is updated only on
    /// a strictly lower loss; ties keep the earlier point. Identical inputs always produce
    /// bit-identical results.
    /// </remarks>
    public static OptimizationResult Fit(
        int dimensions,
        OptimizerOptions options,
        ulong seed,
        Func<double[], double> objective,
        double[]? initialUnit = null)
    {
        if (dimensions < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(dimensions), dimensions, "Dimensions must be at least 1.");
        }
        if (options is null)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Options must not be null.");
        }
        if (objective is null)
        {
            throw new ArgumentOutOfRangeException(nameof(objective), "Objective must not be null.");
        }
        if (options.MaxEvaluations < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.MaxEvaluations, "MaxEvaluations must be at least 1.");
        }
        if (options.Restarts < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.Restarts, "Restarts must be non-negative.");
        }
        if (!double.IsFinite(options.Tolerance) || options.Tolerance <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.Tolerance, "Tolerance must be finite and greater than zero.");
        }
        if (!Enum.IsDefined(options.Method))
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.Method, "Method is not a supported OptimizerMethod.");
        }

        var evaluator = new ObjectiveEvaluator(objective, dimensions);
        double[] start0 = CreateInitialStart(dimensions, initialUnit);

        // No more than MaxEvaluations starts can ever begin, because every started start performs
        // at least one evaluation. Capping the planned count here also keeps Restarts + 1 from
        // overflowing when a caller passes a very large Restarts value with a small budget.
        int plannedStarts = options.Restarts < options.MaxEvaluations
            ? options.Restarts + 1
            : options.MaxEvaluations;

        double[] bestUnit = Array.Empty<double>();
        double bestLoss = double.PositiveInfinity;
        bool hasBest = false;
        int restartsRun = 0;
        int remainingStarts = plannedStarts;
        int startIndex = 0;

        while (remainingStarts > 0)
        {
            int remainingBudget = options.MaxEvaluations - evaluator.EvaluationsUsed;
            if (remainingBudget <= 0)
            {
                // Budget exhausted: no further start (and therefore no further restart) is begun.
                break;
            }

            // Fair share of the budget still available, spread over the starts not yet begun.
            // remainingBudget is at least 1, so the clamped share never exceeds it.
            int perStart = remainingBudget / remainingStarts;
            if (perStart < 1)
            {
                perStart = 1;
            }

            double[] start = startIndex == 0
                ? start0
                : DeriveRestartPoint(seed, startIndex, dimensions);

            // Absolute evaluation count at which this start must stop.
            int startLimit = evaluator.EvaluationsUsed + perStart;
            StartOutcome outcome = RunStart(evaluator, options.Method, start, startLimit, options.Tolerance);

            // Strictly lower loss wins; ties keep the earlier (already recorded) point.
            if (!hasBest || outcome.Loss < bestLoss)
            {
                bestLoss = outcome.Loss;
                bestUnit = outcome.Unit;
                hasBest = true;
            }

            if (startIndex > 0)
            {
                restartsRun++;
            }
            startIndex++;
            remainingStarts--;
        }

        return new OptimizationResult
        {
            BestUnit = bestUnit,
            BestLoss = bestLoss,
            EvaluationsUsed = evaluator.EvaluationsUsed,
            RestartsRun = restartsRun,
            Method = options.Method,
        };
    }

    /// <summary>
    /// Builds start 0: the cube centre when no initial point is supplied, otherwise a clamped copy
    /// of the supplied point. A non-finite component is sanitized by <see cref="Clamp01"/>.
    /// </summary>
    private static double[] CreateInitialStart(int dimensions, double[]? initialUnit)
    {
        double[] start = new double[dimensions];
        if (initialUnit is null)
        {
            for (int i = 0; i < dimensions; i++)
            {
                start[i] = 0.5;
            }
            return start;
        }
        if (initialUnit.Length != dimensions)
        {
            throw new ArgumentOutOfRangeException(nameof(initialUnit), initialUnit.Length, "initialUnit must contain exactly one component per dimension.");
        }
        for (int i = 0; i < dimensions; i++)
        {
            start[i] = Clamp01(initialUnit[i]);
        }
        return start;
    }

    /// <summary>
    /// Derives the deterministic start for a 1-based restart index. The caller seed is mixed with
    /// both the restart index and the dimension, so every restart of every problem size walks its
    /// own SplitMix64 stream. The top 53 bits of each draw are scaled to [0,1), which is exactly
    /// representable in a double and can never round up to 1.0.
    /// </summary>
    private static double[] DeriveRestartPoint(ulong seed, int restartIndex, int dimensions)
    {
        // The golden-ratio constant is the SplitMix64 increment; the second constant is another
        // odd 64-bit Weyl constant, used to fold the dimension into the stream selector.
        ulong mixedSeed = seed
            ^ unchecked(0x9E3779B97F4A7C15UL * (ulong)restartIndex)
            ^ unchecked(0xD1B54A32D192ED03UL * (ulong)dimensions);
        var rng = new SplitMix64(mixedSeed);
        double[] point = new double[dimensions];
        for (int i = 0; i < dimensions; i++)
        {
            point[i] = (rng.Next() >> 11) * RestartScale;
        }
        return point;
    }

    /// <summary>Runs one start with the selected method and returns the best point it evaluated.</summary>
    private static StartOutcome RunStart(
        ObjectiveEvaluator evaluator,
        OptimizerMethod method,
        double[] start,
        int budgetLimit,
        double tolerance)
    {
        return method switch
        {
            OptimizerMethod.PatternSearch => RunPatternSearch(evaluator, start, budgetLimit, tolerance),
            OptimizerMethod.NelderMead => RunNelderMead(evaluator, start, budgetLimit, tolerance),
            OptimizerMethod.Hybrid => RunHybrid(evaluator, start, budgetLimit, tolerance),
            _ => throw new ArgumentOutOfRangeException(nameof(method), method, "Unsupported optimizer method."),
        };
    }

    /// <summary>
    /// Compass search from <paramref name="start"/> with initial step 0.25. A sweep visits the
    /// axes in order; for each axis it probes the clamped +step neighbour first and, only when that
    /// does not improve, the clamped -step neighbour, skipping positions that collapse onto the
    /// current point. The first neighbour whose loss is strictly lower than the current loss is
    /// accepted immediately and the sweep continues with the next axis from the new point (ties
    /// never move). If at least one move improved during the sweep the step is kept and another
    /// sweep starts; if the whole sweep found no strictly improving move the step is halved and
    /// the sweep repeats from the unchanged current point. The search stops when the step falls
    /// below <paramref name="tolerance"/> or when this start's budget is exhausted.
    /// </summary>
    private static StartOutcome RunPatternSearch(
        ObjectiveEvaluator evaluator,
        double[] start,
        int budgetLimit,
        double tolerance)
    {
        int dimensions = start.Length;
        double[] current = (double[])start.Clone();
        double currentLoss = evaluator.Evaluate(current, budgetLimit);
        double[] candidate = new double[dimensions];
        double step = InitialPatternStep;

        while (step >= tolerance && evaluator.HasBudget(budgetLimit))
        {
            bool sweepImproved = false;

            for (int axis = 0; axis < dimensions; axis++)
            {
                for (int direction = 0; direction < 2; direction++)
                {
                    if (!evaluator.HasBudget(budgetLimit))
                    {
                        break;
                    }
                    double offset = direction == 0 ? step : -step;
                    double moved = Clamp01(current[axis] + offset);
                    if (moved == current[axis])
                    {
                        // Clamping, or floating-point rounding of a tiny step, put this neighbour
                        // on the current point itself; it is not a candidate.
                        continue;
                    }
                    Array.Copy(current, candidate, dimensions);
                    candidate[axis] = moved;
                    double loss = evaluator.Evaluate(candidate, budgetLimit);
                    if (loss < currentLoss)
                    {
                        // First strictly improving neighbour of this axis: accept it and move on
                        // to the next axis. The earlier point is left behind, so ties cannot move.
                        Array.Copy(candidate, current, dimensions);
                        currentLoss = loss;
                        sweepImproved = true;
                        break;
                    }
                }
                if (!evaluator.HasBudget(budgetLimit))
                {
                    break;
                }
            }

            if (!sweepImproved)
            {
                // A complete sweep without a strictly improving move halves the step.
                step *= 0.5;
            }
        }

        // current is a private working array that is never touched again, so it can be handed over.
        return new StartOutcome(current, currentLoss);
    }

    /// <summary>
    /// Coarse-to-fine strategy for one start. The coarse pattern-search phase receives the nearest
    /// integer to 40% of the start's budget (at least one evaluation); Nelder-Mead then starts
    /// from the pattern search's best point and may use everything still left of the start's
    /// budget. The better of the two phases is returned; on a tie the earlier (coarse) point wins.
    /// </summary>
    private static StartOutcome RunHybrid(
        ObjectiveEvaluator evaluator,
        double[] start,
        int budgetLimit,
        double tolerance)
    {
        int startSlice = budgetLimit - evaluator.EvaluationsUsed;

        // Nearest integer to 40% of the slice: (2 * slice + 2) / 5. The clamping keeps at least one
        // evaluation for the coarse phase and never allocates more than the slice, so even a
        // one-evaluation slice is spent completely.
        int patternShare = (int)(((long)startSlice * HybridShareNumerator + (HybridShareDenominator / 2)) / HybridShareDenominator);
        if (patternShare < 1)
        {
            patternShare = 1;
        }
        if (patternShare > startSlice)
        {
            patternShare = startSlice;
        }
        int patternLimit = evaluator.EvaluationsUsed + patternShare;

        StartOutcome coarse = RunPatternSearch(evaluator, start, patternLimit, tolerance);
        if (!evaluator.HasBudget(budgetLimit))
        {
            // The coarse phase consumed the whole slice (tiny budget), so there is nothing to refine.
            return coarse;
        }

        // Nelder-Mead starts from the coarse optimum and uses the rest of this start's budget,
        // which is at least the remaining ~60% whenever pattern search used its full share.
        StartOutcome refined = RunNelderMead(evaluator, coarse.Unit, budgetLimit, tolerance);

        // Strict improvement only: on a tie the earlier (coarse) point is kept.
        return refined.Loss < coarse.Loss ? refined : coarse;
    }

    /// <summary>
    /// Bounded Nelder-Mead from <paramref name="start"/> with alpha = 1, gamma = 2, rho = 0.5 and
    /// sigma = 0.5. The initial simplex has d + 1 vertices: the start plus, for each axis i, the
    /// point with coordinate i moved by +0.05 (or by -0.05 when +0.05 would exceed 1.0). Every
    /// trial point is projected into the unit cube before it is evaluated. The phase ends when its
    /// budget is exhausted, when the loss spread between the worst and best vertex is finite and at
    /// most tolerance times the larger of 1 and the absolute best vertex loss, or when the simplex
    /// diameter is at most 1.0e-12. Whenever the
    /// budget runs out mid-iteration, the best point evaluated so far is returned, so a start
    /// whose budget is too small for a complete simplex still degrades gracefully.
    /// </summary>
    private static StartOutcome RunNelderMead(
        ObjectiveEvaluator evaluator,
        double[] start,
        int budgetLimit,
        double tolerance)
    {
        int dimensions = start.Length;
        int vertexCount = dimensions + 1;
        double[][] simplex = new double[vertexCount][];
        double[] losses = new double[vertexCount];

        // Vertex 0 is the start itself and always costs one evaluation.
        double[] initial = (double[])start.Clone();
        double initialLoss = evaluator.Evaluate(initial, budgetLimit);
        simplex[0] = initial;
        losses[0] = initialLoss;
        var best = new BestTracker(initial, initialLoss);

        // Vertex i + 1 moves coordinate i by +0.05, or by -0.05 when +0.05 would leave the cube;
        // the result is projected, so every vertex starts inside [0,1]^d.
        for (int axis = 0; axis < dimensions; axis++)
        {
            if (!evaluator.HasBudget(budgetLimit))
            {
                // Too little budget for a complete simplex: no iteration is possible, so return
                // the best of the vertices that were evaluated.
                return best.ToOutcome();
            }
            double[] vertex = (double[])start.Clone();
            double moved = start[axis] + SimplexStep;
            if (moved > 1.0)
            {
                moved = start[axis] - SimplexStep;
            }
            vertex[axis] = Clamp01(moved);
            double vertexLoss = evaluator.Evaluate(vertex, budgetLimit);
            simplex[axis + 1] = vertex;
            losses[axis + 1] = vertexLoss;
            best.Consider(vertex, vertexLoss);
        }

        // Every iteration evaluates at least the reflection point before it can loop again, so the
        // evaluation budget itself bounds the number of iterations; the loop cannot spin.
        while (evaluator.HasBudget(budgetLimit))
        {
            // Order the vertices by loss, lowest first. The stable insertion sort keeps equal-loss
            // vertices in their earlier order, so the earliest tied best vertex stays at index 0.
            SortByLoss(simplex, losses);
            double bestVertexLoss = losses[0];
            double worstVertexLoss = losses[dimensions];

            // Convergence test 1: loss spread relative to the best loss. Skipped while either
            // extreme is +infinity, because +infinity minus +infinity would be NaN.
            if (double.IsFinite(bestVertexLoss)
                && double.IsFinite(worstVertexLoss)
                && worstVertexLoss - bestVertexLoss <= tolerance * Math.Max(1.0, Math.Abs(bestVertexLoss)))
            {
                break;
            }

            // Convergence test 2: the simplex has collapsed to a single (tiny) neighbourhood.
            if (SimplexDiameterSquared(simplex) <= DiameterSquaredFloor)
            {
                break;
            }

            // Centroid of the best d vertices; the worst vertex at index d is left out.
            double[] centroid = ComputeCentroid(simplex, dimensions);
            double[] worst = simplex[dimensions];

            // Reflection: x_r = centroid + alpha * (centroid - x_worst), projected into the cube.
            double[] reflected = CreateTrial(centroid, worst, Alpha);
            double reflectedLoss = evaluator.Evaluate(reflected, budgetLimit);
            best.Consider(reflected, reflectedLoss);
            if (!evaluator.HasBudget(budgetLimit))
            {
                break;
            }

            if (reflectedLoss < bestVertexLoss)
            {
                // Expansion: the reflection beats every vertex, so try a longer step.
                double[] expanded = CreateTrial(centroid, worst, Gamma);
                double expandedLoss = evaluator.Evaluate(expanded, budgetLimit);
                best.Consider(expanded, expandedLoss);
                if (expandedLoss < reflectedLoss)
                {
                    simplex[dimensions] = expanded;
                    losses[dimensions] = expandedLoss;
                }
                else
                {
                    simplex[dimensions] = reflected;
                    losses[dimensions] = reflectedLoss;
                }
            }
            else if (reflectedLoss < losses[dimensions - 1])
            {
                // The reflection is strictly better than the second-worst vertex (but not the
                // best): replace the worst vertex with it.
                simplex[dimensions] = reflected;
                losses[dimensions] = reflectedLoss;
            }
            else if (reflectedLoss < worstVertexLoss)
            {
                // Outside contraction: the reflection improved on the worst vertex but is not
                // good enough to be accepted directly.
                double[] contracted = CreateTrial(centroid, worst, Rho);
                double contractedLoss = evaluator.Evaluate(contracted, budgetLimit);
                best.Consider(contracted, contractedLoss);
                if (contractedLoss <= reflectedLoss)
                {
                    simplex[dimensions] = contracted;
                    losses[dimensions] = contractedLoss;
                }
                else
                {
                    ShrinkSimplex(evaluator, simplex, losses, budgetLimit, best);
                }
            }
            else
            {
                // Inside contraction: even the reflection is no better than the worst vertex.
                double[] contracted = CreateTrial(centroid, worst, -Rho);
                double contractedLoss = evaluator.Evaluate(contracted, budgetLimit);
                best.Consider(contracted, contractedLoss);
                if (contractedLoss < worstVertexLoss)
                {
                    simplex[dimensions] = contracted;
                    losses[dimensions] = contractedLoss;
                }
                else
                {
                    ShrinkSimplex(evaluator, simplex, losses, budgetLimit, best);
                }
            }
        }

        return best.ToOutcome();
    }

    /// <summary>
    /// Shrinks every vertex except the best one halfway toward it (sigma = 0.5), projecting each
    /// new vertex into the unit cube. Stops early when the budget runs out part-way through.
    /// </summary>
    private static void ShrinkSimplex(
        ObjectiveEvaluator evaluator,
        double[][] simplex,
        double[] losses,
        int budgetLimit,
        BestTracker best)
    {
        int dimensions = simplex[0].Length;
        double[] bestVertex = simplex[0];
        for (int vertexIndex = 1; vertexIndex < simplex.Length; vertexIndex++)
        {
            if (!evaluator.HasBudget(budgetLimit))
            {
                return;
            }
            double[] vertex = simplex[vertexIndex];
            double[] shrunk = new double[dimensions];
            for (int axis = 0; axis < dimensions; axis++)
            {
                shrunk[axis] = Clamp01(bestVertex[axis] + Sigma * (vertex[axis] - bestVertex[axis]));
            }
            double shrunkLoss = evaluator.Evaluate(shrunk, budgetLimit);
            simplex[vertexIndex] = shrunk;
            losses[vertexIndex] = shrunkLoss;
            best.Consider(shrunk, shrunkLoss);
        }
    }

    /// <summary>
    /// Builds the projected trial point centroid + factor * (centroid - worst). A positive factor
    /// is used for reflection (alpha), expansion (gamma) and outside contraction (rho); a negative
    /// factor -rho is the inside contraction toward the centroid.
    /// </summary>
    private static double[] CreateTrial(double[] centroid, double[] worst, double factor)
    {
        int dimensions = centroid.Length;
        double[] trial = new double[dimensions];
        for (int axis = 0; axis < dimensions; axis++)
        {
            trial[axis] = Clamp01(centroid[axis] + factor * (centroid[axis] - worst[axis]));
        }
        return trial;
    }

    /// <summary>Returns the centroid of the best d vertices, simplex[0] through simplex[d - 1].</summary>
    private static double[] ComputeCentroid(double[][] simplex, int dimensions)
    {
        double[] centroid = new double[dimensions];
        for (int axis = 0; axis < dimensions; axis++)
        {
            double sum = 0.0;
            for (int vertexIndex = 0; vertexIndex < dimensions; vertexIndex++)
            {
                sum += simplex[vertexIndex][axis];
            }
            centroid[axis] = sum / dimensions;
        }
        return centroid;
    }

    /// <summary>
    /// Returns the squared diameter of the simplex: the largest squared Euclidean distance between
    /// any two of its vertices. Comparing this value against 1.0e-24 is equivalent to testing
    /// whether the diameter is at most 1.0e-12.
    /// </summary>
    private static double SimplexDiameterSquared(double[][] simplex)
    {
        int vertexCount = simplex.Length;
        int dimensions = simplex[0].Length;
        double maximumSquared = 0.0;
        for (int i = 0; i < vertexCount; i++)
        {
            double[] first = simplex[i];
            for (int j = i + 1; j < vertexCount; j++)
            {
                double[] second = simplex[j];
                double squared = 0.0;
                for (int axis = 0; axis < dimensions; axis++)
                {
                    double difference = first[axis] - second[axis];
                    squared += difference * difference;
                }
                if (squared > maximumSquared)
                {
                    maximumSquared = squared;
                }
            }
        }
        return maximumSquared;
    }

    /// <summary>
    /// Stable insertion sort of the simplex vertices by ascending loss. Strict comparisons move a
    /// vertex only past a strictly worse one, so equal-loss vertices keep their previous order and
    /// the earliest of the tied best vertices remains at index 0.
    /// </summary>
    private static void SortByLoss(double[][] simplex, double[] losses)
    {
        for (int i = 1; i < losses.Length; i++)
        {
            double[] point = simplex[i];
            double loss = losses[i];
            int j = i - 1;
            while (j >= 0 && loss < losses[j])
            {
                simplex[j + 1] = simplex[j];
                losses[j + 1] = losses[j];
                j--;
            }
            simplex[j + 1] = point;
            losses[j + 1] = loss;
        }
    }

    /// <summary>
    /// Projects a coordinate into [0,1]. Non-finite inputs are sanitized deterministically: NaN
    /// maps to the neutral centre 0.5, +Infinity to 1.0 and -Infinity to 0.0. As a result no
    /// candidate handed to the objective ever contains NaN or lies outside the unit interval.
    /// </summary>
    private static double Clamp01(double value)
    {
        if (double.IsNaN(value))
        {
            return 0.5;
        }
        if (value <= 0.0)
        {
            return 0.0;
        }
        if (value >= 1.0)
        {
            return 1.0;
        }
        return value;
    }

    /// <summary>
    /// Best evaluated point and loss during one bounded phase. Ties keep the earlier point
    /// because only a strictly lower loss replaces the current best.
    /// </summary>
    private sealed class BestTracker
    {
        public BestTracker(double[] point, double loss)
        {
            Point = point;
            Loss = loss;
        }

        public double[] Point { get; private set; }

        public double Loss { get; private set; }

        public void Consider(double[] point, double loss)
        {
            if (loss < Loss)
            {
                Loss = loss;
                Point = point;
            }
        }

        public StartOutcome ToOutcome()
        {
            // Always hand back a fresh array so a result never aliases a working buffer.
            return new StartOutcome((double[])Point.Clone(), Loss);
        }
    }

    /// <summary>Best point and loss found during one start, with a fresh unit-point array.</summary>
    private sealed class StartOutcome
    {
        public StartOutcome(double[] unit, double loss)
        {
            Unit = unit;
            Loss = loss;
        }

        public double[] Unit { get; }

        public double Loss { get; }
    }

    /// <summary>
    /// The single gate for every objective call. It copies the candidate while projecting each
    /// component into [0,1], increments the evaluation count, refuses to run past the supplied
    /// per-start limit, and maps every non-finite result (NaN, +Infinity and -Infinity) to
    /// positive infinity so the search only ever compares finite losses or +Infinity.
    /// </summary>
    private sealed class ObjectiveEvaluator
    {
        private readonly Func<double[], double> _objective;
        private readonly int _dimensions;
        private int _evaluationsUsed;

        public ObjectiveEvaluator(Func<double[], double> objective, int dimensions)
        {
            _objective = objective;
            _dimensions = dimensions;
        }

        public int EvaluationsUsed => _evaluationsUsed;

        public bool HasBudget(int limit)
        {
            return _evaluationsUsed < limit;
        }

        public double Evaluate(double[] candidate, int limit)
        {
            if (_evaluationsUsed >= limit)
            {
                // Internal invariant: every caller checks HasBudget first, so this guards against
                // an optimizer bug ever turning into an over-budget objective call.
                throw new InvalidOperationException("The optimizer attempted to exceed its evaluation budget.");
            }

            // Hand the objective its own array so it can never observe or mutate optimizer state,
            // and so it can safely retain the points it is given. Clamp01 guarantees [0,1] and
            // removes NaN as well as both infinities.
            double[] point = new double[_dimensions];
            for (int i = 0; i < _dimensions; i++)
            {
                point[i] = Clamp01(candidate[i]);
            }
            _evaluationsUsed++;

            double value = _objective(point);
            return double.IsFinite(value) ? value : double.PositiveInfinity;
        }
    }

    /// <summary>
    /// Minimal SplitMix64 generator (Steele, Lea and Flood) used only to derive restart points.
    /// It is self-contained so the optimizer has no dependency on SimCore's random utilities.
    /// </summary>
    private sealed class SplitMix64
    {
        private ulong _state;

        public SplitMix64(ulong seed)
        {
            _state = seed;
        }

        public ulong Next()
        {
            unchecked
            {
                _state += 0x9E3779B97F4A7C15UL;
                ulong z = _state;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }
    }
}
