using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using GnOuGo.Flow.Core.Models;

namespace GnOuGo.Flow.Core.Runtime;

/// <summary>Recovery is an executor contract, not an inference from a tool's name.</summary>
public enum StepRecovery { External, ReplaySafe, Composite, HumanInput }

public static class WorkflowRunStatus
{
    public const string Running = "running", Completed = "completed", Failed = "failed",
        Cancelled = "cancelled", WaitingForHuman = "waiting_for_human", NeedsReconciliation = "needs_reconciliation";
}

/// <summary>The authoritative schema-9 execution journal. Hosts must encrypt the complete payload.</summary>
public sealed class WorkflowRun
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OwnerRetention? Retention { get; set; }

    public int SchemaVersion { get; set; } = 9;
    public string TenantId { get; set; } = "";
    public string RunId { get; set; } = "";
    public long Revision { get; set; }
    public string WorkflowName { get; set; } = "";
    public string WorkflowYaml { get; set; } = "";
    public string DefinitionHash { get; set; } = "";
    public JsonNode? Inputs { get; set; }
    public ExecutionLimits Limits { get; set; } = new();
    public LLMUsageBudgetLimits? ModelBudget { get; set; }
    public string? ApplicationLlmBudgetMode { get; set; }
    public string? ApplicationLlmBudgetOrigin { get; set; }
    public int? ApplicationLlmBudgetVersion { get; set; }
    public LLMUsageBudgetSnapshot? ModelUsage { get; set; }
    public int StepsStarted { get; set; }
    public int FinalizationStepsStarted { get; set; }
    public string Status { get; set; } = WorkflowRunStatus.Running;
    public bool CancelRequested { get; set; }
    public bool FinalizationStarted { get; set; }
    public bool FinalizationCompleted { get; set; }
    public System.Collections.Concurrent.ConcurrentDictionary<string, WorkflowInvocation> Invocations { get; set; } = new(StringComparer.Ordinal);
    public List<WorkflowRunEvent> Events { get; set; } = [];
    public RunResult? Result { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class WorkflowInvocation
{
    public string? ParentInvocationId { get; set; }
    public string Id { get; set; } = "";
    public string StepType { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; set; }
    public StepRecovery Recovery { get; set; }
    public bool IsFinalization { get; set; }
    public string Status { get; set; } = "prepared";
    public JsonNode? ResolvedInput { get; set; }
    private JsonObject? _before = new(), _after;
    private Func<JsonObject?>? _readBefore, _readAfter;
    public JsonObject DataBefore
    {
        get { if (_readBefore is { } read) { _before = read(); _readBefore = null; } return _before!; }
        set { _before = value; _readBefore = null; }
    }
    public JsonObject? DataAfter
    {
        get { if (_readAfter is { } read) { _after = read(); _readAfter = null; } return _after; }
        set { _after = value; _readAfter = null; }
    }

    /// <summary>Store-owned immutable snapshot backing. Public access materializes a detached, editable value.</summary>
    public void DeferSnapshot(bool after, Func<JsonObject?> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (after) { _after = null; _readAfter = read; }
        else { _before = null; _readBefore = read; }
    }

    /// <summary>Inspect an already materialized snapshot without invoking its store-backed reader.</summary>
    public bool TryGetMaterializedSnapshot(bool after, out JsonObject? value)
    {
        value = after ? _after : _before;
        return (after ? _readAfter : _readBefore) is null;
    }
    public JsonNode? Output { get; set; }
    public JsonNode? Observation { get; set; }
    public bool ExternalCompletionObserved { get; set; }
    public WorkflowError? Error { get; set; }
    public Dictionary<string, JsonNode?> Control { get; set; } = new(StringComparer.Ordinal);
    public DateTimeOffset PreparedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DispatchedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed record WorkflowRunCommand(long ExpectedRevision, string? InvocationId = null, string? ConfirmedStoppedReason = null, JsonNode? Response = null);

public sealed record WorkflowRunEvent(DateTimeOffset Timestamp, string Kind, string? InvocationId);
public sealed class WorkflowRunConflictException(string message) : InvalidOperationException(message);

/// <summary>Tenant-scoped records with a single execution owner and revision-checked commands.</summary>
public interface IWorkflowAttachmentRunStore
{
    Task CreateWithUploadsAsync(WorkflowRun run, IReadOnlyList<string> uploadIds, string? savedAgentName, CancellationToken ct);
}

public interface IWorkflowRunStore
{
    Task<WorkflowRun?> ReadAsync(string tenantId, string runId, CancellationToken ct = default);
    /// <summary>Reads the committed lifecycle phase and deadline under the same visibility rules as the run.</summary>
    async Task<OwnerRetention?> ReadRetentionAsync(string tenantId, string runId, CancellationToken ct = default)
        => (await ReadAsync(tenantId, runId, ct))?.Retention;
    Task<IReadOnlyList<WorkflowRun>> ListAsync(string tenantId, CancellationToken ct = default);
    Task CreateAsync(WorkflowRun run, CancellationToken ct = default);
    Task<IWorkflowRunLease> AcquireAsync(string tenantId, string runId, long expectedRevision, CancellationToken ct = default);
    Task<WorkflowRun> CancelAsync(string tenantId, string runId, long expectedRevision, CancellationToken ct = default);
    Task<WorkflowRun> RequestInputAsync(string tenantId, string runId, long expectedRevision, HumanInputRequest request, CancellationToken ct = default);
    Task<WorkflowRun> AnswerAsync(string tenantId, string runId, long expectedRevision, string invocationId, JsonNode? response, CancellationToken ct = default);
}

public interface IWorkflowRunLease : IAsyncDisposable
{
    WorkflowRun Run { get; }
    /// <summary>Atomically persists a new revision; merges cancellation requested while the owner was active.</summary>
    Task SaveAsync(CancellationToken ct = default);
    /// <summary>Persists run metadata/events and the specified changed invocations. Stores without incremental persistence retain full-save semantics.</summary>
    Task SaveAsync(IReadOnlyCollection<string> changedInvocationIds, CancellationToken ct = default) => SaveAsync(ct);
    /// <summary>Freeze execution state before dispatch or receipt commit. Custom stores retain clone semantics.</summary>
    Task CaptureSnapshotAsync(WorkflowInvocation invocation, JsonObject data, bool after, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (after) invocation.DataAfter = (JsonObject)data.DeepClone();
        else invocation.DataBefore = (JsonObject)data.DeepClone();
        return Task.CompletedTask;
    }
    /// <summary>Restore the selected frozen state; completed invocations fall back to their before-state when absent.</summary>
    Task RestoreSnapshotAsync(WorkflowInvocation invocation, JsonObject data, bool after, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var source = after ? invocation.DataAfter ?? invocation.DataBefore : invocation.DataBefore;
        // Clone before clearing: callers may explicitly supply the public snapshot itself.
        var copy = (JsonObject)source.DeepClone();
        data.Clear();
        foreach (var key in copy.Select(p => p.Key).ToArray()) { var value = copy[key]; copy.Remove(key); data.Add(key, value); }
        return Task.CompletedTask;
    }
    Task<bool> IsCancellationRequestedAsync(CancellationToken ct = default);
}

public static class WorkflowRunStorage
{
    public const string IncompatibleMessage = "This execution uses an incompatible storage schema. Regenerate and approve the workflow; the original encrypted record remains unchanged.";

    public static WorkflowRun Read(string json, string tenantId, string runId)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schemaVersion", out var version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != 9)
            throw new WorkflowRunConflictException(IncompatibleMessage);
        if (root.EnumerateObject().GroupBy(p => p.Name, StringComparer.Ordinal).Any(g => g.Count() != 1))
            throw new WorkflowRunConflictException("The execution journal contains ambiguous fields.");
        var run = JsonSerializer.Deserialize(json, WorkflowRunJsonContext.Default.WorkflowRun)
            ?? throw new WorkflowRunConflictException("The execution journal is invalid.");
        ValidateOwnership(run, tenantId, runId);
        return run;
    }

    public static void ValidateOwnership(WorkflowRun run, string tenantId, string runId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        if (run.Retention is { IsValid: false }) throw new WorkflowRunConflictException("Invalid execution retention snapshot.");
        if (run.SchemaVersion != 9) throw new WorkflowRunConflictException(IncompatibleMessage);
        if (run.TenantId != tenantId || run.RunId != runId || run.Limits.TenantId != tenantId || run.Limits.RunId != runId)
            throw new WorkflowRunConflictException("Execution journal ownership is invalid.");
        if (run.ApplicationLlmBudgetMode is null && (run.ApplicationLlmBudgetVersion is not null || run.ApplicationLlmBudgetOrigin is not null))
            throw new WorkflowRunConflictException("The captured application LLM budget policy is incomplete.");
        if (run.ApplicationLlmBudgetMode is { } mode && (run.ApplicationLlmBudgetVersion != 1 || run.ModelUsage is null ||
            mode is not ("limited" or "unlimited") || string.IsNullOrWhiteSpace(run.ApplicationLlmBudgetOrigin) ||
            mode == "unlimited" && run.ModelBudget is not null || mode == "limited" && run.ModelBudget is null))
            throw new WorkflowRunConflictException("The captured application LLM budget policy is invalid.");
    }

    public static WorkflowRun Clone(WorkflowRun run) => Read(JsonSerializer.Serialize(run, WorkflowRunJsonContext.Default.WorkflowRun), run.TenantId, run.RunId);

    public static void RequestInput(WorkflowRun run, HumanInputRequest request)
    {
        if (run.CancelRequested || request.RunId != run.RunId || request.ParentInvocationId is null ||
            !run.Invocations.TryGetValue(request.ParentInvocationId, out var parent) || parent.Recovery != StepRecovery.External || parent.CompletedAt is not null ||
            string.IsNullOrWhiteSpace(request.StepId) || !request.StepId.StartsWith(parent.Id + "/human/", StringComparison.Ordinal))
            throw new WorkflowRunConflictException("An adapter dialog requires its active tenant-owned invocation.");
        var invocation = new WorkflowInvocation { Id = request.StepId, ParentInvocationId = parent.Id, StepType = "human.input",
            Recovery = StepRecovery.HumanInput, Status = "waiting_for_human", ResolvedInput = HumanInputContract.BuildRequestPayload(request),
            DispatchedAt = DateTimeOffset.UtcNow, IsFinalization = parent.IsFinalization };
        if (request.TimeoutMs > 0) invocation.Control["human_deadline"] = DateTimeOffset.UtcNow.AddMilliseconds(request.TimeoutMs).ToUnixTimeMilliseconds();
        if (!run.Invocations.TryAdd(invocation.Id, invocation)) throw new WorkflowRunConflictException("The adapter dialog identity already exists.");
        run.Events.Add(new(DateTimeOffset.UtcNow, "human_requested", invocation.Id));
    }

    internal static void CloseAdapterInputs(WorkflowRun run)
    {
        foreach (var input in run.Invocations.Values.Where(i => i.ParentInvocationId is not null && i.CompletedAt is null))
            if (run.Invocations.TryGetValue(input.ParentInvocationId!, out var parent) && parent.CompletedAt is not null)
            {
                input.CompletedAt = DateTimeOffset.UtcNow; input.Status = "failed";
                input.Error = new WorkflowError { Code = "HUMAN_INPUT_ABANDONED", Message = "The owning external invocation has stopped." };
            }
    }

    public static void Answer(WorkflowRun run, string invocationId, JsonNode? response)
    {
        if (run.CancelRequested || !run.Invocations.TryGetValue(invocationId, out var invocation) ||
            invocation.Recovery != StepRecovery.HumanInput || invocation.Status != "waiting_for_human" || invocation.Control.ContainsKey("human_response"))
            throw new WorkflowRunConflictException("This invocation is no longer waiting for an answer.");
        if (invocation.Control.GetValueOrDefault("human_deadline") is { } deadline && deadline.GetValue<long>() < DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            throw new WorkflowRunConflictException("The original human-input deadline has expired. Resume the run to record its timeout.");
        invocation.Control["human_response"] = response?.DeepClone();
        if (invocation.ParentInvocationId is not null)
        { invocation.Status = "completed"; invocation.CompletedAt = DateTimeOffset.UtcNow; invocation.Output = response?.DeepClone(); }
        run.Events.Add(new(DateTimeOffset.UtcNow, "human_answer", invocationId));
    }

    /// <summary>The execution owner merges only commands that are allowed while it holds the run.</summary>
    public static void MergeCommands(WorkflowRun target, WorkflowRun saved)
    {
        target.CancelRequested |= saved.CancelRequested;
        foreach (var invocation in saved.Invocations.Values)
        {
            if (invocation.ParentInvocationId is not null && !target.Invocations.ContainsKey(invocation.Id))
                target.Invocations[invocation.Id] = JsonSerializer.Deserialize(JsonSerializer.Serialize(invocation, WorkflowRunJsonContext.Default.WorkflowInvocation), WorkflowRunJsonContext.Default.WorkflowInvocation)!;
            if (invocation.Control.TryGetValue("human_response", out var response) && target.Invocations.TryGetValue(invocation.Id, out var current))
            {
                current.Control["human_response"] = response?.DeepClone();
                if (current.ParentInvocationId is not null) { current.Status = invocation.Status; current.CompletedAt = invocation.CompletedAt; current.Output = response?.DeepClone(); }
            }
        }
        CloseAdapterInputs(target);
        target.Events.AddRange(saved.Events.Where(e => e.Kind is "cancel_requested" or "human_answer" or "human_requested" && !target.Events.Contains(e)));
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(WorkflowRun))]
[JsonSerializable(typeof(List<WorkflowRun>))]
[JsonSerializable(typeof(WorkflowRunCommand))]
[JsonSerializable(typeof(ExecutionLimits))]
[JsonSerializable(typeof(WorkflowDocument))]
public partial class WorkflowRunJsonContext : JsonSerializerContext;
