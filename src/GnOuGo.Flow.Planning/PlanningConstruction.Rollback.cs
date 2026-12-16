using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningConstruction
{
    // A rollback can remove the very field the operator needs to correct. Restore only
    // the exact previously accepted baseline before issuing the ordinary scoped patch.
    internal static TaskPlan? RestoreRevisionBaseline(PlanningSession state, IReadOnlyList<string> paths)
    {
        if (state is not { Status: PlanningStatus.Stopped, PendingCall: null, ApprovedHash: null, Plan: { } plan,
                Construction: { Candidate: null } construction } || paths.Count == 0 ||
            construction.Invalidations.LastOrDefault() is not { Scopes.Count: > 0 } rollback) return null;
        var present = new TaskPlanSymbols(plan);
        var originals = rollback.Tasks.ToDictionary(task => task.Id, StringComparer.Ordinal);
        if (!paths.All(path => path?.Split('/') is ["", "tasks", var id, ..] && originals.ContainsKey(id) &&
            !present.Tasks.ContainsKey(id))) return null;
        if (Hash(plan) != rollback.AfterHash || construction.Checkpoints.LastOrDefault()?.PlanHash != rollback.BeforeHash)
            throw new PlanningConflictException("The scoped revision does not identify the current rollback boundary.");

        var result = Clone(plan);
        var retained = new TaskPlanSymbols(result);
        foreach (var placement in rollback.Scopes)
        {
            // A removed parent already contains its original children and their exports.
            if (retained.Scopes.SingleOrDefault(s => s.Path == placement.Path) is not { } scope) continue;
            scope.Source.Tasks = placement.Tasks.Select(FindOriginal).ToList();
            scope.Source.Always = placement.Always.Select(FindOriginal).ToList();
            scope.Source.Outputs = placement.Outputs.ToList();
        }
        if (Hash(result) != rollback.BeforeHash || RebuildFindings(state, result, complete: true).Any())
            throw new PlanningConflictException("The original rollback region could not be restored exactly.");
        return Clone(result);

        PlanTask FindOriginal(string id) => originals.TryGetValue(id, out var original) ? original :
            retained.Tasks.TryGetValue(id, out var surviving) ? surviving.Task :
            throw new PlanningConflictException("The rollback is missing an original task.");
    }

    internal static void RecordRestoredBaseline(PlanningSession state, TaskPlan restored, IReadOnlyList<string> paths)
    {
        var construction = state.Construction!;
        var rollback = construction.Invalidations[^1];
        var checkpoint = new PlanningConstructionCheckpoint
        {
            Sequence = construction.Checkpoints.Count + 1, BaseHash = rollback.AfterHash, PlanHash = rollback.BeforeHash,
            TaskIds = rollback.Tasks.Select(task => task.Id).ToList(), ClosedRequirementIds = [],
            Fragment = new JsonObject { ["transition"] = "restore_for_scoped_revision", ["invalidation"] = rollback.Sequence, ["operatorRevision"] = state.Revision,
                ["editablePaths"] = new JsonArray(paths.Select(path => (JsonNode?)JsonValue.Create(path)).ToArray()) }
        };
        PlanningArtifactApproval.VerifyCheckpoints(new() { Checkpoints = [.. construction.Checkpoints, checkpoint],
            Invalidations = construction.Invalidations, FailedCandidates = construction.FailedCandidates });
        construction.Checkpoints.Add(checkpoint);
        var restoredIds = checkpoint.TaskIds.ToHashSet(StringComparer.Ordinal);
        construction.RebuildTasks.RemoveAll(task => restoredIds.Contains(task.Id));
        var remaining = construction.RebuildTasks.Select(task => task.Id).ToHashSet(StringComparer.Ordinal);
        construction.RebuildScopes.RemoveAll(s => !s.Tasks.Concat(s.Always).Any(remaining.Contains));
        state.Plan = restored;
    }

    // A scoped operator revision can address a task already restored within an unfinished rollback.
    // Replace only its authorized fields in the current rebuild contract. The invalidation keeps the historical task.
    internal static Dictionary<string, PlanTask>? RevisedRebuildFields(PlanningSession state, PlanningConstructionCandidate candidate)
    {
        if (state.Construction is not { RebuildTasks.Count: > 0, RevisionGuidance: not null, Compact.CurrentStep: { Kind: "revision" } step } construction ||
            candidate.AuthorizedPaths is not { Count: > 0 } paths || state.Plan is null ||
            step.Objective != construction.RevisionGuidance || step.BaseHash != candidate.BaseHash || candidate.BaseHash != Hash(state.Plan)) return null;
        var accepted = new TaskPlanSymbols(state.Plan);
        var revised = new TaskPlanSymbols(candidate.Plan);
        Dictionary<string, PlanTask>? changes = null;
        foreach (var original in construction.RebuildTasks)
        {
            var prefix = "/tasks/" + original.Id + "/";
            var fields = paths.Where(path => path.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            if (fields.Length == 0 || !accepted.Tasks.TryGetValue(original.Id, out var previous) || !revised.Tasks.TryGetValue(original.Id, out var updated)) continue;
            var expected = JsonSerializer.SerializeToNode(original, PlanningJsonContext.Default.PlanTask)!;
            var destinations = PlanningRepairPatch.Index(expected);
            var prior = PlanningRepairPatch.Index(JsonSerializer.SerializeToNode(previous.Task, PlanningJsonContext.Default.PlanTask)!);
            var sources = PlanningRepairPatch.Index(JsonSerializer.SerializeToNode(updated.Task, PlanningJsonContext.Default.PlanTask)!);
            var changed = false;
            foreach (var field in fields)
            {
                var relative = field[(prefix.Length - 1)..];
                var destination = PlanningRepairPatch.FindSite(destinations, relative);
                var source = PlanningRepairPatch.FindSite(sources, relative);
                if (destination is null || source is null || JsonNode.DeepEquals(source.Node, destination.Node) ||
                    JsonNode.DeepEquals(source.Node, PlanningRepairPatch.FindSite(prior, relative)?.Node)) continue;
                destination.Set(source.Node?.DeepClone());
                changed = true;
            }
            if (changed) (changes ??= new(StringComparer.Ordinal)).Add(original.Id, expected.Deserialize(PlanningJsonContext.Default.PlanTask)!);
        }
        return changes;
    }

    internal static void AcceptRevisedRebuildFields(PlanningSession state, PlanningConstructionCandidate candidate, PlanningConstructionCheckpoint checkpoint)
    {
        if (RevisedRebuildFields(state, candidate) is not { } revised) return;
        var retained = state.Construction!.RebuildTasks;
        for (var index = 0; index < retained.Count; index++)
            if (revised.TryGetValue(retained[index].Id, out var expected)) retained[index] = expected;
        checkpoint.Fragment["authorizedRebuildPaths"] = new JsonArray(candidate.AuthorizedPaths!.Where(path =>
            path.Split('/') is ["", "tasks", var id, ..] && revised.ContainsKey(id)).Select(path => (JsonNode?)JsonValue.Create(path)).ToArray());
    }

    internal static IEnumerable<PlanningDiagnostic> RebuildFindings(PlanningSession state, TaskPlan candidate, bool complete,
        IReadOnlyDictionary<string, PlanTask>? revisedFields = null)
    {
        var symbols = new TaskPlanSymbols(candidate);
        var tasks = symbols.Tasks.ToDictionary(t => t.Key, t => t.Value.Task, StringComparer.Ordinal);
        foreach (var retained in state.Construction!.RebuildTasks)
        {
            var original = revisedFields?.GetValueOrDefault(retained.Id) ?? retained;
            if (!tasks.TryGetValue(original.Id, out var restored))
            {
                if (complete) yield return new("CONSTRUCTION_REBUILD_REMAINING", "/tasks/" + original.Id, "Reconstruct this invalidated task before completing the workflow.");
                continue;
            }
            var preserved = restored.Objective == original.Objective && restored.Kind == original.Kind && restored.Operation == original.Operation &&
                restored.Mode == original.Mode && Equals(restored.Each, original.Each) && restored.Group == original.Group && restored.Parallel == original.Parallel &&
                restored.MaxItems == original.MaxItems && restored.MaxConcurrency == original.MaxConcurrency &&
                PreservesDependencies(original, restored) &&
                JsonNode.DeepEquals(Node(original.Items, PlanningJsonContext.Default.TaskValue), Node(restored.Items, PlanningJsonContext.Default.TaskValue)) &&
                JsonNode.DeepEquals(Node(original.Condition, PlanningJsonContext.Default.TaskValue), Node(restored.Condition, PlanningJsonContext.Default.TaskValue)) &&
                original.Inputs.Select(i => i.Name).SequenceEqual(restored.Inputs.Select(i => i.Name)) &&
                original.Inputs.Zip(restored.Inputs).All(pair => JsonNode.DeepEquals(Literals(pair.First.Value), Literals(pair.Second.Value))) &&
                original.Outputs.Select(i => i.Name).SequenceEqual(restored.Outputs.Select(i => i.Name)) &&
                original.Outputs.Zip(restored.Outputs).All(pair => JsonNode.DeepEquals(Literals(pair.First.Value), Literals(pair.Second.Value)));
            if (!preserved)
            {
                var changedInput = original.Inputs.FirstOrDefault(input =>
                    restored.Inputs.Find(argument => argument.Name == input.Name) is { } next &&
                    !JsonNode.DeepEquals(Literals(input.Value), Literals(next.Value)));
                var intervention = changedInput is null ? "" :
                    $" The retained literal at /tasks/{original.Id}/inputs/{changedInput.Name} differs. Restore it or request a scoped implementation revision of that argument before rebuilding.";
                yield return new("REVISION_SCOPE_CHANGED", "/tasks/" + original.Id,
                    "Rollback preserves original objectives, effects, literal arguments, ordered assertions, decisions and iteration limits. Their change requires an explicit implementation or intent revision." + intervention);
            }
            var required = Node(original.Requires, PlanningJsonContext.Default.TaskValue);
            if (!JsonNode.DeepEquals(required, Node(restored.Requires, PlanningJsonContext.Default.TaskValue)))
            {
                var expression = PlanningJsonTransport.TaskPlanPart(required)?.ToJsonString();
                var correction = expression switch
                {
                    null => "The original precondition was absent. Omit requires.",
                    { Length: <= 512 } => "Restore the original requires expression " + expression,
                    _ => "Restore requires from the original task evidence."
                };
                yield return new("REVISION_SCOPE_CHANGED", "/tasks/" + original.Id + "/requires", correction);
            }
            var placement = state.Construction.RebuildScopes.SingleOrDefault(s => s.Tasks.Contains(original.Id, StringComparer.Ordinal) || s.Always.Contains(original.Id, StringComparer.Ordinal));
            if (placement is null || symbols.Tasks[original.Id].Scope.Path != placement.Path ||
                symbols.Phase(original.Id) != (placement.Always.Contains(original.Id, StringComparer.Ordinal) ? "always" : "tasks"))
                yield return new("REVISION_SCOPE_CHANGED", "/tasks/" + original.Id, "Rebuilt work must retain its original lexical scope and normal versus cleanup phase.");
        }
        foreach (var original in state.Construction.RebuildScopes)
        {
            var scope = symbols.Scopes.SingleOrDefault(s => s.Path == original.Path);
            if (scope is null) continue;
            if (!PreservesOrder(original.Tasks, scope.Source.Tasks) || !PreservesOrder(original.Always, scope.Source.Always))
                yield return new("REVISION_SCOPE_CHANGED", original.Path, "Rebuilt work must retain its original order relative to independent work.");
            if ((complete || state.Construction.Candidate?.OpenScopes.Contains(original.Path, StringComparer.Ordinal) == false) &&
                !original.Outputs.Select(o => o.Name).SequenceEqual(scope.Source.Outputs.Take(original.Outputs.Count).Select(o => o.Name), StringComparer.Ordinal))
                yield return new("REVISION_SCOPE_CHANGED", original.Path + "/outputs", "Rebuilt scopes must retain their original exported interface names and order.");
        }

        // A rebuild can order an existing consumer after a new assertion on
        // its original inputs. Never replace an edge or import another effect.
        bool PreservesDependencies(PlanTask original, PlanTask restored)
        {
            if (original.DependsOn.SequenceEqual(restored.DependsOn, StringComparer.Ordinal)) return true;
            if (original.DependsOn.Count == 0 || !restored.DependsOn.Where(original.DependsOn.Contains).SequenceEqual(original.DependsOn) ||
                restored.DependsOn.Distinct(StringComparer.Ordinal).Count() != restored.DependsOn.Count ||
                symbols.Phase(restored.Id) != "tasks") return false;
            var scope = symbols.Tasks[restored.Id].Scope;
            var placement = state.Construction!.RebuildScopes.SingleOrDefault(item => item.Path == scope.Path);
            if (placement is null) return false;
            foreach (var id in restored.DependsOn.Except(original.DependsOn, StringComparer.Ordinal))
            {
                if (placement.Tasks.Contains(id) || placement.Always.Contains(id) || !symbols.Tasks.TryGetValue(id, out var check) ||
                    check.Scope.Path != scope.Path || symbols.Phase(id) != "tasks") return false;
                var region = TaskPlanRevisions.Tasks(new TaskScope { Tasks = [check.Task] }).ToList();
                if (region.Any(task => task.Kind is not ("value" or "sequence" or "foreach") ||
                        task.Operation is not null || task.Group is not null || task.Body?.Always.Count > 0) ||
                    !region.Any(PlanningRepairPatch.IsPredicateAssertion) ||
                    !region.SelectMany(TaskPlanCompiler.Values).Any(value => value.Kind is "output" or "present" &&
                        value.Source is { } source && original.DependsOn.Contains(source))) return false;
            }
            return true;
        }

        static bool PreservesOrder(List<string> order, List<PlanTask> tasks) => order.Where(id => tasks.Any(t => t.Id == id))
            .SequenceEqual(tasks.Where(t => order.Contains(t.Id, StringComparer.Ordinal)).Select(t => t.Id), StringComparer.Ordinal);

        static JsonNode? Literals(TaskValue value) => value.Kind switch
        {
            "null" or "string" or "boolean" or "number" => Node(value, PlanningJsonContext.Default.TaskValue),
            "object" => new JsonObject(value.Members.Select(m => new KeyValuePair<string, JsonNode?>(m.Name, Literals(m.Value)))),
            "array" => new JsonArray(value.Items.Select(Literals).ToArray()),
            _ => new JsonObject { ["reference"] = true }
        };
    }

    internal static void RestoreRebuildPositions(PlanningSession state, TaskPlan plan, IReadOnlySet<string> added)
    {
        var construction = state.Construction!;
        var symbols = new TaskPlanSymbols(plan);
        foreach (var id in construction.RebuildTasks.Select(t => t.Id).Where(added.Contains))
        {
            var placement = construction.RebuildScopes.SingleOrDefault(s => s.Tasks.Contains(id, StringComparer.Ordinal) || s.Always.Contains(id, StringComparer.Ordinal));
            if (placement is null || !symbols.Tasks.TryGetValue(id, out var site) || site.Scope.Path != placement.Path ||
                symbols.Phase(id) != (placement.Always.Contains(id, StringComparer.Ordinal) ? "always" : "tasks"))
                Fail("REVISION_SCOPE_CHANGED", "/tasks/" + id, "Rebuild this original task in its original scope and cleanup phase.");
        }
        foreach (var placement in construction.RebuildScopes)
        {
            var scope = symbols.Scopes.SingleOrDefault(s => s.Path == placement.Path)?.Source;
            if (scope is null) continue;
            Restore(scope.Tasks, placement.Tasks); Restore(scope.Always, placement.Always);
            // Rollback removes exports that consume invalidated producers. Once
            // those exact producers return, reuse their retained bindings rather
            // than asking an append-only fragment to insert them between survivors.
            scope.Outputs = RebuildScopeOutputs(scope.Outputs, placement, symbols);
        }
        void Restore(List<PlanTask> tasks, List<string> order)
        {
            // A fresh step prefix must not turn a retained operation into an
            // additional effect while leaving the original outstanding.
            foreach (var task in tasks.Where(item => item.Kind == "operation" && added.Contains(item.Id) && !order.Contains(item.Id)))
            {
                foreach (var original in construction.RebuildTasks.Where(item => item.Kind == "operation" &&
                    item.Operation == task.Operation && item.Objective == task.Objective &&
                    order.Contains(item.Id) && !symbols.Tasks.ContainsKey(item.Id)))
                {
                    var proposed = Node(task, PlanningJsonContext.Default.PlanTask)!;
                    var retained = Node(original, PlanningJsonContext.Default.PlanTask)!;
                    proposed["id"] = original.Id;
                    proposed["dependsOn"] = retained["dependsOn"]?.DeepClone();
                    if (JsonNode.DeepEquals(proposed, retained))
                        Fail("TASK_IDENTITY_INVALID", "/tasks/" + task.Id + "/id",
                            $"This repeats the outstanding original {original.Id}. Restore its exact ID and dependencies in this scope. Use reuseOriginal when offered. Add any distinct missing behavior separately.");
                }
            }
            foreach (var id in order.Where(added.Contains))
            {
                var task = tasks.SingleOrDefault(t => t.Id == id); if (task is null) continue;
                tasks.Remove(task); var position = order.IndexOf(id);
                var next = tasks.FindIndex(t => order.IndexOf(t.Id) > position);
                if (next >= 0) tasks.Insert(next, task);
                else
                {
                    var previous = tasks.FindLastIndex(t => order.IndexOf(t.Id) is var index && index >= 0 && index < position);
                    tasks.Insert(previous + 1, task);
                }
            }
        }
    }

    private static List<TaskOutput> RebuildScopeOutputs(List<TaskOutput> existing, PlanningConstructionRebuildScope placement, TaskPlanSymbols symbols)
    {
        var restored = new List<TaskOutput>();
        foreach (var original in placement.Outputs)
        {
            if (existing.SingleOrDefault(output => output.Name == original.Name) is { } accepted) restored.Add(accepted);
            else if (TaskPlanCompiler.Values(original.Value).Where(v => v.Kind is "output" or "present")
                .All(v => v.Source is not null && symbols.Tasks.ContainsKey(v.Source)))
                restored.Add(Clone(new TaskPlan { Root = new() { Outputs = [original] } }).Root.Outputs[0]);
        }
        restored.AddRange(existing.Where(output => placement.Outputs.All(original => original.Name != output.Name)));
        return restored;
    }

    internal static void Rollback(PlanningSession state, string taskId, string? reason)
    {
        var construction = state.Construction!;
        if (state.PendingCall is not null || construction.Candidate is not null || state.ApprovedHash is not null ||
            state.Plan is null || string.IsNullOrWhiteSpace(reason) || reason.Length > 2048)
            Fail("CONSTRUCTION_ROLLBACK_SCOPE", "/rollbackTask", "Rollback requires an unapproved accepted plan, a concrete reason and no pending candidate or model request.");
        var originalSnapshot = new TaskPlanSymbols(Clone(state.Plan!));
        var plan = Clone(state.Plan!); var symbols = new TaskPlanSymbols(plan);
        if (construction.RebuildTasks.Count != 0 && RebuildFindings(state, plan, complete: true).Any(finding => finding.Required))
            Fail("CONSTRUCTION_ROLLBACK_UNPROVEN", "/rollbackTask", "Complete the retained original rebuild obligations before requesting another rollback region.");
        if (!symbols.Tasks.ContainsKey(taskId)) Fail("CONSTRUCTION_ROLLBACK_SCOPE", "/rollbackTask", "Choose an existing accepted task identity.");
        var open = construction.OpenScopes.ToHashSet(StringComparer.Ordinal);
        var (invalid, unavailable) = DependentTaskRegion(plan, [taskId]);
        foreach (var id in invalid)
            for (var scope = symbols.Tasks[id].Scope; scope is not null; scope = scope.Parent) open.Add(scope.Path);
        var placements = symbols.Scopes.Where(s => s.Source.Tasks.Concat(s.Source.Always).Any(t => invalid.Contains(t.Id)))
            .Select(s => new PlanningConstructionRebuildScope { Path = s.Path, Tasks = s.Source.Tasks.Select(t => t.Id).ToList(), Always = s.Source.Always.Select(t => t.Id).ToList(), Outputs = s.Source.Outputs.ToList() }).ToArray();
        foreach (var scope in symbols.Scopes)
        {
            scope.Source.Tasks.RemoveAll(t => invalid.Contains(t.Id));
            scope.Source.Always.RemoveAll(t => invalid.Contains(t.Id));
            if (open.Contains(scope.Path)) scope.Source.Outputs.RemoveAll(o => TaskPlanCompiler.Values(o.Value)
                .Any(v => v.Kind is "output" or "present" && v.Source is not null && unavailable.Contains(v.Source)));
        }
        var after = new TaskPlanSymbols(plan);
        open.RemoveWhere(p => after.Scopes.All(s => s.Path != p));
        foreach (var (id, original) in symbols.Tasks.Where(p => !invalid.Contains(p.Key)))
            if (!after.Tasks.TryGetValue(id, out var retained) || retained.Scope.Path != original.Scope.Path ||
                !JsonNode.DeepEquals(TaskNode(original.Task), TaskNode(retained.Task)))
                Fail("CONSTRUCTION_ROLLBACK_UNPROVEN", "/tasks/" + id, "Preservation of an independent fragment could not be established.");
        // A removed producer may leave no future promise in concrete bindings.
        var probe = Clone(plan);
        foreach (var choice in probe.Choices.Where(c => c.Selected is null)) choice.Selected = choice.Recommended;
        var diagnostics = TaskPlanCompiler.ValidateConstruction(probe, state.Catalog!, state.Request, open).Diagnostics;
        // Choices whose sole use was invalidated remain accepted decisions and
        // cannot be silently deleted. Such rollback needs an explicit revision.
        if (diagnostics.Count > 0) Fail("CONSTRUCTION_ROLLBACK_UNPROVEN", "/rollbackTask", "The dependent region cannot be removed while preserving concrete contracts and accepted decisions.");
        var key = PlanningGraphCompiler.Fingerprint(Hash(state.Plan) + "\n" + string.Join('\n', invalid.Order(StringComparer.Ordinal)));
        if (construction.FailedCandidates.Contains(key, StringComparer.Ordinal)) Fail("REPLAN_NO_PROGRESS", "/rollbackTask", "This rollback region was already attempted without progress.");
        construction.FailedCandidates.Add(key);
        construction.Invalidations.Add(new()
        {
            Sequence = construction.Invalidations.Count + 1, BeforeHash = Hash(state.Plan), AfterHash = Hash(plan), Reason = reason!,
            Tasks = invalid.Order(StringComparer.Ordinal).Select(id => originalSnapshot.Tasks[id].Task).ToList(), Scopes = placements.ToList()
        });
        foreach (var placement in placements)
        {
            construction.RebuildScopes.RemoveAll(s => s.Path == placement.Path);
            construction.RebuildScopes.Add(placement);
        }
        foreach (var checkpoint in construction.Checkpoints)
        {
            var removed = (checkpoint.TaskIds.Concat(checkpoint.ImportedTaskIds)).Where(invalid.Contains).ToArray();
            if (removed.Length == 0) continue;
            checkpoint.InvalidatedTaskIds = checkpoint.InvalidatedTaskIds.Concat(removed).Distinct(StringComparer.Ordinal).ToList();
            foreach (var requirement in construction.Requirements.Where(r => checkpoint.RequirementIds.Contains(r.Id, StringComparer.Ordinal))) requirement.Status = "remaining";
        }
        {
            var reopened = construction.Requirements.Where(r => r.Status == "remaining").Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var checkpoint in construction.Checkpoints.Where(c => c.ClosedRequirementIds?.Any(reopened.Contains) == true))
                checkpoint.InvalidatedTaskIds = checkpoint.InvalidatedTaskIds.Concat(invalid).Distinct(StringComparer.Ordinal).ToList();
        }
        // The current accepted version may include a new validated prerequisite.
        // Retaining the older declaration would hide exact reuse and allow that
        // prerequisite to disappear on a second rollback. Keep both histories.
        construction.RebuildTasks.RemoveAll(task => invalid.Contains(task.Id));
        construction.RebuildTasks.AddRange(invalid.Select(id => originalSnapshot.Tasks[id].Task));
        state.Plan = plan; construction.OpenScopes = OrderOpenScopes(after, open);
        construction.Complete = false;
        construction.Evidence = null; construction.EvidenceRequests.Clear();
        construction.PendingReviewContext = null; construction.PendingReviewHash = null;
        if (construction.Compact is { } compact)
        { compact.CurrentStep = null; compact.PendingCommitments.Clear(); compact.ReplacementScope = null; compact.ReplacementRequirements = null; }
        PlanningCompactConstruction.ReconcileContinuations(state);
        state.Graph = null; state.Yaml = null; state.ApprovedHash = null; state.ApprovalReview = null; state.ValidationResults.Clear(); state.Diagnostics.Clear();
    }
    // Use the very same dependency traversal as rollback. An affected consumer
    // needs rebuilding but does not thereby become an authorized repair target.
    internal static string[] RollbackImpact(TaskPlan plan, string taskId) =>
        DependentTaskRegion(plan, [taskId]).Affected.Order(StringComparer.Ordinal).ToArray();

    internal static (HashSet<string> Affected, HashSet<string> Unavailable) DependentTaskRegion(TaskPlan plan, IEnumerable<string> seeds)
    {
        var symbols = new TaskPlanSymbols(plan);
        var affected = new HashSet<string>(StringComparer.Ordinal); var unavailable = new HashSet<string>(StringComparer.Ordinal);
        void Include(string id)
        {
            foreach (var nested in TaskPlanRevisions.Tasks(new TaskScope { Tasks = [symbols.Tasks[id].Task] }))
            { affected.Add(nested.Id); unavailable.Add(nested.Id); }
            for (var scope = symbols.Tasks[id].Scope; scope is not null; scope = scope.Parent)
                if (scope.Owner is not null) unavailable.Add(scope.Owner.Id);
        }
        foreach (var id in seeds) Include(id);
        bool changed;
        do
        {
            var count = affected.Count + unavailable.Count;
            foreach (var scope in symbols.Scopes)
                if (scope.Owner is not null && scope.Source.Outputs.SelectMany(output => TaskPlanCompiler.Values(output.Value))
                    .Any(value => value.Kind is "output" or "present" && value.Source is not null && unavailable.Contains(value.Source)))
                    unavailable.Add(scope.Owner.Id);
            foreach (var (task, _) in symbols.Tasks.Values.Where(site => !affected.Contains(site.Task.Id)))
            {
                var group = task.Kind == "call" ? plan.Groups.SingleOrDefault(group => group.Id == task.Group) : null;
                if (References(task).Any(unavailable.Contains) || group is not null && TaskPlanRevisions.Tasks(group.Body).Any(child => affected.Contains(child.Id)))
                    Include(task.Id);
            }
            changed = count != affected.Count + unavailable.Count;
        } while (changed);
        return (affected, unavailable);
    }

    internal static void DiscardCandidateInvalidations(PlanningSession state)
    {
        var construction = state.Construction!;
        if (construction.Candidate is not { BeforeInvalidation: { } before } candidate ||
            candidate.BaseHash != Hash(state.Plan)) return;
        foreach (var checkpoint in construction.Checkpoints)
        {
            if (!before.Checkpoints.TryGetValue(checkpoint.Sequence, out var saved)) continue;
            checkpoint.InvalidatedTaskIds = saved.InvalidatedTaskIds;
            if (saved.BusinessReviewPending is { } pending) checkpoint.Fragment["businessReviewPending"] = pending;
            else checkpoint.Fragment.Remove("businessReviewPending");
        }
        foreach (var requirement in construction.Requirements)
            if (before.RequirementStatuses.TryGetValue(requirement.Id, out var status)) requirement.Status = status;
        candidate.BeforeInvalidation = null;
    }

    internal static void InvalidateRevisedCheckpoints(PlanningSession state)
    {
        var candidate = state.Construction!.Candidate!;
        if (candidate.AuthorizedPaths is null || state.Plan is null) return;
        DiscardCandidateInvalidations(state);
        var previous = new TaskPlanSymbols(state.Plan); var revised = new TaskPlanSymbols(candidate.Plan);
        var reconstruction = candidate.AuthorizedPaths.Where(TaskPlanRevisions.IsReconstructedTask)
            .Select(path => path["/tasks/".Length..]).ToHashSet(StringComparer.Ordinal);
        var changed = previous.Tasks.Where(pair => (reconstruction.Count == 0 || reconstruction.Contains(pair.Key)) &&
            revised.Tasks.TryGetValue(pair.Key, out var next) &&
            !JsonNode.DeepEquals(TaskNode(pair.Value.Task), TaskNode(next.Task))).Select(pair => pair.Key).ToArray();
        if (changed.Length == 0) return;
        var (affected, _) = DependentTaskRegion(state.Plan, changed);
        foreach (var checkpoint in state.Construction.Checkpoints)
        {
            var dependent = checkpoint.TaskIds.Concat(checkpoint.ImportedTaskIds).Where(affected.Contains).ToArray();
            if (dependent.Length == 0) continue;
            var before = candidate.BeforeInvalidation ??= new();
            before.Checkpoints.TryAdd(checkpoint.Sequence, new(checkpoint.InvalidatedTaskIds, checkpoint.Fragment["businessReviewPending"]?.GetValue<bool>()));
            checkpoint.InvalidatedTaskIds = checkpoint.InvalidatedTaskIds.Concat(dependent).Distinct(StringComparer.Ordinal).ToList();
            checkpoint.Fragment["businessReviewPending"] = true;
            foreach (var requirement in state.Construction.Requirements.Where(requirement => checkpoint.RequirementIds.Contains(requirement.Id)))
            {
                before.RequirementStatuses.TryAdd(requirement.Id, requirement.Status);
                requirement.Status = "in_progress";
            }
        }
        candidate.TaskIds = candidate.TaskIds.Concat(affected.Where(revised.Tasks.ContainsKey)).Distinct(StringComparer.Ordinal).ToList();
        candidate.Extension.ContinuationBinding = null; candidate.Extension.BoundaryTransitions = null;
        state.ApprovedHash = null; state.ApprovalReview = null;
    }
}
