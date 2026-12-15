using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.AI.Core;
using GnOuGo.GithubCopilot.Core;
using GnOuGo.Agent.Server.SmartFlow;
using GnOuGo.Agent.Server.Configuration;
using GnOuGo.Agent.Mcp;
using GnOuGo.Agent.Mcp.Services;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Integrations;
using GnOuGo.Flow.Planning;
using GnOuGo.Planning.Examples;
using GnOuGo.KeyVault.Core;
using GnOuGo.KeyVault.Core.Data;
using GnOuGo.KeyVault.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.ML.Tokenizers;

/// <summary>One configured live model and one authorized spending ledger shared by planning and explicit live execution hosts.</summary>
internal sealed partial class KeyVaultBenchmarkModel : ILLMClient, ILLMCapabilityResolver, IPlanningConstructionAdmission, IDisposable
{
    public Task<int?> InputTokenAllowanceAsync(string? provider, string model, int outputTokens, CancellationToken ct)
        => ((ILLMCapabilityResolver)_client).InputTokenAllowanceAsync(Provider, Model, outputTokens, ct);
    public Task<int?> ImageTokenUpperBoundAsync(string? provider, string model, IReadOnlyList<WorkflowImage> images, CancellationToken ct)
        => ((ILLMCapabilityResolver)_client).ImageTokenUpperBoundAsync(Provider, Model, images, ct);
    public Task<bool?> SupportsVisionAsync(string? provider, string model, CancellationToken ct)
        => ((ILLMCapabilityResolver)_client).SupportsVisionAsync(Provider, Model, ct);

    public Task<bool?> SupportsStructuredOutputAsync(string? provider, string model, CancellationToken ct)
        => ((ILLMCapabilityResolver)_client).SupportsStructuredOutputAsync(Provider, Model, ct);
    public Task<IReadOnlyList<string>?> SupportedReasoningLevelsAsync(string? provider, string model, CancellationToken ct)
        => ((ILLMCapabilityResolver)_client).SupportedReasoningLevelsAsync(Provider, Model, ct);
    private readonly BenchmarkCampaign _campaign;
    private readonly LLMOptions _options;
    private readonly HttpClient _http;
    private readonly ILLMClient _client;
    private readonly IExchangeRateProvider _rates;
    private readonly IModelUsageCostEstimator _estimator;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, DateTimeOffset> _planningDeadlines = new(StringComparer.Ordinal);
    private bool _advisoryTokens;
    internal decimal RetainedExternalReservationsEur { get; set; }
    internal decimal ExecutionVerificationReserveEur { get; set; }

    internal void CaptureTokenPolicy(PlanningRequest request) => _advisoryTokens = PlanningTokenThresholds.Advisory(request);
    private static readonly TimeSpan MaxQuoteAge = new EcbExchangeRateProviderOptions().MaxQuoteAge;
    private readonly SemaphoreSlim _dispatchGate = new(1, 1);
    private static readonly Lazy<TiktokenTokenizer> ExecutionTokenizer = new(() => TiktokenTokenizer.CreateForEncoding("o200k_base"));
    internal KeyVaultBenchmarkModel(BenchmarkCampaign campaign, LLMOptions options,
        ILLMClient? client = null, IExchangeRateProvider? rates = null,
        IModelUsageCostEstimator? estimator = null, TimeProvider? time = null, HttpClient? http = null)
    {
        _campaign = campaign; _options = options;
        _http = http ?? LLMHttpClientFactory.Create(options.DangerousAcceptAnyServerCertificate, TimeSpan.FromMinutes(10));
        _client = client ?? new RoutingLLMClientAdapter(new RoutingLLMClient(options, RoutingLLMClient.CreateDefaultProviders(_http)));
        _time = time ?? TimeProvider.System;
        _rates = rates ?? new EcbExchangeRateProvider(_http, timeProvider: _time); _estimator = estimator ?? new ModelMetadataUsageCostEstimator(options);
    }
    internal string Model => _options.DefaultModel;
    internal string Provider => _options.DefaultProvider;
    internal IReadOnlyDictionary<string, McpServerOptions> McpServers => _options.McpServers;
    internal string ConfigurationFingerprint => HostFingerprint(_options);
    private static string HostFingerprint(LLMOptions options) => PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(options) +
        JsonSerializer.Serialize(new RoutingLLMClient(options, []).ResolveDeclaredMetadata(options.DefaultProvider, options.DefaultModel)));
    internal IReadOnlyDictionary<string, LLMModelMetadata>? PersistedModelOverrides { get; private init; }
    internal JsonObject MetadataSources { get; private init; } = new();
    internal bool AdvisoryFinancialForecasts { get; set; }
    internal JsonObject ConfigurationSources { get; private init; } = new();
    internal static Uri ResponsesRoute(Uri chat)
    {
        const string suffix = "/chat/completions";
        if (!chat.IsAbsoluteUri || !chat.AbsolutePath.EndsWith(suffix, StringComparison.Ordinal) || !string.IsNullOrEmpty(chat.UserInfo))
            throw new ArgumentException("An exact chat route is required; no alternate gateway or provider is inferred.");
        return new UriBuilder(chat) { Path = chat.AbsolutePath[..^suffix.Length] + "/responses" }.Uri;
    }
    // Read the exact completion ID from the original deployment. Never resubmit a generation.
    internal async Task<JsonObject> InspectStoredChatAsync(string requestId, CancellationToken ct)
    {
        var journal = await _campaign.LoadAsync(BenchmarkHttpJournal.Collection, requestId, ct);
        var wire = journal?["transport"];
        var settings = _options.ResolveProvider(Provider)!;
        var chat = new Uri(OpenAiEndpoints.ChatCompletions(settings.Url, settings.ApiVersion));
        if (wire?["RequestMethod"]?.ToString() != "POST" || wire["Endpoint"]?.ToString() != chat.ToString() ||
            wire["Attempts"] is not JsonArray attempts || attempts.LastOrDefault() is not JsonObject attempt ||
            attempt["ProviderResponseId"]?.ToString() is not { Length: > 0 and <= 256 } id ||
            !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') || attempt["Body"] is not null ||
            attempt["ProtocolComplete"]?.GetValue<bool>() == true ||
            JsonNode.Parse(wire["RequestBody"]!.ToString())?["messages"] is not JsonArray)
            throw new InvalidOperationException("Exact incomplete Chat Completions evidence on the captured deployment is required.");
        var uri = new UriBuilder(chat) { Path = chat.AbsolutePath.TrimEnd('/') + "/" + Uri.EscapeDataString(id) }.Uri;
        using var message = new HttpRequestMessage(HttpMethod.Get, uri);
        var token = await RouteTokenAsync(settings, ct);
        if (!string.IsNullOrWhiteSpace(token)) message.Headers.Authorization = new("Bearer", token);
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bound.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, bound.Token);
        await response.Content.LoadIntoBufferAsync(8 * 1024 * 1024, bound.Token);
        var body = await response.Content.ReadAsStringAsync(bound.Token);
        JsonNode? receipt = null;
        if (response.IsSuccessStatusCode)
        {
            receipt = JsonNode.Parse(body);
            if (receipt?["id"]?.ToString() != id || receipt["choices"] is not JsonArray { Count: > 0 })
                throw new InvalidDataException("Returned completion has no matching identity and choices.");
            await _campaign.SaveAsync("planning-evaluation-retrieved-chat", requestId, receipt.AsObject(), ct);
        }
        return new() { ["request_id"] = requestId, ["method"] = "GET", ["status"] = (int)response.StatusCode,
            ["response_sha256"] = PlanningGraphCompiler.Fingerprint(body), ["exact_completion"] = receipt is not null,
            ["usage_available"] = receipt?["usage"] is JsonObject, ["generation_dispatches"] = 0 };
    }

    private async Task<string?> RouteTokenAsync(ModelProviderOptions settings, CancellationToken ct)
    {
        var token = settings.ApiKey;
        if (string.IsNullOrWhiteSpace(token) && !string.IsNullOrWhiteSpace(settings.Issuer))
            token = await new GnOuGo.Auth.Core.OidcJwtApiKeyProvider(_http,
                new(settings.Issuer, settings.ClientId!, settings.Scopes!, settings.ClientSecret, settings.PrivateKeyPem)).GetApiKeyAsync(ct);
        return string.IsNullOrWhiteSpace(token) ? Environment.GetEnvironmentVariable("OPENAI_API_KEY") : token;
    }

    internal async Task<JsonObject> InspectResponsesRouteAsync(string run, CancellationToken ct)
    {
        var settings = _options.ResolveProvider(Provider)!;
        var chat = new Uri(OpenAiEndpoints.ChatCompletions(settings.Url, settings.ApiVersion));
        var responses = ResponsesRoute(chat);
        var token = await RouteTokenAsync(settings, ct);
        var results = new JsonArray(); var originals = new JsonArray();
        foreach (var method in new[] { HttpMethod.Options, HttpMethod.Get })
        {
            var address = method == HttpMethod.Get ? new UriBuilder(responses) { Path = responses.AbsolutePath + "/gnougo-route-check-" + Guid.NewGuid().ToString("N") }.Uri : responses;
            using var message = new HttpRequestMessage(method, address);
            if (!string.IsNullOrWhiteSpace(token)) message.Headers.Authorization = new("Bearer", token);
            using var bound = CancellationTokenSource.CreateLinkedTokenSource(ct); bound.CancelAfter(TimeSpan.FromSeconds(30));
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, bound.Token);
                var body = await response.Content.ReadAsStringAsync(bound.Token);
                originals.Add(new JsonObject { ["method"] = method.Method, ["endpoint"] = address.ToString(), ["status"] = (int)response.StatusCode,
                    ["body"] = body, ["elapsed_ms"] = elapsed.ElapsedMilliseconds });
                JsonNode? json = null; try { json = JsonNode.Parse(body); } catch (JsonException) { }
                results.Add(new JsonObject { ["method"] = method.Method, ["endpoint_sha256"] = PlanningGraphCompiler.Fingerprint(address.ToString()),
                    ["status"] = (int)response.StatusCode, ["body_sha256"] = PlanningGraphCompiler.Fingerprint(body),
                    ["gateway_error_code"] = json?["errorCode"]?.DeepClone(), ["elapsed_ms"] = elapsed.ElapsedMilliseconds });
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested)
            { results.Add(new JsonObject { ["method"] = method.Method, ["exception_type"] = ex.GetType().Name, ["elapsed_ms"] = elapsed.ElapsedMilliseconds }); }
        }
        await _campaign.SaveAsync("planning-evaluation-configuration", "protocol-inspection:" + run,
            new() { ["configured_background_protocol"] = settings.RequestPolicy.BackgroundProtocol.ToString(), ["same_gateway_prefix"] = true,
                ["model_dispatches"] = 0, ["http"] = originals }, ct);
        return new() { ["configured_background_protocol"] = settings.RequestPolicy.BackgroundProtocol.ToString(),
            ["same_gateway_prefix"] = true, ["model_dispatches"] = 0, ["http"] = results,
            ["limitation"] = "Read-only route checks do not prove background creation or durable retrieval. No generation or fallback route is attempted." };
    }
    internal async Task<JsonObject> ReasoningCapabilityProofAsync(string previousIdentity, string[] previousEfforts, CancellationToken ct)
    {
        if (previousEfforts.Length == 0 || previousEfforts.Any(string.IsNullOrWhiteSpace) || previousEfforts.Distinct(StringComparer.Ordinal).Count() != previousEfforts.Length)
            throw new ArgumentException("Supply the exact previous reasoning declaration.");
        var previous = await _campaign.LoadAsync("planning-evaluation-configuration", "configuration:" + previousIdentity, ct)
            ?? throw new PlanningConflictException("The exact prior deployment capture is missing.");
        var oldOptions = JsonSerializer.Deserialize<LLMOptions>(JsonSerializer.Serialize(_options))!;
        var key = ModelMetadataCatalog.ModelIdentityKey("openai", Model);
        if (!oldOptions.ModelOverrides.TryGetValue(key, out var oldOverride) || oldOverride.Capabilities.SupportedReasoningEfforts is not { } current)
            throw new PlanningConflictException("A capability correction requires the exact model override.");
        var after = current.ToArray();
        oldOverride.Capabilities.SupportedReasoningEfforts = [.. previousEfforts];
        var metadata = new RoutingLLMClient(oldOptions, []).ResolveDeclaredMetadata(Provider, Model);
        var oldHost = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(oldOptions) + JsonSerializer.Serialize(metadata));
        var oldMetadata = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(metadata));
        if (oldHost != previous["host_configuration_hash"]?.ToString() || oldMetadata != previous["declared_metadata_hash"]?.ToString() ||
            !JsonNode.DeepEquals(previous["configuration"], CampaignConfiguration()))
            throw new PlanningConflictException("Changing only the reasoning declaration does not reconstruct the funded host. Other settings, prices or limits changed.");
        return new() { ["previous_configuration_id"] = previousIdentity, ["previous_host_configuration_hash"] = oldHost,
            ["previous_declared_metadata_hash"] = oldMetadata, ["before"] = new JsonArray(previousEfforts.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()),
            ["after"] = new JsonArray(after.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()) };
    }
    internal async Task<JsonObject> StreamingTransportProofAsync(string previousIdentity, CancellationToken ct)
    {
        var previous = await _campaign.LoadAsync("planning-evaluation-configuration", "configuration:" + previousIdentity, ct)
            ?? throw new PlanningConflictException("The exact prior deployment capture is missing.");
        if (previous["configuration"] is not JsonObject configuration || !BenchmarkCampaign.OnlyStreamingTransportChanged(CampaignConfiguration(), configuration))
            throw new PlanningConflictException("The streaming amendment cannot change any other deployment setting.");
        var oldOptions = JsonSerializer.Deserialize<LLMOptions>(JsonSerializer.Serialize(_options))!;
        var oldProvider = oldOptions.ResolveProvider(Provider)!;
        var beforePolicy = configuration["request_policy"]!.Deserialize<LLMProviderRequestPolicyOptions>()!;
        oldProvider.RequestPolicy.StreamingMode = beforePolicy.StreamingMode;
        oldProvider.RequestPolicy.StreamingSupport = beforePolicy.StreamingSupport;
        // Other deployments must compare unchanged before restoring this exact deployment's override.
        oldProvider.ModelTransportOverrides = configuration["model_transport_overrides"]?.Deserialize<Dictionary<string, LLMModelTransportOptions>>();
        var metadata = new RoutingLLMClient(oldOptions, []).ResolveDeclaredMetadata(Provider, Model);
        var oldHost = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(oldOptions) + JsonSerializer.Serialize(metadata));
        var oldMetadata = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(metadata));
        if (oldHost != previous["host_configuration_hash"]?.ToString() || oldMetadata != previous["declared_metadata_hash"]?.ToString())
            throw new PlanningConflictException("Restoring only streaming settings does not reconstruct the funded host; another setting, tariff, model limit or retry policy changed.");
        return new() { ["previous_configuration_id"] = previousIdentity, ["previous_host_configuration_hash"] = oldHost,
            ["previous_declared_metadata_hash"] = oldMetadata, ["host_configuration_hash"] = ConfigurationFingerprint,
            ["before"] = BenchmarkCampaign.TransportProjection(configuration), ["after"] = BenchmarkCampaign.TransportProjection(CampaignConfiguration()) };
    }

    internal async Task<JsonObject> SdkTransportProofAsync(string previousIdentity, string previousValue, CancellationToken ct)
    {
        var previous = await _campaign.LoadAsync("planning-evaluation-configuration", "configuration:" + previousIdentity, ct)
            ?? throw new PlanningConflictException("The exact prior SDK deployment capture is missing.");
        if (!JsonNode.DeepEquals(previous["configuration"], CampaignConfiguration()) || previousValue is not ("absent" or "native") ||
            !_options.McpServers.TryGetValue(BenchmarkCampaign.SdkServer, out var current) ||
            current.EnvironmentVariables?.Any(p => p.Key.Equals(BenchmarkCampaign.SdkTransportKey, StringComparison.OrdinalIgnoreCase) &&
                p.Value == BenchmarkCampaign.SdkStructuredTransport) != true)
            throw new PlanningConflictException("Only the explicit SDK wire adapter can change in this amendment.");
        var restored = JsonSerializer.Deserialize<LLMOptions>(JsonSerializer.Serialize(_options))!;
        var server = restored.McpServers[BenchmarkCampaign.SdkServer];
        var transportKey = server.EnvironmentVariables!.Keys.Single(k => k.Equals(BenchmarkCampaign.SdkTransportKey, StringComparison.OrdinalIgnoreCase));
        if (previousValue == "absent") server.EnvironmentVariables.Remove(transportKey);
        else server.EnvironmentVariables[transportKey] = previousValue;
        var metadata = new RoutingLLMClient(restored, []).ResolveDeclaredMetadata(Provider, Model);
        string Host() => PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(restored) + JsonSerializer.Serialize(metadata));
        var oldHost = Host();
        // An exact hash proves a former null container; it never infers a setting.
        if (oldHost != previous["host_configuration_hash"]?.ToString() && previousValue == "absent" && server.EnvironmentVariables?.Count == 0)
        { server.EnvironmentVariables = null; oldHost = Host(); }
        var metadataHash = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(metadata));
        if (oldHost != previous["host_configuration_hash"]?.ToString() || metadataHash != previous["declared_metadata_hash"]?.ToString())
            throw new PlanningConflictException("Restoring only the SDK transport does not reconstruct the prior funded host.");
        return new() { ["previous_configuration_id"] = previousIdentity, ["previous_host_configuration_hash"] = oldHost,
            ["previous_declared_metadata_hash"] = metadataHash, ["host_configuration_hash"] = ConfigurationFingerprint,
            ["server"] = BenchmarkCampaign.SdkServer, ["environment_key"] = BenchmarkCampaign.SdkTransportKey,
            ["before"] = previousValue, ["after"] = BenchmarkCampaign.SdkStructuredTransport };
    }

    public async Task AdmitConstructionAsync(LLMRequest request, int inputTokenCeiling,
        IReadOnlyList<int> outputTokenCeilings, CancellationToken ct)
    {
        if (inputTokenCeiling <= 0 || outputTokenCeilings.Count < 1 || outputTokenCeilings.Any(v => v <= 0))
            throw new ArgumentException("Construction admission requires bounded navigation, draft and review ceilings.");
        await _dispatchGate.WaitAsync(ct);
        try
        {
            // Mirror the physical journal's conservative input bound. No request,
            // charge, reservation or receipt is created by this read-only preflight.
            decimal headroom = 0;
            JsonObject? quote = null;
            foreach (var output in outputTokenCeilings)
            {
                var exposure = _advisoryTokens
                    ? await InputTokenAllowanceAsync(Provider, Model, output, ct)
                        ?? throw BenchmarkCampaign.AdmissionFailure("declared_review_exposure")
                    : checked(3L * inputTokenCeiling);
                var price = AdmissionPrice(exposure, output);
                quote ??= await FreshQuoteAsync(price.Currency, ct, persist: false);
                if (quote["source_currency"]?.ToString() != price.Currency)
                    throw BenchmarkCampaign.AdmissionFailure("review_price_currency_changed");
                headroom = checked(headroom + ConvertCost(price, quote, beforeDispatch: true));
            }
            var accounting = await BenchmarkHttpJournal.AccountingAsync(_campaign, ct: ct);
            var ceiling = await _campaign.CostCeilingAsync(ct);
            if (accounting["cost_upper_bound_eur"]!.GetValue<decimal>() + headroom > ceiling)
                throw new WorkflowRuntimeException(ErrorCodes.LlmBudgetExceeded,
                    "The existing campaign allowance cannot cover the draft and mandatory construction reviews.",
                    details: new JsonObject { ["dispatch_status"] = "not_started", ["classification"] = "construction_review_allowance",
                        ["limit_kind"] = "estimated_cost", ["currency"] = "EUR", ["limit"] = ceiling });
        }
        finally { _dispatchGate.Release(); }
    }
    internal async Task CapturePlanningPolicyAsync(PlanningRequest request, CancellationToken ct, double activeMilliseconds = 0, TimeSpan? capturedElapsedLimit = null)
    {
        CaptureTokenPolicy(request);
        var value = new JsonObject { ["max_physical_attempts"] = PlanningTransportPolicies.Read(request) is null ? request.MaxModelCalls :
                Math.Min(request.MaxModelCalls, PlanningBudgetOptions.Parse(request.Options)?.MaxCalls ?? request.MaxModelCalls),
            ["max_input_tokens"] = request.Generation.MaxInputTokensPerRequest, ["max_output_tokens"] = request.Generation.MaxOutputTokens,
            ["max_corrections"] = request.MaxReplanAttempts, ["construction_preset"] = request.Options["construction_preset"]?.DeepClone(),
            ["llm_budget"] = request.Options["llm_budget"]?.DeepClone() };
        value["planning_format"] = 11;
        if (request.Options["application_llm_budget"]?["financialForecastMode"]?.ToString() == "experimental_warning")
            value["financial_forecast_mode"] = "experimental_warning";
        if (PlanningApplicationBudget.DiagnosticFunding(request) is { } funding)
            value["diagnostic_funding"] = funding.DeepClone();
        if (_campaign.ConfigurationId is { } configurationId) value["campaign_configuration"] = configurationId;
        value["construction_review_headroom"] = 2;
        value["construction_review_output_tokens"] = PlanningConstructionPhasePolicies.Resolve(request, "construction_local_judge").OutputTokens;
        value["construction_limits"] = request.Options["construction_limits"]?.DeepClone();
        foreach (var key in new[] { PlanningTransportPolicies.OptionName, "benchmark_planning_elapsed_ms", PlanningTokenThresholds.OptionName, PlanningTokenThresholds.OptimizationOptionName })
            if (request.Options[key] is { } captured) value[key] = captured.DeepClone();
        if (PlanningTransportPolicies.Read(request) is not null)
        {
            if (!double.IsFinite(activeMilliseconds) || activeMilliseconds < 0) throw new ArgumentOutOfRangeException(nameof(activeMilliseconds));
            // An elapsed deadline still permits settlement of an already received response.
            // The journal rejects every new physical attempt against this unchanged bound.
            var remaining = (capturedElapsedLimit ?? PlanningBenchmarkMeasurements.PlanningElapsedLimit(request)) - TimeSpan.FromMilliseconds(activeMilliseconds);
            var deadline = _time.GetUtcNow() + remaining;
            if (!_planningDeadlines.TryGetValue(request.SessionId, out var prior) || deadline < prior)
                _planningDeadlines[request.SessionId] = deadline;
        }
        if (capturedElapsedLimit is { } elapsed)
        {
            if (elapsed <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(capturedElapsedLimit));
            value["benchmark_planning_elapsed_ms"] = checked((long)elapsed.TotalMilliseconds);
            value["elapsed_limit_origin"] = "captured_server_session_budget";
        }
        var saved = await _campaign.LoadAsync("planning-evaluation-session-policy", request.SessionId, ct);
        if (saved is not null)
        {
            if (!JsonNode.DeepEquals(saved, value)) throw new PlanningConflictException("The captured session transport policy cannot change during recovery.");
            return;
        }
        if ((await _campaign.OwnedKeysAsync("planning-evaluation-requests", ct, request.SessionId + ":")).Count > 0)
            throw new PlanningConflictException("An issued run without its active-format policy cannot acquire new authority.");
        await _campaign.SaveAsync("planning-evaluation-session-policy", request.SessionId, value, ct);
    }
    internal async Task<JsonObject> ReadinessAsync(CancellationToken ct)
    {
        var metadata = new RoutingLLMClient(_options, []).ResolveDeclaredMetadata(Provider, Model);
        var planning = await InputTokenAllowanceAsync(Provider, Model, 32768, ct);
        var mapping = await InputTokenAllowanceAsync(Provider, Model, 8192, ct);
        JsonObject accounting;
        try
        {
            var price = AdmissionPrice(96000, 32768);
            var quote = await FreshQuoteAsync(price.Currency, ct, persist: false);
            accounting = new() { ["ready"] = true, ["quote"] = quote.DeepClone(),
                ["reservation_estimate_eur"] = ConvertCost(price, quote, beforeDispatch: true) };
        }
        catch (WorkflowRuntimeException ex) when (ex.Code == ErrorCodes.LlmBudgetUnverifiable)
        { accounting = new() { ["ready"] = false, ["error"] = ex.Code, ["details"] = ex.Details?.DeepClone() }; }
        var structured = await SupportsStructuredOutputAsync(Provider, Model, ct);
        var supportedReasoning = await SupportedReasoningLevelsAsync(Provider, Model, ct);
        var limitsReady = planning is > 0 && mapping is > 0;
        return new JsonObject { ["provider"] = Provider, ["model"] = Model, ["configuration_hash"] = ConfigurationFingerprint,
            ["structured_output_supported"] = structured, ["medium_reasoning_supported"] = supportedReasoning?.Contains("medium", StringComparer.OrdinalIgnoreCase),
            ["metadata_sources"] = MetadataSources.DeepClone(), ["declared_metadata_hash"] = metadata is null ? null : PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(metadata)),
            ["supports_reasoning_effort"] = metadata?.Capabilities.SupportsReasoningEffort,
            ["supported_reasoning_efforts"] = metadata?.Capabilities.SupportedReasoningEfforts is { } efforts
                ? new JsonArray(efforts.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()) : null,
            ["max_input_tokens"] = metadata?.MaxInputTokens, ["context_window_tokens"] = metadata?.ContextWindowTokens,
            ["max_output_tokens"] = metadata?.MaxOutputTokens, ["planning_input_allowance"] = planning is null ? null : Math.Min(96000, planning.Value),
            ["mapping_input_allowance"] = mapping is null ? null : Math.Min(96000, mapping.Value), ["model_calls"] = 0,
            ["accounting"] = accounting, ["ready"] = limitsReady && accounting["ready"]!.GetValue<bool>(),
            ["limitation"] = !limitsReady ? "Exact deployment limits (MaxInputTokens, ContextWindowTokens and MaxOutputTokens) are required; no nearby-model or campaign-limit fallback is permitted."
                : accounting["ready"]!.GetValue<bool>() ? null : "Verified pricing and a fresh currency quote are required before external work." };
    }

    internal static void RequireReady(JsonObject readiness)
    {
        if (readiness["ready"]?.GetValue<bool>() == true) return;
        throw BenchmarkCampaign.AdmissionFailure(readiness["accounting"]?["details"]?["reason"]?.ToString() ?? "deployment_allowance_unavailable");
    }

    private ModelUsageCostEstimate AdmissionPrice(long input, long output)
    {
        var price = _estimator.EstimateCostWithCurrency(Model, input, output, Provider);
        if (price is null || price.Amount < 0 || string.IsNullOrEmpty(price.Currency) || price.Currency.Length != 3 || price.Currency.Any(c => c is < 'A' or > 'Z'))
            throw BenchmarkCampaign.AdmissionFailure("model_price_unavailable");
        return price;
    }

    private bool ValidQuote(JsonObject quote, string currency, bool fresh)
    {
        try
        {
            var date = quote["as_of_utc"]!.GetValue<DateTimeOffset>();
            return quote["source_currency"]?.ToString() == currency && quote["target_currency"]?.ToString() == "EUR"
                && quote["rate"]!.GetValue<decimal>() > 0 && !string.IsNullOrWhiteSpace(quote["source"]?.ToString())
                && date != default && date <= _time.GetUtcNow() && (!fresh || _time.GetUtcNow() - date <= MaxQuoteAge);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or NullReferenceException) { return false; }
    }

    private async Task<JsonObject> FreshQuoteAsync(string currency, CancellationToken ct, bool persist = true)
    {
        const string collection = "planning-evaluation-exchange-rates";
        var key = currency + "-EUR";
        var cached = await _campaign.LoadAsync(collection, key, ct);
        if (cached is not null && ValidQuote(cached, currency, fresh: true)) return cached;
        CurrencyExchangeQuote? quote;
        try { quote = await _rates.GetQuoteAsync(currency, "EUR", ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        { throw BenchmarkCampaign.AdmissionFailure("currency_quote_unavailable"); }
        if (quote is null) throw BenchmarkCampaign.AdmissionFailure("currency_quote_unavailable");
        var result = new JsonObject { ["source_currency"] = quote.SourceCurrency, ["target_currency"] = quote.TargetCurrency,
            ["rate"] = quote.Rate, ["as_of_utc"] = quote.AsOfUtc, ["source"] = quote.Source };
        if (!ValidQuote(result, currency, fresh: true)) throw BenchmarkCampaign.AdmissionFailure("currency_quote_invalid_or_stale");
        if (persist) await _campaign.SaveAsync(collection, key, result, ct);
        return result;
    }

    private static decimal ConvertCost(ModelUsageCostEstimate price, JsonObject quote, bool beforeDispatch)
    {
        try { return checked(price.Amount * quote["rate"]!.GetValue<decimal>()); }
        catch (OverflowException) when (beforeDispatch) { throw BenchmarkCampaign.AdmissionFailure("currency_conversion_overflow"); }
    }

    private async Task<BenchmarkHttpJournal> PrepareAdmissionAsync(string requestId, long input, long output, int? sessionLimit, CancellationToken ct,
        int reviewCount = 0, long reviewInput = 0, int reviewOutput = 0, JsonObject? effectiveTransportPolicy = null,
        PlanningSession? activePlanning = null)
    {
        using var admission = LiveStageTiming.Source.StartActivity("financial_admission");
        if (RetainedExternalReservationsEur < 0) throw new ArgumentOutOfRangeException(nameof(RetainedExternalReservationsEur));
        if (RetainedExternalReservationsEur > 0)
        {
            effectiveTransportPolicy = effectiveTransportPolicy?.DeepClone().AsObject() ?? new JsonObject();
            effectiveTransportPolicy["retained_external_reservations_eur"] = RetainedExternalReservationsEur;
        }
        var existing = await _campaign.LoadAsync(BenchmarkHttpJournal.Collection, requestId, ct);
        if (existing is not null)
        {
            if (existing["effective_transport_policy"] is { } retainedPolicy &&
                !JsonNode.DeepEquals(retainedPolicy, effectiveTransportPolicy))
                throw new InvalidOperationException("The captured effective request transport policy changed.");
            // Never reconstruct an historical admission from today's quote or relax unknown completion.
            if (existing["exchange_quote"] is not JsonObject saved ||
                !ValidQuote(saved, saved["source_currency"]?.ToString() ?? "", fresh: false))
                throw new InvalidOperationException("The issued request has no verified exchange quote; retain it for explicit recovery.");
            var restored = new BenchmarkHttpJournal(_campaign, requestId, existing["input_ceiling"]!.GetValue<long>(), existing["output_ceiling"]!.GetValue<long>(),
                existing["cost_ceiling_eur"]!.GetValue<decimal>(), sessionLimit,
                existing["construction_review_cost_headroom_eur"]?.GetValue<decimal>() ?? 0,
                existing["construction_review_attempt_headroom"]?.GetValue<int>() ?? 0,
                existing["effective_transport_policy"]?.AsObject(), _time, activePlanning);
            if (activePlanning is not null && existing["transport"]?["Attempts"] is JsonArray { Count: 0 })
                await restored.VerifyFirstPlanningCostAsync(ct);
            return restored;
        }
        var price = AdmissionPrice(input, output);
        var quote = await FreshQuoteAsync(price.Currency, ct);
        var reviewHeadroom = 0m;
        if (reviewCount > 0)
        {
            var reviewPrice = AdmissionPrice(reviewInput, reviewOutput);
            if (reviewPrice.Currency != price.Currency) throw BenchmarkCampaign.AdmissionFailure("review_price_currency_changed");
            reviewHeadroom = checked(reviewCount * ConvertCost(reviewPrice, quote, true));
        }
        var journal = new BenchmarkHttpJournal(_campaign, requestId, input, output, ConvertCost(price, quote, true), sessionLimit,
            reviewHeadroom, reviewCount, effectiveTransportPolicy, _time, activePlanning);
        await journal.PrepareAsync(ct, quote);
        // Record a first-attempt refusal before the campaign publishes a logical spending intent.
        await journal.VerifyFirstPlanningCostAsync(ct);
        return journal;
    }

    private async Task<decimal> CompletedCostAsync(string requestId, long input, long output)
    {
        var record = await _campaign.LoadAsync(BenchmarkHttpJournal.Collection, requestId, CancellationToken.None);
        var quote = record?["exchange_quote"] as JsonObject;
        var price = _estimator.EstimateCostWithCurrency(Model, input, output, Provider);
        if (price is null || price.Amount < 0 || quote is null || !ValidQuote(quote, price.Currency, fresh: false))
            throw new InvalidOperationException("The completed request cannot be settled using its admitted pricing currency and quote.");
        return ConvertCost(price, quote, false);
    }
    internal static void ApplyUserMetadata(LLMOptions options, IReadOnlyDictionary<string, LLMModelMetadata>? overrides, string provider, string? model)
    {
        if (!string.Equals(options.DefaultProvider, provider, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(options.DefaultModel) || model is not null && options.DefaultModel != model)
            throw new InvalidOperationException("The configured provider/model does not match the evaluation pin.");
        // Same precedence as Server startup. Persisted user defaults cannot switch a pinned campaign.
        var runtime = new LLMRuntimeOptionsStore(Options.Create(options), NullLogger<LLMRuntimeOptionsStore>.Instance);
        foreach (var item in overrides ?? new Dictionary<string, LLMModelMetadata>()) runtime.UpsertModelOverride(item.Key, item.Value);
        options.ModelOverrides = runtime.Current.ModelOverrides;
    }
    internal static async Task<KeyVaultBenchmarkModel> CreateAsync(string providerName, string? expectedModel, BenchmarkCampaign campaign, string root, CancellationToken ct, bool pinConfiguration = true, string? campaignConfiguration = null)
    {
        var services = new ServiceCollection(); services.AddLogging();
        var vault = WorkspaceDatabasePath(root, null, KeyVaultDatabasePathResolver.DefaultRelativePath);
        services.AddDbContext<KeyVaultDbContext>(o => o.UseSqlite("Data Source=" + vault)); services.AddScoped<KeyVaultService>();
        await using var provider = services.BuildServiceProvider();
        // Bundled definitions are host defaults; KeyVault applies the same current
        // per-server overrides as Agent.Server. No credentials are printed/exported.
        var hostDefaults = Path.Combine("src", "GnOuGo.Agent.Server", "appsettings.json");
        var host = File.Exists(hostDefaults) ? JsonNode.Parse(await File.ReadAllTextAsync(hostDefaults, ct)) : null;
        var baseline = host?["LLM"]?.Deserialize<LLMOptions>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
        baseline.DefaultProvider = providerName; baseline.DefaultModel = expectedModel ?? "";
        var bundled = host?["BundledMcp"]?.Deserialize<BundledMcpSettings>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
        var config = new KeyVaultRuntimeConfigStore(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<KeyVaultRuntimeConfigStore>.Instance,
            Options.Create(bundled), Options.Create(new KeyVaultSettings { DatabasePath = vault }));
        var options = await config.BuildEffectiveOptionsAsync(baseline, ct);
        var database = WorkspaceDatabasePath(root, host?["Agent"]?["DatabasePath"]?.GetValue<string>(), AgentMcpHostingExtensions.DefaultDatabasePath);
        IReadOnlyDictionary<string, LLMModelMetadata>? userOverrides = null;
        if (File.Exists(database))
        {
            var userServices = new ServiceCollection(); userServices.AddLogging(); userServices.AddAgentMcpPersistence(database);
            await using var userProvider = userServices.BuildServiceProvider();
            await using var userScope = userProvider.CreateAsyncScope();
            userOverrides = (await userScope.ServiceProvider.GetRequiredService<IUserConfigRepository>().GetAsync(ct: ct)).ModelOverrides;
        }
        ApplyUserMetadata(options, userOverrides, providerName, expectedModel);
        var sources = new JsonObject { ["host_metadata_files"] = options.ModelMetadataFiles.Count,
            ["host_overrides_hash"] = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(baseline.ModelOverrides)),
            ["persisted_user_config_available"] = File.Exists(database), ["persisted_override_count"] = userOverrides?.Count ?? 0,
            ["persisted_overrides_hash"] = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(userOverrides)) };
        var settings = options.ResolveProvider(options.DefaultProvider) ?? throw new InvalidOperationException("No configured provider.");
        var providerSources = new JsonObject();
        foreach (var secret in KeyVaultConfigNaming.SelectPreferredSecrets(await config.ListSecretsAsync(ct), KeyVaultConfigSecretKind.LlmProvider))
        {
            var text = await config.GetSecretValueAsync(secret.Key, ct);
            if (text is null || JsonNode.Parse(text) is not JsonObject entry) continue;
            string? Field(string name) => entry.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value?.ToString();
            var name = Field("provider") ?? KeyVaultConfigNaming.TryGetLogicalName(KeyVaultConfigSecretKind.LlmProvider, secret.Key);
            if (!string.Equals(name, options.DefaultProvider, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(Field("url"))) continue;
            providerSources["endpoint"] = "keyvault_provider_configuration";
            if (!string.IsNullOrWhiteSpace(Field("model"))) providerSources["model"] = "keyvault_provider_configuration";
            if (LlmGenerationProtocol.Read(entry) is not null) providerSources["request_policy.BackgroundProtocol"] = "keyvault_provider_configuration";
            if (entry.ContainsKey("streamingMode")) providerSources["request_policy.StreamingMode"] = "keyvault_provider_configuration";
            if (entry.ContainsKey("streamingSupport")) providerSources["request_policy.StreamingSupport"] = "keyvault_provider_configuration";
            if (entry.ContainsKey("modelTransportOverrides")) providerSources["model_transport_overrides"] = "keyvault_provider_configuration";
            if (entry.ContainsKey("retryPolicy")) providerSources["retry_policy"] = "keyvault_provider_configuration";
        }
        var provenance = DescribeConfigurationSources(host, providerName, providerSources);
        var result = new KeyVaultBenchmarkModel(campaign, options) { MetadataSources = sources, ConfigurationSources = provenance, PersistedModelOverrides = userOverrides };
        if (!pinConfiguration && campaignConfiguration is null) return result;
        try
        {
            // Preserve the initial configuration; amendments never rewrite the initial pin.
            if (campaignConfiguration is null) await campaign.PinAsync(result.CampaignConfiguration(), ct);
            else await campaign.SelectConfigurationAsync(campaignConfiguration, result.CampaignConfiguration(), result.ConfigurationFingerprint, ct);
            var retryConfiguration = JsonSerializer.SerializeToNode(settings.RetryPolicy)!.AsObject();
            var pinnedRetry = await campaign.LoadAsync("planning-evaluation-configuration", "http-retry-policy", ct);
            if (pinnedRetry is not null && !JsonNode.DeepEquals(pinnedRetry, retryConfiguration))
                throw new InvalidOperationException("The campaign HTTP retry policy changed.");
            if (pinnedRetry is null)
            {
                if (!pinConfiguration) throw new PlanningConflictException("The original campaign retry policy is missing.");
                await campaign.SaveAsync("planning-evaluation-configuration", "http-retry-policy", retryConfiguration, ct);
            }
            return result;
        }
        catch { result.Dispose(); throw; }
    }
    internal static JsonObject DescribeConfigurationSources(JsonNode? host, string provider, JsonObject keyVaultSources)
    {
        var policy = host?["LLM"]?["Models"]?[provider]?["RequestPolicy"] as JsonObject;
        var result = new JsonObject { ["provider"] = "campaign_provider_pin", ["model"] = "expected_model_argument",
            ["endpoint"] = "host_configuration", ["metadata"] = "bundled_catalog_and_host_overrides_then_persisted_user_overrides",
            ["environment"] = "not applied by the campaign loader; Server configuration providers are reported separately",
            ["historical_host_options"] = "unavailable" };
        foreach (var field in new[] { "BillingServiceTier", "BillingRegionalProcessing", "BillingCacheRetention", "BackgroundProtocol", "UnspecifiedOutputTokens", "DefaultMaxOutputTokens", "MaxOutputTokensCap", "StreamingMode", "StreamingSupport" })
            result["request_policy." + field] = policy?.Any(p => string.Equals(p.Key, field, StringComparison.OrdinalIgnoreCase)) == true ? "host_configuration" : "code_default";
        foreach (var pair in keyVaultSources) result[pair.Key] = pair.Value?.DeepClone();
        return result;
    }
    internal JsonObject CampaignConfiguration()
    {
        var configured = _options.ResolveProvider(Provider)!;
        var result = new JsonObject { ["provider"] = Provider, ["model"] = Model,
            ["endpoint"] = configured.Url, ["request_policy"] = JsonSerializer.SerializeToNode(configured.RequestPolicy),
            ["reasoning"] = "medium", ["max_input_tokens"] = 96_000, ["max_output_tokens"] = 32_768,
            ["max_calls"] = 8, ["max_repairs"] = 2, ["cost_ceiling_eur"] = 50 };
        if (configured.ModelTransportOverrides is not null) result["model_transport_overrides"] = JsonSerializer.SerializeToNode(configured.ModelTransportOverrides);
        return result;
    }

    internal static string WorkspaceDatabasePath(string root, string? configuredPath, string defaultPath)
        => Path.GetFullPath(Path.Combine(Path.GetFullPath(root), string.IsNullOrWhiteSpace(configuredPath) ? defaultPath : configuredPath));
    internal static IKeyVaultRecordStore WorkspaceRecords(string root)
        => KeyVaultRecordStoreFactory.CreateWorkspaceStore(WorkspaceDatabasePath(root, null, KeyVaultDatabasePathResolver.DefaultRelativePath), root);
    internal static LLMRequest CreateDispatchRequest(LLMRequest request, string provider, string model, bool execution = false, bool advisoryTokens = false)
    {
        if (request.Tools is { Count: > 0 })
            throw new InvalidOperationException("Benchmark recovery permits only side-effect-free generation without tools.");
        var dispatched = JsonSerializer.Deserialize(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest), PlanningJsonContext.Default.LLMRequest)!;
        dispatched.Provider = provider; dispatched.Model = model;
        dispatched.Images = request.Images;
        // Planning uses the pinned transport policy; runtime bindings may impose
        // a stricter invocation allowance that the harness must preserve.
        dispatched.DisableTransportRetries = execution && request.DisableTransportRetries;
        // The planner may prefer background generation. This adapter owns synchronous HTTP
        // recovery; change only its dispatch copy, never the durable planner reservation.
        dispatched.UseBackgroundMode = false;
        if (execution)
        {
            if (dispatched.MaxTokens is <= 0 || dispatched.MaxTokens > 32768 && !advisoryTokens)
                throw new GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException(GnOuGo.Flow.Core.Models.ErrorCodes.LlmBudgetExceeded,
                    "Execution request exceeds the campaign output allowance.", details: new JsonObject
                    {
                        ["classification"] = "request_output_allowance", ["dispatch_status"] = "not_started",
                        ["limit_kind"] = "output_tokens", ["limit"] = 32768, ["current"] = dispatched.MaxTokens,
                        ["measurement"] = "declared_output_tokens"
                    });
            if (advisoryTokens && dispatched.MaxTokens is int outputAllowance && outputAllowance > 32768)
                PlanningTokenThresholds.Warn("execution", "declared_output_tokens", outputAllowance, 32768);
            var estimate = ExecutionInputEstimate(JsonSerializer.Serialize(dispatched, PlanningJsonContext.Default.LLMRequest));
            if (estimate > 96000 && advisoryTokens) PlanningTokenThresholds.Warn("execution", "estimated_input_tokens", estimate, 96000);
            if (estimate > 96000 && !advisoryTokens)
                throw new GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException(GnOuGo.Flow.Core.Models.ErrorCodes.LlmBudgetExceeded,
                    "Execution request exceeds the campaign input allowance.", details: new JsonObject
                    {
                        ["classification"] = "request_input_allowance", ["dispatch_status"] = "not_started",
                        ["limit_kind"] = "input_tokens", ["limit"] = 96000, ["current"] = estimate,
                        ["measurement"] = "conservative_token_estimate"
                    });
        }
        return dispatched;
    }
    public Task<LLMResponse> CallAsync(LLMRequest request, CancellationToken ct) => CallBoundedAsync(request, false, ct);
    internal async Task RecoverSavedResponseAsync(LLMRequest request, CancellationToken ct)
    {
        var policy = await _campaign.LoadAsync("planning-evaluation-session-policy", request.ClientRequestId!.Split(':')[0], ct);
        if (policy?[PlanningTransportPolicies.OptionName] is null ||
            await _campaign.LoadAsync("planning-evaluation-receipts", request.ClientRequestId, ct) is not null) return;
        var record = await _campaign.LoadAsync(BenchmarkHttpJournal.Collection, request.ClientRequestId, ct);
        var last = record?["transport"]?["Attempts"]?.AsArray().LastOrDefault();
        if (last?["Status"]?.GetValue<int>() is >= 200 and < 300 && last["Body"] is not null && last["Failure"] is null)
            await CallAsync(request, ct);
    }
    internal Task<LLMResponse> CallExecutionAsync(LLMRequest request, CancellationToken ct, int? attemptTimeoutLimitMilliseconds = null, JournaledModelBudget? budget = null)
        => CallBoundedAsync(request, true, ct, attemptTimeoutLimitMilliseconds, budget);
    private async Task<LLMResponse> CallBoundedAsync(LLMRequest request, bool execution, CancellationToken ct, int? attemptTimeoutLimitMilliseconds = null, JournaledModelBudget? budget = null)
    {
        await _dispatchGate.WaitAsync(ct);
        try { return await DispatchAsync(request, ct, execution, attemptTimeoutLimitMilliseconds, budget); }
        finally { _dispatchGate.Release(); }
    }

    private LLMProviderRetryPolicyOptions RuntimeRetryPolicy(JsonObject? captured = null, int? attemptTimeoutLimitMilliseconds = null)
    {
        var policy = captured?["effective_retry_policy"]?.Deserialize(LLMHttpRetryJsonContext.Default.LLMProviderRetryPolicyOptions)
            ?? _options.ResolveProvider(Provider)!.RetryPolicy.Clone();
        policy.MaxAttempts = Math.Min(policy.MaxAttempts, 3);
        policy.MaxUncertainRetries = 0;
        if (captured is null) policy.AttemptTimeoutMilliseconds = Math.Min(policy.AttemptTimeoutMilliseconds, 270_000);
        if (attemptTimeoutLimitMilliseconds is { } limit)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
            policy.AttemptTimeoutMilliseconds = Math.Min(policy.AttemptTimeoutMilliseconds, limit);
        }
        return policy;
    }

    private JsonObject RuntimeTransportPolicy(string mode, LLMRequest request, int? attemptTimeoutLimitMilliseconds = null, int? maximumAttempts = null)
    {
        var policy = RuntimeRetryPolicy(attemptTimeoutLimitMilliseconds: attemptTimeoutLimitMilliseconds);
        policy.MaxAttempts = Math.Min(policy.MaxAttempts, request.DisableTransportRetries ? 1 : maximumAttempts ?? policy.MaxAttempts);
        return new()
        {
            ["version"] = 2, ["mode"] = mode, ["disable_transport_retries"] = policy.MaxAttempts == 1,
            ["request_hash"] = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest)),
            ["allow_http_recovery"] = true,
            ["effective_retry_policy"] = JsonSerializer.SerializeToNode(policy, LLMHttpRetryJsonContext.Default.LLMProviderRetryPolicyOptions)
        };
    }

    // A saved logical request is not permission to repeat an unresolved physical attempt.
    // Check identity before the campaign's historical receipt fast path; never rewrite its policy.
    private async Task<JsonObject?> RuntimeJournalAsync(LLMRequest request, CancellationToken ct, string? sdkWireFingerprint = null)
    {
        var id = request.ClientRequestId ?? throw new InvalidOperationException("Runtime inference requires an exact request identity.");
        var original = await _campaign.LoadAsync("planning-evaluation-requests", id, ct);
        var receipt = await _campaign.LoadAsync("planning-evaluation-receipts", id, ct);
        if (original is not null && !JsonNode.DeepEquals(original, JsonSerializer.SerializeToNode(request, PlanningJsonContext.Default.LLMRequest)) ||
            receipt is not null && original is null)
            throw new InvalidOperationException("The original runtime request does not match its retained identity.");
        var journal = await _campaign.LoadAsync(BenchmarkHttpJournal.Collection, id, ct);
        if (journal?["effective_transport_policy"] is JsonObject policy &&
            journal["effective_transport_policy_hash"]?.ToString() != PlanningGraphCompiler.Fingerprint(policy.ToJsonString()))
            throw new InvalidOperationException("The retained runtime transport policy hash changed.");
        var captured = journal?["effective_transport_policy"] as JsonObject;
        if (BenchmarkHttpJournal.IsRuntimePolicy(captured))
        {
            if (captured!["request_hash"]?.ToString() != PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest)) ||
                (captured["mode"]?.ToString() is "sdk_proxy_single_attempt" or "sdk_proxy_confirmed_retry") != (sdkWireFingerprint is not null) ||
                sdkWireFingerprint is not null && captured["wire_fingerprint"]?.ToString() != sdkWireFingerprint)
                throw new InvalidOperationException("The captured runtime admission does not match this exact request and upstream.");
        }
        else if (captured?["mode"]?.ToString() == "sdk_proxy_single_attempt" ||
            sdkWireFingerprint is not null && (journal is not null || original is not null || receipt is not null))
            throw new InvalidOperationException("Historical SDK evidence does not establish the exact upstream; automatic recovery is forbidden.");
        if (receipt is not null) return journal;
        if (journal is null)
        {
            if (original is not null) throw new InvalidOperationException("The reserved runtime request has no recoverable HTTP journal.");
            return null;
        }
        var attempts = journal["transport"]?["Attempts"] as JsonArray
            ?? throw new InvalidOperationException("The runtime HTTP journal is incomplete.");
        if (attempts.Count == 0 && BenchmarkHttpJournal.IsRuntimePolicy(journal["effective_transport_policy"] as JsonObject)) return journal;
        if (attempts.LastOrDefault() is JsonObject last && last["Status"]?.GetValue<int>() is >= 200 and < 300 &&
            last["Body"] is not null && last["Failure"] is null && original is not null) return journal;
        if (captured?["mode"]?.ToString() is "runtime_confirmed_retry" or "sdk_proxy_confirmed_retry" &&
            original is not null && attempts.LastOrDefault() is JsonObject transient && transient["Status"]?.GetValue<int>() is 429 or 500 or 502 or 503 or 504 &&
            transient["Failure"] is null && transient["ResponseBodyComplete"]?.GetValue<bool>() == true &&
            transient["Body"] is not null && transient["RetryDecision"]?.ToString() != "cancelled; no retry")
            return journal; // AI.Core rechecks classification, stored delay and attempt count before admission.
        throw new InvalidOperationException("Runtime inference has no exact completed response; another dispatch is forbidden.");
    }

    private async Task<LLMResponse> DispatchAsync(LLMRequest request, CancellationToken ct, bool execution = false, int? attemptTimeoutLimitMilliseconds = null, JournaledModelBudget? budget = null)
    {
        if (AdvisoryFinancialForecasts && RetainedExternalReservationsEur > 0 && !await HasSavedResponseAsync(request, ct))
            await _campaign.RequireRetainedApplicationHoldsAsync(RetainedExternalReservationsEur, ct, requireComplete: true);
        var runtimeJournal = execution ? await RuntimeJournalAsync(request, ct) : null;
        var policy = execution ? null : await _campaign.LoadAsync("planning-evaluation-session-policy", request.ClientRequestId!.Split(':')[0], ct);
        var incremental = policy?["construction_review_headroom"]?.GetValue<int>() > 0;
        var planning = policy is null ? null : PlanningFromPolicy(policy);
        var advisoryTokens = execution ? _advisoryTokens : planning is not null && PlanningTokenThresholds.Advisory(planning);
        var capturedTransport = planning is null ? null : PlanningTransportPolicies.Read(planning);
        if (capturedTransport is not null) PlanningTransportPolicies.ValidateIssued(request, planning!);
        if (capturedTransport is not null && await _campaign.LoadAsync("planning-evaluation-requests", request.ClientRequestId!, ct) is { } reserved &&
            !JsonNode.DeepEquals(reserved, JsonSerializer.SerializeToNode(request, PlanningJsonContext.Default.LLMRequest)))
            throw new InvalidOperationException("The reserved request changed.");
        var dispatched = CreateDispatchRequest(request, Provider, Model, execution, advisoryTokens);
        if (execution && BenchmarkHttpJournal.IsRuntimeSingleAttempt(runtimeJournal?["effective_transport_policy"] as JsonObject))
            dispatched.DisableTransportRetries = true;
        if (incremental && capturedTransport is null) dispatched.DisableTransportRetries = true;
        else if (capturedTransport is not null) dispatched.DisableTransportRetries = request.DisableTransportRetries;
        var retryPolicy = capturedTransport is null ? _options.ResolveProvider(Provider)!.RetryPolicy.Clone() : new LLMProviderRetryPolicyOptions
        {
            MaxAttempts = capturedTransport.MaxAttempts, MaxUncertainRetries = capturedTransport.MaxUncertainRetries,
            AttemptTimeoutMilliseconds = capturedTransport.AttemptTimeoutMilliseconds,
            BaseDelayMilliseconds = capturedTransport.BaseDelayMilliseconds, MaxDelayMilliseconds = capturedTransport.MaxDelayMilliseconds,
            MaxTotalDelayMilliseconds = capturedTransport.MaxTotalDelayMilliseconds
        };
        if (dispatched.DisableTransportRetries) retryPolicy.MaxAttempts = 1;
        var reviewCount = capturedTransport is not null ? request.RequiredReviewCalls!.Value :
            request.StructuredOutputSchema?["properties"]?["findings"] is null ? policy?["construction_review_headroom"]?.GetValue<int>() ?? 0 : 0;
        var reviewInput = planning is null ? 0 : 3L * PlanningConstructionInputPolicy.EffectiveLimit(planning, "construction_local_judge");
        var reviewOutput = policy?["construction_review_output_tokens"]?.GetValue<int>() ?? 0;
        if (advisoryTokens && reviewCount > 0)
            reviewInput = await InputTokenAllowanceAsync(Provider, Model, reviewOutput, ct)
                ?? throw BenchmarkCampaign.AdmissionFailure("declared_review_exposure");
        JsonObject? effectiveTransportPolicy = new JsonObject
        {
            ["version"] = capturedTransport is null ? 1 : 2, ["disable_transport_retries"] = dispatched.DisableTransportRetries,
            ["allow_http_recovery"] = capturedTransport is not null || !incremental,
            ["effective_retry_policy"] = JsonSerializer.SerializeToNode(retryPolicy, LLMHttpRetryJsonContext.Default.LLMProviderRetryPolicyOptions)
        };
        if (execution)
            effectiveTransportPolicy = runtimeJournal is null ? RuntimeTransportPolicy("runtime_confirmed_retry", request, attemptTimeoutLimitMilliseconds) :
                runtimeJournal["effective_transport_policy"]?.DeepClone().AsObject();
        if (capturedTransport is not null)
        {
            if (planning!.Options[PlanningTokenThresholds.OptionName] is { } tokenMode)
                effectiveTransportPolicy![PlanningTokenThresholds.OptionName] = tokenMode.DeepClone();
            if (PlanningTokenThresholds.OptimizationAdvisory(planning!))
                effectiveTransportPolicy![PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
            effectiveTransportPolicy!["planning_transport_policy"] = policy![PlanningTransportPolicies.OptionName]!.DeepClone();
            effectiveTransportPolicy["max_total_tokens"] = advisoryTokens
                ? PlanningBudgetOptions.Parse(planning!.Options)?.MaxTotalTokens ?? 15_000_000L
                : Math.Min(15_000_000L, PlanningBudgetOptions.Parse(planning!.Options)?.MaxTotalTokens ?? 15_000_000L);
            effectiveTransportPolicy["max_elapsed_ms"] = (long)PlanningBenchmarkMeasurements.PlanningElapsedLimit(planning).TotalMilliseconds;
            effectiveTransportPolicy["review_token_headroom"] = checked(reviewCount * (reviewInput + reviewOutput));
            var retainedTransport = (await _campaign.LoadAsync(BenchmarkHttpJournal.Collection, request.ClientRequestId!, ct))?["effective_transport_policy"];
            if (retainedTransport?["deadline_utc"] is { } retainedDeadline)
                effectiveTransportPolicy["deadline_utc"] = retainedDeadline.DeepClone();
            else if (_planningDeadlines.TryGetValue(request.ClientRequestId!.Split(':')[0], out var deadline))
                effectiveTransportPolicy["deadline_utc"] = deadline.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            else throw new InvalidOperationException("Capture the remaining planning duration before dispatch.");
        }
        BenchmarkHttpJournal? journal = null;
        RuntimeBudgetJournal? budgetJournal = null;
        var result = await _campaign.CallAsync(request, async token =>
        {
            var json = JsonSerializer.Serialize(dispatched, PlanningJsonContext.Default.LLMRequest);
            var phaseInputLimit = PlanningInputLimit(policy, request);
            RequirePlanningPhasePolicy(policy, request);
            var retained = capturedTransport is null ? null : await _campaign.LoadAsync(BenchmarkHttpJournal.Collection, request.ClientRequestId!, token);
            var last = retained?["transport"]?["Attempts"]?.AsArray().LastOrDefault();
            if (capturedTransport is not null && !(last?["Status"]?.GetValue<int>() is >= 200 and < 300 &&
                last["Body"] is not null && last["Failure"] is null))
                await ModelRequestAdmission.ValidateAsync(request, this, phaseInputLimit, "planning", token, advisoryTokens);
            if (execution)
                await ModelRequestAdmission.ValidateAsync(dispatched, this, int.MaxValue, "execution", token);
            var output = dispatched.MaxTokens ?? 32_768;
            var input = Math.Max(phaseInputLimit, Encoding.UTF8.GetByteCount(json));
            // Use the same image exposure for the campaign journal and the workflow budget.
            if (dispatched.Images is { Count: > 0 })
                input = await ModelRequestAdmission.VisionInputCeilingAsync(dispatched, this, output, token)
                    ?? throw new InvalidOperationException("Vision requires a declared input capacity for financial admission.");
            // Match the retained planning estimator, including the issued envelope rather than only its prompt.
            var estimatedPlanningInput = ((long)Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest)) + 2) / 3 + 256;
            if (policy is not null && (output > policy["max_output_tokens"]!.GetValue<int>() ||
                estimatedPlanningInput > phaseInputLimit && !advisoryTokens))
                throw BenchmarkCampaign.AdmissionFailure("captured_session_request_allowance");
            var priorAttempts = (runtimeJournal?["transport"]?["Attempts"] as JsonArray)?.Count ?? 0;
            if (budget is not null && priorAttempts == 0)
                await budget.Scope.EnsureAllowanceAsync(request, budget.Estimator, input, [output], budget.Stage, token);
            journal = await PrepareAdmissionAsync(request.ClientRequestId!, input, output,
                execution ? null : policy?["max_physical_attempts"]?.GetValue<int>() ?? 8, token, reviewCount,
                reviewInput, reviewOutput, effectiveTransportPolicy);
            if (budget is not null && (priorAttempts == 0 || !BenchmarkHttpJournal.IsRuntimeSingleAttempt(effectiveTransportPolicy)))
                budgetJournal = new(journal, budget, request, input, output);
        }, async token =>
        {
            using var context = new LLMHttpRetryContext(request.ClientRequestId!, (ILLMHttpRetryJournal?)budgetJournal ?? journal!, execution ? RuntimeRetryPolicy(effectiveTransportPolicy) : capturedTransport is null ? null : retryPolicy, time: execution ? _time : null).Activate();
            var response = await _client.CallAsync(dispatched, token);
            await CompleteResponseAsync(request, response, journal!);
            return response;
        }, ct, allowHttpRecovery: capturedTransport is not null || !incremental);
        if (budget is not null && (budgetJournal is not null || runtimeJournal is not null))
        {
            // A logical receipt may bypass dispatch entirely on restart. Repair its
            // application settlement from the same encrypted campaign identities.
            var record = await _campaign.LoadAsync(BenchmarkHttpJournal.Collection, request.ClientRequestId!, CancellationToken.None);
            await RuntimeBudgetJournal.RestoreAsync(record, request, budget, result);
        }
        return result;
    }

    private async Task CompleteResponseAsync(LLMRequest request, LLMResponse response, BenchmarkHttpJournal journal)
    {
        using var settlement = LiveStageTiming.Source.StartActivity("settle_provider_response");
        long ReadTokens(params string[] keys)
        {
            foreach (var key in keys)
                if (long.TryParse(response.Usage?[key]?.ToString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) && value >= 0) return value;
            throw new InvalidOperationException("Provider usage is missing; the reservation remains conservative.");
        }
        var input = ReadTokens("input_tokens", "prompt_tokens"); var output = ReadTokens("output_tokens", "completion_tokens");
        var measuredUsage = new JsonObject { ["input_tokens"] = input, ["output_tokens"] = output,
            ["total_tokens"] = checked(input + output), ["benchmark_cost_eur"] = await CompletedCostAsync(request.ClientRequestId!, input, output) };
        var reasoning = response.Usage?["reasoning_tokens"] ?? response.Usage?["output_tokens_details"]?["reasoning_tokens"] ??
            response.Usage?["completion_tokens_details"]?["reasoning_tokens"];
        if (reasoning is not null) measuredUsage["reasoning_tokens"] = reasoning.DeepClone();
        response.Usage = await journal.CompleteAsync(measuredUsage, CancellationToken.None);
    }

    // Agent.Server owns recovery and per-session admission. The existing campaign
    // journal adds global financial admission to that exact HTTP context, not a second retry loop.
    internal async Task<LLMResponse> CallServerPlanningAsync(LLMRequest request, PlanningSession state, CancellationToken ct,
        Func<CancellationToken, Task>? reserve = null)
    {
        if (state.Request.TenantId != "benchmark" || request.ClientRequestId is null ||
            !request.ClientRequestId.StartsWith(state.Request.SessionId + ":", StringComparison.Ordinal) || request.Tools is { Count: > 0 })
            throw new PlanningConflictException("Only exact owned, tool-free planning calls may enter the live campaign.");
        await _dispatchGate.WaitAsync(ct);
        try
        {
            var elapsed = PlanningBudgetOptions.Parse(state.Request.Options)?.MaxElapsed
                ?? throw new PlanningConflictException("The captured Server planning duration is unavailable.");
            await CapturePlanningPolicyAsync(state.Request, ct, state.ActiveMilliseconds, capturedElapsedLimit: elapsed);
            var transport = PlanningTransportPolicies.Read(state.Request) ?? throw new PlanningConflictException("Server transport policy is missing.");
            PlanningTransportPolicies.ValidateIssued(request, state.Request);
            var output = request.MaxTokens ?? throw new PlanningConflictException("Output allocation is required.");
            var advisory = PlanningTokenThresholds.Advisory(state.Request);
            var input = advisory ? await InputTokenAllowanceAsync(Provider, Model, output, ct)
                ?? throw BenchmarkCampaign.AdmissionFailure("physical_input_allowance") : PlanningConstructionInputPolicy.EffectiveLimit(state.Request, request);
            var experimentalForecast = state.Request.Options["application_llm_budget"]?["financialForecastMode"]?.ToString() == "experimental_warning" &&
                state.Request.Options["application_llm_budget"]?["explicitWorkflowLimits"]?.GetValue<bool>() != true;
            var diagnosticFunding = PlanningApplicationBudget.DiagnosticFunding(state.Request);
            if (state.RequestMeasurements?.SingleOrDefault(row => row.RequestId == request.ClientRequestId)?.ReissuedFrom is { } predecessor)
                await _campaign.RecordGenerationReissueAsync(state, request, predecessor, ct);
            if (experimentalForecast) input = Math.Max(PlanningConstructionInputPolicy.EffectiveLimit(state.Request, request),
                checked(JsonSerializer.SerializeToUtf8Bytes(request, PlanningJsonContext.Default.LLMRequest).Length + 256));
            if ((diagnosticFunding is not null || experimentalForecast && RetainedExternalReservationsEur > 0) && !await HasSavedResponseAsync(request, ct))
                await _campaign.RequireRetainedApplicationHoldsAsync(RetainedExternalReservationsEur, ct, requireComplete: true,
                    activeState: state, activeRequest: request);
            var reviews = request.RequiredReviewCalls ?? 0;
            var reviewOutput = PlanningConstructionPhasePolicies.Resolve(state.Request, "construction_local_judge").OutputTokens;
            var reviewInput = reviews == 0 ? 0 : await InputTokenAllowanceAsync(Provider, Model, reviewOutput, ct)
                ?? throw BenchmarkCampaign.AdmissionFailure("declared_review_exposure");
            var effective = new JsonObject { ["version"] = 2, ["disable_transport_retries"] = request.DisableTransportRetries,
                ["allow_http_recovery"] = true, ["planning_transport_policy"] = state.Request.Options[PlanningTransportPolicies.OptionName]!.DeepClone(),
                ["effective_retry_policy"] = JsonSerializer.SerializeToNode(new LLMProviderRetryPolicyOptions {
                    MaxAttempts = request.DisableTransportRetries ? 1 : transport.MaxAttempts, MaxUncertainRetries = transport.MaxUncertainRetries,
                    AttemptTimeoutMilliseconds = transport.AttemptTimeoutMilliseconds, BaseDelayMilliseconds = transport.BaseDelayMilliseconds,
                    MaxDelayMilliseconds = transport.MaxDelayMilliseconds, MaxTotalDelayMilliseconds = transport.MaxTotalDelayMilliseconds }),
                ["deadline_utc"] = (_time.GetUtcNow() + elapsed).ToString("O"),
                ["max_elapsed_ms"] = (long)elapsed.TotalMilliseconds,
                ["max_total_tokens"] = PlanningBudgetOptions.Parse(state.Request.Options)?.MaxTotalTokens ?? 15_000_000L,
                ["review_token_headroom"] = checked(reviews * ((long)reviewInput + reviewOutput)) };
            if (state.Request.Options[PlanningTokenThresholds.OptionName] is { } tokenAuthority)
                effective[PlanningTokenThresholds.OptionName] = tokenAuthority.DeepClone();
            if (PlanningTokenThresholds.OptimizationAdvisory(state.Request)) effective[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
            if (diagnosticFunding is not null)
            {
                effective["planning_cost_target_eur"] = diagnosticFunding["planningCostTargetEur"]!.GetValue<decimal>();
                effective["execution_verification_reserve_eur"] = diagnosticFunding["executionReserveEur"]!.GetValue<decimal>();
                effective["deadline_utc"] = (_time.GetUtcNow() + elapsed - TimeSpan.FromMilliseconds(state.ActiveMilliseconds)).ToString("O");
            }
            else if (PlanningApplicationBudget.EnforceSessionLimits(state.Request))
            {
                effective["enforce_session_limits"] = true;
                effective["execution_verification_reserve_eur"] = ExecutionVerificationReserveEur;
                effective["planning_cost_limit_eur"] = PlanningBudgetOptions.Parse(state.Request.Options)!.MaxEstimatedCost!.Amount;
                effective["deadline_utc"] = (_time.GetUtcNow() + elapsed - TimeSpan.FromMilliseconds(state.ActiveMilliseconds)).ToString("O");
            }
            if (RetainedExternalReservationsEur < 0) throw new ArgumentOutOfRangeException(nameof(RetainedExternalReservationsEur));
            effective["retained_external_reservations_eur"] = RetainedExternalReservationsEur;
            if (experimentalForecast)
            {
                effective["financial_forecast_mode"] = "experimental_warning";
                effective["reservation_input_origin"] = "serialized_request_bytes_plus_envelope_and_phase_target";
                if (RetainedExternalReservationsEur > 0) effective["external_accounting_status"] = "bounded_retained_application_holds";
            }
            var retained = await _campaign.LoadAsync(BenchmarkHttpJournal.Collection, request.ClientRequestId, ct);
            if (retained?["effective_transport_policy"] is JsonObject prior) effective = prior.DeepClone().AsObject();
            BenchmarkHttpJournal? journal = null;
            return await _campaign.CallAsync(request, async token =>
                {
                    journal = await PrepareAdmissionAsync(request.ClientRequestId, input, output,
                        state.Request.MaxModelCalls, token, reviews, reviewInput, reviewOutput, effective, activePlanning: state);
                    // Still under _dispatchGate and the campaign lease. The physical journal
                    // checks the actual ledger again for every send, including retries.
                    if (reserve is not null) await reserve(token);
                },
                async token => {
                    using var combined = LLMHttpRetryContext.RequireAdditionalJournal(journal!);
                    var response = await _client.CallAsync(request, token);
                    await CompleteResponseAsync(request, response, journal!);
                    return response;
                }, ct, allowHttpRecovery: true, planningOwner: state);
        }
        catch (InvalidOperationException error) when (error.Data[BenchmarkCampaign.BudgetRefusalData] is JsonObject refusal &&
            refusal["request_id"]?.ToString() == request.ClientRequestId)
        {
            throw new WorkflowRuntimeException(ErrorCodes.LlmBudgetExceeded, "The captured campaign budget cannot admit this LLM attempt.",
                retryable: false, details: ((JsonObject)error.Data[BenchmarkCampaign.BudgetRefusalData]!).DeepClone().AsObject());
        }
        finally { _dispatchGate.Release(); }
    }

    private async Task<bool> HasSavedResponseAsync(LLMRequest request, CancellationToken ct)
    {
        var id = request.ClientRequestId ?? throw new PlanningConflictException("An exact request identity is required.");
        var receipt = await _campaign.LoadAsync("planning-evaluation-receipts", id, ct);
        var journal = receipt is null ? await _campaign.LoadAsync(BenchmarkHttpJournal.Collection, id, ct) : null;
        var last = journal?["transport"]?["Attempts"]?.AsArray().LastOrDefault();
        if (receipt is null && !(last?["Status"]?.GetValue<int>() is >= 200 and < 300 && last["Body"] is not null && last["Failure"] is null)) return false;
        var original = await _campaign.LoadAsync("planning-evaluation-requests", id, ct);
        if (!JsonNode.DeepEquals(original, JsonSerializer.SerializeToNode(request, PlanningJsonContext.Default.LLMRequest)))
            throw new PlanningConflictException("The retained response belongs to a different exact request.");
        // New-spending checks remain in physical admission. Parsing an exact saved
        // response must remain available even when current financial evidence changes.
        return true;
    }

    internal static int PlanningInputLimit(JsonObject? policy, LLMRequest request)
    {
        if (policy is null) return 96_000;
        return PlanningConstructionInputPolicy.EffectiveLimit(PlanningFromPolicy(policy), request);
    }

    private static PlanningRequest PlanningFromPolicy(JsonObject policy)
    {
        if (policy["planning_format"]?.GetValue<int>() != 11) throw new PlanningConflictException("The captured policy belongs to a retired planning format.");
        var request = new PlanningRequest()
    {
        MaxModelCalls = policy["max_physical_attempts"]?.GetValue<int>() ?? 64,
        Generation = new()
        {
            MaxInputTokensPerRequest = policy["max_input_tokens"]!.GetValue<int>(),
            MaxOutputTokens = policy["max_output_tokens"]?.GetValue<int>() ?? 32_768
        },
        Options = new() { ["construction_limits"] = policy["construction_limits"]?.DeepClone(),
            ["llm_budget"] = policy["llm_budget"]?.DeepClone() }
        };
        foreach (var key in new[] { PlanningTransportPolicies.OptionName, "benchmark_planning_elapsed_ms", PlanningTokenThresholds.OptionName, PlanningTokenThresholds.OptimizationOptionName })
            if (policy[key] is { } captured) request.Options[key] = captured.DeepClone();
        return request;
    }

    internal static void RequirePlanningPhasePolicy(JsonObject? policy, LLMRequest request)
    {
        if (policy is null) return;
        var planning = PlanningFromPolicy(policy);
        var phase = PlanningConstructionPhasePolicies.Resolve(planning, request.StructuredOutputSchema?["title"]?.GetValue<string>() ?? "");
        if (request.MaxTokens is null or <= 0 || request.MaxTokens > phase.OutputTokens || request.Reasoning != phase.Reasoning)
            throw BenchmarkCampaign.AdmissionFailure("captured_session_phase_policy");
    }

    internal async Task<JsonObject?> PartialUsageAsync(string id, CancellationToken ct)
    {
        var record = await _campaign.LoadAsync(BenchmarkHttpJournal.Collection, id, ct);
        if (record?["usage"] is JsonObject known) return BenchmarkHttpJournal.UsageWithReservations(record, known);
        if (record is null && (await _campaign.LoadAsync("planning-evaluation-failures", id, ct))?["dispatch_status"]?.ToString() == "not_started")
            return BenchmarkHttpJournal.UndispatchedUsage();
        if (record?["transport"]?["Attempts"] is not JsonArray attempts) return null;
        if (attempts.Count == 0) return BenchmarkHttpJournal.UndispatchedUsage();
        var pending = attempts.Count(a => PlanningBenchmarkMeasurements.RequiresHttpUsageReservation(a?["Status"]?.GetValue<int>(), hasVerifiedUsage: false, PlanningBenchmarkMeasurements.RetainsAllHttpFailures(record)));
        return new() { ["transport_attempts"] = attempts.Count, ["uncertain_attempts"] = pending,
            ["reserved_input_tokens"] = pending * record["input_ceiling"]!.GetValue<long>(),
            ["reserved_output_tokens"] = pending * record["output_ceiling"]!.GetValue<long>(),
            ["reserved_cost_eur"] = pending * record["cost_ceiling_eur"]!.GetValue<decimal>() };
    }
    internal async Task<CampaignInferenceResponse> ProxyInferenceAsync(string run, Dictionary<string, string> headers, string body, CancellationToken ct,
        string? chatToolsReasoningEffort = null, string? wireApi = null, string? inferenceTransport = null, int outputLimit = 32768, int physicalCredit = 3, int? maximumAttempts = null)
    {
        await _dispatchGate.WaitAsync(ct);
        try
        {
            var endpoint = new Uri(_options.ResolveProvider(Provider)!.Url);
            if (!headers.TryGetValue("X-GnOuGo-Inference-Upstream", out var upstreamText) || !Uri.TryCreate(upstreamText, UriKind.Absolute, out var upstream) ||
                upstream.GetLeftPart(UriPartial.Authority) != endpoint.GetLeftPart(UriPartial.Authority) ||
                !upstream.AbsolutePath.StartsWith(endpoint.AbsolutePath.TrimEnd('/') + "/", StringComparison.Ordinal))
                throw new InvalidOperationException("Inference upstream is outside the pinned provider.");
            CampaignInferenceProxy.ValidateWireApi(wireApi);
            if (wireApi is not null && !upstream.AbsolutePath.EndsWith(wireApi == "responses" ? "/responses" : "/chat/completions", StringComparison.Ordinal))
                throw new InvalidOperationException("The SDK endpoint differs from the captured wire API; no provider attempt was started.");
            if (!headers.TryGetValue("X-GnOuGo-Inference-Request", out var sdkId) || string.IsNullOrWhiteSpace(sdkId)) throw new InvalidOperationException("Missing SDK request identity.");
            if (inferenceTransport is not (null or BenchmarkCampaign.SdkStructuredTransport)) throw new ArgumentException("Invalid explicit SDK inference transport.");
            var preserveSdkReasoning = inferenceTransport == BenchmarkCampaign.SdkStructuredTransport ||
                McpServers.TryGetValue(BenchmarkCampaign.SdkServer, out var copilot) &&
                copilot.EnvironmentVariables?.Any(p => p.Key.Equals(BenchmarkCampaign.SdkTransportKey, StringComparison.OrdinalIgnoreCase) &&
                    p.Value == BenchmarkCampaign.SdkStructuredTransport) == true;
            var incoming = JsonNode.Parse(body)!.AsObject();
            if (preserveSdkReasoning && (!upstream.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal) || incoming["tools"] is JsonArray { Count: > 0 }))
                throw new InvalidOperationException("The actual SDK request differs from the captured structured transport.");
            var payload = PrepareProxyPayload(incoming, Model, upstream.AbsolutePath, chatToolsReasoningEffort, preserveSdkReasoning, outputLimit);
            body = payload.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            var output = (payload["max_completion_tokens"] ?? payload["max_tokens"] ?? payload["max_output_tokens"])?.GetValue<int>();
            if (output is null || output <= 0 || output > 32768) throw new InvalidOperationException("Execution inference lacks a bounded output allowance.");
            var input = Math.Max(96000, checked(Encoding.UTF8.GetByteCount(body) + 4096));
            if (ExecutionInputEstimate(body) > 96000)
            {
                if (!_advisoryTokens) throw new InvalidOperationException("Execution request exceeds the campaign input allowance.");
                PlanningTokenThresholds.Warn("sdk_proxy", "estimated_input_tokens", ExecutionInputEstimate(body), 96000);
            }
            var id = run + "-copilot:" + PlanningGraphCompiler.Fingerprint(sdkId);
            var request = new LLMRequest { ClientRequestId = id, Provider = Provider, Model = Model, Prompt = body, MaxTokens = output };
            BenchmarkHttpJournal? journal = null;
            var wireFingerprint = PlanningGraphCompiler.Fingerprint("POST\n" + upstream.AbsoluteUri + "\n" + body);
            var retained = await RuntimeJournalAsync(request, ct, wireFingerprint);
            var transportPolicy = retained is null ? RuntimeTransportPolicy("sdk_proxy_confirmed_retry", request, 270_000, maximumAttempts) :
                retained["effective_transport_policy"]?.DeepClone().AsObject();
            if (retained is null)
            {
                var policy = RuntimeRetryPolicy(transportPolicy);
                transportPolicy!["timeout_ms"] = _http.Timeout == Timeout.InfiniteTimeSpan ? policy.AttemptTimeoutMilliseconds :
                    Math.Min(policy.AttemptTimeoutMilliseconds, (long)_http.Timeout.TotalMilliseconds);
                transportPolicy["wire_fingerprint"] = wireFingerprint;
                if (preserveSdkReasoning)
                {
                    transportPolicy["sdk_inference_transport"] = BenchmarkCampaign.SdkStructuredTransport;
                    transportPolicy["endpoint_sha256"] = PlanningGraphCompiler.Fingerprint(upstream.AbsoluteUri);
                    transportPolicy["authentication_scheme"] = headers.TryGetValue("Authorization", out var authorization)
                        ? authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? "Bearer" : "other" : "none";
                }
            }
            var response = await _campaign.CallAsync(request, async token =>
            {
                await ModelRequestAdmission.ValidateAsync(request, this, int.MaxValue, "sdk_proxy", token);
                journal = await PrepareAdmissionAsync(id, input, output.Value, null, token, effectiveTransportPolicy: transportPolicy);
            }, async token =>
            {
                var state = await journal!.LoadAsync(token) ?? new();
                var completed = state.Attempts.LastOrDefault();
                // A retained wire response already contains everything needed to verify and recover the SDK reply.
                if (completed is not { Status: >= 200 and < 300, Body: not null, Failure: null })
                {
                    var retry = RuntimeRetryPolicy(transportPolicy);
                    using var context = new LLMHttpRetryContext(id, new SdkAttemptCreditJournal(journal, physicalCredit), retry, time: _time).Activate();
                    try { using var result = await HttpRequestHelper.SendGenerationAsync(_http, CreateRequest, retry, token); }
                    catch (Exception ex) when (ex is HttpRequestException or TimeoutException or IOException)
                    {
                        if (await journal.LoadAsync(CancellationToken.None) is { Attempts.Count: > 0 } failed)
                            ex.Data[CopilotInferenceFailure.Header] = DescribeSdkFailure(failed);
                        throw;
                    }
                    state = await journal.LoadAsync(token) ?? throw new InvalidOperationException("The SDK HTTP journal is missing.");
                    completed = state.Attempts[^1];
                }
                if (!string.Equals(state.Fingerprint, wireFingerprint, StringComparison.OrdinalIgnoreCase) ||
                    completed.Status is null || completed.Body is null || completed.Failure is not null)
                    throw new InvalidOperationException("No exact completed SDK inference response is available.");

                HttpRequestMessage CreateRequest()
                {
                    var message = new HttpRequestMessage(HttpMethod.Post, upstream) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                    foreach (var header in headers)
                        if (!header.Key.StartsWith("X-GnOuGo-Inference-", StringComparison.OrdinalIgnoreCase) &&
                            !header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase) && !header.Key.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
                            message.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    return message;
                }
                var text = completed.Body!; var contentType = completed.ContentType ?? "application/json";
                JsonNode? native;
                try
                {
                    if (contentType.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase) && completed.Status is >= 200 and < 300)
                    {
                        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(text), writable: false);
                        var protocol = upstream.AbsolutePath.EndsWith("/responses", StringComparison.Ordinal) ?
                            LLMTransportResolver.Responses : LLMTransportResolver.ChatCompletions;
                        native = await NativeStreamingResponse.ReadAsync(stream, protocol, token);
                    }
                    else native = completed.Status is >= 200 and < 300 ? JsonNode.Parse(text) : null;
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or HttpRequestException)
                {
                    await MarkInvalidProtocol(ex);
                    throw;
                }
                async Task MarkInvalidProtocol(Exception error)
                {
                    if (transportPolicy?["mode"]?.ToString() != "sdk_proxy_confirmed_retry") return;
                    if (completed.StreamFailure == "invalid_protocol")
                    {
                        error.Data[CopilotInferenceFailure.Header] = DescribeSdkFailure(state);
                        return;
                    }
                    completed.ProtocolComplete = false;
                    completed.StreamFailure = "invalid_protocol";
                    completed.FailurePhase = "response_protocol";
                    await journal.SaveAsync(state, CancellationToken.None);
                    error.Data[CopilotInferenceFailure.Header] = DescribeSdkFailure(state);
                }
                var usage = native?["usage"];
                JsonObject? measured = null;
                if (completed.Status is >= 200 and < 300 && (usage?["input_tokens"] ?? usage?["prompt_tokens"])?.GetValue<long>() is { } usedInput &&
                    (usage?["output_tokens"] ?? usage?["completion_tokens"])?.GetValue<long>() is { } usedOutput)
                {
                    measured = await journal.CompleteAsync(new() { ["input_tokens"] = usedInput, ["output_tokens"] = usedOutput,
                        ["benchmark_cost_eur"] = await CompletedCostAsync(id, usedInput, usedOutput) }, CancellationToken.None);
                }
                if (completed.Status is >= 200 and < 300)
                {
                    var complete = upstream.AbsolutePath.EndsWith("/responses", StringComparison.Ordinal)
                        ? native?["status"]?.ToString() == "completed" && native["output"] is JsonArray
                        : native?["choices"] is JsonArray { Count: 1 } choices && choices[0]?["message"] is JsonObject &&
                          choices[0]?["finish_reason"]?.ToString() is "stop" or "tool_calls" or "function_call";
                    if (!complete)
                    {
                        var error = new InvalidDataException("The SDK provider did not complete its response.");
                        await MarkInvalidProtocol(error);
                        throw error;
                    }
                }
                var info = new JsonObject { ["status"] = completed.Status, ["content_type"] = contentType };
                if (completed.Status >= 400)
                    info["failure"] = JsonSerializer.SerializeToNode(DescribeSdkFailure(state), CopilotCoreJsonContext.Default.CopilotInferenceFailure);
                if (completed.ProviderRetryDelay is { } timing) info["retry_header"] = new JsonObject { ["name"] = timing.Header, ["value"] = timing.Value };
                return new LLMResponse { Text = text, Json = info, Usage = measured };
            }, ct, allowHttpRecovery: true);
            return new(response.Json!["status"]!.GetValue<int>(), response.Json["content_type"]!.ToString(), response.Text, response.Json["retry_header"] as JsonObject, response.Json["failure"] as JsonObject);
        }
        finally { _dispatchGate.Release(); }
    }
    private static CopilotInferenceFailure DescribeSdkFailure(LLMHttpRetryState state)
    {
        var attempt = state.Attempts[^1];
        var status = attempt.Status ?? attempt.ObservedStatus;
        var kind = attempt is { Status: >= 400, ResponseBodyComplete: true, Body: not null } ?
            HttpRequestHelper.ClassifyRejection((System.Net.HttpStatusCode)attempt.Status, attempt.Body).Kind :
            attempt.Failure == "timeout" ? LLMProviderFailureKind.Timeout : attempt.StreamFailure == "invalid_protocol"
                ? LLMProviderFailureKind.Unknown : LLMProviderFailureKind.Transport;
        var timing = attempt.ProviderRetryDelay;
        var milliseconds = timing?.Remaining(timing.ObservedAtUtc).TotalMilliseconds;
        return new(status, kind.ToString(), attempt.FailurePhase ?? (status >= 400 ? "provider_rejection" : "response_headers"),
            state.Attempts.Count, milliseconds.HasValue ? (int)Math.Min(int.MaxValue, Math.Ceiling(milliseconds.Value)) : null,
            timing?.NotBeforeUtc ?? attempt.NotBefore, PlanningGraphCompiler.Fingerprint(attempt.Id), attempt.ProviderRequestIdHash);
    }

    internal static JsonObject PrepareProxyPayload(JsonObject original, string model, string path, string? chatToolsReasoningEffort = null,
        bool preserveSdkReasoning = false, int outputLimit = 32768)
    {
        if (original["model"]?.ToString() != model || original["n"] is { } n && n.GetValue<int>() != 1 ||
            original["previous_response_id"] is not null || original["conversation"] is not null || !TextOnly(original))
            throw new InvalidOperationException("Execution inference requires the pinned model, one completion and fully visible text input.");
        var responses = path.EndsWith("/responses", StringComparison.Ordinal);
        if (!responses && !path.EndsWith("/chat/completions", StringComparison.Ordinal)) throw new InvalidOperationException("Unsupported inference protocol.");
        ValidateSdkChatToolsReasoningEffort(chatToolsReasoningEffort);
        var result = original.DeepClone().AsObject();
        var field = responses ? "max_output_tokens" : "max_completion_tokens";
        var requested = (result[field] ?? result["max_tokens"])?.GetValue<int>() ?? 32768;
        if (requested <= 0) throw new InvalidOperationException("Invalid inference output ceiling.");
        result.Remove("max_tokens"); result[field] = LiveWorkflowEvaluation.BoundExecutionOutput(requested, outputLimit);
        if (responses) { result["reasoning"] ??= new JsonObject(); result["reasoning"]!["effort"] = "medium"; }
        else
        {
            var toolReasoning = original["tools"] is JsonArray { Count: > 0 } ? chatToolsReasoningEffort : null;
            if (!preserveSdkReasoning)
            {
                if (toolReasoning == "provider-default") result.Remove("reasoning_effort");
                else result["reasoning_effort"] = toolReasoning ?? "medium";
            }
            if (result["stream"]?.GetValue<bool>() == true)
            { result["stream_options"] ??= new JsonObject(); result["stream_options"]!["include_usage"] = true; }
        }
        return result;

        static bool TextOnly(JsonNode? node) => node switch
        {
            JsonObject obj => !obj.Any(p => p.Key is "image_url" or "input_audio" or "audio" or "file_data" or "file_id" ||
                p.Key == "type" && p.Value?.ToString() is "input_image" or "input_audio" or "input_file" or "image" or "audio") && obj.All(p => TextOnly(p.Value)),
            JsonArray items => items.All(TextOnly), _ => true
        };
    }
    internal static void ValidateSdkChatToolsReasoningEffort(string? effort)
    {
        if (effort is not (null or "provider-default" or "none" or "minimal" or "low" or "medium" or "high" or "xhigh" or "max"))
            throw new ArgumentException("Invalid explicit SDK Chat Completions tool reasoning effort.");
    }

    internal async Task<string?> FreshReviewChatToolsEffortAsync(string? requested, CancellationToken ct)
    {
        var provider = _options.ResolveProvider(Provider)!;
        var endpoint = new Uri(OpenAiEndpoints.ChatCompletions(provider.Url, provider.ApiVersion));
        var observations = new List<(string Shape, string Effort, bool Accepted, DateTimeOffset Time)>();
        var keys = await _campaign.OwnedKeysAsync(BenchmarkHttpJournal.Collection, ct);
        foreach (var key in keys)
        {
            var id = key[(_campaign.Id.Length + 1)..];
            var separator = id.IndexOf("-copilot:", StringComparison.Ordinal);
            if (separator != 32 || !Guid.TryParseExact(id[..separator], "N", out _)) continue;
            var record = await _campaign.LoadAsync(BenchmarkHttpJournal.Collection, id, ct);
            if (record?["transport"] is not JsonObject wire || wire["Endpoint"]?.ToString() != endpoint.AbsoluteUri ||
                wire["RequestMethod"]?.ToString() != "POST" || wire["Attempts"] is not JsonArray attempts ||
                attempts.LastOrDefault() is not JsonObject last || last["ResponseBodyComplete"]?.GetValue<bool>() != true ||
                last["CompletedAtUtc"]?.GetValue<DateTimeOffset>() is not { } time ||
                last["Status"]?.GetValue<int>() is not (200 or 400) || wire["RequestBody"]?.GetValue<string>() is not { } body) continue;
            var payload = JsonNode.Parse(body)!.AsObject();
            if (payload["model"]?.ToString() != Model || payload["tools"] is not JsonArray tools ||
                !tools.Any(tool => tool?["type"]?.ToString() == "function")) continue;
            var accepted = last["Status"]!.GetValue<int>() == 200;
            if (accepted ? record["usage"] is null : last["FailurePhase"]?.ToString() != "provider_rejection" ||
                last["Body"]?.GetValue<string>() is not { } error || !RejectedToolReasoning(error)) continue;
            var effort = payload["reasoning_effort"]?.ToString() ?? "provider-default";
            // Compare the full tool declarations and wire settings. The conversation and
            // bounded per-invocation output allocation differ between physical calls.
            payload.Remove("messages");
            payload.Remove("reasoning_effort");
            payload.Remove("max_completion_tokens");
            observations.Add((PlanningGraphCompiler.Fingerprint(payload.ToJsonString()), effort, accepted, time));
        }
        var latest = observations.GroupBy(row => (row.Shape, row.Effort)).Select(group => group.MaxBy(row => row.Time)).ToList();
        var rejected = latest.Where(row => row.Effort == (requested ?? "medium") && !row.Accepted).ToArray();
        if (rejected.Length == 0) return requested;
        if (requested is null && rejected.All(failure => latest.Any(row => row.Shape == failure.Shape && row.Effort == "none" && row.Accepted)))
            return "none";
        throw new InvalidOperationException("The selected Chat Completions SDK tool reasoning effort was rejected on the pinned endpoint and model. Select a verified tool profile before planning.");

        static bool RejectedToolReasoning(string error)
        {
            try { return JsonNode.Parse(error) is JsonObject body && body["error"] is JsonObject detail && detail["param"]?.ToString() == "reasoning_effort"; }
            catch (JsonException) { return false; }
        }
    }

    // GPT-5 uses o200k_base. Count the full visible JSON envelope with headroom
    // for chat framing; retain the larger byte-based reservation for EUR safety.
    internal static int ExecutionInputEstimate(string body) => checked((int)Math.Ceiling(ExecutionTokenizer.Value.CountTokens(body) * 1.25) + 4096);
    internal Task RetainProxyFailureAsync(string run, string body, Exception failure, string? upstreamText = null)
    {
        // This record is encrypted like the campaign journal. Public reports use
        // only its type, reason and counts, never the retained request contents.
        var reason = (failure as WorkflowRuntimeException)?.Details?["reason"]?.ToString() ?? (failure.Message switch
        {
            "Inference upstream is outside the pinned provider." => "upstream_outside_pinned_provider",
            "The SDK endpoint differs from the captured wire API; no provider attempt was started." => "sdk_wire_api_mismatch",
            "Missing SDK request identity." => "sdk_request_identity_missing",
            "Execution inference requires the pinned model, one completion and fully visible text input." => "pinned_model_or_visible_input",
            "Execution inference lacks a bounded output allowance." => "bounded_output_missing",
            "Unsupported inference protocol." => "unsupported_inference_protocol",
            "No exact completed SDK inference response is available." => "saved_sdk_response_unavailable",
            "Runtime inference has no exact completed response; another dispatch is forbidden." => "unresolved_physical_attempt",
            "Execution request exceeds the campaign input allowance." => "input_allowance",
            "The campaign or session cannot cover another HTTP attempt." => "spending_or_attempt_allowance",
            "No currency quote." => "currency_quote_unavailable",
            _ => "admission_or_transport_failure"
        });
        var evidence = new JsonObject { ["version"] = 2, ["reason"] = reason, ["exception_type"] = failure.GetType().Name,
            ["json_bytes"] = Encoding.UTF8.GetByteCount(body), ["body"] = body };
        if (Uri.TryCreate(upstreamText, UriKind.Absolute, out var upstream) && upstream.Scheme is "https" or "http")
        {
            // Encrypted first-cause provenance only. Never retain URI credentials,
            // query parameters, authorization headers or arbitrary exception text.
            evidence["upstream_path"] = upstream.AbsolutePath;
            evidence["upstream_origin_sha256"] = PlanningGraphCompiler.Fingerprint(upstream.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped));
            if (Uri.TryCreate(_options.ResolveProvider(Provider)?.Url, UriKind.Absolute, out var configured))
            {
                evidence["configured_provider_path"] = configured.AbsolutePath;
                evidence["provider_origin_matches"] = upstream.GetLeftPart(UriPartial.Authority) == configured.GetLeftPart(UriPartial.Authority);
                evidence["provider_path_prefix_matches"] = upstream.AbsolutePath.StartsWith(configured.AbsolutePath.TrimEnd('/') + "/", StringComparison.Ordinal);
            }
        }
        return _campaign.SaveAsync("planning-evaluation-execution-admissions", run + ":" + PlanningGraphCompiler.Fingerprint(body + reason), evidence, CancellationToken.None);
    }
    public void Dispose() { _http.Dispose(); _dispatchGate.Dispose(); }
}
