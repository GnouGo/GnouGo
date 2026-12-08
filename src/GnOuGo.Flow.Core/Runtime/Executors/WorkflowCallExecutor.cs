using System.Text.Json.Nodes;
using System.Text.Json;
using GnOuGo.Flow.Core.Compilation;
using Microsoft.Extensions.Logging;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Models;

namespace GnOuGo.Flow.Core.Runtime.Executors;

/// <summary>
/// Calls a local or remote sub-workflow.
/// </summary>
public sealed class WorkflowCallExecutor : IStepExecutor
{
    public StepRecovery Recovery => StepRecovery.Composite;
    public string StepType => "workflow.call";

    public IReadOnlyList<StepExceptionDoc>? DocumentedExceptions => new StepExceptionDoc[]
    {
        new(ErrorCodes.InputValidation, false, "The workflow reference is malformed, the target name/url is missing, or the target workflow cannot be resolved."),
        new(ErrorCodes.WorkflowCycleDetected, false, "The call depth limit was exceeded or a local workflow cycle was detected."),
        new(ErrorCodes.WorkflowFetchPolicy, false, "A remote workflow violates HTTPS/host/export policy constraints."),
        new(ErrorCodes.WorkflowFetchNetwork, false, "A remote workflow fetcher is missing or the remote workflow could not be fetched."),
        new(ErrorCodes.WorkflowFetchIntegrity, false, "The remote workflow integrity check failed.")
    };

    public string DslSnippet => """
        ### workflow.call — Call a sub-workflow (local or remote)
        ```yaml
        - id: sub_task
          type: workflow.call
          input:
            ref:
              kind: local                       # "local" (same document) or "url" (remote)
              name: helper_workflow              # workflow name (local) or URL (remote)
            args:                               # input arguments for the sub-workflow
              key: "${data.inputs.value}"
        ```
        Output: `{ outputs: { ... }, workflow: "name", run: { steps_executed, success } }`
        """;

    public async Task<JsonNode?> ExecuteAsync(StepExecutionContext ctx, CancellationToken ct)
    {
        var input = ctx.Engine.GetResolvedInput(ctx) as JsonObject
            ?? throw new WorkflowRuntimeException(ErrorCodes.InputValidation, "workflow.call input must be object");

        var refObj = input["ref"] as JsonObject
            ?? throw new WorkflowRuntimeException(ErrorCodes.InputValidation, "workflow.call requires 'ref'");

        var kind = refObj["kind"]?.GetValue<string>() ?? "local";
        var args = input["args"] ?? new JsonObject();

        // Check call depth
        if (ctx.CallDepth >= ctx.Limits.MaxCallDepth)
        {
            ctx.Engine.Logger.LogError("workflow.call: max call depth ({MaxCallDepth}) exceeded", ctx.Limits.MaxCallDepth);
            throw new WorkflowRuntimeException(ErrorCodes.WorkflowCycleDetected,
                $"Max call depth ({ctx.Limits.MaxCallDepth}) exceeded");
        }

        WorkflowCallResolution resolution;
        if (ctx.ReadRecordedControl("workflow") is JsonObject saved)
            resolution = RestoreResolution(ctx, kind, saved);
        else
        {
            resolution = await ctx.Engine.WorkflowCallResolver.ResolveAsync(new WorkflowCallResolutionContext
            {
                Engine = ctx.Engine,
                Ref = refObj,
                Kind = kind,
                CallDepth = ctx.CallDepth,
                CallStack = ctx.CallStack,
                ActiveDocument = ctx.ActiveDocument
            }, ct);
            if (ctx.Engine.Journal is { } journal)
                await ctx.RecordControlAsync("workflow", () => CaptureResolution(ctx, journal, kind, resolution), ct);
        }

        if (!string.IsNullOrWhiteSpace(resolution.CallStackKey) && ctx.CallStack.Contains(resolution.CallStackKey))
        {
            ctx.Engine.Logger.LogError("workflow.call: cycle detected, workflow call '{WorkflowCallKey}' already in call stack", resolution.CallStackKey);
            throw new WorkflowRuntimeException(ErrorCodes.WorkflowCycleDetected,
                $"Cycle detected: workflow '{resolution.WorkflowName}' already in call stack");
        }

        return await ExecuteResolvedWorkflow(ctx, resolution, args, ct);
    }

    private static JsonObject CaptureResolution(StepExecutionContext ctx, WorkflowRunJournal journal, string kind, WorkflowCallResolution resolution)
    {
        var target = resolution.Workflow;
        var record = new JsonObject { ["name"] = resolution.WorkflowName, ["workflowKey"] = target.Name, ["stackKey"] = resolution.CallStackKey };
        // The durable entry point checks this definition hash before each execution and resume.
        if (kind == "local" && journal.RootDocument is { } root && ReferenceEquals(root, ctx.ActiveDocument) && ReferenceEquals(root, target.Document) &&
            root.Workflows.TryGetValue(target.Name, out var member) && ReferenceEquals(member, target))
            record["rootDefinitionHash"] = journal.Run.DefinitionHash;
        else
            record["document"] = JsonSerializer.SerializeToNode(target.Document.Source, WorkflowRunJsonContext.Default.WorkflowDocument);
        return record;
    }

    private static WorkflowCallResolution RestoreResolution(StepExecutionContext ctx, string kind, JsonObject saved)
    {
        CompiledDocument compiled;
        if (saved.ContainsKey("rootDefinitionHash"))
        {
            var journal = ctx.Engine.Journal!;
            if (kind != "local" || journal.RootDocument is not { } root ||
                saved["rootDefinitionHash"]?.GetValue<string>() != journal.Run.DefinitionHash || saved.ContainsKey("document"))
                throw new WorkflowRunConflictException("The recorded local workflow definition differs from its execution owner.");
            compiled = root;
        }
        else
        {
            var document = JsonSerializer.Deserialize(saved["document"], WorkflowRunJsonContext.Default.WorkflowDocument)
                ?? throw new WorkflowRunConflictException("The resolved workflow journal is invalid.");
            compiled = new WorkflowCompiler().Compile(document);
        }
        if (saved["workflowKey"]?.GetValue<string>() is not { } key || !compiled.Workflows.TryGetValue(key, out var target) || !ReferenceEquals(compiled, target.Document) ||
            saved["name"]?.GetValue<string>() is not { } name)
            throw new WorkflowRunConflictException("The recorded workflow target is unavailable.");
        return new() { Workflow = target, WorkflowName = name, CallStackKey = saved["stackKey"]?.GetValue<string>() };
    }

    internal static async Task<JsonNode?> ExecuteResolvedWorkflow(
        StepExecutionContext ctx,
        WorkflowCallResolution resolution,
        JsonNode? args,
        CancellationToken ct)
    {
        var subWorkflow = resolution.Workflow;
        var newCallStack = new HashSet<string>(ctx.CallStack);
        if (!string.IsNullOrWhiteSpace(resolution.CallStackKey))
            newCallStack.Add(resolution.CallStackKey);

        var resolvedArgs = WorkflowInputDefaults.Apply(subWorkflow.Source, args);
        var inputErrors = InputTypeValidator.Validate(subWorkflow.Source, resolvedArgs);
        if (inputErrors.Count > 0)
        {
            throw new WorkflowRuntimeException(
                ErrorCodes.InputValidation,
                $"Input validation failed for called workflow '{resolution.WorkflowName}': {string.Join("; ", inputErrors)}",
                details: new JsonObject
                {
                    ["workflow"] = resolution.WorkflowName,
                    ["validation_errors"] = new JsonArray(inputErrors.Select(static error => (JsonNode)JsonValue.Create(error)!).ToArray())
                });
        }

        var result = new RunResult { Success = true };
        var subData = new JsonObject
        {
            ["inputs"] = resolvedArgs,
            ["steps"] = new JsonObject(),
            ["env"] = ctx.Data["env"]?.DeepClone() ?? new JsonObject()
        };

        var inheritedFinalization = ctx.EffectiveExecutionScope.IsFinalization;
        var executionScope = ctx.Engine.CreateExecutionScopeForWorkflow(subWorkflow, inheritedFinalization, ctx.EffectiveExecutionScope.Child("workflow", resolution.WorkflowName).Path);
        var workflowInfo = new WorkflowTelemetryInfo
        {
            WorkflowName = resolution.WorkflowName,
            DocumentName = subWorkflow.Document?.Source?.Name,
            Inputs = resolvedArgs.DeepClone(),
            SourceText = subWorkflow.Document?.Source?.RawYaml,
            SourceFormat = "yaml"
        };
        var workflowSpan = ctx.TelemetrySpan is null
            ? ctx.Engine.Telemetry.WorkflowStart(workflowInfo)
            : ctx.Engine.Telemetry.WorkflowStart(ctx.TelemetrySpan, workflowInfo);
        var workflowStopwatch = System.Diagnostics.Stopwatch.StartNew();
        Exception? outputEvaluationError = null;
        Exception? unhandledLifecycleError = null;
        JsonNode? outputs = null;
        try
        {
            WorkflowTelemetryInputAttributes.Apply(workflowSpan, subData["inputs"]);
            try
            {
                await ctx.Engine.ExecuteStepsAsync(
                    subWorkflow.Steps,
                    subData,
                    result,
                    ctx.Limits,
                    ctx.CallDepth + 1,
                    newCallStack,
                    executionScope,
                    ct,
                    workflowSpan);
            }
            catch (WorkflowRuntimeException ex)
            {
                result.Success = false;
                result.Error = ex.ToWorkflowError();
            }
            catch (OperationCanceledException)
            {
                result.Success = false;
                result.Error = new WorkflowError
                {
                    Code = "CANCELLED",
                    Type = "CANCELLED",
                    Message = "Workflow execution cancelled",
                    Retryable = true
                };
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Error = new WorkflowError
                {
                    Code = "INTERNAL_ERROR",
                    Type = ex.GetType().Name,
                    Message = ex.Message,
                    Retryable = false
                };
            }
            finally
            {
                await ctx.Engine.ExecuteWorkflowFinalizationAsync(
                    subWorkflow,
                    subData,
                    result,
                    ctx.Limits,
                    ctx.CallDepth + 1,
                    newCallStack,
                    executionScope,
                    workflowSpan,
                    inheritedFinalization ? ct : null);
            }

            if (result.Success)
            {
                try
                {
                    outputs = subWorkflow.Outputs != null
                        ? ctx.Engine.EvaluateWorkflowOutputs(
                            subWorkflow.Outputs,
                            subData,
                            executionScope,
                            resolution.WorkflowName, workflowSpan)
                        : subData["steps"]?.DeepClone();
                }
                catch (Exception ex)
                {
                    outputEvaluationError = ex;
                }
            }
        }
        catch (Exception ex)
        {
            unhandledLifecycleError = ex;
            throw;
        }
        finally
        {
            workflowStopwatch.Stop();
            try
            {
                ctx.Engine.Telemetry.WorkflowEnd(workflowSpan, new WorkflowResultInfo
                {
                    Success = result.Success
                              && outputEvaluationError is null
                              && unhandledLifecycleError is null,
                    StepsExecuted = result.StepResults.Count,
                    Duration = workflowStopwatch.Elapsed,
                    ErrorCode = result.Error?.Code
                                ?? (outputEvaluationError as WorkflowRuntimeException)?.Code
                                ?? (unhandledLifecycleError as WorkflowRuntimeException)?.Code
                                ?? (outputEvaluationError is null && unhandledLifecycleError is null
                                    ? null
                                    : "INTERNAL_ERROR"),
                    ErrorMessage = result.Error?.Message
                                   ?? outputEvaluationError?.Message
                                   ?? unhandledLifecycleError?.Message
                });
            }
            finally
            {
                workflowSpan.Dispose();
            }
        }

        if (outputEvaluationError is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(outputEvaluationError).Throw();

        if (!result.Success)
        {
            var error = result.Error ?? new WorkflowError
            {
                Code = "INTERNAL_ERROR",
                Message = "Called workflow failed.",
                Retryable = false
            };
            throw new WorkflowRuntimeException(
                error.Code,
                error.Message,
                error.Retryable,
                details: EnrichCalledWorkflowFailureDetails(error.Details, result, resolution.WorkflowName));
        }

        return new JsonObject
        {
            ["outputs"] = outputs,
            ["workflow"] = resolution.WorkflowName,
            ["run"] = new JsonObject { ["steps_executed"] = result.StepResults.Count, ["success"] = result.Success }
        };
    }

    private static JsonObject EnrichCalledWorkflowFailureDetails(
        JsonNode? existingDetails,
        RunResult result,
        string workflowName)
    {
        var details = existingDetails?.DeepClone() as JsonObject ?? new JsonObject();
        var failedStep = result.StepResults.LastOrDefault(static item => item.Error is not null);

        // The deepest workflow.call adds these fields first. Parent calls keep
        // that precise leaf location instead of replacing it with their own
        // orchestration step, so repair can target one real crashing step.
        if (details["workflow"] is null)
            details["workflow"] = workflowName;
        if (details["step_id"] is null && failedStep is not null)
            details["step_id"] = failedStep.StepId;
        if (details["step_type"] is null && failedStep is not null)
            details["step_type"] = failedStep.StepType;
        if (details["step_status"] is null && failedStep is not null)
            details["step_status"] = failedStep.Status.ToString();

        return details;
    }
}
