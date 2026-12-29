using System.Text;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
namespace GnOuGo.Flow.Planning;

internal static class PlanningJsonTransport
{
    internal static JsonNode? Canonical(JsonNode? value) => value switch
    {
        JsonObject obj => new JsonObject(obj.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, Canonical(pair.Value)))),
        JsonArray array => new JsonArray(array.Select(Canonical).ToArray()),
        _ => value?.DeepClone()
    };

    // This is a view of the existing DTO, not a second plan. Drop only irrelevant
    // representation defaults; round-tripping must preserve every semantic slot.
    internal static JsonNode? TaskPlanPrompt(TaskPlan? plan)
    {
        if (plan is null) return null;
        return TaskPlanPart(JsonSerializer.SerializeToNode(plan, PlanningJsonContext.Default.TaskPlan));
    }

    // Read-only representation defaults are independent of plans and tenants.
    private static readonly JsonObject TaskDefaults = JsonSerializer.SerializeToNode(new PlanTask(), PlanningJsonContext.Default.PlanTask)!.AsObject();
    private static readonly JsonObject ValueDefaults = JsonSerializer.SerializeToNode(new TaskValue(), PlanningJsonContext.Default.TaskValue)!.AsObject();
    private static readonly JsonObject TypeDefaults = JsonSerializer.SerializeToNode(new TaskType(), PlanningJsonContext.Default.TaskType)!.AsObject();

    // Checkpoint witnesses retain the existing representation. Reviews can omit the default slots of indexed reads.
    internal static JsonNode? TaskPlanPart(JsonNode? value) => TaskPlanPart(value, compactReviewedArrays: false);

    internal static JsonNode? TaskPlanPart(JsonNode? value, bool compactReviewedArrays)
    {
        var node = value?.DeepClone();
        Trim(node);
        return node;
        void Trim(JsonNode? node)
        {
            if (node is JsonArray array) { foreach (var child in array) Trim(child); return; }
            if (node is not JsonObject obj) return;
            var kind = obj["kind"]?.ToString();
            string[]? fields = null; JsonObject? defaults = null;
            if (obj.ContainsKey("id") && kind is not null)
            {
                fields = kind switch
                {
                    "operation" => ["operation", "inputs"], "value" => ["outputs"], "transform" => ["inputs", "resultType"],
                    "sequence" => ["body"], "conditional" => ["condition", "body", "otherwise"],
                    "parallel" => ["branches", "maxConcurrency"], "foreach" => ["items", "body", "parallel", "maxItems", "maxConcurrency"],
                    "call" => ["group", "inputs"], _ => null
                };
                if (fields is not null) fields = ["id", "kind", "objective", "dependsOn", ..fields];
                defaults = TaskDefaults;
            }
            else if (obj.ContainsKey("members") && kind is not null)
            {
                fields = kind switch
                {
                    "null" or "item" or "index" => [], "string" => ["text"], "number" => ["number"], "boolean" => ["boolean"],
                    "object" => ["members"], "array" or "json" => ["items"], "input" or "choice" or "present" => ["source"],
                    "array_length" or "at_index" when compactReviewedArrays => ["items"],
                    "output" => ["source", "port"], "field" => ["items", "port"], "predicate" => ["predicate", "items"], "arithmetic" or "string_operation" => ["text", "items"], _ => null
                };
                if (fields is not null) fields = ["kind", ..fields];
                defaults = ValueDefaults;
            }
            else if (obj.ContainsKey("fields") && kind is not null)
            {
                fields = kind switch { "array" => ["kind", "nullable", "items"], "object" => ["kind", "nullable", "fields"],
                    "string" => ["kind", "nullable", "enum"], "number" or "integer" or "boolean" or "any" => ["kind", "nullable"], _ => null };
                defaults = TypeDefaults;
                if (JsonNode.DeepEquals(obj["nullable"], defaults["nullable"])) obj.Remove("nullable");
                // The short array shape omits both bounds. When either bound is
                // present the strict bounded shape carries both, using null for its absent partner.
                if (kind == "array" && (obj.ContainsKey("minItems") || obj.ContainsKey("maxItems")))
                { obj.TryAdd("minItems", null); obj.TryAdd("maxItems", null); }
            }
            else if (obj.ContainsKey("id") && obj.ContainsKey("description") && obj["execution"] is not null)
            {
                foreach (var key in new[] { "execution", "always", "conditional", "coverage", "operation" }) obj.Remove(key);
            }
            else if (obj.ContainsKey("name") && obj["type"] is JsonObject)
            {
                if (obj["required"] is JsonValue flag && flag.TryGetValue<bool>(out var required) && required) obj.Remove("required");
                if (obj["default"] is null) obj.Remove("default");
            }
            if (fields is not null && defaults is not null)
                foreach (var (key, value) in obj.ToArray())
                    if (!fields.Contains(key, StringComparer.Ordinal) && defaults.ContainsKey(key) && JsonNode.DeepEquals(value, defaults[key])) obj.Remove(key);
            foreach (var child in obj.Select(p => p.Value)) Trim(child);
        }
    }

    // Prompt JSON is model input, never HTML. Literal Unicode avoids expanding business text into escape sequences.
    internal static string Prompt(JsonNode value) => value.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    internal static JsonArray Diagnostics(IEnumerable<PlanningDiagnostic> diagnostics) => new(diagnostics
        .GroupBy(d => (d.Code, d.Message, d.Required, d.ValidationStage, d.Rule,
            Prerequisite: d.Prerequisite is null ? null : JsonSerializer.Serialize(d.Prerequisite, PlanningJsonContext.Default.PlanningPrerequisiteContext))).Select(group =>
        {
            var item = new JsonObject { ["code"] = group.Key.Code, ["message"] = group.Key.Message,
                ["locations"] = new JsonArray(group.Select(d => d.Location).Distinct(StringComparer.Ordinal).Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()),
                ["required"] = group.Key.Required };
            if (group.Key.ValidationStage is not null) item["validationStage"] = group.Key.ValidationStage;
            if (group.Key.Rule is not null) item["rule"] = group.Key.Rule;
            if (group.Key.Prerequisite is not null) item["prerequisite"] = JsonNode.Parse(group.Key.Prerequisite);
            return (JsonNode)item;
        }).ToArray());
    internal static PlanningValue Literal(JsonNode? json) => json switch
    {
        null => new(),
        JsonObject obj => new() { Kind = "object", Members = obj.Select(p => new PlanningMember(p.Key, Literal(p.Value))).ToList() },
        JsonArray array => new() { Kind = "array", Items = array.Select(Literal).ToList() },
        JsonValue value when value.TryGetValue<string>(out var text) => new() { Kind = "string", Text = text },
        JsonValue value when value.TryGetValue<bool>(out var boolean) => new() { Kind = "boolean", Boolean = boolean },
        JsonValue value => new() { Kind = "number", Number = double.Parse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture) },
        _ => throw new InvalidOperationException("Unsupported literal.")
    };

    public static int EstimateInputTokens(string prompt, JsonObject schema) => checked((Encoding.UTF8.GetByteCount(prompt) + Encoding.UTF8.GetByteCount(schema.ToJsonString()) + 2) / 3 + 256);
}
