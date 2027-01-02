using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Planning.Examples;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class BusinessReviewProtocolTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task BlockCompletionReviewIdentifiesOutstandingCallerReturns(bool completeBlock, bool global)
    {
        var (state, _) = await Ready();
        var candidate = state.Construction!.Candidate!;
        candidate.Extension.CompleteBlock = completeBlock;
        state.Construction.Compact!.CurrentStep!.CloseRequirementIds = [];
        state.Requirements!.Outputs = [
            new() { Name = "first", Type = new() { Kind = "number" } },
            new() { Name = "second", Type = new() { Kind = "number" } },
            new() { Name = "optional", Required = false, Type = new() { Kind = "number" } }
        ];
        candidate.Plan.Root.Outputs.Add(new("first", new() { Kind = "output", Source = "compute", Port = "result" }));

        var (context, request) = HybridWorkflowPlanner.CreateConstructionReviewRequest(PlannerFixture.Clone(state), global);
        var claims = context["claims"]!;
        Assert.False(claims["workflowComplete"]!.GetValue<bool>());
        if (completeBlock && !global)
        {
            Assert.True(claims["completeBlock"]!.GetValue<bool>());
            Assert.Equal("second", Assert.Single(claims["unboundRequiredReturns"]!.AsArray())!.ToString());
            Assert.Contains("deferred to an open scope", request.Prompt);
        }
        else
        {
            Assert.Null(claims["completeBlock"]);
            Assert.Null(claims["unboundRequiredReturns"]);
        }
    }

    [Fact]
    public async Task RecoveredIdenticalRejectionDoesNotBuyAnotherVerdict()
    {
        var (state, runtime) = await Ready();
        runtime.Respond = (_, _) => new() { Json = Change() };
        state = await Advance(state, runtime);
        var candidate = state.Construction!.Candidate!;
        Assert.Single(candidate.Reviews);
        // Simulate recovery of the candidate and receipt before routing its diagnostic.
        candidate.Diagnostics.Clear();
        state.Diagnostics.Clear();
        state = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Single(runtime.Calls);
        Assert.Single(state.Construction!.Candidate!.Reviews);
        Assert.Contains(state.Diagnostics, d => d.Code == "CONSTRUCTION_BUSINESS_REVIEW");
        Assert.False(state.Construction.Candidate.BusinessReviewed);
    }

    [Fact]
    public async Task RejectedCandidateWithNewOperatorGuidanceReceivesOneFreshReview()
    {
        var (state, runtime) = await Ready(advisoryOptimization: true);
        runtime.Respond = (_, _) => new() { Json = Change() };
        state = await Advance(state, runtime);
        var originalHash = state.Construction!.Candidate!.Hash;
        Assert.False(HybridWorkflowPlanner.TryPrepareClarifiedBusinessReview(state, state.Construction.Candidate));
        state.Construction.RevisionGuidance = "The caller compares the received result after return.";
        runtime.Respond = (request, _) =>
        {
            Assert.Contains(state.Construction.RevisionGuidance, request.Prompt);
            return new() { Json = Change() };
        };
        var reviewed = await Advance(state, runtime);
        var candidate = reviewed.Construction!.Candidate!;
        Assert.Equal(originalHash, candidate.Hash);
        Assert.Equal(2, candidate.Reviews.Count(row => row["outcome"]?.ToString() == "needs_change"));
        Assert.False(candidate.BusinessReviewed);
        Assert.False(HybridWorkflowPlanner.TryPrepareClarifiedBusinessReview(reviewed, candidate));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BusinessReviewReceivesTheOperatorsScopedReturnClarification(bool global)
    {
        var (state, _) = await Ready();
        var original = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, global);
        const string guidance = "Bind both receipt paths. The caller downloads and compares the bytes after return.";
        state.Construction!.RevisionGuidance = guidance;
        var clarified = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, global);
        Assert.Equal(guidance, clarified.Context["revisionGuidance"]!.ToString());
        Assert.Contains(guidance, clarified.Request.Prompt);
        Assert.Contains("every check assigned to the workflow", clarified.Request.Prompt);
        Assert.Null(original.Context["revisionGuidance"]);
        Assert.True(JsonNode.DeepEquals(original.Context["requirements"], clarified.Context["requirements"]));
        Assert.True(JsonNode.DeepEquals(original.Request.StructuredOutputSchema, clarified.Request.StructuredOutputSchema));
    }

    [Theory]
    [InlineData("current_block", PlanningConstruction.LocalPurpose)]
    [InlineData("completed_workflow", PlanningConstruction.GlobalPurpose)]
    public async Task IssuedReviewPacksValuesWithoutChangingEvidenceOrVerdictSchema(string review, string purpose)
    {
        var (state, _) = await Ready();
        var guard = JsonNode.Parse("""
            {"kind":"predicate","predicate":"and","items":[
                {"kind":"present","source":"reopened"},
                {"kind":"predicate","predicate":"equal","items":[
                    {"kind":"field","port":"digest","items":[{"kind":"output","source":"reopened","port":null}]},
                    {"kind":"at_index","items":[{"kind":"input","source":"digests"},{"kind":"index"}]}
                ]}
            ]}
            """)!;
        var renderedGuard = JsonNode.Parse("""
            ["predicate","and",[["present","reopened"],["predicate","equal",[
                ["field","digest",[["output","reopened",null]]],["at_index",[["input","digests"],["index"]]]
            ]]]]
            """)!;
        var options = JsonNode.Parse("""{"kind":"object","members":[{"name":"enabled","value":{"kind":"boolean","boolean":false}},{"name":"digest","value":{"kind":"null"}}]}""")!;
        var unusual = JsonNode.Parse("""{"kind":"number","number":0,"otherSlot":"retained"}""")!;
        var actions = new JsonArray(Enumerable.Range(0, 36).Select(index => (JsonNode)new JsonObject
        {
            ["id"] = $"publish_{index}", ["kind"] = "value", ["scope"] = "/root",
            ["evidence"] = $"task:publish_{index}", ["after"] = new JsonArray("reopened"),
            ["requires"] = guard.DeepClone(), ["condition"] = guard.DeepClone(),
            ["arguments"] = new JsonArray(new JsonObject { ["name"] = "options", ["value"] = options.DeepClone() },
                new JsonObject { ["name"] = "unusual", ["value"] = unusual.DeepClone() })
        }).ToArray());
        var context = new JsonObject
        {
            ["review"] = review, ["actions"] = actions,
            ["requirements"] = new JsonArray(new JsonObject { ["id"] = "work", ["original"] = "Publish after verified reopening.", ["evidence"] = "requirement:work" }),
            ["scopes"] = new JsonArray(new JsonObject { ["id"] = "/root", ["evidence"] = "scope:/root",
                ["open"] = false, ["cleanup"] = new JsonArray("dispose"), ["outputs"] = new JsonArray() }),
            ["publicOutputs"] = new JsonArray(new JsonObject { ["name"] = "download", ["value"] = new JsonObject
                { ["kind"] = "output", ["source"] = "publish_0", ["port"] = "downloadPath" } }),
            ["evidence"] = new JsonObject { ["task:reopened"] = new JsonObject { ["exact"] = guard.DeepClone() } }
        };
        var schema = HybridWorkflowPlanner.ConstructionReviewSchema(context);
        var serialized = context.ToJsonString();
        var original = PlanningCompactConstruction.Request("Review the behavior.", context, schema, purpose);
        var compact = PlanningModelCalls.PrepareRequest(state, purpose, original.Prompt, schema, null, null, out var map);
        var canonical = PlanningModelCalls.CanonicalEvidenceRequest(new() { Id = compact.ClientRequestId!, Request = compact, EvidenceAddresses = map });
        var issued = JsonNode.Parse(compact.Prompt[(compact.Prompt.LastIndexOf('\n') + 1)..])!;
        var shown = JsonNode.Parse(canonical.Prompt[(canonical.Prompt.LastIndexOf('\n') + 1)..])!;

        Assert.Equal(serialized, context.ToJsonString());
        Assert.Equal(PlanningConstructionPhasePolicies.Resolve(state.Request, purpose).OutputTokens, compact.MaxTokens);
        Assert.True(compact.Prompt.Length < original.Prompt.Length);
        Assert.Empty(PlanningContractValidation.ValidateSchema(compact.StructuredOutputSchema!.AsObject(), strict: true));
        Assert.Equal(issued["actions"]![0]!["id"]!.ToString(), issued["publicOutputs"]![0]!["value"]![1]!.ToString());
        Assert.Equal("task:reopened", map!.Addresses[issued["actions"]![0]!["requires"]![2]![0]![1]!.ToString()]);
        Assert.True(JsonNode.DeepEquals(renderedGuard, shown["actions"]![0]!["requires"]));
        Assert.True(JsonNode.DeepEquals(renderedGuard, shown["actions"]![0]!["condition"]));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""["object",[["enabled",["boolean",false]],["digest",["null"]]]]"""),
            shown["actions"]![0]!["arguments"]![0]!["value"]));
        Assert.True(JsonNode.DeepEquals(unusual, shown["actions"]![0]!["arguments"]![1]!["value"]));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""["output","publish_0","downloadPath"]"""), shown["publicOutputs"]![0]!["value"]));
        Assert.True(JsonNode.DeepEquals(context["evidence"], shown["evidence"]));
        Assert.Equal("reopened", shown["actions"]![0]!["after"]![0]!.ToString());
        Assert.Equal("dispose", shown["scopes"]![0]!["cleanup"]![0]!.ToString());
        Assert.Equal("Publish after verified reopening.", shown["requirements"]![0]!["original"]!.ToString());
    }

    [Fact]
    public async Task OversizedBusinessRepairPacksCollectedValuesAndKeepsItsEditScope()
    {
        var (state, _) = await Ready();
        var flattened = JsonNode.Parse("""
            {"kind":"flatten","items":[{"kind":"output","source":"review","port":"observations"}],
             "members":[],"text":null,"number":null,"boolean":null,"port":null,"source":null,"predicate":null}
            """)!;
        var unfamiliar = flattened.DeepClone().AsObject();
        unfamiliar["version"] = 2;
        var scope = new JsonObject { ["allowedPaths"] = new JsonArray("/tasks/final/condition") };
        var context = new JsonObject
        {
            ["review"] = "current_block", ["repair"] = scope.DeepClone(),
            ["actions"] = new JsonArray(Enumerable.Range(0, 100).Select(i => (JsonNode)new JsonObject
            {
                ["id"] = $"check_{i}", ["items"] = flattened.DeepClone(), ["condition"] = unfamiliar.DeepClone()
            }).ToArray())
        };
        var schema = JsonNode.Parse("""{"type":"object","properties":{"answer":{"type":"string"}},"required":["answer"],"additionalProperties":false}""")!.AsObject();
        var original = PlanningCompactConstruction.Request("Review the current finding.", context, schema, "replan");
        var issued = PlanningModelCalls.PrepareRequest(state, "replan", original.Prompt, schema, null, null, out _);
        var shown = PlanningRepairPatch.RequestContext(issued);

        Assert.True(issued.Prompt.Length < original.Prompt.Length);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""["flatten",[["output","review","observations"]]]"""),
            shown["actions"]![0]!["items"]));
        Assert.True(JsonNode.DeepEquals(unfamiliar, shown["actions"]![0]!["condition"]));
        Assert.True(JsonNode.DeepEquals(scope, shown["repair"]));
        var shortRequest = PlanningModelCalls.PrepareRequest(state, "replan", "Review the finding.\n{}", schema, null, null, out _);
        Assert.True(JsonNode.DeepEquals(shortRequest.StructuredOutputSchema, issued.StructuredOutputSchema));
        Assert.True(JsonNode.DeepEquals(flattened, context["actions"]![0]!["items"]));
    }

    [Fact]
    public void SmallReviewKeepsItsNamedValues()
    {
        const string prompt = "Review the behavior.\n" + """{"review":"current_block","actions":[{"condition":{"kind":"boolean","boolean":true}}]}""";
        Assert.Equal(prompt, PlanningBusinessReviewPresentation.CompactValues(prompt));
    }

    [Theory]
    [InlineData("current_block")]
    [InlineData("completed_workflow")]
    public void PriorFindingsReferenceOnlyIdenticalObligationsVisibleInTheIssuedReview(string review)
    {
        var source = new JsonObject { ["id"] = "work", ["original"] = new string('a', 1000), ["evidence"] = "requirement:work" };
        var policy = new JsonObject { ["id"] = "policy", ["text"] = new string('b', 1000) };
        var previous = source.DeepClone(); previous["original"] = "An earlier version of this obligation.";
        var obligations = new JsonArray(source.DeepClone(), previous.DeepClone(), policy.DeepClone());
        var context = new JsonObject { ["review"] = review, ["requirements"] = new JsonArray(source), ["globalConstraints"] = new JsonArray(policy),
            ["priorConcerns"] = new JsonArray(new JsonObject { ["obligations"] = obligations, ["before"] = "bound", ["current"] = "bound" }) };
        var prompt = "Review the retained findings.\n" + context.ToJsonString();
        var packed = PlanningBusinessReviewPresentation.CompactValues(prompt);
        Assert.True(packed.Length < prompt.Length);
        var shown = JsonNode.Parse(packed[(packed.LastIndexOf("\n{", StringComparison.Ordinal) + 1)..])!;
        var result = shown["priorConcerns"]![0]!["obligations"]!;
        Assert.Equal("/requirements/0", result[0]!["presentedAt"]!.ToString());
        Assert.Equal("work", result[0]!["id"]!.ToString());
        Assert.True(JsonNode.DeepEquals(source, shown["requirements"]![0]));
        Assert.True(JsonNode.DeepEquals(previous, result[1]));
        Assert.Equal("/globalConstraints/0", result[2]!["presentedAt"]!.ToString());
        Assert.True(JsonNode.DeepEquals(policy, shown["globalConstraints"]![0]));
    }

    [Theory]
    [InlineData("current_block")]
    [InlineData("completed_workflow")]
    public void RepeatedReviewFieldsResolveAtTheirOwnUseSitesAndKeepRepairedValues(string review)
    {
        var instruction = string.Concat(Enumerable.Repeat("Compare the reopened slide and its source observation. ", 32));
        var original = new JsonObject { ["review"] = review, ["actions"] = new JsonArray(), ["scopes"] = new JsonArray() };
        var actions = original["actions"]!.AsArray();
        foreach (var id in new[] { "original", "corrected", "repaired" })
        {
            var text = id == "repaired" ? instruction + "Retain the changed chart value." : instruction;
            actions.Add(new JsonObject { ["id"] = id, ["evidence"] = "task:" + id, ["instruction"] = text,
                ["outputs"] = new JsonArray(new JsonObject { ["name"] = "report", ["value"] = new JsonArray("string", text) }) });
        }
        original["scopes"]!.AsArray().Add(new JsonObject { ["id"] = "/root", ["evidence"] = "scope:/root",
            ["outputs"] = actions[0]!["outputs"]!.DeepClone() });
        var prompt = "Review the observed values.\n" + original.ToJsonString();
        var compact = PlanningBusinessReviewPresentation.CompactValues(prompt);
        Assert.True(compact.Length < prompt.Length);
        var shown = JsonNode.Parse(compact[(compact.LastIndexOf("\n{", StringComparison.Ordinal) + 1)..])!;
        foreach (var (section, index, field) in new[] { ("actions", 1, "instruction"), ("actions", 1, "outputs"), ("scopes", 0, "outputs") })
        {
            Assert.Equal("/actions/0/" + field, shown[section]![index]![field]!["presentedAt"]!.ToString());
            Assert.True(JsonNode.DeepEquals(original[section]![index]![field], shown["actions"]![0]![field]));
            Assert.Equal(original[section]![index]!["evidence"]!.ToString(), shown[section]![index]!["evidence"]!.ToString());
        }
        Assert.True(JsonNode.DeepEquals(actions[2], shown["actions"]![2]));
        PlanningBusinessReviewPresentation.RestoreSharedFields(shown.AsObject());
        Assert.True(JsonNode.DeepEquals(original, shown));
        Assert.Equal(prompt, "Review the observed values.\n" + original.ToJsonString());
    }

    [Fact]
    public async Task AdaptiveIndivisibleReviewFailsClosedBeforeDispatch()
    {
        var (state, _) = await Ready();
        var guard = new CompactDeferredBindingTests.RejectInference();
        var runtime = new TestRuntime(new() { LLMClient = guard, McpClientFactory = new InMemoryMcpClientFactory() });
        var accepted = PlanningConstruction.Hash(state.Plan);
        state.Construction!.Candidate = PlanningConstruction.Apply(state, new()
        {
            Scope = "/root", RequirementIds = ["work"], CompleteBlock = true,
            Tasks = [new() { Id = "observation", Kind = "value",
                Outputs = [new("result", new() { Kind = "string", Text = new string('z', 60_000) })] }]
        });
        var calls = state.ModelCalls;
        state = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Code == "CONSTRUCTION_REVIEW_INCONCLUSIVE");
        Assert.Empty(runtime.Calls);
        Assert.Null(state.PendingCall);
        Assert.Null(state.ApprovedHash);
        Assert.Equal(calls, state.ModelCalls);
        Assert.Equal(0, guard.Calls);
        Assert.Equal(accepted, PlanningConstruction.Hash(state.Plan));
    }

    [Fact]
    public void RepeatedReviewInvocationsRoundTripWithTheirOwnOrderPortsScopesAndFailureBehavior()
    {
        var actions = new JsonArray();
        for (var index = 0; index < 32; index++)
        {
            var id = $"ref{index}";
            actions.Add(new JsonObject
            {
                ["kind"] = "operation", ["id"] = id, ["evidence"] = id, ["effect"] = "write",
                ["scope"] = index == 12 ? "/other" : "/root", ["onFailure"] = index == 8 ? "stop" : "propagate",
                ["arguments"] = new JsonArray(
                    new JsonObject { ["name"] = "token", ["value"] = new JsonArray("output", $"ref{index - 1}", index == 5 ? "new" : "token") },
                    new JsonObject { ["name"] = "account", ["value"] = new JsonArray("output", "fixed", "account") })
            });
        }
        var original = new JsonObject { ["review"] = "completed_workflow", ["actions"] = actions };
        var prompt = PlanningBusinessReviewPresentation.CompactValues("Review.\n" + original.ToJsonString());
        Assert.Contains(PlanningBusinessReviewPresentation.RowGuide, prompt);
        var shown = JsonNode.Parse(prompt[(prompt.LastIndexOf('\n') + 1)..])!.AsObject();
        Assert.Equal(0, shown["actions"]![2]![1]!.GetValue<int>());
        Assert.Equal("fixed", shown["actions"]![2]![2]!.ToString());
        foreach (var index in new[] { 5, 8, 12 }) Assert.IsType<JsonObject>(shown["actions"]![index]);
        var malformed = shown.DeepClone().AsObject();
        malformed["actions"]![2]![1] = 2;
        Assert.Throws<PlanningConflictException>(() => PlanningBusinessReviewPresentation.RestoreActions(malformed));
        PlanningBusinessReviewPresentation.RestoreActions(shown);
        Assert.True(JsonNode.DeepEquals(original, shown));
    }

    [Fact]
    public void OriginalFieldsThatResemblePresentationPointersKeepTheirLiteralValue()
    {
        var meaning = new string('x', 1600);
        var context = new JsonObject { ["review"] = "current_block", ["actions"] = new JsonArray(
            new JsonObject { ["meaning"] = meaning }, new JsonObject { ["meaning"] = meaning },
            new JsonObject { ["inputMeaning"] = new JsonObject { ["presentedAt"] = "/actions/0/meaning" } }) };
        var prompt = "Review documented contracts.\n" + context.ToJsonString();
        Assert.Equal(prompt, PlanningBusinessReviewPresentation.CompactValues(prompt));
    }

    [Theory]
    [InlineData("current_block")]
    [InlineData("completed_workflow")]
    public void RepeatedOperationMeaningAndPortsAreShownOnceInTheIssuedReview(string review)
    {
        JsonObject Action(string id, string version, string port) => new()
        {
            ["id"] = id, ["kind"] = "operation", ["operation"] = "read", ["contract"] = "contract:read@" + version,
            ["meaning"] = new string('m', 600), ["ports"] = new JsonArray(new JsonObject { ["name"] = port }),
            ["arguments"] = new JsonObject { ["path"] = id }, ["scope"] = id + "-scope"
        };
        var actions = new JsonArray(Action("first", "v1", "value"), Action("second", "v1", "value"),
            Action("differentPort", "v1", "extra"), Action("otherVersion", "v2", "value"));
        var context = new JsonObject { ["review"] = review, ["actions"] = actions };
        var original = "Review the actions.\n" + context.ToJsonString();
        var prompt = PlanningPromptPresentation.ShareDuplicateContractSchemas(original);
        var shown = JsonNode.Parse(prompt[(prompt.IndexOf('\n') + 1)..])!;
        var second = shown["actions"]![1]!;
        Assert.Equal("/actions/0", (string?)second["contractDetailsAt"]);
        var source = PlanningSchemaReferences.Read(shown.AsObject(), second["contractDetailsAt"]!.ToString())!;
        foreach (var field in new[] { "meaning", "ports" })
        {
            Assert.Null(second[field]);
            Assert.True(JsonNode.DeepEquals(actions[1]![field], source[field]));
        }
        foreach (var field in new[] { "id", "scope", "operation", "contract", "arguments" })
            Assert.True(JsonNode.DeepEquals(actions[1]![field], second[field]));
        foreach (var index in new[] { 0, 2, 3 })
            Assert.True(JsonNode.DeepEquals(actions[index], shown["actions"]![index]));
        Assert.Equal(prompt, PlanningPromptPresentation.ShareDuplicateContractSchemas(prompt));
        Assert.True(prompt.Length < original.Length);
    }

    [Fact]
    public async Task PartialContributionsKeepOriginalClosuresOpenWithinTheSelectedBusinessBlock()
    {
        var (state, runtime) = await Ready();
        state.Construction!.Compact!.CurrentStep!.CloseRequirementIds.Clear();
        state.Construction.Candidate!.Extension.CompleteBlock = false;
        state.Construction.Candidate.Extension.ContinueInScope = "/root";
        runtime.Respond = (_, _) => throw new InvalidOperationException("These technical contributions defer review to a coherent block or finalization.");
        state = await Advance(state, runtime);
        Assert.Null(state.Construction!.Candidate);
        Assert.False(PlanningCompactConstruction.RequirementCompletionClaimed(state, "work"));
        Assert.True(PlanningCompactConstruction.CanClaimRequirementCompletion(state, "work"));
        Assert.NotEqual("closed", state.Construction.Requirements.Single(requirement => requirement.Id == "work").Status);
        var row = PlanningCompactConstruction.OriginalRequirementRows(state).Single(item => item!["id"]!.ToString() == "work")!;
        Assert.False(row["acceptedProgress"]!["completionClaimPendingReview"]!.GetValue<bool>());
        state.Construction.Compact!.CurrentStep = null;
        var schema = PlanningCompactConstruction.ImplementationSchema(state);
        var choices = Nodes(schema).OfType<JsonObject>().Select(node => node["properties"]?["closeRequirementIds"])
            .OfType<JsonObject>().SelectMany(Values).ToArray();
        Assert.Contains("work", choices);
        Assert.DoesNotContain("later", choices);

        IEnumerable<string> Values(JsonNode node)
        {
            if (node is JsonObject obj && obj["$ref"] is JsonValue reference)
            {
                Assert.True(PlanningConstruction.TryPointer(schema, reference.ToString()[1..], out var resolved));
                return Values(resolved!);
            }
            return Nodes(node).OfType<JsonObject>().SelectMany(obj => obj["enum"] as JsonArray ?? [])
                .OfType<JsonValue>().Select(value => value.TryGetValue<string>(out var text) ? text : null).OfType<string>();
        }
        static IEnumerable<JsonNode> Nodes(JsonNode node)
        {
            yield return node;
            var children = node is JsonObject obj ? obj.Select(pair => pair.Value) : node is JsonArray array ? array : [];
            foreach (var child in children.OfType<JsonNode>()) foreach (var nested in Nodes(child)) yield return nested;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LocalReviewCanCiteAnExistingReturnDownstreamOfThePendingProducer(bool connected)
    {
        var (state, runtime) = await Ready();
        var construction = state.Construction!;
        var draft = construction.Candidate!;
        state.Requirements!.Outputs = [new() { Name = "answer", Type = new() { Kind = "number" } }];
        construction.Compact!.CurrentStep!.CloseRequirementIds.Clear();
        construction.Compact.CurrentStep.OutputNames = ["answer"];
        draft.Extension.CompleteBlock = false;
        draft.Extension.ContinueInScope = "/root";
        draft.Plan.Root.Outputs = [new("answer", connected ? new() { Kind = "output", Source = "compute", Port = "result" }
            : new() { Kind = "number", Number = 1 })];
        draft.Extension.Outputs = draft.Plan.Root.Outputs;
        draft.Hash = PlanningConstruction.Hash(draft.Plan);
        state = await Advance(state, runtime);
        construction = state.Construction!;
        var baseline = PlanningConstruction.Hash(state.Plan);
        construction.Compact!.CurrentStep = new() { Id = "claim", BlockId = construction.Compact.CurrentBlockId, Kind = "close",
            Scope = "/root", RequirementIds = ["work"], BaseHash = baseline, Objective = "Complete the calculation.", DiscoveryComplete = true };
        construction.Candidate = PlanningConstruction.Apply(state, new() { Scope = "/root", RequirementIds = ["work"], CompleteBlock = true });
        PlanningCompactConstruction.StageCommitments(state, null, construction.Candidate);
        runtime.Respond = (_, _) =>
        {
            var change = Change();
            change["decision"]!["targets"] = new JsonArray("compute", "output:answer");
            return new() { Json = change };
        };
        state = await Advance(Clone(state), runtime);
        var candidate = state.Construction!.Candidate!;
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        Assert.False(candidate.BusinessReviewed);
        if (!connected)
        {
            Assert.Null(candidate.AuthorizedPaths);
            Assert.Contains(state.Diagnostics, d => d.Code == "BUSINESS_REVIEW_REQUIRED");
            return;
        }
        Assert.Equal(["/tasks/compute/outputs/result"], candidate.AuthorizedPaths);
        Assert.Equal("output:answer", Assert.Single(candidate.Reviews.Last()["readOnlyTargets"]!.AsArray())!.ToString());
        Assert.Contains(state.Diagnostics, d => d.Code == "CONSTRUCTION_BUSINESS_REVIEW");
    }

    [Theory]
    [InlineData("reviewed")]
    [InlineData("stale")]
    public async Task PendingRepairDoesNotGrantAuthorityOverReviewedOrChangedCheckpointEvidence(string change)
    {
        var (state, runtime) = await Ready();
        state.Construction!.Compact!.CurrentStep!.CloseRequirementIds = [];
        state.Construction.Candidate!.Extension.CompleteBlock = false;
        state.Construction.Candidate.Extension.ContinueInScope = "/root";
        state = await Advance(state, runtime);
        var checkpoint = Assert.Single(state.Construction!.Checkpoints);
        if (change == "reviewed") checkpoint.Fragment["businessReviewPending"] = false;
        else checkpoint.Fragment["tasks"]![0]!["objective"] = "A different retained implementation.";
        state.Requirements!.Outputs = [new() { Name = "result", Type = new() { Kind = "number" } }];
        state.Construction.Compact!.CurrentStep = new() { BlockId = state.Construction!.Compact!.CurrentBlockId, Id = "complete", Kind = "close", Scope = "/root", RequirementIds = ["work", "later"],
            CloseRequirementIds = ["work", "later"], CloseScopes = ["/root"], OutputNames = ["result"],
            Objective = "Return the computed result.", BaseHash = PlanningConstruction.Hash(state.Plan), DiscoveryComplete = true };
        state.Construction.Candidate = PlanningConstruction.Apply(state, new() { Scope = "/root", RequirementIds = ["work", "later"],
            Outputs = [new("result", new() { Kind = "output", Source = "compute", Port = "result" })], CloseScopes = ["/root"], CompleteBlock = true, Complete = true });
        runtime.Respond = (_, _) => new() { Json = Change() };
        state = await Advance(state, runtime);
        Assert.Null(state.Construction!.Candidate!.AuthorizedPaths);
        Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Code == "BUSINESS_REVIEW_REQUIRED");
        Assert.Equal(0, state.ReplanAttempts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MaintainedRealFindingRepairsEarlierPendingCheckpointAndPreservesIndependentWork(bool downstream)
    {
        var (state, runtime) = await Ready();
        state.Requirements!.Outputs = [new() { Name = "result", Type = new() { Kind = "number" } }];
        var candidate = state.Construction!.Candidate!;
        candidate.Plan.Root.Tasks[0].Outputs[0].Value.Items[1].Number = 3;
        if (downstream)
        {
            candidate.Plan.Root.Tasks.Add(new() { Id = "consumer", Kind = "value", Objective = "Use the computed result unchanged.",
                Outputs = [new("result", new() { Kind = "output", Source = "compute", Port = "result" })] });
            candidate.TaskIds.Add("consumer");
        }
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        state.Construction.Compact!.CurrentStep!.CloseRequirementIds = [];
        candidate.Extension.CompleteBlock = false;
        candidate.Extension.ContinueInScope = "/root";
        state = await Advance(state, runtime); // Technical acceptance deliberately precedes business review.
        state.Construction!.Compact!.CurrentStep = new() { BlockId = state.Construction!.Compact!.CurrentBlockId, Id = "independent", Kind = "value", Scope = "/root", RequirementIds = ["later"],
            Objective = "Build the independent numeric result.", BaseHash = PlanningConstruction.Hash(state.Plan), DiscoveryComplete = true };
        state.Construction.Candidate = PlanningConstruction.Apply(state, new() { CompleteBlock = false, Scope = "/root", RequirementIds = ["later"], Tasks = [new()
        { Id = "independent", Kind = "value", Objective = "Keep the independent constant.", Outputs = [new("value", new() { Kind = "number", Number = 42 })] }] });
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            return new() { Json = Report("ok") };
        };
        state = await Advance(state, runtime);
        var independent = state.Construction!.Checkpoints[1];
        var independentHash = independent.PlanHash; var independentBytes = independent.Fragment["tasks"]!.ToJsonString();
        state.Construction.Compact!.CurrentStep = new() { BlockId = state.Construction!.Compact!.CurrentBlockId, Id = "complete", Kind = "close", Scope = "/root", RequirementIds = ["work", "later"],
            CloseRequirementIds = ["work", "later"], CloseScopes = ["/root"], OutputNames = ["result"],
            Objective = "Return the doubled input.", BaseHash = PlanningConstruction.Hash(state.Plan), DiscoveryComplete = true };
        state.Construction.Candidate = PlanningConstruction.Apply(state, new() { Scope = "/root", RequirementIds = ["work", "later"],
            Outputs = [new("result", new() { Kind = "output", Source = downstream ? "consumer" : "compute", Port = "result" })], CloseScopes = ["/root"], CompleteBlock = true, Complete = true });
        var consumerBytes = downstream ? PlanningConstruction.TaskNode(state.Construction.Candidate.Plan.Root.Tasks[1]).ToJsonString() : null;
        var reviews = 0;
        runtime.Respond = (request, purpose) =>
        {
            if (purpose == "replan")
            {
                var context = PlanningRepairPatch.RequestContext(request);
                Assert.NotNull(context["defectProgress"]);
                var slot = context["repair"]!["slots"]!.AsArray().Single(slot => slot!["location"]!.ToString() == "/tasks/compute/outputs/result")!;
                return new() { Json = PlanningCorpus.Transport(new JsonObject { ["patch"] = new JsonObject { ["edits"] = new JsonArray(new JsonObject
                { ["slot"] = slot["id"]!.DeepClone(), ["action"] = "replace", ["value"] = new JsonObject { ["kind"] = "arithmetic", ["text"] = "multiply",
                    ["items"] = new JsonArray(new JsonObject { ["kind"] = "input", ["source"] = "x" }, new JsonObject { ["kind"] = "number", ["number"] = 2 }) } }) } },
                    request.StructuredOutputSchema!.AsObject(), request.StructuredOutputSchema.AsObject()) };
            }
            Assert.Equal(PlanningConstruction.GlobalPurpose, purpose);
            reviews++;
            var report = reviews == 1 ? Change() : Report("ok");
            if (reviews == 1 && downstream) report["decision"]!["targets"]!.AsArray().Add((JsonNode?)JsonValue.Create("consumer"));
            return new() { Json = report };
        };
        state = await Advance(state, runtime);
        Assert.Contains("/tasks/compute/outputs/result", state.Construction!.Candidate!.AuthorizedPaths!);
        state = await Advance(Clone(state), runtime);
        Assert.Equal(1, state.ReplanAttempts); Assert.Empty(state.Diagnostics);
        Assert.Equal(2, state.Construction!.Candidate!.Plan.Root.Tasks[0].Outputs[0].Value.Items[1].Number);
        if (downstream)
        {
            Assert.Equal(consumerBytes, PlanningConstruction.TaskNode(state.Construction.Candidate.Plan.Root.Tasks[1]).ToJsonString());
            Assert.False(state.Construction.Candidate.BusinessReviewed);
        }
        state = await Advance(Clone(state), runtime);
        Assert.Equal(PlanningStatus.FinalReview, state.Status);
        Assert.Equal(2, reviews); Assert.Equal(3, state.ModelCalls);
        Assert.Contains("compute", state.Construction!.Checkpoints[0].InvalidatedTaskIds);
        Assert.Empty(state.Construction.Checkpoints[1].InvalidatedTaskIds);
        Assert.Equal(independentHash, state.Construction.Checkpoints[1].PlanHash);
        Assert.Equal(independentBytes, state.Construction.Checkpoints[1].Fragment["tasks"]!.ToJsonString());
        PlanningArtifactApproval.Verify(state);
        var document = new GnOuGo.Flow.Core.Compilation.WorkflowCompiler().Compile(GnOuGo.Flow.Core.Parsing.WorkflowParser.Parse(state.Yaml!));
        var engine = new WorkflowEngine();
        var result = await engine.ExecuteAsync(document.Workflows[document.Entrypoint!], new JsonObject { ["x"] = 7 }, TestContext.Current.CancellationToken);
        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(14, result.Outputs!["result"]!.GetValue<int>());
    }

    [Fact]
    public async Task VerdictSchemaExcludesEmptyActionsAndUnsupportedContextAddresses()
    {
        var (state, _) = await Ready();
        var (context, request) = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, global: false);
        var schema = request.StructuredOutputSchema!;
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(Report("ok"), schema));
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(Change(), schema));
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(Context("task:compute"), schema));
        foreach (var invalid in new JsonNode[]
        {
            new JsonObject(), new JsonObject { ["decision"] = null },
            new JsonObject { ["decision"] = new JsonObject { ["verdict"] = "needs_change", ["reason"] = "Missing input", ["obligations"] = new JsonArray(), ["targets"] = new JsonArray("compute") } },
            Context("task:compute please inspect its argument"), Context("task:missing"),
            Change(target: "task:compute"), Change(target: "missing"),
            new JsonObject { ["decision"] = new JsonObject { ["verdict"] = "ok", ["reason"] = "Fine", ["contextRequests"] = new JsonArray("task:compute") } }
        }) Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(invalid, schema));
        Assert.DoesNotContain("acknowledgments", schema.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("sourceCoverage", context.ToJsonString(), StringComparison.Ordinal);
        Assert.True(Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(
            PlanningModelCalls.PrepareRequest(state, PlanningConstruction.LocalPurpose, request.Prompt, schema.AsObject()),
            PlanningJsonContext.Default.LLMRequest)) < 13_197);
    }

    [Fact]
    public async Task FindingsOfferOnlyCanonicalOriginalAndImplementationIds()
    {
        var (state, runtime) = await Ready();
        var (context, request) = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, global: false);
        var branches = request.StructuredOutputSchema!["properties"]!["decision"]!["anyOf"]!.AsArray();
        var change = Assert.Single(branches, branch => branch?["properties"]?["verdict"]?["enum"]?[0]?.ToString() == "needs_change")!;
        Assert.Equal(new[] { "later", "work" }, change["properties"]!["obligations"]!["items"]!["enum"]!.AsArray().Select(id => id!.ToString()));
        Assert.Contains("compute", change["properties"]!["targets"]!["items"]!["enum"]!.AsArray().Select(id => id!.ToString()));
        Assert.DoesNotContain("task:compute", change["properties"]!["targets"]!["items"]!["enum"]!.AsArray().Select(id => id!.ToString()));
        runtime.Respond = (issued, _) =>
        {
            Assert.Empty(PlanningModelCalls.ValidateResponseFindings(runtime.WireResponse(issued, Change()), issued.StructuredOutputSchema!));
            return new() { Json = Change() };
        };
        state = await Advance(state, runtime);
        Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Code == "CONSTRUCTION_BUSINESS_REVIEW" && diagnostic.Location == "/tasks/compute");
        Assert.Equal(0, state.ReplanAttempts);
        Assert.NotNull(state.Construction!.Candidate);
        foreach (var collection in new[] { "requirements", "globalConstraints" }) context.Remove(collection);
        var noOriginal = HybridWorkflowPlanner.ConstructionReviewSchema(context);
        Assert.DoesNotContain(noOriginal["properties"]!["decision"]!["anyOf"]!.AsArray(), branch =>
            branch?["properties"]?["verdict"]?["enum"]?[0]?.ToString() == "needs_change");
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(Report("ok"), noOriginal));
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(Context("task:compute"), noOriginal));
    }

    [Fact]
    public async Task ProjectionKeepsActualArgumentsAndOriginalMeaningWithoutSchemaTreesOrLabels()
    {
        var (state, _) = await Ready();
        var originalDescription = "Accept a pull request identity, not its repository identity. Append to the local report; never overwrite it.";
        var capability = new PlanningCapability
        {
            Id = "record_subject", Version = "one", StepType = "mcp.call", Server = "records", Method = "record", EffectKind = "write",
            Description = originalDescription,
            InputSchema = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject
            {
                ["subject"] = new JsonObject { ["type"] = "string", ["description"] = "The pull request identity." },
                ["unused"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(new string('z', 40_000)) }
            }, ["required"] = new JsonArray("subject"), ["additionalProperties"] = false },
            OutputSchema = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject
            {
                ["flat"] = new JsonObject { ["type"] = "string", ["description"] = "Only visible flat text." },
                ["complete"] = new JsonObject { ["type"] = new JsonArray("object", "null"), ["description"] = "The complete observation, including its page identity and continuation." }
            }, ["additionalProperties"] = false }
        };
        state.Catalog!.Capabilities.Add(capability); state.Catalog.AllowedStepTypes.Add("mcp.call"); state.Discovery.Resolved.Add(capability);
        var plan = state.Construction!.Candidate!.Plan;
        plan.Root.Tasks.Insert(0, new() { Id = "observe", Kind = "operation", Operation = capability.Id,
            Objective = "This label claims the repository is good enough.", Inputs = [new("subject", new() { Kind = "string", Text = "pr/7" })] });
        plan.Root.Tasks.Add(new() { Id = "consume", Kind = "value", Objective = "Retain the complete observation.", Outputs = [new("observation", new() { Kind = "output", Source = "observe", Port = "complete" })] });
        state.Construction.Candidate.TaskIds.AddRange(["observe", "consume"]);
        state.Construction.Candidate.Hash = PlanningConstruction.Hash(plan);
        var originalContract = JsonSerializer.Serialize(capability, PlanningJsonContext.Default.PlanningCapability);
        var projection = PlanningBusinessProjection.Build(state, global: false);
        var operation = projection["actions"]!.AsArray().Single(action => action!["id"]!.ToString() == "observe")!;
        Assert.Equal(originalDescription, operation["meaning"]!.ToString());
        Assert.Equal("pr/7", operation["arguments"]![0]!["value"]!["text"]!.ToString());
        Assert.Equal("write", operation["effect"]!.ToString());
        Assert.DoesNotContain("label claims", projection.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(new string('z', 100), projection.ToJsonString(), StringComparison.Ordinal);
        var output = operation["ports"]!.AsArray().Single(port => port!["direction"]!.ToString() == "output")!;
        Assert.Equal("complete", output["name"]!.ToString());
        Assert.Equal("The complete observation, including its page identity and continuation.", output["description"]!.ToString());
        Assert.Equal(new[] { "object", "null" }, output["type"]!.AsArray().Select(type => type!.ToString()));
        Assert.Equal(originalContract, JsonSerializer.Serialize(capability, PlanningJsonContext.Default.PlanningCapability));
        Assert.StartsWith("contract:", operation["contract"]!.ToString(), StringComparison.Ordinal);
        Assert.StartsWith("port-page:", operation["outputDirectory"]!.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosedBoundaryReviewIncludesPreviouslyAcceptedPendingBehavior(bool ancestorCleanup)
    {
        var (state, _) = await Ready();
        var candidate = state.Construction!.Candidate!;
        var computation = candidate.Plan.Root.Tasks.Single();
        state.Plan!.Root.Tasks = [new() { Id = "sequence", Kind = "sequence", Objective = "Compute the bounded result.", Body = new() { Tasks = [computation] } }];
        if (ancestorCleanup)
        {
            state.Plan.Root.Tasks.Insert(0, new() { Id = "audit_source", Kind = "value", Objective = "Retain the caller value for finalization.",
                Outputs = [new("value", new() { Kind = "input", Source = "x" })] });
            state.Plan.Root.Always = [new() { Id = "audit_finalization", Kind = "value", Objective = "Record the supplied value even on failure.",
                Outputs = [new("value", new() { Kind = "output", Source = "audit_source", Port = "value" })] }];
        }
        state.Construction.OpenScopes.Add("/tasks/sequence/body");
        var scope = "/tasks/sequence/body";
        var step = state.Construction.Compact!.CurrentStep!;
        step.Scope = scope; step.Kind = "close"; step.BaseHash = PlanningConstruction.Hash(state.Plan);
        step.CloseRequirementIds = [];
        state.Construction.Checkpoints.Add(new() { Sequence = 1, TaskIds = ["compute"], RequirementIds = ["work"],
            Step = new() { Scope = scope }, Fragment = new JsonObject { ["businessReviewPending"] = true } });
        candidate = PlanningConstruction.Apply(state, new() { Scope = scope, CloseScopes = [scope], RequirementIds = ["work"] });
        state.Construction.Candidate = candidate;
        Assert.Empty(TaskPlanCompiler.ValidateConstruction(candidate.Plan, state.Catalog!, state.Request,
            candidate.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics);
        var projection = PlanningBusinessProjection.Build(state, global: false);
        Assert.Contains(projection["actions"]!.AsArray(), action => action!["id"]!.ToString() == "compute");
        Assert.Contains(projection["actions"]!.AsArray(), action => action!["id"]!.ToString() == "sequence");
        Assert.Equal(new[] { "work", "later" }, projection["requirements"]!.AsArray().Select(original => original!["id"]!.ToString()));
        Assert.False(projection["scopes"]!.AsArray().Single(row => row!["id"]!.ToString() == scope)!["open"]!.GetValue<bool>());
        var root = Assert.Single(projection["scopes"]!.AsArray(), row => row!["id"]!.ToString() == "/root")!;
        Assert.True(root["open"]!.GetValue<bool>());
        Assert.Empty(projection["claims"]!["completedRequirements"]!.AsArray());
        Assert.False(projection["claims"]!["workflowComplete"]!.GetValue<bool>());
        if (ancestorCleanup)
        {
            Assert.Equal("audit_finalization", Assert.Single(root["cleanup"]!.AsArray())!.ToString());
            Assert.Contains(projection["actions"]!.AsArray(), action => action!["id"]!.ToString() == "audit_finalization");
            Assert.Contains(projection["actions"]!.AsArray(), action => action!["id"]!.ToString() == "audit_source");
        }
        else Assert.Empty(root["cleanup"]!.AsArray());
    }

    [Fact]
    public async Task RepairEvidenceCanReadNewMaterialOrReconsiderAnExistingFindingWithoutMixingThem()
    {
        var (state, runtime) = await Ready(advisoryOptimization: true);
        runtime.Respond = (request, _) => new() { Json = Context(runtime.EvidenceId(request, "task:compute")) };
        state = await Advance(state, runtime);
        Assert.NotNull(state.Construction!.Evidence!["task:compute"]);
        runtime.Respond = (_, _) => new() { Json = Change() };
        state = await Advance(state, runtime);
        Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Code == "CONSTRUCTION_BUSINESS_REVIEW");

        var context = new JsonObject
        {
            ["repair"] = new JsonObject { ["contracts"] = new JsonArray(new JsonObject { ["evidence"] = "input:x" }) }
        };
        var schema = PlanningSchemas.Object(("evidenceRequests", PlanningSchemas.Type("null")));
        PlanningCompactConstruction.ConstrainDraftEvidence(state, context, schema);
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(new JsonObject { ["evidenceRequests"] = new JsonArray("task:compute") }, schema));
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(new JsonObject { ["evidenceRequests"] = new JsonArray("input:x") }, schema));
        Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(new JsonObject { ["evidenceRequests"] = new JsonArray("task:compute", "input:x") }, schema));
        Assert.True(HybridWorkflowPlanner.TryPrepareBusinessReviewReconsideration(state, ["task:compute"]));
    }

    [Fact]
    public async Task ContextRetrievalDoesNotSpendSameEvidenceInterpretationReconsideration()
    {
        var (state, runtime) = await Ready();
        var acceptedHash = PlanningConstruction.Hash(state.Plan);
        var candidateHash = state.Construction!.Candidate!.Hash;
        var judges = 0;
        runtime.Respond = (request, purpose) =>
        {
            if (purpose == "replan")
            {
                var evidence = new JsonObject { ["evidenceRequests"] = new JsonArray(runtime.EvidenceId(request, "task:compute")) };
                if (request.StructuredOutputSchema?["properties"]?["baseHash"]?["enum"]?[0] is { } baseline)
                    evidence["baseHash"] = baseline.DeepClone();
                return new() { Json = PlanningCorpus.Transport(evidence, request.StructuredOutputSchema!.AsObject(), request.StructuredOutputSchema.AsObject()) };
            }
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            var context = PromptContext(request);
            judges++;
            var response = judges switch { 1 => Context(runtime.EvidenceId(request, "task:compute")), 2 => Change(), 3 => Report("ok"), _ => throw new InvalidOperationException("Unexpected extra business review.") };
            if (judges == 3)
            {
                Assert.Null(context["interpretationReconsideration"]);
                var concern = Assert.Single(context["priorConcerns"]!.AsArray())!;
                Assert.Equal("work", Assert.Single(concern["obligations"]!.AsArray())!["id"]!.ToString());
                Assert.Single(concern["targets"]!.AsArray());
                Assert.True(JsonNode.DeepEquals(concern["before"], concern["current"]));
                Assert.Null(concern["priorReport"]); Assert.Null(concern["instruction"]);
                Assert.Equal(candidateHash, state.Construction!.Candidate!.Hash);
            }
            Assert.Empty(PlanningModelCalls.ValidateResponseFindings(runtime.WireResponse(request, response), request.StructuredOutputSchema!));
            return new() { Json = response };
        };
        state = await Advance(state, runtime); // The fragment needs exact context.
        Assert.NotNull(state.Construction!.Evidence!["task:compute"]);
        Assert.DoesNotContain(state.Construction.Candidate!.Reviews, row => row["outcome"]?.ToString() == "reconsideration_issued");
        state = Clone(state);
        state = await Advance(state, runtime); // Received but mistaken business interpretation.
        Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Code == "CONSTRUCTION_BUSINESS_REVIEW");
        Assert.Equal(acceptedHash, PlanningConstruction.Hash(state.Plan));
        state = await Advance(state, runtime); // Existing correction evidence-only action contests it.
        Assert.True(HybridWorkflowPlanner.HasPendingBusinessReconsideration(state),
            string.Join("; ", state.Diagnostics.Select(diagnostic => diagnostic.Code + ": " + diagnostic.Message)));
        Assert.Equal(candidateHash, state.Construction!.Candidate!.Hash);
        Assert.Equal(0, state.ReplanAttempts);
        state = Clone(state);
        state = await Advance(state, runtime); // Same plan/evidence, interpreted correctly.
        Assert.Equal(3, judges);
        Assert.Equal(4, state.ModelCalls);
        Assert.Equal(0, state.ReplanAttempts);
        Assert.Null(state.Construction!.Candidate);
        Assert.Equal(candidateHash, PlanningConstruction.Hash(state.Plan));
        var checkpoint = Assert.Single(state.Construction.Checkpoints);
        Assert.NotNull(HybridWorkflowPlanner.ReviewedCheckpoint(state, checkpoint));
        var ok = checkpoint.Reviews.Single(row => row["outcome"]?.ToString() == "ok");
        Assert.Equal("ok", ok["rawResponse"]!["decision"]!["verdict"]!.ToString());
        Assert.Contains(checkpoint.Reviews, row => row["outcome"]?.ToString() == "needs_context");
        Assert.Contains(checkpoint.Reviews, row => row["outcome"]?.ToString() == "needs_change");
        Assert.Single(checkpoint.Reviews, row => row["outcome"]?.ToString() == "reconsideration_issued");
    }

    [Theory]
    [InlineData("claims")]
    [InlineData("source")]
    [InlineData("response")]
    [InlineData("request")]
    public async Task AcceptedReviewCannotAuthorizeChangedFactsOrInventedReceipt(string change)
    {
        var (state, runtime) = await Ready();
        runtime.Respond = (_, _) => new() { Json = Report("ok") };
        state = await Advance(state, runtime);
        var checkpoint = Assert.Single(state.Construction!.Checkpoints);
        Assert.NotNull(HybridWorkflowPlanner.ReviewedCheckpoint(state, checkpoint));
        var row = checkpoint.Reviews.Single(review => review["outcome"]?.ToString() == "ok");
        if (change == "claims") checkpoint.Step!.Objective = "Different claimed business action";
        if (change == "source") state.Construction.Compact!.Sources[0].Text += "changed";
        if (change == "response") row["rawResponse"]!["decision"]!["reason"] = "A fabricated report";
        if (change == "request") row["requestHash"] = new string('a', 64);
        Assert.Null(HybridWorkflowPlanner.ReviewedCheckpoint(state, checkpoint));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeveralSmallFragmentsCanShareOneFinalBusinessReviewBeforeApproval(bool reconsiderAcceptedFinding)
    {
        var (state, runtime) = await Ready();
        state.Requirements!.Outputs = [new() { Name = "result", Type = new() { Kind = "number" } }];
        var selected = state.Construction!.Compact!.CurrentStep!;
        selected.RequirementIds = ["work", "later"]; selected.CloseRequirementIds = ["work", "later"]; selected.OutputNames = ["result"];
        selected.Objective = "Compute both requested results and return the final number.";
        state.Construction.Candidate!.Extension.CompleteBlock = false;
        state.Construction.Candidate.Extension.ContinueInScope = "/root";
        var globalCalls = 0;
        runtime.Respond = (request, purpose) =>
        {
            if (purpose == "replan")
            {
                Assert.True(reconsiderAcceptedFinding);
                Assert.True(PlanningRepairPatch.Issued(request.StructuredOutputSchema!.AsObject()));
                Assert.NotNull(PlanningRepairPatch.RequestContext(request)["repair"]!["slots"]);
                return new() { Json = PlanningCorpus.Transport(new JsonObject { ["evidenceRequests"] = new JsonArray("task:compute") },
                    request.StructuredOutputSchema.AsObject(), request.StructuredOutputSchema.AsObject()) };
            }
            Assert.Equal(PlanningConstruction.GlobalPurpose, purpose);
            globalCalls++;
            var context = PromptContext(request);
            Assert.Equal("completed_workflow", context["review"]!.ToString());
            Assert.Equal(new[] { runtime.EvidenceId(request, "task:compute"), runtime.EvidenceId(request, "task:finish") }, context["actions"]!.AsArray().Select(action => action!["id"]!.ToString()));
            Assert.Equal(new[] { "work", "later" }, context["requirements"]!.AsArray().Select(original => original!["id"]!.ToString()));
            Assert.Equal(runtime.EvidenceId(request, "task:finish"), context["publicOutputs"]![0]!["value"]!["source"]!.ToString());
            return new() { Json = reconsiderAcceptedFinding && globalCalls == 1 ? Change() : Report("ok") };
        };
        state = await Advance(state, runtime);
        Assert.Empty(runtime.Calls);
        Assert.Single(state.Construction!.Checkpoints);
        Assert.Equal(selected.Id, state.Construction.Compact!.CurrentStep!.Id);
        state.Construction.Candidate = PlanningConstruction.Apply(state, new() { Scope = "/root", ContinueInScope = "/root", RequirementIds = ["later"], Tasks = [new()
        {
            Id = "finish", Kind = "value", Objective = "Add one to the doubled value.", Outputs = [new("result", new() { Kind = "arithmetic", Text = "add", Items =
                [new() { Kind = "output", Source = "compute", Port = "result" }, new() { Kind = "number", Number = 1 }] })]
        }] });
        state = await Advance(state, runtime);
        Assert.Empty(runtime.Calls);
        Assert.Equal(2, state.Construction!.Checkpoints.Count);
        Assert.All(state.Construction.Checkpoints, checkpoint => Assert.Equal(selected.Id, checkpoint.Step!.Id));
        Assert.Equal(selected.Id, state.Construction.Compact!.CurrentStep!.Id);
        state.Construction.Candidate = PlanningConstruction.Apply(state, new() { Scope = "/root", RequirementIds = ["work", "later"],
            Outputs = [new("result", new() { Kind = "output", Source = "finish", Port = "result" })], CloseScopes = ["/root"], CompleteBlock = true, Complete = true });
        state = await Advance(state, runtime);
        if (reconsiderAcceptedFinding)
        {
            Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Code == "CONSTRUCTION_BUSINESS_REVIEW");
            var unchanged = state.Construction!.Candidate!.Hash;
            state = await Advance(Clone(state), runtime);
            Assert.True(HybridWorkflowPlanner.HasPendingBusinessReconsideration(state));
            state = await Advance(Clone(state), runtime);
            Assert.Equal(unchanged, PlanningConstruction.Hash(state.Plan));
            Assert.Equal(0, state.ReplanAttempts);
        }
        Assert.Equal(reconsiderAcceptedFinding ? 3 : 1, runtime.Calls.Count);
        Assert.Equal(reconsiderAcceptedFinding ? 3 : 1, state.ModelCalls);
        Assert.Equal(PlanningStatus.FinalReview, state.Status);
        Assert.NotNull(state.Graph); Assert.NotNull(state.Yaml);
        Assert.True(HybridWorkflowPlanner.ConstructionArtifactReviewValid(state));
        PlanningArtifactApproval.Verify(state);
        var global = state.Construction!.Checkpoints[^1].Reviews.Single(review => review["outcome"]?.ToString() == "ok");
        global["purpose"] = PlanningConstruction.LocalPurpose;
        Assert.False(HybridWorkflowPlanner.ConstructionArtifactReviewValid(state));
        Assert.Throws<PlanningConflictException>(() => PlanningArtifactApproval.Verify(state));
    }

    internal static async Task<(PlanningSession State, TestRuntime Runtime)> Ready(bool advisoryOptimization = false)
    {
        const string first = "Double the supplied number. ";
        const string later = "The later independent result will be added next.";
        var state = new PlanningSession { Request = new() { TenantId = "business-review", Prompt = first + later,
            MaxModelCalls = 64, MaxReplanAttempts = 4, Generation = new("medium", 32_000, 8_192),
            Options = new() { ["automatic_correction"] = true } } };
        if (advisoryOptimization) state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        PlanningSessionCreation.Capture(state);
        var runtime = new TestRuntime();
        state.Catalog = await runtime.DiscoverAsync(state.Request, TestContext.Current.CancellationToken);
        state.Requirements = new() { Inputs = [new() { Name = "x", Type = new() { Kind = "number" } }], Outputs = [],
            Outcomes = [new("work", first), new("later", later)] };
        var compact = state.Construction!.Compact!;
        compact.Sources.Add(new() { Id = "request:0", Kind = "page", Indexed = true, Inputs = [], Outputs = [], Text = first + later, Version = Fingerprint(first + later) });
        compact.Sources.Add(new() { Id = "request:0:clause:0", Kind = "requirement", Indexed = true, Inputs = [], Outputs = [], Text = first, Version = Fingerprint(first) });
        compact.Sources.Add(new() { Id = "request:0:clause:1", Kind = "requirement", Indexed = true, Inputs = [], Outputs = [], Text = later, Version = Fingerprint(later) });
        compact.RequirementSources["work"] = ["request:0:clause:0"]; compact.RequirementSources["later"] = ["request:0:clause:1"];
        state.Construction.Requirements = [new() { Id = "work" }, new() { Id = "later" }];
        state.Plan = new() { Inputs = state.Requirements.Inputs.ToList() };
        PlanningCompactConstruction.SelectBlock(state, new JsonObject
        {
            ["objective"] = first, ["requirementIds"] = new JsonArray("work"),
            ["informationNeeds"] = new JsonArray("The supplied number"), ["expectedResults"] = new JsonArray("The doubled number"),
            ["dependencies"] = new JsonArray(), ["successCriteria"] = new JsonArray("The result is twice the supplied number")
        });
        compact.CurrentStep = new() { BlockId = compact.CurrentBlockId, Id = "calculation", BaseHash = PlanningConstruction.Hash(state.Plan), Scope = "/root", Kind = "value",
            Objective = "Compute the actual doubled number.", RequirementIds = ["work"], CloseRequirementIds = ["work"], DiscoveryComplete = true };
        state.Construction.Candidate = PlanningConstruction.Apply(state, new() { Scope = "/root", RequirementIds = ["work"], CompleteBlock = true, Tasks = [new()
        {
            Id = "compute", Kind = "value", Objective = "Double the caller number.", Outputs = [new("result", new() { Kind = "arithmetic", Text = "multiply",
                Items = [new() { Kind = "input", Source = "x" }, new() { Kind = "number", Number = 2 }] })]
        }] });
        Assert.Empty(TaskPlanCompiler.ValidateConstruction(state.Construction.Candidate.Plan, state.Catalog, state.Request,
            state.Construction.Candidate.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics);
        return (state, runtime);
    }

    private static string Fingerprint(string value) => PlanningGraphCompiler.Fingerprint(value);
    internal static PlanningSession Clone(PlanningSession state) => JsonSerializer.Deserialize(JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession), PlanningJsonContext.Default.PlanningSession)!;
    internal static Task<PlanningSession> Advance(PlanningSession state, TestRuntime runtime) => new HybridWorkflowPlanner()
        .AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, TestContext.Current.CancellationToken);
    internal static JsonObject Report(string verdict) => new() { ["decision"] = new JsonObject { ["verdict"] = verdict, ["reason"] = "The original obligation is satisfied by the actual multiplication." } };
    private static JsonObject Change(string target = "compute") => new() { ["decision"] = new JsonObject { ["verdict"] = "needs_change", ["reason"] = "The multiplication should be checked against the original number.",
        ["obligations"] = new JsonArray("work"), ["targets"] = new JsonArray(target) } };
    private static JsonObject Context(string address) => new() { ["decision"] = new JsonObject { ["verdict"] = "needs_context", ["reason"] = "Read the exact computation.", ["contextRequests"] = new JsonArray(address) } };
    private static JsonObject PromptContext(LLMRequest request) => JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf("\n{", StringComparison.Ordinal) + 1)..])!.AsObject();
}
