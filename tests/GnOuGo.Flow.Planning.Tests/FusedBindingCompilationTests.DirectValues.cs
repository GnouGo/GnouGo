using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed partial class FusedBindingCompilationTests
{
    [Theory]
    [InlineData("exact ` ${literal} é", true, null)]
    [InlineData("", false, "first")]
    [InlineData("observed", false, "guard")]
    public async Task DirectScalarLocalsRemoveWrappersButRetainFourOrderedChecks(string label, bool authorized, string? failure)
    {
        var graph = Graph(); var workflow = graph.Workflows[0]; workflow.Outputs.Clear();
        workflow.Inputs.Add(new() { Name = "pattern" });
        workflow.Steps.Add(new() { Key = "render", Type = "template.render", Input = new() { Kind = "object", Members = [
            new("template", new() { Kind = "input", Source = "pattern" }), new("data", Obj("chosen", Ref("export", "chosen")))] } });
        workflow.Outputs.Add(new() { Name = "text", Value = Ref("render", "text") });
        var catalog = await Catalog(); var compiler = new PlanningGraphCompiler();

        var yaml = compiler.Compile(graph, catalog, "direct");

        Assert.Contains("const label = data.inputs.label;", yaml);
        Assert.DoesNotContain("const chosen", yaml); Assert.DoesNotContain("label.value", yaml);
        var step = Assert.Single(new WorkflowCompiler().Compile(WorkflowParser.Parse(yaml)).Workflows["main"].Steps);
        Assert.Equal(4, step.Source.ExpressionContracts![""]!.AsObject().Count);

        var result = await new WorkflowEngine().ExecuteAsync(new WorkflowCompiler().Compile(WorkflowParser.Parse(yaml)).Workflows["main"],
            new JsonObject { ["label"] = label, ["authorized"] = authorized, ["pattern"] = "{{{chosen}}}" }, PlannerFixture.Ct);
        Assert.True((failure is null) == result.Success, $"{result.Error?.Code}: {result.Error?.Message}; {result.Error?.Details}");
        if (failure is null) Assert.Equal(label, result.Outputs!["text"]!.GetValue<string>());
        else
        {
            Assert.Equal(failure, result.Error!.Details!["location"]!.GetValue<string>());

        }

    }

    [Theory]
    [InlineData("oneOf")]
    [InlineData("reference")]
    public async Task CoupledOrReferencedSchemasKeepTheirWrapperAndExactFailures(string kind)
    {
        var graph = Graph(); var schema = graph.Workflows[0].Steps[0].OutputSchema!.Contract!;
        if (kind == "oneOf")
        {
            var first = schema.DeepClone(); var second = schema.DeepClone();
            second["properties"]!["value"] = JsonNode.Parse("""{"type":"string","maxLength":0}""");
            schema["oneOf"] = new JsonArray(first, second);
        }
        else
        {
            schema["$defs"] = new JsonObject { ["shape"] = schema.DeepClone() };
            schema["$ref"] = "#/$defs/shape";
        }
        var compiler = new PlanningGraphCompiler(); var catalog = await Catalog();

        var yaml = compiler.Compile(graph, catalog, "retained");

        Assert.Contains("const label = {", yaml);
        foreach (var label in new[] { "observed", "" })
        {

            var result = await new WorkflowEngine().ExecuteAsync(new WorkflowCompiler().Compile(WorkflowParser.Parse(yaml)).Workflows["main"],
                new JsonObject { ["label"] = label, ["authorized"] = true }, PlannerFixture.Ct);
            Assert.Equal(label.Length > 0, result.Success);
            if (result.Success) Assert.Equal(label, result.Outputs!["chosen"]!.GetValue<string>());
            else Assert.Equal("first", result.Error!.Details!["location"]!.GetValue<string>());

        }
    }
}
