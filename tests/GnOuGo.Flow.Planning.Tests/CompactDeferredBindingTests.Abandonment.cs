using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed partial class CompactDeferredBindingTests
{
    internal sealed class RejectInference : ILLMClient
    {
        internal int Calls;
        public Task<LLMResponse> CallAsync(LLMRequest request, CancellationToken ct)
        {
            Calls++;
            throw new InvalidOperationException("This qualification has no inference provider.");
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task AdaptivePopulatedAbandonmentRequiresUnchangedCompleteDiscovery(bool complete, bool changed)
    {
        var (state, _) = Ready(false);
        var guard = new RejectInference();
        var runtime = new TestRuntime(new() { LLMClient = guard, McpClientFactory = new InMemoryMcpClientFactory() });
        var op = Contract();
        AddContract(state, op);
        state.Discovery.Pages.Add(new("source", null, [new(op.Id, "source", op.Method!, op.Description, op.StepType,
            op.EffectKind, op.Version, Operation: TaskOperations.Describe(op))], null, Query: Objective)
            { SnapshotVersion = "snapshot", SourceCapabilityCount = complete ? 1 : 2 });
        runtime.Respond = (request, _) => Wire(request, SelectKnown(state, null));
        state = PlannerFixture.Clone(await Advance(state, runtime));
        Assert.Empty(state.Diagnostics);
        runtime.Respond = (request, _) => Wire(request, new() { ["reselectStep"] = new JsonObject
            { ["reason"] = "The search did not produce an alternative.", ["disposition"] = "abandon", ["prerequisite"] = null } });
        state = PlannerFixture.Clone(await Advance(state, runtime));
        Assert.Empty(state.Diagnostics);
        Assert.Null(state.Construction!.Compact!.CurrentStep);
        if (changed) state.Discovery.Sources.Add(new("alternative", "Another directory."));
        runtime.Respond = (request, _) =>
        {
            var choice = Wire(request, SelectKnown(state, "operation", op.Id));
            var search = choice.Json!.DeepClone();
            search["step"]!["kind"] = null;
            search["step"]!.AsObject().Remove("operationIds");
            Assert.Equal(complete && !changed, PlanningContractValidation.ValidateInstanceFindings(search, request.StructuredOutputSchema!).Count > 0);
            return choice;
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal([op.Id], state.Construction!.Compact!.CurrentStep!.OperationIds);
        Assert.True(state.Construction.Compact.CurrentStep.DiscoveryComplete);
        Assert.Equal(3, state.ModelCalls);
        Assert.Equal(0, guard.Calls);
    }
}
