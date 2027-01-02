using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningConstruction
{
    internal static LLMRequest DraftRequest(PlanningSession state, bool repair)
    {
        if (repair && state.Construction!.Candidate is not null && PlanningCompactConstruction.CurrentBlock(state) is { } block &&
            PlanningCompactConstruction.RecordedContribution(state, block, PlanningConstructionInputPolicy.EffectiveLimit(state.Request, "replan")) is { } focused)
            return focused;
        if (!repair && PlanningCompactConstruction.LinkedDraft(state) is { } linked) return linked;
        if (!repair && PlanningCompactConstruction.PortDraft(state) is { } ports) return ports;
        var context = PlanningCompactConstruction.Context(state);
        PlanningCompactConstruction.ShareBlockIntent(context, context["block"]);
        var schema = PlanningCompactConstruction.DraftSchema(state, out var controlGuidance);
        PlanningCompactConstruction.ConstrainDraftEvidence(state, context, schema);
        var original = !repair && OfferOriginalSubtree(state, context, schema);
        if (original)
            controlGuidance += "\nCompare rollbackReason with the selected original subtree. reuseOriginal restores its behavior exactly. Use it alone when appropriate. If a protected change needs permission, explain its business effect and request only that permission. Keep technical edit paths internal. Preserve a single implementation of each required effect.";
        var prefix = "step_" + state.Construction!.Checkpoints.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + "_";
        if (state.Plan is { } accepted)
        {
            var occupied = TaskPlanCompiler.Declarations(accepted).Select(declaration => declaration.Id).ToArray();
            while (occupied.Any(id => id.StartsWith(prefix, StringComparison.Ordinal))) prefix += "_";
        }
        var instructions = PlanningCompactConstruction.DraftGuidance(state) + controlGuidance +
            $"\nUse the available prefix {prefix} for distinct new task, group and choice IDs, including nested declarations. Keep existing IDs in references to accepted work." + (repair
            ? "\nFor a replacement extension, preserve its target scope and accepted requirements; the accepted TaskPlan is immutable."
            : "");
        var identity = $" Use the available prefix {prefix} for distinct new task, group and choice IDs. Keep existing IDs in references to accepted work.";
        var reuse = (original ? "Use reuseOriginal alone to restore the selected subtree exactly. Preserve accepted dependencies. " : "");
        var concise = reuse + "Work backward from the next requested result. Draft its consumer with required producers and cleanup. Attach field selection and its checks to the consuming task. Bind the declared fields needed for its decision. Preserve original goals, literals, guards and order. " +
            "Check observations before effects and preserve the observed reason in otherwise. Bind exact ports. Request missing evidence alone. " +
            "Step-specific expectedOutputs are provisional. Selected operationIds belong to this cursor across its continued fragments. Use a subset now and cover all selections when completeBlock is true. " +
            "Use continueInScope:null to finish. Null finishes only this implementation cursor. completeBlock:true claims all block results and criteria. Keep completeBlock:false while partial. " +
            "Close children first. Claim complete:true only with all obligations and returns. " +
            PlanningCompactConstruction.RecursiveTaskBudgetGuidance(state) + identity;
        var minimum = reuse + "Preserve goals, literals, order, guards, bindings and cleanup. Request evidence alone. " +
            "Check before effects and preserve the observed reason in otherwise. " +
            $"Finish via continueInScope:null. Complete only with all returns. Use the available prefix {prefix} for new IDs.";
        return PlanningCompactConstruction.Request(state, instructions, context, schema,
            state.Phase == PlanningPhase.Replanning ? "replan" : DraftPurpose, concise: concise, minimum: minimum);
    }

    // Only declarations from the validated wire response are visited.
    // Previously issued declarations keep their explicit output for validation.
    internal static void RestoreTaskDeclarations(JsonObject scope)
    {
        foreach (var owner in (scope["boundaryTransitions"] as JsonArray ?? []).OfType<JsonObject>().Prepend(scope))
            foreach (var output in (owner["outputs"] as JsonArray ?? []).OfType<JsonObject>())
                PlanningConditionGroups.NormalizeField(output, "value");
        foreach (var group in (scope["groups"] as JsonArray ?? []).OfType<JsonObject>())
            if (group["body"] is JsonObject groupBody) RestoreTaskDeclarations(groupBody);
        foreach (var task in (scope["tasks"] as JsonArray ?? []).Concat(scope["always"] as JsonArray ?? []).OfType<JsonObject>())
        {
            PlanningConditionGroups.NormalizeField(task, "requires");
            PlanningConditionGroups.NormalizeField(task, "condition");
            if (task["kind"]?.ToString() == "foreach" && task["itemLimit"] is { } limit)
            {
                if (task.ContainsKey("maxItems")) throw new PlanningConflictException("The loop contains two iteration limits.");
                task.Remove("itemLimit");
                task["maxItems"] = limit;
            }
            if (task["kind"]?.ToString() == "transform" && task["mode"]?.ToString() == "extract" &&
                task["each"] is JsonObject each && !each.ContainsKey("output") &&
                task["resultType"]?["fields"] is JsonArray { Count: 1 } fields && fields[0]?["name"] is JsonValue name)
                each["output"] = name.DeepClone();
            if (task["body"] is JsonObject body) RestoreTaskDeclarations(body);
            if (task["otherwise"] is JsonObject otherwise) RestoreTaskDeclarations(otherwise);
            foreach (var branch in (task["branches"] as JsonArray ?? []).OfType<JsonObject>()) RestoreTaskDeclarations(branch);
        }
    }

    internal static JsonNode NormalizeDraftResponse(PlanningSession state, JsonNode response, LLMRequest issuedRequest)
    {
        var normalized = response.DeepClone();
        var issuedSchema = issuedRequest.StructuredOutputSchema!.AsObject();
        var properties = issuedSchema["properties"]!.AsObject();
        if (properties.ContainsKey("baseHash")) return normalized;
        var construction = state.Construction!;
        var step = construction.Compact?.CurrentStep;
        var contextStart = issuedRequest.Prompt.LastIndexOf("\n{", StringComparison.Ordinal);
        var issuedContext = contextStart < 0 ? null : JsonNode.Parse(issuedRequest.Prompt[(contextStart + 1)..]) as JsonObject;
        var issuedStep = issuedContext?["step"] as JsonObject;
        var issuedScope = issuedStep?["scope"]?.ToString();
        // The request hash binds the exact issued context. Recovery must match
        // its baseline, step and scope, rather than trusting mutable step state.
        if (step is null || construction.IssuedBaseHash is not { } baseline ||
            baseline != Hash(state.Plan) || step.BaseHash != baseline || issuedContext?["baseHash"]?.ToString() != baseline ||
            issuedStep?["id"]?.ToString() != step.Id || issuedScope != step.Scope)
            throw new PlanningConflictException("The issued draft's retained step or baseline changed.");
        if (normalized.AsObject().ContainsKey("baseHash"))
            throw new PlanningConflictException("The response supplied a host-owned draft baseline.");
        normalized["baseHash"] = baseline;
        if (issuedContext?["rejectedCandidate"] is JsonValue rejected && normalized["extension"] is JsonObject arithmetic)
        {
            if (construction.Candidate is not { AuthorizedPaths: null } candidate || rejected.ToString() != candidate.Hash ||
                Hash(candidate.Plan) != candidate.Hash || state.EditablePaths is not null)
                throw new PlanningConflictException("The rejected recorded fragment changed.");
            normalized["extension"] = PlanningCompactConstruction.ExpandRecordedContribution(state, step, arithmetic,
                issuedContext)["extension"]!.DeepClone();
            return normalized;
        }
        if (normalized["extension"] is JsonObject extension && ObjectShape(properties["extension"]) is { } shape &&
            !shape["properties"]!.AsObject().ContainsKey("scope"))
        {
            if (extension.ContainsKey("scope"))
                throw new PlanningConflictException("The response supplied a host-owned draft scope.");
            if (shape["properties"]!["bindings"] is not null)
            {
                normalized["extension"] = PlanningCompactConstruction.ExpandBindings(state, step, issuedContext!, extension["bindings"]!.AsObject());
                return normalized;
            }
            if (shape["properties"]!["arguments"] is not null)
            {
                if (construction.Candidate is not null ||
                    step is not { Kind: "operation", OperationIds: [var operation] } ||
                    !JsonNode.DeepEquals(issuedContext?["orderedAfter"], step.DependencyTaskIds.Count == 0 ? null :
                        new JsonArray(step.DependencyTaskIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray())) ||
                    issuedContext?["operations"] is not JsonArray { Count: 1 } contracts || contracts[0] is not JsonObject contract ||
                    !PlanningCompactConstruction.MatchesIssuedOperation(state, operation, contract))
                    throw new PlanningConflictException("The selected operation changed after issuing the argument contract.");
                if (issuedContext["observedArgument"] is JsonObject observed)
                {
                    var value = extension["arguments"]?[0]?["value"];
                    if (step.Inputs is not [var source] || !JsonNode.DeepEquals(observed,
                        PlanningJsonTransport.TaskPlanPart(Node(source, PlanningJsonContext.Default.TaskValue))))
                        throw new PlanningConflictException("The selected producer changed after the argument was issued.");
                    // The producer and consumer were issued together. A stable
                    // task ID and output type cannot attest a changed contract.
                    var producers = (issuedContext["interfaces"] as JsonArray ?? [])
                        .SelectMany(row => row?["producers"] as JsonArray ?? [])
                        .Where(row => row?["id"]?.ToString() == source.Source).ToArray();
                    if (producers is not [JsonObject producer] || producer["contract"] is not JsonObject original ||
                        state.Plan?.Root.Tasks.Find(task => task.Id == source.Source)?.Operation is not { } producerId ||
                        !PlanningCompactConstruction.MatchesIssuedOperation(state, producerId, original))
                        throw new PlanningConflictException("The selected producer contract changed after the argument was issued.");
                    // Pending decisions may still carry the original affix pair.
                    if (value is JsonObject parts && parts.ContainsKey("prefix") && parts.ContainsKey("suffix"))
                    {
                        var items = new JsonArray();
                        void Literal(JsonNode? text)
                        {
                            if (text is not null) items.Add((JsonNode)new JsonObject { ["kind"] = "string", ["text"] = text.DeepClone() });
                        }
                        Literal(parts["prefix"]);
                        items.Add(observed.DeepClone());
                        Literal(parts["suffix"]);
                        value = items;
                    }
                    if (value is JsonArray ordered)
                    {
                        value = ordered.Count == 1 ? ordered[0]!.DeepClone() : new JsonObject
                            { ["kind"] = "string_operation", ["text"] = "concat", ["items"] = ordered.DeepClone() };
                        extension["arguments"]![0]!["value"] = value;
                    }
                    if (!JsonNode.DeepEquals(value, observed) &&
                        value?["items"]?.AsArray().Any(item => JsonNode.DeepEquals(item, observed)) != true)
                        Fail("CONSTRUCTION_STEP_INPUT_INVALID", "/extension/arguments", "Use the selected producer or reselect this invocation.");
                }
                normalized["extension"] = extension = new JsonObject
                {
                    ["tasks"] = new JsonArray(new JsonObject
                    {
                        ["id"] = step.Id, ["kind"] = "operation", ["operation"] = operation,
                        ["objective"] = extension["objective"]!.DeepClone(), ["inputs"] = extension["arguments"]!.DeepClone(),
                        ["dependsOn"] = issuedContext["orderedAfter"]?.DeepClone() ?? new JsonArray()
                    }),
                    ["requirementIds"] = new JsonArray(step.RequirementIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
                    ["completeBlock"] = false
                };
            }
            extension["scope"] = issuedScope;
        }
        if (normalized["extension"] is JsonObject contribution) RestoreTaskDeclarations(contribution);
        ExpandOriginalSubtree(state, normalized.AsObject(), issuedContext!, properties);
        return normalized;

        JsonObject? ObjectShape(JsonNode? node, int depth = 0)
        {
            if (depth > 32 || node is not JsonObject schema) return null;
            if (schema["$ref"]?.ToString() is { } reference)
                return reference.StartsWith("#/", StringComparison.Ordinal)
                    ? ObjectShape(PlanningSchemaReferences.Read(issuedSchema, reference[1..]), depth + 1) : null;
            if (schema["properties"] is JsonObject) return schema;
            return schema["anyOf"] is JsonArray alternatives
                ? alternatives.Select(item => ObjectShape(item, depth + 1)).FirstOrDefault(item => item is not null) : null;
        }
    }
}
