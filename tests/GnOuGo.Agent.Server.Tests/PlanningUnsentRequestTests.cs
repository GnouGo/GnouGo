using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Agent.Server.Planning;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;

namespace GnOuGo.Agent.Server.Tests;

public sealed class PlanningUnsentRequestTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("expired")]
    [InlineData("expired_interrupted_release")]
    [InlineData("expired_missing_evidence")]
    [InlineData("expired_wire_attempt")]
    [InlineData("expired_with_receipt")]
    [InlineData("deadline_open")]
    [InlineData("release")]
    [InlineData("interrupted_release")]
    [InlineData("attempt")]
    [InlineData("receipt")]
    [InlineData("stale_revision")]
    [InlineData("missing_refusal")]
    public async Task ResolveOnlyTheExactUnsentReservation(string scenario)
    {
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync();
        var expired = scenario.StartsWith("expired", StringComparison.Ordinal) || scenario == "deadline_open";
        using var owner = PlanningSessionLifecycleTests.Create(fixture, new HybridWorkflowPlanner(), PlanningSessionLifecycleTests.AgentCatalog(),
            expiredEvidence: expired && scenario != "expired_missing_evidence" ? new VerifiedObserver() : null);
        var state = await owner.StartAsync("unsent", "Return one result.", false, Ct);
        const string purpose = "construction_implementation";
        const string refusal = "financial_refusal_before_dispatch";
        const string author = EfPlanningSessionStore.Author;
        var tenant = state.Request.TenantId;
        var session = state.Request.SessionId;
        var request = new LLMRequest { Model = "test", Prompt = "Retained decision", MaxTokens = 100 };
        var requestHash = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
        var id = session + ":2:" + requestHash;
        var attemptId = id + ":attempt:1";
        var siblingId = session + ":1:uncertain:attempt:1";
        var key = session + ":" + id;
        request.ClientRequestId = id;
        var issued = JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest);
        state.PendingCall = new() { Id = id, Purpose = purpose, Request = request };
        state.Status = expired ? PlanningStatus.Generating : PlanningStatus.Stopped;
        state.Phase = purpose;
        state.ModelCalls = 2;
        state.Plan = new TaskPlan();
        state.Construction ??= new();
        state.Construction.Checkpoints.Add(new() { Sequence = 1, PlanHash = PlanningConstruction.Hash(state.Plan), Fragment = new() { ["result"] = true } });
        state.Diagnostics = expired ? [] : [new(ErrorCodes.LlmBudgetExceeded, "/", "Refused", true)
            { BudgetFailure = new("campaign", "test", "cost", 10m, 11m, "EUR", scenario == "missing_refusal" ? "unavailable" : "not_started") }];
        state.RequestMeasurements = [new() { RequestId = id, RequestHash = PlanningGraphCompiler.Fingerprint(issued),
            Phase = purpose, Result = expired ? null : refusal, Admission = "admitted" }];
        var budget = new LLMUsageBudgetSnapshot
        {
            StartedAtUtc = DateTimeOffset.UtcNow, Calls = 2, UncertainCalls = 2, InputTokens = 500,
            OutputTokens = 200, TotalTokens = 700, EstimatedCost = 8.123456789123456789123456789m, CostEstimateAvailable = true,
            JournaledAttempts = new Dictionary<string, LLMJournaledAttempt>
            {
                [attemptId] = new(400, 100, 6.123456789123456789123456789m, 0m),
                [siblingId] = new(100, 100, 2m, 0m)
            }
        };
        state.Usage = budget;
        var previous = state.Revision++;
        Assert.True(await fixture.Store.TrySaveAsync(state, previous, Ct));
        var stoppedRevision = state.Revision;
        await fixture.Records.UpsertAsync(PlanningModelJournal.RequestCollection, tenant, key, issued, author, Ct);
        var transport = new JsonObject
        {
            ["version"] = 1, ["tenant"] = tenant, ["session"] = session,
            ["request_hash"] = PlanningGraphCompiler.Fingerprint(issued),
            ["policy"] = state.Request.Options[PlanningTransportPolicies.OptionName]!.DeepClone(),
            ["input_ceiling"] = 400, ["output_ceiling"] = 100, ["reserved_attempts"] = 1,
            ["transport"] = scenario is "attempt" or "expired_wire_attempt" ? new JsonObject { ["Attempts"] = new JsonArray(new JsonObject { ["Id"] = attemptId }) } : null,
            ["deadline_utc"] = DateTimeOffset.UtcNow.AddMinutes(expired && scenario != "deadline_open" ? -2 : 2)
        }.ToJsonString();
        await fixture.Records.UpsertAsync(PlanningModelJournal.HttpCollection, tenant, id, transport, author, Ct);
        if (scenario is "receipt" or "expired_with_receipt") await fixture.Records.UpsertAsync(PlanningModelJournal.Collection, tenant, key, "{}", author, Ct);
        await new PlanningBudgetSink(fixture.Records, tenant, session).PersistAsync(scenario is "interrupted_release" or "expired_interrupted_release"
            ? LLMUsageBudgetScope.ReleaseUnsentJournaledAttempt(budget, attemptId) : budget, Ct);
        await using (var db = fixture.CreateDbContext())
        {
            db.Calls.Add(new() { TenantId = tenant, SessionId = session, RequestHash = id, PayloadKey = key });
            await db.SaveChangesAsync(Ct);
        }

        var command = new PlanningCommand { Kind = expired ? PlanningSessionService.ResolveExpiredUnsentCommand : PlanningSessionService.ResolveUnsentCommand, RequestId = id,
            ExpectedRevision = scenario == "stale_revision" ? stoppedRevision - 1 : stoppedRevision };
        var grant = new PlanningDiagnosticGrant("test-operator");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => owner.SubmitAsync(session, command, Ct));
        if (scenario is not ("release" or "interrupted_release" or "expired" or "expired_interrupted_release"))
        {
            await Assert.ThrowsAsync<PlanningConflictException>(() => owner.SubmitAsync(session, command, Ct, grant));
            Assert.Equal(stoppedRevision, (await owner.GetAsync(session, Ct))!.Revision);
            Assert.Equal(id, (await owner.GetAsync(session, Ct))!.PendingCall!.Id);
            return;
        }

        var resolved = await owner.SubmitAsync(session, command, Ct, grant);
        using var reopened = PlanningSessionLifecycleTests.Create(fixture, new HybridWorkflowPlanner(), PlanningSessionLifecycleTests.AgentCatalog());
        var reloaded = (await reopened.GetAsync(session, Ct))!;
        Assert.Equal(stoppedRevision + 1, resolved.Revision);
        Assert.Equal(resolved.Revision, (await reopened.SubmitAsync(session, command, Ct, grant)).Revision);
        Assert.Null(reloaded.PendingCall);
        Assert.Equal(PlanningStatus.Stopped, reloaded.Status);
        Assert.Equal(2, reloaded.ModelCalls);
        if (expired) Assert.Equal("expired_before_dispatch", Assert.Single(reloaded.RequestMeasurements!).Result);
        Assert.Equal(PlanningConstruction.Hash(state.Plan), PlanningConstruction.Hash(reloaded.Plan));
        Assert.Equal(state.Construction.Checkpoints[0].PlanHash, Assert.Single(reloaded.Construction!.Checkpoints).PlanHash);
        var accounting = reloaded.Usage!;
        Assert.Equal(1, accounting.UncertainCalls);
        Assert.Equal(2m, accounting.EstimatedCost);
        Assert.Equal(budget.JournaledAttempts![siblingId], Assert.Single(accounting.JournaledAttempts!).Value);
        Assert.Equal(budget.JournaledAttempts![attemptId], accounting.ReleasedBeforeDispatch![attemptId]);
        var budgetScope = new LLMUsageBudgetScope(new() { MaxCalls = 10 }, accounting);
        await Assert.ThrowsAsync<WorkflowRuntimeException>(() => budgetScope.ReserveJournaledAttemptAsync(attemptId, request, null, 400, 100, [], "test", Ct));
        Assert.Equal(issued, (await fixture.Records.GetAsync(PlanningModelJournal.RequestCollection, tenant, key, author, Ct))!.Value);
        Assert.Equal(transport, (await fixture.Records.GetAsync(PlanningModelJournal.HttpCollection, tenant, id, author, Ct))!.Value);
        Assert.Null(await fixture.Records.GetAsync(PlanningModelJournal.Collection, tenant, key, author, Ct));
    }

    private sealed class VerifiedObserver : IPlanningExpiredRequestEvidence
    {
        public Task VerifyAsync(PlanningSession state, CancellationToken ct)
        {
            Assert.Equal(state.PendingCall!.Id, Assert.Single(state.RequestMeasurements!).RequestId);
            return Task.CompletedTask;
        }
    }
}
