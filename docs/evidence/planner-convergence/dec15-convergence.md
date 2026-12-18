# Planner convergence after b08943f5

The verified result remains **1 of 3**. The table uses the last fresh attempt per scenario, with physical planning / execution calls, active planning and execution time, input → output tokens and tariff estimates in EUR. SlimFaas execution includes verification. The follow-up ran offline. It has no fresh planning, approval, execution, elapsed time or delivery measurements. No reduction in live calls, cost or latency can be inferred.

| Scenario | Before → after | Calls | Time | Planning tokens · EUR | Execution tokens · EUR | Admin reads / useful corrections | Closed / public bound | Human involvement and verified delivery |
|---|---|---:|---|---|---|---:|---|---|
| Amazon | Technical clarification → no new run | 67 / 0 | 53m08s / — | 1,044,195 → 44,079 · 2.632400 | — | 29 / 2 | 0 of 11 / 0 of 1 | One authority answer. No visits or workbook. |
| DeckCraft | Admission refused → no new run | 82 / 0 | 38m16s / — | 1,274,650 → 44,942 · 3.172155 | — | 33 / 1 | 0 of 16 / 1 of 5 | No answer. No rendered, published or verified deck. |
| SlimFaas | Verified → no new run | 27 / 7 | 12m39s / 4m43s | 221,459 → 16,133 · 0.589839 | 237,440 → 2,063 · 0.561572 | 6 / 0 | 5 of 5 / 1 of 1 | Delegated approval. Private report, eight paths read, four tests passed and three finding ranges checked. |

Across all seven baseline attempts, Amazon used 108 planning calls, DeckCraft 138 and SlimFaas 31. Only SlimFaas executed. The follow-up added zero provider calls, tokens and charges.

See the [original measurements](dec15-offline.json) and [all seven baselines](dec15-offline.md) for run IDs, prompt origins, exact cost, time waiting, terminal status, operator log digests and independent delivery evidence.

## What the retained sessions show

The operator logs matched all seven recorded SHA-256 digests. The original-request replay paired 277 planning responses with their issued schemas and found zero response violations. Unissued trials and the refused request are outside that count. No owner was resumed. All reads used the existing campaign and in-memory session copies.

| Run | Paired | Discoveries adding evidence / selected contract calls | Administrative reads | Useful corrections | Executable checkpoints / public changes | Logical calls between contributions | Obligations closed |
|---|---:|---:|---:|---:|---:|---|---:|
| Amazon 0406cf0e | 27 | 3 / 1 | 7 | 0 | 4 / 0 | 3, 5, 3 | 0 |
| Amazon 53580743 | 14 | 2 / 1 | 1 | 0 | 1 / 0 | — | 0 |
| Amazon 67661946 | 67 | 4 / 3 | 29 | 2 | 5 / 0 | 5, 7, 20, 3 | 0 |
| SlimFaas 3da6a29a | 4 | 0 / 0 | 0 | 0 | 0 / 0 | — | 0 |
| SlimFaas 7264a439 | 27 | 3 / 1 | 6 | 0 | 1 / 1 | — | 5 |
| DeckCraft 7264a439 | 56 | 5 / 2 | 17 | 0 | 5 / 0 | 1, 1, 1, 6 | 0 |
| DeckCraft 062778c6 | 82 | 10 / 5 | 33 | 1 | 6 / 1 | 1, 3, 16, 6, 6, 4 | 0 |

All five SlimFaas closures shared one checkpoint, so the four intervals between obligations were zero. No other session had two closures. The retained measurements recorded no explicit prerequisite binding or suspended dependency satisfaction signals. This does not rule out ordinary data edges. New evidence and selected contracts can overlap. A changed public binding can coincide with executable work or stand alone. Neither establishes delivery. Corrections here count the recorded transitions from a diagnosed candidate to a changed candidate without diagnostics. The [replay guide](../../../tests/GnOuGo.Agent.Planning.Benchmark/README.md) defines the counters.

The separate decision regeneration pass can simulate reading one original value
on each in-memory copy. Of 108 Amazon decisions, 106 regenerated and two retained
repairs had no safe edit scope. The original receipts for those two decisions still
validated. Regeneration neither replays a business effect nor predicts a different
choice from a future model.

## Interpretation and limits

* **Amazon** had a 20-call gap between accepted contributions. A local export could mask a missing public promise. The local precheck now tests public bindings and provable committed lineage. Nested presence checks retain explicit Boolean operands. A private implementation scope reached an operator question after four selection calls. Fresh technical repair choices and internal scope checks keep that work in planning. A live run must still prove refusal and incomplete branches, source provenance and publication.
* **DeckCraft** ended 33 logical calls after its last contribution, including unsent request 83. Group ownership, operation pages and dependency ports can be recovered from accepted work at the current scope. Calls 58–61 preceded a useful binding at 62. The captured six-call stop threshold still allows that binding. Only a fresh execution can establish correct accumulation, rendering, visual inspection, revision, publication and cleanup.
* **SlimFaas** remains the only independently verified baseline. Neither the local review fixtures nor regeneration of the original requests produced another review. The same approval and private report checks remain required.

## Admission

The read-only preview for DeckCraft `deckcraft-062778c6-brief15`, revision 216, logical discovery request 83, matched the original operator, application and transport evidence. The first attempt was refused before dispatch. The original €30 grant would have needed €30.031498 including €15.690851 in ordered HTTP exposure, the €0.347703 attempt ceiling, €5.242944 historical holds and €8.75 protected for execution. The separate €0.347108 application hold remains reserved.

The preview proposes permanent **inconclusive** retention, preserving the hold and forbidding continuation or replay of the stopped owner. Its SHA-256 is `bafa4f4a87da69e3828b2ee1f3fe0114eb40c1c619291e266136c14b7f228562`. **No retention was applied.** Cold and warm accounting agreed on 6,237 HTTP attempts, €264.048243 known charges and €14.660459 reserved for 22 unknowns. The cumulative ceiling stays at €350 including the existing €30 supplement once. The audit still blocks admission with `unretained_diagnostic_application_hold`. No funds were added or released. Explicit authorization is required for retention, followed by a separate successful audit and admission before any fresh experiment.
