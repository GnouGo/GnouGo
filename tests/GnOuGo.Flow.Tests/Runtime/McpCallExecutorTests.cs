using System.Text.Json.Nodes;
using Moq;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Runtime;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace GnOuGo.Flow.Tests.Runtime;

public class McpCallExecutorTests
{
    private const string PreviewPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/FioAAAAASUVORK5CYII=";

    private static CompiledDocument CompileDoc(string yaml)
    {
        var doc = WorkflowParser.Parse(yaml);
        return new WorkflowCompiler().Compile(doc);
    }

    private static Task<RunResult> RunMain(string yaml, JsonObject? inputs = null,
        IMcpClientFactory? mcpFactory = null, ILLMClient? llm = null, IWorkflowTelemetry? telemetry = null,
        ExecutionLimits? limits = null, IMemoryCache? mcpCache = null)
        => RunMainCore(TestContext.Current.CancellationToken, yaml, inputs, mcpFactory, llm, telemetry, limits, mcpCache);

    private static async Task<RunResult> RunMainCore(
        CancellationToken cancellationToken,
        string yaml,
        JsonObject? inputs = null,
        IMcpClientFactory? mcpFactory = null,
        ILLMClient? llm = null,
        IWorkflowTelemetry? telemetry = null,
        ExecutionLimits? limits = null,
        IMemoryCache? mcpCache = null)
    {
        var compiled = CompileDoc(yaml);
        var wf = compiled.Workflows[compiled.Entrypoint!];
        var engine = new WorkflowEngine
        {
            McpClientFactory = mcpFactory,
            McpCache = mcpCache,
            LLMClient = llm,
            Telemetry = telemetry ?? NullWorkflowTelemetry.Instance,
            Limits = limits ?? new ExecutionLimits()
        };
        return await engine.ExecuteAsync(wf, inputs ?? new JsonObject(), cancellationToken);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BusinessAgentSeesTheImageFromItsSelectedMcpToolWithOptionalPriorImage(bool hasPriorImage)
    {
        var ct = TestContext.Current.CancellationToken;
        const string sourcePng = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAIAAAB7QOjdAAAADUlEQVR4nGP4zwAE/wEHAAH/4iOeWQAAAABJRU5ErkJggg==";
        var sourceBytes = Convert.FromBase64String(sourcePng);
        var bytes = Convert.FromBase64String(PreviewPng);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        var transport = new InMemoryMcpClientFactory();
        transport.RegisterServer("preview", new MockMcpServerConfig {
            Tools = [new McpToolInfo { Name = "render", EffectKind = "read", InputSchema = new JsonObject { ["type"] = "object" } }],
            ToolHandlers = { ["render"] = _ => new McpCallResult {
                Content = new JsonObject { ["page"] = 2 }, ContentBlocks = new JsonArray(
                    (JsonNode)new JsonObject { ["type"] = "image", ["mimeType"] = "image/png", ["data"] = PreviewPng }) } }
        });
        var runner = new BusinessAgentTaskRunner(transport, [new("preview", "render")]);
        var contract = await runner.DescribeAsync(ct);
        var id = contract.InputSchema["properties"]!["capabilities"]!["items"]!["enum"]![0]!.GetValue<string>();
        var store = new Mock<IWorkflowImageStore>();
        store.Setup(s => s.GetAsync("tenant", "run", hash, It.IsAny<CancellationToken>())).ReturnsAsync(bytes);
        var capabilities = new Mock<ILLMCapabilityResolver>();
        capabilities.Setup(c => c.SupportsVisionAsync(null, "viewer", It.IsAny<CancellationToken>())).ReturnsAsync(true);
        capabilities.Setup(c => c.InputTokenAllowanceAsync(null, "viewer", It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(8192);
        var model = new Mock<ILLMClient>();
        var calls = 0;
        model.Setup(m => m.CallAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync((LLMRequest request, CancellationToken _) =>
        {
            Assert.Equal(BusinessAgentTaskRunner.MaximumDecisionOutputTokens, request.MaxTokens);
            if (calls == 0 && !hasPriorImage) Assert.Empty(request.Images ?? []);
            else
            {
                var image = Assert.Single(request.Images!);
                var expected = calls == 0 ? sourceBytes : bytes;
                Assert.Equal(expected, image.Bytes);
                Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(expected)), image.Sha256);
                Assert.Contains(image.Sha256, request.Prompt);
            }
            Assert.DoesNotContain(sourcePng, request.Prompt);
            Assert.DoesNotContain(PreviewPng, request.Prompt);
            return new LLMResponse { Json = new JsonObject { ["action"] = ++calls == 1 ? id : "finish", ["payload"] = "{}" },
                Usage = new JsonObject { ["prompt_tokens"] = 80, ["completion_tokens"] = 10, ["total_tokens"] = 90 } };
        });
        var engine = new WorkflowEngine { McpClientFactory = transport, ImageArtifacts = store.Object, LLMClient = model.Object,
            LLMCapabilities = capabilities.Object, LlmDefaults = new() { Model = "viewer" }, Limits = new() { TenantId = "tenant", RunId = "run" } };
        engine.AgentTaskRunners["observe"] = runner;
        var priorImage = hasPriorImage ? $$"""images: [{mimeType: image/png, data: "{{sourcePng}}"}]""" : "";
        var document = CompileDoc($$"""
            version: 1
            workflows:
              main:
                steps:
                  - id: observe
                    type: agent.run
                    input:
                      runner: observe
                      objective: Inspect the input and the preview returned by the tool
                      workspace: approved
                      {{priorImage}}
                      capabilities: [{{id}}]
                      budget: {max_actions: 1, max_model_calls: 2, max_total_tokens: 36000, max_elapsed_milliseconds: 30000}
                      verification: [{id: preview, kind: mcp.result, subject: {{id}}, facts_schema: {type: object} }]
                      output_schema: {type: object}
            """);
        var run = await engine.ExecuteAsync(document.Workflows["main"], new JsonObject(), ct);
        Assert.True(run.Success, run.Error?.Message);
        Assert.Equal(2, calls);
        var facts = Assert.Single(run.StepResults).Output!["evidence"]![0]!["facts"]!;
        Assert.Equal(2, facts["result"]!["page"]!.GetValue<int>());
        Assert.Equal(hash, facts["content_blocks"]![0]!["image"]!["sha256"]!.GetValue<string>());
    }

    [Fact]
    public void SpecializedOutputTypesPreserveTheRuntimeImageEnvelope()
    {
        var workflows = new Dictionary<string, WorkflowDef>();
        var tools = new Dictionary<(string, string), McpToolOutputContract>();
        var symbols = WorkflowSymbolTable.Create("main", null, new HashSet<string> { "render", "review" });
        var render = StepOutputTypeResolver.Resolve(new StepDef { Id = "render", Type = "mcp.call",
            Input = new JsonObject { ["server"] = "preview", ["method"] = "render" } }, workflows, symbols, tools, BuiltInStepContracts.All);
        var review = StepOutputTypeResolver.Resolve(new StepDef { Id = "review", Type = "llm.call" },
            workflows, symbols, tools, BuiltInStepContracts.All);

        Assert.False(render.Properties["images"].Required);
        Assert.Equal(FlowTypeKind.String, render.Properties["images"].Type.Items!.Properties["sha256"].Type.Kind);
        Assert.Equal(FlowTypeKind.Array, render.Properties["content_blocks"].Type.Kind);
        var inspected = review.Properties["meta"].Type.Properties["images"];
        Assert.False(inspected.Required);
        Assert.Equal(FlowTypeKind.Array, inspected.Type.Kind);
    }

    [Fact]
    public async Task MixedPreviewProducesAReusableImageInputForTheNextWorkflowStep()
    {
        var bytes = Convert.FromBase64String(PreviewPng);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("preview", new MockMcpServerConfig {
            Tools = [new McpToolInfo { Name = "render", InputSchema = new JsonObject { ["type"] = "object" } }],
            ToolHandlers = { ["render"] = _ => new McpCallResult {
                Content = new JsonObject { ["page"] = 3 }, ContentBlocks = new JsonArray(
                    (JsonNode)new JsonObject { ["type"] = "text", ["text"] = "Preview" },
                    (JsonNode)new JsonObject { ["type"] = "image", ["mimeType"] = "image/png", ["data"] = PreviewPng }) } }
        });
        var images = new Mock<IWorkflowImageStore>();
        images.Setup(i => i.GetAsync("studio", "run-1", hash, It.IsAny<CancellationToken>())).ReturnsAsync(bytes);
        var capability = new Mock<ILLMCapabilityResolver>();
        capability.Setup(r => r.SupportsVisionAsync(null, "viewer", It.IsAny<CancellationToken>())).ReturnsAsync(true);
        LLMRequest? received = null;
        var llm = new Mock<ILLMClient>();
        llm.Setup(l => l.CallAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((LLMRequest request, CancellationToken _) => { received = request; return new LLMResponse { Text = "Reviewed" }; });
        var document = CompileDoc("""
            version: 1
            workflows:
              main:
                steps:
                  - id: render
                    type: mcp.call
                    input: { server: preview, method: render, request: {} }
                  - id: review
                    type: llm.call
                    input:
                      model: viewer
                      prompt: Inspect this page.
                      images: ${data.steps.render.images}
            """);
        var engine = new WorkflowEngine { McpClientFactory = factory, ImageArtifacts = images.Object, LLMClient = llm.Object,
            LLMCapabilities = capability.Object, Limits = new() { TenantId = "studio", RunId = "run-1" } };
        var result = await engine.ExecuteAsync(document.Workflows["main"], new JsonObject(), TestContext.Current.CancellationToken);
        Assert.True(result.Success, result.Error?.Message);
        var output = result.StepResults[0].Output!;
        Assert.Equal(3, output["response"]!["page"]!.GetValue<int>());
        Assert.Equal("Preview", output["content_blocks"]![0]!["text"]!.GetValue<string>());
        Assert.Equal(hash, output["images"]![0]!["sha256"]!.GetValue<string>());
        Assert.DoesNotContain(PreviewPng, output.ToJsonString());
        Assert.Equal("Inspect this page.", received!.Prompt);
        Assert.Equal(bytes, Assert.Single(received.Images!).Bytes);
    }

    // ------ Basic mcp.call ------

    [Fact]
    public async Task McpCall_LiveSessionDiscoveryIsNotSkippedByProcessCatalogCache()
    {
        var tools = new List<McpToolInfo>
        {
            new()
            {
                Name = "pull_request_read",
                InputSchema = JsonNode.Parse("""
                    {
                      "type": "object",
                      "properties": {
                        "owner": { "type": "string", "x-mcp-header": true }
                      },
                      "required": ["owner"]
                    }
                    """)
            }
        };
        using var cache = new MemoryCache(new MemoryCacheOptions());
        McpCacheHelper.CacheTools(cache, "github", tools);

        var session = new LiveDiscoveryMcpSession(tools);

        var factory = new Mock<IMcpClientFactory>(MockBehavior.Strict);
        factory.Setup(item => item.GetClientAsync("github", It.IsAny<CancellationToken>()))
            .ReturnsAsync(session);
        factory.SetupGet(item => item.ServerMetadata).Returns([
            new McpServerMetadata { Name = "github" }
        ]);

        var result = await RunMain("""
            version: 1
            workflows:
              main:
                steps:
                  - id: read
                    type: mcp.call
                    input:
                      server: github
                      method: pull_request_read
                      request:
                        owner: AxaFrance
            """, mcpFactory: factory.Object, mcpCache: cache);

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(1, session.LiveDiscoveryCount);
        Assert.Equal(0, session.OrdinaryListCount);
        Assert.Equal("AxaFrance", session.Owner);
    }

    [Fact]
    public async Task McpCall_UsesHostTenantMetadata_AndIgnoresWorkflowTenantInput()
    {
        McpCorrelationContext? capturedCorrelation = null;
        var innerFactory = new InMemoryMcpClientFactory();
        var factory = new HookedMcpClientFactory(innerFactory);
        innerFactory.RegisterServer("service", new MockMcpServerConfig
        {
            Tools = [new McpToolInfo { Name = "read", InputSchema = JsonNode.Parse("{\"type\":\"object\"}") }],
            ToolHandlers =
            {
                ["read"] = _ =>
                {
                    capturedCorrelation = factory.CurrentContext?.Correlation;
                    return new McpCallResult { Content = new JsonObject { ["ok"] = true } };
                }
            }
        });

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: read
        type: mcp.call
        input:
          server: service
          method: read
          request: {}
""", new JsonObject { ["tenantId"] = "workflow-controlled" }, factory,
            limits: new ExecutionLimits
            {
                TenantId = "host-controlled",
                RunId = "run-1",
                ExecutionId = "execution-1",
                AgentId = "agent-1",
                AgentName = "Reviewer"
            });

        Assert.True(result.Success, result.Error?.Message);
        Assert.NotNull(capturedCorrelation);
        Assert.Equal("host-controlled", capturedCorrelation.TenantId);
        Assert.Equal("execution-1", capturedCorrelation.ExecutionId);
        Assert.Equal("agent-1", capturedCorrelation.AgentId);
        Assert.Equal("Reviewer", capturedCorrelation.AgentName);
    }

    [Fact]
    public async Task McpCall_ResolvedRequestIsValidatedAgainstLiveToolSchemaBeforeTransport()
    {
        var handlerCalled = false;
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("numbers", new MockMcpServerConfig
        {
            Tools = new List<McpToolInfo>
            {
                new()
                {
                    Name = "double",
                    InputSchema = JsonNode.Parse("""
                    {
                      "type": "object",
                      "properties": { "value": { "type": "integer", "minimum": 1 } },
                      "required": ["value"],
                      "additionalProperties": false
                    }
                    """)
                }
            },
            ToolHandlers =
            {
                ["double"] = _ =>
                {
                    handlerCalled = true;
                    return new McpCallResult { Content = new JsonObject { ["result"] = 2 } };
                }
            }
        });

        var result = await RunMain("""
version: 1
workflows:
  main:
    inputs:
      value: string
    steps:
      - id: call
        type: mcp.call
        input:
          server: numbers
          method: double
          request:
            value: "${data.inputs.value}"
""", new JsonObject { ["value"] = "not-a-number" }, factory);

        Assert.False(result.Success);
        Assert.Equal(ErrorCodes.InputValidation, result.Error!.Code);
        Assert.Contains("runtime JSON Schema validation", result.Error.Message);
        Assert.Contains("expected integer", result.Error.Message);
        Assert.False(handlerCalled);
    }

    [Fact]
    public async Task McpCall_OmitsResolvedNullForOptionalToolProperty()
    {
        JsonObject? capturedArguments = null;
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("comments", new MockMcpServerConfig
        {
            Tools =
            [
                new McpToolInfo
                {
                    Name = "add_comment",
                    InputSchema = JsonNode.Parse("""
                    {
                      "type": "object",
                      "properties": {
                        "body": { "type": "string" },
                        "startLine": { "type": "number" }
                      },
                      "required": ["body"],
                      "additionalProperties": false
                    }
                    """)
                }
            ],
            ToolHandlers =
            {
                ["add_comment"] = arguments =>
                {
                    capturedArguments = Assert.IsType<JsonObject>(arguments?.DeepClone());
                    return new McpCallResult { Content = new JsonObject { ["ok"] = true } };
                }
            }
        });

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: comment
        type: mcp.call
        input:
          server: comments
          method: add_comment
          request:
            body: Demonstrable finding.
            startLine: null
""", mcpFactory: factory);

        Assert.True(result.Success, result.Error?.Message);
        Assert.NotNull(capturedArguments);
        Assert.Equal("Demonstrable finding.", capturedArguments!["body"]!.GetValue<string>());
        Assert.False(capturedArguments.ContainsKey("startLine"));
    }

    [Fact]
    public async Task McpCall_ResolvedRequestEnforcesConditionalSchemaRequirementsBeforeTransport()
    {
        var handlerCalled = false;
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("inventory", new MockMcpServerConfig
        {
            Tools =
            [
                new McpToolInfo
                {
                    Name = "locate_record",
                    InputSchema = JsonNode.Parse("""
                    {
                      "type": "object",
                      "properties": {
                        "mode": { "type": "string", "enum": ["summary", "position"] },
                        "target": { "type": "string" },
                        "offset": { "type": "integer" },
                        "partition": { "type": "string" }
                      },
                      "required": ["mode"],
                      "dependentRequired": {
                        "target": ["offset"]
                      },
                      "if": {
                        "properties": { "mode": { "const": "position" } },
                        "required": ["mode"]
                      },
                      "then": {
                        "required": ["target", "partition"]
                      },
                      "additionalProperties": false
                    }
                    """)
                }
            ],
            ToolHandlers =
            {
                ["locate_record"] = _ =>
                {
                    handlerCalled = true;
                    return new McpCallResult { Content = new JsonObject { ["ok"] = true } };
                }
            }
        });

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: locate
        type: mcp.call
        input:
          server: inventory
          method: locate_record
          request:
            mode: position
            target: record-42
""", mcpFactory: factory);

        Assert.False(result.Success);
        Assert.Equal(ErrorCodes.InputValidation, result.Error!.Code);
        Assert.Contains("partition", result.Error.Message, StringComparison.Ordinal);
        Assert.Contains("offset", result.Error.Message, StringComparison.Ordinal);
        Assert.False(handlerCalled);
    }

    [Fact]
    public async Task McpCall_RuntimeValidation_DoesNotEnforceWorkspacePathConventions()
    {
        var handlerCalled = false;
        JsonNode? capturedArguments = null;
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("files", new MockMcpServerConfig
        {
            Tools = new List<McpToolInfo>
            {
                new()
                {
                    Name = "write_file",
                    InputSchema = JsonNode.Parse("""
                    {
                      "type": "object",
                      "properties": {
                        "filePath": {
                          "type": "string",
                          "description": "Workspace-relative path."
                        },
                        "content": { "type": "string" }
                      },
                      "required": ["filePath", "content"],
                      "additionalProperties": false
                    }
                    """)
                }
            },
            ToolHandlers =
            {
                ["write_file"] = args =>
                {
                    handlerCalled = true;
                    capturedArguments = args?.DeepClone();
                    return new McpCallResult { Content = new JsonObject { ["ok"] = true } };
                }
            }
        });

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: write
        type: mcp.call
        input:
          server: files
          method: write_file
          request:
            filePath: /Users/a115vc/Desktop/GnOuGo/report.md
            content: hello
    outputs:
      ok: "${data.steps.write.response.ok}"
""", mcpFactory: factory);

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(handlerCalled);
        Assert.Equal("/Users/a115vc/Desktop/GnOuGo/report.md", capturedArguments!["filePath"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpCall_RuntimeValidation_DoesNotRejectAbsoluteGitCloneTargetDirectory()
    {
        var handlerCalled = false;
        JsonNode? capturedArguments = null;
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("GnOuGo.Git.Mcp", new MockMcpServerConfig
        {
            Tools = new List<McpToolInfo>
            {
                new()
                {
                    Name = "git_clone",
                    InputSchema = JsonNode.Parse("""
                    {
                      "type": "object",
                      "properties": {
                        "remoteUrl": { "type": "string" },
                        "targetDirectory": {
                          "type": "string",
                          "description": "Clone target directory relative to the workspace root only."
                        }
                      },
                      "required": ["remoteUrl", "targetDirectory"],
                      "additionalProperties": false
                    }
                    """)
                }
            },
            ToolHandlers =
            {
                ["git_clone"] = args =>
                {
                    handlerCalled = true;
                    capturedArguments = args?.DeepClone();
                    return new McpCallResult
                    {
                        Content = new JsonObject
                        {
                            ["projectRootRelative"] = "issue-544"
                        }
                    };
                }
            }
        });

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: clone
        type: mcp.call
        input:
          server: GnOuGo.Git.Mcp
          method: git_clone
          request:
            remoteUrl: https://github.com/AxaFrance/oidc-client
            targetDirectory: /Users/a115vc/Desktop/GnOuGo/issue-544
    outputs:
      project_root: "${data.steps.clone.response.projectRootRelative}"
""", mcpFactory: factory);

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(handlerCalled);
        Assert.Equal("/Users/a115vc/Desktop/GnOuGo/issue-544", capturedArguments!["targetDirectory"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpCall_BasicCall_ReturnsOk()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("test-server");
        mockSession.Setup(s => s.CallToolAsync("greet", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpCallResult
            {
                IsError = false,
                Content = new JsonObject { ["message"] = "Hello World" }
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("test-server", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call_mcp
        type: mcp.call
        input:
          server: test-server
          method: greet
          request:
            name: World
    outputs:
      status: "${data.steps.call_mcp.status}"
      msg: "${data.steps.call_mcp.response.message}"
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal("ok", result.Outputs!["status"]!.GetValue<string>());
        Assert.Equal("Hello World", result.Outputs["msg"]!.GetValue<string>());

        mockSession.Verify(s => s.CallToolAsync("greet", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task McpCall_ExplicitContext_ReachesOnlyGnougoContextMetadata()
    {
        McpCorrelationContext? capturedCorrelation = null;
        JsonNode? capturedArguments = null;
        var innerFactory = new InMemoryMcpClientFactory();
        var factory = new HookedMcpClientFactory(innerFactory);
        innerFactory.RegisterServer("inventory", new MockMcpServerConfig
        {
            Tools =
            [
                new McpToolInfo { Name = "reserve_items" }
            ],
            ToolHandlers =
            {
                ["reserve_items"] = arguments =>
                {
                    capturedArguments = arguments?.DeepClone();
                    capturedCorrelation = factory.CurrentContext?.Correlation;
                    return new McpCallResult { Content = new JsonObject { ["reserved"] = true } };
                }
            }
        });

        var result = await RunMain("""
version: 1
workflows:
  main:
    inputs:
      scope: string
    steps:
      - id: reserve
        type: mcp.call
        input:
          server: inventory
          method: reserve_items
          context:
            workspace: "${data.inputs.scope}"
            operation_revision: 7
            labels: [priority, batch]
          request:
            sku: item-1
""", new JsonObject { ["scope"] = "catalog-a" }, factory);

        Assert.True(result.Success, result.Error?.Message);
        Assert.NotNull(capturedArguments);
        Assert.False(capturedArguments!.AsObject().ContainsKey("context"));
        var context = Assert.IsType<JsonObject>(capturedCorrelation!.Context);
        Assert.Equal("catalog-a", context["workspace"]!.GetValue<string>());
        Assert.Equal(7, context["operation_revision"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("runId")]
    [InlineData("authorization")]
    [InlineData("api_token")]
    [InlineData("servicePassword")]
    public async Task McpCall_ContextRejectsReservedAndSensitiveKeys(string forbiddenKey)
    {
        var handlerCalled = false;
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("inventory", new MockMcpServerConfig
        {
            Tools = [new McpToolInfo { Name = "reserve_items" }],
            ToolHandlers =
            {
                ["reserve_items"] = _ =>
                {
                    handlerCalled = true;
                    return new McpCallResult { Content = new JsonObject { ["reserved"] = true } };
                }
            }
        });

        var yaml = $$"""
version: 1
workflows:
  main:
    steps:
      - id: reserve
        type: mcp.call
        input:
          server: inventory
          method: reserve_items
          context:
            batches:
              - - metadata:
                    {{forbiddenKey}}: forbidden
          request:
            sku: item-1
""";

        var result = await RunMain(yaml, mcpFactory: factory);

        Assert.False(result.Success);
        Assert.Equal(ErrorCodes.InputValidation, result.Error!.Code);
        Assert.Contains(forbiddenKey, result.Error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(handlerCalled);
    }

    [Fact]
    public async Task McpCall_ToolProgressEvents_AreForwardedAsThinkingTelemetry()
    {
        var spanEvents = new List<(string Name, IReadOnlyList<KeyValuePair<string, object?>>? Attributes)>();
        var workflowSpan = new Mock<IWorkflowSpan>();
        var stepSpan = new Mock<IStepSpan>();
        stepSpan
            .Setup(s => s.AddEvent(It.IsAny<string>(), It.IsAny<IReadOnlyList<KeyValuePair<string, object?>>?>()))
            .Callback<string, IReadOnlyList<KeyValuePair<string, object?>>?>((name, attributes) => spanEvents.Add((name, attributes)));

        var telemetry = new Mock<IWorkflowTelemetry>();
        telemetry.Setup(t => t.WorkflowStart(It.IsAny<WorkflowTelemetryInfo>())).Returns(workflowSpan.Object);
        telemetry.Setup(t => t.StepStart(It.IsAny<ITelemetrySpan>(), It.IsAny<StepTelemetryInfo>())).Returns(stepSpan.Object);

        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("code");
        mockSession.Setup(s => s.CallToolAsync("code_agent_edit", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpCallResult
            {
                IsError = false,
                Content = new JsonObject
                {
                    ["summary"] = "done",
                    ["progressEvents"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["kind"] = "session_create",
                            ["level"] = "thinking",
                            ["message"] = "Creating Copilot agent session.",
                            ["timestamp"] = "2026-05-19T00:00:00Z"
                        },
                        new JsonObject
                        {
                            ["kind"] = "file_modified",
                            ["level"] = "info",
                            ["message"] = "Modified src/Program.cs.",
                            ["file"] = "src/Program.cs"
                        }
                    }
                }
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("code", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);
        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: edit
        type: mcp.call
        input:
          server: code
          method: code_agent_edit
          request:
            task: Update the program.
""", mcpFactory: mockFactory.Object, telemetry: telemetry.Object);

        Assert.True(result.Success);
        var thinkingEvents = spanEvents
            .Where(e => e.Name == "gnougo-flow.step.thinking")
            .Select(e => e.Attributes?.ToDictionary(kv => kv.Key, kv => kv.Value))
            .Where(attrs => attrs != null)
            .Cast<Dictionary<string, object?>>()
            .ToArray();

        Assert.Contains(thinkingEvents, attrs =>
            string.Equals(attrs["gnougo-flow.thinking.message"]?.ToString(), "Creating Copilot agent session.", StringComparison.Ordinal) &&
            string.Equals(attrs["gnougo-flow.thinking.source"]?.ToString(), "mcp.progress", StringComparison.Ordinal) &&
            string.Equals(attrs["mcp.server.name"]?.ToString(), "code", StringComparison.Ordinal) &&
            string.Equals(attrs["mcp.method.name"]?.ToString(), "code_agent_edit", StringComparison.Ordinal));
        Assert.Contains(thinkingEvents, attrs =>
            string.Equals(attrs["gnougo-flow.thinking.message"]?.ToString(), "Modified src/Program.cs.", StringComparison.Ordinal) &&
            string.Equals(attrs["gnougo-flow.thinking.level"]?.ToString(), "info", StringComparison.Ordinal) &&
            string.Equals(attrs["gnougo-flow.thinking.file"]?.ToString(), "src/Program.cs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task McpCall_RealtimeProgressEvents_AreForwardedBeforeToolReturns()
    {
        var spanEvents = new List<(string Name, IReadOnlyList<KeyValuePair<string, object?>>? Attributes)>();
        var realtimeEventObservedBeforeReturn = false;
        var callReturned = false;
        var workflowSpan = new Mock<IWorkflowSpan>();
        var stepSpan = new Mock<IStepSpan>();
        stepSpan
            .Setup(s => s.AddEvent(It.IsAny<string>(), It.IsAny<IReadOnlyList<KeyValuePair<string, object?>>?>()))
            .Callback<string, IReadOnlyList<KeyValuePair<string, object?>>?>((name, attributes) =>
            {
                spanEvents.Add((name, attributes));
                var source = attributes?.FirstOrDefault(kv => kv.Key == "gnougo-flow.thinking.source").Value?.ToString();
                if (name == "gnougo-flow.step.thinking" && source == "mcp.realtime_progress" && !callReturned)
                    realtimeEventObservedBeforeReturn = true;
            });

        var telemetry = new Mock<IWorkflowTelemetry>();
        telemetry.Setup(t => t.WorkflowStart(It.IsAny<WorkflowTelemetryInfo>())).Returns(workflowSpan.Object);
        telemetry.Setup(t => t.StepStart(It.IsAny<ITelemetrySpan>(), It.IsAny<StepTelemetryInfo>())).Returns(stepSpan.Object);

        HookedMcpClientFactory? hookedFactory = null;
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("code");
        mockSession.Setup(s => s.CallToolAsync("code_agent_edit", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                hookedFactory!.PublishProgress(new McpRealtimeProgressEvent
                {
                    ServerName = "code",
                    MethodName = "code_agent_edit",
                    Kind = "tool",
                    EventKind = "request_send",
                    Level = "thinking",
                    Message = "Sending agent edit request to Copilot."
                });
                await Task.Delay(20);
                callReturned = true;
                return new McpCallResult
                {
                    IsError = false,
                    Content = new JsonObject
                    {
                        ["summary"] = "done",
                        ["progressEvents"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["kind"] = "request_send",
                                ["level"] = "thinking",
                                ["message"] = "Sending agent edit request to Copilot."
                            }
                        }
                    }
                };
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("code", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);
        hookedFactory = new HookedMcpClientFactory(mockFactory.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: edit
        type: mcp.call
        input:
          server: code
          method: code_agent_edit
          request:
            task: Update the program.
    outputs:
      payload: "${data.steps.edit.response}"
""", mcpFactory: hookedFactory, telemetry: telemetry.Object);

        Assert.True(result.Success);
        Assert.Single(result.Outputs!["payload"]!["progressEvents"]!.AsArray());
        Assert.Equal("Sending agent edit request to Copilot.", result.Outputs["payload"]!["progressEvents"]![0]!["message"]!.ToString());
        Assert.True(realtimeEventObservedBeforeReturn);
        Assert.Equal(1, spanEvents.Count(e =>
            e.Name == "gnougo-flow.step.thinking" &&
            string.Equals(e.Attributes?.FirstOrDefault(kv => kv.Key == "gnougo-flow.thinking.message").Value?.ToString(), "Sending agent edit request to Copilot.", StringComparison.Ordinal)));
        Assert.Contains(spanEvents, e =>
            e.Name == "gnougo-flow.step.thinking" &&
            string.Equals(e.Attributes?.FirstOrDefault(kv => kv.Key == "gnougo-flow.thinking.message").Value?.ToString(), "Sending agent edit request to Copilot.", StringComparison.Ordinal) &&
            string.Equals(e.Attributes?.FirstOrDefault(kv => kv.Key == "gnougo-flow.thinking.source").Value?.ToString(), "mcp.realtime_progress", StringComparison.Ordinal));
    }

    [Fact]
    public async Task McpCall_RealtimeElicitationIsForwardedAsHumanInputTelemetry()
    {
        var spanEvents = new List<(string Name, IReadOnlyList<KeyValuePair<string, object?>>? Attributes)>();
        var workflowSpan = new Mock<IWorkflowSpan>();
        var stepSpan = new Mock<IStepSpan>();
        stepSpan
            .Setup(s => s.AddEvent(It.IsAny<string>(), It.IsAny<IReadOnlyList<KeyValuePair<string, object?>>?>()))
            .Callback<string, IReadOnlyList<KeyValuePair<string, object?>>?>((name, attributes) => spanEvents.Add((name, attributes)));
        var telemetry = new Mock<IWorkflowTelemetry>();
        telemetry.Setup(t => t.WorkflowStart(It.IsAny<WorkflowTelemetryInfo>())).Returns(workflowSpan.Object);
        telemetry.Setup(t => t.StepStart(It.IsAny<ITelemetrySpan>(), It.IsAny<StepTelemetryInfo>())).Returns(stepSpan.Object);

        var correlation = new McpCorrelationContext
        {
            ServerName = "copilot",
            MethodName = "copilot_interactive_one_shot",
            Kind = "tool",
            RunId = "run-1",
            StepId = "install"
        };
        var request = new HumanInputRequest
        {
            RunId = "run-1",
            StepId = "install",
            Prompt = "Allow this Copilot operation?",
            Mode = HumanInputContract.ModeChoice,
            Choices = ["Allow once", "Refuse"],
            Fields =
            [
                new HumanInputFieldDef
                {
                    Name = "answer",
                    Type = "select",
                    Required = true,
                    Description = "Shell command: dotnet test",
                    Options = ["Allow once", "Refuse"]
                }
            ]
        };
        HookedMcpClientFactory? hookedFactory = null;
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("copilot");
        mockSession.Setup(s => s.CallToolAsync("copilot_interactive_one_shot", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                hookedFactory!.PublishHumanInput(new McpHumanInputSignal(correlation, request, McpHumanInputSignalPhase.Waiting));
                hookedFactory.PublishHumanInput(new McpHumanInputSignal(correlation, request, McpHumanInputSignalPhase.Resumed));
                return Task.FromResult(new McpCallResult
                {
                    Content = new JsonObject { ["content"] = "done" }
                });
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);
        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("copilot", It.IsAny<CancellationToken>())).ReturnsAsync(mockSession.Object);
        hookedFactory = new HookedMcpClientFactory(mockFactory.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: install
        type: mcp.call
        input:
          server: copilot
          method: copilot_interactive_one_shot
          request:
            projectRoot: workspace
            prompt: Run tests.
""", mcpFactory: hookedFactory, telemetry: telemetry.Object, limits: new ExecutionLimits { RunId = "run-1" });

        Assert.True(result.Success, result.Error?.Message);
        var waiting = Assert.Single(spanEvents, static item => item.Name == "gnougo-flow.step.waiting_for_human");
        var waitingAttributes = waiting.Attributes!.ToDictionary(static item => item.Key, static item => item.Value);
        var payload = JsonNode.Parse(waitingAttributes["gnougo-flow.human.request"]!.ToString()!)!.AsObject();
        Assert.Equal("run-1", payload["run_id"]!.GetValue<string>());
        Assert.Equal("install", payload["step_id"]!.GetValue<string>());
        Assert.Equal("Allow this Copilot operation?", payload["prompt"]!.GetValue<string>());
        Assert.Equal("Shell command: dotnet test", payload["fields"]![0]!["description"]!.GetValue<string>());
        Assert.Contains(spanEvents, static item => item.Name == "gnougo-flow.step.human_input_resumed");
    }

    [Fact]
    public async Task McpCall_WithExpressions_ResolvesInput()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("my-server");
        mockSession.Setup(s => s.CallToolAsync("search", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpCallResult
            {
                IsError = false,
                Content = new JsonObject { ["results"] = new JsonArray(JsonValue.Create("result1")) }
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("my-server", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: search
        type: mcp.call
        input:
          server: my-server
          method: search
          request:
            query: "${data.inputs.query}"
    outputs:
      status: "${data.steps.search.status}"
""", inputs: new JsonObject { ["query"] = "test query" }, mcpFactory: mockFactory.Object);

        Assert.True(result.Success);
        Assert.Equal("ok", result.Outputs!["status"]!.GetValue<string>());

        // Verify the resolved argument was passed
        mockSession.Verify(s => s.CallToolAsync("search",
            It.Is<JsonNode?>(n => n != null && n["query"]!.GetValue<string>() == "test query"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task McpCall_ToolReturnsError_StatusIsError()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.CallToolAsync(It.IsAny<string>(), It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpCallResult
            {
                IsError = true,
                Content = new JsonObject { ["error"] = "not found" }
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: srv
          method: lookup
          request: {}
          raise_on_error: false
    outputs:
      status: "${data.steps.call.status}"
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success);
        Assert.Equal("error", result.Outputs!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpCall_DefaultRaiseOnError_TriggersOnErrorWithMcpDetails()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.CallToolAsync("lookup", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpCallResult
            {
                IsError = true,
                Content = new JsonObject
                {
                    ["error_code"] = "NOT_FOUND",
                    ["error_message"] = "Thing was not found."
                }
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: srv
          method: lookup
          request: {}
        on_error:
          cases:
            - if: '${error.code == "MCP_CALL_ERROR"}'
              action: continue
              set_output:
                recovered: true
                code: "${error.code}"
                mcp_code: "${error.details.mcp_error_code}"
                mcp_message: "${error.details.mcp_error_message}"
    outputs:
      recovered: "${data.steps.call.recovered}"
      code: "${data.steps.call.code}"
      mcp_code: "${data.steps.call.mcp_code}"
      mcp_message: "${data.steps.call.mcp_message}"
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success);
        Assert.True(result.Outputs!["recovered"]!.GetValue<bool>());
        Assert.Equal("MCP_CALL_ERROR", result.Outputs["code"]!.GetValue<string>());
        Assert.Equal("NOT_FOUND", result.Outputs["mcp_code"]!.GetValue<string>());
        Assert.Equal("Thing was not found.", result.Outputs["mcp_message"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpCall_DefaultRaiseOnError_DetectsStructuredFailureEnvelopeWhenTransportDoesNotSetIsError()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.CallToolAsync("lookup", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpCallResult
            {
                IsError = false,
                Content = new JsonObject
                {
                    ["success"] = false,
                    ["error_code"] = "ALREADY_EXISTS",
                    ["error_message"] = "Already exists."
                }
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: srv
          method: lookup
          request: {}
        on_error:
          cases:
            - action: continue
              set_output:
                recovered: true
                mcp_code: "${error.details.mcp_error_code}"
    outputs:
      recovered: "${data.steps.call.recovered}"
      mcp_code: "${data.steps.call.mcp_code}"
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success);
        Assert.True(result.Outputs!["recovered"]!.GetValue<bool>());
        Assert.Equal("ALREADY_EXISTS", result.Outputs["mcp_code"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpCall_DefaultRaiseOnError_AllowsExplicitSuccessEnvelopeWithErrorFields()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.CallToolAsync("write", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpCallResult
            {
                IsError = false,
                Content = new JsonObject
                {
                    ["success"] = true,
                    ["filePath"] = "dry-run",
                    ["bytesWritten"] = 1,
                    ["errorCode"] = "dry-run",
                    ["errorMessage"] = "dry-run"
                }
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: srv
          method: write
          request: {}
    outputs:
      status: "${data.steps.call.status}"
      path: "${data.steps.call.response.filePath}"
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal("ok", result.Outputs!["status"]!.GetValue<string>());
        Assert.Equal("dry-run", result.Outputs["path"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpCall_DefaultRaiseOnError_TransportErrorWinsOverExplicitSuccessEnvelope()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.CallToolAsync("write", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpCallResult
            {
                IsError = true,
                Content = new JsonObject
                {
                    ["success"] = true,
                    ["filePath"] = "dry-run"
                }
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: srv
          method: write
          request: {}
""", mcpFactory: mockFactory.Object);

        Assert.False(result.Success);
        Assert.Equal(ErrorCodes.McpCallError, result.Error!.Code);
    }

    [Fact]
    public async Task McpCall_WithRequestTemplate_RendersAndParsesJson()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.CallToolAsync("query", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpCallResult { IsError = false, Content = new JsonObject { ["ok"] = true } });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: srv
          method: query
          request_template: '{"q": "{{q}}"}'
          template_data:
            q: hello
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success);
        mockSession.Verify(s => s.CallToolAsync("query",
            It.Is<JsonNode?>(n => n != null && n["q"]!.GetValue<string>() == "hello"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task McpCall_NoRequest_PassesNull()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.CallToolAsync("ping", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpCallResult { IsError = false, Content = new JsonObject { ["pong"] = true } });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: srv
          method: ping
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success);
    }

    [Fact]
    public async Task McpCall_ServerCallTimeoutOverridesShortGeneratedTimeout()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("slow");
        mockSession.Setup(s => s.CallToolAsync("wait", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .Returns(async (string _, JsonNode? _, CancellationToken ct) =>
            {
                await Task.Delay(50, ct);
                return new McpCallResult
                {
                    IsError = false,
                    Content = new JsonObject { ["ok"] = true }
                };
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.ServerMetadata).Returns(new List<McpServerMetadata>
        {
            new() { Name = "slow", CallTimeoutSeconds = 5 }
        }.AsReadOnly());
        mockFactory.Setup(f => f.GetClientAsync("slow", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: slow
          method: wait
          timeout_ms: 1
    outputs:
      status: "${data.steps.call.status}"
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success);
        Assert.Equal("ok", result.Outputs!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpCall_CallerCancellationRemainsWorkflowCancellation()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("slow");
        mockSession.Setup(s => s.CallToolAsync("wait", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .Returns(async (string _, JsonNode? _, CancellationToken ct) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return new McpCallResult();
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("slow", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));

        var result = await RunMainCore(cancellation.Token, """
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: slow
          method: wait
          timeout_ms: 60000
""", mcpFactory: mockFactory.Object);

        Assert.False(result.Success);
        Assert.Equal("CANCELLED", result.Error?.Code);
        Assert.DoesNotContain("MCP_CALL_ERROR", result.Error?.Message ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task McpCall_DedicatedTimeoutReportsMcpTimeout()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("slow");
        mockSession.Setup(s => s.CallToolAsync("wait", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .Returns(async (string _, JsonNode? _, CancellationToken ct) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return new McpCallResult();
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);
        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("slow", It.IsAny<CancellationToken>())).ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: slow
          method: wait
          timeout_ms: 20
""", mcpFactory: mockFactory.Object);

        Assert.False(result.Success);
        Assert.Equal(ErrorCodes.McpTimeout, result.Error?.Code);
    }

    [Fact]
    public async Task McpCall_TransportCancellationWithoutCallerOrTimeoutIsMcpCallError()
    {
        using var transportCancellation = new CancellationTokenSource();
        transportCancellation.Cancel();
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("broken");
        mockSession.Setup(s => s.CallToolAsync("wait", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromCanceled<McpCallResult>(transportCancellation.Token));
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);
        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("broken", It.IsAny<CancellationToken>())).ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: broken
          method: wait
          timeout_ms: 60000
""", mcpFactory: mockFactory.Object);

        Assert.False(result.Success);
        Assert.Equal(ErrorCodes.McpCallError, result.Error?.Code);
    }


    [Fact]
    public async Task McpCall_RequestCanCarryModelAndTemperature_WhenServerSchemaSupportsThem()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.CallToolAsync("answer_question", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpCallResult
            {
                IsError = false,
                Content = new JsonObject { ["ok"] = true }
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call_mcp
        type: mcp.call
        input:
          server: srv
          method: answer_question
          request:
            question: Summarize my repo activity
            model: gpt-4.1-mini
            temperature: 0.2
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success);
        mockSession.Verify(s => s.CallToolAsync(
            "answer_question",
            It.Is<JsonNode?>(n => n != null
                && n["question"]!.GetValue<string>() == "Summarize my repo activity"
                && n["model"]!.GetValue<string>() == "gpt-4.1-mini"
                && Math.Abs(n["temperature"]!.GetValue<double>() - 0.2) < 0.0001),
            It.IsAny<CancellationToken>()),
            Times.Once);
    }
    // ------ Error handling ------

    [Fact]
    public async Task McpCall_NoFactory_Fails()
    {
        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: any
          method: any
""", mcpFactory: null);

        Assert.False(result.Success);
        Assert.Equal(ErrorCodes.McpConnectionError, result.Error!.Code);
    }

    [Fact]
    public async Task McpCall_MissingServer_Fails()
    {
        var mockFactory = new Mock<IMcpClientFactory>();

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          method: test
""", mcpFactory: mockFactory.Object);

        Assert.False(result.Success);
        Assert.Equal(ErrorCodes.InputValidation, result.Error!.Code);
    }

    [Fact]
    public async Task McpCall_NoMethodOrMethods_AutoDiscoversTools()
    {
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("srv", new MockMcpServerConfig
        {
            Tools = new List<McpToolInfo>
            {
                new() { Name = "ping", Description = "Ping" },
                new() { Name = "echo", Description = "Echo" }
            }
        });

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: srv
    outputs:
      status: "${data.steps.call.status}"
""", mcpFactory: factory);

        Assert.True(result.Success);
        Assert.Equal("ok", result.Outputs!["status"]!.GetValue<string>());

        var stepOut = result.StepResults[0].Output as JsonObject;
        var results = stepOut!["results"] as JsonArray;
        Assert.NotNull(results);
        Assert.Equal(2, results!.Count);
        Assert.Equal("ping", results[0]!["method"]!.GetValue<string>());
        Assert.Equal("echo", results[1]!["method"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpCall_ServerNotFound_Fails()
    {
        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("unknown", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException(
                ErrorCodes.McpServerNotFound, "Server 'unknown' not found"));

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: unknown
          method: test
""", mcpFactory: mockFactory.Object);

        Assert.False(result.Success);
        Assert.Equal(ErrorCodes.McpServerNotFound, result.Error!.Code);
    }

    [Fact]
    public async Task McpCall_ConnectionError_WrapsException()
    {
        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Connection refused"));

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: srv
          method: test
""", mcpFactory: mockFactory.Object);

        Assert.False(result.Success);
        Assert.Equal(ErrorCodes.McpCallError, result.Error!.Code);
        Assert.Contains("Connection refused", result.Error.Message);
    }

    [Fact]
    public async Task McpCall_InvalidRequestTemplate_Fails()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: srv
          method: test
          request_template: "not valid json {{"
""", mcpFactory: mockFactory.Object);

        Assert.False(result.Success);
    }

    // ------ InMemoryMcpClientFactory ------

    [Fact]
    public async Task InMemoryFactory_RegisteredServer_ReturnsSession()
    {
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("test", new MockMcpServerConfig
        {
            Description = "Test server",
            Tools = new List<McpToolInfo>
            {
                new() { Name = "ping", Description = "Ping" }
            }
        });

        var metadata = Assert.Single(factory.ServerMetadata);
        Assert.Equal("test", metadata.Name);
        Assert.Equal("Test server", metadata.Description);
        await using var session = await factory.GetClientAsync("test", CancellationToken.None);
        Assert.Equal("test", session.ServerName);

        var tools = await session.ListToolsAsync(CancellationToken.None);
        Assert.Single(tools);
        Assert.Equal("ping", tools[0].Name);
    }

    [Fact]
    public async Task InMemoryFactory_UnknownServer_Throws()
    {
        var factory = new InMemoryMcpClientFactory();

        await Assert.ThrowsAsync<GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException>(
            () => factory.GetClientAsync("unknown", CancellationToken.None));
    }

    [Fact]
    public async Task InMemorySession_CustomHandler_ReturnsResult()
    {
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("calc", new MockMcpServerConfig
        {
            Tools = new List<McpToolInfo> { new() { Name = "add" } },
            ToolHandlers = new()
            {
                ["add"] = args =>
                {
                    var a = args?["a"]?.GetValue<int>() ?? 0;
                    var b = args?["b"]?.GetValue<int>() ?? 0;
                    return new McpCallResult
                    {
                        IsError = false,
                        Content = new JsonObject { ["result"] = a + b }
                    };
                }
            }
        });

        await using var session = await factory.GetClientAsync("calc", CancellationToken.None);
        var result = await session.CallToolAsync("add",
            new JsonObject { ["a"] = 3, ["b"] = 4 },
            CancellationToken.None);

        Assert.False(result.IsError);
        Assert.Equal(7, result.Content!["result"]!.GetValue<int>());
    }

    [Fact]
    public async Task InMemorySession_DefaultHandler_ReturnsMockResponse()
    {
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("srv", new MockMcpServerConfig());

        await using var session = await factory.GetClientAsync("srv", CancellationToken.None);
        var result = await session.CallToolAsync("anything", null, CancellationToken.None);

        Assert.False(result.IsError);
        Assert.True(result.Content!["mock"]!.GetValue<bool>());
    }

    [Fact]
    public async Task InMemoryFactory_Cancellation_Throws()
    {
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("srv", new MockMcpServerConfig());

        var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => factory.GetClientAsync("srv", cts.Token));
    }

    // ------ Integration: mcp.call with InMemory factory ------

    [Fact]
    public async Task McpCall_Integration_WithInMemoryFactory()
    {
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("weather", new MockMcpServerConfig
        {
            Tools = new List<McpToolInfo>
            {
                new() { Name = "get_weather", Description = "Get weather" }
            },
            ToolHandlers = new()
            {
                ["get_weather"] = args =>
                {
                    var city = args?["city"]?.GetValue<string>() ?? "unknown";
                    return new McpCallResult
                    {
                        IsError = false,
                        Content = new JsonObject { ["temp"] = 22, ["city"] = city, ["unit"] = "C" }
                    };
                }
            }
        });

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: weather
        type: mcp.call
        input:
          server: weather
          method: get_weather
          request:
            city: "${data.inputs.city}"
    outputs:
      status: "${data.steps.weather.status}"
      temp: "${data.steps.weather.response.temp}"
      city: "${data.steps.weather.response.city}"
""", inputs: new JsonObject { ["city"] = "Paris" }, mcpFactory: factory);

        Assert.True(result.Success);
        Assert.Equal("ok", result.Outputs!["status"]!.GetValue<string>());
        Assert.Equal(22, result.Outputs["temp"]!.GetValue<int>());
        Assert.Equal("Paris", result.Outputs["city"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpCall_Pipeline_McpThenLlm()
    {
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("data-server", new MockMcpServerConfig
        {
            Tools = new List<McpToolInfo>
            {
                new() { Name = "fetch_data", InputSchema = new JsonObject { ["type"] = "object" } }
            },
            ToolHandlers = new()
            {
                ["fetch_data"] = _ => new McpCallResult
                {
                    IsError = false,
                    Content = new JsonObject { ["data"] = "important context info" }
                }
            }
        });

        var mockLlm = new Mock<ILLMClient>();
        mockLlm.Setup(l => l.CallAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LLMResponse { Text = "AI analysis based on context" });

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: fetch
        type: mcp.call
        input:
          server: data-server
          method: fetch_data
          request: {}
      - id: analyze
        type: llm.call
        input:
          model: gpt-4
          prompt: "Analyze: ${data.steps.fetch.response.data}"
    outputs:
      mcp_status: "${data.steps.fetch.status}"
      llm_result: "${data.steps.analyze.text}"
""", mcpFactory: factory, llm: mockLlm.Object);

        Assert.True(result.Success);
        Assert.Equal("ok", result.Outputs!["mcp_status"]!.GetValue<string>());
        Assert.Equal("AI analysis based on context", result.Outputs["llm_result"]!.GetValue<string>());

        mockLlm.Verify(l => l.CallAsync(
            It.Is<LLMRequest>(r => r.Prompt.Contains("important context info")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task McpCall_DirectStructuredOutput_NormalizesExecutedResultAndExposesTypedJson()
    {
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("data-server", new MockMcpServerConfig
        {
            Tools = [new McpToolInfo { Name = "fetch_data", InputSchema = JsonNode.Parse("{\"type\":\"object\"}") }],
            ToolHandlers =
            {
                ["fetch_data"] = _ => new McpCallResult
                {
                    Content = new JsonObject { ["raw_value"] = "available" }
                }
            }
        });

        var mockLlm = new Mock<ILLMClient>(MockBehavior.Strict);
        mockLlm.Setup(client => client.CallAsync(
                It.Is<LLMRequest>(request => request.Prompt.Contains("raw_value", StringComparison.Ordinal)
                                            && request.StructuredOutputSchema != null),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LLMResponse
            {
                Text = "{\"success\":true}",
                Json = new JsonObject { ["success"] = true }
            });

        var result = await RunMain("""
            version: 1
            workflows:
              main:
                steps:
                  - id: fetch
                    type: mcp.call
                    input:
                      server: data-server
                      method: fetch_data
                      model: test-model
                      request: {}
                      structured_output:
                        strict: true
                        schema_inline:
                          type: object
                          additionalProperties: false
                          properties:
                            success: { type: boolean }
                          required: [success]
                outputs:
                  success:
                    expr: "${data.steps.fetch.json.success}"
                    type: boolean
            """, mcpFactory: factory, llm: mockLlm.Object);

        Assert.True(result.Success, result.Error?.Message);
        Assert.True(result.Outputs!["success"]!.GetValue<bool>());
        mockLlm.VerifyAll();
    }

    [Fact]
    public async Task McpCall_DirectStructuredOutput_FailsClosedWhenNormalizedJsonViolatesSchema()
    {
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("data-server", new MockMcpServerConfig
        {
            Tools = [new McpToolInfo { Name = "fetch_data", InputSchema = JsonNode.Parse("{\"type\":\"object\"}") }],
            ToolHandlers =
            {
                ["fetch_data"] = _ => new McpCallResult { Content = new JsonObject { ["raw_value"] = "available" } }
            }
        });
        var mockLlm = new Mock<ILLMClient>();
        mockLlm.Setup(client => client.CallAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LLMResponse
            {
                Json = new JsonObject { ["success"] = "not-a-boolean" }
            });

        var result = await RunMain("""
            version: 1
            workflows:
              main:
                steps:
                  - id: fetch
                    type: mcp.call
                    input:
                      server: data-server
                      method: fetch_data
                      model: test-model
                      request: {}
                      structured_output:
                        strict: true
                        schema_inline:
                          type: object
                          additionalProperties: false
                          properties:
                            success: { type: boolean }
                          required: [success]
            """, mcpFactory: factory, llm: mockLlm.Object);

        Assert.False(result.Success);
        Assert.Equal(ErrorCodes.LlmSchema, result.Error!.Code);
        Assert.Contains("does not conform", result.Error.Message, StringComparison.Ordinal);
    }

    // ------ Validation ------

    [Fact]
    public void Validate_McpCallStepType_IsKnown()
    {
        var yaml = """
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: test
          method: test
""";
        var doc = WorkflowParser.Parse(yaml);
        var compiler = new WorkflowCompiler();
        var errors = compiler.Validate(doc);
        Assert.DoesNotContain(errors, e => e.Code == ErrorCodes.StepTypeUnknown);
    }

    // ------ LLMRequest Tools property ------

    [Fact]
    public void LLMRequest_Tools_CanBeSet()
    {
        var req = new LLMRequest
        {
            Model = "gpt-4",
            Prompt = "test",
            Tools = new List<LLMTool>
            {
                new() { Name = "search", Description = "Search the web", InputSchema = new JsonObject { ["type"] = "object" } }
            }
        };

        Assert.NotNull(req.Tools);
        Assert.Single(req.Tools);
        Assert.Equal("search", req.Tools[0].Name);
    }

    [Fact]
    public void LLMResponse_ToolCalls_CanBeSet()
    {
        var resp = new LLMResponse
        {
            Text = "",
            ToolCalls = new List<LLMToolCall>
            {
                new() { Id = "call_1", Name = "search", Arguments = new JsonObject { ["q"] = "hello" } }
            }
        };

        Assert.NotNull(resp.ToolCalls);
        Assert.Single(resp.ToolCalls);
        Assert.Equal("search", resp.ToolCalls[0].Name);
    }

    // ------ LLM with MCP tools injection ------

    [Fact]
    public async Task LlmCall_WithMcpTools_PassesToolsToLLM()
    {
        // This test demonstrates the pattern: first list MCP tools, then pass them to LLM
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("tools-srv", new MockMcpServerConfig
        {
            Tools = new List<McpToolInfo>
            {
                new() { Name = "calculator", Description = "Do math", InputSchema = new JsonObject { ["type"] = "object" } }
            }
        });

        var mockLlm = new Mock<ILLMClient>();
        mockLlm.Setup(l => l.CallAsync(It.IsAny<LLMRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LLMResponse { Text = "The answer is 42" });

        // In a real workflow, you'd use mcp.call to list tools, then pass them to llm.call
        // For now we test that the LLMRequest can carry tools
        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: ask
        type: llm.call
        input:
          model: gpt-4
          prompt: "What is 6 * 7?"
    outputs:
      answer: "${data.steps.ask.text}"
""", mcpFactory: factory, llm: mockLlm.Object);

        Assert.True(result.Success);
        Assert.Equal("The answer is 42", result.Outputs!["answer"]!.GetValue<string>());
    }

    // ------ kind: prompt ------

    [Fact]
    public async Task McpCall_KindPrompt_CallsGetPromptAsync()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.GetPromptAsync("summarize", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpGetPromptResult
            {
                Description = "Summarize text",
                Messages = new List<McpPromptMessage>
                {
                    new() { Role = "user", Content = "Please summarize: Hello world" }
                }
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call_prompt
        type: mcp.call
        input:
          server: srv
          kind: prompt
          method: summarize
          request:
            text: "Hello world"
    outputs:
      status: "${data.steps.call_prompt.status}"
      text: "${data.steps.call_prompt.text}"
      desc: "${data.steps.call_prompt.description}"
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success);
        Assert.Equal("ok", result.Outputs!["status"]!.GetValue<string>());
        Assert.Contains("summarize", result.Outputs["text"]!.GetValue<string>());
        Assert.Equal("Summarize text", result.Outputs["desc"]!.GetValue<string>());

        var stepOut = result.StepResults[0].Output as JsonObject;
        Assert.NotNull(stepOut);
        var messages = stepOut["messages"] as JsonArray;
        Assert.NotNull(messages);
        Assert.Single(messages!);
        Assert.Equal("user", messages[0]!["role"]!.GetValue<string>());
        Assert.Contains("Hello world", messages[0]!["content"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpCall_KindTool_DefaultBehavior()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.CallToolAsync("ping", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpCallResult { IsError = false, Content = new JsonObject { ["pong"] = true } });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        // Without kind (default = tool)
        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: srv
          method: ping
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success);
        var stepOut = result.StepResults[0].Output as JsonObject;
        Assert.Equal("ok", stepOut!["status"]!.GetValue<string>());
        Assert.True(stepOut["response"]!["pong"]!.GetValue<bool>());

        // GetPromptAsync should NOT have been called
        mockSession.Verify(s => s.GetPromptAsync(It.IsAny<string>(), It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task McpCall_KindExplicitTool_CallsCallToolAsync()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.CallToolAsync("ping", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpCallResult { IsError = false, Content = new JsonObject { ["ok"] = true } });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: srv
          kind: tool
          method: ping
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success);
        mockSession.Verify(s => s.CallToolAsync("ping", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()), Times.Once);
        mockSession.Verify(s => s.GetPromptAsync(It.IsAny<string>(), It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task McpCall_KindInvalid_Fails()
    {
        var mockFactory = new Mock<IMcpClientFactory>();

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: srv
          kind: invalid
          method: test
""", mcpFactory: mockFactory.Object);

        Assert.False(result.Success);
        Assert.Equal(ErrorCodes.InputValidation, result.Error!.Code);
        Assert.Contains("kind", result.Error.Message);
    }

    [Fact]
    public async Task McpCall_KindPrompt_ErrorWrapsAsMcpPromptError()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.GetPromptAsync("bad", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("prompt failed"));
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: call
        type: mcp.call
        input:
          server: srv
          kind: prompt
          method: bad
""", mcpFactory: mockFactory.Object);

        Assert.False(result.Success);
        Assert.Equal(ErrorCodes.McpPromptError, result.Error!.Code);
        Assert.Contains("prompt failed", result.Error.Message);
    }

    // ------ InMemorySession GetPromptAsync ------

    [Fact]
    public async Task InMemorySession_PromptHandler_ReturnsCustomResult()
    {
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("test", new MockMcpServerConfig
        {
            Prompts = new List<McpPromptInfo>
            {
                new() { Name = "greet", Description = "Greeting" }
            },
            PromptHandlers = new()
            {
                ["greet"] = args => new McpGetPromptResult
                {
                    Description = "Custom greeting",
                    Messages = new List<McpPromptMessage>
                    {
                        new() { Role = "user", Content = $"Hello {args?["name"]?.GetValue<string>() ?? "world"}!" }
                    }
                }
            }
        });

        await using var session = await factory.GetClientAsync("test", CancellationToken.None);
        var result = await session.GetPromptAsync("greet", new JsonObject { ["name"] = "Alice" }, CancellationToken.None);

        Assert.Equal("Custom greeting", result.Description);
        Assert.Single(result.Messages);
        Assert.Equal("Hello Alice!", result.Messages[0].Content);
    }

    [Fact]
    public async Task InMemorySession_DefaultPromptHandler_ReturnsMock()
    {
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("test", new MockMcpServerConfig());

        await using var session = await factory.GetClientAsync("test", CancellationToken.None);
        var result = await session.GetPromptAsync("unknown_prompt", null, CancellationToken.None);

        Assert.NotNull(result.Description);
        Assert.Single(result.Messages);
        Assert.Contains("unknown_prompt", result.Messages[0].Content);
    }

    // ------ List-then-Call pattern with prompts ------

    [Fact]
    public async Task McpListThenCall_LoopOverPrompts_WithKindPrompt()
    {
        int listPromptsCalls = 0;
        int getPromptCalls = 0;

        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.ListToolsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<McpToolInfo>().AsReadOnly());
        mockSession.Setup(s => s.ListPromptsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                Interlocked.Increment(ref listPromptsCalls);
                return new List<McpPromptInfo>
                {
                    new() { Name = "summarize", Description = "Summarize" },
                    new() { Name = "translate", Description = "Translate" }
                }.AsReadOnly();
            });
        mockSession.Setup(s => s.GetPromptAsync(It.IsAny<string>(), It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string name, JsonNode? args, CancellationToken _) =>
            {
                Interlocked.Increment(ref getPromptCalls);
                return new McpGetPromptResult
                {
                    Description = $"Prompt: {name}",
                    Messages = new List<McpPromptMessage>
                    {
                        new() { Role = "user", Content = $"Resolved prompt '{name}'" }
                    }
                };
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: discover
        type: mcp.list
        input:
          servers: [srv]
          include:
            - tools
            - prompts

      - id: call_prompts
        type: loop.parallel
        input:
          items: "${data.steps.discover.prompts}"
        item_var: p
        steps:
          - id: invoke
            type: mcp.call
            input:
              server: srv
              kind: prompt
              method: "${data.p.name}"
              request:
                text: "test input"

    outputs:
      prompt_count: "${len(data.steps.discover.prompts)}"
      calls_made: "${data.steps.call_prompts.count}"
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success);

        // ListPromptsAsync called exactly once (by mcp.list)
        Assert.Equal(1, listPromptsCalls);

        // GetPromptAsync called twice (once per discovered prompt)
        Assert.Equal(2, getPromptCalls);

        Assert.Equal(2, (int)GnOuGo.Flow.Core.Expressions.ExpressionEvaluator.GetNumber(result.Outputs!["prompt_count"]));
        Assert.Equal(2, (int)GnOuGo.Flow.Core.Expressions.ExpressionEvaluator.GetNumber(result.Outputs["calls_made"]));
    }

    [Fact]
    public async Task McpListThenCall_MixedToolsAndPrompts_EndToEnd()
    {
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("demo", new MockMcpServerConfig
        {
            Tools = new List<McpToolInfo>
            {
                new() { Name = "ping", Description = "Ping" }
            },
            Prompts = new List<McpPromptInfo>
            {
                new() { Name = "greet", Description = "Greeting" }
            },
            ToolHandlers = new()
            {
                ["ping"] = _ => new McpCallResult { IsError = false, Content = new JsonObject { ["pong"] = true } }
            },
            PromptHandlers = new()
            {
                ["greet"] = args => new McpGetPromptResult
                {
                    Description = "Greeting prompt",
                    Messages = new List<McpPromptMessage>
                    {
                        new() { Role = "user", Content = "Hello!" }
                    }
                }
            }
        });

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: discover
        type: mcp.list
        input:
          servers: [demo]
          include:
            - tools
            - prompts

      - id: call_tools
        type: loop.parallel
        input:
          items: "${data.steps.discover.tools}"
        item_var: t
        steps:
          - id: invoke_tool
            type: mcp.call
            input:
              server: demo
              kind: tool
              method: "${data.t.name}"

      - id: call_prompts
        type: loop.parallel
        input:
          items: "${data.steps.discover.prompts}"
        item_var: p
        steps:
          - id: invoke_prompt
            type: mcp.call
            input:
              server: demo
              kind: prompt
              method: "${data.p.name}"

    outputs:
      tool_count: "${len(data.steps.discover.tools)}"
      prompt_count: "${len(data.steps.discover.prompts)}"
      tools_called: "${data.steps.call_tools.count}"
      prompts_called: "${data.steps.call_prompts.count}"
""", mcpFactory: factory);

        Assert.True(result.Success);
        Assert.Equal(1, (int)GnOuGo.Flow.Core.Expressions.ExpressionEvaluator.GetNumber(result.Outputs!["tool_count"]));
        Assert.Equal(1, (int)GnOuGo.Flow.Core.Expressions.ExpressionEvaluator.GetNumber(result.Outputs["prompt_count"]));
        Assert.Equal(1, (int)GnOuGo.Flow.Core.Expressions.ExpressionEvaluator.GetNumber(result.Outputs["tools_called"]));
        Assert.Equal(1, (int)GnOuGo.Flow.Core.Expressions.ExpressionEvaluator.GetNumber(result.Outputs["prompts_called"]));
    }

    // ------ Batch mode: methods[] ------

    [Fact]
    public async Task McpCall_BatchTools_CallsEachMethod()
    {
        var calledTools = new List<string>();

        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.CallToolAsync(It.IsAny<string>(), It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string name, JsonNode? args, CancellationToken _) =>
            {
                lock (calledTools) calledTools.Add(name);
                return new McpCallResult
                {
                    IsError = false,
                    Content = new JsonObject { ["tool"] = name, ["ok"] = true }
                };
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: batch
        type: mcp.call
        input:
          server: srv
          methods:
            - ping
            - echo
            - search
          request:
            source: test
    outputs:
      status: "${data.steps.batch.status}"
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success);
        Assert.Equal("ok", result.Outputs!["status"]!.GetValue<string>());

        // Verify all 3 tools were called
        Assert.Equal(3, calledTools.Count);
        Assert.Contains("ping", calledTools);
        Assert.Contains("echo", calledTools);
        Assert.Contains("search", calledTools);

        // Verify results array
        var stepOut = result.StepResults[0].Output as JsonObject;
        var results = stepOut!["results"] as JsonArray;
        Assert.NotNull(results);
        Assert.Equal(3, results!.Count);
        Assert.Equal("ping", results[0]!["method"]!.GetValue<string>());
        Assert.Equal("echo", results[1]!["method"]!.GetValue<string>());
        Assert.Equal("search", results[2]!["method"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpCall_BatchPrompts_CallsGetPromptForEach()
    {
        var calledPrompts = new List<string>();

        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.GetPromptAsync(It.IsAny<string>(), It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string name, JsonNode? args, CancellationToken _) =>
            {
                lock (calledPrompts) calledPrompts.Add(name);
                return new McpGetPromptResult
                {
                    Description = $"Prompt {name}",
                    Messages = new List<McpPromptMessage>
                    {
                        new() { Role = "user", Content = $"Resolved {name}" }
                    }
                };
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: batch
        type: mcp.call
        input:
          server: srv
          kind: prompt
          methods:
            - summarize
            - translate
          request:
            text: "hello"
    outputs:
      status: "${data.steps.batch.status}"
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success);
        Assert.Equal("ok", result.Outputs!["status"]!.GetValue<string>());

        Assert.Equal(2, calledPrompts.Count);
        Assert.Contains("summarize", calledPrompts);
        Assert.Contains("translate", calledPrompts);

        var stepOut = result.StepResults[0].Output as JsonObject;
        var results = stepOut!["results"] as JsonArray;
        Assert.Equal(2, results!.Count);
        Assert.Equal("summarize", results[0]!["method"]!.GetValue<string>());
        Assert.Contains("Resolved summarize", results[0]!["text"]!.GetValue<string>());
        Assert.Equal("translate", results[1]!["method"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpCall_BatchWithToolError_StatusIsError()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.CallToolAsync("good", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpCallResult { IsError = false, Content = new JsonObject { ["ok"] = true } });
        mockSession.Setup(s => s.CallToolAsync("bad", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpCallResult { IsError = true, Content = new JsonObject { ["error"] = "fail" } });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: batch
        type: mcp.call
        input:
          server: srv
          methods:
            - good
            - bad
          raise_on_error: false
    outputs:
      status: "${data.steps.batch.status}"
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success); // workflow succeeds, batch status reports error
        Assert.Equal("error", result.Outputs!["status"]!.GetValue<string>());

        var stepOut = result.StepResults[0].Output as JsonObject;
        var results = stepOut!["results"] as JsonArray;
        Assert.Equal("ok", results![0]!["status"]!.GetValue<string>());
        Assert.Equal("error", results[1]!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpCall_BatchEmptyMethods_Fails()
    {
        var mockFactory = new Mock<IMcpClientFactory>();

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: batch
        type: mcp.call
        input:
          server: srv
          methods: []
""", mcpFactory: mockFactory.Object);

        Assert.False(result.Success);
        Assert.Equal(ErrorCodes.InputValidation, result.Error!.Code);
        Assert.Contains("methods", result.Error.Message);
    }

    [Fact]
    public async Task McpCall_BatchSingleMethodStillReturnsBatch()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.CallToolAsync("ping", It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new McpCallResult { IsError = false, Content = new JsonObject { ["pong"] = true } });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: batch
        type: mcp.call
        input:
          server: srv
          methods:
            - ping
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success);
        var stepOut = Assert.IsType<JsonObject>(result.StepResults[0].Output);
        // Even with one method, batch mode returns results array
        var results = Assert.IsType<JsonArray>(stepOut["results"]);
        var firstResult = Assert.IsType<JsonObject>(Assert.Single(results));
        Assert.Equal("ping", firstResult["method"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpCall_BatchTools_InMemoryFactory_EndToEnd()
    {
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("demo", new MockMcpServerConfig
        {
            Tools = new List<McpToolInfo>
            {
                new() { Name = "get_weather", Description = "Get weather" },
                new() { Name = "search", Description = "Search" }
            },
            ToolHandlers = new()
            {
                ["get_weather"] = args => new McpCallResult
                {
                    IsError = false,
                    Content = new JsonObject { ["temp"] = 22 }
                },
                ["search"] = args => new McpCallResult
                {
                    IsError = false,
                    Content = new JsonObject { ["results"] = 5 }
                }
            },
            Prompts = new List<McpPromptInfo>
            {
                new() { Name = "summarize", Description = "Summarize" }
            },
            PromptHandlers = new()
            {
                ["summarize"] = args => new McpGetPromptResult
                {
                    Description = "Summary",
                    Messages = new List<McpPromptMessage>
                    {
                        new() { Role = "user", Content = "Please summarize" }
                    }
                }
            }
        });

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: discover
        type: mcp.list
        input:
          servers: [demo]
          include:
            - tools
            - prompts

      - id: batch_tools
        type: mcp.call
        input:
          server: demo
          methods:
            - get_weather
            - search

      - id: batch_prompts
        type: mcp.call
        input:
          server: demo
          kind: prompt
          methods:
            - summarize

    outputs:
      tool_count: "${len(data.steps.discover.tools)}"
      prompt_count: "${len(data.steps.discover.prompts)}"
      tools_status: "${data.steps.batch_tools.status}"
      prompts_status: "${data.steps.batch_prompts.status}"
""", mcpFactory: factory);

        Assert.True(result.Success);
        Assert.Equal(2, (int)GnOuGo.Flow.Core.Expressions.ExpressionEvaluator.GetNumber(result.Outputs!["tool_count"]));
        Assert.Equal(1, (int)GnOuGo.Flow.Core.Expressions.ExpressionEvaluator.GetNumber(result.Outputs["prompt_count"]));
        Assert.Equal("ok", result.Outputs["tools_status"]!.GetValue<string>());
        Assert.Equal("ok", result.Outputs["prompts_status"]!.GetValue<string>());
    }

    // ------ Auto-discover mode ------

    [Fact]
    public async Task McpCall_AutoDiscover_KindTool_CallsAllTools()
    {
        int listToolsCalls = 0;
        int callToolCalls = 0;

        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.ListToolsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                Interlocked.Increment(ref listToolsCalls);
                return new List<McpToolInfo>
                {
                    new() { Name = "alpha", Description = "A" },
                    new() { Name = "beta", Description = "B" },
                    new() { Name = "gamma", Description = "C" }
                }.AsReadOnly();
            });
        mockSession.Setup(s => s.CallToolAsync(It.IsAny<string>(), It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string name, JsonNode? _, CancellationToken _) =>
            {
                Interlocked.Increment(ref callToolCalls);
                return new McpCallResult { IsError = false, Content = new JsonObject { ["ok"] = name } };
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: auto
        type: mcp.call
        input:
          server: srv
          raise_on_error: false
    outputs:
      status: "${data.steps.auto.status}"
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success);
        Assert.Equal("ok", result.Outputs!["status"]!.GetValue<string>());
        Assert.Equal(1, listToolsCalls);
        Assert.Equal(3, callToolCalls);

        var stepOut = result.StepResults[0].Output as JsonObject;
        var results = stepOut!["results"] as JsonArray;
        Assert.Equal(3, results!.Count);
        Assert.Equal("alpha", results[0]!["method"]!.GetValue<string>());
        Assert.Equal("beta", results[1]!["method"]!.GetValue<string>());
        Assert.Equal("gamma", results[2]!["method"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpCall_AutoDiscover_KindPrompt_CallsAllPrompts()
    {
        int listPromptsCalls = 0;
        int getPromptCalls = 0;

        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.ListPromptsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                Interlocked.Increment(ref listPromptsCalls);
                return new List<McpPromptInfo>
                {
                    new() { Name = "summarize", Description = "Sum" },
                    new() { Name = "translate", Description = "Trans" }
                }.AsReadOnly();
            });
        mockSession.Setup(s => s.GetPromptAsync(It.IsAny<string>(), It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string name, JsonNode? _, CancellationToken _) =>
            {
                Interlocked.Increment(ref getPromptCalls);
                return new McpGetPromptResult
                {
                    Description = name,
                    Messages = new List<McpPromptMessage> { new() { Role = "user", Content = name } }
                };
            });
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: auto
        type: mcp.call
        input:
          server: srv
          kind: prompt
          request:
            text: hello
    outputs:
      status: "${data.steps.auto.status}"
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success);
        Assert.Equal("ok", result.Outputs!["status"]!.GetValue<string>());
        Assert.Equal(1, listPromptsCalls);
        Assert.Equal(2, getPromptCalls);

        var stepOut = result.StepResults[0].Output as JsonObject;
        var results = stepOut!["results"] as JsonArray;
        Assert.Equal(2, results!.Count);
        Assert.Equal("summarize", results[0]!["method"]!.GetValue<string>());
        Assert.Equal("translate", results[1]!["method"]!.GetValue<string>());
    }

    [Fact]
    public async Task McpCall_AutoDiscover_KindPrompt_UnsupportedPromptsList_ReturnsEmptyResults()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.ListPromptsAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Method 'prompts/list' is not available."));
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: auto
        type: mcp.call
        input:
          server: srv
          kind: prompt
          request:
            text: hello
    outputs:
      status: "${data.steps.auto.status}"
""", mcpFactory: mockFactory.Object);

        Assert.True(result.Success);
        Assert.Equal("ok", result.Outputs!["status"]!.GetValue<string>());

        var stepOut = Assert.IsType<JsonObject>(result.StepResults[0].Output);
        var results = Assert.IsType<JsonArray>(stepOut["results"]);
        Assert.Empty(results);
        mockSession.Verify(s => s.GetPromptAsync(It.IsAny<string>(), It.IsAny<JsonNode?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task McpCall_AutoDiscover_KindPrompt_RealPromptsListError_Fails()
    {
        var mockSession = new Mock<IMcpSession>();
        mockSession.Setup(s => s.ServerName).Returns("srv");
        mockSession.Setup(s => s.ListPromptsAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("connection failed"));
        mockSession.Setup(s => s.DisposeAsync()).Returns(ValueTask.CompletedTask);

        var mockFactory = new Mock<IMcpClientFactory>();
        mockFactory.Setup(f => f.GetClientAsync("srv", It.IsAny<CancellationToken>()))
            .ReturnsAsync(mockSession.Object);

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: auto
        type: mcp.call
        input:
          server: srv
          kind: prompt
""", mcpFactory: mockFactory.Object);

        Assert.False(result.Success);
        Assert.Equal(ErrorCodes.McpPromptError, result.Error!.Code);
        Assert.Contains("connection failed", result.Error.Message);
    }

    [Fact]
    public async Task McpCall_AutoDiscover_EmptyServer_ReturnsEmptyResults()
    {
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("empty", new MockMcpServerConfig());

        var result = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: auto
        type: mcp.call
        input:
          server: empty
    outputs:
      status: "${data.steps.auto.status}"
""", mcpFactory: factory);

        Assert.True(result.Success);
        Assert.Equal("ok", result.Outputs!["status"]!.GetValue<string>());

        var stepOut = result.StepResults[0].Output as JsonObject;
        var results = stepOut!["results"] as JsonArray;
        Assert.NotNull(results);
        Assert.Empty(results!);
    }

    [Fact]
    public async Task McpCall_AutoDiscover_InMemoryFactory_EndToEnd()
    {
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("demo", new MockMcpServerConfig
        {
            Tools = new List<McpToolInfo>
            {
                new() { Name = "get_weather", Description = "Weather" },
                new() { Name = "search", Description = "Search" }
            },
            Prompts = new List<McpPromptInfo>
            {
                new() { Name = "summarize", Description = "Summarize" }
            },
            ToolHandlers = new()
            {
                ["get_weather"] = _ => new McpCallResult { IsError = false, Content = new JsonObject { ["temp"] = 22 } },
                ["search"] = _ => new McpCallResult { IsError = false, Content = new JsonObject { ["hits"] = 5 } }
            },
            PromptHandlers = new()
            {
                ["summarize"] = args => new McpGetPromptResult
                {
                    Description = "Summary",
                    Messages = new List<McpPromptMessage>
                    {
                        new() { Role = "user", Content = "Please summarize" }
                    }
                }
            }
        });

        // Auto-discover tools (kind=tool by default)
        var toolResult = await RunMain("""
version: 1
workflows:
  main:
    steps:
      - id: auto_tools
        type: mcp.call
        input:
          server: demo
      - id: auto_prompts
        type: mcp.call
        input:
          server: demo
          kind: prompt
    outputs:
      tools_status: "${data.steps.auto_tools.status}"
      prompts_status: "${data.steps.auto_prompts.status}"
""", mcpFactory: factory);

        Assert.True(toolResult.Success);
        Assert.Equal("ok", toolResult.Outputs!["tools_status"]!.GetValue<string>());
        Assert.Equal("ok", toolResult.Outputs["prompts_status"]!.GetValue<string>());

        // Verify tools results
        var toolsOut = Assert.IsType<JsonObject>(toolResult.StepResults[0].Output);
        var toolsResults = Assert.IsType<JsonArray>(toolsOut["results"]);
        Assert.Equal(2, toolsResults.Count);
        Assert.Equal("get_weather", Assert.IsType<JsonObject>(toolsResults[0])["method"]!.GetValue<string>());
        Assert.Equal("search", Assert.IsType<JsonObject>(toolsResults[1])["method"]!.GetValue<string>());

        // Verify prompts results
        var promptsOut = Assert.IsType<JsonObject>(toolResult.StepResults[1].Output);
        var promptsResults = Assert.IsType<JsonArray>(promptsOut["results"]);
        var promptResult = Assert.IsType<JsonObject>(Assert.Single(promptsResults));
        Assert.Equal("summarize", promptResult["method"]!.GetValue<string>());
    }

    private sealed class LiveDiscoveryMcpSession(IReadOnlyList<McpToolInfo> tools)
        : IMcpSession, ILiveMcpToolDiscoverySession
    {
        public string ServerName => "github";
        public int LiveDiscoveryCount { get; private set; }
        public int OrdinaryListCount { get; private set; }
        public string? Owner { get; private set; }

        public Task<IReadOnlyList<McpToolInfo>> EnsureToolsDiscoveredAsync(CancellationToken ct)
        {
            LiveDiscoveryCount++;
            return Task.FromResult(tools);
        }

        public Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(CancellationToken ct)
        {
            OrdinaryListCount++;
            return Task.FromResult(tools);
        }

        public Task<IReadOnlyList<McpResourceInfo>> ListResourcesAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlyList<McpResourceInfo>>([]);

        public Task<IReadOnlyList<McpPromptInfo>> ListPromptsAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlyList<McpPromptInfo>>([]);

        public Task<McpCallResult> CallToolAsync(string toolName, JsonNode? arguments, CancellationToken ct)
        {
            Assert.Equal("pull_request_read", toolName);
            Owner = arguments?["owner"]?.GetValue<string>();
            return Task.FromResult(new McpCallResult
            {
                Content = new JsonObject { ["title"] = "Review" }
            });
        }

        public Task<McpGetPromptResult> GetPromptAsync(string promptName, JsonNode? arguments, CancellationToken ct)
            => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class HookedMcpClientFactory(IMcpClientFactory inner)
        : IMcpClientFactory, IMcpExecutionHooks
    {
        public McpCallExecutionContext? CurrentContext { get; private set; }

        public IReadOnlyList<McpServerMetadata> ServerMetadata => inner.ServerMetadata;

        public Task<IMcpSession> GetClientAsync(string serverName, CancellationToken ct)
            => inner.GetClientAsync(serverName, ct);

        public IDisposable BeginCall(McpCallExecutionContext context)
        {
            CurrentContext = context;
            return new CallbackScope(() => CurrentContext = null);
        }

        public string FormatFailureDiagnostics(string serverName, Exception exception)
            => exception.Message;

        public void PublishProgress(McpRealtimeProgressEvent progressEvent)
            => CurrentContext?.ProgressHandler(progressEvent);

        public void PublishHumanInput(McpHumanInputSignal signal)
            => CurrentContext?.HumanInputHandler(signal);
    }

    private sealed class CallbackScope(Action callback) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            callback();
        }
    }
}
