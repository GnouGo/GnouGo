using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class StaticRepetitionTests
{
    [Theory]
    [InlineData(500, 1, false)]
    [InlineData(35, 7, false)]
    [InlineData(17, 0, true)]
    public async Task OneExplicitRuleSurvivesRestoreAndEveryIntermediateResultIsRecorded(int count, int start, bool text)
    {
        var quote = text ? "Append the literal Z at every position" : $"Add the current index at every position starting at {start}";
        var prompt = $"Start with {(text ? "root" : "3")}. Record exactly {count} distinct tasks. {quote}. Return balance.";
        var state = CapturedDecisionExecutionTests.Capture(prompt);
        var runtime = new TestRuntime { SnapshotCheckpoints = false };
        var drafts = 0;
        var reviews = 0;
        long draftTokens = 0;
        long reviewTokens = 0;
        runtime.Respond = (request, purpose) =>
        {
            var tokens = ModelRequestAdmission.EstimateTokens(request);
            Assert.InRange(tokens, 1, 7999);
            Assert.Empty(PlanningContractValidation.ValidateSchema(request.StructuredOutputSchema!, true));
            if (purpose == PlanningCompactConstruction.IntentPurpose)
            {
                var block = new JsonObject { ["outputs"] = new JsonArray(new JsonObject { ["name"] = "balance", ["type"] = text ? "string" : "integer" }) };
                if (text) block["numberRole"] = "distinct_recorded_tasks";
                else block["exactSteps"] = count;
                return new() { Json = new JsonObject { ["intent"] = new JsonObject { ["singleBlock"] = block } } };
            }
            if (purpose == PlanningConstruction.DraftPurpose)
            {
                draftTokens += tokens;
                Assert.Equal(1, ++drafts);
                var rule = new JsonObject
                {
                    ["source"] = quote, ["count"] = count, ["firstIndex"] = start,
                    ["op"] = text ? "concat" : "add",
                    ["operand"] = text ? new JsonObject { ["kind"] = "string", ["text"] = "Z" } : new JsonObject { ["kind"] = "index" }
                };
                var answer = new JsonObject { ["step"] = new JsonObject { ["kind"] = "contribute",
                    ["initial"] = text ? JsonValue.Create("root") : JsonValue.Create(3), ["repeat"] = rule } };
                Assert.Empty(PlanningContractValidation.ValidateInstance(answer, request.StructuredOutputSchema!));
                rule["count"] = count + 1;
                Assert.NotEmpty(PlanningContractValidation.ValidateInstance(answer, request.StructuredOutputSchema!));
                rule["count"] = count;
                return new() { Json = answer };
            }
            Assert.Equal(PlanningConstruction.GlobalPurpose, purpose);
            Assert.Contains("verifiedRule", request.Prompt);
            reviews++;
            reviewTokens += tokens;
            return new() { Json = BusinessReviewProtocolTests.Report("ok") };
        };
        var planner = new HybridWorkflowPlanner();
        var restored = false;
        while (!PlanningStatus.IsTerminal(state.Status) && !PlanningStatus.IsWaiting(state.Status) && state.Revision < 1024)
        {
            state = await planner.AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
            if (!restored && state.Plan?.Root.Tasks.Count >= 8)
            {
                state = PlannerFixture.Clone(state);
                restored = true;
            }
        }
        Assert.True(restored);
        Assert.True(state.Status == PlanningStatus.FinalReview, string.Join(",", state.Diagnostics.Select(d => d.Code)));
        Assert.True(reviews > 0);
        Assert.Equal(1, drafts);
        var tasks = state.Plan!.Root.Tasks;
        Assert.Equal(count, tasks.Count);
        Assert.Equal(tasks[^1].Id, Assert.Single(state.Plan.Root.Outputs).Value.Source);
        var checkpoints = state.Construction!.Checkpoints;
        Assert.All(checkpoints, c => Assert.InRange(c.TaskIds.Count, 0, state.Construction.Limits.MaxTasksPerDraft));
        // The journal sorts identifiers within each span. The plan owns execution order.
        Assert.Equal(tasks.Select(t => t.Id).Order(StringComparer.Ordinal), checkpoints.SelectMany(c => c.TaskIds).Order(StringComparer.Ordinal));
        var lastRule = checkpoints[^1].Step!.RecordedRule!;
        var changed = PlanningConstruction.Clone(state.Plan);
        changed.Root.Tasks[count / 2].Outputs[0].Value.Items[1] = new() { Kind = "string", Text = "exception" };
        Assert.False(PlanningCompactConstruction.MatchesRule(state, changed, lastRule));
        TestContext.Current.TestOutputHelper!.WriteLine($"STATIC tasks={count} drafts={drafts} input={draftTokens} reviews={reviews} reviewInput={reviewTokens} checkpoints={checkpoints.Count}");
        var engine = new WorkflowEngine();
        state = await TestRuntime.ApproveAsync(state, engine, "req_0", "Recorded running balance");
        var doc = new WorkflowCompiler().Compile(WorkflowParser.Parse(state.Yaml!));
        var run = await engine.ExecuteAsync(doc.Workflows[doc.Entrypoint!], new JsonObject(), PlannerFixture.Ct);
        Assert.True(run.Success);
        var results = run.StepResults.Select(step => step.Output!["result"]!.ToString()).ToArray();
        Assert.Equal(count, results.Length);
        var total = 3;
        for (var i = 0; i < count; i++)
        {
            Assert.True(tasks[i].PreserveStep);
            Assert.Equal($"value_{i + 1}", tasks[i].Id);
            var expression = Assert.Single(tasks[i].Outputs).Value;
            if (i > 0) Assert.Equal(tasks[i - 1].Id, expression.Items[0].Source);
            total += start + i;
            Assert.Equal(text ? "root" + new string('Z', i + 1) : total.ToString(System.Globalization.CultureInfo.InvariantCulture), results[i]);
        }
    }
}
