using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    internal static PlanningDiagnostic? RecordedCountFinding(PlanningSession state, TaskPlan plan)
    {
        if (!PlanningSessionCreation.CompactWire(state) || CurrentBlock(state)?.ExactSteps is not { } expected ||
            state.Request.Baseline is not null) return null;
        var actual = TaskPlanRevisions.Tasks(plan).Count();
        return actual == expected ? null : new("CONSTRUCTION_RECORDED_COUNT", "/root/tasks",
            $"The captured responsibility requires {expected} distinct operations. The proposed plan declares {actual}. Preserve the requested steps.");
    }

    // This wire action explicitly selects an ordered fold. The normal
    // contribution remains available for independent or differently wired tasks.
    internal static string[] Operators(string expression) => expression switch
    {
        "arithmetic" => ["add", "subtract", "multiply", "divide", "remainder"],
        "string_operation" => ["concat"],
        _ => []
    };
    // Bound a newly issued offer only. The captured schema is authoritative
    // on recovery. A terminal length receipt is distinct from a semantic error.
    internal static int DraftWidth(PlanningSession state, int useful, int contractBytes = 0)
    {
        var construction = state.Construction!;
        var block = CurrentBlock(state)!;
        var maximum = Math.Min(useful, construction.Limits.MaxTasksPerDraft);
        var recorded = contractBytes == 0;
        var phase = PlanningConstructionInputPolicy.ForPresentation(state.Request, PlanningConstruction.DraftPurpose);
        var previous = construction.Checkpoints.LastOrDefault();
        var comparable = previous is { InvalidatedTaskIds.Count: 0, TaskIds.Count: > 0, Step: { } step } &&
            step.BlockId == block.Id && step.Kind == (recorded ? "value" : "operation") ? previous.TaskIds.Count : 0;
        var receipts = (state.RequestMeasurements ?? []).Where(r => r.BlockId == block.Id &&
            r.Phase == PlanningConstruction.DraftPurpose && (r.Admission != "prepared" || r.Result is not null || r.OutputTokens is not null)).TakeLast(3).ToArray();
        var last = receipts.LastOrDefault();
        const int overhead = PlanningConstructionPhasePolicies.ListOverhead;
        long cost = PlanningConstructionPhasePolicies.RecordedItemAllowance;
        if (comparable > 0 && last?.OutputTokens is > 0 and var output)
        {
            // Include the emitted expression complexity, with headroom for changed bindings.
            // Keep a quarter of the last observed cost in reserve on a
            // variable-size response. A receipt is a packing hint only.
            cost = Math.Max(cost, (output + output / 4 + comparable - 1) / comparable);
        }
        var width = (int)Math.Clamp((phase.OutputTokens - overhead) / cost, 1, maximum);
        if (recorded && last is { InputLimit: > 0, EstimatedInputTokens: > 0 } && comparable > 0)
        {
            // The original and contract are fixed costs for a recorded list.
            // Avoid adding schema alternatives when previous input barely fit.
            if (last.InputLimit - last.EstimatedInputTokens < overhead) width = Math.Min(width, comparable);
        }
        if (!recorded)
        {
            var fixedCost = last is { EstimatedInputTokens: > 0 } && comparable > 0
                ? Math.Max(0, last.EstimatedInputTokens - ModelRequestAdmission.EstimateTokens((long)comparable * contractBytes))
                : Math.Min(phase.TargetInputTokens, phase.MaxInputTokens / 2);
            var room = phase.MaxInputTokens - fixedCost;
            while (width > 1 && ModelRequestAdmission.EstimateTokens((long)width * contractBytes) > room) width--;
        }
        var page = recorded ? PlanningBusinessProjection.RecordedPageSize : PlanningBusinessProjection.MaximumReviewPageSize;
        var reviews = 1L + (Math.Max(useful, block.ExactSteps ?? 0) - 1L) / page;
        var available = Math.Min(construction.Limits.MaxCheckpoints - construction.Checkpoints.Count,
            PlanningModelCalls.RemainingCalls(state) - reviews - (PlanningModelCalls.HasRepairCapacity(state) ? 1 : 0));
        var minimum = available <= 0 ? maximum : 1 + (useful - 1) / available;
        // Start at the largest fitting offer. After a capacity failure, reduce once,
        // hold through the next two successful drafts, then grow cautiously.
        static bool Capacity(PlanningRequestMeasurement r) =>
            r.Result is "output_limit" or "output_stalled" or "output_allowance_exceeded" ||
            r is { Admission: "rejected_before_dispatch", InputLimit: > 0 } && r.EstimatedInputTokens > r.InputLimit;
        if (last is not null && (Capacity(last) ||
            last is { IssuedOutputTokens: > 0 and var reserved, OutputTokens: > 0 and var used } && used >= reserved - reserved / 8))
            return Math.Clamp((comparable > 0 ? comparable : width) / 2, 1, width);
        if (comparable == 0) return width;
        var clean = receipts.Reverse().TakeWhile(r => !Capacity(r)).Count();
        var next = clean < receipts.Length && clean < 2 ? comparable : comparable + Math.Max(1, comparable / 2);
        return (int)Math.Min(width, Math.Max(minimum, next));
    }

    internal static LLMRequest? RecordedContribution(PlanningSession state, PlanningConstructionBlock block, int limit)
    {
        if (!PlanningSessionCreation.CompactWire(state) || state.Request.Baseline is not null ||
            state.Requirements is not { Inputs.Count: 0, Outputs: [{ Required: true, Type: { Kind: "integer" or "number" or "string", Nullable: false } } output] } ||
            state.Construction is not { Requirements.Count: 1, OpenScopes: ["/root"] } construction ||
            block.RequirementIds.Count != 1 || State(state).Sources.Count(source => source.Kind == "page") != 1 ||
            State(state).Sources.Any(source => source.Kind is "revision_page" or "answer_page") ||
            state.Plan is { } plan && (plan.Groups.Count + plan.Root.Always.Count + plan.Root.Outputs.Count + plan.Choices.Count > 0 ||
                plan.Root.Tasks.Any(task => task is not { Kind: "value", PreserveStep: true, Outputs: [{ Name: "result", Value.Kind: "arithmetic" or "string_operation" }] })))
            return null;
        var text = output.Type.Kind == "string";
        var primitive = text ? "string" : "number";
        var expression = text ? "string_operation" : "arithmetic";
        if (state.Plan?.Root.Tasks.Any(task => task.Outputs[0].Value.Kind != expression) == true) return null;
        if (block.ExactSteps is null || state.Discovery.Sources.Any(source => source.Id != "runtime") ||
            RetainedContracts(state).Any(contract => contract.StepType == "mcp.call")) return null;
        var repair = construction.Candidate;
        if (repair is not null && (state.EditablePaths is not null || repair.AuthorizedPaths is not null ||
            repair.Extension is not { Scope: "/root", Complete: true, Tasks.Count: > 0 } ||
            repair.Extension.Tasks.Any(t => !t.PreserveStep) ||
            State(state).CurrentStep is not { Kind: "value", OperationIds.Count: 0, Scope: "/root" })) return null;
        var accepted = state.Plan?.Root.Tasks;
        var last = accepted?.LastOrDefault();
        var context = new JsonObject
        {
            ["original"] = state.Request.Prompt, ["baseHash"] = PlanningConstruction.Hash(state.Plan),
            ["contributionScope"] = "/root", ["output"] = output.Name, ["type"] = output.Type.Kind,
            ["acceptedTasks"] = accepted?.Count ?? 0, ["previousResult"] = last?.Id,
            ["lastOperation"] = last?.Outputs[0].Value.Text,
            ["lastOperand"] = text ? JsonValue.Create(last?.Outputs[0].Value.Items.LastOrDefault()?.Text) :
                last?.Outputs[0].Value.Items.LastOrDefault()?.NumberToken?.DeepClone()
        };
        var maximum = construction.Limits.MaxTasksPerDraft;
        var remaining = block.ExactSteps.Value - (accepted?.Count ?? 0);
        if (remaining is <= 0) return null;
        // Once a recorded contribution is selected the declared number of
        // tasks is binding. Even a different fragment cannot exceed a hard
        // recursive task limit. Explicit lists use recorded-value pages.
        if (repair is null && last is not null && PlanningOptimizationThresholds.Maximum(state, maximum) is { } perDraft)
        {
            var drafts = 1L + (remaining - 1L) / perDraft;
            var reviews = 1L + (block.ExactSteps.Value - 1L) / PlanningBusinessProjection.RecordedPageSize;
            if (!PlanningModelCalls.HasCallCapacity(state, drafts + reviews))
                throw new WorkflowRuntimeException("CONSTRUCTION_REVIEW_ALLOWANCE",
                    $"The declared {block.ExactSteps} operations need at least {drafts} more contributions and {reviews} review calls. The remaining call allowance is insufficient.");
        }
        var batch = repair is null ? DraftWidth(state, remaining) : Math.Min(remaining, repair.Extension.Tasks.Count);
        var extent = $"Choose contribute to supply exactly {batch} operations at positions {(accepted?.Count ?? 0) + 1} through {(accepted?.Count ?? 0) + batch}. " +
                (remaining > batch ? "The host will request the next fragment." : "This claims completion and returns the last result.");
        context["declaredSteps"] = block.ExactSteps;
        var operation = PlanningSchemas.Object(("op", PlanningSchemas.Enum(Operators(expression))),
            ("operand", PlanningSchemas.Type(primitive)));
        List<(string, JsonObject)> fields = [("kind", PlanningSchemas.Enum("contribute"))];
        if (last is null) fields.Add(("initial", PlanningSchemas.Type(primitive)));
        fields.Add(("operations", PlanningSchemas.Array(operation, batch, batch)));
        JsonObject schema;
        var listed = !text && repair is null && last is null && OperationList(state.Request.Prompt)?.Items.Length == remaining && RuleFits(state, remaining);
        var repeat = !listed && repair is null && last is null && remaining > maximum && RuleFits(state, remaining);
        if (repair is null)
        {
            var alternatives = new JsonArray(PlanningSchemas.Object([.. fields]));
            if (listed)
            {
                context["listedCount"] = remaining;
                alternatives.Insert(0, (JsonNode)PlanningSchemas.Object(("kind", PlanningSchemas.Enum("applyList")),
                    ("sourceOrder", PlanningSchemas.Enum("left_to_right")), ("initial", PlanningSchemas.Type("number"))));
            }
            if (repeat)
            {
                context["ruleBatch"] = maximum;
                var operand = text ? PlanningSchemas.Object(("kind", PlanningSchemas.Enum("string")), ("text", Text(256))) :
                    new JsonObject { ["anyOf"] = new JsonArray(PlanningSchemas.Object(("kind", PlanningSchemas.Enum("index"))),
                        PlanningSchemas.Object(("kind", PlanningSchemas.Enum("number")), ("number", PlanningSchemas.Type("number")))) };
                var page = PlanningSourceFragments.ReferencePage(State(state).Sources.Single(s => s.Kind == "page"));
                var source = Text(512);
                if (page[PlanningSourceFragments.Field] is JsonArray { Count: > 0 and <= 128 } rows)
                {
                    context["sourcePage"] = page;
                    source = new JsonObject { ["anyOf"] = new JsonArray(source, PlanningSourceFragments.Range(rows.Count)) };
                }
                var rule = PlanningSchemas.Object(("source", source), ("count", PlanningSchemas.Integer(remaining, remaining)),
                    ("firstIndex", PlanningSchemas.Integer(0, int.MaxValue - remaining)),
                    ("op", PlanningSchemas.Enum(Operators(expression))), ("operand", operand));
                alternatives.Add((JsonNode)PlanningSchemas.Object(("kind", PlanningSchemas.Enum("repeat")),
                    ("initial", text ? Text(256) : PlanningSchemas.Type("number")), ("repeat", rule)));
            }
            alternatives.Add((JsonNode)PlanningSchemas.Object(("kind", PlanningSchemas.Enum("navigate")), ("need", PlanningSchemas.Enum("other_action"))));
            schema = PlanningSchemas.Object(("step", new JsonObject { ["anyOf"] = alternatives }));
        }
        else
        {
            var step = State(state).CurrentStep!;
            context["step"] = new JsonObject { ["id"] = step.Id, ["scope"] = step.Scope };
            context["rejectedCandidate"] = repair.Hash;
            context["tentative"] = PlanningJsonTransport.TaskPlanPart(PlanningConstruction.Node(repair.Extension,
                PlanningJsonContext.Default.PlanningConstructionExtension));
            context["diagnostics"] = PlanningJsonTransport.Diagnostics(repair.Diagnostics);
            fields.RemoveAt(0);
            schema = PlanningSchemas.Object(("extension", PlanningSchemas.Nullable(PlanningSchemas.Object([.. fields]))),
                ("reselectStep", PlanningSchemas.Nullable(PlanningSchemas.String())));
            ConstrainReselectionSchema(state, schema, abandonOnly: true);
        }
        var purpose = repair is null ? PlanningConstruction.DraftPurpose : "replan";
        var guidance = repair is null ?
            $"Use contribute for successive {(text ? "concatenations of local strings" : "binary arithmetic on local numbers")}. Choose navigate if this cannot express the behavior or you need evidence or clarification." :
            "Replace only the rejected tentative recorded fragment. Correct the diagnosed behavior. Preserve all accepted tasks. Use reselectStep if this requires a different implementation.";
        if (listed)
        {
            guidance = "Choose step.kind applyList to perform the listed operations one after another in sourceOrder left_to_right. Supply the initial number only. Each symbol applies its own arithmetic operator to the running result and the following unsigned operand. The host records a distinct task per item in checked fragments. Use this only if every listed expression applies exactly once in order. Choose navigate if neither contribution applies.";
            extent = $"Only for a different mapping, choose contribute and supply operations for the first {batch} positions.";
        }
        if (repeat)
        {
            guidance = "Select step.kind from the original. For a single explicitly requested operation repeated over the full declared count, choose repeat. " +
                "Set repeat.source to the exact passage defining the rule or its inclusive from/through row IDs in sourcePage when present. Use firstIndex for the starting index and operand kind index for an index advancing by one, or supply a fixed literal. " +
                "Never extrapolate from examples. For changing operations or exceptions choose contribute. For runtime collections, other behavior or uncertainty choose navigate.";
            extent = $"Only contribute needs an operations list of length {batch} for the first fragment. The repeat choice covers all {remaining} positions in one rule.";
        }
        var request = Request($"""
            {guidance}
            Each entry creates ONE distinct task: previous result op operand, in order. {(last is null ? "Set initial to the starting value BEFORE the first operation, distinct from the first operand." : "Continue the same sequence from previousResult. It is already bound. No need to compute it or look it up.")} {extent} Preserve every requested step. Never combine steps or precompute results.
            """, context, schema, purpose);
        var issued = PlanningModelCalls.PrepareRequest(state, purpose, request.Prompt, schema);
        return ModelRequestAdmission.EstimateTokens(issued) <= limit ? request : null;
    }

    internal static JsonObject ExpandRecordedContribution(PlanningSession state, PlanningConstructionStep step, JsonNode action, JsonObject context)
    {
        var previous = state.Plan?.Root.Tasks.LastOrDefault();
        var output = state.Requirements!.Outputs!.Single();
        var text = output.Type.Kind == "string";
        if (context["previousResult"]?.ToString() != previous?.Id || context["output"]?.ToString() != output.Name ||
            context["type"]?.ToString() != output.Type.Kind)
            throw new PlanningConflictException("The selected recorded producer or public interface changed.");
        var declared = context["declaredSteps"]?.GetValue<int>();
        if (declared != CurrentBlock(state)!.ExactSteps || context["acceptedTasks"]!.GetValue<int>() != (state.Plan?.Root.Tasks.Count ?? 0))
            throw new PlanningConflictException("The selected fragment no longer matches the original sequence.");
        if (context["rejectedCandidate"] is not null && step.RecordedRule is { Operator: ListedOperator } list &&
            !JsonNode.DeepEquals(action["operations"], Materialize(list, state.Plan?.Root.Tasks.Count ?? 0,
                action["operations"]!.AsArray().Count)["operations"]))
            PlanningConstruction.Fail("CONSTRUCTION_SOURCE_COVERAGE", "/extension/operations",
                "The proposed edit changes operations bound to the original row. Reselect for a different mapping.");
        var finish = declared is null ? action["finish"]!.GetValue<bool>() :
            (state.Plan?.Root.Tasks.Count ?? 0) + action["operations"]!.AsArray().Count == declared;
        var extension = new PlanningConstructionExtension { Scope = step.Scope, RequirementIds = [.. step.RequirementIds],
            CompleteBlock = finish, Complete = finish, CloseScopes = finish ? [step.Scope] : [] };
        TaskValue Reference(string id) => new() { Kind = "output", Source = id, Port = "result" };
        TaskValue Literal(JsonNode value) => text ? new() { Kind = "string", Text = value.GetValue<string>() } :
            new() { Kind = "number", NumberToken = value.DeepClone() };
        var left = previous is null ? Literal(action["initial"]!) : Reference(previous.Id);
        if (previous is not null && state.Construction!.Candidate is null) step.Inputs.Add(left);
        var index = state.Plan?.Root.Tasks.Count ?? 0;
        var occupied = state.Plan?.Root.Tasks.Select(task => task.Id).ToHashSet(StringComparer.Ordinal) ?? [];
        foreach (var operation in action["operations"]!.AsArray())
        {
            var op = operation!["op"]!.GetValue<string>();
            var operand = operation["operand"]!;
            string id;
            do id = FormattableString.Invariant($"value_{++index}"); while (!occupied.Add(id));
            extension.Tasks.Add(new() { Id = id, Kind = "value", PreserveStep = true, Objective = $"{op} {operand.ToJsonString()}",
                Outputs = [new("result", new() { Kind = text ? "string_operation" : "arithmetic", Text = op, Items = [left, Literal(operand)] })] });
            left = Reference(id);
        }
        if (finish) extension.Outputs.Add(new(context["output"]!.ToString(), left));
        return new JsonObject { ["kind"] = "contribute", ["closeRequirementIds"] = finish ? List(step.RequirementIds) : new JsonArray(),
            ["extension"] = PlanningConstruction.Node(extension, PlanningJsonContext.Default.PlanningConstructionExtension) };
    }
}
