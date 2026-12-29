using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

// Only the outer decision is a union. Nested task payloads retain the
// authoritative definitions and the issued evidence domains.
internal static class PlanningActionWire
{
    internal const string Field = "choiceV1";

    internal static void Project(JsonObject schema)
    {
        if (schema["properties"] is not JsonObject fields || fields.ContainsKey("intent") ||
            fields.ContainsKey("action") || fields.ContainsKey(Field)) return;
        var actions = ConstructionDecisionActions.FromSchema(schema);
        if (actions.IsEmpty || actions.Length == 1 &&
            (fields[actions[0].Field]?["anyOf"] is not JsonArray options ||
             !options.Any(item => item?["type"]?.ToString() == "null"))) return;
        var alternatives = new JsonArray();
        foreach (var action in actions)
        {
            var value = fields[action.Field]!.DeepClone().AsObject();
            if (value["anyOf"] is JsonArray branches)
            {
                foreach (var optional in branches.Where(item => item?["type"]?.ToString() == "null").ToArray())
                    branches.Remove(optional);
                if (branches.Count == 1) value = branches[0]!.DeepClone().AsObject();
            }
            // Preserve the portable ten-level limit. A payload that previously
            // fitted at depth two gets the same depth in a local definition.
            if (PlanningSchemaReferences.Walk(value, "", 0).Any(item => item.Path.Count(c => c == '/') >= 14))
            {
                var definitions = (schema["$defs"] ??= new JsonObject()).AsObject();
                var key = "choice_" + action.Field;
                while (definitions.ContainsKey(key)) key += "_";
                definitions[key] = value;
                value = PlanningSchemas.Ref(key);
            }
            var choice = PlanningSchemas.Object((action.Field, value));
            var companion = action.Field switch { "extension" => "commitments", "rollbackTask" => "rollbackReason", _ => null };
            if (companion is not null && fields[companion] is { } member)
            {
                choice["properties"]![companion] = member.DeepClone();
                choice["required"]!.AsArray().Add((JsonNode)JsonValue.Create(companion)!);
            }
            alternatives.Add((JsonNode)choice);
        }
        foreach (var key in fields.Select(pair => pair.Key).ToList())
            if (actions.Any(action => action.Field == key) || key is "commitments" or "rollbackReason" ||
                fields[key]?["type"]?.ToString() == "null") fields.Remove(key);
        fields[Field] = new JsonObject { ["anyOf"] = alternatives };
        RequireFields(schema, fields);
    }

    private static void RequireFields(JsonObject schema, JsonObject fields) =>
        schema["required"] = new JsonArray(fields.Select(pair => (JsonNode?)JsonValue.Create(pair.Key)).ToArray());

    // Restore only the schema view consumed by the existing coordinator.
    // The exact received value is validated and journaled before decoding.
    internal static JsonNode CanonicalSchema(JsonNode schema)
    {
        if (schema["properties"]?[Field]?["anyOf"] is not JsonArray alternatives) return schema;
        var fields = schema["properties"]!.AsObject();
        fields.Remove(Field);
        foreach (var choice in alternatives)
            foreach (var pair in choice!["properties"]!.AsObject())
            {
                var member = pair.Value!;
                if (member["$ref"]?.ToString() is { } path && path.StartsWith("#/$defs/choice_", StringComparison.Ordinal))
                    member = schema["$defs"]![path[8..]]!;
                fields.Add(pair.Key, PlanningSchemas.Nullable(member.DeepClone().AsObject()));
            }
        RequireFields(schema.AsObject(), fields);
        return schema;
    }

    internal static JsonNode CanonicalResponse(JsonNode result, JsonNode schema)
    {
        if (schema["properties"]?[Field] is null) return result;
        if (result is not JsonObject root || root[Field] is not JsonObject choice)
            throw new PlanningConflictException("The selected action is missing from its issued envelope.");
        root.Remove(Field);
        foreach (var pair in choice) root.Add(pair.Key, pair.Value?.DeepClone());
        return root;
    }
}
