using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Planning.Examples;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class CompactConstructionTests
{
    [Fact]
    public void MissingRootClosureDoesNotDescribeAcceptedChildWorkAsIncomplete()
    {
        var state = NewSession();
        PlanningSessionCreation.Capture(state);

        state.Catalog = new();
        state.Requirements = new() { Outcomes = [new("req_0", "Return exactly Hello.")] };
        state.Plan = new() { Root = new() { Tasks = [new() { Id = "producer", Kind = "sequence",
            Objective = "Supply the greeting.", Body = new() { Tasks = [Value()],
                Outputs = [new("message", new() { Kind = "output", Source = "greet", Port = "message" })] } }] } };
        state.Construction!.OpenScopes = ["/root"];
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var extension = new PlanningConstructionExtension { Scope = "/root", CompleteBlock = true, Complete = true,
            RequirementIds = ["req_0"], Outputs = [new("message", new() { Kind = "output", Source = "producer", Port = "message" })] };
        var error = Assert.Throws<PlanningResponseException>(() => PlanningConstruction.Apply(state, extension));
        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal("CONSTRUCTION_INCOMPLETE", diagnostic.Code);
        {
            Assert.Contains("(1): /root.", diagnostic.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("/tasks/producer/body", diagnostic.Message, StringComparison.Ordinal);
        }
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        extension.CloseScopes = ["/root"];
        var candidate = PlanningConstruction.Apply(state, extension);
        Assert.Empty(candidate.OpenScopes);
        Assert.Equal(PlanningConstruction.Hash(state.Plan), candidate.BaseHash);
        Assert.True(JsonNode.DeepEquals(PlanningConstruction.TaskNode(state.Plan.Root.Tasks[0]),
            PlanningConstruction.TaskNode(candidate.Plan.Root.Tasks[0])));
        Assert.Empty(TaskPlanCompiler.ValidateConstruction(candidate.Plan, state.Catalog, state.Request,
            candidate.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics);
        Assert.False(candidate.BusinessReviewed);
    }

    [Theory]
    [InlineData("漢")]
    [InlineData("🧠")]
    [InlineData("\"\\\n")]
    public async Task OriginalUnicodeAndEscapedSourcesFitEveryCompleteIndexRequest(string character)
    {
        var original = string.Concat(Enumerable.Repeat(character, 1000));
        var state = Fresh(original);
        PlanningSessionCreation.Capture(state);
        PlanningCompactConstruction.InitializeSources(state);
        var pageCount = state.Construction!.Compact!.Sources.Count;
        Assert.InRange(pageCount, 1, 40);
        var runtime = new TestRuntime { Respond = Simple };
        var planner = new HybridWorkflowPlanner();
        for (var page = 0; page < pageCount; page++)
        {
            state = await planner.AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
            Assert.DoesNotContain(state.Diagnostics, d => d.Required);
            var measurement = state.RequestMeasurements![^1];
            Assert.Equal(PlanningCompactConstruction.IntentPurpose, measurement.Phase);
            PlannerFixture.ObserveInputBudget(measurement, PlanningConstructionInputPolicy.EffectiveLimit(state.Request, PlanningCompactConstruction.IntentPurpose));
        }
        var pages = state.Construction!.Compact!.Sources.Where(s => s.Kind == "page").ToArray();
        Assert.All(pages, page => Assert.True(page.Indexed));
        Assert.Equal(original, string.Concat(pages.Select(page => page.Text)));
        Assert.Equal(pageCount, state.ModelCalls);
    }

    private static PlanningSession Fresh(string prompt = "Return exactly Hello.") =>
        PlannerFixture.Capture(NewSession(prompt));
    private static PlanningSession NewSession(string prompt = "Return exactly Hello.") => new()
    { Request = new() { TenantId = "compact", Prompt = prompt, Options = new JsonObject { ["automatic_correction"] = true } } };
    private static JsonObject Context(LLMRequest request) => JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!.AsObject();
    private static LLMResponse Wire(LLMRequest request, JsonObject response) => new()
    { Json = PlanningCorpus.Transport(response, request.StructuredOutputSchema!.AsObject(), request.StructuredOutputSchema.AsObject()) };
    private static JsonObject Reviewed() => BusinessReviewProtocolTests.Report("ok");
    private static JsonObject Index(LLMRequest request, string? text = null, bool two = false)
    {
        var source = Context(request)["sources"]![0]!;
        var original = text ?? source["text"]!.ToString();
        var clauses = two ? new JsonArray(new JsonObject { ["text"] = original[..(original.Length / 2)], ["kind"] = "requirement" },
            new JsonObject { ["text"] = original[(original.Length / 2)..], ["kind"] = "requirement" })
            : new JsonArray(new JsonObject { ["text"] = original, ["kind"] = "requirement" });
        var outputs = new JsonArray(new JsonObject { ["name"] = "message", ["type"] = new JsonObject { ["kind"] = "string", ["nullable"] = false }, ["required"] = true });
        foreach (var clause in clauses) { clause!["inputs"] = new JsonArray(); clause["outputs"] = outputs.DeepClone(); }
        return new() { ["clauses"] = clauses };
    }
    private static JsonObject InterfaceResponse(LLMRequest request, JsonArray inputs, JsonArray outputs) =>
        CurrentPlanningFixture.Intent(Context(request), inputs, outputs);

    private static JsonObject SelectBlock(string requirement = "req_0", string objective = "Produce the exact requested greeting.",
        string expected = "The exact greeting.") => new()
    { ["action"] = new JsonObject { ["kind"] = "block", ["block"] = new JsonObject { ["objective"] = objective, ["requirementIds"] = new JsonArray(requirement),
            ["informationNeeds"] = new JsonArray(), ["expectedResults"] = new JsonArray(expected),
            ["dependencies"] = new JsonArray(), ["successCriteria"] = new JsonArray(expected + " Preserve the original constraints.") } } };

    private static JsonObject Implement(LLMRequest request, string kind = "value", string scope = "/root", bool close = true,
        string[]? inputs = null) => new()
    {
        ["baseHash"] = request.StructuredOutputSchema!["properties"]!["baseHash"]!["enum"]![0]!.DeepClone(),
        ["step"] = new JsonObject { ["scope"] = scope, ["kind"] = kind, ["operationIds"] = new JsonArray(), ["inputs"] = new JsonArray((inputs ?? []).Select(id => (JsonNode)new JsonObject
                { ["kind"] = "output", ["source"] = id, ["port"] = "message" }).ToArray()),
            ["closeScopes"] = kind == "close" ? new JsonArray(scope) : null, ["dependencyTaskIds"] = new JsonArray(),
            ["groupId"] = null, ["prerequisites"] = null, ["closeRequirementIds"] = close ? new JsonArray("req_0") : new JsonArray(), ["outputNames"] = new JsonArray("message") },
        ["clarifications"] = null, ["evidenceRequests"] = null
    };
    private static PlanTask Value(string id = "greet") => new()
    { Id = id, Kind = "value", Objective = "Produce the exact requested greeting.", Outputs = [new("message", new() { Kind = "string", Text = "Hello" })] };
    private static JsonObject Draft(LLMRequest request, PlanningConstructionExtension? extension = null) => new()
    {
        ["baseHash"] = Context(request)["baseHash"]!.DeepClone(), ["requirements"] = null, ["commitments"] = null,
        ["extension"] = JsonSerializer.SerializeToNode(extension ?? new() { Tasks = [Value()],
            Outputs = [new("message", new() { Kind = "output", Source = "greet", Port = "message" })],
            RequirementIds = ["req_0"], CloseScopes = ["/root"], CompleteBlock = true, Complete = true }, PlanningJsonContext.Default.PlanningConstructionExtension),
        ["discoveryRequests"] = null, ["clarifications"] = null, ["evidenceRequests"] = null, ["rollbackTask"] = null, ["rollbackReason"] = null
    };
    private static LLMResponse Simple(LLMRequest request, string purpose) => Wire(request, purpose switch
    {
        PlanningCompactConstruction.IntentPurpose => Index(request),
        PlanningCompactConstruction.SelectPurpose => SelectBlock(),
        PlanningCompactConstruction.ImplementationPurpose => Implement(request),
        PlanningConstruction.DraftPurpose or "replan" => Draft(request),
        _ => Reviewed()
    });

    [Fact]
    public async Task FreshStrictAdmission()
    {
        var guard = new CompactDeferredBindingTests.RejectInference();
        var engine = new WorkflowEngine { LLMClient = guard, HumanInputProvider = new PlanningCorpus.Human(true) };
        var runtime = new TestRuntime(engine) { Respond = Simple };
        var state = NewSession();
        state.Construction = new() { Limits = new() { PhasePolicy = PlanningConstructionPhasePolicy.SmallContext() } };
        state = await PlannerFixture.RunAsync(runtime, PlannerFixture.Capture(state));
        Assert.False(PlanningTokenThresholds.OptimizationAdvisory(state.Request));
        foreach (var m in state.RequestMeasurements!)
            TestContext.Current.TestOutputHelper!.WriteLine($"STRICT {m.Phase} {m.EstimatedInputTokens} {m.InputLimit} {m.Admission} " +
                string.Join(" ", m.Components.Select(c => $"{c.Component}={c.SerializedBytes}")));
        Assert.Equal(0, guard.Calls);
        Assert.Equal(PlanningStatus.FinalReview, state.Status);
        PlanningArtifactApproval.Verify(state);
    }

    [Fact]
    public async Task FreshSessionSelectsAndReviewsOneDraftWithSmallPhaseRequests()
    {
        var guard = new CompactDeferredBindingTests.RejectInference();
        var engine = new WorkflowEngine { LLMClient = guard, HumanInputProvider = new PlanningCorpus.Human(true) };
        var runtime = new TestRuntime(engine) { Respond = Simple };
        var state = await PlannerFixture.RunAsync(runtime, Fresh());
        Assert.True(state.Status == PlanningStatus.FinalReview, string.Join(';', state.Diagnostics.Select(d => d.Code + ":" + d.Message)));
        Assert.Equal(new[] { PlanningCompactConstruction.IntentPurpose, PlanningCompactConstruction.SelectPurpose,
            PlanningCompactConstruction.ImplementationPurpose, PlanningConstruction.DraftPurpose, PlanningConstruction.GlobalPurpose },
            runtime.Calls.Select(call => call.StructuredOutputSchema!["title"]!.ToString()));
        Assert.Single(state.Construction!.Compact!.Blocks!);
        Assert.Equal(11, state.SchemaVersion);
        Assert.Equal(64, state.Request.MaxModelCalls);
        Assert.True(PlanningCompactConstruction.SourcesComplete(state));
        Assert.Equal("closed", Assert.Single(state.Construction!.Requirements).Status);
        PlanningArtifactApproval.Verify(state);
        foreach (var call in runtime.Calls)
        {
            var phase = call.StructuredOutputSchema!["title"]!.ToString();
            PlannerFixture.ObserveInputBudget(PlanningRequestMeasurements.Measure(call, phase, 8000), PlanningConstructionInputPolicy.EffectiveLimit(state.Request, phase));
        }
        Assert.DoesNotContain("operationDirectory", runtime.Calls[^1].Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("\"request\":", runtime.Calls[^1].Prompt, StringComparison.Ordinal);
        Assert.Null(runtime.Calls[1].StructuredOutputSchema!["$defs"]?["task"]);
        Assert.Equal("Hello", Assert.Single(Assert.Single(state.Plan!.Root.Tasks).Outputs).Value.Text);
        state = await TestRuntime.ApproveAsync(state, engine, "req_0", "Return exactly Hello.");
        var document = new WorkflowCompiler().Compile(WorkflowParser.Parse(state.Yaml!));
        var result = await engine.ExecuteAsync(document.Workflows[document.Entrypoint!], new JsonObject(), PlannerFixture.Ct);
        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal("Hello", result.Outputs!["message"]!.ToString());
        Assert.Equal(0, guard.Calls);
        TestRuntime.Observe(state, verified: true);
    }

    [Fact]
    public async Task SourceOmissionCannotBecomeAcceptedRequirements()
    {
        var runtime = new TestRuntime { Respond = (request, _) => Wire(request, Index(request, "Omitted original text")) };
        var state = await PlannerFixture.RunAsync(runtime, Fresh());
        Assert.Null(state.Requirements);
        Assert.Empty(state.Construction!.Checkpoints);
        Assert.False(state.Construction!.Compact!.Sources.Single().Indexed);
        Assert.Contains(state.Diagnostics, d => d.Code == "REPLAN_NO_PROGRESS");
    }

    [Fact]
    public async Task RequirementContributionDoesNotCloseAnotherOriginalRequirement()
    {
        var runtime = new TestRuntime { Respond = (request, purpose) => purpose == PlanningCompactConstruction.IntentPurpose
            ? Wire(request, Index(request, two: true)) : Simple(request, purpose) };
        var state = await PlannerFixture.RunAsync(runtime, Fresh());
        Assert.NotEqual(PlanningStatus.FinalReview, state.Status);
        Assert.Equal(2, state.Construction!.Requirements.Count);
        Assert.Null(state.Construction!.Candidate);
        Assert.Equal("remaining", state.Construction.Requirements.Single(requirement => requirement.Id == "req_1").Status);
        Assert.DoesNotContain(state.Construction.Checkpoints, checkpoint => checkpoint.ClosedRequirementIds?.Contains("req_1", StringComparer.Ordinal) == true);
        Assert.False(HybridWorkflowPlanner.ConstructionArtifactReviewValid(state));
        Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Required);
    }

    [Fact]
    public async Task SetupAndCleanupAreExplicitRequirementsWhoseOmissionBlocksCompletion()
    {
        string[] clauses = ["Prepare a local work area. ", "Return exactly Hello. ", "Always remove the work area."];
        var runtime = new TestRuntime { Respond = (request, purpose) =>
        {
            if (purpose == PlanningCompactConstruction.IntentPurpose)
            {
                var response = Index(request);
                response["clauses"] = new JsonArray(clauses.Select((text, index) => (JsonNode)new JsonObject { ["text"] = text, ["kind"] = "requirement", ["inputs"] = new JsonArray(), ["outputs"] = index == 1 ? Index(request)["clauses"]![0]!["outputs"]!.DeepClone() : new JsonArray() }).ToArray());
                return Wire(request, response);
            }
            if (purpose == PlanningCompactConstruction.SelectPurpose) return Wire(request, SelectBlock("req_1"));
            if (purpose == PlanningCompactConstruction.ImplementationPurpose)
            {
                var response = Implement(request);
                response["step"]!["closeRequirementIds"] = new JsonArray("req_1");
                return Wire(request, response);
            }
            if (purpose is PlanningConstruction.DraftPurpose or "replan")
            {
                var response = Draft(request); response["extension"]!["requirementIds"] = new JsonArray("req_1");
                return Wire(request, response);
            }
            return Wire(request, Reviewed());
        } };
        var state = await PlannerFixture.RunAsync(runtime, Fresh(string.Concat(clauses)));
        Assert.Equal(clauses, state.Requirements!.Outcomes.Select(r => r.Description));
        Assert.Empty(state.Construction!.Compact!.GlobalSourceIds);
        Assert.All(state.Construction!.Requirements.Where(r => r.Id is "req_0" or "req_2"), requirement => Assert.Equal("remaining", requirement.Status));
        Assert.Null(state.Construction!.Candidate);
        Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Required);
        Assert.NotEqual(PlanningStatus.FinalReview, state.Status);
        Assert.False(HybridWorkflowPlanner.ConstructionArtifactReviewValid(state));
        Assert.DoesNotContain(state.Construction!.Checkpoints, checkpoint =>
            checkpoint.ClosedRequirementIds?.Any(id => id is "req_0" or "req_2") == true);
    }

    [Fact]
    public async Task PendingImplementationResumesExactIssuedRequest()
    {
        var runtime = new TestRuntime { Respond = (request, purpose) => purpose == PlanningCompactConstruction.ImplementationPurpose
            ? throw new OperationCanceledException() : Simple(request, purpose) };
        var state = Fresh(); var planner = new HybridWorkflowPlanner();
        state = await planner.AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        state = await planner.AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        _ = await planner.AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        var saved = PlannerFixture.Clone(runtime.Checkpoints.Last(s => s.PendingCall?.Purpose == PlanningCompactConstruction.ImplementationPurpose));
        saved.Status = PlanningStatus.Generating; // Recover the issued checkpoint preceding the interrupted call.
        var issued = JsonSerializer.Serialize(saved.PendingCall!.Request, PlanningJsonContext.Default.LLMRequest);
        var count = saved.ModelCalls;
        var recovery = new TestRuntime { Respond = Simple };
        var resumed = await planner.AdvanceAsync(saved, new() { ExpectedRevision = saved.Revision }, recovery, PlannerFixture.Ct);
        Assert.Equal(issued, JsonSerializer.Serialize(Assert.Single(recovery.Calls), PlanningJsonContext.Default.LLMRequest));
        Assert.Equal(count, resumed.ModelCalls);
        TestRuntime.Observe(resumed);
        Assert.NotNull(resumed.Construction!.Compact!.CurrentStep);
    }

    [Fact]
    public async Task PendingDraftRecoversHostFixedFactsWithoutAnotherDispatchOrEcho()
    {
        var runtime = new TestRuntime { Respond = (request, purpose) => purpose == PlanningConstruction.DraftPurpose
            ? throw new OperationCanceledException() : Simple(request, purpose) };
        var state = Fresh(); var planner = new HybridWorkflowPlanner();
        for (var i = 0; i < 4; i++)
            state = await planner.AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        var saved = PlannerFixture.Clone(runtime.Checkpoints.Last(s => s.PendingCall?.Purpose == PlanningConstruction.DraftPurpose));
        saved.Status = PlanningStatus.Generating;
        var issued = JsonSerializer.Serialize(saved.PendingCall!.Request, PlanningJsonContext.Default.LLMRequest);
        Assert.Null(saved.PendingCall.Request.StructuredOutputSchema!["properties"]!["baseHash"]);
        var count = saved.ModelCalls;
        foreach (var changed in new[] { "scope", "step" })
        {
            var stale = PlannerFixture.Clone(saved);
            if (changed == "scope") stale.Construction!.Compact!.CurrentStep!.Scope = "/tasks/other/body";
            else stale.Construction!.Compact!.CurrentStep!.Id = "different_step";
            await Assert.ThrowsAsync<PlanningConflictException>(() => planner.AdvanceAsync(stale,
                new() { ExpectedRevision = stale.Revision }, new TestRuntime { Respond = Simple }, PlannerFixture.Ct));
        }
        var recovery = new TestRuntime { Respond = Simple };
        var resumed = await planner.AdvanceAsync(saved, new() { ExpectedRevision = saved.Revision }, recovery, PlannerFixture.Ct);
        Assert.Equal(issued, JsonSerializer.Serialize(Assert.Single(recovery.Calls), PlanningJsonContext.Default.LLMRequest));
        Assert.Equal(count, resumed.ModelCalls);
        TestRuntime.Observe(resumed);
        Assert.Equal(saved.Construction!.IssuedBaseHash, resumed.Construction!.Candidate!.BaseHash);
        Assert.Equal(saved.Construction.Compact!.CurrentStep!.Scope, resumed.Construction.Candidate.Extension.Scope);
        Assert.Empty(resumed.Construction.Candidate.Diagnostics);
        Assert.Equal(0, resumed.ReplanAttempts);
    }


    [Fact]
    public async Task RollbackDropsOnlyCurrentStepPresentationAndRetainsOriginalSources()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        var sources = JsonSerializer.Serialize(state.Construction!.Compact!.Sources, PlanningJsonContext.Default.ListPlanningConstructionSource);
        state.Construction!.Compact!.CurrentStep = new() { Id = "stale", BaseHash = PlanningConstruction.Hash(state.Plan), SchemaPointers = ["stale"] };
        state.Construction!.Compact!.PendingCommitments["req_0"] = [new("old")];
        PlanningConstruction.Rollback(state, "greet", "Rebuild the exact producer while preserving original intent.");
        Assert.Null(state.Construction!.Compact!.CurrentStep);
        Assert.Empty(state.Construction!.Compact!.PendingCommitments);
        Assert.Equal(sources, JsonSerializer.Serialize(state.Construction!.Compact!.Sources, PlanningJsonContext.Default.ListPlanningConstructionSource));
        Assert.Equal("remaining", Assert.Single(state.Construction!.Requirements).Status);
    }

    [Theory]
    [InlineData("authorized")]
    [InlineData("outside_path")]
    [InlineData("other_step")]
    [InlineData("stale_base")]
    public async Task ScopedRevisionOfARestoredTaskKeepsTheOriginalAndRemainingRollbackContract(string variant)
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        PlanningConstruction.Rollback(state, "greet", "Rebuild the original greeting.");
        state.Plan!.Root.Tasks.Add(Value());
        state.Status = PlanningStatus.Stopped;
        const string path = "/tasks/greet/outputs/message";
        var command = new PlanningCommand { Kind = "revise", ExpectedRevision = state.Revision, PreserveRequirements = true,
            ArtifactHash = state.ComputeArtifactHash(), EditablePaths = [path], Text = "Correct the greeting value." };
        var runtime = new TestRuntime { Respond = (_, _) => throw new InvalidOperationException("Revision should enter repair without dispatch.") };
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, command, runtime, PlannerFixture.Ct);
        var construction = state.Construction!;
        var draft = construction.Candidate!;
        var task = draft.Plan.Root.Tasks.Single(item => item.Id == "greet");
        task.Outputs[0] = new("message", new() { Kind = "string", Text = "Hello again" });
        if (variant == "outside_path") task.Objective = "A different responsibility.";
        if (variant == "other_step") construction.Compact!.CurrentStep!.Kind = "value";
        if (variant == "stale_base") draft.BaseHash = new string('0', 64);
        draft.Hash = PlanningConstruction.Hash(draft.Plan);
        var originalHistory = JsonSerializer.Serialize(construction.Invalidations.Single().Tasks.Single(), PlanningJsonContext.Default.PlanTask);
        Assert.Contains(PlanningConstruction.RebuildFindings(state, draft.Plan, false), finding => finding.Code == "REVISION_SCOPE_CHANGED");
        var revised = PlanningConstruction.RevisedRebuildFields(state, draft);
        var findings = PlanningConstruction.RebuildFindings(state, draft.Plan, false, revised);
        if (variant == "authorized")
        {
            Assert.Empty(findings);
            Assert.Equal("Hello", construction.RebuildTasks.Single().Outputs[0].Value.Text);
            var checkpoint = new PlanningConstructionCheckpoint();
            PlanningConstruction.AcceptRevisedRebuildFields(state, draft, checkpoint);
            Assert.Equal(path, Assert.Single(checkpoint.Fragment["authorizedRebuildPaths"]!.AsArray())!.ToString());
            var resumed = PlannerFixture.Clone(state);
            Assert.Empty(PlanningConstruction.RebuildFindings(resumed, draft.Plan, false));
            Assert.Equal("Hello again", resumed.Construction!.RebuildTasks.Single().Outputs[0].Value.Text);
        }
        else Assert.Contains(findings, finding => finding.Code == "REVISION_SCOPE_CHANGED");
        Assert.Equal(originalHistory, JsonSerializer.Serialize(construction.Invalidations.Single().Tasks.Single(), PlanningJsonContext.Default.PlanTask));
        Assert.Empty(runtime.Calls);
    }

    [Theory]
    [InlineData("tasks", "changed", true)]
    [InlineData("always", "changed", true)]
    [InlineData("tasks", "identical", true)]
    [InlineData("tasks", "longer", true)]
    [InlineData("tasks", "paged", true)]
    [InlineData("tasks", "different_copy", false)]
    [InlineData("tasks", "other_path", false)]
    [InlineData("tasks", "unoffered", false)]
    public void ScopedRepairPresentsTheAcceptedObjectiveAndExactContinuation(string phase, string variant, bool shared)
    {
        var state = Fresh();
        var current = new string('b', 280);
        var task = Value("entry");
        task.Objective = variant switch { "longer" => new string('a', 310), "paged" => new string('a', 3000), "identical" => current, _ => "Keep the accepted objective." };
        state.Plan = new() { Root = new() };
        (phase == "tasks" ? state.Plan.Root.Tasks : state.Plan.Root.Always).Add(task);
        state.Construction!.Candidate = new() { BaseHash = PlanningConstruction.Hash(state.Plan), AuthorizedPaths = ["/tasks/entry/" + (variant == "other_path" ? "resultType" : "objective")] };
        var address = "task-objective:entry@" + PlanningGraphCompiler.Fingerprint(task.Objective) + ":0";
        var offered = new HashSet<string>(StringComparer.Ordinal) { "task:entry" };
        if (variant != "unoffered") offered.Add(address);
        var displayed = new JsonObject { ["id"] = task.Id, ["scope"] = "/root", ["phase"] = phase, ["objective"] = current };
        var repair = displayed.DeepClone().AsObject();
        if (variant == "different_copy") repair["objective"] = "Another objective.";
        var context = new JsonObject { ["draft"] = new JsonObject { [phase] = new JsonArray(displayed) },
            ["repair"] = new JsonObject { ["tasks"] = new JsonArray(repair) } };
        var before = context.ToJsonString();

        PlanningCompactConstruction.PresentScopedRepairObjectives(state, context, offered);

        if (shared)
        {
            Assert.Equal("/draft/" + phase + "/0/objective", repair["objectivePresentedAt"]!.ToString());
            Assert.Equal(current, displayed["objective"]!.ToString());
            var length = PlanningCompactConstruction.OriginalPageLength(task.Objective, 0);
            Assert.Equal(variant == "identical" ? null : task.Objective[..length], repair["acceptedObjective"]?.ToString());
            Assert.False(repair.ContainsKey("objective"));
            if (variant == "paged")
            {
                var next = repair["nextAcceptedObjective"]!.ToString();
                Assert.Contains(next, offered);
                Assert.True(PlanningCompactConstruction.LoadEvidence(state, next, out var page));
                Assert.Equal(length, page!["offset"]!.GetValue<int>());
            }
            var firstProjection = context.ToJsonString();
            offered.Add(address);
            PlanningCompactConstruction.PresentScopedRepairObjectives(state, context, offered);
            Assert.Equal(firstProjection, context.ToJsonString());
        }
        else Assert.Equal(before, context.ToJsonString());
        Assert.Equal(!shared && variant != "unoffered", offered.Contains(address));
        Assert.Contains("task:entry", offered);
    }

    [Fact]
    public async Task RepeatedScopedPatchPresentsTheRejectedEditAndAcceptedValueOnRestart()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        var original = new JsonObject { ["kind"] = "string", ["text"] = state.Plan!.Root.Tasks.Single().Outputs.Single().Value.Text };
        var hash = PlanningConstruction.Hash(state.Plan);
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        state.Request.Options["diagnostic_progress_policy"] = "advisory-v1";
        state.Status = PlanningStatus.Stopped;
        const string path = "/tasks/greet/outputs/message";
        var planner = new HybridWorkflowPlanner();
        var runtime = new TestRuntime { Respond = (request, _) =>
        {
            var value = original.DeepClone();
            if (Context(request)["repair"]?["lastRejectedPatch"]?["edits"]?[0]?["acceptedValue"] is not null)
                value["text"] = "Hello again";
            return Wire(request, new() { ["patch"] = new JsonObject { ["edits"] = new JsonArray(
                new JsonObject { ["slot"] = "s0", ["action"] = "replace", ["value"] = value }) } });
        } };
        state = await planner.AdvanceAsync(state, new() { Kind = "revise", ExpectedRevision = state.Revision,
            PreserveRequirements = true, ArtifactHash = state.ComputeArtifactHash(), EditablePaths = [path],
            Text = "Correct the greeting value." }, runtime, PlannerFixture.Ct);
        for (var attempt = 0; attempt < 3; attempt++)
            state = await planner.AdvanceAsync(PlannerFixture.Clone(state), new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Equal(3, runtime.Calls.Count);
        var feedback = Context(runtime.Calls[^1])["repair"]!["lastRejectedPatch"]!;
        Assert.True(feedback["repeatedOnSamePlan"]!.GetValue<bool>());
        var edit = Assert.Single(feedback["edits"]!.AsArray());
        Assert.Equal(path, edit!["location"]!.ToString());
        Assert.True(JsonNode.DeepEquals(original, edit["value"]));
        Assert.Equal("Hello", edit["acceptedValue"]!["value"]!["text"]!.ToString());
        Assert.Equal("REPLAN_NO_PROGRESS", Assert.Single(feedback["diagnostics"]!.AsArray())!["code"]!.ToString());
        Assert.Equal(hash, PlanningConstruction.Hash(state.Plan));
        var corrected = state.Construction!.Candidate!;
        Assert.Equal("Hello again", corrected.Plan.Root.Tasks.Single().Outputs.Single().Value.Text);
        Assert.DoesNotContain(corrected.Diagnostics, finding => finding.Code == "REPLAN_NO_PROGRESS");
        Assert.Null(corrected.LastRejectedRepair);
        TestRuntime.Observe(state, rejectedRepairs: runtime.Calls.Count - 1);
    }

    [Fact]
    public async Task TargetedRevisionCanRecoverOnlyTheIdenticalRolledBackRegion()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        var action = state.Plan!.Root.Tasks.Single(task => task.Id == "greet");
        var path = "/tasks/greet/outputs/" + action.Outputs[0].Name;
        var original = PlanningConstruction.Hash(state.Plan);
        var calls = state.ModelCalls;
        PlanningConstruction.Rollback(state, "greet", "Correct the original output.");
        state.Status = PlanningStatus.Stopped;
        var rollback = state.Construction!.Invalidations[^1];
        Assert.Null(PlanningConstruction.RestoreRevisionBaseline(state, ["/tasks/unknown/condition"]));
        var after = rollback.AfterHash;
        rollback.AfterHash = new string('0', 64);
        Assert.Throws<PlanningConflictException>(() => PlanningConstruction.RestoreRevisionBaseline(state, [path]));
        rollback.AfterHash = after;
        var restored = PlanningConstruction.RestoreRevisionBaseline(state, [path]);
        Assert.NotNull(restored);
        Assert.Equal(original, PlanningConstruction.Hash(restored));
        Assert.Equal(after, PlanningConstruction.Hash(state.Plan));
        Assert.Throws<ArgumentException>(() => TaskPlanRevisions.ValidateEditablePaths(state, ["/tasks/greet/operation"], restored));
        TaskPlanRevisions.ValidateEditablePaths(state, [path], restored);
        PlanningConstruction.RecordRestoredBaseline(state, restored, [path]);
        PlanningArtifactApproval.VerifyCheckpoints(state.Construction);
        Assert.Empty(state.Construction.Checkpoints[^1].ClosedRequirementIds!);
        Assert.All(state.Construction.Requirements, requirement => Assert.Equal("remaining", requirement.Status));
        Assert.Equal(calls, state.ModelCalls);
        Assert.Equal(original, PlanningConstruction.Hash(state.Plan));
    }

    [Fact]
    public async Task CheckpointsLinkAcrossTheExactRecordedRollbackOnce()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        var history = state.Construction!;
        var previous = history.Checkpoints[^1].PlanHash;
        PlanningConstruction.Rollback(state, "greet", "Rebuild the producer with its original interface.");
        var rollback = Assert.Single(history.Invalidations);
        var rebuilt = new PlanningConstructionCheckpoint
        {
            Sequence = history.Checkpoints.Count + 1, BaseHash = PlanningConstruction.Hash(state.Plan), PlanHash = previous
        };
        history.Checkpoints.Add(rebuilt);
        PlanningArtifactApproval.VerifyCheckpoints(history);

        rollback.AfterHash = previous;
        Assert.Throws<PlanningConflictException>(() => PlanningArtifactApproval.VerifyCheckpoints(history));
        rollback.AfterHash = rebuilt.BaseHash;
        history.Checkpoints.Add(new() { Sequence = rebuilt.Sequence + 1, BaseHash = rebuilt.BaseHash, PlanHash = previous });
        Assert.Throws<PlanningConflictException>(() => PlanningArtifactApproval.VerifyCheckpoints(history));
        history.Checkpoints.RemoveAt(history.Checkpoints.Count - 1);
        history.FailedCandidates.Clear();
        Assert.Throws<PlanningConflictException>(() => PlanningArtifactApproval.VerifyCheckpoints(history));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RollbackRestoresExactInterleavedExportsOnlyAfterTheirProducerReturns(bool restored)
    {
        var state = Fresh(); state.Catalog = new();
        state.Requirements = new() { Outcomes = [new("req_0", "Retain the original greeting exports.")] };
        state.Plan = new() { Root = new() { Tasks = [Value("first"), Value("middle"), Value("last")],
            Outputs = [Export("before", "first"), Export("changed", "middle"), Export("alias", "middle"), Export("after", "last")] } };
        state.Construction!.OpenScopes = ["/root"];
        var original = JsonSerializer.Serialize(state.Plan, PlanningJsonContext.Default.TaskPlan);
        PlanningConstruction.Rollback(state, "middle", "Rebuild this producer without changing its retained output interface.");
        Assert.Equal(["before", "after"], state.Plan.Root.Outputs.Select(o => o.Name));
        state = PlannerFixture.Clone(state); // The saved obligations survive a cold restoration.
        var frozen = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var extension = new PlanningConstructionExtension { Scope = "/root", Tasks = [Value(restored ? "middle" : "unrelated")],
            ContinueInScope = "/root", RequirementIds = ["req_0"] };
        var candidate = PlanningConstruction.Apply(state, extension);
        Assert.Equal(frozen, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        Assert.Empty(extension.Outputs);
        PlanningConstruction.PreserveAccepted(state, candidate.Plan);
        if (restored)
        {
            Assert.Equal(original, JsonSerializer.Serialize(candidate.Plan, PlanningJsonContext.Default.TaskPlan));
            var changed = PlanningConstruction.Clone(candidate.Plan);
            changed.Root.Outputs[1] = Export("changed", "last");
            Assert.Throws<PlanningResponseException>(() => PlanningConstruction.PreserveAccepted(state, changed));
            var reordered = PlanningConstruction.Clone(candidate.Plan);
            reordered.Root.Outputs.Reverse();
            Assert.Throws<PlanningResponseException>(() => PlanningConstruction.PreserveAccepted(state, reordered));
            var inserted = PlanningConstruction.Clone(candidate.Plan);
            inserted.Root.Outputs.Insert(1, Export("unrelated", "first"));
            Assert.Throws<PlanningResponseException>(() => PlanningConstruction.PreserveAccepted(state, inserted));
            Assert.Empty(PlanningConstruction.RebuildFindings(state, candidate.Plan, complete: true));
            Assert.Empty(TaskPlanCompiler.ValidateConstruction(candidate.Plan, state.Catalog!, state.Request, candidate.OpenScopes.ToHashSet()).Diagnostics);
            candidate.Plan.Root.Tasks.Single(t => t.Id == "middle").Outputs[0] = new("wrong", new() { Kind = "string", Text = "Hello" });
            Assert.NotEmpty(PlanningConstruction.RebuildFindings(state, candidate.Plan, complete: true));
            Assert.Contains(TaskPlanCompiler.ValidateConstruction(candidate.Plan, state.Catalog!, state.Request, candidate.OpenScopes.ToHashSet()).Diagnostics,
                d => d.Code == "TASK_OUTPUT_UNKNOWN");
        }
        else Assert.Equal(["before", "after"], candidate.Plan.Root.Outputs.Select(o => o.Name));

        static TaskOutput Export(string name, string source) => new(name, new() { Kind = "output", Source = source, Port = "message" });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("observations")]
    [InlineData("large")]
    public void RebuildIdentifiesTheOriginalPreconditionWhenTheReplacementAddsAConjunct(string? originalSource)
    {
        var state = Fresh();
        state.Catalog = new();
        state.Requirements = new() { Outcomes = [new("req_0", "Return the original value.")] };
        var original = Value();
        if (originalSource is not null)
            original.Requires = new() { Kind = "predicate", Predicate = "not_equal", Items =
                [new() { Kind = "input", Source = originalSource == "large" ? new string('x', 1024) : originalSource }, new() { Kind = "null" }] };
        state.Plan = new() { Root = new() { Tasks = [original] } };
        state.Construction!.OpenScopes = ["/root"];
        PlanningConstruction.Rollback(state, original.Id, "Rebuild the value with its original precondition.");
        var candidate = PlanningConstruction.Apply(state, new() { Scope = "/root", Tasks = [Value()],
            ContinueInScope = "/root", RequirementIds = ["req_0"] });
        var replacement = candidate.Plan.Root.Tasks.Single();
        replacement.Requires = new() { Kind = "predicate", Predicate = "and", Items =
            [new() { Kind = "present", Source = "producer" }, original.Requires ?? new() { Kind = "boolean", Boolean = true }] };
        var finding = Assert.Single(PlanningConstruction.RebuildFindings(state, candidate.Plan, complete: true));
        Assert.Equal("REVISION_SCOPE_CHANGED", finding.Code);
        Assert.Equal("/tasks/greet/requires", finding.Location);
        if (originalSource == "observations")
            Assert.Contains(PlanningConstruction.TaskNode(original)["requires"]!.ToJsonString(), finding.Message, StringComparison.Ordinal);
        else if (originalSource is null) Assert.Contains("absent", finding.Message, StringComparison.Ordinal);
        else Assert.Contains("original task evidence", finding.Message, StringComparison.Ordinal);
        Assert.True(finding.Message.Length < 700);
        replacement.Requires = original.Requires;
        Assert.Empty(PlanningConstruction.RebuildFindings(state, candidate.Plan, complete: true));
    }

    [Fact]
    public async Task RebuildPresentationKeepsOriginalExportBindingsAfterAllTasksReturn()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        PlanningConstruction.Rollback(state, "greet", "Rebuild the original producer and preserve its interface.");
        state.Plan!.Root.Tasks.Add(Value());
        state.Construction!.Compact!.CurrentStep = new() { Id = "repair", Scope = "/root", Kind = "value",
            BaseHash = PlanningConstruction.Hash(state.Plan), BlockId = state.Construction.Compact.CurrentBlockId! };
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var rebuild = PlanningCompactConstruction.Context(state)["rebuild"]!;
        Assert.Equal(0, rebuild["remaining"]!.GetValue<int>());
        var retained = rebuild["preservedScopeOutputs"]!;
        Assert.Equal("/root", retained["scope"]!.ToString());
        Assert.Equal("message", retained["outputs"]![0]!["name"]!.ToString());
        Assert.Equal("greet", retained["outputs"]![0]!["value"]!["source"]!.ToString());
        Assert.Contains("never duplicates", retained["semantics"]!.ToString(), StringComparison.Ordinal);
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Theory]
    [InlineData("open", true)]
    [InlineData("closed", false)]
    [InlineData("fixed_reselection", false)]
    public async Task VerifiedRebuildPlacementRemainsSelectableFromAnotherScopePage(string variant, bool offered)
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        var plan = state.Plan!;
        var construction = state.Construction!;
        var owner = new PlanTask { Id = "container", Kind = "sequence", Objective = "Compute an inner value.",
            Body = new() { Tasks = [Value("inner")] } };
        plan.Root.Tasks.Add(owner);
        const string child = "/tasks/container/body";
        construction.OpenScopes = [child, "/root"];
        PlanningConstruction.Rollback(state, "inner", "Rebuild the inner value in its original scope.");
        construction.OpenScopes = variant == "closed" ? ["/root"] : [child, "/root"];
        construction.ScopeCursor = construction.OpenScopes.IndexOf("/root");
        construction.Compact!.CurrentStep = null;
        if (variant == "fixed_reselection")
        {
            construction.Compact.ReplacementScope = "/root";
            construction.Compact.ReplacementRequirements = ["req_0"];
        }
        state.Phase = PlanningCompactConstruction.ImplementationPurpose;
        var before = PlanningConstruction.Hash(state.Plan);
        var request = PlanningCompactConstruction.ImplementationRequest(state);
        var context = JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!;
        var scopes = context["scopes"]!.AsArray();
        Assert.Equal("/root", scopes[0]!["path"]!.ToString());
        Assert.Equal(offered, scopes.Any(row => row!["path"]!.ToString() == child));
        Assert.Equal(offered, request.StructuredOutputSchema!.ToJsonString().Contains(JsonSerializer.Serialize(child), StringComparison.Ordinal));
        Assert.Equal(before, PlanningConstruction.Hash(state.Plan));
        Assert.Equal(construction.OpenScopes.IndexOf("/root"), construction.ScopeCursor);
    }

    [Theory]
    [InlineData("check")]
    [InlineData("missing")]
    [InlineData("effect")]
    [InlineData("unrelated")]
    [InlineData("duplicate")]
    public async Task RestoredConsumerCanRetainItsInputsAndWaitForAPureCheck(string variant)
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        var plan = state.Plan!;
        var producer = plan.Root.Tasks.First(task => task.Id == "greet");
        var consumer = Value("consumer");
        consumer.DependsOn = [producer.Id];
        plan.Root.Tasks.Add(consumer);
        var rebuilt = PlanningConstruction.Clone(plan);
        PlanningConstruction.Rollback(state, "consumer", "Require a check before the consumer.");
        var check = new PlanTask { Id = "check", Kind = variant == "effect" ? "operation" : "value", Objective = "Check the selected value.",
            Requires = new() { Kind = "predicate", Predicate = "not_equal", Items = [
                new() { Kind = "output", Source = variant == "unrelated" ? "unrelated" : producer.Id, Port = producer.Outputs[0].Name },
                new() { Kind = "string", Text = "" }] } };
        rebuilt.Root.Tasks.Insert(rebuilt.Root.Tasks.Count - 1, check);
        var restored = rebuilt.Root.Tasks[^1];
        if (variant == "missing") restored.DependsOn.Clear();
        restored.DependsOn.Add("check");
        if (variant == "duplicate") restored.DependsOn.Add("check");
        var diagnostics = PlanningConstruction.RebuildFindings(state, rebuilt, complete: false).ToList();
        state.Plan = rebuilt;
        if (variant == "check")
        {
            Assert.Empty(diagnostics);
            Assert.Empty(TaskPlanCompiler.ValidateConstruction(rebuilt, state.Catalog!, state.Request,
                state.Construction!.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics);
            PlanningConstruction.Rollback(state, "consumer", "Reopen the consumer after another local finding.");
            Assert.Equal(["greet", "check"], state.Construction!.RebuildTasks.Single().DependsOn);
            Assert.Equal(["greet"], state.Construction.Invalidations.First().Tasks.Single().DependsOn);
            Assert.Equal(["greet", "check"], state.Construction.Invalidations.Last().Tasks.Single().DependsOn);
            Assert.Empty(PlanningConstruction.RebuildFindings(state, rebuilt, complete: true));
            restored.DependsOn.Remove("check");
            Assert.Contains(PlanningConstruction.RebuildFindings(state, rebuilt, complete: true), item => item.Code == "REVISION_SCOPE_CHANGED");
        }
        else
        {
            Assert.Contains(diagnostics, item => item.Code == "REVISION_SCOPE_CHANGED");
            var error = Assert.Throws<PlanningResponseException>(() => PlanningConstruction.Rollback(state, "consumer", "Try to replace an invalid baseline."));
            Assert.Contains(error.Diagnostics, item => item.Code == "CONSTRUCTION_ROLLBACK_UNPROVEN");
            Assert.Single(state.Construction!.Invalidations);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RebuildChecksTheFirstOriginalSubtreeAgainstTheCurrentPlan(bool available)
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        PlanningConstruction.Rollback(state, "greet", "Rebuild the original producer and preserve its interface.");
        state.Construction!.Compact!.CurrentStep = new() { Id = "repair", Scope = "/root", Kind = "value",
            BaseHash = PlanningConstruction.Hash(state.Plan), BlockId = state.Construction.Compact.CurrentBlockId! };
        if (!available) state.Construction.RebuildTasks.Single().DependsOn.Add("missing_producer");
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var entry = PlanningCompactConstruction.Context(state)["rebuild"]!["items"]![0]!;
        Assert.Equal("greet", entry["id"]!.ToString());
        if (available)
        {
            Assert.Equal("/root", entry["checkedPlacement"]!["scope"]!.ToString());
            Assert.Empty(entry["checkedPlacement"]!["operations"]!.AsArray());
        }
        else Assert.Null(entry["checkedPlacement"]);
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("stale")]
    [InlineData("unissued")]
    [InlineData("mixed")]
    [InlineData("wrong-phase")]
    public async Task OriginalSubtreeReuseBindsTheIssuedTaskAndPlacement(string scenario)
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        PlanningConstruction.Rollback(state, "greet", "Rebuild the original producer and preserve its interface.");
        var construction = state.Construction!;
        construction.Compact!.CurrentStep = new() { Id = "repair", Scope = "/root", Kind = "value",
            BaseHash = PlanningConstruction.Hash(state.Plan), BlockId = construction.Compact.CurrentBlockId!, RequirementIds = ["req_0"] };
        construction.IssuedBaseHash = construction.Compact.CurrentStep.BaseHash;
        var request = PlanningConstruction.DraftRequest(state, repair: false);
        Assert.NotNull(request.StructuredOutputSchema!["properties"]!["reuseOriginal"]);
        Assert.Equal(construction.Invalidations[^1].Reason, PlanningRepairPatch.RequestContext(request)["rollbackReason"]!.ToString());
        var response = new JsonObject { ["reuseOriginal"] = "greet" };
        if (scenario == "stale") construction.Invalidations[^1].Tasks.Single().Objective += "Changed.";
        if (scenario == "unissued") request.StructuredOutputSchema["properties"]!.AsObject().Remove("reuseOriginal");
        if (scenario == "mixed") response["clarifications"] = new JsonArray();
        if (scenario == "wrong-phase")
        {
            var placement = construction.Invalidations[^1].Scopes.Single(scope => scope.Tasks.Contains("greet"));
            placement.Tasks.Remove("greet");
            placement.Always.Add("greet");
        }
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        if (scenario == "exact")
        {
            var normalized = PlanningConstruction.NormalizeDraftResponse(state, response, request);
            var extension = normalized["extension"]!.Deserialize(PlanningJsonContext.Default.PlanningConstructionExtension)!;
            Assert.False(extension.CompleteBlock);
            Assert.Empty(extension.RequirementIds);
            Assert.Empty(extension.Always);
            var candidate = PlanningConstruction.Apply(state, extension);
            Assert.Equal(PlanningConstruction.TaskNode(construction.Invalidations[^1].Tasks.Single()).ToJsonString(),
                PlanningConstruction.TaskNode(Assert.Single(candidate.Plan.Root.Tasks)).ToJsonString());
            Assert.True(HybridWorkflowPlanner.NeedsBusinessReview(state, candidate));
            construction.Candidate = candidate;
            var review = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, global: false);
            Assert.Equal(construction.Invalidations[^1].Reason, review.Context["rollbackReason"]!.ToString());
            construction.Candidate = null;
        }
        else Assert.Throws<PlanningConflictException>(() => PlanningConstruction.NormalizeDraftResponse(state, response, request));
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingRetainedChildKeepsNewScopesOpenAndPreservesAcceptedBoundaries(bool alreadyRebuilt)
    {
        var state = Fresh();
        state.Catalog = new();
        state.Requirements = new() { Outcomes = [new("req_0", "Preserve both values.")] };
        var container = new PlanTask { Id = "container", Kind = "sequence", Objective = "Provide both values.",
            Body = new() { Tasks = [Value("first"), Value("second")] } };
        state.Plan = new() { Root = new() { Tasks = [container] } };
        state.Construction!.OpenScopes = ["/root"];
        PlanningConstruction.Rollback(state, "container", "Rebuild the retained sequence.");
        var partial = PlanningConstruction.Clone(new TaskPlan { Root = new() { Tasks = [container] } }).Root.Tasks[0];
        partial.Body!.Tasks.RemoveAt(1);
        const string body = "/tasks/container/body";
        if (alreadyRebuilt) state.Plan.Root.Tasks.Add(partial);
        state.Construction.Compact!.CurrentStep = new() { Scope = "/root", Kind = "sequence",
            BaseHash = PlanningConstruction.Hash(state.Plan), Id = "repair" };
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var extension = new PlanningConstructionExtension { Scope = "/root", Tasks = [alreadyRebuilt ? Value("independent") : partial] };
        var candidate = PlanningConstruction.Apply(state, extension);
        Assert.Equal(!alreadyRebuilt, candidate.OpenScopes.Contains(body));
        Assert.DoesNotContain(body, candidate.Extension.CloseScopes);
        extension.CloseScopes = [body];
        var error = Assert.Throws<PlanningResponseException>(() => PlanningConstruction.Apply(state, extension));
        Assert.Contains(error.Diagnostics, finding => finding.Code == "CONSTRUCTION_REBUILD_REMAINING" && finding.Location == body);
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Fact]
    public void OriginalScopeEvidenceIncludesOutputOnlyBranchesAndScopedChildLinks()
    {
        var state = Fresh();
        state.Catalog = new();
        state.Requirements = new() { Outcomes = [new("req_0", "Preserve the conditional.")] };
        var control = new PlanTask { Id = "check", Kind = "conditional", Objective = "Check the value.",
            Condition = new() { Kind = "boolean", Boolean = true }, Body = new() { Tasks = [Value("first")] },
            Otherwise = new() { Outputs = [new("message", new() { Kind = "string", Text = "fallback" })] } };
        state.Plan = new() { Root = new() { Tasks = [control] } };
        state.Construction!.OpenScopes = ["/root"];
        PlanningConstruction.Rollback(state, "check", "Rebuild the original conditional.");
        state.Construction.Requirements = [new() { Id = "req_0" }];
        state.Construction.Compact!.CurrentStep = new() { Id = "repair", Kind = "conditional", Scope = "/root",
            BaseHash = PlanningConstruction.Hash(state.Plan), RequirementIds = ["req_0"] };
        var shown = PlanningCompactConstruction.Context(state)["rebuild"]!["items"]!.AsArray().Single(row => row!["id"]!.ToString() == "check")!;
        var body = "originalScope:1:/tasks/check/body";
        var otherwise = "originalScope:1:/tasks/check/otherwise";
        Assert.Equal(new[] { body, otherwise }, shown["scopes"]!.AsArray().Select(node => node!.ToString()));
        PlanningConstruction.LoadEvidence(state, [body, otherwise]);
        var evidence = state.Construction.Evidence!;
        Assert.Equal("original:1:first", evidence[body]!["items"]![0]!["evidence"]!.ToString());
        Assert.Equal("fallback", evidence[otherwise]!["outputs"]![0]!["value"]!["text"]!.ToString());
        Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, ["originalScope:2:/tasks/check/otherwise"]));
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("different-block")]
    [InlineData("replacement")]
    [InlineData("matching-reselection")]
    [InlineData("different-requirements")]
    [InlineData("outside-replacement")]
    [InlineData("effect")]
    [InlineData("existing")]
    public void ClosedRebuildRestoresOnlyAnOriginalPureChildOfTheActiveBlock(string scenario)
    {
        var state = Fresh();
        state.Catalog = new();
        state.Requirements = new() { Outcomes = [new("req_0", "Preserve both values.")] };
        var second = Value("second");
        if (scenario == "effect") { second.Kind = "operation"; second.Operation = "unselected"; }
        var container = new PlanTask { Id = "container", Kind = "sequence", Objective = "Provide both values.",
            Body = new() { Tasks = [Value("first"), second] } };
        state.Plan = new() { Root = new() { Tasks = [container] } };
        var construction = state.Construction!;
        construction.OpenScopes = ["/root"];
        PlanningConstruction.Rollback(state, "container", "Rebuild the retained sequence.");
        var partial = PlanningConstruction.Clone(new TaskPlan { Root = new() { Tasks = [container] } }).Root.Tasks[0];
        if (scenario != "existing") partial.Body!.Tasks.RemoveAt(1);
        state.Plan.Root.Tasks.Add(partial);
        construction.Compact!.CurrentBlockId = "active";
        construction.Compact.Blocks = [new() { Id = "active", Objective = "Provide both values.", RequirementIds = ["req_0"] }];
        if (scenario == "replacement") construction.Compact.ReplacementScope = "/root";
        if (scenario is "matching-reselection" or "different-requirements" or "outside-replacement")
        {
            var scope = scenario == "outside-replacement" ? "/tasks/unrelated/body" : "/root";
            if (scenario == "outside-replacement")
            {
                state.Plan.Root.Tasks.Add(new() { Id = "unrelated", Kind = "sequence", Objective = "Another scope.", Body = new() });
                construction.OpenScopes.Add(scope);
            }
            construction.Compact.ReplacementScope = scope;
            construction.Compact.ReplacementRequirements = [scenario == "different-requirements" ? "unrelated" : "req_0"];
            construction.Compact.RejectedSteps.Add(new JsonObject { ["reason"] = "Restore the missing value before continuing.",
                ["step"] = new JsonObject { ["scope"] = scope, ["blockId"] = "active", ["baseHash"] = PlanningConstruction.Hash(state.Plan),
                    ["requirementIds"] = new JsonArray(construction.Compact.ReplacementRequirements[0]) } });
        }
        construction.Checkpoints.Add(new() { Sequence = 1, PlanHash = PlanningConstruction.Hash(state.Plan),
            TaskIds = ["container", "first"], ClosedScopes = ["/tasks/container/body"],
            Step = new() { BlockId = scenario == "different-block" ? "unrelated" : "active" } });
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var result = PlanningCompactConstruction.PrepareAcceptedTransition(state);
        if (scenario is "exact" or "matching-reselection")
        {
            var candidate = result!.Construction!.Candidate!;
            Assert.Equal(["second"], candidate.TaskIds);
            Assert.Equal(["/tasks/container"], candidate.AuthorizedPaths);
            Assert.Equal(["/root"], candidate.OpenScopes);
            Assert.True(HybridWorkflowPlanner.NeedsBusinessReview(result, candidate));
            Assert.False(candidate.BusinessReviewed);
            if (scenario == "matching-reselection")
            {
                Assert.Equal("second", candidate.Reviews.Single()["taskId"]!.ToString());
                result.Plan = candidate.Plan;
                PlanningCompactConstruction.Accept(result, reviewed: true);
                Assert.Equal("/root", result.Construction.Compact!.ReplacementScope);
                Assert.Equal(["req_0"], result.Construction.Compact.ReplacementRequirements);
                Assert.Null(result.Construction.Compact.CurrentStep);
            }
        }
        else Assert.Null(result);
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Fact]
    public async Task UnrelatedContractDoesNotEnterNextDraftOrBusinessReview()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var before = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, false).Request.Prompt;
        state.Discovery.Resolved.Add(new() { Id = "unrelated", Version = "v1", Kind = "tool", StepType = "mcp.call", Server = "source", Method = "unused", Description = new string('z', 20000),
            InputSchema = new() { ["type"] = "object" }, OutputSchema = new() { ["type"] = "object" } });
        Assert.Equal(before, HybridWorkflowPlanner.CreateConstructionReviewRequest(state, false).Request.Prompt);
        Assert.DoesNotContain(new string('z', 100), PlanningConstruction.DraftRequest(state, false).Prompt, StringComparison.Ordinal);
        Assert.Empty(state.Requirements!.Outcomes[0].Commitments ?? []);
    }

    [Theory]
    [InlineData("sequence")]
    [InlineData("conditional")]
    [InlineData("foreach")]
    [InlineData("parallel")]
    public async Task ControlScopesConstructInOrderWithTypedChildImportsAndExplicitJoins(string kind)
    {
        var container = new PlanTask { Id = "scope_work", Kind = kind, Objective = "Produce the requested scoped result." };
        var children = kind is "conditional" or "parallel" ? 2 : 1;
        if (kind == "parallel") container.Branches = [new(), new()];
        else container.Body = new();
        if (kind == "conditional") { container.Condition = new() { Kind = "boolean", Boolean = true }; container.Otherwise = new(); }
        if (kind == "foreach") container.Items = new() { Kind = "array", Items = [new() { Kind = "string", Text = "Hello" }] };
        var steps = new List<(string Kind, string Scope, PlanningConstructionExtension Extension)>
        { (kind, "/root", new() { CompleteBlock = false, Tasks = [container], RequirementIds = ["req_0"] }) };
        for (var i = 0; i < children; i++)
        {
            var scope = kind == "parallel" ? "/tasks/scope_work/branches/" + i : "/tasks/scope_work/" + (i == 0 ? "body" : "otherwise");
            var task = Value("child_" + i);
            if (kind == "foreach") task.Outputs[0] = new("message", new() { Kind = "item" });
            var port = kind == "parallel" && i == 1 ? "other" : "message";
            var child = kind == "parallel" ? container.Branches[i] : i == 0 ? container.Body! : container.Otherwise!;
            child.Tasks = [task];
            child.Outputs = [new(port, new() { Kind = "output", Source = task.Id, Port = "message" })];
            steps[0].Extension.CloseScopes.Add(scope);
        }
        steps.Add(("close", "/root", new() { Outputs = [new("message", new() { Kind = "output", Source = "scope_work", Port = "message" })],
            CloseScopes = ["/root"], CompleteBlock = true, Complete = true, RequirementIds = ["req_0"] }));
        var index = 0;
        var runtime = new TestRuntime { Respond = (request, purpose) =>
        {
            JsonObject response;
            if (purpose == PlanningCompactConstruction.IntentPurpose)
            {
                response = Index(request);
                if (kind == "foreach") response["clauses"]![0]!["outputs"]![0]!["type"] = new JsonObject
                    { ["kind"] = "array", ["nullable"] = false, ["items"] = new JsonObject { ["kind"] = "string", ["nullable"] = false } };
            }
            else if (purpose == PlanningCompactConstruction.SelectPurpose) response = SelectBlock();
            else if (purpose == PlanningCompactConstruction.ImplementationPurpose)
            {
                var next = steps[index];
                response = Implement(request, next.Kind, next.Scope, close: index == steps.Count - 1,
                    inputs: index == steps.Count - 1 ? ["scope_work"] : []);
            }
            else if (purpose == PlanningConstruction.DraftPurpose) response = Draft(request, steps[index++].Extension);
            else response = Reviewed();
            return Wire(request, response);
        } };
        var state = await PlannerFixture.RunAsync(runtime, Fresh());
        Assert.True(state.Status == PlanningStatus.FinalReview, string.Join(';', state.Diagnostics.Select(d => d.Code + ":" + d.Message)));
        Assert.Equal(steps.Count, state.Construction!.Checkpoints.Count);
        Assert.Contains(state.Construction!.Checkpoints.SelectMany(c => c.Reviews), r => r["purpose"]!.ToString() == PlanningConstruction.GlobalPurpose);
        PlanningArtifactApproval.Verify(state);
    }


    [Fact]
    public async Task InvalidLaterInterfaceDoesNotPartiallyAcceptEarlierInput()
    {
        var runtime = new TestRuntime { Respond = (request, _) =>
        {
            return Wire(request, InterfaceResponse(request, new JsonArray(new JsonObject { ["name"] = "new_input", ["type"] = new JsonObject { ["kind"] = "string" }, ["required"] = true }),
                new JsonArray(new JsonObject { ["name"] = "", ["type"] = new JsonObject { ["kind"] = "string" }, ["required"] = true })));
        } };
        var state = Fresh();
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Requirements?.Inputs ?? []);
        Assert.False(PlanningCompactConstruction.SourcesComplete(state));
    }


    [Fact]
    public async Task FreshPhaseLimitsCaptureEffectiveValuesBeforeFirstRequest()
    {
        var state = NewSession();
        state.Request.Generation = new("medium", 3500, 8192);
        state.Construction = new() { Limits = new() { PhasePolicy = new()
        {
            Navigation = new() { TargetInputTokens = 3000, MaxInputTokens = 5000 },
            Draft = new() { TargetInputTokens = 8000, MaxInputTokens = 9000 },
            Review = new() { TargetInputTokens = 4000, MaxInputTokens = 7000 }
        } } };
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = 0 }, new TestRuntime { Respond = Simple }, PlannerFixture.Ct);
        var captured = state.Request.Options["construction_limits"]!["phasePolicy"]!.Deserialize(PlanningJsonContext.Default.PlanningConstructionPhasePolicy)!;
        Assert.Equal(3500, captured.Navigation.MaxInputTokens);
        Assert.Equal(3500, captured.Draft.MaxInputTokens);
        Assert.Equal(3500, captured.Review.MaxInputTokens);
        Assert.Equal(captured.Draft.MaxInputTokens, state.Construction!.Limits.PhasePolicy!.Draft.MaxInputTokens);
        var navigation = PlanningConstructionPhasePolicies.Resolve(state.Request, PlanningCompactConstruction.ImplementationPurpose);
        Assert.Equal(3000, navigation.TargetInputTokens);
        Assert.Equal(3500, navigation.MaxInputTokens);
    }

    [Fact]
    public async Task OriginalRequirementPagesKeepTheirIdentityAfterEarlierRequirementsClose()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        for (var i = 1; i < 6; i++)
        {
            state.Requirements!.Outcomes.Add(new("req_" + i, "Independent original requirement " + i));
            state.Construction!.Requirements.Add(new() { Id = "req_" + i, Status = "remaining" });
        }
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, "page:requirements:3", out var evidence));
        var selected = PlanningCompactConstruction.ImplementationContext(state)["requirements"]!.AsArray();
        Assert.Equal("req_3", evidence!["items"]![0]!["id"]!.ToString());
        Assert.Contains(selected, item => item!["id"]!.ToString() == "req_1");
    }

    [Fact]
    public async Task SupplementalRequirementPagePreservesEarlierFocusAndPresentsEachExactClauseOnce()
    {
        string[] clauses = ["Read every supplied label. ", "Normalize each label consistently. ", "Return the ordered labels. ", "Preserve repeated entries."];
        var runtime = new TestRuntime { Respond = (request, _) =>
        {
            var response = Index(request);
            response["clauses"] = new JsonArray(clauses.Select(text => (JsonNode)new JsonObject { ["text"] = text, ["kind"] = "requirement", ["inputs"] = new JsonArray(), ["outputs"] = new JsonArray() }).ToArray());
            return Wire(request, response);
        } };
        var state = await new HybridWorkflowPlanner().AdvanceAsync(Fresh(string.Concat(clauses)), new() { ExpectedRevision = 0 }, runtime, PlannerFixture.Ct);
        var sources = JsonSerializer.Serialize(state.Construction!.Compact!.Sources, PlanningJsonContext.Default.ListPlanningConstructionSource);
        PlanningConstruction.LoadEvidence(state, ["page:requirements:3"]);
        var context = PlanningCompactConstruction.ImplementationContext(state);
        Assert.Contains(context["requirements"]!.AsArray(), item => item!["id"]!.ToString() == "req_0");
        Assert.Equal("req_3", context["evidence"]!["page:requirements:3"]!["items"]![0]!["id"]!.ToString());
        Assert.Equal("request:0:clause:0", context["requirements"]![0]!["sources"]![0]!["id"]!.ToString());
        Assert.Equal(3, state.Construction!.Compact!.RequirementOffset);
        Assert.True(state.Construction!.Compact!.RequirementPageRequested);
        var request = PlanningCompactConstruction.Request(PlanningCompactConstruction.ImplementationGuidance(state), context,
            PlanningCompactConstruction.ImplementationSchema(state), PlanningCompactConstruction.ImplementationPurpose);
        PlannerFixture.ObserveInputBudget(PlanningRequestMeasurements.Measure(request, PlanningCompactConstruction.ImplementationPurpose, 3000), 12000);
        PlanningConstruction.LoadEvidence(state, ["page:requirements:0"]);
        var repeated = PlanningCompactConstruction.ImplementationContext(state);
        Assert.Null(repeated["requirements"]);
        Assert.Equal(clauses, repeated["evidence"]!["page:requirements:0"]!["items"]!.AsArray().Select(row => row!["original"]!.ToString()));
        Assert.Equal("req_3", repeated["evidence"]!["page:requirements:3"]!["items"]![0]!["id"]!.ToString());
        Assert.Equal(4, repeated["evidence"]!["page:requirements:0"]!["items"]!.AsArray().Count);
        Assert.Null(repeated["evidence"]!["page:requirements:0"]!["next"]);
        Assert.Equal(sources, JsonSerializer.Serialize(state.Construction!.Compact!.Sources, PlanningJsonContext.Default.ListPlanningConstructionSource));
    }

    [Fact]
    public async Task SelectionKeepsOneOriginalAnchorAndGlobalsWhilePagingLongRequirements()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        state.Requirements!.Outcomes.Clear(); state.Construction!.Requirements.Clear();
        var compact = state.Construction!.Compact!;
        compact.Sources.Clear(); compact.RequirementSources.Clear(); compact.GlobalSourceIds.Clear();
        for (var i = 0; i < 12; i++)
        {
            var id = "req_" + i; var sourceId = "original:0:clause:" + i;
            var original = "Preserve the exact business obligation " + i + ": " + new string('x', 160);
            state.Requirements.Outcomes.Add(new(id, original));
            state.Construction!.Requirements.Add(new() { Id = id });
            compact.Sources.Add(new() { Id = sourceId, Text = original, Version = PlanningGraphCompiler.Fingerprint(original), Kind = "requirement", Indexed = true });
            compact.RequirementSources[id] = [sourceId];
        }
        for (var i = 0; i < 5; i++)
        {
            var id = "global:0:clause:" + i; var text = "Apply this original invariant throughout the workflow " + i + ": " + new string('y', 80);
            compact.Sources.Add(new() { Id = id, Text = text, Version = PlanningGraphCompiler.Fingerprint(text), Kind = "global", Indexed = true });
            compact.GlobalSourceIds.Add(id);
        }
        var originals = JsonSerializer.Serialize(compact.Sources, PlanningJsonContext.Default.ListPlanningConstructionSource);
        for (var offset = 1; offset < state.Requirements.Outcomes.Count; offset++)
        {
            var address = "page:requirements:" + offset;
            PlanningConstruction.LoadEvidence(state, [address]);
            var context = PlanningCompactConstruction.ImplementationContext(state);
            Assert.Contains(context["requirements"]!.AsArray(), item => item!["id"]!.ToString() == "req_0");
            var page = context["evidence"]![address]!;
            Assert.Equal("req_" + offset, Assert.Single(page["items"]!.AsArray())!["id"]!.ToString());
            Assert.Equal(offset + 1 < state.Requirements.Outcomes.Count ? "page:requirements:" + (offset + 1) : null, page["next"]?.ToString());
            Assert.Equal(5, context["globalConstraints"]!.AsArray().Count);
            var request = PlanningCompactConstruction.Request(PlanningCompactConstruction.ImplementationGuidance(state), context,
                PlanningCompactConstruction.ImplementationSchema(state), PlanningCompactConstruction.ImplementationPurpose);
            var complete = PlanningGenerationPolicy.Apply(new LLMRequest
            {
                Provider = "OpenAi", Model = "retained-model-revision", Prompt = request.Prompt,
                StructuredOutputSchema = request.StructuredOutputSchema, StructuredOutputStrict = true,
                UseBackgroundMode = true, MaxTokens = state.Construction!.Limits.DraftOutputTokens,
                ClientRequestId = new string('s', 64) + ":12:" + new string('h', 64)
            }, state.Request.Generation);
            PlannerFixture.ObserveInputBudget(PlanningRequestMeasurements.Measure(complete, PlanningCompactConstruction.ImplementationPurpose, 3000), 12000);
        }
        Assert.Equal(originals, JsonSerializer.Serialize(compact.Sources, PlanningJsonContext.Default.ListPlanningConstructionSource));
        Assert.All(state.Construction!.Requirements, requirement => Assert.NotEqual("closed", requirement.Status));
    }

    [Theory]
    [InlineData("1", "page:requirements:2")]
    [InlineData("1,2", "page:requirements:3")]
    [InlineData("1,3", "page:requirements:2")]
    [InlineData("2,3", "page:requirements:1")]
    [InlineData("1,2,3,4", null)]
    public async Task FreshSelectionContinuesAfterFurthestRequirementPageWithoutClosingSkippedRequirements(string supplied, string? next)
    {
        var state = await IndexedNavigationRequirements();
        var originals = JsonSerializer.Serialize(state.Requirements, PlanningJsonContext.Default.PlanningRequirements);
        var sources = JsonSerializer.Serialize(state.Construction!.Compact!.Sources, PlanningJsonContext.Default.ListPlanningConstructionSource);
        var planHash = PlanningConstruction.Hash(state.Plan);
        var addresses = supplied.Split(',').Select(offset => "page:requirements:" + offset).ToList();
        PlanningConstruction.LoadEvidence(state, addresses);
        var beforeContext = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var context = PlanningCompactConstruction.ImplementationContext(state);
        Assert.Equal(next, context["nextRequirements"]?.ToString());
        Assert.Equal("page:requirements:0", context["requirementsDirectory"]!.ToString());
        Assert.Contains(context["requirements"]!.AsArray(), item => item!["id"]!.ToString() == "req_0");
        Assert.Null(context["originalRequirementCount"]);
        Assert.Equal(5, state.Requirements!.Outcomes.Count);
        Assert.Equal(5, context["requirementCount"]!.GetValue<int>());
        Assert.Single(context["globalConstraints"]!.AsArray());
        foreach (var address in addresses)
            Assert.True(JsonNode.DeepEquals(state.Construction!.Evidence![address], context["evidence"]![address]));
        Assert.Equal(beforeContext, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        Assert.Equal(originals, JsonSerializer.Serialize(state.Requirements, PlanningJsonContext.Default.PlanningRequirements));
        Assert.Equal(sources, JsonSerializer.Serialize(state.Construction!.Compact!.Sources, PlanningJsonContext.Default.ListPlanningConstructionSource));
        Assert.Equal(planHash, PlanningConstruction.Hash(state.Plan));
        Assert.All(state.Construction!.Requirements, requirement => Assert.Equal("remaining", requirement.Status));
        var request = PlanningCompactConstruction.Request(PlanningCompactConstruction.ImplementationGuidance(state), context,
            PlanningCompactConstruction.ImplementationSchema(state), PlanningCompactConstruction.ImplementationPurpose);
        request = PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.ImplementationPurpose, request.Prompt,
            request.StructuredOutputSchema!.AsObject(), state.Construction!.Limits.DraftOutputTokens);
        var limit = PlanningConstructionPhasePolicies.Resolve(state.Request, PlanningCompactConstruction.ImplementationPurpose).MaxInputTokens;
        var measured = PlanningRequestMeasurements.Measure(request, PlanningCompactConstruction.ImplementationPurpose, limit);
        Assert.Equal(limit, measured.InputLimit);
        Assert.Equal(measured.CompleteRequestBytes, measured.Components.Sum(component => component.SerializedBytes));
        Assert.DoesNotContain(state.RequestMeasurements!, measurement => measurement.RequestHash == measured.RequestHash && measurement.Phase == PlanningCompactConstruction.ImplementationPurpose);
    }


    [Fact]
    public async Task FreshRequirementNavigationRetainsRequestedBatchesAcrossRestart()
    {
        var state = await IndexedNavigationRequirements();
        for (var offset = 1; offset < state.Requirements!.Outcomes.Count; offset++)
        {
            var context = PlanningCompactConstruction.ImplementationContext(state);
            var address = "page:requirements:" + offset;
            Assert.Equal(address, context["nextRequirements"]!.ToString());
            Assert.Contains(context["requirements"]!.AsArray(), item => item!["id"]!.ToString() == "req_0");
            PlanningConstruction.LoadEvidence(state, [address]);
            state = PlannerFixture.Clone(state);
            Assert.Equal(offset, state.Construction!.Compact!.RequirementOffset);
            Assert.True(state.Construction!.Compact!.RequirementPageRequested);
            Assert.Equal(Enumerable.Range(1, offset).Select(index => "page:requirements:" + index),
                state.Construction!.Evidence!.Select(pair => pair.Key));
        }
        Assert.Null(PlanningCompactConstruction.ImplementationContext(state)["nextRequirements"]);
        PlanningConstruction.LoadEvidence(state, ["page:requirements:0"]);
        Assert.Equal(4, state.Construction!.Compact!.RequirementOffset);
        Assert.Null(PlanningCompactConstruction.ImplementationContext(state)["nextRequirements"]);
        Assert.All(state.Construction!.Requirements, requirement => Assert.Equal("remaining", requirement.Status));
    }

    [Fact]
    public async Task FailedRequirementEvidenceBatchCannotAdvanceCapturedNavigation()
    {
        var state = await IndexedNavigationRequirements();
        PlanningConstruction.LoadEvidence(state, ["page:requirements:1"]);
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var failure = Assert.Throws<PlanningResponseException>(() =>
            PlanningConstruction.LoadEvidence(state, ["page:requirements:3", "page:requirements:99"]));
        Assert.Contains(failure.Diagnostics, diagnostic => diagnostic.Code == "CONSTRUCTION_EVIDENCE_UNKNOWN");
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        Assert.Equal("page:requirements:2", PlanningCompactConstruction.ImplementationContext(state)["nextRequirements"]!.ToString());
    }

    [Fact]
    public async Task FreshRequirementNavigationStillRejectsRepeatedEvidenceWithoutProgress()
    {
        var state = await IndexedNavigationRequirements();
        PlanningConstruction.LoadEvidence(state, ["page:requirements:1"]);
        Assert.Equal("page:requirements:2", PlanningCompactConstruction.ImplementationContext(state)["nextRequirements"]!.ToString());
        var evidence = state.Construction!.Evidence!.ToJsonString();
        var requests = state.Construction!.EvidenceRequests.ToArray();
        var failure = Assert.Throws<PlanningResponseException>(() =>
            PlanningConstruction.LoadEvidence(state, ["page:requirements:1"]));
        Assert.Contains(failure.Diagnostics, diagnostic => diagnostic.Code == "REPLAN_NO_PROGRESS");
        Assert.Equal(evidence, state.Construction!.Evidence.ToJsonString());
        Assert.Equal(requests, state.Construction!.EvidenceRequests);
        Assert.Empty(state.Construction!.Checkpoints);
    }

    private static async Task<PlanningSession> IndexedNavigationRequirements()
    {
        string[] clauses = ["Read each original record. ", "Keep the exact names. ", "Preserve their order. ",
            "Return the retained values. ", "Close acquired resources. ", "Never change the supplied identities."];
        // This corpus tests navigation across distinct original source pages.
        // Same-page clause cohesion has separate fresh-policy coverage.
        clauses = clauses.Select(text => text.TrimEnd().TrimEnd('.') + ": " + new string('x', 3500) + ". ").ToArray();
        var runtime = new TestRuntime { Respond = (request, _) =>
        {
            var source = Context(request)["sources"]![0]!;
            var text = source["text"]!.ToString();
            Assert.Equal(text, string.Concat(clauses.Where(clause => text.Contains(clause, StringComparison.Ordinal))));
            return Wire(request, new JsonObject { ["clauses"] = new JsonArray(clauses.Where(clause => text.Contains(clause, StringComparison.Ordinal)).Select(clause => (JsonNode)new JsonObject
            { ["text"] = clause, ["kind"] = clause == clauses[^1] ? "global" : "requirement", ["inputs"] = new JsonArray(), ["outputs"] = new JsonArray() }).ToArray()) });
        } };
        var state = PlannerFixture.Capture(NewSession(string.Concat(clauses)));
        PlanningCompactConstruction.InitializeSources(state);
        var count = state.Construction!.Compact!.Sources.Count;
        for (var index = 0; index < count; index++)
            state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Diagnostics);
        return state;
    }

    [Fact]
    public async Task RequestedRequirementPagesDisplaceOnlyRepeatedNavigationProse()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        var compact = state.Construction!.Compact!;

        state.Requirements!.Outcomes.Clear(); state.Construction!.Requirements.Clear();
        compact.Sources.Clear(); compact.RequirementSources.Clear(); compact.GlobalSourceIds.Clear();
        var originals = new[]
        {
            "Read the supplied records, visit their observed references in order, preserve their complete original descriptions and measured values, then write the results to the requested local artifact. " + new string('a', 180),
            "Preserve the first three records and the exact supplied search term. " + new string('b', 100),
            "Save the result under workflows/isolated-evaluation/original-request/result.xlsx; close acquired resources even on failure. " + new string('c', 100)
        };
        for (var i = 0; i < originals.Length; i++)
        {
            var id = "req_" + i; var source = "source:clause:" + i;
            state.Requirements.Outcomes.Add(new(id, originals[i]));
            state.Construction!.Requirements.Add(new() { Id = id });
            compact.Sources.Add(new() { Id = source, Text = originals[i], Version = PlanningGraphCompiler.Fingerprint(originals[i]), Kind = "requirement", Indexed = true });
            compact.RequirementSources[id] = [source];
        }
        var producer = state.Plan!.Root.Tasks[0];
        producer.Objective = "Preserve the supplied internal value. " + new string('x', 150);
        var owner = new PlanTask { Id = "work", Kind = "sequence", Objective = "Collect and preserve original records. " + new string('y', 150),
            Body = new() { Tasks = [producer] } };
        state.Plan.Root.Tasks = [owner];
        state.Construction!.OpenScopes = ["/root", "/tasks/work/body"];
        var accepted = PlanningConstruction.Hash(state.Plan);
        var sourceBefore = JsonSerializer.Serialize(compact.Sources, PlanningJsonContext.Default.ListPlanningConstructionSource);
        PlanningConstruction.LoadEvidence(state, ["page:requirements:1", "page:requirements:2"]);
        var evidence = state.Construction!.Evidence!.ToJsonString();
        var context = PlanningCompactConstruction.ImplementationContext(state);
        Assert.Contains(context["requirements"]!.AsArray(), item => item!["original"]!.ToString() == originals[0]);
        Assert.Equal(evidence, context["evidence"]!.ToJsonString());
        Assert.All(context["scopes"]!.AsArray().OfType<JsonObject>(), item => Assert.InRange(item["objective"]?.ToString().Length ?? 0, 0, 192));
        Assert.All(context["interfaces"]!.AsArray().OfType<JsonObject>(), item => Assert.InRange(item["objective"]?.ToString().Length ?? 0, 0, 192));
        var scope = context["scopes"]!.AsArray().Single(item => item!["owner"]?.ToString() == owner.Id)!;
        var port = context["interfaces"]!.AsArray().Single(item => item!["task"]?.ToString() == producer.Id)!;
        Assert.NotEmpty(port["ports"]!.AsArray());
        var request = PlanningCompactConstruction.Request(PlanningCompactConstruction.ImplementationGuidance(state), context,
            PlanningCompactConstruction.ImplementationSchema(state), PlanningCompactConstruction.ImplementationPurpose);
        request = PlanningGenerationPolicy.Apply(new LLMRequest
        {
            Provider = "OpenAi", Model = "retained-model-revision", Prompt = request.Prompt,
            StructuredOutputSchema = request.StructuredOutputSchema, StructuredOutputStrict = true, UseBackgroundMode = true,
            MaxTokens = state.Construction!.Limits.DraftOutputTokens, ClientRequestId = new string('s', 64) + ":14:" + new string('h', 64)
        }, state.Request.Generation);
        PlannerFixture.ObserveInputBudget(PlanningRequestMeasurements.Measure(request, PlanningCompactConstruction.ImplementationPurpose, 3000), 12000);
        var objectiveAddress = scope["objectiveEvidence"]!.ToString();
        PlanningConstruction.LoadEvidence(state, [objectiveAddress, port["evidence"]!.ToString()]);
        Assert.Equal(owner.Objective, state.Construction!.Evidence![objectiveAddress]!["text"]!.ToString());
        Assert.Equal(producer.Objective, state.Construction!.Evidence[port["evidence"]!.ToString()]!["objective"]!.ToString());
        Assert.Equal(accepted, PlanningConstruction.Hash(state.Plan));
        Assert.Equal(sourceBefore, JsonSerializer.Serialize(compact.Sources, PlanningJsonContext.Default.ListPlanningConstructionSource));


        var historical = PlanningCompactConstruction.ImplementationContext(state);
        Assert.Equal(owner.Objective, historical["scopes"]!.AsArray().Single(item => item!["owner"]?.ToString() == owner.Id)!["objective"]!.ToString());
    }

    [Theory]
    [InlineData("accepted", true)]
    [InlineData("candidate", true)]
    [InlineData("only_in_baseline", true)]
    [InlineData("stale", false)]
    [InlineData("unknown", false)]
    public async Task RepairCanReadTheExactVersionOfAnAcceptedOrTentativeObjective(string version, bool found)
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        var accepted = state.Plan!;
        var candidate = PlanningConstruction.Clone(accepted);
        var original = accepted.Root.Tasks.Single().Objective;
        var changed = candidate.Root.Tasks.Single();
        changed.Objective = "Correct the wording.";
        if (version == "only_in_baseline") candidate.Root.Tasks.Clear();
        state.Construction!.Candidate = new() { BaseHash = version == "stale" ? "obsolete" : PlanningConstruction.Hash(accepted), Plan = candidate };
        var requested = version == "candidate" ? changed.Objective : version == "unknown" ? "A different task." : original;
        var address = "task-objective:" + changed.Id + "@" + PlanningGraphCompiler.Fingerprint(requested) + ":0";
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, address, out var page));
        Assert.Equal(found ? requested : null, page?["text"]?.ToString());
        Assert.Equal(original, accepted.Root.Tasks.Single().Objective);
    }

    [Fact]
    public async Task LongTaskObjectivesAndNumerousPortsRemainBoundedAndExactlyRetrievable()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        var task = state.Plan!.Root.Tasks[0];
        task.Objective = new string('x', 5000) + string.Concat(Enumerable.Repeat("🧠", 200));
        task.Outputs = Enumerable.Range(0, 500).Select(i => new TaskOutput("port_" + i, new() { Kind = "string", Text = "Exact value" })).ToList();
        var original = JsonSerializer.Serialize(task, PlanningJsonContext.Default.PlanTask);
        var entry = PlanningCompactConstruction.InterfaceDirectory(state, null, 0).Single(node => node?["task"]?.ToString() == task.Id)!;
        var inspected = PlannerFixture.Clone(state); PlanningConstruction.LoadEvidence(inspected, ["task:" + task.Id]);
        Assert.Equal(task.Objective, inspected.Construction!.Evidence!["task:" + task.Id]!["objective"]!.ToString());
        Assert.Equal(8, entry["ports"]!.AsArray().Count); Assert.Equal(500, entry["portCount"]!.GetValue<int>());
        string? address;
        var ports = entry["ports"]!.AsArray().Select(port => port!.ToString()).ToList(); address = entry["nextPorts"]!.ToString();
        while (address is not null)
        {
            Assert.True(PlanningCompactConstruction.LoadEvidence(state, address, out var page));
            ports.AddRange(page!["ports"]!.AsArray().Select(port => port!.ToString())); address = page!["next"]?.ToString();
        }
        Assert.Equal(task.Outputs.Select(output => output.Name), ports);
        Assert.Equal(original, JsonSerializer.Serialize(task, PlanningJsonContext.Default.PlanTask));
        var previous = task.Outputs[8];
        task.Outputs[8] = new("changed_port", previous.Value);
        var stale = Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, [entry["nextPorts"]!.ToString()]));
        Assert.Contains(stale.Diagnostics, diagnostic => diagnostic.Code == "CONSTRUCTION_EVIDENCE_UNKNOWN");
        task.Outputs[8] = previous;
        for (var i = 1; i < 8; i++) state.Plan.Root.Tasks.Add(Value("independent_" + i));
        var firstPage = PlanningCompactConstruction.InterfaceDirectory(state, null, 0).ToJsonString();
        for (var i = 8; i < 500; i++) state.Plan.Root.Tasks.Add(Value("independent_" + i));
        Assert.Equal(firstPage, PlanningCompactConstruction.InterfaceDirectory(state, null, 0).ToJsonString());
        var request = PlanningCompactConstruction.Request(PlanningCompactConstruction.ImplementationGuidance(state),
            PlanningCompactConstruction.ImplementationContext(state), PlanningCompactConstruction.ImplementationSchema(state), PlanningCompactConstruction.ImplementationPurpose);
        var complete = PlanningGenerationPolicy.Apply(new LLMRequest
        {
            Provider = state.Request.Options["generator"]?["provider"]?.GetValue<string>(),
            Model = state.Request.Options["generator"]?["model"]?.GetValue<string>() ?? "",
            Prompt = request.Prompt, StructuredOutputSchema = request.StructuredOutputSchema, StructuredOutputStrict = true,
            UseBackgroundMode = true, MaxTokens = state.Construction!.Limits.DraftOutputTokens
        }, state.Request.Generation);
        var hash = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(complete, PlanningJsonContext.Default.LLMRequest));
        complete.ClientRequestId = state.Request.SessionId + ":" + (state.ModelCalls + 1) + ":" + hash;
        Assert.Equal(4, PlanningCompactConstruction.InterfaceDirectory(state, null, 0).Count);
        Assert.Equal("page:interfaces:4", PlanningCompactConstruction.ImplementationContext(state)["nextInterfaces"]!.ToString());
        PlannerFixture.ObserveInputBudget(PlanningRequestMeasurements.Measure(complete, PlanningCompactConstruction.ImplementationPurpose, 3000), 12000);
    }

    [Fact]
    public async Task ClosedCallPortsAndRequestedNavigationPagesDoNotDisappearOrRepeat()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        state.Plan!.Groups.Add(new() { Id = "reusable", Body = new() { Outputs = [new("returned", new() { Kind = "string", Text = "Hello" })] } });
        state.Plan.Root.Tasks.Add(new() { Id = "invoke", Kind = "call", Group = "reusable", Objective = "Return the reusable result." });
        var entry = PlanningCompactConstruction.InterfaceDirectory(state, null, 0).Single(node => node?["task"]?.ToString() == "invoke")!;
        Assert.Equal("returned", Assert.Single(entry["ports"]!.AsArray())!.ToString());
        PlanningConstruction.LoadEvidence(state, ["page:interfaces:0", "page:outputs:0"]);
        var context = PlanningCompactConstruction.ImplementationContext(state);
        Assert.Contains(context["evidence"]!["page:interfaces:0"]!.AsArray(), row => row?["task"]?.ToString() == "invoke");
        Assert.Equal("message", context["evidence"]!["page:outputs:0"]!["items"]![0]!["name"]!.ToString());
    }

    [Fact]
    public async Task InternalGroupResultsCannotBeMistakenForDeclaredPublicOutputs()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        state.Construction!.OpenScopes = ["/root"]; state.Construction.Requirements[0].Status = "remaining";
        state.Construction.Requirements[0].Checkpoints.Clear();
        var request = PlanningCompactConstruction.Request(PlanningCompactConstruction.ImplementationGuidance(state),
            PlanningCompactConstruction.ImplementationContext(state), PlanningCompactConstruction.ImplementationSchema(state), PlanningCompactConstruction.ImplementationPurpose);
        var response = Implement(request, "group", close: false);
        response["step"]!["groupId"] = null;
        response["step"]!["outputNames"] = new JsonArray("internalGreeting");

        Assert.Equal("message", Context(request)["publicOutputs"]!["items"]![0]!["name"]!.ToString());
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(response, request.StructuredOutputSchema!.AsObject()));
        var step = response["step"]!.Deserialize(PlanningJsonContext.Default.PlanningConstructionStep)!;
        step.Objective = "Build the internal reusable greeting.";
        step.RequirementIds = ["req_0"];
        step.ExpectedOutputs = ["An internal reusable greeting interface."];
        var error = Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ValidateSelection(state, step));
        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal("CONSTRUCTION_STEP_OUTPUT_INVALID", diagnostic.Code);
        Assert.Equal("/step/outputNames", diagnostic.Location);
        Assert.Contains("message", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("outputNames:[]", diagnostic.Message, StringComparison.Ordinal);
        response["step"]!["outputNames"] = new JsonArray();
        Assert.Empty(PlanningContractValidation.ValidateInstance(response, request.StructuredOutputSchema.AsObject()));
        step.OutputNames.Clear();
        PlanningCompactConstruction.ValidateSelection(state, step);
        Assert.Equal("An internal reusable greeting interface.", Assert.Single(step.ExpectedOutputs));
    }

    [Fact]
    public async Task PublicResultsAdvertiseBindingEvidenceOnlyForAcceptedRootExports()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        var root = state.Plan!.Root;
        var original = Assert.Single(root.Outputs);
        var name = original.Name;
        var bound = Assert.Single(PlanningCompactConstruction.OutputDirectory(state)["items"]!.AsArray())!;
        Assert.Equal("accepted_declaration", bound["bindingStatus"]!.ToString());
        Assert.Equal("scope:/root", bound["bindingEvidence"]!.ToString());
        root.Outputs.Clear();
        state.Plan.Groups.Add(new() { Id = "internal", Body = new() { Outputs = [original] } });
        var missing = Assert.Single(PlanningCompactConstruction.OutputDirectory(state)["items"]!.AsArray())!;
        Assert.Equal(name, missing["name"]!.ToString());
        Assert.Equal("not_bound", missing["bindingStatus"]!.ToString());
        Assert.Null(missing["bindingEvidence"]);
        Assert.Equal("output:" + name, missing["evidence"]!.ToString());
    }

    [Fact]
    public async Task PublicOutputDirectoryAndSchemaPageWithoutResendingTheCatalog()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        state.Construction!.Requirements[0].Status = "remaining"; state.Construction.OpenScopes = ["/root"];
        state.Construction.Requirements[0].Checkpoints.Clear();
        state.Requirements!.Outputs = Enumerable.Range(0, 500).Select(i => new TaskInput
            { Name = "result_" + i, Type = new() { Kind = "string" } }).ToList();
        var context = PlanningCompactConstruction.ImplementationContext(state);
        Assert.Equal(8, context["publicOutputs"]!["items"]!.AsArray().Count);
        Assert.Equal("page:outputs:8", context["publicOutputs"]!["next"]!.ToString());
        var schema = PlanningCompactConstruction.ImplementationSchema(state);
        Assert.DoesNotContain("result_8\"", schema.ToJsonString(), StringComparison.Ordinal);
        var request = PlanningCompactConstruction.Request(PlanningCompactConstruction.ImplementationGuidance(state), context, schema, PlanningCompactConstruction.ImplementationPurpose);
        PlannerFixture.ObserveInputBudget(PlanningRequestMeasurements.Measure(request, PlanningCompactConstruction.ImplementationPurpose, 3000), 12000);
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, context["publicOutputs"]!["next"]!.ToString(), out var page));
        Assert.Equal("result_8", page!["items"]![0]!["name"]!.ToString());
        var pagedSchema = PlanningCompactConstruction.ImplementationSchema(state);
        var pagedResponse = Implement(request); pagedResponse["step"]!["groupId"] = null;
        pagedResponse["step"]!["outputNames"] = new JsonArray("result_8");
        Assert.Empty(PlanningContractValidation.ValidateInstance(pagedResponse, pagedSchema));
        pagedResponse["step"]!["outputNames"] = new JsonArray("result_0");
        Assert.Empty(PlanningContractValidation.ValidateInstance(pagedResponse, pagedSchema));
        pagedResponse["step"]!["outputNames"] = new JsonArray("result_499");
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(pagedResponse, pagedSchema));
        // The progress view identifies result_0 as a missing binding. Other
        // off-page names still require their own page.
        Assert.Contains("\"output:result_0\"", pagedSchema.ToJsonString(), StringComparison.Ordinal);
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, "output:result_8", out var exact));
        Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(state.Requirements.Outputs[8], PlanningJsonContext.Default.TaskInput), exact));
        state.Requirements.Outputs.Clear(); state.Construction!.Compact!.OutputOffset = 0;
        var response = Implement(request); response["step"]!["groupId"] = null;
        response["step"]!.AsObject().Remove("outputNames");
        Assert.Empty(PlanningContractValidation.ValidateInstance(response, PlanningCompactConstruction.ImplementationSchema(state)));
        response["step"]!["outputNames"] = new JsonArray("undeclared");
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(response, PlanningCompactConstruction.ImplementationSchema(state)));
    }

    [Fact]
    public async Task SelectionIssuesStableRequirementAndMixedInterfaceContinuationAddresses()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        for (var i = 1; i < 8; i++)
        {
            state.Requirements!.Outcomes.Add(new("req_" + i, "Original obligation " + i));
            state.Construction!.Requirements.Add(new() { Id = "req_" + i });
        }
        state.Plan!.Inputs = Enumerable.Range(0, 10).Select(i => new TaskInput { Name = "input_" + i, Type = new() { Kind = "string" } }).ToList();
        state.Plan.Groups = Enumerable.Range(0, 10).Select(i => new TaskGroup { Id = "group_" + i }).ToList();
        state.Plan.Root.Tasks.AddRange(Enumerable.Range(0, 10).Select(i => new PlanTask { Id = "scope_" + i, Kind = "sequence", Body = new() }));
        state.Construction!.OpenScopes = ["/root", .. Enumerable.Range(0, 10).Select(i => "/tasks/scope_" + i + "/body")];
        var context = PlanningCompactConstruction.ImplementationContext(state);
        Assert.Contains(context["requirements"]!.AsArray(), item => item!["id"]!.ToString() == "req_1");
        Assert.Equal("page:requirements:2", context["nextRequirements"]!.ToString());
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, context["nextRequirements"]!.ToString(), out var requirements));
        Assert.Equal("req_2", requirements!["items"]![0]!["id"]!.ToString());
        Assert.Equal("page:interfaces:4", context["nextInterfaces"]!.ToString());
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, context["nextInterfaces"]!.ToString(), out var interfaces));
        Assert.Contains(interfaces!.AsArray(), item => item?["group"]?.ToString() == "group_4");
        Assert.Equal("page:interfaces:8", PlanningCompactConstruction.ImplementationContext(state)["nextInterfaces"]!.ToString());
        Assert.Equal("page:scopes:8", context["nextScopes"]!.ToString());
        PlanningConstruction.LoadEvidence(state, [context["nextScopes"]!.ToString()]);
        Assert.Equal("/tasks/scope_7/body", state.Construction!.Evidence!["page:scopes:8"]![0]!.ToString());
        var later = PlanningCompactConstruction.ImplementationContext(state);
        Assert.Null(later["frontier"]);
        Assert.Equal("/tasks/scope_7/body", later["scopes"]![0]!["path"]!.ToString());
        Assert.Null(later["nextScopes"]);
    }

    [Fact]
    public async Task ShortOriginalRetainsEveryCharacterWithoutArtificialPages()
    {
        var prompt = new string('a', 999) + "🦊" + new string('b', 1000) + " Keep exactly Hello.";
        var state = Fresh(prompt);
        var runtime = new TestRuntime { Respond = (request, _) => Wire(request, Index(request)) };
        var planner = new HybridWorkflowPlanner();
        state = await planner.AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Single(runtime.Calls);
        Assert.All(state.Construction!.Compact!.Sources, source => Assert.True(source.Indexed));
        Assert.Equal(prompt, string.Concat(state.Requirements!.Outcomes.Select(r => r.Description)));
        Assert.All(runtime.Calls, call => PlannerFixture.ObserveInputBudget(PlanningRequestMeasurements.Measure(call, PlanningCompactConstruction.IntentPurpose, 3000), 12000));
    }

    [Fact]
    public async Task ContributionCheckpointCannotForgeReviewedRequirementClosure()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        var checkpoint = Assert.Single(state.Construction!.Checkpoints);
        Assert.Equal(["req_0"], checkpoint.ClosedRequirementIds);
        Assert.All(checkpoint.Reviews, review => Assert.Equal("req_0", review["claims"]!["closedRequirements"]![0]!.ToString()));
        checkpoint.ClosedRequirementIds = [];
        foreach (var review in checkpoint.Reviews) review["claims"]!["closedRequirements"] = new JsonArray();
        Assert.Equal("closed", Assert.Single(state.Construction!.Requirements).Status);
        Assert.Throws<PlanningConflictException>(() => PlanningArtifactApproval.Verify(state));
    }

    [Fact]
    public async Task ClosingRootReviewsPendingRequirementCompletionBeforeBusinessClosure()
    {
        var drafts = 0;
        var runtime = new TestRuntime { Respond = (request, purpose) =>
        {
            if (purpose == PlanningCompactConstruction.IntentPurpose) return Wire(request, Index(request));
            if (purpose == PlanningCompactConstruction.SelectPurpose) return Wire(request, SelectBlock());
            if (purpose == PlanningCompactConstruction.ImplementationPurpose) return Wire(request, Implement(request));
            if (purpose == PlanningConstruction.DraftPurpose) return Wire(request, Draft(request, drafts++ == 0
                ? new() { CompleteBlock = false, ContinueInScope = "/root", Tasks = [Value()],
                    Outputs = [new("message", new() { Kind = "output", Source = "greet", Port = "message" })], RequirementIds = ["req_0"] }
                : new() { RequirementIds = ["req_0"], CloseScopes = ["/root"], CompleteBlock = true, Complete = true }));
            Assert.Equal(PlanningConstruction.GlobalPurpose, purpose);
            return Wire(request, Reviewed());
        } };
        var state = Fresh(); var planner = new HybridWorkflowPlanner();
        for (var advance = 0; advance < 5; advance++)
            state = await planner.AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Diagnostics);
        Assert.Empty(Assert.Single(state.Construction!.Checkpoints).ClosedRequirementIds!);
        Assert.Equal("in_progress", Assert.Single(state.Construction.Requirements).Status);
        Assert.DoesNotContain(runtime.Calls, call => call.StructuredOutputSchema!["title"]!.ToString() == PlanningConstruction.LocalPurpose);
        state = await PlannerFixture.RunAsync(runtime, PlannerFixture.Clone(state));
        Assert.True(state.Status == PlanningStatus.FinalReview, string.Join(';', state.Diagnostics.Select(d => d.Message)));
        Assert.Equal("closed", Assert.Single(state.Construction!.Requirements).Status);
        Assert.Empty(state.Construction.Checkpoints[0].ClosedRequirementIds!);
        Assert.Equal(["req_0"], state.Construction.Checkpoints[1].ClosedRequirementIds);
        Assert.Single(state.Construction.Compact!.Blocks!);
        Assert.Single(runtime.Calls, call => call.StructuredOutputSchema!["title"]!.ToString() == PlanningConstruction.GlobalPurpose);
        PlanningArtifactApproval.Verify(state);
    }

    [Fact]
    public async Task ReselectionRetainsAcceptedWorkAndCorrectionAccountingWithoutExpandingAuthority()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        state.Construction!.OpenScopes = ["/root"];
        state.Construction!.Compact!.CurrentStep = new() { Id = "tentative", BaseHash = PlanningConstruction.Hash(state.Plan),
            Kind = "value", Scope = "/root", RequirementIds = ["req_0"] };
        var candidate = PlanningConstruction.Apply(state, new() { Tasks = [Value("rejected")], RequirementIds = ["req_0"] });
        candidate.Corrections = 2; state.Construction!.Candidate = candidate;
        state.Diagnostics = [new("BUSINESS_OPERATION_REQUIRED", "/draft", "The selected tentative kind cannot perform the required operation.")];
        state.ReplanAttempts = 2;
        var hash = PlanningConstruction.Hash(state.Plan);
        PlanningCompactConstruction.Reselect(state, "Select the required inspected business operation.");
        Assert.Equal(hash, PlanningConstruction.Hash(state.Plan));
        Assert.Equal(2, state.ReplanAttempts);
        Assert.Equal(2, state.Construction!.DraftCorrections);
        Assert.Null(state.Construction!.Candidate);
        Assert.Null(state.Construction!.Compact!.CurrentStep);
        Assert.Single(state.Construction!.Compact!.RejectedSteps);
        Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ValidateSelection(state,
            new() { Kind = "operation", Scope = "/root", RequirementIds = ["other"] }));
        state.Construction!.Compact!.CurrentStep = new() { Scope = "/root", RequirementIds = ["req_0"] };
        state.EditablePaths = ["/root/outputs/message"];
        Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.Reselect(state, "Cannot widen explicit typed correction."));
    }

    [Theory]
    [InlineData("port")]
    [InlineData("dependency")]
    public async Task CandidateCanUseAccessibleAcceptedPortOrDependency(string kind)
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        state.Construction!.OpenScopes = ["/root"];
        state.Construction.Requirements[0].Status = "in_progress";
        PlanningCompactConstruction.SelectBlock(state, SelectBlock()["action"]!["block"]!);
        state.Construction.Compact!.CurrentStep = new() { Id = "next", BaseHash = PlanningConstruction.Hash(state.Plan),
            BlockId = state.Construction.Compact.CurrentBlockId, Kind = "value", Scope = "/root", RequirementIds = ["req_0"] };
        var task = Value("consumer");
        if (kind == "port") task.Outputs = [new("message", new() { Kind = "output", Source = "greet", Port = "message" })];
        else task.DependsOn = ["greet"];
        var candidate = PlanningConstruction.Apply(state, new() { CompleteBlock = false, Tasks = [task], RequirementIds = ["req_0"] });
        PlanningCompactConstruction.ValidateExtension(state, candidate);
        if (kind == "port") state.Construction!.Compact!.CurrentStep.Inputs = [new() { Kind = "output", Source = "greet", Port = "message" }];
        else state.Construction!.Compact!.CurrentStep.DependencyTaskIds = ["greet"];
        PlanningCompactConstruction.ValidateExtension(state, candidate);
    }

    [Fact]
    public async Task FiveHundredIndependentTasksAndShallowScopesDoNotGrowSelectedDraftOrJudge()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        state.Construction!.OpenScopes = ["/root"];
        state.Construction!.Compact!.CurrentStep = new() { Id = "next", BaseHash = PlanningConstruction.Hash(state.Plan), Kind = "value",
            Scope = "/root", Objective = "Produce another exact value.", RequirementIds = ["req_0"] };
        state.Construction!.Candidate = PlanningConstruction.Apply(state, new() { Tasks = [Value("next")], RequirementIds = ["req_0"] });
        var beforeDraft = PlanningConstruction.DraftRequest(state, false);
        var beforeJudge = PlanningBusinessProjection.Build(state, false).ToJsonString();
        for (var i = 0; i < 500; i++) state.Plan!.Root.Tasks.Add(Value("independent_" + i));
        for (var i = 0; i < 101; i++)
        {
            state.Plan!.Root.Tasks.Add(new() { Id = "unrelated_scope_" + i, Kind = "sequence", Objective = "Independent accepted scope", Body = new() });
            state.Construction!.Checkpoints.Add(new() { Sequence = i + 2, TaskIds = ["unrelated_scope_" + i], RequirementIds = [] });
        }
        state.Construction!.Compact!.CurrentStep.BaseHash = PlanningConstruction.Hash(state.Plan);
        var afterDraft = PlanningConstruction.DraftRequest(state, false);
        var afterJudge = PlanningBusinessProjection.Build(state, false).ToJsonString();
        Assert.InRange(afterDraft.Prompt.Length - beforeDraft.Prompt.Length, 0, 2000);
        Assert.Equal(beforeJudge.Length, afterJudge.Length);
        Assert.DoesNotContain("independent_", afterDraft.Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("unrelated_scope_", afterJudge, StringComparison.Ordinal);
        PlannerFixture.ObserveInputBudget(PlanningRequestMeasurements.Measure(afterDraft, PlanningConstruction.DraftPurpose, 8000), 12000);
    }

    [Fact]
    public async Task ExactResultCommitmentsRemainTentativeAndVisibleToTheJudge()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        state.Discovery.Resolved.Add(new() { Id = "read", Version = "v1", Kind = "tool", StepType = "mcp.call", Server = "test", Method = "read", EffectKind = "read",
            InputSchema = new() { ["type"] = "object", ["properties"] = new JsonObject(), ["additionalProperties"] = false },
            OutputSchema = new() { ["type"] = "object", ["properties"] = new JsonObject { ["result"] = new JsonObject { ["type"] = "string" } },
                ["required"] = new JsonArray("result"), ["additionalProperties"] = false } });
        state.Construction!.Compact!.CurrentStep = new() { Kind = "operation", Scope = "/root", RequirementIds = ["req_0"], OutputNames = ["message"], OperationIds = ["read"] };
        PlanningCompactConstruction.StageCommitments(state, [new() { RequirementId = "req_0", Operation = "read", Result = new("result", "message") }]);
        Assert.Empty(state.Requirements!.Outcomes[0].Commitments ?? []);
        Assert.Equal("result", PlanningCompactConstruction.Context(state, useCandidate: true)["commitments"]!["req_0"]![0]!["result"]!["port"]!.ToString());
        Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.StageCommitments(state,
            [new() { RequirementId = "req_0", Operation = "read", Result = new("undeclared", "message") }]));
        Assert.Equal("result", Assert.Single(state.Construction!.Compact!.PendingCommitments["req_0"]).Result!.Port);
        Assert.Empty(state.Requirements.Outcomes[0].Commitments ?? []);
    }

    [Fact]
    public async Task RetainedBaselineKeepsExistingTasksAndCallerDefaultsDuringInitialIndexing()
    {
        var original = Value("baseline");
        var state = Fresh("Return exactly the existing greeting as message, preserving the baseline.");
        state.Request.Baseline = new() { Inputs = [new() { Name = "unused", Type = new() { Kind = "string" }, Required = false,
            Default = new() { Kind = "string", Text = "retained" } }], Root = new() { Tasks = [original] } };
        state.Plan = PlanningConstruction.Clone(state.Request.Baseline);

        var before = JsonSerializer.Serialize(original, PlanningJsonContext.Default.PlanTask);
        var runtime = new TestRuntime { Respond = (request, purpose) => Wire(request, purpose switch
        {
            PlanningCompactConstruction.IntentPurpose => Index(request),
            PlanningCompactConstruction.SelectPurpose => SelectBlock(),
            PlanningCompactConstruction.ImplementationPurpose => Implement(request, "close", inputs: ["baseline"]),
            PlanningConstruction.DraftPurpose => Draft(request, new() { RequirementIds = ["req_0"], CloseScopes = ["/root"], CompleteBlock = true, Complete = true,
                Outputs = [new("message", new() { Kind = "output", Source = "baseline", Port = "message" })] }),
            _ => Reviewed()
        }) };
        state = await PlannerFixture.RunAsync(runtime, state);
        Assert.True(state.Status == PlanningStatus.FinalReview, string.Join(';', state.Diagnostics.Select(d => d.Message)));
        Assert.Equal(before, JsonSerializer.Serialize(Assert.Single(state.Plan!.Root.Tasks), PlanningJsonContext.Default.PlanTask));
        Assert.Equal("retained", Assert.Single(state.Requirements!.Inputs!).Default!.Text);
        Assert.True(PlanningClarifications.SameInputs(state.Request.Baseline!.Inputs, state.Plan.Inputs));
        PlanningArtifactApproval.Verify(state);
    }

    [Fact]
    public async Task IntentInterfacesRetainLiteralDefaultsEnumsAndArrayCardinality()
    {
        var runtime = new TestRuntime { Respond = (request, _) =>
        {
            var response = Index(request);
            response["clauses"]![0]!["inputs"] = JsonNode.Parse("""
                [{"name":"selection","required":false,"type":{"kind":"string","nullable":false,"enum":["A","B"]},"default":{"kind":"string","text":"B"}},
                 {"name":"labels","required":false,"type":{"kind":"array","nullable":false,"items":{"kind":"string","nullable":false},"minItems":1,"maxItems":2},
                  "default":{"kind":"array","items":[{"kind":"string","text":"A"}]}},
                 {"name":"missing","required":false,"type":{"kind":"string","nullable":true},"default":{"kind":"null"}},
                 {"name":"record","required":false,"type":{"kind":"object","nullable":false,"fields":[{"name":"enabled","required":true,"type":{"kind":"boolean","nullable":false}}]},
                  "default":{"kind":"object","members":[{"name":"enabled","value":{"kind":"boolean","boolean":false}}]}}]
                """);
            return Wire(request, InterfaceResponse(request, response["clauses"]![0]!["inputs"]!.DeepClone().AsArray(), response["clauses"]![0]!["outputs"]!.DeepClone().AsArray()));
        } };
        var state = await new HybridWorkflowPlanner().AdvanceAsync(Fresh("Allow selection A or B with default B; one or two labels defaulting to A; nullable missing defaults to null; record.enabled defaults to false. Return Hello."),
            new() { ExpectedRevision = 0 }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Diagnostics);
        var inputs = state.Requirements!.Inputs!;
        Assert.Equal(["A", "B"], inputs[0].Type.Enum);
        Assert.Equal("B", inputs[0].Default!.Text);
        Assert.Equal(1, inputs[1].Type.MinItems); Assert.Equal(2, inputs[1].Type.MaxItems);
        Assert.Equal("A", Assert.Single(inputs[1].Default!.Items).Text);
        Assert.Equal("null", inputs[2].Default!.Kind);
        Assert.False(Assert.Single(inputs[3].Default!.Members).Value.Boolean);
        Assert.True(PlanningClarifications.SameInputs(inputs, PlannerFixture.Clone(state).Requirements!.Inputs));
        Assert.All(state.RequestMeasurements!, measurement => PlannerFixture.ObserveInputBudget(measurement));
    }

    [Theory]
    [InlineData("default")]
    [InlineData("bounds")]
    [InlineData("missing_default")]
    public async Task InvalidDeclaredInterfaceConstraintsCannotBecomeAcceptedIntent(string invalid)
    {
        var runtime = new TestRuntime { Respond = (request, _) =>
        {
            var response = Index(request);
            response["clauses"]![0]!["inputs"] = invalid == "missing_default" ? JsonNode.Parse("""
                [{"name":"selection","required":false,"type":{"kind":"string","nullable":false}}]
                """) : invalid == "default" ? JsonNode.Parse("""
                [{"name":"selection","required":false,"type":{"kind":"string","nullable":false,"enum":["A","B"]},"default":{"kind":"string","text":"C"}}]
                """) : JsonNode.Parse("""
                [{"name":"labels","required":true,"type":{"kind":"array","nullable":false,"items":{"kind":"string","nullable":false},"minItems":3,"maxItems":2}}]
                """);
            return Wire(request, InterfaceResponse(request, response["clauses"]![0]!["inputs"]!.DeepClone().AsArray(), response["clauses"]![0]!["outputs"]!.DeepClone().AsArray()));
        } };
        var state = await new HybridWorkflowPlanner().AdvanceAsync(Fresh(), new() { ExpectedRevision = 0 }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Requirements?.Inputs ?? []);
        Assert.Contains(state.Diagnostics, d => d.Code == (invalid switch { "default" => "TASK_DEFAULT_INVALID", "bounds" => "TASK_TYPE_INVALID", _ => "TASK_DEFAULT_REQUIRED" }));
        Assert.False(PlanningCompactConstruction.SourcesComplete(state));
    }

    [Fact]
    public async Task PublicOutputCannotReplaceProducedEvidenceWithAnIndexedDefault()
    {
        var runtime = new TestRuntime { Respond = (request, _) =>
        {
            var response = Index(request);
            response["clauses"]![0]!["outputs"]![0]!["default"] = new JsonObject { ["kind"] = "string", ["text"] = "Invented result" };
            return new() { Json = response }; // Exercise exact response-schema rejection without fixture projection.
        } };
        var state = await new HybridWorkflowPlanner().AdvanceAsync(Fresh(), new() { ExpectedRevision = 0 }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Requirements?.Outputs ?? []);
        Assert.NotEmpty(state.Diagnostics);
        Assert.False(PlanningCompactConstruction.SourcesComplete(state));
    }

    [Fact]
    public async Task RequestedDiscoveryPageReplacesTheInitialMatchingDirectory()
    {
        var state = await PlannerFixture.RunAsync(new TestRuntime { Respond = Simple }, Fresh());
        state.Construction!.Compact!.CurrentStep = new() { Kind = "operation", RequirementIds = ["req_0"] };
        state.Construction!.Evidence = new() { ["page:operations:4"] = new JsonObject { ["offset"] = 4, ["items"] = new JsonArray("later-operation") },
            ["page:sources:2"] = new JsonObject { ["offset"] = 2, ["items"] = new JsonArray("later-source") } };
        var context = PlanningCompactConstruction.DiscoveryContext(state);
        Assert.Null(context["descriptors"]); Assert.Null(context["sources"]);
        Assert.Equal("later-operation", context["evidence"]!["page:operations:4"]!["items"]![0]!.ToString());
        Assert.Equal("later-source", context["evidence"]!["page:sources:2"]!["items"]![0]!.ToString());
    }

    [Fact]
    public async Task ReusableGroupIsConstructedBeforeItsCallUsingOnlyTheClosedInterface()
    {
        var step = 0;
        var runtime = new TestRuntime();
        runtime.Respond = (request, purpose) =>
        {
            if (purpose == PlanningCompactConstruction.IntentPurpose) return Wire(request, Index(request));
            if (purpose == PlanningCompactConstruction.SelectPurpose) return Wire(request, SelectBlock(objective: "Build the reusable greeting interface.", expected: "Return the exact supplied word as message."));
            if (purpose == PlanningCompactConstruction.ImplementationPurpose)
            {
                Assert.NotEqual(1, step); // The retained group responsibility drafts its next fragment directly.
                var response = Implement(request, step == 0 ? "group" : "call", "/root", close: step == 2);
                if (step < 2) response["step"]!["outputNames"] = new JsonArray();
                if (step == 2)
                {
                    Assert.Contains("\"group\":\"reusable\"", Context(request)["interfaces"]!.ToJsonString(), StringComparison.Ordinal);
                    response["step"]!["groupId"] = "reusable";
                }
                return Wire(request, response);
            }
            if (purpose == PlanningConstruction.DraftPurpose)
            {
                if (step == 1)
                {
                    var scope = Context(request)["scopeGroup"]!;
                    Assert.Equal("word", Assert.Single(scope["inputs"]!.AsArray())!["name"]!.ToString());
                    Assert.Equal("Build the reusable greeting interface.", scope["intent"]!["objective"]!.ToString());
                    Assert.Equal("Return the exact supplied word as message.", scope["intent"]!["expectedOutputs"]![0]!.ToString());
                    Assert.Null(scope["body"]);
                }
                var extension = step++ switch
                {
                    0 => new PlanningConstructionExtension { CompleteBlock = false, Groups = [new() { Id = "reusable", Inputs = [new() { Name = "word", Type = new() { Kind = "string" } }],
                        Body = new() { Tasks = [new() { Id = "assemble", Kind = "value", Objective = "Return the supplied word.",
                            Outputs = [new("message", new() { Kind = "input", Source = "word" })] }] } }], RequirementIds = ["req_0"],
                        ContinueInScope = "/groups/reusable/body" },
                    1 => new() { CompleteBlock = false, Scope = "/groups/reusable/body",
                        Outputs = [new("message", new() { Kind = "output", Source = "assemble", Port = "message" })], CloseScopes = ["/groups/reusable/body"], RequirementIds = ["req_0"] },
                    _ => new() { Tasks = [new() { Id = "invoke", Kind = "call", Group = "reusable", Objective = "Return the greeting using the requested reusable group.",
                        Inputs = [new("word", new() { Kind = "string", Text = "Hello" })] }],
                        Outputs = [new("message", new() { Kind = "output", Source = "invoke", Port = "message" })], RequirementIds = ["req_0"], CloseScopes = ["/root"], CompleteBlock = true, Complete = true }
                };
                if (step == 3)
                {
                    var group = Context(request)["group"]!;
                    Assert.Equal("word", group["inputs"]![0]!["name"]!.ToString());
                    Assert.Equal("string", group["outputs"]![0]!["schema"]!["type"]!.ToString());
                    Assert.Null(group["body"]);
                    Assert.DoesNotContain("assemble", group.ToJsonString(), StringComparison.Ordinal);
                }
                return Wire(request, Draft(request, extension));
            }
            return Wire(request, Reviewed());
        };
        var state = await PlannerFixture.RunAsync(runtime, Fresh("Use a reusable group to return exactly Hello as message."));
        Assert.True(state.Status == PlanningStatus.FinalReview, string.Join(';', state.Diagnostics.Select(d => d.Code + ":" + d.Message)));
        Assert.Single(state.Plan!.Groups); Assert.Equal("call", Assert.Single(state.Plan.Root.Tasks).Kind);
        PlanningArtifactApproval.Verify(state);
        var opening = state.Construction!.Checkpoints[0];
        Assert.Equal("Build the reusable greeting interface.", opening.Step!.Objective);
        Assert.Equal("reusable", opening.Fragment["groups"]![0]!.ToString());
        var saved = JsonSerializer.Deserialize(JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession), PlanningJsonContext.Default.PlanningSession)!;
        Assert.Equal("Return the exact supplied word as message.", PlanningCompactConstruction.GroupInterface(saved, "reusable")!["intent"]!["expectedOutputs"]![0]!.ToString());
        PlanningConstruction.LoadEvidence(saved, ["scope:/groups/reusable/body"]);
        Assert.Equal("Build the reusable greeting interface.", saved.Construction!.Evidence!["scope:/groups/reusable/body"]!["group"]!["intent"]!["objective"]!.ToString());
        saved.Plan!.Groups[0].Body.Tasks.Add(new() { Id = "nested", Kind = "foreach", Body = new() });
        saved.Construction!.OpenScopes = ["/groups/reusable/body", "/tasks/nested/body"];
        saved.Construction!.Compact!.CurrentStep = new() { Kind = "value", Scope = "/tasks/nested/body", RequirementIds = ["req_0"] };
        Assert.Equal("reusable", PlanningCompactConstruction.ScopeGroup(saved, "/tasks/nested/body")!.Id);
        Assert.Equal("Build the reusable greeting interface.", PlanningCompactConstruction.Context(saved)["scopeGroup"]!["intent"]!["objective"]!.ToString());
        saved.Construction!.Checkpoints[0].InvalidatedTaskIds.Add("invalidated-original");
        Assert.Null(PlanningCompactConstruction.GroupInterface(saved, "reusable")!["intent"]);
        Assert.DoesNotContain("\"step\"", JsonSerializer.Serialize(new PlanningConstructionCheckpoint(), PlanningJsonContext.Default.PlanningConstructionCheckpoint), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(PlanningMode.Auto)]
    [InlineData(PlanningMode.Interactive)]
    public async Task LiteralChoiceCanBeDeclaredThenConsumedWithExistingSelectionBehavior(string mode)
    {
        var step = 0;
        var runtime = new TestRuntime { Respond = (request, purpose) =>
        {
            if (purpose == PlanningCompactConstruction.IntentPurpose) return Wire(request, Index(request));
            if (purpose == PlanningCompactConstruction.SelectPurpose) return Wire(request, SelectBlock());
            if (purpose == PlanningCompactConstruction.ImplementationPurpose)
            {
                var response = Implement(request, step == 0 ? "choice" : "value", close: step == 1);
                if (step == 0) response["step"]!["outputNames"] = new JsonArray();
                if (step == 1)
                {
                    Assert.Contains("\"choice\":\"greeting\"", Context(request)["interfaces"]!.ToJsonString(), StringComparison.Ordinal);
                    response["step"]!["inputs"] = new JsonArray(new JsonObject { ["kind"] = "choice", ["source"] = "greeting" });
                }
                return Wire(request, response);
            }
            if (purpose == PlanningConstruction.DraftPurpose)
            {
                var extension = step++ == 0 ? new PlanningConstructionExtension { CompleteBlock = false, RequirementIds = ["req_0"], Choices = [new() { Id = "greeting", Question = "Choose the greeting.",
                    Type = new() { Kind = "string" }, Recommended = "hello", Alternatives = [new("hello", "Hello", new() { Kind = "string", Text = "Hello" }), new("hi", "Hi", new() { Kind = "string", Text = "Hi" })] }] }
                    : new() { RequirementIds = ["req_0"], Tasks = [new() { Id = "chosen", Kind = "value", Objective = "Return the selected greeting.",
                        Outputs = [new("message", new() { Kind = "choice", Source = "greeting" })] }],
                        Outputs = [new("message", new() { Kind = "output", Source = "chosen", Port = "message" })], CloseScopes = ["/root"], CompleteBlock = true, Complete = true };
                if (step == 2) Assert.Equal("hello", Context(request)["choices"]![0]!["selected"]!.ToString());
                return Wire(request, Draft(request, extension));
            }
            return Wire(request, Reviewed());
        } };
        var state = Fresh("Choose Hello or Hi, recommending Hello, and return the choice as message."); state.Request.Mode = mode;
        var planner = new HybridWorkflowPlanner(); var selections = 0;
        for (var i = 0; i < 25 && !PlanningStatus.IsTerminal(state.Status) && state.Status != PlanningStatus.FinalReview; i++)
        {
            var command = state.Status == PlanningStatus.Clarification
                ? new PlanningCommand { Kind = "choose", ExpectedRevision = state.Revision, Selections = new() { ["greeting"] = "hello" } }
                : new() { ExpectedRevision = state.Revision };
            if (command.Kind == "choose") selections++;
            state = await planner.AdvanceAsync(state, command, runtime, PlannerFixture.Ct);
        }
        Assert.True(state.Status == PlanningStatus.FinalReview, string.Join(';', state.Diagnostics.Select(d => d.Code + ":" + d.Message)));
        Assert.Equal(mode == PlanningMode.Auto ? 0 : 1, selections);
        Assert.Equal("hello", Assert.Single(state.Plan!.Choices).Selected);
        PlanningArtifactApproval.Verify(state);
        var duplicate = PlanningConstruction.Clone(state.Plan); duplicate.Root.Tasks.Add(new() { Id = "duplicate", Kind = "value", Objective = "Invalid duplicate choice use",
            Outputs = [new("other", new() { Kind = "choice", Source = "greeting" })] });
        Assert.Contains(TaskPlanCompiler.ValidateConstruction(duplicate, state.Catalog!, state.Request, new HashSet<string> { "/root" }).Diagnostics, d => d.Code == "CHOICE_SLOT_INVALID");
        var unbound = PlanningConstruction.Clone(state.Plan); unbound.Root = new();
        Assert.Contains(new TaskPlanCompiler().Compile(unbound, state.Catalog!, state.Request).Diagnostics, d => d.Code == "CHOICE_SLOT_INVALID");
    }


    [Fact]
    public async Task DiscoveryAndContinuationRemainBoundToTheSelectedBusinessSubstep()
    {
        const string objective = "Read the exact independently supplied record.";
        var catalog = new ScopedCatalog(); var pages = 0;
        var runtime = new TestRuntime { Capabilities = catalog, Respond = (request, purpose) =>
        {
            if (purpose == PlanningCompactConstruction.IntentPurpose) return Wire(request, Index(request));
            if (purpose == PlanningCompactConstruction.SelectPurpose) return Wire(request, SelectBlock(objective: objective, expected: "The exact independently supplied record is available for later work."));
            if (purpose == PlanningCompactConstruction.ImplementationPurpose)
            { var selection = Implement(request, "value", close: false); selection["step"]!["kind"] = null; return Wire(request, selection); }
            if (pages > 0) Assert.Equal("next", Context(request)["providerRequests"]!["items"]![0]!["cursor"]!.ToString());
            return Wire(request, new() { ["binding"] = null, ["clarifications"] = null, ["evidenceRequests"] = null,
                ["discoveryRequests"] = new JsonArray(new JsonObject { ["sourceId"] = "source", ["cursor"] = pages++ == 0 ? null : "next", ["query"] = null, ["operationIds"] = null,
                    ["focusId"] = Context(request)["providerRequests"]!["items"]![0]!["focusId"]!.DeepClone(),
                    ["justification"] = "This declared source reads the exact record needed by this implementation." }) });
        } };
        var state = Fresh("First read the specified record, then do unrelated later business work."); var planner = new HybridWorkflowPlanner();
        for (var i = 0; i < 5; i++) state = await planner.AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Equal([objective, objective], catalog.Queries);
        Assert.All(state.Discovery.Pages, page => Assert.Equal(objective, page.Query));
        var invalid = new JsonObject { ["binding"] = null, ["clarifications"] = null, ["evidenceRequests"] = null,
            ["discoveryRequests"] = new JsonArray(new JsonObject { ["sourceId"] = "source", ["cursor"] = null, ["query"] = state.Request.Prompt, ["operationIds"] = null }) };
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(invalid, PlanningCompactConstruction.DiscoverySchema(state)));
    }

    private sealed class ScopedCatalog : ICapabilityCatalog
    {
        internal List<string?> Queries { get; } = [];
        public Task<IReadOnlyList<CapabilitySource>> ListSourcesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<CapabilitySource>>([new("source", "Declared scoped reads")]);
        public Task<CapabilityPage> ListAsync(string sourceId, string? cursor, CancellationToken ct, string? query = null, string? producedArtifactKind = null)
        { Queries.Add(query); return Task.FromResult(new CapabilityPage(sourceId, cursor, [], cursor is null ? "next" : null, Query: query)); }
        public Task<PlanningCapability> ResolveAsync(CapabilitySummary summary, CancellationToken ct) => throw new InvalidOperationException("This navigation test resolves no operation.");
    }

}
