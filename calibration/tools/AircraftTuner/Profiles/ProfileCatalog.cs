using System;
using System.Collections.Generic;
using System.Linq;
using AircraftTuner.Model;

namespace AircraftTuner.Profiles;

/// <summary>Metadata a profile declares to the generic engine.</summary>
public sealed record AircraftProfile(
    string Id,
    string Description,
    IReadOnlyDictionary<string, string> SupportedPerturbations);

/// <summary>
/// Explicit aircraft profiles. This is the only source file that names the F-16 fixture;
/// all thresholds, limits, cases and parameter bounds live in strict specs.
/// </summary>
public static class ProfileCatalog
{
    public const string F16ProfileId = "f16-test";
    public const string SyntheticProfileId = "synthetic-fbw";
    public const string SupersonicProfileId = "f16a-supersonic";

    private static readonly IReadOnlyDictionary<string, string> StandardPerturbations =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["actuator_slew_scale"] = "Scales all three control.actuators.*_slew_rad_per_s fields; a test-side actuator-rate authority perturbation.",
            ["mass_scale"] = "Scales mass_kg only, leaving inertia and CG unchanged; ballast at the reference CG, not a CG shift.",
            ["elevator_control_power_scale"] = "Scales only the elevator-dependent increment (k_deltae) of each aerodynamic term that has a single elevator control axis: T0 + k_deltae * (T - T0), with T0 the zero-elevator slice. Zero-elevator coefficients, other control axes and actuator slew rates are unchanged.",
            ["aileron_control_power_scale"] = "Scales only the aileron-dependent increment (k_deltaa) of each aerodynamic term that has a single aileron control axis: T0 + k_deltaa * (T - T0), with T0 the zero-aileron slice. Zero-aileron coefficients, other control axes and actuator slew rates are unchanged.",
        };

    // The original subsonic research/test fixtures keep the exact kinds they shipped with.
    private static readonly IReadOnlyDictionary<string, string> FixedMassPerturbations = Subset(
        "actuator_slew_scale",
        "mass_scale");

    // The supersonic airframe is fueled, so mass_scale does not apply; true aerodynamic control-power
    // perturbations and the actuator-rate perturbation are supported.
    private static readonly IReadOnlyDictionary<string, string> SupersonicPerturbations = Subset(
        "actuator_slew_scale",
        "elevator_control_power_scale",
        "aileron_control_power_scale");

    private static readonly AircraftProfile F16 = new(
        F16ProfileId,
        "Approximate F-16 subsonic research/test fixture using the generic FBW control law; test-side engineering limits only.",
        FixedMassPerturbations);

    private static readonly AircraftProfile Synthetic = new(
        SyntheticProfileId,
        "Minimal synthetic generic-FBW trainer fixture for transferability checks; not a real aircraft.",
        FixedMassPerturbations);

    private static readonly AircraftProfile Supersonic = new(
        SupersonicProfileId,
        "Generic FBW 9g/-3g supersonic fighter profile for the Track B2 derived fueled airframe; test-side engineering limits only.",
        SupersonicPerturbations);

    public static AircraftProfile Resolve(string profileId) => profileId switch
    {
        F16ProfileId => F16,
        SyntheticProfileId => Synthetic,
        SupersonicProfileId => Supersonic,
        _ => throw new TuningSpecException($"unknown profile '{profileId}'; known profiles: {F16ProfileId}, {SyntheticProfileId}, {SupersonicProfileId}"),
    };

    private static IReadOnlyDictionary<string, string> Subset(params string[] kinds) =>
        kinds.ToDictionary(kind => kind, kind => StandardPerturbations[kind], StringComparer.Ordinal);

    public static void ValidatePerturbations(AircraftProfile profile, IReadOnlyList<PerturbationSpec> perturbations)
    {
        foreach (PerturbationSpec perturbation in perturbations)
        {
            if (!profile.SupportedPerturbations.ContainsKey(perturbation.Kind))
            {
                throw new TuningSpecException(
                    $"perturbations[{perturbation.Id}]: profile '{profile.Id}' does not support perturbation kind '{perturbation.Kind}'. Supported kinds: {string.Join(", ", profile.SupportedPerturbations.Keys)}");
            }
        }
    }
}
