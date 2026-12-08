using System.Text.Json.Nodes;
using GnOuGo.Agent.Server.SmartFlow;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Planning;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

internal static partial class ServerLiveDiagnostics
{
    internal static bool IsBeforeFormSubmission(JsonObject previous, string log, bool hasCallerEvidence) =>
        previous["execution_started"] is not null && previous["saved_agent_id"] is not null &&
        previous["execution_artifact_hash"] is not null && previous["form_attempt"] is null &&
        previous["execution_run_id"] is null && previous["execution"] is null && previous["caller_response"] is null &&
        previous["passed"]?.GetValue<bool>() == false && previous["result"]?["execution_status"]?.ToString() == "not_started" &&
        previous["events"] is JsonArray { Count: 0 } && !hasCallerEvidence &&
        log.Trim() == "Observer stopped during saved workflow form (assertion failed).";

    private static async Task<JsonObject> VerifyUnsubmittedFormAsync(WebApplication app, BenchmarkCampaign campaign,
        JsonObject previous, PlanningSession saved, string output, CancellationToken ct)
    {
        var logPath = Path.Combine(output, "execution-form.stderr.log");
        var log = File.Exists(logPath) ? await File.ReadAllTextAsync(logPath, ct) : "";
        var hasCallerEvidence = new[] { "form-invocation.tmp", "form-invocation.json", "form-response.json", "downloads" }
            .Any(name => Path.Exists(Path.Combine(output, name)));
        if (!IsBeforeFormSubmission(previous, log, hasCallerEvidence))
            throw new PlanningConflictException("The original observer and run record do not establish a pre-submission failure.");
        var hostSource = (previous["scoped_resumptions"] as JsonArray)?.LastOrDefault()?["harness_source"]?.ToString()
            ?? previous["source"]!.GetValue<string>();
        if (hostSource.Length != 40 || !hostSource.All(char.IsAsciiHexDigit) ||
            SchemaPortabilityCampaign.Git("diff", "--name-only", hostSource, "HEAD", "--", "scripts/observe-live-planning.mjs", "src",
                ":(exclude)src/GnOuGo.Agent.Server/README.md", ":(exclude)src/GnOuGo.Agent.Server/SmartFlow/WorkflowInputComposer.cs",
                ":(exclude)src/GnOuGo.Agent.Server/Components/Pages/ChatPage.razor").Length != 0)
            throw new PlanningConflictException("The prior observer or production runtime differs beyond the form correction.");
        RequireReviewedSources(hostSource, "cb1382bd24369cb40ed7e64a64d006c0b10c0464", "no-input saved workflow submission",
            "src/GnOuGo.Agent.Server/SmartFlow/WorkflowInputComposer.cs", "src/GnOuGo.Agent.Server/Components/Pages/ChatPage.razor");
        var runs = app.Services.GetRequiredService<WorkflowRunService>();
        if (runs.TenantId != saved.Request.TenantId || (await runs.ListAsync(ct)).Any(r =>
            r.Limits.AgentId == saved.SavedAgentId || r.WorkflowYaml == saved.Yaml))
            throw new PlanningConflictException("A tenant workflow journal could belong to the saved form.");
        foreach (var collection in new[] { BenchmarkHttpJournal.Collection, "planning-evaluation-receipts", "planning-evaluation-requests",
            "planning-evaluation-failures", "planning-evaluation-closures" })
            if ((await campaign.OwnedKeysAsync(collection, ct, saved.Request.SessionId + "-execution:")).Count != 0)
                throw new PlanningConflictException("The original form has recorded execution inference activity.");
        return new JsonObject { ["original_start_marker"] = previous["execution_started"]!.DeepClone(),
            ["original_host_source"] = hostSource, ["observer_log_sha256"] = PlanningGraphCompiler.Fingerprint(log),
            ["tenant"] = runs.TenantId, ["saved_agent_id"] = saved.SavedAgentId, ["artifact_hash"] = saved.ApprovedHash,
            ["matching_workflow_runs"] = 0, ["execution_provider_records"] = 0, ["tool_events"] = 0 };
    }
}
