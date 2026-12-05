# Planning benchmark

## Scenario results

The corpus runner emits a `scenarios` array in its final summary. For a read-only report from exported Server runs or individual corpus result rows, run the following command from the repository root.

```sh
dotnet run --project tests/GnOuGo.Agent.Planning.Benchmark -- --scenario-report run-a.json run-b.json
```

Each row reports planning and execution separately. Deliverable verification comes from the execution oracle. A missing observation is JSON null. Logical planning calls, physical planning and execution attempts, known EUR costs and unresolved reservations have separate fields. Fixture runs use a local adapter and incur zero provider spend. Report generation opens only the supplied files and writes to standard output.


The benchmark uses the single active format-11 incremental planner, deterministic
TaskPlan compiler and JavaScript → YAML v15 runtime. Previous planning protocols
cannot be selected, continued, replayed or upgraded. Their encrypted records,
financial evidence and committed reports remain unchanged historical data.

## Adaptive live qualification

A fresh `server-live-plan` session with `--adaptive-mcp-tools` records the selected binaries, their source and the `workflow-agent-observations-v2` profile. In the Amazon scenario, known browser operations, ordered visits, workbook creation and readback are explicit workflow steps. The native business runner can use the guarded browser read when its next action depends on an observation.

The local review uses the shared managed Copilot SDK runner. Its catalog inspects the host sandbox policy before planning. Native `view` and `apply_patch` use the controlled filesystem. The signed review can authorize scratch files under `.review-notes/` in its disposable checkout. The host checks every requested write destination and verifies the clean tracked tree before and after the SDK review. The workflow runs the pinned unit check before the SDK explores the changes. Its public report and the independently reopened local file must agree. Publication requires a separate scenario and authorization.

The Server binds the reviewed stage, allowed tools, workspace and limits to its invocation. It records the actual calls and results. An SDK permission request uses the workflow's one-use human-input channel. Business model calls and SDK inference use the campaign's respective admission paths.

The live qualification host follows both inspection cursors when exporting a stopped or review-ready session. Its protected summary includes every returned event and the latest metadata for each call key. It downloads each distinct exchange once per export through the authenticated session endpoint.

## Responsibilities

Compiler/host validation establishes technical facts: exact contracts and values,
types, references, scopes, permissions, provenance and limits. A transient business
projection describes actual actions, arguments, results, conditions, dependencies
and effects; generator descriptions are not proof of behavior.

Local Judges assess coherent business fragments. Mechanical exports and closures
consume no Judge calls. Completed workflows receive global review; a complete small
fragment can receive local and global review together. The short verdict is `ok`,
`needs_change` or `needs_context`. Targeted context and supported reassessment use
the existing request journal and count toward every allowance. Review grants no
execution permission.

Independent runtime oracles determine business acceptance. A generated artifact,
accepted checkpoint, favorable Judge, successful build or simulated response is not
an execution result.

## Frozen comparison and acceptance

The immutable Collections reference is
[`6469a1a3`](../../docs/evidence/compact-taskplan-6469a1a3-collections-runtime.json):
26 logical calls, including eight Judge calls; maximum complete Judge request
26,394 bytes. Keep this evidence attributed to that production source.

Freeze candidate source and harness, model, reasoning, phase limits, output
reservations, MCP binaries/contracts, inputs, permissions and oracle versions before
dispatch. Do not change settings in a session or combine source and parameter tuning.
Compare under matching captured settings and disclose any incomparable evidence.

Qualification requires two consecutive fresh, intervention-free executions each
of Collections, Amazon and Review PR on one final production source. Both Collections
runtime variants must pass in each qualifying run. Automatic local corrections are
allowed; operator plan revisions are diagnostic interventions and cannot qualify.
Four Judge calls, 26 total logical calls and 13,197 complete Judge-request bytes
are retained efficiency indicators, not qualification or dispatch gates. Count context,
reassessment and correction calls. Include instructions, response schema and envelope
in bytes and reconciled component measurements. Do not lower output reservations
or weaken checks to meet these thresholds.

The read-only `--schema-portability report` aggregates the existing live and corpus
records. Supply the final `--source` and exact `--amazon-cohort`, `--code-cohort`
and `--collections-cohort`; omitted cohort options use `--cohort`. Each scenario's
latest consecutive repetitions must preserve its frozen profile. Failures,
interrupted attempts, missing repetitions, changed profiles and operator planning
revisions break the streak. Collections requires both nominal and alternate
oracles, artifact-bound delegated approval and no effects. Historical two-scenario,
three-repetition manifests remain unchanged and cannot substitute for this gate.

```sh
dotnet run --project tests/GnOuGo.Agent.Planning.Benchmark -- \
  --schema-portability report --workspace <workspace> \
  --campaign schema-portability-20261019-incremental --source <final-sha> \
  --amazon-cohort <amazon-cohort> --code-cohort <review-pr-cohort> \
  --collections-cohort <collections-cohort>
```

The unchanged independent oracles require:

- Collections: contributive reusable group, parallel per-item calls, exact ordering
  and duplicate preservation in both runtime variants, no unrequested effects.
- Amazon: complete observations and continuation handling, exact product identities,
  workbook contents and browser closure even after failure.
- Review PR: pinned checkout provenance, actual commands and results, local report
  contents and cleanup inside the disposable checkout.

The frozen business-defect corpus covers wrong targets, semantic input/output
mismatches, real omissions, forbidden duplicate effects and cleanup defects, plus
correct fragments with legitimate future work. Mocked cases verify controls; only
real model/runtime runs demonstrate convergence.
Repair regressions also keep a cited consumer unchanged while correcting its actual
upstream producer, then require renewed review and verify the executed result.
Cosmetic, unrelated, stale-context and repeated ineffective changes remain non-progress.
An empty-only result type can be technically valid while failing its business
obligation. Preserve its received payload and Judge finding; do not silently remove
bounds. Explicit diagnostic revisions remain interventions, not qualifying runs.

## Admission, retries and accounting

Before every paid launch inspect the existing encrypted campaign, unresolved
requests, financial authorization and conservative balance. The shared campaign is
`schema-portability-20261019-incremental`. Never create a new ledger to bypass old
spending, reservations or closures.

Each physical attempt reserves calls, tokens, time, money and mandatory-review
headroom before dispatch. There is one accounting owner. Confirmed, completely
received, journaled HTTP 500/502/503/504 and recognized temporary 429 may retry within
the captured policy: three attempts maximum, zero uncertain retries, existing
backoff and `Retry-After`. Timeouts without a response, interrupted bodies,
disconnects, invalid model output and output exhaustion do not retry automatically.
All failed-attempt reservations remain unknown usage until independently verified;
a later successful attempt does not release them.

The explicit `--server-transport-policy Profiles/server-independent-generation.json`
can be combined with `--accepted-plan-source <file>` on a fresh `server-live-plan`
run. The file contains the Server's `acceptedPlanSource` fields in camel case.
Use `workflows/<campaign>` as its workspace parent. The source session, revision,
plan hash and destination-bound baseline hash are retained in the session.

The `server-independent-generation.json`
profile captures version 2 for a fresh actual Server session: three physical
attempts total, at most one independent attempt after observed tool-free transport
loss, unchanged 600-second attempt deadlines/backoff, and a hard 1,260,000 ms total
generation duration. The default and historical captures remain confirmed-only.
The one AI.Core retry owner retains earlier stream bytes and every uncertain hold;
only the final complete response can contribute to the TaskPlan. Cancellation,
permanent errors, invalid protocol, recoverable usage/completions and interrupted
ownership cannot authorize another send. Terminal incidents still use exact
preview/apply retention, which preserves all attempts and forbids the old run.

For a fresh planning run behind a 300-second proxy, the optional
`--server-transport-policy Profiles/server-proxy-270s.json` gives each
generation request one 270-second attempt. The journal records the client
deadline, first and last bytes, terminal marker and usage separately. A
client deadline alone does not establish a proxy timeout. An unfinished
stream requires receipt recovery or explicit retention of its full hold.

For fresh plans, `Profiles/server-proxy-270s-confirmed.json` permits up to
three separately reserved physical attempts, 60 seconds of cumulative waiting,
and zero uncertain retries. Existing captures retain their original limits.
Workflow and SDK inference capture the configured provider policy with a ceiling
of three attempts and 270 seconds per upstream request. A stricter request,
provider or client timeout still applies. The journal owns confirmed rejection
retries. Each extra SDK attempt also consumes an existing SDK inference and
token reservation before the campaign admits the send. A client using the
original loopback protocol receives one attempt. The relay preserves the
validated provider cooldown on a terminal HTTP response. Runtime model calls
under an application or workflow budget reserve each physical identity in
the active scope and its parents. A confirmed rejection retains its exposure.
Verified final usage settles its own identity. Recovery of the exact response
uses the original identities and snapshot. If a parent denies the next attempt,
the failure records the previous HTTP status and the number of attempts sent.

For an uncertain request, run `--schema-portability inspect-http-request
--workspace <workspace> --campaign <campaign> --request-id <exact-request-id>`.
The command reads one encrypted campaign journal. It reports the wire fingerprint,
hashed physical and provider correlations, HTTP status, failure phase, requested
delay, earliest retry, receipt-poll history and the existing reservation. To match
gateway logs, use the UTF-8 byte count and SHA-256 of the captured request body.
The journal creation and update times describe local storage writes. Physical
send and response times have their own fields. Unknown
timestamps and usage stay null. A missing journal fails the lookup. The command
does not call the provider, settle usage, change funding or authorize replay.

Ordinary sessions preserve physical-call, correction and time targets as guards.
Captured API allocations and financial guards remain explicit.
The trusted campaign builder may capture `--advisory-token-thresholds` before fresh
session creation. This stores `token_threshold_policy: "advisory"` in the frozen
configuration and HTTP policy. All project input and cumulative-token thresholds
then warn throughout preparation, evidence admission and dispatch. Production hosts
reject this reserved authority. Estimates are not physical model limits; unsupported
API settings and incomplete responses still fail. Financial reservations cover full
request exposure and declared deployment capacity for otherwise unknown future reviews.
Without this captured mode, ceilings continue to govern admission.
Execution receives the mode from its frozen run configuration and trusted budget scope,
never inference input or headers. Mapping keeps complete required examples and original
context when estimates cross thresholds; sampling still targets small requests. Completed
agent usage may warn, while incomplete outcomes, call/time limits, evidence verification
and exact receipt recovery remain enforced. Durable budget reconstruction retains the incoming trusted mode with the saved limits and usage; it never derives authority from archived data.
For a **new authorized diagnostic session**, `--diagnostic-optimization-thresholds`
captures the distinct `optimization_threshold_policy: "diagnostic-v1"`. It also makes
planning task/operation/checkpoint/graph, call/correction/session-duration and six
nonproductive-call targets advisory. Complete contributions—including nested bodies
and cleanup above eight tasks—retain ordinary correctness checks. Warnings persist
against their session, request, business block or checkpoint and never trigger repair,
rejection or approval. Demonstrated repeated strategies on unchanged useful state still
stop with exact attempt evidence. Production hosts reject this reserved policy; existing
token-only captures retain their narrower meaning.

The diagnostic policy applies through schemas, candidate repair, compilation, Core
budgets, HTTP accounting, host advancement and reports. Exact contracts, semantic
cardinalities, permissions, provenance, financial ceilings and mandatory review
reservations remain blocking. Per-request timeouts, sandbox protections and explicit
execution resource budgets—including the live execution time budget—remain enforced.
Incomplete receipts retain their exact allocation, usage and finish reason and cannot
approve a fragment or authorize replay. Reasoning usage already included in output
is never counted twice.

After received output exhaustion, the opt-in
[`larger-draft-output-amazon.json`](Profiles/larger-draft-output-amazon.json),
[`larger-draft-output-review-pr.json`](Profiles/larger-draft-output-review-pr.json) and
[`larger-draft-output-collections.json`](Profiles/larger-draft-output-collections.json)
profiles increase only draft allocation from 16,384 to 32,768. Use a fresh cohort and a
recorded hypothesis; these files do not change existing or default profiles. An exhausted
8,192-token review may instead be tested at 16,384 in its own fresh profile. A later
65,536-token experiment requires a separate hypothesis and verified provider support.
Admission prices actual phase allocations without silent clamping. Recheck usable
funds and required review/execution exposure before every run.

Optional navigation is compacted toward targets of 3k navigation, 8k drafting/correction
and 4k review tokens. An irreducible request above target can proceed below its captured
maximum; its exact measurement retains a nonblocking warning with bytes, estimate,
target, maximum and component sizes. These warnings create no repair authority.
Requests rejected before dispatch retain measurements without a paid attempt.
An indivisible required contract/context that cannot fit stops explicitly, without
truncation or silently escalating limits. `present(taskId)` means task completion;
nullability checks compare the exact business value with null.

The separately frozen diagnostic arm may capture maxima of 24k navigation, 32k draft
and 24k review using the existing `--phase-policy` file. The explicit
[`Profiles/compact-diagnostic-collections.json`](Profiles/compact-diagnostic-collections.json),
[`compact-diagnostic-amazon.json`](Profiles/compact-diagnostic-amazon.json) and
[`compact-diagnostic-review-pr.json`](Profiles/compact-diagnostic-review-pr.json)
preserve the retained scenario reasoning/output settings and change only input maxima.
They are never selected automatically. Fresh launches must also capture
`--max-input-tokens 32000 --max-output-tokens 32768` to retain these phase
reservations; explicit tighter general limits continue to clamp the profile. Preserve each scenario's
reasoning/output reservations and all cumulative limits. Do not modify an existing
session or qualification profile. Qualification uses stable identified profiles;
different profiles are disclosed rather than presented as matched comparisons.
Reports distinguish serialized bytes, conservative
component estimates, actual whole-call provider usage and retained unknown reservations.

Short evidence IDs are scoped to one issued request and its encrypted map. Reports
expose safe measurement metadata, never reconstruct mappings from later context or
replace raw receipts with resolved responses. Admission probes measure the final wire
request, including the short-ID response grammar and envelope.
Canonical-address archives are not upgraded to this navigation envelope; missing or
conflicting required mappings stop rather than reconstructing authority from newer state.

The single authorized 27 October EUR 100 supplement has reference
`gnougo-pr120-2026-10-27-supplement-100-eur-once`. Its fixed ceilings were
EUR 440.0301038327063045424449473 → EUR 540.0301038327063045424449473.
Inspect the existing authorization entry under the campaign lease and recognize
that exact entry on recovery. Never derive another increase from the current
ceiling. See the immutable [authorization evidence](../../docs/evidence/compact-taskplan-v10-accounting-authorization.json).

The separately authorized 29 October EUR 100 supplement uses
`gnougo-pr120-2026-10-29-supplement-100-eur-once` and fixed ceilings
EUR 540.0301038327063045424449473 → EUR 640.0301038327063045424449473.
The leased operator recognizes an identical entry idempotently and rejects a
conflicting authorization; it never derives another increase from the current ceiling.
See the [recorded operation](../../docs/evidence/compact-taskplan-20261029-supplement.json).

An existing independent allocation may receive an explicitly authorized supplement
through `--schema-portability extend-budget --from-eur <fixed-old-ceiling>
--to-eur <fixed-new-ceiling> --authorization <stable-one-use-reference>`.
Inspect the existing history and the financial audit's `spendingClosed` flag first.
A closed campaign rejects new increases. The campaign lease and exact reference make
an identical repeat idempotent; a conflicting reference or ceiling is rejected.
Admission verifies a continuous authorization history rooted in the unchanged
original allocation. `allowance_eur` still identifies the original grant;
`current_authorized_ceiling_eur` reports its ceiling after verified supplements
and sets the budget of new Server sessions. Existing captures, charges, holds,
configuration bindings and predecessor liabilities are not changed or reset.

Read-only readiness and accounting:

```sh
dotnet run --project tests/GnOuGo.Agent.Planning.Benchmark -- \
  --schema-portability provider-readiness --workspace <workspace> \
  --campaign schema-portability-20261019-incremental
```

Configuration readiness is not a provider generation health check. Keep
pre-generation failures, actual reserved attempts and completed receipts distinct.
A default exception attempt count does not establish a generation dispatch.
An independent probe that stops during authentication can have a prepared
HTTP journal with zero attempts. Its report preserves the authentication
failure and attempt count. Wire parameters appear only for a captured request.

`server-live-probe` also supports independent diagnostic requests. Use
`--probe-observed-workbook` for a small integration with the configured
Browser and Document MCPs. The Server reads a fresh marker from a disposable
loopback page, sends the observed page to the funded model, and verifies its
answer against the independently generated value before writing the workbook.
It opens the XLSX on disk, closes and checks the browser, and removes the
fixture. The encrypted report identifies the physical POST and model receipt.
This checks the two-tool handoff before business qualification.

A fresh business `server-live-plan` can capture `--workflow-output-tokens N`
(1–32,768) for workflow model calls. A smaller explicit step allowance still
applies. Planning, the Copilot SDK cap, physical deadlines and financial
admission keep their own bounds. Retained runs reuse their recorded settings.
Without the option the original execution allowance applies.

Use
`--probe-reasoning <declared-effort> --probe-output-tokens <positive-bound>` for the
small nonce/schema availability check. `--probe-source-request <owned-request-id>`
copies the exact retained prompt and schema into a fresh nonce/run identity.
For a fresh probe, the attempt timeout in `--server-transport-policy` caps
the provider's configured timeout. The journal records the applied deadline
and the probe keeps its single physical attempt.
Copied probes preserve the source reasoning setting, including its absence, unless
`--probe-reasoning` explicitly overrides it; nonce probes without a source default
to medium reasoning. The optional representation flag
`--probe-evidence-selection-objects` changes only the navigation evidence selector
to an equivalent singleton/batch object encoding. It retains the selectable IDs
and array bounds and never applies the response to a plan.
`--probe-require-extension` requires a generated extension rather than an evidence-only
answer. It applies no candidate and executes no business tool. Every probe has one
physical attempt, ordinary campaign admission, durable request/response accounting,
the common trace capture and a report of actual serialized HTTP parameters. It never
continues or resets its source request. Received schema validity, executable extension,
accepted checkpoint and business approval remain separate facts.
`--probe-share-schema-evidence` applies the same generic prompt presentation used by
new planner requests to an independent copy of the source prompt. It shares only
byte-identical schema branches for the same operation id/version/hash and original
pointer, keeps ancestor constraints/reference closures and the response schema,
and reports before/after bytes. The retained source request is never rewritten.

`--schema-portability retain-context-rejection --request-id <exact-id>` closes an
owned tool-free inference only after a complete, non-retryable HTTP 400 with
`context_length_exceeded` for `messages`. It requires the original request, failure
and single HTTP attempt, forbids a receipt or known usage, and fingerprints the
evidence. Repeating the closure is idempotent. All reservations remain held; the
request and any started workflow remain forbidden to replay.

Execution inference checks declared provider input capacity before reserving or
sending a fresh HTTP attempt, including the SDK proxy. Diagnostic token warnings
apply only to host targets; provider capacity remains hard. Exact completed receipt
recovery precedes this check and does not require fresh capability metadata.
For the explicitly approved Amazon observed-redirect policy, fresh Server planning
receives its existing literal-link, redirect and browser-lifetime restrictions.
The original business clauses and the v4/v5 oracles remain unchanged.
The exhausted-retries retention path can identify a completed HTTP 502
JSON gateway envelope containing exactly a nonblank `code`, a nonblank
`message` and an empty `details` array. The retained HTTP status,
completion and content type must agree. The operator's hash-bound
closure preserves the full financial reservation and forbids replay.

The read-only `financial-audit` also reports `retainedApplicationReservationsEur`
using admission's verified, ordered conservative decimal sum. Use this exact
value for separately retained application holds; it grants no funding and releases
no reservation. HTTP holds remain in their existing accounting total.

For a retained Server request with zero generation attempts, admission also
compares the original run's application reservations for that request with
the durable Server budget. Matching EUR amounts contribute once to the
separate application total. A changed amount or receipt blocks admission.

Fresh Amazon/Code Server qualifications discover tools through the existing
`ObservedMcp` scenario filter used by delegated execution. Source-bound Release
tools and their contracts stay exact; operations outside the existing delegated
allowlist are unavailable during selection. The decorator rejects business
tool/prompt invocation before artifact approval and binds both transport configuration
and the authority assembly hash into its source fingerprint. This prevents a plan
from accumulating interactive or publishing operations that its unchanged later
delegation cannot execute. Original requirements and business judges still apply.
Server's required `agent_get_by_name` bootstrap lookup preserves its existing
configured mounted HTTP transport, resolved after listener binding, with exactly
one nonempty `name` argument. The lookup owns/disposes its client factory. Agent
metadata stays hidden from discovery; all other calls, including writes, are denied.

`--probe-check-responses` performs OPTIONS and a nonexistent-response GET under the
same gateway/deployment prefix. It does not create a response, switch protocols or
claim that a resource-not-found response proves background support. Exact route/body
evidence stays encrypted under `protocol-inspection:<run>` in campaign configuration;
the report contains hashes/statuses only. Existing foreground durable journals reject
background generation; the provider's existing Responses implementation cannot simply
be enabled under those journals without compatible retrieval/creation accounting.

A stale local reasoning declaration can be corrected for new work through an explicit
`register-configuration --reasoning-capability-amendment` preview/apply. Supply the
funded `--previous-configuration-id`, exact comma-separated `--previous-reasoning-efforts`,
ordinary original `--expected-configuration`, authorization and inspected amendment
hash. The model reconstructs the previous complete host/metadata fingerprints by
changing only the exact override's effort list back. Prices, provider, endpoint,
physical limits, retry policy and every other option must match the funded capture.
The separate immutable amendment grants no funds: the original funding scope, grant,
ceiling, charges, receipts and uncertain holds remain unchanged. Ordinary model/route
amendments cannot use this exception. Old sessions keep their captured metadata.

## Exact recovery and permanent retention

Only active format-11 sessions can resume. Recovery uses the exact issued request,
schema, saved receipt and cumulative accounting; it never rebuilds a pending
request from newer context. A successful saved HTTP response may be parsed without
another dispatch. A reservation with no durable outcome stops.

An operator who has already identified a specific correction can set
`awaitScopedRevision` to true in the accepted plan source and use `--await-scoped-revision`.
The new owner validates and stores the imported checkpoint, then waits for the
ordinary revision command before its first planning dispatch. The candidate goes
through normal scoped and global review and needs its own approval.
After a staged import followed by one reviewed reconstruction, the planner can
submit the unchanged accepted plan for global review of every indexed obligation.
It verifies the baseline hash, current local review and unchanged content outside
the authorized paths. A newly selected block can yield if it has no accepted work
and its requirements already belong to the imported contribution. The automatic
submission runs once per owner, after ordinary completion validation.

An unexecuted qualification started with `--accepted-plan-source` can resume
after a host replacement at a settled revision. Use
`--settled-import --resume-scoped-revision <revision> --verify-scoped-baseline <plan-sha256>`
with the original run, workspace and transport profile. The observer snapshot
and encrypted owner must agree exactly. Every journaled attempt must have
verified usage and the last request must have a complete measured receipt.
A preparation estimate may share an ordinal with the measured request that
followed it. Resumption checks the estimate's exact identity against the
Server and campaign request, transport and receipt stores. It accepts a
local estimate only when all six records are absent and it has no result,
usage or duration.
The benchmark holds the Server owner lease while checking provenance, the
current plan, configuration and MCP builds. Recovery continues the same
session with its captured limits and cumulative usage.

For an interrupted first send, supply `--resume-undispatched-request <exact-request-id>`
with the scoped revision and baseline hash. The Server and campaign must agree
on the issued payload and captured policy. The campaign must have journaled
cancellation before any wire attempt, and the Server must still hold the
original reservation with a live deadline. The normal worker issues that same
request under its existing admission and retry policy.

Failures inside OIDC authentication resolution retain `provider_stage: authentication`
through the provider-neutral client adapter, runtime diagnostics and campaign failure
record. This optional field supplements the existing `stage` and failure kind; it
does not establish the number of physical generation attempts, erase prior attempts,
authorize replay or permanent retention, or release reservations. Use the retained
HTTP journal and existing exact recovery/authorization checks independently. Older
failures without this field remain unattributed; do not infer their stage retroactively.

`recover-receipt` validates exact run, revision, request identity, receipt and
interrupted elapsed time. Its inspection mode does not mutate; `--apply` publishes
only the validated active-format recovery. It cannot continue retired sessions.
`--replay-run` and the historical frozen-baseline execution adapter are removed.
Read-only archive inspection/reporting remains available without an old planner.

The `retain-uncertain-request` operator has separate inspection and explicit apply
modes under the campaign lease. It binds campaign, stopped/unexecuted tool-free
run, exact request, captured transport policy, failure, journal, accounting and
source hashes. It validates every attempt, rejects conflicting/stale evidence and
preserves originals. Apply requires the inspected evidence hash, operator identity
and actual delegated authorization. It permanently forbids request replay and run
continuation; it releases no reservations and invents no response or provider
termination. Administrative retention delegation does not authorize active-effect
cancellation or execution. The existing unstarted-request mode also permits a zero-attempt call-admission stop only when the captured physical-call limit, exact mandatory-review headroom and unchanged session accounting independently prove that another reservation cannot fit. No receipt is created and every earlier failed-attempt reservation remains intact. Advisory mode must match the session, policy and journal.

The `interrupted-process` mode also inspects tool-free Amazon/Review PR planning
that remains `generating` after its process disappeared without a durable outcome.
Its exact live manifest, frozen configuration, source, run and pending request must
match. As with interrupted corpus planning, any response, usage, failure record or
execution evidence rejects this mode. Inspection creates no failure or terminal
result; application retains the complete reservation and forbids continuation.
`--schema-portability inspect-retention-authorizations` reads prior exact closure
authorizations and configuration-record names through the public encrypted store.
Historical authorizations are evidence to assess, never an automatic new grant.

For a failed Server execution, `--retention-kind finalized-server-sdk-request`
verifies the saved workflow, submitted inputs and finalized execution under the
planning and execution leases. Each MCP invocation must match a unique recorded
event, including its arguments and actual result. The failed Copilot turn must
report zero tool executions and modified files. Its one unreceived foreground
structured-text request must match the captured wire bytes, endpoint, dispatch
interval and full reservation. An authorized closure preserves every source
record and the full chargeable hold. It permanently closes the original run,
planning session, execution and request to continuation.
For versioned endpoints, supply the original nonsecret `--sdk-api-version` to
preview and apply. The journal strips query parameters. The verifier restores
the version and checks both the full endpoint and the exact POST body against
their recorded digests.

Captured-policy retention also admits a fully received terminal HTTP 400 request
rejection when the retained error-only body and normalized `InvalidRequest`,
nonretryable, non-exhausted failure agree. Every earlier attempt must be an eligible
recorded transient error. Success, usage, conflicting status or uncertain prior
attempts reject inspection. This administrative closure never retries the request
or releases its conservative reservation.

A single nonretryable HTTP 401 can use the same retention path when the
captured status, complete error-only response and normalized authentication
failure agree. The stopped planning request must have no model receipt or
usage. The operator retains its entire financial reservation and permanently
closes that request before a fresh run.

```sh
dotnet run --project tests/GnOuGo.Agent.Planning.Benchmark -- \
  --schema-portability retain-uncertain-request --workspace <workspace> \
  --campaign <campaign> --run-collection <collection> --run-key <exact-key> \
  --request-id <exact-request> --retention-kind <inspected-kind>
```

Use the same arguments with `--apply --expected-evidence-hash <hash>` and the exact
`--operator` / `--authorization` only after inspecting the concrete operation.
Existing permanent closures and raw historical financial records remain enforceable
without parsing their obsolete planning-session formats.

## Live commands and execution authority

Collections uses the corpus runner with `--keyvault-provider`, `--model`,
`--campaign`, `--cohort`, `--case collections`, and `--phase fixture` for a fresh
live diagnostic. Amazon and Review PR use `--schema-portability` diagnostics with
`--case amazon` or `--case code`, exact `--run` and `--cohort` identities.
`--phase-policy <file>` supplies the full Core phase policy before creation.
Unknown/changed captured settings conflict; there is no review-disable switch.

Planning and execution are separate. Review the concrete artifact using the frozen
benchmark-only authorization manifest and artifact-bound receipt. Record
`delegated_test_reviewed`, never `human_reviewed`. Runtime confirmations bind the
approved artifact and exact invocation and permit individual Allow once only.
When parallel SDK requests advance the journal during a one-time permission
answer, the host rereads the newer revision and checks the same dialog, parent,
payload and authority before submitting that answer again. Cancellation or a
conflict on the same revision ends the attempt.
Compilation and Judges cannot grant effect permission. Missing details, ambiguous
correlation, duplicate execution or broader grants stop execution.

Authorized effects remain Amazon search/product reads and isolated XLSX output;
pinned disposable cloning, local commands/reports/cleanup; and local synthetic
scenarios. Purchases, account changes, cookie-consent actions, remote publication,
permission expansion and uncertain replay remain excluded. Do not enable extra
runtime inference to make an otherwise invalid artifact execute.

## Evidence and validation

Business and implementation selection include a deterministic `overallProgress`
index of original results/constraints, accepted contributions, remaining obligations,
required result connections and missing public bindings. It reuses the ordinary
coverage, reachability and completion checks without another model call. Keep
accepted construction, structural connection, reviewed business fulfillment and
observed execution distinct. The view adds no effect or repair authority.
Progress declaration/page links remain offered evidence choices at both stages.
Reading an off-page declaration does not make it a binding choice on the current page.

Assess functional decomposition through each block's original obligations, objective,
expected results and preserved success criteria. Count technical fragments and
implementation cursors separately from business selections. Generic paired fixtures
vary capability granularity, server packaging and fragment size, execute the compiled
workflow and compare independent observable outcomes. They deliberately allow different
wording; their chosen single-outcome fixture imposes no universal block count. These
synthetic checks are technical evidence, not paid qualification. Keep ordinary limits
strict and capture advisory diagnostic policy before a fresh diagnostic session.

Record generation/artifact/runtime outcomes separately, per-phase logical requests,
physical attempts, provider input/output/reasoning tokens, complete-request bytes,
reconciled components, empty/whitespace-heavy responses, corrections, supported
redundancy findings, resolved/persistent defects, latency, exact known costs and
retained unknown reservations. Calls per satisfied business obligation is undefined
when none succeeds. Interrupted runs never establish savings.

Live Amazon/Review PR results and inspection reports include `execution_model_usage`,
including the execution budget's retained advisory `warnings`. Qualification reports
read the tenant-owned execution journal so an interrupted result capture does not
hide those warnings. Corpus variants retain their available `model_usage`; a null
snapshot means no runtime budget snapshot was configured, not a measured zero.
Collections keeps its existing local execution without runtime inference.

After matching the form submission to its saved workflow, the Server observer polls the
tenant-owned lifecycle record while the run is active. A waiting, terminal or reconciliation
phase triggers a full journal read. Stores without a lifecycle record use the full journal.
If SQLite contention exhausts KeyVault’s internal retries, the observer waits one second and
repeats the same authenticated read. Cancellation stops the wait. Workflow commands, human
answers and provider calls follow their own existing execution paths. The headless execution
form uses the browser's reduced-motion preference while it waits for the response and downloads.

The Server live harness reports a measured provider output cutoff as an
unqualified budget warning when the last admitted call used its entire issued
allocation in the diagnosed phase. The Server retains the incomplete receipt,
and execution stops. Other required errors still fail the test.

Preserve bulky historical evidence unchanged. Append concise source-bound results
and list removed mechanisms and internal-format ruptures. Keep PR #120 Draft
until live qualification passes; report efficiency separately.

Run affected warning-as-error suites, then final-source solution tests, independent
package builds, Native AOT and published encrypted-storage checks. Reuse applicable
validation observers and attribute each result to its actual source. Financial or
provider stops leave precise incomplete criteria and a rechecked remaining balance.

### Preparation simplification diagnostics

The combined intent experiment retains the full short original, extracts exact
acceptance clauses and typed public interfaces in one call, and measures complete
requests before paging genuinely large sources. It does not change MCP eligibility,
output allocations, business oracles or historical token-only captures. Fresh comprehensive diagnostic
policy is separately captured as described above.
Report initial preparation calls/time and the first independently correct constructed
business producer separately from final artifact and actual runtime acceptance.
Retain a suspended consumer's exact rejection explanation in subsequent discovery,
not just its typed prerequisite. This is model-authored navigation with its original
evidence link, not permission or a host-established business finding.
Source comparisons retain identical profiles; output-allocation trials use separate
frozen identities. A received reasoning-only exhaustion is not a transport incident.
Record provenance corrections separately from business repairs. A technically valid
producer reference may still target the wrong directory, report or cleanup lifetime;
artifact binding choices do not establish business acceptance.
When assessing a local cleanup finding, retain the actual open ancestors and current
completion claims. Report missing context separately from a confirmed defect; final
cleanup obligations remain blocking until validated and reviewed.
Distinguish a rejected plain resumption binding from a still-unverified nested member
or an incompatible proposed result interface. Report received type failures without
silently widening navigation types or charging evidence retrieval as a repair.
The six-run business qualification remains two consecutive intervention-free successes
per scenario on the same production source/profile, including both Collections variants.

## Explicit model configuration amendments

`register-configuration --capture-current-settings --github-credential-amendment`
verifies a rotation of the configured GitHub HTTP MCP API key. Supply the funded
`--previous-configuration-id`, the original `--expected-configuration` hash, an
authorization reference and the explicit KeyVault versions through
`--previous-credential-version` and `--current-credential-version`. The trusted
KeyVault service audits both reads. The verifier substitutes the historical key
into a detached in-memory copy and checks the full funded host fingerprint,
campaign configuration and declared metadata. The preview returns only the
record identity, version numbers, field name, registered configuration identity
and fingerprints. A matching preview can be applied with `--apply` and the exact
`--expected-amendment`. The funded chain validates the new link on every admission.

For an authorized rotation of both credentials, also supply
`--previous-git-token-version` and `--current-git-token-version` for the bundled
Git MCP. The verifier checks both current values against the loaded fields and
restores both historical values on the same detached copy. Exact reconstruction
binds both record identities, field names and version pairs to one immutable
amendment. Omit the Git version arguments for an API-key-only proof.

New live launches identify both `--model <exact-snapshot>` and
`--campaign-configuration <registered-id>`. The existing campaign remains the
financial owner. Original configuration, spending, reservations, retry policy,
closures and historical cohorts remain unchanged. A new immutable amendment may
capture the saved model and its exact deployment URL; provider, request policy
and other campaign settings cannot change through that operation.

An operator explicitly authorizing the currently configured provider/model/request
settings may instead use `register-configuration --capture-current-settings`.
This extends the same immutable amendment mechanism to provider, request policy and
reasoning. It cannot alter campaign money, call/output limits or the original pin.
Preview and apply still bind the exact source, configuration, metadata and authorization;
the original retry-policy check remains effective. Compare a retained amendment with
`inspect-deployment --campaign-configuration <id>`: endpoint changes are represented
by hashes, and missing historical host options remain explicitly unavailable.

`--schema-portability server-live-probe --run <fresh-id> --model <configured-model>
 --campaign-configuration <new-id> --workspace <workspace> --campaign <existing-campaign>
 --retained-external-reservations-eur <verified-amount>`
starts the actual Agent.Server on a Kestrel-owned loopback port. Its one-use operator
bootstrap and antiforgery protect a small, tool-free, structured-output probe using
the configured foreground planning protocol and medium reasoning. It verifies the
Server and campaign provider/model/endpoint/request policy match before inference.
The existing campaign lease, encrypted HTTP journal and conservative global EUR
admission remain authoritative, including every historical reservation. The probe
uses one physical attempt and a 1,024-token output allocation, never model maximum;
its usage and outcome are captured through the shared LLM inspector and OTel.
No bootstrap link, credential or raw provider error is printed. A used run identity
cannot be invoked again. Failed probes are not evidence of successful planning,
approval, execution or an independent oracle.

`server-live-plan` uses the same protected host for the local, collections, Amazon,
code review and DeckCraft cases. Each case uses fresh identities
with Server-owned session journals and the existing campaign
journal attached as mandatory global financial admission to the same HTTP context.
It preserves configured phase allocations, diagnostic warnings and captured retry
policy. It never starts another retry loop or dispatches around a failed journal.
The read-only `scripts/observe-live-planning.mjs` receives its one-use bootstrap on
stdin and records the shared inspector, live phases and final state. Planning
success means ready for separate artifact review, not execution/oracle success.
This command requires `--retained-external-reservations-eur <verified-amount>`:
conservatively include retained application reservations not already represented
by campaign HTTP attempts. The captured amount reduces every physical attempt's
available financial headroom; it never raises the campaign ceiling or releases an
old reservation. Report it separately from campaign charges to avoid double counting.
An explicitly cancelled, unexecuted Server generation with missing outcome may use
`retain-uncertain-request --retention-kind cancelled-planning-request` in the same
existing retention flow. Preview/apply binds its exact run key, session, captured
deployment/configuration, request, transport, cancellation failure and unchanged
reservation. Received bodies/usage, execution markers and substitutions are rejected.
Retaining the incident permits independent fresh work and forbids old continuation
or replay. It never creates a receipt or releases money. A campaign reservation
already covering that exact Server attempt is counted once; do not add it again to
`--retained-external-reservations-eur`.
For new funded diagnostic captures, a cancellation before response headers can
retain the same attempt across both journals when the complete wire records match.
The audit verifies the unchanged Server budget and campaign journal. If the Server
reservation is larger, it adds only the uncovered amount to external exposure.
An unresolved diagnostic application hold without exact retained evidence blocks
fresh admission until reconciled.
The existing exhausted-retry operation also accepts an exact diagnostic Server
timeout during an incomplete native stream when both owned HTTP journals and the
terminal dispatch evidence match. It retains the partial bytes and the larger
reservation, and forbids replay of that owner and request.
Interrupted Server generation also uses `interrupted-process` in that same
preview/apply flow. Inspection holds the session's existing owner lease, reads the
authoritative encrypted revision and both receipt/HTTP journals, and binds the
captured deployment, cancellation failure and exact application hold. A missing
transport record or empty campaign attempt list leaves dispatch **unknown**. It
cannot prove non-dispatch, release money or authorize replay. Received evidence,
active ownership, execution markers and mismatched records reject retention.
A single interrupted attempt cancelled while waiting for response headers can
use the same retention operation when the complete Server and campaign wire
journals match, neither has a recoverable result and the exact HTTP reservation
covers the whole application hold. Later audits verify the journal hash and amount.
Persisted bounded application holds outside HTTP accounting are enforced at every
new physical admission; the supplied external-reservation total cannot omit them.
Experimental forecasts accept those attributable holds only when the complete
supplied amount matches their unchanged encrypted evidence. Other unknown external
history retains its existing refusal. Independent work uses the same campaign and
ceiling; the old run remains permanently inconclusive and cannot continue.
Fresh Server bridge captures copy the exact threshold authority fields. An older
bridge's redundant token-advisory flag is equivalent only when both records retain
the identical broader diagnostic grant; Strict or token-only sessions gain no grant.
Historical records remain unchanged. Server elapsed captures are validated against
their retained session budget and explicit origin, never current host defaults.
A terminal, tool-free generation with a received transient error and an unfunded
next retry may use the existing `exhausted-planning-retries` retention flow. It
requires the exact error-only attempts and a current funding proof using the
unchanged ceiling, retained accounting, captured attempt/review prices and external
reservations. The proof is labelled `unfunded_retry_at_inspection`; missing historical
exception details remain unavailable. No receipt is manufactured and no reservation
is released. Future financial refusals retain structured scope, origin, allowance,
required exposure and logical/attempt dispatch status in existing journals. The
Server bridge maps those fields into the existing budget-failure DTO and timeline.
Financial comparisons use exact decimal units; aggregate estimates round upward
when decimal capacity requires it. This changes no individual historical charge,
reservation or tariff and cannot create extra headroom.
Server elapsed targets come from its captured session budget, without adding a
benchmark-only option to the original Server request or inheriting current defaults.

After a received reasoning-only output exhaustion, an explicitly selected
`--server-phase-policy Profiles/server-diagnostic-reasoning.json` starts fresh
captures with 16,384 navigation/draft and 8,192 review output tokens. It changes no
application default or historical allocation and is never selected automatically.
The separately selected `Profiles/server-diagnostic-navigation32k.json` retains
16K drafting and requests 32K navigation. After a received 16K reasoning-only draft,
`Profiles/server-diagnostic-complex32k.json` is an explicit fresh-session trial with
32K navigation/drafting and 8K review. Neither profile changes the provider/model,
uses the model maximum, increases funding, or resumes the exhausted request.
Its content hash is retained before session creation. `server-live-inspect --run <id>`
reopens the actual host with background processing disabled and exports the existing
protected inspection reader's redacted evidence; it maps no inference endpoint.

The explicit fresh-session transport profile
[`server-proxy-600s-confirmed.json`](Profiles/server-proxy-600s-confirmed.json)
uses the standard ten-minute planning attempt deadline for diagnostics with a
confirmed local deadline during streaming. It preserves the same confirmed
retry policy and prohibits retry of uncertain attempts. The original owner
keeps its captured transport and receipts.

For the real-provider native `local` case, `--await-delegated-review` waits after
global review for `authorization.json` and `review.json` in that run's private artifact
directory. Use the existing delegated review schema: exact source, session, revision,
artifact, original requirement hashes and task hashes. The harness validates and
retains this authority through `DelegatedTestReviewAuthority`, approves through the
ordinary planner transition and executes the unchanged compiled YAML with no MCP or
LLM client. An independent numeric-output oracle requires exactly `result: 42`;
execution has a separate 30-second cancellation bound. Review is labelled
`delegated_test_reviewed`, never human review. No raw response or plan edit can grant
this authority, and an execution-start marker is durable before running.
Before either review file exists, an ordinary authorized scoped revision returns
the fresh planning harness to its existing session monitor and coordinator. It
records the earlier review revision/hash and waits for the revised artifact's new
business review and artifact-bound authorization. It never edits the plan or
retargets a receipt. Partial or complete stale review files still fail; cancellation
and host shutdown cannot grant execution. Retained execution remains metadata-only
and cannot resume generation or replay a stopped/executed session.

With `--await-planning-clarification`, a fresh `server-live-plan --await-delegated-review`
keeps its Server and observer running when the planner has questions. The run
prints the session, revision and number of pending questions. An operator
can answer through the ordinary planning page or its revision-checked command.
Add `--await-scoped-revision` to an interactive run to keep the host available
after a stopped business review. Each eligible finding has a fifteen-minute
operator window under the planner's captured correction policy. Strict sessions
and sessions with bounded diagnostic repairs require remaining repair capacity.
Sessions with advisory repairs can open the window after reaching the correction
target. The host reports the recorded attempts and target. At expiry the host
finishes any submitted command and checks the revision before closing it.
An operator can submit the normal `revise` command for exact editable paths
with the accepted requirements preserved. The wait consumes no model call.
A planning answer records intent. An explicit scoped revision records the
editable bindings and retains the session's existing accounting.
The monitor resumes the same session after the operator answers. Execution
still requires a separate review of the resulting artifact.

Fresh Amazon requests explicitly require the same header row already checked by
the independent workbook oracle: `Nom`, `Description`, `Prix`, followed by every
product row in order. `document_write` treats headers as ordinary supplied rows;
it does not invent them. This states an existing format criterion before generation
without changing the oracle or navigation grants.

The execution observer waits for the selected saved agent's input schema. It
uses the message composer for one prompt string and the structured form for
named fields. Both paths capture the chat correlation ID and verify the
Server journal against the saved workflow and the submitted values.

`server-live-execute --run <id>` can continue only the identical review-ready,
unexecuted Server artifact after correcting a rejected review document. It starts
with background processing disabled and maps no inference endpoint. An existing
execution-start marker always rejects continuation. Generation and execution harness
sources are recorded separately; a harness correction does not become a claim of
uninterrupted qualification on the original source.

Live artifact approval uses metadata-only access to the actual frozen MCPs when
revalidating selected contracts. An empty validation engine cannot establish that
these capabilities still exist. Execution continues to require original Release
binary hashes and source stamps. Later harness fixes use the original source root
and record their own source and assembly. Retained execution rejects an existing
execution marker, retention or cancellation.

By default retained execution requires the original production source.
`server-live-execute --recheck-retained-approval --expected-revision <revision> --artifact-hash <hash>`
also accepts a change confined to `PlanningArtifactApproval.cs`. It rechecks the
recorded checkpoint history, recompiles the exact reviewed graph and YAML, and
records the new verifier assembly before normal Server approval and form execution.
Supply the current audited application holds with `--retained-external-reservations-eur`.

A saved agent whose previous form failed after Browser reads and verified cleanup can receive
a new form submission after a tool correction. A failed read requires the same arguments
and terminal MCP error in both the workflow journal and the observer. Use
A finalized DeckCraft form that saved and reopened only its local draft can use `--after-finalized-local-draft <workflow-run-id> --draft-sha256 <verified-sha256>`. Revalidation compares the encrypted run, each DeckCraft receipt and the interrupted first review. Execution archives the original draft under its previous form, records the disposition of the unsent inference request, checks campaign admission and submits a fresh form with the exact reusable approval. The execution host reads the historical HTTP accounting before the first bounded business decision. Physical admission still checks current records and campaign limits.

Use `server-live-revalidate --after-unsubmitted-form <approved-artifact-sha256>` to verify an original browser failure before submission. The campaign lease, captured observer stage, absence of caller files, tenant workflow journals, provider journals, exact saved agent, reusable approval, tool builds and original workspace must agree. The corresponding `server-live-execute` command records a separate write-once form attempt while retaining the first execution-start marker.

`server-live-revalidate --after-finalized-read <form-run-id> --tool-build-source <sha>`
with the original `--run`, the latest finalized form ID and current audited holds to verify
the predecessor without inference. Later submissions must follow the recorded chain for the same agent and artifact.
Use the same options with `server-live-execute` for a fresh submission. The host compares
the journal, the registered agent, the reusable approval, the selected tool contracts
and the empty run workspace. The new attempt uses its own provider request namespace,
form receipts and campaign record. The planning and previous execution records remain available.

A fresh hard-capped planning request checks its first physical cost reservation during preflight. A refusal leaves the campaign free to admit another workflow. Every actual HTTP attempt still checks its reservation. For an earlier stopped Server session, `retain-uncertain-request --retention-kind unstarted-server-planning-cost` can preview an exact zero-attempt record where the settled session cost plus the first reservation exceeds its original limit. The preview checks the timestamps, original session, transport, independent Server hold and absence of a response. Permanent application requires an evidence hash and operator authorization for that run. Closure preserves the full Server reservation.

For a Server run whose first physical attempt was refused after preparing its
campaign envelope, `resolve-unsent-server-request` accepts the existing
`--workspace` and `--campaign`, plus `--run`, `--request-id`,
`--expected-revision` and `--expected-evidence`. Use the evidence hash from
the read-only `admission-refused-after-campaign-preparation` preview. The
command holds the campaign lease, rechecks both journals and uses the
authenticated Server planning command. It preserves the stopped plan and
checkpoints for scoped resumption. Run `financial-audit` again before any paid
work. The original ceiling, external reservations and execution reserve still
apply.

For an interrupted Amazon form with a running journal, use
`server-live-revalidate --run <original-run> --resume-execution <execution-id> --expected-revision <revision>`
to check the saved artifact, captured MCP builds, budget admission and recorded reads.
Use the same options with `server-live-execute` to call the ordinary Server resume command
on that journal. Supply the original campaign and its current application reservations.
A checkpoint can contain completed model calls and observed browser reads. Each external
action must have its completion receipt. The Server acquires the execution lease, checks the
revision again and restores the recorded outputs. The original form identity, inputs,
event history, inference accounting key and browser navigation policy carry forward.
The final check still uses the original caller response.

If a finalized form's first inference was refused before dispatch by the Server's total-token
limit, supply `--execution-total-tokens <allowance>` on the next saved form. The host checks the
previous journal's required reservation, confirms that no physical inference journal exists for
that execution, and applies the new limit through the normal Server execution configuration.
The campaign still reserves each physical attempt against the cumulative monetary ceiling.

`server-live-plan --await-scoped-revision --resume-scoped-revision <revision>`
reopens the original stopped Server session for an operator's scoped revision.
Supply the original run and planning profile and the current audited application
holds. Amazon, Code and DeckCraft use the same path. The host verifies the entire stored session, production source, tool builds,
scenario inputs, revision and cancellation state. It also verifies that execution
has never started. A repeated strategy can open the revision window when its
journal identifies the invalidated tasks that still need to be rebuilt. The
normal revision command selects the editable paths. Accepted work, request
receipts, session ceilings and cumulative usage carry forward.
Resuming a captured diagnostic envelope recalculates the host allowance from
the current campaign ceiling, audited exposure and protected execution reserve.
The resumption receipt records that allowance alongside the original Server
session limit. Each physical attempt still needs admission under both scopes.

Use `--verify-scoped-baseline <plan-sha256>` when moving an exact stopped
revision to a planner with changes confined to business projection, cached
operation selection, contract shape checks and the scoped revision modules. It recompiles the accepted
TaskPlan with its original scopes and policy, resolves the captured catalog
against the frozen tool builds, and records the reviewed hash and source in
the scoped resumption. DeckCraft also verifies the existing staged illustration.
The normal scoped revision command still selects the paths to edit and the
revised artifact goes through its usual validation, business review and approval.
When the reviewed change to business prompt packing affects model-call preparation
and evidence addressing, the resumption check matches both files to their exact
Git tree entries before and after that change.

A stopped, unapproved construction may submit concrete `reconstructedTasks` in
the normal `revise` command with `preserveRequirements: true`, the current
revision and artifact hash. Each replacement keeps one existing task ID and its
original slot. Replacements can rebuild nested bodies within those slots. The
command checks the complete candidate with the retained catalog and open scopes
before saving it for ordinary business review. Failed review keeps the accepted
plan and prior checkpoints available for a changed proposal. Successful review
records the replacement paths and invalidates affected dependencies. Execution
still requires the ordinary final review and artifact-bound approval.

When a rollback removed the operator's target, `--verify-restored-slot <path>`
checks the recorded before and after hashes and the original placements with the
current planner before reopening the session. This migration permits changes in
the scoped revision command, validation and rollback modules. The MCP builds and
other production sources remain pinned. The operator must submit the actual
revision through the normal Server command.

`server-live-revalidate --run <id> --expected-revision <revision> --artifact-hash <hash>`
can recover only a completed, unapproved artifact stopped solely on catalog
validation, with no pending call/question and exact equality to its retained final
review in plan, graph, requirements, catalog, captures, construction and accounting.
It acquires the session lease, checks cancellation and verifies the original MCP
bytes and actual contracts. Existing coordinator commands restart with the identical
captured generation values and deterministically recompile; there is no model client.
The result must reproduce the exact original artifact hash with unchanged calls and
usage. Both the failed and original review snapshots remain in recovery evidence.
No approval or execution occurs; a new artifact-bound review receipt for the restored
revision is still required, while the earlier immutable receipt remains retained.

Server runs also reuse the unchanged Collections inputs/oracle in two real native
executions, and the existing Amazon/Review PR MCP configuration, observation hooks,
SDK inference proxy, encrypted execution store and independent business oracles.
Review PR uses the existing pinned checkout and local-report prompt. Release MCP
binary hashes/source stamps are frozen before generation and checked before effects.
The optional signed `workspaceRelativePath` binds a Server-generated session identity
to its separately named isolated run directory; absence preserves historical
authorization serialization/hashes. It must stay under this campaign's workspace.
External artifact gates and individual invocation permissions still require the
existing bounded interactive answers: run execution with a real TTY and respond only
after inspecting the exact operation and destination. No permission is pregranted.
`server-live-plan --await-delegated-review` and `server-live-execute` exchange the
existing non-authorizing interaction challenge before opening the campaign store,
creating a run, or admitting paid work. A closed stdin fails this preflight. Use a
real TTY throughout execution; a successful initial echo does not guarantee later
channel availability. Planning-only, inspection and provider probes do not require
an execution interaction channel. Losing that channel during an external invocation
still requires reconciliation; preflight never authorizes replay or cleanup.
Delegated operation answers accept the existing choice `response` envelope and
the named `answer` form field, as consumed by the MCP bridge. Only `Allow once`
or `Refuse` is allowed. If both fields are present they must agree; neither a
reusable grant nor conflicting aliases can pass delegation. Artifact confirmation
retains its explicit Boolean contract. Issued requests and historical dialogs
are never rewritten to apply this validation correction.
`server-live-mcp-readiness --mcp-server <exact-configured-name> --run <fresh-id>`
uses the actual Server runtime factory to list tool metadata with background planning
disabled. It records the configured launch, existence check and redacted exception/
stderr through the existing encrypted campaign records, with zero inference calls.
The benchmark executable imports the same bundled MCP staging target as Server
integration fixtures, so its configured `tools/...` apphosts resolve at the actual
entrypoint. Tool readiness must pass before retrying paid planning after a launch
failure; a missing source never becomes evidence of absent business capabilities.

Use `--schema-portability inspect-configuration` to obtain the previous pin hash
and `inspect-deployment --model <exact-snapshot>` for redacted readiness. Then
preview `register-configuration --model <exact-snapshot>
--expected-configuration <previous-pin-hash> --authorization <explicit-reference>`.
Apply the exact preview with `--apply --expected-amendment <preview-id>`.
Registration runs under the campaign lease, is idempotent, checks model limits,
structured-output/reasoning capabilities and pricing, and creates no inference
request or financial allocation. A changed preview or reused conflicting
authorization is rejected before writing. No saved deployment setting is changed.

The selected amendment binds fresh cohort manifests, corpus runs and physical
session policies. A different amendment cannot continue a retained run. Model
changes start new profiles and all qualification streaks; old-model results are
not comparable measurements of code improvements alone.

Before generation and execution, the live launcher verifies benchmark, Planning
and Core source stamps and exchanges a fresh `interaction_preflight` JSON challenge
through its actual input channel. Missing input, EOF or a stale answer fails before
generation. This challenge grants no artifact approval or invocation permission.
Amazon/Review PR also inspect the exact managed MCP binary metadata without
starting the servers and freeze binary SHA256/source evidence in their manifests.
Run the actual command or physical launcher with `tty=true`; do not launch it from
a script whose source consumes stdin. Execution repeats preflight and retains
exact artifact-bound delegated review and each individual invocation confirmation.

Before opening a planning session, the Server qualification signs in a headless browser, checks both frontend assets and waits for an interactive planning page. The four-minute host deadline includes browser startup and shutdown. The observer must exit successfully. An opening campaign report can already exist when readiness fails. Keep that report, check dispatch accounting and use an unused identity for a fresh attempt.

`server-live-mcp-readiness --snapshot-pagination` verifies the configured source through the actual Server runtime, publishes an immutable catalog snapshot in the existing journal and recreates its reader every four pages. It checks exact coverage with zero LLM inference. Use a fresh run identity; ordinary live funding and replay preflight remain mandatory before any later paid planning.

Metadata-readiness and retained-inspection hosts reject planning mutation HTTP endpoints. Their authenticated bootstrap does not authorize inference. The existing campaign retention guard remains registered in every harness mode; snapshot readiness verifies the mutation rejection before reading real metadata.

`--schema-portability server-live-funding --tenant <owner> --session <operator-session>`
reads an independently started Server session through the owning EF index and public
encrypted request/receipt/HTTP APIs, without starting the host or constructing an
inference client. It compares measured usage with captured tariffs and reports missing
pricing conditions and unresolved dispatches separately. It never reprices journals,
settles reservations or grants admission. The campaign ceiling and ledger remain
unchanged; incomplete external pricing means global available funding is unavailable.
In particular, reported cache writes with no captured cache-write tariff cannot be
treated as free or covered by an invented rate. Use the ordinary live admission only
after complete external cost, FX and retained-reservation evidence is established.


### Startup and configuration diagnosis

`inspect-deployment --model <exact-deployment> --campaign-configuration <id>`
uses the same read-only checks as selection: record existence, exact material
hash, configuration equality, host fingerprint and authorization binding. Missing
historical values remain unavailable. Safe leaf differences distinguish missing
billing-policy fields from today's `standard`, `false` and `30m` defaults;
endpoint and unknown values are hashed. The fingerprint algorithm is unchanged.
The campaign loader applies appsettings, the explicit provider/model pin, KeyVault
provider configuration and persisted metadata overrides; it does not read environment
configuration or the persisted user model default. The actual Server resolves its
own configuration providers and logs its final model source. Neither path changes
an existing session capture. Use an immutable preview/apply amendment only for a
legitimate demonstrated change, never to bypass material or authorization failure.

New live probe/plan runs require staged Playwright and built Server frontend assets.
Before creating a session, the existing observer authenticates through the one-use
bootstrap, checks JavaScript/CSS delivery, registered helpers and an interactive
circuit. Readiness failure records no model dispatch and requires rebuilding assets.
The manifest records the actual working directory, safe launch arguments, source
revision and loaded entry/Server assembly hashes. The probe reports physical HTTP
attempts and durable receipt evidence separately from logical calls/reservations.
Financial refusal before dispatch is not a provider HTTP error. Unknown outcomes
remain unknown; no absent receipt alone proves whether dispatch began.

Complete campaign funding/replay admission still gates live work. Qualification of
Amazon means generation through mandatory final review, without approval/execution.
A successful browser startup or preflight is not real-provider qualification.

An old zero-attempt financial refusal can use the existing
`unstarted-planning-request` permanent-retention resolution. Eligibility binds the
exact request, terminal run, captured transport, empty attempt journal, refusal
scope/currency/ceiling, denied first attempt and captured review/external reserves.
Conflicting attempts, outcomes, ownership or refusal fields reject retention. The
operator preview/apply writes only the immutable closure; old evidence, application
reservations and campaign exposure remain unchanged. The old run cannot resume or
replay. A fresh independent run must still pass complete financial admission.

Fresh Server planning in experimental forecast mode verifies the supplied external
reservation total before creating session state. If an earlier Server stopped
after reserving locally and before the campaign received the request,
`admission-refused-before-campaign-envelope` can retain the full local hold.
Inspection matches the stopped revision, pending request and structured financial
diagnosis with `dispatchStatus: not_started` in both the run and the Server.
It requires the original reservation and configuration, an empty transport and
absent campaign envelope and receipts. Applying that receipt prevents replay.

If the campaign prepared its HTTP journal before refusing the first attempt to
protect execution funds, use `admission-refused-after-campaign-preparation`.
This requires the stopped Server diagnosis, the original authorized ceiling and
matching exposure, the unchanged empty HTTP journal, and a request-bound
preflight refusal. The logical campaign request and both receipts must be absent.
The existing preview and apply operation retains the whole Server hold, preserves
the zero-attempt campaign record, and closes replay and continuation. A supplement
does not change the ceiling used to verify the historical refusal.

For a funded fresh run, the Server's local planning allowance is the remaining
campaign ceiling after measured usage, outstanding HTTP reservations and
separate application holds. The allowance rounds down to a representable
decimal. If the balance is exhausted, the live runner emits a warning and a
`budget_blocked` result before creating a session. Each actual HTTP attempt
still checks the cumulative spending ceiling.


### Financial audit and forecast experiment

`--schema-portability financial-audit --workspace <workspace> --campaign <id>` is
a read-only projection of the existing campaign ledger. It reports the persisted
ceiling authorization chain, per-session measured input and output tokens, tariff estimates, unresolved
reservations, empty-attempt records and potential overlap with legacy attempt IDs.
It does not construct a provider or settle/release a reservation. The extra projection
is opt-in so historical accounting values and evidence hashes remain unchanged.

An open campaign verifies its owned receipt and HTTP journal inventory on every
admission. It reuses an authenticated read only while the storage publication
identity and timestamps still match, or while the verified paged content version
and timestamps match. Stores without either witness require an exact read. Inline
receipts stay inline. Deletion, replacement and updates invalidate reuse without
changing the underlying accounting or replay checks.

`server-live-probe` / `server-live-plan` accept
`--financial-forecast-mode experimental_warning` for fresh captures. The existing
Limited ceiling remains mandatory for the current request and retained liabilities;
only future review forecasts can warn. Scalar external provisional holds are not
verified pricing evidence. Experimental dispatch fails with
`external_financial_history_incomplete` while they remain unverified. Do not pass
zero, drop a hold, change deployment, or raise a ceiling to get a live pass. Capture
an exact fresh refusal when complete funding cannot be established.

An independent `server-live-probe --probe-source-request <exact-owned-request>
--probe-discovery-response-fields` changes only prompt presentation: it derives
a compact list of schema-required object fields, including nested action objects,
without copying value directories or the recursive grammar. It retains the full
strict response schema, original context and captured deployment. The probe
reports whether the guide is active and its added UTF-8 bytes, applies no candidate
and executes no business tool. This opt-in comparison alone does not establish
workflow success, an upstream cause or a causal convergence improvement.

Fresh production discovery requests now use this compact required-field guide
instead of copying the complete response grammar into the prompt. The full strict
schema, nested constraints and original context remain authoritative and intact.
The guide is included before complete-request measurement and identity binding;
historical issued requests recover their exact original bytes without a new guide.
Normal financial and physical admission remain mandatory. This visibility no
longer silently disappears when an optional full-grammar copy exceeds an input hint.
For an ordinary Strict host, omit only this optional guide if it alone would cross
the captured complete-request maximum; never evict original context to fit it.
Diagnostic optimization warnings keep the compact guide active while physical
model limits and financial admission remain hard.

### Bounded qualification runs

Fresh Server plans accept `--server-repair-limit N` (0–10). This captures hard session and per-draft repair limits and stops repeated strategies while retaining the configured transport and diagnostic token policies.

`--schema-portability first-product-extraction` takes a fresh run identity, the exact `--amazon-query` and a JSON array of Browser observations on standard input. It verifies one ordered product with the first-products oracle, requests exact fields, writes a two-row workbook through Document MCP and reopens it against the observed records. `first-ten-product-extraction` checks the same chain for ten ordered business visits. Each visit has a separate metered extraction and every row must match its own page on readback. `--schema-portability review-local-report` reads the configured PR diff, requests a code review and matches observations to added lines on the captured head. It issues only GitHub GETs. These commands use the existing finite campaign and physical request journal and require the workspace, campaign, model and funded configuration. Their results are separate from approval and execution of a generated Server plan.

### Explicit independent spending allocation

An operator may explicitly authorize **additional, independent new spending**.
That is different from discovering that old liabilities were paid or resetting
their ledger. Only with that explicit authorization, initialize a fresh campaign:

```sh
dotnet <benchmark.dll> --schema-portability authorize-fresh-allocation \
  --workspace <workspace> --campaign <new-empty-campaign> \
  --previous-campaign <retained-campaign> --amount-eur 400 \
  --authorization <one-use-authorization-reference> --model <exact-deployment>
```

The existing encrypted records retain the authorization, predecessor accounting,
current immutable deployment registration and a pending/active publication marker.
The operation requires both campaign and authorization-reference leases. A grant
cannot fund two campaigns; retrying it never clears subsequent usage. An occupied
campaign cannot be reset. Admission verifies publication and configuration binding
before each new logical request and HTTP attempt; received evidence and exact
receipt recovery remain writable/readable after authority failure.

On a new machine where the named predecessor's encrypted configuration was
lost, an operator who explicitly authorizes a separate finite allowance can add
`--previous-campaign-unavailable` to this command. The grant binds that
declaration to its one-use reference. The predecessor's ceiling, accounting and
global balance remain unknown. An available predecessor uses the ordinary
snapshot path. Each new paid attempt still requires admission under the new cap.

Use the returned configuration identity for fresh probe/plan runs. The host remains
Limited and captures the new allowance for new sessions. The external-reservation
argument then refers only to liabilities **inside this new allocation** (initially
zero), not the retained predecessor's unresolved holds. Its historical liabilities
remain explicitly unreconciled; globally available funding remains unavailable.
This operation must never be invoked automatically to evade admission. It does not
change historical sessions, tariffs, reservations, limits or receipts and does not
authorize execution or replay of old requests.

Live admission enumerates only its campaign's owned metadata in bounded pages and
decrypts exact required records. Request-presence checks use metadata only. Preserve
the accounting order and legacy aggregate; missing payloads, invalid cursors or
foreign ownership fail admission. Do not reread/decrypt tenant-wide history on each
physical attempt: those long snapshots contend with encrypted session and audit
writes. The public record API fallback remains supported for older stores.
Fresh live runs reject unresolved campaign request identities before starting a host
or creating a session/application reservation. Exact recovery and protected inspection
retain their existing paths; an empty HTTP journal alone does not clear a request.

Delegated Amazon product reads recognize the observed mobile `/gp/aw/d/<ASIN>` route on the same authorized HTTPS Amazon.fr hosts. The mobile route requires exactly one ten-character uppercase alphanumeric ASIN; account, cart, extra path segments and external hosts remain denied. A permission rejection before MCP transport produces an explicit local `DELEGATED_PERMISSION_DENIED` error receipt (`origin: delegated_permission_guard`, `dispatched: false`), allowing the durable engine to preserve failure and run approved cleanup. Remote exceptions retain their existing uncertain-outcome handling. This does not change an earlier pinned review or replay an executed run; use journal reconciliation for proved local failures and a separately reviewed independent trial.

Cancelled-generation retention recognizes the HTTP helper's explicit final `Failure: cancelled` only with its matching `cancelled; no retry` decision, incomplete body and the existing exact cancelled session/failure/configuration/reservation checks. A native stream may retain its 2xx headers and nonempty base64 partial bytes when the captured streaming mode, protocol, media type and start/end timestamps agree. A complete body, assembled result, final termination marker, usage or provider/stream error rejects this cancellation path. All original bytes and the complete hold remain; retention never establishes non-dispatch or allows replay. Other transport failures still require their existing recovery path.

Delegated planning discovery launches the configured MCPs without inventing an inference-proxy URL. The actual execution runtime alone supplies its real campaign proxy override. Configuration cloning preserves saved settings; metadata startup does not weaken the code server's proxy validation or invoke its business tools. The Server regression starts the actual isolated code MCP and lists its contracts.

The protected independent provider probe accepts `--probe-structured-strict true|false` to isolate the provider decoder flag on an exact retained prompt/schema. It records the requested flag, rehashes a fresh request identity, uses the existing one-attempt financial journal, and always checks the full original schema locally. This probe cannot apply a candidate, execute tools or change normal Server planning strictness. It is a protocol experiment, not permission to relax a workflow contract.

`--probe-present-response-schema` keeps the provider schema and strictness unchanged and presents the exact response schema in the prompt, before the original final context object. This isolates schema visibility without weakening required/null/type fields or changing a retained request; the independent identity and complete physical request accounting include the added text. It remains a probe-only factor and cannot apply a generated contribution.

`--probe-intent-declaration-fields` isolates the compact production field guide on
an exact retained `construction_intent` request. It preserves the original schema,
strictness, source context and other model parameters, with a fresh identity and
ordinary accounting. Select one presentation factor per probe. Neither presentation
probe applies a contribution, approves an artifact or establishes execution success.

`--probe-business-dependency-fields` isolates the corresponding compact production
guide on an exact retained `construction_select` request. Only the prompt and fresh
identity change; the provider remains strict and the original complete schema and
source context remain authoritative. It is mutually exclusive with the other
presentation factors and cannot apply a contribution or execute tools.

The production discovery presenter uses that same exact-schema presentation only
when its complete request fits the captured presentation allowance. The independent
schema probe remains an explicit one-factor experiment and never applies its
response to a retained planning session.

`Profiles/server-small-native.json` lowers fresh navigation/draft output allocations
to 4096 tokens and review output to 2048 for the existing small native cases. It
preserves input settings and reasoning levels, changes no historical capture or
funding, and still rejects truncated output. Use it as a separately captured
correctness check; it is not a comparable-profile business convergence result.

The exhausted-planning retention path can also recognize historical progress-write
cancellation that masked provider failure metadata. The exception label alone grants
no authority: the exact version-2 capture and every owner journal must prove elapsed
attempt deadlines, terminal timeout/exhaustion decisions, independent earlier
abandonment and no received completion/usage. Keep the original failure, partials
and all reservations; retention still forbids the old request's replay/continuation.


### Streaming transport amendments and independent-probe incidents

`register-configuration --capture-current-settings --streaming-transport-amendment --previous-configuration-id <exact-parent>` uses the existing immutable preview/apply operation. It reconstructs the parent host by restoring only streaming mode/capability declarations and this exact deployment's transport override. Provider/model/endpoint, tariffs, model limits, retry policy, other deployments and financial settings must remain unchanged. The same finite allocation accepts only a verified, bounded chain of existing reasoning-capability and transport-only amendments back to its original grant. It never changes that grant, campaign ceiling, receipts, costs or uncertain holds.

`retain-uncertain-request --retention-kind provider-probe` covers a completed actual Server probe whose single tool-free foreground generation has no recoverable receipt or protocol completion. The exact run, request, physical journal, failure, frozen configuration, request-body/endpoint hashes and complete reservation must agree. Approved/executed artifacts, planning-owned evidence, received usage/body, changed policy, missing attempts or mismatched ownership reject this administrative path. Preview/apply use the existing closure format and authorization binding: inconclusive, non-replayable, all original records and the full reservation retained. This does not authorize retrying or continuing the old probe.

`tool-free-runtime-diagnostic` separately recognizes the recorded isolated source-consumer diagnostic shape, without presenting it as a Server probe or rewriting its records. It requires a finished failed run with explicit no-navigation/no-business/no-fragment evidence, the exact retained request, registered configuration, one captured foreground runtime attempt, incomplete transport, and no recoverable response or usage. The actual strict JSON-schema wire request must match its model, prompt, schema and bounded output reservation and contain no tools. SDK proxy modes, planning/effect markers, received results, changed identity/policy, stale previews and missing evidence are rejected. The existing version-1 closure retains every original and the full HTTP hold, and blocks the root run and its execution/Copilot aliases. Independent fresh work still needs ordinary finite admission; no replay, continuation, successful outcome or reservation release is inferred.

`server-live-plan --case review-boundary` is a separate targeted planning protocol
qualification. It requests an independently useful line-price contribution,
followed by review of that unchanged accepted work while root and original
requirements remain open, then invoice handling. Its oracle requires an owned
empty close checkpoint with identical accepted/reviewed plan hashes, a successful
local Judge, and no drafting echo between selection and review. Both numeric
runtime variants must execute after global review and artifact-bound delegated
approval. Pure arithmetic success or an ordinary review after changed work is not
proof of this boundary. This case changes no Code, Amazon or ordinary synthetic
scenario requirements or oracles.


A cancellation can occur after Server reserves its application budget but before
any campaign request, HTTP envelope or failure record exists. The separate
`cancelled-before-campaign-envelope` retention kind handles only that state. It
requires the exact cancelled, tool-free Server session and reserved index entry,
matching original request and transport-policy envelope, a positive bounded
application reservation, and immutable campaign deployment. Any partial campaign
envelope or received response rejects this path. Preview/apply uses the existing
owned Server lease and exact evidence hash; it creates no request or response and
releases no reservation. The whole application hold remains external to campaign
HTTP accounting, and replay and continuation are permanently forbidden.

A stopped tool-free request can be inspected with
`--retention-kind storage-failure-before-campaign-envelope` when one original
Server model span records a KeyVault access failure for the same tenant, session
and request. Inspection checks the pending request, reserved call index, transport
policy, immutable deployment, application budget, absent campaign records and
both receipt locations. Duplicate, missing or conflicting spans fail inspection.
Applying the inspected evidence hash requires explicit operator authorization.
It closes the request as inconclusive and keeps its full application reservation
in subsequent financial admission.

If application reservations cannot be verified, `financial-audit` still prints
the verified physical HTTP ledger and ceiling. The JSON sets
`retainedApplicationReservationsEur` to null and includes the typed
`applicationReservationFailure` reason. The command exits with its original
refusal. A complete audit is required before using its values in a fresh run.

For an empty campaign attempt journal, the exact retained Server reservation is
also an external liability. Its independently captured FX quote may differ from
the campaign's quote; neither estimate replaces or caps the other. Retention
keeps the complete Server hold, both original journals and the replay barrier.
It releases no money and does not turn the empty journal into proof of dispatch
or a provider receipt.

The separately approved AAX source diagnostic uses `AmazonAaxSourceDiagnostic`
with its own exact source-only grant. It configures only a disposable production
Browser component from the captured profile, admitting exact observed AAX entries
after a complete successful search and checking each redirect before contact.
It preserves repeated occurrences, forbids fragment navigation, expires on failure,
close or new search, and requires distinct complete captures. This guard has no
workflow policy flag, business-oracle dispatch or paid-plan activation. See the
[approved scope and controlled validation](../../docs/evidence/pr120-amazon-unclassified-context-2026-11-11/source-diagnostic-activation.md).

The later real-MCP source diagnostic completes every original AAX occurrence's
own guarded redirect read, including repetitions, without activating a workflow.
An internal offline relationship prototype and separately proposed V10/V14
amendment remain inactive; see the [source evidence, negative regressions and
required authority](../../docs/evidence/pr120-aax-workflow-proposal-2026-11-12/proposal.md).
No configured host/API or policy registry entry enables the proposal.

Fresh Amazon qualification can select `--amazon-source-coverage` with the existing
`--amazon-scope-approval user-amazon-inherited-store-list-20261111`. Its V9 policy /
V13 business oracle preserve the exact V8 routes and exceptions, adding a strict
coverage check that blocks unaccounted heading-bearing ASIN contexts instead of
omitting unsupported hrefs. This does not grant AAX workflow navigation. Old V8/V12
verdicts remain versioned and unchanged. See the [coverage correction and required
fresh preflight](../../docs/evidence/pr120-amazon-unclassified-context-2026-11-11/stricter-source-coverage.md).

The separately approved AAX amendment selects `--amazon-aax-product-context
--amazon-scope-approval user-amazon-aax-workflow-20261112`, capturing
`amazon-observed-aax-product-context-v10` and `amazon-business-v14`.
Its disposable Browser profile retains the v9 static routes and enables only the
two trusted observed-navigation pattern lists. Exact AAX entries require a complete
owned source; every redirect is checked against existing routes or exact original
entries. The wrapper grants only the next unresolved occurrence, preserving order
and repetition. Empty-ASIN product proof requires every own read, one heading,
consistent identity/context and only exact permitted review twins. Distinct later
business captures, fields, real Excel and cleanup remain mandatory. V9/v13 and
the inactive proposal are preserved. The [implementation evidence](../../docs/evidence/pr120-aax-workflow-2026-11-12/README.md)
distinguishes controlled regression results from actual-profile source readiness
and complete independent workflow qualification. No funding is added.

Read-only audits and new-spending admission reject an unretained Server hold
without a campaign envelope instead of treating those funds as available. The
existing campaign-owned session-policy index bounds the metadata reads. The
Server's exact active issued request remains subject to normal current-request
physical admission; cancelled history cannot use that exception. Cold audits
verify every retained Server budget hash and use the existing conservative sum.

For an open diagnostic session with a verified successful retry, admission
and audits compare the exact Server and campaign request, completion and
transport records. The failed physical attempt remains reserved. The campaign
accounts for its HTTP reservation and adds any excess from the matching Server
reservation before enforcing the ceiling and protected execution reserve. This
uses the persisted journals after restart and needs no session closure.

An interrupted Server session can also retain an earlier uncertain physical attempt
whose logical request subsequently completed. Permanent retention verifies every
additional Server hold against its exact owned campaign request, matching Server
request/receipt, complete logical receipt and still-reserved physical attempt.
The campaign's existing cost and token ceilings must cover that hold. Canonical
attempt identities prevent duplicate coverage. The preview hashes those journals;
missing or settled evidence and uncovered liabilities reject it. The cancelled
request's full external hold and all earlier campaign reservations remain intact.

### Explicit SDK tool reasoning for fresh Server qualification

`server-live-plan --case code --sdk-chat-tools-reasoning none` captures an explicit
Chat Completions tool-call reasoning setting in the new run. The inference proxy
applies it only when the SDK request actually contains tools. Text-only calls,
Responses, planning phase reasoning, model, route, tools, input, output ceilings,
permissions and retry policy retain their existing behavior. Omitting the option
preserves the historical `medium` setting. This is a deliberate fresh experiment,
not an automatic fallback after a provider rejection. Retained execution reads its
original run capture; it cannot select a new value. The exact normalized wire
request remains fingerprinted and journaled before dispatch.

The existing disposable `copilot-probe` accepts the same option and records it.
It requires source-bound Release MCP builds. Its command and persisted receipt
checks establish only SDK prerequisites, never a successful code-review scenario.
HTTP rejections without usage retain the full reservation, and neither changing
this setting nor receiving an error permits replay of external execution.

An explicit `--sdk-chat-tools-reasoning provider-default` omits `reasoning_effort`
only from Chat Completions requests containing tools. This tests field absence,
not the rejected string `none`; the provider's effective default remains unverified
until observed. It preserves the existing endpoint, complete visible input, tools,
output allowance and physical admission. Text-only Chat and native Responses keep
their existing medium setting. The choice is captured only for a fresh run, never
selected as an automatic fallback or applied to a retained execution.

`--sdk-wire-api responses` instead selects the SDK's existing native Responses
format for a fresh Code run or disposable `copilot-probe`. It records the choice,
keeps the existing medium reasoning and requires the actual intercepted endpoint
to end in `/responses` below the unchanged pinned provider prefix. A saved
KeyVault setting retains precedence; if it selects a conflicting route, the proxy
refuses before reserving or sending a request. There is no automatic protocol
fallback, hidden-context relaxation or change to planning/background transport.
Omission preserves the historical SDK provider choice. This option cannot be
combined with a Chat Completions reasoning override or applied to a retained run.
Gateway support must be established by actual new evidence; SDK support alone
and a read-only HTTP404 are inconclusive.

Campaign inspection uses the existing bounded owned metadata reader and exact
budget key. It preserves the canonical evidence hash and accounting while avoiding
tenant-wide payload hydration before campaign filtering.

Inspection reads and hashes one owned payload at a time rather than retaining the
whole campaign or joining its serialized evidence into one string. The canonical
recipe remains ordinal collection/key order, UTF-8 JSON arrays containing the
collection, key and exact retained value, with one LF between rows and no final
LF. Bounded encoding preserves the original escaping, Unicode and hash; aggregate
evidence may exceed the runtime's single-string limit. This read-only change adds
no admission, replay or accounting authority.

SDK proxy denial records version2 retain fixed precondition reason codes and
sanitized encrypted route provenance (path, origin hash and pinned-prefix
comparisons). They omit URI credentials, queries, authorization headers and
arbitrary exception text. Historical generic denials remain generic; fresh
diagnostic evidence does not rewrite them or imply a provider attempt. The HTTP
journal remains authoritative for dispatch, accounting and recovery.


Fresh Amazon qualifications may capture `--amazon-product-context` together with
`--amazon-observed-sponsored-host --amazon-scope-approval
user-strict-amazon-sponsored-host-extension-20261109`. This selects policy
`amazon-observed-product-context-v3` and oracle `amazon-business-v7`; its routes
and grant are identical to v2/v6. The isolated Browser host additionally requests
the generic `ObservationAncestorAttributes` metadata for `data-asin`, preserving
other saved attribute requests. This is observed DOM evidence, never a URL source.

v7 requires complete source provenance and distinguishes an explicitly empty
non-product navigation container from a product occurrence. An empty identifier
alone is unverified: exclusion requires an observed `nav` element or `navigation`
role without a product heading or occurrence. Missing or contradictory context
fails. Product containers retain DOM order, sponsored
products and separate occurrences with repeated identifiers. A heading identifies
the primary link among associated variant links; without that association,
conflicting identities remain unverified. Each visit must use an exact observed
literal link and reach the matching observed product identifier through the
existing approved GET routes. Advertising targets are never decoded or replaced.
Source authority still expires on close or a new search. Workbook, product fields,
cleanup and truthful-result requirements are unchanged. Historical v4/v5/v6
verifiers remain available under their original policies; this option cannot
upgrade a retained run or broaden navigation authority.

v7 also retains the earlier source-route checks: unsupported sponsored hosts,
advertising paths and malformed product routes fail source admission, even when
they carry otherwise valid ancestor metadata. Observing `/clk?…` does not grant
the separately approved `/clk/?…` route or permit a trailing-slash substitution.


An explicitly captured MCP `Code__Copilot__InferenceTransport=gnougo-structured-tools-v1`
uses the generic structured tool adapter without changing the provider or endpoint.
The campaign journals its actual prepared HTTP body and safe endpoint/authentication
provenance, and preserves the SDK reasoning setting for that new profile. Historical
native profiles retain their prior normalization and receipt recovery. Register a
new immutable capture for changed MCP settings, use a fresh `copilot-probe` identity,
and require its actual command, output, durable receipt and cleanup oracle before
starting a new Code qualification. A transport pass alone does not qualify Code or
Amazon, waive their business criteria, or release any uncertain financial hold.

A diagnostic prerequisite may explicitly capture
`copilot-probe --sdk-inference-transport gnougo-structured-tools-v1` in its fresh
probe record before changing deployment settings. It rejects a native-tools request
under that profile and requires the persisted SDK operation's matching transport.
Every SDK command probe first checks the frozen build and the existing
non-authorizing console challenge, before creating its run record or dispatching
inference. Keep the child's standard input attached: a pipeline or a Python
heredoc can leave it at EOF. An absent channel fails before spending; answering
the challenge grants no tool permission. Actual SDK operations still require
their separate invocation confirmations.
A later persistent configuration uses `register-configuration --capture-current-settings
--sdk-transport-amendment --previous-configuration-id <exact-parent>
--previous-sdk-transport absent` (or `native` when explicitly captured). Restoring
only that MCP environment leaf must reconstruct the parent's exact host hash;
configuration, metadata, permissions, tariffs, limits and retry policy remain equal.
For bundled hosts, the existing editable `inference_transport` field stores
`LLM--McpServerOverrides--GnOuGo.GithubCopilot.Mcp--Code--Copilot--InferenceTransport`.
Only this nonsecret selector is also mapped to the MCP environment, so the host's
immutable fingerprint captures the same value read directly by the MCP. Provider
credentials and other direct-reader settings stay in KeyVault. An absent secret
preserves the prior host fingerprint and native transport default.
Preview/apply and all five selection checks remain mandatory. This creates no money
and keeps any earlier reasoning/streaming amendment chain and uncertain holds.

`server-live-probe --probe-native-control-guidance --probe-source-request <owned-id>`
compares a fresh, tool-free request with the exact retained request's context and
schema, adding only the local control/finalizer guidance when its binding permits
one. It records the fresh identity and added bytes and cannot execute, resume or
approve the source session. Choose only this presentation factor for that probe;
ordinary campaign admission, financial holds and the independent full workflow
oracle remain mandatory.

Planner CI builds Server tests once, discovers the complete unfiltered inventory,
and runs the ordinary remainder in one process followed by four disjoint workbook
fixture partitions in parallel. The existing fixture isolation and all cases remain
mandatory. Exact method filters keep theory rows together. The runner independently
compares every full TRX case name against discovery, rejects omissions, duplicates,
failures and unexpected skips, and verifies that staged managed binaries did not
change. Only the existing platform-dependent clarification-browser skip is accepted.
The runner enables the bundled Copilot SDK fixtures against their local scripted
provider in each test process. These cases require no live credentials or campaign funds.
Per-test console progress, TRX, a five-minute no-dump hang diagnostic and the exact
coverage manifest are retained in `server-test-diagnostics`. A cancelled or timed-out
job is not a pass. This orchestration changes no runtime, live request timeout,
permission or budget. Run `python3 .github/scripts/test_server_partitions.py` from
the repository root after preparing the frontend and Chromium as in the workflow.

### Inactive Amazon source-resolution proposal

`amazon-resolved-store-context-v1-proposal` is a further offline proof delta.
After complete exact ordered resolution of every unresolved source link, it may
account for a link as store navigation only with an actually observed approved
store destination, a valid consistent empty-ASIN context, and no product heading,
semantic product occurrence or direct product URL. It reuses the original context
and occurrence checks without rewriting source evidence. V7 callers supply no
such proof and retain their existing behavior. The proposal has no live capture,
entry authorization or business-verifier registration; its source and business
qualification flags remain false even when offline analysis succeeds. See the
[authorized diagnostic and remaining boundary](../../docs/evidence/pr120-qualification-2026-11-11/source-diagnostic/outcome.md).

`amazon-source-resolution-v8-proposal` is an offline evidence verifier, not a
selectable campaign oracle or navigation policy. It retains every sponsored link
without a verified source identity and checks ordered, exact source-to-destination
redirect evidence. The proposed route delta is limited to Amazon.fr
`/stores/page/{UUID}` destinations. Advertising query hints are never navigation
targets or classification proof. Even complete resolution evidence does not
qualify source occurrences, activate v8, or establish business completion.

The [retained-source analysis and exact proposed authorization](../../docs/evidence/pr120-qualification-2026-11-11/amazon-proposal.md)
map v7 checks to original obligations and document the 17 unresolved links. V3/v7
remain active. New route contact and a source-only host capture require explicit
approval; a full Amazon workflow still requires a qualified actual-profile source
and the independent business oracle.

### Authorized resolved-store workflow amendment

Fresh Amazon runs may select `--amazon-resolved-store-context
--amazon-scope-approval user-amazon-workflow-store-context-20261111` after the
separate workflow approval recorded in the [v8 evidence](../../docs/evidence/pr120-amazon-v8-2026-11-11/README.md).
This captures policy `amazon-observed-resolved-store-context-v4` and independent
oracle `amazon-business-v8`. Earlier grants and v7 are unchanged; the inactive
proposal above remains available for historical analysis.

The only additional redirect route is `https://(www.)amazon.fr/stores/page/{UUID}`
with an optional query. Direct store entry is not permitted. From a fresh complete
search, the execution guard permits the next exact unresolved sponsored-link
occurrence only. Every occurrence, including repeated hrefs, requires a complete
GET chain and complete store observation. Both actual HTTP destination and current
document must be approved store pages. No decoded advertising target, substituted
URL, or history-only address change establishes that proof.

V8 then reuses the original context and product-occurrence checks. Empty identity
alone is insufficient: contradictory headings, semantic product occurrences,
missing context and actual product destinations remain failures. Only after all
source contexts qualify does the guard permit the original product links. Close,
a new search, a search redirect or failed read revokes authority. The source-only
preflight uses the same configuration and guard without model calls, product
extraction, a review receipt or workflow execution approval.

The oracle separates proved store-resolution reads from product visits without
mutating the event log. Product count/order/duplicates, exact observed fields,
writer receipt, actual Excel contents, successful execution and browser closure
remain mandatory. A source-prerequisite pass is not a business-oracle pass.

### Authorized product-resolution workflow phase

Fresh Amazon runs may capture `--amazon-resolved-product-context
--amazon-scope-approval user-amazon-workflow-product-context-20261111` after the
separate [product-resolution approval](../../docs/evidence/pr120-amazon-v9-2026-11-11/README.md).
This selects policy `amazon-observed-resolved-product-context-v5` / oracle
`amazon-business-v9`; v4/v8 keep their store-only behavior and original grant.
The additional literal `/clk?…` route is independent of `/clk/?…`; neither is
normalized into the other. Source-only grants cannot activate this workflow phase.

Every unresolved source-link occurrence is resolved in source order before
business selection. An empty-ASIN context may receive independent product identity
only when every context link has its own complete agreeing product destination,
one original heading-bearing link, consistent context and no conflicting source
identity/semantic occurrence or unresolved sibling. The separate evidence map never
edits raw attributes. Different contexts with equal identities remain distinct.

The explicit source-resolution phase may reach product pages. V9 reports all such
reads separately and does not count them as required business visits or workbook
field evidence. After the complete source qualifies, the original first-N product
visits, order, duplicates, fields, actual Excel, writer receipt, execution success
and cleanup checks remain mandatory. Neither a source pass nor early product data
establishes completed business work. All previous policy/approval boundaries and
no-replay financial controls remain in force.

### Explicit review-fragment evidence amendment (v6 / v10)

Fresh Amazon runs may capture `--amazon-review-proof-context
--amazon-scope-approval user-amazon-workflow-review-proof-20261111` only under the
separate approved verifier amendment. This selects policy
`amazon-observed-review-proof-context-v6` and oracle `amazon-business-v10`.
The full navigation allowlist is identical to v5; fragment URLs remain forbidden.
An exact original `#customerReviews` alias may reference completed product proof
from separately observed permitted hrefs in the same verified empty-ASIN context.
No heading or semantic occurrence is allowed on the alias. Every navigable
occurrence still has its own ordered GET; all links, contexts, identities and the
one-heading condition must agree. The report retains aliases separately from
physical reads. Every later business visit, field, workbook, execution, receipt
and cleanup requirement remains unchanged. V5/v9 and earlier versions retain their
prior behavior. See [approved scope and evidence](../../docs/evidence/pr120-amazon-v10-2026-11-11/README.md).

### Approved semantic-card review amendment (v7 / v11)

Fresh Amazon runs may capture `--amazon-card-review-context
--amazon-scope-approval user-amazon-semantic-card-review-20261111` under the
separate user grant recorded in the [activation evidence](../../docs/evidence/pr120-amazon-card-context-2026-11-11/activation.md).
This selects `amazon-observed-card-review-context-v7` and `amazon-business-v11`.
Its navigation pattern is byte-identical to v6; fragment URLs remain forbidden.
Observed semantic child-card boundaries distinguish empty-ASIN contexts. Every
navigable occurrence still requires its own ordered redirect proof, including
equal URLs. Each resolved card requires one heading, one consistent identity and
no unresolved sibling. An inherited auxiliary review anchor needs an exact
observed href plus `#customerReviews` relationship to completed proof in that card.
In an already identified DOM-ASIN card, an auxiliary review anchor can instead
reference consistent original card membership with a permitted source entry,
without an identical HTTP-prefix twin. That evidence is explicitly reported as
membership, with no HTTP receipt or business visit. Conflicting identities,
cross-card borrowing, self-occurrence anchors and inconsistent metadata fail.
All raw records, product occurrences/order, later business visits, fields, actual
Excel, execution and cleanup remain mandatory. V6/v10 and older behavior remains
unchanged. A fresh actual-profile source preflight must pass before paid planning;
controlled regressions alone establish no live workflow qualification.

### Approved inherited store-list amendment (v8 / v12)

The separate user-approved scope in [store-list activation](../../docs/evidence/pr120-amazon-card-context-2026-11-11/store-list-activation.md)
uses `--amazon-store-list-context --amazon-scope-approval
user-amazon-inherited-store-list-20261111`, selecting
`amazon-observed-store-list-context-v8` and `amazon-business-v12`.
The navigation pattern is byte-identical to v7/v6. An empty-ASIN card inherited
from an original `li` with `role=listitem` can be accounted for as store navigation
only when every original link is an auxiliary anchor with its own complete ordered
store proof. No heading, direct product identity, self-occurrence, mixed card,
unresolved sibling or inconsistent metadata is permitted. Separate evidence links
each classification to its existing physical receipt; it creates no product,
business visit, extra receipt or navigation target. V7/v11 and older rules remain
unchanged. All source, product, workbook, execution and fresh-preflight requirements
above still apply.

A targeted tool-free presentation experiment may use `server-live-probe
--probe-source-request <exact-owned-id> --probe-prompt-amendment <json-file>`.
The amendment supplies `expectedPromptHash`, nonempty distinct `before`/`after`
strings and an exact positive `occurrences` count (maximum 32). It rejects stale
baselines, count mismatches, tools/background authority and every other probe
override. Only the prompt and independently issued client identity change;
provider, model, schema, reasoning and allocation stay captured. The ordinary
campaign admission, durable request/HTTP/receipt journals and incomplete-response
rejection remain in force. No source session is resumed or changed and no output
is applied to a TaskPlan. Record a precise hypothesis and inspect the complete
response before any separately admitted workflow.

A newly authorized prompt-amendment experiment may optionally include
`responseSchema` and `expectedSchemaHash`. The exact source schema hash and a valid
strict schema are required before any mutation. Both schema hashes are recorded,
and the new independently owned request retains the complete schema. This permits
explicitly captured schema-presentation experiments without changing source sessions,
provider, model, endpoint, tool authority, retries or historical requests. The probe
still applies no fragment; compiler, continuation and business validation remain
separate from JSON-schema conformance.

### Inactive exact auxiliary-listing proposal

`AnalyzeAmazonDealsContextProposal` is an offline evidence helper only. It is absent
from workflow policy capture, Browser configuration, planning facts and business
oracle dispatch. The separately authorized source-only diagnostic resolved exact
observed `https://www.amazon.fr/deals` occurrences. This helper checks each own
ordered complete capture and the narrow empty-ASIN product-card relationship; it
never qualifies a source, grants navigation or claims business completion. V10/v14
remain unchanged. See the [versioned activation proposal and controlled/retained
evidence](../../docs/evidence/pr120-amazon-deals-proposal-2026-11-13/proposal.md).
On 25 November the operator separately approved workflow policy v11 and
business verifier v15. A fresh Amazon run selects them with
`--amazon-deals-context --amazon-scope-approval user-amazon-deals-workflow-20261125`.
The initial Browser search uses `format=observation_complete` and omits
`selector` so the owning Browser can acquire the observed entries. A new
main-frame navigation during acquisition expires the old source authority.
Every occurrence needs its own ordered, complete, single GET 200 to that exact
address. The verifier accounts for an auxiliary link in an unresolved product
card only under the approved same-card proof. Later business visits, workbook
contents and cleanup have their usual independent checks. Captures selecting
v10/v14 continue to use their original rules. The allocation is separate.

## Fresh Server business qualifications

Use `server-live-plan --case amazon` or `--case code` with
`--await-delegated-review` and the existing campaign, model and permission
settings. Each attempt needs a new run name. A business pass requires a saved
reviewed agent, a typed chat submission and a completed Server run journal.
The benchmark stores the planning session ID and execution ID separately.

With `--amazon-first-products`, the prefix selection retains ordered product
occurrences, exact links, their original link positions and a reason. Each visit
uses the Browser URL at the selected position after checking equality with the
selected href. A complete prefix goes directly to
the sequential visit loop. An earlier ambiguous group can enter one bounded
navigation task. An incomplete selection carries the observed shortfall.

With `--case code --local-review`, the approved report stays in the run
workspace. The direct SDK sends each concrete project read or approved input-page
request through the Server's ordinary human-input journal. The reviewer can allow
that operation once or refuse it. Concurrent SDK calls register their permission
requests one at a time in the same invocation journal. Each request keeps its own
answer and cancellation token. A read must belong to the active approved task
and stay inside the pinned checkout. If that SDK invocation finishes while a
decision is pending, the observer discards the late answer and reports the
terminal workflow journal.

The workflow checks the pinned comparison and cleanup unit tests,
then uses the shared code runner to inspect the pinned files. Its report must match the written
JSON. The verifier requires both a successful cleanup receipt for this
checkout and its physical absence.

Amazon requires ten ordered product visits, ten verified workbook rows under
the headers `Nom`, `Description` and `Prix`, a workflow close receipt and an
independent browser closure probe. The GitHub check supplies `pullRequestUrl`
and `reviewText` to the composer and captures the current PR head and base.
It checks the clone, completed Copilot commands and cleanup. After publication,
it reads the submitted review and inline comments back from GitHub by review ID.
If the operator declines the concrete submission or the reviewed head or base
changes, the host returns the MCP error `DELEGATED_PERMISSION_DENIED` before
dispatch. The workflow enters its failure path and runs cleanup. Only a
successful submission returns the provider's acknowledgement.
Before submission, each mandatory check needs a conclusive terminal receipt from
the pinned checkout. When a Copilot shell command completes through a later
terminal read, the guard verifies its owner using the SDK observations from that
same invocation. A missing source, ambiguous owner or string exit code leaves
the check inconclusive. Approval requires every mandatory check to pass. A request
for changes identifies and explains each observed mandatory failure. The
confirmation displays the failed commands and exit codes alongside the verdict.
The checkout observer records package manifest paths from the pinned Git tree.
For root package scripts, a terminal inside a member package must show a
workspace-root invocation to establish the root suite. Package-local failures
remain visible in the verdict evidence.

Fresh publication runs use `github-published-review-v2`. The browser records
the final visible answer for the submitted agent and execution ID. The oracle
checks the returned commands and exit codes against Copilot terminal receipts.
The run retains both that answer and the public workflow outputs for inspection
of explanations and incomplete checks. Historical v1 runs keep their original
GitHub read-back criteria.

Each new business session captures its draft-phase output allowance for runtime
model calls and the Copilot inference proxy. A smaller allowance requested by
the caller is retained. The Server profile uses 4,096 output tokens for drafting
and 2,048 for business review. At 30 minutes, the live business execution observer
emits a warning and continues waiting for the terminal journal and cleanup
evidence. Operator cancellation and tool failures still propagate.

Diagnostic call, token and timing targets produce warnings. A session can
continue across those targets. The planning test suite also reports estimated
input above an observation target as an xUnit warning and continues checking
the response, bindings and state. Warnings show the phase, estimated tokens,
target and measured request bytes by component when available. The campaign still enforces its spending
authorization and preserves outstanding reservations. A funding refusal or
planning-only result cannot qualify a business case.


Fresh Server code-review runs target SlimPlanet/SlimFaas #519 under
`github-published-kind-review-v1`. The benchmark passes `--review-url` and
`--review-text` as chat inputs. The profile binds publication to that PR,
the checkout to the receiving repository and captured head, and readback to
the review created by the current run. The original v1/v2 profiles resolve
their recorded SmartGuide target when historical evidence is inspected.

Fresh Server Amazon runs accept `--amazon-query <text>` for the chat form.
The benchmark records this input separately from the planning prompt and
uses it when verifying the search observation and ordered workbook rows.
Omitting the option uses the original qualification search.

The disposable `copilot-probe --local-kind-profile` runs a host-supplied
Python probe through the actual SDK. It records command exits, package-registry
responses, cluster creation, a node query and deletion under a private kubeconfig.
A provider or tool interruption retains its ordinary campaign receipt. Probe
results are prerequisites and do not qualify a business review.

The local kind review verifies its check list against the captured Git blobs
for the requested head and the Copilot terminal events in the single checkout.
The report distinguishes passed, failed, inconclusive, environment-blocked and
unexecuted checks. The host observes the exact run cluster, its Podman nodes
and the run kubeconfig before execution and after the journal terminates.

For `copilot-probe --local-kind-profile` and fresh Server code runs,
`--local-kind-toolchain <absolute-bin-directory>` captures the Node, npm and
pnpm entrypoint hashes. Only the spawned Copilot MCP receives the additional
PATH directory. The kind test uses a run-owned cluster name and kubeconfig.
The live prerequisite used one-operation approvals under ordinary isolation.

New local kind sessions capture `run-owned-kind-release-v1`. Their checkout
release also queries kind and Podman for the initially absent run name. It
requests deletion only after observing a remaining cluster or labelled node,
then checks the cluster, nodes and kubeconfig again. The Cmd event retains
the observations even if checkout deletion fails. The independent end-of-run
probe checks the same resources after the workflow terminates.

## DeckCraft and retained capture qualifications

Set `GNOUGO_DECKCRAFT_CLI` to the qualified headless executable alongside its installation receipt. Run `--schema-portability server-live-plan --case deckcraft` with the normal Server campaign options, a fresh run name, the planning envelope, delegated review and clarification enabled. The planner receives the eight-slide brief and the run-owned input illustration. The Server records the review, saved workflow, form execution and model receipts. Passing requires a public delivery, verified before/after OOXML and visual inspection of the reopened deck. The mechanical CI test and the separate `vision-control` command can be repeated independently. [DeckCraft configuration](../../docs/deckcraft-and-vision.md) · [Qualification brief](DeckCraft/scenario.md)

For an interrupted native Chat Completions stream, `--schema-portability inspect-stored-chat --request-id <exact-request-id>` uses the original campaign and deployment to GET the captured completion ID. A matching response remains encrypted. The public receipt contains the HTTP status and a body digest. This inspection dispatches zero generations. An HTTP 404 leaves the attempt unresolved.

For a retained Amazon form, `--schema-portability retained-capture-review --run <form-attempt-key> --execution <journal-run-id> --source-step <llm-invocation-id>` reads the actual run from encrypted storage. It reuses the original instruction and schema, projects every captured page’s visible text and preserves capture flags and response metadata. It requires a complete bounded projection, a funded campaign, a compatible owned journal and normal physical-call accounting. The receipt records both prompt hashes and sizes. Use `retained-capture-inspect` with the same form, execution and step to check provenance and sizes without model admission or dispatch. The command inspects the retained decision independently of the form’s status and cleanup.

## Reserving execution funds before Server planning

A fresh funded `server-live-plan` accepts `--planning-envelope Profiles/server-business-planning-budget.json`. The protected diagnostic session captures the profile's calls, tokens, active planning duration and €7.50 as targets. The default profile protects one quarter of the audited available campaign balance for execution and verification, rounded up to cents and capped at €6. A profile can also declare a fixed reserve.

The host gives the planning budget the verified opening balance less that reserve. Before transport the campaign journal checks the next physical reservation against the campaign ceiling, unsettled liabilities and the captured execution reserve. Crossing the session cost target adds a request-bound warning to the HTTP record. Calls, tokens and elapsed targets use the existing diagnostic warning records. Experimental future-review forecasts have their own captured mode.

New business form runs in this harness capture application execution calls, tokens and elapsed time as advisory targets. The full physical vision reservation remains funded and can cross the indicative cumulative token target. The workflow run journal retains the execution policy and usage through restart. Configured monetary limits, provider physical limits, workflow validation and approved `agent.run` resources remain enforced.

This capture requires an authenticated diagnostic session in the funded Server harness. Strict sessions and existing owners retain their original admission rules. The persisted policy and each issued request's transport policy are verified on reopening. `inspect-http-request` shows the cost target, cost warning, execution reserve and other transport optimization warnings for an issued request.

Repair requests offer new evidence and reconsideration of a retained finding as separate evidence choices. Exact prior evidence remains available for a bounded reconsideration. It cannot be combined with a fresh read that would otherwise return the same retained material in another paid exchange.

A dependency-only step can cite a public output that already binds to an exact selected port. It can also cite a `present` input for an accepted task whose effect supports the block. The ordinary business review checks the exact checkpoint evidence and effect scope. The existing public binding and approval checks still apply.

A delegated authorization may explicitly set `reuseReviewedAuthority` for its reviewed artifact. The qualification host journals the exact confirmation or authorized local SDK read with its authorization, artifact and request hashes. Recovery checks those identities and the active invocation before reusing a recorded choice.

Fresh first-products and DeckCraft qualifications capture `files_delivery`. Their delegated authorization must grant `publishReviewedFiles` for the reviewed workflow to call `document_publish`. The execution host supplies its own Files origin, tenant and exact run paths. The shown response is captured separately from any workflow error shown in the form. The browser follows same-origin Files references received in the answer and records HTTP status, byte count and SHA-256. Qualification compares those bytes with the independently reopened workbook or presentation. The original form receipt remains authoritative after a host restart.

The first-products brief asks the prefix classifier and the bounded navigation branch to return the same proposed source positions and hrefs. One sequential validation loop checks those proposals against the active source. It first checks each position's range, then compares the original href and verifies increasing positions. A mismatch returns its discrepancy and withholds unverified products on both full and partial selections. Only a complete selection of ten validated occurrences proceeds to detail visits.

For a diagnostic imported run interrupted before its first physical send, `resolve-expired-unsent-server-request` takes the campaign, run, exact request ID, expected revision and `--expected-plan` hash. The protected Server command checks the independent observer, accepted plan, both journals, expired deadline and first reservation while holding the campaign and session leases. The durable disposition closes that request ID, retains its original hold in the released ledger and stops the same session for an ordinary scoped revision. A subsequent planning call receives a new identity and deadline.
