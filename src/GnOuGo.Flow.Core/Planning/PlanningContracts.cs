using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Core.Planning;

public sealed class PlanningRequest
{
    public PlanningRequest() { }

    [JsonConstructor]
    public PlanningRequest(int maxReplanAttempts = 4, int maxModelCalls = 64, PlanningGenerationOptions? generation = null)
    {
        MaxReplanAttempts = maxReplanAttempts; MaxModelCalls = maxModelCalls;
        Generation = generation ?? new PlanningGenerationOptions();
    }
    public string Mode { get; set; } = PlanningMode.Interactive;
    public string TenantId { get; set; } = "";
    public string SessionId { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "generated";
    public string Prompt { get; set; } = "";
    public TaskPlan? Baseline { get; set; }
    public string? RevisionContext { get; set; }
    public JsonObject? FailureEvidence { get; set; }
    public JsonObject Options { get; set; } = new();
    public PlanningPolicy Policy { get; set; } = new();
    public int MaxReplanAttempts { get; set; } = 4;
    public int MaxModelCalls { get; set; } = 64;
    public PlanningGenerationOptions Generation { get; set; } = new();
}

public sealed class PlanningGenerationOptions
{
    public PlanningGenerationOptions() { }

    [JsonConstructor]
    public PlanningGenerationOptions(string reasoning = "medium", int maxInputTokensPerRequest = 32_000, int maxOutputTokens = 32_768)
    { Reasoning = reasoning; MaxInputTokensPerRequest = maxInputTokensPerRequest; MaxOutputTokens = maxOutputTokens; }

    public string Reasoning { get; set; } = "medium";
    public int MaxInputTokensPerRequest { get; set; } = 32_000;
    public int MaxOutputTokens { get; set; } = 32_768;
}

/// <summary>Host-owned constraints. Model output cannot modify this policy.</summary>
public sealed class PlanningPolicy
{
    public List<string> AllowedStepTypes { get; set; } = [];
    public List<string> DeniedCapabilityIds { get; set; } = [];
    public bool RequireExternalConfirmation { get; set; } = true;
    public int MaxStepsTotal { get; set; } = 300;
    /// <summary>Optional captured graph ceiling; omission retains the historical 300-node workflow limit.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxStepsPerWorkflow { get; set; }
    /// <summary>Optional captured graph ceiling; omission retains the historical 100-workflow limit.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxWorkflows { get; set; }
    public string Instructions { get; set; } = "";
}

public static class PlanningStatus
{
    public const string Created = "created", Generating = "generating", Clarification = "clarification",
        FinalReview = "final_review", Approved = "approved", Saving = "saving", Saved = "saved",
        Stopped = "stopped", Failed = "failed", Cancelled = "cancelled", DiscoveryRecovery = "discovery_recovery";
    public static bool IsWaiting(string status) => status is Clarification or FinalReview or DiscoveryRecovery;
    public static bool IsTerminal(string status) => status is Approved or Saved or Stopped or Failed or Cancelled;
}

public sealed class PlanningCommand
{
    public string? Mode { get; set; }
    public string Kind { get; set; } = "advance";
    public long ExpectedRevision { get; set; }
    public string? ArtifactHash { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequestId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PlanningDiscoveryRecovery? DiscoveryRecovery { get; set; }
    public string? Text { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PreserveRequirements { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? EditablePaths { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PlanTask>? ReconstructedTasks { get; set; }
    public JsonObject? Selections { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PlanningAnswer>? Answers { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? ReviewedRequirementIds { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ApprovalReviewId { get; set; }
    public PlanningGenerationOptions? Generation { get; set; }
}

/// <summary>The sole durable state. Hosts encrypt its content and use optimistic revisions.</summary>
public sealed class PlanningSession
{
    public PlanningSession() { IsNewlyConstructed = true; }

    // Deserialization never recaptures creation settings or replaces an issued request.
    [JsonConstructor]
    internal PlanningSession(long revision = 0) { Revision = revision; }

    [JsonIgnore]
    internal bool IsNewlyConstructed { get; }

    public IReadOnlyList<PlanningChoice> GetChoices() => Construction?.Candidate?.Plan.Choices ?? Plan?.Choices ?? [];
    public IReadOnlyList<PlanningQuestion> GetQuestions() => PendingQuestions ?? GetChoices().Where(c => c.Selected is null)
        .Select(c => new PlanningQuestion(c.Id, c.Question, c.Alternatives.Select(a => new PlanningQuestionAlternative(a.Id, a.Description)).ToList(), c.Recommended)).ToList();
    public string? ComputeArtifactHash()
    {
        if (Yaml is null) return null;
        var artifact = new JsonObject
        {
            ["schemaVersion"] = SchemaVersion, ["yaml"] = Yaml,
            ["requirements"] = JsonSerializer.SerializeToNode(Requirements, PlanningJsonContext.Default.PlanningRequirements),
            ["taskPlan"] = JsonSerializer.SerializeToNode(Plan, PlanningJsonContext.Default.TaskPlan),
            ["graph"] = JsonSerializer.SerializeToNode(Graph, PlanningJsonContext.Default.PlanningGraph),
            ["catalog"] = JsonSerializer.SerializeToNode(Catalog, PlanningJsonContext.Default.PlanningCatalog),
            ["maxModelCalls"] = Request.MaxModelCalls, ["maxReplanAttempts"] = Request.MaxReplanAttempts,
            ["options"] = Request.Options.DeepClone(),
            ["diagnostics"] = JsonSerializer.SerializeToNode(Diagnostics, PlanningJsonContext.Default.ListPlanningDiagnostic)
        };
        if (Construction is not null)
        {
            artifact["constructionLimits"] = JsonSerializer.SerializeToNode(Construction.Limits, PlanningJsonContext.Default.PlanningConstructionOptions);
        }
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(artifact.ToJsonString())));
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GnOuGo.Flow.Core.Runtime.OwnerRetention? Retention { get; set; }

    public int SchemaVersion { get; set; } = 11;
    public PlanningRequest Request { get; set; } = new();
    public long Revision { get; set; }
    public string Status { get; set; } = PlanningStatus.Created;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? WaitingSinceUtc { get; set; }
    public double ActiveMilliseconds { get; set; }
    public double HumanWaitMilliseconds { get; set; }
    public PlanningCatalog? Catalog { get; set; }
    public PlanningRequirements? Requirements { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PlanningQuestion>? PendingQuestions { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PlanningAnswerBatch>? AnswerHistory { get; set; }
    public CapabilityDiscoveryState Discovery { get; set; } = new();
    public List<string> RevisionScope { get; set; } = [];
    /// <summary>Explicit implementation revision authority; absent for ordinary generation and diagnostic repair.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? EditablePaths { get; set; }
    public string Phase { get; set; } = PlanningPhase.Requirements;
    public TaskPlan? Plan { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PlanningConstructionState? Construction { get; set; }
    public PlanningGraph? Graph { get; set; }
    public List<PlanningDiagnostic> Diagnostics { get; set; } = [];
    public List<PlanningValidationResult> ValidationResults { get; set; } = [];
    public int ReplanAttempts { get; set; }
    public int ModelCalls { get; set; }
    public PlanningModelCall? PendingCall { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PlanningRequestMeasurement>? RequestMeasurements { get; set; }
    /// <summary>Durable advisory targets, separate from validation and repair diagnostics.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PlanningThresholdWarning>? ThresholdWarnings { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PlanningInspectionEvent>? InspectionEvents { get; set; }
    /// <summary>Canonical attempted strategies and exact request identities; never business review input.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<JsonObject>? StrategyAttempts { get; set; }
    public string? RejectedProposalHash { get; set; }
    public LLMUsageBudgetSnapshot? Usage { get; set; }
    public string? Yaml { get; set; }
    public string? ApprovedHash { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PlanningApprovalReview? ApprovalReview { get; set; }
    public string? SavedAgentId { get; set; }
}

public sealed class PlanningModelCall
{
    public string Id { get; set; } = "";
    public string Purpose { get; set; } = "tasks";
    // Absent on historical calls. The exact request and evidence map still own response syntax.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DecisionBasis { get; set; }
    public LLMRequest Request { get; set; } = new();
    // Requests reserve correction authority at issuance and classify the retained
    // response atomically with its transition.
    // 0 = ordinary call, 1 = navigation correction, 3 = draft correction.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CorrectionAccounting { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PlanningEvidenceAddresses? EvidenceAddresses { get; set; }
}

/// <summary>Exact navigation authority captured with one issued model request.</summary>
public sealed class PlanningEvidenceAddresses
{
    /// <summary>Fresh business reviews also use this exact map for implementation identities.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReviewImplementationIds { get; set; }
    public string RequestHash { get; set; } = "";
    public string RequestBasisHash { get; set; } = "";
    public string MapHash { get; set; } = "";
    public Dictionary<string, string> Addresses { get; set; } = new(StringComparer.Ordinal);
}

public sealed class PlanningCatalog
{
    /// <summary>Host loop limit observed at discovery, including independent extraction batches.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxLoopIterations { get; set; }
    public List<PlanningCapability> Capabilities { get; set; } = [];
    public List<string> AllowedStepTypes { get; set; } = [];
    public JsonObject StepContracts { get; set; } = new();
    public PlanningPolicy Policy { get; set; } = new();
}

public sealed class PlanningCapability
{
    public string Id { get; set; } = "";
    public string Description { get; set; } = "";
    public string StepType { get; set; } = "";
    public string? Server { get; set; }
    public string? Method { get; set; }
    public string? Kind { get; set; }
    public JsonObject InputSchema { get; set; } = new();
    public JsonObject OutputSchema { get; set; } = new();
    public JsonObject FixedInput { get; set; } = new();
    public List<PlanningLiteralBinding> RequestBindings { get; set; } = [];
    public string EffectKind { get; set; } = "unknown";
    public string Version { get; set; } = "";
    public PlanningOperation? Operation { get; set; }
    public McpCapabilityComposition? Composition { get; set; }
    public McpArtifactContract? ArtifactContract { get; set; }
    public JsonNode? Metadata { get; set; }
    public JsonNode? ExampleResponse { get; set; }
}

public sealed record PlanningLiteralBinding(string Path, JsonNode? Value);
public sealed record PlanningBinding(string Id, string WorkflowKey, PlanningValue Value, JsonObject Schema, string Availability);
public sealed record PlanningDiagnostic(string Code, string Location, string Message, bool Required = true, string? ValidationStage = null, string? Rule = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PlanningBudgetFailure? BudgetFailure { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PlanningPrerequisiteContext? Prerequisite { get; init; }
}
public sealed record PlanningBudgetFailure(string? Scope, string? Origin, string? LimitKind, decimal? Allowance,
    decimal? RequiredReservation, string? Currency, string? DispatchStatus)
{
    internal static PlanningBudgetFailure? FromDetails(JsonNode? details) => details is not JsonObject value ? null : new(
        value["scope"]?.GetValue<string>(), value["origin"]?.GetValue<string>(), value["limit_kind"]?.GetValue<string>(),
        Number(value["allowance"] ?? value["limit"]), Number(value["required_reservation"] ?? value["current"]),
        value["estimated_cost_currency"]?.GetValue<string>(), value["dispatch_status"]?.GetValue<string>());
    private static decimal? Number(JsonNode? node) => node is null ? null : decimal.TryParse(node.ToString(),
        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;
}
/// <summary>Located evidence for a missing prerequisite; never grants execution or approval authority.</summary>
public sealed record PlanningPrerequisiteContext(string Kind, string Description, string? Output = null,
    string? ConsumerCapability = null, string? ContractPath = null, string? RootActionId = null);

public sealed record PlanningValidationResult(string Id, string Outcome, string Description, List<PlanningDiagnostic> Diagnostics);
public sealed record PlanningArtifactBinding(string Workflow, string Step, string CapabilityId);
public sealed record PlanningArtifactValidationRequest(string Yaml, PlanningRequest Request, PlanningCatalog Catalog, IReadOnlyList<PlanningArtifactBinding> Bindings);

public interface IWorkflowPlanner
{
    Task<PlanningSession> AdvanceAsync(PlanningSession session, PlanningCommand command, IPlanningRuntime runtime, CancellationToken ct);
}

public interface IPlanningRuntime
{
    ICapabilityCatalog Capabilities { get; }
    IPlanningCapabilitySnapshotJournal? CapabilitySnapshots => null;
    Task VerifyDiscoveryRecoveryAsync(PlanningSession session, CancellationToken ct) =>
        throw new PlanningConflictException("This runtime has no host authorization for discovery recovery.");
    Task<PlanningCatalog> DiscoverAsync(PlanningRequest request, CancellationToken ct);
    Task<LLMResponse> CallAsync(LLMRequest request, string purpose, CancellationToken ct);
    Task<IReadOnlyList<PlanningDiagnostic>> ValidateAsync(PlanningArtifactValidationRequest request, CancellationToken ct);
    Task<IReadOnlyList<PlanningDiagnostic>> ValidateCatalogAsync(PlanningCatalog catalog, CancellationToken ct);
    Task CheckpointAsync(PlanningSession session, CancellationToken ct);
}

public interface IPlanningSessionStore
{
    Task<PlanningSession?> LoadAsync(string tenantId, string sessionId, CancellationToken ct);
    Task<bool> TrySaveAsync(PlanningSession session, long? expectedRevision, CancellationToken ct);
    Task<IReadOnlyList<PlanningSession>> ListAsync(string tenantId, CancellationToken ct);
}

public sealed class PlanningConflictException : InvalidOperationException
{
    public PlanningConflictException(string message) : this(message, null) { }
    public PlanningConflictException(string message, string? category) : base(message) => Category = category;
    public string? Category { get; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowOutOfOrderMetadataProperties = true)]
[JsonSerializable(typeof(TaskPlan))]
[JsonSerializable(typeof(PlanTask))]
[JsonSerializable(typeof(TaskValue))]
[JsonSerializable(typeof(TaskType))]
[JsonSerializable(typeof(PlanningChoice))]
[JsonSerializable(typeof(PlanningOperation))]
[JsonSerializable(typeof(PlanningSession))]
[JsonSerializable(typeof(PlanningRequirements))]
[JsonSerializable(typeof(PlanningRequirement))]
[JsonSerializable(typeof(PlanningCommitment))]
[JsonSerializable(typeof(PlanningCommittedResult))]
[JsonSerializable(typeof(CapabilityDiscoveryState))]
[JsonSerializable(typeof(CapabilityPage))]
[JsonSerializable(typeof(CapabilitySummary))]
[JsonSerializable(typeof(List<CapabilitySource>))]
[JsonSerializable(typeof(PlanningPrerequisiteContext))]
[JsonSerializable(typeof(List<PlanningSession>))]
[JsonSerializable(typeof(PlanningRequest))]
[JsonSerializable(typeof(PlanningCommand))]
[JsonSerializable(typeof(PlanningApprovalReview))]
[JsonSerializable(typeof(PlanningGenerationOptions))]
[JsonSerializable(typeof(PlanningTransportPolicy))]
[JsonSerializable(typeof(PlanningCatalog))]
[JsonSerializable(typeof(PlanningCapability))]
[JsonSerializable(typeof(PlanningGraph))]
[JsonSerializable(typeof(PlanningWorkflow))]
[JsonSerializable(typeof(PlanningNode))]
[JsonSerializable(typeof(PlanningSchema))]
[JsonSerializable(typeof(PlanningValue))]
[JsonSerializable(typeof(List<PlanningDiagnostic>))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(LLMRequest))]
[JsonSerializable(typeof(LLMResponse))]
[JsonSerializable(typeof(LLMUsageBudgetSnapshot))]
[JsonSerializable(typeof(HumanInputRequest))]
[JsonSerializable(typeof(PlanningConstructionState))]
[JsonSerializable(typeof(PlanningConstructionOptions))]
[JsonSerializable(typeof(PlanningConstructionPhasePolicy))]
[JsonSerializable(typeof(PlanningPhaseSettings))]
[JsonSerializable(typeof(PlanningConstructionCandidate))]
[JsonSerializable(typeof(PlanningConstructionExtension))]
[JsonSerializable(typeof(PlanningCompactConstructionState))]
[JsonSerializable(typeof(PlanningConstructionStep))]
[JsonSerializable(typeof(PlanningConstructionBlock))]
[JsonSerializable(typeof(List<PlanningConstructionBlock>))]
[JsonSerializable(typeof(PlanningConstructionReselection))]
[JsonSerializable(typeof(PlanningConstructionTypedPrerequisite))]
[JsonSerializable(typeof(PlanningConstructionSuspendedStep))]
[JsonSerializable(typeof(PlanningConstructionContinuationBinding))]
[JsonSerializable(typeof(PlanningConstructionBoundaryTransition))]
[JsonSerializable(typeof(List<PlanningConstructionBoundaryTransition>))]
[JsonSerializable(typeof(PlanningConstructionSource))]
[JsonSerializable(typeof(PlanningConstructionCommitment))]
[JsonSerializable(typeof(PlanningRequestMeasurement))]
[JsonSerializable(typeof(PlanningEvidenceAddresses))]
[JsonSerializable(typeof(PlanningModelCall))]
[JsonSerializable(typeof(List<PlanningRequestMeasurement>))]
[JsonSerializable(typeof(List<PlanningConstructionCheckpoint>))]
public partial class PlanningJsonContext : JsonSerializerContext;
