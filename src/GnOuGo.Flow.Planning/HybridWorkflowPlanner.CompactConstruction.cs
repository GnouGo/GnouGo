using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning;

public sealed partial class HybridWorkflowPlanner
{
    private static async Task AdvanceConstructionAsync(PlanningSession state, IPlanningRuntime runtime, CancellationToken ct)
    {
        var construction = state.Construction ?? throw new PlanningConflictException("The active construction journal is missing. Start a new session.");
        var limits = construction.Limits;
        if (limits.MaxTasksPerDraft < 1 || limits.MaxCheckpoints < 1 ||
            limits.MaxCorrectionsPerDraft < 0 || limits.MaxNonProductiveModelCalls < 1 ||
            !PlanningTokenThresholds.OptimizationAdvisory(state.Request) &&
            (limits.MaxTasksPerDraft > 32 || limits.MaxCheckpoints > 1024 ||
             limits.MaxCorrectionsPerDraft > 64 || limits.MaxNonProductiveModelCalls > 64) ||
            limits.DraftOutputTokens < 1 || limits.ReviewOutputTokens < 1)
            throw new PlanningConflictException("The captured construction contract or limits are unsupported.");
        if (construction.Compact is null) throw new PlanningConflictException("The captured compact construction state is missing.");
        PlanningCompactConstruction.ValidateBusinessContract(state);
        state.Status = PlanningStatus.Generating;
        if (construction.Compact.CurrentStep?.PendingDiscovery is not null)
        {
            await ContinueConstructionDiscoveryAsync(state, runtime, ct);
            return;
        }
        if (construction.Complete) { await CompileAsync(state, runtime, ct); return; }
        PlanningCompactConstruction.InitializeSources(state);
        if (state.PendingCall is null || state.PendingCall.Purpose == PlanningCompactConstruction.IntentPurpose)
            if (construction.Compact.Sources.FirstOrDefault(s => s.Kind is "page" or "answer_page" or "revision_page" && !s.Indexed) is { } sourcePage)
            { await IndexConstructionIntentAsync(state, runtime, sourcePage, ct); return; }
        if (!PlanningCompactConstruction.IntentDeclarationsComplete(construction.Compact))
            throw new PlanningConflictException("Complete the captured original interface declarations before generation or review.");
        if (PlanningCompactConstruction.IndependentRequest(state) is { } reading)
        {
            await ReserveCompactContinuationAsync(state, runtime, ct);
            state.Phase = PlanningCompactConstruction.IntentPurpose;
            var retry = state.Diagnostics.Any(d => d.Code == "INDEPENDENT_REFERENCE_INVALID");
            using var correction = new PlanningCorrectionAttempt(state, state.Diagnostics.Any(d => d.Required));
            try
            {
                var response = await PlanningModelCalls.CallAsync(state, runtime, state.Phase, reading.Prompt,
                    reading.StructuredOutputSchema!.AsObject(), ct, construction.Limits.DraftOutputTokens, correction);
                var decision = (response["readingV2"] ?? response["readingV1"])!.AsObject();
                if (decision["checkAvailability"] is not null)
                {
                    if (state.Diagnostics.Any(d => d.Code == PlanningCompactConstruction.CheckAvailability))
                        PlanningConstruction.Fail("REPLAN_NO_PROGRESS", "/readingV2", "This source availability check was already requested.");
                    state.Diagnostics.Add(new(PlanningCompactConstruction.CheckAvailability, "/readingV2",
                        "Check the visible read contracts before asking for a business decision.", Required: false));
                    return;
                }
                if (decision["clarifications"] is JsonArray questions)
                {
                    var parsed = questions.Deserialize(PlanningJsonContext.Default.ListPlanningQuestion)!;
                    PlanningClarifications.Suspend(state, parsed);
                    state.PendingQuestions = parsed;
                    state.Status = PlanningStatus.Clarification;
                }
                else
                {
                    var disputed = construction.Compact.Reading is { SourceHash: null, Chain: not null };
                    if (disputed && decision["chain"] is null)
                    {
                        state.Diagnostics = [new("CONSTRUCTION_REVIEW_INCONCLUSIVE", "/readingV2/chain",
                            "The source check did not establish the disputed chain.")];
                        Stop(state);
                        return;
                    }
                    PlanningCompactConstruction.AcceptReading(state, reading, decision);
                    if (disputed && construction.Candidate is { } candidate)
                    {
                        var context = new JsonObject();
                        PlanningCompactConstruction.ProjectIndependent(state, context);
                        if (context["independent"]?["conflicts"] is JsonArray { Count: > 0 } conflicts)
                        {
                            state.Diagnostics = [new("CONSTRUCTION_REVIEW_INCONCLUSIVE", "/readingV2/chain",
                                "The independent source check still conflicts with the candidate: " + conflicts.ToJsonString())];
                            candidate.Diagnostics = [.. state.Diagnostics];
                            Stop(state);
                            return;
                        }
                    }
                }
                state.Diagnostics.RemoveAll(d => d.Code is "INDEPENDENT_REFERENCE_INVALID" or PlanningCompactConstruction.CheckAvailability);
            }
            catch (PlanningResponseException)
            {
                // No new evidence can be obtained by repeating a failed re-read.
                if (retry)
                    PlanningConstruction.Fail("REPLAN_NO_PROGRESS", "/readingV2", "The corrected source reading still contains invalid references.");
                PlanningConstruction.Fail("INDEPENDENT_REFERENCE_INVALID", "/readingV2", "Select exact, unambiguous original occurrences and issued meanings.");
            }
            return;
        }
        // Drain only continuations proved by this session. A pending request
        // belongs to its original phase and always goes through receipt recovery.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            construction = state.Construction!;
            var compact = construction.Compact!;
            if (construction.Candidate is { } candidate)
            {
                if (candidate.BaseHash != PlanningConstruction.Hash(state.Plan)) throw new PlanningConflictException("The candidate baseline changed.");
                if (state.PendingCall is null && candidate.Reviews.All(row => row["purpose"]?.ToString() != PlanningConstruction.LocalPurpose) &&
                    !candidate.BusinessReviewed && !candidate.Extension.Complete)
                {
                    if (candidate.Diagnostics.Count == 0)
                    {
                        candidate.Diagnostics.AddRange(PlanningCompactConstruction.BlockDeliveryFindings(state, candidate));
                        if (candidate.Diagnostics.Count > 0) state.Diagnostics = candidate.Diagnostics.ToList();
                    }
                    if (candidate.Extension.CompleteBlock == true && TryWithdrawImpossibleClaim(state, candidate))
                    {
                        Observe();
                        await runtime.CheckpointAsync(state, ct);
                        continue;
                    }
                }
                var reconsider = HasPendingBusinessReconsideration(state);
                if (reconsider || candidate.Diagnostics.Count == 0 && NeedsBusinessReview(state, candidate) &&
                    !ConstructionBusinessReviewValid(state, candidate, candidate.Extension.Complete))
                {
                    if (seen.Count != 0) return;
                    if (!reconsider && candidate.Extension.Complete)
                        PlanningInspection.Record(state, PlanningConstruction.LocalPurpose, "skipped", "The complete workflow receives the mandatory global review directly.");
                    await ReviewConstructionAsync(state, runtime, candidate.Extension.Complete, ct);
                    return;
                }
                if (candidate.Diagnostics.Count > 0)
                {
                    if (seen.Count == 0) await CorrectConstructionAsync(state, runtime, ct);
                    return;
                }
                // Publish a received contribution as its own revision. Its receipt,
                // claims and progress must precede any derived consumer handoff.
                var authored = seen.Count == 0 && !candidate.Reviews.Any(row =>
                    row["purpose"]?.ToString() == "construction_transition" || row["transition"] is not null);
                Observe();
                await AcceptConstructionAsync(state, runtime, ct);
                if (authored || construction.Complete || state.Status != PlanningStatus.Generating) return;
                continue;
            }
            if (PlanningOptimizationThresholds.Exceeded(state, "construction", "checkpoints", construction.Checkpoints.Count + 1L, construction.Limits.MaxCheckpoints))
            {
                state.Diagnostics = [new("CONSTRUCTION_CHECKPOINT_LIMIT", "/construction", "The captured checkpoint allowance is exhausted.")];
                Stop(state); return;
            }
            if (state.Requirements is null || state.Requirements.Outcomes.Count == 0)
                throw new WorkflowRuntimeException("CONSTRUCTION_INTENT_EMPTY", "The retained source pages contain no explicit business requirement.");
            if (state.Catalog is null && compact.CurrentBlockId is not null)
            {
                state.Catalog = await runtime.DiscoverAsync(state.Request, ct);
                state.Discovery.Sources = (await runtime.Capabilities.ListSourcesAsync(ct)).ToList();
            }
            var step = compact.CurrentStep;
            if (step is not null && step.BaseHash != PlanningConstruction.Hash(state.Plan))
                throw new PlanningConflictException("The selected step has a stale baseline.");
            if (state.PendingCall is null)
            {
                if (step is { DiscoveryComplete: false, Kind: not null } &&
                    (step.OperationIds.Count > 0 || step is { Kind: "call", GroupId: not null }) &&
                    !state.Diagnostics.Any(d => d.Required) && state.EditablePaths is null)
                {
                    Observe();
                    await BindConstructionStepAsync(state, runtime, step, step.Kind, step.OperationIds.ToArray(),
                        step.GroupId, step.CloseScopes, admit: true, ct);
                    PlanningCompactConstruction.RetainPrerequisiteEvidence(state);
                    PlanningInspection.Record(state, PlanningCompactConstruction.DiscoveryPurpose, "skipped",
                        "Recovered the explicit selection against its exact operation or group interface.");
                    await runtime.CheckpointAsync(state, ct);
                    continue;
                }
                if (step is { DiscoveryComplete: false } && PlanningCompactConstruction.PrepareDiscoveryPage(state, out var address) is { } page)
                {
                    Observe(address);
                    state.Construction = page.Construction;
                    PlanningInspection.Record(state, PlanningCompactConstruction.DiscoveryPurpose, "skipped",
                        "Resolved the exact continuation of the selected directory: " + address);
                    await runtime.CheckpointAsync(state, ct);
                    continue;
                }
                var phase = step is not null ? PlanningConstruction.DraftPurpose :
                    compact.CurrentBlockId is null ? PlanningCompactConstruction.SelectPurpose : PlanningCompactConstruction.ImplementationPurpose;
                var transition = PlanningCompactConstruction.PrepareAcceptedTransition(state, out var resolution);
                if (transition is not null)
                {
                    Observe();
                    if (transition.Construction!.Candidate is not null)
                        await ValidateConstructionCandidateAsync(transition, runtime, ct);
                    if (step is not null || transition.Construction.Candidate is not { Diagnostics.Count: > 0 })
                    {
                        state.Construction = transition.Construction;
                        state.Phase = transition.Phase;
                        state.Diagnostics = transition.Diagnostics;
                        PlanningInspection.Record(state, phase, "skipped", resolution!);
                        await runtime.CheckpointAsync(state, ct);
                        continue;
                    }
                    // A speculative closure failed. Retain the accepted plan and
                    // surface its precise diagnostics for ordinary reselection.
                    state.Diagnostics = transition.Diagnostics;
                }
            }
            // Yield at the decision boundary. The next advance starts from
            // the last persisted state, without admitting a speculative call.
            if (seen.Count != 0) return;
            if (step is null)
            {
                if (compact.CurrentBlockId is null) await SelectBusinessBlockAsync(state, runtime, ct);
                else await SelectConstructionStepAsync(state, runtime, ct);
                return;
            }
            if (!step.DiscoveryComplete) { await DiscoverConstructionStepAsync(state, runtime, ct); return; }
            var repair = state.PendingCall is { } pending ? pending.Purpose == "replan" :
                state.Diagnostics.Any(d => d.Required) && !PlanningCompactConstruction.EvidenceAdmissionOnly(state);
            if (repair && state.PendingCall is null && (!PlanningModelCalls.HasDraftRepairCapacity(state, construction.DraftCorrections) || !PlanningModelCalls.HasRepairCapacity(state)))
            { Stop(state); return; }
            await GenerateConstructionAsync(state, runtime, repair, ct);
            return;
        }

        void Observe(string? address = null)
        {
            if (seen.Count >= 4096 || !seen.Add(PlanningCompactConstruction.DecisionBasis(state) + "/" + address))
                throw new WorkflowRuntimeException("CONSTRUCTION_TRANSITION_CYCLE", "Automatic construction repeated a decision state or exhausted its technical transition bound.");
        }
    }

    private static async Task ReserveCompactContinuationAsync(PlanningSession state, IPlanningRuntime runtime, CancellationToken ct)
    {
        if (state.PendingCall is not null) return;
        // The current navigation call cannot consume the draft and its mandatory reviews.
        var construction = state.Construction!;
        var reviews = PlanningCompactConstruction.RequiredReviewCalls(state);
        if (!PlanningModelCalls.HasCallCapacity(state, reviews + 2))
            throw new WorkflowRuntimeException("CONSTRUCTION_REVIEW_ALLOWANCE", "The remaining allowance cannot admit this navigation call, a draft and mandatory reviews.");
        var input = PlanningConstructionInputPolicy.EffectiveLimit(state.Request, PlanningConstruction.DraftPurpose);
        var outputs = new[] { PlanningModelCalls.ConstructionOutputLimit(state, PlanningCompactConstruction.ImplementationPurpose),
            PlanningModelCalls.ConstructionOutputLimit(state, PlanningConstruction.DraftPurpose) }
            .Concat(Enumerable.Repeat(PlanningModelCalls.ConstructionOutputLimit(state, PlanningConstruction.LocalPurpose), reviews)).ToArray();
        if (!PlanningTokenThresholds.Advisory(state.Request) && PlanningBudgetOptions.Parse(state.Request.Options)?.MaxTotalTokens is { } tokens &&
            tokens - (state.Usage?.TotalTokens ?? 0) < (long)input * outputs.Length + outputs.Sum())
            throw new WorkflowRuntimeException("CONSTRUCTION_REVIEW_ALLOWANCE", "The remaining cumulative tokens cannot admit navigation and its mandatory continuation.");
        if (runtime is IPlanningConstructionAdmission admission)
        {
            var probe = PlanningConstructionPhasePolicies.Apply(new LLMRequest { MaxTokens = outputs[0],
                Provider = state.Request.Options["generator"]?["provider"]?.GetValue<string>(),
                Model = state.Request.Options["generator"]?["model"]?.GetValue<string>() ?? "" }, state.Request, PlanningCompactConstruction.ImplementationPurpose);
            await admission.AdmitConstructionAsync(probe, input, outputs, ct);
        }
    }

    private static async Task<(JsonNode Response, LLMRequest Issued)> CompactCallAsync(PlanningSession state, IPlanningRuntime runtime,
        string purpose, Func<LLMRequest>? create, CancellationToken ct, PlanningCorrectionAttempt? correction = null)
    {
        using var ownedCorrection = correction is null ? new PlanningCorrectionAttempt(state, state.Diagnostics.Any(d => d.Required)) : null;
        correction ??= ownedCorrection!;
        if (state.PendingCall is null && state.Diagnostics.Any(d => d.Required))
        {
            if (!PlanningModelCalls.HasRepairCapacity(state) || state.Request.Options["automatic_correction"]?.ToString() == "false")
                throw new WorkflowRuntimeException("CONSTRUCTION_CORRECTION_ALLOWANCE", "The captured correction allowance cannot retry this rejected navigation action.");
            if (!correction.Enabled) state.ReplanAttempts++;
        }
        var request = state.PendingCall?.Request;
        if (request is null)
        {
            using var offer = PlanningModelCalls.Timing.StartActivity("prepare_contribution");
            var trace = new PlanningCompactConstruction.ContributionTrace();
            request = PlanningCompactConstruction.OfferContribution(state, create, purpose, trace);
            offer?.SetTag("planning.contribution.reason", trace.Reason);
            offer?.SetTag("planning.contribution.candidates", trace.Candidates);
            offer?.SetTag("planning.contribution.contracts", trace.Contracts);
            offer?.SetTag("planning.contribution.tokens", trace.MinimumTokens);
            offer?.SetTag("planning.contribution.schema_tokens", trace.SchemaTokens);
            offer?.SetTag("planning.contribution.limit", trace.Limit);
            offer?.SetTag("planning.contribution.invalid_schemas", trace.InvalidSchemas);
        }
        var dispatch = request.StructuredOutputSchema!["title"]?.ToString() == PlanningConstruction.DraftPurpose
            ? PlanningConstruction.DraftPurpose : purpose;
        if (dispatch == PlanningConstruction.DraftPurpose) await ReserveConstructionReviewAsync(state, runtime, ct);
        else await ReserveCompactContinuationAsync(state, runtime, ct);
        state.Phase = dispatch;
        PlanningModelCall? completedCall = null;
        var response = await PlanningModelCalls.CallAsync(state, runtime, dispatch, request.Prompt,
            request.StructuredOutputSchema!.AsObject(), ct, state.Construction!.Limits.DraftOutputTokens, correction,
            received: (call, _) => completedCall = call);
        request = PlanningModelCalls.CanonicalEvidenceRequest(completedCall!);
        var descriptionReadKey = purpose == PlanningCompactConstruction.DiscoveryPurpose
            ? PlanningCompactConstruction.DescriptionReadKey(state, request.StructuredOutputSchema!, response) : null;
        if (purpose == PlanningCompactConstruction.DiscoveryPurpose)
            PlanningCompactConstruction.RecordPresentedOperations(state, request.Prompt);
        var compact = PlanningCompactConstruction.State(state);
        var direct = (response["step"] ?? response["binding"])?["kind"]?.ToString() is "contribute" or "repeat" or "applyList";
        var hash = PlanningProgress.AssessAttempt(state, direct ? dispatch : purpose, response, completedCall!.Id,
            prefix: direct ? "strategy:" : "", suffix: descriptionReadKey);
        if (direct) state.Construction!.LastProposalHash = hash;
        // Retain the attempt before validation. Successful state transitions change phase/context.
        compact.FailedActions.Add(hash);
        if (purpose == PlanningCompactConstruction.DiscoveryPurpose)
            PlanningCompactConstruction.ValidateOperationPageAuthority(request.StructuredOutputSchema!, response);
        return (response, request);
    }

    private static PlanningRequirements ReadConstructionInterfaces(PlanningSession state, JsonNode response, string sourceKind)
    {
        var requirements = CloneConstructionRequirements(state);
        var inputs = response["inputs"]!.Deserialize(PlanningJsonContext.Default.ListTaskInput)!;
        var outputs = response["outputs"]!.Deserialize(PlanningJsonContext.Default.ListTaskInput)!;
        if (outputs.Any(o => o.Default is not null))
            PlanningConstruction.Fail("REQUIREMENTS_INVALID", "/outputs", "Public output declarations cannot provide defaults; the workflow must produce the requested result.");
        AddInterface(requirements.Inputs!, inputs, "/inputs");
        AddInterface(requirements.Outputs!, outputs, "/outputs");
        ValidateInterfaces(requirements.Inputs!, "/inputs");
        // Optional public outputs need no fallback; shared semantic validation still checks their exact types.
        ValidateInterfaces(requirements.Outputs!.Select(o => new TaskInput { Name = o.Name, Type = o.Type, Required = true, Default = o.Default }).ToList(), "/outputs");
        return requirements;

        void AddInterface(List<TaskInput> accepted, List<TaskInput> additions, string path)
        {
            foreach (var input in additions)
            {
                if (string.IsNullOrWhiteSpace(input.Name)) PlanningConstruction.Fail("REQUIREMENTS_INVALID", path, "Business interfaces require names.");
                var previous = accepted.SingleOrDefault(i => i.Name == input.Name);
                if (previous is not null && !PlanningClarifications.SameInputs([previous], [input]))
                    PlanningConstruction.Fail("REQUIREMENTS_CHANGED", path, "A later source page cannot rewrite an already accepted caller or public interface.");
                if (previous is null)
                {
                    var initialPublicInterface = path == "/outputs" && sourceKind == "page" && state.Construction!.Checkpoints.Count == 0;
                    if (state.Plan is not null && !initialPublicInterface)
                        PlanningConstruction.Fail("REQUIREMENTS_CHANGED", path, "Changing an accepted interface requires explicit revision.");
                    accepted.Add(input);
                }
            }
        }
        void ValidateInterfaces(List<TaskInput> interfaces, string path)
        {
            var findings = TaskPlanCompiler.ValidateConstruction(new() { Inputs = interfaces }, state.Catalog ?? new(), state.Request,
                new HashSet<string>(StringComparer.Ordinal) { "/root" }).Diagnostics;
            if (findings.Count > 0) throw new PlanningResponseException(findings.Select(d =>
            {
                var located = d with { Location = d.Location.StartsWith("/inputs", StringComparison.Ordinal) ? path + d.Location[7..] : d.Location };
                if (d.Code != "TASK_DEFAULT_INVALID") return located;
                var matches = interfaces.Where(i => d.Location == "/inputs/" + i.Name).Take(2).ToList();
                if (matches.Count != 1 || matches[0].Default is not { } supplied) return located;
                var input = matches[0];
                return located with { Location = located.Location + "/default", Message = located.Message +
                    $" Rejected declaration: type.kind={Kind(input.Type.Kind)}, type.nullable={input.Type.Nullable.ToString().ToLowerInvariant()}, default.kind={Kind(supplied.Kind)}, required={input.Required.ToString().ToLowerInvariant()}." };
            }).ToList());

            static string Kind(string? kind) => kind is { Length: > 0 and <= 32 } && kind.All(c => char.IsAsciiLetter(c) || c == '_')
                ? kind : "(unrecognized)";
        }
    }

    private static async Task SelectConstructionStepAsync(PlanningSession state, IPlanningRuntime runtime, CancellationToken ct)
    {
        if (PlanningCompactConstruction.ContinuingRule(state) is { } rule)
        {
            var probe = PlanningCompactConstruction.CloneTransitionState(state);
            var (repeated, proposal) = PlanningCompactConstruction.ContinueRule(probe, rule);
            await CommitContributionAsync(state, probe, runtime, repeated, proposal, ct);
            return;
        }
        using var correction = new PlanningCorrectionAttempt(state, state.Diagnostics.Any(d => d.Required));
        var (response, exactRequest) = await CompactCallAsync(state, runtime, PlanningCompactConstruction.ImplementationPurpose,
            null, ct, correction);
        var baseline = response["baseHash"] ?? PlanningRepairPatch.RequestContext(exactRequest)["baseHash"];
        if (baseline?.ToString() != PlanningConstruction.Hash(state.Plan))
            throw new PlanningConflictException("The step selection identifies a stale accepted checkpoint.");
        var action = ConstructionDecisionActions.Selected(exactRequest.StructuredOutputSchema!, response);
        if (await ApplyContributionChoiceAsync(state, runtime, exactRequest, response["step"], ct)) return;
        if (action == ConstructionAction.RequestCompletion)
        {
            PlanningCompactConstruction.RequestReviewInsteadOfRepeatingBlock(state, response["completionRequirementIds"]!.AsArray()
                .Select(id => id!.ToString()).ToArray());
            return;
        }
        if (action == ConstructionAction.Rollback)
        {
            correction.Reselect();
            PlanningCompactConstruction.RollbackReplacement(state, response["rollback"]!);
            return;
        }
        if (action == ConstructionAction.Resume)
        {
            var resume = response["resumeStep"]!;
            PlanningCompactConstruction.ResumeStep(state, resume["continuationId"]!.ToString(), resume["producerCheckpoint"]!.GetValue<int>(),
                PlanningCompactConstruction.ExpandSelectionInput(resume["binding"]!).Deserialize(PlanningJsonContext.Default.TaskValue)!);
            if (PlanningCompactConstruction.State(state).CurrentStep!.Kind is null)
                await ReserveCompactContinuationAsync(state, runtime, ct);
            state.Diagnostics.Clear();
            return;
        }
        if (await CompactOtherActionAsync(state, runtime, response, action, PlanningCompactConstruction.ImplementationPurpose, ct, correction: correction)) return;
        var compact = PlanningCompactConstruction.State(state);
        var selection = response["step"]!.DeepClone().AsObject();
        var inspect = selection["kind"]?.ToString() == "inspect";
        var reads = inspect ? selection["discoveryRequests"]!.Deserialize(PlanningJsonContext.Default.ListPlanningDiscoveryRequest) : null;
        if (inspect || selection["kind"]?.ToString() == "discover")
        {
            selection.Remove("discoveryRequests");
            selection.Remove("need"); // A repeat justification stays in the issued decision. It grants no authority.
            selection["kind"] = null;
        }
        if (selection["inputs"] is JsonArray inputs)
            for (var index = 0; index < inputs.Count; index++)
            {
                var expanded = PlanningCompactConstruction.ExpandSelectionInput(inputs[index]!);
                if (!ReferenceEquals(expanded, inputs[index])) inputs[index] = expanded;
            }
        var step = selection.Deserialize(PlanningJsonContext.Default.PlanningConstructionStep)!;
        PlanningCompactConstruction.BlockStep(state, step.Scope, step);
        PlanningCompactConstruction.ValidateSelection(state, step);
        var known = step.OperationIds.Count > 0;
        {
            PlanningCompactConstruction.ValidateSelectedCloseScopes(state, step);
            if (step.ContinuationBinding is not null)
                PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/step", "Selection binds only offered operations; reviewed continuation bindings belong to the producer draft.");
        }
        if (known)
        {
            PlanningCompactConstruction.ValidateKnownSelection(state, step.OperationIds, exactRequest);
            await BindConstructionStepAsync(state, runtime, step, step.Kind!, step.OperationIds.ToArray(), step.GroupId, step.CloseScopes, admit: true, ct);
        }
        else step.DiscoveryComplete = step.Kind is not null && step.Kind != "operation";
        compact.NextStep++;
        compact.CurrentStep = step;
        if (step.DiscoveryComplete)
            PlanningInspection.Record(state, PlanningCompactConstruction.DiscoveryPurpose, "skipped", "The selected implementation already has the exact contracts it needs.");
        if (step.Kind is null) await ReserveCompactContinuationAsync(state, runtime, ct);
        if (!known) compact.PendingCommitments.Clear();
        PlanningCompactConstruction.RetainPrerequisiteEvidence(state);
        state.Diagnostics.Clear();
        if (reads is not null) await ConstructionDiscoveryAsync(state, runtime, reads, ct, correction);
    }

    private static async Task DiscoverConstructionStepAsync(PlanningSession state, IPlanningRuntime runtime, CancellationToken ct)
    {
        var compact = PlanningCompactConstruction.State(state); var step = compact.CurrentStep!;
        var issued = state.PendingCall?.Request;
        var correcting = state.Diagnostics.Any(d => d.Required);
        using var correction = new PlanningCorrectionAttempt(state, correcting);
        var (response, exactRequest) = await CompactCallAsync(state, runtime, PlanningCompactConstruction.DiscoveryPurpose,
            () => PlanningCompactConstruction.DiscoveryRequest(state), ct, correction);
        var action = ConstructionDecisionActions.Selected(exactRequest.StructuredOutputSchema!, response);
        if (await ApplyContributionChoiceAsync(state, runtime, exactRequest, response["binding"], ct)) return;
        if (action == ConstructionAction.CapabilityGap)
        {
            var gap = response["capabilityGap"]!;
            if (!PlanningCompactConstruction.CanReportCapabilityGap(state) ||
                !step.RequirementIds.Contains(gap["requirementId"]?.ToString() ?? "") ||
                string.IsNullOrWhiteSpace(gap["missingEffect"]?.ToString()) || string.IsNullOrWhiteSpace(gap["compositionConsidered"]?.ToString()))
                PlanningConstruction.Fail("DISCOVERY_GAP_INVALID", "/capabilityGap", "A technical gap needs the complete current directories, a selected obligation and the evaluated composition.");
            var gapDescription = $"Required effect for {gap["requirementId"]}: {gap["missingEffect"]}. Composition examined: {gap["compositionConsidered"]}.";
            List<PlanningQuestion> questions = [new("capability_gap", gapDescription + " Which approved capability or alternative composition is available?", [], null)];
            PlanningClarifications.Suspend(state, questions);
            state.PendingQuestions = questions;
            state.Diagnostics.Add(new("DISCOVERY_CAPABILITY_GAP", "/capabilityGap", gapDescription, Required: false));
            state.Status = PlanningStatus.Clarification;
            return;
        }
        if (action == ConstructionAction.Reselect)
        {
            var decision = PlanningCompactConstruction.ReadReselection(state, response["reselectStep"]!, exactRequest!.StructuredOutputSchema!);
            // Interruption diagnostics can be added after dispatch. Only the exact
            // issued context establishes whether this navigation call was charged
            // as a correction before its durable pending checkpoint.
            if (issued is not null)
            {
                var context = JsonNode.Parse(issued.Prompt[(issued.Prompt.LastIndexOf('\n') + 1)..]);
                correcting = context?["diagnostics"]?.AsArray().Any(d => d?["required"]?.GetValue<bool>() == true) == true;
            }
            if (!PlanningCompactConstruction.CanReselectDiscovery(state) || string.IsNullOrWhiteSpace(decision.Reason))
                PlanningConstruction.Fail("CONSTRUCTION_RESELECTION_INVALID", "/reselectStep", "Reselect only an inspected tentative operation step, as one bounded action within its retained correction authority.");
            if (!correcting && !PlanningModelCalls.HasRepairCapacity(state))
                PlanningConstruction.Fail("CONSTRUCTION_CORRECTION_ALLOWANCE", "/reselectStep", "The retained correction allowance cannot admit tentative-step reselection.");
            if (correction.Enabled) correction.Reselect();
            else
            {
                if (!correcting) state.ReplanAttempts++;
                state.Construction!.DraftCorrections++;
            }
            state.Diagnostics.Add(new("CONSTRUCTION_TENTATIVE_SELECTION", "/construction/compact/currentStep", decision.Reason));
            PlanningCompactConstruction.Reselect(state, decision);
            // The rejected decision and its diagnostics remain evidence. This action consumed
            // one correction; the replacement selection must not charge the same action again.
            state.Diagnostics.Clear();
            return;
        }
        var descriptionReadKey = PlanningCompactConstruction.DescriptionReadKey(state, exactRequest!.StructuredOutputSchema!, response);
        if (await CompactOtherActionAsync(state, runtime, response, action, PlanningCompactConstruction.DiscoveryPurpose, ct, descriptionReadKey, correction, exactRequest.StructuredOutputSchema)) return;
        var binding = response["binding"] as JsonObject;
        var operations = (binding?["operationIds"] ?? response["operationIds"])!.AsArray().Select(o => o!.ToString()).ToArray();
        operations = PlanningCompactConstruction.ResolveDiscoveryNames(state, exactRequest.Prompt, operations);
        var kind = binding?["kind"]?.ToString() ?? "operation";
        if (kind == "compose") kind = "operation";
        var groupId = binding?["groupId"]?.ToString();
        var closeScopes = binding?["closeScopes"]?.AsArray().Select(value => value!.ToString()).ToList();
        await BindConstructionStepAsync(state, runtime, step, kind, operations, groupId, closeScopes, admit: binding is not null, ct);
        PlanningCompactConstruction.RetainPrerequisiteEvidence(state);
        state.Diagnostics.Clear();
    }

    private static async Task<bool> ApplyContributionChoiceAsync(PlanningSession state, IPlanningRuntime runtime,
        LLMRequest request, JsonNode? action, CancellationToken ct)
    {
        if (action?["kind"]?.ToString() == "navigate") return true;
        if (action?["kind"]?.ToString() is not ("contribute" or "repeat" or "applyList")) return false;
        var probe = PlanningCompactConstruction.CloneTransitionState(state);
        var (step, proposal) = PlanningCompactConstruction.ReadContribution(probe, request, action);
        await CommitContributionAsync(state, probe, runtime, step, proposal, ct);
        return true;
    }

    private static async Task CommitContributionAsync(PlanningSession state, PlanningSession probe, IPlanningRuntime runtime,
        PlanningConstructionStep step, PlanningConstructionResponse proposal, CancellationToken ct)
    {
        var compact = PlanningCompactConstruction.State(probe);
        if (compact.CurrentStep is null) compact.NextStep++;
        compact.CurrentStep = step;
        await BindConstructionStepAsync(probe, runtime, step, step.Kind!, [.. step.OperationIds], null, null, admit: false, ct);
        probe.Construction!.IssuedBaseHash = step.BaseHash;
        probe.Diagnostics.Clear();
        await ApplyContributionAsync(probe, runtime, proposal, repair: false, ct);
        state.Construction = probe.Construction;
        state.Requirements = probe.Requirements;
        state.Catalog = probe.Catalog;
        state.Diagnostics = probe.Diagnostics;
        state.Status = probe.Status;
        state.InspectionEvents = probe.InspectionEvents;
        state.ThresholdWarnings = probe.ThresholdWarnings;
    }

    private static async Task BindConstructionStepAsync(PlanningSession state, IPlanningRuntime runtime, PlanningConstructionStep step,
        string kind, string[] operations, string? groupId, List<string>? closeScopes, bool admit, CancellationToken ct)
    {
        if (PlanningOptimizationThresholds.Exceeded(state, "binding", "operations", operations.Length, state.Construction!.Limits.MaxTasksPerDraft) ||
            kind == "operation" && operations.Length == 0 ||
            !PlanningCompactConstruction.SupportsBusinessFragment(kind) && operations.Length != 0 ||
            kind == "call" && groupId is null ||
            !PlanningCompactConstruction.SupportsBusinessFragment(kind) && groupId is not null)
            PlanningConstruction.Fail("DISCOVERY_SELECTION_INVALID", "/binding", "Bind only exact operations within this business fragment's captured allowance and selected group authority.");
        foreach (var operation in operations)
        {
            var retained = PlanningCompactConstruction.RetainedContracts(state).Where(c => TaskOperations.Id(c) == operation).ToArray();
            if (retained.Length != 0)
            {
                if (PlanningCompactConstruction.UniqueAllowedContract(state, retained) is null)
                    PlanningConstruction.Fail("DISCOVERY_SELECTION_INVALID", "/operationIds", "The retained operation must have one exact, policy-allowed original.");
                continue;
            }
            var discovered = PlanningCompactConstruction.DescriptorCandidates(state, PlanningDiscoveryFocus.VisiblePages(state))
                .SingleOrDefault(summary => summary.Operation!.Id == operation);
            if (discovered is null) PlanningConstruction.Fail("DISCOVERY_SELECTION_INVALID", "/operationIds", "Select an unambiguous discovered operation.");
            await PlanningDiscoveryContext.ResolveAsync(state, runtime, discovered!, ct);
        }
        if (admit)
        {
            var probe = PlanningCompactConstruction.CloneTransitionState(state);
            var selected = JsonSerializer.Deserialize(JsonSerializer.Serialize(step, PlanningJsonContext.Default.PlanningConstructionStep), PlanningJsonContext.Default.PlanningConstructionStep)!;
            probe.Construction!.Compact!.CurrentStep = selected;
            selected.Kind = kind; selected.GroupId = groupId;
            selected.CloseScopes = closeScopes;
            selected.OperationIds = operations.Distinct(StringComparer.Ordinal).ToList(); selected.DiscoveryComplete = true;
            PlanningCompactConstruction.ValidateSelection(probe, selected);
            PlanningCompactConstruction.ValidateSelectedCloseScopes(probe, selected);
            PlanningCompactConstruction.RetainPrerequisiteEvidence(probe);
            var draft = PlanningConstruction.DraftRequest(probe, repair: false);
            try
            {
                PlanningConstruction.AdmitEvidenceFollowup(state, PlanningModelCalls.PrepareRequest(probe, PlanningConstruction.DraftPurpose,
                    draft.Prompt, draft.StructuredOutputSchema!.AsObject(), probe.Construction.Limits.DraftOutputTokens), PlanningConstruction.DraftPurpose);
            }
            catch (PlanningResponseException ex) when (ex.Diagnostics.Any(d => d.Code == "CONSTRUCTION_EVIDENCE_LIMIT"))
            {
                throw new WorkflowRuntimeException("CONSTRUCTION_CONTRACT_LIMIT",
                    "The selected operations' mandatory original constraint closure and complete generation grammar exceed the captured input ceiling. No implementation binding was accepted.");
            }
            step.Kind = selected.Kind; step.GroupId = selected.GroupId;
            step.CloseScopes = selected.CloseScopes;
        }
        step.OperationIds = operations.Distinct(StringComparer.Ordinal).ToList();
        // The independent selection decision precedes the draft being assessed.
        // These bindings stay tentative until that draft and its review are accepted.
        PlanningCompactConstruction.State(state).PendingCommitments = step.RequirementIds.ToDictionary(id => id,
            _ => step.OperationIds.Select(operation => new PlanningCommitment(operation)).ToList(), StringComparer.Ordinal);
        step.DiscoveryComplete = true;
    }

    private static async Task<bool> CompactOtherActionAsync(PlanningSession state, IPlanningRuntime runtime,
        JsonNode response, ConstructionAction action, string purpose, CancellationToken ct, string? descriptionReadKey = null, PlanningCorrectionAttempt? correction = null,
        JsonNode? issuedDiscoverySchema = null)
    {
        if (action == ConstructionAction.ReadEvidence)
        {
            var evidence = response["evidenceRequests"]!.AsArray();
            PlanningConstruction.LoadEvidence(state, evidence.Select(e => e!.ToString()).ToList(), descriptionReadKey,
                followup: next =>
                {
                    var request = purpose == PlanningCompactConstruction.ImplementationPurpose
                        ? PlanningCompactConstruction.ImplementationRequest(next)
                        : PlanningCompactConstruction.DiscoveryRequest(next);
                    return PlanningModelCalls.PrepareRequest(next, purpose, request.Prompt, request.StructuredOutputSchema!.AsObject(), next.Construction!.Limits.DraftOutputTokens);
                }, purpose: purpose, issuedDiscoverySchema: issuedDiscoverySchema);
            state.Diagnostics.RemoveAll(d => d.Location == "/evidenceRequests" &&
                    d.Code is "CONSTRUCTION_EVIDENCE_UNKNOWN" or "CONSTRUCTION_EVIDENCE_INVALID" or "CONSTRUCTION_EVIDENCE_LIMIT");
            correction?.EvidenceAccepted();
            return true;
        }
        if (action == ConstructionAction.Clarify)
        {
            var parsed = response["clarifications"]!.Deserialize(PlanningJsonContext.Default.ListPlanningQuestion)!;
            PlanningClarifications.Suspend(state, parsed); state.PendingQuestions = parsed; state.Status = PlanningStatus.Clarification;
            return true;
        }
        if (action == ConstructionAction.Discover)
        {
            await ConstructionDiscoveryAsync(state, runtime, response["discoveryRequests"]!.Deserialize(PlanningJsonContext.Default.ListPlanningDiscoveryRequest)!, ct, correction);
            return true;
        }
        return false;
    }
}
