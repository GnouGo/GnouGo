using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;
using GnOuGo.KeyVault.Core.Services;

internal static class HistoricalDecisionReplay
{
    private const string Collection = "agent-planning-sessions-v11", Service = "GnOuGo.Agent.Server.Planning", Tenant = "benchmark";

    internal static async Task<JsonObject> ReadAllAsync(BenchmarkCampaign campaign, string runId, CancellationToken ct)
    {
        var (_, sessionId) = await OwnerAsync(campaign, runId, ct);
        var prefix = sessionId + ":managed:";
        var keys = await BenchmarkCampaign.OwnedMetadataAsync((IKeyVaultRecordReader)campaign.Records, Collection, prefix, ct, Service);
        var decisions = new JsonArray();
        var idle = 0;
        var expired = 0;
        foreach (var row in keys)
        {
            ct.ThrowIfCancellationRequested();
            var state = await LoadState(campaign, row.Key, sessionId, ct);
            if (state.Request.Name != runId || !row.Key.StartsWith(prefix + state.Revision.ToString(CultureInfo.InvariantCulture) + ":", StringComparison.Ordinal))
                throw new InvalidDataException("A managed revision returned under the wrong owner or revision.");
            if (state.Retention?.IsDue(DateTimeOffset.UtcNow) != false) { expired++; continue; }
            if (state.PendingCall is null) { idle++; continue; }
            try { decisions.Add((JsonNode)await RegenerateAsync(campaign, state, sessionId, ct)); }
            catch (Exception ex) when (ex is InvalidDataException or PlanningResponseException or WorkflowRuntimeException or PlanningConflictException)
            {
                decisions.Add((JsonNode)new JsonObject { ["revision"] = state.Revision, ["phase"] = state.PendingCall.Purpose,
                    ["finding"] = ex.Message, ["providerCalls"] = 0 });
            }
        }
        return new() { ["run"] = runId, ["managedRecords"] = keys.Count, ["withoutPendingDecision"] = idle,
            ["expired"] = expired, ["decisions"] = decisions, ["providerCalls"] = 0 };
    }

    private static async Task<PlanningSession> LoadState(BenchmarkCampaign campaign, string key, string sessionId, CancellationToken ct)
    {
        var payload = await campaign.Records.GetAsync(Collection, Tenant, key, Service, ct) ??
            throw new InvalidDataException("The selected revision payload is missing.");
        return PlanningSessionStorage.Read(payload.Value, Tenant, sessionId);
    }

    internal static async Task<JsonObject> ReadAsync(BenchmarkCampaign campaign, string runId, long revision, CancellationToken ct)
    {
        var (_, sessionId) = await OwnerAsync(campaign, runId, ct);
        if (revision < 0) throw new InvalidDataException("A replay requires a nonnegative revision.");
        var prefix = sessionId + ":managed:" + revision.ToString(CultureInfo.InvariantCulture) + ":";
        var reader = (IKeyVaultRecordReader)campaign.Records;
        var page = await reader.QueryMetadataAsync(Collection, Tenant, prefix, Service, null, 2, ct);
        if (page.Records.Count != 1) throw new InvalidDataException("The selected revision was absent or ambiguous.");
        var state = await LoadState(campaign, page.Records[0].Key, sessionId, ct);
        if (state.Revision != revision || state.Request.Name != runId || state.Retention?.IsDue(DateTimeOffset.UtcNow) != false)
            throw new InvalidDataException("The selected revision is expired or has a different owner.");
        return await RegenerateAsync(campaign, state, sessionId, ct);
    }

    private static async Task<JsonObject> RegenerateAsync(BenchmarkCampaign campaign, PlanningSession state, string sessionId, CancellationToken ct)
    {
        if (state.PendingCall is not { } call || call.Request.ClientRequestId != call.Id ||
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
            PlanningCompactConstruction.IntentPurpose when state.Construction?.Compact?.Sources.FirstOrDefault(source =>
                source.Kind is "page" or "answer_page" or "revision_page" && !source.Indexed) is { } source =>
                PlanningCompactConstruction.IntentRequest(state, source),
            PlanningConstruction.LocalPurpose or PlanningConstruction.GlobalPurpose =>
                HybridWorkflowPlanner.CreateConstructionReviewRequest(state, call.Purpose == PlanningConstruction.GlobalPurpose).Request,
            PlanningCompactConstruction.SelectPurpose => PlanningCompactConstruction.SelectionRequest(state),
            PlanningCompactConstruction.ImplementationPurpose => PlanningCompactConstruction.ImplementationRequest(state),
            PlanningCompactConstruction.DiscoveryPurpose => PlanningCompactConstruction.DiscoveryRequest(state),
            "replan" when state.Construction?.Candidate is { } candidate && PlanningRepairPatch.Issued(call.Request.StructuredOutputSchema?.AsObject()) =>
                Repair(candidate),
            PlanningConstruction.DraftPurpose or "replan" =>
                PlanningConstruction.DraftRequest(state, call.Purpose == "replan"),
            _ => throw new InvalidDataException("This request is outside the supported retained phase factories.")
        };
        var generated = PlanningModelCalls.PrepareRequest(state, call.Purpose, proposal.Prompt, proposal.StructuredOutputSchema!.AsObject(), call.Request.MaxTokens);
        var elapsed = timer.Elapsed.TotalMilliseconds;
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        timer.Restart();
        var schemaFindings = PlanningContractValidation.ValidateSchema(generated.StructuredOutputSchema!.AsObject(), strict: true).Count;
        var validationMs = timer.Elapsed.TotalMilliseconds;
        var simulatedReads = 0;
        if (call.Purpose == PlanningCompactConstruction.DiscoveryPurpose &&
            PlanningCompactConstruction.DiscoveryContext(state)["retainedEvidence"]?["items"] is JsonArray { Count: > 0 } rows &&
            rows[0]?["items"]?[0] is JsonObject entry)
        {
            var address = entry["evidence"]!.GetValue<string>();
            var originalKey = entry["original"]!.GetValue<string>();
            var schema = proposal.StructuredOutputSchema!["properties"]?["evidenceRequests"];
            if (schema?.ToJsonString().Contains(JsonSerializer.Serialize(address, PlanningJsonContext.Default.String), StringComparison.Ordinal) == true)
            {
                PlanningConstruction.LoadEvidence(state, [address], followup: next =>
                {
                    var followup = PlanningCompactConstruction.DiscoveryRequest(next);
                    return PlanningModelCalls.PrepareRequest(next, call.Purpose, followup.Prompt, followup.StructuredOutputSchema!.AsObject(), call.Request.MaxTokens);
                }, purpose: call.Purpose);
                var viewed = PlanningCompactConstruction.DiscoveryContext(state)["retainedEvidence"]?["values"] as JsonObject;
                if (viewed is null || !viewed.ContainsKey(originalKey) || !JsonNode.DeepEquals(viewed[originalKey], state.Construction!.Evidence![originalKey]))
                    throw new InvalidDataException("A simulated read did not return the exact retained original.");
                simulatedReads++;
            }
        }
        if (PlanningConstruction.Hash(state.Plan) != before || !JsonNode.DeepEquals(issued,
            JsonSerializer.SerializeToNode(call.Request, PlanningJsonContext.Default.LLMRequest)))
            throw new InvalidDataException("Regeneration changed the archived plan or its issued request.");
        return new()
        {
            ["revision"] = state.Revision, ["phase"] = call.Purpose, ["acceptedPlanHash"] = before,
            ["originalRequestHash"] = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(call.Request, PlanningJsonContext.Default.LLMRequest)),
            ["originalReceipt"] = findings is null ? "missing" : "paired", ["originalResponseSchemaFindings"] = findings,
            ["originalRequestBytes"] = JsonSerializer.SerializeToUtf8Bytes(call.Request, PlanningJsonContext.Default.LLMRequest).Length,
            ["regeneratedRequestBytes"] = JsonSerializer.SerializeToUtf8Bytes(generated, PlanningJsonContext.Default.LLMRequest).Length,
            ["original"] = Metrics(call.Request), ["regenerated"] = Metrics(generated),
            ["regenerationMs"] = elapsed, ["regenerationThreadAllocatedBytes"] = allocated,
            ["schemaValidationMs"] = validationMs, ["regeneratedSchemaFindings"] = schemaFindings,
            ["recordedRepeatedStrategies"] = state.StrategyAttempts?.Count(attempt => attempt["repeated"]?.GetValue<bool>() == true),
            ["recordedSkippedDecisions"] = state.InspectionEvents?.Count(item => item.State == "skipped"),
            ["providerCalls"] = 0, ["simulatedEvidenceReads"] = simulatedReads, ["appliedActions"] = simulatedReads
        };

        LLMRequest Repair(PlanningConstructionCandidate candidate)
        {
            var (authority, guards, unsupported) = HybridWorkflowPlanner.ScopedRepairAuthority(state, candidate);
            if (unsupported.Count != 0 || authority.RevisionScope.Count == 0) throw new InvalidDataException("The retained repair has no safe editable scope.");
            return PlanningConstruction.RepairRequest(state, authority, guards.Length > 0 ? PlanningPrompt.GuardCorrectionInstructions : null);
        }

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
        if (session is not null && (session.Request.SessionId != sessionId || session.Request.TenantId != "benchmark" || session.Request.Name != runId))
            throw new InvalidDataException("Archived session ownership differs from the run.");
        var measurements = (session?.RequestMeasurements ?? []).ToLookup(measurement => measurement.RequestId, StringComparer.Ordinal);
        var keys = await campaign.OwnedKeysAsync("planning-evaluation-requests", ct, sessionId + ":");
        var ids = measurements.Select(group => group.Key).Union(keys.Select(key => key[(campaign.Id.Length + 1)..]), StringComparer.Ordinal);
        var records = new JsonArray();
        foreach (var id in ids)
        {
            if (!id.StartsWith(sessionId + ":", StringComparison.Ordinal))
                throw new InvalidDataException("The archived measurement belongs to a different session.");
            var measurement = measurements[id].LastOrDefault();
            var original = await campaign.LoadAsync("planning-evaluation-requests", id, ct);
            var request = original?.Deserialize(PlanningJsonContext.Default.LLMRequest);
            if (request is not null && request.ClientRequestId != id)
                throw new InvalidDataException("The archived request belongs to a different measurement.");
            var findings = request is null ? null : await OriginalFindingsAsync(campaign, id, request, ct);
            records.Add(new JsonObject
            {
                ["phase"] = measurement?.Phase ?? request?.StructuredOutputSchema?["title"]?.ToString(), ["measurementResult"] = measurement?.Result,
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
