using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GnOuGo.AI.Core;

/// <summary>Evidence for a confirmed provider overload during synchronous, tool-free chat generation.</summary>
public static class InterruptedPlanningGeneration
{
    public const string RetryDecision = "retry; provider reported transient stream overload";

    public static bool IsOverload(LLMHttpRetryState wire, LLMHttpAttempt attempt)
    {
        if (wire is not { RequestMethod: "POST", Transport: { IsStreaming: true, Protocol: LLMTransportResolver.ChatCompletions }, RequestBody: not null } ||
            attempt is not { Status: null, ObservedStatus: 200, Body: null, AssembledBody: null, ProtocolComplete: not true,
                ResponseBodyComplete: false, UsageKnown: not true, Failure: "transport", FailurePhase: "response_body",
                TerminationStatus: "provider_error", ProviderErrorCode: "server_is_overloaded", StreamFailure: "invalid_protocol" or "provider_error",
                CompletedAtUtc: not null, PartialBody.Length: > 0, PartialBodyBase64.Length: > 0, CancellationSource: null })
            return false;
        try
        {
            return JsonNode.Parse(wire.RequestBody) is JsonObject body && body["stream"]?.GetValue<bool>() == true &&
                body["tools"] is null or JsonArray { Count: 0 } && body["functions"] is null or JsonArray { Count: 0 } &&
                body["background"]?.GetValue<bool>() != true &&
                Encoding.UTF8.GetString(Convert.FromBase64String(attempt.PartialBodyBase64)) == attempt.PartialBody;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException) { return false; }
    }
}
