using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Planning.Examples;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class CompactDraftReselectionTests
{
    private const string Reason = "The selected value kind cannot format the imported text; the missing prerequisite is an accepted formatted-text producer before the operation can bind its argument.";

    [Theory]
    [InlineData("open")]
    [InlineData("closed")]
    [InlineData("guarded")]
    [InlineData("loop")]
    [InlineData("cleanup")]
    [InlineData("other-block")]
    [InlineData("invalidated")]
    [InlineData("mixed-dependencies")]
    [InlineData("explicit-revision")]
    public async Task RelocationRequiresAnOfferedOpenSequenceOwningTheDependencies(string condition)
    {
        const string target = "/tasks/container/body";
        var (state, _) = await Ready();
        var construction = state.Construction!;
        var compact = construction.Compact!;
        var step = compact.CurrentStep!;
        var root = state.Plan!.Root;
        var producer = Assert.Single(root.Tasks);
        root.Tasks.Clear();
        var owner = new PlanTask { Id = "container", Kind = condition == "loop" ? "foreach" : "sequence",
            Body = new() { Tasks = [producer] }, Objective = "Prepare the retained value." };
        if (condition == "guarded") owner.Requires = new() { Kind = "boolean", Boolean = true };
        (condition == "cleanup" ? root.Always : root.Tasks).Add(owner);
        construction.OpenScopes = condition == "closed" ? ["/root"] : [target, "/root"];
        construction.ScopeCursor = construction.OpenScopes.Count - 1;
        var checkpoint = Assert.Single(construction.Checkpoints);
        checkpoint.Step = new() { BlockId = condition == "other-block" ? "earlier" : step.BlockId, Scope = target };
        if (condition == "invalidated") checkpoint.InvalidatedTaskIds = [producer.Id];
        step.DependencyTaskIds = condition == "mixed-dependencies" ? [producer.Id, owner.Id] : [producer.Id];
        if (condition == "explicit-revision") state.EditablePaths = ["/root/outputs/retained"];
        step.BaseHash = checkpoint.PlanHash = PlanningConstruction.Hash(state.Plan);
        state.Diagnostics = [new("CONSTRUCTION_TENTATIVE_SELECTION", "/step", "The selected dependencies are inside the sequence.")];
        var accepted = Accepted(state);
        var proposal = new JsonObject { ["reason"] = Reason, ["disposition"] = "relocate", ["dependencyScope"] = target, ["prerequisite"] = null };
        var schema = new JsonObject { ["properties"] = new JsonObject { ["reselectStep"] = new JsonObject { ["type"] = "object" } } };
        var oldSchema = schema.DeepClone().AsObject();
        PlanningCompactConstruction.ConstrainReselectionSchema(state, oldSchema, abandonOnly: true);
        Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ReadReselection(state, proposal, oldSchema));
        PlanningCompactConstruction.ConstrainReselectionSchema(state, schema);
        if (condition == "open")
        {
            var decision = PlanningCompactConstruction.ReadReselection(state, proposal, schema);
            PlanningCompactConstruction.Reselect(state, decision);
            Assert.Equal(target, compact.ReplacementScope);
            Assert.Equal(0, construction.ScopeCursor);
            Assert.Equal(["req_0"], compact.ReplacementRequirements);
            Assert.Equal(target, Assert.Single(compact.RejectedSteps)["dependencyScope"]!.ToString());
            Assert.Null(compact.CurrentStep);
        }
        else
        {
            Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ReadReselection(state, proposal, schema));
            Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.Reselect(state,
                proposal.Deserialize(PlanningJsonContext.Default.PlanningConstructionReselection)!));
            Assert.Same(step, compact.CurrentStep);
            Assert.Empty(compact.RejectedSteps);
        }
        Assert.Equal(accepted, Accepted(state));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OfferedRollbackInvalidatesOnlyDependentWorkAndRecoversItsIssuedRequest(bool retainedRequest)
    {
        const string defect = "The retained producer's interface prevents the required consumer binding.";
        var (state, runtime) = await Ready();
        state.Plan!.Root.Tasks.Add(new() { Id = "dependent", Kind = "value", Objective = "Retain the producer result.",
            Outputs = [new("copy", new() { Kind = "output", Source = "accepted", Port = "retained" })] });
        state.Plan.Root.Tasks.Add(new() { Id = "independent", Kind = "value", Objective = "Preserve unrelated text.",
            Outputs = [new("unchanged", new() { Kind = "string", Text = "Independent" })] });
        state.Construction!.Compact!.CurrentStep!.BaseHash = PlanningConstruction.Hash(state.Plan);
        var independent = JsonSerializer.Serialize(state.Plan.Root.Tasks[^1], PlanningJsonContext.Default.PlanTask);
        var requirements = JsonSerializer.Serialize(state.Requirements, PlanningJsonContext.Default.PlanningRequirements);
        var sources = JsonSerializer.Serialize(state.Construction.Compact.Sources, PlanningJsonContext.Default.ListPlanningConstructionSource);
        var request = PlanningConstruction.DraftRequest(state, repair: false);
        Assert.NotEqual("null", request.StructuredOutputSchema!["properties"]!["rollbackTask"]!["type"]?.ToString());
        string? issued = null;
        if (retainedRequest)
        {
            request = PlanningModelCalls.PrepareRequest(state, PlanningConstruction.DraftPurpose, request.Prompt, request.StructuredOutputSchema.AsObject(), null, null, out var evidenceAddresses);
            state.PendingCall = new() { Id = request.ClientRequestId!, Purpose = PlanningConstruction.DraftPurpose,
                Request = request, CorrectionAccounting = 0, EvidenceAddresses = evidenceAddresses };
            runtime.CaptureIssued(state.PendingCall);
            state.Construction.IssuedBaseHash = PlanningConstruction.Hash(state.Plan);
            state.ModelCalls++;
            issued = JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest);
            state = PlannerFixture.Clone(state);
        }
        var calls = state.ModelCalls;
        var corrections = state.ReplanAttempts;
        var response = Reselect(request);
        response["reselectStep"] = null; response["rollbackTask"] = "accepted"; response["rollbackReason"] = defect;
        runtime.Respond = (actual, _) =>
        {
            if (issued is not null) Assert.Equal(issued, JsonSerializer.Serialize(actual, PlanningJsonContext.Default.LLMRequest));
            Assert.Empty(PlanningContractValidation.ValidateInstance(response, actual.StructuredOutputSchema!));
            return new() { Json = response };
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Null(state.PendingCall);
        Assert.Equal(calls + (retainedRequest ? 0 : 1), state.ModelCalls);
        Assert.Equal(corrections, state.ReplanAttempts);
        Assert.Equal(independent, JsonSerializer.Serialize(Assert.Single(state.Plan!.Root.Tasks), PlanningJsonContext.Default.PlanTask));
        var invalidation = Assert.Single(state.Construction!.Invalidations);
        Assert.Equal(["accepted", "dependent"], invalidation.Tasks.Select(task => task.Id));
        Assert.Equal(defect, invalidation.Reason);
        Assert.Equal(requirements, JsonSerializer.Serialize(state.Requirements, PlanningJsonContext.Default.PlanningRequirements));
        Assert.Equal(sources, JsonSerializer.Serialize(state.Construction.Compact!.Sources, PlanningJsonContext.Default.ListPlanningConstructionSource));
        Assert.Null(state.Construction.Compact.CurrentStep);
    }


    [Theory]
    [InlineData(false, "operation")]
    [InlineData(true, "operation")]
    [InlineData(false, "transform")]
    [InlineData(true, "transform")]
    public async Task InitialDraftReselectionKeepsAcceptedWorkAndChargesOnceAcrossRecovery(bool interrupted, string replacementKind)
    {
        var (state, runtime) = await Ready();
        var accepted = Accepted(state);
        var calls = state.ModelCalls;
        string? issued = null;
        if (interrupted)
        {
            runtime.Respond = (_, _) => throw new OperationCanceledException();
            state = await Advance(state, runtime);
            Assert.NotNull(state.PendingCall);
            Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Required);
            state = PlannerFixture.Clone(state);
            state.Status = PlanningStatus.Generating;
            issued = JsonSerializer.Serialize(state.PendingCall!.Request, PlanningJsonContext.Default.LLMRequest);
            calls = state.ModelCalls;
        }
        runtime = new TestRuntime { Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningConstruction.DraftPurpose, purpose);
            Assert.Contains(PlanningCompactConstruction.ValueSemantics, request.StructuredOutputSchema!["description"]!.ToString(), StringComparison.Ordinal);
            Assert.Empty(PlanningContractValidation.ValidateSchema(request.StructuredOutputSchema, strict: true));
            Assert.Empty(PlanningContractValidation.ValidateInstance(Reselect(request), request.StructuredOutputSchema!));
            PlannerFixture.ObserveInputBudget(PlanningRequestMeasurements.Measure(request, purpose, 8000));
            return new() { Json = Reselect(request) };
        } };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(calls + (interrupted ? 0 : 1), state.ModelCalls);
        Assert.Equal(1, state.ReplanAttempts); Assert.Equal(1, state.Construction!.DraftCorrections);
        Assert.Equal(accepted, Accepted(state));
        Assert.Null(state.Construction.Candidate); Assert.Null(state.Construction.Compact!.CurrentStep);
        var rejected = Assert.Single(state.Construction.Compact.RejectedSteps);
        Assert.Equal(Reason, rejected["reason"]!.ToString());
        Assert.Contains(rejected["diagnostics"]!.AsArray(), diagnostic => diagnostic!["code"]!.ToString() == "CONSTRUCTION_TENTATIVE_SELECTION");
        Assert.Equal("/root", state.Construction.Compact.ReplacementScope);
        Assert.Equal(["req_0"], state.Construction.Compact.ReplacementRequirements);
        if (issued is not null)
            Assert.Equal(issued, JsonSerializer.Serialize(Assert.Single(runtime.Calls), PlanningJsonContext.Default.LLMRequest));

        foreach (var replacement in new[]
        {
            new PlanningConstructionStep { Scope = "/groups/elsewhere/body", Kind = "operation", RequirementIds = ["req_0"] },
            new PlanningConstructionStep { Scope = "/root", Kind = "operation", RequirementIds = ["another"] }
        })
            Assert.Contains(Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ValidateSelection(state, replacement)).Diagnostics,
                diagnostic => diagnostic.Code == "CONSTRUCTION_STEP_INVALID");
        state = PlannerFixture.Clone(state);
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningCompactConstruction.ImplementationPurpose, purpose);
            Assert.Contains(PlanningCompactConstruction.ValueSemantics, request.Prompt, StringComparison.Ordinal);
            var reselection = Context(request)["reselection"]!;
            Assert.Equal(Reason, reselection["reason"]!.ToString());
            Assert.Equal("/root", reselection["scope"]!.ToString());
            Assert.Equal(["req_0"], reselection["requirementIds"]!.AsArray().Select(id => id!.ToString()));
            var archived = "rejected:" + (state.Construction!.Compact!.RejectedSteps.Count - 1);
            Assert.Equal(runtime.EvidenceId(request, archived), reselection["evidence"]!.ToString());
            Assert.True(PlanningCompactConstruction.LoadEvidence(state, archived, out var evidence));
            Assert.True(JsonNode.DeepEquals(rejected, evidence));
            Assert.Empty(PlanningContractValidation.ValidateInstance(Wire(request, Selection(request, replacementKind)).Json!, request.StructuredOutputSchema!));
            var ceiling = PlanningConstructionPhasePolicies.Resolve(state.Request, purpose).MaxInputTokens;
            PlannerFixture.ObserveInputBudget(PlanningRequestMeasurements.Measure(request, purpose, ceiling));
            return Wire(request, Selection(request, replacementKind));
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(replacementKind == "operation" ? null : replacementKind, state.Construction!.Compact!.CurrentStep!.Kind);
        Assert.Equal(replacementKind != "operation", state.Construction.Compact.CurrentStep.DiscoveryComplete);
        Assert.Equal(1, state.ReplanAttempts); Assert.Equal(1, state.Construction.DraftCorrections);
        Assert.Equal(accepted, Accepted(state));
        if (replacementKind == "operation")
        {
            var discovery = PlanningCompactConstruction.DiscoveryContext(PlannerFixture.Clone(state));
            Assert.Equal(Reason, discovery["reselection"]?["reason"]?.ToString());
            Assert.Equal("rejected:0", discovery["reselection"]?["evidence"]?.ToString());
        }
        if (replacementKind == "transform")
        {
            var imported = Assert.Single(state.Construction.Compact.CurrentStep.Inputs);
            Assert.Equal("accepted", imported.Source); Assert.Equal("retained", imported.Port);
            runtime.Respond = (request, purpose) =>
            {
                Assert.Equal(PlanningConstruction.DraftPurpose, purpose);
                Assert.Equal(Reason, Context(request)["reselection"]?["reason"]?.ToString());
                var response = Reselect(request);
                response["reselectStep"] = null;
                response["extension"] = JsonSerializer.SerializeToNode(new PlanningConstructionExtension
                {
                    Scope = "/root", RequirementIds = ["req_0"], CompleteBlock = false, Tasks = [new()
                    {
                        Id = "formatted", Kind = "transform", Mode = "interpret", Objective = "Format the imported text for the next operation.",
                        Inputs = [new("text", new() { Kind = "output", Source = "accepted", Port = "retained" })],
                        ResultType = new() { Kind = "object", Fields = [new() { Name = "formattedText", Type = new() { Kind = "string" } }] }
                    }]
                }, PlanningJsonContext.Default.PlanningConstructionExtension);
                return Wire(request, response);
            };
            state = await Advance(state, runtime);
            Assert.Empty(state.Diagnostics);
            Assert.Equal("transform", Assert.Single(state.Construction!.Candidate!.Extension.Tasks).Kind);
            Assert.Equal("remaining", Assert.Single(state.Construction.Requirements).Status);
            Assert.Equal(1, state.ReplanAttempts); Assert.Equal(1, state.Construction.DraftCorrections);
            Assert.Equal(accepted, Accepted(state));
        }
    }

    [Theory]
    [InlineData("total")]
    [InlineData("draft")]
    [InlineData("policy")]
    [InlineData("revision")]
    public async Task InitialReselectionCannotExpandCorrectionOrRevisionAuthority(string restriction)
    {
        var (state, runtime) = await Ready();
        switch (restriction)
        {
            case "total": state.ReplanAttempts = state.Request.MaxReplanAttempts; break;
            case "draft": state.Construction!.DraftCorrections = state.Construction.Limits.MaxCorrectionsPerDraft; break;
            case "policy": state.Request.Options["automatic_correction"] = false; break;
            case "revision": state.EditablePaths = ["/root/outputs/retained"]; break;
        }
        Assert.False(PlanningCompactConstruction.CanReselectInitialDraft(state));
        Assert.Null(PlanningCompactConstruction.DraftSchema(state)["properties"]!["reselectStep"]);
        var accepted = Accepted(state); var corrections = state.ReplanAttempts; var draftCorrections = state.Construction!.DraftCorrections;
        runtime.Respond = (request, _) => new() { Json = Reselect(request) };
        state = await Advance(state, runtime);
        Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Code == "PLANNING_RESPONSE_INVALID");
        Assert.Equal(corrections, state.ReplanAttempts); Assert.Equal(draftCorrections, state.Construction!.DraftCorrections);
        Assert.NotNull(state.Construction.Compact!.CurrentStep);
        Assert.Empty(state.Construction.Compact.RejectedSteps);
        Assert.Equal(accepted, Accepted(state));
    }


    [Fact]
    public async Task RepeatedUnsupportedSelectionStopsWithoutChargingAnotherCorrection()
    {
        var (state, runtime) = await Ready();
        runtime.Respond = (request, _) => new() { Json = Reselect(request) };
        state = await Advance(state, runtime);
        runtime.Respond = (request, _) =>
        {
            var repeated = Selection(request, "value");
            repeated["step"]!["inputs"] = new JsonArray(new JsonObject
                { ["kind"] = "output", ["source"] = "accepted", ["port"] = "retained" });
            return Wire(request, repeated);
        };
        state = await Advance(state, runtime);
        runtime.Respond = (request, _) => new() { Json = Reselect(request) };
        state = await Advance(state, runtime);
        Assert.Equal(PlanningStatus.Stopped, state.Status);
        Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Code == "REPLAN_NO_PROGRESS");
        Assert.Equal(1, state.ReplanAttempts); Assert.Equal(1, state.Construction!.DraftCorrections);
        Assert.Single(state.Construction.Compact!.RejectedSteps);
    }

    [Fact]
    public async Task ReselectionAndPrerequisiteUnicodeBoundsFollowItsExactIssuedSchemaAfterRecovery()
    {
        var (state, runtime) = await Ready();
        runtime.Calls.Clear();
        var accepted = Accepted(state);
        var request = PlanningConstruction.DraftRequest(state, repair: false);
        request = PlanningModelCalls.PrepareRequest(state, PlanningConstruction.DraftPurpose, request.Prompt,
            request.StructuredOutputSchema!.AsObject(), null, null, out var evidenceAddresses);
        Assert.Equal(PlanningModelCalls.UnicodeStringLengths, request.StructuredOutputSchema!["$comment"]!.ToString());
        state.PendingCall = new() { Id = request.ClientRequestId!, Purpose = PlanningConstruction.DraftPurpose,
            Request = request, CorrectionAccounting = 0, EvidenceAddresses = evidenceAddresses };
        runtime.CaptureIssued(state.PendingCall);
        state.Construction!.IssuedBaseHash = PlanningConstruction.Hash(state.Plan);
        state.ModelCalls++;
        state = PlannerFixture.Clone(state);
        var exact = JsonSerializer.Serialize(state.PendingCall!.Request, PlanningJsonContext.Default.LLMRequest);
        var reason = new string('r', 511) + "\U0001F4A1";
        var need = new string('n', 255) + "\U0001F4A1";
        runtime.Respond = (issued, _) =>
        {
            Assert.Equal(exact, JsonSerializer.Serialize(issued, PlanningJsonContext.Default.LLMRequest));
            var response = Reselect(issued);
            response["reselectStep"] = new JsonObject
            {
                ["reason"] = reason, ["disposition"] = "suspend", ["prerequisite"] = new JsonObject
                {
                    ["need"] = need, ["expectedType"] = JsonSerializer.SerializeToNode(new TaskType { Kind = "string" }, PlanningJsonContext.Default.TaskType),
                    ["evidenceAddresses"] = new JsonArray("requirement:req_0")
                }
            };
            return Wire(issued, response);
        };
        state = await Advance(state, runtime);
        Assert.Equal(accepted, Accepted(state));
        Assert.Single(runtime.Calls);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(1, state.ReplanAttempts);
        Assert.Equal(reason, Assert.Single(state.Construction!.Compact!.RejectedSteps)["reason"]!.ToString());
        Assert.Equal(need, Assert.Single(state.Construction.Compact.SuspendedSteps!).Prerequisite.Need);
        Assert.Null(state.Construction.Compact.CurrentStep);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NestedPrerequisiteTypesRetainExplicitBoundsAndCanOmitUnspecifiedBounds(bool bounded)
    {
        var (state, runtime) = await Ready();
        var request = PlanningConstruction.DraftRequest(state, repair: false);
        var schema = request.StructuredOutputSchema!.AsObject();
        var response = Reselect(request);
        response["reselectStep"] = new JsonObject
        {
            ["reason"] = Reason, ["disposition"] = "suspend", ["prerequisite"] = new JsonObject
            {
                ["need"] = "Obtain the ordered groups of row positions.", ["evidenceAddresses"] = new JsonArray("requirement:req_0"),
                ["expectedType"] = JsonSerializer.SerializeToNode(new TaskType
                {
                    Kind = "array", Items = new() { Kind = "array", MaxItems = bounded ? 0 : null, Items = new() { Kind = "integer" } }
                }, PlanningJsonContext.Default.TaskType)
            }
        };
        var wire = PlanningCorpus.Transport(response, schema, schema)!;
        var decision = wire["reselectStep"]!;
        var outer = decision["prerequisite"]!["expectedType"]!.AsObject();
        outer.Remove("minItems");
        outer.Remove("maxItems");
        var inner = outer["items"]!.AsObject();
        if (!bounded) { inner.Remove("minItems"); inner.Remove("maxItems"); }
        Assert.Empty(PlanningContractValidation.ValidateInstance(wire, schema));
        runtime.Respond = (_, _) => new() { Json = wire };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        var expected = Assert.Single(state.Construction!.Compact!.SuspendedSteps!).Prerequisite.ExpectedType;
        Assert.Null(expected.MaxItems);
        Assert.Equal(bounded ? 0 : (int?)null, expected.Items!.MaxItems);
        Assert.Equal("integer", expected.Items.Items!.Kind);
        inner["minItems"] = null;
        inner["maxItems"] = -1;
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(wire, schema));
    }

    private static async Task<(PlanningSession State, TestRuntime Runtime)> Ready()
    {
        var runtime = new TestRuntime { Respond = (request, _) => Wire(request, new()
        {
            ["evidenceRequests"] = null, ["clarifications"] = null, ["clauses"] = new JsonArray(new JsonObject { ["text"] = Context(request)["sources"]![0]!["text"]!.DeepClone(),
                ["kind"] = "requirement", ["inputs"] = new JsonArray(), ["outputs"] = new JsonArray() })
        }) };
        var state = await Advance(PlannerFixture.Capture(new() { Request = new() { TenantId = "draft-reselection",
            Prompt = "Preserve the supplied text and perform the requested operation.", Options = new() { ["automatic_correction"] = true } } }), runtime);
        Assert.Empty(state.Diagnostics);
        state.Catalog = await runtime.DiscoverAsync(state.Request, PlannerFixture.Ct);
        state.Plan = new() { Root = new() { Tasks = [new() { Id = "accepted", Kind = "value", Objective = "Preserve the exact supplied text.",
            Outputs = [new("retained", new() { Kind = "string", Text = "Original text" })] }] } };
        state.Construction!.Checkpoints.Add(new() { Sequence = 1, PlanHash = PlanningConstruction.Hash(state.Plan),
            TaskIds = ["accepted"], RequirementIds = ["req_0"] });
        state.Construction.Compact!.CurrentStep = new() { Id = "tentative", BaseHash = PlanningConstruction.Hash(state.Plan), Scope = "/root",
            Kind = "value", Objective = "Format the imported text for the next operation.", RequirementIds = ["req_0"],
            Inputs = [new() { Kind = "output", Source = "accepted", Port = "retained" }], InputTaskIds = ["accepted"], DiscoveryComplete = true };
        state.Construction.Compact.Blocks = [new() { Id = "fixture_block", Objective = state.Request.Prompt,
            RequirementIds = ["req_0"], ExpectedResults = ["The requested result preserves its original meaning."],
            SuccessCriteria = ["The implementation fulfills the complete original requirement."] }];
        state.Construction.Compact.CurrentBlockId = "fixture_block";
        state.Construction.Compact.CurrentStep!.BlockId = "fixture_block";
        state.Construction.Compact.CurrentStep.Objective = state.Construction.Compact.Blocks[0].Objective;
        state.Construction.Compact.CurrentStep.ExpectedOutputs = state.Construction.Compact.Blocks[0].ExpectedResults.ToList();
        return (state, runtime);
    }
    private static Task<PlanningSession> Advance(PlanningSession state, TestRuntime runtime) =>
        new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
    private static string Accepted(PlanningSession state) => new JsonObject
    {
        ["plan"] = JsonSerializer.SerializeToNode(state.Plan, PlanningJsonContext.Default.TaskPlan),
        ["requirements"] = JsonSerializer.SerializeToNode(state.Requirements, PlanningJsonContext.Default.PlanningRequirements),
        ["checkpoints"] = JsonSerializer.SerializeToNode(state.Construction!.Checkpoints, PlanningJsonContext.Default.ListPlanningConstructionCheckpoint)
    }.ToJsonString();
    private static JsonObject Context(LLMRequest request) => JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!.AsObject();
    private static LLMResponse Wire(LLMRequest request, JsonObject response) => new()
    { Json = PlanningCorpus.Transport(response, request.StructuredOutputSchema!.AsObject(), request.StructuredOutputSchema.AsObject()) };
    private static JsonObject Reselect(LLMRequest request)
    {
        var action = new JsonObject { ["reason"] = Reason, ["disposition"] = "abandon", ["prerequisite"] = null };
        var response = PlanningCorpus.Transport(new JsonObject { ["reselectStep"] = action.DeepClone() },
            request.StructuredOutputSchema!.AsObject(), request.StructuredOutputSchema.AsObject())!.AsObject();
        // Deliberately preserve the attempted action in the authority-denial
        // cases, so the issued schema itself rejects this unavailable action.
        response["reselectStep"] = action;
        return response;
    }
    private static JsonObject Selection(LLMRequest request, string kind = "operation") => new()
    {
        ["baseHash"] = request.StructuredOutputSchema!["properties"]!["baseHash"]!["enum"]![0]!.DeepClone(), ["evidenceRequests"] = null, ["clarifications"] = null,
        ["step"] = new JsonObject { ["scope"] = "/root", ["kind"] = kind == "operation" ? null : kind, ["operationIds"] = new JsonArray(), ["closeScopes"] = null, ["groupId"] = null, ["prerequisites"] = null,
            ["inputs"] = kind == "transform" ? new JsonArray(new JsonObject
                { ["kind"] = "output", ["source"] = "accepted", ["port"] = "retained" }) : new JsonArray(), ["dependencyTaskIds"] = new JsonArray(),
            ["closeRequirementIds"] = new JsonArray(), ["outputNames"] = new JsonArray() }
    };
}
