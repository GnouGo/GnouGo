# December 15 planner qualification and offline follow-up

The [baseline](https://github.com/GnouGo/GnouGo/commit/062778c67620cc115c0dad329fcaa7f076b42727) ended with one verified scenario out of three. The follow-up used retained decisions only. It added **zero provider calls, zero tokens, €0 charges and no new business deliverable**. There is no new live latency or savings measurement. [Machine-readable evidence](dec15-offline.json) includes the full run IDs, source revisions, operator-log digests, tariffs, milestone intervals and retained file hashes.

## Outcomes and comparison

All seven plans were fresh. No plan, mapping, task or repair was imported. Calls and costs below are physical planning / execution, priced at captured tariffs. Token pairs are input / output. The public column counts bound / required returns. Requirement counts are those materialized at the stop, so a partially decomposed brief can show just one. Amazon 67661946 had nine original and two added obligations, all open. Technical checkpoints alone do not close a requirement.

| Scenario and source | Closed | Checkpoints | Public | Calls | Planning tokens | Execution tokens | Planning / execution EUR | Automatic work and operator involvement | Deliverable and independent check |
|---|---:|---:|---:|---:|---:|---:|---:|---|---|
| Amazon 0406cf0e | 0/9 | 4 | 0/1 | 27 / 0 | 356,464 / 24,355 | 0 / 0 | 0.941915 / 0 | One reconsideration, one invalidation, no operator answer | No visits or workbook |
| Amazon 53580743 | 0/9 | 1 | 0/1 | 14 / 0 | 151,534 / 7,620 | 0 / 0 | 0.387702 / 0 | One reconsideration, no operator answer | No visits or workbook |
| Amazon 67661946 | 0/11 | 5 | 0/1 | 67 / 0 | 1,044,195 / 44,079 | 0 / 0 | 2.632400 / 0 | Five replans, one authority answer, stopped on a technical question | No visits or workbook |
| SlimFaas 3da6a29a | 0/1 | 0 | Unknown | 4 / 0 | 12,773 / 3,807 | 0 / 0 | 0.047394 / 0 | Cancelled after a CI regression, no repair | No checkout or report |
| SlimFaas 7264a439 | 5/5 | 4 | 1/1 | 27 / 7 | 221,459 / 16,133 | 237,440 / 2,063 | 0.589839 / 0.561572 | No replan or clarification, delegated test approval | Private report verified, 8/8 changed paths read, four tests passed, three finding ranges checked |
| DeckCraft 7264a439 | 0/1 | 5 | 0/6 | 56 / 0 | 847,038 / 33,959 | 0 / 0 | 2.127013 / 0 | Eight replans, operator cancelled after repeated group failure | No publication or download |
| DeckCraft 062778c6 | 0/16 | 7 | 1/5 | 82 / 0 | 1,274,650 / 44,942 | 0 / 0 | 3.172155 / 0 | Six replans, no operator answer, financial refusal | No publication or download |

| Scenario and source | Active planning | Approval | Waiting and overhead | Execution | Verification | Elapsed |
|---|---:|---|---|---|---|---:|
| Amazon 0406cf0e | 20m04s | None | ~2s | None | None | 20m06s |
| Amazon 53580743 | 8m02s | None | ~1s | None | None | 8m03s |
| Amazon 67661946 | 53m08s | None | ~5m16s including clarification | None | None | 58m24s |
| SlimFaas 3da6a29a | 3m03s | None | ~6s | None | None | 3m09s |
| SlimFaas 7264a439 | 12m39s | Combined with waiting | 2m22s including approval after planning | 4m43s combined | Included in execution | 20m03s |
| DeckCraft 7264a439 | 24m56s | None | ~12s | None | None | 25m08s |
| DeckCraft 062778c6 | 38m16s | None | ~22s | None | None | 38m38s |

Active time comes from the session counter. Waiting is the approximate elapsed remainder, including startup, persistence and teardown. SlimFaas wall-clock planning took 12m58s, including ~19s outside active planning. Separate approval and verification durations were unavailable. The six unsuccessful sessions consumed **€9.308578 and 2h33m28s**. Amazon accounted for €3.962016 and 1h26m33s, DeckCraft €5.299168 and 1h03m46s, and cancelled SlimFaas €0.047394 and 3m09s. The sole success used **€1.151411 and 20m03s**. Totals use unrounded charges. An earlier Amazon startup stopped on a binary revision mismatch before campaign access.

## First divergence and recovery

All runs captured advisory progress with a six-call target. The table counts discovery calls with new evidence / all discovery calls and administrative reads / all evidence consultations. These categories overlap. An administrative read can be useful. Repetition means the same canonical strategy on unchanged useful state. Rejected steps and effective correction signals have different denominators. A replan can abandon a bad selection without fixing any behavior.

| Run | Discovery | Administrative reads | Rejected steps | Effective corrections | Repeated calls | Logical calls / estimated EUR since accepted behavior | Logical calls / estimated EUR since closure or start |
|---|---:|---:|---:|---:|---|---|---|
| Amazon 0406cf0e | 3/7 | 7/10 | 0 | 0 | None | 5 / 0.055488 | 27 / 0.444708 |
| Amazon 53580743 | 2/5 | 1/3 | 0 | 0 | None | 4 / 0.048463 | 14 / 0.176338 |
| Amazon 67661946 | 4/12 | 29/37 | 3 | 2 | 11, 39, 65, 66 | 15 / 0.299477 | 67 / 1.175925 |
| SlimFaas 3da6a29a | 0/1 | 0/0 | 0 | 0 | None | 4 / 0.029578 | 4 / 0.029578 |
| SlimFaas 7264a439 | 3/5 | 6/12 | 0 | 0 | None | 13 / 0.113312 | 0 / 0 |
| DeckCraft 7264a439 | 5/22 | 17/23 | 8 | 0 | 17, 50 | 16 / 0.218480 | 56 / 0.945539 |
| DeckCraft 062778c6 | 10/35 | 33/44 | 4 | 1 | 60, 61, 81, 82 | 33 / unknown | 83 / unknown |

Interval prices are the planner's session estimates. The campaign ledger above is authoritative for spending. The last interval includes an unsent call with unknown application settlement. The first DeckCraft run has 55 complete transition measurements and 56 paired receipts. Ten repeated calls consumed 164,352 input and 2,366 output tokens. Eliminating all of those calls is not a measured result.

* **Amazon 0406cf0e.** A broad retrieval at 6 was followed by an administrative read at 7. The selection accepted at 14 required rollback at 15. The empty completion at 24 still lacked source version, list-end and snapshot checks and a bound incomplete result. Reconsideration did not fix the claim.
* **Amazon 53580743.** A retained reread followed 6. After six tasks at 10 the continued sequence claimed completion at 11 without handling a second refusal, landing outside search or binding the caller result. Both stopped claims need a return to the existing block with the full review finding intact.
* **Amazon 67661946.** Reads 9–11 alternated two retained items. The operation at 12 lacked cleanup and was abandoned at 13. Reads 37–39 repeated the pattern. A nullable prefix export and the later 63–66 cycle led to an internal repair question. Keep technical decisions with the planner and use only compiler-proven corrections within scope.
* **DeckCraft 7264a439.** Selection 9 omitted downstream review, publication and cleanup. Reselection followed at 10. Reads 15–17 repeated, then a later-page group was absent from the callable directory at 44 and 50. The final tentative loop lacked an accumulator. The group regression follows the offered link through session recovery, selection, compilation and business review.
* **DeckCraft 062778c6.** Discovery fragmented at 9–11. Selection 28 omitted rendering and vision from reopening. Reselections at 29, 35, 63 and 68 did not complete the correction block. Alternation at 58–61 preceded a useful binding at 62. Alternation at 79–82 preceded the financial refusal. Four alternating reads alone are insufficient evidence to cancel this profile.

## Financial boundary and reproduction

The existing campaign gained one €30 supplement, taking its ceiling from €320 to €350. The cold and warm reads agree on 6,237 attempts, €264.048243 known charges and €14.660459 reserved for 22 unknowns. The new grant has zero HTTP exposure. The historical €5.242944 holds and the outstanding €0.347108 hold remain. Subtracting them yields an indicative €65.701246 campaign balance and €24.409948 supplement balance before the protected €8.75. **Admissible planning remains €0** under `unretained_diagnostic_application_hold`. No retention or release was applied.

Previously the application journal reserved before checking the outer supplement. Request 83 would have taken its original supplement to €30.031498 including the execution reserve. The first physical send was refused, leaving its application hold without an HTTP receipt. New first attempts preflight before committing the hold and check again at the physical boundary. This cannot retroactively settle the old request.

For each run in the JSON file use the [read-only decision replay](../../../tests/GnOuGo.Agent.Planning.Benchmark/README.md) with `--run <run> --original-receipts`. All 277 physical planning pairs matched their original schemas. Unissued measurement trials and the explicit refusal are separate. Use `--revision <issued-revision>` for isolated decision comparisons. Never resume the stopped owner. Verify the retained [before](deckcraft-dec14/before.pptx) and [after](deckcraft-dec14/after.pptx) files with SHA-256. Both and the private SlimFaas report matched their baseline digests during this follow-up. The private report and the encrypted campaign remain local.
