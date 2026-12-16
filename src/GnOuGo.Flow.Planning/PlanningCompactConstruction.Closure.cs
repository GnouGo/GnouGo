using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    // A retained claim can propose final review; it cannot establish business
    // closure or authority for another transition. Rollback invalidates these
    // checkpoint associations along with the affected requirement.
    internal static bool RequirementCompletionClaimed(PlanningSession state, string id)
        => state.Construction!.Requirements.Single(item => item.Id == id).Status == "closed" || CompletionClaims(state, id).Any();

    internal static bool CanClaimRequirementCompletion(PlanningSession state, string id)
        => state.Construction!.Requirements.Single(item => item.Id == id).Status != "closed" &&
            !CompletionClaims(state, id).Any(checkpoint => checkpoint.PlanHash == PlanningConstruction.Hash(state.Plan));

    private static IEnumerable<PlanningConstructionCheckpoint> CompletionClaims(PlanningSession state, string id)
    {
        var construction = state.Construction!;
        var requirement = construction.Requirements.Single(item => item.Id == id);
        return construction.Checkpoints.Where(checkpoint =>
            checkpoint.InvalidatedTaskIds.Count == 0 && requirement.Checkpoints.Contains(checkpoint.Sequence) &&
            checkpoint.RequirementIds.Contains(id, StringComparer.Ordinal) &&
            checkpoint.ClosedRequirementIds?.Contains(id, StringComparer.Ordinal) == true &&
            checkpoint.Step?.CloseRequirementIds.Contains(id, StringComparer.Ordinal) == true);
    }

    internal static bool CompletionOnly(PlanningSession state) =>
        state.Construction!.Requirements.Count > 0 && state.Construction.Requirements.All(requirement => RequirementCompletionClaimed(state, requirement.Id)) &&
        State(state).ReplacementScope is null && !state.Diagnostics.Any(diagnostic => diagnostic.Required) &&
        state.Plan is { } plan && plan.Choices.All(choice => choice.Selected is not null) &&
        State(state).Sources.All(source => source.Kind is not ("page" or "answer_page" or "revision_page") || source.Indexed) &&
        IntentDeclarationsComplete(State(state)) &&
        State(state).SuspendedSteps?.Any(step => step.Status is "waiting" or "resuming") != true &&
        (state.Requirements?.Outputs ?? []).Where(output => output.Required).All(output => plan.Root.Outputs.Any(binding => binding.Name == output.Name)) &&
        RebuildTasksPresent(state, plan);

    private static bool RebuildTasksPresent(PlanningSession state, TaskPlan plan)
    {
        var required = state.Construction!.RebuildTasks;
        if (required.Count == 0) return true;
        var symbols = new TaskPlanSymbols(plan);
        return required.All(task => symbols.Tasks.ContainsKey(task.Id));
    }

    // A user answer may introduce a new obligation while the unchanged graph is
    // under final review. An input patch to that old closure cannot add its work.
    internal static bool ReopenClosureForAnswer(PlanningSession state)
    {
        var construction = state.Construction!;
        var compact = State(state);
        if (state.EditablePaths is not null || state.PendingCall is not null || state.ApprovedHash is not null ||
            compact.CurrentBlockId is not null || compact.ReplacementScope is not null ||
            compact.CurrentStep is not { Kind: "close", Scope: "/root", BlockId: null } step ||
            construction.Candidate is not { BusinessReviewed: false, Extension.Complete: true } candidate ||
            !construction.OpenScopes.Contains("/root", StringComparer.Ordinal) ||
            candidate.BaseHash != step.BaseHash || candidate.Hash != step.BaseHash ||
            candidate.Hash != PlanningConstruction.Hash(state.Plan) || candidate.Hash != PlanningConstruction.Hash(candidate.Plan) ||
            !candidate.Reviews.Any(review => review["purpose"]?.ToString() == "construction_transition" &&
                review["outcome"]?.ToString() is ("selected_closure" or "prepared_closure") && review["baseline"]?.ToString() == step.BaseHash))
            return false;
        var added = construction.Requirements.Where(requirement => requirement.Status == "remaining" &&
            !step.RequirementIds.Contains(requirement.Id, StringComparer.Ordinal) &&
            compact.RequirementSources.TryGetValue(requirement.Id, out var sources) &&
            sources.Any(id => id.StartsWith("answer:", StringComparison.Ordinal))).Select(requirement => requirement.Id).ToArray();
        if (added.Length == 0) return false;
        ArchiveTentativeStep(state, step, "The accepted answer added work after this final closure was selected: " + string.Join(", ", added));
        compact.RejectedSteps[^1]["additionalRequirements"] = new JsonArray(added.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
        return true;
    }

    private static int OpenDescendants(PlanningSession state, TaskPlanSymbols symbols, string path) =>
        state.Construction!.OpenScopes.Count(open =>
        {
            for (var parent = symbols.FindScope(open)?.Parent; parent is not null; parent = parent.Parent)
                if (parent.Path == path) return true;
            return false;
        });

    private static bool ScopeWithin(TaskPlan plan, string path, string boundary)
    {
        for (var scope = new TaskPlanSymbols(plan).Scopes.SingleOrDefault(scope => scope.Path == path); scope is not null; scope = scope.Parent)
            if (scope.Path == boundary) return true;
        return false;
    }

    // This prepares only a structural candidate. The caller still runs the ordinary
    // preflight, final output checks when applicable, and mandatory scoped review.
    internal static PlanningSession? PrepareSelectedClosure(PlanningSession state)
    {
        if (state.PendingCall is not null ||
            state.Construction!.Candidate is not null || state.EditablePaths is not null || state.Diagnostics.Any(item => item.Required)) return null;
        var construction = state.Construction!;
        var compact = State(state);
        if (compact.CurrentStep?.BlockId is not null) return PrepareSelectedBusinessBlockClosure(state);
        if (compact.CurrentStep is not { Kind: "close", DiscoveryComplete: true, CloseScopes: not null } step ||
            step.BaseHash != PlanningConstruction.Hash(state.Plan) || compact.ReplacementScope is not null ||
            compact.ResumingStepId is not null || step.ContinuationBinding is not null ||
            step.Inputs.Count > 0 || step.DependencyTaskIds.Count > 0 || step.ExpectedOutputs.Count > 0 ||
            compact.PendingCommitments.Any(item => item.Value.Count > 0)) return null;
        // Evidence notes remain attached to the selected claim for business review.
        // They do not add executable content for another model call to generate.
        if (HasUnfinishedRebuild(state)) return null;
        ValidateSelectedCloseScopes(state, step);
        if (step.CloseScopes.Count == 0 && !step.CloseRequirementIds.Any(id => CanClaimRequirementCompletion(state, id))) return null;
        var probe = JsonSerializer.Deserialize(JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession),
            PlanningJsonContext.Default.PlanningSession)!;
        // Ordinary application also owns initial TaskPlan/interface construction.
        // Preparing a selected claim must not require a model to initialize it again.
        probe.Construction!.Candidate = PlanningConstruction.Apply(probe, new()
        {
            Scope = step.Scope, RequirementIds = step.RequirementIds.ToList(), CloseScopes = step.CloseScopes.ToList(),
            Complete = step.CloseScopes.Contains("/root", StringComparer.Ordinal),
            CompleteBlock = step.CloseScopes.Contains("/root", StringComparer.Ordinal)
        });
        var plan = probe.Construction.Candidate.Plan;
        // Selection names desired public outputs, not their value expressions.
        // Only an existing binding can be preserved without a draft.
        if (step.OutputNames.Any(name => plan.Root.Outputs.All(output => output.Name != name)) ||
            step.CloseScopes.Contains("/root", StringComparer.Ordinal) &&
                ((state.Requirements!.Outputs ?? []).Any(output => output.Required && plan.Root.Outputs.All(binding => binding.Name != output.Name)) ||
                 plan.Choices.Any(choice => choice.Selected is null) || compact.SuspendedSteps?.Any(Active) == true))
            return null;
        probe.Construction.Candidate.Reviews.Add(new JsonObject
        {
            ["purpose"] = "construction_transition", ["outcome"] = "selected_closure",
            ["reason"] = "An explicit completion claim selects this unchanged-plan closure; ordinary business review remains mandatory.",
            ["baseline"] = step.BaseHash, ["scope"] = step.Scope,
            ["requirements"] = new JsonArray(step.RequirementIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
            ["checkpoint"] = construction.Checkpoints.LastOrDefault()?.Sequence
        });
        return probe;
    }

    private static PlanningConstructionCheckpoint? AcceptedScopeCheckpoint(PlanningSession state, string path, TaskPlanSymbols? symbols = null)
    {
        var compact = State(state);
        if (path == "/root" || state.Plan is not { } plan || CurrentBlock(state) is not { CompletionCheckpoint: null } ||
            state.EditablePaths is not null || state.Diagnostics.Any(item => item.Required) ||
            compact.ReplacementScope is not null || compact.ResumingStepId is not null || compact.SuspendedSteps?.Any(Active) == true ||
            compact.PendingCommitments.Any(item => item.Value.Count > 0) ||
            !state.Construction!.OpenScopes.Contains(path, StringComparer.Ordinal) || HasUnfinishedRebuild(state)) return null;
        symbols ??= new TaskPlanSymbols(plan);
        var scope = symbols.FindScope(path);
        if (scope is null || scope.Source.Outputs.Count == 0 || OpenDescendants(state, symbols, path) != 0) return null;
        return BusinessBlockCheckpoints(state).LastOrDefault(checkpoint =>
            checkpoint.Step!.Scope == path || scope.Owner is { } owner && checkpoint.TaskIds.Contains(owner.Id));
    }

    private static bool CanReviewAcceptedBlock(PlanningSession state, TaskPlan? proposedOutputs = null) =>
        (proposedOutputs is null ? CanClaimCurrentBlockCompletion(state) : HasAcceptedCompletionBasis(state)) && state.EditablePaths is null &&
        state.Construction is { Compact: { ResumingStepId: null,
            CurrentStep: { ContinuationBinding: null } step } compact } &&
        (compact.ReplacementScope is null || proposedOutputs is null && ClaimsRebuiltReplacement(state, step)) &&
        !compact.PendingCommitments.Any(item => item.Value.Count > 0) &&
        step.OutputNames.All(name => (proposedOutputs ?? state.Plan!).Root.Outputs.Count(output => output.Name == name) == 1) &&
        !HasUnfinishedRebuild(state);

    // Historical declarations survive completion. Only outstanding restoration
    // findings prevent a claim from being submitted to the normal business judge.
    private static bool HasUnfinishedRebuild(PlanningSession state) => state.Construction!.RebuildTasks.Count > 0 &&
        (state.Plan is null || PlanningConstruction.RebuildFindings(state, state.Plan, complete: true).Any(finding => finding.Required));

    private static PlanningConstructionCheckpoint? RebuiltBlockContribution(PlanningSession state)
    {
        var compact = State(state);
        if (state.Construction!.RebuildTasks.Count == 0 || state.EditablePaths is not null || state.Diagnostics.Any(finding => finding.Required) ||
            compact.ResumingStepId is not null || compact.SuspendedSteps?.Any(Active) == true || compact.PendingCommitments.Any(item => item.Value.Count > 0) ||
            CurrentBlock(state) is not { CompletionCheckpoint: null } block ||
            compact.ReplacementScope is not null && (compact.ReplacementScope != "/root" || MatchingRejectedStep(state) is null ||
                compact.ReplacementRequirements is not { } requirements || !requirements.ToHashSet(StringComparer.Ordinal).SetEquals(block.RequirementIds))) return null;
        var checkpoint = BusinessBlockCheckpoints(state).Where(item => item.TaskIds.Count > 0).MaxBy(item => item.Sequence);
        return checkpoint?.PlanHash == PlanningConstruction.Hash(state.Plan) && !HasUnfinishedRebuild(state) ? checkpoint : null;
    }

    private static bool ClaimsRebuiltReplacement(PlanningSession state, PlanningConstructionStep step) =>
        step is { Kind: "close", Scope: "/root", CloseScopes.Count: 0, CloseRequirementIds.Count: 0, OutputNames.Count: 0 } &&
        RebuiltBlockContribution(state) is not null;

    private static PlanningSession? PrepareSelectedBusinessBlockClosure(PlanningSession state)
    {
        var construction = state.Construction!; var compact = State(state);
        if (compact.CurrentStep is not { Kind: "close", DiscoveryComplete: true, CloseScopes: not null } step ||
            step.BaseHash != PlanningConstruction.Hash(state.Plan) ||
            compact.ReplacementScope is not null && !WithdrewTentativeRequirementClosure(state) && !ClaimsRebuiltReplacement(state, step) ||
            compact.ResumingStepId is not null || step.ContinuationBinding is not null ||
            compact.PendingCommitments.Any(item => item.Value.Count > 0) || HasUnfinishedRebuild(state))
            return null;
        var claims = step.CloseRequirementIds;
        if (claims.Count > 0 && !HasAcceptedClaimInputs(state, step)) return null;
        var dependency = DependencyCompletionBasis(state);
        var checkpoint = step.ReuseScopeOutputs ? AcceptedScopeCheckpoint(state, step.Scope)
            : step.CloseScopes.Count == 0 && HasAcceptedCompletionBasis(state)
                ? BusinessBlockCheckpoints(state).LastOrDefault() ?? dependency.LastOrDefault() : null;
        if (checkpoint is null) return null;
        ValidateSelectedCloseScopes(state, step);
        var probe = CloneTransitionState(state);
        probe.Construction!.Candidate = PlanningConstruction.Apply(probe, new()
        {
            Scope = step.Scope, RequirementIds = (claims.Count > 0 ? claims : step.RequirementIds).ToList(),
            CloseScopes = step.CloseScopes.ToList(), CompleteBlock = !step.ReuseScopeOutputs
        });
        // Selecting an existing public output does not change its binding.
        // Missing or ambiguous bindings still require an ordinary draft.
        if (step.OutputNames.Any(name => probe.Construction.Candidate.Plan.Root.Outputs.Count(output => output.Name == name) != 1))
            return null;
        if (probe.Construction.Candidate.Hash != step.BaseHash) return null;
        var transition = new JsonObject
        {
            ["purpose"] = "construction_transition", ["outcome"] = step.ReuseScopeOutputs ? "selected_scope_closure" : "selected_business_block_completion",
            ["reason"] = step.ReuseScopeOutputs ? "The selection preserves the accepted leaf exports and keeps the business block open for review." :
                "The explicit block-completion claim preserves accepted work and requires ordinary business review. No workflow scope or original requirement is closed.",
            ["baseline"] = step.BaseHash, ["scope"] = step.Scope, ["block"] = step.BlockId,
            ["requirements"] = new JsonArray(probe.Construction.Candidate.Extension.RequirementIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
            ["checkpoint"] = checkpoint.Sequence
        };
        if (dependency.Length > 0)
        {
            transition["dependencyCheckpoints"] = new JsonArray(dependency.Select(item => (JsonNode?)JsonValue.Create(item.Sequence)).ToArray());
            transition["dependencyTaskIds"] = List(step.DependencyTaskIds);
        }
        probe.Construction.Candidate.Reviews.Add(transition);
        return probe;
    }

    private static bool HasAcceptedClaimInputs(PlanningSession state, PlanningConstructionStep step)
    {
        var compact = State(state);
        if (state.Plan is not { } plan || step.Scope != "/root" || !state.Construction!.OpenScopes.SequenceEqual(["/root"]) ||
            step.CloseScopes?.Count != 0 || step.ReuseScopeOutputs || step.Prerequisites?.Count > 0 ||
            step.OperationIds.Count > 0 || step.Inputs.Count == 0 ||
            compact.ReplacementScope is not null || compact.SuspendedSteps?.Any(Active) == true) return false;

        var sources = step.Inputs.Select(input => input.Source).OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (!sources.SetEquals(step.DependencyTaskIds)) return false;
        // The selection can reaffirm an existing public binding to one of these
        // exact inputs. A missing return or a different producer needs a draft.
        var contributions = BusinessBlockCheckpoints(state).Where(checkpoint => checkpoint.TaskIds.Any(sources.Contains)).ToArray();
        foreach (var name in step.OutputNames)
        {
            if (state.Requirements?.Outputs?.Count(output => output.Name == name) != 1 ||
                plan.Root.Outputs.Where(output => output.Name == name).ToArray() is not [var bound] ||
                bound.Value.Source is not { } producer || !step.Inputs.Any(input => TaskPlanRevisions.Same(bound.Value, input)) ||
                !contributions.Any(checkpoint => CheckpointProducerCurrent(state, checkpoint, producer))) return false;
        }
        var symbols = new TaskPlanSymbols(plan);
        return step.CloseRequirementIds.All(id => step.RequirementIds.Contains(id) && CanClaimRequirementCompletion(state, id) &&
                contributions.Any(checkpoint => checkpoint.RequirementIds.Contains(id))) &&
            step.Inputs.All(input => input is { Kind: "output", Source: { } source } &&
                (input.Port is not null || input.SelectedFields is null) &&
                CurrentProducerOwner(state.Construction.Checkpoints, source) is { } owner && contributions.Contains(owner) &&
                symbols.Tasks.TryGetValue(source, out var site) && site.Scope.Path == step.Scope) &&
            ClaimInputsResolve(state, step);
    }

    private static bool ClaimInputsResolve(PlanningSession state, PlanningConstructionStep step)
    {
        // A displayed port is a navigation choice. Prove the whole selection at
        // the compiler's actual frontier, including explicit ports and presence.
        var validation = InspectImportedInterfaces(state, step);
        return validation.Interfaces.TryGetValue(step.Scope, out var interfaces) && interfaces.Count == step.Inputs.Count;
    }

    internal static void ValidateSelectedCloseScopes(PlanningSession state, PlanningConstructionStep step)
    {
        if (step.ReuseScopeOutputs && (step.Kind != "close" || step.CloseScopes is not { Count: 1 } ||
            step.CloseScopes[0] != step.Scope || step.OutputNames.Count > 0 || step.Inputs.Count > 0 ||
            step.DependencyTaskIds.Count > 0 || step.CloseRequirementIds.Count > 0 || step.Prerequisites?.Count > 0 ||
            step.BlockId != State(state).CurrentBlockId || AcceptedScopeCheckpoint(state, step.Scope) is null))
            PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/step/reuseScopeOutputs", "Select an accepted leaf of the current block with its existing exports.");
        if (step.Kind != "close")
        {
            if (step.CloseScopes is not null)
                PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/step/closeScopes", "Only an explicit close selection chooses a closure target.");
            return;
        }
        if (step.CloseScopes is null || step.CloseScopes.Count > 1 ||
            !state.Construction!.OpenScopes.Contains(step.Scope, StringComparer.Ordinal) ||
            step.CloseScopes.Any(path => path != step.Scope) ||
            step.CloseScopes.Count == 1 && !ClosurePresentation(state, step).CloseScope)
            PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/step/closeScopes", "Choose requirement-only closure or the selected scope when its existing closure conditions permit it.");

        // A selected caller input can accompany accepted results, but it does
        // not itself prove a new contribution. Check an empty root claim before
        // asking for a draft that could only repeat an existing public binding.
        if (State(state).CurrentStep is null && state.EditablePaths is null && state.Plan is { } plan &&
            step is { Scope: "/root", BlockId: not null, CloseScopes.Count: 0, CloseRequirementIds.Count: 0, Inputs.Count: > 0 } &&
            step.Inputs.Any(input => input.Kind == "input") && plan.Root.Outputs.Count > 0 &&
            state.Requirements?.Outputs is { Count: > 0 } outputs && outputs.All(output => plan.Root.Outputs.Any(binding => binding.Name == output.Name)))
        {
            var probe = CloneTransitionState(state);
            var proposed = State(probe).CurrentStep = CloneStep(step);
            proposed.DiscoveryComplete = true;
            State(probe).PendingCommitments.Clear();
            if (!HasAcceptedCompletionBasis(probe))
                PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/step/closeRequirementIds",
                    "All public results are already bound. This empty claim lacks an eligible contribution. Select an open requirement, cite exact accepted dependency results without unrelated inputs, or address the remaining work.");
        }
    }

    internal static PlanningSession? PrepareReviewedClosure(PlanningSession state)
    {
        var construction = state.Construction!;
        var compact = State(state);
        if (!CompletionOnly(state) || state.PendingCall is not null || construction.Candidate is not null || compact.CurrentStep is not null)
            return null;
        var symbols = new TaskPlanSymbols(state.Plan!);
        // A path's textual depth is not its scope depth: task IDs are global.
        var boundary = construction.OpenScopes.FirstOrDefault(path => OpenDescendants(state, symbols, path) == 0 &&
            (path != "/root" || construction.OpenScopes.Count == 1));
        if (boundary is null || boundary == "/root" &&
            PlanningCompletionValidation.Assess(state, state.Plan!, publishWarnings: false).Diagnostics.Any(diagnostic => diagnostic.Required)) return null;
        var requirements = ClosureRequirements(state, symbols, boundary);
        // Mechanical closure must not substitute an unrelated first obligation
        // or silently omit a wider original set to fit the existing step bound.
        if (requirements.Length < 1) return null;
        var probe = JsonSerializer.Deserialize(JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession),
            PlanningJsonContext.Default.PlanningSession)!;
        var next = probe.Construction!.Compact!;
        next.CurrentStep = new()
        {
            BlockId = next.CurrentBlockId, Id = "step_" + (++next.NextStep), BaseHash = PlanningConstruction.Hash(state.Plan), Scope = boundary, Kind = "close",
            Objective = "Close this technically complete boundary; final business review still checks all original obligations.",
            RequirementIds = requirements.ToList(), DiscoveryComplete = true,
            CloseRequirementIds = requirements.ToList(), CloseScopes = [boundary]
        };
        probe.Construction!.Candidate = PlanningConstruction.Apply(probe, new()
        {
            Scope = boundary, CloseScopes = [boundary], Complete = boundary == "/root", CompleteBlock = boundary == "/root",
            RequirementIds = next.CurrentStep.RequirementIds.ToList()
        });
        probe.Construction.Candidate.Reviews.Add(new JsonObject
            {
                ["purpose"] = "construction_transition", ["outcome"] = "prepared_closure",
                ["reason"] = "All original obligations are claimed complete; close one technically ready leaf before mandatory final review.",
                ["baseline"] = next.CurrentStep.BaseHash, ["scope"] = boundary,
                ["requirements"] = new JsonArray(requirements.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
                ["checkpoint"] = construction.Checkpoints.LastOrDefault()?.Sequence
            });
        return probe;
    }

    internal static PlanningSession? PrepareAcceptedTransition(PlanningSession state) => PrepareAcceptedTransition(state, out _);

    internal static PlanningSession? PrepareAcceptedTransition(PlanningSession state, out string? resolution)
    {
        var next = AcceptedTransitions(state).FirstOrDefault();
        resolution = next?.Reason;
        return next?.State;
    }

    private sealed record AcceptedTransition(string Kind, string Reason, int? Checkpoint, PlanningSession State);

    // One request-local view owns transition precedence and applicability. It is
    // derived from existing checkpoints, never a persisted queue or another plan.
    private static IEnumerable<AcceptedTransition> AcceptedTransitions(PlanningSession state)
    {
        if (state.PendingCall is not null || state.Construction!.Candidate is not null || state.EditablePaths is not null ||
            state.ApprovedHash is not null) yield break;
        if (State(state).CurrentStep is { } step)
        {
            if (ReconsiderBoundReturns(state) is { } returns)
                yield return new("closure", "The selected returns already bind the accepted producers. Request global review.", null, returns);
            else if (step.DiscoveryComplete && PrepareSelectedClosure(state) is { } selectedClosure)
                yield return new("closure", "The selected closure has an exact host-prepared candidate.", null, selectedClosure);
            yield break;
        }
        if (state.Diagnostics.Any(item => item.Required)) yield break;
        if (State(state).ReplacementScope is not null)
        {
            if (PrepareMissingRetainedChild(state) is { } prerequisite)
                yield return new("reconstruction", "missing_original_inside_replacement_scope", null, prerequisite);
            yield break;
        }
        if (State(state).SuspendedSteps?.Any(item => Active(item) || item.Status == "implemented") == true)
        {
            var resumed = CloneTransitionState(state);
            if (ReconcileContinuations(resumed))
            {
                yield return new("navigation", "invalidate_stale_prerequisite_navigation", null, resumed);
                yield break;
            }
            if (TryResumeAcceptedBlockConsumer(resumed))
            {
                yield return new("consumer", "exact_accepted_binding_pending_block_review", resumed.Construction!.Checkpoints.LastOrDefault()?.Sequence, resumed);
                yield break;
            }
            if (TryResumeReviewedConsumer(resumed))
            {
                yield return new("consumer", "exact_reviewed_binding", resumed.Construction!.Checkpoints.LastOrDefault()?.Sequence, resumed);
                yield break;
            }
        }
        if (PrepareOrderedDependents(state) is { } restored)
        {
            yield return new("reconstruction", "restore_unchanged_ordered_dependents", null, restored);
            yield break;
        }
        // A retained consumer has precedence; do not close its boundary while its
        // exact missing value or its review is unresolved.
        foreach (var checkpoint in state.Construction.Checkpoints.AsEnumerable().Reverse())
            if (PrepareReviewedBoundaryTransition(state, checkpoint) is { } boundary)
                yield return new("boundary", "exact_reviewed_boundary_claim", checkpoint.Sequence, boundary);
        if (PrepareMissingRetainedChild(state) is { } restoration)
        {
            yield return new("reconstruction", "missing_original_in_closed_business_scope", null, restoration);
            yield break;
        }
        if (PrepareReviewedClosure(state) is { } closure)
            yield return new("closure", "all_original_obligations_claimed", null, closure);
        else if (ReviewedCompletionClaims(state) is { Length: > 0 } claims)
        {
            var selected = CloneTransitionState(state);
            SetCompletionStep(selected, claims);
            yield return new("closure", "reviewed_contributions_ready_for_global_review", null, selected);
        }
    }

    // Rollback invalidates ordering edges as well as value consumers. Once
    // the cited task has actually been repaired, a chain of unchanged
    // operations ordered after it can return as a single pending fragment.
    // Never choose a new input, restore a rejected target or close a claim.
    private static PlanningSession? PrepareOrderedDependents(PlanningSession state)
    {
        if (state.Plan is not { } plan || state.Catalog is null ||
            state.Construction is not { RebuildTasks.Count: > 0, Compact: { ResumingStepId: null } compact } construction ||
            compact.SuspendedSteps?.Any(item => Active(item) || item.Status == "implemented") == true || CurrentBlock(state) is not { CompletionCheckpoint: null } block ||
            construction.Invalidations.LastOrDefault() is not { } history ||
            construction.Checkpoints.LastOrDefault() is not { Step.BlockId: { } active } current ||
            active != block.Id || current.PlanHash != PlanningConstruction.Hash(plan)) return null;
        if (state.Request.Options["automatic_correction"]?.ToString() == "false" ||
            RebuildFinding(state)?["targets"] is not JsonArray { Count: 1 } targets ||
            targets[0]?.ToString() is not { } target || history.Tasks.SingleOrDefault(task => task.Id == target) is not { } rejected ||
            history.Scopes.SingleOrDefault(scope => scope.Tasks.Contains(target)) is not { } placement ||
            !construction.OpenScopes.Contains(placement.Path)) return null;
        var symbols = new TaskPlanSymbols(plan);
        var restored = construction.Checkpoints.SkipWhile(cp => cp.BaseHash != history.AfterHash).ToArray();
        if (!symbols.Tasks.TryGetValue(target, out var replacement) || replacement.Scope.Path != placement.Path ||
            JsonNode.DeepEquals(PlanningConstruction.TaskNode(rejected), PlanningConstruction.TaskNode(replacement.Task)) ||
            !restored.Any(cp => cp.TaskIds.Contains(target)) ||
            restored.Any(cp => cp.Step?.BlockId != active || cp.Fragment["businessReviewPending"]?.GetValue<bool>() != true)) return null;

        var tasks = new List<PlanTask>();
        var previous = target;
        foreach (var id in placement.Tasks.SkipWhile(id => id != target).Skip(1))
        {
            if (history.Tasks.SingleOrDefault(task => task.Id == id) is not { Kind: "operation", Operation: { } operation } task ||
                task.DependsOn is not [var dependency] || dependency != previous ||
                TaskPlanCompiler.Values(task).Any(value => value.Source is not null) ||
                construction.RebuildTasks.SingleOrDefault(item => item.Id == id) is not { } original ||
                !JsonNode.DeepEquals(PlanningConstruction.TaskNode(task), PlanningConstruction.TaskNode(original)) ||
                !construction.Checkpoints.Any(cp => cp.InvalidatedTaskIds.Contains(id) && cp.TaskIds.Contains(id) &&
                    cp.Step?.BlockId == active && cp.Step.Scope == placement.Path && cp.Step.OperationIds.Contains(operation) &&
                    cp.Fragment["businessReviewPending"]?.GetValue<bool>() == true) || FindContract(state, operation) is null) break;
            if (symbols.Tasks.TryGetValue(id, out var existing))
            {
                if (tasks.Count > 0 || existing.Scope.Path != placement.Path ||
                    !JsonNode.DeepEquals(PlanningConstruction.TaskNode(task), PlanningConstruction.TaskNode(existing.Task))) break;
            }
            else tasks.Add(task);
            if (tasks.Count == construction.Limits.MaxTasksPerDraft) break;
            previous = id;
        }
        if (tasks.Count == 0) return null;
        var probe = CloneTransitionState(state);
        var step = BlockStep(probe, placement.Path);
        step.Kind = "operation";
        step.OperationIds = tasks.Select(task => task.Operation!).Distinct(StringComparer.Ordinal).ToList();
        step.DependencyTaskIds = [tasks[0].DependsOn.Single()];
        step.DiscoveryComplete = true;
        try
        {
            ValidateSelection(probe, step);
            State(probe).NextStep++;
            State(probe).CurrentStep = step;
            var fragment = new PlanningConstructionExtension { Scope = step.Scope, RequirementIds = [.. step.RequirementIds],
                Tasks = tasks, CompleteBlock = false };
            var candidate = PlanningConstruction.Apply(probe, fragment);
            PlanningConstruction.PreserveAccepted(probe, candidate.Plan);
            ValidateExtension(probe, candidate);
            if (PlanningConstruction.PreviouslyRejected(probe, candidate) ||
                PlanningConstruction.RebuildFindings(probe, candidate.Plan, complete: false).Any(finding => finding.Required) ||
                TaskPlanCompiler.ValidateConstruction(candidate.Plan, state.Catalog, state.Request, candidate.OpenScopes.ToHashSet(StringComparer.Ordinal),
                    declaredOutputs: state.Requirements?.Outputs).Diagnostics.Any(finding => finding.Required)) return null;
            StageCommitments(probe, null, candidate);
            probe.Construction!.Candidate = candidate;
            return probe;
        }
        catch (PlanningResponseException) { return null; }
    }

    // Older checkpoints could close a rebuilt scope before all its original
    // children returned. Reconstruct only an immutable, effect-free child of
    // this block's accepted owner. The scoped candidate needs a new review.
    internal static PlanningSession? PrepareMissingRetainedChild(PlanningSession state)
    {
        if (state.Plan is not { } plan || state.Catalog is null || state.EditablePaths is not null ||
            state.PendingCall is not null || state.ApprovedHash is not null || state.Diagnostics.Any(d => d.Required) ||
            state.Construction is not { Candidate: null, RebuildTasks.Count: > 0,
                Compact: { CurrentStep: null, ResumingStepId: null } compact } construction ||
            compact.SuspendedSteps?.Any(Active) == true || CurrentBlock(state) is not { CompletionCheckpoint: null } block) return null;
        var replacement = compact.ReplacementScope;
        if (replacement is not null && (MatchingRejectedStep(state) is null || !construction.OpenScopes.Contains(replacement) ||
            compact.ReplacementRequirements is not { } requirements ||
            !requirements.ToHashSet(StringComparer.Ordinal).SetEquals(block.RequirementIds))) return null;
        var symbols = new TaskPlanSymbols(plan);
        foreach (var placement in construction.RebuildScopes.Where(scope => !construction.OpenScopes.Contains(scope.Path)))
        {
            if (replacement is not null && !ScopeWithin(plan, placement.Path, replacement) ||
                symbols.Scopes.FirstOrDefault(scope => scope.Path == placement.Path)?.Owner is not { } owner ||
                !construction.Checkpoints.Any(checkpoint => checkpoint.Step?.BlockId == block.Id && checkpoint.InvalidatedTaskIds.Count == 0 &&
                    checkpoint.TaskIds.Contains(owner.Id) && checkpoint.ClosedScopes.Contains(placement.Path))) continue;
            foreach (var id in placement.Tasks.Concat(placement.Always).Where(id => !symbols.Tasks.ContainsKey(id)))
            {
                if (construction.RebuildTasks.SingleOrDefault(task => task.Id == id) is not { } original ||
                    construction.Invalidations.LastOrDefault(item => item.Tasks.Any(task => task.Id == id)) is not { } history ||
                    !history.Scopes.Any(scope => scope.Path == placement.Path &&
                        (placement.Always.Contains(id) ? scope.Always : scope.Tasks).Contains(id)) ||
                    !JsonNode.DeepEquals(PlanningConstruction.Node(original, PlanningJsonContext.Default.PlanTask),
                        PlanningConstruction.Node(history.Tasks.Single(task => task.Id == id), PlanningJsonContext.Default.PlanTask))) continue;
                var tasks = TaskPlanRevisions.Tasks(new TaskScope { Tasks = [original] }).ToArray();
                if (tasks.Any(task => symbols.Tasks.ContainsKey(task.Id) || task.Kind is not ("value" or "sequence" or "conditional" or "foreach" or "parallel") ||
                    task.Operation is not null || task.Group is not null)) continue;
                var probe = CloneTransitionState(state);
                var cloned = State(probe);
                cloned.CurrentStep = new() { Id = "step_" + ++cloned.NextStep, Kind = original.Kind, Scope = placement.Path,
                    Objective = block.Objective, RequirementIds = block.RequirementIds.ToList(), ExpectedOutputs = block.ExpectedResults.ToList(),
                    BlockId = block.Id, DiscoveryComplete = true, BaseHash = PlanningConstruction.Hash(plan) };
                var extension = new PlanningConstructionExtension { Scope = placement.Path, CompleteBlock = false };
                (placement.Always.Contains(id) ? extension.Always : extension.Tasks).Add(original);
                try
                {
                    var candidate = PlanningConstruction.Apply(probe, extension);
                    PlanningConstruction.PreserveAccepted(probe, candidate.Plan);
                    ValidateExtension(probe, candidate);
                    if (PlanningConstruction.PreviouslyRejected(probe, candidate) ||
                        PlanningConstruction.RebuildFindings(probe, candidate.Plan, complete: false).Any(finding => finding.Required) ||
                        TaskPlanCompiler.ValidateConstruction(candidate.Plan, state.Catalog, state.Request, candidate.OpenScopes.ToHashSet(StringComparer.Ordinal),
                            declaredOutputs: state.Requirements?.Outputs).Diagnostics.Any(finding => finding.Required)) continue;
                    candidate.AuthorizedPaths = ["/tasks/" + owner.Id];
                    if (replacement is not null)
                        candidate.Reviews.Add(new JsonObject { ["purpose"] = "retained_prerequisite", ["taskId"] = id,
                            ["replacementScope"] = replacement, ["baseline"] = candidate.BaseHash });
                    probe.Construction!.Candidate = candidate;
                    PlanningConstruction.PreserveAccepted(probe, candidate.Plan);
                    return probe;
                }
                catch (PlanningResponseException) { /* Another remaining obligation can still be selected normally. */ }
            }
        }
        return null;
    }

    internal static JsonObject SelectionDecision(PlanningSession state, JsonObject? continuation = null)
    {
        var compact = State(state);
        var reason = state.Diagnostics.Any(d => d.Required) ? "resolve_retained_diagnostic" :
            compact.SuspendedSteps?.LastOrDefault(item => item.Status == "waiting") is not null ? "resolve_unproven_consumer_binding" :
            CompletionOnly(state) ? "resolve_unproven_closure" : "select_next_business_action";
        var result = new JsonObject { ["kind"] = "semantic_selection", ["reason"] = reason,
            ["baseline"] = PlanningConstruction.Hash(state.Plan),
            ["acceptedCheckpoint"] = state.Construction!.Checkpoints.LastOrDefault()?.Sequence ?? 0 };
        {
            if (LocalComputationEligibility(state) is { } local)
                result["localComputations"] = local;
            if (reason == "resolve_unproven_consumer_binding" && continuation?["status"]?.ToString() == "waiting")
            {
                result["reason"] = "resolve_current_prerequisite";
                result["continuationId"] = continuation["id"]!.DeepClone();
                result["prerequisite"] = continuation["prerequisite"]!.DeepClone();
            }
        }
        result["reviewedTransitions"] = new JsonArray(AcceptedTransitions(state).Take(4).Select(item => (JsonNode)new JsonObject
            { ["kind"] = item.Kind, ["reason"] = item.Reason, ["checkpoint"] = item.Checkpoint }).ToArray());
        return result;
    }

    private static JsonObject? LocalComputationEligibility(PlanningSession state) =>
        state.Catalog is { } catalog
            ? new JsonObject
            {
                ["basis"] = "catalog_eligibility_only", ["value"] = catalog.AllowedStepTypes.Contains("set"),
                ["extract"] = catalog.AllowedStepTypes.Contains("mapping.dynamic"),
                ["interpret"] = catalog.AllowedStepTypes.Contains("llm.call") && catalog.AllowedStepTypes.Contains("template.render")
            } : null;

    private static string[] ClosureRequirements(PlanningSession state, TaskPlanSymbols symbols, string boundary)
    {
        var originals = state.Requirements!.Outcomes;
        if (boundary == "/root") return originals.Select(requirement => requirement.Id).ToArray();
        var scope = symbols.Scopes.Single(item => item.Path == boundary);
        var tasks = symbols.Tasks.Where(item => Within(item.Value.Scope)).Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
        for (var owner = scope; owner is not null; owner = owner.Parent)
            if (owner.Owner is { } task) tasks.Add(task.Id);
        var publicOutputs = state.Plan!.Root.Outputs.Where(output => TaskPlanCompiler.Values(output.Value)
            .Any(value => value.Kind is "output" or "present" && value.Source is { } id && tasks.Contains(id)))
            .Select(output => output.Name).ToHashSet(StringComparer.Ordinal);
        var groupId = state.Plan.Groups.SingleOrDefault(group => ReferenceEquals(group.Body, scope.Source))?.Id;
        var checkpoints = state.Construction!.Checkpoints.Where(checkpoint =>
            checkpoint.TaskIds.Any(tasks.Contains) || checkpoint.ImportedTaskIds.Any(tasks.Contains) ||
            checkpoint.Step is { } step && symbols.Scopes.SingleOrDefault(item => item.Path == step.Scope) is { } selected && Within(selected) ||
            groupId is not null && checkpoint.Fragment["groups"] is JsonArray groups && groups.Any(group => group?.ToString() == groupId) ||
            checkpoint.Fragment["scope"]?.ToString() == "/root" && checkpoint.Fragment["outputs"] is JsonArray outputs &&
                outputs.Any(output => output?["name"] is JsonValue name && publicOutputs.Contains(name.ToString()))).ToArray();
        // Work without an accepted association needs explicit
        // selection; task type or objective prose cannot invent that association.
        if (tasks.Any(id => !checkpoints.Any(checkpoint => checkpoint.TaskIds.Contains(id, StringComparer.Ordinal)))) return [];
        var ids = checkpoints.SelectMany(checkpoint => checkpoint.RequirementIds).ToHashSet(StringComparer.Ordinal);
        if (ids.Any(id => originals.All(requirement => requirement.Id != id))) return [];
        return originals.Where(requirement => ids.Contains(requirement.Id)).Select(requirement => requirement.Id).ToArray();

        bool Within(TaskPlanSymbols.Scope item)
        {
            for (var current = item; current is not null; current = current.Parent)
                if (current.Path == boundary) return true;
            return false;
        }
    }

    private static JsonObject AcceptedExportDirectory(PlanningSession state, TaskPlanSymbols.Scope scope)
    {
        var version = ScopeInterfaceVersion(state.Plan!, state.Construction!.OpenScopes, scope.Path);
        var directory = new JsonObject
        {
            ["basis"] = "accepted_declarations", ["count"] = scope.Source.Outputs.Count,
            ["names"] = new JsonArray(scope.Source.Outputs.Take(8).Select(output => (JsonNode?)JsonValue.Create(output.Name)).ToArray())
        };
        if (scope.Source.Outputs.Count > 0)
            directory["evidence"] = ScopeInterfaceAddress(scope.Path, false, version, 0);
        return directory;
    }
}
