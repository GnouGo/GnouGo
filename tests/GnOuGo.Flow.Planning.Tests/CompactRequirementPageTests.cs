using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class CompactRequirementPageTests
{
    [Theory]
    [InlineData(120)]
    [InlineData(121)]
    [InlineData(391)]
    public async Task SelectedLateOriginalAndItsMissingPublicReturnAreAvailableTogether(int seed)
    {
        var random = new Random(seed);
        var (state, runtime) = await Ready(["Prepare the source. "], selectBlock: false);
        var count = random.Next(12, 21);
        for (var index = 1; index < count; index++) AppendPage(state, $"Return the requested observation {index}. ");
        var focus = random.Next(9, count);
        var id = "req_" + focus;
        var output = "return_" + focus;
        state.Requirements!.Outputs = Enumerable.Range(0, count).Select(i => new TaskInput
            { Name = "return_" + i, Required = true, Type = new() { Kind = "string" } }).ToList();
        var compact = state.Construction!.Compact!;
        compact.Sources.Single(source => source.Id == compact.RequirementSources[id].Single()).Outputs = [state.Requirements.Outputs[focus]];
        runtime.Respond = (request, _) => new() { Json = Wire(runtime, request, BusinessSelection(state, id)) };
        state = await Advance(state, runtime);
        var request = PlanningCompactConstruction.ImplementationRequest(PlannerFixture.Clone(state));
        var context = Context(request);
        Assert.Contains(id, Ids(context["requirements"]!));
        Assert.Equal(id, context["overallProgress"]!["expectedResults"]![0]!["requirementId"]!.ToString());
        var first = context["overallProgress"]!["missingDeliverableBindings"]![0]!;
        Assert.Equal(output, first["name"]!.ToString());
        Assert.Equal(id, Assert.Single(first["declaredBy"]!.AsArray())!.ToString());
        Assert.Equal("page:outputs:" + focus / 8 * 8, first["directory"]!.ToString());
        var selection = Selection(state);
        selection["step"]!["outputNames"] = new JsonArray(output);
        Assert.Empty(PlanningContractValidation.ValidateInstance(selection, request.StructuredOutputSchema!));
        var inspection = PlanningCompactConstruction.InspectOverallProgress(state)!;
        Assert.Equal(count, inspection["originalObligations"]!.AsArray().Count);
        Assert.Contains(inspection["originalObligations"]!.AsArray(), row => row!["id"]!.ToString() == id &&
            row["sources"]![0]!.ToString() == "source:" + compact.RequirementSources[id].Single());
        Assert.False(inspection["executionObserved"]!.GetValue<bool>());
    }

    [Fact]
    public async Task WorkflowReturnRetainsItsDeclaringObligationOutsideTheCurrentBlock()
    {
        var (state, runtime) = await Ready(["Acquire the observation. "], selectBlock: false);
        foreach (var clause in new[] { "Assess the observation. ", "Check eligibility separately. ", "Return a summary. " })
            AppendPage(state, clause);
        var summary = new TaskInput { Name = "summary", Required = true, Type = new() { Kind = "string" } };
        state.Requirements!.Outputs = [summary, new() { Name = "other", Required = true, Type = new() { Kind = "string" } }];
        var compact = state.Construction!.Compact!;
        compact.Sources.Single(source => source.Id == compact.RequirementSources["req_3"].Single()).Outputs = [summary];
        runtime.Respond = (request, _) => new() { Json = Wire(runtime, request, BusinessSelection(state, "req_0")) };
        state = await Advance(state, runtime);
        var context = Context(PlanningCompactConstruction.ImplementationRequest(PlannerFixture.Clone(state)));
        var missing = context["overallProgress"]!["missingDeliverableBindings"]!.AsArray();
        Assert.Equal("req_3", Assert.Single(missing[0]!["declaredBy"]!.AsArray())!.ToString());
        Assert.Null(missing[1]!["declaredBy"]);
        Assert.Equal("req_0", Assert.Single(PlanningCompactConstruction.CurrentBlock(state)!.RequirementIds));
        Assert.Empty(state.Plan?.Root.Outputs ?? []);
    }

    [Fact]
    public async Task AdjacentOriginalConstraintRemainsSelectableAcrossIndexingPages()
    {
        var (state, runtime) = await Ready(["Inspect the supplied source. ", "Retain the requested report. "], selectBlock: false);
        const string constraint = "Use the declared source revision and the caller-owned local directory for that inspection.";
        AppendPage(state, constraint);
        var originals = Originals(state);
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningCompactConstruction.SelectPurpose, purpose);
            var rows = Context(request)["requirements"]!.AsArray();
            Assert.Equal(["req_0", "req_1", "req_2"], Ids(rows));
            Assert.Equal(constraint, rows[2]!["original"]!.ToString());
            Assert.NotEqual(state.Construction!.Compact!.RequirementSources["req_0"][0], state.Construction.Compact.RequirementSources["req_2"][0]);
            var response = Wire(runtime, request, BusinessSelection(state, "req_0", "req_2"));
            Assert.Empty(PlanningContractValidation.ValidateInstance(response, request.StructuredOutputSchema!));
            return new() { Json = response };
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(["req_0", "req_2"], PlanningCompactConstruction.CurrentBlock(state)!.RequirementIds);
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningCompactConstruction.ImplementationPurpose, purpose);
            return new() { Json = Wire(runtime, request, Selection(state)) };
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        var draft = PlanningConstruction.DraftRequest(state, repair: false);
        Assert.Equal(["req_0", "req_2"], Ids(Context(draft)["requirements"]!));
        Assert.Equal(constraint, Context(draft)["requirements"]![1]!["original"]!.ToString());
        Assert.Equal(originals, Originals(state));
        Assert.Equal(0, state.ReplanAttempts);
    }

    [Fact]
    public async Task InitialSelectionShowsAdjacentOriginalConstraintsBeforeChoosingAContainer()
    {
        string[] clauses = ["Accept the original observations. ", "Transform each observation in a reusable group. ",
            "Run the per-observation calls concurrently and preserve their order."];
        var (state, runtime) = await Ready(clauses, selectBlock: false);
        state.Construction!.Requirements[0].Status = "closed";
        var originals = Originals(state);
        var calls = state.ModelCalls;
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningCompactConstruction.SelectPurpose, purpose);
            Assert.Equal(["req_1", "req_2"], Ids(Context(request)["requirements"]!));
            Assert.Equal(clauses.Skip(1), Context(request)["requirements"]!.AsArray().Select(row => row!["original"]!.ToString()));
            return new() { Json = Wire(runtime, request, BusinessSelection(state, "req_1", "req_2")) };
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningCompactConstruction.ImplementationPurpose, purpose);
            var context = Context(request);
            Assert.Equal(["req_0", "req_1", "req_2"], Ids(context["requirements"]!));
            Assert.Equal(clauses, context["requirements"]!.AsArray().Select(requirement => requirement!["original"]!.ToString()));
            Assert.All(context["requirements"]!.AsArray(), requirement => Assert.NotEmpty(requirement!["sources"]!.AsArray()));
            Assert.Null(context["nextRequirements"]);
            var selection = Selection(state);
            selection["step"]!["kind"] = "foreach";
            selection = Wire(runtime, request, selection);
            Assert.Empty(PlanningContractValidation.ValidateInstance(selection, request.StructuredOutputSchema!));
            var limit = PlanningConstructionPhasePolicies.Resolve(state.Request, PlanningCompactConstruction.ImplementationPurpose).MaxInputTokens;
            PlannerFixture.ObserveInputBudget(PlanningRequestMeasurements.Measure(request, PlanningCompactConstruction.ImplementationPurpose, limit));
            return new() { Json = selection };
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(calls + 2, state.ModelCalls);
        Assert.Equal(["req_1", "req_2"], state.Construction!.Compact!.CurrentStep!.RequirementIds);
        var draft = PlanningConstruction.DraftRequest(state, repair: false);
        Assert.Equal(["req_0", "req_1", "req_2"], Ids(Context(draft)["requirements"]!));
        Assert.Equal(["closed", "remaining", "remaining"], state.Construction.Requirements.Select(requirement => requirement.Status));
        Assert.Empty(state.Construction.Checkpoints);
        Assert.Equal(originals, Originals(state));
        Assert.Equal(0, state.ReplanAttempts);
    }


    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeparatePagesRemainTogetherUntilStepSelectionIncludingExactRecovery(bool interrupted)
    {
        var clauses = Enumerable.Range(0, 9).Select(index => $"Keep original value {index}. ").ToArray();
        var (state, runtime) = await Ready(clauses);
        var originals = Originals(state);
        var baseline = PlanningConstruction.Hash(state.Plan);
        runtime.Respond = (request, _) => new() { Json = Wire(runtime, request, Evidence(state, "page:requirements:0")) };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        var first = state.Construction!.Evidence!["page:requirements:0"]!.ToJsonString();
        var next = state.Construction.Evidence["page:requirements:0"]!["next"]!.ToString();
        var calls = state.ModelCalls;
        string? issued = null;
        if (interrupted)
        {
            using var interruption = CancellationTokenSource.CreateLinkedTokenSource(PlannerFixture.Ct);
            runtime.Respond = (_, _) => { interruption.Cancel(); throw new OperationCanceledException(interruption.Token); };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new HybridWorkflowPlanner().AdvanceAsync(state,
                new() { ExpectedRevision = state.Revision }, runtime, interruption.Token));
            state = PlannerFixture.Clone(runtime.Checkpoints.Last(checkpoint => checkpoint.PendingCall is not null));
            issued = JsonSerializer.Serialize(state.PendingCall!.Request, PlanningJsonContext.Default.LLMRequest);
            Assert.Equal(calls + 1, state.ModelCalls);
        }
        runtime.Respond = (request, _) =>
        {
            if (issued is not null) Assert.Equal(issued, JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
            return new() { Json = Wire(runtime, request, Evidence(state, next)) };
        };
        state = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(calls + 1, state.ModelCalls);
        Assert.Equal(first, state.Construction!.Evidence!["page:requirements:0"]!.ToJsonString());
        Assert.Equal(2, state.Construction.Evidence.Count);
        var allIds = state.Requirements!.Outcomes.Select(requirement => requirement.Id).ToArray();
        var block = JsonSerializer.Serialize(PlanningCompactConstruction.CurrentBlock(state), PlanningJsonContext.Default.PlanningConstructionBlock);
        var beforeRepeat = Snapshot(state);
        var repeated = Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, [next],
            followup: Followup, purpose: PlanningCompactConstruction.ImplementationPurpose));
        Assert.Contains(repeated.Diagnostics, finding => finding.Code == "REPLAN_NO_PROGRESS");
        Assert.Equal(beforeRepeat, Snapshot(state));
        runtime.Respond = (request, _) =>
        {
            Assert.Equal(2, Context(request)["evidence"]!.AsObject().Count);
            Assert.Equal(allIds, Context(request)["block"]!["requirementIds"]!.AsArray().Select(id => id!.ToString()));
            var selection = Wire(runtime, request, Selection(state));
            Assert.Empty(PlanningContractValidation.ValidateInstance(selection, request.StructuredOutputSchema!));
            var narrowed = selection.DeepClone().AsObject();
            narrowed["step"]!["requirementIds"] = new JsonArray("req_1", "req_8");
            Assert.NotEmpty(PlanningContractValidation.ValidateInstance(narrowed, request.StructuredOutputSchema!));
            PlannerFixture.ObserveInputBudget(PlanningRequestMeasurements.Measure(request, PlanningCompactConstruction.ImplementationPurpose, 6000));
            return new() { Json = selection };
        };
        state = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(allIds, state.Construction!.Compact!.CurrentStep!.RequirementIds);
        Assert.Equal(block, JsonSerializer.Serialize(PlanningCompactConstruction.CurrentBlock(state), PlanningJsonContext.Default.PlanningConstructionBlock));
        Assert.Null(state.Construction.Evidence);
        Assert.Empty(state.Construction.EvidenceRequests);
        Assert.Equal(0, state.ReplanAttempts);
        Assert.Equal(originals, Originals(state));
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
    }

    [Fact]
    public async Task OneEvidenceReadKeepsSiblingObligationsSelectableTogether()
    {
        var (state, runtime) = await Ready();
        var originals = Originals(state);
        var calls = state.ModelCalls;
        runtime.Respond = (request, _) => new() { Json = Wire(runtime, request, Evidence(state, "page:requirements:0")) };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        var page = state.Construction!.Evidence!["page:requirements:0"]!;
        Assert.Equal(["req_0", "req_1", "req_2"], Ids(page["items"]!));
        Assert.Null(page["next"]);
        Assert.Equal(2, state.Construction.Compact!.RequirementOffset);
        var evidence = page.ToJsonString();
        state = PlannerFixture.Clone(state);
        Assert.Equal(evidence, state.Construction!.Evidence!["page:requirements:0"]!.ToJsonString());
        runtime.Respond = (request, _) =>
        {
            var context = Context(request);
            Assert.Empty(context["requirements"]!.AsArray());
            Assert.Equal(["req_0", "req_1", "req_2"], Ids(context["evidence"]![runtime.EvidenceId(request, "page:requirements:0")]!["items"]!));
            Assert.Null(context["nextRequirements"]);
            var response = Wire(runtime, request, Selection(state));
            Assert.Empty(PlanningContractValidation.ValidateInstance(response, request.StructuredOutputSchema!));
            var limit = PlanningConstructionPhasePolicies.Resolve(state.Request, PlanningCompactConstruction.ImplementationPurpose).MaxInputTokens;
            PlannerFixture.ObserveInputBudget(PlanningRequestMeasurements.Measure(request, PlanningCompactConstruction.ImplementationPurpose, limit));
            return new() { Json = response };
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(["req_0", "req_1", "req_2"], state.Construction!.Compact!.CurrentStep!.RequirementIds);
        Assert.Equal(calls + 2, state.ModelCalls);
        Assert.Equal(0, state.ReplanAttempts);
        Assert.All(state.Construction.Requirements, requirement => Assert.Equal("remaining", requirement.Status));
        Assert.Empty(state.Construction.Checkpoints);
        Assert.Equal(originals, Originals(state));
    }

    [Fact]
    public async Task SelectionOmitsOnlyExactRetainedOriginalsAndKeepsAcceptedContributions()
    {
        var (state, _) = await Ready();
        PlanningConstruction.LoadEvidence(state, ["page:requirements:0"]);
        var page = state.Construction!.Evidence!["page:requirements:0"]!.ToJsonString();
        Assert.Null(PlanningCompactConstruction.ImplementationContext(state)["requirements"]);

        var source = state.Construction.Compact!.Sources.Single(source =>
            source.Id == state.Construction.Compact.RequirementSources["req_0"][0]);
        source.Text = "Keep the changed original source.";
        source.Version = PlanningGraphCompiler.Fingerprint(source.Text);
        state.Construction.Requirements.Single(requirement => requirement.Id == "req_1").Status = "in_progress";
        var refreshed = PlanningCompactConstruction.ImplementationContext(state);
        Assert.Equal(["req_0", "req_1"], Ids(refreshed["requirements"]!));
        Assert.Equal(source.Text, refreshed["requirements"]![0]!["sources"]![0]!["text"]!.ToString());
        Assert.Equal("in_progress", refreshed["requirements"]![1]!["status"]!.ToString());

        state.Plan = new() { Root = new() { Tasks = [new() { Id = "prior", Kind = "value", Objective = "Retain the prior result.",
            Outputs = [new("result", new() { Kind = "number", Number = 7 })] }] } };
        state.Construction.Checkpoints.Add(new() { Sequence = 1, RequirementIds = ["req_2"], TaskIds = ["prior"] });
        state.Construction.Requirements.Single(requirement => requirement.Id == "req_2").Checkpoints.Add(1);
        var contributed = PlanningCompactConstruction.ImplementationContext(state);
        Assert.Equal(["req_0", "req_1", "req_2"], Ids(contributed["requirements"]!));
        var contribution = contributed["requirements"]![2]!;
        Assert.Equal("remaining", contribution["status"]!.ToString());
        Assert.Equal(1, contribution["acceptedProgress"]!["checkpointCount"]!.GetValue<int>());
        Assert.Equal(page, state.Construction.Evidence["page:requirements:0"]!.ToJsonString());
    }

    [Fact]
    public async Task PendingSelectionRecoversItsExactRequestAndCapturedPageBehavior()
    {
        var (state, runtime) = await Ready();
        using var interruption = CancellationTokenSource.CreateLinkedTokenSource(PlannerFixture.Ct);
        runtime.Respond = (_, _) =>
        {
            interruption.Cancel();
            throw new OperationCanceledException(interruption.Token);
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new HybridWorkflowPlanner().AdvanceAsync(state,
            new() { ExpectedRevision = state.Revision }, runtime, interruption.Token));
        state = PlannerFixture.Clone(runtime.Checkpoints.Last(checkpoint => checkpoint.PendingCall is not null));
        Assert.Empty(state.Diagnostics);
        var issued = JsonSerializer.Serialize(state.PendingCall!.Request, PlanningJsonContext.Default.LLMRequest);
        var calls = state.ModelCalls;
        var corrections = state.ReplanAttempts;
        var activeMilliseconds = state.ActiveMilliseconds;
        var originals = Originals(state);
        var receipts = new Dictionary<string, LLMResponse>(StringComparer.Ordinal)
        { [state.PendingCall!.Id] = new() { Json = Wire(runtime, state.PendingCall.Request, Evidence(state, "page:requirements:0")) } };
        var physicalCalls = 0;
        var recovery = new TestRuntime { Respond = (request, _) =>
        {
            Assert.Equal(issued, JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
            if (receipts.TryGetValue(request.ClientRequestId!, out var receipt)) return receipt;
            physicalCalls++;
            throw new InvalidOperationException("Recovery must consume the exact saved receipt.");
        } };
        state = await Advance(state, recovery);
        Assert.Empty(state.Diagnostics);
        Assert.Single(recovery.Calls);
        Assert.Equal(0, physicalCalls);
        Assert.Equal(calls, state.ModelCalls);
        Assert.Equal(corrections, state.ReplanAttempts);
        Assert.True(state.ActiveMilliseconds >= activeMilliseconds);
        Assert.Null(state.PendingCall);
        Assert.Equal(["req_0", "req_1", "req_2"],
            Ids(state.Construction!.Evidence!["page:requirements:0"]!["items"]!));
        Assert.Equal(originals, Originals(state));
        Assert.Empty(state.Construction.Checkpoints);
    }

    [Fact]
    public async Task BoundedWholeClausesAndRetainedPagesStayStableAsUnrelatedRequirementsGrow()
    {
        var clauses = Enumerable.Range(0, 10).Select(index => $"Preserve {index}: 界😀. ").ToArray();
        var (state, _) = await Ready(clauses);
        AppendPage(state, "Keep the next independent result.");
        PlanningConstruction.LoadEvidence(state, ["page:requirements:0"], followup: Followup,
            purpose: PlanningCompactConstruction.ImplementationPurpose);
        var page = state.Construction!.Evidence!["page:requirements:0"]!;
        Assert.Equal(8, page["items"]!.AsArray().Count);
        Assert.Equal(clauses.Take(8), page["items"]!.AsArray().Select(item => item!["original"]!.ToString()));
        Assert.Equal("page:requirements:8", page["next"]!.ToString());
        Assert.Equal(7, state.Construction.Compact!.RequirementOffset);
        Assert.Null(PlanningCompactConstruction.ImplementationContext(state)["requirements"]);
        try
        {
            PlanningConstruction.LoadEvidence(state, ["page:requirements:8"], followup: Followup,
                purpose: PlanningCompactConstruction.ImplementationPurpose);
        }
        catch (PlanningResponseException error)
        {
            Assert.Fail(string.Join("; ", error.Diagnostics.Select(diagnostic => diagnostic.Code + ": " + diagnostic.Message)));
        }
        Assert.Equal(["req_8", "req_9", "req_10"], Ids(state.Construction.Evidence!["page:requirements:8"]!["items"]!));
        Assert.Equal(clauses.Skip(8).Append("Keep the next independent result."), state.Construction.Evidence["page:requirements:8"]!["items"]!.AsArray()
            .Select(item => item!["original"]!.ToString()));
        Assert.Null(state.Construction.Evidence!["page:requirements:8"]!["next"]);
        Assert.Equal(10, state.Construction.Compact.RequirementOffset);
        var before = Followup(state, out var beforeAddresses);
        var beforeContext = HostContext(before, beforeAddresses);
        for (var index = state.Requirements!.Outcomes.Count; index < 500; index++)
            AppendPage(state, $"Preserve independent obligation {index}.");
        var after = Followup(state, out var afterAddresses);
        var afterContext = HostContext(after, afterAddresses);
        Assert.Equal(Ids(beforeContext["evidence"]!["page:requirements:0"]!["items"]!),
            Ids(afterContext["evidence"]!["page:requirements:0"]!["items"]!));
        Assert.True(afterContext["omittedRequirementCount"]!.GetValue<int>() > 0);
        PlannerFixture.ObserveInputBudget(PlanningRequestMeasurements.Measure(after, PlanningCompactConstruction.ImplementationPurpose, 6000));
        Assert.All(state.Construction.Requirements, requirement => Assert.Equal("remaining", requirement.Status));
        Assert.Contains("界😀", page["items"]![0]!["original"]!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OversizedIndivisibleRequirementRemainsWholeAndFailsAdmissionAtomically()
    {
        var (state, _) = await Ready();
        var compact = state.Construction!.Compact!;
        var requirement = state.Requirements!.Outcomes[1] with { Description = new string('x', 24000) };
        state.Requirements.Outcomes[1] = requirement;
        compact.Sources.Clear(); compact.RequirementSources.Clear();
        state.Request.Prompt = string.Concat(state.Requirements.Outcomes.Select(value => value.Description));
        var offset = 0;
        foreach (var original in state.Requirements.Outcomes)
        {
            var sourceIds = new List<string>(); string? preceding = null;
            for (var start = 0; start < original.Description.Length;)
            {
                var length = PlanningCompactConstruction.OriginalPageLength(original.Description, start);
                var text = original.Description.Substring(start, length);
                var pageId = "request:" + offset;
                compact.Sources.Add(new() { Id = pageId, Kind = "page", Text = text, Indexed = true,
                    Version = PlanningGraphCompiler.Fingerprint(text), ContinuationOf = preceding });
                var sourceId = pageId + ":clause:0";
                compact.Sources.Add(new() { Id = sourceId, Kind = "requirement", Text = text, Indexed = true,
                    Version = PlanningGraphCompiler.Fingerprint(text), ContinuationOf = preceding is null ? null : preceding + ":clause:0" });
                sourceIds.Add(sourceId); preceding = pageId;
                start += length; offset += length;
            }
            compact.RequirementSources.Add(original.Id, sourceIds);
        }
        state.Construction.Requirements[0].Status = "closed";
        var initial = Followup(state);
        Assert.Equal(requirement.Description, Assert.Single(Context(initial)["requirements"]!.AsArray(), row => row?["id"]?.ToString() == requirement.Id)!["original"]!.ToString());
        var ceiling = PlanningConstructionPhasePolicies.Resolve(state.Request, PlanningCompactConstruction.ImplementationPurpose).MaxInputTokens;
        Assert.True(PlanningRequestMeasurements.Measure(initial, PlanningCompactConstruction.ImplementationPurpose, ceiling).EstimatedInputTokens > ceiling);
        var preview = PlannerFixture.Clone(state);
        Assert.True(PlanningCompactConstruction.LoadEvidence(preview, "page:requirements:1", out var exact));
        Assert.Equal(requirement.Description, Assert.Single(exact!["items"]!.AsArray())!["original"]!.ToString());
        var before = Snapshot(state);
        var failure = Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state,
            ["page:requirements:1"], followup: Followup, purpose: PlanningCompactConstruction.ImplementationPurpose));
        Assert.Contains(failure.Diagnostics, diagnostic => diagnostic.Code == "CONSTRUCTION_EVIDENCE_LIMIT");
        Assert.Equal(before, Snapshot(state));
        Assert.Equal("rejected_before_dispatch", Assert.Single(state.RequestMeasurements!,
            measurement => measurement.Phase == PlanningCompactConstruction.ImplementationPurpose).Admission);
        Assert.Equal(0, state.ReplanAttempts);
    }

    [Fact]
    public async Task RepeatingACoherentPageStillStopsWithoutDiscardingItsEvidence()
    {
        var (state, _) = await Ready();
        PlanningConstruction.LoadEvidence(state, ["page:requirements:0"], followup: Followup,
            purpose: PlanningCompactConstruction.ImplementationPurpose);
        state = PlannerFixture.Clone(state);
        var before = Snapshot(state);
        var failure = Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state,
            ["page:requirements:0"], followup: Followup, purpose: PlanningCompactConstruction.ImplementationPurpose));
        Assert.Contains(failure.Diagnostics, diagnostic => diagnostic.Code == "REPLAN_NO_PROGRESS");
        Assert.Equal(before, Snapshot(state));
        Assert.Equal(["req_0", "req_1", "req_2"], Ids(state.Construction!.Evidence!["page:requirements:0"]!["items"]!));
    }

    private static async Task<(PlanningSession State, TestRuntime Runtime)> Ready(string[]? clauses = null, bool selectBlock = true)
    {
        clauses ??= ["Read the original values. ", "Preserve their order and duplicates. ", "Return the complete result."];
        var runtime = new TestRuntime { Respond = (request, _) => new() { Json = new JsonObject
        {
            ["intent"] = new JsonObject { ["clauses"] = new JsonArray(clauses.Select(text => (JsonNode)new JsonObject
            { ["text"] = text, ["kind"] = "requirement", ["inputs"] = new JsonArray(), ["outputs"] = new JsonArray() }).ToArray()) }
        } } };
        var state = await Advance(PlannerFixture.Capture(new() { Request = new()
        { TenantId = "requirement-pages", Prompt = string.Concat(clauses), Options = new() { ["automatic_correction"] = true } } }), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.NotNull(state.Construction!.Limits.PhasePolicy);
        if (selectBlock)
        {
            runtime.Respond = (request, purpose) =>
            {
                Assert.Equal(PlanningCompactConstruction.SelectPurpose, purpose);
                return new() { Json = Wire(runtime, request, BusinessSelection(state, state.Requirements!.Outcomes.Select(requirement => requirement.Id).ToArray())) };
            };
            state = await Advance(state, runtime);
            Assert.Empty(state.Diagnostics);
        }
        return (state, runtime);
    }

    private static void AppendPage(PlanningSession state, string text)
    {
        var compact = state.Construction!.Compact!;
        var page = "request:" + state.Request.Prompt.Length;
        state.Request.Prompt += text;
        compact.Sources.Add(new() { Id = page, Kind = "page", Text = text, Indexed = true, Version = PlanningGraphCompiler.Fingerprint(text) });
        var id = page + ":clause:0";
        compact.Sources.Add(new() { Id = id, Kind = "requirement", Text = text, Indexed = true, Inputs = [], Outputs = [], Version = PlanningGraphCompiler.Fingerprint(text) });
        var requirement = "req_" + state.Requirements!.Outcomes.Count;
        state.Requirements.Outcomes.Add(new(requirement, text));
        state.Construction.Requirements.Add(new() { Id = requirement });
        compact.RequirementSources.Add(requirement, [id]);
    }

    private static LLMRequest Followup(PlanningSession state) => Followup(state, out _);

    private static LLMRequest Followup(PlanningSession state, out PlanningEvidenceAddresses? evidenceAddresses)
    {
        var request = PlanningCompactConstruction.Request(state, PlanningCompactConstruction.ImplementationGuidance(state),
            PlanningCompactConstruction.ImplementationContext(state), PlanningCompactConstruction.ImplementationSchema(state),
            PlanningCompactConstruction.ImplementationPurpose);
        return PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.ImplementationPurpose, request.Prompt,
            request.StructuredOutputSchema!.AsObject(), state.Construction!.Limits.DraftOutputTokens, null, out evidenceAddresses);
    }

    private static JsonObject HostContext(LLMRequest request, PlanningEvidenceAddresses? evidenceAddresses) => Context(
        PlanningModelCalls.CanonicalEvidenceRequest(new() { Id = request.ClientRequestId!, Purpose = PlanningCompactConstruction.ImplementationPurpose,
            Request = request, EvidenceAddresses = evidenceAddresses }));

    private static JsonObject Wire(TestRuntime runtime, LLMRequest request, JsonObject response)
    {
        var wire = response.DeepClone().AsObject();
        if (request.StructuredOutputSchema?["properties"]?["baseHash"]?["enum"] is JsonArray { Count: 1 } baseline)
            wire["baseHash"] = baseline[0]!.DeepClone();
        if (wire["evidenceRequests"] is JsonArray addresses)
            for (var index = 0; index < addresses.Count; index++)
                addresses[index] = runtime.EvidenceId(request, addresses[index]!.ToString());
        return PlanningCorpus.Transport(wire, request.StructuredOutputSchema!.AsObject(), request.StructuredOutputSchema.AsObject())!.AsObject();
    }

    private static JsonObject Evidence(PlanningSession state, string address) => new()
    {
        ["baseHash"] = PlanningConstruction.Hash(state.Plan), ["step"] = null,
        ["evidenceRequests"] = new JsonArray(address), ["clarifications"] = null
    };

    private static JsonObject BusinessSelection(PlanningSession state, params string[] ids) => new()
    { ["action"] = new JsonObject { ["kind"] = "block", ["block"] = new JsonObject
        {
            ["objective"] = "Preserve the original values and every applicable constraint.",
            ["requirementIds"] = new JsonArray(ids.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
            ["informationNeeds"] = new JsonArray(), ["expectedResults"] = new JsonArray("The complete requested result."),
            ["dependencies"] = new JsonArray(), ["successCriteria"] = new JsonArray("Each selected original obligation is satisfied without changing its meaning.")
        } } };

    private static JsonObject Selection(PlanningSession state) => new()
    {
        ["baseHash"] = PlanningConstruction.Hash(state.Plan), ["evidenceRequests"] = null, ["clarifications"] = null,
        ["step"] = new JsonObject
        {
            ["scope"] = "/root", ["kind"] = "value",
            ["inputs"] = new JsonArray(), ["groupId"] = null, ["operationIds"] = new JsonArray(), ["closeScopes"] = null, ["prerequisites"] = null, ["dependencyTaskIds"] = new JsonArray(),
            ["closeRequirementIds"] = new JsonArray(), ["outputNames"] = new JsonArray()
        }
    };
    private static string[] Ids(JsonNode nodes) => nodes.AsArray().Select(node => node!["id"]!.ToString()).ToArray();
    private static JsonObject Context(LLMRequest request) => JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!.AsObject();
    private static string Originals(PlanningSession state) =>
        JsonSerializer.Serialize(state.Requirements, PlanningJsonContext.Default.PlanningRequirements) + "\n" +
        JsonSerializer.Serialize(state.Construction!.Compact!.Sources, PlanningJsonContext.Default.ListPlanningConstructionSource);
    private static string Snapshot(PlanningSession state) =>
        JsonSerializer.Serialize(state.Construction, PlanningJsonContext.Default.PlanningConstructionState) + "\n" + Originals(state);
    private static Task<PlanningSession> Advance(PlanningSession state, TestRuntime runtime) =>
        new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
}
