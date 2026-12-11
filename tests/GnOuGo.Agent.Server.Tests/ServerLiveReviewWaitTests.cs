using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;
using GnOuGo.Planning.Examples;

namespace GnOuGo.Agent.Server.Tests;

public sealed class ServerLiveReviewWaitTests
{
    [Theory]
    [InlineData("other_dialogs")]
    [InlineData("unchanged_revision")]
    [InlineData("changed_input")]
    [InlineData("cancelled")]
    [InlineData("revoked")]
    public async Task OneTimeAnswerSurvivesOnlyUnrelatedJournalUpdates(string scenario)
    {
        var dialog = new WorkflowInvocation { Id = "read", ParentInvocationId = "review", Status = "waiting_for_human",
            ResolvedInput = new JsonObject { ["path"] = "requested.txt" } };
        var run = new WorkflowRun { Revision = 10 };
        run.Invocations[dialog.Id] = dialog;
        var attempts = 0;
        Task Record(long revision, CancellationToken token)
        {
            Assert.Equal(run.Revision, revision);
            if (++attempts == 12) return Task.CompletedTask;
            if (scenario != "unchanged_revision") run.Revision++;
            if (scenario == "changed_input") run.Invocations[dialog.Id] = new()
            {
                Id = dialog.Id, ParentInvocationId = dialog.ParentInvocationId, Status = dialog.Status,
                ResolvedInput = new JsonObject { ["path"] = "different.txt" }
            };
            run.CancelRequested = scenario == "cancelled";
            throw new WorkflowRunConflictException("Concurrent journal write.");
        }

        var operation = ServerBusinessExecution.RecordReviewedChoiceAsync(dialog, _ => Task.FromResult<WorkflowRun?>(run),
            Record, () => scenario != "revoked" || attempts == 0, TestContext.Current.CancellationToken);
        if (scenario == "other_dialogs")
        {
            await operation;
            Assert.Equal(12, attempts);
        }
        else
        {
            if (scenario == "unchanged_revision") await Assert.ThrowsAsync<WorkflowRunConflictException>(() => operation);
            else await Assert.ThrowsAsync<PlanningConflictException>(() => operation);
            Assert.Equal(1, attempts);
        }
    }

    [Theory]
    [InlineData("server-live-plan", false)]
    [InlineData("server-live-execute", true)]
    [InlineData("server-live-inspect", false)]
    public void ClarificationWaitRequiresFreshInteractivePlanning(string mode, bool includeReview)
    {
        string[] args = ["--schema-portability", mode, "--await-planning-clarification"];
        Assert.Throws<ArgumentException>(() => ServerLiveDiagnostics.RequiresInteraction(includeReview ? [.. args, "--await-delegated-review"] : args));
        Assert.True(ServerLiveDiagnostics.RequiresInteraction(["--schema-portability", "server-live-plan", "--await-delegated-review", "--await-planning-clarification"]));
        Assert.Throws<ArgumentException>(() => ServerLiveDiagnostics.RequiresInteraction(["--schema-portability", mode, "--await-scoped-revision"]));
        Assert.True(ServerLiveDiagnostics.RequiresInteraction(["--schema-portability", "server-live-plan", "--await-delegated-review", "--await-scoped-revision"]));
    }

    [Fact]
    public async Task StoppedBusinessReviewWaitsOnlyForAnExplicitNewRevision()
    {
        var state = await CurrentPlanningFixture.LiteralAsync("benchmark", "stopped-revision", null, TestContext.Current.CancellationToken);
        state.Status = PlanningStatus.Stopped;
        state.ReplanAttempts = 1;
        state.Request.MaxReplanAttempts = 2;
        state.Diagnostics = [new("BUSINESS_REVIEW_REQUIRED", "/construction/candidate", "The fallback loses the observed status.")];
        var candidate = state.Construction!.Candidate = new() { Hash = "current", Reviews = [new JsonObject
            { ["outcome"] = "needs_change", ["candidateHash"] = "current", ["defectWitness"] = new JsonObject() }] };
        Assert.True(ServerLiveReviewWait.CanOfferScopedRevision(state));
        var snapshot = Serialize(state);
        using var expired = new CancellationTokenSource();
        expired.Cancel();
        Assert.False(await ServerLiveReviewWait.AwaitNewRevisionAsync(state, () => throw new InvalidOperationException(), expired.Token));
        var latest = Clone(state);
        latest.Revision++; latest.Status = PlanningStatus.Generating;
        Assert.True(await ServerLiveReviewWait.AwaitNewRevisionAsync(state, () => Task.FromResult<PlanningSession?>(latest), TestContext.Current.CancellationToken));
        Assert.Equal(snapshot, Serialize(state));
        candidate.Hash = "newer";
        Assert.False(ServerLiveReviewWait.CanOfferScopedRevision(state));
        candidate.Hash = "current";
        state.ReplanAttempts = 2;
        Assert.False(ServerLiveReviewWait.CanOfferScopedRevision(state));
        state.ReplanAttempts = 1;
        state.Diagnostics = [new("LLM_BUDGET_EXCEEDED", "/budget", "Budget exhausted.")];
        Assert.False(ServerLiveReviewWait.CanOfferScopedRevision(state));
    }

    [Fact]
    public async Task StoppedScopedResumptionRequiresTheExactUnexecutedRevisionAndRepeatedStrategy()
    {
        var state = await CurrentPlanningFixture.LiteralAsync("benchmark", "retained-scope", null, TestContext.Current.CancellationToken);
        state.Status = PlanningStatus.Stopped;
        state.Request.MaxReplanAttempts = 2;
        state.Diagnostics = [new("REPLAN_NO_PROGRESS", "/construction", "Repeated range-check strategy.")];
        var construction = state.Construction!;
        construction.RebuildTasks = [state.Plan!.Root.Tasks[0]];
        construction.Invalidations = [new() { Reason = "Rebuild the original range guard." }];
        state.StrategyAttempts = [new() { ["identity"] = "range" }, new() { ["identity"] = "range" }];
        var previous = new JsonObject { ["session_id"] = state.Request.SessionId, ["session"] = JsonNode.Parse(Serialize(state)) };
        var revision = state.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ServerLiveDiagnostics.RequireScopedResume(previous, state, revision);
        var saved = Serialize(state);
        ServerLiveDiagnostics.VerifyScopedBaseline(state, PlanningConstruction.Hash(state.Plan));
        Assert.Equal(saved, Serialize(state));
        Assert.Throws<PlanningConflictException>(() => ServerLiveDiagnostics.VerifyScopedBaseline(state, new string('0', 64)));
        Assert.Throws<PlanningConflictException>(() => ServerLiveDiagnostics.RequireScopedResume(previous, state, "-1"));
        previous["execution_started"] = true;
        Assert.Throws<PlanningConflictException>(() => ServerLiveDiagnostics.RequireScopedResume(previous, state, revision));
        previous.Remove("execution_started");
        previous["session"]!["modelCalls"] = state.ModelCalls + 1;
        Assert.Throws<PlanningConflictException>(() => ServerLiveDiagnostics.RequireScopedResume(previous, state, revision));
        state.StrategyAttempts.RemoveAt(0);
        Assert.False(ServerLiveReviewWait.CanOfferScopedRevision(state));
    }

    [Theory]
    [InlineData("diagnostic-v1", "advisory-v1", true)]
    [InlineData("diagnostic-v1", "bounded-repairs-v1", false)]
    [InlineData(null, null, false)]
    public async Task WitnessedStoppedRevisionUsesCapturedCorrectionPolicy(string? optimization, string? progress, bool canResume)
    {
        var state = await CurrentPlanningFixture.LiteralAsync("benchmark", "witnessed-correction", null, TestContext.Current.CancellationToken);
        state.Revision = 86;
        state.Status = PlanningStatus.Stopped;
        state.Request.MaxReplanAttempts = 4;
        state.ReplanAttempts = 7;
        if (optimization is not null) state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = optimization;
        if (progress is not null) state.Request.Options["diagnostic_progress_policy"] = progress;
        state.Diagnostics = [new("BUSINESS_REVIEW_REQUIRED", "/construction/candidate", "The observed link requires a scoped correction.")];
        state.Construction!.Candidate = new() { Hash = "current", Reviews = [new JsonObject
            { ["outcome"] = "needs_change", ["candidateHash"] = "current", ["defectWitness"] = new JsonObject() }] };
        var previous = new JsonObject { ["session_id"] = state.Request.SessionId, ["session"] = JsonNode.Parse(Serialize(state)) };

        Assert.Equal(canResume, ServerLiveReviewWait.CanOfferScopedRevision(state));
        if (canResume)
        {
            ServerLiveDiagnostics.RequireScopedResume(previous, state, "86");
            state.Construction.Candidate.Hash = "changed";
            Assert.False(ServerLiveReviewWait.CanOfferScopedRevision(state));
        }
        else Assert.Throws<PlanningConflictException>(() => ServerLiveDiagnostics.RequireScopedResume(previous, state, "86"));
    }

    [Fact]
    public async Task ActualScopedRevisionReturnsToRepairWithoutResettingAcceptedWorkOrUsage()
    {
        var state = await CurrentPlanningFixture.LiteralAsync("benchmark", "review-scoped", null, TestContext.Current.CancellationToken);
        var before = Serialize(state); var task = state.Plan!.Root.Tasks.First(t => t.Outputs.Count > 0);
        var runtime = ServerLiveArtifactValidation.Runtime(null, state.Request.Policy, (_, _) => Task.CompletedTask);
        var revised = await new HybridWorkflowPlanner().AdvanceAsync(state, new()
        {
            Kind = "revise", ExpectedRevision = state.Revision, ArtifactHash = state.ComputeArtifactHash(), PreserveRequirements = true,
            EditablePaths = [$"/tasks/{task.Id}/outputs/{task.Outputs[0].Name}"], Text = "Correct only this owned result binding."
        }, runtime, TestContext.Current.CancellationToken);
        Assert.False(await ServerLiveReviewWait.WaitAsync(state, () => Task.FromResult<PlanningSession?>(revised),
            () => false, () => Task.FromResult(false), () => Task.CompletedTask, TestContext.Current.CancellationToken));
        Assert.Equal(before, Serialize(state));
        Assert.Equal(state.ModelCalls, revised.ModelCalls); Assert.Equal(state.ReplanAttempts, revised.ReplanAttempts);
        Assert.Equal(JsonSerializer.Serialize(state.Usage, PlanningJsonContext.Default.LLMUsageBudgetSnapshot),
            JsonSerializer.Serialize(revised.Usage, PlanningJsonContext.Default.LLMUsageBudgetSnapshot));
        Assert.Equal(JsonSerializer.Serialize(state.Plan, PlanningJsonContext.Default.TaskPlan), JsonSerializer.Serialize(revised.Plan, PlanningJsonContext.Default.TaskPlan));
        Assert.NotNull(revised.Construction!.Candidate); Assert.Null(revised.ApprovedHash);
    }

    [Theory]
    [InlineData(PlanningStatus.Generating)]
    [InlineData(PlanningStatus.FinalReview)]
    [InlineData(PlanningStatus.Cancelled)]
    public async Task NewRevisionWithoutReviewReturnsToTheExistingCoordinator(string status)
    {
        var original = await CurrentPlanningFixture.LiteralAsync("benchmark", "review-wait", null, TestContext.Current.CancellationToken);
        var before = Serialize(original);
        var latest = Clone(original); latest.Revision++; latest.Status = status;
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        Assert.False(await ServerLiveReviewWait.WaitAsync(original, () => Task.FromResult<PlanningSession?>(latest),
            () => false, () => Task.FromResult(false), () => Task.CompletedTask, stop.Token));
        Assert.Equal(before, Serialize(original));
        Assert.Null(latest.ApprovedHash);
    }

    [Fact]
    public async Task ExactReviewStillChecksCancellationBeforeApproval()
    {
        var state = await CurrentPlanningFixture.LiteralAsync("benchmark", "review-cancelled", null, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<PlanningConflictException>(() => ServerLiveReviewWait.WaitAsync(state,
            () => Task.FromResult<PlanningSession?>(state), () => true, () => Task.FromResult(true),
            () => throw new PlanningConflictException("Cancellation is pending."), TestContext.Current.CancellationToken));
        Assert.Null(state.ApprovedHash);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RevisedArtifactRejectsPartialOrCompleteStaleReviewFiles(bool complete)
    {
        var state = await CurrentPlanningFixture.LiteralAsync("benchmark", "review-stale", null, TestContext.Current.CancellationToken);
        var latest = Clone(state); latest.Revision++;
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        await Assert.ThrowsAsync<PlanningConflictException>(() => ServerLiveReviewWait.WaitAsync(state,
            () => Task.FromResult<PlanningSession?>(latest), () => true, () => Task.FromResult(complete),
            () => Task.CompletedTask, stop.Token));
    }

    [Fact]
    public async Task CompleteExactReviewWaitsForOwnershipAndRechecksCancellation()
    {
        var state = await CurrentPlanningFixture.LiteralAsync("benchmark", "review-ready", null, TestContext.Current.CancellationToken);
        var before = Serialize(state); var checks = 0;
        Assert.True(await ServerLiveReviewWait.WaitAsync(state, () => Task.FromResult<PlanningSession?>(state),
            () => true, () => Task.FromResult(checks == 2), () => { checks++; return Task.CompletedTask; }, TestContext.Current.CancellationToken));
        Assert.Equal(2, checks); Assert.Equal(before, Serialize(state)); Assert.Null(state.ApprovedHash);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("tenant")]
    [InlineData("session")]
    [InlineData("rollback")]
    [InlineData("artifact")]
    public async Task MissingOrInconsistentSessionCannotBecomeReviewReady(string change)
    {
        var state = await CurrentPlanningFixture.LiteralAsync("benchmark", "review-owner", null, TestContext.Current.CancellationToken);
        var latest = Clone(state);
        switch (change)
        {
            case "tenant": latest.Request.TenantId = "another"; break;
            case "session": latest.Request.SessionId = "another"; break;
            case "rollback": latest.Revision--; break;
            case "artifact": latest.Graph = null; break;
        }
        await Assert.ThrowsAsync<PlanningConflictException>(() => ServerLiveReviewWait.WaitAsync(state,
            () => Task.FromResult(change == "missing" ? null : latest), () => true, () => Task.FromResult(true),
            () => Task.CompletedTask, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("settled", true)]
    [InlineData("pending", false)]
    [InlineData("unmeasured", false)]
    [InlineData("no_question", false)]
    [InlineData("different_run", false)]
    [InlineData("execution_started", false)]
    [InlineData("changed_snapshot", false)]
    public void UnansweredClarificationCanResumeOnlyAtItsExactSettledRevision(string variant, bool eligible)
    {
        const string request = "question:1:request:schema";
        var state = new PlanningSession
        {
            Request = new() { TenantId = "benchmark", SessionId = "question", Name = "user-request" },
            Revision = 7, Status = PlanningStatus.Clarification, ModelCalls = 1,
            RequestMeasurements = [new() { RequestId = request }],
            PendingQuestions = variant == "no_question" ? [] : [new("format", "Which format?", [], null)],
            PendingCall = variant == "pending" ? new() { Id = request } : null,
            Usage = new() { JournaledAttempts = new Dictionary<string, LLMJournaledAttempt>
                { [request + ":attempt:1"] = new(20, 20, 1, 1, variant == "unmeasured" ? null : new(2, 1, 3, 0.1m, 0.1m, new string('a', 64))) } }
        };
        var report = new JsonObject
        {
            ["session_id"] = "question", ["run"] = variant == "different_run" ? "another" : state.Request.Name,
            ["session"] = JsonNode.Parse(Serialize(state)),
            ["result"] = new JsonObject { ["status"] = state.Status, ["execution_status"] = "not_started" }
        };
        if (variant == "execution_started") report["execution_started"] = true;
        if (variant == "changed_snapshot") report["session"]!["revision"] = 6;
        if (eligible) ServerLiveDiagnostics.RequireScopedResume(report, state, "7", resumeAnswer: true);
        else Assert.Throws<PlanningConflictException>(() => ServerLiveDiagnostics.RequireScopedResume(report, state, "7", resumeAnswer: true));
        Assert.Throws<PlanningConflictException>(() => ServerLiveDiagnostics.RequireScopedResume(report, state, "7"));
    }

    [Theory]
    [InlineData("settled")]
    [InlineData("pending")]
    [InlineData("unsettled")]
    [InlineData("wrong_source")]
    [InlineData("wrong_workspace")]
    [InlineData("other_receipt")]
    [InlineData("local_preview")]
    [InlineData("preview_with_usage")]
    [InlineData("preview_after_last")]
    [InlineData("trailing_preview_with_usage")]
    [InlineData("trailing_preview_gap")]
    [InlineData("ordinal_gap")]
    [InlineData("finished")]
    [InlineData("different_observation")]
    [InlineData("adjacent_receipt")]
    [InlineData("different_response")]
    [InlineData("different_issued_request")]
    [InlineData("skipped_revision")]
    [InlineData("unverified_final_review")]
    [InlineData("completed_retry")]
    [InlineData("missing_retry_receipt")]
    [InlineData("missing_retry_reservation")]
    [InlineData("uncertain_count_mismatch")]
    public void ImportedHostRestartRequiresTheExactSettledOwner(string scenario)
    {
        const string requestId = "successor:1:request:schema";
        var hash = new string('a', 64);
        var state = new PlanningSession
        {
            Request = new() { TenantId = "benchmark", SessionId = "successor", Name = "successor-run" },
            Revision = 11, Status = PlanningStatus.Generating, ModelCalls = 1,
            RequestMeasurements = [new() { RequestId = requestId }],
            Construction = new() { Checkpoints = [new() { Sequence = 1, PlanHash = hash, Fragment = new() { ["transition"] = "accepted_plan_baseline" } }] },
            Usage = new() { JournaledAttempts = new Dictionary<string, LLMJournaledAttempt>
            {
                [(scenario == "other_receipt" ? "unrelated" : requestId) + ":attempt:1"] = new(20, 20, 1, 1,
                    scenario == "unsettled" ? null : new(2, 1, 3, 0.1m, 0.1m, hash))
            } },
            PendingCall = scenario == "pending" ? new() { Id = requestId } : null
        };
        if (scenario == "unverified_final_review") state.Status = PlanningStatus.FinalReview;
        if (scenario is "completed_retry" or "missing_retry_receipt" or "missing_retry_reservation" or "uncertain_count_mismatch")
        {
            var measured = state.Usage.JournaledAttempts![requestId + ":attempt:1"];
            state.Usage = state.Usage with
            {
                UncertainCalls = scenario == "uncertain_count_mismatch" ? 0 : 1,
                JournaledAttempts = new Dictionary<string, LLMJournaledAttempt>
                {
                    [requestId + ":attempt:1"] = measured with { VerifiedUsage = null, ReservedEstimatedCost = scenario == "missing_retry_reservation" ? 0 : 1 },
                    [requestId + ":attempt:2"] = measured
                }
            };
            state.RequestMeasurements[0].Admission = "admitted";
            state.RequestMeasurements[0].Result = scenario == "missing_retry_receipt" ? null : "complete";
        }
        if (scenario is "local_preview" or "preview_with_usage" or "ordinal_gap")
            state.RequestMeasurements.Insert(0, new() { RequestId = scenario == "ordinal_gap" ? "successor:2:preview" : "successor:1:preview",
                InputTokens = scenario == "preview_with_usage" ? 1 : null });
        if (scenario is "preview_after_last" or "trailing_preview_with_usage" or "trailing_preview_gap")
            state.RequestMeasurements.Add(new() { RequestId = scenario == "trailing_preview_gap" ? "successor:3:preview" : "successor:2:preview",
                OutputTokens = scenario == "trailing_preview_with_usage" ? 1 : null });
        state.Request.Options["accepted_plan_source"] = new JsonObject
            { ["session"] = "original", ["revision"] = 5, ["sourcePlanHash"] = hash, ["baselineHash"] = hash, ["destinationDirectory"] = "workflows/campaign/successor-run" };
        var previous = new JsonObject
        {
            ["run"] = state.Request.Name, ["session_id"] = state.Request.SessionId, ["session"] = JsonNode.Parse(Serialize(state)),
            ["workspace_relative"] = scenario == "wrong_workspace" ? "workflows/sibling" : "workflows/campaign/successor-run",
            ["result"] = new JsonObject { ["status"] = state.Status },
            ["accepted_plan_source"] = new JsonObject { ["sessionId"] = scenario == "wrong_source" ? "another" : "original", ["revision"] = 5, ["planHash"] = hash }
        };
        if (scenario == "finished") previous["finished_utc"] = "2026-01-01";
        if (scenario == "different_observation") previous["session"]!["revision"] = 10;
        if (scenario is "adjacent_receipt" or "different_response" or "different_issued_request" or "skipped_revision")
        {
            var observed = JsonSerializer.Deserialize(Serialize(state), PlanningJsonContext.Default.PlanningSession)!;
            observed.Revision -= scenario == "skipped_revision" ? 2 : 1;
            observed.PendingCall = new() { Id = requestId, Request = new() { ClientRequestId = requestId } };
            previous["session"] = JsonNode.Parse(Serialize(observed));
            state.RequestMeasurements![0].Admission = "admitted";
            state.RequestMeasurements[0].Result = "complete";
            var request = JsonSerializer.SerializeToNode(observed.PendingCall.Request, PlanningJsonContext.Default.LLMRequest)!;
            var receipt = new JsonObject { ["text"] = "received", ["usage"] = new JsonObject { ["benchmark_usage_bounded"] = true } };
            var campaignReceipt = receipt.DeepClone();
            if (scenario == "different_response") campaignReceipt["text"] = "other";
            if (scenario == "different_issued_request") request["prompt"] = "other";
            void Resume() => ServerLiveDiagnostics.RequireSettledSuccessor(previous, observed, state, "11", request, receipt, campaignReceipt);
            if (scenario == "adjacent_receipt") Resume();
            else Assert.Throws<PlanningConflictException>(Resume);
            Assert.Throws<PlanningConflictException>(() => ServerLiveDiagnostics.RequireScopedResume(previous, state, "11", settledImport: true));
            return;
        }
        if (scenario is "settled" or "local_preview" or "preview_after_last" or "completed_retry") ServerLiveDiagnostics.RequireScopedResume(previous, state, "11", settledImport: true);
        else Assert.Throws<PlanningConflictException>(() => ServerLiveDiagnostics.RequireScopedResume(previous, state, "11", settledImport: true));
        Assert.Throws<PlanningConflictException>(() => ServerLiveDiagnostics.RequireScopedResume(previous, state, "11"));
    }

    [Theory]
    [InlineData("intact")]
    [InlineData("released")]
    [InlineData("different_wire")]
    [InlineData("different_receipt")]
    public async Task SettledLogicalRetryKeepsItsEarlierPhysicalReservation(string variant)
    {
        const string session = "retry-owner", id = "retry-owner:1:request:schema";
        var ct = TestContext.Current.CancellationToken;
        var usage = new LLMUsageBudgetSnapshot
        {
            EstimatedCostCurrency = "EUR", UncertainCalls = 1, JournaledAttempts = new Dictionary<string, LLMJournaledAttempt>
            {
                [id + ":attempt:1"] = new(20, 20, 1, 1),
                [id + ":attempt:2"] = new(20, 20, 1, 1, new(2, 1, 3, 0.1m, 0.1m, new string('a',64)))
            }
        };
        var state = new PlanningSession { Request = new() { TenantId = "benchmark", SessionId = session }, Usage = usage,
            RequestMeasurements = [new() { RequestId = id, Admission = "admitted", Result = "complete" }] };
        var records = new BenchmarkCampaignTests.Records();
        var campaign = new BenchmarkCampaign(records, "campaign");
        var request = new JsonObject { ["clientRequestId"] = id };
        var receipt = new JsonObject { ["json"] = new JsonObject(), ["usage"] = new JsonObject { ["benchmark_usage_bounded"] = true } };
        var wire = new JsonObject { ["Attempts"] = new JsonArray(new JsonObject { ["Id"] = id + ":one" },
            new JsonObject { ["Id"] = id + ":two", ["ProtocolComplete"] = true, ["UsageKnown"] = true }) };
        var serverJournal = new JsonObject { ["tenant"] = "benchmark", ["session"] = session,
            ["request_hash"] = PlanningGraphCompiler.Fingerprint(request.ToJsonString()), ["reserved_attempts"] = 2,
            ["transport"] = variant == "different_wire" ? new JsonObject() : wire.DeepClone() };
        var budget = JsonSerializer.SerializeToNode(usage, PlanningJsonContext.Default.LLMUsageBudgetSnapshot)!;
        if (variant == "released") budget["releasedBeforeDispatch"] = new JsonObject { [id + ":attempt:1"] = true };
        await campaign.SaveAsync("planning-evaluation-requests", id, request, ct);
        await campaign.SaveAsync("planning-evaluation-receipts", id, receipt, ct);
        await campaign.SaveAsync(BenchmarkHttpJournal.Collection, id, new() { ["transport"] = wire, ["cost_ceiling_eur"] = 1.01m }, ct);
        foreach (var (collection, key, value) in new[]
        {
            ("agent-planning-budgets-v11", session, budget),
            ("agent-planning-model-requests-v11", session + ":" + id, request),
            ("agent-planning-model-receipts-v11", session + ":" + id, variant == "different_receipt" ? new JsonObject() : receipt),
            ("agent-planning-model-http-v11", id, serverJournal)
        }) await records.UpsertAsync(collection, "benchmark", key, value.ToJsonString(), "test", ct);
        if (variant == "intact") await ServerLiveDiagnostics.VerifySettledExchangesAsync(campaign, state, ct);
        else await Assert.ThrowsAsync<PlanningConflictException>(() => ServerLiveDiagnostics.VerifySettledExchangesAsync(campaign, state, ct));
        Assert.Null(usage.JournaledAttempts[id + ":attempt:1"].VerifiedUsage);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("agent-planning-model-requests-v11")]
    [InlineData("agent-planning-model-http-v11")]
    [InlineData("agent-planning-model-receipts-v11")]
    [InlineData("planning-evaluation-requests")]
    [InlineData("planning-evaluation-http-attempts")]
    [InlineData("planning-evaluation-receipts")]
    public async Task SettledPreviewRequiresAbsenceFromEveryDispatchStore(string? occupiedCollection)
    {
        const string owner = "successor";
        const string preview = "successor:1:preview:schema";
        const string admitted = "successor:1:request:schema";
        var ct = TestContext.Current.CancellationToken;
        var state = new PlanningSession
        {
            Request = new() { TenantId = "benchmark", SessionId = owner },
            RequestMeasurements = [new() { RequestId = preview }, new() { RequestId = admitted, Admission = "admitted" }],
            Usage = new() { JournaledAttempts = new Dictionary<string, LLMJournaledAttempt>
            {
                [admitted + ":attempt:1"] = new(20, 20, 1, 1, new(2, 1, 3, 0.1m, 0.1m, new string('a', 64)))
            } }
        };
        var records = new BenchmarkCampaignTests.Records();
        var campaign = new BenchmarkCampaign(records, "campaign");
        await campaign.SaveAsync("planning-evaluation-receipts", admitted, new()
        {
            ["usage"] = new JsonObject { ["benchmark_usage_bounded"] = true }, ["json"] = new JsonObject()
        }, ct);
        if (occupiedCollection is null)
        {
            await ServerLiveDiagnostics.VerifySettledExchangesAsync(campaign, state, ct);
            return;
        }
        if (occupiedCollection.StartsWith("agent-", StringComparison.Ordinal))
            await records.UpsertAsync(occupiedCollection, "benchmark", owner + ":" + preview, "{}", "test", ct);
        else await campaign.SaveAsync(occupiedCollection, preview, new(), ct);
        await Assert.ThrowsAsync<PlanningConflictException>(() => ServerLiveDiagnostics.VerifySettledExchangesAsync(campaign, state, ct));
    }

    private static string Serialize(PlanningSession state) => JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
    private static PlanningSession Clone(PlanningSession state) => JsonSerializer.Deserialize(Serialize(state), PlanningJsonContext.Default.PlanningSession)!;
}
