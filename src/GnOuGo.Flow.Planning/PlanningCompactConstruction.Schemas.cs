using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    internal const string ValueSemantics = "Bind typed results: field, object, array, array_length (count), at_index (zero-based), flatten, json, declared arithmetic, predicates, string_operation concat or uri_component. Match IDs across typed rows with predicates or keyed lookup. Objectives alone compute nothing.";
    internal const string RollbackSemantics = "Rollback reconstructs every invalidated task in its original scope, phase and order; it cannot discard accepted work. Preserve original objectives, effects, literal arguments, assertions, decisions and iteration limits. Preserve every original dependency in order. A normal task may also depend on a new same-scope value assertion or pure sequence/foreach assertions checking an original dependency. Changing condition or requires needs an explicit scoped revision. Use the supplied original declarations and retrieve any missing ones.";
    internal const string RecursiveTaskBudgetSemantics = "maxTasksPerDraft is one total for all new tasks in this fragment. Count control tasks and every task in tasks and always, including nested body, otherwise, branches and group bodies. Array maxItems do not grant separate allowances.";

    internal static string RecursiveTaskBudgetGuidance(PlanningSession state) => PlanningTokenThresholds.OptimizationAdvisory(state.Request)
        ? "maxTasksPerDraft is an advisory target for the whole recursive contribution, including nested bodies and cleanup. Retain coherent behavior intact; exceeding the target produces a host warning and never permits truncation. Contract cardinalities and runtime resource limits still apply."
        : RecursiveTaskBudgetSemantics;

    internal static (bool CloseScope, bool Complete) ClosurePresentation(PlanningSession state, PlanningConstructionStep? selected = null,
        TaskPlanSymbols? symbols = null)
    {
        var construction = state.Construction!;
        var compact = State(state);
        var step = selected ?? compact.CurrentStep!;
        symbols ??= new TaskPlanSymbols(state.Plan ?? new TaskPlan());
        var open = construction.OpenScopes;
        // Scope addresses are global task identities, not hierarchical paths.
        var hasOpenChild = open.Any(path =>
        {
            for (var parent = symbols.FindScope(path)?.Parent; parent is not null; parent = parent.Parent)
                if (parent.Path == step.Scope) return true;
            return false;
        });
        var canClose = !hasOpenChild;
        var canComplete = canClose && open.All(path => path == step.Scope) &&
            !compact.Sources.Any(s => s.Kind is "page" or "answer_page" or "revision_page" && !s.Indexed) &&
            construction.Requirements.All(r => step.CloseRequirementIds.Contains(r.Id, StringComparer.Ordinal) ||
                RequirementCompletionClaimed(state, r.Id));
        // This narrows new presentations only. Existing semantic validation still
        // owns returned candidates, including responses to earlier issued schemas.
        return (canClose && (step.Scope != "/root" || canComplete), canComplete);
    }

    internal static JsonObject DraftSchema(PlanningSession state) => DraftSchema(state, out _);

    internal static JsonObject DraftSchema(PlanningSession state, out string controlGuidance, bool direct = false, bool bindingOnly = false, bool operationsOnly = false) =>
        DraftSchema(state, out controlGuidance, out _, direct, bindingOnly, operationsOnly);

    private static JsonObject DraftSchema(PlanningSession state, out string controlGuidance, out bool argumentsOnly,
        bool direct = false, bool bindingOnly = false, bool operationsOnly = false)
    {
        var step = state.Construction!.Compact!.CurrentStep!;
        var kind = step.Kind ?? throw new PlanningConflictException("Bind the immediate step implementation before issuing TaskPlan grammar.");
        var definitions = PlanningSchemas.ConstructionDefinitions(state);
        var tasks = definitions["task"]!["anyOf"]!.AsArray();
        var kinds = BusinessFragmentKinds(state, out var controlExports, out var sequenceGuardSources);
        var semantics = direct ? null : DraftSemantics(state, step, kinds, controlExports, sequenceGuardSources);
        // The contribution chooses its anchor by declaring it. The resulting
        // concrete step still goes through ordinary anchor validation.
        if (direct && (!bindingOnly || !operationsOnly && step.OperationIds.Count == 1)) kinds.UnionWith(NestedControlKinds);

        // The narrow page belongs to an already bound cursor. Operations,
        // exports, ordinary bindings, calls and cleanup retain their contracts.
        // A different control or calculation can still be selected explicitly.
        var focused = bindingOnly && !direct && PlanningSessionCreation.CompactWire(state);
        // A single invocation consumes literals, caller inputs and selected
        // producer ports. Keep composition and cleanup available via reselection.
        var invocation = focused && state.Construction.Candidate is null &&
            (state.Plan is null || TaskPlanCompiler.Declarations(state.Plan).All(item => item.Id != step.Id)) &&
            step.Inputs.All(input => input.Kind is "input" or "output") &&
            state.Construction.Compact!.RejectedSteps.Count == 0 && state.Construction.RebuildTasks.Count == 0 &&
            step is { Scope: "/root", Kind: "operation", OperationIds.Count: 1, GroupId: null } &&
            step.DependencyTaskIds.All(id => state.Plan?.Root.Tasks.Any(t => t.Id == id) == true) &&
            SelectedContracts(state).Single().ArtifactContract is null or { Consumes.Count: 0, Locations: null } &&
            EligibleContinuationAssociations(state).Length == 0 && CanReselectInitialDraft(state);
        if (bindingOnly && !invocation)
        {
            // A smaller self-contained fragment still uses the shared typed
            // values, exact operation arguments and nested Boolean grammar.
            // Exclude computation branches before constructing port bindings.
            if (focused)
                kinds.RemoveWhere(item => item != kind && item is not ("operation" or "value" or "call"));
            if (operationsOnly) kinds.IntersectWith(direct && state.Construction.Checkpoints.Count == 0 ? ["operation", "value"] : ["operation"]);
            else if (kind != "transform" && !(kind == "sequence" && state.Construction.Checkpoints.Count == 0 && step.OperationIds.Count == 0)) kinds.Remove("transform");
            foreach (var domain in new[] { "value", "guard" })
                if (definitions[domain]?["anyOf"] is JsonArray values)
                    for (var index = values.Count - 1; index >= 0; index--)
                    {
                        var tag = values[index]?["properties"]?["kind"]?["enum"]?[0]?.ToString();
                        // Neither a new caller input nor an iteration variable can
                        // be introduced by a root binding. Nested controls retain
                        // the full lexical grammar for their child scopes.
                        if (focused && step.Scope == "/root" && !kinds.Overlaps(NestedControlKinds) &&
                            (tag == "item" || tag == "input" && state.Requirements?.Inputs is not { Count: > 0 }))
                        {
                            values.RemoveAt(index);
                            continue;
                        }
                        if (operationsOnly ? tag is not ("input" or "output") :
                            tag is "lookup" or "string_operation" or "array_length" or "at_index" || tag == "arithmetic" && kind is "operation" or "transform")
                            values.RemoveAt(index);
                    }
        }
        if (invocation)
        {
            kinds.Clear();
            var inputs = (state.Requirements!.Inputs ?? []).Select(input => input.Name).ToArray();
            var values = new JsonArray((JsonNode)PlanningSchemas.Ref("literal"));
            if (inputs.Length > 0) values.Add((JsonNode)PlanningSchemas.Object(
                ("kind", PlanningSchemas.Enum("input")), ("source", PlanningSchemas.Enum(inputs))));
            foreach (var group in step.Inputs.Where(input => input.Kind == "output" && input.Source is not null)
                .GroupBy(input => input.Port, StringComparer.Ordinal))
                values.Add((JsonNode)PlanningSchemas.Object(("kind", PlanningSchemas.Enum("output")),
                    ("source", PlanningSchemas.Enum(group.Select(input => input.Source!).Distinct(StringComparer.Ordinal).ToArray())),
                    ("port", group.Key is null ? PlanningSchemas.Type("null") : PlanningSchemas.Enum(group.Key))));
            // Reuse the same compiler-owned expression shapes when a port can
            // supply runtime values. Do not introduce arbitrary producer IDs.
            if (inputs.Length > 0 || step.Inputs.Count > 0)
                foreach (var shape in definitions["value"]!["anyOf"]!.AsArray())
                    if (shape?["properties"]?["kind"]?["enum"]?[0]?.ToString() is "string_operation" or "array_length")
                        values.Add(shape.DeepClone());
            definitions["value"] = new JsonObject { ["anyOf"] = values };
            definitions.Remove("binding");
        }
        foreach (var allowed in kinds.Where(allowed => allowed != "operation"))
            foreach (var shape in PlanningSchemas.TaskShapes(state, allowed, compactDraft: true)) tasks.Add(shape);
        if (step.OperationIds.Count > 0)
            foreach (var capability in SelectedContracts(state)) tasks.Add((JsonNode)OperationTask(capability));
        if (step.GroupId is not null)
            foreach (var task in tasks.Where(task => task?["properties"]?["kind"]?["enum"]?.AsArray().Any(value => value?.ToString() == "call") == true))
                task!["properties"]!["group"] = PlanningSchemas.Enum(step.GroupId);

        var maximum = PlanningOptimizationThresholds.Maximum(state, state.Construction.Limits.MaxTasksPerDraft);
        var nestedTask = "task";
        if (!focused && !operationsOnly && SupportsBusinessFragment(kind) && NestedControlKinds.Except(kinds, StringComparer.Ordinal).ToArray() is { Length: > 0 } controls)
        {
            // Only descendants may compose different control kinds. Exact selected
            // operations/calls stay shared with the top-level anchor grammar.
            var nested = new JsonArray((JsonNode)PlanningSchemas.Ref("task"));
            foreach (var control in controls)
                foreach (var shape in PlanningSchemas.TaskShapes(state, control, compactDraft: true)) nested.Add(shape);
            definitions["nestedTask"] = new JsonObject { ["anyOf"] = nested };
            nestedTask = "nestedTask";
        }
        definitions[PlanningConditionGroups.Definition] = focused || operationsOnly ? PlanningSchemas.Ref("guard") : PlanningConditionGroups.WithGroups(definitions["guard"]!);
        // The ordinary output grammar also describes object members and call
        // arguments. Keep group syntax specific to exported scope values.
        definitions["exportValue"] = focused || operationsOnly ? PlanningSchemas.Ref("value") : PlanningConditionGroups.WithGroups(definitions["value"]!);
        definitions["scopeOutput"] = PlanningSchemas.Object(("name", PlanningSchemas.String()), ("value", PlanningSchemas.Ref("exportValue")));
        foreach (var task in tasks.Concat(definitions["nestedTask"]?["anyOf"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (task["properties"] is not JsonObject fields) continue;
            fields["requires"] = PlanningSchemas.Nullable(PlanningSchemas.Ref(PlanningConditionGroups.Definition));
            if (fields.ContainsKey("condition")) fields["condition"] = PlanningSchemas.Ref(PlanningConditionGroups.Definition);
        }
        // A focused sequence already supplies the ordered scope. Offer its
        // executable children directly. A further control can be selected in
        // the open body on continuation. Full drafts retain recursive scopes.
        const string sequenceGuidance = "Put executable work directly in the sequence body. Continue in that body for a further control.";
        var sequenceBody = focused && kind == "sequence" && kinds.Contains("sequence") && kinds.Contains("value");
        if (sequenceBody)
        {
            var children = tasks.Where(task => task?["properties"]?["kind"]?["enum"]?[0]?.ToString() != "sequence")
                .Select(task => task!.DeepClone()).ToArray();
            definitions["sequenceChild"] = children.Length == 1 ? children[0] : new JsonObject { ["anyOf"] = new JsonArray(children) };
            nestedTask = "sequenceChild";
        }
        // Related technical work shares one bounded recursive TaskPlan fragment.
        // Apply counts descendants, so nesting cannot evade the task allowance.
        definitions["scope"] = PlanningSchemas.Object(("tasks", PlanningSchemas.Array(PlanningSchemas.Ref(nestedTask), 0, maximum)),
            ("outputs", PlanningSchemas.Array(PlanningSchemas.Ref("scopeOutput"), 0, maximum)),
            ("always", PlanningSchemas.Array(PlanningSchemas.Ref(nestedTask), 0, maximum)));
        var taskArray = tasks.Count == 0 ? EmptyArray() : PlanningSchemas.Array(PlanningSchemas.Ref("task"), 0, maximum);
        var symbols = new TaskPlanSymbols(state.Plan ?? new());
        var boundPublicOutputs = state.Plan?.Root.Outputs.Select(output => output.Name).ToHashSet(StringComparer.Ordinal) ?? [];
        var outputs = ScopeOutputs(step.Scope);
        JsonObject ScopeOutputs(string path)
        {
            IEnumerable<string> names;
            if (path == "/root")
                names = step.OutputNames.Except(boundPublicOutputs);
            else if (symbols.FindScope(path) is { Owner: { Kind: "conditional" } owner } scope &&
                symbols.FindScope("/tasks/" + owner.Id + (scope.Source == owner.Body ? "/otherwise" : "/body")) is { } sibling &&
                !state.Construction.OpenScopes.Contains(sibling.Path, StringComparer.Ordinal))
                names = sibling.Source.Outputs.Select(output => output.Name).Except(scope.Source.Outputs.Select(output => output.Name));
            else
                return PlanningSchemas.Array(PlanningSchemas.Ref("scopeOutput"), 0, maximum);
            var unbound = names.ToArray();
            return unbound.Length == 0 ? EmptyArray() : PlanningSchemas.Array(PlanningSchemas.Object(
                ("name", PlanningSchemas.Enum(unbound)), ("value", PlanningSchemas.Ref("exportValue"))), 0, maximum);
        }
        var closure = ClosurePresentation(state, symbols: symbols);
        var childTaskLists = NestedControlKinds.Where(kinds.Contains).Select(kind => kind switch
        {
            "parallel" => "parallel.branches[].tasks",
            "conditional" => "conditional.body.tasks and conditional.otherwise.tasks",
            _ => kind + ".body.tasks"
        }).ToList();
        if (step.Kind == "group" && !BlockAnchorConstructed(state)) childTaskLists.Add("groups[].body.tasks");
        var createsScopes = childTaskLists.Count > 0;
        controlGuidance = sequenceBody
            ? "\n" + sequenceGuidance
            : createsScopes ? "\nChild task lists available here (" + string.Join(", ", childTaskLists) + ") accept recursive " +
                string.Join(", ", NestedControlKinds) + (step.OperationIds.Count > 0 ? " and selected operation tasks." : " tasks.") +
                FormattableString.Invariant($" Set foreach.itemLimit (1..{TaskPlanCompiler.MaximumIterationItems}) beside items and body on each loop, including inner loops. When a producer enumerates the remaining arguments, iterate that ordered collection once. Guard a nullable collection on the loop and put each item's checks beside its consumer. A fixed chain of conditionals cannot cover an unknown runtime count.")
            : "";
        if (createsScopes)
            controlGuidance += " Include executable work or a bound output when opening a control or group. A fragment containing only empty bodies requires an existing evidence-linked unresolved prerequisite. Moving continueInScope into a body does not supply that prerequisite.";
        if (closure.Complete && step.Scope == "/root" && step.Kind != "close" &&
            state.Plan is null && state.Requirements?.Outcomes.Count == 1)
            controlGuidance += "\nIf this draft fulfills every original obligation and exports the public results, request global review here with closeScopes:[\"/root\"], completeBlock:true and complete:true.";
        if (kinds.Contains("value"))
            controlGuidance += "\nA flatten value concatenates one array of arrays in order. To prepend an item to a source array, supply a singleton array containing that item followed by the bound source array inside the outer array. This preserves an array-valued item as one element.";
        if (kinds.Contains("conditional") && step.OperationIds.Count > 0)
            controlGuidance += " A selected operation can run in just one branch. The other branch can return an existing value. An agent's verification applies when that agent runs.";
        var scopeChoices = new JsonArray();
        if (closure.CloseScope) scopeChoices.Add((JsonNode)PlanningSchemas.Enum(step.Scope));
        if (createsScopes)
        {
            var childScope = Text(state, 192);
            childScope["pattern"] = "^/(tasks|groups)/";
            scopeChoices.Add((JsonNode)childScope);
        }
        var closeScopes = scopeChoices.Count == 0 ? EmptyArray() : PlanningSchemas.Array(scopeChoices.Count == 1
            ? scopeChoices[0]!.DeepClone().AsObject() : new JsonObject { ["anyOf"] = scopeChoices }, 0, createsScopes ? null : 1);
        var completion = PlanningSchemas.Type("boolean");
        if (!closure.Complete) completion["enum"] = new JsonArray(false);
        var extension = PlanningSchemas.Object(("scope", PlanningSchemas.Enum(step.Scope)),
            ("tasks", taskArray), ("always", taskArray.DeepClone().AsObject()), ("outputs", outputs),
            ("groups", step.Kind == "group" && !BlockAnchorConstructed(state) ? PlanningSchemas.Array(PlanningSchemas.Ref("group"), 0, 1) : EmptyArray()),
            ("choices", step.Kind == "choice" ? PlanningSchemas.Array(PlanningSchemas.Ref("choice"), 0, 1) : EmptyArray()),
            ("closeScopes", closeScopes),
            ("requirementIds", step.RequirementIds.Count == 0 ? EmptyArray() :
                PlanningSchemas.Array(PlanningSchemas.Enum(step.RequirementIds.ToArray()), 0, step.RequirementIds.Count)),
            ("complete", completion), ("completeBlock", PlanningSchemas.Type("boolean")));
        if (!operationsOnly && SupportsBusinessFragment(step.Kind))
        {
            var cursor = Text(state, 192);
            // A direct fragment selects only the operations it uses. Repeating the
            // root would pin that subset instead of reopening the block's choices.
            var directRoot = direct && step.Scope == "/root";
            cursor["pattern"] = "^/(" + (directRoot ? "" : "root|") + "tasks/[^/]+/(body|otherwise|branches/(0|[1-9][0-9]*))|groups/[^/]+/body)$";
            cursor["description"] = (directRoot ? "Use null for more root work, " : "Use /root, ") +
                "/tasks/<taskId>/body, /tasks/<taskId>/otherwise, /tasks/<taskId>/branches/<index>, or /groups/<groupId>/body for an owned open scope.";
            extension["properties"]!["continueInScope"] = PlanningSchemas.Nullable(cursor);
            extension["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("continueInScope"));
        }
        if (step.Kind == "close" && step.CloseScopes is { } selectedClosure)
        {
            extension["properties"]!["closeScopes"] = selectedClosure.Count == 0 ? EmptyArray() :
                PlanningSchemas.Array(PlanningSchemas.Enum(step.Scope), 1, 1);
            extension["properties"]!["complete"] = new JsonObject { ["type"] = "boolean", ["enum"] = new JsonArray(selectedClosure.Contains("/root", StringComparer.Ordinal)) };
        }
        var eligible = EligibleContinuationAssociations(state);
        {
            var association = PlanningSchemas.Object(("continuationId", PlanningSchemas.Enum(eligible.Select(item => item.Id).ToArray())),
                ("binding", PlanningSchemas.Ref("continuationBindingValue")));
            {
                association["properties"]!["dischargedContinuationIds"] = PlanningSchemas.Nullable(eligible.Length < 2 ? EmptyArray() :
                    PlanningSchemas.Array(PlanningSchemas.Enum(eligible.Skip(1).Select(item => item.Id).ToArray()), 0, PlanningOptimizationThresholds.Maximum(state, 3)));
                association["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("dischargedContinuationIds"));
            }
            extension["properties"]!["continuationBinding"] = eligible.Length > 0 ? PlanningSchemas.Nullable(association) : PlanningSchemas.Type("null");
            if (eligible.Length > 0)
                definitions["continuationBindingValue"] = new JsonObject { ["anyOf"] = new JsonArray(
                    PlanningSchemas.Object(("kind", PlanningSchemas.Enum("output")), ("source", Text(state, 96)),
                        ("port", PlanningSchemas.Nullable(Text(state, 96)))),
                    PlanningSchemas.Object(("kind", PlanningSchemas.Enum("present")), ("source", Text(state, 96))),
                    PlanningSchemas.Object(("kind", PlanningSchemas.Enum("field")), ("port", Text(state, 96)),
                        ("items", PlanningSchemas.Array(PlanningSchemas.Ref("continuationBindingValue"), 1, 1)))) };
            extension["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("continuationBinding"));
        }
        var hasBoundaryTransitions = false;
        {
            var unbound = (state.Requirements?.Outputs ?? []).Select(output => output.Name)
                .Where(name => !boundPublicOutputs.Contains(name)).ToArray();
            var boundaries = BoundaryTargets(state, step.Scope).Where(boundary => step.RequirementIds.Count > 0 &&
                // Selected closures are mandatory in this draft, so their
                // boundaries cannot remain open for a deferred action.
                (step.Kind != "close" || step.CloseScopes?.Contains(boundary, StringComparer.Ordinal) != true) &&
                (boundary != "/root" || unbound.Length > 0));
            var transitions = boundaries.Select(boundary => PlanningSchemas.Object(("scope", PlanningSchemas.Enum(boundary)),
                ("requirementIds", PlanningSchemas.Array(PlanningSchemas.Enum(step.RequirementIds.ToArray()), 1, step.RequirementIds.Count)),
                ("outputs", boundary == "/root"
                    ? PlanningSchemas.Array(PlanningSchemas.Object(("name", PlanningSchemas.Enum(unbound)),
                        ("value", PlanningSchemas.Ref("exportValue"))), 1, maximum)
                    : ScopeOutputs(boundary)),
                ("closeScope", boundary == "/root" ? new JsonObject { ["type"] = "boolean", ["enum"] = new JsonArray(false) } : PlanningSchemas.Type("boolean")))).ToArray();
            hasBoundaryTransitions = transitions.Length > 0;
            extension["properties"]!["boundaryTransitions"] = transitions.Length == 0 ? PlanningSchemas.Type("null") :
                PlanningSchemas.Nullable(PlanningSchemas.Array(transitions.Length == 1 ? transitions[0] :
                    new JsonObject { ["anyOf"] = new JsonArray(transitions.Cast<JsonNode>().ToArray()) }, 0, PlanningOptimizationThresholds.Maximum(state, 4)));
            extension["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("boundaryTransitions"));
        }
        var publicOutputs = step.OutputNames.ToArray();
        var commitments = PlanningSchemas.Type("null");
        if (step.OperationIds.Count > 0 && step.RequirementIds.Count > 0 && (step.Kind == "operation" || publicOutputs.Length > 0))
        {
            var alternatives = SelectedContracts(state).Select(TaskOperations.Describe).Select(operation =>
                PlanningSchemas.Object(("requirementId", PlanningSchemas.Enum(step.RequirementIds.ToArray())),
                    ("operation", PlanningSchemas.Enum(operation.Id)),
                    ("result", publicOutputs.Length == 0 || operation.Outputs.Count == 0 ? PlanningSchemas.Type("null") :
                        PlanningSchemas.Nullable(PlanningSchemas.Object(
                            ("port", PlanningSchemas.Enum(operation.Outputs.Select(port => port.Name).ToArray())),
                            ("output", PlanningSchemas.Enum(publicOutputs))))))).ToArray();
            commitments = PlanningSchemas.Nullable(PlanningSchemas.Array(alternatives.Length == 1 ? alternatives[0] :
                new JsonObject { ["anyOf"] = new JsonArray(alternatives.Cast<JsonNode>().ToArray()) }, 0, PlanningOptimizationThresholds.Maximum(state, 32)));
        }
        if (direct)
        {
            var fragment = PlanningSchemas.Object(("extension", PlanningSchemas.Nullable(extension)), ("commitments", commitments));
            fragment["$defs"] = definitions;
            OmitHostFixedDraftFields(fragment, extension);
            ProjectIssuedBlockContinuation(fragment);
            argumentsOnly = false;
            return fragment;
        }
        var rollbackTargets = state.Construction.Candidate is null && state.Phase != PlanningPhase.Replanning &&
            state.ApprovedHash is null && state.EditablePaths is null && state.Plan is { } accepted
            ? TaskPlanRevisions.Tasks(accepted).Select(task => task.Id).ToArray() : [];
        var rollback = rollbackTargets.Length > 0 &&
            state.Construction.RebuildTasks.All(task => rollbackTargets.Contains(task.Id, StringComparer.Ordinal));
        var schema = PlanningSchemas.Object(("requirements", PlanningSchemas.Type("null")),
            ("commitments", commitments),
            ("extension", PlanningSchemas.Nullable(extension)), ("discoveryRequests", PlanningSchemas.Type("null")),
            ("clarifications", PlanningClarifications.RepairChoices(state)),
            ("evidenceRequests", PlanningSchemas.Nullable(PlanningSchemas.Array(Text(state, 2048),
                1, PlanningOptimizationThresholds.Maximum(state, 8)))),
            ("rollbackTask", rollback ? PlanningSchemas.Nullable(PlanningSchemas.Enum(rollbackTargets)) : PlanningSchemas.Type("null")),
            ("rollbackReason", rollback ? PlanningSchemas.Nullable(PlanningSchemas.String()) : PlanningSchemas.Type("null")),
            ("reselectStep", CanReselectInitialDraft(state) || !EvidenceAdmissionOnly(state) && state.Construction.Candidate?.AuthorizedPaths is null &&
                (state.Diagnostics.Any(d => d.Required) || state.Construction.Candidate?.Diagnostics.Any(d => d.Required) == true)
                ? PlanningSchemas.Nullable(new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 512 }) : PlanningSchemas.Type("null")));
        argumentsOnly = invocation && eligible.Length == 0;
        if (argumentsOnly)
        {
            // Preserve the typed operation arguments. The issued step owns the
            // operation, declaration identity, scope and selected dependencies.
            var objective = Text(256);
            objective["minLength"] = 1;
            var payload = PlanningSchemas.Object(("objective", objective),
                ("arguments", tasks.Single()!["properties"]!["inputs"]!.DeepClone().AsObject()));
            schema["properties"]!["extension"] = PlanningSchemas.Nullable(payload);
            schema["properties"]!["commitments"] = PlanningSchemas.Type("null");
            hasBoundaryTransitions = false;
        }
        schema["$defs"] = definitions;
        ConstrainReselectionSchema(state, schema);
        OmitHostFixedDraftFields(schema, extension);
        var reselection = schema["properties"]!["reselectStep"] is JsonObject reselectionSchema &&
            reselectionSchema["type"]?.ToString() != "null" ? reselectionSchema.DeepClone().AsObject() : null;
        var projected = PlanningContractValidation.ProjectStructuredOutputSchema(PlanningSchemas.Compact(schema));
        if (reselection is not null)
        {
            reselection = projected["properties"]!["reselectStep"]!.DeepClone().AsObject();
            reselection["description"] = "Abandon an unsuitable action or explicitly suspend its retained consumer for one evidenced prerequisite. Scope and original requirements remain fixed.";
            projected["properties"]!["reselectStep"] = reselection;
        }
        // Compact removes presentation annotations from the shared grammar. Put
        // back only the semantics needed by this selected kind and scope.
        projected["description"] = focused ? "Use the selected anchor. Bind operands, exports and cleanup in scope. Use reselectStep for a missing prerequisite or a different calculation." :
            semantics + " " + PlanningConditionGroups.Guidance;
        if (sequenceBody)
            projected["description"] += " " + sequenceGuidance;
        if (argumentsOnly)
            projected["description"] = "One selected operation only. Its result remains available to later work. Use caller inputs or selected producer ports. Request omitted arguments before using them. Use reselectStep for a missing producer, guard, cleanup or composition. Never substitute a constant for missing data.";
        if (eligible.Length > 0 && State(state).SuspendedSteps?.LastOrDefault(Active) is { Status: "waiting" })
            projected["description"] += " Associate the retained prerequisite with its exact producer output or field in continuationBinding. Review confirms its meaning. wholeResultMismatch names a required field outside that consumer's type. For partial work, keep the producer, use a null binding and continue in scope.";
        if (eligible.Length > 0 && ResumedConsumerParent(state) is not null)
            projected["description"] += " This resumed business consumer may supply its immediate waiting parent's prerequisite. continuationBinding may name that offered parent and this fragment's exact new output; keep dischargedContinuationIds empty. Both business consumers and their original obligations remain retained. The child must pass ordinary acceptance before the parent can resume.";
        if (hasBoundaryTransitions)
            projected["description"] += " boundaryTransitions optionally claims exact existing boundaries, once per scope: outputs are exact exports; closeScope asserts no further work belongs in that boundary for its named original requirements. Host parent relationships determine order; this is not a future-task queue. Exports may reach the root, but these claims never close a requirement or the root. Use null when meaning or cleanup remains unresolved.";
        if (eligible.Length > 1)
            projected["description"] += " An ancestor continuation association must explicitly list every bypassed prerequisite-only descendant in dischargedContinuationIds; never discharge original obligations or accepted effects.";
        if (rollback)
            projected["description"] += " " + RollbackSemantics;
        return projected;

        JsonObject OperationTask(PlanningCapability capability)
        {
            var operation = PlanningCapabilityArguments.Editable(capability);
            var ports = SelectedInputPorts(state, capability).ToArray();
            var inputs = PlanningSchemas.OperationInputs(capability, ports, definitions);
            if (invocation)
            {
                inputs["minItems"] = ports.Count(p => p.Required);
                inputs["maxItems"] = ports.Length;
                if (SelectedReadArgument(state, step, capability) is { } source)
                    inputs["items"]!["properties"]!["value"] = PlanningBindingSchemas.OrderedText(
                        new JsonArray(PlanningRepairPatch.Exact(source)), 1);
            }
            // Deep argument unions start a separate schema definition. The
            // operation still owns exactly this typed argument domain.
            if (direct && inputs["maxItems"] is null)
            {
                var name = "arguments_" + definitions.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                definitions.Add(name, inputs);
                inputs = PlanningSchemas.Ref(name);
            }
            return PlanningSchemas.OperationTask(PlanningSchemas.Enum(operation.Id), inputs);
        }
    }

    // A single, explicitly imported observation and a single required
    // argument leave the transformation to the model. Evidence or reselection
    // reopens other expressions. Never infer an import from a matching type.
    internal static TaskValue? SelectedReadArgument(PlanningSession state, PlanningConstructionStep step, PlanningCapability consumer)
    {
        if (state.Construction!.Evidence is { Count: > 0 } || state.Plan is null ||
            step.Inputs is not [{ Kind: "output", Source: { } id, Port: { } name } value] ||
            consumer is not { StepType: "mcp.call", EffectKind: "read", ArtifactContract: null } ||
            PlanningCapabilityArguments.Editable(consumer).Inputs is not [{ Required: true, Path.Count: 1 } target] ||
            target.Schema["type"]?.ToString() != "string" ||
            !SelectedInputPorts(state, consumer).Any(port => port.Name == target.Name) ||
            state.Plan.Root.Tasks.Find(t => t.Id == id) is not { Kind: "operation", Operation: { } op } ||
            FindContract(state, op) is not { EffectKind: "read" } producer ||
            TaskOperations.Describe(producer).Outputs.Find(p => p.Name == name) is not { Required: true } port ||
            port.Schema["type"]?.ToString() != "string") return null;
        return value;
    }

    internal static void ProjectIssuedBlockContinuation(JsonObject schema)
    {
        if (schema["properties"]?["extension"]?["anyOf"] is not JsonArray alternatives ||
            alternatives.OfType<JsonObject>().FirstOrDefault(option => option["properties"]?["continueInScope"] is not null) is not { } extension)
            return;

        var original = extension["properties"]!.AsObject();
        if (!original.ContainsKey("boundaryTransitions") && !original.ContainsKey("continuationBinding")) return;

        // Deferred exports are reviewed at the end of a fragment.
        // A continuing cursor can still contribute tasks and close child scopes.
        var continuing = extension.DeepClone().AsObject();
        RemoveDraftField(continuing, "boundaryTransitions");
        RemoveDraftField(continuing, "continuationBinding");
        original["continueInScope"] = PlanningSchemas.Type("null");
        alternatives.Insert(alternatives.IndexOf(extension) + 1, continuing);
    }

    private static void OmitHostFixedDraftFields(JsonObject schema, JsonObject extension)
    {
        // These are envelope facts already fixed by the retained step, or DTO
        // defaults. Literal values and semantic choices keep their full grammar.
        RemoveDraftField(extension, "scope");
        foreach (var name in new[] { "requirements", "commitments", "discoveryRequests", "rollbackTask", "rollbackReason", "reselectStep" })
            if (schema["properties"]![name]?["type"]?.ToString() == "null") RemoveDraftField(schema, name);
        foreach (var name in new[] { "tasks", "always", "outputs", "groups", "choices", "closeScopes", "requirementIds", "continuationBinding", "boundaryTransitions" })
        {
            var field = extension["properties"]![name];
            if (field?["type"]?.ToString() == "null" ||
                field?["type"]?.ToString() == "array" && field["maxItems"]?.GetValue<int>() == 0)
                RemoveDraftField(extension, name);
        }
        if (extension["properties"]!["complete"]?["enum"] is JsonArray { Count: 1 } values &&
            values[0]?.GetValue<bool>() == false) RemoveDraftField(extension, "complete");
    }

    private static void RemoveDraftField(JsonObject owner, string name)
    {
        if (!owner["properties"]!.AsObject().Remove(name)) return;
        var required = owner["required"]!.AsArray();
        for (var i = required.Count - 1; i >= 0; i--)
            if (required[i]?.ToString() == name) required.RemoveAt(i);
    }

    private const string SelectedExpectationsSemantics = "Check provisional expectedOutputs against exact contracts. Reselect unsupported mechanisms. Preserve original outcomes, cleanup, task objectives and literals.";

    internal static string DraftSemantics(PlanningSession state, PlanningConstructionStep step)
    {
        var kinds = BusinessFragmentKinds(state, out var controlExports, out var sequenceGuardSources);
        return DraftSemantics(state, step, kinds, controlExports, sequenceGuardSources);
    }

    private static string DraftSemantics(PlanningSession state, PlanningConstructionStep step, HashSet<string> kinds,
        HashSet<(string Id, string Port)> controlExports, HashSet<string> sequenceGuardSources)
    {
        var scope = new TaskPlanSymbols(state.Plan ?? new TaskPlan()).Scopes.SingleOrDefault(s => s.Path == step.Scope);
        // The issued fragment can compose nested controls even when its selected
        // anchor is a different control or a reusable group. Its semantics must
        // cover those reachable shapes, just like its strict grammar does.
        var nestedControls = SupportsBusinessFragment(step.Kind) &&
            (kinds.Any(kind => NestedControlKinds.Contains(kind, StringComparer.Ordinal)) ||
             step.Kind == "group" && !BlockAnchorConstructed(state));
        var controls = new HashSet<string>(kinds.Where(kind => NestedControlKinds.Contains(kind, StringComparer.Ordinal)), StringComparer.Ordinal);
        if (nestedControls) controls.UnionWith(NestedControlKinds);
        var hints = new List<string> {
            step.ExpectedOutputs.Count > 0 ? SelectedExpectationsSemantics : "Preserve original outcomes, cleanup, task objectives and literals." };
        if (step.Kind is "group" or "call" || step.GroupId is not null || state.Plan?.Groups.Count > 0) hints.Add(ReusableGroupSemantics);
        if (controlExports.Count > 0)
            hints.Add("Each new top-level control of a different kind in this scope must read an output from controlExports, directly or via a forwarded value. Ordering alone is insufficient. A separate loop may reuse its original iteration source or a selected export from a closed control in this block already read by a transform in this step.");
        if (sequenceGuardSources.Count > 0)
            hints.Add("Place a conditional directly in this scope when its condition reads an output of the preceding accepted fragment. That dependency orders the work. A separate sequence can supply its own export or cleanup boundary.");
        if (SupportsBusinessFragment(step.Kind))
            hints.Add("Combine related tasks. Complete new bodies close automatically unless opened for a prerequisite. continueInScope retains that scope and ancestors, null finishes only this cursor. completeBlock explicitly claims all block results and criteria across fragments and requires null continuation. Keep it false for partial work. Close existing scopes explicitly as unfinished containers expose no usable result.");
        if (SupportsBusinessFragment(step.Kind) && step.Scope == "/root" && step.OutputNames.Count == 0 &&
            state.Requirements?.Outputs is { Count: 0 } && CanClaimCurrentBlockCompletion(state))
            hints.Add("This workflow declares zero public outputs. Later blocks can consume accepted root task results directly. When this contribution supplies the block result and covers its cleanup, claim completeBlock:true and continueInScope:null in this extension for ordinary review.");
        if (step.Kind is not ("group" or "choice" or "close"))
        {
            hints.Add("dependsOn names preceding same-scope tasks only; data bindings already imply dependencies and ancestor values use captures. requires is a Boolean assertion: false fails.");
            hints.Add(PlanningPromptPresentation.FinalizationSemantics);
        }
        if (step.Scope != "/root" || nestedControls)
            hints.Add("Later tasks in the same scope can bind ordinary task results directly; no scope export is needed. outputs export values across the enclosing task/group boundary; /root outputs are public results. Outside consumers cannot bind hidden child tasks directly. Open containers expose no consumable results.");
        if (nestedControls)
            hints.Add("For newly supplied child scopes, declare their output port names in body.outputs or branch outputs. The compiler derives each enclosing task's output contract from those declarations; a future task has no accepted interface to retrieve before it is declared. A later consumer binds that task's declared output port. Do not invent an implicit collection port or bypass the scope boundary.");
        if (kinds.Contains("value")) hints.Add(ValueSemantics);
        if (kinds.Contains("transform"))
            hints.Add("Set each.input to the collection. Declare one array in resultType.fields for each.output. Map related fields together across all items in order, preserving repetitions and nested arrays. The runtime checks every item. Use foreach for actions and compare across items separately.");
        if (step.Kind == "transform")
            hints.Add("transform resultType is an object of named output ports; output.port selects that field's type, not the whole result object. extract preserves observed facts; interpret uses its objective as the runtime LLM instruction, inputs as data and resultType as the output contract, without a separate expression. Neither executes external effects.");
        if (step.OperationIds.Count > 0)
            hints.Add("Request missing editableInputs via omittedOptionalInputs evidence IDs in evidenceRequests to expand this binding. " +
                EvidenceBatchGuidance(state) + (PlanningTokenThresholds.Advisory(state.Request)
                    ? " Project input targets only produce host warnings; actual provider limits still apply."
                    : " The complete follow-up must fit its captured input ceiling.") +
                " [] does not mean no arguments are needed.");
        if (controls.Contains("foreach"))
        {
            hints.Add("foreach.itemLimit is the TOTAL input-item ceiling; excess fails, it never samples or truncates. maxConcurrency limits simultaneous workers, not total items. Neither bound guarantees a nonempty collection.");
            hints.Add("Use a finite supported capacity; the default itemLimit=" + new PlanTask().MaxItems.ToString(System.Globalization.CultureInfo.InvariantCulture) + ". Assess conflicts with explicit original bounds; unspecified capacity remains unverified. Runtime ceilings still apply.");
        }
        if (controls.Contains("foreach") || scope?.Owner?.Kind == "foreach")
            hints.Add("Each foreach body output becomes an array on the enclosing task, preserving input order and repetitions; array-valued outputs remain nested. Export an ordered array of fields per item for a matrix consumer. Prepend a required header by flattening [single-row matrix, collected matrix] one level. Within the body, item and index refer to the current iteration. Bind a positionally corresponding array element with at_index(array,index). Use one body for all items that follow the same rule. Bind the item's identity to the known operation, then consume the observed result in the decision. Use the same closed group for repeated passes with explicit inputs and outputs. Agent verification schemas stay literal. Compare a varying identity to the actual tool evidence in the workflow before permitting an effect.");
        if (controls.Contains("conditional") || scope?.Owner?.Kind == "conditional")
            hints.Add("conditional chooses body or otherwise; both alternatives must export matching names, types, nullability and requiredness. For a downstream guard, export a named boolean on both paths and bind that port directly. Guard nullable values on the consuming path. For expected failures use an alternative and propagate the observed reason with the common result. requires aborts execution. Place failure cleanup in the owning scope.");
        if (controls.Contains("parallel") || scope?.Owner?.Kind == "parallel")
            hints.Add("Parallel sibling branches are independent and their exported names must be distinct; maxConcurrency limits simultaneous branches.");
        if (step.Kind == "group" || scope is { Parent: null } && step.Scope != "/root")
            hints.Add("A reusable group has isolated named inputs; its body cannot capture caller inputs or tasks. Close its body before selecting a call.");
        if (step.GroupId is not null)
            hints.Add("Bind the selected closed group's declared input names; its explicit exports are the call's output ports.");
        if (step.Kind == "close")
            hints.Add("A close step may finish a scope while broader requirements remain open, or confirm satisfied closeRequirementIds with empty closeScopes. Withdraw premature selected closeRequirementIds via reselectStep, preserving scope and requirementIds; an unchanged draft preserves the claim. Add needed final exports without rewriting accepted work. Close children before their parent, and root only when all scopes and original requirements are complete, with complete:true.");
        return string.Join(" ", hints);
    }

    private static JsonObject EmptyArray() => PlanningSchemas.Array(PlanningSchemas.Type("string"), 0, 0);
}
