# Project Bookkeeping (Moldarium)

- Use Moldarium for project bookkeeping (`moldarium status`, `moldarium knowledge search`).
- Record durable decisions, constraints, and non-obvious findings as `proposed` or `observed`
  via `moldarium knowledge put` (with `files` listed) or a `## Knowledge to record` section
  in handoffs (`moldarium knowledge promote <HANDOFF> --apply`).
- Do not write a knowledge record per slice or batch. A slice's semantics (rules, defaults,
  precedence, units, math) belong in its `Docs/design/*.md` doc and in `Docs/CONTRACTS.md` or
  the schema docs, updated in the same commit as the code. Batch status, commits, review IDs
  and test results belong in the checklist, `PHASE_3E_LOG.md` and Git. Record only a decision,
  invariant, finding or failed attempt a later slice might revisit, citing the doc in `files`.
- Before starting a checklist item or slice, run one Moldarium `knowledge_search` (MCP) or
  `moldarium knowledge search` for earlier decisions, findings and failed attempts on it.
  One search per slice is enough; skip it for pure bookkeeping.
- Use `rg`/`Select-String` for exact lookups: a known identifier, a table row, a line in a
  known file. Moldarium search is for "was this decided or tried before?", not for grep.
- Before creating, replacing or restructuring a document in `Docs/`, read `Docs/WRITING-DOCS.md`.
- Register a Moldarium objective (`objective_register`) and obtain user approval (`moldarium objective approve --as-user <event_id>`) before starting a new feature or calibration slice so reviews carry a confirmed objective link. For offline radar calibration with `RadarFitter`, follow [Docs/moldarium-procedure.md](Docs/moldarium-procedure.md).
- For approved objective work, call `batch_start` for the criterion before implementing. Pass its `batch_id` to `review_request`. When the criterion is ready for verification, call `batch_complete` with the candidate commit and checkable evidence. The user verifies the criterion separately.

## Skydwell review rule — no self-approval

- Anyone who wrote or changed the work under review may explain it and fix findings. Only an independent reviewer may sign off that revision or verify those fixes. Starting another session under the same identity does not establish independence.
- Keep the review report in Git under `Docs/Handoffs/`. Record the reviewer, reviewed Git commit, scope, evidence, verdict and outstanding finding IDs. Preserve earlier rounds.
- For authorized Pi reviews, use the project-bound MCP server. Call `review_request` with the full SHA, then `review_run` with the request ID and `review_wait` with the run ID. If a tool is missing or fails, report the error and IDs before trying another route. The runtime review helper is retired.
- A Pi review (`review_run`) records its own outcome when it completes: confirm `outcome_id` in the `review_wait` result. If it shows `outcome_error` instead, record the outcome yourself with that `run_id`. Record a manual review or recheck in Moldarium with the ticket, reviewer identity and session, full reviewed Git SHA, report path, verdict and all open IDs with severity and owner, and pass `run_id` whenever the report came from a Pi run. Use explicit "none" for an empty list. Record pending review separately from a completed review.
- Changes to reviewed content require a new review of the affected scope. Commit a review report with the next change, not in a commit of its own; the report cites the reviewed SHA. Resolve discrepancies between Git and Moldarium before closure. Only the user accepts Moldarium knowledge records.

## MilSim implementation checklist

This checklist applies to the MilSim simulator checkout. The [specification index](Docs/INDEX.md) and [build templates](Docs/BUILD_ENFORCEMENT.md) define the layout and settings.

- Run `dotnet format --verify-no-changes`.
- Run `dotnet build -c Release` and `dotnet test -c Release --no-build`. If `dotnet test` aborts at VSTest host startup with `Win32Exception (5)` in a desktop sandbox, run `dotnet SimTests/bin/Release/net8.0/Skydwell.XunitRunner.dll SimTests/bin/Release/net8.0/SimTests.dll` directly instead of writing ad-hoc reflection runners.
- Run `dotnet test -c Release -p:SimInvariants=true` in a separate clean CI job to compile `SIM_INVARIANTS` into `SimCore` and `SimTests` (or build with `-p:SimInvariants=true` and run `Skydwell.XunitRunner.dll`, then rebuild normal Release afterward).
- Run `dotnet run --project SimCli -c Release -- verify-configs configs/`. For new radar/platform/ordnance assets, prefer bake-time modular `component:`/`spec:` + `ref:`/`override:` files under `configs/components/` (see [CONTRACTS.md](Docs/CONTRACTS.md)) without churning unrelated packs.
- Confirm the allocation, replay hash, RNG vector and scratch isolation gates reported in the [C# rules](Docs/CSHARP_MILSIM_RULES.md#6-verification). Check v1 scope and report commands, results, allocations and calibration changes in the handoff.
