using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

// Creation defaults must be captured before a host's first persisted checkpoint.
// Rehydrated sessions, including revision zero, retain their original options.
internal static class PlanningSessionCreation
{
    internal const string WireVersion = "construction_wire";
    internal static bool CompactWire(PlanningSession state) => state.Request.Options[WireVersion]?.ToString() == "1";

    internal static bool CanCapture(PlanningSession state, PlanningSession? original = null)
    {
        if (!(original ?? state).IsNewlyConstructed || state.Revision != 0 || state.PendingCall is not null ||
            state.Plan is not null || state.ModelCalls != 0 ||
            state.Request.Options.ContainsKey(PlanningCompactConstruction.BusinessSelectionContract)) return false;
        var construction = state.Construction;
        var compact = construction?.Compact;
        // Host-supplied limits may precede initialization. Existing block or
        // implementation work cannot acquire a new contract through that path.
        return construction?.Candidate is null && construction?.Checkpoints.Count is null or 0 &&
            compact?.Blocks is null && compact?.CurrentBlockId is null && compact?.CurrentStep is null &&
            compact?.SuspendedSteps is null && compact?.ResumingStepId is null;
    }

    internal static void Capture(PlanningSession state, PlanningSession? original = null)
    {
        if (!CanCapture(state, original)) return;
        var options = state.Request.Options;
        PlanningTransportPolicies.Capture(state.Request);
        state.Construction ??= new();
        state.Construction.Compact ??= new();
        state.Construction.Compact.Blocks ??= [];
        options.TryAdd("business_selection_contract", 2);
        // A generator name alone is not a negotiated provider contract.
        // Capture at deployment binding, before the first durable checkpoint.
        if (options["model_capacity"] is JsonObject && options["generator"]?["model"] is not null)
        {
            options[WireVersion] = 1;
            state.Construction.Compact.Reading = new(null, null, [], []);
        }
        state.Construction.Limits.MaxNonProductiveModelCalls ??= 6;
        var policy = state.Construction.Limits.PhasePolicy ?? PlanningConstructionPhasePolicies.Read(state.Request) ??
            new PlanningConstructionPhasePolicy
            {
                Navigation = { Reasoning = state.Request.Generation.Reasoning, OutputTokens = state.Construction.Limits.DraftOutputTokens },
                Draft = { Reasoning = state.Request.Generation.Reasoning, OutputTokens = state.Construction.Limits.DraftOutputTokens },
                Review = { Reasoning = state.Request.Generation.Reasoning, OutputTokens = state.Construction.Limits.ReviewOutputTokens }
            };
        var captured = PlanningConstructionPhasePolicies.Capture(state.Request, policy);
        if (CompactWire(state) && !PlanningTokenThresholds.Advisory(state.Request))
            captured.Navigation.BoundCompactOutput = captured.Draft.BoundCompactOutput = true;
        state.Construction.Limits.PhasePolicy = captured;
        options["construction_limits"] = System.Text.Json.JsonSerializer.SerializeToNode(
            state.Construction.Limits, PlanningJsonContext.Default.PlanningConstructionOptions);
        if (state.Request.Baseline is { } baseline) state.Plan = PlanningConstruction.Clone(baseline);
    }
}
