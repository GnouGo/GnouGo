using Microsoft.Extensions.DependencyInjection;
using System.Net.Http.Json;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using GnOuGo.Agent.Server.Hosting;
using GnOuGo.Agent.Server.Planning;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Files.Server.Services;
using GnOuGo.Flow.Persistence;
using GnOuGo.Agent.Server.SmartFlow;
using GnOuGo.KeyVault.Core.Data;
using GnOuGo.KeyVault.Core.Services;
using GnOuGo.AI.Core;
using OtlpTenantCollector.Services;
using OtlpTenantCollector.Hosting;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using GnOuGo.Agent.Shared;
using GnOuGo.Agent.Mcp;
using GnOuGo.Workspace;

namespace GnOuGo.Agent.Server.Tests;

public sealed class GnOuGoAgentWebHostTests
{
    [Fact]
    public async Task RunScopedHostLeavesOtherCampaignOwnersOutOfItsIndex()
    {
        var ct = TestContext.Current.CancellationToken;
        var args = TelemetryTestHostArgs.Create("--OtlpCollector:Enabled=false",
            "--OpenTelemetry:TenantId=benchmark", "--TypedWorkflowPlanning:BackgroundProcessingEnabled=false");
        var root = GetServerContentRoot();
        const string url = "http://127.0.0.1:0";
        string runIndex;
        await using (var owner = GnOuGoAgentWebHost.Build(args, url, root, false))
        {
            var workers = owner.Services.GetServices<IHostedService>().ToArray();
            Assert.Contains(workers, w => w is OwnerRetentionWorker);
            Assert.Contains(workers, w => w is FilePurgeWorker);
            var factory = owner.Services.GetRequiredService<IDbContextFactory<PlanningDbContext>>();
            await using var db = await factory.CreateDbContextAsync(ct);
            await db.Database.EnsureCreatedAsync(ct);
            runIndex = Path.Combine(Path.GetDirectoryName(db.Database.GetDbConnection().DataSource)!, "run-index.db");
            var plan = new PlanningSession { Request = new() { TenantId = "benchmark", SessionId = "other-run" },
                Status = PlanningStatus.Clarification, PendingQuestions = [new("q", "Continue?", [], null)] };
            Assert.True(await owner.Services.GetRequiredService<IPlanningSessionStore>().TrySaveAsync(plan, null, ct));
        }

        await using var run = GnOuGoAgentWebHost.BuildForRunIndex([.. args, "--TypedWorkflowPlanning:DatabasePath=" + runIndex],
            url, root, _ => { });
        var hosted = run.Services.GetServices<IHostedService>().ToArray();
        Assert.DoesNotContain(hosted, w => w is OwnerRetentionWorker or FilePurgeWorker);
        var planner = run.Services.GetRequiredService<PlanningSessionService>();
        await planner.StartAsync(ct);
        try
        {
            var factory = run.Services.GetRequiredService<IDbContextFactory<PlanningDbContext>>();
            await using var db = await factory.CreateDbContextAsync(ct);
            Assert.False(await db.Sessions.AnyAsync(ct));
            Assert.NotNull(await run.Services.GetRequiredService<IPlanningSessionStore>().LoadAsync("benchmark", "other-run", ct));
        }
        finally { await planner.StopAsync(ct); }
    }

    [Theory]
    [InlineData("AgentRunners", "AgentTools", "business")]
    [InlineData("CopilotRunners", "CopilotTools", "GnOuGo.GithubCopilot.Mcp")]
    public async Task OneRunnerKeepsItsConfiguredToolsFromBothServers(string profiles, string scopes, string profile)
    {
        var args = TelemetryTestHostArgs.Create().Concat(new[] {
            $"--Flow:{profiles}:collect={profile}",
            $"--Flow:{scopes}:collect:catalog:0=observe",
            $"--Flow:{scopes}:collect:documents:0=read"
        }).ToArray();
        await using var app = TelemetryTestHostArgs.Build(args, urls: "http://127.0.0.1:0",
            contentRoot: GetServerContentRoot(), enableHttpsRedirection: false);
        var factory = app.Services.GetRequiredService<SecureWorkflowRuntimeFactory>();
        await using var runtime = await factory.CreateAsync(TestContext.Current.CancellationToken);
        var engine = runtime.ConfigureAgentRunners(new GnOuGo.Flow.Core.Runtime.WorkflowEngine { McpClientFactory = runtime.McpClientFactory });
        Assert.IsType<GnOuGo.Flow.Core.Runtime.BusinessAgentTaskRunner>(engine.AgentTaskRunners["collect"]);
        Assert.Equal([new("catalog", "observe"), new("documents", "read")], runtime.CopilotTools!["collect"]);
    }

    [Fact]
    public async Task Build_DisposingBeforeStartReleasesCollectorSockets()
    {
        var app = TelemetryTestHostArgs.Build(
            TelemetryTestHostArgs.Create(),
            urls: "http://127.0.0.1:0",
            contentRoot: GetServerContentRoot(),
            enableHttpsRedirection: false);
        var settings = app.Services.GetRequiredService<IOptions<OtlpCollectorEndpointSettings>>().Value;
        await app.DisposeAsync();

        foreach (var port in new[] { settings.GrpcPort, settings.HttpPort })
        {
            using var released = Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets.SocketTransportOptions
                .CreateDefaultBoundListenSocket(new IPEndPoint(IPAddress.Loopback, port));
        }
    }

    [Fact]
    public async Task Build_KeepsCollectorPortsBoundUntilKestrelTakesOwnership()
    {
        await using var app = TelemetryTestHostArgs.Build(
            TelemetryTestHostArgs.Create(),
            urls: "http://127.0.0.1:0",
            contentRoot: GetServerContentRoot(),
            enableHttpsRedirection: false);
        var settings = app.Services.GetRequiredService<IOptions<OtlpCollectorEndpointSettings>>().Value;
        Assert.NotEqual(settings.GrpcPort, settings.HttpPort);
        foreach (var port in new[] { settings.GrpcPort, settings.HttpPort })
        {
            Assert.Throws<System.Net.Sockets.SocketException>(() =>
            {
                using var competing = Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets.SocketTransportOptions
                    .CreateDefaultBoundListenSocket(new IPEndPoint(IPAddress.Loopback, port));
            });
        }

        await app.StartAsync(TestContext.Current.CancellationToken);
        var endpoints = GnOuGoAgentWebHost.ResolvePublishedEndpoints(app);
        Assert.Equal(settings.GrpcPort, new Uri(endpoints.TelemetryGrpcBaseAddress!).Port);
        Assert.Equal(settings.HttpPort, new Uri(endpoints.TelemetryHttpBaseAddress!).Port);
        await app.StopAsync(TestContext.Current.CancellationToken);
    }

    private static string GetServerContentRoot()
    {
        var contentRoot = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src",
            "GnOuGo.Agent.Server"));

        Assert.True(Directory.Exists(contentRoot), $"Content root not found: {contentRoot}");
        return contentRoot;
    }

    [Fact]
    public void Build_WhenDesktopHosted_RegistersEmbeddedCollectorServices()
    {
        var contentRoot = GetServerContentRoot();
        var args = TelemetryTestHostArgs.Create();

        using var app = TelemetryTestHostArgs.Build(
            args,
            urls: "http://127.0.0.1:0",
            contentRoot: contentRoot,
            enableHttpsRedirection: false);

        var queue = app.Services.GetRequiredService<TelemetryIngestQueue>();
        Assert.NotNull(queue);

        var loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
        var logger = loggerFactory.CreateLogger("GnOuGo.Agent.Server.Tests.Boot");
        logger.LogInformation("Collector-backed logging should resolve successfully during desktop host boot.");
    }

    [Fact]
    public async Task RuntimeFactory_ExposesOnlyConfiguredServersWithoutPublicationAdapter()
    {
        var options = new LLMOptions
        {
            McpServers = new(StringComparer.OrdinalIgnoreCase)
            {
                ["github"] = new() { Type = "http", Url = "http://127.0.0.1:65530/mcp" }
            }
        };
        await using var app = TelemetryTestHostArgs.Build(
            TelemetryTestHostArgs.Create(),
            urls: "http://127.0.0.1:0",
            contentRoot: GetServerContentRoot(),
            enableHttpsRedirection: false,
            configureServices: services => services.AddSingleton<IKeyVaultRuntimeConfigStore>(
                new FakeKeyVaultRuntimeConfigStore().WithEffectiveOptions(options)));

        await using var runtime = await app.Services.GetRequiredService<SecureWorkflowRuntimeFactory>()
            .CreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["github"], runtime.McpClientFactory.ServerMetadata.Select(server => server.Name));
        Assert.DoesNotContain(typeof(SecureWorkflowRuntimeFactory).Assembly.GetReferencedAssemblies(),
            assembly => assembly.Name == "GnOuGo.GithubCopilot.Core");
    }

    [Fact]
    public async Task RuntimeFactory_UsesMcpServerSavedAfterFactoryResolution()
    {
        var contentRoot = GetServerContentRoot();
        await using var app = TelemetryTestHostArgs.Build(
            TelemetryTestHostArgs.Create(),
            urls: "http://127.0.0.1:0",
            contentRoot: contentRoot,
            enableHttpsRedirection: false);

        await app.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            var runtimeFactory = app.Services.GetRequiredService<SecureWorkflowRuntimeFactory>();
            Assert.True(runtimeFactory.UsesLiveMcpConfiguration);

            var keyVault = app.Services.GetRequiredService<IKeyVaultRuntimeConfigStore>();
            await keyVault.SaveSecretValueAsync(
                "LLM--McpServers--MailRuntime",
                """
                {
                  "name": "MailRuntime",
                  "transport": "http",
                  "description": "Sends email messages to recipients.",
                  "url": "http://127.0.0.1:65530/mcp",
                  "authType": "none"
                }
                """,
                TestContext.Current.CancellationToken);

            await using var runtime = await runtimeFactory.CreateAsync(TestContext.Current.CancellationToken);

            Assert.Contains(
                runtime.McpClientFactory.ServerMetadata,
                server => string.Equals(server.Name, "MailRuntime", StringComparison.Ordinal));
        }
        finally
        {
            await app.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public void Build_WhenServerRunsOutsideDevelopment_LoadsBundledStdIoMcpServersFromBaseConfig()
    {
        var contentRoot = GetServerContentRoot();
        var tempContentRoot = Path.Combine(
            Path.GetTempPath(),
            "gnougo-agent-server-config-tests",
            Guid.NewGuid().ToString("N"));
        var bundledBrowserToolPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "tools",
            "GnOuGo.Browser.Mcp",
            "GnOuGo.Browser.Mcp"));
        var bundledCmdToolPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "tools",
            "GnOuGo.Cmd.Mcp",
            "GnOuGo.Cmd.Mcp"));
        var bundledDocumentToolPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "tools",
            "GnOuGo.Document.Mcp",
            "GnOuGo.Document.Mcp"));
        var bundledCodeToolPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "tools",
            "GnOuGo.GithubCopilot.Mcp",
            "GnOuGo.GithubCopilot.Mcp"));
        var bundledGitToolPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "tools",
            "GnOuGo.Git.Mcp",
            "GnOuGo.Git.Mcp"));

        Directory.CreateDirectory(tempContentRoot);
        File.Copy(
            Path.Combine(contentRoot, "appsettings.json"),
            Path.Combine(tempContentRoot, "appsettings.json"));
        EnsureBundledToolExists(bundledBrowserToolPath);
        EnsureBundledToolExists(bundledCmdToolPath);
        EnsureBundledToolExists(bundledDocumentToolPath);
        EnsureBundledToolExists(bundledCodeToolPath);
        EnsureBundledToolExists(bundledGitToolPath);
        EnsureBundledToolExists(bundledGitToolPath);

        try
        {
            var args = TelemetryTestHostArgs.Create();

            using var app = TelemetryTestHostArgs.Build(
                args,
                urls: "http://127.0.0.1:0",
                contentRoot: tempContentRoot,
                enableHttpsRedirection: false);

            var llmOptions = app.Services.GetRequiredService<IOptions<LLMOptions>>().Value;
            AssertBundledToolServer(llmOptions, "GnOuGo.Browser.Mcp", bundledBrowserToolPath);
            AssertBundledToolServer(llmOptions, "GnOuGo.Cmd.Mcp", bundledCmdToolPath);
            AssertBundledToolServer(llmOptions, "GnOuGo.Document.Mcp", bundledDocumentToolPath);
            AssertBundledToolServer(llmOptions, "GnOuGo.GithubCopilot.Mcp", bundledCodeToolPath);
            AssertBundledToolServer(llmOptions, "GnOuGo.Git.Mcp", bundledGitToolPath);
            AssertBundledToolServer(llmOptions, "GnOuGo.Git.Mcp", bundledGitToolPath);
        }
        finally
        {
            if (Directory.Exists(tempContentRoot))
                Directory.Delete(tempContentRoot, recursive: true);
        }
    }

    [Fact]
    public void Build_WhenDesktopHosted_LoadsBundledDesktopStdIoMcpServersFromDesktopConfig()
    {
        var contentRoot = GetServerContentRoot();
        var tempContentRoot = Path.Combine(
            Path.GetTempPath(),
            "gnougo-agent-server-desktop-config-tests",
            Guid.NewGuid().ToString("N"));
        var bundledBrowserToolPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "tools",
            "GnOuGo.Browser.Mcp",
            "GnOuGo.Browser.Mcp"));
        var bundledCmdToolPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "tools",
            "GnOuGo.Cmd.Mcp",
            "GnOuGo.Cmd.Mcp"));
        var bundledDocumentToolPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "tools",
            "GnOuGo.Document.Mcp",
            "GnOuGo.Document.Mcp"));
        var bundledCodeToolPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "tools",
            "GnOuGo.GithubCopilot.Mcp",
            "GnOuGo.GithubCopilot.Mcp"));

        Directory.CreateDirectory(tempContentRoot);
        File.Copy(
            Path.Combine(contentRoot, "appsettings.json"),
            Path.Combine(tempContentRoot, "appsettings.json"));
        File.Copy(
            Path.Combine(contentRoot, "appsettings.Desktop.json"),
            Path.Combine(tempContentRoot, "appsettings.Desktop.json"));

        EnsureBundledToolExists(bundledBrowserToolPath);
        EnsureBundledToolExists(bundledCmdToolPath);
        EnsureBundledToolExists(bundledDocumentToolPath);
        EnsureBundledToolExists(bundledCodeToolPath);

        try
        {
            var args = TelemetryTestHostArgs.Create();

            using var app = TelemetryTestHostArgs.Build(
                args,
                urls: "http://127.0.0.1:0",
                contentRoot: tempContentRoot,
                enableHttpsRedirection: false);

            var llmOptions = app.Services.GetRequiredService<IOptions<LLMOptions>>().Value;
            AssertBundledToolServer(llmOptions, "GnOuGo.Browser.Mcp", bundledBrowserToolPath);
            AssertBundledToolServer(llmOptions, "GnOuGo.Cmd.Mcp", bundledCmdToolPath);
            AssertBundledToolServer(llmOptions, "GnOuGo.Document.Mcp", bundledDocumentToolPath);
            AssertBundledToolServer(llmOptions, "GnOuGo.GithubCopilot.Mcp", bundledCodeToolPath);
        }
        finally
        {
            if (Directory.Exists(tempContentRoot))
                Directory.Delete(tempContentRoot, recursive: true);
        }
    }

    [Fact]
    public void Build_WhenDesktopHostedInDevelopment_UsesBundledStdIoMcpServersWithDevelopmentTimeouts()
    {
        var contentRoot = GetServerContentRoot();
        if (!AgentServerTestEnvironment.HasDevelopmentSettings(contentRoot))
            return;

        var tempContentRoot = Path.Combine(
            Path.GetTempPath(),
            "gnougo-agent-server-desktop-dev-config-tests",
            Guid.NewGuid().ToString("N"));
        var previousAspNetCoreEnvironment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT");
        var previousDotnetEnvironment = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");

        Directory.CreateDirectory(tempContentRoot);
        File.Copy(
            Path.Combine(contentRoot, "appsettings.json"),
            Path.Combine(tempContentRoot, "appsettings.json"));
        File.Copy(
            Path.Combine(contentRoot, "appsettings.Development.json"),
            Path.Combine(tempContentRoot, "appsettings.Development.json"));
        File.Copy(
            Path.Combine(contentRoot, "appsettings.Desktop.json"),
            Path.Combine(tempContentRoot, "appsettings.Desktop.json"));

        try
        {
            Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", Environments.Development);
            Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", Environments.Development);

            var args = TelemetryTestHostArgs.Create();

            using var app = TelemetryTestHostArgs.Build(
                args,
                urls: "http://127.0.0.1:0",
                contentRoot: tempContentRoot,
                enableHttpsRedirection: false);

            var llmOptions = app.Services.GetRequiredService<IOptions<LLMOptions>>().Value;
            AssertDevelopmentBundledMcpServer(llmOptions, "GnOuGo.Browser.Mcp");
            AssertDevelopmentBundledMcpServer(llmOptions, "GnOuGo.Cmd.Mcp");
            AssertDevelopmentBundledMcpServer(llmOptions, "GnOuGo.Document.Mcp");
            AssertDevelopmentBundledMcpServer(llmOptions, "GnOuGo.GithubCopilot.Mcp");
            AssertDevelopmentBundledMcpServer(llmOptions, "GnOuGo.Git.Mcp");

            var runtimeOptions = app.Services.GetRequiredService<LLMRuntimeOptionsStore>().Current;
            Assert.True(runtimeOptions.McpServers.TryGetValue("GnOuGo.Git.Mcp", out var runtimeGitServer));
            Assert.NotNull(runtimeGitServer);
            Assert.Equal(120, runtimeGitServer.DiscoveryTimeoutSeconds);
            Assert.Equal(1200, runtimeGitServer.CallTimeoutSeconds);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", previousAspNetCoreEnvironment);
            Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", previousDotnetEnvironment);

            if (Directory.Exists(tempContentRoot))
                Directory.Delete(tempContentRoot, recursive: true);
        }
    }

    [Fact]
    public async Task StartAsync_ExposesApplicationVersionEndpoint()
    {
        var contentRoot = GetServerContentRoot();
        var args = TelemetryTestHostArgs.Create();

        await using var app = TelemetryTestHostArgs.Build(
            args,
            urls: "http://127.0.0.1:0",
            contentRoot: contentRoot,
            enableHttpsRedirection: false);

        await app.StartAsync(TestContext.Current.CancellationToken);

        try
        {
            var publishedEndpoints = GnOuGoAgentWebHost.ResolvePublishedEndpoints(app);
            var baseAddress = TestServerAddressResolver.NormalizeBaseAddress(
                publishedEndpoints.AppBaseAddress ?? throw new InvalidOperationException("The main app address should be published."));

            using var http = new HttpClient { BaseAddress = new Uri(baseAddress + "/", UriKind.Absolute) };
            var version = await http.GetFromJsonAsync("api/version", ChatJsonContext.Default.AppVersionDto, cancellationToken: TestContext.Current.CancellationToken);

            Assert.NotNull(version);
            Assert.False(string.IsNullOrWhiteSpace(version!.Version));
            Assert.False(string.IsNullOrWhiteSpace(version.ShortVersion));
            Assert.DoesNotContain("+", version.ShortVersion, StringComparison.Ordinal);
        }
        finally
        {
            await app.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task StartAsync_WhenDesktopHosted_ReturnsHomePageSuccessfully()
    {
        var contentRoot = GetServerContentRoot();
        var args = TelemetryTestHostArgs.Create();

        await using var app = TelemetryTestHostArgs.Build(
            args,
            urls: "http://127.0.0.1:0",
            contentRoot: contentRoot,
            enableHttpsRedirection: false);

        await app.StartAsync(TestContext.Current.CancellationToken);

        try
        {
            var publishedEndpoints = GnOuGoAgentWebHost.ResolvePublishedEndpoints(app);
            Assert.NotNull(publishedEndpoints.AppBaseAddress);
            Assert.NotNull(publishedEndpoints.TelemetryGrpcBaseAddress);
            Assert.NotNull(publishedEndpoints.TelemetryHttpBaseAddress);
            var address = new Uri(publishedEndpoints.AppBaseAddress ?? throw new InvalidOperationException("The main app address should be published."));

            using var http = new HttpClient();
            var response = await http.GetAsync(address, TestContext.Current.CancellationToken);

            Assert.True(response.IsSuccessStatusCode, $"GET / returned {(int)response.StatusCode} {response.StatusCode}.");

            var html = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("GnOuGo.Agent", html, StringComparison.Ordinal);
            Assert.Contains("Start a new chat", html, StringComparison.Ordinal);

            var telemetryHealth = await http.GetAsync($"{publishedEndpoints.TelemetryHttpBaseAddress}/health", TestContext.Current.CancellationToken);
            Assert.True(telemetryHealth.IsSuccessStatusCode, $"Telemetry health returned {(int)telemetryHealth.StatusCode} {telemetryHealth.StatusCode}.");

            var collectorApiOnMainPort = await http.GetAsync($"{publishedEndpoints.AppBaseAddress}/api/tenants/traces/recent", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, collectorApiOnMainPort.StatusCode);
        }
        finally
        {
            await app.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task ChatConversationsApi_ReturnsExistingMcpStoreConversationsWithoutLlm()
    {
        var contentRoot = GetServerContentRoot();
        var args = TelemetryTestHostArgs.Create();

        await using var app = TelemetryTestHostArgs.Build(
            args,
            urls: "http://127.0.0.1:0",
            contentRoot: contentRoot,
            enableHttpsRedirection: false);

        var historyStore = app.Services.GetRequiredService<InMemoryChatHistoryStore>();
        historyStore.AppendMessages("conv-existing",
        [
            new ChatMessage
            {
                Role = "user",
                Content = "Show me the existing chat",
                CreatedAt = DateTimeOffset.Parse("2026-02-01T10:00:00Z")
            },
            new ChatMessage
            {
                Role = "assistant",
                Content = "Here is the existing answer.",
                CreatedAt = DateTimeOffset.Parse("2026-02-01T10:01:00Z")
            }
        ]);

        await app.StartAsync(TestContext.Current.CancellationToken);

        try
        {
            var publishedEndpoints = GnOuGoAgentWebHost.ResolvePublishedEndpoints(app);
            var address = publishedEndpoints.AppBaseAddress ?? throw new InvalidOperationException("The main app address should be published.");

            using var http = new HttpClient();
            var summaries = await http.GetFromJsonAsync($"{address}/api/chat/conversations", ChatJsonContext.Default.ListChatConversationSummaryDto, cancellationToken: TestContext.Current.CancellationToken);

            var summary = Assert.Single(summaries ?? []);
            Assert.Equal("conv-existing", summary.ConversationId);
            Assert.Equal("Show me the existing chat", summary.Title);
            Assert.Equal(2, summary.MessageCount);

            var session = await http.GetFromJsonAsync($"{address}/api/chat/conversations/conv-existing", ChatJsonContext.Default.ChatSessionDto, cancellationToken: TestContext.Current.CancellationToken);

            Assert.NotNull(session);
            Assert.Equal("conv-existing", session!.ConversationId);
            Assert.Equal("Show me the existing chat", session.Title);
            Assert.Equal(2, session.Messages.Count);
            Assert.Equal("user", session.Messages[0].Role);
            Assert.Equal("Show me the existing chat", session.Messages[0].Content);
            Assert.Equal("assistant", session.Messages[1].Role);
            Assert.Equal("Here is the existing answer.", session.Messages[1].Content);
        }
        finally
        {
            await app.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task StartAsync_WhenDesktopHostedFromPublishLikeContentRoot_ServesBlazorFrameworkAndNegotiationEndpoint()
    {
        var sourceContentRoot = GetServerContentRoot();
        var tempContentRoot = Path.Combine(
            Path.GetTempPath(),
            "gnougo-agent-server-desktop-publishlike-tests",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(tempContentRoot);
        CopyPublishLikeDesktopContent(sourceContentRoot, tempContentRoot);

        var args = TelemetryTestHostArgs.Create();

        await using var app = TelemetryTestHostArgs.Build(
            args,
            urls: "http://127.0.0.1:0",
            contentRoot: tempContentRoot,
            enableHttpsRedirection: false);

        await app.StartAsync(TestContext.Current.CancellationToken);

        try
        {
            var publishedEndpoints = GnOuGoAgentWebHost.ResolvePublishedEndpoints(app);
            var baseAddress = TestServerAddressResolver.NormalizeBaseAddress(
                publishedEndpoints.AppBaseAddress ?? throw new InvalidOperationException("The main app address should be published."));

            using var http = new HttpClient { BaseAddress = new Uri(baseAddress + "/", UriKind.Absolute) };

            var scriptResponse = await http.GetAsync("_framework/blazor.web.js", TestContext.Current.CancellationToken);
            Assert.True(scriptResponse.IsSuccessStatusCode, $"GET /_framework/blazor.web.js returned {(int)scriptResponse.StatusCode} {scriptResponse.StatusCode}.");

            var scriptBody = await scriptResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("Blazor", scriptBody, StringComparison.OrdinalIgnoreCase);

            using var negotiateRequest = new HttpRequestMessage(HttpMethod.Post, "_blazor/negotiate?negotiateVersion=1")
            {
                Content = new StringContent("{}")
            };
            negotiateRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            negotiateRequest.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

            var negotiateResponse = await http.SendAsync(negotiateRequest, TestContext.Current.CancellationToken);
            Assert.True(negotiateResponse.IsSuccessStatusCode, $"POST /_blazor/negotiate returned {(int)negotiateResponse.StatusCode} {negotiateResponse.StatusCode}.");

            var negotiateBody = await negotiateResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("connectionId", negotiateBody, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await app.StopAsync(TestContext.Current.CancellationToken);

            if (Directory.Exists(tempContentRoot))
                Directory.Delete(tempContentRoot, recursive: true);
        }
    }

    [Fact]
    public async Task StartAsync_WhenOpenTelemetryUsesEmbeddedCollector_ExportsPlainLogsToCollectorStorage()
    {
        var contentRoot = GetServerContentRoot();
        var args = TelemetryTestHostArgs.Create(
            "--OpenTelemetry:Protocol=HttpProtobuf",
            $"--OpenTelemetry:ServiceName=GnOuGo.Agent.Server.Tests.{Guid.NewGuid():N}");

        await using var app = TelemetryTestHostArgs.Build(
            args,
            urls: "http://127.0.0.1:0",
            contentRoot: contentRoot,
            enableHttpsRedirection: false);

        await app.StartAsync(TestContext.Current.CancellationToken);

        try
        {
            var logger = app.Services
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger("GnOuGo.Agent.Server.Tests.EmbeddedCollector");

            var marker = $"embedded-collector-log-{Guid.NewGuid():N}";
            logger.LogInformation(marker);

            var exported = await WaitForAsync(async () =>
            {
                using var scope = app.Services.CreateScope();
                var store = scope.ServiceProvider.GetRequiredService<EfTelemetryStore>();
                var logs = await store.GetRecentLogsAsync(
                    tenantId: null,
                    limit: 200,
                    serviceName: null,
                    startUtc: null,
                    endUtc: null,
                    severityLevels: null,
                    traceIdFilter: null,
                    attributeContains: marker,
                    ct: TestContext.Current.CancellationToken);

                return logs.Any(log => log.Body?.Contains(marker, StringComparison.Ordinal) == true);
            }, timeout: TimeSpan.FromSeconds(20));

            Assert.True(exported, "The embedded OTLP collector did not persist the exported OpenTelemetry log entry.");

            await WaitForAsync(async () =>
            {
                using var scope = app.Services.CreateScope();
                var store = scope.ServiceProvider.GetRequiredService<EfTelemetryStore>();
                var logs = await store.GetRecentLogsAsync(
                    tenantId: null,
                    limit: 200,
                    serviceName: null,
                    startUtc: null,
                    endUtc: null,
                    severityLevels: null,
                    traceIdFilter: null,
                    attributeContains: null,
                    ct: TestContext.Current.CancellationToken);

                return !logs.Any(log => IsRecursiveInfrastructureLog(log));
            }, timeout: TimeSpan.FromSeconds(5));

            using (var scope = app.Services.CreateScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<EfTelemetryStore>();
                var logs = await store.GetRecentLogsAsync(
                    tenantId: null,
                    limit: 200,
                    serviceName: null,
                    startUtc: null,
                    endUtc: null,
                    severityLevels: null,
                    traceIdFilter: null,
                    attributeContains: null,
                    ct: TestContext.Current.CancellationToken);

                var blockedLogs = logs
                    .Where(IsRecursiveInfrastructureLog)
                    .Take(10)
                    .Select(log => $"scope={ExtractScopeName(log.ScopeJson)} | body={Truncate(log.Body, 180)}")
                    .ToList();

                Assert.True(
                    blockedLogs.Count == 0,
                    $"Recursive infrastructure logs were still persisted:{Environment.NewLine}{string.Join(Environment.NewLine, blockedLogs)}");
            }
        }
        finally
        {
            await app.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task StartAsync_LoadsRuntimeProvidersAndMcpServersFromKeyVaultStore()
    {
        var contentRoot = GetServerContentRoot();
        var agentDbPath = Path.Combine(Path.GetTempPath(), $"gnougo-agent-webhost-agent-{Guid.NewGuid():N}.db");
        var keyVaultDbPath = Path.Combine(Path.GetTempPath(), $"gnougo-agent-webhost-keyvault-{Guid.NewGuid():N}.db");

        await using (var seedDb = new KeyVaultDbContext(new DbContextOptionsBuilder<KeyVaultDbContext>()
                         .UseSqlite($"Data Source={keyVaultDbPath}")
                         .Options))
        {
            await seedDb.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        }

        var seedServices = new ServiceCollection();
        seedServices.AddLogging();
        seedServices.AddDbContext<KeyVaultDbContext>(options => options.UseSqlite($"Data Source={keyVaultDbPath}"));
        seedServices.AddScoped<KeyVaultService>();

        await using (var seedProvider = seedServices.BuildServiceProvider())
        await using (var scope = seedProvider.CreateAsyncScope())
        {
            var keyVault = scope.ServiceProvider.GetRequiredService<KeyVaultService>();
            await keyVault.EnsureDefaultKeyPairAsync(TestContext.Current.CancellationToken);
            await keyVault.SetSecretAsync(
                "LLM--Models--ollama",
                "{\"provider\":\"ollama\",\"url\":\"http://127.0.0.1:11434\",\"model\":\"llama3.2\",\"authType\":\"none\"}",
                null,
                "test",
                CancellationToken.None);
            await keyVault.SetSecretAsync(
                "LLM--McpServers--Github",
                "{\"name\":\"Github\",\"transport\":\"http\",\"description\":\"GitHub automation\",\"url\":\"https://api.githubcopilot.com/mcp/\",\"authType\":\"api_key\",\"apiKey\":\"gh-secret\"}",
                null,
                "test",
                CancellationToken.None);
        }

        var args = TelemetryTestHostArgs.Create(
            $"--Agent:DatabasePath={agentDbPath}",
            $"--KeyVault:DatabasePath={keyVaultDbPath}");

        await using var app = TelemetryTestHostArgs.Build(
            args,
            urls: "http://127.0.0.1:0",
            contentRoot: contentRoot,
            enableHttpsRedirection: false);

        try
        {
            await app.StartAsync(TestContext.Current.CancellationToken);
            var runtimeConfigStore = app.Services.GetRequiredService<IKeyVaultRuntimeConfigStore>();
            var effective = await runtimeConfigStore.BuildEffectiveOptionsAsync(new LLMOptions(), CancellationToken.None);

            Assert.True(effective.Models.TryGetValue("ollama", out var ollama));
            Assert.NotNull(ollama);
            Assert.Equal("http://127.0.0.1:11434", ollama.Url);
            Assert.True(effective.McpServers.TryGetValue("Github", out var github));
            Assert.NotNull(github);
            Assert.Equal("https://api.githubcopilot.com/mcp/", github.Url);
        }
        finally
        {
            await app.StopAsync(TestContext.Current.CancellationToken);

            TryDeleteFile(agentDbPath);
            TryDeleteFile(keyVaultDbPath);
        }
    }

    [Fact]
    public void ResolveDatabasePath_WhenUsingAgentDefaultTelemetryPath_UsesDefaultWorkingDirectoryGnOuGoDataDirectory()
    {
        var baseDirectory = Path.GetTempPath();
        var expected = Path.Combine(
            GnOuGoWorkspace.ResolveDefaultWorkingDirectorySafe(contentRootPath: baseDirectory),
            ".GnOuGo",
            "data",
            "gnougo-telemetry.db");

        var actual = OtlpCollectorHostingExtensions.ResolveDatabasePath(
            ".GnOuGo/data/gnougo-telemetry.db",
            baseDirectory);

        Assert.Equal(expected, actual);
    }

    private static bool IsRecursiveInfrastructureLog(OtlpTenantCollector.Models.LogRecordEntity log)
    {
        var scopeJson = log.ScopeJson ?? string.Empty;
        var body = log.Body ?? string.Empty;

        return scopeJson.Contains("OtlpTenantCollector", StringComparison.Ordinal)
            || scopeJson.Contains("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
            || scopeJson.Contains("Microsoft.AspNetCore.Hosting.Diagnostics", StringComparison.Ordinal)
            || scopeJson.Contains("Microsoft.AspNetCore.Routing.EndpointMiddleware", StringComparison.Ordinal)
            || scopeJson.Contains("Grpc.AspNetCore.Server", StringComparison.Ordinal)
            || body.Contains("INSERT INTO \"log_records\"", StringComparison.Ordinal)
            || body.Contains("/opentelemetry.proto.collector.logs.v1.LogsService/Export", StringComparison.Ordinal);
    }

    private static string ExtractScopeName(string? scopeJson)
    {
        if (string.IsNullOrWhiteSpace(scopeJson))
            return "<none>";

        var marker = "\"name\":\"";
        var start = scopeJson.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
            return scopeJson;

        start += marker.Length;
        var end = scopeJson.IndexOf('"', start);
        return end < 0 ? scopeJson[start..] : scopeJson[start..end];
    }

    private static string Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "<empty>";

        return value.Length <= maxLength ? value : value[..maxLength] + "…";
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // Best-effort cleanup for a temporary SQLite file.
        }
    }

    private static void EnsureBundledToolExists(string bundledToolPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(bundledToolPath)!);
        if (!File.Exists(bundledToolPath))
            File.WriteAllText(bundledToolPath, string.Empty);
    }

    private static void CopyPublishLikeDesktopContent(string sourceContentRoot, string destinationContentRoot)
    {
        File.Copy(
            Path.Combine(sourceContentRoot, "appsettings.json"),
            Path.Combine(destinationContentRoot, "appsettings.json"));
        File.Copy(
            Path.Combine(sourceContentRoot, "appsettings.Desktop.json"),
            Path.Combine(destinationContentRoot, "appsettings.Desktop.json"));

        var sourceWwwRoot = Path.Combine(sourceContentRoot, "wwwroot");
        var destinationWwwRoot = Path.Combine(destinationContentRoot, "wwwroot");
        CopyDirectory(sourceWwwRoot, destinationWwwRoot);

        var destinationFrameworkRoot = Path.Combine(destinationWwwRoot, "_framework");
        Directory.CreateDirectory(destinationFrameworkRoot);

        File.Copy(
            ResolveBlazorFrameworkAsset("blazor.web.js"),
            Path.Combine(destinationFrameworkRoot, "blazor.web.js"),
            overwrite: true);
        File.Copy(
            ResolveBlazorFrameworkAsset("blazor.server.js"),
            Path.Combine(destinationFrameworkRoot, "blazor.server.js"),
            overwrite: true);
    }

    private static string ResolveBlazorFrameworkAsset(string fileName)
    {
        var nugetPackageRoot = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        if (string.IsNullOrWhiteSpace(nugetPackageRoot))
        {
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            nugetPackageRoot = Path.Combine(userProfile, ".nuget", "packages");
        }

        var packageRoot = Path.Combine(nugetPackageRoot, "microsoft.aspnetcore.app.internal.assets");
        Assert.True(Directory.Exists(packageRoot), $"Blazor framework package root not found: {packageRoot}");

        var candidate = Directory.GetFiles(packageRoot, fileName, SearchOption.AllDirectories)
            .FirstOrDefault(path => path.Contains($"{Path.DirectorySeparatorChar}_framework{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase));

        Assert.False(string.IsNullOrWhiteSpace(candidate), $"Unable to locate {fileName} under {packageRoot}.");
        return candidate!;
    }

    private static void CopyDirectory(string sourceDirectory, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);

        foreach (var directory in Directory.GetDirectories(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(sourceDirectory, directory);
            Directory.CreateDirectory(Path.Combine(destinationDirectory, relativePath));
        }

        foreach (var file in Directory.GetFiles(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(sourceDirectory, file);
            var destinationFile = Path.Combine(destinationDirectory, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(destinationFile)!);
            File.Copy(file, destinationFile, overwrite: true);
        }
    }

    private static void AssertBundledToolServer(LLMOptions llmOptions, string serverName, string expectedCommand)
    {
        Assert.True(llmOptions.McpServers.TryGetValue(serverName, out var server));
        Assert.NotNull(server);
        Assert.Equal("stdio", server.Type);
        Assert.Equal(expectedCommand, server.Command);
        Assert.True(server.Args is null or { Count: 0 });
    }

    private static void AssertDevelopmentBundledMcpServer(LLMOptions llmOptions, string serverName)
    {
        Assert.True(llmOptions.McpServers.TryGetValue(serverName, out var server));
        Assert.NotNull(server);
        Assert.Equal("stdio", server.Type);
        Assert.NotNull(server.Command);
        Assert.EndsWith(
            Path.Combine("tools", serverName, serverName),
            server.Command.Replace('/', Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
        Assert.True(server.Args is null or { Count: 0 });
        Assert.NotEqual("dotnet", Path.GetFileNameWithoutExtension(server.Command));
    }

    private static async Task<bool> WaitForAsync(Func<Task<bool>> predicate, TimeSpan timeout)
    {
        var started = DateTimeOffset.UtcNow;
        while (DateTimeOffset.UtcNow - started < timeout)
        {
            if (await predicate())
                return true;

            await Task.Delay(200);
        }

        return false;
    }
}
