using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Pure, deterministic, zero-allocation blind multi-ship triangulation kernel.
/// <para>
/// The solver consumes only physical strobe observables (ship position/velocity, measured
/// world-ENU azimuth/elevation and their sigmas, sensor-domain signature, timestamps and an
/// optional observable angular rate). It never reads an <c>EntityHandle</c>, faction or
/// ground-truth target identity: strobes are correlated strictly by geometry and by
/// domain/band/frequency/PRI signature compatibility.
/// </para>
/// <para>
/// Three passes are executed over the supplied strobe span:
/// <list type="number">
/// <item>Pass 1 (pairwise candidates): for every pair of strobes from different ships with
/// compatible signature, solve the two-ray skew-line CPA system and keep only solutions that
/// satisfy crossing angle 5..175 deg, positive ranges, GDOP sigma_pos &lt;= 0.25*min(R_A,R_B)
/// and epipolar skew chi2_perp &lt;= 6.63.</item>
/// <item>Pass 2 (&gt;=3 distinct ships): a candidate is kept only when at least one third
/// ship's compatible strobe passes the angular Mahalanobis gate chi2 &lt;= 9.21. Kept
/// candidates are emitted as <see cref="TrackConfidence.Nominal"/> and physically identical
/// consensus solutions produced by different ship pairs are merged deterministically.</item>
/// <item>Pass 3 (exactly 2 distinct ships, ambiguous grid): if no strobe index appears in
/// more than one geometric candidate the one-to-one assignment is emitted as Nominal.
/// Otherwise observable angular rates are used to solve a candidate-implied target
/// velocity. Candidates implying |v| &gt; 1200 m/s are rejected. If the remaining
/// velocity-consistent ("plausible") candidates form a non-empty one-to-one assignment, only
/// those are emitted (Nominal). Otherwise every candidate that was not rejected for speed is
/// emitted as <see cref="TrackConfidence.TentativeGhostAmbiguous"/>.</item>
/// </list>
/// </para>
/// </summary>
public static class TriangulationKernel
{
    /// <summary>Maximum number of strobes accepted by <see cref="TriangulateStrobes"/>.</summary>
    public const int MaxStrobes = 256;

    /// <summary>Minimum accepted crossing angle between the two LOS rays (5 degrees).</summary>
    public const double MinCrossingAngleRad = 5.0 * Math.PI / 180.0;

    /// <summary>Maximum accepted crossing angle between the two LOS rays (175 degrees).</summary>
    public const double MaxCrossingAngleRad = 175.0 * Math.PI / 180.0;

    /// <summary>Epipolar skew gate chi2_perp &lt;= chi2(1, 0.99) = 6.63.</summary>
    public const double MaxChi2Perp = 6.63;

    /// <summary>Position GDOP gate: sigma_pos &lt;= 0.25 * min(R_A, R_B).</summary>
    public const double MaxSigmaPosFraction = 0.25;

    /// <summary>Third-ship consensus gate chi2 &lt;= chi2(2, 0.99) = 9.21.</summary>
    public const double MaxConsensusChi2 = 9.21;

    /// <summary>Physical target-speed sanity bound (m/s). Candidates requiring more are rejected.</summary>
    public const double MaxSpeedMps = 1200.0;

    /// <summary>1-sigma velocity uncertainty (m/s) embedded in a triangulated Cartesian covariance.</summary>
    public const double VelocitySigmaMps = 150.0;

    /// <summary>1-sigma acceleration uncertainty (m/s^2) embedded in a triangulated Cartesian covariance.</summary>
    public const double AccelerationSigmaMps2 = 25.0;

    /// <summary>Floor of the angular-rate velocity-consistency residual allowance (m/s).</summary>
    public const double RateResidualFloorMps = 25.0;

    /// <summary>Speed-proportional part of the velocity-consistency residual allowance.</summary>
    public const double RateResidualSpeedFraction = 0.08;

    /// <summary>Floor of the consensus dedupe radius (m).</summary>
    public const double ConsensusMergeFloorM = 50.0;

    /// <summary>Consensus dedupe radius multiplier applied to the larger position sigma.</summary>
    public const double ConsensusMergeSigmaFactor = 4.0;

    private const double HalfPi = Math.PI / 2.0;
    private const double TwoPi = 2.0 * Math.PI;
    private const double MaxAngularSigmaRad = 1e6;
    private const double ElevationRangeToleranceRad = 1e-9;
    private const int MaxCandidatePairs = MaxStrobes * (MaxStrobes - 1) / 2;
    private const double RwrFrequencySigmaFloorFraction = 1e-6;
    private const double RwrPriRelativeTolerance = 0.05;
    private const double RwrPriAbsoluteTolerance = 1e-15;
    private const double SingularPivotTolerance = 1e-12;

    /// <summary>
    /// Counts distinct <see cref="BearingStrobeObservation.ShipId"/> values. Ship ids are
    /// network participant slots and carry no target identity.
    /// </summary>
    public static int CountDistinctShips(ReadOnlySpan<BearingStrobeObservation> strobes)
    {
        int count = 0;
        for (int i = 0; i < strobes.Length; i++)
        {
            uint shipId = strobes[i].ShipId;
            bool alreadySeen = false;
            for (int j = 0; j < i; j++)
            {
                if (strobes[j].ShipId == shipId)
                {
                    alreadySeen = true;
                    break;
                }
            }

            if (!alreadySeen)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Returns the exact worst-case candidate count for the supplied strobes: the number of
    /// unordered strobe pairs whose <see cref="BearingStrobeObservation.ShipId"/> values
    /// differ. For two ships this is nA*nB &lt;= floor(n^2/4); with three or more ships it can
    /// exceed floor(n^2/4) (for example three ships with two strobes each yield 12 pairs), so
    /// callers sizing a candidate buffer should use this value rather than floor(n^2/4).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">More than <see cref="MaxStrobes"/> strobes were supplied.</exception>
    public static int MaxCandidateCount(ReadOnlySpan<BearingStrobeObservation> strobes)
    {
        if (strobes.Length > MaxStrobes)
        {
            throw new ArgumentOutOfRangeException(nameof(strobes), strobes.Length, "At most MaxStrobes bearing strobes are supported.");
        }

        int pairs = 0;
        for (int i = 0; i < strobes.Length; i++)
        {
            uint shipId = strobes[i].ShipId;
            for (int j = i + 1; j < strobes.Length; j++)
            {
                if (strobes[j].ShipId != shipId)
                {
                    pairs++;
                }
            }
        }

        return pairs;
    }

    /// <summary>
    /// Returns true when two strobe observables can originate from the same physical emitter
    /// class, purely from domain and signature fields:
    /// <list type="bullet">
    /// <item>Both strobes must share the same supported sensor domain.</item>
    /// <item>RWR: both must carry positive centre frequency and PRI; frequency must agree
    /// within 3 combined sigmas using a 1e-6 relative per-strobe sigma floor, and PRI must
    /// agree within 5% relative.</item>
    /// <item>Radar/IRST/MAWS/Datalink: band masks must overlap, or both must be zero
    /// (wildcard for non-RWR domains only).</item>
    /// </list>
    /// </summary>
    public static bool IsSignatureCompatible(in BearingStrobeObservation a, in BearingStrobeObservation b)
    {
        if (!IsFiniteSignature(a) || !IsFiniteSignature(b))
        {
            return false;
        }

        return IsSignatureCompatibleCore(
            a.Domain,
            a.BandMask,
            a.FrequencyHz,
            a.FrequencySigmaHz,
            a.PriS,
            b.Domain,
            b.BandMask,
            b.FrequencyHz,
            b.FrequencySigmaHz,
            b.PriS);
    }

    /// <summary>
    /// Blind three-pass multi-ship triangulation over <paramref name="strobes"/>.
    /// Pure, deterministic and zero-heap-allocation.
    /// </summary>
    /// <param name="strobes">Strobe observables (at most <see cref="MaxStrobes"/>).</param>
    /// <param name="candidates">
    /// Destination buffer. It must hold at least <see cref="MaxCandidateCount"/> entries for the
    /// supplied strobes (the worst case across distinct-ship pairs); otherwise the call throws
    /// instead of truncating.
    /// </param>
    /// <returns>Number of candidates written to the front of <paramref name="candidates"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// More than <see cref="MaxStrobes"/> strobes were supplied, or a strobe contains non-finite
    /// or physically invalid values.
    /// </exception>
    /// <exception cref="ArgumentException">The candidate buffer is smaller than the worst-case pair count.</exception>
    public static int TriangulateStrobes(ReadOnlySpan<BearingStrobeObservation> strobes, Span<TriangulationCandidate> candidates)
    {
        if (strobes.Length > MaxStrobes)
        {
            throw new ArgumentOutOfRangeException(nameof(strobes), strobes.Length, "At most MaxStrobes bearing strobes are supported.");
        }

        for (int i = 0; i < strobes.Length; i++)
        {
            if (!IsValidStrobe(in strobes[i]))
            {
                throw new ArgumentOutOfRangeException(nameof(strobes), i, "Strobe observations must be finite and physically valid.");
            }
        }

        int distinctShips = CountDistinctShips(strobes);
        if (distinctShips < 2)
        {
            return 0;
        }

        int worstCaseCandidates = MaxCandidateCount(strobes);
        if (candidates.Length < worstCaseCandidates)
        {
            throw new ArgumentException("candidate buffer too small", nameof(candidates));
        }

        // Per-strobe LOS geometry. Azimuth is CCW from +X in world ENU; elevation is positive up.
        Span<double> ux = stackalloc double[MaxStrobes];
        Span<double> uy = stackalloc double[MaxStrobes];
        Span<double> uz = stackalloc double[MaxStrobes];
        Span<double> sinPsi = stackalloc double[MaxStrobes];
        Span<double> cosPsi = stackalloc double[MaxStrobes];
        Span<double> sinTheta = stackalloc double[MaxStrobes];
        Span<double> cosTheta = stackalloc double[MaxStrobes];
        Span<byte> hasEl = stackalloc byte[MaxStrobes];
        for (int i = 0; i < strobes.Length; i++)
        {
            ref readonly BearingStrobeObservation obs = ref strobes[i];
            bool elevationMeasured = (obs.Mask & MeasurementMask.Elevation) != 0;
            double az = obs.AzRad;
            double el = elevationMeasured ? obs.ElRad : 0.0;
            double sp = Math.Sin(az);
            double cp = Math.Cos(az);
            double st = Math.Sin(el);
            double ct = Math.Cos(el);
            hasEl[i] = elevationMeasured ? (byte)1 : (byte)0;
            sinPsi[i] = sp;
            cosPsi[i] = cp;
            sinTheta[i] = st;
            cosTheta[i] = ct;
            ux[i] = ct * cp;
            uy[i] = ct * sp;
            uz[i] = st;
        }

        // Reusable zero-heap work buffers (all stackallocations happen here, never inside loops).
        Span<double> info = stackalloc double[9];
        Span<double> ppp = stackalloc double[9];
        Span<byte> flags = stackalloc byte[MaxCandidatePairs];
        Span<uint> confirmedIds = stackalloc uint[MaxStrobes];
        Span<int> useCount = stackalloc int[MaxStrobes];
        Span<double> rows = stackalloc double[12];
        Span<double> rhs = stackalloc double[4];
        Span<double> normal = stackalloc double[9];
        Span<double> normalRhs = stackalloc double[3];
        Span<double> solve = stackalloc double[12];

        // ---------------------------------------------------------------------------------
        // Pass 1 - pairwise candidate generation.
        // ---------------------------------------------------------------------------------
        int candidateCount = 0;
        for (int i = 0; i < strobes.Length; i++)
        {
            ref readonly BearingStrobeObservation a = ref strobes[i];
            for (int j = i + 1; j < strobes.Length; j++)
            {
                ref readonly BearingStrobeObservation b = ref strobes[j];
                if (a.ShipId == b.ShipId)
                {
                    continue;
                }

                if (!IsSignatureCompatible(in a, in b))
                {
                    continue;
                }

                double ax = ux[i];
                double ay = uy[i];
                double az = uz[i];
                double bx = ux[j];
                double by = uy[j];
                double bz = uz[j];

                double dx = b.ShipPosM.X - a.ShipPosM.X;
                double dy = b.ShipPosM.Y - a.ShipPosM.Y;
                double dz = b.ShipPosM.Z - a.ShipPosM.Z;

                // c = uA . uB, sinCross = |uA x uB|; atan2 form is stable for small angles.
                double c = (ax * bx) + (ay * by) + (az * bz);
                double crossX = (ay * bz) - (az * by);
                double crossY = (az * bx) - (ax * bz);
                double crossZ = (ax * by) - (ay * bx);
                double sinCrossSq = (crossX * crossX) + (crossY * crossY) + (crossZ * crossZ);
                double sinCross = Math.Sqrt(sinCrossSq);
                if (!(sinCross > 1e-12) || !double.IsFinite(sinCross))
                {
                    continue;
                }

                double crossing = Math.Atan2(sinCross, c);
                if (crossing < MinCrossingAngleRad || crossing > MaxCrossingAngleRad)
                {
                    continue;
                }

                // 2x2 skew-line CPA system:
                //   [ 1  -c ] [RA]   [ d.uA ]
                //   [ c  -1 ] [RB] = [ d.uB ]
                double s2 = sinCrossSq;
                double dDotA = (dx * ax) + (dy * ay) + (dz * az);
                double dDotB = (dx * bx) + (dy * by) + (dz * bz);
                double ra = (dDotA - (c * dDotB)) / s2;
                double rb = ((c * dDotA) - dDotB) / s2;
                if (!(ra > 0.0) || !(rb > 0.0) || !double.IsFinite(ra) || !double.IsFinite(rb))
                {
                    continue;
                }

                double pax = a.ShipPosM.X + (ra * ax);
                double pay = a.ShipPosM.Y + (ra * ay);
                double paz = a.ShipPosM.Z + (ra * az);
                double pbx = b.ShipPosM.X + (rb * bx);
                double pby = b.ShipPosM.Y + (rb * by);
                double pbz = b.ShipPosM.Z + (rb * bz);
                double midX = 0.5 * (pax + pbx);
                double midY = 0.5 * (pay + pby);
                double midZ = 0.5 * (paz + pbz);
                if (!double.IsFinite(midX) || !double.IsFinite(midY) || !double.IsFinite(midZ))
                {
                    continue;
                }

                // Epipolar skew: d_perp = |(pAest - pBest) . normal| = |d . normal|, normal = uA x uB / sinCross.
                double nx = crossX / sinCross;
                double ny = crossY / sinCross;
                double nz = crossZ / sinCross;
                double dPerp = Math.Abs((dx * nx) + (dy * ny) + (dz * nz));

                // sigma_perp: angular noise projected onto the epipolar normal.
                double dotAzA = (-sinPsi[i] * nx) + (cosPsi[i] * ny);
                double azTermA = a.AzSigmaRad * cosTheta[i] * dotAzA;
                double varA = azTermA * azTermA;
                if (hasEl[i] != 0)
                {
                    double eelAx = -sinTheta[i] * cosPsi[i];
                    double eelAy = -sinTheta[i] * sinPsi[i];
                    double eelAz = cosTheta[i];
                    double dotElA = (eelAx * nx) + (eelAy * ny) + (eelAz * nz);
                    double elTermA = a.ElSigmaRad * dotElA;
                    varA += elTermA * elTermA;
                }

                double dotAzB = (-sinPsi[j] * nx) + (cosPsi[j] * ny);
                double azTermB = b.AzSigmaRad * cosTheta[j] * dotAzB;
                double varB = azTermB * azTermB;
                if (hasEl[j] != 0)
                {
                    double eelBx = -sinTheta[j] * cosPsi[j];
                    double eelBy = -sinTheta[j] * sinPsi[j];
                    double eelBz = cosTheta[j];
                    double dotElB = (eelBx * nx) + (eelBy * ny) + (eelBz * nz);
                    double elTermB = b.ElSigmaRad * dotElB;
                    varB += elTermB * elTermB;
                }

                double sigmaPerp = Math.Sqrt((ra * ra * varA) + (rb * rb * varB));
                if (!double.IsFinite(sigmaPerp))
                {
                    continue;
                }

                sigmaPerp = Math.Max(sigmaPerp, 1e-12);
                double chi2Perp = (dPerp * dPerp) / (sigmaPerp * sigmaPerp);
                if (!double.IsFinite(chi2Perp) || chi2Perp > MaxChi2Perp)
                {
                    continue;
                }

                // Geometric dilution of precision. 1D (azimuth-only) strobes fall back to the
                // azimuth sigma as their in-plane angular uncertainty.
                double thetaSigmaA = hasEl[i] != 0 ? a.ElSigmaRad : a.AzSigmaRad;
                double thetaSigmaB = hasEl[j] != 0 ? b.ElSigmaRad : b.AzSigmaRad;
                double raErr = ra * thetaSigmaA;
                double rbErr = rb * thetaSigmaB;
                double sigmaPos = Math.Sqrt((raErr * raErr) + (rbErr * rbErr)) / sinCross;
                if (!double.IsFinite(sigmaPos))
                {
                    continue;
                }

                double minRange = Math.Min(ra, rb);
                if (sigmaPos > (MaxSigmaPosFraction * minRange))
                {
                    continue;
                }

                // Position covariance via deterministic information filter. For a scalar
                // azimuth measurement z = atan2(dy,dx) the position-domain Jacobian is
                // h_az = e_az/(R cos(el)) and the angular variance is sigma_az^2, so the
                // information contribution is e_az e_az^T/(R cos(el) sigma_az)^2. Elevation
                // contributes e_el e_el^T/(R sigma_el)^2. The two rays jointly determine a
                // full-rank position information matrix.
                info.Clear();
                AddBearingInformation(info, ra, a.AzRad, hasEl[i] != 0 ? a.ElRad : 0.0, a.AzSigmaRad, a.ElSigmaRad, hasEl[i] != 0);
                AddBearingInformation(info, rb, b.AzRad, hasEl[j] != 0 ? b.ElRad : 0.0, b.AzSigmaRad, b.ElSigmaRad, hasEl[j] != 0);

                // Planar 1D fallback: azimuth-only strobes carry no vertical information. Add a
                // vertical pseudo-measurement with sigma = max(R_A*thetaSigma_A, R_B*thetaSigma_B)
                // so the z axis stays finite and SPD while the horizontal block reflects the
                // azimuth-only geometry. This is the documented horizontal-plane assumption.
                if (hasEl[i] == 0 && hasEl[j] == 0)
                {
                    double verticalSigma = Math.Max(ra * thetaSigmaA, rb * thetaSigmaB);
                    if (verticalSigma > 0.0 && double.IsFinite(verticalSigma))
                    {
                        info[8] += 1.0 / (verticalSigma * verticalSigma);
                    }
                }

                bool inverted = TryInvertSym3x3(info, ppp);
                if (inverted)
                {
                    for (int k = 0; k < 9; k++)
                    {
                        if (!double.IsFinite(ppp[k]))
                        {
                            inverted = false;
                            break;
                        }
                    }
                }

                if (!inverted)
                {
                    // Degenerate geometry (e.g. zenith blind cone): isotropic GDOP covariance.
                    double sigmaPosSq = sigmaPos * sigmaPos;
                    ppp.Clear();
                    ppp[0] = sigmaPosSq;
                    ppp[4] = sigmaPosSq;
                    ppp[8] = sigmaPosSq;
                }

                double cov01 = 0.5 * (ppp[1] + ppp[3]);
                double cov02 = 0.5 * (ppp[2] + ppp[6]);
                double cov12 = 0.5 * (ppp[5] + ppp[7]);
                ppp[1] = cov01;
                ppp[3] = cov01;
                ppp[2] = cov02;
                ppp[6] = cov02;
                ppp[5] = cov12;
                ppp[7] = cov12;

                ref TriangulationCandidate cand = ref candidates[candidateCount];
                cand = default;
                cand.Valid = true;
                cand.PositionM = new Vec3d(midX, midY, midZ);
                cand.VelocityMps = default;
                cand.HasVelocity = false;
                cand.SpeedMps = 0.0;
                CandSetPositionBlock(ref cand.Covariance, ppp);
                double velocityVariance = VelocitySigmaMps * VelocitySigmaMps;
                double accelerationVariance = AccelerationSigmaMps2 * AccelerationSigmaMps2;
                cand.Covariance[(3 * 9) + 3] = velocityVariance;
                cand.Covariance[(4 * 9) + 4] = velocityVariance;
                cand.Covariance[(5 * 9) + 5] = velocityVariance;
                cand.Covariance[(6 * 9) + 6] = accelerationVariance;
                cand.Covariance[(7 * 9) + 7] = accelerationVariance;
                cand.Covariance[(8 * 9) + 8] = accelerationVariance;
                cand.Confidence = TrackConfidence.Nominal;
                cand.RangeAM = ra;
                cand.RangeBM = rb;
                cand.CrossingAngleRad = crossing;
                cand.SigmaPosM = sigmaPos;
                cand.Chi2Perp = chi2Perp;
                cand.MissDistanceM = dPerp;
                cand.StrobeAIndex = i;
                cand.StrobeBIndex = j;
                cand.ShipAId = a.ShipId;
                cand.ShipBId = b.ShipId;
                cand.SupportingShips = 2;
                cand.Domain = a.Domain;
                cand.TimestampS = Math.Max(a.TimestampS, b.TimestampS);
                candidateCount++;
            }
        }

        if (candidateCount == 0)
        {
            return 0;
        }

        // ---------------------------------------------------------------------------------
        // Pass 2 - third-ship consensus (three or more distinct ships).
        // ---------------------------------------------------------------------------------
        if (distinctShips >= 3)
        {
            for (int c = 0; c < candidateCount; c++)
            {
                ref TriangulationCandidate cand = ref candidates[c];
                int confirming = 0;
                for (int k = 0; k < strobes.Length; k++)
                {
                    ref readonly BearingStrobeObservation obs = ref strobes[k];
                    uint shipK = obs.ShipId;
                    if (shipK == cand.ShipAId || shipK == cand.ShipBId)
                    {
                        continue;
                    }

                    bool alreadyConfirmed = false;
                    for (int q = 0; q < confirming; q++)
                    {
                        if (confirmedIds[q] == shipK)
                        {
                            alreadyConfirmed = true;
                            break;
                        }
                    }

                    if (alreadyConfirmed)
                    {
                        continue;
                    }

                    // The confirming ship's strobe must be signature compatible with both rays.
                    if (!IsSignatureCompatible(in strobes[cand.StrobeAIndex], in obs) ||
                        !IsSignatureCompatible(in strobes[cand.StrobeBIndex], in obs))
                    {
                        continue;
                    }

                    if (ConsensusMatches(in obs, in cand))
                    {
                        confirmedIds[confirming++] = shipK;
                    }
                }

                cand.SupportingShips = 2 + confirming;
                if (cand.SupportingShips >= 3)
                {
                    cand.Confidence = TrackConfidence.Nominal;
                }
            }

            // Compact confirmed candidates (SupportingShips >= 3) to the front, in pair order.
            int confirmedCount = 0;
            for (int c = 0; c < candidateCount; c++)
            {
                if (candidates[c].SupportingShips >= 3)
                {
                    if (confirmedCount != c)
                    {
                        candidates[confirmedCount] = candidates[c];
                    }

                    confirmedCount++;
                }
            }

            if (confirmedCount == 0)
            {
                return 0;
            }

            // Deterministic consensus dedupe: the same physical target is triangulated once per
            // confirming ship pair. Merge candidates whose positions lie within
            // max(50 m, 4 * max(sigmaPos)) of the cluster seed (first unmerged candidate in pair
            // order), keeping the representative with the smallest Chi2Perp, then the lowest
            // StrobeAIndex, then the lowest StrobeBIndex. Cluster output order follows the seed
            // order (deterministic pair order).
            flags.Clear();
            int clusterCount = 0;
            for (int c = 0; c < confirmedCount; c++)
            {
                if (flags[c] != 0)
                {
                    continue;
                }

                int best = c;
                for (int d = c + 1; d < confirmedCount; d++)
                {
                    if (flags[d] != 0)
                    {
                        continue;
                    }

                    double mergeRadius = Math.Max(
                        ConsensusMergeFloorM,
                        ConsensusMergeSigmaFactor * Math.Max(candidates[c].SigmaPosM, candidates[d].SigmaPosM));
                    if (PositionDistance(in candidates[c].PositionM, in candidates[d].PositionM) <= mergeRadius)
                    {
                        flags[d] = 1;
                        if (IsBetterConsensusRepresentative(in candidates[d], in candidates[best]))
                        {
                            best = d;
                        }
                    }
                }

                if (clusterCount != best)
                {
                    candidates[clusterCount] = candidates[best];
                }

                clusterCount++;
            }

            return clusterCount;
        }

        // ---------------------------------------------------------------------------------
        // Pass 3 - exactly two ships: ambiguity preservation / angular-rate resolution.
        // ---------------------------------------------------------------------------------
        useCount.Clear();
        for (int c = 0; c < candidateCount; c++)
        {
            ref readonly TriangulationCandidate cand = ref candidates[c];
            useCount[cand.StrobeAIndex]++;
            useCount[cand.StrobeBIndex]++;
        }

        bool ambiguousGrid = false;
        for (int s = 0; s < strobes.Length; s++)
        {
            if (useCount[s] >= 2)
            {
                ambiguousGrid = true;
                break;
            }
        }

        if (!ambiguousGrid)
        {
            // Unique one-to-one assignment: still reject candidates whose observable angular
            // rates imply an unphysical speed exceeding MaxSpeedMps.
            int kept = 0;
            for (int c = 0; c < candidateCount; c++)
            {
                ref TriangulationCandidate cand = ref candidates[c];
                ref readonly BearingStrobeObservation a = ref strobes[cand.StrobeAIndex];
                ref readonly BearingStrobeObservation b = ref strobes[cand.StrobeBIndex];
                if (a.HasAngularRate && b.HasAngularRate &&
                    TrySolveImpliedVelocity(in a, in b, cand.RangeAM, cand.RangeBM, rows, rhs, normal, normalRhs, solve, out Vec3d velocity, out double speed, out double residualRms))
                {
                    cand.VelocityMps = velocity;
                    cand.SpeedMps = speed;
                    if (!(speed <= MaxSpeedMps))
                    {
                        continue;
                    }

                    double residualAllowance = Math.Max(RateResidualFloorMps, RateResidualSpeedFraction * speed);
                    cand.HasVelocity = residualRms <= residualAllowance;
                }

                cand.Confidence = TrackConfidence.Nominal;
                cand.SupportingShips = 2;
                if (kept != c)
                {
                    candidates[kept] = cand;
                }

                kept++;
            }

            return kept;
        }

        // flags[c]: 0 = not rejected (no velocity solution, or solved but implausible),
        //           1 = rejected because the solved implied speed exceeds MaxSpeedMps,
        //           2 = velocity-consistent ("plausible").
        for (int c = 0; c < candidateCount; c++)
        {
            flags[c] = 0;
            ref TriangulationCandidate cand = ref candidates[c];
            ref readonly BearingStrobeObservation a = ref strobes[cand.StrobeAIndex];
            ref readonly BearingStrobeObservation b = ref strobes[cand.StrobeBIndex];
            if (!a.HasAngularRate || !b.HasAngularRate)
            {
                continue;
            }

            if (!TrySolveImpliedVelocity(in a, in b, cand.RangeAM, cand.RangeBM, rows, rhs, normal, normalRhs, solve, out Vec3d velocity, out double speed, out double residualRms))
            {
                continue;
            }

            // Store the solved velocity/speed for diagnostics even when the solution is
            // rejected or implausible; HasVelocity stays true only for plausible solutions.
            cand.VelocityMps = velocity;
            cand.SpeedMps = speed;
            cand.HasVelocity = false;
            if (!(speed <= MaxSpeedMps))
            {
                flags[c] = 1;
                continue;
            }

            double residualAllowance = Math.Max(RateResidualFloorMps, RateResidualSpeedFraction * speed);
            if (residualRms <= residualAllowance)
            {
                cand.HasVelocity = true;
                flags[c] = 2;
            }
        }

        // Plausible set: a non-empty, strobe-disjoint (one-to-one) set of velocity-consistent
        // candidates uniquely resolves the assignment. A single plausible candidate trivially
        // satisfies this; two or more plausible candidates that share a strobe keep the grid
        // ambiguous.
        bool hasPlausible = false;
        for (int c = 0; c < candidateCount; c++)
        {
            if (flags[c] == 2)
            {
                hasPlausible = true;
                break;
            }
        }

        if (hasPlausible)
        {
            bool oneToOne = true;
            for (int c = 0; c < candidateCount && oneToOne; c++)
            {
                if (flags[c] != 2)
                {
                    continue;
                }

                int aIndex = candidates[c].StrobeAIndex;
                int bIndex = candidates[c].StrobeBIndex;
                for (int d = c + 1; d < candidateCount; d++)
                {
                    if (flags[d] != 2)
                    {
                        continue;
                    }

                    int otherA = candidates[d].StrobeAIndex;
                    int otherB = candidates[d].StrobeBIndex;
                    if (aIndex == otherA || aIndex == otherB || bIndex == otherA || bIndex == otherB)
                    {
                        oneToOne = false;
                        break;
                    }
                }
            }

            if (oneToOne)
            {
                int kept = 0;
                for (int c = 0; c < candidateCount; c++)
                {
                    if (flags[c] != 2)
                    {
                        continue;
                    }

                    ref TriangulationCandidate cand = ref candidates[c];
                    cand.Confidence = TrackConfidence.Nominal;
                    cand.SupportingShips = 2;
                    if (kept != c)
                    {
                        candidates[kept] = cand;
                    }

                    kept++;
                }

                return kept;
            }
        }

        // Ambiguity preserved: emit every geometrically valid candidate that was not rejected
        // for implying a speed above MaxSpeedMps (including solved-but-implausible candidates).
        {
            int kept = 0;
            for (int c = 0; c < candidateCount; c++)
            {
                if (flags[c] == 1)
                {
                    continue;
                }

                ref TriangulationCandidate cand = ref candidates[c];
                cand.Confidence = TrackConfidence.TentativeGhostAmbiguous;
                cand.SupportingShips = 2;
                if (kept != c)
                {
                    candidates[kept] = cand;
                }

                kept++;
            }

            return kept;
        }
    }

    /// <summary>
    /// Converts a validated triangulation candidate into a firm Cartesian <see cref="Track3D"/>.
    /// Both <see cref="TrackConfidence.Nominal"/> and
    /// <see cref="TrackConfidence.TentativeGhostAmbiguous"/> candidates are promoted so the world
    /// can store and report them; fire-control binding must separately reject ambiguous
    /// confidence. The source domain is always <see cref="SensorDomain.Triangulation"/> and the
    /// measurement mask is Range|Azimuth|Elevation with acceleration supported (zero mean,
    /// 25 m/s^2 sigma in the candidate covariance).
    /// </summary>
    /// <returns>True when <paramref name="candidate"/> is valid and finite; otherwise false with a default track.</returns>
    public static bool TryPromoteCandidate(in TriangulationCandidate candidate, uint trackId, out Track3D track)
    {
        track = default;
        if (!candidate.Valid)
        {
            return false;
        }

        if (candidate.Confidence != TrackConfidence.Nominal && candidate.Confidence != TrackConfidence.TentativeGhostAmbiguous)
        {
            return false;
        }

        if (!IsFiniteVector(in candidate.PositionM) || !IsFiniteVector(in candidate.VelocityMps) ||
            !double.IsFinite(candidate.TimestampS) || candidate.TimestampS < 0.0 ||
            !double.IsFinite(candidate.SpeedMps) || candidate.SpeedMps < 0.0 ||
            !double.IsFinite(candidate.RangeAM) || !(candidate.RangeAM > 0.0) ||
            !double.IsFinite(candidate.RangeBM) || !(candidate.RangeBM > 0.0) ||
            !double.IsFinite(candidate.CrossingAngleRad) || !double.IsFinite(candidate.SigmaPosM) ||
            !double.IsFinite(candidate.Chi2Perp) || !double.IsFinite(candidate.MissDistanceM))
        {
            return false;
        }

        for (int k = 0; k < 81; k++)
        {
            if (!double.IsFinite(candidate.Covariance[k]))
            {
                return false;
            }
        }

        track = new Track3D
        {
            TrackId = trackId,
            Valid = true,
            State = TrackLifecycleState.Firm,
            Confidence = candidate.Confidence,
            SourceDomain = SensorDomain.Triangulation,
            MeasurementMask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation,
            HasValidRange = true,
            HasAcceleration = true,
            PositionM = candidate.PositionM,
            VelocityMps = candidate.VelocityMps,
            AccelerationMps2 = default,
            Covariance = candidate.Covariance,
            ContributorMask = 0UL,
            LastFusedTick = 0u,
            TimestampTick = 0u,
            TimestampS = candidate.TimestampS,
        };
        return true;
    }

    /// <summary>
    /// Validates a single strobe observation for the bearing pool and triangulation kernel.
    /// Requires a supported sensor domain, an Azimuth mask bit with only Azimuth/Elevation/Range
    /// bits allowed, finite positions/velocities/angles/rates/signature fields, positive azimuth
    /// sigma (and positive elevation sigma when elevation is measured), nonnegative sigmas and
    /// timestamps, and an in-range finite elevation when elevation is measured.
    /// </summary>
    internal static bool IsValidStrobe(in BearingStrobeObservation obs)
    {
        if (!IsSupportedDomain(obs.Domain))
        {
            return false;
        }

        const MeasurementMask allowedMask = MeasurementMask.Azimuth | MeasurementMask.Elevation | MeasurementMask.Range;
        if ((obs.Mask & ~allowedMask) != 0)
        {
            return false;
        }

        if ((obs.Mask & MeasurementMask.Azimuth) == 0)
        {
            return false;
        }

        bool hasElevation = (obs.Mask & MeasurementMask.Elevation) != 0;
        if (!IsFiniteVector(in obs.ShipPosM) || !IsFiniteVector(in obs.ShipVelMps))
        {
            return false;
        }

        if (!double.IsFinite(obs.AzRad) || !double.IsFinite(obs.ElRad))
        {
            return false;
        }

        if (!(obs.AzSigmaRad > 0.0) || !double.IsFinite(obs.AzSigmaRad) || obs.AzSigmaRad > MaxAngularSigmaRad)
        {
            return false;
        }

        if (!double.IsFinite(obs.ElSigmaRad) || obs.ElSigmaRad < 0.0)
        {
            return false;
        }

        if (hasElevation)
        {
            if (!(obs.ElSigmaRad > 0.0) || obs.ElSigmaRad > MaxAngularSigmaRad)
            {
                return false;
            }

            if (obs.ElRad < -HalfPi - ElevationRangeToleranceRad || obs.ElRad > HalfPi + ElevationRangeToleranceRad)
            {
                return false;
            }
        }

        if (!double.IsFinite(obs.AzRateRadps) || !double.IsFinite(obs.ElRateRadps))
        {
            return false;
        }

        if (!double.IsFinite(obs.FrequencyHz) || obs.FrequencyHz < 0.0 ||
            !double.IsFinite(obs.FrequencySigmaHz) || obs.FrequencySigmaHz < 0.0 ||
            !double.IsFinite(obs.PriS) || obs.PriS < 0.0)
        {
            return false;
        }

        if (!double.IsFinite(obs.TimestampS) || obs.TimestampS < 0.0)
        {
            return false;
        }

        return true;
    }

    internal static bool IsSupportedDomain(SensorDomain domain) =>
        domain is SensorDomain.Radar or SensorDomain.Irst or SensorDomain.Rwr or SensorDomain.Maws or SensorDomain.Datalink;

    internal static bool IsFiniteVector(in Vec3d v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    /// <summary>Wraps an angle in radians to [-pi, pi].</summary>
    internal static double WrapAngle(double radians)
    {
        if (!double.IsFinite(radians))
        {
            return radians;
        }

        double wrapped = Math.IEEERemainder(radians, TwoPi);
        if (wrapped > Math.PI)
        {
            wrapped -= TwoPi;
        }
        else if (wrapped < -Math.PI)
        {
            wrapped += TwoPi;
        }

        return wrapped;
    }

    internal static bool IsSignatureCompatibleCore(
        SensorDomain domainA,
        uint bandMaskA,
        double frequencyHzA,
        double frequencySigmaHzA,
        double priSA,
        SensorDomain domainB,
        uint bandMaskB,
        double frequencyHzB,
        double frequencySigmaHzB,
        double priSB)
    {
        if (domainA != domainB || !IsSupportedDomain(domainA))
        {
            return false;
        }

        if (!double.IsFinite(frequencyHzA) || !double.IsFinite(frequencyHzB) ||
            !double.IsFinite(frequencySigmaHzA) || !double.IsFinite(frequencySigmaHzB) ||
            !double.IsFinite(priSA) || !double.IsFinite(priSB))
        {
            return false;
        }

        if (domainA == SensorDomain.Rwr)
        {
            if (!(frequencyHzA > 0.0) || !(frequencyHzB > 0.0) || !(priSA > 0.0) || !(priSB > 0.0))
            {
                return false;
            }

            if (frequencySigmaHzA < 0.0 || frequencySigmaHzB < 0.0)
            {
                return false;
            }

            // Per-lead calibration: sigmaF_i = max(obs.FrequencySigmaHz, 1e-6 * max(f_i, f_j))
            // so ideal-quality zero-sigma emitters still get a tiny relative tolerance.
            double maxFrequency = Math.Max(frequencyHzA, frequencyHzB);
            double floorHz = RwrFrequencySigmaFloorFraction * maxFrequency;
            double sigmaA = Math.Max(frequencySigmaHzA, floorHz);
            double sigmaB = Math.Max(frequencySigmaHzB, floorHz);
            double frequencyTolerance = 3.0 * Math.Sqrt((sigmaA * sigmaA) + (sigmaB * sigmaB));
            if (Math.Abs(frequencyHzA - frequencyHzB) > frequencyTolerance)
            {
                return false;
            }

            double maxPri = Math.Max(priSA, priSB);
            if (Math.Abs(priSA - priSB) > (RwrPriRelativeTolerance * maxPri) + RwrPriAbsoluteTolerance)
            {
                return false;
            }

            return true;
        }

        // Radar / IRST / MAWS / Datalink: require band-mask overlap; zero/zero is a wildcard
        // for non-RWR domains only.
        if (bandMaskA == 0u && bandMaskB == 0u)
        {
            return true;
        }

        return (bandMaskA & bandMaskB) != 0u;
    }

    private static bool IsFiniteSignature(in BearingStrobeObservation obs) =>
        double.IsFinite(obs.FrequencyHz) && obs.FrequencyHz >= 0.0 &&
        double.IsFinite(obs.FrequencySigmaHz) && obs.FrequencySigmaHz >= 0.0 &&
        double.IsFinite(obs.PriS) && obs.PriS >= 0.0;

    private static bool IsBetterConsensusRepresentative(in TriangulationCandidate candidate, in TriangulationCandidate best)
    {
        if (candidate.Chi2Perp < best.Chi2Perp)
        {
            return true;
        }

        if (candidate.Chi2Perp > best.Chi2Perp)
        {
            return false;
        }

        if (candidate.StrobeAIndex != best.StrobeAIndex)
        {
            return candidate.StrobeAIndex < best.StrobeAIndex;
        }

        return candidate.StrobeBIndex < best.StrobeBIndex;
    }

    private static double PositionDistance(in Vec3d a, in Vec3d b)
    {
        double dx = a.X - b.X;
        double dy = a.Y - b.Y;
        double dz = a.Z - b.Z;
        return Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
    }

    private static void CandSetPositionBlock(ref CovMatrix9 covariance, ReadOnlySpan<double> ppp)
    {
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++)
            {
                covariance[(r * 9) + c] = ppp[(r * 3) + c];
            }
        }
    }

    /// <summary>
    /// Accumulates the information contribution of one ray's azimuth (and, when measured,
    /// elevation) measurement into the 3x3 position information matrix <paramref name="info"/>.
    /// </summary>
    private static void AddBearingInformation(
        Span<double> info,
        double range,
        double azRad,
        double elRad,
        double sigmaAzRad,
        double sigmaElRad,
        bool hasElevation)
    {
        double sp = Math.Sin(azRad);
        double cp = Math.Cos(azRad);
        double st = Math.Sin(elRad);
        double ct = Math.Cos(elRad);

        if (ct > 1e-9)
        {
            // Position-equivalent sigma along e_az = (-sin psi, cos psi, 0) is R cos(el) sigma_az.
            double sigma = range * ct * sigmaAzRad;
            double inv = 1.0 / (sigma * sigma);
            double h0 = -sp;
            double h1 = cp;
            info[0] += inv * h0 * h0;
            info[1] += inv * h0 * h1;
            info[3] = info[1];
            info[4] += inv * h1 * h1;
        }

        if (hasElevation)
        {
            // Position-equivalent sigma along e_el = (-sin th cos psi, -sin th sin psi, cos th) is R sigma_el.
            double sigma = range * sigmaElRad;
            double inv = 1.0 / (sigma * sigma);
            double h0 = -st * cp;
            double h1 = -st * sp;
            double h2 = ct;
            info[0] += inv * h0 * h0;
            info[1] += inv * h0 * h1;
            info[2] += inv * h0 * h2;
            info[4] += inv * h1 * h1;
            info[5] += inv * h1 * h2;
            info[8] += inv * h2 * h2;
            info[3] = info[1];
            info[6] = info[2];
            info[7] = info[5];
        }
    }

    /// <summary>
    /// Inverts a symmetric positive-definite 3x3 matrix (row-major) through a lower-triangular
    /// Cholesky factorisation. Returns false when the matrix is not strictly positive definite
    /// or the result is not finite; the caller then falls back to an isotropic GDOP covariance.
    /// </summary>
    private static bool TryInvertSym3x3(ReadOnlySpan<double> a, Span<double> inverse)
    {
        Span<double> l = stackalloc double[9];
        Span<double> invL = stackalloc double[9];
        inverse.Clear();

        double a00 = a[0];
        double a01 = a[1];
        double a02 = a[2];
        double a11 = a[4];
        double a12 = a[5];
        double a22 = a[8];
        if (!(a00 > 0.0) || !double.IsFinite(a00) || !double.IsFinite(a11) || !double.IsFinite(a22))
        {
            return false;
        }

        double l00 = Math.Sqrt(a00);
        double l10 = a01 / l00;
        double l20 = a02 / l00;
        double d11 = a11 - (l10 * l10);
        if (!(d11 > 0.0) || !double.IsFinite(d11))
        {
            return false;
        }

        double l11 = Math.Sqrt(d11);
        double l21 = (a12 - (l20 * l10)) / l11;
        double d22 = a22 - (l20 * l20) - (l21 * l21);
        if (!(d22 > 0.0) || !double.IsFinite(d22))
        {
            return false;
        }

        double l22 = Math.Sqrt(d22);
        l[0] = l00;
        l[3] = l10;
        l[4] = l11;
        l[6] = l20;
        l[7] = l21;
        l[8] = l22;

        // Invert the lower-triangular factor.
        invL[0] = 1.0 / l00;
        invL[4] = 1.0 / l11;
        invL[8] = 1.0 / l22;
        invL[3] = -l10 * invL[0] * invL[4];
        invL[6] = -(l20 * invL[0] + (l21 * invL[3])) * invL[8];
        invL[7] = -l21 * invL[4] * invL[8];

        // inverse = invL^T * invL.
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++)
            {
                double sum = 0.0;
                int start = Math.Max(r, c);
                for (int k = start; k < 3; k++)
                {
                    sum += invL[(k * 3) + r] * invL[(k * 3) + c];
                }

                if (!double.IsFinite(sum))
                {
                    inverse.Clear();
                    return false;
                }

                inverse[(r * 3) + c] = sum;
            }
        }

        return inverse[0] > 0.0 && inverse[4] > 0.0 && inverse[8] > 0.0;
    }

    /// <summary>
    /// Angular Mahalanobis gate for Pass-2 third-ship consensus. Predicts the azimuth and
    /// elevation of <paramref name="cand"/>.PositionM as seen from the confirming strobe's ship
    /// and tests the innovation against S = sigma_obs^2 + H Ppp H^T (elevation only when the
    /// strobe measures elevation).
    /// </summary>
    private static bool ConsensusMatches(in BearingStrobeObservation obs, in TriangulationCandidate cand)
    {
        double rx = cand.PositionM.X - obs.ShipPosM.X;
        double ry = cand.PositionM.Y - obs.ShipPosM.Y;
        double rz = cand.PositionM.Z - obs.ShipPosM.Z;
        double horizSq = (rx * rx) + (ry * ry);
        double rangeSq = horizSq + (rz * rz);
        if (!(rangeSq > 1e-12) || !double.IsFinite(rangeSq))
        {
            return false;
        }

        double range = Math.Sqrt(rangeSq);
        double invRange = 1.0 / range;
        double horiz = Math.Sqrt(horizSq);
        double cosEl = horiz * invRange;
        double sinEl = rz * invRange;
        if (!(cosEl > 1e-9))
        {
            // Azimuth is ill-conditioned at zenith; do not confirm from directly overhead.
            return false;
        }

        double predAz = Math.Atan2(ry, rx);
        double sinAz = ry / horiz;
        double cosAz = rx / horiz;

        // Ppp entries of the candidate covariance (top-left 3x3 of the 9x9, symmetric).
        double p00 = cand.Covariance[0];
        double p01 = cand.Covariance[1];
        double p02 = cand.Covariance[2];
        double p10 = cand.Covariance[9];
        double p11 = cand.Covariance[10];
        double p12 = cand.Covariance[11];
        double p20 = cand.Covariance[18];
        double p21 = cand.Covariance[19];
        double p22 = cand.Covariance[20];

        // Azimuth: h_az = e_az/(R cos(el)), e_az = (-sin psi, cos psi, 0).
        double hx = -sinAz * invRange / cosEl;
        double hy = cosAz * invRange / cosEl;
        double hPh = (hx * hx * p00) + (hx * hy * p01) + (hy * hx * p10) + (hy * hy * p11);
        double sAz = (obs.AzSigmaRad * obs.AzSigmaRad) + Math.Max(0.0, hPh);
        if (!(sAz > 0.0) || !double.IsFinite(sAz))
        {
            return false;
        }

        double dAz = WrapAngle(obs.AzRad - predAz);
        double d2 = (dAz * dAz) / sAz;

        if ((obs.Mask & MeasurementMask.Elevation) != 0)
        {
            // Elevation: h_el = e_el/R, e_el = (-sin(el) cos(psi), -sin(el) sin(psi), cos(el)).
            double eelX = -sinEl * cosAz;
            double eelY = -sinEl * sinAz;
            double eelZ = cosEl;
            double ex = eelX * invRange;
            double ey = eelY * invRange;
            double ez = eelZ * invRange;
            double hPhEl =
                (ex * ex * p00) + (ex * ey * p01) + (ex * ez * p02) +
                (ey * ex * p10) + (ey * ey * p11) + (ey * ez * p12) +
                (ez * ex * p20) + (ez * ey * p21) + (ez * ez * p22);
            double sEl = (obs.ElSigmaRad * obs.ElSigmaRad) + Math.Max(0.0, hPhEl);
            if (!(sEl > 0.0) || !double.IsFinite(sEl))
            {
                return false;
            }

            double predEl = Math.Atan2(rz, horiz);
            double dEl = obs.ElRad - predEl;
            d2 += (dEl * dEl) / sEl;
        }

        return d2 <= MaxConsensusChi2;
    }

    /// <summary>
    /// Attempts to solve the target's world-ENU velocity from the two strobes' observable
    /// angular rates. For azimuth-only strobes the system is reduced to a 2x2 horizontal
    /// solve with v_z = 0; otherwise the 3x3 normal equations of the (3 or 4) az/el rows are
    /// solved by deterministic Gaussian elimination with partial pivoting.
    /// </summary>
    private static bool TrySolveImpliedVelocity(
        in BearingStrobeObservation a,
        in BearingStrobeObservation b,
        double rangeA,
        double rangeB,
        Span<double> rows,
        Span<double> rhs,
        Span<double> normal,
        Span<double> normalRhs,
        Span<double> solve,
        out Vec3d velocity,
        out double speed,
        out double residualRms)
    {
        velocity = default;
        speed = 0.0;
        residualRms = 0.0;
        int rowCount = 0;
        AddRateRows(in a, rangeA, rows, rhs, ref rowCount);
        AddRateRows(in b, rangeB, rows, rhs, ref rowCount);
        if (rowCount < 2)
        {
            return false;
        }

        double vx;
        double vy;
        double vz;
        if (rowCount == 2)
        {
            // Both strobes are azimuth-only: rows are horizontal unit tangents.
            double a00 = rows[0];
            double a01 = rows[1];
            double a10 = rows[3];
            double a11 = rows[4];
            double det = (a00 * a11) - (a01 * a10);
            if (!double.IsFinite(det) || Math.Abs(det) <= SingularPivotTolerance)
            {
                return false;
            }

            vx = ((rhs[0] * a11) - (a01 * rhs[1])) / det;
            vy = ((a00 * rhs[1]) - (rhs[0] * a10)) / det;
            vz = 0.0;
        }
        else
        {
            // Normal equations A^T A v = A^T b.
            normal.Clear();
            normalRhs.Clear();
            for (int r = 0; r < rowCount; r++)
            {
                int baseIndex = r * 3;
                double h0 = rows[baseIndex];
                double h1 = rows[baseIndex + 1];
                double h2 = rows[baseIndex + 2];
                double bValue = rhs[r];
                normal[0] += h0 * h0;
                normal[1] += h0 * h1;
                normal[2] += h0 * h2;
                normal[4] += h1 * h1;
                normal[5] += h1 * h2;
                normal[8] += h2 * h2;
                normalRhs[0] += h0 * bValue;
                normalRhs[1] += h1 * bValue;
                normalRhs[2] += h2 * bValue;
            }

            normal[3] = normal[1];
            normal[6] = normal[2];
            normal[7] = normal[5];
            if (!TrySolve3x3(normal, normalRhs, solve, out vx, out vy, out vz))
            {
                return false;
            }
        }

        if (!double.IsFinite(vx) || !double.IsFinite(vy) || !double.IsFinite(vz))
        {
            return false;
        }

        double speedSq = (vx * vx) + (vy * vy) + (vz * vz);
        if (!double.IsFinite(speedSq))
        {
            return false;
        }

        double residualSq = 0.0;
        for (int r = 0; r < rowCount; r++)
        {
            int baseIndex = r * 3;
            double predicted = (rows[baseIndex] * vx) + (rows[baseIndex + 1] * vy) + (rows[baseIndex + 2] * vz);
            double residual = predicted - rhs[r];
            residualSq += residual * residual;
        }

        if (!double.IsFinite(residualSq))
        {
            return false;
        }

        velocity = new Vec3d(vx, vy, vz);
        speed = Math.Sqrt(speedSq);
        residualRms = Math.Sqrt(residualSq / rowCount);
        return double.IsFinite(speed) && double.IsFinite(residualRms);
    }

    /// <summary>
    /// Appends the observable angular-rate rows for one strobe to the linear system
    /// A v = b, where v is the target's world-ENU velocity:
    /// <list type="bullet">
    /// <item>e_az . v = R cos(el) psi_dot + e_az . v_ship</item>
    /// <item>e_el . v = R theta_dot + e_el . v_ship (only when elevation is measured)</item>
    /// </list>
    /// </summary>
    private static void AddRateRows(in BearingStrobeObservation obs, double range, Span<double> rows, Span<double> rhs, ref int rowCount)
    {
        bool elevationMeasured = (obs.Mask & MeasurementMask.Elevation) != 0;
        double az = obs.AzRad;
        double el = elevationMeasured ? obs.ElRad : 0.0;
        double sp = Math.Sin(az);
        double cp = Math.Cos(az);
        double st = Math.Sin(el);
        double ct = Math.Cos(el);

        // Azimuth row: e_az = (-sin psi, cos psi, 0).
        double eazX = -sp;
        double eazY = cp;
        int baseIndex = rowCount * 3;
        rows[baseIndex] = eazX;
        rows[baseIndex + 1] = eazY;
        rows[baseIndex + 2] = 0.0;
        rhs[rowCount] = (range * ct * obs.AzRateRadps) + (eazX * obs.ShipVelMps.X) + (eazY * obs.ShipVelMps.Y);
        rowCount++;

        if (elevationMeasured)
        {
            // Elevation row: e_el = (-sin th cos psi, -sin th sin psi, cos th).
            double eelX = -st * cp;
            double eelY = -st * sp;
            double eelZ = ct;
            baseIndex = rowCount * 3;
            rows[baseIndex] = eelX;
            rows[baseIndex + 1] = eelY;
            rows[baseIndex + 2] = eelZ;
            rhs[rowCount] = (range * obs.ElRateRadps) + (eelX * obs.ShipVelMps.X) + (eelY * obs.ShipVelMps.Y) + (eelZ * obs.ShipVelMps.Z);
            rowCount++;
        }
    }

    /// <summary>
    /// Deterministic Gaussian elimination with partial pivoting for a 3x3 symmetric system.
    /// </summary>
    private static bool TrySolve3x3(ReadOnlySpan<double> matrix, ReadOnlySpan<double> rightHandSide, Span<double> work, out double x0, out double x1, out double x2)
    {
        x0 = 0.0;
        x1 = 0.0;
        x2 = 0.0;
        double scale = 0.0;
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++)
            {
                double value = matrix[(r * 3) + c];
                work[(r * 4) + c] = value;
                double magnitude = Math.Abs(value);
                if (magnitude > scale)
                {
                    scale = magnitude;
                }
            }

            work[(r * 4) + 3] = rightHandSide[r];
        }

        if (!(scale > 0.0) || !double.IsFinite(scale))
        {
            return false;
        }

        double pivotTolerance = SingularPivotTolerance * Math.Max(1.0, scale);
        for (int col = 0; col < 3; col++)
        {
            int pivotRow = col;
            double pivotMagnitude = Math.Abs(work[(col * 4) + col]);
            for (int r = col + 1; r < 3; r++)
            {
                double magnitude = Math.Abs(work[(r * 4) + col]);
                if (magnitude > pivotMagnitude)
                {
                    pivotMagnitude = magnitude;
                    pivotRow = r;
                }
            }

            if (!(pivotMagnitude > pivotTolerance) || !double.IsFinite(pivotMagnitude))
            {
                return false;
            }

            if (pivotRow != col)
            {
                for (int c = col; c < 4; c++)
                {
                    double tmp = work[(col * 4) + c];
                    work[(col * 4) + c] = work[(pivotRow * 4) + c];
                    work[(pivotRow * 4) + c] = tmp;
                }
            }

            double pivot = work[(col * 4) + col];
            for (int r = col + 1; r < 3; r++)
            {
                double factor = work[(r * 4) + col] / pivot;
                work[(r * 4) + col] = 0.0;
                for (int c = col + 1; c < 4; c++)
                {
                    work[(r * 4) + c] -= factor * work[(col * 4) + c];
                }
            }
        }

        for (int r = 2; r >= 0; r--)
        {
            double sum = work[(r * 4) + 3];
            for (int c = r + 1; c < 3; c++)
            {
                sum -= work[(r * 4) + c] * work[(c * 4) + 3];
            }

            double denominator = work[(r * 4) + r];
            if (!(Math.Abs(denominator) > pivotTolerance) || !double.IsFinite(denominator))
            {
                return false;
            }

            work[(r * 4) + 3] = sum / denominator;
        }

        x0 = work[3];
        x1 = work[7];
        x2 = work[11];
        return double.IsFinite(x0) && double.IsFinite(x1) && double.IsFinite(x2);
    }
}
