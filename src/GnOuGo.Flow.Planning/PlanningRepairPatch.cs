using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning;

// Private wire types. Payload types are fixed by each issued slot's strict schema,
// then deserialized into the existing TaskPlan contracts. This is not a plan IR.
internal sealed class PlanningRepairResponse
{
    public List<PlanningDiscoveryRequest>? DiscoveryRequests { get; set; }
    public RepairPatch? Patch { get; set; }
    public List<PlanningQuestion>? Clarifications { get; set; }
    public List<string>? EvidenceRequests { get; set; }
    public string? ReselectStep { get; set; }
}
internal sealed class RepairPatch { public List<RepairEdit> Edits { get; set; } = []; }
internal sealed class RepairEdit
{
    public string Slot { get; set; } = "";
    public string Action { get; set; } = "";
    public JsonNode? Value { get; set; }
}
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PlanningRepairResponse))]
[JsonSerializable(typeof(RepairPatch))]
internal partial class RepairJsonContext : JsonSerializerContext;

internal static class PlanningRepairPatch
{
    // Older issued requests keep their original slot vocabulary and authority hash.
    internal const int CurrentVersion = 15;
    internal static int Version(PlanningSession state) => CurrentVersion;
    internal static JsonObject Template(PlanningSession state) => PlanningSchemas.TaskPlanGrammar(state);
    internal sealed record Slot(string Id, string Location, string Kind, JsonObject ValueSchema, string[] Actions)
    {
        // Derived only for the initial presentation. Permissions are always hashed in full.
        internal TaskValue[]? Observations { get; init; }
        internal bool OrderedText { get; init; }
        internal TaskOutput? CheckedInput { get; init; }
    }
    internal static bool Active(PlanningSession state) => state.Plan is not null && state.RevisionScope.Count > 0 && (state.EditablePaths is not null || PlanningModelCalls.IsRepair(state));
    internal static bool Issued(JsonObject? schema) => schema?["properties"] is JsonObject properties &&
        (properties.ContainsKey("patch") || properties[PlanningActionWire.Field]?["anyOf"] is JsonArray choices &&
            choices.Any(choice => choice?["properties"]?["patch"] is not null));
    internal static bool IsPredicateAssertion(PlanTask task) =>
        task is { Kind: "value", Outputs.Count: 0, Requires.Kind: "predicate" };

    // Display paths are resolved through unambiguous semantic identities, never
    // interpreted as model-supplied JSON pointers or arbitrary array indexes.
    internal sealed record Site(JsonNode? Node, JsonObject? Owner, string? Key, JsonArray? List, int Index)
    {
        internal void Set(JsonNode? value) { if (Owner is not null) Owner[Key!] = value; else List![Index] = value; }
        internal void Remove() { if (List is not null) List.RemoveAt(Index); else Owner!.Remove(Key!); }
    }
    internal static Dictionary<string, Site> Index(JsonNode tree)
    {
        var found = new Dictionary<string, Site>(StringComparer.Ordinal); var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        void Visit(Site site, string path)
        {
            if (!found.TryAdd(path, site)) ambiguous.Add(path);
            if (site.Node is JsonObject obj)
                foreach (var (key, value) in obj) Visit(new(value, obj, key, null, -1), path + "/" + key);
            else if (site.Node is JsonArray array)
                for (var i = 0; i < array.Count; i++) Visit(new(array[i], null, null, array, i), TaskPlanRevisions.Element(path, array[i], i));
        }
        Visit(new(tree, null, null, null, -1), "");
        foreach (var path in ambiguous) found.Remove(path);
        return found;
    }

    internal static Site? FindSite(Dictionary<string, Site> index, string path)
    {
        if (index.TryGetValue(path, out var site)) return site;
        var split = path.LastIndexOf('/');
        return split > 0 && index.GetValueOrDefault(path[..split])?.Node is JsonObject parent && !parent.ContainsKey(path[(split + 1)..])
            ? new(null, parent, path[(split + 1)..], null, -1) : null;
    }

    internal static IReadOnlyList<Slot> Slots(PlanningSession state, JsonObject definitions, int version = CurrentVersion)
    {
        var plan = state.Plan!; var symbols = new TaskPlanSymbols(plan);
        var index = Index(JsonSerializer.SerializeToNode(plan, PlanningJsonContext.Default.TaskPlan)!);
        var types = TaskPlanRevisions.ProducerConstraintSlots(plan); var slots = new List<Slot>();
        var explicitRevision = state.EditablePaths is not null;
        var exportRepair = TaskPlanRevisions.Exports(plan, explicitRevision ? [] : state.RevisionScope);
        var sources = TaskPlanCompiler.RepairSources(plan, state.Catalog!, request: state.Request);
        var structuralSlots = !explicitRevision ? PlanningStructuralRepair.Slots(state, definitions) : [];
        foreach (var path in state.RevisionScope.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (path.EndsWith("/kind", StringComparison.Ordinal) && structuralSlots.Any(s => s.Kind == "task" && path == s.Location + "/kind")) continue;
            TaskValue[]? observations = null;
            var orderedText = false;
            var kind = "value"; var schema = PlanningSchemas.Ref("value"); var actions = new List<string>();
            var site = FindSite(index, path);
            if (explicitRevision)
            {
                kind = symbols.Values.ContainsKey(path) ? "value" : "field";
                schema = path.Split('/') is ["", "tasks", _, "inputs"]
                    ? PlanningSchemas.Array(PlanningSchemas.Ref("output")) : PlanningSchemas.Ref("value");
                if (path.Split('/') is ["", "tasks", _, var field])
                    schema = field switch
                    {
                        "objective" => PlanningSchemas.Ref("goal"),
                        "mode" => PlanningSchemas.Nullable(PlanningSchemas.Enum("extract", "interpret")),
                        "each" => PlanningSchemas.Nullable(PlanningSchemas.Object(("input", PlanningSchemas.Ref("id")), ("output", PlanningSchemas.Ref("id")))),
                        "resultType" => PlanningSchemas.Object(("kind", PlanningSchemas.Enum("object")), ("fields", PlanningSchemas.NonEmptyArray(PlanningSchemas.Ref("resultField")))),
                        _ => schema
                    };
                if (site is not null && symbols.Values.ContainsKey(path))
                    schema = TypedValue(path, out observations, out orderedText) ?? schema;
                // Restrict the pending finding in both the issued schema and the
                // recomputed authority. A separate explicit revision keeps its own scope.
                var strengthenOnly = path.Split('/') is ["", "tasks", var assertion, "requires"] &&
                    symbols.Tasks.TryGetValue(assertion, out var task) && IsPredicateAssertion(task.Task) &&
                    state.Construction?.Candidate?.Reviews.Any(review => review["pendingRepairPaths"] is JsonArray granted &&
                        granted.Any(location => location?.ToString() == path)) == true;
                if (!strengthenOnly) actions.Add("replace");
                if (!strengthenOnly && version >= 14 && path.Split('/') is ["", "tasks", var owner, "requires"] &&
                    site?.Node is not null && state.Diagnostics.Any(d => d.Required && d.Code == "REVISION_SCOPE_CHANGED" && d.Location == path) &&
                    state.Construction?.RebuildTasks.SingleOrDefault(task => task.Id == owner) is { Requires: null })
                    actions.Add("remove");
                if (version >= 13 && path.Split('/') is ["", "tasks", _, "condition" or "requires"] &&
                    symbols.Values.TryGetValue(path, out var guard) && guard.Value.Kind == "predicate")
                    actions.Add("conjoin");
            }
            else if (exportRepair.Additions.TryGetValue(path, out var export))
            {
                kind = "binding"; actions.Add("add");
                if (export.Value is { } forwarding) schema = Exact(forwarding, definitions);
                else
                {
                    var contract = sources.GetValueOrDefault(export.ProducerScope.Path + "/outputs")?.FirstOrDefault(s => JsonNode.DeepEquals(JsonSerializer.SerializeToNode(s.Value, PlanningJsonContext.Default.TaskValue), JsonSerializer.SerializeToNode(export.Producer, PlanningJsonContext.Default.TaskValue)))?.Schema;
                    if (contract is null) throw new WorkflowRuntimeException("REPAIR_SCOPE_INVALID", "The missing conditional export has no authoritative producer contract.");
                    schema = PlanningBindingSchemas.For(contract, definitions, constrainResult: true);
                }
            }
            else if (exportRepair.Consumers.TryGetValue(path, out var reference) == true)
            { actions.Add("replace"); schema = Exact(reference, definitions); }
            else if (TaskPlanRevisions.ReferenceRepairs(state, path) is { } references)
            {
                if (references.Count == 0) throw new WorkflowRuntimeException("REVISION_REQUIRED", "The referenced producer has no compatible visible result; explicitly revise the dependency.", details: new JsonObject { ["location"] = path });
                kind = "reference"; actions.Add("replace");
                schema = references.Count == 1 ? Exact(references[0], definitions) : new JsonObject { ["anyOf"] = new JsonArray(references.Select(v => (JsonNode)Exact(v, definitions)).ToArray()) };
            }
            else if (symbols.Values.ContainsKey(path) && site is not null)
            {
                var owned = TaskPlanRevisions.OwnedInput(symbols, path, state.Catalog);
                if (owned is not null)
                {
                    var parts = path.Split('/'); var task = symbols.Tasks[parts[2]].Task;
                    if (TaskPlanRevisions.RemovableInput(task, parts[4], state.Catalog)) actions.Add("remove");
                    else if (PlanningCapabilityArguments.WithoutOwned(owned, parts[4], symbols.Values[path].Value) is not null) actions.Add("remove_owned");
                }
                else
                {
                    actions.Add("replace");
                    if (plan.Root.Outputs.Any(o => path == "/root/outputs/" + o.Name))
                        schema = TypedValue(path, out _, out _) ?? schema;
                    if (path.Split('/') is ["", "tasks", var id, "inputs", var name] && symbols.Tasks.TryGetValue(id, out var task))
                    {
                        var contracts = state.Catalog!.Capabilities.Where(c => TaskOperations.Id(c) == task.Task.Operation).ToArray();
                        if (contracts.Length == 1 && TaskOperations.Describe(contracts[0]).Inputs.SingleOrDefault(p => p.Name == name) is { } port)
                            schema = PlanningBindingSchemas.ForOperation(contracts[0], port, definitions, constrainResult: true);
                        if (TaskPlanRevisions.RemovableInput(task.Task, name, state.Catalog)) actions.Add("remove");
                    }
                }
            }
            else if (types.Contains(path) && site is not null)
            {
                var leaf = path.Split('/')[^1]; kind = "type";
                schema = leaf switch
                {
                    "nullable" or "required" => PlanningSchemas.Type("boolean"),
                    "enum" => PlanningSchemas.Array(PlanningSchemas.String(), 1, PlanningOptimizationThresholds.Maximum(state, 256)),
                    "kind" => PlanningSchemas.Enum("string", "integer", "number", "boolean", "array", "object"),
                    "default" => PlanningSchemas.Nullable(PlanningSchemas.Ref("literal")),
                    "fields" => PlanningSchemas.Array(PlanningSchemas.Ref("resultField"), 1),
                    "resultType" => PlanningSchemas.Object(("kind", PlanningSchemas.Enum("object")), ("fields", PlanningSchemas.Array(PlanningSchemas.Ref("resultField"), 1))),
                    _ => PlanningSchemas.Ref("resultType")
                };
                actions.Add("replace");
            }
            else if (site?.Node is JsonObject declaration && declaration.ContainsKey("name") && declaration.ContainsKey("required"))
            { kind = "input"; schema = FixedName(definitions["input"]!.DeepClone().AsObject(), "name", declaration["name"]!.ToString()); actions.Add("replace"); }
            else if (path.Split('/') is ["", "choices", var choice] && site?.Node is JsonObject)
            { kind = "choice"; schema = FixedName(definitions["choice"]!.DeepClone().AsObject(), "id", choice); actions.Add("replace"); }
            else if (symbols.Scopes.Any(s => path == s.Path + "/outputs") && site?.Node is JsonArray)
            { kind = "exports"; schema = PlanningSchemas.Array(PlanningSchemas.Ref("output"), 1); actions.Add("add"); }
            else if (path.Split('/') is ["", "tasks", var id, "inputs", var name] && symbols.Tasks.TryGetValue(id, out var task) && task.Task.Inputs.All(i => i.Name != name) && !name.Contains('/'))
            { kind = "binding"; actions.Add("add"); }
            else if (symbols.Scopes.Any(s => s.Owner?.Kind == "conditional" && path.StartsWith(s.Path + "/outputs/", StringComparison.Ordinal) &&
                s.Source.Outputs.All(o => path != s.Path + "/outputs/" + o.Name)) && site is null)
            { kind = "binding"; actions.Add("add"); }
            else if (path.Split('/') is ["", "tasks", var ownerId, var field] && symbols.Tasks.ContainsKey(ownerId) && site is not null)
            {
                kind = "field";
                schema = field switch
                {
                    "objective" => PlanningSchemas.Ref("goal"),
                    "operation" => PlanningSchemas.Enum(state.Catalog!.Capabilities.Concat(state.Discovery.Resolved)
                        .Where(c => state.Catalog.AllowedStepTypes.Contains(c.StepType) && !state.Catalog.Policy.DeniedCapabilityIds.Contains(c.Id) && TaskOperations.Validate(c).Count == 0)
                        .Select(c => TaskOperations.Id(c)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()),
                    "group" => PlanningSchemas.Enum(plan.Groups.Select(g => g.Id).ToArray()),
                    "dependsOn" => symbols.DependencyTargets(ownerId) is { Count: > 0 } targets
                        ? PlanningSchemas.Array(PlanningSchemas.Enum(targets.ToArray()), 0, targets.Count)
                        : PlanningSchemas.Array(PlanningSchemas.Ref("id"), 0, 0),
                    "maxItems" => PlanningSchemas.Integer(1, TaskPlanCompiler.MaximumIterationItems), "maxConcurrency" => PlanningSchemas.Integer(1, 100),
                    _ => schema
                };
                if (field is "objective" or "operation" or "group" or "dependsOn" or "maxItems" or "maxConcurrency" or "condition" or "items") actions.Add("replace");
            }
            if (actions.Count == 0 || schema["enum"] is JsonArray { Count: 0 })
                throw new WorkflowRuntimeException("REPAIR_SCOPE_INVALID", "The diagnosed repair slot cannot be resolved safely. Explicitly revise the requirements; no broader repair was authorized.",
                    details: new JsonObject { ["location"] = path });
            if (version >= 15 && path.Split('/') is ["", "tasks", _, "requires" or "condition"] &&
                schema["$ref"]?.ToString() == "#/$defs/value")
            {
                PlanningConditionGroups.AddDefinition(definitions);
                schema = PlanningSchemas.Ref(PlanningConditionGroups.Definition);
            }
            slots.Add(new("s" + slots.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), path, kind, schema, actions.ToArray())
                { Observations = observations, OrderedText = orderedText, CheckedInput = CheckedInput(path) });
        }
        foreach (var slot in structuralSlots)
        {
            // Factor the payload outside the patch envelope without weakening its contract.
            var name = "repairStructural" + slots.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            definitions[name] = slot.ValueSchema.DeepClone();
            slots.Add(slot with { ValueSchema = PlanningSchemas.Ref(name) });
        }
        return slots.Select((s, i) => s with { Id = "s" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) }).ToArray();

        // A whole-list edit must not erase the only checked data dependency
        // and thereby make its renewed comparison disappear.
        TaskOutput? CheckedInput(string path)
        {
            if (!explicitRevision || path.Split('/') is not ["", "tasks", var owner, "inputs"] ||
                !PlanningSessionCreation.CompactWire(state) || state.Construction?.Candidate is not { } held ||
                held.Reviews.LastOrDefault() is not JsonObject report || report["candidateHash"]?.ToString() != held.Hash ||
                report["context"]?["readFlow"]?["argumentLinks"] is not JsonArray links ||
                !symbols.Tasks.TryGetValue(owner, out var task) ||
                task.Task is not { Operation: { } operation, Inputs: [var current] } ||
                PlanningCompactConstruction.FindContract(state, operation) is not
                    { StepType: "mcp.call", EffectKind: "read", FixedInput.Count: 0, RequestBindings.Count: 0 } contract ||
                TaskOperations.Describe(contract).Inputs is not [{ Required: true, Path.Count: 1 } port] ||
                current.Name != port.Name ||
                TaskPlanCompiler.Values(current.Value).Where(v => v.Kind == "output").ToArray() is not [var producer]) return null;
            return links.Any(link => link?["check"] is not null && link["consumer"]?.ToString() == owner &&
                link["argument"]?.ToString() == current.Name && link["source"]?.ToString() == producer.Source &&
                link["port"]?.ToString() == producer.Port) ? new(current.Name, producer) : null;
        }

        JsonObject? TypedValue(string location, out TaskValue[]? observations, out bool orderedText)
        {
            observations = null;
            orderedText = false;
            // Only accepted interfaces and exact inspected operation contracts establish
            // result types. References and nested composition retain semantic validation;
            // the model's current producer declarations do not authorize guessed types.
            var outputs = state.Requirements?.Outputs?.Where(o => location == "/root/outputs/" + o.Name).ToArray() ?? [];
            if (outputs.Length == 1 && plan.Root.Outputs.Count(o => o.Name == outputs[0].Name) == 1)
            {
                try { return PlanningBindingSchemas.For(TaskPlanCompiler.TypeSchema(outputs[0].Type, state.Request), definitions, constrainResult: true); }
                catch (ArgumentException) { return null; } // Invalid accepted declarations remain semantic diagnostics.
            }
            if (!explicitRevision || TaskPlanRevisions.OwnedInput(symbols, location, state.Catalog) is not null) return null;
            var consumers = symbols.Tasks.Values.Where(t => t.Task.Kind == "operation" &&
                t.Task.Inputs.Count(i => location == "/tasks/" + t.Task.Id + "/inputs/" + i.Name) == 1).ToArray();
            if (consumers.Length != 1) return null;
            var consumer = consumers[0].Task;
            var contracts = state.Catalog!.Capabilities.Where(c => TaskOperations.Id(c) == consumer.Operation).ToArray();
            if (contracts.Length != 1) return null;
            var ports = TaskOperations.Describe(contracts[0]).Inputs.Where(p => location == "/tasks/" + consumer.Id + "/inputs/" + p.Name).ToArray();
            if (ports.Length != 1 || ports[0].Path.Count == 0) return null;
            // Only shorten the first presentation. Keep original authority
            // and expose all compatible, visible observations or fall back.
            var current = symbols.Values[location].Value;
            var text = ports[0].Schema["type"]?.ToString() == "string";
            if (state.RevisionScope.Count == 1 && state.EditablePaths is [_] &&
                state.Construction is { Candidate: not null, Evidence: not { Count: > 0 } } &&
                PlanningSessionCreation.CompactWire(state) &&
                (current.Kind == "output" || text && current is { Kind: "string_operation", Text: "concat" } &&
                    current.Items.Any(v => v.Kind == "output") && current.Items.All(v => v.Kind is "output" or "string")) &&
                contracts[0] is { StepType: "mcp.call", EffectKind: "read", ArtifactContract: null } &&
                PlanningCompactConstruction.FindContract(state, consumer.Operation!) is not null &&
                sources.TryGetValue(location, out var visible))
            {
                var alternatives = visible.Where(s => s.Value is { Kind: "output", Source: { } id, Port: not null } &&
                    symbols.Tasks.TryGetValue(id, out var site) && site.Task.Operation is { } op &&
                    PlanningCompactConstruction.FindContract(state, op) is { EffectKind: "read", ArtifactContract: null } &&
                    PlanningContractCompatibility.Fits(s.Schema, ports[0].Schema)).Select(s => s.Value).Take(9).ToArray();
                if (alternatives.Length is > 0 and <= 8 && (text || alternatives.Length > 1))
                {
                    observations = alternatives;
                    orderedText = text;
                }
            }
            return PlanningBindingSchemas.ForOperation(contracts[0], ports[0], definitions, constrainResult: true);
        }
    }

    private static IEnumerable<TaskValue> Conjuncts(TaskValue value) =>
        value is { Kind: "predicate", Predicate: "and", Items.Count: 2 }
            ? value.Items.SelectMany(Conjuncts) : [value];

    private static JsonObject FixedName(JsonObject schema, string property, string value)
    {
        if (schema["anyOf"] is JsonArray alternatives)
            foreach (var child in alternatives.OfType<JsonObject>()) FixedName(child, property, value);
        else schema["properties"]![property] = PlanningSchemas.Enum(value);
        return schema;
    }

    internal static JsonObject Schema(PlanningSession state, JsonObject template, int version = CurrentVersion) =>
        Schema(state, template, out _, out _, version);

    internal static JsonObject Schema(PlanningSession state, JsonObject template, out IReadOnlyList<Slot> slots,
        out string authority, int version = CurrentVersion, TaskValue? guardObservation = null)
    {
        var definitions = template["$defs"]!.DeepClone().AsObject();
        slots = Slots(state, definitions, version);
        // Bind the unabridged permissions before projecting the wire grammar.
        authority = Authority(state, version, definitions, slots);
        if (guardObservation is not null)
        {
            // An optional new guard can compare the checked string with a
            // literal. Keep the existing ordered all/any syntax above it.
            var literal = PlanningSchemas.Object(("kind", PlanningSchemas.Enum("string")), ("text", PlanningSchemas.String()));
            var operand = new JsonObject { ["anyOf"] = new JsonArray(Exact(guardObservation), literal) };
            definitions["guard"] = PlanningSchemas.Object(("kind", PlanningSchemas.Enum("predicate")),
                ("predicate", PlanningSchemas.Enum("equal", "not_equal")), ("items", PlanningSchemas.Array(operand, 2, 2)));
        }
        // An initial correction of a recorded calculation can change the
        // actual operator or either operand. Read evidence to reopen the entire
        // value grammar. Both pages use the same unabridged slot authority.
        var recorded = PlanningSessionCreation.CompactWire(state) && state.Construction is { Candidate: not null } construction &&
            construction.Evidence is not { Count: > 0 } && PlanningBusinessProjection.RecordedSequence(state.Plan!) is not null;
        JsonObject Payload(Slot slot)
        {
            if (slot.CheckedInput is { } input)
                return PlanningSchemas.Array(PlanningSchemas.Object(("name", PlanningSchemas.Enum(input.Name)),
                    ("value", PlanningBindingSchemas.TextAffixes())), 1, 1);
            if (slot.Observations is { } values)
            {
                var references = new JsonArray(values.Select(v => (JsonNode)Exact(v)).ToArray());
                if (!slot.OrderedText) return new JsonObject { ["anyOf"] = references };
                definitions["visibleObservation"] = new JsonObject { ["anyOf"] = references };
                definitions["orderedObservation"] = PlanningSchemas.Object(("kind", PlanningSchemas.Enum("string_operation")),
                    ("text", PlanningSchemas.Enum("concat")),
                    ("items", PlanningBindingSchemas.OrderedText(new JsonArray(PlanningSchemas.Ref("visibleObservation")), 2)));
                return new JsonObject { ["anyOf"] = new JsonArray(PlanningSchemas.Ref("visibleObservation"), PlanningSchemas.Ref("orderedObservation")) };
            }
            if (!recorded || slot.ValueSchema["$ref"]?.ToString() != "#/$defs/value" ||
                slot.Location.Split('/') is not ["", "tasks", _, "outputs", "result"]) return slot.ValueSchema.DeepClone().AsObject();
            var expression = state.Plan!.Root.Tasks[0].Outputs[0].Value.Kind;
            var text = expression == "string_operation";
            var primitive = text ? "string" : "number";
            var literal = PlanningSchemas.Object(("kind", PlanningSchemas.Enum(primitive)),
                (text ? "text" : "number", PlanningSchemas.Type(primitive)));
            var result = PlanningSchemas.Object(("kind", PlanningSchemas.Enum("output")), ("source", PlanningSchemas.String()),
                ("port", PlanningSchemas.Enum("result")));
            return PlanningSchemas.Object(("kind", PlanningSchemas.Enum(expression)),
                ("text", PlanningSchemas.Enum(PlanningCompactConstruction.Operators(expression))),
                ("items", PlanningSchemas.Array(new JsonObject { ["anyOf"] = new JsonArray(literal, result) }, 2, 2)));
        }
        var edits = new JsonArray();
        foreach (var slot in slots)
            foreach (var action in slot.Actions)
                edits.Add((JsonNode)(action is "remove" or "remove_owned" or "remove_forwarder"
                    ? PlanningSchemas.Object(("slot", PlanningSchemas.Enum(slot.Id)), ("action", PlanningSchemas.Enum(action)))
                    : PlanningSchemas.Object(("slot", PlanningSchemas.Enum(slot.Id)), ("action", PlanningSchemas.Enum(action)), ("value", Payload(slot)))));
        var schema = PlanningSchemas.Object(("discoveryRequests", PlanningSchemas.Type("null")),
            ("patch", PlanningSchemas.Nullable(PlanningSchemas.Object(("edits", PlanningSchemas.Array(new JsonObject { ["anyOf"] = edits }, 0, slots.Count))))),
            ("clarifications", PlanningClarifications.RepairChoices(state)));
        schema["$defs"] = definitions;
        PlanningSchemas.ResolveDefinitions(schema, definitions);
        return PlanningSchemas.Compact(schema);
    }

    internal static string Authority(PlanningSession state, int version = CurrentVersion)
    {
        var definitions = Template(state)["$defs"]!.AsObject();
        return Authority(state, version, definitions, Slots(state, definitions, version));
    }

    private static string Authority(PlanningSession state, int version, JsonObject definitions, IReadOnlyList<Slot> slots)
    {
        var authority = new JsonObject
        {
        ["version"] = version,
        ["tenant"] = state.Request.TenantId, ["session"] = state.Request.SessionId,
        ["baseline"] = JsonSerializer.SerializeToNode(state.Plan, PlanningJsonContext.Default.TaskPlan),
        ["requirements"] = JsonSerializer.SerializeToNode(state.Requirements, PlanningJsonContext.Default.PlanningRequirements),
        ["scope"] = new JsonArray(state.RevisionScope.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()),
        ["permissions"] = new JsonObject { ["definitions"] = definitions.DeepClone(), ["slots"] = new JsonArray(slots.Select(s => (JsonNode)new JsonObject
        { ["id"] = s.Id, ["location"] = s.Location, ["kind"] = s.Kind, ["schema"] = s.ValueSchema.DeepClone(),
            ["actions"] = new JsonArray(s.Actions.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray()) }).ToArray()) },
        ["diagnostics"] = new JsonArray(state.Diagnostics.Where(d => d.Required && d.Code is not ("MODEL_DISPATCH_UNVERIFIABLE" or "LLM_BUDGET_UNVERIFIABLE" or "PLANNING_HOST_FAILURE"))
            .OrderBy(d => d.Location, StringComparer.Ordinal).ThenBy(d => d.Code, StringComparer.Ordinal)
            .Select(d => (JsonNode)new JsonObject { ["code"] = d.Code, ["location"] = d.Location }).ToArray()),
        ["catalog"] = JsonSerializer.SerializeToNode(state.Catalog, PlanningJsonContext.Default.PlanningCatalog),
        ["resolved"] = JsonSerializer.SerializeToNode(state.Discovery.Resolved, PlanningJsonContext.Default.ListPlanningCapability),
        ["policy"] = JsonSerializer.SerializeToNode(state.Request.Policy, PlanningJsonContext.Default.PlanningPolicy),
        ["maxModelCalls"] = state.Request.MaxModelCalls, ["maxReplanAttempts"] = state.Request.MaxReplanAttempts,
        ["generation"] = JsonSerializer.SerializeToNode(state.Request.Generation, PlanningJsonContext.Default.PlanningGenerationOptions),
        ["options"] = state.Request.Options.DeepClone(), ["clarifications"] = PlanningSchemas.Clarifications(PlanningTokenThresholds.OptimizationAdvisory(state.Request), authority: true)
        };
        authority["editablePaths"] = state.EditablePaths is null ? null : new JsonArray(state.EditablePaths.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray());
        return PlanningGraphCompiler.Fingerprint(authority.ToJsonString());
    }

    internal static JsonObject RequestContext(LLMRequest request)
    {
        var start = request.Prompt.IndexOf("\n{", StringComparison.Ordinal);
        if (start < 0 || JsonNode.Parse(request.Prompt[(start + 1)..]) is not JsonObject context) throw new PlanningConflictException("The issued repair context is unavailable.");
        return context;
    }

    internal static bool Verify(PlanningSession state, LLMRequest request)
    {
        VerifiedSlots(state, request);
        return true;
    }

    private static IReadOnlyList<Slot> VerifiedSlots(PlanningSession state, LLMRequest request)
    {
        var repair = RequestContext(request)["repair"];
        var version = repair?["version"]?.GetValue<int>();
        if (version is 12 or 13 or 14 or CurrentVersion)
        {
            if (state.EditablePaths is not null)
            {
                TaskPlanRevisions.ValidateEditablePaths(state, state.EditablePaths);
                if (!state.EditablePaths.SequenceEqual(state.RevisionScope, StringComparer.Ordinal))
                    throw new PlanningConflictException("The explicit revision authority changed.");
            }
            var definitions = Template(state)["$defs"]!.AsObject();
            var slots = Slots(state, definitions, version.Value);
            if (repair!["authority"]?.ToString() == Authority(state, version.Value, definitions, slots)) return slots;
        }
        throw new PlanningConflictException("The repair baseline, scope or contracts changed. The retained request cannot be rebased or redispatched.");
    }

    internal static TaskPlan Apply(PlanningSession state, RepairPatch patch, LLMRequest request, IReadOnlySet<string>? constructionScopes = null)
    {
        var slots = VerifiedSlots(state, request).ToDictionary(s => s.Id, StringComparer.Ordinal);
        // Recovery and direct callers both enforce the exact issued response schema.
        var response = new JsonObject { ["patch"] = JsonSerializer.SerializeToNode(patch, RepairJsonContext.Default.RepairPatch) };
        if (request.StructuredOutputSchema?["properties"]?["discoveryRequests"] is not null) response["discoveryRequests"] = null;
        if (request.StructuredOutputSchema?["properties"]?["clarifications"] is not null) response["clarifications"] = null;
        if (request.StructuredOutputSchema?["properties"]?["evidenceRequests"] is not null) response["evidenceRequests"] = null;
        if (request.StructuredOutputSchema?["properties"]?["reselectStep"] is not null) response["reselectStep"] = null;
        // Removal actions omit the payload in the wire contract.
        foreach (var edit in response["patch"]!["edits"]!.AsArray())
            if (edit!["action"]?.ToString() is "remove" or "remove_owned" or "remove_forwarder") edit.AsObject().Remove("value");
        if (PlanningModelCalls.ValidateResponseFindings(response, request.StructuredOutputSchema!).Count > 0)
            throw new PlanningResponseException([new("REVISION_SCOPE_CHANGED", "/patch/edits", "The patch does not satisfy its issued schema.")]);
        var selected = new List<Slot>();
        foreach (var edit in patch.Edits)
        {
            if (!slots.TryGetValue(edit.Slot, out var slot) || !slot.Actions.Contains(edit.Action, StringComparer.Ordinal))
                throw new PlanningResponseException([new("REVISION_SCOPE_CHANGED", "/patch/edits", "Only issued typed repair slots and actions are permitted.")]);
            if (slot.OrderedText && RequestContext(request)["repair"]?["observations"] is JsonArray &&
                edit.Value?["kind"]?.ToString() == "string_operation" &&
                !edit.Value["items"]!.AsArray().Any(item => item?["kind"]?.ToString() == "output"))
                throw new PlanningResponseException([new("REVISION_SCOPE_CHANGED", slot.Location, "Keep a visible observation in the expression.")]);
            var previous = selected.FindIndex(s => s.Id == slot.Id || s.Location.StartsWith(slot.Location + "/", StringComparison.Ordinal) || slot.Location.StartsWith(s.Location + "/", StringComparison.Ordinal));
            if (previous >= 0)
                throw new PlanningResponseException([new("REVISION_SCOPE_CHANGED", slot.Location,
                    $"edits[{previous}] ({selected[previous].Id}) and edits[{selected.Count}] ({slot.Id}) address the same or overlapping fields. Supply one edit per slot and choose nonoverlapping locations.")]);
            selected.Add(slot);
        }
        var before = JsonSerializer.SerializeToNode(state.Plan, PlanningJsonContext.Default.TaskPlan)!;
        var structural = patch.Edits.Where(e => slots[e.Slot].Kind is "prerequisites" or "task" or "forwarder").ToArray();
        var baseline = before.DeepClone().Deserialize(PlanningJsonContext.Default.TaskPlan)!;
        foreach (var edit in structural) PlanningStructuralRepair.Apply(baseline, slots[edit.Slot], edit);
        var tree = JsonSerializer.SerializeToNode(baseline, PlanningJsonContext.Default.TaskPlan)!; var symbols = new TaskPlanSymbols(baseline);
        foreach (var edit in patch.Edits.Except(structural))
        {
            var slot = slots[edit.Slot];
            var index = Index(tree); var site = FindSite(index, slot.Location);
            // The raw patch remains the issued evidence. Only the local edit uses canonical operands.
            var value = slot.ValueSchema["$ref"]?.ToString() == "#/$defs/" + PlanningConditionGroups.Definition && edit.Value is not null
                ? PlanningConditionGroups.Canonical(edit.Value) : edit.Value;
            if (slot.CheckedInput is { } input && value is JsonArray { Count: 1 } && value[0]?["value"] is JsonObject sides &&
                sides["prefix"] is not null && sides["suffix"] is not null)
            {
                var pieces = PlanningCompactConstruction.SurroundObservation(input.Value, sides);
                TaskValue argument = pieces.Count == 1 ? pieces[0] : new() { Kind = "string_operation", Text = "concat", Items = pieces };
                value = value.DeepClone();
                value[0]!["value"] = PlanningConstruction.Node(argument, PlanningJsonContext.Default.TaskValue);
            }
            if (edit.Action == "remove") site!.Remove();
            else if (edit.Action == "conjoin")
            {
                var existing = symbols.Values[slot.Location].Value;
                var additional = value!.Deserialize(PlanningJsonContext.Default.TaskValue)!;
                var retained = Conjuncts(existing).ToArray();
                var pendingAssertion = slot.Location.Split('/') is ["", "tasks", var owner, "requires"] &&
                    IsPredicateAssertion(symbols.Tasks[owner].Task) && !slot.Actions.Contains("replace");
                if (Conjuncts(additional).All(check => check is { Kind: "boolean", Boolean: true } ||
                    retained.Any(current => TaskPlanRevisions.Same(current, check)) ||
                    pendingAssertion && !TaskPlanCompiler.Values(check).Any(value => value.Source is not null)))
                    throw new WorkflowRuntimeException("REPLAN_NO_PROGRESS", "Add a distinct check on the actual data while retaining the issued predicate.");
                site!.Set(JsonSerializer.SerializeToNode(new TaskValue { Kind = "predicate", Predicate = "and", Items = [existing, additional] },
                    PlanningJsonContext.Default.TaskValue));
            }
            else if (edit.Action == "remove_owned")
            {
                var owned = TaskPlanRevisions.OwnedInput(symbols, slot.Location, state.Catalog)!;
                var withoutOwned = PlanningCapabilityArguments.WithoutOwned(owned, slot.Location.Split('/')[4], symbols.Values[slot.Location].Value)!;
                site!.Node!["value"] = JsonSerializer.SerializeToNode(withoutOwned, PlanningJsonContext.Default.TaskValue);
            }
            else if (slot.Kind == "exports")
                foreach (var output in value!.AsArray()) site!.Node!.AsArray().Add(output!.DeepClone());
            else if (edit.Action == "add")
            {
                var split = slot.Location.LastIndexOf('/');
                index[slot.Location[..split]].Node!.AsArray().Add((JsonNode)new JsonObject { ["name"] = slot.Location[(split + 1)..], ["value"] = value?.DeepClone() });
            }
            else if (slot.Kind is "value" or "reference" && site!.Node is JsonObject binding && binding.ContainsKey("name") && binding.ContainsKey("value")) binding["value"] = value?.DeepClone();
            else site!.Set(value?.DeepClone());
        }
        var candidate = tree.Deserialize(PlanningJsonContext.Default.TaskPlan)!;
        var findings = TaskPlanRevisions.Validate(baseline, candidate, state.RevisionScope, state.Catalog, state.EditablePaths).ToList();
        var candidateSymbols = new TaskPlanSymbols(candidate);
        foreach (var slot in slots.Values.Where(s => s.Kind == "reference"))
        {
            if (!candidateSymbols.Values.TryGetValue(slot.Location, out var revisedValue) ||
                !TaskPlanRevisions.ReferenceRepairs(state, slot.Location)!.Any(v => JsonNode.DeepEquals(
                    JsonSerializer.SerializeToNode(v, PlanningJsonContext.Default.TaskValue),
                    JsonSerializer.SerializeToNode(revisedValue.Value, PlanningJsonContext.Default.TaskValue))))
                findings.Add(new("REVISION_SCOPE_CHANGED", slot.Location, "Repair only the diagnosed producer reference; preserve its surrounding binding and business literals."));
        }
        {
            var revised = new TaskPlanSymbols(candidate);
            foreach (var (id, original) in symbols.Tasks.Where(t => state.RevisionScope.Contains("/tasks/" + t.Key + "/dependsOn")))
                if (revised.Tasks.TryGetValue(id, out var updated))
                {
                    var eligible = symbols.DependencyTargets(id);
                    if (updated.Task.DependsOn.Distinct(StringComparer.Ordinal).Count() != updated.Task.DependsOn.Count ||
                        updated.Task.DependsOn.Any(d => !eligible.Contains(d, StringComparer.Ordinal)) ||
                        original.Task.DependsOn.Where(d => eligible.Contains(d, StringComparer.Ordinal)).Except(updated.Task.DependsOn, StringComparer.Ordinal).Any())
                        findings.Add(new("REVISION_SCOPE_CHANGED", "/tasks/" + id + "/dependsOn", "Use eligible same-scope dependencies and preserve every unaffected edge; duplicate, cyclic and cross-phase dependencies are not repair targets."));
                }
        }
        if (findings.Count > 0) throw new PlanningResponseException(findings);
        if (structural.Length > 0) PlanningStructuralRepair.Validate(state, candidate, structural.Select(e => slots[e.Slot]).ToArray());
        if (JsonNode.DeepEquals(before, JsonSerializer.SerializeToNode(candidate, PlanningJsonContext.Default.TaskPlan)))
            throw new WorkflowRuntimeException("REPLAN_NO_PROGRESS", "The repair did not change an authorized semantic slot. The baseline and accounting are retained.");
        var checkedPlan = JsonSerializer.SerializeToNode(candidate, PlanningJsonContext.Default.TaskPlan)!.Deserialize(PlanningJsonContext.Default.TaskPlan)!;
        foreach (var choice in checkedPlan.Choices.Where(c => c.Selected is null)) choice.Selected = choice.Recommended;
        if (constructionScopes is not null)
        {
            var construction = TaskPlanCompiler.ValidateConstruction(checkedPlan, state.Catalog!, state.Request, constructionScopes);
            if (construction.Diagnostics.Count > 0) throw new PlanningResponseException(construction.Diagnostics.ToList());
            return candidate;
        }
        var complete = new TaskPlanCompiler().Compile(checkedPlan, state.Catalog!, state.Request);
        if (complete.Diagnostics.Count > 0) throw new PlanningResponseException(complete.Diagnostics.ToList());
        return candidate;
    }
    internal static JsonObject Exact(TaskValue value, JsonObject? definitions = null)
    {
        if (definitions is null || value.Items.Count + value.Members.Count == 0)
            return Shape(PlanningJsonTransport.TaskPlanPart(JsonSerializer.SerializeToNode(value, PlanningJsonContext.Default.TaskValue))!);
        // Factor composite values through a bounded vocabulary of only this repaired
        // value's leaves. Recursive wire factoring avoids provider nesting limits;
        // atomic revision validation still preserves exact member identity/order.
        var name = "repairValue" + definitions.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        definitions[name] = new JsonObject { ["anyOf"] = new JsonArray(TaskPlanCompiler.Values(value)
            .Select(v => Shape(PlanningJsonTransport.TaskPlanPart(JsonSerializer.SerializeToNode(v, PlanningJsonContext.Default.TaskValue))!, name))
            .DistinctBy(s => s.ToJsonString()).Select(s => (JsonNode)s).ToArray()) };
        return PlanningSchemas.Ref(name);
    }

    private static JsonObject Shape(JsonNode value, string? recursive = null, bool nested = false) => value switch
    {
        JsonObject obj when nested && recursive is not null && obj.ContainsKey("kind") => PlanningSchemas.Ref(recursive),
        JsonObject obj => PlanningSchemas.Object(obj.Select(p => (p.Key, p.Value is null ? PlanningSchemas.Type("null") : Shape(p.Value, recursive, true))).ToArray()),
        JsonArray array => array.Count == 0 ? PlanningSchemas.Array(PlanningSchemas.Ref("value"), 0, 0) :
            PlanningSchemas.Array(new JsonObject { ["anyOf"] = new JsonArray(array.Select(v => (JsonNode)Shape(v!, recursive, true)).ToArray()) }, array.Count, array.Count),
        _ => new() { ["type"] = value.GetValueKind() switch { JsonValueKind.String => "string", JsonValueKind.Number => "number", _ => "boolean" }, ["enum"] = new JsonArray(value.DeepClone()) }
    };
}
