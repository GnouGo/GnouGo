using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning;

public sealed partial class HybridWorkflowPlanner
{
    private static async Task SelectBusinessBlockAsync(PlanningSession state, IPlanningRuntime runtime, CancellationToken ct)
    {
        var construction = state.Construction!;
        if (state.PendingCall is null) construction.IssuedBaseHash = PlanningConstruction.Hash(state.Plan);
        else if (construction.IssuedBaseHash != PlanningConstruction.Hash(state.Plan))
            throw new PlanningConflictException("The issued business selection no longer matches its retained accepted work.");
        LLMRequest? issued = null;
        var response = await CompactCallAsync(state, runtime, PlanningCompactConstruction.SelectPurpose, () =>
            PlanningCompactConstruction.SelectionRequest(state), ct, completedRequest: request => issued = request);
        if (construction.IssuedBaseHash != PlanningConstruction.Hash(state.Plan))
            throw new PlanningConflictException("The completed business selection no longer matches its accepted baseline.");
        var selected = ConstructionDecisionActions.Selected(issued!.StructuredOutputSchema!, response);
        var action = response["action"]!;
        if (selected == ConstructionAction.ReadEvidence && action["evidenceRequests"] is JsonArray evidence)
        {
            PlanningConstruction.LoadEvidence(state, evidence.Select(value => value!.ToString()).ToList(), followup: next =>
            {
                var request = PlanningCompactConstruction.SelectionRequest(next);
                return PlanningModelCalls.PrepareRequest(next, PlanningCompactConstruction.SelectPurpose, request.Prompt,
                    request.StructuredOutputSchema!.AsObject(), next.Construction!.Limits.DraftOutputTokens);
            }, purpose: PlanningCompactConstruction.SelectPurpose);
            return;
        }
        if (action!["clarifications"] is JsonArray questions)
        {
            var parsed = questions.Deserialize(PlanningJsonContext.Default.ListPlanningQuestion)!;
            PlanningClarifications.Suspend(state, parsed); state.PendingQuestions = parsed; state.Status = PlanningStatus.Clarification;
            return;
        }
        if (action!["completionRequirementIds"] is JsonArray requirements)
        {
            PlanningCompactConstruction.SelectCompletion(state, requirements.Select(value => value!.ToString()).ToArray());
            return;
        }
        PlanningCompactConstruction.SelectBlock(state, action!["block"]!);
    }
}
