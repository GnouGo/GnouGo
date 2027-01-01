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
    [InlineData(500, 1, false, true)]
    [InlineData(35, 7, false)]
    [InlineData(21, 2, false, false, "subtract")]
    [InlineData(17, 0, true)]
    public async Task OneExplicitRuleSurvivesRestoreAndEveryIntermediateResultIsRecorded(int count, int start, bool text, bool explicitList = false, string op = "add")
    {
        var quote = text ? "Append the literal Z at every position" : $"{op} the current index at every position starting at {start}";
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
                drafts++;
                if (explicitList)
                {
                    var page = PlanningRepairPatch.RequestContext(request);
                    var offset = page["acceptedTasks"]!.GetValue<int>();
                    var size = request.StructuredOutputSchema!["properties"]!["step"]!["anyOf"]![0]!["properties"]!["operations"]!["minItems"]!.GetValue<int>();
                    var items = new JsonArray();
                    for (int i = 0; i < size; i++)
                        items.Add((JsonNode)new JsonObject { ["op"] = "add", ["operand"] = start + offset + i });
                    var step = new JsonObject { ["kind"] = "contribute", ["operations"] = items };
                    if (offset == 0) step["initial"] = 3;
                    return new() { Json = new JsonObject { ["step"] = step } };
                }
                Assert.Equal(1, drafts);
                var rule = new JsonObject
                {
                    ["source"] = quote, ["count"] = count, ["firstIndex"] = start,
                    ["op"] = text ? "concat" : op,
                    ["operand"] = text ? new JsonObject { ["kind"] = "string", ["text"] = "Z" } : new JsonObject { ["kind"] = "index" }
                };
                var answer = new JsonObject { ["step"] = new JsonObject { ["kind"] = "repeat",
                    ["initial"] = text ? JsonValue.Create("root") : JsonValue.Create(3), ["repeat"] = rule } };
                Assert.Empty(PlanningContractValidation.ValidateInstance(answer, request.StructuredOutputSchema!));
                var oldAction = answer["step"]!.DeepClone();
                oldAction["kind"] = "contribute";
                var oldChoice = PlanningCompactConstruction.ReadContribution(PlanningCompactConstruction.CloneTransitionState(state), request, oldAction);
                Assert.Equal(count, oldChoice.Step.RecordedRule!.Count);
                rule["count"] = count + 1;
                Assert.NotEmpty(PlanningContractValidation.ValidateInstance(answer, request.StructuredOutputSchema!));
                rule["count"] = count;
                return new() { Json = answer };
            }
            Assert.Equal(PlanningConstruction.GlobalPurpose, purpose);
            if (explicitList) Assert.DoesNotContain("verifiedRule", request.Prompt);
            else
            {
                Assert.Contains("verifiedRule", request.Prompt);
                var view = PlanningModelCalls.PromptContext(request.Prompt).Context!;
                var coverage = view["recordedSequence"]!["coverage"]!.AsObject();
                Assert.Equal(count, coverage["through"]!.GetValue<int>());
                Assert.Equal(count - 1, coverage["predecessorLinks"]!.GetValue<int>());
                Assert.Empty(coverage["exceptions"]!.AsArray());
                Assert.Null(view["actions"]);
                Assert.NotNull(view["illustrations"]);
                var positions = view["boundaryPositions"]!.AsArray().Select(p => p!.GetValue<int>()).ToArray();
                Assert.Equal(1, positions[0]);
                Assert.Equal(count, positions[^1]);
                var samples = view["illustrations"]!.AsArray();
                Assert.Equal(positions.Length, samples.Count);
                if (view.ContainsKey("valueScope"))
                {
                    Assert.Equal(positions, samples.Select(row => row![0]!.GetValue<int>()));
                    if (!text)
                        Assert.Equal(positions.Select(position => start + position - 1), samples.Select(row => row![4]!.GetValue<int>()));
                    PlanningBusinessReviewPresentation.RestoreValueRows(view);
                }
            }
            if (op == "subtract")
                Assert.Empty(PlanningModelCalls.PromptContext(request.Prompt).Context!["independent"]!["conflicts"]!.AsArray());
            if (request.Prompt.Contains(PlanningBusinessReviewPresentation.RuleRows, StringComparison.Ordinal))
            {
                var presented = PlanningModelCalls.PromptContext(request.Prompt).Context!;
                var operand = presented["recordedSequence"]!["verifiedRule"]!["operand"]!.AsObject();
                Assert.Equal(text ? "string" : "index", operand["kind"]!.ToString());
                Assert.Equal(text ? 2 : 1, operand.Count);
                if (text) Assert.Equal("Z", operand["text"]!.ToString());
                var assigned = presented["actions"]!.AsArray();
                Assert.InRange(assigned.Count, 1, PlanningBusinessProjection.RulePageSize);
                Assert.Equal(5, assigned[0]!.AsArray().Count);
                Assert.All(assigned.Skip(1), row => Assert.Equal(3, row!.AsArray().Count));
                var split = presented.ContainsKey("supportingRows");
                var corrupt = presented.DeepClone().AsObject();
                corrupt["actions"]![1]![0] = 0;
                Assert.Throws<PlanningConflictException>(() => PlanningBusinessReviewPresentation.RestoreValueRows(corrupt, split, rule: true));
                PlanningBusinessReviewPresentation.RestoreValueRows(presented, split, rule: true);
                Assert.All(presented["actions"]!.AsArray(), task => Assert.Equal("value", task!["kind"]!.ToString()));
            }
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
                if (op == "subtract")
                {
                    var source = state.Construction!.Compact!.Sources.Single(s => s.Kind == "page");
                    var request = PlanningCompactConstruction.ReadingRequest(state, source, [])!;
                    var claim = new JsonObject { ["role"] = "count", ["source"] = count.ToString(System.Globalization.CultureInfo.InvariantCulture) };
                    PlanningCompactConstruction.AcceptReading(state, request, new() { ["claims"] = new JsonArray(claim) });
                }
                if (!explicitList)
                {
                    Assert.NotNull(PlanningCompactConstruction.ContinuingRule(state));
                    var interrupted = PlannerFixture.Clone(state);
                    interrupted.PendingCall = new() { Id = "uncertain" };
                    Assert.Null(PlanningCompactConstruction.ContinuingRule(interrupted));
                    var reduced = PlannerFixture.Clone(state);
                    reduced.Request.Policy.MaxStepsTotal = count - 1;
                    Assert.Null(PlanningCompactConstruction.ContinuingRule(reduced));
                    var edited = PlannerFixture.Clone(state);
                    edited.Plan!.Root.Tasks[0].Objective += " altered";
                    Assert.Null(PlanningCompactConstruction.ContinuingRule(edited));
                }
                restored = true;
            }
        }
        Assert.True(restored);
        Assert.True(state.Status == PlanningStatus.FinalReview, string.Join(",", state.Diagnostics.Select(d => d.Code)));
        Assert.True(reviews > 0);
        if (!explicitList) Assert.Equal(1, reviews);
        if (explicitList) Assert.True(drafts > 1);
        else Assert.Equal(1, drafts);
        var tasks = state.Plan!.Root.Tasks;
        Assert.Equal(count, tasks.Count);
        Assert.Equal(tasks[^1].Id, Assert.Single(state.Plan.Root.Outputs).Value.Source);
        var checkpoints = state.Construction!.Checkpoints;
        Assert.All(checkpoints, c => Assert.InRange(c.TaskIds.Count, 0, state.Construction.Limits.MaxTasksPerDraft));
        // The journal sorts identifiers within each span. The plan owns execution order.
        Assert.Equal(tasks.Select(t => t.Id).Order(StringComparer.Ordinal), checkpoints.SelectMany(c => c.TaskIds).Order(StringComparer.Ordinal));
        if (!explicitList) CheckException(state, count);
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
            total += op == "subtract" ? -(start + i) : start + i;
            Assert.Equal(text ? "root" + new string('Z', i + 1) : total.ToString(System.Globalization.CultureInfo.InvariantCulture), results[i]);
        }
    }

    private static void CheckException(PlanningSession state, int count)
    {
        var lastRule = state.Construction!.Checkpoints[^1].Step!.RecordedRule!;
        Assert.True(PlanningCompactConstruction.CoversRecordedRule(state, state.Plan!));
        var corrupt = PlannerFixture.Clone(state);
        corrupt.Construction!.Checkpoints[0].Fragment["tasks"]![0]!["objective"] = "changed";
        Assert.False(HybridWorkflowPlanner.ConstructionArtifactReviewValid(corrupt));
        Assert.False(PlanningCompactConstruction.MatchesRule(state, state.Plan!, lastRule with { Count = count - 1 }));
        var changed = PlanningConstruction.Clone(state.Plan!);
        changed.Root.Tasks[count / 2].Outputs[0].Value.Text = "divide";
        Assert.False(PlanningCompactConstruction.CoversRecordedRule(state, changed));
        changed = PlanningConstruction.Clone(state.Plan!);
        changed.Root.Tasks[count / 2].Outputs[0].Value.Items[0].Source = changed.Root.Tasks[0].Id;
        Assert.False(PlanningCompactConstruction.CoversRecordedRule(state, changed));
        changed = PlanningConstruction.Clone(state.Plan!);
        changed.Root.Tasks[count / 2].Outputs[0].Value.Items[1] = new() { Kind = "string", Text = "exception" };
        Assert.False(PlanningCompactConstruction.MatchesRule(state, changed, lastRule));
    }
}
