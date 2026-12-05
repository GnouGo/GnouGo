using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning;

/// <summary>Independent technical checks run together, before a bounded replan.</summary>
public static class PlanningExecutableValidation
{
    public static IReadOnlyList<PlanningDiagnostic> Validate(PlanningGraph graph, PlanningCatalog catalog)
        => Validate(graph, catalog, advisoryOptimization: false);

    internal static IReadOnlyList<PlanningDiagnostic> Validate(PlanningGraph graph, PlanningCatalog catalog, bool advisoryOptimization)
    {
        var errors = PlanningStructureValidation.Validate(graph, catalog, advisoryOptimization).ToList();
        // Only broken identities or cycles prevent safe traversal. Report independent
        // contract errors together so one scope error does not consume an entire replan.
        if (errors.Any(d => d.Code is "WORKFLOW_IDENTITIES_INVALID" or "NODE_IDENTITIES_INVALID" or "PORT_IDENTITIES_INVALID" or "ENTRYPOINT_INVALID" or "DEPENDENCY_CYCLE")) return errors;
        errors.AddRange(PlanningArtifactBindings.PrerequisiteFindings(graph, catalog));
        errors.AddRange(PlanningArtifactBindings.LifecycleFindings(graph, catalog));
        errors.AddRange(PlanningDataflow.Validate(graph, catalog));
        errors.AddRange(PlanningConfirmationGuards.Validate(graph, catalog));
        Script(graph.Functions, "/functions");
        for (var wi = 0; wi < graph.Workflows.Count; wi++)
        {
            var workflow = graph.Workflows[wi]; var path = "/workflows/" + wi;
            Func<PlanningValue, JsonObject>? resolver = null;
            JsonObject ResolveContract(PlanningValue value)
                => (resolver ??= PlanningGraphValidation.ValueContractResolver(graph, workflow, catalog))(value);

            Script(workflow.Functions, path + "/functions");
            foreach (var (node, location) in PlanningGraphValidation.Located(workflow.Steps, path + "/steps").Concat(PlanningGraphValidation.Located(workflow.Finally, path + "/finally")))
            {
                if (node.Expr is not null && node.Type != "switch") errors.Add(new("NATIVE_FIELD_UNSUPPORTED", location + "/expr", "Only switch uses expr. Compute set outputs in input values; do not put a transformation in an ignored field."));
                if (node.Type == "switch" && node.Expr is { } selector)
                {
                    try
                    {
                        var contract = ResolveContract(selector);
                        var outcomes = contract["type"]?.ToString() == "boolean" ? new[] { "true", "false" }
                            : contract["enum"] is JsonArray values ? values.Select(v => v is JsonValue j && j.TryGetValue<string>(out var label) ? label : v?.ToJsonString()).OfType<string>().ToArray() : null;
                        if (outcomes is not null && node.Cases.Any(c => c.Value is not null && !outcomes.Contains(c.Value, StringComparer.Ordinal)))
                            errors.Add(new("SWITCH_OUTCOME_UNREACHABLE", location + "/expr",
                                "The selector's declared outcomes (" + string.Join(", ", outcomes) + ") cannot match the accepted case labels " + new JsonArray(node.Cases.Where(c => c.Value is not null).Select(c => (JsonNode?)JsonValue.Create(c.Value)).ToArray()).ToJsonString() + ". Map the exact producer result to those labels explicitly; unmatched values take the retained default. Presentation choices are not confirmation response values."));
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException) { /* An unresolved selector is checked by binding and scenario validation. */ }
                }
                if (node.Type is "loop.sequential" or "loop.parallel")
                    for (var memberIndex = 0; memberIndex < node.Input.Members.Count; memberIndex++)
                    {
                        var member = node.Input.Members[memberIndex];
                        if (member.Name is not ("items" or "over")) continue;
                        try
                        {
                            var contract = ResolveContract(member.Value);
                            if (contract["type"]?.ToString() != "array" ||
                                contract["items"] is not JsonObject && contract["maxItems"]?.ToString() != "0")
                                throw new InvalidOperationException("The loop item schema is unresolved.");
                        }
                        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException)
                        {
                            errors.Add(new("LOOP_ITEMS_CONTRACT_UNRESOLVED", location + "/input/members/" + memberIndex + "/value",
                                "Select a typed array producer with an established item schema. A computation or an array test cannot establish item types; synthesize and validate a typed producer before iteration when transformation is required.", ValidationStage: "dataflow"));
                        }
                    }
                Values(node.Input, location + "/input", adaptation: node.Type == "set");
                if (node.Expr is not null) Values(node.Expr, location + "/expr");
                if (node.If is not null) Condition(node.If, location + "/if");
                for (var i = 0; i < node.Cases.Count; i++) if (node.Cases[i].When is { } when) Condition(when, location + "/cases/" + i + "/when");
                for (var i = 0; i < node.OnError.Count; i++)
                {
                    if (node.OnError[i].If is { } condition) Condition(condition, location + "/onError/" + i + "/if");
                    if (node.OnError[i].SetOutput is { } value) Values(value, location + "/onError/" + i + "/setOutput");
                }
                try
                {
                    // set resolves its entire input value at runtime and can assert the result schema.
                    if (node.Type == "set" && node.Input.Kind is "expression" or "input" or "output" or "loop_item" or "loop_index" or "loop_previous" or "artifact_collection" or "projection" or "dynamic_mapping") continue;
                    var preview = Preview(node.Input);
                    var input = preview as JsonObject ?? throw new InvalidOperationException("This step requires an object input. For set, put computations in input values or supply an object-producing expression.");
                    var capability = catalog.Capabilities.FirstOrDefault(c => c.Id == node.CapabilityId);
                    if (capability is not null)
                    {
                        foreach (var (key, value) in capability.FixedInput) input[key] ??= value?.DeepClone();
                        if (node.Type == "mcp.call") { input["server"] ??= capability.Server; input["method"] ??= capability.Method; input["kind"] ??= capability.Kind; }
                    }
                    var registered = catalog.StepContracts[node.Type] as JsonObject;
                    var declaredContract = registered?["input"] is JsonObject inputSchema && registered["output"] is JsonObject outputSchema
                        ? new StepContract(inputSchema, outputSchema, InputRequired: true) : BuiltInStepContracts.Get(node.Type);
                    if (declaredContract is { } contract)
                        errors.AddRange(PlanningContractValidation.ValidateStepInput(input, contract).Select(d => new PlanningDiagnostic("NATIVE_INPUT_INVALID", location + "/" + d.Field.Replace('.', '/'), d.Message)));
                    if (node.Type == "agent.run")
                    {
                        _ = AgentTaskContracts.Parse(input);
                        if (capability is not null)
                            errors.AddRange(PlanningContractValidation.ValidateStepInput(input, new StepContract(capability.InputSchema, capability.OutputSchema, InputRequired: true))
                                .Select(d => new PlanningDiagnostic("AGENT_SCOPE_INVALID", location + "/" + d.Field.Replace('.', '/'), d.Message)));
                    }
                    if (node.Type == "human.input")
                    {
                        var doc = new WorkflowDocument { Skill = new() { Description = "Validate expression contract", Inputs = new(), Outputs = new() }, Workflows = new() { ["main"] = new() { Steps = [new() { Id = "question", Type = node.Type, Input = input }] } } };
                        errors.AddRange(new WorkflowValidator().Validate(doc).Select(d => new PlanningDiagnostic(d.Code, location + "/" + d.Field?.Replace('.', '/'), d.Message)));
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or WorkflowRuntimeException) { errors.Add(new("NATIVE_INPUT_INVALID", location + "/input", ex.Message)); }
            }
            for (var i = 0; i < workflow.Outputs.Count; i++) Values(workflow.Outputs[i].Value, path + "/outputs/" + i + "/value");
        }
        errors.AddRange(PlanningGraphValidation.Validate(graph, catalog));

        return errors.DistinctBy(d => (d.Code, d.Location, d.Message)).ToArray();

        void Script(string? script, string location)
        {
            if (script is null) return;
            try { new Acornima.Parser().ParseScript(script); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { errors.Add(new("FUNCTION_SYNTAX_INVALID", location, ex.Message)); }
        }
        void Values(PlanningValue value, string location, bool adaptation = false)
        {
            var malformed = value.Kind switch
            {
                "string" => value.Text is null || value.Text.Contains("${", StringComparison.Ordinal),
                "number" => value.Number is null || !double.IsFinite(value.Number.Value),
                "boolean" => value.Boolean is null,
                "object" or "projection" or "dynamic_mapping" => value.Members.Select(m => m.Name).Distinct(StringComparer.Ordinal).Count() != value.Members.Count,
                "null" or "array" or "input" or "output" or "workflow" or "present" or "expression" or "template" or
                    "predicate" or "arithmetic" or "string_operation" or "json" or "array_length" or "flatten" or "lookup" or "at_index" or "object_view" or "loop_item" or "loop_index" or "loop_previous" or "artifact_collection" or PlanningValues.Omitted => false,
                _ => true
            };
            if (value.Kind is "projection" or "dynamic_mapping" && !adaptation) malformed = true;
            if (malformed) errors.Add(new("VALUE_LOWERING_INVALID", location, "The value has an invalid kind, literal, numeric range or duplicate member.", ValidationStage: "conversion"));
            if (value.Kind == "expression")
            {
                try
                {
                    var expr = value.Text ?? throw new InvalidOperationException("An expression needs text.");
                    if (expr.StartsWith("${", StringComparison.Ordinal))
                    {
                        var parts = ExpressionSegments.Read(expr);
                        if (parts.Count != 1 || parts[0].Length != expr.Length) throw new InvalidOperationException("Use one expression value or a bound template.");
                        expr = parts[0].Expression;
                    }
                    ExpressionEvaluator.Validate(expr);
                    CheckAliases(new Acornima.Parser().ParseExpression(expr), new HashSet<string>(StringComparer.Ordinal));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { errors.Add(new("EXPR_PARSE", location + "/text", ex.Message)); }
            }
            if (value.Kind == "template")
            {
                var text = value.Text ?? "";
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var member in value.Members)
                {
                    var placeholder = "{{" + member.Name + "}}";
                    if (!names.Add(member.Name) || !text.Contains(placeholder, StringComparison.Ordinal)) errors.Add(new("TEMPLATE_BINDING_INVALID", location, "Each template member needs one unique name and a {{name}} placeholder in this template text. Missing or duplicated: " + placeholder));
                    text = text.Replace(placeholder, "", StringComparison.Ordinal);
                }
                if (text.Contains("{{", StringComparison.Ordinal)) errors.Add(new("TEMPLATE_BINDING_INVALID", location, "The template contains an undeclared placeholder."));
            }
            for (var i = 0; i < value.Members.Count; i++) Values(value.Members[i].Value, location + "/members/" + i + "/value");
            for (var i = 0; i < value.Items.Count; i++) Values(value.Items[i], location + "/items/" + i);
        }

        void Condition(PlanningValue value, string location)
        {
            Values(value, location);
            if (value.Kind is "string" or "number" or "null" or "object" or "array" or "template")
                errors.Add(new("BOOLEAN_CONDITION_INVALID", location,
                    "A condition must return a boolean. Outcome labels and catch-all labels are not conditions. Omit an error-handler condition for an unconditional handler; preserve its error action and fallback."));
        }

        static void CheckAliases(Acornima.Ast.Node node, HashSet<string> bound)
        {
            var parameters = node switch
            {
                Acornima.Ast.ArrowFunctionExpression arrow => arrow.Params.OfType<Acornima.Ast.Identifier>().Select(p => p.Name),
                Acornima.Ast.FunctionExpression function => function.Params.OfType<Acornima.Ast.Identifier>().Select(p => p.Name),
                _ => Enumerable.Empty<string>()
            };
            var scope = new HashSet<string>(bound, StringComparer.Ordinal); scope.UnionWith(parameters);
            if (node is Acornima.Ast.MemberExpression { Object: Acornima.Ast.Identifier identifier } && identifier.Name is "outputs" or "structured" or "input" or "runtime" && !scope.Contains(identifier.Name))
                throw new InvalidOperationException("Unsupported context alias '" + identifier.Name + "'. Use typed references or the declared data context.");
            foreach (var child in node.ChildNodes) CheckAliases(child, scope);
        }
    }

    public static IReadOnlyList<PlanningDiagnostic> CompilerErrors(WorkflowCompilationException exception, PlanningGraph graph)
    {
        var locations = graph.Workflows.SelectMany((w, wi) => PlanningGraphValidation.Located(w.Steps, "/workflows/" + wi + "/steps").Concat(PlanningGraphValidation.Located(w.Finally, "/workflows/" + wi + "/finally"))
            .Select(n => (Workflow: w.Key == graph.Entrypoint ? "main" : "w_" + PlanningGraphCompiler.Fingerprint(w.Key)[..16], Id: "n_" + PlanningGraphCompiler.Fingerprint(n.Node.Key)[..16], n.Path))).ToArray();
        return exception.Errors.Select(e =>
        {
            var matches = locations.Where(n => n.Id == e.StepId && (e.WorkflowName is null || n.Workflow == e.WorkflowName)).ToArray();
            return new PlanningDiagnostic(e.Code, matches.Length == 1 ? matches[0].Path + "/" + (e.Field ?? "").Replace('.', '/') : "/workflows", e.Message);
        }).ToArray();
    }

    public static PlanningDiagnostic MapRuntimeDiagnostic(PlanningDiagnostic diagnostic, PlanningGraph graph)
        => PlanningDiagnosticLocations.TypedInput(MapRuntimeAddress(diagnostic, graph), graph);

    private static PlanningDiagnostic MapRuntimeAddress(PlanningDiagnostic diagnostic, PlanningGraph graph)
    {
        if (diagnostic.Location.StartsWith("field:functions", StringComparison.Ordinal))
            return diagnostic with { Location = "/" + diagnostic.Location["field:".Length..].Replace('.', '/') };
        if (!diagnostic.Location.StartsWith("workflow:", StringComparison.Ordinal)) return diagnostic;
        var parts = diagnostic.Location.Split('/');
        var workflowName = parts[0]["workflow:".Length..];
        var wi = graph.Workflows.FindIndex(w => (w.Key == graph.Entrypoint ? "main" : "w_" + PlanningGraphCompiler.Fingerprint(w.Key)[..16]) == workflowName);
        if (wi < 0) return diagnostic;
        var workflow = graph.Workflows[wi]; var path = "/workflows/" + wi;
        var field = parts.FirstOrDefault(p => p.StartsWith("field:", StringComparison.Ordinal))?["field:".Length..];
        var step = parts.FirstOrDefault(p => p.StartsWith("step:", StringComparison.Ordinal))?["step:".Length..];
        if (!string.IsNullOrEmpty(step))
        {
            var locations = PlanningGraphValidation.Located(workflow.Steps, path + "/steps").Concat(PlanningGraphValidation.Located(workflow.Finally, path + "/finally"))
                .Where(n => "n_" + PlanningGraphCompiler.Fingerprint(n.Node.Key)[..16] == step).ToArray();
            if (locations.Length != 1) return diagnostic;
            path = locations[0].Path;
            var request = diagnostic.Location.IndexOf("/input/request", StringComparison.Ordinal);
            if (request >= 0) return diagnostic with { Location = path + diagnostic.Location[request..] };
        }
        else if (field is not null)
        {
            foreach (var boundary in new[] { "inputs", "outputs" })
            {
                if (!field.StartsWith(boundary + ".", StringComparison.Ordinal)) continue;
                var names = boundary == "inputs" ? workflow.Inputs.Select(p => p.Name) : workflow.Outputs.Select(p => p.Name);
                var index = names.ToList().FindIndex(n => field == boundary + "." + n);
                if (index >= 0) return diagnostic with { Location = path + "/" + boundary + "/" + index };
            }
        }
        return diagnostic with { Location = path + (field is null ? "" : "/" + field.Replace('.', '/')) };
    }

    private static JsonNode? Preview(PlanningValue value) => value.Kind switch
    {
        "object" => new JsonObject(value.Members.Where(m => m.Value.Kind != PlanningValues.Omitted).Select(m => new KeyValuePair<string, JsonNode?>(m.Name, Preview(m.Value)))),
        "array" => new JsonArray(value.Items.Select(Preview).ToArray()),
        "workflow" => new JsonObject { ["kind"] = "local", ["name"] = value.Source },
        "input" or "output" or "loop_item" or "loop_index" or "loop_previous" or "artifact_collection" or "present" or "expression" or "template" or "predicate" or "arithmetic" or "string_operation" or "json" or "array_length" or "flatten" or "lookup" or "at_index" or "object_view" => JsonValue.Create("${data.value}"),
        _ => PlanningGraphValidation.Literal(value)
    };
}
