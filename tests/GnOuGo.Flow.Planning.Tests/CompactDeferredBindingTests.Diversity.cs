using System.Diagnostics;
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
    [Theory]
    [InlineData(20, 20)]
    [InlineData(500, 20)]
    [InlineData(500, 50)]
    [InlineData(500, 100)]
    [InlineData(500, 500)]
    public async Task DiverseReaders(int tasks, int distinct)
    {
        var rng = new Random(671 + distinct);
        var methods = Enumerable.Range(0, distinct).Select(_ => $"r{rng.Next():x8}").ToArray();
        rng.Shuffle(methods);
        var factory = new InMemoryMcpClientFactory();
        var source = new MockMcpServerConfig();
        var trace = new List<(string Method, string Target)>();
        foreach (var method in methods)
        {
            source.Tools.Add(new() { Name = method, Description = "Read successor next of target.", EffectKind = "read",
                InputSchema = Contract().InputSchema.DeepClone(),
                OutputSchema = JsonNode.Parse("""{"type":"object","properties":{"next":{"type":"string"}},"required":["next"],"additionalProperties":false}""")! });
            source.ToolHandlers[method] = input =>
            {
                var target = input!["target"]!.ToString();
                trace.Add((method, target));
                return new() { Content = new JsonObject { ["next"] = target + "." } };
            };
        }
        factory.RegisterServer("records", source);
        var guard = new RejectInference();
        var engine = new WorkflowEngine { LLMClient = guard, McpClientFactory = factory, HumanInputProvider = new PlanningCorpus.Human(true) };
        var script = new ReaderAdapter();
        var runtime = new TestRuntime(engine) { SnapshotCheckpoints = false, Respond = script.Respond };
        var (state, _) = Ready(false, $"Use {distinct} readers {tasks / distinct} times each. Start at start and pass next into target in one chain. Return the final string as result.", true);
        state.Request.MaxModelCalls = 512;
        state.Request.Generation.MaxInputTokensPerRequest = Math.Min(8000, state.Request.Generation.MaxInputTokensPerRequest);
        state.Catalog = await TaskPlanCompilerTests.Catalog(runtime.Actual);
        state.Request.Policy.MaxStepsTotal = state.Catalog.Policy.MaxStepsTotal = 1500;
        state.Request.Policy.MaxStepsPerWorkflow = state.Catalog.Policy.MaxStepsPerWorkflow = 1500;
        var output = new TaskInput { Name = "result", Type = new() { Kind = "string" }, Required = true };
        state.Requirements!.Outputs = [output];
        state.Construction!.Compact!.Sources.Single(s => s.Kind == "requirement").Outputs = [output];
        var resolved = state.Catalog.Capabilities.Where(c => c.Server == "records").ToArray();
        Assert.Equal(distinct, resolved.Length);
        state.Catalog.Capabilities.RemoveAll(c => c.Server != "records");
        state.Construction.Evidence = new JsonObject();
        foreach (var capability in resolved.Take(4))
        {
            var address = "contract:" + PlanningCompactConstruction.ContractIdentity(capability.Id, capability.Version);
            state.Construction.Evidence[address] = PlanningCompactConstruction.LoadContractEvidence(state, address, false);
        }
        Assert.False(PlanningTokenThresholds.OptimizationAdvisory(state.Request));
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        var allocation = GC.GetTotalAllocatedBytes();
        for (var turn = 0; turn < state.Request.MaxModelCalls * 2 && state.Status != PlanningStatus.FinalReview; turn++)
        {
            state = await Advance(state, runtime);
            if (state.Diagnostics.Any(d => d.Required) || PlanningStatus.IsTerminal(state.Status)) break;
        }
        TestContext.Current.TestOutputHelper!.WriteLine("DIVERSE " + JsonSerializer.Serialize(new
        {
            tasks, distinct, accepted = state.Plan!.Root.Tasks.Count, state.Status, state.ModelCalls,
            cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds, allocatedBytes = GC.GetTotalAllocatedBytes() - allocation,
            peakBytes = process.PeakWorkingSet64, state.Construction!.Checkpoints.Count,
            rejected = state.RequestMeasurements!.Count(m => m.Admission == "rejected_before_dispatch"),
            stop = state.Diagnostics.FirstOrDefault()?.Message
        }));
        Assert.True(state.Status == PlanningStatus.FinalReview, string.Join(" ", state.Diagnostics.Select(d => d.Code + " " + d.Message)));
        Assert.Equal(tasks, state.Plan.Root.Tasks.Count);
        Assert.Equal(tasks, script.Reviewed);
        Assert.Equal(distinct, state.Plan.Root.Tasks.Select(t => t.Operation).Distinct().Count());
        Assert.DoesNotContain(state.RequestMeasurements!, m => m.Admission == "rejected_before_dispatch");
        PlanningArtifactApproval.Verify(state);
        state = await TestRuntime.ApproveAsync(state, engine, "req_0", $"readers/{distinct}");
        var document = new WorkflowCompiler().Compile(WorkflowParser.Parse(state.Yaml!));
        var result = await engine.ExecuteAsync(document.Workflows[document.Entrypoint!], new JsonObject(), PlannerFixture.Ct);
        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(0, guard.Calls);
        Assert.Equal("start" + new string('.', tasks), result.Outputs!["result"]!.ToString());
        Assert.Equal(Enumerable.Range(0, tasks).Select(n => "start" + new string('.', n)), trace.Select(t => t.Target));
        Assert.Equal(methods.Order(), trace.Select(t => t.Method).Distinct().Order());
        Assert.All(trace.GroupBy(t => t.Method), group => Assert.Equal(tasks / distinct, group.Count()));
        TestContext.Current.TestOutputHelper!.WriteLine("VERIFIED " + JsonSerializer.Serialize(new { status = state.Status, verified = true }));
    }

    // Nothing here receives a session, expected result, catalog or plan. The
    // two ledgers contain only previous issued declarations and review data.
    private sealed class ReaderAdapter
    {
        private readonly Random ids = new(803);
        private readonly Dictionary<string, int> issued = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> seen = new(StringComparer.Ordinal);
        private string? previous;
        internal int Reviewed { get; private set; }

        internal LLMResponse Respond(LLMRequest request, string purpose)
        {
            Assert.InRange(ModelRequestAdmission.EstimateTokens(request), 1, 8000);
            var page = OriginalContext(request);
            var match = System.Text.RegularExpressions.Regex.Match(request.Prompt, @"Use (\d+) readers (\d+) times each");
            Assert.True(match.Success, $"Missing original in {purpose}");
            var readers = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var times = int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (purpose == PlanningConstruction.GlobalPurpose)
            {
                if (request.Prompt.Contains(PlanningBusinessReviewPresentation.FieldReferenceGuide, StringComparison.Ordinal))
                    PlanningBusinessReviewPresentation.RestoreSharedFields(page);
                PlanningBusinessReviewPresentation.RestoreActions(page);
                var actions = page["actions"]!.AsArray();
                var window = page["verification"];
                var offset = window?["offset"]?.GetValue<int>() ?? 0;
                var end = window?["end"]?.GetValue<int>() ?? actions.Count;
                Assert.Equal(Reviewed, offset);
                var start = window is null ? 0 : actions.IndexOf(actions.Single(a => JsonNode.DeepEquals(a!["id"], window["first"])));
                for (var i = start; i < start + end - offset; i++)
                {
                    var action = actions[i]!;
                    var target = Assert.Single(action["arguments"]!.AsArray())!["value"]!;
                    var value = target is JsonArray packed ? packed[1] : target[Reviewed == 0 ? "text" : "source"];
                    Assert.Equal(Reviewed == 0 ? "start" : actions[i - 1]!["id"]!.ToString(), value!.ToString());
                    var id = action["operation"]!.ToString();
                    seen[id] = seen.GetValueOrDefault(id) + 1;
                    Assert.InRange(seen[id], 1, times);
                    Reviewed++;
                }
                if (window is null || window["composition"] is not null)
                {
                    Assert.Equal(readers, seen.Count);
                    Assert.All(seen.Values, n => Assert.Equal(times, n));
                    var result = Assert.Single(page["publicOutputs"]!.AsArray())!["value"]!;
                    Assert.Equal(actions.Last()!["id"]!.ToString(), (result is JsonArray row ? row[1] : result["source"])!.ToString());
                }
                return Wire(request, BusinessReviewProtocolTests.Report("ok"));
            }
            Assert.Equal(PlanningConstruction.DraftPurpose, purpose);
            if (previous is not null) Assert.Contains((page["recentProducers"] ?? page["interfaces"])!.AsArray(),
                row => row!["task"]?.ToString() == previous);
            var candidates = page["operations"]!.AsArray();
            var tasks = new List<PlanTask>();
            for (var pass = 0; pass < times && tasks.Count < page["maxTasksPerDraft"]!.GetValue<int>(); pass++)
            foreach (var offer in candidates)
            {
                var op = offer!["id"]!.ToString();
                Assert.Contains("target", offer.ToJsonString(), StringComparison.Ordinal);
                Assert.Contains("next", offer.ToJsonString(), StringComparison.Ordinal);
                if (issued.GetValueOrDefault(op) < times && tasks.Count < page["maxTasksPerDraft"]!.GetValue<int>())
                {
                    var id = $"s{ids.Next():x8}";
                    tasks.Add(new() { Id = id, Kind = "operation", Operation = op, Objective = "Read the successor.",
                        Inputs = [new("target", previous is null ? new() { Kind = "string", Text = "start" }
                            : new() { Kind = "output", Source = previous, Port = "next" })] });
                    issued[op] = issued.GetValueOrDefault(op) + 1;
                    previous = id;
                }
            }
            Assert.True(tasks.Count > 0, $"No remaining reader in issued menu after {issued.Count} distinct readers.");
            var complete = issued.Values.Sum() == readers * times;
            var extension = new PlanningConstructionExtension
            {
                Scope = "/root", Tasks = tasks, RequirementIds = ["req_0"], Complete = complete, CompleteBlock = complete,
                CloseScopes = complete ? ["/root"] : [], Outputs = complete ? [new("result", new() { Kind = "output", Source = previous, Port = "next" })] : []
            };
            return Wire(request, new JsonObject { ["baseHash"] = page["baseHash"]!.DeepClone(), ["step"] = new JsonObject
            {
                ["kind"] = "contribute", ["closeRequirementIds"] = complete ? new JsonArray("req_0") : new JsonArray(),
                ["extension"] = PlanningConstruction.Node(extension, PlanningJsonContext.Default.PlanningConstructionExtension)
            } });
        }
    }

    // Isolate the smallest possible last review. No construction, approval
    // or execution result is inferred from this preassembled projection.
    [Theory]
    [InlineData(20, 20)]
    [InlineData(100, 100)]
    [InlineData(500, 1)]
    [InlineData(500, 20)]
    [InlineData(500, 50)]
    [InlineData(500, 100)]
    [InlineData(500, 500)]
    [InlineData(500, 1, 50)]
    [InlineData(500, 1, 1, 50)]
    public void CompositionProjection(int tasks, int distinct, int originals = 1, int outputs = 1)
    {
        var (state, _) = Ready(true, "Follow the declared route and return the final records.", true);
        var construction = state.Construction!;
        var plan = new TaskPlan();
        var random = new Random(91);
        var operations = new List<string>();
        for (var index = 0; index < distinct; index++)
        {
            var capability = Contract();
            capability.Id = capability.Method = $"lookup_{random.Next():x8}";
            capability.OutputSchema = JsonNode.Parse("""{"type":"object","properties":{"next":{"type":"string"}},"required":["next"],"additionalProperties":false}""")!.AsObject();
            AddContract(state, capability);
            operations.Add(TaskOperations.Describe(capability).Id);
        }
        for (var index = 0; index < tasks; index++)
            plan.Root.Tasks.Add(new() { Id = $"t_{random.Next():x8}", Kind = "operation", Operation = operations[index % distinct],
                Inputs = [new("target", index == 0 ? new() { Kind = "string", Text = "start" } : Link(index - 1))] });
        for (var i = 0; i < outputs; i++) plan.Root.Outputs.Add(new($"returned_{i}", Link(tasks - 1 - i)));
        for (var i = 1; i < originals; i++)
        {
            var id = $"req_{i}";
            var text = $"Obtain authorized record {i} and preserve its position before the next read.";
            var source = $"request:0:clause:{i}";
            construction.Compact!.Sources.Add(new() { Id = source, Version = PlanningGraphCompiler.Fingerprint(text),
                Text = text, Kind = "requirement", Inputs = [], Outputs = [], Indexed = true });
            construction.Compact.RequirementSources[id] = [source];
            state.Requirements!.Outcomes.Add(new(id, text) { Commitments = [] });
            construction.Requirements.Add(new() { Id = id });
        }
        construction.Candidate = new() { Plan = plan, Hash = PlanningConstruction.Hash(plan), BaseHash = PlanningConstruction.Hash(state.Plan!),
            TaskIds = plan.Root.Tasks.Select(t => t.Id).ToList(),
            Extension = new() { Scope = "/root", Complete = true, RequirementIds = construction.Requirements.Select(r => r.Id).ToList() } };
        var context = PlanningBusinessProjection.Build(state, true, tasks - 1, 1, new string('a', 64));
        var review = HybridWorkflowPlanner.ReviewRequest(state, true, context).Request;
        var wire = PlanningModelCalls.PrepareRequest(state, PlanningConstruction.GlobalPurpose, review.Prompt, review.StructuredOutputSchema!.AsObject());
        var estimate = ModelRequestAdmission.EstimateTokens(wire);
        TestContext.Current.TestOutputHelper!.WriteLine($"PROBE {tasks} {distinct} {originals} {outputs} {estimate} " +
            $"composition={context["verification"]!["composition"]!.ToJsonString().Length} requirements={context["requirements"]!.AsArray().Count} " +
            $"actions={context["actions"]!.AsArray().Count} schema={wire.StructuredOutputSchema!.ToJsonString().Length}");
        Assert.Equal(distinct, plan.Root.Tasks.Select(t => t.Operation).Distinct().Count());
        Assert.InRange(estimate, 1, 8000);
        TaskValue Link(int index) => new() { Kind = "output", Source = plan.Root.Tasks[index].Id, Port = "next" };
    }
}
