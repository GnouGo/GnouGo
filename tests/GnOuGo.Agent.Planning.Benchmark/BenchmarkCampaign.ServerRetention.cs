using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.AI.Core;
using GnOuGo.Agent.Server.Planning;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;
using GnOuGo.KeyVault.Core.Services;
using GnOuGo.Planning.Examples;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

internal sealed partial class BenchmarkCampaign
{
    private readonly Dictionary<string, (KeyVaultRecordMetadata Revision, string JournalHash, string? Reservation)> _verifiedRetainedHttp = new(StringComparer.Ordinal);

    private sealed record ServerRetentionScope(EfPlanningSessionStore Store, IDbContextFactory<PlanningDbContext> Contexts,
        FileStream Lease, string Session, string Directory) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Lease.DisposeAsync();
    }

    private async Task<ServerRetentionScope> OpenInterruptedServerAsync(JsonObject run, string collection, string runKey, string? workspace, CancellationToken ct)
    {
        if (collection != "planning-evaluation-runs" || run["run"]?.ToString() != runKey || run["campaign"]?.ToString() != Id ||
            runKey.Length is < 1 or > 70 || !runKey.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ||
            run["session_id"]?.ToString() is not { Length: > 0 and <= 128 } session ||
            !session.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') || workspace is null)
            throw new InvalidOperationException("An exact owned Server run and workspace are required for interrupted inspection.");
        var database = Path.Combine(workspace, ".GnOuGo", "data", "live-server", runKey, "planning.db");
        if (!File.Exists(database)) throw new InvalidOperationException("The retained Server index is unavailable.");
        var connection = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = database,
            Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly, Pooling = false };
        var contexts = new PooledDbContextFactory<PlanningDbContext>(new DbContextOptionsBuilder<PlanningDbContext>().UseSqlite(connection.ToString()).Options);
        var store = new EfPlanningSessionStore(contexts, Records);
        var lease = await PlanningSessionLease.TryAcquireAsync(contexts, "benchmark", session, ct)
            ?? throw new InvalidOperationException("The Server session still has an active owner; retention cannot race it.");
        return new(store, contexts, lease, session, Path.GetDirectoryName(database)!);
    }

    // A repair already has a finding before dispatch. Prove that finding against
    // the issued request, independently of the final transport diagnosis.
    internal static bool MatchesTerminalStall(PlanningSession state)
    {
        if (state.Diagnostics.LastOrDefault() != new PlanningDiagnostic("MODEL_OUTPUT_STALLED", "/", new StructuredOutputStalledException().Message))
            return false;
        if (state.Diagnostics.Count == 1) return true;
        if (state is not { Phase: PlanningPhase.Replanning, PendingCall: { Purpose: "replan" } call } ||
            state.Diagnostics is not [{ Required: true, BudgetFailure: null } prior, _] ||
            !prior.Code.StartsWith("CONSTRUCTION_", StringComparison.Ordinal)) return false;
        var issued = PlanningRepairPatch.RequestContext(PlanningModelCalls.CanonicalEvidenceRequest(call));
        return JsonNode.DeepEquals(issued["diagnostics"], PlanningJsonTransport.Diagnostics([prior]));
    }

    private async Task<JsonObject> InspectInterruptedServerAsync(JsonObject run, string collection, string runKey, string requestId,
        ServerRetentionScope scope, CancellationToken ct, string retentionKind)
    {
        var state = await scope.Store.ReadEvidenceAsync("benchmark", scope.Session, ct) ?? throw new InvalidOperationException("No exact Server session.");
        var pending = state.PendingCall;
        var cancelled = retentionKind is CancelledPlanningRetention or CancelledBeforeCampaignRetention;
        var refused = retentionKind is RefusedBeforeCampaignRetention or RefusedAfterCampaignPreparationRetention;
        var storageFailure = retentionKind == StorageFailureBeforeCampaignRetention;
        var planningCost = retentionKind == UnstartedServerCostRetention;
        var exhausted = retentionKind == ExhaustedPlanningRetriesRetention && PlanningApplicationBudget.DiagnosticFunding(state.Request) is not null;
        var rejection = exhausted && state.Diagnostics is [{ Required: true, Code: "MODEL_REQUEST_REJECTED" }];
        var stalled = exhausted && MatchesTerminalStall(state);
        var terminalFailure = rejection || stalled;
        var terminalTimeout = exhausted && !terminalFailure;
        var expired = retentionKind == ExpiredPlanningAttemptRetention;
        var billingRejected = retentionKind == ProviderBillingRetention;
        var stopped = refused || storageFailure || planningCost || exhausted || expired || billingRejected;
        var expectedStatus = stopped ? PlanningStatus.Stopped : cancelled ? PlanningStatus.Cancelled : PlanningStatus.Generating;
        if (stopped)
        {
            var matches = terminalFailure || (billingRejected ? state.Diagnostics is [{ Required: true, Code: "MODEL_REQUEST_REJECTED" }] :
                expired ? state.Diagnostics is [{ Required: true, Code: ErrorCodes.LlmBudgetExceeded,
                Message: "The captured planning deadline is exhausted.", BudgetFailure: null }] :
                terminalTimeout ? state.Diagnostics.Any(d => d.Required && d.Code == "MODEL_DISPATCH_UNVERIFIABLE") : storageFailure || planningCost
                ? state.Diagnostics is [{ Required: true, Code: "MODEL_DISPATCH_UNVERIFIABLE" }]
                : state.Diagnostics.Any(d => d.Required && d.Code is (ErrorCodes.LlmBudgetUnverifiable or ErrorCodes.LlmBudgetExceeded)
                    && d.BudgetFailure?.DispatchStatus == "not_started"));
            if (!matches || run["session"]?["revision"]?.GetValue<int>() != state.Revision ||
                run["session"]?["pendingCall"]?["id"]?.ToString() != requestId ||
                !JsonNode.DeepEquals(run["session"]?["diagnostics"], JsonSerializer.SerializeToNode(state.Diagnostics, PlanningJsonContext.Default.ListPlanningDiagnostic)))
                throw new InvalidOperationException("The retained request requires the exact stopped Server diagnosis.");
        }
        if (state.SchemaVersion != 11 || state.Request.TenantId != "benchmark" || state.Request.SessionId != scope.Session ||
            state.Status != expectedStatus ||
            (cancelled || stopped) && run["result"]?["status"]?.ToString() != expectedStatus ||
            state.Construction is null || pending is null || pending.Id != requestId ||
            pending.Request.ClientRequestId != requestId || !requestId.StartsWith(scope.Session + ":", StringComparison.Ordinal) ||
            pending.Purpose is not ("construction_intent" or "construction_select" or "construction_implementation" or "construction_discovery" or
                "construction_draft" or "construction_local_judge" or "construction_global_judge" or "replan") ||
            state.Phase != (pending.Purpose == "replan" ? PlanningPhase.Replanning : pending.Purpose) ||
            pending.Request.Tools is { Count: > 0 } || pending.Request.UseBackgroundMode || pending.Request.MaxTokens is not > 0 ||
            state.Yaml is not null || state.ApprovedHash is not null || state.ApprovalReview is not null || state.SavedAgentId is not null ||
            new[] { "artifact_hash", "execution_id", "execution_run_id", "execution_started", "execution", "final_review" }.Any(k => run[k] is not null) ||
            run["result"]?["execution_status"]?.ToString() != "not_started" || run["result"]?["execution_correct"]?.GetValue<bool>() != false ||
            run["provider"]?.ToString() != pending.Request.Provider || run["model"]?.ToString() != pending.Request.Model ||
            state.Request.Options["captured_model_metadata"]?["provider"]?.ToString() != pending.Request.Provider ||
            state.Request.Options["captured_model_metadata"]?["model"]?.ToString() != pending.Request.Model ||
            run["source"]?.ToString() is not { Length: 40 } source || !source.All(Uri.IsHexDigit))
            throw new InvalidOperationException("Retention requires an interrupted tool-free Server generation with no approved or executed artifact.");

        var request = await LoadAsync("planning-evaluation-requests", requestId, ct);
        var journal = await LoadAsync(BenchmarkHttpJournal.Collection, requestId, ct);
        var failure = await LoadAsync("planning-evaluation-failures", requestId, ct);
        var policy = await LoadAsync("planning-evaluation-session-policy", scope.Session, ct);
        var retry = await LoadAsync("planning-evaluation-configuration", "http-retry-policy", ct);
        var key = scope.Session + ":" + requestId;
        async Task<JsonObject?> ServerRecord(string owner, string recordKey)
        {
            var record = await Records.GetAsync(owner, "benchmark", recordKey, Author, ct);
            return record is null ? null : JsonNode.Parse(record.Value)!.AsObject();
        }
        var serverRequest = await ServerRecord("agent-planning-model-requests-v11", key);
        var serverHttp = await ServerRecord("agent-planning-model-http-v11", requestId);
        var budget = await ServerRecord("agent-planning-budgets-v11", scope.Session);
        // Check both authoritative receipt locations before interpreting any empty
        // attempt list. A body/usage requires ordinary exact recovery instead.
        var diagnosticCancellation = retentionKind == CancelledPlanningRetention && PlanningApplicationBudget.DiagnosticFunding(state.Request) is not null;
        var interruptedHeaders = (retentionKind == InterruptedProcessRetention || diagnosticCancellation) &&
            MatchesInterruptedHeaders(serverHttp?["transport"], journal?["transport"]);
        JsonObject? nativeCancellation = null;
        if (diagnosticCancellation && MatchesCancelledNativePartial(serverHttp?["transport"], journal))
        {
            nativeCancellation = await ServerRecord(PlanningSessionService.Cancellations, scope.Session);
            if (nativeCancellation?["requestId"]?.ToString() != requestId ||
                nativeCancellation?["revision"]?.GetValue<long>() != state.Revision - 1)
                throw new InvalidOperationException("The cancelled native response requires its exact operator cancellation marker.");
        }
        var timedOutAfterNativeProgress = terminalTimeout && MatchesStoppedNativeTimeout(serverHttp?["transport"], journal, failure, state.UpdatedAtUtc);
        var cancelledAttempt = interruptedHeaders || nativeCancellation is not null;
        if (expired && (!MatchesExpiredPlanningAttempt(state, serverHttp, journal, policy) ||
            await LoadAsync("planning-evaluation-retrieved-chat", requestId, ct) is not null))
            throw new InvalidOperationException("The captured deadline and single unanswered physical reservation must match.");
        if ((billingRejected || terminalFailure) && (serverHttp?["transport"] is not JsonObject wire || !JsonNode.DeepEquals(wire, journal?["transport"]) ||
            !MatchesToolFreePlanningPost(wire, pending.Request.Model) ||
            await LoadAsync("planning-evaluation-retrieved-chat", requestId, ct) is not null))
            throw new InvalidOperationException("The terminal failure requires identical owned transport and no recovered completion.");
        var hasPhysicalReservation = cancelledAttempt || timedOutAfterNativeProgress || expired || billingRejected || terminalFailure;
        var reservationCount = terminalFailure ? serverHttp?["reserved_attempts"]?.GetValue<int>() ?? 0 : 1;
        var retainUncovered = diagnosticCancellation || exhausted || expired || billingRejected;
        if (await LoadAsync("planning-evaluation-receipts", requestId, ct) is not null ||
            await ServerRecord("agent-planning-model-receipts-v11", key) is not null || journal?["usage"] is not null ||
            terminalTimeout && !timedOutAfterNativeProgress || serverHttp?["transport"] is not null && !hasPhysicalReservation)
            throw new InvalidOperationException("Received evidence or a physical transport record requires exact recovery/reconciliation.");
        if (UsesServerOnlyReservation(retentionKind))
            return await InspectServerOnlyReservationAsync(run, collection, runKey, requestId, scope, state, pending,
                serverRequest, serverHttp, budget, request, journal, failure, policy, retry, retentionKind, ct);
        var exactRequest = JsonSerializer.SerializeToNode(pending.Request, PlanningJsonContext.Default.LLMRequest);
        var input = JsonSerializer.SerializeToUtf8Bytes(pending.Request, PlanningJsonContext.Default.LLMRequest).Length;
        var capture = PlanningTransportPolicies.Read(state.Request);
        var attemptKey = requestId + ":attempt:1";
        var applicationHold = budget?["journaledAttempts"]?[attemptKey];
        var accounting = (billingRejected || terminalFailure) && journal is not null ? LiveCampaignEvidence.Summarize([journal]) :
            terminalTimeout ? await BenchmarkHttpJournal.AccountingAsync(this, requestId, ct: ct) : null;
        if (failure is null || request is null || !JsonNode.DeepEquals(request, exactRequest) || !JsonNode.DeepEquals(serverRequest, exactRequest) ||
            policy is null || retry is null || capture is null ||
            journal?["transport"]?["Attempts"] is not JsonArray attempts || reservationCount < 1 || attempts.Count != (hasPhysicalReservation ? reservationCount : 0) ||
            journal["effective_transport_policy"] is not JsonObject effective || journal["effective_transport_policy_hash"]?.ToString() != Hash(effective) ||
            !(exhausted || billingRejected ? MatchesCapturedPlanningFailure(state, policy, journal, attempts, failure, accounting!, billingRejection: billingRejected, serverTerminalFailure: terminalFailure) :
                MatchesInterruptedPlanning(state, policy, journal, attempts, allowEmptyTransport: true, allowCancelledAttempt: cancelledAttempt)) ||
            !MatchesCapturedTokenAuthority(state.Request, journal["effective_transport_policy"] as JsonObject) ||
            policy["planning_format"]?.GetValue<int>() != 11 || policy["construction_review_headroom"]?.GetValue<int>() is not > 0 ||
            policy["max_physical_attempts"]?.GetValue<int>() != state.Request.MaxModelCalls ||
            policy["max_input_tokens"]?.GetValue<int>() != state.Request.Generation.MaxInputTokensPerRequest ||
            policy["max_output_tokens"]?.GetValue<int>() != state.Request.Generation.MaxOutputTokens ||
            policy["max_corrections"]?.GetValue<int>() != state.Request.MaxReplanAttempts ||
            !JsonNode.DeepEquals(policy["construction_limits"], state.Request.Options["construction_limits"]) ||
            !JsonNode.DeepEquals(policy[PlanningTokenThresholds.OptimizationOptionName], state.Request.Options[PlanningTokenThresholds.OptimizationOptionName]) ||
            !JsonNode.DeepEquals(journal["effective_transport_policy"]?[PlanningTokenThresholds.OptimizationOptionName], state.Request.Options[PlanningTokenThresholds.OptimizationOptionName]) ||
            journal["input_ceiling"]?.GetValue<long>() is not { } campaignInput || campaignInput < input ||
            journal["output_ceiling"]?.GetValue<int>() != pending.Request.MaxTokens || !ValidRetainedQuote(journal["exchange_quote"] as JsonObject) ||
            !exhausted && !billingRejected && (failure["stage"]?.ToString() != "dispatch" || (planningCost || expired
                ? failure["exception_type"]?.ToString() != "WorkflowRuntimeException" || failure["previous_failures"] is not null
                : failure["exception_type"]?.ToString() is not ("TaskCanceledException" or "OperationCanceledException")) ||
                new[] { "kind", "status_code", "safe_provider_code", "retryable", "attempt_count", "retry_exhausted", "retry_after_ms" }.Any(k => failure[k] is not null)) ||
            serverHttp?["version"]?.GetValue<int>() != 1 || serverHttp["tenant"]?.ToString() != "benchmark" || serverHttp["session"]?.ToString() != scope.Session ||
            serverHttp["request_hash"]?.ToString() != Hash(request) || !JsonNode.DeepEquals(serverHttp["policy"], state.Request.Options[PlanningTransportPolicies.OptionName]) ||
            serverHttp["reserved_attempts"]?.GetValue<int>() != reservationCount || serverHttp["input_ceiling"]?.GetValue<int>() != input ||
            serverHttp["output_ceiling"]?.GetValue<int>() != pending.Request.MaxTokens ||
            budget?["uncertainCalls"]?.GetValue<int>() is not > 0 || applicationHold?["verifiedUsage"] is not null ||
            applicationHold?["inputTokenCeiling"]?.GetValue<int>() != input || applicationHold["outputTokenCeiling"]?.GetValue<int>() != pending.Request.MaxTokens ||
            applicationHold["reservedEstimatedCost"]?.GetValue<decimal>() is not > 0 || budget["estimatedCostCurrency"]?.ToString() != "EUR" ||
            journal["cost_ceiling_eur"]?.GetValue<decimal>() is not >= 0)
            throw new InvalidOperationException("The exact interrupted Server journals, cancellation failure and complete uncertain reservation do not match.");
        // These independently captured estimates can use different FX quotes.
        // With zero campaign attempts, retain the exact whole Server hold as an
        // external liability below; the campaign estimate does not cover it.
        var siblings = await InspectAccountedSiblingReservationsAsync(scope.Session, requestId, budget!, ct, pendingCount: reservationCount);
        await using var db = await scope.Contexts.CreateDbContextAsync(ct);
        var index = await db.Calls.AsNoTracking().SingleOrDefaultAsync(c => c.TenantId == "benchmark" && c.SessionId == scope.Session && c.RequestHash == requestId, ct);
        if (index?.PayloadKey != key || index.Status != "reserved") throw new InvalidOperationException("The exact Server request is not reserved in its owned index.");
        var configurationId = run["campaign_configuration"]?.ToString();
        var amendment = configurationId is { Length: 64 } && configurationId.All(Uri.IsHexDigit)
            ? await LoadAsync("planning-evaluation-configuration", "configuration:" + configurationId, ct) : null;
        if (amendment?["configuration"] is not JsonObject configuration || configuration["provider"]?.ToString() != pending.Request.Provider ||
            configuration["model"]?.ToString() != pending.Request.Model)
            throw new InvalidOperationException("The interrupted Server deployment has no matching immutable campaign configuration.");
        var evidence = new JsonObject
        {
            ["version"] = 1, ["campaign"] = Id, ["tenant"] = "benchmark", ["run_collection"] = collection, ["run_key"] = runKey,
            ["session_id"] = scope.Session, ["revision"] = state.Revision, ["request_id"] = requestId, ["phase"] = pending.Purpose, ["source"] = source,
            ["run_hash"] = Hash(run), ["request_hash"] = Hash(request), ["http_journal_hash"] = Hash(journal),
            ["session_policy_hash"] = Hash(policy), ["campaign_retry_policy_hash"] = Hash(retry), ["configuration_hash"] = Hash(configuration),
            ["retention_kind"] = retentionKind, ["source_evidence"] = "server_session_and_frozen_configuration",
            ["outcome_evidence"] = stalled ? "terminal_structural_whitespace_without_completion" :
                rejection ? "terminal_rejection_without_completion" : billingRejected ? "provider_billing_rejection_without_usage" :
                expired ? "deadline_elapsed_without_attempt_outcome" : terminalTimeout ? "native_stream_timed_out_without_completion" :
                cancelled ? "cancelled_reserved_attempt_without_persisted_outcome" : "reserved_attempt_without_persisted_outcome",
            ["dispatch_certainty"] = billingRejected || terminalFailure ? "started" : "unknown",
            ["server_session_hash"] = Hash(JsonSerializer.SerializeToNode(state, PlanningJsonContext.Default.PlanningSession)!.AsObject()),
            ["server_http_hash"] = Hash(serverHttp), ["server_budget_hash"] = Hash(budget), ["cancellation_failure_hash"] = Hash(failure),
            ["retained_application_reservation_eur"] = applicationHold["reservedEstimatedCost"]!.DeepClone(),
            ["application_reservation_in_campaign_http"] = false, ["accounting"] = accounting ?? await BenchmarkHttpJournal.AccountingAsync(this, requestId, ct: ct)
        };
        if (nativeCancellation is not null) evidence["operator_cancellation_hash"] = Hash(nativeCancellation);
        if (planningCost)
        {
            // Compare only known, settled calls from this planning owner with its immutable limit.
            // The original transport failure remains unattributed. The next attempt cannot fit.
            var sessionAccount = (await BenchmarkHttpJournal.AccountingAsync(this, ct: ct, includeSessions: true))["sessions"]!.AsArray()
                .SingleOrDefault(item => item?["sessionId"]?.ToString() == scope.Session);
            var opened = await ReadRecordAsync(BenchmarkHttpJournal.Collection, requestId, ct);
            if (opened is null || Records is not IKeyVaultRecordReader reader)
                throw new InvalidOperationException("The original journal timestamps are required.");
            var rows = await OwnedMetadataAsync(reader, BenchmarkHttpJournal.Collection, Id + ":" + scope.Session + ":", ct);
            if (rows.Any(row => row.Key != Id + ":" + requestId && row.UpdatedAt > opened.CreatedAt))
                throw new InvalidOperationException("Later session accounting cannot establish the earlier reservation.");
            var limit = effective["planning_cost_limit_eur"];
            var known = sessionAccount?["measuredUsageTariffEstimateEur"];
            var ceiling = journal["cost_ceiling_eur"];
            if (effective["enforce_session_limits"]?.GetValue<bool>() != true ||
                limit?.GetValue<decimal>() != PlanningBudgetOptions.Parse(state.Request.Options)?.MaxEstimatedCost?.Amount ||
                sessionAccount?["unresolvedAttempts"]?.GetValue<long>() != 0 ||
                sessionAccount["zeroAttemptRequests"] is not JsonArray { Count: 1 } zeros || zeros[0]?.ToString() != requestId ||
                journal["transport"]?["Fingerprint"]?.ToString() != "" || journal["transport"]?["RequestBody"] is not null ||
                !ExceedsCapturedPlanningCost(limit, known, ceiling))
                throw new InvalidOperationException("The next physical reservation must exceed the original planning limit with zero physical attempts.");
            evidence["outcome_evidence"] = "session_limit_below_first_physical_reservation";
            evidence["planning_cost_limit_eur"] = limit!.DeepClone();
            evidence["prior_measured_cost_eur"] = known!.DeepClone();
            evidence["attempt_cost_ceiling_eur"] = ceiling!.DeepClone();
            evidence["physical_attempts"] = 0;
        }
        if (hasPhysicalReservation)
        {
            var covered = LiveCampaignEvidence.Summarize([journal]);
            var reserved = covered["reserved_cost_eur"]?.GetValue<decimal>();
            var applicationReservation = applicationHold["reservedEstimatedCost"]!.GetValue<decimal>();
            if (covered["unknown_attempts"]?.GetValue<long>() != reservationCount || reserved is null ||
                !retainUncovered && reserved < applicationReservation)
                throw new InvalidOperationException("The interrupted HTTP attempt does not cover the complete application reservation.");
            evidence["application_reservation_in_campaign_http"] = true;
            evidence["exact_http_reservation_eur"] = reserved;
            if (terminalFailure)
            {
                var holds = ReceiptlessAttemptHolds(requestId, attempts, budget, input, pending.Request.MaxTokens!.Value, journal);
                evidence["attempt_reservations"] = holds;
                evidence["retained_application_reservation_eur"] = SumHolds(holds, "application_eur");
                evidence["uncovered_application_reservation_eur"] = SumHolds(holds, "uncovered_eur");
            }
            else if (retainUncovered)
                evidence["uncovered_application_reservation_eur"] = UncoveredApplicationReservation(applicationReservation, reserved.Value);
        }
        if (cancelled || exhausted || expired || billingRejected) evidence["failure_hash"] = Hash(failure);
        if (siblings.Count > 0) evidence["accounted_sibling_reservations"] = siblings;
        return new() { ["evidence"] = evidence, ["evidence_hash"] = Hash(evidence), ["outcome"] = "inconclusive",
            ["reservation_retained"] = true, ["request_replay_forbidden"] = true, ["run_continuation_forbidden"] = true };
    }

    private static bool MatchesBillingRejection(JsonNode? attempt, JsonObject? failure)
    {
        if (attempt?["Status"]?.GetValue<int>() != 429 || attempt["ObservedStatus"]?.GetValue<int>() != 429 ||
            attempt["FailurePhase"]?.ToString() != "provider_rejection" || attempt["ResponseBodyComplete"]?.GetValue<bool>() != true ||
            attempt["RetryDecision"]?.ToString() != "blocked; nonretryable outcome" ||
            attempt["SendInvokedAtUtc"] is null || attempt["CompletedAtUtc"] is null ||
            attempt["ProtocolComplete"]?.GetValue<bool>() == true || attempt["UsageKnown"]?.GetValue<bool>() == true ||
            new[] { "Failure", "PartialBody", "PartialBodyBase64", "AssembledBody", "ProviderResponseId", "TerminationStatus" }.Any(k => attempt[k] is not null) ||
            attempt["ReceiptRetrievals"] is not (null or JsonArray { Count: 0 }) ||
            failure?["kind"]?.ToString() != "QuotaOrBilling" || failure["status_code"]?.GetValue<int>() != 429 ||
            failure["failure_phase"]?.ToString() != "provider_rejection" || failure["previous_failures"] is not null ||
            failure["physical_request_id"]?.ToString() != attempt["Id"]?.ToString() ||
            attempt["ProviderRequestIdHash"]?.ToString() is not { Length: 64 } hash || !hash.All(char.IsAsciiHexDigit) ||
            failure["provider_request_id_sha256"]?.ToString() != hash ||
            failure["safe_provider_code"]?.ToString() is not ("credit_balance_exhausted" or "insufficient_quota" or "billing_hard_limit_reached") ||
            attempt["Body"]?.ToString() is not { } body || !IsRetainedErrorOnlyBody(body)) return false;
        return JsonNode.DeepEquals(JsonNode.Parse(body)?["error"]?["code"], failure["safe_provider_code"]);
    }

    internal static bool ExceedsCapturedPlanningCost(JsonNode? limit, JsonNode? measured, JsonNode? attempt)
        => limit?.GetValue<decimal>() is > 0 and var maximum && measured?.GetValue<decimal>() is >= 0 and var prior &&
            attempt?.GetValue<decimal>() is > 0 and var ceiling && LLMUsageBudgetScope.CostSumExceeds(maximum, prior, ceiling);

    internal static bool MatchesInterruptedHeaders(JsonNode? server, JsonNode? campaign)
        => server is JsonObject && JsonNode.DeepEquals(server, campaign) &&
            server["Attempts"] is JsonArray { Count: 1 } attempts && attempts[0] is JsonObject a &&
            a["Id"]?.ToString() is { Length: > 0 } && a["StartedAtUtc"] is not null && a["CompletedAtUtc"] is not null &&
            a["Failure"]?.ToString() == "cancelled" && a["FailurePhase"]?.ToString() == "response_headers" &&
            a["RetryDecision"]?.ToString() == "cancelled; no retry" && a["ResponseBodyComplete"]?.GetValue<bool>() == false &&
            new[] { "Status", "ObservedStatus", "ContentType", "Body", "AssembledBody", "PartialBody", "PartialBodyBase64",
                "ResponseId", "ProviderRequestId", "StreamFailure", "ProviderErrorCode", "TerminationStatus" }.All(k => a[k] is null) &&
            a["ProtocolComplete"]?.GetValue<bool>() != true && a["UsageKnown"]?.GetValue<bool>() != true;

    private static bool MatchesExpiredPlanningAttempt(PlanningSession state, JsonObject? server, JsonObject? journal, JsonObject? policy)
    {
        var funding = PlanningApplicationBudget.DiagnosticFunding(state.Request);
        var wire = journal?["transport"];
        var effective = journal?["effective_transport_policy"];
        if (funding is null || !JsonNode.DeepEquals(funding, policy?["diagnostic_funding"]) ||
            server is null || !server.ContainsKey("transport") || server["transport"] is not null ||
            server["deadline_utc"]?.GetValue<DateTimeOffset>() is not { } serverDeadline ||
            effective?["allow_http_recovery"]?.GetValue<bool>() != true ||
            effective["effective_retry_policy"]?["MaxUncertainRetries"]?.GetValue<int>() != 0 ||
            wire?["Attempts"] is not JsonArray { Count: 1 } attempts || attempts[0] is not JsonObject attempt ||
            attempt["StartedAtUtc"]?.GetValue<DateTimeOffset>() is not { } started ||
            attempt["DeadlineAtUtc"]?.GetValue<DateTimeOffset>() is not { } due ||
            started >= due || started >= serverDeadline || due > state.UpdatedAtUtc || serverDeadline > state.UpdatedAtUtc ||
            journal!["cost_ceiling_eur"]?.GetValue<decimal>() is not > 0 || !MatchesToolFreePlanningPost(wire, state.PendingCall!.Request.Model))
            return false;
        // Only the pre-send reservation is present. Any later transport observation belongs to exact reconciliation.
        return attempt.All(field => field.Value is null || field.Key is "Id" or "StartedAtUtc" or "DeadlineAtUtc");
    }

    private static bool MatchesToolFreePlanningPost(JsonNode wire, string? model)
    {
        if (wire["RequestMethod"]?.ToString() != "POST" || wire["Endpoint"]?.ToString() is not { Length: > 0 } endpoint ||
            wire["RequestBody"]?.ToString() is not { Length: > 0 } body ||
            !string.Equals(wire["Fingerprint"]?.ToString(), PlanningGraphCompiler.Fingerprint("POST\n" + endpoint + "\n" + body), StringComparison.OrdinalIgnoreCase))
            return false;
        var physical = JsonNode.Parse(body);
        return physical is JsonObject && physical["model"]?.ToString() == model &&
            physical["tools"] is null or JsonArray { Count: 0 } && physical["functions"] is null && physical["background"]?.GetValue<bool>() != true;
    }

    private static bool MatchesStoppedNativeTimeout(JsonNode? server, JsonObject? journal, JsonObject? failure, DateTimeOffset stoppedAt)
        => server is JsonObject && JsonNode.DeepEquals(server, journal?["transport"]) &&
           server["Attempts"] is JsonArray { Count: 1 } attempts && attempts[0] is JsonObject attempt &&
           attempt["FailurePhase"]?.ToString() == "response_body" && attempt["CancellationSource"]?.ToString() == "attempt_deadline" &&
           attempt["DeadlineAtUtc"]?.GetValue<DateTimeOffset>() is { } deadline &&
           attempt["StartedAtUtc"]?.GetValue<DateTimeOffset>() is { } started && started < deadline &&
           attempt["CompletedAtUtc"]?.GetValue<DateTimeOffset>() is { } completed && completed >= started &&
           // The cancellation timer and the UTC timestamps use different clocks. A small
           // lead requires independent evidence that the stopped session outlived its deadline.
           (completed >= deadline || stoppedAt >= deadline && deadline - completed <= TimeSpan.FromMilliseconds(16)) &&
           failure?["stage"]?.ToString() == "dispatch" && failure["exception_type"]?.ToString() == "LLMClientException" &&
           failure["kind"]?.ToString() == "Timeout" && failure["retryable"]?.GetValue<bool>() == true &&
           failure["attempt_count"]?.GetValue<int>() == 1 && failure["failure_phase"]?.ToString() == "response_body" &&
           failure["status_code"] is null && failure["retry_exhausted"]?.GetValue<bool>() == false &&
           JsonNode.DeepEquals(failure["physical_request_id"], attempt["Id"]) &&
           attempt["ProviderRequestIdHash"]?.ToString() is { Length: 64 } providerHash && providerHash.All(Uri.IsHexDigit) &&
           JsonNode.DeepEquals(failure["provider_request_id_sha256"], attempt["ProviderRequestIdHash"]) &&
           new[] { "Status", "Body", "AssembledBody", "StreamFailure", "ProviderErrorCode", "TerminationStatus" }.All(key => attempt[key] is null) &&
           attempt["ProtocolComplete"]?.GetValue<bool>() != true && attempt["UsageKnown"]?.GetValue<bool>() != true &&
           MatchesNativePartial(journal!, attempt, "timeout", "blocked; incomplete native stream; exact receipt recovery required");

    private static bool MatchesCancelledNativePartial(JsonNode? server, JsonObject? journal)
        => server is JsonObject && JsonNode.DeepEquals(server, journal?["transport"]) &&
           server["Attempts"] is JsonArray { Count: 1 } attempts && attempts[0] is JsonObject attempt &&
           attempt["FailurePhase"]?.ToString() == "response_body" && attempt["CancellationSource"]?.ToString() == "caller" &&
           attempt["ProviderResponseId"] is null && attempt["ReceiptRetrievals"] is null or JsonArray { Count: 0 } &&
           MatchesNativePartial(journal!, attempt);

    private async Task<JsonObject> InspectServerOnlyReservationAsync(JsonObject run, string collection, string runKey, string requestId,
        ServerRetentionScope scope, PlanningSession state, PlanningModelCall pending, JsonObject? serverRequest, JsonObject? serverHttp,
        JsonObject? budget, JsonObject? request, JsonObject? journal, JsonObject? failure, JsonObject? policy, JsonObject? retry,
        string retentionKind, CancellationToken ct)
    {
        var exact = JsonSerializer.SerializeToNode(pending.Request, PlanningJsonContext.Default.LLMRequest)!;
        var input = JsonSerializer.SerializeToUtf8Bytes(pending.Request, PlanningJsonContext.Default.LLMRequest).Length;
        var hold = budget?["journaledAttempts"]?[requestId + ":attempt:1"];
        var prepared = retentionKind == RefusedAfterCampaignPreparationRetention;
        if (request is not null || (!prepared && (journal is not null || failure is not null)) ||
            !JsonNode.DeepEquals(serverRequest, exact) || policy is null || retry is null || PlanningTransportPolicies.Read(state.Request) is null ||
            policy["planning_format"]?.GetValue<int>() != 11 || policy["construction_review_headroom"]?.GetValue<int>() is not > 0 ||
            policy["max_physical_attempts"]?.GetValue<int>() != state.Request.MaxModelCalls ||
            policy["max_input_tokens"]?.GetValue<int>() != state.Request.Generation.MaxInputTokensPerRequest ||
            policy["max_output_tokens"]?.GetValue<int>() != state.Request.Generation.MaxOutputTokens ||
            policy["max_corrections"]?.GetValue<int>() != state.Request.MaxReplanAttempts ||
            !JsonNode.DeepEquals(policy["construction_limits"], state.Request.Options["construction_limits"]) ||
            !JsonNode.DeepEquals(policy[PlanningTokenThresholds.OptionName], state.Request.Options[PlanningTokenThresholds.OptionName]) ||
            !JsonNode.DeepEquals(policy[PlanningTokenThresholds.OptimizationOptionName], state.Request.Options[PlanningTokenThresholds.OptimizationOptionName]) ||
            serverHttp?["version"]?.GetValue<int>() != 1 || serverHttp["tenant"]?.ToString() != "benchmark" ||
            serverHttp["session"]?.ToString() != scope.Session || serverHttp["request_hash"]?.ToString() != Hash(serverRequest!) ||
            !JsonNode.DeepEquals(serverHttp["policy"], state.Request.Options[PlanningTransportPolicies.OptionName]) ||
            serverHttp["reserved_attempts"]?.GetValue<int>() != 1 || serverHttp["input_ceiling"]?.GetValue<int>() != input ||
            serverHttp["output_ceiling"]?.GetValue<int>() != pending.Request.MaxTokens || serverHttp["transport"] is not null ||
            budget?["uncertainCalls"]?.GetValue<int>() is not > 0 || budget["estimatedCostCurrency"]?.ToString() != "EUR" ||
            hold?["verifiedUsage"] is not null || hold?["inputTokenCeiling"]?.GetValue<int>() != input ||
            hold["outputTokenCeiling"]?.GetValue<int>() != pending.Request.MaxTokens || hold["reservedEstimatedCost"]?.GetValue<decimal>() is not > 0)
            throw new InvalidOperationException("Server-only retention requires exact owned reservation evidence without a logical campaign request.");
        var siblings = await InspectAccountedSiblingReservationsAsync(scope.Session, requestId, budget!, ct,
            retainUncovered: retentionKind == RefusedBeforeCampaignRetention && PlanningApplicationBudget.DiagnosticFunding(state.Request) is not null);
        await using var db = await scope.Contexts.CreateDbContextAsync(ct);
        var index = await db.Calls.AsNoTracking().SingleOrDefaultAsync(c => c.TenantId == "benchmark" && c.SessionId == scope.Session && c.RequestHash == requestId, ct);
        if (index?.PayloadKey != scope.Session + ":" + requestId || index.Status != "reserved")
            throw new InvalidOperationException("The exact Server request is not reserved in its owned index.");
        var configurationId = run["campaign_configuration"]?.ToString();
        var amendment = configurationId is { Length: 64 } && configurationId.All(Uri.IsHexDigit)
            ? await LoadAsync("planning-evaluation-configuration", "configuration:" + configurationId, ct) : null;
        if (amendment?["configuration"] is not JsonObject configuration || configuration["provider"]?.ToString() != pending.Request.Provider ||
            configuration["model"]?.ToString() != pending.Request.Model)
            throw new InvalidOperationException("The Server deployment has no matching immutable campaign configuration.");
        var evidence = new JsonObject
        {
            ["version"] = 1, ["campaign"] = Id, ["tenant"] = "benchmark", ["run_collection"] = collection, ["run_key"] = runKey,
            ["session_id"] = scope.Session, ["revision"] = state.Revision, ["request_id"] = requestId, ["phase"] = pending.Purpose, ["source"] = run["source"]!.DeepClone(),
            ["run_hash"] = Hash(run), ["request_hash"] = Hash(serverRequest!), ["session_policy_hash"] = Hash(policy),
            ["campaign_retry_policy_hash"] = Hash(retry), ["configuration_hash"] = Hash(configuration), ["retention_kind"] = retentionKind,
            ["source_evidence"] = "server_session_and_frozen_configuration", ["outcome_evidence"] = ServerOnlyReservationOutcome(retentionKind),
            ["dispatch_certainty"] = prepared ? "not_started" : "unknown", ["campaign_envelope_absent"] = !prepared,
            ["server_session_hash"] = Hash(JsonSerializer.SerializeToNode(state, PlanningJsonContext.Default.PlanningSession)!.AsObject()),
            ["server_http_hash"] = Hash(serverHttp), ["server_budget_hash"] = Hash(budget),
            ["retained_application_reservation_eur"] = hold["reservedEstimatedCost"]!.DeepClone(), ["application_reservation_in_campaign_http"] = false,
            ["accounting"] = await BenchmarkHttpJournal.AccountingAsync(this, requestId, ct: ct)
        };
        if (prepared)
        {
            evidence["financial_refusal"] = await InspectPreparedCampaignRefusalAsync(state, policy, journal, failure,
                evidence["accounting"]!.AsObject(), ct);
            evidence["http_journal_hash"] = Hash(journal!);
            evidence["failure_hash"] = Hash(failure!);
        }
        if (retentionKind == StorageFailureBeforeCampaignRetention)
            evidence["storage_failure_span_hash"] = await StorageFailureSpanHashAsync(scope, requestId, ct);
        if (siblings.Count > 0) evidence["accounted_sibling_reservations"] = siblings;
        return new() { ["evidence"] = evidence, ["evidence_hash"] = Hash(evidence), ["outcome"] = "inconclusive",
            ["reservation_retained"] = true, ["request_replay_forbidden"] = true, ["run_continuation_forbidden"] = true };
    }

    private async Task<JsonObject> InspectPreparedCampaignRefusalAsync(PlanningSession state, JsonObject policy,
        JsonObject? journal, JsonObject? failure, JsonObject accounting, CancellationToken ct)
    {
        var request = state.PendingCall!.Request;
        var id = state.PendingCall.Id;
        var diagnostic = state.Diagnostics.SingleOrDefault(d => d.Required && d.Code == ErrorCodes.LlmBudgetExceeded &&
            d.BudgetFailure?.DispatchStatus == "not_started")?.BudgetFailure;
        var effective = journal?["effective_transport_policy"] as JsonObject;
        var funding = PlanningApplicationBudget.DiagnosticFunding(state.Request);
        if (diagnostic is null || funding is null || !JsonNode.DeepEquals(funding, policy["diagnostic_funding"]) ||
            effective is null || journal!["effective_transport_policy_hash"]?.ToString() != Hash(effective) ||
            effective["allow_http_recovery"]?.GetValue<bool>() != true ||
            effective["enforce_session_limits"]?.GetValue<bool>() == true || !MatchesCapturedTokenAuthority(state.Request, effective) ||
            !JsonNode.DeepEquals(effective[PlanningTokenThresholds.OptimizationOptionName], state.Request.Options[PlanningTokenThresholds.OptimizationOptionName]) ||
            !JsonNode.DeepEquals(journal["transport"], JsonSerializer.SerializeToNode(new LLMHttpRetryState(), LLMHttpRetryJsonContext.Default.LLMHttpRetryState)) ||
            !MatchesInterruptedPlanning(state, policy, journal, journal["transport"]!["Attempts"]!.AsArray(), allowEmptyTransport: true) ||
            journal["input_ceiling"]?.GetValue<long>() is not > 0 || journal["output_ceiling"]?.GetValue<int>() != request.MaxTokens ||
            !ValidRetainedQuote(journal["exchange_quote"] as JsonObject) ||
            journal["cost_ceiling_eur"]?.GetValue<decimal>() is not (> 0 and var attempt) ||
            effective["retained_external_reservations_eur"]?.GetValue<decimal>() is not (>= 0 and var external) ||
            effective["execution_verification_reserve_eur"]?.GetValue<decimal>() is not (> 0 and var execution) ||
            funding["executionReserveEur"]?.GetValue<decimal>() != execution ||
            failure?["stage"]?.ToString() != "preflight" || failure["exception_type"]?.ToString() != nameof(GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException) ||
            failure["reason"]?.ToString() is not ("execution_verification_reserve" or "supplement_spending_limit") ||
            failure["dispatch_status"]?.ToString() != "not_started" ||
            failure["request_hash"]?.ToString() != PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest)) ||
            new[] { "kind", "status_code", "attempt_count", "physical_request_id", "provider_request_id_sha256", "previous_failures" }.Any(k => failure[k] is not null))
            throw new InvalidOperationException("Prepared campaign retention requires the exact unstarted financial refusal and empty transport.");

        var prepared = await ReadRecordAsync(BenchmarkHttpJournal.Collection, id, ct);
        var refused = await ReadRecordAsync("planning-evaluation-failures", id, ct);
        var authorization = await LoadAsync("planning-evaluation-configuration", "spending-authorization", ct);
        if (prepared is null || refused is null || prepared.CreatedAt != prepared.UpdatedAt ||
            refused.CreatedAt != refused.UpdatedAt || refused.CreatedAt < prepared.CreatedAt ||
            authorization?["history"] is not JsonArray history)
            throw new InvalidOperationException("The prepared journal and refusal need unchanged timestamps and an authorized ceiling.");
        var originalCeiling = history.LastOrDefault(entry => entry?["authorized_at"]?.GetValue<DateTimeOffset>() <= prepared.CreatedAt);
        var refusalCeiling = history.LastOrDefault(entry => entry?["authorized_at"]?.GetValue<DateTimeOffset>() <= refused.CreatedAt);
        if (originalCeiling is null || originalCeiling != refusalCeiling ||
            originalCeiling["ceiling_eur"]?.GetValue<decimal>() is not (> 0 and var ceiling))
            throw new InvalidOperationException("The prepared journal and refusal must share the same historical authorization.");

        var allowance = ceiling;
        var exposure = accounting["cost_upper_bound_eur"]!.GetValue<decimal>();
        var supplement = failure["reason"]!.ToString() == "supplement_spending_limit";
        if (supplement)
        {
            // Older refusals recorded the amount, not the reference. Require one
            // unambiguous grant in force and reproduce its original physical check.
            // Never change the current worker's selected supplement.
            if (originalCeiling["authorization"]?.ToString() is not { Length: > 0 } reference ||
                originalCeiling["accounting_before"] is not JsonObject ||
                originalCeiling["previous_ceiling_eur"]?.GetValue<decimal>() is not (>= 0 and var previous) || previous >= ceiling ||
                history.Count(e => e?["authorization"]?.ToString() == reference) != 1)
                throw new InvalidOperationException("The original supplement cannot be uniquely established.");
            var rows = (await HttpContributionsAsync(ct)).Values;
            if (rows.Any(row => row.UpdatedAt > refused.CreatedAt))
                throw new InvalidOperationException("The HTTP journal changed after the supplement refusal.");
            allowance = ceiling - previous;
            exposure = BenchmarkHttpJournal.SupplementExposure(rows, originalCeiling["authorized_at"]!.GetValue<DateTimeOffset>());
            if (history.Any(e => e != originalCeiling && e?["authorized_at"]?.GetValue<DateTimeOffset>() is { } time &&
                    time <= refused.CreatedAt && e["ceiling_eur"]!.GetValue<decimal>() - e["previous_ceiling_eur"]!.GetValue<decimal>() == allowance &&
                    BenchmarkHttpJournal.SupplementExposure(rows, time) == exposure))
                throw new InvalidOperationException("Multiple historical grants reproduce the same supplement refusal.");
        }
        if (diagnostic.Allowance != allowance || !LLMUsageBudgetScope.CostSumExceeds(allowance, exposure, external, execution, attempt) ||
            diagnostic.RequiredReservation != LLMUsageBudgetScope.SumCostConservatively(exposure, external, execution, attempt))
            throw new InvalidOperationException("The original ceiling and financial exposure do not reproduce the stopped Server refusal.");

        var result = new JsonObject { ["ceiling_eur"] = ceiling, ["attempt_ceiling_eur"] = attempt,
            ["external_reservations_eur"] = external, ["execution_reserve_eur"] = execution,
            ["required_reservation_eur"] = diagnostic.RequiredReservation, ["physical_attempts"] = 0,
            ["spending_authorization_hash"] = Hash(originalCeiling.AsObject()) };
        if (supplement)
        {
            result["supplement_allowance_eur"] = allowance;
            result["supplement_http_exposure_eur"] = exposure;
        }
        return result;
    }

    private static bool UsesServerOnlyReservation(string? kind) => kind is CancelledBeforeCampaignRetention or
        RefusedBeforeCampaignRetention or RefusedAfterCampaignPreparationRetention or StorageFailureBeforeCampaignRetention;

    private static string? ServerOnlyReservationOutcome(string? kind) => kind switch
    {
        RefusedBeforeCampaignRetention => "admission_refused_with_server_reservation_before_campaign_envelope",
        RefusedAfterCampaignPreparationRetention => "admission_refused_with_server_reservation_after_campaign_preparation",
        CancelledBeforeCampaignRetention => "cancelled_with_server_reservation_before_campaign_envelope",
        StorageFailureBeforeCampaignRetention => "storage_failure_with_server_reservation_before_campaign_envelope",
        _ => null
    };

    private static async Task<string> StorageFailureSpanHashAsync(ServerRetentionScope scope, string request, CancellationToken ct)
    {
        var path = Path.Combine(scope.Directory, "telemetry.db");
        var options = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly, Pooling = false
        };
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection(options.ToString());
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        // Match the entire logical dispatch inventory before accepting its single failed observation.
        command.CommandText = """
            SELECT hex(trace_id), hex(span_id), start_unix_ns, end_unix_ns, status_code, attributes_json
            FROM span_records WHERE name = 'gen_ai.generate'
                AND json_extract(attributes_json, '$."gnougo.llm.request_id"') = $request
            LIMIT 2
            """;
        command.Parameters.AddWithValue("$request", request);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) throw new InvalidOperationException("The original model dispatch trace is missing.");
        var attributes = JsonNode.Parse(reader.GetString(5));
        if (reader.GetString(0).Length != 32 || reader.GetString(1).Length != 16 ||
            reader.GetInt64(2) <= 0 || reader.GetInt64(3) < reader.GetInt64(2) || reader.GetInt32(4) != 2 ||
            attributes?["tenant.id"]?.ToString() != "benchmark" || attributes["gnougo.planning.session_id"]?.ToString() != scope.Session ||
            attributes["gnougo.llm.status"]?.ToString() != "failed" || attributes["error.type"]?.ToString() != nameof(KeyVaultAccessException))
            throw new InvalidOperationException("The owned model trace does not prove a storage failure.");
        var hash = Hash(new JsonObject { ["trace"] = reader.GetString(0), ["span"] = reader.GetString(1),
            ["start"] = reader.GetInt64(2), ["end"] = reader.GetInt64(3), ["attributes"] = attributes });
        if (await reader.ReadAsync(ct)) throw new InvalidOperationException("The model dispatch trace is ambiguous.");
        return hash;
    }

    internal async Task<JsonArray> InspectAccountedSiblingReservationsAsync(string session, string pendingId, JsonObject budget,
        CancellationToken ct, bool retainUncovered = false, int pendingCount = 1)
    {
        if (budget["journaledAttempts"] is not JsonObject attempts)
            throw new InvalidOperationException("The Server reservation journal is unavailable.");
        var unknown = attempts.Where(pair => pair.Value?["verifiedUsage"] is null).ToArray();
        if (budget["uncertainCalls"]?.GetValue<int>() != unknown.Length ||
            unknown.Count(pair => pair.Key == pendingId + ":attempt:1") != 1)
            throw new InvalidOperationException("The complete Server uncertain-attempt count does not match its journal.");
        var result = new JsonArray();
        foreach (var (key, hold) in unknown.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var marker = key.LastIndexOf(":attempt:", StringComparison.Ordinal);
            if (marker <= 0 || !int.TryParse(key.AsSpan(marker + 9), out var number) || number < 1 ||
                key != key[..marker] + ":attempt:" + number.ToString(System.Globalization.CultureInfo.InvariantCulture))
                throw new InvalidOperationException("An additional Server reservation has no exact attempt identity.");
            var id = key[..marker];
            if (id == pendingId && number <= pendingCount) continue;
            if (id == pendingId || !id.StartsWith(session + ":", StringComparison.Ordinal))
                throw new InvalidOperationException("An additional reservation belongs to another or still-pending request.");
            var closure = await LoadAsync("planning-evaluation-closures", id, ct);
            if (closure?["reason"]?.ToString() == PlanningRequestMeasurement.InterruptedReissue)
            {
                var proof = await InterruptedGenerationEvidenceAsync(session, id, ct);
                if (!JsonNode.DeepEquals(closure["evidence"], proof) || proof["uncovered"]?[key] is null)
                    throw AdmissionFailure("interrupted_generation_reservation_changed");
                // This hold is already audited under its own reissue closure, including any uncovered amount.
                result.Add(new JsonObject { ["application_attempt_id"] = key, ["reissued_generation_evidence"] = proof });
                continue;
            }
            result.Add(await InspectSiblingReservationAsync(session, id, key, number, hold, attempts, ct, retainUncovered));
        }
        return result;
    }

    private async Task<JsonObject> InspectSiblingReservationAsync(string session, string id, string key, int number,
        JsonNode? hold, JsonObject attempts, CancellationToken ct, bool retainUncovered, bool requireCompletedRetry = false)
    {
        var request = await LoadAsync("planning-evaluation-requests", id, ct);
        var journal = await LoadAsync(BenchmarkHttpJournal.Collection, id, ct);
        var receipt = await LoadAsync("planning-evaluation-receipts", id, ct);
        var serverRequest = await Records.GetAsync("agent-planning-model-requests-v11", "benchmark", session + ":" + id, Author, ct);
        var serverReceipt = await Records.GetAsync("agent-planning-model-receipts-v11", "benchmark", session + ":" + id, Author, ct);
        if (request is null || journal is null || receipt is null || hold is not JsonObject reservation ||
            request["clientRequestId"]?.ToString() != id || request["tools"] is JsonArray { Count: > 0 } ||
            serverRequest is null || !JsonNode.DeepEquals(request, JsonNode.Parse(serverRequest.Value)) || serverReceipt is null ||
            journal["transport"]?["Attempts"] is not JsonArray physical || physical.Count < number ||
            receipt["usage"] is not JsonObject usage || !JsonNode.DeepEquals(usage, journal["usage"]) ||
            usage["benchmark_cost_eur"]?.GetValue<decimal>() is not >= 0)
            throw new InvalidOperationException("An additional Server reservation has no exact completed campaign request.");
        var amount = reservation["reservedEstimatedCost"]?.GetValue<decimal>() ?? throw new InvalidOperationException("Missing application hold.");
        var heldInput = reservation["inputTokenCeiling"]?.GetValue<long>() ?? throw new InvalidOperationException("Missing input hold.");
        var heldOutput = reservation["outputTokenCeiling"]?.GetValue<int>() ?? throw new InvalidOperationException("Missing output hold.");
        var ceiling = journal["cost_ceiling_eur"]?.GetValue<decimal>() ?? throw new InvalidOperationException("Missing campaign hold.");
        var input = journal["input_ceiling"]?.GetValue<long>() ?? throw new InvalidOperationException("Missing campaign input bound.");
        var output = journal["output_ceiling"]?.GetValue<int>() ?? throw new InvalidOperationException("Missing campaign output bound.");
        if (amount <= 0 || heldInput <= 0 || heldOutput <= 0 || !retainUncovered && ceiling < amount || input < heldInput || output < heldOutput ||
            !PlanningBenchmarkMeasurements.RequiresHttpUsageReservation(physical[number - 1]?["Status"]?.GetValue<int>(), true,
                PlanningBenchmarkMeasurements.RetainsAllHttpFailures(journal)))
            throw new InvalidOperationException("An additional Server reservation is not fully retained by its exact completed campaign request.");
        var evidence = new JsonObject { ["application_attempt_id"] = key, ["http_journal_hash"] = Hash(journal),
            ["request_hash"] = Hash(request), ["receipt_hash"] = Hash(receipt), ["server_receipt_hash"] = Hash(JsonNode.Parse(serverReceipt.Value)!.AsObject()),
            ["application_reservation_eur"] = amount, ["campaign_attempt_ceiling_eur"] = ceiling };
        if (ceiling < amount || requireCompletedRetry)
        {
            // Both journals must identify the same attempts and the final settled completion.
            var serverRecord = await Records.GetAsync("agent-planning-model-http-v11", "benchmark", id, Author, ct);
            var serverWire = serverRecord is null ? null : JsonNode.Parse(serverRecord.Value)!.AsObject();
            var rejected = physical[number - 1];
            var confirmedRejection = rejected?["Status"]?.GetValue<int>() is (429 or 500 or 502 or 503 or 504) &&
                rejected["ResponseBodyComplete"]?.GetValue<bool>() == true && rejected["FailurePhase"]?.ToString() == "provider_rejection";
            var wire = !confirmedRejection && requireCompletedRetry ? journal["transport"]?.Deserialize(LLMHttpRetryJsonContext.Default.LLMHttpRetryState) : null;
            var overload = wire is not null && InterruptedPlanningGeneration.IsOverload(wire, wire.Attempts[number - 1]) &&
                wire.Attempts[number - 1].RetryDecision == InterruptedPlanningGeneration.RetryDecision;
            var regenerated = overload || !confirmedRejection && requireCompletedRetry && number == 1 && physical.Count == 2 &&
                MatchesSettledWhitespaceRegeneration(session, request, journal, serverWire, physical);
            if (serverWire is null || !JsonNode.DeepEquals(serverWire["transport"], journal["transport"]) ||
                number >= physical.Count || !(confirmedRejection || regenerated) ||
                physical[^1]?["Status"]?.GetValue<int>() is not (>= 200 and < 300) ||
                attempts[id + ":attempt:" + physical.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)]?["verifiedUsage"] is null ||
                await LoadAsync("planning-evaluation-closures", id, ct) is not null)
                throw new InvalidOperationException("The uncovered sibling hold requires matching Server and campaign evidence for the earlier physical attempt and its settled completion.");
            if (requireCompletedRetry)
            {
                var completed = physical[^1]!;
                var settled = attempts[id + ":attempt:" + physical.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)]!["verifiedUsage"]!;
                var serverResponse = JsonNode.Parse(serverReceipt.Value)!.AsObject();
                var campaignResponse = receipt.DeepClone().AsObject();
                // The Server augments the same response with its own reservation bounds.
                foreach (var field in new[] { "transport_attempts", "unknown_attempts", "reserved_input_tokens", "reserved_output_tokens" })
                {
                    (serverResponse["usage"] as JsonObject)?.Remove(field);
                    (campaignResponse["usage"] as JsonObject)?.Remove(field);
                }
                if ((!regenerated && rejected?["Body"] is null) || completed["Body"] is null || completed["Failure"] is not null ||
                    completed["ResponseBodyComplete"]?.GetValue<bool>() != true ||
                    completed["ProtocolComplete"]?.GetValue<bool>() == false || completed["UsageKnown"]?.GetValue<bool>() == false ||
                    !JsonNode.DeepEquals(serverResponse, campaignResponse) ||
                    usage["input_tokens"]?.GetValue<long>() is not >= 0 ||
                    usage["output_tokens"]?.GetValue<long>() is not >= 0 ||
                    usage["total_tokens"]?.GetValue<long>() is not >= 0 ||
                    !JsonNode.DeepEquals(usage["input_tokens"], settled["inputTokens"]) ||
                    !JsonNode.DeepEquals(usage["output_tokens"], settled["outputTokens"]) ||
                    !JsonNode.DeepEquals(usage["total_tokens"], settled["totalTokens"]))
                    throw new InvalidOperationException("The completed retry has no matching verified response and usage.");
            }
            evidence["server_http_hash"] = Hash(serverWire);
            evidence["uncovered_application_reservation_eur"] = UncoveredApplicationReservation(amount, ceiling);
        }
        return evidence;
    }

    private static bool MatchesSettledWhitespaceRegeneration(string session, JsonObject request, JsonObject journal, JsonObject? server, JsonArray attempts)
    {
        if (request["structuredOutputSchema"] is not JsonObject || request["useBackgroundMode"]?.GetValue<bool>() == true ||
            server?["tenant"]?.ToString() != "benchmark" || server["session"]?.ToString() != session ||
            server["request_hash"]?.ToString() != Hash(request) || server["reserved_attempts"]?.GetValue<int>() != 2 ||
            journal["effective_transport_policy"] is not JsonObject capture || journal["effective_transport_policy_hash"]?.ToString() != Hash(capture) ||
            capture["planning_transport_policy"]?["maxStructuralWhitespaceRegenerations"]?.GetValue<int>() != 1 ||
            !JsonNode.DeepEquals(capture["planning_transport_policy"], server["policy"]) ||
            attempts[1]?["ProtocolComplete"]?.GetValue<bool>() != true || attempts[1]?["UsageKnown"]?.GetValue<bool>() != true) return false;
        var partial = attempts[0]?.Deserialize(LLMHttpRetryJsonContext.Default.LLMHttpAttempt);
        if (!StructuredOutputStalledException.IsRecordedRegeneration(partial) ||
            partial is not { FailurePhase: "response_body", ResponseBodyComplete: false, PartialBodyBase64.Length: > 0, PartialBody.Length: > 0 }) return false;
        try { return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(partial.PartialBodyBase64)) == partial.PartialBody; }
        catch (FormatException) { return false; }
    }

    private static bool ValidServerOnlyReservationEvidence(JsonObject evidence)
        => evidence["run_collection"]?.ToString() == "planning-evaluation-runs" &&
            evidence["source_evidence"]?.ToString() == "server_session_and_frozen_configuration" &&
            evidence["outcome_evidence"]?.ToString() == ServerOnlyReservationOutcome(evidence["retention_kind"]?.ToString()) &&
            (evidence["retention_kind"]?.ToString() != StorageFailureBeforeCampaignRetention ||
                evidence["storage_failure_span_hash"]?.ToString() is { Length: 64 } span && span.All(Uri.IsHexDigit)) &&
            new[] { "server_session_hash", "server_http_hash", "server_budget_hash", "request_hash", "configuration_hash", "session_policy_hash", "campaign_retry_policy_hash" }
                .All(k => evidence[k]?.ToString() is { Length: 64 } hash && hash.All(Uri.IsHexDigit)) &&
            evidence["retained_application_reservation_eur"]?.GetValue<decimal>() is > 0 &&
            evidence["application_reservation_in_campaign_http"]?.GetValue<bool>() == false &&
            (evidence["retention_kind"]?.ToString() == RefusedAfterCampaignPreparationRetention
                ? evidence["campaign_envelope_absent"]?.GetValue<bool>() == false && evidence["dispatch_certainty"]?.ToString() == "not_started" &&
                    evidence["financial_refusal"]?["physical_attempts"]?.GetValue<int>() == 0 &&
                    new[] { "http_journal_hash", "failure_hash" }.All(k => evidence[k]?.ToString() is { Length: 64 } hash && hash.All(Uri.IsHexDigit))
                : evidence["campaign_envelope_absent"]?.GetValue<bool>() == true && evidence["dispatch_certainty"]?.ToString() == "unknown" &&
                    new[] { "http_journal_hash", "failure_hash", "cancellation_failure_hash" }.All(k => !evidence.ContainsKey(k)));

    private static bool ValidInterruptedServerEvidence(JsonObject evidence)
        => new[] { "server_session_hash", "server_http_hash", "server_budget_hash", "cancellation_failure_hash" }
            .All(k => evidence[k]?.ToString() is { Length: 64 } hash && hash.All(Uri.IsHexDigit)) &&
            evidence["retained_application_reservation_eur"]?.GetValue<decimal>() is > 0 &&
            (evidence["application_reservation_in_campaign_http"]?.GetValue<bool>() == false ||
             evidence["application_reservation_in_campaign_http"]?.GetValue<bool>() == true &&
             (evidence["retention_kind"]?.ToString() == InterruptedProcessRetention &&
                evidence["exact_http_reservation_eur"]?.GetValue<decimal>() >= evidence["retained_application_reservation_eur"]!.GetValue<decimal>() ||
              evidence["retention_kind"]?.ToString() is (CancelledPlanningRetention or ExhaustedPlanningRetriesRetention or ExpiredPlanningAttemptRetention or ProviderBillingRetention) &&
                evidence["exact_http_reservation_eur"]?.GetValue<decimal>() is >= 0 and var http &&
                evidence["uncovered_application_reservation_eur"]?.GetValue<decimal>() ==
                    UncoveredApplicationReservation(evidence["retained_application_reservation_eur"]!.GetValue<decimal>(), http))) &&
            evidence["dispatch_certainty"]?.ToString() == (evidence["retention_kind"]?.ToString() == ProviderBillingRetention ? "started" : "unknown");

    internal async Task<decimal> RequireRetainedApplicationHoldsAsync(decimal supplied, CancellationToken ct, bool requireComplete = false,
        PlanningSession? activeState = null, LLMRequest? activeRequest = null)
    {
        var (external, active) = await ApplicationReservationsAsync(ct, activeState, activeRequest);
        var retained = LLMUsageBudgetScope.SumCostConservatively(external, active);
        if (supplied < external) throw AdmissionFailure("retained_application_hold_understated");
        if (requireComplete && supplied > retained) throw AdmissionFailure("external_financial_history_incomplete");
        return Math.Max(supplied, retained);
    }

    private async Task<(decimal External, decimal Active)> AccountOpenServerReservationsAsync(
        IReadOnlySet<string> retainedSiblingAttempts, decimal external, CancellationToken ct,
        PlanningSession? activeState, LLMRequest? activeRequest)
    {
        // The Server already owns this exact active dispatch. Its reservation is
        // covered by normal current-request physical admission, not external history.
        var current = activeState is { Status: PlanningStatus.Generating, PendingCall: { } pending } &&
            activeState.Request.TenantId == "benchmark" && activeRequest?.ClientRequestId == pending.Id &&
            JsonNode.DeepEquals(JsonSerializer.SerializeToNode(activeRequest, PlanningJsonContext.Default.LLMRequest),
                JsonSerializer.SerializeToNode(pending.Request, PlanningJsonContext.Default.LLMRequest)) ? pending.Id : null;
        // Session-policy keys are existing campaign-owned associations. Read only
        // their bounded budget metadata, never unrelated sessions or request bodies.
        decimal active = 0;
        foreach (var row in await OwnedRecordsAsync("planning-evaluation-session-policy", ct))
        {
            var session = row.Key[(Id.Length + 1)..];
            var diagnostic = JsonNode.Parse(row.Value)?["diagnostic_funding"] is JsonObject;
            var record = await Records.GetAsync("agent-planning-budgets-v11", "benchmark", session, Author, ct);
            if (record is null) continue;
            var budget = JsonNode.Parse(record.Value)!;
            if (budget["uncertainCalls"]?.GetValue<int>() is > 0 && budget["journaledAttempts"] is not JsonObject)
                throw AdmissionFailure("server_application_hold_identity_unverifiable");
            var attempts = budget["journaledAttempts"] as JsonObject ?? [];
            foreach (var (attempt, value) in attempts.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (value?["verifiedUsage"] is not null) continue;
                var split = attempt.LastIndexOf(":attempt:", StringComparison.Ordinal);
                if (split <= session.Length || !attempt.StartsWith(session + ":", StringComparison.Ordinal))
                    throw AdmissionFailure("server_application_hold_identity_unverifiable");
                var request = attempt[..split];
                if (retainedSiblingAttempts.Contains(attempt)) continue;
                if (request == current)
                {
                    var currentJournal = await LoadAsync(BenchmarkHttpJournal.Collection, request, ct);
                    if (currentJournal?["transport"]?["Attempts"] is JsonArray physical &&
                        int.TryParse(attempt.AsSpan(split + 9), out var index) && index > 0 && index <= physical.Count &&
                        physical[index - 1]?["ProviderErrorCode"]?.ToString() == "server_is_overloaded")
                    {
                        var proof = await InterruptedGenerationEvidenceAsync(session, request, ct);
                        active = LLMUsageBudgetScope.SumCostConservatively(active, proof["uncovered"]![attempt]!.GetValue<decimal>());
                    }
                    continue;
                }
                if (!diagnostic && (await LoadAsync("planning-evaluation-requests", request, ct) is not null ||
                    await LoadAsync(BenchmarkHttpJournal.Collection, request, ct) is not null)) continue;
                var closure = await LoadAsync("planning-evaluation-closures", request, ct);
                if (closure?["reason"]?.ToString() == PlanningRequestMeasurement.InterruptedReissue ||
                    closure is null && activeState is { Status: PlanningStatus.Stopped, PendingCall: { } interrupted } &&
                    activeState.Request.SessionId == session && activeRequest?.ClientRequestId == request && interrupted.Id == request)
                {
                    var proof = await InterruptedGenerationEvidenceAsync(session, request, ct);
                    if (closure is not null && !JsonNode.DeepEquals(closure["evidence"], proof) ||
                        proof["uncovered"]?[attempt]?.GetValue<decimal>() is not { } uncovered)
                        throw AdmissionFailure("interrupted_generation_reservation_changed");
                    if (activeState?.Request.SessionId == session) active = LLMUsageBudgetScope.SumCostConservatively(active, uncovered);
                    else external = LLMUsageBudgetScope.SumCostConservatively(external, uncovered);
                    continue;
                }
                if (closure is null && diagnostic && budget["estimatedCostCurrency"]?.ToString() == "EUR" &&
                    int.TryParse(attempt.AsSpan(split + 9), out var number) && number > 0 &&
                    attempt == request + ":attempt:" + number.ToString(System.Globalization.CultureInfo.InvariantCulture))
                {
                    JsonObject evidence;
                    try
                    {
                        evidence = await InspectSiblingReservationAsync(session, request, attempt, number, value, attempts, ct,
                            retainUncovered: true, requireCompletedRetry: true);
                    }
                    catch (InvalidOperationException)
                    {
                        var refusal = AdmissionFailure("unretained_diagnostic_application_hold");
                        refusal.Details!["unresolvedHold"] = new JsonObject
                        {
                            ["requestFingerprint"] = PlanningGraphCompiler.Fingerprint(request),
                            ["attemptNumber"] = number, ["verifiedUsage"] = false
                        };
                        throw refusal;
                    }
                    var difference = evidence["uncovered_application_reservation_eur"]!.GetValue<decimal>();
                    if (current is not null && session == activeState!.Request.SessionId)
                        active = LLMUsageBudgetScope.SumCostConservatively(active, difference);
                    else
                        external = LLMUsageBudgetScope.SumCostConservatively(external, difference);
                    continue;
                }
                if (closure is null || closure["reason"]?.ToString() != PermanentRetentionReason)
                    throw AdmissionFailure(diagnostic ? "unretained_diagnostic_application_hold" : "unretained_server_application_hold_before_campaign_envelope");
                ValidatePermanentClosure(closure, request);
                if (diagnostic && closure["evidence"]?["retained_application_reservation_eur"] is null)
                    throw AdmissionFailure("unretained_diagnostic_application_hold");
            }
        }
        return (external, active);
    }

    // Share the exact verified, ordered conservative sum with read-only audits.
    internal async Task<decimal> RetainedApplicationReservationsAsync(CancellationToken ct)
        => (await ApplicationReservationsAsync(ct, null, null)).External;

    private async Task<(decimal External, decimal Active)> ApplicationReservationsAsync(CancellationToken ct,
        PlanningSession? activeState, LLMRequest? activeRequest)
    {
        using var inspection = LiveStageTiming.Source.StartActivity("verify_application_reservations");
        decimal retained = 0;
        var retainedSiblingAttempts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in await OwnedRecordsAsync("planning-evaluation-closures", ct))
        {
            var closure = JsonNode.Parse(row.Value)!.AsObject();
            var evidence = closure["evidence"] as JsonObject;
            if (closure["reason"]?.ToString() != PermanentRetentionReason || evidence is null) continue;
            var request = row.Key[(Id.Length + 1)..];
            if (evidence["retention_kind"]?.ToString() == UnstartedPlanningRetention && evidence["run_collection"]?.ToString() == "planning-evaluation-runs")
            {
                ValidatePermanentClosure(closure, request);
                retained = LLMUsageBudgetScope.SumCostConservatively(retained, await UnstartedServerReservationAsync(evidence, request, ct));
                continue;
            }
            var kind = evidence["retention_kind"]?.ToString();
            if (evidence["source_evidence"]?.ToString() != "server_session_and_frozen_configuration" ||
                kind is not (InterruptedProcessRetention or UnstartedServerCostRetention or CancelledPlanningRetention or ExhaustedPlanningRetriesRetention or ExpiredPlanningAttemptRetention or ProviderBillingRetention) &&
                    !UsesServerOnlyReservation(kind) ||
                evidence["retention_kind"]?.ToString() is (CancelledPlanningRetention or ExhaustedPlanningRetriesRetention) &&
                    !evidence.ContainsKey("retained_application_reservation_eur")) continue;
            ValidatePermanentClosure(closure, request);
            var session = evidence["session_id"]!.ToString();
            var budgetRecord = await Records.GetAsync("agent-planning-budgets-v11", "benchmark", session, Author, ct);
            var budget = budgetRecord is null ? null : JsonNode.Parse(budgetRecord.Value)!.AsObject();
            if (budget is null || Hash(budget) != evidence["server_budget_hash"]!.ToString())
                throw AdmissionFailure("retained_application_hold_evidence_changed");
            if (evidence["accounted_sibling_reservations"] is JsonArray siblings &&
                siblings.OfType<JsonObject>().Any(sibling => sibling.ContainsKey("uncovered_application_reservation_eur")))
            {
                JsonArray rechecked;
                try { rechecked = await InspectAccountedSiblingReservationsAsync(session, request, budget, ct, retainUncovered: true); }
                catch (InvalidOperationException) { throw AdmissionFailure("retained_application_hold_evidence_changed"); }
                if (kind != RefusedBeforeCampaignRetention || !JsonNode.DeepEquals(siblings, rechecked))
                    throw AdmissionFailure("retained_application_hold_evidence_changed");
                foreach (var sibling in rechecked.OfType<JsonObject>())
                    if (sibling["uncovered_application_reservation_eur"]?.GetValue<decimal>() is { } amount)
                    {
                        if (!retainedSiblingAttempts.Add(sibling["application_attempt_id"]!.ToString()))
                            throw AdmissionFailure("retained_application_hold_evidence_changed");
                        retained = LLMUsageBudgetScope.SumCostConservatively(retained, amount);
                    }
            }
            if (evidence["operator_cancellation_hash"]?.ToString() is { } cancellationHash)
            {
                var marker = await Records.GetAsync(PlanningSessionService.Cancellations, "benchmark", evidence["session_id"]!.ToString(), Author, ct);
                if (marker is null || Hash(JsonNode.Parse(marker.Value)!.AsObject()) != cancellationHash)
                    throw AdmissionFailure("retained_application_hold_evidence_changed");
            }
            if (kind == RefusedAfterCampaignPreparationRetention)
            {
                var journal = await LoadAsync(BenchmarkHttpJournal.Collection, request, ct);
                var failure = await LoadAsync("planning-evaluation-failures", request, ct);
                if (journal is null || failure is null || Hash(journal) != evidence["http_journal_hash"]?.ToString() ||
                    Hash(failure) != evidence["failure_hash"]?.ToString() ||
                    await LoadAsync("planning-evaluation-requests", request, ct) is not null ||
                    await LoadAsync("planning-evaluation-receipts", request, ct) is not null)
                    throw AdmissionFailure("retained_application_hold_evidence_changed");
            }
            if (evidence["application_reservation_in_campaign_http"]?.GetValue<bool>() == true)
            {
                await VerifyRetainedHttpAsync(request, evidence, ct);
                retained = LLMUsageBudgetScope.SumCostConservatively(retained,
                    evidence["uncovered_application_reservation_eur"]?.GetValue<decimal>() ?? 0m);
                continue;
            }
            retained = LLMUsageBudgetScope.SumCostConservatively(retained, evidence["retained_application_reservation_eur"]!.GetValue<decimal>());
        }
        return await AccountOpenServerReservationsAsync(retainedSiblingAttempts, retained, ct, activeState, activeRequest);
    }

    private async Task VerifyRetainedHttpAsync(string request, JsonObject evidence, CancellationToken ct)
    {
        const string collection = BenchmarkHttpJournal.Collection;
        var key = Id + ":" + request;
        var expectedHash = evidence["http_journal_hash"]?.ToString();
        var expectedReservation = evidence["exact_http_reservation_eur"];
        var reservationText = expectedReservation?.ToJsonString();
        KeyVaultRecordMetadata? revision = null;
        JsonObject? journal;
        if (Records is IKeyVaultRecordReader reader)
        {
            revision = await reader.GetMetadataAsync(collection, "benchmark", key, Author, ct);
            if (revision?.Key != key) throw AdmissionFailure("retained_application_hold_evidence_changed");
            lock (_verifiedRetainedHttp)
                if (_verifiedRetainedHttp.TryGetValue(key, out var cached) && cached.Revision == revision &&
                    cached.JournalHash == expectedHash && cached.Reservation == reservationText) return;
            var row = await ReadVerifiedOwnedRecordAsync(collection, revision, ct);
            journal = JsonNode.Parse(row.Value)!.AsObject();
        }
        else journal = await LoadAsync(collection, request, ct);

        if (journal is null || expectedHash is null || Hash(journal) != expectedHash ||
            !JsonNode.DeepEquals(LiveCampaignEvidence.Summarize([journal])["reserved_cost_eur"], expectedReservation))
            throw AdmissionFailure("retained_application_hold_evidence_changed");
        // Only the proof of this exact comparison survives the call. Re-read all other hold evidence.
        if (revision is not null && CanReuseVerifiedRead(revision))
            lock (_verifiedRetainedHttp)
                if (_verifiedRetainedHttp.Count < 64 || _verifiedRetainedHttp.ContainsKey(key))
                    _verifiedRetainedHttp[key] = (revision, expectedHash, reservationText);
    }

    internal static decimal UncoveredApplicationReservation(decimal application, decimal http) =>
        application > http ? LLMUsageBudgetScope.SumCostConservatively(application, -http) : 0m;

    private async Task<decimal> UnstartedServerReservationAsync(JsonObject evidence, string request, CancellationToken ct)
    {
        var run = await LoadAsync("planning-evaluation-runs", evidence["run_key"]!.ToString(), ct);
        if (run is null || Hash(run) != evidence["run_hash"]?.ToString())
            throw AdmissionFailure("retained_application_hold_evidence_changed");
        if (run["host"]?.ToString() != "GnOuGo.Agent.Server") return 0;
        var session = evidence["session_id"]!.ToString();
        var budget = await Records.GetAsync("agent-planning-budgets-v11", "benchmark", session, Author, ct);
        var current = budget is null ? null : JsonNode.Parse(budget.Value);
        var snapshot = run["session"]?["usage"];
        var original = RequestAttempts(snapshot);
        if (run["session_id"]?.ToString() != session || !JsonNode.DeepEquals(original, RequestAttempts(current)))
            throw AdmissionFailure("retained_application_hold_evidence_changed");
        if (original.Count == 0) return 0;
        if (snapshot?["estimatedCostCurrency"]?.ToString() != "EUR" || current?["estimatedCostCurrency"]?.ToString() != "EUR")
            throw AdmissionFailure("unverifiable_server_application_reservation");
        decimal total = 0;
        foreach (var (_, hold) in original.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (hold?["verifiedUsage"] is not null || hold?["reservedEstimatedCost"]?.GetValue<decimal>() is not (>= 0 and var amount))
                throw AdmissionFailure("unverifiable_server_application_reservation");
            total = LLMUsageBudgetScope.SumCostConservatively(total, amount);
        }
        return total;

        JsonObject RequestAttempts(JsonNode? usage) => new((usage?["journaledAttempts"] as JsonObject ?? [])
            .Where(pair => pair.Key.StartsWith(request + ":attempt:", StringComparison.Ordinal))
            .Select(pair => KeyValuePair.Create(pair.Key, pair.Value?.DeepClone())));
    }
}
