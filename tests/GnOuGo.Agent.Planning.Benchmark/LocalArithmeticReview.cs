using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Agent.Server.Planning;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Core.Runtime.Executors;
using GnOuGo.Flow.Planning;

// Lives for one isolated benchmark process. No production registration, saved
// workflow, external tools or execution model. Inspect before issuing a receipt.
internal sealed class LocalArithmeticReview : IPlanningApprovalReviewProvider
{
    private readonly string original;
    private readonly int[] changes;
    private int Count => changes.Length;
    private PlanningApprovalReview? receipt;

    private LocalArithmeticReview(string prompt, int[] changes)
    {
        original = prompt;
        this.changes = changes;
    }

    internal static LocalArithmeticReview? Create(string scenario, string prompt)
    {
        foreach (var size in new[] { 1, 5, 10, 20, 50, 100, 250, 500 })
        {
            if (scenario != $"sum-{size}") continue;
            var expected = $"Start with integer zero. Perform exactly {size} successive additions. " +
                "At step i, starting at 1, add i to the immediately preceding result. " +
                "Keep each addition as a distinct auditable task. Return the final integer as total. " +
                "Use only deterministic local computations. No files, tools, services or model calls during execution.";
            if (prompt != expected) throw new InvalidOperationException("FIXTURE_MISMATCH");
            return new(prompt, Enumerable.Range(1, size).ToArray());
        }
        // Pin the complete UTF-8 prompt independently of the Python fixture loader.
        var digest = scenario switch
        {
            "irregular-20" => "941167f3f803bef02ab65a8b85edb7cb250f3deb292d46e6b3c53cd0fa3c06cc",
            "irregular-100" => "c5e9d15032f73d20c60c9d99613267767ca6b993588d19594bbbeaeb187fb8ba",
            "irregular-500" => "57a19271b9785be4ab2f60bc01ff8fdf5f387c87081d6c395152ecc1398737d8",
            _ => null
        };
        if (digest is null) return null;
        Require(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(prompt))) == digest, "FIXTURE_MISMATCH");
        var steps = prompt.Split('\n')[1].Split(' ').Select(s =>
            int.Parse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)).ToArray();
        Require(scenario == $"irregular-{steps.Length}" && steps.All(x => x != 0), "FIXTURE_LENGTH");
        return new(prompt, steps);
    }

    private static void Require(bool valid, string code)
    {
        if (!valid) throw new InvalidOperationException(code);
    }

    public Task<PlanningApprovalReview> ResolveApprovalReviewAsync(PlanningSession session, string reviewId, CancellationToken ct)
    {
        if (receipt is not { } saved || saved.Id != reviewId || saved.SessionId != session.Request.SessionId ||
            saved.TenantId != session.Request.TenantId || saved.ArtifactHash != session.ComputeArtifactHash() ||
            session.Request.Prompt != original || session.AnswerHistory?.Count > 0 ||
            session.Revision != saved.ReviewedRevision && session.ApprovedHash != saved.ArtifactHash)
            throw new PlanningConflictException("The isolated approval does not cover this artifact.");
        return Task.FromResult(saved);
    }

    internal JsonArray? Operations { get; private set; }

    internal bool MatchesPlan(PlanningSession state, TaskPlan plan)
    {
        try { CheckPlan(state, plan); return true; }
        catch (InvalidOperationException) { return false; }
    }
    internal bool Approved { get; private set; }
    internal bool Compiled { get; private set; }
    internal bool Executed { get; private set; }
    internal bool Verified { get; private set; }
    internal List<int> Trace { get; } = [];
    internal int? Total { get; private set; }
    internal long? ExecutionMs { get; private set; }
    internal string? Failure { get; private set; }

    internal void CheckPlan(PlanningSession state) => CheckPlan(state, state.Plan!);

    private void CheckPlan(PlanningSession state, TaskPlan plan)
    {
        Require(state.Request.Prompt == original, "FIXTURE_MISMATCH");
        Require(plan.Root.Tasks.Count == Count && plan.Inputs.Count + plan.Groups.Count + plan.Choices.Count +
            plan.Root.Always.Count == 0 && plan.Root.Outputs.Count == 1, "UNEXPECTED_PLAN");
        Require(state.Requirements is { Inputs.Count: 0, Outputs: [{ Name: "total", Required: true, Type: { Kind: "integer", Nullable: false } }] },
            "UNEXPECTED_INTERFACE");
        string? previous = null;
        for (var i = 0; i < Count; i++)
        {
            var task = plan.Root.Tasks[i];
            Require(task is { Kind: "value", Outputs: [{ Name: "result", Value: { Kind: "arithmetic", Items.Count: 2 } }] },
                "UNEXPECTED_OPERATION");
            // Compare the entire DTO including absent control, code, guards,
            // metadata and all unused fields, not just the operator name.
            var expected = new PlanTask { Id = task.Id, Kind = "value", Objective = task.Objective, PreserveStep = true,
                Outputs = [new("result", new() { Kind = "arithmetic", Text = changes[i] > 0 ? "add" : "subtract",
                    Items = [previous is null ? new() { Kind = "number", Number = 0 } :
                        new() { Kind = "output", Source = previous, Port = "result" }, new() { Kind = "number", Number = Math.Abs(changes[i]) }] })] };
            Require(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(expected, PlanningJsonContext.Default.PlanTask),
                JsonSerializer.SerializeToNode(task, PlanningJsonContext.Default.PlanTask)), "WRONG_OPERAND_OR_DEPENDENCY");
            previous = task.Id;
        }
        List<TaskOutput> outputs = [new("total", new() { Kind = "output", Source = previous, Port = "result" })];
        Require(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(outputs, PlanningJsonContext.Default.ListTaskOutput),
            JsonSerializer.SerializeToNode(plan.Root.Outputs, PlanningJsonContext.Default.ListTaskOutput)), "WRONG_RETURN");
    }

    private CompiledWorkflow Inspect(PlanningSession state)
    {
        CheckPlan(state);
        var graph = state.Graph!;
        Require(graph is { Functions: null, Workflows: [{ Functions: null, Finally.Count: 0 }] } &&
            graph.Workflows[0].Steps.Count == Count && graph.Workflows[0].Steps.All(node => node is
                { Type: "set", CapabilityId: null, InternalRole: "value_checkpoint", If: null, Expr: null, Steps.Count: 0,
                  Branches.Count: 0, Cases.Count: 0, Default.Count: 0, OnError.Count: 0, Retry: null }), "UNEXPECTED_GRAPH");
        var document = new WorkflowCompiler().Compile(WorkflowParser.Parse(state.Yaml!));
        var workflow = document.Workflows[document.Entrypoint!];
        Require(document.Workflows.Count == 1 && workflow.Finally.Count == 0 && workflow.Steps.Count == Count &&
            workflow.Steps.All(s => s.Type == "set") && workflow.Steps.Select(s => s.Id).SequenceEqual(
                graph.Workflows[0].Steps.Select(n => "n_" + PlanningGraphCompiler.Fingerprint(n.Key)[..16])), "UNEXPECTED_COMPILED_STEPS");
        return workflow;
    }

    internal async Task VerifyAsync(PlanningSession state, HttpClient client, PlanningSessionService sessions, string prompt)
    {
        var phase = "artifact";
        try
        {
            Require(prompt == original, "FIXTURE_MISMATCH");
            Require(state.Request.Prompt == original && state.AnswerHistory?.Count is null or 0 &&
                state.Status == PlanningStatus.FinalReview && receipt is null && state.Diagnostics.Count == 0, "STALE_SESSION");
            PlanningArtifactApproval.Verify(state);
            _ = Inspect(state);
            Compiled = true;
            Operations = new();
            foreach (var task in state.Plan!.Root.Tasks)
            {
                var value = task.Outputs.Single().Value;
                Operations.Add(new JsonObject
                {
                    ["id"] = task.Id, ["operator"] = value.Text, ["operand"] = value.Items[1].NumberToken!.DeepClone(),
                    ["from"] = value.Items[0].Source, ["seed"] = value.Items[0].NumberToken?.DeepClone(),
                    ["port"] = value.Items[0].Port
                });
            }
            phase = "approval";
            var hash = state.ComputeArtifactHash()!;
            var id = state.Request.SessionId;
            var ids = state.Requirements!.Outcomes.Select(r => r.Id).ToList();
            receipt = new(Guid.NewGuid().ToString("N"), "delegated_test", "isolated-integer-oracle",
                PlanningGraphCompiler.Fingerprint("local arithmetic only/" + original), PlanningGraphCompiler.Fingerprint($"{id}/{Count}/{hash}"),
                state.Request.TenantId, id, state.Revision, hash, ids, DateTimeOffset.UtcNow);
            using var approval = await client.PostAsJsonAsync($"/api/planning/{id}/commands", new { kind = "approve",
                expectedRevision = state.Revision, artifactHash = hash, approvalReviewId = receipt.Id, reviewedRequirementIds = ids });
            Require(approval.IsSuccessStatusCode, $"APPROVAL_HTTP_{(int)approval.StatusCode}");
            var approved = (await sessions.GetAsync(id, CancellationToken.None))!;
            Require(approved.Status == PlanningStatus.Approved && approved.ApprovedHash == hash &&
                approved.ApprovalReview?.Id == receipt.Id, "APPROVAL_MISSING");
            await PlanningArtifactApproval.VerifyAsync(approved, this, CancellationToken.None);
            Approved = true;
            var workflow = Inspect(approved);
            phase = "execution";
            var registry = new StepExecutorRegistry();
            registry.Register(new SetExecutor());
            var engine = new WorkflowEngine(registry);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var watch = Stopwatch.StartNew();
            var run = await engine.ExecuteAsync(workflow, new JsonObject(), timeout.Token);
            ExecutionMs = watch.ElapsedMilliseconds;
            Require(run.Success, "RUNTIME_FAILURE");
            Executed = true;
            phase = "trace";
            Require(run.StepResults.Count == Count, "TRACE_LENGTH");
            var total = 0;
            foreach (var result in run.StepResults)
            {
                total = checked(total + changes[Trace.Count]);
                Require(result.StepId == workflow.Steps[Trace.Count].Id && result.Status == StepStatus.Succeeded &&
                    result.StepType == "set" && result.Output is JsonObject { Count: 1 } &&
                    result.Output["result"]?.ToJsonString() == total.ToString(System.Globalization.CultureInfo.InvariantCulture), "TRACE_MISMATCH");
                Trace.Add(int.Parse(result.Output!["result"]!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture));
            }
            Require(run.Outputs is JsonObject { Count: 1 } && run.Outputs["total"]?.ToJsonString() ==
                changes.Sum().ToString(System.Globalization.CultureInfo.InvariantCulture), "RESULT_MISMATCH");
            Total = int.Parse(run.Outputs!["total"]!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);
            Verified = true;
        }
        catch (Exception exception)
        {
            Console.WriteLine(exception);
            Failure = phase + "/" + (exception is InvalidOperationException && exception.Message.Length < 48 &&
                exception.Message.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_') ? exception.Message : exception.GetType().Name);
        }
    }
}
