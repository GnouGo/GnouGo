using System.Text.Json.Nodes;
using GnOuGo.AI.Core;
using Microsoft.Extensions.Options;

namespace GnOuGo.AI.Local.Tests;

public sealed class RealModelSmokeTests
{
    [Fact]
    [Trait("Category", "LocalModelSmoke")]
    public async Task Qwen3_TruncatedStructuredOutputRetainsNativeUsage()
    {
        if (Environment.GetEnvironmentVariable("GNOUOGO_LOCAL_MODEL_SMOKE") != "1")
            return;

        var path = Environment.GetEnvironmentVariable("GNOUOGO_LOCAL_MODEL_PATH");
        Assert.True(File.Exists(path));
        await using var runtime = new LlamaSharpLocalLLMRuntime(Path.GetDirectoryName(Path.GetFullPath(path!))!,
            Options.Create(new LocalLLMOptions { ContextSize = 1024, Threads = 4 }));
        var response = await runtime.CallAsync(new LLMClientRequest
        {
            Model = LocalModelCatalog.Qwen3Id,
            Prompt = "Return the object described by the schema.",
            StructuredOutputSchema = JsonNode.Parse("""{"type":"object","properties":{"answer":{"type":"integer"}},"required":["answer"],"additionalProperties":false}""")!.AsObject(),
            StructuredOutputStrict = true,
            MaxOutputTokens = 1
        }, TestContext.Current.CancellationToken);

        Assert.Equal("length", response.Raw!["done_reason"]!.GetValue<string>());
        Assert.True(response.Raw["protocol_complete"]!.GetValue<bool>());
        Assert.True(response.Usage!["prompt_tokens"]!.GetValue<int>() > 0);
        Assert.Equal(1, response.Usage["completion_tokens"]!.GetValue<int>());
        Assert.Null(response.Json);
        Assert.Empty(response.Text);
        Assert.Null(response.ToolCalls);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(128)]
    [Trait("Category", "LocalModelSmoke")]
    public async Task Qwen3_GeneratesValidatedStructuredPlan(int maximumItems)
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("GNOUOGO_LOCAL_MODEL_SMOKE"), "1", StringComparison.Ordinal))
            return;

        var modelPath = Environment.GetEnvironmentVariable("GNOUOGO_LOCAL_MODEL_PATH");
        Assert.False(string.IsNullOrWhiteSpace(modelPath));
        Assert.True(File.Exists(modelPath));
        Assert.Equal(LocalModelCatalog.Qwen3.FileName, Path.GetFileName(modelPath));

        await using var runtime = new LlamaSharpLocalLLMRuntime(
            Path.GetDirectoryName(Path.GetFullPath(modelPath))!,
            Options.Create(new LocalLLMOptions { ContextSize = 4096, MaxOutputTokens = 256, Seed = 1337 }));
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["steps"] = new JsonObject
                {
                    ["type"] = "array",
                    ["minItems"] = 1,
                    ["maxItems"] = maximumItems,
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["id"] = new JsonObject { ["type"] = "string" },
                            ["action"] = new JsonObject { ["type"] = "string" }
                        },
                        ["required"] = new JsonArray("id", "action"),
                        ["additionalProperties"] = false
                    }
                }
            },
            ["required"] = new JsonArray("steps"),
            ["additionalProperties"] = false
        };

        LLMClientResponse response;
        try
        {
            response = await runtime.CallAsync(new LLMClientRequest
            {
                Provider = "local",
                Model = LocalModelCatalog.Qwen3Id,
                Prompt = "Create exactly one step. The result must be {\"steps\":[{\"id\":\"list-files\",\"action\":\"List files in the current workspace\"}]} with semantically equivalent string values.",
                Temperature = 0,
                MaxOutputTokens = 256,
                StructuredOutputSchema = schema,
                StructuredOutputStrict = true
            }, TestContext.Current.CancellationToken);
        }
        catch (LocalLLMException ex) when (ex.ValidationErrors.Count > 0)
        {
            Assert.Fail(string.Join("; ", ex.ValidationErrors));
            throw;
        }

        Assert.Empty(LLMStructuredOutputValidator.ValidateInstance(response.Json, schema));
        Assert.True(response.Raw!["usage_known"]!.GetValue<bool>());
        var usage = Assert.IsType<JsonObject>(response.Usage);
        var input = usage["prompt_tokens"]!.GetValue<int>();
        var output = usage["completion_tokens"]!.GetValue<int>();
        Assert.True(input > 0);
        Assert.InRange(output, 1, 256);
        Assert.Equal((long)input + output, usage["total_tokens"]!.GetValue<long>());
    }
}
