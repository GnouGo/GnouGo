## v15: local read and projection reuse

Fresh sessions and explicit revisions select `compact-bindings-v15`. Omitted/v1–v14 profiles, approvals and public compiler overloads retain their exact lowering. This is a compatibility version for local compiler changes; executors, expression metadata and allowances are unchanged.

Typed `string_operation` bindings compose caller data at their consumer: `concat` accepts two to sixteen nonnullable strings and `uri_component` accepts one. Final lowering emits checked string concatenation or `encodeURIComponent` through the existing bounded expression evaluator. The encoder receives only its selected operand; complete context import and model-authored JavaScript remain unavailable. These operations do not establish artifact provenance or authorize their resulting URL/path.

Inside a pure checked lexical region, repeated physical reads can share an already evaluated local when reference identity is unobservable. Each removed declaration retains its original ordered alias check, schema, origin and instance path. A later, stricter check still runs later. Assertions remain computed at their original position; the compiler does not replace a predicate with a success constant or hoist later flattening over it.

An identity `map` can reuse a source already validated as an array when result identity is unobserved. Immediate parameter forwarding and singleton construction simplify only with single evaluation and schema-proven unwrapping. Coupled `results/count` contracts, unknown calls, identity comparisons and joint capture contracts retain their containers. Nullable branches keep their selected checks and offered-before-original strict lookups. Functional capture/result names replace technical prefixes without changing physical addresses or diagnostic origins.

See [v15 evidence](evidence/exact-descriptions-v15-2026-10-12/) for complete generated YAML, actual before/after JavaScript, allocation/trace measurements and retained structures. Description-selection guidance is measured separately from lowering: whole descriptive features may be selected without a heading, but execution still copies one observed block verbatim through strict lookup.

Newly compiled workflow YAML uses LF line endings on Windows and Unix. The compiler sets the YAML emitter's line break explicitly so an identical graph and profile produce the same artifact bytes across hosts.

## v14: readable checked lexical values

The historical `compact-bindings-v14` profile preserves omitted/v1–v13 profiles, approvals and public compiler overloads. No expression metadata or runtime permission was added.

The compiler collects branch-local contracts before applying direct-value simplification. Each closed lexical block uses the existing ordered alias checks; original origins and diagnostic instance paths survive eliminated wrappers and declarations. Only scalars at the same immutable address are reused, and only schema-proven singleton wrappers are unwrapped. Coupled or unresolved constraints and observable identity retain their containers.

Closed, pure zero-argument calls may merge into their sole evaluation point. Inner checks still precede the caller-result check. Conditional blocks stay conditional, and scope qualifiers are recomputed from the emitted syntax. Flat regions continue using the existing flat checked evaluator. Native predicates need no truthiness adapter; other controls keep their historical `true`/`"true"` behavior.

When usage observes only selected outputs and both branches guarantee exactly one selected required path, branch results expose meaningful ports instead of physical-ID envelopes. The existing checked direct selection replaces that artificial first-present lookup. Optional, ambiguous, whole-envelope and identity observers keep their original representation. Strict ID lookup is unchanged; present null never selects another alternative.

Functional aliases come from declared ports and bound source fields, with deterministic collision suffixes. Schemas and check bookkeeping remain in `expression_contracts`. Generated JavaScript must be readable by a human; no model-authored JavaScript, new executor, inference boundary or durability mechanism is introduced. See the [v14 evidence](evidence/reliable-readable-bindings-v14-2026-10-12/) for actual generated comparisons and retained materializations.

## v13: checked controls, lexical branches and terminal outputs

The historical `compact-bindings-v13` profile introduced checked lexical branches. Omitted/v1–v12 profiles and existing public compiler overloads retain their lowering. Metadata remains part of definition and approval hashes; historical runs are never optimized during recovery.

`control_contracts` uses the existing ordered value entries, keyed by `/if`, `/expr` or `/cases/<index>/when`. The guard runs before input resolution; a false guard never resolves skipped inputs. Switch checks run inside the existing recorded branch decision, in first-match order. A contract must target a complete, unambiguous expression. The existing step span reports reached checks and committed-decision reuse.

An optional `scope` on each ordered expression entry identifies `block0`, `block1`, etc., in preorder among zero-argument lexical IIFEs. This is a static syntax address, not a data path or executable metadata. Each scoped block retains declaration/check correspondence and its own contiguous order. Aliases refer to already evaluated locals; unselected blocks emit no checks. Unsupported syntax cannot import unrestricted context into Jint. Exact JSON values and existing cumulative/nested resource limits remain enforced.

Final lowering replaces eligible pure predicate and nullable-result switches with native conditional expressions and checked blocks. Offered-record membership still precedes original-record lookup. Effectful branches, inference, retries, handlers, whole-envelope/presence observers and unknown dependencies retain their boundaries. Inner scopes retain their input and final output contracts. Physical IDs of external operations remain stable; removed origins remain attached to checks.

A terminal pure sequence may move to a sole checked output when no finalizer, handler, later work, shared output or identity observer distinguishes the move. An empty finalizer alone does not prove safety. The checked output commits through its existing parent call or terminal workflow result; no per-check journal or hidden checkpoint is added. Uncommitted pure calculations may be recomputed. Committed inputs, decisions, results and failures retain their outcomes. Uncertain external completion still prevents replay and unsafe cleanup.

The comparison and every removed/retained materialization are documented in [v13 evidence](evidence/compact-bindings-v13-2026-10-12/README.md). Capture loops remain where native projections would otherwise lose iteration/cancellation constraints. There is no artificial set-count target.

## Checked program admission

Compiler-generated checked expressions retain the runtime's 65,536-character program limit. Expression-contract validation uses the same runtime constant and rejects oversized input, output and control programs before execution, reporting the exact size and contract location. The final planning compiler reports generated-code admission failures as `TASK_COMPILER_VALIDATION`; they do not authorize model repair of JavaScript. Historical emitted bytes, compiler profiles and runtime ceilings are unchanged. Previously oversized stored programs now fail at admission rather than later during evaluation; valid stored artifacts retain their behavior.

Large construction capacity concerns semantic drafts and generated graph nodes, not the size of a single fused program. The retained 500-pure-task regression, including earlier data and control dependencies, lowers through unchanged v15 to 98,268 characters and is rejected. The separate 500-operation DAG exercises real operation boundaries and checks every received producer value and final result. It does not establish that every 500-task composition fits expression, execution or inference limits. No automatic task splitting, synthetic barriers or runtime allowance increase occurs.

## v12: direct values, ordered aliases and checked outputs

The historical `compact-bindings-v12` profile uses direct values. Generated JavaScript should be readable by a developer: direct scalar/array/object locals, functional names, native projections and multiline code. The model still supplies typed business bindings, never scripts. Omitted and v1–v11 profiles retain their exact lowering and approvals; v12 artifacts require the corresponding runtime.

The existing `expression_contracts` map gains explicit `order` (contiguous, zero-based) and `source` (a local identifier) on v12 entries. Each declaration is checked when evaluated. A later entry may validate the same already evaluated local without another JavaScript declaration or object copy. Sources cannot be expressions, workflow paths or forward references; a malformed or mixed declaration is rejected. Historical entries without these fields keep their object-only checks and declaration correspondence.

```yaml
input: |-
  ${
  (() => {
    const label = data.inputs.label;
    const authorized = data.inputs.authorized;
    return { chosen: label };
  })()
  }
expression_contracts:
  '':
    label:
      origin: selectLabel
      order: 0
      source: label
      instance_path: /value
      schema: { type: string, minLength: 1 }
    authorized:
      origin: requireAuthorization
      order: 1
      source: authorized
      instance_path: /value
      schema: { const: true }
    chosen:
      origin: assembleSelection
      order: 2
      source: label
      instance_path: /chosen
      schema: { type: string }
    chosen_2:
      origin: exportSelection
      order: 3
      source: label
      instance_path: /chosen
      schema: { type: string }
```

All four checks run, in order, including unused results. `instance_path` retains the original diagnostic property path when an understood singleton wrapper is removed. Retained checked-set values use `object_only: true` to preserve their independent object precondition and original failure. The compiler retains wrappers for coupled or unresolved schemas and identity-sensitive uses, and retains container alias declarations when their isolation can be observed; it does not infer JSON Schema equivalence from field names. First-present selection, strict lookup, exact JSON numbers/nulls and cumulative sandbox limits remain unchanged. No unrestricted context import is permitted.

An output with a complete `expr` may also declare `expression_contracts`, with exactly the root pointer `''`. Ordered intermediate checks use the same evaluator, followed by mandatory final validation against its declared schema/type. Metadata on unevaluated schema descriptors is rejected; nested checked outputs enforce their own final contract before the next sibling, even beside a broader authoritative parent schema. Historical metadata-free schema precedence is unchanged. Contract metadata is neither passed to consumers nor advertised as business output. It is omitted from historical serialization when absent and included in definition/approval hashes when present.

Outputs still run after finalization, only on success, and publish atomically. Output-phase native expressions require no transport step, but output metadata does **not** authorize moving pre-finalization checks. Sets required for independent receipts, errors, shared values, conditions, scopes, retries or checkpoints remain. No hidden durability record replaces a removed step. Completed results and resolved inputs retain their existing recovery path.

`gnougo-flow.input.check` remains on consumer spans. `gnougo-flow.output.check` uses existing workflow spans and identifies the original check, source local, contract pointer, order and outcome/error code, including final output validation. No values, schemas, snapshots or error messages are copied into check events. Recovery does not manufacture validation events for reused results.

See [actual generated comparisons and gate evidence](evidence/compact-bindings-v12-2026-10-12/README.md).

## v11: checked preparation in consumer inputs

The historical `compact-bindings-v11` profile retains its lowering. Consecutive,
single-use pure preparation runs in one checked consumer-input expression,
including multiple dynamic fields and preparation for `mapping.dynamic`. Inference,
its budgets, receipts and recovery boundaries remain independent. A shared prefix
retains its checked origin and materialization; only an eligible suffix moves.

Existing root `expression_contracts` pointers are supported where the consumer
permits an expression input. MCP routing and host-owned request arguments remain
literal. A typed container selection protects its addressed children without
blocking unrelated sibling preparation; whole-envelope observers retain all child
identities. Effects, conditions, retries, handlers, scopes and independently needed
checkpoints remain boundaries. Omitted/v1–v10 lowering and public overloads remain
unchanged. No engine validation, mapping semantics or limits change.

V11 derives checked local and lexical producer names from existing contracts,
ports and operations, with deterministic reserved-name and collision handling.
A single-use capture can become direct checked-local access when that access is
its first evaluation; literal captures can also inline. Other lexical boundaries
remain where nullable refinements or evaluation order require them. Single-argument
native callbacks and known checked-local paths omit redundant parentheses.
Required object-valued check declarations remain: the existing contract engine
validates each intermediate object in order, even if its value is not returned.

`gnougo-flow.input.check` events identify the checked local, original compiler
origin, input/contract pointers, order and passed/failed outcome. Only metadata
and error codes are buffered until the existing step span opens, including input
failures before dispatch. No observed values, schemas or error messages are copied.
`gnougo-flow.input.reused` identifies committed resolved-input reuse during recovery;
checks and external work are not repeated. Existing executor validation remains at
its existing boundary. No journal fields, checkpoints or steps are added.

See [complete before/after YAML and the retained-set inventory](evidence/compact-bindings-v11-2026-10-11/README.md)
for measured examples. The profile changes compilation, not business composition.

## v10: direct pure-projection exports

Under the historical `compact-bindings-v10` profile, the compiler
omits synthetic call/outputs envelopes only when every observer selects declared
ports of an already eligible pure projection. A single export becomes the direct
array item; multiple exports share one object. Whole-result, presence, handler and
raw-expression observers retain the historical envelope. Effectful loops and all
scope, retry, error and recovery boundaries are unchanged.

Capture/export boundaries remain when a branch refines an upstream nullable
contract. Removing their lexical wrapper can lose that refinement during static
validation; ordered runtime contracts must still execute at the same boundary.
Formatting follows JavaScript syntax: callback arguments stay together, while
statements and object properties use separate lines. Locals use declared binding
paths/ports with stable collision suffixes. Required checked-set object wrappers,
strict lookup and first-present helpers remain. Omitted and v1–v9 profiles retain
exact lowering; no runtime or mapping allowance changes.

## v9: checked aliases

The v9 lowering removes redundant parentheses and reuses a checked local when an assembly copies exactly its known ordered fields. Both local declarations and both schemas remain: an alias never removes an intermediate validation. Scope, effects and first-present boundaries are unchanged. Historical v8 output retains its original formatter and copies.

# Compact bindings v8: native programs and separate contracts

The v8/v9 profiles select readable checked bindings. The existing final lowering composes compiler-owned expressions into native multiline JavaScript, without nested quoted `checkedMapping` programs. Direct checked property access, object/array literals, `map` and one-level `flatMap` preserve the declared bindings. Capture envelopes can bind operands directly without copying surrounding observations. Local names come from declared ports or binding identities, with deterministic collision suffixes. No filtering, truncation or deduplication is inferred.

`expression_contracts` is optional common step metadata. Its keys are JSON pointers relative to `input`; `''` selects the entire input. Each pointer must resolve to one complete `${…}` expression. The value maps the outer program's checked `const` declarations to their literal `origin` and JSON `schema`, for example:

```yaml
input: |-
  ${
  (() => {
    const selected = { value: data.inputs.observed };
    return selected;
  })()
  }
expression_contracts:
  '':
    selected:
      origin: /tasks/select
      schema:
        type: object
        properties:
          value: { type: string }
        required: [value]
        additionalProperties: false
output_schema:
  type: object
  properties:
    value: { type: string }
  required: [value]
  additionalProperties: false
```

An empty contract map marks a closed structural expression without checked outer declarations. Unknown pointers, partial expressions, duplicate declarations and mismatched contracts fail before execution. Schemas are literal metadata, never expression inputs or MCP/LLM arguments. The engine validates each intermediate immediately, including values absent from the final result, and retains original failure locations. Final `output_schema` validation remains authoritative. Input resolution precedes durable external dispatch; recovery reuses committed resolved inputs.

The existing structural evaluator copies exact JSON values without a JavaScript-number round trip; arithmetic retains Number semantics. It resolves only referenced values, charges traversal/materialization and retains the stricter nested ceilings. Unsupported programs fail closed instead of importing unrestricted context into Jint. Necessary helpers receive only bounded operands. First-present alternatives retain `m.select` (present null or invalid values never fall through); ID reconnection retains strict `m.lookup`. `flatMap` checks each declared inner array before flattening. Neither provenance nor action authority can be manufactured by syntax.

Native programs use YAML block scalars. Quotes, backslashes, Unicode, backticks and interpolation-looking data remain literals. Removing escaped program strings can increase YAML bytes because schemas now appear as independently readable mappings; compare maximum line length and helper nesting separately. Metadata participates in ordinary artifact hashing. Omitted/v1–v7 profiles and existing compiler overloads reproduce their historical YAML, with no rewriting of approvals or receipts. Older binaries reject the unknown `expression_contracts` field. Learned mapping semantics and permissions are unchanged.

# Compact bindings v7: readable checked JavaScript

Historical `compact-bindings-v7` uses approval-fingerprinted lowering. Single-path checked selections use ordinary property access; independent selections use native `map`. The existing structural evaluator still rejects missing properties, preserves explicit nulls and exact copied JSON values, and applies the same sandbox ceilings. No filtering, truncation or deduplication is inferred. Paths with first-present alternatives keep `m.select`: `??` would incorrectly fall through on null. Strict lookup, per-inner-array flatten validation and ordered intermediate schema checks retain their checked helpers where required.

Compiler programs render as multiline YAML block scalars containing constant JavaScript template literals. Backslashes, backticks and literal `${…}` are escaped; interpolation in program literals is rejected. Historical quoted programs remain supported. TaskPlan contains typed bindings, never model-authored JavaScript. Learned mapping permissions and source-grounding are unchanged.

Pure expressions keep native short-circuit predicates when no independent materialized check is needed. Business branches, presence-observable steps and separately ordered validation boundaries remain explicit. The runtime validates intermediate values before consumers and preserves their original diagnostic locations. Omitted/v1–v6 options and public compiler overloads keep their exact lowering; metadata/program rendering changes require a fresh approval.

# Compact bindings v6: select physical outputs first

The historical `compact-bindings-v6` profile selects physical paths. A checked selection resolves its paths against the original producer before reconstructing logical container keys. Scalar and other identity-preserving selections read the existing physical output directly; unrelated switch observations are neither renamed nor imported into a nested sandbox. Whole-container selections that require logical keys retain their reconstruction.

Alternative paths keep their first-present order: a present null or invalid value never falls through to another alternative. The same intermediate schemas, guards, locations and output checks still execute. No evaluation crosses a branch, scope, effect or cleanup boundary. Runtime result envelopes, journal data, mapping semantics and limits are unchanged. Omitted/v1–v5 profiles and public compiler overloads reproduce their previous lowering; approved artifacts are not recompiled under v6 without an explicit revision and fresh approval.

# Compact bindings v5: checked consumer expressions

The `compact-bindings-v5` profile retains v4's ordered intermediate checks but moves eligible pure computations into the immediately following consumer's input. Already validated values use direct references. One dynamic input subtree receives one compiler-owned checked expression; fixed MCP arguments remain literal and protected. Input resolution completes before durable dispatch, and committed resolved inputs are reused during recovery.

Shared computations, independently observed identities, failure-preservation uses, conditional consumers, retries and handlers retain their materializations. No evaluation crosses an effect, scope or execution-phase boundary. Existing expression ceilings still apply, and errors retain their original compiler locations. `mapping.dynamic` and runtime executors are unchanged. Omitted/v1–v4 profiles reproduce their previous lowering and existing artifacts are never rewritten.

# Compact bindings v4: checked deterministic sequences

The v4 profile selects fusion through the existing approval-fingerprinted option. Omitted, v1, v2 and v3 profiles keep their lowering. Public compiler overloads remain compatible; no saved YAML, receipt, journal or approval is rewritten.

Within one execution phase and scope, consecutive pure sets/projections/assemblies/assertions lower to one `set`. Its compiler-owned `checkedMapping` expression uses a closed constant/return JavaScript sequence and literal intermediate schemas. Each intermediate is checked before evaluating the next value; only externally consumed results are published. The existing expression evaluator preserves exact JSON wiring and shares the existing statement/time/memory allowance across the sequence. Learned mapping scripts cannot access this compiler recipe; `mapping.dynamic` is unchanged.

Fusion stops at effects, inference, branches, retries, error handlers and identity-sensitive references. Values needed by failure preservation keep independent receipts. Normal exports stay on the normal path; real cleanup remains in finalization. Intermediate failures retain their original error code and compiler node location. Compilation does not prove that a branch implies an operation's `requires`: the unchanged runtime assertion is authoritative.

Interpretation inputs use explicit closed views from bindings and extraction `resultType`, not inferred field relevance. Keep full observations and action arguments separately. Extract every independent item, flatten only the declared level, and send only the immediate decision view and explicit shared context to global interpretation. Admission measures the complete provider request; oversized necessary inputs remain errors.

The historical profiles below remain documented for stored artifacts.

# Compact workflow bindings

Static contract inference for constructed arrays copies projected producer schemas
into its temporary element union. Producer fields remain owned by their original
contract trees, including when a field appears repeatedly or inside nested arrays.
This bookkeeping preserves the original contracts and runtime value order and
duplicates; incompatible element types still fail before consumer execution.

The previous v3 release selected `options.compilation_profile = compact-bindings-v3` for fresh sessions and explicit revisions. The option participates in the existing artifact fingerprint. Historical requests, graphs, YAML and approvals retain their previous compilation profile; the compiler API defaults to historical lowering unless explicitly opted in.

The TaskPlan still describes business operations and data dependencies. Typed field selections and object/array assembly fuse into checked `set` expressions at final lowering. Copy-only foreach bodies compile to structural collection projections: no per-item workflow invocation, inference or journal entry. These optimizations exclude per-item business conditions, inference, effects, explicit cleanup and prior-iteration state. A loop's entry requirement still executes before its bounds check and projection; a failed entry requirement publishes nothing. Each resulting value still receives complete output-schema validation. Missing paths fail; explicit nulls, duplicates, order and nested arrays survive unchanged.

Real business loops keep their child workflow and run inside an isolated captured scope. Sequential loops use the existing counted form over the captured, schema-checked collection. This prevents both preceding loops' results and the current full collection from becoming part of every legacy iteration snapshot. Existing authored loop executors and their result envelopes are unchanged.

## Business TaskPlans, not a task per binding

Fresh generation prefers business operations, decisions, inference and effectful
loops. Write typed copies, selections, assemblies, `flatten` and `lookup` directly
in consumer inputs or scope exports. Already typed iteration outputs need no
normalization transform or forwarding task. Keep `requires` on the affected task;
combine assertions with existing short-circuit predicates without moving their
failure boundary past an effect. A separate named task remains appropriate for a
necessary independent validation, shared computation or failure-preservation
boundary.

For independent extraction, declare the immediate decision's minimal closed
result contract. One complete page may return one candidate array, so the complete
result is `rows: array<array<Candidate>>`. The decision can bind
`flatten(output(extract, rows))` directly. It does not need an object wrapper per
page, a projection loop to remove that wrapper, and a named flatten task. Empty
candidate arrays still represent examined pages. Full source observations and
action arguments stay separate; source metadata establishes completeness.

Selection returns observed IDs. Validate these against offered candidates, then
reconnect them to original records with existing `lookup` bindings before actions.
Lookup returns an array and preserves repeated selections. Existing bindings do
not project an object field across an array: when necessary, retain one minimal
pure `foreach` with grouped exports for original page records or validated IDs.
Never replace that exception with learned copying, `field` on an array, or new
operators. The compiler already lowers eligible pure loops without per-item
workflow invocations.

These are generation preferences and executable examples, not new acceptance
rules or a post-generation rewriting pass. Existing `value` tasks, historical
requests, compilation profiles and runtime semantics remain supported. Contracts
define selected fields; neither a compiler relevance heuristic nor a smaller task
count proves business completeness.

## Original indices and bounded inputs

The v3 profile also fuses pure copies using the existing `index` binding. Final lowering emits a two-parameter structural `map` callback; the existing checked evaluator supplies the original zero-based index. It preserves complete observations, exact scalar representations, duplicates and nulls without per-record workflow invocations. Sole-property assembly/export wrappers may be removed when no sibling checks are lost. Entry guards and declared collection bounds still run; per-item guards, executable work, cleanup and prior-state dependencies prevent this optimization.

Indices identify positions in one captured collection. They are not generated business facts, resource ownership or action authority. Learned mapping scripts still cannot return manufactured scalar indices. Compiler-owned projection syntax remains separate from learned extraction and is validated before execution. Existing expression statements, time, memory and nesting ceilings remain effective; no partial result is published after exhaustion.

Typed projection does not enlarge the allowed input of `mapping.dynamic each`. Its existing host collection bound remains unchanged. Use explicit field bindings for already typed data. Where learned extraction is necessary, retain existing complete bounded producer collections (for example, pages containing records), validate every original item, and explicitly flatten the declared nested result. No automatic batching, truncation or per-batch budget reset occurs. Keep complete observations and authoritative action arguments separately; business selection remains an explicit interpretation followed by deterministic reconnection.

An iteration can compare adjacent records using the predicate `index == 0 OR current.position > at_index(records, subtract(index, 1)).position`. Short-circuiting protects the first iteration. New sessions capture the position binding profile `checked-integer-v1`. Earlier sessions retain their recorded numeric contracts and graph layout. In the new profile, arithmetic on integer operands preserves the integer result contract for addition, subtraction, multiplication, negation and remainder. Division and arithmetic with a fractional operand retain the number contract. The runtime still checks every evaluated array position for a safe integer within bounds.

Business review follows the order of the predicate’s `items`. In `in_range AND matches(at_index(rows, position))`, a false range check skips the indexed read. Reversing the operands reaches the read first and an invalid position fails. Reviewers can inspect the exact array and position on each side of the guard in both block and completed-workflow reviews.

Artifact review must distinguish a TaskPlan's declared `maxItems` from the actual host limit. If an extraction binding is too large, use an explicit revision to a compatible composition; do not execute it merely because it compiles. A source page or necessary compact view that exceeds its own allowance still fails safely.

## Normal exports and finalization

The v2 profile resolves exports from their actual graph dependencies. Direct validated references remain direct. Necessary checked selections and assemblies run after normal producers in normal steps. Related output properties share one checked `set` only when their scope, phase, guards and availability match. Private copy projections may be inlined into that assembly when the final schema preserves their constraints; business task identities, shared consumers and presence checks remain intact. Empty adapters are omitted when the scope already contains normal export work.

Exports depending on actual `always` results remain after those producers, with the existing presence guards. Mixed dependencies wait for both. Failure-evidence preservation remains explicit and ordered before cleanup; a failed workflow publishes no successful business outputs. Normal glue uses normal execution allowance. Genuine finalization and nested preservation work still use the unchanged bounded finalization allowance.

The public compiler overloads preserve their previous behavior: omission uses historical lowering; `compactBindings: true` retains v1. Stored v3 requests include v2's normal exports and descriptions; fresh requests now select v6 as described above. No stored workflow, pending request or approval is rewritten.

## Literal descriptions

Fresh v2 YAML carries optional common step `description` metadata. Business steps use their TaskPlan objective; compiler-owned steps receive a static purpose, for example “Collect declared iteration outputs.” `InternalRole` remains compiler metadata. Descriptions appear in step telemetry, streaming events, `gnougo-flow.step.description` OTel attributes and encrypted invocation records. They are never interpolated, included in inference inputs or used for execution, permissions, validation or reconciliation. Even `${...}` remains literal. Absent descriptions remain absent on historical steps and journal entries. The whole YAML still participates in artifact approval hashing.

## Extraction versus interpretation

`extract` structures values actually present in JSON, text or HTML. Fresh runtime bindings add optional `infer_each: true`: one source array and a sole array result field (or a whole-array consumer contract) establish independent extraction. Multiple candidate collections require explicit existing `each` selection. There is exactly one output per input item, preserving ordering, duplicates and nesting. Other bound inputs remain shared read-only context. An absent runtime option preserves historical whole-value semantics; omitted transform mode still means interpretation.

Collection inference uses the existing bounded complete examples and tenant cache. Every actual item and the assembled result validate before publication/cache. Historical bindings retain one generation and one repair; the separate approved adaptive profile uses its existing cumulative runtime budget for global program repair and data-specific specialization. See [runtime mappings](runtime-mappings.md). Missing required data is `CONTRACT_UNSATISFIED`; unknown inference completion still stops for reconciliation. No new executor, planning phase, IR, context ceiling or permission is introduced.

Interpretation remains explicit for comparison, decisions and synthesis, using only the consumer's necessary business view. It is never automatically partitioned.

## Approval and failure handling

Agent.Server, `workflow.plan` and the live harness disable redundant startup confirmation for new requests. Artifact approval and explicit requirement acknowledgments remain separate and mandatory. Explicit `require_external_confirmation: true`, historical workflows, MCP permissions and business questions remain effective. Actions follow the user request and available contracts.

Journal writes remain synchronous. After persistence failure, subsequent saves rethrow the first exception with its original stack. No terminal receipt, replay or cleanup may be inferred from that exception.

## Validation and fresh live

The compilation regressions compare legacy and compact YAML, verify complete typed collections without inference/per-item calls, and check linear collected-result sizes for two successive sequential/parallel loops. Runtime tests cover inferred JSON/text/HTML, ambiguity, cache, repair, missing values and legacy omission. Existing recovery tests assert the original persistence failure and unchanged uncertain-completion behavior.

A fresh Amazon evaluation may use `--max-products 10` for planning and execution. The limit is persisted in its run and cohort manifest; comparison rejects mismatched cohorts. Historical cohorts default to three. Product visits, exact observed spreadsheet values and cleanup checks are unchanged. A fresh revision/hash-bound approval is required before execution; the failed `amazon-r8.yaml` and run are never replayed.
