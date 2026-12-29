using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Planning.Examples;

namespace GnOuGo.Flow.Planning.Tests;

public sealed partial class CompactDeferredBindingTests
{
    // A projection probe only. No injected plan is counted as a convergence run.
    [Theory]
    [InlineData(5)]
    [InlineData(20)]
    [InlineData(50)]
    [InlineData(80)]
    [InlineData(160)]
    [InlineData(500)]
    public void LocalRequestWithIndependentCheckpoints(int count)
    {
        var (state, _) = Ready(false, smallContext: true);
        var construction = state.Construction!;
        var compact = construction.Compact!;
        for (var i = 0; i < count; i++)
        {
            var task = $"task_{i:D3}";
            var block = $"other_{i:D3}";
            state.Plan!.Root.Tasks.Add(new() { Id = task, Kind = "value", Objective = "Keep the independent record.",
                Outputs = [new("value", new() { Kind = "number", Number = i })] });
            compact.Blocks!.Add(new() { Id = block, Objective = $"Independent block {i}", RequirementIds = [$"past_{i}"],
                ExpectedResults = ["An independent measurement"], SuccessCriteria = ["Preserve the individual observation."] });
            construction.Checkpoints.Add(new() { Sequence = i + 1, TaskIds = [task],
                Step = new() { Id = $"prior_{i}", Scope = "/root", BlockId = block, Kind = "value" } });
        }
        PlanningCompactConstruction.CurrentBlock(state)!.Dependencies.Add(new() { ResultId = "result:other_002", Reason = "Use this measurement." });
        const string purpose = PlanningCompactConstruction.ImplementationPurpose;
        var offer = PlanningCompactConstruction.ImplementationRequest(state);
        var request = PlanningModelCalls.PrepareRequest(state, purpose, offer.Prompt, offer.StructuredOutputSchema!.AsObject());
        var measurement = PlanningRequestMeasurements.Measure(request, purpose, PlanningConstructionInputPolicy.EffectiveLimit(state.Request, purpose));
        TestContext.Current.TestOutputHelper!.WriteLine($"LOCAL {count} {measurement.CompleteRequestBytes} {measurement.EstimatedInputTokens}");
        Assert.Contains("result:other_002", request.Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Independent block 4", request.Prompt, StringComparison.Ordinal);
        Assert.InRange(measurement.EstimatedInputTokens, 1, Math.Min(measurement.InputLimit, 4000));
        compact.CurrentStep = null;
        compact.CurrentBlockId = null;
        var select = PlanningCompactConstruction.SelectionRequest(state);
        const string selection = PlanningCompactConstruction.SelectPurpose;
        var issued = PlanningModelCalls.PrepareRequest(state, selection, select.Prompt, select.StructuredOutputSchema!.AsObject());
        var estimate = ModelRequestAdmission.EstimateTokens(issued);
        TestContext.Current.TestOutputHelper!.WriteLine($"SELECT {count} {JsonSerializer.SerializeToUtf8Bytes(issued, PlanningJsonContext.Default.LLMRequest).Length} {estimate}");
        Assert.InRange(estimate, 1, 4000);
        var context = PlanningCompactConstruction.SelectionContext(state);
        var next = context["overallProgress"]!["nextResults"]!.ToString();
        Assert.Contains(next, select.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        PlanningConstruction.LoadEvidence(state, [next]);
        var second = PlanningCompactConstruction.SelectionContext(PlannerFixture.Clone(state));
        Assert.Empty(context["availableResults"]!.AsArray().Select(r => r!["id"]!.ToString())
            .Intersect(second["availableResults"]!.AsArray().Select(r => r!["id"]!.ToString())));
        Assert.Contains($"result:other_{count - 5:D3}", second["availableResults"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(5, 20)]
    [InlineData(10, 50)]
    [InlineData(20, 100)]
    [InlineData(40, 5)]
    [InlineData(80, 20)]
    [InlineData(160, 100)]
    [InlineData(1, 5, 4000)]
    [InlineData(1, 5, 8000)]
    [InlineData(1, 5, 12000)]
    [InlineData(1, 5, 16000)]
    [InlineData(1, 5, 4096, 512)]
    [InlineData(1, 5, 8192)]
    [InlineData(1, 5, 12288)]
    [InlineData(1, 5, 16384)]
    [InlineData(40, 100)]
    public Task AdaptiveScale(int count, int catalogSize, int ceiling = 0, int outputLimit = 0) =>
        RunChain(count, catalogSize, ceiling, outputLimit, strict: false);

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(40)]
    [InlineData(80)]
    [InlineData(160)]
    [InlineData(50)]
    [InlineData(100)]
    [InlineData(250)]
    [InlineData(500)]
    public Task StrictScale(int count) => RunChain(count, 20, 8000, 0, strict: true);

    [Theory]
    [InlineData(1, true)]
    [InlineData(5, true)]
    [InlineData(10, true)]
    [InlineData(20, true)]
    [InlineData(50, true)]
    [InlineData(100, true)]
    [InlineData(250, true)]
    [InlineData(500, true)]
    [InlineData(1, false)]
    [InlineData(5, false)]
    [InlineData(10, false)]
    [InlineData(20, false)]
    [InlineData(50, false)]
    [InlineData(100, false)]
    [InlineData(250, false)]
    [InlineData(500, false)]
    public Task CapturedScale(int count, bool diagnostic) => RunChain(count, 20, 0, 0, strict: false, diagnostic: diagnostic);

    [Theory]
    [InlineData(0)]
    [InlineData(250)]
    [InlineData(499)]
    [InlineData(0, 250, 499)]
    public Task LargeRepairPositions(params int[] positions) =>
        RunChain(500, 20, 0, 0, strict: true, repair: true, independent: true, restore: false, faults: positions);

    [Theory]
    [InlineData(20)]
    [InlineData(40)]
    [InlineData(80)]
    [InlineData(160)]
    [InlineData(250)]
    [InlineData(500)]
    public Task InMemoryScale(int count) => RunChain(count, 20, 8000, 0, strict: true, restore: false);

    [Theory]
    [InlineData(20)]
    [InlineData(500)]
    public Task RepairWrongProducer(int count) => RunChain(count, 20, 8000, 0, strict: true, repair: true);

    [Theory]
    [InlineData(5)]
    [InlineData(500)]
    public Task CrossBlockSuccessor(int count) => RunChain(count, 1, 8000, 0, strict: true, repair: true, split: true);

    [Fact]
    public Task IndependentReadsWithRepair() => RunChain(500, 20, 8000, 0, strict: true, repair: true, independent: true);

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    [InlineData(40)]
    [InlineData(60)]
    [InlineData(79)]
    [InlineData(20, 60)]
    public Task RepairPositions(int first, int second = -1) =>
        RunChain(80, 20, 8000, 0, strict: true, repair: true, independent: true, restore: false,
            faults: second < 0 ? [first] : [first, second]);

    [Theory]
    [InlineData(20)]
    [InlineData(500)]
    public Task ReviewedBranches(int count) => RunChain(count, 1, 8000, 0, strict: true, branches: new Fork(count));

    [Theory]
    [InlineData(30, 3)]
    [InlineData(500, 50)]
    public Task IndependentBatches(int count, int blocks) =>
        RunChain(count, 1, 8000, 0, strict: true, independent: true, restore: false, batches: blocks);

    // A seed, four independently reviewed traversals and a left fold over their terminal records.
    // The execution oracle uses lengths and strings only, independently of generated task IDs.
    private sealed class Fork(int count)
    {
        private int[] Lengths { get; } = new[] { -2, -1, 1, 2 }.Select(delta => (count - 4) / 4 + delta).ToArray();
        private int[] Ends => [1, .. Enumerable.Range(1, 4).Select(n => 1 + Lengths.Take(n).Sum()), count];
        internal string Goal => $"Make exactly {count} successor reads. Take one successor from start. From that seed follow " +
            $"four independent paths of {string.Join(", ", Lengths)} links in order. Combine their ends from left to right " +
            "with three more successor reads using the next end as other. Return the last string as result.";
        internal bool StartsBlock(int done) => Ends.Contains(done);
        internal IEnumerable<string> RequiredProducers(int done) => done == count - 3
            ? Ends[1..5].Select(end => $"n{end - 1}") : [StartsBlock(done) ? "n0" : $"n{done - 1}"];
        internal int Remaining(int done) => Ends.First(end => end > done) - done;
        internal List<TaskOutput> Arguments(int i)
        {
            if (i == 0) return [new("target", new() { Kind = "string", Text = "start" })];
            if (i < count - 3) return [new("target", Link(StartsBlock(i) ? 0 : i - 1))];
            var pair = i - count + 3;
            return [new("target", Link(pair == 0 ? Ends[1] - 1 : i - 1)), new("other", Link(Ends[pair + 2] - 1))];

            static TaskValue Link(int n) => new() { Kind = "output", Source = $"n{n}", Port = "next" };
        }

        internal JsonObject Select(JsonObject page, int done)
        {
            var index = Array.IndexOf(Ends, done);
            Assert.InRange(index, 0, 4);
            var business = index < 4 ? $"Follow {Lengths[index]} links from the seed." : "Combine the four ends in order.";
            var dependencies = new JsonArray();
            foreach (var name in index < 4 ? new[] { "Seed" } : ["End 1", "End 2", "End 3", "End 4"])
            {
                var producer = page["availableResults"]!.AsArray().Single(row => row!["plannedResults"]![0]!.ToString() == name);
                dependencies.Add(new JsonObject { ["resultId"] = producer!["id"]!.DeepClone(), ["reason"] = $"Use {name}." });
            }
            return new JsonObject { ["action"] = new JsonObject { ["kind"] = "block", ["block"] = new JsonObject
            {
                ["objective"] = business, ["requirementIds"] = new JsonArray("req_0"), ["informationNeeds"] = new JsonArray(),
                ["expectedResults"] = new JsonArray(index < 4 ? $"End {index + 1}" : "Combined result"),
                ["dependencies"] = dependencies, ["successCriteria"] = new JsonArray(business)
            } } };
        }

        internal void VerifyReview(JsonArray actions, JsonNode? span, bool global, int done, int start)
        {
            var length = global ? count : done == 1 ? 1 : 1 + Lengths[Array.IndexOf(Ends, done) - 1];
            var from = span?["offset"]?.GetValue<int>() ?? 0;
            var end = span?["end"]?.GetValue<int>() ?? length;
            Assert.Equal(length, span?["total"]?.GetValue<int>() ?? actions.Count);
            // Match the exact ordered set of supporting producers and primary IDs, including
            // branches whose supporting seed falls outside the current review window.
            var visible = Enumerable.Range(from, end - from).ToHashSet();
            if (from > 0) visible.Add(from - 1);
            if (end == length) visible.Add(0);
            foreach (var i in visible.ToArray())
            {
                if (i == 0) continue;
                if (!global) { visible.Add(i - 1); continue; }
                if (i >= count - 3)
                {
                    if (i == count - 3) visible.Add(Ends[1] - 1);
                    else visible.Add(i - 1);
                    visible.Add(Ends[i - count + 5] - 1);
                }
                else visible.Add(StartsBlock(i) ? 0 : i - 1);
            }
            Assert.Equal(visible.Count, actions.Count);
            var ids = visible.Order().Zip(actions).ToDictionary(x => x.First, x => x.Second!["id"]!.ToString());
            for (var i = from; i < end; i++)
            {
                var args = actions[start + i - from]!["arguments"]!.AsArray();
                string Source(string name)
                {
                    var value = args.Single(a => a!["name"]!.ToString() == name)!["value"]!;
                    return (value is JsonArray packed ? packed[1] : value[i == 0 ? "text" : "source"])!.ToString();
                }
                if (global && i >= count - 3)
                {
                    Assert.Equal(ids[i == count - 3 ? Ends[1] - 1 : i - 1], Source("target"));
                    Assert.Equal(ids[Ends[i - count + 5] - 1], Source("other"));
                }
                else Assert.Equal(i == 0 ? "start" : ids[global && StartsBlock(i) ? 0 : i - 1], Source("target"));
            }
        }

        internal void VerifyExecution(List<string> invoked, string result)
        {
            var expected = new List<string> { "start" };
            foreach (var length in Lengths)
                for (var n = 1; n <= length; n++) expected.Add("start" + new string('.', n));
            var tails = Lengths.Select(n => "start" + new string('.', n + 1)).ToArray();
            var combined = tails[0];
            foreach (var next in tails.Skip(1))
            {
                expected.Add(combined + "/" + next);
                combined = expected[^1] + ".";
            }
            Assert.Equal(expected, invoked);
            Assert.Equal(combined, result);
        }
    }

    private static async Task RunChain(int count, int catalogSize, int ceiling, int outputLimit, bool strict, bool repair = false,
        bool split = false, bool independent = false, Fork? branches = null, bool restore = true, int[]? faults = null, int batches = 1, bool diagnostic = false)
    {
        faults ??= repair ? [count - 1] : [];
        var perBatch = count / batches;
        string BatchGoal(int number) => $"Read batch {number} of {batches} with {perBatch} independent lookups from start.";
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        var allocation = GC.GetTotalAllocatedBytes();
        var guard = new RejectInference();
        var factory = new InMemoryMcpClientFactory();
        var invoked = new List<string>();
        var method = count % 3 == 1 ? "follow" : "advance";
        var inputs = Contract().InputSchema.DeepClone();
        if (branches is not null) inputs["properties"]!["other"] = new JsonObject { ["type"] = "string" };
        factory.RegisterServer("records", new() { Tools = [new() { Name = method, Description = branches is null
                ? "Read the successor of a record." : "Read the successor of target, appending other after a slash first when supplied.",
            InputSchema = inputs,
            OutputSchema = JsonNode.Parse("""{"type":"object","properties":{"next":{"type":"string"}},"required":["next"],"additionalProperties":false}""")!,
            EffectKind = "read" }], ToolHandlers = new() { [method] = input =>
            {
                invoked.Add(input!["target"]!.ToString() + (input["other"] is { } other ? "/" + other : ""));
                return new() { Content = new JsonObject { ["next"] = invoked[^1] + "." } };
            } } });
        var engine = new WorkflowEngine { LLMClient = guard, McpClientFactory = factory, HumanInputProvider = new PlanningCorpus.Human(true) };
        var runtime = new TestRuntime(engine) { SnapshotCheckpoints = restore };
        var goal = branches?.Goal ?? (independent ? $"Make exactly {count} successor reads, each independently from start. Return the last string as result."
            : $"Follow exactly {count} successor links from start and return the final string as result.");
        var (state, _) = Ready(true, goal, strict);
        if (batches > 1)
        {
            var first = PlanningCompactConstruction.CurrentBlock(state)!;
            first.Objective = BatchGoal(1);
            first.ExpectedResults = ["Batch 1"];
            first.SuccessCriteria = [first.Objective];
        }
        if (ceiling != 0)
            state.Request.Generation.MaxInputTokensPerRequest = Math.Min(ceiling, state.Request.Generation.MaxInputTokensPerRequest);
        if (outputLimit != 0) state.Request.Generation.MaxOutputTokens = outputLimit;
        state.Catalog = await TaskPlanCompilerTests.Catalog(runtime.Actual);
        if (diagnostic) state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        var windowed = strict || count > 160;
        if (windowed)
        {
            Assert.Equal(diagnostic, PlanningTokenThresholds.OptimizationAdvisory(state.Request));
            state.Request.MaxModelCalls = batches > 1 ? 512 : 192;
            state.Request.Policy.MaxStepsTotal = state.Catalog.Policy.MaxStepsTotal = 1500;
            state.Request.Policy.MaxStepsPerWorkflow = state.Catalog.Policy.MaxStepsPerWorkflow = 1500;
        }
        var original = state.Catalog.Capabilities.Single(capability => capability.Method == method);
        var operation = TaskOperations.Describe(original);
        AddContract(state, original);
        for (var index = catalogSize - 1; index > 0; index--)
        {
            var unrelated = Contract();
            unrelated.Id = unrelated.Method = $"z_{index:000}";
            unrelated.Server = $"other_{index % 3}";
            unrelated.Description = new string('x', 30 + index);
            AddContract(state, unrelated);
        }
        var output = new TaskInput { Name = "result", Type = new() { Kind = "string" }, Required = true };
        state.Requirements!.Outputs = [output];
        state.Construction!.Compact!.Sources.Single(source => source.Kind == "requirement").Outputs = [output];
        var key = "contract:" + PlanningCompactConstruction.ContractIdentity(operation.Id, operation.Version);
        state.Construction.Evidence = new JsonObject { [key] = PlanningCompactConstruction.LoadContractEvidence(state, key, false) };
        state.Construction.Compact.CurrentStep = null;
        if (branches is not null)
        {
            var seed = PlanningCompactConstruction.CurrentBlock(state)!;
            seed.Objective = "Read one initial successor of start.";
            seed.ExpectedResults = ["Seed"];
            seed.SuccessCriteria = ["One shared starting record."];
        }
        if (split)
        {
            var first = PlanningCompactConstruction.CurrentBlock(state)!;
            first.Objective = $"Follow the first {count - 1} links from start.";
            first.ExpectedResults = ["Intermediate record for the final lookup."];
            first.SuccessCriteria = ["The intermediate record is the last returned successor."];
        }
        if (count == 1)
        {
            var probe = PlannerFixture.Clone(state);
            var timer = Stopwatch.StartNew();
            var before = GC.GetAllocatedBytesForCurrentThread();
            var trace = new PlanningCompactConstruction.ContributionTrace();
            var proposal = PlanningCompactConstruction.OfferContribution(probe, () => PlanningCompactConstruction.ImplementationRequest(probe),
                PlanningCompactConstruction.ImplementationPurpose, trace);
            var phase = proposal.StructuredOutputSchema!["title"]!.ToString();
            var request = PlanningModelCalls.PrepareRequest(probe, phase, proposal.Prompt, proposal.StructuredOutputSchema!.AsObject());
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            var duration = timer.ElapsedMilliseconds;
            var estimate = ModelRequestAdmission.EstimateTokens(request);
            var maximum = PlanningConstructionInputPolicy.EffectiveLimit(probe.Request, phase);
            TestContext.Current.TestOutputHelper!.WriteLine($"PROFILE {ceiling} {phase} {estimate} {maximum} {trace.Reason} {allocated} {duration} {trace.MinimumTokens} {trace.SchemaTokens}");
            Assert.True(maximum <= (ceiling == 0 ? 16000 : ceiling));
            Assert.Empty(PlanningContractValidation.ValidateSchema(request.StructuredOutputSchema!, strict: true));
        }
        var samples = new JsonArray();
        var stopwatch = Stopwatch.StartNew();
        var done = 0;
        var missing = 0;
        var defects = 0;
        var repairs = 0;
        string[]? beforePatch = null;
        string[]? beforeLocalReviews = null;
        var approvedSpans = new HashSet<int>();
        var reusedSpans = 0;
        PlanningSession? interrupted = null;
        var savedRequests = new Dictionary<string, string>(StringComparer.Ordinal);
        if (split)
            runtime.Checkpointed = saved =>
            {
                if (saved.PendingCall is not { } call || call.Purpose is not
                        (PlanningConstruction.LocalPurpose or PlanningConstruction.GlobalPurpose or "replan") ||
                    !savedRequests.TryAdd(call.Id, JsonSerializer.Serialize(call.Request, PlanningJsonContext.Default.LLMRequest))) return;
                interrupted = PlannerFixture.Clone(saved);
                throw new OperationCanceledException("Interrupt after the issued request is saved and before dispatch.");
            };
        runtime.Respond = (request, purpose) =>
        {
            if (savedRequests.TryGetValue(request.ClientRequestId!, out var frozen))
                Assert.Equal(frozen, JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
            var page = OriginalContext(request);
            var last = done > 0 ? $"n{done - 1}" : null;
            var global = purpose == PlanningConstruction.GlobalPurpose;
            JsonObject response;
            if (purpose == PlanningCompactConstruction.SelectPurpose && branches is not null)
                response = branches.Select(page, done);
            else if (purpose == PlanningCompactConstruction.SelectPurpose && batches > 1)
            {
                var next = 1 + done / perBatch;
                Assert.Contains(goal, page["requirements"]!.ToJsonString(), StringComparison.Ordinal);
                response = new JsonObject { ["action"] = new JsonObject { ["kind"] = "block", ["block"] = new JsonObject
                {
                    ["objective"] = BatchGoal(next), ["requirementIds"] = new JsonArray(page["requirements"]![0]!["id"]!.DeepClone()),
                    ["informationNeeds"] = new JsonArray(), ["expectedResults"] = new JsonArray($"Batch {next}"),
                    ["dependencies"] = new JsonArray(), ["successCriteria"] = new JsonArray(BatchGoal(next))
                } } };
            }
            else if (purpose == PlanningCompactConstruction.SelectPurpose)
            {
                Assert.True(split);
                var previous = Assert.Single(page["availableResults"]!.AsArray())!;
                response = new JsonObject { ["action"] = new JsonObject { ["kind"] = "block", ["block"] = new JsonObject
                {
                    ["objective"] = "Read the final successor and deliver it.", ["requirementIds"] = new JsonArray("req_0"),
                    ["informationNeeds"] = new JsonArray(), ["expectedResults"] = new JsonArray("Final successor string"),
                    ["dependencies"] = new JsonArray(new JsonObject { ["resultId"] = previous["id"]!.DeepClone(), ["reason"] = "Use the last intermediate record." }),
                    ["successCriteria"] = new JsonArray("Return one further successor in result.")
                } } };
            }
            else if (global || purpose == PlanningConstruction.LocalPurpose)
            {
                var expected = global ? count : batches > 1 ? perBatch : count - 1;
                response = BusinessReviewProtocolTests.Report("ok");
                if (request.Prompt.Contains(PlanningBusinessReviewPresentation.FieldReferenceGuide, StringComparison.Ordinal))
                    PlanningBusinessReviewPresentation.RestoreSharedFields(page);
                PlanningBusinessReviewPresentation.RestoreActions(page);
                var actions = page["actions"]!.AsArray();
                var span = page["verification"];
                var offset = span?["offset"]?.GetValue<int>() ?? 0;
                var end = span?["end"]?.GetValue<int>() ?? expected;
                if (branches is null || global) Assert.Equal(expected, span?["total"]?.GetValue<int>() ?? actions.Count);
                Assert.Contains($"exactly {count} successor", page["requirements"]!.ToJsonString(), StringComparison.Ordinal);
                // This oracle sees only the issued aliases and ordered arguments.
                // A missing producer or an incorrect edge cannot pass on count alone.
                var start = span is null ? 0 : actions.IndexOf(actions.Single(a => JsonNode.DeepEquals(a!["id"], span["first"])));
                if (branches is not null) branches.VerifyReview(actions, span, global, done, start);
                else for (var i = 0; i < end - offset; i++)
                {
                    var action = actions[start + i]!;
                    var target = action["arguments"]![0]!["value"]!;
                    if (offset + i == 0 && !independent) { Assert.Contains("start", target.ToJsonString(), StringComparison.Ordinal); continue; }
                    var source = target is JsonArray packed ? packed[1] : independent ? target["text"] : target["source"];
                    if (independent ? source?.ToString() == "start" : JsonNode.DeepEquals(source, actions[start + i - 1]!["id"])) continue;
                    Assert.True(repair);
                    if (defects == 0) reusedSpans = approvedSpans.Count;
                    defects++;
                    response = new JsonObject { ["decision"] = new JsonObject
                    {
                        ["verdict"] = "needs_change", ["reason"] = independent ? "Each lookup must use the original start literal." :
                            "The successor must consume the immediately preceding returned record. This input skips a link.",
                        ["obligations"] = new JsonArray(page["requirements"]![0]!["id"]!.DeepClone()),
                        ["targets"] = new JsonArray(action["id"]!.DeepClone())
                    } };
                    break;
                }
                if (global && response["decision"]!["verdict"]!.ToString() == "ok")
                {
                    Assert.True(approvedSpans.Add(offset), $"Duplicate span {offset}");
                    if (end == count && span is not null && branches is null)
                        Assert.Equal(independent ? 0 : count - 1, Assert.Single(span["composition"]!.AsArray())!["readsPrevious"]!.GetValue<int>());
                }
            }
            else if (purpose == "replan")
            {
                Assert.True(repair);
                repairs++;
                response = VisibleCorrection(page);
                if (!independent)
                {
                    // Negative control on the same issued menu. No fallback to
                    // the fixture's counters or the accepted plan is possible.
                    var hidden = page.DeepClone().AsObject();
                    var scope = hidden["repair"]!["scopes"]![0]!;
                    scope["availablePorts"] = new JsonArray();
                    var read = VisibleCorrection(hidden);
                    Assert.Null(read["patch"]);
                    Assert.Equal(scope["directoryEvidence"]!.ToString(), Assert.Single(read["evidenceRequests"]!.AsArray())!.ToString());
                    Assert.Contains(scope["directoryEvidence"]!.ToString(), request.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
                }
            }
            else if (purpose == PlanningCompactConstruction.ImplementationPurpose)
            {
                response = SelectKnown(state, "operation", operation.Id);
                if (branches is null || done >= count - 3)
                {
                    response["step"]!["outputNames"] = new JsonArray("result");
                    response["step"]!["closeRequirementIds"] = new JsonArray("req_0");
                }
            }
            else
            {
                Assert.Equal(PlanningConstruction.DraftPurpose, purpose);
                var interfaces = (page["recentProducers"] ?? page["interfaces"]) as JsonArray;
                if (last is not null && (batches == 1 || done % perBatch != 0))
                    foreach (var producer in branches?.RequiredProducers(done) ?? [last])
                        if (interfaces?.Any(row => row?["task"]?.ToString() == producer && row["scope"]?.ToString() == "/root" &&
                            row["operation"]?.ToString() == operation.Id) != true)
                        {
                            TestContext.Current.TestOutputHelper!.WriteLine($"PROBE missing {producer} before task {done}");
                            missing++;
                        }
                var remaining = branches?.Remaining(done) ?? (split && done < count - 1 ? count - 1 - done : perBatch - done % perBatch);
                var tasks = Enumerable.Range(done, Math.Min(remaining, page["maxTasksPerDraft"]!.GetValue<int>()))
                    .Select(i => new PlanTask { Id = $"n{i}", Kind = "operation", Operation = operation.Id, Objective = "Read the successor.",
                        Inputs = branches?.Arguments(i) ?? [new("target", i == 0 || independent ? new() { Kind = "string", Text = independent && faults.Contains(i) ? "other" : "start" }
                            : Link(i - (repair && i == count - 1 ? 2 : 1)))] }).ToList();
                done += tasks.Count;
                var complete = done == count;
                var extension = new PlanningConstructionExtension
                {
                    Scope = "/root", Tasks = tasks, RequirementIds = ["req_0"], Complete = complete, CompleteBlock = done % perBatch == 0 || split && done == count - 1 || branches?.StartsBlock(done) == true,
                    CloseScopes = complete ? ["/root"] : [], Outputs = complete ? [new("result", Link(count - 1))] : []
                };
                var body = PlanningConstruction.Node(extension, PlanningJsonContext.Default.PlanningConstructionExtension);
                response = page["contributionScope"] is null
                    ? new() { ["baseHash"] = page["baseHash"]!.DeepClone(), ["extension"] = body }
                    : new() { ["baseHash"] = page["baseHash"]!.DeepClone(), ["step"] = new JsonObject { ["kind"] = "contribute",
                        ["closeRequirementIds"] = complete ? new JsonArray("req_0") : new JsonArray(), ["extension"] = body } };
            }
            var wire = Wire(request, response);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(request, PlanningJsonContext.Default.LLMRequest).Length;
            var tokens = ModelRequestAdmission.EstimateTokens(request);
            var outputBytes = Encoding.UTF8.GetByteCount(wire.Json!.ToJsonString());
            Assert.InRange(bytes, 1, 23_229);
            Assert.InRange(tokens, 1, PlanningConstructionInputPolicy.EffectiveLimit(state.Request, purpose));
            if (purpose == PlanningConstruction.DraftPurpose && last is not null &&
                branches is null && (!split && !independent || page["contributionScope"] is null)) Assert.True(tokens < 6000);
            Assert.True(ModelRequestAdmission.EstimateTokens(outputBytes) - ModelRequestAdmission.EstimateTokens(0) <= request.MaxTokens);
            if (outputLimit != 0) Assert.True(request.MaxTokens <= outputLimit);
            samples.Add((JsonNode)new JsonObject { ["phase"] = purpose, ["bytes"] = bytes, ["tokens"] = tokens,
                ["schema"] = Encoding.UTF8.GetByteCount(request.StructuredOutputSchema!.ToJsonString()),
                ["contracts"] = Encoding.UTF8.GetByteCount(page["operations"]?.ToJsonString() ?? ""), ["response"] = outputBytes });
            return wire;
        };
        long review = 0;
        for (var turn = 0; turn < state.Request.MaxModelCalls * 3 && state.Status != PlanningStatus.FinalReview; turn++)
        {
            if (repair && beforePatch is null && state.Construction!.Candidate is { Extension.Complete: true } candidate)
            {
                beforePatch = candidate.Plan.Root.Tasks.Select(Declaration).ToArray();
                if (split)
                {
                    beforeLocalReviews = LocalReviews(state);
                    Assert.NotEmpty(beforeLocalReviews);
                }
            }
            var advanced = await Advance(state, runtime);
            if (interrupted is { } saved)
            {
                state = saved;
                interrupted = null;
                runtime.Checkpoints.Clear();
                continue;
            }
            state = restore ? PlannerFixture.Clone(advanced) : advanced;
            runtime.Checkpoints.Clear();
            if (review == 0 && state.Construction!.Candidate is { Extension.Complete: true, Diagnostics.Count: 0, BusinessReviewed: false })
            {
                var proposal = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, true).Request;
                review = ModelRequestAdmission.EstimateTokens(PlanningModelCalls.PrepareRequest(state, PlanningConstruction.GlobalPurpose,
                    proposal.Prompt, proposal.StructuredOutputSchema!.AsObject()));
            }
            if (state.Diagnostics.Any(d => !repair || d.Code != "CONSTRUCTION_BUSINESS_REVIEW") || PlanningStatus.IsTerminal(state.Status)) break;
        }
        var row = new JsonObject { ["ceiling"] = ceiling, ["tasks"] = count, ["catalog"] = catalogSize, ["samples"] = samples, ["reviewEstimate"] = review,
            ["missingPredecessor"] = missing, ["status"] = state.Status, ["stop"] = state.Diagnostics.FirstOrDefault()?.Code,
            ["elapsedMs"] = stopwatch.ElapsedMilliseconds, ["checkpoints"] = state.Construction!.Checkpoints.Count,
            ["forcedRecovery"] = restore, ["checkpointWrites"] = runtime.CheckpointCount, ["snapshotBytes"] = runtime.SnapshotAllocations,
            ["snapshotMs"] = 1000.0 * runtime.SnapshotTicks / Stopwatch.Frequency, ["processPeakBytes"] = process.PeakWorkingSet64,
            ["cpuMs"] = (process.TotalProcessorTime - cpu).TotalMilliseconds, ["allocatedBytes"] = GC.GetTotalAllocatedBytes() - allocation,
            ["sessionBytes"] = JsonSerializer.SerializeToUtf8Bytes(state, PlanningJsonContext.Default.PlanningSession).Length,
            ["closed"] = state.Construction.Requirements.Count(r => r.Status == "closed"), ["blocks"] = state.Construction.Compact!.Blocks!.Count,
            ["rejected"] = state.RequestMeasurements?.Count(m => m.Admission == "rejected_before_dispatch"),
            ["detail"] = state.Diagnostics.FirstOrDefault()?.Message,
            ["automatic"] = state.InspectionEvents?.Count(item => item.State == "skipped"),
            ["diagnostic"] = diagnostic,
            ["repetitions"] = state.StrategyAttempts?.Count(item => item["repeated"]?.GetValue<bool>() == true) ?? 0 };
        TestContext.Current.TestOutputHelper!.WriteLine("SCALE " + row.ToJsonString());
        foreach (var rejected in state.RequestMeasurements?.Where(m => m.Admission == "rejected_before_dispatch") ?? [])
        {
            TestContext.Current.TestOutputHelper!.WriteLine($"REJECTED {rejected.Phase} {rejected.EstimatedInputTokens} " +
                string.Join(", ", rejected.Components.Select(c => $"{c.Component}={c.SerializedBytes}")));
            if (rejected.Phase == "replan" && state.Construction.Candidate is { } held)
            {
                var authority = HybridWorkflowPlanner.ScopedRepairAuthority(state, held).State;
                var probe = PlanningConstruction.RepairRequest(state, authority);
                var page = PlanningRepairPatch.RequestContext(probe);
                TestContext.Current.TestOutputHelper!.WriteLine("FIELDS " + string.Join(" ", page.Select(p => $"{p.Key}={p.Value?.ToJsonString().Length}")));
            }
        }
        Assert.Equal(0, guard.Calls);
        Assert.Equal(runtime.Calls.Count, state.ModelCalls);
        Assert.Equal(count, done);
        var reviews = samples.Count(sample => sample!["phase"]!.ToString() == PlanningConstruction.GlobalPurpose);
        Assert.Equal(faults.Length, defects);
        Assert.Equal(defects, repairs);
        if (split)
        {
            var local = samples.Count(sample => sample!["phase"]!.ToString() == PlanningConstruction.LocalPurpose);
            Assert.Equal(local + reviews + repairs, savedRequests.Count);
            if (count == 5) Assert.Equal(4, savedRequests.Count);
            foreach (var id in savedRequests.Keys) Assert.Single(runtime.Calls, call => call.ClientRequestId == id);
            Assert.Equal(2, state.Construction.Compact!.Blocks!.Count);
            if (count == 5) Assert.Equal(1, local);
            else Assert.True(local > 1 && reviews > 2);
            Assert.Single(samples, sample => sample!["phase"]!.ToString() == PlanningCompactConstruction.SelectPurpose);
        }
        else if (branches is not null)
        {
            Assert.Equal(6, state.Construction.Compact!.Blocks!.Count);
            Assert.Equal(5, samples.Count(sample => sample!["phase"]!.ToString() == PlanningCompactConstruction.SelectPurpose));
            Assert.True(samples.Count(sample => sample!["phase"]!.ToString() == PlanningConstruction.LocalPurpose) >= 5);
        }
        else if (batches > 1)
        {
            Assert.Equal(batches, state.Construction.Compact!.Blocks!.Count);
            Assert.Equal(batches - 1, samples.Count(sample => sample!["phase"]!.ToString() == PlanningCompactConstruction.SelectPurpose));
            Assert.True(samples.Count(sample => sample!["phase"]!.ToString() == PlanningConstruction.LocalPurpose) >= batches - 1);
        }
        else Assert.Equal((count + state.Construction.Limits.MaxTasksPerDraft - 1) / state.Construction.Limits.MaxTasksPerDraft + (windowed ? reviews : 1) + repairs, state.ModelCalls);
        Assert.Equal(0, missing);
        Assert.Equal(PlanningStatus.FinalReview, state.Status);
        Assert.Equal(count, state.Plan!.Root.Tasks.Count);
        Assert.DoesNotContain(state.RequestMeasurements!, measurement => measurement.Admission == "rejected_before_dispatch");
        if (repair)
        {
            Assert.NotNull(beforePatch);
            var afterPatch = state.Plan.Root.Tasks.Select(Declaration).ToArray();
            Assert.Equal(faults, Enumerable.Range(0, count).Where(i => beforePatch[i] != afterPatch[i]));
            if (split)
            {
                Assert.Equal(beforeLocalReviews, LocalReviews(state));
                Assert.NotNull(PlanningCompactConstruction.BusinessBlockReview(state, state.Construction.Compact!.Blocks!.First()));
            }
        }
        if (windowed) Assert.True(reviews > 0);
        else Assert.Single(samples, sample => sample!["phase"]!.ToString() == PlanningConstruction.GlobalPurpose);
        PlanningArtifactApproval.Verify(state);
        if (branches is not null)
        {
            // Adversarial post-review probes on a separate snapshot. These
            // exercise the production dependency index and stale approval,
            // without counting a hypothetical edit as a repaired workflow.
            var stale = PlannerFixture.Clone(state);
            var tasks = stale.Plan!.Root.Tasks;
            var dependencies = new TaskPlanDependencies(new TaskPlanSymbols(stale.Plan), stale.Catalog);
            var shared = dependencies.Impact([tasks[0].Id]).Affected;
            var branch = dependencies.Impact([tasks[1].Id]).Affected;
            Assert.Equal(count, shared.Count);
            Assert.Equal(branches.Remaining(1) + 3, branch.Count);
            Assert.DoesNotContain(tasks[1 + branches.Remaining(1)].Id, branch);
            Assert.All(tasks.TakeLast(3), task => Assert.Contains(task.Id, branch));
            var join = tasks[^3].Inputs[0].Value;
            var source = join.Source;
            join.Source = tasks[0].Id;
            Assert.Throws<PlanningConflictException>(() => PlanningArtifactApproval.Verify(stale));
            join.Source = source;
            tasks[0].Inputs[0].Value.Text = "changed";
            Assert.Throws<PlanningConflictException>(() => PlanningArtifactApproval.Verify(stale));
            tasks[0].Inputs[0].Value.Text = "start";
            PlanningArtifactApproval.Verify(stale);
            stale.Request.Policy.Instructions = "Do not return the combined record.";
            Assert.Throws<PlanningConflictException>(() => PlanningArtifactApproval.Verify(stale));
            TestContext.Current.TestOutputHelper!.WriteLine($"IMPACT {count} {shared.Count} {branch.Count}");
        }
        if (approvedSpans.Count > 1)
        {
            var broken = PlannerFixture.Clone(state);
            var receipts = broken.Construction!.Checkpoints.Last().Reviews;
            receipts.Remove(receipts.First(r => r["outcome"]?.ToString() == "ok" && r["context"]?["verification"] is not null));
            Assert.False(HybridWorkflowPlanner.ConstructionArtifactReviewValid(broken));
            Assert.Throws<PlanningConflictException>(() => PlanningArtifactApproval.Verify(broken));
        }
        Assert.Equal(Enumerable.Range(0, count).Select(i => $"n{i}"), state.Plan.Root.Tasks.Select(t => t.Id));
        Assert.All(state.Plan.Root.Tasks, t => Assert.Equal(operation.Id, t.Operation));
        Assert.Equal($"n{count - 1}", Assert.Single(state.Plan.Root.Outputs).Value.Source);
        state = await TestRuntime.ApproveAsync(state, engine, "req_0", $"{count}/{operation.Id}");
        var document = new WorkflowCompiler().Compile(WorkflowParser.Parse(state.Yaml!));
        var result = await engine.ExecuteAsync(document.Workflows[document.Entrypoint!], new JsonObject(), PlannerFixture.Ct);
        Assert.True(result.Success, result.Error?.Message);
        if (branches is not null) branches.VerifyExecution(invoked, result.Outputs!["result"]!.ToString());
        else
        {
            Assert.Equal("start" + new string('.', independent ? 1 : count), result.Outputs!["result"]!.ToString());
            Assert.Equal(Enumerable.Range(0, count).Select(i => "start" + new string('.', independent ? 0 : i)), invoked);
        }
        Assert.Equal(0, guard.Calls);
        Assert.Equal("closed", Assert.Single(state.Construction!.Requirements).Status);
        Assert.Single(state.Plan!.Root.Outputs);
        TestContext.Current.TestOutputHelper!.WriteLine("VERIFIED " + JsonSerializer.Serialize(new
        {
            status = state.Status, tasks = count, catalogSize, ceiling, outputLimit, verified = true,
            contributions = state.Construction.Checkpoints.Count(c => c.Progress?.NewBehaviors > 0),
            obligations = state.Construction.Requirements.Count(r => r.Status == "closed"), boundOutputs = state.Plan.Root.Outputs.Count,
            invalidated = state.Construction.Checkpoints.Count(c => c.InvalidatedTaskIds.Count != 0),
            repairs = state.ReplanAttempts, rejectedRepairs = 0, changedTasks = faults,
            reusedAfterRepair = reusedSpans,
            admissionFailures = state.RequestMeasurements!.Count(m => m.Admission == "rejected_before_dispatch"),
            longestWithoutProgress = state.RequestMeasurements!.SelectMany(m => m.Transitions ?? [])
                .Select(t => t.NonProductiveModelCalls).DefaultIfEmpty().Max()
        }));

        static JsonObject VisibleCorrection(JsonObject issued)
        {
            var repair = issued["repair"]!;
            var finding = issued["defectProgress"]!.ToJsonString();
            var slot = repair["slots"]!.AsArray().Single(s =>
            {
                var location = s!["location"]!.ToString().Split('/');
                if (location is not (["", "tasks", _, "inputs"] or ["", "tasks", _, "inputs", _])) return false;
                var owner = repair["tasks"]!.AsArray().Single(t => t!["id"]!.ToString() == location[2])!;
                return !finding.Contains("original start literal", StringComparison.Ordinal) ||
                    owner["inputs"]![0]!["value"]!["text"]?.ToString() != "start";
            })!;
            var path = slot["location"]!.ToString().Split('/');
            var task = repair["tasks"]!.AsArray().Single(t => t!["id"]!.ToString() == path[2])!;
            var argument = Assert.Single(task["inputs"]!.AsArray())!["name"]!;
            var scope = repair["scopes"]!.AsArray().Single(s => JsonNode.DeepEquals(s!["location"], task["scope"]))!;
            JsonObject value;
            if (finding.Contains("original start literal", StringComparison.Ordinal))
                value = new() { ["kind"] = "string", ["text"] = "start" };
            else
            {
                Assert.Contains("immediately preceding", finding, StringComparison.Ordinal);
                var producer = scope["availablePorts"]!.AsArray().SingleOrDefault(row => row!["immediatelyBefore"]?.ToString() == path[2]);
                if (producer is null)
                    return new() { ["evidenceRequests"] = new JsonArray(scope["directoryEvidence"]!.DeepClone()) };
                value = new() { ["kind"] = "output", ["source"] = producer["task"]!.DeepClone(),
                    ["port"] = Assert.Single(producer["ports"]!.AsArray())!.DeepClone() };
            }
            return new() { ["patch"] = new JsonObject { ["edits"] = new JsonArray(new JsonObject
            {
                ["slot"] = slot["id"]!.DeepClone(), ["action"] = "replace", ["value"] = path.Length == 4
                    ? new JsonArray(new JsonObject { ["name"] = argument.DeepClone(), ["value"] = value }) : value
            }) } };
        }

        static string[] LocalReviews(PlanningSession session) => session.Construction!.Checkpoints.SelectMany(c => c.Reviews)
            .Where(r => r["purpose"]?.ToString() == PlanningConstruction.LocalPurpose).Select(r => r.ToJsonString()).ToArray();
        static string Declaration(PlanTask task) => JsonSerializer.Serialize(task, PlanningJsonContext.Default.PlanTask);
        static TaskValue Link(int n) => new() { Kind = "output", Source = $"n{n}", Port = "next" };
    }
}
