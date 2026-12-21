# Gen 4 IIR dual-band spectral compatibility

Status: current

This note defines why the Gen 4 imaging seeker's optional `DualBandSpectralGate` uses a one-sided, physical lower bound instead of a symmetric window around a slowly adapting spectral reference. The rule is implemented by `CpuIirRasterizer.SpectralCompatible` and applies only to candidate blobs after the seeker has established an active spectral reference. It is a tracking-consistency gate, not a claim to classify every aircraft and flare from one ratio.

## What the measured ratio means

The dual-band blob ratio is the signed MWIR residual sum divided by the signed SWIR residual sum over one connected component. It is valid only when both sums are positive and the quotient is finite. Invalid, non-positive, NaN or non-finite ratios fail closed while `DualBandSpectralGate` is enabled and an active reference exists. With no active reference the gate is bypassed; clearing the track clears the reference.

The calibrated aircraft templates do not all sit above one universal MWIR/SWIR threshold. The documented afterburning tail blends to roughly 4.8, but the dry military tail is roughly 0.264 because its strong plume SWIR dominates the total. The calibrated selective MTV flare fixture is roughly 0.45–0.65 observed across range. Dry-tail aircraft and MTV therefore overlap in an absolute low-ratio band. A rule that rejected every blob below 1.5 would misclassify a valid dry target and prevent the full dual-band seeker from tracking it.

## Rejection rule

Let `R` be a valid candidate blob's MWIR/SWIR ratio, `Rref` the established target reference and `K = TemplateAdaptMaxBrightnessRatio = 1.5`. Gen 4 uses the existing `TwoColorRatioThreshold` (default 1.5) as the hot-MTV floor `R_MTV`.

Accept a valid candidate if and only if:

```
R >= min(R_MTV, Rref / K)
```

There is no upper bound. Consequences:

- An IR-bright target with `Rref >= R_MTV * K` (at defaults, `Rref >= 2.25`) uses the absolute hot-source floor. A sudden drop into the low, SWIR-heavy MTV band is rejected, while any upward evolution is accepted. For example, `Rref = 4.0` rejects `R = 1.49` and accepts `R = 1.5`, `R = 8` and arbitrarily higher ratios. Acceptance of a high ratio does not raise `Rref`.
- A lower-reference target uses a track-relative downward bound. A dry target with `Rref = 0.264` accepts `R = 0.264`, `R = 0.18` and `R = 3.0`, but rejects an abrupt drop to `0.17`. The gate cannot spectrally discriminate an upward move from this target; spatial, kinematic and multi-blob tracking remain responsible for spectral decoys.
- After an accepted clean locked frame, the reference adapts only toward a cooler, SWIR-richer observation: an accepted ratio below `Rref` moves it down with a slow EMA gain of 0.05; an equal or higher ratio leaves it unchanged. Rejected frames never adapt it. This keeps a transient high-ratio plume/nozzle excursion from raising the lower bound and then rejecting the target's normal return to its dry baseline. It also keeps downward adaptation from being driven by the hot MTV-like candidates the gate exists to reject. The lower bound is therefore non-increasing during a track: adapting can only relax it, never ratchet it upward.

## Physical rationale and limits

Closing range, CO2-core attenuation, aspect and nozzle/plume separation can make MWIR-continuum and plume components grow relative to SWIR. Splitting a merged unresolved target into a hotter plume blob and a cooler nozzle blob can produce ratios well above the acquisition blend. Rejecting an upward ratio change is therefore not a valid flare test. Lower ratios are the characteristic being exploited: hot-SWIR MTV-like emission, or a sudden downward spectral step when the established target is IR-bright.

This rule intentionally does not reject a high-ratio spectral flare once a low-reference target is established. That is consistent with the Gen 4 architecture: matched-spectrum flares can still capture when spatial and kinematic separation is inadequate. The gate also has no new per-blob memory or truth input. `HasSpectralReference`, `SpectralReferenceRatio` and `LastSpectralRatio` remain the only spectral state; snapshots, hashes and replay determinism are unchanged.

The earlier symmetric window `[Rref/1.5, Rref*1.5]` was introduced as a fail-closed invalid-ratio hardening and is superseded by this note; historical handoffs preserve the earlier rule as history. Its upper bound was the source of real-target self-rejection in the 144-run IIR viewer ablation. Regression coverage in `Phase4CIirTrackerFixTests` asserts upward acceptance, the hot-source floor, the low-reference overlap case and rejecting an active-reference SWIR-heavy candidate. It also takes an actual rasterized target above the old upper bound and then returns it to its normal ratio for four consecutive frames, requiring continuous lock; this covers the upward-EMA ratchet found in review 1567. `Phase4CIirRasterizerTests.Gen4DualBandSpectralGateRejectsBrightSwirFlareWithinGateCounterfactual` continues to exercise counterfactual flare capture without the gate.
