# Binding two reads and repairing the argument

On six two-tool requests the selected build (`2a3baac7`) produced
30 independently matched plans in 60 native sessions. The reference
produced none. The new French suffix accounted for all ten successes
on the two held-out requests. Both models failed the new English case.
This falls short of the 90% composition target.

A separate controlled test retained all 30 correct plans. Of 40 wrong
starting plans, 15 were repaired and one was accepted incorrectly on
the first review. These results do not support automatic approval or a
change in model defaults.

* [Native construction sessions](mac-read-chains.csv) and [request measurements](mac-read-chains-calls.csv)
  include the reference, development trial, selected build and held-out comparisons.
* [Paired review and repair sessions](mac-read-repairs.csv) include two
  early experiments and the rejected shorter review.
* [Business and arithmetic sessions](mac-read-controls.csv) and
  [request measurements](mac-read-controls-calls.csv) use the ordinary limits.

## Comparing actual planning and controlled reviews

All runs used the existing checkout. The production reference is
`2f0a1db1`. The harness at `72283eb8` adds three planning cases and has
identical production sources. It froze `LocalReadChains.json` with SHA-256
`3eac0faf4de351daa1e19da2b82155541e301e8ccd36964114bc1eaa7f755bf1`.
The historical cases and the paired fixtures use the hashes in the
[previous study](mac-read-review.md#method-and-frozen-material).

The [qualification procedure](../../local-ollama-qualification.md)
ran against the local Ollama 0.40.26 MLX backend on loopback with cloud
disabled and one deployment at a time. Both native probes passed, including
a forced length stop. The observed context was 32,768 throughout.
Each comparison uses five fresh cold sessions per model and condition,
temperature 0, seed 42 and thinking off. Results still vary. Repetitions
of the same case measure variability on this machine. Only different tasks
test transfer. Other tests ran concurrently so elapsed times are descriptive.

| Model | SHA-256 |
|---|---|
| qwen4:35b-a3b-nvfp4 | `3586b16b4539c00b95fe3314a68008c45077540e0b490edea14495a1c22dcfb0` |
| qwen3.6:35b | `0ce5ff81f9ffdf89dd8192ca7b5d34cefd8996a875b3aaaaafaf5c4813569eba` |

Keep the ordinary 64-call and 300-node ceilings, 7,999 estimated input
limit and lower phase ceilings. Estimates include the complete serialized
response schema and envelope. Actual input and output come from native
usage receipts. Percentiles use nearest ranks on admitted calls.
Independent agreement means the generated artifact passed the frozen
plan check after review and compilation. All MCP cases were planning only.
No business action was approved or executed.

To reproduce the native construction comparison, build the benchmark in
Release at the indicated commit and save the commit SHA beside each batch.
Use a fresh private destination under `artifacts` with the two probe files.
Follow the setup and environment controls in the qualification procedure.
The control uses `before` for the three relay cases and `prior` for
`chain-maple`. Run the latter with the new harness. Keep `chain-opal` and
`chain-dune` separate until after selection.

```sh
git rev-parse HEAD > "$q/$batch.sha"
"$py" scripts/run-local-ollama.py "$q/$batch" --stable --cold-only --generic \
  --cases relay-cedar relay-slate relay-amber chain-maple
python3 scripts/report-local-ollama.py "$q" "$batch" --measured --generic \
  --output "$q/$batch.csv"
```

Private diagnostic inspection was enabled for development. It does not
change requests. The published exports exclude private messages, raw
responses, session IDs, credentials and dispatch hashes. Historical missing
receipts remain unresolved. Their request bodies were excluded from replay.

### Native construction during development

The model chooses the operations and first key, then supplies both literal
sides of the required observation. The host checks both contracts and builds
the normal direct reference or ordered concatenation. The first result
cannot disappear into a literal-only argument. An unsuitable selection
can still be abandoned. The review independently derives the requested
strings and checks the actual result path. The model can still omit or
misplace a literal or choose the wrong operation.

The initial development comparison at `f069619a` includes the first
evidence compaction at `42beb486`. It isolates the change from subsequent
repair and review experiments. Counts include stopped trials.

| Model | Matched plans / 20 | Calls | Native input | Native output | Input refusals |
|---|---:|---:|---:|---:|---:|
| Qwen 4 | 0 → 9 | 200 → 131 | 355,345 → 157,892 | 15,136 → 10,920 | 15 → 9 |
| Qwen 3.6 | 0 → 10 | 114 → 125 | 144,833 → 148,364 | 23,720 → 11,929 | 12 → 5 |

On Qwen 3.6, the five French prefix reports contradicted the correct
argument. The host retained the reports and stopped. On Qwen 4 the
five historical suffix trials reached repair, then exhausted input space.
On one such attempt the model supplied the same input twice and tried
to use a text observation as a Boolean guard.

### Fresh native comparison after selection

The `final` batch uses `2a3baac7`. All 40 trials start with the user's
request and the available catalog. All model calls are native. Each cell
contains five trials. The four development cases compare one unchanged
argument, an English suffix and two different prefixes.

| Case | Qwen 4 matched | Qwen 3.6 matched | Qwen 4 calls | Qwen 3.6 calls |
|---|---:|---:|---:|---:|
| relay-amber | 0 → 5 | 0 → 0 | 54 → 30 | 33 → 34 |
| relay-cedar | 0 → 2 | 0 → 5 | 27 → 40 | 27 → 30 |
| relay-slate | 0 → 2 | 0 → 0 | 58 → 30 | 29 → 30 |
| chain-maple | 0 → 1 | 0 → 5 | 61 → 30 | 25 → 30 |

| Model | Matched | Calls | Native input | Native output | Input refusals |
|---|---:|---:|---:|---:|---:|
| Qwen 4 | 0/20 → 10/20 | 200 → 130 | 355,345 → 161,196 | 15,136 → 19,007 | 15 → 5 |
| Qwen 3.6 | 0/20 → 10/20 | 114 → 124 | 144,833 → 148,642 | 23,720 → 11,614 | 12 → 5 |
| Both | 0/40 → 20/40 | 314 → 254 | 500,178 → 309,838 | 38,856 → 30,621 | 27 → 10 |

Global reviews rose from 4 to 35. Nonproductive calls fell from 218 to
78. The host logged four effective corrections. Both builds had zero
consecutive repeated bodies and zero reissues in this comparison.
Qwen 4 spent more output tokens. One failed correction repeated a
two-character sequence until its 8,192-token limit. There was no
whitespace run in that response. The terminal receipt supplied the usage.
The planner rejected it and made no uncertain retry. The reference
also includes a length stop, on Qwen 3.6. No incomplete response counts
as a plan.

| Per admitted call | Reference P50 / P95 / P99 / max | Selected P50 / P95 / P99 / max |
|---|---|---|
| Full input estimate | 4,052 / 7,938 / 7,989 / 7,999 | 2,763 / 7,702 / 7,971 / 7,974 |
| Response schema bytes | 4,538 / 13,267 / 14,997 / 15,384 | 1,743 / 8,259 / 11,395 / 11,395 |
| Native input | 1,328 / 3,417 / 3,597 / 4,085 | 1,168 / 2,500 / 2,760 / 2,787 |
| Native output | 40 / 274 / 712 / 8,192 | 31 / 226 / 306 / 8,192 |
| First token, ms | 663 / 3,526 / 3,922 / 4,276 | 492 / 3,286 / 3,488 / 3,652 |

Draft calls fell from 134 to 84. Their median complete input estimate
fell from 7,062 to 2,709 and their median schema from 9,961 to 1,807
bytes. The selected build spent 823,184 estimated units overall versus
1,462,374. It missed the 5,000 P95 target. Compared with the initial
binding change alone, the full version had one additional success and
used more tokens. These samples do not establish an additional gain in
native completion from the repair changes. The controlled repairs show
where a real recovery was possible.

Qwen 3.6 still blocked all five correct French prefix bindings with
contradictory reviews. On the unchanged argument it hit four input
ceilings and one contract limit. Qwen 4 exhausted evidence on four
English prefix trials. Three French prefix reviews were inconclusive.
The historical suffix had one inconclusive review, one length stop and
one input refusal. None of the 20 compiled plans failed the independent
check in this batch.

## Unused bilingual cases after the freeze

The two new cases were kept out of development until production commit
`2a3baac7` was frozen. Both builds use the same test definitions. The
new catalogs change the operation names, identifiers and argument names.
No further tuning used these results.

| Case and model | Matched / 5 | Calls | Native input | Native output |
|---|---:|---:|---:|---:|
| French suffix, Qwen 4 | 0 → 5 | 39 → 30 | 64,922 → 33,601 | 2,742 → 2,782 |
| French suffix, Qwen 3.6 | 0 → 5 | 22 → 30 | 23,689 → 33,309 | 8,820 → 2,728 |
| English unchanged, Qwen 4 | 0 → 0 | 54 → 30 | 97,798 → 36,088 | 3,870 → 4,147 |
| English unchanged, Qwen 3.6 | 0 → 0 | 30 → 30 | 38,070 → 38,113 | 3,289 → 3,230 |

The ten new successes are all on `chain-opal`. Both models failed all
ten `chain-dune` trials. Qwen 3.6 selected only the first operation and
hit the contract limit in each trial. Qwen 4 selected both operations
and supplied an ungrounded first lookup key. Three sessions hit the input
ceiling and two ended with unsatisfied contracts. No incorrect artifact
passed final review on these independent cases. Two new tasks cannot
establish a population success rate.

Across all six cases the matched plans rose from 0 to 30 of 60. Calls
fell from 459 to 374. Native input fell from 724,657 to 450,949, output
from 57,577 to 43,508, input refusals from 44 to 18 and length stops
from four to one. The P95 complete estimate moved from 7,938 to 7,166.
The maximum moved from 7,999 to 7,974. The P95 measured input moved
from 3,444 to 1,932 tokens. The P95 schema moved from 13,263 to 8,259
bytes. Execution remains outside these six tests.

## Can a review finding lead to a correct repair?

The [controlled review export](mac-read-repairs.csv) covers 200 sessions.
Follow [the paired protocol](../../local-ollama-qualification.md#following-a-scoped-correction)
with `--follow`. The first five replies construct each frozen variant
through the ordinary planner. They contribute no native tokens. The
first verdict and all admitted follow-ups use Ollama. On A the variants
are a correct suffix, a reversed suffix and a missing suffix. B adds
a correct unchanged argument, an unjustified addition, a correct pair
of surrounding literals and the reversed pair. These are development
cases. No expected answer is supplied to the model.

The [previous study](mac-read-review.md#accounting-across-the-paired-sets)
had 57 refusals across A through D. The comparable A and B records at
`3e1b3d53` contain 32 proposed repairs. None passed admission. The
estimates ranged from 8,373 to 8,815 units. The previous mode forwards
only the first verdict, so it cannot measure the quality of an admitted
correction. Re-exporting the original 70 records with the updated
default driver reproduced the original CSV byte for byte.

| Batch | Code | Sets | Correct retained | Incorrect starting plans repaired | Incorrect final approvals | Native calls | Input | Output |
|---|---|---|---:|---:|---:|---:|---:|---:|
| probe | `42beb486` | A | 10/10 | 2/20 | 0 | 47 | 102,700 | 7,576 |
| corrected | `cdde9208` | A | 10/10 | 5/20 | 3 | 53 | 117,129 | 8,707 |
| judge | `448acd50` | A and B | 13/30 | 4/40 | 1 | 101 | 182,342 | 24,042 |
| follow | `2a3baac7` | A and B | 30/30 | 15/40 | 1 | 132 | 294,123 | 22,049 |

The first compaction shared exact repeated fields and preserved the
diagnostic, original clauses, unchanged arguments, contracts, retrieval
links and typed grants. It admitted 15 first repairs. Thirteen subsequent
attempts exceeded the ceiling. The next experiment reduced duplicate
checkpoint previews and distinguished an input replacement from an
independent guard. Enforcing only the input name and count still allowed
a literal instead of the observed result. Three Qwen 3.6 repairs broke
the dependency. With no remaining link to compare, the next verdict
accepted those incorrect plans.

The selected change binds the argument edit to the source and port of
the checked link on the same candidate. It applies to a whole-list slot
for a single required read input with one observed result. The reply
specifies the exact input name and both literal sides. The planner builds
the normal expression locally, keeps the raw proposal, revalidates the
candidate and reviews the actual link again. The guard remains a separate
slot. The tests reject a guessed literal, a repeated input, a different
name, a stale port and a changed contract. They restore a pending
correction, verify its scope and check both actual mock invocations.
This narrow edit cannot switch producers. Changing the selected
producer requires a separate authorized revision.

The shorter review tried in `2c5a6ecb` and tested with the repaired
binding in `448acd50` was removed. It lost 17 positive controls,
accepted one reversal and produced three length stops. The full
review retained every correct control in this sample.

| Selected model | Correct retained | Repairs independently verified | First repairs admitted | Later refusals | Effective corrections | Wrong approvals | Native calls | Input / output |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Qwen 4 | 15/15 | 6/20 | 20/20 | 4 | 15 | 0 | 70 | 158,541 / 11,476 |
| Qwen 3.6 | 15/15 | 9/20 | 14/14 | 3 | 13 | 1 | 62 | 135,582 / 10,573 |

The selected 34 first corrections measured 7,680 to 7,955. Seven
follow-ups were refused before dispatch. Across 28 effective changes,
15 plans passed independent verification. Five contradictory favorable
reports on reversals stopped Qwen 3.6 without a repair. In the remaining
negative case it accepted an extra literal on the **first** review of
`audit-violet`. The independent check rejected the plan. There was no
false approval after a repair on the selected build in this sample.
An unchanged review policy and variable responses preclude attributing
the difference between one and two first-review errors to a better judge.

## Scaling to 500 declarations

The Release filter `DisplayName~500|FullyQualifiedName~IndependentReadsWithRepair`
passed 38 tests. This is scripted evidence. No 500-task native success rate
can be inferred. The ordinary session limits still prevent a 500-node
workflow. The test-specific capacity was confined to the harness.

Every checked direct link retains its number, both task IDs, the port and
the argument. A page carries these as rows and keeps named fields on other
links, including support from outside the page. A size estimate guides the
next split. Every proposed span is measured separately with its complete
schema. The receipt resumes from the precise prior boundary. A shorter page
cannot remove a mandatory comparison.

The preassembled compact read tests process every intermediate receipt.
Every run covers all 499 adjacent dependencies with the actual producer and
consumer IDs. The last measurement includes composition and stops before
accepting that final verdict. The previous projection is reproduced before
the two pagination changes at `e70c3515` and `0b9989b4`.

| Distinct tools | Stage | Pages | Total estimated input | P50 | P95 | P99 | Max | Final page |
|---:|---|---:|---:|---:|---:|---:|---:|---:|
| 1 | Reference | 13 | 96,913 | 7,568 | 7,569 | 7,569 | 7,569 | 6,971 |
| 1 | Rows only | 12 | 72,977 | 5,951 | 7,459 | 7,459 | 7,459 | 7,459 |
| 1 | Selected | 8 | 57,706 | 7,604 | 7,717 | 7,717 | 7,717 | 4,686 |
| 500 | Reference | 50 | 374,371 | 7,496 | 7,496 | 7,839 | 7,839 | 7,839 |
| 500 | Rows only | 50 | 355,124 | 7,109 | 7,109 | 7,453 | 7,453 | 7,453 |
| 500 | Selected | 46 | 338,832 | 7,415 | 7,415 | 7,720 | 7,720 | 4,598 |

The first checked span covers 72 tasks for a single repeated contract
and 14 with 500 distinct contracts. The 20, 50 and 100 contract cases
each cover 15 tasks. Their complete first requests measure 7,999, 7,998
and 7,989 units respectively. Packing more actions moves some individual
pages closer to the ceiling.

Separate construction tests cover nine 500-task traces. All nine pass their
scripted checks without admission failures. Three contain an accepted
correction. The following measurements count issued requests. Original
state restoration and linked composition do not require a separate model
call for each mechanical step.

| Phase | Calls | P50 | P95 | P99 | Maximum |
|---|---:|---:|---:|---:|---:|
| Selection | 55 | 3,388 | 3,389 | 3,389 | 3,389 |
| Draft | 608 | 5,088 | 7,406 | 7,406 | 7,828 |
| Local review | 58 | 3,247 | 6,870 | 7,050 | 7,050 |
| Global review | 39 | 7,065 | 7,529 | 7,529 | 7,529 |
| Correction | 3 | 6,434 | 6,482 | 6,482 | 6,482 |

In the separate fresh discovery trace the 72 calls include intent (3,324),
selection (2,392), implementation (3,958), two discovery calls (peak 3,913),
63 drafts (peak 7,615) and four global reviews (peak 7,367).
The 500-distinct-reader trace takes 175 calls. Two unfamiliar catalog
seeds, 79379 and 37813, peak at 7,898 each. None of these totals is a
promise of native completion within 64 calls.

## Business and arithmetic controls

After freezing, run separate ordinary batches at the selected version.
Only the isolated `sum-5` control uses approval and execution.

```sh
git rev-parse HEAD > "$q/arith.sha"
git rev-parse HEAD > "$q/business.sha"
"$py" scripts/run-local-ollama.py "$q/arith" --stable --cold-only --verify --cases sum-5
"$py" scripts/run-local-ollama.py "$q/business" --stable --cold-only --cases amazon deckcraft code-local
python3 scripts/report-local-ollama.py "$q" arith business --measured --output "$q/controls.csv"
```

| Case | Qwen 4 plans / 5 | Qwen 3.6 plans / 5 | Calls | Native input | Native output |
|---|---:|---:|---:|---:|---:|
| Amazon | 0 | 0 | 93 | 165,812 | 11,599 |
| DeckCraft | 0 | 0 | 33 | 47,315 | 47,412 |
| SlimFaas / code-local | 0 | 0 | 62 | 111,288 | 15,029 |
| Five synthetic additions | 5 | 5 | 30 | 19,292 | 2,490 |

All ten arithmetic artifacts passed independent verification after
isolated execution. No execution model call was required. The 30
business sessions produced 25 stops and five clarification requests.
There were no business approvals, executions or verified deliveries.

* Amazon had six stops for lack of repair progress, two exhausted
  correction allowances, one input limit and one contract limit.
* DeckCraft accounted for four clarification requests and one input
  limit on Qwen 4. All five Qwen 3.6 runs reached the output ceiling.
* SlimFaas reached the input ceiling on every Qwen 3.6 run. Qwen 4
  produced one clarification and four stops, with one each for input
  length, output length, failed progress and contract limits.

There were 12 input refusals and six length stops on these business
requests. The maximum admitted estimate was 7,994. This is a new cold
control against the [historical failures](mac-ollama.md). No improvement
in business completion was demonstrated.

## Audit

All 400 protected session identities were distinct. The 1,640 native
planning sends reconciled one to one with terminal receipts, including
14 truncated generations. Known native planning usage was 2,521,863
input and 262,838 output tokens. These totals include rejected experiments
and exclude native capability probes and the zero-usage scripted replies.
Every admission respected its captured phase ceiling and the strict
7,999 limit. The only model endpoint was the local relay to Ollama.
External model fees for these runs were €0. Local electricity and machine
time are outside that figure.

To regenerate the two construction exports, pass
`before prior trial final blindbefore blindafter` to the measured generic
report in that order. For the paired export, concatenate the four audited
`--follow` exports in table order, prefixing each record with its batch
and commit from the SHA sidecar. The review driver and its checks were
added at `a8d22f94`, updated for both binding forms at `f069619a` and
extended with the offline reconciliation at `83cd2b60`.

## Verification and remaining work

The selected build passed Release compilation with warnings treated as
errors, 11,394 tests in 33 assemblies and the Apple Silicon Native AOT
smoke. Fifteen tests were skipped across shell, DeckCraft CLI, local SDK and live provider tests. Planning passed 4,254, Agent.Server
3,115, AI.Core 429 and persistence 44. Both Python suites passed
(29 local Ollama tests and 23 qualification tests). Release packaging
produced the planning NuGet package. The 38 targeted scale tests overlap
the full suite.

Using `dotnet run --file scripts/measure-planner-source.cs` on the
reference and selected sources yields the following results. The compact
subset uses the existing file prefix. Decision nodes are the script's
Roslyn syntax count.

| Scope | Nonblank source lines | Methods | Decision nodes |
|---|---:|---:|---:|
| Planning | 32,005 → 32,183 | 1,406 → 1,410 | 16,231 → 16,338 |
| Compact construction files | 11,490 → 11,596 | 493 → 495 | 5,511 → 5,570 |

The request grammar stops asking for a predetermined reference and
reuses the two-string schema and expression builder. Unrelated iteration
guidance and duplicate evidence were removed from the affected requests.
The source grew, chiefly for sharing repair evidence, reconstructing
checked rows and preserving observations. Production code has no fixture,
language, registry, tag or expected-answer lookup. All operations still
use the same TaskPlan compiler, validation, checkpoint and review paths.

1. Improve discovery and exact initial-key selection on the unchanged
   case. Distinguish incomplete selection from incorrect value binding.
2. Test independent extraction of required literals on new contrasts.
   Address both the unjustified addition and contradictory positive
   reports without trusting prose or skipping a check.
3. Reduce the size of rejected-edit follow-ups. Keep the failed edit,
   diagnostics, original, contracts, grants and actual argument visible.
   Measure repeated non-whitespace output separately from formatting.
4. Repeat independent checks on different workflows before any deployment
   decision. These cold fixed-seed trials do not cover additional
   temperatures, warm starts, other reasoning modes or native long
   arithmetic runs. See the [earlier broader qualification](mac-generic.md).
