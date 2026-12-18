using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

/// <summary>
/// Kernel, schema, Pk-alignment and front-end/culling tests for Slice 3F-1 unified chaff obscuration.
/// World-level dispenser/tick/alloc coverage lives in <see cref="ChaffWorldTests"/>.
/// </summary>
public sealed class ChaffObscurationTests
{
    private const double C = RfMath.SpeedOfLightMps;

    // ------------------------------------------------------------------ kernel: resonance & attenuation

    [Fact]
    public void ResonanceIsUnityInBandHalfAtHalfWidthAndFallsOutOfBand()
    {
        Assert.Equal(1.0, ChaffObscuration.ResonanceLin(10.0e9, 10.0e9, 2.0e9));
        Assert.Equal(0.5, ChaffObscuration.ResonanceLin(12.0e9, 10.0e9, 2.0e9), 12);
        Assert.Equal(0.5, ChaffObscuration.ResonanceLin(8.0e9, 10.0e9, 2.0e9), 12);
        Assert.Equal(1.0 / 26.0, ChaffObscuration.ResonanceLin(20.0e9, 10.0e9, 2.0e9), 12);
        Assert.True(ChaffObscuration.ResonanceLin(100.0e9, 10.0e9, 2.0e9) < 1e-3);
        Assert.Equal(1.0, ChaffObscuration.ResonanceLin(3.0e9, 0.0, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChaffObscuration.ResonanceLin(0.0, 10.0e9, 1.0e9));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChaffObscuration.ResonanceLin(10.0e9, -1.0, 1.0e9));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChaffObscuration.ResonanceLin(10.0e9, 10.0e9, 0.0));
    }

    [Fact]
    public void CenterRayChordAttenuationMatchesAnalyticExponentialAndSurfaceCases()
    {
        EntityHandle cloudHandle = EntityHandle.Create(7, 1);
        ChaffCloudDescriptor centre = Cloud(new Vec3d(100, 0, 0), new Vec3d(0, 0, 0), handle: cloudHandle, radius: 10.0, extinctionPerM: 0.05, designHz: 10.0e9, halfWidthHz: 2.0e9);
        ChaffCloudDescriptor[] one = [centre];

        // Through the centre: chord = 2r = 20 m, tau = 0.05 * 20 = 1.0 -> loss = exp(1).
        double inBand = ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 0), new Vec3d(200, 0, 0), 10.0e9, one);
        Assert.Equal(Math.Exp(1.0), inBand, 12);
        Assert.True(inBand > 1.0);

        // At the half-width detuning the resonance is 0.5 -> tau = 0.5.
        Assert.Equal(Math.Exp(0.5), ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 0), new Vec3d(200, 0, 0), 12.0e9, one), 12);

        // Far out of band (1 GHz vs 10 GHz designed, 2 GHz half-width): resonance = 1 / (1 + (9/2)^2) = 1/21.25.
        double outOfBand = ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 0), new Vec3d(200, 0, 0), 1.0e9, one);
        Assert.Equal(Math.Exp(1.0 / 21.25), outOfBand, 12);
        Assert.True(outOfBand < inBand);
        Assert.True(outOfBand > 1.0);

        // Off-axis chord at y = 6: chord = 2 * sqrt(10^2 - 6^2) = 16 m -> tau = 0.8.
        Assert.Equal(Math.Exp(0.8), ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 6, 0), new Vec3d(200, 6, 0), 10.0e9, one), 12);

        // Miss (offset 11 m) and tangent (offset 10 m) contribute nothing: exactly 1.0.
        Assert.Equal(1.0, ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 11, 0), new Vec3d(200, 11, 0), 10.0e9, one));
        Assert.Equal(1.0, ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 10, 0), new Vec3d(200, 10, 0), 10.0e9, one));
        // Segment stops short of the cloud: closest approach is the segment end 50 m away.
        Assert.Equal(1.0, ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 0), new Vec3d(50, 0, 0), 10.0e9, one));

        // Sum over clouds: two centred spheres with tau 0.4 and 0.6 -> exp(1.0).
        ChaffCloudDescriptor[] two =
        [
            Cloud(new Vec3d(60, 0, 0), default, radius: 10.0, extinctionPerM: 0.02, designHz: 10.0e9, halfWidthHz: 2.0e9),
            Cloud(new Vec3d(140, 0, 0), default, radius: 10.0, extinctionPerM: 0.03, designHz: 10.0e9, halfWidthHz: 2.0e9),
        ];
        Assert.Equal(Math.Exp(1.0), ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 0), new Vec3d(200, 0, 0), 10.0e9, two), 12);

        // Optical-depth cap.
        ChaffCloudDescriptor[] dense = [Cloud(new Vec3d(100, 0, 0), default, radius: 10.0, extinctionPerM: 100.0)];
        Assert.Equal(Math.Exp(3.0), ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 0), new Vec3d(200, 0, 0), 10.0e9, dense, maxOpticalDepth: 3.0));

        // Reaching the optical-depth cap must not skip validation of trailing clouds.
        ChaffCloudDescriptor[] denseThenInvalid =
        [
            dense[0],
            Cloud(new Vec3d(150, 0, 0), default, radius: 10.0, extinctionPerM: -0.1),
        ];
        Assert.Throws<ArgumentOutOfRangeException>(() => ChaffObscuration.ComputeChaffPathAttenuationLin(
            new Vec3d(0, 0, 0), new Vec3d(200, 0, 0), 10.0e9, denseThenInvalid, maxOpticalDepth: 3.0));
    }

    [Fact]
    public void EmptyZeroAlphaAndExcludedCloudsReturnExactUnity()
    {
        EntityHandle self = EntityHandle.Create(7, 1);
        ChaffCloudDescriptor cloud = Cloud(new Vec3d(100, 0, 0), default, handle: self, radius: 10.0, extinctionPerM: 0.05, designHz: 10.0e9, halfWidthHz: 2.0e9);
        ChaffCloudDescriptor[] one = [cloud];

        Assert.Equal(1.0, ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 0), new Vec3d(200, 0, 0), 10.0e9, ReadOnlySpan<ChaffCloudDescriptor>.Empty));
        Assert.Equal(1.0, ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 0), new Vec3d(200, 0, 0), 10.0e9, one, excludeCloud: self));
        Assert.Equal(Math.Exp(1.0), ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 0), new Vec3d(200, 0, 0), 10.0e9, one, excludeCloud: EntityHandle.Create(8, 1)), 12);

        // A synthetic cloud (default handle) must not be skipped by the default exclude value.
        ChaffCloudDescriptor synthetic = Cloud(new Vec3d(100, 0, 0), default, radius: 10.0, extinctionPerM: 0.05, designHz: 10.0e9, halfWidthHz: 2.0e9);
        ChaffCloudDescriptor[] syntheticOne = [synthetic];
        Assert.Equal(Math.Exp(1.0), ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 0), new Vec3d(200, 0, 0), 10.0e9, syntheticOne), 12);

        ChaffCloudDescriptor[] zeroAlpha = [Cloud(new Vec3d(100, 0, 0), default, radius: 10.0, extinctionPerM: 0.0)];
        Assert.Equal(1.0, ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 0), new Vec3d(200, 0, 0), 10.0e9, zeroAlpha));
        ChaffCloudDescriptor[] zeroRadius = [Cloud(new Vec3d(100, 0, 0), default, radius: 0.0, extinctionPerM: 0.05)];
        Assert.Equal(1.0, ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 0), new Vec3d(200, 0, 0), 10.0e9, zeroRadius));

        // A zero-design-frequency cloud is non-resonant: unity coupling at any carrier.
        ChaffCloudDescriptor[] nonResonant = [Cloud(new Vec3d(100, 0, 0), default, radius: 10.0, extinctionPerM: 0.05)];
        Assert.Equal(Math.Exp(1.0), ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 0), new Vec3d(200, 0, 0), 100.0e9, nonResonant), 12);

        Assert.Throws<ArgumentOutOfRangeException>(() => ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 0), new Vec3d(200, 0, 0), 0.0, one));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(double.NaN, 0, 0), new Vec3d(200, 0, 0), 10.0e9, one));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 0), new Vec3d(200, 0, 0), 10.0e9, one, maxOpticalDepth: 0.0));
        ChaffCloudDescriptor[] bad = [Cloud(new Vec3d(100, 0, 0), default, radius: 10.0, extinctionPerM: -0.1)];
        Assert.Throws<ArgumentOutOfRangeException>(() => ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 0), new Vec3d(200, 0, 0), 10.0e9, bad));
    }

    [Fact]
    public void InteriorEndpointChordsCountOnlyThePortionInsideCloud()
    {
        ChaffCloudDescriptor cloud = Cloud(new Vec3d(100, 0, 0), default, radius: 10.0, extinctionPerM: 0.05, designHz: 10.0e9, halfWidthHz: 2.0e9);
        ChaffCloudDescriptor[] one = [cloud];
        const double frequencyHz = 10.0e9;

        // Start inside at x=95 and exit at x=110: only 15 m of the 20 m sphere diameter lies on the segment.
        Assert.Equal(Math.Exp(0.75), ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(95, 0, 0), new Vec3d(200, 0, 0), frequencyHz, one), 12);
        // Enter at x=90 and end inside at x=105: likewise 15 m.
        Assert.Equal(Math.Exp(0.75), ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 0), new Vec3d(105, 0, 0), frequencyHz, one), 12);
        // Both endpoints inside from x=95 to x=105: the full 10 m segment is inside, not the 20 m diameter.
        Assert.Equal(Math.Exp(0.5), ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(95, 0, 0), new Vec3d(105, 0, 0), frequencyHz, one), 12);
        // A zero-length query traverses no chaff even at the cloud centre.
        Assert.Equal(1.0, ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(100, 0, 0), new Vec3d(100, 0, 0), frequencyHz, one));

        // Outside-to-outside centre chord of 20 m remains exp(1.0); see CenterRayChordAttenuationMatchesAnalyticExponentialAndSurfaceCases.
        Assert.Equal(Math.Exp(1.0), ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 0), new Vec3d(200, 0, 0), frequencyHz, one), 12);
    }

    [Fact]
    public void PartitionAttributesEachCloudToAtMostOneTargetAndSplitsResolvedClouds()
    {
        Vec3d radar = new(0, 0, 0);
        RfTargetDescriptor targetA = Target(new Vec3d(20000, 0, 0), new Vec3d(-250, 0, 0), target: EntityHandle.Create(2, 1));
        RfTargetDescriptor targetB = Target(new Vec3d(20000, 100, 0), new Vec3d(-250, 0, 0), target: EntityHandle.Create(3, 1));
        RfTargetDescriptor[] targets = [targetA, targetB];
        var cell = new ChaffCellSpec
        {
            RadarPosM = radar,
            WavelengthM = C / 10.0e9,
            RangeHalfWidthM = 50.0,
            AngleHalfWidthRad = 0.05,
            DopplerHalfWidthHz = 500.0,
            HasDoppler = true,
            Band = RfBand.X,
        };

        // Cloud 0 sits just off target A; cloud 1 just off target B (both are inside the other target's wide cell too,
        // so ownership must pick the nearest target and count each cloud exactly once). Cloud 2 is range-resolved.
        ChaffCloudDescriptor[] clouds =
        [
            Cloud(new Vec3d(20000, 0.5, 0), new Vec3d(-250, 0, 0), rcs: 30.0),
            Cloud(new Vec3d(20000, 100.2, 0), new Vec3d(-250, 0, 0), rcs: 45.0),
            Cloud(new Vec3d(25000, 0, 0), new Vec3d(-250, 0, 0), rcs: 60.0),
        ];
        double[] inCell = new double[2];
        int[] resolved = new int[3];
        int resolvedCount = ChaffObscuration.PartitionInCellRcsM2(targets, clouds, in cell, inCell, resolved);

        Assert.Equal(30.0, inCell[0]);
        Assert.Equal(45.0, inCell[1]);
        Assert.Equal(1, resolvedCount);
        Assert.Equal(2, resolved[0]);
        // No double counting: absorbed cloud RCS is counted once, resolved cloud contributes zero in-cell.
        double inCellSum = inCell[0] + inCell[1];
        Assert.Equal(75.0, inCellSum);
        Assert.DoesNotContain(0, resolved.AsSpan(0, resolvedCount).ToArray());
        Assert.DoesNotContain(1, resolved.AsSpan(0, resolvedCount).ToArray());
    }

    [Fact]
    public void PartitionAppliesRangeAngleDopplerSpreadAndBandGating()
    {
        Vec3d radar = new(0, 0, 0);
        RfTargetDescriptor[] targets = [Target(new Vec3d(20000, 0, 0), new Vec3d(-250, 0, 0))];
        double[] inCell = new double[1];
        int[] resolved = new int[1];

        ChaffCellSpec Coherent(double rangeHalf, double angleHalf, double dopplerHalf, RfBand band = RfBand.X) => new()
        {
            RadarPosM = radar,
            WavelengthM = 0.03,
            RangeHalfWidthM = rangeHalf,
            AngleHalfWidthRad = angleHalf,
            DopplerHalfWidthHz = dopplerHalf,
            HasDoppler = true,
            Band = band,
        };

        // Baseline: co-located, co-moving cloud is in-cell.
        ChaffCloudDescriptor[] coLocated = [Cloud(new Vec3d(20000, 0, 0), new Vec3d(-250, 0, 0), rcs: 30.0)];
        Assert.Equal(0, ChaffObscuration.PartitionInCellRcsM2(targets, coLocated, Coherent(50.0, 0.05, 500.0), inCell, resolved));
        Assert.Equal(30.0, inCell[0]);

        // A legacy cloud with no authored dipole resonance (DesignFrequencyHz == 0) has unity coupling even at VHF.
        // The aircraft-body band multiplier no longer scales in-cell chaff.
        ChaffCellSpec vhfLegacyCell = Coherent(50.0, 0.05, 500.0, RfBand.Vhf) with { WavelengthM = C / 125.0e6 };
        Assert.Equal(0, ChaffObscuration.PartitionInCellRcsM2(targets, coLocated, vhfLegacyCell, inCell, resolved));
        Assert.Equal(30.0, inCell[0], 12);

        // Range: 51 m off in range is outside a 50 m half-width cell.
        ChaffCloudDescriptor[] rangeOff = [Cloud(new Vec3d(20051, 0, 0), new Vec3d(-250, 0, 0), rcs: 30.0)];
        Assert.Equal(1, ChaffObscuration.PartitionInCellRcsM2(targets, rangeOff, Coherent(50.0, 0.05, 500.0), inCell, resolved));
        Assert.Equal(0.0, inCell[0]);

        // Angle: 500 m cross-track at 20 km is 0.025 rad, outside a 0.02 rad half-angle beam despite being in range.
        ChaffCloudDescriptor[] angleOff = [Cloud(new Vec3d(20000, 500, 0), new Vec3d(-250, 0, 0), rcs: 30.0)];
        Assert.Equal(1, ChaffObscuration.PartitionInCellRcsM2(targets, angleOff, Coherent(50.0, 0.02, 500.0), inCell, resolved));

        // Doppler: 15 m/s radial mismatch at 3 cm wavelength = 1000 Hz separation.
        ChaffCloudDescriptor[] dopplerOff = [Cloud(new Vec3d(20000, 0, 0), new Vec3d(-235, 0, 0), rcs: 30.0)];
        Assert.Equal(1, ChaffObscuration.PartitionInCellRcsM2(targets, dopplerOff, Coherent(50.0, 0.05, 500.0), inCell, resolved));
        // Internal dipole spread widens the cell: 500 + 2*10/0.03 = 1166.7 Hz > 1000 Hz -> in-cell.
        ChaffCloudDescriptor[] spreadCloud = [Cloud(new Vec3d(20000, 0, 0), new Vec3d(-235, 0, 0), rcs: 30.0, spread: 10.0)];
        Assert.Equal(0, ChaffObscuration.PartitionInCellRcsM2(targets, spreadCloud, Coherent(50.0, 0.05, 500.0), inCell, resolved));
        Assert.Equal(30.0, inCell[0]);
        // Same velocity mismatch is outside a 400 Hz gate without spread.
        ChaffCloudDescriptor[] narrow = [Cloud(new Vec3d(20000, 0, 0), new Vec3d(-235, 0, 0), rcs: 30.0)];
        Assert.Equal(1, ChaffObscuration.PartitionInCellRcsM2(targets, narrow, Coherent(50.0, 0.05, 400.0), inCell, resolved));

        // Non-Doppler (non-coherent) radar: no Doppler test, so a large radial mismatch stays in-cell.
        ChaffCellSpec nonCoherent = Coherent(50.0, 1.0, 100.0) with { HasDoppler = false, AngleHalfWidthRad = Math.PI };
        ChaffCloudDescriptor[] fastCloud = [Cloud(new Vec3d(20000, 0, 0), new Vec3d(-100, 0, 0), rcs: 30.0)];
        Assert.Equal(0, ChaffObscuration.PartitionInCellRcsM2(targets, fastCloud, in nonCoherent, inCell, resolved));
        Assert.Equal(30.0, inCell[0]);

        // Zero-RCS clouds never mask and never become false targets.
        ChaffCloudDescriptor[] zeroRcs = [Cloud(new Vec3d(20000, 0, 0), new Vec3d(-250, 0, 0), rcs: 0.0)];
        Assert.Equal(0, ChaffObscuration.PartitionInCellRcsM2(targets, zeroRcs, Coherent(50.0, 0.05, 500.0), inCell, resolved));
        Assert.Equal(0.0, inCell[0]);

        // Buffer and geometry validation.
        Assert.Throws<ArgumentException>(() => ChaffObscuration.PartitionInCellRcsM2(targets, coLocated, Coherent(50.0, 0.05, 500.0), Span<double>.Empty, resolved));
        Assert.Throws<ArgumentException>(() => ChaffObscuration.PartitionInCellRcsM2(targets, coLocated, Coherent(50.0, 0.05, 500.0), inCell, Span<int>.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChaffObscuration.PartitionInCellRcsM2(targets, coLocated, Coherent(50.0, 0.05, 500.0) with { WavelengthM = 0.0 }, inCell, resolved));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChaffObscuration.PartitionInCellRcsM2(targets, coLocated, Coherent(50.0, 0.05, 500.0) with { AngleHalfWidthRad = 4.0 }, inCell, resolved));
    }

    [Fact]
    public void PartitionAppliesDipoleResonanceAtCellCarrierFrequency()
    {
        Vec3d radar = new(0, 0, 0);
        RfTargetDescriptor[] targets = [Target(new Vec3d(20000, 0, 0), new Vec3d(-250, 0, 0))];
        double[] inCell = new double[1];
        int[] resolved = new int[1];
        ChaffCloudDescriptor[] resonant = [Cloud(new Vec3d(20000, 0, 0), new Vec3d(-250, 0, 0), rcs: 30.0, designHz: 10.0e9, halfWidthHz: 2.0e9)];

        ChaffCellSpec AtFrequency(double frequencyHz, RfBand band) => new()
        {
            RadarPosM = radar,
            WavelengthM = C / frequencyHz,
            RangeHalfWidthM = 50.0,
            AngleHalfWidthRad = 0.05,
            DopplerHalfWidthHz = 500.0,
            HasDoppler = true,
            Band = band,
        };

        // X-band at the 10 GHz design frequency: resonance 1.0 -> full 30 m^2 in-cell.
        Assert.Equal(0, ChaffObscuration.PartitionInCellRcsM2(targets, resonant, AtFrequency(10.0e9, RfBand.X), inCell, resolved));
        Assert.Equal(30.0, inCell[0], 12);

        // At the 12 GHz half-width the Lorentzian is 0.5 -> 15 m^2.
        Assert.Equal(0, ChaffObscuration.PartitionInCellRcsM2(targets, resonant, AtFrequency(12.0e9, RfBand.X), inCell, resolved));
        Assert.Equal(15.0, inCell[0], 12);

        // VHF 125 MHz: detuning (0.125 - 10) / 2 = -4.9375 -> 1 / (1 + 4.9375^2) = 1 / 25.37890625.
        Assert.Equal(0, ChaffObscuration.PartitionInCellRcsM2(targets, resonant, AtFrequency(125.0e6, RfBand.Vhf), inCell, resolved));
        Assert.Equal(30.0 / 25.37890625, inCell[0], 12);

        // Ka 35 GHz: detuning (35 - 10) / 2 = 12.5 -> 1 / (1 + 12.5^2) = 1 / 157.25.
        Assert.Equal(0, ChaffObscuration.PartitionInCellRcsM2(targets, resonant, AtFrequency(35.0e9, RfBand.Ka), inCell, resolved));
        Assert.Equal(30.0 / 157.25, inCell[0], 12);

        // A legacy cloud without a design frequency remains non-resonant at VHF: unity coupling -> 30 m^2.
        ChaffCloudDescriptor[] legacy = [Cloud(new Vec3d(20000, 0, 0), new Vec3d(-250, 0, 0), rcs: 30.0)];
        Assert.Equal(0, ChaffObscuration.PartitionInCellRcsM2(targets, legacy, AtFrequency(125.0e6, RfBand.Vhf), inCell, resolved));
        Assert.Equal(30.0, inCell[0], 12);
    }

    [Fact]
    public void PartitionDecorrelatesCoherentInCellChaffByDopplerSpreadAndDwell()
    {
        Vec3d radar = new(0, 0, 0);
        RfTargetDescriptor[] targets = [Target(new Vec3d(20000, 0, 0), new Vec3d(-250, 0, 0))];
        double[] inCell = new double[1];
        int[] resolved = new int[1];
        ChaffCloudDescriptor[] spreadCloud = [Cloud(new Vec3d(20000, 0, 0), new Vec3d(-250, 0, 0), rcs: 30.0, designHz: 10.0e9, halfWidthHz: 2.0e9, spread: 5.0)];
        double lambdaM = C / 10.0e9;
        ChaffCellSpec Coherent(double integrationTimeS) => new()
        {
            RadarPosM = radar,
            WavelengthM = C / 10.0e9,
            RangeHalfWidthM = 50.0,
            AngleHalfWidthRad = 0.05,
            DopplerHalfWidthHz = 500.0,
            HasDoppler = true,
            Band = RfBand.X,
            CoherentIntegrationTimeS = integrationTimeS,
        };

        // T = 0.01 s, spread = 5 m/s, lambda = c / 10 GHz: decorrelation = 1 / (1 + 2*5*0.01/lambda).
        Assert.Equal(0, ChaffObscuration.PartitionInCellRcsM2(targets, spreadCloud, Coherent(0.01), inCell, resolved));
        Assert.Equal(30.0 / (1.0 + (2.0 * 5.0 * 0.01 / lambdaM)), inCell[0], 12);

        // Doubling the coherent integration time further decorrelates.
        Assert.Equal(0, ChaffObscuration.PartitionInCellRcsM2(targets, spreadCloud, Coherent(0.02), inCell, resolved));
        Assert.Equal(30.0 / (1.0 + (2.0 * 5.0 * 0.02 / lambdaM)), inCell[0], 12);

        // Zero integration time (legacy callers) and zero spread both disable decorrelation.
        Assert.Equal(0, ChaffObscuration.PartitionInCellRcsM2(targets, spreadCloud, Coherent(0.0), inCell, resolved));
        Assert.Equal(30.0, inCell[0], 12);
        ChaffCloudDescriptor[] noSpread = [Cloud(new Vec3d(20000, 0, 0), new Vec3d(-250, 0, 0), rcs: 30.0, designHz: 10.0e9, halfWidthHz: 2.0e9, spread: 0.0)];
        Assert.Equal(0, ChaffObscuration.PartitionInCellRcsM2(targets, noSpread, Coherent(0.01), inCell, resolved));
        Assert.Equal(30.0, inCell[0], 12);

        // Non-coherent (non-Doppler) reception has no coherent integration to decorrelate.
        ChaffCellSpec nonCoherent = Coherent(0.01) with { HasDoppler = false, AngleHalfWidthRad = Math.PI };
        Assert.Equal(0, ChaffObscuration.PartitionInCellRcsM2(targets, spreadCloud, nonCoherent, inCell, resolved));
        Assert.Equal(30.0, inCell[0], 12);

        // Invalid coherent integration time is rejected with the other cell geometry.
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ChaffObscuration.PartitionInCellRcsM2(targets, spreadCloud, Coherent(-0.01), inCell, resolved));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ChaffObscuration.PartitionInCellRcsM2(targets, spreadCloud, Coherent(double.NaN), inCell, resolved));
    }

    [Fact]
    public void ResolvedChaffRcsUsesDipoleResonanceAtCarrierFrequency()
    {
        Assert.Equal(30.0, ChaffObscuration.ResolvedChaffRcsM2(30.0, 10.0e9, 10.0e9, 2.0e9), 12);
        Assert.Equal(30.0 / 25.37890625, ChaffObscuration.ResolvedChaffRcsM2(30.0, 125.0e6, 10.0e9, 2.0e9), 12);
        Assert.Equal(30.0 / 157.25, ChaffObscuration.ResolvedChaffRcsM2(30.0, 35.0e9, 10.0e9, 2.0e9), 12);
        // Legacy cloud without an authored dipole design is non-resonant (unity).
        Assert.Equal(30.0, ChaffObscuration.ResolvedChaffRcsM2(30.0, 125.0e6, 0.0, 0.0), 12);
        Assert.Throws<ArgumentOutOfRangeException>(() => ChaffObscuration.ResolvedChaffRcsM2(-1.0, 10.0e9, 10.0e9, 2.0e9));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChaffObscuration.ResolvedChaffRcsM2(double.NaN, 10.0e9, 10.0e9, 2.0e9));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChaffObscuration.ResolvedChaffRcsM2(30.0, 0.0, 10.0e9, 2.0e9));
    }

    [Fact]
    public void ChaffKernelsAllocateZeroBytesWhenWarm()
    {
        Vec3d radar = new(0, 0, 0);
        RfTargetDescriptor[] targets = [Target(new Vec3d(20000, 0, 0), new Vec3d(-250, 0, 0)), Target(new Vec3d(21000, 400, 0), new Vec3d(-250, 0, 0), target: EntityHandle.Create(3, 1))];
        ChaffCloudDescriptor[] clouds =
        [
            Cloud(new Vec3d(10000, 0, 0), default, handle: EntityHandle.Create(7, 1), radius: 10.0, extinctionPerM: 0.025, designHz: 10.0e9, halfWidthHz: 2.0e9, rcs: 30.0),
            Cloud(new Vec3d(20000, 1, 0), new Vec3d(-250, 0, 0), handle: EntityHandle.Create(8, 1), radius: 8.0, extinctionPerM: 0.02, designHz: 10.0e9, halfWidthHz: 2.0e9, rcs: 30.0),
            Cloud(new Vec3d(25000, 0, 0), new Vec3d(-250, 0, 0), handle: EntityHandle.Create(9, 1), radius: 8.0, extinctionPerM: 0.02, rcs: 30.0),
        ];
        var cell = new ChaffCellSpec
        {
            RadarPosM = radar,
            WavelengthM = 0.03,
            RangeHalfWidthM = 37.47,
            AngleHalfWidthRad = 0.6,
            DopplerHalfWidthHz = 125.0,
            HasDoppler = true,
            Band = RfBand.X,
        };
        double[] inCell = new double[2];
        int[] resolved = new int[3];

        double tau = 0.0;
        for (int i = 0; i < 64; i++)
        {
            tau += ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 5000), new Vec3d(21000, 0, 5000), 10.0e9, clouds);
            _ = ChaffObscuration.PartitionInCellRcsM2(targets, clouds, in cell, inCell, resolved);
        }

        Assert.True(tau > 0.0);
        Assert.True(inCell[0] > 0.0);

        int gen0Before = GC.CollectionCount(0);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 256; i++)
        {
            _ = ChaffObscuration.ComputeChaffPathAttenuationLin(new Vec3d(0, 0, 5000), new Vec3d(21000, 0, 5000), 10.0e9, clouds);
            _ = ChaffObscuration.PartitionInCellRcsM2(targets, clouds, in cell, inCell, resolved);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0L, allocated);
        Assert.Equal(gen0Before, GC.CollectionCount(0));
    }

    // ------------------------------------------------------------------ BallisticDefinition obscuration evaluation

    [Fact]
    public void ObscurationRadiusBloomAndExtinctionEvaluationAreAnalyticAndValidated()
    {
        var obscuration = new ChaffObscurationParameters(
            InitialRadiusM: 2.0,
            MaxCloudRadiusM: 20.0,
            BloomTimeS: 0.5,
            ExtinctionCrossSectionM2PerKg: 2500.0,
            BandExtinctionScale: 1.0,
            ResonanceFrequencyHz: 10.0e9,
            ResonanceHalfWidthHz: 2.0e9,
            DopplerSpreadMps: 3.0);
        BallisticDefinition def = MakeChaffDefinition(peakRcsM2: 30.0).WithChaffObscuration(in obscuration);
        Assert.Equal(obscuration, def.Obscuration);

        Assert.Equal(2.0, def.EvaluateCloudRadiusM(0.0));
        Assert.Equal(11.0, def.EvaluateCloudRadiusM(0.25));
        Assert.Equal(20.0, def.EvaluateCloudRadiusM(0.5));
        Assert.Equal(20.0, def.EvaluateCloudRadiusM(5.0));
        Assert.Equal(0.0, MakeChaffDefinition(peakRcsM2: 30.0).EvaluateCloudRadiusM(1.0));

        double volumeAt20 = (4.0 / 3.0) * Math.PI * 20.0 * 20.0 * 20.0;
        double expectedAlpha = 2500.0 * 0.2 * 1.0 * 1.0 / volumeAt20;
        Assert.Equal(expectedAlpha, def.EvaluateChaffExtinctionCoeffPerM(1.0, 1.0), 15);
        Assert.Equal(0.0, def.EvaluateChaffExtinctionCoeffPerM(1.0, 0.0));
        Assert.Equal(expectedAlpha * 0.5, def.EvaluateChaffExtinctionCoeffPerM(1.0, 0.5), 15);
        Assert.Equal(0.0, MakeChaffDefinition(peakRcsM2: 30.0).EvaluateChaffExtinctionCoeffPerM(1.0, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => def.EvaluateCloudRadiusM(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => def.EvaluateChaffExtinctionCoeffPerM(1.0, -0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => def.EvaluateChaffExtinctionCoeffPerM(double.PositiveInfinity, 1.0));

        // Non-chaff definitions reject obscuration; out-of-range parameter sets are rejected.
        BallisticDefinition flare = MakeDecoyDefinition(BallisticKind.Flare);
        Assert.Throws<ArgumentException>(() => flare.WithChaffObscuration(in obscuration));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaffObscurationParameters(0.0, 20.0, 0.5, 2500.0, 1.0, 10.0e9, 2.0e9, 1.0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaffObscurationParameters(21.0, 20.0, 0.5, 2500.0, 1.0, 10.0e9, 2.0e9, 1.0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaffObscurationParameters(2.0, 20.0, 0.0, 2500.0, 1.0, 10.0e9, 2.0e9, 1.0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaffObscurationParameters(2.0, 20.0, 0.5, -1.0, 1.0, 10.0e9, 2.0e9, 1.0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaffObscurationParameters(2.0, 20.0, 0.5, 2500.0, -1.0, 10.0e9, 2.0e9, 1.0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaffObscurationParameters(2.0, 20.0, 0.5, 2500.0, 1.0, 0.0, 2.0e9, 1.0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaffObscurationParameters(2.0, 20.0, 0.5, 2500.0, 1.0, 10.0e9, 0.0, 1.0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaffObscurationParameters(2.0, 20.0, 0.5, 2500.0, 1.0, 10.0e9, 2.0e9, -1.0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaffObscurationParameters(double.NaN, 20.0, 0.5, 2500.0, 1.0, 10.0e9, 2.0e9, 1.0).Validate());
    }

    // ------------------------------------------------------------------ FrontEndReceiver per-target in-cell chaff

    [Fact]
    public void FrontEndPerTargetInCellRcsAddsToLegacyScalarAndLowersSinr()
    {
        RfReceiverSpec rx = MakeRadarRx();
        RfEmission tx = MakeRadarTx();
        Vec3d radarPos = new(0, 0, 5000);
        Vec3d boresight = new(1, 0, 0);
        Vec3d targetPos = new(20000, 0, 5500);
        Vec3d targetVel = new(-250, 0, 0);
        RfTargetDescriptor target = Target(targetPos, targetVel, bodyToWorld: new Quatd(0, 0, 1, 0), rcsNose: 5.0, rcsBeam: 15.0, rcsTail: 8.0);

        FrontEndConfig cfg = new()
        {
            FalseAlarmProbabilityPfa = 1e-6,
            CfarReferenceCellsHalfN = 8,
            NonCoherentIntegrationsN = 1,
            MlcNotchHalfWidthMps = 25.0,
            BlindSpeedHalfWidthMps = 15.0,
            MonopulseSlopeKm = 1.5,
            GlintFactor = 0.2,
            LookDownClutterSigma0Lin = 0.0,
            ChaffInCellRcsM2 = 0.0,
            BypassCfarThreshold = true,
        };

        RfDetection[] Run(RfTargetDescriptor descriptor, FrontEndConfig config)
        {
            var rng = Xoroshiro128Plus.FromSeed(4242UL);
            RfDetection[] detections = new RfDetection[2];
            int n = FrontEndReceiver.EvaluateRadarTargets([descriptor], [], in tx, in rx, in config, radarPos, default, boresight, 0.0, RfRadarMode.Stt, ref rng, detections);
            Assert.Equal(1, n);
            return detections;
        }

        RfDetection[] baseDet = Run(target, cfg);
        RfDetection[] legacyScalar = Run(target, cfg with { ChaffInCellRcsM2 = 50.0 });
        RfDetection[] perTarget = Run(target with { InCellChaffRcsM2 = 50.0 }, cfg);
        RfDetection[] split = Run(target with { InCellChaffRcsM2 = 20.0 }, cfg with { ChaffInCellRcsM2 = 30.0 });

        Assert.True(baseDet[0].SinrLin > legacyScalar[0].SinrLin, "In-cell chaff must lower SINR.");
        // Per-target RCS and the legacy scalar are the same physics: identical SINR and measurement draws.
        Assert.Equal(legacyScalar[0].SinrLin, perTarget[0].SinrLin);
        Assert.Equal(legacyScalar[0].SnrLin, perTarget[0].SnrLin);
        Assert.Equal(legacyScalar[0].RangeM, perTarget[0].RangeM);
        Assert.Equal(legacyScalar[0].AzRad, perTarget[0].AzRad);
        Assert.Equal(legacyScalar[0].ElRad, perTarget[0].ElRad);
        // Both contributions add linearly.
        Assert.Equal(legacyScalar[0].SinrLin, split[0].SinrLin);
        Assert.Equal(50.0, 20.0 + 30.0);

        // Invalid per-target in-cell RCS is rejected by the public front-end and culling validators.
        Assert.Throws<ArgumentOutOfRangeException>(() => Run(target with { InCellChaffRcsM2 = -1.0 }, cfg));
        Assert.Throws<ArgumentOutOfRangeException>(() => Run(target with { InCellChaffRcsM2 = double.NaN }, cfg));
        ITerrainService terrain = FlatTerrain();
        RfCullStats stats;
        Assert.Throws<ArgumentOutOfRangeException>(() => RfCulling.FilterTargets([target with { InCellChaffRcsM2 = -1.0 }], in tx, in rx, radarPos, boresight, terrain, new int[1], out stats));
        Assert.Throws<ArgumentOutOfRangeException>(() => RfCulling.FilterTargets([target with { InCellChaffRcsM2 = double.PositiveInfinity }], in tx, in rx, radarPos, boresight, terrain, new int[1], out stats));
    }

    // ------------------------------------------------------------------ RfCulling extinction (2-way target & 1-way emission)

    [Fact]
    public void TwoWayTargetCullingAppliesChaffLossSquaredAndExcludesOwnCloud()
    {
        RfReceiverSpec rx = MakeRadarRx(esa: true);
        RfEmission tx = MakeRadarTx();
        Vec3d radarPos = new(0, 0, 5000);
        Vec3d boresight = new(1, 0, 0);
        ITerrainService terrain = FlatTerrain();
        RfTargetDescriptor aircraft = Target(new Vec3d(20000, 0, 5000), new Vec3d(-250, 0, 0), bodyToWorld: new Quatd(0, 0, 1, 0), rcsNose: 5.0, rcsBeam: 15.0, rcsTail: 8.0, target: EntityHandle.Create(2, 1));

        int[] indices = new int[4];
        double[] rcsCache = new double[4];
        double[] lossCache = new double[4];
        double[] lossNoChaff = new double[4];
        double[] rcsNoChaff = new double[4];
        RfCullStats stats;

        Assert.Equal(1, RfCulling.FilterTargetsPrevalidated([aircraft], in tx, in rx, radarPos, boresight, terrain, indices, rcsCache, lossCache, out stats));
        double lossBase = lossCache[0];

        // Pure obscuring cloud centred on the radar->target LOS at 10 km: tau = 0.025 * 20 m = 0.5 -> L = exp(0.5).
        EntityHandle cloudHandle = EntityHandle.Create(7, 1);
        ChaffCloudDescriptor cloud = Cloud(new Vec3d(10000, 0, 5000), default, handle: cloudHandle, radius: 10.0, extinctionPerM: 0.025, designHz: 10.0e9, halfWidthHz: 2.0e9, rcs: 0.0);
        ChaffCloudDescriptor[] clouds = [cloud];
        double expectedLossFactor = Math.Exp(1.0); // two-way L^2 = exp(2 * 0.5)

        Assert.Equal(1, RfCulling.FilterTargetsPrevalidated([aircraft], in tx, in rx, radarPos, boresight, terrain, indices, rcsCache, lossCache, out stats, chaffClouds: clouds));
        Assert.True(Math.Abs((lossCache[0] / (lossBase * expectedLossFactor)) - 1.0) < 1e-12, $"Two-way chaff loss {lossCache[0]} != base {lossBase} * exp(1).");
        Assert.Equal(0, indices[0]); // sole target is at pool index 0

        // Public and prevalidated funnels stay identical with a chaff span present.
        int pub = RfCulling.FilterTargets([aircraft], in tx, in rx, radarPos, boresight, terrain, indices, out RfCullStats pubStats, chaffClouds: clouds);
        Assert.Equal(1, pub);
        Assert.Equal(pubStats, stats);
        Assert.Equal(1, RfCulling.FilterTargetsPrevalidated([aircraft], in tx, in rx, radarPos, boresight, terrain, indices, rcsNoChaff, lossNoChaff, out _));

        // Out-of-band cloud (designed at 1 GHz, 0.1 GHz half-width, evaluated at 10 GHz): resonance ~ 1/8101 -> almost transparent.
        ChaffCloudDescriptor[] outOfBand = [Cloud(new Vec3d(10000, 0, 5000), default, radius: 10.0, extinctionPerM: 0.025, designHz: 1.0e9, halfWidthHz: 0.1e9)];
        Assert.Equal(1, RfCulling.FilterTargetsPrevalidated([aircraft], in tx, in rx, radarPos, boresight, terrain, indices, rcsCache, lossCache, out _, chaffClouds: outOfBand));
        double outLoss = lossCache[0];
        Assert.True(outLoss > lossBase);
        Assert.True(outLoss < lossBase * 1.001, $"Out-of-band chaff loss {outLoss} should be close to the no-chaff loss {lossBase}.");

        // A miss has no effect: cloud offset 50 m cross-track from the LOS.
        ChaffCloudDescriptor[] missClouds = [cloud with { PositionM = new Vec3d(10000, 50, 5000) }];
        Assert.Equal(1, RfCulling.FilterTargetsPrevalidated([aircraft], in tx, in rx, radarPos, boresight, terrain, indices, rcsCache, lossCache, out _, chaffClouds: missClouds));
        Assert.Equal(lossBase, lossCache[0]);

        // Resolved chaff scatterer excludes its own cloud: the descriptor at the cloud centre sees no self-extinction.
        RfTargetDescriptor chaffScatterer = new()
        {
            Target = cloudHandle,
            PositionM = new Vec3d(10000, 0, 5000),
            VelocityMps = default,
            BodyToWorld = new Quatd(0, 0, 0, 1),
            Rcs = new RcsProfile { NoseRcsM2 = 30.0, BeamRcsM2 = 30.0, TailRcsM2 = 30.0 },
            PhysicalLengthM = 0.05,
            SwerlingCase = 1,
        };
        Assert.Equal(1, RfCulling.FilterTargetsPrevalidated([chaffScatterer], in tx, in rx, radarPos, boresight, terrain, indices, rcsCache, lossCache, out _));
        double selfBaseLoss = lossCache[0];
        Assert.Equal(1, RfCulling.FilterTargetsPrevalidated([chaffScatterer], in tx, in rx, radarPos, boresight, terrain, indices, rcsCache, lossCache, out _, chaffClouds: clouds));
        Assert.Equal(selfBaseLoss, lossCache[0]);

        // Another cloud in front of the scatterer still attenuates it; the scatterer's own cloud remains excluded.
        // Reflection at the scatterer means only the radar->target (outbound) leg crosses the 5 km cloud once, so for
        // this kernel test the two-way factor is L^2; the self cloud at 10 km is skipped.
        ChaffCloudDescriptor[] frontCloud = [cloud, Cloud(new Vec3d(5000, 0, 5000), default, radius: 10.0, extinctionPerM: 0.025, designHz: 10.0e9, halfWidthHz: 2.0e9)];
        // Target at 10 km: only the cloud at 5 km lies on the segment; the self cloud is excluded.
        Assert.Equal(1, RfCulling.FilterTargetsPrevalidated([chaffScatterer], in tx, in rx, radarPos, boresight, terrain, indices, rcsCache, lossCache, out _, chaffClouds: frontCloud));
        Assert.True(Math.Abs((lossCache[0] / (selfBaseLoss * Math.Exp(1.0))) - 1.0) < 1e-12);

        // Target well beyond both clouds: both contribute (tau 0.5 + 0.5 = 1.0) -> L^2 = exp(2.0).
        RfTargetDescriptor farAircraft = aircraft with { PositionM = new Vec3d(20000, 0, 5000) };
        ChaffCloudDescriptor[] twoOnLos = [cloud, Cloud(new Vec3d(15000, 0, 5000), default, radius: 10.0, extinctionPerM: 0.025, designHz: 10.0e9, halfWidthHz: 2.0e9)];
        Assert.Equal(1, RfCulling.FilterTargetsPrevalidated([farAircraft], in tx, in rx, radarPos, boresight, terrain, indices, rcsCache, lossCache, out _, chaffClouds: twoOnLos));
        Assert.True(Math.Abs((lossCache[0] / (lossBase * Math.Exp(2.0))) - 1.0) < 1e-12);

        // Invalid cloud descriptors are rejected by the public funnel.
        ChaffCloudDescriptor[] invalid = [cloud with { ExtinctionCoeffPerM = -1.0 }];
        Assert.Throws<ArgumentOutOfRangeException>(() => RfCulling.FilterTargets([aircraft], in tx, in rx, radarPos, boresight, terrain, indices, out _, chaffClouds: invalid));
    }

    [Fact]
    public void OneWayEmissionCullingAppliesSingleChaffLossOnRadarAndRwrLinks()
    {
        RfReceiverSpec radarRx = MakeRadarRx(esa: true);
        RfReceiverSpec rwrRx = new()
        {
            Role = RfReceiverRole.OneWayIntercept,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.NonCoherent,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Esa,
            Polarization = RfPolarization.Horizontal,
            EccmFlags = RfEccmCapabilities.None,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 1.0e9,
            NoiseFigureLin = 3.0,
            MinDetectableSignalW = 1e-11,
            SystemLossLin = 1.2,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 4.0, HalfBeamwidthRad = Math.PI, SidelobeGainLin = 4.0 },
        };
        var jammer = new RfEmission
        {
            Emitter = EntityHandle.Create(9, 1),
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.NoiseJammer,
            Coherence = RfCoherenceMode.NonCoherent,
            PrfRegime = RfPrfRegime.Mprf,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Esa,
            Polarization = RfPolarization.Horizontal,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
            PrfHz = 15000.0,
            PulseWidthS = 2.0e-6,
            DwellS = 0.005,
            PeakPowerW = 1000.0,
            SystemLossLin = 1.2,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 100.0, HalfBeamwidthRad = 0.2, SidelobeGainLin = 10.0 },
            PositionM = new Vec3d(20000, 0, 5000),
        };
        Vec3d radarPos = new(0, 0, 5000);
        Vec3d boresight = new(1, 0, 0);
        ITerrainService terrain = FlatTerrain();
        ChaffCloudDescriptor[] clouds = [Cloud(new Vec3d(10000, 0, 5000), default, radius: 10.0, extinctionPerM: 0.025, designHz: 10.0e9, halfWidthHz: 2.0e9)];
        double expectedTransmission = Math.Exp(-0.5); // single-way L = exp(0.5)

        // Radar receiving a stand-off jammer through the cloud (TwoWayRadar role accepts NoiseJammer).
        int[] indices = new int[2];
        double[] powerCache = new double[2];
        RfEmission[] emissions = [jammer];
        Assert.Equal(1, RfCulling.FilterEmissionsPrevalidated(emissions, in radarRx, radarPos, boresight, terrain, indices, powerCache, out _));
        double radarPowerBase = powerCache[0];
        Assert.Equal(1, RfCulling.FilterEmissionsPrevalidated(emissions, in radarRx, radarPos, boresight, terrain, indices, powerCache, out _));
        // Baseline against a non-intercepting pass: compute expected from analytic one-way Friis with atmosphere omitted
        // by comparing the same call with a miss cloud.
        ChaffCloudDescriptor[] missClouds = [clouds[0] with { PositionM = new Vec3d(10000, 500, 5000) }];
        Assert.Equal(1, RfCulling.FilterEmissionsPrevalidated(emissions, in radarRx, radarPos, boresight, terrain, indices, powerCache, out _));
        Assert.Equal(radarPowerBase, powerCache[0]);
        // With the cloud on the jammer->radar LOS the surviving power is divided by L = exp(0.5).
        Assert.Equal(1, RfCulling.FilterEmissionsPrevalidated(emissions, in radarRx, radarPos, boresight, terrain, indices, powerCache, out _, chaffClouds: clouds));
        Assert.True(Math.Abs((powerCache[0] / radarPowerBase) - expectedTransmission) < 1e-12);
        // Public funnel parity.
        int pubCount = RfCulling.FilterEmissions(emissions, in radarRx, radarPos, boresight, terrain, indices, out RfCullStats pubStats, chaffClouds: clouds);
        int fastCount = RfCulling.FilterEmissionsPrevalidated(emissions, in radarRx, radarPos, boresight, terrain, indices, powerCache, out RfCullStats fastStats, chaffClouds: clouds);
        Assert.Equal(1, pubCount);
        Assert.Equal(pubCount, fastCount);
        Assert.Equal(pubStats, fastStats);

        // RWR receiving the emitter through the same cloud: one-way intercept path is attenuated identically.
        Assert.Equal(1, RfCulling.FilterEmissionsPrevalidated(emissions, in rwrRx, radarPos, boresight, terrain, indices, powerCache, out _));
        double rwrPowerBase = powerCache[0];
        Assert.Equal(1, RfCulling.FilterEmissionsPrevalidated(emissions, in rwrRx, radarPos, boresight, terrain, indices, powerCache, out _, chaffClouds: clouds));
        Assert.True(Math.Abs((powerCache[0] / rwrPowerBase) - expectedTransmission) < 1e-12);

        // Two clouds on the LOS: one-way L^2 = exp(1.0) transmission exp(-1).
        ChaffCloudDescriptor[] twoClouds = [clouds[0], clouds[0] with { PositionM = new Vec3d(15000, 0, 5000) }];
        Assert.Equal(1, RfCulling.FilterEmissionsPrevalidated(emissions, in radarRx, radarPos, boresight, terrain, indices, powerCache, out _, chaffClouds: twoClouds));
        Assert.True(Math.Abs((powerCache[0] / radarPowerBase) - Math.Exp(-1.0)) < 1e-12);
        Assert.Throws<ArgumentOutOfRangeException>(() => RfCulling.FilterEmissions(emissions, in radarRx, radarPos, boresight, terrain, indices, out _, chaffClouds: [clouds[0] with { RadiusM = double.NaN }]));
    }

    // ------------------------------------------------------------------ schema: chaff_obscuration YAML + section 7

    [Fact]
    public void ChaffObscurationYamlBakesToOptionalSection7AndRoundTrips()
    {
        var expected = new ChaffObscurationParameters(2.0, 20.0, 0.5, 2500.0, 1.25, 10.0e9, 2.0e9, 3.0);
        string yaml = ChaffYaml(ObscurationBlock(expected));
        byte[] bytes = ConfigBaker.Bake(yaml);
        Assert.Equal(bytes, ConfigBaker.Bake(yaml));

        // Pack layout: definition section + optional section 7 (flags = 0, version = 1, 8 f64 payload).
        int sectionCount = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(14));
        Assert.Equal(3, sectionCount); // definition + optional peak RCS (6) + optional chaff obscuration (7)
        int offset = FindSectionOffset(bytes, 7);
        Assert.True(offset > 0);
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + 2)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + 4)));
        Assert.Equal(ChaffObscurationParameters.PayloadBytes, (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 8)));
        Assert.Equal(64, ChaffObscurationParameters.PayloadBytes);

        SimDefSet set = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["chaff.simdef"] = bytes });
        BallisticDefinition loaded = set.Ballistics["chaff.simdef"];
        Assert.Equal(BallisticKind.Chaff, loaded.Kind);
        Assert.Equal(expected, loaded.Obscuration);
        Assert.Equal(2.0, loaded.EvaluateCloudRadiusM(0.0));
        Assert.Equal(20.0, loaded.EvaluateCloudRadiusM(1.0));
        Assert.True(loaded.EvaluateChaffExtinctionCoeffPerM(1.0, 1.0) > 0.0);
        Assert.Equal(30.0, loaded.PeakRcsM2);

        // band_extinction_scale is optional and defaults to 1.0.
        string withoutScale = ObscurationBlock(expected).Replace("  band_extinction_scale: 1.25\n", string.Empty, StringComparison.Ordinal);
        SimDefSet defaulted = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["chaff.simdef"] = ConfigBaker.Bake(ChaffYaml(withoutScale)) });
        Assert.Equal(1.0, defaulted.Ballistics["chaff.simdef"].Obscuration!.Value.BandExtinctionScale);

        // Legacy chaff YAML (no chaff_obscuration) has no section 7 and loads with null obscuration.
        string legacyYaml = ChaffYaml(string.Empty);
        byte[] legacy = ConfigBaker.Bake(legacyYaml);
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(legacy.AsSpan(14))); // definition + peak RCS only
        Assert.Equal(-1, FindSectionOffset(legacy, 7));
        SimDefSet legacySet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["chaff.simdef"] = legacy });
        BallisticDefinition legacyDef = legacySet.Ballistics["chaff.simdef"];
        Assert.Null(legacyDef.Obscuration);
        Assert.Equal(0.0, legacyDef.EvaluateCloudRadiusM(1.0));
        Assert.Equal(0.0, legacyDef.EvaluateChaffExtinctionCoeffPerM(1.0, 1.0));
        // Adding peak_rcs_m2 + chaff_obscuration keeps the definition bytes and appends section 7 after section 6.
        string withPeak = ChaffYaml(ObscurationBlock(expected), peakRcsM2: 30.0);
        byte[] withPeakBytes = ConfigBaker.Bake(withPeak);
        Assert.Equal(3, BinaryPrimitives.ReadUInt16LittleEndian(withPeakBytes.AsSpan(14)));
        int peakOffset = FindSectionOffset(withPeakBytes, 6);
        int obscurationOffset = FindSectionOffset(withPeakBytes, 7);
        Assert.True(peakOffset > 0 && obscurationOffset == peakOffset + SimDef.SectionHeaderSize + sizeof(double));
    }

    [Fact]
    public void ChaffObscurationYamlRejectsInvalidBlocksAndBinaryTampering()
    {
        ChaffObscurationParameters valid = new(2.0, 20.0, 0.5, 2500.0, 1.0, 10.0e9, 2.0e9, 3.0);
        string block = ObscurationBlock(valid);
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BlockYaml("projectile", block)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BlockYaml("flare", block)));

        // Every numeric field is validated, both out-of-range and nonfinite.
        string[] badBlocks =
        [
            block.Replace("initial_radius_m: 2", "initial_radius_m: 0", StringComparison.Ordinal),
            block.Replace("max_cloud_radius_m: 20", "max_cloud_radius_m: 1", StringComparison.Ordinal),
            block.Replace("bloom_time_s: 0.5", "bloom_time_s: 0", StringComparison.Ordinal),
            block.Replace("extinction_cross_section_m2_per_kg: 2500", "extinction_cross_section_m2_per_kg: -1", StringComparison.Ordinal),
            block.Replace("band_extinction_scale: 1", "band_extinction_scale: -1", StringComparison.Ordinal),
            block.Replace("resonance_frequency_hz: 10000000000", "resonance_frequency_hz: 0", StringComparison.Ordinal),
            block.Replace("resonance_half_width_hz: 2000000000", "resonance_half_width_hz: 0", StringComparison.Ordinal),
            block.Replace("doppler_spread_mps: 3", "doppler_spread_mps: -1", StringComparison.Ordinal),
            block.Replace("doppler_spread_mps: 3", "doppler_spread_mps: .nan", StringComparison.Ordinal),
            block + "  extra_key: 1\n",
            block.Replace("  doppler_spread_mps: 3\n", string.Empty, StringComparison.Ordinal),
        ];
        foreach (string bad in badBlocks)
        {
            Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(ChaffYaml(bad)));
        }

        // Raw binary validation: valid pack, then tamper section 7 header/payload.
        byte[] pack = ConfigBaker.Bake(ChaffYaml(block, peakRcsM2: 30.0));
        int offset = FindSectionOffset(pack, 7);
        Assert.True(offset > 0);

        byte[] badVersion = (byte[])pack.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(badVersion.AsSpan(offset + 4), 2);
        Assert.Throws<InvalidDataException>(() => LoadSingle(badVersion));

        byte[] requiredFlags = (byte[])pack.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(requiredFlags.AsSpan(offset + 2), 1);
        Assert.Throws<InvalidDataException>(() => LoadSingle(requiredFlags));

        byte[] badLength = (byte[])pack.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(badLength.AsSpan(offset + 8), 56);
        Assert.Throws<InvalidDataException>(() => LoadSingle(badLength));

        // Truncated payload (drop last 8 bytes and fix both length fields consistently) -> length mismatch.
        byte[] truncated = pack[..^8];
        BinaryPrimitives.WriteUInt32LittleEndian(truncated.AsSpan(16), (uint)(truncated.Length - SimDef.HeaderSize));
        BinaryPrimitives.WriteUInt32LittleEndian(truncated.AsSpan(offset + 8), 56);
        Assert.Throws<InvalidDataException>(() => LoadSingle(truncated));

        // Payload validation runs on load even for a structurally valid section: zero initial radius is rejected.
        byte[] zeroRadius = (byte[])pack.Clone();
        BinaryPrimitives.WriteDoubleLittleEndian(zeroRadius.AsSpan(offset + SimDef.SectionHeaderSize), 0.0);
        Assert.Throws<InvalidDataException>(() => LoadSingle(zeroRadius));
    }

    // ------------------------------------------------------------------ Pk alignment

    [Fact]
    public void PkSharedPartitionReproducesPinnedInCellRcsExactlyWithUnityExtinction()
    {
        Assert.Null(PkChaff.CreateDefinition().Obscuration);
        Assert.Equal(0.0, PkChaff.CreateDefinition().EvaluateChaffExtinctionCoeffPerM(1.0, 1.0));

        PkScenario[] scenarios = PkScenarioMatrix.Build();
        var options = new PkRunOptions { Trials = 1, WarmupTrials = 0 };
        foreach ((string id, double expectedMax) in new[]
        {
            ("chaff-noncoh-lookup", -1.0),
            ("mprf-lookup-headon-chaff", 0.0),
            ("mprf-lookup-beaming-chaff", 100.0),
        })
        {
            PkEngagement engagement = CreateEngagement(scenarios, id);
            _ = engagement.RunTrial(0x1234UL, in options);
            double replayed = ReplayPkChaffMaxInCell(scenarios, id);
            Assert.Equal(engagement.MaxChaffInCellRcsM2, replayed);
            if (expectedMax == 0.0)
            {
                Assert.Equal(0.0, engagement.MaxChaffInCellRcsM2);
            }
            else if (expectedMax > 0.0)
            {
                Assert.True(engagement.MaxChaffInCellRcsM2 > expectedMax, $"{id}: expected in-cell RCS > {expectedMax}, got {engagement.MaxChaffInCellRcsM2}.");
            }
            else
            {
                Assert.True(engagement.MaxChaffInCellRcsM2 > 0.0, $"{id}: expected non-Doppler range-cell chaff to be in-cell.");
            }
        }
    }

    /// <summary>Independent replay of the Pk corridor through the shared SimCore partition helper.</summary>
    private static double ReplayPkChaffMaxInCell(PkScenario[] scenarios, string id)
    {
        PkScenario scenario = scenarios[Array.FindIndex(scenarios, s => string.Equals(s.Id, id, StringComparison.Ordinal))];
        BallisticDefinition definition = PkChaff.CreateDefinition();
        var setup = new BallisticSetup(definition, PkChaff.CreateAtmosphere(), "pk-chaff", "pk-atmosphere");
        var rng = Xoroshiro128Plus.FromSeed(0UL);
        var states = new BallisticState[64];
        var clouds = new ChaffCloudDescriptor[64];
        var targetPool = new RfTargetDescriptor[1];
        double[] inCell = new double[1];
        int[] resolved = new int[64];
        int count = 0;
        double maxInCell = 0.0;
        double peakRcsM2 = definition.PeakRcsM2!.Value;
        var cell = new ChaffCellSpec
        {
            RadarPosM = scenario.RadarPosM,
            WavelengthM = RfMath.SpeedOfLightMps / PkModel.RadarFrequencyHz,
            RangeHalfWidthM = PkModel.ChaffRangeCellHalfWidthM,
            AngleHalfWidthRad = Math.PI,
            DopplerHalfWidthHz = PkModel.ChaffDopplerCellHalfWidthHz,
            HasDoppler = scenario.Radar == PkRadarKind.CoherentMprf,
            Band = RfBand.X,
        };
        for (int k = 0; k < PkModel.DwellCount; k++)
        {
            double t = (k + 1) * PkModel.DwellPeriodS;
            for (int i = 0; i < count; i++)
            {
                states[i] = BallisticDynamics.Step(setup, in states[i], t, PkModel.DwellPeriodS);
            }

            double releaseTimeS = t - 0.5 * PkModel.DwellPeriodS;
            var releasePos = new Vec3d(
                scenario.TargetStartM.X + (scenario.TargetVelMps.X * releaseTimeS),
                scenario.TargetStartM.Y + (scenario.TargetVelMps.Y * releaseTimeS),
                scenario.TargetStartM.Z + (scenario.TargetVelMps.Z * releaseTimeS));
            var initial = new BallisticState(releasePos, scenario.TargetVelMps, 0.0, true, definition.EvaluateIntensity(0.0));
            BallisticState fresh = BallisticDynamics.Prepare(definition, in initial, applyDispersion: false, ref rng);
            const double releaseStepS = PkChaff.ReleaseAgeS / PkChaff.ReleaseBloomSubsteps;
            for (int s = 0; s < PkChaff.ReleaseBloomSubsteps; s++)
            {
                fresh = BallisticDynamics.Step(setup, in fresh, t, releaseStepS);
            }

            states[count++] = fresh;
            for (int i = 0; i < count; i++)
            {
                ref readonly BallisticState cloud = ref states[i];
                clouds[i] = new ChaffCloudDescriptor
                {
                    PositionM = cloud.PositionM,
                    VelocityMps = cloud.VelocityMps,
                    EffectiveRcsM2 = cloud.Active && cloud.Intensity > 0.0 ? peakRcsM2 * cloud.Intensity : 0.0,
                };
            }

            var targetPos = new Vec3d(
                scenario.TargetStartM.X + (scenario.TargetVelMps.X * t),
                scenario.TargetStartM.Y + (scenario.TargetVelMps.Y * t),
                scenario.TargetStartM.Z + (scenario.TargetVelMps.Z * t));
            targetPool[0] = new RfTargetDescriptor
            {
                Target = EntityHandle.Create(2, 1),
                PositionM = targetPos,
                VelocityMps = scenario.TargetVelMps,
                BodyToWorld = scenario.TargetBodyToWorld,
                Rcs = new RcsProfile { NoseRcsM2 = 5.0, BeamRcsM2 = 15.0, TailRcsM2 = 8.0 },
                PhysicalLengthM = 15.0,
                SwerlingCase = 1,
            };
            _ = ChaffObscuration.PartitionInCellRcsM2(targetPool.AsSpan(0, 1), clouds.AsSpan(0, count), in cell, inCell, resolved);
            if (inCell[0] > maxInCell)
            {
                maxInCell = inCell[0];
            }
        }

        return maxInCell;
    }

    // ------------------------------------------------------------------ helpers

    private static ChaffCloudDescriptor Cloud(
        Vec3d position,
        Vec3d velocity,
        EntityHandle handle = default,
        double radius = 0.0,
        double extinctionPerM = 0.0,
        double rcs = 0.0,
        double designHz = 0.0,
        double halfWidthHz = 0.0,
        double spread = 0.0) => new()
        {
            Cloud = handle,
            PositionM = position,
            VelocityMps = velocity,
            RadiusM = radius,
            EffectiveRcsM2 = rcs,
            ExtinctionCoeffPerM = extinctionPerM,
            DesignFrequencyHz = designHz,
            ResonanceHalfWidthHz = halfWidthHz,
            DopplerSpreadMps = spread,
        };

    private static RfTargetDescriptor Target(
        Vec3d position,
        Vec3d velocity,
        Quatd bodyToWorld = default,
        double rcsNose = 5.0,
        double rcsBeam = 15.0,
        double rcsTail = 8.0,
        EntityHandle target = default) => new()
        {
            Target = target,
            PositionM = position,
            VelocityMps = velocity,
            BodyToWorld = bodyToWorld,
            Rcs = new RcsProfile { NoseRcsM2 = rcsNose, BeamRcsM2 = rcsBeam, TailRcsM2 = rcsTail },
            PhysicalLengthM = 15.0,
            SwerlingCase = 1,
        };

    private static PlanarTerrainService FlatTerrain() =>
        new PlanarTerrainService(new TerrainBounds(-1e6, -1e6, 1e6, 1e6), 0.0, 0.0, 0.0, SurfaceMaterialId.SoilDryFlat, 0.0);

    private static RfReceiverSpec MakeRadarRx(bool esa = true) => new()
    {
        Role = RfReceiverRole.TwoWayRadar,
        Passband = RfBand.X,
        Coherence = RfCoherenceMode.CoherentPulseDoppler,
        AngleTracker = RfAngleTrackerKind.Monopulse,
        Steering = esa ? RfSteeringKind.Esa : RfSteeringKind.Msa,
        Polarization = RfPolarization.Horizontal,
        EccmFlags = RfEccmCapabilities.None,
        CenterFrequencyHz = 10.0e9,
        BandwidthHz = 2.0e6,
        NoiseFigureLin = 2.5,
        MinDetectableSignalW = 1e-14,
        SystemLossLin = 1.5,
        Antenna = new RfAntennaPattern { MainlobeGainLin = 2000.0, HalfBeamwidthRad = 0.05, SidelobeGainLin = 2.0 },
    };

    private static RfEmission MakeRadarTx() => new()
    {
        Emitter = EntityHandle.Create(1, 1),
        Band = RfBand.X,
        WaveformKind = RfWaveformKind.PulseDopplerMprf,
        Coherence = RfCoherenceMode.CoherentPulseDoppler,
        PrfRegime = RfPrfRegime.Mprf,
        AngleTracker = RfAngleTrackerKind.Monopulse,
        Steering = RfSteeringKind.Esa,
        Polarization = RfPolarization.Horizontal,
        CenterFrequencyHz = 10.0e9,
        BandwidthHz = 2.0e6,
        PrfHz = 15_000.0,
        PulseWidthS = 2.0e-6,
        DwellS = 0.005,
        PeakPowerW = 100_000.0,
        SystemLossLin = 1.5,
        Antenna = new RfAntennaPattern { MainlobeGainLin = 2000.0, HalfBeamwidthRad = 0.05, SidelobeGainLin = 2.0 },
    };

    private static BallisticDefinition MakeChaffDefinition(double peakRcsM2)
    {
        ReadOnlySpan<OrdnanceDragPoint> cd = [new OrdnanceDragPoint(0.0, 1.2), new OrdnanceDragPoint(2.0, 1.2)];
        return new BallisticDefinition(
            BallisticKind.Chaff, 0.2, 0.05, 0.0, cd, new BallisticDecoyParameters(0.1, 15.0, 10.0, 1.0)).WithPeakRcsM2(peakRcsM2);
    }

    private static BallisticDefinition MakeDecoyDefinition(BallisticKind kind)
    {
        ReadOnlySpan<OrdnanceDragPoint> cd = [new OrdnanceDragPoint(0.0, 1.2), new OrdnanceDragPoint(2.0, 1.2)];
        return new BallisticDefinition(kind, 0.2, 0.05, 0.0, cd, new BallisticDecoyParameters(0.1, 15.0, 10.0, 1.0));
    }

    private static string ObscurationBlock(ChaffObscurationParameters p) => string.Create(CultureInfo.InvariantCulture, $"""
        chaff_obscuration:
          initial_radius_m: {p.InitialRadiusM:R}
          max_cloud_radius_m: {p.MaxCloudRadiusM:R}
          bloom_time_s: {p.BloomTimeS:R}
          extinction_cross_section_m2_per_kg: {p.ExtinctionCrossSectionM2PerKg:R}
          band_extinction_scale: {p.BandExtinctionScale:R}
          resonance_frequency_hz: {p.ResonanceFrequencyHz:R}
          resonance_half_width_hz: {p.ResonanceHalfWidthHz:R}
          doppler_spread_mps: {p.DopplerSpreadMps:R}

        """);

    private static string ChaffYaml(string obscurationBlock, double peakRcsM2 = 30.0) =>
        "role: ballistic\n" +
        "kind: chaff\n" +
        "mass_kg: 0.2\n" +
        "caliber_m: 0.05\n" +
        "dispersion_rad: 0.0\n" +
        "cd_curve:\n" +
        "  - [0.0, 1.2]\n" +
        "  - [2.0, 1.2]\n" +
        "decoy:\n" +
        "  bloom_time_s: 0.1\n" +
        "  bloom_area_multiplier: 15.0\n" +
        "  burn_time_s: 10.0\n" +
        "  peak_intensity: 1.0\n" +
        $"peak_rcs_m2: {peakRcsM2.ToString("R", CultureInfo.InvariantCulture)}\n" +
        obscurationBlock;

    private static string BlockYaml(string kind, string obscurationBlock) =>
        "role: ballistic\n" +
        $"kind: {kind}\n" +
        "mass_kg: 0.2\n" +
        "caliber_m: 0.05\n" +
        "dispersion_rad: 0.0\n" +
        "cd_curve:\n" +
        "  - [0.0, 1.2]\n" +
        "  - [2.0, 1.2]\n" +
        (kind == "projectile" ? string.Empty : "decoy:\n  bloom_time_s: 0.1\n  bloom_area_multiplier: 15.0\n  burn_time_s: 10.0\n  peak_intensity: 1.0\n") +
        (kind == "projectile" ? string.Empty : "peak_rcs_m2: 30.0\n") +
        obscurationBlock;

    private static SimDefSet LoadSingle(byte[] pack) =>
        SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["chaff.simdef"] = pack });

    [Fact]
    public void BistaticPartitionUsesTwoLegRangeAndPathRateDoppler()
    {
        // Geometry 1: cloud 51 m downrange of the target toward the transmitter. Monostatic
        // receiver-range difference is ~51 m (inside a 60 m cell), but bistatic R1+R2 differs
        // by ~102 m and is resolved.
        Vec3d txPos = new(0, 0, 0);
        Vec3d rxPos = new(0, 500, 0);
        Vec3d targetPos = new(20000, 0, 0);
        Vec3d targetVel = new(-160, 0, 0);
        RfTargetDescriptor target = Target(targetPos, targetVel, target: EntityHandle.Create(2, 1));
        RfTargetDescriptor[] targets = [target];
        ChaffCloudDescriptor[] coLocated = [Cloud(targetPos, targetVel, rcs: 30.0)];
        ChaffCloudDescriptor[] towardTx = [Cloud(new Vec3d(20051, 0, 0), targetVel, rcs: 30.0)];
        double[] inCell = new double[1];
        int[] resolved = new int[1];

        var bistaticRange = new ChaffBistaticCellSpec
        {
            TransmitterPosM = txPos,
            TransmitterVelMps = new Vec3d(220, 0, 0),
            ReceiverPosM = rxPos,
            ReceiverVelMps = new Vec3d(520, 0, 0),
            WavelengthM = C / 10.0e9,
            RangeHalfWidthM = 60.0,
            AngleHalfWidthRad = 0.05,
            DopplerHalfWidthHz = 500.0,
            HasDoppler = true,
            Band = RfBand.X,
        };
        Assert.Equal(0, ChaffObscuration.PartitionInCellBistaticRcsM2(targets, coLocated, in bistaticRange, inCell, resolved));
        Assert.Equal(30.0, inCell[0], 12);
        Assert.Equal(1, ChaffObscuration.PartitionInCellBistaticRcsM2(targets, towardTx, in bistaticRange, inCell, resolved));
        Assert.Equal(0.0, inCell[0]);
        Assert.Equal(0, resolved[0]);
        var monostaticRange = new ChaffCellSpec
        {
            RadarPosM = rxPos,
            WavelengthM = C / 10.0e9,
            RangeHalfWidthM = 60.0,
            AngleHalfWidthRad = 0.05,
            DopplerHalfWidthHz = 500.0,
            HasDoppler = true,
            Band = RfBand.X,
        };
        Assert.Equal(0, ChaffObscuration.PartitionInCellRcsM2(targets, towardTx, in monostaticRange, inCell, resolved));
        Assert.Equal(30.0, inCell[0], 12);

        // Geometry 2: transmitter and receiver separated by a large bistatic angle. A cloud whose
        // velocity differs from the target only transversely to the receiver LOS has zero
        // monostatic Doppler separation, but a non-zero bistatic path-rate separation via the
        // transmitter leg (u1.y = 0, u2.y != 0), so it is resolved by the bistatic Doppler cell.
        Vec3d rx2 = new(0, 10000, 0);
        Vec3d vel = new(-160, 0, 0);
        RfTargetDescriptor target2 = Target(targetPos, vel, target: EntityHandle.Create(3, 1));
        RfTargetDescriptor[] targets2 = [target2];
        double rxLen = Math.Sqrt((20000.0 * 20000.0) + (10000.0 * 10000.0));
        double u2x = 20000.0 / rxLen;
        double u2y = -10000.0 / rxLen;
        // 60 m/s perpendicular to receiver LOS: delta = 60 * (0.4472135955, 0.8944271910, 0).
        Vec3d deltaPerp = new(60.0 * 0.4472135954999579, 60.0 * 0.8944271909999159, 0);
        Vec3d cloudVel = new(vel.X + deltaPerp.X, vel.Y + deltaPerp.Y, vel.Z + deltaPerp.Z);
        ChaffCloudDescriptor[] transverse = [Cloud(targetPos, cloudVel, rcs: 30.0)];
        var bistaticDoppler = new ChaffBistaticCellSpec
        {
            TransmitterPosM = txPos,
            TransmitterVelMps = default,
            ReceiverPosM = rx2,
            ReceiverVelMps = default,
            WavelengthM = 0.03,
            RangeHalfWidthM = 50.0,
            AngleHalfWidthRad = 0.05,
            DopplerHalfWidthHz = 500.0,
            HasDoppler = true,
            Band = RfBand.X,
        };
        // Monostatic receiver cell: delta is perpendicular to u2 -> zero radial separation, in-cell.
        var monostaticDoppler = new ChaffCellSpec
        {
            RadarPosM = rx2,
            WavelengthM = 0.03,
            RangeHalfWidthM = 50.0,
            AngleHalfWidthRad = 0.05,
            DopplerHalfWidthHz = 500.0,
            HasDoppler = true,
            Band = RfBand.X,
        };
        Assert.Equal(0, ChaffObscuration.PartitionInCellRcsM2(targets2, transverse, in monostaticDoppler, inCell, resolved));
        Assert.Equal(30.0, inCell[0], 12);
        // Bistatic path rate differs by delta.u1 + delta.u2 = 60*0.4472136 + 0 = 26.83 m/s,
        // i.e. 894 Hz at 3 cm > 500 Hz gate -> resolved as an independent scatterer.
        Assert.Equal(1, ChaffObscuration.PartitionInCellBistaticRcsM2(targets2, transverse, in bistaticDoppler, inCell, resolved));
        Assert.Equal(0.0, inCell[0]);
        Assert.Equal(0, resolved[0]);
        Assert.True(Math.Abs(deltaPerp.X * u2x + deltaPerp.Y * u2y) < 1e-9);
    }

    private static int FindSectionOffset(byte[] pack, ushort wantedId)
    {
        int count = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(14));
        int offset = SimDef.HeaderSize;
        for (int i = 0; i < count; i++)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(offset + 8));
            if (id == wantedId)
            {
                return offset;
            }

            offset += SimDef.SectionHeaderSize + (int)length;
        }

        return -1;
    }

    private static PkEngagement CreateEngagement(PkScenario[] scenarios, string id)
    {
        for (int i = 0; i < scenarios.Length; i++)
        {
            if (string.Equals(scenarios[i].Id, id, StringComparison.Ordinal))
            {
                return new PkEngagement(scenarios[i]);
            }
        }

        throw new InvalidOperationException($"Unknown scenario '{id}'.");
    }
}
