using System.Net;
using System.Security.Claims;
using System.Text.Json.Nodes;
using GnOuGo.Agent.Server.Configuration;
using GnOuGo.Agent.Server.Planning;
using GnOuGo.Agent.Server.SmartFlow;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace GnOuGo.Agent.Server.Tests;

public sealed class ApplicationLlmBudgetTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    internal static ApplicationLlmBudgetPolicy Policy(PlanningPersistenceTests.StoreFixture fixture, string? mode = null, string forecastMode = "strict")
        => new(fixture.Records, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ApplicationLlmBudget:Mode"] = mode, ["ApplicationLlmBudget:FinancialForecastMode"] = forecastMode }).Build(),
            Options.Create(new OpenTelemetrySettings { TenantId = "planning-tests" }), Options.Create(new WorkflowPlanningBudgetSettings()));
    internal static LocalOperatorAccess Access(bool authorized)
    {
        var context = new DefaultHttpContext(); context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Scheme = "http"; context.Request.Host = new("127.0.0.1:12345");
        if (authorized) context.User = new(new ClaimsIdentity([new Claim(LocalOperatorAccess.Claim, "true")], "test"));
        return new(new HttpContextAccessor { HttpContext = context }, new ServiceCollection()
            .AddSingleton(Options.Create(new TypedWorkflowPlanningSettings())).BuildServiceProvider());
    }
    [Fact]
    public async Task UnlimitedDefaultAndProtectedPreferenceSurviveRestartWithoutChangingOldCapture()
    {
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync();
        var policy = Policy(fixture); await policy.InitializeAsync(Ct);
        Assert.Equal("unlimited", policy.Mode);
        var original = policy.Capture();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => policy.SetAsync("limited", Access(false), Ct));
        await policy.SetAsync("limited", Access(true), Ct);
        var restarted = Policy(fixture); await restarted.InitializeAsync(Ct);
        Assert.Equal("limited", restarted.Mode); Assert.Equal("operator_preference", restarted.Capture()["origin"]!.ToString());
        Assert.Equal("unlimited", original["mode"]!.ToString());
        await Assert.ThrowsAsync<ArgumentException>(() => policy.SetAsync("infinite", Access(true), Ct));
        var explicitHost = Policy(fixture, "limited"); await explicitHost.SetAsync("unlimited", Access(true), Ct);
        var reopened = Policy(fixture, "limited"); await reopened.InitializeAsync(Ct); Assert.Equal("unlimited", reopened.Mode);
    }
    [Fact]
    public async Task FinancialForecastPreferenceIsProtectedPersistedAndDoesNotUpgradeHistoricalCaptures()
    {
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync();
        var policy = Policy(fixture, "limited"); await policy.InitializeAsync(Ct);
        Assert.Equal("strict", policy.FinancialForecastMode);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => policy.SetAsync("limited", Access(false), Ct, "experimental_warning"));
        await policy.SetAsync("limited", Access(true), Ct, "experimental_warning");
        var reopened = Policy(fixture, "limited"); await reopened.InitializeAsync(Ct);
        Assert.Equal("experimental_warning", reopened.FinancialForecastMode);
        var host = new PlanningHostPolicy(fixture.Records, Options.Create(new TypedWorkflowPlanningSettings()), reopened);
        var state = new PlanningSession { Request = new() { TenantId = "planning-tests", Prompt = "Return 42" } };
        await host.CaptureAsync(state, DiagnosticPlanningTests.ModelOptions(), "diagnostic", new("operator"), Ct);
        var capture = state.Request.Options["application_llm_budget"]!.ToJsonString();
        await reopened.SetAsync("limited", Access(true), Ct, "strict");
        await host.VerifyAsync(state, Ct); Assert.Equal(capture, state.Request.Options["application_llm_budget"]!.ToJsonString());
        state.Request.Options["application_llm_budget"]!["financialForecastMode"] = "strict";
        await Assert.ThrowsAsync<PlanningConflictException>(() => host.VerifyAsync(state, Ct));
    }

    [Theory]
    [InlineData("strict", false, false)]
    [InlineData("strict", false, true)]
    [InlineData("strict", true, false)]
    [InlineData("strict", true, true)]
    [InlineData("diagnostic", false, false)]
    [InlineData("diagnostic", false, true)]
    [InlineData("diagnostic", true, false)]
    [InlineData("diagnostic", true, true)]
    public async Task RestoredUnverifiedHistoryCannotFinanceANewRequest(string thresholdMode, bool experimental, bool uncertain)
    {
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync();
        var policy = Policy(fixture, "limited", experimental ? "experimental_warning" : "strict");
        await policy.InitializeAsync(Ct);
        var settings = new TypedWorkflowPlanningSettings { BackgroundProcessingEnabled = false, DiagnosticEnabled = true };
        var authority = new PlanningHostPolicy(fixture.Records, Options.Create(settings), policy);
        var options = DiagnosticPlanningTests.ModelOptions();
        using var model = new JournaledPlanningModel(new GnOuGo.Planning.Examples.CurrentPlanningFixture.LiteralModel(), modelOptions: options);
        using var server = PlanningSessionLifecycleTests.Create(fixture, new HybridWorkflowPlanner(), PlanningSessionLifecycleTests.AgentCatalog(), model, settings, authority, options);
        var state = await server.StartAsync("restored-finances", "Return the public numeric result 42.", false, Ct,
            thresholdMode: thresholdMode, diagnosticGrant: thresholdMode == "diagnostic" ? new("operator") : null);
        var frozen = state.Request.Options.ToJsonString();
        var authorityBytes = (await fixture.Records.GetAsync("agent-planning-host-authority-v1", "planning-tests", state.Request.SessionId, EfPlanningSessionStore.Author, Ct))!.Value;
        var historical = new GnOuGo.Flow.Core.Runtime.LLMUsageBudgetSnapshot { StartedAtUtc = DateTimeOffset.UtcNow,
            Calls = 1, EstimatedCostCurrency = "EUR", CostEstimateAvailable = uncertain, UncertainCalls = uncertain ? 1 : 0,
            CostUnavailableReason = uncertain ? null : "historical_pricing_unavailable" };
        var bytes = System.Text.Json.JsonSerializer.Serialize(historical, PlanningJsonContext.Default.LLMUsageBudgetSnapshot);
        await fixture.Records.UpsertAsync(PlanningBudgetSink.Collection, "planning-tests", state.Request.SessionId, bytes, EfPlanningSessionStore.Author, Ct);
        for (var n = 0; n < 10 && !PlanningStatus.IsTerminal(state.Status); n++)
            state = await server.SubmitAsync(state.Request.SessionId, new() { ExpectedRevision = state.Revision }, Ct);
        Assert.Equal(PlanningStatus.Stopped, state.Status);
        Assert.Contains(state.Diagnostics, d => d.Code == "LLM_BUDGET_UNVERIFIABLE");
        Assert.Empty(model.Requests);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(frozen), state.Request.Options));
        Assert.Equal(authorityBytes, (await fixture.Records.GetAsync("agent-planning-host-authority-v1", "planning-tests", state.Request.SessionId, EfPlanningSessionStore.Author, Ct))!.Value);
        Assert.Equal(bytes, (await fixture.Records.GetAsync(PlanningBudgetSink.Collection, "planning-tests", state.Request.SessionId, EfPlanningSessionStore.Author, Ct))!.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrePreferenceAuthorityCapturesKeepTheirExactShapeAndOriginalFiniteAllowance(bool tamper)
    {
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync();
        var settings = Options.Create(new TypedWorkflowPlanningSettings());
        var oldOwner = new PlanningHostPolicy(fixture.Records, settings);
        var state = new PlanningSession { Request = new() { TenantId = "planning-tests", Prompt = "Return 42",
            Options = new() { ["llm_budget"] = new JsonObject { ["max_estimated_cost"] = new JsonObject { ["amount"] = 50, ["currency"] = "EUR" } } } } };
        await oldOwner.CaptureAsync(state, DiagnosticPlanningTests.ModelOptions(), "diagnostic", new("operator"), Ct);
        const string collection = "agent-planning-host-authority-v1";
        var original = (await fixture.Records.GetAsync(collection, "planning-tests", state.Request.SessionId, EfPlanningSessionStore.Author, Ct))!;
        // This is the exact pre-feature document shape, with no new optional key.
        var historical = JsonNode.Parse(original.Value)!.AsObject(); historical.Remove("application_llm_budget");
        await fixture.Records.UpsertAsync(collection, "planning-tests", state.Request.SessionId, historical.ToJsonString(), EfPlanningSessionStore.Author, Ct);
        var retained = (await fixture.Records.GetAsync(collection, "planning-tests", state.Request.SessionId, EfPlanningSessionStore.Author, Ct))!.Value;
        var currentOwner = new PlanningHostPolicy(fixture.Records, settings, Policy(fixture));
        if (tamper)
        {
            state.Request.Options["application_llm_budget"] = Policy(fixture).Capture();
            await Assert.ThrowsAsync<PlanningConflictException>(() => currentOwner.VerifyAsync(state, Ct));
        }
        else
        {
            await currentOwner.VerifyAsync(state, Ct); Assert.False(state.Request.Options.ContainsKey("application_llm_budget"));
            Assert.Equal(50, state.Request.Options["llm_budget"]!["max_estimated_cost"]!["amount"]!.GetValue<int>());
        }
        Assert.Equal(retained, (await fixture.Records.GetAsync(collection, "planning-tests", state.Request.SessionId, EfPlanningSessionStore.Author, Ct))!.Value);
    }

    [Theory]
    [InlineData("unlimited", false, false)]
    [InlineData("unlimited", true, true)]
    [InlineData("limited", false, true)]
    [InlineData("limited", true, true)]
    public async Task ChatBridgeKeepsExplicitWorkflowLimitsAndApplicationFundingIndependent(string mode, bool explicitLimits, bool blocked)
    {
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync();
        var policy = Policy(fixture, mode);
        var authority = new PlanningHostPolicy(fixture.Records, Options.Create(new TypedWorkflowPlanningSettings()), policy);
        var options = DiagnosticPlanningTests.ModelOptions();
        options.ModelOverrides["openai/gpt-6-luna"] = new() { Id = "gpt-6-luna", ProviderType = "openai",
            Pricing = new() { Currency = "USD", InputPer1MTokens = 30, OutputPer1MTokens = 180 } };
        var factory = new GnOuGo.Flow.Integrations.Planning.WorkflowPlanningRuntimeFactory(fixture.Records,
            Path.Combine(fixture.Root, "budget-leases"), new TestAuthority(authority, options));
        var context = new GnOuGo.Flow.Core.Runtime.StepExecutionContext
        {
            Engine = new() { ModelUsageCostEstimator = new GnOuGo.Flow.Integrations.ModelMetadataUsageCostEstimator(options), ExchangeRateProvider = new TestExchangeRateProvider() },
            Limits = new() { TenantId = "planning-tests", RunId = "chat-budget" }, Data = new(),
            Step = new() { Source = new GnOuGo.Flow.Core.Models.StepDef { Id = "plan", Type = "workflow.plan" } }
        };
        var initial = new PlanningSession { Request = new() { TenantId = "planning-tests", Prompt = "Return 42" } };
        if (explicitLimits) initial.Request.Options["llm_budget"] = new JsonObject { ["max_calls"] = 1 };
        await using var owned = await factory.OpenAsync(context, initial, Ct);
        var admission = (IPlanningConstructionAdmission)owned.Runtime;
        var request = new GnOuGo.Flow.Core.Runtime.LLMRequest { Model = "gpt-6-luna", Provider = "openai", MaxTokens = 128000 };
        if (blocked)
        {
            var error = await Assert.ThrowsAsync<GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException>(() => admission.AdmitConstructionAsync(request, 16000, [128000, 128000, 128000], Ct));
            Assert.Equal("LLM_BUDGET_EXCEEDED", error.Code); Assert.Equal("not_started", error.Details!["dispatch_status"]!.ToString());
        }
        else await admission.AdmitConstructionAsync(request, 16000, [128000, 128000, 128000], Ct);
        if (explicitLimits) Assert.Equal(1, owned.Session.Request.Options["llm_budget"]!["max_calls"]!.GetValue<int>());
        await authority.VerifyAsync(owned.Session, Ct);
    }
    private sealed class TestAuthority(PlanningHostPolicy policy, GnOuGo.AI.Core.LLMOptions options) : IPlanningHostPolicy
    {
        public Task CaptureAsync(PlanningSession session, CancellationToken ct) => policy.CaptureAsync(session, options, "diagnostic", new("operator"), ct);
        public Task CaptureAsync(PlanningSession session, PlanningSession creation, CancellationToken ct) => policy.CaptureAsync(session, options, "diagnostic", new("operator"), ct, creation);
        public Task VerifyAsync(PlanningSession session, CancellationToken ct) => policy.VerifyAsync(session, ct);
        public Task VerifyCreationAsync(PlanningSession session, CancellationToken ct) => policy.VerifyCreationAsync(session, ct);
    }

    [Theory]
    [InlineData("diagnostic", true, false)]
    [InlineData("diagnostic", true, true)]
    [InlineData("diagnostic", false, false)]
    [InlineData("strict", true, false)]
    public async Task FundedDiagnosticTargetsSurviveReloadWithoutRelaxingMonetaryOrStrictLimits(string mode, bool newPolicy, bool insufficient)
    {
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync();
        var allowance = new WorkflowPlanningBudgetSettings { Amount = insufficient ? .000001m : 50m };
        var budget = new ApplicationLlmBudgetPolicy(fixture.Records,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ApplicationLlmBudget:Mode"] = "limited" }).Build(),
            Options.Create(new OpenTelemetrySettings { TenantId = "planning-tests" }), Options.Create(allowance));
        var settings = new TypedWorkflowPlanningSettings
        {
            BackgroundProcessingEnabled = false, EnforceSessionLimits = true,
            MaxModelCalls = 1, MaxTotalTokens = 1, MaxActiveMilliseconds = 1,
            DiagnosticPlanningCostTargetEur = newPolicy ? 1m : null,
            DiagnosticExecutionReserveEur = newPolicy ? 5m : null
        };
        var host = new PlanningHostPolicy(fixture.Records, Options.Create(settings), budget);
        var options = DiagnosticPlanningTests.ModelOptions();
        using var model = new JournaledPlanningModel(new GnOuGo.Planning.Examples.CurrentPlanningFixture.LiteralModel(), modelOptions: options);
        using var server = PlanningSessionLifecycleTests.Create(fixture, new HybridWorkflowPlanner(), PlanningSessionLifecycleTests.AgentCatalog(),
            model, settings, host, options, allowance);
        var state = await server.StartAsync("funded-targets", "Return the required public numeric result named result with value 42.", false, Ct,
            thresholdMode: mode, diagnosticGrant: mode == "diagnostic" ? new("operator") : null);
        var diagnosticFunding = newPolicy && mode == "diagnostic";
        Assert.Equal(diagnosticFunding, PlanningApplicationBudget.DiagnosticFunding(state.Request) is not null);
        Assert.Equal(!diagnosticFunding, PlanningApplicationBudget.EnforceSessionLimits(state.Request));
        var captured = state.Request.Options.ToJsonString();
        settings.DiagnosticPlanningCostTargetEur = 100m;
        settings.DiagnosticExecutionReserveEur = 1m;
        allowance.Amount = 100m;
        for (var n = 0; n < 25 && !PlanningStatus.IsTerminal(state.Status) && !PlanningStatus.IsWaiting(state.Status); n++)
        {
            state = await server.SubmitAsync(state.Request.SessionId, new() { ExpectedRevision = state.Revision }, Ct);
            state = (await fixture.Store.LoadAsync("planning-tests", state.Request.SessionId, Ct))!;
            await host.VerifyAsync(state, Ct);
        }
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(captured), state.Request.Options));
        if (diagnosticFunding && !insufficient)
        {
            Assert.Equal(PlanningStatus.FinalReview, state.Status);
            Assert.True(model.Requests.Count > 1);
            Assert.Equal(model.Requests.Count, state.Usage!.Calls);
            Assert.Contains(state.ThresholdWarnings!, warning => warning.Kind == "model_calls");
            Assert.Contains(state.Usage.Warnings!, warning => warning.Kind == "total_tokens");
        }
        else
        {
            Assert.Equal(PlanningStatus.Stopped, state.Status);
            Assert.Empty(model.Requests);
            if (insufficient)
                Assert.Contains(state.Diagnostics, diagnostic => diagnostic.BudgetFailure is { DispatchStatus: "not_started", Allowance: .000001m });
        }
    }

    [Fact]
    public async Task DiagnosticExecutionAdmitsFullVisionReservationWithoutRelaxingApprovedChildOrMoneyLimits()
    {
        var limits = new LLMUsageBudgetLimits { MaxCalls = 1, MaxTotalTokens = 1_000_000, MaxElapsed = TimeSpan.FromMinutes(30) };
        var request = new LLMRequest { Model = "vision", ClientRequestId = "slide-1" };
        var factory = new ConfiguredExecutionBudgetFactory(limits, new TestExchangeRateProvider(), diagnosticTargets: true);
        var runtime = factory.CreateScope()!;
        const int input = 1_045_904;
        const int output = 4096;
        await Assert.ThrowsAsync<WorkflowRuntimeException>(() => new LLMUsageBudgetScope(limits).EnsureAllowanceAsync(request, null, input, [output], "llm.call", Ct));
        await runtime.ReserveJournaledAttemptAsync("slide-1", request, null, input, output, [], "llm.call", Ct);
        Assert.False(runtime.AdvisoryTokenThresholds);
        Assert.False(runtime.AdvisoryOptimizationThresholds);
        Assert.Contains(runtime.Snapshot.Warnings!, warning => warning.Kind == "total_tokens");
        var applicationUsage = runtime.Snapshot with { StartedAtUtc = DateTimeOffset.UtcNow - TimeSpan.FromHours(1) };
        var restored = LLMUsageBudgetScope.CreateDiagnosticExecutionTargets(limits, applicationUsage);
        await restored.ReserveJournaledAttemptAsync("slide-1", request, null, input, output, [], "llm.call", Ct);
        Assert.Equal(1, restored.Snapshot.Calls);
        await restored.SettleJournaledAttemptAsync("slide-1", request, null, new JsonObject { ["input_tokens"] = 100, ["output_tokens"] = 20 }, "llm.call", Ct);
        var agent = restored.CreateChild(new() { MaxTotalTokens = 50 });
        await Assert.ThrowsAsync<WorkflowRuntimeException>(() => agent.EnsureAllowanceAsync(request, null, 50, [1], "agent.run", Ct));
        var next = new LLMRequest { Model = request.Model, ClientRequestId = "slide-2" };
        await restored.ReserveJournaledAttemptAsync("slide-2", next, null, input, output, [], "llm.call", Ct);
        Assert.Equal(2, restored.Snapshot.Calls);
        Assert.Contains(restored.Snapshot.Warnings!, warning => warning.Kind == "calls");
        Assert.Contains(restored.Snapshot.Warnings!, warning => warning.Kind == "elapsed_ms");

        var unpaid = LLMUsageBudgetScope.CreateDiagnosticExecutionTargets(limits with { MaxEstimatedCostUsd = 1m });
        await Assert.ThrowsAsync<WorkflowRuntimeException>(() => unpaid.EnsureAllowanceAsync(request, null, input, [output], "llm.call", Ct));
        Assert.Equal(0, unpaid.Snapshot.Calls);
    }

    [Theory]
    [InlineData("limited", false, false)]
    [InlineData("limited", false, true)]
    [InlineData("unlimited", false, false)]
    [InlineData("unlimited", true, false)]
    public async Task CapturedFiftyEuroHighTariffCaseUsesRealServerAdaptersAndSurvivesReload(string mode, bool missingPricing, bool experimental)
    {
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync();
        var budgetPolicy = Policy(fixture, mode, experimental ? "experimental_warning" : "strict"); await budgetPolicy.InitializeAsync(Ct);
        var settings = new TypedWorkflowPlanningSettings { BackgroundProcessingEnabled = false, DiagnosticEnabled = true, DiagnosticModelMaximum = true };
        var authority = new PlanningHostPolicy(fixture.Records, Options.Create(settings), budgetPolicy);
        var options = DiagnosticPlanningTests.ModelOptions(); options.DefaultModel = "private-sol-deployment";
        Assert.True(GnOuGo.AI.Core.ModelMetadataCatalog.TryGetBuiltin("openai", "gpt-6.1-sol", out var metadata));
        var captured = GnOuGo.AI.Core.ModelMetadataCatalog.Clone(metadata); captured.Id = options.DefaultModel;
        captured.Pricing = new() { Currency = "USD", InputPer1MTokens = 30, OutputPer1MTokens = 180, CachedInputPer1MTokens = 3 };
        if (missingPricing) captured.Pricing = null;
        options.ModelOverrides["openai/" + options.DefaultModel] = captured;
        using var model = new JournaledPlanningModel(new GnOuGo.Planning.Examples.CurrentPlanningFixture.LiteralModel(), modelOptions: options);
        using var server = PlanningSessionLifecycleTests.Create(fixture, new HybridWorkflowPlanner(), PlanningSessionLifecycleTests.AgentCatalog(), model, settings, authority, options);
        var state = await server.StartAsync("high-tariff-" + mode, "Return the required public numeric result named result with value 42.", false, Ct,
            thresholdMode: "diagnostic", diagnosticGrant: new("operator"));
        Assert.Equal(mode, state.Request.Options["application_llm_budget"]!["mode"]!.ToString());
        var frozen = state.Request.Options.ToJsonString();
        await budgetPolicy.SetAsync(mode == "limited" ? "unlimited" : "limited", Access(true), Ct);
        for (var n = 0; n < 25 && !PlanningStatus.IsTerminal(state.Status) && !PlanningStatus.IsWaiting(state.Status); n++)
        {
            state = await server.SubmitAsync(state.Request.SessionId, new() { ExpectedRevision = state.Revision }, Ct);
            state = (await fixture.Store.LoadAsync("planning-tests", state.Request.SessionId, Ct))!;
            await authority.VerifyAsync(state, Ct);
        }
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(frozen), state.Request.Options));
        if (mode == "limited" && !experimental)
        {
            Assert.Equal(PlanningStatus.Stopped, state.Status); Assert.Empty(model.Requests);
            var failure = Assert.Single(state.Diagnostics, d => d.Code == "LLM_BUDGET_EXCEEDED").BudgetFailure!;
            Assert.Equal("not_started", failure.DispatchStatus); Assert.Equal(50, failure.Allowance);
            Assert.True(await server.CanStartWithCurrentSettingsAsync(state, Ct));
            state.Usage = new() { Calls = 1 }; Assert.False(await server.CanStartWithCurrentSettingsAsync(state, Ct));
        }
        else
        {
            Assert.True(state.Status == PlanningStatus.FinalReview, string.Join(";", state.Diagnostics.Select(d => d.Code + ":" + d.Message))); Assert.True(state.ModelCalls > 1);
            Assert.All(model.Requests, r => Assert.Equal(128000, r.MaxTokens));
            Assert.Contains(state.InspectionEvents!, e => e.Phase == "construction_global_judge");
            Assert.Equal(!missingPricing, state.Usage!.CostEstimateAvailable);
            if (missingPricing) Assert.Equal("pricing_unavailable", state.Usage.CostUnavailableReason);
            else Assert.True(state.Usage.EstimatedCost > 0);
            Assert.Null(state.ApprovedHash);
            if (experimental) Assert.Contains(state.Usage.Warnings!, w => w.Kind == "financial_forecast");
        }
    }
}
