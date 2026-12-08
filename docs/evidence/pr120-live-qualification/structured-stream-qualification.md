# Structured stream and ordered guard qualification

## Native evidence

| Capture | Issued contract and provider response | Stream outcome |
| --- | --- | --- |
| Desktop, November 10 | Strict Chat Completions, compact JSON guidance, gpt-6.1-sol-2026-09-29, 8,192 output tokens | Concatenating 7,864 SSE events reproduced the retained 3,609-character prefix and 24,202 trailing whitespace characters. The terminal length receipt reported 11,280 input and 8,192 output tokens including 320 reasoning tokens. |
| DeckCraft request 36, revision 80 | Strict Chat Completions on gpt-6.1-terra, medium reasoning, 32,768 maximum completion tokens, temperature omitted. The retained logical schema and actual wire schema match. | The 5,878,556 captured native bytes contained 17,881 complete data events and an incomplete frame. Visible content comprised a 580-character prefix and 283,820 trailing whitespace characters. There was no reasoning delta, terminal event, usage receipt or assembled response. The historical body read expired at 600 seconds. |

Both captures establish that the text arrived from the provider. Neither identifies a decoder implementation or proves that schema references caused the padding.

## Local replay

On implementation revision `a278b9fe`, the 4,096th consecutive structural whitespace character was present in DeckCraft data frame 399, ending at native byte offset 126,729. The new .NET reader stopped after buffering 131,072 bytes. All 35 other completed streams from that session replayed without a stall, and their assembled responses matched the retained ones. These are measurements on archived traffic. The patched reader did not produce a new provider response in this replay.

The [reduced contract](ordered-guard-probe.json) asks for a typed guard over the existing producer bindings, including the preceding validation, eight slide positions, the exact title and slide count. The [expansion script](expand-guard-probe.py) replaces eight nonrecursive leaf definitions and preserves recursive references. The compact schema has 5,699 UTF-8 bytes and 21 definitions, the expanded schema 5,845 bytes and 13 definitions. Both pass the strict schema validator, accept the complete witness and reject a scalar guard. The independent runtime oracle compiles the returned guard into the existing TaskPlan engine and checks the expected deck, a short deck, eight individual index mutations and the wrong first title.

## Historical campaign state

The exact authorized retention closed `deck-2f90efe9-baseline-b` at revision 80. Evidence fingerprint `7f80570ac90b161d71bf259c41a3f20ee470067a963cdf7943f3f4c2c3aefe30`, authorization receipt `25dd13c51c9955a5533045a649544b7c3cc086abe013fa5bf71e5a432493b690`. Its EUR 0.297895 HTTP reservation remains in the ledger. The overlapping application hold is counted once. The historical session's five checkpoints remain inspectable.

Immediately following retention the campaign had 4,543 physical attempts, EUR 192.503335 measured tariff cost, EUR 8.263127 HTTP reservations across 14 uncertain attempts and EUR 1.967946 additional application holds. With a EUR 220 ceiling and EUR 8.75 reserved for execution and verification, EUR 8.515592 was available for planning and probes. All figures are rounded for display.

The initial compact comparison registration on this revision finished with one issued logical request and zero HTTP attempts. Its 12-minute loopback timeout elapsed before the campaign reserved the first physical identity. The recorded runtime policy limited the independent probe to one 270-second native attempt. The historical DeckCraft planning call used 600 seconds. The undispatched probe contributes zero tokens, zero physical reservation and no model result.

## Scenario evidence at that measurement

The previous Code review run, `code-e004df59-a`, generated the verified 3,390-byte report with three findings and one limitation. Its 14 planning attempts cost EUR 0.387841 and its seven execution attempts cost EUR 0.678146. This qualification kept that artifact without running the scenario again.

The retained DeckCraft session had five accepted checkpoints and no verified PowerPoint deliverable. The proposed repair passes all eleven local cases when compiled into TaskPlan. This is an authored witness. The earlier Amazon browser observations provide no verified generated workbook. The [historical run ledger](outcomes.json) records the artifact and execution evidence for both scenarios.
