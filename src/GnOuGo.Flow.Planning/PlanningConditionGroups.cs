using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static class PlanningConditionGroups
{
    internal const string Definition = "conditionGroup";
    internal const string Guidance = "Guards and scope outputs use ordered all or any arrays. Use nonnullable Boolean bindings directly.";

    internal static void AddDefinition(JsonObject definitions)
    {
        if (definitions.ContainsKey(Definition)) return;
        // Scoped edits can replace a stored binary predicate verbatim.
        definitions[Definition] = WithGroups(PlanningSchemas.Ref("guard"));
    }

    // A logical join has one wire shape here. Do not offer both recursively
    // nested binary joins and ordered groups for the same guard or export.
    internal static JsonObject WithGroups(JsonNode leaf)
    {
        var clauses = PlanningSchemas.Array(PlanningSchemas.Ref(Definition), 2);
        var alternatives = leaf["anyOf"] is JsonArray bindings ? new JsonArray(bindings
            .Where(item => item?["properties"]?["predicate"]?["enum"] is not JsonArray operators ||
                !operators.Any(op => op?.ToString() is "and" or "or"))
            .Select(item => item!.DeepClone()).ToArray()) : new JsonArray(leaf);
        alternatives.Add((JsonNode)PlanningSchemas.Object(("all", clauses)));
        alternatives.Add((JsonNode)PlanningSchemas.Object(("any", clauses.DeepClone().AsObject())));
        return new() { ["anyOf"] = alternatives };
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
