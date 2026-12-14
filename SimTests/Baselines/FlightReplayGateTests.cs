using System;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

// Frozen replay digests for the synthetic 5-station solver, recorded on Windows x64 with .NET 8.
// A mismatch means flight behaviour, pack bytes or hashed state changed. Do not edit a digest to make
// a failing change pass: a deliberate rebaseline needs its reason recorded and an independent review.
public sealed class FlightReplayGateTests
{
    private const double Dt = 1.0 / 120;

    private const string EngineLag = "\nthrust_lag_ms: 800\n";

    private const string Fuel = "\nfuel:\n  capacity_kg: 200\n  maximum_flow_kg_per_s: 24\n" +
        "  full_inertia: { x_kg_m2: 2000, y_kg_m2: 2500, z_kg_m2: 4000 }\n  full_cg_shift_x_m: 0.5\n";

    private const string FlyByWire = "\ncontrol:\n  mode: fbw\n" +
        "  actuators: { pitch_slew_rad_per_s: 1, roll_slew_rad_per_s: 2, yaw_slew_rad_per_s: 0.5 }\n" +
        "  damping: { pitch_s: 0.5, roll_s: 0.4, yaw_s: 0.6 }\n" +
        "  gain_schedule:\n    - { dynamic_pressure_pa: 1000, gain_multiplier_lin: 1 }\n" +
        "    - { dynamic_pressure_pa: 5000, gain_multiplier_lin: 0.5 }\n" +
        "  load_factor: { maximum_lin: 4, minimum_lin: -1, knee_lin: 0.5, proportional_lin: 0.1, integral_per_s: 0.8 }\n" +
        "  angle_of_attack: { maximum_deg: 8, minimum_deg: -6, knee_lin: 0.2, gain_per_rad: 8 }\n";

    private const string Table = "\nthrust_table:\n  mach: [0, 0.1, 0.3]\n  rows:\n" +
        "    - { altitude_m: 900, multiplier_lin: [1.0, 1.1, 1.4] }\n" +
        "    - { altitude_m: 1100, multiplier_lin: [0.8, 0.9, 1.0] }\n";

    private const string TotalLift = "\ninduced_drag_basis: total_lift\n";

    [Theory]
    [InlineData("baseline", "FlightFixtures/synthetic-airframe.yaml", "", "92594E26ACDEA1DBFB79F0E237033CE9B72CE18C10365F6F11747E62D7CF9866")]
    [InlineData("station polars", "PolarFixtures/extended-airframe.yaml", "", "6B395DEBD17761DE72FC24E61D3F6B911CDC9D1874060E67A6669258D2344C97")]
    [InlineData("tail lag", "TailFixtures/lagged-airframe.yaml", "", "B166E89072002535A7B24DB66246B498436E53AF993EEBE899137DC0A5D31F42")]
    [InlineData("engine lag", "FlightFixtures/synthetic-airframe.yaml", EngineLag, "D64C722EAF3F342F8FA108C1123802912F3480687E88AD1A6680B0529AD8B80F")]
    [InlineData("fuel", "FlightFixtures/synthetic-airframe.yaml", Fuel, "D95035A997CBA86DB17CF710BA704DD1498F97A30844855A0C5DBD9D7C2F60F6")]
    [InlineData("combined", "TailFixtures/lagged-airframe.yaml", EngineLag + Fuel, "C1D9F9CC14C4046140500D5CC1D223C5FB9333C84EA2CB5DE9BB694D0B308699")]
    [InlineData("fly-by-wire", "TailFixtures/lagged-airframe.yaml", EngineLag + Fuel + FlyByWire, "C21CD3780B8262455603536B841497082753417D7398471935E7413D63458689")]
    [InlineData("thrust table", "TailFixtures/lagged-airframe.yaml", EngineLag + Fuel + Table, "A3BCE6CCF33D3B1A92628BCDB0C697EDD502363B9DDD5236CFF3E76EFE6080AB")]
    [InlineData("total lift drag", "TailFixtures/lagged-airframe.yaml", EngineLag + Fuel + TotalLift, "4E02FE73C308B9AEC8AF8124743AC87E968789C7E0B4E01A64A8DA2B2C834036")]
    public void ScriptedManeuverMatchesTheFrozenDigest(string scenario, string fixture, string extension, string expected)
    {
        var packs = new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["airframe.simdef"] = ConfigBaker.Bake(Read(fixture) + extension),
            ["air.simdef"] = ConfigBaker.Bake(Read("FlightFixtures/air.yaml")),
            ["ground.simdef"] = ConfigBaker.Bake(Read("FlightFixtures/flat-grass.yaml"))
        };
        var initial = new FlightState(new Vec3d(0, 0, 1000), new Vec3d(0, 60, -6),
            FrameRotation.BodyToWorld(0, 0, 0), default);
        SimWorld world = SimWorld.CreateFlight(Dt, 1, 16, 16, SimDef.Load(packs), "airframe.simdef", "air.simdef", initial);

        Fly(ref world, new PlayerInput { ThrottleLin = 0.2 });
        Fly(ref world, new PlayerInput { ThrottleLin = 1, PitchLin = 0.5 });
        Fly(ref world, new PlayerInput { ThrottleLin = 0.7, RollLin = 0.3, YawLin = -0.5 });
        Fly(ref world, new PlayerInput { ThrottleLin = 0 });

        Span<byte> digest = stackalloc byte[32];
        SimWorld.ComputeStateHash(in world, digest);
        Assert.True(expected == Convert.ToHexString(digest), $"{scenario}: {Convert.ToHexString(digest)}");
    }

    private static void Fly(ref SimWorld world, PlayerInput input) => SimWorld.AdvanceSteps(ref world, in input, 60, Dt);

    private static string Read(string fixture) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, fixture));
}
