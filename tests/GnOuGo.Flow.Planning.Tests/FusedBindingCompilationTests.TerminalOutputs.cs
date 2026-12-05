using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed partial class FusedBindingCompilationTests
{
    [Theory]
    [InlineData("verbatim", true, null)]
    [InlineData("", false, "first")]
    [InlineData("observed", false, "guard")]
    public async Task TerminalChecksUseOutputBoundaryWithIdenticalValuesAndFirstFailure(string label, bool authorized, string? failed)
    {
        var graph = Graph(); var catalog = await Catalog(); var compiler = new PlanningGraphCompiler();

        var yaml = compiler.Compile(graph, catalog, "outputs");

        Assert.Empty(WorkflowParser.Parse(yaml).Workflows["main"].Steps);
        Assert.Equal(4, WorkflowParser.Parse(yaml).Workflows["main"].Outputs!["chosen"].ExpressionContracts![""]!.AsObject().Count);

        var compiled = new WorkflowCompiler().Compile(WorkflowParser.Parse(yaml));
        var result = await new WorkflowEngine().ExecuteAsync(compiled.Workflows["main"], new JsonObject { ["label"] = label, ["authorized"] = authorized }, PlannerFixture.Ct);
        Assert.Equal(failed is null, result.Success);
        if (failed is null) Assert.Equal(label, result.Outputs!["chosen"]!.GetValue<string>());
        else Assert.Equal(failed, result.Error!.Details!["location"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("finalizer")]
    [InlineData("multiple_outputs")]
    [InlineData("retry")]
    [InlineData("handler")]
    public async Task OutputInliningDoesNotCrossIndependentBoundaries(string boundary)
    {
        var graph = Graph(); var workflow = graph.Workflows[0];
        switch (boundary)
        {
            case "finalizer": workflow.Finally.Add(new() { Key = "cleanup", Input = Obj("closed", new() { Kind = "boolean", Boolean = true }) }); break;
            case "multiple_outputs": workflow.Outputs.Add(new() { Name = "other", Value = Ref("first", "value") }); break;
            case "retry": workflow.Steps[^1].Retry = new() { Max = 2 }; break;
            case "handler": workflow.Steps[^1].OnError.Add(new(null, "stop", null, null)); break;
        }
        var yaml = new PlanningGraphCompiler().Compile(graph, await Catalog(), "retained");
        Assert.NotEmpty(WorkflowParser.Parse(yaml).Workflows["main"].Steps);
        Assert.Null(WorkflowParser.Parse(yaml).Workflows["main"].Outputs!["chosen"].ExpressionContracts);
    }
}
