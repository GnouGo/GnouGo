# Incremental TaskPlan v11 qualification

## Architecture review at 08b1c5ba

* Rollback repeatedly scanned every task and subtree. It treated ordering, data
  and enclosing scope availability as one propagation problem. A scoped patch
  already kept downstream definitions, but an ordering repair removed them all.
* DefectProgress compared evidence to the retained verdict. It also traversed
  ordering edges as if a changed predecessor necessarily changed a value.
  BusinessBlocks relied on the same broad traversal for a cited return.
* Closure reconstructed a single chain of operations or one missing pure child.
  Both paths applied an extension and compiled it before the coordinator compiled
  it again. Contribution and Reselection used different tests for unfinished work.
* BusinessProjection built a separate downstream index for each public result.
  Omitting a connected check or effect can turn a context gap into a rejection.
  Reviewing evidence and authorizing an edit must remain separate decisions.

## Target

Index the actual TaskPlan symbols per decision. Keep typed edges and project only
the relationships needed by the caller. A changed definition, an unavailable
boundary and a stale validation are different facts. A scoped patch keeps all
compatible definitions in place. A rollback that needs room for earlier work
keeps immutable originals and placement, then reuses compatible definitions in
dependency order after the cited work changes. Group restores by scope and phase.
Use the ordinary extension, compiler, checkpoints and review. A failed trial
cannot modify accepted work. No restoration runs an operation or grants approval.

Keep the full issued request and verdict as evidence. Compare operational
behavior independently of fresh labels, preserving lexical scope, control,
arguments, contract and phase. A new review decides whether a defect is resolved.

## Opening ledger

The original records and both transport journals for `amazon-27dd8f3b-fresh17`
at revision 108 still showed one incomplete attempt for logical request 42.
Neither receipt store contained a result. The preview matched the authorized
`bef29f6080daf5a365af3b3227824b3214efa8adf0c59072cdc34b6a488eb9c7`.
One application of `exhausted-planning-retries` and an independent process
read confirmed inconclusive retention, permanent replay and continuation
barriers, and closure hash
`25a1802d4af9fbe10ddc430692bbe2ae456852bb2eee2ebeb1412b7455882f14`.
HTTP still reserves €0.3663032360052073647015064162 and the uncovered
application hold is €0.0011131503924010060010346899. No money was released.

The measured audit used the existing €40 grant
`user-pr121-convergence-20261216-40-eur-50e1307e` and €420 ceiling.
Cold and warm reads (330.699 and 1.788 seconds) agreed on 7,003 attempts,
€292.136356 known, 26 HTTP holds of €16.044914 in total, €5.592947 outside
HTTP and €6.369481 of supplement HTTP exposure. After reserving €8.75 for
execution and verification, the grant leaves €19.287571 for planning rounded
down. Each attempt still needs admission. Costs use captured tariffs.

## Offline observations

Read-only inspection used the owning campaign and Server revision via KeyVault.
At DeckCraft revision 102 the new transition proposed eight unchanged original
definitions together. The accepted plan stayed intact and no review or completion
was claimed. At 103 the issued request prevented preparation. At 205 the
renamed operation failed identity checks and all fourteen obligations remained.
The prior finding matched the retained decision. SlimFaas revision 245 showed
15 of 15 actions against nine in the retained review, with zero new edit targets.
The two serialized context objects measured 36,270 and 29,175 UTF-8 bytes.
This comparison includes earlier work on the branch.

The Amazon stream contained 1,287 characters of unfinished structured content
and 4,206 trailing whitespace characters. Inspection located the cutoff inside
a Boolean export. The earlier grouped-expression and nullability changes are
covered by offline tests. They cannot establish why the provider stalled.
All these checks used zero model calls. No live saving follows from a prepared
candidate or a fuller projection.

## Structural comparison

The reference is `08b1c5ba`. All three fresh runs used `3159dd53`. Follow-up
changes through `02c464e1` have separate offline results below. They were not
in the three fresh sessions.

| Production files changed through 02c464e1 | Lines | Nonblank source | Methods | Branches |
| --- | ---: | ---: | ---: | ---: |
| Planner before | 8169 | 7355 | 284 | 3575 |
| Planner in the fresh comparison | 8247 | 7420 | 285 | 3607 |
| Planner after follow-up | 8283 | 7451 | 291 | 3615 |
| Bounded execution before and in the comparison | 2104 | 1930 | 116 | 666 |
| Bounded execution after follow-up | 2171 | 1991 | 121 | 698 |

Counts use the same 18 planner paths and four execution paths in all
versions. A missing file contributes zero. Nonblank source excludes lines
beginning with `//` after trimming. The branch count uses Roslyn syntax nodes
for conditionals, loops, case labels, switch expression arms, catches,
logical AND/OR and binary patterns. It is a proxy for source complexity.
Closure dropped from 338 to 315 such nodes and rollback from 190 to 177.
The largest planner method went from 116 to 119 including local functions.
Overall code size and branching increased despite the consolidation.

* One reverse dependency index handles lexical boundaries, control, data,
  order, resources and effects. A changed value can invalidate consumers.
  An order-only dependency can require revalidation without implying that
  a producer's data changed. Unavailable boundary exports propagate to
  callers without deleting independent siblings.
* One candidate builder replaced two restoration paths. Four former
  restrictions on the ordinary restore path were removed. The old path
  required one cited target, operation tasks only, a single dependency
  on the immediately preceding task and no source-bearing values. A new candidate can group compatible dependencies at
  the original placement. The coordinator owns compilation and acceptance.
* Stable accepted IDs remain significant. A fresh label or ID alone cannot
  undo a rejection. Branches, iteration scopes, operations, data bindings,
  transformations and cleanup phases remain part of the comparison.
  Retained definitions never cause execution. The mandatory local and
  global reviews still gate acceptance.
* The planner still compiles complete candidates. Cross-block restoration,
  changed contracts, group calls, ambiguous ownership and closed scopes
  can still require ordinary planning. The index represents declared
  dependencies. It cannot infer arbitrary resource aliases inside opaque tools.

## Fresh comparison

**0/3 deliveries verified**, compared with one earlier verified private
report. Neither unfinished planning run reached execution. The follow-up
changes have no live qualification result yet.

All runs used new workspaces and Server sessions, the original task templates,
`gpt-6.1-terra`, the existing supplement only, the prior per-case planning
envelopes and the existing verification rules. There were no imported plans,
technical answers, manual edits or manual completion claims. The SlimFaas
template pins the current comparison refs, so the reviewed diff changed
from the older run. DeckCraft retained the qualified CLI and Amazon retained its original
phase policy. The per-session estimates of €2.00, €2.25 and €2.85 use
application pricing. They are distinct from the captured campaign tariffs
used for settled HTTP costs. Each dispatch remained subject to both gates. The historical comparison rows
come from [the previous qualification](autonomous-qualification.md).
The run keys use the prefixes `code`, `deckcraft` and `amazon`, the displayed
commit and suffix `fresh17` or `fresh18` separated by hyphens.

Settled costs use recorded tariffs. A dash means no measured phase.
Total elapsed time includes review and orchestration. The phase order is
intent, selection, implementation, discovery, draft, repair, local judge,
global judge. Calls count logical planning requests and execution HTTP
attempts. Consults count completed calls whose transitions are all
administrative and include evidence consultation. Their time includes
receipt recovery. Skipped transitions count recorded host decisions.
They cannot establish a counterfactual reduction in LLM calls.

| Scenario and source | Plan s | Run s | Total s | Plan in/out | Run in/out | Plan € | Run € | Settled € | Outcome |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| SlimFaas `3a90fff2` | 1101.104 | 513.142 | 1680.289 | 171239/10866 | 188425/1475 | 0.448603 | 0.444893 | 0.893495 | verified |
| DeckCraft `07c865db` | 4604.567 | — | 4604.567 | 1498734/51040 | 0/0 | 3.721439 | 0.000000 | 3.721439 | not_started |
| Amazon `27dd8f3b` | 2121.549 | — | 2121.549 | 544769/26199 | 0/0 | 1.388244 | 0.000000 | 1.388244 | not_started |
| SlimFaas `3159dd53` | 612.805 | 410.117 | 1103.279 | 192006/11302 | 306510/1834 | 0.498907 | 0.721076 | 1.219983 | needs_reconciliation |
| DeckCraft `3159dd53` | 676.041 | — | 676.041 | 167519/6763 | 0/0 | 0.420878 | 0.000000 | 0.420878 | not_started |
| Amazon `3159dd53` | 4794.949 | — | 4794.949 | 2105878/101877 | 0/0 | 5.369239 | 0.000000 | 5.369239 | not_started |

| Source | Phases | Calls + execution | Skipped | Consults | Consult s | Consult in/out | Consult € | Closed |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| SlimFaas `3a90fff2` | 1/1/1/7/4/0/1/1 | 16 + 6 | 3 | 2 | 63.002 | 22876/282 | 0.054491 | 2/2 |
| DeckCraft `07c865db` | 1/1/43/19/43/3/2/0 | 112 + 0 | 29 | 27 | 1000.296 | 352392/6363 | 0.848796 | 0/7 |
| Amazon `27dd8f3b` | 1/1/13/13/13/1/0/0 | 42 + 0 | 3 | 13 | 508.901 | 170979/4838 | 0.419972 | 0/9 |
| SlimFaas `3159dd53` | 1/1/1/7/4/0/1/1 | 16 + 7 | 3 | 3 | 76.126 | 42327/549 | 0.100951 | 2/2 |
| DeckCraft `3159dd53` | 1/0/1/11/5/0/0/0 | 18 + 0 | 0 | 5 | 124.774 | 57457/722 | 0.136928 | 0/1 |
| Amazon `3159dd53` | 1/1/25/10/55/14/1/0 | 107 + 0 | 10 | 43 | 1418.222 | 867014/17397 | 2.096448 | 0/11 |

| Source | Present | Rollbacks | Outside rollback | Invalidated | Identical | Changed | Outstanding | Auto batches |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| SlimFaas `3a90fff2` | 10 | 0 | 10 | 0 | 0 | 0 | 0 | 0 |
| DeckCraft `07c865db` | 33 | 2 | 33 | 14 | 0 | 0 | 14 | 0 |
| Amazon `27dd8f3b` | 14 | 0 | 14 | 0 | 0 | 0 | 0 | 0 |
| SlimFaas `3159dd53` | 9 | 0 | 9 | 0 | 0 | 0 | 0 | 0 |
| DeckCraft `3159dd53` | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| Amazon `3159dd53` | 38 | 0 | 38 | 0 | 0 | 0 | 0 | 0 |

SlimFaas planning was 488.299 seconds faster on the new diff with the
same 16 planning calls. Its settled cost increased and delivery failed.
DeckCraft ended much earlier without accepted work. Amazon consumed
43 administrative consultations versus 13, costing €2.096448 of its
€5.369239 known charges. Its earlier run settled 41 of 42 requests.
The previous SlimFaas report was the only verified deliverable across
the six runs.

Task counts compare accepted IDs with the most recent invalidated original
per ID. “Outside rollback” counts present IDs absent from that history.
“Identical” and “Changed” count accepted restored definitions with unchanged
or changed content. None of the three fresh runs triggered rollback, so
no live definition reuse or regeneration after rollback was observed.
The ledger does not count individual compiler visits or distinguish the
authorship of every unchanged task. These runs cannot establish savings
from reconstruction. Intent extraction produced different numbers of
obligations, and a closed obligation is not a verified deliverable.

### SlimFaas

The local and global judges accepted the plan. The delegated review covered
all nine tasks at revision 62. The private checkout independently matched
the full history, merge base `92421fde`, head `58bedf23`, eight changed
paths and nine hunks. Four repository tests passed. The bounded invocation
then reported 46 terminal tool observations and only 45 journaled admissions.
The unmatched event was a denied file read. The historical host refusal
cannot be established retrospectively. Execution remains in reconciliation.
The checkout was preserved. No private report was delivered or verified.

### DeckCraft

The first navigation request was followed by an index read. Drafts then
kept offering the same four operations while the model requested other
pages. The qualification policy detected a four-decision cycle and
cancelled after 18 settled calls at revision 75. No checkpoint, delegated
review, execution, downloaded presentation or render verification followed.

### Amazon

The first rejected draft at revision 36 had no allowed control export.
The first correction passed that check. The local judge then found that
failure paths lacked a caller-facing result. The downstream return clause
was present in the review. The planner withdrew its premature closure
claim. At revision 240 another draft lacked an eligible control export.
Replanning continued without advancing past 18 checkpoints and 38 tasks.
Of 107 requests, 106 have usage and one has no receipt. Neither live browser
execution nor workbook verification was reached.

At revision 264 the HTTP 200 stream stopped after 4,096 consecutive JSON
whitespace characters outside a string. The captured content was 6,680
characters including 4,317 trailing whitespace characters. The unfinished
expression was nested in a conditional. Passing the earlier request ordinal
did not eliminate the provider failure. No causal claim about the provider
or savings from the Boolean schema change is justified.

### Offline follow-up

* `ddc70a3c` preserves explicit navigation during history-only reads.
  On DeckCraft revisions 59, 63, 67 and 71 the corrected preparation kept
  the catalogue available. The first draft at 55 remained available.
  The four original context objects measured 24,859, 26,255, 26,251 and
  26,255 bytes. The staged objects measured 29,937, 31,301, 31,297 and
  31,704 bytes before final wire encoding. This measures changed choices. A live reduction in call count remains unproven.
* The same commit exposes closed control outputs and exact forwarded values
  from the existing binding rules. On Amazon revisions 35 and 37 the list
  used 46 bytes for one port. Revisions 239, 241, 245 and 253 used 220 bytes
  for four ports. Sibling data, guards, order-only edges and outputs of open
  controls do not establish the binding. The validator still rejects the
  original invalid behavior.
* `6b5f6dec` records policy refusals before dispatch. The bounded host must
  independently match the failed SDK event, identity, canonical arguments,
  order and terminal state. Refusals consume action allowance and cannot
  count as successful reads. No past action or receipt was rewritten.
* `02c464e1` reports execution tokens and verifies a preceding construction
  finding against the exact issued repair request before evaluating the
  terminal stall. The stopped diagnosis, both transport records, original
  failure, physical attempt and absence of receipts are checked separately.

### Financial close of the comparison

The three fresh runs added €7.010101 in known charges rounded to six decimals.
After SlimFaas and DeckCraft, measured reads agreed on 7,026 and 7,044
attempts respectively with the same 26 prior unresolved attempts.
After Amazon the cold and warm HTTP reads (348.906 and 1.831 seconds)
agreed on 7,151 attempts, €299.146457 known and 27 holds totalling
€16.540899. The campaign HTTP upper bound is €315.687356, with €13.875567
of supplement exposure. Application admission failed closed with
`unretained_diagnostic_application_hold`. No available planning credit
was certified by that read.

The exact preview for `amazon-3159dd53-fresh18`, revision 264, request 107
is `6c027f18e6a3f6e0c852fdcd7fba74692ea9848bef69d7cd56a7318a84f9fc07`.
The €0.497379 application reservation includes €0.495985 of HTTP liability.
The difference is €0.001394. This preview was not applied. The authority
for request 42 does not cover it. Inspection did not replay, resume or release funds.

## Validation

* Before the comparison, 285 focused and all 3,892 Release planner tests
  passed. The full Server run passed 3,096 tests and skipped three opt-in
  tests. Those three passed separately with the local SDK fixture and the
  bundled Playwright module.
* At `02c464e1`, the Release solution and benchmark project built with
  zero warnings and zero errors using .NET SDK 11.0.100, `-m:1`,
  `-warnaserror` and `--no-restore`. The Release planner suite passed
  3,894 tests. Some requests exceeded advisory input targets, including
  9,916 estimated tokens against 8,000 for a draft.
* Copilot Core passed 190 tests, Flow Copilot 13 and Copilot MCP 274.
  Of 642 targeted Server cases, 641 passed together and the browser case
  timed out under concurrent load. It passed alone with the same timeout.
  The targeted run includes the retention and campaign-report fixtures.
  The entire Server suite was not repeated after the follow-up.
* The final Release assemblies reproduced the historical DeckCraft 102,
  103 and 205 results and the 15-action SlimFaas projection. The archived
  Amazon stream still had the same unfinished content and whitespace.
* A fresh process read the seven original record entries for request 107
  and produced the identical preview hash. The report reader rechecked all
  six rows against their source and previously recorded costs. No execution
  or model inference was involved in this verification.
