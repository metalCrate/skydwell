# Realism cleanup implementation handoff

Status: current

## Delivered scope and commit trail

The bounded realism cleanup is implemented on `main` in commit `29032beab6cc64e8005ed249ca407abe8c546480` over base `55b12c71a66b33ed26e9bfa04f5e36d91624035c`. It covers the nine-item delegated-issues log, Cold War reference/test tightening, the frozen smooth off-boresight antenna taper, optional missile-fin hinge-moment derating, and bounded global GNN association. The tracked contracts are [CONTRACTS](../CONTRACTS.md), [ORDNANCE_SCHEMA](../ORDNANCE_SCHEMA.md) and [KNOWN_ISSUES](../Tasks/KNOWN_ISSUES.md); the working measurement log is the gitignored `artifacts/task-realism-cleanup.md`.

Follow-up commit `bf8c77a41e6ba6eea1a8af8be0554c5546b8e089` changes only the ESA subarray taper SINR assertion and adds the first review report. No production code changed after `29032bea`.

## Measured compatibility and calibration changes

| Check | Before cleanup | After cleanup | Reason |
| --- | --- | --- | --- |
| Reference config-set hash | `0x06f3ab1fa295bd4f` | `0x4d45631092f45cc8` | Only Slice 1 Cold War SARH capability/TVC opt-outs and MPRF `gate_gamma` 500 -> 25 change authored packs. Optional hinge zero/unset emits no section. |
| Default `monte-carlo-pk` digest (200 trials/scenario, warmup 8) | `0xae489b757e6733c4` | `0x6d20f4d89a5dd4c9` | Smooth Gaussian power taper replaces the hard half-beam step for off-boresight RF gains. Fin hinge defaults to disabled and the Pk harness outcome digest did not move further under global GNN. |
| 160-trial Pk digest | `0x5f169518e957d8f5` | `0xe95f56270517fd9a` | Same taper effect, recorded at the tighter test sweep. |

No Pk physics was tuned to meet an assertion. At 160 trials the measured error baselines used for the tightened ceilings were lookdown position 3.9 m, RGPO-leading-edge position 31.6 m, and VGPO-RDC velocity 27.8 m/s; the new ceilings are 7.8 m, 50.0 m and 55.6 m/s. The burn-through sweep's fixed `-0.02` slack was removed and non-increasing Pk passed at the measured zero plateau. The final default Pk measured allocation gates remained PASS: radar-dwell 0 B over 76,000 substeps, EW/RWR 0 B over 16,000, chaff 0 B over 12,000, whole measured pass 0 B, allocating control 360,448 B over 4,096; timing 954.5 ms against a 30,000 ms budget, PASS.

## Deliberate limits

- The taper applies to the directional main/sidelobe pattern. The culler keeps its conservative mainlobe upper bounds and does not add ESA scan loss; the receiver and SARH kernel apply the shared helper and existing scan factor at their actual gain sites.
- Fin hinge derating is optional per missile and affects only fin throw and slew-rate limits at local wind-relative dynamic pressure. Zero preserves the legacy arithmetic path bit-for-bit. Airframe `FlightDynamics` and `ControlLaws` are untouched; delegated structural G-limit, motor, multipath, datalink, DRFM and subsystem issues remain in [KNOWN_ISSUES](../Tasks/KNOWN_ISSUES.md).
- GNN is globally optimal for each gated connected component with at most 32 tracks and 32 detections. Oversized components use deterministic greedy only on that component; dense large-scale exact assignment and latency work remain delegated. The exact solver uses `Cmiss = GateGamma + 1`; warmed zero-heap/zero-Gen0 and invariant checks cover both exact and fallback paths.

## Final verification after the review fix

These checks ran on `bf8c77a`, whose production content equals `29032bea`:

- `dotnet format --verify-no-changes --no-restore`: exit 0; only the tool's workspace-load warning was printed.
- `dotnet build -c Release -m:1 -nodeReuse:false`: succeeded, 0 warnings, 0 errors.
- Full standard xUnit runner: total 631, passed 627, failed 0, skipped 4. Focused `FrontEndEccmTests`: 30/30 passed.
- Invariant build `-p:SimInvariants=true`: succeeded, 0 warnings, 0 errors. Full runner: total 637, passed 633, failed 0, skipped 4. The six additional tests are the existing invariant-only tests; no new skips were added. Normal Release was rebuilt afterward.
- `verify-configs configs/`: exit 0, `atmospheres=1 terrains=1 config-set-hash=0x4d45631092f45cc8 airframes=3`.
- `monte-carlo-pk`: exit 0, digest `0x6d20f4d89a5dd4c9`, allocation and timing gates PASS as recorded above. The final run preceded the test-only follow-up; no production file changed.

## Independent review closure

Independent Moldarium review request 1033 ran `36435fe8898646dc934ad097f83bedc0` and recorded outcome 1034: **changes requested**, one Low finding that the ESA taper SINR tolerance could accept a pipeline regression ignoring the widened receive aperture. Its preserved report is [review 1033](review-1033-36435fe8898646dc934ad097f83bedc0.md).

Commit `bf8c77a` tightened the ratio tolerance to ±0.25% around the gain-derived expectation and added an explicit `actualRatio < 0.995` sentinel. Independent follow-up request 1035 ran `e4c42d7b0ed64083bbec846a5d71c25a` and recorded outcome 1036: **approved**, findings `[]`; report [review 1035](review-1035-e4c42d7b0ed64083bbec846a5d71c25a.md). No finding remains open. The reviewer did static review only; the verification results above are the lead's executed evidence, not an independent rerun.
