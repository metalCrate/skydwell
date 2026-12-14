# Phase 0A documentation review

**Independent recheck recorded: PASS.** Round 4 (2026-12-14) verifies candidate `b76c46411757b374d2c5869b2c271db8359645e2` against round 3. Findings 0A-001 through 0A-012 are fixed and no P0, P1 or P2 finding remains open. Phase 0A acceptance criteria are met and Phase 0B is unblocked.

[Review procedure](../Tasks/PHASE_0A_DOC_REVIEW.md) · [Project review rule](../../AGENTS.md#skydwell-review-rule--no-self-approval)

## Review rounds

Append one section per round. Include date, source commit, authors, independent reviewer and Moldarium session, scope, exclusions, commands and verdict. Cite the resulting report commit in Moldarium after committing the round.

| Check | Result | Evidence at reviewed SHA | Finding IDs |
| --- | --- | --- | --- |
| Authority and navigation | Pass | Index authority order, ADR pointers and archive supersession pointers are explicit. All tracked relative Markdown targets and anchors resolve with Git path casing, and the C# topology now lists the analyzer and fixture directories. | |
| Coordinates and units | Pass | ADR 0001 and Conventions agree on ENU/FRD and the frame fixtures reproduce the stated signs. RNG reference vectors reproduce exactly. `_nm`, `_k` and `_kg_m3` are defined. | |
| Core interfaces | Pass | ADR 0002, Contracts and Build Enforcement agree on net8.0, InlineArray and unsafe-disabled; the scaffold contract, analyzer wiring and `AdvanceSteps(..., in PlayerInput input, ...)` now agree with the C# rules and allocation fixture. | |
| Time and state | Pass | Snapshot compatibility, hashing, RNG ownership, framed `ConfigSetHash` and scratch isolation agree, and the 0B primitive contracts are specified. | |
| Scope and gates | Pass | 0B contract scope, the Phase 1 verifier transition and the required fixture set map to commands and expected evidence. | |

## Findings and rechecks

| ID | Severity | Passages and impact | Owner | State | Fix commit | Independent recheck and evidence |
| --- | --- | --- | --- | --- | --- | --- |

End each round with open IDs by severity, any coverage gaps and the reason for the verdict.

## 2026-12-14 preliminary pass

- Source commit: `bddd1acf1a0e70882498b750ad7c4ce9556f290d`.
- Spec author of record: local repository owner. Codex authored the 0A procedure and conducted this preliminary pass in Moldarium session `skydwell-0a-pass-20261214`.
- Independent reviewer: unassigned.
- Verdict: BLOCKED. Independent coverage and sign-off are pending.
- Scope: Phase 0 entry points, the core build and state contracts, and tracked relative Markdown targets. Archive and research are background. Prior handoffs are outside the specification.
- Reproduction: use `git ls-files -- '*.md'` to list tracked Markdown and `git show <sha>:<path>` to inspect pinned sources. Resolve relative Markdown targets against the source directory and compare against tracked paths case-sensitively. Inspect the cited headings for each finding.

| Check | Result | Evidence | Finding IDs |
| --- | --- | --- | --- |
| Authority and navigation | Partial | Index authority and accepted ADR pointers are explicit. The tracked relative Markdown target check returned no missing paths. Anchor coverage remains pending. | |
| Coordinates and units | Partial | ADR 0001 and Conventions agree on the ENU and FRD frames. Cross-document unit and sign coverage remains pending. | |
| Core interfaces | Partial | ADR 0002 and the contracts agree on inline arrival storage. The scope of the contracts demanded in 0B needs a precise boundary. | 0A-001 |
| Time and state | Partial | Contracts define snapshot compatibility, hashing and scratch isolation. Full clock-ownership coverage remains pending. | |
| Scope and gates | Open | 0B and the implementation checklist leave the fixture verifier gate conditional. | 0A-001, 0A-002 |

| ID | Severity | Passages and impact | Owner | State |
| --- | --- | --- | --- | --- |
| 0A-001 | P1 | 0B Deliverables says to implement the core contracts and links the whole Contracts page. That page includes subsystem interfaces whose implementation is deferred by 0B Scope boundary and the roadmap. Implementers can reasonably ship a narrow scaffold or introduce all public subsystem types now. Enumerate the required 0B contracts and identify any stub surfaces explicitly. | Spec owner | Open |
| 0A-002 | P1 | AGENTS Phase 0B acceptance checks applies the config verification command once the verifier is available and calls every required check a closure condition. The 0B deliverable list omits the verifier. One implementation can close with no command and another must implement fixture validation. Specify the minimum fixture verifier and expected exit results, or put the gate wholly in Phase 1. | Spec owner | Open |

Open findings: 0A-001 and 0A-002 (P1). This preliminary pass did not establish the absence of other findings. The independent reviewer must complete the matrix and verify any corrections before closure.

## 2026-12-14 independent review round 2

- Source commit: `b0a56b3a80b7d5074aa4d1216100d9185c73f179` (clean for `AGENTS.md` and `Docs`; only untracked `.agent-sync/`).
- Author of record: local repository owner. Codex authored the 0A procedure and the preliminary pass. Neither authored this round.
- Independent reviewer: `pi` (openrouter/deepseek/deepseek-v4.1-flash-1017), Moldarium session `skydwell-0a-review-20261214`. Moldarium review request event `5`, titled `0A independent review`.
- Verdict: **CHANGES REQUESTED**. Open P1 findings block closure; correct the P1s, then commission an independent recheck of the affected scope.
- Scope: `AGENTS.md`, `Docs/INDEX.md`, `Docs/ROADMAP.md`, `Docs/CONTRACTS.md`, `Docs/CONVENTIONS.md`, `Docs/CSHARP_MILSIM_RULES.md`, `Docs/BUILD_ENFORCEMENT.md`, `Docs/Tasks/PHASE_0A_DOC_REVIEW.md`, `Docs/Tasks/PHASE_0B_BOOTSTRAP.md`, `Docs/Tasks/TEMPLATE.md`, ADR 0001/0002, and the active design notes `SENSOR_UNIFICATION`, `SENSORS_PROCESSING`, `SIMPLIFIED_FM`, `COMMON_PROBLEMS`, `VISUALIZATION`, `MILSIM_GPU_USAGE`, `MILSIM_R_OTHER` and `MILSIM_POST_V1`.
- Exclusions: `Docs/archive/` was checked only as supersession pointers; `Docs/research/` is background context; prior handoffs are outside the specification.
- Report commit: recorded in Moldarium after this commit; a report-only commit may cite the reviewed source SHA above.

### Reproduction and evidence

```text
git status --short --untracked-files=all -- AGENTS.md Docs
git rev-parse HEAD
git ls-tree -r --name-only HEAD -- AGENTS.md Docs
```

- A scripted check resolved every tracked relative Markdown link target and GitHub-style anchor against the tracked path set with exact casing. Missing targets: none. Bad anchors: none.
- A scripted front-matter check confirmed `title`, `status`, `last_verified` and `sources` on every non-template, non-handoff document; every `status` value is in the INDEX vocabulary; every relative `sources` target is tracked.
- SplitMix64 from initial state `1` produced `0x910A2DEC89025CC1` and `0xBEEB8DA1658EEC67`. The Xoroshiro128Plus 1.0 24/16/37 sequence produced `0x4FF5BB8DEE914928`, `0xF4BB636399EFC448`, `0x676CE74BB045E184`, `0x85A5E2153B0D8255` and `0xCE7F0A02DE29BA2D`, matching `Docs/CONVENTIONS.md` exactly.
- The `R0 Rz(yaw) Ry(pitch) Rx(roll)` construction with `R0 = [[0,1,0],[1,0,0],[0,0,-1]]` has determinant 1 and reproduces the level reference, yaw `+pi/2`, pitch `+pi/4` and roll `+pi/4` fixture rows in `Docs/CONVENTIONS.md`.

| Check | Result | Evidence | Finding IDs |
| --- | --- | --- | --- |
| Authority and navigation | Pass | INDEX authority order, accepted ADR pointers and archive `superseded_by` pointers are explicit. The tracked relative Markdown target and anchor check returned no missing paths and no bad anchors. Every active document carries status and verification metadata. | |
| Coordinates and units | Partial | ADR 0001 and Conventions agree on right-handed ENU/FRD, the ZYX mapping, signs and the frame fixtures; the RNG vectors reproduce. The authoring suffix list leaves `_nm` and temperature/density units ambiguous. | 0A-004, 0A-005 |
| Core interfaces | Partial | ADR 0002, Contracts and Build Enforcement agree on net8.0, C# 12, InlineArray and `AllowUnsafeBlocks=false`. 0B's required contract surface, custom analyzer wiring and several canonical sensor types are undefined or divergent. | 0A-001, 0A-003, 0A-006, 0A-007, 0A-008 |
| Time and state | Partial | Contracts define one packed handle, snapshot rejection and hashing, RNG state hashing, and scratch isolation consistently. 0B primitive APIs and `ConfigSetHash` folding remain underspecified. | 0A-001, 0A-010 |
| Scope and gates | Open | 0B contract scope, the fixture verifier and the required fixture set do not map cleanly to commands, fixtures and expected evidence. | 0A-001, 0A-002, 0A-009 |

| ID | Severity | Passages and impact | Owner | State | Fix commit | Independent recheck and evidence |
| --- | --- | --- | --- | --- | --- | --- |
| 0A-001 | P1 | 0B Deliverables says to implement the core contracts and links all of Contracts, while 0B Scope boundary defers atmosphere, terrain, radar and client physics. The 0B primitives (generational handle pool, deterministic random streams, fixed-capacity causal-event ring, snapshot and hash API) have no concrete signatures, capacities or stub rule in Contracts. Implementers can ship a narrow scaffold or all public subsystem types. Enumerate the exact 0B contract types and mark deferred surfaces as explicit stubs or out of scope. | Spec owner | Open (confirmed) | none | Pending |
| 0A-002 | P1 | AGENTS Phase 0B acceptance checks applies config verification "once the verifier is available" and also says to close 0B only after every required check passes; 0B Deliverables omits the verifier. One scaffold can close with no command and another must implement fixture validation. Specify the minimum `verify-configs` fixtures, command and exit results, or move the gate wholly to Phase 1. | Spec owner | Open (confirmed) | none | Pending |
| 0A-003 | P1 | BUILD_ENFORCEMENT Syntax-level enforcement requires a SimCore Roslyn syntax rule for interpolated strings and `+` concatenation; AGENTS requires each negative fixture to fail for its expected diagnostic and the handoff to record expected analyzer IDs. The repository topology in CSHARP_MILSIM_RULES section 1 and INDEX lists no analyzer or fixture project, and no diagnostic IDs, project reference or fixture location are defined. Scaffold layouts and acceptance evidence are incomparable. Add the analyzer and fixture projects to the topology and templates with fixed diagnostic IDs and wiring. | Spec owner | Open | none | Pending |
| 0A-004 | P2 | CONVENTIONS lists `_nm` in the authoring suffix set and the prose converts "NM to m". `_nm` is commonly read as nanometre and the suffix table does not say nautical mile, allowing a factor 1852 versus 1e-9 conversion for the same key. Define `_nm` as nautical mile or rename it `_nmi`. | Spec owner | Open | none | Pending |
| 0A-005 | P2 | CSHARP_MILSIM_RULES invariant 3 requires `IAtmosphereService.Sample` returning `temp_k` and `rho`, while CONVENTIONS' suffix inventory covers neither temperature nor density and SIMPLIFIED_FM uses `temp`. Schema authors must invent suffixes for required Phase 1 fields. Extend the inventory (for example `_k`, `_kg_m3`) and align the names. | Spec owner | Open | none | Pending |
| 0A-006 | P2 | SENSOR_UNIFICATION section 1 says `DetectionMeasurement` carries confidence and source ID; the canonical Contracts struct has neither. Authority resolves in favour of Contracts, but the subordinate note invites a divergent struct. Remove the extra fields from the note or add them canonically. | Spec owner | Open | none | Pending |
| 0A-007 | P2 | CSHARP_MILSIM_RULES section 5 names `RfEmission`, `ThermalSource`, `AcousticWave` and `PulseDescriptorWord` as exact contracts, but Contracts defines none of them; payloads exist only in design prose and the `PulseDescriptorWord` fields differ between SENSOR_UNIFICATION and SENSORS_PROCESSING. Phase 3 and 4 field-level divergence is possible. Add frozen field lists to Contracts or state subsystem ownership explicitly. | Spec owner | Open | none | Pending |
| 0A-008 | P2 | CSHARP_MILSIM_RULES invariant 3 and MILSIM_R_OTHER require the 4/3-Earth drop inside `ITerrainService.RaycastLos` and elevation-angle queries; the canonical `ITerrainService` exposes only `RaycastLos` and `SampleSurface`. Add the query to the contract or reword the requirement to an internal helper. | Spec owner | Open | none | Pending |
| 0A-009 | P2 | 0B Deliverables lists replay, scratch and allocation fixtures only, while AGENTS also requires RNG vector, coordinate-frame and analyzer negative fixtures, a config verifier and a dedicated finite/nonfinite invariant fixture. The "finite fixture" and the injected nonfinite case are not defined anywhere. The Exit gate cites the checks, so this is a checklist gap rather than a gate reversal. List the required fixture projects, cases and commands in 0B. | Spec owner | Open | none | Pending |
| 0A-010 | P2 | Contracts defines `ConfigSetHash` as XOR-folding the SHA-256 of "the complete versioned pack" while its comment says "baked *.simdef blobs" (plural). Per-pack XOR and one concatenated digest are both plausible, producing different 64-bit values for the same assets and breaking snapshot compatibility across implementations. State pack ordering and whether digests are per pack or concatenated. | Spec owner | Open | none | Pending |

Open IDs: P1 `0A-001`, `0A-002`, `0A-003`; P2 `0A-004`, `0A-005`, `0A-006`, `0A-007`, `0A-008`, `0A-009`, `0A-010`. No P0 findings. Fixes: none; all findings remain open.

Coverage gaps: research notes are background and were not treated as normative; archive pages were checked only for supersession; the checkout contains no implementation, so 0B build, analyzer, allocation and replay commands cannot run at 0A. Design notes were read for requirements that constrain Contracts and the 0B gates.

Verdict reason: open P1 findings 0A-001, 0A-002 and 0A-003 permit materially different 0B scaffolds or incomparable acceptance evidence. A PASS requires complete coverage and no open P0/P1 finding after an independent recheck. The earlier preliminary findings are preserved above and remain open.

## Author response to independent round 2

Candidate specification commit: b78190a46ad5c40093d2472df6dd0f3b97e95766. Author: Codex. Independent recheck pending for every finding.

| Findings | Candidate correction |
| --- | --- |
| 0A-001, 0A-009 | Define the scaffold surface and list the verification fixtures. |
| 0A-002 | Put config verification and baking in Phase 1. |
| 0A-003 | Specify analyzer wiring, isolated projects, diagnostics and expected build outcomes. |
| 0A-004, 0A-005 | Define nautical miles, kelvin and density units and align atmosphere field names. |
| 0A-006, 0A-007, 0A-008 | Align the detection payload, assign field-contract ownership and clarify that the terrain angle calculation is internal. |
| 0A-010 | Define a single framed config-set hash with deterministic ordering. |

## 2026-12-14 independent recheck round 3

- Candidate commit: `b78190a46ad5c40093d2472df6dd0f3b97e95766`.
- Previous reviewed commit: `b0a56b3a80b7d5074aa4d1216100d9185c73f179`.
- Author response report commit: `7990e3b7c919439ef494040205c5d5d4f1d0a40b`.
- Independent reviewer: `pi` (openrouter/deepseek/deepseek-v4.1-flash-1017), Moldarium session `skydwell-0a-review-20261214`. Moldarium review request event `9`, titled `Phase 0A independent recheck`, assigned to `b78190a...`.
- Verdict: **CHANGES REQUESTED**. All round 2 findings are fixed, but a new P1 regression in the scaffold tick signature blocks closure.
- Scope: the full specification tree at the candidate because corrections touched `AGENTS.md`, `Docs/INDEX.md`, `Docs/CONTRACTS.md`, `Docs/CONVENTIONS.md`, `Docs/CSHARP_MILSIM_RULES.md`, `Docs/BUILD_ENFORCEMENT.md`, `Docs/Tasks/PHASE_0B_BOOTSTRAP.md`, and the cited design notes. Handoffs are not specification; the author response report was read for context.
- Exclusions: `Docs/archive/` as supersession pointers only; `Docs/research/` as background.
- Report commit: recorded in Moldarium after this commit; a report-only commit may cite the reviewed candidate SHA above.

### Reproduction and evidence

```text
git diff b0a56b3a80b7d5074aa4d1216100d9185c73f179 b78190a46ad5c40093d2472df6dd0f3b97e95766 -- AGENTS.md Docs
git show b78190a46ad5c40093d2472df6dd0f3b97e95766:<path>
```

- A scripted check of every tracked relative Markdown target and anchor in the candidate tree returned no missing targets and no bad anchors.
- `grep -rn InputFrame` returns only the new `Docs/CONTRACTS.md` tick row. `InputFrame` is not defined anywhere, while `PlayerInput` is defined in `Docs/CONTRACTS.md` and used by the locked `AdvanceSteps` signature and allocation fixture in `Docs/CSHARP_MILSIM_RULES.md`.
- `grep -rn "SimCore.Analyzers\|AnalyzerFixtures"` finds `Docs/BUILD_ENFORCEMENT.md` and `Docs/INDEX.md` but not the repository topology tree in `Docs/CSHARP_MILSIM_RULES.md` section 1.

| ID | Round 2 state | Recheck result | Evidence and residual |
| --- | --- | --- | --- |
| 0A-001 | Open P1 | **Fixed** | `Docs/CONTRACTS.md#phase-0b-scaffold-contract` now enumerates handles, RNG, events, tick, math, snapshot and scratch and limits the scaffold to those surfaces. Residual tick-signature conflict is tracked as 0A-012. |
| 0A-002 | Open P1 | **Fixed** | `AGENTS.md` moves config verification and production baking to Phase 1; `Docs/Tasks/PHASE_0B_BOOTSTRAP.md` leaves `verify-configs` and its fixtures to Phase 1. |
| 0A-003 | Open P1 | **Fixed (substantive)** | `Docs/BUILD_ENFORCEMENT.md` now names `SimCore.Analyzers/` (`netstandard2.0`), the project reference with `OutputItemType="Analyzer"`, `SKY001`/`SKY002`, `SimTests/AnalyzerFixtures/` standalone projects, per-case `RS0030` expectations and the clean control. `Docs/INDEX.md` names both directories. Residual topology drift is 0A-011. |
| 0A-004 | Open P2 | **Fixed** | `Docs/CONVENTIONS.md` defines `_nm` as nautical miles at exactly 1852 m. |
| 0A-005 | Open P2 | **Fixed** | `Docs/CONVENTIONS.md` adds `_k` and `_kg_m3`; `Docs/CSHARP_MILSIM_RULES.md` uses `density_kg_m3`/`temperature_k`; `Docs/design/SIMPLIFIED_FM.md` is aligned. |
| 0A-006 | Open P2 | **Fixed** | `Docs/design/SENSOR_UNIFICATION.md` no longer claims confidence and source ID fields on `DetectionMeasurement`. |
| 0A-007 | Open P2 | **Fixed** | `Docs/CSHARP_MILSIM_RULES.md` section 5 assigns Phase 3/4/post-v1 field ownership and requires freezing fields in Contracts before implementation. |
| 0A-008 | Open P2 | **Fixed** | `Docs/CSHARP_MILSIM_RULES.md` and `Docs/design/MILSIM_R_OTHER.md` now place the 4/3-Earth drop inside `RaycastLos` and internal elevation-angle calculations, not an extra interface method. |
| 0A-009 | Open P2 | **Fixed** | `Docs/Tasks/PHASE_0B_BOOTSTRAP.md` now lists coordinate, RNG, seeded-run, snapshot, scratch, allocation and NaN-injection fixtures and the analyzer fixture run. |
| 0A-010 | Open P2 | **Fixed** | `Docs/CONTRACTS.md` now defines count, per-pack length, byte order, path ordering and single-pack framing for `ConfigSetHash`. |

| ID | Severity | Passages and impact | Owner | State | Fix commit | Independent recheck and evidence |
| --- | --- | --- | --- | --- | --- | --- |
| 0A-011 | P2 | `Docs/CSHARP_MILSIM_RULES.md` section 1 still lists only `SimCore`, `SimCli`, `SimTests`, `configs`, `Docs` and `Client`; `Docs/BUILD_ENFORCEMENT.md` and `Docs/INDEX.md` now place the analyzer in `SimCore.Analyzers/` and fixtures in `SimTests/AnalyzerFixtures/`. The topology tree is stale and a reader following only the C# rules will not find the analyzer project. Add both directories to the tree. | Spec owner | Open (new) | none | Pending |
| 0A-012 | P1 | `Docs/CONTRACTS.md#phase-0b-scaffold-contract` requires `AdvanceSteps(ref SimWorld world, in InputFrame input, int steps, double dt)`, but `InputFrame` is defined nowhere. `Docs/CONTRACTS.md` defines `PlayerInput`; `Docs/CSHARP_MILSIM_RULES.md` section 1 and the section 6 allocation fixture use `in PlayerInput input`. An implementer following the new 0B contract must invent or substitute a type, and the locked allocation fixture will not compile against it. Use `in PlayerInput input` in the scaffold row, or define `InputFrame` and update every locked signature and fixture consistently. | Spec owner | Open (new) | none | Pending |

Open IDs: P1 `0A-012`; P2 `0A-011`. Fixed: `0A-001` through `0A-010`. No P0 findings. Fix commits: the candidate `b78190a...` for the fixed IDs; none for the new IDs.

Coverage gaps: research notes are background; archive pages were checked only for supersession; the checkout still contains no implementation, so 0B build, analyzer, allocation and replay commands cannot run at 0A. The candidate's affected headings and every cross-reference from them were re-read.

Verdict reason: the round 2 P1 corrections hold, but new P1 `0A-012` makes the primary 0B tick signature contradictory and undefined. A PASS requires complete coverage and zero open P0/P1 findings after an independent recheck; P2 `0A-011` may remain open with its owner listed. The earlier rounds are preserved above.

## Author response to independent round 3

Candidate specification commit: b76c46411757b374d2c5869b2c271db8359645e2. Author: Codex.

- 0A-012 (P1): The scaffold now takes the canonical PlayerInput, matching the C# rules and allocation fixture.
- 0A-011 (P2): The C# rules topology now lists SimCore.Analyzers and SimTests/AnalyzerFixtures.

Both findings remain open pending independent recheck.

## 2026-12-14 independent recheck round 4

- Candidate commit: `b76c46411757b374d2c5869b2c271db8359645e2`.
- Previous reviewed commit: `b78190a46ad5c40093d2472df6dd0f3b97e95766`.
- Author response report commit: `429a5357686dbcda3df2832ea2b629dffb9282d2`.
- Independent reviewer: `pi` (openrouter/deepseek/deepseek-v4.1-flash-1017), Moldarium session `skydwell-0a-review-20261214`. Moldarium review request event `12`, titled `Phase 0A independent recheck of round 3 fixes`, assigned to `b76c464...`.
- Verdict: **PASS**. Both round 3 findings are fixed with no regression, and no P0, P1 or P2 finding remains open.
- Scope: the delta from `b78190a...` to `b76c464...` plus every cross-reference from the changed passages, and a repeat of the full-tree navigation, front-matter, coordinate, RNG and interface consistency checks.
- Exclusions: `Docs/archive/` as supersession pointers only; `Docs/research/` as background; handoffs are not specification.
- Report commit: recorded in Moldarium after this commit; a report-only commit may cite the reviewed candidate SHA above.

### Reproduction and evidence

```text
git diff b78190a46ad5c40093d2472df6dd0f3b97e95766 b76c46411757b374d2c5869b2c271db8359645e2 -- AGENTS.md Docs
git diff b76c46411757b374d2c5869b2c271db8359645e2 429a5357686dbcda3df2832ea2b629dffb9282d2 -- AGENTS.md Docs
git show b76c46411757b374d2c5869b2c271db8359645e2:<path>
```

- The candidate delta touches only `Docs/CONTRACTS.md`, `Docs/CSHARP_MILSIM_RULES.md` and the handoff. No other specification change was introduced.
- `grep -rn InputFrame` returns only the historical round 3 report text; the specification has no `InputFrame`. The scaffold row and the C# rules both use `AdvanceSteps(ref SimWorld world, in PlayerInput input, int steps, double dt)`.
- `Docs/CSHARP_MILSIM_RULES.md` section 1 now lists `SimCore.Analyzers/` and `SimTests/AnalyzerFixtures/`, matching `Docs/INDEX.md` and `Docs/BUILD_ENFORCEMENT.md`.
- A scripted full-tree check of every tracked relative Markdown target and anchor returned no missing targets and no bad anchors. Front matter and status metadata remain valid.

| ID | Round 3 state | Recheck result | Evidence |
| --- | --- | --- | --- |
| 0A-012 | Open P1 | **Fixed** | `Docs/CONTRACTS.md#phase-0b-scaffold-contract` now uses `in PlayerInput input`; the C# rules signature and allocation fixture are unchanged and compile-compatible. No `InputFrame` remains outside the historical report text. |
| 0A-011 | Open P2 | **Fixed** | `Docs/CSHARP_MILSIM_RULES.md` section 1 adds `SimCore.Analyzers/` and `SimTests/AnalyzerFixtures/`, agreeing with INDEX and the build templates. |

Open IDs: none. P0 findings: none. P1 findings: none. P2 findings: none. Fixed: `0A-001` through `0A-012`. Fix commits: `b78190a...` (0A-001 to 0A-010), `b76c464...` (0A-011 and 0A-012).

Coverage gaps: research notes remain background and archive pages were only checked for supersession. The checkout still has no implementation, so Phase 0B build, analyzer, allocation and replay gates remain Phase 0B evidence; they are not Phase 0A requirements.

Verdict reason: the round 3 P1 and P2 are corrected, the full matrix still passes, and no P0, P1 or P2 finding remains open. Ticket 0A acceptance criteria are met and Ticket 0B may start. The earlier rounds are preserved above and may not be altered.
