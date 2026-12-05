using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Planning.Examples;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class IndexedProjectionCompilationTests(Xunit.ITestOutputHelper output)
{
    private static TaskValue Ref(string id, string port) => ProductTransformationPlan.Ref(id, port);
    private static TaskPlan Plan(bool parallel, bool wrapper = true) => new()
    {
        Inputs = [new() { Name = "observations", Type = LookupCompilationTests.ArrayOf(ProductTransformationPlan.Obj(
            ("label", new() { Nullable = true }), ("children", LookupCompilationTests.ArrayOf(new() { Nullable = true })))) }],
        Root = new() { Tasks = [new() { Id = "identify", Kind = "foreach", Objective = "Retain original positions and observations", MaxItems = 2000,
            Parallel = parallel, Items = LookupCompilationTests.Input("observations"), Body = new()
            {
                Tasks = wrapper ? [new() { Id = "assemble", Kind = "value", Objective = "Attach position", Outputs = [new("row", Row())] }] : [],
                Outputs = [new("rows", wrapper ? Ref("assemble", "row") : Row())]
            } }], Outputs = [new("records", Ref("identify", "rows"))] }
    };
    private static TaskValue Row() => new() { Kind = "object", Members = [new("identity", new() { Kind = "index" }), new("original", new() { Kind = "item" })] };
    private static JsonArray Records(int count) => new(Enumerable.Range(0, count).Select(i => (JsonNode)new JsonObject
        { ["label"] = i % 2 == 0 ? null : "duplicate", ["children"] = new JsonArray("same", null, "same") }).ToArray());
    private static async Task<(string Yaml, TaskCompilation Compilation)> Compile(TaskPlan plan)
    {
        var catalog = await new WorkflowPlanningRuntime(new(), (_, _) => Task.CompletedTask).DiscoverAsync(
            new() { Policy = new() { RequireExternalConfirmation = false } }, PlannerFixture.Ct);
        var request = new PlanningRequest();
        var compiled = new TaskPlanCompiler().Compile(plan, catalog, request);
        Assert.Empty(compiled.Diagnostics); Assert.Empty(PlanningExecutableValidation.Validate(compiled.Graph!, catalog));
        var before = JsonSerializer.Serialize(compiled.Graph, PlanningJsonContext.Default.PlanningGraph);
        var yaml = new PlanningGraphCompiler().Compile(compiled.Graph!, catalog);
        Assert.Equal(before, JsonSerializer.Serialize(compiled.Graph, PlanningJsonContext.Default.PlanningGraph));
        Assert.DoesNotContain("checkedMapping", before);
        return (yaml, compiled);
    }

    [Theory]
    [InlineData(false, true, 1602)]
    [InlineData(true, true, 1602)]
    [InlineData(false, false, 1602)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 2)]
    public async Task OriginalIndicesFuseWithoutPerRecordInvocations(bool parallel, bool wrapper, int count)
    {
        var plan = Plan(parallel, wrapper); var (yaml, _) = await Compile(plan);
        Assert.DoesNotContain("loop.", yaml); Assert.DoesNotContain("workflow.call", yaml);
        Assert.DoesNotContain("mapping.dynamic", yaml); Assert.DoesNotContain("llm.call", yaml);
        var records = Records(count); var original = records.ToJsonString(); var store = new InMemoryWorkflowRunStore();
        var engine = new WorkflowEngine { RunStore = store, Limits = new() { TenantId = "test", RunId = "index" } };
        Assert.Equal(1000, engine.Limits.MaxLoopIterations);
        var result = await LookupCompilationTests.Execute(yaml, new() { ["observations"] = records }, engine);
        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(original, records.ToJsonString());
        var rows = result.Outputs!["records"]!.AsArray(); Assert.Equal(count, rows.Count);
        for (var i = 0; i < count; i++)
        { Assert.Equal(i, rows[i]!["identity"]!.GetValue<int>()); Assert.True(JsonNode.DeepEquals(records[i], rows[i]!["original"])); }
        var run = (await store.ReadAsync("test", "index", PlannerFixture.Ct))!;
        Assert.All(run.Invocations.Values, i => Assert.Equal("set", i.StepType)); Assert.True(run.Invocations.Count < 12);
        Assert.Equal(0, run.FinalizationStepsStarted);
        output.WriteLine($"items={count}; parallel={parallel}; YAML={Encoding.UTF8.GetByteCount(yaml)}; invocations={run.Invocations.Count}; journal={JsonSerializer.Serialize(run, WorkflowRunJsonContext.Default.WorkflowRun).Length}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EntryGuardsAndPerItemGuardsKeepTheirSemantics(bool perItem)
    {
        var plan = Plan(false); plan.Inputs.Add(new() { Name = "complete", Type = new() { Kind = "boolean" } });
        if (perItem) plan.Root.Tasks[0].Body!.Tasks[0].Requires = LookupCompilationTests.Input("complete");
        else plan.Root.Tasks[0].Requires = LookupCompilationTests.Input("complete");
        var (yaml, _) = await Compile(plan);
        Assert.Equal(perItem, yaml.Contains("loop.sequential", StringComparison.Ordinal));
        foreach (var complete in new[] { false, true })
        {
            var result = await LookupCompilationTests.Execute(yaml, new() { ["observations"] = Records(3), ["complete"] = complete }, new());
            Assert.Equal(complete, result.Success); if (!complete) Assert.Null(result.Outputs);
        }
    }

    [Fact]
    public async Task ScopedCapturedValuesAndRepeatedLookupKeepOriginalIdentities()
    {
        var plan = Plan(true); plan.Inputs.Add(new() { Name = "shared", Type = new() { Nullable = true } });
        plan.Root.Tasks[0].Body!.Tasks[0].Outputs[0].Value.Members.Add(new("context", LookupCompilationTests.Input("shared")));
        var inner = plan.Root;
        plan.Root = new() { Tasks = [new() { Id = "scope", Kind = "sequence", Objective = "Preserve scope", Body = inner },
            new() { Id = "resolve", Kind = "value", Objective = "Reconnect identities in selected order", Outputs = [new("selected",
                LookupCompilationTests.Lookup(Ref("scope", "records"), new() { Kind = "array", Items = [new() { Kind = "number", Number = 2 }, new() { Kind = "number", Number = 0 }, new() { Kind = "number", Number = 2 }] }, "identity"))] }],
            Outputs = [new("records", Ref("resolve", "selected"))] };
        var (yaml, _) = await Compile(plan);
        var result = await LookupCompilationTests.Execute(yaml, new() { ["observations"] = Records(3), ["shared"] = null }, new());
        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(new[] { 2, 0, 2 }, result.Outputs!["records"]!.AsArray().Select(r => r!["identity"]!.GetValue<int>()));
        Assert.All(result.Outputs["records"]!.AsArray(), r => Assert.True(r!.AsObject().ContainsKey("context") && r["context"] is null));
    }

    [Fact]
    public async Task CollectionAndExpressionBoundsRemainEnforcedWithoutPublication()
    {
        var plan = Plan(false); plan.Root.Tasks[0].MaxItems = 2;
        var (yaml, _) = await Compile(plan);
        var result = await LookupCompilationTests.Execute(yaml, new() { ["observations"] = Records(3) }, new());
        Assert.False(result.Success); Assert.Null(result.Outputs);
        (yaml, _) = await Compile(Plan(false));
        result = await LookupCompilationTests.Execute(yaml, new() { ["observations"] = Records(30) }, new() { Limits = new() { MaxExpressionStatements = 20 } });
        Assert.False(result.Success); Assert.Null(result.Outputs);
    }

}
