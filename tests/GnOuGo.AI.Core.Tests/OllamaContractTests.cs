using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace GnOuGo.AI.Core.Tests;

public sealed class OllamaContractTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Model = "local-test:quantized";
    private const string Complete = """{"message":{"content":"{\"data\":[]}"},"done":true,"done_reason":"stop","prompt_eval_count":17,"eval_count":9}""";
    private static JsonObject Schema() => JsonNode.Parse("""
        {"type":"object","properties":{"data":{"type":"array","items":{"$ref":"#/$defs/node"}}},
         "required":["data"],"additionalProperties":false,
         "$defs":{"node":{"type":"object","properties":{
            "kind":{"type":"string","enum":["record","summary"]},
            "child":{"anyOf":[{"type":"null"},{"$ref":"#/$defs/node"}]}},
            "required":["kind","child"],"additionalProperties":false}}}
        """)!.AsObject();

    [Theory]
    [InlineData("high", "\"high\"")]
    [InlineData("low", "\"low\"")]
    [InlineData("none", "false")]
    [InlineData("auto", null)]
    public async Task DefaultRoutePreservesNativeSchemaAndDeclaredBounds(string reasoning, string? expected)
    {
        var handler = new Handler(Complete);
        using var http = new HttpClient(handler);
        var request = new LLMClientRequest { Prompt = "tree", StructuredOutputSchema = Schema(), StructuredOutputStrict = true,
            Reasoning = reasoning, Temperature = 0.1, MaxOutputTokens = 2048, RequireOutputTokenLimit = true };
        var response = await Client(http).CallAsync(request, Ct);
        Assert.Equal(1, handler.Count);
        var body = handler.Body!;
        Assert.Equal(Model, body["model"]!.ToString());
        Assert.Equal(expected, body["think"]?.ToJsonString());
        Assert.True(JsonNode.DeepEquals(Schema(), body["format"]));
        Assert.Equal(2048, body["options"]!["num_predict"]!.GetValue<int>());
        Assert.Equal(32768, body["options"]!["num_ctx"]!.GetValue<int>());
        Assert.Equal(0.1, body["options"]!["temperature"]!.GetValue<double>());
        Assert.Null(body["temperature"]);
        Assert.Equal(17, response.Usage!["prompt_tokens"]!.GetValue<long>());
        Assert.Equal(9, response.Usage!["completion_tokens"]!.GetValue<long>());
        Assert.Empty(response.Json!["data"]!.AsArray());
    }

    [Theory]
    [InlineData("""{"message":{"content":"{}"},"done":false}""")]
    [InlineData("""{"message":{"content":"{}"}}""")]
    [InlineData("""{"error":"context length exceeded","done":true}""")]
    [InlineData("""{"message":""")]
    public async Task IncompleteNativeResponsesAreNeverAcceptedOrRetried(string body)
    {
        var handler = new Handler(body);
        using var http = new HttpClient(handler);
        await Assert.ThrowsAnyAsync<Exception>(() => Client(http).CallAsync(new() { Prompt = "tree", StructuredOutputSchema = Schema() }, Ct));
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task AnUnsupportedStrictSchemaStopsBeforeTransport()
    {
        var handler = new Handler(Complete);
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Client(http, false).CallAsync(
            new() { Prompt = "tree", StructuredOutputSchema = Schema(), StructuredOutputStrict = true }, Ct));
        Assert.Equal(0, handler.Count);
    }

    private static RoutingLLMClient Client(HttpClient http, bool structured = true) => new(new LLMOptions
    {
        DefaultProvider = "offline", DefaultModel = Model,
        Models = { ["offline"] = new() { Type = "ollama", Url = "http://127.0.0.1:11434",
            RequestPolicy = new() { StreamingMode = LLMStreamingMode.NonStreaming } } },
        ModelOverrides = { ["ollama/" + Model] = new() { Id = Model, ContextWindowTokens = 32768,
            MaxOutputTokens = 8192, Capabilities = new() { SupportsStructuredOutput = structured,
                SupportsReasoningEffort = true, SupportedReasoningEfforts = ["none", "low", "high"] } } }
    }, [new OllamaLLMProvider(http)]);

    private sealed class Handler(string response) : HttpMessageHandler
    {
        public int Count { get; private set; }
        public JsonNode? Body { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("http://127.0.0.1:11434/api/chat", request.RequestUri!.AbsoluteUri);
            Count++;
            Body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }
}
