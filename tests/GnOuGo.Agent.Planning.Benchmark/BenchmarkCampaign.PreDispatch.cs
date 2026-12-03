using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Integrations.Planning;
using GnOuGo.Flow.Planning;

internal sealed partial class KeyVaultBenchmarkModel : IPlanningPreDispatchEvidence
{
    public Task<bool> IsUnsentAsync(PlanningRequest owner, LLMRequest issued, CancellationToken ct) =>
        _campaign.IsUnsentPlanningRequestAsync(owner, issued, ct);
}

internal sealed partial class BenchmarkCampaign
{
    // Both journals persist physical intent before SendAsync. Only the initialized
    // campaign journal from the interrupted dispatch can attest to an empty wire.
    internal async Task<bool> IsUnsentPlanningRequestAsync(PlanningRequest owner, LLMRequest issued, CancellationToken ct)
    {
        if (owner.TenantId != "benchmark" || issued.ClientRequestId is not { } id ||
            !id.StartsWith(owner.SessionId + ":", StringComparison.Ordinal) || issued.UseBackgroundMode == true ||
            issued.Tools is { Count: > 0 } || PlanningTransportPolicies.Read(owner) is not { } transport) return false;
        var wire = await LoadAsync(BenchmarkHttpJournal.Collection, id, ct);
        var failure = await LoadAsync("planning-evaluation-failures", id, ct);
        if (wire?["effective_transport_policy"] is not JsonObject policy ||
            wire["effective_transport_policy_hash"]?.ToString() != PlanningGraphCompiler.Fingerprint(policy.ToJsonString()) ||
            policy["allow_http_recovery"]?.GetValue<bool>() != true ||
            !JsonNode.DeepEquals(policy["planning_transport_policy"], JsonSerializer.SerializeToNode(transport, PlanningJsonContext.Default.PlanningTransportPolicy)) ||
            !JsonNode.DeepEquals(wire["transport"], new JsonObject { ["Fingerprint"] = "", ["Attempts"] = new JsonArray(), ["DelayMilliseconds"] = 0 }) ||
            wire["usage"] is not null || failure?["stage"]?.ToString() != "dispatch" ||
            failure["exception_type"]?.ToString() is not ("OperationCanceledException" or "TaskCanceledException") ||
            failure["attempt_count"] is not null || failure["status_code"] is not null ||
            await LoadAsync("planning-evaluation-receipts", id, ct) is not null ||
            await LoadAsync("planning-evaluation-closures", id, ct) is not null) return false;
        return JsonNode.DeepEquals(await LoadAsync("planning-evaluation-requests", id, ct),
            JsonSerializer.SerializeToNode(issued, PlanningJsonContext.Default.LLMRequest));
    }

    internal async Task<bool> HasOtherUncertainRequestAsync(PlanningSession state, CancellationToken ct)
    {
        if (state.PendingCall is not { } pending || pending.Id != pending.Request.ClientRequestId ||
            !await IsUnsentPlanningRequestAsync(state.Request, pending.Request, ct)) return true;
        return await HasUncertainRequestAsync(Id + ":" + pending.Id, ct);
    }
}
