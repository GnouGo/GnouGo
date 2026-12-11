using System.Text.Json;
using System.Text.Json.Nodes;

namespace GnOuGo.Flow.Planning;

internal static class PlanningBusinessReviewPresentation
{
    private const string ValueGuide = """
        In action arguments, guards, loop items and output bindings, a value can be packed as [kind,...]. Output uses [output,source,port] (null port means the whole result). Input, choice and present carry their source. Field uses [field,port,items]. Predicate, arithmetic and string_operation carry the operator then the ordered operands. Array, json, array_length, flatten and at_index carry their items list. Object carries a list of [name,value] members. String, number and boolean carry the literal. Null, item and index have no payload. Objects with named value fields keep their ordinary meaning. Interpret every expression at its owning use site.
        """;

    // Pack repeated value keys in the rendered review only. The frozen context,
    // evidence domains and repair pointers continue to use the original objects.
    internal static string CompactValues(string prompt)
    {
        var offset = prompt.LastIndexOf("\n{", StringComparison.Ordinal);
        if (offset < 0) return prompt;
        JsonObject? context;
        try { context = JsonNode.Parse(prompt[(offset + 1)..]) as JsonObject; }
        catch (JsonException) { return prompt; }
        if (context?["review"]?.ToString() is not ("current_block" or "completed_workflow")) return prompt;

        foreach (var action in (context["actions"] as JsonArray ?? []).OfType<JsonObject>())
        {
            foreach (var key in new[] { "requires", "condition", "items" }) PackField(action, key);
            PackBindings(action["arguments"]);
            PackBindings(action["outputs"]);
        }
        foreach (var scope in (context["scopes"] as JsonArray ?? []).OfType<JsonObject>())
            PackBindings(scope["outputs"]);
        PackBindings(context["publicOutputs"]);
        var compact = prompt[..offset] + "\n" + ValueGuide + "\n" + PlanningJsonTransport.Prompt(context);
        return JsonEncodedText.Encode(compact).EncodedUtf8Bytes.Length < JsonEncodedText.Encode(prompt).EncodedUtf8Bytes.Length ? compact : prompt;
    }

    private static void PackBindings(JsonNode? bindings)
    {
        foreach (var binding in (bindings as JsonArray ?? []).OfType<JsonObject>())
            PackField(binding, "value");
    }

    private static void PackField(JsonObject row, string key)
    {
        if (row[key] is { } value && Pack(value) is { } packed) row[key] = packed;
    }

    private static JsonArray? Pack(JsonNode? node)
    {
        if (node is not JsonObject value || value["kind"] is not JsonValue tag || !tag.TryGetValue<string>(out var kind))
            return null;

        string[]? fields = kind switch
        {
            "null" or "item" or "index" => [],
            "string" => ["text"],
            "number" => ["number"],
            "boolean" => ["boolean"],
            "input" or "choice" or "present" => ["source"],
            "output" => ["source", "port"],
            "field" => ["port", "items"],
            "predicate" => ["predicate", "items"],
            "arithmetic" or "string_operation" => ["text", "items"],
            "array" or "json" or "array_length" or "flatten" or "at_index" => ["items"],
            "object" => ["members"],
            _ => null
        };
        if (fields is null || fields.Any(key => !value.ContainsKey(key)))
            return null;
        if (value.Count != fields.Length + 1 && !(kind == "flatten" && HasOnlyCollectionFields(value)))
            return null;

        var result = new JsonArray(kind);
        foreach (var key in fields)
        {
            var field = value[key];
            if (key == "items")
            {
                if (field is not JsonArray items) return null;
                field = new JsonArray(items.Select(PackItem).ToArray());
            }
            else if (key == "members")
            {
                if (field is not JsonArray members ||
                    !members.All(member => member is JsonObject { Count: 2 } obj && obj.ContainsKey("name") && obj.ContainsKey("value")))
                    return null;
                field = new JsonArray(members.Select(member => (JsonNode)new JsonArray(member!["name"]?.DeepClone(), PackItem(member["value"]))).ToArray());
            }
            else field = field?.DeepClone();
            result.Add(field);
        }
        return result;
    }

    private static JsonNode? PackItem(JsonNode? item) => (JsonNode?)Pack(item) ?? item?.DeepClone();

    // Historic review projections serialize every TaskValue slot on flatten.
    private static bool HasOnlyCollectionFields(JsonObject value) => value.All(field => field.Key switch
    {
        "kind" or "items" => true,
        "members" => field.Value is JsonArray { Count: 0 },
        "text" or "number" or "boolean" or "source" or "port" or "predicate" => field.Value is null,
        _ => false
    });
}
