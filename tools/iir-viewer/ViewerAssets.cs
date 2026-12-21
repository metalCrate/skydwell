using SimCli;
using SimCore;

namespace IirViewer;

/// <summary>
/// Viewer-owned scenario fixtures, baked at runtime through the existing public SimCli.ConfigBaker.
/// Nothing here changes a production asset or a SimCore/SimCli source file.
/// </summary>
internal static class ViewerAssets
{
    private const string AtmosphereYaml = """
        role: atmosphere
        origin_altitude_m: 0
        seed: 42
        wind:
          - altitude_m: 0
            velocity: { x_mps: 0, y_mps: 0, z_mps: 0 }
          - altitude_m: 2000
            velocity: { x_mps: 5, y_mps: 0, z_mps: 0 }
        """;

    // Copied from configs/synthetic-airframe.yaml so the standalone viewer needs no runtime path.
    private const string SyntheticAirframeYaml = """
        role: airframe
        meta:
          schema_version: 1
          status: draft
          sources: []
          estimates:
            - "Every value is synthetic test data and describes no real aircraft."
        mass_kg: 1000
        inertia: { x_kg_m2: 1600, y_kg_m2: 2100, z_kg_m2: 3200 }
        maximum_thrust_n: 1800
        right_wing:
          offset: { x_m: 0, y_m: 3, z_m: 0 }
          area_m2: 8
          lift_zero_lin: 0.25
          lift_slope_per_rad: 4.5
          drag_zero_lin: 0.03
          induced_drag_lin: 0.05
          incidence_limit_deg: 15
          control_limit_rad: 0.2
        horizontal_tail:
          offset: { x_m: -4, y_m: 0, z_m: 0 }
          area_m2: 2
          lift_zero_lin: 0
          lift_slope_per_rad: 2.8
          drag_zero_lin: 0.02
          induced_drag_lin: 0.05
          incidence_limit_rad: 0.25
          control_limit_rad: 0.25
        vertical_tail:
          offset: { x_m: -4, y_m: 0, z_m: -0.5 }
          area_m2: 1.5
          lift_zero_lin: 0
          lift_slope_per_rad: 2.8
          drag_zero_lin: 0.02
          induced_drag_lin: 0.05
          incidence_limit_rad: 0.25
          control_limit_rad: 0.2
        fuselage:
          offset: { x_m: 0, y_m: 0, z_m: 0 }
          area_m2: 1
          drag_zero_lin: 0.3
        """;

    private const string SpectralFlareYaml = """
        role: ballistic
        kind: flare
        mass_kg: 0.25
        caliber_m: 0.05
        dispersion_rad: 0.01
        cd_curve:
          - [0.0, 0.6]
          - [1.0, 0.7]
          - [3.0, 0.9]
        decoy:
          bloom_time_s: 0.2
          bloom_area_multiplier: 4.0
          burn_time_s: 4.5
          peak_intensity: 1.0
        flare_thermal:
          rise_time_s: 0.08
          burn_time_s: 4.5
          min_mass_fraction: 0.35
          thruster_force_n: 80.0
          thruster_burn_s: 0.8
          uvc_peak_wsr: 0
          near_uv_peak_wsr: 0
          swir_peak_wsr: 65.0
          mwir_cont_peak_wsr: 80.0
          mwir_plume_peak_wsr: 600.0
          lwir_peak_wsr: 80.0
        """;

    // Viewer-owned firing platform for the DIRCM scenario. It is a real SimWorld ordnance entity
    // with a real DIRCM mount; the beam still comes from DircmKernel through SimWorld.
    private const string DircmPodYaml = """
        role: ordnance
        launch_mass_kg: 10.0
        inertia_kgm2: [0.05, 1.0]
        reference:
          area_m2: 0.01
          length_m: 0.5
        aero:
          cx_k_lin: 1.0
          dist_from_cm_to_stab_m: 0.1
          wdk_lin: [0.05, 0.1, 0.1]
          drag_curve:
            - [0.0, 0.3]
            - [1.0, 0.4]
            - [3.0, 0.5]
        sensor_mounts:
          - kind: dircm
            asset: dircm.simdef
            offset_body_m: [0.0, 0.0, 0.0]
            mount_to_body: [0.0, 0.0, 1.0, 0.0]
        """;

    private const string DircmYaml = """
        role: dircm
        kind: laser
        emission_bands: [mwir_cont]
        power_w: 1000.0
        jitter_sigma_rad: 0.0
        divergence_rad: 0.01
        max_slew_rate_radps: 20.0
        modulation_frequency_hz: 0.0
        """;

    private static readonly Dictionary<int, SimDefSet> Cache = new();

    public static SimDefSet Load(IirCapabilityFlags caps)
    {
        int key = (int)caps;
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out SimDefSet? cached))
            {
                return cached;
            }

            SimDefSet loaded = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
            {
                ["air.simdef"] = ConfigBaker.Bake(AtmosphereYaml),
                ["airframe_ab.simdef"] = ConfigBaker.Bake(TargetAirframeYaml(afterburner: true)),
                ["airframe_mil.simdef"] = ConfigBaker.Bake(TargetAirframeYaml(afterburner: false)),
                ["missile.simdef"] = ConfigBaker.Bake(MissileYaml(caps)),
                ["spectral.simdef"] = ConfigBaker.Bake(SpectralFlareYaml),
                ["pod.simdef"] = ConfigBaker.Bake(DircmPodYaml),
                ["dircm.simdef"] = ConfigBaker.Bake(DircmYaml),
            });
            Cache.Add(key, loaded);
            return loaded;
        }
    }

    private static string TargetAirframeYaml(bool afterburner) =>
        SyntheticAirframeYaml + "\n" + $"""
            thermal_source:
              profile: default_aircraft
              afterburner_on: {(afterburner ? "true" : "false")}
              # Viewer-owned fighter-sized fixture geometry/surface finish (not production config).
              # The generic default's 12/3 m2 skin areas are much smaller than the exposed
              # fuselage/wing/tail surfaces of a roughly F-16-sized aircraft. Use a
              # representative ~40 m2 planform and 8 m2 rear projection, weathered-paint
              # emissivity and turbulent boundary-layer recovery. Both variants still use the
              # real thermal model's recovery temperature; no artificial skin glow is injected.
              length_m: 15.0
              fuselage_radius_m: 1.0
              skin_planform_area_m2: 40.0
              skin_frontal_area_m2: 8.0
              skin_emissivity: 0.92
              skin_recovery_factor: 0.90
            """;

    private static string MissileYaml(IirCapabilityFlags caps)
    {
        string capabilityList = caps == IirCapabilityFlags.None
            ? "[none]"
            : "[" + string.Join(", ", NamesFor(caps)) + "]";
        return $"""
            role: ordnance
            launch_mass_kg: 85.0
            inertia_kgm2: [0.25, 42.0]
            reference:
              area_m2: 0.0127
              length_m: 2.87
            aero:
              cx_k_lin: 1.0
              dist_from_cm_to_stab_m: 0.25
              wdk_lin: [0.1, 0.2, 0.2]
              drag_curve:
                - [0.0, 0.25]
                - [0.8, 0.28]
                - [1.2, 0.65]
                - [3.0, 0.42]
            motor:
              stages:
                - delay_s: 0.0
                  burn_time_s: 4.0
                  propellant_mass_kg: 27.0
                  sea_level_thrust_n: 12000.0
                  vacuum_thrust_n: 13500.0
            guidance:
              midcourse_hz: 0.0
              terminal_hz: 0.0
              pn_gain: 4.0
              apn_gain: 2.0
              cn_alpha_per_rad: 24.0
              cn_max: 10.0
              induced_drag_k: 0.03
              fin_cn_per_rad: 6.0
              fin_arm_m: 1.1
              fin_max_rad: 0.35
              fin_rate_radps: 8.0
              tvc_max_rad: 0.2
              tvc_rate_radps: 8.0
              tvc_arm_m: 1.3
              max_accel_mps2: 400.0
              max_aoa_rad: 0.45
              max_rate_radps: 6.0
              handoff_cone_rad: 1.0471975511965976
              rate_kp: 12.0
              aoa_kp: 5.0
              guidance_computer: digital_hybrid_gnc
              closing_speed_source: ins_or_optical_expansion
              nominal_closing_speed_mps: 520.0
              nav_sensors: [imu_ins, vertical_reference, roll_rate_damper]
            ir_seeker:
              kind: gen4_iir
              iir_capabilities: {capabilityList}
            """;
    }

    private static IEnumerable<string> NamesFor(IirCapabilityFlags caps)
    {
        if ((caps & IirCapabilityFlags.LocalBackgroundFilter) != 0) yield return "local_background_filter";
        if ((caps & IirCapabilityFlags.AgcIntegrationControl) != 0) yield return "agc_integration_control";
        if ((caps & IirCapabilityFlags.SilhouetteNcc) != 0) yield return "silhouette_ncc";
        if ((caps & IirCapabilityFlags.MultiBlobPersistence) != 0) yield return "multi_blob_persistence";
        if ((caps & IirCapabilityFlags.OpticalExpansionTgo) != 0) yield return "optical_expansion_tgo";
        if ((caps & IirCapabilityFlags.InsTerminalCoast) != 0) yield return "ins_terminal_coast";
        if ((caps & IirCapabilityFlags.DualBandSpectralGate) != 0) yield return "dual_band_spectral_gate";
    }
}
