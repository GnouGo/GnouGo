using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Runtime;
using Xunit;

namespace GnOuGo.Flow.Tests.Runtime;

public sealed partial class WorkflowRunTests
{
    private const string LocalCall = """
        version: 1
        workflows:
          main:
            steps:
              - id: call
                type: workflow.call
                input: {ref: {kind: local, name: child}}
          child:
            steps:
              - {id: write, type: test.effect, input: {value: original}}
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalCallResumesFromRootReferenceOrHistoricalDocument(bool historical)
    {
        var (store, effects, saved, id) = await StopAfterLocalResolutionAsync();
        var record = saved.Invocations[id].Control["workflow"]!.AsObject();
        Assert.Equal("child", record["workflowKey"]!.GetValue<string>());
        Assert.Equal(saved.DefinitionHash, record["rootDefinitionHash"]!.GetValue<string>());
        Assert.False(record.ContainsKey("document"));
        if (historical)
        {
            var ct = TestContext.Current.CancellationToken;
            await using var lease = await store.AcquireAsync("tenant", "run", saved.Revision, ct);
            var prior = lease.Run.Invocations[id].Control["workflow"]!.AsObject();
            prior.Remove("rootDefinitionHash");
            prior["document"] = JsonSerializer.SerializeToNode(Compile(LocalCall).Document.Source, WorkflowRunJsonContext.Default.WorkflowDocument);
            await lease.SaveAsync(ct);
        }
        var result = await ResumeLocalCallAsync(store, effects);
        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal("original", Assert.Single(effects.Values));
    }

    [Fact]
    public async Task LocalResolverReturningAnotherDocumentRetainsItsSameNamedTarget()
    {
        var external = Compile(LocalCall.Replace("value: original", "value: external", StringComparison.Ordinal));
        var (store, effects, saved, id) = await StopAfterLocalResolutionAsync(new PinnedCallResolver(external.Document.Workflows["child"]));
        var record = saved.Invocations[id].Control["workflow"]!.AsObject();
        Assert.NotNull(record["document"]);
        Assert.False(record.ContainsKey("rootDefinitionHash"));
        var result = await ResumeLocalCallAsync(store, effects);
        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal("external", Assert.Single(effects.Values));
    }

    [Theory]
    [InlineData("rootDefinitionHash", "wrong-definition")]
    [InlineData("workflowKey", "unknown-child")]
    public async Task InvalidRootReferenceFailsBeforeAnyChildEffect(string field, string value)
    {
        var ct = TestContext.Current.CancellationToken;
        var (store, effects, saved, id) = await StopAfterLocalResolutionAsync();
        await using (var lease = await store.AcquireAsync("tenant", "run", saved.Revision, ct))
        {
            lease.Run.Invocations[id].Control["workflow"]![field] = value;
            await lease.SaveAsync(ct);
        }
        var result = await ResumeLocalCallAsync(store, effects);
        Assert.False(result.Success);
        Assert.Empty(effects.Values);
        Assert.Contains("recorded", result.Error!.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<(InMemoryWorkflowRunStore Store, Effect Effects, WorkflowRun Saved, string CallId)> StopAfterLocalResolutionAsync(IWorkflowCallResolver? resolver = null)
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new InMemoryWorkflowRunStore();
        var effects = new Effect();
        var fault = new FaultStore(store, run => run.Invocations.Values.Any(i => i.Control.ContainsKey("workflow")), true);
        var engine = Engine(fault, effects);
        if (resolver is not null) engine.WorkflowCallResolver = resolver;
        await Assert.ThrowsAsync<IOException>(() => engine.ExecuteAsync(Compile(LocalCall), null, ct));
        var saved = (await store.ReadAsync("tenant", "run", ct))!;
        var call = Assert.Single(saved.Invocations.Values, i => i.StepType == "workflow.call");
        return (store, effects, saved, call.Id);
    }

    private static async Task<RunResult> ResumeLocalCallAsync(InMemoryWorkflowRunStore store, Effect effects)
    {
        var ct = TestContext.Current.CancellationToken;
        var saved = (await store.ReadAsync("tenant", "run", ct))!;
        var engine = Engine(store, effects);
        engine.WorkflowCallResolver = new PinnedCallResolver(null);
        return await engine.ResumeAsync("tenant", "run", saved.Revision, Compile(LocalCall), ct);
    }

    private sealed class PinnedCallResolver(CompiledWorkflow? target) : IWorkflowCallResolver
    {
        public Task<WorkflowCallResolution> ResolveAsync(WorkflowCallResolutionContext context, CancellationToken ct)
        {
            Assert.NotNull(target);
            return Task.FromResult(new WorkflowCallResolution { Workflow = target, WorkflowName = target.Name, CallStackKey = "custom:child" });
        }
    }
}
