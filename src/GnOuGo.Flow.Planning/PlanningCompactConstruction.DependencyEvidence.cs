using System.Text;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    private static string? SelectedCheckpointResult(PlanningSession state, int index)
    {
        if (state.Plan is null || CurrentBlock(state)?.Dependencies is not { Count: > 0 } dependencies) return null;
        var history = state.Construction!.Checkpoints;
        var checkpoint = history[index];
        if (checkpoint.InvalidatedTaskIds.Count != 0) return null;
        var block = checkpoint.Step?.BlockId;
        if (block is null && index > 0 && checkpoint.Step is { Kind: "revision" } revision)
        {
            // Scoped operator revisions have no business block of their own.
            // Reconnect only an exact replacement on its predecessor's baseline.
            var previous = history[index - 1];
            if (!string.IsNullOrEmpty(checkpoint.BaseHash) && previous.PlanHash == checkpoint.BaseHash && revision.BaseHash == checkpoint.BaseHash &&
                previous.InvalidatedTaskIds.Count > 0 && previous.InvalidatedTaskIds.All(checkpoint.TaskIds.Contains) &&
                checkpoint.TaskIds.All(previous.TaskIds.Contains))
                block = previous.Step?.BlockId;
        }
        return block is not null && dependencies.Any(dependency => dependency.ResultId == "result:" + block) ? "result:" + block : null;
    }

    private static string CheckpointEvidenceAddress(PlanningSession state, int index) =>
        state.Phase == ImplementationPurpose && state.Construction!.Candidate is null && SelectedCheckpointResult(state, index) is not null
            ? $"page:checkpoint-contribution:{index}:0" : $"page:checkpoint:{index}";

    private static JsonObject? DependencyCheckpoints(PlanningSession state)
    {
        if (state.Phase != ImplementationPurpose || state.Construction!.Candidate is not null || CurrentBlock(state)?.Dependencies.Count is not > 0) return null;
        var checkpoints = state.Construction!.Checkpoints.Select((checkpoint, index) => (checkpoint, index, result: SelectedCheckpointResult(state, index)))
            .Where(item => item.result is not null).ToArray();
        if (checkpoints.Length == 0) return null;
        return new()
        {
            ["total"] = checkpoints.Length, ["directory"] = checkpoints.Length > 4 ? "page:checkpoint-directory:0" : null,
            ["items"] = new JsonArray(checkpoints.TakeLast(4).Select(item => (JsonNode)new JsonObject
            {
                ["resultId"] = item.result, ["sequence"] = item.checkpoint.Sequence,
                ["evidence"] = $"page:checkpoint-contribution:{item.index}:0"
            }).ToArray())
        };
    }

    // A completed dependency can contribute to a new responsibility. Show the
    // accepted declarations and branch exports used to assess that claim.
    // Historical fragments, including superseded declarations, stay available
    // through their original address. Neither view grants completion authority.
    private static JsonObject? DependencyCheckpointPage(PlanningSession state, int index, int offset)
    {
        if (state.Phase != ImplementationPurpose || state.Construction!.Candidate is not null || index < 0 || index >= state.Construction.Checkpoints.Count || offset < 0) return null;
        var checkpoint = state.Construction.Checkpoints[index];
        if (SelectedCheckpointResult(state, index) is not { } result) return null;
        var symbols = new TaskPlanSymbols(state.Plan!);
        var tasks = checkpoint.TaskIds.Distinct(StringComparer.Ordinal).Where(symbols.Tasks.ContainsKey).ToArray();
        var scopes = checkpoint.ClosedScopes.Concat(symbols.Scopes.Where(scope => scope.Owner is { } owner &&
                tasks.Contains(owner.Id, StringComparer.Ordinal)).Select(scope => scope.Path)).Distinct(StringComparer.Ordinal)
            .Where(path => !state.Construction.OpenScopes.Contains(path, StringComparer.Ordinal))
            .Select(path => symbols.Scopes.SingleOrDefault(scope => scope.Path == path)).OfType<TaskPlanSymbols.Scope>().ToArray();
        var total = tasks.Length + scopes.Length;
        if (offset > 0 && offset >= total) return null;
        var items = new JsonArray();
        var remainingBytes = ContinuedScopePreviewBytes;
        for (var i = offset; i < total && items.Count < 8; i++)
        {
            JsonObject row;
            JsonNode declaration;
            string field;
            if (i < tasks.Length)
            {
                var id = tasks[i];
                row = new() { ["task"] = id, ["scope"] = symbols.Tasks[id].Scope.Path, ["evidence"] = "task:" + id };
                declaration = PlanningConstruction.LocatedTaskNode(symbols, id);
                field = "declaration";
            }
            else
            {
                var scope = scopes[i - tasks.Length];
                row = new() { ["closedScope"] = scope.Path, ["evidence"] = "scope:" + scope.Path };
                declaration = PlanningConstruction.Node(scope.Source.Outputs, PlanningJsonContext.Default.ListTaskOutput)!;
                field = "outputs";
            }
            var size = Encoding.UTF8.GetByteCount(PlanningJsonTransport.Prompt(declaration));
            if (size <= remainingBytes)
            {
                row[field] = declaration;
                remainingBytes -= size;
            }
            items.Add((JsonNode)row);
        }
        return new()
        {
            ["basis"] = "current_accepted_plan", ["baseHash"] = PlanningConstruction.Hash(state.Plan),
            ["sequence"] = checkpoint.Sequence, ["checkpointHash"] = checkpoint.PlanHash,
            ["requirementIds"] = List(checkpoint.RequirementIds), ["resultId"] = result,
            ["evidence"] = $"page:checkpoint:{index}", ["items"] = items, ["offset"] = offset, ["total"] = total,
            ["next"] = offset + items.Count < total ? $"page:checkpoint-contribution:{index}:{offset + items.Count}" : null
        };
    }

    internal static PlanningConstructionCheckpoint[] DependencyCompletionBasis(PlanningSession state)
    {
        var construction = state.Construction!;
        var compact = State(state);
        if (state.Plan is not { } plan || CurrentBlock(state) is not { CompletionCheckpoint: null, Dependencies.Count: > 0 } block ||
            compact.CurrentStep is not { Kind: "close", DiscoveryComplete: true, Scope: "/root", CloseScopes.Count: 0, CloseRequirementIds.Count: 0,
                OutputNames.Count: 0, Inputs.Count: > 0, OperationIds.Count: 0, GroupId: null, ReuseScopeOutputs: false, ContinuationBinding: null } step ||
            step.BlockId != block.Id || step.BaseHash != PlanningConstruction.Hash(plan) || step.Prerequisites?.Count > 0 ||
            state.EditablePaths is not null || compact.ReplacementScope is not null || compact.ResumingStepId is not null ||
            compact.SuspendedSteps?.Any(Active) == true || construction.RebuildTasks.Count != 0 ||
            compact.PendingCommitments.Any(item => item.Value.Count > 0) || !construction.OpenScopes.SequenceEqual(["/root"]) ||
            !step.RequirementIds.ToHashSet(StringComparer.Ordinal).SetEquals(block.RequirementIds) ||
            BusinessBlockCheckpoints(state).Any(checkpoint => checkpoint.TaskIds.Count > 0)) return [];

        var sources = step.Inputs.Select(input => input.Source).OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (!sources.SetEquals(step.DependencyTaskIds) || !sources.SetEquals(step.InputTaskIds)) return [];
        var symbols = new TaskPlanSymbols(plan);
        if (step.Inputs.Any(input => input is not { Kind: "output", Source: { } id, Port: { } port, SelectedFields: null } ||
            !symbols.Tasks.TryGetValue(id, out var site) || site.Scope.Path != step.Scope ||
            !NavigationPorts(state, site.Task).Contains(port, StringComparer.Ordinal))) return [];
        var contributions = construction.Checkpoints.Where((checkpoint, index) => SelectedCheckpointResult(state, index) is not null &&
            checkpoint.TaskIds.Any(sources.Contains)).ToArray();
        return sources.IsSubsetOf(contributions.SelectMany(checkpoint => checkpoint.TaskIds)) ? contributions : [];
    }

    internal static bool ReviewsDependencyCompletion(PlanningSession state, PlanningConstructionCandidate candidate) =>
        candidate.Extension is { CompleteBlock: true, Complete: false } && candidate.TaskIds.Count == 0 &&
        candidate.BaseHash == candidate.Hash && DependencyCompletionBasis(state).Length > 0;

    private static JsonArray ReviewedDependencyClaims(PlanningSession state)
    {
        var claims = new JsonArray();
        var checkpoints = state.Construction!.Checkpoints;
        foreach (var completion in checkpoints)
        {
            if (completion is not { TaskIds.Count: 0, Step: { } step } ||
                completion.Reviews.FirstOrDefault(row => row["purpose"]?.ToString() == "construction_transition")?["dependencyCheckpoints"]
                    is not JsonArray { Count: > 0 } sources) continue;
            var block = State(state).Blocks?.SingleOrDefault(item => item.Id == step.BlockId && item.CompletionCheckpoint == completion.Sequence);
            if (block is null || BusinessBlockReview(state, block) is null) continue;
            var contributions = sources.Select(item => checkpoints.SingleOrDefault(checkpoint =>
                checkpoint.Sequence == item!.GetValue<int>() && checkpoint.Sequence < completion.Sequence && checkpoint.InvalidatedTaskIds.Count == 0)).ToArray();
            if (contributions.Any(item => item is null) ||
                !step.DependencyTaskIds.ToHashSet(StringComparer.Ordinal).IsSubsetOf(contributions.SelectMany(item => item!.TaskIds))) continue;
            claims.Add((JsonNode)new JsonObject { ["block"] = block.Id, ["objective"] = block.Objective,
                ["requirementIds"] = List(block.RequirementIds), ["dependencies"] = List(block.Dependencies.Select(item => item.ResultId)),
                ["executionObserved"] = false });
        }
        return claims;
    }
}
