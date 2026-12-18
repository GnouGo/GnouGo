using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class CompactSelectionPresentationTests(ITestOutputHelper output)
{
    [Fact]
    public async Task BusinessSelectionKeepsOriginalObligationsAndRejectsImplementationFields()
    {
        var state = await Ready(selectBlock: false);
        var context = PlanningCompactConstruction.SelectionContext(state);
        var schema = PlanningCompactConstruction.SelectionSchema(state);
        var response = new JsonObject
        { ["action"] = new JsonObject { ["kind"] = "block", ["block"] = new JsonObject { ["objective"] = "Preserve the original supplied values and ordering.",
                ["requirementIds"] = new JsonArray("req_0"), ["informationNeeds"] = new JsonArray("The supplied values"),
                ["expectedResults"] = new JsonArray("The exact original values in their original order"),
                ["dependencies"] = new JsonArray(), ["successCriteria"] = new JsonArray("No value or ordering changes") } } };
        Assert.Empty(PlanningContractValidation.ValidateInstance(response, schema));
        Assert.Equal(state.Request.Prompt, context["requirements"]![0]!["original"]!.ToString());
        foreach (var field in new[] { "baseHash", "step", "scopes", "interfaces", "operations" })
        {
            Assert.Null(context[field]);
            Assert.Null(schema["properties"]![field]);
        }
        foreach (var field in new[] { "kind", "scope", "operationIds", "inputs", "outputNames", "completeBlock" })
        {
            var forged = response.DeepClone(); forged["action"]!["block"]![field] = "unselected";
            Assert.NotEmpty(PlanningContractValidation.ValidateInstance(forged, schema));
        }
        var unknown = response.DeepClone(); unknown["action"]!["block"]!["requirementIds"] = new JsonArray("unknown");
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(unknown, schema));
        var oversized = response.DeepClone(); oversized["action"]!["block"]!["objective"] = new string('x', 1025);
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(oversized, schema));
        Assert.Null(state.Construction!.Compact!.CurrentBlockId);
        Assert.Null(state.Construction.Compact.CurrentStep);
    }

    [Fact]
    public async Task TargetFittingKeepsBusinessPurposeWithEveryOfferedOpenBoundary()
    {
        var state = await Ready();
        state.Plan = new() { Root = new() { Tasks = [new() { Id = "boundary", Kind = "sequence",
            Objective = string.Concat(Enumerable.Repeat("Build the requested observation inside this boundary before exporting its result. ", 6)), Body = new() }] } };
        state.Construction!.OpenScopes = ["/tasks/boundary/body", "/root"];
        state.Request.Options["construction_limits"]!["phasePolicy"]!["navigation"]!["targetInputTokens"] = 512;
        var request = PlanningCompactConstruction.Request(state, PlanningCompactConstruction.ImplementationGuidance(state),
            PlanningCompactConstruction.ImplementationContext(state), PlanningCompactConstruction.ImplementationSchema(state), PlanningCompactConstruction.ImplementationPurpose);
        var context = JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf("\n{", StringComparison.Ordinal) + 1)..])!;
        var boundary = Assert.Single(context["scopes"]!.AsArray(), entry => entry?["owner"]?.ToString() == "boundary");
        Assert.StartsWith(boundary!["objective"]!.ToString(), state.Plan.Root.Tasks[0].Objective, StringComparison.Ordinal);
        Assert.Null(boundary["objectiveOmitted"]);
        Assert.NotNull(boundary["objectiveEvidence"]);
        Assert.True(PlanningRequestMeasurements.Measure(request, PlanningCompactConstruction.ImplementationPurpose, 6000).EstimatedInputTokens > 512);
    }

    [Fact]
    public async Task NewNestedScopeSurvivesTargetFittingBeforeShallowerLongerAddresses()
    {
        var state = await Ready();
        state.Plan = new() { Root = new() { Tasks = [
            new() { Id = "a_parent", Kind = "sequence", Objective = "Own the sequential work.", Body = new() },
            new() { Id = "b_shallow", Kind = "parallel", Objective = "Own separate work.", Branches = [new(), new()] }] },
            Groups = [new() { Id = "reusable", Body = new() }] };
        state.Construction!.OpenScopes = ["/root", "/groups/reusable/body", "/tasks/a_parent/body", "/tasks/b_shallow/branches/0", "/tasks/b_shallow/branches/1"];
        state.Construction.Compact!.CurrentStep = new() { BlockId = state.Construction.Compact.CurrentBlockId, Id = "selected", Scope = "/tasks/a_parent/body", Kind = "sequence", RequirementIds = ["req_0"],
            Prerequisites = [new() { Need = "An exact producer is still needed inside the new child.", EvidenceAddresses = ["requirement:req_0"] }] };
        var candidate = PlanningConstruction.Apply(state, new() { CompleteBlock = false, Scope = "/tasks/a_parent/body", RequirementIds = ["req_0"], Tasks = [
            new() { Id = "z_child", Kind = "sequence", Objective = "Own the next contribution.", Body = new() }] });
        Assert.Equal("/tasks/z_child/body", candidate.OpenScopes[0]);
        Assert.True(candidate.OpenScopes.IndexOf("/groups/reusable/body") < candidate.OpenScopes.IndexOf("/tasks/b_shallow/branches/0"));
        state.Plan = candidate.Plan; state.Construction.OpenScopes = candidate.OpenScopes;
        state.Construction.Compact.CurrentStep = null;
        state.Request.Options["construction_limits"]!["phasePolicy"]!["navigation"]!["targetInputTokens"] = 512;
        var request = PlanningCompactConstruction.Request(state, PlanningCompactConstruction.ImplementationGuidance(state),
            PlanningCompactConstruction.ImplementationContext(state), PlanningCompactConstruction.ImplementationSchema(state), PlanningCompactConstruction.ImplementationPurpose);
        var context = JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf("\n{", StringComparison.Ordinal) + 1)..])!;
        Assert.Equal("/tasks/z_child/body", context["scopes"]![0]!["path"]!.ToString());
        Assert.NotNull(context["nextScopes"]);
    }

    [Fact]
    public async Task ExistingProducerAndPortChoicesStayCoupledToTheDisplayedScope()
    {
        var state = await Ready();
        state.Plan = new() { Root = new() { Tasks = [
            new() { Id = "accepted", Kind = "value", Objective = "Keep the first result.", Outputs = [new("payload", new() { Kind = "number", Number = 3 })] },
            new() { Id = "other", Kind = "value", Objective = "Keep a distinct result.", Outputs = [new("different", new() { Kind = "number", Number = 7 })] }] } };
        var schema = PlanningCompactConstruction.ImplementationSchema(state);
        var response = Response(state);
        response["step"]!["inputs"] = new JsonArray(new JsonObject { ["kind"] = "output", ["source"] = "accepted", ["port"] = "payload" });
        Assert.Empty(PlanningContractValidation.ValidateInstance(response, schema));
        response["step"]!["inputs"]![0]!["source"] = "other";
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(response, schema));
        response["step"]!["inputs"]![0]!["port"] = "different";
        Assert.Empty(PlanningContractValidation.ValidateInstance(response, schema));
        response["step"]!["inputs"]![0]!["port"] = null;
        Assert.Empty(PlanningContractValidation.ValidateInstance(response, schema));
        response["step"]!["inputs"]![0]!["source"] = "unknown";
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(response, schema));
    }

    [Fact]
    public async Task CurrentSelectionPreservesStrictDomainsAndEverySchemaConstraint()
    {
        var state = await Ready();
        state.Plan = new() { Root = new() { Tasks = [new() { Id = "accepted", Kind = "value", Objective = "Retain the observed record.",
            Outputs = [new("payload", new() { Kind = "object", Members = [new("name", new() { Kind = "string", Text = "observed" })] })] }] } };
        var schema = PlanningCompactConstruction.ImplementationSchema(state);
        Assert.Empty(PlanningContractValidation.ValidateSchema(schema, strict: true));
        Assert.All(Walk(schema).Where(node => node.ContainsKey("$ref")), node => Assert.Single(node));
        Assert.Equal(PlanningConstruction.Hash(state.Plan), schema["properties"]!["baseHash"]!["enum"]![0]!.ToString());
        var valid = Response(state);
        valid["step"]!["inputs"] = new JsonArray(new JsonObject
        {
            ["kind"] = "field", ["port"] = "name", ["items"] = new JsonArray(new JsonObject
            { ["kind"] = "output", ["source"] = "accepted", ["port"] = "payload" })
        });
        Assert.Empty(PlanningContractValidation.ValidateInstance(valid, schema));
        Check(valid, true);
        var invalid = valid.DeepClone().AsObject(); invalid["baseHash"] = new string('0', 64); Check(invalid, false);
        invalid = valid.DeepClone().AsObject(); invalid["step"]!["requirementIds"] = new JsonArray("unknown"); Check(invalid, false);
        invalid = valid.DeepClone().AsObject(); invalid["step"]!["closeRequirementIds"] = new JsonArray("unknown"); Check(invalid, false);
        invalid = valid.DeepClone().AsObject(); invalid["step"]!["objective"] = new string('x', 513); Check(invalid, false);
        invalid = valid.DeepClone().AsObject(); invalid["step"]!["inputs"]![0]!["items"] = new JsonArray(); Check(invalid, false);
        invalid = valid.DeepClone().AsObject(); invalid["step"]!["inputs"]![0]!["port"] = new string('x', 97); Check(invalid, false);
        invalid = valid.DeepClone().AsObject(); invalid["step"]!["outputNames"] = new JsonArray("undeclared"); Check(invalid, false);
        invalid = valid.DeepClone().AsObject(); invalid["step"]!["invented"] = true; Check(invalid, false);
        var evidence = valid.DeepClone().AsObject(); evidence["step"] = null;
        evidence["evidenceRequests"] = new JsonArray("page:requirements:0"); Check(evidence, true);
        evidence["evidenceRequests"] = new JsonArray(new string('x', 2049)); Check(evidence, false);
        void Check(JsonObject value, bool accepted)
        {
            Assert.Equal(accepted, PlanningContractValidation.ValidateInstance(value, schema).Count == 0);
        }
    }

    [Fact]
    public async Task SelectionKeepsAllOriginalEvidenceAndInterfacesWithoutDuplicateIdentityOrBudget()
    {
        var state = await Ready();
        PlanningConstruction.LoadEvidence(state, ["page:requirements:0"]);
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var context = PlanningCompactConstruction.ImplementationContext(state);
        Assert.Null(context["baseHash"]);
        Assert.Null(context["budget"]);
        Assert.True(JsonNode.DeepEquals(context["evidence"], state.Construction!.Evidence));
        var limit = PlanningConstructionPhasePolicies.Resolve(state.Request, PlanningCompactConstruction.ImplementationPurpose).MaxInputTokens;
        var request = PlanningCompactConstruction.Request(state, PlanningCompactConstruction.ImplementationGuidance(state), context,
            PlanningCompactConstruction.ImplementationSchema(state), PlanningCompactConstruction.ImplementationPurpose);
        var current = PlanningRequestMeasurements.Measure(PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.ImplementationPurpose,
            request.Prompt, request.StructuredOutputSchema!.AsObject()), PlanningCompactConstruction.ImplementationPurpose, limit);
        Assert.Equal(PlanningConstruction.Hash(state.Plan), current.BaselineHash);
        Assert.Equal(current.CompleteRequestBytes, current.Components.Sum(component => component.SerializedBytes));
        PlannerFixture.ObserveInputBudget(current, limit);
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Fact]
    public void MeasurementUsesOnlyAnExactSingletonSelectionEnumAndPreservesContextPrecedence()
    {
        var hash = new string('a', 64);
        var request = new LLMRequest { Prompt = "Choose a step.\n{}",
            StructuredOutputSchema = PlanningSchemas.Object(("baseHash", PlanningSchemas.Enum(hash))) };
        var original = JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest);
        var measurement = PlanningRequestMeasurements.Measure(request, PlanningCompactConstruction.ImplementationPurpose, 3000);
        Assert.Equal(hash, measurement.BaselineHash);
        Assert.Equal(measurement.CompleteRequestBytes, measurement.Components.Sum(component => component.SerializedBytes));
        Assert.Equal(original, JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
        Assert.Null(PlanningRequestMeasurements.Measure(request, PlanningConstruction.DraftPurpose, 8000).BaselineHash);
        request.StructuredOutputSchema!["properties"]!["baseHash"]!["enum"] = new JsonArray(hash, "another");
        Assert.Null(PlanningRequestMeasurements.Measure(request, PlanningCompactConstruction.ImplementationPurpose, 3000).BaselineHash);
        request.StructuredOutputSchema!["properties"]!["baseHash"]!["enum"] = new JsonArray(42);
        Assert.Null(PlanningRequestMeasurements.Measure(request, PlanningCompactConstruction.ImplementationPurpose, 3000).BaselineHash);
        request.StructuredOutputSchema!["properties"]!["baseHash"]!["enum"] = new JsonArray(hash);
        request.Prompt = "Choose a step.\n{\"baseHash\":\"retained-context\"}";
        Assert.Equal("retained-context", PlanningRequestMeasurements.Measure(request, PlanningCompactConstruction.ImplementationPurpose, 3000).BaselineHash);
    }

    [Fact]
    public async Task SavedCurrentSelectionResumesItsExactContextAndSchema()
    {
        var state = await Ready();
        var context = PlanningCompactConstruction.ImplementationContext(state);
        var raw = PlanningCompactConstruction.Request(PlanningCompactConstruction.ImplementationGuidance(state), context,
            PlanningCompactConstruction.ImplementationSchema(state), PlanningCompactConstruction.ImplementationPurpose);
        var request = PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.ImplementationPurpose, raw.Prompt,
            raw.StructuredOutputSchema!.AsObject(), null, null, out var issuedMap);
        state.ModelCalls++;
        state.PendingCall = new() { Id = request.ClientRequestId!, Purpose = PlanningCompactConstruction.ImplementationPurpose, Request = request, EvidenceAddresses = issuedMap };
        state = PlannerFixture.Clone(state);
        var exact = JsonSerializer.Serialize(state.PendingCall!.Request, PlanningJsonContext.Default.LLMRequest);
        var calls = state.ModelCalls;
        var requirements = JsonSerializer.Serialize(state.Requirements, PlanningJsonContext.Default.PlanningRequirements);
        var runtime = new TestRuntime { Respond = (_, _) => new() { Json = Response(state) } };
        runtime.CaptureIssued(state.PendingCall!);
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(exact, JsonSerializer.Serialize(Assert.Single(runtime.Calls), PlanningJsonContext.Default.LLMRequest));
        Assert.Equal(calls, state.ModelCalls);
        Assert.Equal(0, state.ReplanAttempts);
        Assert.Equal(requirements, JsonSerializer.Serialize(state.Requirements, PlanningJsonContext.Default.PlanningRequirements));
        Assert.Equal(["req_0"], state.Construction!.Compact!.CurrentStep!.RequirementIds);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(25)]
    [InlineData(45)]
    public async Task SelectionAdmissionReducesOptionalNavigationWithoutChangingItsChoicesOrOriginals(int reduction)
    {
        var state = await Ready();

        state.Plan = new() { Root = new() { Tasks = Enumerable.Range(0, 4).Select(index => new PlanTask
        {
            Id = "producer_" + index, Kind = "value", Objective = new string((char)('a' + index), 220 - index * 30),
            Outputs = [new("number", new() { Kind = "number", Number = index })]
        }).ToList() } };
        state.Request.Generation.MaxInputTokensPerRequest = 32_000;
        state.Request.Options["construction_limits"]!["phasePolicy"]!["navigation"]!["maxInputTokens"] = 12_000;
        // Exercise hard-ceiling fallback separately from the default target-first compaction.
        state.Request.Options["construction_limits"]!["phasePolicy"]!["navigation"]!["targetInputTokens"] = 12_000;
        state.Construction!.Evidence = new JsonObject { ["task:producer_0"] = PlanningConstruction.TaskNode(state.Plan.Root.Tasks[0]) };
        var full = Request();
        var originalContext = Context(full);
        Assert.Null(originalContext["nextDecision"]?["localComputations"]); // An absent catalog is unknown, not a grant or denial.
        var originalSchema = full.StructuredOutputSchema!.ToJsonString();
        var estimate = Complete(full).EstimatedInputTokens;
        var compactNavigation = originalContext.DeepClone().AsObject();
        PlanningCompactConstruction.CompactAuthoringNavigation(compactNavigation);
        var navigationOnly = JsonSerializer.Deserialize(JsonSerializer.Serialize(full, PlanningJsonContext.Default.LLMRequest), PlanningJsonContext.Default.LLMRequest)!;
        navigationOnly.Prompt = full.Prompt[..(full.Prompt.LastIndexOf('\n') + 1)] + PlanningJsonTransport.Prompt(compactNavigation);
        // Calibrate below the mandatory core, excluding optional presentation guidance,
        // so this still exercises producer-description omission after that guidance
        // has been dropped. Keep the ordinary admission and original assertions.
        var navigationCore = PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.ImplementationPurpose,
            navigationOnly.Prompt, navigationOnly.StructuredOutputSchema!.AsObject());
        navigationCore.Prompt = navigationCore.Prompt.Replace("\n" + PlanningPrompt.FailureObligationSemantics + "\n", "", StringComparison.Ordinal);
        navigationCore.Prompt = navigationCore.Prompt.Replace("\n" + PlanningPromptPresentation.LifecycleScopeSemantics + "\n", "", StringComparison.Ordinal);
        var nativeControls = PlanningPromptPresentation.PresentNativeControlGuidance("", navigationCore.StructuredOutputSchema!);
        if (nativeControls.Length > 0) navigationCore.Prompt = navigationCore.Prompt.Replace(nativeControls, "", StringComparison.Ordinal);
        navigationCore.Prompt = navigationCore.Prompt.Replace(PlanningPromptPresentation.PresentCompactJsonGuidance(""), "", StringComparison.Ordinal);
        state.Request.Generation.MaxInputTokensPerRequest = checked((int)ModelRequestAdmission.EstimateTokens(navigationCore) - reduction);
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var fitted = Request();
        var measured = Complete(fitted);
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        var context = Context(fitted);
        Assert.True(JsonNode.DeepEquals(compactNavigation["requirements"], context["requirements"]));
        Assert.True(JsonNode.DeepEquals(originalContext["globalConstraints"], context["globalConstraints"]));
        Assert.True(JsonNode.DeepEquals(originalContext["evidence"], context["evidence"]));
        Assert.Equal(originalSchema, fitted.StructuredOutputSchema!.ToJsonString());
        Assert.Equal(measured.CompleteRequestBytes, measured.Components.Sum(component => component.SerializedBytes));
        output.WriteLine($"original_tokens={estimate}; limit={state.Request.Generation.MaxInputTokensPerRequest}; result_tokens={measured.EstimatedInputTokens}; result_bytes={measured.CompleteRequestBytes}");
        PlannerFixture.ObserveInputBudget(measured, state.Request.Generation.MaxInputTokensPerRequest);
        var first = context["interfaces"]![0]!;
        Assert.Null(first["objective"]);
        Assert.True(first["objectiveOmitted"]!.GetValue<bool>());
        Assert.Equal("task:producer_0", first["evidence"]!.ToString());
        Assert.NotNull(context["interfaces"]![1]!["objective"]);
        Assert.Equal(JsonSerializer.Serialize(fitted, PlanningJsonContext.Default.LLMRequest),
            JsonSerializer.Serialize(Request(), PlanningJsonContext.Default.LLMRequest));
        state.Request.Generation.MaxInputTokensPerRequest = 512;
        var beforeStop = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var oversized = Request();
        Assert.True(Complete(oversized).EstimatedInputTokens > 512);
        Assert.True(JsonNode.DeepEquals(compactNavigation["requirements"], Context(oversized)["requirements"]));
        Assert.True(JsonNode.DeepEquals(originalContext["evidence"], Context(oversized)["evidence"]));
        Assert.Equal(beforeStop, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));

        LLMRequest Request() => PlanningCompactConstruction.Request(state, PlanningCompactConstruction.ImplementationGuidance(state),
            PlanningCompactConstruction.ImplementationContext(state), PlanningCompactConstruction.ImplementationSchema(state), PlanningCompactConstruction.ImplementationPurpose);
        PlanningRequestMeasurement Complete(LLMRequest request) => PlanningRequestMeasurements.Measure(
            PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.ImplementationPurpose, request.Prompt, request.StructuredOutputSchema!.AsObject()),
            PlanningCompactConstruction.ImplementationPurpose, 3000);
        static JsonObject Context(LLMRequest request) => JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!.AsObject();
    }

    private static IEnumerable<JsonObject> Walk(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            yield return obj;
            foreach (var child in obj.SelectMany(pair => Walk(pair.Value))) yield return child;
        }
        else if (node is JsonArray array)
            foreach (var child in array.SelectMany(Walk)) yield return child;
    }
    private static JsonObject Response(PlanningSession state) => new()
    {
        ["baseHash"] = PlanningConstruction.Hash(state.Plan), ["evidenceRequests"] = null, ["clarifications"] = null,
        ["step"] = new JsonObject
        {
            ["scope"] = "/root", ["kind"] = "value", ["inputs"] = new JsonArray(), ["groupId"] = null, ["operationIds"] = new JsonArray(), ["closeScopes"] = null, ["prerequisites"] = null,
            ["dependencyTaskIds"] = new JsonArray(), ["closeRequirementIds"] = new JsonArray()
        }
    };
    private static async Task<PlanningSession> Ready(bool selectBlock = true)
    {
        const string objective = "Preserve the exact original supplied values and their ordering.";
        var runtime = new TestRuntime { Respond = (request, _) => new() { Json = new JsonObject
        {
            ["intent"] = new JsonObject { ["clauses"] = new JsonArray(new JsonObject { ["text"] = objective, ["kind"] = "requirement", ["inputs"] = new JsonArray(), ["outputs"] = new JsonArray() }) }
        } } };
        var state = await new HybridWorkflowPlanner().AdvanceAsync(PlannerFixture.Capture(new() { Request = new()
        { TenantId = "selection-presentation", Prompt = objective, Options = new() { ["automatic_correction"] = true } } }),
            new() { ExpectedRevision = 0 }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Diagnostics);
        if (selectBlock) PlanningCompactConstruction.SelectBlock(state, new JsonObject
        {
            ["objective"] = objective, ["requirementIds"] = new JsonArray("req_0"),
            ["informationNeeds"] = new JsonArray(), ["expectedResults"] = new JsonArray(objective),
            ["dependencies"] = new JsonArray(), ["successCriteria"] = new JsonArray("Preserve the exact original values and declared result.")
        });
        return state;
    }
}
