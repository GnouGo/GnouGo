using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Planning.Examples;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class ScopedReconstructionTests
{
    [Fact]
    public async Task ResumedImplementationCarriesTheOperatorsFocusAndPreservesRequirements()
    {
        var state = await StoppedAsync();
        const string guidance = "Continue from the retained result and focus on the outstanding delivery.";
        var runtime = new TestRuntime();
        var revised = await new HybridWorkflowPlanner().AdvanceAsync(state, new()
        {
            Kind = "revise", ExpectedRevision = state.Revision, ArtifactHash = state.ComputeArtifactHash(),
            PreserveRequirements = true, Text = guidance
        }, runtime, PlannerFixture.Ct);
        Assert.Empty(runtime.Calls);
        Assert.Equal(PlanningConstruction.Hash(state.Plan), PlanningConstruction.Hash(revised.Plan));
        Assert.Equal(JsonSerializer.Serialize(state.Requirements, PlanningJsonContext.Default.PlanningRequirements),
            JsonSerializer.Serialize(revised.Requirements, PlanningJsonContext.Default.PlanningRequirements));
        var reloaded = PlannerFixture.Clone(revised);
        reloaded.Phase = PlanningCompactConstruction.ImplementationPurpose;
        var request = PlanningCompactConstruction.ImplementationRequest(reloaded);
        Assert.Equal(guidance, PlanningRepairPatch.RequestContext(request)["revisionGuidance"]?.ToString());
    }

    [Fact]
    public async Task OperatorCanReplaceAnUnrepresentableFieldRepairAtItsClarification()
    {
        var state = await StoppedAsync();
        var runtime = new TestRuntime();
        var planner = new HybridWorkflowPlanner();
        var scoped = await planner.AdvanceAsync(state, new()
        {
            Kind = "revise", ExpectedRevision = state.Revision, ArtifactHash = state.ComputeArtifactHash(),
            PreserveRequirements = true, Text = "Guard the result and retain its failure reason.",
            EditablePaths = ["/tasks/result/requires"]
        }, runtime, PlannerFixture.Ct);
        scoped.Status = PlanningStatus.Clarification;
        scoped.PendingQuestions = [new("branch", "May this assertion become a conditional?", [], null)];
        scoped = PlannerFixture.Clone(scoped);
        var command = Reconstruct(scoped, Conditional());
        var next = await planner.AdvanceAsync(scoped, command, runtime, PlannerFixture.Ct);
        Assert.Equal(PlanningConstruction.Hash(scoped.Plan), PlanningConstruction.Hash(next.Plan));
        Assert.NotEqual(PlanningConstruction.Hash(next.Plan), next.Construction!.Candidate!.Hash);
        Assert.False(next.Construction.Candidate.BusinessReviewed);
        Assert.Null(next.ApprovedHash);
        Assert.Empty(runtime.Calls);
        Assert.Single(scoped.PendingQuestions!);

        var stale = PlannerFixture.Clone(scoped);
        stale.Construction!.Candidate!.BaseHash = "another plan";
        await Assert.ThrowsAsync<PlanningConflictException>(() => planner.AdvanceAsync(stale, command, runtime, PlannerFixture.Ct));
        var issued = PlannerFixture.Clone(scoped);
        issued.PendingCall = new();
        await Assert.ThrowsAsync<PlanningConflictException>(() => planner.AdvanceAsync(issued, command, runtime, PlannerFixture.Ct));
        var ordinary = PlannerFixture.Clone(scoped);
        ordinary.Construction!.Candidate = null;
        await Assert.ThrowsAsync<PlanningConflictException>(() => planner.AdvanceAsync(ordinary, command, runtime, PlannerFixture.Ct));
    }

    [Fact]
    public async Task ReconstructsInPlaceOnlyAfterOrdinaryReview()
    {
        var state = await StoppedAsync();
        var baseline = PlanningConstruction.Hash(state.Plan);
        var independent = JsonSerializer.Serialize(state.Plan!.Root.Tasks[1], PlanningJsonContext.Default.PlanTask);
        var requests = new List<string>();
        var runtime = new WorkflowPlanningRuntime(new WorkflowEngine
        {
            LLMClient = new CurrentPlanningFixture.LiteralModel(onRequest: request =>
                requests.Add(request.StructuredOutputSchema!["title"]!.ToString()))
        }, (_, _) => Task.CompletedTask);
        var planner = new HybridWorkflowPlanner();

        var command = Reconstruct(state, Conditional());
        var prepared = await planner.AdvanceAsync(state, command, runtime, PlannerFixture.Ct);
        Assert.Empty(requests);
        Assert.Equal(baseline, PlanningConstruction.Hash(prepared.Plan));
        Assert.Equal(state.ModelCalls, prepared.ModelCalls);
        Assert.Equal(state.Construction!.Checkpoints.Count, prepared.Construction!.Checkpoints.Count);
        Assert.Empty(prepared.Construction.Candidate!.Diagnostics);
        var reviewed = await planner.AdvanceAsync(PlannerFixture.Clone(prepared),
            new() { ExpectedRevision = prepared.Revision }, runtime, PlannerFixture.Ct);
        Assert.Equal(["construction_local_judge"], requests);
        if (reviewed.Construction!.Candidate is not null)
            reviewed = await planner.AdvanceAsync(reviewed, new() { ExpectedRevision = reviewed.Revision }, runtime, PlannerFixture.Ct);
        Assert.Equal(prepared.Construction.Candidate.Hash, PlanningConstruction.Hash(reviewed.Plan));
        Assert.Equal(independent, JsonSerializer.Serialize(reviewed.Plan!.Root.Tasks[1], PlanningJsonContext.Default.PlanTask));
        Assert.Equal(state.Construction.Checkpoints.Count + 1, reviewed.Construction!.Checkpoints.Count);
        Assert.Equal("/tasks/result", reviewed.Construction.Checkpoints[^1].Fragment["reconstructedTasks"]![0]!.ToString());
        Assert.Null(reviewed.ApprovedHash);
        var resumed = PlannerFixture.Clone(reviewed);
        resumed.Phase = PlanningCompactConstruction.ImplementationPurpose;
        var next = PlanningCompactConstruction.ImplementationRequest(resumed);
        var context = PlanningRepairPatch.RequestContext(next);
        Assert.Null(context["revisionGuidance"]);
        Assert.Equal(command.Text, context["acceptedRevision"]?["requestedChange"]?.ToString());
        Assert.Equal(prepared.Construction.Candidate.Hash, context["acceptedRevision"]?["checkpointHash"]?.ToString());

        var fieldEdit = PlannerFixture.Clone(resumed);
        var checkpoint = fieldEdit.Construction!.Checkpoints[^1];
        // Field patches retain the local review but omit the reconstructed-task marker.
        Assert.True(checkpoint.Fragment.Remove("reconstructedTasks"));
        var patched = PlanningRepairPatch.RequestContext(PlanningCompactConstruction.ImplementationRequest(fieldEdit));
        Assert.Null(patched["revisionGuidance"]);
        Assert.Equal(command.Text, patched["acceptedRevision"]?["requestedChange"]?.ToString());
        Assert.Null(patched["acceptedRevision"]?["currentBlockId"]);
        fieldEdit.Plan!.Root.Tasks.Add(new() { Id = "independent_later", Kind = "value",
            Outputs = [new("value", new() { Kind = "string", Text = "later" })] });
        fieldEdit.Construction.Checkpoints.Add(new() { Sequence = checkpoint.Sequence + 1,
            BaseHash = checkpoint.PlanHash, PlanHash = PlanningConstruction.Hash(fieldEdit.Plan), TaskIds = ["independent_later"] });
        var later = PlanningRepairPatch.RequestContext(PlanningCompactConstruction.ImplementationRequest(PlannerFixture.Clone(fieldEdit)));
        Assert.Null(later["revisionGuidance"]);
        Assert.Equal(checkpoint.Sequence, later["acceptedRevision"]!["sequence"]!.GetValue<int>());
        var superseded = PlannerFixture.Clone(fieldEdit);
        var changed = new TaskPlanSymbols(superseded.Plan!).Tasks[checkpoint.TaskIds[0]].Task;
        changed.Objective += " (changed)";
        superseded.Construction!.Checkpoints[^1].PlanHash = PlanningConstruction.Hash(superseded.Plan!);
        var afterChange = PlanningRepairPatch.RequestContext(PlanningCompactConstruction.ImplementationRequest(superseded));
        Assert.Equal(command.Text, afterChange["revisionGuidance"]?.ToString());
        Assert.Null(afterChange["acceptedRevision"]);
        checkpoint.Reviews.Clear();
        var unreviewed = PlanningRepairPatch.RequestContext(PlanningCompactConstruction.ImplementationRequest(fieldEdit));
        Assert.Equal(command.Text, unreviewed["revisionGuidance"]?.ToString());
        Assert.Null(unreviewed["acceptedRevision"]);

        resumed.Construction!.RevisionGuidance = "Check an additional outstanding binding.";
        var additional = PlanningRepairPatch.RequestContext(PlanningCompactConstruction.ImplementationRequest(resumed));
        Assert.Equal(resumed.Construction.RevisionGuidance, additional["revisionGuidance"]?.ToString());
        Assert.Null(additional["acceptedRevision"]?["requestedChange"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepeatedImportedWorkCanRequestFreshGlobalReviewAfterItsScopedRepair(bool repairAgain)
    {
        var state = await ReviewedImportedStateAsync(repairAgain);
        state.Phase = PlanningCompactConstruction.ImplementationPurpose;
        var history = state.Construction!.Checkpoints;
        var hash = history[0].PlanHash;
        var context = PlanningCompactConstruction.ImplementationContext(state);
        var current = context["acceptedRevision"]!;
        Assert.True(current["reviewedReconstruction"]!.GetValue<bool>());
        Assert.Null(current["currentBlockId"]);
        Assert.Equal("result", current["items"]![0]!["task"]!.ToString());
        var request = PlanningCompactConstruction.ImplementationRequest(state);
        Assert.Contains("task:result", request.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        var offered = context["completionRequirementIds"];
        Assert.NotNull(offered);
        Assert.Equal(state.Construction.Requirements.Select(r => r.Id), offered.AsArray().Select(id => id!.ToString()));
        var transition = PlanningCompactConstruction.PrepareAcceptedTransition(state);
        Assert.NotNull(transition);
        Assert.Null(transition.Construction!.Compact!.CurrentBlockId);
        var candidate = PlanningCompactConstruction.PrepareSelectedClosure(transition)!.Construction!.Candidate!;
        Assert.True(candidate.Extension.Complete);
        Assert.False(candidate.BusinessReviewed);
        Assert.Equal(history[^1].PlanHash, candidate.Hash);
        Assert.Equal(state.ModelCalls, transition.ModelCalls);
        var intact = PlannerFixture.Clone(state);
        var alreadyIssued = PlannerFixture.Clone(state);
        alreadyIssued.RequestMeasurements!.Add(new() { Phase = PlanningConstruction.GlobalPurpose, Admission = "admitted", BaselineHash = history[^1].PlanHash });
        Assert.Null(PlanningCompactConstruction.PrepareAcceptedTransition(alreadyIssued));
        var review = Assert.Single(history[1].Reviews);
        review["candidateHash"] = hash;
        Assert.Null(PlanningCompactConstruction.ImplementationContext(state)["completionRequirementIds"]);
        history[^1].PlanHash = "an_earlier_baseline";
        Assert.Null(PlanningCompactConstruction.ImplementationContext(state)["acceptedRevision"]);
        intact.Request.Options["accepted_plan_source"]!["awaitScopedRevision"] = false;
        Assert.Null(PlanningCompactConstruction.ImplementationContext(intact)["completionRequirementIds"]);
        Assert.Null(state.ApprovedHash);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ImportedClaimCitesCurrentOwnersAfterReviewedReconstruction(bool repairAgain, bool ordinaryImport)
    {
        var state = await ReviewedImportedStateAsync(repairAgain, ordinaryImport);
        var block = PlanningCompactConstruction.CurrentBlock(state)!;
        var history = state.Construction!.Checkpoints;
        var last = history[^1];
        state.Construction.Compact!.CurrentStep = new()
        {
            Id = "review_repaired_and_unchanged", BlockId = block.Id, Kind = "close",
            Scope = "/root", BaseHash = last.PlanHash, DiscoveryComplete = true,
            Objective = "Review the repaired result alongside the retained independent producer.",
            RequirementIds = [.. block.RequirementIds], CloseScopes = [], CloseRequirementIds = [],
            DependencyTaskIds = ["result", "independent"], InputTaskIds = ["result", "independent"],
            Inputs = [new() { Kind = "output", Source = "result", Port = "value" }, new() { Kind = "present", Source = "independent" }]
        };

        Assert.Equal([1, last.Sequence], PlanningCompactConstruction.DependencyCompletionBasis(state).Select(c => c.Sequence));
        var restored = PlannerFixture.Clone(state);
        var badPort = PlannerFixture.Clone(restored);
        badPort.Construction!.Compact!.CurrentStep!.Inputs[0].Port = "absent";
        Assert.Empty(PlanningCompactConstruction.DependencyCompletionBasis(badPort));
        var prepared = PlanningCompactConstruction.PrepareSelectedClosure(restored);
        Assert.NotNull(prepared);
        var candidate = prepared.Construction!.Candidate!;
        Assert.Equal(last.PlanHash, candidate.Hash);
        Assert.True(HybridWorkflowPlanner.NeedsBusinessReview(prepared, candidate));
        Assert.Null(prepared.ApprovedHash);
        var runtime = new WorkflowPlanningRuntime(new WorkflowEngine { LLMClient = new CurrentPlanningFixture.LiteralModel() },
            (_, _) => Task.CompletedTask);
        prepared.Status = PlanningStatus.Generating;
        var planner = new HybridWorkflowPlanner();
        for (var turn = 0; turn < 3 && prepared.Construction!.Candidate is not null; turn++)
            prepared = await planner.AdvanceAsync(prepared, new() { ExpectedRevision = prepared.Revision }, runtime, PlannerFixture.Ct);
        var reopened = PlannerFixture.Clone(prepared);
        var closure = reopened.Construction!.Checkpoints[^1];
        Assert.Equal(last.PlanHash, closure.PlanHash);
        Assert.Equal("close", closure.Step!.Kind);
        var blocks = PlanningCompactConstruction.SelectionContext(reopened)["importedBaseline"]!["reviewedBlocks"]!.AsArray();
        Assert.Contains(blocks, item => item!["checkpoint"]!.GetValue<int>() == closure.Sequence &&
            item["reviewedProducerCount"]!.GetValue<int>() == 2);
        Assert.Contains("result", history[0].InvalidatedTaskIds);
        if (!ordinaryImport)
        {
            // Restart with the last producer followed by an unchanged reviewed
            // block. Only the staged workflow can automatically request review.
            var transition = Assert.IsType<PlanningSession>(PlanningCompactConstruction.PrepareAcceptedTransition(reopened));
            var global = PlanningCompactConstruction.PrepareSelectedClosure(transition)!.Construction!.Candidate!;
            Assert.True(global.Extension.Complete);
            Assert.False(global.BusinessReviewed);
            Assert.Equal(closure.PlanHash, global.Hash);
            Assert.Null(transition.ApprovedHash);
            Assert.All(reopened.Construction.Requirements, item => Assert.NotEqual("closed", item.Status));
            foreach (var defect in new[] { "withdrawn", "unreviewed", "wrong_hash", "wrong_block" })
            {
                var invalid = PlannerFixture.Clone(reopened);
                var chain = invalid.Construction!.Checkpoints;
                switch (defect)
                {
                    case "withdrawn": chain[^2].InvalidatedTaskIds.Add("result"); break;
                    case "unreviewed": chain[^1].Reviews.Clear(); break;
                    case "wrong_hash": chain[1].Reviews[0]["candidateHash"] = chain[0].PlanHash; break;
                    case "wrong_block": invalid.Construction.Compact!.Blocks!.Single().CompletionCheckpoint = 1; break;
                }
                Assert.Null(PlanningCompactConstruction.PrepareAcceptedTransition(invalid));
            }
        }
        if (ordinaryImport)
        {
            Assert.Null(PlanningCompactConstruction.ImplementationContext(state)["completionRequirementIds"]);
            var broken = PlannerFixture.Clone(state);
            broken.Construction!.Checkpoints[1].Reviews.Clear();
            Assert.Empty(PlanningCompactConstruction.DependencyCompletionBasis(broken));
        }

        var stale = PlannerFixture.Clone(state);
        stale.Construction!.Checkpoints[^1].InvalidatedTaskIds.Add("result");
        Assert.Empty(PlanningCompactConstruction.DependencyCompletionBasis(stale));
        last.Reviews.Clear();
        Assert.Empty(PlanningCompactConstruction.DependencyCompletionBasis(state));
    }

    private static async Task<PlanningSession> ReviewedImportedStateAsync(bool repairAgain, bool ordinaryImport = false)
    {
        var state = await StoppedAsync();
        var construction = state.Construction!;
        var block = Assert.Single(construction.Compact!.Blocks!);
        construction.Compact.Blocks!.Clear();
        construction.Compact.CurrentBlockId = null;
        // A new owner starts with no source-owner review requests.
        state.RequestMeasurements?.Clear();
        var baseline = PlanningConstruction.Clone(state.Plan!);
        var hash = PlanningConstruction.Hash(baseline);
        state.Request.Baseline = baseline;
        state.Request.Options["accepted_plan_source"] = new JsonObject { ["awaitScopedRevision"] = !ordinaryImport, ["baselineHash"] = hash };
        construction.Checkpoints = [new()
        {
            Sequence = 1, BaseHash = PlanningConstruction.Hash(null), PlanHash = hash,
            TaskIds = new TaskPlanSymbols(baseline).Tasks.Keys.ToList(), RequirementIds = [.. block.RequirementIds],
            Fragment = new() { ["transition"] = "accepted_plan_baseline" }
        }];
        foreach (var requirement in construction.Requirements) requirement.Status = "in_progress";
        var planner = new HybridWorkflowPlanner();
        var runtime = new WorkflowPlanningRuntime(new WorkflowEngine { LLMClient = new CurrentPlanningFixture.LiteralModel() },
            (_, _) => Task.CompletedTask);
        if (ordinaryImport)
        {
            var prior = new PlanningConstructionBlock { Id = "prior", Objective = "Review the independent producer.",
                RequirementIds = [.. block.RequirementIds], ExpectedResults = ["Reviewed retained output"] };
            construction.Compact.Blocks.Add(prior);
            construction.Compact.CurrentBlockId = prior.Id;
            construction.Compact.CurrentStep = new() { Id = "review_prior", BlockId = prior.Id, Kind = "close",
                Scope = "/root", BaseHash = hash, RequirementIds = [.. prior.RequirementIds], DiscoveryComplete = true,
                CloseScopes = [], CloseRequirementIds = [], DependencyTaskIds = ["independent"], InputTaskIds = ["independent"],
                Inputs = [new() { Kind = "present", Source = "independent" }] };
            state = Assert.IsType<PlanningSession>(PlanningCompactConstruction.PrepareSelectedClosure(state));
            state.Status = PlanningStatus.Generating;
            for (var turn = 0; turn < 3 && state.Construction!.Candidate is not null; turn++)
                state = await planner.AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
            var closure = state.Construction!.Checkpoints[1];
            Assert.Equal(hash, closure.PlanHash);
            Assert.NotNull(HybridWorkflowPlanner.RecordedCheckpointReview(state, closure));
            state.Status = PlanningStatus.Stopped;
        }
        state = await planner.AdvanceAsync(state, Reconstruct(state, Conditional()), runtime, PlannerFixture.Ct);
        for (var turn = 0; turn < 3 && state.Construction!.Candidate is not null; turn++)
            state = await planner.AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        if (repairAgain)
        {
            var firstHash = PlanningConstruction.Hash(state.Plan);
            state.RequestMeasurements!.Add(new() { Phase = PlanningConstruction.GlobalPurpose, Admission = "admitted", BaselineHash = firstHash });
            state.Status = PlanningStatus.Stopped;
            var replacement = Conditional();
            replacement.Condition!.Boolean = false;
            state = await planner.AdvanceAsync(state, Reconstruct(state, replacement), runtime, PlannerFixture.Ct);
            for (var turn = 0; turn < 3 && state.Construction!.Candidate is not null; turn++)
                state = await planner.AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
            Assert.NotEqual(firstHash, PlanningConstruction.Hash(state.Plan));
        }
        var history = state.Construction!.Checkpoints;
        Assert.Equal(2 + (repairAgain ? 1 : 0) + (ordinaryImport ? 1 : 0), history.Count);
        block.CompletionCheckpoint = null;
        state.Construction.Compact!.Blocks!.Add(block);
        state.Construction.Compact.CurrentBlockId = block.Id;
        return state;
    }

    [Fact]
    public async Task AReviewedReconstructionCanSupportAnOrdinaryClaimForItsOriginalBlock()
    {
        var state = await StoppedAsync();
        var original = Assert.Single(state.Construction!.Checkpoints);
        var compact = state.Construction.Compact!;
        var block = Assert.Single(compact.Blocks!);
        block.CompletionCheckpoint = null;
        compact.CurrentBlockId = block.Id;
        original.PlanHash = PlanningConstruction.Hash(state.Plan);
        var runtime = new WorkflowPlanningRuntime(new WorkflowEngine
        {
            LLMClient = new CurrentPlanningFixture.LiteralModel()
        }, (_, _) => Task.CompletedTask);
        var planner = new HybridWorkflowPlanner();
        state = await planner.AdvanceAsync(state, Reconstruct(state, Conditional()), runtime, PlannerFixture.Ct);
        for (var tick = 0; tick < 3 && state.Construction!.Candidate is not null; tick++)
            state = await planner.AdvanceAsync(PlannerFixture.Clone(state), new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);

        state = PlannerFixture.Clone(state);
        state.Phase = PlanningCompactConstruction.ImplementationPurpose;
        var history = state.Construction!.Checkpoints;
        Assert.Equal(2, history.Count);
        Assert.Contains("result", history[0].InvalidatedTaskIds);
        Assert.Same(history[1], Assert.Single(PlanningCompactConstruction.BusinessBlockCheckpoints(state)));
        Assert.Equal(block.Id, PlanningCompactConstruction.ImplementationContext(state)["acceptedRevision"]?["currentBlockId"]?.ToString());

        state.Construction.Compact!.CurrentStep = new()
        {
            BlockId = block.Id, Kind = "close", Scope = "/root", BaseHash = history[1].PlanHash,
            RequirementIds = block.RequirementIds, CloseScopes = [], DiscoveryComplete = true
        };
        var candidate = Assert.IsType<PlanningSession>(PlanningCompactConstruction.PrepareSelectedClosure(state)).Construction!.Candidate!;
        Assert.Equal(history[1].PlanHash, candidate.Hash);
        Assert.True(candidate.Extension.CompleteBlock);
        Assert.False(candidate.BusinessReviewed);

        var originalStep = history[0].Step!;
        originalStep.BlockId = "another-block";
        Assert.Empty(PlanningCompactConstruction.BusinessBlockCheckpoints(state));
        Assert.Null(PlanningCompactConstruction.PrepareSelectedClosure(state));
        originalStep.BlockId = block.Id;
        history[1].TaskIds.Add("independent");
        Assert.Empty(PlanningCompactConstruction.BusinessBlockCheckpoints(state));
        history[1].TaskIds.Remove("independent");
        history[1].Reviews.Clear();
        Assert.Empty(PlanningCompactConstruction.BusinessBlockCheckpoints(state));
    }

    [Fact]
    public async Task RejectsUnknownAndCollidingReplacementIdentitiesWithoutChangingAcceptedWork()
    {
        var state = await StoppedAsync();
        var original = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var runtime = new TestRuntime();
        var planner = new HybridWorkflowPlanner();
        var unknown = Conditional();
        unknown.Id = "missing";
        var duplicate = Conditional();
        duplicate.Body!.Tasks.Add(new() { Id = "independent", Kind = "value", Objective = "An unrelated identity" });

        await Assert.ThrowsAsync<PlanningConflictException>(() => planner.AdvanceAsync(state, Reconstruct(state, unknown), runtime, PlannerFixture.Ct));
        await Assert.ThrowsAsync<PlanningConflictException>(() => planner.AdvanceAsync(state, Reconstruct(state, duplicate), runtime, PlannerFixture.Ct));
        Assert.Equal(original, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        Assert.Empty(runtime.Calls);
        Assert.Empty(runtime.Checkpoints);
    }

    private static async Task<PlanningSession> StoppedAsync()
    {
        var state = await CurrentPlanningFixture.LiteralAsync("scoped-reconstruction", null, null, PlannerFixture.Ct);
        state.Status = PlanningStatus.Stopped;
        state.Construction!.Complete = false;
        state.Construction.OpenScopes = ["/root"];
        state.Plan!.Root.Tasks.Add(new()
        {
            Id = "independent", Kind = "value", Objective = "Retain independent work",
            Outputs = [new("retained", new() { Kind = "string", Text = "unchanged" })]
        });
        return state;
    }

    private static PlanningCommand Reconstruct(PlanningSession state, PlanTask replacement) => new()
    {
        Kind = "revise", ExpectedRevision = state.Revision, ArtifactHash = state.ComputeArtifactHash(),
        PreserveRequirements = true, Text = "Replace the selected task by explicit structured branches.",
        ReconstructedTasks = [replacement]
    };

    private static PlanTask Conditional() => new()
    {
        Id = "result", Kind = "conditional", Objective = "Return the required result",
        Condition = new() { Kind = "boolean", Boolean = true },
        Body = new() { Outputs = [new("value", new() { Kind = "number", Number = 42 })] },
        Otherwise = new() { Outputs = [new("value", new() { Kind = "number", Number = 42 })] }
    };
}
