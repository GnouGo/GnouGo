using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class NullableUnionFieldTests
{
    [Theory]
    [InlineData("anyOf")]
    [InlineData("oneOf")]
    public async Task ConditionalExportPreservesCheckedFieldsAcrossNestedNullableUnions(string union)
    {
        var record = PlanningSchemas.Object(("items", new JsonObject
        {
            ["type"] = "array", ["items"] = PlanningSchemas.Type("string")
        }));
        var schema = new JsonObject { [union] = new JsonArray(record, PlanningSchemas.Type("null")) };
        var factory = new InMemoryMcpClientFactory();
        var rows = new JsonArray("second", "first", "second");
        JsonNode? observed = new JsonObject { ["items"] = rows.DeepClone() };
        factory.RegisterServer("records", new()
        {
            Tools = [new() { Name = "read", EffectKind = "none", InputSchema = PlanningSchemas.Object(),
                OutputSchema = PlanningSchemas.Object(("record", schema)) }],
            ToolHandlers = new() { ["read"] = _ => new() { Content = new JsonObject { ["record"] = observed?.DeepClone() } } }
        });
        var engine = new WorkflowEngine { McpClientFactory = factory };
        var catalog = await TaskPlanCompilerTests.Catalog(new WorkflowPlanningRuntime(engine, (_, _) => Task.CompletedTask));
        var plan = new TaskPlan { Inputs = [new() { Name = "include", Type = new() { Kind = "boolean" } }], Root = new()
        {
            Tasks = [new() { Id = "observation", Kind = "operation", Objective = "Read the record.",
                Operation = catalog.Capabilities.Single(c => c.Server == "records").Id },
                new() { Id = "choose", Kind = "conditional", Objective = "Keep the requested record.",
                    Condition = new() { Kind = "input", Source = "include" },
                    Body = new() { Outputs = [new("record", new() { Kind = "output", Source = "observation", Port = "record" })] },
                    Otherwise = new() { Outputs = [new("record", new() { Kind = "null" })] } }],
            Outputs = [new("rows", new() { Kind = "field", Port = "items",
                Items = [new() { Kind = "output", Source = "choose", Port = "record" }] })]
        } };
        var compiled = new TaskPlanCompiler().Compile(plan, catalog);
        Assert.Empty(compiled.Diagnostics);
        Assert.True(TaskPlanCompiler.HasFieldInterface(schema));
        Assert.Empty(PlanningExecutableValidation.Validate(compiled.Graph!, catalog));
        var yaml = new PlanningGraphCompiler().Compile(compiled.Graph!, catalog);
        var workflow = new WorkflowCompiler().Compile(WorkflowParser.Parse(yaml)).Workflows["main"];
        var result = await engine.ExecuteAsync(workflow, new JsonObject { ["include"] = true }, PlannerFixture.Ct);
        Assert.True(result.Success, result.Error?.Message);
        Assert.True(JsonNode.DeepEquals(rows, result.Outputs!["rows"]));
        Assert.False((await engine.ExecuteAsync(workflow, new JsonObject { ["include"] = false }, PlannerFixture.Ct)).Success);
        observed = null;
        Assert.False((await engine.ExecuteAsync(workflow, new JsonObject { ["include"] = true }, PlannerFixture.Ct)).Success);
        plan.Root.Outputs[0].Value.Port = "missing";
        Assert.Contains(new TaskPlanCompiler().Compile(plan, catalog).Diagnostics, d => d.Code == "TASK_FIELD_UNKNOWN");
    }

    [Theory]
    [InlineData("null")]
    [InlineData("string")]
    [InlineData("array")]
    [InlineData("opaque")]
    public void NullDoesNotSupplyFieldsOrHideNonObjectAlternatives(string other)
    {
        var optional = new JsonArray(PlanningSchemas.Type("null"),
            other == "opaque" ? PlanningContractShapes.Opaque() : PlanningSchemas.Type(other));
        if (other != "null") optional.Add(PlanningSchemas.Object(("label", PlanningSchemas.Type("string"))));
        Assert.False(TaskPlanCompiler.HasFieldInterface(new JsonObject { ["anyOf"] = optional }));
    }
}
