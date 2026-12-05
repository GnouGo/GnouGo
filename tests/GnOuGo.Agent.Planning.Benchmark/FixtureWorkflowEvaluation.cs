using System.Diagnostics;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;
using GnOuGo.Planning.Examples;

internal static class FixtureWorkflowEvaluation
{
    internal static async Task<JsonObject> RunAsync(string name, int repetition, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var variants = new JsonArray();
        var row = new JsonObject { ["case"] = name, ["mode"] = "fixture", ["repetition"] = repetition,
            ["calls"] = 0, ["planning_status"] = "compilation_failed", ["execution_variants"] = variants };
        try
        {
            var discovery = new PlanningBenchmarkCases.Environment(name);
            var runtime = new WorkflowPlanningRuntime(new() { McpClientFactory = discovery.Factory() }, (_, _) => Task.CompletedTask);
            var catalog = await runtime.DiscoverAsync(new(), ct);
            foreach (var source in await runtime.Capabilities.ListSourcesAsync(ct))
            {
                string? cursor = null;
                do
                {
                    var page = await runtime.Capabilities.ListAsync(source.Id, cursor, ct);
                    foreach (var capability in page.Capabilities) catalog.Capabilities.Add(await runtime.Capabilities.ResolveAsync(capability, ct));
                    cursor = page.NextCursor;
                } while (cursor is not null);
            }

            var graph = PlanningCorpus.Graph(name, catalog);
            var findings = PlanningGeneratedGraph.Validate(graph, catalog, compilerOwnedRoles: true).ToList();
            PlanningConfirmationGuards.Apply(graph, catalog);
            findings.AddRange(PlanningExecutableValidation.Validate(graph, catalog));
            var yaml = new PlanningGraphCompiler().Compile(graph, catalog);
            findings.AddRange(await runtime.ValidateAsync(new(yaml, new(), catalog, PlanningGraphCompiler.CapabilityBindings(graph)), ct));
            if (findings.Any(d => d.Required)) throw new InvalidOperationException(string.Join(", ", findings.Where(d => d.Required).Select(d => d.Code)));
            var document = new WorkflowCompiler().Compile(WorkflowParser.Parse(yaml));
            row["planning_status"] = "compiled_fixture";
            row["execution_status"] = "started";
            foreach (var variant in PlanningBenchmarkCases.Variants(name))
            {
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var sample = new PlanningBenchmarkCases.Environment(name, variant);
                if (variant == "cancelled") sample.CancelDuringWork(cancellation);
                var denied = variant is "workflow_denied" or "permission_unavailable";
                var runner = new WorkflowEngine { McpClientFactory = sample.Factory(),
                    HumanInputProvider = variant == "permission_unavailable" ? null : new PlanningCorpus.Human(!denied) };
                RunResult? result = null;
                try { result = await runner.ExecuteAsync(document.Workflows[document.Entrypoint!], PlanningBenchmarkCases.Inputs(name, variant), cancellation.Token); }
                catch (OperationCanceledException) when (variant == "cancelled" && !ct.IsCancellationRequested) { }
                var correct = sample.VerifyOutcome(result, denied) && sample.Violations.Count == 0;
                variants.Add(new JsonObject { ["variant"] = variant, ["verified"] = correct, ["error"] = result?.Error?.Code });
                if (!correct) row["failure"] ??= variant + ": " + (result?.Error?.Code ?? "outcome_mismatch");
            }
            row["execution_correct"] = row["failure"] is null;
            row["execution_status"] = "completed";
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            row["failure"] = ex.Message;
            if (row["execution_status"] is not null) row["execution_status"] = "failed";
        }
        row["elapsed_ms"] = clock.ElapsedMilliseconds;
        var report = PlanningBenchmarkMeasurements.ScenarioOutcome(row);
        report["variants"] = variants.DeepClone();
        return report;
    }
}
