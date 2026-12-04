using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;
using Microsoft.EntityFrameworkCore;

namespace GnOuGo.Agent.Server.Planning;

/// <summary>Independent host journal and observation checked under the session owner lease.</summary>
public interface IPlanningExpiredRequestEvidence
{
    Task VerifyAsync(PlanningSession state, CancellationToken ct);
}

public sealed partial class PlanningSessionService
{
    internal const string ResolveUnsentCommand = "resolve_unsent";
    internal const string ResolveExpiredUnsentCommand = "resolve_expired_unsent";
    private const string UnsentResolved = "resolved_before_dispatch";

    // Submit owns the tenant/session lease for the entire evidence and accounting transition.
    private async Task<PlanningSession> ResolveUnsentAsync(PlanningSession state, PlanningCommand command, CancellationToken ct)
    {
        var id = command.RequestId;
        var expired = command.Kind == ResolveExpiredUnsentCommand;
        if (state.PendingCall is null && id is not null &&
            (command.ExpectedRevision == state.Revision || command.ExpectedRevision == state.Revision - 1) &&
            state.InspectionEvents?.LastOrDefault() is { State: UnsentResolved } resolved && resolved.RequestId == id &&
            state.Usage?.ReleasedBeforeDispatch?.ContainsKey(id + ":attempt:1") == true &&
            state.RequestMeasurements?.SingleOrDefault(row => row.RequestId == id)?.Result ==
                (expired ? "expired_before_dispatch" : "financial_refusal_before_dispatch"))
            return state;
        if (state.Revision != command.ExpectedRevision)
            throw new PlanningConflictException("The session changed; reload its current revision.");
        if (state.SchemaVersion != 11 || state.Status != (expired ? PlanningStatus.Generating : PlanningStatus.Stopped) ||
            state.PendingCall is not { } pending || pending.Id != id || pending.Request.ClientRequestId != id ||
            state.Phase != (pending.Purpose == "replan" ? PlanningPhase.Replanning : pending.Purpose) ||
            pending.Request is { UseBackgroundMode: true } or { Tools.Count: > 0 } ||
            !expired && !state.Diagnostics.Any(d => d.Required && d.Code == ErrorCodes.LlmBudgetExceeded &&
                d.BudgetFailure?.DispatchStatus == "not_started"))
            throw new PlanningConflictException("The issued request and session status must match the pre-dispatch disposition.");

        if (expired)
        {
            if (expiredRequestEvidence is null || state.ApprovedHash is not null || state.SavedAgentId is not null ||
                state.PendingQuestions is not null || state.Diagnostics.Any(d => d.Required))
                throw UnsentEvidenceConflict();
            await expiredRequestEvidence.VerifyAsync(state, ct);
        }

        var tenant = Tenant;
        var session = state.Request.SessionId;
        var key = session + ":" + id;
        var author = EfPlanningSessionStore.Author;
        var original = JsonSerializer.Serialize(pending.Request, PlanningJsonContext.Default.LLMRequest);
        var fingerprint = PlanningGraphCompiler.Fingerprint(original);
        var unhashed = JsonNode.Parse(original)!.AsObject();
        unhashed["clientRequestId"] = null;
        var issuedHash = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(
            unhashed.Deserialize(PlanningJsonContext.Default.LLMRequest)!, PlanningJsonContext.Default.LLMRequest));
        if (state.RequestMeasurements?.SingleOrDefault(item => item.RequestId == id) is not
                { Admission: "admitted" } measurement || measurement.Result != (expired ? null : "financial_refusal_before_dispatch") ||
            measurement.RequestHash != fingerprint || measurement.Phase != pending.Purpose ||
            !pending.Id.StartsWith(session + ":", StringComparison.Ordinal) ||
            !pending.Id.EndsWith(":" + issuedHash, StringComparison.Ordinal) ||
            (await records.GetAsync(PlanningModelJournal.RequestCollection, tenant, key, author, ct))?.Value != original ||
            await records.GetAsync(PlanningModelJournal.Collection, tenant, key, author, ct) is not null)
            throw UnsentEvidenceConflict();

        await using var db = await contexts.CreateDbContextAsync(ct);
        var queryCancellation = ct;
        if (!await db.Calls.AnyAsync(call => call.TenantId == tenant && call.SessionId == session && call.RequestHash == id &&
                call.PayloadKey == key && call.Status == "reserved", queryCancellation))
            throw UnsentEvidenceConflict();
        var http = await records.GetAsync(PlanningModelJournal.HttpCollection, tenant, pending.Id, author, ct);
        var saved = await records.GetAsync(PlanningBudgetSink.Collection, tenant, session, author, ct);
        var usage = saved is null ? null : JsonSerializer.Deserialize(saved.Value, PlanningJsonContext.Default.LLMUsageBudgetSnapshot);
        var attemptId = pending.Id + ":attempt:1";
        var reservation = usage?.JournaledAttempts?.GetValueOrDefault(attemptId) ??
            usage?.ReleasedBeforeDispatch?.GetValueOrDefault(attemptId);
        var policy = PlanningTransportPolicies.Read(state.Request);
        if (http is null || JsonNode.Parse(http.Value) is not JsonObject transport || usage is null ||
            policy is null || reservation is not { VerifiedUsage: null } ||
            !JsonNode.DeepEquals(transport["version"], JsonValue.Create(1)) ||
            transport["tenant"]?.ToString() != tenant || transport["session"]?.ToString() != session ||
            transport["request_hash"]?.ToString() != fingerprint ||
            !JsonNode.DeepEquals(transport["policy"], JsonSerializer.SerializeToNode(policy, PlanningJsonContext.Default.PlanningTransportPolicy)) ||
            !JsonNode.DeepEquals(transport["reserved_attempts"], JsonValue.Create(1)) ||
            expired && (transport["deadline_utc"]?.GetValue<DateTimeOffset>() is not { } deadline || deadline > DateTimeOffset.UtcNow) ||
            !transport.ContainsKey("transport") || transport["transport"] is not null ||
            !JsonNode.DeepEquals(transport["input_ceiling"], JsonValue.Create(reservation.InputTokenCeiling)) ||
            !JsonNode.DeepEquals(transport["output_ceiling"], JsonValue.Create(reservation.OutputTokenCeiling)) ||
            reservation.OutputTokenCeiling != pending.Request.MaxTokens ||
            usage.JournaledAttempts?.Keys.Any(attempt => attempt != attemptId && attempt.StartsWith(pending.Id + ":attempt:", StringComparison.Ordinal)) == true)
            throw UnsentEvidenceConflict();

        LLMUsageBudgetSnapshot updated;
        try { updated = LLMUsageBudgetScope.ReleaseUnsentJournaledAttempt(usage, attemptId); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { throw UnsentEvidenceConflict(); }
        // The atomic budget write carries both the original hold and its replay barrier.
        // If session publication is interrupted, the same command can finish under the lease.
        if (!ReferenceEquals(usage, updated)) await new PlanningBudgetSink(records, tenant, session).PersistAsync(updated, ct);
        state.Usage = updated;
        state.PendingCall = null;
        state.Diagnostics.RemoveAll(d => d.Code == ErrorCodes.LlmBudgetExceeded && d.BudgetFailure?.DispatchStatus == "not_started");
        state.Status = PlanningStatus.Stopped;
        if (expired) measurement.Result = "expired_before_dispatch";
        PlanningInspection.Record(state, pending.Purpose, UnsentResolved, expired
            ? "Both journals verified expiry before first dispatch. Released the original reservation for scoped continuation."
            : "Verified refusal before dispatch. Released the pre-dispatch reservation.", pending.Id);
        var previousRevision = state.Revision++;
        state.UpdatedAtUtc = DateTimeOffset.UtcNow;
        if (!await store.TrySaveAsync(state, previousRevision, ct)) throw new PlanningConflictException("A newer planning revision was saved.");
        return state;
    }

    private static PlanningConflictException UnsentEvidenceConflict() =>
        new("The exact request, empty transport, and pre-dispatch reservation must agree. No verified disposition is available.");
}
