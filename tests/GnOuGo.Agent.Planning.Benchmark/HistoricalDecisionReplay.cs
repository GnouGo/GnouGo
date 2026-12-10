using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;
using GnOuGo.KeyVault.Core.Services;

internal static class HistoricalDecisionReplay
{
    internal static async Task<JsonObject> ReadAsync(BenchmarkCampaign campaign, string runId, long revision, CancellationToken ct)
    {
        var (_, sessionId) = await OwnerAsync(campaign, runId, ct);
        if (revision < 0) throw new InvalidDataException("A replay requires a nonnegative revision.");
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
        var findings = await OriginalFindingsAsync(campaign, call.Id, call.Request, ct);
        var before = PlanningConstruction.Hash(state.Plan);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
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
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        timer.Restart();
        var schemaFindings = PlanningContractValidation.ValidateSchema(generated.StructuredOutputSchema!.AsObject(), strict: true).Count;
        var validationMs = timer.Elapsed.TotalMilliseconds;
        if (PlanningConstruction.Hash(state.Plan) != before || !JsonNode.DeepEquals(issued,
            JsonSerializer.SerializeToNode(call.Request, PlanningJsonContext.Default.LLMRequest)))
            throw new InvalidDataException("Regeneration changed the archived plan or its issued request.");
        return new()
        {
            ["revision"] = revision, ["phase"] = call.Purpose, ["acceptedPlanHash"] = before,
            ["originalRequestHash"] = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(call.Request, PlanningJsonContext.Default.LLMRequest)),
            ["originalReceipt"] = findings is null ? "missing" : "paired", ["originalResponseSchemaFindings"] = findings,
            ["originalRequestBytes"] = JsonSerializer.SerializeToUtf8Bytes(call.Request, PlanningJsonContext.Default.LLMRequest).Length,
            ["regeneratedRequestBytes"] = JsonSerializer.SerializeToUtf8Bytes(generated, PlanningJsonContext.Default.LLMRequest).Length,
            ["original"] = Metrics(call.Request), ["regenerated"] = Metrics(generated),
            ["regenerationMs"] = elapsed, ["regenerationThreadAllocatedBytes"] = allocated,
            ["schemaValidationMs"] = validationMs, ["regeneratedSchemaFindings"] = schemaFindings,
            ["providerCalls"] = 0, ["appliedActions"] = 0
        };

        JsonObject Metrics(LLMRequest request)
        {
            var start = request.Prompt.LastIndexOf("\n{", StringComparison.Ordinal);
            var context = start < 0 ? null : JsonNode.Parse(request.Prompt[(start + 1)..])?.AsObject();
            var measurement = PlanningRequestMeasurements.Measure(request, call.Purpose, PlanningConstructionInputPolicy.EffectiveLimit(state.Request, call.Purpose));
            return new JsonObject
            {
                ["contextUtf8Bytes"] = start < 0 ? null : System.Text.Encoding.UTF8.GetByteCount(request.Prompt.AsSpan(start + 1)),
                ["evidenceSerializedBytes"] = measurement.Components.Where(part => part.Component == "evidence").Sum(part => part.SerializedBytes),
                ["activeEvidenceCount"] = (context?["evidence"] as JsonObject)?.Count ?? 0,
                ["historicalEvidenceCount"] = context?["retainedEvidence"]?["total"]?.GetValue<int>() ?? 0,
                ["estimatedInputTokens"] = measurement.EstimatedInputTokens
            };
        }
    }

    internal static async Task<JsonObject> ReadOriginalReceiptsAsync(BenchmarkCampaign campaign, string runId, CancellationToken ct)
    {
        var (run, sessionId) = await OwnerAsync(campaign, runId, ct);
        var session = run["session"]?.Deserialize(PlanningJsonContext.Default.PlanningSession);
        if (session is null || session.Request.SessionId != sessionId || session.Request.TenantId != "benchmark" || session.Request.Name != runId ||
            session.RequestMeasurements is not { Count: > 0 } measurements)
            throw new InvalidDataException("The archived owner has no bound request measurements.");
        var records = new JsonArray();
        foreach (var measurement in measurements)
        {
            if (!measurement.RequestId.StartsWith(sessionId + ":", StringComparison.Ordinal))
                throw new InvalidDataException("The archived measurement belongs to a different session.");
            var original = await campaign.LoadAsync("planning-evaluation-requests", measurement.RequestId, ct);
            var request = original?.Deserialize(PlanningJsonContext.Default.LLMRequest);
            if (request is not null && request.ClientRequestId != measurement.RequestId)
                throw new InvalidDataException("The archived request belongs to a different measurement.");
            var findings = request is null ? null : await OriginalFindingsAsync(campaign, measurement.RequestId, request, ct);
            records.Add(new JsonObject
            {
                ["phase"] = measurement.Phase, ["measurementResult"] = measurement.Result,
                ["evidence"] = request is null ? "missing_request" : findings is null ? "missing_receipt" : "paired",
                ["originalRequestHash"] = request is null ? null : PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest)),
                ["originalResponseSchemaFindings"] = findings
            });
        }
        return new() { ["run"] = runId, ["records"] = records, ["providerCalls"] = 0, ["appliedActions"] = 0 };
    }

    private static async Task<(JsonObject Run, string SessionId)> OwnerAsync(BenchmarkCampaign campaign, string runId, CancellationToken ct)
    {
        var run = await campaign.LoadAsync("planning-evaluation-runs", runId, ct);
        if (run?["campaign"]?.ToString() != campaign.Id || run["run"]?.ToString() != runId ||
            run["session_id"]?.ToString() is not { } sessionId || !Guid.TryParseExact(sessionId, "N", out _))
            throw new InvalidDataException("A replay requires an exact owned Server run.");
        return (run, sessionId);
    }

    private static async Task<int?> OriginalFindingsAsync(BenchmarkCampaign campaign, string id, LLMRequest request, CancellationToken ct)
    {
        var receipt = await campaign.LoadAsync("planning-evaluation-receipts", id, ct);
        if (receipt is null) return null;
        var body = receipt["json"] ?? JsonNode.Parse(receipt["text"]!.GetValue<string>());
        return PlanningModelCalls.ValidateResponseFindings(body, request.StructuredOutputSchema!).Count;
    }
}
