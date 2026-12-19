using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Planning.Examples;
using static GnOuGo.Planning.Examples.PlanningCorpus;

namespace GnOuGo.Flow.Planning.Tests;

// Frozen semantic choices run through discovery, TaskPlan validation, lowering
// and real workflow execution. No inference provider is installed.
public sealed class ObservableWorkflowTests
{
    private const string Empty = """{"type":"object","properties":{},"additionalProperties":false}""";
    private const string Numeric = """{"type":"object","properties":{"value":{"type":"number"}},"required":["value"],"additionalProperties":false}""";
    private const string Textual = """{"type":"object","properties":{"text":{"type":"string"}},"required":["text"],"additionalProperties":false}""";
    private readonly Dictionary<string, MockMcpServerConfig> _servers = [];
    private readonly InMemoryMcpClientFactory _factory = new();
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private void Tool(string server, string method, string input, string output, Func<JsonNode?, JsonObject> invoke, string effect = "read")
    {
        if (!_servers.TryGetValue(server, out var config))
        {
            _servers.Add(server, config = new());
            _factory.RegisterServer(server, config);
        }
        config.Tools.Add(new() { Name = method, Description = "Perform " + method, EffectKind = effect,
            InputSchema = JsonNode.Parse(input), OutputSchema = JsonNode.Parse(output) });
        config.ToolHandlers[method] = arguments => new() { Content = invoke(arguments) };
    }

    private async Task<PlanningCatalog> Discover() => await DiscoverCatalogAsync(
        new WorkflowPlanningRuntime(new() { McpClientFactory = _factory }, (_, _) => Task.CompletedTask), _ct);

    private static PlanTask Invoke(PlanningCatalog catalog, string id, string method, params TaskOutput[] inputs) => new()
    {
        Id = id, Objective = "Perform " + method, Inputs = [.. inputs],
        Operation = TaskOperations.Describe(catalog.Capabilities.Single(c => c.Method == method)).Id
    };

    private static TaskValue From(string id, string port = "value") => Business("output", id, port);

    private async Task<RunResult> Run(PlanningCatalog catalog, TaskPlan plan)
    {
        var retained = JsonSerializer.Serialize(plan, PlanningJsonContext.Default.TaskPlan);
        var compiled = new TaskPlanCompiler().Compile(JsonSerializer.Deserialize(retained, PlanningJsonContext.Default.TaskPlan)!, catalog);
        Assert.Empty(compiled.Diagnostics);
        var graph = compiled.Graph!;
        PlanningConfirmationGuards.Apply(graph, catalog);
        Assert.DoesNotContain(PlanningExecutableValidation.Validate(graph, catalog), d => d.Required);
        var document = new WorkflowCompiler().Compile(WorkflowParser.Parse(new PlanningGraphCompiler().Compile(graph, catalog)));
        return await new WorkflowEngine { McpClientFactory = _factory, HumanInputProvider = new Human() }
            .ExecuteAsync(document.Workflows[document.Entrypoint!], new JsonObject(), _ct);
    }

    [Theory]
    [InlineData(false, false, 12)]
    [InlineData(false, true, 7)]
    [InlineData(true, false, 3)]
    public async Task ValidatedMeasurementSurvivesCatalogueChanges(bool combined, bool split, int reading)
    {
        var source = split ? "sensor" : "capture";
        var check = split ? "check" : "validate";
        var schema = split ? Numeric.Replace("\"type\":\"number\"", "\"type\":\"number\",\"description\":\"" + new string('x', 2048) + "\"") : Numeric;
        if (split) AddCheck();
        Tool("observations", source, Empty, schema, _ => new() { ["value"] = combined ? reading * 2 : reading });
        if (!combined && !split) AddCheck();
        var catalog = await Discover();
        var plan = new TaskPlan();
        plan.Root.Tasks.Add(Invoke(catalog, "sample", source));
        if (!combined)
        {
            plan.Root.Tasks.Add(Invoke(catalog, "verified", check, new TaskOutput("value", new()
                { Kind = "arithmetic", Text = "multiply", Items = [From("sample"), Number(2)] })));
        }
        plan.Root.Outputs.Add(new("result", From(combined ? "sample" : "verified")));
        var result = await Run(catalog, plan);
        Assert.True(result.Success, result.Error?.Code);
        Assert.Equal(reading * 2, NumericValue(result.Outputs!["result"]!));
        if (combined) return;

        // A retained TaskPlan cannot be used with an incompatible replacement,
        // even at the same endpoint. Re-discover the live test catalog.
        var endpoint = split ? "controls" : "observations";
        _servers[endpoint].Tools.RemoveAll(tool => tool.Name == check);
        Tool(endpoint, check, Textual, Numeric, _ => throw new InvalidOperationException("Stale binding executed"));
        var changed = await Discover();
        Assert.NotEmpty(new TaskPlanCompiler().Compile(plan, changed).Diagnostics);
        catalog.Capabilities.RemoveAll(c => c.Method == check);
        Assert.NotEmpty(new TaskPlanCompiler().Compile(plan, catalog).Diagnostics);

        void AddCheck() => Tool(split ? "controls" : "observations", check, Numeric, Numeric, input =>
        {
            var value = NumericValue(input!["value"]!);
            return value > 0 ? new() { ["value"] = value } : throw new InvalidOperationException("Invalid reading");
        });
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task PagedInspectionUsesTheObservedCursorAndReleasesResources(bool more, bool fail)
    {
        const string page = """{"type":"object","properties":{"next":{"type":"string"},"more":{"type":"boolean"}},"required":["next","more"],"additionalProperties":false}""";
        var cursor = Guid.NewGuid().ToString("N");
        var released = 0;
        var reads = 0;
        Tool("archive", "first", Empty, page, _ => new() { ["next"] = cursor, ["more"] = more });
        Tool("archive", "continue_reading", Textual, Numeric, args =>
        {
            reads++;
            if (args?["text"]?.ToString() != cursor || fail) throw new InvalidOperationException("Page unavailable");
            return new() { ["value"] = 17 };
        });
        Tool("archive", "release", Empty, Empty, _ => { released++; return new(); }, "lifecycle");
        var catalog = await Discover();
        var plan = new TaskPlan();
        plan.Root.Tasks.Add(Invoke(catalog, "first", "first"));
        plan.Root.Tasks.Add(new()
        {
            Id = "tail", Kind = "conditional", Objective = "Read the outstanding balance only when another page exists.",
            Condition = From("first", "more"),
            Body = new() { Tasks = [Invoke(catalog, "last", "continue_reading", new TaskOutput("text", From("first", "next")))],
                Outputs = [new("value", From("last"))] },
            Otherwise = new() { Outputs = [new("value", Number(0))] }
        });
        plan.Root.Always.Add(Invoke(catalog, "cleanup", "release"));
        plan.Root.Outputs.Add(new("balance", From("tail")));
        var result = await Run(catalog, plan);
        Assert.Equal(!fail, result.Success);
        Assert.Equal(more ? 1 : 0, reads);
        Assert.Equal(1, released);
        if (!fail) Assert.Equal(more ? 17 : 0, NumericValue(result.Outputs!["balance"]!));
    }

    private static double NumericValue(JsonNode value) => double.Parse(value.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReceiptAloneCannotVerifyTheDocument(bool damaged)
    {
        const string title = "Résumé — 番号 42";
        string? stored = null;
        Tool("writer", "save", Textual, Textual, args =>
        {
            stored = damaged ? "truncated" : args!["text"]!.ToString();
            return new() { ["text"] = "run/report.txt" };
        }, "write");
        Tool("reader", "open", Textual, Textual, args => new()
        {
            ["text"] = args!["text"]!.ToString() == "run/report.txt" ? stored : ""
        });
        var catalog = await Discover();
        var plan = new TaskPlan();
        plan.Root.Tasks.Add(Invoke(catalog, "save", "save", new TaskOutput("text", String(title))));
        plan.Root.Tasks.Add(Invoke(catalog, "readback", "open", new TaskOutput("text", From("save", "text"))));
        plan.Root.Outputs.Add(new("verified", new() { Kind = "predicate", Predicate = "equal",
            Items = [From("readback", "text"), String(title)] }));
        var result = await Run(catalog, plan);
        Assert.True(result.Success, result.Error?.Code);
        Assert.Equal(!damaged, result.Outputs!["verified"]!.GetValue<bool>());
        Assert.Equal(!damaged, stored == title);
    }
}
