using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed partial class CompactDeferredBindingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FocusedContributionRequiresExactCurrentSchemaEvidence(bool current)
    {
        var (state, _) = Ready(false);
        var contract = Contract();
        AddContract(state, contract);
        for (var index = 0; index < 12; index++)
        {
            var other = Contract();
            other.Id = other.Method = "elsewhere_" + index;
            AddContract(state, other);
        }
        const string address = "schema:read@v1:/input/properties/target";
        state.Construction!.InspectedEvidenceWindow = [address];
        state.Construction.Evidence = new() { [address] = PlanningCompactConstruction.LoadContractEvidence(state, address, false) };
        if (!current) state.Construction.Evidence[address]!["stale"] = true;
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var trace = new PlanningCompactConstruction.ContributionTrace();
        var request = PlanningCompactConstruction.OfferContribution(state, () => PlanningCompactConstruction.ImplementationRequest(state),
            PlanningCompactConstruction.ImplementationPurpose, trace);
        Assert.Equal(current ? 1 : 0, trace.Contracts);
        if (current)
        {
            var context = OriginalContext(request);
            Assert.Equal("read", Assert.Single(context["operations"]!.AsArray())!["id"]!.ToString());
            Assert.DoesNotContain("elsewhere_", request.Prompt);
            Assert.Empty(PlanningContractValidation.ValidateSchema(request.StructuredOutputSchema!.AsObject(), strict: true));
        }
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InspectionWindowKeepsDescriptionsUntilSupersededByTheirExactContracts(bool sameBlock)
    {
        var (state, _) = Ready();
        var original = Contract();
        AddContract(state, original);
        AddDescriptor(state, original);
        const string page = "description:read@v1:0";
        const string address = "contract:read@v1";
        var construction = state.Construction!;
        construction.InspectedEvidenceWindow = [page];
        construction.Evidence = new()
        {
            [page] = PlanningCompactConstruction.LoadContractEvidence(state, page, false),
            [address] = PlanningCompactConstruction.LoadContractEvidence(state, address, false)
        };
        var action = Discover(null);
        action["discoveryRequests"]![0]!["operationIds"] = new JsonArray(original.Id);
        state.StrategyAttempts = [new JsonObject { ["phase"] = PlanningCompactConstruction.DiscoveryPurpose,
            ["blockId"] = sameBlock ? construction.Compact!.CurrentBlockId : "old",
            ["strategy"] = new JsonObject { ["action"] = action } }];
        var before = construction.Evidence.ToJsonString();
        var trace = new PlanningCompactConstruction.ContributionTrace();
        var request = PlanningCompactConstruction.OfferContribution(state, () => PlanningCompactConstruction.DiscoveryRequest(state),
            PlanningCompactConstruction.DiscoveryPurpose, trace);
        Assert.Equal(1, trace.Contracts);
        var context = OriginalContext(request);
        Assert.Equal(original.Description, context["operations"]![0]!["description"]!.ToString());
        Assert.Equal(!sameBlock, context["evidence"]?[page] is not null);
        Assert.Equal(before, construction.Evidence.ToJsonString());
        Assert.Equal([page], construction.InspectedEvidenceWindow);
    }

    [Fact]
    public void InspectionWindowStillOffersFocusedInspectionAfterReadingAnOriginal()
    {
        var (state, _) = Ready(false);
        AddDescriptor(state, Contract());
        PlanningConstruction.LoadEvidence(state, ["requirement:req_0"], purpose: PlanningCompactConstruction.ImplementationPurpose);
        var request = PlanningCompactConstruction.OfferContribution(state, () => PlanningCompactConstruction.ImplementationRequest(state),
            PlanningCompactConstruction.ImplementationPurpose);
        var context = OriginalContext(request);
        Assert.NotNull(context["evidence"]?["requirement:req_0"]);
        Assert.NotNull(context["contractInspection"]);
        Assert.Contains("\"inspect\"", request.StructuredOutputSchema!.ToJsonString());
        Assert.Empty(PlanningContractValidation.ValidateSchema(request.StructuredOutputSchema!, strict: true));
        Assert.Empty(state.Discovery.Resolved);
        Assert.Null(state.Construction!.Compact!.CurrentStep);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InspectionWindowCannotRejectContinuationWhenTheCurrentDirectoryShrinks(bool sameQuery)
    {
        var (state, _) = Ready();
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        for (var index = 0; index < 6; index++)
        {
            var operation = Contract();
            operation.Id = operation.Method = "listed_" + index;
            AddDescriptor(state, operation);
        }
        var construction = state.Construction!;
        var step = construction.Compact!.CurrentStep!;
        const int offset = 4;
        var address = PlanningCompactConstruction.OperationPageAddress(state, offset);
        var page = PlanningCompactConstruction.ContractDescriptorPage(state, offset);
        Assert.NotEmpty(page["items"]!.AsArray());
        construction.Evidence = new() { [address] = page };
        if (!sameQuery) step.Objective = "Validate a caller input without invoking a tool.";
        var recovered = PlannerFixture.Clone(state);
        var baseline = PlanningConstruction.Hash(recovered.Plan);
        PlanningCompactConstruction.RetainPrerequisiteEvidence(recovered, continuedScope: step.Scope);
        if (sameQuery) Assert.True(JsonNode.DeepEquals(page, recovered.Construction!.Evidence?[address]));
        else
        {
            Assert.Null(recovered.Construction!.Evidence?[address]);
            Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ContractDescriptorPage(recovered, offset));
        }
        Assert.Equal(baseline, PlanningConstruction.Hash(recovered.Plan));
        Assert.Empty(recovered.Construction!.Compact!.CurrentStep!.OperationIds);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void EmptyRootSelectionCannotRedraftAnAlreadyBoundResultWithoutAReviewBasis(bool bound, bool closeRequirement)
    {
        var (state, _) = Ready(false);
        state.Plan!.Inputs = [new() { Name = "subject", Required = true, Type = new() { Kind = "string" } }];
        state.Requirements!.Inputs = state.Plan.Inputs;
        state.Requirements.Outputs = [new() { Name = "answer", Required = true, Type = new() { Kind = "string" } }];
        if (bound) state.Plan.Root.Outputs = [new("answer", new() { Kind = "input", Source = "subject" })];
        var step = PlanningCompactConstruction.BlockStep(state, "/root");
        step.Kind = "close";
        step.CloseScopes = [];
        step.OutputNames = ["answer"];
        step.Inputs = [new() { Kind = "input", Source = "subject" }];
        if (closeRequirement) step.CloseRequirementIds = ["req_0"];
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        if (bound && !closeRequirement)
        {
            var ex = Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ValidateSelectedCloseScopes(state, step));
            Assert.Equal("CONSTRUCTION_STEP_INVALID", Assert.Single(ex.Diagnostics).Code);
        }
        else PlanningCompactConstruction.ValidateSelectedCloseScopes(state, step);
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        Assert.False(step.DiscoveryComplete);
    }

    private static void AddDescriptor(PlanningSession state, PlanningCapability item) =>
        state.Discovery.Pages.Add(new("source", null, [new(item.Id, "source", item.Method!, item.Description,
            item.StepType, item.EffectKind, item.Version, Operation: TaskOperations.Describe(item))], null, Query: Objective));
}
