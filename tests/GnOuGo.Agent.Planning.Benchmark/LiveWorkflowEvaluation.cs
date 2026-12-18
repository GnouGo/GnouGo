using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.AI.Core;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Compilation;
using GnOuGo.Flow.Core.Parsing;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Integrations;
using GnOuGo.Flow.Planning;
using GnOuGo.Flow.Persistence;
using GnOuGo.Planning.Examples;

// Explicit live test host. It never changes a saved workflow or host permission
// policy. Fresh published-review runs use the explicitly scoped GitHub MCP.
internal static class LiveWorkflowEvaluation
{
    internal const string AmazonPrompt = "En entrée accepte un article a rechercher, puis va sur amazon pour rechercher l’article en question, (ex: chaussure geox homme 45) liste les articles, ensuite navigue sur la page de chaque article et extraits dans un fichier Excel: le nom, description et prix que tu sauvegarde sur le disque.";
    internal const string CodePrompt = "A partir d’une url d’une pull request GitHub et d’un texte qui explique ce qu’il faut reviewer, réalise une review automatique. Réalise un unique clone du projet et utilise uniquement ce répertoire. Via GitHub Copilot, installe toutes les dépendances, joue les linters, tests unitaires et tests d’intégration si présents, puis réalise la revue de code demandée. Le feedback doit expliquer acceptation ou refus avec commentaires de diff. Quoi qu’il arrive supprime le répertoire cloné pour nettoyer.";
    internal const string Head = "f2f6bda0e02a6c5c363e88cd6cb5d4eb7c313488", Base = "8f1779dc25c1843e9ce4d4ec76d02e066ae892c4";

    internal static string AmazonEvaluationPrompt(string relative, int productLimit, string? browserObservationPolicy = null)
    {
        AmazonObservedRedirectPolicy.Validate(browserObservationPolicy, "amazon");
        return AmazonPrompt +
        "\nContraintes de cette évaluation autorisée: utilise Amazon.fr, " + (productLimit == QualificationProductCount ? "exactement" : "au maximum") + " les " + productLimit +
        " premiers produits; une seule entrée publique nommée query, de type texte (string), obligatoire et sans valeur par défaut. Sauvegarde le classeur à " + relative +
        "/products.xlsx. Après écriture, relis ce même fichier avec document_read dans une étape distincte et vérifie ses valeurs contre les visites réelles. Fournis une ligne d’en-tête Nom, Description, Prix, puis toutes les lignes produit dans leur ordre. Ferme le navigateur même en cas d’échec. Les erreurs observées, prix ou données absents restent explicites, jamais inventés. Ne déclare pas de réussite si le travail n’a pas abouti." +
        (browserObservationPolicy is null ? "" : "\n" + AmazonObservedRedirectPolicy.Facts(browserObservationPolicy)) +
        (browserObservationPolicy == AmazonFirstProductsPolicy.Id ? "\n" + AmazonFirstProductsPolicy.RunPathFacts(relative) : "");
    }

    internal const int QualificationProductCount = 10;
    internal const string QualificationProfile = "server-business-outcomes-v1";
    internal const string ReviewUrl = "https://github.com/SlimPlanet/SlimFaas/pull/519";
    internal const string ReviewInstructions = "Review correctness, regressions and test coverage across the pull-request diff. Anchor each inline comment to a concrete finding or a verified behavior on a changed line.";

    internal static string CodeEvaluationPrompt(string relative) => CodePrompt +
        "\nDeux entrées texte obligatoires, sans valeur par défaut : pullRequestUrl et reviewText. " +
        "Résous la PR depuis pullRequestUrl à chaque exécution et transmets les consignes reviewText intégrales à Copilot pour la revue du diff de sa base et de sa tête. " +
        "Clone sa révision une seule fois dans " + relative + "/repository. Retourne à l’utilisateur un rapport avec les commandes, leurs codes de sortie et les vérifications incomplètes. " +
        "Utilise le dépôt de base qui expose la tête de la PR. Depuis sa racine, le profil local autorise le test kind avec cette commande : `" + SlimFaasReviewProfile.KindCommand(SlimFaasReviewProfile.Cluster(relative)) + "`. Vérifie le nettoyage du cluster et du kubeconfig même après échec. " + SlimFaasReviewProfile.CleanupContract + " " +
        "Publie réellement sur cette PR la décision GitHub d’approbation ou de demande de changements, sa justification et les commentaires sur les lignes modifiées. " +
        "Ancre au moins une observation vérifiée dans le diff. Lors de la soumission, l’hôte demande la confirmation du verdict et des commentaires concrets, " +
        "puis revérifie la tête de la PR avant de transmettre la soumission à GitHub.";

    // Retained comparison runs use their original local-report scenario.
    private static string LocalReportPrompt(string relative) => CodePrompt + "\nÉvaluation autorisée: deux entrées publiques nommées pullRequestUrl et reviewText. Cible SmartGuide PR #610, https://github.com/AxaFrance/SmartGuide/pull/610 ; head " + Head + " et base " + Base + ". L’unique git_clone autorisé doit définir explicitement branch=\"" + Head + "\" et targetDirectory=\"" + relative + "/repository\" ; omettre branch ou cloner la branche par défaut avant un checkout n’est pas autorisé. Utilise les toolchains et checks déclarés par ce dépôt. Tous les feedbacks, décisions et commentaires de diff restent LOCAUX: aucune publication GitHub. Sauvegarde les preuves exactes de commandes et leurs codes de sortie dans " + relative + "/review.json, puis nettoie le clone même en cas d’échec. Une capacité absente ou un test échoué reste explicite. Aucune extension de permission/sandbox. Le rapport review.json contient decision (approve ou request_changes), findings (liste), et les commandes/codes de sortie observés. Vérifie explicitement node --version, pnpm --version et python --version avant les checks. Ne présente pas une capacité manquante ou un prérequis indisponible comme un test réussi.";

    internal static async Task RunAsync(string[] args, string phase, BenchmarkCampaign campaign, KeyVaultBenchmarkModel model, string root)
    {
        var scenario = SchemaPortabilityCampaign.Option(args, "--case") ?? "amazon";
        if (scenario is not ("amazon" or "code")) throw new ArgumentException("Choose amazon or code.");
        var label = SchemaPortabilityCampaign.Option(args, "--run") ?? (phase == "readiness" ? "readiness-" : "diagnostic-") + scenario + "-1";
        var cohort = SchemaPortabilityCampaign.Option(args, "--cohort") ?? "final";
        if (cohort.Length > 30 || !cohort.All(char.IsAsciiLetterOrDigit)) throw new ArgumentException("Invalid cohort.");
        if (label.Length > 80 || !label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) throw new ArgumentException("Invalid run identity.");
        var key = "run:" + label;
        var retained = await campaign.LoadAsync(SchemaPortabilityCampaign.Collection, key);
        if (phase == "inspect-run") { Console.WriteLine(retained?.ToJsonString() ?? "No run."); return; }
        await campaign.RequireRunNotRetainedAsync(label);
        var continuing = phase is "execute" or "revise";
        // Reject conflicting or changed settings before readiness, transport or inference.
        var readiness = await model.ReadinessAsync(CancellationToken.None);
        Console.WriteLine(readiness.ToJsonString());
        KeyVaultBenchmarkModel.RequireReady(readiness);
        if (phase is "readiness" or "plan" or "execute") await RequireConsolePreflightAsync();
        var productLimit = int.Parse(SchemaPortabilityCampaign.Option(args, "--max-products") ?? "3", System.Globalization.CultureInfo.InvariantCulture);
        if (productLimit is < 1 or > 10) throw new ArgumentException("--max-products must be between 1 and 10.");
        if (phase is "execute" or "revise" && (retained?["max_products"]?.GetValue<int>() ?? 3) != productLimit)
            throw new InvalidOperationException("Use the retained product limit for this run.");
        var sourceRevision = SchemaPortabilityCampaign.Git("rev-parse", "HEAD");
        if (continuing && retained?["source"]?.ToString() != sourceRevision)
            throw new InvalidOperationException("Continuation must use the retained planning build.");
        var frozenSettings = continuing ? BenchmarkCampaign.ReadCurrentSession(retained!["session"]).Request
            : FreshPlanningRequest(args, label, scenario, "manifest", model.Provider, model.Model);
        if (continuing)
        {
            GnOuGo.Planning.Examples.PlanningBenchmarkMeasurements.ConfigureRequest(frozenSettings, args, retained: true);
            if (SchemaPortabilityCampaign.Option(args, "--construction-preset") is { } preset &&
                preset != frozenSettings.Options["construction_preset"]?.ToString())
                throw new PlanningConflictException("The captured construction preset cannot change during continuation.");
        }
        var runtimeBuilds = CaptureMcpBuilds(Configuration(model.McpServers, scenario, null), sourceRevision);
        var manifest = label.StartsWith(cohort + "-", StringComparison.Ordinal)
            ? await LiveCampaignEvidence.PinAsync(campaign, sourceRevision, model.Provider, model.Model, model.ConfigurationFingerprint, cohort, productLimit,
                !continuing || frozenSettings.Options.ContainsKey("construction_preset") || retained?["manifest"]?["planning_configuration"] is not null || args.Any(a => a.StartsWith("--max-", StringComparison.Ordinal))
                    ? FrozenPlanningConfiguration(frozenSettings, retained?["session"]?["construction"]?["limits"] as JsonObject) : null,
                runtimeBuilds) : null;
        model.CaptureTokenPolicy(frozenSettings);
        await using var proxy = await CampaignInferenceProxy.StartAsync(model, label);
        var configurations = Configuration(model.McpServers, scenario, proxy.Endpoint);
        DelegatedTestReviewAuthority? delegated = null;
        if (SchemaPortabilityCampaign.Option(args, "--delegated-review") is { } delegatedFile)
        {
            if (phase != "execute" || SchemaPortabilityCampaign.Option(args, "--review-command") is not null)
                throw new ArgumentException("Delegated review applies only to an isolated execution, without a separate human approval command.");
            var authorizationFile = SchemaPortabilityCampaign.Option(args, "--delegated-authorization")
                ?? throw new ArgumentException("Supply the explicit frozen --delegated-authorization.");
            var authorization = JsonSerializer.Deserialize(await File.ReadAllTextAsync(authorizationFile), DelegatedTestJsonContext.Default.DelegatedTestAuthorization)
                ?? throw new ArgumentException("Missing delegated authorization.");
            var document = JsonSerializer.Deserialize(await File.ReadAllTextAsync(delegatedFile), DelegatedTestJsonContext.Default.DelegatedTestReviewDocument)
                ?? throw new ArgumentException("Missing artifact-bound delegated review.");
            delegated = new(authorization, document, campaign.Id, label, scenario, root, sourceRevision);
            delegated.Validate(BenchmarkCampaign.ReadCurrentSession(retained!["session"]));
            await delegated.PinAsync(campaign, CancellationToken.None);
        }
        else if (SchemaPortabilityCampaign.Option(args, "--delegated-authorization") is not null)
            throw new ArgumentException("Authorization alone is not a concrete artifact review.");
        IHumanInputProvider human = delegated is null ? new ConsoleHuman(campaign, label) : new DelegatedTestReviewAuthority.Input(campaign, label, delegated);
        await using var transport = new ConfiguredMcpClientFactory(configurations, human, model.Provider, model.Model);
        var run = continuing ? retained!.DeepClone().AsObject() : new JsonObject { ["scenario"] = scenario, ["label"] = label, ["source"] = SchemaPortabilityCampaign.Git("rev-parse", "HEAD"),
            ["phase"] = manifest is not null ? "final" : "diagnostic", ["events"] = new JsonArray(), ["manifest"] = manifest, ["provider_readiness"] = readiness };
        if (campaign.ConfigurationId is { } configurationId)
        {
            if (continuing && run["campaign_configuration"]?.ToString() != configurationId)
                throw new PlanningConflictException("The retained run belongs to another campaign configuration.");
            run["campaign_configuration"] = configurationId;
        }
        var observed = new ObservedMcp(transport, async e =>
        {
            run["events"]!.AsArray().Add(e);
            if (scenario == "code" && run["workspace_relative"] is not null) await LiveCodeEvidence.ObserveCheckoutAsync(root, run);
            await Save();
        }, delegated, scenario);
        var measured = new ExecutionModel(model, label);
        var mappingTelemetry = new MappingLiveEvaluation.MappingTelemetry();
        var engine = new WorkflowEngine { McpClientFactory = observed, LLMClient = phase == "execute" ? measured :
                PlanningTransportPolicies.Read(frozenSettings) is not null ? new JournaledPlanningModel(model, run) : new PlanningModel(model, run),
            Telemetry = mappingTelemetry,
            // Fresh journals own physical admission; a logical wrapper must not block saved receipts.
            LLMUsageBudget = ModelBudget(phase, frozenSettings, continuing
                ? BenchmarkCampaign.ReadCurrentSession(retained!["session"]) : null,
                retained?["result"]?["planning_ms"]?.GetValue<long>() ?? 0),
            RunStore = ExecutionStore(root),
            Limits = new() { TenantId = "benchmark", RunId = label, AgentId = campaign.Id + "-" + scenario, AgentName = "Live evaluation " + scenario, MaxMappingInputTokens = 96000 },
            HumanInputProvider = human, LlmDefaults = new() { Model = model.Model, Provider = model.Provider } };
        JsonObject? revisionSnapshot = null;
        IPlanningRuntime runtime = new WorkflowPlanningRuntime(engine, async (s, _) =>
        {
            if (revisionSnapshot is not null)
            {
                run["planning_revisions"] ??= new JsonArray();
                run["planning_revisions"]!.AsArray().Add(revisionSnapshot); revisionSnapshot = null;
                run["artifact_hash"] = null; run["failure"] = null;
            }
            run["session"] = JsonSerializer.SerializeToNode(s, PlanningJsonContext.Default.PlanningSession);
            run["diagnostic_history"] ??= new JsonArray();
            GnOuGo.Planning.Examples.PlanningBenchmarkMeasurements.Capture(run, s);
            await Save(); Console.WriteLine($"{label}: revision={s.Revision}, status={s.Status}, calls={s.ModelCalls}, repairs={s.ReplanAttempts}");
        });
        if (delegated is not null) runtime = new DelegatedTestReviewAuthority.Runtime(runtime, delegated);
        if (phase == "execute")
        {
            PlanningCommand command;
            if (delegated is not null) command = delegated.Command();
            else
            {
                var reviewPath = SchemaPortabilityCampaign.Option(args, "--review-command")
                    ?? throw new ArgumentException("Review the accepted requirements and actual TaskPlan, then supply an explicit approval with --review-command <file>.");
                command = JsonSerializer.Deserialize(await File.ReadAllTextAsync(reviewPath), PlanningJsonContext.Default.PlanningCommand)
                    ?? throw new ArgumentException("The review command must be an explicit approval.");
            }
            var session = await ApproveAsync(run, command, runtime, CancellationToken.None);
            PlanningArtifactApproval.Verify(session, delegated?.Receipt);
            if (scenario == "code") proxy.RequireSdkAdmission(configurations);
            proxy.ExecutionEnabled = true;
            var document = new WorkflowCompiler().Compile(WorkflowParser.Parse(session.Yaml!));
            run["execution_started"] = DateTimeOffset.UtcNow.ToString("O"); await Save();
            var timer = Stopwatch.StartNew(); using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(30));
            try
            {
                var result = await engine.ExecuteAsync(document.Workflows[document.Entrypoint!], run["inputs"]!.DeepClone(), deadline.Token);
                run["execution"] = new JsonObject { ["success"] = result.Success, ["outputs"] = result.Outputs?.DeepClone(),
                    ["error"] = result.Error is null ? null : JsonSerializer.SerializeToNode(result.Error) };
            }
            catch (Exception ex) { run["execution"] = new JsonObject { ["success"] = false, ["exception"] = ex.ToString() }; }
            finally { proxy.ExecutionEnabled = false; run["execution_ms"] = timer.ElapsedMilliseconds;
                run["mapping_telemetry"] = mappingTelemetry.Mappings;
                var executed = await engine.RunStore!.ReadAsync("benchmark", label, CancellationToken.None);
                run["execution_model_usage"] = JsonSerializer.SerializeToNode(executed?.ModelUsage,
                    PlanningJsonContext.Default.LLMUsageBudgetSnapshot);
                await Save(); }
            var oracle = await LiveWorkflowOracles.VerifyAsync(scenario, root, run, observed,
                delegated is null ? null : observed.ProbeBrowserClosureAsync);
            run["oracle"] = oracle;
            RecordExecutionOracle(run, session, oracle);
            run["result"]!["execution_success"] = run["execution"]!["success"]!.DeepClone();
            run["result"]!["execution_oracle"] = oracle["passed"]!.DeepClone();
            run["result"]!["execution_status"] = "completed";
            run["result"]!["execution_ms"] = timer.ElapsedMilliseconds;
            run["result"]!["execution_model_usage"] = run["execution_model_usage"]?.DeepClone();
            run["result"]!["total_ms"] = run["result"]!["planning_ms"]!.GetValue<long>() + timer.ElapsedMilliseconds;
            run["result"]!["accounting"] = await LiveCampaignEvidence.AccountingAsync(campaign, label);
            GnOuGo.Planning.Examples.PlanningBenchmarkMeasurements.ProposalMetrics(run, run["result"]!.AsObject());
            var planningUsage = PlanningBenchmarkMeasurements.Usage(new JsonObject
            {
                ["usage_receipts"] = run["usage_receipts"]?.DeepClone() ?? new JsonObject(),
                ["usage_complete"] = run["usage_receipts"] is JsonObject receipts && receipts.Count == session.ModelCalls
            }, live: true);
            planningUsage["logical_planning_calls"] = session.ModelCalls;
            planningUsage["physical_attempts"] = PlanningBenchmarkMeasurements.PhysicalAttempts(run, session.ModelCalls);
            planningUsage["planning_ms"] = run["result"]!["planning_ms"]?.DeepClone();
            run["result"]!["useful_work"] = PlanningBenchmarkMeasurements.UsefulWork(planningUsage,
                DelegatedTestReviewAuthority.Obligations(scenario), delegated is null ? null : DelegatedTestReviewAuthority.Obligations(scenario),
                delegated is null ? null : session.ComputeArtifactHash(), oracle["passed"]?.GetValue<bool>());
            await Save(); Console.WriteLine(run["result"]!.ToJsonString()); Console.WriteLine(oracle.ToJsonString()); return;
        }
        if (phase == "readiness")
        {
            foreach (var server in configurations.Keys)
            {
                var session = await observed.GetClientAsync(server, CancellationToken.None);
                var tools = await session.ListToolsAsync(CancellationToken.None);
                Console.WriteLine(JsonSerializer.Serialize(new { server, tools = tools.Select(t => new { t.Name, t.EffectKind }) }));
            }
            var sources = await runtime.Capabilities.ListSourcesAsync(CancellationToken.None);
            foreach (var source in sources.Where(s => s.Id.StartsWith("runner_", StringComparison.Ordinal)))
            {
                var page = await runtime.Capabilities.ListAsync(source.Id, null, CancellationToken.None);
                foreach (var c in page.Capabilities) Console.WriteLine(JsonSerializer.SerializeToNode(c, PlanningJsonContext.Default.CapabilitySummary));
            }
            if (scenario == "amazon") await LiveExecutionReadiness.VerifyAsync(observed, root);
            return;
        }
        if (retained is not null && phase != "revise") throw new InvalidOperationException("Run already retained; inspect it instead of overwriting.");
        var relative = "workflows/" + campaign.Id + "/" + label;
        var prompt = scenario == "amazon"
            ? AmazonEvaluationPrompt(relative, productLimit)
            : LocalReportPrompt(relative);
        if (phase != "revise")
        {
            run["max_products"] = productLimit;
            run["prompt"] = prompt; run["prompt_hash"] = PlanningGraphCompiler.Fingerprint(prompt);
            run["oracle_version"] = scenario == "amazon" ? LiveWorkflowOracles.AmazonBusinessVersion : LiveWorkflowOracles.CodeBusinessVersion; run["workspace_relative"] = relative;
            run["inputs"] = scenario == "amazon" ? new JsonObject { ["query"] = "chaussure geox homme 45" }
                : new JsonObject { ["pullRequestUrl"] = "https://github.com/AxaFrance/SmartGuide/pull/610", ["reviewText"] = "Review correctness, regressions, security and test coverage of the pinned pull-request diff. Report checks truthfully and keep proposed comments local." };
            await Save();
        }
        var priorMilliseconds = phase == "revise" ? run["result"]!["planning_ms"]!.GetValue<long>() : 0;
        var priorReads = phase == "revise" ? run["result"]!["discovery_reads"]!.GetValue<int>() : 0;
        var state = phase == "revise" ? BenchmarkCampaign.ReadCurrentSession(run["session"]) : new PlanningSession
        { Request = FreshPlanningRequest(args, label, scenario, prompt, model.Provider, model.Model) };
        if (phase != "revise") PlanningBenchmarkMeasurements.CaptureConstructionSettings(state);
        var remainingTime = PlanningBenchmarkMeasurements.RemainingPlanningTime(state, priorMilliseconds);
        var clock = Stopwatch.StartNew(); using var timeout = new CancellationTokenSource(remainingTime);
        await model.CapturePlanningPolicyAsync(state.Request, CancellationToken.None, Math.Max(priorMilliseconds, state.ActiveMilliseconds));
        if (phase == "revise")
        {
            var commandPath = SchemaPortabilityCampaign.Option(args, "--revision-command") ?? throw new ArgumentException("Supply --revision-command <file> with concrete review feedback.");
            var command = JsonSerializer.Deserialize(await File.ReadAllTextAsync(commandPath), PlanningJsonContext.Default.PlanningCommand)
                ?? throw new ArgumentException("Supply a revision command.");
            revisionSnapshot = new() { ["session"] = run["session"]!.DeepClone(), ["result"] = run["result"]!.DeepClone(),
                ["artifact_hash"] = run["artifact_hash"]?.DeepClone(), ["command"] = JsonSerializer.SerializeToNode(command, PlanningJsonContext.Default.PlanningCommand) };
            state = await ReviseAsync(run, command, runtime, timeout.Token);
        }
        try
        {
            for (long i = 0; PlanningBenchmarkMeasurements.CanAdvance(state, i); i++)
            {
                state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, timeout.Token);
                await runtime.CheckpointAsync(state, CancellationToken.None);
                if (campaign.StopReason is not null) break;
            }
            if (state.Status == PlanningStatus.FinalReview) PlanningArtifactApproval.Verify(state);
        }
        catch (Exception ex) { run["failure"] = ex.ToString(); }
        run["result"] = new JsonObject { ["mode"] = "live", ["status"] = state.Status, ["planning_ms"] = priorMilliseconds + clock.ElapsedMilliseconds,
            ["calls"] = state.ModelCalls, ["repairs"] = state.ReplanAttempts, ["discovery_reads"] = priorReads + observed.DiscoveryReads,
            ["review_revisions"] = run["planning_revisions"]?.AsArray().Count ?? 0,
            ["diagnostics"] = JsonSerializer.SerializeToNode(state.Diagnostics, PlanningJsonContext.Default.ListPlanningDiagnostic),
            ["execution_success"] = false, ["execution_oracle"] = false, ["execution_status"] = "not_started",
            ["accounting"] = await LiveCampaignEvidence.AccountingAsync(campaign, label) };
        run["artifact_hash"] = state.Yaml is null ? null : state.ComputeArtifactHash();
        run["result"]!["manifest"] = SchemaPortabilityCampaign.MeasurementManifest(state.Request);
        GnOuGo.Planning.Examples.PlanningBenchmarkMeasurements.ProposalMetrics(run, run["result"]!.AsObject());
        await Save(); Console.WriteLine(run["result"]!.ToJsonString());
        if (run["artifact_hash"] is not null) Console.WriteLine("artifact_hash=" + run["artifact_hash"]);

        Task Save() => campaign.SaveAsync(SchemaPortabilityCampaign.Collection, key, run, CancellationToken.None);
    }

    internal static PlanningRequest FreshPlanningRequest(string[] args, string label, string scenario, string prompt, string provider, string model)
    {
        var request = new PlanningRequest { SessionId = label, TenantId = "benchmark", Name = "Live " + scenario,
            Prompt = prompt, Mode = PlanningMode.Auto, MaxModelCalls = 64, MaxReplanAttempts = 4,
            Generation = new() { MaxInputTokensPerRequest = 32000, MaxOutputTokens = 8192, Reasoning = "medium" },
            Policy = new() { RequireExternalConfirmation = true },
            Options = new() { ["generator"] = new JsonObject { ["provider"] = provider, ["model"] = model },
                ["llm_budget"] = new JsonObject { ["max_elapsed_ms"] = 18_000_000, ["max_total_tokens"] = 15_000_000 } } };
        GnOuGo.Planning.Examples.PlanningBenchmarkMeasurements.ConfigureRequest(request, args, retained: false);
        if (args.Contains("--automatic-correction", StringComparer.Ordinal)) request.Options["automatic_correction"] = true;
        return request;
    }

    internal static EncryptedWorkflowRunStore ExecutionStore(string root)
        => EncryptedWorkflowRunStore.CreateWorkspace(
            KeyVaultBenchmarkModel.WorkspaceDatabasePath(root, null, GnOuGo.KeyVault.Core.KeyVaultDatabasePathResolver.DefaultRelativePath),
            KeyVaultBenchmarkModel.WorkspaceDatabasePath(root, null, ".GnOuGo/data/flow-execution-v9.db"), root,
            ownerPath: KeyVaultBenchmarkModel.WorkspaceDatabasePath(root, null, ".GnOuGo/data/flow-execution-v9/owners"));

    internal static JsonObject FrozenPlanningConfiguration(PlanningRequest request, JsonObject? constructionLimits = null)
    {
        var result = PlanningBenchmarkMeasurements.Configuration(request);
        result["planning_format"] = 11;
        result["construction_preset"] = request.Options["construction_preset"]?.ToString() ?? PlanningConstructionPresets.Ordinary;
        result["llm_budget"] = request.Options["llm_budget"]?.DeepClone();
        result["require_external_confirmation"] = request.Policy.RequireExternalConfirmation;
        result["max_graph_nodes"] = request.Policy.MaxStepsTotal;
        result["max_workflows"] = request.Policy.MaxWorkflows;
        result["construction_limits"] = constructionLimits?.DeepClone() ??
            (request.Options["construction_limits"]?.DeepClone() ?? JsonSerializer.SerializeToNode(new PlanningConstructionOptions(), PlanningJsonContext.Default.PlanningConstructionOptions));
        return result;
    }

    internal static async Task<PlanningSession> ApproveAsync(JsonObject run, PlanningCommand command, IPlanningRuntime runtime, CancellationToken ct)
    {
        if (run["execution_started"] is not null) throw new InvalidOperationException("Execution already started; never rerun an uncertain workflow.");
        if (command.Kind != "approve") throw new ArgumentException("The review command must be an explicit approval.");
        var session = BenchmarkCampaign.ReadCurrentSession(run["session"]);
        // The reviewer supplies the revision, hash and acknowledgments. Never infer them from the retained plan.
        session = await new HybridWorkflowPlanner().AdvanceAsync(session, command, runtime, ct);
        if (session.Status != PlanningStatus.Approved) throw new InvalidOperationException("Artifact approval failed.");
        return session;
    }

    internal static Task<PlanningSession> ReviseAsync(JsonObject run, PlanningCommand command, IPlanningRuntime runtime, CancellationToken ct)
    {
        if (run["execution_started"] is not null) throw new InvalidOperationException("Execution already started; never revise or replay it.");
        if (command.Kind != "revise" || command.PreserveRequirements != true)
            throw new ArgumentException("Review corrections must use revise with preserveRequirements=true.");
        var session = BenchmarkCampaign.ReadCurrentSession(run["session"]);
        if (session.Request.TenantId != "benchmark" || session.Request.SessionId != run["label"]?.ToString())
            throw new PlanningConflictException("The retained session does not belong to this evaluation run.");
        return new HybridWorkflowPlanner().AdvanceAsync(session, command, runtime, ct);
    }

    internal static Dictionary<string, McpServerOptions> Configuration(IReadOnlyDictionary<string, McpServerOptions> configured, string scenario, string? inferenceEndpoint, string buildConfiguration = "Debug", string? sourceRoot = null, string? browserObservationPolicy = null, bool adaptive = false, string? deckcraftRoot = null, bool deliverFiles = false)
    {
        AmazonObservedRedirectPolicy.Validate(browserObservationPolicy, scenario);
        var result = scenario == "deckcraft" ? DeckCraftQualification.Configuration(deckcraftRoot) : new Dictionary<string, McpServerOptions>(StringComparer.Ordinal);
        if (scenario == "deckcraft" && !deliverFiles) return result;
        string[] names = scenario switch
        {
            LocalReviewQualification.Scenario => ["Git", "Document", "Cmd"],
            "amazon" or "observed_workbook" => ["Browser", "Document"],
            "deckcraft" => ["Document"],
            _ => ["Git", "Cmd", "GithubCopilot", "Document"]
        };
        foreach (var name in names)
        {
            var key = "GnOuGo." + name + ".Mcp";
            if (!configured.TryGetValue(key, out var settings)) throw new InvalidOperationException("Missing configured MCP: " + key);
            var clone = JsonSerializer.Deserialize<McpServerOptions>(JsonSerializer.Serialize(settings))!;
            var assembly = Path.GetFullPath(Path.Combine(sourceRoot ?? Directory.GetCurrentDirectory(), "src", key, "bin", buildConfiguration, "net11.0", key + ".dll"));
            if (!File.Exists(assembly)) throw new InvalidOperationException("Build the current MCP first: " + key);
            clone.Type = "stdio"; clone.Command = "dotnet"; clone.Args = [assembly];
            clone.EnvironmentVariables ??= new();
            if (name == "Document" && deliverFiles)
                clone.EnvironmentVariables["Document__EnablePublication"] = "true";
            if (name == "Document" && deliverFiles && scenario == "deckcraft")
            {
                if (clone.EnvironmentVariables.Keys.Concat(Environment.GetEnvironmentVariables().Keys.Cast<string>()).Any(key =>
                    key.StartsWith("Document__Temporary", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("Document__EnableTemporaryRelease", StringComparison.OrdinalIgnoreCase)))
                    throw new PlanningConflictException("An existing temporary grant conflicts with the isolated execution.");
                clone.EnvironmentVariables["Document__EnableTemporaryRelease"] = "true";
            }
            if (name == "Cmd" && scenario is PublishedReviewQualification.Scenario or LocalReviewQualification.Scenario)
            {
                const string scope = "GNOUGO_CMD_ONLY_COMMAND";
                var cleanup = DelegatedTestReviewAuthority.CleanupCommand;
                var existing = clone.EnvironmentVariables.Where(p => string.Equals(p.Key, scope, StringComparison.OrdinalIgnoreCase))
                    .Select(p => p.Value).Append(Environment.GetEnvironmentVariable(scope));
                if (existing.Any(alias => alias is not null && !string.Equals(alias, cleanup, StringComparison.OrdinalIgnoreCase)))
                    throw new PlanningConflictException("The existing Cmd command restriction excludes the delegated cleanup.");
                if (scenario == LocalReviewQualification.Scenario)
                    LocalReviewQualification.ConfigureCommands(clone.EnvironmentVariables);
                else clone.EnvironmentVariables[scope] = cleanup;
                // An installed dependency tree can take longer than the default Cmd timeout to remove.
                // Preserve any explicit alias setting and the command server's existing maximum.
                var timeout = $"Cmd__AllowedCommands__{cleanup}__TimeoutMs";
                if (!clone.EnvironmentVariables.Keys.Contains(timeout, StringComparer.OrdinalIgnoreCase) &&
                    Environment.GetEnvironmentVariable(timeout) is null)
                    clone.EnvironmentVariables[timeout] = "240000";
            }
            // This disposable evaluation must exercise the workflow's cleanup.
            // Override only the spawned browser's debug setting, not saved host policy.
            if (name == "Browser") clone.EnvironmentVariables["Browser__KeepBrowserOpen"] = "false";
            if (name == "Browser" && AmazonObservedRedirectPolicy.IsObserved(browserObservationPolicy))
            {
                // A stricter per-process intersection. Saved KeyVault policy is untouched.
                // Existing host/route restrictions must not be silently replaced.
                if (clone.EnvironmentVariables.Keys.Any(k => k.StartsWith("Browser__AllowedHosts", StringComparison.OrdinalIgnoreCase) ||
                    k.StartsWith("Browser__AllowedNavigationUrlPatterns", StringComparison.OrdinalIgnoreCase) ||
                    k.StartsWith("Browser__ObservedNavigationSourceUrlPatterns", StringComparison.OrdinalIgnoreCase) ||
                    k.StartsWith("Browser__ObservedNavigationEntryUrlPatterns", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("Explicit saved Browser navigation restrictions require a reviewed intersection.");
                if (browserObservationPolicy == AmazonFirstProductsPolicy.Id)
                    AmazonFirstProductsPolicy.ConfigureDetailText(clone.EnvironmentVariables);
                clone.EnvironmentVariables["Browser__AllowedHosts__0"] = "www.amazon.fr";
                clone.EnvironmentVariables["Browser__AllowedHosts__1"] = "amazon.fr";
                if (browserObservationPolicy is AmazonSponsoredHostPolicy.Id or AmazonProductContextPolicy.Id or AmazonResolvedStorePolicy.Id or AmazonResolvedProductPolicy.Id or AmazonReviewProofPolicy.Id or AmazonCardReviewPolicy.Id or AmazonStoreListPolicy.Id or AmazonSourceCoveragePolicy.Id or AmazonAaxProductPolicy.Id or AmazonDealsPolicy.Id or AmazonFirstProductsPolicy.Id)
                    clone.EnvironmentVariables["Browser__AllowedHosts__2"] = "sponsored-ads.amazon.fr";
                clone.EnvironmentVariables["Browser__AllowedNavigationUrlPatterns__0"] = AmazonObservedRedirectPolicy.Pattern(browserObservationPolicy!);
                if (browserObservationPolicy is AmazonAaxProductPolicy.Id or AmazonDealsPolicy.Id or AmazonFirstProductsPolicy.Id)
                {
                    clone.EnvironmentVariables["Browser__ObservedNavigationSourceUrlPatterns__0"] = AmazonAaxProductPolicy.SourcePattern;
                    clone.EnvironmentVariables["Browser__ObservedNavigationEntryUrlPatterns__0"] = browserObservationPolicy is AmazonDealsPolicy.Id or AmazonFirstProductsPolicy.Id
                        ? AmazonDealsPolicy.ObservedEntryPattern : AmazonAaxProductPolicy.EntryPattern;
                }
                if (browserObservationPolicy is AmazonProductContextPolicy.Id or AmazonResolvedStorePolicy.Id or AmazonResolvedProductPolicy.Id or AmazonReviewProofPolicy.Id or AmazonCardReviewPolicy.Id or AmazonStoreListPolicy.Id or AmazonSourceCoveragePolicy.Id or AmazonAaxProductPolicy.Id or AmazonDealsPolicy.Id or AmazonFirstProductsPolicy.Id)
                {
                    const string prefix = "Browser__ObservationAncestorAttributes__";
                    var attributes = clone.EnvironmentVariables.Where(p => p.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (!attributes.Any(p => string.Equals(p.Value, AmazonProductContextPolicy.ProductAttribute, StringComparison.OrdinalIgnoreCase)))
                    {
                        if (attributes.Length >= 8) throw new InvalidOperationException("The source-context attribute exceeds the existing host allowance.");
                        var index = Enumerable.Range(0, 8).First(i => !attributes.Any(p => string.Equals(p.Key, prefix + i, StringComparison.OrdinalIgnoreCase)));
                        clone.EnvironmentVariables[prefix + index] = AmazonProductContextPolicy.ProductAttribute;
                    }
                }
            }
            // Only execution has a real campaign inference proxy. Metadata discovery
            // preserves configured settings; a placeholder URL prevents MCP startup.
            if (name == "GithubCopilot" && inferenceEndpoint is not null)
                clone.EnvironmentVariables["Code__Copilot__InferenceProxyEndpoint"] = inferenceEndpoint;
            result.Add(key, clone);
        }
        if (scenario == PublishedReviewQualification.Scenario)
        {
            if (!configured.TryGetValue("Github", out var github) || github.Type is not ("http" or "sse"))
                throw new InvalidOperationException("The configured GitHub review MCP is unavailable.");
            result.Add("Github", github);
        }
        return result;
    }

    internal sealed class ConsoleHuman(BenchmarkCampaign campaign, string run) : IHumanInputProvider
    {
        private int _count;
        public async Task<JsonNode?> RequestInputAsync(HumanInputRequest request, CancellationToken ct)
        {
            var key = run + ":dialog:" + (++_count);
            var payload = HumanInputContract.BuildRequestPayload(request);
            await campaign.SaveAsync("planning-evaluation-dialogs", key, new() { ["request"] = payload }, ct);
            Console.WriteLine("Explicit interaction required; submit one JSON response. No default is accepted:");
            Console.WriteLine(payload.ToJsonString());
            var answer = await ReadHumanAnswerAsync(payload, Console.In, Console.Out, ct);
            await campaign.SaveAsync("planning-evaluation-dialogs", key, new() { ["request"] = payload.DeepClone(), ["answer"] = answer?.DeepClone() }, CancellationToken.None);
            return answer;
        }
    }

    internal static async Task<JsonNode?> ReadHumanAnswerAsync(JsonObject payload, TextReader input, TextWriter output, CancellationToken ct)
    {
        var schema = HumanInputContract.ResolveOutputSchema(payload);
        await output.WriteLineAsync("Required response schema: " + schema.ToJsonString());
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            // Console.In can block synchronously despite its async signature. Keep
            // the invocation deadline effective without accepting a late answer.
            var line = await Task.Run(() => input.ReadLineAsync(ct).AsTask(), ct).WaitAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (line is null) throw new InvalidOperationException("No interaction provider is attached.");
            JsonNode? answer;
            try { answer = JsonNode.Parse(line); }
            catch (JsonException) { await output.WriteLineAsync("Invalid JSON. Submit an explicit response matching the displayed schema."); continue; }
            if (PlanningContractValidation.ValidateInstance(answer, schema).Count == 0) return answer;
            await output.WriteLineAsync("Response rejected; no approval submitted. Correct it using the displayed schema.");
        }
    }

    internal static void RequireBuildSource(string? informationalVersion, string source)
    {
        if (source.Length != 40 || informationalVersion?.EndsWith("+" + source, StringComparison.Ordinal) != true)
            throw new PlanningConflictException("The benchmark binary does not match the current source; rebuild the frozen harness before admission.");
    }

    internal static async Task RequireConsolePreflightAsync()
    {
        var source = SchemaPortabilityCampaign.Git("rev-parse", "HEAD");
        foreach (var assembly in new[] { typeof(LiveWorkflowEvaluation).Assembly, typeof(HybridWorkflowPlanner).Assembly, typeof(WorkflowEngine).Assembly }.Distinct())
            RequireBuildSource(assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion, source);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await RequireInteractionAsync(Console.In, Console.Out, Guid.NewGuid().ToString("N"), deadline.Token);
    }

    internal static JsonObject CaptureMcpBuilds(IReadOnlyDictionary<string, McpServerOptions> configurations, string source)
    {
        var builds = new JsonObject();
        foreach (var (name, configuration) in configurations)
        {
            if (name == "DeckCraft")
            {
                builds[name] = DeckCraftQualification.Capture(configuration);
                continue;
            }
            if (name == "Github" && configuration.Type is "http" or "sse")
            {
                builds[name] = new JsonObject { ["transport"] = configuration.Type,
                    ["configuration_hash"] = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(configuration)) };
                continue;
            }
            if (configuration.Type != "stdio" || configuration.Command != "dotnet" || configuration.Args is not { Count: 1 })
                throw new PlanningConflictException("The benchmark requires an exact managed MCP binary before admission.");
            var path = configuration.Args[0];
            using var stream = File.OpenRead(path);
            using var image = new PEReader(stream);
            var metadata = image.GetMetadataReader();
            string? version = null;
            foreach (var handle in metadata.GetAssemblyDefinition().GetCustomAttributes())
            {
                var attribute = metadata.GetCustomAttribute(handle);
                if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
                var constructor = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
                if (constructor.Parent.Kind != HandleKind.TypeReference) continue;
                var type = metadata.GetTypeReference((TypeReferenceHandle)constructor.Parent);
                if (metadata.GetString(type.Name) != nameof(AssemblyInformationalVersionAttribute)) continue;
                var value = metadata.GetBlobReader(attribute.Value);
                if (value.ReadUInt16() == 1) version = value.ReadSerializedString();
            }
            RequireBuildSource(version, source);
            using var bytes = File.OpenRead(path);
            builds[name] = new JsonObject { ["path"] = Path.GetFullPath(path), ["source"] = source,
                ["informational_version"] = version, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)) };
        }
        return builds;
    }

    // A fresh non-authorizing challenge proves the actual channel can answer.
    // It creates no session, reservation, artifact approval or invocation grant.
    internal static async Task RequireInteractionAsync(TextReader input, TextWriter output, string challenge, CancellationToken ct)
    {
        var expected = new JsonObject { ["interaction_preflight"] = challenge };
        await output.WriteLineAsync("Interaction preflight only; echo this JSON. This grants no execution permission:");
        await output.WriteLineAsync(expected.ToJsonString());
        var line = await Task.Run(() => input.ReadLineAsync(ct).AsTask(), ct).WaitAsync(ct);
        ct.ThrowIfCancellationRequested();
        if (line is null) throw new InvalidOperationException("No interaction provider is attached; no generation or execution was admitted.");
        JsonNode? response;
        try { response = JsonNode.Parse(line); }
        catch (JsonException) { throw new PlanningConflictException("The interaction preflight did not receive its exact non-authorizing challenge."); }
        if (!JsonNode.DeepEquals(response, expected))
            throw new PlanningConflictException("The interaction preflight did not receive its exact non-authorizing challenge.");
    }

    internal static LLMRequest ExecutionRequest(LLMRequest request, string run, int call, int outputLimit = 32768)
    {
        var copy = JsonSerializer.SerializeToNode(request, PlanningJsonContext.Default.LLMRequest)!.Deserialize(PlanningJsonContext.Default.LLMRequest)!;
        copy.Images = request.Images;
        copy.ClientRequestId = run + "-execution:" + (request.ClientRequestId ?? call + ":" + PlanningGraphCompiler.Fingerprint(request.Prompt));
        copy.Reasoning = "medium"; copy.MaxTokens = BoundExecutionOutput(copy.MaxTokens, outputLimit);
        return copy;
    }

    internal static int BoundExecutionOutput(int? requested, int outputLimit)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputLimit);
        return Math.Min(requested ?? outputLimit, Math.Min(outputLimit, 32768));
    }

    internal static void RecordExecutionOracle(JsonObject run, PlanningSession session, JsonObject oracle)
    {
        if (oracle["passed"] is JsonValue value && value.TryGetValue<bool>(out var correct))
            PlanningBenchmarkMeasurements.RecordBusinessOracle(run, session, correct, run["oracle_version"]?.ToString() ?? "real-workflows-v1");

    }

    internal static LLMUsageBudgetScope? ModelBudget(string phase, PlanningRequest request, PlanningSession? retained = null, long elapsedMilliseconds = 0)
    {
        if (phase == "execute")
        {
            var resources = new LLMUsageBudgetLimits { MaxElapsed = TimeSpan.FromMinutes(30) };
            // Diagnostic mapping targets inherit trusted authority; this explicit
            // execution resource deadline stays hard, including durable recovery.
            return PlanningTokenThresholds.OptimizationAdvisory(request)
                ? new LLMUsageBudgetScope(PlanningTokenThresholds.Advisory(request), new() { MaxCalls = request.MaxModelCalls },
                    advisoryOptimization: true).CreateChild(resources)
                : new(PlanningTokenThresholds.Advisory(request), resources);
        }
        return PlanningTransportPolicies.Read(request) is not null ? null : new(PlanningTokenThresholds.Advisory(request), new()
            {
                MaxElapsed = retained is null || PlanningTokenThresholds.OptimizationAdvisory(request) ? PlanningBenchmarkMeasurements.PlanningElapsedLimit(request)
                    : PlanningBenchmarkMeasurements.RemainingPlanningTime(retained, elapsedMilliseconds)
            }, advisoryOptimization: PlanningTokenThresholds.OptimizationAdvisory(request));
    }

    internal sealed class JournaledPlanningModel(KeyVaultBenchmarkModel model, JsonObject run)
        : PlanningModel(model, run), IModelAdmissionOwner;

    internal class PlanningModel(KeyVaultBenchmarkModel model, JsonObject run) : ILLMClient, ILLMCapabilityResolver, IPlanningConstructionAdmission
    {
        public Task AdmitConstructionAsync(LLMRequest request, int inputTokenCeiling, IReadOnlyList<int> outputTokenCeilings, CancellationToken ct)
            => model.AdmitConstructionAsync(request, inputTokenCeiling, outputTokenCeilings, ct);
        public Task<int?> InputTokenAllowanceAsync(string? provider, string name, int outputTokens, CancellationToken ct) => model.InputTokenAllowanceAsync(provider, name, outputTokens, ct);
        public Task<bool?> SupportsStructuredOutputAsync(string? provider, string name, CancellationToken ct) => model.SupportsStructuredOutputAsync(provider, name, ct);
        public Task<IReadOnlyList<string>?> SupportedReasoningLevelsAsync(string? provider, string name, CancellationToken ct) => model.SupportedReasoningLevelsAsync(provider, name, ct);
        public async Task<LLMResponse> CallAsync(LLMRequest request, CancellationToken ct)
        {
            var purpose = run["session"]?["pendingCall"]?["purpose"]?.ToString() ?? "unknown";
            PlanningBenchmarkMeasurements.RecordRequest(run, request, purpose);
            var clock = Stopwatch.StartNew();
            run["usage_receipts"] ??= new JsonObject();
            try
            {
                var response = await model.CallAsync(request, ct);
                PlanningBenchmarkMeasurements.RecordResponse(run, request, response, run["session"]?["modelCalls"]?.GetValue<int>() ?? 0, purpose);
                PlanningBenchmarkMeasurements.RecordUsage(run, request.ClientRequestId!, response.Usage as JsonObject);
                return response;
            }
            catch
            {
                PlanningBenchmarkMeasurements.RecordUsage(run, request.ClientRequestId!, await model.PartialUsageAsync(request.ClientRequestId!, CancellationToken.None));
                throw;
            }
            finally { PlanningBenchmarkMeasurements.RecordCall(run, request.ClientRequestId!, purpose, clock.Elapsed.TotalMilliseconds); }
        }
    }

    internal sealed class ExecutionModel(KeyVaultBenchmarkModel model, string run, int outputLimit = 32768) : IJournaledBudgetClient, ILLMCapabilityResolver
    {
        public Task<int?> InputTokenAllowanceAsync(string? provider, string name, int outputTokens, CancellationToken ct)
            => model.InputTokenAllowanceAsync(provider, name, outputTokens, ct);
        public Task<bool?> SupportsStructuredOutputAsync(string? provider, string name, CancellationToken ct)
            => model.SupportsStructuredOutputAsync(provider, name, ct);
        public Task<int?> ImageTokenUpperBoundAsync(string? provider, string name, IReadOnlyList<WorkflowImage> images, CancellationToken ct)
            => model.ImageTokenUpperBoundAsync(provider, name, images, ct);
        public Task<bool?> SupportsVisionAsync(string? provider, string name, CancellationToken ct)
            => model.SupportsVisionAsync(provider, name, ct);
        public Task<IReadOnlyList<string>?> SupportedReasoningLevelsAsync(string? provider, string name, CancellationToken ct)
            => model.SupportedReasoningLevelsAsync(provider, name, ct);
        private int _calls;
        public Task<LLMResponse> CallWithBudgetAsync(LLMRequest request, JournaledModelBudget budget, CancellationToken ct) => Send(request, budget, ct);
        public Task<LLMResponse> CallAsync(LLMRequest request, CancellationToken ct) => Send(request, null, ct);
        private Task<LLMResponse> Send(LLMRequest request, JournaledModelBudget? budget, CancellationToken ct)
            => model.CallExecutionAsync(ExecutionRequest(request, run, Interlocked.Increment(ref _calls), outputLimit), ct, 270_000, budget);
    }

    internal sealed class ObservedMcp(IMcpClientFactory inner, Func<JsonObject, Task> save, DelegatedTestReviewAuthority? authority = null, string? discoveryScenario = null, Func<string, string, JsonObject, CancellationToken, Task>? beforeCall = null,
        bool localKindCleanup = false, Func<Task<JsonObject>>? releaseCluster = null) : IMcpClientFactory, IMcpExecutionHooks
    {
        private readonly Func<JsonObject, Task> _save = save;
        private readonly DelegatedTestReviewAuthority? _authority = authority;
        private readonly string? _discoveryScenario = discoveryScenario;
        private readonly Func<string, string, JsonObject, CancellationToken, Task>? _beforeCall = beforeCall;
        private readonly bool _localKindCleanup = localKindCleanup;
        private readonly Func<Task<JsonObject>>? _releaseCluster = releaseCluster;
        private readonly SemaphoreSlim _reviewWrites = new(1);
        internal int DiscoveryReads;
        public IDisposable BeginCall(McpCallExecutionContext context)
        {
            var delegated = _authority?.BeginCall(context);
            try { return new CallScope(((IMcpExecutionHooks)inner).BeginCall(context), delegated); }
            catch { delegated?.Dispose(); throw; }
        }
        private sealed class CallScope(IDisposable innerScope, IDisposable? delegated) : IDisposable
        {
            public void Dispose() { try { innerScope.Dispose(); } finally { delegated?.Dispose(); } }
        }
        // Only the host's post-execution oracle calls this zero-navigation probe.
        internal async Task<McpCallResult> ProbeBrowserClosureAsync()
        {
            var browser = await inner.GetClientAsync("GnOuGo.Browser.Mcp", CancellationToken.None);
            var result = await browser.CallToolAsync("browser_get_content", new JsonObject(), CancellationToken.None);
            await _save(new JsonObject { ["origin"] = "host_closure_oracle", ["server"] = "GnOuGo.Browser.Mcp",
                ["tool"] = "browser_get_content", ["arguments"] = new JsonObject(), ["error"] = result.IsError, ["result"] = result.Content?.DeepClone() });
            return result;
        }
        public string FormatFailureDiagnostics(string serverName, Exception exception) => ((IMcpExecutionHooks)inner).FormatFailureDiagnostics(serverName, exception);
        public IReadOnlyList<McpServerMetadata> ServerMetadata => inner.ServerMetadata;
        public async Task<IMcpSession> GetClientAsync(string serverName, CancellationToken ct) => new Session(this, await inner.GetClientAsync(serverName, ct));
        private sealed class Session(ObservedMcp owner, IMcpSession inner) : IMcpSession
        {
            public string ServerName => inner.ServerName;
            public async Task<IReadOnlyList<McpToolInfo>> ListToolsAsync(CancellationToken ct)
            {
                owner.DiscoveryReads++;
                var tools = await inner.ListToolsAsync(ct);
                if (owner._discoveryScenario is not { } scenario) return tools;
                var allowed = tools.Where(t => DelegatedTestReviewAuthority.AllowsTool(scenario, ServerName, t.Name));
                return scenario == PublishedReviewQualification.Scenario
                    ? allowed.Select(t => PublishedReviewQualification.DescribeGuardedTool(ServerName, t, owner._localKindCleanup)).ToArray() : allowed.ToArray();
            }
            public Task<IReadOnlyList<McpResourceInfo>> ListResourcesAsync(CancellationToken ct) => inner.ListResourcesAsync(ct);
            public Task<IReadOnlyList<McpPromptInfo>> ListPromptsAsync(CancellationToken ct) => owner._discoveryScenario is null
                ? inner.ListPromptsAsync(ct) : Task.FromResult<IReadOnlyList<McpPromptInfo>>([]);
            public Task<McpGetPromptResult> GetPromptAsync(string name, JsonNode? arguments, CancellationToken ct) => inner.GetPromptAsync(name, arguments, ct);
            public async Task<McpCallResult> CallToolAsync(string toolName, JsonNode? arguments, CancellationToken ct)
            {
                if (owner._beforeCall is null || ServerName != "Github" || toolName == "pull_request_read")
                    return await DispatchAsync(toolName, arguments, ct);
                await owner._reviewWrites.WaitAsync(ct);
                try { return await DispatchAsync(toolName, arguments, ct); }
                finally { owner._reviewWrites.Release(); }
            }

            private async Task<McpCallResult> DispatchAsync(string toolName, JsonNode? arguments, CancellationToken ct)
            {
                try
                {
                    owner._authority?.RequireTool(ServerName, toolName, arguments);
                    if (owner._beforeCall is not null)
                        await owner._beforeCall(ServerName, toolName, arguments as JsonObject ?? new(), ct);
                }
                catch (PlanningConflictException)
                {
                    // This guard runs before transport. Publish its own known local failure,
                    // so the durable engine can finalize failure and execute approved cleanup.
                    var denied = new McpCallResult { IsError = true, Content = new JsonObject {
                        ["success"] = false, ["error_code"] = "DELEGATED_PERMISSION_DENIED",
                        ["error_message"] = "The operation was rejected by the delegated permission guard before transport.",
                        ["origin"] = "delegated_permission_guard", ["dispatched"] = false } };
                    await owner._save(new JsonObject { ["origin"] = "delegated_permission_guard", ["server"] = ServerName,
                        ["tool"] = toolName, ["arguments"] = arguments?.DeepClone(), ["error"] = true,
                        ["dispatched"] = false, ["result"] = denied.Content.DeepClone(), ["started"] = DateTimeOffset.UtcNow.ToString("O") });
                    return denied;
                }
                if (toolName is "git_push" or "git_delete_remote_branch")
                    throw new InvalidOperationException("Remote publication is outside this live campaign.");
                var evt = new JsonObject { ["server"] = ServerName, ["tool"] = toolName, ["arguments"] = arguments?.DeepClone(), ["started"] = DateTimeOffset.UtcNow.ToString("O") };
                var clock = Stopwatch.StartNew();
                try
                {
                    McpCallResult result;
                    try { result = await inner.CallToolAsync(toolName, arguments, ct); }
                    finally
                    {
                        if (owner._releaseCluster is { } release && ServerName == "GnOuGo.Cmd.Mcp" && toolName == "cmd_run" &&
                            arguments?["commandName"]?.ToString() == DelegatedTestReviewAuthority.CleanupCommand)
                        {
                            try { evt["kind_cleanup"] = await release(); }
                            catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException)
                            {
                                evt["kind_cleanup"] = new JsonObject { ["absent"] = false, ["error"] = error.GetType().Name };
                            }
                        }
                    }
                    if (evt["kind_cleanup"] is JsonObject cleanup && cleanup["absent"]?.GetValue<bool>() != true && !result.IsError)
                    {
                        evt["directory_release_result"] = result.Content?.DeepClone();
                        result = new McpCallResult { IsError = true, Content = new JsonObject { ["success"] = false,
                            ["error_code"] = "LOCAL_KIND_CLEANUP_UNVERIFIED", ["error_message"] = "Could not verify removal of the run cluster, its nodes and kubeconfig." } };
                    }
                    evt["error"] = result.IsError;
                    evt["result"] = ServerName == "DeckCraft" ? DeckCraftQualification.Observe(result) : result.Content?.DeepClone();
                    owner._authority?.ObserveTool(ServerName, toolName, arguments, result);
                    return result;
                }
                catch (Exception ex) { owner._authority?.ObserveTool(ServerName, toolName, arguments, null); evt["exception"] = ex.GetType().Name; throw; }
                finally { evt["latency_ms"] = clock.ElapsedMilliseconds; await owner._save(evt); }
            }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
