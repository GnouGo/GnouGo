using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.GithubCopilot.Core;
using GnOuGo.KeyVault.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace GnOuGo.GithubCopilot.Mcp.Tests;

public sealed partial class BoundedCopilotTasksTests
{
    [Theory]
    [InlineData(15_100, 16)]
    [InlineData(600_000, 600)]
    public async Task SdkWaitUsesTheApprovedTaskDuration(int milliseconds, int expectedSeconds)
    {
        await using var fixture = new Fixture();
        var task = fixture.Context.Task;
        var context = fixture.Context with { Task = task with { Budget = task.Budget with { MaxElapsedMilliseconds = milliseconds } } };
        await fixture.Tasks.RunAsync(context, TestContext.Current.CancellationToken);
        Assert.Equal(1, fixture.Host.Sends);
        Assert.Equal(expectedSeconds, fixture.Host.Configuration!.Request.Configuration.RequestTimeoutSeconds);
    }

    [Theory]
    [InlineData(CopilotSandboxReadiness.Configured)]
    [InlineData(CopilotSandboxReadiness.NotConfigured)]
    [InlineData(CopilotSandboxReadiness.Invalid)]
    [InlineData(CopilotSandboxReadiness.Unavailable)]
    public async Task PublishedContractReflectsPolicyWithoutDispatchAndValidationRechecksIt(CopilotSandboxReadiness readiness)
    {
        await using var fixture = new Fixture(); fixture.Host.Readiness = readiness;
        var contract = await fixture.Tasks.ContractAsync(TestContext.Current.CancellationToken);
        var schema = contract["contract"]!["input_schema"]!;
        var capabilities = schema["properties"]!["capabilities"]!["items"]!["enum"]!.AsArray().Select(v => v!.ToString()).ToArray();
        Assert.Contains("project.read", capabilities);
        Assert.Equal(readiness == CopilotSandboxReadiness.Configured, capabilities.Contains("project.native_read"));
        Assert.Equal(readiness == CopilotSandboxReadiness.Configured, capabilities.Contains("command.execute"));
        Assert.Equal(readiness == CopilotSandboxReadiness.Configured, schema["properties"]!["verification"]!["items"]!["properties"]!["kind"]!["enum"]!.AsArray().Any(v => v!.ToString() == "command.exit"));
        Assert.Equal(0, fixture.Host.SessionsCreated); Assert.Equal(0, fixture.Host.Sends); Assert.Equal(1, fixture.Host.PolicyReads);
        fixture.Host.Readiness = CopilotSandboxReadiness.NotConfigured;
        var task = fixture.Context with { Task = fixture.Context.Task with { Capabilities = ["project.read", "command.execute"] } };
        Assert.Contains(await fixture.Tasks.ValidateAsync(task, TestContext.Current.CancellationToken), e => e.StartsWith("AGENT_ISOLATION_REQUIRED:", StringComparison.Ordinal));
        Assert.Equal(2, fixture.Host.PolicyReads); Assert.Equal(0, fixture.Host.SessionsCreated);
        var refused = await fixture.Tasks.RunAsync(task, TestContext.Current.CancellationToken);
        Assert.Equal("failed", refused.Status); Assert.NotNull(refused.Failure); Assert.Equal(0, fixture.Host.Sends);
        Assert.Empty(await fixture.Tasks.ValidateAsync(fixture.Context, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfiguredPolicyDoesNotBypassEnforcementAndPreparationFailuresStaySafe(bool isolation)
    {
        await using var fixture = new Fixture();
        var context = fixture.Context with { Task = fixture.Context.Task with { Capabilities = ["project.read", "project.write", "command.execute"] } };
        fixture.Host.PreparationFailure = isolation ? new CopilotSandboxRequiredException(CopilotSandboxReadiness.Unavailable) : new IOException("credential=private-and-never-public");
        var result = await fixture.Tasks.RunAsync(context, TestContext.Current.CancellationToken);
        Assert.Equal("failed", result.Status); Assert.Equal(0, fixture.Host.Sends); Assert.Equal(1, fixture.Host.PolicyReads);
        Assert.Equal(isolation ? "AGENT_ISOLATION_UNAVAILABLE" : "AGENT_PREPARATION_FAILED", result.Failure!.Code);
        Assert.DoesNotContain("private", result.Message); Assert.DoesNotContain("private", result.Failure.Message);
        Assert.False(result.Failure.Retryable);
        var retained = await fixture.Tasks.InspectAsync(context, TestContext.Current.CancellationToken);
        Assert.Equal(result.Failure.Code, retained.Failure!.Code);
        await fixture.Tasks.RunAsync(context, TestContext.Current.CancellationToken);
        Assert.Equal(1, fixture.Host.SessionsCreated);
    }

    [Fact]
    public async Task ManagedExecutionPublishesObservedFilesAndReceiptsWithoutRepeatingWork()
    {
        await using var fixture = new Fixture();
        fixture.Host.OnSend = async (configuration, handle, request, ct) =>
        {
            Assert.Equal("interactive", request.AgentMode);
            await configuration.FileSystem!.WriteFileAsync("result.txt", "edited content", null, ct);
            return new(handle, "session", "{\"done\":true}", "fixture", []);
        };
        var result = await fixture.Tasks.RunAsync(fixture.Context, TestContext.Current.CancellationToken);
        Assert.Equal("completed", result.Status); Assert.True(Assert.Single(result.Evidence).Facts["changed"]!.GetValue<bool>());
        Assert.Equal("edited content", await File.ReadAllTextAsync(Path.Combine(fixture.Root, "result.txt"), TestContext.Current.CancellationToken));
        Assert.Equal("reserved_upper_bound", result.Usage.Metering);
        Assert.Equal("completed", (await fixture.Tasks.InspectAsync(fixture.Context, TestContext.Current.CancellationToken)).Status);
        await fixture.Tasks.RunAsync(fixture.Context, TestContext.Current.CancellationToken);
        Assert.Equal(1, fixture.Host.Sends); Assert.Equal(1, fixture.Host.DisposedSessions);
    }
    [Fact]
    public async Task ClaimsCannotInventCommandEvidenceAndOpenCommandsRemainUncertain()
    {
        await using var fixture = new Fixture();
        var context = fixture.Context with { Task = fixture.Context.Task with { Capabilities = ["command.execute"], Verification = [new("tests", "command.exit", "dotnet test", new() { ["type"] = "object" })] } };
        fixture.Host.OnSend = (_, handle, _, _) => Task.FromResult(new CopilotSendResult(handle, "session", "{\"done\":true}", "fixture", [])
        { ToolExecutions = [new("call", null, "bash", "{\"command\":\"dotnet test\"}", true, true, false, [new(fixture.Root, null, "All tests passed") { ShellId = "active" }], null)] });
        var result = await fixture.Tasks.RunAsync(context, TestContext.Current.CancellationToken);
        Assert.Equal("needs_reconciliation", result.Status); Assert.Empty(result.Evidence); Assert.Equal(0, fixture.Host.DisposedSessions);
        var findings = await new EvidenceAgentTaskVerifier().VerifyAsync(context, result, TestContext.Current.CancellationToken);
        Assert.False(Assert.Single(findings).Passed);
    }
    [Fact]
    public async Task FailedTestThenEditThenPassingTestPreservesAttemptsAndVerifiesFinalWork()
    {
        await using var fixture = new Fixture();
        var context = fixture.Context with { Task = fixture.Context.Task with { Capabilities = ["command.execute", "project.read", "project.write"],
            Verification = [new("tests", "command.exit", "dotnet test", new() { ["type"] = "object", ["required"] = new JsonArray("exit_code"), ["properties"] = new JsonObject { ["exit_code"] = new JsonObject { ["const"] = 0 } } })] } };
        CopilotToolExecutionObservation Command(string id, long start, long exit) => new(id, null,
            OperatingSystem.IsWindows() ? "powershell" : "bash", "{\"command\":\"dotnet test\"}", true, true, false, [new(fixture.Root, exit, "observed")], null)
        { StartedSequence = start, CompletedSequence = start + 1 };
        fixture.Host.OnSend = (_, handle, _, _) => Task.FromResult(new CopilotSendResult(handle, "session", "{}", "fixture", [])
        { ToolExecutions = [Command("before", 1, 1), new("edit", null, "project_write", "{}", true, true, false, [], null) { StartedSequence = 3, CompletedSequence = 4 }, Command("after", 5, 0)] });
        var result = await fixture.Tasks.RunAsync(context, TestContext.Current.CancellationToken);
        Assert.True(result.Status == "completed", result.Failure?.Message ?? result.Status);
        var evidence = Assert.Single(result.Evidence);
        Assert.Equal(2, evidence.Facts["attempts"]!.AsArray().Count);
        Assert.Equal(1L, evidence.Facts["attempts"]![0]!["exit_code"]!.GetValue<long>());
        Assert.True(Assert.Single(await new EvidenceAgentTaskVerifier().VerifyAsync(context, result, TestContext.Current.CancellationToken)).Passed);
    }

    [Theory]
    [InlineData("{", "failed")]
    [InlineData("", "failed")]
    [InlineData("{}", "failed")]
    [InlineData("null", "completed")]
    public async Task OnlyCompleteJsonCanSatisfyANullOutputContract(string reply, string status)
    {
        await using var fixture = new Fixture();
        var ct = TestContext.Current.CancellationToken;
        var context = fixture.Context with { Task = fixture.Context.Task with { OutputSchema = new() { ["type"] = "null" } } };
        fixture.Host.OnSend = (_, handle, _, _) => Task.FromResult(new CopilotSendResult(handle, "session", reply, "fixture", []));

        var result = await fixture.Tasks.RunAsync(context, ct);
        Assert.Equal(status, result.Status);
        Assert.Equal(status, (await fixture.Tasks.RunAsync(context, ct)).Status);
        Assert.Equal(1, fixture.Host.Sends);
        if (status == "failed") Assert.Equal("AGENT_OUTPUT_INVALID", result.Failure?.Code);
    }

    [Fact]
    public async Task InterruptedReceiptDoesNotTriggerAnotherManagedSession()
    {
        await using var fixture = new Fixture();
        fixture.Host.OnSend = (_, handle, _, _) =>
        {
            fixture.Records.FailReceipt = true;
            return Task.FromResult(new CopilotSendResult(handle, "session", "{}", "fixture", []));
        };
        await Assert.ThrowsAsync<IOException>(() => fixture.Tasks.RunAsync(fixture.Context, TestContext.Current.CancellationToken));
        fixture.Records.FailReceipt = false;
        Assert.Equal("needs_reconciliation", (await fixture.Tasks.RunAsync(fixture.Context, TestContext.Current.CancellationToken)).Status);
        Assert.Equal(1, fixture.Host.Sends);
    }
    [Fact]
    public async Task ScopeExpansionAndCrossTenantReceiptsCannotBeReused()
    {
        await using var fixture = new Fixture();
        fixture.Host.OnSend = (_, handle, _, _) => Task.FromResult(new CopilotSendResult(handle, "session", "{}", "fixture", []));
        await fixture.Tasks.RunAsync(fixture.Context, TestContext.Current.CancellationToken);
        var expanded = fixture.Context with { Task = fixture.Context.Task with { Objective = "A different unapproved task" } };
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Tasks.RunAsync(expanded, TestContext.Current.CancellationToken));
        Assert.Equal("needs_reconciliation", (await fixture.Tasks.InspectAsync(fixture.Context with { TenantId = "other" }, TestContext.Current.CancellationToken)).Status);
        Assert.Equal(1, fixture.Host.Sends);
    }
    [Fact]
    public async Task CancellationKeepsUncertaintyAndConcurrentOwnersCannotDispatch()
    {
        await using var fixture = new Fixture();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Host.OnSend = async (_, _, _, ct) => { entered.SetResult(); await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); };
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var running = fixture.Tasks.RunAsync(fixture.Context, cancel.Token);
        await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<IOException>(() => fixture.Tasks.RunAsync(fixture.Context, TestContext.Current.CancellationToken));
        await cancel.CancelAsync();
        Assert.Equal("needs_reconciliation", (await running).Status); Assert.Equal(1, fixture.Host.Sends);
    }

    [Fact]
    public async Task ScopeFailuresDistinguishIdentityContractAndWorkspaceWithoutLeakingPaths()
    {
        await using var fixture = new Fixture();
        Assert.Empty(await fixture.Tasks.ValidateAsync(fixture.Context, TestContext.Current.CancellationToken));
        var missing = fixture.Context with { Task = fixture.Context.Task with { Workspace = Path.Combine(fixture.Root, "not-created") } };
        var finding = Assert.Single(await fixture.Tasks.ValidateAsync(missing, TestContext.Current.CancellationToken));
        Assert.StartsWith("AGENT_WORKSPACE_UNAVAILABLE:", finding);
        Assert.DoesNotContain(fixture.Root, finding);
        Assert.Contains(await fixture.Tasks.ValidateAsync(fixture.Context with { TenantId = "" }, TestContext.Current.CancellationToken), e => e.StartsWith("AGENT_IDENTITY_INVALID:", StringComparison.Ordinal));
        Assert.Contains(await fixture.Tasks.ValidateAsync(fixture.Context with { Task = fixture.Context.Task with { Objective = "" } }, TestContext.Current.CancellationToken), e => e.StartsWith("AGENT_CONTRACT_INVALID:", StringComparison.Ordinal));
        Assert.Equal(0, fixture.Host.Sends);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletedTurnWaitsForSessionShutdownWithinTheApprovedDeadline(bool cancelDuringShutdown)
    {
        await using var fixture = new Fixture();
        var context = fixture.Context with { Task = fixture.Context.Task with
        {
            Capabilities = ["project.read"],
            Budget = new() { MaxElapsedMilliseconds = 60000 }
        } };
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "result.txt"), "existing", TestContext.Current.CancellationToken);
        fixture.Host.OnSend = (_, handle, _, _) => Task.FromResult(new CopilotSendResult(handle, "session", """{"summary":"review completed"}""", null, []));
        var closing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Host.OnDispose = () =>
        {
            closing.TrySetResult();
            return new ValueTask(closed.Task);
        };
        var testToken = TestContext.Current.CancellationToken;
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        var run = fixture.Tasks.RunAsync(context, caller.Token);
        try
        {
            await closing.Task.WaitAsync(TimeSpan.FromSeconds(30), testToken);
            if (cancelDuringShutdown)
            {
                await caller.CancelAsync();
                var interrupted = await run.WaitAsync(TimeSpan.FromSeconds(5), testToken);
                Assert.Equal("needs_reconciliation", interrupted.Status);
                Assert.Null(interrupted.Output);
            }
            else
            {
                await Task.Delay(TimeSpan.FromSeconds(11), testToken);
                Assert.False(run.IsCompleted);
                closed.SetResult();
                var result = await run;
                Assert.Equal("completed", result.Status);
                Assert.Equal("review completed", result.Output!["summary"]!.GetValue<string>());
                Assert.Equal("completed", (await fixture.Tasks.InspectAsync(context, testToken)).Status);
            }
        }
        finally
        {
            closed.TrySetResult();
            await run.WaitAsync(TimeSpan.FromSeconds(30), testToken);
        }
    }

    [Theory]
    [InlineData("stopped", "budget_exhausted")]
    [InlineData("missing", "needs_reconciliation")]
    [InlineData("conflict", "needs_reconciliation")]
    [InlineData("shutdown", "needs_reconciliation")]
    [InlineData("shutdown_timeout", "needs_reconciliation")]
    [InlineData("transport", "needs_reconciliation")]
    [InlineData("command", "needs_reconciliation")]
    [InlineData("command_exit", "budget_exhausted")]
    public async Task AdmissionStopRequiresObservedCessationAndShutdownBeforeTerminalReceipt(string mode, string expected)
    {
        await using var fixture = new Fixture();
        var context = fixture.Context with { Task = fixture.Context.Task with { Budget = new() { MaxElapsedMilliseconds = 10000, MaxModelCalls = 1, MaxTotalTokens = 10000 },
            Capabilities = mode.StartsWith("command", StringComparison.Ordinal) ? ["project.read", "project.write", "command.execute"] : ["project.read", "project.write"] } };
        var releaseShutdown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (mode == "shutdown_timeout") fixture.Host.OnDispose = () => new ValueTask(releaseShutdown.Task);
        if (mode == "shutdown") fixture.Host.OnDispose = () => ValueTask.FromException(new IOException("private shutdown failure"));
        fixture.Host.OnSend = async (configuration, handle, _, ct) =>
        {
            var bounds = configuration.Request.Configuration.ExecutionBounds!;
            using var first = new HttpRequestMessage(HttpMethod.Post, "https://example.test/responses") { Content = new StringContent("{\"input\":\"data\"}") };
            await bounds.ReserveAsync(first, ct);
            var command = mode.StartsWith("command", StringComparison.Ordinal);
            var tool = command ? OperatingSystem.IsWindows() ? "powershell" : "bash" : "project_write";
            Assert.True(bounds.TryAdmitSdkTool(tool));
            await configuration.FileSystem!.WriteFileAsync("result.txt", "partial work", null, ct);
            if (mode != "missing") bounds.CompleteSdkTool(tool);
            using var next = new HttpRequestMessage(HttpMethod.Post, "https://example.test/responses");
            await Assert.ThrowsAsync<InvalidOperationException>(() => bounds.ReserveAsync(next, ct));
            var call = new CopilotToolExecutionObservation("call", null, tool, "{}", mode != "missing", true, mode == "conflict",
                command ? [new(fixture.Root, mode == "command_exit" ? 0 : null, "claims do not prove completion") { ShellId = "shell" }] : [], null)
                { StartedSequence = 1, CompletedSequence = mode == "missing" ? null : 2 };
            throw new CopilotSendInterruptedException(new(handle, "session", "", null, [], Completed: false) { ToolExecutions = [call] }, mode != "transport");
        };
        var result = await fixture.Tasks.RunAsync(context, TestContext.Current.CancellationToken);
        releaseShutdown.TrySetResult();
        Assert.Equal(expected, result.Status); Assert.Equal("AGENT_BUDGET_EXHAUSTED", result.Failure!.Code);
        Assert.Equal(expected == "budget_exhausted", result.Failure.Details!["cessation_verified"]!.GetValue<bool>());
        Assert.Null(result.Output); Assert.False(result.Failure.Retryable); Assert.Equal(1, result.Usage.ModelCalls);
        Assert.Equal("partial work", await File.ReadAllTextAsync(Path.Combine(fixture.Root, "result.txt"), TestContext.Current.CancellationToken));
        Assert.Equal(expected, (await fixture.Tasks.InspectAsync(context, TestContext.Current.CancellationToken)).Status);
        await fixture.Tasks.RunAsync(context, TestContext.Current.CancellationToken);
        Assert.Equal(1, fixture.Host.Sends);
        Assert.DoesNotContain("private", result.Failure.Message);
    }

    [Theory]
    [InlineData("first_rejected", "failed")]
    [InlineData("prior_call", "needs_reconciliation")]
    [InlineData("action_admitted", "needs_reconciliation")]
    [InlineData("transport", "needs_reconciliation")]
    [InlineData("shutdown_failed", "needs_reconciliation")]
    public async Task RejectedFirstInferenceRequiresAnEmptyActionHistoryAndSessionClosure(string mode, string expected)
    {
        await using var fixture = new Fixture();
        if (mode == "shutdown_failed")
            fixture.Host.OnDispose = () => ValueTask.FromException(new IOException("shutdown failed"));
        fixture.Host.OnSend = async (configuration, handle, _, ct) =>
        {
            var bounds = configuration.Request.Configuration.ExecutionBounds!;
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://example.test/responses")
                { Content = new StringContent("""{"input":"data","max_output_tokens":16}""") };
            await bounds.ReserveAsync(request, ct);
            if (mode == "prior_call") await bounds.ReserveAsync(request, ct);
            if (mode == "action_admitted") Assert.True(bounds.TryAdmitSdkTool("project_write"));
            var failure = new CopilotInferenceFailure(400, mode == "transport" ? "Transport" : "InvalidRequest",
                "provider_rejection", 1, null, null, new string('a', 64), null);
            throw new CopilotSendInterruptedException(new(handle, "session", "", null, [], Completed: false)
                { InferenceFailure = failure }, false);
        };
        var result = await fixture.Tasks.RunAsync(fixture.Context, TestContext.Current.CancellationToken);
        Assert.Equal(expected, result.Status);
        Assert.Equal("AGENT_PROVIDER_FAILURE", result.Failure?.Code);
        Assert.Null(result.Output);
        Assert.Equal(mode == "prior_call" ? 2 : 1, result.Usage.ModelCalls);
        Assert.Equal(expected, (await fixture.Tasks.RunAsync(fixture.Context, TestContext.Current.CancellationToken)).Status);
        Assert.Equal(1, fixture.Host.Sends);
    }

    [Fact]
    public async Task CrashSavingBudgetReceiptKeepsUnknownOutcomeAndItsRecordedAdmissionReason()
    {
        await using var fixture = new Fixture();
        var context = fixture.Context with { Task = fixture.Context.Task with { Budget = new() { MaxModelCalls = 1 } } };
        fixture.Host.OnSend = async (configuration, handle, _, ct) =>
        {
            var bounds = configuration.Request.Configuration.ExecutionBounds!;
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://example.test/responses") { Content = new StringContent("{\"input\":\"x\"}") };
            await bounds.ReserveAsync(request, ct);
            await Assert.ThrowsAsync<InvalidOperationException>(() => bounds.ReserveAsync(request, ct));
            fixture.Records.FailReceipt = true;
            throw new CopilotSendInterruptedException(new(handle, "session", "", null, [], Completed: false), true);
        };
        await Assert.ThrowsAsync<IOException>(() => fixture.Tasks.RunAsync(context, TestContext.Current.CancellationToken));
        fixture.Records.FailReceipt = false;
        var inspected = await fixture.Tasks.InspectAsync(context, TestContext.Current.CancellationToken);
        Assert.Equal("needs_reconciliation", inspected.Status); Assert.Equal("AGENT_BUDGET_EXHAUSTED", inspected.Failure!.Code);
        Assert.False(inspected.Failure.Details!["cessation_verified"]!.GetValue<bool>());
        await fixture.Tasks.RunAsync(context, TestContext.Current.CancellationToken);
        Assert.Equal(1, fixture.Host.Sends); Assert.Equal(1, inspected.Usage.ModelCalls);
    }

    [Theory]
    [InlineData("matched", "completed")]
    [InlineData("missing", "needs_reconciliation")]
    [InlineData("duplicate", "needs_reconciliation")]
    [InlineData("interrupted", "needs_reconciliation")]
    public async Task DeniedReadSurvivesRestartWithoutSatisfyingFileVerification(string mode, string expected)
    {
        await using var fixture = new Fixture();
        var ct = TestContext.Current.CancellationToken;
        var context = fixture.Context with { Task = fixture.Context.Task with { Budget = new() { MaxActions = 2 },
            Verification = [new("read", "file.read", "input.txt", new() { ["type"] = "object" })] } };
        fixture.Host.OnSend = async (configuration, handle, _, _) =>
        {
            var bounds = configuration.Request.Configuration.ExecutionBounds!;
            const string arguments = """{"path":"input.txt"}""";
            await bounds.AdaptiveActions!.RecordDeniedReadAsync(bounds, "sdk", "r", "project_read", JsonNode.Parse(arguments));
            fixture.Records.FailReceipt = mode == "interrupted";
            var refusal = new CopilotToolExecutionObservation("r", null, "project_read", arguments, true, false, false, [], "denied")
                { CopilotSessionId = "sdk", StartedSequence = 1, CompletedSequence = 2 };
            return new(handle, "sdk", "{}", "fixture", []) { ToolExecutions = mode switch
                { "missing" => [], "duplicate" => [refusal, refusal], _ => [refusal] } };
        };
        if (mode == "interrupted")
            await Assert.ThrowsAsync<IOException>(() => fixture.Tasks.RunAsync(context, ct));
        else Assert.Equal(expected, (await fixture.Tasks.RunAsync(context, ct)).Status);
        fixture.Records.FailReceipt = false;
        var restarted = fixture.Restart();
        var saved = await restarted.InspectAsync(context, ct);
        Assert.Equal(expected, saved.Status);
        Assert.Equal(1, saved.Usage.Actions);
        Assert.DoesNotContain(saved.Evidence, item => item.Kind == "file.read");
        Assert.False(Assert.Single(await new EvidenceAgentTaskVerifier().VerifyAsync(context, saved, ct)).Passed);
        if (expected == "needs_reconciliation")
        {
            var receipt = Assert.Single(saved.Evidence, item => item.Kind == "action.receipt");
            Assert.Equal("denied_before_dispatch", receipt.Facts["state"]!.ToString());
            Assert.Null(receipt.Facts["host_result"]);
        }
        Assert.Equal(expected, (await restarted.RunAsync(context, ct)).Status);
        Assert.Equal(1, fixture.Host.Sends);
    }

    [Fact]
    public async Task RecordedActionIntentRemainsInspectableWhenTheSessionEndsWithoutAReceipt()
    {
        await using var fixture = new Fixture();
        var ct = TestContext.Current.CancellationToken;
        var context = fixture.Context with { Task = fixture.Context.Task with { Budget = new() { MaxActions = 2 } } };
        fixture.Host.OnSend = async (configuration, _, _, _) =>
        {
            var bounds = configuration.Request.Configuration.ExecutionBounds!;
            Assert.Null(await bounds.AdaptiveActions!.AdmitAsync(bounds, "sdk", "read", "project_read", "input.txt"));
            await bounds.AdaptiveActions.CompleteAsync(bounds, "sdk", "read", "project_read", "original", true);
            Assert.Null(await bounds.AdaptiveActions.AdmitAsync(bounds, "sdk", "edit", "project_write", "output.txt"));
            fixture.Records.FailReceipt = true;
            throw new IOException("SDK disconnected");
        };
        await Assert.ThrowsAsync<IOException>(() => fixture.Tasks.RunAsync(context, ct));
        fixture.Records.FailReceipt = false;
        var inspected = await fixture.Tasks.InspectAsync(context, ct);
        Assert.Equal("needs_reconciliation", inspected.Status);
        Assert.Equal(2, inspected.Usage.Actions);
        Assert.Equal("observed", Assert.Single(inspected.Evidence, e => e.Subject == "project_read").Facts["state"]!.ToString());
        Assert.Equal("admitted", Assert.Single(inspected.Evidence, e => e.Subject == "project_write").Facts["state"]!.ToString());
        Assert.Equal("needs_reconciliation", (await fixture.Tasks.RunAsync(context, ct)).Status);
        Assert.Equal(1, fixture.Host.Sends);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "gnougo-bounded-" + Guid.NewGuid().ToString("N"));
        public CopilotTestHost Host { get; }
        public Records Records { get; } = new();
        public BoundedCopilotTasks Tasks { get; }
        public AgentTaskContext Context { get; }
        private readonly IDisposable _tenant;
        public Func<BoundedCopilotTasks> Restart { get; }
        public Fixture()
        {
            Directory.CreateDirectory(Root);
            var settings = new CodeServerSettings { DefaultWorkingDirectory = Root, AllowedWorkingRoots = [Root], AllowWrites = true, AllowedExtensions = [".txt"] };
            var policy = new CodePolicy(settings, Root);
            Host = new(settings, Root, policy);
            var trace = new CodeMcpTraceContextAccessor();
            _tenant = trace.Push(CodeMcpTraceContext.FromMcpMeta(new JsonObject { ["gnougo"] = new JsonObject { ["tenantId"] = "tenant" } }));
            var options = Options.Create(settings);
            Restart = () => new(Host.Manager, new(policy, options, trace), new LocalProjectSessionFsFactory(policy, options, NullLoggerFactory.Instance), Records, new(trace), policy) { LockDirectory = Path.Combine(Root, "locks") };
            Tasks = Restart();
            Context = new("tenant", "run", "invocation", new()
            {
                Runner = "coding", Objective = "Edit result.txt", Workspace = Root, Capabilities = ["project.read", "project.write"],
                OutputSchema = new() { ["type"] = "object" }, Verification = [new("edit", "file.content", "result.txt", new() { ["type"] = "object" })]
            });
        }
        public async ValueTask DisposeAsync() { await Host.Manager.DisposeAsync(); _tenant.Dispose(); Directory.Delete(Root, true); }
    }
    private sealed class Records : IKeyVaultRecordStore, IKeyVaultRecordReader
    {
        private readonly Dictionary<(string, string, string), KeyVaultRecordValue> _values = [];
        public bool FailReceipt { get; set; }
        public Task<KeyVaultRecordMetadataPage> QueryMetadataAsync(string collection, string tenantId, string prefix, string author,
            KeyVaultRecordCursor? after = null, int count = 100, CancellationToken ct = default)
        {
            var rows = _values.Where(v => v.Key.Item1 == collection && v.Key.Item2 == tenantId && v.Key.Item3.StartsWith(prefix, StringComparison.Ordinal))
                .Select(v => new KeyVaultRecordMetadata(v.Key.Item3, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, v.Value.Value.Length)).ToArray();
            Assert.Null(after); Assert.InRange(rows.Length, 0, count);
            return Task.FromResult(new KeyVaultRecordMetadataPage(rows, null, false));
        }
        public Task<KeyVaultRecordMetadata?> GetMetadataAsync(string collection, string tenantId, string key, string author, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<KeyVaultRecordRange?> ReadRangeAsync(string collection, string tenantId, string key, string author, string? version,
            int offset, int count, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<KeyVaultRecordValue?> GetAsync(string collection, string tenantId, string key, string author, CancellationToken ct = default)
            => Task.FromResult(_values.GetValueOrDefault((collection, tenantId, key)));
        public Task<KeyVaultRecordValue> UpsertAsync(string collection, string tenantId, string key, string value, string author, CancellationToken ct = default)
        {
            if (FailReceipt && JsonNode.Parse(value)?["result"] is not null) throw new IOException("Injected crash persisting receipt");
            var record = new KeyVaultRecordValue(collection, tenantId, key, value, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            _values[(collection, tenantId, key)] = record; return Task.FromResult(record);
        }
        public Task<IReadOnlyList<KeyVaultRecordValue>> ListAsync(string collection, string tenantId, string author, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(string collection, string tenantId, string key, string author, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
