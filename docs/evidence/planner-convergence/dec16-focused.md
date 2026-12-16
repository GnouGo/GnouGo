# Contribution-first planning on PR #121

> The [subsequent live measurements](dec16-live.md) supersede the funding and availability status at the end of this snapshot.

This comparison starts at [b7568a67](https://github.com/GnouGo/GnouGo/commit/b7568a67634a9b181f257b5761cd9746bb4dbdb5). It extends the [prior investigation](dec16-contributions.md) and its [373 physical decisions](dec16-decisions.csv). All new model measurements use offline request construction. The matching baseline here is the final branch head at the start of this work. The earlier sensitivity check used a development snapshot. The last verified live result remains **one delivery out of three**.

## Why the first version never offered a contribution

The original factory rendered navigation, estimated it with the normal admission estimator, and exited before matching contracts on 86 requests. It then needed the navigation grammar, draft grammar and full contract views together. Even the 12 requests reaching the final packing loop exceeded 16,000 estimated tokens with one contract left. On the first Amazon attempt at discovery revision 18 the last trial cost 33,028 estimated tokens. This was an artifact of how the decision was presented.

The counts use one **first stopping condition** per request. A later constraint hidden by an earlier return cannot be inferred. For the baseline, observation counters were inserted around the original returns and prepared trials without changing their order or request construction. The current benchmark exposes the same counters as the production activity. It reports the last trial's full and schema-only estimates, candidate count, actually prepared contracts and strict-profile rejections. An estimate of zero means packing was never reached. Schema-only estimates include the estimator's fixed overhead. The mandatory-content classification allows 256 tokens for the envelope.

## How a request is made

1. Recover a pending request and its evidence map exactly. Otherwise check the phase, active business block, correction, replacement, approval and scope. Preserve scoped repair and reconstruction routes. An ambiguous implementation scope stays staged. A previously selected discovery scope must still be open.
2. Resolve a unique allowed contract under the current identity and version. During discovery match the accessible descriptor and active focus. For a large catalogue, require an explicit commitment or a current exact inspection. A lookup never selects an effect. The planner uses actual dependencies and enclosing controls, exact editable inputs and complete outputs. Mandatory clauses, global constraints and pinned reads travel with the proposal.
3. Build on a clone. Try connected work with full grammar first, then a prefix with typed bindings, guards and controls. Remove whole lower-priority interfaces if necessary. Only a small decision with room can carry both menus. The narrow request includes a navigation choice. Its recorded strategy reopens the ordinary menu at the same decision basis, including after recovery. No business state advances on that choice.
4. Share identical argument domains within their operation. Put contribution bodies, public claims and argument arrays in definitions to keep nesting within the strict profile. Share inspected fields only with the same operation, version and digest. A single-source version derived exactly from the displayed original may be omitted from long lists. The source link and durable version remain. Multi-source and differing versions remain explicit. No generated summaries replace originals.
5. Once an operation, input, dependency or history page has been selected, the staged path can use spare room for exact producer, task, scope, schema and port evidence already authorized by the issued choices. It checks retained values against current data and remeasures the complete request. Listing a producer in the navigation directory alone leaves its full declaration behind the issued link. Retrieval changes no selection, cursor, journal, permission or review authority. The model still owns business relevance and ambiguous bindings.
6. Recheck the checkpoint, scope, exact operations, hashes, permission, closure claims and recursively counted tasks. Use the existing TaskPlan v11 compiler, independent review and approval path. No new plan format, compiler, scenario rule or budget ceiling is involved.

## Where the 180 read-only replies went

The table partitions whole replies by requested evidence family, in the order shown. A mixed batch counts once. “Administrative” here means the recorded transition was administrative. Of the 131 such replies, 126 additionally carry the explicit consultation signal.

| Family | Replies | Administrative | New evidence | Known input tokens |
|---|---:|---:|---:|---:|
| Retained items, values and indexes | 53 | 53 | 0 | 738,161 |
| Tasks or scopes, including exports and objectives | 60 | 55 | 5 | 849,618 |
| Contracts, schemas, ports or descriptions | 53 | 13 | 40 | 789,408 |
| Other directories, obligations or results | 14 | 10 | 4 | 113,807 |
| Total | 180 | 131 | 49 | 2,490,994 |

Discovery carried 76 of the replies, draft 54, implementation 37, repair 7 and block selection 6. History dominated discovery with 41 replies. Tasks and scopes accounted for 27 draft and 24 implementation replies. The cost of these 180 replies was 49.1% of the measured historical input. Removing all information gathering would discard 49 transitions providing new evidence.

## Offline method

The [per-request comparison](dec16-contribution-replay.csv) joins the original request fingerprint prefix to the decision ledger within each run. Each comparison verifies the tenant, owner, retained revision and exact issued journal entry. It validates paired receipts against the schema actually sent. It constructs the next request from that historical state alone, validates its strict schema and checks the accepted-plan hash and original request again. No provider, operator-supplied repair, approval or task execution participates. The two retained revisions of the final DeckCraft request have one fingerprint. Only the earlier revision counts. Its missing receipt contributes no model choice, usage or read. Five repairs without a safe editable scope are listed separately in the ledger and excluded from both request totals.

For coverage only, the harness decodes historical wire IDs using their issued mapping after generating the proposal. It checks retained directory members against their original values, or runs normal evidence resolution on a disposable clone. Block selection and retained directory index traversal receive no automatic resolution credit. The exact-display test requires every address in a batch and every member of a requested historical page to match whole values. It compares the canonical issued request to the new projection before presentation sharing. Equivalent facts in different shapes receive no credit. A resolvable read might require the model to identify the relevant address first. A displayed batch or a direct alternative is an opportunity. Neither proves a call was saved.

## Matched request results

| Offline measurement | b7568a67 | d00abaed |
|---|---:|---:|
| Distinct generated requests | 368 | 368 |
| Serialized request bytes | 26,016,100 | 25,526,544 |
| Estimated input tokens | 8,766,368 | 8,603,182 |
| Reached contract packing | 12 | 69 |
| Candidate contract appearances | 35 | 220 |
| Technically admissible contribution requests | 0 | 35 |
| Direct offers in generated schemas | 0 | 35 |
| Offers with two or more exact contracts | 0 | 25 |
| Exact contract views automatically prepared in direct offers | 0 | 101 |
| Regenerated strict schema findings | 0 | 0 |
| Simulated exact history read round trips | 116 | 91 |
| Provider calls and billed cost from replay | 0 / €0 | 0 / €0 |

Input estimates fell **1.86%** across the fixed request set. The change in bytes was -1.88%. This compares the two factories on identical checkpoints. It keeps all intervening decisions, including later requests a model might never make. No estimates are substituted for provider token counts. The direct denominator requires a complete prepared request within the captured limit and a valid strict schema. It gives no guarantee that a model can fulfill every remaining obligation. The factory returns the first admissible trial. A prefix can have several tasks and several contracts. Counts of contracts are appearances across requests, including repeated versions.

| Run | Matched | Estimated input before | Estimated input after | Direct | Multiple contracts | Whole admin batches shown |
|---|---:|---:|---:|---:|---:|---:|
| amazon-cc3ec104 | 98 | 2,930,506 | 2,904,444 | 4 | 0 | 2 |
| deckcraft-deb3b4c9 | 29 | 449,689 | 393,166 | 20 | 20 | 3 |
| code-e101d701 | 62 | 1,065,285 | 1,058,113 | 1 | 0 | 1 |
| amazon-1e726685 | 17 | 413,369 | 406,649 | 1 | 0 | 0 |
| deckcraft-7f42a6a6 | 48 | 1,124,452 | 1,091,498 | 6 | 4 | 0 |
| code-30d8714d | 53 | 1,017,468 | 1,008,736 | 1 | 1 | 0 |
| amazon-30d8714d | 48 | 1,510,138 | 1,490,234 | 2 | 0 | 0 |
| deckcraft-7905ea0d | 13 | 255,461 | 250,342 | 0 | 0 | 0 |

### First reason by request

| Gate | Before | Current |
|---|---:|---:|
| Phase outside implementation or discovery | 165 | 165 |
| Repair | 11 | 11 |
| Reconstruction | 48 | 48 |
| Navigation already at the draft ceiling | 86 | 0 |
| No retained contract | 37 | 41 |
| No matching current inspection or descriptor | 1 | 0 |
| No focused entry in a large catalogue | 8 | 34 |
| Mandatory projection too large | 7 | 26 |
| Mandatory projection plus grammar too large | 5 | 8 |
| Full offer | 0 | 0 |
| Smaller grammar or fewer complete interfaces | 0 | 35 |

The trace also distinguishes inaccessible or ambiguous contracts, scope ambiguity, schema alone too large, strict-profile rejection, an approved or missing construction, missing obligation or block, completion-only mode, a bound step, corrections, a requested navigation menu and no eligible action. These gates had zero first stops in this sample. Initial gate ordering matters. The new implementation no longer charges complete navigation before it tests an authoring proposal.

Of 35 offers, 32 came from discovery and 3 from implementation. 26 had stopped at the old navigation-size check. The 35 offers cover 10 distinct run and accepted-plan pairs. In particular, repeated DeckCraft requests can expose the same unresolved business decision. A single changed response could change the entire following path. The Amazon revision 18 trial now passes strict validation at 14,789 estimated tokens. No in-budget trial failed strict validation in the final replay.

The 35 offers used 518,330 estimated input tokens against 601,094 on the same baseline decisions, a reduction of 13.77%. They range from 13,637 to 15,996 tokens. Twenty retained all four candidate operations with narrower grammar. Fifteen dropped at least one interface. Every offer retained the existing draft limit. The latest DeckCraft run still had no retained contract during decisions 3–9. Its later calls were already drafting. A descriptor by itself cannot authorize an invocation. SlimFaas accounts for 26 of the 34 unfocused catalogues.

### Exact evidence comparison

Of the 180 read-only replies, five were administrative repairs without safe editable authority. The remaining 175 contained 724 addresses. The replay resolved 702 addresses and 165 whole batches. The ten batches outside resolution coverage comprise six selection replies and four history index requests.

Of the 131 administrative replies, 126 were measurable and 120 resolved in full. None of the 126 had all requested values visible in the original issued context. Six had all values present in the new projection, comprising five history reads and one task read. The new factory offered a direct alternative on 24 of the 126 decisions. Three overlap, leaving 27 opportunities to avoid an administrative round trip. Only six have proof of full display. The staged fallback still allows explicit reads.

This is a comparison with recorded provider requests for evidence visibility. The byte and schema comparison instead uses regenerated baseline requests. Regenerating a request never sends it. The reduction from 116 to 91 simulated reads reflects fewer exposed history menus. Those 25 differences are excluded from savings claims.

### Serialized components

| Component | Before, bytes | Current, bytes |
|---|---:|---:|
| requirements | 5,111,546 | 4,830,160 |
| response schema | 4,908,973 | 5,036,311 |
| evidence | 3,909,184 | 3,785,910 |
| construction context | 3,369,204 | 3,251,135 |
| instructions | 2,583,257 | 2,437,470 |
| interfaces | 2,399,765 | 2,403,220 |
| mcp contracts | 1,754,442 | 1,942,065 |
| fragment | 1,209,521 | 1,209,521 |
| mcp descriptors | 462,169 | 326,615 |
| envelope | 183,874 | 183,882 |
| intent | 97,322 | 97,322 |
| objective | 16,580 | 12,670 |
| diagnostics | 10,263 | 10,263 |

The direct requests have more structured grammar and complete operation contracts. Reductions in repeated original metadata, navigation, evidence, descriptor menus and instructions offset that expense. The largest remaining opportunities concern the mandatory original context, previously requested schema batches and repair or reconstruction states. The checks are deliberately conservative around authorizations and exact source data.

## Scripted execution tests

All 40 focused tests passed on Release. The nine functional variations use the same business outcome across coarse, fine and repacked catalogues. The two columns below compare the same fragment allowance of eight including selection and review. For each direct case the planner offered and the scripted responder chose a contribution, the planner accepted it and the resulting workflow executed. These observations refer only to scripted cases.

| Layout | Staged calls | Direct calls | Staged estimated input | Direct estimated input |
|---|---:|---:|---:|---:|
| Coarse | 4 | 3 | 31,627 | 18,214 |
| Fine | 4 | 3 | 33,997 | 19,635 |
| Repacked | 4 | 3 | 33,997 | 19,635 |
| Total | 12 | 9 | 99,621 | 57,484 |

This is 25% fewer scripted calls and 42.3% less estimated input. A separate 41-contract case submits two nested conditions and three operations with a two-producer dependency in one call within the 16,000-token cap. It reaches a candidate pending business review. Other tests cover oversized outputs, exact supporting reads, navigation across recovery, version ambiguity, permission loss, stale plans, ambiguous scopes, repair, a ten-task staged continuation and independent multi-operation binding. No deterministic result measures live model preferences, spend or delivery latency.

### Validation and reproduction

Release solution build with warnings as errors completed with zero warnings and zero errors. The planner NuGet package was produced. All eight scripted benchmark fixtures verified their deliverables. The optional CLI integration test was rerun separately with the digest-verified local DeckCraft executable and passed creation, editing, reopening and rendering. The PR records the full solution suite and CI status.

To reproduce the offline request pass on an authorized retained workspace, use the Release benchmark at `d00abaed` with `--schema-portability decision-replay --all-revisions --run <run> --workspace <workspace> --campaign pr120-agent-routing-20261126-30 --limit-to-supplement user-pr121-contributions-20261216-30-eur-b7568a67` for each distinct ledger run. Sort revisions and deduplicate by original request hash within a run. Keep exclusions visible. Do not copy prompts, source contents, receipts or provider identifiers into the repository.

## Live qualification and economics

There were **zero new provider requests**, model decisions, executions, approvals or delivery checks. The eight earlier attempts used 373 planning calls, 5,069,500 known input and 255,774 known output tokens. Their planning charges sum to €12.974354 for 32 accepted executable contributions, **€0.405449 per accepted contribution** including attempts that did not deliver. Execution added 14 calls and €0.910487. The historical refusal has no verified usage. A new accepted-contribution cost, delivery rate, latency or savings ratio cannot be calculated from regenerated requests.

| Latest live attempt per scenario | Active planning / execution including verification | Calls by phase¹ / execution | Measured planning in / out | Planning / execution EUR | Deterministic skips | Closed | Independent result | Fresh attempt |
|---|---|---|---:|---|---:|---:|---|---|
| Amazon `30d8714d` | 31m59s / — | 1,1,7,11,24,2,3,0 / 0 | 858,626 / 49,237 | 2.224986 / 0 | 3 | 0/10 | Local review stopped before visits or workbook verification | Blocked |
| DeckCraft `7905ea0d` | 6m39s / — | 1,1,1,6,4,0,0,0 / 0 | 137,679 / 11,193 | 0.372106 known / 0 | 0 | 0/8 | Provider refusal before publication or slide review | Blocked |
| SlimFaas `30d8714d` | 25m04s / 5m27s | 1,8,11,17,10,1,4,1 / 14 | 614,682 / 24,733 | 1.543956 / 0.910487 | 8 | 6/6 | Private report verified, eight paths read, four passing tests and two ranges checked | Blocked |

¹ Intent, selection, implementation, discovery, draft, repair, local review and global review. All eight prior runs recorded 28 skipped stages. That counter covers observed handoffs only. Earlier live runs predate this offer mechanism. New offers, choices, accepted work and transitions in production remain unobserved. None of the live optimization targets can be certified.

### Financial controls

The campaign `pr120-agent-routing-20261126-30` received exactly one €30 increase from €350 to €380 under `user-pr121-contributions-20261216-30-eur-b7568a67`. New audit and benchmark invocations use that same `--limit-to-supplement` value. The cold and warm HTTP ledger reads took 294,699 ms and 2,445 ms and agreed. They cover 6,624 attempts, €277.933083 known charges and 23 unresolved HTTP reservations totaling €15.095809. That yields €293.028892 of HTTP exposure and €86.971108 of arithmetic headroom before additional application holds and other restrictions. The new supplement has €0 HTTP exposure, €30 nominally remaining, including €8.75 reserved for execution and verification. **No new spend is currently admissible.**

The read-only `provider-billing-rejection` preview for DeckCraft revision 35, logical draft 13 reproduced `7f928ce6f4e2b7c7eea82bc8556ebab86391b7309c1b1943503d79a1e1285ba3`. HTTP 429 `credit_balance_exhausted` remains inconclusive. No request-specific provider usage, completion ID or invoice evidence established a charge or zero usage. The full €0.4356051430168638777601788875 application hold remains, with €0.4353496373442440022317277292 already in HTTP reservations. The uncovered difference is €0.0002555056726198755284511583. No hold was released or permanently closed. The refused request was never sent again.

The operator selected preview only. The audit still reports `unretained_diagnostic_application_hold`. Campaign accounting cannot establish the provider's usable balance. Before any new spend, reconcile that exact attempt with authoritative evidence, or obtain separate explicit authorization for the existing permanent retention procedure against a fresh matching preview. Preserve all holds. Recheck effective provider credit, cold and warm accounting, application admission and the €8.75 reserve. Only then run Amazon, DeckCraft and SlimFaas in order with fresh original prompts, the same campaign and supplement, no imported plan or operator repair, and unchanged independent oracles.
