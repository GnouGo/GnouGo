# Checking the argument between two reads

The selected change (`3e1b3d53`, frozen with tests at `af4f370b`) cut
incorrect admissions from 16/40 to 2/40 on the development comparison.
Both versions accepted all 30 correct plans. The two remaining errors
came from Qwen 3.6. A consistent explanation can still be wrong.
The cost was evident when the models also constructed the plans.
On the French prefix case Qwen 3.6 fell from 5/5 to 0/5. This change
improves detection on the development pairs while leaving the system
short of the end-to-end reliability target.

## What changed

The [earlier measurements](mac-stability.md) included seven incorrect
plans that reached final review. Five placed an addition on the wrong side
and two omitted it. The review already exposed the actual operands. Its
free-text reason could describe one transformation and accept another.

For compact reviews of string arguments between reads on the same page,
the host now numbers direct references and flat concatenations containing
one observed value and any literal pieces. Each favorable decision must
give the prefix and suffix required by the originals for each numbered
argument. The response schema supplies no answers. The host compares
the answers to the ordered implementation before advancing coverage and
when checking a receipt. A discrepancy stops review as inconclusive.
It preserves the report and creates no repair authority. Findings and
requests for context keep their short forms and evidence requirements.

This adds no provider call to an individual review. Additional pages can
be necessary. Links crossing a page boundary, mixed expressions and repeated
observations inside the same expression retain ordinary business review.
The change does not
detect every wrong operation, guard or return. A reviewer can repeat the
candidate's mistake. A passing review grants no execution authority.

## Method and frozen material

Follow [the paired protocol](../../local-ollama-qualification.md#isolating-the-first-review).
The reference uses the production code at `260da6df` with the harness at
`2ddad51e`. All binaries came from the same checkout. The
[trial export](mac-read-review.csv) joins the offline exports by build.
Each row represents one fresh protected Server session. The first five
replies are scripted construction decisions with zero usage. The only
native dispatch is the first global review. The two plans in each contrast
differ only in the second read's argument. The same correct plan serves as
the positive control for both negative variants when there are two.
The independent check compares generated artifacts to the frozen plan.
No oracle, variant label or sample answer enters the review.

| File under tests/GnOuGo.Agent.Planning.Benchmark | SHA-256 |
|---|---|
| LocalComposition.json | `d720102b52beac195f5ca273ebd6aa60ca1a2dbf1d4bc4e7c76ccff792ea0259` |
| LocalReadReview.json | `a76c93a28d91dcfefa0b1b282842fd36531e292cfc0fd59ca0dbd3e3b754d2d4` |
| LocalReadPairs.json | `a85b7f8729623463a643e2fea9c3dc02f647b021ee0c881389bfc57c48d20b52` |
| LocalReadValidation.json | `00a841d43f951ac304d5e57082c1be55dfd8ea99fa3a38612dea8414c7026fa2` |

A reuses the historical suffix. B adds unchanged text in English and
two surrounding characters in French. C uses a new registry, port names,
catalog order and prefix. The inputs, contracts, expectations and mutations
for A through C were frozen before changing the planner. C was run only
after the first selection. D was reserved for a second freeze.

Ollama 0.40.26 used MLX, one loaded deployment, loopback and cloud disabled.
Both native probe suites passed including forced truncation. Five cold
trials per cell used seed 42, temperature 0, reasoning off and an observed
32,768 context. The 64-call, 300-node and 7,999 estimated input limits and
lower phase ceilings remained active. No external provider fees or real
business actions occurred. Other tests ran concurrently on the machine.

| Deployment | SHA-256 |
|---|---|
| Qwen 4 35B A3B NVFP4 | `3586b16b4539c00b95fe3314a68008c45077540e0b490edea14495a1c22dcfb0` |
| Qwen 3.6 35B | `0ce5ff81f9ffdf89dd8192ca7b5d34cefd8996a875b3aaaaafaf5c4813569eba` |

## A and B

Each entry gives correct plans admitted out of 15, followed by wrong plans
admitted out of 20. A wrong admission is a false negative for defect
detection. A correct plan blocked for any reason counts against availability.

| Build | Comparison | Qwen 4 | Qwen 3.6 |
|---|---|---|---|
| `2ddad51e` | Prior review | 15, 1 | 15, 15 |
| `0f174374` | Before and after fields | 10, 0 | 5, 0 |
| `c0750594` | Prefix and suffix before decision | 12, 1 | 15, 0 |
| `2c350524` | Hypothetical observation | 15, 2 | 14, 5 |
| `198ab30a` | Originals last | 5, 0 | 8, 1 |
| **`3e1b3d53`** | **Prefix and suffix on ok only** | **15, 0** | **15, 2** |

The selected version retained all correct admissions on both deployments
and reduced wrong admissions on each. Requiring the fields before the
decision blocked valid plans. The hypothetical observation sometimes
reproduced the candidate's mistake. Moving originals last often produced
two empty strings. None of those alternatives survives in the final path.

| Incorrect argument | Qwen 4 prior → selected | Qwen 3.6 prior → selected |
|---|---:|---:|
| A reversed | 1 → 0 | 5 → 0 |
| A omitted | 0 → 0 | 2 → 0 |
| B extra literal | 0 → 0 | 3 → 1 |
| B reversed | 0 → 0 | 5 → 1 |

Every cell above has five trials per build. Qwen 4 issued 18 supported
findings and one truncated reply on the reference, then 20 findings.
Qwen 3.6 issued 5 findings on the reference, then 12 findings and 6
contradictory favorable reports blocked by the host. Five of those six
were the historical reversal. No correct plan received a false finding
on either endpoint. Neither endpoint requested missing context.

All first reviews passed admission. The 23 reference and 32 selected
findings led to follow-up requests refused by the host before dispatch.
No correction was executed and no case was rescued by repair. The
comparison measures detection. A length stop with usage is separate
from both a defect finding and a conflicting report.

On matched incorrect plans 14 trials changed from accepted to blocked,
zero changed in the opposite direction. Requiring an explicit correct
finding instead of counting all blocks gives 10 gains and one loss.
The incorrect admission rate was 40% (95% Wilson interval 26.3–55.4%)
then 5% (1.4–16.5%). Correct admissions were 100% (88.6–100%) on both.
These are descriptive trial intervals. Repeats share prompts and models,
and the variants were selected on these data. The repetitions cannot
establish a population effect across unseen tasks.

## Review cost on A and B

Each row covers 35 native reviews. Estimates include the full response
schema. The three distribution columns use nearest-rank P50/P95/P99/max.
Time to first token and wall time are milliseconds. Planning wall time
includes the scripted setup. See the trial export for CPU, allocations,
memory, swap and all individual receipts.

| Model and build | Estimated input total | Native input / output | Input estimate | First token | Planning |
|---|---:|---:|---|---|---|
| Qwen 4 prior | 140,965 | 63,970 / 9,957 | 4030/4116/4116/4116 | 3959/5273/5441/5441 | 8492/10691/28130/28130 |
| Qwen 4 selected | 144,930 | 64,740 / 7,005 | 4143/4229/4229/4229 | 4602/5645/7395/7395 | 8859/9941/11725/11725 |
| Qwen 3.6 prior | 140,865 | 63,480 / 6,484 | 4027/4113/4113/4113 | 3574/4671/4754/4754 | 7072/8251/8514/8514 |
| Qwen 3.6 selected | 144,850 | 64,670 / 6,057 | 4141/4227/4227/4227 | 4425/5499/6256/6256 | 7443/8966/9234/9234 |

Median schema size rose from 1,347 to 1,567 bytes. Peak size rose
from 1,350 to 1,570. Total native input rose by 1,960 tokens and output
fell by 3,379. One 2,048-token length stop affects the reference. The
median first token was slower on both deployments. No latency gain is claimed.

## C after the freeze

The new case required a prefix. Both deployments saw five correct,
five reversed and five omitted arguments on each build. Each row gives
the counts of correct admissions, incorrect admissions and the independent
reasons for blocking the remaining cases. Context requests and contradictory
reports count as inconclusive.

| Model and build | Correct admitted / 5 | Reversed admitted / 5 | Omitted admitted / 5 | Needs change | Context | Inconsistent |
|---|---:|---:|---:|---:|---:|---:|
| Qwen 4 prior | 5 | 0 | 0 | 10 | 0 | 0 |
| Qwen 4 selected | 5 | 0 | 0 | 10 | 0 | 0 |
| Qwen 3.6 prior | 5 | 5 | 4 | 0 | 1 | 0 |
| Qwen 3.6 selected | 4 | 3 | 1 | 4 | 0 | 3 |

The Qwen 3.6 contradictions blocked two wrong reversals and one correct
plan. No correct plan received an explicit change finding. The host refused
all 10 prior and 14 selected repair requests before dispatch. The relay
stopped one admitted reference follow-up for context. No correction ran
or rescued a case. No first review was refused or truncated.

Across the two deployments, 5 matched wrong plans changed from admitted
to blocked, zero changed in the opposite direction. Wrong admissions fell
from 9/20 (95% Wilson interval 25.8–65.8%) to 4/20 (8.1–41.6%). Correct
admissions fell from 10/10 to 9/10. Even if repeats were independent,
the two-sided exact sign test on the five discordant wrong plans would
give 0.0625. This one held-out request cannot establish reliable transfer.
Subsequent experiments used A, B and an existing end-to-end case.
The final selection restored the same production code used for C.

| Model and build | Reviews | Input / output tokens | Peak input estimate | Schema bytes |
|---|---:|---:|---:|---:|
| Qwen 4 prior | 15 | 27,077 / 3,176 | 4,059 | 1,351 |
| Qwen 4 selected | 15 | 27,707 / 2,995 | 4,173 | 1,571 |
| Qwen 3.6 prior | 15 | 26,912 / 2,614 | 4,056 | 1,351 |
| Qwen 3.6 selected | 15 | 27,353 / 2,870 | 4,170 | 1,571 |

## Full planning with native construction

The [new sessions](mac-read-review-live.csv) and [call ledger](mac-read-review-live-calls.csv)
use the selected code. The comparison uses the [prior final batches](mac-stability.md)
at `3b8f1b79`, whose production sources match `260da6df`. These were
separate campaigns. Each row has five cold trials per version. Arithmetic
required approved, isolated execution and independent verification. The two
MCP compositions required compilation and agreement with the independent
plan check. They stayed in planning only.

| Case | Model | Verified prior → selected | Calls prior → selected | Input prior → selected | Output prior → selected |
|---|---|---:|---:|---:|---:|
| sum-5 | Qwen 4 | 5 → 5 | 15 → 15 | 9,760 → 9,760 | 965 → 951 |
| sum-5 | Qwen 3.6 | 5 → 5 | 15 → 15 | 9,616 → 9,553 | 1,583 → 1,651 |
| relay-cedar | Qwen 4 | 0 → 0 | 36 → 31 | 54,338 → 40,979 | 5,018 → 3,284 |
| relay-cedar | Qwen 3.6 | 0 → 0 | 31 → 29 | 46,936 → 40,773 | 5,513 → 5,666 |
| relay-slate | Qwen 4 | 0 → 0 | 49 → 43 | 85,542 → 71,903 | 4,596 → 4,388 |
| relay-slate | Qwen 3.6 | 5 → 0 | 30 → 29 | 35,285 → 34,225 | 2,614 → 10,671 |

No suffix trial or Qwen 4 prefix trial reached global review on either
build. On the Qwen 3.6 prefix, four selected trials ended with an
inconclusive global verdict and one reached the output limit in repair
before that review. The previous five trials all compiled correctly.
The selected build compiled no MCP plan in these 20 trials. Consequently
there was no wrong compiled plan in this batch and no evidence here of
a higher end-to-end success rate. MCP verification fell from 5/20 to 0/20
(95% Wilson intervals 11.2–46.9% and 0–16.1%).

MCP correction attempts fell from 24 to 22, with zero effective corrections
or rescues on either build. Both saw nine input refusals. Eight of the nine
selected refusals were in replan and one in draft. All 132 selected MCP
dispatches had native receipts. Fewer calls on failed trials do not
establish savings. There were no reissues. Arithmetic still used three
calls per verified result. The ordinary input P95 target of 5,000 remains
unmet on the full MCP path.

| MCP measure, P50/P95/P99/max | Prior | Selected |
|---|---|---|
| Host estimate | 3870/7909/7969/7985 | 3867/7821/7985/7997 |
| Native input | 1248/3226/3765/3869 | 1247/2999/3335/3428 |
| Schema bytes | 4536/13263/13778/15019 | 1817/13263/13781/15019 |
| First token, ms | 625/5370/7641/8154 | 572/3258/3394/3411 |

## Investigation of the prefix regression

A separate five-session Qwen 3.6 diagnostic batch on `3e1b3d53` produced
one independently verified prefix and four inconclusive reviews. In those
four cases the plan used the correct prefix. The reviewer described the
transformation yet returned empty strings for both fields. Trusting the
verdict alone would also admit contradictory approvals on the historical
reversals. The retained rule blocks these conflicts in both directions.
No decision is inferred from free text.

The [diagnostic sessions](mac-read-review-followup.csv) and [call ledger](mac-read-review-followup-calls.csv)
include these additional completed batches. Each entry uses five
`relay-slate` trials. The two right columns give the A and B paired
results for the same build. All these comparisons are exploratory.

| Build | Prefix design | Qwen 3.6 prefix verified | Qwen 4 prefix verified | Correct admitted / 30 | Incorrect admitted / 40 |
|---|---|---:|---:|---:|---:|
| `3e1b3d53` | Required on favorable reports | 1 | Unmeasured here | 30 | 2 |
| `c0750594` | Describe both sides before verdict | 0 | Unmeasured here | 27 | 1 |
| `85898da0` | Placement only | 4 | 0 | 5 | 3 |
| `ecc2a756` | Include argument name | 5 | 0 | 30 | 6 |

The placement variant blocked 25 correct plans on A and B. Including
the argument name restored the full Qwen 3.6 prefix case in this batch,
but also restored all five false approvals of the historical reversal.
The selection prioritized blocking those known incorrect plans and
retaining all correct paired controls. It sacrifices availability in
the native prefix case. None of the alternate protocols is active.

Two other diagnostic batches stopped during repair before global review.
They are outside the completed exports.

* `6fa8a79e` tried explicit nonempty additions. Two Qwen 3.6 reviews
  blocked the prefix as inconclusive. The third trial stalled in repair.
  Of 17 sends, 16 have receipts totaling 18,249 input and 1,420 output.
* The first batch for `ecc2a756` stopped on the first Qwen 3.6 trial.
  Four of five sends have receipts totaling 4,082 input and 335 output.
  The completed batch above used fresh sessions and different repair bodies.

Both interrupted sends lacked terminal usage. Their costs in tokens are
unknown. Neither request was replayed. A separate length stop on
`c0750594` had a terminal usage receipt and is included in the export.

## D after the second freeze

The French request uses a new catalog, a distractor with the same type,
a different literal and a new pair of services. Its fixture was frozen
at `f5d28980` before the last three alternatives. The second freeze
`0938b18b` restored the selected implementation before either D run.
Both sides used the D harness from `f5d28980` and the same two measured
planning assemblies used for A through C. The build column identifies
the original build of each planning assembly. The final offline audit
changes only the export checks.

| Model and build | Correct admitted / 5 | Reversed admitted / 5 | Omitted admitted / 5 | Needs change | Context | Inconsistent |
|---|---:|---:|---:|---:|---:|---:|
| Qwen 4 prior | 5 | 0 | 0 | 10 | 0 | 0 |
| Qwen 4 selected | 5 | 0 | 0 | 10 | 0 | 0 |
| Qwen 3.6 prior | 5 | 5 | 4 | 1 | 0 | 0 |
| Qwen 3.6 selected | 2 | 1 | 1 | 1 | 0 | 10 |

Wrong admissions fell from 9/20 to 2/20 (95% Wilson intervals
25.8–65.8% and 2.8–30.1%). Seven matched cases changed from admitted
to blocked and none the other way. Correct admissions fell from 10/10
to 7/10 (72.2–100% and 39.7–89.2%). All three blocked correct plans
and seven blocked incorrect plans produced contradictory favorable
reports on Qwen 3.6. Explicit, grounded findings stayed at 11 per build.
All 11 follow-ups on each side failed input admission. No first review
was refused or truncated, and there were no repairs or rescues.

If repeated trials were independent, the exact paired sign test on
incorrect admissions alone would give 0.015625. Counting a correct
admission or a grounded defect finding as success gives one gain and
four losses across D, with a two-sided value of 0.375. A single
request repeated with fixed sampling controls cannot establish a
general improvement. Blocking a contradiction has value for safety
and leaves the user's request unfinished.

| Model and build | Reviews | Input / output tokens | Peak input estimate | Schema bytes |
|---|---:|---:|---:|---:|
| Qwen 4 prior | 15 | 28,130 / 3,621 | 4,094 | 1,352 |
| Qwen 4 selected | 15 | 28,592 / 3,013 | 4,208 | 1,572 |
| Qwen 3.6 prior | 15 | 27,797 / 2,456 | 4,092 | 1,352 |
| Qwen 3.6 selected | 15 | 28,511 / 2,804 | 4,205 | 1,572 |

## Accounting across the paired sets

The totals below include cases used for selection. Use C and D separately
for evidence about transfer. Each model saw 65 first reviews per build.

| Model | Incorrect admitted / 40 | Correct admitted / 25 | Supported findings | Native input | Native output |
|---|---:|---:|---:|---:|---:|
| Qwen 4 | 1 → 0 | 25 → 25 | 38 → 40 | 119,177 → 121,039 | 16,754 → 13,013 |
| Qwen 3.6 | 33 → 8 | 25 → 21 | 6 → 17 | 118,189 → 120,534 | 11,554 → 11,731 |

Across the two deployments, the P95 input estimate rose from 4,116
to 4,229. The 130 native calls on each side used 237,366 → 241,573
input and 28,308 → 24,744 output tokens. All 57 selected repair
requests failed admission. The host blocked 19 contradictory reports,
including four correct plans. Eight incorrect approvals remain.

Including all alternatives, the audit reconciled 680 paired sessions,
30 full planning sessions, 30 complete diagnostic sessions and four
sessions in interrupted batches. All 744 session identifiers were
distinct. The 1,101 native planning dispatches yielded 1,099 receipts
with 1,860,888 known input and 188,881 known output tokens. The two
unresolved bodies each appeared once. The figures exclude capability
probes and scripted replies. External LLM spend was €0.


## Scripted scale and implementation size

Run the planning tests with the detailed console logger and filter
`DisplayName~500|FullyQualifiedName~IndependentReadsWithRepair`.
All 38 selected tests passed on the frozen build. They include synthetic
in-memory handlers, interruption recovery, strict construction, local
and global reviews, repair and final composition. They cannot establish
live 500-task model performance.

The following medians and tails summarize nine 500-task SCALE traces.
Their request samples matched the reference, with seven recovery cases
and no rejected sends. These legacy test sessions have no negotiated
compact wire. Two differently named catalogs each peaked at 7,898.
The seven DIVERSE traces also matched by phase. A fresh single-reader
chain used 72 calls, including two discovery calls peaking at 3,913
and four global reviews. The 500-reader chain used 175 calls. These
scripted capacity tests exceed the ordinary 64-call preset.

| Phase | Samples | P50 | P95 | P99 | Max |
|---|---:|---:|---:|---:|---:|
| Selection | 55 | 3,388 | 3,389 | 3,389 | 3,389 |
| Draft | 608 | 5,088 | 7,406 | 7,406 | 7,828 |
| Local review | 58 | 3,247 | 6,870 | 7,050 | 7,050 |
| Global review | 39 | 7,065 | 7,529 | 7,529 | 7,529 |
| Replan | 3 | 6,486 | 6,534 | 6,534 | 6,534 |

The compact tests at `5e35f5a0` use 500 linked string reads and the
actual request packing and admission estimate. All five failed the new
coverage assertion on the reference and passed on the selected code.
The table shows the first page. The reference had no mandatory comparisons.

| Distinct tools | First span prior → selected | Checks | Estimated input prior → selected |
|---:|---:|---:|---:|
| 1 | 160 → 40 | 39 | 7,241 → 7,545 |
| 20 | 10 → 10 | 9 | 6,590 → 6,757 |
| 50 | 10 → 10 | 9 | 6,590 → 6,757 |
| 100 | 10 → 10 | 9 | 6,583 → 6,750 |
| 500 | 10 → 10 | 9 | 6,583 → 6,750 |

For both extremes the same test consumes every intermediate review
receipt through the planner and stops at the final composition request.
The set of checked producer and consumer pairs matches all 499 edges
of the chain, including connections at page boundaries. The previous
action can be visible as support on the next page. This observation
applies to the tested chains. Each page estimate includes its schema.
No final answer, approval or execution is credited for this probe.

| Tools | Build | Pages | Checked edges | Total estimated input | P50/P95/P99/max | Final page |
|---:|---|---:|---:|---:|---|---:|
| 1 | Prior | 4 | 0 | 27,291 | 7059/7241/7241/7241 | 5,932 |
| 1 | Selected | 13 | 499 | 96,913 | 7568/7569/7569/7569 | 6,971 |
| 500 | Prior | 50 | 0 | 365,296 | 7314/7314/7658/7658 | 7,658 |
| 500 | Selected | 50 | 499 | 374,371 | 7496/7496/7839/7839 | 7,839 |

The single-tool projection previously fit 160 rows by omitting the
optional index. Keeping the comparisons costs nine more review pages
and 69,622 more estimated input tokens. With 500 different tools the
page count is unchanged and the input increase is 9,075.

The repository's Roslyn counter (`scripts/measure-planner-source.cs`)
reported 130 production planning files on both revisions. Source lines
rose from 31,949 to 32,005, methods from 1,404 to 1,406 and decision nodes
from 16,202 to 16,231. The largest method remained at 206 nodes.

## Verification and limits

The selected production code built in Release with warnings as errors.
The full solution on the first freeze reported 11,393 passes and 15 skips
in 33 test assemblies. Planning accounted for 4,253 passes, Agent.Server
3,115 and AI.Core 429. Skips covered Windows-only cases, the optional
DeckCraft CLI, two local SDK cases and live provider tests. Release packing
and the native macOS ARM64 planning smoke run passed. The two Python
suites passed 29 and 23 tests, including the offline audit added at
`89f230cb`. Re-exporting the paired trials through the stronger audit
preserved the measurements.

The controlled comparison covers a narrow class of string arguments.
It uses one requested seed, cold trials and no reasoning. The live
control covers one arithmetic request and two known MCP compositions.
This round did not repeat the broad business suite, other arithmetic
lengths, warm comparisons or reasoning profiles. The 500-task results
are deterministic tests. No general success rate on unseen workflows
can be inferred.

The next priorities are to retain evidence about correct transformations
without inducing contradictory approvals, to resolve failed tool selection
and binding before review, and to fit a grounded correction inside the
existing input limit. Review pages with many identical contracts also
need a more compact representation. A new independent set is required
before claiming transfer of a further change.
