using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning;

/// <summary>Checks schema provenance before review and again before deterministic export.</summary>
public static class PlanningGraphValidation
{
    public static IReadOnlyList<PlanningDiagnostic> Validate(PlanningGraph graph, PlanningCatalog catalog)
        => ValidateCore(graph, catalog, null);

    internal static Dictionary<string, JsonObject> DescribeResults(PlanningWorkflow workflow, PlanningCatalog catalog, PlanningGraph? graph = null)
    {
        var results = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        ValidateCore(graph ?? new PlanningGraph { Workflows = [workflow] }, catalog, results, workflow.Key);
        return results;
    }

    internal static Func<PlanningValue, JsonObject> ValueContractResolver(PlanningGraph graph, PlanningWorkflow workflow, PlanningCatalog catalog)
    {
        var resolver = OptionalValueContractResolver(graph, workflow, catalog);
        return value => resolver(value) ?? throw new InvalidOperationException("The value has no established producer contract.");
    }

    internal static Func<PlanningValue, JsonObject?> OptionalValueContractResolver(PlanningGraph graph, PlanningWorkflow workflow, PlanningCatalog catalog)
    {
        Func<PlanningValue, JsonObject?>? resolver = null;
        ValidateCore(graph, catalog, null, workflow.Key, resolved: callback => resolver = callback);
        return resolver ?? throw new InvalidOperationException("The public output has no established workflow.");
    }

    private static IReadOnlyList<PlanningDiagnostic> ValidateCore(PlanningGraph graph, PlanningCatalog catalog, Dictionary<string, JsonObject>? results,
        string? targetWorkflow = null, Action<Func<PlanningValue, JsonObject?>>? resolved = null)
    {
        var errors = new List<PlanningDiagnostic>();
        // This exact host-owned checked set intentionally rejects false at runtime.
        // Other set declarations retain their ordinary compatibility checks.
        var verifiedGate = PlanningConfirmationGuards.Required(graph, catalog) &&
            !PlanningConfirmationGuards.Validate(graph, catalog).Any();
        for (var wi = 0; wi < graph.Workflows.Count; wi++)
        {
            var workflow = graph.Workflows[wi];
            // A resolver uses this workflow's producer index and the graph's declared
            // child interfaces. Full validation has no target and checks every workflow.
            if (targetWorkflow is not null && workflow.Key != targetWorkflow) continue;
            var path = "/workflows/" + wi;
            var nodes = Located(workflow.Steps, path + "/steps").Concat(Located(workflow.Finally, path + "/finally")).ToArray();
            var byKey = nodes.GroupBy(n => n.Node.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Node, StringComparer.Ordinal);
            var structured = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            for (var i = 0; i < workflow.Inputs.Count; i++) CheckSchema(workflow.Inputs[i].Schema, path + "/inputs/" + i + "/schema", true);
            for (var i = 0; i < workflow.Outputs.Count; i++) CheckSchema(workflow.Outputs[i].Schema, path + "/outputs/" + i + "/schema", true,
                producer: workflow.Outputs[i].Value.Kind == "output" ? workflow.Outputs[i].Value.Source : null);
            foreach (var (node, location) in nodes)
            {
                if (node.CapabilityId is { } capabilityId)
                {
                    var binding = catalog.Capabilities.FirstOrDefault(c => c.Id == capabilityId);
                    if (binding is null || !PlanningCapabilityBindings.Supports(binding, node.Type))
                        errors.Add(new("CAPABILITY_BINDING_INVALID", location + "/capabilityId", "The node must implement its exact selected executor, or a permitted local-processing control-flow construct."));
                }
                if (node.OutputSchema is not null) CheckSchema(node.OutputSchema, location + "/outputSchema", false, producer: node.Key);
                var config = Member(node.Input, "structured_output");
                if (config is null && node.StructuredOutput is null) continue;
                if (node.StructuredOutput is { } declaration)
                {
                    var before = errors.Count;
                    CheckSchema(declaration.Schema, location + "/structuredOutput/schema", false, "STRUCTURED_OUTPUT_INVALID");
                    if (errors.Count != before) continue;
                }
                try
                {
                    if (node.Type is not ("mcp.call" or "llm.call")) throw new InvalidOperationException("This step does not support structured_output.");
                    if (config is not null && node.StructuredOutput is not null) throw new InvalidOperationException("Declare structured output once, using the typed node declaration.");
                    var json = node.StructuredOutput is { } typed
                        ? new JsonObject { ["schema_inline"] = PlanningGraphCompiler.ToJsonSchema(typed.Schema, catalog), ["strict"] = typed.Strict }
                        : Literal(config!) as JsonObject ?? throw new InvalidOperationException("structured_output must be a literal configuration object.");
                    if (json.Any(p => p.Key is not ("schema_inline" or "schema_ref" or "strict")) ||
                        (json["schema_inline"] is not null) == (json["schema_ref"] is not null))
                        throw new InvalidOperationException("Declare exactly one structured-output schema and an optional strict flag.");
                    var schema = (json["schema_inline"] ?? json["schema_ref"]) as JsonObject
                        ?? throw new InvalidOperationException("The structured-output schema must resolve to a declared literal schema object.");
                    var strict = json["strict"]?.GetValue<bool>() ?? false;
                    var findings = PlanningContractValidation.ValidateSchema(schema, strict);
                    if (findings.Count != 0) throw new InvalidOperationException(string.Join("; ", findings));
                    RequireTyped(schema, 0);
                    structured[node.Key] = schema;
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException)
                { errors.Add(new("STRUCTURED_OUTPUT_INVALID", location + (node.StructuredOutput is null ? "/input/structured_output" : "/structuredOutput"), ex.Message)); }
            }
            foreach (var (node, location) in nodes)
            {
                if (results is not null)
                    try
                    {
                        if (ValueSchema(new() { Kind = "output", Source = node.Key }, new(StringComparer.Ordinal)) is { } contract)
                            results[node.Key] = contract;
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException) { }
                try
                {
                    if (node.OutputSchema is not null)
                    {
                        var declared = PlanningGraphCompiler.ToJsonSchema(node.OutputSchema, catalog);
                        var actual = node.Type == "set" && node.Input.Kind is not ("projection" or "dynamic_mapping") ? ValueSchema(node.Input, new(StringComparer.Ordinal)) : ValueSchema(new() { Kind = "output", Source = node.Key }, new(StringComparer.Ordinal));
                        if (actual is not null && !(verifiedGate && node.Key == PlanningConfirmationGuards.Assert && workflow.Key == graph.Entrypoint) && !TypesFit(actual, declared, allowUnresolved: node.Type == "set")) errors.Add(node.Type == "set"
                            ? new("SET_OUTPUT_INVALID", location + "/input", "The set input is its result and does not satisfy the declared output contract. Compute the declared fields inside input; a context object cannot stand in for the calculation.")
                            : new("OUTPUT_TYPE_MISMATCH", location + "/outputSchema", "The declared output is not established by the actual computation or producer contract."));
                        if (node.Type == "set" && IsLiteral(node.Input))
                            errors.AddRange(PlanningContractValidation.ValidateInstanceFindings(Literal(node.Input), declared).Select(e => new PlanningDiagnostic("SET_OUTPUT_INVALID", PlanningValues.LiteralLocation(node.Input, location + "/input", e.InstancePointer), e.Message, Rule: e.Rule)));
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException) { /* Independent fallback/reference diagnostics follow. */ }
                try
                {
                    if (structured.TryGetValue(node.Key, out var resultSchema))
                        for (var ei = 0; ei < node.OnError.Count; ei++)
                            // Only continuation publishes a replacement result. A stop
                            // handler's output is discarded by WorkflowEngine; its values
                            // still receive the normal dependency/expression checks below.
                            if (node.OnError[ei].Action == "continue")
                            {
                                var fallback = node.OnError[ei].SetOutput;
                                var fallbackSchema = fallback is null ? null : ValueSchema(fallback, new(StringComparer.Ordinal));
                                // WorkflowEngine validates the resolved continuation's
                                // json against this contract before exposing any result.
                                if (fallbackSchema?["properties"]?["json"] is not JsonObject jsonSchema || !TypesFit(jsonSchema, resultSchema, allowUnresolved: true))
                                {
                                    var memberIndex = fallback?.Members.FindIndex(m => m.Name == "json") ?? -1;
                                    errors.Add(new("STRUCTURED_FALLBACK_INVALID", location + "/onError/" + ei + "/setOutput" + (memberIndex < 0 ? "" : "/members/" + memberIndex + "/value"),
                                        "The fallback json member must satisfy the structured result contract (type " + resultSchema["type"]?.ToJsonString() + "). Structured objects remain objects, not serialized JSON strings; raw tool results belong in response."));
                                }
                            }
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException) { /* Dedicated reference diagnostics follow. */ }
                if (node.Type == "set" && node.Input.Kind == "projection")
                {
                    try
                    {
                        if (node.Input.Members.Any(m => m.Name is not ("value" or "paths" or "each")))
                            throw new InvalidOperationException("Projection contains undeclared settings.");
                        var each = Member(node.Input, "each");
                        if (each is not null && each is not { Kind: "boolean", Boolean: not null })
                            throw new InvalidOperationException("Projection mode must be a literal boolean.");
                        var source = Member(node.Input, "value") ?? throw new InvalidOperationException("Projection needs a source value.");
                        var paths = Member(node.Input, "paths");
                        if (paths is not { Kind: "array", Items.Count: > 0 })
                            throw new InvalidOperationException("Projection needs declared property paths.");
                        foreach (var projection in paths.Items)
                        {
                            if (projection is not { Kind: "array" } || projection.Items.Any(p => p.Kind != "string" || p.Text is null))
                                throw new InvalidOperationException("Projection paths must be declared literal property names.");
                            // Identity projection validates the whole value before establishing its type.
                            // It never grants field access on an unchecked opaque producer.
                            if (projection.Items.Count == 0) continue;
                            var contract = ValueSchema(source, new(StringComparer.Ordinal)) ?? throw new InvalidOperationException("Check the whole source against its authoritative target before projecting fields.");
                            if (each?.Boolean == true) contract = contract["items"] as JsonObject ?? throw new InvalidOperationException("Per-item projection needs an established item contract.");
                            var selected = AtPath(contract, projection.Items.Select(p => p.Text!).ToList(), projection: true, partial: true);
                            var output = node.OutputSchema is null ? null : PlanningGraphCompiler.ToJsonSchema(node.OutputSchema, catalog);
                            var expected = (each?.Boolean == true ? output?["properties"]?["value"]?["items"] : output?["properties"]?["value"]) as JsonObject;
                            if (expected is not null && !TypesFit(selected, expected))
                                throw new InvalidOperationException("The projected field does not satisfy the declared output contract.");
                        }
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException)
                    {
                        errors.Add(new("PROJECTION_CONTRACT_INVALID", location + "/input", ex.Message + " Control results retain child executor envelopes; MCP business fields are under response and called workflow outputs are under outputs."));
                    }
                }
                if (node.Input.Kind == "dynamic_mapping")
                {
                    var each = Member(node.Input, "each");
                    var inferEach = Member(node.Input, "infer_each");
                    var adaptiveEach = Member(node.Input, "adaptive_each");
                    if (node.Type != "set" || !catalog.AllowedStepTypes.Contains("mapping.dynamic") ||
                        node.OutputSchema is null || Member(node.Input, "sources") is not { Kind: "object", Members.Count: > 0 } ||
                        node.Input.Members.Count != 4 + (each is null ? 0 : 1) + (inferEach is null ? 0 : 1) + (adaptiveEach is null ? 0 : 1) ||
                        adaptiveEach is not null && adaptiveEach is not { Kind: "boolean", Boolean: not null } ||
                        inferEach is not null && inferEach is not { Kind: "boolean", Boolean: not null } || new[] { "objective", "binding", "producer_contract" }.Any(name =>
                            Member(node.Input, name) is not { Kind: "string", Text: { Length: > 0 } }))
                        errors.Add(new("CONTRACT_UNSATISFIED", location + "/input", "Deferred extraction requires approved sources, a literal objective, binding/contract identities, a target contract and permitted bounded runtime inference."));
                    if (each is not null && (each is not { Kind: "object", Members.Count: 2 } ||
                        new[] { "input", "output" }.Any(name => Member(each, name) is not { Kind: "string", Text: { Length: > 0 } })))
                        errors.Add(new("CONTRACT_UNSATISFIED", location + "/input/each", "Independent extraction needs literal source and result field names."));
                }
                CheckValue(node.Input, location + "/input");
                if (catalog.Capabilities.FirstOrDefault(c => c.Id == node.CapabilityId) is { } selectedCapability)
                    CheckContract(node.Type == "mcp.call" ? Member(node.Input, "request") : node.Input,
                        selectedCapability.InputSchema, location + "/input", "operation " + selectedCapability.Id, selectedCapability);
                if (node.Type == "workflow.call" && Member(node.Input, "ref")?.Source is { } called &&
                    graph.Workflows.SingleOrDefault(w => w.Key == called) is { } target)
                {
                    var contract = ObjectSchema(target.Inputs.Select(p => (p.Name, PlanningGraphCompiler.ToJsonSchema(p.Schema, catalog))), closed: true);
                    contract["required"] = new JsonArray(target.Inputs.Where(p => p.Required && p.Default is null).Select(p => (JsonNode?)JsonValue.Create(p.Name)).ToArray());
                    var args = Member(node.Input, "args") ?? new() { Kind = "object" };
                    // Historical host wrappers forwarded the complete declared input object.
                    if (args is { Kind: "expression", Text: "data.inputs" })
                        args = new() { Kind = "object", Members = workflow.Inputs.Select(p => new PlanningMember(p.Name, new() { Kind = "input", Source = p.Name })).ToList() };
                    CheckContract(args, contract, location + "/input/args", "workflow " + called);
                }
                if (node.Type == "mcp.call" && catalog.Capabilities.FirstOrDefault(c => c.Id == node.CapabilityId) is { } capability &&
                    capability.InputSchema["properties"] is JsonObject argumentSchemas && Member(node.Input, "request") is { Kind: "object" } arguments)
                {
                    var requestIndex = node.Input.Members.FindIndex(m => m.Name == "request");
                    var requestLocation = location + "/input/members/" + requestIndex + "/value";
                    foreach (var name in (capability.InputSchema["required"] as JsonArray ?? []).Select(n => n!.GetValue<string>()))
                        if (!arguments.Members.Any(m => m.Name == name && m.Value.Kind != PlanningValues.Omitted) && !capability.RequestBindings.Any(b => b.Path == "/" + PlanningSchemaReferences.Escape(name)))
                            errors.Add(new("CAPABILITY_ARGUMENT_MISSING", requestLocation, "The selected capability requires argument '" + name + "'.", Rule: "required:" + name));
                    for (var ai = 0; ai < arguments.Members.Count; ai++)
                    {
                        var member = arguments.Members[ai]; var field = requestLocation + "/members/" + ai + "/value";
                        if (member.Value.Kind == PlanningValues.Omitted) continue;
                        if (argumentSchemas[member.Name] is not JsonObject expected)
                        {
                            if (capability.InputSchema["additionalProperties"]?.ToString() == "false") errors.Add(new("CAPABILITY_ARGUMENT_UNKNOWN", field, "This capability does not declare argument '" + member.Name + "'."));
                            continue;
                        }
                        try
                        {
                            if (IsLiteral(member.Value))
                                errors.AddRange(PlanningContractValidation.ValidateInstanceFindings(Literal(member.Value), expected).Select(e => new PlanningDiagnostic("CAPABILITY_ARGUMENT_INVALID", PlanningValues.LiteralLocation(member.Value, field, e.InstancePointer), e.Message, Rule: e.Rule)));
                            else if (ValueSchema(member.Value, new(StringComparer.Ordinal)) is { } actual && !TypesFit(actual, expected))
                                errors.Add(new("CAPABILITY_ARGUMENT_TYPE", field, "The binding's producer type does not satisfy argument '" + member.Name + "'. Use an explicit validated transformation."));
                        }
                        catch (InvalidOperationException) { /* The reference diagnostic identifies unresolved producers. */ }
                    }
                }
                if (node.If is not null) CheckValue(node.If, location + "/if");
                if (node.Expr is not null) CheckValue(node.Expr, location + "/expr");
                if (node.Type == "switch" && node.Expr is { Kind: "input" or "output" } selector)
                {
                    try
                    {
                        var contract = ValueSchema(selector, new(StringComparer.Ordinal));
                        if (contract?["type"]?.ToString() == "string" && contract["enum"] is JsonArray { Count: > 0 } outcomes)
                            foreach (var branch in node.Cases.Where(c => c.When is null && c.Value is not null))
                                if (!outcomes.Any(v => v?.ToString() == branch.Value))
                                    errors.Add(new("SWITCH_CASE_UNREACHABLE", location + "/expr", "The selector contract declares " + outcomes.ToJsonString() +
                                        "; accepted case '" + branch.Value + "' cannot match. Preserve accepted routing and correct the selector computation or its producer contract."));
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException) { /* The reference/schema finding identifies the unresolved selector. */ }
                }
                for (var i = 0; i < node.Cases.Count; i++)
                    if (node.Cases[i].When is { } when) CheckValue(when, location + "/cases/" + i + "/when");
                for (var i = 0; i < node.OnError.Count; i++)
                {
                    if (node.OnError[i].If is { } condition) CheckValue(condition, location + "/onError/" + i + "/if");
                    if (node.OnError[i].SetOutput is { } value) CheckValue(value, location + "/onError/" + i + "/setOutput");
                }
            }
            for (var i = 0; i < workflow.Inputs.Count; i++)
                if (workflow.Inputs[i].Default is { } value)
                {
                    var location = path + "/inputs/" + i + "/default";
                    CheckValue(value, location);
                    if (!IsLiteral(value)) errors.Add(new("INPUT_DEFAULT_INVALID", location,
                        "Input defaults require literal values. Remove the default when this is a required runtime input; an explicit null value is different from no default."));
                    else try
                    {
                        var schema = PlanningGraphCompiler.ToJsonSchema(workflow.Inputs[i].Schema, catalog);
                        errors.AddRange(PlanningContractValidation.ValidateInstanceFindings(Literal(value), schema).Select(e => new PlanningDiagnostic(
                            "INPUT_DEFAULT_INVALID", PlanningValues.LiteralLocation(value, location, e.InstancePointer),
                            e.Message + " Correct the input declaration's default. Use default: null for no default; kind=null is an explicit value.", Rule: e.Rule)));
                    }
                    catch (InvalidOperationException) { /* The invalid input schema has its own diagnostic. */ }
                }
            for (var i = 0; i < workflow.Outputs.Count; i++)
            {
                var output = workflow.Outputs[i];
                var location = path + "/outputs/" + i;
                CheckValue(output.Value, location + "/value");
                try
                {
                    var actual = ValueSchema(output.Value, new(StringComparer.Ordinal));
                    var expected = PlanningGraphCompiler.ToJsonSchema(output.Schema, catalog);
                    if (actual is not null && !TypesFit(actual, expected))
                        errors.Add(new("OUTPUT_TYPE_MISMATCH", location + "/schema", "The boundary type is not established by its producer contract."));
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException) { /* The reference/schema diagnostic is reported at its own location. */ }
            }

            resolved?.Invoke(value => ValueSchema(value, new(StringComparer.Ordinal)));

            void CheckContract(PlanningValue? value, JsonObject expected, string location, string consumer, PlanningCapability? capability = null)
            {
                try
                {
                    if (capability is not null)
                    {
                        var clone = JsonSerializer.SerializeToNode(value ?? new() { Kind = "object" }, PlanningJsonContext.Default.PlanningValue)!
                            .Deserialize(PlanningJsonContext.Default.PlanningValue)!;
                        value = PlanningCapabilityArguments.Apply(clone, capability, acceptExisting: true);
                    }
                    var compatible = value is not null && (IsLiteral(value)
                        ? PlanningContractValidation.ValidateInstance(Literal(value), expected).Count == 0
                        : ValueSchema(value, new(StringComparer.Ordinal)) is { } actual && TypesFit(actual, expected));
                    if (compatible) return;
                    var sources = value is null ? "no binding" : string.Join(", ", PlanningDataflow.References(value).Select(v => v.Kind + ":" + v.Source + "/" + string.Join('/', v.Path)).Distinct());
                    errors.Add(new("CONTRACT_UNSATISFIED", location, "The complete input contract for " + consumer +
                        " is not satisfied by " + (sources.Length == 0 ? "the supplied literal values" : sources) + ". Required fields, types and constraints must be established before mapping.", ValidationStage: "contract"));
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException)
                { errors.Add(new("CONTRACT_UNSATISFIED", location, "Cannot establish the input contract for " + consumer + ": " + ex.Message, ValidationStage: "contract")); }
            }

            void CheckValue(PlanningValue value, string location)
            {
                if (value.Kind is "predicate" or "arithmetic" or "string_operation" or "json" or "array_length" or "flatten" or "lookup" or "at_index" or "object_view")
                    try { _ = ValueSchema(value, new(StringComparer.Ordinal)); }
                    catch (InvalidOperationException ex) { errors.Add(new("COMPUTATION_CONTRACT_INVALID", location, ex.Message)); }
                if (value.Kind == "workflow" && !graph.Workflows.Any(w => w.Key == value.Source))
                    errors.Add(new("WORKFLOW_REFERENCE_INVALID", location + "/source", "The workflow reference has no declared workflow. Input ports require input references; step results require output references."));
                if (value.ResultChannel is not (null or "default" or "structured" or "envelope") || (value.ResultChannel is not null && value.Kind != "output"))
                    errors.Add(new("RESULT_CHANNEL_INVALID", location + "/resultChannel", "Only output references select default, structured or supported result-envelope channels."));
                if (value.Kind is "loop_item" or "loop_index" or "loop_previous")
                {
                    var loop = nodes.FirstOrDefault(n => n.Node.Key == value.Source && n.Node.Type is "loop.sequential" or "loop.parallel");
                    var whileIndex = loop.Node?.Input.Members.FindIndex(m => m.Name == "while") ?? -1;
                    var inCondition = whileIndex >= 0 && value.Kind != "loop_item" && location.StartsWith(loop.Path + "/input/members/" + whileIndex + "/value", StringComparison.Ordinal);
                    if (loop.Node is null || value.Kind == "loop_previous" && loop.Node.Type != "loop.sequential" ||
                        !inCondition && !location.StartsWith(loop.Path + "/steps/", StringComparison.Ordinal))
                        errors.Add(new("LOOP_BINDING_SCOPE_INVALID", location, "Loop bindings are scoped to their loop body; previous results and indices may also be used in that loop's while condition. Previous results require sequential execution."));
                }
                if (value.Kind is "present" or "output" or "input" or "loop_item" or "loop_index" or "loop_previous" or "artifact_collection")
                {
                    try { _ = ValueSchema(value, new(StringComparer.Ordinal)); }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException)
                    { errors.Add(new("OUTPUT_REFERENCE_INVALID", location, ex.Message, Rule: value.Kind == "output" ? "producer:" + value.Source : null)); }
                }
                for (var i = 0; i < value.Members.Count; i++) CheckValue(value.Members[i].Value, location + "/members/" + i + "/value");
                for (var i = 0; i < value.Items.Count; i++) CheckValue(value.Items[i], location + "/items/" + i);
            }

            JsonObject? ValueSchema(PlanningValue value, HashSet<string> visiting)
            {
                if (value.Kind is "projection" or "dynamic_mapping") return null; // Checked only as a complete set input, below.
                if (value.Kind is "predicate" or "arithmetic" or "string_operation" or "json" or "array_length" or "flatten" or "lookup" or "at_index" or "object_view") return PlanningValues.ComputationContract(value, operand => ValueSchema(operand, visiting));
                if (value.Kind == "present")
                {
                    if (value.Source is null || !byKey.ContainsKey(value.Source) || value.Path.Count != 0 || value.ResultChannel is not null ||
                        value.Text is not null || value.Number is not null || value.Boolean is not null || value.Members.Count != 0 || value.Items.Count != 0)
                        throw new InvalidOperationException("Presence requires only an existing stage source.");
                    return new() { ["type"] = "boolean" };
                }
                if (value.Kind == "loop_previous")
                {
                    var loop = byKey.GetValueOrDefault(value.Source ?? "");
                    if (loop?.Type != "loop.sequential") throw new InvalidOperationException("Previous iteration results require a sequential loop.");
                    var key = "loop_previous:" + loop.Key;
                    if (!visiting.Add(key)) throw new InvalidOperationException("The previous iteration needs established child result contracts.");
                    try
                    {
                        var previous = AtPath(ChildSchema(loop.Steps, visiting), value.Path).DeepClone().AsObject();
                        if (previous["type"] is JsonValue type) previous["type"] = new JsonArray(type.DeepClone(), JsonValue.Create("null"));
                        else if (previous["type"] is JsonArray types && !types.Any(t => t?.ToString() == "null")) types.Add((JsonNode?)JsonValue.Create("null"));
                        else if (previous["type"] is null) previous = new() { ["anyOf"] = new JsonArray(previous, new JsonObject { ["type"] = "null" }) };
                        return previous;
                    }
                    finally { visiting.Remove(key); }
                }
                if (value.Kind == "artifact_collection")
                {
                    var loop = byKey.GetValueOrDefault(value.Source ?? "");
                    var child = loop?.Steps.SingleOrDefault(n => n.Key == value.Path.FirstOrDefault());
                    if (loop?.Type is not ("loop.sequential" or "loop.parallel") || loop.If is not null || child?.Type != "mcp.call" || child.If is not null || child.OnError.Any(h => h.Action == "continue") ||
                        value.Path.Count < 3 || value.Path[1] != "response" || value.ResultChannel is not null ||
                        catalog.Capabilities.FirstOrDefault(c => c.Id == child.CapabilityId)?.ArtifactContract?.Produces.Any(p => p.Encoding == "json_array" &&
                            p.Pointer == "/" + string.Join("/", value.Path.Skip(2).Select(PlanningSchemaReferences.Escape))) != true)
                        throw new InvalidOperationException("Artifact collection requires an unconditional original producer with a declared JSON-array encoding, reached through its completed loop.");
                    _ = ValueSchema(new() { Kind = "output", Source = loop.Key, Path = new[] { "results", "0" }.Concat(value.Path).ToList() }, visiting);
                    return new JsonObject { ["type"] = "string" };
                }
                if (value.Kind is "loop_item" or "loop_index")
                {
                    var loop = byKey.GetValueOrDefault(value.Source ?? "");
                    if (loop is null || loop.Type is not ("loop.sequential" or "loop.parallel")) throw new InvalidOperationException("The loop binding has no declared loop producer.");
                    if (value.Kind == "loop_index") return AtPath(new JsonObject { ["type"] = "integer" }, value.Path);
                    var itemContractKey = "loop_item:" + loop.Key;
                    if (!visiting.Add(itemContractKey)) throw new InvalidOperationException("A loop cannot consume its own item before iteration.");
                    try
                    {
                        var items = Member(loop.Input, "items") ?? throw new InvalidOperationException("Resolve the loop's input.items contract before generating its body.");
                        var array = ValueSchema(items, visiting);
                        var item = array?["items"] as JsonObject ?? throw new InvalidOperationException("The loop's item type is unresolved. Establish a typed array producer before generating its body.");
                        return AtPath(item, value.Path);
                    }
                    finally { visiting.Remove(itemContractKey); }
                }
                if (value.Kind == "input")
                {
                    if (value.Source is null && value.Path.Count == 0)
                    {
                        var all = ObjectSchema(workflow.Inputs.Select(p => (p.Name, PlanningGraphCompiler.ToJsonSchema(p.Schema, catalog))), closed: true);
                        all["required"] = new JsonArray(workflow.Inputs.Where(p => p.Required || p.Default is not null).Select(p => (JsonNode?)JsonValue.Create(p.Name)).ToArray());
                        return all;
                    }
                    var input = workflow.Inputs.FirstOrDefault(p => p.Name == value.Source)
                        ?? throw new InvalidOperationException("The input reference has no declared input producer.");
                    return AtPath(PlanningGraphCompiler.ToJsonSchema(input.Schema, catalog), value.Path);
                }
                if (value.Kind == "output")
                {
                    if (value.Source is null || !byKey.TryGetValue(value.Source, out var producer))
                        throw new InvalidOperationException("The output reference has no declared node producer. Use the node key, not an output alias.");
                    if (!visiting.Add(producer.Key)) throw new InvalidOperationException("The output contract contains a cyclic producer reference.");
                    try
                    {
                        JsonObject? schema;
                        if (value.ResultChannel == "envelope")
                        {
                            if (producer.Type != "mcp.call") throw new InvalidOperationException("Only an MCP call exposes this result-envelope contract.");
                            schema = Envelope(producer, visiting);
                        }
                        else if (value.ResultChannel == "structured")
                        {
                            if (!structured.TryGetValue(producer.Key, out schema))
                                throw new InvalidOperationException("The producer has no valid structured-output contract. Declare it before selecting the structured channel.");
                        }
                        else if (producer.Type == "mcp.call")
                        {
                            schema = catalog.Capabilities.FirstOrDefault(c => c.Id == producer.CapabilityId) is { } operation
                                ? PlanningOperationResults.Resolve(producer.Type, operation.OutputSchema, null) : null;
                            foreach (var handler in producer.OnError.Where(h => h.Action == "continue"))
                            {
                                var response = handler.SetOutput is { } fallback ? Member(fallback, "response") : null;
                                if (response is null || schema is { Count: > 0 } && (ValueSchema(response, visiting) is not { } fallbackContract || !TypesFit(fallbackContract, schema)))
                                    throw new InvalidOperationException("The producer can continue without its declared raw response contract. Preserve response in the fallback or select a validated structured channel.");
                            }
                        }
                        else if (producer.Type == "agent.run")
                        {
                            var contract = catalog.Capabilities.FirstOrDefault(c => c.Id == producer.CapabilityId)?.OutputSchema
                                ?? catalog.StepContracts[producer.Type]?["output"] as JsonObject;
                            schema = contract is null ? null : PlanningOperationResults.Resolve(producer.Type, contract, Member(producer.Input, "output_schema"));
                            foreach (var handler in producer.OnError.Where(h => h.Action == "continue"))
                                if (schema is null || handler.SetOutput is not { } fallback ||
                                    ValueSchema(fallback, visiting) is not { } fallbackSchema || !TypesFit(fallbackSchema, schema))
                                    throw new InvalidOperationException("The agent can continue without its declared result contract.");
                        }
                        else if (producer.Type == "workflow.call")
                        {
                            var target = graph.Workflows.FirstOrDefault(w => w.Key == Member(producer.Input, "ref")?.Source);
                            // A workflow call returns exactly its declared exports. Keep
                            // those members closed while preserving each original child contract.
                            schema = target is null ? null : ObjectSchema(target.Outputs.Select(o => (o.Name, PlanningGraphCompiler.ToJsonSchema(o.Schema, catalog))), closed: target.Outputs.Count > 0);
                        }
                        else if (producer.Type is "set" or "mapping.dynamic") schema = producer.OutputSchema is not null ? PlanningGraphCompiler.ToJsonSchema(producer.OutputSchema, catalog) : ValueSchema(producer.Input, visiting);
                        else if (producer.Type == "template.render")
                        {
                            var mode = Member(producer.Input, "mode");
                            schema = TemplateRenderContract.OutputSchema(mode is null ? "text" : mode.Kind == "string" ? mode.Text : null);
                        }
                        else if (producer.Type == "sequence") schema = ChildSchema(producer.Steps, visiting);
                        else if (producer.Type == "parallel")
                        {
                            // Branch positions are fixed by accepted topology. Resolve an
                            // exact position against that branch, rather than pretending all
                            // heterogeneous array elements have the same producer contract.
                            if (value.Path.Count >= 2 && value.Path[0] == "branches")
                            {
                                if (!int.TryParse(value.Path[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index) ||
                                    index < 0 || index >= producer.Branches.Count || value.Path[1] != index.ToString(System.Globalization.CultureInfo.InvariantCulture))
                                    throw new InvalidOperationException("The parallel result binding has no declared branch at this position.");
                                return AtPath(ChildSchema(producer.Branches[index].Steps, visiting), value.Path.Skip(2).ToList());
                            }
                            schema = ObjectSchema([("branches", new JsonObject { ["type"] = "array", ["minItems"] = producer.Branches.Count, ["maxItems"] = producer.Branches.Count,
                                ["items"] = new JsonObject { ["anyOf"] = new JsonArray(producer.Branches.Select(b => (JsonNode?)ChildSchema(b.Steps, visiting)).ToArray()) } })]);
                        }
                        else if (producer.Type == "switch")
                        {
                            var selected = producer.Expr is { Kind: "string" } literal ? producer.Cases.FirstOrDefault(c => c.Value == literal.Text) : null;
                            if (selected is not null) schema = ChildSchema(selected.Steps, visiting);
                            else
                            {
                                var alternatives = producer.Cases.Select(c => (JsonNode?)ChildSchema(c.Steps, visiting)).ToList();
                                alternatives.Add(producer.Default.Count == 0 ? new JsonObject { ["type"] = "null" } : ChildSchema(producer.Default, visiting));
                                schema = new() { ["anyOf"] = new JsonArray(alternatives.ToArray()) };
                            }
                        }
                        else if (producer.Type is "loop.sequential" or "loop.parallel")
                        {
                            var children = PlanningGraphCompiler.Enumerate(producer.Steps).ToArray();
                            schema = ObjectSchema([("count", new JsonObject { ["type"] = "integer" }), ("results", new JsonObject { ["type"] = "array", ["items"] = ObjectSchema(children.Select(n => (n.Key, Envelope(n, visiting)))) })]);
                        }
                        else if (producer.Type == "human.input")
                            schema = HumanSchema(producer.Input);
                        else
                        {
                            var contract = catalog.Capabilities.FirstOrDefault(c => c.Id == producer.CapabilityId)?.OutputSchema
                                ?? catalog.StepContracts[producer.Type]?["output"] as JsonObject ?? BuiltInStepContracts.Get(producer.Type)?.OutputSchema;
                            schema = contract is null ? null : PlanningOperationResults.Resolve(producer.Type, contract, null);
                        }
                        if (schema is null) throw new InvalidOperationException("The producer needs an explicit typed output contract.");
                        return AtPath(schema.Count == 0 ? PlanningContractShapes.Opaque() : schema, value.Path);
                    }
                    finally { visiting.Remove(producer.Key); }
                }
                var inferred = value.Kind switch
                {
                    "string" => new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(value.Text ?? "") },
                    "number" => new JsonObject { ["type"] = value.Number is { } n && n == Math.Truncate(n) ? "integer" : "number", ["enum"] = new JsonArray(JsonValue.Create(value.Number)) },
                    "boolean" => new JsonObject { ["type"] = "boolean", ["enum"] = new JsonArray(JsonValue.Create(value.Boolean)) },
                    "template" => new JsonObject { ["type"] = "string" },
                    "null" => new JsonObject { ["type"] = "null" },
                    "object" => ObjectSchema(value.Members.Where(m => m.Value.Kind != PlanningValues.Omitted).Select(m => (m.Name, ValueSchema(m.Value, visiting) ?? new JsonObject())), closed: true),
                    "array" when value.Items.Count == 0 => new JsonObject { ["type"] = "array", ["maxItems"] = 0, ["const"] = new JsonArray() },
                    // A projected field can still belong to its producer's schema.
                    // The inferred union owns copies, including repeated references.
                    "array" => new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["anyOf"] = new JsonArray(value.Items.Select(v => (ValueSchema(v, visiting) ?? new JsonObject()).DeepClone()).ToArray()) } },
                    _ => null
                };
                if (inferred is not null && IsLiteral(value)) inferred["const"] = Literal(value);
                return inferred;
            }

            JsonObject ChildSchema(IEnumerable<PlanningNode> children, HashSet<string> visiting)
            {
                var nodes = children.ToArray();
                var result = ObjectSchema(nodes.Select(n => (n.Key, Envelope(n, visiting))));
                result["required"] = new JsonArray(nodes.Where(n => n.If is null).Select(n => (JsonNode?)JsonValue.Create(n.Key)).ToArray());
                return result;
            }

            JsonObject Envelope(PlanningNode node, HashSet<string> visiting)
            {
                var schema = node.Type == "mcp.call"
                    ? ObjectSchema([("response", catalog.Capabilities.FirstOrDefault(c => c.Id == node.CapabilityId)?.OutputSchema ?? new JsonObject())])
                    : ValueSchema(new() { Kind = "output", Source = node.Key }, visiting) ?? new JsonObject();
                if (node.Type == "workflow.call") schema = ObjectSchema([("outputs", schema)]);
                if (structured.TryGetValue(node.Key, out var json))
                {
                    schema = (JsonObject)schema.DeepClone();
                    schema["properties"] ??= new JsonObject(); schema["properties"]!["json"] = json.DeepClone();
                    schema["required"] ??= new JsonArray();
                    if (!schema["required"]!.AsArray().Any(p => p?.ToString() == "json")) schema["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("json"));
                }
                if (node.Type == "mcp.call" && node.OnError.Any(h => h.Action == "continue"))
                {
                    var alternatives = new JsonArray(schema);
                    foreach (var handler in node.OnError.Where(h => h.Action == "continue"))
                    {
                        var guardedJson = structured.GetValueOrDefault(node.Key);
                        var fallbackSchema = handler.SetOutput is { Kind: "object" } members && guardedJson is not null
                            ? ObjectSchema(members.Members.Select(m => (m.Name, m.Name == "json" ? guardedJson : ValueSchema(m.Value, visiting) ?? new JsonObject())))
                            : handler.SetOutput is { } fallback ? ValueSchema(fallback, visiting)?.DeepClone().AsObject() ?? new JsonObject() : new JsonObject { ["type"] = "null" };
                        if (structured.TryGetValue(node.Key, out var requiredJson))
                        {
                            // Every successful continuation passes the runtime guard.
                            // Other envelope fields still derive from the fallback.
                            fallbackSchema["type"] = "object"; fallbackSchema["properties"] ??= new JsonObject();
                            fallbackSchema["properties"]!["json"] = requiredJson.DeepClone();
                            fallbackSchema["required"] ??= new JsonArray();
                            if (!fallbackSchema["required"]!.AsArray().Any(p => p?.ToString() == "json")) fallbackSchema["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("json"));
                        }
                        alternatives.Add((JsonNode)fallbackSchema);
                    }
                    return new JsonObject { ["anyOf"] = alternatives };
                }
                return schema;
            }
        }
        return errors.DistinctBy(d => (d.Code, d.Location, d.Message)).ToArray();

        void CheckSchema(PlanningSchema schema, string location, bool boundary, string? code = null, string? producer = null)
        {
            // Report independent leaf failures at their actual planning coordinates.
            // Repeating the same conversion exception at every ancestor would turn
            // a one-field correction back into a complete schema replacement.
            var before = errors.Count;
            for (var i = 0; i < schema.Properties.Count; i++) CheckSchema(schema.Properties[i].Schema, location + "/properties/" + i + "/schema", false, code);
            if (schema.Items is not null) CheckSchema(schema.Items, location + "/items", false, code);
            if (schema.AdditionalProperties is not null) CheckSchema(schema.AdditionalProperties, location + "/additionalProperties", false, code);
            if (errors.Count != before) return;
            try
            {
                var json = PlanningGraphCompiler.ToJsonSchema(schema, catalog);
                var findings = PlanningContractValidation.ValidateSchema(json);
                if (findings.Count > 0) throw new InvalidOperationException(string.Join("; ", findings));
                if (boundary) { RequireTyped(json, 0); _ = PlanningGraphCompiler.ToFlowSchema(json); }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException)
            { errors.Add(new(code ?? (schema.CapabilityId is not null || schema.SchemaPointer is not null ? "SCHEMA_REFERENCE_INVALID" : "SCHEMA_INVALID"), location, ex.Message,
                Rule: producer is null ? null : "producer:" + producer)); }
        }
    }

    internal static bool TypesFit(JsonObject actual, JsonObject expected, bool allowUnresolved = false) =>
        PlanningContractCompatibility.Fits(actual, expected, allowUnresolved);

    internal static JsonObject AtPath(JsonObject root, List<string> path, bool projection = false, bool partial = false)
    {
        root = PlanningSchemaReferences.ExpandLocalReferences(root);
        return Read(root, 0, 0);
        JsonObject Read(JsonObject current, int position, int depth)
        {
            if (depth > 64) throw new InvalidOperationException("The producer schema traversal exceeds the supported depth.");
            if (position == path.Count) return current;
            var count = 0;
            while (current["$ref"] is JsonValue reference)
            {
                if (++count > 32 || !reference.TryGetValue<string>(out var text) || !text.StartsWith("#/", StringComparison.Ordinal) || PlanningSchemaReferences.Read(root, text[1..]) is not JsonObject resolved)
                    throw new InvalidOperationException("The producer schema reference cannot be resolved without losing constraints.");
                current = resolved;
            }
            if (projection && (current.Count == 0 || current["x-gnougo-opaque"]?.ToString() == "true"))
                throw new InvalidOperationException("Validate the whole opaque source before projecting its fields.");
            if ((current["anyOf"] ?? current["oneOf"]) is JsonArray alternatives)
            {
                if (alternatives.Count == 0) throw new InvalidOperationException("The producer schema has no possible result.");
                var selected = new JsonArray();
                foreach (var alternative in alternatives)
                {
                    try { selected.Add(Read(alternative!.AsObject(), position, depth + 1).DeepClone()); }
                    catch (PathUnavailableException) when (partial) { }
                }
                if (selected.Count == 0) throw new PathUnavailableException("No producer alternative declares projection path " + string.Join(".", path) + ".");
                return new() { ["anyOf"] = selected };
            }
            var segment = path[position];
            if (!partial && current["properties"]?[segment] is not null && !(current["required"] as JsonArray ?? []).Any(n => n?.GetValue<string>() == segment))
                throw new InvalidOperationException("The selected field is optional in its producer contract. Guard its presence or use a validated transformation before requiring it.");
            var child = current["properties"]?[segment] as JsonObject ??
                (!projection && int.TryParse(segment, out var index) && index >= 0 ? current["items"] as JsonObject : null) ??
                current["additionalProperties"] as JsonObject ??
                throw new PathUnavailableException("The selected result field is not declared by the producer. Use a declared field or a validated structured/local transformation.");
            return Read(child, position + 1, depth + 1);
        }
    }

    private sealed class PathUnavailableException(string message) : InvalidOperationException(message);

    internal static PlanningValue? Member(PlanningValue value, string name) => value.Members.FirstOrDefault(m => m.Name == name)?.Value;

    internal static bool IsLiteral(PlanningValue value) => value.Kind is "null" or "number" or "boolean" ||
        value.Kind == "string" && value.Text?.Contains("${", StringComparison.Ordinal) != true ||
        value.Kind == "object" && value.Members.All(m => IsLiteral(m.Value)) || value.Kind == "array" && value.Items.All(IsLiteral);

    private static JsonObject HumanSchema(PlanningValue input)
    {
        return HumanInputContract.ResolveOutputSchema(new JsonObject(input.Members.Where(m => m.Name is "mode" or "choices" or "fields")
            .Select(m => new KeyValuePair<string, JsonNode?>(m.Name, Literal(m.Value)))));
    }

    internal static JsonNode? Literal(PlanningValue value) => value.Kind switch
    {
        "null" => null,
        "string" when value.Text?.Contains("${", StringComparison.Ordinal) != true => JsonValue.Create(value.Text ?? ""),
        "number" => JsonValue.Create(value.Number),
        "boolean" => JsonValue.Create(value.Boolean),
        "object" => new JsonObject(value.Members.Where(m => m.Value.Kind != PlanningValues.Omitted).Select(m => new KeyValuePair<string, JsonNode?>(m.Name, Literal(m.Value)))),
        "array" => new JsonArray(value.Items.Select(Literal).ToArray()),
        _ => throw new InvalidOperationException("A schema configuration requires literals, not data references or expressions.")
    };

    private static JsonObject ObjectSchema(IEnumerable<(string Name, JsonObject Schema)> properties, bool closed = false)
    {
        var members = properties.ToArray();
        return new()
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(members.Select(p => new KeyValuePair<string, JsonNode?>(p.Name, p.Schema.DeepClone()))),
            ["required"] = new JsonArray(members.Select(p => (JsonNode?)JsonValue.Create(p.Name)).ToArray()),
            ["additionalProperties"] = !closed
        };
    }

    private static bool HasType(JsonNode? type, string name) => type is JsonValue scalar && scalar.TryGetValue<string>(out var value) && value == name ||
        type is JsonArray union && union.Any(t => t is JsonValue item && item.TryGetValue<string>(out var candidate) && candidate == name);

    internal static void RequireTyped(JsonObject schema, int depth, string pointer = "")
    {
        if (PlanningContractShapes.IsOpaque(schema)) return;
        InvalidOperationException Invalid(string message) => new(message + " Schema path: '" + (pointer.Length == 0 ? "/" : pointer) + "'.");
        if (depth > 32) throw Invalid("Schema nesting exceeds 32 levels.");
        if (schema.ContainsKey("const") || schema["enum"] is JsonArray { Count: > 0 }) return;
        if (schema["allOf"] is JsonArray && PlanningValues.Established(schema)) return;
        var type = schema["type"];
        if (type is null && schema["$ref"] is null && schema["anyOf"] is null && schema["oneOf"] is null)
            throw Invalid("An output schema requires a concrete type.");
        if (HasType(type, "object"))
        {
            var properties = schema["properties"] as JsonObject;
            if ((properties is null || properties.Count == 0) && schema["additionalProperties"] is not JsonObject && schema["additionalProperties"]?.ToString() != "false")
                throw Invalid("An object output requires declared properties or typed additional properties; required names alone are insufficient.");
        }
        if (HasType(type, "array") && schema["items"] is not JsonObject && !PlanningValues.Established(schema))
            throw Invalid("An array output requires typed items.");
        foreach (var (name, child) in schema["properties"] as JsonObject ?? [])
            if (child is JsonObject field) RequireTyped(field, depth + 1, pointer + "/properties/" + PlanningSchemaReferences.Escape(name));
        if (schema["items"] is JsonObject items) RequireTyped(items, depth + 1, pointer + "/items");
        if (schema["additionalProperties"] is JsonObject additional) RequireTyped(additional, depth + 1, pointer + "/additionalProperties");
    }

    internal static IEnumerable<(PlanningNode Node, string Path)> Located(List<PlanningNode> nodes, string path)
    {
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i]; var location = path + "/" + i;
            yield return (node, location);
            foreach (var child in Located(node.Steps, location + "/steps").Concat(Located(node.Default, location + "/default"))) yield return child;
            for (var b = 0; b < node.Branches.Count; b++) foreach (var child in Located(node.Branches[b].Steps, location + "/branches/" + b + "/steps")) yield return child;
            for (var c = 0; c < node.Cases.Count; c++) foreach (var child in Located(node.Cases[c].Steps, location + "/cases/" + c + "/steps")) yield return child;
        }
    }
}
