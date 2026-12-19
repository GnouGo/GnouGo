using System.Text;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    private static string? CheckpointBlock(PlanningSession state, int index)
    {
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
        return block;
    }

    private static string? SelectedCheckpointResult(PlanningSession state, int index) =>
        state.Plan is not null && CheckpointBlock(state, index) is { } block && CurrentBlock(state)?.Dependencies.Any(dependency =>
            dependency.ResultId == "result:" + block) == true ? "result:" + block : null;

    private static bool IsCurrentBlockCheckpoint(PlanningSession state, int index) =>
        CurrentBlock(state) is { } current && current.Id == CheckpointBlock(state, index);

    private const int CheckpointDirectoryPageSize = 4;
    private const int CheckpointFragmentPageCharacters = 2048;

    // Historical reconstruction commands and proofs can dwarf the current accepted
    // plan. Keep the original in the journal and offer its exact, bounded pages.
    private static JsonObject PageCheckpointHistory(PlanningSession state, JsonObject context)
    {
        var checkpoints = state.Construction!.Checkpoints;
        if (checkpoints.Count == 0) return context;
        // Only displayed checkpoint addresses need the size of their original fragment.
        var sizes = new Dictionary<int, bool>();
        bool Large(int index)
        {
            if (index < 0 || index >= checkpoints.Count) return false;
            if (!sizes.TryGetValue(index, out var large))
                sizes[index] = large = Encoding.UTF8.GetByteCount(PlanningJsonTransport.Prompt(checkpoints[index].Fragment)) > CheckpointFragmentPageCharacters * 2;
            return large;
        }
        var page = context.DeepClone().AsObject();
        if (page["evidence"] is JsonObject evidence)
        {
            foreach (var (address, value) in evidence.ToArray())
            {
                if (address.Split(':') is ["page", "checkpoint" or "checkpoints", var start] &&
                    int.TryParse(start, out var index) && index >= 0 &&
                    value?["items"] is JsonArray items && items.Count <= state.Construction.Checkpoints.Count - index)
                    for (var item = 0; item < items.Count; item++)
                    {
                        if (!Large(index + item)) continue;
                        var checkpoint = state.Construction.Checkpoints[index + item];
                        items[item] = new JsonObject
                        {
                            ["sequence"] = checkpoint.Sequence, ["hash"] = checkpoint.PlanHash,
                            ["taskCount"] = checkpoint.TaskIds.Count,
                            ["evidence"] = $"page:checkpoint-fragment:{index + item}:0",
                            ["address"] = AcceptedCheckpointPageAvailable(state, index + item)
                                ? $"page:checkpoint-contribution:{index + item}:0" : null
                        };
                    }
                else if (address.StartsWith("page:checkpoint-directory:", StringComparison.Ordinal) ||
                    address.StartsWith("page:checkpoint-contribution:", StringComparison.Ordinal))
                    ReplaceLinks(value);
            }
        }
        ReplaceLinks(page);
        return page;

        void ReplaceLinks(JsonNode? node)
        {
            if (node is JsonArray rows)
                foreach (var row in rows) ReplaceLinks(row);
            if (node is not JsonObject fields) return;
            // These are host-produced navigation shapes. Do not rewrite evidence
            // data, task arguments, contracts, ordinary strings or requirement text.
            foreach (var (key, value) in fields.ToArray())
                if (key == "evidence" && value is JsonValue scalar && scalar.TryGetValue<string>(out var address) &&
                    address.Split(':') is ["page", "checkpoint", var index] && int.TryParse(index, out var offset) && Large(offset))
                    fields[key] = $"page:checkpoint-fragment:{index}:0";
                else if (key is "requirements" or "acceptedProgress" or "items" or "acceptedCheckpoints" or
                    "continuation" or "dependencyCheckpoints")
                    ReplaceLinks(value);
        }
    }

    internal static bool RequestedCheckpointChain(PlanningSession state, string address) =>
        address.StartsWith("page:checkpoint-fragment:", StringComparison.Ordinal) &&
        (CurrentPrerequisiteAddresses(state).Contains(address) ||
         (state.Construction!.Evidence ?? []).Any(pair => pair.Value is JsonObject page && page["next"]?.ToString() == address &&
            pair.Key.StartsWith("page:checkpoint-fragment:", StringComparison.Ordinal) && OriginalPageContinuation(state, pair.Key) == address));

    internal static bool IsContractDirectory(string address) =>
        address.StartsWith("port-page:", StringComparison.Ordinal) || address.StartsWith("schema-page:", StringComparison.Ordinal);

    internal static string? OriginalPageContinuation(PlanningSession state, string address)
    {
        if (address.StartsWith("page:operations:", StringComparison.Ordinal) && State(state).CurrentStep is null)
        {
            var page = LoadKnownOperationPage(state, address);
            return page is not null && JsonNode.DeepEquals(page, state.Construction!.Evidence?[address])
                ? page["next"]?.ToString() : null;
        }
        if (IsOriginalDescriptionAddress(address)) return OriginalDescriptionContinuation(state, address);
        if (IsContractDirectory(address))
        {
            // Only page the requested directory. A child schema, port or
            // operation still requires its own selection and authority.
            var page = state.Construction!.Evidence?[address];
            return page is JsonObject && JsonNode.DeepEquals(page, LoadContractEvidence(state, address, recordSchemaSelection: false))
                ? page["next"]?.ToString() : null;
        }
        if (address.Split(':') is not ["page", "checkpoint-fragment", var index, var offset] ||
            !int.TryParse(index, out var i) || !int.TryParse(offset, out var start) ||
            state.Construction!.Evidence?[address] is not JsonObject retained ||
            !JsonNode.DeepEquals(retained, CheckpointFragmentPage(state, i, start))) return null;
        return retained["next"]?.ToString();
    }

    private static JsonObject? CheckpointFragmentPage(PlanningSession state, int index, int offset)
    {
        var checkpoints = state.Construction!.Checkpoints;
        if (index < 0 || index >= checkpoints.Count || offset < 0) return null;
        var checkpoint = checkpoints[index];
        var original = PlanningJsonTransport.Prompt(new JsonObject
        {
            ["sequence"] = checkpoint.Sequence, ["hash"] = checkpoint.PlanHash,
            ["fragment"] = checkpoint.Fragment.DeepClone(),
            ["step"] = PlanningConstruction.Node(checkpoint.Step, PlanningJsonContext.Default.PlanningConstructionStep)
        });
        if (offset >= original.Length || char.IsLowSurrogate(original[offset])) return null;
        var end = Math.Min(offset + CheckpointFragmentPageCharacters, original.Length);
        if (end < original.Length && char.IsLowSurrogate(original[end])) end--;
        return new JsonObject
        {
            ["sequence"] = checkpoint.Sequence, ["offset"] = offset, ["totalCharacters"] = original.Length,
            ["jsonText"] = original[offset..end],
            ["next"] = end < original.Length ? $"page:checkpoint-fragment:{index}:{end}" : null
        };
    }

    // A selected implementation can enter discovery with an already offered
    // checkpoint link. Resolve it against the same current plan in either phase.
    private static bool CanInspectCheckpoints(PlanningSession state) =>
        state.Phase is ImplementationPurpose or DiscoveryPurpose && state.Plan is not null && state.Construction!.Candidate is null;

    private static bool AcceptedCheckpointPageAvailable(PlanningSession state, int index) =>
        CanInspectCheckpoints(state) &&
        (IsCurrentBlockCheckpoint(state, index) || SelectedCheckpointResult(state, index) is not null || IsLatestReviewedReconstruction(state, index));

    private static bool IsLatestReviewedReconstruction(PlanningSession state, int index)
    {
        var checkpoints = state.Construction!.Checkpoints;
        if (index != checkpoints.Count - 1 || index < 0 || state.Plan is null) return false;
        var checkpoint = checkpoints[index];
        return checkpoint.Step?.Kind == "revision" &&
            checkpoint.Fragment["reconstructedTasks"] is JsonArray { Count: > 0 } &&
            checkpoint.PlanHash == PlanningConstruction.Hash(state.Plan) &&
            HybridWorkflowPlanner.ReviewedCheckpoint(state, checkpoint) is not null;
    }

    private static PlanningConstructionCheckpoint? ReviewedCurrentBlockReconstruction(PlanningSession state)
    {
        var history = state.Construction!.Checkpoints;
        var index = history.Count - 1;
        if (CurrentBlock(state) is not { CompletionCheckpoint: null } block || index < 1 ||
            !IsLatestReviewedReconstruction(state, index)) return null;
        var repair = history[index];
        if (repair.Step is not { BlockId: null } step || step.BaseHash != repair.BaseHash ||
            !repair.RequirementIds.All(block.RequirementIds.Contains)) return null;

        var symbols = new TaskPlanSymbols(state.Plan!);
        var rebuilt = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in repair.Fragment["reconstructedTasks"]!.AsArray())
        {
            var address = path?.ToString() ?? "";
            if (!TaskPlanRevisions.IsReconstructedTask(address)) return null;
            var id = address["/tasks/".Length..];
            if (!repair.TaskIds.Contains(id, StringComparer.Ordinal) || !symbols.Tasks.TryGetValue(id, out var site)) return null;

            // Follow the unchanged hash chain back to the original block's
            // declaration. A later owner or a break in history ends that proof.
            var owner = index - 1;
            while (owner >= 0 && history[owner + 1].BaseHash == history[owner].PlanHash &&
                (history[owner].Step?.BlockId is null || !history[owner].TaskIds.Contains(id, StringComparer.Ordinal))) owner--;
            if (owner < 0 || history[owner + 1].BaseHash != history[owner].PlanHash ||
                history[owner].Step?.BlockId != block.Id || !history[owner].InvalidatedTaskIds.Contains(id, StringComparer.Ordinal)) return null;
            rebuilt.UnionWith(TaskPlanRevisions.Tasks(new TaskScope { Tasks = [site.Task] }).Select(task => task.Id));
        }
        // A repair crossing block boundaries stays available as evidence. Only
        // directly owned, reviewed declarations can support this completion claim.
        return repair.TaskIds.All(rebuilt.Contains) ? repair : null;
    }

    private static JsonObject? LatestReviewedRevision(PlanningSession state)
    {
        var construction = state.Construction!;
        var index = construction.Checkpoints.Count - 1;
        if (!IsLatestReviewedReconstruction(state, index))
        {
            // A reviewed field patch has no reconstructed-task marker. Report its
            // accepted declarations without conferring block-completion authority.
            return state.Phase == ImplementationPurpose ? ReviewedFieldChange(state) : null;
        }
        var page = AcceptedCheckpointPage(state, index, 0);
        // The exact history is available from the checkpoint directory. Start
        // the next decision with the declarations that now execute.
        page?.Remove("evidence");
        if (page is not null && ReviewedCurrentBlockReconstruction(state) is not null)
            page["currentBlockId"] = CurrentBlock(state)!.Id;
        return page;
    }

    private static JsonObject? ReviewedFieldChange(PlanningSession state)
    {
        var construction = state.Construction!;
        if (state.Plan is null || construction.Candidate is not null || construction.RevisionGuidance is null ||
            construction.Checkpoints.LastOrDefault(item => item.Step?.Kind == "revision") is not { Step: { } step, TaskIds.Count: > 0 } patch ||
            step.Objective != construction.RevisionGuidance || HybridWorkflowPlanner.ReviewedCheckpoint(state, patch) is null) return null;
        var planHash = PlanningConstruction.Hash(state.Plan);
        if (patch.PlanHash != planHash)
        {
            if (construction.Checkpoints[^1].PlanHash != planHash) return null;
            var accepted = new TaskPlanSymbols(state.Plan);
            var snapshots = patch.Fragment["tasks"] as JsonArray;
            if (snapshots is null || !patch.TaskIds.All(id => accepted.Tasks.TryGetValue(id, out var current) &&
                current.Scope.Path == step.Scope &&
                snapshots.Any(task => task?["id"]?.ToString() == id && JsonNode.DeepEquals(task,
                    PlanningConstruction.Node(current.Task, PlanningJsonContext.Default.PlanTask))))) return null;
        }
        return new JsonObject { ["sequence"] = patch.Sequence, ["checkpointHash"] = patch.PlanHash, ["requestedChange"] = step.Objective,
            ["taskIds"] = List(patch.TaskIds.Take(8)), ["taskCount"] = patch.TaskIds.Count };
    }

    private static string CheckpointEvidenceAddress(PlanningSession state, int index, bool fromRequirementProgress = false)
    {
        if (CanInspectCheckpoints(state) && CurrentBlock(state) is not null)
        {
            if (AcceptedCheckpointPageAvailable(state, index))
                return $"page:checkpoint-contribution:{index}:0";
            // Requirement progress spans business blocks and superseded revisions.
            // Identify historical entries before selecting their complete fragments.
            if (fromRequirementProgress) return $"page:checkpoint-directory:{index - index % CheckpointDirectoryPageSize}";
        }
        return $"page:checkpoint:{index}";
    }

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

    // Show the accepted declarations and branch exports of the active block
    // or its selected dependency. Only the latter is an earlier business result.
    // Historical fragments, including superseded declarations, stay available
    // through their original address. Neither view grants completion authority.
    private static JsonObject? AcceptedCheckpointPage(PlanningSession state, int index, int offset)
    {
        if (!CanInspectCheckpoints(state) || index < 0 || index >= state.Construction!.Checkpoints.Count || offset < 0) return null;
        var checkpoint = state.Construction.Checkpoints[index];
        var current = IsCurrentBlockCheckpoint(state, index);
        var result = SelectedCheckpointResult(state, index);
        var reconstruction = IsLatestReviewedReconstruction(state, index);
        if (!current && result is null && !reconstruction) return null;
        var symbols = new TaskPlanSymbols(state.Plan!);
        var roots = reconstruction ? checkpoint.Fragment["reconstructedTasks"]!.AsArray()
            .Select(path => path!.ToString()).Where(path => path.StartsWith("/tasks/", StringComparison.Ordinal))
            .Select(path => path["/tasks/".Length..]) : [];
        var tasks = roots.Concat(checkpoint.TaskIds).Distinct(StringComparer.Ordinal).Where(symbols.Tasks.ContainsKey).ToArray();
        var scopes = checkpoint.ClosedScopes.Concat(symbols.Scopes.Where(scope => scope.Owner is { } owner &&
                tasks.Contains(owner.Id, StringComparer.Ordinal)).Select(scope => scope.Path)).Distinct(StringComparer.Ordinal)
            .Where(path => !state.Construction.OpenScopes.Contains(path, StringComparer.Ordinal))
            .Select(path => symbols.Scopes.SingleOrDefault(scope => scope.Path == path)).OfType<TaskPlanSymbols.Scope>().ToArray();
        var total = tasks.Length + scopes.Length;
        if (offset > 0 && offset >= total) return null;
        var items = new JsonArray();
        // Selection can traverse many checkpoints of the same responsibility.
        // Keep a short preview per page; every exact declaration is addressable.
        var remainingBytes = current || reconstruction ? 1024 : ContinuedScopePreviewBytes;
        for (var i = offset; i < total && items.Count < 8; i++)
        {
            JsonObject row;
            JsonNode declaration;
            string field;
            if (i < tasks.Length)
            {
                var id = tasks[i];
                row = new() { ["task"] = id, ["scope"] = symbols.Tasks[id].Scope.Path, ["evidence"] = "task:" + id };
                if (current || reconstruction) row["kind"] = symbols.Tasks[id].Task.Kind;
                if (!symbols.Scopes.Any(scope => scope.Owner?.Id == id && state.Construction.OpenScopes.Contains(scope.Path)))
                    AddResultNavigation(state, row, symbols.Tasks[id].Task, acceptedOnly: true);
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
        var page = new JsonObject
        {
            ["basis"] = "current_accepted_plan", ["baseHash"] = PlanningConstruction.Hash(state.Plan),
            ["sequence"] = checkpoint.Sequence, ["checkpointHash"] = checkpoint.PlanHash,
            ["requirementIds"] = List(checkpoint.RequirementIds), ["resultId"] = result,
            ["evidence"] = $"page:checkpoint:{index}", ["items"] = items, ["offset"] = offset, ["total"] = total,
            ["next"] = offset + items.Count < total ? $"page:checkpoint-contribution:{index}:{offset + items.Count}" : null
        };
        if (current) page["currentBlockId"] = CurrentBlock(state)!.Id;
        if (reconstruction) page["reviewedReconstruction"] = true;
        return page;
    }

    internal static PlanningConstructionCheckpoint[] DependencyCompletionBasis(PlanningSession state)
    {
        var construction = state.Construction!;
        var compact = State(state);
        if (state.Plan is not { } plan || CurrentBlock(state) is not { CompletionCheckpoint: null } block ||
            compact.CurrentStep is not { Kind: "close", DiscoveryComplete: true, CloseScopes.Count: 0, CloseRequirementIds.Count: 0,
                Inputs.Count: > 0, OperationIds.Count: 0, GroupId: null, ReuseScopeOutputs: false, ContinuationBinding: null } step ||
            step.BlockId != block.Id || step.BaseHash != PlanningConstruction.Hash(plan) ||
            state.EditablePaths is not null || compact.ReplacementScope is not null || compact.ResumingStepId is not null ||
            compact.SuspendedSteps?.Any(Active) == true || HasUnfinishedRebuild(state) ||
            compact.PendingCommitments.Any(item => item.Value.Count > 0) ||
            !step.RequirementIds.ToHashSet(StringComparer.Ordinal).SetEquals(block.RequirementIds) ||
            BusinessBlockCheckpoints(state).Any(checkpoint => checkpoint.TaskIds.Count > 0)) return [];

        var sources = step.Inputs.Select(input => input.Source).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var cited = step.DependencyTaskIds.ToHashSet(StringComparer.Ordinal);
        if (!cited.SetEquals(step.InputTaskIds)) return [];
        var symbols = new TaskPlanSymbols(plan);
        var imported = block.Dependencies.Count == 0 ? ImportedBaseline(state) : null;
        if (step.Scope != "/root" || !construction.OpenScopes.SequenceEqual(["/root"]))
        {
            if (imported is null || step.OutputNames.Count != 0 ||
                ImportedSequenceFrontier(state, symbols, imported) != step.Scope ||
                cited.Any(id => !symbols.Tasks.TryGetValue(id, out var site) || !site.Scope.Source.Tasks.Contains(site.Task))) return [];
        }
        if (block.Dependencies.Count == 0)
        {
            // A successor's initial checkpoint has no predecessor business result. The judge
            // can still inspect the exact imported actions that the current block selected.
            if (imported is null || cited.Count == 0 || !sources.IsSubsetOf(cited) ||
                cited.Any(id => !symbols.Tasks.TryGetValue(id, out var site) || site.Scope.Path != step.Scope)) return [];
            if (step.Prerequisites?.Any(note => note.EvidenceAddresses.Count == 0 || note.EvidenceAddresses.Any(address =>
                    !compact.Sources.Any(source => source.Indexed && source.Kind is "requirement" or "global" &&
                        address == "source:" + source.Id && source.Version == PlanningGraphCompiler.Fingerprint(source.Text)))) == true) return [];
        }
        else if (!sources.SetEquals(cited) || step.Prerequisites?.Count > 0) return [];
        foreach (var input in step.Inputs)
        {
            if (input is not { Source: { } id, SelectedFields: null } || !symbols.Tasks.TryGetValue(id, out var site) ||
                site.Scope.Path != step.Scope || input is not ({ Kind: "present", Port: null } or { Kind: "output" }))
                return [];
        }
        if (!ClaimInputsResolve(state, step)) return [];
        foreach (var name in step.OutputNames)
        {
            var bindings = plan.Root.Outputs.Where(output => output.Name == name).ToArray();
            if (bindings is not [{ Value: { Kind: "output", Source: not null, SelectedFields: null } bound }] ||
                !step.Inputs.Any(input => TaskPlanRevisions.Same(bound, input))) return [];
        }
        if (imported is not null)
        {
            return ImportedClaimOwners(state, imported, cited);
        }
        var contributions = construction.Checkpoints.Where((checkpoint, index) => SelectedCheckpointResult(state, index) is not null &&
            checkpoint.TaskIds.Any(sources.Contains)).ToArray();
        return CoversDependencyInputs(state, sources, contributions) ? contributions : [];
    }

    internal static PlanningConstructionCheckpoint? CurrentProducerOwner(IEnumerable<PlanningConstructionCheckpoint> history, string id)
    {
        var owner = history.LastOrDefault(checkpoint => checkpoint.TaskIds.Contains(id));
        return owner is null || owner.InvalidatedTaskIds.Contains(id) ? null : owner;
    }

    private static PlanningConstructionCheckpoint[] ImportedClaimOwners(PlanningSession state, PlanningConstructionCheckpoint imported,
        IEnumerable<string> cited)
    {
        var history = state.Construction!.Checkpoints;
        var owners = new HashSet<PlanningConstructionCheckpoint>();
        foreach (var id in cited)
        {
            if (CurrentProducerOwner(history, id) is not { } owner) return [];
            owners.Add(owner);
        }
        if (owners.Any(owner => owner != imported) && ReviewedReconstructionBaseline(state) != imported)
            return [];
        return history.Where(owners.Contains).ToArray();
    }

    private static string? ImportedSequenceFrontier(PlanningSession state, TaskPlanSymbols symbols, PlanningConstructionCheckpoint imported)
    {
        // A claim in an open, unconditional sequence describes its own actions.
        // Groups, branches, loop items and cleanup have different execution conditions.
        var open = state.Construction!.OpenScopes;
        if (open.Count < 2) return null;
        var leaf = open.Select(symbols.FindScope).OfType<TaskPlanSymbols.Scope>().MaxBy(scope => scope.Depth);
        var path = new HashSet<string>(StringComparer.Ordinal);
        for (var scope = leaf; scope is not null; scope = scope.Parent)
        {
            path.Add(scope.Path);
            if (scope.Path == "/root") return path.SetEquals(open) ? leaf!.Path : null;
            if (scope.Owner is not { Kind: "sequence", Requires: null, Condition: null } owner ||
                scope.Source != owner.Body || scope.Parent?.Source.Tasks.Contains(owner) != true ||
                !imported.TaskIds.Contains(owner.Id) || imported.InvalidatedTaskIds.Contains(owner.Id)) return null;
        }
        return null;
    }

    private static bool CoversDependencyInputs(PlanningSession state, HashSet<string> inputs, PlanningConstructionCheckpoint[] contributions)
    {
        // A reconnected revision can be inspected before review. Only a current,
        // reviewed replacement can supply evidence on behalf of another block.
        foreach (var checkpoint in contributions)
            if (checkpoint.Step is { Kind: "revision", BlockId: null } && HybridWorkflowPlanner.ReviewedCheckpoint(state, checkpoint) is null ||
                checkpoint.TaskIds.Any(id => inputs.Contains(id) && CurrentProducerOwner(state.Construction!.Checkpoints, id) != checkpoint))
                return false;
        var additional = inputs.Except(contributions.SelectMany(checkpoint => checkpoint.TaskIds), StringComparer.Ordinal).ToArray();
        if (additional.Length == 0) return true;
        if (contributions.Length == 0 || state.Plan is null || state.Request.Baseline is not { } baseline || ImportedBaseline(state) is not { } import)
            return false;
        // A selected result can consume an unchanged baseline producer alongside
        // its own work. Require the recorded import and a current reference from
        // a cited contributor in that same checkpoint.
        var original = new TaskPlanSymbols(baseline);
        var current = new TaskPlanSymbols(state.Plan);
        return additional.All(id => import.TaskIds.Contains(id) && !import.InvalidatedTaskIds.Contains(id) &&
            original.Tasks.TryGetValue(id, out var from) && from.Scope.Path == "/root" &&
            current.Tasks.TryGetValue(id, out var to) && to.Scope.Path == from.Scope.Path && TaskHash(from.Task) == TaskHash(to.Task) &&
            contributions.Any(checkpoint => checkpoint.ImportedTaskIds.Contains(id) && checkpoint.TaskIds.Any(task =>
                inputs.Contains(task) && current.Tasks.TryGetValue(task, out var producer) && PlanningConstruction.References(producer.Task).Contains(id))));
    }

    internal static bool ReviewsDependencyCompletion(PlanningSession state, PlanningConstructionCandidate candidate) =>
        candidate.Extension is { CompleteBlock: true, Complete: false } && candidate.TaskIds.Count == 0 &&
        candidate.BaseHash == candidate.Hash && DependencyCompletionBasis(state).Length > 0;

    private static JsonArray ReviewedDependencyClaims(PlanningSession state, SelectionFacts facts)
    {
        var claims = new JsonArray();
        var checkpoints = state.Construction!.Checkpoints;
        foreach (var completion in checkpoints)
        {
            if (completion is not { TaskIds.Count: 0, Step: { } step } ||
                completion.Reviews.FirstOrDefault(row => row["purpose"]?.ToString() == "construction_transition")?["dependencyCheckpoints"]
                    is not JsonArray { Count: > 0 } sources) continue;
            var block = State(state).Blocks?.SingleOrDefault(item => item.Id == step.BlockId && item.CompletionCheckpoint == completion.Sequence);
            if (block is not { Dependencies.Count: > 0 } || !facts.Relevant(block) || BusinessBlockReview(state, block) is null) continue;
            var contributions = sources.Select(item => checkpoints.SingleOrDefault(checkpoint =>
                checkpoint.Sequence == item!.GetValue<int>() && checkpoint.Sequence < completion.Sequence && checkpoint.InvalidatedTaskIds.Count == 0))
                .OfType<PlanningConstructionCheckpoint>().ToArray();
            if (contributions.Length != sources.Count || !CoversDependencyInputs(state, step.DependencyTaskIds.ToHashSet(StringComparer.Ordinal), contributions)) continue;
            claims.Add((JsonNode)new JsonObject { ["block"] = block.Id, ["objective"] = block.Objective,
                ["requirementIds"] = List(block.RequirementIds), ["dependencies"] = List(block.Dependencies.Select(item => item.ResultId)),
                ["executionObserved"] = false });
        }
        return claims;
    }
}
