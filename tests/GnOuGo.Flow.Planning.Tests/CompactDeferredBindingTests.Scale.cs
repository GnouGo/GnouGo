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
    public async Task AdaptiveScale(int count, int catalogSize, int ceiling = 0, int outputLimit = 0)
    {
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
        var (state, _) = Ready(true, $"Follow exactly {count} successor links from start and return the final string as result.");
        if (ceiling != 0)
            state.Request.Generation.MaxInputTokensPerRequest = Math.Min(ceiling, state.Request.Generation.MaxInputTokensPerRequest);
        if (outputLimit != 0) state.Request.Generation.MaxOutputTokens = outputLimit;
        state.Catalog = await TaskPlanCompilerTests.Catalog(runtime.Actual);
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
        runtime.Respond = (request, purpose) =>
        {
            var page = OriginalContext(request);
            var last = done > 0 ? $"n{done - 1}" : null;
            var global = purpose == PlanningConstruction.GlobalPurpose;
            JsonObject response;
            if (global) response = BusinessReviewProtocolTests.Report("ok");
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
                var tasks = Enumerable.Range(done, Math.Min(count - done, state.Construction!.Limits.MaxTasksPerDraft))
                    .Select(i => new PlanTask { Id = $"n{i}", Kind = "operation", Operation = operation.Id, Objective = "Read the successor.",
                        Inputs = [new("target", i == 0 ? new() { Kind = "string", Text = "start" } : Link(i - 1))] }).ToList();
                done += tasks.Count;
                var complete = done == count;
                var extension = new PlanningConstructionExtension
                {
                    Scope = "/root", Tasks = tasks, RequirementIds = ["req_0"], Complete = complete, CompleteBlock = complete,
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
            Assert.True((outputBytes + 2) / 3 <= request.MaxTokens);
            if (outputLimit != 0) Assert.True(request.MaxTokens <= outputLimit);
            samples.Add((JsonNode)new JsonObject { ["phase"] = purpose, ["bytes"] = bytes, ["tokens"] = tokens,
                ["schema"] = Encoding.UTF8.GetByteCount(request.StructuredOutputSchema!.ToJsonString()),
                ["contracts"] = Encoding.UTF8.GetByteCount(page["operations"]?.ToJsonString() ?? ""), ["response"] = outputBytes });
            return wire;
        };
        long review = 0;
        for (var turn = 0; turn < 100 && state.Status != PlanningStatus.FinalReview; turn++)
        {
            state = PlannerFixture.Clone(await Advance(state, runtime));
            runtime.Checkpoints.Clear();
            if (state.Construction!.Candidate is { Extension.Complete: true, Diagnostics.Count: 0, BusinessReviewed: false })
            {
                var proposal = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, true).Request;
                review = ModelRequestAdmission.EstimateTokens(PlanningModelCalls.PrepareRequest(state, PlanningConstruction.GlobalPurpose,
                    proposal.Prompt, proposal.StructuredOutputSchema!.AsObject()));
            }
            if (state.Diagnostics.Count > 0 || PlanningStatus.IsTerminal(state.Status)) break;
        }
        var row = new JsonObject { ["ceiling"] = ceiling, ["tasks"] = count, ["catalog"] = catalogSize, ["samples"] = samples, ["reviewEstimate"] = review,
            ["missingPredecessor"] = missing, ["status"] = state.Status, ["stop"] = state.Diagnostics.FirstOrDefault()?.Code,
            ["elapsedMs"] = stopwatch.ElapsedMilliseconds, ["checkpoints"] = state.Construction!.Checkpoints.Count,
            ["automatic"] = state.InspectionEvents?.Count(item => item.State == "skipped") };
        TestContext.Current.TestOutputHelper!.WriteLine("SCALE " + row.ToJsonString());
        Assert.Equal(0, guard.Calls);
        Assert.Equal(runtime.Calls.Count, state.ModelCalls);
        Assert.Equal(count, done);
        Assert.Equal((count + state.Construction.Limits.MaxTasksPerDraft - 1) / state.Construction.Limits.MaxTasksPerDraft + 1, state.ModelCalls);
        Assert.Equal(0, missing);
        Assert.Equal(PlanningStatus.FinalReview, state.Status);
        Assert.Equal(count, state.Plan!.Root.Tasks.Count);
        Assert.Single(samples, sample => sample!["phase"]!.ToString() == PlanningConstruction.GlobalPurpose);
        PlanningArtifactApproval.Verify(state);
        var hash = state.ComputeArtifactHash();
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { Kind = "approve", ExpectedRevision = state.Revision,
            ArtifactHash = hash, ReviewedRequirementIds = ["req_0"] }, runtime, PlannerFixture.Ct);
        Assert.Equal(PlanningStatus.Approved, state.Status);
        Assert.Equal(hash, state.ApprovedHash);
        var document = new WorkflowCompiler().Compile(WorkflowParser.Parse(state.Yaml!));
        var result = await engine.ExecuteAsync(document.Workflows[document.Entrypoint!], new JsonObject(), PlannerFixture.Ct);
        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal("start" + new string('.', count), result.Outputs!["result"]!.ToString());
        Assert.Equal(Enumerable.Range(0, count).Select(i => "start" + new string('.', i)), invoked);
        Assert.Equal(0, guard.Calls);
        Assert.Equal("closed", Assert.Single(state.Construction!.Requirements).Status);
        Assert.Single(state.Plan!.Root.Outputs);
        TestContext.Current.TestOutputHelper!.WriteLine("VERIFIED " + JsonSerializer.Serialize(new
        {
            status = state.Status, tasks = count, catalogSize, ceiling, outputLimit, verified = true,
            contributions = state.Construction.Checkpoints.Count(c => c.Progress?.NewBehaviors > 0),
            obligations = state.Construction.Requirements.Count(r => r.Status == "closed"), boundOutputs = state.Plan.Root.Outputs.Count,
            invalidated = state.Construction.Checkpoints.Count(c => c.InvalidatedTaskIds.Count != 0),
            repairs = state.ReplanAttempts, rejectedRepairs = 0, reusedAfterRepair = 0,
            admissionFailures = state.RequestMeasurements!.Count(m => m.Admission != "admitted"),
            longestWithoutProgress = state.RequestMeasurements!.SelectMany(m => m.Transitions ?? [])
                .Select(t => t.NonProductiveModelCalls).DefaultIfEmpty().Max()
        }));

        static TaskValue Link(int n) => new() { Kind = "output", Source = $"n{n}", Port = "next" };
    }
}
