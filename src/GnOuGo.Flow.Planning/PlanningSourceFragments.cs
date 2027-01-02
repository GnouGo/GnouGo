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

    // Keep whitespace in its own row for exact literal selections. A reference
    // is scoped to the immutable issued page, including its continuation.
    internal static JsonObject ReferencePage(PlanningConstructionSource page) => new()
    {
        ["id"] = page.Id, ["version"] = page.Version, ["continuationOf"] = page.ContinuationOf,
        [Field] = new JsonArray(Split(page.Text, separateSpaces: true).Select((v, i) =>
            (JsonNode)new JsonArray(i + 1, v!.DeepClone())).ToArray())
    };

    // A unique quote is a short reference. Repeated text needs an explicit
    // occurrence in this issued source. Positions are ordinal UTF-16 offsets.
    internal static (string Text, int From, int Through) Occurrence(PlanningConstructionSource page, JsonObject issued, JsonNode reference)
    {
        Verify(page, issued);
        var quote = reference is JsonObject ? reference["quote"]?.GetValue<string>() : reference.GetValue<string>();
        var ordinal = reference is JsonObject ? reference["occurrence"]?.GetValue<int>() : null;
        if (!string.IsNullOrEmpty(quote) && ordinal is not <= 0 &&
            (reference is not JsonObject obj || obj.Count == 2 && ordinal is not null))
        {
            var start = -1;
            for (var n = 0; n < (ordinal ?? 1); n++)
            {
                start = page.Text.IndexOf(quote, start + 1, StringComparison.Ordinal);
                if (start < 0) break;
            }
            if (start >= 0 && (ordinal is not null || page.Text.IndexOf(quote, start + 1, StringComparison.Ordinal) < 0))
                return (page.Text.Substring(start, quote.Length), start + 1, start + quote.Length);
        }
        throw new PlanningResponseException([new("CONSTRUCTION_SOURCE_COVERAGE", "/source",
            "Cite a unique original value or give its one-based occurrence.")]);
    }

    internal static JsonObject Range(int count) => PlanningSchemas.Object(
        ("from", PlanningSchemas.Integer(1, count)), ("through", PlanningSchemas.Integer(1, count)));

    internal static string Select(PlanningConstructionSource page, JsonObject issued, JsonNode reference)
    {
        if (reference is not JsonObject { Count: 2 } range ||
            range["from"] is not JsonValue lower || !lower.TryGetValue<int>(out var first) ||
            range["through"] is not JsonValue upper || !upper.TryGetValue<int>(out var last) ||
            first < 1 || first > last || issued[Field] is not JsonArray rows || last > rows.Count ||
            rows.Any(row => row is not JsonArray))
            throw new PlanningResponseException([new("CONSTRUCTION_SOURCE_COVERAGE", "/source",
                "Select a nonempty inclusive interval of issued fragment IDs on this page.")]);
        var parts = VerifiedParts(page, issued);
        return string.Concat(parts[(first - 1)..last]);
    }

    internal static JsonArray Split(string original, bool separateSpaces = false)
    {
        var fragments = new JsonArray();
        var start = 0;
        var words = false;
        var spaces = false;
        var elements = StringInfo.GetTextElementEnumerator(original);
        while (elements.MoveNext())
        {
            var index = elements.ElementIndex;
            var rune = Rune.GetRuneAt(original, index);
            var word = Rune.IsLetterOrDigit(rune) && rune.Value < 0x3000;
            // Keep runs of spaces, CRLF and combining marks intact. Separate
            // punctuation, table cells and unspaced scripts without guessing intent.
            var space = Rune.IsWhiteSpace(rune);
            if (index > start && (space ? separateSpaces && !spaces : !(words && word)))
            {
                fragments.Add((JsonNode)JsonValue.Create(original[start..index])!);
                start = index;
            }
            words = word;
            spaces = space;
        }
        if (start < original.Length) fragments.Add((JsonNode)JsonValue.Create(original[start..])!);
        return fragments;
    }

    // A suggestion is an intact source lexeme, never an inferred binding.
    // Quotes with an ordinal still address any exact substring, including spaces.
    internal static IEnumerable<string> LookupLiterals(string original)
    {
        var parts = Split(original, separateSpaces: true);
        for (var i = 0; i < parts.Count; i++)
        {
            var word = parts[i]!.GetValue<string>();
            if (string.IsNullOrWhiteSpace(word)) continue;
            var start = i;
            while (i + 2 < parts.Count && char.IsLetterOrDigit(word[^1]) &&
                parts[i + 1]!.ToString() is "-" or "_" or "." or "/" or "‐" or "‑" &&
                char.IsLetterOrDigit(parts[i + 2]!.ToString()[0]))
            {
                i += 2;
                word = parts[i]!.GetValue<string>();
            }
            yield return start == i ? word : string.Concat(parts.Skip(start).Take(i - start + 1));
        }
    }

    // A close spelling is a reason to check a short declaration, never
    // authority to substitute a name. The full declaration can disambiguate.
    internal static string? NearbyName(string original, string name)
    {
        if (name.Length < 4 || name.Length > 96) return null;
        string? nearby = null;
        foreach (var literal in LookupLiterals(original))
        {
            if (literal == name) return null;
            if (literal.Length < 4 || Math.Abs(literal.Length - name.Length) > 1 || nearby is not null) continue;
            var i = 0;
            while (i < Math.Min(literal.Length, name.Length) && literal[i] == name[i]) i++;
            if (literal.AsSpan(i + (literal.Length >= name.Length ? 1 : 0))
                .SequenceEqual(name.AsSpan(i + (name.Length >= literal.Length ? 1 : 0)))) nearby = literal;
        }
        return nearby;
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

    internal static void Verify(PlanningConstructionSource page, JsonObject issued)
    {
        if (issued[Field] is not JsonArray rows || rows.Any(row => row is not JsonArray))
            throw new PlanningConflictException("Expected a numbered original.");
        _ = VerifiedParts(page, issued);
    }

    private static string[] VerifiedParts(PlanningConstructionSource page, JsonObject issued)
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
        return parts;
    }

    internal static void Resolve(PlanningConstructionSource page, JsonObject issued, JsonArray clauses, JsonObject? remainder = null)
    {
        var parts = VerifiedParts(page, issued);
        if (remainder is not null)
        {
            var last = remainder.DeepClone().AsObject();
            last.Add("through", parts.Length);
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
        if (next <= parts.Length)
            PlanningConstruction.Fail("CONSTRUCTION_SOURCE_COVERAGE", "/clauses",
                $"Missing fragments {next}..{parts.Length}. End the last clause at {parts.Length}.");
    }
}
