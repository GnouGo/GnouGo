using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Planning.Examples;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class CompactDiscoveryStepPresentationTests
{
    [Fact]
    public void DiscoveryPrioritizesDirectoriesForTheMostRecentDescriptionsWithinTheSamePageAllowance()
    {
        var state = State();
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        var evidence = state.Construction!.Evidence = new JsonObject();
        var pages = new SortedDictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < 6; i++)
        {
            var description = $"description:op_{i}@v1:0";
            var page = new JsonObject { ["offset"] = i, ["items"] = new JsonArray(new JsonObject
                { ["id"] = "op_" + i, ["version"] = "v1", ["descriptionEvidence"] = description }) };
            var key = "page:operations:" + PlanningGraphCompiler.Fingerprint(page.ToJsonString()) + ":" + i;
            evidence[key] = page;
            pages.Add(key, description);
        }
        foreach (var description in pages.Values) evidence[description] = new JsonObject { ["text"] = "Inspected" };
        evidence["task:recent"] = new JsonObject { ["id"] = "recent" };
        var snapshot = evidence.DeepClone();
        var context = PlanningRepairPatch.RequestContext(PlanningCompactConstruction.DiscoveryRequest(state));
        var shown = context["retainedEvidence"]!["values"]!.AsObject();
        Assert.Equal(pages.Keys.Reverse().Take(4), shown.Select(entry => entry.Key));
        Assert.True(JsonNode.DeepEquals(snapshot, evidence));
        Assert.Null(state.Construction.RetainedEvidencePage);
    }

    [Fact]
    public void DiscoveryPresentsSmallRetainedOperationDirectoriesWithoutRepeatingTheirReads()
    {
        var state = State();
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        var evidence = state.Construction!.Evidence = new JsonObject();
        for (var i = 0; i < 3; i++)
        {
            var page = new JsonObject { ["offset"] = i, ["items"] = new JsonArray(new JsonObject { ["id"] = "op_" + i }) };
            evidence["page:operations:" + PlanningGraphCompiler.Fingerprint(page.ToJsonString()) + ":" + i] = page;
        }
        evidence["page:operations:stale:3"] = new JsonObject { ["offset"] = 3, ["items"] = new JsonArray() };
        for (var i = 0; i < 7; i++) evidence["task:other_" + i] = new JsonObject { ["id"] = "other_" + i };
        var snapshot = evidence.DeepClone();
        var request = PlanningCompactConstruction.DiscoveryRequest(state);
        var context = PlanningRepairPatch.RequestContext(request);
        var offered = PlanningModelCalls.OfferedEvidence(request.StructuredOutputSchema!);
        var retained = context["retainedEvidence"]!;
        foreach (var item in retained["items"]!.AsArray().SelectMany(group => group!["items"]!.AsArray()))
        {
            var address = item!["original"]!.ToString();
            if (evidence.Take(3).Any(entry => entry.Key == address))
            {
                Assert.True(JsonNode.DeepEquals(evidence[address], retained["values"]?[address]));
                Assert.DoesNotContain(item["evidence"]!.ToString(), offered);
            }
            else
            {
                Assert.Null(retained["values"]?[address]);
                Assert.Contains(item["evidence"]!.ToString(), offered);
            }
        }
        Assert.True(JsonNode.DeepEquals(snapshot, evidence));
        Assert.Null(state.Construction.RetainedEvidencePage);
    }

    [Fact]
    public void OnlyTheNamedCheckpointPrerequisiteReceivesAutomaticContinuation()
    {
        const string first = "page:checkpoint-fragment:0:0";
        var state = State();
        Assert.False(PlanningCompactConstruction.RequestedCheckpointChain(state, first));
        state.Construction!.Compact!.CurrentStep!.Prerequisites = [new() { Need = "Inspect the original accepted contribution.", EvidenceAddresses = [first] }];
        Assert.True(PlanningCompactConstruction.RequestedCheckpointChain(state, first));
        Assert.False(PlanningCompactConstruction.RequestedCheckpointChain(state, "page:checkpoint-fragment:1:0"));
        Assert.False(PlanningCompactConstruction.RequestedCheckpointChain(state, "task:unrelated"));
    }

    [Theory]
    [InlineData(121)]
    [InlineData(306)]
    [InlineData(391)]
    [InlineData(7919)]
    public void RecoveredHistoryGrantsOnlyTheIssuedBytesInTheirOwningStep(int seed)
    {
        var random = new Random(seed);
        for (var sample = 0; sample < 16; sample++)
        {
            var state = State();
            var step = state.Construction!.Compact!.CurrentStep!;
            var originals = state.Construction.Evidence = new JsonObject();
            var count = random.Next(24, 55);
            for (var i = 0; i < count; i++)
                originals["original:1:task_" + i] = new JsonObject { ["contextRole"] = "invalidated_original",
                    ["id"] = "task_" + i, ["value"] = random.Next() };
            var page = PlanningCompactConstruction.DiscoveryContext(state);
            var groups = page["retainedEvidence"]!["items"]!.AsArray();
            var entries = groups[random.Next(groups.Count)]!["items"]!.AsArray();
            var entry = entries[random.Next(entries.Count)]!;
            var address = entry["evidence"]!.ToString();
            var key = entry["original"]!.ToString();
            Assert.Equal("invalidated_original", entry["status"]!.ToString());
            var restored = PlannerFixture.Clone(state);
            Assert.True(PlanningCompactConstruction.SelectHistoryPage(restored, [address], PlanningCompactConstruction.DiscoveryPurpose));
            Assert.True(JsonNode.DeepEquals(originals[key], PlanningCompactConstruction.DiscoveryContext(restored)["retainedEvidence"]!["values"]![key]),
                $"seed={seed}, sample={sample}, original={key}");
            Assert.Equal(PlanningConstruction.Hash(state.Plan), PlanningConstruction.Hash(restored.Plan));
            Assert.Empty(restored.Construction!.EvidenceRequests);
            switch (sample % 5)
            {
                case 0: state.Request.TenantId += "-other"; break;
                case 1: step.Id += "-other"; break;
                case 2: originals[key]!["value"] = -1; break;
                case 3: step.BaseHash += "-other"; break;
                default: state.Catalog!.Policy.DeniedCapabilityIds.Add("changed"); break;
            }
            Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.SelectHistoryPage(state, [address], PlanningCompactConstruction.DiscoveryPurpose));
        }
    }

    [Fact]
    public void OnlyTheSelectedFieldsOfAnInspectedOperationStayActive()
    {
        var state = State();
        var construction = state.Construction!;
        var step = construction.Compact!.CurrentStep!;
        const string operation = "read";
        const string selected = "schema:read@v1:/output/properties/item1";
        var fields = new JsonObject();
        for (var index = 0; index < 40; index++) fields["item" + index] = new JsonObject { ["type"] = "integer" };
        var contract = new PlanningCapability { Id = operation, Version = "v1", Kind = "tool", StepType = "mcp.call",
            Server = "source", Method = "read", EffectKind = "read",
            InputSchema = new() { ["type"] = "object", ["properties"] = new JsonObject(), ["additionalProperties"] = false },
            OutputSchema = new() { ["type"] = "object", ["properties"] = fields, ["additionalProperties"] = false } };
        state.Catalog!.AllowedStepTypes.Add("mcp.call");
        state.Discovery.Resolved.Add(contract);
        step.OperationIds = [operation];
        step.SchemaPointers = ["/output/properties/item1"];
        var originals = construction.Evidence = new JsonObject
        {
            ["contract:read@v1"] = PlanningCompactConstruction.LoadContractEvidence(state, "contract:read@v1")
        };
        foreach (var (name, _) in fields)
        {
            var address = "schema:read@v1:/output/properties/" + name;
            originals[address] = PlanningCompactConstruction.LoadContractEvidence(state, address, recordSchemaSelection: false);
        }
        construction.InspectedEvidenceWindow = ["schema:read@v1:/output/properties/item0"];
        var context = PlanningCompactConstruction.DiscoveryContext(state);
        Assert.Equal(3, context["evidence"]!.AsObject().Count);
        Assert.NotNull(context["evidence"]!["contract:read@v1"]);
        Assert.True(JsonNode.DeepEquals(originals[selected], context["evidence"]![selected]));
        Assert.Equal(38, context["retainedEvidence"]!["total"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(12)]
    [InlineData(72)]
    public void DiscoveryRetainsDirectDependenciesAndCanReadEveryDisplacedOriginal(int count)
    {
        var state = State();
        var construction = state.Construction!;
        construction.Compact!.CurrentStep!.DependencyTaskIds.Add("first");
        var originals = construction.Evidence = new JsonObject { ["task:first"] = new JsonObject { ["id"] = "first" } };
        for (var i = 0; i < count; i++)
            originals["task:archived" + i] = new JsonObject { ["id"] = "archived" + i, ["objective"] = new string('x', 300) };
        var read = new HashSet<string>(StringComparer.Ordinal);
        var page = PlanningCompactConstruction.DiscoveryContext(state);
        Assert.Equal(2, page["evidence"]!.AsObject().Count);
        Assert.NotNull(page["evidence"]!["task:first"]);
        read.UnionWith(page["evidence"]!.AsObject().Select(pair => pair.Key));
        while (true)
        {
            var directory = page["retainedEvidence"]!;
            var schema = PlanningCompactConstruction.DiscoverySchema(state);
            foreach (var row in directory["items"]!.AsArray())
            {
                var token = row!["evidence"]!.GetValue<string>();
                Assert.Empty(PlanningContractValidation.ValidateInstance(new JsonArray(token), schema["properties"]!["evidenceRequests"]!));
                var single = row["items"]![0]!;
                Select(single["evidence"]!.GetValue<string>());
                var original = Assert.Single(PlanningCompactConstruction.DiscoveryContext(state)["retainedEvidence"]!["values"]!.AsObject());
                Assert.Equal(single["original"]!.GetValue<string>(), original.Key);
                Assert.True(JsonNode.DeepEquals(originals[original.Key], original.Value));
                Select(token);
                var values = PlanningCompactConstruction.DiscoveryContext(state)["retainedEvidence"]!["values"]!.AsObject();
                foreach (var (address, value) in values)
                {
                    Assert.True(JsonNode.DeepEquals(originals[address], value));
                    Assert.True(read.Add(address));
                }
            }
            if (directory["next"]?.GetValue<string>() is not { } next) break;
            Select(next);
            page = PlanningCompactConstruction.DiscoveryContext(state);
        }
        Assert.Equal(originals.Count, read.Count);
        Assert.Empty(construction.EvidenceRequests);
        Assert.Empty(construction.Checkpoints);
        Assert.Throws<PlanningResponseException>(() => Select("page:retained-values:0:invented"));
        var foreign = PlannerFixture.Clone(state);
        foreign.Request.TenantId += "-other";
        var current = PlanningCompactConstruction.DiscoveryContext(state)["retainedEvidence"]!["items"]![0]!["evidence"]!.ToString();
        Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(foreign, [current], purpose: PlanningCompactConstruction.DiscoveryPurpose));

        void Select(string address) => PlanningConstruction.LoadEvidence(state, [address], purpose: PlanningCompactConstruction.DiscoveryPurpose);
    }

    [Fact]
    public void DiscoveryKeepsExactDecisionDataAndSemanticBindingsWithoutDraftAuthority()
    {
        var state = State();
        var step = state.Construction!.Compact!.CurrentStep!;
        step.InputTaskIds = ["observed"];
        step.DependencyTaskIds = ["authorized"];
        step.OperationIds = ["retained_producer"];
        step.SchemaPointers = ["/input/properties/data"];
        step.Inputs.Add(new() { Kind = "object", Members =
        [
            new("zero", new() { Kind = "number", Number = 0 }),
            new("false", new() { Kind = "boolean", Boolean = false }),
            new("null", new() { Kind = "null" }),
            new("empty", new() { Kind = "array" }),
            new("source", new() { Kind = "output", Source = "observed", Port = "records" }),
            new("text", new() { Kind = "string", Text = "Exact \"value\" é🙂" })
        ] });
        var retained = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var context = PlanningCompactConstruction.DiscoveryContext(state);
        Assert.Null(context["scopeGroup"]);
        var view = context["step"]!.AsObject();
        foreach (var field in new[] { "id", "scope", "kind", "objective", "expectedOutputs",
            "inputTaskIds", "dependencyTaskIds", "operationIds", "schemaPointers" })
            Assert.True(JsonNode.DeepEquals(Node(step)[field], view[field]), field);
        var inputs = view["inputs"]!.AsArray();
        Assert.Equal(step.Inputs.Count, inputs.Count);
        for (var index = 0; index < inputs.Count; index++)
            Assert.Equal(JsonSerializer.Serialize(step.Inputs[index], PlanningJsonContext.Default.TaskValue),
                JsonSerializer.Serialize(inputs[index]!.Deserialize(PlanningJsonContext.Default.TaskValue),
                    PlanningJsonContext.Default.TaskValue));
        Assert.Equal(2, inputs[0]!.AsObject().Count);
        foreach (var field in new[] { "baseHash", "requirementIds", "closeRequirementIds", "outputNames", "discoveryComplete" })
            Assert.False(view.ContainsKey(field), field);
        Assert.Equal("req_exact", context["requirements"]![0]!["id"]!.ToString());
        Assert.Equal(state.Requirements!.Outcomes[0].Description, context["requirements"]![0]!["original"]!.ToString());
        Assert.Equal(state.Construction.Compact.Sources[1].Text, context["globalConstraints"]![0]!["text"]!.ToString());
        Assert.Equal(state.Request.Policy.Instructions, context["instructions"]!.ToString());
        Assert.Equal(retained, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DiscoveryRetainsTheActualIsolatedGroupInterfaceAndUnreviewedOpeningIntent(bool nestedControl)
    {
        var state = GroupState(nestedControl);
        var retained = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var context = PlanningCompactConstruction.DiscoveryContext(state);
        var group = context["scopeGroup"]!;
        Assert.True(JsonNode.DeepEquals(PlanningCompactConstruction.GroupInterface(state, "worker"), group));
        Assert.True(JsonNode.DeepEquals(PlanningCompactConstruction.Context(state)["scopeGroup"], group));
        Assert.Equal("worker", group["id"]!.ToString());
        Assert.True(group["open"]!.GetValue<bool>());
        Assert.Equal("accepted_declarations", group["basis"]!.ToString());
        Assert.Null(group["outputs"]); // Existing exports of an open group are not consumable results.
        Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(state.Plan!.Groups[0].Inputs,
            PlanningJsonContext.Default.ListTaskInput), group["inputs"]));
        Assert.True(group["inputs"]![1]!["type"]!["nullable"]!.GetValue<bool>());
        Assert.False(group["inputs"]![1]!["required"]!.GetValue<bool>());
        Assert.Equal("preserve", group["inputs"]![1]!["type"]!["fields"]![0]!["type"]!["enum"]![0]!.ToString());
        var opening = state.Construction!.Checkpoints[0].Step!;
        Assert.Equal(opening.Objective, group["intent"]!["objective"]!.ToString());
        Assert.Equal(opening.ExpectedOutputs, group["intent"]!["expectedOutputs"]!.AsArray().Select(value => value!.ToString()));
        Assert.Equal(opening.RequirementIds, group["intent"]!["requirementIds"]!.AsArray().Select(value => value!.ToString()));
        Assert.Equal(nestedControl ? "task:nested" : null, context["scopeOwner"]?["address"]?.ToString());
        Assert.DoesNotContain("root_only_secret", context.ToJsonString(), StringComparison.Ordinal);
        Assert.Empty(state.Construction.Checkpoints[0].Reviews);
        Assert.True(state.Construction.Checkpoints[0].Fragment["businessReviewPending"]!.GetValue<bool>());
        Assert.Null(state.Construction.Compact!.CurrentStep!.Kind);
        var request = Complete(state, context, out var requestAddresses);
        var withoutGroup = context.DeepClone().AsObject(); withoutGroup.Remove("scopeGroup");
        var withoutGroupRequest = Complete(state, withoutGroup, out var withoutGroupAddresses);
        Assert.True(JsonNode.DeepEquals(HostSchema(withoutGroupRequest, withoutGroupAddresses), HostSchema(request, requestAddresses)));
        var limit = PlanningConstructionInputPolicy.EffectiveLimit(state.Request, PlanningCompactConstruction.DiscoveryPurpose);
        var measured = PlanningRequestMeasurements.Measure(request, PlanningCompactConstruction.DiscoveryPurpose, limit);
        PlannerFixture.ObserveInputBudget(measured, limit);
        Assert.Equal(measured.CompleteRequestBytes, measured.Components.Sum(component => component.SerializedBytes));
        Assert.Equal(retained, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Fact]
    public async Task MandatoryGroupContextCannotBypassCompleteRequestAdmission()
    {
        var state = GroupState(nestedControl: false);
        state.Construction!.Checkpoints[0].Step!.Objective = new string('x', 30000);
        var request = Complete(state, PlanningCompactConstruction.DiscoveryContext(state));
        var limit = PlanningConstructionInputPolicy.EffectiveLimit(state.Request, PlanningCompactConstruction.DiscoveryPurpose);
        var measured = PlanningRequestMeasurements.Measure(request, PlanningCompactConstruction.DiscoveryPurpose, limit);
        Assert.True(measured.EstimatedInputTokens > limit);
        Assert.Contains(state.Construction.Checkpoints[0].Step!.Objective, request.Prompt, StringComparison.Ordinal);
        var plan = PlanningConstruction.Hash(state.Plan);
        var runtime = new TestRuntime { Respond = (_, _) => throw new InvalidOperationException("Oversized discovery must stop before dispatch.") };
        var error = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => PlanningModelCalls.CallAsync(state, runtime,
            PlanningCompactConstruction.DiscoveryPurpose, request.Prompt, request.StructuredOutputSchema!.AsObject(), PlannerFixture.Ct, 8192));
        Assert.Equal("MODEL_INPUT_LIMIT", error.Code);
        Assert.Empty(runtime.Calls);
        Assert.Equal(0, state.ModelCalls);
        Assert.Equal(0, state.ReplanAttempts);
        Assert.Null(state.PendingCall);
        Assert.Equal(plan, PlanningConstruction.Hash(state.Plan));
        Assert.Null(state.Construction.Compact!.CurrentStep!.Kind);
    }


    [Fact]
    public void LongOriginalRequirementsFitTheCompleteDiscoveryEnvelopeWithoutTruncation()
    {
        var state = State();
        var retained = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var context = PlanningCompactConstruction.DiscoveryContext(state);
        var compact = Complete(state, context, out var compactAddresses);
        var limit = PlanningConstructionInputPolicy.EffectiveLimit(state.Request, PlanningCompactConstruction.DiscoveryPurpose);
        var compactMeasurement = PlanningRequestMeasurements.Measure(compact, PlanningCompactConstruction.DiscoveryPurpose, limit);
        var fullContext = context.DeepClone().AsObject();
        fullContext["step"] = Node(state.Construction!.Compact!.CurrentStep!);
        var full = Complete(state, fullContext, out var fullAddresses);
        var fullMeasurement = PlanningRequestMeasurements.Measure(full, PlanningCompactConstruction.DiscoveryPurpose, limit);
        Assert.True(fullMeasurement.EstimatedInputTokens > compactMeasurement.EstimatedInputTokens,
            $"Selected-step projection must remove duplicated authority metadata: {fullMeasurement.EstimatedInputTokens}/{compactMeasurement.EstimatedInputTokens}.");
        PlannerFixture.ObserveInputBudget(compactMeasurement, limit);
        Assert.Equal(compactMeasurement.CompleteRequestBytes, compactMeasurement.Components.Sum(component => component.SerializedBytes));
        Assert.True(JsonNode.DeepEquals(context["requirements"], fullContext["requirements"]));
        Assert.True(JsonNode.DeepEquals(context["globalConstraints"], fullContext["globalConstraints"]));
        Assert.True(JsonNode.DeepEquals(context["providerRequests"], fullContext["providerRequests"]));
        Assert.True(JsonNode.DeepEquals(HostSchema(compact, compactAddresses), HostSchema(full, fullAddresses)));
        Assert.Equal(retained, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Fact]
    public async Task AlreadyIssuedFullStepRequestConsumesItsExactReceiptWithoutNewAccounting()
    {
        var state = State();
        state.Requirements!.Outcomes[0] = new("req_exact", "Read the authorized original record.");
        state.Construction!.Compact!.CurrentStep!.Objective = "Read the authorized original record.";
        var context = PlanningCompactConstruction.DiscoveryContext(state);
        context["step"] = Node(state.Construction.Compact.CurrentStep);
        var issued = Complete(state, context, out var evidenceAddresses);
        var limit = PlanningConstructionInputPolicy.EffectiveLimit(state.Request, PlanningCompactConstruction.DiscoveryPurpose);
        PlannerFixture.ObserveInputBudget(PlanningRequestMeasurements.Measure(issued, PlanningCompactConstruction.DiscoveryPurpose, limit));
        state.PendingCall = new() { Id = issued.ClientRequestId!, Purpose = PlanningCompactConstruction.DiscoveryPurpose, Request = issued, EvidenceAddresses = evidenceAddresses };
        state.ModelCalls = 1;
        var saved = JsonSerializer.Serialize(issued, PlanningJsonContext.Default.LLMRequest);
        var original = JsonSerializer.Serialize(state.Construction.Compact.CurrentStep, PlanningJsonContext.Default.PlanningConstructionStep);
        var receipt = new LLMResponse { Json = new JsonObject
        {
            ["operationIds"] = null, ["discoveryRequests"] = null, ["clarifications"] = null,
            ["reselectStep"] = null, ["evidenceRequests"] = new JsonArray("page:sources:0")
        } };
        receipt.Json = PlanningCorpus.Transport(TestRuntime.WireEvidence(receipt.Json!, evidenceAddresses), issued.StructuredOutputSchema!.AsObject(), issued.StructuredOutputSchema.AsObject());
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(receipt.Json, issued.StructuredOutputSchema.AsObject()));
        var runtime = new TestRuntime { Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningCompactConstruction.DiscoveryPurpose, purpose);
            Assert.Equal(saved, JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
            return receipt;
        } };
        runtime.CaptureIssued(state.PendingCall);
        var next = Complete(state, PlanningCompactConstruction.DiscoveryContext(state));
        Assert.NotEqual(saved, JsonSerializer.Serialize(next, PlanningJsonContext.Default.LLMRequest));
        state = PlannerFixture.Clone(state);
        var result = await PlanningModelCalls.CallAsync(state, runtime, PlanningCompactConstruction.DiscoveryPurpose,
            next.Prompt, next.StructuredOutputSchema!.AsObject(), PlannerFixture.Ct, 8192);
        Assert.True(JsonNode.DeepEquals(PlanningModelCalls.NormalizeEvidenceResponse(receipt.Json!, evidenceAddresses), result));
        Assert.Equal(1, state.ModelCalls);
        Assert.Equal(0, state.ReplanAttempts);
        Assert.Single(runtime.Calls);
        Assert.Null(state.PendingCall);
        Assert.Equal(original, JsonSerializer.Serialize(state.Construction!.Compact!.CurrentStep,
            PlanningJsonContext.Default.PlanningConstructionStep));
    }

    private static JsonObject Node(PlanningConstructionStep step) =>
        JsonSerializer.SerializeToNode(step, PlanningJsonContext.Default.PlanningConstructionStep)!.AsObject();

    private static LLMRequest Complete(PlanningSession state, JsonObject context) => Complete(state, context, out _);

    private static LLMRequest Complete(PlanningSession state, JsonObject context, out PlanningEvidenceAddresses? evidenceAddresses)
    {
        var presentation = PlanningCompactConstruction.Request(PlanningCompactConstruction.DiscoveryGuidance(state),
            context, PlanningCompactConstruction.DiscoverySchema(state), PlanningCompactConstruction.DiscoveryPurpose);
        return PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.DiscoveryPurpose,
            presentation.Prompt, presentation.StructuredOutputSchema!.AsObject(), 8192, null, out evidenceAddresses);
    }

    private static PlanningSession State()
    {
        var requirement = string.Concat(Enumerable.Repeat("Retain every original record and its exact identity. ", 24));
        var global = string.Concat(Enumerable.Repeat("Use only the authorized local workspace and preserve original provenance. ", 7));
        var state = new PlanningSession
        {
            Request = new()
            {
                TenantId = "compact-discovery-presentation", SessionId = "compact-discovery-presentation",
                Prompt = requirement + global, Generation = new("medium", 32000, 8192),
                Policy = new() { Instructions = "Never expand permissions." }
            },
            Requirements = new() { Outcomes = [new("req_exact", requirement)] },
            Construction = new()
            {
                Requirements = [new() { Id = "req_exact" }],
                Compact = new()
                {
                    Sources = [new() { Id = "source_requirement", Version = new string('b', 64), Text = requirement },
                        new() { Id = "source_global", Version = new string('c', 64), Text = global }],
                    RequirementSources = new() { ["req_exact"] = ["source_requirement"] },
                    GlobalSourceIds = ["source_global"]
                }
            },
            Catalog = new() { AllowedStepTypes = ["mcp.call"] },
            Discovery = new()
            {
                Sources = [new("provider_" + new string('e', 24), new string('P', 192)),
                    new("provider_" + new string('f', 24), new string('Q', 192))]
            }
        };
        PlanningSessionCreation.Capture(state);
        state.Construction!.Compact!.CurrentStep = new()
        {
            Id = "selected_step", BaseHash = new string('d', 64), Scope = "/root", Kind = "operation",
            Objective = string.Concat(Enumerable.Repeat("Read the complete authorized original records. ", 11)),
            RequirementIds = ["req_exact"], Inputs = [new() { Kind = "input", Source = "requestedSource" },
                new() { Kind = "input", Source = "workspaceRoot" }],
            ExpectedOutputs = ["Complete observed records with exact identities and source provenance."],
            CloseRequirementIds = ["req_exact"], OutputNames = ["result"]
        };
        return PlannerFixture.Clone(state);
    }

    private static JsonObject HostSchema(LLMRequest request, PlanningEvidenceAddresses? addresses)
    {
        var schema = PlanningModelCalls.CanonicalEvidenceRequest(new()
        {
            Id = request.ClientRequestId!, Purpose = PlanningCompactConstruction.DiscoveryPurpose,
            Request = request, EvidenceAddresses = addresses
        }).StructuredOutputSchema!.AsObject();
        return schema["$defs"] is JsonObject ? PlanningSchemas.Compact(schema, preserveDescriptions: true) : schema;
    }

    private static PlanningSession GroupState(bool nestedControl)
    {
        // This is accepted technical navigation with pending business review,
        // not a manufactured reviewed checkpoint or callable completed group.
        var state = State();
        var group = new TaskGroup
        {
            Id = "worker", Inputs = [new() { Name = "query", Type = new() { Kind = "string" } },
                new() { Name = "options", Required = false, Default = new() { Kind = "null" },
                    Type = new() { Kind = "object", Nullable = true, Fields = [new() { Name = "mode",
                        Type = new() { Kind = "string", Enum = ["preserve", "inspect"] } }] } }],
            Body = new() { Outputs = [new("pending_export", new() { Kind = "string", Text = "Not a completed result." })] }
        };
        if (nestedControl) group.Body.Tasks.Add(new() { Id = "nested", Kind = "sequence", Objective = "Keep the existing cleanup owner.", Body = new() });
        state.Plan = new() { Inputs = [new() { Name = "root_only_secret", Type = new() { Kind = "string" } }], Groups = [group] };
        var construction = state.Construction!;
        construction.OpenScopes = new TaskPlanSymbols(state.Plan).Scopes.Select(scope => scope.Path).ToList();
        construction.Checkpoints = [new() { Sequence = 1, PlanHash = PlanningConstruction.Hash(state.Plan),
            Step = new() { Scope = "/root", Kind = "group", Objective = "Preserve the exact requested observations and their original identities within the declared reusable interface.",
                RequirementIds = ["req_exact"], ExpectedOutputs = ["All requested observations with exact provenance, or explicit observed errors."] },
            Fragment = new() { ["groups"] = new JsonArray("worker"), ["businessReviewPending"] = true } }];
        var step = construction.Compact!.CurrentStep!;
        step.Scope = nestedControl ? "/tasks/nested/body" : "/groups/worker/body";
        step.Kind = null; step.DiscoveryComplete = false; step.BaseHash = PlanningConstruction.Hash(state.Plan);
        step.Inputs = [new() { Kind = "input", Source = "query" }];
        step.CloseRequirementIds = []; step.OutputNames = [];
        return state;
    }
}
