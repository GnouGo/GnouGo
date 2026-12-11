using System.Text.Json;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal sealed record TaskConstructionValidation(IReadOnlyList<PlanningDiagnostic> Diagnostics,
    IReadOnlyDictionary<string, IReadOnlyList<TaskPlanCompiler.RepairSource>> Interfaces);

public sealed partial class TaskPlanCompiler
{
    private string PublicOutputMismatch(TaskValue? value, TaskInput declaration, PlanningRequest request)
    {
        if (value is { Kind: "output", Source: { } source, Port: { } port } &&
            _symbols.Tasks.TryGetValue(source, out var producer) && producer.Task.Kind == "conditional" &&
            !PlanningClarifications.OutputFits(request, new() { ["type"] = "null" }, declaration))
        {
            foreach (var (name, branch) in new[] { ("body", producer.Task.Body), ("otherwise", producer.Task.Otherwise) })
                if (branch?.Outputs.Any(output => output.Name == port && output.Value.Kind == "null") == true)
                    return $"The public output '{declaration.Name}' requires a value of type '{declaration.Type.Kind}'. " +
                        $"The conditional export at /tasks/{source}/{name}/outputs/{port} supplies null. Check both branch results before binding this output.";
        }
        return "The bound value must fit the declared public output, including nested field types, required fields and the extra-field policy. Set a compatible producer schema or project the declared fields.";
    }

    // Construction metadata is not an executable representation. Validate every
    // concrete binding with the ordinary semantic engine; only unfinished branch
    // interfaces are deferred, and their container results remain unavailable.
    internal static TaskConstructionValidation ValidateConstruction(TaskPlan plan, PlanningCatalog catalog, PlanningRequest request,
        IReadOnlySet<string> openScopes, IReadOnlyDictionary<string, IReadOnlyList<TaskValue>>? requestedInterfaces = null,
        IReadOnlyDictionary<string, IReadOnlyList<TaskValue>>? requestedBindings = null, IReadOnlyList<TaskInput>? declaredOutputs = null)
    {
        var compiler = new TaskPlanCompiler
        {
            _plan = plan, _symbols = new(plan), _catalog = catalog,
            _advisoryOptimization = PlanningTokenThresholds.OptimizationAdvisory(request),
            _constructionUnavailable = new(StringComparer.Ordinal),
            _constructionAllowsUnboundChoices = openScopes.Count > 0
        };
        var findings = new List<PlanningDiagnostic>();
        var interfaces = new Dictionary<string, IReadOnlyList<RepairSource>>(StringComparer.Ordinal);
        if (compiler._symbols.InvalidIds.Count > 0)
            return new(IdentityDiagnostics(plan), interfaces);
        var scopes = compiler._symbols.Scopes;
        foreach (var path in openScopes)
        {
            var matches = scopes.Where(s => s.Path == path).ToArray();
            if (matches.Length != 1)
            {
                findings.Add(new("TASK_CONSTRUCTION_SCOPE", path, "An open construction scope must name exactly one existing semantic scope."));
                continue;
            }
            for (var current = matches[0]; current is not null; current = current.Parent)
            {
                if (!openScopes.Contains(current.Path))
                    findings.Add(new("TASK_CONSTRUCTION_SCOPE", current.Path, "A scope cannot close while a descendant construction scope remains open."));
                if (current.Owner is { } owner) compiler._constructionUnavailable.Add(owner.Id);
            }
        }
        // A reusable group's unfinished descendants also withhold its callers and
        // the enclosing containers, including calls through another group.
        bool changed;
        do
        {
            changed = false;
            foreach (var (task, scope) in compiler._symbols.Tasks.Values.Where(t => t.Task.Kind == "call"))
            {
                var group = plan.Groups.SingleOrDefault(g => g.Id == task.Group);
                if (group is null || !openScopes.Contains("/groups/" + group.Id + "/body") &&
                    !TaskPlanRevisions.Tasks(group.Body).Any(t => compiler._constructionUnavailable.Contains(t.Id))) continue;
                changed |= compiler._constructionUnavailable.Add(task.Id);
                for (var current = scope; current is not null; current = current.Parent)
                    if (current.Owner is { } owner) changed |= compiler._constructionUnavailable.Add(owner.Id);
            }
        } while (changed);

        if (requestedInterfaces is not null)
        {
            var references = requestedInterfaces.Values.Sum(v => (long)v.Count);
            var advisory = PlanningTokenThresholds.OptimizationAdvisory(request);
            if (advisory && requestedInterfaces.Count > 8)
                PlanningTokenThresholds.Warn("construction_interfaces", "frontier_scopes", requestedInterfaces.Count, 8);
            if (advisory && references > 128)
                PlanningTokenThresholds.Warn("construction_interfaces", "boundary_references", references, 128);
            if (!advisory && (requestedInterfaces.Count > 8 || references > 128))
                findings.Add(new("TASK_INTERFACE_LIMIT", "/construction/interfaces", "Request at most eight frontier scopes and 128 exact boundary references at once."));
            foreach (var path in requestedInterfaces.Keys)
                if (!scopes.Any(s => s.Path == path || s.Path + "/always" == path))
                    findings.Add(new("TASK_CONSTRUCTION_SCOPE", path, "A requested interface must identify an existing scope or its finalizer frontier."));
        }
        if (findings.Count > 0) return new(findings, interfaces);

        findings.AddRange(compiler.Preflight(inspect: (path, scope) =>
        {
            if (path == "/root/outputs" && declaredOutputs is not null)
                foreach (var declaration in declaredOutputs)
                    if (scope.Exports.TryGetValue(declaration.Name, out var bound) && !PlanningClarifications.OutputFits(request, bound.Schema, declaration))
                        findings.Add(new("REQUIREMENTS_OUTPUTS_CHANGED", path + "/" + declaration.Name + "/value",
                            compiler.PublicOutputMismatch(plan.Root.Outputs.FirstOrDefault(output => output.Name == declaration.Name)?.Value, declaration, request)));
            if (requestedBindings?.TryGetValue(path, out var bindings) == true)
                Capture(path, scope, bindings);
        }, inspectFrontier: (path, scope) =>
        {
            if (requestedInterfaces is null || !requestedInterfaces.TryGetValue(path, out var requested)) return;
            Capture(path, scope, requested);
        }));
        if (findings.Count == 0)
            findings.AddRange(compiler.AssertionContradictions());
        if (findings.Count > 0) interfaces.Clear();
        return new(findings, interfaces);

        void Capture(string path, Scope scope, IReadOnlyList<TaskValue> requested)
        {
            var visible = new List<RepairSource>();
            foreach (var value in requested)
            {
                var saved = compiler._location; compiler._location = path + "/outputs";
                try
                {
                    var bound = compiler.Value(value, scope);
                    visible.Add(new(JsonSerializer.SerializeToNode(value, PlanningJsonContext.Default.TaskValue)!
                        .Deserialize(PlanningJsonContext.Default.TaskValue)!, bound.Schema.DeepClone().AsObject()));
                }
                catch (InvalidTask) { /* Unavailable references are not frontier interfaces. */ }
                catch (UnavailableValue) { }
                finally { compiler._location = saved; }
            }
            interfaces[path] = visible;
        }
    }
}
