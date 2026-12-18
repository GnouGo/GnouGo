using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class BusinessReviewReferenceDomainTests
{
    [Theory]
    [InlineData(4, false)]
    [InlineData(510, true)]
    public async Task ReviewPreservesExactVerdictDomainsAndCanonicalEvidenceOnRestart(int tasks, bool shared)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var (context, _) = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, global: true);
        context["actions"] = new JsonArray(Enumerable.Range(0, tasks).Select(i => (JsonNode)new JsonObject
        {
            ["id"] = "work_" + i, ["kind"] = "value", ["scope"] = "/root", ["evidence"] = "task:work_" + i
        }).ToArray());
        var obligation = context["requirements"]![0]!;
        obligation["evidence"] = "task:original_context";
        context["publicOutputs"] = new JsonArray(new JsonObject { ["name"] = "answer" });

        var canonical = HybridWorkflowPlanner.ConstructionReviewSchema(context, advisoryOptimization: true);
        var issued = PlanningModelCalls.PrepareRequest(state, PlanningConstruction.GlobalPurpose,
            "Review the completed workflow.\n" + PlanningJsonTransport.Prompt(context), canonical, null, null, out var map);
        var schema = issued.StructuredOutputSchema!;
        Assert.Equal(shared, schema["$defs"]?["sharedReviewReferences"] is not null);
        Assert.Empty(PlanningContractValidation.ValidateSchema(schema, strict: true));

        var task = map!.Addresses.Single(p => p.Value == "task:work_0").Key;
        var evidenceOnly = map.Addresses.Single(p => p.Value == "task:original_context").Key;
        foreach (var (target, canChange, canRead) in new[]
        {
            (task, true, true), ("output:answer", true, false), (evidenceOnly, false, true), ("unknown", false, false)
        })
        {
            var change = new JsonObject { ["verdict"] = "needs_change", ["reason"] = "Check the output.",
                ["obligations"] = new JsonArray(obligation["id"]!.DeepClone()), ["targets"] = new JsonArray(target) };
            var read = new JsonObject { ["verdict"] = "needs_context", ["reason"] = "Read the evidence.", ["contextRequests"] = new JsonArray(target) };
            Assert.Equal(canChange, PlanningContractValidation.ValidateInstance(new JsonObject { ["decision"] = change }, schema).Count == 0);
            Assert.Equal(canRead, PlanningContractValidation.ValidateInstance(new JsonObject { ["decision"] = read }, schema).Count == 0);
        }

        state.PendingCall = new() { Id = issued.ClientRequestId!, Purpose = PlanningConstruction.GlobalPurpose, Request = issued, EvidenceAddresses = map };
        var restored = PlannerFixture.Clone(state).PendingCall!;
        PlanningModelCalls.ValidateEvidenceAddresses(restored);
        Assert.True(JsonNode.DeepEquals(schema, restored.Request.StructuredOutputSchema));
        canonical["title"] = PlanningConstruction.GlobalPurpose;
        canonical["$comment"] = schema["$comment"]!.DeepClone();
        Assert.True(JsonNode.DeepEquals(canonical, PlanningModelCalls.CanonicalEvidenceRequest(restored).StructuredOutputSchema));
        if (shared)
        {
            restored.Request.StructuredOutputSchema!["$defs"]!["sharedReviewReferences"]!["enum"]![0] = "unknown";
            Assert.Throws<PlanningConflictException>(() => PlanningModelCalls.ValidateEvidenceAddresses(restored));
        }
    }
}
