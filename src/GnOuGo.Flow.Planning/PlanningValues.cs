using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
namespace GnOuGo.Flow.Planning;
internal static class PlanningValues
{
    internal static PlanningValue? ReadGuard(PlanningValue value)
    {
        // Presence is safe even when the producer did not run.
        if (value.Kind == "present") return null;
        if (value.Kind == "output") return new() { Kind = "present", Source = value.Source };
        if (value.Kind == "predicate" && value.Text is "and" or "or" && value.Items.Count == 2)
        {
            var left = ReadGuard(value.Items[0]); var right = ReadGuard(value.Items[1]);
            if (right is null) return left;
            // Only require the right operand when short-circuit evaluation reaches it.
            var test = value.Text == "and" ? Predicate("not", value.Items[0]) : value.Items[0];
            return And(left, Predicate("or", test, right));
        }
        return value.Members.Select(m => ReadGuard(m.Value)).Concat(value.Items.Select(ReadGuard)).Aggregate((PlanningValue?)null, And);
    }

    internal static PlanningValue? And(PlanningValue? left, PlanningValue? right) => left is null ? right :
        right is null || Same(left, right) ? left : Predicate("and", left, right);
    internal static bool Same(PlanningValue left, PlanningValue right)
    {
        // A wide, shallow input can produce a temporary read guard deeper than
        // the persisted JSON format. Compare the tree without serializing it.
        var pending = new Stack<(PlanningValue Left, PlanningValue Right)>();
        pending.Push((left, right));
        while (pending.TryPop(out var pair))
        {
            var (a, b) = pair;
            if (ReferenceEquals(a, b)) continue;
            if (a.Kind != b.Kind || a.Text != b.Text || a.Boolean != b.Boolean ||
                a.Source != b.Source || a.ResultChannel != b.ResultChannel ||
                a.Members.Count != b.Members.Count || a.Items.Count != b.Items.Count ||
                !a.Path.SequenceEqual(b.Path) || !JsonNode.DeepEquals(a.NumberToken, b.NumberToken))
                return false;
            for (var i = 0; i < a.Members.Count; i++)
            {
                if (a.Members[i].Name != b.Members[i].Name) return false;
                pending.Push((a.Members[i].Value, b.Members[i].Value));
            }
            for (var i = 0; i < a.Items.Count; i++) pending.Push((a.Items[i], b.Items[i]));
        }
        return true;
    }
    internal static bool ContainsGuard(PlanningValue? guard, PlanningValue required) => guard is not null &&
        (Same(guard, required) || guard.Kind == "predicate" && guard.Text == "and" && guard.Items.Any(v => ContainsGuard(v, required)));

    internal const string Omitted = "omitted";
    internal static PlanningValue Predicate(string operation, params PlanningValue[] operands)
        => new() { Kind = "predicate", Text = operation, Items = operands.ToList() };

    internal static string ArithmeticOperator(string? operation) => operation switch
    {
        "add" => "+", "subtract" or "negate" => "-", "multiply" => "*", "divide" => "/", "remainder" => "%",
        _ => throw new InvalidOperationException("Unknown typed arithmetic operator.")
    };

    internal static string PredicateOperator(string? operation) => operation switch
    {
        "not" => "!", "and" => "&&", "or" => "||", "equal" => "===", "not_equal" => "!==",
        "less" => "<", "less_equal" => "<=", "greater" => ">", "greater_equal" => ">=",
        _ => throw new InvalidOperationException("Unknown typed predicate.")
    };

    internal static JsonObject ComputationContract(PlanningValue value, Func<PlanningValue, JsonObject?> resolve, bool integerArithmetic = true)
    {
        if (value.Source is not null || value.ResultChannel is not null || value.Path.Count != 0 || value.Members.Count != 0 ||
            value.Number is not null || value.Boolean is not null)
            throw new InvalidOperationException("A typed computation contains unsupported fields.");
        if (value.Kind == "object_view")
        {
            if (value.Text is null && value.Items is [var source, var shape] &&
                resolve(source) is { } original && PlanningGraphValidation.IsLiteral(shape) &&
                PlanningGraphValidation.Literal(shape) is JsonObject fields && PlanningObjectView.Contract(original, fields) is { } view)
                return view;
            throw new InvalidOperationException("The selected object fields must have an exact source contract.");
        }
        if (value.Kind == "json")
        {
            if (value.Text is not null || value.Items.Count != 1 || resolve(value.Items[0]) is null)
                throw new InvalidOperationException("JSON encoding requires exactly one established value.");
            return new() { ["type"] = "string" };
        }
        if (value.Kind == "array_length")
        {
            if (value.Text is not null || value.Items.Count != 1 || resolve(value.Items[0]) is not { } array ||
                PlanningContractShapes.IterationItems(array) is null)
                throw new InvalidOperationException("array_length requires one nonnullable array.");
            return new() { ["type"] = "integer", ["minimum"] = 0 };
        }
        if (value.Kind == "flatten")
        {
            if (value.Text is not null || value.Items.Count != 1 || resolve(value.Items[0]) is not { } source ||
                PlanningContractShapes.IterationItems(source) is not { } arrays ||
                PlanningContractShapes.IterationItems(arrays) is not { } element || (PlanningContractShapes.IsOpaque(element) || !Established(element)))
                throw new InvalidOperationException("Flatten requires one established nonnullable array of nonnullable typed arrays.");
            // Outer/per-group constraints remain on the checked source. They do
            // not imply uniqueness or cardinality constraints on concatenation.
            return new() { ["type"] = "array", ["items"] = element.DeepClone() };
        }
        if (value.Kind == "at_index")
        {
            if (value.Text is not null || value.Items.Count != 2 || resolve(value.Items[0]) is not { } collection ||
                PlanningContractShapes.IterationItems(collection) is not { } element || PlanningContractShapes.IsOpaque(element) ||
                !Established(element) || HasTuple(collection))
                throw new InvalidOperationException("at_index requires a nonnullable array with an established element contract.");
            var index = value.Items[1];
            if (index is { Kind: "number", Number: { } literal }
                ? !double.IsFinite(literal) || literal < 0 || literal > 9007199254740991d || Math.Truncate(literal) != literal
                : resolve(index) is not { } position || !PlanningContractCompatibility.Fits(position, new() { ["type"] = "integer" }))
                throw new InvalidOperationException("at_index requires a zero-based integer position.");
            return element;

            static bool HasTuple(JsonObject schema) => schema["prefixItems"] is JsonArray { Count: > 0 } ||
                (schema["anyOf"] ?? schema["oneOf"]) is JsonArray alternatives && alternatives.OfType<JsonObject>().Any(HasTuple);
        }
        if (value.Kind == "lookup")
        {
            if (string.IsNullOrWhiteSpace(value.Text) || value.Text is "__proto__" or "prototype" or "constructor" || value.Items.Count != 2 ||
                resolve(value.Items[0]) is not { } source || PlanningContractShapes.IterationItems(source) is not { } record ||
                record["type"]?.ToString() != "object" || PlanningContractShapes.IsOpaque(record) ||
                record["properties"]?[value.Text] is not JsonObject key ||
                resolve(value.Items[1]) is not { } selected || !IdentityType(key, out var kind) ||
                !(selected["const"] is JsonArray { Count: 0 } || PlanningContractShapes.IterationItems(selected) is { } identity &&
                    IdentityType(identity, out var selectedKind) && kind == selectedKind))
                throw new InvalidOperationException("Lookup requires typed records, a literal declared identity field and compatible string or integer selections.");
            // The source is checked before selecting. Its cardinality/uniqueness
            // does not constrain the selected list, which may repeat identities.
            return new() { ["type"] = "array", ["items"] = record.DeepClone() };
        }
        if (value.Kind == "string_operation")
        {
            if (value.Text is not ("concat" or "uri_component") ||
                (value.Text == "concat" ? value.Items.Count is < 2 or > 16 : value.Items.Count != 1))
                throw new InvalidOperationException("String operations require concat with two to sixteen operands or uri_component with one operand.");
            if (value.Items.Any(operand => resolve(operand) is not { } schema || !PlanningContractCompatibility.Fits(schema, new() { ["type"] = "string" })))
                throw new InvalidOperationException("String operations require established, nonnullable string operands.");
            return new() { ["type"] = "string" };
        }
        if (value.Kind == "arithmetic")
        {
            _ = ArithmeticOperator(value.Text);
            if (value.Items.Count != (value.Text == "negate" ? 1 : 2)) throw new InvalidOperationException("Arithmetic arity is invalid.");
            var operands = value.Items.Select(resolve).ToArray();
            if (operands.Any(schema => schema is null || !PlanningContractCompatibility.Fits(schema, new() { ["type"] = "number" })))
                throw new InvalidOperationException("Arithmetic requires established, nonnullable numeric operands.");
            var integral = integerArithmetic && value.Text != "divide" && operands.All(schema => PlanningContractCompatibility.Fits(schema!, new() { ["type"] = "integer" }));
            return new() { ["type"] = integral ? "integer" : "number" };
        }
        _ = PredicateOperator(value.Text);
        if (value.Items.Count != (value.Text == "not" ? 1 : 2)) throw new InvalidOperationException("Predicate arity is invalid.");
        foreach (var operand in value.Items)
        {
            var schema = resolve(operand) ?? throw new InvalidOperationException("The predicate operand has no established contract.");
            if (value.Text is "and" or "or" or "not" && schema["type"]?.ToString() != "boolean")
                throw new InvalidOperationException("Logical predicates require boolean operands.");
            if (value.Text is "less" or "less_equal" or "greater" or "greater_equal" && !PlanningContractCompatibility.Fits(schema, PlanningSchemas.Type("number")))
                throw new InvalidOperationException("Ordering predicates require numeric operands.");
        }
        return new() { ["type"] = "boolean" };
    }

    private static bool IdentityType(JsonObject schema, out string? kind)
    {
        if ((schema["anyOf"] ?? schema["oneOf"]) is JsonArray alternatives)
        {
            var kinds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var alternative in alternatives)
            {
                if (alternative?["type"]?.ToString() == "null") continue;
                if (alternative is not JsonObject option || !IdentityType(option, out var resolved)) { kind = null; return false; }
                kinds.Add(resolved!);
            }
            kind = kinds.Count == 1 ? kinds.Single() : null;
            return kind is not null;
        }
        var types = schema["type"] is JsonArray union ? union.Select(t => t?.ToString()).Where(t => t != "null").ToArray() : [schema["type"]?.ToString()];
        kind = types.Length == 1 ? types[0] : null;
        // Nullable/missing identities are rejected by the checked lookup, never
        // converted to a default. Unknown schemas cannot establish an identity.
        if (kind == "number") kind = "integer"; // Checked execution rejects fractions and unsafe integers.
        return kind is "string" or "integer";
    }
    internal static string LiteralLocation(PlanningValue value, string root, string pointer)
    {
        foreach (var token in pointer.Split('/').Skip(1))
        {
            var name = token.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            if (value.Kind == "object")
            {
                var index = value.Members.FindIndex(m => m.Name == name);
                if (index < 0) break;
                root += "/members/" + index + "/value"; value = value.Members[index].Value;
            }
            else if (value.Kind == "array" && int.TryParse(name, out var index) && index >= 0 && index < value.Items.Count)
            { root += "/items/" + index; value = value.Items[index]; }
            else break;
        }
        return root;
    }
    internal static bool Established(JsonObject schema) => Established(schema, schema, 0);
    private static bool Established(JsonObject schema, JsonObject root, int depth)
    {
        if (PlanningContractShapes.IsOpaque(schema)) return true;
        if (depth > 32) return false;
        if (schema.ContainsKey("const") || schema["enum"] is JsonArray { Count: > 0 }) return true;
        if (schema["$ref"] is JsonValue reference)
        {
            var pointer = reference.ToString();
            return pointer.StartsWith("#/", StringComparison.Ordinal) && PlanningFieldPaths.ReadOptional(root, pointer[1..]) is JsonObject target && Established(target, root, depth + 1);
        }
        if ((schema["anyOf"] ?? schema["oneOf"]) is JsonArray alternatives)
            return alternatives.Count > 0 && alternatives.All(s => s is JsonObject variant && Established(variant, root, depth + 1));
        if (schema["allOf"] is JsonArray parts && parts.OfType<JsonObject>().Any(p => Established(p, root, depth + 1))) return true;
        var types = schema["type"] is JsonArray union ? union.Select(t => t!.ToString()).Where(t => t != "null").ToArray() : [schema["type"]?.ToString() ?? ""];
        if (types.Length != 1) return false;
        return types[0] switch
        {
            "object" => (schema["properties"] as JsonObject ?? new()).All(p => p.Value is JsonObject field && Established(field, root, depth + 1)) &&
                (schema["properties"] is JsonObject { Count: > 0 } || schema["additionalProperties"]?.ToString() == "false" || schema["additionalProperties"] is JsonObject extra && Established(extra, root, depth + 1)),
            "array" => (schema["prefixItems"] is not JsonArray prefix || prefix.All(p => p is JsonObject item && Established(item, root, depth + 1))) &&
                (schema["items"]?.ToString() == "false" || schema["items"] is JsonObject items && Established(items, root, depth + 1)),
            "string" or "number" or "integer" or "boolean" or "null" => true,
            _ => false
        };
    }
}
