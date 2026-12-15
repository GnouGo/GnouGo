using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class SameBlockBoundaryTransitionTests
{
    [Fact]
    public void ContinuingDraftCannotDeclareDeferredExportsOrBindAWaitingConsumer()
    {
        var extension = PlanningSchemas.Object(("continueInScope", PlanningSchemas.Nullable(PlanningSchemas.String())),
            ("boundaryTransitions", PlanningSchemas.Nullable(PlanningSchemas.Array(PlanningSchemas.String()))),
            ("continuationBinding", PlanningSchemas.Nullable(PlanningSchemas.String())));
        var schema = PlanningSchemas.Object(("extension", PlanningSchemas.Nullable(extension)));
        PlanningCompactConstruction.ProjectIssuedBlockContinuation(schema);

        var cursor = new JsonObject { ["continueInScope"] = "/root" };
        var response = new JsonObject { ["extension"] = cursor };
        Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(response, schema));
        cursor["boundaryTransitions"] = new JsonArray();
        Assert.NotEmpty(PlanningContractValidation.ValidateInstanceFindings(response, schema));
        cursor.Remove("boundaryTransitions");
        cursor["continuationBinding"] = "producer";
        Assert.NotEmpty(PlanningContractValidation.ValidateInstanceFindings(response, schema));

        cursor["continueInScope"] = null;
        cursor["boundaryTransitions"] = new JsonArray("result");
        Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(response, schema));
    }

    [Theory]
    [InlineData("current")]
    [InlineData("foreign_producer")]
    [InlineData("undeclared_output")]
    public async Task StandaloneExportUsesAnAcceptedResultAndKeepsTheBusinessBlockOpen(string variant)
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        var construction = state.Construction!;
        var compact = construction.Compact!;
        var step = compact.CurrentStep!;
        var initial = construction.Candidate!.Extension;
        var producer = Assert.Single(initial.Tasks);
        var port = Assert.Single(producer.Outputs).Name;
        state.Requirements!.Outputs = [new() { Name = "doubled", Type = new() { Kind = "number" } }];
        step.CloseRequirementIds.Clear();
        initial.CompleteBlock = false;
        construction.Candidate = PlanningConstruction.Apply(state, initial);
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        construction = state.Construction!;
        compact = construction.Compact!;
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
        compact.CurrentStep = step;
        var source = variant == "foreign_producer" ? "outside" : producer.Id;
        var name = variant == "undeclared_output" ? "other" : "doubled";
        var export = new PlanningConstructionExtension { CompleteBlock = false, RequirementIds = ["work"],
            BoundaryTransitions = [new() { Scope = "/root", RequirementIds = ["work"], Outputs =
                [new(name, new() { Kind = "output", Source = source, Port = port })] }] };
        if (variant == "foreign_producer")
        {
            Assert.Throws<PlanningResponseException>(() => PlanningConstruction.Apply(state, export));
            return;
        }
        construction.Candidate = PlanningConstruction.Apply(state, export);
        if (variant == "undeclared_output")
        {
            Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ValidateExtension(state, construction.Candidate));
            return;
        }
        PlanningCompactConstruction.ValidateExtension(state, construction.Candidate);
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        state = await BusinessReviewProtocolTests.Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        var result = Assert.Single(state.Plan!.Root.Outputs);
        Assert.Equal(("doubled", producer.Id, port), (result.Name, result.Value.Source, result.Value.Port));
        Assert.Equal(step.BlockId, state.Construction!.Compact!.CurrentBlockId);
        Assert.DoesNotContain(state.Construction.Requirements, requirement => requirement.Status == "closed");
        Assert.Empty(runtime.Calls);
    }

    [Fact]
    public async Task ExactAcceptedExportsCloseNestedBoundariesWithoutCompletingBusinessBlock()
    {
        var (state, runtime) = await AcceptedExports();
        var block = state.Construction!.Compact!.CurrentBlockId;
        state = await BusinessReviewProtocolTests.Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Contains(runtime.Checkpoints, saved => saved.Construction!.Checkpoints.Count == 2);
        Assert.Equal(["/root"], state.Construction!.OpenScopes);
        Assert.Equal(block, state.Construction.Compact!.CurrentBlockId);
        Assert.Empty(runtime.Calls);
        Assert.Equal(3, state.Construction.Checkpoints.Count);
        Assert.All(state.Construction.Checkpoints, checkpoint => Assert.True(checkpoint.Fragment["businessReviewPending"]!.GetValue<bool>()));
        Assert.All(state.Construction.Requirements, requirement => Assert.NotEqual("closed", requirement.Status));
        var consumer = new PlanningConstructionStep { Scope = "/root", Inputs = [new() { Kind = "output", Source = "outer", Port = "result" }] };
        Assert.Single(PlanningCompactConstruction.ImportedInterfaces(state, consumer));
    }

    [Theory]
    [InlineData("different_block")]
    [InlineData("changed_baseline")]
    [InlineData("invalidated")]
    [InlineData("waiting_consumer")]
    [InlineData("changed_claim")]
    public async Task UnreviewedBoundaryClaimCannotEscapeItsExactAuthority(string change)
    {
        var (state, _) = await AcceptedExports(waiting: change == "waiting_consumer");
        switch (change)
        {
            case "different_block": state.Construction!.Checkpoints[0].Step!.BlockId = "other"; break;
            case "changed_baseline": state.Plan!.Root.Tasks.Add(new() { Id = "unrelated", Kind = "value", Objective = "Unrelated accepted contribution",
                Outputs = [new("number", new() { Kind = "number", Number = 1 })] }); break;
            case "invalidated": state.Construction!.Checkpoints[0].InvalidatedTaskIds.Add("number"); break;
            case "changed_claim": state.Construction!.Checkpoints[0].Step!.BoundaryTransitions![0].CloseScope = false; break;
        }
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        Assert.Null(PlanningCompactConstruction.PrepareAcceptedTransition(state));
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Theory]
    [InlineData("review")]
    [InlineData("technical")]
    [InlineData("archived_review")]
    [InlineData("foreign_port")]
    [InlineData("invalidated")]
    [InlineData("wrong_type")]
    [InlineData("unselected")]
    public async Task ImportedSequenceCanForwardSelectedResultsThroughItsParents(string variant)
    {
        var (state, runtime) = await AcceptedExports();
        var con = state.Construction!;
        var imported = Assert.Single(con.Checkpoints);
        imported.Step = null;
        imported.Fragment = new() { ["transition"] = "accepted_plan_baseline" };
        imported.TaskIds.AddRange(["inner", "outer"]);
        if (variant == "invalidated") imported.InvalidatedTaskIds.Add("number");
        const string leaf = "/tasks/inner/body";
        const string parent = "/tasks/outer/body";
        state.Requirements!.Outputs = [new() { Name = "total", Type = new() { Kind = variant == "wrong_type" ? "string" : "number" } }];
        var source = new TaskValue { Kind = "output", Source = "number", Port = "result" };
        var compact = con.Compact!;
        compact.CurrentStep = new() { Id = "bind", Kind = "value", BlockId = compact.CurrentBlockId, Scope = leaf,
            RequirementIds = ["work"], BaseHash = PlanningConstruction.Hash(state.Plan), DiscoveryComplete = true,
            InputTaskIds = ["number"], DependencyTaskIds = ["number"],
            Inputs = [new() { Kind = "output", Source = "number", Port = variant == "unselected" ? "other" : "result" }] };
        var ext = new PlanningConstructionExtension { Scope = leaf, RequirementIds = ["work"], CompleteBlock = variant != "technical",
            BoundaryTransitions = [
                new() { Scope = leaf, RequirementIds = ["work"], CloseScope = true, Outputs = [new("subtotal", source)] },
                new() { Scope = parent, RequirementIds = ["work"], CloseScope = true, Outputs = [
                    new("value", new() { Kind = "output", Source = "inner", Port = variant == "foreign_port" ? "other" : "subtotal" })] },
                new() { Scope = "/root", RequirementIds = ["work"], Outputs = [new("total", new() { Kind = "output", Source = "outer", Port = "value" })] }
            ] };
        if (variant is "foreign_port" or "invalidated" or "unselected")
        {
            Assert.Throws<PlanningResponseException>(() => PlanningConstruction.Apply(state, ext));
            return;
        }
        con.Candidate = PlanningConstruction.Apply(state, ext);
        Assert.Empty(ext.Outputs);
        Assert.Equal(3, ext.BoundaryTransitions.Count);
        Assert.Equal([leaf], con.Candidate.Extension.CloseScopes);
        Assert.Equal("subtotal", Assert.Single(con.Candidate.Extension.Outputs).Name);
        if (variant == "wrong_type")
        {
            Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ValidateExtension(state, con.Candidate));
            return;
        }
        PlanningCompactConstruction.ValidateExtension(state, con.Candidate);
        var (context, request) = HybridWorkflowPlanner.CreateConstructionReviewRequest(PlannerFixture.Clone(state), global: false);
        Assert.Empty(context["publicOutputs"]!.AsArray());
        var transitions = context["claims"]!["validatedBoundaryTransitions"]!.AsArray();
        Assert.Equal([parent, "/root"], transitions.Select(transition => transition!["scope"]!.ToString()));
        Assert.Equal("total", transitions[1]!["outputs"]![0]!["name"]!.ToString());
        Assert.Equal(leaf, Assert.Single(context["claims"]!["candidateClosedScopes"]!.AsArray())!.ToString());
        Assert.Contains("before those transitions", request.Prompt);
        var stale = PlannerFixture.Clone(state);
        stale.Construction!.Compact!.CurrentStep!.BoundaryTransitions![^1].CloseScope = true;
        Assert.Null(PlanningBusinessProjection.Build(stale, global: false)["claims"]!["validatedBoundaryTransitions"]);
        if (variant == "archived_review")
        {
            state = await ReconsiderArchivedBoundaryReview(state, runtime);
        }
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            return new() { Json = BusinessReviewProtocolTests.Report("ok") };
        };
        for (var index = 0; index < 12 && state.Plan!.Root.Outputs.Count == 0; index++)
        {
            state = await BusinessReviewProtocolTests.Advance(PlannerFixture.Clone(state), runtime);
            Assert.Empty(state.Diagnostics);
        }
        var result = Assert.Single(state.Plan!.Root.Outputs);
        Assert.Equal(("total", "outer", "value"), (result.Name, result.Value.Source, result.Value.Port));
        Assert.Equal(["/root"], state.Construction!.OpenScopes);
        Assert.Equal(variant switch { "technical" => 0, "archived_review" => 2, _ => 1 }, runtime.Calls.Count);
        if (variant == "technical") return;
        var rebound = PlannerFixture.Clone(state);
        JsonArray ReviewedBlocks() => PlanningCompactConstruction.SelectionContext(rebound)["importedBaseline"]!["reviewedBlocks"]!.AsArray();
        var completion = Assert.Single(ReviewedBlocks())!;
        Assert.Equal("total", Assert.Single(completion["boundPublicOutputs"]!.AsArray())!.ToString());
        Assert.False(completion["executionObserved"]!.GetValue<bool>());
        rebound.Plan!.Root.Outputs[0] = new("total", new() { Kind = "number", Number = 7 });
        Assert.Empty(ReviewedBlocks());
    }

    private static async Task<PlanningSession> ReconsiderArchivedBoundaryReview(PlanningSession state, TestRuntime runtime)
    {
        runtime.Respond = (_, _) => new() { Json = new JsonObject { ["decision"] = new JsonObject
        {
            ["verdict"] = "needs_change", ["reason"] = "The caller needs the total from the outer sequence.",
            ["obligations"] = new JsonArray("work"), ["targets"] = new JsonArray("/root")
        } } };
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        var candidate = state.Construction!.Candidate!;
        var review = candidate.Reviews.Last(row => row["outcome"]?.ToString() == "needs_change");
        state.Status = PlanningStatus.Stopped;
        var command = new PlanningCommand { Kind = "revise", ExpectedRevision = state.Revision, ArtifactHash = state.ComputeArtifactHash(),
            RequestId = review["requestId"]!.ToString(), PreserveRequirements = true, Text = "Trace the typed return to its declared destination." };
        var planner = new HybridWorkflowPlanner();
        var ct = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<PlanningConflictException>(() => planner.AdvanceAsync(state, command, runtime, ct));
        // The archived reviewer saw export names without compiler-checked scopes.
        review["context"]!["claims"]!.AsObject().Remove("validatedBoundaryTransitions");
        var archivedId = command.RequestId;
        command.RequestId = "different-request";
        await Assert.ThrowsAsync<PlanningConflictException>(() => planner.AdvanceAsync(state, command, runtime, ct));
        command.RequestId = archivedId;
        var next = await planner.AdvanceAsync(PlannerFixture.Clone(state), command, runtime, ct);
        Assert.Equal(candidate.Hash, next.Construction!.Candidate!.Hash);
        Assert.Equal(PlanningConstruction.Hash(state.Plan), PlanningConstruction.Hash(next.Plan));
        Assert.Null(next.PendingCall);
        Assert.Null(next.ApprovedHash);
        Assert.Single(runtime.Calls);
        Assert.Contains(next.Construction.Candidate.Reviews, row => row["requestId"]?.ToString() == archivedId);
        return next;
    }

    private static async Task<(PlanningSession, TestRuntime)> AcceptedExports(bool waiting = false)
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        state.Construction!.Candidate = null;
        state.Plan!.Root.Tasks = [new() { Id = "outer", Kind = "sequence", Objective = "Retain the requested ordered work", Body = new()
            { Tasks = [new() { Id = "inner", Kind = "sequence", Objective = "Retain the requested nested computation", Body = new() }] } }];
        state.Construction.OpenScopes = ["/root", "/tasks/outer/body", "/tasks/inner/body"];
        var compact = state.Construction.Compact!;
        compact.CurrentStep!.Scope = "/tasks/inner/body"; compact.CurrentStep.BaseHash = PlanningConstruction.Hash(state.Plan);
        if (waiting)
        {
            state.Diagnostics = [new("CONSTRUCTION_TENTATIVE_SELECTION", "/step", "The waiting consumer still needs its exact input")];
            PlanningCompactConstruction.Reselect(state, new PlanningConstructionReselection { Reason = "Obtain the exact input", Disposition = "suspend",
                Prerequisite = new() { Need = "The exact numeric input", ExpectedType = new() { Kind = "number" }, EvidenceAddresses = ["requirement:work"] } });
            compact.ReplacementScope = null; compact.ReplacementRequirements = null;
            compact.CurrentStep = new() { Id = "independent", BlockId = compact.CurrentBlockId, Kind = "value", Scope = "/tasks/inner/body",
                RequirementIds = ["work"], BaseHash = PlanningConstruction.Hash(state.Plan), DiscoveryComplete = true };
        }
        state.Construction.Candidate = PlanningConstruction.Apply(state, new() { Scope = "/tasks/inner/body", RequirementIds = ["work"], CompleteBlock = false,
            Tasks = [new() { Id = "number", Kind = "value", Objective = "Compute the exact original numeric result", Outputs = [new("result", new() { Kind = "number", Number = 7 })] }],
            BoundaryTransitions = [new() { Scope = "/tasks/inner/body", RequirementIds = ["work"], CloseScope = true,
                Outputs = [new("result", new() { Kind = "output", Source = "number", Port = "result" })] },
                new() { Scope = "/tasks/outer/body", RequirementIds = ["work"], CloseScope = true,
                Outputs = [new("result", new() { Kind = "output", Source = "inner", Port = "result" })] }] });
        PlanningCompactConstruction.ValidateExtension(state, state.Construction.Candidate);
        state.Diagnostics.Clear();
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        Assert.Empty(state.Diagnostics); Assert.Empty(runtime.Calls);
        return (state, runtime);
    }
}
