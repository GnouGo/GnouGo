using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.AI.Core;
using GnOuGo.Agent.Server.Planning;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Integrations;
using GnOuGo.Flow.Integrations.Planning;
using GnOuGo.Flow.Planning;
using GnOuGo.KeyVault.Core.Services;

namespace GnOuGo.Agent.Server.Tests;

public sealed class PlanningHttpJournalTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void ReplaySeparatesExplorationFromAcceptedWorkAndIndependentVerification()
    {
        var state = new PlanningSession { Request = new(), ModelCalls = 4,
            Construction = new() { Compact = new(), Checkpoints =
            [
                new() { Sequence = 1, Progress = new(3, 0, null, null, 2, 0, 0) },
                new() { Sequence = 2, Progress = new(4, 0, null, null, 0, 1, 1) }
            ] }, RequestMeasurements = [] };
        foreach (var (index, signal) in new[] { "evidence_consultation", "new_selected_contract", "prerequisite_bound", "effective_correction" }.Index())
            state.RequestMeasurements.Add(new() { RequestId = "r" + index, Phase = "construction_discovery", Admission = "admitted",
                Result = "complete", Transitions = [new(index, index == 0 ? "administrative" : "new_evidence",
                    index == 0 ? 0 : 1, 0, 0, 0) { Signals = [signal] }] });
        var report = HistoricalDecisionReplay.MeasureProgress(state);
        foreach (var key in new[] { "administrativeReads", "selectedContractCalls", "prerequisiteBindingCalls",
            "acceptedExecutableContributions", "publicBindingChanges", "closedObligations", "effectiveCorrections" })
            Assert.Equal(1, report[key]?.GetValue<int>());
        Assert.Null(report["deliverableVerified"]);
        Assert.Equal("[1]", report["milestones"]!["betweenAcceptedContributions"]!.ToJsonString());
    }

    [Theory]
    [InlineData("ABABAB", true)]
    [InlineData("ABAABA", true)]
    [InlineData("ABBABB", true)]
    [InlineData("ABCABC", true)]
    [InlineData("ABCDEF", false)]
    [InlineData("ABABAB", false, "pending")]
    [InlineData("ABABAB", false, "unknown")]
    [InlineData("ABABAB", false, "new_fact")]
    [InlineData("ABABAB", false, "historical")]
    public void QualificationStopsOnlyASettledCycleAtTheCapturedTarget(string actions, bool stop, string? except = null)
    {
        var state = new PlanningSession { Request = new() { TenantId = "benchmark", Name = "run", SessionId = "session" },
            Status = PlanningStatus.Generating, Construction = new() { Compact = new() { Progress = new() { NonProductiveModelCalls = 6 } },
                Limits = new() { MaxNonProductiveModelCalls = 6 } }, StrategyAttempts = [], RequestMeasurements = [] };
        state.Request.Options["optimization_threshold_policy"] = "diagnostic-v1";
        if (except != "historical") state.Request.Options["diagnostic_progress_policy"] = "advisory-v1";
        var journal = new Dictionary<string, LLMJournaledAttempt>();
        var basis = PlanningProgress.Fingerprint(state);
        foreach (var (index, action) in actions.Index())
        {
            var id = "session:" + index;
            state.StrategyAttempts.Add(new() { ["identity"] = action.ToString(), ["requestId"] = id,
                ["usefulState"] = basis, ["repeated"] = actions[..index].Contains(action) });
            state.RequestMeasurements.Add(new() { RequestId = id, Admission = "admitted", Result = "complete",
                Transitions = [new(index, "administrative", except == "new_fact" && index == 4 ? 1 : 0, 0, 0, index + 1)] });
            journal[id + ":attempt:1"] = new(200, 30, 0.1m, 0.12m)
            { VerifiedUsage = except == "unknown" && index == 2 ? null : new(100, 10, 110, 0.025m, 0.03m, "receipt") };
        }
        state.Usage = new() { JournaledAttempts = journal };
        if (except == "pending") state.PendingCall = new() { Id = "next", Purpose = "construction_implementation", Request = new() };
        var policy = new ServerLiveDiagnostics.QualificationCancellation("run");
        Assert.Equal(stop, policy.ShouldCancel(state));
        Assert.Equal(stop, policy.Reproduction is not null);
        Assert.Equal(PlanningStatus.Generating, state.Status);
    }

    [Fact]
    public void DeckCraftReads58Through61LeaveTheUsefulBindingAt62Available()
    {
        var state = new PlanningSession { Request = new() { TenantId = "benchmark", Name = "run", SessionId = "retained" },
            Status = PlanningStatus.Generating, Construction = new() { Compact = new() { Progress = new() },
                Limits = new() { MaxNonProductiveModelCalls = 6 } }, StrategyAttempts = [], RequestMeasurements = [] };
        state.Request.Options["optimization_threshold_policy"] = "diagnostic-v1";
        state.Request.Options["diagnostic_progress_policy"] = "advisory-v1";
        var journal = new Dictionary<string, LLMJournaledAttempt>();
        state.Usage = new() { JournaledAttempts = journal };
        var policy = new ServerLiveDiagnostics.QualificationCancellation("run");
        foreach (var call in Enumerable.Range(58, 5))
        {
            var id = "retained:" + call;
            var binding = call == 62;
            var response = binding ? new JsonObject { ["binding"] = new JsonObject { ["operationIds"] = new JsonArray("chosen") } }
                : new JsonObject { ["evidenceRequests"] = new JsonArray("page:" + (call % 2)) };
            PlanningProgress.AssessAttempt(state, "construction_discovery", response, id);
            state.ModelCalls = call;
            state.Construction.Compact.Progress!.NonProductiveModelCalls = binding ? 0 : call - 55;
            state.RequestMeasurements.Add(new() { RequestId = id, Admission = "admitted", Result = "complete",
                Transitions = [new(call, binding ? "new_evidence" : "administrative", binding ? 1 : 0, 0, 0, binding ? 0 : call - 55)] });
            journal[id + ":attempt:1"] = new(200, 30, 0.1m, 0.12m) { VerifiedUsage = new(100, 10, 110, 0.025m, 0.03m, "receipt") };
            if (call == 61) Assert.Equal((2, 4), PlanningProgress.RepeatedCycle(state));
            Assert.False(policy.ShouldCancel(state));
        }
        Assert.Equal(default, PlanningProgress.RepeatedCycle(state));
        Assert.Null(policy.Reproduction);
    }

    [Theory]
    [InlineData(false, false)] [InlineData(true, false)]
    [InlineData(false, true)] [InlineData(true, true)]
    public async Task CapturedIndependentGenerationPreservesUnknownHoldAndColdRecoverySettlesOnlyOnce(bool workflow, bool streaming)
    {
        await using var host = await Host.CreateAsync(workflow, streaming ? [200, 200] : [0, 200], streaming: streaming, independent: true);
        if (streaming) host.Handler.BeforeSend = count => { host.Handler.NativeBody = NativeBody(count == 1); return Task.CompletedTask; };
        await host.OpenAsync(); var request = host.Issue();
        var response = await host.CallAsync(request);
        Assert.Equal("secret result", response.Json!["value"]!.ToString());
        var usage = await host.UsageAsync();
        Assert.Equal(2, usage.Calls);
        Assert.Single(usage.JournaledAttempts!.Values, a => a.VerifiedUsage is null);
        Assert.Single(usage.JournaledAttempts.Values, a => a.VerifiedUsage is not null);
        var before = Serialize(usage); var journal = await host.TransportAsync(request);
        Assert.Equal("abandoned; independent tool-free generation retry", journal["transport"]!["Attempts"]![0]!["RetryDecision"]!.ToString());
        Assert.Null(journal["transport"]!["Attempts"]![0]!["Status"]);
        if (streaming) Assert.NotNull(journal["transport"]!["Attempts"]![0]!["PartialBodyBase64"]);
        var exact = journal.ToJsonString();
        await host.OpenAsync();
        Assert.Equal(Serialize(response), Serialize(await host.CallAsync(request)));
        Assert.Equal(before, Serialize(await host.UsageAsync()));
        Assert.Equal(exact, (await host.TransportAsync(request)).ToJsonString());
        Assert.Equal(2, host.Handler.Bodies.Count);
    }

    [Theory]
    [InlineData(false, false)] [InlineData(true, false)]
    [InlineData(false, true)] [InlineData(true, true)]
    public async Task NativeStreamingTerminalIsRequiredForSettlementAndColdReceiptRecovery(bool workflow, bool truncated)
    {
        await using var host = await Host.CreateAsync(workflow, [200], streaming: true);
        host.Handler.NativeBody = NativeBody(truncated);
        await host.OpenAsync(); var request = host.Issue();
        if (truncated) await Assert.ThrowsAsync<LLMClientException>(() => host.CallAsync(request));
        else Assert.Equal("secret result", (await host.CallAsync(request)).Json!["value"]!.ToString());
        var before = Serialize(await host.UsageAsync());
        var journal = await host.TransportAsync(request);
        var attempt = journal["transport"]!["Attempts"]![0]!;
        if (truncated)
        {
            Assert.Null(attempt["Status"]);
            Assert.NotNull(attempt["PartialBodyBase64"]);
            Assert.All((await host.UsageAsync()).JournaledAttempts!.Values, a => Assert.Null(a.VerifiedUsage));
        }
        else
        {
            Assert.True(attempt["ProtocolComplete"]!.GetValue<bool>());
            Assert.Single((await host.UsageAsync()).JournaledAttempts!.Values, a => a.VerifiedUsage is not null);
        }
        await host.OpenAsync();
        if (truncated) await Assert.ThrowsAsync<WorkflowRuntimeException>(() => host.CallAsync(request));
        else Assert.Equal("secret result", (await host.CallAsync(request)).Json!["value"]!.ToString());
        Assert.Equal(before, Serialize(await host.UsageAsync()));
        Assert.Single(host.Handler.Bodies);
        Assert.True(JsonNode.Parse(host.Handler.Bodies[0])!["stream"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(false, false, 1)]
    [InlineData(true, true, 1)]
    [InlineData(false, true, 0)]
    [InlineData(true, true, 1, true)]
    [InlineData(false, true, 1, true)]
    public async Task WhitespaceStallKeepsPartialEvidenceAndReservationsAcrossColdReload(bool workflow, bool repeated,
        int regenerations, bool accumulated = false)
    {
        await using var host = await Host.CreateAsync(workflow, [200, 200], streaming: true, whitespaceRegenerations: regenerations);
        var padding = accumulated ? string.Concat(Enumerable.Repeat(new string(' ', 130) + "0,", 128)) : new string(' ', 4096);
        var stalled = StalledNativeBody(padding);
        host.Handler.BeforeSend = count =>
        {
            host.Handler.NativeBody = count == 1 || repeated ? stalled : NativeBody(false);
            return Task.CompletedTask;
        };
        await host.OpenAsync();
        var request = host.Issue();
        if (repeated) Assert.Equal(ErrorCodes.ModelOutputStalled,
            (await Assert.ThrowsAsync<WorkflowRuntimeException>(() => host.CallAsync(request))).Code);
        else Assert.Equal("secret result", (await host.CallAsync(request)).Json!["value"]!.ToString());
        var attempts = (await host.TransportAsync(request))["transport"]!["Attempts"]!.AsArray();
        Assert.Equal(accumulated ? 1 : 1 + regenerations, attempts.Count);
        Assert.Equal(attempts.Count, attempts.Select(a => a!["Id"]!.ToString()).Distinct().Count());
        Assert.All(attempts.Take(repeated ? attempts.Count : 1), a =>
        {
            Assert.Equal(StructuredOutputStalledException.Failure, a!["Failure"]!.ToString());
            Assert.Equal(StructuredOutputStalledException.Failure, a["TerminationStatus"]!.ToString());
            Assert.Contains(padding, Encoding.UTF8.GetString(Convert.FromBase64String(a["PartialBodyBase64"]!.ToString())));
            Assert.Null(a["AssembledBody"]);
        });
        var usage = await host.UsageAsync();
        Assert.Equal(attempts.Count, usage.JournaledAttempts!.Count);
        Assert.Equal(repeated ? 0 : 1, usage.JournaledAttempts.Values.Count(a => a.VerifiedUsage is not null));
        await host.OpenAsync();
        if (repeated) await Assert.ThrowsAsync<WorkflowRuntimeException>(() => host.CallAsync(request));
        else Assert.Equal("secret result", (await host.CallAsync(request)).Json!["value"]!.ToString());
        Assert.Equal(Serialize(usage), Serialize(await host.UsageAsync()));
        Assert.Equal(attempts.Count, host.Handler.Bodies.Count);
    }

    private static string InterruptedBody(string code) => NativeBody(true) +
        "data: {\"error\":{\"code\":\"" + code + "\"}}\n\ndata: [DONE]\n\n";

    [Fact]
    public async Task MidstreamCreditRefusalNeverResendsEvenAfterRestart()
    {
        await using var host = await Host.CreateAsync(false, [200], streaming: true);
        host.Handler.NativeBody = InterruptedBody("credit_balance_exhausted");
        await host.OpenAsync();
        var request = host.Issue();
        var failure = await Assert.ThrowsAsync<LLMClientException>(() => host.CallAsync(request));
        Assert.False(failure.Retryable);
        Assert.Equal(LLMClientFailureKind.QuotaOrBilling, failure.Kind);
        await host.OpenAsync();
        await Assert.ThrowsAsync<WorkflowRuntimeException>(() => host.CallAsync(request));
        Assert.Single(host.Handler.Bodies);
        Assert.Null(Assert.Single((await host.UsageAsync()).JournaledAttempts!).Value.VerifiedUsage);
    }

    [Fact]
    public async Task InterruptedOverloadNeedsMoneyForBothAttempts()
    {
        var parent = new LLMUsageBudgetScope(new() { MaxCalls = 8, MaxEstimatedCostUsd = .006m });
        await using var host = await Host.CreateAsync(false, [200], parent, streaming: true);
        host.Handler.NativeBody = InterruptedBody("server_is_overloaded");
        await host.OpenAsync();
        var request = host.Issue();
        var failure = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => host.CallAsync(request));
        Assert.Equal(ErrorCodes.LlmBudgetExceeded, failure.Code);
        Assert.Single(host.Handler.Bodies);
        var hold = Assert.Single((await host.UsageAsync()).JournaledAttempts!).Value;
        Assert.Null(hold.VerifiedUsage);
        Assert.True(hold.ReservedEstimatedCost > .003m);
        Assert.Single((await host.TransportAsync(request))["transport"]!["Attempts"]!.AsArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ColdOverloadRecoveryKeepsAcceptedPlanAndAppliesOneResponse(bool reissue)
    {
        await using var host = await Host.CreateAsync(false, [200, 200], streaming: true);
        host.Handler.BeforeSend = count =>
        {
            host.Handler.NativeBody = count == 1 ? InterruptedBody("server_is_overloaded") : NativeBody(false);
            return Task.CompletedTask;
        };
        host.Records.Boundary = "overload-after";
        await host.OpenAsync();
        host.Planning.Options["generator"] = new JsonObject { ["provider"] = "fixture", ["model"] = "journal-fixture" };
        var request = host.Issue();
        await Assert.ThrowsAsync<IOException>(() => host.CallAsync(request));
        var state = new PlanningSession
        {
            Request = host.Planning, ModelCalls = 1, Status = PlanningStatus.Stopped, Plan = new(), Construction = new(),
            PendingCall = new() { Id = request.ClientRequestId!, Request = request, Purpose = "construction_intent" },
            Diagnostics = [new("MODEL_DISPATCH_UNVERIFIABLE", "/", "Interrupted")],
            RequestMeasurements = [new() { RequestId = request.ClientRequestId!, RequestHash = PlanningGraphCompiler.Fingerprint(Serialize(request)),
                Admission = "admitted", Phase = "construction_intent", Result = "no_retained_completion" }]
        };
        var baseline = PlanningConstruction.Hash(state.Plan);
        Assert.True(await host.Fixture.Store.TrySaveAsync(state, null, Ct));
        var hold = Assert.Single((await host.UsageAsync()).JournaledAttempts!).Value;
        Assert.Null(hold.VerifiedUsage);
        await host.OpenAsync();
        var recovered = (await host.Fixture.Store.LoadAsync("tenant", state.Request.SessionId, Ct))!;
        var stale = (await host.Fixture.Store.LoadAsync("tenant", state.Request.SessionId, Ct))!;
        var revision = recovered.Revision;
        await PlanningModelRecovery.PrepareAsync(recovered, host.Records, new() { MaxCalls = 8 },
            new Estimator(), new TestExchangeRateProvider(), Ct, reissue);
        Assert.Equal(baseline, PlanningConstruction.Hash(recovered.Plan));
        Assert.Equal(hold, Assert.Single(recovered.Usage!.JournaledAttempts!).Value);
        recovered.Revision++;
        Assert.True(await host.Fixture.Store.TrySaveAsync(recovered, revision, Ct));
        stale.Revision++;
        Assert.False(await host.Fixture.Store.TrySaveAsync(stale, revision, Ct));
        var accepted = 0;
        var runtime = new WorkflowPlanningRuntime(new WorkflowEngine { LLMCapabilities = host.Client, LLMClient = new CampaignClient((r, _) => host.CallAsync(r)) },
            (_, _) => Task.CompletedTask);
        await PlanningModelCalls.CallAsync(recovered, runtime, "construction_intent", request.Prompt, request.StructuredOutputSchema!.AsObject(), Ct,
            received: (call, response) => { Assert.Equal("secret result", response["value"]!.GetValue<string>()); accepted++; });
        Assert.Equal(1, accepted);
        Assert.Null(recovered.PendingCall);
        Assert.Equal(2, host.Handler.Ids.Distinct().Count());
        Assert.Equal(reissue ? 2 : 1, recovered.ModelCalls);
        if (reissue) Assert.Equal(request.ClientRequestId, recovered.RequestMeasurements![^1].ReissuedFrom);
        Assert.Equal(hold, (await host.UsageAsync()).JournaledAttempts![request.ClientRequestId + ":attempt:1"]);
    }

    private static string StalledNativeBody(string? padding = null) =>
        "data: {\"id\":\"first\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"[" + (padding ?? new string(' ', 4096)) + "\"}}]}\n\n";

    private static string NativeBody(bool truncated) =>
        "data: {\"id\":\"r\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"{\\\"value\\\":\\\"secret result\\\"}\"}}]}\n\n" +
        (truncated ? "" : "data: {\"id\":\"r\",\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: {\"id\":\"r\",\"choices\":[],\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":5}}\n\ndata: [DONE]\n\n");

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task MandatoryReviewHeadroomSurvivesBothHostJournalsAndExactReceiptRecovery(bool workflow)
    {
        await using var host = await Host.CreateAsync(workflow, [500, 200]);
        await host.OpenAsync();
        var request = host.Issue(reviews: 4);
        var exact = Serialize(request);
        var response = await host.CallAsync(request);
        Assert.Equal("secret result", response.Json!["value"]!.ToString());
        Assert.Equal(2, host.Handler.Bodies.Count);
        var usage = Serialize(await host.UsageAsync());
        var journal = (await host.TransportAsync(request)).ToJsonString();
        await host.OpenAsync();
        Assert.Equal(Serialize(response), Serialize(await host.CallAsync(request)));
        Assert.Equal(exact, Serialize(request));
        Assert.Equal(usage, Serialize(await host.UsageAsync()));
        Assert.Equal(journal, (await host.TransportAsync(request)).ToJsonString());
        Assert.Equal(2, host.Handler.Bodies.Count);
        await Assert.ThrowsAsync<PlanningConflictException>(() => host.CallAsync(host.Issue(reviews: 9)));
        Assert.Equal(2, host.Handler.Bodies.Count);
        Assert.Equal(usage, Serialize(await host.UsageAsync()));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ConfirmedRetriesRetainTwoReservationsAndReplayOneVerifiedReceipt(bool workflow)
    {
        await using var host = await Host.CreateAsync(workflow, [500, 429, 200]);
        await host.OpenAsync();
        var request = host.Issue(); var exact = Serialize(request);
        host.Handler.BeforeSend = async count =>
        {
            var admitted = await host.UsageAsync();
            Assert.Equal(count, admitted.Calls); Assert.Equal(count, admitted.JournaledAttempts!.Count);
            var pending = (await host.TransportAsync(request))["transport"]!["Attempts"]!.AsArray();
            Assert.Equal(count, pending.Count); Assert.Null(pending[^1]!["Status"]);
        };
        var result = await host.CallAsync(request);
        Assert.Equal("secret result", result.Json!["value"]!.ToString());
        Assert.Equal(3, host.Handler.Bodies.Count);
        Assert.Single(host.Handler.Bodies.Distinct(StringComparer.Ordinal));
        Assert.Equal(3, host.Handler.Ids.Distinct(StringComparer.Ordinal).Count());
        var usage = await host.UsageAsync();
        var attempts = usage.JournaledAttempts!.Values.ToArray();
        Assert.Equal(3, usage.Calls); Assert.Equal(3, attempts.Length);
        Assert.Equal(2, attempts.Count(a => a.VerifiedUsage is null));
        var verified = Assert.Single(attempts, a => a.VerifiedUsage is not null).VerifiedUsage!;
        Assert.Equal(10, verified.InputTokens); Assert.Equal(5, verified.OutputTokens);
        Assert.Equal(attempts.Where(a => a.VerifiedUsage is null).Sum(a => (long)a.InputTokenCeiling) + 10, usage.InputTokens);
        Assert.Equal(attempts.Where(a => a.VerifiedUsage is null).Sum(a => (long)a.OutputTokenCeiling) + 5, usage.OutputTokens);
        Assert.Equal(usage.InputTokens + usage.OutputTokens, usage.TotalTokens);
        Assert.Equal(usage.TotalTokens * Estimator.TokenCost, usage.EstimatedCost);
        Assert.Equal(3, result.Usage!["transport_attempts"]!.GetValue<int>());
        Assert.Equal(2, result.Usage["unknown_attempts"]!.GetValue<int>());
        var journal = await host.TransportAsync(request);
        Assert.Equal(new[] { 500, 429, 200 }, journal["transport"]!["Attempts"]!.AsArray().Select(a => a!["Status"]!.GetValue<int>()));
        Assert.Null(await host.Fixture.Records.GetAsync(host.HttpCollection, "other-tenant", request.ClientRequestId!, "test", Ct));

        await host.OpenAsync();
        var replay = await host.CallAsync(request);
        Assert.Equal(Serialize(result), Serialize(replay));
        Assert.Equal(Serialize(usage), Serialize(await host.UsageAsync()));
        Assert.Equal(exact, Serialize(request)); Assert.Equal(3, host.Handler.Bodies.Count);
        await host.CloseAsync();
        foreach (var path in host.Fixture.GetPhysicalFiles())
        {
            var contents = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(path, Ct));
            Assert.DoesNotContain("secret intent", contents); Assert.DoesNotContain("secret result", contents);
        }
    }

    [Theory]
    [InlineData(false, "http-before")] [InlineData(true, "http-before")]
    [InlineData(false, "http-after")] [InlineData(true, "http-after")]
    [InlineData(false, "receipt")] [InlineData(true, "receipt")]
    public async Task InterruptedPersistenceOnlyRecoversADurableResponseWithoutResending(bool workflow, string boundary)
    {
        await using var host = await Host.CreateAsync(workflow, [200]);
        host.Records.Boundary = boundary;
        await host.OpenAsync(); var request = host.Issue(); var exact = Serialize(request);
        await Assert.ThrowsAsync<IOException>(() => host.CallAsync(request));
        Assert.True(host.Records.Interrupted); Assert.Single(host.Handler.Bodies);
        var before = await host.UsageAsync(); Assert.Equal(1, before.Calls);
        var journal = await host.TransportAsync(request);
        if (boundary == "http-before") Assert.Null(journal["transport"]!["Attempts"]![0]!["Status"]);
        else
        {
            Assert.Equal(200, journal["transport"]!["Attempts"]![0]!["Status"]!.GetValue<int>());
            // A saved success remains recoverable after the captured dispatch deadline.
            journal["deadline_utc"] = DateTimeOffset.UtcNow.AddMinutes(-1);
            await host.Fixture.Records.UpsertAsync(host.HttpCollection, "tenant", request.ClientRequestId!, journal.ToJsonString(), "test", Ct);
            host.DeploymentUnavailable = true;
        }
        await host.OpenAsync();
        if (boundary == "http-before")
        {
            var error = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => host.CallAsync(request));
            Assert.Equal(ErrorCodes.LlmBudgetUnverifiable, error.Code);
            Assert.Equal(Serialize(before), Serialize(await host.UsageAsync()));
        }
        else
        {
            var recovered = await host.CallAsync(request);
            Assert.Equal("secret result", recovered.Json!["value"]!.ToString());
            var after = await host.UsageAsync(); Assert.Equal(1, after.Calls);
            Assert.Equal(15, after.TotalTokens); Assert.NotNull(Assert.Single(after.JournaledAttempts!).Value.VerifiedUsage);
            Assert.Equal(Serialize(recovered), Serialize(await host.CallAsync(request)));
            Assert.Equal(Serialize(after), Serialize(await host.UsageAsync()));
        }
        Assert.Equal(exact, Serialize(request)); Assert.Single(host.Handler.Bodies);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task MissingHttpOutcomeRetainsItsReservationAndCannotReplay(bool workflow)
    {
        await using var host = await Host.CreateAsync(workflow, [0]);
        await host.OpenAsync(); var request = host.Issue();
        await Assert.ThrowsAsync<LLMClientException>(() => host.CallAsync(request));
        var usage = await host.UsageAsync(); Assert.Equal(1, usage.Calls);
        Assert.Null(Assert.Single(usage.JournaledAttempts!).Value.VerifiedUsage);
        await host.OpenAsync();
        var stopped = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => host.CallAsync(request));
        Assert.Equal(ErrorCodes.LlmBudgetUnverifiable, stopped.Code);
        Assert.Equal(Serialize(usage), Serialize(await host.UsageAsync())); Assert.Single(host.Handler.Bodies);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ParentHeadroomPreventsASecondAttemptWithoutChargingAReview(bool workflow)
    {
        var parent = new LLMUsageBudgetScope(new() { MaxCalls = 2 });
        await using var host = await Host.CreateAsync(workflow, [500, 200], parent);
        await host.OpenAsync(); var request = host.Issue(reviews: 1);
        var error = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => host.CallAsync(request));
        Assert.Equal(ErrorCodes.LlmBudgetExceeded, error.Code);
        Assert.Single(host.Handler.Bodies);
        Assert.Equal(1, parent.Snapshot.Calls); Assert.Equal(1, (await host.UsageAsync()).Calls);
        Assert.Null(Assert.Single(parent.Snapshot.JournaledAttempts!).Value.VerifiedUsage);
        Assert.Equal(parent.Snapshot.TotalTokens, (await host.UsageAsync()).TotalTokens);
        var retained = await host.TransportAsync(request);
        Assert.Equal(1, retained["reserved_attempts"]!.GetValue<int>());
        Assert.Equal(500, Assert.Single(retained["transport"]!["Attempts"]!.AsArray())!["Status"]!.GetValue<int>());
        await host.OpenAsync();
        await Assert.ThrowsAsync<WorkflowRuntimeException>(() => host.CallAsync(request));
        Assert.Single(host.Handler.Bodies); Assert.Equal(1, parent.Snapshot.Calls);
        Assert.True(JsonNode.DeepEquals(retained, await host.TransportAsync(request)));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ThreeConfirmedFailuresRemainUnknownAndTerminalAcrossRestart(bool workflow)
    {
        await using var host = await Host.CreateAsync(workflow, [500, 502, 503]);
        await host.OpenAsync(); var request = host.Issue();
        await Assert.ThrowsAsync<LLMClientException>(() => host.CallAsync(request));
        var usage = await host.UsageAsync(); Assert.Equal(3, usage.Calls);
        Assert.All(usage.JournaledAttempts!.Values, attempt => Assert.Null(attempt.VerifiedUsage));
        await host.OpenAsync();
        await Assert.ThrowsAsync<LLMClientException>(() => host.CallAsync(request));
        Assert.Equal(3, host.Handler.Bodies.Count); Assert.Equal(Serialize(usage), Serialize(await host.UsageAsync()));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    public async Task CampaignContinuationUsesCompletedRetryOnceAndRestoresBothLedgers(bool whitespace, bool overload, bool reissue)
    {
        await using var host = await Host.CreateAsync(false, [whitespace || overload ? 200 : 500, 200, 200], streaming: true,
            whitespaceRegenerations: whitespace ? 1 : null);
        host.Handler.BeforeSend = count =>
        {
            host.Handler.NativeBody = count == 1 && overload ? InterruptedBody("server_is_overloaded") :
                whitespace && count == 1 ? StalledNativeBody() : NativeBody(truncated: false);
            return Task.CompletedTask;
        };
        await host.OpenAsync();
        host.Planning.TenantId = "benchmark";
        host.Planning.Options["generator"] = new JsonObject { ["provider"] = "fixture", ["model"] = "journal-fixture" };
        var state = new PlanningSession { Request = host.Planning, Status = PlanningStatus.Generating, Construction = new() };
        const string purpose = "construction_intent";
        const decimal httpHold = .001m;
        const decimal measured = .0001m;
        var campaign = new BenchmarkCampaign(host.Fixture.Records, "retry-continuation");
        await campaign.SaveAsync("planning-evaluation-session-policy", state.Request.SessionId,
            new() { ["diagnostic_funding"] = new JsonObject() }, Ct);
        var policy = new JsonObject
        {
            ["version"] = 2, ["allow_http_recovery"] = true, ["execution_verification_reserve_eur"] = 8.75m,
            ["effective_retry_policy"] = new JsonObject { ["MaxAttempts"] = 3 },
            ["max_total_tokens"] = 15_000_000L, ["review_token_headroom"] = 0L,
            ["deadline_utc"] = DateTimeOffset.UtcNow.AddMinutes(5).ToString("O")
        };
        if (whitespace || overload) policy["planning_transport_policy"] = host.Planning.Options[PlanningTransportPolicies.OptionName]!.DeepClone();
        var schema = JsonNode.Parse("""{"type":"object","properties":{"value":{"type":"string"}},"required":["value"],"additionalProperties":false}""")!.AsObject();
        var accepted = new List<string>();
        var estimator = new Estimator();
        var budget = new LLMUsageBudgetScope(new() { MaxCalls = 8, MaxEstimatedCost = new(50m, "EUR") },
            sink: new PlanningBudgetSink(host.Fixture.Records, "benchmark", state.Request.SessionId),
            exchangeRateProvider: new TestExchangeRateProvider());

        PlanningModelJournal OpenJournal(PlanningSession session, LLMUsageBudgetScope usage)
        {
            var client = new CampaignClient(async (request, ct) =>
            {
                var journal = new BenchmarkHttpJournal(campaign, request.ClientRequestId!, 32768, request.MaxTokens!.Value, httpHold,
                    effectiveTransportPolicy: policy, activePlanning: session);
                if (session.RequestMeasurements?.SingleOrDefault(r => r.RequestId == request.ClientRequestId)?.ReissuedFrom is { } predecessor)
                    await campaign.RecordGenerationReissueAsync(session, request, predecessor, ct);
                return await campaign.CallAsync(request, async token =>
                {
                    await campaign.RequireRetainedApplicationHoldsAsync(0m, token, requireComplete: true,
                        activeState: session, activeRequest: request);
                    await journal.PrepareAsync(token);
                    await journal.VerifyFirstPlanningCostAsync(token);
                }, async token =>
                {
                    using var combined = LLMHttpRetryContext.RequireAdditionalJournal(journal);
                    var response = await host.Client.CallAsync(request, token);
                    response.Usage = await journal.CompleteAsync(new() { ["input_tokens"] = 10L, ["output_tokens"] = 5L,
                        ["total_tokens"] = 15L, ["benchmark_cost_eur"] = measured }, CancellationToken.None);
                    return response;
                }, ct, allowHttpRecovery: true, planningOwner: session);
            });
            return new(client, host.Fixture, host.Records, "benchmark", session.Request.SessionId, usage, estimator,
                session.Request.Generation, capabilities: host.Client, planning: session.Request);
        }

        async Task<LLMRequest> AdvanceAsync(PlanningModelJournal journal, string prompt)
        {
            LLMRequest? issued = null;
            var runtime = new WorkflowPlanningRuntime(new WorkflowEngine { LLMClient = journal, LLMCapabilities = host.Client },
                (_, _) => Task.CompletedTask);
            await PlanningModelCalls.CallAsync(state, runtime, purpose, prompt, schema, Ct, received: (call, result) =>
            {
                issued = call.Request;
                accepted.Add(result["value"]!.GetValue<string>());
            });
            return Assert.IsType<LLMRequest>(issued);
        }

        if (reissue)
        {
            host.Records.Boundary = "overload-after";
            await Assert.ThrowsAsync<IOException>(() => AdvanceAsync(OpenJournal(state, budget), "first"));
            state.Status = PlanningStatus.Stopped;
            state.Diagnostics = [new("MODEL_DISPATCH_UNVERIFIABLE", "/", "Interrupted")];
            state.Usage = budget.Snapshot;
            var predecessor = state.PendingCall!.Id;
            var originalHold = Assert.Single(state.Usage.JournaledAttempts!).Value;
            Assert.Empty(accepted);
            Assert.True(await campaign.HasUncertainRequestAsync(Ct));
            Assert.False(await campaign.HasOtherInterruptedRequestAsync(state, Ct));
            await ServerLiveDiagnostics.VerifyPreviousExchangesAsync(campaign, state, predecessor, Ct);
            var uncovered = originalHold.ReservedEstimatedCost - httpHold;
            Assert.Equal(uncovered, await campaign.RequireRetainedApplicationHoldsAsync(0, Ct, true, state, state.PendingCall.Request));
            await PlanningModelRecovery.PrepareAsync(state, host.Records, budget.Limits, estimator, new TestExchangeRateProvider(), Ct,
                reissueInterrupted: true);
            var successor = await AdvanceAsync(OpenJournal(state, budget), "reissued at the current scope");
            Assert.Single(accepted);
            Assert.Equal(2, host.Handler.Bodies.Count);
            Assert.True(successor.DisableTransportRetries);
            Assert.Equal(predecessor, state.RequestMeasurements![^1].ReissuedFrom);
            Assert.False(await campaign.HasUncertainRequestAsync(Ct));
            Assert.Equal(uncovered, await campaign.RetainedApplicationReservationsAsync(Ct));
            Assert.Equal(originalHold, budget.Snapshot.JournaledAttempts![predecessor + ":attempt:1"]);
            var closure = await campaign.LoadAsync("planning-evaluation-closures", predecessor, Ct);
            Assert.Equal(successor.ClientRequestId, closure!["successor"]!.ToString());
            var later = state.Request.SessionId + ":later";
            var laterBudget = JsonSerializer.SerializeToNode(budget.Snapshot, PlanningJsonContext.Default.LLMUsageBudgetSnapshot)!.AsObject();
            laterBudget["journaledAttempts"]![later + ":attempt:1"] = laterBudget["journaledAttempts"]![predecessor + ":attempt:1"]!.DeepClone();
            laterBudget["uncertainCalls"] = 2;
            var sibling = Assert.Single(await campaign.InspectAccountedSiblingReservationsAsync(state.Request.SessionId, later, laterBudget, Ct));
            Assert.True(JsonNode.DeepEquals(closure["evidence"], sibling!["reissued_generation_evidence"]));
            Assert.Null(sibling["uncovered_application_reservation_eur"]);
            return;
        }

        var first = await AdvanceAsync(OpenJournal(state, budget), "first");
        Assert.Equal(1, state.ModelCalls);
        Assert.Null(state.PendingCall);
        Assert.Single(accepted);
        Assert.Equal(2, host.Handler.Bodies.Count);
        var held = Assert.Single(budget.Snapshot.JournaledAttempts!.Values, attempt => attempt.VerifiedUsage is null);
        var difference = held.ReservedEstimatedCost - httpHold;
        Assert.True(difference > 0);
        Assert.Equal(difference, await campaign.RetainedApplicationReservationsAsync(Ct));
        var accounted = await BenchmarkHttpJournal.AccountingAsync(campaign, ct: Ct);
        Assert.Equal(httpHold, accounted["reserved_cost_eur"]!.GetValue<decimal>());
        Assert.Equal(measured, accounted["known_cost_eur"]!.GetValue<decimal>());

        Assert.True(await host.Fixture.Store.TrySaveAsync(state, null, Ct));
        state = (await host.Fixture.Store.LoadAsync("benchmark", state.Request.SessionId, Ct))!;
        var savedBudget = (await host.Fixture.Records.GetAsync(PlanningBudgetSink.Collection, "benchmark", state.Request.SessionId, "test", Ct))!;
        budget = new LLMUsageBudgetScope(budget.Limits,
            JsonSerializer.Deserialize(savedBudget.Value, PlanningJsonContext.Default.LLMUsageBudgetSnapshot),
            sink: new PlanningBudgetSink(host.Fixture.Records, "benchmark", state.Request.SessionId),
            exchangeRateProvider: new TestExchangeRateProvider());
        campaign = new BenchmarkCampaign(host.Fixture.Records, campaign.Id);
        Assert.Equal(difference, await campaign.RetainedApplicationReservationsAsync(Ct));
        var reopened = OpenJournal(state, budget);
        Assert.Equal("secret result", (await reopened.CallAsync(first, Ct)).Json!["value"]!.GetValue<string>());
        Assert.Single(accepted);
        Assert.Equal(2, host.Handler.Bodies.Count);

        await AdvanceAsync(reopened, "next");
        Assert.Equal(2, state.ModelCalls);
        Assert.Equal(new[] { "secret result", "secret result" }, accepted);
        Assert.Equal(3, host.Handler.Bodies.Count);
        Assert.Equal(3, budget.Snapshot.Calls);
        Assert.Equal(difference, await campaign.RetainedApplicationReservationsAsync(Ct));
        var after = await BenchmarkHttpJournal.AccountingAsync(campaign, ct: Ct);
        Assert.Equal(httpHold, after["reserved_cost_eur"]!.GetValue<decimal>());
        Assert.Equal(2 * measured, after["known_cost_eur"]!.GetValue<decimal>());

        var third = PlanningModelCalls.PrepareRequest(state, purpose, "over available funding", schema);
        state.PendingCall = new() { Id = third.ClientRequestId!, Purpose = purpose, Request = third };
        var allowanceBeforeDifference = 50m - 8.75m - httpHold - 2 * measured;
        var unaffordable = new BenchmarkHttpJournal(campaign, third.ClientRequestId!, 32768, third.MaxTokens!.Value,
            allowanceBeforeDifference, effectiveTransportPolicy: policy, activePlanning: state);
        await unaffordable.PrepareAsync(Ct);
        var refusal = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => unaffordable.VerifyFirstPlanningCostAsync(Ct));
        Assert.Equal(ErrorCodes.LlmBudgetExceeded, refusal.Code);
        Assert.Equal(difference, refusal.Details!["retained_external_reservations_eur"]!.GetValue<decimal>());

        var damaged = (await campaign.LoadAsync(BenchmarkHttpJournal.Collection, first.ClientRequestId!, Ct))!;
        damaged["transport"]!["Attempts"]![1]!["ProtocolComplete"] = false;
        await campaign.SaveAsync(BenchmarkHttpJournal.Collection, first.ClientRequestId!, damaged, Ct);
        var unverifiable = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => campaign.RetainedApplicationReservationsAsync(Ct));
        Assert.Equal(ErrorCodes.LlmBudgetUnverifiable, unverifiable.Code);
        if (whitespace || overload)
        {
            // Even two matching journals cannot establish a regeneration without the interrupted response evidence.
            damaged["transport"]!["Attempts"]![1]!["ProtocolComplete"] = true;
            damaged["transport"]!["Attempts"]![0]!["PartialBodyBase64"] = Convert.ToBase64String("different interrupted bytes"u8);
            var original = (await host.Fixture.Records.GetAsync("agent-planning-model-http-v11", "benchmark", first.ClientRequestId!, "test", Ct))!;
            var server = JsonNode.Parse(original.Value)!.AsObject();
            server["transport"] = damaged["transport"]!.DeepClone();
            await host.Fixture.Records.UpsertAsync(original.Collection, original.TenantId, original.Key, server.ToJsonString(), "test", Ct);
            await campaign.SaveAsync(BenchmarkHttpJournal.Collection, first.ClientRequestId!, damaged, Ct);
            var mismatch = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => campaign.RetainedApplicationReservationsAsync(Ct));
            Assert.Equal(ErrorCodes.LlmBudgetUnverifiable, mismatch.Code);
            Assert.Equal(3, host.Handler.Bodies.Count);
        }
    }

    private sealed class CampaignClient(Func<LLMRequest, CancellationToken, Task<LLMResponse>> call) : ILLMClient
    {
        public Task<LLMResponse> CallAsync(LLMRequest request, CancellationToken ct) => call(request, ct);
    }

    private sealed class MeteredClient(Func<LLMRequest, Func<CancellationToken, Task>, CancellationToken, Task<LLMResponse>> call)
        : IPlanningFirstAttemptAdmission
    {
        public Task<LLMResponse> CallAsync(LLMRequest request, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected dispatch outside first admission.");
        public Task<LLMResponse> CallWithAdmissionAsync(LLMRequest request, Func<CancellationToken, Task> reserve, CancellationToken ct)
            => call(request, reserve, ct);
    }

    [Theory]
    [InlineData("supplement_spending_limit")]
    [InlineData("execution_verification_reserve")]
    [InlineData("campaign_spending_limit")]
    [InlineData("interrupted")]
    [InlineData("committed")]
    [InlineData("duplicate")]
    [InlineData("accepted")]
    public async Task CampaignFirstAdmissionPrecedesApplicationJournalAndPreservesCrashBarriers(string outcome)
    {
        await using var host = await Host.CreateAsync(false, [200]);
        await host.OpenAsync();
        host.Planning.TenantId = "benchmark";
        var campaign = new BenchmarkCampaign(host.Fixture.Records, "first-admission");
        if (outcome == "supplement_spending_limit")
        {
            await campaign.ExtendBudgetAsync(50m, 60m, "new-grant", Ct);
            await campaign.LimitToSupplementAsync("new-grant", Ct);
        }
        var request = host.Issue();
        var budget = new LLMUsageBudgetScope(new() { MaxCalls = 8, MaxEstimatedCostUsd = 100m },
            sink: new PlanningBudgetSink(host.Fixture.Records, "benchmark", host.Planning.SessionId));
        var policy = new JsonObject { ["execution_verification_reserve_eur"] = 8.75m };
        var journal = new BenchmarkHttpJournal(campaign, request.ClientRequestId!, 4096, 128,
            outcome == "execution_verification_reserve" ? 42m : 2m,
            reviewCostHeadroom: outcome == "campaign_spending_limit" ? 49m : 0m, effectiveTransportPolicy: policy);
        var client = new MeteredClient(async (issued, commit, token) =>
            await campaign.CallAsync(issued, async preflight =>
            {
                await journal.PrepareAsync(preflight);
                await journal.VerifyFirstPlanningCostAsync(preflight);
                if (outcome == "interrupted") throw new IOException();
                await commit(preflight);
                if (outcome == "duplicate") await commit(preflight);
                if (outcome == "committed") throw new IOException();
            }, async dispatch =>
            {
                Assert.Single(budget.Snapshot.JournaledAttempts!);
                using var both = LLMHttpRetryContext.RequireAdditionalJournal(journal);
                return await host.Client.CallAsync(issued, dispatch);
            }, token));
        PlanningModelJournal Open() => new(client, host.Fixture, host.Records, "benchmark", host.Planning.SessionId,
            budget, new Estimator(), host.Planning.Generation, capabilities: host.Client, planning: host.Planning);
        if (outcome == "accepted")
        {
            var result = await Open().CallAsync(request, Ct);
            Assert.Equal(Serialize(result), Serialize(await Open().CallAsync(request, Ct)));
            Assert.Single(host.Handler.Bodies);
            Assert.NotNull(Assert.Single(budget.Snapshot.JournaledAttempts!).Value.VerifiedUsage);
            return;
        }
        if (outcome is "interrupted" or "committed")
            await Assert.ThrowsAsync<IOException>(() => Open().CallAsync(request, Ct));
        else if (outcome == "duplicate")
            await Assert.ThrowsAsync<PlanningConflictException>(() => Open().CallAsync(request, Ct));
        else
        {
            var error = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => Open().CallAsync(request, Ct));
            Assert.Equal(outcome, error.Details!["reason"]!.ToString());
            Assert.Equal("not_started", error.Details["dispatch_status"]!.ToString());
        }
        var held = outcome is "committed" or "duplicate";
        var transport = await host.Fixture.Records.GetAsync(PlanningModelJournal.HttpCollection, "benchmark", request.ClientRequestId!, "test", Ct);
        Assert.Equal(held, transport is not null);
        Assert.Empty((await journal.LoadAsync(Ct))!.Attempts);
        Assert.Null(await campaign.LoadAsync("planning-evaluation-requests", request.ClientRequestId!, Ct));
        await Assert.ThrowsAsync<WorkflowRuntimeException>(() => Open().CallAsync(request, Ct));
        Assert.Empty(host.Handler.Bodies);
        Assert.Equal(held ? 1 : 0, budget.Snapshot.JournaledAttempts?.Count ?? 0);
    }

    private sealed class DispatchWitness(bool confirmed) : IPlanningPreDispatchEvidence
    {
        public Task<bool> IsUnsentAsync(PlanningRequest owner, LLMRequest issued, CancellationToken ct) => Task.FromResult(confirmed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedBeforeFirstSendRequiresIndependentEvidenceAndReusesOriginalReservation(bool confirmed)
    {
        await using var host = await Host.CreateAsync(false, [200], independent: true);
        await host.OpenAsync();
        var request = host.Issue();
        var budget = new LLMUsageBudgetScope(new() { MaxCalls = 4 });
        var deadline = DateTimeOffset.UtcNow.AddMinutes(2);
        PlanningHttpModelJournal Journal(IPlanningPreDispatchEvidence? witness) => new(host.Records, budget, host.Planning, request,
            new Estimator(), "cold-before-send", "test", deadline, preDispatchEvidence: witness);
        await Assert.ThrowsAsync<OperationCanceledException>(() => Journal(null).CallAsync(
            new CampaignClient((_, _) => throw new OperationCanceledException()), true, Ct));
        Assert.Empty(host.Handler.Bodies);
        if (confirmed)
        {
            var result = await Journal(new DispatchWitness(true)).CallAsync(host.Client, false, Ct);
            Assert.NotNull(result.Usage);
            Assert.Single(host.Handler.Bodies);
            Assert.NotNull(Assert.Single(budget.Snapshot.JournaledAttempts!).Value.VerifiedUsage);
        }
        else
        {
            var error = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => Journal(new DispatchWitness(false)).CallAsync(host.Client, false, Ct));
            Assert.Equal(ErrorCodes.LlmBudgetUnverifiable, error.Code);
            Assert.Empty(host.Handler.Bodies);
            Assert.Null(Assert.Single(budget.Snapshot.JournaledAttempts!).Value.VerifiedUsage);
        }
        Assert.Equal(1, budget.Snapshot.Calls);
    }

    [Fact]
    public async Task ExpiredDispatchDeadlineDoesNotReserveOrSend()
    {
        await using var host = await Host.CreateAsync(false, [200]);
        await host.OpenAsync(); var request = host.Issue();
        var budget = new LLMUsageBudgetScope(new() { MaxCalls = 4 });
        var journal = new PlanningHttpModelJournal(host.Records, budget, host.Planning, request, new Estimator(),
            "deadline-test", "test", DateTimeOffset.UtcNow.AddSeconds(-1));
        var error = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => journal.CallAsync(host.Client, true, Ct));
        Assert.Equal(ErrorCodes.LlmBudgetExceeded, error.Code); Assert.Equal(0, budget.Snapshot.Calls);
        Assert.Empty(host.Handler.Bodies);
        Assert.Null(await host.Fixture.Records.GetAsync("deadline-test", "tenant", request.ClientRequestId!, "test", Ct));
    }

    [Theory]
    [InlineData("receipt")] [InlineData("http-after")] [InlineData("http-before")]
    public async Task ServerRecoveryKeepsLogicalIdentityAndPhysicalAccountingSeparate(string boundary)
    {
        await using var host = await Host.CreateAsync(false, [500, 200]);
        host.Records.Boundary = boundary;
        await host.OpenAsync(); var request = host.Issue(); var exact = Serialize(request);
        await Assert.ThrowsAsync<IOException>(() => host.CallAsync(request));
        var usage = await host.UsageAsync(); Assert.Equal(2, usage.Calls);
        var state = new PlanningSession
        {
            Request = host.Planning, Construction = new(), Status = PlanningStatus.Stopped,
            ModelCalls = 1, ReplanAttempts = 2, ActiveMilliseconds = 123,
            PendingCall = new() { Id = request.ClientRequestId!, Purpose = "construction_intent", Request = request }
        };
        var limits = new LLMUsageBudgetLimits { MaxCalls = 8, MaxEstimatedCostUsd = 100m };
        if (boundary == "http-before")
        {
            var stopped = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => PlanningModelRecovery.PrepareAsync(state,
                host.Fixture.Records, limits, new Estimator(), new TestExchangeRateProvider(), Ct));
            Assert.Equal(ErrorCodes.LlmBudgetUnverifiable, stopped.Code); Assert.Equal(PlanningStatus.Stopped, state.Status);
        }
        else
        {
            await PlanningModelRecovery.PrepareAsync(state, host.Fixture.Records, limits, new Estimator(), new TestExchangeRateProvider(), Ct);
            Assert.Equal(PlanningStatus.Generating, state.Status);
            Assert.Equal(Serialize(usage), Serialize(state.Usage!));
            await host.OpenAsync(); await host.CallAsync(request);
            await PlanningModelRecovery.PrepareAsync(state = new()
            {
                Request = host.Planning, Construction = new(), Status = PlanningStatus.Stopped,
                ModelCalls = 1, ReplanAttempts = 2, ActiveMilliseconds = 123, Usage = usage,
                PendingCall = new() { Id = request.ClientRequestId!, Purpose = "construction_intent", Request = request }
            }, host.Fixture.Records, limits, new Estimator(), new TestExchangeRateProvider(), Ct);
            Assert.Equal(2, state.Usage!.Calls);
        }
        Assert.Equal(1, state.ModelCalls); Assert.Equal(2, state.ReplanAttempts); Assert.Equal(123, state.ActiveMilliseconds);
        Assert.Equal(request.ClientRequestId, state.PendingCall!.Id); Assert.Equal(exact, Serialize(state.PendingCall.Request));
        Assert.Equal(2, host.Handler.Bodies.Count);
    }

    [Fact]
    public async Task WorkflowReopenSettlesSavedSuccessBeforeExpiredPlanningAdmissionAndRestoresParentOnFailure()
    {
        var parent = new LLMUsageBudgetScope(new() { MaxCalls = 8 });
        await using var host = await Host.CreateAsync(true, [200], parent);
        await host.OpenAsync(); var request = host.Issue();
        await host.SavePendingAsync(request, 0);
        host.Records.Boundary = "http-after";
        await Assert.ThrowsAsync<IOException>(() => host.CallAsync(request));
        const double elapsed = 18_000_001;
        await host.SavePendingAsync(request, elapsed);
        host.Records.Boundary = "receipt"; host.Records.Interrupted = false; host.DeploymentUnavailable = true;
        await Assert.ThrowsAsync<IOException>(() => host.OpenAsync());
        Assert.Same(parent, host.LastContext!.LLMUsageBudget);
        Assert.Equal(1, parent.Snapshot.Calls); Assert.Equal(15, parent.Snapshot.TotalTokens);
        await host.OpenAsync();
        Assert.True(host.ActiveMilliseconds >= elapsed);
        Assert.Equal(15, (await host.UsageAsync()).TotalTokens);
        Assert.Equal("secret result", (await host.CallAsync(request)).Json!["value"]!.ToString());
        Assert.Single(host.Handler.Bodies); Assert.Equal(1, parent.Snapshot.Calls);
    }

    private static string Serialize(LLMRequest value) => JsonSerializer.Serialize(value, PlanningJsonContext.Default.LLMRequest);
    private static string Serialize(LLMResponse value) => JsonSerializer.Serialize(value, PlanningJsonContext.Default.LLMResponse);
    private static string Serialize(LLMUsageBudgetSnapshot value) => JsonSerializer.Serialize(value, PlanningJsonContext.Default.LLMUsageBudgetSnapshot);

    private sealed class Host : IAsyncDisposable
    {
        internal readonly PlanningPersistenceTests.StoreFixture Fixture;
        internal readonly InterruptingRecords Records;
        internal readonly Handler Handler;
        internal readonly RoutingLLMClientAdapter Client;
        internal PlanningRequest Planning = null!;
        internal bool DeploymentUnavailable;
        internal StepExecutionContext? LastContext;
        internal double ActiveMilliseconds => _runtime!.Session.ActiveMilliseconds;
        private readonly bool _workflow;
        private readonly HttpClient _http;
        private readonly PlanningSession _initial;
        private readonly LLMUsageBudgetScope? _parent;
        private IPlanningRuntimeSession? _runtime;
        private PlanningModelJournal? _model;
        private string BudgetCollection => _workflow ? "flow-planning-budgets-v11" : PlanningBudgetSink.Collection;
        internal string HttpCollection => _workflow ? "flow-planning-model-http-v11" : PlanningModelJournal.HttpCollection;

        private Host(PlanningPersistenceTests.StoreFixture fixture, bool workflow, int[] statuses, LLMUsageBudgetScope? parent, bool streaming, bool independent, int? whitespaceRegenerations)
        {
            Fixture = fixture; Records = new(fixture.Records); _workflow = workflow; _parent = parent;
            Handler = new(statuses); _http = new(Handler);
            Client = new(new RoutingLLMClient(_http, new LLMOptions
            {
                DefaultProvider = "fixture", DefaultModel = "journal-fixture",
                Models = { ["fixture"] = new() { Type = "openai", Url = "https://example.invalid/v1/chat/completions",
                    RequestPolicy = new() { StreamingMode = streaming ? LLMStreamingMode.Streaming : LLMStreamingMode.NonStreaming,
                        StreamingSupport = new() { [LLMTransportResolver.ChatCompletions] = true } } } },
                ModelOverrides = { ["openai/journal-fixture"] = new() { Id = "journal-fixture", ProviderType = "openai",
                    MaxInputTokens = 128000, MaxOutputTokens = 65536, ContextWindowTokens = 200000,
                    Capabilities = new() { SupportsStreaming = true, SupportsStructuredOutput = true, SupportsReasoningEffort = true, SupportedReasoningEfforts = ["medium"] } } }
            }));
            var policy = new PlanningConstructionPhasePolicy
            {
                Navigation = new() { TargetInputTokens = 2048, MaxInputTokens = 4096, OutputTokens = 128 },
                Draft = new() { TargetInputTokens = 2048, MaxInputTokens = 4096, OutputTokens = 128 },
                Review = new() { TargetInputTokens = 2048, MaxInputTokens = 4096, OutputTokens = 64 }
            };
            _initial = new() { Construction = new() { Limits = new() { PhasePolicy = policy } }, Request = new()
            {
                TenantId = "tenant", SessionId = "http-session", Prompt = "secret intent", MaxModelCalls = 8,
                Generation = new() { MaxInputTokensPerRequest = 4096, MaxOutputTokens = 128 },
                Options = new() { ["llm_budget"] = new JsonObject { ["max_calls"] = 8, ["max_estimated_cost"] = new JsonObject { ["amount"] = 100m, ["currency"] = "USD" } },
                    ["construction_limits"] = JsonSerializer.SerializeToNode(new PlanningConstructionOptions { PhasePolicy = policy }, PlanningJsonContext.Default.PlanningConstructionOptions) }
            } };
            PlanningTransportPolicies.Capture(_initial.Request, new() { Version = independent ? 2 : 1, MaxUncertainRetries = independent ? 1 : 0,
                IndependentGenerationMaxElapsedMilliseconds = independent ? 10_000 : null, MaxStructuralWhitespaceRegenerations = whitespaceRegenerations,
                BaseDelayMilliseconds = 1, MaxDelayMilliseconds = 1, MaxTotalDelayMilliseconds = 10 });
        }

        internal static async Task<Host> CreateAsync(bool workflow, int[] statuses, LLMUsageBudgetScope? parent = null, bool streaming = false, bool independent = false, int? whitespaceRegenerations = null) =>
            new(await PlanningPersistenceTests.StoreFixture.CreateAsync(), workflow, statuses, parent, streaming, independent, whitespaceRegenerations);

        internal async Task OpenAsync()
        {
            await CloseAsync();
            if (_workflow)
            {
                LastContext = new()
                {
                    Engine = new WorkflowEngine { LLMClient = Client, ModelUsageCostEstimator = new Estimator(),
                        LLMCapabilities = DeploymentUnavailable ? new UnavailableCapabilities() : null },
                    LLMUsageBudget = _parent, Limits = new() { RunId = "run", TenantId = "tenant" }, Data = new(),
                    Step = new() { Source = new StepDef { Id = "plan", Type = "workflow.plan" } }
                };
                _runtime = await new WorkflowPlanningRuntimeFactory(Records, Path.Combine(Fixture.Root, "leases")).OpenAsync(LastContext, _initial, Ct);
                Planning = _runtime.Session.Request;
            }
            else
            {
                Planning = _initial.Request;
                var snapshot = await ReadUsageAsync();
                var budget = new LLMUsageBudgetScope(new() { MaxCalls = 8, MaxEstimatedCostUsd = 100m }, snapshot, _parent,
                    new PlanningBudgetSink(Records, "tenant", Planning.SessionId));
                _model = new(Client, Fixture, Records, "tenant", Planning.SessionId, budget, new Estimator(), Planning.Generation,
                    capabilities: DeploymentUnavailable ? new UnavailableCapabilities() : null, planning: Planning);
            }
        }

        internal LLMRequest Issue(int reviews = 0)
        {
            var request = PlanningConstructionPhasePolicies.Apply(new()
            {
                Provider = "fixture", Model = "journal-fixture", Prompt = "secret intent", RequiredReviewCalls = reviews,
                StructuredOutputStrict = true,
                StructuredOutputSchema = JsonNode.Parse("""{"title":"construction_intent","type":"object","properties":{"value":{"type":"string"}},"required":["value"],"additionalProperties":false}""")
            }, Planning, "construction_intent");
            request.ClientRequestId = Planning.SessionId + ":1:" + PlanningGraphCompiler.Fingerprint(Serialize(request));
            return request;
        }

        internal Task<LLMResponse> CallAsync(LLMRequest request) => _workflow
            ? _runtime!.Runtime.CallAsync(request, "construction_intent", Ct) : _model!.CallAsync(request, Ct);
        internal Task SavePendingAsync(LLMRequest request, double elapsed)
        {
            _runtime!.Session.PendingCall = new() { Id = request.ClientRequestId!, Purpose = "construction_intent", Request = request };
            _runtime.Session.ActiveMilliseconds = elapsed;
            return _runtime.Runtime.CheckpointAsync(_runtime.Session, Ct);
        }
        private async Task<LLMUsageBudgetSnapshot?> ReadUsageAsync()
        {
            var saved = await Fixture.Records.GetAsync(BudgetCollection, "tenant", Planning.SessionId, "test", Ct);
            return saved is null ? null : JsonSerializer.Deserialize(saved.Value, PlanningJsonContext.Default.LLMUsageBudgetSnapshot);
        }
        internal async Task<LLMUsageBudgetSnapshot> UsageAsync() => (await ReadUsageAsync())!;
        internal async Task<JsonObject> TransportAsync(LLMRequest request) => JsonNode.Parse(
            (await Fixture.Records.GetAsync(HttpCollection, "tenant", request.ClientRequestId!, "test", Ct))!.Value)!.AsObject();
        internal async Task CloseAsync()
        {
            if (_runtime is not null) { await _runtime.DisposeAsync(); _runtime = null; }
        }
        public async ValueTask DisposeAsync()
        {
            await CloseAsync();
            _http.Dispose(); await Fixture.DisposeAsync();
        }
    }

    private sealed class Handler(int[] statuses) : HttpMessageHandler
    {
        internal List<string> Bodies { get; } = [];
        internal List<string> Ids { get; } = [];
        internal Func<int, Task>? BeforeSend;
        internal string? NativeBody;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(ct));
            Ids.Add(request.Headers.GetValues("X-Client-Request-Id").Single());
            if (BeforeSend is not null) await BeforeSend(Bodies.Count);
            var status = statuses[Bodies.Count - 1];
            if (status == 0) throw new HttpRequestException("No HTTP outcome.");
            if (status == 200 && NativeBody is not null)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(NativeBody, Encoding.UTF8, "text/event-stream") };
            var result = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(status == 200
                ? """{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"{\"value\":\"secret result\"}"}}],"usage":{"prompt_tokens":10,"completion_tokens":5,"total_tokens":15}}"""
                : status == 429 ? """{"error":{"code":"rate_limit_exceeded"}}""" : """{"error":{"code":"upstream_error"}}""", Encoding.UTF8, "application/json") };
            if (status == 429) result.Headers.TryAddWithoutValidation("Retry-After", "0");
            return result;
        }
    }

    private sealed class Estimator : IModelUsageCostEstimator
    {
        internal const decimal TokenCost = 0.000001m;
        public decimal? EstimateCost(string? model, long? inputTokens = null, long? outputTokens = null, string? providerType = null)
            => ((inputTokens ?? 0) + (outputTokens ?? 0)) * TokenCost;
    }

    private sealed class UnavailableCapabilities : ILLMCapabilityResolver
    {
        public Task<int?> InputTokenAllowanceAsync(string? provider, string model, int outputTokens, CancellationToken ct) => throw new InvalidOperationException("Saved receipt recovery must not read deployment limits.");
        public Task<bool?> SupportsStructuredOutputAsync(string? provider, string model, CancellationToken ct) => throw new InvalidOperationException("Saved receipt recovery must not repeat schema admission.");
        public Task<IReadOnlyList<string>?> SupportedReasoningLevelsAsync(string? provider, string model, CancellationToken ct) => throw new InvalidOperationException("Saved receipt recovery must not repeat reasoning admission.");
    }

    private sealed class InterruptingRecords(IKeyVaultRecordStore inner) : IKeyVaultRecordStore
    {
        internal string? Boundary;
        internal bool Interrupted;
        public Task<KeyVaultRecordValue?> GetAsync(string collection, string tenantId, string key, string author, CancellationToken ct = default) => inner.GetAsync(collection, tenantId, key, author, ct);
        public Task<IReadOnlyList<KeyVaultRecordValue>> ListAsync(string collection, string tenantId, string author, CancellationToken ct = default) => inner.ListAsync(collection, tenantId, author, ct);
        public Task<bool> DeleteAsync(string collection, string tenantId, string key, string author, CancellationToken ct = default) => inner.DeleteAsync(collection, tenantId, key, author, ct);
        public async Task<KeyVaultRecordValue> UpsertAsync(string collection, string tenantId, string key, string value, string author, CancellationToken ct = default)
        {
            var interrupt = !Interrupted && (Boundary == "receipt" && collection.EndsWith("model-receipts-v11", StringComparison.Ordinal) ||
                Boundary is "http-before" or "http-after" && collection.EndsWith("model-http-v11", StringComparison.Ordinal) &&
                JsonNode.Parse(value)?["transport"]?["Attempts"]?.AsArray().LastOrDefault()?["Status"]?.GetValue<int>() == 200);
            if (!Interrupted && Boundary == "overload-after" && collection.EndsWith("model-http-v11", StringComparison.Ordinal) &&
                JsonNode.Parse(value)?["transport"]?["Attempts"]?.AsArray().LastOrDefault()?["ProviderErrorCode"]?.ToString() == "server_is_overloaded")
            {
                Interrupted = true;
                await inner.UpsertAsync(collection, tenantId, key, value, author, ct);
                throw new IOException("Interrupted after recording the overload.");
            }
            if (interrupt)
            {
                Interrupted = true;
                if (Boundary == "http-after") await inner.UpsertAsync(collection, tenantId, key, value, author, ct);
                throw new IOException("Injected journal persistence interruption.");
            }
            return await inner.UpsertAsync(collection, tenantId, key, value, author, ct);
        }
    }
}
