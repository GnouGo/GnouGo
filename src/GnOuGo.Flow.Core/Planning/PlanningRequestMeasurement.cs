using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Core.Planning;

/// <summary>Optional local-only capability of the bound deployment. Return null unless
/// both tokenizer and provider rendering (including schema handling) match exactly.
/// Never dispatch, download resources or return a calibrated estimate.</summary>
public interface ILocalPlanningTokenCounter
{
    long? CountRenderedInput(LLMRequest request);
}

public static class PlanningConstructionInputPolicy
{
    // Separate from the saved optimization thresholds, provider context and output reservation.
    public const int MaximumInputTokens = 7_999;

    internal static PlanningPhaseSettings ForPresentation(PlanningRequest request, string purpose)
    {
        var phase = PlanningConstructionPhasePolicies.Resolve(request, purpose);
        phase.MaxInputTokens = PlanningTokenThresholds.Advisory(request) ? MaximumInputTokens : Math.Min(phase.MaxInputTokens, MaximumInputTokens);
        phase.TargetInputTokens = Math.Min(phase.TargetInputTokens, phase.MaxInputTokens);
        return phase;
    }

    public static int EffectiveLimit(PlanningRequest request, string purpose)
        => ForPresentation(request, purpose).MaxInputTokens;

    /// <summary>The phase title is part of the immutable issued schema and request hash.</summary>
    public static int EffectiveLimit(PlanningRequest planning, LLMRequest request)
        => EffectiveLimit(planning, request.StructuredOutputSchema?["title"]?.GetValue<string>() ?? "");
}

/// <summary>Non-executable, content-free measurements of one exact issued or rejected request.</summary>
public sealed class PlanningRequestMeasurement
{
    public int Version { get; set; } = 1;
    public string Estimator { get; set; } = "serialized_utf8_div3_plus256_v1";
    public const string InterruptedReissue = "interrupted_generation_reissued";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReissuedFrom { get; set; }
    public string RequestId { get; set; } = "";
    public string RequestHash { get; set; } = "";
    public string SchemaHash { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BaselineHash { get; set; }
    public List<PlanningRequestContractIdentity> Contracts { get; set; } = [];
    public string Phase { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StepId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BlockId { get; set; }
    public string Admission { get; set; } = "prepared";
    public int InputLimit { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? InputTarget { get; set; }
    /// <summary>Content-free advisory for this exact request; never repair authority.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetWarning { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PlanningThresholdWarning>? Warnings { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PlanningTransitionMeasurement>? Transitions { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Result { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? InputTokens { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? OutputTokens { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ReasoningTokens { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? CumulativeInputTokens { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? CumulativeOutputTokens { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? DurationMilliseconds { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DurationBasis { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? IssuedOutputTokens { get; set; }
    /// <summary>Local preflight count. Provider usage is recorded separately in InputTokens.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? LocalInputTokens { get; set; }
    public long CompleteRequestBytes { get; set; }
    public long EstimatedInputTokens { get; set; }
    public List<PlanningRequestComponentMeasurement> Components { get; set; } = [];
}

/// <summary>Advisory measurement only; never a diagnostic or repair obligation.</summary>
public sealed record PlanningThresholdWarning(string Kind, long Current, long Threshold, string Basis, string Stage)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequestId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SessionId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BlockId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StepId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Checkpoint { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonObject? Details { get; init; }
}

public sealed record PlanningTransitionMeasurement(long Revision, string Kind, int NewEvidence, int ProductiveChanges,
    int CompletedRequirements, int NonProductiveModelCalls)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Signals { get; init; }
}

public sealed class PlanningRequestComponentMeasurement
{
    public string Component { get; set; } = "";
    public long SerializedBytes { get; set; }
    /// <summary>Independent component estimate. Rounding and request overhead are not billed token usage.</summary>
    public long EstimatedTokens { get; set; }
}

public sealed class PlanningRequestContractIdentity
{
    public string Id { get; set; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Version { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Hash { get; set; }
}

public static class PlanningRequestMeasurements
{
    public static PlanningRequestMeasurement Measure(LLMRequest request, string phase, int inputLimit, string? stepId = null)
    {
        var serialized = JsonSerializer.SerializeToUtf8Bytes(request, PlanningJsonContext.Default.LLMRequest);
        var parts = new Dictionary<string, long>(StringComparer.Ordinal);
        string? baselineHash = null;
        var contracts = new List<PlanningRequestContractIdentity>();
        void Add(string name, long bytes) => parts[name] = parts.GetValueOrDefault(name) + bytes;
        var prompt = request.Prompt ?? "";
        var contextStart = prompt.LastIndexOf("\n{", StringComparison.Ordinal);
        if (contextStart >= 0)
        {
            contextStart++;
            try
            {
                var json = Encoding.UTF8.GetBytes(prompt[contextStart..]);
                var reader = new Utf8JsonReader(json);
                if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw new JsonException();
                var measured = new List<(string Component, long Bytes)>();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    if (reader.TokenType != JsonTokenType.PropertyName) throw new JsonException();
                    var start = reader.TokenStartIndex;
                    var propertyName = reader.GetString()!;
                    var component = Component(propertyName, phase);
                    if (!reader.Read()) throw new JsonException();
                    reader.Skip();
                    var raw = Encoding.UTF8.GetString(json.AsSpan((int)start, (int)(reader.BytesConsumed - start)));
                    var bytes = JsonEncodedText.Encode(raw).EncodedUtf8Bytes.Length;
                    if (propertyName == "step")
                    {
                        using var step = JsonDocument.Parse(raw[(raw.IndexOf(':') + 1)..]);
                        if (step.RootElement.ValueKind == JsonValueKind.Object && step.RootElement.TryGetProperty("objective", out var objective))
                        {
                            var objectiveBytes = JsonEncodedText.Encode(objective.GetRawText()).EncodedUtf8Bytes.Length;
                            measured.Add(("objective", objectiveBytes));
                            bytes -= objectiveBytes;
                        }
                    }
                    if (propertyName == "interfaces")
                    {
                        using var interfaces = JsonDocument.Parse(raw[(raw.IndexOf(':') + 1)..]);
                        foreach (var contract in ProducerContracts(interfaces.RootElement))
                        {
                            var contractBytes = JsonEncodedText.Encode(contract.GetRawText()).EncodedUtf8Bytes.Length;
                            measured.Add(("mcp_contracts", contractBytes));
                            bytes -= contractBytes;
                        }
                    }
                    measured.Add((component, bytes));
                }
                if (reader.TokenType != JsonTokenType.EndObject || reader.Read()) throw new JsonException();
                using var context = JsonDocument.Parse(json);
                if (context.RootElement.TryGetProperty("baseHash", out var baseline) && baseline.ValueKind == JsonValueKind.String) baselineHash = baseline.GetString();
                if (context.RootElement.TryGetProperty("operations", out var operations) && operations.ValueKind == JsonValueKind.Array)
                    foreach (var operation in operations.EnumerateArray())
                        if (operation.ValueKind == JsonValueKind.Object && operation.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                            contracts.Add(new() { Id = id.GetString()!, Version = Text(operation, "version"), Hash = Text(operation, "hash") });
                if (context.RootElement.TryGetProperty("interfaces", out var producerInterfaces))
                    foreach (var contract in ProducerContracts(producerInterfaces))
                        if (contract.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                        {
                            var identity = new PlanningRequestContractIdentity
                                { Id = id.GetString()!, Version = Text(contract, "version"), Hash = Text(contract, "hash") };
                            if (!contracts.Any(existing => existing.Id == identity.Id && existing.Version == identity.Version && existing.Hash == identity.Hash))
                                contracts.Add(identity);
                        }
                Add("instructions", JsonEncodedText.Encode(prompt[..contextStart]).EncodedUtf8Bytes.Length);
                foreach (var part in measured) Add(part.Component, part.Bytes);
            }
            catch (JsonException) { Add("instructions", JsonEncodedText.Encode(prompt).EncodedUtf8Bytes.Length); }
        }
        else Add("instructions", JsonEncodedText.Encode(prompt).EncodedUtf8Bytes.Length);
        using var document = JsonDocument.Parse(serialized);
        var schemaHash = "";
        if (document.RootElement.TryGetProperty("structuredOutputSchema", out var schema))
        {
            Add("response_schema", Encoding.UTF8.GetByteCount(schema.GetRawText()));
            schemaHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(schema.GetRawText())));
            if (baselineHash is null && phase == "construction_implementation" && schema.ValueKind == JsonValueKind.Object &&
                schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object &&
                properties.TryGetProperty("baseHash", out var baselineSchema) && baselineSchema.ValueKind == JsonValueKind.Object &&
                baselineSchema.TryGetProperty("enum", out var values) && values.ValueKind == JsonValueKind.Array &&
                values.GetArrayLength() == 1 && values[0].ValueKind == JsonValueKind.String)
                baselineHash = values[0].GetString();
        }
        var remainder = serialized.LongLength - parts.Values.Sum();
        if (remainder < 0) throw new InvalidOperationException("Request component measurements overlap.");
        Add("envelope", remainder);
        return new()
        {
            RequestId = request.ClientRequestId ?? "", RequestHash = Convert.ToHexStringLower(SHA256.HashData(serialized)),
            SchemaHash = schemaHash, BaselineHash = baselineHash, Contracts = contracts,
            Phase = phase, StepId = stepId, InputLimit = inputLimit, CompleteRequestBytes = serialized.LongLength,
            EstimatedInputTokens = ModelRequestAdmission.EstimateTokens(serialized.LongLength),
            Components = parts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new PlanningRequestComponentMeasurement
                { Component = p.Key, SerializedBytes = p.Value, EstimatedTokens = (p.Value + 2) / 3 + (p.Key == "envelope" ? 256 : 0) }).ToList()
        };

        static string? Text(JsonElement value, string key) => value.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
    }

    private static IEnumerable<JsonElement> ProducerContracts(JsonElement interfaces)
    {
        if (interfaces.ValueKind != JsonValueKind.Array) yield break;
        foreach (var row in interfaces.EnumerateArray())
            if (row.ValueKind == JsonValueKind.Object && row.TryGetProperty("producers", out var producers) && producers.ValueKind == JsonValueKind.Array)
                foreach (var producer in producers.EnumerateArray())
                    if (producer.ValueKind == JsonValueKind.Object && producer.TryGetProperty("contract", out var contract) && contract.ValueKind == JsonValueKind.Object)
                        yield return contract;
    }

    private static string Component(string key, string phase) => key switch
    {
        "sourcePage" => "numbered_source",
        "meanings" when phase == "construction_intent" => "observation_meanings",
        "request" or "continuation" or "originalContext" or "originalDirectory" => "intent",
        "objective" => "objective",
        "instructions" => "instructions",
        "sources" => phase is "construction_intent" or "construction_select" or "construction_implementation" ? "intent" : "mcp_descriptors",
        "requirements" or "answers" or "globalConstraints" or "requirementsPage" => "requirements",
        "operations" or "contracts" => "mcp_contracts",
        "readInterfaces" or "bindByName" or "companionOperations" => "mcp_descriptors",
        "historicalTechnicalRejections" or "checkpoints" or "priorDecisions" or "priorReviews" or
            "retainedEvidence" or "accepted" or "reselection" or "plannedReads" => "history",
        "repair" or "rebuild" or "rollback" or "defectProgress" or "tentative" or "rejectedCandidate" => "repair_context",
        "verification" or "recordedSequence" or "readFlow" or "independent" or "sourceExpectation" or
            "claims" or "validatedBoundaryTransitions" => "validation_evidence",
        "operationDirectory" or "optionalOperationContracts" or "capabilities" or "descriptors" or "describedOperations" or "providerRequests" => "mcp_descriptors",
        "interfaces" or "imports" or "inputDeclarations" or "scopeInterface" or "group" or "groups" or "inputs" or "publicOutputs" or "scopeGroup" or "existingInputs" or "existingOutputs" => "interfaces",
        "draft" or "tasks" or "actions" or "fragment" or "closures" => "fragment",
        "evidence" or "supportingEvidence" or "taskEvidence" => "evidence",
        "diagnostics" => "diagnostics",
        _ => "construction_context"
    };
}
