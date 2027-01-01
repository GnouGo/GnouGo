using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static class PlanningBusinessReviewPresentation
{
    internal const string FieldReferenceGuide = "An action or scope field containing only presentedAt has the exact value at that JSON Pointer in this request. Evaluate it at the referring action or scope. Its own evidence address still identifies the producer.";
    internal const string Illustrations = "Illustrations [position, id, left, operator, right] show boundary examples only. String IDs reference a result. [string,text] is a literal. Public outputs use [output,id,port].";
    internal const string ValueRows = "Each actions row [position, id, left, operator, right] is a distinct value task with a recorded result in valueScope. Its id also identifies its evidence. A string operand reads that task's result port. A number is a literal. Check every ordered dependency and the public return.";
    internal const string SpanRows = "Each row [position, id, left, operator, right] records a distinct value task in valueScope. Its id also identifies its evidence. A string operand reads that task's result port. A number is a literal. Review all actions in order. supportingRows are producer references from other pages. Check their links to this span. Check overall delivery at composition.";
    internal const string RuleRows = "In actions only, after the first full row, each [position, id, right] uses the immediately preceding action's recorded result as left and the same operator as the first action. All supporting rows are full.";
    internal const string ValueEvidence = "In evidence only, a valueStep row [id, objective, left, operator, right] is a preserved value task in /root tasks. A string operand reads the named result port of that producer. Numbers are literals. Its only output is result. There are no explicit dependsOn entries or child scopes.";
    internal const string RowGuide = "In actions, each array is a separate invocation of the preceding full action. Its first entry replaces id and evidence. Remaining entries replace output source IDs in argument order. A zero refers to the immediately preceding invocation. All other fields, including ports, scope and failure behavior, are identical.";
    internal const string ReadRows = "In readFlow.argumentLinks, arrays [check, source, port, consumer, argument] pass that output unchanged. Objects retain their named fields. Verify every numbered argument against the original.";
    private static readonly string[] ReviewSections = ["actions", "scopes"];
    private static readonly string[] ReviewFields = ["arguments", "outputs", "result", "ports", "requires", "condition", "items", "instruction", "meaning", "inputMeaning", "outputMeaning"];
    private const string ValueGuide = """
        In action arguments, guards, loop items and output bindings, a value can be packed as [kind,...]. Output uses [output,source,port] (null port means the whole result). Input, choice and present carry their source. Field uses [field,port,items]. Predicate, arithmetic and string_operation carry the operator then the ordered operands. Array, json, array_length, flatten and at_index carry their items list. Object carries a list of [name,value] members. String, number and boolean carry the literal. Null, item and index have no payload. Objects with named value fields keep their ordinary meaning. Interpret every expression at its owning use site.
        """;

    // Pack repeated value keys in the rendered review only. The frozen context,
    // evidence domains and repair pointers continue to use the original objects.
    internal static string CompactValues(string prompt)
    {
        var (instructions, context) = PlanningModelCalls.PromptContext(prompt);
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
        var guide = ShareReviewedObligations(context) ? ValueGuide +
            "\nIn an unchanged prior concern, presentedAt points to the identical full obligation in this request." : ValueGuide;
        var rows = context["actions"] as JsonArray;
        if (rows is not null && ShareValueRows(rows, context))
        {
            var assigned = context["actions"]!.AsArray();
            if (context["recordedSequence"]?["coverage"] is not null && context["scopes"] is JsonArray { Count: 1 } scopes &&
                scopes[0] is JsonObject owner && owner["tasks"] is JsonArray ids && !context.ContainsKey("supportingRows"))
            {
                context.Remove("actions");
                owner.Remove("tasks");
                owner["illustratedIds"] = ids;
                context["illustrations"] = assigned;
                return instructions + "\n" + Illustrations + "\n" + PlanningJsonTransport.Prompt(context);
            }
            guide += "\n" + (context.ContainsKey("supportingRows") ? SpanRows : ValueRows);
            if (context["recordedSequence"]?["verifiedRule"] is not null && ShareRule(assigned))
                guide += "\n" + RuleRows;
            if (assigned.Any(row => row is JsonArray { Count: 5 } && row[3]?.ToString() == "concat"))
                guide += "\n[string,text] is a literal. concat appends the right string to the left string.";
        }
        else if (rows is not null && ShareActions(rows)) guide += "\n" + RowGuide;
        if (context["verification"] is not null && context["readFlow"]?["argumentLinks"] is JsonArray links)
        {
            var direct = links.Index().Where(pair => pair.Item is JsonObject { Count: 6 } link &&
                link["unchanged"]?.GetValue<bool>() == true && link["check"] is not null &&
                link["source"] is not null && link["port"] is not null &&
                link["consumer"] is not null && link["argument"] is not null).ToArray();
            if (direct.Length >= 4)
            {
                foreach (var (index, link) in direct)
                    links[index] = new JsonArray(link!["check"]!.DeepClone(), link["source"]!.DeepClone(),
                        link["port"]!.DeepClone(), link["consumer"]!.DeepClone(), link["argument"]!.DeepClone());
                guide += "\n" + ReadRows;
            }
        }
        if (context["evidence"] is JsonObject evidence && ShareValueEvidence(evidence)) guide += "\n" + ValueEvidence;
        var prefix = instructions + "\n" + guide;
        var compact = prefix + "\n" + PlanningJsonTransport.Prompt(context);
        var compactSize = JsonEncodedText.Encode(compact).EncodedUtf8Bytes.Length;
        var originalSize = JsonEncodedText.Encode(prompt).EncodedUtf8Bytes.Length;
        // Field sharing must not switch a named review to an otherwise uneconomical
        // value representation. Its canonical replay must recover the same fields.
        if (compactSize >= originalSize)
        {
            context = PlanningModelCalls.PromptContext(prompt).Context!;
            compact = prompt;
            compactSize = originalSize;
            prefix = instructions;
        }
        if (!ShareRepeatedFields(context)) return compact;
        var shared = prefix + "\n" + FieldReferenceGuide + "\n" + PlanningJsonTransport.Prompt(context);
        return JsonEncodedText.Encode(shared).EncodedUtf8Bytes.Length < compactSize ? shared : compact;
    }

    // Use this lossless table only if every action can be reconstructed
    // including its exact source, result port, scope and evidence alias.
    private static bool ShareValueRows(JsonArray actions, JsonObject context)
    {
        if (context.ContainsKey("supportingRows") || actions.Count == 0 || actions[0] is not JsonObject first || first["scope"] is not JsonValue scope) return false;
        var rows = new JsonArray();
        var supporting = new JsonArray();
        foreach (var action in actions)
        {
            if (action is not JsonObject item || item["kind"]?.ToString() != "value" ||
                item["outputs"] is not JsonArray { Count: 1 } outputs ||
                outputs[0]?["value"] is not JsonArray { Count: 3 } formula || formula[0]?.ToString() is not ("arithmetic" or "string_operation") ||
                formula[2] is not JsonArray { Count: 2 } operands ||
                operands[0] is not JsonArray { Count: >= 2 } left || operands[1] is not JsonArray { Count: >= 2 } right)
                return false;
            var position = Position(context, rows.Count + supporting.Count);
            // Literal strings must remain distinguishable from producer identities.
            static JsonNode? Operand(JsonArray value) => (value[0]?.ToString() == "string" ? value : value[1])?.DeepClone();
            var row = new JsonArray(position, item["id"]?.DeepClone(), Operand(left), formula[1]?.DeepClone(), Operand(right));
            if (!JsonNode.DeepEquals(action, ExpandValueRow(row, scope))) return false;
            // Keep the public producer and adjacent dependencies visible without
            // suggesting that the assigned sequence skips intervening actions.
            (Supporting(context, position) ? supporting : rows).Add((JsonNode)row);
        }
        if (supporting.Count > 0) context["supportingRows"] = supporting;
        context["valueScope"] = scope.DeepClone();
        context["actions"] = rows;
        return true;
    }

    // Retained evidence can span earlier pages. Preserve the actual IDs,
    // objectives and operand references even when absent from this action page.
    internal static bool ShareValueEvidence(JsonObject evidence)
    {
        if (evidence.Any(pair => pair.Value is JsonObject item && item.ContainsKey("valueStep"))) return false;
        var changed = false;
        foreach (var (address, value) in evidence.ToArray())
        {
            if (value is not JsonObject task || task["preserveStep"] is not JsonValue ||
                task["outputs"] is not JsonArray { Count: 1 } outputs || outputs[0] is not JsonObject output ||
                output["value"] is not JsonObject formula || formula["items"] is not JsonArray { Count: 2 } operands ||
                operands[0] is not JsonObject left || operands[1] is not JsonObject right) continue;
            var row = new JsonArray(task["id"]?.DeepClone(), task["objective"]?.DeepClone(),
                (left["number"] ?? left["source"])?.DeepClone(), formula["text"]?.DeepClone(),
                (right["number"] ?? right["source"])?.DeepClone());
            if (!JsonNode.DeepEquals(task, ExpandValueEvidence(row))) continue;
            evidence[address] = new JsonObject { ["valueStep"] = row };
            changed = true;
        }
        return changed;
    }

    private static JsonObject ExpandValueEvidence(JsonArray row)
    {
        static JsonObject Operand(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<string>(out var source)
            ? new() { ["kind"] = "output", ["source"] = source, ["port"] = "result" }
            : new() { ["kind"] = "number", ["number"] = value?.DeepClone() };
        return new JsonObject
        {
            ["id"] = row[0]?.DeepClone(), ["preserveStep"] = true, ["objective"] = row[1]?.DeepClone(),
            ["kind"] = "value", ["dependsOn"] = new JsonArray(), ["scopes"] = new JsonArray(), ["scope"] = "/root", ["phase"] = "tasks",
            ["outputs"] = new JsonArray(new JsonObject { ["name"] = "result", ["value"] = new JsonObject
            {
                ["kind"] = "arithmetic", ["text"] = row[3]?.DeepClone(), ["items"] = new JsonArray(Operand(row[2]), Operand(row[4]))
            } })
        };
    }

    internal static void RestoreValueEvidence(JsonObject context)
    {
        if (context["evidence"] is not JsonObject evidence) throw new PlanningConflictException("Missing retained value evidence.");
        foreach (var (key, value) in evidence.ToArray())
            if (value is JsonObject { Count: 1 } entry && entry["valueStep"] is JsonArray { Count: 5 } row)
                evidence[key] = ExpandValueEvidence(row);
    }

    private static bool Supporting(JsonObject context, int position) =>
        context["verification"] is JsonObject page && page["positions"] is JsonArray &&
        (position <= page["offset"]!.GetValue<int>() || position > page["end"]!.GetValue<int>());

    private static int Position(JsonObject context, int index) =>
        (context["verification"]?["positions"] ?? context["boundaryPositions"])?[index]?.GetValue<int>() ?? index + 1;

    private static JsonObject ExpandValueRow(JsonArray row, JsonNode scope)
    {
        static JsonArray Operand(JsonNode? value) => value is JsonArray literal ? literal.DeepClone().AsArray() :
            value is JsonValue scalar && scalar.TryGetValue<string>(out var source)
            ? new JsonArray("output", source, "result") : new JsonArray("number", value?.DeepClone());
        return new JsonObject
        {
            ["id"] = row[1]?.DeepClone(), ["kind"] = "value", ["scope"] = scope.DeepClone(), ["evidence"] = row[1]?.DeepClone(),
            ["outputs"] = new JsonArray(new JsonObject { ["name"] = "result",
                ["value"] = new JsonArray(row[3]?.ToString() == "concat" ? "string_operation" : "arithmetic", row[3]?.DeepClone(),
                    new JsonArray(Operand(row[2]), Operand(row[4]))) }),
            ["runtimeResult"] = "distinct step with recorded output"
        };
    }

    // Keep absolute positions, IDs and actual operands. Omit only the two
    // columns that can be recovered exactly within the assigned span.
    private static bool ShareRule(JsonArray rows)
    {
        if (rows.Count < 12) return false;
        for (var i = 1; i < rows.Count; i++)
            if (!JsonNode.DeepEquals(rows[i]![2], rows[i - 1]![1]) || !JsonNode.DeepEquals(rows[i]![3], rows[0]![3]) ||
                rows[i]![0]!.GetValue<int>() != rows[i - 1]![0]!.GetValue<int>() + 1) return false;
        for (var i = 1; i < rows.Count; i++)
        {
            rows[i]!.AsArray().RemoveAt(3);
            rows[i]!.AsArray().RemoveAt(2);
        }
        return true;
    }

    internal static void RestoreValueRows(JsonObject context, bool split = false, bool rule = false)
    {
        if (context["illustrations"] is JsonArray samples)
        {
            if (context["actions"] is not null || context["recordedSequence"]?["coverage"] is null ||
                context["scopes"] is not JsonArray { Count: 1 } owners || owners[0] is not JsonObject owner ||
                owner["tasks"] is not null || owner["illustratedIds"] is not JsonArray ids || ids.Count != samples.Count ||
                !ids.Index().All(pair => samples[pair.Index] is JsonArray { Count: 5 } sample && JsonNode.DeepEquals(pair.Item, sample[1])))
                throw new PlanningConflictException("The illustrated boundary declarations lost their identity.");
            context.Remove("illustrations");
            owner.Remove("illustratedIds");
            context["actions"] = samples;
            owner["tasks"] = ids;
        }
        if (context["actions"] is not JsonArray rows || context["valueScope"] is not JsonValue scope)
            throw new PlanningConflictException("The ordered value actions lost their scope.");
        if (rule)
        {
            if (context["recordedSequence"]?["verifiedRule"] is null || rows.Count < 2 || rows[0] is not JsonArray { Count: 5 })
                throw new PlanningConflictException("The assigned recurrence lost its first occurrence.");
            for (var i = 1; i < rows.Count; i++)
            {
                if (rows[i] is not JsonArray { Count: 3 } next || next[0]!.GetValue<int>() != rows[i - 1]![0]!.GetValue<int>() + 1)
                    throw new PlanningConflictException("The assigned recurrence lost an ordered occurrence.");
                next.Insert(2, rows[i - 1]![1]!.DeepClone());
                next.Insert(3, rows[0]![3]!.DeepClone());
            }
        }
        var supporting = split ? context["supportingRows"] as JsonArray : null;
        var count = rows.Count + (supporting?.Count ?? 0);
        if (split && (supporting is not { Count: > 0 } || context["verification"]?["positions"] is not JsonArray positions ||
            positions.Count != count))
            throw new PlanningConflictException("The assigned and supporting value rows lost their coverage.");
        var restored = new JsonArray();
        int assignedIndex = 0, supportingIndex = 0;
        for (var index = 0; index < count; index++)
        {
            var position = Position(context, index);
            var reference = split && Supporting(context, position);
            var source = reference ? supporting! : rows;
            var ordinal = reference ? supportingIndex++ : assignedIndex++;
            if (ordinal >= source.Count || source[ordinal] is not JsonArray { Count: 5 } row || row[0]?.GetValue<int>() != position)
                throw new PlanningConflictException("The ordered value actions lost their positions.");
            restored.Add((JsonNode)ExpandValueRow(row, scope));
        }
        context["actions"] = restored;
        if (split) context.Remove("supportingRows");
        context.Remove("valueScope");
    }

    // Factor only a byte-equivalent invocation after explicit ID substitutions.
    // The full action stays in place. Order, multiplicity and target aliases survive.
    private static bool ShareActions(JsonArray actions)
    {
        JsonObject? previous = null;
        var shared = false;
        for (var index = 0; index < actions.Count; index++)
        {
            if (actions[index] is not JsonObject action) { previous = null; continue; }
            if (previous is not null && action["id"] is JsonValue id && JsonNode.DeepEquals(id, action["evidence"]) &&
                action["arguments"] is JsonArray arguments)
            {
                var row = new JsonArray(id.DeepClone());
                if (arguments.All(item => item?["value"] is JsonArray { Count: 3 } value &&
                    value[0]?.ToString() == "output" && value[1] is JsonValue))
                    foreach (var argument in arguments) row.Add(argument!["value"]![1]!.DeepClone());
                if (JsonNode.DeepEquals(action, ExpandAction(previous, row)))
                {
                    var prior = actions[index - 1] is JsonArray priorRow ? priorRow[0] : previous["id"];
                    for (var i = 1; i < row.Count; i++)
                        if (JsonNode.DeepEquals(row[i], prior)) row[i] = 0;
                    actions[index] = row;
                    shared = true;
                    continue;
                }
            }
            previous = action["kind"]?.ToString() == "operation" ? action : null;
        }
        return shared;
    }

    private static JsonObject? ExpandAction(JsonObject? previous, JsonArray row)
    {
        if (previous?.DeepClone() is not JsonObject action || action["arguments"] is not JsonArray arguments ||
            row.Count != 1 && row.Count != arguments.Count + 1 || row[0] is not JsonValue id || !id.TryGetValue<string>(out _)) return null;
        action["id"] = id.DeepClone();
        action["evidence"] = id.DeepClone();
        if (row.Count == 1) return action;
        for (var i = 0; i < arguments.Count; i++)
        {
            if (arguments[i]?["value"] is not JsonArray { Count: 3 } value || value[0]?.ToString() != "output") return null;
            if (row[i + 1] is not JsonValue source) return null;
            if (source.TryGetValue<string>(out _)) value[1] = source.DeepClone();
            else if (source.TryGetValue<int>(out var marker) && marker == 0) value[1] = previous["id"]!.DeepClone();
            else return null;
        }
        return action;
    }

    internal static void RestoreActions(JsonObject context)
    {
        var actions = context["actions"]!.AsArray();
        JsonObject? previous = null;
        for (var index = 0; index < actions.Count; index++)
            if (actions[index] is JsonObject action) previous = action;
            else actions[index] = previous = ExpandAction(previous, actions[index]!.AsArray()) ??
                throw new PlanningConflictException("A repeated action is missing its exact original.");
    }

    internal static void RestoreReadRows(JsonObject context)
    {
        var links = context["readFlow"]!["argumentLinks"]!.AsArray();
        for (var index = 0; index < links.Count; index++)
        {
            if (links[index] is JsonObject) continue;
            if (links[index] is not JsonArray { Count: 5 } row)
                throw new PlanningConflictException("A read argument row is incomplete.");
            links[index] = new JsonObject { ["source"] = row[1]?.DeepClone(), ["port"] = row[2]?.DeepClone(),
                ["consumer"] = row[3]?.DeepClone(), ["argument"] = row[4]?.DeepClone(),
                ["unchanged"] = true, ["check"] = row[0]?.DeepClone() };
        }
    }

    private static bool ShareRepeatedFields(JsonObject context)
    {
        var first = new Dictionary<(string Field, string Value), string>();
        if (context["publicOutputs"] is JsonArray outputs)
            first[("outputs", outputs.ToJsonString())] = "/publicOutputs";
        var shared = false;
        foreach (var (row, field, path, value) in Fields(context))
        {
            // This presentation is discarded when an original field already uses the marker.
            if (value is JsonObject { Count: 1 } obj && obj.ContainsKey("presentedAt")) return false;
            var exact = value.ToJsonString();
            if (exact.Length < 96) continue;
            if (first.TryGetValue((field, exact), out var pointer))
            {
                row[field] = new JsonObject { ["presentedAt"] = pointer };
                shared = true;
            }
            else first.Add((field, exact), path);
        }
        return shared;
    }

    internal static void RestoreSharedFields(JsonObject context)
    {
        var originals = new Dictionary<(string Field, string Pointer), JsonNode>();
        if (context["publicOutputs"] is JsonArray outputs) originals[("outputs", "/publicOutputs")] = outputs;
        foreach (var (row, field, path, value) in Fields(context))
        {
            if (value is JsonObject { Count: 1 } reference && reference["presentedAt"] is JsonValue address)
            {
                if (!address.TryGetValue<string>(out var pointer) || !originals.TryGetValue((field, pointer), out var original))
                    throw new PlanningConflictException("The business review field reference has no preceding original.");
                row[field] = original.DeepClone();
            }
            else originals.Add((field, path), value);
        }
    }

    private static IEnumerable<(JsonObject Row, string Field, string Path, JsonNode Value)> Fields(JsonObject context)
    {
        foreach (var section in ReviewSections)
        {
            if (context[section] is not JsonArray rows) continue;
            for (var index = 0; index < rows.Count; index++)
            {
                if (rows[index] is not JsonObject row) continue;
                foreach (var field in ReviewFields)
                    if (row[field] is { } value) yield return (row, field, $"/{section}/{index}/{field}", value);
            }
        }
    }

    private static bool ShareReviewedObligations(JsonObject context)
    {
        if (context["priorConcerns"] is not JsonArray { Count: > 0 } concerns) return false;
        var shared = false;
        var originals = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var section in new[] { "requirements", "globalConstraints" })
        {
            if (context[section] is not JsonArray rows) continue;
            for (var i = 0; i < rows.Count; i++)
                if (rows[i] is JsonObject row) originals.TryAdd(row.ToJsonString(), $"/{section}/{i}");
        }
        foreach (var concern in concerns.OfType<JsonObject>())
        {
            if (concern["before"] is not { } before || !JsonNode.DeepEquals(before, concern["current"]) ||
                concern["obligations"] is not JsonArray list) continue;
            for (var i = 0; i < list.Count; i++)
            {
                if (list[i] is not JsonObject row || row["id"] is not JsonValue id) continue;
                var exact = row.ToJsonString();
                if (!originals.TryGetValue(exact, out var path)) continue;
                var reference = new JsonObject { ["id"] = id.DeepClone(), ["presentedAt"] = path };
                if (reference.ToJsonString().Length >= exact.Length) continue;
                list[i] = reference;
                shared = true;
            }
        }
        return shared;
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
