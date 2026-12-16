using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed partial class CompactDeferredBindingTests
{
    [Theory]
    [InlineData("contract")]
    [InlineData("permission")]
    [InlineData("checkpoint")]
    public void DirectContributionRechecksContractAndAuthorityAfterRecovery(string change)
    {
        var (state, _) = Ready(false);
        AddContract(state, Contract());
        var issued = PlanningCompactConstruction.OfferContribution(state, PlanningCompactConstruction.ImplementationRequest(state),
            PlanningCompactConstruction.ImplementationPurpose);
        Assert.NotNull(OriginalContext(issued)["contributionScope"]);
        state = PlannerFixture.Clone(state);
        var extension = new PlanningConstructionExtension { RequirementIds = ["req_0"],
            Tasks = [new() { Id = "obtain", Kind = "operation", Operation = "read", Objective = Objective,
                Inputs = [new("target", new() { Kind = "string", Text = "authorized" })] }] };
        var action = new JsonObject { ["kind"] = "contribute", ["closeRequirementIds"] = new JsonArray(),
            ["extension"] = PlanningConstruction.Node(extension, PlanningJsonContext.Default.PlanningConstructionExtension) };
        if (change == "checkpoint") state.Plan!.Root.Tasks.Add(new() { Id = "later", Kind = "value", Objective = Objective });
        if (change == "contract") state.Discovery.Resolved.Single().Description += " Changed at the same version.";
        if (change == "permission") state.Catalog!.AllowedStepTypes.Clear();
        var baseline = PlanningConstruction.Hash(state.Plan);
        if (change == "checkpoint")
            Assert.Throws<PlanningConflictException>(() => PlanningCompactConstruction.ReadContribution(state, issued, action));
        else
            Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ReadContribution(state, issued, action));
        Assert.Null(state.Construction!.Candidate);
        Assert.Null(state.Construction.Compact!.CurrentStep);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
    }

    [Fact]
    public void DirectContributionKeepsStagedChoiceWhenTheWholeContractWillNotFit()
    {
        var (state, _) = Ready(false);
        var contract = Contract();
        contract.OutputSchema!["description"] = new string('z', 500000);
        AddContract(state, contract);
        var navigation = PlanningCompactConstruction.ImplementationRequest(state);
        var request = PlanningCompactConstruction.OfferContribution(state, navigation, PlanningCompactConstruction.ImplementationPurpose);
        Assert.Null(OriginalContext(request)["contributionScope"]);
        Assert.NotNull(request.StructuredOutputSchema!["properties"]?["step"]);
        Assert.DoesNotContain(new string('z', 10000), request.Prompt);
        Assert.Null(state.Construction!.Compact!.CurrentStep);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DirectContributionBindsTwoOperationsAndReachesReviewWithoutDraftEcho(bool discover, bool selected)
    {
        var (state, runtime) = Ready(selected);
        var first = Contract();
        first.OutputSchema = JsonNode.Parse("""{"type":"object","properties":{"record":{"type":"string"}},"required":["record"],"additionalProperties":false}""")!.AsObject();
        var second = Contract();
        second.Id = second.Method = "verify";
        second.OutputSchema = first.OutputSchema.DeepClone().AsObject();
        state.Requirements!.Outputs = [new() { Name = "answer", Required = true, Type = new() { Kind = "string" } }];
        AddContract(state, first);
        if (discover)
        {
            if (selected)
            {
                state.Plan!.Inputs = [new() { Name = "recordId", Type = new() { Kind = "string" }, Required = true }];
                state.Requirements.Inputs = state.Plan.Inputs;
                state.Construction!.Compact!.CurrentStep!.BaseHash = PlanningConstruction.Hash(state.Plan);
                state.Construction.Compact.CurrentStep.Inputs = [new() { Kind = "input", Source = "recordId" }];
                state.Construction.Compact.CurrentStep.OutputNames = ["answer"];
                state.Construction.Compact.CurrentStep.CloseRequirementIds = ["req_0"];
            }
            state.Discovery.Pages.Add(new("source", null, [new(first.Id, "source", first.Method!, first.Description,
                first.StepType, first.EffectKind, first.Version, Operation: TaskOperations.Describe(first)),
                new(second.Id, "source", second.Method, second.Description,
                second.StepType, second.EffectKind, second.Version, Operation: TaskOperations.Describe(second))], null, Query: Objective));
            runtime.Capabilities = new Pages(resolved: second);
            runtime.Respond = (request, _) =>
            {
                var response = Discover(null);
                response["discoveryRequests"]![0]!["operationIds"] = new JsonArray(second.Id);
                if (!selected)
                {
                    Assert.NotNull(OriginalContext(request)["contractInspection"]);
                    var inspection = response["discoveryRequests"]![0]!;
                    inspection["focusId"] = OriginalContext(request)["contractInspection"]![0]!["focusId"]?.DeepClone();
                    inspection["justification"] = "Inspect the exact check for the original record.";
                    response = new JsonObject { ["baseHash"] = PlanningConstruction.Hash(state.Plan),
                        ["step"] = new JsonObject { ["kind"] = "inspect", ["scope"] = "/root",
                            ["closeRequirementIds"] = new JsonArray("req_0"), ["outputNames"] = new JsonArray("answer"),
                            ["discoveryRequests"] = response["discoveryRequests"]!.DeepClone() } };
                }
                return Wire(request, response);
            };
            state = await Advance(state, runtime);
            Assert.Empty(state.Diagnostics);
            Assert.Single(((Pages)runtime.Capabilities).Resolutions);
        }
        else AddContract(state, second);
        runtime.Respond = (request, _) =>
        {
            if (selected)
            {
                var imported = Assert.Single(OriginalContext(request)["interfaces"]!.AsArray())!;
                Assert.Equal("recordId", imported["value"]!["source"]!.ToString());
                Assert.Equal("string", imported["schema"]!["type"]!.ToString());
            }
            var extension = new PlanningConstructionExtension
            {
                RequirementIds = ["req_0"], CompleteBlock = true, Complete = true, CloseScopes = ["/root"],
                Tasks = [
                    new() { Id = "obtain", Kind = "operation", Operation = first.Id, Objective = "Read the authorized record.",
                        Inputs = [new("target", selected ? new() { Kind = "input", Source = "recordId" }
                            : new() { Kind = "string", Text = "authorized" })] },
                    new() { Id = "verify_record", Kind = "operation", Operation = second.Id, Objective = "Check that exact record.",
                        Inputs = [new("target", new() { Kind = "output", Source = "obtain", Port = "record" })], DependsOn = ["obtain"] }],
                Outputs = [new("answer", new() { Kind = "output", Source = "verify_record", Port = "record" })]
            };
            var response = new JsonObject { ["baseHash"] = PlanningConstruction.Hash(state.Plan),
                [discover ? "binding" : "step"] = new JsonObject { ["kind"] = "contribute",
                    ["closeRequirementIds"] = new JsonArray("req_0"),
                    ["extension"] = PlanningConstruction.Node(extension, PlanningJsonContext.Default.PlanningConstructionExtension) } };
            Assert.Empty(PlanningContractValidation.ValidateSchema(request.StructuredOutputSchema!.AsObject(), strict: true));
            return Wire(request, response);
        };
        state = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(discover ? 2 : 1, runtime.Calls.Count);
        Assert.Equal(runtime.Calls.Count, state.ModelCalls);
        var candidate = Assert.IsType<PlanningConstructionCandidate>(state.Construction!.Candidate);
        Assert.Equal(["read", "verify"], state.Construction.Compact!.CurrentStep!.OperationIds);
        Assert.Equal("obtain", candidate.Plan.Root.Tasks[1].Inputs.Single().Value.Source);
        Assert.True(candidate.Extension.Complete);
        Assert.False(candidate.BusinessReviewed);
        Assert.Null(state.ApprovedHash);
    }
}
