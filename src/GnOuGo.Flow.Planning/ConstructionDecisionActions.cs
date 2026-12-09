using System.Collections.Immutable;
using System.Text.Json.Nodes;

namespace GnOuGo.Flow.Planning;

internal enum ConstructionAction
{
    SelectStep, Bind, Draft, Restore, RequestCompletion, Rollback, RollbackTask, Resume, Reselect,
    ReadEvidence, Discover, Clarify, CapabilityGap
}

internal sealed record ConstructionDecisionAction(ConstructionAction Kind, string Field);

internal static class ConstructionDecisionActions
{
    private static readonly ImmutableArray<ConstructionDecisionAction> Actions =
    [
        new(ConstructionAction.SelectStep, "step"), new(ConstructionAction.Bind, "binding"),
        new(ConstructionAction.Draft, "extension"), new(ConstructionAction.Restore, "reuseOriginal"),
        new(ConstructionAction.RequestCompletion, "completionRequirementIds"), new(ConstructionAction.Rollback, "rollback"),
        new(ConstructionAction.RollbackTask, "rollbackTask"), new(ConstructionAction.Resume, "resumeStep"),
        new(ConstructionAction.Reselect, "reselectStep"), new(ConstructionAction.ReadEvidence, "evidenceRequests"),
        new(ConstructionAction.Discover, "discoveryRequests"), new(ConstructionAction.Clarify, "clarifications"),
        new(ConstructionAction.CapabilityGap, "capabilityGap")
    ];

    internal static ImmutableArray<ConstructionDecisionAction> FromSchema(JsonNode schema) =>
        [.. Actions.Where(action => Alternatives(schema, schema["properties"]?[action.Field]).Any())];

    internal static ConstructionAction Selected(JsonNode issuedSchema, JsonNode response)
    {
        ConstructionDecisionAction? selected = null;
        foreach (var action in FromSchema(issuedSchema))
        {
            if (response[action.Field] is null) continue;
            if (selected is not null)
                PlanningConstruction.Fail("PROPOSAL_ACTION_INVALID", "/", "Return a single action. Both " + selected.Field + " and " + action.Field + " have values.");
            selected = action;
        }
        if (selected is null)
            PlanningConstruction.Fail("PROPOSAL_ACTION_INVALID", "/", "Select one action offered by the issued decision contract.");
        return selected!.Kind;
    }

    internal static bool OffersGroup(JsonNode schema) =>
        new[] { "binding", "step" }.SelectMany(field => Alternatives(schema, schema["properties"]?[field]))
            .Any(branch => Alternatives(schema, branch["properties"]?["groupId"]).Any());

    internal static bool OffersRootClose(JsonNode schema) =>
        Alternatives(schema, schema["properties"]?["step"]).Any(branch =>
            HasChoice(branch, "kind", "close") && HasChoice(branch, "scope", "/root") &&
            branch["properties"]?["reuseScopeOutputs"] is null);

    private static bool HasChoice(JsonNode branch, string field, string value) =>
        Alternatives(branch.Root, branch["properties"]?[field])
            .Any(shape => shape["enum"] is JsonArray values && values.Any(item => item?.ToString() == value));

    // Walk only alternatives at the selected wire position. Recursive TaskValue and task
    // fields are payload grammar, never independent actions.
    private static IEnumerable<JsonNode> Alternatives(JsonNode root, JsonNode? node, int depth = 0)
    {
        if (depth > 32 || node is not JsonObject shape) yield break;
        if (shape["$ref"]?.GetValue<string>() is { } reference && reference.StartsWith("#/", StringComparison.Ordinal))
        {
            foreach (var target in Alternatives(root, PlanningSchemaReferences.Read(root, reference[1..]), depth + 1)) yield return target;
        }
        else if (shape["anyOf"] is JsonArray branches)
        {
            foreach (var branch in branches)
                foreach (var target in Alternatives(root, branch, depth + 1)) yield return target;
        }
        else if (shape["type"]?.ToString() != "null") yield return shape;
    }
}
