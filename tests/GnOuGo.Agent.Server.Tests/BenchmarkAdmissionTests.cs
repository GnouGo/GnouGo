using System.Text.Json.Nodes;
using GnOuGo.AI.Core;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Persistence;
using GnOuGo.Flow.Planning;
using GnOuGo.Flow.Integrations;
using GnOuGo.KeyVault.Core.Services;
using GnOuGo.Planning.Examples;

namespace GnOuGo.Agent.Server.Tests;

public sealed partial class BenchmarkAdmissionTests
{
    [Theory]
    [InlineData("original", true)]
    [InlineData("submission", false)]
    [InlineData("receipt", false)]
    [InlineData("response", false)]
    [InlineData("event", false)]
    [InlineData("run", false)]
    [InlineData("child", false)]
    public void OnlyTheOriginalPreClickFormFailureMayBeRechecked(string variant, bool allowed)
    {
        var previous = JsonNode.Parse("""
            {"execution_started":"2026-12-04T10:15:31Z","saved_agent_id":"saved","execution_artifact_hash":"hash",
             "passed":false,"result":{"execution_status":"not_started"},"events":[]}
            """)!.AsObject();
        var stage = variant == "submission" ? "workflow submission" : "saved workflow form";
        if (variant == "event") previous["events"]!.AsArray().Add(new JsonObject());
        if (variant == "run") previous["execution_run_id"] = "run";
        if (variant == "child") previous["form_attempt"] = "claimed";
        if (variant == "response") previous["caller_response"] = new JsonObject();
        Assert.Equal(allowed, ServerLiveDiagnostics.IsBeforeFormSubmission(previous,
            $"Observer stopped during {stage} (assertion failed).", variant == "receipt"));
    }

    [Theory]
    [InlineData("original", true)]
    [InlineData("paid", false)]
    [InlineData("unobserved", false)]
    [InlineData("different_receipt", false)]
    [InlineData("published", false)]
    [InlineData("action", false)]
    [InlineData("download", false)]
    public void LocalDraftContinuationRequiresSettledToolReceiptsAndAnUnsentDecision(string variant, bool expected)
    {
        var run = new WorkflowRun { RunId = "original", Status = WorkflowRunStatus.Failed, FinalizationCompleted = true,
            Result = new() { Error = new() { Code = "AGENT_TASK_FAILED" } }, ModelUsage = new() { Calls = variant == "paid" ? 1 : 0 } };
        var events = new JsonArray();
        foreach (var method in new[] { "new_presentation", "save_presentation", "open_presentation" })
        {
            var args = new JsonObject { ["path"] = "run-owned" };
            var response = new JsonObject { ["observed"] = true };
            run.Invocations[method] = new() { Id = method, Status = "completed", StepType = "mcp.call", Recovery = StepRecovery.External,
                CompletedAt = DateTimeOffset.UtcNow, ExternalCompletionObserved = variant != "unobserved",
                ResolvedInput = new JsonObject { ["method"] = method, ["server"] = "DeckCraft", ["request"] = args.DeepClone() },
                Observation = new JsonObject { ["response"] = response.DeepClone() } };
            events.Add(new JsonObject { ["server"] = "DeckCraft", ["tool"] = method, ["error"] = false, ["arguments"] = args, ["result"] = response });
        }
        run.Invocations["review"] = new() { Id = "review", StepType = "agent.run", Status = "failed", Recovery = StepRecovery.External,
            CompletedAt = DateTimeOffset.UtcNow, ExternalCompletionObserved = true, Error = new() { Code = "AGENT_TASK_FAILED" },
            Observation = JsonNode.Parse("""{"message":"The model decision was interrupted.","evidence":[],"usage":{"model_calls":0,"actions":0}}""") };
        var prior = JsonNode.Parse("""
            {"scenario":"deckcraft","oracle_version":"deckcraft-eight-slides-v2","passed":false,
             "execution":{"status":"failed","finalization_completed":true},"caller_response":{"run":"original","downloads":[]},
             "oracle":{"staged_illustration_released":true},"vision_receipts":[]}
            """)!.AsObject();
        prior["events"] = events;
        if (variant == "action") run.Invocations["review"].Observation!["usage"]!["actions"] = 1L;
        if (variant == "different_receipt") events[1]!["result"] = new JsonObject();
        if (variant == "published") events[1]!["tool"] = "document_publish";
        if (variant == "download") prior["caller_response"]!["downloads"]!.AsArray().Add("received");
        Assert.Equal(expected, ServerLiveDiagnostics.IsSettledLocalDraft(run, prior));
    }

    [Fact]
    public async Task ElapsedBusinessTestTargetWarnsAndStillObservesCompletion()
    {
        var warning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completionObserved = false;
        await ServerBusinessExecution.ObserveExecutionAsync(async token =>
        {
            await warning.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
            token.ThrowIfCancellationRequested();
            completionObserved = true;
        }, TimeSpan.Zero, () => warning.SetResult(), TestContext.Current.CancellationToken);
        Assert.True(completionObserved);
    }

    [Fact]
    public async Task ExecutionObserverPropagatesAnActualToolTimeoutAndHostCancellation()
    {
        var timeout = new TimeoutException("The tool failed to return its receipt.");
        var actual = await Assert.ThrowsAsync<TimeoutException>(() => ServerBusinessExecution.ObserveExecutionAsync(
            _ => Task.FromException(timeout), TimeSpan.FromMinutes(1), () => Assert.Fail("Unexpected elapsed warning."), TestContext.Current.CancellationToken));
        Assert.Same(timeout, actual);
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ServerBusinessExecution.ObserveExecutionAsync(
            token => Task.FromCanceled(token), TimeSpan.FromMinutes(1), () => Assert.Fail("Unexpected elapsed warning."), stopped.Token));
    }

    [Theory]
    [InlineData("LLM_BUDGET_EXCEEDED", true)]
    [InlineData("LLM_BUDGET_UNVERIFIABLE", false)]
    [InlineData("MODEL_DISPATCH_UNVERIFIABLE", false)]
    public void AMeasuredBudgetOverrunWarnsWhileUnverifiableAccountingFails(string code, bool warning)
    {
        var diagnostic = new PlanningDiagnostic(code, "/", "Captured budget outcome")
        { BudgetFailure = new("planning_session", "captured_planning_request", "elapsed_ms", 1000, 1001, null, "not_started") };
        Assert.Equal(warning, ServerLiveDiagnostics.IsBudgetOverrun([diagnostic]));
        Assert.False(ServerLiveDiagnostics.IsBudgetOverrun([diagnostic, new("INVALID_CONTRACT", "/", "A required contract failed")]));
    }

    [Theory]
    [InlineData("output_limit", 4096, "construction_implementation", true)]
    [InlineData("output_limit", null, "construction_implementation", false)]
    [InlineData("output_limit", 512, "construction_implementation", false)]
    [InlineData("output_limit", 4096, "construction_draft", false)]
    [InlineData("physical_limit_exceeded", 4096, "construction_implementation", false)]
    public void ProviderCutoffWarnsOnlyForTheMeasuredIssuedAllocation(string result, int? tokens, string phase, bool warning)
    {
        var diagnostic = new PlanningDiagnostic("MODEL_OUTPUT_LIMIT", "/phases/construction_implementation", "Incomplete provider response.");
        var receipt = new PlanningRequestMeasurement { Phase = phase, Admission = "admitted", Result = result,
            IssuedOutputTokens = 4096, OutputTokens = tokens };
        Assert.Equal(warning, ServerLiveDiagnostics.IsBudgetOverrun([diagnostic], receipt));
        Assert.False(ServerLiveDiagnostics.IsBudgetOverrun([diagnostic, new("INVALID_CONTRACT", "/", "Invalid contract.")], receipt));
    }

    [Theory]
    [InlineData("LLM_BUDGET_EXCEEDED", null, true)]
    [InlineData("LLM_BUDGET_EXCEEDED", "CLEANUP_FAILED", false)]
    [InlineData("LLM_BUDGET_UNVERIFIABLE", null, false)]
    public void JournalKeepsExecutionBudgetWarningsDistinctFromCleanupAndAccountingErrors(string error, string? other, bool warning)
    {
        var journal = new WorkflowRun { Status = WorkflowRunStatus.Failed, FinalizationCompleted = true,
            Result = new RunResult { Success = false, Error = new() { Code = error } } };
        if (other is not null) journal.Invocations["cleanup"] = new() { Id = "cleanup", Error = new() { Code = other } };
        Assert.Equal(warning, ServerBusinessExecution.IsExecutionBudgetOverrun(journal));
    }

    [Theory]
    [InlineData("closed_read", true)]
    [InlineData("observed_read_failure", true)]
    [InlineData("different_failure_receipt", false)]
    [InlineData("different_read_arguments", false)]
    [InlineData("failed_cleanup", false)]
    [InlineData("larger_token_budget", true)]
    [InlineData("insufficient_token_budget", false)]
    [InlineData("without_token_amendment", false)]
    [InlineData("uncertain_inference", false)]
    [InlineData("other_budget", false)]
    [InlineData("unknown_journal", false)]
    [InlineData("unfinished_cleanup", false)]
    [InlineData("cancelled", false)]
    [InlineData("recorded_write", false)]
    [InlineData("missing_event", false)]
    [InlineData("foreign_server", false)]
    [InlineData("uncertain_read", false)]
    [InlineData("active_page", false)]
    public void AnotherSavedFormRequiresFinalizedReadOnlyEffects(string variant, bool expected)
    {
        var journal = new WorkflowRun { Status = variant == "unknown_journal" ? WorkflowRunStatus.NeedsReconciliation : WorkflowRunStatus.Failed,
            CancelRequested = variant == "cancelled", FinalizationCompleted = variant != "unfinished_cleanup", Result = new() { Success = false } };
        var events = new JsonArray();
        foreach (var method in new[] { "browser_get_content", "browser_close" })
        {
            journal.Invocations[method] = new() { Id = method, StepType = "mcp.call", Recovery = StepRecovery.External,
                Status = variant == "uncertain_read" ? "dispatching" : "completed", CompletedAt = DateTimeOffset.UtcNow,
                ResolvedInput = new JsonObject { ["server"] = "GnOuGo.Browser.Mcp", ["method"] = variant == "recorded_write" ? "document_write" : method } };
            events.Add(new JsonObject { ["server"] = variant == "foreign_server" ? "unrelated" : "GnOuGo.Browser.Mcp", ["tool"] = method,
                ["error"] = false, ["result"] = new JsonObject { ["success"] = true } });
        }
        events.Add(new JsonObject { ["server"] = "GnOuGo.Browser.Mcp", ["tool"] = "browser_get_content", ["arguments"] = new JsonObject(),
            ["error"] = true, ["result"] = new JsonObject { ["success"] = false, ["error_message"] = variant == "active_page" ? "different error" : "No active page" } });
        events.Add(events[1]!.DeepClone());
        if (variant is "observed_read_failure" or "different_failure_receipt" or "different_read_arguments" or "failed_cleanup")
        {
            var index = variant == "failed_cleanup" ? 1 : 0;
            var evt = events[index]!;
            var invocation = journal.Invocations[evt["tool"]!.ToString()];
            var result = new JsonObject { ["success"] = false, ["error_code"] = "INVALID_INPUT", ["error_message"] = "Missing selector" };
            evt["error"] = true;
            evt["result"] = result;
            evt["arguments"] = new JsonObject { ["url"] = "https://example.test/item" };
            invocation.ResolvedInput!["request"] = evt["arguments"]!.DeepClone();
            invocation.Status = "failed";
            invocation.Error = new() { Code = ErrorCodes.McpCallError, Details = new JsonObject { ["content"] = result.DeepClone() } };
            if (variant == "different_failure_receipt") result["error_message"] = "Different error";
            if (variant == "different_read_arguments") evt["arguments"]!["url"] = "https://example.test/elsewhere";
        }
        if (variant == "missing_event") events.RemoveAt(0);
        var previous = new JsonObject { ["execution"] = new JsonObject { ["status"] = "failed", ["finalization_completed"] = true }, ["events"] = events };
        long? amended = null;
        if (variant is "larger_token_budget" or "insufficient_token_budget" or "without_token_amendment" or "uncertain_inference" or "other_budget")
        {
            amended = variant switch { "without_token_amendment" => null, "insufficient_token_budget" => 1_400_000, _ => 2_500_000 };
            var error = new WorkflowError { Code = ErrorCodes.LlmBudgetExceeded, Details = new JsonObject {
                ["scope"] = "finite_llm_budget", ["origin"] = "application_execution_configuration", ["stage"] = "llm.call",
                ["limit_kind"] = variant == "other_budget" ? "estimated_cost" : "total_tokens", ["limit"] = 1_000_000,
                ["current"] = 2_241_561, ["calls"] = 0, ["dispatch_status"] = variant == "uncertain_inference" ? "unknown" : "not_started" } };
            journal.Result!.Error = error;
            journal.Invocations["model"] = new() { Id = "model", StepType = "llm.call", Status = "failed",
                CompletedAt = DateTimeOffset.UtcNow, Recovery = StepRecovery.External, Error = error };
        }
        Assert.Equal(expected, ServerBusinessExecution.FinalizedBrowserRead(journal, previous, amended));
    }

    [Theory]
    [InlineData("observed", true)]
    [InlineData("stale", false)]
    [InlineData("uncertain", false)]
    [InlineData("different_inputs", false)]
    [InlineData("different_response", false)]
    [InlineData("write", false)]
    [InlineData("foreign", false)]
    [InlineData("terminal", false)]
    [InlineData("missing_event", false)]
    public void CheckpointResumesTheSameRevisionWithSettledReadEffects(string variant, bool allowed)
    {
        var now = DateTimeOffset.UtcNow;
        var run = new WorkflowRun { RunId = "execution", Revision = 7, Status = WorkflowRunStatus.Running,
            FinalizationCompleted = variant == "terminal" };
        run.Invocations["read"] = new() { Id = "read", StepType = "mcp.call", Recovery = StepRecovery.External,
            ResolvedInput = new JsonObject { ["server"] = "GnOuGo.Browser.Mcp", ["method"] = variant == "write" ? "writeFile" : "browser_get_content",
                ["request"] = new JsonObject { ["url"] = "https://example.test/" } }, Status = "completed", CompletedAt = now, ExternalCompletionObserved = true,
            Output = new JsonObject { ["response"] = new JsonObject { ["success"] = variant != "different_response" } } };
        run.Invocations["model"] = new() { Id = "model", StepType = "llm.call", Recovery = StepRecovery.External,
            Status = "completed", CompletedAt = now, ExternalCompletionObserved = variant != "uncertain" };
        run.Invocations["composite"] = new() { Id = "composite", StepType = "workflow.call", Recovery = StepRecovery.Composite, Status = "dispatched" };
        var events = new JsonArray();
        if (variant != "missing_event")
            events.Add(new JsonObject { ["server"] = "GnOuGo.Browser.Mcp", ["tool"] = "browser_get_content", ["error"] = false,
                ["result"] = new JsonObject { ["success"] = true }, ["arguments"] = new JsonObject { ["url"] = variant == "different_inputs" ? "other" : "https://example.test/" } });
        var previous = new JsonObject { ["scenario"] = "amazon", ["execution_run_id"] = variant == "foreign" ? "other" : "execution", ["events"] = events };
        Assert.Equal(allowed, ServerBusinessExecution.CanResumeObservedExecution(run, previous, variant == "stale" ? 6 : 7));
    }

    [Fact]
    public async Task DiagnosticExecutionCannotExceedProviderCapacityOrReserveHttpAttempt()
    {
        using var fixture = new Fixture(); var provider = new Provider(fixture.Campaign);
        using var model = fixture.Model(new Rates(fixture.Time), provider);
        model.CaptureTokenPolicy(new PlanningRequest { Options = new JsonObject { [PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1" } });
        const string id = "physical-execution:one";
        var error = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => model.CallExecutionAsync(new()
            { ClientRequestId = id, Prompt = new string('x', 300000), MaxTokens = 8192 }, Ct));
        Assert.Equal("LLM_BUDGET_EXCEEDED", error.Code);
        Assert.Equal("not_started", error.Details!["dispatch_status"]!.ToString());
        Assert.Equal(0, provider.Calls);
        Assert.Null(await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, id, Ct));
        Assert.Equal(0L, (await BenchmarkHttpJournal.AccountingAsync(fixture.Campaign, ct: Ct))["calls"]!.GetValue<long>());
        Assert.False(await fixture.Campaign.HasUncertainRequestAsync(Ct));
    }

    [Fact]
    public async Task FreshDiagnosticProfileSurvivesDispatchAndRestartBeyondSessionTargets()
    {
        using var fixture = new Fixture();
        var profile = new PlanningConstructionPhasePolicy
        {
            Navigation = new() { TargetInputTokens = 3000, MaxInputTokens = 12000, Reasoning = "medium", OutputTokens = 32768 },
            Draft = new() { TargetInputTokens = 8000, MaxInputTokens = 22000, Reasoning = "medium", OutputTokens = 32768 },
            Review = new() { TargetInputTokens = 4000, MaxInputTokens = 20000, Reasoning = "medium", OutputTokens = 16384 }
        };
        var file = Path.Combine(fixture.Root, "fresh-phase-policy.json");
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(profile, PlanningJsonContext.Default.PlanningConstructionPhasePolicy));
        var planning = LiveWorkflowEvaluation.FreshPlanningRequest(
            ["--diagnostic-optimization-thresholds", "--max-model-calls", "1", "--max-elapsed-ms", "1",
             "--max-input-tokens", "32000", "--max-output-tokens", "32768", "--phase-policy", file],
            "diagnostic", "amazon", "Original", "fixture", "pinned");
        var provider = new Provider(fixture.Campaign);
        using var model = fixture.Model(new Rates(fixture.Time), provider);
        await model.CapturePlanningPolicyAsync(planning, Ct, activeMilliseconds: 2);
        var policy = (await fixture.Campaign.LoadAsync("planning-evaluation-session-policy", planning.SessionId, Ct))!;
        Assert.Equal("diagnostic-v1", policy[PlanningTokenThresholds.OptimizationOptionName]!.ToString());
        Assert.Null(policy[PlanningTokenThresholds.OptionName]);
        var request = PlanningConstructionPhasePolicies.Apply(new LLMRequest
        {
            ClientRequestId = "diagnostic:1", Prompt = "Exact original", RequiredReviewCalls = 3,
            StructuredOutputSchema = new JsonObject { ["title"] = "construction_draft" }
        }, planning, "construction_draft");
        await model.CallAsync(request, Ct);
        Assert.Equal(32768, request.MaxTokens);
        var journal = (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, request.ClientRequestId!, Ct))!;
        Assert.Equal("diagnostic-v1", journal["effective_transport_policy"]![PlanningTokenThresholds.OptimizationOptionName]!.ToString());
        Assert.Null(journal["effective_transport_policy"]![PlanningTokenThresholds.OptionName]);
        Assert.Equal(1, journal["session_attempt_limit"]!.GetValue<int>());
        Assert.Equal(3, journal["construction_review_attempt_headroom"]!.GetValue<int>());
        Assert.Equal(32768, journal["output_ceiling"]!.GetValue<int>());
        Assert.Equal(2, journal["optimization_threshold_warnings"]!.AsArray().Count);

        fixture.Time.Advance(TimeSpan.FromHours(6));
        using var restarted = fixture.Model(new Rates(fixture.Time), provider);
        await restarted.CapturePlanningPolicyAsync(planning, Ct, activeMilliseconds: TimeSpan.FromHours(6).TotalMilliseconds);
        await restarted.CallAsync(request, Ct);
        Assert.Equal(1, provider.Calls); // Saved exact response, not a replay of the provider request.
        Assert.True(JsonNode.DeepEquals(journal, await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, request.ClientRequestId!, Ct)));
        request.ClientRequestId = "diagnostic:2";
        await restarted.CallAsync(request, Ct);
        Assert.Equal(2, provider.Calls);
        var accounting = await BenchmarkHttpJournal.AccountingAsync(fixture.Campaign, ct: Ct);
        Assert.Equal(2L, accounting["calls"]!.GetValue<long>());
        Assert.Equal(0L, accounting["unknown_attempts"]!.GetValue<long>());
        Assert.Equal(.18m, accounting["known_cost_eur"]!.GetValue<decimal>());
        var audited = await BenchmarkHttpJournal.AccountingAsync(fixture.Campaign, ct: Ct, includeSessions: true);
        var owner = Assert.Single(audited["sessions"]!.AsArray())!;
        Assert.Equal(planning.SessionId, owner["sessionId"]!.GetValue<string>());
        Assert.Equal(20L, owner["knownInputTokens"]!.GetValue<long>());
        Assert.Equal(4L, owner["knownOutputTokens"]!.GetValue<long>());
        var summary = (await LiveCampaignEvidence.AccountingAsync(fixture.Campaign, planning.SessionId))["planning"]!;
        Assert.Equal(4, summary["warnings"]!.AsArray().Count);
        planning.Options.Remove(PlanningTokenThresholds.OptimizationOptionName);
        await Assert.ThrowsAsync<PlanningConflictException>(() => restarted.CapturePlanningPolicyAsync(planning, Ct));
        Assert.Equal(2, provider.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DiagnosticRuntimeTargetIsCapturedWithoutChangingExplicitResourceLimits(bool diagnostics)
    {
        var request = LiveWorkflowEvaluation.FreshPlanningRequest(diagnostics ? ["--diagnostic-optimization-thresholds"] :
            ["--advisory-token-thresholds"], "runtime-mode", "amazon", "Original", "fixture", "pinned");
        var budget = LiveWorkflowEvaluation.ModelBudget("execute", request)!;
        Assert.Equal(TimeSpan.FromMinutes(30), budget.Limits.MaxElapsed);
        Assert.Equal(diagnostics, budget.AdvisoryOptimizationThresholds);
        var restored = PlanningBenchmarkMeasurements.RestoreConfiguration(PlanningBenchmarkMeasurements.Configuration(request));
        Assert.Equal(diagnostics, LiveWorkflowEvaluation.ModelBudget("execute", restored)!.AdvisoryOptimizationThresholds);
        Assert.Equal(request.Options["construction_limits"]!.ToJsonString(), restored.Options["construction_limits"]!.ToJsonString());
        var expired = budget.RestoreSnapshot(budget.Limits, budget.Snapshot with { StartedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-31) });
        Assert.Equal(diagnostics, expired.AdvisoryOptimizationThresholds);
        await Assert.ThrowsAsync<WorkflowRuntimeException>(() => expired.EnsureAllowanceAsync(
            new() { ClientRequestId = "resource-bound", Prompt = "Exact invocation" }, null, 100, [20], "execution", Ct));
        Assert.Equal(0, expired.Snapshot.Calls);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static LLMOptions Options() => new() { DefaultProvider = "fixture", DefaultModel = "pinned",
        Models = { ["fixture"] = new() { Type = "openai" } } };

    [Fact]
    public void TrustedExecutionOutputThresholdIsAnObservableWarningAndStrictRequestsStillRejectIt()
    {
        var request = new LLMRequest { ClientRequestId = "execution-warning", Model = "pinned", Prompt = "Exact approved request", MaxTokens = 32769 };
        var budget = new LLMUsageBudgetScope(true, new() { MaxCalls = 1 });
        using (budget.ObserveTokenWarnings(request.ClientRequestId))
        {
            var dispatched = KeyVaultBenchmarkModel.CreateDispatchRequest(request, "fixture", "pinned", execution: true, advisoryTokens: true);
            Assert.Equal(32769, dispatched.MaxTokens);
            Assert.Equal(request.Prompt, dispatched.Prompt);
        }
        var warning = Assert.Single(budget.Snapshot.Warnings!);
        Assert.Equal(new PlanningThresholdWarning("declared_output_tokens", 32769, 32768, "host_budget_measurement", "execution")
            { RequestId = request.ClientRequestId }, warning);
        Assert.Equal(0, budget.Snapshot.Calls);
        Assert.Equal(32769, request.MaxTokens);
        Assert.Throws<WorkflowRuntimeException>(() => KeyVaultBenchmarkModel.CreateDispatchRequest(request, "fixture", "pinned", execution: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FreshRuntimeRecoversExactSuccessBeforeExpiredOrChangedDeploymentAdmission(bool interruptedAfterHttp)
    {
        using var fixture = new Fixture();
        var options = Options(); options.Models["fixture"].Url = "https://example.invalid/v1/chat/completions";
        options.ModelOverrides["openai/pinned"] = new()
        {
            Id = "pinned", ProviderType = "openai", MaxInputTokens = 128000, MaxOutputTokens = 65536, ContextWindowTokens = 200000,
            Capabilities = new() { SupportsStructuredOutput = true, SupportsReasoningEffort = true, SupportedReasoningEfforts = ["medium"] }
        };
        using var handler = new SuccessHandler(); using var http = new HttpClient(handler);
        var client = new RecoveringClient(new RoutingLLMClientAdapter(new RoutingLLMClient(http, options)))
            { InterruptAfterResponse = interruptedAfterHttp };
        var rates = new Rates(fixture.Time);
        var planning = LiveWorkflowEvaluation.FreshPlanningRequest([], "strict", "amazon", "Original", "fixture", "pinned");
        var request = PlanningConstructionPhasePolicies.Apply(new LLMRequest
        {
            ClientRequestId = "strict:1", Prompt = "Exact original", RequiredReviewCalls = 0, StructuredOutputStrict = true,
            StructuredOutputSchema = JsonNode.Parse("""{"title":"construction_local_judge","type":"object","properties":{"script":{"type":"string"}},"required":["script"],"additionalProperties":false}""")
        }, planning, "construction_local_judge");
        using (var model = new KeyVaultBenchmarkModel(fixture.Campaign, options, client, rates, new Price(), fixture.Time))
        {
            await model.CapturePlanningPolicyAsync(planning, Ct);
            if (interruptedAfterHttp) await Assert.ThrowsAsync<IOException>(() => Runtime(model).CallAsync(request, "construction_local_judge", Ct));
            else Assert.Equal("source.raw", (await Runtime(model).CallAsync(request, "construction_local_judge", Ct)).Json!["script"]!.ToString());
        }
        Assert.Equal(1, handler.Calls);
        var before = (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, request.ClientRequestId!, Ct))!;
        Assert.Equal(interruptedAfterHttp, before["usage"] is null);
        Assert.NotNull(before["transport"]!["Attempts"]![0]!["Body"]);
        fixture.Time.Advance(TimeSpan.FromHours(6)); client.Unavailable = true;
        var capabilityCalls = client.CapabilityCalls;
        using var restarted = new KeyVaultBenchmarkModel(fixture.Campaign, options, client, rates, new Price(), fixture.Time);
        await restarted.CapturePlanningPolicyAsync(planning, Ct, activeMilliseconds: TimeSpan.FromHours(6).TotalMilliseconds);
        // Collections uses this exact pre-coordinator reconciliation; no planner deadline is extended.
        await restarted.RecoverSavedResponseAsync(request, Ct);
        Assert.Equal("source.raw", (await Runtime(restarted).CallAsync(request, "construction_local_judge", Ct)).Json!["script"]!.ToString());
        Assert.Equal(capabilityCalls, client.CapabilityCalls); Assert.Equal(1, handler.Calls);
        var after = (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, request.ClientRequestId!, Ct))!;
        Assert.True(JsonNode.DeepEquals(before["transport"], after["transport"]));
        Assert.True(JsonNode.DeepEquals(before["effective_transport_policy"], after["effective_transport_policy"]));
        Assert.Equal(.09m, after["usage"]!["benchmark_cost_eur"]!.GetValue<decimal>());
        Assert.Equal(0L, (await BenchmarkHttpJournal.AccountingAsync(fixture.Campaign, ct: Ct))["unknown_attempts"]!.GetValue<long>());
        request.Prompt = "Changed under an existing identity";
        await Assert.ThrowsAsync<InvalidOperationException>(() => Runtime(restarted).CallAsync(request, "construction_local_judge", Ct));
        request.Prompt = "Exact original";
        request.ClientRequestId = "strict:2";
        await Assert.ThrowsAsync<WorkflowRuntimeException>(() => Runtime(restarted).CallAsync(request, "construction_local_judge", Ct));
        Assert.Equal(1, handler.Calls);
        client.Unavailable = false; request.ClientRequestId = "strict:3";
        await Assert.ThrowsAsync<InvalidOperationException>(() => Runtime(restarted).CallAsync(request, "construction_local_judge", Ct));
        Assert.Equal(1, handler.Calls);

        WorkflowPlanningRuntime Runtime(KeyVaultBenchmarkModel model) => new(new WorkflowEngine
        {
            LLMClient = new LiveWorkflowEvaluation.JournaledPlanningModel(model, new()),
            LLMUsageBudget = LiveWorkflowEvaluation.ModelBudget("plan", planning,
                new() { Request = planning, ActiveMilliseconds = TimeSpan.FromHours(6).TotalMilliseconds })
        }, (_, _) => Task.CompletedTask);
    }

    [Fact]
    public void FreshPhysicalOwnershipDoesNotChangeHistoricalOrRuntimeWrapping()
    {
        var request = LiveWorkflowEvaluation.FreshPlanningRequest([], "strict", "amazon", "Original", "fixture", "pinned");
        var elapsed = new PlanningSession { Request = request, ActiveMilliseconds = TimeSpan.FromHours(6).TotalMilliseconds };
        Assert.Null(LiveWorkflowEvaluation.ModelBudget("plan", request, elapsed));
        Assert.Equal(TimeSpan.FromMinutes(30), LiveWorkflowEvaluation.ModelBudget("execute", request, elapsed)!.Limits.MaxElapsed);
        request.Options.Remove(PlanningTransportPolicies.OptionName);
        Assert.Throws<InvalidOperationException>(() => LiveWorkflowEvaluation.ModelBudget("plan", request, elapsed));
        Assert.False(typeof(IModelAdmissionOwner).IsAssignableFrom(typeof(LiveWorkflowEvaluation.PlanningModel)));
        Assert.True(typeof(IModelAdmissionOwner).IsAssignableFrom(typeof(LiveWorkflowEvaluation.JournaledPlanningModel)));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(false, 3)]
    [InlineData(false, 4)]
    [InlineData(true, 1)]
    public async Task FreshCapturedTransportBindsActualReviewHeadroomAndStricterDisable(bool disabled, int reviews)
    {
        using var fixture = new Fixture();
        var provider = new Provider(fixture.Campaign);
        using var model = fixture.Model(new Rates(fixture.Time), provider);
        var planning = LiveWorkflowEvaluation.FreshPlanningRequest([], "strict", "amazon", "Original", "fixture", "pinned");
        planning.Options["llm_budget"]!["max_calls"] = 5;
        await model.CapturePlanningPolicyAsync(planning, Ct, activeMilliseconds: 120_000);
        var captured = await fixture.Campaign.LoadAsync("planning-evaluation-session-policy", planning.SessionId, Ct);
        Assert.Equal(11, captured!["planning_format"]!.GetValue<int>());
        Assert.Null(captured["construction_presentation_version"]);
        var request = PlanningConstructionPhasePolicies.Apply(new LLMRequest
        {
            ClientRequestId = "strict:1", Prompt = "Exact bounded request", RequiredReviewCalls = reviews,
            DisableTransportRetries = disabled, StructuredOutputSchema = new JsonObject { ["title"] = "construction_local_judge" }
        }, planning, "construction_local_judge");
        await model.CallAsync(request, Ct);
        Assert.Equal(disabled, provider.LastDisableTransportRetries);
        var journal = (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, "strict:1", Ct))!;
        Assert.Equal(2, journal["effective_transport_policy"]!["version"]!.GetValue<int>());
        Assert.Equal(5, journal["session_attempt_limit"]!.GetValue<int>());
        Assert.Equal(disabled ? 1 : 3, journal["effective_transport_policy"]!["effective_retry_policy"]!["MaxAttempts"]!.GetValue<int>());
        Assert.Equal(reviews, journal["construction_review_attempt_headroom"]?.GetValue<int>() ?? 0);
        Assert.Equal(reviews * (3L * 7_999 + 2_048), journal["effective_transport_policy"]!["review_token_headroom"]!.GetValue<long>());
        Assert.Equal(fixture.Time.GetUtcNow().AddHours(5).AddMinutes(-2), journal["effective_transport_policy"]!["deadline_utc"]!.GetValue<DateTimeOffset>());
        var before = journal.ToJsonString();
        using var restarted = fixture.Model(new Rates(fixture.Time), provider);
        await restarted.CapturePlanningPolicyAsync(planning, Ct, activeMilliseconds: 180_000);
        await restarted.CallAsync(request, Ct); // Exact receipt, no send or deadline rewrite.
        Assert.Equal(1, provider.Calls);
        Assert.Equal(before, (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, "strict:1", Ct))!.ToJsonString());
        request.ClientRequestId = "strict:2"; request.RequiredReviewCalls = null;
        await Assert.ThrowsAsync<PlanningConflictException>(() => restarted.CallAsync(request, Ct));
        Assert.Equal(1, provider.Calls);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(8)]
    public async Task ConstructionFinancialPreflightIncludesReviewsAndPreservesUnknownAccounting(int reviews)
    {
        using var fixture = new Fixture();
        var rates = new Rates(fixture.Time); var provider = new Provider(fixture.Campaign);
        using var model = fixture.Model(rates, provider);
        var measured = new LiveWorkflowEvaluation.PlanningModel(model, new());
        var runtime = new WorkflowPlanningRuntime(new WorkflowEngine { LLMClient = measured }, (_, _) => Task.CompletedTask);
        var request = new LLMRequest { ClientRequestId = "unissued:1", Prompt = "Exact original", RequiredReviewCalls = reviews };
        var original = System.Text.Json.JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest);
        var ceilings = Enumerable.Repeat(2048, reviews + 1).ToArray(); ceilings[0] = 8192;
        var emptyAccounting = await BenchmarkHttpJournal.AccountingAsync(fixture.Campaign, ct: Ct);
        var mutations = fixture.Records.MutationAttempts;
        await runtime.AdmitConstructionAsync(request, 32000, ceilings, Ct);
        Assert.Equal(mutations, fixture.Records.MutationAttempts);
        Assert.Equal(0, provider.Calls);
        Assert.Equal(original, System.Text.Json.JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
        Assert.True(JsonNode.DeepEquals(emptyAccounting, await BenchmarkHttpJournal.AccountingAsync(fixture.Campaign, ct: Ct)));

        var journal = new BenchmarkHttpJournal(fixture.Campaign, "retained:1", 100, 20, 49.8m);
        await journal.SaveAsync(new() { Attempts = [new() { Id = "uncertain" }] }, Ct);
        var before = await BenchmarkHttpJournal.AccountingAsync(fixture.Campaign, ct: Ct);
        var retained = (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, "retained:1", Ct))!.ToJsonString();
        mutations = fixture.Records.MutationAttempts;
        var error = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => runtime.AdmitConstructionAsync(
            request, 32000, ceilings, Ct));
        Assert.Equal(ErrorCodes.LlmBudgetExceeded, error.Code);
        Assert.Equal("not_started", error.Details!["dispatch_status"]!.ToString());
        Assert.Equal("construction_review_allowance", error.Details!["classification"]!.ToString());
        // A single draft would fit, but required review headroom cannot be omitted by the planner.
        await runtime.AdmitConstructionAsync(request, 32000, [8192], Ct);
        Assert.Equal(mutations, fixture.Records.MutationAttempts);
        Assert.Equal(original, System.Text.Json.JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
        Assert.Equal(retained, (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, "retained:1", Ct))!.ToJsonString());
        Assert.Equal(0, provider.Calls);
        Assert.True(JsonNode.DeepEquals(before, await BenchmarkHttpJournal.AccountingAsync(fixture.Campaign, ct: Ct)));
        Assert.Null(await fixture.Campaign.LoadAsync("planning-evaluation-exchange-rates", "USD-EUR", Ct));
        Assert.Empty(await fixture.Records.ListAsync("planning-evaluation-requests", "benchmark", BenchmarkCampaign.Author, Ct));
        Assert.Empty(await fixture.Records.ListAsync("planning-evaluation-receipts", "benchmark", BenchmarkCampaign.Author, Ct));
    }

    [Theory]
    [InlineData(32000, 0, 2048)]
    [InlineData(32000, 5, 0)]
    [InlineData(32000, 5, -1)]
    [InlineData(0, 5, 2048)]
    [InlineData(-1, 5, 2048)]
    public async Task ConstructionFinancialPreflightRejectsInvalidCeilingsWithoutMutation(int input, int calls, int output)
    {
        using var fixture = new Fixture();
        var rates = new Rates(fixture.Time); var provider = new Provider(fixture.Campaign);
        using var model = fixture.Model(rates, provider);
        var measured = new LiveWorkflowEvaluation.PlanningModel(model, new());
        var runtime = new WorkflowPlanningRuntime(new WorkflowEngine { LLMClient = measured }, (_, _) => Task.CompletedTask);
        var request = new LLMRequest { ClientRequestId = "unissued:1", Prompt = "Exact original" };
        var original = System.Text.Json.JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest);
        await Assert.ThrowsAsync<ArgumentException>(() => runtime.AdmitConstructionAsync(
            request, input, Enumerable.Repeat(output, calls).ToArray(), Ct));
        Assert.Equal(0, provider.Calls);
        Assert.Equal(0, rates.Calls);
        Assert.Equal(0, fixture.Records.MutationAttempts);
        Assert.Equal(original, System.Text.Json.JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
    }

    [Fact]
    public async Task ExplicitBenchmarkWorkspaceOwnsBothRecordsAndConfigurationPaths()
    {
        using var fixture = new Fixture();
        var expected = Path.Combine(fixture.Root, ".GnOuGo", "data", "gnougo-keyvault.db");
        var records = KeyVaultBenchmarkModel.WorkspaceRecords(fixture.Root);
        await records.UpsertAsync("public-fixture", "benchmark", "entry", "{}", BenchmarkCampaign.Author, Ct);
        Assert.True(File.Exists(expected));
        Assert.NotNull(await KeyVaultBenchmarkModel.WorkspaceRecords(fixture.Root).GetAsync("public-fixture", "benchmark", "entry", BenchmarkCampaign.Author, Ct));
        Assert.Equal(Path.Combine(fixture.Root, ".GnOuGo", "data", "gnougo-agent.db"),
            KeyVaultBenchmarkModel.WorkspaceDatabasePath(fixture.Root, "", ".GnOuGo/data/gnougo-agent.db"));
        var explicitConfig = Path.Combine(fixture.Root, "declared-agent.db");
        Assert.Equal(explicitConfig, KeyVaultBenchmarkModel.WorkspaceDatabasePath(fixture.Root, explicitConfig, "ignored"));
    }

    [Theory]
    [InlineData("missing-price")]
    [InlineData("missing-quote")]
    [InlineData("stale")]
    [InlineData("future")]
    [InlineData("invalid-rate")]
    [InlineData("wrong-currency")]
    [InlineData("network")]
    public async Task ReadinessStopsBeforeProviderOrExternalWork(string defect)
    {
        using var fixture = new Fixture();
        var rates = new Rates(fixture.Time) { Defect = defect };
        var provider = new Provider(fixture.Campaign);
        using var model = new KeyVaultBenchmarkModel(fixture.Campaign, Options(), provider, rates,
            new Price { Missing = defect == "missing-price" }, fixture.Time);
        var readiness = await model.ReadinessAsync(Ct);
        Assert.False(readiness["ready"]!.GetValue<bool>());
        Assert.Equal(ErrorCodes.LlmBudgetUnverifiable, readiness["accounting"]!["error"]!.ToString());
        Assert.Equal("not_started", readiness["accounting"]!["details"]!["dispatch_status"]!.ToString());
        // The real host exits before constructing the MCP transport, starting a proxy or executing any workflow.
        await Assert.ThrowsAsync<WorkflowRuntimeException>(() => LiveWorkflowEvaluation.RunAsync(
            ["--case", "amazon", "--run", "unused"], "execute", fixture.Campaign, model, fixture.Root));
        Assert.Equal(0, provider.Calls);
        Assert.Null(await fixture.Campaign.LoadAsync(SchemaPortabilityCampaign.Collection, "run:unused", Ct));
        Assert.Equal(0L, (await BenchmarkHttpJournal.AccountingAsync(fixture.Campaign, ct: Ct))["calls"]!.GetValue<long>());
    }

    [Fact]
    public async Task ReadinessReportsExactDeclaredReasoningSupportWithoutInferringOrChangingAdmission()
    {
        using var fixture = new Fixture();
        var options = Options();
        var provider = new Provider(fixture.Campaign);
        var rates = new Rates(fixture.Time);
        foreach (var capabilities in new ModelCapabilityMetadata?[]
        {
            null, new(), new() { SupportsReasoningEffort = false },
            new() { SupportsReasoningEffort = true },
            new() { SupportsReasoningEffort = true, SupportedReasoningEfforts = ["low", "medium"] }
        })
        {
            options.ModelOverrides.Clear();
            if (capabilities is not null)
                options.ModelOverrides["openai/pinned"] = new() { Capabilities = capabilities };
            using var model = new KeyVaultBenchmarkModel(fixture.Campaign, options, provider, rates, new Price(), fixture.Time);
            var configurationHash = model.ConfigurationFingerprint;
            var readiness = await model.ReadinessAsync(Ct);
            Assert.Equal(capabilities?.SupportsReasoningEffort, readiness["supports_reasoning_effort"]?.GetValue<bool>());
            if (capabilities?.SupportedReasoningEfforts is { } efforts)
                Assert.Equal(efforts, readiness["supported_reasoning_efforts"]!.AsArray().Select(v => v!.GetValue<string>()));
            else Assert.Null(readiness["supported_reasoning_efforts"]);
            Assert.Equal(configurationHash, model.ConfigurationFingerprint);
            Assert.Equal(configurationHash, readiness["configuration_hash"]!.GetValue<string>());
            Assert.True(readiness["ready"]!.GetValue<bool>());
            Assert.Equal(0, readiness["model_calls"]!.GetValue<int>());
        }
        Assert.Equal(0, provider.Calls);
        Assert.Empty(await fixture.Records.ListAsync("planning-evaluation-requests", "benchmark", BenchmarkCampaign.Author, Ct));
    }

    [Fact]
    public async Task AdmittedQuotesSurviveRestartButExpiredQuotesNeverAuthorizeNewRequests()
    {
        using var fixture = new Fixture();
        var rates = new Rates(fixture.Time);
        using (var model = fixture.Model(rates))
            await model.CallExecutionAsync(new() { ClientRequestId = "admitted-quote:1", Prompt = "Observed fixture result", MaxTokens = 64 }, Ct);
        var original = await fixture.Campaign.LoadAsync("planning-evaluation-exchange-rates", "USD-EUR", Ct);
        Assert.NotNull(original);
        Assert.Equal(1, rates.Calls);
        rates.Defect = "network";
        using (var restarted = fixture.Model(rates)) Assert.True((await restarted.ReadinessAsync(Ct))["ready"]!.GetValue<bool>());
        Assert.Equal(1, rates.Calls);
        fixture.Time.Advance(TimeSpan.FromDays(8));
        using (var restarted = fixture.Model(rates)) Assert.False((await restarted.ReadinessAsync(Ct))["ready"]!.GetValue<bool>());
        Assert.Equal(2, rates.Calls);
        Assert.True(JsonNode.DeepEquals(original, await fixture.Campaign.LoadAsync("planning-evaluation-exchange-rates", "USD-EUR", Ct)));
        using var other = new KeyVaultBenchmarkModel(new(fixture.Records, "other"), Options(), new Provider(fixture.Campaign), rates, new Price(), fixture.Time);
        Assert.False((await other.ReadinessAsync(Ct))["ready"]!.GetValue<bool>());
        Assert.Equal(3, rates.Calls);
    }

    [Theory]
    [InlineData(270_000, 270_000)]
    [InlineData(700_000, 270_000)]
    public async Task IndependentProbeDeadlineCapsOnlyItsFreshPhysicalAttempt(int limit, int expected)
    {
        using var fixture = new Fixture();
        var rates = new Rates(fixture.Time);
        var provider = new Provider(fixture.Campaign);
        var request = ServerLiveDiagnostics.IndependentProbe(null, "fixture", "pinned", "deadline", "nonce", "medium", 64);
        using (var model = fixture.Model(rates, provider))
            await model.CallExecutionAsync(request, Ct, limit);
        var original = await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, request.ClientRequestId!, Ct);
        var retry = original!["effective_transport_policy"]!["effective_retry_policy"]!;
        Assert.Equal(expected, retry["AttemptTimeoutMilliseconds"]!.GetValue<int>());
        Assert.Equal(1, retry["MaxAttempts"]!.GetValue<int>());
        Assert.Equal(0, retry["MaxUncertainRetries"]!.GetValue<int>());
        using var restarted = fixture.Model(rates, provider);
        await restarted.CallExecutionAsync(request, Ct, 1);
        Assert.True(JsonNode.DeepEquals(original, await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, request.ClientRequestId!, Ct)));
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task SettlementUsesAdmittedQuoteAndCommittedReceiptReplaysWithoutNetwork()
    {
        using var fixture = new Fixture(); var rates = new Rates(fixture.Time);
        var provider = new Provider(fixture.Campaign)
        {
            AfterDispatch = () => { fixture.Time.Advance(TimeSpan.FromDays(8)); rates.Defect = "network"; }
        };
        var request = new LLMRequest { ClientRequestId = "fresh:1", Prompt = "observed", MaxTokens = 8192 };
        using (var model = fixture.Model(rates, provider))
        {
            var response = await model.CallExecutionAsync(request, Ct);
            Assert.Equal(.09m, response.Usage!["benchmark_cost_eur"]!.GetValue<decimal>());
        }
        Assert.Equal(1, provider.Calls); Assert.Equal(1, rates.Calls);
        var record = await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, request.ClientRequestId, Ct);
        Assert.Equal(.9m, record!["exchange_quote"]!["rate"]!.GetValue<decimal>());
        Assert.Equal("fixture-authority", record["exchange_quote"]!["source"]!.ToString());
        using (var restarted = fixture.Model(rates, provider))
            Assert.Equal(.09m, (await restarted.CallExecutionAsync(request, Ct)).Usage!["benchmark_cost_eur"]!.GetValue<decimal>());
        Assert.Equal(1, provider.Calls); Assert.Equal(1, rates.Calls);
    }

    [Fact]
    public async Task TypedNonDispatchIsDurableAndCannotRedispatchOrChangeItsIdentity()
    {
        using var fixture = new Fixture(); var rates = new Rates(fixture.Time) { Defect = "missing-quote" };
        var provider = new Provider(fixture.Campaign);
        var request = new LLMRequest { ClientRequestId = "denied:1", Prompt = "original", MaxTokens = 8192 };
        using (var model = fixture.Model(rates, provider))
        {
            var error = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => model.CallExecutionAsync(request, Ct));
            Assert.Equal(ErrorCodes.LlmBudgetUnverifiable, error.Code);
            Assert.Equal("currency_quote_unavailable", error.Details!["reason"]!.ToString());
            Assert.Equal(0L, (await model.PartialUsageAsync(request.ClientRequestId, Ct))!["input_tokens"]!.GetValue<long>());
        }
        rates.Defect = null;
        using (var restarted = fixture.Model(rates, provider))
        {
            await Assert.ThrowsAsync<WorkflowRuntimeException>(() => restarted.CallExecutionAsync(request, Ct));
            request.Prompt = "changed";
            await Assert.ThrowsAsync<InvalidOperationException>(() => restarted.CallExecutionAsync(request, Ct));
        }
        Assert.Equal(0, provider.Calls); Assert.Equal(1, rates.Calls);
        Assert.False(await fixture.Campaign.HasUncertainRequestAsync(Ct));
        Assert.Null(await fixture.Campaign.LoadAsync("planning-evaluation-requests", request.ClientRequestId, Ct));
    }

    [Theory]
    [InlineData("mapping.dynamic")]
    [InlineData("llm.call")]
    public async Task VerifiedFailurePersistsAndCleansUpWithoutRetry(string stepType)
    {
        using var fixture = new Fixture(); var rates = new Rates(fixture.Time) { Defect = "missing-quote" };
        var provider = new Provider(fixture.Campaign);
        using var model = fixture.Model(rates, provider);
        var workflow = Workflow(stepType);
        var client = new IdentifiedClient(model);
        var result = await fixture.Engine(client).ExecuteAsync(workflow, new JsonObject(), Ct);
        Assert.True(result.Error?.Code == ErrorCodes.LlmBudgetUnverifiable, result.Error?.Code + ": " + result.Error?.Message);
        var saved = (await fixture.Store().ReadAsync("tenant", "run", Ct))!;
        Assert.True(saved.FinalizationCompleted);
        Assert.Equal("completed", Assert.Single(saved.Invocations.Values, i => i.IsFinalization && i.StepType == "set").Status);
        Assert.DoesNotContain(saved.Invocations.Values, i => i.Status == "needs_reconciliation");
        Assert.Equal(0, provider.Calls);
        var replay = await fixture.Engine(client).ResumeAsync("tenant", "run", saved.Revision, workflow, Ct);
        Assert.Equal(result.Error?.Code, replay.Error?.Code);
        Assert.Equal(0, provider.Calls); Assert.Equal(1, rates.Calls);
        Assert.Null(await fixture.Store().ReadAsync("other", "run", Ct));
    }

    [Theory]
    [InlineData("transport")]
    [InlineData("post-dispatch-budget")]
    [InlineData("failed-preflight-record")]
    [InlineData("failed-completion-record")]
    public async Task UnverifiedOrUndurableCompletionStillBlocksCleanupAndReplay(string defect)
    {
        using var fixture = new Fixture(); var rates = new Rates(fixture.Time);
        var provider = new Provider(fixture.Campaign);
        if (defect == "failed-preflight-record") { rates.Defect = "missing-quote"; fixture.Records.FailCollection = "planning-evaluation-failures"; }
        if (defect == "failed-completion-record") fixture.Records.FailCollection = "planning-evaluation-receipts";
        if (defect == "transport") provider.Failure = new IOException("Completion unavailable");
        if (defect == "post-dispatch-budget") provider.Failure = new WorkflowRuntimeException(ErrorCodes.LlmBudgetUnverifiable, "Settlement unavailable");
        using var model = fixture.Model(rates, provider);
        var workflow = Workflow("mapping.dynamic");
        var result = await fixture.Engine(model).ExecuteAsync(workflow, new JsonObject(), Ct);
        Assert.Equal("RUN_NEEDS_RECONCILIATION", result.Error?.Code);
        var saved = (await fixture.Store().ReadAsync("tenant", "run", Ct))!;
        Assert.DoesNotContain(saved.Invocations.Values, i => i.IsFinalization && i.Status == "completed");
        var calls = provider.Calls;
        await fixture.Engine(model).ResumeAsync("tenant", "run", saved.Revision, workflow, Ct);
        Assert.Equal(calls, provider.Calls);
    }

    [Fact]
    public async Task HistoricalUnknownAdmissionIsNotReclassifiedOrRepriced()
    {
        using var fixture = new Fixture(); const string id = "historical:1";
        var request = new LLMRequest { ClientRequestId = id, MaxTokens = 8192 };
        var journal = new BenchmarkHttpJournal(fixture.Campaign, id, 100, 20, 1m);
        await journal.SaveAsync(new() { Attempts = [new() { Id = "unknown" }] }, Ct);
        await fixture.Campaign.SaveAsync("planning-evaluation-requests", id,
            System.Text.Json.JsonSerializer.SerializeToNode(request, GnOuGo.Flow.Core.Planning.PlanningJsonContext.Default.LLMRequest)!.AsObject(), Ct);
        var original = await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, id, Ct);
        var rates = new Rates(fixture.Time) { Defect = "network" };
        using var model = fixture.Model(rates);
        await Assert.ThrowsAsync<InvalidOperationException>(() => model.CallExecutionAsync(request, Ct));
        Assert.Equal(0, rates.Calls);
        Assert.True(JsonNode.DeepEquals(original, await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, id, Ct)));
        Assert.Equal(1m, (await BenchmarkHttpJournal.AccountingAsync(fixture.Campaign, ct: Ct))["reserved_cost_eur"]!.GetValue<decimal>());
        Assert.Null((await fixture.Campaign.LoadAsync("planning-evaluation-failures", id, Ct))?["dispatch_status"]);
    }

    [Fact]
    public async Task FailedFlowReceiptPublicationRemainsUncertainAfterRestart()
    {
        using var fixture = new Fixture(); var rates = new Rates(fixture.Time) { Defect = "missing-quote" };
        var provider = new Provider(fixture.Campaign);
        fixture.RunRecords.FailContent = "LLM_BUDGET_UNVERIFIABLE";
        using var model = fixture.Model(rates, provider);
        var workflow = Workflow("mapping.dynamic"); RunResult? result = null;
        var failure = await Record.ExceptionAsync(async () => result = await fixture.Engine(model).ExecuteAsync(workflow, new JsonObject(), Ct));
        Assert.True(failure is not null || result?.Success == false);
        fixture.RunRecords.FailContent = null;
        var saved = (await fixture.Store().ReadAsync("tenant", "run", Ct))!;
        Assert.DoesNotContain(saved.Invocations.Values, i => i.IsFinalization && i.Status == "completed");
        Assert.Contains(saved.Invocations.Values, i => i.Recovery == StepRecovery.External && i.DispatchedAt is not null && i.CompletedAt is null);
        var resumed = await fixture.Engine(model).ResumeAsync("tenant", "run", saved.Revision, workflow, Ct);
        Assert.Equal("RUN_NEEDS_RECONCILIATION", resumed.Error?.Code);
        Assert.Equal(0, provider.Calls); Assert.Equal(1, rates.Calls);
    }

    [Fact]
    public async Task CancellationDuringQuoteResolutionIsNotDisguisedAsAccountingRefusal()
    {
        using var fixture = new Fixture(); using var cancel = new CancellationTokenSource();
        var rates = new Rates(fixture.Time) { Cancel = cancel }; var provider = new Provider(fixture.Campaign);
        using var model = fixture.Model(rates, provider);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => model.CallExecutionAsync(new() { ClientRequestId = "cancelled:1", MaxTokens = 8192 }, cancel.Token));
        Assert.Equal(0, provider.Calls);
        Assert.Null((await fixture.Campaign.LoadAsync("planning-evaluation-failures", "cancelled:1", Ct))?["dispatch_status"]);
        Assert.False(await fixture.Campaign.HasUncertainRequestAsync(Ct));
    }

    [Theory]
    [InlineData(false, 429)]
    [InlineData(false, 500)]
    [InlineData(false, 0)]
    [InlineData(true, 429)]
    [InlineData(true, 500)]
    [InlineData(true, 0)]
    public async Task ExplicitSingleAttemptReservesEveryFailureAndNeverRetries(bool proxy, int status)
    {
        using var fixture = new Fixture(); var options = RuntimeOptions();
        options.Models["fixture"].RetryPolicy.MaxAttempts = 1;
        using var handler = new RuntimeHandler(status); using var http = new HttpClient(handler);
        using var model = RuntimeModel(fixture, options, http);
        var id = RuntimeId(proxy);
        handler.BeforeSend = async () =>
        {
            var row = (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, id, Ct))!;
            var attempt = Assert.Single(row["transport"]!["Attempts"]!.AsArray());
            Assert.Null(attempt!["Status"]);
            Assert.Equal(.09m, (await BenchmarkHttpJournal.AccountingAsync(fixture.Campaign, ct: Ct))["reserved_cost_eur"]!.GetValue<decimal>());
        };
        var error = await Record.ExceptionAsync(() => InvokeRuntime(model, proxy));
        Assert.Equal(proxy && status != 0, error is null);
        Assert.Equal(1, handler.Calls);
        var journal = (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, id, Ct))!;
        var policy = journal["effective_transport_policy"]!;
        Assert.Equal(2, policy["version"]!.GetValue<int>());
        Assert.True(policy["disable_transport_retries"]!.GetValue<bool>());
        Assert.Equal(1, policy["effective_retry_policy"]!["MaxAttempts"]!.GetValue<int>());
        Assert.Equal(0, policy["effective_retry_policy"]!["MaxUncertainRetries"]!.GetValue<int>());
        Assert.Null(journal["session_attempt_limit"]); // Runtime does not acquire a new planning cap.
        var before = journal.ToJsonString();
        var totals = await BenchmarkHttpJournal.AccountingAsync(fixture.Campaign, ct: Ct);
        Assert.Equal(1L, totals["calls"]!.GetValue<long>());
        Assert.Equal(1L, totals["unknown_attempts"]!.GetValue<long>());
        Assert.Equal(.09m, totals["reserved_cost_eur"]!.GetValue<decimal>());
        Assert.Equal(0m, totals["known_cost_eur"]!.GetValue<decimal>());
        _ = await Record.ExceptionAsync(() => InvokeRuntime(model, proxy));
        Assert.Equal(1, handler.Calls);
        Assert.Equal(before, (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, id, Ct))!.ToJsonString());
        Assert.True(JsonNode.DeepEquals(totals, await BenchmarkHttpJournal.AccountingAsync(fixture.Campaign, ct: Ct)));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task RuntimeExactCompletedResponseRecoversWithoutSendOrHistoricalPolicyRewrite(bool proxy, bool historical, bool receipt)
    {
        using var fixture = new Fixture(); var options = RuntimeOptions();
        using var handler = new RuntimeHandler(200); using var http = new HttpClient(handler);
        using var model = RuntimeModel(fixture, options, http);
        await InvokeRuntime(model, proxy);
        var id = RuntimeId(proxy); var campaign = fixture.Campaign;
        var journal = (await campaign.LoadAsync(BenchmarkHttpJournal.Collection, id, Ct))!;
        if (historical)
        {
            var policy = journal["effective_transport_policy"]!.AsObject();
            policy.Remove("request_hash"); policy.Remove("wire_fingerprint"); policy["version"] = 1;
            if (proxy)
            {
                policy.Remove("effective_retry_policy"); policy["allow_http_recovery"] = false; policy["max_attempts"] = 1;
                // Historical SDK evidence retained only the body, not its upstream URI.
                journal["transport"]!["Fingerprint"] = PlanningGraphCompiler.Fingerprint(System.Text.Json.JsonSerializer.Deserialize((await campaign.LoadAsync("planning-evaluation-requests", id, Ct))!, PlanningJsonContext.Default.LLMRequest)!.Prompt);
            }
            else
            {
                policy.Remove("mode"); policy["disable_transport_retries"] = false;
                policy["effective_retry_policy"]!["MaxAttempts"] = 4;
                policy["effective_retry_policy"]!["MaxUncertainRetries"] = 1;
            }
            journal["effective_transport_policy_hash"] = PlanningGraphCompiler.Fingerprint(policy.ToJsonString());
        }
        if (!receipt)
        {
            journal.Remove("usage");
            await fixture.Records.DeleteAsync("planning-evaluation-receipts", "benchmark", "fixture:" + id, BenchmarkCampaign.Author, Ct);
        }
        await campaign.SaveAsync(BenchmarkHttpJournal.Collection, id, journal, Ct);
        var policyBefore = journal["effective_transport_policy"]!.ToJsonString();
        var transportBefore = journal["transport"]!.ToJsonString();
        var originalBefore = (await campaign.LoadAsync("planning-evaluation-requests", id, Ct))!.ToJsonString();
        var receiptBefore = (await campaign.LoadAsync("planning-evaluation-receipts", id, Ct))?.ToJsonString();
        fixture.Time.Advance(TimeSpan.FromDays(20));
        if (proxy && historical)
        {
            var before = journal.ToJsonString();
            await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeRuntime(model, proxy));
            Assert.Equal(1, handler.Calls);
            Assert.Equal(before, (await campaign.LoadAsync(BenchmarkHttpJournal.Collection, id, Ct))!.ToJsonString());
            Assert.Equal(receiptBefore, (await campaign.LoadAsync("planning-evaluation-receipts", id, Ct))?.ToJsonString());
            Assert.Equal(originalBefore, (await campaign.LoadAsync("planning-evaluation-requests", id, Ct))!.ToJsonString());
            return;
        }
        if (proxy)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeRuntime(model, proxy,
                upstream: "https://example.invalid/v1/other/chat/completions"));
            Assert.Equal(1, handler.Calls);
        }
        await InvokeRuntime(model, proxy);
        Assert.Equal(1, handler.Calls);
        var after = (await campaign.LoadAsync(BenchmarkHttpJournal.Collection, id, Ct))!;
        Assert.Equal(policyBefore, after["effective_transport_policy"]!.ToJsonString());
        Assert.Equal(transportBefore, after["transport"]!.ToJsonString());
        Assert.Equal(originalBefore, (await campaign.LoadAsync("planning-evaluation-requests", id, Ct))!.ToJsonString());
        if (receipt) Assert.Equal(receiptBefore, (await campaign.LoadAsync("planning-evaluation-receipts", id, Ct))!.ToJsonString());
        var totals = await BenchmarkHttpJournal.AccountingAsync(campaign, ct: Ct);
        Assert.Equal(.09m, totals["known_cost_eur"]!.GetValue<decimal>()); Assert.Equal(0m, totals["reserved_cost_eur"]!.GetValue<decimal>());
        await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeRuntime(model, proxy, "altered input"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeRuntime(model, proxy, output: 32768));
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RuntimePhysicalReservationNeverReplaysButEmptyFreshJournalMayStart(bool proxy, bool reservedAttempt)
    {
        using var fixture = new Fixture(); var options = RuntimeOptions();
        using var handler = new RuntimeHandler(200); using var http = new HttpClient(handler);
        using var model = RuntimeModel(fixture, options, http);
        // Interrupt after durable admission; no transport has run.
        fixture.Records.FailCollection = "planning-evaluation-requests";
        await Assert.ThrowsAsync<IOException>(() => InvokeRuntime(model, proxy));
        fixture.Records.FailCollection = null;
        Assert.Equal(0, handler.Calls);
        var id = RuntimeId(proxy);
        var row = (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, id, Ct))!;
        Assert.Empty(row["transport"]!["Attempts"]!.AsArray());
        var unchanged = row.ToJsonString();
        await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeRuntime(model, proxy, "changed after admission"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeRuntime(model, proxy, output: 32768));
        if (proxy) await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeRuntime(model, proxy,
            upstream: "https://example.invalid/v1/other/chat/completions"));
        Assert.Equal(0, handler.Calls);
        Assert.Equal(unchanged, (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, id, Ct))!.ToJsonString());
        if (reservedAttempt)
        {
            var journal = new BenchmarkHttpJournal(fixture.Campaign, id, row["input_ceiling"]!.GetValue<long>(),
                row["output_ceiling"]!.GetValue<long>(), row["cost_ceiling_eur"]!.GetValue<decimal>(), null,
                effectiveTransportPolicy: row["effective_transport_policy"]!.AsObject(), time: fixture.Time);
            await journal.SaveAsync(new() { Attempts = [new() { Id = "reserved-before-crash" }] }, Ct);
            var before = (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, id, Ct))!.ToJsonString();
            await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeRuntime(model, proxy));
            Assert.Equal(0, handler.Calls);
            Assert.Equal(before, (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, id, Ct))!.ToJsonString());
            Assert.Equal(.09m, (await BenchmarkHttpJournal.AccountingAsync(fixture.Campaign, ct: Ct))["reserved_cost_eur"]!.GetValue<decimal>());
        }
        else
        {
            await InvokeRuntime(model, proxy);
            Assert.Equal(1, handler.Calls);
        }
    }

    [Theory]
    [InlineData(null, 400)]
    [InlineData("none", 200)]
    public async Task CapturedSdkToolReasoningPreservesJournalAndNeverRetriesProviderRejection(string? effort, int expectedStatus)
    {
        using var fixture = new Fixture();
        using var handler = new ToolReasoningHandler(); using var http = new HttpClient(handler);
        using var model = RuntimeModel(fixture, RuntimeOptions(), http);
        const string body = """{"model":"pinned","messages":[{"role":"user","content":"Inspect repository"}],"max_tokens":8192,"tools":[{"type":"function","function":{"name":"inspect","parameters":{"type":"object"}}}]}""";
        Task<CampaignInferenceResponse> Invoke(string? selected) => model.ProxyInferenceAsync("runtime", new()
        {
            ["X-GnOuGo-Inference-Upstream"] = "https://example.invalid/v1/chat/completions",
            ["X-GnOuGo-Inference-Request"] = "sdk-one"
        }, body, Ct, selected);
        var response = await Invoke(effort);
        Assert.Equal(expectedStatus, response.Status); Assert.Equal(1, handler.Calls);
        var journal = (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, RuntimeId(true), Ct))!;
        Assert.Equal(expectedStatus, Assert.Single(journal["transport"]!["Attempts"]!.AsArray())!["Status"]!.GetValue<int>());
        var accounting = await BenchmarkHttpJournal.AccountingAsync(fixture.Campaign, ct: Ct);
        Assert.Equal(expectedStatus == 200 ? 0m : .09m, accounting["reserved_cost_eur"]!.GetValue<decimal>());
        var recovered = await Invoke(effort); // Exact cached HTTP error/success, no provider replay.
        Assert.Equal(expectedStatus, recovered.Status); Assert.Equal(1, handler.Calls);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Invoke("high"));
        Assert.Equal(1, handler.Calls);
        Assert.Equal(journal.ToJsonString(), (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, RuntimeId(true), Ct))!.ToJsonString());
    }

    [Theory]
    [InlineData("responses", "/responses", true)]
    [InlineData("responses", "/chat/completions", false)]
    [InlineData("completions", "/responses", false)]
    [InlineData("completions", "/chat/completions", true)]
    public async Task ExplicitSdkWireApiChecksActualRouteBeforeAnyReservation(string selected, string path, bool allowed)
    {
        using var fixture = new Fixture(); using var handler = new RuntimeHandler(200); using var http = new HttpClient(handler);
        using var model = RuntimeModel(fixture, RuntimeOptions(), http);
        Task<CampaignInferenceResponse> Invoke() => model.ProxyInferenceAsync("runtime", new()
        {
            ["X-GnOuGo-Inference-Upstream"] = "https://example.invalid/v1" + path,
            ["X-GnOuGo-Inference-Request"] = "sdk-one"
        }, """{"model":"pinned","input":"Visible request","max_output_tokens":8192}""", Ct, wireApi: selected);
        if (allowed) { Assert.Equal(200, (await Invoke()).Status); Assert.Equal(1, handler.Calls); }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(Invoke);
            Assert.Equal(0, handler.Calls);
            Assert.Null(await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, RuntimeId(true), Ct));
            Assert.Null(await fixture.Campaign.LoadAsync("planning-evaluation-requests", RuntimeId(true), Ct));
        }
    }

    [Theory]
    [InlineData("Inference upstream is outside the pinned provider.", "upstream_outside_pinned_provider")]
    [InlineData("The SDK endpoint differs from the captured wire API; no provider attempt was started.", "sdk_wire_api_mismatch")]
    [InlineData("Execution inference requires the pinned model, one completion and fully visible text input.", "pinned_model_or_visible_input")]
    [InlineData("Private detail do-not-record", "admission_or_transport_failure")]
    public async Task ProxyDenialPreservesSafeFirstCauseWithoutExceptionText(string message, string reason)
    {
        using var fixture = new Fixture(); using var model = fixture.Model(new Rates(fixture.Time));
        await model.RetainProxyFailureAsync("diagnostic", "{}", new InvalidOperationException(message));
        var records = await fixture.Campaign.OwnedRecordsAsync("planning-evaluation-execution-admissions", Ct);
        var payload = JsonNode.Parse(Assert.Single(records).Value)!;
        Assert.Equal(reason, payload["reason"]!.ToString());
        Assert.DoesNotContain("do-not-record", payload.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(0L, (await BenchmarkHttpJournal.AccountingAsync(fixture.Campaign, ct: Ct))["calls"]!.GetValue<long>());
    }

    [Fact]
    public async Task ProxyDenialRouteEvidenceOmitsCredentialsAndQueryWithoutReservingInference()
    {
        using var fixture = new Fixture(); using var http = new HttpClient(new RuntimeHandler(200));
        using var model = RuntimeModel(fixture, RuntimeOptions(), http);
        await model.RetainProxyFailureAsync("diagnostic", "{}", new InvalidOperationException("Inference upstream is outside the pinned provider."),
            "https://uri-user:do-not-record@example.invalid/alternate/responses?token=do-not-record");
        var payload = JsonNode.Parse(Assert.Single(await fixture.Campaign.OwnedRecordsAsync("planning-evaluation-execution-admissions", Ct)).Value)!;
        Assert.Equal("/alternate/responses", payload["upstream_path"]!.ToString());
        Assert.Equal(64, payload["upstream_origin_sha256"]!.ToString().Length);
        Assert.False(payload["provider_origin_matches"]!.GetValue<bool>());
        Assert.DoesNotContain("do-not-record", payload.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("uri-user", payload.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("?token", payload.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(0L, (await BenchmarkHttpJournal.AccountingAsync(fixture.Campaign, ct: Ct))["calls"]!.GetValue<long>());
    }

    [Theory]
    [InlineData("matching", true)]
    [InlineData("other_tools", false)]
    [InlineData("other_model", false)]
    [InlineData("other_endpoint", false)]
    public async Task FreshReviewRequiresMatchingSdkWireEvidenceBeforeChoosingAnotherEffort(string control, bool verified)
    {
        using var fixture = new Fixture();
        using var handler = new ToolReasoningHandler();
        using var http = new HttpClient(handler);
        using var model = RuntimeModel(fixture, RuntimeOptions(), http);
        var uri = "https://example.invalid/v1/chat/completions";
        const string body = """{"model":"pinned","messages":[{"role":"user","content":"inspect"}],"tools":[{"type":"custom","custom":{"name":"edit"}},{"type":"function","function":{"name":"view"}}],"max_tokens":8192}""";
        var owner = Guid.NewGuid().ToString("N");
        var headers = new Dictionary<string, string> { ["X-GnOuGo-Inference-Upstream"] = uri, ["X-GnOuGo-Inference-Request"] = "accepted" };
        Assert.Equal(200, (await model.ProxyInferenceAsync(owner, headers, body, Ct, "none")).Status);
        var acceptedId = owner + "-copilot:" + PlanningGraphCompiler.Fingerprint("accepted");
        var accepted = (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, acceptedId, Ct))!;
        var wire = accepted["transport"]!;
        if (control == "other_endpoint") wire["Endpoint"] = uri.Replace("example.invalid", "other.invalid", StringComparison.Ordinal);
        if (control is "other_model" or "other_tools")
        {
            var payload = JsonNode.Parse(wire["RequestBody"]!.ToString())!;
            if (control == "other_model") payload["model"] = "other";
            else payload["tools"]!.AsArray().RemoveAt(0);
            wire["RequestBody"] = payload.ToJsonString();
        }
        await fixture.Campaign.SaveAsync(BenchmarkHttpJournal.Collection, acceptedId, accepted, Ct);
        headers["X-GnOuGo-Inference-Request"] = "rejected";
        Assert.Equal(400, (await model.ProxyInferenceAsync(owner, headers, body, Ct)).Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => model.FreshReviewChatToolsEffortAsync("medium", Ct));
        if (verified) Assert.Equal("none", await model.FreshReviewChatToolsEffortAsync(null, Ct));
        else await Assert.ThrowsAsync<InvalidOperationException>(() => model.FreshReviewChatToolsEffortAsync(null, Ct));
        Assert.Equal(2, handler.Calls);
    }

    private sealed class ToolReasoningHandler : HttpMessageHandler
    {
        internal int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
            var compatible = body["reasoning_effort"]?.ToString() == "none";
            return new(compatible ? System.Net.HttpStatusCode.OK : System.Net.HttpStatusCode.BadRequest)
            {
                Content = new StringContent(compatible
                    ? """{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"done"}}],"usage":{"prompt_tokens":10,"completion_tokens":2}}"""
                    : """{"error":{"type":"invalid_request_error","param":"reasoning_effort","message":"Function tools require reasoning_effort none on this fixture route."}}""",
                    System.Text.Encoding.UTF8, "application/json")
            };
        }
    }

    private static LLMOptions RuntimeOptions()
    {
        var options = Options(); options.Models["fixture"].Url = "https://example.invalid/v1";
        options.ModelOverrides["openai/pinned"] = new() { MaxInputTokens = 96000, MaxOutputTokens = 32768, ContextWindowTokens = 128768 };
        options.Models["fixture"].RetryPolicy = new() { MaxAttempts = 4, MaxUncertainRetries = 1, BaseDelayMilliseconds = 1 };
        return options;
    }
    private static string RuntimeId(bool proxy) => proxy ? "runtime-copilot:" + PlanningGraphCompiler.Fingerprint("sdk-one") : "runtime-execution:one";
    private static KeyVaultBenchmarkModel RuntimeModel(Fixture fixture, LLMOptions options, HttpClient http, TimeProvider? clock = null) => new(fixture.Campaign,
        options, new RoutingLLMClientAdapter(new RoutingLLMClient(http, options)), new Rates(clock ?? fixture.Time), new Price(), clock ?? fixture.Time, http);
    private static async Task InvokeRuntime(KeyVaultBenchmarkModel model, bool proxy, string prompt = "exact input",
        int output = 8192, string upstream = "https://example.invalid/v1/chat/completions")
    {
        if (proxy)
            await model.ProxyInferenceAsync("runtime", new()
            {
                ["X-GnOuGo-Inference-Upstream"] = upstream,
                ["X-GnOuGo-Inference-Request"] = "sdk-one"
            }, new JsonObject { ["model"] = "pinned", ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }), ["max_completion_tokens"] = output }.ToJsonString(), Ct);
        else await model.CallExecutionAsync(new() { ClientRequestId = RuntimeId(false), Prompt = prompt, MaxTokens = output }, Ct);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SdkProxyRecordsTransportStageWithoutRedispatch(bool afterHeaders)
    {
        using var fixture = new Fixture();
        using var handler = new RuntimeHandler(0) { BrokenBody = afterHeaders };
        using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var model = RuntimeModel(fixture, RuntimeOptions(), http);
        var error = await Record.ExceptionAsync(() => InvokeRuntime(model, proxy: true));
        Assert.IsAssignableFrom<HttpRequestException>(error);
        var journal = (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, RuntimeId(true), Ct))!;
        var attempt = Assert.Single(journal["transport"]!["Attempts"]!.AsArray())!;
        Assert.Equal(afterHeaders ? "response_body" : "response_headers", attempt["FailurePhase"]?.ToString());
        Assert.Equal(afterHeaders ? 200 : (int?)null, attempt["ObservedStatus"]?.GetValue<int>());
        Assert.NotNull(attempt["Failure"]);
        Assert.Null(attempt["Body"]);
        Assert.Null(attempt["Status"]);
        Assert.NotNull(attempt["CompletedAtUtc"]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => InvokeRuntime(model, proxy: true));
        Assert.Equal(1, handler.Calls);
    }

    private sealed class InterruptedContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
            => Task.FromException(new IOException("Fixture response body interrupted"));
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    [Theory]
    [InlineData("""{"choices":[{"message":{"content":"fragment"}}]}""")]
    [InlineData("""{"choices":[]}""")]
    [InlineData("""{"choices":[{"finish_reason":"length","message":{"content":"fragment"}}]}""")]
    public async Task SdkProxyRequiresTerminalNonstreamingChoice(string body)
    {
        using var fixture = new Fixture();
        using var handler = new RuntimeHandler(200) { JsonBody = body };
        using var http = new HttpClient(handler);
        using var model = RuntimeModel(fixture, RuntimeOptions(), http);
        await Assert.ThrowsAsync<InvalidDataException>(() => InvokeRuntime(model, proxy: true));
        _ = await Record.ExceptionAsync(() => InvokeRuntime(model, proxy: true));
        Assert.Equal(1, handler.Calls);
        Assert.Null(await fixture.Campaign.LoadAsync("planning-evaluation-receipts", RuntimeId(true), Ct));
    }

    [Theory]
    [InlineData("stop", true, true)]
    [InlineData("stop", false, false)]
    [InlineData("length", true, false)]
    public async Task SdkProxyRequiresProtocolCompletionAndCapturesThePhysicalDeadline(string reason, bool done, bool valid)
    {
        using var fixture = new Fixture();
        using var handler = new RuntimeHandler(200)
        {
            EventStream = "data: " + new JsonObject { ["choices"] = new JsonArray(new JsonObject {
                ["index"] = 0, ["delta"] = new JsonObject { ["content"] = "observed" }, ["finish_reason"] = reason }),
                ["usage"] = new JsonObject { ["prompt_tokens"] = 10, ["completion_tokens"] = 2 } }.ToJsonString() +
                "\r\n\r\n" + (done ? "data: [DONE]\r\n\r\n" : "")
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        using var model = RuntimeModel(fixture, RuntimeOptions(), http);
        var error = await Record.ExceptionAsync(() => InvokeRuntime(model, proxy: true));
        if (valid) Assert.Null(error);
        else if (done) Assert.IsType<InvalidDataException>(error);
        else Assert.IsType<IOException>(error);
        var journal = (await fixture.Campaign.LoadAsync(BenchmarkHttpJournal.Collection, RuntimeId(true), Ct))!;
        Assert.Equal(270_000, journal["effective_transport_policy"]!["timeout_ms"]!.GetValue<long>());
        Assert.Equal(1, handler.Calls);
    }

    private sealed class RuntimeHandler(int status) : HttpMessageHandler
    {
        internal string? JsonBody { get; init; }
        internal bool BrokenBody { get; init; }
        internal string? EventStream { get; init; }
        internal int Calls;
        internal Func<Task>? BeforeSend;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (BeforeSend is not null) await BeforeSend();
            if (JsonBody is not null) return new(System.Net.HttpStatusCode.OK) { Content = new StringContent(JsonBody, System.Text.Encoding.UTF8, "application/json") };
            if (BrokenBody) return new(System.Net.HttpStatusCode.OK) { Content = new InterruptedContent() };
            if (EventStream is not null) return new(System.Net.HttpStatusCode.OK)
                { Content = new StringContent(EventStream, System.Text.Encoding.UTF8, "text/event-stream") };
            if (status == 0) throw new HttpRequestException("Offline fixture transport outcome unavailable");
            if (status == 200 && request.RequestUri?.AbsolutePath.EndsWith("/responses", StringComparison.Ordinal) == true)
                return new(System.Net.HttpStatusCode.OK) { Content = new StringContent(
                    """{"status":"completed","output":[],"usage":{"input_tokens":10,"output_tokens":2}}""", System.Text.Encoding.UTF8, "application/json") };
            return new((System.Net.HttpStatusCode)status) { Content = new StringContent(status == 200
                ? """{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"done"}}],"usage":{"prompt_tokens":10,"completion_tokens":2}}"""
                : """{"error":{"code":"rate_limit_exceeded","message":"temporary fixture failure"}}""", System.Text.Encoding.UTF8, "application/json") };
        }
    }

    private static CompiledWorkflow Workflow(string stepType)
    {
        var document = WorkflowParser.Parse("""
            version: 1
            workflows:
              main:
                steps:
                  - id: model
                    type: mapping.dynamic
                    input:
                      sources: {raw: {name: observed}}
                      objective: Extract the observed name.
                      binding: fixture
                      producer_contract: fixture
                    output_schema:
                      type: object
                      properties:
                        value: {type: object, properties: {name: {type: string}}, required: [name], additionalProperties: false}
                      required: [value]
                      additionalProperties: false
                finally:
                  - {id: cleanup, type: set, input: {value: cleaned}}
            """);
        if (stepType == "llm.call")
        {
            var step = document.Workflows["main"].Steps[0]; step.Type = stepType; step.OutputSchema = null;
            step.Input = new JsonObject { ["model"] = "pinned", ["prompt"] = "observed", ["max_tokens"] = 8192 };
        }
        return new WorkflowCompiler().Compile(document).Workflows["main"];
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 10, 7, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        internal void Advance(TimeSpan time) => _now += time;
    }
    private sealed class SuccessHandler : HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(
                """{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"{\"script\":\"source.raw\"}"}}],"usage":{"prompt_tokens":10,"completion_tokens":2}}""") });
        }
    }
    private sealed class RecoveringClient(ILLMClient inner) : ILLMClient, ILLMCapabilityResolver
    {
        internal bool InterruptAfterResponse, Unavailable; internal int CapabilityCalls;
        public async Task<LLMResponse> CallAsync(LLMRequest request, CancellationToken ct)
        {
            var response = await inner.CallAsync(request, ct);
            if (InterruptAfterResponse) { InterruptAfterResponse = false; throw new IOException("Interrupted after persisted HTTP success"); }
            return response;
        }
        public Task<int?> InputTokenAllowanceAsync(string? provider, string model, int outputTokens, CancellationToken ct)
        { CapabilityCalls++; return Unavailable ? Task.FromResult<int?>(null) : ((ILLMCapabilityResolver)inner).InputTokenAllowanceAsync(provider, model, outputTokens, ct); }
        public Task<bool?> SupportsStructuredOutputAsync(string? provider, string model, CancellationToken ct)
        { CapabilityCalls++; return Unavailable ? Task.FromResult<bool?>(false) : ((ILLMCapabilityResolver)inner).SupportsStructuredOutputAsync(provider, model, ct); }
        public Task<IReadOnlyList<string>?> SupportedReasoningLevelsAsync(string? provider, string model, CancellationToken ct)
        { CapabilityCalls++; return Unavailable ? Task.FromResult<IReadOnlyList<string>?>([]) : ((ILLMCapabilityResolver)inner).SupportedReasoningLevelsAsync(provider, model, ct); }
    }
    private sealed class Rates(TimeProvider time) : IExchangeRateProvider
    {
        internal int Calls; internal string? Defect; internal CancellationTokenSource? Cancel;
        public ValueTask<CurrencyExchangeQuote?> GetQuoteAsync(string sourceCurrency, string targetCurrency, CancellationToken ct)
        {
            Calls++;
            Cancel?.Cancel(); ct.ThrowIfCancellationRequested();
            if (Defect == "network") throw new HttpRequestException("Fixture unavailable");
            return ValueTask.FromResult<CurrencyExchangeQuote?>(Defect == "missing-quote" ? null : new(
                Defect == "wrong-currency" ? "GBP" : sourceCurrency, targetCurrency, Defect == "invalid-rate" ? 0m : .9m,
                time.GetUtcNow() + (Defect == "stale" ? TimeSpan.FromDays(-8) : Defect == "future" ? TimeSpan.FromDays(1) : TimeSpan.Zero), "fixture-authority"));
        }
    }
    private sealed class Price : IModelUsageCostEstimator
    {
        internal bool Missing;
        public decimal? EstimateCost(string? model, long? inputTokens = null, long? outputTokens = null, string? providerType = null) => Missing ? null : .1m;
    }
    private sealed class IdentifiedClient(KeyVaultBenchmarkModel model) : ILLMClient, ILLMCapabilityResolver
    {
        public Task<int?> InputTokenAllowanceAsync(string? provider, string name, int outputTokens, CancellationToken ct) => model.InputTokenAllowanceAsync(provider, name, outputTokens, ct);
        public Task<bool?> SupportsStructuredOutputAsync(string? provider, string name, CancellationToken ct) => model.SupportsStructuredOutputAsync(provider, name, ct);
        public Task<IReadOnlyList<string>?> SupportedReasoningLevelsAsync(string? provider, string name, CancellationToken ct) => model.SupportedReasoningLevelsAsync(provider, name, ct);

        public Task<LLMResponse> CallAsync(LLMRequest request, CancellationToken ct)
        {
            request.ClientRequestId ??= "runtime:1";
            return model.CallExecutionAsync(request, ct);
        }
    }
    private sealed class Provider(BenchmarkCampaign campaign) : ILLMClient, ILLMCapabilityResolver
    {
        internal int Calls; internal Action? AfterDispatch; internal Exception? Failure;
        internal bool LastDisableTransportRetries;
        internal TimeProvider? Time;
        public Task<int?> InputTokenAllowanceAsync(string? provider, string model, int outputTokens, CancellationToken ct) => Task.FromResult<int?>(96000);
        public Task<bool?> SupportsStructuredOutputAsync(string? provider, string model, CancellationToken ct) => Task.FromResult<bool?>(true);
        public Task<IReadOnlyList<string>?> SupportedReasoningLevelsAsync(string? provider, string model, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>?>(["medium"]);
        public async Task<LLMResponse> CallAsync(LLMRequest request, CancellationToken ct)
        {
            LastDisableTransportRetries = request.DisableTransportRetries;
            var record = (await campaign.LoadAsync(BenchmarkHttpJournal.Collection, request.ClientRequestId!, ct))!;
            var journal = new BenchmarkHttpJournal(campaign, request.ClientRequestId!, record["input_ceiling"]!.GetValue<long>(),
                record["output_ceiling"]!.GetValue<long>(), record["cost_ceiling_eur"]!.GetValue<decimal>(), record["session_attempt_limit"]?.GetValue<int>(),
                record["construction_review_cost_headroom_eur"]?.GetValue<decimal>() ?? 0,
                record["construction_review_attempt_headroom"]?.GetValue<int>() ?? 0,
                record["effective_transport_policy"]?.AsObject(), Time);
            var state = (await journal.LoadAsync(ct))!;
            state.Attempts.Add(new() { Id = "attempt" }); await journal.SaveAsync(state, ct);
            Calls++; AfterDispatch?.Invoke();
            if (Failure is not null)
            {
                if (Failure is LLMClientException { StatusCode: { } status })
                { state.Attempts[^1].Status = status; await journal.SaveAsync(state, CancellationToken.None); }
                throw Failure;
            }
            state.Attempts[^1].Status = 200; await journal.SaveAsync(state, CancellationToken.None);
            return new() { Text = "{\"script\":\"source.raw\"}", Json = new JsonObject { ["script"] = "source.raw" },
                Usage = new JsonObject { ["input_tokens"] = 10L, ["output_tokens"] = 2L } };
        }
    }
    private sealed class Fixture : IDisposable
    {
        internal string Root { get; } = Directory.CreateTempSubdirectory("admission-fixture-").FullName;
        internal Clock Time { get; } = new();
        internal Records Records { get; }
        internal Records RunRecords { get; }
        internal BenchmarkCampaign Campaign => new(Records, "fixture");
        internal Fixture()
        {
            Records = new(new KeyVaultRecordStore(Path.Combine(Root, "vault.db")));
            RunRecords = new(new KeyVaultRecordStore(Path.Combine(Root, "runs.db")));
        }
        internal KeyVaultBenchmarkModel Model(Rates rates, Provider? provider = null)
        {
            provider ??= new Provider(Campaign); provider.Time = Time;
            return new(Campaign, Options(), provider, rates, new Price(), Time);
        }
        internal EncryptedWorkflowRunStore Store() => new(RunRecords, Path.Combine(Root, "index.db"), Path.Combine(Root, "owners"));
        internal WorkflowEngine Engine(ILLMClient client) => new() { LLMClient = client, RunStore = Store(), LlmDefaults = new() { Model = "pinned" }, Limits = new() { TenantId = "tenant", RunId = "run" } };
        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(Root, true);
        }
    }
    private sealed class Records(IKeyVaultRecordStore inner) : IKeyVaultRecordStore
    {
        internal string? FailCollection;
        internal string? FailContent;
        internal int MutationAttempts;
        public Task<KeyVaultRecordValue?> GetAsync(string c, string t, string k, string a, CancellationToken ct = default) => inner.GetAsync(c, t, k, a, ct);
        public Task<KeyVaultRecordValue> UpsertAsync(string c, string t, string k, string v, string a, CancellationToken ct = default)
        {
            MutationAttempts++;
            return c == FailCollection || FailContent is not null && v.Contains(FailContent, StringComparison.Ordinal)
                ? throw new IOException("Injected persistence failure") : inner.UpsertAsync(c, t, k, v, a, ct);
        }
        public Task<IReadOnlyList<KeyVaultRecordValue>> ListAsync(string c, string t, string a, CancellationToken ct = default) => inner.ListAsync(c, t, a, ct);
        public Task<bool> DeleteAsync(string c, string t, string k, string a, CancellationToken ct = default)
        { MutationAttempts++; return inner.DeleteAsync(c, t, k, a, ct); }
    }
}
