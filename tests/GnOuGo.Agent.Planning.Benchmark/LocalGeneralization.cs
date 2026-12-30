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
        if (!scenario.StartsWith("source-", StringComparison.Ordinal) && !scenario.StartsWith("text-", StringComparison.Ordinal))
            return null;
        var bytes = File.ReadAllBytes(Path.Combine(root, "tests", "GnOuGo.Agent.Planning.Benchmark", "LocalGeneralization.json"));
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != "334878bc61d94e6fc3a98df9a791cfbcd7346899c59d2cd86ad3dc698ef69df2")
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
        if (tasks.Count != (suffixes?.Count ?? 1)) return false;
        var expected = new TaskPlan();
        TaskValue? previous = null;
        if (suffixes is null)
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
        return document.Workflows.Count == 1 && workflow.Finally.Count == 0 && workflow.Steps.Count == tasks.Count &&
            workflow.Steps.All(s => s.Type == (suffixes is null ? "mcp.call" : "set"));
    }
}
