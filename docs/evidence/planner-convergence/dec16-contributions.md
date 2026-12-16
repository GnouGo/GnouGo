# Planner convergence after 7905ea0d

For the subsequent contribution-first implementation, the €380 ceiling and the current hold status, see the [matched replay and qualification update](dec16-focused.md). The figures below describe the earlier snapshot.

**Scope** — PR #121, 16 December 2026. All new measurements are offline. The last real qualification still delivered one of three scenarios. No new model dispatch, effect, approval, ledger write, retention or reservation release was authorized or performed.

## Where the calls went

The [decision ledger](dec16-decisions.csv) covers all 373 physical planning attempts from the eight latest live runs. The source was the retained tenant-owned v11 managed revisions, request journal, response receipts, measurement records and run logs. The audit checked run, session and tenant ownership and log hashes, paired calls in physical order, and decoded evidence aliases against each issued map. It matched 372 responses. Row 13 of the final DeckCraft run has no response or usage. It stays in the attempt count. Execution is accounted separately.

Each row identifies the run, ordinal, phase, shortened request and accepted-plan hashes, block, step, retained and displayed contract counts, requested evidence families, first-seen addresses **within that run**, action, recorded change and progress signals, known tokens and a classification. A retained count is an inventory of candidates. Visibility, uniqueness, versions and permission still matter. The presentation count covers explicit operation views. First-seen addresses need not contain new facts. The role and merge columns are triage judgments, not proof of semantic equivalence. A read after a choice is deterministic once its address is known. A repeated address may still need fresh context. A missing kind on an implementation step defers binding. “Prefill next” requires a shared step and block, current provenance and room for the whole item. No prompt, private payload or provider identifier is needed to read the ledger.

| Phase | Attempts | What the response actually did |
|---|---:|---|
| Intent | 8 | Index originals |
| Business selection | 25 | 18 blocks, 6 reads, 1 completion |
| Implementation | 73 | 37 reads, 36 step decisions including 16 deferred bindings and 11 closures |
| Discovery | 119 | 76 reads, 28 metadata requests, 15 bindings |
| Draft | 103 | 54 reads, 43 extensions, 5 reselections, 1 billing rejection |
| Replan | 16 | 7 reads, 4 extensions, 3 reselections, 2 patches |
| Local review | 28 | 11 accepted, 17 changes requested |
| Global review | 1 | Accepted |

### Causes ranked by observed exposure

1. **Finding known evidence.** The 180 evidence-only responses consumed 2,490,994 known input tokens (49.1%). Of those, 49 produced new evidence and 131 were administrative. Only 126 also carried the explicit evidence consultation signal (48 discovery, 40 draft, 34 implementation, 2 replan, 2 selection). Those 126 account for 1,768,348 input tokens. Multiple addresses can occur in one response. Retained-item and retained-value pages dominated discovery. Task and scope requests dominated authoring. Looking up exact originals is mechanical, while deciding which facts matter can require judgment.
2. **Binding before authoring.** A model could identify a source, choose an operation, then repeat its choice to express actual typed behavior. The final DeckCraft run used calls 3–9 on implementation and discovery before asking for another schema at 10. Only 28 intermediate stages had been recorded as skipped across all eight attempts. Candidate merges are opportunities to measure. Old responses cannot establish which branch a model would take today.
3. **Lost paths through controls.** Amazon left a return incomplete, gave an inaccurate explanation on one failed path and lacked a common selection on another. An opening snapshot could differ from the final control after child closures. Current ownership depends on exact declarations including those later checkpoints. The two retained examples resolved from checkpoints 3 to 10 and 8 to 9 at the baseline. A scope and its control can describe one rejected boundary.
4. **Incomplete checks and review churn.** DeckCraft accepted an assertion shape that could omit relevant evidence. A task without outputs offered no output edit. A second check can now supplement an exact pending assertion, preserving the original guard first. A literal-only check supplies no data. Relevance, truthful error paths and the meaning of evidence still require review. The previous SlimFaas rejection concerned a direct Boolean assertion on cleanup. Its eventual delivery took 53 planning calls and 25m04 active time versus 27 and 12m39 before.

## One v11 planner

```mermaid
flowchart LR
  A[Chosen business block] --> B[Choose step]
  B --> C[Request discovery]
  C --> D[Read evidence]
  D --> C
  C --> E[Bind operations]
  E --> F[Draft extension]
  B --> F
  F --> G[Compile and review]
```

```mermaid
flowchart LR
  A[Chosen business block] --> B{C# checks scope, contracts and budget}
  B -->|Whole interfaces fit| C[One model contribution]
  B -->|Missing interface| D[Focused inspection]
  D --> E[C# resolves and checkpoints exact metadata]
  E --> B
  B -->|Ambiguity or size| F[Staged or partial contribution]
  C --> G[Shared v11 binding and compiler]
  F --> G
  G --> H{Coherent review boundary}
  H -->|Open| I[Drain proven handoffs and exports]
  I --> B
  H -->|Block| J[Independent local review]
  J -->|Accepted| I
  J -->|Defect| K[Scoped correction]
  K --> G
  H -->|Complete| L[Mandatory global review]
  L --> M[Artifact approval gate]
```

The optional `contribute` branch reuses the ordinary extension, commitment, recursive task and binding definitions. The tasks select their operations. A partial response retains the ordinary continuation and review rules. C# derives the concrete step, checks the issued plan, scope, contract hashes, permission and closure claims, then uses the same assembler, validation and review machinery. A request can still select a smaller staged step. `inspect` starts the existing focused discovery batch directly from the block. The ordinary source, cursor and focus constraints apply. A search result alone never becomes an executable contract. Issued requests remain pinned.

The fast path needs one unambiguous scope and a bounded set of exact operations. It prioritizes named commitments and inspected contracts, uses at most the existing descriptor page and recursive task allowance, and removes whole contracts until the prepared request fits. The existing input projection can defer optional branches to a staged request. Every offered output schema is complete. Large untargeted catalogs, replacements, repair and ambiguous selections keep their existing routes. No model is asked to copy a list of operations already specified by executable tasks. This does not infer a business relationship from compatible types. There is no second plan, compiler or execution path.

Backward planning starts at explicit unmet commitments. It distinguishes missing contracts and invocations, disconnected producers, existing group bodies, conditional paths, release operations and unique established result lineage. An explicit producer or prepared group is preferred within the bounded view. An ambiguous guard or cleanup decision remains open. Scope exports, progress and current owners come from the actual plan and checkpoint journal. A local repair keeps independent accepted work. The original predicate remains the left operand, and a proposed extra check must inspect data. The compiler and business judge run again. A verified rejection can restore the same diagnostic after recovery, with the same candidate, sources, contracts, policy, evidence, claims, request and receipt. Explicit reconsiderations remain possible. A rejection cannot become an approval.

## Live baseline

| Run suffix | Attempts | Admin | Input | Output | Known planning EUR | Accepted executable | Input per accepted | EUR per accepted | Active seconds |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| amazon-cc3ec104 | 99 | 42 | 1,595,886 | 70,951 | 4.039864 | 7 | 227,984 | 0.577123 | 5,839.6 |
| deckcraft-deb3b4c9 | 29 | 17 | 292,458 | 11,861 | 0.735029 | 0 | — | — | 841.7 |
| code-e101d701 | 63 | 18 | 616,929 | 30,409 | 1.575570 | 2 | 308,464 | 0.787785 | 1,855.3 |
| amazon-1e726685 | 18 | 2 | 240,989 | 20,990 | 0.657823 | 2 | 120,494 | 0.328911 | 684.2 |
| deckcraft-7f42a6a6 | 49 | 17 | 712,251 | 36,400 | 1.825021 | 7 | 101,750 | 0.260717 | 1,437.1 |
| code-30d8714d | 53 | 15 | 614,682 | 24,733 | 1.543956 | 2 | 307,341 | 0.771978 | 1,503.9 |
| amazon-30d8714d | 49 | 14 | 858,626 | 49,237 | 2.224986 | 10 | 85,863 | 0.222499 | 1,919.0 |
| deckcraft-7905ea0d | 13 | 1 | 137,679 | 11,193 | 0.372106 | 2 | 68,840 | 0.186053 | 398.8 |

The denominator counts accepted executable contributions reported by the original progress audit, including work in runs that never delivered. A zero denominator has no unit cost. These are known planning charges only, with the last unresolved attempt excluded from usage. The complete historical comparison also included 14 execution attempts. The original delivery criteria are unchanged.

### Context accounting

The original 373 serialized requests occupy 26,454,483 UTF-8 bytes including the refused request. These are measured bytes in the request component partition. They are **not** per-field billed tokens. Provider tokenization and cache effects cannot be inferred by dividing bytes.

| Component | Bytes |
|---|---:|
| Original obligations and constraints | 5,221,850 |
| Structured response schemas | 4,917,112 |
| Evidence | 3,875,809 |
| Construction and navigation context | 3,448,401 |
| Instructions | 2,588,355 |
| Interfaces and intermediate results | 2,403,745 |
| MCP contracts | 1,762,850 |
| Fragment | 1,463,681 |
| MCP descriptors | 462,169 |
| Envelope | 186,346 |
| Intent | 97,322 |
| Objective | 16,580 |
| Diagnostics | 10,263 |

A second, overlapping field inventory isolates 777,460 bytes of retained history, 270,692 of evidence navigation, 315,104 of provider requests, 1,314,842 of action projections, 175,702 of task evidence, 150,915 of overall progress and 147,369 of scope context. These values must not be added to the component partition. The presentation shares identical schema roots and selected evidence at the same contract identity, pointer and hash, removes empty history and preserves exact source versions. Definitions from the navigation and extension schemas are isolated before compaction. Required actions and branch-specific constraints stay distinct.

## Validation and counterfactuals

- In the staged fixtures, selecting an implementation and drafting its extension took two calls after the business choice. With the known contracts the two-operation read and verification reach an unreviewed candidate in **one** call. The targeted inspection and authoring path uses **two**. The first call can select the exact missing interface directly from a business block.
- Arithmetic fixtures execute the compiled workflow against three layouts of the same capabilities and inputs −3, 0 and 8. The complete case uses three calls including selection and the independent judge, versus four for the previous one-fragment protocol. Deliberately splitting into single tasks uses six or eight. Each execution verifies the returned value and cleanup order. The extra review never disappears into generation.
- The ten-scope fixture executes with two signed dynamic inputs. The inner operation doubles the argument, then each parent and the public export adds the argument to the exact child port. The result is 13 times the input. Recovery starts from the persisted sixth checkpoint and reaches the same ordered hashes with zero model calls. Invalid ports, cycles and wrong ownership fail closed. The fixture uses the existing captured diagnostic policy for a long sequence. Strict-session claim and task bounds are unchanged.
- The repair regression rejects replacement of an owned assertion and a constant-only addition, then recompiles the strengthened predicate and requires renewed review. The previous checkpoint remains untouched until acceptance. The diagnostic recovery fixture restores the original adverse result with no extra review call. New operator evidence still allows a fresh review.

### Matched fixture measurements

The same Release build ran all nine variants of `FunctionalResponsibilityVariationTests` with the same original goal, effects, output, judge and execution oracle. Each cell gives counted physical fixture calls and the admission estimator's cumulative input across the entire interaction. The single-fragment cases allow the same recursive task count. The staged script chooses the staged alternative in the new request. These are measurements of two routes in the same build, so the staged request includes the cost of offering the direct branch.

| Capability layout | Single task fragments | Staged single fragment | Direct single fragment |
|---|---:|---:|---:|
| Coarse | 6 / 56,809 | 4 / 31,836 | 3 / 19,031 |
| Fine | 8 / 87,843 | 4 / 34,139 | 3 / 20,499 |
| Repacked | 8 / 87,843 | 4 / 34,139 | 3 / 20,499 |
| Total | 22 / 232,495 | 12 / 100,114 | 9 / 60,029 |

At equal fragmentation the direct route saved three of twelve scripted calls (25%) and 40,085 estimated input tokens (40.0%). It delivered the same task behavior, including the reset. A prompt that offers both choices can cost more if the model still selects the staged route. Neither the probability of choosing the direct route nor live latency or billing was measured.

### Historical request comparison

The final implementation was also checked at each run's first implementation decision using `decision-replay --run <owner> --revision <issued-revision>`. The original positions and requirement sets are fixed. Estimates include the prepared request, schema and envelope. All eight regenerated schemas validated. No follow-on model behavior was simulated.

| Run | Issued revision | Archived input estimate | Regenerated input estimate |
|---|---:|---:|---:|
| amazon-cc3ec104 | 5 | 10,231 | 10,134 |
| deckcraft-deb3b4c9 | 5 | 9,958 | 9,900 |
| code-e101d701 | 5 | 7,051 | 6,984 |
| amazon-1e726685 | 5 | 10,224 | 10,127 |
| deckcraft-7f42a6a6 | 5 | 9,924 | 9,857 |
| code-30d8714d | 9 | 8,782 | 8,753 |
| amazon-30d8714d | 5 | 10,216 | 10,119 |
| deckcraft-7905ea0d | 5 | 10,443 | 10,365 |
| Total | | 76,829 | 76,239 |

These first decisions have no retained contracts. The 590-token estimated decrease (0.77%) measures presentation changes. The large archived diagnostic envelopes still leave little space for additional choices. Across all eight runs 54 implementation attempts had a visible retained operation, one scope and no replacement scope. A further 45 discovery attempts outside replacement had a contract evidence entry. These inventories overlap paths and say nothing about exact relevance, permission, current version or fit. They cannot be counted as avoided decisions. The live goals of 70% fewer administrative decisions, threefold fewer planning calls and 50% lower cumulative input remain unverified.

Across all runs the baseline recorded 32 accepted executable contributions, €12.974354 in known planning charges and 158,422 known input tokens per accepted executable contribution (€0.405449). No new paid estimate is added to the ledger.

### All-revision sensitivity check

An earlier development build regenerated every available pending decision across the eight owned journals before the final inspection option, review text and focused input changes. This is a separate sensitivity check. It measures the cost of issuing the same decisions again at the same checkpoints. It cannot predict how a fresh conversation would proceed. The revision-34 and revision-35 copies of the final DeckCraft request share the same request hash and count once. The request comparison includes its known envelope and imputes no provider usage.

| Run | Matched requests | Original estimate | Regenerated estimate | Simulated exact reads |
|---|---:|---:|---:|---:|
| amazon-cc3ec104 | 98 | 2,929,569 | 2,930,037 | 32 |
| deckcraft-deb3b4c9 | 29 | 448,883 | 449,689 | 23 |
| code-e101d701 | 62 | 1,067,043 | 1,064,749 | 9 |
| amazon-1e726685 | 17 | 414,257 | 413,168 | 3 |
| deckcraft-7f42a6a6 | 48 | 1,126,394 | 1,124,251 | 19 |
| code-30d8714d | 53 | 1,019,278 | 1,017,133 | 14 |
| amazon-30d8714d | 48 | 1,513,067 | 1,509,937 | 10 |
| deckcraft-7905ea0d | 13 | 256,218 | 255,580 | 6 |
| Total | 368 | 8,774,709 | 8,764,544 | 116 |

Five repairs had no safe editable scope for regeneration. They are excluded from both columns. The 367 paired responses and all regenerated schemas had zero validation findings. The sum of decreases was 21,910 estimated tokens and increases totaled 11,745. This leaves a 0.116% estimated net reduction. None of the matched historical requests admitted the combined grammar in this pass. Most candidate requests already approached or exceeded the captured draft ceiling before adding the combined schema. These were diagnostic runs. Existing permission and budget checks remain in force. The next performance experiment should measure a smaller presentation of the same original obligations and exact interfaces on these checkpoints before spending money on fresh runs.

### Financial hold and resumption

The read-only `retain-uncertain-request` preview for `pr120-agent-routing-20261126-30`, `deckcraft-7905ea0d-auto15`, revision 35, logical draft 13 reproduced the stored `provider-billing-rejection` evidence hash `7f928ce6f4e2b7c7eea82bc8556ebab86391b7309c1b1943503d79a1e1285ba3`. HTTP 429 `credit_balance_exhausted` does not prove zero billable usage. The application hold of €0.4356051430168638777601788875 includes €0.4353496373442440022317277292 already covered by HTTP reservations. The uncovered delta is €0.0002555056726198755284511583. Count only that delta outside the HTTP reserve.

The recorded campaign has 6,624 HTTP attempts, €277.933083 known and 23 unresolved HTTP reservations totaling €15.095809. The €350 ceiling, existing €30 supplement, previous external holds, €8.75 verification reserve and all reservations remain in force. Admission remains blocked by `unretained_diagnostic_application_hold`. No additional funding is assumed.

1. Reconcile this request against authoritative provider usage or invoice evidence. If it remains inconclusive, the financial operator must explicitly authorize the existing permanent retention procedure against a fresh preview and matching digest, keeping the holds. Never retry the refused logical request. No apply operation was run here.
2. Recheck the cold and warm campaign ledgers, unresolved attempts, application coverage, supplement exposure and reserved execution budget. Require a clear admission result and valid financial authorization under the same ceiling.
3. Independently confirm restored provider credit and service availability. Only then start freshly identified runs with the same model, corpus, effects, isolation, approvals, judges, and delivery oracles. Compare observed counters and active time per verified delivery, including failed attempts. Do not equate any offline reduction with real provider savings.
