using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Core.Planning;

/// <summary>A schema violation with an unambiguous JSON Pointer to the instance value.</summary>
public sealed record PlanningInstanceFinding(string InstancePointer, string Message, string? Rule = null);

/// <summary>Public deterministic validation boundary shared by independent planning implementations.</summary>
public static class PlanningContractValidation
{
    /// <summary>Maximum total number of enum members in a strict response schema.</summary>
    public const int MaximumStrictEnumValues = JsonSchemaContractValidator.MaximumStrictEnumValues;

    /// <summary>Clone a completed model response schema, omitting only valid runtime
    /// patterns outside the conservative wire profile. Authoritative contracts must
    /// still validate the returned values. Invalid schemas remain invalid.</summary>
    public static JsonObject ProjectStructuredOutputSchema(JsonObject schema)
        => new StructuredOutputPatterns().Project(schema);

    public static IReadOnlyList<string> ValidateSchema(JsonNode schema, bool strict = false)
        => JsonSchemaContractValidator.ValidateSchema(schema, strict);

    public static IReadOnlyList<string> ValidateInstance(JsonNode? value, JsonNode schema)
        => JsonSchemaContractValidator.ValidateInstance(value, schema);

    public static IReadOnlyList<PlanningInstanceFinding> ValidateInstanceFindings(JsonNode? value, JsonNode schema)
        => JsonSchemaInstanceValidator.ValidateInstanceFindings(value, schema);

    public static IReadOnlyList<StepContractViolation> ValidateStepInput(JsonNode? input, StepContract contract)
        => StepContractValidator.ValidateInput(input, contract);
}
