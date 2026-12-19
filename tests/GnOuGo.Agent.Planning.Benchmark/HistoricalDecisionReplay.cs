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
            catch (Exception ex) when (ex is InvalidDataException or JsonException or PlanningResponseException or WorkflowRuntimeException or PlanningConflictException)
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
        var state = await ReadOwnedRevisionAsync(campaign, runId, sessionId, revision, ct);
        return await RegenerateAsync(campaign, state, sessionId, ct);
    }

    internal static async Task<PlanningSession> ReadOwnedRevisionAsync(BenchmarkCampaign campaign, string runId, string sessionId, long revision, CancellationToken ct)
    {
        if (revision < 0) throw new InvalidDataException("A replay requires a nonnegative revision.");
        var prefix = sessionId + ":managed:" + revision.ToString(CultureInfo.InvariantCulture) + ":";
        var reader = (IKeyVaultRecordReader)campaign.Records;
        var page = await reader.QueryMetadataAsync(Collection, Tenant, prefix, Service, null, 2, ct);
        if (page.Records.Count != 1) throw new InvalidDataException("The selected revision was absent or ambiguous.");
        var state = await LoadState(campaign, page.Records[0].Key, sessionId, ct);
        if (state.Revision != revision || state.Request.Name != runId || state.Retention?.IsDue(DateTimeOffset.UtcNow) != false)
            throw new InvalidDataException("The selected revision is expired or has a different owner.");
        return state;
    }

    private static async Task<JsonObject> RegenerateAsync(BenchmarkCampaign campaign, PlanningSession state, string sessionId, CancellationToken ct)
    {
        if (state.PendingCall is not { } call || call.Request.ClientRequestId != call.Id ||
            !call.Id.StartsWith(sessionId + ":", StringComparison.Ordinal))
            throw new InvalidDataException("The revision has no retained request matching this run.");
        var original = await campaign.LoadAsync("planning-evaluation-requests", call.Id, ct) ??
            throw new InvalidDataException("The managed revision has no retained logical request in the campaign journal.");
        var issued = JsonSerializer.SerializeToNode(call.Request, PlanningJsonContext.Default.LLMRequest);
        if (!JsonNode.DeepEquals(original, issued)) throw new InvalidDataException("The logical request journal and session disagree.");
        if (call.Request.StructuredOutputSchema is not JsonObject originalSchema)
            throw new InvalidDataException("This issued request has no structured decision schema.");
        JsonNode? receipt = null;
        var findings = await OriginalFindingsAsync(campaign, call.Id, call.Request, ct, node => receipt = node);
        var originalValidation = Stopwatch.StartNew();
        var originalSchemaFindings = PlanningContractValidation.ValidateSchema(originalSchema, strict: true).Count;
        originalValidation.Stop();
        var before = PlanningConstruction.Hash(state.Plan);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var timer = Stopwatch.StartNew();
        // A combined draft still owns its original navigation alternatives.
        // Recreate the decision from that frontier, never from a later step.
        var navigation = call.Purpose == PlanningConstruction.DraftPurpose
            ? originalSchema["properties"]?["step"] is not null ? PlanningCompactConstruction.ImplementationPurpose
            : originalSchema["properties"]?["binding"] is not null ? PlanningCompactConstruction.DiscoveryPurpose
            : call.Purpose : call.Purpose;
        var trace = new PlanningCompactConstruction.ContributionTrace();
        var proposal = PlanningCompactConstruction.OfferContribution(state, () => Proposal(state), navigation, trace);
        var phase = navigation is PlanningCompactConstruction.ImplementationPurpose or PlanningCompactConstruction.DiscoveryPurpose
            ? proposal.StructuredOutputSchema!["title"]!.ToString() : call.Purpose;
        var generated = PlanningModelCalls.PrepareRequest(state, phase, proposal.Prompt, proposal.StructuredOutputSchema!.AsObject(), call.Request.MaxTokens, null, out var aliases);
        var elapsed = timer.Elapsed.TotalMilliseconds;
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        timer.Restart();
        var schemaFindings = PlanningContractValidation.ValidateSchema(generated.StructuredOutputSchema!.AsObject(), strict: true).Count;
        var validationMs = timer.Elapsed.TotalMilliseconds;
        var simulatedReads = 0;
        var context = PromptContext(proposal);
        var reads = CompareReads(state, call, findings == 0 ? receipt : null, context);
        var offeredHistory = context?["retainedEvidence"]?["items"] is JsonArray
            ? PlanningCompactConstruction.OfferedHistoryChoices(state, context).ToHashSet(StringComparer.Ordinal) : null;
        if (context?["retainedEvidence"]?["items"] is JsonArray { Count: > 0 } rows &&
            rows.SelectMany(row => row!["items"]!.AsArray()).OfType<JsonObject>()
                .FirstOrDefault(item => offeredHistory is null || offeredHistory.Contains(item["evidence"]!.ToString())) is { } entry)
        {
            var address = entry["evidence"]!.GetValue<string>();
            var originalKey = entry["original"]!.GetValue<string>();
            if (state.Construction!.Evidence?.TryGetPropertyValue(originalKey, out var retained) != true)
                throw new InvalidDataException("The presented address has no retained original.");
            var wireSchema = generated.StructuredOutputSchema!;
            var alias = aliases?.Addresses.FirstOrDefault(pair => pair.Value == address).Key ?? address;
            var response = new JsonObject();
            foreach (var field in wireSchema["required"]!.AsArray())
                response[field!.GetValue<string>()] = field.GetValue<string>() == "baseHash" ? before : null;
            response["evidenceRequests"] = PlanningEvidenceSelectionWire.Issued(wireSchema)
                ? new JsonObject { ["single"] = alias } : new JsonArray(alias);
            if (PlanningModelCalls.ValidateResponseFindings(response, wireSchema).Count != 0)
                throw new InvalidDataException("A presented historical evidence address was rejected by the regenerated wire schema.");
            JsonObject? followupContext = null;
            PlanningConstruction.LoadEvidence(state, [address], followup: next =>
            {
                var followup = Proposal(next);
                followupContext = PromptContext(followup);
                return PlanningModelCalls.PrepareRequest(next, navigation, followup.Prompt, followup.StructuredOutputSchema!.AsObject(), call.Request.MaxTokens);
            }, purpose: navigation);
            var viewed = followupContext?["retainedEvidence"]?["values"] as JsonObject;
            // Implementation promotes a retained interface page when its exact
            // contents still describe the live producers. It is displayed once.
            if (viewed?.ContainsKey(originalKey) != true && navigation == PlanningCompactConstruction.ImplementationPurpose &&
                (originalKey.StartsWith("page:interfaces:", StringComparison.Ordinal) ||
                 originalKey.StartsWith("page:operations:", StringComparison.Ordinal) || originalKey.StartsWith("group:", StringComparison.Ordinal)))
                viewed = followupContext?["evidence"] as JsonObject;
            if (viewed is null || !viewed.TryGetPropertyValue(originalKey, out var displayed) || !JsonNode.DeepEquals(displayed, retained))
                throw new InvalidDataException("A simulated read did not return the exact retained original.");
            simulatedReads++;
        }
        if (PlanningConstruction.Hash(state.Plan) != before || !JsonNode.DeepEquals(issued,
            JsonSerializer.SerializeToNode(call.Request, PlanningJsonContext.Default.LLMRequest)))
            throw new InvalidDataException("Regeneration changed the archived plan or its issued request.");
        return new()
        {
            ["revision"] = state.Revision, ["logicalCall"] = state.ModelCalls, ["phase"] = call.Purpose, ["acceptedPlanHash"] = before,
            ["originalRequestHash"] = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(call.Request, PlanningJsonContext.Default.LLMRequest)),
            ["originalReceipt"] = findings is null ? "missing" : "paired", ["originalResponseSchemaFindings"] = findings,
            ["originalRequestBytes"] = JsonSerializer.SerializeToUtf8Bytes(call.Request, PlanningJsonContext.Default.LLMRequest).Length,
            ["regeneratedRequestBytes"] = JsonSerializer.SerializeToUtf8Bytes(generated, PlanningJsonContext.Default.LLMRequest).Length,
            ["originalEstimatedInputTokens"] = ModelRequestAdmission.EstimateTokens(call.Request),
            ["regeneratedEstimatedInputTokens"] = ModelRequestAdmission.EstimateTokens(generated),
            ["regeneratedRequestHash"] = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(generated, PlanningJsonContext.Default.LLMRequest)),
            ["original"] = Metrics(call.Request), ["regenerated"] = Metrics(generated),
            ["regeneratedPhase"] = phase, ["directContributionOffered"] = context?["contributionScope"] is not null,
            ["contributionReason"] = trace.Reason, ["eligibleContracts"] = trace.Candidates, ["preparedContracts"] = trace.Contracts,
            ["invalidContributionSchemas"] = trace.InvalidSchemas,
            ["requestedReads"] = reads.Requested, ["resolvedReads"] = reads.Resolved,
            ["originalDisplayedReads"] = reads.Before, ["regeneratedDisplayedReads"] = reads.After,
            ["contributionTokens"] = trace.MinimumTokens, ["schemaTokens"] = trace.SchemaTokens, ["draftLimit"] = trace.Limit,
            ["regenerationMs"] = elapsed, ["regenerationThreadAllocatedBytes"] = allocated,
            ["originalSchemaValidationMs"] = originalValidation.Elapsed.TotalMilliseconds, ["originalSchemaFindings"] = originalSchemaFindings,
            ["schemaValidationMs"] = validationMs, ["regeneratedSchemaFindings"] = schemaFindings,
            ["acceptedCheckpoints"] = state.Construction?.Checkpoints.Count, ["publicBindings"] = state.Plan?.Root.Outputs.Count,
            ["closedObligations"] = state.Construction?.Requirements.Count(item => item.Status == "closed"),
            ["recordedMultiTaskCheckpoints"] = state.Construction?.Checkpoints.Count(checkpoint => checkpoint.TaskIds.Count > 1),
            ["mostTaskIdsInCheckpoint"] = state.Construction?.Checkpoints.Select(checkpoint => checkpoint.TaskIds.Count).DefaultIfEmpty().Max(),
            ["invalidatedCheckpoints"] = state.Construction?.Checkpoints.Count(checkpoint => checkpoint.InvalidatedTaskIds.Count > 0),
            ["admittedRepairMeasurements"] = state.RequestMeasurements?.Count(row => row.Phase == "replan" && row.Admission == "admitted"),
            ["currentRepairPathCount"] = state.Construction?.Candidate?.AuthorizedPaths?.Count ?? state.EditablePaths?.Count,
            ["recordedRepeatedStrategies"] = state.StrategyAttempts?.Count(attempt => attempt["repeated"]?.GetValue<bool>() == true),
            ["recordedSkippedDecisions"] = state.InspectionEvents?.Count(item => item.State == "skipped"),
            ["providerCalls"] = 0, ["simulatedEvidenceReads"] = simulatedReads, ["appliedActions"] = simulatedReads
        };

        LLMRequest Proposal(PlanningSession snapshot) => navigation switch
        {
            PlanningCompactConstruction.IntentPurpose when snapshot.Construction?.Compact?.Sources.FirstOrDefault(source =>
                source.Kind is "page" or "answer_page" or "revision_page" && !source.Indexed) is { } source =>
                PlanningCompactConstruction.IntentRequest(snapshot, source),
            PlanningConstruction.LocalPurpose or PlanningConstruction.GlobalPurpose =>
                HybridWorkflowPlanner.CreateConstructionReviewRequest(snapshot, call.Purpose == PlanningConstruction.GlobalPurpose).Request,
            PlanningCompactConstruction.SelectPurpose => PlanningCompactConstruction.SelectionRequest(snapshot),
            PlanningCompactConstruction.ImplementationPurpose => PlanningCompactConstruction.ImplementationRequest(snapshot),
            PlanningCompactConstruction.DiscoveryPurpose => PlanningCompactConstruction.DiscoveryRequest(snapshot),
            "replan" when snapshot.Construction?.Candidate is { } candidate && PlanningRepairPatch.Issued(call.Request.StructuredOutputSchema?.AsObject()) =>
                Repair(snapshot, candidate),
            PlanningConstruction.DraftPurpose or "replan" =>
                PlanningConstruction.DraftRequest(snapshot, call.Purpose == "replan"),
            _ => throw new InvalidDataException("This request is outside the supported retained phase factories.")
        };

        LLMRequest Repair(PlanningSession snapshot, PlanningConstructionCandidate candidate)
        {
            var (authority, guards, unsupported) = HybridWorkflowPlanner.ScopedRepairAuthority(snapshot, candidate);
            if (unsupported.Count != 0 || authority.RevisionScope.Count == 0) throw new InvalidDataException("The retained repair has no safe editable scope.");
            return PlanningConstruction.RepairRequest(snapshot, authority, guards.Length > 0 ? PlanningPrompt.GuardCorrectionInstructions : null);
        }

        static JsonObject? PromptContext(LLMRequest request)
        {
            var start = request.Prompt.LastIndexOf("\n{", StringComparison.Ordinal);
            return start < 0 ? null : JsonNode.Parse(request.Prompt[(start + 1)..])?.AsObject();
        }

        JsonObject Metrics(LLMRequest request)
        {
            var start = request.Prompt.LastIndexOf("\n{", StringComparison.Ordinal);
            var context = start < 0 ? null : JsonNode.Parse(request.Prompt[(start + 1)..])?.AsObject();
            var measuredPhase = request.StructuredOutputSchema?["title"]?.ToString() ?? call.Purpose;
            var measurement = PlanningRequestMeasurements.Measure(request, measuredPhase, PlanningConstructionInputPolicy.EffectiveLimit(state.Request, measuredPhase));
            return new JsonObject
            {
                ["contextUtf8Bytes"] = start < 0 ? null : System.Text.Encoding.UTF8.GetByteCount(request.Prompt.AsSpan(start + 1)),
                ["evidenceSerializedBytes"] = measurement.Components.Where(part => part.Component == "evidence").Sum(part => part.SerializedBytes),
                ["componentBytes"] = new JsonObject(measurement.Components.Select(part =>
                    new KeyValuePair<string, JsonNode?>(part.Component, JsonValue.Create(part.SerializedBytes)))),
                ["activeEvidenceCount"] = (context?["evidence"] as JsonObject)?.Count ?? 0,
                ["historicalEvidenceCount"] = context?["retainedEvidence"]?["total"]?.GetValue<int>() ?? 0,
                ["estimatedInputTokens"] = measurement.EstimatedInputTokens
            };
        }
    }

    // Look at a receipt only after building the proposal. This is coverage of
    // the old request's complete reads, never an input to the new planner.
    private static (int Requested, int Resolved, int Before, int After) CompareReads(
        PlanningSession state, PlanningModelCall call, JsonNode? receipt, JsonObject? projected)
    {
        if (receipt is not JsonObject body || (body["action"] ?? body)["evidenceRequests"] is null) return default;
        var canonical = PlanningModelCalls.CanonicalEvidenceRequest(call);
        var original = PlanningRepairPatch.RequestContext(canonical);
        var normalized = PlanningModelCalls.NormalizeEvidenceResponse(
            PlanningEvidenceSelectionWire.CanonicalResponse(body, call.Request.StructuredOutputSchema!), call.EvidenceAddresses);
        if ((normalized["action"] ?? normalized)["evidenceRequests"] is not JsonArray { Count: > 0 } batch) return default;
        var addresses = batch.Select(item => item!.ToString()).ToList();
        var resolved = 0;
        var before = 0;
        var after = 0;
        var history = original["retainedEvidence"]?["items"] as JsonArray ?? [];
        if (addresses.Count == 1 && addresses[0].StartsWith("page:retained-", StringComparison.Ordinal))
        {
            foreach (var row in history.OfType<JsonObject>())
            {
                var entries = row["items"]!.AsArray().OfType<JsonObject>()
                    .Where(item => row["evidence"]?.ToString() == addresses[0] || item["evidence"]?.ToString() == addresses[0])
                    .Select(item => item["original"]!.ToString()).ToArray();
                if (entries.Length == 0) continue;
                Score(entries, state.Construction!.Evidence);
                break;
            }
        }
        else if (state.Construction is not null && call.Purpose != PlanningCompactConstruction.SelectPurpose)
        {
            var probe = PlanningCompactConstruction.CloneTransitionState(state);
            try
            {
                PlanningConstruction.LoadEvidence(probe, addresses, purpose: call.Purpose, issuedDiscoverySchema:
                    call.Purpose == PlanningCompactConstruction.DiscoveryPurpose ? canonical.StructuredOutputSchema : null);
                foreach (var address in addresses) Score([address], probe.Construction!.Evidence);
            }
            catch (PlanningResponseException) { /* Stale or ineligible reads get no credit. */ }
        }
        return (addresses.Count, resolved, before, after);

        void Score(string[] keys, JsonObject? values)
        {
            if (values is null || keys.Any(key => values[key] is null)) return;
            resolved++;
            if (keys.All(key => Displayed(original, key, values[key]!))) before++;
            if (keys.All(key => Displayed(projected, key, values[key]!))) after++;
        }

        static bool Displayed(JsonObject? page, string key, JsonNode value) =>
            JsonNode.DeepEquals(page?["evidence"]?[key], value) ||
            JsonNode.DeepEquals(page?["retainedEvidence"]?["values"]?[key], value) ||
            JsonNode.DeepEquals(page?["supportingEvidence"]?[key], value);
    }

    internal static async Task<JsonObject> ReadCampaignReceiptsAsync(BenchmarkCampaign campaign, CancellationToken ct)
    {
        var requests = await campaign.OwnedKeysAsync("planning-evaluation-requests", ct);
        var receipts = (await campaign.OwnedKeysAsync("planning-evaluation-receipts", ct)).ToHashSet(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var failures = new JsonArray();
        foreach (var key in requests)
        {
            ct.ThrowIfCancellationRequested();
            var id = key[(campaign.Id.Length + 1)..];
            if (!receipts.Remove(key)) { Count("missing_receipt"); continue; }
            try
            {
                var original = (await campaign.LoadAsync("planning-evaluation-requests", id, ct))?.Deserialize(PlanningJsonContext.Default.LLMRequest);
                if (original is null || original.ClientRequestId != id) { Finding("request_identity"); continue; }
                if (original.StructuredOutputSchema is null) { Count("unstructured_request"); continue; }
                var findings = await OriginalFindingsAsync(campaign, id, original, ct);
                if (findings == 0) Count("valid_paired_response");
                else Finding(findings is null ? "missing_receipt_payload" : "original_response_schema");
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or InvalidDataException)
            {
                Finding("unreadable_original");
            }

            void Finding(string kind)
            {
                Count(kind);
                failures.Add((JsonNode)new JsonObject { ["requestFingerprint"] = PlanningGraphCompiler.Fingerprint(id), ["finding"] = kind });
            }
        }
        var totals = new JsonObject();
        foreach (var (kind, count) in counts) totals[kind] = count;
        return new() { ["campaign"] = campaign.Id, ["logicalRequests"] = requests.Count, ["receiptsWithoutRequest"] = receipts.Count,
            ["counts"] = totals, ["findings"] = failures, ["providerCalls"] = 0, ["appliedActions"] = 0 };

        void Count(string kind) => counts[kind] = counts.GetValueOrDefault(kind) + 1;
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
        var result = new JsonObject { ["run"] = runId, ["records"] = records, ["providerCalls"] = 0, ["appliedActions"] = 0 };
        if (session?.Construction?.Compact?.Progress is not null && session.RequestMeasurements is not null)
            result["progress"] = MeasureProgress(session);
        return result;
    }

    internal static JsonObject MeasureProgress(PlanningSession state)
    {
        var completed = state.RequestMeasurements!.Where(row => row.Admission == "admitted" && row.Result == "complete").ToArray();
        var measured = completed.Where(row => row.Transitions is { Count: > 0 }).ToArray();
        var repeats = measured.Where(row => Signal(row, "repeated_strategy")).ToArray();
        var discovery = measured.Where(row => row.Phase == PlanningCompactConstruction.DiscoveryPurpose).ToArray();
        var marks = state.Construction!.Checkpoints.Select(checkpoint => checkpoint.Progress).ToArray();
        var complete = marks.All(mark => mark is not null);
        return new()
        {
            ["progressPolicy"] = state.Request.Options["diagnostic_progress_policy"]?.DeepClone(),
            ["nonproductiveTarget"] = state.Construction!.Limits.MaxNonProductiveModelCalls,
            ["completedMeasurements"] = completed.Length, ["withTransitions"] = measured.Length,
            ["discoveryCalls"] = discovery.Length,
            ["discoveryWithNewEvidence"] = discovery.Count(row => row.Transitions!.Any(change => change.NewEvidence > 0)),
            ["selectedContractCalls"] = measured.Count(row => Signal(row, "new_selected_contract")),
            ["prerequisiteBindingCalls"] = measured.Count(row => Signal(row, "prerequisite_bound")),
            ["satisfiedDependencyCalls"] = measured.Count(row => Signal(row, "dependency_satisfied")),
            ["acceptedExecutableContributions"] = complete ? marks.Count(mark => mark!.NewBehaviors > 0) : null,
            ["publicBindingChanges"] = complete ? marks.Sum(mark => mark!.ChangedPublicBindings) : null,
            ["closedObligations"] = complete ? marks.Sum(mark => mark!.NewlyClosedRequirements) : null,
            // Only the separate scenario oracle can supply this observation.
            ["deliverableVerified"] = null,
            ["administrativeReads"] = measured.Count(row => Signal(row, "evidence_consultation") &&
                row.Transitions!.All(change => change.Kind == "administrative")),
            ["repeatedCalls"] = repeats.Length,
            ["repeatedInputTokens"] = repeats.All(row => row.InputTokens.HasValue) ? repeats.Sum(row => row.InputTokens) : null,
            ["repeatedOutputTokens"] = repeats.All(row => row.OutputTokens.HasValue) ? repeats.Sum(row => row.OutputTokens) : null,
            ["effectiveCorrections"] = measured.Count(row => Signal(row, "effective_correction")),
            ["rejectedSteps"] = state.Construction.Compact!.RejectedSteps.Count,
            ["milestones"] = PlanningProgress.DeliveryIntervals(state)
        };
        static bool Signal(PlanningRequestMeasurement row, string signal) =>
            row.Transitions!.Any(change => change.Signals?.Contains(signal, StringComparer.Ordinal) == true);
    }

    private static async Task<(JsonObject Run, string SessionId)> OwnerAsync(BenchmarkCampaign campaign, string runId, CancellationToken ct)
    {
        var run = await campaign.LoadAsync("planning-evaluation-runs", runId, ct);
        if (run?["campaign"]?.ToString() != campaign.Id || run["run"]?.ToString() != runId ||
            run["session_id"]?.ToString() is not { } sessionId || !Guid.TryParseExact(sessionId, "N", out _))
            throw new InvalidDataException("A replay requires an exact owned Server run.");
        return (run, sessionId);
    }

    private static async Task<int?> OriginalFindingsAsync(BenchmarkCampaign campaign, string id, LLMRequest request, CancellationToken ct, Action<JsonNode>? observed = null)
    {
        var receipt = await campaign.LoadAsync("planning-evaluation-receipts", id, ct);
        if (receipt is null) return null;
        var body = receipt["json"] ?? (receipt["text"] is JsonValue text && text.TryGetValue<string>(out var stored)
            ? JsonNode.Parse(stored) : throw new InvalidDataException("A retained receipt has no original response body."));
        if (body is not null) observed?.Invoke(body);
        return PlanningModelCalls.ValidateResponseFindings(body, request.StructuredOutputSchema!).Count;
    }
}
