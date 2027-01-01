using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Core.Planning;

/// <summary>Immutable creation settings for the simplified construction protocol.</summary>
public sealed class PlanningConstructionPhasePolicy
{
    public int Version { get; set; } = 1;
    public PlanningPhaseSettings Navigation { get; set; } = new() { TargetInputTokens = 3_000, MaxInputTokens = 6_000 };
    public PlanningPhaseSettings Draft { get; set; } = new() { TargetInputTokens = 8_000, MaxInputTokens = 16_000 };
    public PlanningPhaseSettings Review { get; set; } = new() { TargetInputTokens = 4_000, MaxInputTokens = 8_000, OutputTokens = 2_048 };

    // Omitting an override preserves the original serialized policy and its hash.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReplanReasoning { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GlobalReviewReasoning { get; set; }

    /// <summary>Strict small-context settings for newly created sessions. Capture honors lower generation limits.</summary>
    public static PlanningConstructionPhasePolicy SmallContext() => new()
    {
        Navigation = { MaxInputTokens = 4_000 },
        Draft = { TargetInputTokens = 6_000, MaxInputTokens = 8_000 }
    };
}

public sealed class PlanningPhaseSettings
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool BoundCompactOutput { get; set; }
    public int TargetInputTokens { get; set; }
    public int MaxInputTokens { get; set; }
    public string Reasoning { get; set; } = "medium";
    public int OutputTokens { get; set; } = 8_192;
}

/// <summary>One captured policy resolves planner, host and transport admission.</summary>
public static class PlanningConstructionPhasePolicies
{
    public static PlanningConstructionPhasePolicy? Read(PlanningRequest planning)
    {
        if (planning.Options["construction_limits"] is not JsonObject limits ||
            !limits.TryGetPropertyValue("phasePolicy", out var node)) return null;
        if (node is not JsonObject policy ||
            policy["version"] is not JsonValue version || !version.TryGetValue<int>(out var number) || number != 1)
            throw new PlanningConflictException("The captured construction phase policy is malformed or unsupported.");
        foreach (var key in new[] { "navigation", "draft", "review" })
        {
            if (policy[key] is not JsonObject phase ||
                phase["targetInputTokens"] is not JsonValue target || !target.TryGetValue<int>(out _) ||
                phase["maxInputTokens"] is not JsonValue maximum || !maximum.TryGetValue<int>(out _) ||
                phase["outputTokens"] is not JsonValue output || !output.TryGetValue<int>(out _) ||
                phase["reasoning"] is not JsonValue reasoning || !reasoning.TryGetValue<string>(out _))
                throw new PlanningConflictException("The captured construction phase policy is incomplete.");
        }
        var result = policy.Deserialize(PlanningJsonContext.Default.PlanningConstructionPhasePolicy)!;
        Validate(result, PlanningTokenThresholds.OptimizationAdvisory(planning));
        return result;
    }

    public static void Validate(PlanningConstructionPhasePolicy policy) => Validate(policy, advisoryOptimization: false);

    public static void Validate(PlanningConstructionPhasePolicy policy, bool advisoryOptimization)
    {
        if (policy.Version != 1) throw new PlanningConflictException("Unsupported construction phase policy version.");
        if (policy.ReplanReasoning is { } replan) PlanningGenerationPolicy.ValidateReasoning(replan);
        if (policy.GlobalReviewReasoning is { } global) PlanningGenerationPolicy.ValidateReasoning(global);
        foreach (var phase in new[] { policy.Navigation, policy.Draft, policy.Review })
        {
            if (phase is null || phase.TargetInputTokens <= 0 || phase.TargetInputTokens > phase.MaxInputTokens)
                throw new PlanningConflictException("Construction input targets must be positive and no greater than their configured maxima.");
            PlanningGenerationPolicy.Validate(new()
            {
                MaxInputTokensPerRequest = phase.MaxInputTokens, MaxOutputTokens = phase.OutputTokens, Reasoning = phase.Reasoning
            }, advisoryOptimization);
        }
    }

    public static PlanningPhaseSettings Resolve(PlanningRequest planning, string purpose)
    {
        var policy = Read(planning) ?? throw new PlanningConflictException("The captured construction phase policy is required.");
        var advisoryOptimization = PlanningTokenThresholds.OptimizationAdvisory(planning);
        PlanningGenerationPolicy.Validate(planning.Generation, advisoryOptimization);
        var selected = purpose switch
        {
            "construction_intent" or "construction_select" or "construction_implementation" or "construction_discovery" => policy.Navigation,
            "construction_draft" or "replan" => policy.Draft,
            "construction_local_judge" or "construction_global_judge" => policy.Review,
            _ => throw new PlanningConflictException("The construction request has no recognized phase policy.")
        };
        // Read deserializes a fresh policy. Only this request's view changes.
        if (purpose == "replan" && policy.ReplanReasoning is { } replan) selected.Reasoning = replan;
        if (purpose == "construction_global_judge" && policy.GlobalReviewReasoning is { } global) selected.Reasoning = global;
        if (!advisoryOptimization)
        {
            selected.MaxInputTokens = Math.Min(selected.MaxInputTokens, planning.Generation.MaxInputTokensPerRequest);
            selected.TargetInputTokens = Math.Min(selected.TargetInputTokens, selected.MaxInputTokens);
            selected.OutputTokens = Math.Min(selected.OutputTokens, planning.Generation.MaxOutputTokens);
        }
        return selected;
    }

    // Resolve from both the ordinary schema and the issued action envelope.
    // The full phase allowance stays reserved for unconstrained drafts and
    // reasoning. Older captures keep their allocation on recovery.
    internal const int ListOverhead = 512;
    internal const int RecordedItemAllowance = 96;

    internal static int Allocation(PlanningPhaseSettings phase, JsonNode? schema)
    {
        if (!phase.BoundCompactOutput || phase.Reasoning != "none" || schema?["properties"] is not JsonObject fields)
            return phase.OutputTokens;
        JsonNode? ResolveField(JsonNode? member) =>
            member?["$ref"]?.ToString() is { } reference && reference.StartsWith("#/$defs/", StringComparison.Ordinal)
                ? schema["$defs"]?[reference[8..]] : member;
        JsonObject? Branch(string field)
        {
            var member = ResolveField(fields[field] ?? (fields["choiceV1"]?["anyOf"] as JsonArray ?? [])
                .Select(c => c?["properties"]?[field]).FirstOrDefault(c => c is not null));
            return member?["properties"] as JsonObject ?? (member?["anyOf"] as JsonArray)?
                .Select(c => ResolveField(c)?["properties"]).OfType<JsonObject>().FirstOrDefault();
        }
        var step = Branch("step");
        if (step?["sourceOrder"] is not null && fields["step"]?["anyOf"] is JsonArray alternatives)
            step = alternatives.Select(option => ResolveField(option)?["properties"]).OfType<JsonObject>()
                .FirstOrDefault(option => option["operations"] is not null);
        var extension = Branch("extension");
        var bound = step?["returnValue"] is not null ? 512 :
            ResolveField((step ?? extension)?["operations"])?["maxItems"] is JsonValue count && count.TryGetValue<int>(out var n) &&
                n is > 0 and <= 32 ? ListOverhead + RecordedItemAllowance * n :
            extension?["bindings"] is not null || extension?["arguments"] is not null ? 2048 :
            ResolveField(Branch("binding")?["operationIds"])?["maxItems"] is not null ? 1024 :
            ResolveField(Branch("intent")?["singleBlock"])?["properties"]?["outputs"] is not null ? 1024 :
            fields["decision"] is not null ? 1536 : phase.OutputTokens;
        return Math.Min(bound, phase.OutputTokens);
    }

    public static LLMRequest Apply(LLMRequest request, PlanningRequest planning, string purpose)
    {
        var explicitlyDisabled = request.DisableTransportRetries;
        var phase = Resolve(planning, purpose);
        // The phase reservation replaces a caller's legacy default, before hashing or dispatch.
        request.MaxTokens = Allocation(phase, request.StructuredOutputSchema);
        return PlanningTransportPolicies.Apply(PlanningGenerationPolicy.Apply(request, new()
        {
            MaxInputTokensPerRequest = phase.MaxInputTokens, MaxOutputTokens = phase.OutputTokens, Reasoning = phase.Reasoning
        }, PlanningTokenThresholds.OptimizationAdvisory(planning)), planning, explicitlyDisabled);
    }

    public static void ValidateIssued(LLMRequest request, PlanningRequest planning)
    {
        PlanningTransportPolicies.ValidateIssued(request, planning);
        var phase = Resolve(planning, request.StructuredOutputSchema?["title"]?.ToString() ?? "");
        if (request.Reasoning != phase.Reasoning || request.MaxTokens != Allocation(phase, request.StructuredOutputSchema) ||
            !request.RequireOutputTokenLimit || PlanningTransportPolicies.Read(planning) is null && !request.DisableTransportRetries)
            throw new PlanningConflictException("The issued request differs from its captured construction phase policy.");
    }

    public static PlanningConstructionPhasePolicy Capture(PlanningRequest request, PlanningConstructionPhasePolicy policy)
    {
        var advisoryOptimization = PlanningTokenThresholds.OptimizationAdvisory(request);
        Validate(policy, advisoryOptimization);
        PlanningGenerationPolicy.Validate(request.Generation, advisoryOptimization);
        var clone = JsonSerializer.SerializeToNode(policy, PlanningJsonContext.Default.PlanningConstructionPhasePolicy)!
            .Deserialize(PlanningJsonContext.Default.PlanningConstructionPhasePolicy)!;
        if (advisoryOptimization) return clone;
        foreach (var phase in new[] { clone.Navigation, clone.Draft, clone.Review })
        {
            phase.MaxInputTokens = Math.Min(phase.MaxInputTokens, request.Generation.MaxInputTokensPerRequest);
            phase.TargetInputTokens = Math.Min(phase.TargetInputTokens, phase.MaxInputTokens);
            phase.OutputTokens = Math.Min(phase.OutputTokens, request.Generation.MaxOutputTokens);
        }
        return clone;
    }
}
