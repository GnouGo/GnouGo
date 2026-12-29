using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class CapturedDecisionExecutionTests
{
    internal static PlanningSession Capture(string prompt, int calls = 512, int steps = 5000) =>
        PlannerFixture.Capture(new() { Request = new()
        {
            TenantId = "test", Prompt = prompt, MaxModelCalls = calls, MaxReplanAttempts = 4,
            Policy = new() { MaxStepsTotal = steps, MaxStepsPerWorkflow = steps },
            Options = new JsonObject
            {
                ["model_capacity"] = new JsonObject { ["maxInputTokens"] = 8192, ["maxOutputTokens"] = 8192, ["contextWindowTokens"] = 32768 },
                ["generator"] = new JsonObject { ["provider"] = "local", ["model"] = "structured" }
            }
        } });

    [Theory]
    [InlineData("Read the authorized meter and return the numeric value in watts.", 1)]
    [InlineData("Count the records returned by the permitted directory.", 2)]
    [InlineData("Convert the previously observed temperature to degrees Celsius.", 1)]
    [InlineData("Return the number of days since the account was opened.", null)]
    [InlineData("Return the invoice total. Ask for the missing account identifier.", null)]
    public async Task NumericReturnCannotSelectLocalConstantsWhenAnObservationIsRequired(string prompt, int? count)
    {
        var state = Capture(prompt);
        var runtime = new TestRuntime
        {
            Respond = (_, _) => new() { Json = JsonSerializer.SerializeToNode(new { intent = new { singleBlock = new
                { outputs = new[] { new { name = "amount", type = "number" } }, exactSteps = count } } }) }
        };
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        var block = PlanningCompactConstruction.CurrentBlock(state)!;
        Assert.NotNull(block);
        if (count.HasValue) state.Discovery.Sources.Add(new("authorized", "Read the authorized record"));
        Assert.Null(PlanningCompactConstruction.NumericContribution(state, block, 7999));
        Assert.Null(state.Plan);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(50)]
    [InlineData(100)]
    [InlineData(250)]
    [InlineData(500)]
    public async Task BoundSessionCompilesReviewsAndRunsEveryRecordedStep(int count)
    {
        var state = Capture($"Start at 3. Record exactly {count} tasks. At odd positions add the position and at even positions subtract the position. Return the integer balance.");
        Assert.True(PlanningSessionCreation.CompactWire(state));
        var runtime = new TestRuntime { SnapshotCheckpoints = false };
        var accepted = 0;
        var reviews = 0;
        long maximum = 0;
        runtime.Respond = (request, purpose) =>
        {
            var schema = request.StructuredOutputSchema!;
            Assert.Empty(PlanningContractValidation.ValidateSchema(schema, true));
            var tokens = ModelRequestAdmission.EstimateTokens(request);
            Assert.InRange(tokens, 1, 7999);
            maximum = Math.Max(tokens, maximum);
            if (purpose == PlanningCompactConstruction.IntentPurpose)
                return new() { Json = JsonSerializer.SerializeToNode(new { intent = new { singleBlock = new { outputs = new[] { new { name = "balance", type = "integer" } }, exactSteps = count } } }) };
            if (purpose == PlanningConstruction.DraftPurpose)
            {
                var page = PlanningRepairPatch.RequestContext(request);
                Assert.Equal(count, page["declaredSteps"]!.GetValue<int>());
                Assert.Equal(accepted, page["acceptedTasks"]!.GetValue<int>());
                var operations = new JsonArray();
                var step = new JsonObject { ["kind"] = "contribute", ["operations"] = operations };
                if (accepted == 0) step["initial"] = 3;
                var extent = schema["properties"]!["step"]!["anyOf"]![0]!["properties"]!["operations"]!;
                var length = extent["minItems"]!.GetValue<int>();
                Assert.Equal(length, extent["maxItems"]!.GetValue<int>());
                Assert.InRange(length, 1, count - accepted);
                for (var i = 0; i < length; i++)
                {
                    accepted++;
                    operations.Add((JsonNode)new JsonObject { ["op"] = accepted % 2 == 1 ? "add" : "subtract", ["operand"] = accepted });
                }
                return new() { Json = new JsonObject { ["step"] = step } };
            }
            Assert.Equal(PlanningConstruction.GlobalPurpose, purpose);
            Assert.Equal(count, accepted);
            reviews++;
            return new() { Json = BusinessReviewProtocolTests.Report("ok") };
        };
        var planner = new HybridWorkflowPlanner();
        var restored = false;
        while (!PlanningStatus.IsTerminal(state.Status) && !PlanningStatus.IsWaiting(state.Status) && state.Revision < 1024)
        {
            state = await planner.AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
            if (!restored && accepted >= count / 2 && accepted != 0)
            {
                state = PlannerFixture.Clone(state);
                restored = true;
            }
        }
        Assert.True(restored);
        Assert.True(state.Status == PlanningStatus.FinalReview, string.Join(",", state.Diagnostics.Select(d => d.Code)));
        Assert.True(reviews >= (count + 31) / 32);
        var tasks = state.Plan!.Root.Tasks;
        Assert.Equal(count, tasks.Select(task => task.Id).Distinct().Count());
        Assert.Equal(tasks[^1].Id, Assert.Single(state.Plan.Root.Outputs).Value.Source);
        var engine = new WorkflowEngine();
        state = await TestRuntime.ApproveAsync(state, engine, "req_0", "Recorded running balance");
        Assert.Equal(state.ComputeArtifactHash(), state.ApprovedHash);
        var document = new WorkflowCompiler().Compile(WorkflowParser.Parse(state.Yaml!));
        var run = await engine.ExecuteAsync(document.Workflows[document.Entrypoint!], new JsonObject(), PlannerFixture.Ct);
        Assert.True(run.Success);
        var values = run.StepResults.Select(step => step.Output!["result"]!.ToString()).ToArray();
        Assert.Equal(count, values.Length);
        var expected = 3;
        for (var i = 0; i < count; i++)
        {
            var expression = Assert.Single(tasks[i].Outputs).Value;
            Assert.True(tasks[i].PreserveStep);
            Assert.Equal(i % 2 == 0 ? "add" : "subtract", expression.Text);
            Assert.Equal(i + 1, expression.Items[1].Number);
            if (i == 0) Assert.Equal(3, expression.Items[0].Number);
            else Assert.Equal(tasks[i - 1].Id, expression.Items[0].Source);
            expected += i % 2 == 0 ? i + 1 : -(i + 1);
            Assert.Equal(expected.ToString(System.Globalization.CultureInfo.InvariantCulture), values[i]);
        }
        Assert.Equal(values[^1], run.Outputs!["balance"]!.ToString());
        TestContext.Current.TestOutputHelper!.WriteLine($"WIRE tasks={count} reviews={reviews} calls={runtime.Calls.Count} max={maximum}");
    }
}
