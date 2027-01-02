using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    private static bool RuleFits(PlanningSession state, int count)
    {
        var construction = state.Construction!;
        var limits = construction.Limits;
        var policy = state.Request.Policy;
        var size = limits.MaxTasksPerDraft;
        return PlanningSessionCreation.CompactWire(state) && count > 0 && size > 0 && count <= policy.MaxStepsTotal && count <= (policy.MaxStepsPerWorkflow ?? policy.MaxStepsTotal) &&
            count <= (state.Catalog?.Policy.MaxStepsTotal ?? policy.MaxStepsTotal) &&
            count <= (state.Catalog?.Policy.MaxStepsPerWorkflow ?? policy.MaxStepsTotal) &&
            1L + (count - (state.Plan?.Root.Tasks.Count ?? 0) - 1L) / size <= limits.MaxCheckpoints - construction.Checkpoints.Count &&
            PlanningModelCalls.HasCallCapacity(state, 1 + (count - 1L) / PlanningBusinessProjection.RulePageSize) &&
            state.EditablePaths is null && state.Request.Baseline is null && construction.Invalidations.Count == 0 &&
            construction.RevisionGuidance is null && construction.RebuildTasks.Count == 0;
    }

    private static JsonObject SelectRecordedRule(PlanningSession state, PlanningConstructionStep step,
        JsonObject context, JsonNode action, JsonObject value)
    {
        var count = value["count"]!.GetValue<int>();
        var source = value["source"] is JsonObject range && context["sourcePage"] is JsonObject page
            ? PlanningSourceFragments.Select(State(state).Sources.Single(s => s.Kind == "page"), page, range)
            : value["source"]!.GetValue<string>();
        var index = value["firstIndex"]!.GetValue<int>();
        var op = value["op"]!.ToString();
        var text = context["type"]?.ToString() == "string";
        var operand = value["operand"].Deserialize(PlanningJsonContext.Default.TaskValue)!;
        if (context["ruleBatch"] is null || state.Plan?.Root.Tasks.Count > 0 || !RuleFits(state, count) ||
            count != CurrentBlock(state)!.ExactSteps || index < 0 || index > int.MaxValue - count ||
            string.IsNullOrWhiteSpace(source) || !state.Request.Prompt.Contains(source, StringComparison.Ordinal) ||
            !Operators(text ? "string_operation" : "arithmetic").Contains(op) ||
            (text ? operand is not { Kind: "string", Text: not null } : operand.Kind is not ("index" or "number")))
            PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/step/repeat", "Use an explicit uniform rule from the original within the declared bounds or list individual operations.");
        var initial = text ? new TaskValue { Kind = "string", Text = action["initial"]!.GetValue<string>() } :
            new TaskValue { Kind = "number", NumberToken = action["initial"]!.DeepClone() };
        step.RecordedRule = new(source, count, index, initial, op, operand);
        return Materialize(step.RecordedRule, 0, context["ruleBatch"]!.GetValue<int>());
    }

    private static JsonNode LiteralToken(TaskValue value) =>
        value.Kind == "string" ? JsonValue.Create(value.Text)! : value.NumberToken!.DeepClone();

    private static JsonNode RightOperand(PlanningRecordedRule rule, int offset) =>
        rule.Operand.Kind == "index" ? JsonValue.Create(checked(rule.FirstIndex + offset)) : LiteralToken(rule.Operand);

    private static JsonObject Materialize(PlanningRecordedRule rule, int offset, int maximum)
    {
        var operations = new JsonArray();
        var list = rule.Operator == ListedOperator ? OperationList(rule.Source) : null;
        for (var i = 0; i < Math.Min(maximum, rule.Count - offset); i++)
        {
            var item = list?.Items[offset + i];
            operations.Add((JsonNode)new JsonObject { ["op"] = item?.Operator ?? rule.Operator,
                ["operand"] = item is { } entry ? JsonValue.Create(entry.Operand) : RightOperand(rule, offset + i) });
        }
        return new JsonObject { ["initial"] = LiteralToken(rule.Initial), ["operations"] = operations };
    }

    // Only the last accepted, unchanged checkpoint can continue its own
    // rule. A correction, new source or interrupted provider call takes precedence.
    internal static PlanningRecordedRule? ContinuingRule(PlanningSession state)
    {
        if (state.PendingCall is not null || state.ApprovedHash is not null || state.Diagnostics.Count != 0 ||
            state.Construction is not { Candidate: null, OpenScopes: ["/root"], DraftCorrections: 0 } c ||
            c.Evidence is { Count: > 0 } || c.Compact?.CurrentStep is not null ||
            c.Checkpoints.LastOrDefault() is not { Step.RecordedRule: { } rule, InvalidatedTaskIds.Count: 0 } last ||
            last.Step.BlockId != CurrentBlock(state)?.Id || state.Plan is not { } plan || plan.Root.Tasks.Count >= rule.Count ||
            last.PlanHash != PlanningConstruction.Hash(plan) || !RuleFits(state, rule.Count) ||
            state.AnswerHistory?.Count > 0 || state.Construction.Compact?.SuspendedSteps?.Any(Active) == true ||
            state.Construction.Compact?.Sources.Any(s => s.Kind is "revision_page" or "answer_page") == true ||
            !MatchesRule(state, plan, rule)) return null;
        return rule;
    }

    internal static (PlanningConstructionStep Step, PlanningConstructionResponse Proposal) ContinueRule(
        PlanningSession state, PlanningRecordedRule rule)
    {
        var tasks = state.Plan!.Root.Tasks;
        var output = state.Requirements!.Outputs!.Single();
        var context = new JsonObject
        {
            ["baseHash"] = PlanningConstruction.Hash(state.Plan), ["contributionScope"] = "/root",
            ["declaredSteps"] = rule.Count, ["acceptedTasks"] = tasks.Count, ["previousResult"] = tasks[^1].Id,
            ["output"] = output.Name, ["type"] = output.Type.Kind
        };
        var next = ReadContribution(state, context, Materialize(rule, tasks.Count, DraftWidth(state, rule.Count - tasks.Count)));
        next.Step.RecordedRule = rule;
        return next;
    }

    internal static bool MatchesRule(PlanningSession state, TaskPlan plan, PlanningRecordedRule rule)
    {
        var tasks = plan.Root.Tasks;
        if (CurrentBlock(state)?.ExactSteps != rule.Count) return false;
        return MatchesExpansion(state, tasks, rule);
    }

    // Width runs describe the actual partition, including the final validated
    // contribution. Its span is unchanged when it becomes a saved checkpoint.
    internal static JsonObject SequenceCoverage(PlanningConstructionState construction, TaskPlan plan)
    {
        var spans = new JsonArray();
        var position = 1;
        var widths = construction.Checkpoints.Select(c => c.TaskIds.Count);
        if (construction.Candidate is { } draft && ReferenceEquals(draft.Plan, plan))
            widths = widths.Append(draft.TaskIds.Count);
        foreach (var width in widths)
        {
            if (spans.LastOrDefault() is JsonObject run && run["width"]!.GetValue<int>() == width)
                run["through"] = position + width - 1;
            else spans.Add((JsonNode)new JsonObject { ["from"] = position, ["through"] = position + width - 1, ["width"] = width });
            position += width;
        }
        return new JsonObject
        {
            ["from"] = 1, ["through"] = position - 1, ["checkpointSpans"] = spans,
            ["distinctRecordedResults"] = plan.Root.Tasks.Count, ["predecessorLinks"] = plan.Root.Tasks.Count - 1,
            ["left"] = "initial at 1, result of position p-1 at every later p",
            ["exceptions"] = new JsonArray(), ["otherActions"] = 0, ["externalEffects"] = 0
        };
    }

    // Before the last checkpoint and again at approval, reconcile every
    // checkpoint with the same rule, source, ordered declarations and return.
    // The existing signed business context binds the full plan and source versions.
    internal static bool CoversRecordedRule(PlanningSession state, TaskPlan plan, JsonObject? issued = null)
    {
        var c = state.Construction!;
        var pending = c.Candidate is { } draft && ReferenceEquals(draft.Plan, plan) ? draft : null;
        var step = pending is null ? c.Checkpoints.LastOrDefault()?.Step : c.Compact?.CurrentStep;
        if (step?.RecordedRule is not { } rule || plan.Root.Tasks.Count != rule.Count ||
            c.Compact?.Blocks is not [var block] || block.Id != step.BlockId || block.ExactSteps != rule.Count ||
            c.Compact.Sources.Any(s => s.Kind is "revision_page" or "answer_page") || state.AnswerHistory?.Count > 0 ||
            c.Invalidations.Count != 0 || c.RevisionGuidance is not null || state.Request.Baseline is not null ||
            plan.Inputs.Count != 0 || state.Requirements?.Outputs is not [{ Required: true } output] ||
            plan.Root.Outputs is not [var result] || result.Name != output.Name ||
            PlanningBusinessProjection.RecordedSequence(plan) is null || !MatchesExpansion(state, plan.Root.Tasks, rule)) return false;

        if (issued is not null)
        {
            var projection = PlanningBusinessProjection.RuleProjection(rule);
            projection["lastIndex"] = rule.FirstIndex + rule.Count - 1;
            if (!JsonNode.DeepEquals(projection, issued["recordedSequence"]?["verifiedRule"]) ||
                issued["checkedSourceItems"] is { } items && (rule.Operator != ListedOperator ||
                    !JsonNode.DeepEquals(items, CheckedSourceItems(rule))) ||
                issued["recordedSequence"]?["coverage"] is { } coverage && !JsonNode.DeepEquals(coverage, SequenceCoverage(c, plan)))
                return false;
        }
        var prefix = new TaskPlan();
        var expectedBase = PlanningConstruction.Hash(null);
        var position = 0;
        var sequence = 0;
        foreach (var cp in c.Checkpoints)
        {
            if (cp.Sequence != ++sequence || cp.BaseHash != expectedBase || cp.InvalidatedTaskIds.Count != 0 ||
                cp.Step is not { Scope: "/root", RecordedRule: { } prior } || cp.Step.BlockId != block.Id ||
                prior.Source != rule.Source || prior.Count != rule.Count || prior.FirstIndex != rule.FirstIndex ||
                prior.Operator != rule.Operator || !Same(prior.Initial, rule.Initial) || !Same(prior.Operand, rule.Operand) ||
                cp.Fragment["tasks"] is not JsonArray snapshots || snapshots.Count != cp.TaskIds.Count ||
                !MatchSpan(cp.TaskIds, snapshots)) return false;
            var last = position == rule.Count;
            if (last) prefix.Root.Outputs = plan.Root.Outputs;
            if (cp.Fragment["complete"]?.GetValue<bool>() != last ||
                !JsonNode.DeepEquals(cp.Fragment["outputs"], PlanningConstruction.Node(prefix.Root.Outputs, PlanningJsonContext.Default.ListTaskOutput)) ||
                cp.PlanHash != PlanningConstruction.Hash(prefix)) return false;
            expectedBase = cp.PlanHash;
        }
        if (pending is not null && (!pending.Extension.Complete || pending.BaseHash != expectedBase ||
            pending.Hash != PlanningConstruction.Hash(plan) || !MatchSpan(pending.TaskIds, null))) return false;
        return position == rule.Count;

        static bool Same(TaskValue a, TaskValue b) => JsonNode.DeepEquals(
            PlanningConstruction.Node(a, PlanningJsonContext.Default.TaskValue), PlanningConstruction.Node(b, PlanningJsonContext.Default.TaskValue));

        bool MatchSpan(List<string> ids, JsonArray? snapshots)
        {
            if (ids.Count == 0 || ids.Count > rule.Count - position) return false;
            var tasks = plan.Root.Tasks.GetRange(position, ids.Count);
            position += ids.Count;
            prefix.Root.Tasks.AddRange(tasks);
            var byId = tasks.ToDictionary(task => task.Id, StringComparer.Ordinal);
            return ids.Distinct(StringComparer.Ordinal).Count() == ids.Count && ids.Index().All(pair =>
                byId.TryGetValue(pair.Item, out var task) && (snapshots is null || JsonNode.DeepEquals(snapshots[pair.Index],
                    PlanningConstruction.Node(task, PlanningJsonContext.Default.PlanTask))));
        }
    }

    private static bool MatchesExpansion(PlanningSession state, List<PlanTask> tasks, PlanningRecordedRule rule)
    {
        var listed = rule.Operator == ListedOperator ? OperationList(state.Request.Prompt) : null;
        if (tasks.Count == 0 || tasks.Count > rule.Count || rule.FirstIndex < 0 || rule.FirstIndex > int.MaxValue - rule.Count ||
            string.IsNullOrWhiteSpace(rule.Source) ||
            (rule.Operator == ListedOperator ? listed is null || listed.Text != rule.Source || listed.Items.Length != rule.Count ||
                rule.FirstIndex != 1 || rule.Initial is not { Kind: "number", NumberToken: not null } || rule.Operand.Kind != "item" :
                rule.Initial.Kind == "string" ? rule.Initial.Text is null || rule.Operator != "concat" ||
                rule.Operand is not { Kind: "string", Text: not null } :
                rule.Initial is not { Kind: "number", NumberToken: not null } || !Operators("arithmetic").Contains(rule.Operator) ||
                rule.Operand is not ({ Kind: "index" } or { Kind: "number", NumberToken: not null })) ||
            !state.Request.Prompt.Contains(rule.Source, StringComparison.Ordinal)) return false;
        for (var i = 0; i < tasks.Count; i++)
        {
            if (tasks[i] is not { Kind: "value", PreserveStep: true, Requires: null, DependsOn.Count: 0,
                Condition: null, Operation: null, Group: null, Body: null, Otherwise: null, Branches.Count: 0,
                Items: null, Each: null, Mode: null, ResultType: null, Parallel: false, Inputs.Count: 0,
                Outputs: [{ Name: "result", Value: { Items: [var previous, var operand] } expression }] } ||
                expression.Kind != (rule.Initial.Kind == "string" ? "string_operation" : "arithmetic") ||
                expression.Text != (listed?.Items[i].Operator ?? rule.Operator) || operand.Kind != rule.Initial.Kind ||
                !JsonNode.DeepEquals(LiteralToken(operand), listed is null ? RightOperand(rule, i) : JsonValue.Create(listed.Items[i].Operand)) ||
                (i == 0 ? previous.Kind != rule.Initial.Kind || !JsonNode.DeepEquals(LiteralToken(previous), LiteralToken(rule.Initial)) :
                    previous is not { Kind: "output", Port: "result" } || previous.Source != tasks[i - 1].Id)) return false;
        }
        return true;
    }
}
