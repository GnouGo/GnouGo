using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Runtime.Executors;

namespace GnOuGo.Flow.Core.Runtime;

public sealed partial class WorkflowEngine
{
    public Task<RunResult> ResumeAsync(string tenantId, string runId, long expectedRevision, CompiledWorkflow workflow, CancellationToken ct)
    {
        RejectRetiredSteps(workflow);
        if (RunStore is null) throw new InvalidOperationException("Resume requires an IWorkflowRunStore.");
        Limits.TenantId = tenantId;
        Limits.RunId = runId;
        return ExecuteDurableAsync(workflow, null, expectedRevision, ct);
    }

    private async Task<RunResult> ExecuteDurableAsync(CompiledWorkflow workflow, JsonNode? inputs, long? revision, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Limits.TenantId);
        Limits.RunId ??= Guid.NewGuid().ToString("N");
        var definition = JsonSerializer.Serialize(workflow.Document.Source, WorkflowRunJsonContext.Default.WorkflowDocument);
        var definitionHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(workflow.Name + "\n" + definition)));
        if (revision is null)
        {
            var initial = new WorkflowRun
            {
                TenantId = Limits.TenantId, RunId = Limits.RunId, WorkflowName = workflow.Name,
                WorkflowYaml = workflow.Document.Source.RawYaml ?? "", DefinitionHash = definitionHash,
                Inputs = inputs?.DeepClone(), Limits = Limits, ModelBudget = LLMUsageBudget?.IsTrackingOnly == true ? null : LLMUsageBudget?.Limits,
                ApplicationLlmBudgetMode = LLMUsageBudget?.IsTrackingOnly == true ? "unlimited" : LLMUsageBudget is null ? null : "limited",
                ApplicationLlmBudgetOrigin = LLMUsageBudget?.PolicyOrigin,
                ApplicationLlmBudgetVersion = LLMUsageBudget is null ? null : 1,
                ModelUsage = LLMUsageBudget?.Snapshot
            };
            if (UploadIds is { Count: > 0 } || SavedAgentName is not null && RunStore is IWorkflowAttachmentRunStore)
            {
                if (RunStore is not IWorkflowAttachmentRunStore attachments)
                    throw new InvalidOperationException("The workflow store cannot acquire uploaded files.");
                await attachments.CreateWithUploadsAsync(initial, UploadIds ?? [], SavedAgentName, ct);
            }
            else await RunStore!.CreateAsync(initial, ct);
        }
        await using var lease = await RunStore!.AcquireAsync(Limits.TenantId, Limits.RunId, revision ?? 0, ct);
        var run = lease.Run;
        if (run.DefinitionHash != definitionHash)
            throw new WorkflowRunConflictException("The workflow definition changed. Regenerate and approve it as a new run.");
        if (run.Status is WorkflowRunStatus.Completed || run.FinalizationCompleted && run.Result is not null)
            return run.Result!;
        Limits = run.Limits;
        var inheritedBudget = LLMUsageBudget;
        Journal = new WorkflowRunJournal(lease, workflow.Document);
        if (run.ApplicationLlmBudgetMode == "unlimited")
        {
            if (run.ModelBudget is not null || run.ModelUsage is null || string.IsNullOrWhiteSpace(run.ApplicationLlmBudgetOrigin))
                throw new WorkflowRunConflictException("The captured tracking-only budget is invalid.");
            LLMUsageBudget = LLMUsageBudgetScope.CreateTrackingOnly(run.ModelUsage, sink: Journal,
                exchangeRateProvider: ExchangeRateProvider, currency: run.ModelUsage.EstimatedCostCurrency, origin: run.ApplicationLlmBudgetOrigin);
        }
        else if (run.ApplicationLlmBudgetMode is not (null or "limited"))
            throw new WorkflowRunConflictException("The captured application budget mode is invalid.");
        else if (run.ModelBudget is { } budget)
            LLMUsageBudget = RestoreExecutionBudget(run, budget, Journal);
        else LLMUsageBudget = null; // Historical absence never inherits today's application defaults.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var polling = new CancellationTokenSource();
        var monitor = MonitorCancellationAsync(lease, linked, polling.Token);
        try
        {
            var result = await ExecuteCoreAsync(workflow, run.Inputs, linked.Token);
            await Journal.FinishAsync(result, CancellationToken.None, LLMUsageBudget?.Snapshot);
            return result;
        }
        finally
        {
            await polling.CancelAsync();
            await monitor;
            Journal = null;
            LLMUsageBudget = inheritedBudget;
        }
    }

    private LLMUsageBudgetScope RestoreExecutionBudget(WorkflowRun run, LLMUsageBudgetLimits limits, ILLMUsageBudgetSink? sink = null)
    {
        if (run.ApplicationLlmBudgetOrigin == LLMUsageBudgetScope.DiagnosticExecutionOrigin)
            return LLMUsageBudgetScope.CreateDiagnosticExecutionTargets(limits, run.ModelUsage, sink, ExchangeRateProvider);
        if (LLMUsageBudget is { } authority && authority.PolicyOrigin != LLMUsageBudgetScope.DiagnosticExecutionOrigin)
            return authority.RestoreSnapshot(limits, run.ModelUsage, sink, ExchangeRateProvider);
        return new(limits, run.ModelUsage, sink: sink, exchangeRateProvider: ExchangeRateProvider);
    }

    private static async Task MonitorCancellationAsync(IWorkflowRunLease lease, CancellationTokenSource execution, CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
            do
            {
                if (await lease.IsCancellationRequestedAsync(ct)) { lease.Run.CancelRequested = true; await execution.CancelAsync(); return; }
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch { await execution.CancelAsync(); }
    }

    /// <summary>Observes an agent through its adapter; other effects require an operator's explicit confirmation of quiescence.</summary>
    public async Task<WorkflowRun> ReconcileAsync(string tenantId, string runId, long expectedRevision, string invocationId,
        string? confirmedStoppedReason, CancellationToken ct)
    {
        if (RunStore is null) throw new InvalidOperationException("Reconciliation requires an IWorkflowRunStore.");
        await using var lease = await RunStore.AcquireAsync(tenantId, runId, expectedRevision, ct);
        if (!lease.Run.Invocations.TryGetValue(invocationId, out var invocation) || invocation.CompletedAt is not null ||
            invocation.Recovery != StepRecovery.External || invocation.DispatchedAt is null)
            throw new WorkflowRunConflictException("The requested invocation does not require reconciliation.");
        var journal = new WorkflowRunJournal(lease);
        if (!string.IsNullOrWhiteSpace(confirmedStoppedReason))
            await journal.ResolveAsFailedAsync(invocationId, confirmedStoppedReason, ct);
        else if (invocation.Observation?["status"]?.ToString() == "rejected_before_dispatch")
            await journal.ResolveAsFailedAsync(invocationId, "The task scope was rejected before dispatch.", ct);
        else if (invocation.StepType == "agent.run")
        {
            var task = JsonSerializer.Deserialize(invocation.ResolvedInput, AgentTaskJsonContext.Default.AgentTaskDefinition)
                ?? throw new WorkflowRunConflictException("The approved agent scope is missing.");
            if (!AgentTaskRunners.TryGetValue(task.Runner, out var runner))
                throw new WorkflowRunConflictException("The approved agent adapter is unavailable.");
            var context = new AgentTaskContext(tenantId, runId, invocationId, task)
            {
                ExecutionId = lease.Run.Limits.ExecutionId, AgentId = lease.Run.Limits.AgentId, AgentName = lease.Run.Limits.AgentName,
                LastObservation = invocation.Observation?["status"]?.ToString() == "needs_reconciliation"
                    ? invocation.Observation.Deserialize(AgentTaskJsonContext.Default.AgentTaskResult) : null
            };
            var observed = invocation.Observation is null || invocation.Observation["status"]?.ToString() == "needs_reconciliation" ? await runner.ReconcileAsync(context, ct) :
                JsonSerializer.Deserialize(invocation.Observation, AgentTaskJsonContext.Default.AgentTaskResult)!;
            if (observed.Status == "needs_reconciliation")
            {
                await journal.ObserveAsync(invocationId, JsonSerializer.SerializeToNode(observed, AgentTaskJsonContext.Default.AgentTaskResult), ct, completed: false);
                return WorkflowRunStorage.Clone(lease.Run);
            }
            await journal.ObserveAsync(invocationId, JsonSerializer.SerializeToNode(observed, AgentTaskJsonContext.Default.AgentTaskResult), ct);
            var usage = lease.Run.ApplicationLlmBudgetMode == "unlimited"
                ? LLMUsageBudgetScope.CreateTrackingOnly(lease.Run.ModelUsage, currency: lease.Run.ModelUsage?.EstimatedCostCurrency ?? "USD")
                : lease.Run.ModelBudget is { } limits
                ? RestoreExecutionBudget(lease.Run, limits)
                : LLMUsageBudget;
            using var warnings = usage?.ObserveTokenWarnings();
            try
            {
                var output = await AgentRunExecutor.ValidateResultAsync(context, observed, AgentTaskVerifier, ct,
                    verified => journal.ObserveAsync(invocationId, JsonSerializer.SerializeToNode(verified, AgentTaskJsonContext.Default.AgentTaskResult), ct),
                    advisoryTokenThresholds: LLMUsageBudget?.AdvisoryTokenThresholds == true);
                await journal.ResolveOutputAsync(invocationId, output, ct, usage?.Snapshot);
            }
            catch (WorkflowRuntimeException ex) { await journal.ResolveAsFailedAsync(invocationId, ex.ToWorkflowError(), ct, usage?.Snapshot); }
        }
        else throw new WorkflowRunConflictException("This adapter cannot reconcile the effect. Confirm that the external operation has stopped, with an audit reason; it will remain a failed invocation.");
        return WorkflowRunStorage.Clone(lease.Run);
    }
}
