using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningConstruction
{
    private static bool OfferOriginalSubtree(PlanningSession state, JsonObject context, JsonObject schema)
    {
        var checkedTask = (context["rebuild"]?["items"] as JsonArray)?.OfType<JsonObject>()
            .SingleOrDefault(item => item["checkedPlacement"] is not null);
        if (checkedTask?["id"]?.ToString() is not { } id || SelectedOriginalSubtree(state, id) is not { } selected) return false;
        context["reuseOriginal"] = selected.Binding;
        context["rollbackReason"] = selected.Reason;
        schema["properties"]!["reuseOriginal"] = PlanningSchemas.Nullable(PlanningSchemas.Enum(id));
        schema["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("reuseOriginal"));
        return true;
    }

    private static void ExpandOriginalSubtree(PlanningSession state, JsonObject response, JsonObject issuedContext, JsonObject issuedProperties)
    {
        if (response["reuseOriginal"] is not { } choice) { response.Remove("reuseOriginal"); return; }
        if (issuedProperties["reuseOriginal"] is not { } schema || PlanningContractValidation.ValidateInstance(choice, schema).Count != 0 ||
            response.Any(pair => pair.Key is not ("reuseOriginal" or "baseHash") && pair.Value is not null) ||
            SelectedOriginalSubtree(state, choice.ToString()) is not { } selected ||
            !JsonNode.DeepEquals(issuedContext["reuseOriginal"], selected.Binding))
            throw new PlanningConflictException("Original task reuse requires its exact issued subtree, selection and placement as the only contribution.");
        var extension = new PlanningConstructionExtension { Scope = selected.Binding["scope"]!.ToString(), CompleteBlock = false };
        (selected.Binding["phase"]!.ToString() == "always" ? extension.Always : extension.Tasks).Add(selected.Original);
        response.Remove("reuseOriginal");
        response["extension"] = Node(extension, PlanningJsonContext.Default.PlanningConstructionExtension);
    }

    private static (PlanTask Original, JsonObject Binding, string Reason)? SelectedOriginalSubtree(PlanningSession state, string id)
    {
        if (state.Plan is not { } plan || state.Construction is not { Candidate: null, Compact.CurrentStep: { } step } construction ||
            construction.RebuildTasks.SingleOrDefault(task => task.Id == id) is not { } retained ||
            !construction.OpenScopes.Contains(step.Scope, StringComparer.Ordinal) || retained.Kind != step.Kind ||
            construction.Invalidations.LastOrDefault(item => item.Tasks.Any(task => task.Id == id)) is not { } history) return null;
        var original = history.Tasks.Single(task => task.Id == id);
        var placement = history.Scopes.SingleOrDefault(scope => scope.Tasks.Contains(id) || scope.Always.Contains(id));
        if (placement?.Path != step.Scope) return null;
        var cleanup = placement.Always.Contains(id);
        if (!construction.RebuildScopes.Any(scope => scope.Path == step.Scope && (cleanup ? scope.Always : scope.Tasks).Contains(id))) return null;
        var symbols = new TaskPlanSymbols(plan);
        var tasks = TaskPlanRevisions.Tasks(new TaskScope { Tasks = [original] });
        if (tasks.Any(task => symbols.Tasks.ContainsKey(task.Id) ||
            task.Operation is { } operation && !step.OperationIds.Contains(operation, StringComparer.Ordinal) ||
            task.Kind == "call" && task.Group != step.GroupId)) return null;
        var bytes = JsonSerializer.Serialize(original, PlanningJsonContext.Default.PlanTask);
        if (!ReferenceEquals(original, retained) && bytes != JsonSerializer.Serialize(retained, PlanningJsonContext.Default.PlanTask)) return null;
        return (original, new JsonObject { ["taskId"] = id, ["taskSha256"] = PlanningGraphCompiler.Fingerprint(bytes),
            ["invalidation"] = history.Sequence, ["scope"] = step.Scope, ["phase"] = cleanup ? "always" : "tasks" }, history.Reason);
    }
}
