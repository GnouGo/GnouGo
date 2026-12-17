using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static class PlanningConditionGroups
{
    internal const string Definition = "conditionGroup";
    internal const string Guidance = "Guards and scope outputs accept nested all or any. Clauses short-circuit in order.";

    internal static void AddDefinition(JsonObject definitions)
    {
        if (definitions.ContainsKey(Definition)) return;
        definitions[Definition] = WithGroups("guard");
    }

    internal static JsonObject WithGroups(string leaf)
    {
        var clauses = PlanningSchemas.Array(PlanningSchemas.Ref(Definition), 2);
        return new JsonObject { ["anyOf"] = new JsonArray(
            (JsonNode)PlanningSchemas.Ref(leaf), PlanningSchemas.Object(("all", clauses)),
            PlanningSchemas.Object(("any", clauses.DeepClone().AsObject()))) };
    }

    internal static void NormalizeField(JsonObject task, string field)
    {
        if (task[field] is JsonObject guard && IsGroup(guard))
            task[field] = Canonical(guard);
    }

    private static bool IsGroup(JsonObject guard) => guard.Count == 1 && (guard["all"] ?? guard["any"]) is JsonArray;

    // Called after exact wire validation. Balancing each homogeneous group bounds
    // canonical expression depth. Its leaves still run left to right, once each.
    internal static JsonNode Canonical(JsonNode clause)
    {
        if (clause is not JsonObject group || !IsGroup(group)) return clause.DeepClone();
        var conjunction = group["all"] is not null;
        var clauses = (group["all"] ?? group["any"])!.AsArray();
        if (clauses.Count < 2) throw new PlanningConflictException("A condition group requires at least two clauses.");
        return Fold(0, clauses.Count);

        JsonNode Fold(int start, int count)
        {
            if (count == 1) return Canonical(clauses[start]!);
            var left = count / 2;
            return new JsonObject { ["kind"] = "predicate", ["predicate"] = conjunction ? "and" : "or",
                ["items"] = new JsonArray(Fold(start, left), Fold(start + left, count - left)) };
        }
    }
}
