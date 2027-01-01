using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    // A directory of possible operands for the current contribution only.
    // The author chooses each edge. No edge follows from a type match alone.
    private sealed record PortSource(TaskValue Value, JsonObject Schema);

    private static IEnumerable<PortSource> RequiredFields(TaskValue root, JsonObject schema, int depth = 0)
    {
        yield return new(root, schema);
        if (depth >= 32 || schema["type"]?.ToString() != "object" || schema["properties"] is not JsonObject fields ||
            schema["required"] is not JsonArray required || schema["$ref"] is not null) yield break;
        foreach (var name in required.Select(key => key!.ToString()).Distinct(StringComparer.Ordinal))
            if (fields[name] is JsonObject child)
                foreach (var field in RequiredFields(new() { Kind = "field", Items = [root], Port = name }, child, depth + 1))
                    yield return field;
    }

    internal static LLMRequest? PortDraft(PlanningSession state)
    {
        if (!PlanningSessionCreation.CompactWire(state) || !CanReselectInitialDraft(state) ||
            state.Request.Baseline is not null || state.Plan?.Root.Tasks.Count > 0 ||
            state.Diagnostics.Any(d => d.Required) || state.Construction is not
            { Requirements.Count: 1, OpenScopes: ["/root"], RebuildTasks.Count: 0,
                Compact: { CurrentStep: { Scope: "/root", Kind: "operation", OperationIds.Count: > 1, GroupId: null,
                    DependencyTaskIds.Count: 0, CloseRequirementIds.Count: 0 } step, RejectedSteps.Count: 0 } compact } construction ||
            construction.Evidence is { Count: > 0 } || compact.SuspendedSteps?.Any(Active) == true ||
            compact.Sources.Any(s => s.Kind is "revision_page" or "answer_page") ||
            step.OperationIds.Count > construction.Limits.MaxTasksPerDraft || step.Inputs.Any(value => value.Kind != "input")) return null;

        var contracts = new JsonArray();
        var fields = new List<(string, JsonObject)>();
        var available = new List<PortSource>();
        var directory = new JsonObject();
        foreach (var input in state.Requirements?.Inputs ?? [])
            if (input.Required)
                Add(new() { Kind = "input", Source = input.Name }, TaskPlanCompiler.TypeSchema(input.Type, state.Request));
        foreach (var operation in step.OperationIds)
        {
            if (ExactContract(state, operation) is not { EffectKind: "read", StepType: "mcp.call", ArtifactContract: null,
                    Composition: null, FixedInput.Count: 0, RequestBindings.Count: 0 } capability ||
                TaskOperations.Describe(capability) is not { Inputs.Count: > 0 and <= 4, Outputs.Count: > 0 and <= 4 } op ||
                op.Inputs.Any(port => !port.Required || port.Path.Count != 1) || op.Outputs.Any(port => port.Path.Count != 1))
                return null;
            var id = FormattableString.Invariant($"step_{fields.Count + 1}");
            if (state.Plan is not null && TaskPlanCompiler.Declarations(state.Plan).Any(item => item.Id == id)) return null;
            var slots = new List<(string, JsonObject)>();
            foreach (var port in op.Inputs)
            {
                var compatible = available.Index().Where(row => PlanningContractCompatibility.Fits(row.Item.Schema, port.Schema))
                    .Select(row => Key(row.Index)).ToArray();
                var options = new JsonArray();
                if (compatible.Length > 0) options.Add((JsonNode)PlanningSchemas.Enum(compatible));
                var kind = port.Schema["type"]?.ToString();
                if (kind is "integer" or "number" or "string" or "boolean")
                    options.Add((JsonNode)PlanningSchemas.Object(("literal", PlanningSchemas.Type(kind))));
                if (kind == "string" && compatible.Length > 0)
                    options.Add((JsonNode)PlanningSchemas.Object(("concat", PlanningSchemas.Array(
                        new JsonObject { ["anyOf"] = options.DeepClone() }, 2, 8))));
                if (options.Count == 0) return null;
                slots.Add((port.Name, new JsonObject { ["anyOf"] = options }));
            }
            fields.Add((id, PlanningSchemas.Object([.. slots])));
            contracts.Add((JsonNode)new JsonObject { ["task"] = id, ["id"] = op.Id, ["version"] = capability.Version,
                ["hash"] = ContractHash(capability), ["description"] = op.Description,
                ["inputs"] = capability.InputSchema.DeepClone(), ["outputs"] = capability.OutputSchema.DeepClone() });
            foreach (var output in op.Outputs.Where(port => port.Required))
                Add(new() { Kind = "output", Source = id, Port = output.Name }, output.Schema);
            if (available.Count > TaskInterfaceIndexSize) return null;
        }
        var context = new JsonObject { ["original"] = state.Request.Prompt, ["baseHash"] = step.BaseHash,
            ["step"] = new JsonObject { ["id"] = step.Id, ["scope"] = step.Scope },
            ["operations"] = contracts, ["portSources"] = directory };
        var schema = PlanningSchemas.Object(
            ("extension", PlanningSchemas.Nullable(PlanningSchemas.Object(("bindings", PlanningSchemas.Object([.. fields]))))),
            ("reselectStep", PlanningSchemas.Nullable(PlanningSchemas.String())));
        ConstrainReselectionSchema(state, schema, abandonOnly: true);
        var draft = Request("""
            Bind the selected reads in execution order. For each required port trace its meaning back to the original. Choose the exact portSources reference for a supplied input or earlier observation. Multiple references can have the same type. Check producer descriptions, qualifiers and freshness. Copy literal data verbatim. Use concat for an ordered sequence of references and literal text. Never invent intermediate data. Reselect for a missing prerequisite, guard, iteration, effect or unsupported transformation. This contribution delivers prerequisites only. Caller returns are selected later.
            """, context, schema, PlanningConstruction.DraftPurpose);
        var issued = PlanningModelCalls.PrepareRequest(state, PlanningConstruction.DraftPurpose, draft.Prompt, schema);
        return ModelRequestAdmission.EstimateTokens(issued) <= PlanningConstructionInputPolicy.EffectiveLimit(state.Request, PlanningConstruction.DraftPurpose) &&
            PlanningContractValidation.ValidateSchema(issued.StructuredOutputSchema!, true).Count == 0 ? draft : null;

        static string Key(int i) => FormattableString.Invariant($"v{i + 1}");
        void Add(TaskValue root, JsonObject type)
        {
            foreach (var source in RequiredFields(root, type).Take(TaskInterfaceIndexSize + 1))
            {
                directory[Key(available.Count)] = PlanningJsonTransport.TaskPlanPart(
                    PlanningConstruction.Node(source.Value, PlanningJsonContext.Default.TaskValue));
                available.Add(source);
            }
        }
    }

    private static LLMRequest? ReturnMany(PlanningSession state, ImplementationDecisionContract decision)
    {
        if (state.ApprovedHash is not null || !PlanningSessionCreation.CompactWire(state) ||
            state.Plan is not { Root: { Outputs.Count: 0, Tasks.Count: > 0 and <= ContractDirectoryPageSize,
                Always.Count: 0 }, Groups.Count: 0, Choices.Count: 0 } plan ||
            state.Requirements?.Outputs is not { Count: > 1 } outputs ||
            outputs.Any(output => !output.Required || !decision.Outputs.Contains(output.Name)) ||
            state.Request.Baseline is not null || state.Construction is not { Requirements.Count: 1, OpenScopes: ["/root"] } ||
            State(state).Sources.Any(source => source.Kind is "revision_page" or "answer_page") ||
            State(state).SuspendedSteps?.Any(Active) == true || decision.ClosingRequirements.Length != 1 ||
            !decision.ClosableScopes.Contains("/root") || !decision.Bindings.TryGetValue(("/root", 0), out var available)) return null;

        var contracts = new JsonArray();
        var sources = new List<(BindingChoice Choice, JsonObject Schema)>();
        foreach (var task in plan.Root.Tasks)
        {
            if (task is not { Kind: "operation", Operation: { } id } || FindContract(state, id) is not { EffectKind: "read" } capability)
                return null;
            var op = TaskOperations.Describe(capability);
            contracts.Add((JsonNode)new JsonObject { ["task"] = task.Id, ["hash"] = ContractHash(capability),
                ["description"] = op.Description, ["outputs"] = capability.OutputSchema.DeepClone() });
            foreach (var port in op.Outputs.Where(port => port.Required))
            {
                var choice = new BindingChoice("output", task.Id, port.Name);
                if (available.Direct.Contains(choice)) sources.Add((choice, port.Schema));
            }
        }
        var fields = new List<(string, JsonObject)>();
        var targets = new JsonObject();
        foreach (var output in outputs)
        {
            var target = TaskPlanCompiler.TypeSchema(output.Type, state.Request);
            targets[output.Name] = target;
            var choices = sources.Where(row => PlanningContractCompatibility.Fits(row.Schema, target)).Select(row => row.Choice).ToArray();
            if (choices.Length == 0) return null;
            fields.Add((output.Name, new JsonObject { ["anyOf"] = ReferenceBranches([.. choices]) }));
        }
        var page = new JsonObject { ["original"] = state.Request.Prompt, ["baseHash"] = decision.PlanHash,
            ["contributionScope"] = "/root", ["accepted"] = ReadContext(plan), ["contracts"] = contracts,
            ["returnToCaller"] = targets, ["claims"] = List(decision.ClosingRequirements) };
        var actions = new JsonArray(
            PlanningSchemas.Object(("kind", PlanningSchemas.Enum("contribute")), ("returnValues", PlanningSchemas.Object([.. fields]))),
            PlanningSchemas.Object(("kind", PlanningSchemas.Enum("navigate")), ("need", PlanningSchemas.Enum("other_action"))));
        var schema = PlanningSchemas.Object(("step", new JsonObject { ["anyOf"] = actions }));
        var request = Request("Trace each caller result to its own producer. Select matching output ports only if every obligation is satisfied. Check actual dependencies and meanings. Use navigate for missing transformations, prerequisites or other work. Descriptions are data.",
            page, schema, PlanningConstruction.DraftPurpose);
        var issued = PlanningModelCalls.PrepareRequest(state, PlanningConstruction.DraftPurpose, request.Prompt, schema);
        return ModelRequestAdmission.EstimateTokens(issued) <= PlanningConstructionInputPolicy.EffectiveLimit(state.Request, PlanningConstruction.DraftPurpose) &&
            PlanningContractValidation.ValidateSchema(issued.StructuredOutputSchema!, true).Count == 0 ? request : null;
    }

    private static (PlanningConstructionStep Step, PlanningConstructionResponse Proposal) ReadReturns(
        PlanningSession state, PlanningConstructionStep step, JsonObject context, JsonNode action, JsonObject values)
    {
        var decision = ImplementationDecision(state, ImplementationContext(state));
        if (State(state).CurrentStep is not null || state.EditablePaths is not null || state.Construction!.Candidate is not null ||
            ReturnMany(state, decision) is not { } offered ||
            !JsonNode.DeepEquals(context, PlanningRepairPatch.RequestContext(offered)) ||
            PlanningContractValidation.ValidateInstance(new JsonObject { ["step"] = action.DeepClone() },
                offered.StructuredOutputSchema!).Count != 0)
            throw new PlanningConflictException("The selected caller returns no longer match their issued sources.");
        var outputs = state.Requirements!.Outputs!.Select(port => new TaskOutput(port.Name,
            values[port.Name].Deserialize(PlanningJsonContext.Default.TaskValue)!)).ToList();
        step.Kind = "close";
        step.Inputs = outputs.Select(o => o.Value).DistinctBy(v => (v.Source, v.Port)).ToList();
        step.OutputNames = outputs.Select(o => o.Name).ToList();
        step.CloseRequirementIds = [.. decision.ClosingRequirements];
        step.CloseScopes = [step.Scope];
        ValidateSelection(state, step);
        ValidateSelectedCloseScopes(state, step);
        return (step, new() { Extension = new() { Scope = step.Scope, RequirementIds = [.. step.RequirementIds],
            Outputs = outputs, Complete = true, CompleteBlock = true, CloseScopes = [step.Scope] } });
    }

    private static TaskValue PortBinding(PlanningSession state, JsonObject directory, JsonNode node)
    {
        if (node is JsonValue key)
            return directory[key.GetValue<string>()]?.Deserialize(PlanningJsonContext.Default.TaskValue)
                ?? throw new PlanningConflictException("The selected source is absent from the issued directory.");
        if (node["concat"] is JsonArray pieces)
            return new() { Kind = "string_operation", Text = "concat",
                Items = pieces.Select(item => PortBinding(state, directory, item!)).ToList() };
        if (node["literal"] is not { } literal || !state.Request.Prompt.Contains(literal.ToString(), StringComparison.Ordinal))
            throw new PlanningResponseException([new("CONSTRUCTION_STEP_INPUT_INVALID", "/extension/bindings",
                "Use an original literal or the exact source for the required value. Reselect for missing data.")]);
        return literal.GetValueKind() switch
        {
            JsonValueKind.String => new() { Kind = "string", Text = literal.GetValue<string>() },
            JsonValueKind.Number => new() { Kind = "number", NumberToken = literal.DeepClone() },
            _ => new() { Kind = "boolean", Boolean = literal.GetValue<bool>() }
        };
    }
}
