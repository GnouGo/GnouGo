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

        var prepared = await planner.AdvanceAsync(state, Reconstruct(state, Conditional()), runtime, PlannerFixture.Ct);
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
