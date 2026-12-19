using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

public sealed partial class HybridWorkflowPlanner
{
    // Construction checkpoints are technical transactions, not a Judge schedule.
    // Review a completed business boundary; prefer one global review when the
    // remaining work is only finalization. No scenario or checkpoint-count rule.
    internal static bool NeedsBusinessReview(PlanningSession state, PlanningConstructionCandidate candidate)
    {
        if (candidate.Extension.Complete || candidate.AuthorizedPaths is { Count: > 0 } || RestoredRollback(state, candidate) is not null) return true;
        if (PlanningCompactConstruction.ReviewsDependencyCompletion(state, candidate)) return true;
        if (PlanningCompactConstruction.ReviewedBoundaryAuthority(state, candidate)) return false;
        if (!PlanningCompactConstruction.CandidateCompletesBlock(candidate)) return false;
        var construction = state.Construction!;
        // An imported selection can be measured without a current step.
        // With no closing claim, keep the block review in the request count.
        if (construction.Compact!.CurrentStep is not { } step) return true;
        // Retain the explicit claim pending mandatory global review when only
        // finalization remains. Technical acceptance does not close the block.
        if (construction.Requirements.All(requirement => PlanningCompactConstruction.RequirementCompletionClaimed(state, requirement.Id) ||
            step.CloseRequirementIds.Contains(requirement.Id, StringComparer.Ordinal))) return false;
        return true;
    }

    // Reinstating the entire pre-rollback plan also reinstates the behavior
    // that prompted its removal. An independent review can resolve that concern.
    private static PlanningConstructionInvalidation? RestoredRollback(PlanningSession state, PlanningConstructionCandidate candidate) =>
        state.Construction?.Invalidations.LastOrDefault() is { } rollback &&
        rollback.AfterHash == candidate.BaseHash && rollback.BeforeHash == candidate.Hash && candidate.Hash != candidate.BaseHash
            ? rollback : null;

    private static JsonObject? RejectedUnchangedBlock(PlanningSession state)
    {
        var construction = state.Construction;
        if (state.EditablePaths is not null || state.Request.Options["automatic_correction"]?.ToString() == "false" ||
            construction?.Compact?.CurrentStep is not { } step ||
            construction.Candidate is not { BusinessReviewed: false } candidate ||
            candidate.Extension is not { CompleteBlock: true, Complete: false, CloseScopes.Count: 0,
                Tasks.Count: 0, Always.Count: 0, Outputs.Count: 0, Groups.Count: 0, Choices.Count: 0,
                ContinuationBinding: null, BoundaryTransitions: null or { Count: 0 }, ContinueInScope: null } ||
            candidate.Extension.Scope != step.Scope || !construction.OpenScopes.Contains(step.Scope) ||
            candidate.BaseHash != candidate.Hash || candidate.Hash != PlanningConstruction.Hash(state.Plan) ||
            candidate.Hash != PlanningConstruction.Hash(candidate.Plan)) return null;

        var review = candidate.Reviews.LastOrDefault(row => row["purpose"]?.ToString() == PlanningConstruction.LocalPurpose);
        return review?["outcome"]?.ToString() == "needs_change" && review["defectWitness"] is JsonObject &&
            review["candidateHash"]?.ToString() == candidate.Hash && review["claimsHash"]?.ToString() == ConstructionClaimsHash(state) &&
            BusinessSourcesAndContractsValid(state, review) ? review : null;
    }

    internal static bool CanWithdrawRejectedClaim(PlanningSession state) =>
        state.Construction?.Candidate is { AuthorizedPaths.Count: > 0 } candidate &&
        candidate.Diagnostics.Any(d => d.Required && d.Code == "CONSTRUCTION_BUSINESS_REVIEW" && d.ValidationStage == PlanningConstruction.LocalPurpose) &&
        (RejectedUnchangedBlock(state) ?? RejectedTentativeReturn(state))?["pendingRepairPaths"] is JsonArray paths &&
        candidate.AuthorizedPaths.ToHashSet(StringComparer.Ordinal).SetEquals(paths.Select(path => path!.ToString()));

    // A cited missing return cannot be added through an export or condition slot.
    // Permit discarding only a wholly tentative fragment, never an accepted edit.
    internal static JsonObject? RejectedTentativeReturn(PlanningSession state)
    {
        if (state.EditablePaths is not null || state.Plan is null || state.ApprovedHash is not null ||
            state.Request.Options["automatic_correction"]?.ToString() == "false" ||
            state.Construction is not { Compact: { CurrentStep: { Scope: "/root", BlockId: not null } step,
                ReplacementScope: null, ResumingStepId: null } compact, RebuildTasks.Count: 0,
                Candidate: { BusinessReviewed: false, BeforeInvalidation: null, TaskIds.Count: > 0, AuthorizedPaths.Count: > 0 } candidate } construction ||
            step.BlockId != compact.CurrentBlockId || !construction.OpenScopes.Contains(step.Scope) ||
            candidate.Extension is not { Scope: "/root", CompleteBlock: true, Complete: false, Outputs.Count: 0,
                ContinuationBinding: null, BoundaryTransitions: null or { Count: 0 } } ||
            candidate.BaseHash != step.BaseHash || candidate.BaseHash != PlanningConstruction.Hash(state.Plan) ||
            candidate.Hash != PlanningConstruction.Hash(candidate.Plan)) return null;
        var review = candidate.Reviews.LastOrDefault(row => row["purpose"]?.ToString() == PlanningConstruction.LocalPurpose);
        if (review?["outcome"]?.ToString() != "needs_change" || review["defectWitness"] is not JsonObject ||
            review["baselineHash"]?.ToString() != candidate.BaseHash || review["candidateHash"]?.ToString() != candidate.Hash ||
            review["claimsHash"]?.ToString() != ConstructionClaimsHash(state) ||
            review["context"]?["claims"]?["unboundRequiredReturns"] is not JsonArray { Count: > 0 } ||
            review["response"]?["decision"]?["targets"] is not JsonArray targets ||
            !targets.Any(target => target?.ToString() == "/root") || !BusinessSourcesAndContractsValid(state, review)) return null;
        var accepted = new TaskPlanSymbols(state.Plan);
        var tentative = candidate.TaskIds.ToHashSet(StringComparer.Ordinal);
        if (tentative.Overlaps(accepted.Tasks.Keys) || candidate.AuthorizedPaths.Any(path =>
            path.Split('/', 4) is not ["", "tasks", var id, _] || !tentative.Contains(id))) return null;
        var current = new TaskPlanSymbols(candidate.Plan);
        // Closed child bodies of the new controls belong to the same tentative
        // fragment. No previously open boundary may be discarded here.
        if (candidate.Extension.CloseScopes.Any(path => current.FindScope(path)?.Owner is not { } control ||
            !tentative.Contains(control.Id))) return null;
        return targets.All(target => target?.ToString() is { } id && (id == "/root" || tentative.Contains(id) ||
            current.FindScope(id)?.Owner is { } owner && tentative.Contains(owner.Id))) ? review : null;
    }

    private static bool TryWithdrawImpossibleClaim(PlanningSession state, PlanningConstructionCandidate candidate)
    {
        var construction = state.Construction!;
        if (candidate.Diagnostics.Count == 0 || candidate.Diagnostics.Any(d => d.Location != "/step/closeRequirementIds" ||
                d.Code is not ("CONSTRUCTION_REQUIREMENT_OUTPUT_MISSING" or PlanningCommitments.MissingOperation)) ||
            candidate.AuthorizedPaths is not null || state.EditablePaths is not null || state.Plan is null ||
            state.Request.Options["automatic_correction"]?.ToString() == "false" ||
            construction.Compact is not { CurrentStep: { } step, ResumingStepId: null } compact ||
            candidate.Extension is not { Tasks.Count: 0, Always.Count: 0, Outputs.Count: 0, Groups.Count: 0, Choices.Count: 0,
                CloseScopes.Count: 0, ContinuationBinding: null, BoundaryTransitions: null or { Count: 0 }, ContinueInScope: null } ||
            candidate.Extension.Scope != step.Scope || !construction.OpenScopes.Contains(step.Scope) ||
            candidate.Hash != step.BaseHash || candidate.Hash != candidate.BaseHash || candidate.Hash != PlanningConstruction.Hash(candidate.Plan) ||
            !PlanningModelCalls.HasRepairCapacity(state) || !PlanningModelCalls.HasDraftRepairCapacity(state, candidate.Corrections) ||
            compact.RejectedSteps.Any(row => row["candidateHash"]?.ToString() == candidate.Hash &&
                row["step"]?["blockId"]?.ToString() == step.BlockId && row["step"]?["scope"]?.ToString() == step.Scope)) return false;
        using var correction = new PlanningCorrectionAttempt(state, correcting: false);
        correction.Reselect();
        state.Diagnostics = candidate.Diagnostics.ToList();
        PlanningCompactConstruction.Reselect(state, new PlanningConstructionReselection
            { Disposition = "abandon", Reason = candidate.Diagnostics[0].Message });
        correction.Received();
        state.Diagnostics.Clear();
        PlanningInspection.Record(state, PlanningConstruction.LocalPurpose, "skipped", "Withdrew an empty claim with an unmet commitment.");
        return true;
    }

    internal static bool TryWithdrawUnboundReturnClaim(PlanningSession state)
    {
        var construction = state.Construction!;
        if (state.PendingCall is not null || state.Plan is null ||
            construction.Compact is not { CurrentStep: { BlockId: not null } step } compact ||
            // A continued fragment can claim completion without selecting a new close step.
            step.Kind != "close" && (!PlanningCompactConstruction.SupportsBusinessFragment(step.Kind) ||
                !PlanningCompactConstruction.HasAcceptedCompletionBasis(state)) ||
            !construction.OpenScopes.Contains("/root") ||
            construction.Candidate is not { AuthorizedPaths: null, TaskIds.Count: 0 } candidate || candidate.Hash != step.BaseHash ||
            RejectedUnchangedBlock(state) is not { } review || review["context"]?["claims"]?["unboundRequiredReturns"] is not JsonArray { Count: > 0 } missing ||
            review["response"]?["decision"]?["targets"] is not JsonArray targets ||
            !targets.Any(target => target?.ToString() == "/root") ||
            !candidate.Diagnostics.Any(d => d.Required && d.ValidationStage == PlanningConstruction.LocalPurpose &&
                (d.Code == "BUSINESS_REVIEW_REQUIRED" || d.Code == "CONSTRUCTION_BUSINESS_REVIEW" && targets.Count == 1)) ||
            !CitesClaimBoundary(state.Plan, compact, step, review, targets) ||
            !PlanningModelCalls.HasRepairCapacity(state) || !PlanningModelCalls.HasDraftRepairCapacity(state, candidate.Corrections) ||
            compact.RejectedSteps.Any(row => row["unboundRequiredReturns"] is not null && row["candidateHash"]?.ToString() == candidate.Hash &&
                row["step"]?["scope"]?.ToString() == step.Scope && row["step"]?["blockId"]?.ToString() == step.BlockId)) return false;

        // The rejected claim contributed no plan changes. Preserve its witnesses and
        // reselect inside the same open scope before paying for another evidence read.
        // The next implementation still has to choose and validate each binding.
        using var correction = new PlanningCorrectionAttempt(state, correcting: false);
        correction.Reselect();
        PlanningCompactConstruction.Reselect(state, new PlanningConstructionReselection
        {
            Disposition = "abandon",
            Reason = "The local review cited " + string.Join(" and ", targets.Select(target => target!.ToString())) +
                ". The unbound required caller returns are " +
                string.Join(", ", missing.Select(name => name!.ToString())) + ". Address the cited connections from this scope."
        });
        compact.RejectedSteps[^1]["unboundRequiredReturns"] = missing.DeepClone();
        correction.Received();
        state.Diagnostics.Clear();
        return true;

        // A directly cited open child already identifies the claim. A root
        // claim or a sibling citation needs an independent checkpoint witness.
        // None of the cited scopes becomes editable.
        bool CitesClaimBoundary(TaskPlan plan, PlanningCompactConstructionState active,
            PlanningConstructionStep claim, JsonObject finding, JsonArray cited)
        {
            if (claim.Scope != "/root" && cited.Any(target => target?.ToString() == claim.Scope)) return true;
            if (claim.BlockId != active.CurrentBlockId || finding["reviewedTaskIds"] is not JsonArray reviewed) return false;
            var symbols = new TaskPlanSymbols(plan);
            if (claim.Scope != "/root")
            {
                // A missing root return may also cite the enclosing task or
                // its other branch. Require the exact reviewed owner throughout.
                return symbols.FindScope(claim.Scope)?.Owner is { } control && Pending(control) &&
                    cited.All(target => target?.ToString() is { } id && (id == "/root" || id == control.Id ||
                        control.Kind == "conditional" && symbols.FindScope(id)?.Owner == control));
            }
            if (cited.Count == 1) return claim.Kind == "close" && plan.Root.Tasks.Any(Pending);
            return cited.Any(target => target?.ToString() != "/root") &&
                cited.All(target => target?.ToString() is { } id && (id == "/root" ||
                    symbols.FindScope(id)?.Owner is { } owner && Pending(owner) ||
                    symbols.Tasks.TryGetValue(id, out var site) && site.Scope.Path == "/root" &&
                    symbols.Scopes.Any(scope => scope.Owner == site.Task) && Pending(site.Task)));

            bool Pending(PlanTask owner)
            {
                if (!reviewed.Any(id => id?.ToString() == owner.Id)) return false;
                var checkpoint = PlanningCompactConstruction.RepairTargetOwner(state, symbols, owner, allowPendingClosure: true);
                return checkpoint is not null && checkpoint.Step?.BlockId == claim.BlockId &&
                    checkpoint.Fragment["businessReviewPending"]?.GetValue<bool>() == true;
            }
        }
    }

    // New scope exports, pending accepted tasks and concrete current global
    // findings retain bounded functional repair, never structural authority.
    private static void AuthorizeBusinessRepair(PlanningSession state, JsonObject review, string[] targets)
    {
        var construction = state.Construction!; var candidate = construction.Candidate!;
        if (candidate.BaseHash != PlanningConstruction.Hash(state.Plan) || state.EditablePaths is not null) return;
        if (candidate.AuthorizedPaths?.Any(TaskPlanRevisions.IsReconstructedTask) == true) return;
        var currentReview = review["candidateHash"]?.ToString() == candidate.Hash &&
            review["claimsHash"]?.ToString() == ConstructionClaimsHash(state) && BusinessSourcesAndContractsValid(state, review);
        var global = currentReview && candidate.Extension.Complete && review["purpose"]?.ToString() == PlanningConstruction.GlobalPurpose;
        var local = currentReview && !candidate.Extension.Complete && review["purpose"]?.ToString() == PlanningConstruction.LocalPurpose;
        var accepted = new TaskPlanSymbols(state.Plan ?? new()); var current = new TaskPlanSymbols(candidate.Plan);
        var paths = new List<string>(); var tasks = new List<string>();
        var readOnlyTargets = new List<string>();
        var citedScopes = new List<TaskPlanSymbols.Scope>();
        var citedReturns = new List<string>();
        var tentativeScope = false;
        foreach (var target in targets.Where(target => !candidate.TaskIds.Contains(target, StringComparer.Ordinal)))
        {
            if (target == candidate.Extension.Scope || target.StartsWith("output:", StringComparison.Ordinal) &&
                candidate.Extension.Outputs.Any(output => "output:" + output.Name == target)) continue;
            if (local && review["defectWitness"] is JsonObject && target.StartsWith("output:", StringComparison.Ordinal))
            {
                citedReturns.Add(target);
                continue;
            }
            // Check the relationship after all cited tasks have independently
            // qualified. A scope can explain an export without being editable.
            if (local && accepted.Scopes.SingleOrDefault(scope => scope.Path == target) is { Owner: not null } branch)
            {
                citedScopes.Add(branch);
                continue;
            }
            if (current.Scopes.Any(scope => scope.Path == target) && accepted.Scopes.All(scope => scope.Path != target))
            {
                var exports = current.Values.Keys.Where(path => path.StartsWith(target + "/outputs/", StringComparison.Ordinal)).ToArray();
                if (exports.Length == 0) return;
                paths.AddRange(exports); tentativeScope = true;
                continue;
            }
            if (!accepted.Tasks.TryGetValue(target, out var task) || !current.Tasks.TryGetValue(target, out var next) ||
                task.Scope.Path != next.Scope.Path || accepted.Phase(target) != current.Phase(target) ||
                !JsonNode.DeepEquals(PlanningConstruction.TaskNode(task.Task), PlanningConstruction.TaskNode(next.Task))) return;
            var owner = PlanningCompactConstruction.RepairTargetOwner(state, accepted, task.Task, local && review["defectWitness"] is JsonObject);
            if (owner is null) return;
            var pending = owner.Fragment["businessReviewPending"]?.GetValue<bool>() == true;
            if (!pending)
            {
                if (!ReviewedTarget(owner, target)) return;
                // A local finding can cite the earlier reviewed producer as evidence
                // for a repair at its pending consumer. Only the consumer is editable.
                if (local) { readOnlyTargets.Add(target); continue; }
                if (!global) return;
            }
            var offered = TaskRepairPaths(accepted, task.Task, offerMissingGuard: pending).ToList();
            // An assertion-only task has no output binding. The pending
            // finding permits an additional conjunct, never a replacement.
            if (local && pending && review["defectWitness"] is JsonObject &&
                owner.Step?.BlockId is { } block && block == construction.Compact!.CurrentBlockId &&
                PlanningRepairPatch.IsPredicateAssertion(task.Task))
                offered.Add("/tasks/" + target + "/requires");
            if (local && pending && task.Task.Kind == "transform")
            {
                if (task.Task.Requires is null) offered.Add("/tasks/" + target + "/requires");
                var bindings = current.Values.Values.Select(site => site.Value)
                    .Concat(candidate.Plan.Choices.SelectMany(choice => choice.Alternatives).Select(alternative => alternative.Value));
                if (!bindings.SelectMany(TaskPlanCompiler.Values).Any(value => value.Kind == "output" && value.Source == target))
                    offered.Add("/tasks/" + target + "/resultType");
            }
            if (offered.Count == 0) return;
            paths.AddRange(offered); tasks.Add(target);
        }
        // The return documents the effect of a pending repair. It grants no
        // edit to the binding itself or to any reviewed upstream producer.
        if (citedReturns.Count > 0)
        {
            var seeds = tasks.Concat(candidate.TaskIds.Where(id => targets.Contains(id, StringComparer.Ordinal))).ToArray();
            if (seeds.Length == 0 || seeds.Any(id => !current.Tasks.ContainsKey(id))) return;
            var affected = new TaskPlanDependencies(current).Impact(seeds, includeOrder: false).Unavailable;
            foreach (var target in citedReturns)
            {
                var name = target[7..];
                var before = state.Plan?.Root.Outputs.SingleOrDefault(output => output.Name == name);
                var after = candidate.Plan.Root.Outputs.SingleOrDefault(output => output.Name == name);
                if (before is null || after is null || !TaskPlanRevisions.Same(before.Value, after.Value) ||
                    !TaskPlanCompiler.Values(after.Value).Any(value => value.Kind is "output" or "present" &&
                        value.Source is { } source && affected.Contains(source))) return;
                readOnlyTargets.Add(target);
            }
        }
        foreach (var branch in citedScopes)
        {
            var exportsCitedProducer = branch.Source.Outputs.SelectMany(output => TaskPlanCompiler.Values(output.Value))
                .Any(value => value is { Kind: "output", Source: { } source } && CitedRepairableTask(source) &&
                    accepted.Tasks.TryGetValue(source, out var producer) && producer.Scope.Path == branch.Path);
            if (!(CitedRepairableTask(branch.Owner!.Id) || exportsCitedProducer) ||
                current.Scopes.SingleOrDefault(scope => scope.Path == branch.Path) is not { } proposed ||
                !JsonNode.DeepEquals(PlanningConstruction.Node(branch.Source, PlanningJsonContext.Default.TaskScope),
                    PlanningConstruction.Node(proposed.Source, PlanningJsonContext.Default.TaskScope))) return;
            readOnlyTargets.Add(branch.Path);
        }
        if (tentativeScope || local && readOnlyTargets.Count > 0)
            foreach (var target in targets.Where(target => candidate.TaskIds.Contains(target, StringComparer.Ordinal)))
            {
                if (!current.Tasks.TryGetValue(target, out var task)) return;
                if (candidate.AuthorizedPaths is { Count: > 0 } issued)
                    paths.AddRange(issued.Where(path => path.StartsWith("/tasks/" + target + "/", StringComparison.Ordinal)));
                else
                    paths.AddRange(TaskRepairPaths(current, task.Task, offerMissingGuard: local && !accepted.Tasks.ContainsKey(target)));
            }
        // A finding on a conditional can require both a changed guard and changed
        // inputs to the producer which implements its selected branch's returns.
        // Only a direct, unambiguous producer in that branch qualifies.
        if (local && (paths.Count > 0 || candidate.AuthorizedPaths is { Count: > 0 }))
            foreach (var branch in current.Scopes.Where(branch => branch.Owner is { Kind: "conditional" } owner &&
                targets.Contains(owner.Id, StringComparer.Ordinal) &&
                (tasks.Contains(owner.Id) || candidate.TaskIds.Contains(owner.Id)) && !readOnlyTargets.Contains(owner.Id)))
            {
                var producers = branch.Source.Outputs.SelectMany(output => TaskPlanCompiler.Values(output.Value))
                    .Where(value => value.Kind == "output").Select(value => value.Source).Distinct().ToArray();
                if (producers is not [string id] || !current.Tasks.TryGetValue(id, out var producer) ||
                    producer.Scope.Path != branch.Path || producer.Task.Kind is not ("operation" or "transform" or "call")) continue;
                if (accepted.Tasks.TryGetValue(id, out var prior))
                {
                    var owner = construction.Checkpoints.LastOrDefault(checkpoint => checkpoint.TaskIds.Contains(id));
                    if (owner?.Step is not { } step || step.BlockId != construction.Compact!.CurrentBlockId ||
                        owner.InvalidatedTaskIds.Contains(id) || owner.Fragment["businessReviewPending"]?.GetValue<bool>() != true ||
                        owner.Fragment["tasks"] is not JsonArray snapshots || prior.Scope.Path != branch.Path ||
                        !snapshots.Any(snapshot => snapshot?["id"]?.ToString() == id &&
                            JsonNode.DeepEquals(snapshot, PlanningConstruction.Node(producer.Task, PlanningJsonContext.Default.PlanTask))) ||
                        !JsonNode.DeepEquals(PlanningConstruction.Node(prior.Task, PlanningJsonContext.Default.PlanTask),
                            PlanningConstruction.Node(producer.Task, PlanningJsonContext.Default.PlanTask))) continue;
                }
                else if (!candidate.TaskIds.Contains(id)) continue;
                paths.Add("/tasks/" + id + "/inputs");
                tasks.Add(id);
            }
        // A whole-task finding has no structural diagnostic path. For a
        // tentative invocation offer the same bounded input edit as for an
        // accepted invocation, instead of regenerating its entire fragment.
        if (paths.Count == 0 && global && candidate.AuthorizedPaths is null &&
            targets.All(id => candidate.TaskIds.Contains(id, StringComparer.Ordinal) &&
                current.Tasks.TryGetValue(id, out var site) && site.Task.Kind is "operation" or "call" && site.Task.Inputs.Count > 0))
            paths.AddRange(targets.Select(id => "/tasks/" + id + "/inputs"));
        if (paths.Count == 0) return;
        var authorized = (candidate.AuthorizedPaths ?? []).Concat(paths).Distinct(StringComparer.Ordinal).ToList();
        try { TaskPlanRevisions.ValidateEditablePaths(new() { Plan = candidate.Plan, Catalog = state.Catalog }, authorized); }
        catch (ArgumentException) { return; }
        candidate.AuthorizedPaths = authorized;
        candidate.TaskIds = candidate.TaskIds.Concat(tasks).Distinct(StringComparer.Ordinal).ToList();
        review["pendingRepairPaths"] = new JsonArray(paths.Select(path => (JsonNode?)JsonValue.Create(path)).ToArray());
        if (readOnlyTargets.Count > 0)
            review["readOnlyTargets"] = new JsonArray(readOnlyTargets.Select(target => (JsonNode?)JsonValue.Create(target)).ToArray());

        bool CitedRepairableTask(string id) => tasks.Contains(id, StringComparer.Ordinal) ||
            targets.Contains(id, StringComparer.Ordinal) && candidate.TaskIds.Contains(id, StringComparer.Ordinal) &&
            candidate.AuthorizedPaths?.Any(path => path.StartsWith("/tasks/" + id + "/", StringComparison.Ordinal)) == true;

        bool ReviewedTarget(PlanningConstructionCheckpoint owner, string target)
        {
            if (ReviewedCheckpoint(state, owner) is not null) return true;
            var block = construction.Compact!.Blocks?.SingleOrDefault(block => block.Id == owner.Step?.BlockId);
            return block?.CompletionCheckpoint > owner.Sequence && PlanningCompactConstruction.BusinessBlockReview(state, block) is { } review &&
                (review["context"]?["verification"] is not null
                    ? review["reviewedTaskIds"]!.AsArray().Any(id => id?.ToString() == target)
                    : review["context"]?["actions"] is JsonArray actions && actions.Any(action => action?["id"]?.ToString() == target));
        }

        static IEnumerable<string> TaskRepairPaths(TaskPlanSymbols symbols, PlanTask task, bool offerMissingGuard = false) => task.Kind switch
        {
            "transform" => ["/tasks/" + task.Id + "/inputs", "/tasks/" + task.Id + "/objective"],
            "operation" or "call" when offerMissingGuard && task.Requires is null => ["/tasks/" + task.Id + "/inputs", "/tasks/" + task.Id + "/requires"],
            "operation" or "call" => ["/tasks/" + task.Id + "/inputs"],
            _ => symbols.Values.Keys.Where(path => path.StartsWith("/tasks/" + task.Id + "/outputs/", StringComparison.Ordinal) ||
                task.Kind == "foreach" && path == "/tasks/" + task.Id + "/items" ||
                task.Kind == "conditional" && path == "/tasks/" + task.Id + "/condition")
        };
    }

    // Unsupported targets retain evidence-only authority.
    private static async Task RetrieveBusinessFindingEvidenceAsync(PlanningSession state, IPlanningRuntime runtime, CancellationToken ct)
    {
        await ReserveConstructionReviewAsync(state, runtime, ct);
        var context = PlanningBusinessProjection.Build(state, state.Construction!.Candidate!.Extension.Complete);
        var prior = state.Construction.Candidate.Reviews.Last(review => review["outcome"]?.ToString() == "needs_change");
        context["finding"] = prior["response"]!["decision"]!.DeepClone();
        var addresses = BusinessReviewReconsiderationEvidence(state);
        if (addresses.Length == 0) { Stop(state); return; }
        var schema = PlanningSchemas.Object(("patch", PlanningSchemas.Type("null")),
            ("evidenceRequests", PlanningSchemas.Nullable(PlanningSchemas.Array(PlanningSchemas.Enum(addresses), 1, PlanningOptimizationThresholds.Maximum(state, 8)))),
            ("clarifications", PlanningSchemas.Nullable(PlanningSchemas.Clarifications(PlanningTokenThresholds.OptimizationAdvisory(state.Request)))));
        var request = state.PendingCall?.Request ?? PlanningCompactConstruction.Request(
            "Use the existing original-evidence action to examine this business finding. Accepted work is immutable here: patch is null. Request exact evidence addressing the cited obligation or implementation when the finding needs reconsideration on the unchanged facts; otherwise clarify the missing business fact. No evidence grants editing or execution authority.",
            context, schema, "replan");
        using var accounting = new PlanningCorrectionAttempt(state, correcting: false);
        var response = await PlanningModelCalls.CallAsync(state, runtime, "replan", request.Prompt,
            request.StructuredOutputSchema!.AsObject(), ct, correction: accounting);
        if (response["evidenceRequests"] is JsonArray evidence && response["clarifications"] is null &&
            TryPrepareBusinessReviewReconsideration(state, evidence.Select(address => address!.ToString()).ToArray()))
        { accounting.EvidenceAccepted(); return; }
        if (response["clarifications"] is JsonArray questions && response["evidenceRequests"] is null)
        {
            var parsed = questions.Deserialize(PlanningJsonContext.Default.ListPlanningQuestion)!;
            PlanningClarifications.Suspend(state, parsed); state.PendingQuestions = parsed; state.Status = PlanningStatus.Clarification;
            accounting.EvidenceAccepted(); return;
        }
        state.Diagnostics = state.Construction.Candidate.Diagnostics;
        Stop(state);
    }

}
