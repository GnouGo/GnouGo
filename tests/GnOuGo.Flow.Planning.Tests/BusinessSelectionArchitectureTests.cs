using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class BusinessSelectionArchitectureTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StalledSelectionUsesTheExactPageForPreviouslyReadAndUnreadClauses(bool current)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var construction = state.Construction!;
        construction.Candidate = null;
        construction.Compact!.CurrentStep = null;
        construction.Compact.CurrentBlockId = null;
        state.Phase = PlanningCompactConstruction.SelectPurpose;
        const string page = "request:proof:0", first = "Équipe ", second = "€15";
        var text = first + second;
        var version = PlanningGraphCompiler.Fingerprint(text);
        foreach (var (id, value) in new[] { (page, text), (page + ":clause:0", first), (page + ":clause:1", second) })
            construction.Compact.Sources.Add(new() { Id = id, Text = value, Indexed = true,
                Kind = id == page ? "page" : "requirement", Version = PlanningGraphCompiler.Fingerprint(value) });
        var address = "source:" + page;
        construction.Evidence = new JsonObject {
            [address] = new JsonObject { ["id"] = page, ["text"] = text, ["version"] = current ? version : "old" },
            [address + ":clause:0"] = new JsonObject { ["text"] = first } };
        state.StrategyAttempts = [];
        state.RequestMeasurements = [];
        for (var i = 0; i < 2; i++)
        {
            var id = "selection-" + i;
            state.StrategyAttempts.Add(new() { ["requestId"] = id, ["phase"] = state.Phase,
                ["strategy"] = new JsonObject { ["action"] = new JsonObject { ["evidenceRequests"] = new JsonArray(address) } } });
            state.RequestMeasurements.Add(new() { RequestId = id, Admission = "admitted", Result = "complete",
                Transitions = [new(i, "new_evidence", 1, 0, 0, 0)] });
        }
        state.PendingCall = new() { Id = "already-issued", Purpose = state.Phase };
        state.RequestMeasurements.Add(new() { RequestId = state.PendingCall.Id, Admission = "admitted" });
        var restored = PlannerFixture.Clone(state);
        var context = PlanningCompactConstruction.SelectionContext(restored);
        Assert.NotNull(context["stalledEvidence"]);
        var evidence = context["evidence"]!;
        var schema = PlanningCompactConstruction.SelectionSchema(restored).ToJsonString();
        Assert.Equal(text, evidence[address]!["text"]!.ToString());
        Assert.Equal(current ? "[8,5]" : null, evidence[address]!["clauseUtf8Lengths"]?.ToJsonString());
        Assert.Equal(!current, evidence[address + ":clause:0"] is not null);
        Assert.Equal(!current, schema.Contains(address + ":clause:1", StringComparison.Ordinal));
        Assert.True(restored.Construction!.Evidence!.ContainsKey(address + ":clause:0"));
    }

    [Fact]
    public async Task RecordedDeliverySelectionKeepsPublicationAndExposesTheCallerAcceptanceBoundary()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Discovery", "deckcraft-publication-selection.json");
        var recorded = JsonNode.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken))!;
        var (state, _) = await BusinessReviewProtocolTests.Ready(advisoryOptimization: true);
        var block = recorded["block"]!.Deserialize(PlanningJsonContext.Default.PlanningConstructionBlock)!;
        var step = recorded["step"]!.Deserialize(PlanningJsonContext.Default.PlanningConstructionStep)!;
        var operation = recorded["publication"]!.Deserialize(PlanningJsonContext.Default.PlanningCapability)!;
        var construction = state.Construction!;
        construction.Candidate = null;
        construction.Compact!.Blocks = [block];
        construction.Compact.CurrentBlockId = block.Id;
        construction.Compact.CurrentStep = step;
        state.Catalog!.Capabilities.Add(operation);
        state.Requirements!.Outputs = step.OutputNames.Select(name => new TaskInput
            { Name = name, Type = new() { Kind = "string" } }).ToList();
        state.Requirements.Outcomes.Add(new("req_15", recorded["callerClause"]!.GetValue<string>()));
        construction.Requirements.Add(new() { Id = "req_15", Status = "remaining" });
        // The captured step imports four ports from three previously accepted producers.
        state.Plan = new TaskPlan();
        foreach (var producer in step.Inputs.GroupBy(input => input.Source!))
        {
            state.Plan.Root.Tasks.Add(new()
            {
                Id = producer.Key, Kind = "value", Objective = "Supply the imported review result.",
                Outputs = producer.Select(input => new TaskOutput(input.Port!, input.Port == "eligible"
                    ? new() { Kind = "boolean", Boolean = true } : new() { Kind = "string", Text = "review" })).ToList()
            });
        }
        var baseline = PlanningConstruction.Hash(state.Plan);
        step.BaseHash = baseline;
        var request = PlanningConstruction.DraftRequest(state, repair: false);
        Assert.Contains("Independent caller checks after return", request.Prompt, StringComparison.Ordinal);
        Assert.Contains("returnBoundary", request.Prompt, StringComparison.Ordinal);
        Assert.Contains("downloadPath", request.Prompt, StringComparison.Ordinal);
        Assert.All(step.OutputNames, name => Assert.Contains(name, request.Prompt, StringComparison.Ordinal));
        Assert.Equal(operation.Id, Assert.Single(step.OperationIds));
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
    }

    [Fact]
    public async Task BusinessSelectionHasOnlyBusinessInputsAndDecisions()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        state.Construction!.Candidate = null;
        state.Construction.Compact!.CurrentStep = null;
        state.Construction.Compact.CurrentBlockId = null;
        state.Construction.Compact.Blocks!.Clear();
        var context = PlanningCompactConstruction.SelectionContext(state);
        Assert.Equal(new[] { "availableResults", "evidence", "globalConstraints", "originalPageClauseOrder", "overallProgress", "remainingObligations", "requirements" },
            context.Select(pair => pair.Key).Order(StringComparer.Ordinal));
        var block = PlanningCompactConstruction.SelectionSchema(state)["properties"]!["action"]!["anyOf"]![0]!["properties"]!["block"]!["properties"]!.AsObject();
        Assert.Equal(new[] { "dependencies", "expectedResults", "informationNeeds", "objective", "requirementIds", "successCriteria" },
            block.Select(pair => pair.Key).Order(StringComparer.Ordinal));
        foreach (var key in new[] { "scope", "kind", "operationIds", "inputs", "outputNames", "closeScopes", "maxTasksPerDraft", "baseHash", "step" })
        {
            Assert.False(context.ContainsKey(key));
            Assert.False(block.ContainsKey(key));
        }
        var selected = PlanningCompactConstruction.SelectionRequest(state);
        var prepared = PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.SelectPurpose,
            selected.Prompt, selected.StructuredOutputSchema!.AsObject());
        Assert.Contains("resultId (an availableResults id) and reason", prepared.Prompt, StringComparison.Ordinal);
        Assert.Contains("When availableResults is empty, dependencies is []", prepared.Prompt, StringComparison.Ordinal);
        var dependencies = prepared.StructuredOutputSchema!["properties"]!["action"]!["anyOf"]![0]!["properties"]!["block"]!["properties"]!["dependencies"]!;
        Assert.True(JsonNode.DeepEquals(block["dependencies"], dependencies));
        Assert.Empty(PlanningContractValidation.ValidateInstance(new JsonArray(), dependencies));
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(new JsonArray("An installation prerequisite is prose, not a result dependency."), dependencies));
    }

    [Fact]
    public async Task NoRemainingBusinessObligationOffersNoInventedBlockOrEmptyEnum()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        foreach (var requirement in state.Construction!.Requirements) requirement.Status = "closed";
        var schema = PlanningCompactConstruction.SelectionSchema(state);
        Assert.DoesNotContain("\"block\"", schema.ToJsonString(), StringComparison.Ordinal);
        Assert.Empty(PlanningContractValidation.ValidateSchema(schema, strict: true));
        Assert.DoesNotContain("\"enum\":[]", schema.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NullTechnicalContinuationCannotCompleteTheBusinessBlock()
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        var block = PlanningCompactConstruction.CurrentBlock(state)!;
        var original = JsonSerializer.Serialize(block, PlanningJsonContext.Default.PlanningConstructionBlock);
        state.Construction!.Candidate!.Extension.CompleteBlock = false;
        Assert.False(HybridWorkflowPlanner.NeedsBusinessReview(state, state.Construction.Candidate));
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Empty(runtime.Calls);
        Assert.Null(state.Construction!.Compact!.CurrentStep);
        Assert.Equal(block.Id, state.Construction.Compact.CurrentBlockId);
        Assert.Equal(original, JsonSerializer.Serialize(PlanningCompactConstruction.CurrentBlock(state), PlanningJsonContext.Default.PlanningConstructionBlock));
        Assert.Equal("in_progress", state.Construction.Requirements.Single(item => item.Id == "work").Status);
        Assert.Empty(Assert.Single(state.Construction.Checkpoints).ClosedRequirementIds!);
        var restored = PlannerFixture.Clone(state);
        PlanningCompactConstruction.ValidateBusinessContract(restored);
        Assert.True(JsonNode.DeepEquals(PlanningCompactConstruction.ImplementationContext(state), PlanningCompactConstruction.ImplementationContext(restored)));
    }

    [Fact]
    public async Task CompleteBlockRequiresBusinessReviewAndDischargesOnlyThatBlock()
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        var id = state.Construction!.Compact!.CurrentBlockId;
        Assert.True(HybridWorkflowPlanner.NeedsBusinessReview(state, state.Construction.Candidate!));
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            return new() { Json = BusinessReviewProtocolTests.Report("ok") };
        };
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Single(runtime.Calls);
        Assert.Null(state.Construction!.Compact!.CurrentBlockId);
        Assert.Equal(1, state.Construction.Compact.Blocks!.Single(block => block.Id == id).CompletionCheckpoint);
        Assert.Equal("closed", state.Construction.Requirements.Single(item => item.Id == "work").Status);
        Assert.Equal("remaining", state.Construction.Requirements.Single(item => item.Id == "later").Status);
        Assert.True(HybridWorkflowPlanner.ReviewedCheckpoint(state, state.Construction.Checkpoints[0]) is not null);
    }

    [Fact]
    public async Task FinalBusinessClaimUsesOneGlobalReviewAfterMechanicalClosure()
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        var compact = state.Construction!.Compact!;
        compact.Blocks![0].RequirementIds.Add("later");
        compact.CurrentStep!.RequirementIds.Add("later");
        compact.CurrentStep.CloseRequirementIds.Add("later");
        state.Construction.Candidate!.Extension.RequirementIds.Add("later");
        Assert.False(HybridWorkflowPlanner.NeedsBusinessReview(state, state.Construction.Candidate));
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Empty(runtime.Calls);
        Assert.NotNull(state.Construction!.Compact!.CurrentBlockId);
        Assert.All(state.Construction.Requirements, requirement => Assert.NotEqual("closed", requirement.Status));
        state = await BusinessReviewProtocolTests.Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.True(state.Construction!.Candidate!.Extension.Complete);
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningConstruction.GlobalPurpose, purpose);
            return new() { Json = BusinessReviewProtocolTests.Report("ok") };
        };
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Single(runtime.Calls);
        Assert.True(state.Construction!.Complete);
        Assert.Null(state.Construction.Compact!.CurrentBlockId);
        Assert.All(state.Construction.Checkpoints, checkpoint => Assert.False(checkpoint.Fragment["businessReviewPending"]!.GetValue<bool>()));
    }

    [Fact]
    public async Task ChangedBusinessSuccessCriteriaInvalidateRetainedReview()
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        runtime.Respond = (_, _) => new() { Json = BusinessReviewProtocolTests.Report("ok") };
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        var checkpoint = Assert.Single(state.Construction!.Checkpoints);
        Assert.NotNull(HybridWorkflowPlanner.ReviewedCheckpoint(state, checkpoint));
        state.Construction.Compact!.Blocks![0].SuccessCriteria.Add("A different result is required");
        Assert.Null(HybridWorkflowPlanner.ReviewedCheckpoint(state, checkpoint));
    }

    [Theory]
    [InlineData("active-block")]
    [InlineData("missing-contribution")]
    [InlineData("invalidated")]
    [InlineData("open-child")]
    [InlineData("source")]
    [InlineData("missing-output")]
    [InlineData("rebuild")]
    [InlineData("pending")]
    [InlineData("wrong-id")]
    [InlineData("duplicate")]
    public async Task CompletionSelectionCannotInventOrBypassAcceptedWork(string defect)
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        state.Requirements!.Outcomes.RemoveAll(requirement => requirement.Id != "work");
        state.Construction!.Requirements.RemoveAll(requirement => requirement.Id != "work");
        state.Construction.Compact!.CurrentStep!.CloseRequirementIds.Clear();
        runtime.Respond = (_, _) => new() { Json = BusinessReviewProtocolTests.Report("ok") };
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        var requirements = new[] { "work" };
        switch (defect)
        {
            case "active-block": state.Construction!.Compact!.CurrentBlockId = "block_1"; break;
            case "missing-contribution": state.Construction!.Checkpoints.Clear(); break;
            case "invalidated": state.Construction!.Checkpoints[0].InvalidatedTaskIds.Add("compute"); break;
            case "open-child": state.Construction!.OpenScopes.Add("/tasks/child/body"); break;
            case "source": state.Construction!.Compact!.Sources[0].Indexed = false; break;
            case "missing-output": state.Requirements!.Outputs = [new() { Name = "missing", Required = true, Type = new() { Kind = "number" } }]; break;
            case "rebuild": state.Construction!.RebuildTasks.Add(new() { Id = "missing", Kind = "value" }); break;
            case "pending": state.PendingCall = new() { Id = "retained", Purpose = PlanningCompactConstruction.SelectPurpose }; break;
            case "wrong-id": requirements = ["invented"]; break;
            case "duplicate": requirements = ["work", "work"]; break;
        }
        var original = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.SelectCompletion(state, requirements));
        Assert.Equal(original, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        Assert.False(HybridWorkflowPlanner.ConstructionArtifactReviewValid(state));
        Assert.Null(state.ApprovedHash);
        if (defect is not ("wrong-id" or "duplicate"))
            Assert.False(CompletionEligibilityTests.OffersCompletion(state));
    }

    [Fact]
    public async Task CompletionSelectionStillRequiresAnApprovingGlobalVerdict()
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        state.Requirements!.Outcomes.RemoveAll(requirement => requirement.Id != "work");
        state.Construction!.Requirements.RemoveAll(requirement => requirement.Id != "work");
        state.Construction.Compact!.CurrentStep!.CloseRequirementIds.Clear();
        runtime.Respond = (_, _) => new() { Json = BusinessReviewProtocolTests.Report("ok") };
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        PlanningCompactConstruction.SelectCompletion(state, ["work"]);
        var baseline = PlanningConstruction.Hash(state.Plan);
        runtime.Calls.Clear();
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningConstruction.GlobalPurpose, purpose);
            return new() { Json = new JsonObject { ["decision"] = new JsonObject { ["verdict"] = "needs_change",
                ["reason"] = "The complete behavior does not fulfill the original numeric obligation.",
                ["obligations"] = new JsonArray("work"), ["targets"] = new JsonArray("compute") } } };
        };
        state = await BusinessReviewProtocolTests.Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.NotNull(state.Construction!.Candidate);
        Assert.False(HybridWorkflowPlanner.ConstructionArtifactReviewValid(state));
        state = await BusinessReviewProtocolTests.Advance(PlannerFixture.Clone(state), runtime);
        Assert.Single(runtime.Calls);
        Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Code == "CONSTRUCTION_BUSINESS_REVIEW" &&
            diagnostic.ValidationStage == PlanningConstruction.GlobalPurpose);
        Assert.Equal(new[] { "/tasks/compute/outputs/result" }, state.Construction!.Candidate!.AuthorizedPaths);
        Assert.False(HybridWorkflowPlanner.ConstructionArtifactReviewValid(state));
        Assert.False(state.Construction!.Complete);
        Assert.Null(state.ApprovedHash);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
    }

    [Fact]
    public async Task NextBusinessSelectionUsesIssuedResultReferencesAndRetainsCanonicalDependency()
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        runtime.Respond = (_, _) => new() { Json = BusinessReviewProtocolTests.Report("ok") };
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        var canonical = "result:" + state.Construction!.Compact!.Blocks![0].Id;
        string? issued = null;
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningCompactConstruction.SelectPurpose, purpose);
            Assert.Contains("Block dependencies contain only objects with resultId", request.Prompt, StringComparison.Ordinal);
            var context = BusinessProjectionDeclarationsTests.Context(request);
            issued = context["availableResults"]![0]!["id"]!.ToString();
            Assert.Equal(issued, context["overallProgress"]!["acceptedResults"]![0]!.ToString());
            Assert.NotEqual(canonical, issued);
            Assert.DoesNotContain(canonical, request.Prompt, StringComparison.Ordinal);
            Assert.DoesNotContain(canonical, request.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
            return new() { Json = new JsonObject { ["action"] = new JsonObject { ["kind"] = "block", ["block"] = new JsonObject
            {
                ["objective"] = "Produce the later independent result", ["requirementIds"] = new JsonArray("later"),
                ["informationNeeds"] = new JsonArray(), ["expectedResults"] = new JsonArray("The later result"),
                ["dependencies"] = new JsonArray(new JsonObject { ["resultId"] = issued, ["reason"] = "Preserve the earlier result" }),
                ["successCriteria"] = new JsonArray("The later result is present")
            } } } };
        };
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(canonical, Assert.Single(PlanningCompactConstruction.CurrentBlock(state)!.Dependencies).ResultId);
        var saved = runtime.Checkpoints.Last(checkpoint => checkpoint.PendingCall?.Purpose == PlanningCompactConstruction.SelectPurpose).PendingCall!;
        PlanningModelCalls.ValidateEvidenceAddresses(saved);
        Assert.Equal(canonical, saved.EvidenceAddresses!.Addresses[issued!]);
        Assert.Throws<PlanningConflictException>(() => PlanningModelCalls.NormalizeEvidenceResponse(new JsonObject
            { ["action"] = new JsonObject { ["kind"] = "block", ["block"] = new JsonObject { ["dependencies"] = new JsonArray(new JsonObject { ["resultId"] = canonical }) } } }, saved.EvidenceAddresses));
    }

    [Fact]
    public async Task PartialCheckpointInvalidationKeepsOnlySurvivingBusinessContributionsVisible()
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        var candidate = state.Construction!.Candidate!;
        candidate.Plan.Root.Tasks.Add(new() { Id = "other", Kind = "value",
            Outputs = [new("result", new() { Kind = "number", Number = 7 })] });
        candidate.TaskIds.Add("other");
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        runtime.Respond = (_, _) => new() { Json = BusinessReviewProtocolTests.Report("ok") };
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        var checkpoint = Assert.Single(state.Construction!.Checkpoints);
        checkpoint.InvalidatedTaskIds.Add("other");
        var result = Assert.Single(PlanningCompactConstruction.SelectionContext(state)["availableResults"]!.AsArray())!;
        Assert.Equal("structurally_reachable", result["connectionStatus"]!.ToString());
        Assert.Equal("accepted_contribution_pending_business_completion", result["reviewStatus"]!.ToString());
        checkpoint.InvalidatedTaskIds.Add("compute");
        Assert.Empty(PlanningCompactConstruction.SelectionContext(state)["availableResults"]!.AsArray());
    }

    [Fact]
    public async Task ScopedRepairWithdrawsAffectedBusinessResultReviewButPreservesIndependentBlock()
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        runtime.Respond = (_, _) => new() { Json = BusinessReviewProtocolTests.Report("ok") };
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        PlanningCompactConstruction.SelectBlock(state, new JsonObject
        {
            ["objective"] = "Contribute the independent later result", ["requirementIds"] = new JsonArray("later"),
            ["informationNeeds"] = new JsonArray(), ["expectedResults"] = new JsonArray("An independent result"),
            ["dependencies"] = new JsonArray(), ["successCriteria"] = new JsonArray("Independent result is present")
        });
        state.Construction!.Compact!.CurrentStep = new() { BlockId = state.Construction.Compact.CurrentBlockId, Id = "independent",
            BaseHash = PlanningConstruction.Hash(state.Plan), Scope = "/root", Kind = "value", RequirementIds = ["later"], DiscoveryComplete = true };
        state.Construction.Candidate = PlanningConstruction.Apply(state, new() { Scope = "/root", RequirementIds = ["later"], CompleteBlock = true,
            Tasks = [new() { Id = "independent", Kind = "value", Outputs = [new("result", new() { Kind = "number", Number = 7 })] }] });
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        var compact = state.Construction!.Compact!;
        var before = PlanningCompactConstruction.SelectionContext(state)["availableResults"]!.AsArray();
        Assert.All(before, result => Assert.Equal("business_completion_reviewed", result!["reviewStatus"]!.ToString()));
        var revised = PlanningConstruction.Clone(state.Plan!);
        revised.Root.Tasks[0].Outputs[0] = new("result", new() { Kind = "number", Number = 99 });
        state.Construction.Candidate = new() { Plan = revised, BaseHash = PlanningConstruction.Hash(state.Plan), Hash = PlanningConstruction.Hash(revised),
            AuthorizedPaths = ["/tasks/compute/outputs/result"] };
        PlanningConstruction.InvalidateRevisedCheckpoints(state);
        var after = PlanningCompactConstruction.SelectionContext(state)["availableResults"]!.AsArray();
        Assert.DoesNotContain(after, result => result!["id"]!.ToString() == "result:" + compact.Blocks![0].Id &&
            result["reviewStatus"]!.ToString() == "business_completion_reviewed");
        Assert.Equal("business_completion_reviewed", after.Single(result => result!["id"]!.ToString() == "result:" + compact.Blocks![1].Id)!["reviewStatus"]!.ToString());
    }

    [Theory]
    [InlineData("reviewed_closure", true)]
    [InlineData("changed_plan", false)]
    [InlineData("later_invalidation", false)]
    [InlineData("unknown_baseline", false)]
    [InlineData("missing_transition", false)]
    public async Task SelectedClosureReviewsTheCurrentReplacementAfterARetiredTask(string change, bool eligible)
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        var construction = state.Construction!;
        var block = Assert.Single(construction.Compact!.Blocks!);
        var candidate = construction.Candidate!;
        construction.Compact.CurrentStep!.Kind = "close";
        construction.Checkpoints.Add(new() { Sequence = 1, PlanHash = candidate.BaseHash,
            Step = new() { BlockId = block.Id }, TaskIds = ["retired"], InvalidatedTaskIds = ["retired"] });
        if (change != "missing_transition") candidate.Reviews.Add(new()
        {
            ["purpose"] = "construction_transition", ["outcome"] = "selected_business_block_completion",
            ["block"] = block.Id, ["baseline"] = candidate.BaseHash, ["checkpoint"] = change == "unknown_baseline" ? 9 : 1
        });
        runtime.Respond = (_, _) => new() { Json = BusinessReviewProtocolTests.Report("ok") };
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        construction = state.Construction!;
        block = Assert.Single(construction.Compact!.Blocks!);
        Assert.Equal(2, block.CompletionCheckpoint);
        Assert.NotNull(HybridWorkflowPlanner.ReviewedCheckpoint(state, construction.Checkpoints[^1]));
        if (change == "changed_plan") state.Plan!.Root.Tasks[0].Objective += " Changed after the review.";
        if (change == "later_invalidation") construction.Checkpoints.Add(new() { Sequence = 3,
            Step = new() { BlockId = block.Id }, TaskIds = ["compute"], InvalidatedTaskIds = ["compute"] });
        Assert.Equal(eligible, PlanningCompactConstruction.BusinessBlockReview(state, block) is not null);
    }

    [Theory]
    [InlineData("rebuilt", true)]
    [InlineData("unreplaced", false)]
    [InlineData("later_invalidation", false)]
    [InlineData("changed_plan", false)]
    [InlineData("missing_review", false)]
    public async Task RebuiltBlockRequiresANewerContributionAndReviewOfTheExactPlan(string change, bool eligible)
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        runtime.Respond = (_, _) => new() { Json = BusinessReviewProtocolTests.Report("ok") };
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        var construction = state.Construction!;
        var completion = Assert.Single(construction.Checkpoints);
        var block = Assert.Single(construction.Compact!.Blocks!);
        var task = Assert.Single(completion.TaskIds);
        completion.Sequence = 2;
        block.CompletionCheckpoint = completion.Sequence;
        construction.Checkpoints.Insert(0, new() { Sequence = change == "later_invalidation" ? 3 : 1,
            Step = new() { BlockId = block.Id }, TaskIds = [task],
            InvalidatedTaskIds = change == "unreplaced" ? [task, "other"] : [task] });
        if (change == "changed_plan") state.Plan!.Root.Tasks.Single().Objective += " Changed after review.";
        if (change == "missing_review") completion.Reviews.Clear();
        Assert.Equal(eligible, PlanningCompactConstruction.BusinessBlockReview(state, block) is not null);
    }

    [Fact]
    public async Task LaterImplementationCursorCanContinueInItsOwnPreexistingScope()
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        state.Construction!.Candidate = null;
        state.Plan!.Root.Tasks = [new() { Id = "a", Kind = "sequence", Body = new() }, new() { Id = "b", Kind = "sequence", Body = new() }];
        state.Construction.OpenScopes = ["/root", "/tasks/a/body", "/tasks/b/body"];
        var compact = state.Construction.Compact!;
        compact.CurrentStep!.Scope = "/tasks/a/body";
        compact.CurrentStep.BaseHash = PlanningConstruction.Hash(state.Plan);
        state.Construction.Candidate = PlanningConstruction.Apply(state, new() { Scope = "/tasks/a/body", RequirementIds = ["work"], CompleteBlock = false,
            Tasks = [new() { Id = "first", Kind = "value", Outputs = [new("result", new() { Kind = "number", Number = 3 })] }] });
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        compact = state.Construction!.Compact!;
        var blockId = compact.CurrentBlockId;
        compact.CurrentStep = new() { Id = "second_cursor", BlockId = blockId, Scope = "/tasks/b/body", Kind = "value",
            RequirementIds = ["work"], BaseHash = PlanningConstruction.Hash(state.Plan), DiscoveryComplete = true };
        state.Construction.Candidate = PlanningConstruction.Apply(state, new() { Scope = "/tasks/b/body", RequirementIds = ["work"], CompleteBlock = false,
            ContinueInScope = "/tasks/b/body", Tasks = [new() { Id = "second", Kind = "value", Outputs = [new("result", new() { Kind = "number", Number = 4 })] }] });
        PlanningCompactConstruction.ValidateExtension(state, state.Construction.Candidate);
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(blockId, state.Construction!.Compact!.CurrentBlockId);
        Assert.Equal("/tasks/b/body", state.Construction.Compact.CurrentStep!.Scope);
        Assert.Empty(runtime.Calls);
    }

    [Fact]
    public async Task CursorCannotBorrowAnotherBlockIdentity()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        state.Construction!.Compact!.CurrentStep!.BlockId = "other";
        Assert.Throws<PlanningConflictException>(() => PlanningCompactConstruction.ValidateBusinessContract(state));
        Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ValidateExtension(state, state.Construction.Candidate!));
    }

    [Fact]
    public async Task CompletedClaimCannotRetainAnImplementationContinuation()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        state.Construction!.Candidate!.Extension.ContinueInScope = "/root";
        Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ValidateExtension(state, state.Construction.Candidate));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OldContractIsRejectedBeforeMutationOrDispatch(bool issued)
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        state.Request.Options.Remove(PlanningCompactConstruction.BusinessSelectionContract);
        state.Construction!.Compact!.Blocks = null;
        state.Construction.Compact.CurrentBlockId = null;
        state.Construction.Compact.CurrentStep!.BlockId = null;
        if (issued) state.PendingCall = new() { Id = "retained", Purpose = PlanningCompactConstruction.SelectPurpose };
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        await Assert.ThrowsAsync<PlanningConflictException>(() => BusinessReviewProtocolTests.Advance(state, runtime));
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        Assert.Empty(runtime.Calls);
        Assert.Empty(runtime.Checkpoints);
        Assert.Equal(11, state.SchemaVersion);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnswerToAnActiveBlockRemainsVisibleAtImplementationAfterRestart(bool large)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        state.Construction!.Candidate = null;
        state.Construction.Compact!.CurrentStep = null;
        var answer = large ? new string('λ', 4000) : "Use the returned value on success and propagate the operation error after cleanup.";
        var questions = new List<PlanningQuestion> { new("failure", "What result is required on failure?", [], null) };
        PlanningClarifications.Suspend(state, questions);
        state.PendingQuestions = questions;
        state.Status = PlanningStatus.Clarification;
        PlanningClarifications.Answer(state, new() { Answers = [new("failure", Text: answer)] });
        PlanningCompactConstruction.InitializeSources(state);
        var restored = PlannerFixture.Clone(state);
        var plan = PlanningConstruction.Hash(restored.Plan);
        var block = PlanningCompactConstruction.ImplementationContext(restored)["block"]!;
        var rows = block["clarificationAnswers"]!.AsArray().OfType<JsonObject>().ToArray();
        Assert.Equal(large, rows.Any(row => row["text"] is null));
        var recovered = string.Concat(rows.Select(row =>
        {
            if (row["text"] is { } text)
            {
                Assert.Null(row["evidence"]);
                return text.ToString();
            }
            Assert.True(PlanningCompactConstruction.LoadEvidence(restored, row["evidence"]!.ToString(), out var source));
            return source!["text"]!.ToString();
        }));
        Assert.Equal(questions[0].Question + "\nAnswer: " + answer, recovered);
        var other = new PlanningConstructionBlock { Id = "later-block", Objective = "Unrelated work", RequirementIds = ["later"] };
        restored.Construction!.Compact!.Blocks!.Add(other);
        restored.Construction.Compact.CurrentBlockId = other.Id;
        Assert.Null(PlanningCompactConstruction.ImplementationContext(restored)["block"]!["clarificationAnswers"]);
        Assert.Equal(plan, PlanningConstruction.Hash(restored.Plan));
    }

    [Fact]
    public async Task CapturedBusinessDecisionAndImplementationGrammarSurviveRestart()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        state.Construction!.Candidate = null;
        state.Construction.Compact!.CurrentStep = null;
        var restored = PlannerFixture.Clone(state);
        Assert.Equal(PlanningCompactConstruction.BusinessBlockContext(state, PlanningCompactConstruction.CurrentBlock(state)!).ToJsonString(),
            PlanningCompactConstruction.BusinessBlockContext(restored, PlanningCompactConstruction.CurrentBlock(restored)!).ToJsonString());
        Assert.True(JsonNode.DeepEquals(PlanningCompactConstruction.ImplementationSchema(state), PlanningCompactConstruction.ImplementationSchema(restored)));
        var text = PlanningCompactConstruction.ImplementationSchema(restored).ToJsonString();
        Assert.DoesNotContain("\"expectedOutputs\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"objective\"", text, StringComparison.Ordinal);
    }
}
