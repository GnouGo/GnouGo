using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class CompactDecisionWireTests
{
    [Theory]
    [InlineData("requirement:r")]
    [InlineData("page:requirements:0")]
    public void RepeatedOriginalRoundTripsWithoutSharingDifferentEvidence(string key)
    {
        var state = CapturedDecisionExecutionTests.Capture("Return a reading.");
        var row = new JsonObject { ["id"] = "r", ["original"] = "Return a reading.", ["sources"] = new JsonArray("s") };
        var rows = new JsonArray(row.DeepClone(), row.DeepClone(), row.DeepClone());
        rows[0]!["commitments"] = new JsonArray("retain");
        rows[1]!["original"] = "Return a different reading.";
        rows[2]!["sources"] = new JsonArray("other");
        var context = new JsonObject { ["requirements"] = new JsonArray(row), ["evidence"] = new JsonObject { [key] = rows } };
        var wire = PlanningModelCalls.PrepareRequest(state, "replan", "Check.\n" + context.ToJsonString(),
            PlanningSchemas.Object(("binding", PlanningSchemas.Type("null"))), null, null, out var map);
        var page = PlanningRepairPatch.RequestContext(wire)["evidence"]!.AsObject().Single().Value!;
        Assert.Null(page[0]!["original"]);
        Assert.NotNull(page[1]!["original"]);
        Assert.NotNull(page[2]!["original"]);
        var restored = PlanningModelCalls.CanonicalEvidenceRequest(new()
            { Id = wire.ClientRequestId!, Request = wire, EvidenceAddresses = map });
        Assert.True(JsonNode.DeepEquals(context, PlanningRepairPatch.RequestContext(restored)));
    }

    [Fact]
    public void DiscoveryVersionsRoundTripOnlyThroughMatchingBoundDescriptions()
    {
        var state = CapturedDecisionExecutionTests.Capture("Inspect the supplied catalog.");
        const string id = "tool/@:1";
        var version = "version:@/" + new string('b', 64);
        var reference = "description:" + PlanningCompactConstruction.ContractIdentity(id, version) + ":0";
        var original = new JsonArray(
            new JsonObject { ["id"] = id, ["version"] = version, ["descriptionEvidence"] = reference },
            new JsonObject { ["id"] = "other", ["version"] = version, ["descriptionEvidence"] = reference });
        var context = new JsonObject { ["descriptors"] = new JsonObject { ["items"] = original } };
        var issued = PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.DiscoveryPurpose,
            "Inspect.\n" + context.ToJsonString(), PlanningSchemas.Object(("binding", PlanningSchemas.Type("null"))), null, null, out var map);
        var items = PlanningRepairPatch.RequestContext(issued)["descriptors"]!["items"]!;
        Assert.Null(items[0]!["version"]);
        Assert.Equal(version, items[1]!["version"]!.ToString());
        var canonical = PlanningModelCalls.CanonicalEvidenceRequest(new()
            { Id = issued.ClientRequestId!, Request = issued, EvidenceAddresses = map });
        Assert.True(JsonNode.DeepEquals(original, PlanningRepairPatch.RequestContext(canonical)["descriptors"]!["items"]));
    }

    [Theory]
    [InlineData("step")]
    [InlineData("binding")]
    [InlineData("patch")]
    [InlineData("extension")]
    public void ExactlyOneActionSurvivesWireValidationAndCanonicalization(string name)
    {
        var schema = PlanningSchemas.Object((name, PlanningSchemas.Nullable(PlanningSchemas.Object(("id", PlanningSchemas.Enum("a"))))),
            ("evidenceRequests", PlanningSchemas.Nullable(PlanningSchemas.Array(PlanningSchemas.Enum("original"), 1))),
            ("clarifications", PlanningSchemas.Type("null")));
        var original = schema.DeepClone();
        PlanningActionWire.Project(schema);
        Assert.Empty(PlanningContractValidation.ValidateSchema(schema, true));
        Assert.False(schema["properties"]!.AsObject().ContainsKey("clarifications"));
        var selection = new JsonObject { [name] = new JsonObject { ["id"] = "a" } };
        var choice = new JsonObject { [PlanningActionWire.Field] = selection };
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(choice, schema));
        var canonical = PlanningActionWire.CanonicalResponse(choice.DeepClone(), schema);
        Assert.Equal(ConstructionDecisionActions.Selected(original, canonical),
            ConstructionDecisionActions.Selected(PlanningActionWire.CanonicalSchema(schema.DeepClone()), canonical));
        selection.Add("evidenceRequests", new JsonArray("original"));
        Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(choice, schema));
        selection.Remove(name);
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(choice, schema));
        selection.Clear();
        Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(choice, schema));
        selection[name] = null;
        Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(choice, schema));
        Assert.True(JsonNode.DeepEquals(original, PlanningActionWire.CanonicalSchema(original.DeepClone())));
    }

    [Fact]
    public async Task OriginalClauseSelectionKeepsTheExactDomainAndFullAlternative()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        state.Construction!.Candidate = null;
        state.Construction.Compact!.CurrentStep = null;
        state.Construction.Compact.CurrentBlockId = null;
        state.Construction.Compact.Blocks!.Clear();
        var request = PlanningCompactConstruction.SelectionRequest(state);
        var schema = request.StructuredOutputSchema!;
        Assert.Empty(PlanningContractValidation.ValidateSchema(schema, true));
        Assert.Contains("informationNeeds", schema.ToJsonString());
        var action = JsonNode.Parse("""{"action":{"kind":"originals","block":{"objective":"Deliver","requirementIds":["foreign"]}}}""")!;
        Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(action, schema));
        var block = action["action"]!["block"]!;
        var id = schema["properties"]!["action"]!["anyOf"]![0]!["properties"]!["block"]!["properties"]!
            ["requirementIds"]!["items"]!["enum"]![0]!.ToString();
        block["requirementIds"]![0] = id;
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(action, schema));
        Assert.Equal(ConstructionAction.SelectBlock, ConstructionDecisionActions.Selected(schema, action));
        PlanningCompactConstruction.SelectBlock(state, block, originals: true);
        Assert.Equal(id, Assert.Single(PlanningCompactConstruction.CurrentBlock(state)!.RequirementIds));
    }

    [Fact]
    public void DeepPayloadKeepsPortableDepthAndExactBindings()
    {
        var deep = PlanningSchemas.String();
        for (var i = 0; i < 7; i++) deep = PlanningSchemas.Object(("inside", deep));
        var schema = PlanningSchemas.Object(("extension", PlanningSchemas.Nullable(deep)),
            ("reselectStep", PlanningSchemas.Nullable(PlanningSchemas.String())));
        var original = schema.DeepClone();
        PlanningActionWire.Project(schema);
        Assert.Empty(PlanningContractValidation.ValidateSchema(schema, true));
        Assert.True(JsonNode.DeepEquals(original["properties"], PlanningActionWire.CanonicalSchema(schema)["properties"]));
    }

    [Fact]
    public async Task ConfiguredGeneratorCanContributeAndExecuteDifferentNumericOperators()
    {
        var state = PlannerFixture.Capture(new() { Request = new() { TenantId = "test",
            Prompt = "Double seven, then subtract four. Keep exactly two tasks and return the integer balance.",
            Options = new JsonObject { ["model_capacity"] = new JsonObject { ["maxInputTokens"] = 8192, ["maxOutputTokens"] = 8192, ["contextWindowTokens"] = 32768 }, ["generator"] = new JsonObject { ["provider"] = "local", ["model"] = "structured" } } } });
        var runtime = new TestRuntime();
        runtime.Respond = (request, purpose) =>
        {
            Assert.Empty(PlanningContractValidation.ValidateSchema(request.StructuredOutputSchema!, true));
            var estimate = ModelRequestAdmission.EstimateTokens(request);
            if (purpose == PlanningCompactConstruction.IntentPurpose)
            {
                Assert.True(estimate < 2500);
                return new() { Json = JsonNode.Parse("""{"intent":{"singleBlock":{"outputs":[{"name":"balance","type":"integer"}],"exactSteps":2}}}""") };
            }
            if (purpose == PlanningConstruction.DraftPurpose)
            {
                Assert.True(estimate < 4500);
                Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(JsonNode.Parse(
                    """{"step":{"kind":"contribute","initial":7,"operations":[{"op":"multiply","operand":2}]}}"""), request.StructuredOutputSchema!));
                return new() { Json = JsonNode.Parse("""{"step":{"kind":"contribute","initial":7,"operations":[{"op":"multiply","operand":2},{"op":"subtract","operand":4}]}}""") };
            }
            Assert.Equal(PlanningConstruction.GlobalPurpose, purpose);
            return new() { Json = BusinessReviewProtocolTests.Report("ok") };
        };
        state = await PlannerFixture.RunAsync(runtime, state);
        Assert.Equal(PlanningStatus.FinalReview, state.Status);
        Assert.Equal(3, state.ModelCalls);
        var plan = state.Plan!;
        Assert.All(plan.Root.Tasks, task => Assert.True(task.PreserveStep));
        Assert.Equal(plan.Root.Tasks[0].Id, plan.Root.Tasks[1].Outputs.Single().Value.Items[0].Source);
        var engine = new WorkflowEngine();
        state = await TestRuntime.ApproveAsync(state, engine, "req_0", "7 * 2 - 4");
        var document = new WorkflowCompiler().Compile(WorkflowParser.Parse(state.Yaml!));
        var run = await engine.ExecuteAsync(document.Workflows[document.Entrypoint!], new JsonObject(), PlannerFixture.Ct);
        Assert.True(run.Success);
        Assert.Equal(new[] { "14", "10" }, run.StepResults.Select(step => step.Output!["result"]!.ToString()));
        Assert.Equal("10", run.Outputs!["balance"]!.ToString());
        plan = state.Plan!;
        plan.Root.Tasks[0].PreserveStep = false;
        Assert.Throws<PlanningConflictException>(() => PlanningArtifactApproval.Verify(state));
    }

    [Fact]
    public void CanonicalProgressIsCompatibleWithHistoricalUnicodeAndNumberTokens()
    {
        var json = JsonNode.Parse("""{"x":[1.25e+02,"😀\nα",{"z":null,"a":true}],"scope":"/root"}""");
        Assert.Equal(PlanningGraphCompiler.Fingerprint(PlanningJsonTransport.Canonical(json)!.ToJsonString()), PlanningProgress.Hash(json));
        Assert.Equal(PlanningGraphCompiler.Fingerprint("null"), PlanningProgress.Hash(null));
        var plan = new TaskPlan { Root = new() { Tasks = [new() { Id = "é", Kind = "value", Objective = "e\u0301" }] } };
        Assert.Equal(PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(plan, PlanningJsonContext.Default.TaskPlan)), PlanningConstruction.Hash(plan));
    }

    [Fact]
    public void RepeatedFailedPageRequiresNewInformationOrADifferentCorrection()
    {
        var state = PlannerFixture.Session();
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        state.Diagnostics.Add(new("CONSTRUCTION_SOURCE_COVERAGE", "/intent", "Include endpoint 4."));
        JsonObject Attempt() => new()
        {
            ["phase"] = PlanningCompactConstruction.IntentPurpose, ["cycleBasis"] = PlanningCompactConstruction.DecisionBasis(state),
            ["usefulState"] = "unchanged", ["strategy"] = JsonNode.Parse("""{"action":{"intent":{"clauses":[{"through":2}]}}}""")
        };
        state.StrategyAttempts = [Attempt()];
        var request = new LLMRequest { Prompt = "Include endpoint 4.", StructuredOutputSchema = new JsonObject() };
        Assert.Equal(3, PlanningProgress.IntentFeedback(state, 4)!["firstMissing"]!.GetValue<int>());
        PlanningProgress.CheckIntentCorrection(state, request);
        state.StrategyAttempts.Add(Attempt());
        var error = Assert.Throws<WorkflowRuntimeException>(() => PlanningProgress.CheckIntentCorrection(state, request));
        Assert.Equal("REPLAN_NO_PROGRESS", error.Code);
        Assert.Contains("endpoint 4", error.Message);
        state.StrategyAttempts[^1]["usefulState"] = "new evidence";
        PlanningProgress.CheckIntentCorrection(state, request);
        state.StrategyAttempts.Add(Attempt());
        state.StrategyAttempts[^1]["usefulState"] = "new evidence";
        request.Prompt = "Include endpoints 3 and 4.";
        PlanningProgress.CheckIntentCorrection(state, request);
        state.StrategyAttempts[^1]["strategy"] = JsonNode.Parse("""{"action":{"intent":{"evidenceRequests":["source"]}}}""");
        Assert.Null(PlanningProgress.IntentFeedback(state, 4));
        PlanningProgress.CheckIntentCorrection(state, request);
    }

    [Fact]
    public void SingleAvailableActionCannotBeNull()
    {
        var schema = PlanningSchemas.Object(("binding", PlanningSchemas.Nullable(PlanningSchemas.String())),
            ("evidenceRequests", PlanningSchemas.Type("null")));
        PlanningActionWire.Project(schema);
        Assert.Empty(PlanningContractValidation.ValidateSchema(schema, true));
        Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(JsonNode.Parse("""{"choiceV1":{"binding":null}}"""), schema));
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(JsonNode.Parse("""{"choiceV1":{"binding":"op"}}"""), schema));
    }

    [Fact]
    public void ValueTableRestoresTheActualInitialLiteralAndRejectsRenumbering()
    {
        var context = JsonNode.Parse("""{"valueScope":"root","actions":[[1,"a",1,"subtract",4],[2,"b","a","multiply",3]]}""")!.AsObject();
        var reordered = context.DeepClone().AsObject();
        reordered["actions"]![0]![0] = 2;
        Assert.Throws<PlanningConflictException>(() => PlanningBusinessReviewPresentation.RestoreValueRows(reordered));
        PlanningBusinessReviewPresentation.RestoreValueRows(context);
        var actions = context["actions"]!;
        Assert.Equal(1, actions[0]!["outputs"]![0]!["value"]![2]![0]![1]!.GetValue<int>());
        Assert.Equal("a", actions[1]!["outputs"]![0]!["value"]![2]![0]![1]!.GetValue<string>());
    }

    [Fact]
    public void MiddleSpanRestoresBothNeighborsAndRejectsReferencesInAssignedRows()
    {
        var context = JsonNode.Parse("""
            {"verification":{"offset":5,"end":7,"positions":[5,6,7,9]},"valueScope":"root",
             "actions":[[6,"b","a","multiply",3],[7,"c","b","divide",2]],
             "supportingRows":[[5,"a","prior","subtract",4],[9,"last","later","multiply",3]]}
            """)!.AsObject();
        var changed = context.DeepClone().AsObject();
        changed["actions"]![0]![0] = 5;
        Assert.Throws<PlanningConflictException>(() => PlanningBusinessReviewPresentation.RestoreValueRows(changed, split: true));
        PlanningBusinessReviewPresentation.RestoreValueRows(context, split: true);
        Assert.Equal(new[] { "a", "b", "c", "last" }, context["actions"]!.AsArray().Select(r => r!["id"]!.ToString()));
        Assert.Equal("later", context["actions"]![3]!["outputs"]![0]!["value"]![2]![0]![1]!.ToString());
    }

    [Fact]
    public async Task OrderedSpansKeepAbsolutePositionsAcrossSupportingReadsAndComposition()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        state.Construction!.Candidate!.Extension.Complete = true;
        var plan = state.Construction.Candidate.Plan;
        plan.Root.Tasks.Clear();
        for (var index = 1; index <= 66; index++)
            plan.Root.Tasks.Add(new() { Id = $"v{index}", Kind = "value", Objective = "Multiply", PreserveStep = true,
                Outputs = [new("result", new() { Kind = "arithmetic", Text = "multiply", Items = [
                    index == 1 ? new() { Kind = "number", Number = 1 } : new() { Kind = "output", Source = $"v{index - 1}", Port = "result" },
                    new() { Kind = "number", Number = 2 }] })] });
        plan.Root.Outputs = [new("balance", new() { Kind = "output", Source = "v66", Port = "result" })];
        Assert.Equal(3, PlanningCompactConstruction.RequiredReviewCalls(state));
        var (first, request) = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, true);
        Assert.Contains("Tasks 33 through 66 exist on later pages", request.Prompt);
        Assert.Equal(32, first["verification"]!["end"]!.GetValue<int>());
        Assert.Null(first["verification"]!["composition"]);
        Assert.Contains(first["actions"]!.AsArray(), item => item!["id"]!.ToString() == "v66");
        var issued = PlanningModelCalls.PrepareRequest(state, PlanningConstruction.GlobalPurpose,
            request.Prompt, request.StructuredOutputSchema!.AsObject(), null, null, out var map);
        var shown = PlanningRepairPatch.RequestContext(issued);
        Assert.Contains(PlanningBusinessReviewPresentation.SpanRows, issued.Prompt);
        Assert.Equal(Enumerable.Range(1, 32), shown["actions"]!.AsArray().Select(row => row![0]!.GetValue<int>()));
        var returned = Assert.Single(shown["supportingRows"]!.AsArray(), row => row![0]!.GetValue<int>() == 66)!;
        Assert.Equal(returned[1]!.ToString(), shown["recordedSequence"]!["returnedTask"]!.ToString());
        Assert.NotEqual("v66", returned[1]!.ToString());
        var canonical = PlanningModelCalls.CanonicalEvidenceRequest(new()
            { Id = issued.ClientRequestId!, Request = issued, EvidenceAddresses = map });
        var restored = PlanningRepairPatch.RequestContext(canonical);
        Assert.False(restored.ContainsKey("supportingRows"));
        Assert.Equal("v66", restored["recordedSequence"]!["returnedTask"]!.ToString());
        Assert.True(JsonNode.DeepEquals(first["verification"], restored["verification"]));
        Assert.Equal(first["actions"]!.AsArray().Select(a => a!["id"]!.ToString()),
            restored["actions"]!.AsArray().Select(a => a!["id"]!.ToString()));
        shown["supportingRows"]!.AsArray().RemoveAt(0);
        Assert.Throws<PlanningConflictException>(() => PlanningBusinessReviewPresentation.RestoreValueRows(shown, split: true));
        var last = PlanningBusinessProjection.Build(state, true, 64, 32, "receipt");
        var positions = last["verification"]!["positions"]!.AsArray();
        Assert.Equal(66, last["verification"]!["composition"]![0]!["count"]!.GetValue<int>());
        Assert.Equal(1, positions[0]!.GetValue<int>());
        Assert.Equal(66, positions[^1]!.GetValue<int>());
        Assert.Equal(last["actions"]!.AsArray().Select(a => a!["id"]!.ToString()), positions.Select(n => $"v{n}"));
    }

    [Fact]
    public void RetainedEvidenceFromEarlierPagesRoundTripsWithoutDroppingDependencies()
    {
        var evidence = new JsonObject();
        for (var i = 1; i <= 30; i++)
            evidence[$"e_{i}"] = new JsonObject
            {
                ["id"] = $"v_{i}", ["objective"] = $"subtract {i}", ["kind"] = "value", ["preserveStep"] = true,
                ["scope"] = "/root", ["phase"] = "tasks", ["scopes"] = new JsonArray(), ["dependsOn"] = new JsonArray(),
                ["outputs"] = new JsonArray(new JsonObject { ["name"] = "result", ["value"] = new JsonObject
                {
                    ["kind"] = "arithmetic", ["text"] = "subtract", ["items"] = new JsonArray(
                        new JsonObject { ["kind"] = "output", ["source"] = $"v_{i - 1}", ["port"] = "result" },
                        new JsonObject { ["kind"] = "number", ["number"] = i })
                } })
            };
        evidence["e_30"]!["dependsOn"] = new JsonArray("guard");
        var original = evidence.DeepClone();
        Assert.True(PlanningBusinessReviewPresentation.ShareValueEvidence(evidence));
        Assert.True(evidence.ToJsonString().Length < original.ToJsonString().Length / 2);
        Assert.True(JsonNode.DeepEquals(original["e_30"], evidence["e_30"]));
        PlanningBusinessReviewPresentation.RestoreValueEvidence(new JsonObject { ["evidence"] = evidence });
        Assert.True(JsonNode.DeepEquals(original, evidence));
        evidence["foreign"] = new JsonObject { ["valueStep"] = new JsonArray("unrelated") };
        Assert.False(PlanningBusinessReviewPresentation.ShareValueEvidence(evidence));
    }

    [Theory]
    [InlineData("conditional")]
    [InlineData("group")]
    [InlineData("foreach")]
    [InlineData("parallel")]
    [InlineData("sequence")]
    public async Task ControlDraftChoicesStayWithinTheProviderNestingLimit(string kind)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        state.Construction!.Candidate = null;
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        var step = state.Construction.Compact!.CurrentStep!;
        step.Kind = kind;
        step.CloseRequirementIds = [];
        var draft = PlanningConstruction.DraftRequest(state, false);
        var issued = PlanningModelCalls.PrepareRequest(state, PlanningConstruction.DraftPurpose, draft.Prompt, draft.StructuredOutputSchema!.AsObject());
        Assert.Empty(PlanningContractValidation.ValidateSchema(issued.StructuredOutputSchema!, true));
    }

    [Theory]
    [InlineData("group")]
    [InlineData("conditional")]
    [InlineData("sequence")]
    [InlineData("parallel")]
    [InlineData("foreach")]
    [InlineData("transform")]
    public async Task FocusedDraftKeepsTheSelectedControlAndAnExplicitWayBack(string kind)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        state.Construction!.Candidate = null;
        state.Construction.Compact!.CurrentStep!.Kind = kind;
        var full = PlanningCompactConstruction.DraftSchema(state);
        var narrow = PlanningCompactConstruction.DraftSchema(state, out _, bindingOnly: true);
        var offered = narrow.ToJsonString();
        Assert.True(offered.Length < full.ToJsonString().Length);
        Assert.Contains(kind == "group" ? "\"groups\"" : $"\"{kind}\"", offered);
        var unselected = kind == "parallel" ? "foreach" : "parallel";
        Assert.DoesNotContain(PlanningSchemaReferences.Walk(narrow, "", 0), node =>
            node.Schema["properties"]?["kind"]?["enum"] is JsonArray values && values.Any(v => v?.ToString() == unselected));
        Assert.Contains("\"always\"", offered);
        var schema = PlanningModelCalls.PrepareRequest(state, PlanningConstruction.DraftPurpose,
            "Draft.\n{}", narrow).StructuredOutputSchema!;
        Assert.Empty(PlanningContractValidation.ValidateSchema(schema, true));
        Assert.Contains(schema["properties"]!["choiceV1"]!["anyOf"]!.AsArray(), branch =>
            branch!["properties"]?["reselectStep"] is not null);
    }

    [Fact]
    public void NestedArrayActionUsesAReferenceToPreserveTheOriginalStrictDepth()
    {
        var deep = PlanningSchemas.String();
        for (var index = 0; index < 7; index++) deep = PlanningSchemas.Array(deep, 1, 2);
        var schema = PlanningSchemas.Object(("extension", PlanningSchemas.Nullable(deep)),
            ("commitments", PlanningSchemas.Nullable(deep.DeepClone().AsObject())),
            ("reselectStep", PlanningSchemas.Nullable(PlanningSchemas.String())));
        Assert.Empty(PlanningContractValidation.ValidateSchema(schema, true));
        var original = schema["properties"]!.DeepClone();
        PlanningActionWire.Project(schema);
        Assert.Empty(PlanningContractValidation.ValidateSchema(schema, true));
        Assert.NotNull(schema["$defs"]?["choice_extension"]);
        Assert.NotNull(schema["$defs"]?["choice_commitments"]);
        Assert.True(JsonNode.DeepEquals(original, PlanningActionWire.CanonicalSchema(schema)["properties"]));
    }
}
