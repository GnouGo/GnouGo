using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;
using GnOuGo.Planning.Examples;

// Only the simulated contracts leave this class for discovery. The expected
// TaskPlan and question checks run in the benchmark after the session stops.
internal static class LocalWorkflowChecks
{
    internal static void Register(InMemoryMcpClientFactory factory, JsonObject fixture)
    {
        var service = new MockMcpServerConfig { Description = fixture["source"]!.ToString() };
        foreach (var item in fixture["tools"]!.AsArray().OfType<JsonObject>())
        {
            var name = item["name"]!.ToString();
            service.Tools.Add(new()
            {
                Name = name, Description = item["description"]!.ToString(), EffectKind = item["effect"]?.ToString() ?? "read",
                InputSchema = Schema(item["inputs"]!), OutputSchema = Schema(item["outputs"]!)
            });
            service.ToolHandlers.Add(name, _ => throw new InvalidOperationException("Metadata inspection only."));
        }
        factory.RegisterServer("isolated", service);
    }

    private static JsonObject Schema(JsonNode node)
    {
        if (node is JsonArray array)
            return new() { ["type"] = "array", ["items"] = Schema(array[0]!), ["maxItems"] = array[1]!.DeepClone() };
        if (node is not JsonObject fields) return new() { ["type"] = node.ToString() };
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var (name, value) in fields)
        {
            properties[name] = Schema(value!);
            required.Add(name);
        }
        return new() { ["type"] = "object", ["properties"] = properties, ["required"] = required, ["additionalProperties"] = false };
    }

    internal static bool? Clarification(PlanningSession state, JsonObject? fixture)
    {
        if (fixture?["question"] is not JsonArray terms) return null;
        return state.Status == PlanningStatus.Clarification && state.Yaml is null && state.ApprovedHash is null &&
            state.GetQuestions().Any(q => terms.All(t => q.Question.Contains(t!.ToString(), StringComparison.OrdinalIgnoreCase) ||
                q.Alternatives.Any(a => a.Description.Contains(t.ToString(), StringComparison.OrdinalIgnoreCase))));
    }

    private static IEnumerable<PlanTask> Tasks(TaskScope scope)
    {
        foreach (var task in scope.Tasks)
        {
            yield return task;
            foreach (var child in new[] { task.Body, task.Otherwise }.OfType<TaskScope>().SelectMany(Tasks)) yield return child;
        }
    }

    private static TaskPlan Expected(JsonObject fixture, IEnumerable<PlanningCapability> catalog)
    {
        var plan = fixture["expected"].Deserialize(PlanningJsonContext.Default.TaskPlan)!;
        foreach (var task in Tasks(plan.Root))
        {
            task.Objective = task.Kind;
            if (task.Operation is null) continue;
            var definition = fixture["tools"]!.AsArray().Single(t => t!["name"]!.ToString() == task.Operation)!;
            var effect = definition["effect"]?.ToString() ?? "read";
            var contract = catalog.FirstOrDefault(c => c.Server == "isolated" && c.Method == task.Operation && c.EffectKind == effect);
            task.Operation = contract is null ? null : TaskOperations.Id(contract);
        }
        return plan;
    }

    // Ignore labels and local identifiers. Retain all references, guards,
    // declared contracts, ordering, iteration bounds and result expressions.
    internal static bool MatchesStructure(PlanningSession state, JsonObject fixture, TaskPlan actual)
    {
        if (state.Requirements?.Outputs is not { } outputs ||
            state.Request.Prompt != fixture["prompt"]!.ToString() ||
            state.AnswerHistory?.Count > 0 || outputs.Count != fixture["returns"]!.AsObject().Count ||
            outputs.Any(o => !o.Required || o.Type.Nullable || o.Type.Kind != fixture["returns"]![o.Name]?.ToString() ||
                o.Type.Kind == "array" && o.Type.Items?.Kind != "string")) return false;
        var expected = Expected(fixture, (state.Catalog?.Capabilities ?? []).Concat(state.Discovery.Resolved));
        var tasks = Tasks(actual.Root).ToArray();
        var declarations = Tasks(expected.Root).ToArray();
        if (tasks.Length != declarations.Length || tasks.Select(t => t.Id).Distinct().Count() != tasks.Length ||
            declarations.Any(t => t.Kind == "operation" && t.Operation is null)) return false;
        var ids = tasks.Select((t, i) => (t.Id, Target: declarations[i].Id)).ToDictionary(x => x.Id, x => x.Target);
        var json = JsonSerializer.SerializeToNode(actual, PlanningJsonContext.Default.TaskPlan)!;
        void Normalize(JsonNode? node)
        {
            if (node is JsonArray list) foreach (var child in list) Normalize(child);
            if (node is not JsonObject row) return;
            if (row["objective"] is not null && row["id"] is { } id && ids.TryGetValue(id.ToString(), out var canonical))
            {
                row["id"] = canonical;
                row["objective"] = row["kind"]!.DeepClone();
                var edges = row["dependsOn"]!.AsArray();
                for (var i = 0; i < edges.Count; i++) edges[i] = ids.GetValueOrDefault(edges[i]!.ToString(), "");
            }
            if (row["kind"]?.ToString() == "output" && row["source"] is { } source)
                row["source"] = ids.GetValueOrDefault(source.ToString(), "");
            foreach (var child in row) Normalize(child.Value);
        }
        Normalize(json);
        return JsonNode.DeepEquals(json, JsonSerializer.SerializeToNode(expected, PlanningJsonContext.Default.TaskPlan));
    }

    internal static async Task VerifyAsync()
    {
        foreach (var fixture in JsonNode.Parse(await File.ReadAllBytesAsync(
            "tests/GnOuGo.Agent.Planning.Benchmark/LocalIrregular.json"))!.AsArray().OfType<JsonObject>())
            _ = LocalArithmeticReview.Create(fixture["case"]!.ToString(), fixture["prompt"]!.ToString())
                ?? throw new InvalidOperationException("Unrecognized integer fixture.");
        foreach (var path in new[] { "tests/GnOuGo.Agent.Planning.Benchmark/LocalWorkflowTrials.json",
                                     "tests/GnOuGo.Agent.Planning.Benchmark/LocalReservedWorkflows.json",
                                     "tests/GnOuGo.Agent.Planning.Benchmark/LocalSealedWorkflows.json" })
        foreach (var fixture in JsonNode.Parse(await File.ReadAllBytesAsync(path))!.AsArray().OfType<JsonObject>())
        {
            var entry = LocalGeneralization.Select(".", fixture["case"]!.ToString(), fixture["prompt"]!.ToString())!;
            if (entry["expected"] is null) continue;
            var catalog = new InMemoryMcpClientFactory();
            Register(catalog, entry);
            var runtime = new WorkflowPlanningRuntime(new() { McpClientFactory = catalog }, (_, _) => Task.CompletedTask);
            var contracts = await PlanningCorpus.DiscoverCatalogAsync(runtime, CancellationToken.None);
            var plan = Expected(entry, contracts.Capabilities);
            var result = new TaskPlanCompiler().Compile(plan, contracts);
            if (result.Diagnostics.Count != 0) throw new InvalidOperationException(entry["case"] + " " + string.Join(", ", result.Diagnostics));
            Console.WriteLine(entry["case"]);
        }
    }
}
