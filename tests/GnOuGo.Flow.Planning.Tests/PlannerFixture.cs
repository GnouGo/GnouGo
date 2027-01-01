using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Planning.Examples;
namespace GnOuGo.Flow.Planning.Tests;
internal static class PlannerFixture
{
    internal static void ObserveInputBudget(PlanningRequestMeasurement measurement, long? target = null) =>
        ObserveInputBudget(measurement.EstimatedInputTokens, target ?? measurement.InputLimit, measurement.Phase, measurement.Components);

    internal static void ObserveInputBudget(long estimate, long target, string phase = "Planning request",
        IReadOnlyList<PlanningRequestComponentMeasurement>? components = null)
    {
        Assert.True(estimate > 0);
        if (estimate <= target) return;
        var details = components is { Count: > 0 }
            ? " Request bytes by component: " + string.Join(", ", components.Select(c => $"{c.Component}={c.SerializedBytes}")) + "."
            : "";
        TestContext.Current.AddWarning($"{phase} estimated {estimate} input tokens against a target of {target}.{details}");
    }

    internal static CancellationToken Ct => TestContext.Current.CancellationToken;
    internal static PlanningSession Session() => Capture(new() { Request = new() { TenantId = "test", Prompt = "Return a greeting",
        MaxModelCalls = 64, MaxReplanAttempts = 4, Generation = new("medium", 12_000, 8_192) } });
    internal static PlanningGraph Greeting(string message = "Hello") => new()
    {
        Summary = "Return a greeting", Workflows = [new()
        {
            Steps = [new() { Key = "greet", Type = "set", Input = PlanningCorpus.Obj(("message", PlanningCorpus.Text(message))) }],
            Outputs = [new() { Name = "message", Value = PlanningCorpus.Ref("output", "greet", "message") }]
        }]
    };
    internal static PlanningRequirements Requirements() => new() { Summary = "Return a greeting", Inputs = [], Outcomes = [new("message", "Return a greeting")] };
    internal static PlanningSession Clone(PlanningSession state) => JsonSerializer.Deserialize(JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession), PlanningJsonContext.Default.PlanningSession)!;
    internal static PlanningSession Capture(PlanningSession state)
    {
        PlanningSessionCreation.Capture(state);
        return Clone(state);
    }
    internal static async Task<PlanningSession> RunAsync(TestRuntime runtime, PlanningSession? state = null)
    {
        state ??= Session(); var planner = new HybridWorkflowPlanner();
        for (var i = 0; i < 30 && !PlanningStatus.IsWaiting(state.Status) && !PlanningStatus.IsTerminal(state.Status); i++)
            state = await planner.AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, Ct);
        return state;
    }
}
internal sealed class TestRuntime : IPlanningRuntime, IPlanningConstructionAdmission, ILocalPlanningTokenCounter
{
    internal Func<LLMRequest, long?>? LocalCounter { get; init; }
    public long? CountRenderedInput(LLMRequest request) => LocalCounter?.Invoke(request);
    internal readonly List<LLMRequest> Calls = [];
    internal readonly List<PlanningSession> Checkpoints = [];
    internal bool SnapshotCheckpoints { get; set; } = true;
    internal int CheckpointCount;
    internal long SnapshotAllocations;
    internal long SnapshotTicks;
    private readonly Dictionary<string, PlanningEvidenceAddresses> _evidenceAddresses = new(StringComparer.Ordinal);
    internal bool EncodeCanonicalEvidence = true;
    internal string EvidenceId(LLMRequest request, string canonical)
    {
        if (request.ClientRequestId is not { } id || !_evidenceAddresses.TryGetValue(id, out var mapping))
            throw new InvalidOperationException("The fixture must capture the exact issued evidence map before constructing its raw response.");
        return mapping.Addresses.Single(pair => pair.Value == canonical).Key;
    }
    internal JsonNode WireResponse(LLMRequest request, JsonNode response) =>
        WireEvidence(response, _evidenceAddresses.GetValueOrDefault(request.ClientRequestId!));
    internal void CaptureIssued(PlanningModelCall call)
    {
        PlanningModelCalls.ValidateEvidenceAddresses(call);
        if (call.EvidenceAddresses is { } mapping) _evidenceAddresses[call.Id] = mapping;
    }
    internal Action<PlanningSession>? Checkpointed;
    internal readonly WorkflowPlanningRuntime Actual;
    internal TaskPlanFixture Proposal = new() { Requirements = PlannerFixture.Requirements(), Plan = PlanningCorpus.Greeting() };
    internal Func<LLMRequest, string, LLMResponse>? Respond;
    internal Action<LLMRequest, int, IReadOnlyList<int>>? AdmitConstruction { get; set; }
    internal IReadOnlyList<PlanningDiagnostic>? CatalogChanges { get; set; }
    internal IReadOnlyList<PlanningDiagnostic>? Validation { get; set; }
    internal int Discoveries;
    public ICapabilityCatalog Capabilities { get; set; }
    public IPlanningCapabilitySnapshotJournal? CapabilitySnapshots { get; set; }
    internal Func<PlanningSession, CancellationToken, Task>? DiscoveryRecoveryGuard { get; set; }
    public Task VerifyDiscoveryRecoveryAsync(PlanningSession state, CancellationToken ct) => DiscoveryRecoveryGuard?.Invoke(state, ct)
        ?? throw new PlanningConflictException("No fixture recovery authorization.");
    internal TestRuntime(WorkflowEngine? engine = null)
    { Actual = new(engine ?? new(), (_, _) => Task.CompletedTask); Capabilities = Actual.Capabilities; }
    public Task<PlanningCatalog> DiscoverAsync(PlanningRequest request, CancellationToken ct) { Discoveries++; return Actual.DiscoverAsync(request, ct); }
    public Task<LLMResponse> CallAsync(LLMRequest request, string purpose, CancellationToken ct)
    {
        Calls.Add(request);
        LLMResponse response;
        try { response = Respond?.Invoke(request, purpose) ?? throw new InvalidOperationException("Configure explicit responses for the current incremental planning protocol."); }
        catch (Exception error)
        {
            TestContext.Current.TestOutputHelper?.WriteLine(error.ToString());
            throw;
        }
        if (EncodeCanonicalEvidence && response.Json is not null)
        {
            var canonical = response.Json;
            if (request.StructuredOutputSchema is { } schema && PlanningEvidenceSelectionWire.Issued(schema) && canonical["evidenceRequests"] is JsonObject)
                canonical = PlanningEvidenceSelectionWire.CanonicalResponse(canonical, schema);
            if (request.ClientRequestId is { } id && _evidenceAddresses.TryGetValue(id, out var addresses))
                canonical = WireEvidence(canonical, addresses);
            response.Json = request.StructuredOutputSchema is null ? canonical : PlanningEvidenceSelectionWire.WireResponse(canonical, request.StructuredOutputSchema);
        }
        if (Environment.GetEnvironmentVariable("GNOUGO_OFFLINE_MEASURE") == "1")
            MeasureScript(request, purpose, response);
        return Task.FromResult(response);
    }

    private sealed class ScriptedReview(PlanningApprovalReview receipt) : IPlanningApprovalReviewProvider
    {
        public Task<PlanningApprovalReview> ResolveApprovalReviewAsync(PlanningSession session, string reviewId, CancellationToken ct)
        {
            Assert.Equal(receipt.Id, reviewId);
            Assert.Equal(receipt.ArtifactHash, session.ComputeArtifactHash());
            return Task.FromResult(receipt);
        }
    }

    internal static async Task<PlanningSession> ApproveAsync(PlanningSession state, WorkflowEngine engine,
        string requirementId, string expectedBehavior)
    {
        Assert.Equal(PlanningStatus.FinalReview, state.Status);
        Assert.Equal(requirementId, Assert.Single(state.Requirements!.Outcomes).Id);
        Assert.Empty(state.Diagnostics);
        var hash = state.ComputeArtifactHash();
        Assert.NotNull(hash);
        var reviewId = "offline-oracle";
        var receipt = new PlanningApprovalReview(reviewId, "delegated_test", "offline-test",
            PlanningGraphCompiler.Fingerprint(state.Request.Prompt), PlanningGraphCompiler.Fingerprint($"{hash}/{expectedBehavior}"),
            state.Request.TenantId, state.Request.SessionId, state.Revision, hash, [requirementId], DateTimeOffset.UnixEpoch);
        var reviewer = new WorkflowPlanningRuntime(engine, (_, _) => Task.CompletedTask) { ApprovalReviews = new ScriptedReview(receipt) };
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { Kind = "approve", ExpectedRevision = state.Revision,
            ArtifactHash = hash, ApprovalReviewId = reviewId, ReviewedRequirementIds = [requirementId] }, reviewer, PlannerFixture.Ct);
        Assert.Equal(PlanningStatus.Approved, state.Status);
        Assert.Equal("delegated_test", state.ApprovalReview!.Origin);
        Assert.Equal(hash, state.ApprovedHash);
        return state;
    }

    internal static void Observe(PlanningSession state, bool? verified = null, int? rejectedRepairs = null,
        int? reusedDefinitions = null)
    {
        if (Environment.GetEnvironmentVariable("GNOUGO_OFFLINE_MEASURE") != "1") return;
        var construction = state.Construction;
        var measurements = state.RequestMeasurements;
        TestContext.Current.TestOutputHelper!.WriteLine("OBSERVED " + JsonSerializer.Serialize(new
        {
            status = state.Status, verified, diagnostics = state.Diagnostics.Select(d => d.Code).ToArray(),
            contributions = construction?.Checkpoints.Count(c => c.Progress?.NewBehaviors > 0),
            obligations = construction?.Requirements.Count(r => r.Status == "closed"),
            declaredBindings = state.Plan?.Root.Outputs.Count, boundOutputs = verified == true ? state.Plan?.Root.Outputs.Count : null,
            invalidated = construction?.Checkpoints.Count(c => c.InvalidatedTaskIds.Count != 0),
            invalidations = construction?.Invalidations.Count, correctionAttempts = state.ReplanAttempts, rejectedRepairs,
            repairs = measurements?.Count(m => m.Phase == "replan" && m.Admission == "admitted"),
            reusedDefinitions,
            admissionFailures = measurements?.Count(m => m.Admission == "rejected_before_dispatch"),
            preparedOnly = measurements?.Count(m => m.Admission == "prepared"),
            longestWithoutProgress = measurements?.SelectMany(m => m.Transitions ?? [])
                .Select(t => t.NonProductiveModelCalls).DefaultIfEmpty().Max()
        }));
    }

    // Measure the exact request and the post-alias scripted response. Never
    // export the prompt, evidence, session IDs or receipts to the scorecard.
    private readonly HashSet<string> _seenEvidence = new(StringComparer.Ordinal);
    private void MeasureScript(LLMRequest request, string purpose, LLMResponse response)
    {
        var measured = PlanningRequestMeasurements.Measure(request, purpose, 0);
        Assert.Equal(measured.CompleteRequestBytes, measured.Components.Sum(part => part.SerializedBytes));
        var repeated = 0;
        var offset = request.Prompt.LastIndexOf("\n{", StringComparison.Ordinal);
        if (offset >= 0 && JsonNode.Parse(request.Prompt[(offset + 1)..]) is JsonObject context)
        {
            foreach (var entries in new[] { context["evidence"], context["retainedEvidence"]?["values"] }.OfType<JsonObject>())
                foreach (var (key, value) in entries)
                    if (value is not null && !_seenEvidence.Add(PlanningGraphCompiler.Fingerprint(key + "\n" + value.ToJsonString())))
                        repeated += JsonEncodedText.Encode(value.ToJsonString()).EncodedUtf8Bytes.Length;
        }
        var result = response.Json;
        var consultation = result?["evidenceRequests"] is JsonArray { Count: > 0 } or JsonObject ||
            result?["discoveryRequests"] is JsonArray { Count: > 0 } or JsonObject ||
            result?["action"]?["kind"]?.ToString() == "evidence" || result?["decision"]?["verdict"]?.ToString() == "needs_context";
        var administrative = consultation || (result?["step"] ?? result?["binding"])?["kind"]?.ToString() == "navigate";
        var components = measured.Components.ToDictionary(part => part.Component, part => part.SerializedBytes);
        var outputBytes = System.Text.Encoding.UTF8.GetByteCount(result?.ToJsonString() ?? response.Text ?? "");
        TestContext.Current.TestOutputHelper!.WriteLine("WIRE " + JsonSerializer.Serialize(new
        {
            phase = purpose, input = measured.EstimatedInputTokens, bytes = measured.CompleteRequestBytes, components,
            outputBytes, output = ModelRequestAdmission.EstimateTokens(outputBytes) - ModelRequestAdmission.EstimateTokens(0),
            outputLimit = request.MaxTokens, repeated, administrative, consultation
        }));
    }
    internal static JsonNode WireEvidence(JsonNode response, PlanningEvidenceAddresses? addresses)
    {
        var wire = response.DeepClone();
        if (addresses is not null) Evidence(wire);
        if (addresses?.ReviewImplementationIds == true && wire["decision"]?["targets"] is JsonArray targets)
            for (var index = 0; index < targets.Count; index++)
            {
                var target = targets[index]!.ToString();
                var canonical = target.StartsWith('/') ? "scope:" + target : "task:" + target;
                var alias = addresses.Addresses.SingleOrDefault(item => item.Value == canonical).Key;
                if (alias is not null) targets[index] = alias;
            }
        return wire;
        void Evidence(JsonNode? node)
        {
            if (node is JsonArray array) { foreach (var item in array) Evidence(item); return; }
            if (node is not JsonObject obj) return;
            foreach (var pair in obj)
                if (pair.Key is "evidenceRequests" or "contextRequests" or "evidenceAddresses" && pair.Value is JsonArray values)
                    for (var index = 0; index < values.Count; index++)
                    {
                        var canonical = values[index]?.ToString();
                        var shortId = addresses!.Addresses.SingleOrDefault(item => item.Value == canonical).Key;
                        if (shortId is not null) values[index] = shortId;
                    }
                else if (pair.Key is not ("extension" or "patch" or "interfaces")) Evidence(pair.Value);
        }
    }
    public Task<IReadOnlyList<PlanningDiagnostic>> ValidateAsync(PlanningArtifactValidationRequest request, CancellationToken ct) => Validation is null ? Actual.ValidateAsync(request, ct) : Task.FromResult(Validation);
    public Task<IReadOnlyList<PlanningDiagnostic>> ValidateCatalogAsync(PlanningCatalog catalog, CancellationToken ct) => CatalogChanges is null ? Actual.ValidateCatalogAsync(catalog, ct) : Task.FromResult(CatalogChanges);
    public Task CheckpointAsync(PlanningSession state, CancellationToken ct)
    {
        if (state.PendingCall is { } call) CaptureIssued(call);
        CheckpointCount++;
        if (SnapshotCheckpoints)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            Checkpoints.Add(PlannerFixture.Clone(state));
            SnapshotTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
            SnapshotAllocations += GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Checkpointed?.Invoke(state);
        return Task.CompletedTask;
    }
    public Task AdmitConstructionAsync(LLMRequest request, int inputTokenCeiling, IReadOnlyList<int> outputTokenCeilings, CancellationToken ct)
    { AdmitConstruction?.Invoke(request, inputTokenCeiling, outputTokenCeilings); return Task.CompletedTask; }
}
