using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class InertiaCouplingTests
{
    private const double Dt = 1.0 / 120;

    private static readonly string Source = File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml")).ReplaceLineEndings("\n");

    // A step with principal inertias Ix, Iz, viewed in axes turned about Y, must equal the coupled step in those axes.
    [Theory]
    [InlineData(0.4)]
    [InlineData(-1.1)]
    public void ACoupledStepEqualsThePrincipalStepInTurnedAxes(double angle)
    {
        const double ix = 1000, iy = 3000, iz = 3500;
        (double s, double c) = Math.SinCos(angle);
        Vec3d Turn(Vec3d v) => new((c * v.X) + (s * v.Z), v.Y, (c * v.Z) - (s * v.X));
        // Tensor R diag(Ix, Iy, Iz) R^T has the xz element s c (Iz - Ix), the negative of the product of inertia.
        var turned = new FlightDynamics.MassProperties(1000,
            new Vec3d((c * c * ix) + (s * s * iz), iy, (s * s * ix) + (c * c * iz)), 0, true, s * c * (ix - iz));
        var principal = new FlightDynamics.MassProperties(1000, new Vec3d(ix, iy, iz), 0, true, 0);
        var rates = new Vec3d(0.3, -0.7, 0.5);
        var moment = new Vec3d(400, -900, 250);

        Vec3d expected = Turn(FlightDynamics.AdvanceRates(principal, rates, moment, Dt));
        Vec3d actual = FlightDynamics.AdvanceRates(turned, Turn(rates), Turn(moment), Dt);

        Assert.Equal(expected.X, actual.X, 12);
        Assert.Equal(expected.Y, actual.Y, 12);
        Assert.Equal(expected.Z, actual.Z, 12);
    }

    [Fact]
    public void APositiveProductOfInertiaTurnsARollMomentIntoNoseRightYawAcceleration()
    {
        var mass = new FlightDynamics.MassProperties(1000, new Vec3d(1000, 3000, 3500), 0, true, 100);
        Vec3d rates = FlightDynamics.AdvanceRates(mass, default, new Vec3d(500, 0, 0), Dt);

        Assert.Equal(Dt * 3500 * 500 / ((1000.0 * 3500) - (100 * 100)), rates.X, 15);
        Assert.Equal(Dt * 100 * 500 / ((1000.0 * 3500) - (100 * 100)), rates.Z, 15);
    }

    // The solver's steady turns must also be steady for the tick's coupled rate equations.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASolvedTurnHoldsItsBodyRates(bool best)
    {
        AirframeDefinition aircraft = Load(Coupled("600", "600"));
        var solver = new PerformanceSolver(aircraft, 50);
        FlightState state;
        double pitch = 0, roll = 0, yaw = 0;
        if (best)
        {
            PerformanceSolver.Point turn = solver.BestSustainedTurn(1000)!.Value;
            (state, pitch, roll, yaw) = (solver.State(1000, turn), turn.PitchLin, turn.RollLin, turn.YawLin);
            FlightLoads loads = FlightDynamics.Evaluate(aircraft, new AtmosphereService(0, []), state,
                new PlayerInput { ThrottleLin = 1, PitchLin = pitch, RollLin = roll, YawLin = yaw }, 0);
            Vec3d next = FlightDynamics.AdvanceRates(FlightDynamics.Mass(aircraft, 50), state.BodyRatesRadps,
                loads.MomentBodyNm, Dt);
            Assert.Equal(state.BodyRatesRadps.X, next.X, 8);
            Assert.Equal(state.BodyRatesRadps.Y, next.Y, 8);
            Assert.Equal(state.BodyRatesRadps.Z, next.Z, 8);
        }
        else
        {
            // The roll entry balances pitch only.
            (state, pitch) = solver.RollStart(1000, 55, 2)!.Value;
            FlightLoads loads = FlightDynamics.Evaluate(aircraft, new AtmosphereService(0, []), state,
                new PlayerInput { PitchLin = pitch }, 0);
            Vec3d next = FlightDynamics.AdvanceRates(FlightDynamics.Mass(aircraft, 50), state.BodyRatesRadps,
                loads.MomentBodyNm, Dt);
            Assert.Equal(state.BodyRatesRadps.Y, next.Y, 8);
        }
    }

    [Fact]
    public void TheProductOfInertiaBakesLoadsAndFollowsTheFuel()
    {
        string source = Coupled("120", "80") + "\n";
        AirframeDefinition aircraft = Load(source);

        Assert.Equal(120, aircraft.ProductXzKgM2);
        Assert.Equal(80, aircraft.FullProductXzKgM2);
        double capacity = aircraft.Fuel!.Value.CapacityKg;
        Assert.Equal(80, FlightDynamics.Mass(aircraft, 0).ProductXzKgM2, 12);
        Assert.Equal(100, FlightDynamics.Mass(aircraft, capacity / 2).ProductXzKgM2, 12);
        // A zero product leaves the pack as it was before the key existed.
        Assert.Equal(ConfigBaker.Bake(Coupled(null, null)), ConfigBaker.Bake(Coupled("0", "0")));
    }

    [Theory]
    [InlineData("120", null)]
    [InlineData(null, "120")]
    [InlineData("1000000", "0")]
    [InlineData("abc", "0")]
    public void AnIncompleteOrImpossibleProductOfInertiaIsRejected(string? empty, string? full)
    {
        Assert.ThrowsAny<Exception>(() => Load(Coupled(empty, full)));
    }

    [Fact]
    public void MalformedSchemaNineIsRejectedInsideTheDefinition()
    {
        byte[] valid = ConfigBaker.Bake(Coupled("120", "150"));
        Assert.Equal(9, BinaryPrimitives.ReadUInt16LittleEndian(valid.AsSpan(SimDef.HeaderSize + 4)));
        static void Read(byte[] pack) =>
            SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["a.simdef"] = pack });
        Read(valid);
        foreach (int offset in new[] { 16, 8 })
        {
            foreach (double value in new[] { double.NaN, 1e6 })
            {
                byte[] copy = (byte[])valid.Clone();
                BinaryPrimitives.WriteDoubleLittleEndian(copy.AsSpan(copy.Length - offset), value);
                Assert.Throws<InvalidDataException>(() => Read(copy));
            }
        }

        // No thrust table or control block in this fixture. Three flags precede the two products.
        foreach (int offset in new[] { 19, 18, 17 })
        {
            byte[] copy = (byte[])valid.Clone();
            copy[^offset] = 2;
            Assert.Throws<InvalidDataException>(() => Read(copy));
        }

        foreach (int delta in new[] { -1, 1 })
        {
            byte[] copy = (byte[])valid.Clone();
            Array.Resize(ref copy, valid.Length + delta);
            int body = copy.Length - SimDef.HeaderSize;
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(16), body);
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(SimDef.HeaderSize + 8), body - SimDef.SectionHeaderSize);
            var error = Assert.Throws<InvalidDataException>(() => Read(copy));
            Assert.Contains("product of inertia data length", error.Message, StringComparison.Ordinal);
        }
    }

    private static string Coupled(string? empty, string? full)
    {
        string source = Source + "\nfuel:\n  capacity_kg: 100\n  maximum_flow_kg_per_s: 0.1\n" +
            "  full_inertia: { x_kg_m2: 2000, y_kg_m2: 2500, z_kg_m2: 4000" +
            (full is null ? "" : ", xz_kg_m2: " + full) + " }\n  full_cg_shift_x_m: 0\n";
        if (empty is null)
        {
            return source;
        }

        int start = source.IndexOf("inertia:", StringComparison.Ordinal);
        int brace = source.IndexOf('}', start);
        return source.Insert(brace, ", xz_kg_m2: " + empty);
    }

    private static AirframeDefinition Load(string yaml) =>
        SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["a.simdef"] = ConfigBaker.Bake(yaml),
        }).Airframes["a.simdef"];
}
