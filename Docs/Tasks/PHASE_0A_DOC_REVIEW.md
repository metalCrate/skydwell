---
title: "MilSim Ticket 0A — Documentation Review"
status: design-note
last_verified: "2026-12-14"
sources:
  - "../ROADMAP.md"
  - "../INDEX.md"
  - "../CONTRACTS.md"
---

# MilSim Ticket 0A — Documentation Review

## Objective

Give the [0B implementer](PHASE_0B_BOOTSTRAP.md) one consistent specification. Complete the independent review before starting the scaffold. Follow the [Skydwell review rule](../../AGENTS.md#skydwell-review-rule--no-self-approval).

## Allowed modifications

The reviewer writes the [Git report](../Handoffs/PHASE_0A_DOC_REVIEW.md) and Moldarium review events. A separate author may make minimal Markdown corrections for confirmed findings in the affected active documents. Leave code, assets, calibration, baselines and deferred features outside this ticket. Escalate unresolved design choices to the project owner.

## Pin the review scope

1. Identify the author or authors and one independent reviewer. Record their identities and the reviewer's Moldarium session. Read project status, recent events and prior report rounds.
2. Run `git status --short --untracked-files=all -- AGENTS.md Docs` and `git rev-parse --verify HEAD`. Require every in-scope source to be committed and match the reviewed tree. If sources are missing or dirty, record the gap and request a complete revision from the author before signing off.
3. Inventory the tree with `git ls-tree -r --name-only HEAD -- AGENTS.md Docs`. Pin the full SHA and use `git show <sha>:<path>` for evidence. Start at [INDEX](../INDEX.md), follow active links, and include AGENTS, both Phase 0 tickets, roadmap, build templates, conventions and accepted ADRs. Record exclusions. Use archive pointers to check supersession and research for context. Exclude handoffs from the specification.

## Review matrix

Record a result and file/section references for each row, including checks that pass.

| Check | Evidence to compare | Pass condition |
| --- | --- | --- |
| Authority and navigation | Index, front matter, sources, relative links and anchors | Targets resolve with Git path casing. Superseded pages point to their replacements. Each disputed rule has a clear controlling source. |
| Coordinates and units | ADR 0001, conventions, contract fields, frame tests | Trace the reference orientation, axis signs, round trip and conversion boundaries. Each quantity has one runtime unit. |
| Core interfaces | Contracts, C# rules, ADR 0002, build templates | Names, signatures, storage, dependency boundaries and compiler settings agree across examples and requirements. |
| Time and state | Contract clocks, lifecycle order, replay and scratch rules | Each update has one owner. Mutable state, ordering, snapshot validation and isolation have consistent definitions. |
| Scope and gates | Roadmap, design notes, AGENTS and 0B | Distinguish scaffold fixtures, later implementation and deferred hooks. Map each 0B gate to a command or fixture, expected result and required evidence. |

## Findings and rechecks

- Assign stable IDs such as `0A-001`. P0 blocks a coherent implementation or makes a mandatory gate impossible. P1 permits materially different implementations or incompatible pass criteria. P2 covers nonblocking clarity or navigation issues. Classify by impact.
- Cite both passages at the pinned revision, or the requirement and missing target. Show the competing interpretations, consequence and smallest resolving edit. Record owner and state. A proposed fix stays open until independently rechecked.
- The author commits corrections separately. The reviewer runs `git diff <previous-sha> <candidate-sha> -- AGENTS.md Docs`, repeats affected checks and cross-references, and records the new SHA and result for each ID. Reopen regressions. Preserve earlier evidence.

## Acceptance criteria

1. The independent reviewer records the complete matrix, coverage gaps, findings and verdict in the Git report. Use BLOCKED for incomplete coverage, CHANGES REQUESTED for open P0/P1 findings and PASS only with complete coverage and zero open P0/P1 findings. List remaining P2 items with owners.
2. Commit the report separately. Publish the review event using the fields in AGENTS.md, then read the event back and compare the reviewer, source SHA, report commit and open list with Git. A Moldarium revision number identifies bookkeeping only.
3. Close 0A only when the latest independent PASS covers the current source tree and both records agree. Keep 0B pending otherwise.
