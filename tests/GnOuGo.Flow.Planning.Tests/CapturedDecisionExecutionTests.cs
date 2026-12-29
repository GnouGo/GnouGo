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

    [Fact]
    public async Task RequiredCallerParameterIsDistinctFromADeclaredConstant()
    {
        var state = Capture("Read the authorized record whose identifier is supplied by the caller. Return the integer remainingDays.");
        var runtime = new TestRuntime
        {
            Respond = (request, _) =>
            {
                var response = JsonNode.Parse("""{"intent":{"parameterizedBlock":{"inputs":[{"name":"identifier","type":"string"}],"outputs":[{"name":"remainingDays","type":"integer"}]}}}""")!;
                Assert.Empty(PlanningModelCalls.ValidateResponseFindings(response, request.StructuredOutputSchema!));
                return new() { Json = response };
            }
        };
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Equal("identifier", Assert.Single(state.Requirements!.Inputs!).Name);
        var block = PlanningCompactConstruction.CurrentBlock(state)!;
        Assert.Null(block.ExactSteps);
        Assert.Null(PlanningCompactConstruction.NumericContribution(state, block, 7999));
    }

    [Fact]
    public async Task InsufficientHardCallCapacityIsDetectedAfterTheFirstRecordedContribution()
    {
        var state = Capture("Keep 500 distinct operations and return the integer balance.", 64, 300);
        var runtime = new TestRuntime
        {
            Respond = (_, purpose) => purpose == PlanningCompactConstruction.IntentPurpose
                ? new() { Json = JsonNode.Parse("""{"intent":{"singleBlock":{"outputs":[{"name":"balance","type":"integer"}],"exactSteps":500}}}""") }
                : new() { Json = JsonSerializer.SerializeToNode(new { step = new { kind = "contribute", initial = 1,
                    operations = Enumerable.Repeat(new { op = "multiply", operand = 1 }, 8) } }) }
        };
        state = await PlannerFixture.RunAsync(runtime, state);
        Assert.Contains(state.Diagnostics, d => d.Code == "CONSTRUCTION_REVIEW_ALLOWANCE");
        Assert.Equal(2, runtime.Calls.Count);
        Assert.Equal(8, state.Plan!.Root.Tasks.Count);
        Assert.Equal(64, state.Request.MaxModelCalls);
        Assert.Equal(300, state.Request.Policy.MaxStepsTotal);
    }

    [Theory]
    [InlineData("Take 14 observations from 7 devices.", "[14,7]")]
    [InlineData("Keep 1 measurement at position 1.", "[1]")]
    [InlineData("Collect 31 records. Repeat 31 times for 2 periods.", "[31,2]")]
    public async Task DeclaredCountIsAChoiceAmongSourceLiterals(string source, string domain)
    {
        var state = Capture(source);
        var runtime = new TestRuntime
        {
            Respond = (request, _) =>
            {
                var schema = request.StructuredOutputSchema!;
                var counts = schema["properties"]!["intent"]!["anyOf"]![0]!["properties"]!["singleBlock"]!
                    ["properties"]!["exactSteps"]!["anyOf"]![0]!["enum"]!;
                Assert.Equal(domain, counts.ToJsonString());
                Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(JsonNode.Parse(
                    """{"intent":{"singleBlock":{"outputs":[],"exactSteps":2024803265}}}"""), schema));
                return new() { Json = JsonNode.Parse("""{"intent":{"index":"detailed_interface"}}""") };
            }
        };
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Null(PlanningCompactConstruction.CurrentBlock(state));
    }

    private static TaskPlan Chain(int count)
    {
        var plan = new TaskPlan();
        for (var i = 1; i <= count; i++)
            plan.Root.Tasks.Add(new() { Id = $"v{i}", Kind = "value", Objective = $"multiply {i}", PreserveStep = true,
                Outputs = [new("result", new() { Kind = "arithmetic", Text = "multiply", Items = [
                    i == 1 ? new() { Kind = "number", Number = 7 } : new() { Kind = "output", Source = $"v{i - 1}", Port = "result" },
                    new() { Kind = "number", Number = i }] })] });
        plan.Root.Outputs = [new("balance", new() { Kind = "output", Source = $"v{count}", Port = "result" })];
        return plan;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(100)]
    [InlineData(250)]
    [InlineData(500)]
    public async Task RecordedFactsRequireEveryLinkAndTheActualPublicProducer(int count)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        var candidate = state.Construction!.Candidate!;
        candidate.Extension.Complete = true;
        candidate.Plan = Chain(count);
        PlanningCompactConstruction.CurrentBlock(state)!.ExactSteps = count;
        var plan = candidate.Plan;
        var tasks = plan.Root.Tasks;
        var facts = PlanningBusinessProjection.RecordedSequence(plan)!;
        Assert.Equal(count - 1, facts["checkedPreviousResultLinks"]!.GetValue<int>());
        Assert.Equal(count, facts["returnedPosition"]!.GetValue<int>());
        Assert.Null(PlanningCompactConstruction.RecordedCountFinding(state, plan));
        Assert.Equal((count + 31) / 32, PlanningCompactConstruction.RequiredReviewCalls(state));
        var index = Math.Min(31, count - 1);
        tasks[0].Outputs[0].Value.Items[0].Number = -17;
        tasks[index].Outputs[0].Value.Items[1].Number = -13;
        var projection = PlanningBusinessProjection.Build(state, true, 0, 32);
        Assert.Equal(-17, projection["recordedSequence"]!["initial"]!.GetValue<double>());
        Assert.Contains("-13", projection["actions"]!.ToJsonString());
        var wrong = Chain(count);
        wrong.Root.Outputs[0].Value.Source = count == 1 ? "missing" : "v1";
        Assert.Null(PlanningBusinessProjection.RecordedSequence(wrong));
        if (count > 1)
        {
            wrong = Chain(count);
            wrong.Root.Tasks[Math.Min(count - 1, 32)].Outputs[0].Value.Items[0].Source = count > 2 ? "v1" : "missing";
            Assert.Null(PlanningBusinessProjection.RecordedSequence(wrong));
        }
        var original = tasks[index];
        tasks.Insert(index, original);
        Assert.Null(PlanningBusinessProjection.RecordedSequence(plan));
        Assert.NotNull(PlanningCompactConstruction.RecordedCountFinding(state, plan));
        tasks.RemoveRange(index, 2);
        Assert.Null(PlanningBusinessProjection.RecordedSequence(plan));
        Assert.NotNull(PlanningCompactConstruction.RecordedCountFinding(state, plan));
        tasks.Insert(index, original);
        original.Outputs[0] = new("result", new() { Kind = "number", Number = 42 });
        Assert.Null(PlanningBusinessProjection.RecordedSequence(plan));
    }

    [Fact]
    public async Task OrderedReviewPricesTheCompleteNextReadAndRestoresEveryRetainedDeclaration()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        var candidate = state.Construction!.Candidate!;
        candidate.Plan = Chain(500);
        candidate.Extension.Complete = true;
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        const string purpose = PlanningConstruction.GlobalPurpose;
        var (_, request) = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, true);
        var reads = request.StructuredOutputSchema!["properties"]!["decision"]!["anyOf"]!.AsArray()
            .Single(branch => branch!["properties"]!["contextRequests"] is not null)!["properties"]!["contextRequests"]!;
        Assert.Equal(1, reads["maxItems"]!.GetValue<int>());
        var offered = reads["items"]!["enum"]!.AsArray().Select(id => id!.ToString()).Where(id => id.StartsWith("task:v", StringComparison.Ordinal)).ToArray();
        Assert.True(offered.Length >= 8);
        var captured = new List<long>();
        foreach (var address in offered.Take(8))
            PlanningConstruction.LoadEvidence(state, [address], followup: probe =>
            {
                var next = HybridWorkflowPlanner.CreateConstructionReviewRequest(probe, true).Request;
                var wire = PlanningModelCalls.PrepareRequest(probe, purpose, next.Prompt, next.StructuredOutputSchema!.AsObject(),
                    probe.Construction!.Limits.ReviewOutputTokens, null, out var map);
                captured.Add(ModelRequestAdmission.EstimateTokens(wire));
                var canonical = PlanningModelCalls.CanonicalEvidenceRequest(new()
                    { Id = wire.ClientRequestId!, Request = wire, EvidenceAddresses = map });
                var restored = PlanningRepairPatch.RequestContext(canonical);
                Assert.Equal(captured.Count, restored["evidence"]!.AsObject().Count);
                Assert.Equal(address[5..], restored["evidence"]![address]!["id"]!.ToString());
                return wire;
            }, purpose: purpose);
        Assert.Equal(8, state.Construction.Evidence!.Count);
        Assert.InRange(captured.Max(), 1, 7999);
        TestContext.Current.TestOutputHelper!.WriteLine($"EVIDENCE reads={captured.Count} max={captured.Max()}");
    }

    [Fact]
    public async Task LastLocalCorrectionKeepsExactNeighborsAndImmutableAuthority()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        var candidate = state.Construction!.Candidate!;
        candidate.Plan = Chain(500);
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        const string slot = "/tasks/v499/outputs/result";
        candidate.AuthorizedPaths = [slot];
        state.Diagnostics = [new("CONSTRUCTION_BUSINESS_REVIEW", slot, "The operand at position 499 is incorrect.")];
        var authority = PlannerFixture.Clone(state);
        authority.Plan = candidate.Plan;
        authority.RevisionScope = [slot];
        authority.EditablePaths = [slot];
        var request = PlanningConstruction.RepairRequest(state, authority);
        var repair = PlanningRepairPatch.RequestContext(request)["repair"]!;
        Assert.Equal(new[] { "v498", "v499", "v500" }, repair["tasks"]!.AsArray().Select(task => task!["id"]!.ToString()));
        Assert.Equal("[498,499,500]", repair["scopes"]![0]!["taskPositions"]!.ToJsonString());
        Assert.Equal(slot, Assert.Single(repair["slots"]!.AsArray())!["location"]!.ToString());
        var issued = PlanningModelCalls.PrepareRequest(state, "replan", request.Prompt, request.StructuredOutputSchema!.AsObject());
        var estimate = ModelRequestAdmission.EstimateTokens(issued);
        TestContext.Current.TestOutputHelper!.WriteLine($"REPAIR input={estimate} schemaBytes={issued.StructuredOutputSchema!.ToJsonString().Length} " +
            string.Join(" ", PlanningRepairPatch.RequestContext(issued).Select(p => $"{p.Key}={p.Value?.ToJsonString().Length}")));
        Assert.InRange(estimate, 1, 4999);
        Assert.Empty(PlanningContractValidation.ValidateSchema(issued.StructuredOutputSchema!, true));
        var edit = new RepairEdit { Slot = "s0", Action = "replace", Value = JsonNode.Parse(
            """{"kind":"arithmetic","text":"multiply","items":[{"kind":"output","source":"v498","port":"result"},{"kind":"number","number":17}]}""") };
        var patch = new RepairPatch { Edits = [edit] };
        var corrected = PlanningRepairPatch.Apply(authority, patch, request);
        Assert.Equal(17, corrected.Root.Tasks[498].Outputs[0].Value.Items[1].Number);
        Assert.Equal(499, candidate.Plan.Root.Tasks[498].Outputs[0].Value.Items[1].Number);
        corrected.Root.Tasks[498] = candidate.Plan.Root.Tasks[498];
        Assert.Equal(candidate.Hash, PlanningConstruction.Hash(corrected));
        edit.Slot = "s1";
        Assert.Throws<PlanningResponseException>(() => PlanningRepairPatch.Apply(authority, patch, request));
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
