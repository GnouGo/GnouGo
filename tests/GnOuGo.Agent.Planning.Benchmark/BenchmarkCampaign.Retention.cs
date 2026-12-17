using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.AI.Core;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;
using GnOuGo.Planning.Examples;

internal sealed partial class BenchmarkCampaign
{
    private const string PermanentRetentionReason = "operator_retained_uncertain_planning";
    internal const string SingleHttp500Retention = "single-http-500";
    internal const string SingleHttp502Retention = "single-http-502";
    internal const string SingleHttp504Retention = "single-http-504";
    internal const string InterruptedProcessRetention = "interrupted-process";
    internal const string ExhaustedPlanningRetriesRetention = "exhausted-planning-retries";
    internal const string ExpiredPlanningAttemptRetention = "expired-unconfirmed-planning-attempt";
    internal const string ProviderBillingRetention = "provider-billing-rejection";
    internal const string UnstartedServerCostRetention = "unstarted-server-planning-cost";
    internal const string UnstartedPlanningRetention = "unstarted-planning-request";
    internal const string CancelledPlanningRetention = "cancelled-planning-request";
    internal const string RefusedBeforeCampaignRetention = "admission-refused-before-campaign-envelope";
    internal const string RefusedAfterCampaignPreparationRetention = "admission-refused-after-campaign-preparation";
    internal const string StorageFailureBeforeCampaignRetention = "storage-failure-before-campaign-envelope";
    internal const string CancelledBeforeCampaignRetention = "cancelled-before-campaign-envelope";

    internal async Task<JsonObject> InspectRetentionOriginalsAsync(string collection, string runKey, string requestId, CancellationToken ct = default)
    {
        if (collection is not ("planning-evaluation-runs" or SchemaPortabilityCampaign.Collection))
            throw new ArgumentException("Choose an existing benchmark planning-run collection.");
        var run = await LoadAsync(collection, runKey, ct) ?? throw new InvalidOperationException("No retained planning run.");
        var session = run["phase"]?.ToString() == "provider_probe" ? runKey : run["session"]?["request"]?["sessionId"]?.ToString();
        if (string.IsNullOrEmpty(session) || !requestId.StartsWith(session + ":", StringComparison.Ordinal))
            throw new InvalidOperationException("The original request does not belong to this run.");
        var identities = new List<(string Collection, string Key)>
        {
            (collection, runKey), ("planning-evaluation-requests", requestId), (BenchmarkHttpJournal.Collection, requestId),
            ("planning-evaluation-receipts", requestId), ("planning-evaluation-failures", requestId),
            ("planning-evaluation-session-policy", session), ("planning-evaluation-configuration", "http-retry-policy")
        };
        if (run["manifest"]?["cohort"]?.ToString() is { } cohort)
            identities.Add((SchemaPortabilityCampaign.Collection, cohort + "-manifest"));
        var originals = new JsonArray();
        foreach (var (owner, key) in identities)
        {
            var record = await Records.GetAsync(owner, "benchmark", Id + ":" + key, Author, ct);
            originals.Add(new JsonObject { ["collection"] = owner, ["key"] = key, ["exists"] = record is not null,
                ["sha256"] = record is null ? null : PlanningGraphCompiler.Fingerprint(record.Value),
                ["created_at"] = record?.CreatedAt, ["updated_at"] = record?.UpdatedAt });
        }
        return new() { ["campaign"] = Id, ["original_records"] = originals };
    }

    // Human-readable authorization evidence only. Prior closures never authorize a new one.
    internal async Task<JsonObject> InspectRetentionAuthorizationsAsync(CancellationToken ct = default)
    {
        var prefix = Id + ":";
        var retained = new JsonArray();
        foreach (var row in (await Records.ListAsync("planning-evaluation-closures", "benchmark", Author, ct))
            .Where(r => r.Key.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(r => r.CreatedAt))
        {
            var closure = JsonNode.Parse(row.Value)!.AsObject();
            if (closure["reason"]?.ToString() != PermanentRetentionReason) continue;
            ValidatePermanentClosure(closure, row.Key[prefix.Length..]);
            retained.Add(new JsonObject { ["request_id"] = row.Key[prefix.Length..],
                ["operator"] = closure["operator"]?.DeepClone(), ["authorization"] = closure["authorization"]?.DeepClone(),
                ["authorization_hash"] = closure["authorization_hash"]?.DeepClone(),
                ["evidence_hash"] = closure["evidence_hash"]?.DeepClone(), ["retained_at"] = closure["retained_at"]?.DeepClone() });
        }
        var configurationKeys = new JsonArray((await Records.ListAsync("planning-evaluation-configuration", "benchmark", Author, ct))
            .Where(r => r.Key.StartsWith(prefix, StringComparison.Ordinal))
            .Select(r => r.Key[prefix.Length..]).Order(StringComparer.Ordinal).Select(k => (JsonNode)JsonValue.Create(k)).ToArray());
        return new() { ["campaign"] = Id, ["prior_exact_authorizations"] = retained,
            ["configuration_record_keys"] = configurationKeys, ["grants_new_authority"] = false };
    }

    internal async Task<JsonObject?> ReadRunDispositionAsync(string runKey, string session, CancellationToken ct)
    {
        foreach (var record in await OwnedRecordsAsync("planning-evaluation-closures", ct))
        {
            var closure = JsonNode.Parse(record.Value)!.AsObject();
            if (closure["reason"]?.ToString() != PermanentRetentionReason ||
                closure["evidence"] is not JsonObject evidence || evidence["run_key"]?.ToString() != runKey ||
                evidence["run_collection"]?.ToString() != "planning-evaluation-runs" || evidence["session_id"]?.ToString() != session)
                continue;
            ValidatePermanentClosure(closure, record.Key[(Id.Length + 1)..]);
            return new JsonObject { ["outcome"] = closure["outcome"]?.DeepClone(),
                ["reason"] = evidence["retention_kind"]?.DeepClone(), ["retained_at"] = closure["retained_at"]?.DeepClone(),
                ["continuation_forbidden"] = closure["run_continuation_forbidden"]?.DeepClone() };
        }
        return null;
    }

    // Called before any continuation, approval, execution or new request in the abandoned session.
    internal async Task RequireRunNotRetainedAsync(string sessionId, CancellationToken ct = default)
    {
        foreach (var row in await OwnedRecordsAsync("planning-evaluation-closures", ct))
        {
            var closure = JsonNode.Parse(row.Value)!.AsObject();
            if (closure["reason"]?.ToString() != PermanentRetentionReason) continue;
            ValidatePermanentClosure(closure, row.Key[(Id.Length + 1)..]);
            var abandoned = closure["evidence"]!["session_id"]!.ToString();
            var kind = closure["evidence"]?["retention_kind"]?.ToString();
            var runtimeRoot = kind is RuntimeDiagnosticRetention or FinalizedSdkRetention or UnreceivedExecutionRetention ? closure["evidence"]?["run_key"]?.ToString() : null;
            if (kind is (FinalizedSdkRetention or UnreceivedExecutionRetention) && sessionId == closure["evidence"]?["execution_run_id"]?.ToString() ||
                sessionId == abandoned || sessionId == abandoned + "-execution" || sessionId == abandoned + "-copilot" ||
                runtimeRoot is not null && (sessionId == runtimeRoot || sessionId == runtimeRoot + "-execution" || sessionId == runtimeRoot + "-copilot"))
                throw new InvalidOperationException("This planning run is permanently retained as inconclusive and cannot be continued or executed.");
        }
    }

    internal async Task<JsonObject> InspectPermanentRetentionAsync(string collection, string runKey, string requestId, CancellationToken ct,
        string? retentionKind = null, string? workspace = null, string? sdkApiVersion = null)
    {
        ValidateRetentionKind(retentionKind);
        if (collection is not ("planning-evaluation-runs" or SchemaPortabilityCampaign.Collection))
            throw new ArgumentException("Choose an existing benchmark planning-run collection.");
        ArgumentException.ThrowIfNullOrWhiteSpace(runKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        if (await LoadAsync("planning-evaluation-closures", requestId, ct) is { } retained)
        {
            ValidatePermanentClosure(retained, requestId);
            if (retained["evidence"]?["run_collection"]?.ToString() != collection ||
                retained["evidence"]?["run_key"]?.ToString() != runKey ||
                retained["evidence"]?["retention_kind"]?.ToString() != retentionKind)
                throw new InvalidOperationException("The existing closure belongs to a different run or retention kind.");
            var inspection = retained.DeepClone().AsObject();
            inspection["already_retained"] = true;
            inspection["existing_closure_hash"] = Hash(retained);
            return inspection;
        }
        if (retentionKind is FinalizedSdkRetention or UnreceivedExecutionRetention)
        {
            var owner = await LoadAsync(collection, runKey, ct) ?? throw new InvalidOperationException("The exact Server run is missing.");
            await using var session = await OpenInterruptedServerAsync(owner, collection, runKey, workspace, ct);
            await using var execution = await OpenFinalizedExecutionAsync(owner, workspace!, ct);
            return retentionKind == UnreceivedExecutionRetention
                ? await InspectUnreceivedExecutionAsync(owner, session, execution.Run, requestId, ct)
                : await InspectFinalizedSdkAsync(owner, session, execution.Run, requestId, ct, sdkApiVersion);
        }
        if (retentionKind == ProviderProbeRetention)
            return await InspectProviderProbeRetentionAsync(collection, runKey, requestId, ct);
        if (retentionKind == RuntimeDiagnosticRetention)
            return await InspectRuntimeDiagnosticRetentionAsync(collection, runKey, requestId, ct);
        if (retentionKind is not (InterruptedProcessRetention or ExhaustedPlanningRetriesRetention or ExpiredPlanningAttemptRetention or ProviderBillingRetention or UnstartedPlanningRetention or UnstartedServerCostRetention or CancelledPlanningRetention) &&
            !UsesServerOnlyReservation(retentionKind))
            throw new InvalidOperationException("New closures require the active captured-transport retention mode; historical closures remain immutable.");
        var run = await LoadAsync(collection, runKey, ct) ?? throw new InvalidOperationException("No retained planning run.");
        var serverOnly = UsesServerOnlyReservation(retentionKind);
        var inspectServerHold = serverOnly || await InspectTerminalServerHoldAsync(run, requestId, retentionKind, ct);
        if ((retentionKind is InterruptedProcessRetention or UnstartedServerCostRetention || inspectServerHold) && run["host"]?.ToString() == "GnOuGo.Agent.Server")
        {
            await using var scope = await OpenInterruptedServerAsync(run, collection, runKey, workspace, ct);
            return await InspectInterruptedServerAsync(run, collection, runKey, requestId, scope, ct, retentionKind!);
        }
        if (retentionKind is UnstartedServerCostRetention or ExpiredPlanningAttemptRetention or ProviderBillingRetention) throw new InvalidOperationException("A stopped Server planning owner is required.");
        if (serverOnly) throw new InvalidOperationException("Server-only reservation retention requires the original Server run.");
        var state = ReadCurrentSession(run["session"]);
        var pending = state.PendingCall;
        var interrupted = retentionKind == InterruptedProcessRetention;
        var unstarted = retentionKind == UnstartedPlanningRetention;
        var cancelled = retentionKind == CancelledPlanningRetention;
        var result = run["result"] as JsonObject;
        if (state.SchemaVersion != 11 || state.Request.TenantId != "benchmark" ||
            state.Status != (interrupted ? PlanningStatus.Generating : cancelled ? PlanningStatus.Cancelled : PlanningStatus.Stopped) ||
            state.Construction is null || pending is null || pending.Id != requestId ||
            pending.Purpose is not ("construction_intent" or "construction_select" or "construction_implementation" or "construction_discovery" or
                "construction_draft" or "construction_local_judge" or "construction_global_judge" or "replan") ||
            pending.Request.ClientRequestId != requestId || !requestId.StartsWith(state.Request.SessionId + ":", StringComparison.Ordinal) ||
            pending.Request.Tools is { Count: > 0 } || pending.Request.MaxTokens is not > 0 ||
            !interrupted && !cancelled && !state.Diagnostics.Any(d => d.Code == "MODEL_DISPATCH_UNVERIFIABLE" ||
                retentionKind == ExhaustedPlanningRetriesRetention && d.Code is ("MODEL_REQUEST_REJECTED" or ErrorCodes.LlmBudgetExceeded) ||
                unstarted && d.Code == ErrorCodes.LlmBudgetExceeded) ||
            state.Yaml is not null || state.ApprovedHash is not null || state.ApprovalReview is not null || state.SavedAgentId is not null ||
            run["artifact_hash"] is not null || run["execution_id"] is not null || run["execution_run_id"] is not null ||
            run["execution_started"] is not null || run["execution"] is not null ||
            (interrupted
                ? run["result"] is not null ||
                  run["final_review"]?.GetValue<bool>() == true ||
                  state.Phase != (pending.Purpose == "replan" ? PlanningPhase.Replanning : pending.Purpose) ||
                  run["response_measurements"]?[requestId] is not null || run["usage_receipts"]?[requestId] is not null ||
                  run["first_proposal"]?["request_id"]?.ToString() == requestId
                : result is null || result["execution_correct"]?.GetValue<bool>() == true ||
                  result["execution_oracle"]?.GetValue<bool>() == true ||
                  result["execution_variants"] is JsonArray { Count: > 0 } ||
                  collection == SchemaPortabilityCampaign.Collection &&
                    (runKey != "run:" + state.Request.SessionId || result["status"]?.ToString() != "stopped" ||
                     result["execution_status"]?.ToString() != "not_started")))
            throw new InvalidOperationException("Permanent retention requires the exact unexecuted, tool-free uncertain planning request in its selected terminal or interrupted mode.");
        if (cancelled && (collection != "planning-evaluation-runs" || run["host"]?.ToString() != "GnOuGo.Agent.Server" ||
            string.IsNullOrWhiteSpace(run["provider"]?.ToString()) || string.IsNullOrWhiteSpace(run["model"]?.ToString()) ||
            run["session_id"]?.ToString() != state.Request.SessionId || result?["status"]?.ToString() != PlanningStatus.Cancelled ||
            result["execution_status"]?.ToString() != "not_started" || run["provider"]?.ToString() != pending.Request.Provider ||
            run["model"]?.ToString() != pending.Request.Model ||
            state.Request.Options["captured_model_metadata"]?["provider"]?.ToString() != run["provider"]?.ToString() ||
            state.Request.Options["captured_model_metadata"]?["model"]?.ToString() != run["model"]?.ToString()))
            throw new InvalidOperationException("Cancelled retention requires the exact unexecuted Server session and captured deployment.");
        var request = await LoadAsync("planning-evaluation-requests", requestId, ct);
        var journal = await LoadAsync(BenchmarkHttpJournal.Collection, requestId, ct);
        var failure = await LoadAsync("planning-evaluation-failures", requestId, ct);
        var policy = await LoadAsync("planning-evaluation-session-policy", state.Request.SessionId, ct);
        var retry = await LoadAsync("planning-evaluation-configuration", "http-retry-policy", ct);
        if (journal?["usage"] is not null || await LoadAsync("planning-evaluation-receipts", requestId, ct) is not null)
            throw new InvalidOperationException("A response or usage receipt cannot be retained as unexecuted uncertainty.");
        var accounting = await BenchmarkHttpJournal.AccountingAsync(this, requestId, ct: ct);
        var campaignCeiling = await CostCeilingAsync(ct);
        _ = PlanningTokenThresholds.Advisory(state.Request);
        var unfundedRetry = retentionKind == ExhaustedPlanningRetriesRetention
            ? UnfundedRetryEvidence(journal, failure, accounting, campaignCeiling) : null;
        if (request is null || !JsonNode.DeepEquals(request, JsonSerializer.SerializeToNode(pending.Request, PlanningJsonContext.Default.LLMRequest)) ||
            policy?["construction_review_headroom"]?.GetValue<int>() is not > 0 || retry is null ||
            policy["max_physical_attempts"]?.GetValue<int>() != Math.Min(state.Request.MaxModelCalls, PlanningBudgetOptions.Parse(state.Request.Options)?.MaxCalls ?? state.Request.MaxModelCalls) ||
            policy["max_input_tokens"]?.GetValue<int>() != state.Request.Generation.MaxInputTokensPerRequest ||
            policy["max_output_tokens"]?.GetValue<int>() != state.Request.Generation.MaxOutputTokens ||
            policy["max_corrections"]?.GetValue<int>() != state.Request.MaxReplanAttempts ||
            policy["planning_format"]?.GetValue<int>() != 11 ||
            !JsonNode.DeepEquals(policy["construction_limits"], state.Request.Options["construction_limits"]) ||
            !JsonNode.DeepEquals(policy[PlanningTokenThresholds.OptionName], state.Request.Options[PlanningTokenThresholds.OptionName]) ||
            !MatchesCapturedTokenAuthority(state.Request, journal?["effective_transport_policy"] as JsonObject) ||
            !JsonNode.DeepEquals(policy[PlanningTokenThresholds.OptimizationOptionName], state.Request.Options[PlanningTokenThresholds.OptimizationOptionName]) ||
            !JsonNode.DeepEquals(journal?["effective_transport_policy"]?[PlanningTokenThresholds.OptimizationOptionName], state.Request.Options[PlanningTokenThresholds.OptimizationOptionName]) ||
            journal?["transport"]?["Attempts"] is not JsonArray attempts ||
            (unstarted ? attempts.Count != 0 : attempts.Count is < 1 or > 3) ||
            !unstarted && attempts[0]?["Id"]?.ToString() is not { Length: > 0 } ||
            (interrupted
                ? failure is not null || !MatchesInterruptedPlanning(state, policy, journal, attempts)
                : !(cancelled ? MatchesCancelledPlanning(state, policy, journal, attempts, failure) :
                    MatchesCapturedPlanningFailure(state, policy, journal, attempts, failure, accounting, unstarted, unfundedRetry is not null, campaignCeiling))) ||
            journal["input_ceiling"]?.GetValue<long>() is not { } inputCeiling ||
            inputCeiling < (JsonSerializer.SerializeToUtf8Bytes(pending.Request, PlanningJsonContext.Default.LLMRequest).LongLength + 2) / 3 + 256 ||
            journal["output_ceiling"]?.GetValue<long>() is not { } outputCeiling || outputCeiling < pending.Request.MaxTokens ||
            journal["cost_ceiling_eur"]?.GetValue<decimal>() is not >= 0 ||
            !ValidRetainedQuote(journal["exchange_quote"] as JsonObject))
            throw new InvalidOperationException("Permanent retention requires matching unknown transport evidence and a complete unchanged reservation.");
        var source = (run["source"] ?? result?["source_commit"])?.ToString();
        string? configurationHash = null;
        string? manifestHash = null;
        if (cancelled)
        {
            var configurationId = run["campaign_configuration"]?.ToString();
            var amendment = configurationId is { Length: 64 } && configurationId.All(Uri.IsHexDigit)
                ? await LoadAsync("planning-evaluation-configuration", "configuration:" + configurationId, ct) : null;
            if (amendment?["configuration"] is not JsonObject configuration || configuration["provider"]?.ToString() != run["provider"]?.ToString() ||
                configuration["model"]?.ToString() != run["model"]?.ToString())
                throw new InvalidOperationException("The cancelled Server run has no matching immutable configuration.");
            configurationHash = Hash(configuration);
        }
        else if (interrupted && collection == SchemaPortabilityCampaign.Collection)
        {
            // Live workflow identity is already frozen in its exact manifest. Reading it
            // does not resume planning or invent a terminal failure after an interruption.
            var liveManifest = run["manifest"] as JsonObject;
            var cohort = liveManifest?["cohort"]?.ToString();
            var scenario = run["scenario"]?.ToString();
            var label = run["label"]?.ToString();
            var prefix = cohort + "-" + scenario + "-";
            if (runKey != "run:" + state.Request.SessionId || label != state.Request.SessionId ||
                scenario is not ("amazon" or "code") || string.IsNullOrEmpty(cohort) ||
                cohort.Length > 30 || !cohort.All(char.IsAsciiLetterOrDigit) ||
                label is null || !label.StartsWith(prefix, StringComparison.Ordinal) ||
                !int.TryParse(label[prefix.Length..], out var repetition) || repetition is < 1 or > 20 ||
                liveManifest?["planning_format"]?.GetValue<int>() != 11 ||
                liveManifest["production_sha"]?.ToString() != source || liveManifest["harness_sha"]?.ToString() != source ||
                await LoadAsync(SchemaPortabilityCampaign.Collection, cohort + "-manifest", ct) is not { } frozen ||
                !JsonNode.DeepEquals(liveManifest, frozen) ||
                liveManifest["planning_configuration"] is not JsonObject configuration ||
                !JsonNode.DeepEquals(configuration, LiveWorkflowEvaluation.FrozenPlanningConfiguration(state.Request)))
                throw new InvalidOperationException("The interrupted live workflow does not match its exact source, identity and frozen configuration.");
            configurationHash = Hash(configuration);
            manifestHash = Hash(liveManifest);
        }
        else if (interrupted)
        {
            // Corpus source/cohort identity exists in the durable key before a final result.
            // Reconstruct only that key, never a missing failure, response or workflow state.
            var parts = runKey.Split(':');
            if (parts.Length < 4 || parts[0].Length != 40 || !parts[0].All(Uri.IsHexDigit) ||
                parts[1] is not ("fixture" or "pilot" or "measured") ||
                state.Request.SessionId != PlanningGraphCompiler.Fingerprint(Id + ":" + runKey))
                throw new InvalidOperationException("The interrupted corpus identity does not match its original session.");
            var index = 2;
            var arm = parts[index] is "judge" or "defaults" ? parts[index++] : null;
            string? cohort = null;
            if (parts[index] == "cohort")
            {
                if (++index >= parts.Length) throw new InvalidOperationException("The original corpus cohort is incomplete.");
                cohort = PlanningBenchmarkMeasurements.Cohort(["--cohort", parts[index++]]);
            }
            if (index + 2 != parts.Length || parts[index] != state.Request.Name ||
                !int.TryParse(parts[index + 1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var repetition) ||
                repetition is < 1 or > 20 || runKey != PlanningBenchmarkMeasurements.CorpusRunKey(parts[0], parts[1], arm, cohort, state.Request.Name, repetition) ||
                source is not null && source != parts[0])
                throw new InvalidOperationException("The interrupted corpus source, case or repetition changed.");
            source = parts[0];
            var configuration = await LoadAsync("planning-evaluation-configuration",
                "corpus-settings:" + source + ":" + parts[1] + ":" + (arm ?? "control") + (cohort is null ? "" : ":cohort:" + cohort), ct);
            if (configuration is null || !JsonNode.DeepEquals(configuration, PlanningBenchmarkMeasurements.Configuration(state.Request)))
                throw new InvalidOperationException("The interrupted corpus settings do not match the frozen configuration.");
            configurationHash = Hash(configuration);
        }
        if (source is null || source.Length != 40 || !source.All(Uri.IsHexDigit))
            throw new InvalidOperationException("The original source identity is required.");
        if (run["source"] is not null && result?["source_commit"] is not null && run["source"]!.ToString() != result?["source_commit"]!.ToString() ||
            run["manifest"] is JsonObject manifest &&
                (manifest["production_sha"]?.ToString() != source || manifest["harness_sha"]?.ToString() != source))
            throw new InvalidOperationException("The retained source and run manifest disagree.");
        if (journal["effective_transport_policy"] is JsonObject effective &&
            (journal["effective_transport_policy_hash"]?.ToString() != Hash(effective) ||
             effective["allow_http_recovery"]?.GetValue<bool>() != true || effective["version"]?.GetValue<int>() != 2))
            throw new InvalidOperationException("The issued transport policy permits recovery; this terminal operator cannot reinterpret it.");
        if (journal["effective_transport_policy"] is null && journal["effective_transport_policy_hash"] is not null ||
            journal["effective_transport_policy"] is not JsonObject)
            throw new InvalidOperationException("The captured effective transport policy is missing.");
        var evidence = new JsonObject
        {
            ["version"] = 1, ["campaign"] = Id, ["tenant"] = "benchmark", ["run_collection"] = collection,
            ["run_key"] = runKey, ["session_id"] = state.Request.SessionId, ["revision"] = state.Revision,
            ["request_id"] = requestId, ["phase"] = pending.Purpose, ["source"] = source,
            ["run_hash"] = Hash(run), ["request_hash"] = Hash(request), ["http_journal_hash"] = Hash(journal),
            ["failure_hash"] = failure is null ? null : Hash(failure), ["session_policy_hash"] = Hash(policy),
            ["campaign_retry_policy_hash"] = Hash(retry),
            ["financial_admission_hash"] = Hash(new JsonObject { ["input_ceiling"] = inputCeiling, ["output_ceiling"] = outputCeiling,
                ["cost_ceiling_eur"] = journal["cost_ceiling_eur"]!.DeepClone(), ["exchange_quote"] = journal["exchange_quote"]!.DeepClone() }),
            ["effective_transport_policy_hash"] = journal["effective_transport_policy"] is JsonObject transport ? Hash(transport) : null,
            ["transport_policy_evidence"] = journal["effective_transport_policy"] is null
                ? "retained_incremental_session_policy_and_original_source" : "captured_effective_request_policy",
            ["accounting"] = accounting
        };
        if (retentionKind is not null) evidence["retention_kind"] = retentionKind;
        if (unfundedRetry is not null) evidence["unfunded_retry_at_inspection"] = unfundedRetry;
        if (unstarted) evidence["outcome_evidence"] = "no_reserved_physical_attempt";
        if (cancelled)
        {
            evidence["outcome_evidence"] = "cancelled_reserved_attempt_without_persisted_outcome";
            evidence["source_evidence"] = "server_session_and_frozen_configuration";
            evidence["configuration_hash"] = configurationHash;
        }
        if (interrupted)
        {
            evidence.Remove("failure_hash");
            evidence["outcome_evidence"] = "reserved_attempt_without_persisted_outcome";
            evidence["source_evidence"] = manifestHash is null ? "corpus_key_and_frozen_configuration" : "live_manifest_and_frozen_configuration";
            evidence["configuration_hash"] = configurationHash;
            if (manifestHash is not null)
            {
                evidence["manifest_hash"] = manifestHash;
                evidence["request_accounting"] = LiveCampaignEvidence.Summarize([journal]);
            }
        }
        return new() { ["evidence"] = evidence, ["evidence_hash"] = Hash(evidence), ["outcome"] = "inconclusive",
            ["reservation_retained"] = true, ["request_replay_forbidden"] = true, ["run_continuation_forbidden"] = true };
    }

    // The caller holds the campaign lease. Inspect is read-only; apply publishes exactly one
    // immutable closure. Neither path constructs a provider, alters evidence or settles usage.
    internal async Task<JsonObject> ApplyPermanentRetentionAsync(string collection, string runKey, string requestId,
        string expectedEvidenceHash, string operatorIdentity, string authorization, CancellationToken ct, string? retentionKind = null, string? workspace = null, string? sdkApiVersion = null)
    {
        ValidateRetentionKind(retentionKind);
        ArgumentException.ThrowIfNullOrWhiteSpace(operatorIdentity);
        ArgumentException.ThrowIfNullOrWhiteSpace(authorization);
        if (operatorIdentity.Length > 256 || authorization.Length > 4096 ||
            expectedEvidenceHash.Length != 64 || !expectedEvidenceHash.All(Uri.IsHexDigit))
            throw new ArgumentException("Bounded operator authorization and an exact evidence hash are required.");
        var authorizationHash = Hash(new JsonObject { ["operator"] = operatorIdentity, ["authorization"] = authorization });
        if (await LoadAsync("planning-evaluation-closures", requestId, ct) is { } existing)
        {
            ValidatePermanentClosure(existing, requestId);
            if (existing["reason"]?.ToString() != PermanentRetentionReason ||
                existing["evidence_hash"]?.ToString() != expectedEvidenceHash ||
                existing["authorization_hash"]?.ToString() != authorizationHash ||
                existing["evidence"]?["run_collection"]?.ToString() != collection ||
                existing["evidence"]?["run_key"]?.ToString() != runKey ||
                existing["evidence"]?["retention_kind"]?.ToString() != retentionKind)
                throw new InvalidOperationException("The existing closure is immutable and does not match this authorization.");
            return existing;
        }
        var run = await LoadAsync(collection, runKey, ct);
        var inspectServerHold = UsesServerOnlyReservation(retentionKind) || run is not null && await InspectTerminalServerHoldAsync(run, requestId, retentionKind, ct);
        var serverRun = retentionKind is InterruptedProcessRetention or FinalizedSdkRetention or UnreceivedExecutionRetention or UnstartedServerCostRetention || inspectServerHold ? run : null;
        await using var serverScope = serverRun?["host"]?.ToString() == "GnOuGo.Agent.Server"
            ? await OpenInterruptedServerAsync(serverRun, collection, runKey, workspace, ct) : null;
        await using var execution = retentionKind is (FinalizedSdkRetention or UnreceivedExecutionRetention) && serverScope is not null
            ? await OpenFinalizedExecutionAsync(serverRun!, workspace!, ct) : null;
        var inspected = execution is not null && retentionKind == UnreceivedExecutionRetention
            ? await InspectUnreceivedExecutionAsync(serverRun!, serverScope!, execution.Run, requestId, ct)
            : execution is not null ? await InspectFinalizedSdkAsync(serverRun!, serverScope!, execution.Run, requestId, ct, sdkApiVersion)
            : serverScope is null ? await InspectPermanentRetentionAsync(collection, runKey, requestId, ct, retentionKind)
            : await InspectInterruptedServerAsync(serverRun!, collection, runKey, requestId, serverScope, ct, retentionKind!);
        if (inspected["evidence_hash"]?.ToString() != expectedEvidenceHash)
            throw new InvalidOperationException("Retention evidence changed; inspect and review the exact current evidence.");
        var closure = inspected.DeepClone().AsObject();
        closure["reason"] = PermanentRetentionReason;
        closure["operator"] = operatorIdentity; closure["authorization"] = authorization;
        closure["authorization_hash"] = authorizationHash;
        closure["retained_at"] = DateTimeOffset.UtcNow.ToString("O");
        if (retentionKind is FinalizedSdkRetention or UnreceivedExecutionRetention or RefusedAfterCampaignPreparationRetention or ExhaustedPlanningRetriesRetention) ValidatePermanentClosure(closure, requestId);
        await SaveAsync("planning-evaluation-closures", requestId, closure, ct);
        return closure;
    }

    private async Task<bool> InspectTerminalServerHoldAsync(JsonObject run, string requestId, string? retentionKind, CancellationToken ct) =>
        retentionKind is (CancelledPlanningRetention or ExhaustedPlanningRetriesRetention or ExpiredPlanningAttemptRetention or ProviderBillingRetention) &&
        (run["session"]?["request"]?["options"]?[PlanningApplicationBudget.OptionName]?["diagnosticFunding"] is JsonObject ||
         retentionKind == CancelledPlanningRetention &&
         (await LoadAsync(BenchmarkHttpJournal.Collection, requestId, ct))?["transport"]?["Attempts"] is JsonArray { Count: 0 });

    private void ValidatePermanentClosure(JsonObject closure, string requestId)
    {
        if (closure["reason"]?.ToString() != PermanentRetentionReason ||
            closure["evidence"] is not JsonObject evidence || evidence["version"]?.GetValue<int>() != 1 ||
            !IsRetentionKind(evidence["retention_kind"]?.ToString()) ||
            evidence["retention_kind"]?.ToString() == FinalizedSdkRetention && !ValidFinalizedSdkEvidence(evidence) ||
            evidence["retention_kind"]?.ToString() == UnreceivedExecutionRetention && !ValidUnreceivedExecutionEvidence(evidence) ||
            evidence["retention_kind"]?.ToString() == ProviderProbeRetention && !ValidProviderProbeEvidence(evidence) ||
            evidence["retention_kind"]?.ToString() == RuntimeDiagnosticRetention && !ValidRuntimeDiagnosticEvidence(evidence) ||
            evidence["retention_kind"]?.ToString() == ProviderBillingRetention &&
                (!ValidInterruptedServerEvidence(evidence) || evidence["outcome_evidence"]?.ToString() != "provider_billing_rejection_without_usage" ||
                 evidence["source_evidence"]?.ToString() != "server_session_and_frozen_configuration" ||
                 evidence["application_reservation_in_campaign_http"]?.GetValue<bool>() != true ||
                 !JsonNode.DeepEquals(evidence["failure_hash"], evidence["cancellation_failure_hash"])) ||
            UsesServerOnlyReservation(evidence["retention_kind"]?.ToString()) && !ValidServerOnlyReservationEvidence(evidence) ||
            evidence["retention_kind"]?.ToString() == CancelledPlanningRetention &&
                (evidence["outcome_evidence"]?.ToString() != "cancelled_reserved_attempt_without_persisted_outcome" ||
                 evidence["source_evidence"]?.ToString() != "server_session_and_frozen_configuration" ||
                 evidence["configuration_hash"]?.ToString() is not { Length: 64 } cancelledConfiguration || !cancelledConfiguration.All(Uri.IsHexDigit) ||
                 evidence["failure_hash"]?.ToString() is not { Length: 64 } cancelledFailure || !cancelledFailure.All(Uri.IsHexDigit)) ||
            evidence["retention_kind"]?.ToString() == CancelledPlanningRetention && evidence.ContainsKey("retained_application_reservation_eur") &&
                (!ValidInterruptedServerEvidence(evidence) || !JsonNode.DeepEquals(evidence["failure_hash"], evidence["cancellation_failure_hash"])) ||
            evidence.ContainsKey("operator_cancellation_hash") &&
                (evidence["retention_kind"]?.ToString() != CancelledPlanningRetention ||
                 evidence["application_reservation_in_campaign_http"]?.GetValue<bool>() != true ||
                 evidence["operator_cancellation_hash"]?.ToString() is not { Length: 64 } markerHash || !markerHash.All(Uri.IsHexDigit)) ||
            evidence["retention_kind"]?.ToString() == ExpiredPlanningAttemptRetention &&
                (!ValidInterruptedServerEvidence(evidence) || evidence["outcome_evidence"]?.ToString() != "deadline_elapsed_without_attempt_outcome" ||
                 evidence["source_evidence"]?.ToString() != "server_session_and_frozen_configuration" ||
                 evidence["application_reservation_in_campaign_http"]?.GetValue<bool>() != true ||
                 !JsonNode.DeepEquals(evidence["failure_hash"], evidence["cancellation_failure_hash"])) ||
            evidence["retention_kind"]?.ToString() == ExhaustedPlanningRetriesRetention && evidence.ContainsKey("retained_application_reservation_eur") &&
                (!(evidence["outcome_evidence"]?.ToString() is "terminal_rejection_without_completion" or "terminal_structural_whitespace_without_completion"
                    ? ValidReceiptlessAttemptEvidence(evidence)
                    : ValidInterruptedServerEvidence(evidence) && evidence["outcome_evidence"]?.ToString() == "native_stream_timed_out_without_completion") ||
                 evidence["application_reservation_in_campaign_http"]?.GetValue<bool>() != true ||
                 !JsonNode.DeepEquals(evidence["failure_hash"], evidence["cancellation_failure_hash"])) ||
            evidence["retention_kind"]?.ToString() == UnstartedServerCostRetention &&
                (evidence["outcome_evidence"]?.ToString() != "session_limit_below_first_physical_reservation" ||
                 evidence["source_evidence"]?.ToString() != "server_session_and_frozen_configuration" ||
                 !ValidInterruptedServerEvidence(evidence) || !ExceedsCapturedPlanningCost(evidence["planning_cost_limit_eur"],
                    evidence["prior_measured_cost_eur"], evidence["attempt_cost_ceiling_eur"])) ||
            evidence["retention_kind"]?.ToString() == UnstartedPlanningRetention && evidence["outcome_evidence"]?.ToString() != "no_reserved_physical_attempt" ||
            evidence["retention_kind"]?.ToString() == InterruptedProcessRetention &&
                (evidence.ContainsKey("failure_hash") || evidence["outcome_evidence"]?.ToString() != "reserved_attempt_without_persisted_outcome" ||
                 !(evidence["run_collection"]?.ToString() == "planning-evaluation-runs" &&
                     evidence["source_evidence"]?.ToString() == "corpus_key_and_frozen_configuration" ||
                   evidence["run_collection"]?.ToString() == SchemaPortabilityCampaign.Collection &&
                     evidence["source_evidence"]?.ToString() == "live_manifest_and_frozen_configuration" &&
                     evidence["manifest_hash"]?.ToString() is { Length: 64 } manifestHash && manifestHash.All(Uri.IsHexDigit) ||
                   evidence["run_collection"]?.ToString() == "planning-evaluation-runs" &&
                     evidence["source_evidence"]?.ToString() == "server_session_and_frozen_configuration" && ValidInterruptedServerEvidence(evidence)) ||
                 evidence["configuration_hash"]?.ToString() is not { Length: 64 } configurationHash || !configurationHash.All(Uri.IsHexDigit)) ||
            evidence.ContainsKey("unfunded_retry_at_inspection") && evidence["unfunded_retry_at_inspection"] is not JsonObject ||
            evidence["unfunded_retry_at_inspection"] is JsonObject funding &&
                (evidence["retention_kind"]?.ToString() != ExhaustedPlanningRetriesRetention ||
                 funding["scope"]?.ToString() != "campaign_llm_budget" || funding["next_attempt_dispatch_started"]?.GetValue<bool>() != false ||
                 !JsonNode.DeepEquals(funding["retained_cost_upper_bound_eur"], evidence["accounting"]?["cost_upper_bound_eur"]) ||
                 funding["ceiling_eur"]?.GetValue<decimal>() is not > 0 ||
                 funding["retained_cost_upper_bound_eur"]?.GetValue<decimal>() is not >= 0 ||
                 funding["next_attempt_reservation_eur"]?.GetValue<decimal>() is not >= 0 ||
                 funding["mandatory_review_reserve_eur"]?.GetValue<decimal>() is not >= 0 || funding["external_reserve_eur"]?.GetValue<decimal>() is not >= 0 ||
                 !LLMUsageBudgetScope.CostSumExceeds(funding["ceiling_eur"]!.GetValue<decimal>(), funding["retained_cost_upper_bound_eur"]!.GetValue<decimal>(),
                     funding["next_attempt_reservation_eur"]!.GetValue<decimal>(), funding["mandatory_review_reserve_eur"]!.GetValue<decimal>(), funding["external_reserve_eur"]!.GetValue<decimal>())) ||
            evidence["campaign"]?.ToString() != Id || evidence["tenant"]?.ToString() != "benchmark" ||
            evidence["request_id"]?.ToString() != requestId ||
            evidence["session_id"]?.ToString() is not { Length: > 0 } sessionId ||
            !requestId.StartsWith(sessionId + (evidence["retention_kind"]?.ToString() switch
            { FinalizedSdkRetention => "-copilot:", UnreceivedExecutionRetention => "-execution:", _ => ":" }), StringComparison.Ordinal) ||
            closure["evidence_hash"]?.ToString() != (evidence["retention_kind"]?.ToString() == FinalizedSdkRetention ? FinalizedSdkEvidenceHash(evidence) : Hash(evidence)) ||
            closure["authorization_hash"]?.ToString() != Hash(new JsonObject
                { ["operator"] = closure["operator"]?.DeepClone(), ["authorization"] = closure["authorization"]?.DeepClone() }) ||
            string.IsNullOrWhiteSpace(closure["operator"]?.ToString()) || string.IsNullOrWhiteSpace(closure["authorization"]?.ToString()) ||
            closure["outcome"]?.ToString() != "inconclusive" ||
            closure["reservation_retained"]?.GetValue<bool>() != true ||
            closure["request_replay_forbidden"]?.GetValue<bool>() != true ||
            closure["run_continuation_forbidden"]?.GetValue<bool>() != true)
            throw new InvalidOperationException("The permanent retention record has invalid identity or evidence bindings.");
    }

    private static void ValidateRetentionKind(string? retentionKind)
    {
        if (!IsRetentionKind(retentionKind))
            throw new ArgumentException("Choose an exact supported permanent-retention kind.", nameof(retentionKind));
    }

    private static bool IsRetentionKind(string? kind) =>
        kind is null or SingleHttp500Retention or SingleHttp502Retention or SingleHttp504Retention or InterruptedProcessRetention or
            ExhaustedPlanningRetriesRetention or ExpiredPlanningAttemptRetention or ProviderBillingRetention or UnstartedPlanningRetention or UnstartedServerCostRetention or CancelledPlanningRetention or
            ProviderProbeRetention or RuntimeDiagnosticRetention or FinalizedSdkRetention or UnreceivedExecutionRetention || UsesServerOnlyReservation(kind);

    private static JsonObject? UnfundedRetryEvidence(JsonObject? journal, JsonObject? failure, JsonObject accounting, decimal ceiling)
    {
        if (failure?["stage"]?.ToString() != "dispatch" || failure["exception_type"]?.ToString() != "InvalidOperationException" ||
            new[] { "kind", "status_code", "safe_provider_code", "retryable", "attempt_count", "retry_exhausted", "retry_after_ms" }.Any(key => failure[key] is not null) ||
            journal?["transport"]?["Attempts"] is not JsonArray { Count: > 0 } attempts ||
            attempts.Any(a => a?["Status"]?.GetValue<int>() is not (429 or 500 or 502 or 503 or 504) ||
                a["Failure"] is not null || !IsRetainedErrorOnlyBody(a["Body"]?.ToString()))) return null;
        var upper = accounting["cost_upper_bound_eur"]!.GetValue<decimal>();
        var next = journal["cost_ceiling_eur"]?.GetValue<decimal>();
        var reviews = journal["construction_review_cost_headroom_eur"]?.GetValue<decimal>() ?? 0;
        var external = journal["effective_transport_policy"]?["retained_external_reservations_eur"]?.GetValue<decimal>() ?? 0;
        if (ceiling <= 0 || next is not >= 0 || reviews < 0 || external < 0 ||
            !LLMUsageBudgetScope.CostSumExceeds(ceiling, upper, next.Value, reviews, external)) return null;
        // Current funding proof, not an invented historical exception message.
        return new() { ["scope"] = "campaign_llm_budget", ["ceiling_eur"] = ceiling,
            ["retained_cost_upper_bound_eur"] = upper, ["next_attempt_reservation_eur"] = next,
            ["mandatory_review_reserve_eur"] = reviews, ["external_reserve_eur"] = external,
            ["next_attempt_dispatch_started"] = false };
    }

    private static bool MatchesCapturedTokenAuthority(PlanningRequest request, JsonObject? transport)
    {
        var original = request.Options[PlanningTokenThresholds.OptionName];
        var retained = transport?[PlanningTokenThresholds.OptionName];
        if (JsonNode.DeepEquals(original, retained)) return true;
        // Older Server bridges repeated token advisory authority already included
        // in the exact captured diagnostic grant. Verify that grant on both sides;
        // this cannot upgrade a strict/token-only session or change either record.
        return original is null && JsonNode.DeepEquals(retained, JsonValue.Create("advisory")) &&
            PlanningTokenThresholds.OptimizationAdvisory(request) &&
            JsonNode.DeepEquals(transport?[PlanningTokenThresholds.OptimizationOptionName], request.Options[PlanningTokenThresholds.OptimizationOptionName]);
    }

    private static bool MatchesCapturedElapsed(PlanningSession state, JsonObject policy)
    {
        var origin = policy["elapsed_limit_origin"]?.ToString();
        if (origin is null) return JsonNode.DeepEquals(policy["benchmark_planning_elapsed_ms"], state.Request.Options["benchmark_planning_elapsed_ms"]);
        if (origin != "captured_server_session_budget") return false;
        try
        {
            return PlanningBudgetOptions.Parse(state.Request.Options)?.MaxElapsed is { } elapsed && elapsed > TimeSpan.Zero &&
                policy["benchmark_planning_elapsed_ms"]?.GetValue<long>() == checked((long)elapsed.TotalMilliseconds) &&
                (state.Request.Options["benchmark_planning_elapsed_ms"] is null ||
                 JsonNode.DeepEquals(policy["benchmark_planning_elapsed_ms"], state.Request.Options["benchmark_planning_elapsed_ms"]));
        }
        catch (Exception error) when (error is ArgumentException or OverflowException or InvalidOperationException) { return false; }
    }

    private static bool MatchesCancelledPlanning(PlanningSession state, JsonObject policy, JsonObject journal, JsonArray attempts, JsonObject? failure)
        => failure?["stage"]?.ToString() == "dispatch" &&
            failure["exception_type"]?.ToString() is "OperationCanceledException" or "TaskCanceledException" &&
            new[] { "kind", "status_code", "safe_provider_code", "retryable", "attempt_count", "retry_exhausted", "retry_after_ms" }.All(key => failure[key] is null) &&
            MatchesInterruptedPlanning(state, policy, journal, attempts, allowCancelledAttempt: true);

    private static bool MatchesCapturedPlanningFailure(PlanningSession state, JsonObject policy, JsonObject journal, JsonArray attempts, JsonObject? failure, JsonObject accounting,
        bool unstarted = false, bool unfundedRetry = false, decimal? campaignCeiling = null, bool billingRejection = false, bool serverTerminalFailure = false)
    {
        var captured = PlanningTransportPolicies.Read(state.Request);
        var effective = journal["effective_transport_policy"] as JsonObject;
        var retry = effective?["effective_retry_policy"];
        var timedOutProgressCancellation = HasExhaustedTimeoutEvidence(captured, attempts, failure);
        var rejected = state.Diagnostics.Any(d => d.Code == "MODEL_REQUEST_REJECTED");
        var terminal = attempts.LastOrDefault();
        var rejectionStatus = failure?["status_code"]?.GetValue<int>();
        var matchedRejection = billingRejection ? rejected && attempts.Count == 1 && MatchesBillingRejection(terminal, failure) :
            terminal?["Status"]?.GetValue<int>() == rejectionStatus && (rejectionStatus, failure?["kind"]?.ToString()) switch
        {
            (400, "InvalidRequest") => true,
            (401, "Authentication") => rejected && attempts.Count == 1 && terminal?["ObservedStatus"]?.GetValue<int>() == 401 &&
                terminal["ResponseBodyComplete"]?.GetValue<bool>() == true && terminal["AssembledBody"] is null &&
                terminal["ProtocolComplete"]?.GetValue<bool>() != true && terminal["UsageKnown"]?.GetValue<bool>() != true,
            _ => false
        };
        var stalled = serverTerminalFailure && state.Diagnostics is [{ Code: "MODEL_OUTPUT_STALLED" }];
        if (!serverTerminalFailure && (billingRejection || rejected) && !matchedRejection) return false;
        if (captured is null || effective?["version"]?.GetValue<int>() != 2 ||
            !JsonNode.DeepEquals(policy[PlanningTransportPolicies.OptionName], state.Request.Options[PlanningTransportPolicies.OptionName]) ||
            !JsonNode.DeepEquals(effective["planning_transport_policy"], policy[PlanningTransportPolicies.OptionName]) ||
            !MatchesCapturedElapsed(state, policy) ||
            !JsonNode.DeepEquals(policy["llm_budget"], state.Request.Options["llm_budget"]) ||
            policy["planning_format"]?.GetValue<int>() != 11 ||
            state.PendingCall!.Request.UseBackgroundMode || !PlanningTransportPolicies.ReviewHeadroomValid(state.PendingCall.Request, state.Request) ||
            effective["disable_transport_retries"]?.GetValue<bool>() != state.PendingCall.Request.DisableTransportRetries ||
            retry?["MaxAttempts"]?.GetValue<int>() != (state.PendingCall.Request.DisableTransportRetries ? 1 : captured.MaxAttempts) ||
            retry["MaxUncertainRetries"]?.GetValue<int>() != captured.MaxUncertainRetries ||
            retry["AttemptTimeoutMilliseconds"]?.GetValue<int>() != captured.AttemptTimeoutMilliseconds ||
            retry["BaseDelayMilliseconds"]?.GetValue<int>() != captured.BaseDelayMilliseconds ||
            retry["MaxDelayMilliseconds"]?.GetValue<int>() != captured.MaxDelayMilliseconds ||
            retry["MaxTotalDelayMilliseconds"]?.GetValue<int>() != captured.MaxTotalDelayMilliseconds ||
            attempts.Count > retry["MaxAttempts"]!.GetValue<int>() ||
            failure?["stage"]?.ToString() != "dispatch" || !unstarted && !unfundedRetry && !timedOutProgressCancellation && !stalled && failure["attempt_count"]?.GetValue<int>() != attempts.Count ||
            attempts.Select(a => a?["Id"]?.ToString()).Distinct(StringComparer.Ordinal).Count() != attempts.Count ||
            attempts.Any(a => a?["Id"]?.ToString() is not { Length: > 0 } id || !id.StartsWith(state.PendingCall.Id + ":", StringComparison.Ordinal))) return false;
        if (serverTerminalFailure)
            return (rejected || stalled) && MatchesReceiptlessTerminal(state, captured, journal, attempts, failure, stalled);
        if (unstarted)
        {
            // AI.Core reserves an attempt before sending generation HTTP. Authentication
            // may fail earlier; the default exception count of one is not an attempt.
            // Preserve that failure verbatim without inferring its cause or a receipt.
            var noHttpFailure = failure["status_code"] is null &&
                (failure["kind"]?.ToString() == "Unknown" && failure["retryable"]?.GetValue<bool>() == false ||
                 failure["kind"]?.ToString() is "Transport" or "Timeout" && failure["retryable"]?.GetValue<bool>() == true);
            var upstreamFailure = failure["retryable"]?.GetValue<bool>() == true &&
                (failure["kind"]?.ToString() == "ServiceUnavailable" && failure["status_code"]?.GetValue<int>() is 500 or 502 or 503 ||
                 failure["kind"]?.ToString() == "Timeout" && failure["status_code"]?.GetValue<int>() == 504);
            var callHeadroomExhausted = failure["exception_type"]?.ToString() == "InvalidOperationException" &&
                new[] { "kind", "status_code", "safe_provider_code", "retryable", "attempt_count", "retry_exhausted", "retry_after_ms" }
                    .All(key => failure[key] is null) &&
                journal["session_attempt_limit"]?.GetValue<int>() is > 0 and var limit &&
                limit == policy["max_physical_attempts"]?.GetValue<int>() &&
                journal["construction_review_attempt_headroom"]?.GetValue<int>() is >= 0 and var reviews &&
                reviews == state.PendingCall.Request.RequiredReviewCalls &&
                checked(accounting["session_calls"]!.GetValue<long>() + 1 + reviews) > limit;
            return attempts.Count == 0 && journal["transport"]?["Fingerprint"]?.ToString() == "" &&
                journal["transport"]?["DelayMilliseconds"]?.GetValue<double>() == 0 &&
                (MatchesUnstartedFinancialRefusal(state, journal, failure, campaignCeiling) || callHeadroomExhausted || failure["exception_type"]?.ToString() == "LLMClientException" && (noHttpFailure || upstreamFailure) &&
                 failure["safe_provider_code"] is null && failure["retry_exhausted"]?.GetValue<bool>() == false &&
                 failure["attempt_count"]?.GetValue<int>() == 1 && failure["retry_after_ms"] is null);
        }
        for (var i = 0; i < attempts.Count; i++)
        {
            var attempt = attempts[i]!;
            if (attempt["Status"] is null)
            {
                if (i < attempts.Count - 1 && captured.Version == 2 &&
                    attempts.Take(i + 1).Count(a => a?["Status"] is null) <= captured.MaxUncertainRetries &&
                    attempt["RetryDecision"]?.ToString() == "abandoned; independent tool-free generation retry" &&
                    attempt["StartedAtUtc"] is not null && attempt["CompletedAtUtc"] is not null &&
                    attempt["Failure"]?.ToString() is "timeout" or "transport" &&
                    attempt["Body"] is null && attempt["AssembledBody"] is null && attempt["ProtocolComplete"]?.GetValue<bool>() != true &&
                    attempt["UsageKnown"]?.GetValue<bool>() != true && attempt["StreamFailure"] is null && attempt["ProviderErrorCode"] is null)
                    continue;
                return i == attempts.Count - 1 && attempt["Body"] is null && attempt["Failure"]?.ToString() is "timeout" or "transport" &&
                    (timedOutProgressCancellation || failure["status_code"] is null && failure["kind"]?.ToString() is "Timeout" or "Transport");
            }
            // A fully received nonretryable request rejection also exhausts the
            // captured policy. Retention preserves its unknown exposure; it never retries it.
            if (billingRejection || attempt["Status"]!.GetValue<int>() is 400 or 401)
                return i == attempts.Count - 1 && matchedRejection && attempt["Failure"] is null && IsRetainedErrorOnlyBody(attempt["Body"]?.ToString()) &&
                    failure["retryable"]?.GetValue<bool>() == false && failure["retry_exhausted"]?.GetValue<bool>() == false;
            if (attempt["Status"]!.GetValue<int>() is not (429 or 500 or 502 or 503 or 504) ||
                attempt["Failure"] is not null || !(IsRetainedErrorOnlyBody(attempt["Body"]?.ToString()) || IsCompletedGatewayError(attempt))) return false;
        }
        return unfundedRetry || failure["retry_exhausted"]?.GetValue<bool>() == true && failure["retryable"]?.GetValue<bool>() == true &&
            failure["status_code"]?.GetValue<int>() == attempts[^1]!["Status"]!.GetValue<int>() &&
            failure["kind"]?.ToString() is "RateLimited" or "ServiceUnavailable" or "Timeout";
    }

    // A historical cancelled progress write could mask the final provider timeout.
    // Its exception label alone proves nothing. The exact captured owner journal
    // must independently prove bounded terminal timeouts, no received completion,
    // and exhaustion. Keep the original exception and every hold unchanged.
    private static bool HasExhaustedTimeoutEvidence(PlanningTransportPolicy? policy, JsonArray attempts, JsonObject? failure)
    {
        if (policy is not { Version: 2, MaxUncertainRetries: > 0 } || attempts.Count < 2 ||
            attempts.Count > policy.MaxAttempts || attempts.Count <= policy.MaxUncertainRetries ||
            failure?["exception_type"]?.ToString() is not ("OperationCanceledException" or "TaskCanceledException") ||
            new[] { "kind", "status_code", "safe_provider_code", "retryable", "attempt_count", "retry_exhausted", "retry_after_ms" }
                .Any(key => failure[key] is not null)) return false;
        for (var index = 0; index < attempts.Count; index++)
        {
            var attempt = attempts[index];
            if (attempt is null || attempt["Failure"]?.ToString() != "timeout" ||
                attempt["Status"] is not null || attempt["Body"] is not null || attempt["AssembledBody"] is not null ||
                attempt["ProtocolComplete"]?.GetValue<bool>() == true || attempt["UsageKnown"]?.GetValue<bool>() == true ||
                attempt["StreamFailure"] is not null || attempt["ProviderErrorCode"] is not null ||
                attempt["ObservedStatus"]?.GetValue<int>() is not (null or >= 200 and < 300) ||
                attempt["StartedAtUtc"] is null || attempt["DeadlineAtUtc"] is null || attempt["CompletedAtUtc"] is null)
                return false;
            var started = attempt["StartedAtUtc"]!.GetValue<DateTimeOffset>();
            var deadline = attempt["DeadlineAtUtc"]!.GetValue<DateTimeOffset>();
            if (deadline <= started || deadline - started > TimeSpan.FromMilliseconds(policy.AttemptTimeoutMilliseconds) ||
                attempt["CompletedAtUtc"]!.GetValue<DateTimeOffset>() < deadline ||
                attempt["RetryDecision"]?.ToString() != (index == attempts.Count - 1
                    ? "blocked; captured retry allowance exhausted" : "abandoned; independent tool-free generation retry")) return false;
        }
        return attempts.Take(attempts.Count - 1).Any(a => a?["PartialBodyBase64"] is not null);
    }

    private static bool MatchesUnstartedFinancialRefusal(PlanningSession state, JsonObject journal, JsonObject failure, decimal? ceiling)
    {
        // Abandon only this exact zero-attempt request. No receipt, release or permission to replay is inferred.
        if (failure["exception_type"]?.ToString() != "InvalidOperationException" ||
            new[] { "kind", "status_code", "safe_provider_code", "retryable", "attempt_count", "retry_exhausted", "retry_after_ms" }.Any(key => failure[key] is not null) ||
            failure["budget_refusal"] is not JsonObject refusal) return false;
        return refusal["request_id"]?.ToString() == state.PendingCall!.Id &&
            refusal["scope"]?.ToString() == "campaign_llm_budget" && refusal["origin"]?.ToString() == "captured_campaign_ceiling" &&
            refusal["limit_kind"]?.ToString() == "estimated_cost" && refusal["estimated_cost_currency"]?.ToString() == "EUR" &&
            refusal["dispatch_status"]?.ToString() == "not_started" && refusal["attempt_dispatch_status"]?.ToString() == "not_started" &&
            refusal["denied_attempt_number"]?.GetValue<int>() == 1 && ceiling is > 0 &&
            refusal["allowance"]?.GetValue<decimal>() == ceiling && refusal["required_reservation"]?.GetValue<decimal>() > ceiling &&
            refusal["mandatory_review_reserve_eur"]?.GetValue<decimal>() == (journal["construction_review_cost_headroom_eur"]?.GetValue<decimal>() ?? 0m) &&
            refusal["retained_external_reservations_eur"]?.GetValue<decimal>() == (journal["effective_transport_policy"]?["retained_external_reservations_eur"]?.GetValue<decimal>() ?? 0m);
    }

    private static bool MatchesInterruptedPlanning(PlanningSession state, JsonObject policy, JsonObject journal, JsonArray attempts, bool allowEmptyTransport = false,
        bool allowCancelledAttempt = false)
    {
        var captured = PlanningTransportPolicies.Read(state.Request);
        var effective = journal["effective_transport_policy"] as JsonObject;
        var retry = effective?["effective_retry_policy"];
        if (captured is null || effective?["version"]?.GetValue<int>() != 2 ||
            !JsonNode.DeepEquals(policy[PlanningTransportPolicies.OptionName], state.Request.Options[PlanningTransportPolicies.OptionName]) ||
            !JsonNode.DeepEquals(effective["planning_transport_policy"], policy[PlanningTransportPolicies.OptionName]) ||
            !MatchesCapturedElapsed(state, policy) ||
            !JsonNode.DeepEquals(policy["llm_budget"], state.Request.Options["llm_budget"]) ||
            state.PendingCall!.Request.UseBackgroundMode || !PlanningTransportPolicies.ReviewHeadroomValid(state.PendingCall.Request, state.Request) ||
            effective["disable_transport_retries"]?.GetValue<bool>() != state.PendingCall.Request.DisableTransportRetries ||
            retry?["MaxAttempts"]?.GetValue<int>() != (state.PendingCall.Request.DisableTransportRetries ? 1 : captured.MaxAttempts) ||
            retry["AttemptTimeoutMilliseconds"]?.GetValue<int>() != captured.AttemptTimeoutMilliseconds ||
            retry["BaseDelayMilliseconds"]?.GetValue<int>() != captured.BaseDelayMilliseconds ||
            retry["MaxDelayMilliseconds"]?.GetValue<int>() != captured.MaxDelayMilliseconds ||
            retry["MaxTotalDelayMilliseconds"]?.GetValue<int>() != captured.MaxTotalDelayMilliseconds ||
            retry["MaxUncertainRetries"]?.GetValue<int>() != captured.MaxUncertainRetries || attempts.Count > retry["MaxAttempts"]!.GetValue<int>() ||
            attempts.Select(a => a?["Id"]?.ToString()).Distinct(StringComparer.Ordinal).Count() != attempts.Count ||
            attempts.Any(a => a?["Id"]?.ToString() is not { Length: > 0 } id || !id.StartsWith(state.PendingCall.Id + ":", StringComparison.Ordinal)) ||
            !(allowEmptyTransport && attempts.Count == 0 && journal["transport"]?["Fingerprint"]?.ToString() == "" &&
              journal["transport"]?["DelayMilliseconds"]?.GetValue<double>() == 0 ||
              journal["transport"]?["Fingerprint"]?.ToString() is { Length: 64 } fingerprint && fingerprint.All(Uri.IsHexDigit))) return false;
        if (attempts.Count == 0) return allowEmptyTransport;
        for (var index = 0; index < attempts.Count - 1; index++)
        {
            // Cancellation after an already journaled independent generation
            // must retain every unknown attempt. This grants no new retry and
            // does not reinterpret a partial response as a completion.
            if (allowCancelledAttempt && captured.Version == 2 &&
                attempts.Take(index + 1).Count(a => a?["Status"] is null) <= captured.MaxUncertainRetries &&
                MatchesAbandonedBeforeCancellation(attempts[index]!, attempts[index + 1]!)) continue;
            if (attempts[index]?["Status"]?.GetValue<int>() is not (429 or 500 or 502 or 503 or 504) ||
                attempts[index]?["Failure"] is not null || !IsRetainedErrorOnlyBody(attempts[index]?["Body"]?.ToString())) return false;
        }
        var last = attempts[^1]!;
        if (new[] { "Status", "Body", "AssembledBody", "RetryAfter", "NotBefore", "StreamFailure", "ProviderErrorCode", "TerminationStatus" }
                .Any(key => last[key] is not null) || last["ProtocolComplete"]?.GetValue<bool>() == true || last["UsageKnown"]?.GetValue<bool>() == true)
            return false;
        if (last["ContentType"] is not null || last["PartialBody"] is not null || last["PartialBodyBase64"] is not null || last["ObservedStatus"] is not null)
            return allowCancelledAttempt && MatchesNativePartial(journal, last);
        return
            (last["Failure"] is null || allowCancelledAttempt && last["Failure"]?.ToString() == "cancelled" &&
                last["RetryDecision"]?.ToString() == "cancelled; no retry" && last["ResponseBodyComplete"]?.GetValue<bool>() == false);
    }

    private static bool MatchesAbandonedBeforeCancellation(JsonNode attempt, JsonNode next)
        => attempt["Status"] is null && attempt["Body"] is null && attempt["AssembledBody"] is null &&
            attempt["ProtocolComplete"]?.GetValue<bool>() != true && attempt["UsageKnown"]?.GetValue<bool>() != true &&
            attempt["ResponseBodyComplete"]?.GetValue<bool>() == false &&
            attempt["StreamFailure"] is null && attempt["ProviderErrorCode"] is null && attempt["TerminationStatus"] is null &&
            attempt["Failure"]?.ToString() is "timeout" or "transport" &&
            attempt["RetryDecision"]?.ToString() == "abandoned; independent tool-free generation retry" &&
            attempt["StartedAtUtc"]?.GetValue<DateTimeOffset>() is { } started &&
            attempt["CompletedAtUtc"]?.GetValue<DateTimeOffset>() is { } completed && completed >= started &&
            next["StartedAtUtc"]?.GetValue<DateTimeOffset>() is { } nextStarted && nextStarted >= completed;

    private static bool MatchesNativePartial(JsonObject journal, JsonNode attempt, string failure = "cancelled", string retryDecision = "cancelled; no retry")
    {
        // Headers and incomplete native bytes are evidence to preserve, never a
        // completion, receipt or retry grant. All owner/cancellation checks still apply.
        var transport = journal["transport"]?["Transport"];
        if (attempt["Failure"]?.ToString() != failure || attempt["RetryDecision"]?.ToString() != retryDecision ||
            attempt["ResponseBodyComplete"]?.GetValue<bool>() != false || attempt["ObservedStatus"]?.GetValue<int>() is not (>= 200 and < 300) ||
            attempt["StartedAtUtc"] is null || attempt["CompletedAtUtc"] is null ||
            attempt["CompletedAtUtc"]!.GetValue<DateTimeOffset>() < attempt["StartedAtUtc"]!.GetValue<DateTimeOffset>() ||
            attempt["PartialBodyBase64"]?.ToString() is not { Length: > 0 } partial ||
            transport?["IsStreaming"]?.GetValue<bool>() != true || transport["EffectiveMode"]?.ToString() != "Streaming" ||
            !MediaTypeHeaderValue.TryParse(attempt["ContentType"]?.ToString(), out var contentType)) return false;
        var media = contentType.MediaType?.ToLowerInvariant();
        if (transport["Protocol"]?.ToString() switch
            {
                "OllamaChat" => media is not ("application/x-ndjson" or "application/ndjson"),
                LLMTransportResolver.ChatCompletions or LLMTransportResolver.Responses or LLMTransportResolver.Messages => media != "text/event-stream",
                _ => true
            }) return false;
        // Validate the retained byte encoding without interpreting partial model output.
        try
        {
            var bytes = Convert.FromBase64String(partial);
            return bytes.Length > 0 && (attempt["PartialBody"] is null ||
                attempt["PartialBody"]!.ToString() == System.Text.Encoding.UTF8.GetString(bytes));
        }
        catch (FormatException) { return false; }
    }

    private static bool IsCompletedGatewayError(JsonNode attempt)
    {
        if (attempt["Status"]?.GetValue<int>() != 502 || attempt["ObservedStatus"]?.GetValue<int>() != 502 ||
            attempt["ResponseBodyComplete"]?.GetValue<bool>() != true || attempt["AssembledBody"] is not null ||
            attempt["PartialBodyBase64"] is not null || attempt["ProtocolComplete"]?.GetValue<bool>() == true ||
            attempt["UsageKnown"]?.GetValue<bool>() == true || attempt["StreamFailure"] is not null ||
            !string.Equals(attempt["ContentType"]?.ToString().Split(';')[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase) ||
            attempt["Body"]?.ToString() is not { Length: > 0 and <= 65_536 } body) return false;
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 2 });
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object && root.EnumerateObject().Count() == 3 &&
                root.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(code.GetString()) &&
                root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(message.GetString()) &&
                root.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array && details.GetArrayLength() == 0;
        }
        catch (JsonException) { return false; }
    }

    private static bool IsRetainedErrorOnlyBody(string? body)
    {
        // A status code cannot exclude a model response or settle its usage.
        // Recognize only a bounded error envelope; unfamiliar bodies stay blocked.
        if (string.IsNullOrWhiteSpace(body) || body.Length > 65_536) return false;
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || ChatResponseParser.ExtractUsage(root) is not null) return false;
            if (!root.TryGetProperty("error", out var error))
            {
                var fields = root.EnumerateObject().ToArray();
                return fields.Length == 3 && fields.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() == 3 &&
                    fields.All(p => p.Name is "errorCode" or "errorMessage" or "errorDetail" &&
                        p.Value.ValueKind == JsonValueKind.String) &&
                    !string.IsNullOrWhiteSpace(root.GetProperty("errorCode").GetString()) &&
                    !string.IsNullOrWhiteSpace(root.GetProperty("errorMessage").GetString());
            }
            if (root.EnumerateObject().Count() != 1 || error.ValueKind != JsonValueKind.Object) return false;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in error.EnumerateObject())
                if (!names.Add(property.Name) || property.Name is not ("message" or "type" or "code" or "param") ||
                    property.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) return false;
            return error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(message.GetString());
        }
        catch (JsonException) { return false; }
    }

    private static string Hash(JsonObject value) => PlanningGraphCompiler.Fingerprint(value.ToJsonString());

    private static bool ValidRetainedQuote(JsonObject? quote)
    {
        try
        {
            return quote?["source_currency"]?.ToString() is { Length: 3 } currency && currency.All(c => c is >= 'A' and <= 'Z') &&
                quote["target_currency"]?.ToString() == "EUR" && quote["rate"]?.GetValue<decimal>() > 0 &&
                !string.IsNullOrWhiteSpace(quote["source"]?.ToString()) &&
                quote["as_of_utc"]?.GetValue<DateTimeOffset>() is { } asOf && asOf != default && asOf <= DateTimeOffset.UtcNow;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException) { return false; }
    }
}
