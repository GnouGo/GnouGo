using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.AI.Core;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

internal sealed partial class BenchmarkCampaign
{
    // Prove the whole historical chain, without granting another attempt or treating a partial stream as a receipt.
    private static bool MatchesReceiptlessTerminal(PlanningSession state, PlanningTransportPolicy captured, JsonObject journal,
        JsonArray attempts, JsonObject failure, bool stalled)
    {
        if (attempts.Count == 0 || failure["previous_failures"] is not null) return false;
        if (stalled)
        {
            // The streaming monitor raises a runtime exception without a
            // provider rejection envelope. Both journals still own every send.
            if (failure["exception_type"]?.ToString() != "WorkflowRuntimeException" ||
                new[] { "kind", "status_code", "safe_provider_code", "retryable", "attempt_count", "retry_exhausted", "retry_after_ms",
                    "failure_phase", "physical_request_id", "provider_request_id_sha256" }.Any(key => failure[key] is not null))
                return false;
        }
        else if (failure["exception_type"]?.ToString() != "LLMClientException" || failure["failure_phase"]?.ToString() != "provider_rejection" ||
            failure["physical_request_id"]?.ToString() != attempts[^1]?["Id"]?.ToString() ||
            !JsonNode.DeepEquals(failure["provider_request_id_sha256"], attempts[^1]?["ProviderRequestIdHash"]) ||
            failure["retryable"]?.GetValue<bool>() != false || failure["retry_exhausted"]?.GetValue<bool>() != false ||
            failure["kind"]?.ToString() != "InvalidRequest") return false;

        var regenerations = 0;
        var previous = DateTimeOffset.MinValue;
        foreach (var node in attempts)
        {
            if (node is not JsonObject attempt || attempt["StartedAtUtc"]?.GetValue<DateTimeOffset>() is not { } start ||
                attempt["SendInvokedAtUtc"]?.GetValue<DateTimeOffset>() is not { } sent ||
                attempt["CompletedAtUtc"]?.GetValue<DateTimeOffset>() is not { } end ||
                start < previous || sent < start || end < sent ||
                attempt["ProtocolComplete"]?.GetValue<bool>() == true || attempt["UsageKnown"]?.GetValue<bool>() == true ||
                attempt["AssembledBody"] is not null || attempt["ReceiptRetrievals"] is not (null or JsonArray { Count: 0 })) return false;
            previous = end;
            if (attempt["Status"] is null)
            {
                if (state.PendingCall!.Request.StructuredOutputSchema is null || attempt["FailurePhase"]?.ToString() != "response_body" ||
                    attempt["Body"] is not null) return false;
                if (attempt == attempts[^1])
                    return stalled && captured.MaxStructuralWhitespaceRegenerations is { } allowed &&
                        (allowed == regenerations || attempts.Count == captured.MaxAttempts) &&
                        end <= state.UpdatedAtUtc && attempt["TerminationStatus"]?.ToString() == StructuredOutputStalledException.Failure &&
                        attempt["StreamFailure"]?.ToString() == StructuredOutputStalledException.Failure &&
                        MatchesNativePartial(journal, attempt, StructuredOutputStalledException.Failure,
                            "blocked; structural whitespace regeneration exhausted");
                if (++regenerations > (captured.MaxStructuralWhitespaceRegenerations ?? 0) ||
                    !StructuredOutputStalledException.IsRecordedRegeneration(attempt.Deserialize(LLMHttpRetryJsonContext.Default.LLMHttpAttempt)) ||
                    !MatchesNativePartial(journal, attempt, StructuredOutputStalledException.Failure, StructuredOutputStalledException.Regenerate))
                    return false;
                continue;
            }

            var status = attempt["Status"]!.GetValue<int>();
            if (status is < 400 or > 599 || attempt["ObservedStatus"]?.GetValue<int>() != status ||
                attempt["FailurePhase"]?.ToString() != "provider_rejection" || attempt["ResponseBodyComplete"]?.GetValue<bool>() != true ||
                new[] { "Failure", "PartialBody", "PartialBodyBase64", "ProviderResponseId", "TerminationStatus", "StreamFailure" }.Any(k => attempt[k] is not null) ||
                attempt["Body"]?.ToString() is not { } body ||
                !(IsRetainedErrorOnlyBody(body) || IsCompletedGatewayError(attempt) ||
                    status >= 500 && attempt["ContentType"]?.ToString().Split(';')[0].Trim() == "text/plain" &&
                    body.Trim() == FormattableString.Invariant($"error code: {status}"))) return false;
            if (attempt == attempts[^1])
                return !stalled && failure["status_code"]?.GetValue<int>() == status && attempt["RetryDecision"]?.ToString() == "blocked; nonretryable outcome";
            if (status is not (429 or 500 or 502 or 503 or 504) || attempt["RetryDecision"]?.ToString() != "retry; captured transient-response policy")
                return false;
        }
        return false;
    }

    private static JsonArray ReceiptlessAttemptHolds(string requestId, JsonArray attempts, JsonObject budget, int input, int output, JsonObject journal)
    {
        if (budget["journaledAttempts"] is not JsonObject holds ||
            holds.Count(h => h.Key.StartsWith(requestId + ":attempt:", StringComparison.Ordinal)) != attempts.Count ||
            journal["cost_ceiling_eur"]?.GetValue<decimal>() is not (> 0 and var http))
            throw new InvalidOperationException("The terminal attempt inventory does not match the Server holds.");
        var result = new JsonArray();
        for (var i = 0; i < attempts.Count; i++)
        {
            var key = FormattableString.Invariant($"{requestId}:attempt:{i + 1}");
            if (holds[key] is not JsonObject hold || hold["verifiedUsage"] is not null ||
                hold["inputTokenCeiling"]?.GetValue<int>() != input || hold["outputTokenCeiling"]?.GetValue<int>() != output ||
                hold["reservedEstimatedCost"]?.GetValue<decimal>() is not (> 0 and var application))
                throw new InvalidOperationException("A physical attempt lacks an exact outstanding application hold.");
            result.Add(new JsonObject { ["application_attempt_id"] = key, ["physical_request_id"] = attempts[i]!["Id"]!.DeepClone(),
                ["observed_status"] = attempts[i]!["ObservedStatus"]!.DeepClone(), ["http_eur"] = http, ["application_eur"] = application,
                ["uncovered_eur"] = UncoveredApplicationReservation(application, http) });
        }
        return result;
    }

    private static decimal SumHolds(JsonArray holds, string name) =>
        LLMUsageBudgetScope.SumCostConservatively(holds.Select(h => h![name]!.GetValue<decimal>()).ToArray());

    private static bool ValidReceiptlessAttemptEvidence(JsonObject evidence)
    {
        if (evidence["source_evidence"]?.ToString() != "server_session_and_frozen_configuration" ||
            evidence["dispatch_certainty"]?.ToString() != "started" ||
            evidence["attempt_reservations"] is not JsonArray { Count: > 0 } holds ||
            evidence["accounting"]?["unknown_attempts"]?.GetValue<long>() != holds.Count ||
            evidence["request_id"]?.ToString() is not { } id ||
            new[] { "server_session_hash", "server_http_hash", "server_budget_hash", "failure_hash", "http_journal_hash", "configuration_hash" }
                .Any(k => evidence[k]?.ToString() is not { Length: 64 } hash || !hash.All(Uri.IsHexDigit))) return false;
        var physical = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < holds.Count; i++)
        {
            if (holds[i] is not JsonObject row || row["application_attempt_id"]?.ToString() != FormattableString.Invariant($"{id}:attempt:{i + 1}") ||
                row["physical_request_id"]?.ToString() is not { } key || !key.StartsWith(id + ":", StringComparison.Ordinal) || !physical.Add(key) ||
                row["application_eur"]?.GetValue<decimal>() is not (> 0 and var app) || row["http_eur"]?.GetValue<decimal>() is not (> 0 and var http) ||
                row["uncovered_eur"]?.GetValue<decimal>() != UncoveredApplicationReservation(app, http)) return false;
        }
        var terminal = holds[^1]!["observed_status"]?.GetValue<int>();
        if (evidence["outcome_evidence"]?.ToString() == "terminal_structural_whitespace_without_completion"
            ? terminal is not (>= 200 and < 300) : terminal is not (>= 400 and <= 599)) return false;
        return evidence["retained_application_reservation_eur"]?.GetValue<decimal>() == SumHolds(holds, "application_eur") &&
            evidence["uncovered_application_reservation_eur"]?.GetValue<decimal>() == SumHolds(holds, "uncovered_eur") &&
            evidence["exact_http_reservation_eur"]?.GetValue<decimal>() == SumHolds(holds, "http_eur");
    }
}
