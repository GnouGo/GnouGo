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
        var (name, digest) = scenario.Split('-', 2)[0] switch
        {
            "dev" or "blind" => ("LocalTransfer.json", "b43f822743fc43433c750040e34d638d17dcd7f412f0d34eeba5981f9a77f28f"),
            "seal" => ("LocalSealedWorkflows.json", "1eb7f6ac9bf664fd4d78837f13aa7b967f94899b874148a607e887e65e4fef9c"),
            "vault" => ("LocalReservedWorkflows.json", "ffac73fd74d037a6a86ce4453fbbb38a0a2d103acb40d3c0ad9f1eb8dc447228"),
            "field" => ("LocalWorkflowTrials.json", "fe119f66dc06983b4e16d1cd3e7f274aa21e30d586ae8a889658afda5477c5e1"),
            "pick" => ("LocalReadAlternatives.json", "c46c365f8ac10e292fe1686d31a72feb42dfe37fef402259dc1b02ca14e4f9c6"),
            "key" => ("LocalReadKeys.json", "3366167b2f5019e62c82809b3d5d026955d3d3de54ffb3ea90ef2ea5cf371806"),
            "chain" => ("LocalReadChains.json", "3eac0faf4de351daa1e19da2b82155541e301e8ccd36964114bc1eaa7f755bf1"),
            "relay" => ("LocalComposition.json", "d720102b52beac195f5ca273ebd6aa60ca1a2dbf1d4bc4e7c76ccff792ea0259"),
            "source" or "text" => ("LocalGeneralization.json", "334878bc61d94e6fc3a98df9a791cfbcd7346899c59d2cd86ad3dc698ef69df2"),
            "audit" => ("LocalReadReview.json", "a76c93a28d91dcfefa0b1b282842fd36531e292cfc0fd59ca0dbd3e3b754d2d4"),
            "validation" => ("LocalReadValidation.json", "00a841d43f951ac304d5e57082c1be55dfd8ea99fa3a38612dea8414c7026fa2"),
            _ => (null, null)
        };
        if (name is null || !scenario.Contains('-')) return null;
        var bytes = File.ReadAllBytes(Path.Combine(root, "tests", "GnOuGo.Agent.Planning.Benchmark", name));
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
        if (fixture["tools"] is JsonArray)
        {
            LocalWorkflowChecks.Register(factory, fixture);
            return discovery;
        }
        if (fixture["order"] is JsonArray order)
        {
            var service = new MockMcpServerConfig { Description = fixture["source"]!.ToString() };
            foreach (var role in order)
            {
                var fields = fixture[role!.ToString()]!.AsArray();
                var method = fields[0]!.ToString();
                var arguments = Field(fields[2]!.ToString(), role.ToString() is "first" or "decoy" &&
                    fixture["argument"]!.GetValueKind() == JsonValueKind.Number ? "integer" : "string");
                if (fields.Count == 5)
                {
                    var extra = fields[4]!.ToString();
                    arguments["properties"]![extra] = new JsonObject { ["type"] = "string" };
                    arguments["required"]!.AsArray().Add(extra);
                }
                service.Tools.Add(new()
                {
                    Name = method, Description = fields[1]!.ToString(), EffectKind = "read",
                    InputSchema = arguments,
                    OutputSchema = Field(fields[3]!.ToString(), "string")
                });
                service.ToolHandlers.Add(method, _ => throw new InvalidOperationException("Metadata inspection only."));
            }
            if (fixture["catalogSize"] is { } size)
            {
                var shuffle = new Random(fixture["seed"]!.GetValue<int>());
                while (service.Tools.Count < size.GetValue<int>())
                {
                    var write = service.Tools.Count % 4 == 0;
                    var method = $"lookup_{shuffle.Next():x8}";
                    service.Tools.Add(new()
                    {
                        Name = method, EffectKind = write ? "write" : "read",
                        Description = write ? "Replace an archive label." : "Read a retired archive label.",
                        InputSchema = Field("label", "string"), OutputSchema = Field("name", "string")
                    });
                    service.ToolHandlers.Add(method, _ => throw new InvalidOperationException("Metadata inspection only."));
                }
                var tools = service.Tools.ToArray();
                shuffle.Shuffle(tools);
                service.Tools.Clear();
                service.Tools.AddRange(tools);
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
        if (state.Plan is not { } plan || state.Yaml is null || state.ComputeArtifactHash() is null ||
            state.Diagnostics.Count != 0 || !MatchesStructure(state, fixture, plan)) return false;
        PlanningArtifactApproval.Verify(state);
        if (fixture["expected"] is JsonObject) return true;
        var document = new WorkflowCompiler().Compile(WorkflowParser.Parse(state.Yaml));
        var workflow = document.Workflows[document.Entrypoint!];
        if (fixture["order"] is not null)
            return document.Workflows.Count == 1 && workflow.Finally.Count == 0 &&
                workflow.Steps.Count(s => s.Type == "mcp.call") == new[] { "first", "second", "third", "fourth", "fifth" }.Count(fixture.ContainsKey) &&
                workflow.Steps.All(s => s.Type is "mcp.call" or "set") && workflow.Steps.Count <= plan.Root.Tasks.Count;
        return document.Workflows.Count == 1 && workflow.Finally.Count == 0 && workflow.Steps.Count == plan.Root.Tasks.Count &&
            workflow.Steps.All(s => s.Type == (fixture["suffixes"] is null ? "mcp.call" : "set"));
    }

    // Diagnostic only. A matching retained draft earns no approval or pass.
    internal static bool MatchesStructure(PlanningSession state, JsonObject fixture, TaskPlan plan)
    {
        if (fixture["question"] is not null) return false;
        if (fixture["expected"] is JsonObject) return LocalWorkflowChecks.MatchesStructure(state, fixture, plan);
        if (state.Request.Prompt != fixture["prompt"]!.ToString() || state.AnswerHistory?.Count > 0 ||
            plan.Inputs.Count + plan.Groups.Count + plan.Choices.Count + plan.Root.Always.Count != 0 ||
            plan.Root.Outputs is not [var output] || output.Name != fixture["public"]!.ToString() ||
            state.Requirements is not { Inputs.Count: 0, Outputs: [{ Required: true, Type: { Kind: "string", Nullable: false } }] } ||
            state.Requirements.Outputs[0].Name != output.Name)
            return false;
        var tasks = plan.Root.Tasks;
        var suffixes = fixture["suffixes"] as JsonArray;
        var composition = fixture["order"] is not null;
        var chain = new[] { "first", "second", "third", "fourth", "fifth" }.Where(fixture.ContainsKey).ToArray();
        if (composition ? tasks.Count != chain.Length && !(chain.Length == 2 && tasks.Count == 3) : tasks.Count != (suffixes?.Count ?? 1)) return false;
        var expected = new TaskPlan();
        TaskValue? previous = null;
        if (composition)
        {
            var argument = fixture["argument"]!;
            previous = argument.GetValueKind() == JsonValueKind.Number
                ? new() { Kind = "number", NumberToken = argument.DeepClone() }
                : new() { Kind = "string", Text = argument.ToString() };
            foreach (var role in chain)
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
                    DependsOn = task.DependsOn.Count == 0 || role == "first" ? [] : [expected.Root.Tasks[^1].Id]
                });
                previous = new() { Kind = "output", Source = task.Id, Port = fields[3]!.ToString() };
                if (role != "first") continue;
                if (fixture["prefix"] is null && fixture["suffix"] is null)
                {
                    if (tasks.Count != chain.Length) return false;
                    continue;
                }
                var pieces = new List<TaskValue>();
                if (fixture["prefix"] is { } prefix) pieces.Add(new() { Kind = "string", Text = prefix.ToString() });
                pieces.Add(previous);
                if (fixture["suffix"] is { } suffix) pieces.Add(new() { Kind = "string", Text = suffix.ToString() });
                previous = new() { Kind = "string_operation", Text = "concat", Items = pieces };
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
        return JsonNode.DeepEquals(JsonSerializer.SerializeToNode(expected.Root, PlanningJsonContext.Default.TaskScope),
            JsonSerializer.SerializeToNode(plan.Root, PlanningJsonContext.Default.TaskScope));
    }
}
