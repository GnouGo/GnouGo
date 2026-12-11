using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Core.Runtime;

// Journal implementations admit new dispatches after checking completed receipts.
internal interface IModelAdmissionOwner;

internal static class ModelRequestAdmission
{
    internal static long EstimateTokens(LLMRequest request) =>
        EstimateTokens(JsonSerializer.SerializeToUtf8Bytes(request, PlanningJsonContext.Default.LLMRequest).LongLength);

    internal static long EstimateTokens(long serializedBytes) => (serializedBytes + 2) / 3 + 256;

    internal static async Task<int?> VisionInputCeilingAsync(LLMRequest request, ILLMCapabilityResolver resolver, int outputTokens, CancellationToken ct)
    {
        var allowance = await resolver.InputTokenAllowanceAsync(request.Provider, request.Model, outputTokens, ct);
        if (allowance is not > 0 || request.Images is not { Count: > 0 } images) return allowance;
        var imageTokens = await resolver.ImageTokenUpperBoundAsync(request.Provider, request.Model, images, ct);
        if (imageTokens is not > 0) return allowance;
        // Use raw UTF-8 bytes as a conservative text bound. The serialized request excludes image bytes.
        var textBytes = JsonSerializer.SerializeToUtf8Bytes(request, PlanningJsonContext.Default.LLMRequest).LongLength;
        return (int)Math.Min(allowance.Value, textBytes + 256 + imageTokens.Value);
    }

    internal static async Task ValidateAsync(LLMRequest request, ILLMCapabilityResolver? resolver, int hostLimit, string stage, CancellationToken ct, bool advisoryTokens = false)
    {
        ct.ThrowIfCancellationRequested();
        if (resolver is null) throw Unverifiable("Declared model capabilities are unavailable.");
        if (request.Images is { Count: > 0 } && await resolver.SupportsVisionAsync(request.Provider, request.Model, ct) != true)
            throw Incompatible("Vision input is unavailable for the selected model.");
        if (request.StructuredOutputSchema is not null)
        {
            var structured = await resolver.SupportsStructuredOutputAsync(request.Provider, request.Model, ct);
            if (structured is null) throw Unverifiable("Structured Output support is unknown.");
            if (structured != true) throw Incompatible("The selected model does not support required Structured Output.");
        }
        if (request.Reasoning is { } reasoning)
        {
            var levels = await resolver.SupportedReasoningLevelsAsync(request.Provider, request.Model, ct);
            if (levels is null) throw Unverifiable("Supported reasoning settings are unknown.");
            if (!levels.Contains(reasoning, StringComparer.Ordinal)) throw Incompatible("The configured reasoning setting is not supported by the selected model.");
        }
        if (request.MaxTokens is not > 0) throw Unverifiable("A positive output reservation is required.");
        var allowance = await resolver.InputTokenAllowanceAsync(request.Provider, request.Model, request.MaxTokens.Value, ct);
        if (allowance is null) throw Unverifiable("The input allowance after reserving the configured output is unverifiable or incompatible.");
        if (allowance <= 0) throw Incompatible("The configured output reservation leaves no declared input capacity.");
        // Diagnostic policy can soften a host optimization target, never the
        // provider's declared physical capacity after reserving output.
        var limit = advisoryTokens ? allowance.Value : Math.Min(hostLimit, allowance.Value);
        var current = EstimateTokens(request);
        if (request.Images is { Count: > 0 } images)
            current += await resolver.ImageTokenUpperBoundAsync(request.Provider, request.Model, images, ct) ?? 0;
        if (current > limit)
            throw new WorkflowRuntimeException(ErrorCodes.LlmBudgetExceeded,
                $"The complete serialized {stage} request is estimated at {current} tokens; its effective input limit is {limit} tokens. Dispatch did not start; cumulative budgets were not increased.",
                details: Details("request_input_allowance", limit, current));
        if (current > hostLimit && advisoryTokens)
            PlanningTokenThresholds.Warn(stage, "estimated_input_tokens", current, hostLimit);

        WorkflowRuntimeException Unverifiable(string reason) => new(ErrorCodes.LlmBudgetUnverifiable,
            reason + " Dispatch did not start; no settings were changed.", details: Details("model_capabilities", null, null));
        WorkflowRuntimeException Incompatible(string reason) => new("MODEL_REQUEST_INCOMPATIBLE",
            reason + " Dispatch did not start; no settings were changed.", details: Details("model_capabilities", null, null));
        JsonObject Details(string kind, int? limitValue, long? currentValue) => new()
        {
            ["classification"] = kind, ["limit_kind"] = kind, ["limit"] = limitValue, ["current"] = currentValue,
            ["measurement"] = "estimated_tokens", ["unit"] = "tokens", ["stage"] = stage,
            ["dispatch_status"] = "not_started"
        };
    }
}
