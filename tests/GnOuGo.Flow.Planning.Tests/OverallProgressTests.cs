using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class OverallProgressTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task RecoveredPartialReturnRespectsLaterProducerOwnership(bool reserved, bool arithmetic)
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        state.Request.Options["automatic_correction"] = false;
        state.Requirements!.Outputs = [new() { Name = "total", Required = true, Type = new() { Kind = "number" } }];
        if (reserved)
            state.Requirements.Outcomes[1] = state.Requirements.Outcomes[1] with
                { Commitments = [new("future") { Result = new("amount", "total") }] };
        var step = state.Construction!.Compact!.CurrentStep!;
        step.OutputNames = ["total"];
        step.CloseRequirementIds.Clear();
        var extension = state.Construction.Candidate!.Extension;
        if (!arithmetic)
            extension.Tasks[0].Outputs = [new("result", new() { Kind = "input", Source = "x" })];
        extension.CompleteBlock = false;
        extension.Outputs = [new("total", new() { Kind = "output", Source = "compute", Port = "result" })];
        state.Construction.Candidate = null;
        var candidate = state.Construction.Candidate = PlanningConstruction.Apply(state, extension);
        Assert.Empty(TaskPlanCompiler.ValidateConstruction(candidate.Plan, state.Catalog!, state.Request,
            candidate.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics);
        Assert.Empty(candidate.Diagnostics);
        var resumed = await BusinessReviewProtocolTests.Advance(BusinessReviewProtocolTests.Clone(state), runtime);
        Assert.Empty(runtime.Calls);
        Assert.Equal(reserved, PlanningStatus.IsTerminal(resumed.Status));
        if (reserved)
        {
            Assert.Equal(PlanningCommitments.DisconnectedResult, Assert.Single(resumed.Diagnostics).Code);
            Assert.Empty(resumed.Construction!.Checkpoints);
            Assert.Empty(resumed.Plan!.Root.Outputs);
        }
        else
        {
            Assert.Empty(resumed.Diagnostics);
            Assert.Single(resumed.Construction!.Checkpoints);
            Assert.Equal("compute", Assert.Single(resumed.Plan!.Root.Outputs).Value.Source);
        }
    }

    [Fact]
    public void DerivedNumberWithACommittedOperandStillRequiresReview()
    {
        var plan = new TaskPlan();
        plan.Root.Tasks.Add(new() { Id = "producer", Kind = "operation", Operation = "measure" });
        var bindings = new CommitmentBindings(plan);
        var amount = new TaskValue { Kind = "output", Source = "producer", Port = "amount" };
        var twice = new TaskValue { Kind = "arithmetic", Text = "multiply",
            Items = [new() { Kind = "number", Number = 2 }, amount] };
        Assert.Equal(CommitmentBindings.Evidence.Established, bindings.Result(amount, "measure", "amount"));
        Assert.Equal(CommitmentBindings.Evidence.Unknown, bindings.Result(twice, "measure", "amount"));
        Assert.Equal(CommitmentBindings.Evidence.Disconnected, bindings.Result(twice, "other", "amount"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EarlierResponsibilityCannotPublishADisconnectedLaterResult(bool finishBlock)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var compact = state.Construction!.Compact!;
        var step = compact.CurrentStep!;
        state.Requirements!.Outputs = [new() { Name = "total", Required = true, Type = new() { Kind = "number" } }];
        state.Requirements.Outcomes[1] = state.Requirements.Outcomes[1] with
            { Commitments = [new("compute") { Result = new("amount", "total") }] };
        step.OutputNames = ["total"];
        step.CloseRequirementIds.Clear();
        var plan = new TaskPlan();
        var candidate = new PlanningConstructionCandidate { Plan = plan, Extension = new()
            { Scope = "/root", RequirementIds = step.RequirementIds, CompleteBlock = finishBlock } };
        TaskOutput disconnected = new("total", new() { Kind = "number", Number = 0 });
        candidate.Extension.Outputs = plan.Root.Outputs = [disconnected];
        var violation = Assert.Single(PlanningCompactConstruction.BlockDeliveryFindings(state, candidate));
        Assert.Equal(PlanningCommitments.DisconnectedResult, violation.Code);
        Assert.Equal("compute", violation.Rule);
        Assert.Contains("later", violation.Message);

        plan.Root.Tasks.Add(new() { Id = "producer", Kind = "operation", Operation = "compute" });
        candidate.Extension.Outputs = plan.Root.Outputs = [new("total", new() { Kind = "output", Source = "producer", Port = "amount" })];
        Assert.Empty(PlanningCompactConstruction.BlockDeliveryFindings(state, candidate));
        Assert.DoesNotContain("later", step.CloseRequirementIds);
    }

    [Fact]
    public async Task MissingContractRetainsItsObligationWithoutGrantingAnOperationOrATypedSubstitute()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        state.Construction!.Candidate = null;
        state.Construction.Compact!.CurrentStep = null;
        state.Requirements!.Outputs = [new() { Name = "total", Required = true, Type = new() { Kind = "number" } }];
        state.Requirements.Outcomes[0] = state.Requirements.Outcomes[0] with
            { Commitments = [new("missing") { Result = new("amount", "total") }] };
        var page = PlanningCompactConstruction.ImplementationContext(state);
        var gap = Assert.Single(page["nextDecision"]!["unmetCommitments"]!.AsArray())!;
        Assert.Equal("contract", gap["gap"]!.ToString());
        Assert.Equal("total", gap["output"]!.ToString());
        Assert.Equal("work", gap["requirementId"]!.ToString());
        Assert.Null(gap["producer"]);
        Assert.DoesNotContain(PlanningCompactConstruction.ImplementationDecision(state, page).Operations, row => row.Id == "missing");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RecoveredExplicitSelectionUsesOnlyItsExactContractOrGroup(bool group)
    {
        var (state, _) = await BusinessSelectionCoverageContextTests.PreparedGroup();
        var compact = state.Construction!.Compact!;
        compact.CurrentStep = new() { Id = "selected", Scope = "/root", Kind = group ? "call" : "operation",
            GroupId = group ? "prepared" : null, OperationIds = group ? [] : ["remote_calculation"],
            RequirementIds = ["later"], BlockId = compact.CurrentBlockId, BaseHash = PlanningConstruction.Hash(state.Plan),
            Objective = "Use the selected producer." };
        var runtime = new TestRuntime();
        var selected = await BusinessReviewProtocolTests.Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(runtime.Calls);
        Assert.Empty(selected.Diagnostics);
        Assert.True(selected.Construction!.Compact!.CurrentStep!.DiscoveryComplete);
        Assert.Equal(state.ModelCalls, selected.ModelCalls);
        Assert.Equal(PlanningConstruction.Hash(state.Plan), PlanningConstruction.Hash(selected.Plan));
        Assert.Empty(selected.Construction.Compact.CurrentStep.Inputs);
        Assert.Null(selected.Construction.Candidate);
        if (group) return;
        var changed = PlannerFixture.Clone(state);
        changed.Catalog!.Policy.DeniedCapabilityIds.Add("remote_calculation");
        var denied = await BusinessReviewProtocolTests.Advance(changed, runtime);
        Assert.False(denied.Construction!.Compact!.CurrentStep!.DiscoveryComplete);
        Assert.NotEmpty(denied.Diagnostics);
        changed = PlannerFixture.Clone(state);
        changed.Discovery.Resolved.Single(c => c.Id == "remote_calculation").Version = "updated";
        var stale = await BusinessReviewProtocolTests.Advance(changed, runtime);
        Assert.False(stale.Construction!.Compact!.CurrentStep!.DiscoveryComplete);
        Assert.NotEmpty(stale.Diagnostics);
        Assert.Empty(runtime.Calls);
    }

    [Fact]
    public async Task UnverifiedPathNeedsBranchEvidenceWithoutInventingACommonProducer()
    {
        var (state, _) = await BusinessSelectionCoverageContextTests.PreparedGroup();
        state.Requirements!.Outputs = [new() { Name = "total", Required = true, Type = new() { Kind = "number" } }];
        state.Requirements.Outcomes[1] = state.Requirements.Outcomes[1] with
            { Commitments = [new("remote_calculation") { Result = new("result", "total") }] };
        BusinessSelectionCoverageContextTests.AddCall(state, conditional: true);
        var page = PlanningCompactConstruction.ImplementationContext(state);
        var need = Assert.Single(page["nextDecision"]!["unmetCommitments"]!.AsArray())!;
        Assert.Equal("producer_connection", need["gap"]!.ToString());
        Assert.Equal("conditional", need["path"]!.ToString());
        Assert.Null(need["producer"]);
        Assert.Empty(state.Plan!.Root.Outputs);
    }

    [Fact]
    public async Task MissingPublicResultFollowsTheAcceptedCallAcrossPagesInsteadOfReinvokingItsGroup()
    {
        var (state, _) = await BusinessSelectionCoverageContextTests.PreparedGroup();
        state.Requirements!.Outputs = [new() { Name = "total", Required = true, Type = new() { Kind = "number" } }];
        state.Requirements.Outcomes[1] = state.Requirements.Outcomes[1] with
            { Commitments = [new("remote_calculation") { Result = new("result", "total") }] };
        for (var i = 0; i < 12; i++)
            state.Plan!.Root.Tasks.Add(new() { Id = "other_" + i, Kind = "value", Objective = "An unrelated contribution.",
                Outputs = [new("n", new() { Kind = "number", Number = i })] });
        BusinessSelectionCoverageContextTests.AddCall(state, conditional: false);
        state.Construction!.Checkpoints.Add(new() { Sequence = 3, TaskIds = ["invoke"], RequirementIds = ["later"],
            PlanHash = PlanningConstruction.Hash(state.Plan), Step = new() { Scope = "/root", Kind = "call", GroupId = "prepared" } });
        var context = PlanningCompactConstruction.ImplementationContext(PlannerFixture.Clone(state));
        var need = Assert.Single(context["nextDecision"]!["unmetCommitments"]!.AsArray())!;
        Assert.Equal("producer_connection", need["gap"]!.ToString());
        Assert.Equal("invoke", need["producer"]?.ToString());
        Assert.Equal("result", need["producerPort"]?.ToString());
        Assert.Null(need["group"]);
        Assert.Contains(context["evidence"]!.AsObject(), pair => pair.Key.StartsWith("page:interfaces:", StringComparison.Ordinal) &&
            pair.Value!.AsArray().Any(row => row!["task"]?.ToString() == "invoke"));
        Assert.Empty(state.Plan!.Root.Outputs);
        state.Construction.Checkpoints[^1].InvalidatedTaskIds.Add("invoke");
        var invalid = PlanningCompactConstruction.ImplementationContext(state);
        Assert.Null(invalid["nextDecision"]!["unmetCommitments"]![0]!["producer"]);
    }

    [Fact]
    public async Task PreparedOperationOnlyNeedsAnInvocationWhenClosingItsOwnObligation()
    {
        var (state, _) = await BusinessSelectionCoverageContextTests.PreparedGroup();
        var compact = state.Construction!.Compact!;
        if (compact.CurrentBlockId is null)
            PlanningCompactConstruction.SelectBlock(state, new JsonObject { ["objective"] = "Supply the later original result",
                ["requirementIds"] = new JsonArray("later"), ["informationNeeds"] = new JsonArray(), ["dependencies"] = new JsonArray(),
                ["expectedResults"] = new JsonArray("The later result"), ["successCriteria"] = new JsonArray("The later result is supplied") });
        compact.CurrentStep = new() { Id = "claim", Kind = "close", Scope = "/root", BlockId = compact.CurrentBlockId,
            RequirementIds = ["later"], BaseHash = PlanningConstruction.Hash(state.Plan), DiscoveryComplete = true };
        var candidate = new PlanningConstructionCandidate { Plan = state.Plan!,
            Extension = new() { Scope = "/root", RequirementIds = ["later"], CompleteBlock = true } };
        Assert.Empty(PlanningCompactConstruction.BlockDeliveryFindings(state, candidate));
        compact.CurrentStep.CloseRequirementIds.Add("later");
        var missing = Assert.Single(PlanningCompactConstruction.BlockDeliveryFindings(state, candidate));
        Assert.Equal(PlanningCommitments.MissingOperation, missing.Code);
        Assert.Equal("remote_calculation", missing.Rule);
        BusinessSelectionCoverageContextTests.AddCall(state, conditional: false);
        compact.CurrentStep.BaseHash = PlanningConstruction.Hash(state.Plan);
        Assert.Empty(PlanningCompactConstruction.BlockDeliveryFindings(state, candidate));
    }

    [Fact]
    public async Task MissingReturnFindsTheExactReusableProducerAcrossPagesWithoutSelectingIt()
    {
        var (state, _) = await BusinessSelectionCoverageContextTests.PreparedGroup();
        state.Requirements!.Outputs = [new() { Name = "result", Required = true, Type = new() { Kind = "number" } }];
        state.Requirements.Outcomes[1] = state.Requirements.Outcomes[1] with
            { Commitments = [new("remote_calculation") { Result = new("result", "result") }] };
        for (var i = 0; i < 6; i++)
            state.Plan!.Groups.Insert(0, new() { Id = "unrelated_" + i, Body = new() });
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var page = PlanningCompactConstruction.ImplementationContext(state);
        var need = Assert.Single(page["nextDecision"]!["unmetCommitments"]!.AsArray())!;
        Assert.Equal("later", need["requirementId"]!.ToString());
        Assert.Equal("result", need["output"]!.ToString());
        Assert.Equal("remote_calculation", need["operation"]!.ToString());
        Assert.Equal("prepared", need["group"]!.ToString());
        Assert.Contains("prepared", PlanningCompactConstruction.ImplementationDecision(state, page).Groups);
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        var blocked = PlannerFixture.Clone(state);
        blocked.Catalog!.Policy.DeniedCapabilityIds.Add("remote_calculation");
        var denied = Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ImplementationContext(blocked));
        Assert.Contains(denied.Diagnostics, diagnostic => diagnostic.Code == "CONSTRUCTION_CONTRACT_UNAVAILABLE");
        BusinessSelectionCoverageContextTests.AddCall(state, conditional: false);
        state.Plan!.Root.Outputs = [new("result", new() { Kind = "output", Source = "invoke", Port = "result" })];
        Assert.Null(PlanningCompactConstruction.ImplementationContext(state)["nextDecision"]!["unmetCommitments"]);
    }

    [Fact]
    public async Task ImportedSelectionShowsTheMissingReturnAndRetrievesTheOtherExactClauses()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var construction = state.Construction!;
        var compact = construction.Compact!;
        compact.CurrentStep = null;
        compact.CurrentBlockId = null;
        var imported = new PlanningConstructionCheckpoint { Sequence = 1, PlanHash = PlanningConstruction.Hash(state.Plan),
            Fragment = new() { ["transition"] = "accepted_plan_baseline" } };
        construction.Checkpoints = [imported];
        var output = new TaskInput { Name = "download", Type = new() { Kind = "string" } };
        state.Requirements!.Outputs = [output];
        for (var index = 0; index < 10; index++)
        {
            var id = "obligation_" + index;
            var text = "Exact obligation " + index;
            var source = new PlanningConstructionSource { Id = "revision:test:clause:" + index, Text = text,
                Kind = "requirement", Indexed = true, Version = PlanningGraphCompiler.Fingerprint(text), Outputs = index == 9 ? [output] : null };
            compact.Sources.Add(source);
            compact.RequirementSources[id] = [source.Id];
            state.Requirements.Outcomes.Add(new(id, text));
            construction.Requirements.Add(new() { Id = id });
        }
        Assert.True(HybridWorkflowPlanner.NeedsBusinessReview(state, construction.Candidate!));
        var request = PlanningCompactConstruction.SelectionRequest(state);
        var rows = PlanningRepairPatch.RequestContext(request)["requirements"]!.AsArray();
        Assert.Equal("Exact obligation 9", rows.Single(row => row!["id"]!.ToString() == "obligation_9")!["original"]!.ToString());
        var background = rows.Single(row => row!["id"]!.ToString() == "obligation_4")!;
        Assert.Null(background["original"]);
        var address = Assert.Single(background["evidence"]!.AsArray())!.ToString();
        Assert.Contains('"' + address + '"', request.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, address, out var original));
        Assert.Equal("Exact obligation 4", original!["text"]!.ToString());
        compact.Sources.Single(source => source.Id == address[7..]).Version = "stale";
        Assert.Equal("Exact obligation 4", PlanningCompactConstruction.SelectionContext(state)["requirements"]!.AsArray()
            .Single(row => row!["id"]!.ToString() == "obligation_4")!["original"]!.ToString());
    }

    [Fact]
    public async Task BlockedCompletionShowsCompilerLocationsDuringImplementationAndFullDiagnosticsInInspection()
    {
        var (state, runtime) = await BusinessSelectionCoverageContextTests.PreparedGroup();
        BusinessSelectionCoverageContextTests.AddCall(state, conditional: false);
        state.Requirements!.Outputs = [new() { Name = "result", Required = true, Type = new() { Kind = "number" } }];
        state.Requirements.Outcomes[1] = state.Requirements.Outcomes[1] with
            { Commitments = [new("remote_calculation") { Result = new("result", "result") }] };
        state.Plan!.Root.Outputs = [new("result", new() { Kind = "output", Source = "invoke", Port = "result" })];
        state.Plan!.Groups.Single().Body.Outputs.Clear();
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var calls = runtime.Calls.Count;
        var inspected = PlanningCompactConstruction.InspectOverallProgress(state)!;
        Assert.Equal("blocked", inspected["technicalValidation"]!.ToString());
        Assert.NotEmpty(inspected["technicalFindings"]!.AsArray());
        Assert.All(inspected["technicalFindings"]!.AsArray(), finding =>
        {
            Assert.True(finding!["required"]!.GetValue<bool>());
            Assert.False(string.IsNullOrWhiteSpace(finding["code"]!.ToString()));
            Assert.False(string.IsNullOrWhiteSpace(finding["location"]!.ToString()));
            Assert.False(string.IsNullOrWhiteSpace(finding["message"]!.ToString()));
        });
        Assert.False(PlanningCompactConstruction.SelectionContext(state).ContainsKey("technicalFindings"));
        var implementation = PlanningCompactConstruction.ImplementationContext(state);
        Assert.All(implementation["completionBlockers"]!.AsArray(), item =>
            Assert.Contains(inspected["technicalFindings"]!.AsArray(), finding => finding!["code"]!.ToString() == item!["code"]!.ToString() &&
                finding["location"]!.ToString() == item["location"]!.ToString()));
        Assert.False(PlanningCompactConstruction.SelectionContext(state).ContainsKey("completionBlockers"));
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        Assert.Equal(calls, runtime.Calls.Count); Assert.Null(state.ApprovedHash);
    }

    [Fact]
    public async Task CompleteOrderedVisibleClausesSupplyTheOriginalPageDuringBusinessSelection()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var compact = state.Construction!.Compact!;
        var page = compact.Sources[0];
        const string global = " Keep every occurrence in its original order.";
        const string globalId = "request:0:clause:2";
        state.Request.Prompt += global;
        page.Text += global;
        page.Version = PlanningGraphCompiler.Fingerprint(page.Text);
        compact.Sources.Add(new() { Id = globalId, Kind = "global", Indexed = true, Text = global,
            Version = PlanningGraphCompiler.Fingerprint(global) });
        compact.GlobalSourceIds.Add(globalId);
        var request = PlanningCompactConstruction.SelectionRequest(state);
        const string address = "\"source:request:0\"";
        Assert.DoesNotContain(address, request.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        var context = JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!;
        var order = context["originalPageClauseOrder"]![page.Id]!.AsArray().Select(id => id!.ToString()).ToArray();
        Assert.Equal(["work", "later", globalId], order);
        var texts = context["requirements"]!.AsArray().Concat(context["globalConstraints"]!.AsArray())
            .ToDictionary(row => row!["id"]!.ToString(), row => (row!["original"] ?? row["text"])!.ToString());
        Assert.Equal(page.Text, string.Concat(order.Select(id => texts[id])));
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, "source:" + page.Id, out var retained));
        Assert.Equal(page.Text, retained!["text"]!.ToString());
        page.Text += " A further unindexed clause.";
        page.Version = PlanningGraphCompiler.Fingerprint(page.Text);
        Assert.Contains(address, PlanningCompactConstruction.SelectionRequest(state).StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task BusinessSelectionKeepsLoadedOriginalEvidenceWithoutOfferingTheSameReadAgain()
    {
        var (state, runtime) = await BusinessSelectionCoverageContextTests.PreparedGroup();
        var source = state.Construction!.Compact!.Sources[0];
        var address = "source:" + source.Id;
        var remaining = "source:" + state.Construction.Compact.Sources[1].Id;
        Assert.Contains('"' + address + '"', PlanningCompactConstruction.SelectionRequest(state).StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        var baseline = PlanningConstruction.Hash(state.Plan); var calls = runtime.Calls.Count;
        PlanningConstruction.LoadEvidence(state, [address], followup: PlanningCompactConstruction.SelectionRequest,
            purpose: PlanningCompactConstruction.SelectPurpose);
        var restored = PlannerFixture.Clone(state);
        var request = PlanningCompactConstruction.SelectionRequest(restored);
        Assert.DoesNotContain('"' + address + '"', request.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains('"' + remaining + '"', request.StructuredOutputSchema.ToJsonString(), StringComparison.Ordinal);
        var context = JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!;
        Assert.Equal(source.Text, context["evidence"]![address]!["text"]!.ToString());
        Assert.Equal(baseline, PlanningConstruction.Hash(restored.Plan)); Assert.Equal(calls, runtime.Calls.Count);
    }

    [Fact]
    public async Task BothSelectionsSharePureGlobalFactsWithoutCopyingOriginalText()
    {
        var (state, runtime) = await BusinessSelectionCoverageContextTests.PreparedGroup();
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var calls = runtime.Calls.Count;
        var business = PlanningCompactConstruction.SelectionContext(state);
        var implementation = PlanningCompactConstruction.ImplementationContext(state);

        Assert.NotNull(business["overallProgress"]);
        Assert.True(JsonNode.DeepEquals(business["overallProgress"], implementation["overallProgress"]));
        var view = business["overallProgress"]!;
        Assert.Equal(state.Requirements!.Outcomes.Select(requirement => requirement.Id),
            view["expectedResults"]!.AsArray().Select(row => row!["requirementId"]!.ToString()));
        Assert.Equal(business["availableResults"]!.AsArray().Select(result => result!["id"]!.ToString()),
            view["acceptedResults"]!.AsArray().Select(id => id!.ToString()));
        Assert.Equal("required", view["globalReview"]!.ToString());
        Assert.False(view["executionObserved"]!.GetValue<bool>());
        foreach (var requirement in state.Requirements.Outcomes)
            Assert.DoesNotContain(requirement.Description, view.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        Assert.Equal(calls, runtime.Calls.Count);
        Assert.Equal(view.ToJsonString(), PlanningCompactConstruction.SelectionContext(PlannerFixture.Clone(state))["overallProgress"]!.ToJsonString());
    }

    [Fact]
    public async Task BusinessSelectionIdentifiesTheAcceptedContributionDirectlyBoundToAPublicResult()
    {
        var (state, _) = await BusinessSelectionCoverageContextTests.PreparedGroup();
        state.Requirements!.Outputs = [new() { Name = "result", Required = true, Type = new() { Kind = "number" } }];
        state.Plan!.Root.Outputs = [new("result", new() { Kind = "output", Source = "compute", Port = "result" })];
        var context = PlanningCompactConstruction.SelectionContext(state);
        var block = context["availableResults"]![0]!;
        var declaration = Result(context["overallProgress"]!);
        Assert.Equal(block["id"]!.ToString(), declaration["directSourceContribution"]?.ToString());
        Assert.False(context["overallProgress"]!["executionObserved"]!.GetValue<bool>());
        var selection = PlanningCompactConstruction.SelectionRequest(state);
        var issued = PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.SelectPurpose,
            selection.Prompt, selection.StructuredOutputSchema!.AsObject());
        var wire = JsonNode.Parse(issued.Prompt[(issued.Prompt.LastIndexOf('\n') + 1)..])!;
        Assert.Equal(wire["availableResults"]![0]!["id"]!.ToString(),
            Result(wire["overallProgress"]!)["directSourceContribution"]!.ToString());

        state.Plan.Root.Outputs = [new("result", new() { Kind = "number", Number = 2 })];
        Assert.Null(Result(View(state))["directSourceContribution"]);
        state.Plan.Root.Outputs = [new("result", new() { Kind = "output", Source = "calculate", Port = "result" })];
        Assert.Null(Result(View(state))["directSourceContribution"]); // group-local producer
        state.Plan.Root.Outputs = [new("result", new() { Kind = "output", Source = "compute", Port = "result" })];
        state.Construction!.Checkpoints[0].InvalidatedTaskIds.Add("compute");
        Assert.Null(Result(View(state))["directSourceContribution"]);
    }

    [Fact]
    public async Task RequiredDeliverableConnectionTracksActualLineageAndMissingBindings()
    {
        var (state, _) = await BusinessSelectionCoverageContextTests.PreparedGroup();
        state.Requirements!.Outputs = [new() { Name = "result", Required = true, Type = new() { Kind = "number" } },
            new() { Name = "optional", Required = false, Type = new() { Kind = "string" } }];
        state.Requirements.Outcomes[1] = state.Requirements.Outcomes[1] with
            { Commitments = [new("remote_calculation") { Result = new("result", "result") }] };
        var missing = View(state);
        Assert.Equal(new[] { "result" }, missing["missingDeliverableBindings"]!.AsArray().Select(row => row!["name"]!.ToString()));
        Assert.Equal("not_bound", Result(missing)["bindingStatus"]!.ToString());
        Assert.Equal("disconnected", Result(missing)["producerConnection"]!.ToString());
        Assert.False(missing["completionAvailable"]!.GetValue<bool>());

        BusinessSelectionCoverageContextTests.AddCall(state, conditional: false);
        state.Plan!.Root.Outputs = [new("result", new() { Kind = "number", Number = 9 })];
        var wrong = View(state);
        Assert.Empty(wrong["missingDeliverableBindings"]!.AsArray());
        Assert.Equal("disconnected", Result(wrong)["producerConnection"]!.ToString());
        Assert.False(wrong["completionAvailable"]!.GetValue<bool>());
        state.Plan.Root.Outputs = [new("result", new() { Kind = "output", Source = "invoke", Port = "result" })];
        var connected = View(state);
        Assert.Equal("established", Result(connected)["producerConnection"]!.ToString());
        Assert.True(connected["completionAvailable"]!.GetValue<bool>());
        Assert.False(connected["executionObserved"]!.GetValue<bool>());
    }

    [Fact]
    public async Task ConditionalConnectionsRemainUnverifiedAndOptionalGroupsCreateNoDeliverable()
    {
        var (state, _) = await BusinessSelectionCoverageContextTests.PreparedGroup();
        BusinessSelectionCoverageContextTests.AddCall(state, conditional: true);
        var view = View(state);
        Assert.Empty(view["missingDeliverableBindings"]!.AsArray());
        Assert.True(view["completionAvailable"]!.GetValue<bool>());
        Assert.False(view["executionObserved"]!.GetValue<bool>());
        Assert.Contains(PlanningCompactConstruction.ImplementationContext(state)["availableResults"]!.AsArray(),
            result => result!["connectionStatus"]!.ToString() == "structurally_reachable");
        state.Requirements!.Outcomes[1] = state.Requirements.Outcomes[1] with { Commitments = [] };
        state.Plan!.Root.Tasks.RemoveAll(task => task.Id == "guard");
        Assert.True(View(state)["completionAvailable"]!.GetValue<bool>());
        Assert.Empty(View(state)["declaredResults"]!.AsArray());
    }

    [Fact]
    public async Task MissingGroupExportCannotAppearConnectedUntilItsActualBoundaryIsRestored()
    {
        var (state, _) = await BusinessSelectionCoverageContextTests.PreparedGroup();
        BusinessSelectionCoverageContextTests.AddCall(state, conditional: false);
        state.Requirements!.Outputs = [new() { Name = "result", Required = true, Type = new() { Kind = "number" } }];
        state.Requirements.Outcomes[1] = state.Requirements.Outcomes[1] with
            { Commitments = [new("remote_calculation") { Result = new("result", "result") }] };
        state.Plan!.Root.Outputs = [new("result", new() { Kind = "output", Source = "invoke", Port = "result" })];
        var boundary = state.Plan.Groups.Single().Body.Outputs;
        var export = Assert.Single(boundary);
        boundary.Clear();
        Assert.Equal("unverified", Result(View(state))["producerConnection"]!.ToString());
        Assert.Equal("blocked", View(state)["technicalValidation"]!.ToString());
        Assert.False(View(state)["completionAvailable"]!.GetValue<bool>());
        boundary.Add(export);
        Assert.Equal("established", Result(View(state))["producerConnection"]!.ToString());
        Assert.True(View(state)["completionAvailable"]!.GetValue<bool>());
        Assert.Null(state.ApprovedHash);
    }

    [Fact]
    public async Task GlobalConstraintsAndCompositionFindingsRemainVisibleAtBothSelections()
    {
        var (state, _) = await BusinessSelectionCoverageContextTests.PreparedGroup();
        const string constraint = "Preserve order, keep supplied data private, and always release temporary resources.";
        var compact = state.Construction!.Compact!;
        compact.Sources.Add(new() { Id = "constraints", Kind = "global", Indexed = true, Text = constraint,
            Version = PlanningGraphCompiler.Fingerprint(constraint) });
        compact.GlobalSourceIds.Add("constraints");
        foreach (var context in new[] { PlanningCompactConstruction.SelectionContext(state), PlanningCompactConstruction.ImplementationContext(state) })
        {
            Assert.Equal("source:constraints", Assert.Single(context["overallProgress"]!["globalConstraints"]!.AsArray())!.ToString());
            Assert.Equal(constraint, Assert.Single(context["globalConstraints"]!.AsArray())!["text"]!.ToString());
            Assert.Equal("/currentPlanFindings", context["overallProgress"]!["compositionFindingsAt"]!.ToString());
            Assert.Contains("prepared", context["currentPlanFindings"]![0]!["nextNeed"]!.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("remote_calculation", context["overallProgress"]!.ToJsonString(), StringComparison.Ordinal);
            Assert.False(context["overallProgress"]!["globalReviewCurrent"]!.GetValue<bool>());
        }
        BusinessSelectionCoverageContextTests.AddCall(state, conditional: false);
        Assert.Null(View(state)["compositionFindingsAt"]);
    }

    [Fact]
    public async Task BothSelectionsOfferTheirProgressOutputAndPageLinksThroughExistingEvidence()
    {
        var (state, _) = await BusinessSelectionCoverageContextTests.PreparedGroup();
        state.Requirements!.Outputs = Enumerable.Range(0, 10).Select(index => new TaskInput
            { Name = "deliverable_" + index, Required = index >= 8, Type = new() { Kind = "number" } }).ToList();
        foreach (var (purpose, request) in new[] { (PlanningCompactConstruction.SelectPurpose, PlanningCompactConstruction.SelectionRequest(state)),
                     (PlanningCompactConstruction.ImplementationPurpose, PlanningCompactConstruction.ImplementationRequest(state)) })
        {
            var context = JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!;
            var progress = context["overallProgress"]!;
            Assert.Equal(10, progress["declaredResultCount"]!.GetValue<int>());
            if (purpose == PlanningCompactConstruction.ImplementationPurpose)
            {
                var decision = PlanningCompactConstruction.ImplementationDecision(state, context.AsObject());
                Assert.Contains("deliverable_8", decision.Outputs);
                Assert.Contains("deliverable_9", decision.Outputs);
            }
            Assert.Equal("page:outputs:8", progress["nextDeclaredResults"]!.ToString());
            foreach (var link in new[] { "page:outputs:8", "output:deliverable_8", "output:deliverable_9" })
                Assert.Contains('"' + link + '"', request.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
            var issued = PlanningModelCalls.PrepareRequest(state, purpose, request.Prompt,
                request.StructuredOutputSchema!.AsObject(), state.Construction!.Limits.DraftOutputTokens);
            var issuedProgress = JsonNode.Parse(issued.Prompt[(issued.Prompt.LastIndexOf('\n') + 1)..])!["overallProgress"]!;
            foreach (var link in new[] { issuedProgress["nextDeclaredResults"],
                         issuedProgress["missingDeliverableBindings"]![0]!["evidence"], issuedProgress["missingDeliverableBindings"]![0]!["directory"] })
                Assert.Contains(link!.ToJsonString(), issued.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("page:outputs:8")]
    [InlineData("output:deliverable_8")]
    [InlineData("requirement")]
    public async Task BusinessProgressEvidenceUsesExistingCursorsAndPreservesAcceptedWork(string requested)
    {
        var (state, runtime) = await BusinessSelectionCoverageContextTests.PreparedGroup();
        state.Requirements!.Outputs = Enumerable.Range(0, 18).Select(index => new TaskInput
            { Name = "deliverable_" + index, Required = index >= 8,
                Type = new() { Kind = "string", Enum = ["original_" + index] } }).ToList();
        var requirement = state.Requirements.Outcomes[0];
        var address = requested == "requirement" ? "requirement:" + requirement.Id : requested;
        var planHash = PlanningConstruction.Hash(state.Plan);
        var blocks = state.Construction!.Compact!.Blocks!.Select(block =>
            JsonSerializer.Serialize(block, PlanningJsonContext.Default.PlanningConstructionBlock)).ToArray();
        var calls = runtime.Calls.Count;
        PlanningConstruction.LoadEvidence(state, [address], followup: PlanningCompactConstruction.SelectionRequest,
            purpose: PlanningCompactConstruction.SelectPurpose);
        var request = PlanningCompactConstruction.SelectionRequest(state);
        var context = JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!;
        if (requested.StartsWith("page:", StringComparison.Ordinal))
        {
            Assert.Equal(18, context["overallProgress"]!["declaredResultCount"]!.GetValue<int>());
            Assert.Equal("deliverable_8", context["overallProgress"]!["declaredResults"]![0]!["name"]!.ToString());
            Assert.Equal("page:outputs:16", context["overallProgress"]!["nextDeclaredResults"]!.ToString());
            Assert.Contains("page:outputs:16", request.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        }
        else if (requested.StartsWith("output:", StringComparison.Ordinal))
            Assert.Equal("original_8", Assert.Single(context["evidence"]![address]!["type"]!["enum"]!.AsArray())!.ToString());
        else
            Assert.Contains(context["requirements"]!.AsArray(), row => row!["id"]!.ToString() == requirement.Id);
        Assert.DoesNotContain("scope:/root", context.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(planHash, PlanningConstruction.Hash(state.Plan));
        Assert.Equal(blocks, Assert.IsType<List<PlanningConstructionBlock>>(state.Construction.Compact.Blocks).Select(block =>
            JsonSerializer.Serialize(block, PlanningJsonContext.Default.PlanningConstructionBlock)).ToArray());
        Assert.Equal(calls, runtime.Calls.Count);
        Assert.Empty(state.Diagnostics);
    }

    [Fact]
    public async Task IssuedSelectionRecoversItsExactProgressAndEvidenceWithoutAnotherLogicalCall()
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        state.Construction!.Candidate = null;
        var compact = state.Construction.Compact!;
        compact.CurrentStep = null; compact.CurrentBlockId = null; compact.Blocks!.Clear();
        runtime.Respond = (_, _) => throw new OperationCanceledException();
        _ = await BusinessReviewProtocolTests.Advance(state, runtime);
        var saved = PlannerFixture.Clone(runtime.Checkpoints.First(checkpoint => checkpoint.PendingCall?.Purpose == PlanningCompactConstruction.SelectPurpose));
        var issued = JsonSerializer.Serialize(saved.PendingCall!.Request, PlanningJsonContext.Default.LLMRequest);
        var calls = saved.ModelCalls;
        var recovery = new TestRuntime { Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningCompactConstruction.SelectPurpose, purpose);
            Assert.Equal(issued, JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
            Assert.Contains("overallProgress", request.Prompt, StringComparison.Ordinal);
            return new() { Json = new JsonObject { ["action"] = new JsonObject { ["kind"] = "block", ["block"] = new JsonObject
            {
                ["objective"] = "Produce the requested numeric result", ["requirementIds"] = new JsonArray("work"),
                ["informationNeeds"] = new JsonArray(), ["expectedResults"] = new JsonArray("The doubled input"),
                ["dependencies"] = new JsonArray(), ["successCriteria"] = new JsonArray("The result equals twice the supplied input")
            } } } };
        } };
        var resumed = await BusinessReviewProtocolTests.Advance(saved, recovery);
        Assert.Empty(resumed.Diagnostics);
        Assert.Equal(calls, resumed.ModelCalls);
        Assert.Single(recovery.Calls);
        Assert.Equal("work", Assert.Single(PlanningCompactConstruction.CurrentBlock(resumed)!.RequirementIds));
    }

    private static JsonNode View(PlanningSession state) => PlanningCompactConstruction.SelectionContext(state)["overallProgress"]!;
    private static JsonNode Result(JsonNode view) => view["declaredResults"]!.AsArray().Single(result => result!["name"]!.ToString() == "result")!;
}
