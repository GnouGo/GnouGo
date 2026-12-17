using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningConstruction
{
    internal const string SelectedOperationRule = "selected_block_operation";

    internal static string FailureIdentity(PlanningSession state, PlanningConstructionCandidate candidate, string? planHash = null)
    {
        var hash = planHash ?? candidate.Hash;
        var compact = state.Construction!.Compact!;
        var identity = new JsonObject
        {
            ["baseline"] = candidate.BaseHash, ["plan"] = hash,
            ["scope"] = candidate.Extension.Scope,
            ["openScopes"] = Set(candidate.OpenScopes),
            ["closeScopes"] = Set(candidate.Extension.CloseScopes),
            ["complete"] = candidate.Extension.Complete,
            ["requirements"] = Set(compact.CurrentStep!.RequirementIds),
            ["associatedRequirements"] = Set(candidate.Extension.RequirementIds),
            ["closeRequirements"] = Set(compact.CurrentStep.CloseRequirementIds),
            ["commitments"] = new JsonArray(compact.PendingCommitments.OrderBy(item => item.Key, StringComparer.Ordinal)
                .Select(item => (JsonNode)new JsonObject
                {
                    ["requirement"] = item.Key,
                    ["bindings"] = new JsonArray(item.Value.Select(binding =>
                            (Operation: binding.Operation, Port: binding.Result?.Port, Output: binding.Result?.Output))
                        .Distinct().OrderBy(binding => binding.Operation, StringComparer.Ordinal)
                        .ThenBy(binding => binding.Port, StringComparer.Ordinal).ThenBy(binding => binding.Output, StringComparer.Ordinal)
                        .Select(binding => (JsonNode)new JsonObject
                        {
                            ["operation"] = binding.Operation, ["port"] = binding.Port, ["output"] = binding.Output
                        }).ToArray())
                }).ToArray())
        };
        identity["continuationBinding"] = Node(candidate.Extension.ContinuationBinding, PlanningJsonContext.Default.PlanningConstructionContinuationBinding);
        identity["boundaryTransitions"] = Node(candidate.Extension.BoundaryTransitions, PlanningJsonContext.Default.ListPlanningConstructionBoundaryTransition);
        return "candidate:v1:" + PlanningGraphCompiler.Fingerprint(identity.ToJsonString());

        static JsonArray Set(IEnumerable<string> values) =>
            new(values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
    }

    // Normalize only fresh identities. Accepted IDs and reconstruction
    // obligations are addresses, even if an operation happens to look alike.
    private static string? EquivalentFailure(PlanningSession state, PlanningConstructionCandidate candidate, TaskPlan plan)
    {
        if (candidate.AuthorizedPaths is not null || candidate.TaskIds.Count == 0) return null;
        var added = candidate.TaskIds.Except(state.Construction!.RebuildTasks.Select(task => task.Id), StringComparer.Ordinal)
            .Except(state.Plan is null ? [] : new TaskPlanSymbols(state.Plan).Tasks.Keys, StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);
        if (added.Count == 0) return null;
        var normalized = Clone(plan);
        var symbols = new TaskPlanSymbols(normalized);
        if (symbols.InvalidIds.Count != 0 || !added.IsSubsetOf(symbols.Tasks.Keys)) return null;
        var names = symbols.Tasks.Keys.Where(added.Contains).Select((id, index) => (id, index))
            .ToDictionary(pair => pair.id, pair => "/new/" + pair.index.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparer.Ordinal);
        foreach (var (task, _) in symbols.Tasks.Values)
        {
            if (names.TryGetValue(task.Id, out var name))
            {
                task.Id = name;
                if (task.Kind == "operation")
                {
                    task.Objective = "";
                    task.Inputs = task.Inputs.OrderBy(input => input.Name, StringComparer.Ordinal).ToList();
                }
            }
            task.DependsOn = task.DependsOn.Select(id => names.GetValueOrDefault(id, id)).ToList();
        }
        foreach (var value in symbols.Values.Values.SelectMany(site => TaskPlanCompiler.Values(site.Value)))
            if (value.Kind is "output" or "present" && value.Source is { } source && names.TryGetValue(source, out var name))
                value.Source = name;
        return "structural:" + FailureIdentity(state, candidate, Hash(normalized));
    }

    internal static bool PreviouslyRejected(PlanningSession state, PlanningConstructionCandidate candidate, string? planHash = null, TaskPlan? proposed = null)
    {
        var rejected = state.Construction!.FailedCandidates;
        if (rejected.Count == 0) return false;
        return Matches(FailureIdentity(state, candidate, planHash)) ||
            rejected.Any(key => key.StartsWith("structural:", StringComparison.Ordinal)) &&
            (proposed is not null || planHash is null) &&
            EquivalentFailure(state, candidate, proposed ?? candidate.Plan) is { } equivalent && Matches(equivalent);

        bool Matches(string identity) => rejected.Contains(identity, StringComparer.Ordinal) ||
            rejected.Contains(SelectionFailureIdentity(state, identity), StringComparer.Ordinal);
    }

    internal static void RecordRejection(PlanningSession state, PlanningConstructionCandidate candidate)
    {
        var selected = candidate.Diagnostics.Count > 0 && candidate.Diagnostics.All(finding =>
            finding.Code == PlanningCommitments.MissingOperation && finding.Rule == SelectedOperationRule);
        Record(FailureIdentity(state, candidate));
        if (EquivalentFailure(state, candidate, candidate.Plan) is { } equivalent) Record(equivalent);

        void Record(string identity)
        {
            if (selected) identity = SelectionFailureIdentity(state, identity);
            if (!state.Construction!.FailedCandidates.Contains(identity, StringComparer.Ordinal))
                state.Construction.FailedCandidates.Add(identity);
        }
    }

    private static string SelectionFailureIdentity(PlanningSession state, string identity)
    {
        var operations = state.Construction!.Compact!.CurrentStep!.OperationIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        return identity + ":selection:" + PlanningGraphCompiler.Fingerprint(new JsonArray(operations
            .Select(operation => (JsonNode?)JsonValue.Create(operation)).ToArray()).ToJsonString());
    }
}
