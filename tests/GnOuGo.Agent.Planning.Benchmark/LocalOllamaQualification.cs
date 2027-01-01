using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Agent.Server.Hosting;
using GnOuGo.Agent.Server.Planning;
using GnOuGo.Agent.Server.SmartFlow;
using GnOuGo.AI.Core;
using GnOuGo.Flow.Core.Planning;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using GnOuGo.Flow.Integrations;
using Microsoft.AspNetCore.DataProtection;

// Opt-in, one new protected Server session per process. Delegated approval is confined to exact, reviewed arithmetic fixtures.
internal static class LocalOllamaQualification
{
    private static int Count(TaskScope scope) => scope.Tasks.Concat(scope.Always).Sum(task =>
        1 + (task.Body is null ? 0 : Count(task.Body)) + (task.Otherwise is null ? 0 : Count(task.Otherwise))
        + task.Branches.Sum(Count));

    internal static async Task RunAsync()
    {
        var input = JsonNode.Parse(await Console.In.ReadToEndAsync())!.AsObject();
        var model = input["model"]!.GetValue<string>();
        var port = input["port"]!.GetValue<int>();
        if (model is not ("qwen4:35b-a3b-nvfp4" or "qwen3.6:35b") || port is < 1024 or > 65535)
            throw new ArgumentException("Expected a qualified local deployment.");
        var root = Path.GetFullPath(input["root"]!.GetValue<string>());
        var scenario = input["case"]!.GetValue<string>();
        var prompt = input["prompt"]!.GetValue<string>();
        var holdout = LocalGeneralization.Select(root, scenario, prompt);
        if (holdout is not null && input["verify"]?.GetValue<bool>() == true)
            throw new InvalidOperationException("Generalization is planning only.");
        var reviewer = input["verify"]?.GetValue<bool>() == true ? LocalArithmeticReview.Create(scenario, prompt) : null;
        var expanded = input["expanded"]?.GetValue<bool>() == true;
        if (expanded && (reviewer is null || scenario is not ("sum-500" or "irregular-20" or "irregular-100" or "irregular-500")))
            throw new InvalidOperationException("Expanded capacity is confined to the large arithmetic fixtures.");
        var phased = input["phased"]!.GetValue<bool>();
        var thinking = input["thinking"]?.GetValue<bool>() == true;
        if (phased && thinking || holdout is not null && (phased || thinking))
            throw new InvalidOperationException("Use one qualified reasoning profile outside holdouts.");
        var toggle = model == "qwen3.6:35b";
        var active = toggle ? "minimal" : "low";
        var navigation = thinking || input["navigationLow"]?.GetValue<bool>() == true && phased ? active : "none";
        var draft = phased || thinking ? active : "none";
        var review = phased && !toggle ? "high" : draft;
        var directory = Path.GetFullPath("state");
        if (Directory.Exists(directory)) throw new InvalidOperationException("Use a fresh trial directory.");
        Directory.CreateDirectory(directory);
        var host = new[]
        {
            "--DevMode:Enabled=true", "--ApplicationLlmBudget:Mode=limited",
            "--TypedWorkflowPlanning:OpenLocalOperatorBrowser=false", "--TypedWorkflowPlanning:EnforceSessionLimits=true",
            "--TypedWorkflowPlanning:DefaultThresholdMode=strict", "--TypedWorkflowPlanning:Reasoning=none",
            "--TypedWorkflowPlanning:MaxOutputTokens=8192", "--TypedWorkflowPlanning:MaxInputTokensPerRequest=7999",
            "--TypedWorkflowPlanning:PhasePolicy:Navigation:Reasoning=" + navigation,
            "--TypedWorkflowPlanning:PhasePolicy:Draft:Reasoning=" + draft,
            "--TypedWorkflowPlanning:PhasePolicy:ReplanReasoning=" + review,
            "--TypedWorkflowPlanning:PhasePolicy:GlobalReviewReasoning=" + review,
            "--TypedWorkflowPlanning:PhasePolicy:Draft:TargetInputTokens=6000",
            "--TypedWorkflowPlanning:PhasePolicy:Draft:MaxInputTokens=7999",
            "--TypedWorkflowPlanning:PhasePolicy:Review:Reasoning=" + draft,
            "--TypedWorkflowPlanning:PhasePolicy:Review:MaxInputTokens=7999",
            "--OpenTelemetry:Enabled=true", "--OpenTelemetry:TenantId=benchmark", "--OtlpCollector:Enabled=false",
            "--Logging:LogLevel:Default=Warning", "--LLM:DefaultProvider=ollama", "--LLM:DefaultModel=" + model,
            "--KeyVault:DatabasePath=" + Path.Combine(directory, "vault.db"),
            "--Agent:DatabasePath=" + Path.Combine(directory, "agent.db"),
            "--Database:Path=" + Path.Combine(directory, "telemetry.db"),
            "--TypedWorkflowPlanning:DatabasePath=" + Path.Combine(directory, "planning.db"),
            "--DocsIngestorMcp:DatabasePath=" + Path.Combine(directory, "docs.db"),
            "--DocsIngestorMcp:VectorDatabasePath=" + Path.Combine(directory, "vectors.sqlite"),
            "--DocsIngestorMcp:OriginalsDirectory=" + Path.Combine(directory, "originals")
        };
        if (expanded) host = [.. host, "--TypedWorkflowPlanning:ConstructionPreset=large",
            "--TypedWorkflowPlanning:LargeMaxModelCalls=512", "--TypedWorkflowPlanning:LargeMaxStepsTotal=5000",
            "--TypedWorkflowPlanning:LargeMaxStepsPerWorkflow=5000", "--TypedWorkflowPlanning:LargeMaxReplanAttempts=4"];
        var relay = $"http://127.0.0.1:{port}";
        await using var app = GnOuGoAgentWebHost.BuildForRunIndex(host, "http://127.0.0.1:0",
            Path.Combine(root, "src/GnOuGo.Agent.Server"), services =>
                {
                    if (reviewer is not null) services.AddSingleton<IPlanningApprovalReviewProvider>(reviewer);
                    services.AddDataProtection().UseEphemeralDataProtectionProvider();
                    var options = new LLMOptions();
                    options.DefaultProvider = "ollama";
                    options.DefaultModel = model;
                    options.Fallback = null;
                    options.Models = new()
                    {
                        ["ollama"] = new()
                        {
                            Type = "ollama", Url = relay, ApiKey = input["token"]!.GetValue<string>(),
                            RequestPolicy = new() { StreamingMode = LLMStreamingMode.Streaming, MaxOutputTokensCap = 8192 },
                            RetryPolicy = new() { MaxAttempts = 1 }
                        }
                    };
                    options.McpServers["GnOuGo.Agent.Mcp"] = new()
                    {
                        Type = "http", Url = "http://127.0.0.1:0/mcp/agent",
                        Description = "Agent management exposed by the local Agent server. Never include it."
                    };
                    options.ModelMetadataFiles.Clear();
                    options.ModelOverrides = new()
                    {
                        ["ollama/" + model] = new()
                        {
                            Id = model, ProviderType = "ollama", ContextWindowTokens = 32768,
                            MaxInputTokens = 24576, MaxOutputTokens = 8192,
                            Capabilities = new()
                            {
                                SupportsStructuredOutput = true, SupportsStreaming = true,
                                SupportsTemperature = true, SupportsReasoningEffort = true,
                                SupportedReasoningEfforts = !(phased || thinking) ? ["none"] :
                                    toggle ? ["none", "minimal"] : ["none", "low", "high"],
                                SupportsTools = false
                            },
                            Pricing = new()
                            {
                                Currency = "EUR", InputPer1MTokens = 0, OutputPer1MTokens = 0,
                                CachedInputPer1MTokens = 0, ReasoningOutputPer1MTokens = 0
                            }
                        }
                    };
                    services.AddSingleton<IOptions<LLMOptions>>(Options.Create(options));
                    services.AddSingleton<SecureWorkflowRuntimeFactory>(sp =>
                    {
                        var defaults = sp.GetRequiredService<LlmDefaultsResolver>();
                        var configured = sp.GetRequiredService<IConfiguration>().GetSection("LLM:McpServers")
                            .Get<Dictionary<string, McpServerOptions>>()!;
                        var tools = scenario is "amazon" or "code-local"
                            ? LiveWorkflowEvaluation.Configuration(configured, scenario, null, "Release", root)
                            : new Dictionary<string, McpServerOptions>();
                        var discovery = new ServerLiveDiagnostics.DelegatedPlanningDiscovery(
                            new ConfiguredMcpClientFactory(tools, defaultLlmProvider: "ollama", defaultLlmModel: model),
                            scenario, ServerLiveDiagnostics.DelegatedDiscoveryPolicyHash(), async ct =>
                            {
                                var current = await defaults.ResolveAsync(ct);
                                const string name = "GnOuGo.Agent.Mcp";
                                return new ConfiguredMcpClientFactory(new Dictionary<string, McpServerOptions>
                                    { [name] = current.McpServers[name] });
                            });
                        return new(sp.GetRequiredService<LLMRuntimeOptionsStore>(), sp.GetRequiredService<IKeyVaultRuntimeConfigStore>(),
                            sp.GetRequiredService<ILoggerFactory>(), mcpClientFactoryOverride: holdout is null ? discovery : LocalGeneralization.Catalog(holdout, discovery),
                            defaults: defaults, capture: sp.GetRequiredService<GnOuGo.Agent.Server.Telemetry.LlmTraceCapture>());
                    });
                });
        await app.StartAsync();
        try
        {
            var options = await app.Services.GetRequiredService<LlmDefaultsResolver>().ResolveAsync();
            if (options.Models.Count != 1 || options.DefaultProvider != "ollama" || options.DefaultModel != model ||
                options.Models["ollama"].Url != relay || options.Fallback is not null)
                throw new InvalidOperationException("The selected provider is not isolated.");
            var url = GnOuGoAgentWebHost.ResolvePublishedEndpoints(app).AppBaseAddress!;
            using var client = new HttpClient(new HttpClientHandler
            {
                CookieContainer = new CookieContainer(), AllowAutoRedirect = false, UseProxy = false
            }) { BaseAddress = new Uri(url), Timeout = TimeSpan.FromMinutes(12) };
            var launch = app.Services.GetRequiredService<LocalOperatorBootstrap>().CreateLaunchAddress(client.BaseAddress);
            using var auth = await client.PostAsync("/local-operator/session", new StringContent(launch.Fragment[1..]));
            auth.EnsureSuccessStatusCode();
            var csrf = await client.GetFromJsonAsync<JsonObject>("/api/planning/antiforgery");
            client.DefaultRequestHeaders.Add(csrf!["headerName"]!.ToString(), csrf["requestToken"]!.ToString());
            var clock = Stopwatch.StartNew();
            using var start = await client.PostAsJsonAsync("/api/planning", new
            {
                name = "local-" + Guid.NewGuid().ToString("N"), prompt = input["prompt"]!.GetValue<string>(),
                mode = "auto", thresholdMode = "strict"
            });
            if (!start.IsSuccessStatusCode)
                throw new InvalidOperationException($"Session refused ({(int)start.StatusCode}).");
            var id = (await start.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.ToString();
            var sessions = app.Services.GetRequiredService<PlanningSessionService>();
            long revision = -1;
            string? firstDiagnostic = null;
            int? firstDiagnosticCall = null;
            while (true)
            {
                var state = await sessions.GetAsync(id, CancellationToken.None) ?? throw new InvalidOperationException("Session missing.");
                if (state.Revision != revision)
                {
                    revision = state.Revision;
                    if (firstDiagnostic is null && state.Diagnostics.FirstOrDefault() is { } diagnostic)
                    {
                        firstDiagnostic = diagnostic.Code;
                        firstDiagnosticCall = state.ModelCalls;
                    }
                    Console.WriteLine($"{id} {revision} {state.Phase} {state.Status} {state.ModelCalls} {state.Diagnostics.LastOrDefault()?.Code}");
                }
                if (PlanningStatus.IsWaiting(state.Status) || PlanningStatus.IsTerminal(state.Status))
                {
                    clock.Stop();
                    var ready = state.Status == PlanningStatus.FinalReview && state.ComputeArtifactHash() is not null;
                    if (ready && reviewer is not null) await reviewer.VerifyAsync(state, client, sessions, prompt);
                    if (holdout is not null && ready && state.Plan is { } plan && input["inspect"]?.GetValue<bool>() == true)
                        await File.WriteAllTextAsync("private-plan.json", JsonSerializer.Serialize(plan, PlanningJsonContext.Default.TaskPlan));
                    bool? structuralMatch = null;
                    if (reviewer is not null || holdout is not null && holdout["question"] is null)
                        structuralMatch = new[] { state.Plan, state.Construction?.Candidate?.Plan }.OfType<TaskPlan>()
                            .Any(p => reviewer?.MatchesPlan(state, p) ?? LocalGeneralization.MatchesStructure(state, holdout!, p));
                    using var process = Process.GetCurrentProcess();
                    await File.WriteAllTextAsync("result.json", JsonSerializer.Serialize(new
                    {
                        session = id, status = state.Status, phase = state.Phase, planningMs = clock.ElapsedMilliseconds,
                        planGenerated = ready, finalReview = ready, compiled = ready && state.Yaml is not null,
                        clarificationCheck = LocalWorkflowChecks.Clarification(state, holdout),
                        independentPlanCheck = holdout is null ? (bool?)null : ready && LocalGeneralization.Matches(state, holdout),
                        approved = reviewer?.Approved == true, executed = reviewer?.Executed == true,
                        independentlyVerified = reviewer?.Verified == true, traceSteps = reviewer?.Trace.Count,
                        trace = reviewer?.Trace, total = reviewer?.Total, operations = reviewer?.Operations, structuralMatch,
                        verificationFailure = reviewer?.Failure, executionMs = reviewer?.ExecutionMs, executionCalls = 0,
                        obligationsSatisfied = reviewer?.Verified == true ? state.Requirements!.Outcomes.Count : (int?)null,
                        publicResults = reviewer?.Verified == true ? 1 : 0,
                        allocatedBytes = GC.GetTotalAllocatedBytes(), cpuMs = (long)process.TotalProcessorTime.TotalMilliseconds, hostPeakBytes = process.PeakWorkingSet64,
                        maxCalls = state.Request.MaxModelCalls, maxSteps = state.Request.Policy.MaxStepsTotal,
                        repeatedStrategies = state.StrategyAttempts?.Count(a => a["repeated"]?.GetValue<bool>() == true),
                        contributions = state.Construction?.Checkpoints.Count(c => c.TaskIds.Count > 0),
                        transitions = state.RequestMeasurements?.Select(m => m.Transitions),
                        tasks = state.Plan is null ? 0 : Count(state.Plan.Root) + state.Plan.Groups.Sum(group => Count(group.Body)),
                        corrections = state.ReplanAttempts, rollbacks = state.Construction?.Invalidations.Count,
                        consultations = state.RequestMeasurements?.Count(m => m.Transitions?.Any(t =>
                            t.Signals?.Contains("evidence_consultation") == true) == true),
                        closedRequirements = state.Construction?.Compact?.Progress?.CompletedRequirements.Count,
                        modelCalls = state.ModelCalls,
                        firstDiagnostic, firstDiagnosticCall,
                        diagnostics = state.Diagnostics.Select(d => d.Code).ToArray(),
                        requests = state.RequestMeasurements?.Select(m => new
                        {
                            m.Phase, m.EstimatedInputTokens, m.Admission, m.Result, m.InputTokens, m.OutputTokens,
                            m.CompleteRequestBytes, m.InputLimit, m.LocalInputTokens, m.IssuedOutputTokens, m.Components, Reissued = m.ReissuedFrom is not null
                        })
                    }));
                    return;
                }
                await Task.Delay(350);
            }
        }
        finally { await app.StopAsync(); }
    }
}
