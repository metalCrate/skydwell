using System;
using System.Collections.Generic;
using AircraftTuner.Engine;
using AircraftTuner.Model;

namespace AircraftTuner.Adapters;

/// <summary>
/// Controller-specific binding layer. The generic engine depends only on this interface; a new
/// controller law or settings family implements it and registers in <see cref="ControllerAdapterCatalog"/>
/// without changing the evaluator, gate engine, search, simulator or reporting code.
/// </summary>
public interface IControllerAdapter
{
    string Name { get; }

    /// <summary>Validates adapter compatibility, supported targets, authored defaults and anchor shapes.</summary>
    void Validate(TuningSpec spec, BaselineAssets baseline);

    /// <summary>Returns the unit-cube default vector derived from the authored baseline control law.</summary>
    double[] ComputeDefaultUnit(TuningSpec spec, BaselineAssets baseline);

    /// <summary>Computes weighted squared distance from the authored defaults in unit space.</summary>
    double RegularizationCost(TuningSpec spec, double[] unit);

    /// <summary>Builds and bakes one candidate asset in memory, optionally applying a plant perturbation.</summary>
    CandidateAsset Build(TuningSpec spec, BaselineAssets baseline, double[] unit, PerturbationSpec? perturbation);
}

/// <summary>
/// Explicit adapter registry. The engine resolves <c>controller.adapter</c> through this catalog only;
/// adding a controller family means adding its adapter project file and one entry here.
/// </summary>
public static class ControllerAdapterCatalog
{
    private static readonly string[] RegisteredNames = [GenericFbwAdapter.AdapterName];

    public static IReadOnlyList<string> Available => RegisteredNames;

    public static IControllerAdapter Resolve(string adapterName)
    {
        if (string.Equals(adapterName, GenericFbwAdapter.AdapterName, StringComparison.Ordinal))
        {
            return new GenericFbwAdapter();
        }

        throw new TuningSpecException(
            $"controller.adapter '{adapterName}' is not registered; available adapters: {string.Join(", ", RegisteredNames)}");
    }
}
