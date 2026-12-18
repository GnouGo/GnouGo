using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    private static JsonObject RejectedStepEvidence(PlanningCompactConstructionState compact, int index)
    {
        var row = compact.RejectedSteps[index].DeepClone().AsObject();
        if (row["evidence"] is not JsonObject snapshots || row.ContainsKey("directoryPages")) return row;
        var pages = new JsonArray();
        foreach (var (address, snapshot) in snapshots.ToArray())
        {
            if (!address.StartsWith("rejected:", StringComparison.Ordinal) ||
                !int.TryParse(address.AsSpan("rejected:".Length), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var prior) || prior >= index ||
                !JsonNode.DeepEquals(snapshot, compact.RejectedSteps[prior])) continue;
            snapshots.Remove(address);
            pages.Add((JsonNode)new JsonObject { ["address"] = address, ["content"] = "Earlier rejected step with its original evidence." });
        }
        if (pages.Count > 0) row["directoryPages"] = pages;
        return row;
    }

    private static JsonObject? MatchingRejectedStep(PlanningSession state)
    {
        var compact = State(state);
        if (compact.ReplacementScope is null || compact.ReplacementRequirements is null ||
            compact.RejectedSteps.LastOrDefault() is not JsonObject rejected || string.IsNullOrWhiteSpace(rejected["reason"]?.ToString()) ||
            rejected["step"] is not JsonObject previous ||
            previous["baseHash"]?.ToString() != PlanningConstruction.Hash(state.Plan) ||
            previous["scope"]?.ToString() != compact.ReplacementScope ||
            previous["blockId"]?.ToString() != compact.CurrentBlockId ||
            previous["requirementIds"] is not JsonArray requirements ||
            !requirements.Select(id => id!.ToString()).ToHashSet(StringComparer.Ordinal).SetEquals(compact.ReplacementRequirements)) return null;
        if (compact.CurrentStep is { } current && (current.BaseHash != previous["baseHash"]!.ToString() ||
            current.Scope != compact.ReplacementScope || current.BlockId != compact.CurrentBlockId ||
            !current.RequirementIds.ToHashSet(StringComparer.Ordinal).SetEquals(compact.ReplacementRequirements))) return null;
        return rejected;
    }

    private static bool WithdrewTentativeRequirementClosure(PlanningSession state)
    {
        if (State(state).CurrentStep is not { Kind: "close", CloseRequirementIds.Count: 0, CloseScopes.Count: 0 } ||
            MatchingRejectedStep(state) is not { } rejected) return false;
        return rejected["candidateHash"] is null && rejected["extension"] is null &&
            rejected["reviews"] is JsonArray { Count: 0 } &&
            rejected["step"]?["kind"]?.ToString() == "close" &&
            rejected["step"]?["closeRequirementIds"] is JsonArray { Count: > 0 } &&
            rejected["step"]?["closeScopes"] is JsonArray { Count: 0 } &&
            rejected["diagnostics"] is JsonArray { Count: 1 } diagnostics &&
            diagnostics[0]?["code"]?.ToString() == "CONSTRUCTION_TENTATIVE_SELECTION";
    }

    private static JsonObject? ReselectionContext(PlanningSession state)
    {
        if (MatchingRejectedStep(state) is not { } rejected) return null;
        var compact = State(state);
        var previous = rejected["step"]!.AsObject();
        var feedback = new JsonObject
        {
            ["scope"] = compact.ReplacementScope,
            ["requirementIds"] = previous["requirementIds"]!.DeepClone(),
            ["reason"] = rejected["reason"]?.DeepClone(),
            ["evidence"] = "rejected:" + (compact.RejectedSteps.Count - 1)
        };
        var review = (rejected["reviews"] as JsonArray)?.OfType<JsonObject>().LastOrDefault(row =>
            row["purpose"]?.ToString() == PlanningConstruction.LocalPurpose);
        var baseline = previous["baseHash"]!.ToString();
        var reviewed = review?["candidateHash"]?.ToString();
        if (review?["outcome"]?.ToString() != "needs_change" || reviewed is null ||
            review["baselineHash"]?.ToString() != baseline || review["defectWitness"] is not JsonObject ||
            !HybridWorkflowPlanner.BusinessSourcesAndContractsValid(state, review)) review = null;
        // A withdrawn fragment's finding is guidance for its replacement. Its
        // unaccepted tasks must never become rollback targets on the baseline.
        if (rejected["unboundRequiredReturns"] is JsonArray { Count: > 0 } &&
            (reviewed == baseline || reviewed == rejected["candidateHash"]?.ToString()) &&
            review?["response"]?["decision"] is JsonObject finding)
            feedback["reviewFinding"] = finding.DeepClone();
        if (reviewed != baseline) review = null;
        var targets = ReplacementRollbackTargets(state, compact, rejected, review);
        if (targets.Length > 0)
        {
            feedback["rollbackTaskIds"] = List(targets);
            var impacts = new JsonArray();
            var graph = new TaskPlanDependencies(new TaskPlanSymbols(state.Plan!), state.Catalog);
            foreach (var target in targets)
            {
                var affected = graph.Impact([target]).Affected.Order(StringComparer.Ordinal).ToArray();
                var impact = new JsonObject { ["taskId"] = target, ["rebuildTaskIds"] = List(affected) };
                if (System.Text.Encoding.UTF8.GetByteCount(impacts.ToJsonString()) +
                    System.Text.Encoding.UTF8.GetByteCount(impact.ToJsonString()) > ContractDescriptionPageSize) break;
                impacts.Add((JsonNode)impact);
            }
            if (impacts.Count > 0) feedback["rollbackImpact"] = impacts;
            feedback["rollbackEffect"] = "When an appended step would execute too late, select rollback with one cited task and the ordering reason. Its dependent region reopens for reconstruction. Preserve original objectives, effects, literals, cleanup and relative order; ordinary validation and business review follow.";
        }
        if (compact.CurrentStep is not { DiscoveryComplete: true, Kind: { } kind } ||
            state.Construction!.Candidate is not null || rejected["candidateHash"] is not null ||
            rejected["diagnostics"] is not JsonArray { Count: 1 } diagnostics || diagnostics[0]?["code"]?.ToString() != "CONSTRUCTION_TENTATIVE_SELECTION") return feedback;

        var previousKind = previous["kind"]?.ToString();
        var unreviewed = rejected["reviews"] is JsonArray { Count: 0 };
        if (kind == "group" && !BlockAnchorConstructed(state) && unreviewed &&
            NestedControlKinds.Contains(previousKind, StringComparer.Ordinal))
        {
            feedback.Remove("reason");
            feedback["groupDeclaration"] = "This draft offers groups[].body for the reusable work and its named inputs and exports. A group declaration can be accepted before its first call. Keep completeBlock false while caller setup, invocation or output bindings are outstanding. Those contributions can follow in the same business block.";
            return feedback;
        }
        var replacingGroup = previousKind == "group" && unreviewed;
        if (!NestedControlKinds.Contains(kind, StringComparer.Ordinal) ||
            !replacingGroup && !NestedControlKinds.Contains(previousKind, StringComparer.Ordinal) ||
            !BusinessFragmentKinds(state).Contains(kind)) return feedback;

        // Selection has already seen the earlier model explanation. Draft against
        // the actual replacement and child forms, with the explanation still available as evidence.
        feedback.Remove("reason");
        feedback["evidenceRole"] = "Previous tentative selection. Use the current and nested control contracts below for this draft.";
        feedback["currentControl"] = ControlContract(kind);
        if (replacingGroup)
            feedback["groupDeclaration"] = "This control can contribute its own work while the block stays open. A separate group selection declares the reusable body. Its caller can select the closed group in a later contribution.";
        var nested = new JsonObject();
        foreach (var child in NestedControlKinds) nested[child] = ControlContract(child);
        feedback["nestedControls"] = nested;
        return feedback;

        JsonObject ControlContract(string control)
        {
            var shape = PlanningSchemas.TaskShapes(state, control, compactDraft: true).Single()!;
            var integerFields = new JsonObject();
            foreach (var (name, field) in shape["properties"]!.AsObject())
                if (field?["type"]?.ToString() == "integer") integerFields[name] = field.DeepClone();
            return new() { ["kind"] = control, ["required"] = shape["required"]!.DeepClone(), ["integerFields"] = integerFields };
        }
    }

    internal static void RollbackReplacement(PlanningSession state, JsonNode rollback)
    {
        var task = rollback["taskId"]!.ToString();
        if (ReselectionContext(state)?["rollbackTaskIds"] is not JsonArray ids || !ids.Any(id => id!.ToString() == task))
            PlanningConstruction.Fail("CONSTRUCTION_ROLLBACK_SCOPE", "/rollback/taskId", "The cited task must still belong to the current rejected claim.");
        PlanningConstruction.Rollback(state, task, rollback["reason"]!.ToString());
    }

    private static string[] ReplacementRollbackTargets(PlanningSession state, PlanningCompactConstructionState compact,
        JsonObject rejected, JsonObject? review)
    {
        if (compact.CurrentStep is not null || state.Construction!.Candidate is not null || state.EditablePaths is not null ||
            state.ApprovedHash is not null || compact.SuspendedSteps?.Any(Active) == true ||
            rejected["disposition"]?.ToString() != "abandon" || state.Request.Options["automatic_correction"]?.ToString() == "false" ||
            !PlanningModelCalls.HasRepairCapacity(state) || !PlanningModelCalls.HasDraftRepairCapacity(state, state.Construction.DraftCorrections))
            return [];

        if (review?["pendingRepairPaths"] is not JsonArray paths) return [];

        if (HasUnfinishedRebuild(state)) return [];
        var symbols = new TaskPlanSymbols(state.Plan!);
        return paths.Select(path => path?.ToString().Split('/')).OfType<string[]>()
            .Where(parts => parts.Length >= 4 && parts[0] == "" && parts[1] == "tasks" && parts[3] != "requires" &&
                symbols.Tasks.TryGetValue(parts[2], out var task) && task.Scope.Path == compact.ReplacementScope)
            .Select(parts => parts[2]).Distinct(StringComparer.Ordinal).ToArray();
    }
}
