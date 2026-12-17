using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

[Flags]
internal enum TaskDependency
{
    Order = 1, Data = 2, Control = 4, Scope = 8, Resource = 16, Effect = 32
}

// A transient reverse index over the compiler's lexical symbols. Boundary
// invalidation propagates out of a control without deleting its other children.
internal sealed class TaskPlanDependencies
{
    private readonly TaskPlanSymbols _symbols;
    private readonly Dictionary<string, Dictionary<string, TaskDependency>> _consumers = new(StringComparer.Ordinal);

    internal TaskPlanDependencies(TaskPlanSymbols symbols, PlanningCatalog? catalog = null)
    {
        _symbols = symbols;
        var calls = symbols.Tasks.Values.Where(site => site.Task.Group is not null)
            .ToLookup(site => site.Task.Group!, site => site.Task.Id, StringComparer.Ordinal);
        var contracts = catalog?.Capabilities.ToLookup(c => TaskOperations.Describe(c).Id, StringComparer.Ordinal);
        foreach (var (task, scope) in symbols.Tasks.Values)
        {
            var contract = task.Operation is { } op ? contracts?[op].FirstOrDefault() : null;
            var effect = task.Kind is "operation" or "call" && contract?.EffectKind is not ("none" or "read");
            foreach (var id in task.DependsOn)
                Add(id, task.Id, effect ? TaskDependency.Order | TaskDependency.Effect : TaskDependency.Order);
            var resources = contract?.ArtifactContract is null ? null : TaskOperations.ArtifactPorts(contract)["consumes"]?.AsArray()
                .Select(port => port!["port"]!.ToString()).ToHashSet(StringComparer.Ordinal);
            foreach (var input in task.Inputs)
                Bind(input.Value, task.Id, resources?.Contains(input.Name) == true
                    ? TaskDependency.Data | TaskDependency.Resource : TaskDependency.Data);
            foreach (var output in task.Outputs) Bind(output.Value, task.Id, TaskDependency.Data);
            Bind(task.Requires, task.Id, TaskDependency.Control);
            Bind(task.Condition, task.Id, TaskDependency.Control);
            Bind(task.Items, task.Id, TaskDependency.Control | TaskDependency.Data);
            if (scope.Owner is { } owner) Add(owner.Id, task.Id, TaskDependency.Scope);
            if (scope.Group is { } group)
                foreach (var call in calls[group.Id]) Add(task.Id, call, TaskDependency.Control);
        }
        foreach (var scope in symbols.Scopes)
            foreach (var output in scope.Source.Outputs)
                foreach (var value in TaskPlanCompiler.Values(output.Value))
                    if (value.Kind is "output" or "present" && value.Source is { } id && scope.Owner is { } owner)
                        (_exports.TryGetValue(id, out var list) ? list : _exports[id] = []).Add(owner.Id);

        void Bind(TaskValue? binding, string consumer, TaskDependency kind)
        {
            if (binding is null) return;
            foreach (var value in TaskPlanCompiler.Values(binding))
                if (value.Kind is "output" or "present" && value.Source is { } id)
                    Add(id, consumer, value.Kind == "present" ? TaskDependency.Control : kind);
        }
        void Add(string producer, string consumer, TaskDependency kind)
        {
            if (!_consumers.TryGetValue(producer, out var targets)) _consumers.Add(producer, targets = new(StringComparer.Ordinal));
            targets[consumer] = targets.GetValueOrDefault(consumer) | kind;
        }
    }

    private readonly Dictionary<string, List<string>> _exports = new(StringComparer.Ordinal);

    internal IEnumerable<KeyValuePair<string, TaskDependency>> Consumers(string producer) =>
        _consumers.TryGetValue(producer, out var targets) ? targets : [];

    internal (HashSet<string> Affected, HashSet<string> Unavailable) Impact(IEnumerable<string> seeds, bool includeOrder = true)
    {
        var affected = new HashSet<string>(StringComparer.Ordinal);
        var unavailable = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<(string Id, bool Boundary)>();
        foreach (var seed in seeds) Include(seed);
        while (pending.TryDequeue(out var item))
        {
            foreach (var (consumer, kind) in Consumers(item.Id))
            {
                if (kind == TaskDependency.Scope && item.Boundary) continue;
                if (!includeOrder && (kind & ~(TaskDependency.Order | TaskDependency.Effect)) == 0) continue;
                Include(consumer);
            }
            if (_exports.TryGetValue(item.Id, out var owners))
                foreach (var owner in owners) Boundary(owner);
        }
        return (affected, unavailable);

        void Include(string id)
        {
            if (!affected.Add(id)) return;
            unavailable.Add(id);
            pending.Enqueue((id, false));
            if (_symbols.Tasks[id].Scope.Owner is { } owner) Boundary(owner.Id);
        }
        void Boundary(string id)
        {
            if (!unavailable.Add(id)) return;
            pending.Enqueue((id, true));
            if (_symbols.Tasks[id].Scope.Owner is { } owner) Boundary(owner.Id);
        }
    }
}
