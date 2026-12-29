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

    internal static void Resolve(PlanningConstructionSource page, JsonObject issued, JsonArray clauses)
    {
        if (issued[Field] is not JsonArray fragments || issued["id"]?.ToString() != page.Id ||
            issued["version"]?.ToString() != page.Version || issued["continuationOf"]?.ToString() != page.ContinuationOf ||
            page.Version != PlanningGraphCompiler.Fingerprint(page.Text) ||
            fragments.Any(item => item is not JsonValue value || !value.TryGetValue<string>(out var text) || string.IsNullOrEmpty(text)) ||
            string.Concat(fragments.Select(item => item!.GetValue<string>())) != page.Text)
            throw new PlanningConflictException("The issued source fragments do not match this page, revision or continuation.");
        var next = 1;
        for (var i = 0; i < clauses.Count; i++)
        {
            var clause = clauses[i]!.AsObject();
            var end = clause["through"]?.GetValue<int>() ?? 0;
            if (end < next || end > fragments.Count)
                PlanningConstruction.Fail("CONSTRUCTION_SOURCE_COVERAGE", $"/clauses/{i}/through",
                    $"Rejected endpoint {end}. The next uncovered fragment is {next}. Choose {next}..{fragments.Count} in increasing order.");
            var text = new StringBuilder();
            while (next <= end) text.Append(fragments[next++ - 1]!.GetValue<string>());
            clause.Remove("through");
            clause["text"] = text.ToString();
        }
        if (next <= fragments.Count)
            PlanningConstruction.Fail("CONSTRUCTION_SOURCE_COVERAGE", "/clauses",
                $"Missing fragments {next}..{fragments.Count}. End the last clause at {fragments.Count}.");
    }
}
