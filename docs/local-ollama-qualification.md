# Local Ollama qualification on Apple Silicon

## Current evidence

The [three-build Mac comparison for PR 123](evidence/planner-convergence/mac-incremental-123/README.md)
records 930 cold trials. The revised build verifies 500 additions in
three calls on Qwen 4. Qwen 3.6 rejects the compact evidence. Neither
deployment qualifies for structured or business workflows.

The [read key and correction study](evidence/planner-convergence/mac-read-keys.md)
separates initial key selection, choice of producer, contradictory verdicts,
follow-up admission and excessive nesting in sequence drafts.

The [read chain and repair measurements](evidence/planner-convergence/mac-read-chains.md)
compare complete native plans on six requests, track the first review
through correction and measure every link on 500-task pages.

The [paired read reviews](evidence/planner-convergence/mac-read-review.md)
measure incorrect admissions, blocked correct plans, conflicting verdicts,
follow-up limits and the cost of checking each observed argument.

The [source selection and read review measurements](evidence/planner-convergence/mac-provenance.md)
compare two count presentations on the same short request, check 500
recorded operations at expanded capacity and revisit multi-tool plans.

The [two-tool follow-up](evidence/planner-convergence/mac-composition.md)
separates compiled plans from exact producer, transformation and return checks.
The [generic contribution measurements](evidence/planner-convergence/mac-generic.md)
include both Qwen deployments, the ordinary and expanded arithmetic matrices,
and a separate bilingual planning-only campaign.
See the [incremental follow-up](evidence/planner-convergence/mac-incremental.md)
for planning, execution and independent checks. See the [original local planning measurements](evidence/planner-convergence/mac-ollama.md)
for the authorized run, model identities, native controls, planning outcomes and
limitations. The [offline validation](evidence/planner-convergence/mac-offline.md)
is independent. Passing native schema checks cannot establish that the generated
plan implements a request.

The native client writes a complete schema to `format`, keeps temperature and
positive context/output limits under `options`, and requires a complete native
response. A complete delivery and a schema-valid result are separate observations.
The adapter reports output exhaustion even when the last text parses. The planner
checks the issued schema locally. Error bodies, cancellation, incomplete streams
and uncertain HTTP receipts must go through the existing journal. Changed payloads
cannot claim the old request's receipt. Do not retry an uncertain dispatch.

[Ollama structured outputs](https://docs.ollama.com/capabilities/structured-outputs)
describe the native schema field. [Ollama thinking](https://docs.ollama.com/capabilities/thinking)
describes the differences between toggles and supported levels. These API documents
cannot establish support in a specific Metal or MLX backend.

## Prepare without dispatch

Run from the repository root.

```sh
mkdir -p artifacts/local-planner
python3 scripts/prepare-local-ollama.py > artifacts/local-planner/ollama-manifest.json
python3 scripts/test-planner-qualification.py
```

The manifest uses the existing natural requests, source digests and independent
checks from the convergence benchmark. It pairs `qwen4:35b-a3b-nvfp4` and
`qwen3.6:35b` in alternating order with a cold and a warm trial for each.

- Review the pinned SlimFaas PR using only the supplied local evidence. Verify changed lines and coverage independently.
- For the Amazon.fr workbook, preserve the observed listing order and verify the actual opened workbook against independent acquisition evidence.
- For the presentation use DeckCraft exclusively. Verify both reopened presentations, slide contents, editability and revision.
- The eight increasing sums and three pinned irregular lists need only local integer operations. Check every ordered partial sum, count and final public output. A model that collapses the sequence to a single expression fails the trace check.

The file is an offline preparation artifact. It is not a runnable application
configuration. Keep the case manifest and template hashes with the results.
Use a fresh workspace for each trial, identical fixtures, model digest, runtime
version, backend, sampling parameters, execution limits and tool grants across
repeats of the same model. Keep the independent checks out of the model prompt.
Record changed live observations separately from matched snapshots. A large
fixture needs explicitly authorized capacity above the ordinary 64 calls or
300 steps. An admission refusal is an outcome. Do not change production budgets.

## After separate authorization for local model use

1. For a manually started local server use `scripts/serve-local-ollama.sh`.
   It binds to `127.0.0.1:11434`, disables cloud, sets one parallel request and
   one loaded model, and requests a 32,768-token window. It does not install a
   service. Do not run a second daemon on the same socket. Leave fallback unset.
2. After authorized model installation, record the digest from `/api/tags`, the
   local `/api/show` response including thinking values, and the actual context
   and processor from `/api/ps` or `ollama ps` under load. Inspect backend
   diagnostics for MLX versus another Metal implementation. Measure peak pressure
   and swap before claiming the model fits. Never infer usable context from a tag.
3. Probe each backend in isolation using exact structured schemas, including
   recursive references, required nullable fields, arrays, nested objects,
   enums, closed objects and alternatives. Verify independent local validation,
   tool support, cancellation, output length, timeouts, streaming and usage.
   Compare the effective context with the full prompt plus output reservation.
   Test Boolean and named thinking only as exposed by the deployment.
4. Use `/llm add` for an Ollama provider with URL `http://127.0.0.1:11434`
   and no authentication. Check `/llm list` and `/llm models ollama`. Choose
   the exact tag with `/llm default`. The configuration flow stores the choice
   in the runtime store and KeyVault. It must not be used to bypass incomplete
   metadata. Set verified values via the provider metadata flow or exact
   `LLMOptions.ModelOverrides` entries keyed by `ollama/<full tag>`. Preserve
   the colon in the tag when loading metadata. The manifest's null placeholders
   are deliberately incomplete. Set context, input and output maxima, supported
   capabilities, pricing and currency only with deployment evidence. A zero
   charge represents a verified zero marginal provider fee and excludes hardware
   and electricity. Retain all financial admission and approval checks.
5. The proposed `TypedWorkflowPlanning.PhasePolicy` uses `none` for navigation
   and discovery, `low` for drafts and local review, and optional
   `ReplanReasoning` and `GlobalReviewReasoning` of `high`. Omit either override
   to inherit the ordinary draft or review policy. Only verified named levels
   are sent as strings. Boolean-only backends cannot distinguish low from high.
   Use compatible efforts and output limits before capture. Check the end-to-end
   correction rate as well as raw throughput. The plan cap is 7,999 estimated
   input tokens and remains independent of the model window and output allowance.
6. Start a new planning session after selecting a model. Existing captures retain
   their model and policy. Unspecified `llm.call` steps follow the runtime default,
   explicit models remain explicit, and deterministic steps run directly. Run
   simple calls with a supported low/off setting. Check the whole workflow for
   explicit remote providers before a local-only trial. Decline incompatible
   trials without silently substituting a provider. Require real business review,
   approval and independent verification for a success.

## Run opt-in local planning trials

Use the repository root on macOS, with a working .NET SDK, Python 3 and the
two model tags already installed. Use a dedicated loopback Ollama server as
above. Native probes explicitly unload these two tags for cold starts. Keep
the machine awake. The scripts do not install or persist provider settings.

```sh
umask 077
export TMPDIR="$(cd -P "${TMPDIR:-/tmp}" && pwd -P)/"
q="$PWD/artifacts/local-planner"
mkdir -p "$q"
python3 -m venv "$q/venv"
"$q/venv/bin/python" -m pip install jsonschema==4.23.0
"$q/venv/bin/python" scripts/test-local-ollama.py
dotnet build tests/GnOuGo.Agent.Planning.Benchmark -c Release -m:1 -warnaserror
python3 scripts/prepare-local-ollama.py > "$q/manifest.json"
python3 scripts/probe-local-ollama.py qwen4:35b-a3b-nvfp4 "$q/q4-native.jsonl"
python3 scripts/probe-local-ollama.py qwen3.6:35b "$q/q36-native.jsonl"
"$q/venv/bin/python" scripts/run-local-ollama.py "$q/paired" \
  --cases amazon deckcraft code-local sum-1 sum-5 sum-10 sum-20 sum-50 sum-100 sum-250 sum-500
python3 scripts/prepare-local-ollama.py --records "$q/paired/records.jsonl"
```

The Python driver checks cloud status, native results and the exact installed
model digest. It creates a new Server process, private home, workspace and
databases per trial. A single-use credential protects the local measurement
relay. By default the relay forwards the unmodified chat body to port 11434, checks the
model, context, reasoning, output ceiling, streaming and absence of native tool
calls, and never forwards the credential. Only counters and fingerprints enter
the export. Keep the private run directories and Server logs out of source control.
The relay writes a separate completion receipt before the independent
Python schema check. The observer resolves local references only.
It reports an unknown result if checking nested alternatives would
require more than 10,000 visits to references and union keywords.
An unknown result receives no schema credit. The Server still validates
the complete original contract independently.

The Server uses a protected local operator session and the ordinary planning
endpoint. Finite host budgets, enforced session limits, strict phase limits and
one transport attempt remain active. The deployment allocates 24,576 input
and 8,192 output tokens inside a 32,768-token window. The separate planner
ceiling is 7,999 estimated input tokens. Verified local inference has zero
marginal provider fees. Hardware and energy are excluded. The relay stops
forwarding after an incomplete delivery. Inspect the retained run before any
further work. Never reuse trial directories or replay uncertain attempts.

### Measuring repeatability

The [controlled Mac comparison](evidence/planner-convergence/mac-stability.md)
includes the five-repetition results, two rejected draft changes, interrupted
stream accounting and the calibration split.

Use `--stable` to repeat every selected condition five times in fresh sessions.
The relay sets only native `options.temperature=0` and `options.seed=42`
after host admission. A conflicting option or a change to the decoded payload
beyond those two fields stops dispatch. The relay retains both body hashes
privately. The host still estimates the complete issued request, including the
schema. The relay separately applies the same byte formula to the native
body including sampling and rejects estimates above 7,999. No production
sampling, request policy, phase ceiling or monetary reservation changes.

Use the same driver, probes, fixtures, reasoning profile and start modes with
each build. Use fresh batch names and capture the production commit in a
sibling `.sha` file for each. For example, with the appropriate build installed
for each side, run the following block once with `side=reference` and once
with `side=candidate`.

```sh
git rev-parse HEAD > "$q/$side-controls.sha"
"$q/venv/bin/python" scripts/run-local-ollama.py "$q/$side-controls" \
  --stable --cold-only --verify --cases sum-5
git rev-parse HEAD > "$q/$side-plans.sha"
"$q/venv/bin/python" scripts/run-local-ollama.py "$q/$side-plans" \
  --stable --cold-only --generic --cases relay-cedar relay-slate
```

Export both sides together. The reporter checks all five indices and the
actual options on every forwarded call. Keep failed repetitions. A fixed
seed records the requested sampling controls and can still yield different
outputs. Repeated observations of one fixture do not count as independent
evidence of transfer to other tasks.

```sh
python3 scripts/report-local-ollama.py "$q" reference-controls candidate-controls \
  --measured --output "$q/controls.csv"
python3 scripts/report-local-ollama.py "$q" reference-plans candidate-plans \
  --measured --generic --output "$q/plans.csv"
python3 scripts/analyze-local-ollama.py --stability "$q/controls.csv" "$q/plans.csv"
```

### Isolating the first review

After the same local authorization, build and native probes, use the
paired driver with a fresh directory under `artifacts`. It reads the
same sibling probe files. Keep set C unused until the candidate is frozen.

```sh
git rev-parse HEAD > "$q/$side-review.sha"
"$q/venv/bin/python" scripts/review-local-ollama.py "$q/$side-review" A B
"$q/venv/bin/python" scripts/review-local-ollama.py "$q/$side-review" A B --export "$q/$side-review.csv"
```

The driver pins the requests, read-only catalogs, expected plans and
variants by digest. Each case has a correct plan and at least one plan
with a different argument for the second read. Five schema-checked,
zero-usage replies construct the plan through the protected Server
session. The relay forwards only the first review, with the same stable
sampling controls and deployment checks. The review sees the actual
candidate. Expected plans, samples and variant labels remain with the
test harness. There is no approval or execution.

The offline export reconciles the native receipt with its admission,
checks five trials per variant and model and distinguishes the raw verdict
from actual compilation and independent plan agreement. Follow-up requests
can fail host admission or be stopped at the relay. They never reach
Ollama. Use a separate ordinary planning run to measure repairs and
end-to-end success. Repeat with a new directory and set C after freezing.
If the results inform another round of changes, treat C as a regression
case. The separate French set D requires the harness from `f5d28980`
or later. Use the same harness on both builds with `D` in place of
`A B` in both commands. Run it only after the next freeze. Once a set
has been examined, use new cases for future independent qualification.

### Following a scoped correction

Use a new directory and pass `--follow` to **both** commands to measure
the normal response to a review finding. Only the first five construction
responses are scripted. The driver encodes the same frozen ordered
argument using the issued binding form. The Server decides which
additional requests to issue. Admitted evidence, repair and renewed
review calls use the same local deployment and limits. A disagreement
on the first review can stop the run without issuing a correction.

```sh
git rev-parse HEAD > "$q/$side-follow.sha"
"$q/venv/bin/python" scripts/review-local-ollama.py "$q/$side-follow" A --follow
"$q/venv/bin/python" scripts/review-local-ollama.py "$q/$side-follow" A --follow --export "$q/$side-follow.csv"
```

Report the first verdict separately from final compilation and independent
agreement. A negative starting plan counts as recovered only if the
resulting artifact matches the independent oracle after another review.
An effective edit can still leave an incorrect or incomplete plan.
The offline export checks usage for every native dispatch. No scripted
exchange contributes native tokens. An incomplete dispatch stays outside
the completed totals with its usage marked unknown. Never retry it.

For measured pairs, retain the exact build identifier in the sibling
`.sha` file. Add `--export-calls "$q/$side-follow-calls.csv"` to the
export to retain a content-free ledger from the first native judgment
onward. Select `A B C D` in both commands to cover all historic pairs.
Use `python3 scripts/analyze-local-ollama.py --matched BEFORE.csv AFTER.csv`
for two corresponding measured trial tables with their sibling
`-calls.csv` files. The analyzer checks deployment, seed, variant and
repetition identity. It reports per-case, per-model and phase distributions,
including issued output allowance, component bytes and estimates. The
calibration uses disjoint historical observations. Independent compilation
checks, isolated arithmetic execution and justified clarification have
different denominators. A recovered negative control must also show a
changed artifact and a subsequent review.

### Frozen workflow comparison

The [workflow report](evidence/planner-convergence/mac-workflow-trials.md)
uses the same benchmark assembly for both production builds. Preserve
each immutable Release directory and record its full production commit
beside every private batch. Verify the fixture digests and run
`GnOuGo.Agent.Planning.Benchmark --check-local-workflow-fixtures`
to compile the structured controls locally without a provider.
The generic corpus contains the following additional regression cases.

```text
pick-snow pick-river field-birch field-pine field-oak field-quartz
field-jade field-coral field-cove field-topaz field-plum field-elm
field-indigo field-lilac field-umber
```

With local inference authorized, pass these in a single `--cases`
list to the standard runner with `--generic --inspect --stable --cold-only`.
Export with `--generic --measured --inspection-counts`. Compare the
two exported tables via `--matched`. The two question controls are
scored separately in `clarificationCheck`. An unapproved compiled
artifact can fail the independent check. No generic case may be
approved or executed. Keep the four review sets separate from these
trials and pass `--follow` on both their run and export commands.

### Input calibration

The offline projection fits the upper observed native input ratio per
model, digest and context on the frozen history. It subtracts the separately
measured schema estimate and rounds the ratio up to a whole percent. It keeps
the original estimate for missing schema data, fewer than 100 usable samples,
ratios above one, unknown deployments and requests outside the observed
size range. The four later obligations reports and new measured batches
remain separate from the fit. Inspect undercounts and maximum errors before
interpreting medians. Refused requests have no provider counter and cannot
establish that a larger request would have fit.

In the matched analysis, each deployment's projection includes a
`refused` section. Only unsent input refusals with a known phase ceiling
and an in-range projection qualify for `withinPhase`. Missing inputs,
unknown deployments and out-of-range estimates stay separate. The
`paddedUndercounts` sensitivity check adds one eighth to the historical
projection, bounded by the original estimate. The `paddedWithinPhase` count also applies that margin to comparable
refusals. Both projections are offline observations. Neither changes admission.

A bound deployment may implement `ILocalPlanningTokenCounter` only with
the exact tokenizer and native renderer. The host passes an isolated copy
of the complete request before admission. A higher exact count can reject
the request. The byte estimate and the lower phase limit still apply.
The optional `localInput` field is separate from native post-dispatch
`input`. Missing local counts remain blank. Timings in `generationNs`
and `prefillNs` are native durations. `outputReserve` is the issued
allowance. Inspect the relay's separate dispatch and refusal journals
before attributing an unsent call.

The [PR 123 evidence](evidence/planner-convergence/mac-incremental-123/README.md)
records the ordinary conditions and separate arithmetic profile. The
reserved bilingual cases live in `LocalReservedWorkflows.json`. Run and
export them separately with the generic flag. Keep both versions sealed
until the production candidate is committed. In the
[second comparison](evidence/planner-convergence/mac-incremental-123/follow-up/README.md)
the four prior cases are public regression controls. The six cases in
`LocalSealedWorkflows.json` form a separate eighth batch. Run the benchmark
DLL with `--check-local-workflow-fixtures` before either series to verify
the feasible witnesses. Keep the report, console and diagnostics for the
eighth batch private until the candidate freeze. Treat these cases as public
after publication.

By default the harness stops at a waiting or terminal state. Business cases always stop there.
Only metadata discovery and the local host agent-name lookup are available.
Amazon and SlimFaas use the benchmark's filtered local MCP catalogs. The
presentation case exercises intent and planning without a DeckCraft CLI.
Keep the qualified DeckCraft binary, review inputs, live observations and
artifact-bound approval as separate prerequisites for delivery. An unexecuted
plan has no independently verified obligations or observed execution time.

Use `--models qwen4:35b-a3b-nvfp4` or `--models qwen3.6:35b` to run a
subset, and `--cold-only` for one trial per case. For a separate experiment,
`--phased` selects off for navigation, low for drafts and local review,
and high for explicit replan and global review on the named-effort
deployment. The Boolean deployment uses off and on for those same groups.
`--thinking` selects low or Boolean true throughout. Native controls must
confirm the exact requested settings. Keep the two experiments separate
from each other and the off baseline. The optional navigation override
is outside the matched phased profile.
The default paired order alternates model order between cases. If running
model batches instead, report the order and possible cache and thermal effects.

## Isolated arithmetic qualification

With explicit authorization for the frozen integer fixtures, add `--verify`.
Use `--off-only` on both native probe commands to restrict reasoning controls
to the disabled profile. Use fresh directories for each experiment.

```sh
for batch in small expanded irregular; do
  git rev-parse HEAD > "$q/$batch.sha"
done
"$q/venv/bin/python" scripts/run-local-ollama.py "$q/small" --stable --cold-only --inspect --verify --cases sum-5
"$q/venv/bin/python" scripts/run-local-ollama.py "$q/expanded" --stable --cold-only --inspect --verify --expanded --cases sum-500
"$q/venv/bin/python" scripts/run-local-ollama.py "$q/irregular" --stable --cold-only --inspect --verify --expanded --cases irregular-20 irregular-100 irregular-500
for batch in small expanded irregular; do
  python3 scripts/prepare-local-ollama.py --records "$q/$batch/records.jsonl"
  python3 scripts/report-local-ollama.py "$q" "$batch" --measured --inspection-counts --output "$q/$batch.csv"
done
```

The optional `--inspect` switch stores private fixture messages, issued schemas
and visible replies only in ignored trial directories under `artifacts`.
Keep these files private. The comparison exporter checks frozen prompt hashes
and unique sessions, then writes trial and request CSVs using named fields.
It expects the two installed baseline deployments and complete local receipts.

To make a comparison with a known build, write the full commit ID beside
each new batch before starting it, for example `git rev-parse HEAD > "$q/ordinary.sha"`.
Build the clean checkout at that revision first. Keep its benchmark binary
unchanged throughout the batch. Export only those batches with
`python3 scripts/report-local-ollama.py "$q" ordinary --measured --output "$q/current.csv"`.
Use separate outputs with `--measured --phased` and `--measured --thinking`
for the respective experiments. Mixed or unexpected efforts fail validation.

For trials collected with `--inspect`, add `--inspection-counts` to the
report command to count selected operation IDs, repeated selections, linked
draft proposals and whitespace in truncated content. For length stops,
`truncatedPeriodicChars` sums terminal runs of at least 32 non-whitespace
Unicode characters repeating a unit of 1–16 characters at least eight times.
It counts a partial final copy. `truncatedMaxDepth` reports the peak
container nesting across truncated responses in the session, ignoring
brackets and braces inside strings. It can expose recursion even when
identifiers change on each level. These offline measures exclude completed
responses and reasoning traces. They cannot authorize cancelling a stream,
accepting a result or retrying a request. The counts contain
no operation IDs or response text. A repeated selection may be deliberate
and does not prove that the argument, origin or invocation is identical.
The separate `equivalentReadCheckpoints` field comes from the planner.
The [matched local report](evidence/planner-convergence/mac-obligations.md)
gives the exact conditions and the offline analysis command.

The calls CSV encodes each component as a pair of serialized bytes and
estimated tokens. Count HTTP attempts separately from admitted decisions.
A `prepared` row records a prospective measurement without a dispatch
or a refusal. Only `rejected_before_dispatch` contributes to refusal totals.
An extra completed attempt can be attributed only when the adjacent request
body is identical and the final reported usage matches. An uncertain
delivery remains blocked. Never redispatch it to fill a report. Count a
confirmed send even when the response has no final usage counters. Leave
those counters blank and label the native totals as lower bounds. Before
resuming, reconcile dispatch order, server counts and retained trial
identities against the frozen manifest. Resume only wholly absent trials.
`callsPerVerifiedTask` is blank for unverified trials. Intent corrections
require a previously rejected source to become indexed with the same
identity and no required diagnostic remaining. A switch to detailed
indexing alone does not count.

The benchmark registers a review provider only for exact synthetic fixtures.
It checks the plan, complete permitted operation shape, graph, compiled
sequence, metadata and public result before issuing an artifact-bound test
receipt through the ordinary approval endpoint. It rechecks the approved
artifact before isolated execution with only the deterministic set executor.
The verifier compares every ordered intermediate result and the caller return.
The local scorer separately checks the observed integer trace and public total.
No production approver or automatic execution setting is installed.

The isolated list verifier pins each original by hash. For each task it
checks the literal seed or exact predecessor, the operation, literal
operand, preserved result and ordered trace against the pinned list.
Changing a sign and negating an operand fails even if the total agrees.
The report separates `structuralMatch` on a retained candidate or plan
from compilation, approval, execution and independent verification.

Only `--expanded --verify` with `sum-500`, `irregular-20`, `irregular-100`
or `irregular-500` selects the
qualification host and relay limits of 512 calls and 5,000 graph nodes.
Ordinary trials retain 64 calls and 300 nodes. Both use the same per-request
admission, financial checks and model confinement. A refused request counts
as a failed trial even if its proposed payload never reached the provider.

## Frozen planning-only holdouts

After the same local-only native checks, use a fresh private batch in the
campaign directory. Keep the same clean Release build throughout. The manifest
and fixture digests are independent of the historical 44 rows.

```sh
git rev-parse HEAD > "$q/holdouts.sha"
"$q/venv/bin/python" scripts/run-local-ollama.py "$q/holdouts" --generic \
  --cases text-copper text-indigo source-mica source-ochre
python3 scripts/prepare-local-ollama.py --generic --records "$q/holdouts/records.jsonl" > "$q/holdouts.json"
python3 scripts/report-local-ollama.py "$q" holdouts --generic --measured --output "$q/holdouts.csv"
```

For the additional composition fixtures, select
`--generic --cases relay-cedar relay-slate relay-amber` in a fresh batch.
Use its own SHA file and include `--generic` in preparation and reporting.
`LocalComposition.json` has a separate pinned digest. Each case offers a
current read, a historical alternative and a second read. The check covers
the original argument, operation order, output dependencies, placement of a
prefix or suffix when requested, and exact public return. A transformation
may be inline or a separate value task. The unchanged-code case requires
exactly two tasks. Sample values stay outside the model conversation.

The host only exposes in-memory metadata for the tool cases. A tool invocation
fails the fixture. The checker compares the retained TaskPlan and public
interface to the frozen request, verifies the artifact and checks the compiled
workflow shape. `independentPlanCheck` is separate from execution verification.
These cases cannot use `--verify`, expanded capacity or phased reasoning.
Preserve incomplete attempts and apply the same uncertain-delivery rule.

The transfer fixtures in `LocalTransfer.json` add two disjoint sets.
Use `dev-*` cases for development and `blind-*` only on a frozen candidate.
Supply individual case names to `--cases`. Both sets follow the same
planning-only restrictions. The pinned catalog seeds determine names and
ordering. They do not seed generation. A counted observation always belongs
to one fresh host session. Keep the launch SHA beside each batch.

## Score local evidence

The driver samples memory automatically. For a manual trial run
`python3 scripts/sample-ollama-macos.py --seconds 3600`
in a separate terminal and redirect its JSON lines to a run-specific local
file. Stop with Ctrl-C at the end of the trial. The final row contains peak
sampled RSS, the raw pressure levels seen and peak system swap usage. The sampler
reads process names and system counters without opening a network connection.
Absence of a server yields null RSS. Summed process RSS can double count shared
pages or miss GPU allocations. Keep the system counters and spot-check Instruments.

Use one JSON object per line for the separate scenario records. Each record copies `case`, `caseHash`, `model`
and `start` from the exact manifest run. Preserve failed attempts. Include the
following fields from the actual run and verifier.

| Fields | Source |
| --- | --- |
| `planGenerated`, `approved`, `executed`, `independentlyVerified` | Explicit Boolean outcomes from distinct lifecycle and verifier events |
| `obligationsSatisfied`, `publicResults`, `tasks`, `corrections`, `rollbacks`, `consultations` | Final plan and durable trace |
| `planningMs`, `executionMs` | Elapsed stage times from monotonic timestamps |
| `peakMemoryBytes`, `memoryPressure`, `swapPeakBytes` | Sample the server and runners, macOS Activity Monitor or Instruments, and `sysctl vm.swapusage` throughout. Record baseline and interval separately. Shared GPU memory can overlap process RSS. |
| `trace`, `total` | Synthetic execution's observed ordered integer results and public integer |
| `calls` | One entry per physical attempt in the two stages, including incomplete responses |

Each call has `stage` equal to `planning` or `execution`. Copy native
`prompt_eval_count`, `prompt_eval_duration`, `eval_count` and `eval_duration`
from the terminal response, in tokens and nanoseconds. Record `firstTokenMs`
at the first nonempty generated token, including thinking, when observable.
Record `schemaValid` from the independent validator, null when no check was
possible, and `truncated` from the terminal status. Leave unavailable counters
null. Separate retry attempts from receipt recovery. Export only these counters
and verified outcomes, never secrets, raw prompts or protected journal payloads.

```sh
python3 scripts/prepare-local-ollama.py --records artifacts/local-planner/observations.jsonl
```

The scorer reports paired identities, missing runs, measured call counts,
median time to first token, sample counts, schema pass fraction and weighted
tokens per second. Missing native usage leaves the aggregate unknown. The
scorer consumes exported evidence. It does not run models or implement the business verifiers. Preserve independent verifier reports and
compare failures, corrections and total elapsed cost across all runs.
