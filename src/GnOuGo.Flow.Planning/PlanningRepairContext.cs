using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

// Read-only slices of the host-owned plan. Context inclusion never grants edits.
internal static class PlanningRepairContext
{
    internal sealed record Selection(TaskPlanSymbols Symbols, HashSet<string> EditableTasks, HashSet<string> Tasks, HashSet<string> Scopes,
        HashSet<string> IterationProducers);
    private static Selection Select(PlanningSession state)
    {
        var symbols = new TaskPlanSymbols(state.Plan!);
        var editable = state.RevisionScope.Select(p => p.Split('/')).Where(p => p.Length >= 3 && p[1] == "tasks")
            .Select(p => p[2]).Where(symbols.Tasks.ContainsKey).ToHashSet(StringComparer.Ordinal);
        var tasks = editable.ToHashSet(StringComparer.Ordinal); var scopes = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<(string Id, string? Port, bool Collection)>();
        var iterationProducers = new HashSet<string>(StringComparer.Ordinal);
        void Scope(TaskPlanSymbols.Scope? scope)
        {
            for (; scope is not null; scope = scope.Parent)
            {
                scopes.Add(scope.Path);
                if (scope.Owner is { } owner) tasks.Add(owner.Id);
            }
        }
        void References(TaskValue value, bool collection = false)
        {
            // Selecting a named control/value export from its whole result is the
            // same reference as selecting that port directly. Do not pull siblings.
            if (collection && value is { Kind: "field", Port: { } port, Items: [{ Kind: "output", Source: { } id, Port: null }] } &&
                symbols.Tasks.TryGetValue(id, out var source) && source.Task.Kind is "value" or "sequence" or "conditional" or "foreach" or "parallel")
            {
                Producer(id, port, collection);
                return;
            }
            if (value is { Kind: "output" or "present", Source: { } producer }) Producer(producer, value.Port, collection);
            foreach (var item in value.Items) References(item, collection);
            foreach (var member in value.Members) References(member.Value, collection);
        }
        void Producer(string id, string? port, bool collection = false)
        {
            if (!symbols.Tasks.TryGetValue(id, out var site) || !visited.Add((id, port, collection))) return;
            if (collection) iterationProducers.Add(id);
            else { tasks.Add(id); Scope(site.Scope); }
            // Typed operations/transforms already declare their result contracts.
            // Follow only forwarding/assembly and scope exports, not execution chains.
            if (!collection && PlanningSessionCreation.CompactWire(state) &&
                site.Task is { Kind: "value", PreserveStep: true, Outputs: [{ Value.Kind: "arithmetic" or "string_operation" }] })
                return;
            if (site.Task.Kind == "value")
                foreach (var output in site.Task.Outputs.Where(o => port is null || o.Name == port)) Forward(output, site.Scope);
            foreach (var child in symbols.Scopes.Where(s => s.Owner == site.Task))
            {
                if (!collection) scopes.Add(child.Path);
                foreach (var output in child.Source.Outputs.Where(o => port is null || o.Name == port)) Forward(output, child);
            }
            void Forward(TaskOutput output, TaskPlanSymbols.Scope scope)
            {
                // Show the actual assembly and its guarding declaration once. Pure
                // forwarding hops need only exact retrieval links in the request.
                if (collection && TaskPlanCompiler.Values(output.Value).Any(v => v.Kind == "item"))
                {
                    tasks.Add(id); scopes.Add(scope.Path);
                }
                References(output.Value, collection);
            }
        }
        foreach (var path in state.RevisionScope)
        {
            if (symbols.Values.TryGetValue(path, out var value))
            {
                Scope(value.Scope); References(value.Value);
                if (state.Diagnostics.Any(d => d.Required && d.Code == "TASK_INPUT_TYPE" && d.Location == path) &&
                    TaskPlanCompiler.Values(value.Value).Any(v => v.Kind == "item"))
                {
                    // The item belongs to the nearest lexical foreach. Its accepted
                    // collection may have been forwarded through several named exports.
                    var iteration = value.Scope;
                    while (iteration.Owner?.Kind != "foreach" && iteration.Parent is not null) iteration = iteration.Parent;
                    if (iteration.Owner is { Kind: "foreach", Items: { } items }) References(items, collection: true);
                }
            }
            foreach (var scope in symbols.Scopes.Where(s => path == s.Path + "/outputs" || path.StartsWith(s.Path + "/outputs/", StringComparison.Ordinal)))
            {
                Scope(scope);
                // A named export already has an exact symbol above. A whole
                // interface revision still requires all of its producers.
                if (path == scope.Path + "/outputs" || state.Construction is null)
                    foreach (var output in scope.Source.Outputs) References(output.Value);
            }
        }
        foreach (var id in editable)
        {
            var site = symbols.Tasks[id]; Scope(site.Scope);
            foreach (var value in site.Task.Inputs.Concat(site.Task.Outputs).Select(v => v.Value)) References(value);
            if (site.Task.Items is { } items) References(items);
            if (site.Task.Condition is { } condition) References(condition);
            if (site.Task.Requires is { } requires) References(requires);
            foreach (var dependency in site.Task.DependsOn) Producer(dependency, null);
        }
        if (PlanningSessionCreation.CompactWire(state))
        {
            // The same graph used for invalidation exposes immediate consumers
            // of edited inputs, conditions and results without granting more slots.
            if (editable.Count > 0)
            {
                var graph = new TaskPlanDependencies(symbols, state.Catalog);
                foreach (var target in editable.SelectMany(graph.Consumers).Select(edge => edge.Key).Distinct(StringComparer.Ordinal))
                    if (symbols.Tasks.TryGetValue(target, out var consumer))
                    {
                        tasks.Add(target);
                        Scope(consumer.Scope);
                    }
            }
        }
        // Producer constraints can affect other consumers. Include their contracts
        // without authorizing them or recursively retaining unrelated work.
        var changed = state.RevisionScope.Where(p => p.Contains("/resultType", StringComparison.Ordinal)).Select(p => p.Split('/')[2]).ToHashSet(StringComparer.Ordinal);
        var pending = new Queue<string>(changed);
        while (pending.TryDequeue(out var producer))
            foreach (var (path, site) in symbols.Values.Where(p => TaskPlanCompiler.Values(p.Value.Value).Any(v => v.Kind == "output" && v.Source == producer)))
            {
                Scope(site.Scope);
                if (path.Split('/') is ["", "tasks", var id, ..] && symbols.Tasks.TryGetValue(id, out var consumer))
                {
                    tasks.Add(id);
                    if (consumer.Task.Kind == "value" && changed.Add(id)) pending.Enqueue(id);
                }
                foreach (var boundary in symbols.Scopes.Where(s => s.Owner is not null && path.StartsWith(s.Path + "/outputs/", StringComparison.Ordinal)))
                    if (changed.Add(boundary.Owner!.Id)) pending.Enqueue(boundary.Owner.Id);
            }
        return new(symbols, editable, tasks, scopes, iterationProducers);
    }

    internal static JsonObject Build(PlanningSession state)
    {
        PlanningRepairPatch.Schema(state, PlanningRepairPatch.Template(state), out var slots, out var authority);
        return Build(state, slots, authority);
    }

    internal static JsonObject Build(PlanningSession state, IReadOnlyList<PlanningRepairPatch.Slot> slots, string authority)
    {
        var selection = Select(state); var symbols = selection.Symbols;
        var taskNodes = new JsonArray(); var scopeNodes = new JsonArray();
        var inputs = new HashSet<string>(StringComparer.Ordinal); var choices = new HashSet<string>(StringComparer.Ordinal);
        void Referenced(TaskValue value)
        {
            foreach (var v in TaskPlanCompiler.Values(value))
                if (v.Kind == "input" && v.Source is not null) inputs.Add(v.Source);
                else if (v.Kind == "choice" && v.Source is not null) choices.Add(v.Source);
        }
        var presentedTasks = state.Construction is null ? selection.Tasks : selection.EditableTasks.Concat(selection.Tasks.Except(selection.EditableTasks).Order(StringComparer.Ordinal).Take(16)).ToHashSet(StringComparer.Ordinal);
        // Preserve declaration order across numeric and opaque IDs in the repair view.
        IEnumerable<string> ordered = PlanningSessionCreation.CompactWire(state)
            ? symbols.Tasks.Keys.Where(presentedTasks.Contains) : presentedTasks.Order(StringComparer.Ordinal);
        foreach (var id in ordered)
        {
            var task = symbols.Tasks[id].Task;
            var node = JsonSerializer.SerializeToNode(task, PlanningJsonContext.Default.PlanTask)!.AsObject();
            node.Remove("body"); node.Remove("otherwise"); node.Remove("branches");
            node["scope"] = symbols.Tasks[id].Scope.Path;
            node["phase"] = symbols.Phase(id);
            if (state.RevisionScope.Contains("/tasks/" + id + "/dependsOn"))
                node["eligibleDependencies"] = new JsonArray(symbols.DependencyTargets(id).Select(d => (JsonNode?)JsonValue.Create(d)).ToArray());
            if (!selection.EditableTasks.Contains(id) && task.Kind is "operation" or "transform")
            {
                node.Remove("inputs");
                node["fixedInputs"] = PlanningJsonTransport.TaskPlanPart(JsonSerializer.SerializeToNode(task.Inputs.Where(i => IsLiteral(i.Value)).ToList(), PlanningJsonContext.Default.ListTaskOutput));
                // Each binds a named collection. Read-only references explain its
                // declaration without importing observed payloads or granting edits.
                if (task.Each is not null)
                    node["boundInputs"] = PlanningJsonTransport.TaskPlanPart(JsonSerializer.SerializeToNode(task.Inputs.Where(i => !IsLiteral(i.Value)).ToList(), PlanningJsonContext.Default.ListTaskOutput));
            }
            // A context task is not a replacement payload; omitted bodies stay host-owned.
            taskNodes.Add(PlanningJsonTransport.TaskPlanPart(node));
            foreach (var value in task.Inputs.Concat(task.Outputs).Select(o => o.Value)) Referenced(value);
            if (task.Items is { } items) Referenced(items);
            if (task.Requires is { } requires) Referenced(requires);
            if (task.Condition is { } condition) Referenced(condition);
        }
        foreach (var scope in symbols.Scopes.Where(s => selection.Scopes.Contains(s.Path)).OrderBy(s => s.Path, StringComparer.Ordinal))
        {
            var outputs = scope.Source.Outputs;
            if (state.Construction is not null && scope.Path == "/root" && outputs.Count > 8 &&
                !state.RevisionScope.Contains("/root/outputs"))
                outputs = outputs.Where(o => state.RevisionScope.Contains("/root/outputs/" + o.Name) ||
                    state.Diagnostics.Any(d => d.Required && d.Location == "/root/outputs/" + o.Name) ||
                    TaskPlanCompiler.Values(o.Value).Any(v => v.Source is { } id && selection.Tasks.Contains(id))).ToList();
            var node = new JsonObject { ["location"] = scope.Path,
                ["taskOrder"] = new JsonArray(scope.Source.Tasks.Where(t => state.Construction is null || presentedTasks.Contains(t.Id)).Select(t => (JsonNode?)JsonValue.Create(t.Id)).ToArray()),
                ["alwaysOrder"] = new JsonArray(scope.Source.Always.Where(t => state.Construction is null || presentedTasks.Contains(t.Id)).Select(t => (JsonNode?)JsonValue.Create(t.Id)).ToArray()),
                ["outputs"] = PlanningJsonTransport.TaskPlanPart(JsonSerializer.SerializeToNode(outputs, PlanningJsonContext.Default.ListTaskOutput)) };
            if (outputs.Count != scope.Source.Outputs.Count) node["outputCount"] = scope.Source.Outputs.Count;
            if (scope.Owner?.Kind == "foreach") node["items"] = PlanningJsonTransport.TaskPlanPart(JsonSerializer.SerializeToNode(scope.Owner.Items, PlanningJsonContext.Default.TaskValue));
            // Names of alternative ports are enough to discover an explicit binding;
            // full authoritative contracts accompany the relevant producers above.
            var portTasks = scope.Source.Tasks.Where(t => !selection.Tasks.Contains(t.Id));
            Dictionary<string, string>? adjacent = null;
            if (state.Construction is not null)
            {
                // Filtered taskOrder omits intervening declarations. Retain
                // exact adjacency for the immediate alternatives beside a
                // changed input without implying that any port is suitable.
                adjacent = scope.Source.Tasks.Zip(scope.Source.Tasks.Skip(1))
                    .Where(pair => selection.EditableTasks.Contains(pair.Second.Id))
                    .ToDictionary(pair => pair.First.Id, pair => pair.Second.Id, StringComparer.Ordinal);
                portTasks = portTasks.Where(t => adjacent.ContainsKey(t.Id)).Concat(portTasks.TakeLast(8))
                    .DistinctBy(t => t.Id).Take(8);
                node["taskCount"] = scope.Source.Tasks.Count; node["alwaysCount"] = scope.Source.Always.Count;
                if (PlanningSessionCreation.CompactWire(state))
                    node["taskPositions"] = new JsonArray(scope.Source.Tasks.Select((task, index) => (task, index))
                        .Where(row => presentedTasks.Contains(row.task.Id)).Select(row => (JsonNode?)JsonValue.Create(row.index + 1)).ToArray());
                node["originalEvidence"] = "scope:" + scope.Path; node["directoryEvidence"] = "page:tasks:0";
            }
            node["availablePorts"] = new JsonArray(portTasks.Select(t =>
            {
                var row = new JsonObject { ["task"] = t.Id,
                    ["ports"] = new JsonArray(Ports(t, state).Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()) };
                if (adjacent?.TryGetValue(t.Id, out var next) == true) row["immediatelyBefore"] = next;
                return (JsonNode)row;
            }).ToArray());
            scopeNodes.Add((JsonNode)node);
        }
        if (state.Diagnostics.Any(d => d.Required && d.Code == "TASK_ARTIFACT_BINDING" && state.RevisionScope.Contains(d.Location)))
        {
            var allowed = PlanningStructuralRepair.Catalog(state).Capabilities
                .ToDictionary(capability => TaskOperations.Id(capability), StringComparer.Ordinal);
            var availablePorts = scopeNodes.SelectMany(scope => scope!["availablePorts"]!.AsArray());
            var bytes = 0;
            foreach (var row in taskNodes.Concat(availablePorts).OfType<JsonObject>())
            {
                var task = symbols.Tasks[(row["id"] ?? row["task"])!.ToString()].Task;
                if (task.Kind == "operation" && task.Operation is { } operation && allowed.TryGetValue(operation, out var capability))
                    PlanningCompactConstruction.AddProducedArtifactPorts(row, capability, ref bytes);
            }
        }
        foreach (var path in state.RevisionScope)
        {
            if (path.Split('/') is ["", "inputs", var name, ..]) inputs.Add(name);
            if (path.Split('/') is ["", "choices", var id]) choices.Add(id);
        }
        var groups = state.Plan!.Groups.Where(g => selection.Scopes.Any(p => p.StartsWith("/groups/" + g.Id + "/", StringComparison.Ordinal)) ||
            state.RevisionScope.Any(p => p.StartsWith("/groups/" + g.Id + "/", StringComparison.Ordinal)) ||
            selection.Tasks.Any(id => symbols.Tasks[id].Task.Group == g.Id));
        var result = new JsonObject
        {
            ["version"] = PlanningRepairPatch.Version(state), ["authority"] = authority,
            ["editablePaths"] = state.EditablePaths is null ? null : new JsonArray(state.EditablePaths.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()),
            ["slots"] = new JsonArray(slots.Select(s => (JsonNode)new JsonObject { ["id"] = s.Id, ["location"] = s.Location, ["kind"] = s.Kind,
                ["actions"] = new JsonArray(s.Actions.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray()) }).ToArray()),
            ["tasks"] = taskNodes, ["scopes"] = scopeNodes,
            ["contracts"] = PlanningCompactConstruction.RepairContractEvidence(state, selection,
                slots is [{ Observations: not null } inputSlot] ? inputSlot.Location : null),
            ["inputs"] = PlanningJsonTransport.TaskPlanPart(JsonSerializer.SerializeToNode(state.Plan.Inputs.Where(i => inputs.Contains(i.Name)).ToList(), PlanningJsonContext.Default.ListTaskInput)),
            ["groups"] = new JsonArray(groups.Select(g => (JsonNode)new JsonObject { ["id"] = g.Id,
                ["inputs"] = PlanningJsonTransport.TaskPlanPart(JsonSerializer.SerializeToNode(g.Inputs, PlanningJsonContext.Default.ListTaskInput)) }).ToArray()),
            ["choices"] = JsonSerializer.SerializeToNode(state.Plan.Choices.Where(c => choices.Contains(c.Id)).ToList(), PlanningJsonContext.Default.ListPlanningChoice)
        };
        if (slots is [{ Observations: { } observations }])
            result["observations"] = new JsonArray(observations.Select(value => (JsonNode)new JsonObject
            {
                ["source"] = value.Source, ["port"] = value.Port,
                ["objective"] = symbols.Tasks[value.Source!].Task.Objective, ["evidence"] = "task:" + value.Source
            }).ToArray());
        if (selection.IterationProducers.Count > 0)
            result["producers"] = new JsonArray(selection.IterationProducers.Order(StringComparer.Ordinal).Select(id =>
                (JsonNode)new JsonObject { ["task"] = id, ["evidence"] = "task:" + id }).ToArray());
        if (state.Diagnostics.Any(d => d.Required && d.Code == "CONSTRUCTION_BUSINESS_REVIEW"))
        {
            var fallbackSlots = new JsonObject();
            foreach (var slot in slots)
            {
                if (!symbols.Values.TryGetValue(slot.Location, out var site) ||
                    !site.Path.StartsWith(site.Scope.Path + "/outputs/", StringComparison.Ordinal)) continue;
                for (var scope = site.Scope; scope is not null; scope = scope.Parent)
                {
                    if (scope.Owner is not { Kind: "conditional", Condition: { Kind: "predicate", Predicate: "and" } } owner ||
                        !ReferenceEquals(scope.Source, owner.Otherwise)) continue;
                    var condition = "/tasks/" + owner.Id + "/condition";
                    fallbackSlots[condition] ??= new JsonArray();
                    fallbackSlots[condition]!.AsArray().Add((JsonNode?)JsonValue.Create(slot.Id));
                }
            }
            if (fallbackSlots.Count != 0) result["fallbackOutputSlotsByCondition"] = fallbackSlots;
        }
        return result;
    }

    private static bool IsLiteral(TaskValue value) => value.Kind is "null" or "string" or "number" or "boolean" ||
        value.Kind == "object" && value.Members.All(m => IsLiteral(m.Value)) || value.Kind == "array" && value.Items.All(IsLiteral);

    internal static IEnumerable<string> Ports(PlanTask task, PlanningSession state)
    {
        if (task.Kind == "transform") return task.ResultType?.Fields.Select(f => f.Name) ?? [];
        if (task.Kind == "operation") return state.Catalog!.Capabilities.Concat(state.Discovery.Resolved).FirstOrDefault(c => TaskOperations.Id(c) == task.Operation) is { } cap
            ? TaskOperations.Describe(cap).Outputs.Select(o => o.Name) : [];
        if (task.Kind == "value") return task.Outputs.Select(o => o.Name);
        return (task.Body?.Outputs.Select(o => o.Name) ?? []).Concat(task.Branches.SelectMany(b => b.Outputs.Select(o => o.Name))).Distinct(StringComparer.Ordinal);
    }
}
