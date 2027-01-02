using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Planning.Examples;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class ConstructionPhasePolicyTests
{
    [Fact]
    public void FreshReviewsRetainTheirConfiguredAllowanceAndOldReservationsReplay()
    {
        var state = CapturedDecisionExecutionTests.Capture("Read a public value.");
        var review = state.Request.Options["construction_limits"]!["phasePolicy"]!["review"]!;
        review["reasoning"] = "none";
        review["outputTokens"] = 2048;
        var purpose = PlanningConstruction.GlobalPurpose;
        var schema = PlanningSchemas.Object(("decision", PlanningSchemas.Enum("ok")));
        schema["title"] = purpose;
        LLMRequest Issue() => PlanningConstructionPhasePolicies.Apply(new() { RequiredReviewCalls = 1,
            StructuredOutputSchema = schema }, state.Request, purpose);
        Assert.Equal(2048, Issue().MaxTokens);
        review["boundCompactOutput"] = true;
        var old = Issue();
        Assert.Equal(1536, old.MaxTokens);
        PlanningConstructionPhasePolicies.ValidateIssued(old, state.Request);
    }

    [Fact]
    public void DiscoveryOutputLimitSurvivesFactoringRepeatedOperationArrays()
    {
        var state = CapturedDecisionExecutionTests.Capture("Read an observation and look it up.");
        var navigation = state.Request.Options["construction_limits"]!["phasePolicy"]!["navigation"]!;
        navigation["boundCompactOutput"] = true;
        navigation["reasoning"] = "none";
        var ids = PlanningSchemas.Array(PlanningSchemas.Enum("first_read", "second_read", "another_read"), 1, 3);
        JsonObject Choice(string kind) => PlanningSchemas.Object(("kind", PlanningSchemas.Enum(kind)),
            ("operationIds", ids.DeepClone().AsObject()));
        var schema = PlanningSchemas.Object(("binding", new JsonObject
            { ["anyOf"] = new JsonArray(Choice("operation"), Choice("compose")) }));
        schema["$defs"] = new JsonObject();
        var request = PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.DiscoveryPurpose, "Choose.\n{}", schema);
        Assert.Contains("$ref", request.StructuredOutputSchema!.ToJsonString());
        PlanningConstructionPhasePolicies.ValidateIssued(request, state.Request);
        Assert.Equal(1024, request.MaxTokens);
    }

    [Theory]
    [InlineData(true, "none", 8000, 896)]
    [InlineData(true, "none", 256, 256)]
    [InlineData(false, "none", 8000, 8000)]
    [InlineData(true, "low", 8000, 8000)]
    public void ShortAllocationIsBoundToTheCapturedPolicyAndExactDecision(bool compact, string effort, int limit, int expected)
    {
        var state = PlannerFixture.Session();
        var draft = state.Request.Options["construction_limits"]!["phasePolicy"]!["draft"]!;
        draft["boundCompactOutput"] = compact;
        draft["reasoning"] = effort;
        draft["outputTokens"] = limit;
        state = PlannerFixture.Clone(state);
        var schema = JsonNode.Parse("""{"title":"construction_draft","properties":{"step":{"anyOf":[{"properties":{"operations":{"maxItems":4}}}]}}}""");
        var request = PlanningConstructionPhasePolicies.Apply(new() { RequiredReviewCalls = 1,
            StructuredOutputSchema = schema }, state.Request, "construction_draft");
        Assert.Equal(expected, request.MaxTokens);
        PlanningConstructionPhasePolicies.ValidateIssued(request, state.Request);
        request.MaxTokens--;
        Assert.Throws<PlanningConflictException>(() => PlanningConstructionPhasePolicies.ValidateIssued(request, state.Request));
    }

    [Theory]
    [InlineData(1, 7)]
    [InlineData(256000, 512000)]
    public async Task FreshDiagnosticInputTargetsSurviveCaptureRecoveryAndPlannerDispatch(int generationInput, int maximum)
    {
        var state = new PlanningSession { Request = new() { TenantId = "diagnostic-input-target", Prompt = "Preserve the supplied observations.",
            Generation = new("medium", generationInput, 8192),
            Options = new() { [PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1" } },
            Construction = new() { Limits = new() { PhasePolicy = InputPolicy(generationInput, maximum) } } };
        PlanningSessionCreation.Capture(state);
        var captured = state.Request.Options.ToJsonString();
        state = PlannerFixture.Clone(state);
        foreach (var purpose in new[] { "construction_intent", "construction_implementation", "construction_draft", "construction_local_judge" })
        {
            var phase = PlanningConstructionPhasePolicies.Resolve(state.Request, purpose);
            Assert.Equal(generationInput, phase.TargetInputTokens); Assert.Equal(maximum, phase.MaxInputTokens);
            var issued = PlanningConstructionPhasePolicies.Apply(new() { RequiredReviewCalls = 1,
                StructuredOutputSchema = new JsonObject { ["title"] = purpose } }, state.Request, purpose);
            PlanningConstructionPhasePolicies.ValidateIssued(issued, state.Request);
            Assert.Equal(8192, issued.MaxTokens);
        }
        var runtime = new TestRuntime { Respond = (_, purpose) =>
        {
            Assert.Equal("construction_intent", purpose);
            return new() { Json = new JsonObject { ["intent"] = new JsonObject {
                ["clauses"] = new JsonArray(new JsonObject { ["text"] = state.Request.Prompt, ["kind"] = "requirement",
                    ["inputs"] = new JsonArray(), ["outputs"] = new JsonArray() }) } } };
        } };
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Diagnostics); Assert.Single(runtime.Calls);
        Assert.Equal(captured, state.Request.Options.ToJsonString());
        Assert.Equal(generationInput, state.Request.Generation.MaxInputTokensPerRequest);
        Assert.Equal(maximum, state.Construction!.Limits.PhasePolicy!.Navigation.MaxInputTokens);
        if (maximum < 512)
        {
            var warnings = Assert.Single(state.RequestMeasurements!).Warnings!;
            Assert.Contains(warnings, warning => warning.Kind == "input_target" && warning.Threshold == generationInput);
            Assert.Contains(warnings, warning => warning.Kind == "input_maximum" && warning.Threshold == maximum);
        }
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { Kind = "configure_generation", ExpectedRevision = state.Revision,
            Generation = new("medium", 1, 8192) }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Diagnostics); Assert.Single(runtime.Calls);
        Assert.Equal(1, state.Request.Generation.MaxInputTokensPerRequest);
        Assert.Equal(captured, state.Request.Options.ToJsonString());
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 128001)]
    [InlineData(true, 128001)]
    public void OrdinaryAndTokenOnlyProfilesKeepTheirInputConfigurationRange(bool tokenOnly, int input)
    {
        var request = new PlanningRequest { Generation = new("medium", input, 8192) };
        if (tokenOnly) request.Options[PlanningTokenThresholds.OptionName] = "advisory";
        Assert.Throws<ArgumentException>(() => PlanningConstructionPhasePolicies.Capture(request, new()));
        request.Generation.MaxInputTokensPerRequest = 16000;
        request.Options["construction_limits"] = new JsonObject { ["phasePolicy"] = JsonSerializer.SerializeToNode(InputPolicy(input, input),
            PlanningJsonContext.Default.PlanningConstructionPhasePolicy) };
        Assert.Throws<ArgumentException>(() => PlanningConstructionPhasePolicies.Read(request));
        Assert.Throws<ArgumentException>(() => PlanningConstructionPhasePolicies.Resolve(request, "construction_draft"));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(2, 1)]
    [InlineData(1, 0)]
    public void DiagnosticPhaseTargetsStillRequirePositiveOrderedValues(int target, int maximum)
    {
        var request = new PlanningRequest { Options = new() { [PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1" } };
        Assert.Throws<PlanningConflictException>(() => PlanningConstructionPhasePolicies.Capture(request, InputPolicy(target, maximum)));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("\"diagnostic-v2\"")]
    public void MalformedDiagnosticAuthorityCannotEnableWiderInputTargets(string option)
    {
        var request = new PlanningRequest { Options = new() { [PlanningTokenThresholds.OptimizationOptionName] = JsonNode.Parse(option) } };
        Assert.Throws<PlanningConflictException>(() => PlanningConstructionPhasePolicies.Capture(request, InputPolicy(256000, 512000)));
    }

    [Theory]
    [InlineData(1, 7)]
    [InlineData(256000, 512000)]
    public void DiagnosticProfileFileUsesItsCapturedAuthorityWithoutClamping(int target, int maximum)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(InputPolicy(target, maximum), PlanningJsonContext.Default.PlanningConstructionPhasePolicy));
            var request = new PlanningRequest();
            PlanningBenchmarkMeasurements.ConfigureRequest(request, ["--diagnostic-optimization-thresholds", "--phase-policy", path], retained: false);
            var captured = PlanningBenchmarkMeasurements.Configuration(request).ToJsonString();
            var phase = PlanningConstructionPhasePolicies.Read(request)!.Draft;
            Assert.Equal(target, phase.TargetInputTokens); Assert.Equal(maximum, phase.MaxInputTokens);
            PlanningBenchmarkMeasurements.ConfigureRequest(request, ["--phase-policy", path], retained: true);
            Assert.Equal(captured, PlanningBenchmarkMeasurements.Configuration(request).ToJsonString());
        }
        finally { File.Delete(path); }
    }

    private static PlanningConstructionPhasePolicy InputPolicy(int target, int maximum) => new()
    {
        Navigation = new() { TargetInputTokens = target, MaxInputTokens = maximum },
        Draft = new() { TargetInputTokens = target, MaxInputTokens = maximum },
        Review = new() { TargetInputTokens = target, MaxInputTokens = maximum }
    };

    [Theory]
    [InlineData("collections", "high", "high", 8192)]
    [InlineData("amazon", "medium", "medium", 16384)]
    [InlineData("review-pr", "medium", "high", 8192)]
    public void EnlargedDiagnosticProfilesAreProspectiveAndDoNotRaiseExistingSessionAllowances(string scenario,
        string draftReasoning, string reviewReasoning, int reviewOutput)
    {
        var file = Path.Combine(AppContext.BaseDirectory, "Fixtures", "DiagnosticProfiles", "compact-diagnostic-" + scenario + ".json");
        var state = new PlanningSession(); PlanningSessionCreation.Capture(state);
        var original = PlanningBenchmarkMeasurements.Configuration(state.Request).ToJsonString();
        Assert.Throws<InvalidOperationException>(() => PlanningBenchmarkMeasurements.ConfigureRequest(state.Request,
            ["--phase-policy", file], retained: true));
        Assert.Equal(original, PlanningBenchmarkMeasurements.Configuration(state.Request).ToJsonString());
        var fresh = new PlanningRequest();
        PlanningBenchmarkMeasurements.ConfigureRequest(fresh, ["--phase-policy", file, "--max-input-tokens", "32000",
            "--max-output-tokens", "32768"], retained: false);
        var policy = PlanningConstructionPhasePolicies.Read(fresh)!;
        Assert.Equal(new[] { 3000, 8000, 4000 }, new[] { policy.Navigation.TargetInputTokens, policy.Draft.TargetInputTokens, policy.Review.TargetInputTokens });
        Assert.Equal(new[] { 24000, 32000, 24000 }, new[] { policy.Navigation.MaxInputTokens, policy.Draft.MaxInputTokens, policy.Review.MaxInputTokens });
        Assert.Equal("high", policy.Navigation.Reasoning); Assert.Equal(draftReasoning, policy.Draft.Reasoning); Assert.Equal(reviewReasoning, policy.Review.Reasoning);
        Assert.Equal(32768, policy.Navigation.OutputTokens); Assert.Equal(16384, policy.Draft.OutputTokens); Assert.Equal(reviewOutput, policy.Review.OutputTokens);
        Assert.Equal(64, fresh.MaxModelCalls); Assert.Equal(4, fresh.MaxReplanAttempts); Assert.Equal(300, fresh.Policy.MaxStepsTotal);
        var restored = PlanningBenchmarkMeasurements.RestoreConfiguration(PlanningBenchmarkMeasurements.Configuration(fresh));
        Assert.Equal(PlanningBenchmarkMeasurements.PhasePolicyHash(fresh), PlanningBenchmarkMeasurements.PhasePolicyHash(restored));
        fresh.Generation.MaxInputTokensPerRequest = 10000;
        Assert.Equal(10000, PlanningConstructionPhasePolicies.Resolve(fresh, PlanningConstruction.DraftPurpose).MaxInputTokens);
    }

    [Theory]
    [InlineData("construction_intent", 3000, 6000, 8192)]
    [InlineData("construction_select", 3000, 6000, 8192)]
    [InlineData("construction_implementation", 3000, 6000, 8192)]
    [InlineData("construction_discovery", 3000, 6000, 8192)]
    [InlineData("construction_draft", 8000, 16000, 8192)]
    [InlineData("replan", 8000, 16000, 8192)]
    [InlineData("construction_local_judge", 4000, 8000, 2048)]
    [InlineData("construction_global_judge", 4000, 8000, 2048)]
    public void FreshCaptureSeparatesPresentationTargetFromCompleteRequestCeiling(string purpose, int target, int maximum, int output)
    {
        var state = new PlanningSession();
        PlanningSessionCreation.Capture(state);
        var settings = PlanningConstructionPhasePolicies.Resolve(state.Request, purpose);
        Assert.NotNull(state.Construction!.Limits.PhasePolicy);
        Assert.Equal(target, settings.TargetInputTokens);
        Assert.Equal(maximum, settings.MaxInputTokens);
        Assert.Equal(output, settings.OutputTokens);
        Assert.Equal(Math.Min(maximum, 7_999), PlanningConstructionInputPolicy.EffectiveLimit(state.Request, purpose));
        Assert.Equal("medium", settings.Reasoning);
    }


    [Theory]
    [InlineData(false, 8192)]
    [InlineData(true, 32768)]
    public void DiagnosticPhaseAllocationIsCapturedAndIssuedWithoutLegacyDefaultClamping(bool diagnostic, int expected)
    {
        var state = new PlanningSession { Construction = new() { Limits = new() { PhasePolicy = new()
        {
            Draft = new() { TargetInputTokens = 12000, MaxInputTokens = 32000, OutputTokens = 32768 }
        } } } };
        if (diagnostic) state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        state.Request.Generation = new("medium", 16000, 8192);
        PlanningSessionCreation.Capture(state);
        var restored = PlannerFixture.Clone(state);
        var phase = PlanningConstructionPhasePolicies.Resolve(restored.Request, PlanningConstruction.DraftPurpose);
        Assert.Equal(expected, phase.OutputTokens);
        Assert.Equal(diagnostic ? 32000 : 16000, phase.MaxInputTokens);
        var request = PlanningConstructionPhasePolicies.Apply(new() { RequiredReviewCalls = 1, StructuredOutputSchema = new JsonObject
            { ["title"] = PlanningConstruction.DraftPurpose } }, restored.Request, PlanningConstruction.DraftPurpose);
        Assert.Equal(expected, request.MaxTokens);
        Assert.Equal(expected, PlanningModelCalls.ConstructionOutputLimit(restored, PlanningConstruction.DraftPurpose));
        PlanningConstructionPhasePolicies.ValidateIssued(request, restored.Request);
        Assert.Equal(JsonSerializer.Serialize(state.Request.Options, PlanningJsonContext.Default.JsonObject),
            JsonSerializer.Serialize(restored.Request.Options, PlanningJsonContext.Default.JsonObject));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReasoningOverridesAreCapturedByPurposeAndDoNotChangeOutputReservations(bool diagnostic)
    {
        var policy = new PlanningConstructionPhasePolicy();
        policy.Draft.Reasoning = policy.Review.Reasoning = "low";
        policy.ReplanReasoning = policy.GlobalReviewReasoning = "high";
        var state = new PlanningSession { Construction = new() { Limits = new() { PhasePolicy = policy } } };
        if (diagnostic) state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        PlanningSessionCreation.Capture(state);
        policy.ReplanReasoning = "none";
        var restored = PlannerFixture.Clone(state).Request;
        foreach (var (purpose, effort, limit) in new[] { ("construction_draft", "low", 8192), ("replan", "high", 8192),
                     ("construction_local_judge", "low", 2048), ("construction_global_judge", "high", 2048) })
        {
            var request = PlanningConstructionPhasePolicies.Apply(new() { RequiredReviewCalls = 1,
                StructuredOutputSchema = new JsonObject { ["title"] = purpose } }, restored, purpose);
            Assert.Equal(effort, request.Reasoning);
            Assert.Equal(limit, request.MaxTokens);
            PlanningConstructionPhasePolicies.ValidateIssued(request, restored);
            request.Reasoning = "none";
            Assert.Throws<PlanningConflictException>(() => PlanningConstructionPhasePolicies.ValidateIssued(request, restored));
        }
        Assert.Throws<ArgumentException>(() => PlanningConstructionPhasePolicies.Validate(new() { ReplanReasoning = "unknown" }));
    }

    [Fact]
    public void ExplicitTighterCapturedPhaseInputsRemainHardCeilings()
    {
        var state = new PlanningSession { Construction = new() { Limits = new()
        {
            PhasePolicy = new()
            {
                Navigation = new() { TargetInputTokens = 2_000, MaxInputTokens = 2_000 },
                Draft = new() { TargetInputTokens = 4_000, MaxInputTokens = 4_000 },
                Review = new() { TargetInputTokens = 1_000, MaxInputTokens = 1_000 }
            }
        } } };
        PlanningSessionCreation.Capture(state);
        foreach (var (purpose, maximum) in new[] { ("construction_select", 2_000), ("construction_draft", 4_000), ("construction_local_judge", 1_000) })
        {
            var phase = PlanningConstructionPhasePolicies.Resolve(state.Request, purpose);
            Assert.Equal(maximum, phase.MaxInputTokens);
            Assert.Equal(maximum, phase.TargetInputTokens);
            Assert.Equal(Math.Min(maximum, 7_999), PlanningConstructionInputPolicy.EffectiveLimit(state.Request, purpose));
        }
    }

    [Fact]
    public void EffectiveCapturedProfileDoesNotDriftBetweenBenchmarkCreationAndPlannerCapture()
    {
        var state = new PlanningSession();
        state.Request.Generation.MaxInputTokensPerRequest = 5000;
        state.Request.Generation.MaxOutputTokens = 1024;
        PlanningBenchmarkMeasurements.ConfigureRequest(state.Request, [], false);
        PlanningBenchmarkMeasurements.CaptureConstructionSettings(state);
        var before = PlanningBenchmarkMeasurements.Configuration(state.Request).ToJsonString();
        PlanningSessionCreation.Capture(state);
        Assert.Equal(before, PlanningBenchmarkMeasurements.Configuration(state.Request).ToJsonString());
        var resolved = PlanningConstructionPhasePolicies.Resolve(state.Request, "construction_draft");
        Assert.Equal(5000, resolved.TargetInputTokens);
        Assert.Equal(5000, resolved.MaxInputTokens);
        Assert.Equal(1024, resolved.OutputTokens);
        var retained = PlannerFixture.Clone(state);
        PlanningSessionCreation.Capture(retained);
        Assert.Equal(before, PlanningBenchmarkMeasurements.Configuration(retained.Request).ToJsonString());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"version":2}""")]
    [InlineData("""{"version":1,"navigation":{},"draft":{},"review":{}}""")]
    public void PresentMalformedOrUnsupportedPolicyNeverFallsBack(string value)
    {
        var request = new PlanningRequest { Options = new() { ["construction_limits"] = new JsonObject { ["phasePolicy"] = JsonNode.Parse(value) } } };
        Assert.Throws<PlanningConflictException>(() => PlanningConstructionPhasePolicies.Resolve(request, "construction_select"));
        Assert.Throws<PlanningConflictException>(() => PlanningConstructionInputPolicy.EffectiveLimit(request, "construction_select"));
    }

    [Fact]
    public void PhaseOutputAndReasoningAreResolvedBeforeRequestIdentityWithoutMutatingOtherFamilies()
    {
        var state = new PlanningSession { Construction = new() { Limits = new() { PhasePolicy = new()
        {
            Navigation = new() { TargetInputTokens = 3000, MaxInputTokens = 6000, Reasoning = "low", OutputTokens = 4096 },
            Draft = new() { TargetInputTokens = 8000, MaxInputTokens = 16000, Reasoning = "high", OutputTokens = 16384 }
        } } } };
        PlanningSessionCreation.Capture(state);
        var original = state.Request.Options.ToJsonString();
        var navigation = PlanningConstructionPhasePolicies.Apply(new() { MaxTokens = 8192 }, state.Request, "construction_select");
        var draft = PlanningConstructionPhasePolicies.Apply(new() { MaxTokens = 8192 }, state.Request, "construction_draft");
        Assert.Equal("low", navigation.Reasoning); Assert.Equal(4096, navigation.MaxTokens);
        Assert.Equal("high", draft.Reasoning); Assert.Equal(16384, draft.MaxTokens);
        Assert.True(draft.RequireOutputTokenLimit); Assert.False(draft.DisableTransportRetries); Assert.False(draft.UseBackgroundMode);
        Assert.Equal(2048, PlanningConstructionPhasePolicies.Resolve(state.Request, "construction_local_judge").OutputTokens);
        Assert.Equal(original, state.Request.Options.ToJsonString());
        Assert.Throws<PlanningConflictException>(() => PlanningConstructionPhasePolicies.Resolve(state.Request, "unknown"));
    }

    [Fact]
    public async Task ExceedingTargetDoesNotDispatchAnExtraCallButExceedingMaximumStopsBeforeDispatch()
    {
        var state = new PlanningSession(); PlanningSessionCreation.Capture(state);
        var runtime = new TestRuntime { Respond = (_, _) => new LLMResponse { Json = new JsonObject { ["value"] = "ok" } } };
        var schema = PlanningSchemas.Object(("value", PlanningSchemas.String()));
        await PlanningModelCalls.CallAsync(state, runtime, "construction_select", new string('x', 10000), schema, PlannerFixture.Ct, 8192);
        var admitted = Assert.Single(state.RequestMeasurements!);
        Assert.InRange(admitted.EstimatedInputTokens, 3001, 6000);
        Assert.Equal(3000, admitted.InputTarget);
        Assert.NotNull(admitted.TargetWarning);
        Assert.Contains("maximum 6000", admitted.TargetWarning, StringComparison.Ordinal);
        Assert.Empty(state.Diagnostics);
        Assert.Single(runtime.Calls); Assert.Equal(1, state.ModelCalls);
        await Assert.ThrowsAsync<WorkflowRuntimeException>(() => PlanningModelCalls.CallAsync(state, runtime, "construction_select",
            new string('x', 20000), schema, PlannerFixture.Ct, 8192));
        Assert.Single(runtime.Calls); Assert.Equal(1, state.ModelCalls); Assert.Equal(0, state.ReplanAttempts);
        Assert.Equal("rejected_before_dispatch", state.RequestMeasurements!.Last().Admission);
        Assert.Null(state.RequestMeasurements!.Last().TargetWarning);
    }

    [Theory]
    [InlineData("construction_discovery")]
    [InlineData("replan")]
    [InlineData("construction_local_judge")]
    [InlineData("construction_global_judge")]
    public void EvidenceAdmissionRecordsOneAdvisoryPerExactRequestWithoutRepairOrApprovalChanges(string purpose)
    {
        var state = new PlanningSession { Yaml = "unchanged artifact" };
        PlanningSessionCreation.Capture(state);
        var phaseName = purpose == "replan" ? "draft" : purpose.EndsWith("judge", StringComparison.Ordinal) ? "review" : "navigation";
        var phase = state.Request.Options["construction_limits"]!["phasePolicy"]![phaseName]!;
        phase["targetInputTokens"] = 1000; phase["maxInputTokens"] = 3000;
        var schema = PlanningSchemas.Object(("value", PlanningSchemas.String()));
        var shortRequest = PlanningModelCalls.PrepareRequest(state, purpose, "Bounded evidence.", schema);
        PlanningConstruction.AdmitEvidenceFollowup(state, shortRequest, purpose);
        Assert.Null(Assert.Single(state.RequestMeasurements!).TargetWarning);
        var larger = PlanningModelCalls.PrepareRequest(state, purpose, new string('x', 4000), schema);
        var beforeHash = state.ComputeArtifactHash();
        PlanningConstruction.AdmitEvidenceFollowup(state, larger, purpose);
        var warning = state.RequestMeasurements!.Last();
        Assert.InRange(warning.EstimatedInputTokens, 1001, 3000);
        Assert.NotNull(warning.TargetWarning);
        Assert.Contains("response_schema=", warning.TargetWarning, StringComparison.Ordinal);
        Assert.Contains("instructions=", warning.TargetWarning, StringComparison.Ordinal);
        PlanningConstruction.AdmitEvidenceFollowup(state, larger, purpose);
        Assert.Equal(2, state.RequestMeasurements!.Count);
        Assert.Empty(state.Diagnostics); Assert.Empty(state.Construction!.Candidate?.Diagnostics ?? []);
        Assert.Equal(0, state.ModelCalls); Assert.Equal(0, state.ReplanAttempts);
        Assert.Equal(beforeHash, state.ComputeArtifactHash());
        var restored = PlannerFixture.Clone(state);
        Assert.Equal(warning.TargetWarning, restored.RequestMeasurements!.Last().TargetWarning);
        PlanningConstruction.AdmitEvidenceFollowup(restored, larger, purpose);
        Assert.Equal(2, restored.RequestMeasurements!.Count);
        var report = PlanningBenchmarkMeasurements.RequestMetrics(new JsonObject
            { ["session"] = JsonSerializer.SerializeToNode(restored, PlanningJsonContext.Default.PlanningSession) })["phases"]![purpose]!;
        Assert.Equal(1, report["above_target_warnings"]!.GetValue<int>());
        Assert.Equal(warning.CompleteRequestBytes, report["p95_complete_request_bytes"]!.GetValue<long>());
        var oversized = PlanningModelCalls.PrepareRequest(state, purpose, new string('x', 12000), schema);
        Assert.Throws<PlanningResponseException>(() => PlanningConstruction.AdmitEvidenceFollowup(state, oversized, purpose));
        Assert.Equal("rejected_before_dispatch", state.RequestMeasurements!.Last().Admission);
        Assert.Null(state.RequestMeasurements!.Last().TargetWarning);
        Assert.Empty(state.Diagnostics); Assert.Equal(beforeHash, state.ComputeArtifactHash());
    }

    [Fact]
    public void NamedCohortsPreserveOldKeysAndFreezePhaseProfilesSeparately()
    {
        Assert.Null(PlanningBenchmarkMeasurements.Cohort([]));
        Assert.Equal("source:fixture:collections:1", PlanningBenchmarkMeasurements.CorpusRunKey("source", "fixture", null, null, "collections", 1));
        Assert.Equal("source:fixture:judge:collections:1", PlanningBenchmarkMeasurements.CorpusRunKey("source", "fixture", "judge", null, "collections", 1));
        Assert.NotEqual(PlanningBenchmarkMeasurements.CorpusRunKey("source", "fixture", null, "control", "collections", 1),
            PlanningBenchmarkMeasurements.CorpusRunKey("source", "fixture", null, "low", "collections", 1));
        Assert.Throws<ArgumentException>(() => PlanningBenchmarkMeasurements.Cohort(["--cohort", "invalid:identity"]));
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var profile = new PlanningConstructionPhasePolicy(); profile.Navigation.Reasoning = "low";
            File.WriteAllText(path, JsonSerializer.Serialize(profile, PlanningJsonContext.Default.PlanningConstructionPhasePolicy));
            var request = new PlanningRequest();
            PlanningBenchmarkMeasurements.ConfigureRequest(request, ["--phase-policy", path], false);
            var hash = PlanningBenchmarkMeasurements.PhasePolicyHash(request);
            PlanningBenchmarkMeasurements.ConfigureRequest(request, ["--phase-policy", path], true);
            var restored = PlanningBenchmarkMeasurements.RestoreConfiguration(PlanningBenchmarkMeasurements.Configuration(request));
            Assert.Equal(hash, PlanningBenchmarkMeasurements.PhasePolicyHash(restored));
            profile.Navigation.OutputTokens = 4096;
            File.WriteAllText(path, JsonSerializer.Serialize(profile, PlanningJsonContext.Default.PlanningConstructionPhasePolicy));
            Assert.Throws<InvalidOperationException>(() => PlanningBenchmarkMeasurements.ConfigureRequest(request, ["--phase-policy", path], true));
            Assert.Equal(hash, PlanningBenchmarkMeasurements.PhasePolicyHash(request));
        }
        finally { File.Delete(path); }
    }
}
