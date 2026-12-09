using System.Collections.Immutable;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    internal sealed record OfferedOperation(string Id, string Version, string Hash);

    // All coordinates belong to this displayed page of the accepted plan.
    // The durable request stores the rendered choices and exact evidence.
    internal sealed record ImplementationDecisionContract(
        long Revision, string PlanHash, string? BlockId, string? ReplacementScope, bool CompletionOnly,
        ImmutableArray<string> Scopes, ImmutableArray<string> Groups, ImmutableArray<string> Requirements,
        ImmutableArray<string> ClosingRequirements, ImmutableArray<string> Outputs, ImmutableArray<OfferedOperation> Operations);

    internal static ImplementationDecisionContract ImplementationDecision(PlanningSession state, JsonObject page)
    {
        var construction = state.Construction!;
        var block = CurrentBlock(state);
        var requirements = block?.RequirementIds.ToImmutableArray() ?? [.. SelectionRequirementIds(state)];
        var replacement = State(state).ReplacementScope;
        var visible = (page["scopes"] as JsonArray ?? []).Select(row => row!["path"]!.GetValue<string>())
            .Concat(construction.OpenScopes.Where(path => page["evidence"]?["scope:" + path]?["path"]?.ToString() == path));
        var scopes = (replacement is null ? visible : [replacement]).Intersect(construction.OpenScopes, StringComparer.Ordinal);
        return new(state.Revision, PlanningConstruction.Hash(state.Plan), block?.Id, replacement, CompletionOnly(state),
            [.. scopes], ClosedGroups(state), requirements, [.. requirements.Where(id => CanClaimRequirementCompletion(state, id))],
            [.. OutputPage(state).Select(output => output.Name)], ResolvePresentedOperations(state, page));
    }

    private static ImmutableArray<string> ClosedGroups(PlanningSession state) =>
        [.. (state.Plan?.Groups ?? []).Where(group => !GroupBodyOpen(state.Construction!.OpenScopes, group.Id)).Select(group => group.Id)];

    private static IEnumerable<OfferedOperation> PresentedOperations(JsonNode page)
    {
        var directories = (page["evidence"] as JsonObject ?? [])
            .Where(item => item.Key.StartsWith("page:operations:", StringComparison.Ordinal))
            .Select(item => item.Value).Prepend(page["knownOperations"]);
        return directories.SelectMany(directory => directory?["items"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(row => row["id"] is JsonValue && row["version"] is JsonValue && row["hash"] is JsonValue)
            .Select(row => new OfferedOperation(row["id"]!.GetValue<string>(), row["version"]!.GetValue<string>(), row["hash"]!.GetValue<string>()));
    }

    private static ImmutableArray<OfferedOperation> ResolvePresentedOperations(PlanningSession state, JsonNode page)
    {
        var offered = PresentedOperations(page).ToArray();
        if (offered.Length == 0) return [];
        var current = KnownOperationContracts(state).Select(capability => new OfferedOperation(
            TaskOperations.Describe(capability).Id, capability.Version, ContractHash(capability)));
        return [.. offered.Intersect(current)];
    }
}
