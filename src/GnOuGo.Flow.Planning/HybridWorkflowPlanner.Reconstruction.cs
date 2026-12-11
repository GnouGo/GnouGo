using System.Text.Json;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

public sealed partial class HybridWorkflowPlanner
{
    private static bool AwaitingScopedRepairAnswer(PlanningSession state) =>
        state is { Status: PlanningStatus.Clarification, PendingCall: null, PendingQuestions.Count: > 0,
            Construction.Compact.CurrentStep.Kind: "revision", Construction.Candidate: { AuthorizedPaths.Count: > 0 } candidate } &&
        candidate.BaseHash == PlanningConstruction.Hash(state.Plan);

    private static void PrepareReconstruction(PlanningSession state, IReadOnlyList<PlanTask> replacements, string objective)
    {
        var accepted = state.Plan!;
        var construction = state.Construction!;
        var symbols = new TaskPlanSymbols(accepted);
        if (construction.RebuildTasks.Count != 0 || replacements.Count == 0 ||
            replacements.Any(task => task is null || string.IsNullOrWhiteSpace(task.Id) || !symbols.Tasks.ContainsKey(task.Id)) ||
            replacements.Select(task => task.Id).Distinct(StringComparer.Ordinal).Count() != replacements.Count)
            throw new PlanningConflictException("Choose distinct accepted task identities outside any unfinished rollback.");

        var ids = replacements.Select(task => task.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            for (var scope = symbols.Tasks[id].Scope; scope.Owner is { } owner; scope = scope.Parent!)
                if (ids.Contains(owner.Id)) throw new PlanningConflictException("Reconstructed tasks cannot overlap.");
            if (construction.OpenScopes.Any(path => path.StartsWith("/tasks/" + id + "/", StringComparison.Ordinal)))
                throw new PlanningConflictException("Close active child scopes before reconstructing their owner.");
        }

        var tree = JsonSerializer.SerializeToNode(accepted, PlanningJsonContext.Default.TaskPlan)!;
        var index = PlanningRepairPatch.Index(tree);
        var paths = replacements.Select(task => "/tasks/" + task.Id).ToList();
        foreach (var task in replacements)
            index["/tasks/" + task.Id].Set(JsonSerializer.SerializeToNode(task, PlanningJsonContext.Default.PlanTask));

        var revised = tree.Deserialize(PlanningJsonContext.Default.TaskPlan)!;
        if (TaskPlanCompiler.IdentityDiagnostics(revised, includeReferences: false).Count != 0)
            throw new PlanningConflictException("Reconstructed tasks must retain globally unique task identities.");
        var hash = PlanningConstruction.Hash(revised);
        var baseHash = PlanningConstruction.Hash(accepted);
        if (hash == baseHash) throw new PlanningConflictException("Reconstruction must change the retained implementation.");
        var taskIds = TaskPlanRevisions.Tasks(new TaskScope { Tasks = replacements.ToList() }).Select(task => task.Id).ToList();
        var selectedScope = symbols.Tasks[replacements[0].Id].Scope.Path;
        if (replacements.Any(task => symbols.Tasks[task.Id].Scope.Path != selectedScope)) selectedScope = "/root";
        construction.Candidate = new()
        {
            BaseHash = baseHash, Hash = hash, Plan = revised, AuthorizedPaths = paths,
            TaskIds = taskIds, OpenScopes = construction.OpenScopes.ToList(), Extension = new() { Scope = selectedScope }
        };
        PlanningConstruction.PreserveAccepted(state, revised);
        if (PlanningOptimizationThresholds.Exceeded(state, "reconstruction", "recursive_tasks", taskIds.Count, construction.Limits.MaxTasksPerDraft))
            throw new PlanningConflictException("Reconstruction exceeds the captured recursive task limit.");
        PlanningCompactConstruction.RevisionStep(state, objective);
        if (PlanningConstruction.PreviouslyRejected(state, construction.Candidate))
            throw new PlanningConflictException("This reconstruction was already rejected against the same accepted work.");
    }
}
