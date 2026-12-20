# Automated review

Commit: e340c2c2533bf30116f5eee911513f2366ce2dfa

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

CHANGES_REQUESTED
SCOPE: continue - The commit remains within the authorized Phase 4D-1 checkpoint and does not expand into out-of-scope systems; the remaining blockers are technical correctness gaps in MAWS association, hybrid-GNC fusion consumption, and schema validation, so another fix commit is required rather than closing the objective.

# Scope assessment

The reviewed change is in scope for the Phase 4D-1 objective: it wires hybrid GNC state into `OrdnanceDynamics.StepGuided`, adds the standalone IRST/MAWS/LWR roles and persistence, extends `SimWorld` pools and hashes, updates the three schema/contract docs, and adds gate tests. `configs/` remains untouched as claimed. The automatic hot-file warning is not, by itself, a scope violation, but it is consistent with the concentration of changes in the new EO/IR and hybrid-GNC surfaces.

Several prior findings are addressed: `DigitalHybridGnc` is now consumed by guided ordnance dynamics, `WriteChannelBankHash` covers `PositionCovM2`, cued blind LRF shots are FOR-gated, `lrf_surface_albedo` is persisted, solar exclusion selects an authored band, kernel method signatures are reflected in the blindness test, and world-side LWR evaluation filters self-owned emissions. However, the MAWS duplicate-slot fix is incomplete, and the hybrid-GNC integration still leaves fused outputs unused and mishandles the auxiliary `t_go` slot.

# Findings

## 1. MAWS still creates duplicate threat slots for a newly seen target with multiple primitives in one frame

`MawsKernel.Evaluate` only associates primitives against slots already present in `prior`; every unmatched primitive is appended to `pendingLos` / `pendingIrr`. After updating existing slots, the pending loop inserts each pending detection into a separate free slot without checking pending-to-pending angular separation:

- Matching uses `FindBestSlot(in prior, ...)`, so a second primitive from a target that has no prior slot cannot match the slot created from the first primitive in the same frame.
- The pending insertion loop allocates one slot per pending entry, with no `AssociationGateRad` clustering and no association against slots created earlier in the same frame.
- Thus the first frame of a burning missile producing plume/skin primitives, or any first-frame multi-primitive target, still consumes multiple threat slots and multiple `CueToken`s for one threat. This can exhaust the 4–8 slot table and produce duplicate confirmations/cues.

The collision test in `IrMawsCbiiConfirmsClosingThreatRejectsFlaresCrossingTargetsAndSameFrameCollisions` first seeds slot 0 with `one` and only then sends `twoClose`; it therefore exercises only the existing-slot path and cannot catch the first-frame duplicate case. The handoff statement that association “never allocate[s] duplicate threat slots” is broader than the implementation. Location: `SimCore/MawsKernel.cs:404` (pending collection/insertion; around lines 401–490).

## 2. Hybrid GNC guidance does not consume the fused auxiliary `t_go`, and the closing-speed branch does not recompute `tGo`

`OrdnanceDynamics.StepGuided` populates slot `[3]` with `track.EstimatedTimeToGoS`, and `HybridGncKernel.FuseChannels` exposes a fused `TimeToGoS`; however, the hybrid guidance branch only reads `hybrid.Valid`, `hybrid.HasValidRangePrior`, `hybrid.FusedPositionM`, and `hybrid.LosDirWorld`. There is no read of `hybrid.TimeToGoS`.

In the hybrid Cartesian branch, when measured closing speed is not greater than 1, the code assigns `closingSpeed = track.ClosingSpeedMps` only after the `tGo = range / closingSpeed` branch. It does not recompute `tGo` from that assigned closing speed and does not fall back to the fused auxiliary value. When the primary track is invalid, the code clears slot `[3]`, so secondary/datalink-only fallback also loses any auxiliary `t_go` contribution. This leaves the criterion’s Auxiliary/Optical-Expansion `t_go` channel unable to affect hybrid guidance in those cases. Location: `SimCore/OrdnanceDynamics.cs:300` (hybrid Cartesian closing-speed/tGo block; around lines 294–310).

## 3. Auxiliary `t_go` slot is treated as a LOS candidate during fusion

`HybridGncKernel.FuseChannels` iterates all four slots and treats every `Valid` sample as a possible LOS source as soon as `LosDirWorld` and `LosRateRadps` are finite. The auxiliary slot is populated with `Valid = true` and `TimeToGoS` only, leaving `LosDirWorld` as the finite zero vector, `LosRateRadps = 0`, and `AngleVarRad2 = 0`. The zero angle variance is converted to the default `1e-4`, which can be smaller than a legitimate range-bearing channel’s stated angular variance.

If the auxiliary slot wins that comparison, `ActiveSourceSlot` becomes `3` and `LosDirWorld` becomes `(0,0,0)`. That can discard a valid secondary/datalink LOS in bearing-only guidance or misreport the winning channel. The auxiliary slot should be excluded from LOS selection unless it carries a real LOS, or the kernel should explicitly separate `t_go`-only samples. Location: `SimCore/HybridGnc.cs:290` (fusion loop; around lines 276–305).

## 4. MAWS validator still accepts values outside the documented operating bounds

`Docs/SENSOR_SCHEMA.md` states that `role: maws` authors `look_down_clutter_factor` validated `0.3..0.6` and `solar_exclusion_half_angle_rad` validated `3°..5°`. `MawsSpec.Validate` accepts `LookDownClutterFactor` in `(0,1]` and `SolarExclusionHalfAngleRad` in `[0,0.5]` radians. The new `ValidatorsEnforceOperatingBoundsAndLrfBand` test only checks `MaxThreatSlots`, so these mismatches are untested. This is an incomplete resolution of the prior validator finding. Location: `SimCore/MawsKernel.cs:101` and `SimCore/MawsKernel.cs:136`.

## 5. LWR validator accepts radiometric bands despite the laser-lines-only schema

`LwrSpec.Validate` only requires a nonzero `SpectralBandMask`; `ConfigBaker.ReadLwr` parses any spectral band name. `Docs/SENSOR_SCHEMA.md` describes `role: lwr` `spectral_bands` as laser lines only, and the criterion’s default passband intent explicitly excludes `MwirCont`. As written, an authored LWR can accept `MwirCont`, `Uvc`, `Lwir`, etc., producing a non-laser LWR passband that contradicts the schema and the default exclusion invariant. Location: `SimCore/LwrKernel.cs:57`.

# Evidence and verification limits

No commands or write tools were available in this review, so I did not run `dotnet format`, builds, the Release or `SimInvariants` runners, `verify-configs`, or any tests. The supplied gate outputs and pass counts are treated as claims, not independently verified evidence. The review is based on the supplied Git diff and the referenced schema/handoff text.

The existing tests are not sufficient to support the claimed resolution of all prior findings: the MAWS same-frame test seeds an existing slot before testing multiple primitives, the hybrid tests do not assert consumption of fused `TimeToGoS` or a t_go-only auxiliary slot, and the validator tests omit MAWS look-down/solar bounds and LWR passband restrictions.

```findings
[
  {
    "severity": "medium",
    "title": "MAWS still allocates duplicate threat slots for same-frame multi-primitive detections of a new target",
    "location": "SimCore/MawsKernel.cs:404"
  },
  {
    "severity": "medium",
    "title": "Hybrid GNC guidance does not consume fused auxiliary t_go and leaves tGo unrecomputed after track closing-speed fallback",
    "location": "SimCore/OrdnanceDynamics.cs:300"
  },
  {
    "severity": "medium",
    "title": "Auxiliary t_go-only guidance slot is treated as a LOS candidate and can win ActiveSourceSlot with a zero direction",
    "location": "SimCore/HybridGnc.cs:290"
  },
  {
    "severity": "low",
    "title": "MAWS validator accepts look-down clutter and solar-exclusion values outside the documented bounds",
    "location": "SimCore/MawsKernel.cs:101"
  },
  {
    "severity": "low",
    "title": "LWR validator permits radiometric bands despite the laser-lines-only schema",
    "location": "SimCore/LwrKernel.cs:57"
  }
]
```
