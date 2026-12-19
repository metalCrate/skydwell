# Modular YAML composition implementation handoff

Status: current

## Delivered behavior

`ConfigBaker` now resolves bake-time component references into the existing flat `.simdef` format. The shared authoring contract is [Modular YAML component composition](../CONTRACTS.md#modular-yaml-component-composition), cross-referenced from the airframe, ordnance, and sensor schema documents. No `SimCore` source, `.simdef` layout, or existing `configs/` asset changed.

- A standalone component has only `component` and `spec`, never `role`, and passes strict YAML structure validation. Unknown component types and unknown component root keys are rejected.
- Allowed fields accept an inline mapping or `{ ref: path, override?: mapping }`. The frozen 27-entry allowlist maps owner and field to one of 18 known component header types. `ref` siblings other than a non-null `override` mapping, unmapped refs, and type mismatches throw `InvalidDataException`.
- References are non-empty `.yaml`/`.yml` paths normalized with `SimDef.NormalizePackPath`. The `sourceRoot` overload uses a root-jailed resolver that checks the full candidate stays below the root, rejects reparse points including a linked `sourceRoot` itself, bounds YAML characters, validates strict structure, and rejects missing or non-regular files as `InvalidDataException`. The resolver callback overload receives normalized paths for in-memory use. Single-argument `Bake(source)` keeps inline behavior and throws the required missing-resolver message if it sees a ref.
- Raw component specs are cached per bake and never mutated. Each reference clones the raw spec, recursively merges the override on the clone, then resolves nested allowed refs. Mappings merge recursively; scalar or sequence overrides replace non-mapping values; mapping/non-mapping mismatches are rejected. Normal `Fields`/`Finish` and `SimDef.Load` validation then rejects unknown keys and invalid values in the composed body.
- Active normalized paths form a stack. Cycles throw before loading the referenced body, including when a raw nested cycle is found behind an invalid nested field. Nesting depth uses the shared guard at four active components (a fifth reference is rejected). The frozen allowlist currently limits schema-valid nesting to two, so the depth boundary is tested directly on the same production-used guard.
- `BakeDirectory` uses the root-jailed resolver for role assets and emits packs only for `role:` files. It structurally validates every standalone component file (header type, `spec` mapping, allowed nested refs and overrides) even when unreferenced, so malformed or dangling orphans fail `BakeDirectory`, `VerifyDirectory`, `PublishDirectory`, and `verify-configs` without producing a pack.
- Runtime-swappable `role: radar`, `role: rwr`, and `role: ew_pod` packs remain first-class `.simdef` assets for `sensor_mounts`.

## Tests added

`SimTests/ConfigCompositionTests.cs` adds 13 tests:

- Byte-for-byte and SHA-256 equivalence for the real Cold War SARH missile split into aero/motor/guidance/seeker/receiver components, a table-based airframe with all five airframe sections, and radar/RWR/EW assets including optional sensor sections.
- Coverage of every frozen allowlist entry and all 18 component header types, including ballistic `rcs`/`decoy`/`chaff_obscuration`, ordnance `rcs`, radar `front_end`/`ccm`, RWR/EW sections, and nested seeker `receiver`/`front_end`/`ccm`.
- Shared-component variants overriding `guidance.pn_gain` and `seeker.gimbal_limit_rad`, loading exact values through `SimDef.Load`, and confirming repeated base bakes are unchanged.
- Override replacing a nested base `ref` before resolution: a base `receiver.ref` points to a missing file, the outer override supplies the valid receiver, and composition is byte-identical to inline without loading the replaced path.
- Temporary-directory `BakeDirectory` integration with only role packs returned plus `SimDef.Load` and `VerifySensorMounts`, and malformed unreferenced orphan rejection for unknown type, dangling nested ref, anchor, and duplicate key.
- Strict negative tests for mismatched types, unmapped refs, forbidden siblings, unknown override/spec/root keys, role/component topology, traversal, absolute paths, missing files, no resolver, non-YAML refs, null override, self and two-path cycles, depth boundary, override type mismatch, and linked component/source-root paths.

## Verification

Final code is commit `842946487f322c2150e8ad3d4ee05b405ecf9629`.

| Gate | Result |
| --- | --- |
| `dotnet format --verify-no-changes --no-restore` | Exit 0; workspace-load warning only |
| `dotnet build -c Release -m:1 -nodeReuse:false` | 0 warnings, 0 errors |
| Standard `Skydwell.XunitRunner.dll` | total=644 passed=640 failed=0 skipped=4 |
| Invariant build `-p:SimInvariants=true` | 0 warnings, 0 errors |
| Invariant `Skydwell.XunitRunner.dll` | total=650 passed=646 failed=0 skipped=4 |
| `verify-configs configs/` | `atmospheres=1 terrains=1 config-set-hash=0x4d45631092f45cc8 airframes=3` |

The only skips are the same four pre-existing reference-CSV tests requiring `SKYDWELL_REFERENCE_ROOT`. Normal Release artifacts were rebuilt after the invariant run. `git diff --name-only` between the starting base and final code confirmed no `SimCore/` or `configs/` changes.

## Independent review rounds

All Pi reviews were static: the reviewer inspected the assigned commit and did not execute commands or tests; all verification above was executed by the lead.

1. Request 1038, run `5be6d43aafb64022925c38e6b104a281`, outcome 1039: **changes_requested** with four technical findings (sourceRoot reparse check, depth test reaching guard, silent symlink fallback, missing allowlist coverage). Report: [review-1038](../Handoffs/review-1038-5be6d43aafb64022925c38e6b104a281.md). Fixed in `14a7776fe421503632e15b769e38b67809b30221`.
2. Request 1041, run `c5e5cc1539f04485a157c0f6e08cc751`, outcome 1042: **changes_requested** with two technical findings (raw graph pre-scan validating an unmerged base spec, misleading invalid deep fixture). Report: [review-1041](../Handoffs/review-1041-c5e5cc1539f04485a157c0f6e08cc751.md). Fixed in `8429464`: removed raw graph loading entirely, retained active-cycle-only scan, and tested the production-used depth helper directly.
3. Request 1044, run `995957e5bd7145e9ab1148f8c8eb218c`, outcome 1045: **changes_requested**, explicitly **no technical defects found** and both review-1041 findings confirmed resolved. The sole finding is a scope/bookkeeping escalation: Moldarium's reviewer records report an unlinked objective and no accepted user approval for the task; the objective registered as event 1043 has `approval: null`, and the reviewer treats supplemental evidence of the direct user assignment as insufficient. Report: [review-1044](../Handoffs/review-1044-995957e5bd7145e9ab1148f8c8eb218c.md).

Open procedural item: the final technical review is clean, but an **approved** verdict is not recorded because Moldarium lacks an accepted objective for this direct user request. Clearing that requires user acceptance in Moldarium, not a code change.
