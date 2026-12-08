using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;

internal static partial class ServerLiveDiagnostics
{
    internal static bool IsSettledLocalDraft(WorkflowRun journal, JsonObject prior)
    {
        if (prior["scenario"]?.ToString() != "deckcraft" || prior["oracle_version"]?.ToString() != DeckCraftQualification.Version ||
            prior["passed"]?.GetValue<bool>() != false || prior["execution"]?["status"]?.ToString() != WorkflowRunStatus.Failed ||
            prior["execution"]?["finalization_completed"]?.GetValue<bool>() != true || prior["execution"]?["outputs"] is not null ||
            prior["caller_response"]?["run"]?.ToString() != journal.RunId || prior["caller_response"]?["downloads"] is not JsonArray { Count: 0 } ||
            prior["oracle"]?["staged_illustration_released"]?.GetValue<bool>() != true || prior["vision_receipts"] is not JsonArray { Count: 0 } ||
            journal.Status != WorkflowRunStatus.Failed || !journal.FinalizationCompleted || journal.CancelRequested ||
            journal.Result?.Error?.Code != "AGENT_TASK_FAILED" || journal.ModelUsage is not { Calls: 0, UncertainCalls: 0, TotalTokens: 0 } ||
            journal.Invocations.Values.Any(i => i.CompletedAt is null || i.Status is not ("completed" or "failed")) ||
            prior["events"] is not JsonArray events || events.Count < 3 || events[0]?["tool"]?.ToString() != "new_presentation" ||
            events[^1]?["tool"]?.ToString() != "open_presentation") return false;
        var external = journal.Invocations.Values.Where(i => i.Recovery == StepRecovery.External).ToList();
        var agents = external.Where(i => i.StepType == "agent.run").ToArray();
        if (agents.Length != 1 || agents[0] is not { Status: "failed", ExternalCompletionObserved: true, Error.Code: "AGENT_TASK_FAILED" } failed ||
            failed.Observation?["message"]?.ToString() != "The model decision was interrupted." ||
            failed.Observation["usage"]?["model_calls"]?.GetValue<long>() != 0 || failed.Observation["usage"]?["actions"]?.GetValue<long>() != 0 ||
            failed.Observation["evidence"] is not JsonArray { Count: 0 }) return false;
        external.Remove(failed);
        foreach (var e in events)
        {
            var tool = e?["tool"]?.ToString();
            if (e?["server"]?.ToString() != "DeckCraft" || e["error"]?.GetValue<bool>() != false ||
                tool is not ("new_presentation" or "add_slide" or "list_commands" or "run_command" or "go_to_slide" or "add_shape" or
                    "insert_table" or "insert_chart" or "add_text_box" or "insert_picture" or "inspect_document" or "save_presentation" or "open_presentation") ||
                tool == "run_command" && e["arguments"]?["command"]?.ToString() != "slide.notes") return false;
            var index = external.FindIndex(i => i.StepType == "mcp.call" && i.Status == "completed" && i.ExternalCompletionObserved &&
                i.ResolvedInput?["server"]?.ToString() == "DeckCraft" && i.ResolvedInput["method"]?.ToString() == tool &&
                JsonNode.DeepEquals(i.ResolvedInput["request"], e["arguments"]) && JsonNode.DeepEquals(i.Observation?["response"], e["result"]));
            if (index < 0) return false;
            external.RemoveAt(index);
        }
        return external.Count == 0;
    }

    private static async Task<JsonObject> VerifyDraftInferenceAsync(BenchmarkCampaign campaign, JsonObject prior, WorkflowRun journal,
        string folder, string sha, CancellationToken ct)
    {
        var path = Path.Combine(folder, "before.pptx");
        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget is not null || !Directory.EnumerateFileSystemEntries(folder).SequenceEqual([path]) ||
            await DraftDigestAsync(path, ct) != sha)
            throw new PlanningConflictException("The terminal workspace must contain only the selected original draft.");
        var events = prior["events"]!.AsArray().OfType<JsonObject>().ToList();
        var writes = events.Where(e => e["tool"]?.ToString() == "save_presentation").ToArray();
        var opens = events.Where(e => e["tool"]?.ToString() == "open_presentation").ToArray();
        if (writes.Length != 1 || opens.Length != 1 || writes[0]["arguments"]?["path"]?.ToString() != path ||
            writes[0]["result"]?["path"]?.ToString() != path || writes[0]["result"]?["bytes"]?.GetValue<long>() != info.Length ||
            opens[0]["arguments"]?["path"]?.ToString() != path ||
            events.Any(e => e["tool"]?.ToString() == "insert_picture" && e["arguments"]?["path"]?.ToString() != Path.Combine(folder, "illustration.png")))
            throw new PlanningConflictException("The observed file operations do not match the retained draft.");
        var prefix = (prior["form_attempt"] ?? prior["session_id"])!.ToString() + "-execution:";
        var keys = await campaign.OwnedKeysAsync("planning-evaluation-requests", ct, prefix);
        if (keys.Count != 1 || !(await campaign.OwnedKeysAsync(BenchmarkHttpJournal.Collection, ct, prefix)).SequenceEqual(keys) ||
            !(await campaign.OwnedKeysAsync("planning-evaluation-failures", ct, prefix)).SequenceEqual(keys) ||
            (await campaign.OwnedKeysAsync("planning-evaluation-receipts", ct, prefix)).Count != 0)
            throw new PlanningConflictException("A single cancelled decision with its original transport journal is required.");
        var key = keys[0][(campaign.Id.Length + 1)..];
        var issued = await campaign.LoadAsync("planning-evaluation-requests", key, ct);
        var request = issued?.Deserialize(PlanningJsonContext.Default.LLMRequest);
        var wire = await campaign.LoadAsync(BenchmarkHttpJournal.Collection, key, ct);
        var failure = await campaign.LoadAsync("planning-evaluation-failures", key, ct);
        if (request?.ClientRequestId != key || request.Tools is { Count: > 0 } || request.UseBackgroundMode == true ||
            wire?["effective_transport_policy"] is not JsonObject policy || !BenchmarkHttpJournal.IsRuntimePolicy(policy) ||
            policy["mode"]?.ToString() is not ("runtime_single_attempt" or "runtime_confirmed_retry") ||
            policy["request_hash"]?.ToString() != PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest)) ||
            wire["effective_transport_policy_hash"]?.ToString() != PlanningGraphCompiler.Fingerprint(policy.ToJsonString()) ||
            !JsonNode.DeepEquals(wire["transport"], new JsonObject { ["Fingerprint"] = "", ["Attempts"] = new JsonArray(), ["DelayMilliseconds"] = 0 }) ||
            wire["usage"] is not null || failure?["stage"]?.ToString() != "dispatch" ||
            failure["exception_type"]?.ToString() is not ("OperationCanceledException" or "TaskCanceledException") ||
            failure["attempt_count"] is not null || failure["status_code"] is not null)
            throw new PlanningConflictException("The first model decision lacks proof that no physical dispatch occurred.");
        return new JsonObject { ["request_id"] = key, ["request_sha256"] = policy["request_hash"]!.DeepClone(),
            ["transport_sha256"] = PlanningGraphCompiler.Fingerprint(wire.ToJsonString()),
            ["failure_sha256"] = PlanningGraphCompiler.Fingerprint(failure.ToJsonString()), ["run"] = journal.RunId,
            ["revision"] = journal.Revision, ["artifact_hash"] = prior["execution_artifact_hash"]!.DeepClone(),
            ["draft_sha256"] = sha, ["draft_bytes"] = info.Length, ["physical_attempts"] = 0, ["tool_events"] = events.Count };
    }

    private static async Task SettleDraftInferenceAsync(BenchmarkCampaign campaign, JsonObject proof, CancellationToken ct)
    {
        var key = proof["request_id"]!.ToString();
        var record = new JsonObject { ["reason"] = "finalized_execution_before_first_dispatch", ["resolution"] = proof.DeepClone() };
        var existing = await campaign.LoadAsync("planning-evaluation-closures", key, ct);
        if (existing is not null && !JsonNode.DeepEquals(existing, record))
            throw new PlanningConflictException("The cancelled decision already has a different disposition.");
        if (existing is null) await campaign.SaveAsync("planning-evaluation-closures", key, record, ct);
    }

    private static async Task<string> DraftDigestAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
    }

    private static async Task PreserveDraftAsync(string folder, string originalEvidence, string sha, CancellationToken ct)
    {
        var evidence = new DirectoryInfo(originalEvidence);
        for (var dir = evidence; dir is not null; dir = dir.Parent)
            if (dir.LinkTarget is not null) throw new PlanningConflictException("The original form evidence path changed.");
        var source = Path.Combine(folder, "before.pptx");
        var destination = Path.Combine(evidence.FullName, "before-" + sha + ".pptx");
        var copy = new FileInfo(destination);
        if (copy.LinkTarget is not null) throw new PlanningConflictException("The retained draft path changed.");
        if (!copy.Exists)
        {
            var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.Copy(source, temporary, overwrite: false);
                if (await DraftDigestAsync(temporary, ct) != sha) throw new PlanningConflictException("The original draft changed during archival.");
                File.Move(temporary, destination, overwrite: false);
            }
            finally { File.Delete(temporary); }
        }
        if (await DraftDigestAsync(destination, ct) != sha) throw new PlanningConflictException("The archived original draft differs.");
    }
}
