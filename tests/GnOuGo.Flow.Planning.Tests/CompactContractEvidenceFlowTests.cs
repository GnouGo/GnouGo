using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Planning.Examples;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class CompactContractEvidenceFlowTests
{
    [Theory]
    [InlineData("conditional", true)]
    [InlineData("sequence", true)]
    [InlineData("conditional", false)]
    public async Task CompoundDraftBindsSmallSelectedContractsAndCanRetrieveLargerOnes(string kind, bool small)
    {
        var (state, _) = await Ready();
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        state.Construction!.Compact!.CurrentStep!.Kind = kind;
        var capability = state.Discovery.Resolved[0];
        capability.InputSchema = JsonNode.Parse("""
            {"type":"object","properties":{"payload":{"type":"object"},"bounds":{"type":"object",
            "properties":{"limit":{"type":"integer","minimum":1}}}},"required":["bounds"]}
            """)!.AsObject();
        if (!small) capability.InputSchema["properties"]!["payload"]!["description"] = new string('x', 4096);
        var request = PlanningConstruction.DraftRequest(state, repair: false);
        var view = Assert.Single(Context(request)["operations"]!.AsArray())!;
        var modelSchema = request.StructuredOutputSchema!.ToJsonString();
        if (small)
        {
            Assert.Empty(view["omittedOptionalInputs"]!.AsArray());
            Assert.True(JsonNode.DeepEquals(capability.InputSchema, view["inputSchema"]));
            Assert.Contains("\"payload\"", modelSchema, StringComparison.Ordinal);
            Assert.Contains("\"limit\"", modelSchema, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("omittedOptionalInputs", PlanningCompactConstruction.DraftSemantics(state, state.Construction.Compact.CurrentStep), StringComparison.Ordinal);
            foreach (var row in view["omittedOptionalInputs"]!.AsArray())
                Assert.Contains(row!["evidence"]!.ToString(), modelSchema, StringComparison.Ordinal);
            Assert.Equal(2, view["omittedOptionalInputCount"]!.GetValue<int>());
        }
    }

    [Theory]
    [InlineData(true, "/runner")]
    [InlineData(false, "/target")]
    public async Task DraftExplainsRequiredInputsSuppliedByTheCatalog(bool runner, string ownedPath)
    {
        var (state, _) = await Ready();
        var capability = state.Discovery.Resolved[0];
        var key = runner ? "runner" : "target";
        capability.InputSchema["properties"]![key] = new JsonObject { ["type"] = "string" };
        capability.InputSchema["required"] = new JsonArray(key);
        if (runner)
        {
            capability.StepType = "agent.run";
            capability.Kind = "agent";
            capability.Server = null;
            capability.Method = "scoped-observer";
            capability.FixedInput[key] = capability.Method;
            state.Catalog!.AllowedStepTypes = ["agent.run"];
        }
        else
        {
            capability.RequestBindings = [new(ownedPath, JsonValue.Create("HOST-OWNED-VALUE"))];
        }

        var request = PlanningConstruction.DraftRequest(state, repair: false);
        var view = Assert.Single(Context(request)["operations"]!.AsArray())!;
        Assert.Contains(key, view["inputSchema"]!["required"]!.AsArray().Select(entry => entry!.ToString()));
        Assert.DoesNotContain(view["editableInputs"]!.AsArray(), entry => entry!["name"]!.ToString() == key);
        Assert.Equal(ownedPath, Assert.Single(Assert.IsType<JsonArray>(view["catalogSuppliedInputPaths"]))!.ToString());
        Assert.DoesNotContain("HOST-OWNED-VALUE", request.Prompt, StringComparison.Ordinal);
        var original = PlanningCompactConstruction.LoadContractEvidence(state, "schema:read@v1:/input/properties/" + key, false)!;
        Assert.Equal(ownedPath, Assert.Single(original["catalogSuppliedInputPaths"]!.AsArray())!.ToString());
        Assert.DoesNotContain("HOST-OWNED-VALUE", original.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DraftAndDiscoveryCanSeeWhetherTheCallerRequestedAnAdditionalResult(bool returnsReceipt)
    {
        var (state, _) = await Ready();
        state.Requirements!.Outputs = returnsReceipt ? [new TaskInput { Name = "receipt" }] : [];
        foreach (var context in new[] { PlanningCompactConstruction.Context(state), PlanningCompactConstruction.DiscoveryContext(state) })
        {
            var directory = Assert.IsType<JsonObject>(context["publicOutputs"]);
            Assert.Equal(returnsReceipt ? 1 : 0, (int?)directory["total"]);
            var items = directory["items"]!.AsArray();
            if (returnsReceipt)
                Assert.Equal("receipt", Assert.Single(items)!["name"]!.ToString());
            else
                Assert.Empty(items);
        }
        state.Requirements.Outputs = null;
        Assert.Null(PlanningCompactConstruction.Context(state)["publicOutputs"]);
        Assert.Null(PlanningCompactConstruction.DiscoveryContext(state)["publicOutputs"]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task DraftAdmissionPagesOnlyOptionalPortsAndPreservesSelectedOriginalClosures(bool correction, bool producerImport)
    {
        var (state, _) = await Ready();

        var capability = state.Discovery.Resolved[0];
        for (var index = 12; index < 40; index++)
            capability.OutputSchema["properties"]!["result" + index] = new JsonObject { ["type"] = "string" };
        capability.OutputSchema["properties"]!["result9"] = new JsonObject
        {
            ["type"] = new JsonArray("array", "null"), ["description"] = "Only records returned by this exact authorized read, or null when unavailable.",
            ["items"] = new JsonObject { ["$ref"] = "#/$defs/record" }
        };
        capability.OutputSchema["$defs"] = new JsonObject { ["record"] = new JsonObject
            { ["type"] = "object", ["properties"] = new JsonObject { ["identity"] = new JsonObject { ["type"] = "string", ["pattern"] = "^EXACT$" } },
                ["required"] = new JsonArray("identity"), ["additionalProperties"] = false } };
        capability.OutputSchema["required"] = new JsonArray("result0", "result9");
        foreach (var port in new[] { "result0", "result9" })
            state.Construction!.Compact!.CurrentStep!.SchemaPointers.Add("schema:read@v1:/output/properties/" + port);
        if (producerImport)
        {
            state.Catalog!.Capabilities.Add(capability);
            state.Catalog.AllowedStepTypes.Add("set");
            state.Plan = new() { Root = new() { Tasks = [new() { Id = "producer", Kind = "operation", Operation = "read",
                Objective = "Read the exact authorized original.", Inputs = [new("target", new() { Kind = "string", Text = "EXACT" })] }] } };
            var step = state.Construction!.Compact!.CurrentStep!;
            step.Kind = "value"; step.OperationIds.Clear(); step.BaseHash = PlanningConstruction.Hash(state.Plan);
            step.Inputs = [new() { Kind = "output", Source = "producer", Port = "result0" }, new() { Kind = "output", Source = "producer", Port = "result9" }];
        }
        var originals = state.Construction!.Compact!.CurrentStep!.SchemaPointers.ToDictionary(address => address,
            address => PlanningCompactConstruction.LoadContractEvidence(state, address, recordSchemaSelection: false)!.ToJsonString());
        var purpose = correction ? "replan" : PlanningConstruction.DraftPurpose;
        SetLimit(32000);
        var full = UnfittedDraft(state, correction);
        var fullPrepared = Prepare(full);
        var maximum = checked((int)PlanningRequestMeasurements.Measure(fullPrepared, purpose, 32000).EstimatedInputTokens - 1);
        Assert.Equal(40, Contract(Context(full))["outputs"]!.AsArray().Count);
        SetLimit(maximum);
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var paged = PlanningConstruction.DraftRequest(state, correction);
        var context = Context(paged);
        var operation = Contract(context);
        PlannerFixture.ObserveInputBudget(PlanningRequestMeasurements.Measure(Prepare(paged), purpose, maximum));
        Assert.InRange(operation["outputs"]!.AsArray().Count, 2, 9);
        Assert.Equal(40, operation["outputCount"]!.GetValue<int>());
        Assert.Contains(operation["outputs"]!.AsArray(), row => row!["name"]!.ToString() == "result9");
        Assert.Equal(capability.Description, operation["description"]!.ToString());
        if (producerImport) Assert.Equal("EXACT", context["interfaces"]![0]!["producers"]![0]!["task"]!["inputs"]![0]!["value"]!["text"]!.ToString());
        var firstOmitted = Contract(Context(full))["outputs"]!.AsArray().Select((row, index) => (row, index))
            .First(item => !operation["outputs"]!.AsArray().Any(row => row!["name"]!.ToString() == item.row!["name"]!.ToString())).index;
        Assert.Equal("port-page:read@v1:/output:" + firstOmitted, operation["nextPorts"]!.ToString());
        var addresses = PlanningCompactConstruction.NavigationEvidence([operation]);
        Assert.Contains(operation["nextPorts"]!.ToString(), addresses);
        Assert.Contains(operation["nextPorts"]!.ToString(), paged.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        var directory = PlanningCompactConstruction.LoadContractEvidence(state, operation["nextPorts"]!.ToString())!;
        Assert.Equal(firstOmitted, directory["offset"]!.GetValue<int>());
        foreach (var view in operation["selectedOutputs"]!.AsArray().OfType<JsonObject>())
        {
            var expanded = view.DeepClone().AsObject();
            foreach (var key in new[] { "id", "version", "hash" }) expanded[key] = operation[key]!.DeepClone();
            if (operation["selectedSchemaView"] is { } description) expanded["view"] = description.DeepClone();
            foreach (var pair in operation["selectedOutputsSharedSchemaMetadata"]!.AsObject()) expanded[pair.Key] = pair.Value!.DeepClone();
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(originals["schema:read@v1:" + view["pointer"]]), expanded));
        }
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        Assert.Equal(paged.Prompt, PlanningConstruction.DraftRequest(PlannerFixture.Clone(state), correction).Prompt);
        SetLimit(512);
        var rejected = PlanningConstruction.DraftRequest(state, correction);
        Assert.True(PlanningRequestMeasurements.Measure(Prepare(rejected), purpose, 512).EstimatedInputTokens > 512);
        Assert.Equal(operation["selectedOutputs"]!.ToJsonString(), Contract(Context(rejected))["selectedOutputs"]!.ToJsonString());

        JsonObject Contract(JsonObject view) => (producerImport ? view["interfaces"]![0]!["producers"]![0]!["contract"] : view["operations"]![0])!.AsObject();
        LLMRequest Prepare(LLMRequest request) => PlanningModelCalls.PrepareRequest(state, purpose,
            request.Prompt, request.StructuredOutputSchema!.AsObject(), state.Construction!.Limits.DraftOutputTokens);
        void SetLimit(int limit)
        {
            state.Request.Generation.MaxInputTokensPerRequest = limit;
            state.Request.Options["construction_limits"]!["phasePolicy"]!["draft"]!["maxInputTokens"] = limit;
            state.Request.Options["construction_limits"]!["phasePolicy"]!["draft"]!["targetInputTokens"] = Math.Min(1000, limit);
        }
    }


    [Fact]
    public async Task DraftSharesOnlyIdenticalSelectedContractMetadataAndKeepsConsumedClosures()
    {
        var (state, _) = await Ready();

        state.Catalog!.Capabilities.Add(state.Discovery.Resolved[0]);
        state.Catalog.AllowedStepTypes.Add("set"); // Construction probes use the existing presence-aware binding path.
        state.Plan = new() { Root = new() { Tasks = [new() { Id = "producer", Kind = "operation", Operation = "read",
            Objective = "Read the caller-authorized original.", Inputs = [new("target", new() { Kind = "string", Text = "EXACT" })] }] } };
        var step = state.Construction!.Compact!.CurrentStep!;
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
        step.Inputs = [new() { Kind = "output", Source = "producer", Port = "result0" }];
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var draft = PlanningConstruction.DraftRequest(state, false);
        var context = Context(draft);
        var contract = context["interfaces"]![0]!["producers"]![0]!["contract"]!.AsObject();
        var shared = contract["sharedContractMetadata"] as JsonObject;
        Assert.NotNull(shared);
        Assert.Equal("EXACT", context["interfaces"]![0]!["producers"]![0]!["task"]!["inputs"]![0]!["value"]!["text"]!.ToString());
        var selected = context["operations"]![0]!.AsObject();
        var expanded = context.DeepClone().AsObject();
        if (shared is not null)
        {
            Assert.Equal("/operations/0", shared["detailsPointer"]!.ToString());
            var expandedContract = expanded["interfaces"]![0]!["producers"]![0]!["contract"]!.AsObject();
            foreach (var field in shared["fields"]!.AsArray().Select(value => value!.ToString()))
            {
                Assert.Null(contract[field]);
                expandedContract[field] = selected[field]!.DeepClone();
            }
            expandedContract.Remove("sharedContractMetadata");
            Assert.True(JsonNode.DeepEquals(context, PlanningCompactConstruction.CompactSelectedProducerContractMetadata(expanded)));
            Assert.True(JsonNode.DeepEquals(context, PlanningCompactConstruction.CompactSelectedProducerContractMetadata(context)));
            var expandedDraft = PlanningModelCalls.PrepareRequest(state, PlanningConstruction.DraftPurpose,
                draft.Prompt[..(draft.Prompt.LastIndexOf('\n') + 1)] + PlanningJsonTransport.Prompt(expanded), draft.StructuredOutputSchema!.AsObject(), null, null, out var expandedAddresses);
            var compactDraft = PlanningModelCalls.PrepareRequest(state, PlanningConstruction.DraftPurpose,
                draft.Prompt, draft.StructuredOutputSchema.AsObject(), null, null, out var compactAddresses);
            var measured = PlanningRequestMeasurements.Measure(compactDraft, PlanningConstruction.DraftPurpose, 32000);
            var original = PlanningRequestMeasurements.Measure(expandedDraft, PlanningConstruction.DraftPurpose, 32000);
            Assert.True(measured.CompleteRequestBytes < original.CompleteRequestBytes);
            Assert.True(JsonNode.DeepEquals(HostSchema(expandedDraft, expandedAddresses), HostSchema(compactDraft, compactAddresses)));
            Assert.Equal(measured.CompleteRequestBytes, measured.Components.Sum(component => component.SerializedBytes));
        }
        foreach (var view in contract["selectedOutputs"]!.AsArray().OfType<JsonObject>())
        {
            var original = PlanningCompactConstruction.LoadContractEvidence(state, "schema:read@v1:" + view["pointer"]!, false)!;
            Assert.Equal(original["schema"]!.ToJsonString(), view["schema"]!.ToJsonString());
            Assert.Equal(original["ancestors"]!.ToJsonString(), view["ancestors"]!.ToJsonString());
        }
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Fact]
    public async Task ThreeAcceptedProducersShareExactContractMetadataWithoutSharingTheirArguments()
    {
        var state = await ThreeProducerState();
        var context = PlanningCompactConstruction.Context(state);
        var before = context.ToJsonString();
        var stateBefore = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var original = ProducerContracts(context).ToArray();
        Assert.Equal(3, original.Length);
        Assert.All(original, contract => Assert.Single(contract["selectedInputs"]!.AsArray()));

        var compact = PlanningCompactConstruction.CompactSelectedProducerContractMetadata(context);
        var contracts = ProducerContracts(compact).ToArray();
        Assert.Equal(2, contracts.Count(contract => contract["sharedContractMetadata"] is not null));
        Assert.All(contracts.Skip(1), contract => Assert.Contains(contract["sharedContractMetadata"]!["fields"]!.AsArray(),
            field => field!.ToString() == "selectedInputs"));
        Assert.True(JsonNode.DeepEquals(context, RestoreProducerContracts(compact)));
        Assert.Equal(new[] { "EXACT", "SECOND", "THIRD" }, compact["interfaces"]!.AsArray()
            .SelectMany(row => (row?["producers"] as JsonArray ?? []).OfType<JsonObject>())
            .Select(producer => producer["task"]!["inputs"]![0]!["value"]!["text"]!.ToString()));
        Assert.Equal(compact.ToJsonString(), PlanningCompactConstruction.CompactSelectedProducerContractMetadata(compact).ToJsonString());
        Assert.Equal(before, context.ToJsonString());
        Assert.Equal(stateBefore, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));

        var schema = PlanningCompactConstruction.DraftSchema(state);
        PlanningCompactConstruction.ConstrainDraftEvidence(state, context, schema);
        var plain = PlanningCompactConstruction.Request("Preserve every original binding and contract.", context, schema, PlanningConstruction.DraftPurpose);
        var shared = PlanningCompactConstruction.Request("Preserve every original binding and contract.", compact, schema, PlanningConstruction.DraftPurpose);
        var plainIssued = Prepare(plain);
        var sharedIssued = Prepare(shared);
        var plainSize = PlanningRequestMeasurements.Measure(plainIssued, PlanningConstruction.DraftPurpose, 32000);
        var sharedSize = PlanningRequestMeasurements.Measure(sharedIssued, PlanningConstruction.DraftPurpose, 32000);
        Assert.True(sharedSize.CompleteRequestBytes < plainSize.CompleteRequestBytes);
        Assert.Equal(sharedSize.CompleteRequestBytes, sharedSize.Components.Sum(component => component.SerializedBytes));

        LLMRequest Prepare(LLMRequest request) => PlanningModelCalls.PrepareRequest(state, PlanningConstruction.DraftPurpose,
            request.Prompt, request.StructuredOutputSchema!.AsObject(), null);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("version")]
    [InlineData("hash")]
    [InlineData("selectedInputs")]
    [InlineData("selectedOutputs")]
    public async Task ProducerSharingRetainsDistinctIdentitiesAndSelectedClosures(string difference)
    {
        var state = await ThreeProducerState(difference);
        var context = PlanningCompactConstruction.Context(state);
        var original = ProducerContracts(context).ToArray();
        if (difference is "id" or "version" or "hash") original[1][difference] = "different-original";
        var before = context.ToJsonString();

        var compact = PlanningCompactConstruction.CompactSelectedProducerContractMetadata(context);
        var middle = ProducerContracts(compact).ElementAt(1);
        if (difference is "id" or "version" or "hash") Assert.Null(middle["sharedContractMetadata"]);
        else
        {
            Assert.NotEqual(original[0][difference]!.ToJsonString(), original[1][difference]!.ToJsonString());
            Assert.Equal(original[1][difference]!.ToJsonString(), middle[difference]!.ToJsonString());
            Assert.DoesNotContain(middle["sharedContractMetadata"]!["fields"]!.AsArray(), field => field!.ToString() == difference);
        }
        Assert.True(JsonNode.DeepEquals(context, RestoreProducerContracts(compact)));
        Assert.Equal(before, context.ToJsonString());
    }

    [Fact]
    public async Task AuthoringCheckpointLinksKeepActualBindingsOriginalsAndRequestedEvidence()
    {
        var state = await ThreeProducerState();
        const string exact = "schema:read@v1:/output/properties/result11";
        state.Construction!.Evidence = new() { [exact] = PlanningCompactConstruction.LoadContractEvidence(state, exact, false) };
        state.Construction.Checkpoints = [new()
        {
            Sequence = 1, BaseHash = PlanningConstruction.Hash(new TaskPlan()), PlanHash = PlanningConstruction.Hash(state.Plan),
            RequirementIds = ["req_0"], TaskIds = state.Plan!.Root.Tasks.Select(task => task.Id).ToList(),
            Step = new() { Scope = "/root", RequirementIds = ["req_0"] },
            Fragment = new JsonObject { ["scope"] = "/root", ["tasks"] = new JsonArray(state.Plan.Root.Tasks.Select(task =>
                PlanningConstruction.Node(task, PlanningJsonContext.Default.PlanTask)).ToArray()) }
        }];
        state.Construction.Requirements[0].Checkpoints = [1];
        var context = PlanningCompactConstruction.Context(state);
        var before = context.ToJsonString();
        var displayed = context.DeepClone().AsObject();
        var selection = context.DeepClone().AsObject();

        PlanningCompactConstruction.CompactAuthoringNavigation(selection);
        Assert.Equal(3, selection["requirements"]![0]!["acceptedProgress"]!["items"]![0]!["tasks"]!.AsArray().Count);
        PlanningCompactConstruction.CompactAuthoringNavigation(displayed, compactCheckpoints: true);

        var checkpoint = Assert.Single(displayed["requirements"]![0]!["acceptedProgress"]!["items"]!.AsArray())!;
        Assert.Equal(1, checkpoint["sequence"]!.GetValue<int>());
        Assert.Equal("page:checkpoint:0", checkpoint["evidence"]!.ToString());
        Assert.Null(checkpoint["tasks"]);
        Assert.Equal(1, displayed["requirements"]![0]!["acceptedProgress"]!["checkpointCount"]!.GetValue<int>());
        Assert.Equal(context["requirements"]![0]!["acceptedProgress"]!["completionClaimPendingReview"]!.ToJsonString(),
            displayed["requirements"]![0]!["acceptedProgress"]!["completionClaimPendingReview"]!.ToJsonString());
        Assert.True(JsonNode.DeepEquals(context["interfaces"], displayed["interfaces"]));
        Assert.True(JsonNode.DeepEquals(context["evidence"], displayed["evidence"]));
        Assert.True(JsonNode.DeepEquals(context["requirements"]![0]!["original"], displayed["requirements"]![0]!["original"]));
        Assert.True(JsonNode.DeepEquals(context["requirements"]![0]!["sources"], displayed["requirements"]![0]!["sources"]));
        var schema = PlanningCompactConstruction.DraftSchema(state);
        PlanningCompactConstruction.ConstrainDraftEvidence(state, displayed, schema);
        Assert.Contains("page:checkpoint:0", schema.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(exact, displayed["evidence"]!.AsObject().Select(pair => pair.Key));
        var retrieval = PlannerFixture.Clone(state);
        Assert.True(PlanningCompactConstruction.LoadEvidence(retrieval, checkpoint["evidence"]!.ToString(), out var page));
        Assert.True(JsonNode.DeepEquals(state.Construction.Checkpoints[0].Fragment, page!["items"]![0]!["fragment"]));
        Assert.Equal(before, context.ToJsonString());
    }

    [Fact]
    public async Task AcceptedCheckpointDirectoryAndSpecificReadAvoidUnrelatedFragments()
    {
        var state = await ThreeProducerState();
        var construction = state.Construction!;
        construction.Checkpoints = Enumerable.Range(1, 7).Select(sequence => new PlanningConstructionCheckpoint
        {
            Sequence = sequence, PlanHash = "hash-" + sequence, RequirementIds = ["req_0"], TaskIds = ["task_" + sequence],
            Fragment = new() { ["scope"] = "/root", ["retained"] = new string((char)('a' + sequence), 10000) },
            Step = new() { Id = "step_" + sequence, Scope = "/root" }
        }).ToList();
        construction.Requirements[0].Checkpoints = [1, 2, 3, 4, 5, 6, 7];
        var progress = PlanningCompactConstruction.Context(state)["requirements"]![0]!["acceptedProgress"]!;
        var directory = progress["directory"]!.ToString();
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, directory, out var first));
        Assert.True(first!.ToJsonString().Length < 2048);
        Assert.Equal(7, first["total"]!.GetValue<int>());
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, first["next"]!.ToString(), out var last));
        Assert.Null(last!["next"]);
        var row = last["items"]!.AsArray()[1]!;
        Assert.Equal(6, row["sequence"]!.GetValue<int>());
        Assert.Equal("hash-6", row["hash"]!.ToString());
        Assert.Null(row["fragment"]);
        var detail = row["evidence"]!.ToString();
        Assert.Contains(detail, PlanningCompactConstruction.NavigationEvidence([last]));
        Assert.Equal(progress["items"]!.AsArray().Single(item => item!["sequence"]!.GetValue<int>() == 6)!["evidence"]!.ToString(), detail);
        Assert.True(PlanningCompactConstruction.LoadEvidence(PlannerFixture.Clone(state), detail, out var selected));
        var exact = Assert.Single(selected!["items"]!.AsArray())!;
        Assert.True(JsonNode.DeepEquals(construction.Checkpoints[5].Fragment, exact["fragment"]));
        Assert.True(JsonNode.DeepEquals(PlanningConstruction.Node(construction.Checkpoints[5].Step, PlanningJsonContext.Default.PlanningConstructionStep), exact["step"]));
        Assert.Null(selected["next"]);
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, "page:checkpoints:4", out var retainedPage));
        Assert.Equal(3, retainedPage!["items"]!.AsArray().Count);
        Assert.True(JsonNode.DeepEquals(retainedPage["items"]![1], exact));
    }

    [Fact]
    public async Task AdvisoryDecisionPaginatesRetainedCheckpointHistoryAndKeepsExactPages()
    {
        var state = await ThreeProducerState();
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        state.Phase = PlanningCompactConstruction.ImplementationPurpose;
        var construction = state.Construction!;
        construction.Compact!.CurrentStep = null;
        var task = state.Plan!.Root.Tasks[0];
        var history = new string('h', 50_000) + "📎";
        construction.Checkpoints = [new()
        {
            Sequence = 1, PlanHash = PlanningConstruction.Hash(state.Plan), TaskIds = [task.Id], RequirementIds = ["req_0"],
            Step = new() { BlockId = construction.Compact.CurrentBlockId, Scope = "/root" },
            Fragment = new() { ["scope"] = "/root", ["retained"] = history }
        }];
        construction.Requirements[0].Checkpoints = [1];
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, "page:checkpoint:0", out var retained));
        construction.Evidence = new() { ["page:checkpoint:0"] = retained };
        var request = PlanningCompactConstruction.ImplementationRequest(state);
        Assert.DoesNotContain(history, request.Prompt, StringComparison.Ordinal);
        Assert.Contains("page:checkpoint-fragment:0:0", request.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("page:checkpoint-contribution:0:0", request.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        Assert.True(JsonNode.DeepEquals(construction.Checkpoints[0].Fragment, construction.Evidence["page:checkpoint:0"]!["items"]![0]!["fragment"]));

        string? address = "page:checkpoint-fragment:0:0";
        var original = new System.Text.StringBuilder();
        while (address is not null)
        {
            Assert.True(PlanningCompactConstruction.LoadEvidence(state, address, out var page));
            Assert.NotNull(page);
            Assert.Equal(original.Length, page["offset"]!.GetValue<int>());
            original.Append(page["jsonText"]!.GetValue<string>());
            address = page["next"]?.GetValue<string>();
        }
        Assert.True(JsonNode.DeepEquals(retained!["items"]![0], JsonNode.Parse(original.ToString())));
    }

    [Theory]
    [InlineData("continued")]
    [InlineData("changed_parent")]
    [InlineData("followup_too_large")]
    public async Task ContinuingACheckpointReadsOnlyWholeVerifiedPagesThatFitTheFollowup(string variant)
    {
        var state = await ThreeProducerState();
        state.Phase = PlanningCompactConstruction.ImplementationPurpose;
        var construction = state.Construction!;
        construction.Compact!.CurrentStep = null;
        construction.Evidence = null;
        construction.EvidenceRequests.Clear();
        construction.Checkpoints = [new()
        {
            Sequence = 1, PlanHash = PlanningConstruction.Hash(state.Plan),
            Fragment = new() { ["detail"] = new string('é', 50_000) }
        }];
        const string first = "page:checkpoint-fragment:0:0";
        var calls = state.ModelCalls;
        var baseline = PlanningConstruction.Hash(state.Plan);
        LLMRequest Followup(PlanningSession probe) => new()
        {
            Prompt = variant == "followup_too_large" && probe.Construction!.Evidence!.Count > 2
                ? new string('x', 500_000) : "Read the selected pages.",
            StructuredOutputSchema = JsonNode.Parse("""{"type":"object","properties":{"ready":{"type":"boolean"}},"required":["ready"],"additionalProperties":false}""")
        };
        void Read(string address) => PlanningConstruction.LoadEvidence(state, [address], followup: Followup,
            purpose: PlanningCompactConstruction.ImplementationPurpose);

        Read(first);
        Assert.Single(construction.Evidence!);
        var next = construction.Evidence![first]!["next"]!.ToString();
        if (variant == "changed_parent") construction.Evidence[first]!["jsonText"] = "Changed source";
        Read(next);
        Assert.Equal(variant == "continued", construction.Evidence.Count > 2);
        var extraBytes = 0;
        var visited = new HashSet<string>(StringComparer.Ordinal) { first };
        while (construction.Evidence[next] is JsonObject page)
        {
            Assert.True(visited.Add(next));
            Assert.True(PlanningCompactConstruction.LoadEvidence(state, next, out var original));
            Assert.True(JsonNode.DeepEquals(original, page));
            if (visited.Count > 2) extraBytes += System.Text.Encoding.UTF8.GetByteCount(PlanningJsonTransport.Prompt(page));
            next = page["next"]!.ToString();
        }
        Assert.Equal(construction.Evidence.Count, visited.Count);
        Assert.InRange(extraBytes, 0, 16 * 1024);
        Assert.Equal(calls, state.ModelCalls);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
    }

    [Fact]
    public async Task AnOutcomeLabelAloneCannotPresentAReviewedReconstruction()
    {
        var state = await ThreeProducerState();
        state.Phase = PlanningCompactConstruction.ImplementationPurpose;
        var construction = state.Construction!;
        construction.Compact!.CurrentStep = null;
        var task = state.Plan!.Root.Tasks[0];
        var checkpoint = new PlanningConstructionCheckpoint
        {
            Sequence = 1, PlanHash = PlanningConstruction.Hash(state.Plan), TaskIds = [task.Id], RequirementIds = ["req_0"],
            Step = new() { Kind = "revision", Scope = "/root" },
            Fragment = new() { ["scope"] = "/root", ["reconstructedTasks"] = new JsonArray("/tasks/" + task.Id) },
            Reviews = [new() { ["outcome"] = "ok" }]
        };
        construction.Checkpoints = [checkpoint];
        Assert.Null(PlanningCompactConstruction.ImplementationContext(state)["acceptedRevision"]);
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, "page:checkpoint:0", out var history));
        Assert.True(JsonNode.DeepEquals(checkpoint.Fragment, history!["items"]![0]!["fragment"]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("result0")]
    public async Task ActiveBusinessBlockInspectsAcceptedWorkBeforeFetchingHistoricalFragments(string? port)
    {
        var state = await ThreeProducerState();
        state.Phase = PlanningCompactConstruction.ImplementationPurpose;
        var construction = state.Construction!;
        var compact = construction.Compact!;
        compact.CurrentStep = null;
        var task = state.Plan!.Root.Tasks[0];
        var checkpoint = new PlanningConstructionCheckpoint
        {
            Sequence = 1, PlanHash = PlanningConstruction.Hash(state.Plan), TaskIds = [task.Id], RequirementIds = ["req_0"],
            Step = new() { BlockId = compact.CurrentBlockId, Scope = "/root" },
            Fragment = new() { ["scope"] = "/root", ["history"] = new string('h', 38000) }
        };
        construction.Checkpoints = [checkpoint];
        construction.Requirements[0].Checkpoints = [1];
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, "page:checkpoint-directory:0", out var directory));
        var address = directory!["items"]![0]!["evidence"]!.ToString();
        Assert.Equal("page:checkpoint-contribution:0:0", address);
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, address, out var page));
        Assert.Equal(compact.CurrentBlockId, page!["currentBlockId"]!.ToString());
        Assert.Null(page["resultId"]);
        Assert.Equal(task.Kind, page["items"]![0]!["kind"]!.ToString());
        Assert.Contains("task:" + task.Id, PlanningCompactConstruction.NavigationEvidence([page]));
        Assert.True(page.ToJsonString().Length < 2048);
        var history = page["evidence"]!.ToString();
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, history, out var raw));
        Assert.True(JsonNode.DeepEquals(checkpoint.Fragment, raw!["items"]![0]!["fragment"]));
        Assert.Empty(PlanningCompactConstruction.DependencyCompletionBasis(state));
        Assert.Null(PlanningCompactConstruction.ImplementationContext(state)["dependencyCheckpoints"]);
        Assert.Equal(checkpoint.PlanHash, PlanningConstruction.Hash(state.Plan));

        // The checkpoint is the only visible directory for this operation.
        // The issued choices and unchanged claim must agree at the root frontier.
        var restored = PlannerFixture.Clone(state);
        var context = PlanningCompactConstruction.ImplementationContext(restored);
        context["interfaces"] = new JsonArray();
        context["requirements"] = new JsonArray();
        context["evidence"] = new JsonObject { [address] = page.DeepClone() };
        var choices = PlanningCompactConstruction.ImplementationDecision(restored, context).Bindings[("/root", 0)].Direct;
        Assert.Contains(new PlanningCompactConstruction.BindingChoice("output", task.Id, port), choices);
        var displayed = page["items"]![0]!["ports"]!.AsArray().Select(item => item!.ToString()).ToArray();
        Assert.Equal(8, displayed.Length);
        Assert.Equal(displayed.Order(StringComparer.Ordinal), choices.Where(item => item.Source == task.Id && item.Port is not null)
            .Select(item => item.Port!).Order(StringComparer.Ordinal));
        restored.Construction!.Compact!.CurrentStep = new()
        {
            Id = "confirm", BlockId = compact.CurrentBlockId, Kind = "close", Scope = "/root",
            BaseHash = checkpoint.PlanHash, DiscoveryComplete = true, RequirementIds = ["req_0"],
            CloseRequirementIds = ["req_0"], CloseScopes = [], DependencyTaskIds = [task.Id], InputTaskIds = [task.Id],
            Inputs = [new() { Kind = "output", Source = task.Id, Port = port }]
        };
        var claim = Assert.IsType<PlanningSession>(PlanningCompactConstruction.PrepareSelectedClosure(restored));
        // This is the only original. Its claim awaits the mandatory global
        // review without an extra local verdict.
        Assert.True(claim.Construction!.Candidate!.Extension.CompleteBlock);
        Assert.False(HybridWorkflowPlanner.NeedsBusinessReview(claim, claim.Construction.Candidate));
        Assert.False(claim.Construction.Candidate.BusinessReviewed);
        Assert.False(HybridWorkflowPlanner.ConstructionArtifactReviewValid(claim));
        Assert.NotEqual("closed", Assert.Single(claim.Construction.Requirements).Status);
        Assert.Null(claim.ApprovedHash);

        state.Phase = PlanningCompactConstruction.DiscoveryPurpose;
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, address, out var selected));
        Assert.True(JsonNode.DeepEquals(page, selected));
        checkpoint.InvalidatedTaskIds.Add(task.Id);
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, address, out var stale));
        Assert.Null(stale);
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, "page:checkpoint-directory:0", out var changed));
        Assert.Equal(history, changed!["items"]![0]!["evidence"]!.ToString());
    }

    [Fact]
    public async Task WithdrawnHistoryLinksToCurrentDeclarationsIncludingTheLastEffect()
    {
        var state = await ThreeProducerState();
        state.Phase = PlanningCompactConstruction.ImplementationPurpose;
        var construction = state.Construction!;
        construction.Compact!.CurrentStep = null;
        var first = state.Plan!.Root.Tasks.First();
        var last = state.Plan.Root.Tasks.Last();
        Assert.NotEqual(first.Id, last.Id);
        construction.Checkpoints = [new()
        {
            Sequence = 1, PlanHash = "historical", RequirementIds = ["req_0"],
            TaskIds = [last.Id, "removed", "middle", first.Id], InvalidatedTaskIds = ["removed", last.Id],
            Step = new() { Scope = "/root", BlockId = "earlier" }
        }];
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, "page:checkpoint-directory:0", out var directory));
        var row = Assert.Single(directory!["items"]!.AsArray())!;
        Assert.Equal("page:checkpoint:0", row["evidence"]!.ToString());
        var tasks = row["tasks"]!.AsArray();
        Assert.Equal(new[] { first.Id, last.Id }, tasks.Select(item => item!["task"]!.ToString()));
        Assert.False(tasks[0]!["historicalContributionInvalidated"]!.GetValue<bool>());
        Assert.True(tasks[1]!["historicalContributionInvalidated"]!.GetValue<bool>());
        var link = tasks[1]!["evidence"]!.ToString();
        Assert.Contains(link, PlanningCompactConstruction.NavigationEvidence([directory]));
        PlanningConstruction.LoadEvidence(state, [link]);
        Assert.Equal(last.Id, construction.Evidence![link]!["id"]!.ToString());
        Assert.Empty(PlanningCompactConstruction.DependencyCompletionBasis(state));
    }

    [Fact]
    public async Task ImplementationRequirementHistorySharesDirectoriesAndPreservesExplicitFragmentReads()
    {
        var state = await ThreeProducerState();
        state.Phase = PlanningCompactConstruction.ImplementationPurpose;
        var construction = state.Construction!;
        construction.Compact!.CurrentStep = null;
        var task = state.Plan!.Root.Tasks[0];
        construction.Checkpoints = Enumerable.Range(0, 6).Select(index => new PlanningConstructionCheckpoint
        {
            Sequence = index + 1, PlanHash = "hash-" + index, TaskIds = [task.Id], RequirementIds = ["req_0"],
            InvalidatedTaskIds = index == 2 ? [task.Id] : [],
            Step = new() { Scope = "/root", Kind = index == 3 ? "revision" : "operation",
                BlockId = index == 2 ? construction.Compact.CurrentBlockId : index == 3 ? null : "earlier" },
            Fragment = new() { ["scope"] = "/root", ["retained"] = new string((char)('a' + index), 50000) }
        }).ToList();
        construction.Requirements[0].Checkpoints = [1, 2, 3, 4, 5, 6];
        var context = PlanningCompactConstruction.ImplementationContext(state);
        var items = context["requirements"]![0]!["acceptedProgress"]!["items"]!.AsArray();
        Assert.Equal(new[] { "page:checkpoint-directory:0", "page:checkpoint-directory:0",
            "page:checkpoint-directory:4", "page:checkpoint-directory:4" }, items.Select(row => row!["evidence"]!.ToString()));
        var offered = PlanningCompactConstruction.ImplementationSchema(state, context).ToJsonString();
        Assert.DoesNotContain("page:checkpoint:", offered, StringComparison.Ordinal);
        foreach (var link in items.Select(row => row!["evidence"]!.ToString()).Distinct())
        {
            Assert.Contains(link, offered, StringComparison.Ordinal);
            Assert.True(PlanningCompactConstruction.LoadEvidence(state, link, out var directory));
            Assert.True(directory!.ToJsonString().Length < 2048);
            var originals = PlanningCompactConstruction.NavigationEvidence([directory]);
            foreach (var entry in directory["items"]!.AsArray())
            {
                var index = entry!["sequence"]!.GetValue<int>() - 1;
                var detail = entry["evidence"]!.ToString();
                Assert.Equal("page:checkpoint:" + index, detail);
                Assert.Contains(detail, originals);
                Assert.True(PlanningCompactConstruction.LoadEvidence(state, detail, out var retained));
                Assert.True(JsonNode.DeepEquals(construction.Checkpoints[index].Fragment, retained!["items"]![0]!["fragment"]));
            }
        }
        Assert.Empty(PlanningCompactConstruction.DependencyCompletionBasis(state));
    }

    [Fact]
    public async Task SelectedPriorResultOffersCurrentTasksAndBothBranchExportsBeforeItsHistoricalFragment()
    {
        var state = await ThreeProducerState();
        state.Phase = PlanningCompactConstruction.ImplementationPurpose;
        var construction = state.Construction!;
        var compact = construction.Compact!;
        compact.CurrentStep = null;
        var blocks = compact.Blocks!;
        var previous = blocks.Single();
        blocks.Add(new() { Id = "verify", RequirementIds = ["req_0"], Dependencies = [new()
            { ResultId = "result:" + previous.Id, Reason = "Verify the selected result against the new requirement." }] });
        compact.CurrentBlockId = "verify";
        state.Plan!.Root.Tasks.Add(new()
        {
            Id = "has_source", Kind = "conditional", Condition = new() { Kind = "boolean", Boolean = true },
            Body = new() { Outputs = [new("checks", new() { Kind = "array", Items = [new() { Kind = "boolean", Boolean = true }] })] },
            Otherwise = new() { Outputs = [new("checks", new() { Kind = "array" })] }
        });
        for (var index = 0; index < 4; index++)
            state.Plan.Root.Tasks.Add(new() { Id = "extra_" + index, Kind = "value",
                Outputs = [new("text", new() { Kind = "string", Text = index == 0 ? new string('x', 12000) : "small" })] });
        var taskIds = state.Plan.Root.Tasks.Select(task => task.Id).ToList();
        var checkpoint = new PlanningConstructionCheckpoint
        {
            Sequence = 1, PlanHash = PlanningConstruction.Hash(state.Plan), RequirementIds = ["req_0"], TaskIds = taskIds,
            ClosedScopes = ["/tasks/has_source/body", "/tasks/has_source/otherwise"], Step = new() { BlockId = previous.Id, Scope = "/root" },
            Fragment = new() { ["scope"] = "/root", ["historical"] = new string('x', 65000) }
        };
        construction.Checkpoints = [checkpoint];
        construction.Requirements[0].Checkpoints = [1];
        var context = PlanningCompactConstruction.ImplementationContext(state);
        var address = context["dependencyCheckpoints"]!["items"]![0]!["evidence"]!.ToString();
        Assert.Equal("page:checkpoint-contribution:0:0", address);
        Assert.Contains(address, PlanningCompactConstruction.ImplementationSchema(state, context).ToJsonString(), StringComparison.Ordinal);
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, address, out var page));
        Assert.Equal(checkpoint.PlanHash, page!["baseHash"]!.ToString());
        var next = page["next"]!.ToString();
        Assert.Contains(next, PlanningCompactConstruction.NavigationEvidence([page]));
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, next, out var branches));
        Assert.Null(branches!["next"]);
        var items = page["items"]!.AsArray().Concat(branches["items"]!.AsArray()).ToArray();
        foreach (var path in checkpoint.ClosedScopes)
        {
            var info = items.Single(row => row!["closedScope"]?.ToString() == path)!;
            Assert.True(JsonNode.DeepEquals(PlanningConstruction.ScopeEvidence(state, path)!["outputs"], info["outputs"]));
            Assert.Contains("scope:" + path, PlanningCompactConstruction.NavigationEvidence([branches]));
        }
        var symbols = new TaskPlanSymbols(state.Plan);
        Assert.All(taskIds.Where(id => id != "extra_0"), id => Assert.True(JsonNode.DeepEquals(PlanningConstruction.LocatedTaskNode(symbols, id),
            items.Single(row => row!["task"]?.ToString() == id)!["declaration"])));
        Assert.Null(items.Single(row => row!["task"]?.ToString() == "extra_0")!["declaration"]);
        Assert.Contains("task:extra_0", PlanningCompactConstruction.NavigationEvidence([page]));
        Assert.Contains(page["evidence"]!.ToString(), PlanningCompactConstruction.NavigationEvidence([page]));
        Assert.DoesNotContain("historical", page.ToJsonString(), StringComparison.Ordinal);
        Assert.True(page.ToJsonString().Length * 5 < checkpoint.Fragment.ToJsonString().Length);
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, page["evidence"]!.ToString(), out var raw));
        Assert.True(JsonNode.DeepEquals(checkpoint.Fragment, raw!["items"]![0]!["fragment"]));
        Assert.Null(blocks.Last().CompletionCheckpoint);
        Assert.Equal(checkpoint.PlanHash, PlanningConstruction.Hash(state.Plan));
        checkpoint.InvalidatedTaskIds.Add(taskIds[0]);
        Assert.Null(PlanningCompactConstruction.ImplementationContext(state)["dependencyCheckpoints"]);
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, address, out var invalidated));
        Assert.Null(invalidated);
        var revision = new PlanningConstructionCheckpoint
        {
            Sequence = 2, BaseHash = checkpoint.PlanHash, PlanHash = PlanningConstruction.Hash(state.Plan),
            Step = new() { Kind = "revision", BaseHash = checkpoint.PlanHash, Scope = "/root" }, TaskIds = [.. taskIds]
        };
        construction.Checkpoints.Add(revision);
        const string revisedAddress = "page:checkpoint-contribution:1:0";
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, revisedAddress, out var replacement));
        Assert.Equal("result:" + previous.Id, replacement!["resultId"]!.ToString());
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, replacement["next"]!.ToString(), out var replacedBranches));
        Assert.Contains("scope:/tasks/has_source/otherwise", PlanningCompactConstruction.NavigationEvidence([replacedBranches]));
        revision.BaseHash = "unrelated-baseline";
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, revisedAddress, out var otherBaseline));
        Assert.Null(otherBaseline);
        revision.BaseHash = checkpoint.PlanHash;
        revision.TaskIds.Add("another_owner");
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, revisedAddress, out var mixedOwners));
        Assert.Null(mixedOwners);
        checkpoint.InvalidatedTaskIds.Clear();
        blocks.Last().Dependencies.Clear();
        Assert.Null(PlanningCompactConstruction.ImplementationContext(state)["dependencyCheckpoints"]);
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, address, out var unrelated));
        Assert.Null(unrelated);
    }

    [Fact]
    public async Task SharedOutputDirectoryFitsIterativelyWithoutLosingConsumedOrRequestedOriginals()
    {
        var (state, _) = await Ready();
        var capability = state.Discovery.Resolved[0];
        capability.InputSchema["required"] = new JsonArray("target");
        capability.OutputSchema["properties"] = new JsonObject();
        for (var index = 0; index < 16; index++)
            capability.OutputSchema["properties"]!["result" + index.ToString("D2")] = new JsonObject { ["type"] = "string" };
        capability.OutputSchema["properties"]!["result15"] = JsonNode.Parse("""
            {"type":["array","null"],"description":"Exact original records, or null when unavailable.",
             "items":{"$ref":"#/$defs/record"}}
            """);
        capability.OutputSchema["$defs"] = JsonNode.Parse("""
            {"record":{"type":"object","properties":{"identity":{"type":"string","pattern":"^EXACT$"}},
              "required":["identity"],"additionalProperties":false}}
            """);
        capability.OutputSchema["required"] = new JsonArray("result00", "result15");
        state.Catalog!.Capabilities.Add(capability);
        state.Catalog.AllowedStepTypes.Add("set");
        state.Plan = new() { Root = new() { Tasks = [new() { Id = "producer", Kind = "operation", Operation = "read",
            Objective = "Read the exact authorized original.", Inputs = [new("target", new() { Kind = "string", Text = "EXACT" })] }] } };
        var step = state.Construction!.Compact!.CurrentStep!;
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
        step.InputTaskIds = ["producer"];
        step.Inputs = [new() { Kind = "output", Source = "producer", Port = "result00" },
            new() { Kind = "output", Source = "producer", Port = "result15" }];
        const string exact = "schema:read@v1:/output/properties/result15";
        state.Construction.Evidence = new() { [exact] = PlanningCompactConstruction.LoadContractEvidence(state, exact) };
        var requestedOriginal = state.Construction.Evidence.ToJsonString();
        SetLimit(32000);
        var full = UnfittedDraft(state, false);
        var originalContext = Context(full);
        Assert.Equal(16, originalContext["operations"]![0]!["outputs"]!.AsArray().Count);
        Assert.Contains(originalContext["interfaces"]![0]!["producers"]![0]!["contract"]!["sharedContractMetadata"]!["fields"]!.AsArray(),
            field => field!.ToString() == "outputs");
        SetLimit(512);
        var core = PlanningConstruction.DraftRequest(state, false);
        var limit = checked((int)Measure(core).EstimatedInputTokens + 100);
        SetLimit(limit);
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var fitted = PlanningConstruction.DraftRequest(state, false);
        var context = Context(fitted);
        var selected = context["operations"]![0]!;
        PlannerFixture.ObserveInputBudget(Measure(fitted), limit);
        Assert.InRange(selected["outputs"]!.AsArray().Count, 2, 7); // Requires refinement below the initial eight-row page.
        Assert.Equal(16, selected["outputCount"]!.GetValue<int>());
        foreach (var name in new[] { "result00", "result15" })
            Assert.Contains(selected["outputs"]!.AsArray(), row => row!["name"]!.ToString() == name);
        Assert.True(JsonNode.DeepEquals(originalContext["interfaces"], context["interfaces"]));
        Assert.True(JsonNode.DeepEquals(originalContext["evidence"], context["evidence"]));
        Assert.Equal(requestedOriginal, state.Construction.Evidence.ToJsonString());
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        Assert.Equal(fitted.Prompt, PlanningConstruction.DraftRequest(PlannerFixture.Clone(state), false).Prompt);
        Assert.Equal(Measure(fitted).CompleteRequestBytes, Measure(fitted).Components.Sum(component => component.SerializedBytes));

        var originals = originalContext["operations"]![0]!["outputs"]!.AsArray().ToDictionary(row => row!["name"]!.ToString());
        var recovered = selected["outputs"]!.AsArray().ToDictionary(row => row!["name"]!.ToString());
        var firstOmitted = originals.Keys.Select((name, index) => (name, index)).First(item => !recovered.ContainsKey(item.name)).index;
        Assert.Equal("port-page:read@v1:/output:" + firstOmitted, selected["nextPorts"]!.ToString());
        string? next = selected["nextPorts"]!.ToString();
        Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(Wire(fitted, DraftAction(context, evidence: next)).Json!, fitted.StructuredOutputSchema!));
        while (next is not null)
        {
            var page = PlanningCompactConstruction.LoadContractEvidence(state, next, recordSchemaSelection: false)!;
            foreach (var row in page["items"]!.AsArray()) recovered[row!["name"]!.ToString()] = row;
            next = page["next"]?.ToString();
        }
        Assert.Equal(16, recovered.Count);
        Assert.All(originals, pair => Assert.True(JsonNode.DeepEquals(pair.Value, recovered[pair.Key])));
        SetLimit(512);
        var construction = JsonSerializer.Serialize(state.Construction, PlanningJsonContext.Default.PlanningConstructionState);
        var calls = state.ModelCalls;
        var rejected = Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, [selected["nextPorts"]!.ToString()],
            followup: current => PlanningConstruction.DraftRequest(current, false), purpose: PlanningConstruction.DraftPurpose));
        Assert.Contains(rejected.Diagnostics, diagnostic => diagnostic.Code == "CONSTRUCTION_EVIDENCE_LIMIT");
        Assert.Equal(construction, JsonSerializer.Serialize(state.Construction, PlanningJsonContext.Default.PlanningConstructionState));
        Assert.Equal(calls, state.ModelCalls);
        Assert.Equal(0, state.ReplanAttempts);

        PlanningRequestMeasurement Measure(LLMRequest request) => PlanningRequestMeasurements.Measure(PlanningModelCalls.PrepareRequest(state,
            PlanningConstruction.DraftPurpose, request.Prompt, request.StructuredOutputSchema!.AsObject(), state.Construction!.Limits.DraftOutputTokens),
            PlanningConstruction.DraftPurpose, PlanningConstructionInputPolicy.EffectiveLimit(state.Request, PlanningConstruction.DraftPurpose));
        void SetLimit(int maximum)
        {
            state.Request.Generation.MaxInputTokensPerRequest = maximum;
            state.Request.Options["construction_limits"]!["phasePolicy"]!["draft"]!["maxInputTokens"] = maximum;
            state.Request.Options["construction_limits"]!["phasePolicy"]!["draft"]!["targetInputTokens"] = Math.Min(1000, maximum);
        }
    }

    [Theory]
    [InlineData("id")]
    [InlineData("version")]
    [InlineData("hash")]
    [InlineData("description")]
    [InlineData("outputs")]
    public void SelectedContractSharingRequiresExactIdentityAndByteIdenticalFields(string change)
    {
        var original = new JsonObject
        {
            ["id"] = "exact", ["version"] = "v1", ["hash"] = new string('a', 64),
            ["description"] = new string('x', 512),
            ["outputs"] = new JsonArray(new JsonObject { ["name"] = "records", ["schemaEvidence"] = "schema:exact@v1:/output/properties/records",
                ["type"] = "array", ["description"] = new string('y', 512) }),
            ["artifacts"] = new JsonArray("local-report"),
            ["selectedOutputs"] = new JsonArray(new JsonObject { ["pointer"] = "/output/properties/records", ["schema"] = new JsonObject
                { ["type"] = new JsonArray("array", "null"), ["items"] = new JsonObject { ["$ref"] = "#/$defs/record" } },
                ["ancestors"] = new JsonArray(new JsonObject { ["constraints"] = new JsonObject { ["required"] = new JsonArray("records", "complete") } }),
                ["referenceClosure"] = new JsonObject { ["#/$defs/record"] = new JsonObject { ["type"] = "object", ["required"] = new JsonArray("identity") } } })
        };
        var selected = original.DeepClone().AsObject();
        if (change == "outputs") selected["outputs"]![0]!["description"] = "A different normative meaning.";
        else selected[change] = "different";
        var context = new JsonObject { ["operations"] = new JsonArray(selected), ["interfaces"] = new JsonArray(new JsonObject
            { ["producers"] = new JsonArray(new JsonObject { ["contract"] = original.DeepClone(), ["task"] = new JsonObject { ["inputs"] = new JsonArray("exact arguments") } }) }) };
        var before = context.ToJsonString();
        var compact = PlanningCompactConstruction.CompactSelectedProducerContractMetadata(context);
        var actual = compact["interfaces"]![0]!["producers"]![0]!["contract"]!;
        if (change is "id" or "version" or "hash") Assert.Equal(before, compact.ToJsonString());
        else
        {
            Assert.Equal(original[change]!.ToJsonString(), actual[change]!.ToJsonString());
            Assert.DoesNotContain(actual["sharedContractMetadata"]!["fields"]!.AsArray(), item => item!.ToString() == change);
            Assert.Equal(original["selectedOutputs"]!.ToJsonString(), actual["selectedOutputs"]!.ToJsonString());
            Assert.Equal(context["interfaces"]![0]!["producers"]![0]!["task"]!.ToJsonString(), compact["interfaces"]![0]!["producers"]![0]!["task"]!.ToJsonString());
        }
        Assert.Equal(before, context.ToJsonString());
    }

    [Theory]
    [InlineData("ancestors")]
    [InlineData("referenceClosure")]
    [InlineData("identity")]
    [InlineData("ancestors_order")]
    public async Task ProducerSharingKeepsDifferentMetadataAndRequiresExactParentIdentity(string change)
    {
        var (state, _) = await Ready();
        var views = new[] { "result0", "result1", "result2" }.Select(port => PlanningCompactConstruction.LoadContractEvidence(state,
            "schema:read@v1:/output/properties/" + port, recordSchemaSelection: false)!.DeepClone().AsObject()).ToArray();
        if (change == "ancestors") views[1]["ancestors"]![0]!["constraints"]!["description"] = "Different original constraint.";
        if (change == "referenceClosure") views[1]["referenceClosure"]!["#/$defs/original"] = new JsonObject { ["type"] = "number" };
        if (change == "identity") views[1]["hash"] = new string('f', 64);
        if (change == "ancestors_order")
        {
            var ancestor = views[1]["ancestors"]![0]!.AsObject();
            views[1]["ancestors"]![0] = new JsonObject(ancestor.Reverse().Select(item => new KeyValuePair<string, JsonNode?>(item.Key, item.Value?.DeepClone())));
            Assert.True(JsonNode.DeepEquals(views[0]["ancestors"], views[1]["ancestors"]));
            Assert.NotEqual(views[0]["ancestors"]!.ToJsonString(), views[1]["ancestors"]!.ToJsonString());
            change = "ancestors";
        }
        var contract = new JsonObject { ["id"] = views[0]["id"]!.DeepClone(), ["version"] = views[0]["version"]!.DeepClone(),
            ["hash"] = views[0]["hash"]!.DeepClone(), ["selectedInputs"] = new JsonArray(),
            ["selectedOutputs"] = new JsonArray(views.Select(view => (JsonNode)view).ToArray()) };
        var original = contract.ToJsonString();
        var metadata = change == "identity" ? null : views.Select(view => view[change]!.ToJsonString()).ToArray();
        PlanningCompactConstruction.CompactProducerSchemaMetadata(contract, shareConstraints: true);
        if (change == "identity") Assert.Equal(original, contract.ToJsonString());
        else
        {
            Assert.Null(contract["selectedOutputsSharedSchemaMetadata"]?[change]);
            Assert.Equal(metadata, views.Select(view => view[change]!.ToJsonString()));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GenerationAndCorrectionCanCommitTechnicalWorkBeforeBusinessReview(bool correction)
    {
        var (state, runtime) = await Ready();
        var baseline = PlanningConstruction.Hash(state.Plan);
        var originalContract = JsonSerializer.Serialize(state.Discovery.Resolved[0], PlanningJsonContext.Default.PlanningCapability);
        if (correction) state.Diagnostics = [new("CONSTRUCTION_STEP_INPUT_INVALID", "/extension", "Retrieve the missing original input contract.")];
        var phase = correction ? "replan" : PlanningConstruction.DraftPurpose;
        var drafts = 0;
        runtime.Respond = (request, purpose) =>
        {
            var context = HostContext(runtime, request);
            var view = context["operations"]![0]!;
            var limit = PlanningConstructionPhasePolicies.Resolve(state.Request, purpose).MaxInputTokens;
            var measurement = PlanningRequestMeasurements.Measure(request, purpose, limit);
            PlannerFixture.ObserveInputBudget(measurement, limit);
            if (purpose == phase)
            {
                drafts++;
                if (drafts == 1)
                {
                    Assert.Empty(view["editableInputs"]!.AsArray());
                    Assert.Contains("[] does not mean no arguments are needed", request.StructuredOutputSchema!["description"]!.ToString(), StringComparison.Ordinal);
                    return Wire(request, DraftAction(context, evidence: "schema:read@v1:/input/properties/target"));
                }
                Assert.Equal(2, drafts);
                Assert.Equal("target", Assert.Single(view["editableInputs"]!.AsArray())!["name"]!.ToString());
                var originalEvidence = context["evidence"]!["schema:read@v1:/input/properties/target"]!;
                var presentedSchema = originalEvidence["schema"] ?? PlanningSchemaReferences.Read(context,
                    originalEvidence["schemaPresentedAt"]!.GetValue<string>());
                Assert.True(JsonNode.DeepEquals(state.Discovery.Resolved[0].InputSchema["properties"]!["target"],
                    presentedSchema));
                Assert.InRange(view["outputs"]!.AsArray().Count, 0, view["outputCount"]!.GetValue<int>());
                Assert.Equal("port-page:read@v1:/output:0", view["outputDirectory"]!.ToString());
                return Wire(request, DraftAction(context, task: new() { Id = "read_exact", Kind = "operation",
                    Objective = "Read the caller-authorized record EXACT.", Operation = "read",
                    Inputs = [new("target", new() { Kind = "string", Text = "EXACT" })] }));
            }
            throw new InvalidOperationException("This partial technical checkpoint must not dispatch an isolated Judge.");
        };
        for (var i = 0; i < 9 && state.Construction!.Checkpoints.Count == 0; i++)
        {
            state = await Advance(PlannerFixture.Clone(state), runtime);
            Assert.DoesNotContain(state.Diagnostics, finding => finding.Required && finding.Code != "CONSTRUCTION_STEP_INPUT_INVALID");
            Assert.NotNull(state.Construction);
            if (state.Construction!.Checkpoints.Count == 0) Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        }
        Assert.Single(state.Construction!.Checkpoints);
        Assert.Equal(2, drafts);
        Assert.DoesNotContain(runtime.Calls, request => request.StructuredOutputSchema?["title"]?.ToString() is PlanningConstruction.LocalPurpose or PlanningConstruction.GlobalPurpose);
        Assert.True(state.Construction!.Checkpoints[0].Fragment["businessReviewPending"]!.GetValue<bool>());
        Assert.Equal("/root", state.Construction.Checkpoints[0].Fragment["continueInScope"]!.ToString());
        Assert.NotNull(state.Construction.Compact!.CurrentStep);
        Assert.Empty(state.Plan!.Root.Outputs); // The block still owes the original result export.
        Assert.Equal("EXACT", Assert.Single(Assert.Single(state.Plan!.Root.Tasks).Inputs).Value.Text);
        Assert.Equal(correction ? 1 : 0, state.ReplanAttempts);
        Assert.Equal(originalContract, JsonSerializer.Serialize(state.Discovery.Resolved[0], PlanningJsonContext.Default.PlanningCapability));
    }

    [Fact]
    public async Task OptionalInputPathsRemainReadableAndRetrievableAfterOtherEvidence()
    {
        var (state, runtime) = await Ready();
        var capability = state.Discovery.Resolved[0];
        capability.InputSchema["properties"]!["endpoint"] = new JsonObject
            { ["type"] = "string", ["pattern"] = "^https://", ["description"] = "Exact authorized endpoint for this read." };
        var original = JsonSerializer.Serialize(capability, PlanningJsonContext.Default.PlanningCapability);
        var drafts = 0;
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningConstruction.DraftPurpose, purpose);
            var issued = Context(request);
            var view = issued["operations"]![0]!;
            if (drafts++ == 0)
            {
                var choice = Assert.Single(Assert.IsType<JsonArray>(view["omittedOptionalInputs"]),
                    row => row is JsonObject && row["pointer"]?.ToString() == "/input/properties/endpoint")!;
                Assert.Null(view["inputSchema"]!["properties"]!["endpoint"]);
                Assert.DoesNotContain(view["editableInputs"]!.AsArray(), row => row!["name"]!.ToString() == "endpoint");
                var shortId = choice["evidence"]!.ToString();
                Assert.StartsWith("e", shortId, StringComparison.Ordinal);
                Assert.DoesNotContain("schema:", shortId, StringComparison.Ordinal);
                var response = Wire(request, DraftAction(issued, evidence: shortId));
                Assert.Empty(PlanningContractValidation.ValidateInstance(response.Json!, request.StructuredOutputSchema!));
                return response;
            }
            var context = HostContext(runtime, request);
            Assert.True(JsonNode.DeepEquals(capability.InputSchema["properties"]!["endpoint"],
                context["operations"]![0]!["inputSchema"]!["properties"]!["endpoint"]));
            Assert.Contains(view["omittedOptionalInputs"]!.AsArray(), row => row!["pointer"]!.ToString() == "/input/properties/unrelated");
            return Wire(request, DraftAction(context, task: new() { Id = "read_exact", Kind = "operation", Operation = "read",
                Objective = "Read the caller-authorized endpoint.", Inputs = [new("target", new() { Kind = "string", Text = "EXACT" }),
                    new("endpoint", new() { Kind = "string", Text = "https://example.test/authorized" })] }));
        };
        // A different inspected branch must not hide the remaining optional input.
        PlanningConstruction.LoadEvidence(state, ["schema:read@v1:/input/properties/target"]);
        for (var count = 0; count < 5 && state.Construction!.Checkpoints.Count == 0; count++)
            state = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Single(state.Construction!.Checkpoints);
        Assert.Equal(2, drafts);
        Assert.Equal(0, state.ReplanAttempts);
        Assert.Equal(original, JsonSerializer.Serialize(state.Discovery.Resolved[0], PlanningJsonContext.Default.PlanningCapability));
        Assert.Equal("https://example.test/authorized", state.Plan!.Root.Tasks.Single().Inputs.Single(input => input.Name == "endpoint").Value.Text);
    }

    [Fact]
    public async Task EvidencePresentationKeepsSelectedOutputsAndEveryOriginalPortRetrievable()
    {
        var (state, _) = await Ready();

        var contract = state.Discovery.Resolved[0];
        var before = JsonSerializer.Serialize(contract, PlanningJsonContext.Default.PlanningCapability);
        PlanningConstruction.LoadEvidence(state, ["schema:read@v1:/input/properties/target", "schema:read@v1:/output/properties/result11"]);
        var exactEvidence = state.Construction!.Evidence!.DeepClone();
        var view = Assert.Single(PlanningCompactConstruction.ContractViews(state))!;
        Assert.True(JsonNode.DeepEquals(contract.InputSchema["properties"]!["target"], view["inputSchema"]!["properties"]!["target"]));
        Assert.NotNull(view["selectedOutputs"]);
        Assert.Equal(view["outputCount"]!.GetValue<int>(), view["outputs"]!.AsArray().Count);
        Assert.Contains(view["omittedOptionalInputs"]!.AsArray(), row => row!["pointer"]!.ToString() == "/input/properties/unrelated");
        var names = new List<string>();
        string? address = view["outputDirectory"]!.ToString();
        while (address is not null)
        {
            var page = PlanningCompactConstruction.LoadContractEvidence(state, address)!;
            names.AddRange(page["items"]!.AsArray().Select(port => port!["name"]!.ToString()));
            address = page["next"]?.ToString();
        }
        Assert.Equal(12, names.Distinct(StringComparer.Ordinal).Count());
        Assert.True(JsonNode.DeepEquals(exactEvidence, state.Construction!.Evidence));
        Assert.Equal(before, JsonSerializer.Serialize(contract, PlanningJsonContext.Default.PlanningCapability));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DraftReusesTheCompleteSelectedOutputAfterTheEvidenceWindowCloses(bool compact)
    {
        var (state, _) = await Ready();
        const string address = "schema:read@v1:/output/properties/result11";
        const string other = "schema:read@v1:/output/properties/result10";
        PlanningConstruction.LoadEvidence(state, [address, other]);
        state.Construction!.Evidence!.Clear();
        var context = PlanningCompactConstruction.Context(state);
        var contract = Assert.Single(context["operations"]!.AsArray())!.AsObject();
        if (compact) PlanningCompactConstruction.CompactProducerSchemaMetadata(contract, shareConstraints: true);
        bool Offered(string lookup)
        {
            var schema = PlanningCompactConstruction.DraftSchema(state);
            PlanningCompactConstruction.ConstrainDraftEvidence(state, context, schema);
            return schema["properties"]!["evidenceRequests"]!.ToJsonString().Contains(lookup, StringComparison.Ordinal);
        }
        Assert.False(Offered(address));
        var selected = contract["selectedOutputs"]!.AsArray().Single(row => row!["pointer"]!.ToString().EndsWith("/result11", StringComparison.Ordinal))!;
        selected["schema"]!["type"] = "integer";
        Assert.True(Offered(address));
        Assert.False(Offered(other));
        var step = state.Construction.Compact!.CurrentStep!;
        step.Prerequisites = [new() { EvidenceAddresses = [other] }];
        Assert.True(Offered(other));
        step.Prerequisites = null;
        var selectedOther = contract["selectedOutputs"]!.AsArray().Single(row => row!["pointer"]!.ToString().EndsWith("/result10", StringComparison.Ordinal))!;
        selectedOther["referenceClosure"] = new JsonObject { ["#/$defs/stale"] = new JsonObject() };
        Assert.True(Offered(other));
        if (contract["selectedOutputsSharedSchemaMetadata"]?["referenceClosure"] is not null) selectedOther.AsObject().Remove("referenceClosure");
        else selectedOther["referenceClosure"] = new JsonObject();
        Assert.False(Offered(other));
        contract["hash"] = new string('0', 64);
        Assert.True(Offered(other));
    }

    [Fact]
    public async Task CoherentEvidenceBatchRetainsEverySelectedInputBeforeTechnicalCheckpoint()
    {
        var (state, runtime) = await Ready();
        var capability = state.Discovery.Resolved[0];
        capability.InputSchema["properties"]!["mode"] = new JsonObject
            { ["type"] = "string", ["enum"] = new JsonArray("exact"), ["description"] = "Preserve every original observation." };
        var names = new[] { "target", "unrelated", "mode" };
        var addresses = names.Select(name => "schema:read@v1:/input/properties/" + name).ToArray();
        var original = JsonSerializer.Serialize(capability, PlanningJsonContext.Default.PlanningCapability);
        var baseline = PlanningConstruction.Hash(state.Plan);
        var drafts = 0;
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningConstruction.DraftPurpose, purpose);
            var context = HostContext(runtime, request); var view = context["operations"]![0]!;
            if (drafts++ == 0)
            {
                var response = DraftAction(context);
                response["evidenceRequests"] = new JsonArray(addresses.Select(address => (JsonNode?)JsonValue.Create(address)).ToArray());
                var wire = Wire(request, TestRuntime.WireEvidence(response, runtime.Checkpoints.Last().PendingCall!.EvidenceAddresses).AsObject());
                Assert.Empty(PlanningContractValidation.ValidateInstance(wire.Json!, request.StructuredOutputSchema!));
                return wire;
            }
            Assert.Equal(names.Order(StringComparer.Ordinal), view["editableInputs"]!.AsArray().Select(input => input!["name"]!.ToString()).Order(StringComparer.Ordinal));
            foreach (var name in names)
                Assert.True(JsonNode.DeepEquals(capability.InputSchema["properties"]![name], view["inputSchema"]!["properties"]![name]));
            return Wire(request, DraftAction(context, task: new() { Id = "read_exact", Kind = "operation", Operation = "read",
                Objective = "Read the exact authorized record.", Inputs = [new("target", new() { Kind = "string", Text = "EXACT" }),
                    new("unrelated", new() { Kind = "string", Text = "original" }), new("mode", new() { Kind = "string", Text = "exact" })] }));
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics); Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        Assert.Empty(state.Construction!.Checkpoints);
        for (var count = 0; count < 4 && state.Construction!.Checkpoints.Count == 0; count++) state = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics); Assert.Single(state.Construction!.Checkpoints);
        Assert.Equal(2, drafts); Assert.Equal(0, state.ReplanAttempts);
        Assert.Equal(original, JsonSerializer.Serialize(state.Discovery.Resolved[0], PlanningJsonContext.Default.PlanningCapability));
        Assert.Equal(names, Assert.Single(state.Plan!.Root.Tasks).Inputs.Select(input => input.Name));
    }

    [Fact]
    public async Task InitialOutputNavigationRetainsExactDirectoryAndSelectedSchemas()
    {
        var (state, _) = await Ready();

        var original = JsonSerializer.Serialize(state.Discovery.Resolved[0], PlanningJsonContext.Default.PlanningCapability);
        state.Construction!.Compact!.CurrentStep!.SchemaPointers.Add("schema:read@v1:/output/properties/result11");
        Assert.Null(state.Construction!.Evidence);
        var view = Assert.Single(PlanningCompactConstruction.ContractViews(state))!;
        Assert.Equal(view["outputCount"]!.GetValue<int>(), view["outputs"]!.AsArray().Count);
        Assert.Equal(12, view["outputCount"]!.GetValue<int>());
        Assert.Equal("/output/properties/result11", Assert.Single(view["selectedOutputs"]!.AsArray())!["pointer"]!.ToString());
        Assert.NotEmpty(view["omittedOptionalInputs"]!.AsArray());
        var names = new List<string>();
        string? address = view["outputDirectory"]!.ToString();
        while (address is not null)
        {
            var page = PlanningCompactConstruction.LoadContractEvidence(state, address)!;
            names.AddRange(page["items"]!.AsArray().Select(port => port!["name"]!.ToString()));
            address = page["next"]?.ToString();
        }
        Assert.Equal(Enumerable.Range(0, 12).Select(index => "result" + index).Order(StringComparer.Ordinal), names);
        Assert.Null(state.Construction!.Evidence);
        Assert.Equal(original, JsonSerializer.Serialize(state.Discovery.Resolved[0], PlanningJsonContext.Default.PlanningCapability));
        {
            var empty = PlannerFixture.Clone(state);
            empty.Construction!.Compact!.CurrentStep!.SchemaPointers.Clear();
            empty.Discovery.Resolved[0].OutputSchema["properties"]!.AsObject().Clear();
            var emptyView = Assert.Single(PlanningCompactConstruction.ContractViews(empty))!;
            Assert.Equal(0, emptyView["outputCount"]!.GetValue<int>());
            Assert.Empty(emptyView["outputs"]!.AsArray());
        }
    }

    [Fact]
    public async Task TypedCorrectionEvidenceUsesCapturedPresentationCardinality()
    {
        var (state, _) = await Ready();

        var authority = PlannerFixture.Clone(state);
        authority.Plan = new() { Root = new() { Tasks = [new() { Id = "read_exact", Kind = "operation",
            Objective = "Read the exact authorized record.", Operation = "read",
            Inputs = [new("target", new() { Kind = "string", Text = "EXACT" })] }] } };
        authority.Catalog!.Capabilities.Add(authority.Discovery.Resolved[0]);
        authority.EditablePaths = ["/tasks/read_exact/inputs/target"];
        authority.RevisionScope = ["/tasks/read_exact/inputs/target"];
        var request = PlanningConstruction.RepairRequest(state, authority);
        Assert.True(PlanningRepairPatch.Issued(request.StructuredOutputSchema!.AsObject()));
        var response = new JsonObject { ["patch"] = null, ["discoveryRequests"] = null,
            ["clarifications"] = null, ["reselectStep"] = null,
            ["evidenceRequests"] = new JsonArray("schema:read@v1:/input/properties/target") };
        Assert.Empty(PlanningContractValidation.ValidateInstance(response, request.StructuredOutputSchema));
        Assert.Equal(8, request.StructuredOutputSchema!["properties"]!["evidenceRequests"]!["anyOf"]!.AsArray().Single(branch => branch?["type"]?.ToString() == "array")!["maxItems"]!.GetValue<int>());
        for (var index = 0; index < 8; index++) response["evidenceRequests"]!.AsArray().Add("schema:read@v1:/input/properties/target");
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(response, request.StructuredOutputSchema));
    }


    [Fact]
    public async Task SavedGenerationRequestReplaysItsCapturedPresentationBeforeExpandingEvidence()
    {
        var (state, runtime) = await Ready();
        runtime.Respond = (_, _) => throw new OperationCanceledException();
        _ = await Advance(state, runtime);
        var saved = PlannerFixture.Clone(runtime.Checkpoints.Last(checkpoint =>
            checkpoint.Status == PlanningStatus.Generating && checkpoint.PendingCall?.Purpose == PlanningConstruction.DraftPurpose));
        var issued = saved.PendingCall!.Request;
        var exact = JsonSerializer.Serialize(issued, PlanningJsonContext.Default.LLMRequest);
        var calls = saved.ModelCalls;
        var baseline = PlanningConstruction.Hash(saved.Plan);
        runtime.Respond = (request, _) =>
        {
            Assert.Equal(exact, JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
            return Wire(request, DraftAction(Context(request), evidence: "schema:read@v1:/input/properties/target"));
        };
        var resumed = await Advance(saved, runtime);
        Assert.Equal(calls, resumed.ModelCalls);
        Assert.Equal(0, resumed.ReplanAttempts);
        Assert.Equal(baseline, PlanningConstruction.Hash(resumed.Plan));
        Assert.Null(resumed.PendingCall);
        Assert.Contains("schema:read@v1:/input/properties/target", resumed.Construction!.Compact!.CurrentStep!.SchemaPointers);
        Assert.NotNull(resumed.Construction!.Evidence!["schema:read@v1:/input/properties/target"]);
    }

    [Fact]
    public async Task OpaqueResultGuidancePreservesTheAcceptedProducersBooleanAndVerifiedBinding()
    {
        var state = await ThreeProducerState();
        state.Phase = PlanningCompactConstruction.ImplementationPurpose;
        state.Construction!.Compact!.CurrentStep = null;
        state.Discovery.Resolved[0].OutputSchema.Clear();
        var context = PlanningCompactConstruction.ImplementationContext(state);
        var choices = PlanningCompactConstruction.ImplementationDecision(state, context).Bindings[("/root", 0)].Direct;
        foreach (var task in state.Plan!.Root.Tasks)
        {
            var row = Assert.Single(context["interfaces"]!.AsArray(), item => item?["task"]?.ToString() == task.Id)!;
            Assert.True(row["wholeResult"]!.GetValue<bool>());
            Assert.Contains("port=null", row["opaqueResultBinding"]!.ToString(), StringComparison.Ordinal);
            Assert.Contains(new PlanningCompactConstruction.BindingChoice("output", task.Id, null), choices);
            Assert.DoesNotContain(new PlanningCompactConstruction.BindingChoice("output", task.Id, "result0"), choices);
        }
    }

    private static async Task<PlanningSession> ThreeProducerState(string? difference = null)
    {
        var (state, _) = await Ready();
        state.Catalog!.Capabilities.Add(state.Discovery.Resolved[0]);
        state.Catalog.AllowedStepTypes.Add("set");
        var values = new[] { "EXACT", "SECOND", "THIRD" };
        state.Plan = new() { Root = new() { Tasks = values.Select((value, index) => new PlanTask
        {
            Id = "producer_" + index, Kind = "operation", Operation = "read", Objective = "Read the exact authorized original " + value + ".",
            Inputs = [new("target", new() { Kind = "string", Text = value })]
        }).ToList() } };
        if (difference == "selectedInputs") state.Plan.Root.Tasks[1].Inputs.Add(new("unrelated", new() { Kind = "string", Text = "SECONDDETAILS" }));
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Kind = "value"; step.OperationIds.Clear(); step.BaseHash = PlanningConstruction.Hash(state.Plan);
        step.InputTaskIds = state.Plan.Root.Tasks.Select(task => task.Id).ToList();
        step.Inputs = state.Plan.Root.Tasks.Select((task, index) => new TaskValue
            { Kind = "output", Source = task.Id, Port = difference == "selectedOutputs" && index == 1 ? "result1" : "result0" }).ToList();
        return state;
    }

    private static IEnumerable<JsonObject> ProducerContracts(JsonObject context) => (context["interfaces"] as JsonArray ?? [])
        .SelectMany(row => (row?["producers"] as JsonArray ?? []).OfType<JsonObject>()).Select(producer => producer["contract"]!.AsObject());

    private static JsonObject RestoreProducerContracts(JsonObject context)
    {
        var restored = context.DeepClone().AsObject();
        var original = ProducerContracts(context).ToArray();
        var copies = ProducerContracts(restored).ToArray();
        for (var index = 0; index < original.Length; index++)
        {
            var expanded = Expand(original[index], new HashSet<string>(StringComparer.Ordinal));
            copies[index].Clear();
            foreach (var (name, value) in expanded) copies[index][name] = value?.DeepClone();
        }
        return restored;

        JsonObject Expand(JsonObject contract, HashSet<string> seen)
        {
            var copy = contract.DeepClone().AsObject();
            if (contract["sharedContractMetadata"] is not JsonObject shared) return copy;
            var pointer = shared["detailsPointer"]!.ToString();
            Assert.True(seen.Add(pointer), "Contract-sharing pointers must be acyclic.");
            var source = Expand(PlanningSchemaReferences.Read(context, pointer)!.AsObject(), seen);
            foreach (var field in shared["fields"]!.AsArray().Select(field => field!.ToString()))
            {
                Assert.Null(copy[field]);
                copy[field] = source[field]!.DeepClone();
            }
            copy.Remove("sharedContractMetadata");
            return copy;
        }
    }

    [Fact]
    public async Task SingleToolBindingAcceptsOnlyTheSelectedProducerPort()
    {
        var (state, _) = await Ready();
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        state.Plan = new() { Root = new() { Tasks = [new() { Id = "producer", Kind = "value",
            Outputs = [new("key", new() { Kind = "string", Text = "EXACT" })] }] } };
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Inputs = [new() { Kind = "output", Source = "producer", Port = "key" }];
        step.InputTaskIds = ["producer"];
        step.BaseHash = state.Construction.IssuedBaseHash = PlanningConstruction.Hash(state.Plan);
        var schema = PlanningCompactConstruction.DraftSchema(state, out _, bindingOnly: true);
        var action = JsonNode.Parse("""{"extension":{"objective":"Read requested key","arguments":[{"name":"target","value":{"kind":"output","source":"producer","port":"key"}}]},"evidenceRequests":null,"reselectStep":null,"clarifications":null,"rollbackTask":null,"rollbackReason":null}""")!;
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(action, schema));
        var composed = action.DeepClone();
        composed["extension"]!["arguments"]![0]!["value"] = JsonNode.Parse(
            """{"kind":"string_operation","text":"concat","items":[{"kind":"string","text":"ID"},{"kind":"output","source":"producer","port":"key"}]}""");
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(composed, schema));
        action["extension"]!["arguments"]![0]!["value"]!["port"] = "other";
        Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(action, schema));
    }

    [Fact]
    public async Task DiscoveryPagesOptionalFieldsWithoutChangingTheContractOrLosingPortAccess()
    {
        var (state, _) = await Ready();
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        var step = state.Construction!.Compact!.CurrentStep!;
        step.OperationIds.Clear();
        step.Kind = null;
        step.DiscoveryComplete = false;
        state.Phase = PlanningCompactConstruction.DiscoveryPurpose;
        var input = state.Discovery.Resolved[0].InputSchema["properties"]!;
        for (var i = 0; i < 10; i++) input["option" + i] = new JsonObject { ["type"] = "integer" };
        const string address = "contract:read@v1";
        var original = PlanningCompactConstruction.LoadContractEvidence(state, address, recordSchemaSelection: false)!;
        state.Construction.Evidence = new JsonObject { [address] = original.DeepClone() };
        var trace = new PlanningCompactConstruction.ContributionTrace();
        var discovery = PlanningCompactConstruction.OfferContribution(state,
            () => PlanningCompactConstruction.DiscoveryRequest(state), PlanningCompactConstruction.DiscoveryPurpose, trace);
        Assert.Equal("bind_inspected_operation", trace.Reason);
        Assert.Contains("binding", discovery.StructuredOutputSchema!.ToJsonString());
        Assert.DoesNotContain("groupId", discovery.StructuredOutputSchema!.ToJsonString());
        var menu = discovery.StructuredOutputSchema!["properties"]!["binding"]!;
        Assert.Empty(PlanningContractValidation.ValidateInstance(JsonNode.Parse(
            """{"kind":"operation","operationIds":["read"]}"""), menu));
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(JsonNode.Parse(
            """{"kind":"operation","operationIds":["read"],"groupId":"invented"}"""), menu));
        var page = Context(discovery)["evidence"]![address]!;
        Assert.Equal(8, page["optionalPointers"]!.AsArray().Count);
        Assert.Equal(2, page["outputs"]!.AsArray().Count);
        Assert.Equal(original["description"]!.ToString(), page["description"]!.ToString());
        var directory = page["inputDirectory"]!.ToString();
        Assert.Contains(directory, discovery.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        var first = PlanningCompactConstruction.LoadContractEvidence(state, directory, recordSchemaSelection: false)!;
        var next = PlanningCompactConstruction.LoadContractEvidence(state, first["next"]!.ToString(), recordSchemaSelection: false)!;
        Assert.Contains("option9", next.ToJsonString(), StringComparison.Ordinal);
        var ports = PlanningCompactConstruction.LoadContractEvidence(state, page["nextPorts"]!.ToString(), recordSchemaSelection: false)!;
        Assert.Contains("result2", ports.ToJsonString(), StringComparison.Ordinal);
        Assert.True(JsonNode.DeepEquals(original, state.Construction.Evidence[address]));
    }

    [Fact]
    public async Task BoundArgumentFollowupIsStableWhenEvidenceUsageIsJournaled()
    {
        var (state, _) = await Ready();
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        state.Requirements!.Inputs = [new() { Name = "account", Type = new() { Kind = "string" } }];
        state.Phase = PlanningConstruction.DraftPurpose;
        var before = PlanningConstruction.DraftRequest(state, false);
        Assert.Contains("arguments", before.StructuredOutputSchema!.ToJsonString());
        Assert.Equal("account", Context(before)["callerInputs"]![0]!["name"]!.ToString());
        state.RequestMeasurements = [];
        state.StrategyAttempts = [];
        for (var index = 0; index < 3; index++)
        {
            var id = new string('a', 150) + index;
            state.StrategyAttempts.Add(new() { ["requestId"] = id, ["blockId"] = state.Construction!.Compact!.CurrentBlockId,
                ["phase"] = PlanningConstruction.DraftPurpose,
                ["strategy"] = new JsonObject { ["action"] = new JsonObject { ["evidenceRequests"] = new JsonArray("page:interfaces:" + index) } } });
            state.RequestMeasurements.Add(new() { RequestId = id, Admission = "admitted", Result = "complete", DurationMilliseconds = 20,
                Transitions = [new(index, "new_evidence", 1, 0, 0, 0) { Signals = ["evidence_consultation"] }] });
        }
        state.ModelCalls = 3;
        var progress = new JsonObject();
        PlanningCompactConstruction.AddEvidenceStall(state, progress);
        Assert.Equal(3, progress["stalledEvidence"]!["consecutiveReadCalls"]!.GetValue<int>());
        var after = PlanningConstruction.DraftRequest(state, false);
        Assert.Equal(before.Prompt, after.Prompt);
        Assert.True(JsonNode.DeepEquals(before.StructuredOutputSchema, after.StructuredOutputSchema));
        Assert.Equal(3, state.RequestMeasurements.Count);
    }

    [Fact]
    public async Task InitialToolDecisionPinsTheOperationAndRejectsInventedArgumentsAndProducers()
    {
        var (state, _) = await Ready();
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        state.Construction!.IssuedBaseHash = PlanningConstruction.Hash(state.Plan);
        PlanningConstruction.LoadEvidence(state, ["schema:read@v1:/input/properties/target"]);
        var draft = PlanningConstruction.DraftRequest(state, false);
        var schema = draft.StructuredOutputSchema!;
        Assert.Empty(PlanningContractValidation.ValidateSchema(schema, true));
        Assert.Contains("arguments", schema.ToJsonString());
        var decision = JsonNode.Parse("""{"extension":{"objective":"Read EXACT","arguments":[{"name":"target","value":{"kind":"string","text":"EXACT"}}]},"evidenceRequests":null,"reselectStep":null,"clarifications":null}""")!;
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(decision, schema));
        var empty = decision.DeepClone();
        empty["extension"]!["objective"] = "";
        Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(empty, schema));
        Assert.DoesNotContain("continueInScope", draft.Prompt);
        var expanded = PlanningConstruction.NormalizeDraftResponse(state, decision, draft);
        var action = expanded["extension"]!["tasks"]![0]!;
        Assert.Equal("read", action["operation"]!.ToString());
        Assert.Equal("EXACT", action["inputs"]![0]!["value"]!["text"]!.ToString());
        var argument = decision["extension"]!["arguments"]![0]!;
        argument["value"] = JsonNode.Parse("""{"kind":"input","source":"invented"}""");
        Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(decision, schema));
        argument["value"] = JsonNode.Parse("""{"kind":"output","source":"future","port":"amount"}""");
        Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(decision, schema));
        state.Discovery.Resolved[0].Description += " changed";
        Assert.Throws<PlanningConflictException>(() => PlanningConstruction.NormalizeDraftResponse(state, decision, draft));
    }

    // Reconstruct the five measured complete request footprints with
    // synthetic fields. Neither original prompts nor model responses are used.
    [Theory]
    [InlineData(17763, 5131, 6177, 6000)]
    [InlineData(24508, 11731, 8426, 7999)]
    [InlineData(23829, 13658, 8199, 7999)]
    [InlineData(17471, 6348, 6080, 6000)]
    [InlineData(37391, 17839, 12720, 7999)]
    public void CompleteRefusedFootprintRemainsOverItsCapturedCeiling(int bytes, int schemaBytes, int estimate, int limit)
    {
        var schema = PlanningSchemas.Object(("field", PlanningSchemas.String()));
        schema["description"] = "";
        schema["description"] = new string('s', schemaBytes - schema.ToJsonString().Length);
        var request = new LLMRequest { Prompt = "", StructuredOutputSchema = schema };
        request.Prompt = new string('p', bytes - JsonSerializer.SerializeToUtf8Bytes(request, PlanningJsonContext.Default.LLMRequest).Length);
        Assert.Equal(bytes, JsonSerializer.SerializeToUtf8Bytes(request, PlanningJsonContext.Default.LLMRequest).Length);
        Assert.Equal(estimate, ModelRequestAdmission.EstimateTokens(request));
        Assert.True(estimate > limit);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NominatedPublicNameDoesNotForceReturnWhileBindingArguments(bool withEvidence)
    {
        var (state, _) = await Ready();
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        state.Requirements!.Outputs = [new() { Name = "delivery", Type = new() { Kind = "string" }, Required = true }];
        state.Construction!.Compact!.CurrentStep!.OutputNames = ["delivery"];
        state.Construction.IssuedBaseHash = PlanningConstruction.Hash(state.Plan);
        if (withEvidence) PlanningConstruction.LoadEvidence(state, ["schema:read@v1:/input/properties/target"]);
        var draft = PlanningConstruction.DraftRequest(state, false);
        var schema = draft.StructuredOutputSchema!;
        var wire = PlanningModelCalls.PrepareRequest(state, PlanningConstruction.DraftPurpose, draft.Prompt, schema.AsObject());
        var size = ModelRequestAdmission.EstimateTokens(wire);
        TestContext.Current.TestOutputHelper!.WriteLine($"BIND evidence={withEvidence} input={size}");
        Assert.Empty(PlanningContractValidation.ValidateSchema(schema, true));
        Assert.Contains("arguments", schema.ToJsonString());
        Assert.DoesNotContain("closeScopes", schema.ToJsonString());
        Assert.InRange(size, 1, 7999);
        var action = JsonNode.Parse("""{"extension":{"objective":"Read EXACT","arguments":[]},"evidenceRequests":null,"reselectStep":null,"clarifications":null}""")!;
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(action, schema));
        var expanded = PlanningConstruction.NormalizeDraftResponse(state, action, draft)["extension"]!;
        Assert.False(expanded["completeBlock"]!.GetValue<bool>());
        Assert.Null(expanded["outputs"]);
        Assert.Null(state.Plan);
        Assert.Equal("delivery", Assert.Single(state.Requirements.Outputs).Name);
        Assert.Equal("read", expanded["tasks"]![0]!["operation"]!.ToString());
    }

    [Fact]
    public async Task MultipleRepairArgumentsInheritOnlyTheExactOriginalSchemaMetadata()
    {
        var (state, _) = await Ready();
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        state.Plan = new TaskPlan();
        state.Plan.Root.Tasks.Add(new()
        {
            Id = "observation", Kind = "operation", Operation = "read",
            Inputs = [new("target", new() { Kind = "string", Text = "A" }),
                new("unrelated", new() { Kind = "string", Text = "B" })]
        });
        var selection = new PlanningRepairContext.Selection(new(state.Plan), ["observation"], ["observation"], ["/root"], []);
        var compact = Assert.Single(PlanningCompactConstruction.RepairContractEvidence(state, selection))!.AsObject();
        Assert.Equal(2, compact["selectedInputs"]!.AsArray().Count);
        foreach (var view in compact["selectedInputs"]!.AsArray().OfType<JsonObject>())
        {
            var restored = view.DeepClone().AsObject();
            foreach (var key in new[] { "id", "version", "hash" }) restored[key] = compact[key]!.DeepClone();
            if (compact["selectedSchemaView"] is { } instruction) restored["view"] = instruction.DeepClone();
            foreach (var pair in compact["selectedInputsSharedSchemaMetadata"]!.AsObject())
                restored[pair.Key] = pair.Value!.DeepClone();
            var original = PlanningCompactConstruction.LoadContractEvidence(state, "schema:read@v1:" + view["pointer"], false);
            Assert.True(JsonNode.DeepEquals(original, restored));
        }
    }

    [Fact]
    public void FlatInputDirectoryMustCoverTheExactEditableMappingOnce()
    {
        var view = JsonNode.Parse("""
            {"inputSchema":{"properties":{"a":{},"b":{}},"required":["b"]},"editableInputs":[
             {"name":"a","pointer":"/input/properties/a","required":false},
             {"name":"b","pointer":"/input/properties/b","required":true}]}
            """)!.AsObject();
        Assert.True(PlanningCompactConstruction.FlatInputDirectory(view));
        var input = view["editableInputs"]![1]!;
        input["required"] = false;
        Assert.False(PlanningCompactConstruction.FlatInputDirectory(view));
        input["required"] = true;
        input["pointer"] = "/input/properties/b/properties/nested";
        Assert.False(PlanningCompactConstruction.FlatInputDirectory(view));
        view["editableInputs"]![1] = view["editableInputs"]![0]!.DeepClone();
        Assert.False(PlanningCompactConstruction.FlatInputDirectory(view));
    }

    [Fact]
    public async Task DiscoveryCanPageLongUnboundDescriptionsWithoutChangingTheBoundDraft()
    {
        var (state, _) = await Ready();
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        var step = state.Construction!.Compact!.CurrentStep!;
        step.OperationIds.Clear();
        step.Kind = null;
        step.DiscoveryComplete = false;
        state.Phase = PlanningCompactConstruction.DiscoveryPurpose;
        var capability = state.Discovery.Resolved.Single();
        capability.Description += new string('z', 10500) + " Never include archived values.";
        const string address = "contract:read@v1";
        const string description = "description:read@v1:0";
        var original = PlanningCompactConstruction.LoadContractEvidence(state, address, false)!;
        state.Construction.Evidence = new JsonObject { [address] = original.DeepClone() };
        var request = PlanningCompactConstruction.DiscoveryRequest(state);
        var wire = PlanningModelCalls.PrepareRequest(state, state.Phase, request.Prompt, request.StructuredOutputSchema!.AsObject());
        var view = Context(request)["evidence"]![address]!;
        TestContext.Current.TestOutputHelper!.WriteLine($"PAGED input={ModelRequestAdmission.EstimateTokens(wire)}");
        Assert.InRange(ModelRequestAdmission.EstimateTokens(wire), 1, 6000);
        Assert.False(view["descriptionComplete"]!.GetValue<bool>());
        Assert.Equal(description, view["descriptionEvidence"]!.ToString());
        Assert.Contains(description, request.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        Assert.True(JsonNode.DeepEquals(original, state.Construction.Evidence[address]));
        Assert.True(JsonNode.DeepEquals(original["inputSchema"], view["inputSchema"]));
        Assert.NotNull(PlanningCompactConstruction.LoadContractEvidence(state, description, false)!["next"]);
        step.Kind = "operation";
        step.OperationIds.Add(capability.Id);
        step.DiscoveryComplete = true;
        state.Phase = PlanningConstruction.DraftPurpose;
        Assert.Equal(capability.Description, PlanningCompactConstruction.Context(state)["operations"]![0]!["description"]!.ToString());
    }

    [Fact]
    public async Task ASecondContractInspectionPreservesConstraintsWithoutDuplicateInputMetadata()
    {
        var (state, _) = await Ready();
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        var step = state.Construction!.Compact!.CurrentStep!;
        step.OperationIds.Clear();
        step.Kind = null;
        step.DiscoveryComplete = false;
        state.Phase = PlanningCompactConstruction.DiscoveryPurpose;
        var first = state.Discovery.Resolved.Single();
        for (var index = 0; index < 8; index++)
            first.InputSchema["properties"]!["optional_field_" + index] = new JsonObject { ["type"] = "integer" };
        const string address = "contract:read@v1";
        var original = PlanningCompactConstruction.LoadContractEvidence(state, address, recordSchemaSelection: false)!;
        state.Construction.Evidence = new JsonObject { [address] = original.DeepClone() };
        var request = PlanningCompactConstruction.DiscoveryRequest(state);
        var wire = PlanningModelCalls.PrepareRequest(state, state.Phase, request.Prompt, request.StructuredOutputSchema!.AsObject());
        var size = ModelRequestAdmission.EstimateTokens(wire);
        TestContext.Current.TestOutputHelper!.WriteLine($"DISCOVERY input={size}");
        var view = Context(request)["evidence"]![address]!;
        Assert.True(JsonNode.DeepEquals(original["inputSchema"], view["inputSchema"]));
        Assert.Equal(first.Description, view["description"]!.ToString());
        Assert.Null(view["editableInputs"]);
        Assert.True(JsonNode.DeepEquals(original, state.Construction.Evidence[address]));
        Assert.InRange(size, 1, 6000);
    }

    private static async Task<(PlanningSession State, TestRuntime Runtime)> Ready()
    {
        var runtime = new TestRuntime { Respond = (request, _) =>
        {
            var source = Context(request)["sources"]![0]!;
            return Wire(request, new() { ["evidenceRequests"] = null, ["clarifications"] = null, ["clauses"] = new JsonArray(new JsonObject { ["text"] = source["text"]!.ToString(), ["kind"] = "requirement", ["inputs"] = new JsonArray(), ["outputs"] = new JsonArray() }) });
        } };
        var state = await Advance(PlannerFixture.Capture(new() { Request = new() { TenantId = "contract-evidence-flow",
            Prompt = "Read the caller-authorized record EXACT, then expose its observed result0 as public output result.",
            Options = new JsonObject { ["automatic_correction"] = true } } }), runtime);
        Assert.Empty(state.Diagnostics);
        var capability = new PlanningCapability
        {
            Id = "read", Version = "v1", Kind = "tool", StepType = "mcp.call", Server = "source", Method = "read", EffectKind = "read",
            Description = "Read only authorized original records. " + new string('x', 2100) + " If target is supplied, read that exact record without replacing missing observations.",
            InputSchema = new() { ["type"] = "object", ["properties"] = new JsonObject
                { ["target"] = new JsonObject { ["type"] = "string", ["pattern"] = "^[A-Z]+$", ["description"] = "Optional exact authorized record identity." },
                  ["unrelated"] = new JsonObject { ["type"] = "string" } }, ["additionalProperties"] = false },
            OutputSchema = new() { ["type"] = "object", ["properties"] = new JsonObject(), ["additionalProperties"] = false }
        };
        for (var i = 0; i < 12; i++) capability.OutputSchema["properties"]!["result" + i] = new JsonObject { ["type"] = "string" };
        state.Catalog = new() { AllowedStepTypes = ["mcp.call"] };
        state.Discovery.Resolved = [capability];
        PlanningCompactConstruction.SelectBlock(state, new JsonObject
        {
            ["objective"] = state.Request.Prompt, ["requirementIds"] = new JsonArray("req_0"),
            ["informationNeeds"] = new JsonArray(), ["expectedResults"] = new JsonArray("The observed result0 is available for the required public result."),
            ["dependencies"] = new JsonArray(), ["successCriteria"] = new JsonArray("Preserve all original constraints and exact result meaning.")
        });
        state.Construction!.Compact!.CurrentStep = new() { BlockId = state.Construction!.Compact!.CurrentBlockId, Id = "s1", Scope = "/root", Kind = "operation",
            Objective = state.Request.Prompt, OperationIds = ["read"], RequirementIds = ["req_0"],
            BaseHash = PlanningConstruction.Hash(state.Plan), DiscoveryComplete = true };
        return (state, runtime);
    }
    private static LLMRequest UnfittedDraft(PlanningSession state, bool correction)
    {
        // Structural control before target packing; this payload was never issued.
        var context = PlanningCompactConstruction.Context(state);
        var schema = PlanningCompactConstruction.DraftSchema(state);
        PlanningCompactConstruction.ConstrainDraftEvidence(state, context, schema);
        var ordinary = PlanningConstruction.DraftRequest(state, correction);
        var instructions = ordinary.Prompt[..ordinary.Prompt.LastIndexOf('\n')];
        return PlanningCompactConstruction.Request(instructions,
            PlanningCompactConstruction.CompactSelectedProducerContractMetadata(context), schema,
            correction ? "replan" : PlanningConstruction.DraftPurpose);
    }
    private static JsonObject HostContext(TestRuntime runtime, LLMRequest request) => Context(
        PlanningModelCalls.CanonicalEvidenceRequest(runtime.Checkpoints.Last(checkpoint => checkpoint.PendingCall?.Id == request.ClientRequestId).PendingCall!));
    private static JsonObject HostSchema(LLMRequest request, PlanningEvidenceAddresses? addresses)
    {
        var schema = PlanningModelCalls.CanonicalEvidenceRequest(new()
            { Id = request.ClientRequestId!, Purpose = PlanningConstruction.DraftPurpose, Request = request, EvidenceAddresses = addresses }).StructuredOutputSchema!.AsObject();
        return schema["$defs"] is JsonObject ? PlanningSchemas.Compact(schema, preserveDescriptions: true) : schema;
    }
    private static JsonObject DraftAction(JsonObject context, string? evidence = null, PlanTask? task = null) => new()
    {
        ["baseHash"] = context["baseHash"]!.ToString(), ["requirements"] = null, ["commitments"] = null,
        ["extension"] = task is null ? null : JsonSerializer.SerializeToNode(new PlanningConstructionExtension
            { CompleteBlock = false, Tasks = [task], RequirementIds = ["req_0"], ContinueInScope = "/root" }, PlanningJsonContext.Default.PlanningConstructionExtension),
        ["evidenceRequests"] = evidence is null ? null : new JsonArray(evidence), ["discoveryRequests"] = null,
        ["clarifications"] = null, ["rollbackTask"] = null, ["rollbackReason"] = null, ["reselectStep"] = null
    };
    private static JsonObject Review(string? evidence = null) => new()
    {
        ["decision"] = evidence is null
            ? new JsonObject { ["verdict"] = "ok", ["reason"] = "The exact original read and its selected data perform this fragment's obligation." }
            : new JsonObject { ["verdict"] = "needs_context", ["reason"] = "The exact original evidence is necessary.", ["contextRequests"] = new JsonArray(evidence) }
    };
    private static JsonObject Context(LLMRequest request) => JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!.AsObject();
    private static LLMResponse Wire(LLMRequest request, JsonObject response)
    {
        var transported = PlanningCorpus.Transport(response, request.StructuredOutputSchema!.AsObject(), request.StructuredOutputSchema.AsObject());
        Assert.NotNull(transported);
        return new() { Json = transported, Text = transported.ToJsonString() };
    }
    private static Task<PlanningSession> Advance(PlanningSession state, TestRuntime runtime) =>
        new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
}
