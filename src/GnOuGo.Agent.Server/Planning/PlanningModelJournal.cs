using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;
using GnOuGo.Flow.Integrations.Planning;
using GnOuGo.KeyVault.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace GnOuGo.Agent.Server.Planning;

/// <summary>Durable request receipts prevent replaying completed model work after a crash.</summary>
internal sealed class PlanningModelJournal(
    ILLMClient inner, IDbContextFactory<PlanningDbContext> contexts, IKeyVaultRecordStore records,
    string tenantId, string sessionId, LLMUsageBudgetScope budget, IModelUsageCostEstimator estimator, PlanningGenerationOptions? generation = null,
    ILLMCapabilityResolver? capabilities = null, PlanningRequest? planning = null,
    DateTimeOffset? planningDeadlineUtc = null, bool requireCapturedMetadata = false, IPlanningJournalObserver? observer = null) : ILLMClient, IModelAdmissionOwner, IPlanningConstructionAdmission
{
    internal const string Collection = "agent-planning-model-receipts-v11";
    internal const string RequestCollection = "agent-planning-model-requests-v11";
    internal const string HttpCollection = "agent-planning-model-http-v11";
    private static readonly Meter Metrics = new("GnOuGo.Agent.Planning");
    private static readonly Histogram<double> ProviderDuration = Metrics.CreateHistogram<double>("gen_ai.client.operation.duration", "s");
    private static readonly Histogram<long> TokenUsage = Metrics.CreateHistogram<long>("gen_ai.client.token.usage", "{token}");

    public Task AdmitConstructionAsync(LLMRequest request, int inputTokenCeiling, IReadOnlyList<int> outputTokenCeilings, CancellationToken ct)
        => budget.EnsureAllowanceAsync(request, estimator, inputTokenCeiling, outputTokenCeilings, "workflow.plan.construction", ct);

    public async Task RecoverSavedResponseAsync(LLMRequest request, CancellationToken ct)
    {
        if (planning is null || PlanningTransportPolicies.Read(planning) is null ||
            await records.GetAsync(Collection, tenantId, sessionId + ":" + request.ClientRequestId, EfPlanningSessionStore.Author, ct) is not null ||
            !await HttpJournal(request).HasSuccessfulResponseAsync(ct)) return;
        // The exclusive session lease and exact successful HTTP journal make this
        // receipt parsing only. It cannot start or retry a provider request.
        await CallAsync(request, ct);
    }

    private PlanningHttpModelJournal HttpJournal(LLMRequest request) => new(records, budget, planning!, request, estimator,
        HttpCollection, EfPlanningSessionStore.Author,
        planningDeadlineUtc ?? DateTimeOffset.UtcNow + (PlanningBudgetOptions.Parse(planning!.Options)?.MaxElapsed ?? TimeSpan.FromHours(5)),
        observer, inner as IPlanningPreDispatchEvidence);

    public async Task<LLMResponse> CallAsync(LLMRequest request, CancellationToken ct)
    {
        if (planning is not null)
            PlanningConstructionPhasePolicies.ValidateIssued(request, planning);
        else PlanningGenerationPolicy.Apply(request, generation ?? new());
        var key = request.ClientRequestId;
        if (string.IsNullOrWhiteSpace(key) || !key.StartsWith(sessionId + ":", StringComparison.Ordinal))
            throw new InvalidOperationException("A session-owned durable request identity is required before dispatch.");
        if (budget.Snapshot.ReleasedBeforeDispatch?.ContainsKey(key + ":attempt:1") == true)
            throw new PlanningConflictException("This undelivered planning request was closed before dispatch.");
        request.ClientRequestId = null;
        var requestHash = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
        request.ClientRequestId = key;
        if (!key.EndsWith(":" + requestHash, StringComparison.Ordinal))
            throw new InvalidOperationException("The reserved model request changed before dispatch.");
        await using var db = await contexts.CreateDbContextAsync(ct);
        var journaled = planning is not null && PlanningTransportPolicies.Read(planning) is not null;
        var tenant = tenantId;
        var session = sessionId;
        var queryCancellation = ct;
        var existing = await db.Calls.AsNoTracking().SingleOrDefaultAsync(c => c.TenantId == tenant && c.SessionId == session && c.RequestHash == key, queryCancellation);
        if (existing is not null)
        {
            var record = await records.GetAsync(Collection, tenantId, existing.PayloadKey, EfPlanningSessionStore.Author, ct);
            if (record is null && !journaled)
                throw new WorkflowRuntimeException(ErrorCodes.LlmBudgetUnverifiable, "A previous planning request has no durable completion receipt. Its usage cannot be verified; it was not dispatched again.");
            if (record is not null)
            {
                var completed = JsonSerializer.Deserialize(record.Value, PlanningJsonContext.Default.LLMResponse)
                    ?? throw new InvalidOperationException("The encrypted model receipt is invalid.");
                // Encryption and the index are separate stores. A crash after receipt persistence
                // can leave a reservation; the exact owned receipt safely completes that index.
                if (existing.Status != "completed")
                {
                    db.Attach(existing); existing.Status = "completed"; await db.SaveChangesAsync(ct);
                }
                Activity.Current?.SetTag("gnougo.llm.status", "replayed");
                return completed;
            }
            var reserved = await records.GetAsync(RequestCollection, tenantId, existing.PayloadKey, EfPlanningSessionStore.Author, ct);
            if (reserved?.Value != JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest))
                throw new PlanningConflictException("The retained planning request changed before HTTP recovery.");
        }
        if (requireCapturedMetadata && planning?.Options[CapturedPlanningModel.OptionName] is null)
            throw new WorkflowRuntimeException("MODEL_METADATA_CAPTURE_UNAVAILABLE", "Historical model metadata was not captured. Start a fresh session for new dispatch; exact completed receipts and accounting remain available.");
        if (!journaled || !await HttpJournal(request).HasSuccessfulResponseAsync(ct))
            await ModelRequestAdmission.ValidateAsync(request, capabilities ?? inner as ILLMCapabilityResolver,
                    planning is null ? generation?.MaxInputTokensPerRequest ?? 32_000 : PlanningConstructionInputPolicy.EffectiveLimit(planning, request), "planning", ct,
                    planning is not null && PlanningTokenThresholds.Advisory(planning));
        var row = existing ?? new PlanningCallIndex { TenantId = tenantId, SessionId = sessionId, RequestHash = key, PayloadKey = sessionId + ":" + key };
        if (existing is null)
        {
            db.Calls.Add(row);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { throw new PlanningConflictException("This model request was reserved by another session worker."); }

            var saved = await records.UpsertAsync(RequestCollection, tenantId, row.PayloadKey, JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest), EfPlanningSessionStore.Author, ct);
            await PlanningJournalObservation.PublishAsync(observer, RequestCollection, tenantId, sessionId, row.PayloadKey, saved.Value, saved.UpdatedAt.UtcTicks);
        }
        else db.Attach(row);
        MeasuredClient measured = inner is IPlanningFirstAttemptAdmission metered
            ? new MeasuredAdmissionClient(metered, tenantId) : new MeasuredClient(inner, tenantId);
        var response = journaled
            ? await HttpJournal(request).CallAsync(measured, allowInitialize: existing is null, ct)
            : await budget.CallAsync(measured, estimator, request, "workflow.plan.typed.model", ct);
        using var flush = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        // Publish replayable evidence only after its usage is durable. Neither flush
        // inherits a cancellation that arrived alongside the completed response.
        var receipt = await records.UpsertAsync(Collection, tenantId, row.PayloadKey, JsonSerializer.Serialize(response, PlanningJsonContext.Default.LLMResponse), EfPlanningSessionStore.Author, flush.Token);
        await PlanningJournalObservation.PublishAsync(observer, Collection, tenantId, sessionId, row.PayloadKey, receipt.Value, receipt.UpdatedAt.UtcTicks);
        RecordTokens(response.Usage, request.Model);
        row.Status = "completed";
        await db.SaveChangesAsync(flush.Token);
        return response;
    }

    private void RecordTokens(JsonNode? usage, string model)
    {
        // Each durable dispatch emits usage once. Replayed receipts return before this point.
        foreach (var (kind, names) in new[] { ("input", new[] { "input_tokens", "prompt_tokens", "inputTokens" }), ("output", new[] { "output_tokens", "completion_tokens", "outputTokens" }) })
            foreach (var name in names)
                if (usage?[name] is JsonValue value && value.TryGetValue<long>(out var tokens) && tokens >= 0)
                {
                    TokenUsage.Record(tokens, new KeyValuePair<string, object?>("gen_ai.token.type", kind), new KeyValuePair<string, object?>("gen_ai.operation.name", "chat"),
                        new KeyValuePair<string, object?>("gen_ai.request.model", model), new KeyValuePair<string, object?>("tenant.id", tenantId));
                    break;
                }
    }

    private sealed class MeasuredAdmissionClient(IPlanningFirstAttemptAdmission metered, string tenant)
        : MeasuredClient(metered, tenant), IPlanningFirstAttemptAdmission
    {
        public Task<LLMResponse> CallWithAdmissionAsync(LLMRequest request, Func<CancellationToken, Task> reserve, CancellationToken ct)
            => MeasureAsync(request, () => ((IPlanningFirstAttemptAdmission)Inner).CallWithAdmissionAsync(request, reserve, ct));
    }

    private class MeasuredClient(ILLMClient client, string tenant) : ILLMClient
    {
        protected ILLMClient Inner => client;
        public Task<LLMResponse> CallAsync(LLMRequest request, CancellationToken ct) => MeasureAsync(request, () => client.CallAsync(request, ct));

        protected async Task<LLMResponse> MeasureAsync(LLMRequest request, Func<Task<LLMResponse>> call)
        {
            var started = Stopwatch.StartNew();
            try { return await call(); }
            finally
            {
                ProviderDuration.Record(started.Elapsed.TotalSeconds, new KeyValuePair<string, object?>("gen_ai.operation.name", "chat"),
                    new KeyValuePair<string, object?>("gen_ai.request.model", request.Model), new KeyValuePair<string, object?>("tenant.id", tenant));
            }
        }
    }
}

internal sealed class PlanningBudgetSink(IKeyVaultRecordStore records, string tenantId, string sessionId) : ILLMUsageBudgetSink
{
    internal const string Collection = "agent-planning-budgets-v11";
    public async ValueTask PersistAsync(LLMUsageBudgetSnapshot snapshot, CancellationToken ct)
        => await records.UpsertAsync(Collection, tenantId, sessionId, JsonSerializer.Serialize(snapshot, PlanningJsonContext.Default.LLMUsageBudgetSnapshot), EfPlanningSessionStore.Author, ct);
}
