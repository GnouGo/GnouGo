using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Planning.Examples;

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
        Assert.Null(PlanningCompactConstruction.RecordedContribution(state, block, 7999));
        Assert.Null(state.Plan);
    }

    [Theory]
    [InlineData(0, 7, false)]
    [InlineData(3, 5, true)]
    [InlineData(2, 11, false)]
    public async Task ConditionalTotalsAndOrderedRowsDependOnAnIsolatedTool(int count, int hours, bool doubleRate)
    {
        var reads = 0;
        var factory = new InMemoryMcpClientFactory();
        var rows = new JsonArray(Enumerable.Range(1, count).Select(i => (JsonNode?)JsonValue.Create(i)).ToArray());
        factory.RegisterServer("independent_source", new()
        {
            Tools = [new()
            {
                Name = "observe", EffectKind = "none",
                InputSchema = JsonNode.Parse("""{"type":"object","properties":{},"additionalProperties":false}""")!,
                OutputSchema = JsonNode.Parse("""
                    {"type":"object","properties":{"hours":{"type":"integer"},"rows":{"type":"array","items":{"type":"integer"}},
                     "doubleRate":{"type":"boolean"},"day":{"type":"string"}},"required":["hours","rows","doubleRate","day"],"additionalProperties":false}
                    """)!
            }],
            ToolHandlers = new() { ["observe"] = _ =>
            {
                reads++;
                return new() { Content = new JsonObject { ["hours"] = hours, ["rows"] = rows.DeepClone(),
                    ["doubleRate"] = doubleRate, ["day"] = "2026-03-14" } };
            } }
        });
        var engine = new WorkflowEngine { McpClientFactory = factory };
        var runtime = new WorkflowPlanningRuntime(engine, (_, _) => Task.CompletedTask);
        var catalog = await TaskPlanCompilerTests.Catalog(runtime);
        static TaskValue Port(string id, string name) => new() { Kind = "output", Source = id, Port = name };
        static TaskValue Product(TaskValue source, int factor) => new() { Kind = "arithmetic", Text = "multiply",
            Items = [source, new() { Kind = "number", Number = factor }] };
        static TaskScope Rate(int factor) => new() { Outputs = [new("minutes", Product(Port("read", "hours"), factor))] };
        var plan = new TaskPlan { Root = new()
        {
            Tasks = [
                new() { Id = "read", Kind = "operation", Objective = "Read recorded work", Operation = catalog.Capabilities.Single(c => c.Method == "observe").Id },
                new() { Id = "bill", Kind = "conditional", Objective = "Convert hours to billable minutes",
                    Condition = Port("read", "doubleRate"), Body = Rate(120), Otherwise = Rate(60) },
                new() { Id = "detail", Kind = "foreach", Objective = "Convert each entry in order", Items = Port("read", "rows"),
                    Body = new() { Outputs = [new("line", Product(new() { Kind = "item" }, 60))] } }
            ],
            Outputs = [new("count", new() { Kind = "array_length", Items = [Port("read", "rows")] }),
                new("minutes", Port("bill", "minutes")), new("lines", Port("detail", "line")), new("day", Port("read", "day"))]
        } };
        var compiled = new TaskPlanCompiler().Compile(plan, catalog);
        Assert.Empty(compiled.Diagnostics);
        Assert.Empty(PlanningExecutableValidation.Validate(compiled.Graph!, catalog));
        var yaml = new PlanningGraphCompiler().Compile(compiled.Graph!, catalog);
        Assert.Empty(await runtime.ValidateAsync(new(yaml, new(), catalog, PlanningGraphCompiler.CapabilityBindings(compiled.Graph!)), PlannerFixture.Ct));
        var result = await LookupCompilationTests.Execute(yaml, new JsonObject(), engine);
        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(1, reads);
        Assert.Equal("2026-03-14", result.Outputs!["day"]!.ToString());
        Assert.Equal(count.ToString(System.Globalization.CultureInfo.InvariantCulture), result.Outputs["count"]!.ToString());
        Assert.Equal((hours * (doubleRate ? 120 : 60)).ToString(System.Globalization.CultureInfo.InvariantCulture), result.Outputs["minutes"]!.ToString());
        Assert.Equal(Enumerable.Range(1, count).Select(i => i * 60), result.Outputs["lines"]!.AsArray().Select(i => int.Parse(i!.ToString(), System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public async Task CapturedLiteralFixtureSelectsTheValueInOneIntentCall()
    {
        var state = Capture("Return the required public numeric result named result with value 42.");
        var runtime = new WorkflowPlanningRuntime(new WorkflowEngine
        {
            LLMClient = new CurrentPlanningFixture.LiteralModel(selectFirstBlock: true)
        }, (_, _) => Task.CompletedTask);
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Equal(1, state.ModelCalls);
        var block = PlanningCompactConstruction.CurrentBlock(state);
        Assert.NotNull(block);
        Assert.Null(block.ExactSteps);
        Assert.Equal("result", Assert.Single(state.Requirements!.Outputs!).Name);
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
        Assert.Null(PlanningCompactConstruction.RecordedContribution(state, block, 7999));
    }

    [Fact]
    public async Task InsufficientHardCallCapacityIsDetectedAfterTheFirstRecordedContribution()
    {
        var state = Capture("Keep 500 distinct operations and return the integer balance.", 64, 300);
        var runtime = new TestRuntime
        {
            Respond = (_, purpose) => purpose == PlanningCompactConstruction.IntentPurpose
                ? new() { Json = JsonNode.Parse("""{"intent":{"singleBlock":{"outputs":[{"name":"balance","type":"integer"}],"numberRole":"distinct_recorded_tasks"}}}""") }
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
    [InlineData("Read https://example.invalid/items/315 for 3 successive operations.", "[3]")]
    [InlineData("Read item #172 and keep 4 recorded operations.", "[4]")]
    [InlineData("Take 14 observations from 7 devices.", "[14,7]")]
    [InlineData("Keep 1 measurement at position 1.", "[1,1]")]
    [InlineData("Collect 31 records. Repeat 31 times for 2 periods.", "[31,31,2]")]
    [InlineData("17 items on 2025-03-04, priced at 8.25. Keep 17", "[17,17]")]
    [InlineData("Sum (2) and [2]. Then perform 3 steps.", "[2,2,3]")]
    [InlineData("Read 7.25 units on 2025-03-04 and record 8 results.", "[8]")]
    public async Task DeclaredCountIsAChoiceAmongSourceLiterals(string source, string domain)
    {
        var state = Capture(source);
        var runtime = new TestRuntime
        {
            Respond = (request, _) =>
            {
                var schema = request.StructuredOutputSchema!;
                var properties = schema["properties"]!["intent"]!["anyOf"]![0]!["properties"]!["singleBlock"]!["properties"]!;
                Assert.Null(properties["sourceQuote"]);
                var page = PlanningRepairPatch.RequestContext(request)["sources"]![0]!;
                var expected = JsonSerializer.Deserialize<int[]>(domain)!;
                if (expected is [var single])
                {
                    Assert.Equal(source, page["text"]!.ToString());
                    Assert.Equal(single.ToString(System.Globalization.CultureInfo.InvariantCulture), page["singleNumber"]!.ToString());
                    Assert.Null(properties["exactSteps"]);
                    Assert.Contains("distinct_recorded_tasks", properties["numberRole"]!["enum"]!.AsArray().Select(v => v!.ToString()));
                    Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(JsonNode.Parse(
                        """{"intent":{"singleBlock":{"outputs":[],"exactSteps":999}}}"""), schema));
                    return new() { Json = JsonNode.Parse("""{"intent":{"index":"detailed_interface"}}""") };
                }
                var numbered = expected.Distinct().Count() != expected.Length;
                var field = numbered ? "exactStepsFrom" : "exactSteps";
                var offered = properties[field]!["anyOf"]![0]!["enum"]!.AsArray();
                if (numbered)
                {
                    Assert.True(JsonNode.DeepEquals(offered, page["countReferences"]));
                    var parts = page["fragmentsV1"]!.AsArray();
                    Assert.Equal(source, string.Concat(parts.Select(row => row![1]!.ToString())));
                    Assert.Equal(expected, offered.Select(option =>
                    {
                        var pair = option!.ToString().Split('@');
                        var fragment = parts[int.Parse(pair[1], System.Globalization.CultureInfo.InvariantCulture) - 1]!;
                        Assert.Equal(pair[0], fragment[1]!.ToString().Trim());
                        return int.Parse(pair[0], System.Globalization.CultureInfo.InvariantCulture);
                    }));
                }
                else
                {
                    Assert.Equal(source, page["text"]!.ToString());
                    Assert.Equal(domain, offered.ToJsonString());
                }
                JsonObject Answer(JsonNode? value) => new() { ["intent"] = new JsonObject
                    { ["singleBlock"] = new JsonObject { ["outputs"] = new JsonArray(), [field] = value } } };
                Assert.Empty(PlanningModelCalls.ValidateResponseFindings(Answer(null), schema));
                Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(Answer(numbered ? "31@999" : JsonValue.Create(999)), schema));
                return new() { Json = JsonNode.Parse("""{"intent":{"index":"detailed_interface"}}""") };
            }
        };
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Diagnostics);
        Assert.Null(PlanningCompactConstruction.CurrentBlock(state));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("31@4", 31)]
    public async Task CountSelectionUsesTheExactOccurrenceWithoutCopyingText(string? selected, int? count)
    {
        const string original = "Read 31 records. Keep 31 tasks. État 👩🏾‍💻.";
        var state = Capture(original);
        var runtime = new TestRuntime { Respond = (request, _) =>
        {
            Assert.Contains("31@2", request.StructuredOutputSchema!.ToJsonString());
            Assert.Contains("31@4", request.StructuredOutputSchema!.ToJsonString());
            var rows = PlanningRepairPatch.RequestContext(request)["sources"]![0]!["fragmentsV1"]!.AsArray();
            Assert.Equal(5, rows.Count);
            Assert.Equal("records. Keep ", rows[2]![1]!.ToString());
            Assert.Equal(original, string.Concat(rows.Select(row => row![1]!.ToString())));
            return new() { Json = JsonSerializer.SerializeToNode(new { intent = new { singleBlock = new
                { outputs = Array.Empty<string>(), exactStepsFrom = selected } } }) };
        } };
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Diagnostics);
        var block = PlanningCompactConstruction.CurrentBlock(PlannerFixture.Clone(state))!;
        Assert.Equal(original, block.Objective);
        Assert.Equal(count, block.ExactSteps);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("31")]
    [InlineData("31 recorded tasks")]
    [InlineData("Keep 131 tasks")]
    [InlineData("Keep 1 task")]
    [InlineData("Read 31 records... Keep 131 tasks")]
    public void ReplayedCountsStillRequireTheirVerbatimCitation(string? quote)
    {
        const string original = "Read 31 records. Keep 131 tasks. Keep 1 task summary.";
        var flat = new JsonObject { ["exactSteps"] = 31, ["sourceQuote"] = quote };
        var nested = new JsonObject { ["exactSteps"] = new JsonObject { ["distinctTasks"] = 31, ["sourceQuote"] = quote } };
        foreach (var choice in new[] { flat, nested })
        {
            var failure = Assert.Throws<PlanningResponseException>(() => HybridWorkflowPlanner.NormalizeCount(choice, original));
            Assert.Equal("CONSTRUCTION_COUNT_EVIDENCE", Assert.Single(failure.Diagnostics).Code);
        }
    }

    [Theory]
    [InlineData("""{"exactSteps":7}""")]
    [InlineData("""{"exactSteps":{"distinctTasks":7,"sourceQuote":"Keep 7 tasks"}}""")]
    [InlineData("""{"exactSteps":7,"sourceQuote":"Keep 7 tasks"}""")]
    public void PreviousIssuedCountShapesStillResolve(string json)
    {
        var choice = JsonNode.Parse(json)!.AsObject();
        HybridWorkflowPlanner.NormalizeCount(choice, "Keep 7 tasks.");
        Assert.Equal(7, choice["exactSteps"]!.GetValue<int>());
    }

    [Fact]
    public async Task MoreThanOneMenuOfCountOccurrencesKeepsDetailedIndexing()
    {
        var state = Capture(string.Concat(Enumerable.Repeat("Keep 3 records. ", 33)));
        var runtime = new TestRuntime { Respond = (request, _) =>
        {
            Assert.DoesNotContain("exactStepsFrom", request.StructuredOutputSchema!.ToJsonString());
            return new() { Json = JsonNode.Parse("""{"intent":{"clauses":[],"remainder":{"kind":"requirement","inputs":[],"outputs":[]}}}""") };
        } };
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Diagnostics);
        Assert.Single(state.Construction!.Compact!.RequirementSources);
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
        Assert.True(facts["everyLinkVerified"]!.GetValue<bool>());
        Assert.Equal(count, facts["returnedPosition"]!.GetValue<int>());
        Assert.Null(PlanningCompactConstruction.RecordedCountFinding(state, plan));
        Assert.Equal((count + 31) / 32, PlanningCompactConstruction.RequiredReviewCalls(state));
        var index = Math.Min(31, count - 1);
        tasks[0].Outputs[0].Value.Items[0].Number = -17;
        tasks[index].Outputs[0].Value.Items[1].Number = -13;
        var projection = PlanningBusinessProjection.Build(state, true, 0, 32);
        Assert.Equal(-17, projection["recordedSequence"]!["initial"]!.GetValue<double>());
        Assert.Equal(count == 1 ? -13 : 1, projection["recordedSequence"]!["firstRightOperand"]!.GetValue<double>());
        var schema = HybridWorkflowPlanner.ConstructionReviewSchema(projection);
        Assert.All(schema["properties"]!["decision"]!["anyOf"]!.AsArray(), branch =>
            Assert.Equal("reason", branch!["properties"]!.AsObject().First().Key));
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

    public static IEnumerable<object[]> Positions => GenericHoldouts.RepairPositions.Select(position => new object[] { position });

    [Theory]
    [MemberData(nameof(Positions))]
    public async Task LocalCorrectionKeepsExactNeighborsAndImmutableAuthority(int position)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        var candidate = state.Construction!.Candidate!;
        candidate.Plan = Chain(500);
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        var slot = $"/tasks/v{position}/outputs/result";
        candidate.AuthorizedPaths = [slot];
        state.Diagnostics = [new("CONSTRUCTION_BUSINESS_REVIEW", slot, $"The operand at position {position} is incorrect.")];
        var authority = PlannerFixture.Clone(state);
        authority.Plan = candidate.Plan;
        authority.RevisionScope = [slot];
        authority.EditablePaths = [slot];
        var request = PlanningConstruction.RepairRequest(state, authority);
        var repair = PlanningRepairPatch.RequestContext(request)["repair"]!;
        var neighbors = Enumerable.Range(Math.Max(1, position - 1), position == 1 ? 2 : 3).ToArray();
        Assert.Equal(neighbors.Select(n => $"v{n}"), repair["tasks"]!.AsArray().Select(task => task!["id"]!.ToString()));
        Assert.Equal(JsonSerializer.Serialize(neighbors), repair["scopes"]![0]!["taskPositions"]!.ToJsonString());
        Assert.Equal(slot, Assert.Single(repair["slots"]!.AsArray())!["location"]!.ToString());
        var issued = PlanningModelCalls.PrepareRequest(state, "replan", request.Prompt, request.StructuredOutputSchema!.AsObject());
        var estimate = ModelRequestAdmission.EstimateTokens(issued);
        TestContext.Current.TestOutputHelper!.WriteLine($"REPAIR position={position} input={estimate} schemaBytes={issued.StructuredOutputSchema!.ToJsonString().Length} " +
            string.Join(" ", PlanningRepairPatch.RequestContext(issued).Select(p => $"{p.Key}={p.Value?.ToJsonString().Length}")));
        Assert.InRange(estimate, 1, 4999);
        Assert.Empty(PlanningContractValidation.ValidateSchema(issued.StructuredOutputSchema!, true));
        var edit = new RepairEdit { Slot = "s0", Action = "replace", Value = JsonNode.Parse(
            """{"kind":"arithmetic","text":"multiply","items":[{"kind":"output","source":"v498","port":"result"},{"kind":"number","number":17}]}""") };
        edit.Value!["items"]![0] = position == 1 ? JsonNode.Parse("""{"kind":"number","number":7}""") :
            new JsonObject { ["kind"] = "output", ["source"] = $"v{position - 1}", ["port"] = "result" };
        var patch = new RepairPatch { Edits = [edit] };
        var corrected = PlanningRepairPatch.Apply(authority, patch, request);
        Assert.Equal(17, corrected.Root.Tasks[position - 1].Outputs[0].Value.Items[1].Number);
        Assert.Equal(position, candidate.Plan.Root.Tasks[position - 1].Outputs[0].Value.Items[1].Number);
        corrected.Root.Tasks[position - 1] = candidate.Plan.Root.Tasks[position - 1];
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
    public Task BoundSessionCompilesReviewsAndRunsEveryRecordedStep(int count) => ExecuteRecorded(count, false);

    [Fact]
    public Task GlobalFindingCorrectsAnEarlierCheckpointAndReviewsTheNewArtifact() => ExecuteRecorded(100, true);

    public static IEnumerable<object[]> Sizes => GenericHoldouts.Lengths.Select(length => new object[] { length });

    [Theory]
    [MemberData(nameof(Sizes))]
    public Task RecordedStringsSurviveReviewRestoreAndExecution(int length) => ExecuteRecorded(length, false, true);

    [Theory]
    [InlineData("Find 500 products.", "quantity")]
    [InlineData("Trouve des produits à moins de 500 euros.", "limit")]
    [InlineData("Analyse 500 fichiers.", "quantity")]
    [InlineData("Repeat the operation 500 times.", "iterations")]
    [InlineData("Read item 500 on 2026-03-14.", "identifier")]
    [InlineData("Read entry at position 500.", "position")]
    [InlineData("Gib den Wert 500 zurück.", "value")]
    public async Task AQuantityDoesNotAuthorizeACountWithoutAnExplicitDecision(string prompt, string role)
    {
        var state = Capture(prompt);
        var runtime = new TestRuntime { Respond = (_, _) => new()
        {
            Json = JsonSerializer.SerializeToNode(new { intent = new { singleBlock = new
                { outputs = new[] { new { name = "amount", type = "integer" } }, numberRole = role } } })
        } };
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        var block = PlanningCompactConstruction.CurrentBlock(state)!;
        Assert.NotNull(block);
        Assert.Null(block.ExactSteps);
        Assert.Null(PlanningCompactConstruction.RecordedContribution(state, block, 7999));
        Assert.Null(PlanningCompactConstruction.RecordedCountFinding(state, Chain(2)));
    }

    [Theory]
    [InlineData("Keep 007 distinct recorded actions.", "007", "distinct_recorded_tasks", 7)]
    [InlineData("Fetch the record for item 007.", "007", "identifier", null)]
    public async Task SingleNumericTokenRetainsItsSpellingAndRequiresAnExplicitRole(string original, string literal, string role, int? count)
    {
        var state = Capture(original);
        var runtime = new TestRuntime { Respond = (request, _) =>
        {
            Assert.Equal(literal, PlanningRepairPatch.RequestContext(request)["sources"]![0]!["singleNumber"]!.ToString());
            return new() { Json = JsonSerializer.SerializeToNode(new { intent = new { singleBlock = new
                { outputs = Array.Empty<string>(), numberRole = role } } }) };
        } };
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Diagnostics);
        var block = PlanningCompactConstruction.CurrentBlock(PlannerFixture.Clone(state))!;
        Assert.Equal(original, block.Objective);
        Assert.Equal(count, block.ExactSteps);
    }

    private static async Task ExecuteRecorded(int count, bool introduceError, bool text = false)
    {
        var state = Capture(text ? $"Start with the literal value_1. Record exactly {count} auditable concatenations. Append x at odd positions and y at even positions. Return the string balance." :
            $"Start at 3. Record exactly {count} tasks. At odd positions add the position and at even positions subtract the position. Return the integer balance.");
        Assert.True(PlanningSessionCreation.CompactWire(state));
        var runtime = new TestRuntime { SnapshotCheckpoints = false };
        var accepted = 0;
        var reviews = 0;
        var corrected = false;
        long maximum = 0;
        runtime.Respond = (request, purpose) =>
        {
            var schema = request.StructuredOutputSchema!;
            Assert.Empty(PlanningContractValidation.ValidateSchema(schema, true));
            var tokens = ModelRequestAdmission.EstimateTokens(request);
            Assert.InRange(tokens, 1, 7999);
            maximum = Math.Max(tokens, maximum);
            if (purpose == PlanningCompactConstruction.IntentPurpose)
            {
                var block = new JsonObject { ["outputs"] = new JsonArray(new JsonObject { ["name"] = "balance", ["type"] = text ? "string" : "integer" }) };
                if (text) block["numberRole"] = "distinct_recorded_tasks";
                else block["exactSteps"] = count;
                return new() { Json = new JsonObject { ["intent"] = new JsonObject { ["singleBlock"] = block } } };
            }
            if (purpose == PlanningConstruction.DraftPurpose)
            {
                var page = PlanningRepairPatch.RequestContext(request);
                Assert.Equal(count, page["declaredSteps"]!.GetValue<int>());
                Assert.Equal(accepted, page["acceptedTasks"]!.GetValue<int>());
                var operations = new JsonArray();
                var step = new JsonObject { ["kind"] = "contribute", ["operations"] = operations };
                if (accepted == 0) step["initial"] = text ? JsonValue.Create("value_1") : JsonValue.Create(3);
                var extent = schema["properties"]!["step"]!["anyOf"]![0]!["properties"]!["operations"]!;
                var length = extent["minItems"]!.GetValue<int>();
                Assert.Equal(length, extent["maxItems"]!.GetValue<int>());
                Assert.InRange(length, 1, count - accepted);
                for (var i = 0; i < length; i++)
                {
                    accepted++;
                    operations.Add(text ? (JsonNode)new JsonObject { ["op"] = "concat", ["operand"] = accepted % 2 == 1 ? "x" : "y" } :
                        new JsonObject { ["op"] = accepted % 2 == 1 ? "add" : "subtract", ["operand"] = introduceError && accepted == 31 ? 999 : accepted });
                }
                return new() { Json = new JsonObject { ["step"] = step } };
            }
            if (introduceError && purpose == "replan")
            {
                Assert.False(corrected);
                var context = PlanningRepairPatch.RequestContext(request);
                var slot = context["repair"]!["slots"]!.AsArray().Single(row => row!["location"]!.ToString() == "/tasks/value_31/outputs/result")!;
                Assert.Contains("999", context["repair"]!["tasks"]!.ToJsonString());
                Assert.NotNull(context["defectProgress"]);
                TestContext.Current.TestOutputHelper!.WriteLine($"CHECKPOINT REPAIR input={tokens}");
                corrected = true;
                var change = JsonNode.Parse("""
                    {"patch":{"edits":[{"action":"replace","value":{"kind":"arithmetic","text":"add","items":[
                        {"kind":"output","source":"value_30","port":"result"},{"kind":"number","number":31}]}}]}}
                    """)!.AsObject();
                change["patch"]!["edits"]![0]!["slot"] = slot["id"]!.DeepClone();
                return new() { Json = PlanningCorpus.Transport(change, schema.AsObject(), schema.AsObject()) };
            }
            Assert.Equal(PlanningConstruction.GlobalPurpose, purpose);
            Assert.Equal(count, accepted);
            if (introduceError && !corrected)
                return new() { Json = JsonNode.Parse("""
                    {"decision":{"verdict":"needs_change","reason":"At position 31 the right operand is 999 instead of 31.",
                        "obligations":["req_0"],"targets":["value_31"]}}
                    """) };
            reviews++;
            if (count > 32)
            {
                var presented = PlanningModelCalls.PromptContext(request.Prompt).Context!;
                var assigned = presented["actions"]!.AsArray();
                Assert.Equal(Math.Min(32, count - (reviews - 1) * 32), assigned.Count);
                Assert.Equal((reviews - 1) * 32 + 1, assigned[0]![0]!.GetValue<int>());
                Assert.NotEmpty(presented["supportingRows"]!.AsArray());
                var assignment = presented["verification"]!["assignment"]!;
                Assert.Equal(Math.Max(0, count - reviews * 32), assignment["rowsAwaitingLaterReview"]!.GetValue<int>());
                Assert.Equal(reviews * 32 >= count ? "assigned_rows_and_final_composition" : "assigned_rows_only",
                    assignment["responsibility"]!.ToString());
            }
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
        Assert.Equal(introduceError, corrected);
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
            if (text)
            {
                Assert.Equal("string_operation", expression.Kind);
                Assert.Equal("concat", expression.Text);
                Assert.Equal(i % 2 == 0 ? "x" : "y", expression.Items[1].Text);
                if (i == 0) Assert.Equal("value_1", expression.Items[0].Text);
                else Assert.Equal(tasks[i - 1].Id, expression.Items[0].Source);
                Assert.Equal((i == 0 ? "value_1" : values[i - 1]) + (i % 2 == 0 ? "x" : "y"), values[i]);
                continue;
            }
            Assert.Equal(i % 2 == 0 ? "add" : "subtract", expression.Text);
            Assert.Equal(i + 1, expression.Items[1].Number);
            if (i == 0) Assert.Equal(3, expression.Items[0].Number);
            else Assert.Equal(tasks[i - 1].Id, expression.Items[0].Source);
            expected += i % 2 == 0 ? i + 1 : -(i + 1);
            Assert.Equal(expected.ToString(System.Globalization.CultureInfo.InvariantCulture), values[i]);
        }
        Assert.Equal(values[^1], run.Outputs!["balance"]!.ToString());
        TestContext.Current.TestOutputHelper!.WriteLine($"WIRE text={text} tasks={count} reviews={reviews} calls={runtime.Calls.Count} max={maximum}");
    }
}
