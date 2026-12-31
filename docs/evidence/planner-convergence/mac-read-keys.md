# Selecting read keys and checking the corrected plan

The candidate (`fd8b0365`) matched **52 of 60** plans on the six known
requests. The reference matched 30. Both English requests where the
second service takes the first result unchanged now pass all ten trials
each. The candidate still missed the 90% target. The two French
transformations moved in different directions.

A separate controlled test preserved 30/30 correct plans and fixed
28/40 incorrect plans. One reversed suffix passed incorrectly. An exact
quotation establishes that a passage exists. It cannot establish that the
model interpreted it correctly. Keep final approval and execution controls.

* [Construction trials](mac-read-keys.csv) and [call measurements](mac-read-keys-calls.csv)
  include the exploratory builds and the separate transfer comparison.
* [Review and correction trials](mac-read-keys-repairs.csv) start from
  scripted plans. Only the reviews and their follow-ups use native inference.
* [Ordinary controls](mac-read-keys-controls.csv) and [call measurements](mac-read-keys-controls-calls.csv)
  cover the business requests and the isolated arithmetic control.

## Method and reference

The [previous study](mac-read-chains.md) measured `2a3baac7`.
The original checkout at `3622044e` differs only in documentation.
Use batches `final` and `blindafter` from its
[construction table](mac-read-chains.csv), `follow` from its
[controlled reviews](mac-read-repairs.csv) and `business` and `arith`
from its [controls](mac-read-controls.csv). All six prior chains are
development cases here. No historical run has been relabeled.

Before editing production code, `3a7273c3` fixed a separate set of
three requests in `LocalReadKeys.json` with SHA-256
`3366167b2f5019e62c82809b3d5d026955d3d3de54ffb3ea90ef2ea5cf371806`.
It uses the same production sources as the reference. The candidate
was frozen before evaluating this comparison. Each version has its own
Release benchmark binary and commit sidecar. No case definition,
independent check, monetary control or admission threshold changed.

Use the [local protocol](../../local-ollama-qualification.md) with
Ollama 0.40.26, MLX on loopback, cloud disabled, one model at a time,
32,768 context and thinking off. Both probes checked the installed
digests and effective context, including a forced length stop.

| Model | SHA-256 |
|---|---|
| qwen4:35b-a3b-nvfp4 | `3586b16b4539c00b95fe3314a68008c45077540e0b490edea14495a1c22dcfb0` |
| qwen3.6:35b | `0ce5ff81f9ffdf89dd8192ca7b5d34cefd8996a875b3aaaaafaf5c4813569eba` |

There are five independent cold sessions per model and condition at
temperature 0 and seed 42. A fixed seed still gives different outputs.
Repeated sessions on one request test variability. They do not sample
new tasks. Timing overlaps local tests. All model calls have an ordinary
64-call session budget, 300-node limit, a maximum complete input estimate
of 7,999 and any lower phase ceilings. Estimates include the entire
response schema and envelope. Measured usage comes from terminal
receipts. All MCP cases are planning only.

## Development decisions

The first attempt (`e1cdbe31`, batch `trial`) named the requested
caller return and put the input name near the original. It matched 9/20
plans on the unchanged cases, up from 5/20, but also compiled two
incorrect plans. It consumed 142 calls, 195,762 input and 14,917 output
tokens. Qwen 4 copied the field name as the first value in all ten
drafts. The name occurred in the source, so exact substring validation
alone could not catch this. Nine effective corrections recovered nine
plans. Qwen 3.6 declared a runtime input, which prevented the initial
chain offer. Its first discovery schema then allowed only one operation.
Changing the wording of that offer alone could never fix those sessions.

The next version (`56626ea5`, batch `named`) distinguishes supplied
values and observed data from required caller parameters before tool
selection. The first string value is bound under the actual input name.
The host checks its exact spelling in the original. Prior scalar replies
still use their captured form. Across both models the two English cases
matched 20/20 with all 20 keys correct at draft time. The French prefix
matched 5/10. In all 30 sessions, 25 plans compiled and all 25 matched.
The 193 calls used 211,217 input and 17,969 output tokens.

## Fresh comparison on the six known requests

| Request | Qwen 4 matched / 5 | Qwen 3.6 matched / 5 |
|---|---:|---:|
| relay-amber | 5 → 5 | 0 → 5 |
| chain-dune | 0 → 5 | 0 → 5 |
| relay-cedar | 2 → 5 | 5 → 5 |
| relay-slate | 2 → 5 | 0 → 3 |
| chain-maple | 1 → 1 | 5 → 5 |
| chain-opal | 5 → 3 | 5 → 5 |

| Model | Matched / 30 | Calls | Native input | Native output | Input refusals |
|---|---:|---:|---:|---:|---:|
| Qwen 4 | 15 → 24 | 190 → 197 | 230,885 → 228,608 | 25,936 → 17,003 | 8 → 5 |
| Qwen 3.6 | 15 → 28 | 184 → 180 | 220,064 → 199,544 | 17,572 → 16,697 | 10 → 0 |
| Both / 60 | 30 → 52 | 374 → 377 | 450,949 → 428,152 | 43,508 → 33,700 | 18 → 5 |

The candidate selected the intended pair and the right initial key in
all 60 sessions. In private inspection, 59 of the first drafts also
matched the expected literal sides of the second argument. One effective
correction recovered the other case. All 52 compiled artifacts passed
the frozen check. Global reviews rose from 45 to 56 and nonproductive
calls fell from 123 to 86. Neither build reissued or repeated request
bodies in this comparison. Total estimated input fell from 1,234,810
to 1,117,294. Actual prompt P95 increased slightly.

| Per admitted call, nearest ranks | Reference P50 / P95 / P99 / max | Candidate P50 / P95 / P99 / max |
|---|---|---|
| Complete estimate | 2,795 / 7,166 / 7,859 / 7,974 | 2,686 / 4,372 / 7,859 / 7,974 |
| Schema bytes | 1,743 / 8,259 / 12,963 / 12,963 | 1,706 / 4,542 / 9,905 / 9,907 |
| Native input | 1,173 / 1,932 / 2,731 / 2,787 | 1,141 / 1,959 / 2,669 / 2,710 |
| Native output | 40 / 235 / 321 / 8,192 | 36 / 243 / 290 / 321 |

Four Qwen 4 `chain-maple` and one `chain-opal` session misclassified
an identifier as a recorded task count. Their follow-up evidence
requests could not fit. These were count errors outside the checked
input correction. Two Qwen 3.6 French prefix reviews and one Qwen 4
French suffix review reported empty expected strings despite the
correct binding. The host retained the contradictory reports and stopped.
The Qwen 4 suffix regression remains visible. Both failed sessions had
already selected the correct pair, key and suffix.

Pairing by case, model and repetition gives 27 retained, 25 gained,
three lost and five missed on both builds. Descriptive 95% Wilson
intervals moved from 37.7–62.3% to 75.8–93.1%. Repetitions within a
case are correlated. These intervals describe session outcomes only.
Median planning time was 12,753 → 13,112 ms, first token per call
515 → 513 ms, CPU per trial 4,791 → 4,856 ms and allocations
199.7 → 196.3 MB. Median peak memory was 23.41 → 23.39 GB. No
trial recorded a peak swap increase in this comparison.

## Controlled errors and scoped repair

The A and B protocol starts with five scripted planning replies at zero
native usage. It then forwards the verdict and every admitted follow-up
to the local model. The same correct plans and injected defects are used
for all builds. A repair counts only after a changed plan, another global
review and independent agreement. A wrong approval here means an
incorrect plan reached final review. No execution approval was granted.

| Version | Correct retained | Errors fixed | Wrong plans accepted | Later repairs admitted | Calls | Native input / output |
|---|---:|---:|---:|---:|---:|---:|
| Reference | 30/30 | 15/40 | 1 | 0/7 | 132 | 294,123 / 22,049 |
| `quoted` at `f00a4867` | 30/30 | 25/40 | 1 | 1/7 | 142 | 315,262 / 28,087 |
| `follow` at `fd8b0365` | 30/30 | 28/40 | 1 | 8/8 | 151 | 343,214 / 31,243 |

The intermediate version includes the evidence sharing at `2fb5a096`.
A favorable report on a single checked argument with one original and
no paging must quote a contiguous excerpt and supply both expected
literal strings. The intermediate and selected builds blocked the
unjustified addition that passed once on the reference. Each admitted
one reversed suffix on Qwen 3.6, on the first review of repetition five.
The quotation was genuine. The expected side was wrong. The overall
false acceptance count did **not** improve. No incorrect repaired plan
passed these two batches. Three intermediate reviews stopped at 2,048
tokens. One selected repair stopped at 8,192.

The reference refused later proposals at 8,442–8,875 units. The selected
build admitted 38 first corrections at 7,318–7,624 and eight subsequent
attempts at 6,661–7,969. Six subsequent attempts used the smaller
schema (3,566–3,569 bytes), two used the full 8,259 bytes. Three sessions
with multiple attempts recovered. The total cost grew as more follow-ups
ran. Qwen 4 fixed 13/20 wrong plans, Qwen 3.6 fixed 15/20. The respective
reference counts were 6 and 9. These batches cannot isolate a causal
effect of the smaller schema on the number of successes.

For the longer scripted regression the second request measured 8,031
with shared evidence and the full expression grammar. It fell to 6,468
with a guard comparison on the existing string observation. The first
request remained at 7,203. The fallback runs only before dispatch if
the complete strict request is too large, the consumer has no existing
guard and the only grants are the checked input and its precondition.
The host hashes the full authority before projection. A self-reference
fails the focused schema. Previous and current arguments, findings, the
exact original, both slots and the contract remain visible across restore.

## First transfer test

Both versions were frozen before the first run on these three cases.
The first test used `unseenbase` at `3a7273c3` and `unseen` at `fd8b0365`.
Each cell contains the results of five independent sessions with the
same fresh catalog on both builds.

| Request | Qwen 4 matched | Qwen 3.6 matched | Qwen 4 wrong final plans | Qwen 3.6 wrong final plans |
|---|---:|---:|---:|---:|
| key-willow | 5 → 4 | 0 → 5 | 0 → 0 | 0 → 0 |
| key-flint | 0 → 0 | 0 → 1 | 0 → 0 | 0 → 4 |
| key-fern | 1 → 1 | 4 → 5 | 0 → 0 | 0 → 0 |

| Model | Matched / 15 | Compiled | Calls | Native input | Native output | Input refusals |
|---|---:|---:|---:|---:|---:|---:|
| Qwen 4 | 6 → 5 | 6 → 5 | 119 → 109 | 161,042 → 142,260 | 10,427 → 11,016 | 9 → 9 |
| Qwen 3.6 | 4 → 11 | 4 → 15 | 105 → 90 | 140,611 → 99,368 | 11,338 → 9,286 | 10 → 0 |

Overall, 10/30 → 16/30 matched, with eight gains, two losses and eight
retained successes. The 95% Wilson intervals are 19.2–51.2% and
36.1–69.8%. Estimated input P95 fell from 6,850 to 5,938, above the
target of 5,000. Native input P95 fell from 2,429 to 2,229. Median
planning time rose from 14,882 to 15,953 ms.

The candidate produced 26 linked drafts. All 26 supplied the right key
and literal transformation. Four Qwen 3.6 drafts chose the initial
observation in place of the requested current one. The two services
offered identical port names and types. All four passed review and failed
independent checking. Qwen 4 selected just one operation in four of its
five attempts on that case. Its other attempt stopped on a quotation
mismatch. A length stop on another request had 2,048 output tokens
but just 12 visible characters. No evidence supports treating those
tokens as a visible whitespace run.

These failures moved all three cases into the regression set. Commit
`13383bce` froze two further requests in `LocalReadAlternatives.json`
before the next change, with SHA-256
`c46c365f8ac10e292fe1686d31a72feb42dfe37fef402259dc1b02ca14e4f9c6`.
Both request historical observations in the presence of a current
alternative. Their names, wordings, tool order and contracts differ.

The next trial at `086c8a69` asks the model to compare descriptions for
matching ports. On a multi-read selection it removes repeated IDs and
versions from the interface preview. The exact mapping remains bound
to the existing fingerprint. Descriptions, sources and full argument
and result schemas remain visible. Binding rechecks the fingerprint,
interfaces and permissions. Single selections and older issued menus
still verify their full representation.

## Other controlled observations

On the separate C and D pairs at `fd8b0365`, Qwen 4 retained 9/10
correct plans and recovered 9/20 incorrect ones. One reversed
transformation still compiled incorrectly after repair. Qwen 3.6
retained 10/10 and recovered 2/20 with no incorrect acceptance.
Across 188 native calls, input totaled 466,469 tokens and output
41,104. All 29 second repair attempts fit. Three subsequent repairs
(8,071, 9,025 and 9,114 estimated tokens) and one global review
(12,556) failed admission. Three responses reached the output limit.

The ordinary sum of five control passed all ten isolated executions,
including individual results, using 30 calls and 19,250 input and
2,611 output tokens. None of the 30 business sessions compiled.
The 183 calls consumed 301,524 input and 75,021 output tokens. There
were 17 input refusals and six truncations. Five Qwen 3.6 presentation
drafts reached nested JSON depths between 153 and 833. At `b1861505`
the focused sequence draft stops offering the same wrapper recursively
inside its children. The general construction path still supports nested
controls and explicit continuation.

The repeat used 176 calls, 284,312 input and 63,584 output tokens.
Truncations fell from six to three. Refusals rose from 17 to 18.
Estimated input P95 was 7,560. No plan compiled. Avoiding recursive
wrappers alone did not establish the required behavior.

## Repeating the three transfer requests

In the `distinct` batch at `086c8a69`, 15/30 matched and 15 compiled.
The preceding build produced 16 matches and four incorrect compilations.
Qwen 4 returned four correct plans, all on the same request. It selected
one service on all five `key-flint` trials and hit the evidence limit on
all five `key-fern` trials. Qwen 3.6 returned eleven correct plans. Four
more reached an inconclusive review despite supplying the expected
initial key, services and argument. Fewer incorrect acceptances did
not produce a higher completion rate.

Across 212 calls the two models consumed 261,896 input and 20,858
output tokens. Ten requests failed input admission and one output was
truncated. Estimated input P95 was 6,695. Across the twelve intermediate
batches, 470 distinct sessions produced 2,217 dispatches with 2,217
terminal receipts. The totals were 3,370,339 native input tokens and
371,161 output tokens. These totals include development and controlled
trials and cannot serve as a combined success rate.
