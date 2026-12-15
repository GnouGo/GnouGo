using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning.Tests;

public sealed partial class CompactDeferredBindingTests
{
    [Theory]
    [InlineData(121)]
    [InlineData(374)]
    [InlineData(380)]
    [InlineData(391)]
    [InlineData(1279)]
    [InlineData(4637)]
    [InlineData(7919)]
    [InlineData(104729)]
    public async Task RollbackAndRecoveryPreserveIndependentTypedScopesAndIssuedAuthority(int seed)
    {
        var random = new Random(seed);
        foreach (var kind in new[] { "sequence", "conditional", "foreach", "parallel" })
        {
            var (state, runtime) = ReadyKnown();
            state.Catalog!.Capabilities.Add(Contract());
            var permitted = random.Next(2) == 1;
            if (!permitted) state.Catalog.Policy.DeniedCapabilityIds.Add("read");
            var type = new[] { "string", "number", "boolean" }[random.Next(3)];
            state.Plan!.Inputs.Add(new() { Name = "supplied", Type = new() { Kind = type } });
            state.Requirements!.Inputs!.Add(state.Plan.Inputs[0]);
            var producer = Value("produce", new() { Kind = "input", Source = "supplied" });
            var dependent = Value("consume", new() { Kind = "output", Source = "produce", Port = "result" });
            var leaf = new TaskScope { Tasks = [producer, dependent] };
            var container = new PlanTask { Id = "route", Kind = kind, Objective = "Compute the requested value in its selected scope." };
            var branchIndex = random.Next(2);
            var childPath = "/tasks/route/body";
            if (kind == "parallel")
            {
                container.Branches = [new(), new()];
                container.Branches[branchIndex] = leaf;
                childPath = "/tasks/route/branches/" + branchIndex;
            }
            else
            {
                container.Body = leaf;
                if (kind == "conditional")
                {
                    container.Condition = new() { Kind = "boolean", Boolean = true };
                    container.Otherwise = new();
                    if (branchIndex == 1)
                    {
                        (container.Body, container.Otherwise) = (container.Otherwise, container.Body);
                        childPath = "/tasks/route/otherwise";
                    }
                }
                if (kind == "foreach") container.Items = new() { Kind = "array", Items = [new() { Kind = "number", Number = 1 }] };
            }
            var independent = Value("keep", new() { Kind = "number", Number = random.Next(100) });
            state.Plan.Root.Tasks = [independent, new() { Id = "outer", Kind = "sequence", Objective = "Keep the computation together.",
                Body = new() { Tasks = [container] } }];
            var construction = state.Construction!;
            construction.OpenScopes = ["/root", "/tasks/outer/body", childPath];
            construction.Checkpoints.Add(new() { Sequence = 1, TaskIds = ["keep"] });
            construction.Checkpoints.Add(new() { Sequence = 2, TaskIds = ["produce", "consume"], RequirementIds = ["req_0"] });
            var original = PlanningConstruction.Clone(state.Plan);
            var originalHash = PlanningConstruction.Hash(original);
            var originalBasis = PlanningCompactConstruction.DecisionBasis(state);
            Assert.Equal(["consume", "produce"], PlanningConstruction.RollbackImpact(state.Plan, "produce"));
            PlanningConstruction.Rollback(state, "produce", "Rebuild the typed producer and its dependent in their original branch.");
            Assert.Empty(construction.Checkpoints[0].InvalidatedTaskIds);
            Assert.Equal(["produce", "consume"], construction.Checkpoints[1].InvalidatedTaskIds);
            Assert.NotEqual(originalBasis, PlanningCompactConstruction.DecisionBasis(state));

            state = PlannerFixture.Clone(state);
            construction = state.Construction!;
            construction.ScopeCursor = construction.OpenScopes.IndexOf("/root");
            var request = PlanningCompactConstruction.ImplementationRequest(state);
            var page = OriginalContext(request);
            var decision = PlanningCompactConstruction.ImplementationDecision(state, page);
            Assert.Contains(childPath, decision.Scopes);
            Assert.Equal(permitted, decision.Operations.Any(operation => operation.Id == "read"));
            Assert.Equal(PlanningConstruction.Hash(state.Plan), decision.PlanHash);
            Assert.DoesNotContain(decision.Bindings.Values.SelectMany(binding => binding.Direct), binding => binding.Source is "produce" or "consume");
            Assert.Equal(originalHash, Assert.Single(construction.Invalidations).BeforeHash);
            runtime.Respond = (issued, _) =>
            {
                var response = SelectKnown(state, "value");
                response["step"]!["scope"] = childPath;
                return Wire(issued, response);
            };
            state = await Advance(state, runtime);
            Assert.Empty(state.Diagnostics);
            Assert.Equal(childPath, state.Construction!.Compact!.CurrentStep!.Scope);
            var candidate = PlanningConstruction.Apply(state, new() { Scope = childPath, Tasks = [producer, dependent],
                RequirementIds = ["req_0"], ContinueInScope = childPath });
            PlanningConstruction.PreserveAccepted(state, candidate.Plan);
            Assert.Equal(originalHash, PlanningConstruction.Hash(candidate.Plan));
            var changed = PlanningConstruction.Clone(candidate.Plan);
            changed.Root.Tasks[0].Outputs.Clear();
            Assert.Throws<PlanningResponseException>(() => PlanningConstruction.PreserveAccepted(state, changed));
        }
    }

    private static PlanTask Value(string id, TaskValue value) => new()
    {
        Id = id, Kind = "value", Objective = "Return the typed result.", Outputs = [new("result", value)]
    };
}
