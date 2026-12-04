using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;
using GnOuGo.KeyVault.Core.Services;
using GnOuGo.Workspace;

internal static class SchemaPortabilityCampaign
{
    internal static async Task WriteFinancialAuditAsync(BenchmarkCampaign campaign, TextWriter output, CancellationToken ct)
    {
        var authorization = await campaign.LoadAsync("planning-evaluation-configuration", "spending-authorization", ct);
        var closure = await campaign.LoadAsync("planning-evaluation-configuration", "spending-closure", ct);
        var audit = new JsonObject { ["campaign"] = campaign.Id, ["ceilingEur"] = await campaign.CostCeilingAsync(ct),
            ["spendingClosed"] = closure is not null,
            ["ceilingSource"] = authorization is null ? "code_default_50_eur" : "persisted_spending_authorizations",
            ["ceilingHistory"] = new JsonArray((authorization?["history"]?.AsArray() ?? []).Select(entry => (JsonNode)new JsonObject {
                ["previousCeilingEur"] = entry?["previous_ceiling_eur"]?.DeepClone(), ["ceilingEur"] = entry?["ceiling_eur"]?.DeepClone(),
                ["authorizedAtUtc"] = entry?["authorized_at"]?.DeepClone(), ["authorizationHash"] = PlanningGraphCompiler.Fingerprint(entry?["authorization"]?.ToString() ?? "") }).ToArray()),
            ["accounting"] = await BenchmarkHttpJournal.AccountingAsync(campaign, ct: ct, includeSessions: true),
            ["retainedApplicationReservationsEur"] = null,
            ["globallyAvailableFunding"] = null, ["fundingLimitation"] = "External session pricing and lost historical ledger evidence are not established by this campaign-only read.",
            ["modelDispatches"] = 0, ["historicalChanges"] = false };
        try
        {
            audit["retainedApplicationReservationsEur"] = await campaign.RetainedApplicationReservationsAsync(ct);
        }
        catch (WorkflowRuntimeException ex) when (ex.Code == ErrorCodes.LlmBudgetUnverifiable && ex.Details?["reason"] is JsonValue reason)
        {
            audit["applicationReservationFailure"] = reason.DeepClone();
            output.WriteLine(audit.ToJsonString());
            throw;
        }
        output.WriteLine(audit.ToJsonString());
    }

    internal static string MeasurementManifest(PlanningRequest request, bool comparison = false)
    {
        var paths = new[] { "tests/Shared/PlanningBenchmarkCases.cs", "tests/Shared/PlanningCorpus.cs", "tests/Shared/PlanningBenchmarkMeasurements.cs",
            "tests/GnOuGo.Agent.Planning.Benchmark/Program.cs", "tests/GnOuGo.Agent.Planning.Benchmark/LocalExecutionCases.cs",
            "tests/GnOuGo.Agent.Planning.Benchmark/SyntheticArtifactOracle.cs",
            "tests/GnOuGo.Agent.Planning.Benchmark/LiveWorkflowOracles.cs",
            "tests/GnOuGo.Agent.Planning.Benchmark/LiveWorkflowOracles.AmazonObservedRedirects.cs",
            "tests/GnOuGo.Agent.Planning.Benchmark/AmazonObservedRedirectPolicy.cs", "tests/GnOuGo.Agent.Planning.Benchmark/KeyVaultBenchmarkModel.cs" };
        var material = new JsonObject { ["files"] = new JsonObject(paths.Select(path => new KeyValuePair<string, JsonNode?>(path,
                JsonValue.Create(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))))))) };
        if (!comparison)
        {
            material["generation"] = JsonSerializer.SerializeToNode(request, PlanningJsonContext.Default.PlanningRequest)!["generation"]!.DeepClone();
            material["calls"] = request.MaxModelCalls; material["repairs"] = request.MaxReplanAttempts;
            material["planning_format"] = 11;
            material["construction_configuration"] = GnOuGo.Planning.Examples.PlanningBenchmarkMeasurements.Configuration(request);
        }
        return PlanningGraphCompiler.Fingerprint(material.ToJsonString());
    }
    internal const string Collection = "planning-schema-portability";
    public static async Task RunAsync(string[] args)
    {
        var phase = args.ElementAtOrDefault(1) ?? "inspect";
        // Prove the response channel before creating a live run or admitting paid work.
        // Echoing this challenge grants no approval for later external operations.
        if (ServerLiveDiagnostics.RequiresInteraction(args))
            await LiveWorkflowEvaluation.RequireConsolePreflightAsync();
        var root = Path.GetFullPath(Option(args, "--workspace") ?? GnOuGoWorkspace.ResolveDefaultWorkingDirectory());
        var records = KeyVaultBenchmarkModel.WorkspaceRecords(root);
        var campaignId = Option(args, "--campaign") ?? throw new ArgumentException("Supply a new --campaign.");
        var campaign = new BenchmarkCampaign(records, campaignId);
        if (phase is "resolve-unsent-server-request" or "resolve-expired-unsent-server-request")
        {
            await ServerLiveDiagnostics.ResolveUnsentAsync(campaign, root, RequiredOption(args, "--run"),
                RequiredOption(args, "--request-id"), long.Parse(RequiredOption(args, "--expected-revision"),
                    System.Globalization.CultureInfo.InvariantCulture), RequiredOption(args,
                        phase == "resolve-expired-unsent-server-request" ? "--expected-plan" : "--expected-evidence"),
                expired: phase == "resolve-expired-unsent-server-request");
            return;
        }
        if (phase == "inspect-http-request")
        {
            Console.WriteLine((await BenchmarkHttpJournal.InspectRequestAsync(campaign, RequiredOption(args, "--request-id"), CancellationToken.None)).ToJsonString());
            return;
        }
        if (phase == "inspect-stored-chat")
        {
            using var captured = await KeyVaultBenchmarkModel.CreateAsync("OpenAi", RequiredOption(args, "--model"), campaign, root,
                CancellationToken.None, campaignConfiguration: RequiredOption(args, "--campaign-configuration"));
            Console.WriteLine((await captured.InspectStoredChatAsync(RequiredOption(args, "--request-id"), CancellationToken.None)).ToJsonString());
            return;
        }
        if (phase == "server-live-funding")
        {
            await ServerLiveFundingEvidence.RunAsync(args, campaign, records, root);
            return;
        }
        if (phase == "retained-capture-inspect")
        {
            await RetainedCaptureReview.RunAsync(null, campaign, root, RequiredOption(args, "--run"), RequiredOption(args, "--execution"),
                RequiredOption(args, "--source-step"), CancellationToken.None);
            return;
        }
        if (phase == "financial-audit")
        {
            await WriteFinancialAuditAsync(campaign, Console.Out, CancellationToken.None);
            return;
        }
        if (phase == "inspect-configuration")
        {
            var original = await campaign.LoadAsync("planning-evaluation-configuration", "configuration")
                ?? throw new PlanningConflictException("No existing campaign configuration.");
            Console.WriteLine(new JsonObject { ["configuration_hash"] = PlanningGraphCompiler.Fingerprint(original.ToJsonString()),
                ["provider"] = original["provider"]?.DeepClone(), ["model"] = original["model"]?.DeepClone() }.ToJsonString());
            return;
        }
        if (phase is "register-configuration" or "inspect-deployment")
        {
            var apply = args.Contains("--apply", StringComparer.Ordinal);
            var registrationLease = Path.Combine(root, ".GnOuGo", "data", "planning-evaluation", campaignId + ".lock");
            await using var registration = apply ? new FileStream(registrationLease, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None) : null;
            if (apply && Git("status", "--porcelain").Length != 0)
                throw new PlanningConflictException("Commit the registration harness before applying the authorized model amendment.");
            using var proposed = await KeyVaultBenchmarkModel.CreateAsync("OpenAi", RequiredOption(args, "--model"), campaign, root,
                CancellationToken.None, pinConfiguration: false);
            var readiness = await proposed.ReadinessAsync(CancellationToken.None);
            if (phase == "inspect-deployment")
            {
                var selectedId = Option(args, "--campaign-configuration");
                var selected = selectedId is null ? null : await campaign.LoadAsync("planning-evaluation-configuration", "configuration:" + selectedId);
                var original = selectedId is null ? await campaign.LoadAsync("planning-evaluation-configuration", "configuration") : selected?["configuration"] as JsonObject;
                var current = proposed.CampaignConfiguration();
                var checks = selectedId is null ? null : await campaign.CheckConfigurationSelectionAsync(selectedId, current, proposed.ConfigurationFingerprint, CancellationToken.None);
                var oldEndpoint = original?["endpoint"]?.ToString(); var newEndpoint = current["endpoint"]?.ToString();
                Console.WriteLine(new JsonObject { ["readiness"] = readiness, ["compared_configuration"] = selectedId ?? "original",
                    ["selection_checks"] = checks?.ToJson(), ["configuration_sources"] = proposed.ConfigurationSources.DeepClone(),
                    ["differences"] = BenchmarkCampaign.ConfigurationDifferences(original, current),
                    ["host_fingerprint_matches"] = checks?.HostFingerprintMatches,
                    ["metadata_fingerprint_matches"] = selected is null ? null : selected["declared_metadata_hash"]?.ToString() == readiness["declared_metadata_hash"]?.ToString(),
                    ["historical_host_options_available"] = false, ["historical_configuration_available"] = original is not null,
                    ["endpoint_matches"] = original is null ? null : oldEndpoint == newEndpoint,
                    ["endpoint_differs_only_by_trailing_slash"] = original is null ? null : oldEndpoint?.TrimEnd('/') == newEndpoint?.TrimEnd('/') }.ToJsonString());
                return;
            }
            KeyVaultBenchmarkModel.RequireReady(readiness);
            if (readiness["structured_output_supported"]?.GetValue<bool>() != true || readiness["medium_reasoning_supported"]?.GetValue<bool>() != true)
                throw BenchmarkCampaign.AdmissionFailure("required_structured_output_or_reasoning_unavailable");
            int? Version(string option) => Option(args, option) is { } value
                ? int.Parse(value, System.Globalization.CultureInfo.InvariantCulture) : null;
            var gitFrom = Version("--previous-git-token-version");
            var gitTo = Version("--current-git-token-version");
            var credentialAmendment = args.Contains("--github-credential-amendment", StringComparer.Ordinal);
            if ((gitFrom.HasValue || gitTo.HasValue) && !credentialAmendment)
                throw new PlanningConflictException("Bundled Git token versions require a GitHub credential amendment.");
            var amendment = await campaign.RegisterConfigurationAsync(proposed.CampaignConfiguration(), proposed.ConfigurationFingerprint,
                readiness["declared_metadata_hash"]!.ToString(), RequiredOption(args, "--expected-configuration"),
                RequiredOption(args, "--authorization"), apply, CancellationToken.None,
                apply ? RequiredOption(args, "--expected-amendment") : null,
                captureCurrentSettings: args.Contains("--capture-current-settings", StringComparer.Ordinal),
                reasoningCapabilityProof: args.Contains("--reasoning-capability-amendment", StringComparer.Ordinal)
                    ? await proposed.ReasoningCapabilityProofAsync(RequiredOption(args, "--previous-configuration-id"),
                        RequiredOption(args, "--previous-reasoning-efforts").Split(','), CancellationToken.None) : null,
                streamingTransportProof: args.Contains("--streaming-transport-amendment", StringComparer.Ordinal)
                    ? await proposed.StreamingTransportProofAsync(RequiredOption(args, "--previous-configuration-id"), CancellationToken.None) : null,
                sdkTransportProof: args.Contains("--sdk-transport-amendment", StringComparer.Ordinal)
                    ? await proposed.SdkTransportProofAsync(RequiredOption(args, "--previous-configuration-id"),
                        RequiredOption(args, "--previous-sdk-transport"), CancellationToken.None) : null,
                githubCredentialProof: credentialAmendment
                    ? await proposed.GithubCredentialProofAsync(root, RequiredOption(args, "--previous-configuration-id"),
                        int.Parse(RequiredOption(args, "--previous-credential-version"), System.Globalization.CultureInfo.InvariantCulture),
                        int.Parse(RequiredOption(args, "--current-credential-version"), System.Globalization.CultureInfo.InvariantCulture),
                        CancellationToken.None, gitFrom, gitTo) : null);
            // Full deployment configuration stays encrypted in the campaign.
            // The exact hash identifies the preview without logging URL secrets.
            if (amendment["material"]?["credential_rotation_proof"] is JsonObject proof)
                amendment["credential_rotation_proof"] = proof.DeepClone();
            amendment.Remove("material");
            amendment["provider"] = proposed.Provider; amendment["model"] = proposed.Model;
            amendment["endpoint_hash"] = PlanningGraphCompiler.Fingerprint(proposed.CampaignConfiguration()["endpoint"]!.ToString());
            amendment["host_configuration_hash"] = proposed.ConfigurationFingerprint;
            amendment["authorization"] = RequiredOption(args, "--authorization");
            amendment["readiness"] = readiness;
            Console.WriteLine(amendment.ToJsonString());
            return;
        }
        if (phase == "inspect-retention-originals")
        {
            Console.WriteLine((await campaign.InspectRetentionOriginalsAsync(Option(args, "--run-collection") ?? Collection,
                Option(args, "--run-key") ?? throw new ArgumentException("Supply the exact --run-key."),
                Option(args, "--request-id") ?? throw new ArgumentException("Supply the exact --request-id."))).ToJsonString());
            return;
        }
        if (phase == "inspect-retention-authorizations")
        {
            Console.WriteLine((await campaign.InspectRetentionAuthorizationsAsync()).ToJsonString());
            return;
        }
        if (phase == "retain-uncertain-request" && !args.Contains("--apply", StringComparer.Ordinal))
        {
            Console.WriteLine((await campaign.InspectPermanentRetentionAsync(
                Option(args, "--run-collection") ?? Collection,
                Option(args, "--run-key") ?? throw new ArgumentException("Supply the exact --run-key."),
                Option(args, "--request-id") ?? throw new ArgumentException("Supply the exact --request-id."),
                CancellationToken.None, Option(args, "--retention-kind"), root, Option(args, "--sdk-api-version"))).ToJsonString());
            return;
        }
        if (phase == "provider-readiness")
        {
            using var configured = await KeyVaultBenchmarkModel.CreateAsync("OpenAi", RequiredOption(args, "--model"), campaign, root, CancellationToken.None,
                pinConfiguration: false, campaignConfiguration: RequiredOption(args, "--campaign-configuration"));
            var readiness = await configured.ReadinessAsync(CancellationToken.None);
            Console.WriteLine(readiness.ToJsonString());
            Console.WriteLine((await campaign.InspectAsync()).ToJsonString());
            if (readiness["ready"]?.GetValue<bool>() != true) Environment.ExitCode = 1;
            return;
        }
        if (phase == "mapping-report")
        {
            var label = Option(args, "--run") ?? throw new ArgumentException("Supply --run.");
            var saved = await campaign.LoadAsync(MappingLiveEvaluation.Collection, label)
                ?? throw new ArgumentException("No retained mapping matrix.");
            saved["generated_plan"] = saved["planning_session"]?["plan"]?.DeepClone();
            saved.Remove("planning_session");
            foreach (var row in saved["runs"]!.AsArray().OfType<JsonObject>())
                foreach (var usage in (row["usage_receipts"] as JsonArray ?? []).OfType<JsonObject>())
                    if (await campaign.LoadAsync("planning-evaluation-receipts", usage["request_id"]!.ToString()) is { } receipt)
                        usage["mapping_response"] = receipt["json"]?.DeepClone() ?? receipt["text"]?.DeepClone();
            Console.WriteLine(saved.ToJsonString()); return;
        }
        if (phase == "report")
        {
            Console.WriteLine((await LiveCampaignEvidence.ReportAsync(campaign, Option(args, "--cohort") ?? "final",
                Option(args, "--source"), Option(args, "--amazon-cohort"), Option(args, "--code-cohort"),
                Option(args, "--collections-cohort"), LiveWorkflowEvaluation.ExecutionStore(root))).ToJsonString());
            return;
        }
        if (phase == "replay-compile")
        {
            var label = Option(args, "--run") ?? throw new ArgumentException("Supply --run.");
            var saved = await campaign.LoadAsync(Collection, "run:" + label) ?? throw new ArgumentException("No run.");
            var session = BenchmarkCampaign.ReadCurrentSession(saved["session"]);
            var catalog = session.Catalog ?? throw new InvalidOperationException("No retained contracts.");
            if (args.Contains("--compare-bindings", StringComparer.Ordinal))
            {
                var measurements = new JsonArray();
                foreach (var profile in new[] { "compact-bindings-v3", "compact-bindings-v4", "compact-bindings-v5", "compact-bindings-v6", TaskPlanCompiler.CompactProfile })
                {
                    var request = JsonSerializer.SerializeToNode(session.Request, PlanningJsonContext.Default.PlanningRequest)!.Deserialize(PlanningJsonContext.Default.PlanningRequest)!;
                    request.Options["compilation_profile"] = profile;
                    var compiled = new TaskPlanCompiler().Compile(session.Plan!, catalog, request);
                    if (compiled.Diagnostics.Count != 0 || compiled.Graph is null) throw new InvalidOperationException(string.Join("; ", compiled.Diagnostics.Select(d => d.Message)));
                    PlanningConfirmationGuards.Apply(compiled.Graph, catalog);
                    var graphFindings = PlanningExecutableValidation.Validate(compiled.Graph, catalog);
                    if (graphFindings.Count > 0) throw new InvalidOperationException(profile + ": " + string.Join("; ", graphFindings.Select(d => compiled.Locate(d).Message + " at " + compiled.Locate(d).Location)));
                    var yaml = new PlanningGraphCompiler().Compile(compiled.Graph, catalog, request.Name, true, TaskPlanCompiler.UsesFusedBindings(request), TaskPlanCompiler.UsesConsumerBindings(request), TaskPlanCompiler.UsesDirectProjections(request), TaskPlanCompiler.UsesNativeMappings(request));
                    var document = GnOuGo.Flow.Core.Parsing.WorkflowParser.Parse(yaml);
                    var types = new Dictionary<string, int>(StringComparer.Ordinal); var pairs = new JsonArray(); var sets = new JsonArray();
                    void Count(List<GnOuGo.Flow.Core.Models.StepDef> steps, string path)
                    {
                        for (var i = 0; i < steps.Count; i++)
                        {
                            var step = steps[i]; types[step.Type] = types.GetValueOrDefault(step.Type) + 1;
                            if (step.Type == "set") sets.Add((JsonNode)new JsonObject { ["scope"] = path, ["id"] = step.Id,
                                ["description"] = step.Description,
                                ["guarded"] = step.If is not null, ["next_type"] = i + 1 < steps.Count ? steps[i + 1].Type : null });
                            if (i > 0 && steps[i - 1].Type == "set" && step.Type == "set")
                                pairs.Add((JsonNode)new JsonObject { ["scope"] = path, ["before"] = steps[i - 1].Id, ["after"] = step.Id });
                            Count(step.Steps ?? [], path + "/" + step.Id); Count(step.Default ?? [], path + "/" + step.Id + "/default");
                            foreach (var branch in step.Branches ?? []) Count(branch.Steps, path + "/" + step.Id + "/branch");
                            foreach (var branch in step.Cases ?? []) Count(branch.Steps, path + "/" + step.Id + "/case");
                        }
                    }
                    foreach (var (name, workflow) in document.Workflows) { Count(workflow.Steps, name); Count(workflow.Finally, name + "/finally"); }
                    measurements.Add((JsonNode)new JsonObject { ["profile"] = profile, ["steps"] = types.Values.Sum(), ["sets"] = types.GetValueOrDefault("set"),
                        ["workflows"] = document.Workflows.Count, ["yaml_bytes"] = System.Text.Encoding.UTF8.GetByteCount(yaml), ["yaml_lines"] = yaml.Count(c => c == '\n'),
                        ["yaml_hash"] = PlanningGraphCompiler.Fingerprint(yaml), ["matches_saved_yaml"] = yaml == session.Yaml, ["adjacent_set_pairs"] = pairs, ["materialized_sets"] = sets });
                }
                Console.WriteLine(new JsonObject { ["run"] = label, ["measurements"] = measurements, ["model_calls"] = 0, ["saved_session_modified"] = false }.ToJsonString());
                return;
            }
            var compilation = new TaskPlanCompiler().Compile(session.Plan ?? throw new InvalidOperationException("No retained plan."), catalog);
            var diagnostics = compilation.Diagnostics.ToList();
            if (compilation.Graph is { } graph) diagnostics.AddRange(PlanningGraphValidation.Validate(graph, catalog));
            Console.WriteLine(new JsonObject { ["run"] = label, ["source"] = Git("rev-parse", "HEAD"),
                ["working_tree_dirty"] = Git("status", "--porcelain").Length != 0,
                ["compiled"] = compilation.Graph is not null, ["valid"] = diagnostics.Count == 0,
                ["diagnostics"] = new JsonArray(diagnostics.Select(d => (JsonNode)new JsonObject
                    { ["code"] = d.Code, ["message"] = d.Message, ["location"] = d.Location }).ToArray()),
                ["model_calls"] = 0, ["repairs"] = 0, ["saved_session_modified"] = false }.ToJsonString());
            return;
        }
        if (phase == "inspect-run")
        {
            var label = Option(args, "--run") ?? throw new ArgumentException("Supply --run.");
            var saved = await campaign.LoadAsync(Collection, "run:" + label) ?? throw new ArgumentException("No run.");
            var executionRun = await LiveWorkflowEvaluation.ExecutionStore(root).ReadAsync("benchmark", label);
            var mappings = new JsonArray((executionRun?.Invocations.Values.Where(i => i.Id.Contains("/mapping/", StringComparison.Ordinal)) ?? [])
                .OrderBy(i => i.Id, StringComparer.Ordinal).Select(i => (JsonNode)new JsonObject
                {
                    ["invocation"] = i.Id, ["request_id"] = i.ResolvedInput?["clientRequestId"]?.DeepClone(),
                    ["status"] = i.Status, ["usage"] = i.Output?["usage"]?.DeepClone(), ["response"] = i.Output?["json"]?.DeepClone()
                }).ToArray());
            var responses = new JsonArray();
            var failures = new JsonArray();
            foreach (var failure in (await records.ListAsync("planning-evaluation-failures", "benchmark", BenchmarkCampaign.Author))
                .Where(r => new[] { label + ":", label + "-execution:", label + "-copilot:" }.Any(prefix => r.Key.StartsWith(campaignId + ":" + prefix, StringComparison.Ordinal))))
                failures.Add(JsonNode.Parse(failure.Value));
            foreach (var receipt in (await records.ListAsync("planning-evaluation-receipts", "benchmark", BenchmarkCampaign.Author))
                .Where(r => r.Key.StartsWith(campaignId + ":" + label + ":", StringComparison.Ordinal)).OrderBy(r => r.UpdatedAt))
            {
                var content = JsonNode.Parse(receipt.Value)!;
                responses.Add(new JsonObject { ["id"] = receipt.Key, ["response"] = InspectResponse(content) });
            }
            Console.WriteLine(new JsonObject
            {
                ["responses"] = responses,
                ["threshold_warnings"] = saved["session"]?["thresholdWarnings"]?.DeepClone(),
                ["request_metrics"] = GnOuGo.Planning.Examples.PlanningBenchmarkMeasurements.RequestMetrics(saved),
                ["runtime_mapping_receipts"] = mappings,
                ["mapping_telemetry"] = saved["mapping_telemetry"]?.DeepClone(),
                ["execution_model_usage"] = executionRun?.ModelUsage is { } executionUsage
                    ? JsonSerializer.SerializeToNode(executionUsage, PlanningJsonContext.Default.LLMUsageBudgetSnapshot)
                    : saved["execution_model_usage"]?.DeepClone(),
                ["runtime_llm_inputs"] = new JsonArray((executionRun?.Invocations.Values.Where(i => i.StepType == "llm.call" && i.ResolvedInput is JsonObject input && input["prompt"] is JsonValue) ?? [])
                    .Select(i => (JsonNode)new JsonObject { ["invocation"] = i.Id, ["status"] = i.Status,
                        ["observed_completion"] = i.ExternalCompletionObserved,
                        ["estimated_prompt_tokens"] = KeyVaultBenchmarkModel.ExecutionInputEstimate(i.ResolvedInput!["prompt"]!.GetValue<string>()),
                        ["model_calls"] = 0, ["inspection_only"] = true }).ToArray()),
                ["failures"] = failures,
                ["result"] = saved["result"]?.DeepClone(), ["status"] = saved["session"]?["status"]?.DeepClone(),
                ["revision"] = saved["session"]?["revision"]?.DeepClone(), ["artifact_hash"] = saved["artifact_hash"]?.DeepClone(),
                ["requirements"] = saved["session"]?["requirements"]?.DeepClone(),
                ["planning_revisions"] = saved["planning_revisions"]?.DeepClone(),
                ["review"] = saved["session"]?["validationResults"]?.DeepClone(),
                ["diagnostics"] = saved["session"]?["diagnostics"]?.DeepClone(), ["questions"] = saved["session"]?["pendingQuestions"]?.DeepClone(),
                ["plan"] = saved["session"]?["plan"]?.DeepClone(), ["yaml"] = saved["session"]?["yaml"]?.DeepClone(),
                ["failure"] = saved["failure"]?.DeepClone(),
                ["execution"] = saved["execution"]?.DeepClone(), ["oracle"] = saved["oracle"]?.DeepClone(),
                ["events"] = saved["events"]?.DeepClone(), ["observed_commands"] = saved["observed_commands"]?.DeepClone(), ["verified_checks"] = saved["verified_checks"]?.DeepClone()
            }.ToJsonString()); return;
        }
        if (phase == "inspect")
        {
            var diagnostic = await campaign.LoadAsync(Collection, "original-rejection");
            if (diagnostic?["request_id"]?.ToString() is { } id && await campaign.LoadAsync(BenchmarkHttpJournal.Collection, id) is { } journal)
            {
                var body = journal["transport"]?["Attempts"]?.AsArray().LastOrDefault()?["Body"]?.ToString();
                var message = body is null ? null : JsonNode.Parse(body)?["error"]?["message"]?.ToString();
                Console.WriteLine(new JsonObject { ["provider_message"] = message }.ToJsonString());
            }
            Console.WriteLine((await campaign.InspectAsync()).ToJsonString()); return;
        }
        var leasePath = Path.Combine(root, ".GnOuGo", "data", "planning-evaluation", campaignId + ".lock");
        Directory.CreateDirectory(Path.GetDirectoryName(leasePath)!);
        await using var lease = new FileStream(leasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (phase == "close-spending")
        {
            Console.WriteLine((await campaign.CloseSpendingAsync(RequiredOption(args, "--authorization"), CancellationToken.None)).ToJsonString());
            return;
        }
        if (phase == "authorize-fresh-allocation")
        {
            var reference = RequiredOption(args, "--authorization");
            var grantLeasePath = Path.Combine(root, ".GnOuGo", "data", "planning-evaluation",
                "funding-authorization-" + PlanningGraphCompiler.Fingerprint(reference) + ".lock");
            await using var grantLease = new FileStream(grantLeasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            using var proposed = await KeyVaultBenchmarkModel.CreateAsync("OpenAi", RequiredOption(args, "--model"), campaign, root, CancellationToken.None);
            var ready = await proposed.ReadinessAsync(CancellationToken.None); KeyVaultBenchmarkModel.RequireReady(ready);
            var grant = await campaign.AuthorizeFreshAllocationAsync(RequiredOption(args, "--previous-campaign"),
                decimal.Parse(RequiredOption(args, "--amount-eur"), System.Globalization.CultureInfo.InvariantCulture), reference,
                proposed.CampaignConfiguration(), proposed.ConfigurationFingerprint, ready["declared_metadata_hash"]!.ToString(), CancellationToken.None,
                previousCampaignUnavailable: args.Contains("--previous-campaign-unavailable", StringComparer.Ordinal));
            Console.WriteLine(grant.ToJsonString()); return;
        }
        if (Git("status", "--porcelain").Length != 0) throw new InvalidOperationException("Commit the tested source and harness before paid dispatch.");
        if (phase == "retain-undispatched-budget-refusal")
        {
            Console.WriteLine((await campaign.RetainUndispatchedBudgetRefusalAsync(RequiredOption(args, "--request-id"),
                args.Contains("--apply", StringComparer.Ordinal), CancellationToken.None)).ToJsonString());
            return;
        }
        if (phase == "retain-uncertain-request")
        {
            string Required(string name) => Option(args, name) ?? throw new ArgumentException("Supply " + name + ".");
            Console.WriteLine((await campaign.ApplyPermanentRetentionAsync(Option(args, "--run-collection") ?? Collection,
                Required("--run-key"), Required("--request-id"), Required("--expected-evidence-hash"),
                Required("--operator"), Required("--authorization"), CancellationToken.None, Option(args, "--retention-kind"), root, Option(args, "--sdk-api-version"))).ToJsonString());
            return;
        }
        if (phase == "recover-receipt")
        {
            string Required(string option) => Option(args, option) ?? throw new ArgumentException("Supply " + option + ".");
            Console.WriteLine((await campaign.RecoverPendingReceiptAsync(Required("--run"),
                long.Parse(Required("--expected-revision"), System.Globalization.CultureInfo.InvariantCulture), Required("--request-id"),
                long.Parse(Required("--interrupted-ms"), System.Globalization.CultureInfo.InvariantCulture), Git("rev-parse", "HEAD"),
                args.Contains("--apply", StringComparer.Ordinal), CancellationToken.None)).ToJsonString());
            return;
        }
        if (phase == "extend-budget")
        {
            decimal Amount(string option) => decimal.Parse(Option(args, option) ?? throw new ArgumentException("Supply " + option + "."), System.Globalization.CultureInfo.InvariantCulture);
            Console.WriteLine((await campaign.ExtendBudgetAsync(Amount("--from-eur"), Amount("--to-eur"),
                Option(args, "--authorization") ?? throw new ArgumentException("Supply the explicit authorization."), CancellationToken.None)).ToJsonString());
            return;
        }
        if (phase is "retain-schema-rejection" or "retain-context-rejection")
        {
            var requestId = Option(args, "--request-id") ?? throw new ArgumentException("Supply the exact --request-id.");
            if (phase == "retain-schema-rejection") await campaign.RetainSchemaRejectionAsync(requestId, CancellationToken.None);
            else await campaign.RetainContextRejectionAsync(requestId, CancellationToken.None);
            Console.WriteLine((await campaign.LoadAsync("planning-evaluation-closures", requestId))!.ToJsonString());
            return;
        }
        if (phase is "plan" or "revise" or "execute")
            await campaign.RequireRunNotRetainedAsync(Option(args, "--run") ?? "diagnostic-" + (Option(args, "--case") ?? "amazon") + "-1");
        using var model = await KeyVaultBenchmarkModel.CreateAsync("OpenAi", RequiredOption(args, "--model"), campaign, root, CancellationToken.None,
            campaignConfiguration: RequiredOption(args, "--campaign-configuration"));
        if (phase == "retained-capture-review")
        {
            await RetainedCaptureReview.RunAsync(model, campaign, root, RequiredOption(args, "--run"), RequiredOption(args, "--execution"),
                RequiredOption(args, "--source-step"), CancellationToken.None);
            return;
        }
        if (phase == "vision-control") { await BlindVisionControl.RunAsync(model, campaign, root, CancellationToken.None); return; }
        if (phase is "first-product-extraction" or "first-ten-product-extraction" or "review-local-report")
        {
            await QualificationReports.RunAsync(phase, RequiredOption(args, "--run"), args, campaign, model, CancellationToken.None);
            return;
        }
        if (phase is "server-live-probe" or "server-live-plan" or "server-live-inspect" or "server-live-execute" or "server-live-revalidate" or "server-live-mcp-readiness") { await ServerLiveDiagnostics.RunAsync(args, campaign, model, root); return; }
        if (phase == "copilot-probe") { await LiveExecutionReadiness.CopilotAsync(args, campaign, model, root); return; }
        if (phase == "mapping") { await MappingLiveEvaluation.RunAsync(args, campaign, model, root); return; }
        if (phase is "readiness" or "plan" or "revise" or "execute")
        { await LiveWorkflowEvaluation.RunAsync(args, phase, campaign, model, root); return; }
        throw new ArgumentException("Unknown phase.");
    }

    internal static JsonNode? InspectResponse(JsonNode content)
    {
        if (content["json"] is { } json) return json.DeepClone();
        var text = content["text"];
        if (text is JsonValue value && value.TryGetValue<string>(out var raw) && !string.IsNullOrWhiteSpace(raw))
        {
            try { return JsonNode.Parse(raw); }
            catch (JsonException) { /* Non-JSON completions remain original text evidence. */ }
        }
        return text?.DeepClone();
    }

    internal static string RequiredOption(string[] args, string name) => Option(args, name) ?? throw new ArgumentException("Supply " + name + ".");

    internal static string? Option(string[] args, string name)
    { var index = Array.IndexOf(args, name); return index < 0 ? null : args.ElementAtOrDefault(index + 1) ?? throw new ArgumentException("Missing " + name); }
    internal static string Git(params string[] args)
    {
        var start = new ProcessStartInfo("git") { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!; var result = process.StandardOutput.ReadToEnd().Trim(); process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException("Cannot identify the source revision."); return result;
    }
}
