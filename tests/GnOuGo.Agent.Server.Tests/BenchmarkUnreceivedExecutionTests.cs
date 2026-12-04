using System.Text.Json;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Planning;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Agent.Server.Tests;

public sealed class BenchmarkUnreceivedExecutionTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("running")]
    [InlineData("cleanup_started")]
    [InlineData("another_external")]
    [InlineData("waiting_dialog")]
    [InlineData("sibling_composite")]
    [InlineData("observed_completion")]
    [InlineData("tool_invocation")]
    [InlineData("different_prompt")]
    [InlineData("unverified_earlier_effect")]
    [InlineData("later_effect")]
    public void RequiresOneForegroundDecisionAndItsPendingCompositeAncestors(string? change)
    {
        const string ancestor = "workflow/main/step/review";
        const string prompt = "Interpret this observed slide finding.";
        var start = DateTimeOffset.UnixEpoch.AddDays(1);
        var run = new WorkflowRun
        {
            Status = change == "running" ? WorkflowRunStatus.Running : WorkflowRunStatus.NeedsReconciliation,
            FinalizationStarted = change == "cleanup_started",
            ModelUsage = new() { UncertainCalls = 1 }
        };
        var pending = new WorkflowInvocation
        {
            Id = ancestor + "/iteration/4/step/decision", StepType = change == "tool_invocation" ? "mcp.call" : "llm.call",
            Recovery = StepRecovery.External, Status = "needs_reconciliation", DispatchedAt = start,
            ResolvedInput = new JsonObject { ["prompt"] = prompt }, ExternalCompletionObserved = change == "observed_completion"
        };
        run.Invocations[pending.Id] = pending;
        run.Invocations[ancestor] = new() { Id = ancestor, Status = "dispatched", Recovery = StepRecovery.Composite };
        var earlier = new WorkflowInvocation
        {
            Id = "workflow/main/step/save", StepType = "mcp.call", Status = "completed", Recovery = StepRecovery.External,
            ExternalCompletionObserved = change != "unverified_earlier_effect", CompletedAt = start.AddSeconds(change == "later_effect" ? 1 : -1)
        };
        run.Invocations[earlier.Id] = earlier;
        if (change is "another_external" or "waiting_dialog" or "sibling_composite")
            run.Invocations["other"] = new() { Id = "other", Status = "dispatched", Recovery = change switch
                { "another_external" => StepRecovery.External, "waiting_dialog" => StepRecovery.HumanInput, _ => StepRecovery.Composite } };
        if (change is null) Assert.Same(pending, BenchmarkCampaign.OnlyUnreceivedDecision(run, prompt));
        else Assert.Throws<InvalidOperationException>(() => BenchmarkCampaign.OnlyUnreceivedDecision(run, change == "different_prompt" ? "Other decision" : prompt));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("smaller_http_hold")]
    [InlineData("other_attempt")]
    [InlineData("extra_uncertain")]
    [InlineData("wrong_currency")]
    [InlineData("token_mismatch")]
    [InlineData("unknown_rate")]
    public void PhysicalHoldMustCoverTheExactUnverifiedServerReservation(string? change)
    {
        const string physical = "issued-decision:8a54056565e2488a8bc725e74ed0ef32";
        const decimal usd = 0.26048m, rate = 0.9211495946941783345615327929m;
        var held = usd * rate;
        var entries = new Dictionary<string, LLMJournaledAttempt> { [physical] = new(96000, 4096, usd, usd) };
        if (change == "extra_uncertain") entries["other"] = entries[physical];
        var budget = new LLMUsageBudgetSnapshot { UncertainCalls = 1, EstimatedCostCurrency = change == "wrong_currency" ? "EUR" : "USD", JournaledAttempts = entries };
        var record = new JsonObject
        {
            ["input_ceiling"] = change == "token_mismatch" ? 4096 : 96000, ["output_ceiling"] = 4096,
            ["cost_ceiling_eur"] = change == "smaller_http_hold" ? held - 0.001m : held,
            ["exchange_quote"] = new JsonObject { ["source_currency"] = "USD", ["target_currency"] = "EUR", ["rate"] = rate,
                ["source"] = "ecb_reference_rates", ["as_of_utc"] = DateTimeOffset.UnixEpoch }
        };
        if (change == "unknown_rate") record["exchange_quote"]!.AsObject().Remove("rate");
        if (change is null) Assert.Equal(held, BenchmarkCampaign.CoveredExecutionHold(budget, physical, record));
        else Assert.Throws<InvalidOperationException>(() => BenchmarkCampaign.CoveredExecutionHold(budget, change == "other_attempt" ? "other" : physical, record));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("provider_tool")]
    [InlineData("tool_message")]
    [InlineData("late_header")]
    [InlineData("receipt_identity")]
    [InlineData("different_request")]
    [InlineData("retries_uncertain")]
    [InlineData("wrong_schema")]
    [InlineData("wrong_origin")]
    [InlineData("different_route")]
    [InlineData("partial_body")]
    public void WireMustBeTheSameForegroundDecisionWithNoRecoverableResponse(string? change)
    {
        const string id = "issued-decision", physical = id + ":8a54056565e2488a8bc725e74ed0ef32";
        var started = DateTimeOffset.UnixEpoch.AddDays(1);
        var schema = new JsonObject { ["type"] = "object" };
        var logical = new LLMRequest { ClientRequestId = id, Provider = "example", Model = "model", Prompt = "Inspect the observed shape.",
            StructuredOutputSchema = schema, StructuredOutputStrict = true, MaxTokens = 4096 };
        var request = JsonSerializer.SerializeToNode(logical, PlanningJsonContext.Default.LLMRequest)!.AsObject();
        var mode = new JsonObject { ["version"] = 2, ["mode"] = "runtime_confirmed_retry", ["allow_http_recovery"] = true,
            ["request_hash"] = Digest(request), ["effective_retry_policy"] = new JsonObject { ["MaxUncertainRetries"] = change == "retries_uncertain" ? 1 : 0 } };
        var message = new JsonObject { ["role"] = "user", ["content"] = logical.Prompt };
        if (change == "tool_message") message["tool_calls"] = new JsonArray();
        var body = new JsonObject { ["model"] = "model", ["max_completion_tokens"] = 4096, ["messages"] = new JsonArray(message),
            ["response_format"] = new JsonObject { ["type"] = "json_schema", ["json_schema"] = new JsonObject
                { ["strict"] = true, ["schema"] = change == "wrong_schema" ? new JsonObject() : schema.DeepClone() } } };
        if (change == "provider_tool") body["tools"] = new JsonArray();
        var attempt = new JsonObject { ["Id"] = physical, ["StartedAtUtc"] = started, ["CompletedAtUtc"] = started.AddMinutes(4),
            ["FailurePhase"] = "response_headers" };
        if (change == "receipt_identity") attempt["ProviderResponseId"] = "provider-receipt";
        if (change == "late_header") attempt["ObservedStatus"] = 200;
        if (change == "partial_body") attempt["PartialBody"] = "incomplete";
        var http = new JsonObject { ["input_ceiling"] = 96000, ["output_ceiling"] = 4096, ["effective_transport_policy"] = mode,
            ["effective_transport_policy_hash"] = Digest(mode), ["transport"] = new JsonObject { ["Attempts"] = new JsonArray(attempt),
                ["RequestMethod"] = "POST", ["RequestBody"] = body.ToJsonString(), ["Endpoint"] = change == "different_route" ? "https://route.example/v1/other/chat/completions" : "https://route.example/v1/chat/completions" } };
        var failure = new JsonObject { ["stage"] = "dispatch", ["kind"] = "Timeout", ["attempt_count"] = 1, ["failure_phase"] = "response_headers",
            ["physical_request_id"] = change == "different_request" ? "another-request" : physical };
        var configured = new JsonObject { ["endpoint"] = change == "wrong_origin" ? "https://other.example/v1" : "https://route.example/v1" };
        var pending = new WorkflowInvocation { DispatchedAt = started.AddSeconds(-1) };
        string Inspect() => BenchmarkCampaign.VerifyUnreceivedExecutionWire(request, logical, http, failure, configured, pending, started.AddMinutes(5));
        if (change is null) Assert.Equal(physical, Inspect());
        else Assert.Throws<InvalidOperationException>(Inspect);
        static string Digest(JsonObject value) => PlanningGraphCompiler.Fingerprint(value.ToJsonString());
    }

    [Fact]
    public async Task ReloadedClosureBlocksOnlyTheAbandonedExecutionAndItsOwner()
    {
        var ct = TestContext.Current.CancellationToken;
        const string session = "saved-planning-owner", run = "native-presentation", execution = "30f2b8bd4ccdc8f45250d0034a750cdc";
        const string request = session + "-execution:32:recorded";
        var records = new BenchmarkCampaignTests.Records();
        var campaign = new BenchmarkCampaign(records, "retention-test");
        var evidence = new JsonObject
        {
            ["version"] = 1, ["campaign"] = campaign.Id, ["tenant"] = "benchmark", ["run_collection"] = "planning-evaluation-runs",
            ["scenario"] = "deckcraft", ["native_calls"] = 65, ["run_key"] = run, ["session_id"] = session, ["request_id"] = request,
            ["retention_kind"] = BenchmarkCampaign.UnreceivedExecutionRetention, ["execution_run_id"] = execution, ["execution_revision"] = 1885L,
            ["execution_status"] = WorkflowRunStatus.NeedsReconciliation, ["finalization_completed"] = false, ["request_outcome"] = "no_response_headers",
            ["outcome_evidence"] = "unreceived_foreground_text_decision_with_covered_hold", ["server_reservation_eur"] = 0.24m,
            ["request_accounting"] = new JsonObject { ["unknown_attempts"] = 1L, ["reserved_cost_eur"] = 0.24m }
        };
        foreach (var key in new[] { "artifact_hash", "request_hash", "http_journal_hash", "failure_hash", "configuration_hash", "run_hash", "invocation_hash", "physical_attempt_hash" })
            evidence[key] = PlanningGraphCompiler.Fingerprint(key);
        var closure = new JsonObject { ["operator"] = "test-operator", ["authorization"] = "explicit fixture authorization" };
        closure["authorization_hash"] = PlanningGraphCompiler.Fingerprint(closure.ToJsonString());
        closure["evidence"] = evidence;
        closure["evidence_hash"] = PlanningGraphCompiler.Fingerprint(evidence.ToJsonString());
        closure["outcome"] = "inconclusive";
        closure["reason"] = "operator_retained_uncertain_planning";
        closure["reservation_retained"] = true;
        closure["request_replay_forbidden"] = true;
        closure["run_continuation_forbidden"] = true;
        await campaign.SaveAsync("planning-evaluation-closures", request, closure, ct);
        var reader = new BenchmarkCampaign(records, campaign.Id);
        foreach (var identity in new[] { run, session, session + "-execution", execution })
            await Assert.ThrowsAsync<InvalidOperationException>(() => reader.RequireRunNotRetainedAsync(identity, ct));
        await reader.RequireRunNotRetainedAsync("independent-successor", ct);

        evidence["server_reservation_eur"] = 0.25m;
        closure["evidence_hash"] = PlanningGraphCompiler.Fingerprint(evidence.ToJsonString());
        await campaign.SaveAsync("planning-evaluation-closures", request, closure, ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.RequireRunNotRetainedAsync("independent-successor", ct));
    }
}
