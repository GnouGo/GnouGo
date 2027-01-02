using System.Globalization;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    // An operator token is data until the author explicitly chooses the
    // left fold. Never infer a recurrence from a sample or evaluate user code.
    internal const string ListedOperator = "from_source";
    internal sealed record ListedOperations(string Text, (string Operator, int Operand)[] Items);

    internal static ListedOperations? OperationList(string original)
    {
        ListedOperations? found = null;
        foreach (var line in original.AsSpan().EnumerateLines())
        {
            var data = line.Trim();
            if (data.Length < 5 || Operator(data[0]) is null) continue;
            var terms = data.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (terms.Length < 2) continue;
            var items = new (string, int)[terms.Length];
            var i = 0;
            foreach (var term in terms)
            {
                if (Operator(term[0]) is not { } op || !int.TryParse(term.AsSpan(1), NumberStyles.None,
                    CultureInfo.InvariantCulture, out var value)) break;
                items[i++] = (op, value);
            }
            if (i != terms.Length) continue;
            if (found is not null) return null;
            found = new(data.ToString(), items);
        }
        return found;

        static string? Operator(char symbol) => symbol switch
        {
            '+' => "add", '-' => "subtract", '*' => "multiply", '/' => "divide", '%' => "remainder", _ => null
        };
    }

    // Align boundary illustrations with the original token at the same
    // absolute position. The complete comparison remains mandatory.
    internal static JsonArray CheckedSourceItems(PlanningRecordedRule rule)
    {
        var items = rule.Source.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (rule.Operator != ListedOperator || items.Length != rule.Count)
            throw new PlanningConflictException("The selected source row changed.");
        return new JsonArray(new[] { 1, rule.Count - 1, rule.Count }.Distinct().Select(position =>
            (JsonNode)new JsonObject { ["position"] = position, ["token"] = items[position - 1] }).ToArray());
    }

    private static JsonObject SelectListedOperations(PlanningSession state, PlanningConstructionStep step,
        JsonObject context, JsonNode action)
    {
        var original = state.Request.Prompt;
        var list = OperationList(original);
        if (list is null || state.Plan?.Root.Tasks.Count > 0 || !RuleFits(state, list.Items.Length) ||
            CurrentBlock(state)?.ExactSteps != list.Items.Length || context["original"]?.ToString() != original ||
            context["type"]?.ToString() is not ("number" or "integer") || context["listedCount"]?.GetValue<int>() != list.Items.Length ||
            action["sourceOrder"]?.ToString() != "left_to_right" || action["initial"]?.GetValueKind() != System.Text.Json.JsonValueKind.Number)
            throw new PlanningConflictException("The selected source operations no longer match their issued list.");
        var initial = new TaskValue { Kind = "number", NumberToken = action["initial"]!.DeepClone() };
        step.RecordedRule = new(list.Text, list.Items.Length, 1, initial, ListedOperator, new() { Kind = "item" });
        return Materialize(step.RecordedRule, 0, DraftWidth(state, list.Items.Length));
    }
}
