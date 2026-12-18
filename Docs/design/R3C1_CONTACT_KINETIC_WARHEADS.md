# R3-C-1a Contact-Fuzed and Kinetic Hit-to-Kill Warheads Note

Status: verified first R3-C warhead slice in Phase 3E batch B17, extended by B32 DLZ grid authoring
for zero-valued (contact-fuzed/kinetic) warheads (review #749 approved `b47ea36`, findings none).
Audit #7 remains **Partial**: distance/G-setback
arming, forward-canted fuze beam, per-target vulnerability profile and subsystem masks remain open.

## Problem

`TerminalLethality.ValidateWarhead` required `ProximityRadiusM > 0` and `FragMassKg > 0`, and
`Evaluate` always required `cpa.MissDistanceM <= ProximityRadiusM` even when the swept segment
passed directly through the target sphere. Contact-fuzed and kinetic hit-to-kill warheads were
therefore impossible to represent with the existing six-field `WarheadParameters`.

## Model

`WarheadParameters` layout, ordering, replay/snapshot serialization and `DlzGridConfig` YAML keys
are unchanged (no schema/layout change). Zero values now have explicit physical meaning:

- `ProximityRadiusM == 0`: **contact fuze**. The weapon detonates only on a direct hit
  (`cpa.MissDistanceM <= TargetRadiusM`); a miss outside the target radius does not detonate even
  if it would be inside a legacy positive proximity envelope. With `FragMassKg > 0`, the existing
  directed-fragment energy/belt model runs from the direct-hit CPA (clamped effective range 0.25 m,
  `coneFactor = 1` for direct hits), giving normal fragment lethality and subsystem rolls.
- `FragMassKg == 0`: **kinetic hit-to-kill**. Only a direct hit destroys the target; there is no
  fragment/blast charge (`FragDensityPerM2 = 0`, `DepositedEnergyJ = 0`), and the outcome is
  `Detonated = true, Kills = AirframeDestroyed` without consuming fragment-damage RNG. This holds
  even if a positive `ProximityRadiusM` was configured: a kinetic-only weapon is contact-triggered,
  so a proximity miss detonates nothing and kills nothing.
- **Direct-hit precedence:** a direct hit (`miss <= TargetRadiusM`) triggers a contact-fuzed
  fragmentation warhead even if the configured positive proximity radius is smaller than the
  target radius; the legacy non-direct proximity trigger still requires `miss <= ProximityRadiusM`
  and waits for true interior CPA (`cpa.FractionS < 1 - 1e-12`) so approaching tick endpoints do
  not fire early.
- **Arming:** the existing `ArmingDelayS` flight-time gate still applies to both contact-fuzed and
  kinetic hits; an unarmed direct impact does not detonate. Distance and G-setback arming modes
  are not yet modeled and remain open under R3-C #7.
- **Validation:** negative `ProximityRadiusM` or `FragMassKg` are rejected; `FragConeHalfAngleRad`,
  `LethalEnergyThresholdJ`, `TargetRadiusM` and nonnegative `ArmingDelayS` keep their prior bounds.
- **Legacy behavior:** warheads with positive proximity radius and positive fragment mass follow
  the existing proximity/direct-hit path and the B13 fragment energy/belt model unchanged. World
  `SimWorld` fuzing, Pk, reference configs and DLZ grids use positive values, so Pk digest/config
  hash are unchanged.
- **World spawn:** `SimWorld.SpawnOrdnance(..., hasWarhead: true)` validation is aligned with
  `TerminalLethality`: negative `ProximityRadiusM`/`FragMassKg` are rejected and zero values are
  accepted, so contact-fuzed and kinetic warheads can be spawned and resolved by multi-body
  `ResolveMultiBodyFuzesAndLethality` (kinetic direct hit consumes the weapon and applies
  `AirframeDestroyed` to the target airframe).

## Deferred under #7 / R3-C

- Distance arming and launch G-setback arming options (new authored parameters/schema required).
- Forward-canted RF/optical fuze beam trigger and fuze delay.
- Moving `TargetRadiusM` and aspect-dependent projected area/subsystem vulnerability masks onto a
  per-target `TargetVulnerabilityProfile` (drones/fighters/bombers/missiles distinct).
- DLZ grid YAML authoring: **implemented in B32** (`DlzBaker.ValidateGrid` now accepts
  nonnegative `proximity_radius_m` and `frag_mass_kg`, matching `TerminalLethality` and
  `SpawnOrdnance`; negative values remain rejected, other bounds unchanged). `bake-dlz` grids
  with `proximity_radius_m: 0` (contact-fuzed fragmentation) and/or `frag_mass_kg: 0` (kinetic
  hit-to-kill) are accepted and baked; the DLZ solver still uses `TerminalLethality.RunShot`
  detonation outcomes, so contact/kinetic cells register only direct-hit detonations.
- Blast overpressure and aspect-dependent sphere/vulnerability (#39 R3-C remainder).

## Verification

- `TerminalLethalityTests.ContactFuzedFragmentationTriggersOnlyOnDirectHit`: `ProximityRadiusM=0,
  FragMassKg=4.5`; 1.5 m miss inside 2 m target radius detonates, kills airframe; 5 m miss (inside
  legacy 12 m envelope) does not detonate or kill.
- `TerminalLethalityTests.KineticHitToKillTriggersOnlyOnDirectImpactAndIgnoresProximityRadius`:
  `FragMassKg=0, ProximityRadiusM=12`; 1 m direct miss detonates with zero fragment density/energy
  and `AirframeDestroyed` only; 5 m proximity miss gives no detonation/kills; pre-arm direct hit
  gives no detonation; negative `FragMassKg` throws.
- All 13 prior TerminalLethality tests (including B13 V_frag/belt tests) pass unchanged.
- `MultiBodySoaTests.KineticHitToKillSpawnsAndDestroysTargetInMultiBody`: kinetic warhead
  (`Prox=0,Frag=0,delay0`) spawned through `SimWorld.SpawnOrdnance` against a co-located target
  consumes the weapon on the first tick and applies `AirframeDestroyed` to the target airframe.
  `InvalidWarheadRejectedAtSpawn` now asserts negative proximity/fragment mass are rejected
  (zero values accepted; D2-logged old→new expectation).
- Full standard 485/481/0/4; `SIM_INVARIANTS` 487/483/0/4; format/build/config/Pk/analyzers pass;
  Pk digest baseline `0xae489b757e6733c4` unchanged; config hash `0xf2e7be50c99d562e` unchanged;
  timing 782.0 ms PASS (candidate455a0c7 was825.1 ms); allocation PASS.

## B32 DLZ zero-warhead authoring verification

- `DlzTests.DlzBakeAcceptsContactAndKineticZeroWarheads`: `proximity_radius_m: 0.0` with
  `frag_mass_kg: 4.5` parses and bakes; the loaded table has valid brackets and at least one
  `RMaxM > 0` direct-hit contact-fuzed detonation cell. `proximity_radius_m: 0.0` +
  `frag_mass_kg: 0.0` kinetic warhead parses and bakes a loadable table with valid brackets and
  at least one `RMaxM > 0` direct-hit detonation cell (the kinetic-cell assertion was added in B36).
  Negative `frag_mass_kg: -0.1` is rejected as `InvalidDataException`; the existing negative
  proximity test remains. No layout/schema/replay changes.
- B32 lead gate: format pass; Release 0w/0e; full standard 511/507/0/4; SIM_INVARIANTS
  513/509/0/4; config hash `0xf2e7be50c99d562e` unchanged; Pk digest
  `0xae489b757e6733c4` unchanged; analyzer fixtures pass; benchmark recorded in checklist.

## B36 kinetic DLZ detonation-cell verification (verified, review #771)

Status: verified test-only verification slice (review #771 approved `2c242db`, findings none after
fixing a Low Performance-log recording finding; code candidate `670383a`).

- `DlzTests.DlzBakeAcceptsContactAndKineticZeroWarheads` now also asserts that the kinetic
  (`frag_mass_kg: 0.0`, `proximity_radius_m: 0.0`) DLZ table registers at least one direct-hit
  detonation cell (`RMaxM > 0`) in addition to valid bracket ordering, matching the contact-fuzed
  assertion already present. This closes the B32/B33 verification-depth observation that kinetic
  warhead grids were only checked for successful bake/load. No production code, schema, assets or
  expectations changed; positive/contact/kinetic behavior is unchanged.
- B36 lead gate: format pass; Release 0w/0e; DlzTests 6/6; full standard 513/509/0/4;
  SIM_INVARIANTS 515/511/0/4; config hash and Pk digest unchanged; analyzer fixtures pass.
