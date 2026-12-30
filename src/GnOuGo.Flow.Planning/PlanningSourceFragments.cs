using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

// Endpoints are one-based indexes in the issued, version-bound array. Never
// tokenize again on recovery (Unicode segmentation can differ across hosts).
internal static class PlanningSourceFragments
{
    internal const string Field = "fragmentsV1";

    internal static JsonArray Numbered(string original) => new(Split(original).Select((part, i) =>
        (JsonNode)new JsonArray(i + 1, part!.DeepClone())).ToArray());

    internal static JsonArray Split(string original)
    {
        var fragments = new JsonArray();
        var start = 0;
        var words = false;
        var elements = StringInfo.GetTextElementEnumerator(original);
        while (elements.MoveNext())
        {
            var index = elements.ElementIndex;
            var rune = Rune.GetRuneAt(original, index);
            var word = Rune.IsLetterOrDigit(rune) && rune.Value < 0x3000;
            // Keep runs of spaces, CRLF and combining marks intact. Separate
            // punctuation, table cells and unspaced scripts without guessing intent.
            if (index > start && !Rune.IsWhiteSpace(rune) && !(words && word))
            {
                fragments.Add((JsonNode)JsonValue.Create(original[start..index])!);
                start = index;
            }
            words = word;
        }
        if (start < original.Length) fragments.Add((JsonNode)JsonValue.Create(original[start..])!);
        return fragments;
    }

    // A reference identifies a numeric anchor in an exact, ordered passage.
    // Repeated numbers have different identities. Only the model can decide
    // whether an anchor denotes a recorded task count.
    internal static IEnumerable<(string Id, int Count, string Literal, int Row)> CountSources(JsonArray rows)
    {
        for (var index = 0; index < rows.Count; index++)
        {
            var part = rows[index]![1]!.GetValue<string>();
            if (!int.TryParse(part.AsSpan().Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0)
                continue;
            if (index > 0)
            {
                var prior = rows[index - 1]![1]!.GetValue<string>()[^1];
                if (!char.IsWhiteSpace(prior) && prior is not ('(' or '[')) continue;
            }
            // Do not turn the leading component of a date, path, decimal
            // or hyphenated identifier into a standalone count.
            if (!char.IsWhiteSpace(part[^1]) && index + 1 < rows.Count)
            {
                var next = rows[index + 1]![1]!.GetValue<string>();
                if (next[0] is not ('.' or ',' or ':' or ';' or '!' or '?' or ')' or ']') ||
                    next.Length == 1 && index + 2 < rows.Count && char.IsLetterOrDigit(rows[index + 2]![1]!.GetValue<string>()[0]))
                    continue;
            }
            yield return (FormattableString.Invariant($"{value}@{index + 1}"), value, part.Trim(), index + 1);
        }
    }

    // Only numeric anchors can be selected in a short count decision.
    // Keep the text between them intact instead of numbering every word.
    internal static JsonArray CountPassages(JsonArray fragments, IEnumerable<int> anchors)
    {
        var rows = new JsonArray();
        var next = 0;
        foreach (var through in anchors)
        {
            Append(through - 1);
            Append(through);
        }
        Append(fragments.Count);
        return rows;

        void Append(int end)
        {
            if (next == end) return;
            var text = new StringBuilder();
            while (next < end) text.Append(fragments[next++]![1]!.GetValue<string>());
            rows.Add((JsonNode)new JsonArray(rows.Count + 1, text.ToString()));
        }
    }

    internal static void Resolve(PlanningConstructionSource page, JsonObject issued, JsonArray clauses, JsonObject? remainder = null)
    {
        if (issued[Field] is not JsonArray fragments || issued["id"]?.ToString() != page.Id ||
            issued["version"]?.ToString() != page.Version || issued["continuationOf"]?.ToString() != page.ContinuationOf ||
            page.Version != PlanningGraphCompiler.Fingerprint(page.Text))
            throw new PlanningConflictException("The issued source fragments do not match this page, revision or continuation.");
        var parts = new string[fragments.Count];
        for (var index = 0; index < parts.Length; index++)
        {
            var item = fragments[index];
            if (item is JsonArray { Count: 2 } row && row[0] is JsonValue id && id.TryGetValue<int>(out var position) && position == index + 1)
                item = row[1];
            if (item is not JsonValue value || !value.TryGetValue<string>(out var part) || string.IsNullOrEmpty(part))
                throw new PlanningConflictException("Invalid issued fragment identity or content.");
            parts[index] = part;
        }
        if (string.Concat(parts) != page.Text) throw new PlanningConflictException("The issued text changed.");
        if (remainder is not null)
        {
            var last = remainder.DeepClone().AsObject();
            last.Add("through", fragments.Count);
            clauses.Add((JsonNode)last);
        }
        var next = 1;
        for (var i = 0; i < clauses.Count; i++)
        {
            var clause = clauses[i]!.AsObject();
            var end = clause["through"]?.GetValue<int>() ?? 0;
            var maximum = remainder is not null && i < clauses.Count - 1 ? parts.Length - 1 : parts.Length;
            if (end < next || end > maximum)
                PlanningConstruction.Fail("CONSTRUCTION_SOURCE_COVERAGE", $"/clauses/{i}/through", next > maximum
                    ? $"Rejected endpoint {end}. Remove clause {i + 1} and later prefix clauses. Classify fragment {next} in remainder."
                    : $"Rejected endpoint {end}. The next uncovered fragment is {next}. Choose {next}..{maximum} in increasing order.");
            var text = new StringBuilder();
            while (next <= end) text.Append(parts[next++ - 1]);
            clause.Remove("through");
            clause["text"] = text.ToString();
        }
        if (next <= fragments.Count)
            PlanningConstruction.Fail("CONSTRUCTION_SOURCE_COVERAGE", "/clauses",
                $"Missing fragments {next}..{fragments.Count}. End the last clause at {fragments.Count}.");
    }
}
