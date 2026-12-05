using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class CompactProjectionCompilationTests
{
    private static TaskValue Ref(string id, string port) => new() { Kind = "output", Source = id, Port = port };
    private static TaskPlan Plan(bool parallel) => new()
    {
        Inputs = [new() { Name = "observations", Type = new() { Kind = "array", Items = new() { Kind = "object", Fields =
            [new() { Name = "label", Type = new() { Nullable = true } }, new() { Name = "amount", Type = new() { Kind = "number" } },
             new() { Name = "children", Type = new() { Kind = "array", Items = new() { Nullable = true } } }] } } }],
        Root = new() { Tasks = [new() { Id = "project", Kind = "foreach", Objective = "Retain exact records and original positions", Parallel = parallel,
            MaxItems = 2000, Items = new() { Kind = "input", Source = "observations" }, Body = new() { Outputs =
                [new("records", new() { Kind = "item" }), new("positions", new() { Kind = "index" })] } }],
            Outputs = [new("records", Ref("project", "records")), new("positions", Ref("project", "positions"))] }
    };
    private static JsonArray Records(int count) => new(Enumerable.Range(0, count).Select(i => JsonNode.Parse(
        "{\"label\":" + (i % 2 == 0 ? "null" : JsonSerializer.Serialize("same ` ${literal} \\ é " + new string('z', 700))) +
        ",\"amount\":9007199254740993.00,\"children\":[\"duplicate\",null,\"duplicate\"]}")).ToArray());
    private static async Task<(PlanningCatalog Catalog, TaskCompilation Compilation)> Compile(TaskPlan plan)
    {
        var catalog = await TaskPlanCompilerTests.Catalog(new(new(), (_, _) => Task.CompletedTask));
        var compilation = new TaskPlanCompiler().Compile(plan, catalog, new PlanningRequest());
        Assert.Empty(compilation.Diagnostics); return (catalog, compilation);
    }
    private static string Yaml(PlanningGraph graph, PlanningCatalog catalog) => new PlanningGraphCompiler()
        .Compile(graph, catalog, "projection");

    [Theory]
    [InlineData(0)] [InlineData(3)] [InlineData(1602)]
    public async Task UnwrapsSinglePropertyLiteralsWithoutDroppingProjectionContracts(int count)
    {
        var (catalog, compilation) = await Compile(Plan(false)); var graph = compilation.Graph!;
        var yaml = Yaml(graph, catalog);
        Assert.Contains("expression_contracts:", yaml);

        var result = await new WorkflowEngine().ExecuteAsync(new WorkflowCompiler().Compile(WorkflowParser.Parse(yaml)).Workflows["main"],
            new JsonObject { ["observations"] = Records(count) }, PlannerFixture.Ct);
        Assert.True(result.Success, result.Error?.Message);

        Assert.Equal(Enumerable.Range(0, count), result.Outputs!["positions"]!.AsArray().Select(n => n!.GetValue<int>()));
    }



    [Theory]
    [InlineData("nominal")]
    [InlineData("alternate")]
    public async Task GuardedNullableCaptureKeepsItsCheckedExportBoundary(string variant)
    {
        var sample = new GnOuGo.Planning.Examples.PlanningBenchmarkCases.Environment("nullable_defaults", variant);
        var engine = new WorkflowEngine { McpClientFactory = sample.Factory() };
        var runtime = new WorkflowPlanningRuntime(engine, (_, _) => Task.CompletedTask);
        var catalog = await TaskPlanCompilerTests.Catalog(runtime);
        var plan = GnOuGo.Planning.Examples.PlanningCorpus.Tasks("nullable_defaults", catalog);
        var compilation = new TaskPlanCompiler().Compile(plan, catalog, new PlanningRequest());
        Assert.Empty(compilation.Diagnostics);

        var yaml = Yaml(compilation.Graph!, catalog);
        Assert.Empty(await runtime.ValidateAsync(new(yaml, new(), catalog,
            PlanningGraphCompiler.CapabilityBindings(compilation.Graph!)), PlannerFixture.Ct));
        var observed = new GnOuGo.Planning.Examples.PlanningBenchmarkCases.Environment("nullable_defaults", variant);
        var result = await LookupCompilationTests.Execute(yaml,
            GnOuGo.Planning.Examples.PlanningBenchmarkCases.Inputs("nullable_defaults", variant),
            new() { McpClientFactory = observed.Factory() });
        Assert.True(observed.Verify(result), result.Error?.Message);


    }

    [Theory]
    [InlineData(false, 0, false)] [InlineData(false, 3, false)] [InlineData(true, 3, false)] [InlineData(false, 1602, false)]
    [InlineData(false, 1602, true)] [InlineData(false, 0, true)]
    public async Task DeclaredProjectionPortsAvoidUnobservedCallEnvelopes(bool parallel, int count, bool single)
    {
        var plan = Plan(parallel);
        if (single) { plan.Root.Tasks[0].Body!.Outputs.RemoveAt(1); plan.Root.Outputs.RemoveAt(1); }
        var (catalog, compilation) = await Compile(plan); var graph = compilation.Graph!;
        var saved = JsonSerializer.Serialize(graph, PlanningJsonContext.Default.PlanningGraph);
        var yaml = Yaml(graph, catalog);
        Assert.Equal(saved, JsonSerializer.Serialize(graph, PlanningJsonContext.Default.PlanningGraph));
        Assert.Equal(yaml, Yaml(graph, catalog));

        Assert.DoesNotContain(WorkflowParser.Parse(yaml).Workflows["main"].Steps, step => step.Type == "call");
        Assert.DoesNotContain("checkedMapping(", yaml); Assert.Contains("expression_contracts:", yaml);
        if (!single) Assert.Contains("(item, index)", yaml); Assert.DoesNotContain("(item,\n", yaml);
        var input = new JsonObject { ["observations"] = Records(count) }; var original = input.ToJsonString();
        var document = new WorkflowCompiler().Compile(WorkflowParser.Parse(yaml));
        var store = new InMemoryWorkflowRunStore(); var engine = new WorkflowEngine { RunStore = store, Limits = new() { TenantId = "test", RunId = "projection" } };

        var result = await engine.ExecuteAsync(document.Workflows["main"], input, PlannerFixture.Ct);

        Assert.True(result.Success, result.Error?.Message); Assert.Equal(original, input.ToJsonString());
        Assert.Equal(input["observations"]!.ToJsonString(), result.Outputs!["records"]!.ToJsonString());
        if (!single) Assert.Equal(Enumerable.Range(0, count), result.Outputs["positions"]!.AsArray().Select(n => n!.GetValue<int>()));

        var run = (await store.ReadAsync("test", "projection", PlannerFixture.Ct))!;

        Assert.All(run.Invocations.Values, r => Assert.Equal("set", r.StepType));
        Assert.True((await engine.ResumeAsync("test", "projection", run.Revision, document.Workflows["main"], PlannerFixture.Ct)).Success);

    }

    [Theory]
    [InlineData("whole")] [InlineData("presence")]
    public async Task ObservableLoopEnvelopesRemainIntact(string observation)
    {
        var (catalog, compilation) = await Compile(Plan(false)); var graph = compilation.Graph!; var main = graph.Workflows.Single(w => w.Key == graph.Entrypoint);
        var loop = PlanningGraphCompiler.Enumerate(main.Steps).Single(n => n.InternalRole == "typed_index_projection");
        main.Outputs.Clear();
        main.Outputs.Add(new() { Name = "observed", Value = new() { Kind = observation == "whole" ? "output" : "present", Source = loop.Key }, Schema = observation == "whole" ? new() { Contract = JsonNode.Parse("""{"type":"object","properties":{"results":{"type":"array","items":{"x-gnougo-opaque":true}},"count":{"type":"integer"}},"required":["results","count"]}""")!.AsObject() } : new() { Type = "boolean" } });
        var current = await LookupCompilationTests.Execute(Yaml(graph, catalog), new() { ["observations"] = Records(3) }, new());
        Assert.True(current.Success, current.Error?.Message);
        if (observation == "presence") Assert.True(current.Outputs!["observed"]!.GetValue<bool>());
        if (observation == "whole") Assert.Contains("outputs", current.Outputs!.ToJsonString());
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task EntryChecksAndResourceLimitsStillFailAtomically(bool authorized)
    {
        var plan = Plan(false); plan.Inputs.Add(new() { Name = "authorized", Type = new() { Kind = "boolean" } });
        plan.Root.Tasks[0].Requires = new() { Kind = "input", Source = "authorized" };
        var (catalog, compilation) = await Compile(plan);
        var yaml = Yaml(compilation.Graph!, catalog);
        var result = await LookupCompilationTests.Execute(yaml, new() { ["observations"] = Records(2), ["authorized"] = authorized }, new());
        Assert.Equal(authorized, result.Success); if (!authorized) Assert.Null(result.Outputs);
        var limited = await LookupCompilationTests.Execute(yaml, new() { ["observations"] = Records(30), ["authorized"] = true },
            new() { Limits = new() { MaxExpressionStatements = 20 } });
        Assert.False(limited.Success); Assert.Null(limited.Outputs);
    }
}
