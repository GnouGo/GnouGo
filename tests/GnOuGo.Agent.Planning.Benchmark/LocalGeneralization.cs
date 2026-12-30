using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;

// Frozen, metadata-only fixtures. This class has no approval or execution path.
internal static class LocalGeneralization
{
    internal static JsonObject? Select(string root, string scenario, string prompt)
    {
        var composition = scenario.StartsWith("relay-", StringComparison.Ordinal);
        if (!composition && !scenario.StartsWith("source-", StringComparison.Ordinal) && !scenario.StartsWith("text-", StringComparison.Ordinal))
            return null;
        var bytes = File.ReadAllBytes(Path.Combine(root, "tests", "GnOuGo.Agent.Planning.Benchmark",
            composition ? "LocalComposition.json" : "LocalGeneralization.json"));
        var digest = composition ? "d720102b52beac195f5ca273ebd6aa60ca1a2dbf1d4bc4e7c76ccff792ea0259" :
            "334878bc61d94e6fc3a98df9a791cfbcd7346899c59d2cd86ad3dc698ef69df2";
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != digest)
            throw new InvalidOperationException("The frozen holdouts changed.");
        return JsonNode.Parse(bytes)!.AsArray().OfType<JsonObject>().Single(c =>
            c["case"]!.ToString() == scenario && c["prompt"]!.ToString() == prompt);
    }

    // The local host checks name availability before creating a session.
    // Keep that existing read-only lookup outside the model's catalog.
    private sealed class MetadataOnly(InMemoryMcpClientFactory catalog, ServerLiveDiagnostics.DelegatedPlanningDiscovery host,
        string fingerprint) : IMcpClientFactory, IMcpSourceConfigurationFingerprint, IAsyncDisposable
    {
        public IReadOnlyList<McpServerMetadata> ServerMetadata => catalog.ServerMetadata;
        public string SourceConfigurationFingerprint(string serverName) => serverName == "isolated"
            ? fingerprint : host.SourceConfigurationFingerprint(serverName);
        public Task<IMcpSession> GetClientAsync(string serverName, CancellationToken ct) => serverName == "GnOuGo.Agent.Mcp"
            ? host.GetClientAsync(serverName, ct) : catalog.GetClientAsync(serverName, ct);
        public ValueTask DisposeAsync() => host.DisposeAsync();
    }

    internal static IMcpClientFactory Catalog(JsonObject fixture, ServerLiveDiagnostics.DelegatedPlanningDiscovery host)
    {
        var factory = new InMemoryMcpClientFactory();
        var discovery = new MetadataOnly(factory, host, PlanningGraphCompiler.Fingerprint(fixture.ToJsonString()));
        if (fixture["order"] is JsonArray order)
        {
            var service = new MockMcpServerConfig { Description = fixture["source"]!.ToString() };
            foreach (var role in order)
            {
                var fields = fixture[role!.ToString()]!.AsArray();
                var method = fields[0]!.ToString();
                service.Tools.Add(new()
                {
                    Name = method, Description = fields[1]!.ToString(), EffectKind = "read",
                    InputSchema = Field(fields[2]!.ToString(), role.ToString() != "second" &&
                        fixture["argument"]!.GetValueKind() == JsonValueKind.Number ? "integer" : "string"),
                    OutputSchema = Field(fields[3]!.ToString(), "string")
                });
                service.ToolHandlers.Add(method, _ => throw new InvalidOperationException("Metadata inspection only."));
            }
            factory.RegisterServer("isolated", service);
            return discovery;
        }
        if (fixture["method"] is null) return discovery;
        var name = fixture["method"]!.ToString();
        var key = fixture["key"]!.ToString();
        var port = fixture["port"]!.ToString();
        var description = fixture["description"]!.ToString();
        var random = new Random(fixture["seed"]!.GetValue<int>());
        var decoy = $"read_{random.Next():x8}";
        static JsonObject Field(string key, string type) => new()
        {
            ["type"] = "object", ["properties"] = new JsonObject { [key] = new JsonObject { ["type"] = type } },
            ["required"] = new JsonArray(key), ["additionalProperties"] = false
        };
        var config = new MockMcpServerConfig { Description = description };
        var names = new[] { name, decoy };
        random.Shuffle(names);
        foreach (var method in names)
        {
            config.Tools.Add(new()
            {
                Name = method, Description = method == name ? description : "Historical archive only. Returns the previous value.",
                EffectKind = "read",
                InputSchema = Field(key, fixture["argument"]!.GetValueKind() == JsonValueKind.Number ? "integer" : "string"),
                OutputSchema = Field(port, "string")
            });
            config.ToolHandlers.Add(method, _ => throw new InvalidOperationException("Metadata inspection only."));
        }
        factory.RegisterServer("isolated", config);
        return discovery;
    }

    internal static bool Matches(PlanningSession state, JsonObject fixture)
    {
        var plan = state.Plan;
        if (plan is null || state.Yaml is null || state.ComputeArtifactHash() is null || state.Diagnostics.Count != 0 ||
            state.Request.Prompt != fixture["prompt"]!.ToString() || state.AnswerHistory?.Count > 0 ||
            plan.Inputs.Count + plan.Groups.Count + plan.Choices.Count + plan.Root.Always.Count != 0 ||
            plan.Root.Outputs is not [var output] || output.Name != fixture["public"]!.ToString() ||
            state.Requirements is not { Inputs.Count: 0, Outputs: [{ Required: true, Type: { Kind: "string", Nullable: false } }] } ||
            state.Requirements.Outputs[0].Name != output.Name)
            return false;
        PlanningArtifactApproval.Verify(state);
        var tasks = plan.Root.Tasks;
        var suffixes = fixture["suffixes"] as JsonArray;
        var composition = fixture["order"] is not null;
        if (composition ? tasks.Count is not (2 or 3) : tasks.Count != (suffixes?.Count ?? 1)) return false;
        var expected = new TaskPlan();
        TaskValue? previous = null;
        if (composition)
        {
            var argument = fixture["argument"]!;
            previous = argument.GetValueKind() == JsonValueKind.Number
                ? new() { Kind = "number", NumberToken = argument.DeepClone() }
                : new() { Kind = "string", Text = argument.ToString() };
            foreach (var role in new[] { "first", "second" })
            {
                var fields = fixture[role]!.AsArray();
                var tool = (state.Catalog?.Capabilities ?? []).Concat(state.Discovery.Resolved).FirstOrDefault(c =>
                    c.Server == "isolated" && c.Method == fields[0]!.ToString() && c.EffectKind == "read");
                if (tool is null) return false;
                var task = tasks[expected.Root.Tasks.Count];
                expected.Root.Tasks.Add(new()
                {
                    Id = task.Id, Kind = "operation", Operation = TaskOperations.Id(tool), Objective = task.Objective,
                    Inputs = [new(fields[2]!.ToString(), previous)],
                    DependsOn = task.DependsOn.Count == 0 || role == "first" ? [] : [tasks[^2].Id]
                });
                previous = new() { Kind = "output", Source = task.Id, Port = fields[3]!.ToString() };
                if (role != "first") continue;
                if ((fixture["prefix"] ?? fixture["suffix"]) is not { } affix)
                {
                    if (tasks.Count != 2) return false;
                    continue;
                }
                var literal = new TaskValue { Kind = "string", Text = affix.ToString() };
                previous = new() { Kind = "string_operation", Text = "concat",
                    Items = fixture["prefix"] is null ? [previous, literal] : [literal, previous] };
                if (tasks.Count == 3)
                {
                    var middle = tasks[1];
                    if (middle.Outputs is not [var result]) return false;
                    expected.Root.Tasks.Add(new()
                    {
                        Id = middle.Id, Kind = "value", Objective = middle.Objective, PreserveStep = middle.PreserveStep,
                        Outputs = [new(result.Name, previous)], DependsOn = middle.DependsOn.Count == 0 ? [] : [task.Id]
                    });
                    previous = new() { Kind = "output", Source = middle.Id, Port = result.Name };
                }
            }
        }
        else if (suffixes is null)
        {
            var capability = (state.Catalog?.Capabilities ?? []).Concat(state.Discovery.Resolved)
                .FirstOrDefault(c => c.Server == "isolated" && c.Method == fixture["method"]!.ToString() && c.EffectKind == "read");
            if (capability is null) return false;
            var argument = fixture["argument"]!;
            expected.Root.Tasks.Add(new()
            {
                Id = tasks[0].Id, Kind = "operation", Operation = TaskOperations.Id(capability), Objective = tasks[0].Objective,
                Inputs = [new(fixture["key"]!.ToString(), argument.GetValueKind() == JsonValueKind.Number
                    ? new() { Kind = "number", NumberToken = argument.DeepClone() } : new() { Kind = "string", Text = argument.ToString() })]
            });
            previous = new() { Kind = "output", Source = tasks[0].Id, Port = fixture["port"]!.ToString() };
        }
        else
        {
            var value = fixture["initial"]!.ToString();
            previous = new() { Kind = "string", Text = value };
            for (var i = 0; i < tasks.Count; i++)
            {
                var suffix = suffixes[i]!.ToString();
                expected.Root.Tasks.Add(new()
                {
                    Id = tasks[i].Id, Kind = "value", Objective = tasks[i].Objective, PreserveStep = true,
                    Outputs = [new("result", new() { Kind = "string_operation", Text = "concat",
                        Items = [previous, new() { Kind = "string", Text = suffix }] })]
                });
                value += suffix;
                previous = new() { Kind = "output", Source = tasks[i].Id, Port = "result" };
            }
            if (value != fixture["expected"]!.ToString()) return false;
        }
        expected.Root.Outputs.Add(new(output.Name, previous));
        if (!JsonNode.DeepEquals(JsonSerializer.SerializeToNode(expected.Root, PlanningJsonContext.Default.TaskScope),
                JsonSerializer.SerializeToNode(plan.Root, PlanningJsonContext.Default.TaskScope))) return false;
        var document = new WorkflowCompiler().Compile(WorkflowParser.Parse(state.Yaml));
        var workflow = document.Workflows[document.Entrypoint!];
        if (composition)
            return document.Workflows.Count == 1 && workflow.Finally.Count == 0 &&
                workflow.Steps.Count(s => s.Type == "mcp.call") == 2 &&
                workflow.Steps.All(s => s.Type is "mcp.call" or "set") && workflow.Steps.Count <= tasks.Count;
        return document.Workflows.Count == 1 && workflow.Finally.Count == 0 && workflow.Steps.Count == tasks.Count &&
            workflow.Steps.All(s => s.Type == (suffixes is null ? "mcp.call" : "set"));
    }
}
