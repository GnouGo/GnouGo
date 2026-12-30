using System.Net;
using System.Text.Json.Nodes;
using GnOuGo.AI.Core;
using GnOuGo.Agent.Server.Hosting;
using GnOuGo.Agent.Server.SmartFlow;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Runtime;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GnOuGo.Agent.Server.Tests;

public sealed class PlanningTransportBoundaryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HostAdaptersPreserveStallClassificationAndPartialUsageHold(bool dynamic)
    {
        var padding = string.Concat(Enumerable.Repeat(new string(' ', 130) + "0,", 128));
        var handler = new RecordingHandler(200, "{\"message\":{\"content\":\"[" + padding + "\"},\"done\":false}\n");
        using var http = new HttpClient(handler);
        var options = new LLMOptions { DefaultProvider = "fixture", DefaultModel = "deployment",
            Models = { ["fixture"] = new() { Type = "ollama", Url = "http://127.0.0.1:11434",
                RequestPolicy = new() { StreamingMode = LLMStreamingMode.Streaming } } },
            ModelOverrides = { ["ollama/deployment"] = new() { Id = "deployment", ProviderType = "ollama",
                ContextWindowTokens = 32768, MaxOutputTokens = 8192,
                Capabilities = new() { SupportsStreaming = true, SupportsStructuredOutput = true } } } };
        var request = new LLMRequest { Model = "deployment", ClientRequestId = "pending", Prompt = "Return an object",
            MaxTokens = 1024, StructuredOutputStrict = true, StructuredOutputSchema = JsonNode.Parse(
                """{"type":"object","properties":{"value":{"type":"string"}},"required":["value"],"additionalProperties":false}""") };
        var journal = new Journal();
        using var scope = new LLMHttpRetryContext("pending", journal, new() { MaxAttempts = 3, MaxUncertainRetries = 0 },
            maxStructuralWhitespaceRegenerations: 1).Activate();
        var error = await Assert.ThrowsAsync<WorkflowRuntimeException>(() =>
            Adapter(dynamic, http, options).CallAsync(request, TestContext.Current.CancellationToken));
        Assert.Equal(ErrorCodes.ModelOutputStalled, error.Code);
        Assert.Equal("pending", error.Details!["request_id"]!.ToString());
        Assert.False(error.Details["replay_allowed"]!.GetValue<bool>());
        var attempt = Assert.Single(journal.State!.Attempts);
        Assert.NotNull(attempt.PartialBodyBase64);
        Assert.NotEqual(true, attempt.UsageKnown);
        Assert.Equal(1, handler.Calls);
    }

    private sealed class Journal : ILLMHttpRetryJournal
    {
        internal LLMHttpRetryState? State { get; private set; }
        public Task<LLMHttpRetryState?> LoadAsync(CancellationToken ct) => Task.FromResult(State);
        public Task SaveAsync(LLMHttpRetryState state, CancellationToken ct)
        {
            State = state;
            return Task.CompletedTask;
        }
    }

    private static ILLMClient Adapter(bool dynamic, HttpClient http, LLMOptions options) => dynamic
        ? new DynamicRoutingLLMClientAdapter(http, new LLMRuntimeOptionsStore(Options.Create(options), NullLogger<LLMRuntimeOptionsStore>.Instance), NullLoggerFactory.Instance)
        : new SnapshotRoutingLlmClientAdapter(http, options, NullLoggerFactory.Instance);

    [Theory]
    [InlineData(false, 200)]
    [InlineData(true, 200)]
    [InlineData(false, 400)]
    [InlineData(true, 400)]
    [InlineData(false, 500)]
    [InlineData(true, 500)]
    public async Task HostAdaptersPreserveOutputLimitsCompletionStatusAndDisabledRetries(bool dynamic, int status)
    {
        var handler = new RecordingHandler(status); using var http = new HttpClient(handler);
        var options = new LLMOptions { DefaultProvider = "fixture", DefaultModel = "renamed-model", Models =
        { ["fixture"] = new() { Type = "openai", Url = "https://example.invalid/v1/chat/completions", RetryPolicy = new() { MaxAttempts = 3 } } } };
        // This private deployment is a transport fixture, not a public catalog ID.
        options.ModelOverrides["openai/renamed-model"] = new() { Id = "renamed-model", ProviderType = "openai",
            ContextWindowTokens = 128000, MaxInputTokens = 128000, MaxOutputTokens = 8192,
            Capabilities = new() { SupportsReasoningEffort = true, SupportedReasoningEfforts = ["low"] } };
        var adapter = Adapter(dynamic, http, options);
        var request = new LLMRequest { Model = "renamed-model", Prompt = "Return a plan", Reasoning = "low", MaxTokens = 8192, RequireOutputTokenLimit = true, DisableTransportRetries = true };
        if (status == 200)
        {
            var response = await adapter.CallAsync(request, TestContext.Current.CancellationToken);
            Assert.Equal("output_limit", response.CompletionStatus); Assert.Equal("", response.Text);
        }
        else await Assert.ThrowsAsync<LLMClientException>(() => adapter.CallAsync(request, TestContext.Current.CancellationToken));
        Assert.Equal(1, handler.Calls);
        Assert.Equal(8192, handler.Payload!["max_completion_tokens"]!.GetValue<int>());
        Assert.Equal("low", handler.Payload["reasoning_effort"]!.GetValue<string>());
    }

    private sealed class RecordingHandler(int status, string? stream = null) : HttpMessageHandler
    {
        public int Calls;
        public JsonObject? Payload;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++; Payload = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
            if (stream is not null)
                return new(HttpStatusCode.OK) { Content = new StringContent(stream, System.Text.Encoding.UTF8, "application/x-ndjson") };
            return new((HttpStatusCode)status) { Content = new StringContent(status == 200
                ? """{"choices":[{"finish_reason":"length","message":{"role":"assistant","content":""}}],"usage":{"prompt_tokens":12,"completion_tokens":8192,"total_tokens":8204}}"""
                : """{"error":{"message":"Unsupported parameter: max_completion_tokens","type":"invalid_request_error","param":"max_completion_tokens","code":"unsupported_parameter"}}""") };
        }
    }
}
