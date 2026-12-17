using GitHub.Copilot;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.GithubCopilot.Core;

namespace GnOuGo.GithubCopilot.Core.Tests;

public sealed class CopilotAdaptiveActionTests
{
    [Fact]
    public async Task ReuseStableReadsRefreshAfterMutationAndRequireRealCommandCompletionBeforeAnotherEffect()
    {
        var stored = new List<JsonObject>();
        var receipts = new List<CopilotToolExecutionObservation>();
        var actions = new CopilotAdaptiveActions((_, row) => { stored.Add(row); return Task.CompletedTask; },
            new HashSet<string> { "test" }) { ExecutionObservations = () => receipts };
        var bounds = new CopilotExecutionBounds(8, 2000, DateTimeOffset.UtcNow.AddMinutes(1),
            new HashSet<string> { "project_read", "bash", "project_write" }, (_, _, _) => Task.CompletedTask) { MaxActions = 9 };
        var file = JsonDocument.Parse("""{"path":"input"}""").RootElement.Clone();
        var command = JsonDocument.Parse("""{"command":"test"}""").RootElement.Clone();
        Task<string?> Admit(string id, string tool, object args) => actions.AdmitAsync(bounds, "session", id, tool, args);
        async Task Read(string id, string value)
        {
            Assert.Null(await Admit(id, "project_read", file));
            Assert.Equal("admitted", stored[^1]["state"]!.ToString());
            await actions.CompleteAsync(bounds, "session", id, "project_read", value, true);
        }
        await Read("1", "first"); await Read("2", "second"); await Read("3", "second");
        Assert.Contains("identical", await Admit("4", "project_read", file));
        Assert.Null(await Admit("5", "bash", command));
        await actions.CompleteAsync(bounds, "session", "5", "bash", "started", true);
        Assert.Contains("terminal receipt", await Admit("6", "project_write", file));
        var test = new CopilotToolExecutionObservation("5", null, "bash", command.GetRawText(), true, true, false, [new("/workspace", 1, "failed test")], null)
            { CopilotSessionId = "session", IsShellCommand = true, StartedSequence = 1, CompletedSequence = 2 };
        receipts.Add(test with { CopilotSessionId = "other" });
        Assert.Contains("terminal receipt", await Admit("7", "project_write", file));
        receipts.Add(test);
        Assert.Contains("workspace change", await Admit("8", "bash", command));
        Assert.Null(await Admit("9", "project_write", file));
        await actions.CompleteAsync(bounds, "session", "9", "project_write", "written", true);
        receipts.Add(new("9", null, "project_write", file.GetRawText(), true, true, false, [], null) { CopilotSessionId = "session", StartedSequence = 3, CompletedSequence = 4 });
        await Read("10", "updated");
        Assert.Null(await Admit("11", "bash", command));
        Assert.Equal(7, bounds.Actions);
        Assert.Equal(7, stored.Count(row => row["state"]!.ToString() == "admitted"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RefusedReadRequiresHostDenialAndTheExactFailedSdkEvent(bool receivesFailureHook)
    {
        var stored = new List<JsonObject>();
        var actions = new CopilotAdaptiveActions((_, row) => { stored.Add(row); return Task.CompletedTask; }, new HashSet<string>());
        var bounds = new CopilotExecutionBounds(1, 2000, DateTimeOffset.UtcNow.AddMinutes(1),
            new HashSet<string> { "project_read", "project_write" }, (_, _, _) => Task.CompletedTask)
            { MaxActions = 2, AdaptiveActions = actions };
        var config = new CopilotRuntimeConfiguration(Path.GetTempPath(), "model") { ExecutionBounds = bounds };
        await using var client = new GitHubCopilotSdkClient(new CopilotClient(new CopilotClientOptions()), config, NullLogger.Instance);
        var hooks = client.BuildCreateConfig(new(new(new("tenant"), config), null, null, FileSystem: new TestSessionFileSystem())).Hooks!;
        var secret = CopilotTransientSessionState.Root + "/events/private.json";
        var args = JsonSerializer.SerializeToElement(new { path = secret, offset = 0 });
        var denied = await hooks.OnPreToolUse!(new() { ToolName = "project_read", ToolCallId = "r", ToolArgs = args }, new() { SessionId = "s" });
        Assert.Equal("deny", denied?.PermissionDecision);
        var receipt = Assert.Single(stored);
        Assert.Equal("denied_before_dispatch", receipt["state"]!.ToString());
        Assert.Null(receipt["host_result"]);
        Assert.DoesNotContain("private.json", receipt.ToJsonString());
        await Assert.ThrowsAsync<InvalidOperationException>(() => actions.ClaimHostToolAsync("project_read", args, TestContext.Current.CancellationToken));
        if (receivesFailureHook) await actions.CompleteAsync(bounds, "s", "r", "project_read", "denied", false);
        var allowed = JsonElement.Parse("""{"path":"available"}""");
        Assert.Null(await actions.AdmitAsync(bounds, "s", "a", "project_read", allowed));
        await actions.CompleteAsync(bounds, "s", "a", "project_read", "content", true);
        Assert.Equal(2, bounds.Actions);
        Assert.NotNull(await actions.AdmitAsync(bounds, "s", "b", "project_read", allowed));
        await bounds.StopAsync(TestContext.Current.CancellationToken);
        var refused = new CopilotToolExecutionObservation("r", null, "project_read",
            JsonSerializer.Serialize(new { offset = 0, path = secret }), true, false, false, [], "denied")
            { CopilotSessionId = "s", StartedSequence = 1, CompletedSequence = 2 };
        var read = refused with { ToolCallId = "a", ArgumentsJson = allowed.GetRawText(), ErrorCode = null,
            StartedSequence = 3, CompletedSequence = 4, ToolSucceeded = true };
        Assert.False(bounds.ToolAdmissionsObserved(2));
        Assert.False(bounds.ToolAdmissionsObserved([read, read]));
        Assert.False(bounds.ToolAdmissionsObserved([refused]));
        foreach (var invalid in new[]
        {
            refused with { CopilotSessionId = "other" }, refused with { ToolCallId = "x" }, refused with { ToolName = "project_write" },
            refused with { ArgumentsJson = "{}" }, refused with { ArgumentsJson = "{" }, refused with { ErrorCode = "error" },
            refused with { CompletionObserved = false }, refused with { ConflictingCompletion = true }, refused with { ToolSucceeded = true },
            refused with { StartedSequence = null }, refused with { CompletedSequence = 1 }, refused with { Terminals = [new("/", 0, "output")] }
        }) Assert.False(bounds.ToolAdmissionsObserved([invalid, read]));
        Assert.True(bounds.ToolAdmissionsObserved([refused, read]));
        await actions.CompleteAsync(bounds, "s", "r", "project_read", "unexpected", !receivesFailureHook);
        Assert.True(bounds.HasUnresolvedActions);
        Assert.False(bounds.ToolAdmissionsObserved([refused, read]));
    }

    [Fact]
    public async Task RefusalsCannotCoverWritesOrMissingPersistence()
    {
        var actions = new CopilotAdaptiveActions((_, _) => throw new IOException("unavailable"), new HashSet<string>());
        var bounds = new CopilotExecutionBounds(1, 2000, DateTimeOffset.UtcNow.AddMinutes(1),
            new HashSet<string> { "project_write", "project_read" }, (_, _, _) => Task.CompletedTask) { AdaptiveActions = actions };
        await actions.RecordDeniedReadAsync(bounds, "s", "w", "project_write", "file");
        Assert.Equal(0, bounds.Actions);
        await actions.RecordDeniedReadAsync(bounds, "s", "r", "project_read", "file");
        Assert.True(bounds.HasUnresolvedActions);
        await bounds.StopAsync(TestContext.Current.CancellationToken);
        Assert.False(bounds.ToolAdmissionsObserved(1));
    }

    [Fact]
    public async Task FailedIntentWriteDeniesAllLaterActions()
    {
        var actions = new CopilotAdaptiveActions((_, _) => throw new IOException("store unavailable"), new HashSet<string>());
        var bounds = new CopilotExecutionBounds(1, 2000, DateTimeOffset.UtcNow.AddMinutes(1),
            new HashSet<string> { "project_read" }, (_, _, _) => Task.CompletedTask);
        Assert.NotNull(await actions.AdmitAsync(bounds, "session", "one", "project_read", "file"));
        Assert.True(actions.Unresolved);
        Assert.Contains("receipt", await actions.AdmitAsync(bounds, "session", "two", "project_read", "file"));
    }
}
