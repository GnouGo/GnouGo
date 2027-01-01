using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
namespace GnOuGo.Flow.Planning;

/// <summary>The model sees business tasks and ports, never executor graph plumbing.</summary>
internal static class PlanningSchemas
{
    internal static JsonObject RepairSchema(PlanningSession state) => RepairSchema(state, out _, out _);

    internal static JsonObject RepairSchema(PlanningSession state, out IReadOnlyList<PlanningRepairPatch.Slot> slots,
        out string authority, TaskValue? guardObservation = null)
    {
        if (!PlanningRepairPatch.Active(state))
            throw new PlanningConflictException("Typed repair requires an existing plan and exact edit authority.");
        return PlanningRepairPatch.Schema(state, PlanningRepairPatch.Template(state), out slots, out authority, guardObservation: guardObservation);
    }

    // A shared semantic type grammar for compiler/repair tooling. This is not a
    // model response envelope and contains no discovery or requirement actions.
    internal static JsonObject TaskPlanGrammar(PlanningSession state)
    {
        var definitions = SemanticDefinitions(PlanningTokenThresholds.OptimizationAdvisory(state.Request));
        definitions["task"] = Tasks(state, definitions);
        var grammar = definitions["plan"]!.DeepClone().AsObject();
        grammar["$defs"] = definitions;
        return grammar;
    }

    // Shared semantic grammar only: no discovery actions, requirement capture,
    // operation catalog traversal or unrelated task alternatives.
    internal static JsonObject ConstructionDefinitions(PlanningSession state)
    {
        var definitions = SemanticDefinitions(PlanningTokenThresholds.OptimizationAdvisory(state.Request));
        definitions.Remove("plan");
        definitions["task"] = new JsonObject { ["anyOf"] = new JsonArray() };
        return definitions;
    }

    private static JsonObject SemanticDefinitions(bool diagnostic)
    {
        var definitions = new JsonObject
        {
            // Preserve the semantic definition used to fingerprint issued repair authority.
            ["id"] = Identity(), ["goal"] = new JsonObject { ["type"] = "string", ["pattern"] = @"\S" },
            ["identities"] = Array(Identity()),
            ["value"] = new JsonObject { ["anyOf"] = new JsonArray(
                Object(("kind", Enum("null"))), Object(("kind", Enum("string")), ("text", String())),
                Object(("kind", Enum("number")), ("number", Type("number"))), Object(("kind", Enum("boolean")), ("boolean", Type("boolean"))),
                Object(("kind", Enum("object")), ("members", Array(Ref("output")))),
                Object(("kind", Enum("array")), ("items", Array(Ref("value")))),
                Described(Object(("kind", Enum("json", "flatten")), ("items", Array(Ref("value"), 1, 1))), "json encodes one value; flatten concatenates one typed array-of-arrays level in order."),
                Described(Object(("kind", Enum("array_length")), ("items", Array(Ref("value"), 1, 1))), "Count the actual elements of one nonnullable array, including repeated values. Use in exact-count guards."),
                Described(Object(("kind", Enum("at_index")), ("items", Array(Ref("value"), 2, 2))), "Select one typed array element by zero-based integer position. A missing position fails."),
                Described(Object(("kind", Enum("field")), ("items", Array(Ref("value"), 1, 1)), ("port", Ref("goal"))), "Select one literal declared field from a typed object/item; nest for nested fields."),
                Described(Object(("kind", Enum("lookup")), ("port", Ref("goal")), ("items", Array(Ref("value"), 2, 2))),
                    "items=[records,IDs]; port=key. Preserve order/repeats; reject missing/ambiguous IDs."),
                Object(("kind", Enum("input")), ("source", String())),
                Object(("kind", Enum("choice", "present")), ("source", Ref("id"))),
                Object(("kind", Enum("output")), ("source", Ref("id")), ("port", Nullable(String()))),
                Object(("kind", Enum("item", "index"))),
                Object(("kind", Enum("arithmetic")), ("text", Enum("negate")), ("items", Array(Ref("value"), 1, 1))),
                Object(("kind", Enum("arithmetic")), ("text", Enum("add", "subtract", "multiply", "divide", "remainder")), ("items", Array(Ref("value"), 2, 2))),
                Described(Object(("kind", Enum("string_operation")), ("text", Enum("concat")), ("items", Array(Ref("value"), 2, 16))), "Concatenate established nonnullable strings in order, without coercion or interpolation."),
                Described(Object(("kind", Enum("string_operation")), ("text", Enum("uri_component")), ("items", Array(Ref("value"), 1, 1))), "Encode one nonnullable string as a URI component using encodeURIComponent; this does not validate or authorize a URL."),
                Object(("kind", Enum("predicate")), ("predicate", Enum("not")), ("items", Array(Ref("guard"), 1, 1))),
                Object(("kind", Enum("predicate")), ("predicate", Enum("and", "or")), ("items", Array(Ref("guard"), 2, 2))),
                Object(("kind", Enum("predicate")), ("predicate", Enum("equal", "not_equal", "less", "less_equal", "greater", "greater_equal")), ("items", Array(Ref("value"), 2, 2)))) },
            ["literal"] = new JsonObject { ["anyOf"] = new JsonArray(
                Object(("kind", Enum("null"))), Object(("kind", Enum("string")), ("text", String())),
                Object(("kind", Enum("number")), ("number", Type("number"))), Object(("kind", Enum("boolean")), ("boolean", Type("boolean"))),
                Object(("kind", Enum("object")), ("members", Array(Object(("name", String()), ("value", Ref("literal")))))),
                Object(("kind", Enum("array")), ("items", Array(Ref("literal"))))) },
            ["businessType"] = BusinessTypes(transform: false, diagnostic),
            ["field"] = Input(objectField: true),
            ["resultType"] = BusinessTypes(transform: true, diagnostic),
            ["resultField"] = Object(("name", Ref("goal")), ("type", Ref("resultType"))),
            ["input"] = Described(Input(objectField: false), "Omitted required=true/default=absent. Declare inputs once."),
            ["output"] = Object(("name", String()), ("value", Ref("value"))),
            ["plan"] = Object(("inputs", Array(Ref("input"))), ("root", Ref("scope")), ("groups", Array(Ref("group"))), ("choices", Array(Ref("choice")))),
            ["scope"] = Object(("tasks", Array(Ref("task"))), ("outputs", Array(Ref("output"))), ("always", Array(Ref("task")))),
            ["group"] = Object(("id", Ref("id")), ("inputs", Array(Ref("input"))), ("body", Ref("scope"))),
            ["choice"] = Object(("id", Ref("id")), ("question", Ref("goal")), ("type", Ref("businessType")),
                ("alternatives", Array(Object(("id", Ref("goal")), ("description", String()), ("value", Ref("literal"))), 2)),
                ("recommended", String()))
        };
        // Task requirements, conditions and logical operands consume the same boolean binding contract.
        // Equality still compares ordinary values, including the explicit null literal.
        definitions["guard"] = PlanningBindingSchemas.For(Type("boolean"), definitions, constrainResult: true);
        return definitions;
    }

    internal static JsonObject Compact(JsonObject root, bool preserveDescriptions = false)
    {
        // Contract descriptions already accompany the admitted operations in the
        // prompt. Remove only schema annotations, never properties named description.
        if (!preserveDescriptions)
            foreach (var (_, schema) in PlanningSchemaReferences.Walk(root, "", 0)) schema.Remove("description");
        var definitions = root["$defs"]!.AsObject();
        ShareRepeatedSchemas(root, definitions);
        for (var pass = 0; pass < 3; pass++) { ShareRepeatedSchemas(root, definitions, 30); ResolveDefinitions(root, definitions); }
        CompactDefinitionNames(root, definitions);
        return root;
    }

    internal static JsonObject Clarifications(bool diagnostic = false, bool authority = false)
    {
        // Keep the permission fingerprint stable for previously issued repairs.
        JsonObject RequiredText() => authority ? new JsonObject { ["type"] = "string", ["pattern"] = @"\S" } : Nonblank();
        JsonObject Question(int minimum, int? maximum, JsonObject recommended) => Object(
            ("id", RequiredText()), ("question", RequiredText()),
            ("alternatives", Array(Object(("id", RequiredText()), ("description", RequiredText())), minimum, maximum)),
            ("recommended", recommended));
        return Array(new JsonObject { ["anyOf"] = new JsonArray(
            Question(0, 0, Type("null")), Question(2, diagnostic ? null : 3, RequiredText())) }, 1, diagnostic ? null : 3);
    }

    internal static void CompactDefinitionNames(JsonObject root, JsonObject definitions, string prefix = "")
    {
        var names = definitions.Select((p, i) => (p.Key, Name: prefix + i.ToString("x", System.Globalization.CultureInfo.InvariantCulture)))
            .ToDictionary(p => p.Key, p => p.Name, StringComparer.Ordinal);
        Visit(root, obj =>
        {
            if (obj["$ref"]?.ToString() is { } reference && reference.StartsWith("#/$defs/", StringComparison.Ordinal))
                obj["$ref"] = "#/$defs/" + names[reference[8..]];
        });
        var renamed = definitions.Select(p => (Name: names[p.Key], p.Value)).ToArray();
        definitions.Clear(); foreach (var (name, value) in renamed) definitions.Add(name, value);
    }

    // Visit schema positions only. Instance data (including const, enum,
    // default and examples) may itself contain keys like $ref and anyOf.
    internal static void Visit(JsonNode? node, Action<JsonObject> inspect, JsonObject? skip = null)
    {
        if (node is not JsonObject schema) return;
        foreach (var (key, value) in schema)
        {
            if (value is null || value == skip) continue;
            if (PlanningSchemaReferences.Maps.Contains(key) || key == "dependencies")
            {
                if (value is JsonObject map) foreach (var (_, child) in map) Visit(child, inspect, skip);
            }
            else if (PlanningSchemaReferences.Arrays.Contains(key) || PlanningSchemaReferences.Children.Contains(key) ||
                key is "additionalItems" or "unevaluatedItems" or "contentSchema")
            {
                if (value is JsonArray array) foreach (var item in array) Visit(item, inspect, skip);
                else Visit(value, inspect, skip);
            }
        }
        inspect(schema);
    }

    // Follow only reachable references. Collapse aliases while walking the
    // dependency graph so unused recursive definitions never need a second scan.
    internal static void ResolveDefinitions(JsonObject root, JsonObject definitions)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        Visit(root, Resolve, definitions);
        foreach (var name in definitions.Select(pair => pair.Key).Where(key => !used.Contains(key)).ToArray()) definitions.Remove(name);

        void Resolve(JsonObject obj)
        {
            if (obj["$ref"]?.ToString() is not { } reference) return;
            var hops = 0;
            while (reference.StartsWith("#/$defs/", StringComparison.Ordinal) &&
                definitions[reference[8..]] is JsonObject { Count: 1 } alias && alias["$ref"]?.ToString() is { } next &&
                hops++ < definitions.Count) reference = next;
            obj["$ref"] = reference;
            if (reference.StartsWith("#/$defs/", StringComparison.Ordinal) && used.Add(reference[8..]))
                Visit(definitions[reference[8..]], Resolve);
        }
    }

    // Lossless JSON Schema factoring keeps per-operation domains affordable.
    // DTO values and contract checks do not change; only duplicate wire schemas do.
    internal static void ShareRepeatedSchemas(JsonObject root, JsonObject definitions, int minimumSize = 80,
        IEnumerable<JsonObject>? schemaNodes = null)
    {
        var nodes = new List<JsonObject>();
        if (schemaNodes is not null) nodes.AddRange(schemaNodes);
        else Visit(root, obj =>
        {
            if ((obj["type"] is JsonValue || obj["anyOf"] is JsonArray) && obj["properties"]?["dependsOn"] is null &&
                !(obj.Parent is JsonObject && obj.GetPropertyName() is "kind" or "slot" or "action")) nodes.Add(obj);
        });
        var groups = nodes.GroupBy(n => n.ToJsonString(), StringComparer.Ordinal).Where(g => g.Count() > 1 && g.Key.Length > minimumSize)
            .OrderByDescending(g => g.Key.Length).ThenBy(g => g.Key, StringComparer.Ordinal).ToArray();
        foreach (var group in groups)
        {
            // Factoring a parent detaches its old children. Count only live sites.
            var attached = group.Where(node => ReferenceEquals(node.Root, root)).ToArray();
            if (attached.Length < 2) continue;
            var schema = attached[0]; var ordinal = definitions.Count;
            while (definitions.ContainsKey("s" + ordinal)) ordinal++;
            var name = "s" + ordinal;
            JsonObject Reference() => new() { ["$ref"] = "#/$defs/" + name };
            var referenceLength = Reference().ToJsonString().Length;
            var size = group.Key.Length;
            if ((size - referenceLength) * attached.Length <= size + name.Length + 4) continue;
            definitions[name] = schema.DeepClone();
            foreach (var node in attached)
                if (node.Parent is JsonArray array) array[node.GetElementIndex()] = Reference();
                else node.Parent![node.GetPropertyName()] = Reference();
        }
    }
    // Omitted flags use the existing DTO defaults. Every actual business value stays explicit.
    private static JsonObject BusinessTypes(bool transform, bool diagnostic)
    {
        var alternatives = new List<JsonNode?>();
        foreach (var nullable in new[] { false, true })
        {
            JsonObject Shape(params (string Name, JsonObject Schema)[] fields) => Object(nullable ? [..fields, ("nullable", Boolean(true))] : fields);
            var nested = transform ? "resultType" : "businessType";
            alternatives.AddRange(ArrayTypeShapes(nested, nullable ? Boolean(true) : null));
            alternatives.Add(Shape(("kind", Enum("object")), ("fields", Array(Ref(transform ? "resultField" : "field")))));
            alternatives.Add(Shape(("kind", Enum("string")), ("enum", Array(String(), 1, diagnostic ? null : 256))));
            alternatives.Add(Shape(("kind", transform ? Enum("string", "number", "integer", "boolean") : Enum("string", "number", "integer", "boolean", "any"))));
        }
        return new() { ["anyOf"] = new JsonArray(alternatives.ToArray()) };
    }

    internal static IEnumerable<JsonObject> ArrayTypeShapes(string nested, JsonObject? nullable)
    {
        // Prefer the complete shape when projecting an existing declaration with bounds.
        foreach (var withBounds in new[] { true, false })
        {
            var fields = new List<(string, JsonObject)> { ("kind", Enum("array")) };
            if (nullable is not null) fields.Add(("nullable", nullable.DeepClone().AsObject()));
            if (withBounds)
            {
                fields.Add(("minItems", Nullable(Integer(0, int.MaxValue))));
                fields.Add(("maxItems", Described(Nullable(Integer(0, int.MaxValue)),
                    "Maximum array length: null leaves the upper bound unspecified; 0 permits only an empty array.")));
            }
            // The next property distinguishes the two wire shapes before the recursive child.
            fields.Add(("items", Ref(nested)));
            yield return Object(fields.ToArray());
        }
    }

    private static JsonObject Input(bool objectField)
    {
        var alternatives = new List<JsonNode?>();
        foreach (var required in new[] { true, false })
            foreach (var hasDefault in new[] { false, true })
            {
                if (!objectField && !required && !hasDefault) continue;
                var fields = new List<(string Name, JsonObject Schema)> { ("name", String()), ("type", Ref("businessType")) };
                if (!required) fields.Add(("required", Boolean(false)));
                if (hasDefault) fields.Add(("default", Ref("literal")));
                alternatives.Add(Object(fields.ToArray()));
            }
        return new() { ["anyOf"] = new JsonArray(alternatives.ToArray()) };
    }

    private static JsonObject Boolean(bool value) => new() { ["type"] = "boolean", ["enum"] = new JsonArray(value) };
    private static JsonObject TaskShape(string kind, params (string Name, JsonObject Schema)[] fields) =>
        Object(new (string Name, JsonObject Schema)[]
        { ("id", Ref("id")), ("kind", Enum(kind)), ("objective", Ref("goal")), ("dependsOn", Ref("identities")),
          ("requires", Nullable(Ref("guard"))) }.Concat(fields).ToArray());

    private static JsonObject Tasks(PlanningSession state, JsonObject definitions)
    {
        var operations = OperationTasks(state, definitions);
        return new() { ["anyOf"] = new JsonArray(operations.Concat(TaskShapes(state, null)).ToArray()) };
    }

    internal static IEnumerable<JsonNode?> TaskShapes(PlanningSession state, string? kind, bool compactDraft = false)
    {
        if (kind is null or "value")
            yield return Described(TaskShape("value", ("outputs", Array(Ref("output")))), "Copies/assembles values; objectives do not compute.");
        if (kind is null or "transform")
        {
            var input = Described(Ref("id"), "Exact named binding in this task's inputs.");
            var each = compactDraft ? Object(("input", input)) :
                Object(("input", input), ("output", Described(Ref("id"), "Exact name of the sole array result field.")));
            yield return Described(TaskShape("transform", ("mode", Enum("extract")),
                ("each", each), ("inputs", NonEmptyArray(Ref("output"))),
                ("resultType", Object(("kind", Enum("object")), ("fields", Array(Object(("name", Ref(compactDraft ? "id" : "goal")),
                    ("type", new JsonObject { ["anyOf"] = new JsonArray(ArrayTypeShapes("resultType", null).Cast<JsonNode?>().ToArray()) })), 1, 1))))),
                "Independent extraction: each names one collection input and the sole array result field. Produce one result per item in order. Group related fields from the same item in one result object. Preserve nested arrays. No global comparison, filtering or implicit flattening. Shared inputs are read-only. Mapping examples are bounded; " +
                "all items are checked under the configured shared runtime budget; unresolved items may require specialization.");
            yield return Described(TaskShape("transform", ("mode", Enum("extract", "interpret")), ("inputs", NonEmptyArray(Ref("output"))),
                ("resultType", Object(("kind", Enum("object")), ("fields", NonEmptyArray(Ref("resultField")))))),
                "Extract observed fields across the whole input. A missing required capture fails extraction. Omit invented validity flags and fallback values. Use predicates for validation, compose derived strings at the consumer with string_operation concat, use interpret for judgments, and each for one result per item.");
        }
        if (kind is null or "sequence") yield return TaskShape("sequence", ("body", Ref("scope")));
        if (kind is null or "conditional") yield return TaskShape("conditional", ("condition", Ref("guard")), ("body", Ref("scope")), ("otherwise", Ref("scope")));
        if (kind is null or "parallel") yield return TaskShape("parallel", ("branches", Array(Ref("scope"), 2)), ("maxConcurrency", Integer(1, 100)));
        if (kind is null or "foreach")
            yield return TaskShape("foreach", ("items", Ref("value")), (compactDraft ? "itemLimit" : "maxItems", Described(Integer(1, TaskPlanCompiler.MaximumIterationItems),
                "TOTAL iteration ceiling, not a nonempty guarantee; declare array cardinality in its type.")), ("parallel", Type("boolean")),
                ("maxConcurrency", Integer(1, 100)), ("body", Ref("scope")));
        if (kind is null or "call") yield return TaskShape("call", ("group", Ref("id")), ("inputs", Array(Ref("output"))));
    }
    private static IEnumerable<JsonNode?> OperationTasks(PlanningSession state, JsonObject definitions)
    {
        var fixedOperations = TaskPlanRevisions.FixedOperations(state)
            ? TaskPlanRevisions.Tasks(state.Plan!).Where(t => t.Kind == "operation").Select(t => t.Operation).ToHashSet(StringComparer.Ordinal) : null;
        var resolved = (state.Catalog?.Capabilities ?? []).Concat(state.Discovery.Resolved).DistinctBy(c => (c.Id, c.Version))
            .Where(c => state.Catalog!.AllowedStepTypes.Contains(c.StepType) && !state.Catalog.Policy.DeniedCapabilityIds.Contains(c.Id))
            .GroupBy(c => TaskOperations.Id(c), StringComparer.Ordinal).Where(g => g.Count() == 1 && TaskOperations.Validate(g.First()).Count == 0)
            .Select(group => (Capability: group.First(), Operation: PlanningCapabilityArguments.Editable(group.First())))
            .Where(item => fixedOperations is null || fixedOperations.Contains(item.Operation.Id))
            .OrderBy(item => item.Operation.Id, StringComparer.Ordinal);
        var operations = resolved.Select(item => (item.Operation.Id, Inputs: OperationInputs(item.Capability,
            item.Operation.Inputs.OrderBy(port => port.Name, StringComparer.Ordinal), definitions)));
        foreach (var group in operations.GroupBy(o => o.Inputs.ToJsonString(), StringComparer.Ordinal))
            yield return OperationTask(Enum(group.Select(o => o.Id).ToArray()), group.First().Inputs);
    }

    internal static JsonObject OperationTask(JsonObject ids, JsonObject inputs) =>
        TaskShape("operation", ("operation", ids), ("inputs", inputs));

    // Callers choose the visible ports. Group only after applying this capability's
    // literal, workspace and artifact provenance constraints to each port.
    internal static JsonObject OperationInputs(PlanningCapability capability, IEnumerable<OperationPort> ports, JsonObject definitions)
    {
        var bindings = ports.Select(port => (port.Name, Value: PlanningBindingSchemas.ForOperation(capability, port, definitions)))
            .GroupBy(port => port.Value.ToJsonString(), StringComparer.Ordinal)
            .Select(group => (JsonNode)Object(("name", Enum(group.Select(port => port.Name).ToArray())), ("value", group.First().Value))).ToArray();
        if (bindings.Length == 0) return Array(String(), 0, 0);
        return Array(bindings.Length == 1 ? bindings[0].AsObject() : new JsonObject { ["anyOf"] = new JsonArray(bindings) });
    }

    private static JsonObject Described(JsonObject schema, string description) { schema["description"] = description; return schema; }
    private static JsonObject Identity() => new() { ["type"] = "string", ["pattern"] = TaskPlanCompiler.IdentityPattern };
    // Make the entire string explicit. A grammar that consumes the pattern as
    // a full match must still allow multi-character names and questions.
    internal static JsonObject Nonblank() => new() { ["type"] = "string", ["pattern"] = @"^\s*\S(.|\n)*$" };
    internal static JsonObject Integer(int minimum, int maximum) => new() { ["type"] = "integer", ["minimum"] = minimum, ["maximum"] = maximum };
    internal static JsonObject String() => Type("string");
    internal static JsonObject Type(string type) => new() { ["type"] = type };
    internal static JsonObject Enum(params string[] values) => new() { ["type"] = "string", ["enum"] = new JsonArray(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()) };
    internal static JsonObject Ref(string name) => new() { ["$ref"] = "#/$defs/" + name };
    internal static JsonObject Nullable(JsonObject schema) => new() { ["anyOf"] = new JsonArray(schema, Type("null")) };
    internal static JsonObject Array(JsonObject item, int? minimum = null, int? maximum = null)
    {
        var schema = new JsonObject { ["type"] = "array", ["items"] = item };
        if (minimum is { } min) schema["minItems"] = min;
        if (maximum is { } max) schema["maxItems"] = max;
        return schema;
    }
    internal static JsonObject NonEmptyArray(JsonObject item) { var array = Array(item); array["minItems"] = 1; return array; }
    internal static JsonObject Object(params (string Name, JsonObject Schema)[] fields) => new()
    {
        ["type"] = "object", ["properties"] = new JsonObject(fields.Select(f => new KeyValuePair<string, JsonNode?>(f.Name, f.Schema))),
        ["required"] = new JsonArray(fields.Select(f => (JsonNode?)JsonValue.Create(f.Name)).ToArray()), ["additionalProperties"] = false
    };
}
