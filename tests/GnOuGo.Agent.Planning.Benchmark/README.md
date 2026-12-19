# Planning benchmark

Offline decision replay reports `regeneratedPhase` and `directContributionOffered`. A historical implementation or discovery frontier may now present the extension grammar under the draft policy. An offer is an opportunity, never a saved call. Replaying a combined request starts at the same step or binding decision. Compare matched request identities, distinguish repeated pending revisions from physical attempts and report missing receipts separately. No response is invented for a billing refusal.

The benchmark runs the same progressive planner, compiler and execution runtime as the Server. A scenario supplies its inputs, discovered capabilities, model adapter and independent outcome checks. Scenario names and expected answers belong to the harness. The planner consumes the discovered contracts.

When `--accepted-plan-source` specifies `awaitScopedRevision`, use `--await-scoped-revision`. The harness sends an empty additional prompt so repeated repairs retain the original obligation IDs and indexed clarifications. The revision command supplies the technical guidance. Each new owner still needs its own review, approval and execution evidence.

After the resume deadline, this protected staging path can still import the exact
saved plan while its encrypted head and payload remain available. It checks the
saved artifact hash, revision, owner, accepted checkpoint and indexed sources.
An expiry fence, a missing payload or an unsaved plan prevents this import.
The source stays expired. The destination rechecks permissions and contracts.

The [adaptive planner qualification](../../docs/adaptive-qualification.md)
includes the offline coordinator, cold discovery, repair and context measurements.
Its scripted responses and in-memory tools require no inference configuration.
Run `python scripts/measure-incremental-planner.py before` before editing the
planner and `python scripts/measure-incremental-planner.py after` after editing it.
Use `--summarize` to read a saved TRX. Per-case and per-phase measurements stay
under `artifacts/local-planner`. This filter is independent of the frozen fixtures.

Run `python scripts/measure-incremental-planner.py scale` for the offline
coordinator, repair, recovery and growth tests. The full report is
`artifacts/local-planner/scale.json`. The optional `compare-scale` command
also needs the pre-change `initial500.trx` and `selectionBefore.trx` in that
directory. It keeps baseline admission failures and rejects an unverified
replacement. The selection probes measure projections only. The chain cases
start with an empty plan, an indexed obligation and a known contract.
The two-block case interrupts every issued local review, global review
and correction before dispatch. The six-block case fans out from one
seed into four separate paths, then folds their terminal records into
one public result. Its oracle compares every actual argument and the
returned string against values computed from path lengths. The comparison
requires both 500-task cases, checks each phase maximum and flags input
growth above 2.2 times when doubling a sparse chain from 250 to 500 tasks.

The `qualification` table also distinguishes ordinary and strict ceilings,
forced checkpoint round trips and in-memory advances. `DiverseReaders`
uses shuffled, seeded operation and task IDs. Its fresh rows start before
intent and provider discovery. Other rows start with an indexed request,
a selected block, an empty plan and an available synthetic catalog.
`IndependentBatches` visits 50 business blocks, and `RepairPositions` checks
one or two separate input corrections. `NestedProjection` and
`CompositionProjection` measure serialized review units on preassembled
plans. Their results never count toward approved executions.
The wide selection probe measures startup separately and loads each offered
requirement page from the same initial state. It checks every original and
the largest recovered follow-up. For corrections, calls and input from the
first edit include the subsequent reviews through final acceptance.

The optional local `div-baseline.trx` contains the same
`InMemoryScale`, `StrictScale` and last-span probes run against the original
production implementation with measurement access to the request builder.
If present, `compare-scale` includes those resource deltas and failed probe
sizes under `qualification.before`. The process peak is a high-water mark
shared by successive cases. Allocated bytes are cumulative deltas for a
case and include coordinator and test harness work. Compare repeated runs
on the same machine before interpreting small timing differences.
To include a second measurement, run the Release planning tests with
`GNOUGO_OFFLINE_MEASURE=1`, filter
`FullyQualifiedName~InMemoryScale|FullyQualifiedName~StrictScale` and
the TRX logger. Pass this file to `compare-scale --observations <path>`.
The comparison requires approved, executed results for both modes at 20,
40, 80, 160, 250 and 500 tasks.

## Run the deterministic corpus

From the repository root, run one repetition of each fixture. Fixture mode compiles the eight frozen TaskPlans with the production compiler and executes their variants against in-memory capabilities. It makes zero provider requests. The planning status is `compiled_fixture`. Progressive generation is measured separately in live runs.

```sh
dotnet run --project tests/GnOuGo.Agent.Planning.Benchmark -- --phase fixture --repetitions 1
```

Use `--case <name>` to select one case. The runner records the planning status, logical calls, execution variants, safety violations and elapsed time. The final JSON summary includes one scenario row per run. Deliverable checks use the scenario oracle, including ordered results, reopened files or independently captured effects where applicable.

The `plan_origin` field identifies a compiled fixture or a fresh generation attempt, including a pilot that stopped before producing a plan. The execution status and oracle record whether a deliverable was produced and verified.

Planner validation publishes this JSON as the `planning-scenarios` CI artifact. The [recorded fixture results](../../docs/evidence/pr120-planner-cleanup/fixture-results.json) include every variant, its outcome and the elapsed time.

## Recover a planning deadline with an unconfirmed attempt

For a stopped Server planning request whose captured deadline elapsed with a single
unconfirmed physical attempt, preview `retain-uncertain-request` with
`--retention-kind expired-unconfirmed-planning-attempt` and the original run,
collection and request ID. The preview checks the captured deadlines, tool-free
request, receipt stores and both reservations. With operator authorization, apply
the exact preview hash to permanently close the old request and run. The HTTP hold
and any uncovered part of the application hold remain in the campaign. Run a fresh
`financial-audit` before admitting an independent session and preserve its
execution and verification reserve.

When a run uses a supplement, pass the same `--limit-to-supplement <reference>`
to `financial-audit`. The report includes the authorized allowance and the
HTTP exposure charged to it alongside campaign totals and application holds.

For a stopped diagnostic Server generation ending in an error-only HTTP rejection,
use the same preview with `--retention-kind exhausted-planning-retries`. Both
transport journals must agree. Each earlier attempt must be a captured transient
rejection or a recorded structured whitespace regeneration. A complete response,
usage, recovered receipt or unverifiable attempt blocks this disposition.
For every physical attempt the HTTP ledger retains its full reservation and
the application ledger contributes only the positive difference for that
same attempt.

The same command covers a terminal structured-output whitespace stall.
The stopped diagnostic must match the captured monitor failure, incomplete
native stream and separate Server and campaign records. Either the recorded
regeneration policy or the physical attempt limit must be exhausted.
This check never grants a retry and never turns partial
bytes into usage. Review the ordered holds and authorize the exact evidence hash
before applying. The outcome stays inconclusive and cannot be replayed or resumed.

An owner can have both a reissued generation and a later terminal reservation.
When inspecting that later reservation, the campaign verifies the earlier
generation's matching journals and existing reissue closure. The earlier request
continues to account for its own physical hold and any uncovered application cost.

## Report exported runs

Use `--inspection-index-only` on a live run to export the paged call and event
index. Each call includes its session-owned export path. An authorized inspection
session can retrieve its full exchange from the encrypted journal.

```sh
dotnet run --project tests/GnOuGo.Agent.Planning.Benchmark -- --scenario-report run-a.json run-b.json
```

This command reads the supplied Server exports or individual corpus result rows and prints JSON to standard output. It does not open a campaign or a journal. Each row distinguishes planning, execution and deliverable verification. Logical planning calls and physical attempts are counted separately for retries. Execution has its own attempt count. EUR costs and outstanding reservations are attributed to the run and phase. A missing measurement is JSON null. An elapsed duration covers the interval recorded by the producer.

To report an authenticated Server run by its campaign record key, use the same benchmark with `--schema-portability scenario-outcome --workspace <workspace> --campaign <campaign> --run <record-key>`. The report reads the selected owner's planning receipts and the individual form's execution and agent receipts. It includes their outstanding reservations. When the run records them, the report also counts distinct successful caller downloads, observed product visits, workbook cells read back, slide reviews and changed files read. The independent oracle supplies the overall verification result and its first recorded failure code. A planning finish recorded before form submission supplies only the planning duration. The end-to-end duration remains unknown until a later finish is recorded.

## Live qualification

The `scenario-outcome` view also reports admitted calls by phase, known planning tokens, closed and total requirements, public bindings, answer batches and recorded operator revisions. A missing historical field is null. A stopped owner can retain a pre-dispatch financial refusal in its last request even after its pending call has been resolved. Inspect the retention disposition for subsequent operator actions.

Use `--schema-portability financial-audit --measure-reads --workspace <workspace> --campaign <campaign>` to time a cold and a warm read of the same ledger under the campaign lease. The audit checks the two totals for equality and times application hold verification separately. For a single physical exchange, `--schema-portability inspect-http-request --workspace <workspace> --campaign <campaign> --request-id <issued-id>` reports native body bytes and available timing boundaries. The send-to-headers interval includes transport and network time. The headers-to-completion interval includes stream transfer, decoding and local processing.

Run `dotnet run -c Release --project tests/GnOuGo.Flow.Planning.Smoke -- --compare-literal` to compare separate and combined intent decisions in one local process. The first pair warms both paths. Each row reconciles serialized request components, recovers the global review, approves the exact artifact and checks the executed numeric output. The model responses in this measurement are scripted.

Live campaigns use the tenant's encrypted evidence store. Before dispatch, inspect the existing campaign, captured model and tariffs, authorization, outstanding reservations, execution reserve and remaining balance. Planning, approval, effectful execution and caller verification have separate authority. Each physical retry consumes its own admission. An unresolved response keeps its reservation and requires exact-request reconciliation before another attempt. Parameter changes and operator revisions retain their own provenance.

Use `--schema-portability report` to compare matching source, model, limits and cohorts. Its qualification gate requires consecutive fresh runs and both Collections variants. The local code-review oracle checks the pinned checkout and report. The workbook oracle checks observations, exact rows and cleanup. DeckCraft qualification reopens the native presentations and checks the caller's downloads.

The [PR #120 scenario outcomes](../../docs/evidence/pr120-live-qualification/outcomes.json) record the source revisions, observed deliverables, attempts, durations, measured costs and outstanding reservations.

After a Release build, run `pwsh -File tests/GnOuGo.Agent.Planning.Benchmark/Test-QualificationBuild.ps1`
from the checkout. It compares assembly source revisions, records SHA-256 hashes,
pins the source-built Cmd MCP executable and runs the historical Cmd and Browser
regressions sequentially. Use `-ManifestOnly` to capture the binary identity.

Add `--measure-stages` to a live Server run to capture timestamped host, planner,
admission, journal and settlement spans. Nested spans overlap. Intersect their
boundaries with physical send, header and completion timestamps before summing.
The benchmark rechecks the publication identity of each retained HTTP journal
on each admission. A campaign instance can remember up to 64 verified hash and
reservation comparisons. Changed publications, changed expectations and cold
processes require an authenticated body read. Other hold dependencies are
checked independently each time.

Before fresh local code review planning, the runner checks the campaign's completed native SDK Chat Completions attempts on the pinned endpoint and model. A confirmed rejection of an explicit tool reasoning setting fails preflight. If the default was rejected, the runner can capture `none` when a metered success used the same tool definitions and wire settings. The check issues no provider request. Retained sessions keep their original profile. Final verification still requires the SDK to inspect the pinned checkout and deliver the review.

For a retained Server selection, discovery or extension request, run the following command against its existing campaign workspace. It checks the original receipt against the exact issued schema, then measures a freshly prepared request at the same accepted plan. The output reports both request sizes, both schema checks, elapsed preparation time and the accepted plan hash. The command performs no inference or workflow execution.

```sh
dotnet run --project tests/GnOuGo.Agent.Planning.Benchmark -c Release -- --schema-portability decision-replay --workspace "<campaign workspace>" --campaign "<campaign>" --run "<run>" --revision <issued-revision>
```

Use `--all-revisions` to enumerate the owner's retained managed revisions. The report counts idle and expired revisions, reports missing issued requests separately from conflicting originals, and verifies representative history reads in memory against their original bytes in every phase that offers them. No request is dispatched. Simulated evidence reads and historical provider responses have distinct counters.

Compare `originalEstimatedInputTokens` and `regeneratedEstimatedInputTokens` on
the same complete request pairs. Report increases and decreases separately.
These are admission estimates. Only a physical receipt measures provider tokens.

An implementation decision may display a requested historical interface page in its active evidence when the current producer interface still matches it. Replay verifies the displayed value against the archived original under the same evidence key in either location.

To validate each retained response against its original logical request, supply `--original-receipts` in place of `--revision`. This reads the campaign archive and reports paired responses, missing logical requests and missing receipts separately. It also works when managed planning revisions have expired. Regenerating a request still requires its exact retained revision.

The [planner architecture](../../docs/workflow-planning-v9.md) describes construction, approval and replay. The [frozen campaign procedures and authorization history](https://github.com/GnouGo/GnouGo/blob/5818236718b1f92a6b73abccce793f6aba23323f/tests/GnOuGo.Agent.Planning.Benchmark/README.md) document the commands and gates used for earlier runs. Their scoped grants apply only to their recorded owners.

A read-only campaign census is available through `decision-replay --all-original-receipts`. It enumerates campaign-owned logical request and receipt keys, verifies paired structured responses, and reports missing records and unsupported unstructured requests separately. `decision-replay --list-runs` lists the owners that can be inspected with `--run`. These modes use the existing workspace and campaign arguments.

Use `extend-budget` under the campaign lease with the fixed old and new ceilings and a stable authorization reference. Pass that reference to `--limit-to-supplement` on each live worker, including a resumed worker. Physical admission counts the full HTTP exposure of requests updated since the grant, any application reservations outside HTTP accounting, and the protected execution reserve during planning. This additional check covers execution attempts and retries across worker restarts. The campaign-wide ceiling continues to cover the full history.

For a new Server planning request the metered client prepares its exact campaign
journal and checks the first attempt under the dispatch lock before committing the
application hold. An unstarted prepared journal is checked again after restart.
Physical publication rechecks the balances for every attempt. Interruption after
the application write, uncertain sends and pre-existing holds retain their usual
recovery requirements. A failed preflight never releases an older hold.

The live qualification driver can cancel a settled diagnostic session under the
session lease. It requires a contiguous cycle of administrative decisions spanning
at least two periods, three calls and the captured nonproductive target. Missing
receipts, pending work or unverified usage prevent this stop. The report's
`stalled_decisions` records the revision, plan and decision fingerprints for offline
reproduction. Inspect the retained decisions before any fresh attempt.
For a single run, `decision-replay --original-receipts` includes the captured
progress policy, completed transition counts, administrative reads, discoveries,
repeated tokens, effective corrections and milestone intervals where available.
The report separates selected contracts, prerequisite bindings and satisfied
dependencies from checkpoints with new executable behavior, public binding changes
and individual obligation closures. `betweenAcceptedContributions` counts logical
calls between checkpoints adding behavior or a public binding. A multi-task
checkpoint is one contribution. `betweenClosedObligations` records a zero interval
for obligations closed together. Missing checkpoint data breaks both series.
These are historical transitions, including work later invalidated. Only the
independent delivery oracle can establish verification, so replay leaves
`deliverableVerified` unknown.
Interval estimates come from the planning session. Use the physical campaign
ledger for cross-run costs. See the [December 15 comparison](../../docs/evidence/planner-convergence/dec15-offline.md).

For a prepared first attempt refused against a supplement, preview
`retain-uncertain-request --retention-kind admission-refused-after-campaign-preparation`
with the exact run collection, run key and request ID. The preview verifies the
request-bound refusal, both journals, Server index, captured policy and amount
against the historical grant and ordered HTTP exposure. Ambiguous grants or
changed exposure fail verification. A newer grant cannot substitute for that
evidence. The preview changes no records. Permanent retention needs separate
operator authorization and the preview hash. It keeps the entire application
hold, bars replay and continuation, and never opens an expired owner for commands.
Repeat the financial audit with the current supplement before fresh work.

For a stopped Server planning request with an explicit nonretryable billing rejection, `retain-uncertain-request --retention-kind provider-billing-rejection` previews the evidence. It requires a single matching Server and campaign attempt, an error-only response, a correlated provider request identifier, and an outstanding bounded reservation. Applying the preview requires the operator's authorization and the exact evidence hash. The hold stays on the ledger and the old run can no longer be replayed or continued. An invoice or usage receipt is still required to settle its cost.

## Interrupted Server planning

For a settled imported owner, pass `--settled-import --resume-scoped-revision`
with the current revision and `--verify-scoped-baseline` with its accepted hash.
If the campaign observer missed the settlement of its last issued call, the
runner verifies the original observed revision, exact request, both receipts
and adjacent settled Server revision under the owner lease. The resumption
records both revision numbers and retains the prior observation fingerprint.

To reissue a confirmed transient provider interruption in `server-live-plan`, supply
`--resume-interrupted-generation <pending-request-id>`, `--resume-scoped-revision <revision>`
and `--verify-scoped-baseline <plan-hash>` with the original campaign, owner, planning
envelope and transport profile. Use the existing supplement reference. The driver
checks the unexecuted Server checkpoint, exact native and campaign journals, frozen
tool contracts and all other open reservations before issuing the protected command.
The first successor dispatch records its link to the original request. The campaign
keeps the HTTP hold and any excess of the matching application reservation over
that hold until authoritative usage is available.
