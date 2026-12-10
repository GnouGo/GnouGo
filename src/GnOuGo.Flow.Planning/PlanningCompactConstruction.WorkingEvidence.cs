using System.Globalization;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    private const int EvidencePageSize = 4;
    private const int EvidenceDirectorySize = 6;
    private const string HistoryPrefix = "page:retained-";

    // The durable originals belong to the session. A cursor can only select a
    // presentation of those bytes. It cannot run the original evidence action.
    private static JsonObject? WorkingEvidence(PlanningSession state, out JsonObject? directory)
    {
        directory = null;
        var construction = state.Construction!;
        if (construction.Evidence is not { Count: > 8 } originals) return construction.Evidence?.DeepClone().AsObject();
        var step = State(state).CurrentStep!;
        var required = CurrentPrerequisiteAddresses(state);
        required.UnionWith(step.InputTaskIds.Concat(step.DependencyTaskIds).Select(id => "task:" + id));
        required.UnionWith(step.RequirementIds.Select(id => "requirement:" + id));
        required.UnionWith(step.OutputNames.Select(name => "output:" + name));
        required.Add("scope:" + step.Scope);
        if (step.GroupId is { } group) required.Add("group:" + group);
        required.UnionWith(construction.InspectedEvidenceWindow ?? originals.TakeLast(1).Select(pair => pair.Key));
        var active = new JsonObject();
        var historical = new List<string>();
        foreach (var (address, value) in originals)
        {
            if (required.Contains(address) || value is JsonObject fields && fields["id"] is JsonValue id &&
                step.OperationIds.Contains(id.ToString(), StringComparer.Ordinal))
                active[address] = value?.DeepClone();
            else historical.Add(address);
        }
        if (historical.Count == 0) return active;
        historical.Sort(StringComparer.Ordinal);
        var pages = historical.Chunk(EvidencePageSize).ToArray();
        var selected = construction.RetainedEvidencePage;
        var index = 0;
        if (selected?.Split(':') is ["page", var kind, var position, _] && kind is "retained-values" or "retained-index" &&
            int.TryParse(position, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) && offset < pages.Length &&
            selected == Token(kind["retained-".Length..], offset))
            index = offset / EvidenceDirectorySize * EvidenceDirectorySize;
        string Token(string kind, int offset)
        {
            var keys = kind == "values" ? pages[offset] : pages.Skip(offset).Take(EvidenceDirectorySize).SelectMany(page => page);
            var identity = new JsonArray(state.Request.TenantId, state.Request.SessionId, step.Id, step.BaseHash);
            foreach (var key in keys)
                identity.Add((JsonNode)new JsonArray(key, PlanningGraphCompiler.Fingerprint(originals[key]?.ToJsonString() ?? "null")));
            return HistoryPrefix + kind + ":" + offset.ToString(CultureInfo.InvariantCulture) + ":" +
                PlanningGraphCompiler.Fingerprint(identity.ToJsonString());
        }
        var rows = new JsonArray();
        directory = new JsonObject { ["total"] = historical.Count, ["items"] = rows };
        for (var i = index; i < Math.Min(pages.Length, index + EvidenceDirectorySize); i++)
        {
            var token = Token("values", i);
            rows.Add((JsonNode)new JsonObject { ["originals"] = List(pages[i]), ["evidence"] = token });
            if (selected != token) continue;
            var values = new JsonObject();
            foreach (var address in pages[i]) values[address] = originals[address]?.DeepClone();
            directory["values"] = values;
        }
        if (index > 0) directory["previous"] = Token("index", index - EvidenceDirectorySize);
        if (index + EvidenceDirectorySize < pages.Length) directory["next"] = Token("index", index + EvidenceDirectorySize);
        return active;
    }

    private static IEnumerable<string> HistoryChoices(JsonNode? directory)
    {
        if (directory is null) yield break;
        foreach (var row in directory["items"]!.AsArray())
            if (row?["evidence"] is JsonValue token) yield return token.GetValue<string>();
        foreach (var key in new[] { "previous", "next" })
            if (directory[key] is JsonValue token) yield return token.GetValue<string>();
    }

    internal static bool SelectHistoryPage(PlanningSession state, IReadOnlyList<string> requests)
    {
        if (!requests.Any(address => address.StartsWith(HistoryPrefix, StringComparison.Ordinal))) return false;
        _ = WorkingEvidence(state, out var directory);
        if (requests.Count != 1 || !HistoryChoices(directory).Contains(requests[0], StringComparer.Ordinal))
            PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "Select one exact retained evidence page from the current directory.");
        state.Construction!.RetainedEvidencePage = requests[0];
        return true;
    }
}
