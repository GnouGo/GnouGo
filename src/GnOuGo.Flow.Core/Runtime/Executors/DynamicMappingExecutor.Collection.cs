using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Scripting;

namespace GnOuGo.Flow.Core.Runtime.Executors;

public sealed partial class DynamicMappingExecutor
{
    private static async Task PackCollectionRequestAsync(StepExecutionContext ctx, ILLMClient client, LLMRequest request,
        JsonObject sources, JsonArray items, string input, JsonObject target, string output, JsonNode objective,
        string? previous, string? failure, int? failedIndex, CancellationToken ct, IReadOnlyList<int>? adaptiveIndices = null, JsonNode? failureDetails = null)
    {
        using var warnings = ctx.LLMUsageBudget?.ObserveTokenWarnings(request.ClientRequestId);
        var allowance = (ctx.Engine.LLMCapabilities ?? client as ILLMCapabilityResolver) is { } resolver
            ? await resolver.InputTokenAllowanceAsync(request.Provider, request.Model, request.MaxTokens!.Value, ct) : null;
        if (allowance is null)
            throw new WorkflowRuntimeException(ErrorCodes.LlmBudgetUnverifiable, "No verified input allowance for mapping generation.");
        var hostLimit = ctx.Limits.MaxMappingInputTokens ?? 12_000;
        var limit = Math.Min(allowance.Value, hostLimit);
        var advisoryTokens = ctx.LLMUsageBudget?.AdvisoryTokenThresholds == true;
        const int framingAllowance = 4096;
        long requestBound = 0, emptyRequestBound = 0;
        long? smallestExampleRequestBound = null;
        var examined = new HashSet<int>();
        var examples = new JsonArray();
        // The validated item schema can dominate the request. Move it out of the
        // presentation clone, linking only the selected array's items back to it.
        // Execution and validation continue to use the original, unmodified target.
        var completeTarget = target.DeepClone();
        var array = output.Length == 0 ? completeTarget : completeTarget["properties"]![output]!;
        var itemTarget = array["items"]!;
        array["items"] = new JsonObject { ["$ref"] = "#/item_target" };
        var payload = new JsonObject
        {
            ["objective"] = objective.DeepClone(),
            ["context"] = new JsonObject(sources.Where(p => p.Key != input).Select(p => new KeyValuePair<string, JsonNode?>(p.Key, p.Value?.DeepClone()))),
            ["item_target"] = itemTarget, ["complete_target"] = completeTarget,
            ["source_count"] = items.Count, ["omitted_count"] = items.Count, ["examples"] = examples,
            ["previous_script"] = adaptiveIndices is null ? previous : null, ["failure"] = failure, ["failing_index"] = failedIndex
        };
        if (FailureDiagnostics(failureDetails) is { Count: > 0 } diagnostics) payload["failure_details"] = diagnostics;
        if (adaptiveIndices is not null) payload["assigned_count"] = adaptiveIndices.Count;
        var collectionInstruction = "\nReturn ONE item matching item_target (referenced by complete_target). " +
            "Use item for the current original element (examples[].item), context for shared inputs. " +
            (adaptiveIndices is null
                ? "The host maps EVERY original item. "
                : "The host validates EVERY assigned unresolved item and keeps prior successes. ") +
            "Preserve order and nesting, no filtering or aggregation.\n";
        bool Fits(bool mandatory = false)
        {
            request.Prompt = Instructions + collectionInstruction + payload.ToJsonString();
            // UTF-8 bytes are a conservative bound for the supported byte-level
            // tokenizers. Reserve framing in addition to the complete Flow request.
            requestBound = JsonSerializer.SerializeToUtf8Bytes(request, PlanningJsonContext.Default.LLMRequest).LongLength + framingAllowance;
            if (mandatory && advisoryTokens && requestBound > limit)
            {
                PlanningTokenThresholds.Warn("mapping.dynamic", "estimated_input_bound", requestBound, limit);
                return true;
            }
            return requestBound <= limit;
        }
        void ObserveAdmission(string outcome)
        {
            ctx.SetTelemetryAttribute("gnougo.mapping.admission.outcome", outcome);
            ctx.SetTelemetryAttribute("gnougo.mapping.admission.host_limit", hostLimit);
            ctx.SetTelemetryAttribute("gnougo.mapping.admission.model_limit", allowance.Value);
            ctx.SetTelemetryAttribute("gnougo.mapping.admission.effective_limit", limit);
            ctx.SetTelemetryAttribute("gnougo.mapping.admission.framing_allowance", framingAllowance);
            ctx.SetTelemetryAttribute("gnougo.mapping.admission.empty_request_bound", emptyRequestBound);
            ctx.SetTelemetryAttribute("gnougo.mapping.admission.request_bound", requestBound);
            ctx.SetTelemetryAttribute("gnougo.mapping.admission.examined_items", examined.Count);
            if (smallestExampleRequestBound is { } smallest)
                ctx.SetTelemetryAttribute("gnougo.mapping.admission.smallest_complete_example_request_bound", smallest);
        }
        WorkflowRuntimeException Rejected(string reason, string message, int? sourceIndex = null)
        {
            ObserveAdmission(reason);
            return new WorkflowRuntimeException("CONTRACT_UNSATISFIED", message, details: new JsonObject
            {
                ["classification"] = "mapping_request_admission", ["reason"] = reason,
                ["dispatch_status"] = "not_started", ["measurement"] = "serialized_utf8_bytes_plus_framing",
                ["host_limit"] = hostLimit, ["model_limit"] = allowance.Value, ["effective_limit"] = limit,
                ["limiting_factor"] = hostLimit == allowance.Value ? "host_and_model" : hostLimit < allowance.Value ? "host" : "model",
                ["framing_allowance"] = framingAllowance, ["empty_request_bound"] = emptyRequestBound,
                ["attempted_request_bound"] = requestBound, ["smallest_complete_example_request_bound"] = smallestExampleRequestBound,
                ["source_items"] = items.Count, ["examined_items"] = examined.Count, ["source_index"] = sourceIndex
            });
        }
        var contextFits = Fits(mandatory: true);
        emptyRequestBound = requestBound;
        if (!contextFits) throw Rejected("context_too_large", "The approved mapping context and target exceed the safe request allowance.");
        var shapes = new HashSet<string>(StringComparer.Ordinal);
        var required = new List<int>();
        if (failedIndex is >= 0 && failedIndex < items.Count) required.Add(failedIndex.Value);
        foreach (var i in adaptiveIndices ?? Enumerable.Range(0, items.Count).ToArray())
        {
            ct.ThrowIfCancellationRequested();
            if (shapes.Add(Hash(Shape(items[i])))) required.Add(i);
        }
        var selected = new HashSet<int>();
        void Add(int index, bool mandatory)
        {
            if (!selected.Add(index)) return;
            examples.Add((JsonNode)new JsonObject { ["index"] = index, ["item"] = items[index]?.DeepClone() });
            payload["omitted_count"] = items.Count - examples.Count;
            examined.Add(index);
            var fits = Fits(mandatory);
            if (examples.Count == 1)
                smallestExampleRequestBound = Math.Min(smallestExampleRequestBound ?? long.MaxValue, requestBound);
            if (fits) return;
            examples.RemoveAt(examples.Count - 1); selected.Remove(index);
            payload["omitted_count"] = items.Count - examples.Count;
            if (mandatory) throw Rejected("required_example_too_large", "A required complete mapping example exceeds the safe request allowance.", index);
        }
        if (adaptiveIndices is not null && failedIndex is { } requiredIndex) Add(requiredIndex, true);
        // Invalid syntax/signatures have no failing data item. Still reserve one
        // complete fitting example before adding optional previous-program text.
        if (adaptiveIndices is not null && failedIndex is null && previous is not null)
            foreach (var index in adaptiveIndices)
            { Add(index, false); if (examples.Count != 0) break; }
        if (adaptiveIndices is not null && previous is not null)
        {
            payload["previous_script"] = previous;
            if (!Fits(mandatory: advisoryTokens)) payload["previous_script"] = null;
        }
        foreach (var index in required) Add(index, adaptiveIndices is null || index == failedIndex);
        Add(adaptiveIndices?[0] ?? 0, false); Add(adaptiveIndices?[^1] ?? items.Count - 1, false);
        // An oversized representative does not make its entire shape unusable.
        if (adaptiveIndices is not null && examples.Count == 0)
            foreach (var index in adaptiveIndices)
            { Add(index, false); if (examples.Count != 0) break; }
        if (examples.Count == 0 && advisoryTokens) Add(adaptiveIndices?[0] ?? 0, true);
        if (examples.Count == 0) throw Rejected("no_initial_example_fits", "No complete initial mapping example fits the safe request allowance.");
        _ = Fits();
        ObserveAdmission("accepted");
        ctx.SetTelemetryAttribute("gnougo.mapping.sample_items", examples.Count);
        ctx.SetTelemetryAttribute("gnougo.mapping.omitted_items", items.Count - examples.Count);
        ctx.SetTelemetryAttribute("gnougo.mapping.request_bytes", Encoding.UTF8.GetByteCount(request.Prompt));
    }
}
