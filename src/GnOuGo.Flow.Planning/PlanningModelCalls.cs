using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
namespace GnOuGo.Flow.Planning;

internal static partial class PlanningModelCalls
{
    internal static readonly System.Diagnostics.ActivitySource Timing = new("GnOuGo.Flow.Planning");
    // Examine only rejected completions. Whitespace inside a JSON string is data.
    private static int TrailingStructuralWhitespace(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var end = text.Length;
        while (end > 0 && text[end - 1] is ' ' or '\r' or '\n' or '\t') end--;
        var length = text.Length - end;
        if (length < 4096) return 0;
        var quoted = false;
        for (var i = 0; i < end; i++)
        {
            if (quoted && text[i] == '\\') i++;
            else if (text[i] == '"') quoted = !quoted;
        }
        return quoted ? 0 : length;
    }

    // Active responses use Unicode code-point bounds; exact requests still govern recovery.
    internal const string UnicodeStringLengths = "GnOuGo planning response: string length limits count Unicode code points.";
    internal static IReadOnlyList<PlanningInstanceFinding> ValidateResponseFindings(JsonNode? response, JsonNode issuedSchema) =>
        JsonSchemaInstanceValidator.ValidateInstanceFindings(response, issuedSchema,
            unicodeStringLengths: true);
    internal static int CallLimit(PlanningSession state) => Math.Min(state.Request.MaxModelCalls,
        PlanningBudgetOptions.Parse(state.Request.Options)?.MaxCalls ?? state.Request.MaxModelCalls);
    internal static long CallsUsed(PlanningSession state) => Math.Max(state.ModelCalls, state.Usage?.Calls ?? 0);
    internal static long RemainingCalls(PlanningSession state) => Math.Max(0, CallLimit(state) - CallsUsed(state));
    internal static int RemainingRepairs(PlanningSession state) => Math.Max(0, state.Request.MaxReplanAttempts - state.ReplanAttempts);
    internal static bool HasCallCapacity(PlanningSession state, long required = 1) =>
        PlanningApplicationBudget.TrackingOnly(state.Request) ||
        PlanningTokenThresholds.OptimizationAdvisory(state.Request) && !PlanningApplicationBudget.EnforceSessionLimits(state.Request) ||
        RemainingCalls(state) >= required;
    private static bool RepairsAdvisory(PlanningSession state) => PlanningTokenThresholds.OptimizationAdvisory(state.Request) &&
        state.Request.Options["diagnostic_progress_policy"]?.ToString() != PlanningTokenThresholds.BoundedRepairs;
    internal static bool HasRepairCapacity(PlanningSession state) => RepairsAdvisory(state) || RemainingRepairs(state) > 0;
    internal static bool HasDraftRepairCapacity(PlanningSession state, int corrections) =>
        RepairsAdvisory(state) || corrections < state.Construction!.Limits.MaxCorrectionsPerDraft;
    internal static bool IsRepair(PlanningSession state) => state.Diagnostics.Any(d => d.Required &&
        d.Code is not (ErrorCodes.LlmBudgetExceeded or "DISCOVERY_INCOMPLETE" or "DISCOVERY_NOT_ALLOWED"));
    internal static int ConstructionOutputLimit(PlanningSession state, string purpose) =>
        PlanningConstructionPhasePolicies.Resolve(state.Request, purpose).OutputTokens;

    internal static void EnsureCallAvailable(PlanningSession state)
    {
        if (PlanningTokenThresholds.OptimizationAdvisory(state.Request) && CallsUsed(state) >= CallLimit(state))
            PlanningOptimizationThresholds.Record(state, "dispatch", "model_calls", CallsUsed(state) + 1, CallLimit(state));
        if (!HasCallCapacity(state))
            throw new WorkflowRuntimeException(ErrorCodes.LlmBudgetExceeded,
                $"The session model-call budget was exhausted ({CallsUsed(state)}/{CallLimit(state)} calls). Input/output token settings do not extend this cumulative allowance. Start a new planning session; retained requests and accounting remain unchanged.",
                details: new JsonObject { ["scope"] = "planning_session", ["origin"] = state.Request.Options[PlanningApplicationBudget.OptionName]?["origin"]?.ToString() ?? "captured_planning_request",
                    ["limit_kind"] = "calls", ["allowance"] = CallLimit(state), ["required_reservation"] = CallsUsed(state) + 1,
                    ["dispatch_status"] = "not_started" });
    }

    internal static LLMRequest PrepareRequest(PlanningSession state, string purpose, string prompt, JsonObject schema, int? outputLimit = null,
        int? requiredReviewCalls = null) => PrepareRequest(state, purpose, prompt, schema, outputLimit, requiredReviewCalls, out _);

    internal static LLMRequest PrepareRequest(PlanningSession state, string purpose, string prompt, JsonObject schema, int? outputLimit,
        int? requiredReviewCalls, out PlanningEvidenceAddresses? evidenceAddresses)
    {
        using var preparation = Timing.StartActivity("prepare_model_request");
        {
            schema = schema.DeepClone().AsObject();
            schema["title"] = purpose;
            schema["$comment"] = UnicodeStringLengths;
            if (purpose is PlanningConstruction.DraftPurpose or "replan")
                PlanningCompactConstruction.ProjectIssuedBlockContinuation(schema);
        }
        var request = PlanningConstructionPhasePolicies.Apply(new LLMRequest
        {
            Provider = state.Request.Options["generator"]?["provider"]?.GetValue<string>(),
            Model = state.Request.Options["generator"]?["model"]?.GetValue<string>() ?? "",
            Prompt = prompt, StructuredOutputSchema = schema, StructuredOutputStrict = true, UseBackgroundMode = true,
            MaxTokens = outputLimit
        }, state.Request, purpose);
        if (PlanningTransportPolicies.Read(state.Request) is not null)
            request.RequiredReviewCalls = Math.Max(0, (requiredReviewCalls ?? PlanningCompactConstruction.RequiredReviewCalls(state)) -
                    (purpose is PlanningConstruction.LocalPurpose or PlanningConstruction.GlobalPurpose ? 1 : 0));
        if (ReissueSource(state) is not null) request.DisableTransportRetries = true;
        request.Prompt = PlanningPromptPresentation.ShareDuplicateContractSchemas(request.Prompt);
        evidenceAddresses = PrepareEvidenceAddresses(state, request);
        var phase = PlanningConstructionInputPolicy.ForPresentation(state.Request, purpose);
        // The last review page may be shorter than the presentation target.
        // Keep its assigned rows separate from earlier producers as on full pages.
        if (purpose is PlanningConstruction.LocalPurpose or PlanningConstruction.GlobalPurpose or "replan" &&
            (ModelRequestAdmission.EstimateTokens(request) > phase.TargetInputTokens ||
             purpose == PlanningConstruction.GlobalPurpose && PlanningSessionCreation.CompactWire(state) &&
             request.Prompt.Contains("\"recordedSequence\":", StringComparison.Ordinal)))
            request.Prompt = PlanningBusinessReviewPresentation.CompactValues(request.Prompt);
        if (request.StructuredOutputSchema?["$defs"] is JsonObject)
            request.StructuredOutputSchema = PlanningSchemas.Compact(request.StructuredOutputSchema.AsObject(), preserveDescriptions: true);
        else if (purpose is PlanningConstruction.DraftPurpose or "replan" &&
            PlanningSessionCreation.CompactWire(state) && ModelRequestAdmission.EstimateTokens(request) > phase.TargetInputTokens)
        {
            // Fixed port and repair menus can repeat whole value grammars
            // without defining any shared types. Keep semantic field names
            // and the root action envelope stable for reply normalization.
            var shared = request.StructuredOutputSchema!.DeepClone().AsObject();
            var definitions = new JsonObject();
            shared["$defs"] = definitions;
            var nested = new List<JsonObject>();
            PlanningSchemas.Visit(shared, node =>
            {
                if ((node["type"] is JsonValue || node["anyOf"] is JsonArray) &&
                    node.Parent?.Parent?.Parent is not null && node["properties"]?["dependsOn"] is null &&
                    !(node.Parent is JsonObject && node.GetPropertyName() is "kind" or "action" or "slot"))
                    nested.Add(node);
            });
            PlanningSchemas.ShareRepeatedSchemas(shared, definitions, schemaNodes: nested);
            if (definitions.Count > 0 && shared.ToJsonString().Length < request.StructuredOutputSchema.ToJsonString().Length &&
                PlanningContractValidation.ValidateSchema(shared, true).Count == 0)
                request.StructuredOutputSchema = shared;
        }
        if (purpose is PlanningConstruction.LocalPurpose or PlanningConstruction.GlobalPurpose)
            PlanningReviewReferenceDomains.Share(request.StructuredOutputSchema);
        if (purpose == PlanningCompactConstruction.DiscoveryPurpose && !PlanningSessionCreation.CompactWire(state))
            request.StructuredOutputSchema = PlanningEvidenceSelectionWire.Project(
                PlanningPromptPresentation.OrderBoundedArrayAlternativesFirst(request.StructuredOutputSchema!));
        if (purpose == PlanningCompactConstruction.SelectPurpose)
            request.Prompt = PlanningPromptPresentation.PresentBusinessDependencyFields(request.Prompt);
        var compactPrompt = request.Prompt;
        var strict = !PlanningTokenThresholds.OptimizationAdvisory(state.Request);
        bool OverTarget() => strict && ModelRequestAdmission.EstimateTokens(request) > phase.TargetInputTokens;
        var groupComposition = purpose is PlanningCompactConstruction.ImplementationPurpose or PlanningCompactConstruction.DiscoveryPurpose &&
            ConstructionDecisionActions.OffersGroup(request.StructuredOutputSchema!);
        if (groupComposition)
            request.Prompt = PlanningPromptPresentation.PresentGroupCompositionGuidance(request.Prompt);
        var materialization = purpose == PlanningCompactConstruction.DiscoveryPurpose &&
            state.Construction?.Compact is not null &&
            state.Construction.Evidence?.Any(item => item.Key.StartsWith("description:", StringComparison.Ordinal) && item.Value is JsonObject) == true &&
            !PlanningCompactConstruction.CompletionOnly(state);
        if (materialization)
            request.Prompt = PlanningPromptPresentation.PresentContractMaterializationGuidance(request.Prompt);
        if (purpose == PlanningCompactConstruction.DiscoveryPurpose)
            request.Prompt = PlanningPromptPresentation.PresentDiscoveryResponseFields(request.Prompt, request.StructuredOutputSchema!);
        var recordedDraft = schema["properties"]?["step"]?["anyOf"]?[0]?["properties"]?["sourceOrder"] is not null ||
            (schema["properties"]?["step"] ?? schema["properties"]?["extension"])?["anyOf"]?[0]?["properties"]?["operations"] is not null;
        var arguments = purpose == PlanningConstruction.DraftPurpose &&
            schema["properties"]?["extension"]?["anyOf"]?[0]?["properties"] is JsonObject fields &&
            (fields["arguments"] is not null || fields["bindings"] is not null);
        var operationRepair = purpose == "replan" && PlanningSessionCreation.CompactWire(state) &&
            state.Construction?.Candidate is { AuthorizedPaths.Count: > 0 } revision &&
            TaskPlanRevisions.Tasks(revision.Plan).All(task => task.Kind == "operation");
        var recorded = purpose is PlanningConstruction.GlobalPurpose or "replan" &&
            PlanningSessionCreation.CompactWire(state) && state.Construction?.Candidate is { } held &&
            PlanningBusinessProjection.RecordedSequence(held.Plan) is not null;
        var compactJson = purpose is PlanningCompactConstruction.ImplementationPurpose or PlanningCompactConstruction.DiscoveryPurpose or PlanningConstruction.DraftPurpose;
        if (compactJson) request.Prompt = PlanningPromptPresentation.PresentCompactJsonGuidance(request.Prompt);
        if (purpose is PlanningCompactConstruction.DiscoveryPurpose or PlanningConstruction.DraftPurpose or "replan")
        {
            var beforeInputGuidance = request.Prompt;
            if (ConstructionDecisionActions.OffersRuntimePrerequisite(request.StructuredOutputSchema!))
                request.Prompt = PlanningPromptPresentation.PresentRuntimePrerequisiteGuidance(request.Prompt);
            if (!recordedDraft && !recorded && !arguments && !operationRepair && purpose != PlanningCompactConstruction.DiscoveryPurpose &&
                (schema["properties"]?["step"] is null && schema["properties"]?["binding"] is null ||
                 PlanningSchemaReferences.Walk(schema, "", 0).Any(item =>
                     item.Schema["properties"]?["kind"]?["enum"]?[0]?.ToString() == "transform")))
                request.Prompt = PlanningPromptPresentation.PresentInferenceInputGuidance(request.Prompt, state.Catalog?.MaxLoopIterations);
            if (OverTarget()) request.Prompt = beforeInputGuidance;
        }
        if (!recordedDraft && !recorded && purpose is PlanningCompactConstruction.SelectPurpose or PlanningCompactConstruction.ImplementationPurpose or
            PlanningCompactConstruction.DiscoveryPurpose or PlanningConstruction.DraftPurpose or
            PlanningConstruction.LocalPurpose or PlanningConstruction.GlobalPurpose)
        {
            var beforeFailureGuidance = request.Prompt;
            request.Prompt = PlanningPromptPresentation.PresentFailureObligationGuidance(request.Prompt);
            if (OverTarget()) request.Prompt = beforeFailureGuidance;
        }
        string? beforeLifecycleGuidance = null;
        if (compactJson && !recordedDraft && !arguments)
        {
            beforeLifecycleGuidance = request.Prompt;
            request.Prompt = PlanningPromptPresentation.PresentLifecycleScopeGuidance(request.Prompt,
                purpose == PlanningConstruction.DraftPurpose ? null : request.StructuredOutputSchema);
        }
        if (PlanningSessionCreation.CompactWire(state) && purpose is PlanningCompactConstruction.ImplementationPurpose
            or PlanningCompactConstruction.DiscoveryPurpose or PlanningConstruction.DraftPurpose or "replan")
            PlanningActionWire.Project(request.StructuredOutputSchema!.AsObject());
        // Schema sharing can move whole alternatives into definitions. Bind
        // the allocation to exactly the schema that the journal will verify.
        if (phase.BoundCompactOutput)
            request.MaxTokens = PlanningConstructionPhasePolicies.Allocation(phase, request.StructuredOutputSchema);
        // Bind the evidence basis after fresh field presentation; issued recovery
        // keeps its exact captured prompt/schema instead of preparing another one.
        var prefix = state.Request.SessionId + ":" + (state.ModelCalls + 1) + ":" +
            (evidenceAddresses is null ? "" : evidenceAddresses.MapHash + ":");
        void BindIdentity(string content)
        {
            request.Prompt = content;
            request.ClientRequestId = prefix + IssuedIdentityHash(request, null);
        }
        BindIdentity(request.Prompt);
        if (beforeLifecycleGuidance is not null && OverTarget()) BindIdentity(beforeLifecycleGuidance);
        if (compactJson && ModelRequestAdmission.EstimateTokens(request) > phase.MaxInputTokens)
        {
            BindIdentity(PlanningPromptPresentation.PresentFailureObligationGuidance(compactPrompt));
            if (ModelRequestAdmission.EstimateTokens(request) > phase.MaxInputTokens) BindIdentity(compactPrompt);
        }
        if (evidenceAddresses is not null)
        {
            _ = IssuedIdentityHash(request, evidenceAddresses);
            evidenceAddresses.RequestHash = RequestHash(request);
        }
        return request;
    }

    private static long? CountLocally(IPlanningRuntime runtime, LLMRequest request)
    {
        if (runtime is not ILocalPlanningTokenCounter counter) return null;
        // A provider adapter cannot change the measured, identity-bound request.
        var copy = JsonSerializer.Deserialize(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest),
            PlanningJsonContext.Default.LLMRequest)!;
        try { return counter.CountRenderedInput(copy) is > 0 and var tokens ? tokens : null; }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { return null; }
    }

    internal static async Task<JsonNode> CallAsync(PlanningSession state, IPlanningRuntime runtime, string purpose, string prompt, JsonObject schema, CancellationToken ct, int? outputLimit = null,
        PlanningCorrectionAttempt? correction = null, Action? issued = null, Action<PlanningModelCall, JsonNode>? received = null)
    {
        ct.ThrowIfCancellationRequested();
        PlanningRequestMeasurement? activeMeasurement = state.PendingCall is { } pendingMeasurement
            ? state.RequestMeasurements?.SingleOrDefault(measurement => measurement.RequestId == pendingMeasurement.Id) : null;
        using var warnings = PlanningTokenThresholds.Observe((stage, kind, current, threshold) =>
        {
            if (activeMeasurement is not null) PlanningInputWarnings.Add(activeMeasurement, stage, kind, current, threshold);
        });
        var recovering = state.PendingCall is not null;
        if (!recovering)
        {
            PlanningProgress.EnsureCallAvailable(state);
            EnsureCallAvailable(state);
            var request = PrepareRequest(state, purpose, prompt, schema, outputLimit, null, out var evidenceAddresses);
            schema = request.StructuredOutputSchema!.AsObject();
            if (purpose == PlanningCompactConstruction.IntentPurpose) PlanningProgress.CheckIntentCorrection(state, request);
            var pageSchema = schema["properties"]?[PlanningActionWire.Field] is null ? schema : PlanningActionWire.CanonicalSchema(schema.DeepClone());
            if (purpose is PlanningCompactConstruction.ImplementationPurpose or PlanningCompactConstruction.DiscoveryPurpose or PlanningConstruction.DraftPurpose or "replan" &&
                pageSchema["properties"] is JsonObject properties && (properties.ContainsKey("step") || properties.ContainsKey("binding") || properties.ContainsKey("extension") || properties.ContainsKey("patch")))
                ConstructionDecisionActions.VerifyPage(state, purpose, pageSchema, PlanningRepairPatch.RequestContext(request));
            var inputLimit = PlanningConstructionInputPolicy.EffectiveLimit(state.Request, purpose);
            var measured = PlanningRequestMeasurements.Measure(request, purpose, inputLimit, state.Construction?.Compact?.CurrentStep?.Id);
            measured.BlockId = state.Construction?.Compact?.CurrentBlockId;
            if (purpose == PlanningConstruction.GlobalPurpose)
                measured.BaselineHash ??= state.Construction!.Candidate?.BaseHash;
            var retainedMeasurements = state.RequestMeasurements ??= [];
            var measurement = retainedMeasurements.SingleOrDefault(m => m.RequestHash == measured.RequestHash);
            if (measurement is null) { measurement = measured; retainedMeasurements.Add(measurement); }
            measurement.ReissuedFrom = ReissueSource(state)?.RequestId;
            activeMeasurement = measurement;
            measurement.IssuedOutputTokens = request.MaxTokens;
            PlanningInputWarnings.Record(state, purpose, measurement);
            var violations = PlanningContractValidation.ValidateSchema(schema, strict: true);
            if (violations.Count != 0)
            {
                await RejectMeasurement();
                throw new WorkflowRuntimeException("MODEL_SCHEMA_INVALID",
                    "The response schema is outside the supported structured-output profile. Planning stopped before dispatch without consuming a model call or repair. " + string.Join("; ", violations),
                    details: new JsonObject { ["location"] = "/phases/" + purpose });
            }
            measurement.LocalInputTokens = CountLocally(runtime, request);
            var inputTokens = Math.Max(measured.EstimatedInputTokens, measurement.LocalInputTokens ?? 0);
            var local = inputTokens > measured.EstimatedInputTokens;
            if (inputTokens > inputLimit)
            {
                await RejectMeasurement();
                var basis = local ? "exact local rendered input count" : "conservative input estimate";
                var message = $"The {basis} for the complete {purpose} request (prompt and response schema) is {inputTokens} tokens; the captured limit is {inputLimit}. Planning stopped before dispatch without consuming another model call or repair. Required context must fit the captured phase allowance; retained requests and cumulative budgets remain unchanged.";
                var largest = measured.Components.MaxBy(component => component.SerializedBytes);
                if (largest is not null) message += $" The largest serialized component is {largest.Component} ({largest.SerializedBytes} bytes).";
                throw new WorkflowRuntimeException("MODEL_INPUT_LIMIT", message,
                    details: new JsonObject { ["location"] = "/phases/" + purpose, ["limit_kind"] = "request_input_allowance",
                        ["limit"] = inputLimit, ["current"] = inputTokens, ["measurement"] = local ? "local_rendered_tokens" : "estimated_tokens", ["unit"] = "tokens",
                        ["largest_component"] = largest?.Component, ["component_bytes"] = largest?.SerializedBytes,
                        ["stage"] = purpose, ["dispatch_status"] = "not_started" });
            }
            try { if (runtime is WorkflowPlanningRuntime actual) await actual.AdmitAsync(request, inputLimit, purpose, ct); }
            catch { await RejectMeasurement(); throw; }
            correction?.Reserve();
            measurement.Admission = "admitted";
            PlanningProgress.Initialize(state);
            state.ModelCalls++;
            if (purpose == "replan" && correction?.Enabled != true) state.ReplanAttempts++;
            state.PendingCall = new() { Id = request.ClientRequestId!, Purpose = purpose, Request = request,
                CorrectionAccounting = correction?.IssuedMode, EvidenceAddresses = evidenceAddresses };
            PlanningInspection.Record(state, purpose, "active", "Exact request prepared and admitted; waiting for the provider.");
            issued?.Invoke();
            state.PendingCall.DecisionBasis = PlanningCompactConstruction.DecisionBasis(state);
            await runtime.CheckpointAsync(state, ct);

            async Task RejectMeasurement()
            {
                measurement.Admission = "rejected_before_dispatch";
                await runtime.CheckpointAsync(state, ct);
            }
        }
        var call = state.PendingCall!;
        if (recovering) VerifyDecisionBasis();
        if (call.Purpose != purpose) throw new PlanningConflictException("Complete the pending request before changing planning phases.");
        ValidateEvidenceAddresses(call);
        System.Diagnostics.Activity.Current?.SetTag("gnougo.llm.stage", purpose);
        System.Diagnostics.Activity.Current?.SetTag("gnougo.planning.block_id", state.Construction?.Compact?.CurrentBlockId);
        System.Diagnostics.Activity.Current?.SetTag("gnougo.planning.step_id", state.Construction?.Compact?.CurrentStep?.Id);
        var dispatchRevision = state.Revision;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        LLMResponse response;
        try { response = await runtime.CallAsync(call.Request, purpose, ct); }
        catch (Exception error)
        {
            var refused = error is WorkflowRuntimeException failure &&
                failure.Code is ErrorCodes.LlmBudgetExceeded or ErrorCodes.LlmBudgetUnverifiable &&
                failure.Details?["dispatch_status"]?.ToString() == "not_started" &&
                (failure.Details["request_id"] is null || failure.Details["request_id"]?.ToString() == call.Id);
            var streamStalled = error is WorkflowRuntimeException { Code: ErrorCodes.ModelOutputStalled };
            if (activeMeasurement is not null) activeMeasurement.Result = streamStalled ? "output_stalled" : refused ? "financial_refusal_before_dispatch" : "no_retained_completion";
            PlanningInspection.Record(state, purpose, ct.IsCancellationRequested ? "cancelled" : "blocked", streamStalled
                ? "Structural whitespace stopped generation. Inspect the partial native attempts and their reservations."
                : refused
                ? "Financial admission refused before provider dispatch; retained reservations remain unchanged."
                : "No verified completion; inspect the retained HTTP attempts.", call.Id);
            throw;
        }
        finally
        {
            if (activeMeasurement is not null)
            {
                activeMeasurement.DurationMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                activeMeasurement.DurationBasis = "host_invocation_including_receipt_recovery";
            }
        }
        if (activeMeasurement is not null)
        {
            activeMeasurement.Result = response.CompletionStatus ?? "complete";
            activeMeasurement.IssuedOutputTokens = call.Request.MaxTokens;
            activeMeasurement.InputTokens = Tokens(response.Usage, "input_tokens", "prompt_tokens");
            activeMeasurement.OutputTokens = Tokens(response.Usage, "output_tokens", "completion_tokens");
            activeMeasurement.ReasoningTokens = Tokens(response.Usage, "reasoning_tokens") ??
                Tokens((response.Usage as JsonObject)?["output_tokens_details"], "reasoning_tokens") ??
                Tokens((response.Usage as JsonObject)?["completion_tokens_details"], "reasoning_tokens");
            var admitted = state.RequestMeasurements!.Where(measurement => measurement.Admission == "admitted").ToArray();
            activeMeasurement.CumulativeInputTokens = CumulativeTokens(admitted.Select(measurement => measurement.InputTokens));
            activeMeasurement.CumulativeOutputTokens = CumulativeTokens(admitted.Select(measurement => measurement.OutputTokens));
        }
        PlanningInspection.Record(state, purpose, "received", "Provider response retained; response validation is pending.", call.Id);
        correction?.Received();
        state.PendingCall = null;
        // Estimates remain advisory. Contradictory measured provider usage is a
        // physical/request-contract failure; the receipt and charge stay retained.
        if (state.Request.Options["model_capacity"] is JsonObject capacity)
        {
            var input = activeMeasurement?.InputTokens;
            var output = activeMeasurement?.OutputTokens;
            var maximumOutput = Math.Min(capacity["maxOutputTokens"]!.GetValue<int>(), call.Request.MaxTokens!.Value);
            if (input > capacity["maxInputTokens"]!.GetValue<int>() || output > maximumOutput ||
                input + output > capacity["contextWindowTokens"]!.GetValue<int>())
            {
                if (activeMeasurement is not null) activeMeasurement.Result = "physical_limit_exceeded";
                throw new WorkflowRuntimeException("MODEL_PHYSICAL_LIMIT", "Measured provider usage contradicts the captured model/deployment capacity or issued output allocation. No result was accepted; the exact receipt and charge remain retained.",
                    details: new JsonObject { ["input_tokens"] = input, ["output_tokens"] = output, ["origin"] = capacity["origin"]?.DeepClone(), ["replay_allowed"] = false });
            }
        }
        if (response.CompletionStatus == "output_limit" && TrailingStructuralWhitespace(response.Text) is > 0 and var stalled)
        {
            if (activeMeasurement is not null) activeMeasurement.Result = "output_stalled";
            throw new WorkflowRuntimeException(ErrorCodes.ModelOutputStalled,
                $"The incomplete structured response ended with {stalled} whitespace characters outside a JSON string. Inspect the issued decision and its schema before another request.",
                details: new JsonObject { ["location"] = "/phases/" + purpose, ["trailing_whitespace"] = stalled,
                    ["limit"] = call.Request.MaxTokens, ["request_id"] = call.Id, ["replay_allowed"] = false });
        }
        if (response.CompletionStatus == "output_limit") throw new WorkflowRuntimeException(ErrorCodes.ModelOutputLimit,
            $"The provider returned incomplete output: allocation {call.Request.MaxTokens}, reported output {activeMeasurement?.OutputTokens?.ToString() ?? "unknown"}, " +
            $"reasoning {activeMeasurement?.ReasoningTokens?.ToString() ?? "unknown"}. No fragment was accepted; this response cannot authorize replay or allocation escalation.",
            details: new JsonObject { ["location"] = "/phases/" + purpose, ["limit_kind"] = "provider_output_allocation",
                ["limit"] = call.Request.MaxTokens, ["output_tokens"] = activeMeasurement?.OutputTokens,
                ["reasoning_tokens"] = activeMeasurement?.ReasoningTokens, ["completion_status"] = response.CompletionStatus,
                ["request_id"] = call.Id, ["replay_allowed"] = false });
        if (response.CompletionStatus is "refused" or "failed" or "incomplete")
            throw new WorkflowRuntimeException(ErrorCodes.ModelCompletionRejected,
                "The provider's terminal outcome does not authorize accepting its content. The receipt and accounting remain retained; no fragment or business operation was accepted.",
                details: new JsonObject { ["completion_status"] = response.CompletionStatus, ["request_id"] = call.Id, ["replay_allowed"] = false });
        JsonNode json;
        try { json = response.Json?.DeepClone() ?? JsonNode.Parse(response.Text) ?? throw new JsonException("The model returned an empty response."); }
        catch (JsonException)
        {
            if (activeMeasurement is not null) activeMeasurement.Result = "invalid_json";
            throw;
        }
        if (state.Construction is { } construction)
        {
            if (call.Request.MaxTokens is { } maximum)
            {
                long? reported = null;
                if (response.Usage is JsonObject usage)
                    foreach (var name in new[] { "output_tokens", "completion_tokens" })
                        if (usage[name] is JsonValue value && long.TryParse(value.ToString(), System.Globalization.NumberStyles.None,
                            System.Globalization.CultureInfo.InvariantCulture, out var count)) reported = Math.Max(reported ?? 0, count);
                var measured = reported ?? (System.Text.Encoding.UTF8.GetByteCount(json.ToJsonString()) + 2L) / 3L;
                if (measured > maximum && (PlanningTokenThresholds.OptimizationAdvisory(state.Request) ||
                    reported is null && PlanningTokenThresholds.Advisory(state.Request)))
                    PlanningTokenThresholds.Warn(purpose, reported.HasValue ? "reported_response_tokens" : "estimated_response_tokens", measured, maximum);
                if (measured > maximum && !PlanningTokenThresholds.OptimizationAdvisory(state.Request) && (reported.HasValue || !PlanningTokenThresholds.Advisory(state.Request)))
                {
                    if (activeMeasurement is not null) activeMeasurement.Result = "output_allowance_exceeded";
                    throw new WorkflowRuntimeException(ErrorCodes.ModelOutputLimit, "The completed construction response exceeded its issued output allowance; no fragment was accepted.", details: new JsonObject
                    { ["location"] = "/phases/" + purpose, ["limit"] = maximum, ["current"] = measured,
                        ["measurement"] = reported.HasValue ? "reported_output_tokens" : "conservative_serialized_response_tokens", ["unit"] = "tokens", ["stage"] = purpose });
                }
            }
        }
        received?.Invoke(call, json.DeepClone());
        VerifyDecisionBasis();
        if (state.Revision != dispatchRevision)
            throw new PlanningConflictException("The session revision changed during model dispatch. The received decision cannot update this revision.");
        // The issued schema, not today's counters/policy, governs recovered responses.
        var findings = ValidateResponseFindings(json, call.Request.StructuredOutputSchema!);
        if (findings.Count != 0)
        {
            if (activeMeasurement is not null) activeMeasurement.Result = "invalid_response";
            PlanningInspection.Record(state, purpose, "correction", "Response rejected by the exact issued schema.", call.Id);
            PlanningProgress.AssessAttempt(state, purpose == "replan" ? PlanningConstruction.DraftPurpose : purpose,
                json, call.Id, prefix: "invalid:", issuedSchema: CanonicalEvidenceRequest(call).StructuredOutputSchema,
                strategyResponse: InvalidResponseStrategy(json, call.EvidenceAddresses, call.Request.StructuredOutputSchema!), exactIssuedSchema: call.Request.StructuredOutputSchema);
            string Feedback(PlanningInstanceFinding finding)
            {
                if (!PlanningSessionCreation.CompactWire(state) || finding.InstancePointer is not { Length: > 1 } pointer ||
                    !pointer.StartsWith('/'))
                    return finding.Message;
                JsonNode? value;
                try { value = PlanningSchemaReferences.Read(json, pointer); }
                catch (InvalidOperationException) { return finding.Message; }
                return value is JsonValue scalar && scalar.ToJsonString() is { Length: <= 64 } text
                    ? $"{finding.Message} Rejected value at {pointer}: {text}." : finding.Message;
            }
            throw new PlanningResponseException(findings.Select(f => new PlanningDiagnostic("PLANNING_RESPONSE_INVALID",
                f.InstancePointer, Feedback(f), ValidationStage: purpose)).ToList())
            {
                ReceivedReport = purpose is PlanningConstruction.LocalPurpose or PlanningConstruction.GlobalPurpose &&
                    HybridWorkflowPlanner.ConstructionReviewIssued(call.Request.StructuredOutputSchema) ? json.DeepClone() : null
            };
        }
        state.RejectedProposalHash = null;
        PlanningInspection.Record(state, purpose, "succeeded", "Response satisfies the issued schema; semantic validation and business review remain separate.", call.Id);
        var decoded = PlanningEvidenceSelectionWire.CanonicalResponse(json, call.Request.StructuredOutputSchema!);
        var normalized = NormalizeEvidenceResponse(PlanningActionWire.CanonicalResponse(decoded, call.Request.StructuredOutputSchema!), call.EvidenceAddresses);
        return normalized;

        void VerifyDecisionBasis()
        {
            if (call.DecisionBasis is not { } issuedBasis) return;
            var version = issuedBasis.StartsWith("v3:", StringComparison.Ordinal) ? 3 : issuedBasis.StartsWith("v2:", StringComparison.Ordinal) ? 2 : 1;
            if (issuedBasis != PlanningCompactConstruction.DecisionBasis(state, version))
                throw new PlanningConflictException("The issued decision belongs to different accepted work, scope, obligations or permissions.");
        }
    }

    private static PlanningRequestMeasurement? ReissueSource(PlanningSession state) =>
        state.RequestMeasurements?.LastOrDefault(row => row.Admission == "admitted") is { Result: PlanningRequestMeasurement.InterruptedReissue } previous
            ? previous : null;

    private static long? Tokens(JsonNode? usage, params string[] names)
    {
        if (usage is not JsonObject fields) return null;
        foreach (var name in names)
            if (long.TryParse(fields[name]?.ToString(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var count) && count >= 0) return count;
        return null;
    }

    private static long? CumulativeTokens(IEnumerable<long?> values)
    {
        long total = 0;
        foreach (var value in values)
        {
            if (value is null || value.Value < 0 || value.Value > long.MaxValue - total) return null;
            total += value.Value;
        }
        return total;
    }

}

// A known response and its classification are persisted by the same coordinator
// checkpoint. An interruption before it reuses the issued mode and saved receipt;
// it never refunds a historical charge or treats an uncertain dispatch as evidence.
internal sealed class PlanningCorrectionAttempt : IDisposable
{
    private readonly PlanningSession _state;
    private int _mode;
    private bool _received;
    private bool _evidence;
    private bool _disposed;
    internal bool Enabled { get; }
    internal int? IssuedMode => Enabled ? _mode : null;

    internal PlanningCorrectionAttempt(PlanningSession state, bool correcting, bool draft = false)
    {
        _state = state;
        Enabled = state.PendingCall is { } pending ? pending.CorrectionAccounting is not null
            : true;
        _mode = state.PendingCall?.CorrectionAccounting ?? (correcting ? draft ? 3 : 1 : 0);
        if (Enabled && _mode is not (0 or 1 or 3))
            throw new PlanningConflictException("The issued correction accounting mode is unsupported.");
    }

    internal void Reserve() => Reserve(_mode);

    private void Reserve(int mode)
    {
        if (!Enabled || mode == 0) return;
        if (!PlanningModelCalls.HasRepairCapacity(_state) || _state.Request.Options["automatic_correction"]?.ToString() == "false" ||
            mode == 3 && !PlanningModelCalls.HasDraftRepairCapacity(_state, _state.Construction!.Candidate?.Corrections ?? _state.Construction!.DraftCorrections))
            throw new WorkflowRuntimeException("CONSTRUCTION_CORRECTION_ALLOWANCE", "The captured allowance cannot reserve this correction attempt.");
    }

    internal void Received() => _received = true;
    internal void EvidenceAccepted() => _evidence = true;
    internal void Reselect()
    {
        if (!Enabled) return;
        Reserve(3);
        _mode = 3;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!Enabled || !_received || _evidence || _mode == 0) return;
        _state.ReplanAttempts++;
        _ = PlanningOptimizationThresholds.Exceeded(_state, "correction", "session_corrections", _state.ReplanAttempts, _state.Request.MaxReplanAttempts);
        if (_mode == 3)
        {
            if (_state.Construction!.Candidate is { } candidate) candidate.Corrections++;
            else _state.Construction.DraftCorrections++;
            _ = PlanningOptimizationThresholds.Exceeded(_state, "correction", "draft_corrections",
                _state.Construction.Candidate?.Corrections ?? _state.Construction.DraftCorrections, _state.Construction.Limits.MaxCorrectionsPerDraft);
        }
    }
}
internal sealed class PlanningResponseException(List<PlanningDiagnostic> diagnostics) : Exception("The model response violated its typed contract.")
{
    internal List<PlanningDiagnostic> Diagnostics { get; } = diagnostics;
    // Available only after a complete, output-bounded parsed review response was
    // received. It never represents transport uncertainty or authorizes a retry.
    internal JsonNode? ReceivedReport { get; init; }
}
