using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Planning.Examples;
using static GnOuGo.Flow.Planning.Tests.BusinessReviewProtocolTests;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class TentativeReturnTests
{
    private static async Task<(PlanningSession, TestRuntime)> AcceptedProducer()
    {
        var (state, runtime) = await Ready();
        var construction = state.Construction!;
        construction.Compact!.CurrentStep!.CloseRequirementIds.Clear();
        construction.Candidate!.Extension.CompleteBlock = false;
        construction.Candidate.Extension.ContinueInScope = "/root";
        state = await Advance(state, runtime);
        Assert.Single(state.Construction!.Checkpoints);
        return (state, runtime);
    }

    [Fact]
    public async Task RejectedTentativeBranchCanBeAbandonedWithoutEditingAnAcceptedProducer()
    {
        var (state, runtime) = await AcceptedProducer();
        var construction = state.Construction!;
        var baseline = PlanningConstruction.Hash(state.Plan);
        state.Requirements!.Outputs = [new() { Name = "total", Type = new() { Kind = "number" }, Required = true }];
        construction.Compact!.CurrentStep = new() { Id = "route", BlockId = construction.Compact.CurrentBlockId, Kind = "conditional",
            Scope = "/root", Objective = "Return the computed total.", RequirementIds = ["work"], BaseHash = baseline, DiscoveryComplete = true };
        construction.Candidate = PlanningConstruction.Apply(state, new()
        {
            Scope = "/root", RequirementIds = ["work"], CompleteBlock = true,
            Tasks = [new() { Id = "route", Kind = "conditional", Objective = "Produce the total.",
                Condition = new() { Kind = "boolean", Boolean = true },
                Body = new() { Outputs = [new("amount", new() { Kind = "number", Number = 1 })] },
                Otherwise = new() { Outputs = [new("amount", new() { Kind = "number", Number = 0 })] } }]
        });
        PlanningCompactConstruction.StageCommitments(state, null, construction.Candidate);
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            return new() { Json = new JsonObject { ["decision"] = new JsonObject { ["verdict"] = "needs_change",
                ["reason"] = "Connect the actual computed total to the caller in both branches.",
                ["obligations"] = new JsonArray("work"), ["targets"] = new JsonArray("/root", "route", "/tasks/route/otherwise") } } };
        };
        state = Clone(await Advance(state, runtime));
        Assert.NotEmpty(state.Construction!.Candidate!.AuthorizedPaths!);
        var edits = Clone(state);
        edits.EditablePaths = edits.Construction!.Candidate!.AuthorizedPaths;
        Assert.False(HybridWorkflowPlanner.CanWithdrawRejectedClaim(edits));
        var stale = Clone(state);
        stale.Construction!.Candidate!.Plan.Root.Tasks.Last().Objective = "Unreviewed change.";
        Assert.False(HybridWorkflowPlanner.CanWithdrawRejectedClaim(stale));
        var accepted = Clone(state);
        accepted.Construction!.Candidate!.AuthorizedPaths!.Add("/tasks/compute/outputs/result");
        Assert.False(HybridWorkflowPlanner.CanWithdrawRejectedClaim(accepted));
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal("replan", purpose);
            var schema = request.StructuredOutputSchema!.AsObject();
            var property = schema["properties"]!["reselectStep"]!.ToJsonString();
            Assert.Contains("\"abandon\"", property);
            Assert.DoesNotContain("\"suspend\"", property);
            Assert.DoesNotContain("\"relocate\"", property);
            var answer = new JsonObject { ["reselectStep"] = new JsonObject { ["reason"] = "A return binding is outside this fragment.",
                ["disposition"] = "abandon", ["prerequisite"] = null } };
            return new() { Json = PlanningCorpus.Transport(answer, schema, schema) };
        };
        state = Clone(await Advance(state, runtime));
        Assert.Null(state.Construction!.Candidate);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        Assert.Equal("compute", Assert.Single(Assert.Single(state.Construction.Checkpoints).TaskIds));
        Assert.Empty(state.Construction.Invalidations);
        Assert.Null(state.ApprovedHash);
        Assert.Equal("/root", state.Construction.Compact!.ReplacementScope);
        Assert.Equal(1, state.ReplanAttempts);
        var next = PlanningCompactConstruction.ImplementationRequest(state);
        Assert.Contains("actual computed total", next.Prompt);
        Assert.Null(next.StructuredOutputSchema!["properties"]!["rollback"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImplementationShowsOnlyCurrentOfferedBlockProducers(bool current)
    {
        var (state, _) = await AcceptedProducer();
        var construction = state.Construction!;
        construction.Compact!.CurrentStep = null;
        state.Phase = PlanningCompactConstruction.ImplementationPurpose;
        if (!current) construction.Checkpoints[0].Step!.BlockId = "other";
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var request = PlanningCompactConstruction.ImplementationRequest(state);
        const string address = "task:compute";
        Assert.Contains(address, PlanningModelCalls.OfferedEvidence(request.StructuredOutputSchema!));
        var page = PlanningRepairPatch.RequestContext(request);
        var value = page["supportingEvidence"]?[address];
        if (current)
        {
            var copy = Clone(state);
            PlanningConstruction.LoadEvidence(copy, [address], purpose: state.Phase);
            Assert.True(JsonNode.DeepEquals(copy.Construction!.Evidence![address], value));
        }
        else Assert.Null(value);
        const string checkpoint = "page:checkpoint-contribution:0:0";
        if (current)
        {
            Assert.Contains(checkpoint, PlanningModelCalls.OfferedEvidence(request.StructuredOutputSchema!));
            var copy = Clone(state);
            PlanningConstruction.LoadEvidence(copy, [checkpoint], purpose: state.Phase);
            Assert.True(JsonNode.DeepEquals(copy.Construction!.Evidence![checkpoint], page["supportingEvidence"]?[checkpoint]));
        }
        else Assert.Null(page["supportingEvidence"]?[checkpoint]);
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }
}
