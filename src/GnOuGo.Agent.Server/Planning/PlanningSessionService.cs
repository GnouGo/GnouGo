using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using GnOuGo.Agent.Server.Configuration;
using GnOuGo.Agent.Server.SmartFlow;
using GnOuGo.Agent.Shared;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Integrations;
using GnOuGo.Flow.Planning;
using GnOuGo.KeyVault.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace GnOuGo.Agent.Server.Planning;

/// <summary>Optional host cancellation at a settled boundary under the session lease.</summary>
public interface IPlanningCancellationPolicy
{
    bool ShouldCancel(PlanningSession state);
}

/// <summary>Owns planning lifetime independently of a browser connection.</summary>
public sealed partial class PlanningSessionService(
    IPlanningSessionStore store,
    IDbContextFactory<PlanningDbContext> contexts,
    IKeyVaultRecordStore records,
    SecureWorkflowRuntimeFactory runtimeFactory,
    IWorkflowPlanner planner,
    IExchangeRateProvider exchangeRates,
    IOptions<WorkflowPlanningBudgetSettings> budgetSettings,
    IOptions<TypedWorkflowPlanningSettings> settings,
    IOptions<OpenTelemetrySettings> telemetrySettings,
    ILogger<PlanningSessionService> logger,
    PlanningHostPolicy? hostPolicy = null, IEnumerable<IPlanningDiscoveryRecoveryGuard>? discoveryRecoveryGuards = null,
    IPlanningApprovalReviewProvider? approvalReviews = null, GnOuGo.Files.Core.DurableFileStore? files = null, OwnerRetentionPolicy? ownerRetention = null,
    GnOuGo.Flow.Integrations.Planning.WorkflowPlanningRuntimeFactory? workflowOwners = null,
    IPlanningExpiredRequestEvidence? expiredRequestEvidence = null, IPlanningCancellationPolicy? cancellationPolicy = null) : BackgroundService
{
    private readonly Channel<string> _queue = Channel.CreateUnbounded<string>();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task> _running = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _interrupts = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _sessionSlots = new(2, 2);
    private string Tenant => WorkflowExecutionTenant.Resolve(telemetrySettings);
    private static readonly ActivitySource Activities = new("GnOuGo.Agent.Planning");
    private static readonly Meter Metrics = new("GnOuGo.Agent.Planning");
    private static readonly Histogram<double> PhaseDuration = Metrics.CreateHistogram<double>("gnougo.planning.phase.duration", "s");
    private static readonly Counter<long> Outcomes = Metrics.CreateCounter<long>("gnougo.planning.outcomes");
    private static readonly Histogram<double> QueueDuration = Metrics.CreateHistogram<double>("gnougo.planning.queue.duration", "s");

    private Task<FileStream?> AcquireOwnerAsync(string id, CancellationToken ct) =>
        store is EfPlanningSessionStore persistent ? persistent.TryAcquireLeaseAsync(Tenant, id, ct) :
            PlanningSessionLease.TryAcquireAsync(contexts, Tenant, id, ct);

    public Task<PlanningSession?> GetAsync(string id, CancellationToken ct) => store.LoadAsync(Tenant, id, ct);
    public Task<IReadOnlyList<PlanningSession>> ListAsync(CancellationToken ct) => store.ListAsync(Tenant, ct);

    internal async Task<PlanningDiscoveryReport?> InspectDiscoveryAsync(string id, bool workflow, CancellationToken ct)
    {
        var inspection = await InspectAsync(id, workflow, ct);
        return inspection?.Session is { } session
            ? await PlanningDiscoveryInspection.ReadAsync(records, Tenant, session, workflow, ct) : null;
    }

    // Workflow-owned sessions are inspection-only here. Their original runtime owns all commands.
    private const string WorkflowSessions = "flow-planning-sessions-v11";
    public async Task<PlanningSession?> GetWorkflowSessionAsync(string id, CancellationToken ct)
    {
        return (await InspectAsync(id, true, ct))?.RequireSession();
    }

    private GnOuGo.Flow.Integrations.Planning.WorkflowPlanningRuntimeFactory WorkflowOwners() =>
        workflowOwners ?? new(records, GnOuGo.Workspace.GnOuGoWorkspace.ResolveDatabasePath(null, AppContext.BaseDirectory, ".GnOuGo/data/flow-planning-v11/leases"),
            null, ownerRetention ?? OwnerRetentionPolicy.Default, files);

    public async Task<IReadOnlyList<PlanningSession>> ListWorkflowSessionsAsync(CancellationToken ct)
    {
        var result = new List<PlanningSession>();
        await foreach (var id in records.EnumerateKeysAsync(WorkflowSessions, Tenant, "", EfPlanningSessionStore.Author, ct))
            if ((await InspectAsync(id, true, ct))?.Session is { } session) result.Add(session);
        return result.OrderByDescending(s => s.UpdatedAtUtc).ToArray();
    }

    internal async Task<IReadOnlyList<PlanningSessionListEntry>> ListHistoryAsync(CancellationToken ct)
    {
        var designer = await EfPlanningSessionStore.InspectAllAsync(contexts, records, Tenant, ct, ownerRetention?.Clock);
        var entries = designer.Select(s => s.Entry).ToList();
        await foreach (var id in records.EnumerateKeysAsync(WorkflowSessions, Tenant, "", EfPlanningSessionStore.Author, ct))
            if (await InspectAsync(id, true, ct) is { Session: not null } current) entries.Add(current.Entry);
        return entries.OrderByDescending(s => s.UpdatedAtUtc).ToArray();
    }

    internal async Task<PlanningSessionInspection?> InspectAsync(string id, bool workflow, CancellationToken ct)
    {
        if (workflow)
        {
            var record = await records.GetAsync(WorkflowSessions, Tenant, id, EfPlanningSessionStore.Author, ct);
            var entry = record is null ? null : ReadWorkflowSession(record);
            if (entry is { Session: null }) return entry;
            return entry?.Session is { } session && await WorkflowOwners().AvailableAsync(Tenant, id, session.Retention, ct) ? entry : null;
        }
        return await EfPlanningSessionStore.InspectOwnerAsync(contexts, records, Tenant, id, ct, ownerRetention?.Clock);
    }

    private PlanningSessionInspection ReadWorkflowSession(KeyVaultRecordValue record)
        => PlanningSessionHistory.Read(record.Value, Tenant, record.Key, true, record.UpdatedAt);

    internal bool AutomaticCorrectionEnabled => settings.Value.AutomaticCorrectionEnabled;

    public Task<PlanningSession> StartAsync(string name, string prompt, bool reviseExisting, CancellationToken ct, JsonObject? failureEvidence = null, string mode = PlanningMode.Interactive, string? constructionPreset = null, string thresholdMode = "strict", PlanningDiagnosticGrant? diagnosticGrant = null)
        => StartCoreAsync(name, prompt, reviseExisting, ct, failureEvidence, mode, null, null, constructionPreset, thresholdMode, diagnosticGrant);

    internal Task<PlanningSession> StartAsync(PlanningStartDto request, string thresholdMode, PlanningDiagnosticGrant? grant, CancellationToken ct)
        => StartCoreAsync(request.Name, request.Prompt, request.ReviseExisting, ct, null, request.Mode, null, null,
            request.ConstructionPreset, thresholdMode, grant, request.AcceptedPlanSource);

    internal Task<PlanningSession> StartFailureRevisionAsync(string name, string prompt, string runId, string artifactHash,
        JsonObject evidence, string mode, CancellationToken ct)
        => StartCoreAsync(name, prompt, true, ct, evidence, mode, runId, artifactHash);

    private async Task<PlanningSession> StartCoreAsync(string name, string prompt, bool reviseExisting, CancellationToken ct,
        JsonObject? failureEvidence, string mode, string? runId, string? artifactHash, string? constructionPreset = null, string thresholdMode = "strict", PlanningDiagnosticGrant? diagnosticGrant = null, AcceptedPlanSourceDto? acceptedPlanSource = null)
    {
        if (acceptedPlanSource is not null && diagnosticGrant is null)
            throw new UnauthorizedAccessException("Starting from another session requires authenticated operator access.");
        if (acceptedPlanSource is not null && (reviseExisting || failureEvidence is not null))
            throw new ArgumentException("An accepted plan source needs a new, independent workflow.");
        PlanningMode.Validate(mode);
        var preset = settings.Value.ResolvePreset(constructionPreset);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        // A staged repair may have no additional business request. The authenticated
        // source must still supply a complete original before capture.
        if (acceptedPlanSource?.AwaitScopedRevision != true || prompt != "")
            ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        name = name.Trim();
        if (name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/') || name.Contains('\\')) throw new ArgumentException("The agent name is invalid.");
        var automaticId = runId is null ? null : PlanningGraphCompiler.Fingerprint(new JsonArray(Tenant, runId, artifactHash).ToJsonString())[..32];
        if (automaticId is not null && await store.LoadAsync(Tenant, automaticId, ct) is { } retained) return retained;
        await using var runtime = await runtimeFactory.CreateAsync(ct);
        var provider = runtime.Options.DefaultProvider;
        var model = runtime.Options.DefaultModel;
        if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(model)) throw new InvalidOperationException("Configure a default model before creating a workflow.");
        await using var agent = await runtime.McpClientFactory.GetClientAsync("GnOuGo.Agent.Mcp", ct);
        var existing = await agent.CallToolAsync("agent_get_by_name", new JsonObject { ["name"] = name }, ct);
        var response = existing.Content as JsonObject;
        var found = response?["success"]?.GetValue<bool>() == true;
        if (reviseExisting && !found) throw new InvalidOperationException("The agent to revise was not found.");
        if (!reviseExisting && found) throw new InvalidOperationException("An agent with that name already exists.");
        if (!found && response?["error_code"]?.GetValue<string>() != "NOT_FOUND") throw new InvalidOperationException("Agent name availability could not be established.");
        var original = response?["agent"]?["workflow"]?.GetValue<string>();
        if (automaticId is not null && (original is null || PlanningGraphCompiler.Fingerprint(original) != artifactHash))
            throw new InvalidOperationException("The saved workflow changed after the failed execution. Review its current revision explicitly.");
        var savedSource = original is null ? null : (await store.ListAsync(Tenant, ct))
            .Where(s => s.Plan is not null && s.Yaml == original && s.SavedAgentId == response!["agent"]!["id"]!.ToString())
            .OrderByDescending(s => s.UpdatedAtUtc).FirstOrDefault();
        if (failureEvidence is not null && constructionPreset is null && savedSource is not null)
            preset = CapturedPreset(savedSource);
        var options = CreateOptions(provider, model, preset);
        if (reviseExisting)
            options["host_save"] = new JsonObject { ["agent_id"] = response!["agent"]!["id"]!.DeepClone(), ["original_hash"] = PlanningGraphCompiler.Fingerprint(original!) };
        var state = new PlanningSession
        {
            Construction = new() { Limits = new() { PhasePolicy = settings.Value.PhasePolicy,
                DraftOutputTokens = settings.Value.DraftOutputTokens, ReviewOutputTokens = settings.Value.ReviewOutputTokens } },
            Request = new PlanningRequest
            {
                Mode = mode,
                TenantId = Tenant,
                Name = name,
                Prompt = prompt.Trim(),
                FailureEvidence = failureEvidence?.DeepClone().AsObject(),
                Options = options,
                Policy = CreatePolicy(preset),
                MaxModelCalls = settings.Value.Calls(preset),
                MaxReplanAttempts = settings.Value.Corrections(preset),
                Generation = new() { Reasoning = settings.Value.Reasoning, MaxInputTokensPerRequest = settings.Value.MaxInputTokensPerRequest, MaxOutputTokens = settings.Value.MaxOutputTokens }
            },
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        if (automaticId is not null)
        {
            state.Request.SessionId = automaticId;
            state.Request.Options["failed_execution"] = new JsonObject { ["run"] = runId, ["artifact"] = artifactHash };
        }
        if (original is not null)
        {
            var saved = savedSource;
            state.Request.Baseline = saved?.Plan;
            if (failureEvidence is not null && saved?.Requirements is not null)
            {
                state.Requirements = saved.Requirements;
                state.Request.Policy = saved.Request.Policy;
                state.Catalog = saved.Catalog;
                state.Discovery = saved.Discovery;
            }
            if (saved is null) state.Request.RevisionContext = "No saved TaskPlan exists. Regenerate from the newly stated requirements and require renewed approval; the original authored workflow remains unchanged.";
            if (automaticId is not null && (saved?.Plan is null || saved.Requirements is null))
            {
                state.Status = PlanningStatus.Clarification;
                state.PendingQuestions = [new("preserve_authored_intent", "Describe the intended behavior and outputs to preserve when revising this authored workflow. The original will remain unchanged.", [], null)];
            }
        }
        IReadOnlyList<string>? baselineRequirements = null;
        if (acceptedPlanSource is not null)
        {
            if (!Guid.TryParseExact(acceptedPlanSource.SessionId, "N", out _)) throw new ArgumentException("Invalid source session.");
            var source = await store.LoadAsync(Tenant, acceptedPlanSource.SessionId, ct);
            if (source is null && acceptedPlanSource.AwaitScopedRevision && prompt.Length == 0 && store is EfPlanningSessionStore persisted)
                source = await persisted.ReadSavedBaselineAsync(Tenant, acceptedPlanSource.SessionId, acceptedPlanSource.Revision, ct);
            if (source is null) throw new KeyNotFoundException();
            baselineRequirements = AcceptedPlanningBaseline.Prepare(state, source, acceptedPlanSource, GnOuGo.Workspace.GnOuGoWorkspace.ResolveDefaultWorkingDirectory());
        }
        Task ValidateBaselineAsync()
        {
            var validation = new WorkflowPlanningRuntime(runtime.ConfigureAgentRunners(new WorkflowEngine
                { McpClientFactory = runtime.McpClientFactory, PlanningPolicy = state.Request.Policy }), (_, _) => Task.CompletedTask);
            return AcceptedPlanningBaseline.ValidateAsync(state, baselineRequirements!, acceptedPlanSource!.SchemaChanges, validation, ct);
        }
        if (hostPolicy is not null)
            await hostPolicy.CaptureAsync(state, runtime.Options, thresholdMode, diagnosticGrant, ct, applicationOwnsLimits: true,
                validateCreation: baselineRequirements is null ? null : ValidateBaselineAsync);
        else
        {
            if (thresholdMode != "strict") throw new UnauthorizedAccessException("This host has no diagnostic authority.");
            PlanningSessionCreation.Capture(state);
            if (baselineRequirements is not null) await ValidateBaselineAsync();
        }
        PlanningGenerationPolicy.Validate(state.Request.Generation, PlanningTokenThresholds.OptimizationAdvisory(state.Request));
        if (acceptedPlanSource?.AwaitScopedRevision == true)
        {
            state.Status = PlanningStatus.Stopped;
            state.Diagnostics.Add(new(AcceptedPlanningBaseline.AwaitingRevision, "/plan",
                "The operator requested a scoped revision before planning from the imported checkpoint.", Required: false));
        }
        if (!await store.TrySaveAsync(state, expectedRevision: null, ct))
        {
            if (automaticId is not null && await store.LoadAsync(Tenant, automaticId, ct) is { } winner) return winner;
            throw new PlanningConflictException("The planning session already exists.");
        }
        if (files is not null && runId is not null)
            await files.TransferReferencesAsync(Tenant, new(GnOuGo.Files.Core.FileOwnerKind.Execution, runId),
                new(GnOuGo.Files.Core.FileOwnerKind.Planning, state.Request.SessionId), failureEvidence, ct);
        if (!PlanningStatus.IsWaiting(state.Status) && !PlanningStatus.IsTerminal(state.Status)) _queue.Writer.TryWrite(state.Request.SessionId);
        return state;
    }

    internal const string ReissueInterrupted = "reissue_interrupted_generation";

    public async Task<PlanningSession> SubmitAsync(string id, PlanningCommand command, CancellationToken ct, PlanningDiagnosticGrant? operatorGrant = null)
    {
        if (command.Kind is "recover_discovery" or "resume_discovery" or ResolveUnsentCommand or ResolveExpiredUnsentCommand or ReissueInterrupted && operatorGrant is null)
            throw new UnauthorizedAccessException("Planning recovery requires authenticated local operator access.");
        if (command.Kind == "cancel") return await RequestCancellationAsync(id, command, ct);
        var gate = _locks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        PlanningSession result;
        try
        {
            await using var lease = await AcquireOwnerAsync(id, ct)
                ?? throw new PlanningConflictException("This planning session is active in another worker. Reload it after processing completes.");
            var current = await store.LoadAsync(Tenant, id, ct) ?? throw new KeyNotFoundException("Planning session not found.");
            if (command.Kind is ResolveUnsentCommand or ResolveExpiredUnsentCommand)
            {
                if (await IsCancellationRequestedAsync(current, ct)) throw new PlanningConflictException("Cancellation is pending for this revision.");
                return await ResolveUnsentAsync(current, command, ct);
            }
            if (current.Revision != command.ExpectedRevision) throw new PlanningConflictException("The session changed; reload its current revision.");
            if (await IsCancellationRequestedAsync(current, ct)) throw new PlanningConflictException("Cancellation is pending for this revision.");
            if (command.Kind is "recover_discovery" or "resume_discovery")
            {
                await RequireDiscoveryRecoverySafeAsync(current, ct);
                result = await RecoverDiscoveryAsync(current, command, ct);
            }
            else result = command.Kind == "save" ? await SaveAsync(current, command, ct) : await AdvanceAsync(current, command, ct);
        }
        finally { gate.Release(); }
        if (!PlanningStatus.IsWaiting(result.Status) && !PlanningStatus.IsTerminal(result.Status))
        {
            // Publish the wake-up after releasing command ownership. A previous
            // owner may still be finishing its monitoring scope after publishing
            // the question; don't let its final task hide this continuation.
            if (_running.TryGetValue(id, out var previous)) await previous.WaitAsync(ct);
            _queue.Writer.TryWrite(id);
        }
        return result;
    }

    public override async Task StartAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.Database.EnsureCreatedAsync(ct);
        if (settings.Value.RebuildTenantIndex && store is EfPlanningSessionStore durable) await durable.RebuildIndexAsync(Tenant, ct);
        await base.StartAsync(ct);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Value.BackgroundProcessingEnabled) return;
        await QueueRecoveryAsync(stoppingToken);
        var recovery = RecoverAsync(stoppingToken);
        try
        {
            await foreach (var id in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                if (_running.TryGetValue(id, out var running) && !running.IsCompleted) continue;
                _running[id] = RunAsync(id, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        await Task.WhenAll(_running.Values); await recovery;
    }
    private async Task RecoverAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(ct)) await QueueRecoveryAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task QueueRecoveryAsync(CancellationToken ct)
    {
        try
        {
            // Select index coordinates first; never decrypt the tenant's historical
            // sessions just to wake active owners or deliver cancellation markers.
            await using var db = await contexts.CreateDbContextAsync(ct);
            var queryCancellation = ct;
            var tenant = Tenant;
            string? after = null;
            while (true)
            {
                var ids = await db.Sessions.AsNoTracking().Where(s => s.TenantId == tenant &&
                    s.Status != PlanningStatus.Clarification && s.Status != PlanningStatus.FinalReview && s.Status != PlanningStatus.DiscoveryRecovery &&
                    s.Status != PlanningStatus.Approved && s.Status != PlanningStatus.Saved && s.Status != PlanningStatus.Stopped &&
                    s.Status != PlanningStatus.Failed && s.Status != PlanningStatus.Cancelled &&
                    (after == null || string.Compare(s.SessionId, after) > 0))
                    .OrderBy(s => s.SessionId).Select(s => s.SessionId).Take(100).ToListAsync(queryCancellation);
                foreach (var id in ids) _queue.Writer.TryWrite(id);
                if (ids.Count < 100) break;
                after = ids[^1];
            }
            if (records is IKeyVaultRecordReader reader)
            {
                KeyVaultRecordCursor? cursor = null;
                while (true)
                {
                    var page = await reader.QueryMetadataAsync(Cancellations, Tenant, "", EfPlanningSessionStore.Author, cursor, ct: ct);
                    foreach (var marker in page.Records)
                    {
                        var id = marker.Key;
                        if (await db.Sessions.AsNoTracking().AnyAsync(s => s.TenantId == tenant && s.SessionId == id &&
                            s.Status != PlanningStatus.Cancelled && s.Status != PlanningStatus.Saved, queryCancellation)) _queue.Writer.TryWrite(id);
                    }
                    if (!page.HasMore) break;
                    cursor = page.Next ?? throw new InvalidOperationException("Missing cancellation metadata cursor.");
                }
            }
            else
                foreach (var marker in await records.ListAsync(Cancellations, Tenant, EfPlanningSessionStore.Author, ct)) _queue.Writer.TryWrite(marker.Key);
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            logger.LogError("Planning recovery is suspended after {ErrorType}; the next recovery tick will retry retained work.", ex.GetType().Name);
        }
    }

    private async Task RunAsync(string id, CancellationToken stoppingToken)
    {
        try { await RunOwnedAsync(id, stoppingToken); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            logger.LogError("Planning session {SessionId} is suspended after {ErrorType}; requests, receipts, reservations and cancellation markers are retained for recovery.", id, ex.GetType().Name);
        }
    }

    private static bool IsStorageFailure(Exception ex) => ex is KeyVaultAccessException or System.Data.Common.DbException or DbUpdateException;

    private async Task RunOwnedAsync(string id, CancellationToken stoppingToken)
    {
        var ownerGate = _locks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        await ownerGate.WaitAsync(stoppingToken);
        FileStream? acquired;
        try { acquired = await AcquireOwnerAsync(id, stoppingToken); }
        catch (PlanningConflictException ex) when (ex.Message == "owner_expired") { return; }
        finally { ownerGate.Release(); }
        await using var lease = acquired;
        // Another host owns this work. Periodic recovery will try again after it releases
        // ownership; contention must never write a diagnostic or a competing checkpoint.
        if (lease is null) return;
        using var interrupt = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        _interrupts[id] = interrupt;
        using var monitoring = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var cancellationMonitor = ObserveCancellationAsync(id, interrupt, monitoring.Token);
        var ct = interrupt.Token;
        try
        {
            var queued = Stopwatch.StartNew();
            await _sessionSlots.WaitAsync(ct);
            QueueDuration.Record(queued.Elapsed.TotalSeconds, new KeyValuePair<string, object?>("tenant.id", Tenant));
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var gate = _locks.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
                    await gate.WaitAsync(ct);
                    try
                    {
                        var state = await store.LoadAsync(Tenant, id, ct);
                        if (state is null) return;
                        if (await IsCancellationRequestedAsync(state, ct) ||
                            state.Status == PlanningStatus.Generating && state.PendingCall is null &&
                            cancellationPolicy?.ShouldCancel(state) == true)
                        {
                            await AdvanceAsync(state, new() { Kind = "cancel", ExpectedRevision = state.Revision }, ct);
                            return;
                        }
                        if (PlanningStatus.IsWaiting(state.Status) || PlanningStatus.IsTerminal(state.Status) && state.Status != PlanningStatus.Saving) return;
                        if (state.Status == PlanningStatus.Saving)
                            await SaveAsync(state, new() { Kind = "save", ExpectedRevision = state.Revision, ArtifactHash = state.ApprovedHash }, ct);
                        else await AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, ct);
                    }
                    finally { gate.Release(); }
                }
            }
            finally { _sessionSlots.Release(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The dispatch has quiesced. Preserve its receipt and then checkpoint the
            // cancellation under the same lease, even if a different host requested it.
            if (!stoppingToken.IsCancellationRequested)
            {
                using var flush = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var state = await store.LoadAsync(Tenant, id, flush.Token);
                if (state is not null && state.Status != PlanningStatus.Cancelled && await IsCancellationRequestedAsync(state, flush.Token))
                    await AdvanceAsync(state, new() { Kind = "cancel", ExpectedRevision = state.Revision }, flush.Token);
            }
        }
        catch (PlanningConflictException) { logger.LogInformation("Planning session {SessionId} changed in another worker.", id); }
        catch (Exception ex) when (!IsStorageFailure(ex))
        {
            logger.LogError("Planning session {SessionId} stopped after {ErrorType}.", id, ex.GetType().Name);
            var state = await store.LoadAsync(Tenant, id, CancellationToken.None);
            if (state is not null && !PlanningStatus.IsTerminal(state.Status))
            {
                var revision = state.Revision++;
                state.Status = PlanningStatus.Failed; state.ApprovedHash = null;
                state.Diagnostics = [new("PLANNING_HOST_FAILURE", "$", "The host could not complete planning. The encrypted session was retained.")];
                await store.TrySaveAsync(state, revision, CancellationToken.None);
            }
        }
        finally
        {
            await monitoring.CancelAsync();
            await cancellationMonitor;
            _interrupts.TryRemove(id, out _);
        }
    }

    private async Task<PlanningSession> AdvanceAsync(PlanningSession current, PlanningCommand command, CancellationToken ct)
    {
        if (hostPolicy is not null) await hostPolicy.VerifyAsync(current, ct);
        else PlanningTokenThresholds.RejectReserved(current.Request.Options);
        using var activity = Activities.StartActivity("planning.advance", ActivityKind.Internal, default(ActivityContext),
            tags: new ActivityTagsCollection { ["tenant.id"] = Tenant, ["gnougo.planning.session_id"] = current.Request.SessionId });
        var clock = Stopwatch.StartNew();
        if (current.PendingCall is { } pending && await records.GetAsync(PlanningModelJournal.Collection, Tenant, current.Request.SessionId + ":" + pending.Id, EfPlanningSessionStore.Author, ct) is { } completion && completion.UpdatedAt > current.UpdatedAtUtc)
        {
            current.ActiveMilliseconds += (completion.UpdatedAt - current.UpdatedAtUtc).TotalMilliseconds;
            current.UpdatedAtUtc = completion.UpdatedAt;
        }

        if (command.Kind is "cancel" or "revise" or "configure_generation" or "answer" or "configure_mode")
        {
            var recordedUsage = await records.GetAsync(PlanningBudgetSink.Collection, Tenant, current.Request.SessionId, EfPlanningSessionStore.Author, ct);
            if (recordedUsage is not null) current.Usage = JsonSerializer.Deserialize(recordedUsage.Value, PlanningJsonContext.Default.LLMUsageBudgetSnapshot);
            var result = await planner.AdvanceAsync(current, command, new WorkflowPlanningRuntime(new WorkflowEngine(), (_, _) => Task.CompletedTask), ct);
            if (!await store.TrySaveAsync(result, current.Revision, ct)) throw new PlanningConflictException("A newer revision was saved.");
            return result;
        }
        await using var runtime = await runtimeFactory.CreateAsync(ct, current.Request);
        var receipt = await records.GetAsync(PlanningBudgetSink.Collection, Tenant, current.Request.SessionId, EfPlanningSessionStore.Author, ct);
        var initial = receipt is null ? current.Usage : JsonSerializer.Deserialize(receipt.Value, PlanningJsonContext.Default.LLMUsageBudgetSnapshot);
        var configured = PlanningBudgetOptions.Parse(current.Request.Options);
        var limits = new LLMUsageBudgetLimits
        {
            MaxCalls = EffectiveModelCalls(current, configured, settings.Value),
            MaxTotalTokens = current.Request.Options[PlanningHostPolicy.CaptureOption] is not null
                ? configured?.MaxTotalTokens : Math.Min(configured?.MaxTotalTokens ?? settings.Value.MaxTotalTokens, settings.Value.MaxTotalTokens),
            MaxEstimatedCost = configured?.MaxEstimatedCost ?? new MonetaryAmount(budgetSettings.Value.Amount, budgetSettings.Value.Currency)
        };
        var estimator = new ModelMetadataUsageCostEstimator(runtime.Options);
        var hardSessionLimits = PlanningApplicationBudget.EnforceSessionLimits(current.Request);
        var budget = PlanningApplicationBudget.TrackingOnly(current.Request)
            ? LLMUsageBudgetScope.CreatePlanningTrackingOnly(current.Request, initial, sink: new PlanningBudgetSink(records, Tenant, current.Request.SessionId),
                exchangeRateProvider: exchangeRates)
            : new LLMUsageBudgetScope(!hardSessionLimits && PlanningTokenThresholds.Advisory(current.Request), limits, initial,
            sink: new PlanningBudgetSink(records, Tenant, current.Request.SessionId), exchangeRateProvider: exchangeRates,
            advisoryOptimization: !hardSessionLimits && PlanningTokenThresholds.OptimizationAdvisory(current.Request)) { PolicyOrigin = "captured_application_planning_limits", AdvisoryFinancialForecasts = PlanningApplicationBudget.AdvisoryFinancialForecasts(current.Request) };
        var journal = new PlanningModelJournal(runtime.LlmClient, contexts, records, Tenant, current.Request.SessionId, budget, estimator, current.Request.Generation, runtime.LlmCapabilityResolver, current.Request,
            PlanningDispatchDeadline.Resolve(current.Request, current.ActiveMilliseconds), requireCapturedMetadata: hostPolicy is not null, observer: hostPolicy?.Observer);
        if (current.PendingCall is { } retained)
        {
            await journal.RecoverSavedResponseAsync(retained.Request, ct);
            current.Usage = budget.Snapshot;
            if (await records.GetAsync(PlanningModelJournal.Collection, Tenant, current.Request.SessionId + ":" + retained.Id, EfPlanningSessionStore.Author, ct) is { } recovered && recovered.UpdatedAt > current.UpdatedAtUtc)
            {
                current.ActiveMilliseconds += (recovered.UpdatedAt - current.UpdatedAtUtc).TotalMilliseconds;
                current.UpdatedAtUtc = recovered.UpdatedAt;
            }
        }
        if (command.Kind is "retry_model" or "resume_response" or ReissueInterrupted)
        {
            var previousRevision = current.Revision;
            if (command.Kind == "resume_response")
            {
                await using var db = await contexts.CreateDbContextAsync(ct);
                var tenant = Tenant;
                var session = current.Request.SessionId;
                var requestId = command.RequestId;
                var payloadKey = session + ":" + requestId;
                var queryCancellation = ct;
                if (!await db.Calls.AnyAsync(c => c.TenantId == tenant && c.SessionId == session &&
                    c.RequestHash == requestId && c.PayloadKey == payloadKey, queryCancellation))
                    throw new PlanningConflictException("The original dispatch reservation is unavailable. Reconcile it before resuming.");
                await PlanningModelRecovery.ResumeAsync(current, records, command.RequestId, ct, limits);
            }
            else
            {
                if (command.Kind == ReissueInterrupted && (command.RequestId is null || current.PendingCall?.Id != command.RequestId))
                    throw new PlanningConflictException("The interrupted request identity changed.");
                await PlanningModelRecovery.PrepareAsync(current, records, limits, estimator, exchangeRates, ct, command.Kind == ReissueInterrupted);
            }
            current.Revision++; current.UpdatedAtUtc = DateTimeOffset.UtcNow;
            current.ActiveMilliseconds += clock.Elapsed.TotalMilliseconds;
            if (!await store.TrySaveAsync(current, previousRevision, ct)) throw new PlanningConflictException("A newer recovery revision was saved.");
            return current;
        }
        var engine = new WorkflowEngine
        {
            PlanningPolicy = current.Request.Options[PlanningHostPolicy.CaptureOption] is not null ? current.Request.Policy : CreatePolicy(CapturedPreset(current)),
            LLMClient = journal, McpClientFactory = runtime.McpClientFactory, LLMCapabilities = runtime.LlmCapabilityResolver,
            ModelUsageCostEstimator = estimator, ExchangeRateProvider = exchangeRates,
            LlmDefaults = new() { Provider = runtime.Options.DefaultProvider, Model = runtime.Options.DefaultModel },
            Limits = new() { LogStepContent = false, TenantId = Tenant, RunId = current.Request.SessionId }
        };
        runtime.ConfigureAgentRunners(engine);
        var revision = current.Revision;
        var accountedCheckpoints = current.Construction?.Checkpoints.Count ?? 0;
        var adapter = new WorkflowPlanningRuntime(engine, async (state, token) =>
        {
            if (state.Revision <= revision) state.Revision = revision + 1;
            state.Usage = budget.Snapshot;
            state.ActiveMilliseconds = current.ActiveMilliseconds + clock.Elapsed.TotalMilliseconds;
            var nextAccountedCheckpoints = PlanningProgress.SettleCheckpointAccounting(state, accountedCheckpoints);
            state.UpdatedAtUtc = DateTimeOffset.UtcNow;
            if (!await store.TrySaveAsync(state, revision, token)) throw new PlanningConflictException("A newer planning revision was saved.");
            accountedCheckpoints = nextAccountedCheckpoints;
            revision = state.Revision;
        }, capabilities: null, capabilitySnapshots: new GnOuGo.Flow.Integrations.Planning.PlanningCapabilitySnapshotJournal(records)) { ApprovalReviews = approvalReviews };
        var updated = await planner.AdvanceAsync(current, command, adapter, ct);
        activity?.SetTag("gnougo.planning.status", updated.Status);
        activity?.SetTag("gnougo.planning.calls", updated.ModelCalls);
        activity?.SetTag("gnougo.planning.replans", updated.ReplanAttempts);
        activity?.SetTag("gnougo.planning.clarifications.pending", updated.PendingQuestions?.Count ?? 0);
        activity?.SetTag("gnougo.planning.clarifications.answered", updated.AnswerHistory?.Sum(b => b.Answers.Count) ?? 0);
        activity?.SetTag("gnougo.planning.human_wait_ms", updated.HumanWaitMilliseconds);
        activity?.SetTag("gnougo.planning.diagnostics", string.Join(",", updated.Diagnostics.Select(d => d.Code).Distinct()));
        PhaseDuration.Record(clock.Elapsed.TotalSeconds, new KeyValuePair<string, object?>("tenant.id", Tenant));
        return updated;
    }
    private async Task<PlanningSession> SaveAsync(PlanningSession state, PlanningCommand command, CancellationToken ct)
    {
        if (state.Status == PlanningStatus.Saved && command.ArtifactHash == state.ApprovedHash) return state;
        if (state.Status is not (PlanningStatus.Approved or PlanningStatus.Saving) || string.IsNullOrEmpty(state.Yaml) || PlanningArtifactApproval.Hash(state) != command.ArtifactHash || state.ApprovedHash != PlanningArtifactApproval.Hash(state))
            throw new PlanningConflictException("Saving requires approval of this exact validated artifact.");
        await PlanningArtifactApproval.VerifyAsync(state, approvalReviews, ct);
        await using var runtime = await runtimeFactory.CreateAsync(ct);
        var validation = new WorkflowPlanningRuntime(runtime.ConfigureAgentRunners(new WorkflowEngine { McpClientFactory = runtime.McpClientFactory, PlanningPolicy = state.Request.Options[PlanningHostPolicy.CaptureOption] is not null ? state.Request.Policy : CreatePolicy(CapturedPreset(state)) }), (_, _) => Task.CompletedTask);
        var errors = await validation.ValidateCatalogAsync(state.Catalog!, ct);
        if (errors.Count == 0) errors = await validation.ValidateAsync(new(state.Yaml!, state.Request, state.Catalog!, PlanningGraphCompiler.CapabilityBindings(state.Graph!)), ct);
        if (errors.Count != 0)
        {
            var approvedRevision = state.Revision++;
            state.Status = PlanningStatus.Stopped;
            state.ApprovedHash = null;
            state.Diagnostics = errors.ToList();
            state.UpdatedAtUtc = DateTimeOffset.UtcNow;
            if (!await store.TrySaveAsync(state, approvedRevision, ct)) throw new PlanningConflictException("The session changed while its approval was being invalidated.");
            return state;
        }
        if (state.Status == PlanningStatus.Approved)
        {
            var approvedRevision = state.Revision++;
            state.Status = PlanningStatus.Saving;
            state.UpdatedAtUtc = DateTimeOffset.UtcNow;
            if (!await store.TrySaveAsync(state, approvedRevision, ct)) throw new PlanningConflictException("The approved session changed before saving.");
        }
        await using var agent = await runtime.McpClientFactory.GetClientAsync("GnOuGo.Agent.Mcp", ct);
        var existingCall = await agent.CallToolAsync("agent_get_by_name", new JsonObject { ["name"] = state.Request.Name }, ct);
        var existing = existingCall.Content as JsonObject;
        var found = existing?["success"]?.GetValue<bool>() == true;
        var existingYaml = existing?["agent"]?["workflow"]?.GetValue<string>();
        var host = state.Request.Options["host_save"];
        var id = existing?["agent"]?["id"]?.GetValue<string>();
        async Task PinApprovedFilesAsync()
        {
            if (files is not null)
                await files.TransferReferencesAsync(Tenant, new(GnOuGo.Files.Core.FileOwnerKind.Planning, state.Request.SessionId),
                    GnOuGo.Files.Core.FileOwner.SavedVersion(state.Request.Name, state.Yaml),
                    JsonSerializer.SerializeToNode(GnOuGo.Flow.Core.Parsing.WorkflowParser.Parse(state.Yaml), WorkflowRunJsonContext.Default.WorkflowDocument), ct);
        }
        if (found && existingYaml == state.Yaml)
        {
            // Reconcile a crash after the writer committed but before the session index advanced.
            await PinApprovedFilesAsync();
            state.SavedAgentId = id;
        }
        else
        {
            if (host is not null && (!found || id != host["agent_id"]?.GetValue<string>() || PlanningGraphCompiler.Fingerprint(existingYaml ?? "") != host["original_hash"]?.GetValue<string>()))
                throw new PlanningConflictException("The existing agent changed while this revision was being planned.");
            if (host is null && found) throw new PlanningConflictException("Another agent now uses this name.");
            if (!found && existing?["error_code"]?.GetValue<string>() != "NOT_FOUND") throw new InvalidOperationException("Agent availability could not be established.");
            var request = new JsonObject { ["name"] = state.Request.Name, ["workflow"] = state.Yaml, ["originalPrompt"] = state.Request.Prompt };
            if (host is not null) request["id"] = id;
            await PinApprovedFilesAsync();
            var saved = await agent.CallToolAsync(host is null ? "agent_add" : "agent_update", request, ct);
            if (saved.IsError || saved.Content?["success"]?.GetValue<bool>() != true) throw new InvalidOperationException("The validated agent could not be saved.");
            state.SavedAgentId = saved.Content?["agent"]?["id"]?.GetValue<string>();
        }
        var previousRevision = state.Revision;
        state.Revision++;
        state.Status = PlanningStatus.Saved;
        state.UpdatedAtUtc = DateTimeOffset.UtcNow;
        if (!await store.TrySaveAsync(state, previousRevision, ct)) throw new PlanningConflictException("A newer session revision was saved.");
        Outcomes.Add(1, new KeyValuePair<string, object?>("outcome", "saved"), new KeyValuePair<string, object?>("tenant.id", Tenant));
        return state;
    }

    internal static int EffectiveModelCalls(PlanningSession state, LLMUsageBudgetLimits? configured, TypedWorkflowPlanningSettings host)
        => state.Request.Options[PlanningHostPolicy.CaptureOption] is not null
            ? Math.Min(state.Request.MaxModelCalls, configured?.MaxCalls ?? state.Request.MaxModelCalls)
            : Math.Min(state.Request.MaxModelCalls, Math.Min(configured?.MaxCalls ?? state.Request.MaxModelCalls,
            host.Calls(CapturedPreset(state))));

    private static string CapturedPreset(PlanningSession state)
        => state.Construction is null ? PlanningConstructionPresets.Ordinary
            : PlanningConstructionPresets.Validate(state.Request.Options["construction_preset"]?.GetValue<string>() ?? PlanningConstructionPresets.Ordinary);

    private PlanningPolicy CreatePolicy(string preset)
    {
        var policy = AgentPlanningPolicy.Create();
        if (preset == PlanningConstructionPresets.Large)
        {
            policy.MaxStepsTotal = settings.Value.LargeMaxStepsTotal;
            policy.MaxStepsPerWorkflow = settings.Value.LargeMaxStepsPerWorkflow;
            policy.MaxWorkflows = settings.Value.LargeMaxWorkflows;
        }
        return policy;
    }

    private JsonObject CreateOptions(string provider, string model, string preset) => new()
    {
        ["generator"] = new JsonObject { ["provider"] = provider, ["model"] = model },
        ["construction_preset"] = preset,
        ["automatic_correction"] = settings.Value.AutomaticCorrectionEnabled,
        ["clarification_policy"] = 1,
        ["llm_budget"] = new JsonObject { ["max_calls"] = settings.Value.Calls(preset), ["max_total_tokens"] = settings.Value.MaxTotalTokens,
            ["max_elapsed_ms"] = settings.Value.MaxActiveMilliseconds,
            ["max_estimated_cost"] = new JsonObject { ["amount"] = budgetSettings.Value.Amount, ["currency"] = budgetSettings.Value.Currency } }
    };
}
