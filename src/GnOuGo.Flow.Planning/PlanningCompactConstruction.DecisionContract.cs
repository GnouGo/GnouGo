using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    private sealed record OfferedProducer(string TaskId, ImmutableArray<string?> Ports);
    internal sealed record BindingChoice(string Kind, string? Source, string? Port);
    internal sealed record ScopeBindings(ImmutableArray<BindingChoice> Direct, ImmutableArray<BindingChoice> Projectable,
        ImmutableArray<string> FieldNames = default, ImmutableArray<string> PortFields = default);
    internal sealed record OfferedOperation(string Id, string Version, string Hash);

    // All packing trials for one implementation request share this accepted
    // baseline. Application and recovery construct their own current authority.
    internal sealed class ImplementationDirectory(PlanningSession state)
    {
        internal TaskPlanSymbols Symbols { get; } = new(state.Plan ?? PlanningConstruction.InitialPlan(state));
        internal PlanningCapability[] Contracts { get; } = KnownOperationContracts(state).ToArray();
        private List<(string Address, JsonObject Page)>? _operations;
        internal List<(string Address, JsonObject Page)> Operations => _operations ??= KnownOperationPages(state, Contracts);
        private readonly Dictionary<string, bool> _evidence = new(StringComparer.Ordinal);

        internal bool CanOfferEvidence(string address)
        {
            if (!_evidence.TryGetValue(address, out var allowed))
                _evidence[address] = allowed = CanOfferContractEvidence(state, address);
            return allowed;
        }
    }

    // All coordinates belong to this displayed page of the accepted plan.
    // The durable request stores the rendered choices and exact evidence.
    internal sealed record ImplementationDecisionContract(
        long Revision, string PlanHash, string? BlockId, string? ReplacementScope, bool CompletionOnly,
        ImmutableArray<string> Scopes, ImmutableArray<string> Groups, ImmutableArray<string> Requirements,
        ImmutableArray<string> ClosingRequirements, ImmutableArray<string> Outputs, ImmutableArray<OfferedOperation> Operations,
        ImmutableDictionary<(string Scope, int Checkpoint), ScopeBindings> Bindings,
        ImmutableHashSet<string> ClosableScopes, ImmutableHashSet<string> ReusableScopes);

    internal static ImplementationDecisionContract ImplementationDecision(PlanningSession state, JsonObject page, ImplementationDirectory? directory = null)
    {
        var construction = state.Construction!;
        var block = CurrentBlock(state);
        var requirements = block?.RequirementIds.ToImmutableArray() ?? [.. SelectionRequirementIds(state)];
        var replacement = State(state).ReplacementScope;
        var visible = (page["scopes"] as JsonArray ?? []).Select(row => row!["path"]!.GetValue<string>())
            .Concat(construction.OpenScopes.Where(path => page["evidence"]?["scope:" + path]?["path"]?.ToString() == path));
        var scopes = (replacement is null ? visible : [replacement]).Intersect(construction.OpenScopes, StringComparer.Ordinal);
        // The progress view may identify a missing public result on a later
        // directory page. That exact original name is already in this decision.
        var missing = (page["overallProgress"]?["missingDeliverableBindings"] as JsonArray ?? [])
            .OfType<JsonObject>().Select(row => row["name"]?.ToString()).OfType<string>();
        var outputs = OutputPage(state).Select(output => output.Name).Concat(missing)
            .Intersect((state.Requirements?.Outputs ?? []).Select(output => output.Name), StringComparer.Ordinal);
        directory ??= new(state);
        var symbols = directory.Symbols;
        var selectedScopes = scopes.ToImmutableArray();
        var closing = requirements.Where(id => CanClaimRequirementCompletion(state, id)).ToImmutableArray();
        var closable = selectedScopes.Where(scope => (scope != "/root" || closing.Length <= 4) &&
            ClosurePresentation(state, new() { Scope = scope, Kind = "close", CloseRequirementIds = [.. closing] }, symbols).CloseScope);
        return new(state.Revision, PlanningConstruction.Hash(state.Plan), block?.Id, replacement, CompletionOnly(state),
            selectedScopes, PresentedGroups(state, page), requirements, closing,
            [.. outputs], ResolvePresentedOperations(state, page, directory.Operations),
            ResolveBindings(state, page, symbols, requirements.IsEmpty ? [] : selectedScopes),
            closable.ToImmutableHashSet(StringComparer.Ordinal),
            selectedScopes.Where(scope => AcceptedScopeCheckpoint(state, scope, symbols) is not null).ToImmutableHashSet(StringComparer.Ordinal));
    }

    // A checkpoint can advance the storage revision while retaining the same issued
    // decision. Bind the semantic coordinates separately from attempt accounting.
    internal static string? DecisionBasis(PlanningSession state, int version = 3)
    {
        if (state.Construction is not { Compact: { } compact } construction) return null;
        var checkpoint = construction.Checkpoints.LastOrDefault();
        var basis = new JsonObject
        {
            ["tenant"] = state.Request.TenantId, ["session"] = state.Request.SessionId,
            ["plan"] = PlanningConstruction.Hash(state.Plan), ["candidate"] = construction.Candidate?.Hash,
            ["block"] = CurrentBlock(state) is not { } block ? null : PlanningConstruction.Node(block, PlanningJsonContext.Default.PlanningConstructionBlock),
            ["step"] = compact.CurrentStep is not { } step ? null : PlanningConstruction.Node(step, PlanningJsonContext.Default.PlanningConstructionStep),
            ["replacement"] = compact.ReplacementScope, ["openScopes"] = List(construction.OpenScopes),
            ["editable"] = state.EditablePaths is null ? null : List(state.EditablePaths),
            ["authorized"] = construction.Candidate?.AuthorizedPaths is { } paths ? List(paths) : null,
            ["checkpoint"] = checkpoint?.Sequence, ["invalidations"] = construction.Invalidations.Count,
            ["requirements"] = state.Requirements is null ? null : PlanningConstruction.Node(state.Requirements, PlanningJsonContext.Default.PlanningRequirements),
            ["policy"] = PlanningConstruction.Node(state.Request.Policy, PlanningJsonContext.Default.PlanningPolicy),
            ["catalogPolicy"] = state.Catalog is null ? null : PlanningConstruction.Node(state.Catalog.Policy, PlanningJsonContext.Default.PlanningPolicy),
            ["allowedStepTypes"] = state.Catalog is null ? null : List(state.Catalog.AllowedStepTypes)
        };
        if (version == 1) return PlanningGraphCompiler.Fingerprint(basis.ToJsonString());
        // A catalog can change under the same capability ID and version. Keep
        // both the resolved contracts and the effective compiler catalog pinned.
        basis["catalog"] = state.Catalog is null ? null : PlanningGraphCompiler.Fingerprint(
            System.Text.Json.JsonSerializer.Serialize(state.Catalog, PlanningJsonContext.Default.PlanningCatalog));
        basis["resolved"] = List(state.Discovery.Resolved.Select(ContractHash));
        if (version == 2) return "v2:" + PlanningGraphCompiler.Fingerprint(basis.ToJsonString());
        basis["original"] = PlanningGraphCompiler.Fingerprint(state.Request.Prompt);
        basis["candidateContent"] = construction.Candidate is { } candidate ? PlanningConstruction.Hash(candidate.Plan) : null;
        basis["obligations"] = new JsonArray(construction.Requirements.Select(requirement =>
            PlanningConstruction.Node(requirement, PlanningJsonContext.Default.PlanningConstructionRequirement)).ToArray());
        basis["consumers"] = new JsonArray((compact.SuspendedSteps ?? []).Select(consumer =>
            PlanningConstruction.Node(consumer, PlanningJsonContext.Default.PlanningConstructionSuspendedStep)).ToArray());
        basis["resuming"] = compact.ResumingStepId;
        return "v3:" + PlanningGraphCompiler.Fingerprint(basis.ToJsonString());
    }

    internal static ImmutableArray<string> ClosedGroups(PlanningSession state) =>
        [.. (state.Plan?.Groups ?? []).Where(group => !GroupBodyOpen(state.Construction!.OpenScopes, group.Id) &&
            (PlanningTokenThresholds.OptimizationAdvisory(state.Request) || group.Id.EnumerateRunes().Count() <= 96)).Select(group => group.Id)];

    private static ImmutableArray<string> PresentedGroups(PlanningSession state, JsonObject page)
    {
        var evidence = page["evidence"] as JsonObject ?? [];
        var directories = evidence.Where(item => item.Key.StartsWith("page:interfaces:", StringComparison.Ordinal))
            .Select(item => item.Value).Prepend(page["interfaces"]).OfType<JsonArray>();
        var ids = directories.SelectMany(rows => rows.OfType<JsonObject>()).Select(row => row["group"]?.ToString())
            .Concat((page["nextDecision"]?["unmetCommitments"] as JsonArray ?? []).Select(row => row?["group"]?.ToString()))
            .Concat(evidence.Where(item => item.Key.StartsWith("group:", StringComparison.Ordinal) &&
                item.Value?["id"]?.ToString() == item.Key[6..]).Select(item => item.Key[6..]))
            .Append(State(state).CurrentStep?.GroupId).OfType<string>();
        return [.. ids.Intersect(ClosedGroups(state), StringComparer.Ordinal)];
    }

    private static ImmutableArray<OfferedOperation> ResolvePresentedOperations(PlanningSession state, JsonNode page,
        List<(string Address, JsonObject Page)>? pages = null)
    {
        if (page["knownOperations"] is null && !(page["evidence"] as JsonObject ?? [])
            .Any(item => item.Key.StartsWith("page:operations:", StringComparison.Ordinal))) return [];
        var offered = ImmutableArray.CreateBuilder<OfferedOperation>();
        pages ??= KnownOperationPages(state);
        foreach (var (index, (address, directory)) in pages.Index())
        {
            var current = Operations(directory).ToHashSet();
            if (index == 0) offered.AddRange(Operations(page["knownOperations"]).Where(current.Contains));
            offered.AddRange(Operations(page["evidence"]?[address]).Where(current.Contains));
        }
        return [.. offered.Distinct()];

        static IEnumerable<OfferedOperation> Operations(JsonNode? directory) =>
            (directory?["items"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(row => row["id"] is JsonValue && row["version"] is JsonValue && row["hash"] is JsonValue)
                .Select(row => new OfferedOperation(row["id"]!.GetValue<string>(), row["version"]!.GetValue<string>(), row["hash"]!.GetValue<string>()));
    }
}
