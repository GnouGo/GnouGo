using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class BusinessProjectionPredicateTests
{
    [Fact]
    public async Task ReviewExplainsTheRuntimeAssertionForADirectBooleanOutput()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var candidate = state.Construction!.Candidate!;
        var plan = candidate.Plan;
        plan.Inputs.Add(new() { Name = "valid", Type = new() { Kind = "boolean" } });
        var task = Assert.Single(plan.Root.Tasks);
        task.Requires = new() { Kind = "output", Source = "observe", Port = "valid" };
        plan.Root.Tasks.Insert(0, new() { Id = "observe", Kind = "value", Objective = "Read the validation result.",
            Outputs = [new("valid", LookupCompilationTests.Input("valid"))] });
        plan.Root.Outputs = [new("result", new() { Kind = "output", Source = task.Id, Port = "result" })];
        candidate.Hash = PlanningConstruction.Hash(plan);

        var engine = new WorkflowEngine();
        var yaml = await LookupCompilationTests.Compile(plan, engine);
        var accepted = await LookupCompilationTests.Execute(yaml, new() { ["x"] = 3, ["valid"] = true }, engine);
        Assert.True(accepted.Success, accepted.Error?.Message);
        Assert.Equal("6", accepted.Outputs!["result"]!.ToString());
        var rejected = await LookupCompilationTests.Execute(yaml, new() { ["x"] = 3, ["valid"] = false }, engine);
        Assert.False(rejected.Success);
        Assert.Equal("INPUT_VALIDATION", rejected.Error?.Code);
        foreach (var global in new[] { false, true })
        {
            var (_, request) = HybridWorkflowPlanner.CreateConstructionReviewRequest(BusinessReviewProtocolTests.Clone(state), global);
            var context = JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf("\n{", StringComparison.Ordinal) + 1)..])!;
            var action = Assert.Single(context["actions"]!.AsArray(), row => row?["requires"] is not null)!;
            Assert.Equal("output", action["requires"]!["kind"]!.ToString());
            Assert.Equal("valid", action["requires"]!["port"]!.ToString());
            Assert.Contains("requires asserts true", request.Prompt, StringComparison.Ordinal);
            Assert.DoesNotContain("validation uses predicates", request.Prompt, StringComparison.Ordinal);
        }
        Assert.Equal(candidate.Hash, PlanningConstruction.Hash(plan));
    }

    [Theory]
    [InlineData("and", false)]
    [InlineData("and", true)]
    [InlineData("or", false)]
    [InlineData("or", true)]
    public async Task ReviewShowsTheOperandOrderThatControlsWhetherTheCheckedReadRuns(string operation, bool readFirst)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var candidate = state.Construction!.Candidate!;
        var rows = LookupCompilationTests.Input("rows");
        var position = LookupCompilationTests.Input("position");
        var length = new TaskValue { Kind = "array_length", Items = [rows] };
        var zero = new TaskValue { Kind = "number", Number = 0 };
        var range = operation == "and"
            ? Predicate("and", Predicate("greater_equal", position, zero), Predicate("less", position, length))
            : Predicate("or", Predicate("less", position, zero), Predicate("greater_equal", position, length));
        var read = Predicate("equal", new() { Kind = "at_index", Items = [rows, position] }, new() { Kind = "string", Text = "match" });
        var plan = candidate.Plan;
        plan.Inputs = [new() { Name = "position", Type = new() { Kind = "integer" } },
            new() { Name = "rows", Type = LookupCompilationTests.ArrayOf(new() { Kind = "string" }) }];
        plan.Root.Tasks.Single().Outputs = [new("result", readFirst ? Predicate(operation, read, range) : Predicate(operation, range, read))];
        plan.Root.Outputs = [new("result", new() { Kind = "output", Source = "compute", Port = "result" })];
        candidate.Hash = PlanningConstruction.Hash(plan);

        var engine = new WorkflowEngine();
        var yaml = await LookupCompilationTests.Compile(plan, engine);
        foreach (var index in new[] { -1, 0, 1 })
        {
            var result = await LookupCompilationTests.Execute(yaml, new() { ["position"] = index, ["rows"] = new JsonArray("match") }, engine);
            if (readFirst && index != 0) Assert.Equal("CONTRACT_UNSATISFIED", result.Error?.Code);
            else
            {
                Assert.True(result.Success, result.Error?.Message);
                Assert.Equal(index == 0 || operation == "or", (bool?)result.Outputs!["result"]);
            }
        }

        foreach (var global in new[] { false, true })
        {
            var (_, draft) = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, global);
            var request = PlanningModelCalls.PrepareRequest(state, global ? PlanningConstruction.GlobalPurpose : PlanningConstruction.LocalPurpose,
                draft.Prompt, draft.StructuredOutputSchema!.AsObject(), state.Construction.Limits.ReviewOutputTokens);
            var context = JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf("\n{", StringComparison.Ordinal) + 1)..])!;
            var action = Assert.Single(context["actions"]!.AsArray(), task => (string?)task!["kind"] == "value")!;
            var value = action["outputs"]![0]!["value"]!;
            Assert.Equal(operation, (string?)value["predicate"]);
            var operands = value["items"]!.AsArray();
            var indexed = operands[readFirst ? 0 : 1]!["items"]![0]!;
            var count = operands[readFirst ? 1 : 0]!["items"]![1]!["items"]![1]!;
            Assert.Equal("at_index", (string?)indexed["kind"]);
            Assert.Equal("array_length", (string?)count["kind"]);
            Assert.Contains("left to right", request.Prompt, StringComparison.Ordinal);
            Assert.Contains("short-circuit", request.Prompt, StringComparison.Ordinal);
            Assert.Equal(["items", "kind"], indexed.AsObject().Select(pair => pair.Key).Order());
            Assert.Equal(["items", "kind"], count.AsObject().Select(pair => pair.Key).Order());
        }
    }

    private static TaskValue Predicate(string operation, TaskValue left, TaskValue right) =>
        new() { Kind = "predicate", Predicate = operation, Items = [left, right] };
}
