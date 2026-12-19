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
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task AdaptiveBaselineKeepsClosureBesideImplementationOnlyForUnchangedBoundWork(bool unchanged, bool bound)
    {
        var (state, _) = Ready(false);
        var guard = new RejectInference();
        var runtime = new TestRuntime(new() { LLMClient = guard, McpClientFactory = new InMemoryMcpClientFactory() });
        AddContract(state, Contract());
        state.Plan!.Root.Tasks.Add(new() { Id = "prior", Kind = "value", Objective = Objective,
            Outputs = [new("record", new() { Kind = "string", Text = "original" })] });
        var output = new TaskInput { Name = "result", Type = new() { Kind = "string" }, Required = true };
        state.Requirements!.Outputs = [output];
        state.Construction!.Compact!.Sources.Single(source => source.Kind == "requirement").Outputs = [output];
        if (bound) state.Plan.Root.Outputs.Add(new("result", new() { Kind = "output", Source = "prior", Port = "record" }));
        state.Request.Baseline = PlanningConstruction.Clone(state.Plan);
        if (!unchanged) state.Plan.Root.Tasks[0].Outputs[0].Value.Text = "revised";
        var before = PlanningConstruction.Hash(state.Plan);
        var offer = PlanningCompactConstruction.OfferContribution(state, null, PlanningCompactConstruction.ImplementationPurpose);
        Assert.Equal(unchanged && bound, OriginalContext(offer)["contributionScope"] is null);
        if (unchanged && bound)
        {
            runtime.Respond = (request, purpose) =>
            {
                Assert.Equal(PlanningCompactConstruction.ImplementationPurpose, purpose);
                Assert.True(ConstructionDecisionActions.OffersRootClose(request.StructuredOutputSchema!));
                var response = SelectKnown(state, "close");
                response["step"]!["outputNames"] = new JsonArray();
                response["step"]!["closeRequirementIds"] = new JsonArray("req_0");
                response["step"]!["closeScopes"] = new JsonArray("/root");
                return Wire(request, response);
            };
            state = await Advance(PlannerFixture.Clone(state), runtime);
            Assert.Empty(state.Diagnostics);
            Assert.Single(runtime.Calls);
            Assert.Null(state.ApprovedHash);
        }
        Assert.Equal(before, PlanningConstruction.Hash(state.Plan));
        Assert.Equal(0, guard.Calls);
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
