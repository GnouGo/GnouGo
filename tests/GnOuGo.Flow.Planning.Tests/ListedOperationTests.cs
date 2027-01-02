using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class ListedOperationTests
{
    [Theory]
    [InlineData("+7 -2 +1\n-2 *9 /2")]
    [InlineData("+4 -2 then *3")]
    [InlineData("-4 +=7")]
    [InlineData("*3 *9999999999999999999999999999999")]
    [InlineData("+4 -")]
    public void AmbiguousOrMalformedDataCannotSupplyAnOrderedFold(string data) =>
        Assert.Null(PlanningCompactConstruction.OperationList(data));

    [Theory]
    [InlineData(21, false)]
    [InlineData(97, true)]
    [InlineData(503, false)]
    public async Task IndividuallyBoundItemsSurviveRestartAndRequireAReview(int count, bool inspect)
    {
        var entries = Enumerable.Range(1, count).Select(i => "+-*/%"[i % 5] + (i * 21 % 79 + 1).ToString()).ToArray();
        var original = $"Record {count} separate calculations. Start at seven and follow this list in order. Return balance.\n" + string.Join(" ", entries);
        var state = CapturedDecisionExecutionTests.Capture(original);
        var reviews = 0;
        var drafts = 0;
        var runtime = new TestRuntime { SnapshotCheckpoints = false };
        runtime.Respond = (request, purpose) =>
        {
            Assert.InRange(ModelRequestAdmission.EstimateTokens(request), 1, 7999);
            var view = PlanningModelCalls.PromptContext(request.Prompt).Context!;
            JsonObject response;
            if (purpose == PlanningCompactConstruction.IntentPurpose)
            {
                Assert.Equal(count, view["listedItems"]!.GetValue<int>());
                response = JsonNode.Parse("""
                    {"intent":{"singleBlock":{"outputs":[{"name":"balance","type":"number"}],"numberRole":"distinct_recorded_tasks"}}}
                    """)!.AsObject();
            }
            else if (purpose == PlanningConstruction.DraftPurpose)
            {
                drafts++;
                response = JsonNode.Parse("""
                    {"step":{"kind":"applyList","initial":7,"sourceOrder":"left_to_right"}}
                    """)!.AsObject();
            }
            else
            {
                Assert.Equal(PlanningConstruction.GlobalPurpose, purpose);
                if (reviews++ == 0)
                {
                    Assert.True(view["listedExpansion"]!.GetValue<bool>());
                    var aligned = view["checkedSourceItems"]!.AsArray();
                    Assert.Equal(new[] { 1, count - 1, count }, aligned.Select(x => x!["position"]!.GetValue<int>()));
                    foreach (var entry in aligned)
                        Assert.Equal(entries[entry!["position"]!.GetValue<int>() - 1], entry["token"]!.ToString());
                    Assert.Null(view["uniformExpansion"]);
                    Assert.Equal(count, view["recordedSequence"]!["coverage"]!["through"]!.GetValue<int>());
                }
                else Assert.NotNull(view["verification"]);
                response = BusinessReviewProtocolTests.Report("ok");
                if (inspect && reviews == 1)
                {
                    response["decision"]!["verdict"] = "needs_context";
                    response["decision"]!["contextRequests"] = new JsonArray(view["reviewRanges"]![1]!["evidence"]!.DeepClone());
                }
            }
            Assert.Empty(PlanningContractValidation.ValidateInstance(response, request.StructuredOutputSchema!));
            return new() { Json = response };
        };
        var planner = new HybridWorkflowPlanner();
        var restored = false;
        while (!PlanningStatus.IsTerminal(state.Status) && !PlanningStatus.IsWaiting(state.Status) && state.Revision < 1024)
        {
            state = await planner.AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
            if (!restored && state.Construction!.Checkpoints.Count > 0)
            {
                state = PlannerFixture.Clone(state);
                Assert.NotNull(PlanningCompactConstruction.ContinuingRule(state));
                restored = true;
            }
        }
        Assert.True(restored);
        Assert.True(state.Status == PlanningStatus.FinalReview, string.Join(",", state.Diagnostics.Select(d => d.Code)));
        Assert.Equal(1, drafts);
        Assert.Equal(inspect, reviews > 1);
        Assert.Equal(count, state.Plan!.Root.Tasks.Count);
        Assert.True(PlanningCompactConstruction.CoversRecordedRule(state, state.Plan));
        var symbols = new[] { "add", "subtract", "multiply", "divide", "remainder" };
        foreach (var (i, task) in state.Plan.Root.Tasks.Index())
        {
            var expression = task.Outputs.Single().Value;
            Assert.Equal(symbols[(i + 1) % 5], expression.Text);
            Assert.Equal((i + 1) * 21 % 79 + 1, expression.Items[1].Number);
            if (i == 0) Assert.Equal(7, expression.Items[0].Number);
            else Assert.Equal(state.Plan.Root.Tasks[i - 1].Id, expression.Items[0].Source);
        }
        var changed = PlanningConstruction.Clone(state.Plan);
        changed.Root.Tasks.RemoveAt(count / 2);
        Assert.False(PlanningCompactConstruction.CoversRecordedRule(state, changed));
        changed = PlanningConstruction.Clone(state.Plan);
        changed.Root.Tasks[count / 2].Outputs[0].Value.Items[1].Number = -1;
        Assert.False(PlanningCompactConstruction.CoversRecordedRule(state, changed));
    }
}
