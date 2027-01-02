using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static class PlanningReviewReferenceDomains
{
    private const string Definition = "sharedReviewReferences";
    private const string Reference = "#/$defs/" + Definition;

    // Targets and evidence addresses use the same authenticated aliases after request preparation.
    // Only the overlapping members belong to both verdicts.
    internal static void Share(JsonNode? schema)
    {
        if (schema is not JsonObject root || root["$defs"]?[Definition] is not null ||
            Domains(root) is not { } domains ||
            domains.Targets["items"]?["enum"] is not JsonArray targets ||
            domains.Addresses["items"]?["enum"] is not JsonArray addresses ||
            targets.Count < 32 && targets.Count + addresses.Count + domains.Obligations + 3 <= PlanningContractValidation.MaximumStrictEnumValues)
            return;

        var targetIds = Strings(targets);
        var addressIds = Strings(addresses);
        var shared = targetIds.Intersect(addressIds, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        if (shared.Count < 2) return;
        var definitions = (JsonObject)(root["$defs"] ??= new JsonObject());
        definitions[Definition] = PlanningSchemas.Enum(shared.Order(StringComparer.Ordinal).ToArray());
        domains.Targets["items"] = Items(targetIds);
        domains.Addresses["items"] = Items(addressIds);

        JsonObject Items(string[] ids)
        {
            var reference = PlanningSchemas.Ref(Definition);
            var remaining = ids.Where(id => !shared.Contains(id)).ToArray();
            return remaining.Length == 0 ? reference :
                new JsonObject { ["anyOf"] = new JsonArray(reference, PlanningSchemas.Enum(remaining)) };
        }
    }

    // Expand only on private copies used for validating a frozen request or presenting its canonical form.
    internal static bool Expand(JsonNode? schema)
    {
        if (schema is not JsonObject root || root["$defs"] is not JsonObject definitions ||
            definitions[Definition]?["enum"] is not JsonArray shared || Domains(root) is not { } domains)
            return false;
        var targets = Expanded(domains.Targets["items"]);
        var addresses = Expanded(domains.Addresses["items"]);
        if (targets is null || addresses is null) return false;
        domains.Targets["items"] = targets;
        domains.Addresses["items"] = addresses;
        definitions.Remove(Definition);
        if (definitions.Count == 0) root.Remove("$defs");
        return true;

        JsonObject? Expanded(JsonNode? items)
        {
            if (items?["$ref"]?.ToString() == Reference) return PlanningSchemas.Enum(Strings(shared));
            if (items?["anyOf"] is not JsonArray { Count: 2 } alternatives ||
                alternatives[0]?["$ref"]?.ToString() != Reference || alternatives[1]?["enum"] is not JsonArray remainder)
                return null;
            return PlanningSchemas.Enum([.. Strings(shared), .. Strings(remainder)]);
        }
    }

    internal static void SortCanonical(JsonNode? schema)
    {
        if (Domains(schema) is not { } domains) return;
        foreach (var list in new[] { domains.Targets, domains.Addresses })
            if (list["items"]?["enum"] is JsonArray values)
                list["items"] = PlanningSchemas.Enum(Strings(values).Order(StringComparer.Ordinal).ToArray());
    }

    private static (JsonObject Targets, JsonObject Addresses, int Obligations)? Domains(JsonNode? schema)
    {
        if (schema?["properties"]?["decision"]?["anyOf"] is not JsonArray { Count: 3 } branches ||
            branches[1]?["properties"] is not JsonObject change || branches[2]?["properties"] is not JsonObject context ||
            change["verdict"]?["enum"]?[0]?.ToString() != "needs_change" ||
            context["verdict"]?["enum"]?[0]?.ToString() != "needs_context" ||
            change["targets"] is not JsonObject targets || context["contextRequests"] is not JsonObject addresses ||
            change["obligations"]?["items"]?["enum"] is not JsonArray obligations)
            return null;
        return (targets, addresses, obligations.Count);
    }

    private static string[] Strings(JsonArray values) => values.Select(v => v!.GetValue<string>()).ToArray();
}
