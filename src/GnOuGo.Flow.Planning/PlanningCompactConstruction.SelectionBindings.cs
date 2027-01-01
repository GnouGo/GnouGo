using System.Collections.Immutable;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    // Context and grammar share one displayed page; the compiler establishes
    // lexical availability. New fragment references retain ordinary TaskValue grammar.
    private static ImmutableArray<OfferedProducer> PresentedProducers(PlanningSession state, JsonObject page, TaskPlanSymbols symbols)
    {
        var offered = new Dictionary<string, HashSet<string?>>(StringComparer.Ordinal);
        void Collect(JsonNode? node)
        {
            if (node is JsonArray array) { foreach (var child in array) Collect(child); return; }
            if (node is not JsonObject obj) return;
            var id = (obj["task"] ?? obj["id"])?.ToString();
            if (id is not null && symbols.Tasks.ContainsKey(id))
            {
                if (!offered.TryGetValue(id, out var ports)) offered[id] = ports = new(StringComparer.Ordinal);
                if (obj["wholeResult"]?.GetValue<bool>() == true) ports.Add(null);
                foreach (var port in obj["ports"] as JsonArray ?? [])
                    if (port is JsonValue value && value.TryGetValue<string>(out var name)) ports.Add(name);
                foreach (var output in obj["outputs"] as JsonArray ?? [])
                    if (output is JsonObject declaration && declaration["name"]?.ToString() is { } name) ports.Add(name);
            }
            // Only descend into host-owned producer directories or actual task
            // declarations. Literal values, MCP schemas and old review prose can
            // contain arbitrary "id" or "ports" fields.
            foreach (var key in new[] { "items", "tasks", "always", "acceptedProgress", "declaration", "body", "otherwise", "branches" })
                Collect(obj[key]);
        }
        Collect(page["interfaces"]);
        Collect(page["requirements"]);
        Collect(page["acceptedRevision"]);
        foreach (var (address, entry) in page["evidence"] as JsonObject ?? [])
        {
            if (address.Split(':') is ["task" or "scope" or "requirement", ..] or
                ["page", "interfaces" or "tasks" or "task-ports" or "checkpoint-contribution" or "requirements", ..])
                Collect(entry);
        }
        // Extraction links already identify exact accepted producers. A model can
        // bind the previewed ports directly. The compiler still checks each scope.
        var interfacePages = (page["evidence"] as JsonObject ?? []).Where(pair => pair.Key.StartsWith("page:interfaces:", StringComparison.Ordinal))
            .Select(pair => pair.Value).Prepend(page["interfaces"]).OfType<JsonArray>();
        foreach (var row in interfacePages.SelectMany(entries => entries.OfType<JsonObject>()))
            foreach (var link in (row["extractedBy"] as JsonArray ?? []).OfType<JsonObject>())
                if (link["producer"]?.ToString() is { } id && symbols.Tasks.TryGetValue(id, out var site) &&
                    site.Task is { Kind: "transform", Mode: "extract" } && site.Scope.Path == row["scope"]?.ToString())
                {
                    if (!offered.TryGetValue(id, out var ports)) offered[id] = ports = new(StringComparer.Ordinal);
                    foreach (var port in link["ports"] as JsonArray ?? []) ports.Add(port!.GetValue<string>());
                }
        // An exact contract port page has an operation identity, not a task ID.
        // Join it only to already displayed producers of that original operation.
        foreach (var (address, node) in page["evidence"] as JsonObject ?? [])
        {
            if (!address.StartsWith("port-page:", StringComparison.Ordinal) || node?["direction"]?.ToString() != "/output") continue;
            if (!JsonNode.DeepEquals(node, LoadContractEvidence(state, address, recordSchemaSelection: false)))
                PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "The displayed original port page is stale.");
            foreach (var producer in offered.Where(pair => symbols.Tasks[pair.Key].Task.Kind == "operation" &&
                symbols.Tasks[pair.Key].Task.Operation == node!["id"]!.ToString()))
                foreach (var port in node!["items"]!.AsArray()) producer.Value.Add(port!["name"]!.ToString());
        }
        return [.. offered.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new OfferedProducer(pair.Key, [.. pair.Value.Order(StringComparer.Ordinal)]))];
    }

    private static ImmutableDictionary<(string Scope, int Checkpoint), ScopeBindings> ResolveBindings(
        PlanningSession state, JsonObject page, TaskPlanSymbols symbols, ImmutableArray<string> scopes)
    {
        var plan = state.Plan ?? PlanningConstruction.InitialPlan(state);
        var offered = PresentedProducers(state, page, symbols);
        var bindings = ImmutableDictionary.CreateBuilder<(string Scope, int Checkpoint), ScopeBindings>();
        var resumeType = State(state).SuspendedSteps?.LastOrDefault(Active)?.Prerequisite.ExpectedType;
        var resumeContract = resumeType is null ? null : TaskPlanCompiler.TypeSchema(resumeType, state.Request);
        var emptyObject = PlanningSchemas.Type("object"); emptyObject["maxProperties"] = 0;
        foreach (var scope in scopes) bindings[(scope, 0)] = Resolve(scope, null);
        if (page["continuation"] is JsonObject continuation && continuation["canAttemptResume"]!.GetValue<bool>())
            foreach (var entry in continuation["acceptedCheckpoints"]!.AsArray())
            {
                var number = entry!["sequence"]!.GetValue<int>();
                var scope = continuation["scope"]!.ToString();
                bindings[(scope, number)] = Resolve(scope, state.Construction!.Checkpoints[number - 1]);
            }
        return bindings.ToImmutable();

        ScopeBindings Resolve(string scope, PlanningConstructionCheckpoint? owner)
        {
            var values = new List<TaskValue>();
            foreach (var (id, ports) in offered)
            {
                if (owner is not null && (!CheckpointProducerCurrent(state, owner, id) || owner.InvalidatedTaskIds.Contains(id) ||
                    !owner.TaskIds.Contains(id) && !owner.ClosedScopes.Any(path => symbols.Scopes.Any(site => site.Path == path && site.Owner?.Id == id)))) continue;
                values.AddRange(ports.Select(port => new TaskValue { Kind = "output", Source = id, Port = port }));
                values.Add(new() { Kind = "present", Source = id });
            }
            if (owner is null)
            {
                values.AddRange((ScopeGroup(state, scope, symbols)?.Inputs ?? plan.Inputs).Select(input => new TaskValue { Kind = "input", Source = input.Name }));
                values.AddRange(plan.Choices.Where(choice => choice.Alternatives.Any(alternative => alternative.Id == (choice.Selected ?? choice.Recommended)))
                    .Select(choice => new TaskValue { Kind = "choice", Source = choice.Id }));
                for (var boundary = symbols.FindScope(scope); boundary is not null; boundary = boundary.Parent)
                    if (boundary.Owner?.Kind == "foreach")
                    { values.Add(new() { Kind = "item" }); values.Add(new() { Kind = "index" }); break; }
            }
            if (values.Count == 0) return new([], []);
            var probe = PlanningConstruction.Clone(plan);
            foreach (var choice in probe.Choices.Where(choice => choice.Selected is null)) choice.Selected = choice.Recommended;
            var verified = TaskPlanCompiler.ValidateConstruction(probe, state.Catalog ?? new(), state.Request,
                state.Construction!.OpenScopes.ToHashSet(StringComparer.Ordinal), new Dictionary<string, IReadOnlyList<TaskValue>> { [scope] = values });
            var available = verified.Interfaces.GetValueOrDefault(scope) ?? [];
            var roots = owner is null ? available : available.Where(item => resumeContract is not null &&
                PlanningContractCompatibility.Fits(item.Schema, resumeContract)).ToArray();
            // A direct scalar or array port remains available as a whole input.
            // Only object-producing roots can start a recursive field projection.
            var anchors = available.Where(item => TaskPlanCompiler.HasFieldInterface(item.Schema) &&
                (owner is null || PlanningContractCompatibility.Fits(item.Schema, PlanningSchemas.Type("object")) &&
                    !PlanningContractCompatibility.Fits(item.Schema, emptyObject))).ToArray();
            var compact = PlanningSessionCreation.CompactWire(state);
            var names = compact ? FieldNames(anchors) : [];
            // A whole result can overflow the vocabulary even when its visible
            // object ports have small, closed directories. Keep both choices.
            var portFields = compact && names.IsEmpty && anchors.Any(a => a.Value.Port is null)
                ? FieldNames([.. anchors.Where(a => a.Value.Port is not null)]) : [];
            return new([.. roots.Select(Choice)], [.. anchors.Select(Choice)], names, portFields);
        }

        // Only constrain the vocabulary if it fits in full. The compiler still
        // checks the exact root, order, guards and nullable path on application.
        static ImmutableArray<string> FieldNames(TaskPlanCompiler.RepairSource[] anchors)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (!anchors.All(anchor => Visit(anchor.Schema, 0))) return [];
            // Keep the original small domains. A wider directory of short
            // names can still be cheaper than 24 long ones. Never offer a
            // partial vocabulary that excludes a legitimate projection.
            var ordered = names.Order(StringComparer.Ordinal).ToArray();
            if (ordered.Length > 24 && System.Text.Encoding.UTF8.GetByteCount(PlanningSchemas.Enum(ordered).ToJsonString()) > 768)
                return [];
            return [.. ordered];

            bool Visit(JsonObject schema, int depth)
            {
                if (depth > 32 || schema["$ref"] is not null || schema["allOf"] is not null) return false;
                if ((schema["anyOf"] ?? schema["oneOf"]) is JsonArray variants)
                    return variants.All(item => item is JsonObject branch && Visit(branch, depth + 1));
                if (schema["properties"] is not JsonObject fields) return true;
                foreach (var (name, value) in fields)
                {
                    names.Add(name);
                    if (name.Length is 0 or > 96 || names.Count > 64 || value is not JsonObject nested ||
                        !Visit(nested, depth + 1)) return false;
                }
                return true;
            }
        }

        static BindingChoice Choice(TaskPlanCompiler.RepairSource source) =>
            new(source.Value.Kind, source.Value.Source, source.Value.Port);
    }

    private static Func<string, int, JsonObject> SelectionImports(PlanningSession state,
        ImplementationDecisionContract decision, JsonObject definitions)
    {
        var cached = new Dictionary<(string Scope, int Checkpoint), JsonObject>();
        JsonObject Imports(string scope, int checkpoint)
        {
            var key = (scope, checkpoint);
            if (cached.TryGetValue(key, out var existing)) return existing.DeepClone().AsObject();
            var bindings = Render(decision.Bindings[key], "selected_import_" + cached.Count);
            cached.Add(key, bindings);
            return bindings.DeepClone().AsObject();
        }
        JsonObject Render(ScopeBindings bindings, string name)
        {
            var branches = ReferenceBranches(bindings.Direct);
            if (!bindings.Projectable.IsEmpty)
            {
                var fieldName = name + "_fields";
                if (PlanningSessionCreation.CompactWire(state))
                {
                    // A field projection has one typed root and an ordered
                    // path. Requiring the actual producer first avoids recursive
                    // field selections with no source. Producer schemas already
                    // have a maximum nesting depth of 32.
                    if (bindings.PortFields.IsDefaultOrEmpty) AddFields(bindings.Projectable, bindings.FieldNames);
                    else
                    {
                        AddFields([.. bindings.Projectable.Where(p => p.Port is null)], []);
                        AddFields([.. bindings.Projectable.Where(p => p.Port is not null)], bindings.PortFields);
                    }

                    void AddFields(ImmutableArray<BindingChoice> sources, ImmutableArray<string> names) =>
                        branches.Add((JsonNode)PlanningSchemas.Object(("kind", PlanningSchemas.Enum("fields")),
                            ("from", new JsonObject { ["anyOf"] = ReferenceBranches(sources) }),
                            ("path", PlanningSchemas.Array(names.IsDefaultOrEmpty
                                ? Text(state, 96) : PlanningSchemas.Enum([.. names]), 1, 32))));
                }
                else
                {
                    var fields = ReferenceBranches(bindings.Projectable);
                    fields.Add((JsonNode)Field(state, fieldName));
                    definitions[fieldName] = new JsonObject { ["anyOf"] = fields };
                    branches.Add((JsonNode)Field(state, fieldName));
                }
            }
            if (branches.Count == 0) return PlanningSchemas.Array(PlanningSchemas.String(), 0, 0);
            definitions[name] = new JsonObject { ["anyOf"] = branches };
            return PlanningSchemas.Array(PlanningSchemas.Ref(name), 0, PlanningOptimizationThresholds.Maximum(state, 8));
        }
        return Imports;
    }

    // Called only for a validated selection input or continuation binding.
    // Previously issued recursive projections remain valid without rewriting.
    internal static JsonNode ExpandSelectionInput(JsonNode input)
    {
        if (input["kind"]?.ToString() != "fields") return input;
        var source = input["from"]!.DeepClone();
        foreach (var segment in input["path"]!.AsArray())
            source = new JsonObject { ["kind"] = "field", ["port"] = segment!.DeepClone(), ["items"] = new JsonArray(source) };
        return source;
    }

    private static void AddResumeChoices(JsonObject schema, JsonObject continuation, Func<string, int, JsonObject> imports)
    {
        var choices = new JsonArray();
        if (continuation["canAttemptResume"]!.GetValue<bool>())
            foreach (var entry in continuation["acceptedCheckpoints"]!.AsArray())
            {
                var number = entry!["sequence"]!.GetValue<int>();
                var bindings = imports(continuation["scope"]!.ToString(), number);
                if (bindings["items"]?["$ref"] is not { } reference) continue;
                var checkpoint = PlanningSchemas.Type("integer"); checkpoint["enum"] = new JsonArray(number);
                choices.Add((JsonNode)PlanningSchemas.Object(("continuationId", PlanningSchemas.Enum(continuation["id"]!.ToString())),
                    ("producerCheckpoint", checkpoint), ("binding", new JsonObject { ["$ref"] = reference.DeepClone() })));
            }
        schema["properties"]!["resumeStep"] = choices.Count == 0 ? PlanningSchemas.Type("null") :
            PlanningSchemas.Nullable(new JsonObject { ["anyOf"] = choices });
        schema["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("resumeStep"));
        continuation["canAttemptResume"] = choices.Count > 0;
        var eligible = choices.Select(choice => choice!["properties"]!["producerCheckpoint"]!["enum"]![0]!.GetValue<int>()).ToHashSet();
        continuation["acceptedCheckpoints"] = new JsonArray(continuation["acceptedCheckpoints"]!.AsArray()
            .Where(entry => eligible.Contains(entry!["sequence"]!.GetValue<int>())).Select(entry => entry!.DeepClone()).ToArray());
    }

    private static JsonObject Field(PlanningSession state, string reference) => PlanningSchemas.Object(("kind", PlanningSchemas.Enum("field")), ("port", Text(state, 96)),
        ("items", PlanningSchemas.Array(PlanningSchemas.Ref(reference), 1, 1)));

    private static JsonArray ReferenceBranches(ImmutableArray<BindingChoice> values)
    {
        var branches = new JsonArray();
        var outputs = values.Where(value => value.Kind == "output").GroupBy(value => value.Source).Select(group =>
        {
            var names = group.Where(value => value.Port is not null).Select(value => value.Port!)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            var port = names.Length == 0 ? PlanningSchemas.Type("null") : group.Any(value => value.Port is null)
                ? PlanningSchemas.Nullable(PlanningSchemas.Enum(names)) : PlanningSchemas.Enum(names);
            return (Source: group.Key!, Port: port);
        });
        foreach (var group in outputs.GroupBy(output => output.Port.ToJsonString(), StringComparer.Ordinal))
            branches.Add((JsonNode)PlanningSchemas.Object(("kind", PlanningSchemas.Enum("output")),
                ("source", PlanningSchemas.Enum(group.Select(output => output.Source).ToArray())), ("port", group.First().Port)));
        foreach (var kind in new[] { "present", "input", "choice" })
        {
            var sources = values.Where(value => value.Kind == kind).Select(value => value.Source!).Distinct().ToArray();
            if (sources.Length > 0) branches.Add((JsonNode)PlanningSchemas.Object(("kind", PlanningSchemas.Enum(kind)), ("source", PlanningSchemas.Enum(sources))));
        }
        foreach (var kind in new[] { "item", "index" })
            if (values.Any(value => value.Kind == kind)) branches.Add((JsonNode)PlanningSchemas.Object(("kind", PlanningSchemas.Enum(kind))));
        return branches;
    }
}
