using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.AI.Core;
using GnOuGo.Agent.Server.Planning;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;

internal sealed partial class BenchmarkCampaign
{
    // Both journals are authoritative. Only their overlapping physical reservations may be counted once.
    private async Task<JsonObject> InterruptedGenerationEvidenceAsync(string session, string id, CancellationToken ct)
    {
        async Task<JsonObject?> Server(string collection, string key) =>
            await Records.GetAsync(collection, "benchmark", key, Author, ct) is { } row ? JsonNode.Parse(row.Value)?.AsObject() : null;
        var key = session + ":" + id;
        var request = await LoadAsync("planning-evaluation-requests", id, ct);
        var journal = await LoadAsync(BenchmarkHttpJournal.Collection, id, ct);
        var server = await Server(PlanningModelJournal.HttpCollection, id);
        var budget = await Server(PlanningBudgetSink.Collection, session);
        var wire = journal?["transport"]?.Deserialize(LLMHttpRetryJsonContext.Default.LLMHttpRetryState);
        if (!id.StartsWith(session + ":", StringComparison.Ordinal) || request?["clientRequestId"]?.ToString() != id ||
            request["structuredOutputSchema"] is not JsonObject || request["structuredOutputStrict"]?.GetValue<bool>() != true ||
            request["tools"] is JsonArray { Count: > 0 } || request["useBackgroundMode"]?.GetValue<bool>() == true ||
            !JsonNode.DeepEquals(request, await Server(PlanningModelJournal.RequestCollection, key)) ||
            server?["session"]?.ToString() != session || server["tenant"]?.ToString() != "benchmark" || server["request_hash"]?.ToString() != Hash(request) ||
            journal?["effective_transport_policy"] is not JsonObject policy || policy["allow_http_recovery"]?.GetValue<bool>() != true ||
            journal["effective_transport_policy_hash"]?.ToString() != Hash(policy) || !JsonNode.DeepEquals(policy["planning_transport_policy"], server["policy"]) ||
            !JsonNode.DeepEquals(server["transport"], journal["transport"]) || wire is not { Attempts.Count: > 0 } ||
            server["reserved_attempts"]?.GetValue<int>() != wire.Attempts.Count || wire.Attempts.Any(a =>
                !a.Id.StartsWith(id + ":", StringComparison.Ordinal) || !InterruptedPlanningGeneration.IsOverload(wire, a)) ||
            wire.Attempts.Select(a => a.Id).Distinct(StringComparer.Ordinal).Count() != wire.Attempts.Count ||
            journal["usage"] is not null || await LoadAsync("planning-evaluation-receipts", id, ct) is not null ||
            await Server(PlanningModelJournal.Collection, key) is not null || budget?["estimatedCostCurrency"]?.ToString() != "EUR" ||
            budget["journaledAttempts"] is not JsonObject holds || journal["cost_ceiling_eur"]?.GetValue<decimal>() is not (> 0 and var ceiling))
            throw AdmissionFailure("interrupted_generation_evidence_changed");
        var uncovered = new JsonObject();
        for (var i = 1; i <= wire.Attempts.Count; i++)
        {
            var attempt = id + ":attempt:" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (holds[attempt] is not JsonObject hold || hold["verifiedUsage"] is not null ||
                hold["reservedEstimatedCost"]?.GetValue<decimal>() is not (> 0 and var amount) ||
                !JsonNode.DeepEquals(server["input_ceiling"], hold["inputTokenCeiling"]) ||
                !JsonNode.DeepEquals(server["output_ceiling"], hold["outputTokenCeiling"]) ||
                budget["releasedBeforeDispatch"]?[attempt] is not null)
                throw AdmissionFailure("interrupted_generation_reservation_changed");
            uncovered[attempt] = UncoveredApplicationReservation(amount, ceiling);
        }
        return new() { ["session"] = session, ["request_hash"] = Hash(request), ["http_hash"] = Hash(journal),
            ["server_http_hash"] = Hash(server), ["uncovered"] = uncovered };
    }

    internal async Task<bool> HasOtherInterruptedRequestAsync(PlanningSession state, CancellationToken ct)
    {
        var pending = state.PendingCall ?? throw AdmissionFailure("missing_interrupted_generation");
        var proof = await InterruptedGenerationEvidenceAsync(state.Request.SessionId, pending.Id, ct);
        if (proof["request_hash"]?.ToString() != PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(pending.Request, PlanningJsonContext.Default.LLMRequest)) ||
            await LoadAsync("planning-evaluation-closures", pending.Id, ct) is not null)
            throw AdmissionFailure("interrupted_generation_evidence_changed");
        return await HasUncertainRequestAsync(Id + ":" + pending.Id, ct);
    }

    internal async Task RecordGenerationReissueAsync(PlanningSession state, LLMRequest successor, string predecessor, CancellationToken ct)
    {
        var admitted = state.RequestMeasurements?.Where(row => row.Admission == "admitted").TakeLast(2).ToArray();
        if (state.PendingCall?.Id != successor.ClientRequestId || !successor.DisableTransportRetries ||
            admitted is not [var prior, var next] || prior.RequestId != predecessor || prior.Result != PlanningRequestMeasurement.InterruptedReissue ||
            next.RequestId != successor.ClientRequestId || next.ReissuedFrom != predecessor ||
            next.RequestHash != PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(successor, PlanningJsonContext.Default.LLMRequest)))
            throw AdmissionFailure("interrupted_generation_successor_changed");
        var proof = await InterruptedGenerationEvidenceAsync(state.Request.SessionId, predecessor, ct);
        var closure = new JsonObject { ["reason"] = PlanningRequestMeasurement.InterruptedReissue,
            ["successor"] = successor.ClientRequestId, ["evidence"] = proof };
        var existing = await LoadAsync("planning-evaluation-closures", predecessor, ct);
        if (existing is null) await SaveAsync("planning-evaluation-closures", predecessor, closure, ct);
        else if (!JsonNode.DeepEquals(existing, closure)) throw AdmissionFailure("interrupted_generation_successor_changed");
    }
}
