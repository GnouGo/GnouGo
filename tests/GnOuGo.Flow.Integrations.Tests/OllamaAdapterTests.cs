using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using GnOuGo.AI.Core;
using GnOuGo.Flow.Core.Planning;
using Xunit;

namespace GnOuGo.Flow.Integrations.Tests;

public sealed class OllamaAdapterTests
{
    [Theory]
    [InlineData("stop", "{\"answer\": 3}", false, null)]
    [InlineData("stop", "{\"answer\": \"no\"}", false, null)]
    [InlineData("stop", "{\"answer\": \"ok\"}", true, null)]
    [InlineData("length", "{\"answer\": \"ok\"}", true, "output_limit")]
    [InlineData("stop", "{", false, null)]
    public async Task NativeCompletionAndLocalValidationAreIndependent(string reason, string content, bool conforms, string? status)
    {
        var schema = JsonNode.Parse("""
            {"type":"object","properties":{"answer":{"type":"string","enum":["ok"]}},
             "required":["answer"],"additionalProperties":false}
            """)!;
        var handler = new SimulatedChat(reason, content);
        using var http = new HttpClient(handler);
        var adapter = new RoutingLLMClientAdapter(new RoutingLLMClient(new LLMOptions
        {
            DefaultProvider = "offline", DefaultModel = "default:fixture",
            Models = { ["offline"] = new() { Type = "ollama", Url = "http://127.0.0.1:11434",
                RequestPolicy = new() { StreamingMode = LLMStreamingMode.NonStreaming } } }
        }, [new OllamaLLMProvider(http)]));
        foreach (var model in new[] { "", "explicit:fixture" })
        {
            var response = await adapter.CallAsync(new() { Model = model, Prompt = "answer", MaxTokens = 512,
                StructuredOutputStrict = true, StructuredOutputSchema = schema }, TestContext.Current.CancellationToken);
            Assert.Equal(model == "" ? "default:fixture" : model, handler.Last!["model"]!.ToString());
            Assert.True(JsonNode.DeepEquals(schema, handler.Last!["format"]));
            Assert.Equal(status, response.CompletionStatus);
            Assert.Equal(conforms, response.Json is not null && PlanningContractValidation.ValidateInstance(response.Json, schema).Count == 0);
        }
        Assert.Equal(2, handler.Calls);
    }

    private sealed class SimulatedChat(string reason, string content) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public JsonNode? Last { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Last = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var body = new JsonObject { ["message"] = new JsonObject { ["content"] = content },
                ["done"] = true, ["done_reason"] = reason, ["prompt_eval_count"] = 20, ["eval_count"] = 5 };
            return new(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        }
    }
}
