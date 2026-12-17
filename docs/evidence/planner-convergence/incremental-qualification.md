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
