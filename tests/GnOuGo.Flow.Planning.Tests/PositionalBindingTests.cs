using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Scripting;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Planning.Examples;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class PositionalBindingTests
{
    private static TaskValue At(TaskValue list, TaskValue index) => new() { Kind = "at_index", Items = [list, index] };

    [Theory]
    [InlineData("subtract", 1, true, false, true)]
    [InlineData("subtract", 1, true, true, true)]
    [InlineData("subtract", 0.5, true, true, false)]
    [InlineData("divide", 1, true, true, false)]
    [InlineData("subtract", 1, false, true, false)]
    public async Task AdjacentCandidatesUseACheckedIntegerPredecessor(string operation, double operand, bool current, bool compact, bool accepted)
    {
        var state = PlannerFixture.Session();
        state.Request.Options["compilation_profile"] = compact ? TaskPlanCompiler.CompactProfile : "compact-bindings-v2";
        if (!current) state.Request.Options.Remove("position_binding_profile");
        var engine = new WorkflowEngine();
        var catalog = await new WorkflowPlanningRuntime(engine, (_, _) => Task.CompletedTask).DiscoverAsync(state.Request, PlannerFixture.Ct);
        var positions = LookupCompilationTests.Input("positions");
        var index = new TaskValue { Kind = "index" };
        var previous = At(positions, new() { Kind = "arithmetic", Text = operation, Items = [index, new() { Kind = "number", Number = operand }] });
        var ordered = new TaskValue
        {
            Kind = "predicate", Predicate = "or", Items = [
                new() { Kind = "predicate", Predicate = "equal", Items = [index, new() { Kind = "number", Number = 0 }] },
                new() { Kind = "predicate", Predicate = "greater", Items = [new() { Kind = "item" }, previous] }
            ]
        };
        var plan = new TaskPlan
        {
            Inputs = [new() { Name = "positions", Type = LookupCompilationTests.ArrayOf(new() { Kind = "integer" }) }],
            Root = new()
            {
                Tasks = [new() { Id = "compare", Kind = "foreach", Objective = "Check the order of adjacent positions",
                    Items = positions, Body = new() { Outputs = [new("ordered", ordered)] } }],
                Outputs = [new("checks", ProductTransformationPlan.Ref("compare", "ordered"))]
            }
        };
        var validation = TaskPlanCompiler.ValidateConstruction(plan, catalog, state.Request, new HashSet<string>());
        var compiled = new TaskPlanCompiler().Compile(plan, catalog, state.Request);
        if (!accepted)
        {
            Assert.Contains(validation.Diagnostics, d => d.Code == "TASK_INDEX_INVALID");
            Assert.Contains(compiled.Diagnostics, d => d.Code == "TASK_INDEX_INVALID");
            return;
        }
        Assert.Empty(validation.Diagnostics);
        Assert.Empty(compiled.Diagnostics);
        Assert.Empty(PlanningExecutableValidation.Validate(compiled.Graph!, catalog));
        var yaml = Compile(compiled.Graph!, catalog, compact);
        var result = await LookupCompilationTests.Execute(yaml, JsonNode.Parse("""{"positions":[0,3,2,2,4]}""")!.AsObject(), engine);
        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal("[true,true,false,false,true]", result.Outputs!["checks"]!.ToJsonString());
    }

    private static TaskPlan Plan() => new()
    {
        Inputs = [
            new() { Name = "observations", Type = LookupCompilationTests.ArrayOf(new() { Kind = "string" }) },
            new() { Name = "flags", Type = LookupCompilationTests.ArrayOf(ProductTransformationPlan.Obj(("flag", new() { Kind = "boolean" }))) }
        ],
        Root = new()
        {
            Tasks = [new()
            {
                Id = "ordered", Kind = "foreach", Objective = "Attach the corresponding checked decision to each original observation",
                Items = LookupCompilationTests.Input("observations"),
                Body = new() { Outputs = [
                    new("flag", TaskArtifactBindingTests.Field(At(LookupCompilationTests.Input("flags"), new() { Kind = "index" }), "flag")),
                    new("observation", new() { Kind = "item" })
                ] }
            }],
            Outputs = [new("flags", ProductTransformationPlan.Ref("ordered", "flag")), new("observations", ProductTransformationPlan.Ref("ordered", "observation"))]
        }
    };

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ParallelArraysUseTheIterationIndexAndRetainOrder(bool shortArray, bool compact)
    {
        var state = PlannerFixture.Session();
        var definitions = PlanningSchemas.TaskPlanGrammar(state)["$defs"]!.AsObject();
        var grammar = definitions["value"]!.DeepClone().AsObject();
        grammar["$defs"] = definitions.DeepClone();
        Assert.Empty(PlanningContractValidation.ValidateInstance(JsonNode.Parse("""{"kind":"at_index","items":[{"kind":"input","source":"flags"},{"kind":"index"}]}"""), grammar));
        var engine = new WorkflowEngine();
        state.Catalog = await new WorkflowPlanningRuntime(engine, (_, _) => Task.CompletedTask).DiscoverAsync(state.Request, PlannerFixture.Ct);
        state.Request.Options["compilation_profile"] = compact ? TaskPlanCompiler.CompactProfile : "compact-bindings-v2";
        var compilation = new TaskPlanCompiler().Compile(Plan(), state.Catalog, state.Request);
        Assert.Empty(compilation.Diagnostics);
        Assert.Empty(PlanningExecutableValidation.Validate(compilation.Graph!, state.Catalog));
        var yaml = Compile(compilation.Graph!, state.Catalog, compact);
        var inputs = new JsonObject { ["observations"] = new JsonArray("repeat", "repeat", "last"),
            ["flags"] = JsonNode.Parse(shortArray ? """[{"flag":false}]""" : """[{"flag":false},{"flag":true},{"flag":false}]""") };
        var result = await LookupCompilationTests.Execute(yaml, inputs, engine);
        if (shortArray) { Assert.False(result.Success); Assert.Null(result.Outputs); return; }
        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal("[false,true,false]", result.Outputs!["flags"]!.ToJsonString());
        Assert.True(JsonNode.DeepEquals(inputs["observations"], result.Outputs["observations"]));
    }

    private static string Compile(PlanningGraph graph, PlanningCatalog catalog, bool compact)
    {
        var compiler = new PlanningGraphCompiler();
        return compact
            ? compiler.Compile(graph, catalog, "generated", descriptions: true, fuseBindings: true,
                consumerBindings: true, directProjections: true, nativeMappings: true, readableMappings: true, leanMappings: true,
                compactProjections: true, inlineConsumers: true, directValues: true, checkedControls: true, readableBranches: true, simplifiedLocals: true)
            : compiler.Compile(graph, catalog);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IndexInsideIterationUsesOnlyTheArrayGuardThatActuallyRan(bool guard)
    {
        var plan = Plan();
        plan.Inputs[1].Type.Nullable = true;
        if (guard) plan.Root.Tasks[0].Requires = new() { Kind = "predicate", Predicate = "not_equal",
            Items = [LookupCompilationTests.Input("flags"), new() { Kind = "null" }] };
        var state = PlannerFixture.Session();
        var engine = new WorkflowEngine();
        var catalog = await new WorkflowPlanningRuntime(engine, (_, _) => Task.CompletedTask).DiscoverAsync(state.Request, PlannerFixture.Ct);
        var validated = TaskPlanCompiler.ValidateConstruction(plan, catalog, state.Request, new HashSet<string>());
        if (!guard)
        {
            Assert.Contains(validated.Diagnostics, diagnostic => diagnostic.Code == "TASK_INDEX_INVALID");
            return;
        }
        Assert.Empty(validated.Diagnostics);
        var compiled = new TaskPlanCompiler().Compile(plan, catalog, state.Request);
        Assert.Empty(compiled.Diagnostics);
        Assert.Empty(PlanningExecutableValidation.Validate(compiled.Graph!, catalog));
        var yaml = new PlanningGraphCompiler().Compile(compiled.Graph!, catalog);
        var inputs = JsonNode.Parse("""{"observations":["a","a"],"flags":[{"flag":false},{"flag":true}]}""")!.AsObject();
        var ordered = await LookupCompilationTests.Execute(yaml, inputs, engine);
        Assert.True(ordered.Success, ordered.Error?.Message);
        Assert.Equal("[false,true]", ordered.Outputs!["flags"]!.ToJsonString());
        inputs["flags"] = null;
        var absent = await LookupCompilationTests.Execute(yaml, inputs, engine);
        Assert.False(absent.Success);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyTheOriginalArrayCanEstablishArtifactOwnership(bool mixed)
    {
        var (plan, catalog) = await TaskArtifactBindingTests.Fixture();
        var original = TaskArtifactBindingTests.Reference("make", "handle");
        var data = new TaskValue { Kind = "array", Items = [original, mixed ? new() { Kind = "string", Text = "unverified" } : original] };
        plan.Root.Tasks[1].Inputs[0] = new("location", At(data, new() { Kind = "number", Number = 0 }));
        var compiled = new TaskPlanCompiler().Compile(plan, catalog);
        if (mixed) { Assert.Contains(compiled.Diagnostics, x => x.Code == "TASK_ARTIFACT_BINDING"); return; }
        Assert.Empty(compiled.Diagnostics);
        Assert.Empty(PlanningExecutableValidation.Validate(compiled.Graph!, catalog));
    }

    [Theory]
    [InlineData(0d, true)]
    [InlineData(0.5d, false)]
    [InlineData(9007199254740992d, false)]
    public async Task LiteralIterationPositionsKeepTheirCheckedType(double last, bool integral)
    {
        var plan = Plan();
        var loop = plan.Root.Tasks.Single();
        loop.Items = new() { Kind = "array", Items = [new() { Kind = "number", Number = 1 }, new() { Kind = "number", Number = last }] };
        loop.Body!.Outputs[1] = new("observation", At(LookupCompilationTests.Input("observations"), new() { Kind = "item" }));
        var state = PlannerFixture.Session();
        var engine = new WorkflowEngine();
        var catalog = await new WorkflowPlanningRuntime(engine, (_, _) => Task.CompletedTask).DiscoverAsync(state.Request, PlannerFixture.Ct);
        var compiled = new TaskPlanCompiler().Compile(plan, catalog, state.Request);
        if (!integral)
        {
            Assert.Contains(compiled.Diagnostics, diagnostic => diagnostic.Code == "TASK_INDEX_INVALID");
            return;
        }
        Assert.Empty(compiled.Diagnostics);
        Assert.Empty(PlanningExecutableValidation.Validate(compiled.Graph!, catalog));
        var yaml = new PlanningGraphCompiler().Compile(compiled.Graph!, catalog);
        var result = await LookupCompilationTests.Execute(yaml, JsonNode.Parse("""{"observations":["first","second"],"flags":[{"flag":true},{"flag":false}]}""")!.AsObject(), engine);
        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal("""["second","first"]""", result.Outputs!["observations"]!.ToJsonString());
    }

    [Theory]
    [InlineData("string", null)]
    [InlineData("number", -1d)]
    [InlineData("number", 1.25d)]
    public async Task InvalidIndexContractsFailCompilation(string kind, double? literal)
    {
        var state = PlannerFixture.Session();
        var plan = Plan();
        var reference = plan.Root.Tasks[0].Body!.Outputs[0].Value.Items[0];
        reference.Items[1] = new() { Kind = kind, Number = literal, Text = kind == "string" ? "1" : null };
        var catalog = await new TestRuntime().DiscoverAsync(state.Request, PlannerFixture.Ct);
        Assert.Contains(new TaskPlanCompiler().Compile(plan, catalog).Diagnostics, d => d.Code == "TASK_INDEX_INVALID");
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("1.00000000000000000001")]
    [InlineData("2")]
    [InlineData("\"1\"")]
    [InlineData("null")]
    public void InvalidPositionsFailInTheCheckedHelper(string index)
    {
        const string expression = "m.atIndex(source.rows,source.index)";
        Assert.Throws<WorkflowRuntimeException>(() => JintSandbox.ValidateMapping(expression));
        var values = JsonNode.Parse("""{"rows":[null,{"number":9007199254740993}]}""")!.AsObject();
        values["index"] = JsonNode.Parse(index);
        var sandbox = new JintSandbox();
        Assert.Equal("CONTRACT_UNSATISFIED", Assert.Throws<WorkflowRuntimeException>(() => sandbox.ExecuteMapping(expression, values, PlannerFixture.Ct)).Code);
        values["index"] = 0;
        Assert.Null(sandbox.ExecuteMapping(expression, values, PlannerFixture.Ct));
        values["index"] = 1;
        Assert.Equal(values["rows"]![1]!.ToJsonString(), sandbox.ExecuteMapping(expression, values, PlannerFixture.Ct)!.ToJsonString());
    }
}
