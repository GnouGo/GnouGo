using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal sealed class PlanningConstructionResponse
{
    public string? BaseHash { get; set; }
    public PlanningRequirements? Requirements { get; set; }
    public PlanningConstructionExtension? Extension { get; set; }
    public List<PlanningDiscoveryRequest>? DiscoveryRequests { get; set; }
    public List<PlanningQuestion>? Clarifications { get; set; }
    public List<string>? EvidenceRequests { get; set; }
    public string? RollbackTask { get; set; }
    public string? RollbackReason { get; set; }
    public List<PlanningConstructionCommitment>? Commitments { get; set; }
    public string? ReselectStep { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PlanningConstructionResponse))]
internal partial class ConstructionJsonContext : JsonSerializerContext;

public sealed partial class HybridWorkflowPlanner
{
    private static void ReviseConstruction(PlanningSession state, PlanningCommand command)
    {
        var construction = state.Construction!;
        if (command.RequestId is not null)
        {
            ReconsiderBoundaryReview(state, command);
            return;
        }
        PlanningConstruction.DiscardCandidateInvalidations(state);
        if (command.PreserveRequirements != true)
        {
            var previous = construction.Compact!;
            // A user-authorized intent revision starts fresh implementation work,
            // while immutable business identities and cumulative progress remain historical.
            construction.Compact = new() { Blocks = previous.Blocks, NextStep = previous.NextStep, Progress = previous.Progress };
        }
        else if (construction.Compact is { } compactRevision)
        { compactRevision.CurrentStep = null; compactRevision.PendingCommitments.Clear(); }
        construction.Candidate = null;
        construction.RevisionGuidance = null;
        construction.PendingReviewContext = null; construction.PendingReviewHash = null;
        construction.Evidence = null; construction.EvidenceRequests.Clear(); construction.Complete = false;
        state.PendingQuestions = null; state.ApprovedHash = null; state.Graph = null; Invalidate(state);
        state.Diagnostics.Clear(); state.RevisionScope.Clear(); state.EditablePaths = null;
        state.Status = PlanningStatus.Generating; state.Phase = PlanningConstruction.DraftPurpose;
        if (command.PreserveRequirements != true)
        {
            // Explicit intent changes start a new unapproved construction revision.
            // Original fragments, receipts and cumulative counters stay in this journal.
            var removed = state.Plan is { } acceptedPlan ? new TaskPlanSymbols(acceptedPlan).Tasks.Values.Select(task => task.Task).ToList() : [];
            foreach (var checkpoint in construction.Checkpoints)
                checkpoint.InvalidatedTaskIds = checkpoint.InvalidatedTaskIds.Concat(checkpoint.TaskIds)
                    .Concat(checkpoint.ImportedTaskIds).Concat(removed.Select(task => task.Id)).Distinct(StringComparer.Ordinal).ToList();
            construction.Invalidations.Add(new()
            {
                Sequence = construction.Invalidations.Count + 1, BeforeHash = PlanningConstruction.Hash(state.Plan),
                AfterHash = PlanningConstruction.Hash(null), Reason = command.Text!, Tasks = removed
            });
            // This host transition links the actual old plan to its reset baseline.
            // It contributes no executable work, completion claim or review authority.
            construction.Checkpoints.Add(new()
            {
                Sequence = construction.Checkpoints.Count + 1, BaseHash = PlanningConstruction.Hash(state.Plan),
                PlanHash = PlanningConstruction.Hash(null), ClosedRequirementIds = [],
                Fragment = new JsonObject
                {
                    ["transition"] = "intent_revision", ["revision"] = state.Revision + 1,
                    ["command"] = JsonSerializer.SerializeToNode(command, PlanningJsonContext.Default.PlanningCommand),
                    ["invalidation"] = construction.Invalidations[^1].Sequence
                }
            });
            state.Request.Prompt += "\n\nExplicit user revision:\n" + command.Text;
            state.Request.Baseline = state.Plan; state.Plan = null; state.Requirements = null;
            construction.Requirements.Clear(); construction.RebuildTasks.Clear(); construction.RebuildScopes.Clear(); construction.OpenScopes = ["/root"];
            return;
        }
        construction.RevisionGuidance = command.Text;
        if (command.ReconstructedTasks is { } replacements)
        {
            PrepareReconstruction(state, replacements, command.Text!);
            return;
        }
        if (command.EditablePaths is { Count: > 0 } paths && state.Plan is { } accepted)
        {
            construction.Candidate = new()
            {
                BaseHash = PlanningConstruction.Hash(accepted), Hash = PlanningConstruction.Hash(accepted), Plan = PlanningConstruction.Clone(accepted),
                Extension = new() { Scope = "/root", Complete = construction.OpenScopes.Count == 0 },
                OpenScopes = construction.OpenScopes.ToList(), AuthorizedPaths = paths.ToList(),
                TaskIds = paths.Select(p => p.Split('/')).Where(p => p.Length > 2 && p[1] == "tasks").Select(p => p[2]).Distinct(StringComparer.Ordinal).ToList(),
                Diagnostics = paths.Select(p => new PlanningDiagnostic("JUDGE_SCOPED_REVIEW", p, "Apply the explicitly requested implementation revision within this exact path.")).ToList()
            };
            PlanningCompactConstruction.RevisionStep(state, command.Text!);
            return;
        }
        if (!construction.OpenScopes.Contains("/root", StringComparer.Ordinal)) construction.OpenScopes.Add("/root");
    }

    private static async Task ReserveConstructionReviewAsync(PlanningSession state, IPlanningRuntime runtime, CancellationToken ct)
    {
        var construction = state.Construction!;
        var calls = 1 + Math.Max(1, PlanningCompactConstruction.RequiredReviewCalls(state));
        var inputLimit = PlanningConstructionInputPolicy.EffectiveLimit(state.Request, PlanningConstruction.DraftPurpose);
        var draftOutput = PlanningModelCalls.ConstructionOutputLimit(state, PlanningConstruction.DraftPurpose);
        var reviewOutput = PlanningModelCalls.ConstructionOutputLimit(state, PlanningConstruction.LocalPurpose);
        if (state.PendingCall is null && !PlanningModelCalls.HasCallCapacity(state, calls))
            throw new WorkflowRuntimeException("CONSTRUCTION_REVIEW_ALLOWANCE", "Construction needs a draft or correction and the mandatory business review within the saved cumulative allowance. No call was dispatched.");
        if (state.PendingCall is null && !PlanningTokenThresholds.Advisory(state.Request) && PlanningBudgetOptions.Parse(state.Request.Options)?.MaxTotalTokens is { } limit &&
            limit - (state.Usage?.TotalTokens ?? 0) < (long)inputLimit * calls +
                draftOutput + (long)(calls - 1) * reviewOutput)
            throw new WorkflowRuntimeException("CONSTRUCTION_REVIEW_ALLOWANCE", "The remaining cumulative token allowance cannot admit the draft and mandatory reviews at their captured request ceilings. No call was dispatched.");
        if (state.PendingCall is null && runtime is IPlanningConstructionAdmission admission)
        {
            var outputCeilings = Enumerable.Repeat(reviewOutput, calls).ToArray();
            outputCeilings[0] = draftOutput;
            var probe = PlanningConstructionPhasePolicies.Apply(new GnOuGo.Flow.Core.Runtime.LLMRequest
            {
                Provider = state.Request.Options["generator"]?["provider"]?.GetValue<string>(),
                Model = state.Request.Options["generator"]?["model"]?.GetValue<string>() ?? "", MaxTokens = outputCeilings[0]
            }, state.Request, PlanningConstruction.DraftPurpose);
            await admission.AdmitConstructionAsync(probe, inputLimit, outputCeilings, ct);
        }
    }

    private static async Task GenerateConstructionAsync(PlanningSession state, IPlanningRuntime runtime, bool repair, CancellationToken ct)
    {
        var construction = state.Construction!;
        await ReserveConstructionReviewAsync(state, runtime, ct);
        var previous = construction.Candidate;
        using var correction = new PlanningCorrectionAttempt(state, repair, draft: true);
        if (!correction.Enabled && repair && previous is null && state.PendingCall is null) construction.DraftCorrections++;
        state.Phase = repair ? PlanningPhase.Replanning : PlanningConstruction.DraftPurpose;
        if (state.PendingCall is null) construction.IssuedBaseHash = PlanningConstruction.Hash(state.Plan);
        else if (construction.IssuedBaseHash != PlanningConstruction.Hash(state.Plan))
            throw new PlanningConflictException("The issued extension no longer matches its retained accepted checkpoint.");
        // CallAsync checkpoints this transient recovery contract with the issued
        // request before dispatch. Already issued requests/candidates keep their
        // captured (including absent historical) comparison semantics.
        var request = state.PendingCall?.Request ?? PlanningConstruction.DraftRequest(state, repair);
        PlanningModelCall? completedCall = null;
        var response = await PlanningModelCalls.CallAsync(state, runtime, repair ? "replan" : PlanningConstruction.DraftPurpose,
            request.Prompt, request.StructuredOutputSchema!.AsObject(), ct, construction.Limits.DraftOutputTokens, correction,
            received: (call, _) => completedCall = call);
        request = PlanningModelCalls.CanonicalEvidenceRequest(completedCall!);
        construction.LastProposalHash = PlanningProgress.AssessAttempt(state, PlanningConstruction.DraftPurpose,
            response, completedCall!.Id, prefix: "strategy:");
        var reselection = response["reselectStep"] is { } selected
            ? PlanningCompactConstruction.ReadReselection(state, selected, request.StructuredOutputSchema!) : null;
        var normalized = PlanningConstruction.NormalizeDraftResponse(state, response, request);
        if (reselection is not null) normalized["reselectStep"] = reselection.Reason;
        var proposal = normalized.Deserialize(ConstructionJsonContext.Default.PlanningConstructionResponse)!;
        if (construction.IssuedBaseHash != PlanningConstruction.Hash(state.Plan) || proposal.BaseHash != construction.IssuedBaseHash)
            throw new PlanningConflictException("The completed extension no longer matches its retained accepted checkpoint.");
        _ = ConstructionDecisionActions.Selected(request.StructuredOutputSchema!, response);
        if (proposal.ReselectStep is { } reason)
        {
            if (!repair)
            {
                // CallAsync validated against the exact issued schema, including
                // recovered requests whose reselectStep may still be null-only.
                if (!PlanningCompactConstruction.CanReselectInitialDraft(state) ||
                    proposal.Requirements is not null || proposal.Commitments is not null || proposal.RollbackReason is not null ||
                    string.IsNullOrWhiteSpace(reason))
                    PlanningConstruction.Fail("CONSTRUCTION_RESELECTION_INVALID", "/reselectStep",
                        "Reselect only the unaccepted tentative step within its captured correction allowance.");
                if (correction.Enabled) correction.Reselect();
                else { state.ReplanAttempts++; construction.DraftCorrections++; }
                state.Diagnostics.Add(new("CONSTRUCTION_TENTATIVE_SELECTION", "/construction/compact/currentStep", reason));
                PlanningCompactConstruction.Reselect(state, reselection!);
                construction.FailedCandidates.Add(construction.LastProposalHash);
                // The archived diagnosis consumed this correction. Replacement
                // selection must not charge it again after a checkpoint or restart.
                state.Diagnostics.Clear();
            }
            else
            {
                PlanningCompactConstruction.Reselect(state, reselection!);
                if (correction.Enabled) state.Diagnostics.Clear();
            }
            return;
        }
        if (proposal.Clarifications is { } questions)
        {
            if (proposal.Requirements is not null) PlanningConstruction.Fail("CLARIFICATION_INVALID", "/requirements", "Clarify before accepting requirements.");
            PlanningClarifications.Suspend(state, questions); state.PendingQuestions = questions; state.Status = PlanningStatus.Clarification;
            return;
        }
        if (proposal.EvidenceRequests is { } evidence)
        {
            if (correction.Enabled && (proposal.Requirements is not null || proposal.Commitments is not null || proposal.RollbackReason is not null))
                PlanningConstruction.Fail("PROPOSAL_ACTION_INVALID", "/evidenceRequests", "Evidence retrieval cannot also stage requirements, commitments or rollback decisions.");
            try
            {
                if (TryPrepareBusinessReviewReconsideration(state, evidence))
                {
                    correction.EvidenceAccepted();
                    construction.Candidate!.Diagnostics.Clear(); state.Diagnostics.Clear();
                    return;
                }
                PlanningConstruction.LoadEvidence(state, evidence, followup: next =>
                {
                    var draft = PlanningConstruction.DraftRequest(next, repair);
                    return PlanningModelCalls.PrepareRequest(next, repair ? "replan" : PlanningConstruction.DraftPurpose,
                        draft.Prompt, draft.StructuredOutputSchema!.AsObject(), next.Construction!.Limits.DraftOutputTokens);
                }, purpose: repair ? "replan" : PlanningConstruction.DraftPurpose);
            }
            catch (PlanningResponseException error) when (error.Diagnostics.All(PlanningCompactConstruction.IsEvidenceAdmissionLimit))
            {
                // Admission is atomic. A rejected batch is navigation feedback,
                // but it must not replace unresolved semantic repair findings.
                if (evidence.Count == 1)
                    throw new WorkflowRuntimeException("CONSTRUCTION_EVIDENCE_LIMIT", error.Diagnostics[0].Message);
                var unresolved = state.Diagnostics.Where(diagnostic => diagnostic.Required &&
                    !PlanningCompactConstruction.IsEvidenceAdmissionLimit(diagnostic)).ToArray();
                if (unresolved.Length > 0)
                    throw new PlanningResponseException(unresolved.Concat(error.Diagnostics).Distinct().ToList());
                throw;
            }
            correction.EvidenceAccepted();
            return;
        }
        if (proposal.DiscoveryRequests is { } discovery)
        {
            await ConstructionDiscoveryAsync(state, runtime, discovery, ct);
            return;
        }
        if (proposal.RollbackTask is { } task)
        {
            if (repair) PlanningConstruction.Fail("CONSTRUCTION_ROLLBACK_SCOPE", "/rollbackTask", "Finish or explicitly abandon the current candidate before rolling back accepted work.");
            PlanningConstruction.Rollback(state, task, proposal.RollbackReason);
            return;
        }
        await ApplyContributionAsync(state, runtime, proposal, repair, ct);
    }

    private static async Task ApplyContributionAsync(PlanningSession state, IPlanningRuntime runtime,
        PlanningConstructionResponse proposal, bool repair, CancellationToken ct)
    {
        var construction = state.Construction!;
        var previous = construction.Candidate;
        ValidateRequirements(state, proposal.Requirements);
        var requirements = state.Requirements ?? proposal.Requirements;
        if (requirements?.Inputs is null || requirements.Outputs is null)
            PlanningConstruction.Fail("REQUIREMENTS_INVALID", "/requirements", "The first extension requires explicit caller inputs and business outputs.");
        if (PlanningCommitments.Validate(state, requirements!, final: true) is { Count: > 0 } invalid)
            throw new PlanningResponseException(invalid);
        if (!repair && PlanningCompactConstruction.TryEnterAcceptedChildScope(state, proposal)) return;
        // Stage the complete transition on a clone. Invalid envelopes must not
        // replace commitments or continuation claims of a retained candidate.
        var admission = PlanningCompactConstruction.CloneTransitionState(state);
        admission.Requirements ??= requirements;
        if (admission.Construction!.Requirements.Count == 0)
            admission.Construction.Requirements = admission.Requirements!.Outcomes.Select(r => new PlanningConstructionRequirement { Id = r.Id }).ToList();
        if (repair && previous is not null && proposal.Extension!.Scope != previous.Extension.Scope)
            PlanningConstruction.Fail("REVISION_SCOPE_CHANGED", "/extension/scope", "Correction cannot move the tentative extension to another scope.");
        PlanningConstructionCandidate next;
        try
        {
            PlanningConstruction.AssembleBindings(admission, proposal.Extension!, proposal.Commitments);
            next = PlanningConstruction.Apply(admission, proposal.Extension!);
            PlanningCompactConstruction.StageCommitments(admission, proposal.Commitments, next);
            var extensionFindings = PlanningCompactConstruction.ExtensionFindings(admission, next);
            if (extensionFindings.Any(finding => !PlanningConstruction.Owns(next, finding.Location)))
                throw new PlanningResponseException(extensionFindings.ToList());
        }
        finally
        {
            // Observations survive even a rejected transition; they grant no
            // authority to publish staged commitments or accept the fragment.
            foreach (var warning in admission.ThresholdWarnings ?? []) PlanningOptimizationThresholds.Add(state, warning);
        }
        if (state.Request.Mode == PlanningMode.Auto)
        {
            foreach (var choice in next.Plan.Choices.Where(c => c.Selected is null)) choice.Selected = choice.Recommended;
            next.Hash = PlanningConstruction.Hash(next.Plan);
        }
        next.Corrections = previous?.Corrections ?? construction.DraftCorrections;
        PlanningConstruction.CarryDefectWitnesses(admission, previous, next);
        if (PlanningConstruction.PreviouslyRejected(admission, next))
            throw new WorkflowRuntimeException("REPLAN_NO_PROGRESS", "Construction repeated a failed semantic candidate. No budget was reset.");
        state.Requirements = admission.Requirements;
        construction.Requirements = admission.Construction.Requirements;
        construction.Compact!.CurrentStep = admission.Construction.Compact!.CurrentStep;
        construction.Compact.PendingCommitments = admission.Construction.Compact.PendingCommitments;
        construction.Candidate = next; construction.PendingReviewContext = null; construction.PendingReviewHash = null;
        PlanningCompactConstruction.RetainPrerequisiteEvidence(state, continuedScope: next.Extension.ContinueInScope);
        await ValidateConstructionCandidateAsync(state, runtime, ct);
        if (next.Diagnostics.Count == 0 && state.Request.Mode == PlanningMode.Interactive && next.Plan.Choices.Any(c => c.Selected is null))
            state.Status = PlanningStatus.Clarification;
    }

    private static Task ValidateConstructionCandidateAsync(PlanningSession state, IPlanningRuntime runtime, CancellationToken ct)
    {
        PlanningInspection.Record(state, "technical_validation", "active", "Validate the complete candidate against types, exact bindings and contracts.", state.RequestMeasurements?.LastOrDefault()?.RequestId);
        ct.ThrowIfCancellationRequested();
        var draft = state.Construction!.Candidate!;
        if (draft.Extension.Complete) PlanningConstruction.RestoreSupersededClosureFindings(state, draft);
        var pendingRevision = draft.AuthorizedPaths is { Count: > 0 } authorized && draft.Hash == draft.BaseHash &&
            draft.Hash == PlanningConstruction.Hash(draft.Plan) && draft.BaseHash == PlanningConstruction.Hash(state.Plan)
            ? draft.Diagnostics.Where(d => d.Required && d.Code == "JUDGE_SCOPED_REVIEW" &&
                authorized.Contains(d.Location, StringComparer.Ordinal)).ToArray() : [];
        var extensionFindings = PlanningCompactConstruction.ExtensionFindings(state, draft);
        PlanningConstruction.AdmitResolvedOperations(state, draft.Plan);
        var candidate = PlanningConstruction.Clone(draft.Plan);
        foreach (var choice in candidate.Choices.Where(c => c.Selected is null)) choice.Selected = choice.Recommended;
        draft.Diagnostics = TaskPlanCompiler.ValidateConstruction(candidate, state.Catalog!, state.Request,
            draft.OpenScopes.ToHashSet(StringComparer.Ordinal), declaredOutputs: state.Requirements?.Outputs).Diagnostics.Concat(extensionFindings).Distinct().ToList();
        draft.Diagnostics.AddRange(PlanningConstruction.RebuildFindings(state, candidate, draft.Extension.Complete,
            PlanningConstruction.RevisedRebuildFields(state, draft)));
        if (draft.Extension.Complete)
        {
            if (PlanningCompactConstruction.RecordedCountFinding(state, candidate) is { } countFinding)
                draft.Diagnostics.Add(countFinding);
            if (draft.Diagnostics.Count == 0)
            {
                draft.Diagnostics.AddRange(PlanningCompletionValidation.Assess(state, candidate,
                    PlanningCompactConstruction.CandidateRequirements(state), publishWarnings: true).Diagnostics);
            }
            var covered = state.Construction.Requirements.Where(r => r.Status != "remaining").Select(r => r.Id)
                .Concat(draft.Extension.RequirementIds).ToHashSet(StringComparer.Ordinal);
            foreach (var missing in state.Requirements!.Outcomes.Where(r => !covered.Contains(r.Id)))
                draft.Diagnostics.Add(new("CONSTRUCTION_REQUIREMENT_REMAINING", "/requirements/" + missing.Id, "Associate or explicitly resolve this accepted requirement before declaring completion."));
        }
        draft.Diagnostics.AddRange(PlanningCompactConstruction.CandidateFindings(state));
        PlanningConstruction.RetainTechnicalRejections(state);
        if (draft.Diagnostics.Count == 0 &&
            draft.Reviews.Any(review => review["defectWitness"] is JsonObject))
        {
            // Candidate novelty and the resolution of its cited defect are different.
            // An unchanged affected value without new support needs another local
            // strategy, not another business Judge judging the same implementation.
            var context = PlanningCompactConstruction.Context(state, useCandidate: true);
            var unchanged = (context["defectProgress"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(progress => progress["status"]?.ToString() == "unchanged" && progress["evidenceImproved"]?.GetValue<bool>() != true).ToArray();
            foreach (var progress in unchanged)
            {
                var identity = "defect:" + progress["id"] + ":" + progress["current"]?["hash"];
                if (!state.Construction.FailedCandidates.Contains(identity, StringComparer.Ordinal))
                    state.Construction.FailedCandidates.Add(identity);
                else if (PlanningOptimizationThresholds.RepeatsAdvisory(state))
                    PlanningOptimizationThresholds.Record(state, "replan", "repeated_defect", 2, 1,
                        new JsonObject { ["defect"] = progress["id"]?.DeepClone() });
                else
                    throw new WorkflowRuntimeException("REPLAN_NO_PROGRESS", "The same affected implementation was repeated without relevant evidence or a different applicable repair strategy.");
                draft.Diagnostics.Add(new("CONSTRUCTION_DEFECT_UNCHANGED", "/construction/candidate",
                    "The prior finding's cited implementation is unchanged. Its truth remains advisory. Use the actions available in the issued repair request. Prior witness: " + progress["id"]));
            }
        }
        // Reindexing intent cannot discharge an unchanged, explicitly requested repair.
        // Keep host intent out of deterministic history; a changed typed patch clears it.
        draft.Diagnostics.AddRange(pendingRevision);
        state.Diagnostics = draft.Diagnostics.ToList();
        state.Phase = draft.Diagnostics.Count == 0 ? PlanningConstruction.LocalPurpose : PlanningPhase.Replanning;
        PlanningInspection.Record(state, "technical_validation", draft.Diagnostics.Count == 0 ? "succeeded" : "correction",
            draft.Diagnostics.Count == 0 ? "Technical checks passed; business review is independent." : string.Join(", ", draft.Diagnostics.Select(finding => finding.Code).Distinct()), state.RequestMeasurements?.LastOrDefault()?.RequestId);
        if (draft.Diagnostics.Count > 0) PlanningConstruction.RecordRejection(state, draft);
        return Task.CompletedTask;
    }

    internal static (PlanningSession State, string[] GuardPaths, List<PlanningDiagnostic> Unsupported) ScopedRepairAuthority(
        PlanningSession state, PlanningConstructionCandidate draft)
    {
        var repairState = PlanningCompactConstruction.CloneTransitionState(state);
        repairState.Plan = draft.Plan;
        repairState.EditablePaths = draft.AuthorizedPaths;
        // Earlier grants remain on the candidate for validating the complete diff.
        // Offer only the paths cited by the latest matching review for this edit.
        if (state.EditablePaths is null && draft.AuthorizedPaths is { Count: > 0 } grants &&
            draft.Diagnostics.All(d => d.Code == "CONSTRUCTION_BUSINESS_REVIEW") &&
            draft.Reviews.LastOrDefault() is { } review && review["candidateHash"]?.ToString() == draft.Hash &&
            review["pendingRepairPaths"] is JsonArray { Count: > 0 } latest)
        {
            var active = grants.Intersect(latest.Select(p => p!.ToString()), StringComparer.Ordinal).ToList();
            if (active.Count > 0) repairState.EditablePaths = active;
        }
        repairState.RevisionScope = repairState.EditablePaths ?? TaskPlanRevisions.Scope(draft.Plan, draft.Diagnostics).Where(p => PlanningConstruction.Owns(draft, p)).ToList();
        repairState.Diagnostics = draft.Diagnostics;
        var guardPaths = draft.AuthorizedPaths is null ? draft.Diagnostics.Where(d => d.Code == "TASK_CONDITION_TYPE" && d.Location.EndsWith("/requires", StringComparison.Ordinal) &&
            PlanningConstruction.Owns(draft, d.Location)).Select(d => d.Location).Distinct(StringComparer.Ordinal).ToArray() : [];
        if (guardPaths.Length > 0)
        {
            var sources = GuardSources(draft.Plan, state.Catalog!, request: state.Request);
            var original = new TaskPlanSymbols(draft.Plan);
            var unsupported = guardPaths.Where(p => !original.Values.TryGetValue(p, out var value) || !CorrectableGuard(value.Value, sources.GetValueOrDefault(p) ?? [])).ToArray();
            if (unsupported.Length > 0) return (repairState, guardPaths, unsupported.Select(UnsafeGuard).ToList());
            repairState.RevisionScope = repairState.RevisionScope.Concat(guardPaths).Distinct(StringComparer.Ordinal).ToList();
            repairState.EditablePaths = repairState.RevisionScope.ToList();
            repairState.Request.RevisionContext += " " + PlanningPrompt.GuardCorrectionInstructions;
        }
        return (repairState, guardPaths, []);
    }

    private static async Task CorrectConstructionAsync(PlanningSession state, IPlanningRuntime runtime, CancellationToken ct)
    {
        var construction = state.Construction!; var draft = construction.Candidate!;
        if (draft.AuthorizedPaths?.Any(TaskPlanRevisions.IsReconstructedTask) == true)
        {
            state.Diagnostics = draft.Diagnostics;
            Stop(state);
            return;
        }
        if (TryPrepareClarifiedBusinessReview(state, draft))
        {
            await ReviewConstructionAsync(state, runtime, draft.Extension.Complete, ct);
            return;
        }
        if (draft.Diagnostics.Count > 0 && draft.Diagnostics.All(diagnostic => diagnostic.Code == "BUSINESS_REVIEW_REQUIRED"))
        { await RetrieveBusinessFindingEvidenceAsync(state, runtime, ct); return; }
        if (state.PendingCall is null && (!PlanningModelCalls.HasDraftRepairCapacity(state, draft.Corrections) || !PlanningModelCalls.HasRepairCapacity(state) ||
            state.Request.Options["automatic_correction"]?.ToString() == "false"))
        { state.Diagnostics = draft.Diagnostics; Stop(state); return; }
        await ReserveConstructionReviewAsync(state, runtime, ct);
        // An output-only patch cannot introduce a missing committed producer.
        // Ordinary construction owns this tentative fragment, so replace it within
        // the same bounded envelope. Preserve issued requests and explicit edits.
        if (state.PendingCall is null && draft.AuthorizedPaths is null &&
            draft.Diagnostics.Any(d => d.Required && d.Code == PlanningCommitments.MissingOperation))
        {
            await GenerateConstructionAsync(state, runtime, repair: true, ct);
            return;
        }
        // Reuse typed repair whenever diagnosed slots stay inside the tentative fragment.
        var (repairState, guardPaths, unsupported) = ScopedRepairAuthority(state, draft);
        if (unsupported.Count != 0) { state.Diagnostics = unsupported; Stop(state); return; }
        if (CorrectGuardConjunction(state, draft, guardPaths) is { } mechanical)
        {
            using var correctionAttempt = new PlanningCorrectionAttempt(state, correcting: true, draft: true);
            correctionAttempt.Reserve();
            correctionAttempt.Received();
            PlanningInspection.Record(state, "technical_validation", "correction",
                "Resolved nullable assertions beside their original Boolean conditions at " + string.Join(", ", guardPaths));
            await ApplyCorrectionAsync(mechanical, PlanningConstruction.Hash(mechanical));
            return;
        }
        if (repairState.RevisionScope.Count == 0 || state.PendingCall is { } pending && !PlanningRepairPatch.Issued(pending.Request.StructuredOutputSchema?.AsObject()))
        {
            await GenerateConstructionAsync(state, runtime, repair: true, ct);
            return;
        }
        GnOuGo.Flow.Core.Runtime.LLMRequest request;
        try { request = state.PendingCall?.Request ?? PlanningConstruction.RepairRequest(state, repairState, guardPaths.Length > 0 ? PlanningPrompt.GuardCorrectionInstructions : null); }
        catch (WorkflowRuntimeException ex) when (state.PendingCall is null && draft.AuthorizedPaths is null && guardPaths.Length == 0 && ex.Code is "REVISION_REQUIRED" or "REPAIR_SCOPE_INVALID")
        {
            // The fresh construction contract already owns this tentative fragment;
            // a bounded replacement does not grant edits to accepted work.
            await GenerateConstructionAsync(state, runtime, repair: true, ct);
            return;
        }
        PlanningRepairPatch.Verify(repairState, request);
        using var accounting = new PlanningCorrectionAttempt(state, correcting: true, draft: true);
        PlanningModelCall? completedCall = null;
        var response = await PlanningModelCalls.CallAsync(state, runtime, "replan", request.Prompt, request.StructuredOutputSchema!.AsObject(), ct, construction.Limits.DraftOutputTokens, accounting,
            received: (call, _) => completedCall = call);
        request = PlanningModelCalls.CanonicalEvidenceRequest(completedCall!);
        var action = ConstructionDecisionActions.Selected(request.StructuredOutputSchema!, response);
        var selectedReselection = action == ConstructionAction.Reselect
            ? PlanningCompactConstruction.ReadReselection(state, response["reselectStep"]!, request.StructuredOutputSchema!) : null;
        var normalized = response.DeepClone();
        if (selectedReselection is not null) normalized["reselectStep"] = selectedReselection.Reason;
        var correction = normalized.Deserialize(RepairJsonContext.Default.PlanningRepairResponse)!;
        if (action == ConstructionAction.Reselect)
        {
            PlanningCompactConstruction.Reselect(state, selectedReselection!);
            if (accounting.Enabled) state.Diagnostics.Clear();
            return;
        }
        if (action == ConstructionAction.ReadEvidence)
        {
            var evidence = correction.EvidenceRequests!;
            if (TryPrepareBusinessReviewReconsideration(state, evidence, request))
            {
                accounting.EvidenceAccepted();
                draft.Diagnostics.Clear(); state.Diagnostics.Clear();
                return;
            }
            PlanningConstruction.LoadEvidence(state, evidence, followup: next =>
            {
                var followup = PlanningConstruction.RepairRequest(next, repairState, guardPaths.Length > 0 ? PlanningPrompt.GuardCorrectionInstructions : null);
                return PlanningModelCalls.PrepareRequest(next, "replan", followup.Prompt, followup.StructuredOutputSchema!.AsObject(), next.Construction!.Limits.DraftOutputTokens);
            }, purpose: "replan");
            accounting.EvidenceAccepted();
            return;
        }
        if (action == ConstructionAction.Discover)
        { await ConstructionDiscoveryAsync(state, runtime, correction.DiscoveryRequests!, ct); return; }
        if (action == ConstructionAction.Clarify)
        { PlanningClarifications.Suspend(state, correction.Clarifications!); state.PendingQuestions = correction.Clarifications; state.Status = PlanningStatus.Clarification; return; }
        if (action != ConstructionAction.Patch) PlanningConstruction.Fail("PROPOSAL_ACTION_INVALID", "/patch", "Return the issued semantic repair.");
        TaskPlan revised;
        try { revised = PlanningRepairPatch.Apply(repairState, correction.Patch!, request, draft.OpenScopes.ToHashSet(StringComparer.Ordinal)); }
        catch (PlanningResponseException ex)
        {
            RememberRejection(ex.Diagnostics);
            throw;
        }
        catch (WorkflowRuntimeException ex) when (ex.Code == "REPLAN_NO_PROGRESS")
        {
            RememberRejection([new(ex.Code, "/patch", ex.Message)]);
            throw;
        }
        if (guardPaths.Length > 0)
        {
            var before = new TaskPlanSymbols(draft.Plan); var after = new TaskPlanSymbols(revised);
            var sources = GuardSources(draft.Plan, state.Catalog!, revised, state.Request);
            var unsafePaths = guardPaths.Where(p => !after.Values.TryGetValue(p, out var next) ||
                !PreservesNullableGuard(before.Values[p].Value, next.Value, sources.GetValueOrDefault(p) ?? [])).ToArray();
            if (unsafePaths.Length > 0) { state.Diagnostics = unsafePaths.Select(UnsafeGuard).ToList(); Stop(state); return; }
        }
        PlanningConstruction.PreserveAccepted(state, revised);
        var hash = PlanningConstruction.Hash(revised);
        if (hash == draft.Hash || PlanningConstruction.PreviouslyRejected(state, draft, hash, revised))
        {
            const string message = "The correction repeated a rejected candidate or made no semantic change.";
            RememberRejection([new("REPLAN_NO_PROGRESS", "/patch", message)]);
            throw new WorkflowRuntimeException("REPLAN_NO_PROGRESS", message);
        }
        await ApplyCorrectionAsync(revised, hash);
        if (draft.Diagnostics.Count > 0) RememberRejection(draft.Diagnostics);

        async Task ApplyCorrectionAsync(TaskPlan plan, string fingerprint)
        {
            draft.LastRejectedRepair = null;
            draft.Plan = plan; draft.Hash = fingerprint; draft.BusinessReviewed = false;
            PlanningConstruction.InvalidateRevisedCheckpoints(state);
            // Task/scope evidence describes the previous candidate. Its consumed
            // fingerprints remain auditable and already include that candidate hash.
            PlanningCompactConstruction.RetainPrerequisiteEvidence(state, preserveConsumedHistory: true);
            PlanningConstruction.RefreshCandidate(state);
            construction.PendingReviewContext = null; construction.PendingReviewHash = null;
            await ValidateConstructionCandidateAsync(state, runtime, ct);
        }

        void RememberRejection(IEnumerable<PlanningDiagnostic> diagnostics)
        {
            var slots = PlanningRepairPatch.RequestContext(request)["repair"]!["slots"]!.AsArray();
            var edits = normalized["patch"]!["edits"]!.DeepClone().AsArray();
            foreach (var edit in edits.OfType<JsonObject>())
                if (slots.FirstOrDefault(slot => slot!["id"]!.ToString() == edit["slot"]?.ToString())?["location"] is { } location)
                    edit["location"] = location.DeepClone();
            var findings = PlanningJsonTransport.Diagnostics(diagnostics);
            var repeated = draft.LastRejectedRepair is { } prior && prior["candidate"]?.ToString() == draft.Hash &&
                prior["base"]?.ToString() == draft.BaseHash && JsonNode.DeepEquals(prior["diagnostics"], findings);
            draft.LastRejectedRepair = new() { ["candidate"] = draft.Hash, ["base"] = draft.BaseHash,
                ["edits"] = edits, ["diagnostics"] = findings, ["repeatedOnSamePlan"] = repeated };
        }
    }

    private static async Task AcceptConstructionAsync(PlanningSession state, IPlanningRuntime runtime, CancellationToken ct)
    {
        var construction = state.Construction!; var draft = construction.Candidate!;
        var reviewed = ConstructionBusinessReviewValid(state, draft, draft.Extension.Complete);
        if (draft.Diagnostics.Count > 0 || NeedsBusinessReview(state, draft) && !reviewed)
            throw new PlanningConflictException("The candidate has not completed its required deterministic and advisory reviews.");
        PlanningConstruction.PreserveAccepted(state, draft.Plan);
        var before = new PlanningProgress.CheckpointBasis(state);
        var acceptedClaimsHash = ConstructionClaimsHash(state);
        if (draft.AuthorizedPaths?.Any(TaskPlanRevisions.IsReconstructedTask) == true)
            PlanningConstruction.InvalidateRevisedCheckpoints(state);
        var symbols = new TaskPlanSymbols(draft.Plan);
        var retainedTasks = draft.TaskIds.AsEnumerable();
        retainedTasks = retainedTasks.Concat(draft.Extension.CloseScopes.SelectMany(path => symbols.Scopes
                .Where(scope => scope.Path == path && scope.Owner is not null).Select(scope => scope.Owner!.Id))).Distinct(StringComparer.Ordinal);
        var acceptedConsumers = (draft.Extension.ContinuationBinding?.DischargedContinuationIds ?? [])
            .Append(draft.Extension.ContinuationBinding?.ContinuationId).Append(construction.Compact!.ResumingStepId)
            .OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        var checkpoint = new PlanningConstructionCheckpoint
        {
            Sequence = construction.Checkpoints.Count + 1, BaseHash = draft.BaseHash, PlanHash = draft.Hash,
            TaskIds = draft.TaskIds, ImportedTaskIds = draft.ImportedTaskIds, RequirementIds = draft.Extension.RequirementIds,
            ClosedRequirementIds = PlanningCompactConstruction.CandidateCompletionClaims(state).ToList(),
            Step = PlanningConstruction.Node(construction.Compact!.CurrentStep,
                PlanningJsonContext.Default.PlanningConstructionStep)!.Deserialize(PlanningJsonContext.Default.PlanningConstructionStep),
            ClosedScopes = draft.Extension.CloseScopes, Reviews = draft.Reviews,
            Fragment = new JsonObject
            {
                ["scope"] = draft.Extension.Scope,
                ["tasks"] = new JsonArray(retainedTasks.Where(symbols.Tasks.ContainsKey)
                    .Select(id => PlanningConstruction.Node(symbols.Tasks[id].Task, PlanningJsonContext.Default.PlanTask)).ToArray()),
                ["outputs"] = PlanningConstruction.Node(draft.Extension.Outputs, PlanningJsonContext.Default.ListTaskOutput),
                ["businessReviewPending"] = !reviewed
            }
        };
        if (draft.AuthorizedPaths?.Any(TaskPlanRevisions.IsReconstructedTask) == true)
            checkpoint.Fragment["reconstructedTasks"] = new JsonArray(draft.AuthorizedPaths.Select(path => (JsonNode?)JsonValue.Create(path)).ToArray());
        {
            checkpoint.Fragment["complete"] = draft.Extension.Complete;
            if (draft.Extension.CompleteBlock is { } completeBlock) checkpoint.Fragment["completeBlock"] = completeBlock;
            if (draft.Extension.ContinueInScope is { } continuation) checkpoint.Fragment["continueInScope"] = continuation;
            if (draft.Extension.Groups.Count > 0)
                checkpoint.Fragment["groups"] = new JsonArray(draft.Extension.Groups.Select(g => (JsonNode?)JsonValue.Create(g.Id)).ToArray());
            if (draft.Extension.Choices.Count > 0)
                checkpoint.Fragment["choices"] = new JsonArray(draft.Extension.Choices.Select(c => (JsonNode?)JsonValue.Create(c.Id)).ToArray());
        }
        PlanningConstruction.AcceptRevisedRebuildFields(state, draft, checkpoint);
        state.Plan = draft.Plan; construction.OpenScopes = draft.OpenScopes; construction.Checkpoints.Add(checkpoint);
        foreach (var requirement in construction.Requirements.Where(r => draft.Extension.RequirementIds.Contains(r.Id, StringComparer.Ordinal)))
        { requirement.Checkpoints.Add(checkpoint.Sequence); }
        PlanningCompactConstruction.Accept(state, reviewed);
        checkpoint.Fragment["acceptedConsumers"] = new JsonArray((construction.Compact!.SuspendedSteps ?? [])
            .Where(consumer => acceptedConsumers.Contains(consumer.Id, StringComparer.Ordinal)).Select(consumer => (JsonNode)new JsonObject
            {
                ["id"] = consumer.Id, ["status"] = consumer.Status,
                ["hash"] = PlanningCompactConstruction.ContinuationConsumerHash(consumer)
            }).ToArray());
        checkpoint.Fragment["acceptedClaimsHash"] = PlanningGraphCompiler.Fingerprint(acceptedClaimsHash + "\n" + checkpoint.Fragment["acceptedConsumers"]!.ToJsonString());
        construction.Complete = draft.Extension.Complete; construction.Candidate = null;
        construction.DraftCorrections = 0; construction.LastProposalHash = null;
        construction.PendingReviewContext = null; construction.PendingReviewHash = null;
        PlanningCompactConstruction.RetainPrerequisiteEvidence(state, continuedScope: draft.Extension.ContinueInScope);
        construction.ScopeCursor = 0;
        state.Diagnostics.Clear(); state.Graph = null; Invalidate(state);
        state.Phase = construction.Complete ? PlanningPhase.Validation : PlanningConstruction.DraftPurpose;
        PlanningProgress.RecordCheckpoint(before, state);
        await runtime.CheckpointAsync(state, ct);
        if (construction.Complete) await CompileAsync(state, runtime, ct);
        else if (state.Request.Mode == PlanningMode.Interactive && state.Plan.Choices.Any(c => c.Selected is null)) state.Status = PlanningStatus.Clarification;
    }

    private static async Task ConstructionDiscoveryAsync(PlanningSession state, IPlanningRuntime runtime, List<PlanningDiscoveryRequest> requests, CancellationToken ct, PlanningCorrectionAttempt? correction = null)
    {
        if (requests.Count < 1 || !PlanningTokenThresholds.OptimizationAdvisory(state.Request) && requests.Count > 4 || !DistinctDiscoveryReads(requests))
            PlanningConstruction.Fail("DISCOVERY_BATCH_INVALID", "/discoveryRequests", "Request distinct metadata reads within the captured discovery policy.");
        if (PlanningTokenThresholds.OptimizationAdvisory(state.Request) && requests.Count > 2)
            PlanningOptimizationThresholds.Record(state, "discovery", "provider_requests", requests.Count, 2);
        {
            BeginConstructionDiscovery(state, requests);
            correction?.EvidenceAccepted();
            correction?.Dispose(); // Classify the received action once, before any durable metadata progress.
            await runtime.CheckpointAsync(state, ct);
            await ContinueConstructionDiscoveryAsync(state, runtime, ct);
            return;
        }
    }

    internal static bool DistinctDiscoveryReads(IEnumerable<PlanningDiscoveryRequest> requests) =>
        requests.GroupBy(r => (r.SourceId, r.Cursor, r.FocusId, Catalogue: r.OperationIds is null)).All(group =>
            group.Key.Catalogue ? group.Count() == 1 :
            group.SelectMany(r => r.OperationIds!).Distinct(StringComparer.Ordinal).Count() == group.Sum(r => r.OperationIds!.Count));

    internal static string DiscoveryOperationSet(PlanningDiscoveryRequest request) =>
        new JsonArray((request.OperationIds ?? []).Order(StringComparer.Ordinal).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()).ToJsonString();

    internal static string DiscoveryActionHash(PlanningConstructionStep step, IEnumerable<PlanningDiscoveryRequest> requests) =>
        PlanningGraphCompiler.Fingerprint(step.Id + "\n" + step.BaseHash + "\n" + step.Objective + "\n" +
            JsonSerializer.Serialize(requests.ToList(), PlanningJsonContext.Default.ListPlanningDiscoveryRequest));

    private static void BeginConstructionDiscovery(PlanningSession state, List<PlanningDiscoveryRequest> requests)
    {
        var step = PlanningCompactConstruction.State(state).CurrentStep!;
        if (step.DiscoveryComplete || step.PendingDiscovery is not null || state.PendingCall is not null)
            throw new PlanningConflictException("Complete the exact retained discovery action before selecting another.");
        foreach (var request in requests)
        {
            var query = PlanningDiscoveryFocus.Query(state, request.FocusId);
            if (PlanningDiscoveryFocus.Enabled(state) && (string.IsNullOrWhiteSpace(request.Justification) ||
                PlanningOptimizationThresholds.Exceeded(state, "discovery", "source_justification_characters", request.Justification.EnumerateRunes().Count(), 256)))
                PlanningConstruction.Fail("DISCOVERY_SCOPE_INVALID", "/discoveryRequests", "Justify each issued source against its selected focus.");
            if (PlanningDiscoveryFocus.Failure(state, request.SourceId, query, request.FocusId) is not null)
                PlanningConstruction.Fail("DISCOVERY_SCOPE_INVALID", "/discoveryRequests", "This failed source requires explicit operator refresh.");
            if (request.Query is not null || request.ProducedArtifactKind is not null ||
                !state.Discovery.Sources.Any(source => source.Id == request.SourceId))
                PlanningConstruction.Fail("DISCOVERY_SCOPE_INVALID", "/discoveryRequests", "Select an issued source/cursor pair for this exact business action.");
            if (request.OperationIds is not null) ValidateContractInspection(state, request);
            if (request.Cursor is not null && !state.Discovery.Pages.Any(page => page.SourceId == request.SourceId &&
                    page.NextCursor == request.Cursor && page.Query == query && page.ProducedArtifactKind is null))
                PlanningConstruction.Fail("CURSOR_UNKNOWN", "/discoveryRequests", "A continuation must come from a retained page for this same provider and business action.");
        }
        step.PendingDiscovery = new()
        {
            Id = PlanningDiscoveryFocus.Enabled(state) ? Guid.NewGuid().ToString("N") : null,
            ActionHash = DiscoveryActionHash(step, requests), Requests = requests.ToList(),
            Pending = requests.Select(request => request with { Query = PlanningDiscoveryFocus.Query(state, request.FocusId) }).ToList()
        };
        if (step.PendingDiscovery.Id is { } actionId)
            foreach (var request in step.PendingDiscovery.Pending.Where(r => r.Cursor is null && r.OperationIds is null))
                (state.Discovery.ActiveSourceActions ??= new(StringComparer.Ordinal))[PlanningDiscoveryFocus.SourceKey(request.SourceId, request.Query!, request.FocusId)] = actionId;
        state.Diagnostics.RemoveAll(d => d.Location.StartsWith("/discoveryRequests", StringComparison.Ordinal) &&
            d.Code is "DISCOVERY_SCOPE_INVALID" or "SOURCE_UNKNOWN" or "CURSOR_UNKNOWN" or "DISCOVERY_BATCH_INVALID" or "DISCOVERY_NO_PROGRESS");
    }

    private static CapabilitySummary[] ValidateContractInspection(PlanningSession state, PlanningDiscoveryRequest request)
    {
        var candidates = PlanningCompactConstruction.InspectionCandidates(state, request.SourceId);
        if (request.Cursor is not null || request.OperationIds is not { Count: > 0 } ids ||
            ids.Distinct(StringComparer.Ordinal).Count() != ids.Count ||
            ids.Any(id => candidates.Count(c => c.Operation!.Id == id) != 1))
            PlanningConstruction.Fail("DISCOVERY_SCOPE_INVALID", "/discoveryRequests", "Inspect exact unambiguous operation identities from this owned source; inspection selects no executable binding.");
        return candidates;
    }

    internal static async Task ContinueConstructionDiscoveryAsync(PlanningSession state, IPlanningRuntime runtime, CancellationToken ct)
    {
        var step = PlanningCompactConstruction.State(state).CurrentStep!;
        var action = step.PendingDiscovery ?? throw new PlanningConflictException("No received discovery action is pending.");
        if (step.DiscoveryComplete || state.PendingCall is not null ||
            step.BaseHash != PlanningConstruction.Hash(state.Plan) || action.ActionHash != DiscoveryActionHash(step, action.Requests) ||
            action.Requests.Count < 1 || !PlanningTokenThresholds.OptimizationAdvisory(state.Request) && action.Requests.Count > 4 ||
            action.RemainingReads is < 0 or > 4)
            throw new PlanningConflictException("The retained discovery action no longer matches its exact business step.");
        // Four reads bound one host transition, not one semantic decision.
        // Resume the exact selected pagination action without another LLM call.
        if (action.RemainingReads == 0 && action.Pending.Count > 0) action.RemainingReads = 4;
        while (action.RemainingReads > 0 && action.Pending.Count > 0)
        {
            if (PlanningOptimizationThresholds.Exceeded(state, "discovery", "provider_pages", (long)action.Visited.Count + 1, 1024))
                throw new WorkflowRuntimeException("CONSTRUCTION_DISCOVERY_LIMIT",
                    "This selected provider action reached its captured 1024-page target. Its received pages and exact remaining cursor are retained.");
            var request = action.Pending[0];
            var identity = JsonSerializer.Serialize(new List<PlanningDiscoveryRequest> { request }, PlanningJsonContext.Default.ListPlanningDiscoveryRequest);
            if (request.Query != PlanningDiscoveryFocus.Query(state, request.FocusId) || request.ProducedArtifactKind is not null ||
                !action.Requests.Any(original => original.SourceId == request.SourceId) ||
                !state.Discovery.Sources.Any(source => source.Id == request.SourceId) || action.Visited.Contains(identity, StringComparer.Ordinal))
                throw new WorkflowRuntimeException("DISCOVERY_NO_PROGRESS", "The retained provider continuation is invalid or cyclic.");
            if (request.OperationIds is { } operations)
            {
                if (!action.Requests.Any(original => original.SourceId == request.SourceId && original.FocusId == request.FocusId &&
                    original.OperationIds is not null && original.OperationIds.SequenceEqual(operations, StringComparer.Ordinal)))
                    throw new PlanningConflictException("The retained inspection lost its exact selected operation identities.");
                var candidates = ValidateContractInspection(state, request);
                foreach (var operation in operations)
                {
                    var summary = candidates.Single(c => c.Operation!.Id == operation);
                    var address = "contract:" + PlanningCompactConstruction.ContractIdentity(operation, summary.Version);
                    if (state.Construction!.Evidence?.TryGetPropertyValue(address, out var retained) == true)
                    {
                        if (!JsonNode.DeepEquals(retained, PlanningCompactConstruction.LoadContractEvidence(state, address, recordSchemaSelection: false)))
                            throw new PlanningConflictException("The retained inspection no longer matches its exact contract evidence.");
                        continue;
                    }
                    if (action.RemainingReads == 0) return;
                    await PlanningDiscoveryContext.ResolveAsync(state, runtime, summary, ct);
                    action.RemainingReads--;
                    (state.Construction!.Evidence ??= new())[address] = PlanningCompactConstruction.LoadContractEvidence(state, address, recordSchemaSelection: false);
                    if (PlanningSessionCreation.CompactWire(state))
                    {
                        state.Construction.InspectedEvidenceWindow = [address];
                        state.Construction.RetainedEvidencePage = null;
                    }
                    var read = PlanningConstruction.EvidenceBatchFingerprint(state, [address]);
                    if (!state.Construction.EvidenceRequests.Contains(read, StringComparer.Ordinal)) state.Construction.EvidenceRequests.Add(read);
                    await runtime.CheckpointAsync(state, ct);
                }
                action.Visited.Add(identity); action.Pending.RemoveAt(0);
                await runtime.CheckpointAsync(state, ct);
                continue;
            }
            if (request.Cursor is not null && !PlanningDiscoveryFocus.Pages(state, request.SourceId, request.Query!, request.FocusId).Any(page =>
                    page.NextCursor == request.Cursor))
                throw new PlanningConflictException("The retained provider cursor lost its exact original page.");
            var page = PlanningDiscoveryFocus.Pages(state, request.SourceId, request.Query!, request.FocusId).SingleOrDefault(page => page.Cursor == request.Cursor);
            if (page is null)
            {
                await PlanningDiscoveryContext.DiscoverPageAsync(state, runtime, request.SourceId, request.Cursor, ct, request.Query,
                    action: action.Id is null ? null : action, selection: request);
                action.RemainingReads--;
                page = state.Discovery.Pages[^1];
            }
            if (page.UnavailableReason is not null && action.Id is null)
            {
                await runtime.CheckpointAsync(state, ct);
                throw new WorkflowRuntimeException("DISCOVERY_INCOMPLETE", "The selected provider metadata is unavailable; its retained outcome cannot establish a capability absence.");
            }
            action.Visited.Add(identity); action.Pending.RemoveAt(0);
            if (page.NextCursor is { } cursor)
            {
                if (string.IsNullOrWhiteSpace(cursor) || cursor == page.Cursor)
                    throw new WorkflowRuntimeException("DISCOVERY_NO_PROGRESS", "The selected provider returned an invalid or cyclic continuation.");
                action.Pending.Add(request with { Cursor = cursor });
            }
            await runtime.CheckpointAsync(state, ct);
        }
        if (action.Pending.Count > 0) return;
        PlanningCompactConstruction.RemoveStaleDiscoveryDirectories(state);
        var purpose = PlanningCompactConstruction.DiscoveryPurpose;
        var followup = PlanningCompactConstruction.DiscoveryRequest(state);
        try
        {
            PlanningConstruction.AdmitEvidenceFollowup(state, PlanningModelCalls.PrepareRequest(state, purpose, followup.Prompt,
                followup.StructuredOutputSchema!.AsObject(), state.Construction!.Limits.DraftOutputTokens), purpose);
        }
        catch (PlanningResponseException ex) when (ex.Diagnostics.Any(d => d.Code is "CONSTRUCTION_EVIDENCE_LIMIT" or "CONSTRUCTION_EVIDENCE_INVALID"))
        {
            throw new WorkflowRuntimeException("CONSTRUCTION_DISCOVERY_LIMIT",
                "The retained provider metadata cannot form a valid discovery request within the captured input ceiling. Its exact received action and completed pages remain retained; no follow-up was dispatched.");
        }
        step.PendingDiscovery = null;
        state.Phase = PlanningPhase.Discovery;
    }
}
