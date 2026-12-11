using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Agent.Server.Planning;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;

internal static partial class ServerLiveDiagnostics
{
    private static void VerifyInterruptedSource(string original)
    {
        string[] recoverySources =
        [
            "src/GnOuGo.AI.Core/HttpRequestHelper.cs", "src/GnOuGo.AI.Core/LLMHttpRetryContext.cs",
            "src/GnOuGo.AI.Core/LLMProviderFailures.cs", "src/GnOuGo.AI.Core/InterruptedPlanningGeneration.cs",
            "src/GnOuGo.Agent.Server/Planning/PlanningEndpoints.cs", "src/GnOuGo.Agent.Server/Planning/PlanningSessionService.cs",
            "src/GnOuGo.Agent.Server/Planning/PlanningModelRecovery.cs", "src/GnOuGo.Flow.Core/Planning/PlanningRequestMeasurement.cs",
            "src/GnOuGo.Flow.Planning/PlanningModelCalls.cs", "src/GnOuGo.Flow.Integrations/Planning/PlanningHttpModelJournal.cs"
        ];
        if (original.Length != 40 || !original.All(char.IsAsciiHexDigit) ||
            SchemaPortabilityCampaign.Git(["diff", "--name-only", original, "HEAD", "--", "src",
                .. recoverySources.Select(path => ":(exclude)" + path)]).Length != 0)
            throw new PlanningConflictException("Interrupted generation recovery requires the original planner, tools and execution contracts.");
        RequireReviewedSources(original, "6d12f413bfa1d14ce41cc468fb5490d466a652d0", "interrupted generation recovery", recoverySources);
    }

    private static void RequireInterruptedOwner(JsonObject report, PlanningSession state, string revision, string requestId)
    {
        if (state is not { Status: PlanningStatus.Stopped, ApprovedHash: null, SavedAgentId: null, PendingQuestions: null, PendingCall: { } pending } ||
            state.Request.TenantId != "benchmark" || pending.Id != requestId || pending.Request.ClientRequestId != requestId ||
            revision != state.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
            state.Diagnostics.Where(d => d.Required).ToArray() is not [{ Code: "MODEL_DISPATCH_UNVERIFIABLE" }] ||
            report["execution_started"] is not null || report["saved_agent_id"] is not null ||
            report["result"]?["execution_status"]?.ToString() != "not_started" || report["session_id"]?.ToString() != state.Request.SessionId ||
            !JsonNode.DeepEquals(report["session"], JsonSerializer.SerializeToNode(state, PlanningJsonContext.Default.PlanningSession)))
            throw new PlanningConflictException("An exact stopped, unexecuted planning owner with a recorded generation interruption is required.");
        PlanningConstructionPhasePolicies.ValidateIssued(pending.Request, state.Request);
    }

    internal static void RequireUndispatchedOwner(JsonObject report, PlanningSession state, string revision, string requestId)
    {
        if (state.PendingCall is not { } pending || pending.Id != requestId || pending.Request.ClientRequestId != requestId ||
            state.ModelCalls < 2 || report["execution_started"] is not null || report["saved_agent_id"] is not null ||
            state.SavedAgentId is not null || report["session_id"]?.ToString() != state.Request.SessionId ||
            revision != state.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
            !ImportedOwnerMatches(report, state) || !HasSettledRequestSequence(state, requestId) ||
            !JsonNode.DeepEquals(report["session"], JsonSerializer.SerializeToNode(state, PlanningJsonContext.Default.PlanningSession)))
            throw new PlanningConflictException("The exact interrupted imported owner and its settled predecessors are required.");
        PlanningConstructionPhasePolicies.ValidateIssued(pending.Request, state.Request);
    }

    internal static async Task VerifyUndispatchedImportAsync(BenchmarkCampaign campaign, PlanningSession state, CancellationToken ct)
    {
        var pending = state.PendingCall!;
        var owner = state.Request;
        var serialized = JsonSerializer.SerializeToNode(pending.Request, PlanningJsonContext.Default.LLMRequest)!;
        var fingerprint = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(pending.Request, PlanningJsonContext.Default.LLMRequest));
        var key = owner.SessionId + ":" + pending.Id;
        async Task<JsonNode?> Read(string collection, string address) =>
            await campaign.Records.GetAsync(collection, owner.TenantId, address, BenchmarkCampaign.Author, ct) is { } stored
                ? JsonNode.Parse(stored.Value) : null;
        var http = await Read(PlanningModelJournal.HttpCollection, pending.Id);
        var budget = await Read(PlanningBudgetSink.Collection, owner.SessionId);
        var attempts = budget?["journaledAttempts"] as JsonObject;
        var reservation = attempts?[pending.Id + ":attempt:1"];
        if (!await campaign.IsUnsentPlanningRequestAsync(owner, pending.Request, ct) ||
            !JsonNode.DeepEquals(await Read(PlanningModelJournal.RequestCollection, key), serialized) ||
            await Read(PlanningModelJournal.Collection, key) is not null ||
            http is not JsonObject record || record["tenant"]?.ToString() != owner.TenantId || record["session"]?.ToString() != owner.SessionId ||
            record["version"]?.GetValue<int>() != 1 || record["request_hash"]?.ToString() != fingerprint ||
            !JsonNode.DeepEquals(record["policy"], owner.Options[PlanningTransportPolicies.OptionName]) ||
            !record.ContainsKey("transport") || record["transport"] is not null || record["reserved_attempts"]?.GetValue<int>() != 1 ||
            record["deadline_utc"]?.GetValue<DateTimeOffset>() is not { } deadline ||
            reservation is null || reservation["verifiedUsage"] is not null ||
            !JsonNode.DeepEquals(record["input_ceiling"], reservation["inputTokenCeiling"]) ||
            !JsonNode.DeepEquals(record["output_ceiling"], reservation["outputTokenCeiling"]) ||
            attempts!.Any(p => p.Key.StartsWith(pending.Id + ":attempt:", StringComparison.Ordinal) && p.Key != pending.Id + ":attempt:1") ||
            budget?["releasedBeforeDispatch"]?[pending.Id + ":attempt:1"] is not null)
            throw new PlanningConflictException("The issued request, original reservation and independent pre-dispatch journals must agree.");
        if (deadline <= DateTimeOffset.UtcNow)
            throw new PlanningConflictException($"The original first-send deadline expired at {deadline:O}. The request and reservation are preserved.");
    }
}
