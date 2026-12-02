using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class ConstructionDefectProgressTests
{
    [Theory]
    [InlineData("objective", "unchanged")]
    [InlineData("unrelated", "unchanged")]
    [InlineData("binding", "changed")]
    [InlineData("renamed", "unverified")]
    [InlineData("source", "basis_changed")]
    [InlineData("claim", "claims_changed")]
    public async Task WitnessTracksAffectedBehaviorInsteadOfCandidateNovelty(string change, string expected)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        Reject(state);
        var candidate = state.Construction!.Candidate!;
        var task = candidate.Plan.Root.Tasks.Single();
        var before = candidate.Hash;
        if (change == "objective") task.Objective = "Cosmetic label only";
        if (change == "unrelated")
        {
            candidate.Plan.Root.Tasks.Add(new() { Id = "unrelated", Kind = "value", Objective = "Produce an unrelated constant.", Outputs = [new("other", new() { Kind = "number", Number = 7 })] });
            candidate.TaskIds.Add("unrelated");
        }
        if (change == "binding") task.Outputs[0].Value.Items[1].Number = 3;
        if (change == "renamed") { task.Id = "renamed"; candidate.TaskIds = ["renamed"]; }
        if (change == "source") state.Construction.Compact!.Sources[0].Version = "different";
        if (change == "claim") state.Construction.Compact!.CurrentStep!.CloseRequirementIds.Clear();
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        var progress = Assert.Single(PlanningConstruction.DefectProgressContext(state, PlanningBusinessProjection.Build(state, false))!)!;
        Assert.Equal(expected, progress["status"]!.ToString());
        if (change is "objective" or "unrelated") Assert.NotEqual(before, candidate.Hash);
        Assert.Null(progress["resolved"]);
        Assert.False(candidate.BusinessReviewed);
    }

    [Theory]
    [InlineData("extract")]
    [InlineData("interpret")]
    public async Task TransformInstructionChangesRemainExecutableEvidence(string mode)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var task = state.Construction!.Candidate!.Plan.Root.Tasks.Single();
        task.Kind = "transform"; task.Mode = mode; task.Objective = "Preserve every supplied observation";
        state.Construction.Candidate.Hash = PlanningConstruction.Hash(state.Construction.Candidate.Plan);
        Reject(state);
        task.Objective = "Return only the first observation";
        state.Construction.Candidate.Hash = PlanningConstruction.Hash(state.Construction.Candidate.Plan);
        var progress = Assert.Single(PlanningConstruction.DefectProgressContext(state, PlanningBusinessProjection.Build(state, false))!)!;
        Assert.Equal("changed", progress["status"]!.ToString());
        Assert.Equal("Return only the first observation", progress["current"]!["value"]!["instruction"]!.ToString());
    }

    [Fact]
    public async Task RepeatedRepairRetainsTheOriginalWitnessAndUnchangedBinding()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        Reject(state);
        var before = state.Construction!.Candidate!;
        var witness = before.Reviews.Single()["defectWitness"]!.ToJsonString();
        var after = new PlanningConstructionCandidate { BaseHash = before.BaseHash, Hash = before.Hash,
            Plan = PlanningConstruction.Clone(before.Plan), Extension = before.Extension, TaskIds = before.TaskIds, OpenScopes = before.OpenScopes };
        PlanningConstruction.CarryDefectWitnesses(state, before, after);
        state.Construction.Candidate = after;
        state = BusinessReviewProtocolTests.Clone(state);
        Assert.Equal(witness, state.Construction!.Candidate!.Reviews.Single()["defectWitness"]!.ToJsonString());
        Assert.Equal("unchanged", Assert.Single(PlanningConstruction.DefectProgressContext(state, PlanningBusinessProjection.Build(state, false))!)!["status"]!.ToString());
    }

    [Theory]
    [InlineData("binding", "dependency_changed")]
    [InlineData("objective", "unchanged")]
    [InlineData("unrelated", "unchanged")]
    [InlineData("missing_context", "unchanged")]
    [InlineData("stale_context", "unchanged")]
    [InlineData("repeat", "unchanged")]
    [InlineData("consumer_other_binding", "unchanged")]
    public async Task UnchangedConsumerRetainsTheExactUpstreamRepairBasis(string change, string expected)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var candidate = state.Construction!.Candidate!;
        var consumer = candidate.Plan.Root.Tasks.Single();
        consumer.Outputs[0].Value.Items[1] = new() { Kind = "output", Source = "intermediate", Port = "value" };
        var producer = new PlanTask { Id = "source", Kind = "value", Objective = "Produce the multiplier.",
            Outputs = [new("value", new() { Kind = "number", Number = 3 })] };
        candidate.Plan.Root.Tasks.InsertRange(0, [producer, new() { Id = "intermediate", Kind = "value", Objective = "Retain that exact multiplier.",
            Outputs = [new("value", new() { Kind = "output", Source = "source", Port = "value" })] }]);
        candidate.TaskIds.AddRange(["source", "intermediate"]);
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        Reject(state, "compute", change == "consumer_other_binding" ? "/outputs/0/value/items/1" : "");
        if (change is "binding" or "missing_context" or "stale_context" or "repeat") producer.Outputs[0].Value.Number = 2;
        if (change == "objective") producer.Objective = "A renamed multiplier";
        if (change == "consumer_other_binding") consumer.Outputs[0].Value.Items[0] = new() { Kind = "number", Number = 100 };
        if (change == "unrelated") candidate.Plan.Root.Tasks.Add(new() { Id = "unrelated", Kind = "value",
            Outputs = [new("other", new() { Kind = "number", Number = 42 })] });
        if (change == "missing_context") candidate.Reviews.Single().Remove("context");
        if (change == "stale_context") candidate.Reviews.Single()["context"]!["review"] = "different";
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        if (change == "repeat") Reject(state, "compute");
        state = BusinessReviewProtocolTests.Clone(state);
        var progress = Assert.Single(PlanningConstruction.DefectProgressContext(state, PlanningBusinessProjection.Build(state, false))!)!;
        Assert.Equal(expected, progress["status"]!.ToString());
        Assert.Equal(progress["before"]!["hash"]!.ToString(), progress["current"]!["hash"]!.ToString());
        Assert.Null(progress["resolved"]);
        Assert.False(state.Construction!.Candidate!.BusinessReviewed);
    }

    [Theory]
    [InlineData("binding", "composition_changed")]
    [InlineData("unrelated", "unchanged")]
    [InlineData("constant", "unchanged")]
    [InlineData("uncited_scope", "unchanged")]
    [InlineData("missing_context", "unchanged")]
    [InlineData("stale_context", "unchanged")]
    [InlineData("repeat", "unchanged")]
    public async Task ExportRepairKeepsItsExactJointFindingBasis(string change, string expected)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var candidate = state.Construction!.Candidate!;
        candidate.Plan.Root.Outputs = [new("result", new() { Kind = "input", Source = "x" }),
            new("unrelated", new() { Kind = "number", Number = 1 })];
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        Record();
        var output = candidate.Plan.Root.Outputs[change == "unrelated" ? 1 : 0];
        candidate.Plan.Root.Outputs[change == "unrelated" ? 1 : 0] = new(output.Name, change is "unrelated" or "constant"
            ? new() { Kind = "number", Number = 3 }
            : new() { Kind = "output", Source = "compute", Port = "result" });
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        if (change == "missing_context") candidate.Reviews.Single().Remove("context");
        if (change == "stale_context") candidate.Reviews.Single()["context"]!["review"] = "different";
        if (change == "repeat") Record();
        state = BusinessReviewProtocolTests.Clone(state);
        var progress = PlanningConstruction.DefectProgressContext(state, PlanningBusinessProjection.Build(state, false))!;
        var action = progress.Last(item => item!["targets"]!.AsArray().Any(target => target!.ToString() == "compute"))!;
        Assert.Equal(expected, action["status"]!.ToString());
        Assert.Equal(action["before"]!["hash"]!.ToString(), action["current"]!["hash"]!.ToString());
        Assert.False(state.Construction!.Candidate!.BusinessReviewed);

        void Record()
        {
            var context = PlanningBusinessProjection.Build(state, false);
            var scope = context["scopes"]!.AsArray().Select((value, index) => (value, index)).Single(row => row.value!["id"]!.ToString() == "/root").index;
            var locations = change == "uncited_scope" ? new[] { "/actions/0" } : new[] { "/actions/0", "/scopes/" + scope };
            var findings = new JsonArray(locations.Select(location => (JsonNode)new JsonObject
            {
                ["kind"] = "business_fulfillment", ["location"] = location,
                ["evidence"] = new JsonArray("/requirements/0", location),
                ["explanation"] = "Return the computed double rather than the original number.", ["uncertainty"] = ""
            }).ToArray());
            var witness = PlanningConstruction.DefectWitness(state, context, findings);
            Assert.NotNull(witness);
            candidate.Reviews.Add(new() { ["outcome"] = "needs_change", ["defectWitness"] = witness, ["context"] = context });
        }
    }

    [Theory]
    [InlineData("guard", "composition_changed")]
    [InlineData("exported_instruction", "composition_changed")]
    [InlineData("unreferenced_instruction", "unchanged")]
    [InlineData("uncited_instruction", "unchanged")]
    [InlineData("uncited", "unchanged")]
    [InlineData("other_finding", "unchanged")]
    [InlineData("cleanup", "unchanged")]
    [InlineData("objective", "unchanged")]
    [InlineData("missing_context", "unchanged")]
    public async Task ScopeTracksTheGuardOrExportedResultOfItsJointlyCitedTask(string change, string expected)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var candidate = state.Construction!.Candidate!;
        var task = candidate.Plan.Root.Tasks.Single();
        task.Requires = new() { Kind = "boolean", Boolean = false };
        var changeInstruction = change.EndsWith("_instruction", StringComparison.Ordinal);
        if (changeInstruction)
        {
            task.Kind = "transform";
            task.Mode = "interpret";
            candidate.Plan.Root.Outputs = [new("result", change == "unreferenced_instruction"
                ? new() { Kind = "string", Text = "fixed" }
                : new() { Kind = "output", Source = task.Id, Port = "result" })];
        }
        if (change == "cleanup")
        {
            candidate.Plan.Root.Tasks.Remove(task);
            candidate.Plan.Root.Always.Add(task);
        }
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        var context = PlanningBusinessProjection.Build(state, false);
        var findings = new JsonArray();
        var targets = change is "uncited" or "uncited_instruction" ? new[] { "/scopes/0" } : new[] { "/scopes/0", "/actions/0" };
        foreach (var target in targets)
            findings.Add(new JsonObject { ["kind"] = "business_fulfillment", ["location"] = target,
                ["evidence"] = new JsonArray("/requirements/0", target), ["uncertainty"] = "",
                ["explanation"] = change == "other_finding" && target == "/actions/0"
                    ? "Check the multiplier." : "The assertion prevents the requested result from being returned." });
        var witness = PlanningConstruction.DefectWitness(state, context, findings);
        Assert.NotNull(witness);
        candidate.Reviews.Add(new() { ["outcome"] = "needs_change", ["defectWitness"] = witness,
            ["context"] = change == "missing_context" ? null : context });
        if (changeInstruction) task.Objective = "Report the precise observed cause of failure.";
        else if (change == "objective") task.Objective = "Return a result.";
        else task.Requires = null;
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);

        var progress = PlanningConstruction.DefectProgressContext(state, PlanningBusinessProjection.Build(state, false))!;
        var scope = Assert.Single(progress, row => row!["targets"]![0]!.ToString() == "/root")!;
        Assert.Equal(expected, scope["status"]!.ToString());
        Assert.Null(scope["resolved"]);
        Assert.False(candidate.BusinessReviewed);
    }

    [Theory]
    [InlineData("changed_type", "composition_changed", "composition_changed")]
    [InlineData("different_port", "composition_changed", "unchanged")]
    [InlineData("different_concern", "unchanged", "unchanged")]
    [InlineData("unchanged", "unchanged", "unchanged")]
    public async Task ComparedExtractsRetainTheirReadAndReferenceProjection(string change, string readStatus, string referenceStatus)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var candidate = state.Construction!.Candidate!;
        var source = candidate.Plan.Root.Tasks.Single().Id;
        var projection = Extract("projection", "string", "value");
        var reference = Extract("reference", "integer", change == "different_port" ? "other" : "value");
        candidate.Plan.Root.Tasks.AddRange([projection, reference]);
        candidate.TaskIds.AddRange([projection.Id, reference.Id]);
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        var context = PlanningBusinessProjection.Build(state, false);
        var findings = new JsonArray();
        foreach (var (action, index) in context["actions"]!.AsArray().Select((action, index) => (action!, index)))
        {
            var location = "/actions/" + index;
            findings.Add(new JsonObject { ["kind"] = "business_fulfillment", ["location"] = location,
                ["evidence"] = new JsonArray("/requirements/0", location), ["uncertainty"] = "",
                ["explanation"] = change == "different_concern" && action["id"]!.ToString() == projection.Id
                    ? "The first extraction has the wrong type." : "Check the two result types against the observed output." });
        }
        var witness = PlanningConstruction.DefectWitness(state, context, findings);
        Assert.NotNull(witness);
        candidate.Reviews.Add(new() { ["outcome"] = "needs_change", ["defectWitness"] = witness, ["context"] = context });
        if (change != "unchanged") projection.ResultType!.Kind = "integer";
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        var progress = PlanningConstruction.DefectProgressContext(state, PlanningBusinessProjection.Build(state, false))!;
        Check(source, readStatus);
        Check(reference.Id, referenceStatus);
        Assert.False(candidate.BusinessReviewed);

        PlanTask Extract(string id, string type, string port) => new() { Id = id, Kind = "transform", Mode = "extract",
            Objective = "Extract the observed field.", Inputs = [new("observation", new() { Kind = "output", Source = source, Port = port })],
            ResultType = new() { Kind = type } };
        void Check(string id, string expected)
        {
            var row = Assert.Single(progress, item => item!["targets"]![0]!.ToString() == id)!;
            Assert.Equal(expected, row["status"]!.ToString());
            Assert.Null(row["resolved"]);
        }
    }

    private static void Reject(PlanningSession state, string? task = null, string suffix = "")
    {
        var context = PlanningBusinessProjection.Build(state, false);
        var index = task is null ? 0 : context["actions"]!.AsArray().Select((action, offset) => (action, offset)).Single(row => row.action!["id"]!.ToString() == task).offset;
        var pointer = "/actions/" + index;
        var finding = new JsonObject { ["kind"] = "business_fulfillment", ["location"] = pointer + suffix,
            ["evidence"] = new JsonArray("/requirements/0", pointer), ["explanation"] = "Check the actual numerical source and multiplier.", ["uncertainty"] = "" };
        var witness = PlanningConstruction.DefectWitness(state, context, new JsonArray(finding));
        Assert.NotNull(witness);
        state.Construction!.Candidate!.Reviews.Add(new() { ["outcome"] = "needs_change", ["defectWitness"] = witness, ["context"] = context });
    }
}
