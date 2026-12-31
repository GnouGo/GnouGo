using System.Collections.Immutable;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Expressions;

namespace GnOuGo.Flow.Planning;

internal enum ConstructionAction
{
    IndexIntent, SelectBlock, SelectStep, Bind, Draft, Patch, Restore, RequestCompletion, Rollback, RollbackTask, Resume, Reselect,
    ReadEvidence, Discover, Clarify, CapabilityGap
}

internal sealed record ConstructionDecisionAction(ConstructionAction Kind, string Field);

internal static class ConstructionDecisionActions
{
    private static readonly ImmutableArray<ConstructionDecisionAction> Actions =
    [
        new(ConstructionAction.IndexIntent, "index"), new(ConstructionAction.IndexIntent, "clauses"), new(ConstructionAction.IndexIntent, "singleBlock"),
        new(ConstructionAction.IndexIntent, "parameterizedBlock"), new(ConstructionAction.IndexIntent, "readChain"),
        new(ConstructionAction.SelectBlock, "block"), new(ConstructionAction.Bind, "operationIds"),
        new(ConstructionAction.SelectStep, "step"), new(ConstructionAction.Bind, "binding"),
        new(ConstructionAction.Patch, "patch"), new(ConstructionAction.Draft, "extension"), new(ConstructionAction.Restore, "reuseOriginal"),
        new(ConstructionAction.RequestCompletion, "completionRequirementIds"), new(ConstructionAction.Rollback, "rollback"),
        new(ConstructionAction.RollbackTask, "rollbackTask"), new(ConstructionAction.Resume, "resumeStep"),
        new(ConstructionAction.Reselect, "reselectStep"), new(ConstructionAction.ReadEvidence, "evidenceRequests"),
        new(ConstructionAction.Discover, "discoveryRequests"), new(ConstructionAction.Clarify, "clarifications"),
        new(ConstructionAction.CapabilityGap, "capabilityGap")
    ];

    internal static ImmutableArray<ConstructionDecisionAction> FromSchema(JsonNode schema) =>
        [.. Actions.Where(action => ActionShapes(schema).Any(shape => Alternatives(schema, shape["properties"]?[action.Field]).Any()))];

    private static string? Envelope(JsonNode schema) => schema["properties"]?["intent"] is not null ? "intent" :
        schema["properties"]?["action"] is not null ? "action" : null;

    private static IEnumerable<JsonNode> ActionShapes(JsonNode schema) =>
        Envelope(schema) is { } name ? Alternatives(schema, schema["properties"]![name]) : [schema];


    internal static void VerifyPage(PlanningSession state, string purpose, JsonNode schema, JsonObject context)
    {
        if (schema["properties"] is not JsonObject fields ||
            !fields.ContainsKey("step") && !fields.ContainsKey("binding") && !fields.ContainsKey("extension") && !fields.ContainsKey("patch")) return;
        var actions = FromSchema(schema);
        if (state.Construction is { } construction && purpose is PlanningCompactConstruction.ImplementationPurpose or PlanningCompactConstruction.DiscoveryPurpose)
        {
            var closed = PlanningCompactConstruction.ClosedGroups(state).ToHashSet(StringComparer.Ordinal);
            var menu = purpose == PlanningCompactConstruction.ImplementationPurpose ? "step" : "binding";
            foreach (var branch in Alternatives(schema, fields[menu]))
            {
                if (menu == "step" && Alternatives(schema, branch["properties"]?["scope"]).Any(shape =>
                    shape["enum"] is not JsonArray scopes || scopes.Any(path => !construction.OpenScopes.Contains(path?.ToString() ?? "", StringComparer.Ordinal))))
                    Invalid("An implementation branch offers a scope outside the open frontier.");
                if (Alternatives(schema, branch["properties"]?["groupId"]).Any(shape =>
                    shape["enum"] is not JsonArray groups || groups.Any(group => !closed.Contains(group?.ToString() ?? ""))))
                    Invalid("A group binding is unrestricted or names a group whose body is open or absent.");
            }
        }
        if (context["scopeContext"] is JsonObject root && root["path"]?.ToString() == "/root" &&
            root["inputs"] is JsonArray inputs && state.Construction?.Candidate is null &&
            !JsonNode.DeepEquals(inputs, PlanningConstruction.Node(state.Plan?.Inputs ?? state.Requirements?.Inputs ?? [],
                PlanningJsonContext.Default.ListTaskInput)))
            Invalid("The root evidence and the accepted caller input declarations differ.");
        if (actions.IsEmpty) Invalid("The packed decision offers no applicable action.");
        if (actions.Any(action => action.Kind == ConstructionAction.Restore) &&
            (context["reuseOriginal"] is not JsonObject || string.IsNullOrWhiteSpace(context["rollbackReason"]?.ToString())))
            Invalid("An offered subtree restoration has no original placement or rollback reason.");
        if (purpose == PlanningCompactConstruction.ImplementationPurpose &&
            context["continuation"]?["canAttemptResume"] is JsonValue available &&
            available.GetValue<bool>() != actions.Any(action => action.Kind == ConstructionAction.Resume))
            Invalid("The displayed continuation and the issued resume action disagree.");

        void Invalid(string reason) => throw new WorkflowRuntimeException("CONSTRUCTION_DECISION_INVALID", reason,
            details: new JsonObject { ["phase"] = purpose, ["dispatch_status"] = "not_started" });
    }

    internal static ConstructionAction Selected(JsonNode issuedSchema, JsonNode response)
    {
        if (Envelope(issuedSchema) is { } name)
            response = response[name] ?? throw new PlanningResponseException([new("PROPOSAL_ACTION_INVALID", "/", "Missing the issued action envelope.")]);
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

    private static IEnumerable<JsonNode> Selections(JsonNode schema) =>
        new[] { "binding", "step" }.SelectMany(field => Alternatives(schema, schema["properties"]?[field]));

    internal static bool OffersGroup(JsonNode schema) =>
        Selections(schema).Any(branch => Alternatives(schema, branch["properties"]?["groupId"]).Any());

    internal static bool OffersControl(JsonNode schema) =>
        Selections(schema).Any(branch => Alternatives(schema, branch["properties"]?["kind"]).Any(shape =>
            shape["enum"] is JsonArray values && values.Any(item => item?.ToString() is "sequence" or "conditional" or "foreach" or "parallel")));

    internal static bool OffersRuntimePrerequisite(JsonNode schema) =>
        Alternatives(schema, schema["properties"]?["reselectStep"]).Any(branch => HasChoice(branch, "disposition", "suspend"));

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
        else if ((shape["anyOf"] ?? shape["oneOf"]) is JsonArray branches)
        {
            foreach (var branch in branches)
                foreach (var target in Alternatives(root, branch, depth + 1)) yield return target;
        }
        else if (shape["type"]?.ToString() != "null") yield return shape;
    }
}
