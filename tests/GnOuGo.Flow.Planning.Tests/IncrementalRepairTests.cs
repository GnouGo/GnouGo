using System.Text.Json;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class IncrementalRepairTests
{
    [Fact]
    public void RevalidatingAnOrderEdgeDoesNotProveAChangedValue()
    {
        var plan = new TaskPlan();
        plan.Root.Tasks.AddRange([
            Value("source"), Value("left", "source"), Value("right", "source"),
            new() { Id = "write", Kind = "operation", Operation = "store", DependsOn = ["left"],
                Inputs = [new("file", Output("right"))], Requires = new() { Kind = "present", Source = "source" } },
            new() { Id = "notify", Kind = "operation", Operation = "store", DependsOn = ["write"] },
            Value("independent")]);
        var catalog = new PlanningCatalog { Capabilities = [new() { Id = "store", EffectKind = "write",
            InputSchema = new() { ["properties"] = new System.Text.Json.Nodes.JsonObject
                { ["file"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string" } } },
            ArtifactContract = new(1, [], [new("workspace.file", "/file", true)]) }] };
        var graph = new TaskPlanDependencies(new TaskPlanSymbols(plan), catalog);
        Assert.Equal(TaskDependency.Order | TaskDependency.Effect, graph.Consumers("left").Single().Value);
        Assert.Equal(TaskDependency.Data | TaskDependency.Resource, graph.Consumers("right").Single().Value);
        Assert.Equal(TaskDependency.Control, graph.Consumers("source").Single(pair => pair.Key == "write").Value);
        Assert.Equal(["left", "notify", "right", "source", "write"], graph.Impact(["source"]).Affected.Order(StringComparer.Ordinal));
        Assert.Equal(["left"], graph.Impact(["left"], includeOrder: false).Affected);
        Assert.Equal(["right", "write"], graph.Impact(["right"], includeOrder: false).Affected.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AChildReopensItsOwnersWithoutRemovingSiblingBranches()
    {
        var loop = new PlanTask { Id = "loop", Kind = "foreach", Body = new() { Tasks = [Value("inside")] } };
        var branch = new PlanTask { Id = "choose", Kind = "conditional",
            Body = new() { Tasks = [loop] }, Otherwise = new() { Tasks = [Value("sibling")] } };
        var plan = new TaskPlan { Groups = [new() { Id = "work", Body = new() { Tasks = [branch] } }],
            Root = new() { Tasks = [new() { Id = "use", Kind = "call", Group = "work" }, Value("end", "use")] } };
        var graph = new TaskPlanDependencies(new TaskPlanSymbols(plan));
        var (affected, unavailable) = graph.Impact(["inside"]);
        Assert.Equal(["end", "inside", "use"], affected.Order(StringComparer.Ordinal));
        Assert.Equal(["choose", "end", "inside", "loop", "use"], unavailable.Order(StringComparer.Ordinal));
        Assert.Contains("sibling", graph.Impact(["choose"]).Affected);
    }

    [Fact]
    public void ImpactMatchesReachabilityAcrossFanInFanOutAndRestarts()
    {
        var random = new Random(819);
        for (var trial = 0; trial < 32; trial++)
        {
            var plan = new TaskPlan();
            for (var i = 0; i < 24; i++)
            {
                var task = Value("t" + i);
                foreach (var previous in plan.Root.Tasks.Where(_ => random.Next(5) == 0))
                    task.DependsOn.Add(previous.Id);
                plan.Root.Tasks.Add(task);
            }
            var seeds = new[] { "t" + random.Next(8), "t" + random.Next(16) };
            var expected = seeds.ToHashSet(StringComparer.Ordinal);
            foreach (var task in plan.Root.Tasks)
                if (task.DependsOn.Any(expected.Contains)) expected.Add(task.Id);
            var restored = PlanningConstruction.Clone(plan);
            restored.Root.Tasks.Reverse();
            var graph = new TaskPlanDependencies(new TaskPlanSymbols(restored));
            Assert.True(expected.SetEquals(graph.Impact(seeds).Affected));
            Assert.True(expected.SetEquals(graph.Impact(expected).Affected));
            Assert.True(expected.SetEquals(new TaskPlanDependencies(new TaskPlanSymbols(plan)).Impact(seeds.Reverse()).Affected));
        }
    }

    [Fact]
    public async Task RejectedBehaviorSurvivesFreshLabelsAlternationAndRestart()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        PlanningConstructionCandidate Candidate(string id, string argument, bool cleanup = false)
        {
            var task = new PlanTask { Id = id, Objective = "label " + id, Operation = "send",
                Inputs = [new("text", new() { Kind = "string", Text = argument })] };
            var plan = new TaskPlan();
            (cleanup ? plan.Root.Always : plan.Root.Tasks).AddRange([task, Value("consumer_" + id, id)]);
            return new() { BaseHash = PlanningConstruction.Hash(state.Plan), Plan = plan, Hash = PlanningConstruction.Hash(plan),
                Extension = new() { Scope = "/root" }, TaskIds = [id, "consumer_" + id] };
        }
        PlanningConstruction.RecordRejection(state, Candidate("a", "one"));
        PlanningConstruction.RecordRejection(state, Candidate("b", "two"));
        var restored = BusinessReviewProtocolTests.Clone(state);
        var before = JsonSerializer.Serialize(restored, PlanningJsonContext.Default.PlanningSession);
        Assert.True(PlanningConstruction.PreviouslyRejected(restored, Candidate("c", "one")));
        Assert.False(PlanningConstruction.PreviouslyRejected(restored, Candidate("c", "three")));
        Assert.False(PlanningConstruction.PreviouslyRejected(restored, Candidate("c", "one", cleanup: true)));
        Assert.Equal(before, JsonSerializer.Serialize(restored, PlanningJsonContext.Default.PlanningSession));
    }

    private static TaskValue Output(string id) => new() { Kind = "output", Source = id, Port = "result" };
    private static PlanTask Value(string id, string? source = null) => new() { Id = id, Kind = "value",
        Outputs = [new("result", source is null ? new() { Kind = "string", Text = "ok" } : Output(source))] };
}
