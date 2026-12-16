using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Planning.Examples;
using static GnOuGo.Flow.Planning.Tests.BusinessReviewProtocolTests;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class RejectedCompletionClaimTests
{
    [Theory]
    [InlineData(true, "/tasks/enclosing/otherwise")]
    [InlineData(false, "/tasks/enclosing/otherwise")]
    [InlineData(true, "enclosing")]
    [InlineData(false, "enclosing")]
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(true, "compute")]
    public async Task RejectedNestedReturnWithdrawsOnlyTheUnchangedClaim(bool pending, string? citation)
    {
        var (state, runtime) = await Ready();
        const string body = "/tasks/enclosing/body";
        state.Requirements!.Outputs = [new() { Name = "total", Type = new() { Kind = "number" }, Required = true }];
        var construction = state.Construction!;
        var step = construction.Compact!.CurrentStep!;
        step.Kind = "conditional";
        step.CloseRequirementIds.Clear();
        var compute = Assert.Single(construction.Candidate!.Plan.Root.Tasks);
        construction.Candidate = PlanningConstruction.Apply(state, new()
        {
            Scope = "/root", CompleteBlock = false, RequirementIds = ["work"], ContinueInScope = body,
            Tasks = [new() { Id = "enclosing", Objective = "Compute a total on the alternate path.", Kind = "conditional",
                Condition = new() { Kind = "boolean", Boolean = true }, Body = new(), Otherwise = new() { Tasks = [compute] } }]
        });
        state = await Advance(state, runtime);
        construction = state.Construction!;
        var checkpoint = Assert.Single(construction.Checkpoints);
        if (!pending) checkpoint.Fragment["businessReviewPending"] = false;
        var baseline = PlanningConstruction.Hash(state.Plan);
        Assert.Equal(body, construction.Compact!.CurrentStep!.Scope);
        construction.Candidate = PlanningConstruction.Apply(state, new() { Scope = body, RequirementIds = ["work"], CompleteBlock = true });
        PlanningCompactConstruction.StageCommitments(state, null, construction.Candidate);
        var calls = state.ModelCalls;
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            return new() { Json = new JsonObject { ["decision"] = new JsonObject
            {
                ["verdict"] = "needs_change", ["reason"] = "The alternate total must reach the caller.",
                ["obligations"] = new JsonArray("work"),
                ["targets"] = citation is null ? new JsonArray("/root") : new JsonArray("/root", citation)
            } } };
        };
        state = Clone(await Advance(Clone(state), runtime));
        Assert.Equal(calls + 1, state.ModelCalls);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        Assert.Null(state.EditablePaths);
        Assert.Null(state.ApprovedHash);
        Assert.Single(state.Construction!.Checkpoints);
        var compact = state.Construction.Compact!;
        if (!pending || citation == "compute")
        {
            Assert.Empty(compact.RejectedSteps);
            return;
        }
        Assert.Null(state.Construction.Candidate);
        Assert.Equal(1, state.ReplanAttempts);
        Assert.Equal(body, compact.ReplacementScope);
        Assert.Equal("total", Assert.Single(Assert.Single(compact.RejectedSteps)["unboundRequiredReturns"]!.AsArray())!.ToString());
        var next = PlanningCompactConstruction.ImplementationRequest(state);
        Assert.Contains("alternate total must reach", next.Prompt);
        Assert.Null(next.StructuredOutputSchema!["properties"]!["rollback"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyAnExplicitlyPromisedUnboundResultPreventsLocalReviewAfterRestart(bool promised)
    {
        var (state, runtime) = await Ready();
        var construction = state.Construction!;
        state.Requirements!.Outputs = [new() { Name = "total", Type = new() { Kind = "number" }, Required = true }];
        construction.Compact!.Sources[2].Outputs = state.Requirements.Outputs;
        var step = construction.Compact.CurrentStep!;
        step.CloseRequirementIds.Clear();
        construction.Candidate!.Extension.CompleteBlock = false;
        construction.Candidate.Extension.ContinueInScope = "/root";
        state = await Advance(Clone(state), runtime);
        var hash = PlanningConstruction.Hash(state.Plan);
        var compact = state.Construction!.Compact!;
        compact.CurrentStep = new() { Kind = "close", Id = "claim", BlockId = compact.CurrentBlockId, Scope = "/root",
            BaseHash = hash, RequirementIds = ["work"], OutputNames = promised ? ["total"] : [], DiscoveryComplete = true };
        state.Construction.Candidate = PlanningConstruction.Apply(state, new() { Scope = "/root", RequirementIds = ["work"], CompleteBlock = true });
        var calls = state.ModelCalls;
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            return new() { Json = Report("ok") };
        };
        state = await Advance(Clone(state), runtime);
        Assert.Equal(calls + (promised ? 0 : 1), state.ModelCalls);
        Assert.Equal(hash, PlanningConstruction.Hash(state.Plan));
        if (!promised) return;
        Assert.Null(state.Construction!.Candidate);
        Assert.Null(state.Construction.Compact!.CurrentStep);
        Assert.Single(state.Construction.Checkpoints);
        Assert.Contains("total", Assert.Single(state.Construction.Compact.RejectedSteps)["reason"]!.ToString());
        Assert.Contains("total", PlanningCompactConstruction.ImplementationRequest(Clone(state)).Prompt);
        Assert.Null(state.ApprovedHash);
    }

    [Theory]
    [InlineData(true, true, true, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, true, true)]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false, true)]
    [InlineData(true, false, true, false, true)]
    [InlineData(true, true, false, false, true)]
    [InlineData(true, true, true, false, false, true)]
    public async Task RejectedRootClaimKeepsTheCitedPendingControlAndReturnsToImplementation(
        bool citeRoot, bool required, bool automaticCorrection, bool continued, bool rootOnly = false, bool citeOwner = false)
    {
        var (state, runtime) = await Ready();
        const string body = "/tasks/calculation/body";
        state.Requirements!.Outputs = [new() { Name = "total", Type = new() { Kind = "number" }, Required = required }];
        var construction = state.Construction!;
        var step = construction.Compact!.CurrentStep!;
        step.Kind = "sequence";
        step.CloseRequirementIds.Clear();
        var compute = Assert.Single(construction.Candidate!.Plan.Root.Tasks);
        construction.Candidate = PlanningConstruction.Apply(state, new()
        {
            Scope = "/root", CompleteBlock = false, RequirementIds = ["work"], ContinueInScope = "/root",
            Tasks = [new() { Id = "calculation", Kind = "sequence", Objective = "Calculate the total.",
                Body = new() { Tasks = [compute], Outputs = [new("total", new() { Kind = "output", Source = "compute", Port = "result" })] } }]
        });
        state = await Advance(state, runtime);
        construction = state.Construction!;
        var compact = construction.Compact!;
        var baseline = PlanningConstruction.Hash(state.Plan);
        if (continued)
            Assert.Equal("sequence", compact.CurrentStep!.Kind);
        else
            compact.CurrentStep = new() { Id = "claim", Kind = "close", BlockId = compact.CurrentBlockId, Scope = "/root",
                Objective = "Deliver the calculated result.", BaseHash = baseline, RequirementIds = ["work"], DiscoveryComplete = true };
        construction.Candidate = PlanningConstruction.Apply(state, new() { Scope = "/root", RequirementIds = ["work"], CompleteBlock = true });
        PlanningCompactConstruction.StageCommitments(state, null, construction.Candidate);
        state.Request.Options["automatic_correction"] = automaticCorrection;
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            return new() { Json = new JsonObject { ["decision"] = new JsonObject
            {
                ["verdict"] = "needs_change", ["reason"] = "The exported total needs checking and delivery to the caller.",
                ["obligations"] = new JsonArray("work"), ["targets"] = rootOnly ? new JsonArray("/root") :
                    citeRoot ? new JsonArray(citeOwner ? "calculation" : body, "/root") : new JsonArray(body)
            } } };
        };
        var beforeReview = state.ModelCalls;
        state = Clone(await Advance(Clone(state), runtime));
        Assert.Equal(beforeReview + 1, state.ModelCalls);
        Assert.Single(state.Construction!.Checkpoints);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        Assert.Empty(state.Plan!.Root.Outputs);
        Assert.Null(state.EditablePaths);
        Assert.Null(state.ApprovedHash);
        compact = state.Construction!.Compact!;
        if (!citeRoot || !required || !automaticCorrection)
        {
            Assert.NotNull(state.Construction.Candidate);
            Assert.Null(state.Construction.Candidate.AuthorizedPaths);
            Assert.Empty(compact.RejectedSteps);
            return;
        }
        Assert.Null(state.Construction.Candidate);
        Assert.Equal("/root", compact.ReplacementScope);
        Assert.Equal(["work"], compact.ReplacementRequirements);
        var entry = Assert.Single(compact.RejectedSteps);
        Assert.Equal("total", Assert.Single(entry["unboundRequiredReturns"]!.AsArray())!.ToString());
        Assert.NotNull(entry["reviews"]!.AsArray().Last()!["defectWitness"]);
        Assert.Equal(1, state.ReplanAttempts);
        var next = PlanningCompactConstruction.ImplementationRequest(Clone(state));
        Assert.Contains("exported total needs checking", next.Prompt);
        Assert.Null(next.StructuredOutputSchema!["properties"]!["rollback"]);
        var stale = Clone(state);
        stale.Construction!.Compact!.Sources[1].Version = "changed";
        Assert.DoesNotContain("exported total needs checking", PlanningCompactConstruction.ImplementationRequest(stale).Prompt);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public async Task RejectedNestedClaimReturnsToImplementationWhenBothOpenBoundariesAreCited(
        bool citeRoot, bool required, bool automaticCorrection)
    {
        var (state, runtime) = await Ready();
        const string body = "/tasks/enclosing/body";
        var construction = state.Construction!;
        var compact = construction.Compact!;
        state.Requirements!.Outputs = [new() { Name = "total", Type = new() { Kind = "number" }, Required = required }];
        var compute = Assert.Single(construction.Candidate!.Plan.Root.Tasks);
        state.Plan!.Root.Tasks.Add(new() { Id = "enclosing", Objective = "Compute the requested result.", Kind = "sequence", Body = new() });
        construction.OpenScopes = ["/root", body];
        compact.CurrentStep!.Scope = body;
        compact.CurrentStep.BaseHash = PlanningConstruction.Hash(state.Plan);
        compact.CurrentStep.CloseRequirementIds.Clear();
        construction.Candidate = PlanningConstruction.Apply(state, new() { Scope = body, Tasks = [compute],
            RequirementIds = ["work"], CompleteBlock = false, ContinueInScope = body });
        state = await Advance(state, runtime);
        construction = state.Construction!;
        compact = construction.Compact!;
        Assert.Null(construction.Candidate);
        var baseline = PlanningConstruction.Hash(state.Plan);
        compact.CurrentStep = new() { Id = "claim", Kind = "close", BlockId = compact.CurrentBlockId, Scope = body,
            Objective = "Return the computed total.", BaseHash = baseline, RequirementIds = ["work"],
            InputTaskIds = ["compute"], DependencyTaskIds = ["compute"], DiscoveryComplete = true };
        construction.Candidate = PlanningConstruction.Apply(state, new() { Scope = body, RequirementIds = ["work"], CompleteBlock = true });
        PlanningCompactConstruction.StageCommitments(state, null, construction.Candidate);
        state.Request.Options["automatic_correction"] = automaticCorrection;
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            return new() { Json = new JsonObject { ["decision"] = new JsonObject
            {
                ["verdict"] = "needs_change", ["reason"] = "The enclosing sequence and caller do not export the computed total.",
                ["obligations"] = new JsonArray("work"), ["targets"] = citeRoot ? new JsonArray(body, "/root") : new JsonArray(body)
            } } };
        };
        state = await Advance(Clone(state), runtime);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        Assert.Empty(state.Plan!.Root.Outputs);
        compact = state.Construction!.Compact!;
        if (citeRoot && required && automaticCorrection)
        {
            Assert.Null(state.Construction.Candidate);
            Assert.Equal(body, compact.ReplacementScope);
            Assert.Equal(["work"], compact.ReplacementRequirements);
            var entry = Assert.Single(compact.RejectedSteps);
            Assert.Equal("total", Assert.Single(entry["unboundRequiredReturns"]!.AsArray())!.ToString());
            Assert.NotNull(entry["reviews"]!.AsArray().Last()!["defectWitness"]);
            Assert.Null(state.EditablePaths);
            Assert.Equal(1, state.ReplanAttempts);
        }
        else
        {
            Assert.NotNull(state.Construction.Candidate);
            Assert.Empty(compact.RejectedSteps);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LocalClaimCanBeWithdrawnToCheckAnAcceptedResult(bool consumesResult)
    {
        var (state, runtime) = await WithdrawClaim();
        var con = state.Construction!;
        var baseline = PlanningConstruction.Hash(state.Plan);
        con.Compact!.CurrentStep = new() { Id = "guard", Kind = "value", Scope = "/root", BlockId = con.Compact.CurrentBlockId,
            Objective = "Check the result before returning it.", RequirementIds = ["work"], BaseHash = baseline, DiscoveryComplete = true,
            InputTaskIds = ["compute"], Inputs = [new() { Kind = "output", Source = "compute", Port = "result" }] };
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningConstruction.DraftPurpose, purpose);
            TaskValue amount = new() { Kind = "output", Source = "compute", Port = "result" };
            var ext = new PlanningConstructionExtension { Scope = "/root", RequirementIds = ["work"], CompleteBlock = true,
                Tasks = [new() { Id = "checked", Kind = "value", Objective = "Retain the validated result.",
                    Requires = consumesResult ? new() { Kind = "predicate", Predicate = "equal", Items = [amount,
                        new() { Kind = "arithmetic", Text = "multiply", Items = [new() { Kind = "input", Source = "x" }, new() { Kind = "number", Number = 2 }] }] }
                        : new() { Kind = "boolean", Boolean = true },
                    Outputs = [new("result", amount)] }] };
            var response = new JsonObject { ["baseHash"] = baseline, ["extension"] = JsonSerializer.SerializeToNode(ext, PlanningJsonContext.Default.PlanningConstructionExtension) };
            var schema = request.StructuredOutputSchema!.AsObject();
            return new() { Json = PlanningCorpus.Transport(response, schema, schema) };
        };
        state = await Advance(state, runtime);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        if (!consumesResult)
        {
            Assert.Contains(state.Diagnostics, d => d.Code == "CONSTRUCTION_DEFECT_UNCHANGED");
            return;
        }
        Assert.Empty(state.Diagnostics);
        Assert.False(state.Construction!.Candidate!.BusinessReviewed);
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            return new() { Json = Report("ok") };
        };
        state = await Advance(state, runtime);
        Assert.Null(state.Construction!.Candidate);
        Assert.Equal(["compute", "checked"], state.Plan!.Root.Tasks.Select(task => task.Id));
    }

    [Fact]
    public async Task ReplacementSelectionCanInvalidateTheCitedPendingProducerBeforeItsConsumer()
    {
        var (state, runtime) = await WithdrawClaim();
        var baseline = PlanningConstruction.Hash(state.Plan);
        var explicitRevision = Clone(state);
        explicitRevision.EditablePaths = ["/tasks/compute/outputs/result"];
        Assert.Null(PlanningCompactConstruction.ImplementationRequest(explicitRevision).StructuredOutputSchema!["properties"]!["rollback"]);
        var changedSource = Clone(state);
        changedSource.Construction!.Compact!.Sources[1].Version = "changed";
        Assert.Null(PlanningCompactConstruction.ImplementationRequest(changedSource).StructuredOutputSchema!["properties"]!["rollback"]);
        var rollback = new JsonObject { ["taskId"] = "compute", ["reason"] = "An earlier producer is needed before the cited calculation." };
        Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.RollbackReplacement(changedSource, rollback));
        Assert.Equal(baseline, PlanningConstruction.Hash(changedSource.Plan));
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningCompactConstruction.ImplementationPurpose, purpose);
            var schema = request.StructuredOutputSchema!.AsObject();
            Assert.NotNull(schema["properties"]!["rollback"]);
            var context = JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!;
            var impact = Assert.Single(context["reselection"]!["rollbackImpact"]!.AsArray());
            Assert.Equal("compute", impact!["taskId"]!.ToString());
            Assert.Equal("compute", Assert.Single(impact["rebuildTaskIds"]!.AsArray())!.ToString());
            var answer = new JsonObject { ["baseHash"] = baseline, ["rollback"] = rollback.DeepClone() };
            return new() { Json = PlanningCorpus.Transport(answer, schema, schema) };
        };
        state = await Advance(Clone(state), runtime);
        var construction = state.Construction!;
        Assert.Empty(state.Diagnostics);
        Assert.Empty(state.Plan!.Root.Tasks);
        Assert.Equal("compute", Assert.Single(construction.RebuildTasks).Id);
        Assert.Equal(baseline, Assert.Single(construction.Invalidations).BeforeHash);
        Assert.False(construction.Complete);
        Assert.Contains(construction.Compact!.RejectedSteps, rejection => rejection["reviews"]!.AsArray()
            .Any(row => row!["outcome"]?.ToString() == "needs_change"));
        Assert.Contains(PlanningConstruction.RebuildFindings(state, state.Plan, complete: true),
            finding => finding.Code == "CONSTRUCTION_REBUILD_REMAINING");
    }

    private static async Task<(PlanningSession, TestRuntime)> WithdrawClaim()
    {
        var (state, runtime) = await Ready();
        var con = state.Construction!;
        con.Compact!.CurrentStep!.CloseRequirementIds.Clear();
        con.Candidate!.Extension.CompleteBlock = false;
        con.Candidate.Extension.ContinueInScope = "/root";
        state = await Advance(state, runtime);
        con = state.Construction!;
        var baseline = PlanningConstruction.Hash(state.Plan);
        con.Compact!.CurrentStep = new() { Id = "claim", BlockId = con.Compact.CurrentBlockId, Kind = "sequence",
            Scope = "/root", Objective = "Finish the result.", RequirementIds = ["work"], BaseHash = baseline, DiscoveryComplete = true };
        con.Candidate = PlanningConstruction.Apply(state, new() { Scope = "/root", RequirementIds = ["work"], CompleteBlock = true });
        PlanningCompactConstruction.StageCommitments(state, null, con.Candidate);
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            return new() { Json = new JsonObject { ["decision"] = new JsonObject { ["verdict"] = "needs_change",
                ["reason"] = "Check the computed result before using it.", ["obligations"] = new JsonArray("work"), ["targets"] = new JsonArray("compute") } } };
        };
        state = await Advance(state, runtime);
        Assert.NotEmpty(state.Construction!.Candidate!.AuthorizedPaths!);
        Assert.True(HybridWorkflowPlanner.CanWithdrawRejectedClaim(state));
        var explicitRevision = Clone(state);
        explicitRevision.EditablePaths = explicitRevision.Construction!.Candidate!.AuthorizedPaths;
        Assert.False(HybridWorkflowPlanner.CanWithdrawRejectedClaim(explicitRevision));
        var changedCandidate = Clone(state);
        changedCandidate.Construction!.Candidate!.Plan.Root.Tasks[0].Objective = "Changed implementation.";
        Assert.False(HybridWorkflowPlanner.CanWithdrawRejectedClaim(changedCandidate));
        var workflowClosure = Clone(state);
        workflowClosure.Construction!.Candidate!.Extension.Complete = true;
        Assert.False(HybridWorkflowPlanner.CanWithdrawRejectedClaim(workflowClosure));
        Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.Reselect(Clone(state),
            new PlanningConstructionReselection { Reason = "Keep the claim pending.", Disposition = "suspend",
                Prerequisite = new() { Need = "Another producer.", ExpectedType = new() { Kind = "number" } } }));
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal("replan", purpose);
            var schema = request.StructuredOutputSchema!.AsObject();
            var property = schema["properties"]!["reselectStep"]!.ToJsonString();
            Assert.Contains("\"abandon\"", property);
            Assert.DoesNotContain("\"suspend\"", property);
            var answer = new JsonObject { ["reselectStep"] = new JsonObject { ["reason"] = "The check must run after its producer.",
                ["disposition"] = "abandon", ["prerequisite"] = null } };
            return new() { Json = PlanningCorpus.Transport(answer, schema, schema) };
        };
        state = await Advance(Clone(state), runtime);
        con = state.Construction!;
        Assert.Empty(state.Diagnostics);
        Assert.Null(con.Candidate);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        Assert.Equal(["work"], con.Compact!.ReplacementRequirements);
        Assert.Equal("/root", con.Compact.ReplacementScope);
        Assert.NotNull(Assert.Single(con.Compact.RejectedSteps)["reviews"]!.AsArray().Single(row => row!["outcome"]?.ToString() == "needs_change")!["defectWitness"]);
        return (state, runtime);
    }
}
