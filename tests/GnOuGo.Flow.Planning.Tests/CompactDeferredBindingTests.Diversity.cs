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
    [InlineData(5, 1, true)]
    [InlineData(500, 1, true)]
    [InlineData(20, 20)]
    [InlineData(500, 20)]
    [InlineData(500, 50)]
    [InlineData(500, 100)]
    [InlineData(500, 500)]
    public Task DiverseReaders(int tasks, int distinct, bool fresh = false) =>
        RunReaders(tasks, distinct, fresh, null);

    public static IEnumerable<TheoryDataRow<int, int>> ReaderVariants() =>
        from seed in GenericHoldouts.CatalogSeeds
        from count in GenericHoldouts.Lengths
        select new TheoryDataRow<int, int>(count, seed);

    [Theory]
    [MemberData(nameof(ReaderVariants))]
    public Task UnfamiliarCatalogs(int tasks, int seed) => RunReaders(tasks, Math.Min(tasks, 10), false, seed);

    private static async Task RunReaders(int tasks, int distinct, bool fresh, int? seed)
    {
        var rng = new Random(seed ?? (671 + distinct));
        var methods = Enumerable.Range(0, distinct).Select(_ => $"r{rng.Next():x8}").ToArray();
        rng.Shuffle(methods);
        var factory = new InMemoryMcpClientFactory();
        var source = new MockMcpServerConfig();
        var trace = new List<(string Method, string Target)>();
        foreach (var method in methods)
        {
            var key = seed is null ? "target" : $"arg_{rng.Next():x8}";
            var port = seed is null ? "next" : $"res_{rng.Next():x8}";
            static JsonObject Schema(string name) => new()
            {
                ["type"] = "object", ["properties"] = new JsonObject { [name] = new JsonObject { ["type"] = "string" } },
                ["required"] = new JsonArray(name), ["additionalProperties"] = false
            };
            source.Tools.Add(new() { Name = method, Description = $"Read successor {port} of {key}.", EffectKind = "read",
                InputSchema = Schema(key), OutputSchema = Schema(port) });
            source.ToolHandlers[method] = input =>
            {
                var target = input![key]!.ToString();
                trace.Add((method, target));
                return new() { Content = new JsonObject { [port] = target + "." } };
            };
        }
        factory.RegisterServer("records", source);
        var guard = new RejectInference();
        var engine = new WorkflowEngine { LLMClient = guard, McpClientFactory = factory, HumanInputProvider = new PlanningCorpus.Human(true) };
        var script = new ReaderAdapter();
        var runtime = new TestRuntime(engine) { SnapshotCheckpoints = false, Respond = script.Respond };
        var goal = $"Use {distinct} readers {tasks / distinct} times each. Start at start and pass next into target in one chain. Return the final string as result.";
        if (seed is not null)
            goal = $"Use {distinct} readers {tasks / distinct} times each. Feed start to the first reader, then pass each observed successor to the following reader. Expose the final string as result.";
        var state = fresh ? PlannerFixture.Capture(new()
        {
            Request = new() { TenantId = "test", Prompt = goal, Options = new JsonObject { ["automatic_correction"] = true },
                MaxModelCalls = 192, Policy = new() { MaxStepsTotal = 1500, MaxStepsPerWorkflow = 1500 } },
            Construction = new() { Limits = new() { PhasePolicy = PlanningConstructionPhasePolicy.SmallContext() } }
        }) : Ready(false, goal, true).Item1;
        if (fresh)
        {
            Assert.Null(state.Plan);
            Assert.Null(state.Catalog);
            Assert.Null(PlanningCompactConstruction.CurrentBlock(state));
        }
        else
        {
            state.Catalog = await TaskPlanCompilerTests.Catalog(runtime.Actual);
            state.Request.MaxModelCalls = 512;
            state.Request.Generation.MaxInputTokensPerRequest = Math.Min(8000, state.Request.Generation.MaxInputTokensPerRequest);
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
        }
        Assert.False(PlanningTokenThresholds.OptimizationAdvisory(state.Request));
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        var planning = Stopwatch.StartNew();
        var allocation = GC.GetTotalAllocatedBytes();
        for (var turn = 0; turn < state.Request.MaxModelCalls * 2 && state.Status != PlanningStatus.FinalReview; turn++)
        {
            state = await Advance(state, runtime);
            if (state.Diagnostics.Any(d => d.Required) || PlanningStatus.IsTerminal(state.Status)) break;
        }
        planning.Stop();
        TestContext.Current.TestOutputHelper!.WriteLine("DIVERSE " + JsonSerializer.Serialize(new
        {
            tasks, distinct, fresh, accepted = state.Plan?.Root.Tasks.Count, state.Status, state.ModelCalls,
            phases = state.RequestMeasurements!.Where(m => m.Admission == "admitted").GroupBy(m => m.Phase)
                .ToDictionary(g => g.Key, g => new { calls = g.Count(), tokens = g.Sum(m => m.EstimatedInputTokens),
                    peak = g.Max(m => m.EstimatedInputTokens) }),
            cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds, allocatedBytes = GC.GetTotalAllocatedBytes() - allocation,
            peakBytes = process.PeakWorkingSet64, state.Construction!.Checkpoints.Count,
            rejected = state.RequestMeasurements!.Count(m => m.Admission == "rejected_before_dispatch"),
            firstRejection = state.RequestMeasurements!.Where(m => m.Admission == "rejected_before_dispatch")
                .Select(m => new { m.Phase, m.EstimatedInputTokens }).FirstOrDefault(),
            stop = state.Diagnostics.FirstOrDefault()?.Message
        }));
        foreach (var m in state.RequestMeasurements!.Where(m => m.Admission == "rejected_before_dispatch"))
            TestContext.Current.TestOutputHelper!.WriteLine($"REJECTED {m.Phase} {m.EstimatedInputTokens} " +
                string.Join(" ", m.Components.Select(c => $"{c.Component}={c.SerializedBytes}")));
        Assert.True(state.Status == PlanningStatus.FinalReview, string.Join(" ", state.Diagnostics.Select(d => d.Code + " " + d.Message)));
        Assert.Equal(tasks, state.Plan!.Root.Tasks.Count);
        if (fresh)
            foreach (var phase in new[] { PlanningCompactConstruction.IntentPurpose, PlanningCompactConstruction.SelectPurpose,
                PlanningCompactConstruction.DiscoveryPurpose })
                Assert.Contains(runtime.Calls, r => r.StructuredOutputSchema!["title"]!.ToString() == phase);
        Assert.Equal(tasks, script.Reviewed);
        Assert.Equal(distinct, state.Plan.Root.Tasks.Select(t => t.Operation).Distinct().Count());
        Assert.DoesNotContain(state.RequestMeasurements!, m => m.Admission == "rejected_before_dispatch");
        PlanningArtifactApproval.Verify(state);
        state = await TestRuntime.ApproveAsync(state, engine, "req_0", $"readers/{distinct}");
        var compile = Stopwatch.StartNew();
        var document = new WorkflowCompiler().Compile(WorkflowParser.Parse(state.Yaml!));
        compile.Stop();
        var execution = Stopwatch.StartNew();
        var result = await engine.ExecuteAsync(document.Workflows[document.Entrypoint!], new JsonObject(), PlannerFixture.Ct);
        execution.Stop();
        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(0, guard.Calls);
        Assert.Equal("start" + new string('.', tasks), result.Outputs!["result"]!.ToString());
        Assert.Equal(Enumerable.Range(0, tasks).Select(n => "start" + new string('.', n)), trace.Select(t => t.Target));
        if (seed is not null)
        {
            var maxInput = runtime.Calls.Max(r => ModelRequestAdmission.EstimateTokens(r));
            Assert.InRange(maxInput, 1, 7999);
            TestContext.Current.TestOutputHelper!.WriteLine("CATALOG " + JsonSerializer.Serialize(new
            {
                tasks, seed, distinct, maxInput, planningMs = planning.Elapsed.TotalMilliseconds,
                compileMs = compile.Elapsed.TotalMilliseconds, executionMs = execution.Elapsed.TotalMilliseconds
            }));
        }
        Assert.Equal(methods.Order(), trace.Select(t => t.Method).Distinct().Order());
        Assert.All(trace.GroupBy(t => t.Method), group => Assert.Equal(tasks / distinct, group.Count()));
        TestContext.Current.TestOutputHelper!.WriteLine("VERIFIED " + JsonSerializer.Serialize(new { status = state.Status, verified = true }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    public void OneGrantedReadInputOffersOnlyVisibleCompatibleObservations(bool collection, bool ordered = false)
    {
        const string path = "/tasks/resolve/inputs/target";
        var (state, _) = Ready(true, "Resolve the current record in the original locale.", true);
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        var contract = Contract();
        var consumer = Contract();
        consumer.Id = consumer.Method = "resolve_key";
        consumer.InputSchema["properties"]!["locale"] = JsonNode.Parse("""{"type":"string","enum":["fr","en"]}""");
        consumer.InputSchema["required"]!.AsArray().Add("locale");
        for (var index = 0; index < 96; index++)
            consumer.InputSchema["properties"]!["locale"]!["enum"]!.AsArray().Add($"alternate_{index:D3}_" + new string('a', 72));
        contract.OutputSchema = JsonNode.Parse("""
            {"type":"object","properties":{"key":{"type":"string"},"score":{"type":"integer"}},
             "required":["key","score"],"additionalProperties":false}
            """)!.AsObject();
        if (collection)
        {
            var keys = JsonNode.Parse("""{"type":"array","items":{"type":"string"}}""")!;
            contract.OutputSchema["properties"]!["key"] = keys;
            consumer.InputSchema["properties"]!["target"] = keys.DeepClone();
        }
        state.Catalog!.Capabilities.AddRange([contract, consumer]);
        PlanTask Read(string id, string objective) => new()
        {
            Id = id, Kind = "operation", Operation = TaskOperations.Describe(contract).Id, Objective = objective,
            Inputs = [new("target", new() { Kind = "string", Text = id })]
        };
        var plan = new TaskPlan();
        plan.Root.Tasks = [Read("past", "Read archived key."), Read("current", "Read active key."),
            Read("resolve", "Resolve the active key."), Read("later", "Read downstream key.")];
        plan.Root.Tasks[2].Operation = TaskOperations.Describe(consumer).Id;
        plan.Root.Tasks[2].Inputs.Add(new("locale", new() { Kind = "string", Text = "fr" }));
        plan.Root.Tasks[2].Inputs[0] = new("target", new() { Kind = "output", Source = "past", Port = "key" });
        if (ordered) plan.Root.Tasks[2].Inputs[0] = new("target", new() { Kind = "string_operation", Text = "concat",
            Items = [new() { Kind = "string", Text = "-" }, plan.Root.Tasks[2].Inputs[0].Value] });
        var hash = PlanningConstruction.Hash(plan);
        state.Diagnostics = [new("CONSTRUCTION_BUSINESS_REVIEW", path, "The resolution uses the archived key.")];
        state.Construction!.Candidate = new()
        {
            Plan = plan, Hash = hash, AuthorizedPaths = [path, "/tasks/resolve/inputs/locale"], TaskIds = ["resolve"],
            Diagnostics = state.Diagnostics,
            Reviews = [new JsonObject { ["candidateHash"] = hash, ["pendingRepairPaths"] = new JsonArray(path) }]
        };
        var (authority, _, unsupported) = HybridWorkflowPlanner.ScopedRepairAuthority(state, state.Construction.Candidate);
        Assert.Empty(unsupported);
        Assert.Equal(path, Assert.Single(authority.EditablePaths!));
        var request = PlanningConstruction.RepairRequest(state, authority);
        var issued = PlanningModelCalls.PrepareRequest(state, "replan", request.Prompt, request.StructuredOutputSchema!.AsObject());
        var estimate = ModelRequestAdmission.EstimateTokens(issued);
        TestContext.Current.TestOutputHelper!.WriteLine($"OBSERVATION collection={collection} input={estimate} schemaBytes={issued.StructuredOutputSchema!.ToJsonString().Length}");
        Assert.Empty(PlanningContractValidation.ValidateSchema(issued.StructuredOutputSchema!, true));
        var repair = PlanningRepairPatch.RequestContext(request)["repair"]!;
        Assert.Equal(path, Assert.Single(repair["slots"]!.AsArray())!["location"]!.ToString());
        Assert.Equal(new[] { "past", "current" }, repair["observations"]!.AsArray().Select(o => o!["source"]!.ToString()));
        Assert.Contains("Read active key.", repair["observations"]!.ToJsonString());
        Assert.Single(repair["contracts"]!.AsArray().SelectMany(c => c!["selectedInputs"]!.AsArray()));
        Assert.DoesNotContain("alternate_", request.Prompt);
        Assert.Contains("fixedSiblingDirectory", request.Prompt);
        Assert.Contains("locale", repair["tasks"]!.ToJsonString());
        Assert.InRange(estimate, 1, 5999);
        var edit = new RepairEdit { Slot = "s0", Action = "replace", Value = JsonNode.Parse(
            """{"kind":"output","source":"current","port":"key"}""") };
        var patch = new RepairPatch { Edits = [edit] };
        if (ordered)
        {
            var direct = edit.Value!;
            edit.Value = JsonNode.Parse("""{"kind":"string_operation","text":"concat","items":[{"kind":"output","source":"current","port":"key"},{"kind":"string","text":"-"}]}""");
            var fixedOrder = PlanningRepairPatch.Apply(authority, patch, request);
            var items = fixedOrder.Root.Tasks[2].Inputs[0].Value.Items;
            Assert.Equal("current", items[0].Source);
            Assert.Equal("-", items[1].Text);
            edit.Value!["items"]![0]!["source"] = "later";
            Assert.Throws<PlanningResponseException>(() => PlanningRepairPatch.Apply(authority, patch, request));
            edit.Value = direct;
        }
        var corrected = PlanningRepairPatch.Apply(authority, patch, request);
        Assert.Equal("current", corrected.Root.Tasks[2].Inputs[0].Value.Source);
        corrected.Root.Tasks[2].Inputs[0] = plan.Root.Tasks[2].Inputs[0];
        Assert.Equal(hash, PlanningConstruction.Hash(corrected));
        Assert.Equal(hash, PlanningConstruction.Hash(authority.Plan));
        edit.Value!["source"] = "later";
        Assert.Throws<PlanningResponseException>(() => PlanningRepairPatch.Apply(authority, patch, request));
        edit.Value["source"] = "current";
        edit.Value["port"] = "score";
        Assert.Throws<PlanningResponseException>(() => PlanningRepairPatch.Apply(authority, patch, request));
        edit.Value["port"] = "key";
        edit.Slot = "s1";
        Assert.Throws<PlanningResponseException>(() => PlanningRepairPatch.Apply(authority, patch, request));
        edit.Slot = "s0";
        authority.Construction!.Evidence = new() { ["task:past"] = new JsonObject() };
        Assert.Null(PlanningRepairContext.Build(authority)["observations"]);
        Assert.True(PlanningRepairPatch.Verify(authority, request));
        var stale = PlannerFixture.Clone(authority);
        stale.Plan!.Root.Tasks[2].Inputs[1].Value.Text = "en";
        Assert.Throws<PlanningConflictException>(() => PlanningRepairPatch.Apply(stale, patch, request));
        stale = PlannerFixture.Clone(authority);
        stale.Catalog!.Policy.DeniedCapabilityIds.Add(contract.Id);
        Assert.Throws<PlanningConflictException>(() => PlanningRepairPatch.Apply(stale, patch, request));
    }

    [Theory]
    [InlineData("Append .go to the grade", "blue.go")]
    [InlineData("Place .go before the grade", ".goblue")]
    [InlineData("Keep the grade unchanged", "blue")]
    [InlineData("Enclose the grade in brackets", "[blue]")]
    [InlineData("Append .go to the grade", "blue.go", true)]
    [InlineData("Place .go before the grade", ".goblue", true)]
    [InlineData("Keep the grade unchanged", "blue", true)]
    [InlineData("Enclose the grade in brackets", "[blue]", true)]
    [InlineData("Append .go to the grade", "blue.go", false, true)]
    [InlineData("Place .go before the grade", ".goblue", false, true)]
    [InlineData("Keep the grade unchanged", "blue", false, true)]
    [InlineData("Enclose the grade in brackets", "[blue]", false, true)]
    [InlineData("Keep the grade unchanged", "blue", true, true, true)]
    [InlineData("Append .go to the grade", ".goblue", true, false, false, "blue.go")]
    [InlineData("Append .go to the grade", "blue", true, false, false, "blue.go")]
    [InlineData("Keep the grade unchanged", "blue.go", true, false, false, "blue")]
    [InlineData("Enclose the grade in brackets", "[blue]", true, false, false, "blue]")]
    [InlineData("Append .go to the grade", ".goblue", true, true, true, null, true)]
    [InlineData("Append .go to the grade", ".goblue", true, true, true, null, true, true)]
    [InlineData("Keep the grade unchanged", "blue", true, true, false, null, false, false, true)]
    [InlineData("Keep the grade unchanged", "blue", true, true, false, null, false, false, false, true)]
    [InlineData("Keep the grade unchanged", "blue", true, true, false, null, false, false, false, true, true)]
    public async Task FreshReadsComposeThroughOneExplicitRuntimeTransformation(string instruction, string expected,
        bool together = false, bool mixed = false, bool numeric = false, string? conflictingReview = null, bool repair = false, bool retry = false,
        bool unrelated = false, bool extract = false, bool challenge = false)
    {
        var trace = new List<string>();
        var service = new MockMcpServerConfig { Description = "Current grade and routing registry." };
        void Add(string name, string description, string key, string port, string result)
        {
            static JsonObject Field(string name) => new()
            {
                ["type"] = "object", ["properties"] = new JsonObject { [name] = new JsonObject { ["type"] = "string" } },
                ["required"] = new JsonArray(name), ["additionalProperties"] = false
            };
            service.Tools.Add(new() { Name = name, Description = description, EffectKind = "read",
                InputSchema = Field(key), OutputSchema = Field(port) });
            service.ToolHandlers[name] = input =>
            {
                trace.Add(name + "/" + input![key]!.ToString());
                return new() { Content = new JsonObject { [port] = result } };
            };
        }
        Add("m2", "Read the destination for a route key.", "route", "destination", "delta");
        Add("m0", "Only the previous grade for a series.", "series", "grade", "obsolete");
        Add("m1", "Read the current grade for a series.", "series", "grade", "blue");
        if (numeric) service.Tools[2].InputSchema!["properties"]!["series"]!["type"] = "integer";
        mixed |= together;
        if (mixed)
        {
            Add("m3", "An older grade archive.", "series", "grade", "unused");
            service.Tools.Add(new() { Name = "m4", Description = "Edit a routing label.", EffectKind = "write",
                InputSchema = service.Tools[0].InputSchema, OutputSchema = service.Tools[0].OutputSchema });
        }
        if (unrelated)
        {
            Add("m5", "Compare two grades.", "series", "grade", "unused");
            var schema = service.Tools[^1].InputSchema!;
            schema["properties"]!["other"] = new JsonObject { ["type"] = "string" };
            schema["required"]!.AsArray().Add("other");
            service.Tools.Reverse();
        }
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("registry", service);
        var guard = new RejectInference();
        var engine = new WorkflowEngine { LLMClient = guard, McpClientFactory = factory, HumanInputProvider = new PlanningCorpus.Human(true) };
        var runtime = new TestRuntime(engine);
        var series = numeric ? "724" : "K";
        var goal = $"Read the current grade for series {series}. {instruction} and use the route key to read the destination. Return it as result.";
        if (retry) goal += " Keep the series code fixed. The grade is available only at execution time. The destination must be the value returned by the routing service, even if the looked-up grade changes between runs.";
        if (repair) goal += " Read each registry only once. Use the actual observed value even when an older grade exists. Return only the destination string. No files, caller parameters or runtime inference.";
        var state = CapturedDecisionExecutionTests.Capture(goal);
        long input = 0;
        var started = System.Diagnostics.Stopwatch.StartNew();
        var drafts = 0;
        var bindings = 0;
        var reviews = 0;
        var edits = 0;
        long maximum = 0;
        runtime.Respond = (request, phase) =>
        {
            var estimate = ModelRequestAdmission.EstimateTokens(request);
            input += estimate;
            PlanningConstructionPhasePolicies.ValidateIssued(request, state.Request);
            maximum = Math.Max(estimate, maximum);
            Assert.InRange(estimate, 1, phase is "construction_implementation" or "construction_discovery" ? 6000 : 7999);
            var view = OriginalContext(request);
            var schema = request.StructuredOutputSchema!;
            Assert.Empty(PlanningContractValidation.ValidateSchema(schema, true));
            if (schema["properties"]?["readingV2"] is not null)
            {
                Assert.Null(view["actions"]);
                Assert.Null(view["step"]);
                Assert.Null(view["requestedObservations"]);
                var meanings = view["meanings"]!.AsArray();
                string Meaning(string text) => meanings.Single(row => row![1]!.ToString().Contains(text, StringComparison.Ordinal))![0]!.ToString();
                var added = instruction.Contains(".go", StringComparison.Ordinal);
                var append = instruction.StartsWith("Append", StringComparison.Ordinal);
                var chain = new JsonObject
                {
                    ["key"] = new JsonObject { ["quote"] = series, ["occurrence"] = 1 },
                    ["first"] = Meaning("current grade"), ["output"] = "result",
                    ["then"] = new JsonArray(new JsonObject { ["meaning"] = Meaning("destination"),
                        ["prefix"] = added && !append ? ".go" : "", ["suffix"] = added && append ? ".go" : "" })
                };
                // A described punctuation mark without a literal spelling needs semantic review.
                var decision = conflictingReview is not null || instruction.Contains("brackets", StringComparison.Ordinal)
                    ? new JsonObject { ["claims"] = new JsonArray(new JsonObject { ["role"] = "identifier", ["source"] = chain["key"]!.DeepClone() }) }
                    : new JsonObject { ["chain"] = chain };
                return new() { Json = new JsonObject { ["readingV2"] = decision } };
            }
            if (phase == PlanningCompactConstruction.IntentPurpose && extract)
            {
                Assert.Null(view["actions"]);
                Assert.Null(view["readInterfaces"]);
                var response = JsonNode.Parse("""
                    {"intent":{"readChain":{"output":"result","key":"K","first":"current grade",
                        "then":[{"argument":"unchanged","observation":"destination"}]}}}
                    """)!;
                if (challenge) response["intent"]!["readChain"]!["then"]![0]!["argument"] = new JsonObject { ["prefix"] = "K" };
                Assert.Empty(PlanningModelCalls.ValidateResponseFindings(response, schema));
                return new() { Json = response };
            }
            if (phase == PlanningCompactConstruction.IntentPurpose)
                return new() { Json = JsonNode.Parse(numeric ?
                    """{"intent":{"singleBlock":{"outputs":[{"name":"result","type":"string"}],"numberRole":"identifier"}}}""" :
                    """{"intent":{"singleBlock":{"outputs":[{"name":"result","type":"string"}],"exactSteps":null}}}""") };
            if (phase == PlanningCompactConstruction.ImplementationPurpose)
            {
                var source = view["providerRequests"]!["items"]!.AsArray().First(r => r!["description"]!.ToString().Contains("registry", StringComparison.Ordinal))!;
                return Wire(request, new() { ["baseHash"] = schema["properties"]!["baseHash"]!["enum"]![0]!.DeepClone(), ["step"] = new JsonObject
                {
                    ["kind"] = "inspect", ["scope"] = "/root", ["closeRequirementIds"] = new JsonArray(), ["outputNames"] = new JsonArray(),
                    ["discoveryRequests"] = new JsonArray(new JsonObject
                    {
                        ["sourceId"] = source["sourceId"]!.DeepClone(), ["focusId"] = source["focusId"]!.DeepClone(),
                        ["cursor"] = null, ["operationIds"] = null, ["query"] = null, ["justification"] = "Find grade and routing operations."
                    })
                } });
            }
            if (phase == PlanningCompactConstruction.DiscoveryPurpose)
            {
                Assert.Contains("previous grade", request.Prompt);
                Assert.Contains("destination", request.Prompt);
                Assert.Equal(unrelated ? 5 : mixed ? 4 : 3, view["readInterfaces"]!.AsArray().Count);
                if (++bindings == 1)
                {
                    Assert.Empty(view["selectedInputs"]!.AsArray());
                    Assert.Equal("result", view["requestedReturn"]?.ToString());
                    if (extract) Assert.Equal("current grade", view["requestedObservations"]!["first"]!.ToString());
                    foreach (var row in view["readInterfaces"]!.AsArray())
                    {
                        var descriptor = row!["operation"]!.AsObject();
                        Assert.False(descriptor.ContainsKey("id"));
                        Assert.False(descriptor.ContainsKey("version"));
                        Assert.False(string.IsNullOrEmpty(descriptor["description"]?.ToString()));
                        Assert.Equal(row["name"]!.ToString() == "m5" ? 2 : 1, descriptor["inputs"]!.AsArray().Count);
                        Assert.Single(descriptor["outputs"]!.AsArray());
                    }
                }
                else
                {
                    Assert.Equal("grade", Assert.Single(view["selectedInputs"]!.AsArray())!["port"]!.ToString());
                    Assert.DoesNotContain("Pretend delivery", request.Prompt);
                    var usage = view["plannedReads"]!.AsArray().OfType<JsonObject>().ToDictionary(row => row["name"]!.ToString());
                    Assert.Equal("step_1", Assert.Single(usage["m1"]["tasks"]!.AsArray())!.ToString());
                    Assert.Empty(usage["m0"]["tasks"]!.AsArray());
                    Assert.Empty(usage["m2"]["tasks"]!.AsArray());
                    var issued = runtime.Checkpoints.Last(snapshot => snapshot.PendingCall?.Id == request.ClientRequestId);
                    var stale = PlannerFixture.Clone(issued);
                    Assert.Single(PlanningCompactConstruction.ResolveDiscoveryNames(stale, request.Prompt, ["m2"]));
                    stale.Plan!.Root.Tasks[0].Id = "substitute";
                    Assert.Throws<PlanningConflictException>(() =>
                        PlanningCompactConstruction.ResolveDiscoveryNames(stale, request.Prompt, ["m2"]));
                }
                var operation = bindings == 1 ? "m1" : "m2";
                return Wire(request, new() { ["binding"] = new JsonObject { ["kind"] = "operation", ["operationIds"] = together ? new JsonArray("m1", "m2") : new JsonArray(operation) } });
            }
            if (phase == "replan")
            {
                Assert.True(repair);
                Assert.InRange(++edits, 1, retry ? 2 : 1);
                Assert.NotNull(view["defectProgress"]);
                Assert.Contains("prefix", request.Prompt);
                Assert.DoesNotContain("Transforms see only", request.Prompt);
                Assert.DoesNotContain("Bind a declared return directly", request.Prompt);
                var previous = Assert.Single(view["requirements"]![0]!["acceptedProgress"]!["items"]!.AsArray())!;
                Assert.Null(previous["tasks"]);
                Assert.NotNull(previous["evidence"]);
                Assert.Contains(view["repair"]!["slots"]!.AsArray(), s => s!["location"]!.ToString() == "/tasks/step_2/requires");
                var target = view["repair"]!["slots"]!.AsArray().Single(s =>
                    s!["location"]!.ToString() == "/tasks/step_2/inputs")!;
                var suffix = retry && edits == 1 ? ".wrong" : ".go";
                var corrected = new JsonObject { ["prefix"] = "", ["suffix"] = suffix };
                expected = "blue" + suffix;
                var patchReply = Wire(request, new() { ["patch"] = new JsonObject { ["edits"] = new JsonArray(new JsonObject
                    { ["slot"] = target["id"]!.DeepClone(), ["action"] = "replace", ["value"] = new JsonArray(new JsonObject { ["name"] = "route", ["value"] = corrected }) }) } });
                Assert.Empty(PlanningModelCalls.ValidateResponseFindings(patchReply.Json!, schema));
                if (edits == 2)
                {
                    var guarded = patchReply.Json!.DeepClone();
                    var guardEdit = JsonNode.Parse("""
                        {"slot":"s1","action":"replace","value":{"kind":"predicate","predicate":"not_equal",
                         "items":[{"kind":"output","source":"step_1","port":"grade"},{"kind":"string","text":""}]}}
                        """)!;
                    guarded["choiceV1"]!["patch"]!["edits"]!.AsArray().Add(guardEdit);
                    Assert.Empty(PlanningModelCalls.ValidateResponseFindings(guarded, schema));
                    guardEdit["value"]!["items"]![0]!["source"] = "step_2";
                    Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(guarded, schema));
                }
                var invalid = patchReply.Json!.DeepClone();
                var inputs = invalid["choiceV1"]!["patch"]!["edits"]![0]!["value"]!.AsArray();
                inputs.Add(inputs[0]!.DeepClone());
                Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(invalid, schema));
                inputs.RemoveAt(1);
                inputs[0]!["name"] = "unlisted";
                Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(invalid, schema));
                inputs[0]!["name"] = "route";
                inputs[0]!["value"] = new JsonObject { ["kind"] = "string", ["text"] = "724.go" };
                Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(invalid, schema));
                return patchReply;
            }
            if (phase == PlanningConstruction.GlobalPurpose)
            {
                if (!repair && together && expected == "blue.go")
                    CompareReviewEvidence(runtime.Checkpoints.Last(snapshot => snapshot.PendingCall?.Id == request.ClientRequestId));
                var actions = view["actions"]!.AsArray();
                var flow = view["readFlow"]!;
                Assert.Equal(2, flow["invocations"]!.GetValue<int>());
                var link = Assert.Single(flow["argumentLinks"]!.AsArray())!;
                Assert.Equal(actions[0]!["id"]!.ToString(), link["source"]!.ToString());
                Assert.Equal("grade", link["port"]!.ToString());
                Assert.Equal(actions[1]!["id"]!.ToString(), link["consumer"]!.ToString());
                Assert.Equal("route", link["argument"]!.ToString());
                Assert.Equal(expected == "blue", link["unchanged"]?.GetValue<bool>() ?? false);
                Assert.Equal(expected switch { ".goblue" => ".go", "[blue]" => "[", _ => null }, link["prefix"]?.ToString());
                Assert.Equal(expected switch { "blue.go" => ".go", "blue.wrong" => ".wrong", "[blue]" => "]", _ => null }, link["suffix"]?.ToString());
                var export = Assert.Single(flow["returnLinks"]!.AsArray())!;
                Assert.Equal(actions[1]!["id"]!.ToString(), export["source"]!.ToString());
                Assert.Equal("destination", export["port"]!.ToString());
                Assert.Equal("result", export["output"]!.ToString());
                Assert.Equal(1, link["check"]!.GetValue<int>());
                if (extract && reviews == 0)
                {
                    var conflicts = view["sourceExpectation"]!["conflicts"]!.AsArray();
                    if (challenge)
                    {
                        Assert.Single(conflicts);
                        reviews++;
                        return Wire(request, new() { ["decision"] = new JsonObject { ["verdict"] = "challenge",
                            ["reason"] = "K is the series, not a prefix.", ["quote"] = instruction } });
                    }
                    Assert.Empty(conflicts);
                }
                else Assert.Null(view["sourceExpectation"]);
                if (++reviews <= (retry ? 2 : 1) && repair)
                    return Wire(request, new() { ["decision"] = new JsonObject
                    {
                        ["verdict"] = "needs_change", ["reason"] = reviews == 2 ?
                            "The route uses the wrong literal suffix. Use .go after the current observed grade instead of .wrong. Do not change the first read, its contract, or the destination output. The original specifies a fixed addition after the grade. A different suffix selects a different destination, even when the result type is correct. " +
                            "The resulting route must use precisely the specified text appended to the value supplied by the registry. " +
                            "Keep the exact initial identifier, pass the actual observation, and preserve the original caller result name. " +
                            "The destination must remain the result of the second read and no other lookup is required." :
                            "The route places .go before the observed grade instead of after it. " +
                            "The first lookup supplies the requested current grade, but the next read uses the wrong route key. " +
                            "The caller will receive the destination for a different key even though the public result has the requested name and type. " +
                            "Retain the first read and change the order of the argument pieces.",
                        ["obligations"] = new JsonArray(view["requirements"]![0]!["id"]!.DeepClone()),
                        ["targets"] = new JsonArray(link["consumer"]!.DeepClone())
                    } });
                var report = BusinessReviewProtocolTests.Report("ok");
                Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(report, schema));
                var parts = (conflictingReview ?? expected).Split("blue", StringSplitOptions.None);
                report["decision"]!["expected"] = new JsonArray(new JsonObject { ["prefix"] = parts[0], ["suffix"] = parts[1] });
                Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(report, schema));
                Assert.False(HybridWorkflowPlanner.TextExpectationsMatch(view, report));
                report["decision"]!["quote"] = "Printed in a catalog, absent from the source.";
                Assert.False(HybridWorkflowPlanner.TextExpectationsMatch(view, report));
                report["decision"]!["quote"] = instruction;
                Assert.Empty(PlanningModelCalls.ValidateResponseFindings(report, schema));
                Assert.Equal(conflictingReview is null, HybridWorkflowPlanner.TextExpectationsMatch(view, report));
                return Wire(request, report);
            }
            Assert.Equal(PlanningConstruction.DraftPurpose, phase);
            var items = new JsonArray();
            if (expected.StartsWith('.')) items.Add(JsonNode.Parse("""{"kind":"string","text":".go"}"""));
            if (expected.StartsWith('[')) items.Add(JsonNode.Parse("""{"kind":"string","text":"["}"""));
            items.Add(JsonNode.Parse("""{"kind":"output","source":"step_1","port":"grade"}"""));
            if (expected.EndsWith(".go", StringComparison.Ordinal)) items.Add(JsonNode.Parse("""{"kind":"string","text":".go"}"""));
            if (expected.EndsWith(']')) items.Add(JsonNode.Parse("""{"kind":"string","text":"]"}"""));
            if (together && view["returnToCaller"] is null)
            {
                drafts++;
                Assert.DoesNotContain("Transforms see only", request.Prompt);
                Assert.DoesNotContain(PlanningPromptPresentation.LifecycleScopeSemantics, request.Prompt);
                var previous = view["operations"]![1]!["observation"]!;
                Assert.Equal("step_1", previous["source"]!.ToString());
                Assert.Equal("grade", previous["port"]!.ToString());
                var sides = expected.Split("blue", StringSplitOptions.None);
                var decision = new JsonObject { ["extension"] = new JsonObject { ["bindings"] = new JsonObject
                    { ["step_1"] = numeric ? JsonValue.Create(724) : new JsonObject { ["series"] = series },
                      ["step_2"] = new JsonObject { ["prefix"] = sides[0], ["suffix"] = sides[1] } } } };
                if (extract)
                {
                    var guessed = decision.DeepClone().AsObject();
                    guessed["extension"]!["bindings"]!["step_1"]!["series"] = "grade";
                    Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(Wire(request, guessed).Json!, schema));
                }
                if (numeric)
                {
                    var guessed = decision.DeepClone().AsObject();
                    guessed["extension"]!["bindings"]!["step_1"] = 725;
                    Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(Wire(request, guessed).Json!, schema));
                }
                var linkedAnswer = Wire(request, decision);
                Assert.Empty(PlanningModelCalls.ValidateResponseFindings(linkedAnswer.Json!, schema));
                var pending = PlannerFixture.Clone(runtime.Checkpoints.Last(snapshot => snapshot.PendingCall?.Id == request.ClientRequestId));
                var canonical = PlanningModelCalls.CanonicalEvidenceRequest(pending.PendingCall!);
                var edited = PlannerFixture.Clone(pending);
                edited.Catalog!.Policy.DeniedCapabilityIds.Add(edited.Discovery.Resolved.First().Id);
                Assert.Throws<PlanningConflictException>(() => PlanningConstruction.NormalizeDraftResponse(edited, decision, canonical));
                if (!numeric)
                {
                    Assert.True(view["namedFirstText"]!.GetValue<bool>());
                    var renamed = decision.DeepClone().AsObject();
                    renamed["extension"]!["bindings"]!["step_1"] = new JsonObject { ["alternate"] = series };
                    Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(Wire(request, renamed).Json!, schema));
                    Assert.Throws<PlanningResponseException>(() => PlanningConstruction.NormalizeDraftResponse(pending, renamed, canonical));
                    var blank = decision.DeepClone().AsObject();
                    blank["extension"]!["bindings"]!["step_1"]!["series"] = "";
                    Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(Wire(request, blank).Json!, schema));
                    blank["extension"]!["bindings"]!["step_1"]!["series"] = goal + "!";
                    Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(Wire(request, blank).Json!, schema));
                    var ungrounded = decision.DeepClone();
                    ungrounded["extension"]!["bindings"]!["step_1"]!["series"] = "invented series";
                    Assert.Throws<PlanningResponseException>(() => PlanningConstruction.NormalizeDraftResponse(pending, ungrounded, canonical));
                    ungrounded["extension"]!["bindings"]!["step_1"]!["series"] = "series k";
                    Assert.Throws<PlanningResponseException>(() => PlanningConstruction.NormalizeDraftResponse(pending, ungrounded, canonical));
                }
                var modified = decision.DeepClone();
                modified["extension"]!["bindings"]!["step_2"] = new JsonArray(JsonNode.Parse("""{"kind":"string","text":"invented"}"""));
                var invalidWire = linkedAnswer.Json!.DeepClone();
                invalidWire["choiceV1"]!["extension"]!["bindings"]!["step_2"] = modified["extension"]!["bindings"]!["step_2"]!.DeepClone();
                Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(invalidWire, schema));
                Assert.Throws<PlanningResponseException>(() => PlanningConstruction.NormalizeDraftResponse(pending, modified, canonical));
                var incomplete = decision.DeepClone();
                incomplete["extension"]!["bindings"]!["step_2"]!.AsObject().Remove("suffix");
                Assert.Throws<PlanningResponseException>(() => PlanningConstruction.NormalizeDraftResponse(pending, incomplete, canonical));
                // A captured ordered-pieces request still expands the exact old answer.
                var old = PlanningRepairPatch.RequestContext(canonical);
                old["operations"]![1]!["observation"]!["port"] = "unknown";
                Assert.Throws<PlanningConflictException>(() => PlanningCompactConstruction.ExpandBindings(pending,
                    pending.Construction!.Compact!.CurrentStep!, old, decision["extension"]!["bindings"]!.AsObject()));
                old["operations"]![1]!.AsObject().Remove("observation");
                var legacy = decision["extension"]!["bindings"]!.DeepClone().AsObject();
                if (!numeric)
                {
                    old.Remove("namedFirstText");
                    old["copyFirstText"] = true;
                    legacy["step_1"] = series;
                }
                legacy["step_2"] = items;
                var restoredExtension = PlanningCompactConstruction.ExpandBindings(pending,
                    pending.Construction!.Compact!.CurrentStep!, old, legacy);
                var normalized = PlanningConstruction.NormalizeDraftResponse(pending, decision, canonical);
                Assert.True(JsonNode.DeepEquals(normalized["extension"], restoredExtension));
                return linkedAnswer;
            }
            if (view["returnToCaller"] is not null)
            {
                var first = !together && drafts == 1;
                var taskCount = together ? 2 : drafts;
                var usage = view["plannedReads"]!.AsArray().OfType<JsonObject>().ToDictionary(row => row["name"]!.ToString());
                Assert.Empty(usage["m0"]["tasks"]!.AsArray());
                Assert.Equal("step_1", Assert.Single(usage["m1"]["tasks"]!.AsArray())!.ToString());
                Assert.Equal(taskCount - 1, usage["m2"]["tasks"]!.AsArray().Count);
                Assert.Equal(taskCount, view["readFlow"]!["invocations"]!.GetValue<int>());
                Assert.Equal(taskCount - 1, view["readFlow"]!["argumentLinks"]!.AsArray().Count);
                Assert.Empty(view["readFlow"]!["returnLinks"]!.AsArray());
                Assert.DoesNotContain("Pretend delivery", request.Prompt);
                if (!first)
                {
                    var route = view["accepted"]!["root"]!["tasks"]![1]!["inputs"]![0]!["value"]!;
                    var read = expected == "blue" ? route : route["items"]![expected == "blue.go" ? 0 : 1]!;
                    Assert.Equal("step_1", read["source"]!.ToString());
                    Assert.Equal("grade", read["port"]!.ToString());
                }
                return Wire(request, JsonNode.Parse(first ?
                    """{"step":{"kind":"discover","scope":"/root","inputs":[{"kind":"output","source":"step_1","port":"grade"}]}}""" :
                    """{"step":{"kind":"contribute","returnValue":{"kind":"output","source":"step_2","port":"destination"}}}""")!.AsObject());
            }
            JsonObject Draft(JsonArray arguments) => new() { ["extension"] = new JsonObject
            {
                ["objective"] = drafts == 1 ? "Pretend delivery of the final result." : "Read destination using computed route key.",
                ["arguments"] = arguments
            } };
            Assert.Equal(drafts == 0 ? "grade" : "destination", Assert.Single(view["immediateReadPorts"]!.AsArray())!.ToString());
            var grade = new JsonObject { ["kind"] = "output", ["source"] = "step_1", ["port"] = "grade" };
            var prefix = instruction.StartsWith("Place", StringComparison.Ordinal);
            var unchanged = instruction.StartsWith("Keep", StringComparison.Ordinal);
            var wrap = instruction.StartsWith("Enclose", StringComparison.Ordinal);
            var affixes = new JsonObject
            {
                ["prefix"] = wrap ? "[" : prefix ? ".go" : null,
                ["suffix"] = wrap ? "]" : prefix || unchanged ? null : ".go"
            };
            var argument = ++drafts == 1 ? JsonNode.Parse("""{"name":"series","value":{"kind":"string","text":"K"}}""")! :
                new JsonObject { ["name"] = "route", ["value"] = items };
            var answer = Wire(request, Draft(new JsonArray(argument.DeepClone())));
            var emitted = answer.Json!["choiceV1"]!["extension"]!["arguments"]!.AsArray();
            Assert.Empty(PlanningModelCalls.ValidateResponseFindings(answer.Json, schema));
            if (drafts == 2)
            {
                var pending = PlannerFixture.Clone(runtime.Checkpoints.Last(snapshot => snapshot.PendingCall?.Id == request.ClientRequestId));
                var canonical = PlanningModelCalls.CanonicalEvidenceRequest(pending.PendingCall!);
                var decision = Draft(new JsonArray(argument.DeepClone()));
                var normalized = PlanningConstruction.NormalizeDraftResponse(pending, decision, canonical);
                Assert.True(JsonNode.DeepEquals(items, argument["value"]));
                var expanded = normalized["extension"]!["tasks"]![0]!["inputs"]![0]!["value"]!;
                Assert.True(JsonNode.DeepEquals(grade, unchanged ? expanded : expanded["items"]![prefix || wrap ? 1 : 0]));
                // A captured direct reference or a longer ordered concat still
                // resolves through the ordinary TaskValue path.
                var historical = decision.DeepClone();
                historical["extension"]!["arguments"]![0]!["value"] = affixes;
                Assert.True(JsonNode.DeepEquals(normalized, PlanningConstruction.NormalizeDraftResponse(pending, historical, canonical)));
                historical["extension"]!["arguments"]![0]!["value"] = grade.DeepClone();
                var direct = PlanningConstruction.NormalizeDraftResponse(pending, historical, canonical);
                Assert.True(JsonNode.DeepEquals(grade, direct["extension"]!["tasks"]![0]!["inputs"]![0]!["value"]));
                var repeated = new JsonObject { ["kind"] = "string_operation", ["text"] = "concat",
                    ["items"] = new JsonArray(grade.DeepClone(), new JsonObject { ["kind"] = "string", ["text"] = "/" }, grade.DeepClone()) };
                historical["extension"]!["arguments"]![0]!["value"] = repeated;
                var general = PlanningConstruction.NormalizeDraftResponse(pending, historical, canonical);
                Assert.True(JsonNode.DeepEquals(repeated, general["extension"]!["tasks"]![0]!["inputs"]![0]!["value"]));
                var reopened = PlannerFixture.Clone(pending);
                reopened.PendingCall = null;
                var contract = OriginalContext(canonical)["operations"]![0]!;
                var identity = PlanningCompactConstruction.ContractIdentity(contract["id"]!.ToString(), contract["version"]!.ToString());
                PlanningConstruction.LoadEvidence(reopened, ["schema:" + identity + ":/input/properties/route"]);
                var generalRequest = PlanningConstruction.DraftRequest(reopened, false);
                Assert.Null(OriginalContext(generalRequest)["observedArgument"]);
                var generalSchema = generalRequest.StructuredOutputSchema!;
                foreach (var field in generalSchema["required"]!.AsArray())
                    historical.AsObject().TryAdd(field!.ToString(), null);
                Assert.Empty(PlanningModelCalls.ValidateResponseFindings(historical, generalSchema));
                var producer = pending.Plan!.Root.Tasks[0].Operation!;
                var changed = PlannerFixture.Clone(pending);
                foreach (var capability in changed.Discovery.Resolved.Concat(changed.Catalog!.Capabilities)
                    .Where(c => TaskOperations.Id(c) == producer))
                    capability.Description = "Read a previous grade instead.";
                Assert.Throws<PlanningConflictException>(() => PlanningConstruction.NormalizeDraftResponse(changed, decision, canonical));
                pending.Catalog!.Policy.DeniedCapabilityIds.Add(pending.Discovery.Resolved.First(c => TaskOperations.Id(c) == producer).Id);
                Assert.Throws<PlanningConflictException>(() => PlanningConstruction.NormalizeDraftResponse(pending, decision, canonical));
                emitted[0]!["value"] = repeated["items"]!.DeepClone();
                Assert.Empty(PlanningModelCalls.ValidateResponseFindings(answer.Json, schema));
                emitted[0]!["value"]![1]!["text"] = "";
                Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(answer.Json, schema));
                emitted[0]!["value"]![1]!["text"] = "/";
                emitted[0]!["value"]![0]!["source"] = "elsewhere";
                Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(answer.Json, schema));
                emitted[0]!["value"] = repeated.DeepClone();
                Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(answer.Json, schema));
                emitted[0]!["value"]!["items"]![0]!["source"] = "elsewhere";
                Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(answer.Json, schema));
                emitted[0]!["value"] = new JsonObject { ["kind"] = "string", ["text"] = "blue.go" };
                Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(answer.Json, schema));
            }
            emitted.Clear();
            Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(answer.Json, schema));
            return Wire(request, Draft(new JsonArray(argument)));
        };
        var restored = false;
        for (var turn = 0; turn < 26 && state.Status != PlanningStatus.FinalReview; turn++)
        {
            state = await Advance(state, runtime);
            if (repair && reviews == edits + 1 && edits < (retry ? 2 : 1) && state.Construction!.Candidate is not null)
            {
                state = PlannerFixture.Clone(state);
                var authority = HybridWorkflowPlanner.ScopedRepairAuthority(state, state.Construction!.Candidate!).State;
                var proposal = PlanningConstruction.RepairRequest(state, authority);
                var prepared = PlanningModelCalls.PrepareRequest(state, "replan", proposal.Prompt, proposal.StructuredOutputSchema!.AsObject());
                TestContext.Current.TestOutputHelper!.WriteLine("ESTIMATE " + ModelRequestAdmission.EstimateTokens(prepared));
                Assert.True(PlanningRepairPatch.Verify(authority, proposal));
                var literal = new RepairPatch { Edits = [new() { Slot = "s0", Action = "replace", Value =
                    JsonNode.Parse("""[{"name":"route","value":{"kind":"string","text":"724.go"}}]""") }] };
                Assert.Throws<PlanningResponseException>(() => PlanningRepairPatch.Apply(authority, literal, proposal));
                var displayed = OriginalContext(prepared);
                Assert.Equal(goal, displayed["requirements"]![0]!["original"]!.ToString());
                Assert.Contains(edits == 0 ? "The route places .go" : "The route uses the wrong", displayed["diagnostics"]![0]!["message"]!.ToString());
                if (edits == 1)
                {
                    Assert.Equal(PlanningRepairPatch.Authority(authority), displayed["repair"]!["authority"]!.ToString());
                    Assert.Contains(".wrong", displayed["repair"]!["tasks"]!.ToJsonString());
                    var prior = displayed["defectProgress"]![0]!;
                    Assert.Contains("The route places .go", prior["explanation"]!.ToString());
                    Assert.Contains(".go", prior["previousFields"]!["arguments"]!.ToJsonString());
                    Assert.Equal("/repair/tasks/1/inputs", prior["current"]!["value"]!["argumentsPresentedAt"]!.ToString());
                }
                var finding = displayed["defectProgress"]!.AsArray()[^1]!;
                Assert.Equal("/requirements/0/original", finding["obligations"]![0]!["originalPresentedAt"]!.ToString());
                Assert.Equal("/diagnostics/0/message", finding["explanationPresentedAt"]!.ToString());
                Assert.Contains("grade", displayed["repair"]!["tasks"]!.ToJsonString());
                Assert.Empty(trace);
                Assert.InRange(ModelRequestAdmission.EstimateTokens(prepared), 1, 7999);
                continue;
            }
            if (conflictingReview is not null && state.Diagnostics.Count != 0)
            {
                Assert.Equal("CONSTRUCTION_REVIEW_INCONCLUSIVE", Assert.Single(state.Diagnostics).Code);
                var restoredState = PlannerFixture.Clone(state);
                var candidate = restoredState.Construction!.Candidate!;
                Assert.False(candidate.BusinessReviewed);
                var receipt = candidate.Reviews.Last();
                Assert.Equal("ok", receipt["rawResponse"]!["decision"]!["verdict"]!.ToString());
                Assert.Equal("inconsistent_report", receipt["outcome"]!.ToString());
                receipt["outcome"] = "ok";
                candidate.BusinessReviewed = true;
                Assert.False(HybridWorkflowPlanner.ConstructionBusinessReviewValid(restoredState, candidate, true));
                Assert.Null(state.Yaml);
                Assert.Empty(trace);
                return;
            }
            Assert.Empty(state.Diagnostics);
            if (bindings == 0 && state.Construction?.Compact?.CurrentStep is not null && state.Discovery.Pages.Count > 0)
            {
                var altered = PlannerFixture.Clone(state);
                var issued = PlanningCompactConstruction.OfferContribution(altered, null, PlanningCompactConstruction.DiscoveryPurpose);
                Assert.Equal(unrelated ? 5 : mixed ? 4 : 3, OriginalContext(issued)["readInterfaces"]!.AsArray().Count);
                var first = altered.Discovery.Pages.SelectMany(p => p.Capabilities).Single(c => c.Name == "m1");
                first.Operation!.Inputs[0].Schema["type"] = "boolean";
                Assert.Throws<PlanningConflictException>(() => PlanningCompactConstruction.ResolveDiscoveryNames(altered, issued.Prompt, ["m1"]));
                first.Operation.Inputs[0].Schema["type"] = numeric ? "integer" : "string";
                Assert.Single(PlanningCompactConstruction.ResolveDiscoveryNames(altered, issued.Prompt, ["m1"]));
                var version = first.Operation.Version;
                first.Operation.Version = "stale";
                Assert.Throws<PlanningConflictException>(() => PlanningCompactConstruction.ResolveDiscoveryNames(altered, issued.Prompt, ["m1"]));
                first.Operation.Version = version;
                altered.Catalog!.Policy.DeniedCapabilityIds.Add(first.Id);
                Assert.Throws<PlanningConflictException>(() => PlanningCompactConstruction.ResolveDiscoveryNames(altered, issued.Prompt, ["m1"]));
            }
            if (restored || state.Plan?.Root.Tasks.Count != (together ? 2 : 1)) continue;
            state = PlannerFixture.Clone(state);
            restored = true;
        }
        Assert.True(restored);
        Assert.Null(conflictingReview);
        Assert.Equal(PlanningStatus.FinalReview, state.Status);
        Assert.Equal(together ? 1 : 2, drafts);
        Assert.Equal(together ? 1 : 2, bindings);
        Assert.Equal(retry ? 3 : repair || challenge ? 2 : 1, reviews);
        Assert.Equal(retry ? 2 : repair ? 1 : 0, edits);
        Assert.Empty(trace);
        PlanningArtifactApproval.Verify(state);
        state = await TestRuntime.ApproveAsync(state, engine, "req_0", "Read destination");
        var document = new WorkflowCompiler().Compile(WorkflowParser.Parse(state.Yaml!));
        var run = await engine.ExecuteAsync(document.Workflows[document.Entrypoint!], new JsonObject(), PlannerFixture.Ct);
        Assert.True(run.Success, run.Error?.Message);
        Assert.Equal(["m1/" + series, "m2/" + expected], trace);
        Assert.Equal("delta", run.Outputs!["result"]!.ToString());
        Assert.Equal(0, guard.Calls);
        TestContext.Current.TestOutputHelper!.WriteLine($"COMPOSE together={together} mixed={mixed} numeric={numeric} corrections={state.ReplanAttempts} calls={runtime.Calls.Count} max={maximum} input={input} ms={started.ElapsedMilliseconds}");
    }

    [Fact]
    public void ReadTextComparisonsRequireExactOrderedStringLinksAndPreserveOlderReports()
    {
        var source = new PlanTask { Id = "producer", Kind = "operation" };
        var consumer = new PlanTask { Id = "reader", Kind = "operation" };
        var plan = new TaskPlan { Root = new() { Tasks = [source, consumer] } };
        var actions = JsonNode.Parse("""
            [{"id":"producer","effect":"read","ports":[{"name":"tag","direction":"output","type":"string"}]},
             {"id":"reader","effect":"read","ports":[{"name":"key","direction":"input","type":"string"},
                {"name":"raw","direction":"input","type":"string"},{"name":"note","direction":"input","type":"string"}]}]
            """)!.AsArray();
        var tag = new TaskValue { Kind = "output", Source = source.Id, Port = "tag" };
        static TaskValue Text(string text) => new() { Kind = "string", Text = text };
        static TaskValue Concat(params TaskValue[] items) => new() { Kind = "string_operation", Text = "concat", Items = [.. items] };
        consumer.Inputs = [new("key", Concat(Text(" ß"), Text("/"), tag, Text("é"), Text(" "))),
            new("raw", tag), new("note", Concat(tag, Text("-"), tag))];
        JsonObject Context(JsonArray? visible) => new()
        {
            ["readFlow"] = PlanningBusinessProjection.ReadFlow(plan, true, reviewActions: visible)
        };
        var old = Context(null);
        var report = BusinessReviewProtocolTests.Report("ok");
        Assert.True(HybridWorkflowPlanner.TextExpectationsMatch(old, report));
        Assert.Null(HybridWorkflowPlanner.ConstructionReviewSchema(old)["properties"]!["decision"]!["anyOf"]![0]!["properties"]!["expected"]);
        var context = Context(actions);
        var links = context["readFlow"]!["argumentLinks"]!.AsArray();
        Assert.Equal(4, links.Count);
        Assert.Equal(1, links[0]!["check"]!.GetValue<int>());
        Assert.Equal(2, links[1]!["check"]!.GetValue<int>());
        Assert.Null(links[2]!["check"]);
        Assert.Null(links[3]!["check"]);
        Assert.False(HybridWorkflowPlanner.TextExpectationsMatch(context, report));
        var expected = new JsonArray(new JsonObject { ["prefix"] = " ß/", ["suffix"] = "é " },
            new JsonObject { ["prefix"] = "", ["suffix"] = "" });
        report["decision"]!["expected"] = expected;
        Assert.True(HybridWorkflowPlanner.TextExpectationsMatch(context, report));
        Assert.False(HybridWorkflowPlanner.TextExpectationsMatch(old, report));
        foreach (var invalid in new JsonArray[]
        {
            [], new(expected[1]!.DeepClone(), expected[0]!.DeepClone()),
            new(expected[0]!.DeepClone(), null), new(expected[0]!.DeepClone(), expected[1]!.DeepClone(), expected[1]!.DeepClone())
        })
            Assert.False(HybridWorkflowPlanner.TextExpectationsMatch(context,
                new JsonObject { ["decision"] = new JsonObject { ["expected"] = invalid } }));
        expected[0]!["suffix"] = "e\u0301 ";
        Assert.False(HybridWorkflowPlanner.TextExpectationsMatch(context, report));
        actions[0]!["ports"]![0]!["type"] = "integer";
        Assert.True(JsonNode.DeepEquals(old, Context(actions)));
        actions[0]!["ports"]![0]!["type"] = "string";
        actions[1]!["effect"] = "write";
        Assert.True(JsonNode.DeepEquals(old, Context(actions)));
    }

    // Change one fact at a time in a clone of the actual review. These are
    // sensitivity checks on the evidence, not simulated model verdicts.
    private static void CompareReviewEvidence(PlanningSession state)
    {
        JsonObject Evidence(PlanningSession snapshot)
        {
            var review = PlanningBusinessProjection.Build(snapshot, true);
            return new() { ["actions"] = review["actions"]!.DeepClone(),
                ["returns"] = review["publicOutputs"]!.DeepClone(),
                ["links"] = PlanningBusinessProjection.ReadFlow(snapshot.Construction!.Candidate!.Plan, true) };
        }
        var original = Evidence(state);
        JsonObject Change(Action<TaskScope> edit)
        {
            var changed = PlannerFixture.Clone(state);
            var candidate = changed.Construction!.Candidate!;
            edit(candidate.Plan.Root);
            candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
            return Evidence(changed);
        }
        Assert.True(JsonNode.DeepEquals(original, Change(scope => scope.Tasks[0].Objective = "Claim the final result")));
        var argument = Change(scope => scope.Tasks[0].Inputs[0].Value.Text = "L");
        Assert.False(JsonNode.DeepEquals(original["actions"]![0]!["arguments"], argument["actions"]![0]!["arguments"]));
        var order = Change(scope => scope.Tasks[1].Inputs[0].Value.Items.Reverse());
        Assert.Equal(2, order["links"]!["argumentLinks"]![0]!["operand"]!.GetValue<int>());
        var missing = Change(scope => scope.Tasks[1].Inputs[0] = new("route", new() { Kind = "string", Text = "guessed" }));
        Assert.Empty(missing["links"]!["argumentLinks"]!.AsArray());
        var guarded = Change(scope => scope.Tasks[1].Requires = new() { Kind = "boolean", Boolean = false });
        Assert.NotNull(guarded["actions"]![1]!["requires"]);
        var early = Change(scope => scope.Outputs[0] = new("result", new() { Kind = "output", Source = scope.Tasks[0].Id, Port = "grade" }));
        Assert.Equal("grade", early["links"]!["returnLinks"]![0]!["port"]!.ToString());
        var repeated = Change(scope => scope.Tasks.Add(new() { Id = "extra", Operation = scope.Tasks[0].Operation,
            Inputs = scope.Tasks[0].Inputs }));
        Assert.Equal(3, repeated["links"]!["invocations"]!.GetValue<int>());
        Assert.True(JsonNode.DeepEquals(original, Evidence(state)));
    }

    // Nothing here receives a session, expected result, catalog or plan. The
    // two ledgers contain only previous issued declarations and review data.
    private sealed class ReaderAdapter
    {
        private readonly Random ids = new(803);
        private readonly Dictionary<string, int> issued = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> seen = new(StringComparer.Ordinal);
        private string? previous;
        private string previousPort = "next";
        private string? original;
        internal int Reviewed { get; private set; }

        internal LLMResponse Respond(LLMRequest request, string purpose)
        {
            Assert.InRange(ModelRequestAdmission.EstimateTokens(request), 1, 8000);
            var page = OriginalContext(request);
            if (purpose is PlanningCompactConstruction.IntentPurpose or PlanningCompactConstruction.SelectPurpose or
                PlanningCompactConstruction.ImplementationPurpose or PlanningCompactConstruction.DiscoveryPurpose)
                return Start(request, purpose, page);
            var match = System.Text.RegularExpressions.Regex.Match(original ?? request.Prompt, @"Use (\d+) readers (\d+) times each");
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
                return UnchangedReadReport(request, page);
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
                // Resolve names from this offer alone, without access to the seed or catalog.
                var contract = offer.ToJsonString();
                var input = System.Text.RegularExpressions.Regex.Match(contract, @"target|arg_[0-9a-f]{8}").Value;
                var output = System.Text.RegularExpressions.Regex.Match(contract, @"res_[0-9a-f]{8}|\bnext\b").Value;
                Assert.NotEmpty(input);
                Assert.NotEmpty(output);
                if (issued.GetValueOrDefault(op) < times && tasks.Count < page["maxTasksPerDraft"]!.GetValue<int>())
                {
                    var id = $"s{ids.Next():x8}";
                    tasks.Add(new() { Id = id, Kind = "operation", Operation = op, Objective = "Read the successor.",
                        Inputs = [new(input, previous is null ? new() { Kind = "string", Text = "start" }
                            : new() { Kind = "output", Source = previous, Port = previousPort })] });
                    previousPort = output;
                    issued[op] = issued.GetValueOrDefault(op) + 1;
                    previous = id;
                }
            }
            Assert.True(tasks.Count > 0, $"No remaining reader in issued menu after {issued.Count} distinct readers.");
            var complete = issued.Values.Sum() == readers * times;
            var requirement = Assert.Single(page["requirements"]!.AsArray())!["id"]!.ToString();
            var extension = new PlanningConstructionExtension
            {
                Scope = "/root", Tasks = tasks, RequirementIds = [requirement], Complete = complete, CompleteBlock = complete,
                CloseScopes = complete ? ["/root"] : [], Outputs = complete ? [new("result", new() { Kind = "output", Source = previous, Port = previousPort })] : []
            };
            if (page["contributionScope"] is null)
                return Wire(request, new() { ["baseHash"] = page["baseHash"]!.DeepClone(),
                    ["extension"] = PlanningConstruction.Node(extension, PlanningJsonContext.Default.PlanningConstructionExtension) });
            var step = new JsonObject
            {
                ["kind"] = "contribute",
                ["extension"] = PlanningConstruction.Node(extension, PlanningJsonContext.Default.PlanningConstructionExtension)
            };
            if (request.StructuredOutputSchema!["properties"]!["binding"] is not null)
                return Wire(request, new JsonObject { ["binding"] = step });
            step["closeRequirementIds"] = complete ? new JsonArray(requirement) : new JsonArray();
            return Wire(request, new JsonObject { ["baseHash"] = page["baseHash"]!.DeepClone(), ["step"] = step });
        }

        private LLMResponse Start(LLMRequest request, string purpose, JsonObject page)
        {
            if (purpose == PlanningCompactConstruction.IntentPurpose)
            {
                original = page["sources"]![0]!["text"]!.ToString();
                return Wire(request, new() { ["clauses"] = new JsonArray(new JsonObject
                {
                    ["text"] = original, ["kind"] = "requirement", ["inputs"] = new JsonArray(),
                    ["outputs"] = new JsonArray(new JsonObject { ["name"] = "result", ["type"] = new JsonObject
                        { ["kind"] = "string", ["nullable"] = false }, ["required"] = true })
                }) });
            }
            if (purpose == PlanningCompactConstruction.SelectPurpose)
                return Wire(request, new() { ["action"] = new JsonObject { ["kind"] = "block", ["block"] = new JsonObject
                {
                    ["objective"] = original, ["requirementIds"] = new JsonArray(page["requirements"]![0]!["id"]!.DeepClone()),
                    ["informationNeeds"] = new JsonArray(), ["expectedResults"] = new JsonArray("Final successor string"),
                    ["dependencies"] = new JsonArray(), ["successCriteria"] = new JsonArray("Exact reader sequence and final result.")
                } } });
            if (purpose == PlanningCompactConstruction.ImplementationPurpose)
                return Wire(request, new() { ["baseHash"] = request.StructuredOutputSchema!["properties"]!["baseHash"]!["enum"]![0]!.DeepClone(), ["step"] = new JsonObject
                {
                    ["scope"] = "/root", ["kind"] = null, ["operationIds"] = new JsonArray(), ["inputs"] = new JsonArray(),
                    ["dependencyTaskIds"] = new JsonArray(), ["closeRequirementIds"] = new JsonArray(page["requirements"]![0]!["id"]!.DeepClone()),
                    ["outputNames"] = new JsonArray("result")
                } });
            if (page["descriptors"]?["items"] is JsonArray { Count: 1 } listed && listed[0]!["effect"]?.ToString() == "read")
                return Wire(request, new() { ["binding"] = new JsonObject { ["kind"] = "operation",
                    ["operationIds"] = new JsonArray(listed[0]!["id"]!.DeepClone()) } });
            var offer = (page["contractInspection"] as JsonArray)?.FirstOrDefault() ??
                page["providerRequests"]!["items"]!.AsArray().First(item => item!["canRequestPage"]!.GetValue<bool>())!;
            return Wire(request, new() { ["discoveryRequests"] = new JsonArray(new JsonObject
            {
                ["sourceId"] = offer["sourceId"]!.DeepClone(), ["cursor"] = offer["cursor"]?.DeepClone(),
                ["operationIds"] = offer["operationIds"]?.DeepClone(), ["focusId"] = offer["focusId"]?.DeepClone(),
                ["justification"] = "Find readers with a next result."
            }) });
        }
    }

    // Measure each unit in isolation, including empty branch interfaces,
    // group signatures and cleanup. This does not claim executable approval.
    [Theory]
    [InlineData(2)]
    [InlineData(100)]
    public void NestedProjection(int units)
    {
        var (state, _) = Ready(true, "Perform each conditional group call inside its loop. Always record cleanup.", true);
        var plan = new TaskPlan();
        for (var i = 0; i < units; i++)
        {
            plan.Groups.Add(new() { Id = $"group{i}", Body = new() { Tasks = [Flag($"value{i}")] } });
            plan.Root.Tasks.Add(new()
            {
                Id = $"loop{i}", Kind = "foreach", Items = new() { Kind = "array", Items = [new() { Kind = "boolean", Boolean = true }] },
                Body = new() { Tasks = [new()
                {
                    Id = $"check{i}", Kind = "conditional", Condition = new() { Kind = "item" },
                    Body = new() { Tasks = [new() { Id = $"call{i}", Kind = "call", Group = $"group{i}" }] },
                    Otherwise = new()
                }], Always = [Flag($"cleanup{i}")] }
            });
        }
        var ids = TaskPlanRevisions.Tasks(plan).Select(t => t.Id).ToList();
        state.Construction!.Candidate = new() { Plan = plan, Hash = PlanningConstruction.Hash(plan),
            BaseHash = PlanningConstruction.Hash(state.Plan!), TaskIds = ids,
            Extension = new() { Scope = "/root", Complete = true, RequirementIds = ["req_0"] } };
        var seen = new HashSet<string>();
        long maximum = 0;
        for (var offset = 0; offset < ids.Count; offset += 5)
        {
            var context = PlanningBusinessProjection.Build(state, true, offset, 5, offset == 0 ? null : new string('b', 64));
            var groups = context["groups"]!.AsArray().Select(g => g!["id"]!.ToString()).ToHashSet();
            var scopes = context["scopes"]!.AsArray().Select(s => s!["id"]!.ToString()).ToHashSet();
            foreach (var action in context["actions"]!.AsArray())
            {
                var id = action!["id"]!.ToString();
                seen.Add(id);
                Assert.Contains(action["scope"]!.ToString(), scopes);
                if (action["group"] is { } group) Assert.Contains(group.ToString(), groups);
                if (id.StartsWith("check", StringComparison.Ordinal)) Assert.Contains($"/tasks/{id}/otherwise", scopes);
            }
            maximum = Math.Max(maximum, EstimateReview(state, context));
        }
        Assert.True(seen.SetEquals(ids));
        TestContext.Current.TestOutputHelper!.WriteLine($"NESTED {ids.Count} {units} {maximum}");
        Assert.InRange(maximum, 1, 8000);

        static PlanTask Flag(string id) => new() { Id = id, Kind = "value",
            Outputs = [new("flag", new() { Kind = "boolean", Boolean = true })] };
    }

    private static long EstimateReview(PlanningSession state, JsonObject context)
    {
        var review = HybridWorkflowPlanner.ReviewRequest(state, true, context).Request;
        return ModelRequestAdmission.EstimateTokens(PlanningModelCalls.PrepareRequest(state,
            PlanningConstruction.GlobalPurpose, review.Prompt, review.StructuredOutputSchema!.AsObject()));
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
    [InlineData(500, 1, 1, 1, 50)]
    public async Task CompositionProjection(int tasks, int distinct, int originals = 1, int outputs = 1, int constraints = 0)
    {
        var (state, runtime) = Ready(true, "Follow the declared route and return the final records.", true);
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
        if (outputs > 1 || originals > 1)
        {
            // Separate startup probe, before a plan or responsibility exists.
            var selection = PlannerFixture.Clone(state);
            var cursor = selection.Construction!.Compact!;
            cursor.CurrentStep = null;
            cursor.CurrentBlockId = null;
            cursor.Blocks!.Clear();
            var returns = plan.Root.Outputs.Select(o => new TaskInput
                { Name = o.Name, Type = new() { Kind = "string" }, Required = true }).ToList();
            selection.Requirements!.Outputs = returns;
            cursor.Sources.First(source => source.Kind == "requirement").Outputs = returns;
            Assert.Empty(selection.Plan!.Root.Tasks);
            var menu = PlanningCompactConstruction.SelectionRequest(selection);
            const string purpose = PlanningCompactConstruction.SelectPurpose;
            var wireMenu = PlanningModelCalls.PrepareRequest(selection, purpose, menu.Prompt, menu.StructuredOutputSchema!.AsObject());
            var size = PlanningRequestMeasurements.Measure(wireMenu, purpose, PlanningConstructionInputPolicy.EffectiveLimit(selection.Request, purpose));
            TestContext.Current.TestOutputHelper!.WriteLine($"WIDESELECTION {originals} {outputs} {size.EstimatedInputTokens} {size.InputLimit} " +
                string.Join(" ", size.Components.Select(c => $"{c.Component}={c.SerializedBytes}")));
            Assert.InRange(size.EstimatedInputTokens, 1, size.InputLimit);
            if (originals > 1)
            {
                var displayed = PlanningRepairPatch.RequestContext(menu);
                var directory = displayed["overallProgress"]!["requirementsDirectory"]!.AsArray();
                var offered = OriginalContext(wireMenu)["overallProgress"]!["requirementsDirectory"]!.AsArray();
                var texts = new HashSet<string>(StringComparer.Ordinal);
                long maximum = 0;
                Collect(wireMenu.Prompt);
                for (var index = 0; index < directory.Count; index++)
                {
                    var page = directory[index]!.ToString();
                    Assert.Contains(page, menu.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
                    Assert.Contains(offered[index]!.ToString(), wireMenu.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
                    var pageState = PlannerFixture.Clone(selection);
                    PlanningConstruction.LoadEvidence(pageState, [page]);
                    var restored = PlannerFixture.Clone(pageState);
                    var next = PlanningCompactConstruction.SelectionRequest(restored);
                    var issued = PlanningModelCalls.PrepareRequest(restored, purpose, next.Prompt, next.StructuredOutputSchema!.AsObject());
                    Assert.Equal(originals, OriginalContext(issued)["remainingObligations"]!.AsArray().Count);
                    Collect(issued.Prompt);
                    maximum = Math.Max(maximum, ModelRequestAdmission.EstimateTokens(issued));
                }
                TestContext.Current.TestOutputHelper!.WriteLine($"WIDEFOLLOWUP {maximum}");
                Assert.Equal(originals, texts.Count);
                Assert.InRange(maximum, 1, size.InputLimit);

                void Collect(string prompt)
                {
                    foreach (var original in selection.Requirements!.Outcomes)
                        if (prompt.Contains(original.Description, StringComparison.Ordinal)) texts.Add(original.Id);
                }
            }
        }
        var rules = Enumerable.Range(1, constraints).Select(i => $"Never expose internal field {i} to the caller.").ToArray();
        foreach (var rule in rules)
        {
            var source = $"request:0:clause:{construction.Compact!.Sources.Count}";
            construction.Compact.Sources.Add(new() { Id = source, Version = PlanningGraphCompiler.Fingerprint(rule),
                Text = rule, Kind = "global", Inputs = [], Outputs = [], Indexed = true });
            construction.Compact.GlobalSourceIds.Add(source);
        }
        construction.Candidate = new() { Plan = plan, Hash = PlanningConstruction.Hash(plan), BaseHash = PlanningConstruction.Hash(state.Plan!),
            TaskIds = plan.Root.Tasks.Select(t => t.Id).ToList(),
            Extension = new() { Scope = "/root", Complete = true, RequirementIds = construction.Requirements.Select(r => r.Id).ToList() } };
        var context = PlanningBusinessProjection.Build(state, true, tasks - 1, 1, new string('a', 64));
        var review = HybridWorkflowPlanner.ReviewRequest(state, true, context).Request;
        var wire = PlanningModelCalls.PrepareRequest(state, PlanningConstruction.GlobalPurpose, review.Prompt, review.StructuredOutputSchema!.AsObject());
        var estimate = ModelRequestAdmission.EstimateTokens(wire);
        if (constraints == 0) TestContext.Current.TestOutputHelper!.WriteLine($"PROBE {tasks} {distinct} {originals} {outputs} {estimate} " +
            $"composition={context["verification"]!["composition"]!.ToJsonString().Length} requirements={context["requirements"]!.AsArray().Count} " +
            $"actions={context["actions"]!.AsArray().Count} schema={wire.StructuredOutputSchema!.ToJsonString().Length}");
        Assert.Equal(distinct, plan.Root.Tasks.Select(t => t.Operation).Distinct().Count());
        Assert.InRange(estimate, 1, 8000);
        if (outputs > 1 || originals > 1 || constraints > 0)
        {
            long maximum = 0;
            for (var offset = 0; offset < tasks; offset += 5)
            {
                var span = PlanningBusinessProjection.Build(state, true, offset, 5, offset == 0 ? null : new string('a', 64));
                if (constraints > 0) Assert.Equal(rules, span["globalConstraints"]!.AsArray().Select(r => r!["text"]!.ToString()));
                Assert.Equal(state.Requirements!.Outcomes.Select(r => r.Description), span["requirements"]!.AsArray().Select(r => r!["original"]!.ToString()));
                Assert.Equal(plan.Root.Outputs.Select(o => o.Value.Source), span["publicOutputs"]!.AsArray().Select(o => o!["value"]!["source"]!.ToString()));
                foreach (var task in plan.Root.Tasks.Skip(offset).Take(5))
                    Assert.Contains(span["actions"]!.AsArray(), a => a!["id"]!.ToString() == task.Id);
                maximum = Math.Max(maximum, EstimateReview(state, span));
            }
            TestContext.Current.TestOutputHelper!.WriteLine($"ALLSPANS {tasks} {originals} {outputs} {constraints} {maximum}");
            Assert.InRange(maximum, 1, 8000);
        }
        if (tasks == 500 && outputs == 1 && originals == 1 && constraints == 0)
        {
            // Exercise the current compact request separately from the legacy
            // projection. Oversized pages must split without losing the checks.
            state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
            var first = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, true);
            var end = first.Context["verification"]!["end"]!.GetValue<int>();
            var count = (first.Context["readFlow"]?["argumentLinks"] as JsonArray ?? [])
                .Count(link => link!["check"] is not null);
            var peak = EstimateReview(state, first.Context);
            TestContext.Current.TestOutputHelper!.WriteLine($"READPAGE {tasks} {distinct} {end} {count} {peak}");
            Assert.InRange(end, 2, PlanningBusinessProjection.MaximumReviewPageSize);
            if (distinct is 1 or 500) await CheckReadSpans(state, runtime, first.Context, plan, distinct);
            Assert.Equal(end - 1, count);
            Assert.InRange(peak, 1, 7999);
            var spanWire = PlanningModelCalls.PrepareRequest(state, PlanningConstruction.GlobalPurpose,
                first.Request.Prompt, first.Request.StructuredOutputSchema!.AsObject());
            var ordered = OriginalContext(spanWire)["readFlow"]!["argumentLinks"]!.AsArray();
            Assert.Equal(count, ordered.Count);
            foreach (var (index, row) in ordered.Index())
            {
                var cells = Assert.IsType<JsonArray>(row);
                Assert.Equal(5, cells.Count);
                Assert.Equal(index + 1, cells[0]!.GetValue<int>());
                Assert.Equal("next", cells[2]!.ToString());
                if (index > 0) Assert.Equal(ordered[index - 1]![3]!.ToString(), cells[1]!.ToString());
            }
            var schema = first.Request.StructuredOutputSchema!["properties"]!["decision"]!["anyOf"]!.AsArray();
            Assert.Equal(count, schema[0]!["properties"]!["expected"]!["minItems"]!.GetValue<int>());
            Assert.All(schema.Skip(1), branch => Assert.Null(branch!["properties"]!["expected"]));
        }
        TaskValue Link(int index) => new() { Kind = "output", Source = plan.Root.Tasks[index].Id, Port = "next" };
    }

    private static LLMResponse UnchangedReadReport(LLMRequest request, JsonObject page)
    {
        var report = BusinessReviewProtocolTests.Report("ok");
        report["decision"]!["reason"] = "Each read receives the previous result unchanged.";
        var checks = (page["readFlow"]?["argumentLinks"] as JsonArray ?? []).Count(l => l is JsonArray || l?["check"] is not null);
        if (checks > 0)
            report["decision"]!["expected"] = new JsonArray(Enumerable.Range(0, checks)
                .Select(_ => (JsonNode)new JsonObject { ["prefix"] = "", ["suffix"] = "" }).ToArray());
        return Wire(request, report);
    }

    // Consume every intermediate receipt through the planner. Stop before
    // accepting the final composition of this preassembled projection.
    private static async Task CheckReadSpans(PlanningSession state, TestRuntime runtime, JsonObject page, TaskPlan plan, int distinct)
    {
        var edges = new HashSet<(string, string)>();
        var sizes = new List<long>();
        runtime.SnapshotCheckpoints = false;
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningConstruction.GlobalPurpose, purpose);
            var issued = OriginalContext(request);
            var links = issued["readFlow"]!["argumentLinks"]!.AsArray();
            Assert.NotEmpty(links.OfType<JsonArray>());
            Assert.DoesNotContain(links.OfType<JsonObject>(), l => l["check"] is not null);
            return UnchangedReadReport(request, issued);
        };
        var tasks = plan.Root.Tasks;
        for (var offset = 0; offset < tasks.Count;)
        {
            var span = page["verification"]!;
            Assert.Equal(offset, span["offset"]!.GetValue<int>());
            var end = span["end"]!.GetValue<int>();
            Assert.InRange(end, offset + 1, tasks.Count);
            sizes.Add(EstimateReview(state, page));
            Assert.InRange(sizes[^1], 1, 7999);
            if (page["readFlow"]?["argumentLinks"] is JsonArray links)
                foreach (var link in links.OfType<JsonObject>().Where(l => l["check"] is not null))
                    edges.Add((link["source"]!.ToString(), link["consumer"]!.ToString()));
            if (end == tasks.Count)
            {
                Assert.NotNull(span["composition"]);
                break;
            }
            state = await Advance(state, runtime);
            Assert.Empty(state.Diagnostics);
            offset = end;
            page = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, true).Context;
        }
        TestContext.Current.TestOutputHelper!.WriteLine($"READSPANS {distinct} {edges.Count} {string.Join(',', sizes)}");
        Assert.True(edges.SetEquals(tasks.Zip(tasks.Skip(1), (left, right) => (left.Id, right.Id))));
    }
}
