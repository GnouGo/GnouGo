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
                Compact: { CurrentStep: { Scope: "/root", Kind: "operation" or "conditional" or "foreach", OperationIds.Count: > 1, GroupId: null,
                    DependencyTaskIds.Count: 0, CloseRequirementIds.Count: 0 } step, RejectedSteps.Count: 0 } compact } construction ||
            construction.Evidence is { Count: > 0 } || compact.SuspendedSteps?.Any(Active) == true ||
            compact.Sources.Any(s => s.Kind is "revision_page" or "answer_page") ||
            step.OperationIds.Count > construction.Limits.MaxTasksPerDraft || step.Inputs.Any(value => value.Kind != "input")) return null;

        var control = step.Kind is "conditional" or "foreach";
        if (control && step.OperationIds.Count >= construction.Limits.MaxTasksPerDraft) return null;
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
            var nested = control && fields.Count == step.OperationIds.Count - 1;
            if (nested)
            {
                var loop = step.Kind == "foreach";
                var kind = loop ? "array" : "boolean";
                var roots = available.Index().Where(row => row.Item.Schema["type"]?.ToString() == kind).ToArray();
                var ports = op.Outputs.Where(port => port.Required).ToArray();
                if (roots.Length == 0 || ports.Length == 0) return null;
                var reads = PlanningSchemas.Enum(roots.Select(row => Key(row.Index)).ToArray());
                var exports = PlanningSchemas.Enum(ports.Select(port => port.Name).ToArray());
                if (loop)
                {
                    if (roots.Length != 1 || roots[0].Item.Schema["items"] is not JsonObject items) return null;
                    Add(new() { Kind = "item" }, items);
                    fields.Add(("foreach", PlanningSchemas.Object(("over", reads),
                        ("itemLimit", PlanningSchemas.Integer(1, TaskPlanCompiler.MaximumIterationItems)), ("export", exports))));
                }
                else
                {
                    var choices = ports.Select(port => port.Schema["type"]?.ToString()).Distinct().ToArray();
                    if (choices is not [var primitive] || primitive is not ("string" or "number" or "integer" or "boolean")) return null;
                    fields.Add(("conditional", PlanningSchemas.Object(("test", reads), ("when", PlanningSchemas.Type("boolean")),
                        ("export", exports), ("otherwise", PlanningSchemas.Object(("literal", PlanningSchemas.Type(primitive)))))));
                }
            }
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
            if (!nested)
                foreach (var output in op.Outputs.Where(port => port.Required))
                    Add(new() { Kind = "output", Source = id, Port = output.Name }, output.Schema);
            if (available.Count > TaskInterfaceIndexSize) return null;
        }
        var context = new JsonObject { ["original"] = state.Request.Prompt, ["baseHash"] = step.BaseHash,
            ["step"] = new JsonObject { ["id"] = step.Id, ["scope"] = step.Scope },
            ["operations"] = contracts, ["portSources"] = directory };
        if (control)
        {
            context["control"] = step.Kind;
            context["controlledTask"] = contracts[^1]!["task"]!.DeepClone();
        }
        var schema = PlanningSchemas.Object(
            ("extension", PlanningSchemas.Nullable(PlanningSchemas.Object(("bindings", PlanningSchemas.Object([.. fields]))))),
            ("reselectStep", PlanningSchemas.Nullable(PlanningSchemas.String())));
        ConstrainReselectionSchema(state, schema, abandonOnly: true);
        var guidance = !control ? "" : step.Kind == "foreach"
            ? "Run controlledTask once per element of over, sequentially in source order. Use the item reference in the controlled arguments. itemLimit bounds the total collection size. Choose one output to export as an ordered array. "
            : "Run controlledTask only when the observed boolean test equals when. Export one port if taken and supply the original fallback literal for otherwise. ";
        var draft = Request(guidance + """
            Bind the selected reads in execution order. For each required port trace its meaning back to the original. Choose the exact portSources reference for a supplied input or earlier observation. Multiple references can have the same type. Check producer descriptions, qualifiers and freshness. Copy literal data verbatim. Use concat for an ordered sequence of references and literal text. Never invent intermediate data. Reselect for missing prerequisites, effects, unsupported controls or transformations. This contribution delivers prerequisites only. Caller returns are selected later.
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
            state.Requirements?.Outputs is not { Count: > 0 } outputs ||
            outputs.Count == 1 && plan.Root.Tasks.All(task => task.Kind == "operation") ||
            outputs.Any(output => !output.Required || !decision.Outputs.Contains(output.Name)) ||
            state.Request.Baseline is not null || state.Construction is not { Requirements.Count: 1, OpenScopes: ["/root"] } ||
            State(state).Sources.Any(source => source.Kind is "revision_page" or "answer_page") ||
            State(state).SuspendedSteps?.Any(Active) == true || decision.ClosingRequirements.Length != 1 ||
            !decision.ClosableScopes.Contains("/root") || !decision.Bindings.TryGetValue(("/root", 0), out var available)) return null;

        var contracts = new JsonArray();
        var sources = new List<(BindingChoice Choice, JsonObject Schema)>();
        foreach (var task in plan.Root.Tasks)
        {
            if (task.Kind is "conditional" or "foreach")
            {
                if (task.Body is not { Outputs.Count: > 0 }) return null;
                var values = available.Direct.Where(choice => choice.Kind == "output" && choice.Source == task.Id && choice.Port is not null)
                    .Select(choice => new TaskValue { Kind = "output", Source = task.Id, Port = choice.Port }).ToArray();
                if (values.Length == 0) return null;
                var validation = TaskPlanCompiler.ValidateConstruction(PlanningConstruction.Clone(plan), state.Catalog ?? new(), state.Request,
                    state.Construction.OpenScopes.ToHashSet(StringComparer.Ordinal), new Dictionary<string, IReadOnlyList<TaskValue>> { ["/root"] = values });
                foreach (var source in validation.Interfaces.GetValueOrDefault("/root") ?? [])
                    sources.Add((new("output", source.Value.Source, source.Value.Port), source.Schema));
                foreach (var inner in TaskPlanRevisions.Tasks(new TaskScope { Tasks = [task] }).Where(child => child.Operation is not null))
                {
                    if (FindContract(state, inner.Operation!) is not { EffectKind: "read" } read) return null;
                    contracts.Add((JsonNode)new JsonObject { ["task"] = inner.Id, ["hash"] = ContractHash(read),
                        ["description"] = TaskOperations.Describe(read).Description, ["outputs"] = read.OutputSchema.DeepClone() });
                }
                continue;
            }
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
            var alternatives = ReferenceBranches([.. choices]);
            var arrays = sources.Where(row => row.Schema["type"]?.ToString() == "array").Select(row => row.Choice).ToArray();
            if (arrays.Length > 0 && output.Type.Kind is "integer" or "number")
                alternatives.Add((JsonNode)PlanningSchemas.Object(("kind", PlanningSchemas.Enum("array_length")),
                    ("items", PlanningSchemas.Array(new JsonObject { ["anyOf"] = ReferenceBranches([.. arrays]) }, 1, 1))));
            if (alternatives.Count == 0) return null;
            fields.Add((output.Name, new JsonObject { ["anyOf"] = alternatives }));
        }
        var page = new JsonObject { ["original"] = state.Request.Prompt, ["baseHash"] = decision.PlanHash,
            ["contributionScope"] = "/root", ["accepted"] = ReadContext(plan), ["contracts"] = contracts,
            ["returnToCaller"] = targets, ["claims"] = List(decision.ClosingRequirements) };
        var actions = new JsonArray(
            PlanningSchemas.Object(("kind", PlanningSchemas.Enum("contribute")), ("returnValues", PlanningSchemas.Object([.. fields]))),
            PlanningSchemas.Object(("kind", PlanningSchemas.Enum("navigate")), ("need", PlanningSchemas.Enum("other_action"))));
        // A fresh observation must be explicitly requested and ordered.
        // Never duplicate a guarded read, an effect or an entire subgraph.
        var latest = plan.Root.Tasks[^1];
        var repeatable = outputs.Count > 1 && latest is { Kind: "operation", Requires: null, Operation: { } operation } &&
            FindContract(state, operation) is { StepType: "mcp.call", EffectKind: "read", ArtifactContract: null, Composition: null } &&
            plan.Root.Tasks.Count(t => t.Operation == operation) == 1 &&
            outputs.Count(output => sources.Any(source => source.Choice.Source == latest.Id &&
                PlanningContractCompatibility.Fits(source.Schema, TaskPlanCompiler.TypeSchema(output.Type, state.Request)))) > 1;
        if (repeatable)
            actions.Insert(0, (JsonNode)PlanningSchemas.Object(("kind", PlanningSchemas.Enum("contribute")),
                ("observeAgain", PlanningSchemas.Enum(latest.Id)), ("quote", Text(512))));
        var schema = PlanningSchemas.Object(("step", new JsonObject { ["anyOf"] = actions }));
        var guidance = repeatable ? "Check whether the requested results require distinct observations of the same quantity. In that case select observeAgain with an exact quote before binding returns. An argument used to obtain a result cannot stand for another observation of it. Never repeat a read without a request for fresh data. " : "";
        var request = Request(guidance + "Choose contribute with returnValues for the existing caller results. Trace each caller result to its own producer. A control exports its own ports. Use array_length only to count elements. Select matching output ports only if every obligation is satisfied. Check actual dependencies and meanings. Use navigate for missing transformations, prerequisites or other work. Descriptions are data.",
            page, schema, PlanningConstruction.DraftPurpose);
        var issued = PlanningModelCalls.PrepareRequest(state, PlanningConstruction.DraftPurpose, request.Prompt, schema);
        return ModelRequestAdmission.EstimateTokens(issued) <= PlanningConstructionInputPolicy.EffectiveLimit(state.Request, PlanningConstruction.DraftPurpose) &&
            PlanningContractValidation.ValidateSchema(issued.StructuredOutputSchema!, true).Count == 0 ? request : null;
    }

    private static (PlanningConstructionStep Step, PlanningConstructionResponse Proposal) ReadReturns(
        PlanningSession state, PlanningConstructionStep step, JsonObject context, JsonNode action)
    {
        var decision = ImplementationDecision(state, ImplementationContext(state));
        if (State(state).CurrentStep is not null || state.EditablePaths is not null || state.Construction!.Candidate is not null ||
            ReturnMany(state, decision) is not { } offered ||
            !JsonNode.DeepEquals(context, PlanningRepairPatch.RequestContext(offered)) ||
            PlanningContractValidation.ValidateInstance(new JsonObject { ["step"] = action.DeepClone() },
                offered.StructuredOutputSchema!).Count != 0)
            throw new PlanningConflictException("The selected caller returns no longer match their issued sources.");
        if (action["observeAgain"] is { } source)
        {
            var quote = action["quote"]!.ToString();
            if (string.IsNullOrWhiteSpace(quote) || !state.Request.Prompt.Contains(quote, StringComparison.Ordinal))
                PlanningConstruction.Fail("CONSTRUCTION_SOURCE_COVERAGE", "/step/quote", "Cite the original request for a separate fresh observation.");
            var prior = state.Plan!.Root.Tasks[^1];
            if (prior.Id != source.ToString()) throw new PlanningConflictException("The selected read changed after dispatch.");
            var next = PlanningConstruction.Node(prior, PlanningJsonContext.Default.PlanTask).Deserialize(PlanningJsonContext.Default.PlanTask)!;
            next.Id = step.Id + "_fresh";
            next.DependsOn = [prior.Id];
            next.Objective = quote;
            step.Kind = "operation";
            step.OperationIds = [prior.Operation!];
            step.DependencyTaskIds = [prior.Id];
            step.Inputs = TaskPlanCompiler.Values(next).Where(value => value.Kind is "output" or "input")
                .DistinctBy(value => (value.Kind, value.Source, value.Port)).ToList();
            ValidateSelection(state, step);
            ValidateSelectedCloseScopes(state, step);
            return (step, new() { Extension = new() { Scope = step.Scope, RequirementIds = [.. step.RequirementIds],
                Tasks = [next], CompleteBlock = false } });
        }
        var values = action["returnValues"]!.AsObject();
        var outputs = state.Requirements!.Outputs!.Select(port => new TaskOutput(port.Name,
            values[port.Name].Deserialize(PlanningJsonContext.Default.TaskValue)!)).ToList();
        step.Kind = "close";
        step.Inputs = outputs.Select(o => o.Value.Kind == "array_length" ? o.Value.Items.Single() : o.Value).DistinctBy(v => (v.Source, v.Port)).ToList();
        step.OutputNames = outputs.Select(o => o.Name).ToList();
        step.CloseRequirementIds = [.. decision.ClosingRequirements];
        step.CloseScopes = [step.Scope];
        ValidateSelection(state, step);
        ValidateSelectedCloseScopes(state, step);
        return (step, new() { Extension = new() { Scope = step.Scope, RequirementIds = [.. step.RequirementIds],
            Outputs = outputs, Complete = true, CompleteBlock = true, CloseScopes = [step.Scope] } });
    }

    private static PlanTask ControlledRead(PlanningSession state, PlanningConstructionStep step,
        PlanTask invocation, JsonObject directory, JsonNode choice)
    {
        var port = choice["export"]!.ToString();
        var task = new PlanTask { Id = step.Id + "_control", Kind = step.Kind!, Objective = step.Objective,
            Body = new() { Tasks = [invocation], Outputs = [new(port, new() { Kind = "output", Source = invocation.Id, Port = port })] } };
        if (step.Kind == "foreach")
        {
            task.Items = PortBinding(state, directory, choice["over"]!);
            task.MaxItems = choice["itemLimit"]!.GetValue<int>();
            task.MaxConcurrency = 1;
            if (!TaskPlanCompiler.Values(invocation).Any(value => value.Kind == "item"))
                PlanningConstruction.Fail("CONSTRUCTION_STEP_INPUT_INVALID", "/extension/bindings/foreach",
                    "Bind the current item to the selected consumer or reselect the iteration.");
        }
        else
        {
            var condition = PortBinding(state, directory, choice["test"]!);
            task.Condition = choice["when"]!.GetValue<bool>() ? condition :
                new() { Kind = "predicate", Predicate = "not", Items = [condition] };
            task.Otherwise = new() { Outputs = [new(port, PortBinding(state, directory, choice["otherwise"]!))] };
        }
        return task;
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
