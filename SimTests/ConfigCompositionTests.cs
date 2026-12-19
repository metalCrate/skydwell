using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using SimCli;
using SimCore;
using Xunit;
using YamlDotNet.RepresentationModel;

namespace SimTests;

public sealed class ConfigCompositionTests
{
    private const string TableAirframeInline = """
        role: airframe
        meta: { schema_version: 1, status: draft, sources: [], estimates: ["Synthetic table airframe for composition tests."] }
        mass_kg: 1200
        inertia: { x_kg_m2: 1800, y_kg_m2: 2400, z_kg_m2: 3600 }
        maximum_thrust_n: 2400
        thrust_lag_s: 0.4
        thrust_table:
          mach: [0, 0.5, 1]
          rows:
            - { altitude_m: 0, multiplier_lin: [1.0, 0.6, 0.3] }
            - { altitude_m: 10000, multiplier_lin: [0.8, 0.5, 0.2] }
        aerodynamics:
          reference: { area_m2: 16, span_m: 10, chord_m: 1.6 }
          moment_reference: { x_m: 0, y_m: 0, z_m: 0 }
          surface_limits: { roll_deg: 20, pitch_deg: 25, yaw_deg: 25 }
          alpha_range: { minimum_deg: -10, maximum_deg: 20 }
          beta_range: { minimum_deg: -20, maximum_deg: 20 }
          terms:
            - { coefficient: cx, values: [-0.03] }
            - { coefficient: cy, values: [0] }
            - { coefficient: cz, values: [-0.3] }
            - { coefficient: cl, values: [0] }
            - { coefficient: cm, values: [0] }
            - { coefficient: cn, values: [0] }
        control:
          mode: fbw
          actuators: { pitch_slew_rad_per_s: 1, roll_slew_rad_per_s: 2, yaw_slew_rad_per_s: 0.5 }
          damping: { pitch_s: 0.5, roll_s: 0.4, yaw_s: 0.6 }
          gain_schedule:
            - { dynamic_pressure_pa: 1000, gain_multiplier_lin: 1 }
            - { dynamic_pressure_pa: 5000, gain_multiplier_lin: 0.5 }
          load_factor: { maximum_lin: 4, minimum_lin: -1, knee_lin: 0.5, proportional_lin: 0.1, integral_per_s: 0.8 }
          angle_of_attack: { maximum_deg: 8, minimum_deg: -6, knee_lin: 0.2, gain_per_rad: 8 }
        landing_gear:
          nose: { x_m: 2, y_m: 0, z_m: 1 }
          right_main: { x_m: -1, y_m: 1, z_m: 1 }
          spring_n_per_m: 40000
          damping_ns_per_m: 3000
          mu_lin: 0.6
          slip_mps: 1
          area_m2: 10
          delta_cd0_lin: 0.02
        rcs:
          nose_m2: 1.5
          beam_m2: 12.0
          tail_m2: 4.0
        """;

    [Fact]
    public void ModularSarhMissileIsByteIdenticalToInline()
    {
        string inlineYaml = File.ReadAllText(Path.Combine(RepoConfigRoot(), "reference", "cold-war", "sarh-missile.yaml"));
        (string modularYaml, Dictionary<string, string> resolver) = SplitSarhMissile();
        Assert.Contains("ref: components/sarh-seeker.yaml", modularYaml, StringComparison.Ordinal);
        Assert.Contains("ref: components/sarh-receiver.yaml", resolver["components/sarh-seeker.yaml"], StringComparison.Ordinal);

        byte[] inlinePack = ConfigBaker.Bake(inlineYaml);
        byte[] modularPack = ConfigBaker.Bake(modularYaml, Resolver(resolver));
        Assert.Equal(inlinePack, modularPack);
        Assert.Equal(SHA256.HashData(inlinePack), SHA256.HashData(modularPack));
    }

    [Fact]
    public void ModularTableAirframeIsByteIdenticalToInline()
    {
        var types = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["aerodynamics"] = "airframe_aero",
            ["thrust_table"] = "engine_thrust_table",
            ["control"] = "control_system",
            ["landing_gear"] = "landing_gear",
            ["rcs"] = "rcs_profile",
        };
        (string modularYaml, Dictionary<string, string> resolver) = SplitSimple(TableAirframeInline, types);
        byte[] inlinePack = ConfigBaker.Bake(TableAirframeInline);
        byte[] modularPack = ConfigBaker.Bake(modularYaml, Resolver(resolver));

        Assert.Equal(10, BinaryPrimitives.ReadUInt16LittleEndian(inlinePack.AsSpan(SimDef.HeaderSize + 4)));
        Assert.Equal(inlinePack, modularPack);
        Assert.Equal(SHA256.HashData(inlinePack), SHA256.HashData(modularPack));
        AirframeDefinition airframe = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["airframe.simdef"] = modularPack,
        }).Airframes["airframe.simdef"];
        Assert.NotNull(airframe.ThrustTable);
        Assert.NotNull(airframe.Control);
        Assert.NotNull(airframe.Rcs);
    }

    [Fact]
    public void ModularRadarIsByteIdenticalToInline()
    {
        string inlineYaml = File.ReadAllText(Path.Combine(RepoConfigRoot(), "reference", "modern", "aesa-radar.yaml")) +
            "\nfront_end:\n  false_alarm_probability_pfa: 1.0e-4\n  cfar_reference_cells_half_n: 4\n" +
            "  non_coherent_integrations_n: 3\n  origin_altitude_m: 250.0\n  bypass_cfar_threshold: true\n" +
            "ccm:\n  slb_guard_ratio_lin: 6.0\n  range_rate_consistency_tol_mps: 55.0\n  bypass_ccm_gates: true\n";
        var types = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["aperture"] = "radar_aperture",
            ["waveform"] = "rf_waveform",
            ["receiver"] = "rf_receiver",
            ["tracker"] = "radar_tracker",
            ["front_end"] = "rf_front_end",
            ["ccm"] = "rf_ccm",
        };
        (string modularYaml, Dictionary<string, string> resolver) = SplitSimple(inlineYaml, types);
        byte[] inlinePack = ConfigBaker.Bake(inlineYaml);
        byte[] modularPack = ConfigBaker.Bake(modularYaml, Resolver(resolver));
        Assert.Equal(inlinePack, modularPack);
        Assert.Equal(SHA256.HashData(inlinePack), SHA256.HashData(modularPack));
    }

    [Fact]
    public void ExtendedOrdnanceAndBallisticAllowlistEntriesComposeByteIdentically()
    {
        string sarhBase = File.ReadAllText(Path.Combine(RepoConfigRoot(), "reference", "cold-war", "sarh-missile.yaml"));
        string ordnanceInline = sarhBase.Replace("seeker:\n",
            "seeker:\n  front_end:\n    false_alarm_probability_pfa: 5.0e-6\n    monopulse_slope_km: 2.2\n" +
            "    bypass_cfar_threshold: true\n  ccm:\n    conical_scan_am_sensitivity_rad: 0.22\n" +
            "    leading_edge_range_gate_m: 120.0\n    bypass_ccm_gates: true\n", StringComparison.Ordinal) +
            "\nrcs:\n  nose_m2: 0.02\n  beam_m2: 0.15\n  tail_m2: 0.05\n";
        (string ordnanceModular, Dictionary<string, string> ordnanceResolver) = SplitSarhSource(ordnanceInline);
        Assert.Contains("ref: components/sarh-rcs.yaml", ordnanceModular, StringComparison.Ordinal);
        Assert.Contains("ref: components/sarh-seeker-front-end.yaml", ordnanceResolver["components/sarh-seeker.yaml"], StringComparison.Ordinal);
        Assert.Contains("ref: components/sarh-seeker-ccm.yaml", ordnanceResolver["components/sarh-seeker.yaml"], StringComparison.Ordinal);
        byte[] ordnanceInlinePack = ConfigBaker.Bake(ordnanceInline);
        byte[] ordnanceModularPack = ConfigBaker.Bake(ordnanceModular, Resolver(ordnanceResolver));
        Assert.Equal(ordnanceInlinePack, ordnanceModularPack);
        Assert.Equal(SHA256.HashData(ordnanceInlinePack), SHA256.HashData(ordnanceModularPack));

        const string BallisticInline = """
            role: ballistic
            kind: chaff
            mass_kg: 0.2
            caliber_m: 0.05
            dispersion_rad: 0.0
            cd_curve:
              - [0.0, 1.2]
              - [2.0, 1.2]
            rcs:
              nose_m2: 0.05
              beam_m2: 0.4
              tail_m2: 0.1
            decoy:
              bloom_time_s: 0.1
              bloom_area_multiplier: 15.0
              burn_time_s: 10.0
              peak_intensity: 1.0
            peak_rcs_m2: 30.0
            chaff_obscuration:
              initial_radius_m: 2.0
              max_cloud_radius_m: 20.0
              bloom_time_s: 0.5
              extinction_cross_section_m2_per_kg: 2500.0
              band_extinction_scale: 1.0
              resonance_frequency_hz: 10000000000.0
              resonance_half_width_hz: 2000000000.0
              doppler_spread_mps: 3.0
            """;
        (string ballisticModular, Dictionary<string, string> ballisticResolver) = SplitSimple(BallisticInline,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["rcs"] = "rcs_profile",
                ["decoy"] = "ballistic_decoy",
                ["chaff_obscuration"] = "chaff_obscuration",
            });
        byte[] ballisticInlinePack = ConfigBaker.Bake(BallisticInline);
        byte[] ballisticModularPack = ConfigBaker.Bake(ballisticModular, Resolver(ballisticResolver));
        Assert.Equal(ballisticInlinePack, ballisticModularPack);
        Assert.Equal(SHA256.HashData(ballisticInlinePack), SHA256.HashData(ballisticModularPack));
    }

    [Fact]
    public void RwrAndEwPodAllowlistEntriesComposeByteIdentically()
    {
        string rwrInline = File.ReadAllText(Path.Combine(RepoConfigRoot(), "reference", "modern", "rwr-esm.yaml")) +
            "\nfront_end:\n  false_alarm_probability_pfa: 1.0e-5\n  cfar_reference_cells_half_n: 6\n" +
            "  non_coherent_integrations_n: 2\n  origin_altitude_m: 120.0\n  bypass_cfar_threshold: true\n";
        (string rwrModular, Dictionary<string, string> rwrResolver) = SplitSimple(rwrInline,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["receiver"] = "rf_receiver",
                ["front_end"] = "rf_front_end",
            });
        byte[] rwrInlinePack = ConfigBaker.Bake(rwrInline);
        byte[] rwrModularPack = ConfigBaker.Bake(rwrModular, Resolver(rwrResolver));
        Assert.Equal(rwrInlinePack, rwrModularPack);
        Assert.Equal(SHA256.HashData(rwrInlinePack), SHA256.HashData(rwrModularPack));

        string ewInline = File.ReadAllText(Path.Combine(RepoConfigRoot(), "reference", "modern", "drfm-pod.yaml")) +
            "\nfront_end:\n  false_alarm_probability_pfa: 2.0e-5\n  glint_factor: 0.1\n  bypass_coherent_filter: true\n";
        (string ewModular, Dictionary<string, string> ewResolver) = SplitSimple(ewInline,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["receiver"] = "rf_receiver",
                ["waveform"] = "rf_waveform",
                ["jammer"] = "ew_jammer",
                ["front_end"] = "rf_front_end",
            });
        byte[] ewInlinePack = ConfigBaker.Bake(ewInline);
        byte[] ewModularPack = ConfigBaker.Bake(ewModular, Resolver(ewResolver));
        Assert.Equal(ewInlinePack, ewModularPack);
        Assert.Equal(SHA256.HashData(ewInlinePack), SHA256.HashData(ewModularPack));
    }

    [Fact]
    public void VariantOverridesDoNotMutateSharedComponentBake()
    {
        (string baseYaml, Dictionary<string, string> resolver) = SplitSarhMissile();
        string variantYaml = WithOverride(baseYaml, "guidance", "pn_gain: 4.5");
        variantYaml = WithOverride(variantYaml, "seeker", "gimbal_limit_rad: 0.75");
        Func<string, string> resolve = Resolver(resolver);

        byte[] first = ConfigBaker.Bake(baseYaml, resolve);
        byte[] second = ConfigBaker.Bake(variantYaml, resolve);
        byte[] repeated = ConfigBaker.Bake(baseYaml, resolve);
        Assert.Equal(first, repeated);
        Assert.NotEqual(first, second);

        OrdnanceDefinition baseMissile = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["a.simdef"] = first,
        }).Ordnances["a.simdef"];
        OrdnanceDefinition variantMissile = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["b.simdef"] = second,
        }).Ordnances["b.simdef"];
        Assert.NotNull(baseMissile.Guidance);
        Assert.NotNull(baseMissile.SarhSeeker);
        Assert.NotNull(variantMissile.Guidance);
        Assert.NotNull(variantMissile.SarhSeeker);
        Assert.Equal(5.0, baseMissile.Guidance.PnGain);
        Assert.Equal(1.0, baseMissile.SarhSeeker.GimbalLimitRad);
        Assert.Equal(4.5, variantMissile.Guidance.PnGain);
        Assert.Equal(0.75, variantMissile.SarhSeeker.GimbalLimitRad);
        Assert.Equal(baseMissile.Guidance.MidcourseHz, variantMissile.Guidance.MidcourseHz);
        Assert.Equal(baseMissile.Guidance.FinMaxRad, variantMissile.Guidance.FinMaxRad);
        Assert.Equal(baseMissile.SarhSeeker.CoastDurationS, variantMissile.SarhSeeker.CoastDurationS);
        Assert.Equal(baseMissile.SarhSeeker.Receiver.CenterFrequencyHz, variantMissile.SarhSeeker.Receiver.CenterFrequencyHz);
    }

    [Fact]
    public void BakeDirectoryBakesRoleAssetsAndValidatesOrphanComponents()
    {
        using var temp = new TemporaryDirectory();
        string root = temp.Path;
        Directory.CreateDirectory(Path.Combine(root, "components"));
        Directory.CreateDirectory(Path.Combine(root, "assets"));
        string radarInline = File.ReadAllText(Path.Combine(RepoConfigRoot(), "reference", "modern", "aesa-radar.yaml"));
        (string modularRadar, Dictionary<string, string> components) = SplitSimple(radarInline, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["aperture"] = "radar_aperture",
            ["waveform"] = "rf_waveform",
            ["receiver"] = "rf_receiver",
            ["tracker"] = "radar_tracker",
        });
        foreach (var component in components)
        {
            File.WriteAllText(Path.Combine(root, component.Key), component.Value);
        }

        File.WriteAllText(Path.Combine(root, "assets", "aesa-radar.yaml"), modularRadar);
        string plane = File.ReadAllText(Path.Combine(RepoConfigRoot(), "synthetic-airframe.yaml")) +
            "\nrcs:\n  nose_m2: 1.5\n  beam_m2: 12.0\n  tail_m2: 4.0\n" +
            "sensor_mounts:\n  - kind: radar\n    asset: assets/aesa-radar.simdef\n    offset_body_m: [0.0, 0.0, 0.0]\n";
        File.WriteAllText(Path.Combine(root, "assets", "plane.yaml"), plane);

        SortedDictionary<string, ReadOnlyMemory<byte>> packs = ConfigBaker.BakeDirectory(root);
        Assert.Equal(["assets/aesa-radar.simdef", "assets/plane.simdef"], packs.Keys.ToArray());
        Assert.DoesNotContain(packs.Keys, key => key.StartsWith("components/", StringComparison.Ordinal));
        Assert.Equal(ConfigBaker.Bake(radarInline), packs["assets/aesa-radar.simdef"].ToArray());
        SimDefSet set = SimDef.Load(packs);
        set.VerifySensorMounts();
        Assert.Single(set.Radars);
        Assert.Single(set.Airframes);

        string orphan = Path.Combine(root, "components", "orphan.yaml");
        string[] malformed =
        [
            "component: unknown_type\nspec: {}\n",
            "component: ordnance_seeker\nspec:\n  receiver:\n    ref: components/missing.yaml\n",
            "component: ordnance_motor\nspec: &motor\n  stages: []\n",
            "component: ordnance_motor\nspec:\n  stages: []\n  stages: []\n",
        ];
        foreach (string source in malformed)
        {
            File.WriteAllText(orphan, source);
            Assert.Throws<InvalidDataException>(() => ConfigBaker.BakeDirectory(root));
        }
    }

    [Fact]
    public void ComponentReferenceShapeAndAllowlistViolationsAreRejected()
    {
        (string modularYaml, Dictionary<string, string> resolver) = SplitSarhMissile();
        Func<string, string> resolve = Resolver(resolver);

        // Mismatched component type.
        Assert.Throws<InvalidDataException>(() =>
            ConfigBaker.Bake(WithRefPath(modularYaml, "guidance", "components/sarh-motor.yaml"), resolve));

        // A ref on an unmapped field key is rejected before normal field validation.
        const string UnmappedRef = "role: ordnance\nreference:\n  ref: components/sarh-aero.yaml\n";
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(UnmappedRef, resolve));

        // Any sibling beside ref, except override, is forbidden.
        Assert.Throws<InvalidDataException>(() =>
            ConfigBaker.Bake(WithReferenceSibling(modularYaml, "motor", "stages", "[]"), resolve));

        // Unknown keys in the override and in the component spec are consumed by Fields.Finish.
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(WithOverride(modularYaml, "guidance", "bogus: 1"), resolve));
        var unknownSpec = new Dictionary<string, string>(resolver, StringComparer.Ordinal)
        {
            ["components/sarh-guidance.yaml"] = WithSpecKey(resolver["components/sarh-guidance.yaml"], "bogus", "1"),
        };
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(modularYaml, Resolver(unknownSpec)));

        // Unknown root keys and role/component topology are rejected on component files.
        var unknownRoot = new Dictionary<string, string>(resolver, StringComparer.Ordinal)
        {
            ["components/sarh-motor.yaml"] = WithRootKey(resolver["components/sarh-motor.yaml"], "extra", "1"),
        };
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(modularYaml, Resolver(unknownRoot)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake("role: atmosphere\ncomponent: ordnance_motor\nspec: {}"));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake("unrelated: 1\n"));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake("component: ordnance_motor\nspec:\n  stages: []\n"));
    }

    [Fact]
    public void ReferencePathsMissingFilesAndMissingResolverAreRejected()
    {
        const string RefAsset = "role: ordnance\nmotor:\n  ref: components/motor.yaml\n";
        var error = Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(RefAsset));
        Assert.Equal("Component references require a source root or component resolver.", error.Message);

        int calls = 0;
        Func<string, string> forbidden = _ =>
        {
            calls++;
            return "component: ordnance_motor\nspec: {}\n";
        };
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake("role: ordnance\nmotor:\n  ref: ../escape.yaml\n", forbidden));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake("role: ordnance\nmotor:\n  ref: C:/escape.yaml\n", forbidden));
        Assert.Equal(0, calls);

        using var temp = new TemporaryDirectory();
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(RefAsset, temp.Path));
        var missing = Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(RefAsset, Resolver(new Dictionary<string, string>())));
        Assert.Contains("missing", missing.Message, StringComparison.OrdinalIgnoreCase);

        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(
            "role: ordnance\nmotor:\n  ref: components/motor.txt\n",
            forbidden));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(
            "role: ordnance\nmotor:\n  ref: '   '\n",
            forbidden));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(
            "role: ordnance\nmotor:\n  ref: components/motor.yaml\n  override: null\n",
            forbidden));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void CircularAndOverdeepNestedReferencesAreRejected()
    {
        // A self-reference is rejected by the active stack before type validation can hide it.
        const string SelfReference = """
            component: ordnance_seeker
            spec:
              receiver:
                ref: components/a.yaml
              gimbal_limit_rad: 1.0
            """;
        var self = new Dictionary<string, string> { ["components/a.yaml"] = SelfReference };
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(
            "role: ordnance\nseeker:\n  ref: components/a.yaml\n",
            Resolver(self)));

        // A -> B -> A is rejected even though the nested receiver field is not legal on B.
        var cycle = new Dictionary<string, string>
        {
            ["components/a.yaml"] = """
                component: ordnance_seeker
                spec:
                  receiver:
                    ref: components/b.yaml
                """,
            ["components/b.yaml"] = """
                component: rf_receiver
                spec:
                  receiver:
                    ref: components/a.yaml
                """,
        };
        var cycleError = Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(
            "role: ordnance\nseeker:\n  ref: components/a.yaml\n",
            Resolver(cycle)));
        Assert.Contains("Circular", cycleError.Message, StringComparison.Ordinal);

        // The frozen allowlist's only legal nested refs target leaf rf_* components,
        // so typed composition cannot exceed depth two today. ResolveReference uses
        // this exact depth boundary guard; exercise it directly for future nested types.
        for (int active = 0; active < 4; active++)
        {
            ConfigBaker.ValidateComponentReferenceDepth(active);
        }

        for (int active = 4; active <= 6; active++)
        {
            var depthError = Assert.Throws<InvalidDataException>(() =>
                ConfigBaker.ValidateComponentReferenceDepth(active));
            Assert.Contains("maximum depth", depthError.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void OverrideTypeMismatchIsRejected()
    {
        (string modularYaml, Dictionary<string, string> resolver) = SplitSarhMissile();
        string mismatch = WithOverride(modularYaml, "seeker", "receiver: 7");
        var error = Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(mismatch, Resolver(resolver)));
        Assert.Contains("Cannot override YAML mapping with scalar", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OverrideReplacesNestedReferenceBeforeItIsResolved()
    {
        (string modularYaml, Dictionary<string, string> resolver) = SplitSarhMissile();
        const string ValidReceiverRef = "ref: components/sarh-receiver.yaml";
        const string MissingReceiverRef = "ref: components/missing.yaml";
        Assert.Contains(ValidReceiverRef, resolver["components/sarh-seeker.yaml"], StringComparison.Ordinal);
        var baseWithMissingNestedRef = new Dictionary<string, string>(resolver, StringComparer.Ordinal)
        {
            ["components/sarh-seeker.yaml"] = resolver["components/sarh-seeker.yaml"].Replace(
                ValidReceiverRef, MissingReceiverRef, StringComparison.Ordinal),
        };
        string variantYaml = WithOverride(modularYaml, "seeker",
            "receiver:\n  ref: components/sarh-receiver.yaml");
        byte[] expected = ConfigBaker.Bake(File.ReadAllText(
            Path.Combine(RepoConfigRoot(), "reference", "cold-war", "sarh-missile.yaml")));
        byte[] composed = ConfigBaker.Bake(variantYaml, Resolver(baseWithMissingNestedRef));
        Assert.Equal(expected, composed);
    }

    [Fact]
    public void FileBackedResolverUsesTheRootAndRejectsLinkedComponents()
    {
        using var temp = new TemporaryDirectory();
        string authoring = Directory.CreateDirectory(Path.Combine(temp.Path, "authoring")).FullName;
        Directory.CreateDirectory(Path.Combine(authoring, "components"));
        (string modularYaml, Dictionary<string, string> resolver) = SplitSimple(
            File.ReadAllText(Path.Combine(RepoConfigRoot(), "reference", "modern", "aesa-radar.yaml")),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["aperture"] = "radar_aperture",
                ["waveform"] = "rf_waveform",
                ["receiver"] = "rf_receiver",
                ["tracker"] = "radar_tracker",
            });
        foreach (var component in resolver)
        {
            File.WriteAllText(Path.Combine(authoring, component.Key), component.Value);
        }

        Assert.Equal(ConfigBaker.Bake(File.ReadAllText(Path.Combine(RepoConfigRoot(), "reference", "modern", "aesa-radar.yaml"))),
            ConfigBaker.Bake(modularYaml, authoring));

        string linkedRoot = Path.Combine(temp.Path, "authoring-link");
        CreateDirectoryLink(linkedRoot, authoring);
        try
        {
            var rootError = Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(modularYaml, linkedRoot));
            Assert.Contains("source root", rootError.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(linkedRoot);
        }

        string outside = Directory.CreateDirectory(Path.Combine(temp.Path, "outside")).FullName;
        string outsideReceiver = Path.Combine(outside, "receiver.yaml");
        File.WriteAllText(outsideReceiver, resolver["components/receiver.yaml"]);
        string linked = Path.Combine(authoring, "components", "receiver.yaml");
        File.Delete(linked);
        bool fileLinkCreated = false;
        try
        {
            File.CreateSymbolicLink(linked, outsideReceiver);
            fileLinkCreated = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Fall back to a directory junction below the root when file symlinks need a privilege.
        }

        if (fileLinkCreated)
        {
            try
            {
                var fileLinkError = Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(modularYaml, authoring));
                Assert.Contains("links", fileLinkError.Message, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                File.Delete(linked);
            }
        }
        else
        {
            string junction = Path.Combine(authoring, "linked-outside");
            CreateDirectoryLink(junction, outside);
            try
            {
                string junctionYaml = WithRefPath(modularYaml, "receiver", "linked-outside/receiver.yaml");
                var junctionError = Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(junctionYaml, authoring));
                Assert.Contains("links", junctionError.Message, StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                Directory.Delete(junction);
            }
        }
    }

    private static (string ModularYaml, Dictionary<string, string> Resolver) SplitSarhMissile()
        => SplitSarhSource(File.ReadAllText(Path.Combine(RepoConfigRoot(), "reference", "cold-war", "sarh-missile.yaml")));

    private static (string ModularYaml, Dictionary<string, string> Resolver) SplitSarhSource(string inlineYaml)
    {
        YamlMappingNode root = ParseMapping(inlineYaml);
        var resolver = new Dictionary<string, string>(StringComparer.Ordinal);
        var replacements = new Dictionary<string, YamlNode>(StringComparer.Ordinal);
        foreach ((string field, string type) in new[]
        {
            ("aero", "ordnance_aero"),
            ("motor", "ordnance_motor"),
            ("guidance", "ordnance_guidance"),
        })
        {
            string path = $"components/sarh-{field}.yaml";
            resolver.Add(path, ComponentYaml(type, RequiredChild(root, field)));
            replacements.Add(field, Ref(path));
        }

        if (root.Children.TryGetValue(new YamlScalarNode("rcs"), out YamlNode? rcsNode))
        {
            resolver.Add("components/sarh-rcs.yaml", ComponentYaml("rcs_profile", rcsNode));
            replacements.Add("rcs", Ref("components/sarh-rcs.yaml"));
        }

        var seeker = (YamlMappingNode)RequiredChild(root, "seeker");
        var receiver = (YamlMappingNode)RequiredChild(seeker, "receiver");
        resolver.Add("components/sarh-receiver.yaml", ComponentYaml("rf_receiver", receiver));
        var seekerBody = new YamlMappingNode();
        foreach (var pair in seeker.Children)
        {
            if (pair.Key is not YamlScalarNode { Value: string key })
            {
                throw new InvalidOperationException("Test fixture requires scalar mapping keys.");
            }

            if (key == "receiver")
            {
                seekerBody.Add(new YamlScalarNode(key), Ref("components/sarh-receiver.yaml"));
            }
            else if (key is "front_end" or "ccm")
            {
                string path = key == "front_end"
                    ? "components/sarh-seeker-front-end.yaml"
                    : "components/sarh-seeker-ccm.yaml";
                resolver.Add(path, ComponentYaml(key == "front_end" ? "rf_front_end" : "rf_ccm", pair.Value));
                seekerBody.Add(new YamlScalarNode(key), Ref(path));
            }
            else
            {
                seekerBody.Add(new YamlScalarNode(key), pair.Value);
            }
        }

        resolver.Add("components/sarh-seeker.yaml", ComponentYaml("ordnance_seeker", seekerBody));
        replacements.Add("seeker", Ref("components/sarh-seeker.yaml"));
        return (Serialize(ReplaceRootValues(root, replacements)), resolver);
    }

    private static (string ModularYaml, Dictionary<string, string> Resolver) SplitSimple(
        string inlineYaml,
        Dictionary<string, string> componentTypes)
    {
        YamlMappingNode root = ParseMapping(inlineYaml);
        var resolver = new Dictionary<string, string>(StringComparer.Ordinal);
        var replacements = new Dictionary<string, YamlNode>(StringComparer.Ordinal);
        foreach (var pair in root.Children)
        {
            if (pair.Key is not YamlScalarNode { Value: string key } ||
                !componentTypes.TryGetValue(key, out string? type))
            {
                continue;
            }

            string path = $"components/{key}.yaml";
            resolver.Add(path, ComponentYaml(type, pair.Value));
            replacements.Add(key, Ref(path));
        }

        return (Serialize(ReplaceRootValues(root, replacements)), resolver);
    }

    private static Func<string, string> Resolver(Dictionary<string, string> components) =>
        path => components.TryGetValue(path, out string? source)
            ? source
            : throw new InvalidDataException($"Missing component file '{path}'.");

    private static void CreateDirectoryLink(string linkPath, string targetPath)
    {
        try
        {
            Directory.CreateSymbolicLink(linkPath, targetPath);
            return;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new InvalidOperationException("Could not create a directory symlink for the link-rejection test.", error);
            }
        }

        var start = new ProcessStartInfo("cmd.exe",
            $"/d /c mklink /J \"{linkPath}\" \"{targetPath}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using Process? process = Process.Start(start);
        if (process is null)
        {
            throw new InvalidOperationException("Could not start cmd.exe to create a junction for the link-rejection test.");
        }

        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Could not create a directory junction for the link-rejection test: {output}");
        }
    }

    private static YamlMappingNode ParseMapping(string yaml)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        return (YamlMappingNode)stream.Documents[0].RootNode;
    }

    private static string Serialize(YamlNode root)
    {
        var stream = new YamlStream(new YamlDocument(root));
        using var writer = new StringWriter();
        stream.Save(writer, assignAnchors: false);
        return writer.ToString();
    }

    private static string ComponentYaml(string componentType, YamlNode spec)
    {
        var root = new YamlMappingNode();
        root.Add("component", componentType);
        root.Add("spec", spec);
        return Serialize(root);
    }

    private static YamlMappingNode Ref(string path)
    {
        var reference = new YamlMappingNode();
        reference.Add("ref", path);
        return reference;
    }

    private static YamlNode RequiredChild(YamlMappingNode mapping, string key) =>
        mapping.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? value)
            ? value
            : throw new InvalidOperationException($"Test fixture is missing '{key}'.");

    private static YamlMappingNode ReplaceRootValues(
        YamlMappingNode source,
        Dictionary<string, YamlNode> replacements)
    {
        var result = new YamlMappingNode();
        foreach (var pair in source.Children)
        {
            if (pair.Key is not YamlScalarNode { Value: string key })
            {
                throw new InvalidOperationException("Test fixture requires scalar mapping keys.");
            }

            result.Add(new YamlScalarNode(key),
                replacements.TryGetValue(key, out YamlNode? replacement) ? replacement : pair.Value);
        }

        return result;
    }

    private static string WithOverride(string modularYaml, string field, string overrideYaml)
    {
        YamlMappingNode root = ParseMapping(modularYaml);
        var target = (YamlMappingNode)RequiredChild(root, field);
        target.Add(new YamlScalarNode("override"), ParseMapping(overrideYaml));
        return Serialize(root);
    }

    private static string WithReferenceSibling(string modularYaml, string field, string key, string value)
    {
        YamlMappingNode root = ParseMapping(modularYaml);
        var target = (YamlMappingNode)RequiredChild(root, field);
        target.Add(new YamlScalarNode(key), new YamlScalarNode(value));
        return Serialize(root);
    }

    private static string WithRefPath(string modularYaml, string field, string path)
    {
        YamlMappingNode root = ParseMapping(modularYaml);
        var target = (YamlMappingNode)RequiredChild(root, field);
        target.Children[new YamlScalarNode("ref")] = new YamlScalarNode(path);
        return Serialize(root);
    }

    private static string WithSpecKey(string componentYaml, string key, string value)
    {
        YamlMappingNode root = ParseMapping(componentYaml);
        var spec = (YamlMappingNode)RequiredChild(root, "spec");
        spec.Add(new YamlScalarNode(key), new YamlScalarNode(value));
        return Serialize(root);
    }

    private static string WithRootKey(string componentYaml, string key, string value)
    {
        YamlMappingNode root = ParseMapping(componentYaml);
        root.Add(new YamlScalarNode(key), new YamlScalarNode(value));
        return Serialize(root);
    }

    private static string RepoConfigRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (DirectoryInfo? directory = new(start); directory is not null; directory = directory.Parent)
            {
                string candidate = Path.Combine(directory.FullName, "configs");
                if (File.Exists(Path.Combine(candidate, "reference", "README.md")))
                {
                    return candidate;
                }
            }
        }

        throw new DirectoryNotFoundException("Could not locate the repository configs directory from the test host.");
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("skydwell-composition-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
