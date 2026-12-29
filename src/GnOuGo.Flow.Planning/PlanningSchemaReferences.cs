using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

/// <summary>Only schema-bearing positions in declared contracts are selectable references.</summary>
internal static class PlanningSchemaReferences
{
    // The selectable vocabulary is narrower than legacy schema presentation.
    // Never use extra presentation keywords to expand evidence authority.
    internal static readonly ImmutableArray<string> Maps = ["properties", "patternProperties", "$defs", "definitions", "dependentSchemas"];
    internal static readonly ImmutableArray<string> Arrays = ["anyOf", "oneOf", "allOf", "prefixItems"];
    internal static readonly ImmutableArray<string> Children = ["items", "additionalProperties", "contains", "propertyNames", "not", "if", "then", "else", "unevaluatedProperties"];

    internal static string Escape(string value) => value.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);

    // Producer fields move into generated object/array contracts. Expand acyclic
    // local references while their authoritative root is still available, before
    // detaching or embedding them. Recursive/non-local references remain subject
    // to ordinary contract validation; they never trigger a fetch or lose a rule.
    internal static JsonObject ExpandLocalReferences(JsonObject root, JsonObject? selected = null)
    {
        var source = selected ?? root;
        if (!Walk(source, "", 0).Any(entry => entry.Schema.ContainsKey("$ref"))) return source;
        var remaining = 16384;
        return Expand(source, new HashSet<string>(StringComparer.Ordinal) { "#" });

        JsonObject Expand(JsonObject source, HashSet<string> active)
        {
            var copy = source.DeepClone().AsObject();
            var nodes = Walk(copy, "", 0).Select(entry => entry.Schema).ToArray();
            remaining -= nodes.Length;
            if (remaining < 0) throw new InvalidOperationException("Producer schema reference expansion exceeds the supported schema-node bound.");
            foreach (var node in nodes.Reverse())
            {
                if (node["$ref"] is not JsonValue value || !value.TryGetValue<string>(out var reference) ||
                    !reference.StartsWith("#/", StringComparison.Ordinal) || active.Contains(reference)) continue;
                if (active.Count >= 64) throw new InvalidOperationException("Producer schema reference expansion exceeds the supported reference depth.");
                if (Read(root, reference[1..]) is not JsonObject target) continue;
                var expanded = Expand(target, new HashSet<string>(active, StringComparer.Ordinal) { reference });
                var siblings = node.DeepClone().AsObject(); siblings.Remove("$ref");
                node.Clear();
                foreach (var (name, child) in expanded) node[name] = child?.DeepClone();
                if (siblings.Count > 0)
                {
                    node["allOf"] ??= new JsonArray();
                    node["allOf"]!.AsArray().Add((JsonNode)siblings);
                }
            }
            return copy;
        }
    }

    internal static JsonObject Resolve(PlanningSchema schema, PlanningCatalog catalog)
    {
        if (schema.Type != "string" || schema.Nullable || schema.Description is not null || schema.Enum.Count != 0 ||
            schema.Items is not null || schema.Properties.Count != 0 || schema.AdditionalProperties is not null)
            throw new InvalidOperationException("A capability schema reference cannot also declare inline constraints. Leave structural fields at their defaults.");
        var capability = catalog.Capabilities.SingleOrDefault(c => c.Id == schema.CapabilityId)
            ?? throw new InvalidOperationException("Unknown schema capability. Select a capabilityId from the supplied catalog.");
        var pointer = schema.SchemaPointer ?? "/output";
        ValidatePointer(pointer);
        var found = Entries(capability).FirstOrDefault(entry => entry.Path == pointer);
        if (found.Schema is null)
            throw new InvalidOperationException("The schema reference is unresolved. schemaPointer starts with /input or /output, followed by JSON Schema segments such as /properties/name. Data paths and /outputSchema are not schema pointers.");
        var input = pointer.StartsWith("/input", StringComparison.Ordinal);
        var result = ExpandLocalReferences(input ? capability.InputSchema : capability.OutputSchema, found.Schema).DeepClone().AsObject();
        // A detached subschema must still resolve its own references. Do not silently
        // drop/rebase constraints or borrow a different capability's definitions.
        var errors = PlanningContractValidation.ValidateSchema(result);
        if (errors.Count != 0)
            throw new InvalidOperationException("The selected schema cannot be preserved independently: " + string.Join("; ", errors));
        return result;
    }

    internal static JsonNode? Read(JsonNode? node, string pointer)
    {
        ValidatePointer(pointer);
        foreach (var part in pointer[1..].Split('/'))
        {
            var segment = part.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            node = node switch
            {
                JsonObject obj => obj[segment],
                JsonArray array when (segment == "0" || !segment.StartsWith('0')) &&
                    int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < array.Count => array[index],
                _ => null
            };
        }
        return node;
    }

    private static void ValidatePointer(string pointer)
    {
        if (!pointer.StartsWith('/')) throw new InvalidOperationException("A schema reference requires an absolute JSON pointer beginning with '/'.");
        for (var i = 0; i < pointer.Length; i++)
            if (pointer[i] == '~' && (++i == pointer.Length || pointer[i] is not ('0' or '1')))
                throw new InvalidOperationException("A JSON pointer escape must be ~0 or ~1.");
    }

    internal static IEnumerable<(string Path, JsonObject Schema)> Entries(PlanningCapability capability)
        => Walk(capability.InputSchema, "/input", 0).Concat(Walk(capability.OutputSchema, "/output", 0));

    internal static IEnumerable<(string Path, JsonObject Schema)> Walk(JsonObject schema, string path, int depth, int minimumDepth = 0)
    {
        if (depth > 32) yield break;
        if (depth >= minimumDepth) yield return (path, schema);
        foreach (var (keyword, child) in schema.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var childPath = path + "/" + Escape(keyword);
            if (child is JsonObject map && Maps.Contains(keyword))
            {
                foreach (var property in map.OrderBy(p => p.Key, StringComparer.Ordinal))
                    if (property.Value is JsonObject target)
                        foreach (var entry in Walk(target, childPath + "/" + Escape(property.Key), depth + 1, minimumDepth)) yield return entry;
            }
            else if (child is JsonArray array && Arrays.Contains(keyword))
            {
                for (var i = 0; i < array.Count; i++)
                    if (array[i] is JsonObject target)
                        foreach (var entry in Walk(target, childPath + "/" + i, depth + 1, minimumDepth)) yield return entry;
            }
            else if (child is JsonObject target && Children.Contains(keyword))
                foreach (var entry in Walk(target, childPath, depth + 1, minimumDepth)) yield return entry;
        }
    }
}
