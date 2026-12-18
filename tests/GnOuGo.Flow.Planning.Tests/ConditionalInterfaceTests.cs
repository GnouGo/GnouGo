using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class ConditionalInterfaceTests
{
    [Theory]
    [InlineData("boolean")]
    [InlineData("null")]
    [InlineData("string")]
    [InlineData("opaque")]
    public async Task LogicalGuardsPreserveBooleanExportsAcrossBranches(string alternative)
    {
        var observed = false;
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("flags", new()
        {
            Tools = [new() { Name = "read_flag", EffectKind = "none", InputSchema = PlanningSchemas.Object(),
                OutputSchema = PlanningSchemas.Object(("flag", new JsonObject { ["type"] = "boolean", ["description"] = "The observed flag." }),
                    ("fallback", alternative == "opaque" ? new JsonObject() : PlanningSchemas.Type(alternative))) }],
            ToolHandlers = new() { ["read_flag"] = _ => new() { Content = new JsonObject { ["flag"] = observed, ["fallback"] = false } } }
        });
        var engine = new WorkflowEngine { McpClientFactory = factory };
        var catalog = await TaskPlanCompilerTests.Catalog(new WorkflowPlanningRuntime(engine, (_, _) => Task.CompletedTask));
        var plan = new TaskPlan { Inputs = [new() { Name = "useObserved", Type = new() { Kind = "boolean" } }], Root = new()
        {
            Tasks = [new() { Id = "observation", Kind = "operation", Objective = "Read the flag.", Operation = catalog.Capabilities.Single(c => c.Server == "flags").Id },
                new() { Id = "choose", Kind = "conditional", Objective = "Choose the observed value or its fallback.",
                    Condition = new() { Kind = "input", Source = "useObserved" },
                    Body = new() { Outputs = [new("flag", new() { Kind = "output", Source = "observation", Port = "flag" })] },
                    Otherwise = new() { Outputs = [new("flag", new() { Kind = "output", Source = "observation", Port = "fallback" })] } },
                new() { Id = "gate", Kind = "conditional", Objective = "Return the inverse of the observed flag.",
                    Condition = new() { Kind = "predicate", Predicate = "not", Items = [new() { Kind = "output", Source = "choose", Port = "flag" }] },
                    Body = new() { Outputs = [new("result", new() { Kind = "boolean", Boolean = true })] },
                    Otherwise = new() { Outputs = [new("result", new() { Kind = "boolean", Boolean = false })] } }],
            Outputs = [new("result", new() { Kind = "output", Source = "gate", Port = "result" })]
        } };
        var compiled = new TaskPlanCompiler().Compile(plan, catalog);
        if (alternative != "boolean")
        {
            Assert.Contains(compiled.Diagnostics, d => d.Code == "TASK_CONDITION_TYPE" && d.Message.Contains("flag", StringComparison.Ordinal));
            Assert.Null(compiled.Graph);
            return;
        }
        Assert.Empty(compiled.Diagnostics);
        Assert.Empty(PlanningExecutableValidation.Validate(compiled.Graph!, catalog));
        var workflow = new WorkflowCompiler().Compile(WorkflowParser.Parse(new PlanningGraphCompiler().Compile(compiled.Graph!, catalog))).Workflows["main"];
        foreach (var (select, flag) in new[] { (true, false), (true, true), (false, true) })
        {
            observed = flag;
            var result = await engine.ExecuteAsync(workflow, new JsonObject { ["useObserved"] = select }, PlannerFixture.Ct);
            Assert.True(result.Success, result.Error?.Message);
            Assert.Equal(!(select && flag), result.Outputs!["result"]!.GetValue<bool>());
        }
    }

    [Fact]
    public async Task GuardedNullableExportStillChecksNativeOperandConstraints()
    {
        var observed = new List<int>();
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("bounds", new()
        {
            Tools = [new()
            {
                Name = "use_index", EffectKind = "none",
                InputSchema = new JsonObject
                {
                    ["type"] = "object", ["required"] = new JsonArray("index"), ["additionalProperties"] = false,
                    ["properties"] = new JsonObject { ["index"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0 } }
                }
            }],
            ToolHandlers = new() { ["use_index"] = data => { observed.Add(data!["index"]!.GetValue<int>()); return new() { Content = new JsonObject() }; } }
        });
        var engine = new WorkflowEngine { McpClientFactory = factory };
        var catalog = await TaskPlanCompilerTests.Catalog(new WorkflowPlanningRuntime(engine, (_, _) => Task.CompletedTask));
        var useIndex = catalog.Capabilities.Single(c => c.Server == "bounds").Id;
        var selected = new TaskValue { Kind = "output", Source = "choose", Port = "index" };
        var plan = new TaskPlan
        {
            Inputs = [new() { Name = "available", Type = new() { Kind = "boolean" } }, new() { Name = "index", Type = new() { Kind = "integer", Nullable = true } }],
            Root = new() { Tasks = [new()
            {
                Id = "choose", Kind = "conditional", Objective = "Keep a verified index when one is available",
                Condition = new() { Kind = "input", Source = "available" },
                Body = new() { Outputs = [new("index", new() { Kind = "input", Source = "index" })] },
                Otherwise = new() { Outputs = [new("index", new() { Kind = "null" })] }
            }, new()
            {
                Id = "when_present", Kind = "conditional", Objective = "Use the observed non-null index",
                Condition = new() { Kind = "predicate", Predicate = "not_equal", Items = [selected, new() { Kind = "null" }] },
                Body = new() { Tasks = [new()
                {
                    Id = "dispatch", Kind = "operation", Objective = "Send the checked index to the tool",
                    Operation = useIndex, Inputs = [new("index", selected)]
                }] }, Otherwise = new()
            }] }
        };
        var compiled = new TaskPlanCompiler().Compile(plan, catalog);
        Assert.Empty(compiled.Diagnostics);
        Assert.Empty(PlanningExecutableValidation.Validate(compiled.Graph!, catalog));
        var yaml = new PlanningGraphCompiler().Compile(compiled.Graph!, catalog);
        Assert.DoesNotContain("mapping.dynamic", yaml);
        var workflow = new WorkflowCompiler().Compile(WorkflowParser.Parse(yaml)).Workflows["main"];

        Assert.True((await engine.ExecuteAsync(workflow, new JsonObject { ["available"] = true, ["index"] = 17 }, PlannerFixture.Ct)).Success);
        Assert.True((await engine.ExecuteAsync(workflow, new JsonObject { ["available"] = false, ["index"] = -1 }, PlannerFixture.Ct)).Success);
        Assert.True((await engine.ExecuteAsync(workflow, new JsonObject { ["available"] = true, ["index"] = null }, PlannerFixture.Ct)).Success);
        Assert.False((await engine.ExecuteAsync(workflow, new JsonObject { ["available"] = true, ["index"] = -1 }, PlannerFixture.Ct)).Success);
        Assert.Equal([17], observed);
    }

    private static TaskPlan Fixture(bool corrected, string prefix)
    {
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ConditionalInterfaces",
            corrected ? "explicit-ports.json" : "differing-objects.json")))!["plan"]!;
        Rename(json);
        return json.Deserialize(PlanningJsonContext.Default.TaskPlan)!;
        void Rename(JsonNode? node)
        {
            if (node is JsonObject obj)
            {
                foreach (var key in new[] { "id", "source", "name", "port", "operation" })
                    if (obj[key] is JsonValue value) obj[key] = prefix + value.ToString();
                foreach (var property in obj) Rename(property.Value);
            }
            else if (node is JsonArray array) foreach (var child in array) Rename(child);
        }
    }
    private static async Task<(WorkflowEngine Engine, PlanningCatalog Catalog, List<string> Calls)> Environment(string prefix)
    {
        var calls = new List<string>(); var factory = new InMemoryMcpClientFactory();
        var input = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { [prefix + "selector"] = new JsonObject { ["type"] = "string" } },
            ["required"] = new JsonArray(prefix + "selector"), ["additionalProperties"] = false };
        factory.RegisterServer("arbitrary", new() { Tools = [new() { Name = prefix + "dispatch", InputSchema = input,
            OutputSchema = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject(), ["additionalProperties"] = false }, EffectKind = "none" }],
            ToolHandlers = new() { [prefix + "dispatch"] = data => { calls.Add(data![prefix + "selector"]!.ToString()); return new() { Content = new JsonObject() }; } } });
        var engine = new WorkflowEngine { McpClientFactory = factory };
        var catalog = await TaskPlanCompilerTests.Catalog(new WorkflowPlanningRuntime(engine, (_, _) => Task.CompletedTask));
        // Use arbitrary published operation identities as well as task/port names.
        return (engine, catalog, calls);
    }
    private static void BindOperation(TaskPlan plan, PlanningCatalog catalog) =>
        TaskPlanRevisions.Tasks(plan).Single(t => t.Kind == "operation").Operation = catalog.Capabilities.Single(c => c.Server == "arbitrary").Id;

    [Fact]
    public async Task NullableFlagDiagnosticIdentifiesItsOperandInACompoundGuard()
    {
        var (_, catalog, _) = await Environment("");
        var plan = Fixture(true, "");
        BindOperation(plan, catalog);
        plan.Inputs.Add(new() { Name = "flag", Type = new() { Kind = "boolean", Nullable = true } });
        plan.Root.Tasks.Insert(0, new()
        {
            Id = "observation", Kind = "value", Objective = "Retain the observed flag",
            Outputs = [new("permitted", new() { Kind = "input", Source = "flag" })]
        });
        var gate = plan.Root.Tasks[2];
        var flag = new TaskValue { Kind = "output", Source = "observation", Port = "permitted" };
        gate.Condition = new() { Kind = "predicate", Predicate = "and", Items = [flag, gate.Condition!] };

        var rejected = new TaskPlanCompiler().Compile(plan, catalog);
        var finding = Assert.Single(rejected.Diagnostics, d => d.Code == "TASK_CONDITION_TYPE");
        Assert.Contains("observation.permitted", finding.Message);
        Assert.Contains("[\"boolean\",\"null\"]", finding.Message);
        Assert.Contains("literal true", finding.Message);
        Assert.DoesNotContain("Conditional export contracts", finding.Message);

        gate.Condition.Items[0] = new() { Kind = "predicate", Predicate = "equal",
            Items = [flag, new() { Kind = "boolean", Boolean = true }] };
        Assert.Empty(new TaskPlanCompiler().Compile(plan, catalog).Diagnostics);
    }

    [Theory]
    [InlineData("alpha_")][InlineData("omega_")]
    public async Task DifferentlyShapedWholeExportsRemainRejectedWithBranchContracts(string prefix)
    {
        var (_, catalog, _) = await Environment(prefix); var plan = Fixture(false, prefix); BindOperation(plan, catalog);
        var before = JsonSerializer.Serialize(plan, PlanningJsonContext.Default.TaskPlan);
        var result = new TaskPlanCompiler().Compile(plan, catalog);
        Assert.Null(result.Graph);
        foreach (var code in new[] { "TASK_INPUT_TYPE", "TASK_CONDITION_TYPE" })
        {
            var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == code);
            Assert.Contains($"/tasks/{prefix}choose/body/outputs/{prefix}state", diagnostic.Message);
            Assert.Contains($"/tasks/{prefix}choose/otherwise/outputs/{prefix}state", diagnostic.Message);
            Assert.Contains($"{prefix}selector:[\"string\",\"null\"] required", diagnostic.Message);
            Assert.Contains("explicit common consumer-facing interface", diagnostic.Message);
        }
        var scope = TaskPlanRevisions.Scope(plan, result.Diagnostics);
        var corrected = Fixture(true, prefix); BindOperation(corrected, catalog);
        Assert.Contains(TaskPlanRevisions.Validate(plan, corrected, scope.ToList(), catalog), d => d.Code == "REVISION_SCOPE_CHANGED");
        Assert.Equal(before, JsonSerializer.Serialize(plan, PlanningJsonContext.Default.TaskPlan));
    }

    [Theory]
    [InlineData("alpha_", true, false)][InlineData("alpha_", false, false)]
    [InlineData("omega_", true, true)][InlineData("omega_", false, true)]
    public async Task ExplicitPortsValidateAndExecuteExactCapturedValues(string prefix, bool branch, bool absent)
    {
        var (engine, catalog, calls) = await Environment(prefix); var plan = Fixture(true, prefix); BindOperation(plan, catalog);
        var original = JsonSerializer.Serialize(plan, PlanningJsonContext.Default.TaskPlan);
        var restored = JsonSerializer.Deserialize(original, PlanningJsonContext.Default.TaskPlan)!;
        Assert.Equal(original, JsonSerializer.Serialize(restored, PlanningJsonContext.Default.TaskPlan));
        var compiled = new TaskPlanCompiler().Compile(restored, catalog); Assert.Empty(compiled.Diagnostics);
        PlanningConfirmationGuards.Apply(compiled.Graph!, catalog);
        var yaml = new PlanningGraphCompiler().Compile(compiled.Graph!, catalog);
        var doc = new WorkflowCompiler().Compile(WorkflowParser.Parse(yaml));
        JsonObject Observation(string label, bool extra) { var data = new JsonObject { [prefix + "ready"] = true, [prefix + "blocked"] = false,
            [prefix + "selector"] = absent ? null : label + " ${literal}", [prefix + "secondary"] = null,
            [prefix + "address"] = "https://local.invalid/" + label, [prefix + "label"] = label + " é 東京" }; if (extra) data[prefix + "extra"] = true; return data; }
        var first = Observation("first", true); var second = Observation("second", false);
        var run = await engine.ExecuteAsync(doc.Workflows["main"], new JsonObject { [prefix + "branch"] = branch, [prefix + "first"] = first, [prefix + "second"] = second }, PlannerFixture.Ct);
        Assert.True(run.Success, run.Error?.Message);
        var expected = (branch ? first : second).DeepClone().AsObject(); expected.Remove(prefix + "extra");
        Assert.True(JsonNode.DeepEquals(expected, run.Outputs), run.Outputs?.ToJsonString());
        Assert.Equal(absent ? [] : new[] { expected[prefix + "selector"]!.ToString() }, calls);
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task CompatibleObjectExportsAndOpaquePassThroughRetainTheirContracts(bool opaque)
    {
        var (_, catalog, _) = await Environment(""); var plan = Fixture(false, "");
        plan.Root.Tasks.RemoveRange(1, 2);
        plan.Inputs.Single(i => i.Name == "first").Type = plan.Inputs.Single(i => i.Name == "second").Type;
        if (opaque)
            foreach (var input in plan.Inputs.Where(i => i.Name != "branch")) input.Type = new() { Kind = "any" };
        var compiled = new TaskPlanCompiler().Compile(plan, catalog);
        Assert.Empty(compiled.Diagnostics); Assert.NotNull(compiled.Graph);
        var doc = new WorkflowCompiler().Compile(WorkflowParser.Parse(new PlanningGraphCompiler().Compile(compiled.Graph, catalog)));
        var observed = new JsonObject { ["ready"] = true, ["blocked"] = false, ["selector"] = null, ["secondary"] = null, ["address"] = "observed", ["label"] = "exact" };
        var result = await new WorkflowEngine().ExecuteAsync(doc.Workflows["main"], new JsonObject { ["branch"] = false,
            ["first"] = observed.DeepClone(), ["second"] = observed.DeepClone() }, PlannerFixture.Ct);
        Assert.True(result.Success, result.Error?.Message); Assert.True(JsonNode.DeepEquals(observed, result.Outputs!["selected"]));
        if (opaque)
        {
            plan.Root.Outputs[0] = new("selected", new() { Kind = "field", Port = "label", Items = [plan.Root.Outputs[0].Value] });
            Assert.Contains(new TaskPlanCompiler().Compile(plan, catalog).Diagnostics, d => d.Code == "TASK_FIELD_TYPE");
        }
    }

    [Theory]
    [InlineData("boolean_guard", "TASK_INPUT_TYPE")]
    [InlineData("missing", "TASK_BRANCH_OUTPUTS")]
    [InlineData("incompatible", "TASK_CONDITION_TYPE")]
    [InlineData("invented", "TASK_FIELD_UNKNOWN")]
    public async Task DirectInterfacesDoNotWeakenNullabilityOrInventBranchValues(string variant, string code)
    {
        var (_, catalog, _) = await Environment(""); var plan = Fixture(true, ""); BindOperation(plan, catalog);
        var choose = plan.Root.Tasks[0].Body!.Tasks[0];
        switch (variant)
        {
            case "boolean_guard": plan.Root.Tasks[1].Condition = new() { Kind = "output", Source = "container", Port = "ready" }; break;
            case "missing": choose.Otherwise!.Outputs.RemoveAt(0); break;
            case "incompatible": plan.Inputs.Single(i => i.Name == "second").Type.Fields.Single(i => i.Name == "ready").Type.Kind = "string"; break;
            case "invented": choose.Otherwise!.Outputs[0].Value.Port = "unobserved"; break;
        }
        var compiled = new TaskPlanCompiler().Compile(plan, catalog);
        Assert.Null(compiled.Graph); Assert.Contains(compiled.Diagnostics, d => d.Code == code);
    }
}
