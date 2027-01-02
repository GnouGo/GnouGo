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
            var choice = PlanningSchemas.Object((action.Field, Payload(action.Field, value)));
            var companion = action.Field switch { "extension" => "commitments", "rollbackTask" => "rollbackReason", _ => null };
            if (companion is not null && fields[companion] is { } member)
            {
                choice["properties"]![companion] = Payload(companion, member.DeepClone().AsObject());
                choice["required"]!.AsArray().Add((JsonNode)JsonValue.Create(companion)!);
            }
            alternatives.Add((JsonNode)choice);
        }
        foreach (var key in fields.Select(pair => pair.Key).ToList())
            if (actions.Any(action => action.Field == key) || key is "commitments" or "rollbackReason" ||
                fields[key]?["type"]?.ToString() == "null") fields.Remove(key);
        fields[Field] = new JsonObject { ["anyOf"] = alternatives };
        RequireFields(schema, fields);

        JsonObject Payload(string name, JsonObject value)
        {
            // root / choiceV1 / anyOf branch / payload starts at level four.
            // Count schema edges, including each array item, independently of
            // the number of segments in the corresponding JSON Pointer.
            if (!PlanningSchemaReferences.Walk(value, "", 4, minimumDepth: 11).Any()) return value;
            var definitions = (schema["$defs"] ??= new JsonObject()).AsObject();
            var key = "choice_" + name;
            while (definitions.ContainsKey(key)) key += "_";
            definitions[key] = value;
            return PlanningSchemas.Ref(key);
        }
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
                // Companions retained their original nullability in the choice.
                var restored = member.DeepClone().AsObject();
                fields.Add(pair.Key, pair.Key is "commitments" or "rollbackReason" ? restored : PlanningSchemas.Nullable(restored));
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
