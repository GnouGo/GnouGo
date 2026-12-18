using GnOuGo.Flow.Planning.Capabilities;
using GnOuGo.Flow.Integrations.Planning;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Agent.Server.Hosting;
using GnOuGo.Agent.Server.Configuration;
using GnOuGo.Agent.Mcp.Services;
using GnOuGo.AI.Core;
using GnOuGo.Planning.Examples;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Integrations;
using GnOuGo.Agent.Server.Planning;
using GnOuGo.Agent.Server.SmartFlow;
using GnOuGo.Agent.Server.Telemetry;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;
using GnOuGo.KeyVault.Core;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;

// Explicit live harness: actual Agent.Server, actual configured provider, existing campaign ledger.
// No credentials or bootstrap links are exported. The campaign lease is held by the caller.
internal static partial class ServerLiveDiagnostics
{
    private const string DiagnosticEnvelopeMode = "diagnostic_targets_with_execution_reserve";

    internal static bool UsesDiagnosticEnvelope(JsonObject? envelope, JsonObject? previous) =>
        envelope is not null && (previous is null ||
            previous["planning_envelope_mode"]?.GetValue<string>() == DiagnosticEnvelopeMode &&
            JsonNode.DeepEquals(previous["planning_envelope"], envelope));

    internal static decimal ExecutionReserve(JsonObject envelope, decimal available)
    {
        var maximum = envelope["execution_verification_reserve_eur"]!.GetValue<decimal>();
        if (envelope["execution_verification_reserve_fraction"] is not { } fraction) return maximum;
        var share = fraction.GetValue<decimal>();
        if (share is <= 0 or >= 1) throw new ArgumentOutOfRangeException(nameof(envelope), "The execution share must be between zero and one.");
        return Math.Min(maximum, decimal.Round(available * share, 2, MidpointRounding.ToPositiveInfinity));
    }

    internal static bool IsBudgetOverrun(IEnumerable<PlanningDiagnostic> diagnostics, PlanningRequestMeasurement? measurement = null)
    {
        var required = diagnostics.Where(d => d.Required).ToArray();
        return required.Length > 0 && required.All(d => d.Code == GnOuGo.Flow.Core.Models.ErrorCodes.LlmBudgetExceeded ||
            d.Code == "MODEL_OUTPUT_LIMIT" && measurement is { Admission: "admitted", Result: "output_limit", IssuedOutputTokens: > 0 } &&
            measurement.OutputTokens == measurement.IssuedOutputTokens && d.Location == "/phases/" + measurement.Phase);
    }

    internal static bool RequiresInteraction(string[] args)
    {
        var interactivePlan = args.ElementAtOrDefault(1) == "server-live-plan" && args.Contains("--await-delegated-review", StringComparer.Ordinal);
        if (args.Contains("--await-planning-clarification", StringComparer.Ordinal) && !interactivePlan)
            throw new ArgumentException("Waiting for planning answers requires a fresh server-live-plan with --await-delegated-review.");
        if (args.Contains("--await-scoped-revision", StringComparer.Ordinal) && !interactivePlan)
            throw new ArgumentException("Waiting for a scoped revision requires a fresh server-live-plan with --await-delegated-review.");
        return interactivePlan || args.ElementAtOrDefault(1) == "server-live-execute";
    }

    internal static async Task RunAsync(string[] args, BenchmarkCampaign campaign, KeyVaultBenchmarkModel model, string workspace)
    {
        var run = SchemaPortabilityCampaign.RequiredOption(args, "--run");
        var planning = args.ElementAtOrDefault(1) == "server-live-plan";
        var inspectionOnly = args.ElementAtOrDefault(1) == "server-live-inspect";
        var executionOnly = args.ElementAtOrDefault(1) == "server-live-execute";
        var revalidationOnly = args.ElementAtOrDefault(1) == "server-live-revalidate";
        var recheckApproval = args.Contains("--recheck-retained-approval", StringComparer.Ordinal);
        var previousForm = SchemaPortabilityCampaign.Option(args, "--after-finalized-read");
        var checkpoint = SchemaPortabilityCampaign.Option(args, "--resume-execution");
        var toolSource = SchemaPortabilityCampaign.Option(args, "--tool-build-source");
        long? checkpointRevision = null;
        if (checkpoint is not null)
        {
            if ((!executionOnly && !revalidationOnly) || previousForm is not null || recheckApproval || toolSource is not null ||
                args.Contains("--execution-total-tokens", StringComparer.Ordinal) || !Guid.TryParseExact(checkpoint, "N", out _) ||
                !long.TryParse(SchemaPortabilityCampaign.Option(args, "--expected-revision"), out var revision) || revision < 1)
                throw new ArgumentException("Resuming a saved execution requires its original form ID and current journal revision.");
            checkpointRevision = revision;
        }
        long? executionTokens = null;
        if (args.Contains("--execution-total-tokens", StringComparer.Ordinal))
        {
            if (previousForm is null || !long.TryParse(SchemaPortabilityCampaign.Option(args, "--execution-total-tokens"),
                System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var tokens) || tokens <= 0)
                throw new ArgumentException("A saved form token amendment requires a finalized predecessor and a positive token allowance.");
            executionTokens = tokens;
        }
        if ((previousForm is not null || toolSource is not null) &&
            ((!executionOnly && !revalidationOnly) || recheckApproval || !Guid.TryParseExact(previousForm, "N", out _) ||
             toolSource is not { Length: 40 } || !toolSource.All(char.IsAsciiHexDigit)))
            throw new ArgumentException("Another saved form invocation requires its finalized read-only execution ID and an exact tool build source.");
        var unsubmitted = SchemaPortabilityCampaign.Option(args, "--after-unsubmitted-form");
        if (unsubmitted is not null && ((!executionOnly && !revalidationOnly) || previousForm is not null || checkpoint is not null ||
            recheckApproval || toolSource is not null || unsubmitted.Length != 64 || !unsubmitted.All(char.IsAsciiHexDigit)))
            throw new ArgumentException("An unsubmitted form requires the exact saved artifact hash.");
        var draftRun = SchemaPortabilityCampaign.Option(args, "--after-finalized-local-draft");
        var draftSha = SchemaPortabilityCampaign.Option(args, "--draft-sha256");
        if ((draftRun is not null || draftSha is not null) && ((!executionOnly && !revalidationOnly) || previousForm is not null ||
            checkpoint is not null || unsubmitted is not null || recheckApproval || toolSource is not null ||
            !Guid.TryParseExact(draftRun, "N", out _) || draftSha is not { Length: 64 } || !draftSha.All(char.IsAsciiHexDigit)))
            throw new ArgumentException("A finalized local draft requires its workflow run ID and verified draft SHA-256.");
        previousForm ??= checkpoint ?? unsubmitted ?? draftRun;
        var resumeRevision = SchemaPortabilityCampaign.Option(args, "--resume-scoped-revision");
        var settledImport = args.Contains("--settled-import", StringComparer.Ordinal);
        var undispatched = SchemaPortabilityCampaign.Option(args, "--resume-undispatched-request");
        var interrupted = SchemaPortabilityCampaign.Option(args, "--resume-interrupted-generation");
        if (interrupted is not null && (undispatched is not null || settledImport))
            throw new ArgumentException("Select one planning recovery operation.");
        var sourceFile = SchemaPortabilityCampaign.Option(args, "--accepted-plan-source");
        if (sourceFile is not null && (!planning || resumeRevision is not null))
            throw new ArgumentException("An accepted plan source applies only to a fresh planning run.");
        var restorePath = SchemaPortabilityCampaign.Option(args, "--verify-restored-slot");
        var verifyBaseline = SchemaPortabilityCampaign.Option(args, "--verify-scoped-baseline");
        if ((settledImport || undispatched is not null || interrupted is not null) && (resumeRevision is null || verifyBaseline is null) ||
            settledImport && undispatched is not null)
            throw new ArgumentException("Resuming a settled imported owner requires its exact revision and accepted plan hash.");
        if (restorePath is not null && resumeRevision is null)
            throw new ArgumentException("Verifying a restored slot requires an exact scoped resumption.");
        if (verifyBaseline is not null && (resumeRevision is null || restorePath is not null))
            throw new ArgumentException("Verifying an accepted baseline requires an exact scoped resumption without slot restoration.");
        if (resumeRevision is not null && (!planning || !args.Contains("--await-scoped-revision", StringComparer.Ordinal) ||
            SchemaPortabilityCampaign.Option(args, "--case") is not ("amazon" or "code" or "deckcraft")))
            throw new ArgumentException("Scoped resumption requires interactive business planning with --await-scoped-revision.");
        if (recheckApproval && !executionOnly) throw new ArgumentException("Approval rechecking requires server-live-execute.");
        var retained = inspectionOnly || executionOnly || revalidationOnly;
        var mcpReadiness = args.ElementAtOrDefault(1) == "server-live-mcp-readiness";
        var observedWorkbook = args.ElementAtOrDefault(1) == "server-live-probe" && args.Contains("--probe-observed-workbook", StringComparer.Ordinal);
        var delegatedScenario = planning && SchemaPortabilityCampaign.Option(args, "--case") is "amazon" or "code" or "deckcraft"
            ? SchemaPortabilityCampaign.Option(args, "--case") : null;
        var workflowOutput = SchemaPortabilityCampaign.Option(args, "--workflow-output-tokens");
        int? workflowOutputLimit = null;
        if (args.Contains("--workflow-output-tokens", StringComparer.Ordinal))
        {
            if (delegatedScenario is null || !int.TryParse(workflowOutput, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var tokens) || tokens is < 1 or > 32768)
                throw new ArgumentException("A fresh business workflow output allowance must be between 1 and 32768 tokens.");
            workflowOutputLimit = tokens;
        }
        var adaptiveRequested = args.Contains("--adaptive-mcp-tools", StringComparer.Ordinal);
        if (adaptiveRequested && delegatedScenario is null)
            throw new ArgumentException("Select the adaptive tool profile only for a fresh Amazon or Review plan.");
        var amazonQuery = SchemaPortabilityCampaign.Option(args, "--amazon-query");
        if (amazonQuery is not null && (delegatedScenario != "amazon" || string.IsNullOrWhiteSpace(amazonQuery)))
            throw new ArgumentException("Supply a nonempty --amazon-query for a fresh Amazon plan. Retained runs use their captured inputs.");
        var localReview = args.Contains("--local-review", StringComparer.Ordinal);
        if (localReview && delegatedScenario != "code") throw new ArgumentException("Local review requires a fresh code scenario.");
        var discoveryScenario = localReview ? LocalReviewQualification.Scenario : delegatedScenario == "code" ? PublishedReviewQualification.Scenario : delegatedScenario;
        var browserObservationPolicy = AmazonObservedRedirectPolicy.Capture(args, delegatedScenario ?? "");
        var sdkChatToolsReasoningEffort = SchemaPortabilityCampaign.Option(args, "--sdk-chat-tools-reasoning");
        KeyVaultBenchmarkModel.ValidateSdkChatToolsReasoningEffort(sdkChatToolsReasoningEffort);
        if (sdkChatToolsReasoningEffort is not null && (retained || delegatedScenario != "code"))
            throw new ArgumentException("SDK tool reasoning can be captured only for a fresh Code plan; retained runs use their original capture.");
        var sdkWireApi = SchemaPortabilityCampaign.Option(args, "--sdk-wire-api");
        CampaignInferenceProxy.ValidateWireApi(sdkWireApi);
        if ((sdkWireApi is not null && (retained || delegatedScenario != "code")) || (sdkWireApi == "responses" && sdkChatToolsReasoningEffort is not null))
            throw new ArgumentException("Capture the SDK wire API only on a fresh Code plan; Responses uses the existing medium reasoning setting.");
        var fundingScope = await campaign.FreshAllocationAsync(CancellationToken.None);
        if (run.Length > 70 || !run.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) throw new ArgumentException("Invalid fresh run identity.");
        var previous = !retained ? await campaign.LoadAsync("planning-evaluation-runs", run) : null;
        if (localReview && previous is null && resumeRevision is null && sdkWireApi != "responses" &&
            !(model.McpServers.GetValueOrDefault(BenchmarkCampaign.SdkServer)?.EnvironmentVariables?.Any(pair =>
                pair.Key.Equals(BenchmarkCampaign.SdkTransportKey, StringComparison.OrdinalIgnoreCase) && pair.Value == BenchmarkCampaign.SdkStructuredTransport) ?? false))
        {
            sdkChatToolsReasoningEffort = await model.FreshReviewChatToolsEffortAsync(sdkChatToolsReasoningEffort, CancellationToken.None);
        }
        else if (localReview && previous is not null)
            sdkChatToolsReasoningEffort ??= previous["sdk_chat_tools_reasoning_effort"]?.GetValue<string>();
        var resumeAnswer = previous?["session"]?["status"]?.ToString() == PlanningStatus.Clarification &&
            resumeRevision is not null && args.Contains("--await-planning-clarification", StringComparer.Ordinal);
        if (resumeAnswer && (verifyBaseline is not null || restorePath is not null || settledImport || undispatched is not null))
            throw new PlanningConflictException("An unanswered clarification resumes on the original production sources with its captured state.");
        var pendingOwner = undispatched is null && interrupted is null ? null :
            previous?["session"]?.Deserialize(PlanningJsonContext.Default.PlanningSession)
            ?? throw new PlanningConflictException("The interrupted run has no saved observation.");
        if (interrupted is not null) RequireInterruptedOwner(previous!, pendingOwner!, resumeRevision!, interrupted);
        else if (pendingOwner is not null) RequireUndispatchedOwner(previous!, pendingOwner, resumeRevision!, undispatched!);
        if (!retained && !mcpReadiness && (pendingOwner is null ? await campaign.HasUncertainRequestAsync(CancellationToken.None)
            : interrupted is null ? await campaign.HasOtherUncertainRequestAsync(pendingOwner, CancellationToken.None)
            : await campaign.HasOtherInterruptedRequestAsync(pendingOwner, CancellationToken.None)))
            throw BenchmarkCampaign.AdmissionFailure("campaign_uncertain_request_requires_recovery");
        if (planning || recheckApproval || previousForm is not null || !retained && !mcpReadiness) model.RetainedExternalReservationsEur = decimal.Parse(
            SchemaPortabilityCampaign.RequiredOption(args, "--retained-external-reservations-eur"), System.Globalization.CultureInfo.InvariantCulture);

        var financialForecastMode = SchemaPortabilityCampaign.Option(args, "--financial-forecast-mode") ?? "strict";
        if (financialForecastMode is not ("strict" or "experimental_warning")) throw new ArgumentException("Invalid financial forecast mode.");
        model.AdvisoryFinancialForecasts = financialForecastMode == "experimental_warning";
        if (!retained && (previous is null) != (resumeRevision is null))
            throw new PlanningConflictException("A fresh run needs an unused identity. Scoped resumption needs the original stopped run.");
        var planningAllowance = fundingScope?["current_authorized_ceiling_eur"]?.GetValue<decimal>();
        JsonObject? planningEnvelope = null;
        if (SchemaPortabilityCampaign.Option(args, "--planning-envelope") is { } envelopeFile)
        {
            if (!planning || planningAllowance is null) throw new ArgumentException("A planning envelope requires a funded fresh Server plan.");
            planningEnvelope = JsonNode.Parse(await File.ReadAllTextAsync(envelopeFile))!.AsObject();
            var limits = PlanningBudgetOptions.Parse(planningEnvelope);
            if (limits is not { MaxCalls: >= 1 and <= 1000, MaxTotalTokens: > 0, MaxElapsed: not null, MaxEstimatedCost.Currency: "EUR" } ||
                planningEnvelope["execution_verification_reserve_eur"]?.GetValue<decimal>() is not > 0)
                throw new ArgumentException("The planning envelope requires calls, tokens, elapsed time, EUR cost and a positive execution/verification reserve.");
        }
        var diagnosticEnvelope = UsesDiagnosticEnvelope(planningEnvelope, previous);
        if (planning || recheckApproval || previousForm is not null || diagnosticEnvelope)
            await campaign.RequireRetainedApplicationHoldsAsync(model.RetainedExternalReservationsEur, CancellationToken.None,
                requireComplete: diagnosticEnvelope || model.AdvisoryFinancialForecasts, activeState: pendingOwner, activeRequest: pendingOwner?.PendingCall?.Request);
        if (planning && planningAllowance is { } ceiling)
        {
            var accounting = await BenchmarkHttpJournal.AccountingAsync(campaign, ct: CancellationToken.None);
            var exposure = LLMUsageBudgetScope.SumCostConservatively(accounting["cost_upper_bound_eur"]!.GetValue<decimal>(), model.RetainedExternalReservationsEur);
            planningAllowance = LLMUsageBudgetScope.AvailableCostAllowance(ceiling, exposure);
            if (planningEnvelope is not null)
            {
                model.ExecutionVerificationReserveEur = ExecutionReserve(planningEnvelope, planningAllowance.Value);
                planningAllowance = LLMUsageBudgetScope.AvailableCostAllowance(planningAllowance.Value, model.ExecutionVerificationReserveEur);
                if (!diagnosticEnvelope)
                    planningAllowance = Math.Min(PlanningBudgetOptions.Parse(planningEnvelope)!.MaxEstimatedCost!.Amount, planningAllowance.Value);
            }
            if (planningAllowance == 0)
            {
                Console.Error.WriteLine("Warning: the campaign has no remaining funds for a fresh Server reservation.");
                Console.WriteLine(new JsonObject { ["run"] = run, ["status"] = "budget_blocked", ["passed"] = false,
                    ["campaign_ceiling_eur"] = ceiling, ["campaign_exposure_eur"] = exposure, ["available_eur"] = 0,
                    ["session_created"] = false, ["provider_attempts"] = 0 }.ToJsonString());
                return;
            }
        }
        var root = Directory.GetCurrentDirectory();
        var stateRoot = Path.Combine(workspace, ".GnOuGo", "data", "live-server", run); Directory.CreateDirectory(stateRoot);
        var retainedReport = executionOnly || previousForm is not null ? await campaign.LoadAsync("planning-evaluation-runs", run) : null;
        var scopedToolRoot = (unsubmitted is null && draftRun is null ? previous : retainedReport)?["working_directory"]?.GetValue<string>();
        var freshOutcome = delegatedScenario is not null || retainedReport?["qualification_profile"]?.ToString() == LiveWorkflowEvaluation.QualificationProfile;
        var business = freshOutcome ? new ServerBusinessExecution() : null;
        var diagnosticExecution = business is not null && executionTokens is null &&
            (diagnosticEnvelope || (retainedReport ?? previous)?["planning_envelope_mode"]?.GetValue<string>() == DiagnosticEnvelopeMode);
        var localKindCleanup = delegatedScenario == "code" && !localReview || retainedReport?["kind_cleanup_profile"]?.ToString() == SlimFaasReviewProfile.CleanupProfile;
        if (retainedReport is not null && business is not null)
        {
            localReview = retainedReport["oracle_version"]?.ToString() == LocalReviewQualification.Version;
            discoveryScenario = localReview ? LocalReviewQualification.Scenario : retainedReport["scenario"]?.ToString() == "code" ? PublishedReviewQualification.Scenario : retainedReport["scenario"]?.ToString();
            browserObservationPolicy = retainedReport["browser_observation_policy"]?.ToString();
        }
        var deliverFiles = (retainedReport ?? previous) is { } capturedDelivery ? ServerFileDelivery.Required(capturedDelivery)
            : discoveryScenario == "deckcraft" || discoveryScenario == "amazon" && browserObservationPolicy == AmazonFirstProductsPolicy.Id;
        if (discoveryScenario == "deckcraft" && previous is null && retainedReport is null && draftRun is null &&
            Path.Exists(Path.Combine(workspace, "workflows", campaign.Id, run)))
            throw new PlanningConflictException("Fresh qualification needs a new run-owned directory.");
        var stagedInputReleased = retainedReport?["verified_publication"]?.GetValue<bool>() == true &&
            retainedReport["events"] is JsonArray priorEvents && DeckCraftQualification.ReleasedStagedInput(priorEvents);
        var deckcraftRoot = discoveryScenario != "deckcraft" ? null : draftRun is null && !stagedInputReleased
            ? DeckCraftQualification.PrepareDirectory(workspace, campaign.Id, run, requireExisting: previous is not null || retainedReport is not null)
            : DeckCraftQualification.ExistingDirectory(workspace, campaign.Id, run);
        var capturedAdaptive = retainedReport?["adaptive_runner_profile"]?.ToString();
        var adaptive = localReview || deckcraftRoot is not null || adaptiveRequested || capturedAdaptive is not null
            ? new AdaptiveLiveProfile(discoveryScenario!, capturedAdaptive) : null;
        if (business is not null) business.Adaptive = adaptive;
        if (business is not null && discoveryScenario is PublishedReviewQualification.Scenario or LocalReviewQualification.Scenario)
            business.Target = await PublishedReviewQualification.CaptureAsync(
                retainedReport?["inputs"]?["pullRequestUrl"]?.GetValue<string>() ?? SchemaPortabilityCampaign.Option(args, "--review-url") ?? LiveWorkflowEvaluation.ReviewUrl,
                retainedReport?["oracle_version"]?.GetValue<string>() ?? (localReview ? LocalReviewQualification.Version : PublishedReviewQualification.LocalKindVersion), CancellationToken.None);
        var hostArgs = new[]
        {
            "--DevMode:Enabled=true", "--ApplicationLlmBudget:Mode=limited",
            "--TypedWorkflowPlanning:DiagnosticEnabled=true", "--TypedWorkflowPlanning:DefaultThresholdMode=diagnostic",
            "--TypedWorkflowPlanning:DiagnosticModelMaximum=false", "--TypedWorkflowPlanning:OpenLocalOperatorBrowser=false",
            "--TypedWorkflowPlanning:BackgroundProcessingEnabled=" + planning.ToString(), "--OpenTelemetry:Enabled=true", "--OpenTelemetry:TenantId=benchmark",
            "--OtlpCollector:Enabled=false", "--Logging:LogLevel:Default=Warning",
            "--KeyVault:DatabasePath=" + KeyVaultBenchmarkModel.WorkspaceDatabasePath(workspace, null, KeyVaultDatabasePathResolver.DefaultRelativePath),
            "--Agent:DatabasePath=" + (business is null ? KeyVaultBenchmarkModel.WorkspaceDatabasePath(workspace, null, ".GnOuGo/data/gnougo-agent.db") : Path.Combine(stateRoot, "agents.db")),
            "--Database:Path=" + Path.Combine(stateRoot, "telemetry.db"),
            "--TypedWorkflowPlanning:DatabasePath=" + Path.Combine(stateRoot, "planning.db"),
            "--DocsIngestorMcp:DatabasePath=" + Path.Combine(stateRoot, "docs.db"),
            "--DocsIngestorMcp:VectorDatabasePath=" + Path.Combine(stateRoot, "vectors.sqlite"),
            "--DocsIngestorMcp:OriginalsDirectory=" + Path.Combine(stateRoot, "originals")
        };
        if (SchemaPortabilityCampaign.Option(args, "--server-repair-limit") is { } repairLimit)
        {
            if (!planning || !int.TryParse(repairLimit, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var limit) || limit is < 0 or > 10)
                throw new ArgumentException("Use a repair limit from zero to ten on a fresh Server plan.");
            hostArgs = [.. hostArgs, "--TypedWorkflowPlanning:DiagnosticBoundRepairs=true",
                $"--TypedWorkflowPlanning:MaxReplanAttempts={limit}", $"--TypedWorkflowPlanning:LargeMaxReplanAttempts={limit}"];
        }
        if (business?.Target is not null)
            hostArgs = hostArgs.Append("--Flow:Execution:FinalizationTimeoutSeconds=270").ToArray();
        if (executionTokens is { } tokenLimit)
            hostArgs = [.. hostArgs, "--Flow:Execution:LlmBudget:MaxTotalTokens=" + tokenLimit.ToString(System.Globalization.CultureInfo.InvariantCulture)];
        if (planningEnvelope is not null)
        {
            var limits = PlanningBudgetOptions.Parse(planningEnvelope)!;
            hostArgs = [.. hostArgs,
                $"--TypedWorkflowPlanning:MaxModelCalls={limits.MaxCalls}", $"--TypedWorkflowPlanning:LargeMaxModelCalls={limits.MaxCalls}",
                $"--TypedWorkflowPlanning:MaxTotalTokens={limits.MaxTotalTokens}", $"--TypedWorkflowPlanning:MaxActiveMilliseconds={(long)limits.MaxElapsed!.Value.TotalMilliseconds}"];
            hostArgs = diagnosticEnvelope
                ? [.. hostArgs,
                    FormattableString.Invariant($"--TypedWorkflowPlanning:DiagnosticPlanningCostTargetEur={limits.MaxEstimatedCost!.Amount:G29}"),
                    FormattableString.Invariant($"--TypedWorkflowPlanning:DiagnosticExecutionReserveEur={model.ExecutionVerificationReserveEur:G29}")]
                : [.. hostArgs, "--TypedWorkflowPlanning:EnforceSessionLimits=true"];
        }
        if (planningAllowance is { } amount)
            hostArgs = hostArgs.Concat(new[] { "--WorkflowPlanningBudget:Currency=EUR",
                "--WorkflowPlanningBudget:Amount=" + amount.ToString("G29", System.Globalization.CultureInfo.InvariantCulture) }).ToArray();
        hostArgs = hostArgs.Append("--ApplicationLlmBudget:FinancialForecastMode=" + financialForecastMode).ToArray();
        var phaseFile = SchemaPortabilityCampaign.Option(args, "--server-phase-policy");
        var transportFile = SchemaPortabilityCampaign.Option(args, "--server-transport-policy");
        int? attemptTimeoutLimitMilliseconds = null;
        PlanningTransportPolicy? selectedTransport = null;
        if (transportFile is not null)
        {
            var transport = JsonSerializer.Deserialize(await File.ReadAllTextAsync(transportFile), PlanningJsonContext.Default.PlanningTransportPolicy)
                ?? throw new ArgumentException("Missing transport policy.");
            PlanningTransportPolicies.Validate(transport);
            selectedTransport = transport;
            attemptTimeoutLimitMilliseconds = transport.AttemptTimeoutMilliseconds;
            hostArgs = hostArgs.Concat(new[] {
                $"--TypedWorkflowPlanning:TransportPolicy:Version={transport.Version}",
                $"--TypedWorkflowPlanning:TransportPolicy:MaxAttempts={transport.MaxAttempts}",
                $"--TypedWorkflowPlanning:TransportPolicy:MaxUncertainRetries={transport.MaxUncertainRetries}",
                $"--TypedWorkflowPlanning:TransportPolicy:AttemptTimeoutMilliseconds={transport.AttemptTimeoutMilliseconds}",
                $"--TypedWorkflowPlanning:TransportPolicy:BaseDelayMilliseconds={transport.BaseDelayMilliseconds}",
                $"--TypedWorkflowPlanning:TransportPolicy:MaxDelayMilliseconds={transport.MaxDelayMilliseconds}",
                $"--TypedWorkflowPlanning:TransportPolicy:MaxTotalDelayMilliseconds={transport.MaxTotalDelayMilliseconds}" }).ToArray();
            if (transport.MaxStructuralWhitespaceRegenerations is { } regenerations)
                hostArgs = hostArgs.Append($"--TypedWorkflowPlanning:TransportPolicy:MaxStructuralWhitespaceRegenerations={regenerations}").ToArray();
            if (transport.IndependentGenerationMaxElapsedMilliseconds is { } total)
                hostArgs = hostArgs.Append($"--TypedWorkflowPlanning:TransportPolicy:IndependentGenerationMaxElapsedMilliseconds={total}").ToArray();
        }
        if (phaseFile is not null)
        {
            var phases = JsonSerializer.Deserialize(await File.ReadAllTextAsync(phaseFile), PlanningJsonContext.Default.PlanningConstructionPhasePolicy)
                ?? throw new ArgumentException("Missing phase policy.");
            PlanningConstructionPhasePolicies.Validate(phases);
            hostArgs = hostArgs.Concat(new[] { ("Navigation", phases.Navigation), ("Draft", phases.Draft), ("Review", phases.Review) }.SelectMany(pair => new[] {
                $"--TypedWorkflowPlanning:PhasePolicy:{pair.Item1}:TargetInputTokens={pair.Item2.TargetInputTokens}",
                $"--TypedWorkflowPlanning:PhasePolicy:{pair.Item1}:MaxInputTokens={pair.Item2.MaxInputTokens}",
                $"--TypedWorkflowPlanning:PhasePolicy:{pair.Item1}:OutputTokens={pair.Item2.OutputTokens}",
                $"--TypedWorkflowPlanning:PhasePolicy:{pair.Item1}:Reasoning={pair.Item2.Reasoning}" })).ToArray();
        }
        var stall = new QualificationCancellation(run);
        await using var app = GnOuGoAgentWebHost.BuildForRunIndex(hostArgs, "http://127.0.0.1:0", Path.Combine(root, "src/GnOuGo.Agent.Server"),
            services => {
                if (planning) services.AddSingleton<IPlanningCancellationPolicy>(stall);
                services.AddSingleton<IPlanningDiscoveryRecoveryGuard>(new RetainedDiscoveryGuard(campaign));
                if (diagnosticExecution)
                    services.AddSingleton<ILLMUsageBudgetScopeFactory>(sp => new ConfiguredExecutionBudgetFactory(
                        ConfiguredExecutionBudgetFactory.Read(sp.GetRequiredService<IConfiguration>()),
                        sp.GetRequiredService<IExchangeRateProvider>(), diagnosticTargets: true));
                if (!planning && business is null && !observedWorkbook) return;
                if (business is not null) services.AddSingleton<IPlanningApprovalReviewProvider>(business);
                services.AddSingleton<SecureWorkflowRuntimeFactory>(sp =>
                {
                    IMcpClientFactory? discovery = null;
                    if (observedWorkbook)
                        discovery = new ConfiguredMcpClientFactory(LiveWorkflowEvaluation.Configuration(model.McpServers, "observed_workbook", null, "Release"),
                            defaultLlmProvider: model.Provider, defaultLlmModel: model.Model);
                    if (discoveryScenario is not null)
                    {
                        var configurations = LiveWorkflowEvaluation.Configuration(model.McpServers, discoveryScenario!, null, "Release", scopedToolRoot, browserObservationPolicy, adaptive is not null, deckcraftRoot, deliverFiles);
                        var policyHash = DelegatedDiscoveryPolicyHash();
                        discovery = new DelegatedPlanningDiscovery(new ConfiguredMcpClientFactory(configurations, defaultLlmProvider: model.Provider, defaultLlmModel: model.Model), discoveryScenario!, policyHash,
                            async ct =>
                            {
                                // Resolve after Server has bound its mounted HTTP listener. Never
                                // convert the host's Agent MCP into a standalone stdio process.
                                var current = await sp.GetRequiredService<LlmDefaultsResolver>().ResolveAsync(ct);
                                var agent = current.McpServers["GnOuGo.Agent.Mcp"];
                                return new ConfiguredMcpClientFactory(new Dictionary<string, McpServerOptions> { ["GnOuGo.Agent.Mcp"] = agent });
                            }, business is null ? null : business.AllowsAgentCall, localKindCleanup, adaptive is not null, adaptive?.ProfileVersion);
                    }
                    var planningClient = new CampaignClient(model, sp.GetRequiredService<IPlanningSessionStore>(),
                        sp.GetRequiredService<LlmTraceCapture>(), sp.GetRequiredService<LLMRuntimeOptionsStore>());
                    if (business is not null)
                    {
                        business.Discovery = (DelegatedPlanningDiscovery)discovery!;
                        business.PlanningModel = planningClient;
                    }
                    return new(sp.GetRequiredService<LLMRuntimeOptionsStore>(),
                        sp.GetRequiredService<IKeyVaultRuntimeConfigStore>(), sp.GetRequiredService<ILoggerFactory>(),
                        llmClientOverride: (ILLMClient?)business ?? planningClient,
                        mcpClientFactoryOverride: (IMcpClientFactory?)business ?? discovery, llmCapabilityResolver: model, defaults: sp.GetRequiredService<LlmDefaultsResolver>(), copilotRunners: adaptive?.Runners, copilotTools: adaptive?.Bindings, agentConfiguration: sp.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(),
                        codeRunner: localReview ? business!.ConfigureReviewRunner(sp.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>(), model.Provider, model.Model) : null);
                });
            });
        var awaitScopedRevision = args.Contains("--await-scoped-revision", StringComparer.Ordinal);
        using var revisionGate = new SemaphoreSlim(1);
        PathString closedCommandPath = default;
        if (awaitScopedRevision)
            app.Use(async (context, next) =>
            {
                var path = context.Request.Path;
                if (!HttpMethods.IsPost(context.Request.Method) || !path.StartsWithSegments("/api/planning") ||
                    path.Value?.TrimEnd('/').EndsWith("/commands", StringComparison.OrdinalIgnoreCase) != true)
                {
                    await next(context);
                    return;
                }
                await revisionGate.WaitAsync(context.RequestAborted);
                try
                {
                    if (closedCommandPath.HasValue && path.Value.TrimEnd('/').Equals(closedCommandPath.Value, StringComparison.OrdinalIgnoreCase))
                        context.Response.StatusCode = StatusCodes.Status409Conflict;
                    else await next(context);
                }
                finally { revisionGate.Release(); }
            });
        if (!planning && business is null)
            app.Use(async (context, next) =>
            {
                var safeProbe = !retained && !mcpReadiness && context.Request.Path == "/api/planning/live-provider-probe";
                if (context.Request.Path.StartsWithSegments("/api/planning") && !safeProbe &&
                    !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
                { context.Response.StatusCode = 403; return; }
                await next(context);
            });
        if (business is not null && !retained && model.PersistedModelOverrides is { Count: > 0 } overrides)
        {
            await using var scope = app.Services.CreateAsyncScope();
            var isolatedUser = scope.ServiceProvider.GetRequiredService<IUserConfigRepository>();
            await isolatedUser.SetAsync(new(null, null, null, ModelOverrides: overrides));
        }
        var options = await app.Services.GetRequiredService<LlmDefaultsResolver>().ResolveAsync();
        if (options.DefaultProvider != model.Provider || options.DefaultModel != model.Model ||
            options.ResolveProvider(model.Provider)!.Url != model.CampaignConfiguration()["endpoint"]!.ToString() ||
            !JsonNode.DeepEquals(JsonSerializer.SerializeToNode(options.ResolveProvider(model.Provider)!.RequestPolicy), model.CampaignConfiguration()["request_policy"]))
            throw new PlanningConflictException("Server and campaign effective provider/model/endpoint/request settings differ; no inference started.");
        var report = new JsonObject { ["source"] = SchemaPortabilityCampaign.Git("rev-parse", "HEAD"), ["run"] = run,
            ["campaign"] = campaign.Id, ["campaign_configuration"] = campaign.ConfigurationId,
            ["provider"] = options.DefaultProvider, ["model"] = options.DefaultModel, ["host"] = "GnOuGo.Agent.Server",
            ["budget_mode"] = "limited", ["financial_forecast_mode"] = financialForecastMode, ["retained_external_reservations_eur"] = model.RetainedExternalReservationsEur, ["started_utc"] = DateTimeOffset.UtcNow, ["phase"] = planning ? "server_planning" : "provider_probe",
            ["working_directory"] = root, ["launch_arguments"] = SafeLaunchArguments(),
            ["loaded_assemblies"] = new JsonObject { ["entry"] = AssemblyEvidence(System.Reflection.Assembly.GetEntryAssembly()!),
                ["server"] = AssemblyEvidence(typeof(GnOuGoAgentWebHost).Assembly) },
            ["configuration_sources"] = model.ConfigurationSources.DeepClone(),
            ["server_model_source"] = app.Services.GetRequiredService<LLMRuntimeOptionsStore>().DefaultModelSource };
        if (business is not null)
        {
            var executionBudget = app.Services.GetRequiredService<ILLMUsageBudgetScopeFactory>().CreateScope();
            report["effective_execution_budget"] = new JsonObject
            {
                ["origin"] = executionBudget?.PolicyOrigin,
                ["operational_limits"] = diagnosticExecution ? "advisory" : "enforced_when_configured",
                ["limits"] = JsonSerializer.SerializeToNode(executionBudget?.Limits, WorkflowRunJsonContext.Default.LLMUsageBudgetLimits),
                ["agent_run_budget"] = "approved_stage_resource_contract_enforced"
            };
        }
        if (business?.Target is { } target)
        {
            report["target_head"] = target.Head;
            report["target_base"] = target.Base;
            if (retainedReport is not null && (retainedReport["target_head"]?.ToString() != target.Head || retainedReport["target_base"]?.ToString() != target.Base))
                throw new PlanningConflictException("The retained review target has changed.");
        }
        if (workflowOutputLimit is not null) report["workflow_model_output_limit"] = workflowOutputLimit.Value;
        if (planningEnvelope is not null)
        {
            report["planning_envelope"] = planningEnvelope.DeepClone();
            report["effective_planning_allowance_eur"] = planningAllowance;
            report["effective_execution_verification_reserve_eur"] = model.ExecutionVerificationReserveEur;
            report["planning_envelope_mode"] = diagnosticEnvelope ? DiagnosticEnvelopeMode : "retained_capture";
        }
        if (sdkChatToolsReasoningEffort is not null) report["sdk_chat_tools_reasoning_effort"] = sdkChatToolsReasoningEffort;
        if (sdkWireApi is not null) report["sdk_wire_api"] = sdkWireApi;
        if (fundingScope is not null) report["funding_scope"] = fundingScope.DeepClone();
        if (browserObservationPolicy is not null)
        {
            report["browser_observation_policy"] = browserObservationPolicy;
            report["browser_scope_approval"] = AmazonObservedRedirectPolicy.ApprovalFor(browserObservationPolicy);
        }
        if (phaseFile is not null) report["phase_policy_sha256"] = PlanningGraphCompiler.Fingerprint(await File.ReadAllTextAsync(phaseFile));
        if (delegatedScenario is not null) report["planning_discovery_authority"] = "existing_delegated_tool_allowlist_v1";
        if (!retained && previous is null) await campaign.SaveAsync("planning-evaluation-runs", run, report);
        var invoked = 0;
        if (!planning && !retained && !mcpReadiness) app.MapPost("/api/planning/live-provider-probe", async (HttpContext context, LocalOperatorAccess access, IAntiforgery antiforgery, LlmTraceCapture capture) =>
        {
            if (!await access.CanInspectAsync()) return Results.Forbid();
            await antiforgery.ValidateRequestAsync(context);
            if (Interlocked.CompareExchange(ref invoked, 1, 0) != 0) return Results.Conflict("A fresh independent run is required; this probe cannot replay.");
            if (observedWorkbook)
            {
                if (args.Any(a => a.StartsWith("--probe-", StringComparison.Ordinal) && a != "--probe-observed-workbook"))
                    throw new ArgumentException("The observed-workbook diagnostic has its own bounded request.");
                report["phase"] = "observed_workbook";
                report["passed"] = false;
                await campaign.SaveAsync("planning-evaluation-runs", run, report);
                try
                {
                    await using var runtime = await app.Services.GetRequiredService<SecureWorkflowRuntimeFactory>().CreateAsync(context.RequestAborted);
                    await LiveExecutionReadiness.VerifyAsync(runtime.McpClientFactory, workspace, async (page, ct) =>
                    {
                        var request = ObservedWorkbookRequest(model.Provider, model.Model, run, page);
                        report["request_id"] = request.ClientRequestId;
                        report["browser_observation_sha256"] = PlanningGraphCompiler.Fingerprint(page.ToJsonString());
                        await campaign.SaveAsync("planning-evaluation-runs", run, report, ct);
                        var response = await capture.CallAsync(request, options, (r, token) =>
                            model.CallExecutionAsync(r, token, Math.Min(270000, attemptTimeoutLimitMilliseconds ?? 270000)), ct);
                        var result = response.Json ?? (response.Text is null ? null : JsonNode.Parse(response.Text));
                        if (response.CompletionStatus is not null || PlanningContractValidation.ValidateInstance(result, request.StructuredOutputSchema!).Count != 0)
                            throw new InvalidOperationException("The model must return a complete structured page observation.");
                        report["usage"] = response.Usage?.DeepClone();
                        return result!["value"]!.GetValue<string>();
                    }, context.RequestAborted, report);
                    report["passed"] = true;
                }
                catch (Exception error)
                {
                    report["exception_type"] = error.GetType().Name;
                    report["diagnostic"] = app.Services.GetRequiredService<LlmTraceContentStore>().Redact(error.Message);
                }
                if (report["request_id"]?.ToString() is { } issued)
                {
                    report["effective_http"] = ProbeHttpEvidence(await campaign.LoadAsync(BenchmarkHttpJournal.Collection, issued));
                    report["durable_receipt"] = await campaign.LoadAsync("planning-evaluation-receipts", issued) is not null;
                    report["passed"] = report["passed"]!.GetValue<bool>() && report["durable_receipt"]!.GetValue<bool>();
                }
                report["finished_utc"] = DateTimeOffset.UtcNow;
                await campaign.SaveAsync("planning-evaluation-runs", run, report);
                return Results.Json(report);
            }
            var nonce = Guid.NewGuid().ToString("N");
            var sourceRequest = SchemaPortabilityCampaign.Option(args, "--probe-source-request");
            var original = sourceRequest is null ? null :
                (await campaign.LoadAsync("planning-evaluation-requests", sourceRequest, context.RequestAborted))?.Deserialize(PlanningJsonContext.Default.LLMRequest)
                ?? throw new ArgumentException("The exact owned source request is unavailable.");
            var request = IndependentProbe(original, model.Provider, model.Model, run, nonce,
                SchemaPortabilityCampaign.Option(args, "--probe-reasoning"),
                SchemaPortabilityCampaign.Option(args, "--probe-output-tokens") is { } allocation
                    ? int.Parse(allocation, System.Globalization.CultureInfo.InvariantCulture) : original?.MaxTokens ?? 1024,
                SchemaPortabilityCampaign.Option(args, "--probe-structured-strict") is { } strict ? bool.Parse(strict) : null);
            if (SchemaPortabilityCampaign.Option(args, "--probe-contract-file") is { } contractFile)
            {
                if (original is null || args.Any(a => a.StartsWith("--probe-", StringComparison.Ordinal) &&
                    a is not ("--probe-source-request" or "--probe-contract-file")))
                    throw new ArgumentException("A reduced contract comparison requires an owned source request and unchanged model settings.");
                var fixture = JsonNode.Parse(await File.ReadAllTextAsync(contractFile, context.RequestAborted))!.AsObject();
                request.Prompt = fixture["prompt"]!.GetValue<string>();
                request.StructuredOutputSchema = fixture["schema"]!.DeepClone().AsObject();
                if (PlanningContractValidation.ValidateSchema(request.StructuredOutputSchema.AsObject(), strict: true).Count > 0)
                    throw new ArgumentException("The reduced probe schema is invalid.");
                request.ClientRequestId = null;
                request.ClientRequestId = run + ":probe:" + nonce + ":" + PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
            }
            if (SchemaPortabilityCampaign.Option(args, "--probe-prompt-amendment") is { } amendmentFile)
            {
                if (original is null || args.Any(a => a.StartsWith("--probe-", StringComparison.Ordinal) &&
                    a is not ("--probe-source-request" or "--probe-prompt-amendment")))
                    throw new ArgumentException("A prompt-evidence experiment requires an exact source and no other probe override.");
                var amendment = JsonNode.Parse(await File.ReadAllTextAsync(amendmentFile, context.RequestAborted)) as JsonObject
                    ?? throw new ArgumentException("A prompt-evidence amendment object is required.");
                report["prompt_evidence_amendment"] = AmendProbePrompt(request, run, nonce, amendment);
            }
            if (args.Contains("--probe-share-schema-evidence", StringComparer.Ordinal))
            {
                var before = request.Prompt;
                request.Prompt = PlanningPromptPresentation.ShareDuplicateContractSchemas(before);
                request.ClientRequestId = null;
                request.ClientRequestId = run + ":probe:" + nonce + ":" + PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
                report["schema_evidence_compaction"] = new JsonObject { ["original_prompt_bytes"] = System.Text.Encoding.UTF8.GetByteCount(before),
                    ["compacted_prompt_bytes"] = System.Text.Encoding.UTF8.GetByteCount(request.Prompt), ["response_schema_unchanged"] = true };
            }
            if (args.Contains("--probe-present-response-schema", StringComparer.Ordinal))
            {
                PresentProbeResponseSchema(request, run, nonce);
                report["response_schema_presented_in_prompt"] = true;
            }
            if (args.Contains("--probe-intent-declaration-fields", StringComparer.Ordinal))
            {
                if (args.Contains("--probe-present-response-schema", StringComparer.Ordinal))
                    throw new ArgumentException("Choose one presentation factor for this probe.");
                PresentProbeIntentDeclarationFields(request, run, nonce);
                report["intent_declaration_fields_presented_in_prompt"] = true;
            }
            if (args.Contains("--probe-business-dependency-fields", StringComparer.Ordinal))
            {
                if (args.Contains("--probe-present-response-schema", StringComparer.Ordinal) || args.Contains("--probe-intent-declaration-fields", StringComparer.Ordinal))
                    throw new ArgumentException("Choose one presentation factor for this probe.");
                PresentProbeBusinessDependencyFields(request, run, nonce);
                report["business_dependency_fields_presented_in_prompt"] = true;
            }
            if (args.Contains("--probe-discovery-response-fields", StringComparer.Ordinal))
            {
                if (args.Contains("--probe-present-response-schema", StringComparer.Ordinal) ||
                    args.Contains("--probe-intent-declaration-fields", StringComparer.Ordinal) ||
                    args.Contains("--probe-business-dependency-fields", StringComparer.Ordinal))
                    throw new ArgumentException("Choose one presentation factor for this probe.");
                var before = request.Prompt;
                request.Prompt = PlanningPromptPresentation.PresentDiscoveryResponseFields(before, request.StructuredOutputSchema!);
                request.ClientRequestId = null;
                request.ClientRequestId = run + ":probe:" + nonce + ":" + PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
                report["discovery_response_field_guide"] = new JsonObject { ["active"] = request.Prompt != before,
                    ["added_utf8_bytes"] = System.Text.Encoding.UTF8.GetByteCount(request.Prompt) - System.Text.Encoding.UTF8.GetByteCount(before) };
            }
            if (args.Contains("--probe-delivery-channel-guidance", StringComparer.Ordinal))
            {
                if (args.Any(option => option is "--probe-present-response-schema" or "--probe-intent-declaration-fields" or
                    "--probe-business-dependency-fields" or "--probe-discovery-response-fields" or "--probe-share-schema-evidence"))
                    throw new ArgumentException("Choose one presentation factor for this probe.");
                var before = request.Prompt;
                request.Prompt = PlanningPromptPresentation.PresentDeliveryChannelGuidance(before);
                request.ClientRequestId = null;
                request.ClientRequestId = run + ":probe:" + nonce + ":" + PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
                report["delivery_channel_guidance"] = new JsonObject { ["active"] = request.Prompt != before,
                    ["added_utf8_bytes"] = System.Text.Encoding.UTF8.GetByteCount(request.Prompt) - System.Text.Encoding.UTF8.GetByteCount(before) };
            }
            if (args.Contains("--probe-compact-json-guidance", StringComparer.Ordinal))
            {
                if (args.Any(option => option is "--probe-present-response-schema" or "--probe-intent-declaration-fields" or
                    "--probe-business-dependency-fields" or "--probe-discovery-response-fields" or "--probe-share-schema-evidence" or
                    "--probe-delivery-channel-guidance"))
                    throw new ArgumentException("Choose one presentation factor for this probe.");
                var before = request.Prompt;
                request.Prompt = PlanningPromptPresentation.PresentCompactJsonGuidance(before);
                request.ClientRequestId = null;
                request.ClientRequestId = run + ":probe:" + nonce + ":" + PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
                report["compact_json_guidance"] = new JsonObject { ["active"] = request.Prompt != before,
                    ["added_utf8_bytes"] = System.Text.Encoding.UTF8.GetByteCount(request.Prompt) - System.Text.Encoding.UTF8.GetByteCount(before) };
            }
            if (args.Contains("--probe-specific-array-branches", StringComparer.Ordinal))
            {
                if (args.Any(option => option is "--probe-present-response-schema" or "--probe-intent-declaration-fields" or
                    "--probe-business-dependency-fields" or "--probe-discovery-response-fields" or "--probe-share-schema-evidence" or
                    "--probe-delivery-channel-guidance" or "--probe-compact-json-guidance"))
                    throw new ArgumentException("Choose one representation factor for this probe.");
                var before = request.StructuredOutputSchema!;
                request.StructuredOutputSchema = PlanningPromptPresentation.OrderBoundedArrayAlternativesFirst(before);
                request.ClientRequestId = null;
                request.ClientRequestId = run + ":probe:" + nonce + ":" + PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
                report["specific_array_branch_order"] = new JsonObject { ["active"] = !JsonNode.DeepEquals(before, request.StructuredOutputSchema),
                    ["logical_constraints_preserved"] = true, ["prompt_unchanged"] = true };
            }
            if (args.Contains("--probe-materialization-guidance", StringComparer.Ordinal))
            {
                if (args.Any(option => option is "--probe-present-response-schema" or "--probe-intent-declaration-fields" or
                    "--probe-business-dependency-fields" or "--probe-discovery-response-fields" or "--probe-share-schema-evidence" or
                    "--probe-delivery-channel-guidance" or "--probe-compact-json-guidance" or "--probe-specific-array-branches"))
                    throw new ArgumentException("Choose one representation factor for this probe.");
                var before = request.Prompt;
                request.Prompt = PlanningPromptPresentation.PresentContractMaterializationGuidance(before);
                request.ClientRequestId = null;
                request.ClientRequestId = run + ":probe:" + nonce + ":" + PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
                report["contract_materialization_guidance"] = new JsonObject { ["active"] = request.Prompt != before,
                    ["schema_unchanged"] = true, ["added_utf8_bytes"] = System.Text.Encoding.UTF8.GetByteCount(request.Prompt) - System.Text.Encoding.UTF8.GetByteCount(before) };
            }
            if (args.Contains("--probe-group-composition-guidance", StringComparer.Ordinal))
            {
                if (args.Any(option => option is "--probe-present-response-schema" or "--probe-intent-declaration-fields" or
                    "--probe-business-dependency-fields" or "--probe-discovery-response-fields" or "--probe-share-schema-evidence" or
                    "--probe-delivery-channel-guidance" or "--probe-compact-json-guidance" or "--probe-specific-array-branches" or "--probe-materialization-guidance"))
                    throw new ArgumentException("Choose one representation factor for this probe.");
                var before = request.Prompt;
                request.Prompt = PlanningPromptPresentation.PresentGroupCompositionGuidance(before);
                request.ClientRequestId = null;
                request.ClientRequestId = run + ":probe:" + nonce + ":" + PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
                report["group_composition_guidance"] = new JsonObject { ["active"] = request.Prompt != before,
                    ["schema_unchanged"] = true, ["added_utf8_bytes"] = System.Text.Encoding.UTF8.GetByteCount(request.Prompt) - System.Text.Encoding.UTF8.GetByteCount(before) };
            }
            if (args.Contains("--probe-evidence-selection-objects", StringComparer.Ordinal))
            {
                if (args.Any(option => option is "--probe-present-response-schema" or "--probe-intent-declaration-fields" or
                    "--probe-business-dependency-fields" or "--probe-discovery-response-fields" or "--probe-share-schema-evidence" or
                    "--probe-delivery-channel-guidance" or "--probe-compact-json-guidance" or "--probe-specific-array-branches" or
                    "--probe-materialization-guidance" or "--probe-group-composition-guidance"))
                    throw new ArgumentException("Choose one representation factor for this probe.");
                var before = request.StructuredOutputSchema!;
                request.StructuredOutputSchema = PlanningPromptPresentation.PresentEvidenceSelectionObjects(before);
                request.ClientRequestId = null;
                request.ClientRequestId = run + ":probe:" + nonce + ":" + PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
                report["evidence_selection_object_encoding"] = new JsonObject { ["active"] = !JsonNode.DeepEquals(before, request.StructuredOutputSchema),
                    ["canonical_choices_and_bounds_preserved"] = true, ["prompt_unchanged"] = true };
            }
            if (args.Contains("--probe-runtime-prerequisite-guidance", StringComparer.Ordinal))
            {
                if (args.Any(option => option is "--probe-present-response-schema" or "--probe-intent-declaration-fields" or
                    "--probe-business-dependency-fields" or "--probe-discovery-response-fields" or "--probe-share-schema-evidence" or
                    "--probe-delivery-channel-guidance" or "--probe-compact-json-guidance" or "--probe-specific-array-branches" or
                    "--probe-materialization-guidance" or "--probe-group-composition-guidance" or "--probe-evidence-selection-objects"))
                    throw new ArgumentException("Choose one presentation factor for this probe.");
                var before = request.Prompt;
                request.Prompt = PlanningPromptPresentation.PresentRuntimePrerequisiteGuidance(before);
                request.ClientRequestId = null;
                request.ClientRequestId = run + ":probe:" + nonce + ":" + PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
                report["runtime_prerequisite_guidance"] = new JsonObject { ["active"] = request.Prompt != before,
                    ["schema_unchanged"] = true, ["added_utf8_bytes"] = System.Text.Encoding.UTF8.GetByteCount(request.Prompt) - System.Text.Encoding.UTF8.GetByteCount(before) };
            }
            if (args.Contains("--probe-native-control-guidance", StringComparer.Ordinal))
            {
                if (args.Any(option => option is "--probe-present-response-schema" or "--probe-intent-declaration-fields" or
                    "--probe-business-dependency-fields" or "--probe-discovery-response-fields" or "--probe-share-schema-evidence" or
                    "--probe-delivery-channel-guidance" or "--probe-compact-json-guidance" or "--probe-specific-array-branches" or
                    "--probe-materialization-guidance" or "--probe-group-composition-guidance" or "--probe-evidence-selection-objects" or
                    "--probe-runtime-prerequisite-guidance"))
                    throw new ArgumentException("Choose one presentation factor for this probe.");
                var before = request.Prompt;
                request.Prompt = PlanningPromptPresentation.PresentNativeControlGuidance(before, request.StructuredOutputSchema!);
                if (request.Prompt == before) throw new ArgumentException("The source request does not offer a local control; no native-control probe can be dispatched.");
                request.ClientRequestId = null;
                request.ClientRequestId = run + ":probe:" + nonce + ":" + PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
                report["native_control_guidance"] = new JsonObject { ["active"] = request.Prompt != before,
                    ["schema_unchanged"] = true, ["added_utf8_bytes"] = System.Text.Encoding.UTF8.GetByteCount(request.Prompt) - System.Text.Encoding.UTF8.GetByteCount(before) };
            }
            report["request_id"] = request.ClientRequestId; report["requested_output_tokens"] = request.MaxTokens;
            if (args.Contains("--probe-check-responses", StringComparer.Ordinal))
                report["responses_route_inspection"] = await model.InspectResponsesRouteAsync(run, context.RequestAborted);
            report["requested_reasoning"] = request.Reasoning;
            report["requested_structured_output_strict"] = request.StructuredOutputStrict;
            report["independent_probe"] = new JsonObject { ["source_request"] = sourceRequest,
                ["source_request_hash"] = original is null ? null : PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(original, PlanningJsonContext.Default.LLMRequest)),
                ["prompt_hash"] = PlanningGraphCompiler.Fingerprint(request.Prompt),
                ["schema_hash"] = PlanningGraphCompiler.Fingerprint(request.StructuredOutputSchema!.ToJsonString()),
                ["applies_candidate"] = false, ["executes_business_tools"] = false };
            await campaign.SaveAsync("planning-evaluation-runs", run, report);
            using var activity = new Activity("live.provider.structured_output_probe").Start();
            try
            {
                // Verify cold ledger records before the HTTP layer starts its attempt
                // clock. Physical admission still checks every revision and the full
                // reservation under the campaign lease immediately before sending.
                var auditClock = Stopwatch.StartNew();
                await campaign.HttpContributionsAsync(context.RequestAborted);
                report["http_ledger_preflight_ms"] = auditClock.ElapsedMilliseconds;
                // An isolated probe has no planning-session retry capture. Use the
                // existing single-attempt inference journal, never planning defaults.
                var result = await capture.CallAsync(request, options,
                    (r, ct) => model.CallExecutionAsync(r, ct, attemptTimeoutLimitMilliseconds), context.RequestAborted);
                report["completion_status"] = result.CompletionStatus;
                report["usage"] = result.Usage?.DeepClone();
                var received = CompleteProbeContent(result);
                var schemaValid = result.CompletionStatus is null && PlanningContractValidation.ValidateInstance(received, request.StructuredOutputSchema!).Count == 0;
                report["schema_valid"] = schemaValid;
                report["executable_extension_returned"] = received?["extension"] is JsonObject;
                report["passed"] = result.CompletionStatus is null && schemaValid && (original is null
                    ? received?["ok"]?.GetValue<bool>() == true && received?["nonce"]?.ToString() == nonce
                    : !args.Contains("--probe-require-extension", StringComparer.Ordinal) || received?["extension"] is JsonObject);
            }
            catch (Exception error)
            {
                report["passed"] = false; report["exception_type"] = error.GetType().FullName;
                report["exception_stack"] = error.StackTrace; report["campaign_stop_reason"] = campaign.StopReason;
                if (error is LLMClientException failure)
                {
                    report["failure_kind"] = failure.Kind.ToString(); report["http_status"] = failure.StatusCode;
                    report["safe_provider_code"] = failure.SafeProviderCode; report["provider_stage"] = failure.Stage.ToString();
                }
                if (error.Data[BenchmarkCampaign.BudgetRefusalData] is JsonObject refusal) report["financial_refusal"] = refusal.DeepClone();
                if (error is GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException runtimeFailure)
                { report["failure_code"] = runtimeFailure.Code; report["financial_refusal"] = runtimeFailure.Details?.DeepClone(); }
                // Exception messages and provider bodies remain in protected encrypted evidence.
            }
            var transportEvidence = await campaign.LoadAsync(BenchmarkHttpJournal.Collection, request.ClientRequestId!, CancellationToken.None);
            report["physical_http_attempts"] = transportEvidence?["transport"]?["Attempts"] is JsonArray attempts ? attempts.Count :
                report["financial_refusal"]?["dispatch_status"]?.ToString() == "not_started" ? 0 : null;
            report["durable_receipt"] = await campaign.LoadAsync("planning-evaluation-receipts", request.ClientRequestId!, CancellationToken.None) is not null;
            if (ProbeHttpEvidence(transportEvidence) is { } httpEvidence) report["effective_http"] = httpEvidence;
            report["finished_utc"] = DateTimeOffset.UtcNow; report["trace_id"] = activity.TraceId.ToHexString();
            await campaign.SaveAsync("planning-evaluation-runs", run, report, CancellationToken.None);
            return Results.Json(report);
        });
        PlanningSession? baselineToVerify = null;
        // Hold the normal owner lease through the MCP and configuration checks. Automatic
        // recovery may otherwise run a generating session as soon as the host starts.
        await using var importLease = settledImport || pendingOwner is not null || resumeAnswer
            ? await PlanningSessionLease.TryAcquireAsync(app.Services.GetRequiredService<IDbContextFactory<PlanningDbContext>>(),
                previous!["session"]!["request"]!["tenantId"]!.ToString(), previous["session_id"]!.ToString(), CancellationToken.None)
                ?? throw new PlanningConflictException("The imported session still has an active owner.")
            : null;
        if (previous is not null)
        {
            var snapshot = previous["session"]!.Deserialize(PlanningJsonContext.Default.PlanningSession)!;
            var current = await app.Services.GetRequiredService<IPlanningSessionStore>().LoadAsync(snapshot.Request.TenantId,
                snapshot.Request.SessionId, CancellationToken.None) ?? throw new PlanningConflictException("Stopped planning session missing.");
            if (interrupted is not null)
            {
                RequireInterruptedOwner(previous, current, resumeRevision!, interrupted);
                if (await campaign.HasOtherInterruptedRequestAsync(current, CancellationToken.None))
                    throw BenchmarkCampaign.AdmissionFailure("campaign_uncertain_request_requires_recovery");
            }
            else if (undispatched is not null)
            {
                RequireUndispatchedOwner(previous, current, resumeRevision!, undispatched);
                await VerifyUndispatchedImportAsync(campaign, current, CancellationToken.None);
            }
            else if (settledImport && snapshot.Revision != current.Revision)
            {
                var observed = await HistoricalDecisionReplay.ReadOwnedRevisionAsync(campaign, run, current.Request.SessionId, snapshot.Revision, CancellationToken.None);
                var issued = observed.PendingCall ?? throw new PlanningConflictException("The earlier observation has no issued request.");
                var key = current.Request.SessionId + ":" + issued.Id;
                var receipt = await campaign.Records.GetAsync(PlanningModelJournal.Collection, current.Request.TenantId, key, EfPlanningSessionStore.Author, CancellationToken.None);
                var campaignReceipt = await campaign.LoadAsync("planning-evaluation-receipts", issued.Id, CancellationToken.None);
                var request = await campaign.LoadAsync("planning-evaluation-requests", issued.Id, CancellationToken.None);
                RequireSettledSuccessor(previous, observed, current, resumeRevision!, request,
                    receipt is null ? null : JsonNode.Parse(receipt.Value), campaignReceipt);
                await RequireNotCancelledAsync(app, current, CancellationToken.None);
            }
            else RequireScopedResume(previous, current, resumeRevision!, settledImport, resumeAnswer);
            if (resumeAnswer) await RequireNotCancelledAsync(app, current, CancellationToken.None);
            if (settledImport || pendingOwner is not null || resumeAnswer)
            {
                if (selectedTransport is null || !JsonNode.DeepEquals(current.Request.Options[PlanningTransportPolicies.OptionName],
                        JsonSerializer.SerializeToNode(selectedTransport, PlanningJsonContext.Default.PlanningTransportPolicy)))
                    throw new PlanningConflictException("The selected transport must match the imported owner's original capture.");
                await VerifyPreviousExchangesAsync(campaign, current, undispatched ?? interrupted, CancellationToken.None);
            }
            var original = previous["source"]!.GetValue<string>();
            if (SchemaPortabilityCampaign.Git("diff", "--name-only", "HEAD", "--", "src").Length != 0)
                throw new PlanningConflictException("Scoped resumption requires a clean production source checkout.");
            if (interrupted is not null)
            {
                VerifyInterruptedSource(original);
                VerifyScopedBaseline(current, verifyBaseline!);
                baselineToVerify = current;
            }
            else if (verifyBaseline is not null)
            {
                if (original.Length != 40 || !original.All(char.IsAsciiHexDigit) ||
                    SchemaPortabilityCampaign.Git("diff", "--name-only", original, "HEAD", "--", "src",
                        ":(exclude)src/GnOuGo.Agent.Server/Planning/PlanningEndpoints.cs",
                        ":(exclude)src/GnOuGo.Agent.Server/Planning/PlanningModelJournal.cs",
                        ":(exclude)src/GnOuGo.Flow.Integrations/Planning/PlanningHttpModelJournal.cs",
                        ":(exclude)src/GnOuGo.Agent.Server/Planning/PlanningModelRecovery.cs",
                        ":(exclude)src/GnOuGo.Agent.Server/Planning/PlanningSessionService.cs",
                        ":(exclude)src/GnOuGo.Agent.Server/Planning/PlanningSessionService.Unsent.cs",
                        ":(exclude)src/GnOuGo.Agent.Server/Planning/AcceptedPlanningBaseline.cs",
                        ":(exclude)src/GnOuGo.Agent.Shared/PlanningDtos.cs",
                        ":(exclude)src/GnOuGo.Flow.Core/Planning/PlanningContracts.cs",
                        ":(exclude)src/GnOuGo.Flow.Core/Planning/PlanningConstruction.cs",
                        ":(exclude)src/GnOuGo.Flow.Core/Runtime/LLMFinancialProjection.cs",
                        ":(exclude)src/GnOuGo.Flow.Core/Runtime/LLMUsageBudgets.cs",
                        ":(exclude)src/GnOuGo.Flow.Core/Runtime/LLMUsageBudgetScope.JournaledAttempts.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/HybridWorkflowPlanner.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/HybridWorkflowPlanner.BusinessBlocks.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/HybridWorkflowPlanner.CompactConstruction.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningCompactConstruction.Progress.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/HybridWorkflowPlanner.Construction.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/HybridWorkflowPlanner.ConstructionReview.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/HybridWorkflowPlanner.Reconstruction.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningBusinessProjection.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningBusinessReviewPresentation.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningCompactConstruction.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningCompactConstruction.BusinessSelection.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningCompactConstruction.Intent.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningCompactConstruction.Closure.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningCompactConstruction.DecisionContext.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningCompactConstruction.DependencyEvidence.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningCompactConstruction.Navigation.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningCompactConstruction.ReviewedTransitions.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningCompactConstruction.WorkingEvidence.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/README.md",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningCompactConstruction.Validation.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningConstruction.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningConstruction.BusinessBlocks.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningConstruction.DefectProgress.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningConstruction.Evidence.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningConstruction.OriginalSubtree.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningConstruction.Requests.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningConstruction.Rollback.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningContractShapes.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningModelCalls.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningModelCalls.Evidence.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/TaskPlanCompiler.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/TaskPlanCompiler.Construction.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/TaskPlanRevisions.cs").Length != 0)
                    throw new PlanningConflictException("Accepted baseline verification permits only planner projection, operation selection, shape checks and scoped revision changes.");
                RequireReviewedSources(original, "9175a4fe4582ecd77be13339e8bfa46bd3f422d1", "independent pre-dispatch evidence",
                    "src/GnOuGo.Agent.Server/Planning/PlanningModelJournal.cs", "src/GnOuGo.Flow.Integrations/Planning/PlanningHttpModelJournal.cs");
                RequireReviewedSources(original, "0f1140f28c031d4cf1486cd3561e392f7bc63592", "pinned schema changes on new imports",
                    "src/GnOuGo.Agent.Server/Planning/AcceptedPlanningBaseline.cs");
                RequireReviewedSources(original, "d13d56749e472cf9d7d8be9437f2db780ef59162", "conditional public output diagnostics",
                    "src/GnOuGo.Flow.Planning/TaskPlanCompiler.Construction.cs");
                RequireReviewedSourceHistory(original, ["78255d664694899daee8d56c330778e10a66e5cd", "23bc654b14a17b555c565d6efecae72c04e2865f"],
                    "model call prompt packing", "src/GnOuGo.Flow.Planning/PlanningModelCalls.cs",
                    "src/GnOuGo.Flow.Planning/PlanningModelCalls.Evidence.cs");
                RequireReviewedSources(original, "5e337132c826120c8bc6ab4512f64f2aa4c7dc5f",
                    "extraction repair evidence", "src/GnOuGo.Flow.Planning/PlanningConstruction.DefectProgress.cs");
                const string subtreeRevision = "62a8acfd9d637f0bbf4bede5e13e47a713b3ea60";
                const string reviewedBoundaryRevision = "f828d05831eb965b3d9e418b4d76178c83f89623";
                RequireReviewedSources(original, reviewedBoundaryRevision, "selected sequence exports",
                    "src/GnOuGo.Flow.Planning/PlanningCompactConstruction.ReviewedTransitions.cs");
                const string visibleHistoryRevision = "1454f543231ec68bcf9e6d9ff4f4d96eaf20ed12";
                RequireReviewedSources(original, visibleHistoryRevision, "exact visible retained evidence",
                    "src/GnOuGo.Flow.Planning/PlanningCompactConstruction.WorkingEvidence.cs");
                RequireReviewedSourceHistory(original, ["929544dd9d55d5f9be893404649ddedd8c6a5586", subtreeRevision, reviewedBoundaryRevision],
                    "retained rebuild scope ownership", "src/GnOuGo.Flow.Planning/PlanningConstruction.cs",
                    "src/GnOuGo.Flow.Planning/PlanningConstruction.BusinessBlocks.cs");
                const string prerequisiteRevision = "6a9c670c156ba44cbf9e002d756b60b085cf8a3a";
                const string exportRevision = "29fad0283057de00eec0ac71acf0c4069ef5eb84";
                const string restoredReviewRevision = "838454bbaf3e6846acbee6ce90ea4a312c06aab5";
                RequireReviewedSourceHistory(original, [subtreeRevision, prerequisiteRevision, exportRevision, restoredReviewRevision], "exact original subtree reuse",
                    "src/GnOuGo.Flow.Planning/PlanningCompactConstruction.Closure.cs",
                    "src/GnOuGo.Flow.Planning/PlanningConstruction.Evidence.cs",
                    "src/GnOuGo.Flow.Planning/PlanningConstruction.Requests.cs",
                    "src/GnOuGo.Flow.Planning/PlanningConstruction.OriginalSubtree.cs");
                RequireReviewedSources(original, prerequisiteRevision, "preserved replacement selection",
                    "src/GnOuGo.Flow.Planning/PlanningCompactConstruction.Validation.cs");
                RequireReviewedSourceHistory(original, [
                    "0a2ffa970fb3523127544ff6060f035393412300", "e5cace450ec05e904a8a033cc4c4e3faf23d77fe",
                    "7393215e44a8a59694c97da179f060f622edaa61", "929544dd9d55d5f9be893404649ddedd8c6a5586",
                    subtreeRevision, prerequisiteRevision, "923336efc7aa8c3aa15763ad6f866ca90ff65115", restoredReviewRevision,
                    "913da5f492225de99267703cf5bb80acd5c3b6cb", "7cd97ac503ac0f3ba64a2f562e0af289c9a9001d",
                    "2d59c8e73b83afce9959206f0607a460da7c5cea", "0b068b30a89771bc66b332640f794d12eda6b82a",
                    "e676ae1012e59a0b821e6867d5b88538cb39565d", "4d88a51f278b4b3bcb0f0f8be918f4b8139f98c0",
                    "b63dc645f40b8ef37c3f6e66e3e303a69680a1c9", visibleHistoryRevision
                ], "restored task evidence and dependency review",
                    "src/GnOuGo.Flow.Planning/PlanningCompactConstruction.cs",
                    "src/GnOuGo.Flow.Planning/PlanningCompactConstruction.Navigation.cs",
                    "src/GnOuGo.Flow.Planning/PlanningCompactConstruction.DependencyEvidence.cs",
                    "src/GnOuGo.Flow.Planning/README.md");
                RequireReviewedSourceHistory(original, ["4d88a51f278b4b3bcb0f0f8be918f4b8139f98c0", "31c5a8640491f51fd2e98db7d5d667d62ae81be6"],
                    "global review from an unimplemented block or a duplicate public return selection",
                    "src/GnOuGo.Flow.Planning/HybridWorkflowPlanner.CompactConstruction.cs",
                    "src/GnOuGo.Flow.Planning/PlanningCompactConstruction.Progress.cs");
                RequireReviewedSourceHistory(original, ["932fb1a37fc865b5ed32c0105f6c3019a74bca89", "66cc4f8481e649adcb33b23504d73a56b52fda08",
                    "75a2993483287013a2aaa0e1c5b4376999406764", "6ce27cd25b0eec3f15f15cb574884355e7c74e2c", reviewedBoundaryRevision],
                    "scoped business review clarification",
                    "src/GnOuGo.Flow.Planning/HybridWorkflowPlanner.ConstructionReview.cs");
                RequireReviewedSources(original, "7027055842837b68b41f10a65726f2440602d45d", "caller-owned acceptance clauses",
                    "src/GnOuGo.Flow.Planning/PlanningCompactConstruction.Intent.cs");
                VerifyScopedBaseline(current, verifyBaseline);
                baselineToVerify = current;
            }
            else if (restorePath is null) RequireSameProductionSource(original, recheckApproval: false);
            else
            {
                if (original.Length != 40 || !original.All(char.IsAsciiHexDigit) ||
                    SchemaPortabilityCampaign.Git("diff", "--name-only", original, "HEAD", "--", "src",
                        ":(exclude)src/GnOuGo.Flow.Planning/HybridWorkflowPlanner.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/PlanningConstruction.Rollback.cs",
                        ":(exclude)src/GnOuGo.Flow.Planning/TaskPlanRevisions.cs").Length != 0)
                    throw new PlanningConflictException("A rollback migration permits only scoped command and reconstruction changes.");
                var restored = PlanningConstruction.RestoreRevisionBaseline(current, [restorePath]) ??
                    throw new PlanningConflictException("No exact baseline for the requested rollback slot.");
                TaskPlanRevisions.ValidateEditablePaths(current, [restorePath], restored);
                report["rechecked_rollback"] = new JsonObject { ["slot"] = restorePath,
                    ["original_plan_hash"] = PlanningConstruction.Hash(restored), ["after_hash"] = PlanningConstruction.Hash(current.Plan),
                    ["planner"] = AssemblyEvidence(typeof(PlanningArtifactApproval).Assembly) };
            }
            await campaign.RequireRunNotRetainedAsync(current.Request.SessionId, CancellationToken.None);
            await RequireNotCancelledAsync(app, current, CancellationToken.None);
        }
        await app.StartAsync();
        try
        {
            var url = GnOuGoAgentWebHost.ResolvePublishedEndpoints(app).AppBaseAddress!;
            // A cold financial audit precedes provider dispatch. The loopback probe must
            // not consume the native attempt's timeout while checking the campaign ledger.
            var probe = args.ElementAtOrDefault(1) == "server-live-probe";
            using var client = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() })
            {
                BaseAddress = new Uri(url), Timeout = probe ? Timeout.InfiniteTimeSpan : TimeSpan.FromMinutes(12)
            };
            var launch = app.Services.GetRequiredService<LocalOperatorBootstrap>().CreateLaunchAddress(client.BaseAddress);
            using var auth = await client.PostAsync("/local-operator/session", new StringContent(launch.Fragment[1..])); auth.EnsureSuccessStatusCode();
            var csrf = await client.GetFromJsonAsync<JsonObject>("/api/planning/antiforgery");
            client.DefaultRequestHeaders.Add(csrf!["headerName"]!.ToString(), csrf["requestToken"]!.ToString());
            if (!retained && !mcpReadiness)
            {
                await VerifyFrontendAsync(app, root, url, run, CancellationToken.None);
                report["frontend_ready"] = true;
                if (previous is null) await campaign.SaveAsync("planning-evaluation-runs", run, report);
            }
            if (!retained)
            {
                using var limited = await client.PostAsJsonAsync("/api/application-llm-budget", new JsonObject { ["mode"] = "limited", ["financialForecastMode"] = financialForecastMode }); limited.EnsureSuccessStatusCode();
            }
            if (retained)
            {
                var saved = await campaign.LoadAsync("planning-evaluation-runs", run) ?? throw new PlanningConflictException("No retained live run.");
                if (previousForm is null) await ExportInspectionAsync(client, saved["session_id"]!.ToString(), root, run, args.Contains("--inspection-index-only", StringComparer.Ordinal));
                if (executionOnly || revalidationOnly)
                {
                    if (previousForm is not null)
                    {
                        var inspectingExecution = revalidationOnly && (checkpointRevision.HasValue || unsubmitted is not null);
                        if (business is null || fundingScope is null || draftRun is null && !inspectingExecution && await campaign.HasUncertainRequestAsync(CancellationToken.None))
                            throw new PlanningConflictException("A funded business form with settled campaign admission is required.");
                        await campaign.RequireRunNotRetainedAsync(saved["session_id"]!.ToString(), CancellationToken.None);
                        await ContinueSavedFormAsync(app, client, business, campaign, model, saved, previousForm, toolSource, executionTokens, checkpointRevision, unsubmitted is not null, draftSha, root, workspace, revalidationOnly);
                        return;
                    }
                    if (saved["execution_started"] is not null) throw new PlanningConflictException("Execution was already started; uncertain effects cannot be replayed.");
                    await campaign.RequireRunNotRetainedAsync(saved["session_id"]!.ToString(), CancellationToken.None);
                    RequireSameProductionSource(saved["source"]!.ToString(), recheckApproval);
                    var state = await app.Services.GetRequiredService<PlanningSessionService>().GetAsync(saved["session_id"]!.ToString(), CancellationToken.None)
                        ?? throw new PlanningConflictException("No retained Server session.");
                    if (revalidationOnly)
                    {
                        await RevalidateRetainedArtifactAsync(app, campaign, model, state, saved, args);
                        Console.WriteLine(new JsonObject { ["run"] = run, ["revalidated"] = true, ["provider_dispatches"] = 0 }.ToJsonString());
                        return;
                    }
                    if (state.Status != PlanningStatus.FinalReview || state.ComputeArtifactHash() != saved["session"]?.Deserialize(PlanningJsonContext.Default.PlanningSession)?.ComputeArtifactHash())
                        throw new PlanningConflictException("Only the exact unexecuted review-ready artifact may continue.");
                    if (recheckApproval)
                    {
                        var revision = SchemaPortabilityCampaign.RequiredOption(args, "--expected-revision");
                        var hash = SchemaPortabilityCampaign.RequiredOption(args, "--artifact-hash");
                        if (revision != state.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture) || hash != state.ComputeArtifactHash())
                            throw new PlanningConflictException("The retained approval recheck requires the exact reviewed revision and artifact hash.");
                        PlanningArtifactApproval.Verify(state);
                        saved["approval_recheck"] = new JsonObject { ["revision"] = state.Revision, ["artifact_hash"] = hash,
                            ["planning_source"] = saved["source"]!.ToString(), ["verification_source"] = SchemaPortabilityCampaign.Git("rev-parse", "HEAD"),
                            ["verification_assembly"] = AssemblyEvidence(typeof(PlanningArtifactApproval).Assembly) };
                    }
                    saved["execution_harness_source"] = SchemaPortabilityCampaign.Git("rev-parse", "HEAD");
                    saved["execution_harness_assembly"] = AssemblyEvidence(System.Reflection.Assembly.GetEntryAssembly()!);
                    if (!recheckApproval) model.RetainedExternalReservationsEur = saved["retained_external_reservations_eur"]?.GetValue<decimal>() ?? 0;
                    saved["execution_external_reservations_eur"] = model.RetainedExternalReservationsEur;
                    if (!await ExecuteReviewedLocalAsync(app, client, business, campaign, model, state, saved, root, workspace))
                        throw new PlanningConflictException("The retained artifact was revised; execution requires its new captured review-ready state.");
                }
                Console.WriteLine(new JsonObject { ["run"] = run, ["inspection_only"] = inspectionOnly, ["provider_dispatches"] = 0 }.ToJsonString());
            }
            else if (mcpReadiness)
            {
                using (var denied = await client.PostAsJsonAsync("/api/planning", new GnOuGo.Agent.Shared.PlanningStartDto("forbidden-metadata-inference", "No inference is authorized by metadata readiness.")))
                {
                    if (denied.StatusCode != HttpStatusCode.Forbidden) throw new InvalidOperationException("Metadata readiness exposed a planning mutation endpoint.");
                    report["planning_mutations_blocked"] = true;
                }
                var server = SchemaPortabilityCampaign.RequiredOption(args, "--mcp-server");
                await using var runtime = await app.Services.GetRequiredService<SecureWorkflowRuntimeFactory>().CreateAsync(CancellationToken.None);
                var config = runtime.Options.McpServers[server];
                report["phase"] = "mcp_readiness"; report["mcp_server"] = server; report["transport"] = config.Type;
                report["command"] = config.Command;
                report["command_file_exists_at_entry_base"] = config.Command is { } command && File.Exists(Path.GetFullPath(command, AppContext.BaseDirectory));
                report["argument_count"] = config.Args?.Count;
                try
                {
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    if (args.Contains("--snapshot-pagination", StringComparer.Ordinal))
                    {
                        var catalog = new CapabilityDiscovery(new() { McpClientFactory = runtime.McpClientFactory });
                        var snapshot = await catalog.CaptureAsync(CapabilityDiscovery.SourceId(server), deadline.Token);
                        var journal = new PlanningCapabilitySnapshotJournal(app.Services.GetRequiredService<GnOuGo.KeyVault.Core.Services.IKeyVaultRecordStore>());
                        var action = Guid.NewGuid().ToString("N");
                        var reference = await journal.PublishAsync("benchmark", run, action, snapshot, deadline.Token);
                        var expectedCount = snapshot.Capabilities.Count;
                        var seen = new HashSet<string>(StringComparer.Ordinal); string? cursor = null; var pages = 0; var recreations = 0;
                        do
                        {
                            var retainedSnapshot = await journal.ReadAsync(reference, "benchmark", run, action, reference.SourceId, deadline.Token);
                            var page = catalog.ReadPage(retainedSnapshot, cursor, "Inspect the declared operations of this configured source.");
                            if (page.Capabilities.Any(c => !seen.Add(c.Id))) throw new InvalidOperationException("Duplicate capability in snapshot pagination.");
                            pages++; cursor = page.NextCursor;
                            if (cursor is not null && pages % 4 == 0)
                            {
                                catalog = new(new() { McpClientFactory = runtime.McpClientFactory });
                                journal = new(app.Services.GetRequiredService<GnOuGo.KeyVault.Core.Services.IKeyVaultRecordStore>());
                                recreations++;
                            }
                        } while (cursor is not null);
                        if (seen.Count != expectedCount) throw new InvalidOperationException("Snapshot pagination did not preserve exact coverage.");
                        report["capability_count"] = expectedCount; report["distinct_capabilities"] = seen.Count;
                        report["page_count"] = pages; report["runtime_recreations"] = recreations;
                        report["snapshot_version"] = reference.Version; report["provider_dispatches"] = 0;
                    }
                    else
                    {
                        var connection = await runtime.McpClientFactory.GetClientAsync(server, deadline.Token);
                        var tools = await connection.ListToolsAsync(deadline.Token);
                        report["tool_count"] = tools.Count;
                        if (server == "Github") report["published_review_operations"] = new JsonArray(tools
                            .Where(t => DelegatedTestReviewAuthority.AllowsTool(PublishedReviewQualification.Scenario, server, t.Name))
                            .Select(t => (JsonNode)JsonValue.Create(t.Name)).ToArray());
                    }
                    report["passed"] = true;
                }
                catch (Exception error)
                {
                    var formatted = runtime.McpClientFactory is IMcpExecutionHooks hooks ? hooks.FormatFailureDiagnostics(server, error) : error.ToString();
                    formatted = app.Services.GetRequiredService<LlmTraceContentStore>().Redact(formatted);
                    foreach (var secret in new[] { config.ApiKey, config.ClientSecret })
                        if (!string.IsNullOrEmpty(secret)) formatted = formatted.Replace(secret, "[redacted]", StringComparison.Ordinal);
                    report["passed"] = false; report["exception_type"] = error.GetType().Name; report["diagnostics"] = formatted;
                    Environment.ExitCode = 1;
                }
                report["provider_dispatches"] = 0; report["finished_utc"] = DateTimeOffset.UtcNow;
                await campaign.SaveAsync("planning-evaluation-runs", run, report);
                Console.WriteLine(report.ToJsonString());
            }
            else if (planning)
            {
                var scenario = SchemaPortabilityCampaign.Option(args, "--case") ?? "local";
                var relative = "workflows/" + campaign.Id + "/" + run;
                var prompt = scenario switch { "local" => PlanningBenchmarkCases.Prompt("local"),
                    "collections" => PlanningBenchmarkCases.Prompt("collections"),
                    "deckcraft" => DeckCraftQualification.Brief(deckcraftRoot!, relative, await DeckCraftQualification.ReviewCapacityAsync(
                        model, model.Provider, model.Model, workflowOutputLimit ?? 32768, CancellationToken.None)),
                    ReviewBoundaryQualification.Scenario => ReviewBoundaryQualification.Prompt,
                    "amazon" => LiveWorkflowEvaluation.AmazonEvaluationPrompt(relative, LiveWorkflowEvaluation.QualificationProductCount, browserObservationPolicy),
                    "code" when localReview => await LocalReviewQualification.PromptAsync(relative, business!.Target!, report,
                        CancellationToken.None, app.Configuration.GetValue("Code:AllowWrites", true)),
                    "code" => LiveWorkflowEvaluation.CodeEvaluationPrompt(relative), _ => throw new ArgumentException("Unknown live scenario.") };
                report["scenario"] = scenario;
                if (deliverFiles) report["files_delivery"] = true;
                if (deliverFiles && (previous is null || previous["verified_publication"]?.GetValue<bool>() == true))
                    report["verified_publication"] = true;
                if (adaptive is not null) report["adaptive_runner_profile"] = adaptive.ProfileVersion;
                report["workspace_relative"] = relative;
                if (localKindCleanup) report["kind_cleanup_profile"] = SlimFaasReviewProfile.CleanupProfile;
                report["inputs"] = scenario == "amazon" ? new JsonObject { ["query"] = amazonQuery ?? "chaussure geox homme 45" } : scenario == "code"
                    ? new JsonObject { ["pullRequestUrl"] = SchemaPortabilityCampaign.Option(args, "--review-url") ?? LiveWorkflowEvaluation.ReviewUrl, ["reviewText"] = SchemaPortabilityCampaign.Option(args, "--review-text") ?? LiveWorkflowEvaluation.ReviewInstructions } : new JsonObject();
                if (SchemaPortabilityCampaign.Option(args, "--local-kind-toolchain") is { } bin)
                {
                    if (scenario != "code") throw new ArgumentException("The local kind toolchain applies to the code review.");
                    report["local_kind_toolchain"] = SlimFaasReviewProfile.CaptureToolchain(bin);
                }
                if (scenario == "amazon")
                {
                    report["max_products"] = LiveWorkflowEvaluation.QualificationProductCount;
                    report["workflow_readback_required"] = true;
                }
                if (scenario is "amazon" or "code" or "deckcraft") report["qualification_profile"] = LiveWorkflowEvaluation.QualificationProfile;
                if (scenario is "amazon" or "code" or "deckcraft")
                {
                    if (deckcraftRoot is not null) report["deckcraft_root"] = deckcraftRoot;
                    report["oracle_version"] = scenario == "deckcraft" ? DeckCraftQualification.Version : scenario == "amazon" ? browserObservationPolicy is null ? LiveWorkflowOracles.AmazonBusinessVersion :
                        browserObservationPolicy == AmazonFirstProductsPolicy.Id ? LiveWorkflowOracles.AmazonFirstProductsVersion :
                        browserObservationPolicy == AmazonDealsPolicy.Id ? LiveWorkflowOracles.AmazonDealsVersion :
                        browserObservationPolicy == AmazonAaxProductPolicy.Id ? LiveWorkflowOracles.AmazonAaxProductVersion :
                        browserObservationPolicy == AmazonSourceCoveragePolicy.Id ? LiveWorkflowOracles.AmazonSourceCoverageVersion :
                        browserObservationPolicy == AmazonStoreListPolicy.Id ? LiveWorkflowOracles.AmazonStoreListVersion :
                        browserObservationPolicy == AmazonCardReviewPolicy.Id ? LiveWorkflowOracles.AmazonCardReviewVersion :
                        browserObservationPolicy == AmazonReviewProofPolicy.Id ? LiveWorkflowOracles.AmazonReviewProofVersion :
                        browserObservationPolicy == AmazonResolvedProductPolicy.Id ? LiveWorkflowOracles.AmazonResolvedProductVersion :
                        browserObservationPolicy == AmazonResolvedStorePolicy.Id ? LiveWorkflowOracles.AmazonResolvedStoreVersion :
                        browserObservationPolicy == AmazonProductContextPolicy.Id ? LiveWorkflowOracles.AmazonProductContextVersion :
                        browserObservationPolicy == AmazonSponsoredHostPolicy.Id ? LiveWorkflowOracles.AmazonSponsoredHostVersion : LiveWorkflowOracles.AmazonObservedRedirectVersion : localReview ? LocalReviewQualification.Version : PublishedReviewQualification.LocalKindVersion;
                    report["mcp_builds"] = LiveWorkflowEvaluation.CaptureMcpBuilds(LiveWorkflowEvaluation.Configuration(model.McpServers, discoveryScenario!, null, "Release", scopedToolRoot, browserObservationPolicy, adaptive is not null, deckcraftRoot, deliverFiles), (previous ?? report)["source"]!.ToString());
                }
                string id;
                if (previous is null)
                {
                    var start = new JsonObject { ["name"] = run, ["prompt"] = prompt, ["mode"] = "auto", ["thresholdMode"] = "diagnostic" };
                    if (sourceFile is not null)
                    {
                        var source = JsonNode.Parse(await File.ReadAllTextAsync(sourceFile))!.AsObject();
                        if (source["workspaceParent"]?.ToString() != "workflows/" + campaign.Id)
                            throw new ArgumentException("The destination workspace must be owned by this campaign.");
                        start["acceptedPlanSource"] = source;
                        report["accepted_plan_source"] = source.DeepClone();
                        if (source["awaitScopedRevision"]?.GetValue<bool>() == true)
                        {
                            if (!awaitScopedRevision) throw new ArgumentException("A staged baseline requires --await-scoped-revision.");
                            // The revision command carries repair guidance. Re-indexing host
                            // instructions here would append new obligations on each import.
                            start["prompt"] = "";
                        }
                        else if (scenario == "deckcraft") start["prompt"] = DeckCraftQualification.PublicationContinuation(relative);
                    }
                    using var started = await client.PostAsJsonAsync("/api/planning", start);
                    if (!started.IsSuccessStatusCode)
                    {
                        var detail = app.Services.GetRequiredService<LlmTraceContentStore>().Redact(await started.Content.ReadAsStringAsync());
                        report["result"] = new JsonObject { ["status"] = "start_refused", ["http_status"] = (int)started.StatusCode,
                            ["detail"] = detail, ["execution_status"] = "not_started", ["execution_correct"] = false };
                        report["passed"] = false;
                        report["finished_utc"] = DateTimeOffset.UtcNow;
                        await campaign.SaveAsync("planning-evaluation-runs", run, report);
                        throw new PlanningConflictException($"Server planning start returned HTTP {(int)started.StatusCode}. {detail}");
                    }
                    id = (await started.Content.ReadFromJsonAsync<JsonObject>())!["id"]!.GetValue<string>();
                }
                else
                {
                    foreach (var key in new[] { "campaign", "campaign_configuration", "provider", "model", "financial_forecast_mode",
                        "scenario", "planning_envelope", "workflow_model_output_limit", "workspace_relative", "inputs", "mcp_builds",
                        "deckcraft_root", "files_delivery", "verified_publication",
                        "adaptive_runner_profile", "qualification_profile", "oracle_version", "phase_policy_sha256", "browser_scope_approval",
                        "browser_observation_policy", "target_head", "target_base", "sdk_wire_api", "sdk_chat_tools_reasoning_effort" })
                        if (!JsonNode.DeepEquals(previous[key], report[key])) throw new PlanningConflictException("Scoped resumption changed " + key + ".");
                    if (baselineToVerify is not null)
                    {
                        await using var secureRuntime = await app.Services.GetRequiredService<SecureWorkflowRuntimeFactory>().CreateAsync(CancellationToken.None);
                        var runtime = ServerLiveArtifactValidation.Runtime(secureRuntime.McpClientFactory,
                            baselineToVerify.Request.Policy, (_, _) => Task.CompletedTask, adaptive);
                    var diagnostics = await runtime.ValidateCatalogAsync(baselineToVerify.Catalog!, CancellationToken.None);
                        if (diagnostics.Count != 0)
                            throw new PlanningConflictException("Scoped resumption could not verify the retained tool contracts: " +
                                string.Join(", ", diagnostics.Select(d => d.Code).Distinct()));
                        report["rechecked_baseline"] = new JsonObject { ["plan_sha256"] = verifyBaseline,
                            ["revision"] = baselineToVerify.Revision, ["contract_count"] = baselineToVerify.Catalog!.Capabilities.Count };
                    }
                    var resumes = previous["scoped_resumptions"] as JsonArray;
                    if (resumes is null) previous["scoped_resumptions"] = resumes = [];
                    resumes.Add(new JsonObject { ["revision"] = previous["session"]!["revision"]!.DeepClone(),
                        ["prior_result"] = previous["result"]!.DeepClone(), ["prior_finish"] = previous["finished_utc"]?.DeepClone(),
                        ["prior_session_sha256"] = PlanningGraphCompiler.Fingerprint(previous["session"]!.ToJsonString()),
                        ["started_utc"] = report["started_utc"]!.DeepClone(), ["harness_source"] = report["source"]!.DeepClone(),
                        ["assemblies"] = report["loaded_assemblies"]!.DeepClone(), ["external_reservations_eur"] = model.RetainedExternalReservationsEur,
                        ["campaign_ceiling_eur"] = fundingScope?["current_authorized_ceiling_eur"]?.DeepClone(),
                        ["available_planning_allowance_eur"] = planningAllowance,
                        ["captured_session_cost_limit"] = previous["session"]?["request"]?["options"]?["llm_budget"]?["max_estimated_cost"]?.DeepClone(),
                        ["execution_reserve_eur"] = model.ExecutionVerificationReserveEur, ["rechecked_rollback"] = report["rechecked_rollback"]?.DeepClone(),
                        ["rechecked_baseline"] = report["rechecked_baseline"]?.DeepClone() });
                    if (interrupted is not null) resumes[^1]!["interrupted_generation"] = interrupted;
                    if (settledImport) resumes[^1]!["settled_import"] = true;
                    if (settledImport && baselineToVerify is not null && baselineToVerify.Revision != previous["session"]!["revision"]!.GetValue<long>())
                        resumes[^1]!["settled_revision"] = baselineToVerify.Revision;
                    if (undispatched is not null) resumes[^1]!["resumed_undispatched_request"] = undispatched;
                    report = previous;
                    report.Remove("finished_utc");
                    report.Remove("planning_finished_utc");
                    id = report["session_id"]!.GetValue<string>();
                    if (importLease is not null) await importLease.DisposeAsync();
                    if (interrupted is not null)
                    {
                        using var resumed = await client.PostAsJsonAsync($"/api/planning/{id}/commands", new JsonObject
                        {
                            ["kind"] = PlanningSessionService.ReissueInterrupted, ["expectedRevision"] = pendingOwner!.Revision, ["requestId"] = interrupted
                        });
                        if (!resumed.IsSuccessStatusCode)
                            throw new PlanningConflictException("Server generation recovery refused: " + await resumed.Content.ReadAsStringAsync());
                    }
                    var marker = Path.Combine(root, "artifacts/live-server-20261106", run, "observer-terminal-revision.txt");
                    if (File.Exists(marker))
                        File.Move(marker, marker + "." + Guid.NewGuid().ToString("N"));
                }
                report["session_id"] = id; report["operator_url"] = url.TrimEnd('/') + "/planning/" + id;
                Console.WriteLine(new JsonObject { ["run"] = run, ["session_id"] = id, ["operator_url"] = report["operator_url"]!.DeepClone() }.ToJsonString());
                var awaitPlanningClarification = args.Contains("--await-planning-clarification", StringComparer.Ordinal);
                using var observer = StartObserver(app, root, url, id, run, awaitPlanningClarification: awaitPlanningClarification, awaitScopedRevision: awaitScopedRevision);
                var revisionWindow = TimeSpan.FromMinutes(15);
                long revision = -1;
                var reportedWarnings = 0;
                while (true)
                {
                    PlanningSession state;
                    try
                    {
                        state = await app.Services.GetRequiredService<PlanningSessionService>().GetAsync(id, CancellationToken.None)
                            ?? throw new PlanningConflictException("The live Server session disappeared.");
                    }
                    catch (GnOuGo.KeyVault.Core.Services.KeyVaultAccessException ex) when (ex.IsTransient)
                    {
                        Console.Error.WriteLine("The planning observer will retry its read after transient storage contention.");
                        await Task.Delay(TimeSpan.FromSeconds(1), app.Lifetime.ApplicationStopping);
                        continue;
                    }
                    if (business is not null && report["execution_model_output_limit"] is null)
                        report["execution_model_output_limit"] = Math.Min(32768,
                            PlanningConstructionPhasePolicies.Resolve(state.Request, "construction_draft").OutputTokens);
                    var awaitingAnswer = awaitPlanningClarification && state.Status == PlanningStatus.Clarification && state.PendingQuestions is { Count: > 0 };
                    if (state.Revision != revision)
                    {
                        revision = state.Revision;
                        if (awaitingAnswer)
                            Console.WriteLine(new JsonObject { ["awaiting_planning_answer"] = id, ["revision"] = revision,
                                ["questions"] = state.PendingQuestions!.Count }.ToJsonString());
                        if (state.ThresholdWarnings is { } warnings)
                        {
                            foreach (var warning in warnings.Skip(reportedWarnings))
                                Console.Error.WriteLine($"Warning: {warning.Stage} {warning.Kind} {warning.Current} (target {warning.Threshold}).");
                            reportedWarnings = warnings.Count;
                        }
                        if (scenario == ReviewBoundaryQualification.Scenario) report["unchanged_plan_review"] = ReviewBoundaryQualification.Evidence(state);
                        if (state.Status == PlanningStatus.Cancelled && stall.Reproduction is { } reproduction)
                            report["stalled_decisions"] = reproduction.DeepClone();
                        report["session"] = JsonSerializer.SerializeToNode(state, PlanningJsonContext.Default.PlanningSession);
                        report["result"] = new JsonObject { ["status"] = state.Status, ["calls"] = state.ModelCalls, ["repairs"] = state.ReplanAttempts,
                            ["execution_status"] = "not_started", ["execution_correct"] = false };
                        await campaign.SaveAsync("planning-evaluation-runs", run, report);
                        Console.WriteLine(new JsonObject { ["session_id"] = id, ["status"] = state.Status, ["phase"] = state.Phase,
                            ["revision"] = revision, ["calls"] = state.ModelCalls,
                            ["diagnostics"] = new JsonArray(state.Diagnostics.Select(d => (JsonNode)JsonValue.Create(d.Code)).ToArray()) }.ToJsonString());
                    }
                    if (awaitingAnswer && app.Lifetime.ApplicationStopping.IsCancellationRequested && CanResumeUnansweredClarification(report, state))
                    {
                        if (observer is { HasExited: false })
                        {
                            observer.Kill(entireProcessTree: true);
                            await observer.WaitForExitAsync();
                        }
                        Console.WriteLine(new JsonObject { ["parked_planning_answer"] = id, ["revision"] = state.Revision }.ToJsonString());
                        break;
                    }
                    if (!awaitingAnswer && (PlanningStatus.IsWaiting(state.Status) || PlanningStatus.IsTerminal(state.Status)))
                    {
                        if (awaitScopedRevision && ServerLiveReviewWait.CanOfferScopedRevision(state))
                        {
                            using var window = new CancellationTokenSource(revisionWindow);
                            Console.WriteLine(new JsonObject { ["awaiting_scoped_revision"] = id, ["revision"] = state.Revision,
                                ["deadline_utc"] = DateTimeOffset.UtcNow.Add(revisionWindow),
                                ["repair_attempts"] = state.ReplanAttempts, ["repair_target"] = state.Request.MaxReplanAttempts }.ToJsonString());
                            if (await ServerLiveReviewWait.AwaitNewRevisionAsync(state,
                                () => app.Services.GetRequiredService<PlanningSessionService>().GetAsync(id, CancellationToken.None), window.Token)) continue;
                        }
                        if (awaitScopedRevision && state.Status == PlanningStatus.Stopped)
                        {
                            await revisionGate.WaitAsync();
                            try
                            {
                                var current = await app.Services.GetRequiredService<PlanningSessionService>().GetAsync(id, CancellationToken.None);
                                if (current?.Revision != state.Revision) continue;
                                closedCommandPath = "/api/planning/" + id + "/commands";
                            }
                            finally { revisionGate.Release(); }
                            await File.WriteAllTextAsync(Path.Combine(root, "artifacts/live-server-20261106", run, "observer-terminal-revision.txt"),
                                state.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        }
                        var planningPassed = state.Status == PlanningStatus.FinalReview;
                        report["planning_passed"] = planningPassed;
                        report["passed"] = planningPassed && business is null;
                        report["finished_utc"] = DateTimeOffset.UtcNow;
                        report["planning_finished_utc"] = report["finished_utc"]!.DeepClone();
                        var executeAfterReview = planningPassed && args.Contains("--await-delegated-review", StringComparer.Ordinal);
                        var indexOnly = args.Contains("--inspection-index-only", StringComparer.Ordinal);
                        if (!executeAfterReview) await ExportInspectionAsync(client, id, root, run, indexOnly);
                        await campaign.SaveAsync("planning-evaluation-runs", run, report);
                        if (!planningPassed)
                        {
                            if (IsBudgetOverrun(state.Diagnostics, state.RequestMeasurements?.LastOrDefault()))
                            {
                                report["result"]!["budget_blocked"] = true;
                                Console.Error.WriteLine("Warning: the run reached its captured budget and is unqualified.");
                                await campaign.SaveAsync("planning-evaluation-runs", run, report);
                            }
                            else Environment.ExitCode = 1;
                        }
                        if (observer is not null)
                        {
                            try { await observer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45)); }
                            finally { if (!observer.HasExited) observer.Kill(entireProcessTree: true); }
                            report["browser_observation_exit_code"] = observer.ExitCode;
                            await campaign.SaveAsync("planning-evaluation-runs", run, report);
                        }
                        if (executeAfterReview && !await ExecuteReviewedLocalAsync(app, client, business, campaign, model, state, report, root, workspace))
                        {
                            (report["review_wait_history"] ??= new JsonArray()).AsArray().Add(new JsonObject
                            {
                                ["revision"] = state.Revision, ["artifact_hash"] = state.ComputeArtifactHash(),
                                ["disposition"] = "returned_to_session_monitor_without_execution", ["observed_at_utc"] = DateTimeOffset.UtcNow
                            });
                            report["passed"] = false;
                            revision = -1;
                            continue;
                        }
                        // Large diagnostic histories can take much longer to export than to execute.
                        // Their durable exchange records are already committed under this session.
                        if (executeAfterReview) await ExportInspectionAsync(client, id, root, run, indexOnly);
                        break;
                    }
                    await Task.Delay(2000);
                }
            }
            else
            {
                using var response = await client.PostAsync("/api/planning/live-provider-probe", new StringContent("{}"), app.Lifetime.ApplicationStopping);
                response.EnsureSuccessStatusCode();
                Console.WriteLine(await response.Content.ReadAsStringAsync());
                if (report["passed"]?.GetValue<bool>() != true) Environment.ExitCode = 1;
            }
            if (planning && report["scenario"] is not null)
                Console.WriteLine(PlanningBenchmarkMeasurements.ScenarioOutcome(report).ToJsonString());
        }
        finally
        {
            await app.StopAsync();
            if (business is not null) await business.DisposeAsync();
        }
    }

    internal static JsonNode? CompleteProbeContent(LLMResponse result) =>
        result.CompletionStatus is null ? result.Json ?? (result.Text is null ? null : JsonNode.Parse(result.Text)) : null;

    internal static LLMRequest ObservedWorkbookRequest(string provider, string model, string run, JsonNode page)
    {
        var request = new LLMRequest
        {
            Provider = provider, Model = model, MaxTokens = 512, Reasoning = "medium", DisableTransportRetries = true, RequireOutputTokenLimit = true,
            Prompt = "Extract the single readiness marker from the visible text of this Browser MCP result. Return its exact value.\n" + page.ToJsonString(),
            StructuredOutputSchema = JsonNode.Parse("""{"type":"object","properties":{"value":{"type":"string"}},"required":["value"],"additionalProperties":false}""")!.AsObject()
        };
        request.ClientRequestId = run + ":observed:" + PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
        return request;
    }

    internal static DelegatedTestReviewAuthority CreateReviewAuthority(DelegatedTestAuthorization authorization, DelegatedTestReviewDocument document,
        string campaign, string sessionId, string scenario, string workspace, JsonObject report, ServerBusinessExecution? business)
    {
        var grant = scenario is "local" or "collections" or ReviewBoundaryQualification.Scenario ? "synthetic" :
            report["oracle_version"]?.ToString() == LocalReviewQualification.Version ? LocalReviewQualification.Scenario : business?.Target is not null ? PublishedReviewQualification.Scenario : scenario;
        var adaptive = business?.Adaptive;
        if (report["adaptive_runner_profile"]?.ToString() != adaptive?.ProfileVersion)
            throw new PlanningConflictException("The adaptive runner differs from the profile captured for this review.");
        return new(authorization, document, campaign, sessionId, grant, workspace, report["source"]!.ToString(),
            scenario is "amazon" or "code" or "deckcraft" ? report["workspace_relative"]!.ToString() : null, report["browser_observation_policy"]?.ToString(), business?.Target, adaptive);
    }

    internal static JsonObject? ProbeHttpEvidence(JsonObject? transportEvidence)
    {
        if (transportEvidence?["transport"] is not JsonObject wire ||
            wire["RequestBody"]?.GetValue<string>() is not { } requestBody ||
            wire["Endpoint"]?.GetValue<string>() is not { } endpoint) return null;
        var body = JsonNode.Parse(requestBody)!;
        return new JsonObject { ["method"] = wire["RequestMethod"]?.DeepClone(),
            ["endpoint_sha256"] = PlanningGraphCompiler.Fingerprint(endpoint),
            ["body_sha256"] = PlanningGraphCompiler.Fingerprint(requestBody),
            ["model"] = body["model"]?.DeepClone(), ["reasoning_effort"] = body["reasoning_effort"]?.DeepClone(),
            ["max_completion_tokens"] = body["max_completion_tokens"]?.DeepClone(), ["stream"] = body["stream"]?.DeepClone(),
            ["tool_count"] = (body["tools"] as JsonArray)?.Count ?? 0,
            ["captured_transport"] = transportEvidence["effective_transport_policy"]?.DeepClone(),
            ["attempts"] = BenchmarkHttpJournal.AttemptEvidence(wire) };
    }

    internal static LLMRequest IndependentProbe(LLMRequest? original, string provider, string model, string run, string nonce, string? reasoning, int outputTokens,
        bool? structuredStrict = null)
    {
        if (outputTokens <= 0 || reasoning is not null && string.IsNullOrWhiteSpace(reasoning))
            throw new ArgumentException("A positive output allocation and a valid optional reasoning override are required.");
        if (original is not null && (original.Provider != provider || original.Model != model || original.Tools is { Count: > 0 } ||
            original.UseBackgroundMode || original.StructuredOutputSchema is null))
            throw new ArgumentException("Only exact same-deployment tool-free foreground structured generation can seed an independent probe.");
        var request = original is null ? new LLMRequest { Provider = provider, Model = model,
            Prompt = "Return the requested JSON object. Set ok to true and nonce to " + nonce + ". No tools or external actions.",
            StructuredOutputSchema = new JsonObject { ["type"] = "object", ["additionalProperties"] = false,
                ["properties"] = new JsonObject { ["ok"] = new JsonObject { ["type"] = "boolean" },
                    ["nonce"] = new JsonObject { ["type"] = "string", ["const"] = nonce } }, ["required"] = new JsonArray("ok", "nonce") } }
            : JsonSerializer.Deserialize(JsonSerializer.Serialize(original, PlanningJsonContext.Default.LLMRequest), PlanningJsonContext.Default.LLMRequest)!;
        request.ClientRequestId = null;
        request.Reasoning = reasoning ?? (original is null ? "medium" : original.Reasoning);
        request.MaxTokens = outputTokens; request.RequireOutputTokenLimit = true;
        if (structuredStrict is { } strict) request.StructuredOutputStrict = strict;
        request.DisableTransportRetries = true; request.RequiredReviewCalls = null;
        request.ClientRequestId = run + ":probe:" + nonce + ":" + PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
        return request;
    }
    // One hash-bound presentation experiment, never applied to its source session.
    internal static JsonObject AmendProbePrompt(LLMRequest request, string run, string nonce, JsonObject amendment)
    {
        var before = amendment["before"]?.GetValue<string>(); var after = amendment["after"]?.GetValue<string>();
        var count = amendment["occurrences"]?.GetValue<int>() ?? 0;
        var hash = PlanningGraphCompiler.Fingerprint(request.Prompt);
        var schemaHash = request.StructuredOutputSchema is null ? null : PlanningGraphCompiler.Fingerprint(request.StructuredOutputSchema.ToJsonString());
        var responseSchema = amendment["responseSchema"] as JsonObject;
        if (request.Tools is { Count: > 0 } || request.UseBackgroundMode || request.StructuredOutputSchema is null ||
            string.IsNullOrEmpty(before) || string.IsNullOrEmpty(after) || before == after || count is < 1 or > 32 ||
            amendment["expectedPromptHash"]?.ToString() != hash ||
            request.Prompt.Split(before, StringSplitOptions.None).Length - 1 != count)
            throw new ArgumentException("The tool-free prompt experiment must match its exact owned baseline and occurrence count.");
        if (amendment.ContainsKey("responseSchema") || amendment.ContainsKey("expectedSchemaHash"))
            if (responseSchema is null || amendment["expectedSchemaHash"]?.ToString() != schemaHash ||
                PlanningContractValidation.ValidateSchema(responseSchema, strict: true).Count != 0)
                throw new ArgumentException("A captured response-schema experiment requires its exact source schema hash and a valid strict schema.");
        var changed = request.Prompt.Replace(before, after, StringComparison.Ordinal);
        var evidence = new JsonObject { ["before_prompt_hash"] = hash, ["after_prompt_hash"] = PlanningGraphCompiler.Fingerprint(changed),
            ["before_evidence_hash"] = PlanningGraphCompiler.Fingerprint(before), ["after_evidence_hash"] = PlanningGraphCompiler.Fingerprint(after),
            ["occurrences"] = count, ["source_session_modified"] = false, ["response_schema_changed"] = responseSchema is not null };
        if (responseSchema is not null)
        {
            evidence["before_schema_hash"] = schemaHash;
            evidence["after_schema_hash"] = PlanningGraphCompiler.Fingerprint(responseSchema.ToJsonString());
            request.StructuredOutputSchema = responseSchema.DeepClone();
        }
        request.Prompt = changed; request.ClientRequestId = null;
        request.ClientRequestId = run + ":probe:" + nonce + ":" + PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
        return evidence;
    }

    internal static void PresentProbeResponseSchema(LLMRequest request, string run, string nonce)
    {
        if (request.StructuredOutputSchema is null || request.Tools is { Count: > 0 } || request.UseBackgroundMode)
            throw new ArgumentException("An independent tool-free foreground structured request is required.");
        request.Prompt = PlanningPromptPresentation.PresentResponseSchema(request.Prompt, request.StructuredOutputSchema);
        request.ClientRequestId = null;
        request.ClientRequestId = run + ":probe:" + nonce + ":" + PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
    }
    internal static void PresentProbeIntentDeclarationFields(LLMRequest request, string run, string nonce)
    {
        if (request.StructuredOutputSchema?["title"]?.ToString() != "construction_intent" ||
            request.Tools is { Count: > 0 } || request.UseBackgroundMode)
            throw new ArgumentException("An exact tool-free foreground intent request is required.");
        request.Prompt = PlanningPromptPresentation.PresentIntentDeclarationFields(request.Prompt);
        request.ClientRequestId = null;
        request.ClientRequestId = run + ":probe:" + nonce + ":" + PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
    }
    internal static void PresentProbeBusinessDependencyFields(LLMRequest request, string run, string nonce)
    {
        if (request.StructuredOutputSchema?["title"]?.ToString() != "construction_select" ||
            request.Tools is { Count: > 0 } || request.UseBackgroundMode)
            throw new ArgumentException("An exact tool-free foreground business-selection request is required.");
        request.Prompt = PlanningPromptPresentation.PresentBusinessDependencyFields(request.Prompt);
        request.ClientRequestId = null;
        request.ClientRequestId = run + ":probe:" + nonce + ":" + PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
    }
    internal static async Task ExportInspectionAsync(HttpClient client, string id, string root, string run, bool indexOnly = false)
    {
        var output = Path.Combine(root, "artifacts/live-server-20261106", run); Directory.CreateDirectory(output);
        var endpoint = "/api/planning/" + id + "/inspection";
        var page = await client.GetFromJsonAsync<JsonObject>(endpoint) ?? throw new InvalidDataException("Missing inspection page.");
        var calls = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var events = new JsonArray();
        long lastEvent = 0;
        JsonNode? callCursor = null;
        while (true)
        {
            if (page["sessionId"]?.GetValue<string>() != id) throw new InvalidDataException("Inspection belongs to another session.");
            foreach (var entry in page["calls"]!.AsArray())
            {
                var call = entry!.AsObject();
                calls[call["key"]!.GetValue<string>()] = call;
            }
            foreach (var entry in page["events"]!.AsArray()) events.Add(entry!.DeepClone());
            var moreEvents = page["hasMoreEvents"]!.GetValue<bool>();
            var moreCalls = page["hasMoreCalls"]!.GetValue<bool>();
            if (!moreEvents && !moreCalls) break;
            var nextEvent = page["nextEvent"]!.GetValue<long>();
            var nextCursor = page["nextCallCursor"] ?? throw new InvalidDataException("Missing inspection call cursor.");
            if ((moreEvents && nextEvent <= lastEvent) || (moreCalls && JsonNode.DeepEquals(callCursor, nextCursor)))
                throw new InvalidDataException("Inspection cursor did not advance.");
            lastEvent = nextEvent;
            callCursor = nextCursor;
            var query = "?after=" + lastEvent.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                "&callsAfter=" + Uri.EscapeDataString(callCursor.ToJsonString());
            page = await client.GetFromJsonAsync<JsonObject>(endpoint + query) ?? throw new InvalidDataException("Missing inspection page.");
        }
        foreach (var (key, call) in calls)
        {
            var exportPath = "/api/planning/" + id + "/calls/export?key=" + Uri.EscapeDataString(key);
            if (indexOnly)
            {
                call["exportPath"] = exportPath;
                continue;
            }
            using var response = await client.GetAsync(exportPath, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            var path = Path.Combine(output, "exchange-" + PlanningGraphCompiler.Fingerprint(key) + ".json");
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await using (var destination = File.Create(temporary)) await response.Content.CopyToAsync(destination);
                File.Move(temporary, path, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }
        page["calls"] = new JsonArray(calls.Values.Select(call => call.DeepClone()).ToArray());
        page["events"] = events;
        page["callCount"] = calls.Count;
        await File.WriteAllTextAsync(Path.Combine(output, "protected-inspection.json"), page.ToJsonString());
    }

    private static void RequireReviewedSources(string original, string reviewedRevision, string subject, params string[] paths)
        => RequireReviewedSourceHistory(original, [reviewedRevision], subject, paths);

    private static void RequireReviewedSourceHistory(string original, string[] reviewedRevisions, string subject, params string[] paths)
    {
        string Sources(string revision) => SchemaPortabilityCampaign.Git(["ls-tree", revision, "--", .. paths]);
        var before = Sources(original);
        var after = Sources("HEAD");
        if (before == after) return;
        var current = before;
        foreach (var revision in reviewedRevisions)
            if (current == Sources(revision + "^"))
            {
                current = Sources(revision);
                if (current == after) return;
            }
        throw new PlanningConflictException($"Scoped resumption requires unchanged sources or the exact reviewed changes to {subject}.");
    }

    private static void RequireSameProductionSource(string original, bool recheckApproval)
    {
        if (original.Length != 40 || !original.All(char.IsAsciiHexDigit))
            throw new PlanningConflictException("The original production source must be a full revision.");
        var changes = SchemaPortabilityCampaign.Git("diff", "--name-only", original, "HEAD", "--", "src");
        if (changes.Length != 0 && !(recheckApproval && changes == "src/GnOuGo.Flow.Planning/PlanningArtifactApproval.cs"))
            throw new PlanningConflictException("Retained execution requires unchanged production source and the original frozen tools.");
    }

    internal static void RequireScopedResume(JsonObject previous, PlanningSession current, string expectedRevision,
        bool settledImport = false, bool resumeAnswer = false)
    {
        RequireResumeBoundary(previous, current, expectedRevision, settledImport, resumeAnswer);
        if (!JsonNode.DeepEquals(previous["session"], JsonSerializer.SerializeToNode(current, PlanningJsonContext.Default.PlanningSession)))
            throw new PlanningConflictException("Scoped resumption requires the exact saved observation.");
    }

    private static void RequireResumeBoundary(JsonObject previous, PlanningSession current, string expectedRevision, bool settledImport, bool resumeAnswer)
    {
        var eligible = resumeAnswer ? !settledImport && CanResumeUnansweredClarification(previous, current) :
            settledImport ? CanResumeSettledImport(previous, current) : ServerLiveReviewWait.CanOfferScopedRevision(current);
        if (previous["execution_started"] is not null || previous["saved_agent_id"] is not null ||
            previous["session_id"]?.ToString() != current.Request.SessionId ||
            expectedRevision != current.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
            !eligible)
            throw new PlanningConflictException("Scoped resumption requires the exact unexecuted revision at the selected recovery boundary.");
    }

    internal static void RequireSettledSuccessor(JsonObject previous, PlanningSession observed, PlanningSession current,
        string expectedRevision, JsonNode? request, JsonNode? serverReceipt, JsonNode? campaignReceipt)
    {
        // The Server can settle a receipt between the observer's last poll and process exit.
        // Authenticate both adjacent revisions. Keep the original observation in the run history.
        if (observed.PendingCall is not { } issued || issued.Request.ClientRequestId != issued.Id ||
            observed.Status != PlanningStatus.Generating || current.Status != PlanningStatus.Generating ||
            current.Revision - observed.Revision != 1 || current.ModelCalls != observed.ModelCalls ||
            observed.Request.SessionId != current.Request.SessionId || observed.Request.Name != current.Request.Name ||
            observed.Request.TenantId != current.Request.TenantId || observed.ApprovedHash is not null || observed.SavedAgentId is not null ||
            PlanningConstruction.Hash(observed.Plan) != PlanningConstruction.Hash(current.Plan) ||
            !JsonNode.DeepEquals(previous["session"], JsonSerializer.SerializeToNode(observed, PlanningJsonContext.Default.PlanningSession)) ||
            !JsonNode.DeepEquals(request, JsonSerializer.SerializeToNode(issued.Request, PlanningJsonContext.Default.LLMRequest)) ||
            current.RequestMeasurements?.LastOrDefault(row => row.Admission == "admitted") is not { Result: "complete" } last ||
            last.RequestId != issued.Id || campaignReceipt?["usage"]?["benchmark_usage_bounded"]?.GetValue<bool>() != true ||
            serverReceipt is not JsonObject || campaignReceipt["json"] is null && campaignReceipt["text"] is null ||
            new[] { "completionStatus", "text", "json", "toolCalls" }.Any(field => !JsonNode.DeepEquals(serverReceipt[field], campaignReceipt[field])))
            throw new PlanningConflictException("The saved observation and current revision do not prove settlement of the same issued request.");
        RequireResumeBoundary(previous, current, expectedRevision, settledImport: true, resumeAnswer: false);
    }

    private static bool CanResumeUnansweredClarification(JsonObject previous, PlanningSession current) =>
        current.Status == PlanningStatus.Clarification && current.Request.TenantId == "benchmark" &&
        current.Request.Name == previous["run"]?.ToString() && current.PendingQuestions is { Count: > 0 } &&
        current.PendingCall is null && current.ApprovedHash is null && current.SavedAgentId is null &&
        previous["result"]?["status"]?.ToString() == PlanningStatus.Clarification && previous["result"]?["execution_status"]?.ToString() == "not_started" &&
        HasSettledRequestSequence(current);

    private static bool CanResumeSettledImport(JsonObject previous, PlanningSession current)
    {
        if (current.PendingCall is not null || !HasSettledRequestSequence(current, allowCompletedRetries: true)) return false;
        if (current.Status != PlanningStatus.FinalReview) return ImportedOwnerMatches(previous, current);
        if (!ImportedOwnerMatches(previous, current, PlanningStatus.FinalReview) ||
            current.Construction?.Complete != true || current.ComputeArtifactHash() is null) return false;
        PlanningArtifactApproval.Verify(current);
        return true;
    }

    private static bool ImportedOwnerMatches(JsonObject previous, PlanningSession current, string expectedStatus = PlanningStatus.Generating)
    {
        var provenance = current.Request.Options["accepted_plan_source"];
        var source = previous["accepted_plan_source"];
        return current.Request.TenantId == "benchmark" && current.Status == expectedStatus && current.PendingQuestions is null &&
            current.ApprovedHash is null && current.SavedAgentId is null &&
            (previous["finished_utc"] is null || expectedStatus == PlanningStatus.FinalReview && previous["planning_passed"]?.GetValue<bool>() == true) &&
            previous["result"]?["status"]?.ToString() == current.Status && previous["run"]?.ToString() == current.Request.Name &&
            source?["sessionId"]?.ToString() is { Length: > 0 } sourceId && sourceId == provenance?["session"]?.ToString() &&
            source["planHash"]?.ToString() is { Length: 64 } sourceHash && sourceHash == provenance!["sourcePlanHash"]?.ToString() &&
            source["revision"] is not null && JsonNode.DeepEquals(source["revision"], provenance["revision"]) &&
            previous["workspace_relative"]?.ToString() is { Length: > 0 } directory && directory == provenance["destinationDirectory"]?.ToString() &&
            current.Construction?.Checkpoints.FirstOrDefault() is { Sequence: 1, Step: null } first &&
            first.Fragment["transition"]?.ToString() == "accepted_plan_baseline" && first.PlanHash == provenance["baselineHash"]?.ToString();
    }

    private static bool HasSettledRequestSequence(PlanningSession state, string? pending = null, bool allowCompletedRetries = false)
    {
        if (state.ModelCalls <= 0 || state.RequestMeasurements is not { Count: > 0 } measurements ||
            state.Usage is not { JournaledAttempts.Count: > 0 } usage ||
            usage.UncertainCalls != (allowCompletedRetries ? usage.JournaledAttempts.Values.Count(a => a.VerifiedUsage is null) : 0)) return false;
        var physical = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, attempt) in usage.JournaledAttempts)
        {
            if (pending is not null && key == pending + ":attempt:1" && attempt.VerifiedUsage is null) continue;
            var split = key.LastIndexOf(":attempt:", StringComparison.Ordinal);
            if (split <= 0 || !int.TryParse(key.AsSpan(split + 9), out var number) || number < 1 ||
                key != key[..split] + ":attempt:" + number.ToString(System.Globalization.CultureInfo.InvariantCulture)) return false;
            var id = key[..split];
            if (attempt.VerifiedUsage is null && (!allowCompletedRetries || attempt.ReservedEstimatedCost <= 0 ||
                number == int.MaxValue || !usage.JournaledAttempts.TryGetValue(id + ":attempt:" + (number + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), out var next) ||
                next.VerifiedUsage is null || !measurements.Any(row => row.RequestId == id && row is { Admission: "admitted", Result: "complete" }))) return false;
            physical.Add(id);
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ordinal = 1;
        foreach (var row in measurements)
        {
            var prefix = state.Request.SessionId + ":" + ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":";
            var finalPreview = pending is null && ordinal == state.ModelCalls + 1 && row == measurements[^1] && row.Admission == "prepared";
            if ((!finalPreview && ordinal > state.ModelCalls) || !row.RequestId.StartsWith(prefix, StringComparison.Ordinal) || !seen.Add(row.RequestId)) return false;
            if (pending is not null && row.RequestId == pending)
            {
                if (ordinal != state.ModelCalls || row != measurements[^1] || row.Admission != "admitted" ||
                    row.Result is not null || row.InputTokens is not null || row.OutputTokens is not null) return false;
                ordinal++;
            }
            else if (row is { Admission: "admitted", Result: "expired_before_dispatch", InputTokens: null, OutputTokens: null } &&
                usage.ReleasedBeforeDispatch?.ContainsKey(row.RequestId + ":attempt:1") == true) ordinal++;
            else if (physical.Remove(row.RequestId)) ordinal++;
            else if (row.Admission != "prepared" || row.Result is not null || row.InputTokens is not null ||
                row.OutputTokens is not null || row.DurationMilliseconds is not null) return false;
        }
        return ordinal - 1 == state.ModelCalls && physical.Count == 0;
    }

    internal static Task VerifySettledExchangesAsync(BenchmarkCampaign campaign, PlanningSession state, CancellationToken ct) =>
        VerifyPreviousExchangesAsync(campaign, state, null, ct);

    internal static async Task VerifyPreviousExchangesAsync(BenchmarkCampaign campaign, PlanningSession state, string? pending, CancellationToken ct)
    {
        var calls = state.RequestMeasurements!;
        if (pending is null && state.Usage?.UncertainCalls > 0)
            await VerifyCompletedRetryReservationsAsync(campaign, state, ct);
        foreach (var row in calls.Where(row => row.Admission == "prepared" &&
            !state.Usage!.JournaledAttempts!.Keys.Any(key => key.StartsWith(row.RequestId + ":attempt:", StringComparison.Ordinal))))
        {
            // A local preview can share the next logical ordinal with the eventual
            // admitted request. Even one durable record disqualifies this shortcut.
            var serverKey = state.Request.SessionId + ":" + row.RequestId;
            foreach (var collection in new[] { PlanningModelJournal.RequestCollection, PlanningModelJournal.HttpCollection, PlanningModelJournal.Collection })
                if (await campaign.Records.GetAsync(collection, state.Request.TenantId, serverKey, BenchmarkCampaign.Author, ct) is not null)
                    throw new PlanningConflictException("A prepared request has Server dispatch history.");
            if (await campaign.Records.GetAsync(PlanningModelJournal.HttpCollection, state.Request.TenantId, row.RequestId, BenchmarkCampaign.Author, ct) is not null)
                throw new PlanningConflictException("A prepared request has Server HTTP history.");
            foreach (var collection in new[] { "planning-evaluation-requests", BenchmarkHttpJournal.Collection, "planning-evaluation-receipts" })
                if (await campaign.LoadAsync(collection, row.RequestId, ct) is not null)
                    throw new PlanningConflictException("A prepared request has campaign dispatch history.");
        }
        var last = calls.LastOrDefault(row => row.RequestId != pending &&
            state.Usage!.JournaledAttempts!.Keys.Any(key => key.StartsWith(row.RequestId + ":attempt:", StringComparison.Ordinal)));
        if (last is null)
        {
            if (pending is not null && state.ModelCalls == 1 && state.PendingCall?.Id == pending &&
                calls.SingleOrDefault(row => row.Admission == "admitted")?.RequestId == pending) return;
            throw new PlanningConflictException("The imported owner has no recorded predecessor exchange.");
        }
        var receipt = await campaign.LoadAsync("planning-evaluation-receipts", last.RequestId, ct);
        if (receipt?["usage"]?["benchmark_usage_bounded"]?.GetValue<bool>() != true ||
            receipt["json"] is null && receipt["text"] is null)
            throw new PlanningConflictException("The last imported-owner request lacks its complete, measured response.");
    }

    // A logical response can be complete while an earlier physical send still has
    // unknown usage. Both journals and the durable budget must retain that exposure.
    private static async Task VerifyCompletedRetryReservationsAsync(BenchmarkCampaign campaign, PlanningSession state, CancellationToken ct)
    {
        var session = state.Request.SessionId;
        async Task<JsonNode?> Server(string collection, string key) =>
            await campaign.Records.GetAsync(collection, state.Request.TenantId, key, BenchmarkCampaign.Author, ct) is { } row
                ? JsonNode.Parse(row.Value) : null;
        var budget = await Server(PlanningBudgetSink.Collection, session);
        if (state.Usage?.JournaledAttempts is not { Count: > 0 } attempts)
            throw new PlanningConflictException("The retained physical budget is missing.");
        var holds = JsonSerializer.SerializeToNode(state.Usage, PlanningJsonContext.Default.LLMUsageBudgetSnapshot)!["journaledAttempts"]!;
        foreach (var (key, attempt) in attempts.Where(pair => pair.Value.VerifiedUsage is null))
        {
            var split = key.LastIndexOf(":attempt:", StringComparison.Ordinal);
            if (split <= 0 || !int.TryParse(key.AsSpan(split + 9), out var number) || number < 1 || number == int.MaxValue)
                throw new PlanningConflictException("Invalid retained physical attempt identity.");
            var id = key[..split];
            var next = id + ":attempt:" + (number + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var request = await campaign.LoadAsync("planning-evaluation-requests", id, ct);
            var receipt = await campaign.LoadAsync("planning-evaluation-receipts", id, ct);
            var journal = await campaign.LoadAsync(BenchmarkHttpJournal.Collection, id, ct);
            var serverJournal = await Server(PlanningModelJournal.HttpCollection, id);
            var serverReceipt = await Server(PlanningModelJournal.Collection, session + ":" + id);
            if (budget?["estimatedCostCurrency"]?.ToString() != "EUR" || budget["releasedBeforeDispatch"]?[key] is not null ||
                attempt.ReservedEstimatedCost <= 0 || !JsonNode.DeepEquals(budget["journaledAttempts"]?[key], holds[key]) ||
                holds[next]?["verifiedUsage"] is null || !JsonNode.DeepEquals(budget["journaledAttempts"]?[next], holds[next]) ||
                request?["clientRequestId"]?.ToString() != id || !JsonNode.DeepEquals(request, await Server(PlanningModelJournal.RequestCollection, session + ":" + id)) ||
                serverJournal?["tenant"]?.ToString() != state.Request.TenantId || serverJournal["session"]?.ToString() != session ||
                serverJournal["request_hash"]?.ToString() != PlanningGraphCompiler.Fingerprint(request.ToJsonString()) ||
                journal?["cost_ceiling_eur"]?.GetValue<decimal>() is not > 0 || !JsonNode.DeepEquals(journal["transport"], serverJournal["transport"]) ||
                journal["transport"]?["Attempts"] is not JsonArray sends || sends.Count <= number || serverJournal["reserved_attempts"]?.GetValue<int>() != sends.Count ||
                sends[number - 1]?["UsageKnown"]?.GetValue<bool>() == true || sends[number]?["UsageKnown"]?.GetValue<bool>() != true ||
                sends[number]?["ProtocolComplete"]?.GetValue<bool>() != true || receipt?["usage"]?["benchmark_usage_bounded"]?.GetValue<bool>() != true ||
                serverReceipt is null || receipt["json"] is null && receipt["text"] is null ||
                new[] { "completionStatus", "text", "json", "toolCalls" }.Any(field => !JsonNode.DeepEquals(serverReceipt[field], receipt[field])))
                throw new PlanningConflictException("The completed retry, both receipts and retained physical reservation must match.");
        }
    }

    internal static void VerifyScopedBaseline(PlanningSession state, string expectedHash)
    {
        if (state.Plan is null || state.Catalog is null || state.Construction is null ||
            PlanningConstruction.Hash(state.Plan) != expectedHash)
            throw new PlanningConflictException("Scoped resumption requires the exact accepted TaskPlan and catalog.");
        var diagnostics = TaskPlanCompiler.ValidateConstruction(PlanningConstruction.Clone(state.Plan), state.Catalog,
            state.Request, state.Construction.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics;
        if (diagnostics.Any(d => d.Required))
            throw new PlanningConflictException("The accepted baseline does not compile with the current planner: " +
                string.Join(", ", diagnostics.Where(d => d.Required).Select(d => d.Code).Distinct()));
    }

    private static async Task RequireNotCancelledAsync(WebApplication app, PlanningSession state, CancellationToken ct)
    {
        if (await app.Services.GetRequiredService<GnOuGo.KeyVault.Core.Services.IKeyVaultRecordStore>().GetAsync(
            "agent-planning-cancellations-v1", state.Request.TenantId, state.Request.SessionId, EfPlanningSessionStore.Author, ct) is not null)
            throw new PlanningConflictException("Cancellation is pending; artifact revalidation or execution is forbidden.");
    }

    private static async Task RevalidateRetainedArtifactAsync(WebApplication app, BenchmarkCampaign campaign, KeyVaultBenchmarkModel model,
        PlanningSession current, JsonObject report, string[] args)
    {
        var expectedRevision = long.Parse(SchemaPortabilityCampaign.RequiredOption(args, "--expected-revision"), System.Globalization.CultureInfo.InvariantCulture);
        var expectedHash = SchemaPortabilityCampaign.RequiredOption(args, "--artifact-hash");
        var reviewed = report["session"]!.Deserialize(PlanningJsonContext.Default.PlanningSession)
            ?? throw new PlanningConflictException("No retained review-ready artifact.");
        var scenario = report["scenario"]!.ToString();
        if (scenario is not ("amazon" or "code" or "deckcraft")) throw new PlanningConflictException("This recovery requires a retained live MCP artifact.");
        await using var lease = await PlanningSessionLease.TryAcquireAsync(app.Services.GetRequiredService<IDbContextFactory<PlanningDbContext>>(),
            current.Request.TenantId, current.Request.SessionId, CancellationToken.None) ?? throw new PlanningConflictException("The retained session has another active owner.");
        var store = app.Services.GetRequiredService<IPlanningSessionStore>();
        current = await store.LoadAsync(current.Request.TenantId, current.Request.SessionId, CancellationToken.None)
            ?? throw new PlanningConflictException("The retained session disappeared.");
        await RequireNotCancelledAsync(app, current, CancellationToken.None);
        var discoveryScenario = report["oracle_version"]?.ToString() == LocalReviewQualification.Version ? LocalReviewQualification.Scenario : PublishedReviewQualification.UsesPublicationChecks(report) ? PublishedReviewQualification.Scenario : scenario;
        var adaptive = report["adaptive_runner_profile"]?.ToString() is { } captured ? new AdaptiveLiveProfile(discoveryScenario, captured) : null;
        var configurations = LiveWorkflowEvaluation.Configuration(model.McpServers, discoveryScenario, null, "Release", report["working_directory"]!.ToString(), report["browser_observation_policy"]?.ToString(), adaptive is not null, report["deckcraft_root"]?.ToString(), ServerFileDelivery.Required(report));
        if (!JsonNode.DeepEquals(LiveWorkflowEvaluation.CaptureMcpBuilds(configurations, report["source"]!.ToString()), report["mcp_builds"]))
            throw new PlanningConflictException("The original selected tool binaries changed; exact revalidation is forbidden.");
        await using var metadata = new DelegatedPlanningDiscovery(new ConfiguredMcpClientFactory(configurations), discoveryScenario,
            DelegatedDiscoveryPolicyHash(), localKindCleanup: report["kind_cleanup_profile"]?.ToString() == SlimFaasReviewProfile.CleanupProfile, adaptive: adaptive is not null, adaptiveVersion: adaptive?.ProfileVersion);
        var previousRevision = current.Revision;
        var runtime = ServerLiveArtifactValidation.Runtime(metadata, current.Request.Policy, async (state, ct) =>
        {
            await RequireNotCancelledAsync(app, state, ct);
            if (state.Revision <= previousRevision) state.Revision = previousRevision + 1;
            if (!await store.TrySaveAsync(state, previousRevision, ct)) throw new PlanningConflictException("The revalidated artifact changed concurrently.");
            previousRevision = state.Revision;
        }, adaptive);
        var restored = await ServerLiveArtifactValidation.RevalidateAsync(current, reviewed, expectedRevision, expectedHash, runtime, CancellationToken.None);
        report["approval_validation_recovery"] = new JsonObject
        {
            ["harness_source"] = SchemaPortabilityCampaign.Git("rev-parse", "HEAD"),
            ["harness_assembly"] = AssemblyEvidence(System.Reflection.Assembly.GetEntryAssembly()!),
            ["reviewed_session"] = JsonSerializer.SerializeToNode(reviewed, PlanningJsonContext.Default.PlanningSession),
            ["failed_session"] = JsonSerializer.SerializeToNode(current, PlanningJsonContext.Default.PlanningSession),
            ["restored_revision"] = restored.Revision, ["artifact_hash"] = restored.ComputeArtifactHash(),
            ["revalidated_at_utc"] = DateTimeOffset.UtcNow,
            ["model_calls_unchanged"] = restored.ModelCalls == current.ModelCalls, ["provider_dispatches"] = 0,
            ["execution_started"] = false
        };
        report["session"] = JsonSerializer.SerializeToNode(restored, PlanningJsonContext.Default.PlanningSession);
        report["result"]!["status"] = restored.Status;
        await campaign.SaveAsync("planning-evaluation-runs", report["run"]!.ToString(), report);
    }

    private static async Task ContinueSavedFormAsync(WebApplication app, HttpClient client, ServerBusinessExecution business,
        BenchmarkCampaign campaign, KeyVaultBenchmarkModel model, JsonObject previous, string previousForm, string? toolSource, long? executionTokens, long? checkpointRevision, bool unsubmitted, string? draftSha,
        string root, string workspace, bool verifyOnly)
    {
        var ct = app.Lifetime.ApplicationStopping;
        var run = previous["run"]!.GetValue<string>();
        var sessionId = previous["session_id"]!.GetValue<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (!unsubmitted && previous["execution_run_id"]?.ToString() != previousForm)
        {
            var parent = previous["execution_run_id"]?.ToString();
            var wasUnsubmitted = parent is null && previous["form_attempt"] is null && previous["execution_artifact_hash"]?.ToString() is { Length: 64 };
            if (wasUnsubmitted) parent = previous["execution_artifact_hash"]!.ToString();
            if (parent is null || !wasUnsubmitted && !Guid.TryParseExact(parent, "N", out _) || !seen.Add(parent))
                throw new PlanningConflictException("The requested predecessor is outside this form's recorded history.");
            var childKey = wasUnsubmitted ? run + "-unsubmitted-" + parent[..32] : run + "-form-" + parent;
            var child = await campaign.LoadAsync("planning-evaluation-runs", childKey, ct);
            if (child is null || child["form_attempt"]?.ToString() != childKey || child["previous_form"]?.ToString() != parent ||
                child["campaign"]?.ToString() != campaign.Id || child["run"]?.ToString() != run || child["session_id"]?.ToString() != sessionId ||
                child["saved_agent_id"]?.ToString() != previous["saved_agent_id"]?.ToString() ||
                child["execution_artifact_hash"]?.ToString() != previous["execution_artifact_hash"]?.ToString())
                throw new PlanningConflictException("The requested predecessor lacks an artifact-bound form record.");
            previous = child;
        }
        var key = unsubmitted ? run + "-unsubmitted-" + previousForm[..32] : run + "-form-" + previousForm;
        if (previous["execution_started"] is null ||
            previous["passed"]?.GetValue<bool>() != false || await campaign.LoadAsync("planning-evaluation-runs", key, ct) is not null)
            throw new PlanningConflictException("This predecessor does not identify an unused, independently observed form attempt.");
        var reviewed = previous["session"]!.Deserialize(PlanningJsonContext.Default.PlanningSession)!;
        var saved = await app.Services.GetRequiredService<PlanningSessionService>().GetAsync(sessionId, ct);
        if (reviewed.Status != PlanningStatus.FinalReview || saved is not { Status: PlanningStatus.Saved, SavedAgentId: not null } ||
            saved.Request.TenantId != "benchmark" || saved.Request.SessionId != reviewed.Request.SessionId ||
            saved.SavedAgentId != previous["saved_agent_id"]?.ToString() || saved.Yaml != reviewed.Yaml ||
            saved.ApprovedHash != reviewed.ComputeArtifactHash() || saved.ApprovedHash != previous["execution_artifact_hash"]?.ToString())
            throw new PlanningConflictException("The saved agent differs from the original reviewed artifact.");
        await RequireNotCancelledAsync(app, saved, ct);
        await using var scope = app.Services.CreateAsyncScope();
        var agent = await scope.ServiceProvider.GetRequiredService<IAgentRepository>().GetByNameAsync(saved.Request.Name, ct);
        if (agent is null || agent.Id.ToString() != saved.SavedAgentId || agent.Workflow != saved.Yaml)
            throw new PlanningConflictException("The agent currently served by the form differs from the saved artifact.");
        var originalOutput = Path.Combine(root, "artifacts/live-server-20261106", run);
        WorkflowRun? journal = null;
        JsonObject? beforeSubmission = null;
        await using var draftOwner = draftSha is null ? null :
            await LiveWorkflowEvaluation.ExecutionStore(workspace).OpenEvidenceAsync(saved.Request.TenantId, previousForm, ct);
        if (unsubmitted)
        {
            if (previousForm != saved.ApprovedHash)
                throw new PlanningConflictException("The selected saved form artifact differs from its approval.");
            beforeSubmission = await VerifyUnsubmittedFormAsync(app, campaign, previous, saved, originalOutput, ct);
        }
        else
        {
            journal = draftOwner?.Run ?? await app.Services.GetRequiredService<WorkflowRunService>().ReadAsync(previousForm, ct);
            if (journal is null || journal.RunId != previousForm || journal.TenantId != saved.Request.TenantId ||
                journal.Limits.AgentId != saved.SavedAgentId || journal.WorkflowYaml != saved.Yaml ||
                !ServerBusinessExecution.MatchesSubmittedInputs(previous["inputs"], journal.Inputs) ||
                !(checkpointRevision is { } revision
                    ? ServerBusinessExecution.CanResumeObservedExecution(journal, previous, revision)
                    : draftSha is not null ? IsSettledLocalDraft(journal, previous) : ServerBusinessExecution.FinalizedBrowserRead(journal, previous, executionTokens)))
                throw new PlanningConflictException("The prior execution has unresolved effects or lacks read-only and cleanup evidence.");
        }
        if (executionTokens is not null)
        {
            var prefix = (previous["form_attempt"]?.ToString() ?? sessionId) + "-execution:";
            if ((await campaign.OwnedKeysAsync(BenchmarkHttpJournal.Collection, ct, prefix)).Count != 0)
                throw new PlanningConflictException("The previous form has a physical inference journal. Reconcile it before amending its token allowance.");
        }
        var relative = previous["workspace_relative"]!.GetValue<string>();
        var scenario = previous["scenario"]!.GetValue<string>();
        var authorization = JsonSerializer.Deserialize(await File.ReadAllTextAsync(Path.Combine(originalOutput, "authorization.json"), ct),
            DelegatedTestJsonContext.Default.DelegatedTestAuthorization)!;
        var document = JsonSerializer.Deserialize(await File.ReadAllTextAsync(Path.Combine(originalOutput, "review.json"), ct),
            DelegatedTestJsonContext.Default.DelegatedTestReviewDocument)!;
        var authority = CreateReviewAuthority(authorization, document, campaign.Id, sessionId, scenario, workspace, previous, business);
        if (authorization.ReuseReviewedAuthority != true || saved.ApprovalReview?.Id != document.Receipt.Id)
            throw new PlanningConflictException("The saved agent lacks the reusable artifact-bound approval.");
        authority.Validate(reviewed);
        PlanningArtifactApproval.Verify(saved, authority.Receipt);
        await authority.PinAsync(campaign, ct);
        authority.PrepareAdaptiveWorkspace(run);
        var folder = Path.GetFullPath(relative, workspace);
        JsonObject? draftProof = null;
        if (draftSha is not null)
        {
            RequireSameProductionSource(previous["execution_harness_source"]!.ToString(), recheckApproval: false);
            draftProof = await VerifyDraftInferenceAsync(campaign, previous, journal!, folder, draftSha, ct);
        }
        else if (unsubmitted && scenario == "deckcraft")
        {
            var staged = DeckCraftQualification.PrepareDirectory(workspace, campaign.Id, run, requireExisting: true);
            if (Path.GetFullPath(staged) != folder || new FileInfo(Path.Combine(folder, "illustration.png")).LinkTarget is not null ||
                !Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).SequenceEqual(["illustration.png"]))
                throw new PlanningConflictException("The workspace differs from the original staged illustration.");
        }
        else if (Directory.EnumerateFileSystemEntries(folder).Any())
            throw new PlanningConflictException("The original workspace contains an output or other retained state.");
        _ = app.Services.GetRequiredService<SecureWorkflowRuntimeFactory>();
        var runtime = ServerLiveArtifactValidation.Runtime(business, saved.Request.Policy, (_, _) => Task.CompletedTask, business.Adaptive);
        var findings = await runtime.ValidateCatalogAsync(saved.Catalog!, ct);
        if (findings.Count != 0)
            throw new PlanningConflictException("The selected tool contracts changed: " + string.Join(", ", findings.Select(d => d.Code)));
        if (checkpointRevision is not null && journal is not null)
        {
            var output = Path.Combine(root, "artifacts/live-server-20261106", previous["form_attempt"]?.ToString() ?? run);
            var originalSource = (previous["execution_tool_source"] ?? previous["source"])!.GetValue<string>();
            var exactBuilds = LiveWorkflowEvaluation.CaptureMcpBuilds(LiveWorkflowEvaluation.Configuration(model.McpServers, scenario, null,
                "Release", root, previous["browser_observation_policy"]?.ToString(), business.Adaptive is not null, previous["deckcraft_root"]?.ToString(), ServerFileDelivery.Required(previous)), originalSource);
            if (!JsonNode.DeepEquals(exactBuilds, previous["mcp_builds"]))
                throw new PlanningConflictException("A checkpoint requires the original observed tool builds.");
            if (verifyOnly)
            {
                Console.WriteLine(new JsonObject { ["verified_checkpoint"] = previousForm, ["journal_revision"] = journal.Revision,
                    ["artifact_hash"] = saved.ApprovedHash, ["provider_dispatches"] = 0 }.ToJsonString());
                return;
            }
            await business.ExecuteAsync(app, client, campaign, model, reviewed, authority, previous, workspace, output, ct, saved, checkpointRevision);
            Console.WriteLine(new JsonObject { ["resumed_execution"] = previousForm, ["from_revision"] = checkpointRevision,
                ["passed"] = previous["passed"]?.DeepClone() }.ToJsonString());
            return;
        }
        var originalTools = unsubmitted || draftSha is not null;
        if (originalTools) toolSource = previous["source"]!.GetValue<string>();
        var buildRoot = originalTools ? previous["working_directory"]!.GetValue<string>() : root;
        var builds = LiveWorkflowEvaluation.CaptureMcpBuilds(LiveWorkflowEvaluation.Configuration(model.McpServers, scenario, null,
            "Release", buildRoot, previous["browser_observation_policy"]?.ToString(), business.Adaptive is not null, previous["deckcraft_root"]?.ToString(), ServerFileDelivery.Required(previous)), toolSource!);
        var originalBuilds = previous["mcp_builds"]!.AsObject();
        if (!builds.Select(p => p.Key).ToHashSet(StringComparer.Ordinal).SetEquals(originalBuilds.Select(p => p.Key)) ||
            (originalTools ? !JsonNode.DeepEquals(originalBuilds, builds) : executionTokens is null && JsonNode.DeepEquals(originalBuilds, builds)))
            throw new PlanningConflictException("Tool provenance does not match the selected form continuation.");
        if (verifyOnly)
        {
            Console.WriteLine(new JsonObject { ["verified_predecessor"] = previousForm, ["journal_revision"] = journal?.Revision, ["before_submission"] = beforeSubmission, ["finalized_draft"] = draftProof,
                ["saved_agent_id"] = saved.SavedAgentId, ["artifact_hash"] = saved.ApprovedHash, ["catalog_findings"] = 0,
                ["tool_builds"] = builds, ["execution_started"] = false, ["provider_dispatches"] = 0 }.ToJsonString());
            return;
        }
        var report = new JsonObject();
        foreach (var field in new[] { "run", "session_id", "scenario", "source", "campaign", "campaign_configuration", "provider", "model",
            "working_directory", "workspace_relative", "inputs", "max_products", "qualification_profile", "oracle_version", "workflow_readback_required",
            "adaptive_runner_profile", "browser_observation_policy", "browser_scope_approval", "workflow_model_output_limit",
            "execution_model_output_limit", "files_delivery", "verified_publication", "deckcraft_root", "planning_envelope_mode", "session" })
            report[field] = previous[field]?.DeepClone();
        report["form_attempt"] = key;
        report["previous_form"] = previousForm;
        if (journal is not null) report["previous_journal_revision"] = journal.Revision;
        if (beforeSubmission is not null) report["before_submission"] = beforeSubmission;
        if (draftProof is not null)
        {
            // Keep the original in its form evidence. The new form can only write the two reviewed workspace paths.
            var priorOutput = Path.Combine(root, "artifacts/live-server-20261106", (previous["form_attempt"] ?? previous["run"])!.ToString());
            await PreserveDraftAsync(folder, priorOutput, draftSha!, ct);
            await SettleDraftInferenceAsync(campaign, draftProof, ct);
            if (await campaign.HasUncertainRequestAsync(ct))
                throw new PlanningConflictException("Another campaign request still needs reconciliation.");
            DeckCraftQualification.PrepareDirectory(workspace, campaign.Id, run);
            report["finalized_draft"] = draftProof;
        }
        report["execution_tool_source"] = toolSource;
        if (executionTokens is not null) report["execution_total_token_amendment"] = executionTokens.Value;
        report["mcp_builds"] = builds;
        report["execution_harness_source"] = SchemaPortabilityCampaign.Git("rev-parse", "HEAD");
        report["execution_harness_assembly"] = AssemblyEvidence(System.Reflection.Assembly.GetEntryAssembly()!);
        report["execution_external_reservations_eur"] = model.RetainedExternalReservationsEur;
        report["started_utc"] = DateTimeOffset.UtcNow;
        report["result"] = new JsonObject { ["status"] = saved.Status, ["execution_correct"] = false };
        report["passed"] = false;
        // The campaign lease serializes attempts. An existing claim is never automatically reissued.
        await campaign.SaveAsync("planning-evaluation-runs", key, report, ct);
        await ServerBusinessExecution.ObserveExecutionAsync(
            token => business.ExecuteAsync(app, client, campaign, model, reviewed, authority, report, workspace,
                Path.Combine(root, "artifacts/live-server-20261106", key), token, saved),
            TimeSpan.FromMinutes(30), () => Console.Error.WriteLine("The saved form is still awaiting its terminal journal."), ct);
        Console.WriteLine(new JsonObject { ["form_attempt"] = key, ["execution_run_id"] = report["execution_run_id"]?.DeepClone(),
            ["passed"] = report["passed"]?.DeepClone() }.ToJsonString());
    }

    private static async Task<bool> ExecuteReviewedLocalAsync(WebApplication app, HttpClient client, ServerBusinessExecution? business, BenchmarkCampaign campaign, KeyVaultBenchmarkModel model, PlanningSession state,
        JsonObject report, string root, string workspace)
    {
        if (report["execution_started"] is not null) throw new PlanningConflictException("An execution-start marker forbids another execution.");
        if (await campaign.HasUncertainRequestAsync(CancellationToken.None)) throw BenchmarkCampaign.AdmissionFailure("campaign_uncertain_request_requires_recovery");
        var scenario = report["scenario"]!.ToString();
        if (scenario is not ("local" or "collections" or "amazon" or "code" or "deckcraft" or ReviewBoundaryQualification.Scenario)) throw new PlanningConflictException("Unknown reviewed execution scenario.");
        var output = Path.Combine(root, "artifacts/live-server-20261106", report["run"]!.ToString());
        Console.WriteLine(new JsonObject { ["awaiting_delegated_review"] = true, ["session_id"] = state.Request.SessionId,
            ["revision"] = state.Revision, ["artifact_hash"] = state.ComputeArtifactHash() }.ToJsonString());
        // Review files acknowledge the already generated immutable artifact. They cannot edit it.
        var authorizationPath = Path.Combine(output, "authorization.json"); var reviewPath = Path.Combine(output, "review.json");
        var contexts = app.Services.GetRequiredService<IDbContextFactory<PlanningDbContext>>();
        FileStream? acquired = null;
        if (!await ServerLiveReviewWait.WaitAsync(state,
            () => app.Services.GetRequiredService<PlanningSessionService>().GetAsync(state.Request.SessionId, CancellationToken.None),
            () => File.Exists(authorizationPath) || File.Exists(reviewPath),
            async () => File.Exists(authorizationPath) && File.Exists(reviewPath) &&
                (acquired = await PlanningSessionLease.TryAcquireAsync(contexts, state.Request.TenantId,
                    state.Request.SessionId, app.Lifetime.ApplicationStopping)) is not null,
            () => RequireNotCancelledAsync(app, state, CancellationToken.None), app.Lifetime.ApplicationStopping)) return false;
        await using var lease = acquired!;
        var latest = await app.Services.GetRequiredService<IPlanningSessionStore>().LoadAsync(state.Request.TenantId, state.Request.SessionId, CancellationToken.None);
        if (latest?.Revision != state.Revision || latest.Status != PlanningStatus.FinalReview || latest.ComputeArtifactHash() != state.ComputeArtifactHash())
            throw new PlanningConflictException("The review-ready session changed while awaiting delegated review.");
        await RequireNotCancelledAsync(app, state, CancellationToken.None);
        var authorization = JsonSerializer.Deserialize(await File.ReadAllTextAsync(Path.Combine(output, "authorization.json")), DelegatedTestJsonContext.Default.DelegatedTestAuthorization)!;
        var document = JsonSerializer.Deserialize(await File.ReadAllTextAsync(Path.Combine(output, "review.json")), DelegatedTestJsonContext.Default.DelegatedTestReviewDocument)!;
        var authority = CreateReviewAuthority(authorization, document, campaign.Id, state.Request.SessionId, scenario, workspace, report, business);
        authority.Validate(state); await authority.PinAsync(campaign, CancellationToken.None);
        if (business is not null)
        {
            await lease.DisposeAsync();
            await ServerBusinessExecution.ObserveExecutionAsync(
                token => business.ExecuteAsync(app, client, campaign, model, state, authority, report, workspace, output, token),
                TimeSpan.FromMinutes(30), () => Console.Error.WriteLine("Warning: execution exceeded 30 minutes. Waiting for the Server journal and cleanup."),
                app.Lifetime.ApplicationStopping);
            return true;
        }
        var sourceRoot = report["working_directory"]!.ToString();
        var metadataConfigurations = scenario is "amazon" or "code"
            ? LiveWorkflowEvaluation.Configuration(model.McpServers, scenario, null, "Release", sourceRoot, report["browser_observation_policy"]?.ToString()) : null;
        if (metadataConfigurations is not null && !JsonNode.DeepEquals(LiveWorkflowEvaluation.CaptureMcpBuilds(metadataConfigurations, report["source"]!.ToString()), report["mcp_builds"]))
            throw new PlanningConflictException("The frozen selected tools changed before approval.");
        await using var metadata = metadataConfigurations is null ? null : new DelegatedPlanningDiscovery(
            new ConfiguredMcpClientFactory(metadataConfigurations), scenario, DelegatedDiscoveryPolicyHash());
        var previousRevision = state.Revision;
        var runtime = ServerLiveArtifactValidation.Runtime(metadata, state.Request.Policy, async (s, ct) => {
            await RequireNotCancelledAsync(app, s, ct);
            if (s.Revision <= previousRevision) s.Revision = previousRevision + 1;
            if (!await app.Services.GetRequiredService<IPlanningSessionStore>().TrySaveAsync(s, previousRevision, ct)) throw new PlanningConflictException("The reviewed Server artifact changed.");
            previousRevision = s.Revision;
        });
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, authority.Command(), new DelegatedTestReviewAuthority.Runtime(runtime, authority), CancellationToken.None);
        PlanningArtifactApproval.Verify(state, authority.Receipt);
        if (state.Status != PlanningStatus.Approved) throw new PlanningConflictException("Artifact-bound delegated approval failed.");
        report["session"] = JsonSerializer.SerializeToNode(state, PlanningJsonContext.Default.PlanningSession);
        report["execution_artifact_hash"] = state.ComputeArtifactHash();
        report["review_origin"] = "delegated_test_reviewed";
        await campaign.SaveAsync("planning-evaluation-runs", report["run"]!.ToString(), report);
        await RequireNotCancelledAsync(app, state, CancellationToken.None);
        await lease.DisposeAsync(); // The execution journal owns effects after the approval transition.
        var compiled = new WorkflowCompiler().Compile(WorkflowParser.Parse(state.Yaml!));
        if (scenario is "local" or "collections" or ReviewBoundaryQualification.Scenario)
        {
            report["execution_harness_source"] ??= report["source"]?.DeepClone();
            report["execution_started"] = DateTimeOffset.UtcNow;
            await campaign.SaveAsync("planning-evaluation-runs", report["run"]!.ToString(), report);
            var variants = new JsonArray();
            foreach (var variant in scenario == "local" ? new[] { "nominal" } : new[] { "nominal", "alternate" })
            {
                using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var engine = new WorkflowEngine { HumanInputProvider = new DelegatedTestReviewAuthority.Input(campaign, state.Request.SessionId, authority) };
                var inputs = scenario == "local" ? new JsonObject() : scenario == ReviewBoundaryQualification.Scenario
                    ? ReviewBoundaryQualification.Inputs(variant) : PlanningBenchmarkCases.Inputs("collections", variant);
                var result = await engine.ExecuteAsync(compiled.Workflows[compiled.Entrypoint!], inputs, cancellation.Token);
                var correct = scenario == "local" ? NativeOutputOracle(result.Success, result.Outputs) :
                    scenario == ReviewBoundaryQualification.Scenario ? ReviewBoundaryQualification.Outputs(result.Success, result.Outputs, variant) &&
                        ReviewBoundaryQualification.Artifact(state.Plan, state.Catalog).Count == 0 :
                    new PlanningBenchmarkCases.Environment("collections", variant).Verify(result) &&
                    SyntheticArtifactOracle.Validate("collections", state.Plan, state.Catalog).Count == 0;
                variants.Add(new JsonObject { ["variant"] = variant, ["success"] = result.Success, ["outputs"] = result.Outputs?.DeepClone(), ["oracle_passed"] = correct });
            }
            var boundary = scenario == ReviewBoundaryQualification.Scenario ? ReviewBoundaryQualification.Evidence(state) : null;
            var passed = variants.All(v => v!["oracle_passed"]!.GetValue<bool>()) && (boundary is null || boundary["observed"]!.GetValue<bool>());
            if (boundary is not null) report["unchanged_plan_review"] = boundary;
            report["execution"] = new JsonObject { ["success"] = passed, ["variants"] = variants, ["provider_dispatches"] = 0 };
            report["oracle"] = new JsonObject { ["version"] = scenario == "local" ? "native-result42-v1" : scenario == ReviewBoundaryQualification.Scenario ? ReviewBoundaryQualification.Version : "collections-native-variants-v1", ["independent"] = true, ["passed"] = passed };
        }
        else
        {
            model.CaptureTokenPolicy(state.Request);
            await using var proxy = await CampaignInferenceProxy.StartAsync(model, state.Request.SessionId,
                report["sdk_chat_tools_reasoning_effort"]?.GetValue<string>(), report["sdk_wire_api"]?.GetValue<string>());
            var configurations = LiveWorkflowEvaluation.Configuration(model.McpServers, scenario, proxy.Endpoint, "Release", sourceRoot, report["browser_observation_policy"]?.ToString());
            if (scenario == "code") CampaignInferenceProxy.ConfigureWireApi(configurations["GnOuGo.GithubCopilot.Mcp"], model.Provider, report["sdk_wire_api"]?.GetValue<string>());
            var builds = LiveWorkflowEvaluation.CaptureMcpBuilds(configurations, report["source"]!.ToString());
            if (!JsonNode.DeepEquals(builds, report["mcp_builds"])) throw new PlanningConflictException("The frozen execution tools changed after generation.");
            var human = new DelegatedTestReviewAuthority.Input(campaign, state.Request.SessionId, authority);
            await using var transport = new ConfiguredMcpClientFactory(configurations, human, model.Provider, model.Model);
            report["events"] = new JsonArray();
            async Task Save() => await campaign.SaveAsync("planning-evaluation-runs", report["run"]!.ToString(), report);
            var observed = new LiveWorkflowEvaluation.ObservedMcp(transport, async e => {
                report["events"]!.AsArray().Add(e);
                if (scenario == "code") await LiveCodeEvidence.ObserveCheckoutAsync(workspace, report);
                await Save();
            }, authority, scenario);
            foreach (var server in configurations.Keys) _ = await (await observed.GetClientAsync(server, CancellationToken.None)).ListToolsAsync(CancellationToken.None);
            if (scenario == "code") proxy.RequireSdkAdmission(configurations);
            var options = app.Services.GetRequiredService<LLMRuntimeOptionsStore>().Current;
            var engine = new WorkflowEngine { McpClientFactory = observed, HumanInputProvider = human,
                LLMClient = new LiveWorkflowEvaluation.ExecutionModel(model, state.Request.SessionId), LLMCapabilities = model,
                ModelUsageCostEstimator = new ModelMetadataUsageCostEstimator(options), RunStore = LiveWorkflowEvaluation.ExecutionStore(workspace),
                LLMUsageBudget = LiveWorkflowEvaluation.ModelBudget("execute", state.Request),
                LlmDefaults = new() { Provider = model.Provider, Model = model.Model },
                Limits = new() { TenantId = "benchmark", RunId = state.Request.SessionId, AgentId = campaign.Id + "-" + scenario, MaxMappingInputTokens = 96000 } };
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(30));
            report["execution_started"] = DateTimeOffset.UtcNow; await Save();
            proxy.ExecutionEnabled = true;
            try
            {
                var result = await engine.ExecuteAsync(compiled.Workflows[compiled.Entrypoint!], report["inputs"]!.DeepClone(), cancellation.Token);
                report["execution"] = new JsonObject { ["success"] = result.Success, ["outputs"] = result.Outputs?.DeepClone(), ["error"] = result.Error is null ? null : JsonSerializer.SerializeToNode(result.Error) };
            }
            finally { proxy.ExecutionEnabled = false; await Save(); }
            report["oracle"] = await LiveWorkflowOracles.VerifyAsync(scenario, workspace, report, observed, observed.ProbeBrowserClosureAsync);
        }
        var accepted = report["oracle"]!["passed"]!.GetValue<bool>();
        report["result"]!["execution_correct"] = accepted; report["result"]!["execution_status"] = "completed";
        report["passed"] = accepted;
        report["planning_finished_utc"] ??= report["finished_utc"]?.DeepClone();
        report["finished_utc"] = DateTimeOffset.UtcNow;
        await campaign.SaveAsync("planning-evaluation-runs", report["run"]!.ToString(), report);
        Console.WriteLine(new JsonObject { ["session_id"] = state.Request.SessionId, ["execution_success"] = report["execution"]!["success"]!.DeepClone(), ["oracle_passed"] = accepted }.ToJsonString());
        if (!accepted) Environment.ExitCode = 1;
        return true;
    }

    internal static bool NativeOutputOracle(bool success, JsonNode? result) => success && result is JsonObject outputs && outputs.Count == 1 &&
        outputs["result"] is JsonValue value && value.GetValueKind() == JsonValueKind.Number &&
        decimal.TryParse(value.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) && number == 42m;

    internal static async Task VerifyFrontendAsync(WebApplication app, string root, string url, string run, CancellationToken ct)
    {
        using var process = StartObserver(app, root, url, null, run);
        // This deadline covers startup, sign-in, two independent asset requests,
        // both interactive checks and closing the browser. The observer also bounds its readiness checks.
        try { await process.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromMinutes(4), ct); }
        catch (TimeoutException)
        {
            throw new PlanningConflictException(
                "The frontend readiness browser did not complete and exit within four minutes, before session creation or model admission.",
                "frontend_not_ready");
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        if (process.ExitCode != 0) throw new PlanningConflictException(
            "Agent.Server frontend readiness failed before session creation or provider admission. Build ClientApp (pnpm run build), verify /ui/app.js and /ui/app.css, and inspect the browser readiness artifacts.",
            "frontend_not_ready");
    }
    private static JsonArray SafeLaunchArguments()
    {
        var command = Environment.GetCommandLineArgs(); var result = new JsonArray();
        var safeValue = false;
        for (var i = 0; i < command.Length; i++)
        {
            var value = command[i];
            if (i == 0) result.Add(value);
            else if (value.StartsWith("--", StringComparison.Ordinal))
            {
                safeValue = value is "--schema-portability" or "--run" or "--case" or "--model" or "--campaign-configuration" or "--workspace" or "--campaign" or "--retained-external-reservations-eur" or "--server-phase-policy" or "--financial-forecast-mode" or "--sdk-chat-tools-reasoning" or "--sdk-wire-api" or "--amazon-scope-approval";
                result.Add(safeValue ? value : "[unrecorded option]");
            }
            else { result.Add(safeValue ? value : "[withheld]"); safeValue = false; }
        }
        return result;
    }
    private static JsonObject AssemblyEvidence(System.Reflection.Assembly assembly) => new() {
        ["path"] = assembly.Location, ["sha256"] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(assembly.Location))) };

    internal static Process StartObserver(WebApplication app, string root, string url, string? id, string run, string? agent = null, JsonObject? inputs = null, bool awaitPlanningClarification = false, bool awaitScopedRevision = false, int fileDownloads = 0, string? outputDirectory = null)
    {
        var module = Environment.GetEnvironmentVariable("PLAYWRIGHT_MODULE_PATH") ?? Path.Combine(AppContext.BaseDirectory, "tools/GnOuGo.Browser.Mcp/.playwright/package/index.mjs");
        if (!File.Exists(module)) throw new PlanningConflictException("The staged Playwright module is missing; build bundled browser tools before live qualification.", "frontend_not_ready");
        var output = outputDirectory ?? Path.Combine(root, "artifacts/live-server-20261106", run);
        Directory.CreateDirectory(output);
        var start = new ProcessStartInfo("node") { UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = root };
        start.ArgumentList.Add(Path.Combine(root, "scripts/observe-live-planning.mjs")); start.Environment["PLAYWRIGHT_MODULE_PATH"] = module;
        var process = Process.Start(start)!;
        var launch = app.Services.GetRequiredService<LocalOperatorBootstrap>().CreateLaunchAddress(new Uri(url));
        string Redact(string value) => value.Replace(launch.AbsoluteUri, "[protected bootstrap]", StringComparison.Ordinal)
            .Replace(launch.Fragment[1..], "[redacted]", StringComparison.Ordinal);
        // Drain both pipes; authority-bearing browser input is never logged, including on child failure.
        _ = Task.Run(async () => await File.WriteAllTextAsync(Path.Combine(output, agent is not null ? "execution-form.stdout.log" : id is null ? "readiness.stdout.log" : "observer.stdout.log"), Redact(await process.StandardOutput.ReadToEndAsync())));
        _ = Task.Run(async () => await File.WriteAllTextAsync(Path.Combine(output, agent is not null ? "execution-form.stderr.log" : id is null ? "readiness.stderr.log" : "observer.stderr.log"), Redact(await process.StandardError.ReadToEndAsync())));
        process.StandardInput.Write(JsonSerializer.Serialize(new { launch = launch.AbsoluteUri, url = url.TrimEnd('/'), session = id, output, agent, inputs, awaitPlanningClarification, awaitScopedRevision, fileDownloads, mode = agent is not null ? "execute" : id is null ? "readiness" : "observe" }));
        process.StandardInput.Close(); return process;
    }
    internal sealed class QualificationCancellation(string run) : IPlanningCancellationPolicy
    {
        internal JsonObject? Reproduction { get; private set; }

        public bool ShouldCancel(PlanningSession state)
        {
            if (state.Request.TenantId != "benchmark" || state.Request.Name != run ||
                state.Status != PlanningStatus.Generating || state.PendingCall is not null ||
                !PlanningOptimizationThresholds.RepeatsAdvisory(state) ||
                state.Construction?.Limits.MaxNonProductiveModelCalls is not (> 0 and var target) ||
                state.Construction.Compact?.Progress is not { } progress || progress.NonProductiveModelCalls < target ||
                state.Usage is not { UncertainCalls: 0, JournaledAttempts: { Count: > 0 } journal } ||
                journal.Values.Any(attempt => attempt.VerifiedUsage is null)) return false;
            var (period, calls) = PlanningProgress.RepeatedCycle(state);
            if (period == 0 || calls < 2 * period || calls < Math.Max(3, target)) return false;
            var attempts = state.StrategyAttempts!.TakeLast(calls).ToArray();
            if (attempts.Any(a => a["requestId"]?.ToString() is not { } id ||
                !journal.ContainsKey(id + ":attempt:1"))) return false;
            Reproduction = new JsonObject
            {
                ["revision"] = state.Revision, ["period"] = period, ["calls"] = calls,
                ["planHash"] = PlanningConstruction.Hash(state.Plan), ["usefulState"] = attempts[^1]["usefulState"]!.DeepClone(),
                ["decisions"] = new JsonArray(attempts.Select(a => (JsonNode)new JsonObject
                {
                    ["phase"] = a["phase"]?.DeepClone(), ["identity"] = a["identity"]!.DeepClone(),
                    ["requestHash"] = PlanningGraphCompiler.Fingerprint(a["requestId"]!.ToString())
                }).ToArray())
            };
            return true;
        }
    }

    private sealed class CampaignClient(KeyVaultBenchmarkModel model, IPlanningSessionStore sessions,
        LlmTraceCapture capture, LLMRuntimeOptionsStore options) : IPlanningFirstAttemptAdmission, IPlanningPreDispatchEvidence
    {
        public Task<bool> IsUnsentAsync(PlanningRequest owner, LLMRequest issued, CancellationToken ct) =>
            model.IsUnsentAsync(owner, issued, ct);

        public Task<LLMResponse> CallAsync(LLMRequest request, CancellationToken ct) => InvokeAsync(request, null, ct);

        public Task<LLMResponse> CallWithAdmissionAsync(LLMRequest request, Func<CancellationToken, Task> reserve, CancellationToken ct)
            => InvokeAsync(request, reserve, ct);

        private async Task<LLMResponse> InvokeAsync(LLMRequest request, Func<CancellationToken, Task>? reserve, CancellationToken ct)
        {
            using var invocation = LiveStageTiming.Source.StartActivity("server_model_invocation");
            var id = request.ClientRequestId?.Split(':')[0] ?? throw new PlanningConflictException("A captured Server request identity is required.");
            PlanningSession state;
            using (LiveStageTiming.Source.StartActivity("recover_server_session"))
                state = await sessions.LoadAsync("benchmark", id, ct) ?? throw new PlanningConflictException("No owned live Server session.");
            return await capture.CallAsync(request, options.Current, (r, token) => model.CallServerPlanningAsync(r, state, token, reserve), ct);
        }
    }
    internal static string DelegatedDiscoveryPolicyHash() =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(typeof(DelegatedTestReviewAuthority).Assembly.Location)));

    internal sealed class DelegatedPlanningDiscovery(IMcpClientFactory inner, string scenario, string policyHash,
        Func<CancellationToken, Task<IMcpClientFactory>>? hostLookupFactory = null, Func<string, JsonNode?, bool>? authorizedAgentCall = null,
        bool localKindCleanup = false, bool adaptive = false, string? adaptiveVersion = null)
        : IMcpClientFactory, IMcpSourceConfigurationFingerprint, IAsyncDisposable
    {
        private readonly LiveWorkflowEvaluation.ObservedMcp _filtered = new(inner, _ => Task.CompletedTask, discoveryScenario: scenario, localKindCleanup: localKindCleanup);
        private const string AgentServer = "GnOuGo.Agent.Mcp";
        public IReadOnlyList<McpServerMetadata> ServerMetadata => _filtered.ServerMetadata.Where(s => s.Name != AgentServer).ToArray();
        public string SourceConfigurationFingerprint(string serverName) => inner is IMcpSourceConfigurationFingerprint source
            ? PlanningGraphCompiler.Fingerprint(source.SourceConfigurationFingerprint(serverName) + "\ndelegated-planning-discovery-v1\n" + scenario + "\n" + policyHash
                + (adaptive ? "\n" + (adaptiveVersion ?? AdaptiveLiveProfile.Version) : "")
                + (localKindCleanup && serverName is "GnOuGo.Cmd.Mcp" or "GnOuGo.GithubCopilot.Mcp" ? "\n" + SlimFaasReviewProfile.CleanupProfile : ""))
            : throw new InvalidOperationException("Delegated discovery requires an exact configured source fingerprint.");
        public async Task<IMcpSession> GetClientAsync(string serverName, CancellationToken ct)
        {
            if (serverName != AgentServer || hostLookupFactory is null)
                return new ReadOnlySession(serverName == AgentServer ? await inner.GetClientAsync(serverName, ct) : await _filtered.GetClientAsync(serverName, ct));
            var factory = await hostLookupFactory(ct);
            if (factory is not IAsyncDisposable owner) throw new InvalidOperationException("The host lookup transport must have an owned lifetime.");
            try { return new ReadOnlySession(await factory.GetClientAsync(serverName, ct), owner, authorizedAgentCall); }
            catch { await owner.DisposeAsync(); throw; }
        }
        public ValueTask DisposeAsync() => inner is IAsyncDisposable owned ? owned.DisposeAsync() : ValueTask.CompletedTask;
        private sealed class ReadOnlySession(IMcpSession inner, IAsyncDisposable? owner = null, Func<string, JsonNode?, bool>? allowAgentCall = null) : IMcpSession
        {
            public string ServerName => inner.ServerName;
            public Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(CancellationToken ct) => ServerName == AgentServer
                ? Task.FromResult<IReadOnlyList<McpToolInfo>>([]) : inner.ListToolsAsync(ct);
            public Task<IReadOnlyList<McpResourceInfo>> ListResourcesAsync(CancellationToken ct) => ServerName == AgentServer
                ? Task.FromResult<IReadOnlyList<McpResourceInfo>>([]) : inner.ListResourcesAsync(ct);
            public Task<IReadOnlyList<McpPromptInfo>> ListPromptsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<McpPromptInfo>>([]);
            public Task<McpGetPromptResult> GetPromptAsync(string promptName, JsonNode? arguments, CancellationToken ct)
                => throw new InvalidOperationException("Delegated planning permits metadata discovery only.");
            public Task<McpCallResult> CallToolAsync(string toolName, JsonNode? arguments, CancellationToken ct)
                => ServerName == AgentServer && (toolName == "agent_get_by_name" && arguments is JsonObject { Count: 1 } value &&
                   value["name"] is JsonValue name && name.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) || allowAgentCall?.Invoke(toolName, arguments) == true)
                    ? inner.CallToolAsync(toolName, arguments, ct)
                    : throw new InvalidOperationException("Business tools require the later artifact-bound delegated execution; only the host agent-name lookup is permitted before planning.");
            public ValueTask DisposeAsync() => owner is null ? inner.DisposeAsync() : owner.DisposeAsync();
        }
    }
    private sealed class RetainedDiscoveryGuard(BenchmarkCampaign campaign) : IPlanningDiscoveryRecoveryGuard
    {
        public Task VerifyAsync(PlanningSession session, CancellationToken ct) => campaign.RequireRunNotRetainedAsync(session.Request.SessionId, ct);
    }

}
