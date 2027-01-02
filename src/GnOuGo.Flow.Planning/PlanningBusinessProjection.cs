using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

// A request-local view of compiler-validated behavior. This is never executable
// and contains neither a generated outline nor technical contract schema trees.
internal static class PlanningBusinessProjection
{
    // A compact table can fit many more declarations than a reviewer can
    // reliably audit in one response. Bound both the projection and reservation.
    internal const int MaximumReviewPageSize = 160;
    // Shared columns allow two recorded spans per page. The full catalog
    // of evidence and the repair target domains still grow with each task.
    internal const int RecordedPageSize = 32;
    internal const int RulePageSize = 2 * RecordedPageSize;
    internal static int ReviewPageSize(PlanningSession state) =>
        PlanningSessionCreation.CompactWire(state) && (state.Construction?.Candidate?.Plan ?? state.Plan)?.Root.Tasks
            is { Count: > 0 } tasks && tasks.All(task => task.PreserveStep)
            ? state.Construction?.Compact?.CurrentStep?.RecordedRule is null ? RecordedPageSize : RulePageSize
            : MaximumReviewPageSize;

    internal static JsonObject Build(PlanningSession state, bool global, int offset = 0, int take = int.MaxValue, string? prior = null,
        IReadOnlyList<string>? outstandingTargets = null, TaskPlanSymbols? symbols = null)
    {
        var construction = state.Construction!;
        var candidate = construction.Candidate!;
        var plan = candidate.Plan;
        symbols ??= new TaskPlanSymbols(plan);
        var selected = ReviewedTaskIds(state, global, symbols);
        var groups = new HashSet<string>(StringComparer.Ordinal);
        var invokedGroups = new HashSet<string>(StringComparer.Ordinal);
        // Global selection already contains every task. Only a local boundary
        // needs transitive provenance and lexical cleanup expansion.
        var pending = global ? new Queue<string>() : new Queue<string>(selected);
        var openScopes = candidate.OpenScopes.ToHashSet(StringComparer.Ordinal);
        var closedChildren = symbols.Scopes.Where(scope => scope.Owner is not null && !openScopes.Contains(scope.Path))
            .ToLookup(scope => scope.Owner!.Id, StringComparer.Ordinal);
        var exportScopes = symbols.Scopes.Where(scope => global || scope.Path == candidate.Extension.Scope ||
            candidate.Extension.CloseScopes.Contains(scope.Path, StringComparer.Ordinal)).ToArray();
        var claimedValues = (candidate.Extension.BoundaryTransitions ?? []).SelectMany(transition => transition.Outputs)
            .SelectMany(output => TaskPlanCompiler.Values(output.Value))
            .Concat(candidate.Extension.ContinuationBinding is { } binding ? TaskPlanCompiler.Values(binding.Binding) : [])
            .ToArray();
        foreach (var value in exportScopes.SelectMany(scope => scope.Source.Outputs)
            .SelectMany(output => TaskPlanCompiler.Values(output.Value)).Concat(claimedValues))
            if (value.Kind is "output" or "present" && value.Source is { } producer) Include(producer);
        // A public result can also be validated, written and checked by
        // downstream tasks in its accepted fragment. Show this behavior to a
        // local reviewer without expanding ReviewedTaskIds or any edit paths.
        if (!global && candidate.Extension.Scope == "/root" && plan.Root.Outputs.Count > 0)
        {
            var graph = new TaskPlanDependencies(symbols, state.Catalog);
            foreach (var producer in plan.Root.Outputs.SelectMany(output => TaskPlanCompiler.Values(output.Value))
                .Where(value => value.Kind is "output" or "present").Select(value => value.Source).OfType<string>()
                .Distinct(StringComparer.Ordinal))
            {
                var checkpoint = PlanningCompactConstruction.CurrentProducerOwner(construction.Checkpoints, producer);
                if (checkpoint is null && !candidate.TaskIds.Contains(producer)) continue;
                var connected = new HashSet<string>(StringComparer.Ordinal) { producer };
                var frontier = new Queue<string>();
                frontier.Enqueue(producer);
                while (frontier.TryDequeue(out var source))
                    foreach (var (consumer, kind) in graph.Consumers(source))
                    {
                        if (kind == TaskDependency.Scope || connected.Contains(consumer) ||
                            symbols.Tasks[consumer].Scope.Path != "/root" || symbols.Phase(consumer) != "tasks") continue;
                        var owner = PlanningCompactConstruction.CurrentProducerOwner(construction.Checkpoints, consumer);
                        if (!candidate.TaskIds.Contains(consumer) && (owner is null ||
                            owner != checkpoint && (owner.Step?.BlockId is not { } block ||
                                block != checkpoint?.Step?.BlockId && block != construction.Compact?.CurrentBlockId) ||
                            !owner.ImportedTaskIds.Contains(source) &&
                            PlanningCompactConstruction.CurrentProducerOwner(construction.Checkpoints, source) != owner)) continue;
                        connected.Add(consumer);
                        Include(consumer);
                        frontier.Enqueue(consumer);
                    }
            }
        }
        while (pending.TryDequeue(out var id))
        {
            if (!symbols.Tasks.TryGetValue(id, out var entry)) continue;
            // A consumed closed control is behavior, not only an output type.
            // Prior review does not make its executable children disappear.
            foreach (var scope in closedChildren[id])
            {
                foreach (var child in TaskPlanRevisions.Tasks(scope.Source)) Include(child.Id);
                foreach (var value in scope.Source.Outputs.SelectMany(output => TaskPlanCompiler.Values(output.Value)))
                    if (value.Kind is "output" or "present" && value.Source is { } producer) Include(producer);
            }
            foreach (var dependency in PlanningConstruction.References(entry.Task))
                Include(dependency);
            for (var scope = entry.Scope; scope is not null; scope = scope.Parent)
            {
                foreach (var cleanup in scope.Source.Always) Include(cleanup.Id);
                if (scope.Owner is { } owner) Include(owner.Id);
                if (plan.Groups.SingleOrDefault(group => ReferenceEquals(group.Body, scope.Source)) is { } owningGroup &&
                    groups.Add(owningGroup.Id) && !openScopes.Contains(scope.Path))
                {
                    foreach (var value in scope.Source.Outputs.SelectMany(output => TaskPlanCompiler.Values(output.Value)))
                        if (value.Kind is "output" or "present" && value.Source is { } producer) Include(producer);
                }
            }
            if (entry.Task.Group is { } groupId && invokedGroups.Add(groupId) && plan.Groups.SingleOrDefault(group => group.Id == groupId) is { } group)
            {
                groups.Add(groupId);
                foreach (var task in TaskPlanRevisions.Tasks(group.Body)) Include(task.Id);
            }
        }
        if (global) foreach (var group in plan.Groups) groups.Add(group.Id);
        else if (plan.Groups.SingleOrDefault(group => candidate.Extension.Scope.StartsWith("/groups/" + group.Id + "/", StringComparison.Ordinal)) is { } selectedGroup)
            groups.Add(selectedGroup.Id);
        var localRequirements = global ? null : PlanningCompactConstruction.LocalRequirementIds(state, selected, exportScopes.Select(scope => scope.Path));
        JsonObject? verification = null;
        if (offset > 0 || selected.Count > take)
        {
            var ordered = symbols.Tasks.Keys.Where(selected.Contains).ToArray();
            if (offset >= ordered.Length) throw new PlanningConflictException("Business review coverage exceeds the candidate.");
            var end = offset + Math.Min(take, ordered.Length - offset);
            var primary = ordered[offset..end];
            // An outstanding finding and its current declaration are one
            // obligation. Splitting a span must not turn a changed value into
            // an absent snapshot while the original is still being assessed.
            selected = primary.Concat((outstandingTargets ?? []).Where(selected.Contains)).ToHashSet(StringComparer.Ordinal);
            // Review each binding at its consumer with its actual producer.
            // Include the adjacent declaration even for a missing/wrong edge.
            if (offset > 0) selected.Add(ordered[offset - 1]);
            // Keep the concrete caller result beside its binding on every
            // page of an ordered value chain, even before its primary review.
            if (global && plan.Root.Outputs is [{ Value: { Kind: "output", Source: { } sourceId } }] &&
                symbols.Tasks.TryGetValue(sourceId, out var producerTask) && producerTask.Task.PreserveStep)
                selected.Add(sourceId);
            if (end == ordered.Length)
            {
                selected.Add(ordered[0]);
                // Every span includes the exact public bindings. A direct
                // return is reviewed with its producer on that producer's
                // primary span. Keep compound exports together at composition.
                foreach (var value in exportScopes.SelectMany(scope => scope.Source.Outputs)
                    .Where(output => !global || output.Value.Kind != "output")
                    .SelectMany(output => TaskPlanCompiler.Values(output.Value)).Concat(claimedValues))
                    if (value.Kind is "output" or "present" && value.Source is { } producer) selected.Add(producer);
            }
            foreach (var id in selected.ToArray())
                selected.UnionWith(PlanningConstruction.References(symbols.Tasks[id].Task));
            foreach (var id in selected.ToArray())
                for (var scope = symbols.Tasks[id].Scope; scope is not null; scope = scope.Parent)
                {
                    if (scope.Owner is { } owner) selected.Add(owner.Id);
                    foreach (var cleanup in scope.Source.Always) selected.Add(cleanup.Id);
                }
            verification = new JsonObject
            {
                ["offset"] = offset, ["end"] = end, ["total"] = ordered.Length, ["prior"] = prior,
                ["first"] = primary[0], ["last"] = primary[^1], ["directory"] = "page:tasks:0"
            };
            // Put each class total beside its first real declaration. With
            // heterogeneous workflows a separate row per class in the final
            // verdict would recreate the unbounded action list.
            var previous = ordered.Skip(1).Zip(ordered).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.Ordinal);
            var classes = ordered.GroupBy(id =>
            {
                var (task, scope) = symbols.Tasks[id];
                return (scope.Path, Phase: symbols.Phase(id), task.Kind, task.Operation, task.Group);
            }).ToArray();
            if (classes.Length > 1)
            {
                var current = primary.ToHashSet(StringComparer.Ordinal);
                verification["tallies"] = new JsonArray(classes.Where(group => current.Contains(group.First()))
                    .Select(group => (JsonNode)new JsonObject
                    {
                        ["at"] = group.First(), ["count"] = group.Count(), ["readsPrevious"] = group.Count(ReadsPrevious)
                    }).ToArray());
            }
            if (end == ordered.Length)
            {
                var key = classes[0].Key;
                var totals = new JsonObject { ["count"] = ordered.Length, ["readsPrevious"] = ordered.Count(ReadsPrevious) };
                if (classes.Length == 1)
                {
                    totals["scope"] = key.Path; totals["phase"] = key.Phase; totals["kind"] = key.Kind;
                    totals["operation"] = key.Operation; totals["group"] = key.Group;
                }
                else totals["classes"] = classes.Length;
                verification["composition"] = new JsonArray(totals);
            }
            bool ReadsPrevious(string id) => previous.TryGetValue(id, out var source) &&
                TaskPlanCompiler.Values(symbols.Tasks[id].Task).Any(value => value.Kind == "output" && value.Source == source);
        }
        var compact = construction.Compact!;
        if (localRequirements is not null && candidate.AuthorizedPaths?.Any(TaskPlanRevisions.IsReconstructedTask) == true)
        {
            // A global excerpt from a clarification can qualify the obligations in that same answer.
            // Preserve those original requirements when reviewing an operator's scoped replacement.
            foreach (var page in compact.Sources.Where(source => source.Indexed && source.Kind == "answer_page"))
            {
                var prefix = page.Id + ":clause:";
                if (!compact.GlobalSourceIds.Any(id => id.StartsWith(prefix, StringComparison.Ordinal))) continue;
                foreach (var (id, clauses) in compact.RequirementSources)
                    if (clauses.Any(clause => clause.StartsWith(prefix, StringComparison.Ordinal))) localRequirements.Add(id);
            }
        }
        // Review needs the original obligations, not the implementation
        // menu's checkpoint, port and commitment navigation for each one.
        var requirements = new JsonArray(state.Requirements!.Outcomes.Where(row => localRequirements is null || localRequirements.Contains(row.Id))
            .Select(row => (JsonNode)new JsonObject { ["id"] = row.Id, ["original"] = row.Description,
                ["evidence"] = "requirement:" + row.Id }).ToArray());
        PlanningCompactConstruction.CiteSourceRoles(state, requirements);
        var globals = new JsonArray(PlanningCompactConstruction.OriginalGlobalRows(state).OfType<JsonObject>()
            .Select(row => (JsonNode)new JsonObject { ["id"] = row["id"]!.DeepClone(), ["text"] = row["text"]!.DeepClone(),
                ["evidence"] = "source:" + row["id"]!.ToString() }).ToArray());
        if (!string.IsNullOrWhiteSpace(state.Request.Policy.Instructions))
            globals.Add((JsonNode)new JsonObject { ["id"] = "policy:instructions", ["text"] = state.Request.Policy.Instructions });
        if (!string.IsNullOrWhiteSpace(state.Catalog?.Policy.Instructions) && state.Catalog.Policy.Instructions != state.Request.Policy.Instructions)
            globals.Add((JsonNode)new JsonObject { ["id"] = "catalog-policy:instructions", ["text"] = state.Catalog.Policy.Instructions });
        // Index actual uses once, including exports and pending boundary claims.
        var consumed = symbols.Tasks.Values.SelectMany(site => TaskPlanCompiler.Values(site.Task))
            .Concat(symbols.Scopes.SelectMany(scope => scope.Source.Outputs).SelectMany(output => TaskPlanCompiler.Values(output.Value)))
            .Concat(claimedValues).Where(value => value.Kind == "output" && value.Source is not null)
            .ToLookup(value => value.Source!, value => value.Port, StringComparer.Ordinal);
        var indexedContracts = (state.Catalog?.Capabilities ?? []).Concat(state.Discovery.Resolved)
            .ToLookup(capability => TaskOperations.Id(capability), StringComparer.Ordinal);
        var actions = new JsonArray(symbols.Tasks.Where(pair => selected.Contains(pair.Key))
            .Select(pair => (JsonNode)Action(pair.Value.Task, pair.Value.Scope.Path, consumed, indexedContracts)).ToArray());
        if (verification is not null && global && actions.Count > 0 && actions.All(a => a?["runtimeResult"] is not null))
            verification["positions"] = new JsonArray(symbols.Tasks.Keys.Select((id, i) => (id, i))
                .Where(pair => selected.Contains(pair.id)).Select(pair => (JsonNode?)JsonValue.Create(pair.i + 1)).ToArray());
        // Applicable original interface obligations need their actual declarations,
        // even when the candidate omits the required consumer. A complete interface
        // claim also exposes unexpected declarations; neither grants group access.
        var claimedSources = PlanningCompactConstruction.CandidateCompletionClaims(state)
            .SelectMany(id => compact.RequirementSources.GetValueOrDefault(id) ?? []).ToHashSet(StringComparer.Ordinal);
        var applicableSources = global ? null : PlanningCompactConstruction.LocalRequirementIds(state, selected,
                exportScopes.Select(scope => scope.Path), includeCompleteOriginal: false)
            .SelectMany(id => compact.RequirementSources.GetValueOrDefault(id) ?? [])
            .Concat(compact.GlobalSourceIds).ToHashSet(StringComparer.Ordinal);
        var currentSources = compact.Sources.Where(source => source.Indexed && source.Version == PlanningGraphCompiler.Fingerprint(source.Text)).ToArray();
        var interfaceClaims = currentSources.Where(source => global || claimedSources.Contains(source.Id) || source.ContinuationOf is { } previous && claimedSources.Contains(previous))
            .SelectMany(source => source.Inputs ?? []).Select(input => input.Name).ToHashSet(StringComparer.Ordinal);
        var applicableInputs = currentSources.Where(source => applicableSources is null || applicableSources.Contains(source.Id) || source.ContinuationOf is { } previous && applicableSources.Contains(previous))
            .SelectMany(source => source.Inputs ?? []).Select(input => input.Name).ToHashSet(StringComparer.Ordinal);
        var isolated = !global && symbols.Scopes.SingleOrDefault(scope => scope.Path == candidate.Extension.Scope) is { } reviewedScope && InGroup(reviewedScope);
        var rootValues = symbols.Tasks.Where(pair => selected.Contains(pair.Key) && !InGroup(pair.Value.Scope))
            .SelectMany(pair => TaskPlanCompiler.Values(pair.Value.Task))
            .Concat(exportScopes.Where(scope => !InGroup(scope)).SelectMany(scope => scope.Source.Outputs).SelectMany(output => TaskPlanCompiler.Values(output.Value)))
            .Concat((candidate.Extension.BoundaryTransitions ?? []).Where(transition =>
                symbols.Scopes.SingleOrDefault(scope => scope.Path == transition.Scope) is { } scope && !InGroup(scope))
                .SelectMany(transition => transition.Outputs).SelectMany(output => TaskPlanCompiler.Values(output.Value))).ToArray();
        var rootInputs = rootValues.Where(value => value.Kind == "input").Select(value => value.Source).ToHashSet(StringComparer.Ordinal);
        if (global && verification is not null)
        {
            // Put a group's full signature beside every call and every
            // declaration in its body. Empty groups have no primary task.
            groups.Clear();
            foreach (var id in selected)
            {
                var (task, scope) = symbols.Tasks[id];
                if (task.Group is { } call) groups.Add(call);
                if (scope.Group is { } owner) groups.Add(owner.Id);
            }
            foreach (var group in plan.Groups.Where(g => g.Body.Tasks.Count == 0 && g.Body.Always.Count == 0)) groups.Add(group.Id);
        }
        var visibleScopes = symbols.Scopes.Where(scope => global && (verification is null || scope.Path == "/root") || scope.Path == candidate.Extension.Scope ||
                scope.Owner is { } owner && selected.Contains(owner.Id) ||
                scope.Parent is null && scope.Group is { } group && groups.Contains(group.Id)).ToHashSet();
        foreach (var scope in visibleScopes.ToArray())
            for (var parent = scope.Parent; parent is not null; parent = parent.Parent) visibleScopes.Add(parent);
        var scopes = new JsonArray(symbols.Scopes.Where(visibleScopes.Contains)
            .Select(scope => (JsonNode)new JsonObject
            {
                ["id"] = scope.Path, ["open"] = openScopes.Contains(scope.Path), ["evidence"] = "scope:" + scope.Path,
                ["tasks"] = Strings(scope.Source.Tasks.Select(task => task.Id).Where(selected.Contains)),
                ["cleanup"] = Strings(scope.Source.Always.Select(task => task.Id).Where(selected.Contains)),
                ["outputs"] = Outputs(scope.Source.Outputs)
            }).ToArray());
        var context = new JsonObject
        {
            ["review"] = global ? "completed_workflow" : "current_block",
            ["businessBlock"] = PlanningCompactConstruction.CurrentBlock(state) is { } businessBlock
                ? PlanningCompactConstruction.BusinessBlockContext(state, businessBlock) : null,
            ["requirements"] = requirements, ["globalConstraints"] = globals,
            ["inputs"] = new JsonArray(plan.Inputs.Where(input => global || interfaceClaims.Count > 0 || applicableInputs.Contains(input.Name) || rootInputs.Contains(input.Name))
                .Select(input =>
                {
                    var declaration = Declaration(input, rootValues, "input:" + input.Name, completeType: interfaceClaims.Contains(input.Name) || applicableInputs.Contains(input.Name));
                    declaration["scope"] = "/root";
                    if (isolated) declaration["availableInReviewedScope"] = false;
                    return (JsonNode)declaration;
                }).ToArray()),
            ["actions"] = actions, ["scopes"] = scopes,
            ["groups"] = new JsonArray(plan.Groups.Where(group => groups.Contains(group.Id)).Select(group => (JsonNode)new JsonObject
            {
                ["id"] = group.Id, ["evidence"] = "group:" + group.Id, ["inputs"] = new JsonArray(group.Inputs.Select(input =>
                {
                    var declaration = Declaration(input,
                    symbols.Tasks.Where(pair => selected.Contains(pair.Key) && pair.Value.Scope.Path.StartsWith("/groups/" + group.Id + "/", StringComparison.Ordinal))
                        .SelectMany(pair => TaskPlanCompiler.Values(pair.Value.Task)));
                    // A call can pass a whole object, so accessed fields alone
                    // do not describe the group's declared interface.
                    declaration["type"] = ResultShape(input.Type, includeValues: false);
                    return (JsonNode)declaration;
                }).ToArray()),
                ["body"] = "/groups/" + group.Id + "/body"
            }).ToArray()),
            ["publicOutputs"] = Outputs(plan.Root.Outputs),
            ["claims"] = new JsonObject { ["completedRequirements"] = Strings(PlanningCompactConstruction.CandidateCompletionClaims(state)),
                ["workflowComplete"] = candidate.Extension.Complete }
        };
        if (verification is not null) context["verification"] = verification;
        // Planning-time discovery is observable without a runtime lookup
        // task. Only link successful source pages to the exact resolved
        // contracts used by actions visible in this review.
        if (state.Discovery.Resolved.Count > 0 && state.Discovery.Pages.Count > 0)
        {
            var visible = actions.Select(action => action!["contract"]?.ToString()).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var pages = state.Discovery.Pages.Where(page => page.UnavailableReason is null && page.FailureId is null &&
                state.Discovery.Sources.Any(source => source.Id == page.SourceId));
            var contracts = PlanningCompactConstruction.DescriptorCandidates(state, pages)
                .Where(summary => summary.SourceId != "runtime" && state.Discovery.Resolved.Any(capability =>
                    PlanningDiscoveryContext.MatchesDescriptor(capability, summary)))
                .Select(summary => "contract:" + PlanningCompactConstruction.ContractIdentity(summary.Operation!.Id, summary.Operation.Version))
                .Where(visible.Contains).Order(StringComparer.Ordinal).ToArray();
            if (contracts.Length > 0)
                context["planningDiscovery"] = new JsonObject
                {
                    ["listedAndResolved"] = Strings(contracts),
                    ["meaning"] = "The planner discovered these exact contracts before execution. Distinguish tool discovery from any required runtime lookup, invocation or result."
                };
        }
        if (!global && context["businessBlock"] is not null && PlanningCompactConstruction.CandidateCompletesBlock(candidate))
        {
            context["claims"]!["completeBlock"] = true;
            var bound = plan.Root.Outputs.Select(output => output.Name).ToHashSet(StringComparer.Ordinal);
            var unbound = (state.Requirements?.Outputs ?? []).Where(output => output.Required && !bound.Contains(output.Name));
            context["claims"]!["unboundRequiredReturns"] = Strings(unbound.Select(output => output.Name));
        }
        if (!global && candidate.Hash == candidate.BaseHash && PlanningCompactConstruction.CandidateCompletesBlock(candidate) &&
            PlanningCompactConstruction.ImportedBaseline(state) is not null &&
            construction.Compact?.CurrentStep is { Kind: "close", Prerequisites.Count: > 0 } closure)
            context["reviewPrerequisites"] = new JsonArray(closure.Prerequisites.Select(note => (JsonNode)new JsonObject
            {
                ["need"] = note.Need, ["citedSources"] = Strings(note.EvidenceAddresses)
            }).ToArray());
        if (global)
            context["declaredPublicOutputs"] = new JsonArray((state.Requirements?.Outputs ?? [])
                .Select(output => (JsonNode)Declaration(output, completeType: true)).ToArray());
        if (plan.Choices.Count > 0)
            context["choices"] = new JsonArray(plan.Choices.Where(choice => global || actions.ToJsonString().Contains('"' + choice.Id + '"', StringComparison.Ordinal))
                .Select(choice => (JsonNode)new JsonObject { ["id"] = choice.Id, ["selected"] = choice.Selected,
                    ["value"] = Value(choice.Alternatives.SingleOrDefault(alternative => alternative.Id == choice.Selected)?.Value) }).ToArray());
        if (candidate.Extension.BoundaryTransitions is { Count: > 0 } transitions)
        {
            var type = PlanningJsonContext.Default.ListPlanningConstructionBoundaryTransition;
            if (compact.CurrentStep?.BoundaryTransitions is { } validated && JsonNode.DeepEquals(
                PlanningConstruction.Node(transitions, type), PlanningConstruction.Node(validated, type)))
            {
                context["claims"]!["validatedBoundaryTransitions"] = new JsonArray(transitions.Select(transition => (JsonNode)new JsonObject
                {
                    ["scope"] = transition.Scope, ["closeScope"] = transition.CloseScope, ["outputs"] = Outputs(transition.Outputs)
                }).ToArray());
                if (candidate.Extension.CloseScopes.Count > 0)
                    context["claims"]!["candidateClosedScopes"] = Strings(candidate.Extension.CloseScopes);
            }
            else context["claims"]!["results"] = Outputs(transitions.SelectMany(transition => transition.Outputs));
        }
        if (global && PlanningSessionCreation.CompactWire(state))
        {
            if (RecordedSequence(plan) is { } sequence)
            {
                if (construction.Compact?.CurrentStep?.RecordedRule is { } rule && rule.Count == plan.Root.Tasks.Count &&
                    PlanningCompactConstruction.MatchesRule(state, plan, rule))
                    sequence["verifiedRule"] = RuleProjection(rule);
                context["recordedSequence"] = sequence;
            }
            if (verification is not null)
            {
                var start = verification["offset"]!.GetValue<int>();
                var end = verification["end"]!.GetValue<int>();
                var total = verification["total"]!.GetValue<int>();
                verification["assignment"] = new JsonObject
                {
                    ["responsibility"] = end == total ? "assigned_rows_and_final_composition" : "assigned_rows_only",
                    ["assignedFrom"] = start + 1, ["assignedThrough"] = end,
                    ["earlierRows"] = start, ["rowsAwaitingLaterReview"] = total - end
                };
            }
        }
        if (construction.Evidence is { Count: > 0 } evidence)
            context["evidence"] = new JsonObject(evidence.Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, Evidence(pair.Value))));
        return context;

        void Include(string id) { if (selected.Add(id)) pending.Enqueue(id); }
        static bool InGroup(TaskPlanSymbols.Scope scope)
        {
            for (var current = scope; current is not null; current = current.Parent)
                if (current.Path.StartsWith("/groups/", StringComparison.Ordinal)) return true;
            return false;
        }
    }

    internal static JsonObject RuleProjection(PlanningRecordedRule rule) =>
        rule.Operator == PlanningCompactConstruction.ListedOperator
        ? new JsonObject { ["operator"] = rule.Operator, ["firstIndex"] = rule.FirstIndex, ["checkedOccurrences"] = rule.Count,
            ["operand"] = new JsonObject { ["kind"] = "item", ["order"] = "left_to_right",
                ["mapping"] = "Each position uses the exact operator symbol and unsigned operand in the unique original list. + add, - subtract, * multiply, / divide, % remainder." } }
        : new JsonObject { ["source"] = rule.Source, ["operator"] = rule.Operator,
            ["firstIndex"] = rule.FirstIndex, ["operand"] = Value(rule.Operand),
            ["checkedOccurrences"] = rule.Count };

    // Describe only a mechanically verified, unconditional chain. A model
    // must still check the initial value and each operand against the source.
    internal static JsonObject? RecordedSequence(TaskPlan plan)
    {
        if (plan.Root.Tasks is not { Count: > 0 } tasks || plan.Groups.Count + plan.Root.Always.Count + plan.Choices.Count > 0 ||
            plan.Root.Outputs is not [{ Name: var name, Value: { Kind: "output", Source: var source, Port: "result" } }] ||
            source != tasks[^1].Id) return null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var first = tasks[0].Outputs.FirstOrDefault()?.Value;
        if (first?.Kind is not ("arithmetic" or "string_operation")) return null;
        var text = first.Kind == "string_operation";
        bool Literal(TaskValue value) => text ? value is { Kind: "string", Text: not null } :
            value is { Kind: "number", NumberToken: not null };
        JsonNode? Token(TaskValue value) => text ? JsonValue.Create(value.Text) : value.NumberToken!.DeepClone();
        for (var index = 0; index < tasks.Count; index++)
        {
            var task = tasks[index];
            if (string.IsNullOrEmpty(task.Id) || !seen.Add(task.Id) ||
                task is not { Kind: "value", PreserveStep: true, DependsOn.Count: 0, Inputs.Count: 0,
                    Requires: null, Condition: null, Body: null, Otherwise: null, Branches.Count: 0,
                    Outputs: [{ Name: "result", Value: { Kind: var kind, Items: [var left, var right] } }] } ||
                kind != first.Kind || !Literal(right) || text && task.Outputs[0].Value.Text != "concat")
                return null;
            if (index == 0 ? !Literal(left) :
                left is not { Kind: "output", Port: "result" } || left.Source != tasks[index - 1].Id) return null;
        }
        return new JsonObject
        {
            ["distinctTasks"] = tasks.Count, ["initial"] = Token(first.Items[0]),
            ["firstOperator"] = tasks[0].Outputs[0].Value.Text,
            ["firstRightOperand"] = Token(first.Items[1]),
            ["everyLinkVerified"] = true, ["callerOutput"] = name,
            ["returnedTask"] = source, ["returnedPosition"] = tasks.Count
        };
    }

    // Port uses are facts about expressions, independent of task labels,
    // type compatibility and declaration order. Leave guards, ordering and
    // transformations in the complete task view beside this navigation index.
    internal static JsonObject ReadFlow(TaskPlan plan, bool includeOrder = false, IReadOnlyList<PlanTask>? visible = null,
        JsonArray? reviewActions = null)
    {
        var arguments = new JsonArray();
        var returns = new JsonArray();
        var tasks = visible ?? plan.Root.Tasks;
        var textPorts = new HashSet<(string Task, string Direction, string Port)>();
        foreach (var action in (reviewActions ?? []).OfType<JsonObject>().Where(a => a["effect"]?.ToString() == "read"))
            foreach (var port in action["ports"]!.AsArray().OfType<JsonObject>().Where(p => p["type"]?.ToString() == "string"))
                textPorts.Add((action["id"]!.ToString(), port["direction"]!.ToString(), port["name"]!.ToString()));
        var check = 0;
        foreach (var task in tasks)
            foreach (var input in task.Inputs)
                AddLinks(arguments, input, task.Id);
        foreach (var output in plan.Root.Outputs) AddLinks(returns, output, null);
        return new() { ["invocations"] = tasks.Count(t => t.Operation is not null), ["argumentLinks"] = arguments, ["returnLinks"] = returns };

        void AddLinks(JsonArray links, TaskOutput binding, string? consumer)
        {
            var operand = 0;
            var ordered = includeOrder && binding.Value is { Kind: "string_operation", Text: "concat" } &&
                binding.Value.Items.All(v => v.Kind is "output" or "string");
            var singleObservation = ordered && binding.Value.Items.Count(v => v.Kind == "output") == 1;
            foreach (var value in ordered ? binding.Value.Items : TaskPlanCompiler.Values(binding.Value))
            {
                operand++;
                if (value is not { Kind: "output", Source: { } source }) continue;
                var link = new JsonObject { ["source"] = source, ["port"] = value.Port };
                if (consumer is null) link["output"] = binding.Name;
                else
                {
                    link["consumer"] = consumer;
                    link["argument"] = binding.Name;
                    if (includeOrder && binding.Value == value) link["unchanged"] = true;
                    if (ordered)
                    {
                        link["operand"] = operand;
                        if (operand == 2 && binding.Value.Items[0].Kind == "string")
                            link["prefix"] = binding.Value.Items[0].Text;
                        if (operand == binding.Value.Items.Count - 1 && binding.Value.Items[^1].Kind == "string")
                            link["suffix"] = binding.Value.Items[^1].Text;
                    }
                    // Only a single unmodified observation surrounded by literals
                    // admits an exact before/after comparison. Never infer the
                    // whole expression from a partial list of referenced ports.
                    if (textPorts.Contains((consumer, "input", binding.Name)) && value.Port is { } port &&
                        textPorts.Contains((source, "output", port)) &&
                        (binding.Value == value || singleObservation))
                    {
                        link["check"] = ++check;
                        if (operand > 1)
                            link["prefix"] = string.Concat(binding.Value.Items.Take(operand - 1).Select(v => v.Text));
                        if (ordered && operand < binding.Value.Items.Count)
                            link["suffix"] = string.Concat(binding.Value.Items.Skip(operand).Select(v => v.Text));
                    }
                }
                links.Add((JsonNode)link);
            }
        }
    }

    private static JsonObject Action(PlanTask task, string scope, ILookup<string, string?> consumed, ILookup<string, PlanningCapability> contracts)
    {
        var result = new JsonObject { ["id"] = task.Id, ["kind"] = task.Kind, ["scope"] = scope, ["evidence"] = "task:" + task.Id };
        if (task.DependsOn.Count > 0) result["after"] = Strings(task.DependsOn);
        if (task.Requires is not null) result["requires"] = Value(task.Requires);
        if (task.Inputs.Count > 0) result["arguments"] = Outputs(task.Inputs);
        if (task.Outputs.Count > 0) result["outputs"] = Outputs(task.Outputs);
        if (task.Condition is not null) result["condition"] = Value(task.Condition);
        if (task.Group is not null) result["group"] = task.Group;
        if (task is { Kind: "value", PreserveStep: true }) result["runtimeResult"] = "distinct step with recorded output";
        if (task.Kind == "transform")
        {
            result["mode"] = task.Mode ?? "interpret";
            result["instruction"] = task.Objective;
            result["result"] = ResultShape(task.ResultType);
            if (task.Each is not null) result["each"] = JsonSerializer.SerializeToNode(task.Each, PlanningJsonContext.Default.TaskExtractionEach);
        }
        if (task.Kind == "foreach")
        {
            result["items"] = Value(task.Items); result["parallel"] = task.Parallel;
            result["maxItems"] = task.MaxItems; result["maxConcurrency"] = task.MaxConcurrency;
        }
        if (task.Kind == "parallel") result["maxConcurrency"] = task.MaxConcurrency;
        if (task.Operation is { } operationId)
        {
            if (contracts[operationId].DistinctBy(capability => (capability.Id, capability.Version)).ToArray() is not [var capability])
                throw new PlanningConflictException("Business review requires one exact original operation contract.");
            var operation = TaskOperations.Describe(capability);
            result["operation"] = operationId; result["effect"] = capability.EffectKind;
            result["meaning"] = operation.Description;
            if (capability.InputSchema["description"] is { } inputMeaning) result["inputMeaning"] = inputMeaning.DeepClone();
            if (capability.OutputSchema["description"] is { } outputMeaning) result["outputMeaning"] = outputMeaning.DeepClone();
            var identity = PlanningCompactConstruction.ContractIdentity(operation.Id, operation.Version);
            result["contract"] = "contract:" + identity;
            result["outputDirectory"] = "port-page:" + identity + ":/output:0";
            if (capability.FixedInput.Count > 0) result["fixedArguments"] = capability.FixedInput.DeepClone();
            if (capability.RequestBindings.Count > 0)
                result["boundArguments"] = new JsonArray(capability.RequestBindings.Select(binding => (JsonNode)new JsonObject
                    { ["path"] = binding.Path, ["value"] = binding.Value?.DeepClone() }).ToArray());
            var ports = operation.Inputs.Where(port => task.Inputs.Any(argument => argument.Name == port.Name) || port.Schema.ContainsKey("default"))
                .Select(port => Port(port, "input")).Concat(operation.Outputs.Where(port => consumed[task.Id].Contains(port.Name)).Select(port => Port(port, "output")));
            result["ports"] = new JsonArray(ports.Select(port => (JsonNode)port).ToArray());
        }
        return result;
    }

    internal static HashSet<string> ReviewedTaskIds(PlanningSession state, bool global, TaskPlanSymbols? symbols = null)
    {
        var construction = state.Construction!;
        var candidate = construction.Candidate!;
        symbols ??= new TaskPlanSymbols(candidate.Plan);
        var selected = global ? symbols.Tasks.Keys.ToHashSet(StringComparer.Ordinal)
            : candidate.TaskIds.ToHashSet(StringComparer.Ordinal);
        if (!global)
        {
            if (PlanningCompactConstruction.ReviewsDependencyCompletion(state, candidate))
                selected.UnionWith(construction.Compact!.CurrentStep!.DependencyTaskIds);
            if (PlanningCompactConstruction.CandidateCompletesBlock(candidate) && candidate.Hash == candidate.BaseHash &&
                construction.Compact?.CurrentStep is { Kind: "close" } step && step.BaseHash == candidate.BaseHash &&
                PlanningCompactConstruction.ImportedBaseline(state) is { } imported)
                selected.UnionWith(step.DependencyTaskIds.Intersect(imported.TaskIds.Except(imported.InvalidatedTaskIds, StringComparer.Ordinal),
                    StringComparer.Ordinal).Where(symbols.Tasks.ContainsKey));
            var closed = candidate.Extension.CloseScopes.ToHashSet(StringComparer.Ordinal);
            foreach (var scope in symbols.Scopes.Where(scope => closed.Contains(scope.Path)))
                selected.UnionWith(TaskPlanRevisions.Tasks(scope.Source).Select(task => task.Id));
            var closingRequirements = PlanningCompactConstruction.CandidateCompletionClaims(state).ToHashSet(StringComparer.Ordinal);
            foreach (var checkpoint in construction.Checkpoints.Where(checkpoint => checkpoint.Fragment["businessReviewPending"]?.GetValue<bool>() == true &&
                (checkpoint.RequirementIds.Any(closingRequirements.Contains) || closed.Contains(checkpoint.Step?.Scope ?? "") ||
                    PlanningCompactConstruction.CandidateCompletesBlock(candidate) && checkpoint.Step?.BlockId is { } block && block == construction.Compact!.CurrentBlockId)))
                selected.UnionWith(checkpoint.TaskIds);
        }
        return selected;
    }

    private static JsonObject Port(OperationPort port, string direction)
    {
        var result = new JsonObject { ["name"] = port.Name, ["direction"] = direction };
        foreach (var key in new[] { "description", "title", "default", "const", "enum" })
            if (port.Schema[key] is { } value) result[key] = value.DeepClone();
        if (port.Schema["type"] is { } type) result["type"] = type.DeepClone();
        return result;
    }

    private static JsonObject Declaration(TaskInput input, IEnumerable<TaskValue>? values = null, string? evidence = null, bool completeType = false)
    {
        var result = new JsonObject { ["name"] = input.Name, ["type"] = completeType ? ResultShape(input.Type) : Type(input.Type), ["required"] = input.Required };
        if (input.Default is not null) result["default"] = Value(input.Default);
        if (evidence is not null) result["evidence"] = evidence;
        if (values is not null)
        {
            var fields = new JsonArray();
            foreach (var value in values.Where(value => value.Kind == "field"))
            {
                var path = new List<string>();
                var source = value;
                while (source.Kind == "field" && source.Items.Count == 1 && source.Port is { } field)
                { path.Insert(0, field); source = source.Items[0]; }
                if (source.Kind != "input" || source.Source != input.Name) continue;
                var type = input.Type;
                foreach (var field in path) { type = type.Fields.SingleOrDefault(item => item.Name == field)?.Type; if (type is null) break; }
                if (type is not null) fields.Add((JsonNode)new JsonObject { ["path"] = Strings(path), ["type"] = Type(type) });
            }
            if (fields.Count > 0) result["accessedFields"] = new JsonArray(fields.DistinctBy(field => field!.ToJsonString()).Select(field => field!.DeepClone()).ToArray());
        }
        return result;
    }

    // Extraction/interpretation targets are executable behavior, unlike an
    // unrelated input schema. Keep their complete semantic field structure.
    private static JsonNode? ResultShape(TaskType? type, bool includeValues = true)
    {
        if (type is null) return null;
        var result = Type(type)!.AsObject();
        // TaskPlanCompiler.TypeSchema always closes a declared business object.
        if (type.Kind == "object") result["additionalProperties"] = false;
        if (includeValues && type.Enum is { } alternatives) result["enum"] = Strings(alternatives);
        if (type.Items is { } item) result["items"] = ResultShape(item, includeValues);
        if (type.Fields.Count > 0)
            result["fields"] = new JsonArray(type.Fields.Select(field =>
            {
                var value = new JsonObject { ["name"] = field.Name, ["required"] = field.Required, ["type"] = ResultShape(field.Type, includeValues) };
                if (includeValues && field.Default is not null) value["default"] = Value(field.Default);
                return (JsonNode)value;
            }).ToArray());
        return result;
    }

    private static JsonNode? Type(TaskType? type)
    {
        if (type is null) return null;
        var result = new JsonObject { ["kind"] = type.Kind, ["nullable"] = type.Nullable };
        if (type.Items is { } item) result["items"] = new JsonObject { ["kind"] = item.Kind, ["nullable"] = item.Nullable };
        if (type.MinItems is { } minimum) result["minItems"] = minimum;
        if (type.MaxItems is { } maximum) result["maxItems"] = maximum;
        return result;
    }
    private static JsonNode? Value(TaskValue? value) => value is null ? null : PlanningJsonTransport.TaskPlanPart(
        JsonSerializer.SerializeToNode(value, PlanningJsonContext.Default.TaskValue), compactReviewedArrays: true);
    private static JsonArray Outputs(IEnumerable<TaskOutput> outputs) => new(outputs.Select(output => (JsonNode)new JsonObject
        { ["name"] = output.Name, ["value"] = Value(output.Value) }).ToArray());
    private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());

    // Explicit retrieval is preserved. An exact schema requested by the Judge is
    // evidence, rather than an excuse to inject the whole catalog by default.
    private static JsonNode? Evidence(JsonNode? evidence) => evidence?.DeepClone();
}
