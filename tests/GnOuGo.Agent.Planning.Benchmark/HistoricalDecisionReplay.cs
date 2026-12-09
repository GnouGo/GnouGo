using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Planning;
using GnOuGo.KeyVault.Core.Services;

internal static class HistoricalDecisionReplay
{
    internal static async Task<JsonObject> ReadAsync(BenchmarkCampaign campaign, string runId, long revision, CancellationToken ct)
    {
        var run = await campaign.LoadAsync("planning-evaluation-runs", runId, ct);
        if (revision < 0 || run?["campaign"]?.ToString() != campaign.Id || run["run"]?.ToString() != runId ||
            run["session_id"]?.ToString() is not { } sessionId || !Guid.TryParseExact(sessionId, "N", out _))
            throw new InvalidDataException("A replay requires an exact owned Server run and revision.");
        const string collection = "agent-planning-sessions-v11", service = "GnOuGo.Agent.Server.Planning", tenant = "benchmark";
        var prefix = sessionId + ":managed:" + revision.ToString(CultureInfo.InvariantCulture) + ":";
        var reader = (IKeyVaultRecordReader)campaign.Records;
        var page = await reader.QueryMetadataAsync(collection, tenant, prefix, service, null, 2, ct);
        if (page.Records.Count != 1) throw new InvalidDataException("The selected revision was absent or ambiguous.");
        var payload = await campaign.Records.GetAsync(collection, tenant, page.Records[0].Key, service, ct)
            ?? throw new InvalidDataException("The selected revision payload is missing.");
        var state = PlanningSessionStorage.Read(payload.Value, tenant, sessionId);
        if (state.Revision != revision || state.Request.Name != runId || state.Retention?.IsDue(DateTimeOffset.UtcNow) != false ||
            state.PendingCall is not { } call || call.Request.ClientRequestId != call.Id ||
            !call.Id.StartsWith(sessionId + ":", StringComparison.Ordinal))
            throw new InvalidDataException("The revision has no retained request matching this run.");
        var original = await campaign.LoadAsync("planning-evaluation-requests", call.Id, ct);
        var issued = JsonSerializer.SerializeToNode(call.Request, PlanningJsonContext.Default.LLMRequest);
        if (!JsonNode.DeepEquals(original, issued)) throw new InvalidDataException("The logical request journal and session disagree.");
        var receipt = await campaign.LoadAsync("planning-evaluation-receipts", call.Id, ct)
            ?? throw new InvalidDataException("The selected request has no retained receipt.");
        var body = receipt["json"] ?? JsonNode.Parse(receipt["text"]!.GetValue<string>());
        var findings = PlanningModelCalls.ValidateResponseFindings(body, call.Request.StructuredOutputSchema!);
        var before = PlanningConstruction.Hash(state.Plan);
        var timer = Stopwatch.StartNew();
        var proposal = call.Purpose switch
        {
            PlanningCompactConstruction.SelectPurpose => PlanningCompactConstruction.SelectionRequest(state),
            PlanningCompactConstruction.ImplementationPurpose => PlanningCompactConstruction.ImplementationRequest(state),
            PlanningCompactConstruction.DiscoveryPurpose => PlanningCompactConstruction.DiscoveryRequest(state),
            PlanningConstruction.DraftPurpose or "replan" when state.Construction?.Candidate is null =>
                PlanningConstruction.DraftRequest(state, call.Purpose == "replan"),
            _ => throw new InvalidDataException("This request is outside the selection, discovery and extension factories.")
        };
        var generated = PlanningModelCalls.PrepareRequest(state, call.Purpose, proposal.Prompt, proposal.StructuredOutputSchema!.AsObject(), call.Request.MaxTokens);
        var elapsed = timer.Elapsed.TotalMilliseconds;
        if (PlanningConstruction.Hash(state.Plan) != before || !JsonNode.DeepEquals(issued,
            JsonSerializer.SerializeToNode(call.Request, PlanningJsonContext.Default.LLMRequest)))
            throw new InvalidDataException("Regeneration changed the archived plan or its issued request.");
        return new()
        {
            ["revision"] = revision, ["phase"] = call.Purpose, ["acceptedPlanHash"] = before,
            ["originalRequestHash"] = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(call.Request, PlanningJsonContext.Default.LLMRequest)),
            ["originalResponseSchemaFindings"] = findings.Count,
            ["originalRequestBytes"] = JsonSerializer.SerializeToUtf8Bytes(call.Request, PlanningJsonContext.Default.LLMRequest).Length,
            ["regeneratedRequestBytes"] = JsonSerializer.SerializeToUtf8Bytes(generated, PlanningJsonContext.Default.LLMRequest).Length,
            ["regenerationMs"] = elapsed, ["regeneratedSchemaFindings"] = PlanningContractValidation.ValidateSchema(generated.StructuredOutputSchema!.AsObject(), strict: true).Count,
            ["providerCalls"] = 0, ["appliedActions"] = 0
        };
    }
}
