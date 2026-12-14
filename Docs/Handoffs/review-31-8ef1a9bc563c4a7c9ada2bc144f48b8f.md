# Automated review

Commit: c9449c610afe9373101fdb1999208d1d9b7f9664

Model: openrouter/deepseek/deepseek-v4.1-flash-1017 (low)

INCONCLUSIVE

# Phase 1A contract review handoff

## Scope

Independent review of commit `c9449c610afe9373101fdb1999208d1d9b7f9664` against base `6b14a20fe43fa88e9ac07d9512ff60b03b9018f4`.

The diff is documentation-only:

- `Docs/CONTRACTS.md`: new Phase 1A world service contracts (atmosphere, terrain), baked asset format, compatibility/startup rules, path and config-hash rules.
- `Docs/Handoffs/PHASE_1A_CONTRACTS.md`: worked atmosphere/terrain examples, `.simdef` fixture bytes, `ConfigSetHash` vectors, and review decisions.

Focus areas were atmosphere formulas and examples, terrain LOS/curvature behavior, `.simdef` v1 envelope compatibility, and `ConfigSetHash` framing/fold vectors.

## Findings

### 1. Atmosphere contract and examples — no defect found

`Docs/CONTRACTS.md#atmosphere` specifies a dry standard atmosphere with explicit constants, layer break at 11,000 m geopotential, clamping, wind interpolation, gust behavior, and invalid-input handling. The formulas are internally consistent:

- Sea-level density `p0/(R*T0)` and sound speed `sqrt(gamma*R*T)` match the handoff table (`1.225000018 kg/m³`, `340.293988026 m/s`).
- The 11,000 m values match the troposphere formula (`216.65 K`, `0.363917648 kg/m³`, `295.069493509 m/s`).
- The 20,000 m values match the isothermal layer formula (`216.65 K`, `0.088034685 kg/m³`, `295.069493509 m/s`) within the stated tolerance.
- The handoff’s inverse conversion `z = r*h/(r-h)` is consistent with the contract’s `h = r*z/(r+z)`.
- Wind/gust semantics are deterministic and call-order independent as specified.

File references: `Docs/CONTRACTS.md` (Atmosphere), `Docs/Handoffs/PHASE_1A_CONTRACTS.md` (Atmosphere examples).

### 2. Terrain contract and examples — no defect found

`Docs/CONTRACTS.md#terrain` defines the LOS curvature term, earliest-hit rule, tangency/endpoint handling, zero-length behavior, and the distinction between local surface samples and LOS-corrected clearance. The handoff examples check out arithmetically:

- Flat vertical: hit at `(0,0,0)`, distance 10 m.
- Flat level: midpoint correction `≈1.47e-4 m`, below 0.001 m.
- Flat long chord: midpoint sagitta `≈5.886 m`, exceeding 5 m, so occluded.
- Slope vertical: hit at `(4,0,2)`, distance 4 m.
- Slope clear: minimum uncorrected clearance 3 m.
- Endpoint contact: hit at target, distance 4 m.
- Normals: flat `(0,0,1)`; slope `(-1,0,2)/sqrt(5)`.

No arithmetic or semantic inconsistency was found in the new terrain text.

File references: `Docs/CONTRACTS.md` (Terrain), `Docs/Handoffs/PHASE_1A_CONTRACTS.md` (Terrain examples).

**Verification limitation:** the existing `ITerrainService`, `TerrainRayHit`, and `SurfaceSample` signatures are not present in the diff, so actual signature compatibility could not be checked.

### 3. `.simdef` v1 envelope — no defect found

The header and section layouts are internally consistent:

- 20-byte file header: magic (8) + major (2) + minor (2) + role (2) + section count (2) + body length (4).
- 12-byte section header: section ID (2) + flags (2) + schema version (2) + reserved (2) + payload length (4).
- The fixture packs decode as role `0xFFFF` (65535), one required section ID 1, schema 1, reserved zero, four-byte payload `42` or `7`.
- Total file size is 36 bytes, matching `0x24` in the framing vectors.
- Required/optional section flag semantics align with the compatibility table.

File references: `Docs/CONTRACTS.md` (Phase 1A baked asset format, Version 1 envelope, Compatibility and startup), `Docs/Handoffs/PHASE_1A_CONTRACTS.md` (Pack and config identity vectors).

**Verification limitation:** the compatibility rules reference existing replay framing (`#replay-and-scratch`) and production role schemas that are not in the diff. Their exact byte layout and required-section expectations cannot be confirmed from the supplied evidence.

### 4. `ConfigSetHash` framing and fold vectors — fold verified, digests not recomputed

The framing description is coherent with the vectors:

- Count prefix `00 00 00 01` / `00 00 00 02`.
- Eight-byte big-endian length prefix `00 00 00 00 00 00 00 24` for each 36-byte pack.
- Pack envelope bytes remain little-endian; framing prefixes remain big-endian.

I verified the XOR fold by hand by splitting each supplied SHA-256 digest into four big-endian 64-bit words:

- `95ee2fee...45ddcff4` folds to `0x7249ccd054ec7f4a`.
- `77a7a229...c656060f` folds to `0x3c162a03d529a8f5`.

Both match the handoff table. The SHA-256 digests themselves were not recomputed and remain unverified.

**Clarification finding (not confirmed as a defect):** `Docs/CONTRACTS.md` says “Paths determine order and are not hashed as bytes,” while the handoff’s second vector says “`b.simdef` listed before `a.simdef`; ordinal order is `a.simdef` then `b.simdef`.” The expected hash pins one behavior, but the wording does not explicitly state whether the canonical hash order is the configured list order or ordinal-sorted path order. Recommend making this explicit so implementers do not preserve list order when ordinal order is intended, or vice versa.

File references: `Docs/CONTRACTS.md` (Compatibility and startup, final paragraphs), `Docs/Handoffs/PHASE_1A_CONTRACTS.md` (Pack and config identity vectors).

### 5. Process and reference integrity — open gaps

- The Moldarium record `skydwell.review.independence r1` is marked `[needs review: anchor_changed]`. No write tools are available, so this review report cannot be committed to Git or recorded in Moldarium, and the independence record cannot be closed here.
- The handoff says “Independent review is pending,” which is consistent with the current state.
- `Docs/Tasks/PHASE_1A_CONTRACTS.md` is referenced by the handoff but is not in the diff; its existence and contents could not be verified.
- The existing replay-framing section and existing terrain interfaces are referenced but not visible in the supplied evidence.

## Evidence

- Git diff for `c9449c610afe9373101fdb1999208d1d9b7f9664` against base `6b14a20fe43fa88e9ac07d9512ff60b03b9018f4`.
- `Docs/CONTRACTS.md` additions: Phase 1A world service contracts, baked asset format, compatibility/startup rules.
- `Docs/Handoffs/PHASE_1A_CONTRACTS.md`: worked examples and vectors.
- Arithmetic checks of atmosphere table values and terrain LOS examples.
- Manual decode of both 36-byte pack hex strings.
- Manual XOR-fold check of both supplied SHA-256 digests.
- Moldarium snapshot context: project revision 32; independence record in needs-review state.

## Verification limits

- No commands, tests, compilers, or runtime loaders were available. No tests were run.
- The two SHA-256 digests were not independently recomputed; only their XOR folds were verified against the supplied values.
- Existing terrain signatures (`ITerrainService`, `TerrainRayHit`, `SurfaceSample`) and replay framing (`#replay-and-scratch`) were not present in the diff, so compatibility was assessed only against the new textual contract.
- `Docs/Tasks/PHASE_1A_CONTRACTS.md` and any production role payload schemas were not visible.
- No write tools were available, so the review report was not committed and the Moldarium independence record was not updated.

## Conclusion

The new contract text and worked examples are internally consistent for atmosphere, terrain, pack structure, and XOR folding. No clear correctness or regression defect was found in the visible material. However, the SHA-256 vectors and existing interface/framing compatibility cannot be independently verified from the supplied evidence, and one ordering statement should be clarified. The review is therefore **INCONCLUSIVE** rather than approved.
