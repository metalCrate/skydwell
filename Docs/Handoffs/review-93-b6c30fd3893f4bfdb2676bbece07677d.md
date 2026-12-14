# Automated review

Commit: b1a59516d143d52753929ceed198a4d25e58e507

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (low)

CHANGES_REQUESTED

## Scope

Reviewed the Phase 1J diff for schema-6 airframe packs, control-law implementation, flight integration, state hashing, replay gates, tests, and documentation. I did not run any commands or tests.

## Findings

### 1. Blocking: angle-of-attack knee is unbounded, so the soft limiter can overlap and exceed the alpha limits

Files: `SimCore/ControlLaws.cs` (`ControlSystem` alpha validation and `ControlLaws.Update`)

`ControlSystem` validates that alpha limits are ordered, bounded, and that `KneeLin` and `GainPerRad` are positive, but it does not constrain `KneeLin` relative to the command span `GainPerRad * (MaximumRad - MinimumRad)`.

`ControlLaws.Update` then applies:

```csharp
SoftFloor(
    SoftCeiling(raw, gain * (max - alpha), knee),
    gain * (min - alpha),
    knee)
```

The two soft regions are non-overlapping only when `2 * knee <= gain * (max - min)`. A pack with, for example, `maximum_deg: 8`, `minimum_deg: -6`, `gain_per_rad: 8`, and `knee_lin: 10` passes validation, but the composed limiter can produce a pitch command above the upper alpha-derived ceiling at `alpha = 0`. Larger knees are worse.

This contradicts the contract statement that the pitch command is “softly held between `gain_per_rad * (limit - alpha)` for both angle-of-attack limits.”

Required fix: either reject packs where `2 * KneeLin > GainPerRad * (MaximumRad - MinimumRad)` in `ControlSystem` (and add an invalid-pack test), or replace the two overlapping soft clamps with a single soft clamp that cannot overlap.

### 2. Non-blocking documentation/process issue: user decisions are recorded without an accepted record in the supplied context

File: `Docs/research/REFERENCE_AIRFRAMES.md`

The new section is headed `Decisions (user, 2026-12-14)` and records the calibration-prerequisite decisions. In the supplied project context, the corresponding `skydwell.flight.calibration-prerequisites r1` record is still `proposed`, not accepted. If these are the same decisions, the document should not present them as accepted user decisions until the record is accepted, or should explicitly mark them as pending confirmation.

## Evidence

- `SimCore/ControlLaws.cs`: `ControlSystem` alpha validation only checks ordering, `±π/2` bounds, positive knee, and positive gain.
- `SimCore/ControlLaws.cs`: `ControlLaws.Update` composes `SoftFloor(SoftCeiling(...))` using the same knee for both alpha limits.
- `SimCore/ControlLaws.cs`: `SoftCeiling` / `SoftFloor` are identity only outside the knee regions; overlapping knees break the “between” guarantee.
- `SimTests/ControlLawTests.cs`: the invalid-pack cases cover ordering, slew, load-factor knee, gain-schedule pressure ordering, and unknown keys, but not an oversized alpha knee.
- `Docs/CONTRACTS.md`: states the alpha command is softly held between the two alpha-derived limits.
- `Docs/research/REFERENCE_AIRFRAMES.md`: claims `Decisions (user, 2026-12-14)`; supplied context lists the calibration-prerequisites record as `proposed`.

## Verification limits

- I did not run `dotnet test`, `SIM_INVARIANTS`, format checks, `verify-configs`, analyzer fixtures, or `VerifyAssetFileHandling.ps1`.
- The handoff’s 75/75, 76/76, and local verification results are claims in the diff, not independently verified here.
- The diff shows the schema-6 state-hash update but not the snapshot read/write implementation; I could not independently confirm the snapshot payload path from the supplied diff alone. The added snapshot/scratch test is intended to cover it.
- Hosted CI has not run according to the handoff.
