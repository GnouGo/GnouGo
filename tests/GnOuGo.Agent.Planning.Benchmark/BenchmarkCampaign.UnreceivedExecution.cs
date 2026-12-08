using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.AI.Core;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;

internal sealed partial class BenchmarkCampaign
{
    internal const string UnreceivedExecutionRetention = "unreceived-server-foreground-decision";

    private async Task<JsonObject> InspectUnreceivedExecutionAsync(JsonObject report, ServerRetentionScope scope, WorkflowRun run,
        string id, CancellationToken ct)
    {
        var (session, selected) = await ReadSavedExecutionEvidenceAsync(report, scope, run, ct);
        if (report["execution"]?["status"]?.ToString() != WorkflowRunStatus.NeedsReconciliation ||
            report["execution"]?["finalization_completed"]?.GetValue<bool>() != false || report["execution"]?["outputs"] is not null ||
            report["caller_response"]?["run"]?.ToString() != run.RunId || report["caller_response"]?["downloads"] is not JsonArray { Count: 0 })
            throw new InvalidOperationException("The finished caller must confirm the same unresolved execution and zero downloads.");
        var request = await LoadAsync("planning-evaluation-requests", id, ct) ?? throw new InvalidOperationException("The exact issued request is missing.");
        var http = await LoadAsync(BenchmarkHttpJournal.Collection, id, ct) ?? throw new InvalidOperationException("The original HTTP journal is missing.");
        var failure = await LoadAsync("planning-evaluation-failures", id, ct) ?? throw new InvalidOperationException("The matching terminal transport failure is missing.");
        if (await LoadAsync("planning-evaluation-receipts", id, ct) is not null)
            throw new InvalidOperationException("A received decision requires its existing recovery path.");

        var logical = request.Deserialize(PlanningJsonContext.Default.LLMRequest) ?? throw new InvalidOperationException("The issued request is invalid.");
        var prefix = scope.Session + "-execution:";
        var suffix = ":" + PlanningGraphCompiler.Fingerprint(logical.Prompt);
        if (!id.StartsWith(prefix, StringComparison.Ordinal) || !id.EndsWith(suffix, StringComparison.Ordinal) || id.Length <= prefix.Length + suffix.Length ||
            !int.TryParse(id.AsSpan(prefix.Length, id.Length - prefix.Length - suffix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
            number < 1 || logical.ClientRequestId != id || logical.Model != report["model"]?.ToString() || logical.Provider != report["provider"]?.ToString() ||
            logical.Tools is { Count: > 0 } || logical.UseBackgroundMode || logical.MaxTokens is not (> 0 and <= 32768) ||
            logical.StructuredOutputStrict != true || logical.StructuredOutputSchema is null)
            throw new InvalidOperationException("The decision must match the saved session, prompt, deployment and bounded structured request.");
        var pending = OnlyUnreceivedDecision(run, logical.Prompt);
        // A fresh run may start in its own workspace. The suspended run keeps its files and never executes cleanup through retention.
        if (report["scenario"]?.ToString() != "deckcraft" || report["oracle_version"]?.ToString() != DeckCraftQualification.Version ||
            report["workspace_relative"]?.ToString() != $"workflows/{Id}/{report["run"]}" || report["events"] is not JsonArray { Count: > 0 } events ||
            events.Any(e => e?["server"]?.ToString() != "DeckCraft" || e["error"]?.GetValue<bool>() != false ||
                e["started"]?.GetValue<DateTimeOffset>() is not { } started || started > pending.DispatchedAt) ||
            run.Invocations.Values.Any(i => i.Recovery == StepRecovery.External && i.StepType is not ("llm.call" or "mcp.call" or "agent.run") ||
                i.StepType == "mcp.call" && i.ResolvedInput?["server"]?.ToString() != "DeckCraft"))
            throw new InvalidOperationException("This recovery requires an isolated DeckCraft execution before publication with verified native actions.");
        var physicalId = VerifyUnreceivedExecutionWire(request, logical, http, failure, selected["configuration"]!.AsObject(), pending,
            report["finished_utc"]!.GetValue<DateTimeOffset>());
        var hold = CoveredExecutionHold(run.ModelUsage!, physicalId, http);
        var accounting = LiveCampaignEvidence.Summarize([http]);
        if (accounting["unknown_attempts"]?.GetValue<long>() != 1 || accounting["reserved_cost_eur"]?.GetValue<decimal>() != hold)
            throw new InvalidOperationException("The campaign must continue to charge the complete unknown reservation.");
        var evidence = new JsonObject
        {
            ["version"] = 1, ["campaign"] = Id, ["tenant"] = "benchmark", ["run_collection"] = "planning-evaluation-runs",
            ["scenario"] = "deckcraft", ["native_calls"] = events.Count, ["run_key"] = report["run"]!.DeepClone(), ["session_id"] = scope.Session, ["request_id"] = id, ["retention_kind"] = UnreceivedExecutionRetention,
            ["execution_run_id"] = run.RunId, ["execution_revision"] = run.Revision, ["artifact_hash"] = session.ApprovedHash,
            ["run_hash"] = Hash(report), ["configuration_hash"] = Hash(selected), ["request_hash"] = Hash(request), ["http_journal_hash"] = Hash(http),
            ["failure_hash"] = Hash(failure), ["invocation_hash"] = PlanningGraphCompiler.Fingerprint(pending.Id),
            ["physical_attempt_hash"] = PlanningGraphCompiler.Fingerprint(physicalId), ["completed_invocations"] = run.Invocations.Values.Count(i => i.Status == "completed"),
            ["execution_status"] = run.Status, ["finalization_completed"] = false, ["request_accounting"] = accounting,
            ["server_reservation_eur"] = run.ModelUsage!.JournaledAttempts![physicalId].ReservedEstimatedCost * http["exchange_quote"]!["rate"]!.GetValue<decimal>(),
            ["request_outcome"] = "no_response_headers", ["outcome_evidence"] = "unreceived_foreground_text_decision_with_covered_hold"
        };
        return new() { ["evidence"] = evidence, ["evidence_hash"] = Hash(evidence), ["outcome"] = "inconclusive",
            ["reservation_retained"] = true, ["request_replay_forbidden"] = true, ["run_continuation_forbidden"] = true };
    }

    internal static WorkflowInvocation OnlyUnreceivedDecision(WorkflowRun run, string prompt)
    {
        var incomplete = run.Invocations.Values.Where(i => i.Status != "completed").ToList();
        var unknown = incomplete.Where(i => i.Recovery == StepRecovery.External).ToList();
        if (run.Status != WorkflowRunStatus.NeedsReconciliation || run.Result?.Success == true || run.FinalizationStarted || run.FinalizationCompleted ||
            run.ModelUsage?.UncertainCalls != 1 || unknown is not [var pending] || pending.Status != "needs_reconciliation" ||
            pending.StepType != "llm.call" || pending.DispatchedAt is null || pending.CompletedAt is not null ||
            pending.ExternalCompletionObserved || pending.Observation is not null || pending.Output is not null ||
            pending.ResolvedInput?["prompt"]?.GetValue<string>() != prompt ||
            run.Invocations.Values.Any(i => i.Recovery == StepRecovery.External && i != pending &&
                (!i.ExternalCompletionObserved || i.CompletedAt is null || i.CompletedAt > pending.DispatchedAt)))
            throw new InvalidOperationException("A single unreceived model decision and verified completion of all earlier external actions are required.");
        // Nested workflow invocations use their full durable path. ParentInvocationId links agent dialogues.
        if (incomplete.Any(i => i != pending && (i.Recovery != StepRecovery.Composite || i.Status != "dispatched" ||
            !pending.Id.StartsWith(i.Id + "/", StringComparison.Ordinal))))
            throw new InvalidOperationException("Another unfinished invocation excludes permanent retention.");
        return pending;
    }

    internal static string VerifyUnreceivedExecutionWire(JsonObject request, LLMRequest logical, JsonObject http, JsonObject failure,
        JsonObject configuration, WorkflowInvocation pending, DateTimeOffset finished)
    {
        var policy = http["effective_transport_policy"] as JsonObject;
        var wire = http["transport"];
        if (!BenchmarkHttpJournal.IsRuntimePolicy(policy) || policy?["allow_http_recovery"]?.GetValue<bool>() != true ||
            policy["effective_retry_policy"]?["MaxUncertainRetries"]?.GetValue<int>() != 0 || policy["request_hash"]?.ToString() != Hash(request) ||
            http["effective_transport_policy_hash"]?.ToString() != Hash(policy) || http["usage"] is not null ||
            http["input_ceiling"]?.GetValue<int>() is not > 0 || http["output_ceiling"]?.GetValue<int>() != logical.MaxTokens ||
            wire?["RequestMethod"]?.ToString() != "POST" || wire["Attempts"] is not JsonArray { Count: 1 } attempts || attempts[0] is not JsonObject attempt ||
            attempt["Id"]?.GetValue<string>() is not { } physical || !physical.StartsWith(logical.ClientRequestId + ":", StringComparison.Ordinal) ||
            !Guid.TryParseExact(physical[(logical.ClientRequestId!.Length + 1)..], "N", out _) ||
            attempt["StartedAtUtc"]?.GetValue<DateTimeOffset>() is not { } start || start < pending.DispatchedAt ||
            attempt["CompletedAtUtc"]?.GetValue<DateTimeOffset>() is not { } end || end < start || end > finished ||
            attempt["FailurePhase"]?.ToString() != "response_headers" || attempt["Status"] is not null ||
            new[] { "ObservedStatus", "ProviderResponseId", "ProviderRequestIdHash", "Body", "AssembledBody", "PartialBody", "PartialBodyBase64" }.Any(k => attempt[k] is not null) ||
            attempt["ProtocolComplete"]?.GetValue<bool>() == true || attempt["UsageKnown"]?.GetValue<bool>() == true ||
            failure["stage"]?.ToString() != "dispatch" || failure["failure_phase"]?.ToString() != "response_headers" || failure["status_code"] is not null ||
            failure["physical_request_id"]?.ToString() != physical || failure["attempt_count"]?.GetValue<int>() != 1 ||
            failure["kind"]?.ToString() is not ("Transport" or "Timeout") || wire["RequestBody"]?.GetValue<string>() is not { } text)
            throw new InvalidOperationException("The original physical request, failure before headers and absence of a response must agree.");
        var body = JsonNode.Parse(text) as JsonObject;
        if (body is null || body.Any(p => p.Key is not ("model" or "max_completion_tokens" or "messages" or "response_format" or
                "reasoning_effort" or "temperature" or "stream" or "stream_options")) ||
            body["model"]?.ToString() != logical.Model || body["max_completion_tokens"]?.GetValue<int>() != logical.MaxTokens ||
            body["messages"] is not JsonArray { Count: 1 } messages || messages[0] is not JsonObject message ||
            message.Any(p => p.Key is not ("role" or "content")) || message["role"]?.ToString() != "user" ||
            messages[0]?["content"]?.GetValue<string>() != logical.Prompt || body["response_format"]?["type"]?.ToString() != "json_schema" ||
            body["response_format"]?["json_schema"]?["strict"]?.GetValue<bool>() != true ||
            !JsonNode.DeepEquals(body["response_format"]?["json_schema"]?["schema"], logical.StructuredOutputSchema) ||
            !Uri.TryCreate(wire["Endpoint"]?.ToString(), UriKind.Absolute, out var endpoint) ||
            !Uri.TryCreate(configuration["endpoint"]?.ToString(), UriKind.Absolute, out var configured) ||
            !string.IsNullOrEmpty(endpoint.UserInfo) || !string.IsNullOrEmpty(endpoint.Query) || !string.IsNullOrEmpty(endpoint.Fragment) ||
            endpoint.AbsoluteUri != new Uri(OpenAiEndpoints.ChatCompletions(configured.AbsoluteUri)).GetLeftPart(UriPartial.Path))
            throw new InvalidOperationException("The captured deployment and foreground, tool-free decision body must match the issued request.");
        return physical;
    }

    internal static decimal CoveredExecutionHold(LLMUsageBudgetSnapshot budget, string physicalId, JsonObject http)
    {
        var unverified = budget.JournaledAttempts?.Where(p => p.Value.VerifiedUsage is null).ToArray();
        if (budget.UncertainCalls != 1 || unverified is not [var entry] || entry.Key != physicalId || budget.EstimatedCostCurrency != "USD" ||
            entry.Value.ReservedEstimatedCost <= 0 || entry.Value.ReservedEstimatedCost != entry.Value.ReservedEstimatedCostUsd ||
            entry.Value.InputTokenCeiling != http["input_ceiling"]?.GetValue<int>() || entry.Value.OutputTokenCeiling != http["output_ceiling"]?.GetValue<int>() ||
            http["exchange_quote"] is not JsonObject quote || !ValidRetainedQuote(quote) || quote["source_currency"]?.ToString() != "USD" ||
            http["cost_ceiling_eur"]?.GetValue<decimal>() is not (> 0 and var held) ||
            checked(entry.Value.ReservedEstimatedCost * quote["rate"]!.GetValue<decimal>()) > held)
            throw new InvalidOperationException("The same physical HTTP hold must cover the entire Server reservation at the captured exchange rate.");
        return held;
    }

    private static bool ValidUnreceivedExecutionEvidence(JsonObject proof) =>
        proof["scenario"]?.ToString() == "deckcraft" && proof["native_calls"]?.GetValue<int>() > 0 &&
        proof["run_collection"]?.ToString() == "planning-evaluation-runs" && Guid.TryParseExact(proof["execution_run_id"]?.ToString(), "N", out _) &&
        proof["execution_revision"]?.GetValue<long>() > 0 && proof["execution_status"]?.ToString() == WorkflowRunStatus.NeedsReconciliation &&
        proof["finalization_completed"]?.GetValue<bool>() == false && proof["request_outcome"]?.ToString() == "no_response_headers" &&
        proof["outcome_evidence"]?.ToString() == "unreceived_foreground_text_decision_with_covered_hold" &&
        new[] { "artifact_hash", "request_hash", "http_journal_hash", "failure_hash", "configuration_hash", "run_hash", "invocation_hash", "physical_attempt_hash" }
            .All(k => IsSha256(proof[k]?.ToString())) && proof["request_accounting"]?["unknown_attempts"]?.GetValue<long>() == 1 &&
        proof["server_reservation_eur"]?.GetValue<decimal>() is > 0 and var server &&
        proof["request_accounting"]?["reserved_cost_eur"]?.GetValue<decimal>() >= server;
}
