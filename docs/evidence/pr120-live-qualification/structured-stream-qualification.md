# Structured stream and ordered guard qualification

## Native evidence

| Capture | Issued contract and provider response | Stream outcome |
| --- | --- | --- |
| Desktop, November 10 | Strict Chat Completions, compact JSON guidance, gpt-6.1-sol-2026-09-29, 8,192 output tokens | Concatenating 7,864 SSE events reproduced the retained 3,609-character prefix and 24,202 trailing whitespace characters. The terminal length receipt reported 11,280 input and 8,192 output tokens including 320 reasoning tokens. |
| DeckCraft request 36, revision 80 | Strict Chat Completions on gpt-6.1-terra, medium reasoning, 32,768 maximum completion tokens, temperature omitted. The retained logical schema and actual wire schema match. | The 5,878,556 captured native bytes contained 17,881 complete data events and an incomplete frame. Visible content comprised a 580-character prefix and 283,820 trailing whitespace characters. There was no reasoning delta, terminal event, usage receipt or assembled response. The historical body read expired at 600 seconds. |

Both captures establish that the text arrived from the provider. Neither identifies a decoder implementation or proves that schema references caused the padding.

## Local replay

On implementation revision `a278b9fe`, the 4,096th consecutive structural whitespace character was present in DeckCraft data frame 399, ending at native byte offset 126,729. The new .NET reader stopped after buffering 131,072 bytes. All 35 other completed streams from that session replayed without a stall, and their assembled responses matched the retained ones. These are measurements on archived traffic. The patched reader did not produce a new provider response in this replay.

The [reduced contract](ordered-guard-probe.json) asks for a typed guard over the existing producer bindings, including the preceding validation, eight slide positions, the exact title and slide count. The [expansion script](expand-guard-probe.py) replaces eight nonrecursive leaf definitions and preserves recursive references. The compact schema has 5,699 UTF-8 bytes and 21 definitions, the expanded schema 5,845 bytes and 13 definitions. Both pass the strict schema validator, accept the complete witness and reject a scalar guard. The same authored eleven-clause witness uses 3,532 bytes and depth 17 in the retained canonical DTO, or 2,972 bytes and depth 9 with the flat ordered conjunction. Both run the eleven expected cases after canonical compilation. An additional nine-slide deck also fails the exact-count guard. The independent runtime oracle compiles the returned guard into the existing TaskPlan engine and checks the expected deck, a short deck, eight individual index mutations and the wrong first title.

## Historical campaign state

The exact authorized retention closed `deck-2f90efe9-baseline-b` at revision 80. Evidence fingerprint `7f80570ac90b161d71bf259c41a3f20ee470067a963cdf7943f3f4c2c3aefe30`, authorization receipt `25dd13c51c9955a5533045a649544b7c3cc086abe013fa5bf71e5a432493b690`. Its EUR 0.297895 HTTP reservation remains in the ledger. The overlapping application hold is counted once. The historical session's five checkpoints remain inspectable.

Immediately following retention the campaign had 4,543 physical attempts, EUR 192.503335 measured tariff cost, EUR 8.263127 HTTP reservations across 14 uncertain attempts and EUR 1.967946 additional application holds. With a EUR 220 ceiling and EUR 8.75 reserved for execution and verification, EUR 8.515592 was available for planning and probes. All figures are rounded for display.

The initial compact comparison registration on this revision finished with one issued logical request and zero HTTP attempts. Its 12-minute loopback timeout elapsed before the campaign reserved the first physical identity. The recorded runtime policy limited the independent probe to one 270-second native attempt. The historical DeckCraft planning call used 600 seconds. The undispatched probe contributes zero tokens, zero physical reservation and no model result.

The zero-attempt closure was verified against preview `14705d40fee882667b8fa0647e4ca0866dcbc60b7bf5eb09a9dad2859de18d43` and authorization receipt `d906c575d5b4a6435ef3ea3392656a62eae4b88e2245462c0946ad673e22d77c`.

A fresh compact probe on `67a7a411` retained one physical identity. Its effective request matched the compact fixture and the original model parameters. Its captured attempt interval was 613.26 seconds including local admission. A process stack sample during that interval showed the owned HTTP ledger being decrypted and verified inside the reservation write. The 270-second attempt deadline had elapsed by the time the prepared identity was saved. No headers, output bytes, usage or provider response ID were received. The campaign reserved EUR 0.371997. The record establishes neither delivery to the provider nor a whitespace stall. The benchmark now reads the cold HTTP ledger before entering the timed transport path. The send-time financial check still verifies current revisions and reserves the actual attempt.

## Paid schema comparison

Both probes on `a4b2d224` sent the fixture's exact prompt as their only user message. Removing just the schema from the captured native JSON makes the two request bodies equal. Each used the registered Chat Completions deployment, medium reasoning, strict structured output, streaming and 32,768 maximum completion tokens. Each ended with HTTP 200, a complete stream, a stop marker, a durable usage receipt and zero retries.

| Run | Complete / attempts | Input / output tokens | Included reasoning tokens | Attempt duration | Cold ledger preflight | Measured EUR |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| `guard-a4b2d224-compact-a` | 1 / 1 | 1,293 / 174 | 81 | 36.79 s | 622.26 s | 0.00377902 |
| `guard-a4b2d224-expanded-a` | 1 / 1 | 1,219 / 199 | 105 | 24.23 s | 662.64 s | 0.00372375 |

Both responses passed the issued schema. Their returned JSON was identical. Both required completion of the preceding validation, then tested the length of a nonexistent `ordered_slides` port. The retained port is named `slides`. Both omitted the eight indexed comparisons and the title. The TaskPlan compiler rejected both with `TASK_OUTPUT_UNKNOWN`, before any runtime fixture or business action. The phrase �ordered slides port� in the common prompt left room to misread the port name. The omitted comparisons were explicit.

The completed comparisons cost EUR 0.007503 combined. The earlier timed-out compact registration retains its separate EUR 0.371997 reservation under authorization receipt `6234043d57d29ae48bdc017123d64a1d35f5b60b73ca206b8ab30c048f6b8ac4`. Its outcome remains unknown. Neither completed probe reproduced the historical whitespace stall. The results yield zero deployable guards from either representation. They support keeping the current shared definitions and the identical-request bounded recovery. The shorter expanded call is a single observation.

The campaign's original pin and its registered amendment identify the same OpenAi endpoint and model. The November Desktop model has separate provenance. The campaign exposes HTTP inference settings and provides no decoder-level structural-whitespace control.

## Validation

The full planner suite passed all 3,557 tests on `adc2b5e2`. AI.Core passed 413 tests. The host HTTP journal and independent-probe retention suites passed 47 tests, including active and cold recovery. The Release qualification host built with zero warnings and errors. An earlier Windows solution run reported a command startup timeout, a protocol negotiation mismatch and three workbook fixtures that exceeded their elapsed-time limits. It was stopped after its revision was superseded. Both affected groups passed when rerun separately, three protocol tests and three workbook variants.

## Scenario evidence at that measurement

The previous Code review run, `code-e004df59-a`, generated the verified 3,390-byte report with three findings and one limitation. Its 14 planning attempts cost EUR 0.387841 and its seven execution attempts cost EUR 0.678146. This qualification kept that artifact without running the scenario again.

The retained DeckCraft session had five accepted checkpoints and no verified PowerPoint deliverable. The proposed repair passes all eleven local cases when compiled into TaskPlan. This is an authored witness. The earlier Amazon browser observations provide no verified generated workbook. The [historical run ledger](outcomes.json) records the artifact and execution evidence for both scenarios.

## Live DeckCraft continuation

A new Server session on `adc2b5e2`, `deck-adc2b5e2-positions-a`, imported the last accepted plan from the retained session. Its scoped command replaced only the guard of `step_4_validate_exact_slide_positions`. The real local judge accepted the change. Checkpoint 2 has plan hash `9f7d3e069ecb4462858800c87253e7d72a1534d48da8f94c3117fe1971eb9b40`. Reading the accepted guard back, compiling it and running it through the workflow engine gave the expected outcome in all 12 cases. This guard came from the scoped command. The two independent probes both generated the same compiler-rejected guard described above.

The fifth model call asked for the root scope to perform that edit again. Its issued implementation prompt showed both the accepted reconstruction and the original change request as active guidance. The operator supplied the checkpoint and its verified result, and the same planning session continued. The follow-up implementation now attaches the matching change request to its reviewed checkpoint when selecting the next step. A different outstanding instruction still appears as active guidance. The live session uses its original binary.

The full planner suite passed all 3,557 tests after this adjustment. In an independent transport regression, inserting a second Anthropic structured tool block between whitespace fragments masked the first block's stall. Isolating the JSON state by native block index made the regression pass. All 416 AI.Core tests passed, including interleaved Responses content and Ollama reasoning.

DeckCraft calls 8 through 19 retrieved evidence, including requirements and successive producer-interface pages. Call 20 selected the step that extracts the original native table. Checkpoints 3 and 4 accepted the extraction and the subsequent original-table validation. A read-only local replay used the saved selection at revision 80 and its accepted plan hash `87aebc985953992dadbe1d33a2ad178e537664593e7e5b5d8139d0e479da4399`. The new 2,069-byte index linked directly to `page:interfaces:40`, where the planner could select the whole result of `step_7_inspect_table`. The replay used two evidence reads. The live session used the earlier sequential interface directory. No paid call-count reduction was measured.

The full planner suite passed 3,558 tests on `b9ee886d`. Its Release qualification host built with zero warnings and errors.

Call 41 offered the raw chart inspection in its interface directory. Its entire issued prompt contained zero mentions of `step_7_chart_data`, the existing extractor for the chart's shape ID, categories, series name and values. The ensuing draft extracted the same shape ID, categories and values from the same observation. Checkpoint 5 accepted it. Replaying implementation selection locally on the imported plan at `bd4a6e91103650ba92018032f4144eab51d4b95309ac0e4dbb90343f3c962c8b` with that interface page selected showed the existing extractor, its four named ports and its interface-page address next to the raw chart inspection.

## Amazon source check

The archived November 30 Amazon checkpoint compiled with its ten requirements and existing workbook and publication bindings. A proposed correction required a present observation and an HTTP status from 200 through 299 before interpreting a product visit. The compiled condition passed 16 local combinations of status and snapshot presence. The Server's ownership check found that the source session's reuse window ended at 21:13 UTC on December 2. The archive and these local checks establish no new Browser observations or workbook delivery.
