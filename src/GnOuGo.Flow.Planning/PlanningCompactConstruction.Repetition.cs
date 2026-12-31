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
            PlanningModelCalls.HasCallCapacity(state, 1 + (count - 1L) / PlanningBusinessProjection.MaximumReviewPageSize) &&
            state.EditablePaths is null && state.Request.Baseline is null && construction.Invalidations.Count == 0 &&
            construction.RevisionGuidance is null && construction.RebuildTasks.Count == 0;
    }

    private static JsonObject SelectRecordedRule(PlanningSession state, PlanningConstructionStep step,
        JsonObject context, JsonNode action, JsonObject value)
    {
        var count = value["count"]!.GetValue<int>();
        var source = value["source"]!.ToString();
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
        for (var i = 0; i < Math.Min(maximum, rule.Count - offset); i++)
            operations.Add((JsonNode)new JsonObject { ["op"] = rule.Operator, ["operand"] = RightOperand(rule, offset + i) });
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
        var next = ReadContribution(state, context, Materialize(rule, tasks.Count, state.Construction!.Limits.MaxTasksPerDraft));
        next.Step.RecordedRule = rule;
        return next;
    }

    internal static bool MatchesRule(PlanningSession state, TaskPlan plan, PlanningRecordedRule rule)
    {
        var tasks = plan.Root.Tasks;
        if (CurrentBlock(state)?.ExactSteps != rule.Count || tasks.Count == 0 || tasks.Count > rule.Count ||
            !state.Request.Prompt.Contains(rule.Source, StringComparison.Ordinal)) return false;
        for (var i = 0; i < tasks.Count; i++)
        {
            if (tasks[i] is not { Kind: "value", PreserveStep: true, Requires: null, DependsOn.Count: 0,
                Outputs: [{ Name: "result", Value: { Items: [var previous, var operand] } expression }] } ||
                expression.Kind != (rule.Initial.Kind == "string" ? "string_operation" : "arithmetic") ||
                expression.Text != rule.Operator || operand.Kind != rule.Initial.Kind ||
                !JsonNode.DeepEquals(LiteralToken(operand), RightOperand(rule, i)) ||
                (i == 0 ? previous.Kind != rule.Initial.Kind || !JsonNode.DeepEquals(LiteralToken(previous), LiteralToken(rule.Initial)) :
                    previous is not { Kind: "output", Port: "result" } || previous.Source != tasks[i - 1].Id)) return false;
        }
        return true;
    }
}
