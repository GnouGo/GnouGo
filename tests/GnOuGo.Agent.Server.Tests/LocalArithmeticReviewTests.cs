using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Agent.Server.Tests;

public sealed class LocalArithmeticReviewTests
{
    private const string Prompt = "Start with integer zero. Perform exactly 5 successive additions. " +
        "At step i, starting at 1, add i to the immediately preceding result. " +
        "Keep each addition as a distinct auditable task. Return the final integer as total. " +
        "Use only deterministic local computations. No files, tools, services or model calls during execution.";

    [Fact]
    public void ApprovalRequiresTheUnchangedAuthorizedFixture()
    {
        Assert.Null(LocalArithmeticReview.Create("deckcraft", Prompt));
        Assert.Null(LocalArithmeticReview.Create("sum-6", Prompt));
        Assert.Throws<InvalidOperationException>(() => LocalArithmeticReview.Create("sum-5", Prompt + " Write a file."));
        Assert.Throws<InvalidOperationException>(() => LocalArithmeticReview.Create("sum-10", Prompt));
    }

    [Fact]
    public void SignedListPinsThePromptAndEveryDependency()
    {
        var prompt = """
            Start with integer zero. Perform exactly 20 successive operations in the order below. Each +N means add N and each -N means subtract N from the immediately preceding result. Keep each operation as a distinct auditable task. Return the final integer as total. Use only deterministic local computations. No files, tools, services or model calls during execution.
            -45 +29 +90 -74 -95 +69 +92 -35 -48 +23 -49 +38 -64 -17 +57 +67 -71 -53 +79 +89
            """.ReplaceLineEndings("\n");
        Assert.Null(LocalArithmeticReview.Create("irregular-21", prompt));
        Assert.Throws<InvalidOperationException>(() => LocalArithmeticReview.Create("irregular-100", prompt));
        Assert.Throws<InvalidOperationException>(() => LocalArithmeticReview.Create("irregular-20", prompt.Replace("-45", "+45")));
        var reviewer = LocalArithmeticReview.Create("irregular-20", prompt)!;
        var state = new PlanningSession { Request = new() { TenantId = "test", Prompt = prompt },
            Requirements = new() { Inputs = [], Outputs = [new() { Name = "total", Type = new() { Kind = "integer" } }] },
            Plan = new() };
        TaskValue Reference(int index) => new() { Kind = "output", Source = $"v{index}", Port = "result" };
        var root = state.Plan.Root;
        int[] steps = [-45, 29, 90, -74, -95, 69, 92, -35, -48, 23, -49, 38, -64, -17, 57, 67, -71, -53, 79, 89];
        for (var i = 0; i < steps.Length; i++)
            root.Tasks.Add(new() { Id = $"v{i}", Kind = "value", PreserveStep = true, Objective = $"step {i}",
                Outputs = [new("result", new() { Kind = "arithmetic", Text = steps[i] < 0 ? "subtract" : "add",
                    Items = [i == 0 ? new() { Kind = "number", Number = 0 } : Reference(i - 1),
                        new() { Kind = "number", Number = Math.Abs(steps[i]) }] })] });
        root.Outputs.Add(new("total", Reference(19)));
        reviewer.CheckPlan(state);
        var middle = root.Tasks[10].Outputs.Single().Value;
        middle.Text = "add";
        Assert.Throws<InvalidOperationException>(() => reviewer.CheckPlan(state));
        middle.Text = "subtract";
        middle.Items[0] = Reference(8);
        Assert.Throws<InvalidOperationException>(() => reviewer.CheckPlan(state));
        Assert.False(reviewer.Approved);
    }

    [Theory]
    [InlineData("literal")]
    [InlineData("seed")]
    [InlineData("operand")]
    [InlineData("binding")]
    [InlineData("output")]
    [InlineData("cleanup")]
    [InlineData("operation")]
    [InlineData("model")]
    [InlineData("control")]
    [InlineData("fusion")]
    public void InvalidArtifactsAreRejectedBeforeAnyApprovalOrExecution(string mutation)
    {
        var reviewer = LocalArithmeticReview.Create("sum-5", Prompt)!;
        var state = new PlanningSession { Request = new() { TenantId = "test", Prompt = Prompt },
            Requirements = new() { Inputs = [], Outputs = [new() { Name = "total", Type = new() { Kind = "integer" } }] },
            Plan = new() };
        TaskValue Reference(int index) => new() { Kind = "output", Source = $"v{index}", Port = "result" };
        var root = state.Plan.Root;
        for (var i = 1; i <= 5; i++)
            root.Tasks.Add(new() { Id = $"v{i}", Kind = "value", PreserveStep = true, Objective = $"add {i}",
                Outputs = [new("result", new() { Kind = "arithmetic", Text = "add",
                    Items = [i == 1 ? new() { Kind = "number", Number = 0 } : Reference(i - 1), new() { Kind = "number", Number = i }] })] });
        root.Outputs.Add(new("total", Reference(5)));
        reviewer.CheckPlan(state);
        switch (mutation)
        {
            case "literal": root.Tasks.Clear(); root.Outputs = [new("total", new() { Kind = "number", Number = 15 })]; break;
            case "seed": root.Tasks[0].Outputs[0].Value.Items[0].Number = 1; break;
            case "operand": root.Tasks[1].Outputs[0].Value.Items[1].Number = 3; break;
            case "binding": root.Tasks[3].Outputs[0].Value.Items[0] = Reference(1); break;
            case "output": root.Outputs = [new("total", Reference(4))]; break;
            case "cleanup": root.Always.Add(new() { Kind = "operation", Operation = "write" }); break;
            case "operation": root.Tasks[0].Operation = "tool"; break;
            case "model": root.Tasks[0].Kind = "transform"; break;
            case "control": root.Tasks[2].Body = new(); break;
            case "fusion": root.Tasks[4].PreserveStep = false; break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }
        Assert.Throws<InvalidOperationException>(() => reviewer.CheckPlan(state));
        Assert.False(reviewer.Approved);
        Assert.False(reviewer.Executed);
    }
}
