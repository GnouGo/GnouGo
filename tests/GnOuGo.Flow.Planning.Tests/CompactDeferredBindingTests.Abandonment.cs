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
    [InlineData("link", false, 5)]
    [InlineData("source", true, 5)]
    [InlineData("alternate", true, 10)]
    public Task ConvergencePopulatedSearchAfterDirectoryReads(string prefix, bool reverse, int count) =>
        SearchAfterAbandonment(prefix, reverse, count, readAnotherPage: false);

    [Fact]
    public Task ANewOperationDirectoryCursorDoesNotUndoExhaustion() =>
        SearchAfterAbandonment("resource", false, 10, readAnotherPage: true);

    private static async Task SearchAfterAbandonment(string prefix, bool reverse, int count, bool readAnotherPage)
    {
        var (state, _) = Ready(false);
        var guard = new RejectInference();
        var runtime = new TestRuntime(new() { LLMClient = guard, McpClientFactory = new InMemoryMcpClientFactory() });
        var entries = new List<CapabilitySummary>();
        foreach (var i in Enumerable.Range(0, count).Select(n => reverse ? count - 1 - n : n))
        {
            var op = Contract();
            op.Id = op.Method = $"{prefix}_{i}";
            AddContract(state, op);
            entries.Add(new(op.Id, "source", op.Method, op.Description, op.StepType, op.EffectKind, op.Version,
                Operation: TaskOperations.Describe(op)));
        }
        state.Discovery.Pages.Add(new("source", null, entries, null, Query: Objective)
            { SnapshotVersion = "snapshot", SourceCapabilityCount = entries.Count });
        var before = PlanningConstruction.Hash(state.Plan);
        var page = PlanningCompactConstruction.ImplementationContext(state)["knownOperations"]!["next"]!.ToString();
        runtime.Respond = (request, _) => Wire(request, SelectKnown(state, null));
        state = PlannerFixture.Clone(await Advance(state, runtime));
        Assert.Empty(state.Diagnostics);
        runtime.Respond = (request, _) => Wire(request, new() { ["reselectStep"] = new JsonObject
            { ["reason"] = "No different interface was found.", ["disposition"] = "abandon", ["prerequisite"] = null } });
        state = PlannerFixture.Clone(await Advance(state, runtime));
        Assert.Empty(state.Diagnostics);
        var target = prefix + "_4";
        var view = OriginalContext(PlanningCompactConstruction.ImplementationRequest(state));
        Assert.Contains(PlanningCompactConstruction.ImplementationDecision(state, view).Operations, operation => operation.Id == target);
        Assert.Null(state.Construction!.InspectedEvidenceWindow);
        if (readAnotherPage)
        {
            var next = view["evidence"]![page]!["next"]!.ToString();
            Assert.NotEqual(page, next);
            runtime.Respond = (request, purpose) => OriginalEvidence(request, purpose, next);
            state = PlannerFixture.Clone(await Advance(state, runtime));
            Assert.Empty(state.Diagnostics);
            Assert.Contains(next, state.Construction!.InspectedEvidenceWindow!);
            target = prefix + "_9";
        }
        Assert.Equal(before, PlanningConstruction.Hash(state.Plan));
        runtime.Respond = (request, _) =>
        {
            var choice = Wire(request, SelectKnown(state, "operation", target));
            var search = choice.Json!.DeepClone();
            search["step"]!["kind"] = null;
            search["step"]!.AsObject().Remove("operationIds");
            Assert.NotEmpty(PlanningContractValidation.ValidateInstanceFindings(search, request.StructuredOutputSchema!));
            return choice;
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Single(state.Construction!.Compact!.CurrentStep!.OperationIds);
        Assert.Empty(state.Construction.Checkpoints);
        Assert.Empty(state.Plan!.Root.Outputs);
        Assert.Equal([target], state.Construction.Compact.CurrentStep.OperationIds);
        Assert.Equal(readAnotherPage ? 4 : 3, state.ModelCalls);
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
        TestRuntime.Observe(state);
    }
}
