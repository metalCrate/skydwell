using System;
using System.Collections.Generic;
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

    private static readonly IReadOnlyDictionary<string, string> StandardPerturbations =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["actuator_slew_scale"] = "Scales all three control.actuators.*_slew_rad_per_s fields; a test-side actuator-rate authority perturbation.",
            ["mass_scale"] = "Scales mass_kg only, leaving inertia and CG unchanged; ballast at the reference CG, not a CG shift.",
        };

    private static readonly AircraftProfile F16 = new(
        F16ProfileId,
        "Approximate F-16 subsonic research/test fixture using the generic FBW control law; test-side engineering limits only.",
        StandardPerturbations);

    private static readonly AircraftProfile Synthetic = new(
        SyntheticProfileId,
        "Minimal synthetic generic-FBW trainer fixture for transferability checks; not a real aircraft.",
        StandardPerturbations);

    public static AircraftProfile Resolve(string profileId) => profileId switch
    {
        F16ProfileId => F16,
        SyntheticProfileId => Synthetic,
        _ => throw new TuningSpecException($"unknown profile '{profileId}'; known profiles: {F16ProfileId}, {SyntheticProfileId}"),
    };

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
