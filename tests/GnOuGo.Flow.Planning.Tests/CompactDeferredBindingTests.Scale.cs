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
    [InlineData(250)]
    [InlineData(500)]
    public Task StrictScale(int count) => RunChain(count, 20, 8000, 0, strict: true);

    [Theory]
    [InlineData(20)]
    [InlineData(500)]
    public Task RepairWrongProducer(int count) => RunChain(count, 20, 8000, 0, strict: true, repair: true);

    [Fact]
    public Task CrossBlockSuccessor() => RunChain(5, 1, 8000, 0, strict: true, repair: true, split: true);

    [Fact]
    public Task IndependentReadsWithRepair() => RunChain(500, 20, 8000, 0, strict: true, repair: true, independent: true);

    private static async Task RunChain(int count, int catalogSize, int ceiling, int outputLimit, bool strict, bool repair = false,
        bool split = false, bool independent = false)
    {
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        var allocation = GC.GetTotalAllocatedBytes();
        var guard = new RejectInference();
        var factory = new InMemoryMcpClientFactory();
        var invoked = new List<string>();
        var method = count % 3 == 1 ? "follow" : "advance";
        factory.RegisterServer("records", new() { Tools = [new() { Name = method, Description = "Read the successor of a record.",
            InputSchema = Contract().InputSchema.DeepClone(),
            OutputSchema = JsonNode.Parse("""{"type":"object","properties":{"next":{"type":"string"}},"required":["next"],"additionalProperties":false}""")!,
            EffectKind = "read" }], ToolHandlers = new() { [method] = input =>
            {
                invoked.Add(input!["target"]!.ToString());
                return new() { Content = new JsonObject { ["next"] = invoked[^1] + "." } };
            } } });
        var engine = new WorkflowEngine { LLMClient = guard, McpClientFactory = factory, HumanInputProvider = new PlanningCorpus.Human(true) };
        var runtime = new TestRuntime(engine);
        var goal = independent ? $"Make exactly {count} successor reads, each independently from start. Return the last string as result."
            : $"Follow exactly {count} successor links from start and return the final string as result.";
        var (state, _) = Ready(true, goal, strict);
        if (ceiling != 0)
            state.Request.Generation.MaxInputTokensPerRequest = Math.Min(ceiling, state.Request.Generation.MaxInputTokensPerRequest);
        if (outputLimit != 0) state.Request.Generation.MaxOutputTokens = outputLimit;
        state.Catalog = await TaskPlanCompilerTests.Catalog(runtime.Actual);
        if (strict)
        {
            Assert.False(PlanningTokenThresholds.OptimizationAdvisory(state.Request));
            state.Request.MaxModelCalls = 192;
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
        var approvedSpans = new HashSet<int>();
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
            if (purpose == PlanningCompactConstruction.SelectPurpose)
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
                var expected = global ? count : count - 1;
                response = BusinessReviewProtocolTests.Report("ok");
                if (request.Prompt.Contains(PlanningBusinessReviewPresentation.FieldReferenceGuide, StringComparison.Ordinal))
                    PlanningBusinessReviewPresentation.RestoreSharedFields(page);
                PlanningBusinessReviewPresentation.RestoreActions(page);
                var actions = page["actions"]!.AsArray();
                var span = page["verification"];
                var offset = span?["offset"]?.GetValue<int>() ?? 0;
                var end = span?["end"]?.GetValue<int>() ?? expected;
                Assert.Equal(expected, span?["total"]?.GetValue<int>() ?? actions.Count);
                Assert.Contains($"exactly {count} successor", page["requirements"]!.ToJsonString(), StringComparison.Ordinal);
                // This oracle sees only the issued aliases and ordered arguments.
                // A missing producer or an incorrect edge cannot pass on count alone.
                var start = span is null ? 0 : actions.IndexOf(actions.Single(a => JsonNode.DeepEquals(a!["id"], span["first"])));
                for (var i = 0; i < end - offset; i++)
                {
                    var action = actions[start + i]!;
                    var target = action["arguments"]![0]!["value"]!;
                    if (offset + i == 0) { Assert.Contains("start", target.ToJsonString(), StringComparison.Ordinal); continue; }
                    var source = target is JsonArray packed ? packed[1] : independent ? target["text"] : target["source"];
                    if (independent ? source?.ToString() == "start" : JsonNode.DeepEquals(source, actions[start + i - 1]!["id"])) continue;
                    Assert.True(repair);
                    defects++;
                    beforePatch = state.Construction!.Candidate!.Plan.Root.Tasks.Select(Declaration).ToArray();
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
                    if (end == count && span is not null)
                        Assert.Equal(independent ? 0 : count - 1, Assert.Single(span["composition"]!.AsArray())!["readsPrevious"]!.GetValue<int>());
                }
            }
            else if (purpose == "replan")
            {
                Assert.True(repair);
                repairs++;
                var slots = PlanningRepairPatch.RequestContext(request)["repair"]!["slots"]!.AsArray();
                var location = $"/tasks/n{count - 1}/inputs";
                var slot = slots.Single(s => s!["location"]!.ToString() == location || s["location"]!.ToString() == location + "/target")!;
                var value = independent ? new JsonObject { ["kind"] = "string", ["text"] = "start" }
                    : new JsonObject { ["kind"] = "output", ["source"] = $"n{count - 2}", ["port"] = "next" };
                response = new JsonObject { ["patch"] = new JsonObject { ["edits"] = new JsonArray(new JsonObject
                {
                    ["slot"] = slot["id"]!.DeepClone(), ["action"] = "replace", ["value"] = slot["location"]!.ToString() == location
                        ? new JsonArray(new JsonObject { ["name"] = "target", ["value"] = value }) : value
                }) } };
            }
            else if (purpose == PlanningCompactConstruction.ImplementationPurpose)
            {
                response = SelectKnown(state, "operation", operation.Id);
                response["step"]!["outputNames"] = new JsonArray("result");
                response["step"]!["closeRequirementIds"] = new JsonArray("req_0");
            }
            else
            {
                Assert.Equal(PlanningConstruction.DraftPurpose, purpose);
                var interfaces = (page["recentProducers"] ?? page["interfaces"]) as JsonArray;
                if (last is not null && interfaces?.Any(row => row?["task"]?.ToString() == last &&
                    row["scope"]?.ToString() == "/root" && row["operation"]?.ToString() == operation.Id) != true) missing++;
                var remaining = split && done < count - 1 ? count - 1 - done : count - done;
                var tasks = Enumerable.Range(done, Math.Min(remaining, state.Construction!.Limits.MaxTasksPerDraft))
                    .Select(i => new PlanTask { Id = $"n{i}", Kind = "operation", Operation = operation.Id, Objective = "Read the successor.",
                        Inputs = [new("target", i == 0 || independent ? new() { Kind = "string", Text = independent && i == count - 1 ? "other" : "start" }
                            : Link(i - (repair && i == count - 1 ? 2 : 1)))] }).ToList();
                done += tasks.Count;
                var complete = done == count;
                var extension = new PlanningConstructionExtension
                {
                    Scope = "/root", Tasks = tasks, RequirementIds = ["req_0"], Complete = complete, CompleteBlock = complete || split && done == count - 1,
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
            Assert.InRange(tokens, 1, PlanningConstructionInputPolicy.EffectiveLimit(state.Request, purpose));
            if (purpose == PlanningConstruction.DraftPurpose && last is not null &&
                (!split && !independent || page["contributionScope"] is null)) Assert.True(tokens < 6000);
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
            var advanced = await Advance(state, runtime);
            if (interrupted is { } saved)
            {
                state = saved;
                interrupted = null;
                runtime.Checkpoints.Clear();
                continue;
            }
            state = PlannerFixture.Clone(advanced);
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
            ["cpuMs"] = (process.TotalProcessorTime - cpu).TotalMilliseconds, ["allocatedBytes"] = GC.GetTotalAllocatedBytes() - allocation,
            ["sessionBytes"] = JsonSerializer.SerializeToUtf8Bytes(state, PlanningJsonContext.Default.PlanningSession).Length,
            ["closed"] = state.Construction.Requirements.Count(r => r.Status == "closed"), ["blocks"] = state.Construction.Compact!.Blocks!.Count,
            ["rejected"] = state.RequestMeasurements?.Count(m => m.Admission == "rejected_before_dispatch"),
            ["detail"] = state.Diagnostics.FirstOrDefault()?.Message,
            ["automatic"] = state.InspectionEvents?.Count(item => item.State == "skipped") };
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
        Assert.Equal(repair ? 1 : 0, defects);
        Assert.Equal(defects, repairs);
        if (split)
        {
            Assert.Equal(4, savedRequests.Count);
            foreach (var id in savedRequests.Keys) Assert.Single(runtime.Calls, call => call.ClientRequestId == id);
            Assert.Equal(2, state.Construction.Compact!.Blocks!.Count);
            Assert.Single(samples, sample => sample!["phase"]!.ToString() == PlanningConstruction.LocalPurpose);
            Assert.Single(samples, sample => sample!["phase"]!.ToString() == PlanningCompactConstruction.SelectPurpose);
        }
        else Assert.Equal((count + state.Construction.Limits.MaxTasksPerDraft - 1) / state.Construction.Limits.MaxTasksPerDraft + (strict ? reviews : 1) + repairs, state.ModelCalls);
        Assert.Equal(0, missing);
        Assert.Equal(PlanningStatus.FinalReview, state.Status);
        Assert.Equal(count, state.Plan!.Root.Tasks.Count);
        Assert.DoesNotContain(state.RequestMeasurements!, measurement => measurement.Admission == "rejected_before_dispatch");
        if (repair)
        {
            Assert.NotNull(beforePatch);
            var afterPatch = state.Plan.Root.Tasks.Select(Declaration).ToArray();
            Assert.Equal(beforePatch[..^1], afterPatch[..^1]);
            Assert.NotEqual(beforePatch[^1], afterPatch[^1]);
        }
        if (strict) Assert.True(reviews > 0);
        else Assert.Single(samples, sample => sample!["phase"]!.ToString() == PlanningConstruction.GlobalPurpose);
        PlanningArtifactApproval.Verify(state);
        if (approvedSpans.Count > 1)
        {
            var broken = PlannerFixture.Clone(state);
            var receipts = broken.Construction!.Checkpoints.Last().Reviews;
            receipts.Remove(receipts.First(r => r["context"]?["verification"] is not null));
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
        Assert.Equal("start" + new string('.', independent ? 1 : count), result.Outputs!["result"]!.ToString());
        Assert.Equal(Enumerable.Range(0, count).Select(i => "start" + new string('.', independent ? 0 : i)), invoked);
        Assert.Equal(0, guard.Calls);
        Assert.Equal("closed", Assert.Single(state.Construction!.Requirements).Status);
        Assert.Single(state.Plan!.Root.Outputs);
        TestContext.Current.TestOutputHelper!.WriteLine("VERIFIED " + JsonSerializer.Serialize(new
        {
            status = state.Status, tasks = count, catalogSize, ceiling, outputLimit, verified = true,
            contributions = state.Construction.Checkpoints.Count(c => c.Progress?.NewBehaviors > 0),
            obligations = state.Construction.Requirements.Count(r => r.Status == "closed"), boundOutputs = state.Plan.Root.Outputs.Count,
            invalidated = state.Construction.Checkpoints.Count(c => c.InvalidatedTaskIds.Count != 0),
            repairs = state.ReplanAttempts, rejectedRepairs = 0, reusedAfterRepair = repair ? approvedSpans.Count - 1 : 0,
            admissionFailures = state.RequestMeasurements!.Count(m => m.Admission == "rejected_before_dispatch"),
            longestWithoutProgress = state.RequestMeasurements!.SelectMany(m => m.Transitions ?? [])
                .Select(t => t.NonProductiveModelCalls).DefaultIfEmpty().Max()
        }));

        static string Declaration(PlanTask task) => JsonSerializer.Serialize(task, PlanningJsonContext.Default.PlanTask);
        static TaskValue Link(int n) => new() { Kind = "output", Source = $"n{n}", Port = "next" };
    }
}
