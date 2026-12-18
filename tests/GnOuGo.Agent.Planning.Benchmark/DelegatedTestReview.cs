using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;
using GnOuGo.Planning.Examples;

// Test-host authority only. Neither planner responses nor Judge findings can create a review.
internal sealed record DelegatedTestAuthorization(string Id, string UserAuthorization, string Reviewer,
    string Campaign, string Run, string Scenario, string WorkspaceRoot, string SourceRevision,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? WorkspaceRelativePath = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BrowserObservationPolicy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? ReuseReviewedAuthority = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? PublishReviewedFiles = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? ReleaseStagedInput = null);
internal sealed record DelegatedRequirementReview(string Id, string RequirementHash, List<string> Obligations, string Assessment,
    string UnverifiedAspects = "Business completeness and successful execution remain unverified.");
internal sealed record DelegatedTaskReview(string Id, string TaskHash, string Evidence, string Assessment);
internal sealed record DelegatedReviewEvidence(List<DelegatedRequirementReview> Requirements, List<DelegatedTaskReview> Tasks);
internal sealed record DelegatedTestReviewDocument(PlanningApprovalReview Receipt, DelegatedReviewEvidence Evidence);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(DelegatedTestAuthorization))]
[JsonSerializable(typeof(DelegatedTestReviewDocument))]
[JsonSerializable(typeof(DelegatedReviewEvidence))]
internal partial class DelegatedTestJsonContext : JsonSerializerContext;

internal sealed class DelegatedTestReviewAuthority(DelegatedTestAuthorization authorization,
    DelegatedTestReviewDocument document, string campaign, string run, string scenario, string root, string source, string? authorizedRelativePath = null, string? browserObservationPolicy = null, PublishedReviewQualification? reviewTarget = null, AdaptiveLiveProfile? adaptive = null)
{
    internal const string CleanupCommand = "delete_directory";
    private bool ReusesDecision(bool artifactGate) =>
        authorization.ReuseReviewedAuthority == true && (artifactGate || scenario == LocalReviewQualification.Scenario);
    internal DeckCraftQualification.CorrectionLimit? PresentationCorrections { get; } = scenario == "deckcraft" ? new() : null;
    private string? _boundExecutionId;
    private string ExecutionId => _boundExecutionId ?? run;
    internal void BindServerRun(string executionId)
    {
        if (_boundExecutionId is not null && _boundExecutionId != executionId)
            throw new PlanningConflictException("This authorization is already bound to another execution.");
        _boundExecutionId = executionId;
    }
    private string? _confirmationPrompt;
    private string? _confirmationStep;
    private List<string> _runtimeInvocationSuffixes = [];
    private readonly Dictionary<string, McpCorrelationContext> _activeCalls = new(StringComparer.Ordinal);
    private AgentTaskContext? _activeReview;
    private string? _finishedLocalReviewInvocation;
    private readonly Dictionary<string, string> _browserCursors = new(StringComparer.Ordinal);
    private string? _browserUrl;
    private string? _browserSnapshot;
    private readonly HashSet<string> _observedRedirects = new(StringComparer.Ordinal);
    private readonly List<JsonObject> _searchReads = [];
    private bool _proofReadValidated;

    internal IDisposable BeginCall(McpCallExecutionContext context)
    {
        var call = context.Correlation;
        if (call.ServerName == "GnOuGo.Document.Mcp" && call.MethodName == "document_release_temporary" &&
            (_boundExecutionId is null || call.RunId != _boundExecutionId || call.TenantId != "benchmark" || call.StepType != "mcp.call"))
            throw new PlanningConflictException("Temporary release requires the bound tenant and reviewed execution.");
        if (call.StepType == "agent.run")
        {
            if (adaptive is null) throw new PlanningConflictException("This artifact has no approved agent tools.");
            adaptive.RequireCall(call, ExecutionId);
            return new CallRegistration(() => { });
        }
        if (call.ServerName != "GnOuGo.GithubCopilot.Mcp" || call.MethodName != "code_agent_edit") return new CallRegistration(() => { });
        if (call.TenantId != "benchmark" || call.RunId != ExecutionId || call.StepType != "mcp.call" || call.StepId is null ||
            !_runtimeInvocationSuffixes.Any(s => call.StepId.EndsWith(s, StringComparison.Ordinal)))
            throw new PlanningConflictException("The concrete invocation is outside the reviewed isolated artifact.");
        lock (_activeCalls)
            if (!_activeCalls.TryAdd(call.StepId, call)) throw new PlanningConflictException("Duplicate active delegated invocation.");
        return new CallRegistration(() => { lock (_activeCalls) _activeCalls.Remove(call.StepId); });
    }

    private sealed class CallRegistration(Action release) : IDisposable
    {
        private Action? _release = release;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }

    internal IDisposable BeginLocalReview(AgentTaskContext task)
    {
        if (scenario != LocalReviewQualification.Scenario || task.TenantId != "benchmark" || task.RunId != _boundExecutionId ||
            task.Task.Runner != "coding" || adaptive?.Approves(task) != true ||
            task.Task.Workspace.Replace('\\', '/') != authorizedRelativePath + "/repository" ||
            Interlocked.CompareExchange(ref _activeReview, task, null) is not null)
            throw new PlanningConflictException("The local review permission owner differs from the approved execution.");
        return new CallRegistration(() =>
        {
            Volatile.Write(ref _finishedLocalReviewInvocation, task.InvocationId);
            Interlocked.CompareExchange(ref _activeReview, null, task);
        });
    }

    internal bool FinishedLocalReview(string runId, string? invocationId) =>
        runId == _boundExecutionId && invocationId is not null && invocationId == Volatile.Read(ref _finishedLocalReviewInvocation);
    internal string AuthorizationHash => PlanningGraphCompiler.Fingerprint(
        JsonSerializer.Serialize(authorization, DelegatedTestJsonContext.Default.DelegatedTestAuthorization));
    internal PlanningApprovalReview Receipt => document.Receipt;
    internal static string[] Obligations(string scenario) => scenario switch
    {
        "deckcraft" => ["native_objects", "visual_review", "explicit_edits", "reopen_and_render", "public_artifact", "cleanup"],
        "amazon" => ["search", "observed_product_order", "exact_product_fields", "workbook", "cleanup", "truthful_result"],
        PublishedReviewQualification.Scenario => ["pinned_checkout", "repository_checks", "requested_review", "published_verdict", "inline_comments", "cleanup", "truthful_result"],
        "code" or LocalReviewQualification.Scenario => ["pinned_checkout", "repository_checks", "requested_review", "local_report", "cleanup", "truthful_result"],
        "synthetic" => ["exact_outputs", "declared_effects", "cleanup"],
        PlanningBenchmarkCases.ReadGroupProofCase => ["exact_outputs", "reusable_group_calls", "single_seed_read", "unchanged_workspace"],
        _ => throw new PlanningConflictException("The delegated scenario is not authorized.")
    };

    internal void Validate(PlanningSession state)
    {
        _proofReadValidated = false;
        _observedRedirects.Clear(); _searchReads.Clear();
        AmazonObservedRedirectPolicy.Validate(browserObservationPolicy, scenario);
        if (authorization.BrowserObservationPolicy != browserObservationPolicy)
            throw new PlanningConflictException("The browser scope differs from the frozen host policy.");
        if (authorization.WorkspaceRelativePath != authorizedRelativePath || authorizedRelativePath is { } relative &&
            (Path.IsPathRooted(relative) || !relative.StartsWith("workflows/" + campaign + "/", StringComparison.Ordinal) ||
             relative.Split('/', '\\').Any(segment => segment is "" or "." or "..")))
            throw new PlanningConflictException("The delegated workspace path is not bound to this isolated host authorization.");
        if (string.IsNullOrWhiteSpace(authorization.Id) || string.IsNullOrWhiteSpace(authorization.UserAuthorization) ||
            string.IsNullOrWhiteSpace(authorization.Reviewer) || authorization.Campaign != campaign || authorization.Run != run ||
            authorization.Scenario != scenario || Path.GetFullPath(authorization.WorkspaceRoot) != Path.GetFullPath(root) ||
            authorization.SourceRevision != source || state.Request.TenantId != "benchmark" || state.Request.SessionId != run ||
            document.Receipt.Reviewer != authorization.Reviewer || document.Receipt.AuthorizationHash != AuthorizationHash ||
            document.Receipt.EvidenceHash != PlanningGraphCompiler.Fingerprint(
                JsonSerializer.Serialize(document.Evidence, DelegatedTestJsonContext.Default.DelegatedReviewEvidence)))
            throw new PlanningConflictException("The delegated review does not match its frozen host authorization and evidence.");
        if (scenario == PlanningBenchmarkCases.ReadGroupProofCase &&
            (state.Request.Name != PlanningBenchmarkCases.ReadGroupProofCase ||
             Receipt.Origin != "delegated_test" || Receipt.TenantId != state.Request.TenantId || Receipt.SessionId != run ||
             Receipt.ReviewedRevision != state.Revision || Receipt.ArtifactHash != state.ComputeArtifactHash() ||
             Receipt.ReviewedRequirementIds.Count != state.Requirements?.Outcomes.Count ||
             !Receipt.ReviewedRequirementIds.ToHashSet(StringComparer.Ordinal).SetEquals(state.Requirements?.Outcomes.Select(r => r.Id) ?? []) ||
             SyntheticArtifactOracle.Validate(scenario, state.Plan, state.Catalog).Count != 0))
            throw new PlanningConflictException("The local-read delegation requires the exact proof case and its independently checked artifact.");
        var requirements = state.Requirements?.Outcomes ?? [];
        var reviews = document.Evidence.Requirements;
        if (reviews.Count != requirements.Count || reviews.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count() != reviews.Count ||
            requirements.Any(r => !reviews.Any(v => v.Id == r.Id && v.Assessment == "accepted_with_recorded_uncertainty" && !string.IsNullOrWhiteSpace(v.UnverifiedAspects) &&
                v.RequirementHash == PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(r, PlanningJsonContext.Default.PlanningRequirement)))) ||
            !reviews.SelectMany(r => r.Obligations).ToHashSet(StringComparer.Ordinal).SetEquals(Obligations(scenario)))
            throw new PlanningConflictException("Explicit requirement reviews and independent scenario obligations are incomplete.");
        var tasks = Tasks(state.Plan ?? throw new PlanningConflictException("No reviewable TaskPlan.")).ToArray();
        if (document.Evidence.Tasks.Count != tasks.Length || document.Evidence.Tasks.Select(t => t.Id).Distinct(StringComparer.Ordinal).Count() != tasks.Length ||
            tasks.Any(t => !document.Evidence.Tasks.Any(v => v.Id == t.Id && v.Assessment == "reviewed" && !string.IsNullOrWhiteSpace(v.Evidence) &&
                v.TaskHash == PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(t, PlanningJsonContext.Default.PlanTask)))))
            throw new PlanningConflictException("The bounded task review evidence does not cover this exact artifact.");
        foreach (var task in tasks.Where(t => t.Operation is not null))
        {
            var capability = state.Catalog?.Capabilities.SingleOrDefault(c => (c.Operation?.Id ?? c.Id) == task.Operation)
                ?? throw new PlanningConflictException("A reviewed operation has no owned contract.");
            if (capability.StepType == "agent.run" && adaptive is not null)
            {
                var stages = state.Graph!.Workflows.SelectMany(w => PlanningGraphCompiler.Enumerate(w.Steps.Concat(w.Finally)))
                    .Where(n => n.Type == "agent.run" && n.CapabilityId == capability.Id);
                foreach (var stage in stages) adaptive.BindStage(stage, capability);
            }
            else RequireTool(capability.Server ?? "", capability.Method ?? "", null, inspectOnly: true);
        }
        var confirmation = state.Graph?.Workflows.SingleOrDefault(w => w.Key == state.Graph.Entrypoint)?.Steps
            .SingleOrDefault(s => s.Key == PlanningConfirmationGuards.Confirm && s.InternalRole == "confirmation");
        _confirmationPrompt = confirmation is null ? null : state.Graph!.Summary;
        _confirmationStep = confirmation is null ? null : "/workflow/main/step/n_" + PlanningGraphCompiler.Fingerprint(PlanningConfirmationGuards.Confirm)[..16];
        _runtimeInvocationSuffixes = state.Graph?.Workflows.SelectMany(w => PlanningGraphCompiler.Enumerate(w.Steps.Concat(w.Finally)))
            .Where(n => n.Type == "mcp.call" && state.Catalog?.Capabilities.Any(c => c.Id == n.CapabilityId &&
                c.Server == "GnOuGo.GithubCopilot.Mcp" && c.Method == "code_agent_edit") == true)
            .Select(n => "/step/n_" + PlanningGraphCompiler.Fingerprint(n.Key)[..16]).Distinct(StringComparer.Ordinal).ToList() ?? [];
        _proofReadValidated = scenario == PlanningBenchmarkCases.ReadGroupProofCase;
    }

    internal void RequireProofWorkspace(string workspace)
    {
        if (!_proofReadValidated || Path.GetFullPath(workspace) != Path.GetFullPath(root))
            throw new PlanningConflictException("The seed-read runtime is outside its reviewed isolated workspace.");
        RequirePath("seed.txt", "seed.txt", exact: true);
    }

    internal void PrepareAdaptiveWorkspace(string businessRun)
    {
        var expected = $"workflows/{campaign}/{businessRun}";
        if (string.IsNullOrEmpty(businessRun) || !businessRun.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ||
            authorizedRelativePath != expected || authorization.WorkspaceRelativePath != expected ||
            authorization.Campaign != campaign || Path.GetFullPath(authorization.WorkspaceRoot) != Path.GetFullPath(root))
            throw new PlanningConflictException("The adaptive workspace must match the authorized campaign and run.");
        RequirePath(expected, expected, exact: true);
        Directory.CreateDirectory(Path.GetFullPath(expected, root));
        RequirePath(expected, expected, exact: true);
    }

    internal PlanningCommand Command() => new() { Kind = "approve", ExpectedRevision = Receipt.ReviewedRevision,
        ArtifactHash = Receipt.ArtifactHash, ReviewedRequirementIds = [.. Receipt.ReviewedRequirementIds], ApprovalReviewId = Receipt.Id };

    internal async Task PinAsync(BenchmarkCampaign owner, CancellationToken ct)
    {
        await Pin("authorization", JsonSerializer.SerializeToNode(authorization, DelegatedTestJsonContext.Default.DelegatedTestAuthorization)!.AsObject());
        await Pin("review:" + Receipt.Id, JsonSerializer.SerializeToNode(document, DelegatedTestJsonContext.Default.DelegatedTestReviewDocument)!.AsObject());
        async Task Pin(string suffix, JsonObject value)
        {
            var key = run + ":" + suffix;
            var retained = await owner.LoadAsync("planning-evaluation-delegated-reviews", key, ct);
            if (retained is not null && !JsonNode.DeepEquals(retained, value))
                throw new PlanningConflictException("A retained test authorization or review cannot be replaced.");
            if (retained is null) await owner.SaveAsync("planning-evaluation-delegated-reviews", key, value, ct);
        }
    }

    internal static bool AllowsTool(string scenario, string server, string tool) => scenario switch
    {
        "deckcraft" => server == "DeckCraft" && DeckCraftQualification.Allows(tool) || server == "GnOuGo.Document.Mcp" && tool is "document_publish" or "document_release_temporary",
        "amazon" => server == "GnOuGo.Browser.Mcp" && tool is "browser_get_content" or "browser_close" ||
            server == "GnOuGo.Document.Mcp" && tool is "document_write" or "document_read" or "document_publish",
        PublishedReviewQualification.Scenario => server == "Github" && tool is "pull_request_read" or "pull_request_review_write" or "add_comment_to_pending_review" ||
            server != "GnOuGo.Document.Mcp" && AllowsTool("code", server, tool),
        LocalReviewQualification.Scenario => server != "GnOuGo.GithubCopilot.Mcp" && AllowsTool("code", server, tool),
        "code" => server == "GnOuGo.Git.Mcp" && tool is "git_clone" or "git_repository_info" or "git_status" or "git_diff" or "git_compare_refs" or "git_log" or "git_branches" or "git_checkout" or "git_fetch" ||
            server == "GnOuGo.GithubCopilot.Mcp" && tool is "code_project_summary" or "code_read_file" or "code_search_text" or "code_agent_edit" ||
            server == "GnOuGo.Cmd.Mcp" && tool == "cmd_run" || server == "GnOuGo.Document.Mcp" && tool == "document_write",
        "synthetic" => false, // Synthetic cohorts use local fixtures; no external producer is authorized here.
        PlanningBenchmarkCases.ReadGroupProofCase => server == "filesystem" && tool == "cmd_run",
        _ => false
    };

    internal void RequireTool(string server, string tool, JsonNode? arguments, bool inspectOnly = false)
    {
        if (!AllowsTool(scenario, server, tool)) throw new PlanningConflictException("The operation is outside delegated isolated-test authority.");
        if (tool == "document_publish" && authorization.PublishReviewedFiles != true)
            throw new PlanningConflictException("The reviewed authorization does not grant Files publication.");
        if (tool == "document_release_temporary" && authorization.ReleaseStagedInput != true)
            throw new PlanningConflictException("The reviewed authorization does not grant release of the staged input.");
        if (inspectOnly) return;
        if (arguments is not JsonObject args) throw new PlanningConflictException("Concrete operation arguments are required.");
        if (scenario == PlanningBenchmarkCases.ReadGroupProofCase)
        {
            if (!_proofReadValidated || args.Count != 2 || args["commandName"]?.ToString() != "cat_file" ||
                args["parameters"] is not JsonObject parameters || parameters.Count != 1 || parameters["path"]?.ToString() != "seed.txt")
                throw new PlanningConflictException("Only the reviewed literal seed read is delegated; no other command, argument or path is permitted.");
            RequirePath("seed.txt", "seed.txt", exact: true);
            return;
        }
        var relative = authorizedRelativePath ?? "workflows/" + campaign + "/" + run;
        if (tool == "document_release_temporary")
        {
            if (args.Count != 0) throw new PlanningConflictException("The temporary release accepts no target arguments.");
            RequirePath(relative + "/illustration.png", relative + "/illustration.png", exact: true);
            return;
        }
        if (tool == "document_publish")
        {
            var path = args["filePath"]?.ToString();
            var name = Path.GetFileName(path);
            if (args.Count != 1 || name is null || !ServerFileDelivery.Names(scenario).Contains(name, StringComparer.Ordinal))
                throw new PlanningConflictException("Only the reviewed deliverable may be published.");
            RequirePath(path, relative + "/" + name, exact: true);
            return;
        }
        if (scenario == "deckcraft")
        {
            DeckCraftQualification.CheckArguments(tool, args, Path.Combine(root, relative));
            PresentationCorrections!.BeforeTool(tool);
            return;
        }
        if (tool is "document_write" or "document_read") RequirePath(args["filePath"]?.ToString(), relative + (scenario == "amazon" ? "/products.xlsx" : "/review.json"), exact: true);
        if (tool == "browser_close") { ClearBrowser(); _observedRedirects.Clear(); _searchReads.Clear(); }
        if (tool == "browser_get_content")
        {
            if (args["url"] is { } url)
            {
                if (browserObservationPolicy is AmazonDealsPolicy.Id or AmazonFirstProductsPolicy.Id && Uri.TryCreate(url.ToString(), UriKind.Absolute, out var search) &&
                    search.AbsolutePath == "/s" && !AmazonDealsPolicy.CanAcquireSource(args))
                    throw new PlanningConflictException("The observed-entry search requires observation_complete with no selector.");
                if (!(AmazonObservedRedirectPolicy.IsObserved(browserObservationPolicy)
                    ? AmazonObservedRedirectPolicy.Allows(url.ToString(), browserObservationPolicy!) &&
                        (!AmazonObservedRedirectPolicy.IsEntry(url.ToString(), browserObservationPolicy!) || _observedRedirects.Contains(url.ToString()))
                    : AmazonUrl(url.ToString())) || args["cursor"] is not null)
                    throw new PlanningConflictException("Only authorized product/search reads are permitted.");
                if (browserObservationPolicy is AmazonResolvedStorePolicy.Id or AmazonResolvedProductPolicy.Id or AmazonReviewProofPolicy.Id or AmazonCardReviewPolicy.Id or AmazonStoreListPolicy.Id or AmazonSourceCoveragePolicy.Id or AmazonAaxProductPolicy.Id or AmazonDealsPolicy.Id or AmazonFirstProductsPolicy.Id && new Uri(url.ToString()).AbsolutePath != "/s" &&
                    !_observedRedirects.Contains(url.ToString()))
                    throw new PlanningConflictException("Only the next exact source resolution or a qualified source product link is authorized.");
                if (browserObservationPolicy is not null && new Uri(url.ToString()).AbsolutePath == "/s") { _observedRedirects.Clear(); _searchReads.Clear(); }
                ClearBrowser(); // New navigation invalidates every previously issued cursor before transport.
            }
            else
            {
                lock (_browserCursors)
                    if (_browserUrl is null || args["cursor"] is not { } cursor ||
                        !_browserCursors.TryGetValue(cursor.ToString(), out var snapshot) || snapshot != _browserSnapshot ||
                        args["format"]?.ToString() is not ("observation" or "observation_pages") ||
                        args.Any(p => p.Key is not ("format" or "cursor") && p.Value is not null))
                        throw new PlanningConflictException("A URL-less read requires an exact cursor issued by the current authorized Amazon observation.");
            }
        }
        if (scenario is "code" or PublishedReviewQualification.Scenario or LocalReviewQualification.Scenario)
        {
            if (scenario is PublishedReviewQualification.Scenario or LocalReviewQualification.Scenario && reviewTarget is null)
                throw new PlanningConflictException("The publication grant requires the captured pull request and commits.");
            if (server == "Github")
            {
                if (reviewTarget?.Allows(tool, args) != true) throw new PlanningConflictException("Outside the reviewed PR or publication scope.");
                return;
            }
            var expectedHead = reviewTarget?.Head ?? LiveWorkflowEvaluation.Head;
            if (tool == "git_clone")
            {
                var allowed = reviewTarget?.AllowsClone(args) ??
                    (PublishedReviewQualification.MatchesCloneRemote(args["remoteUrl"]?.ToString(), "AxaFrance", "SmartGuide") && args["branch"]?.ToString() == expectedHead);
                if (!allowed)
                    throw new PlanningConflictException("The repository is not the frozen review target.");
                RequirePath(args["targetDirectory"]?.ToString(), relative + "/repository", exact: true);
            }
            else if (tool == "cmd_run")
            {
                if (scenario == LocalReviewQualification.Scenario && args["commandName"]?.ToString() == LocalReviewQualification.UnitCheck)
                {
                    if (args["parameters"] is not JsonObject values || values.Count != 1)
                        throw new PlanningConflictException("The pinned unit check accepts only its script path.");
                    var checkout = relative + "/repository/";
                    var test = checkout + LocalReviewQualification.UnitScript;
                    var policy = checkout + LocalReviewQualification.PolicyScript;
                    RequirePath(values["path"]?.ToString(), test, exact: true);
                    RequirePath(policy, policy, exact: true);
                    // The fixture imports this sibling using Python's source loader. A precompiled
                    // module or changed source must never enter the executable check.
                    var cache = Path.Combine(root, checkout, ".bin", "__pycache__");
                    if (Path.Exists(cache) || new DirectoryInfo(cache).LinkTarget is not null ||
                        !LocalReviewQualification.MatchesPinnedPython(Path.Combine(root, test), "c79bef01e9c0a1d7c508edb332aa6bbecffd7d8f487079b8b1c7fec70c0ac938") ||
                        !LocalReviewQualification.MatchesPinnedPython(Path.Combine(root, policy), "ce0c5a4a137eb4ce08ef70dc75abc7487096db3ad86f45bc130c988afafdc9c8"))
                        throw new PlanningConflictException("The review check requires the inspected test and policy sources.");
                    return;
                }
                if (args["commandName"]?.ToString() != CleanupCommand) throw new PlanningConflictException("Only confined clone cleanup is delegated to Cmd.");
                RequirePath(args["parameters"]?["path"]?.ToString(), relative + "/repository", exact: true);
            }
            else if (tool != "document_write") RequirePath(args["projectRoot"]?.ToString(), relative + "/repository", exact: true);
            if (tool == "git_checkout" && (args["branchOrCommit"]?.ToString() != expectedHead || args["createBranch"]?.GetValue<bool>() == true))
                throw new PlanningConflictException("Checkout must identify the frozen review head.");
            if (tool == "git_fetch" && args["remoteName"]?.ToString() is not (null or "origin"))
                throw new PlanningConflictException("Fetch must use the frozen clone's origin remote.");
        }
    }

    internal void ObserveTool(string server, string tool, JsonNode? arguments, McpCallResult? result)
    {
        if (server != "GnOuGo.Browser.Mcp" || tool is not ("browser_get_content" or "browser_close")) return;
        if (tool == "browser_close") { _observedRedirects.Clear(); _searchReads.Clear(); }
        if (tool == "browser_close" || result is null || result.IsError || result.Content?["success"]?.GetValue<bool>() != true)
        {
            ClearBrowser();
            if (browserObservationPolicy is AmazonResolvedStorePolicy.Id or AmazonResolvedProductPolicy.Id or AmazonReviewProofPolicy.Id or AmazonCardReviewPolicy.Id or AmazonStoreListPolicy.Id or AmazonSourceCoveragePolicy.Id or AmazonAaxProductPolicy.Id or AmazonDealsPolicy.Id or AmazonFirstProductsPolicy.Id) { _observedRedirects.Clear(); _searchReads.Clear(); }
            return;
        }
        var content = result.Content!;
        var url = content["url"]?.ToString();
        var snapshot = content["observationManifest"]?["id"]?.ToString() ?? content["observation"]?["id"]?.ToString();
        lock (_browserCursors)
        {
            if (url is null || !(AmazonObservedRedirectPolicy.IsObserved(browserObservationPolicy) ? AmazonObservedRedirectPolicy.Allows(url, browserObservationPolicy!) : AmazonUrl(url)) || content["acquisition"]?["navigation"]?["url"] is { } final && final.ToString() != url ||
                arguments?["url"] is null && (url != _browserUrl || snapshot != _browserSnapshot))
            {
                ClearBrowser();
                if (browserObservationPolicy is AmazonResolvedStorePolicy.Id or AmazonResolvedProductPolicy.Id or AmazonReviewProofPolicy.Id or AmazonCardReviewPolicy.Id or AmazonStoreListPolicy.Id or AmazonSourceCoveragePolicy.Id or AmazonAaxProductPolicy.Id or AmazonDealsPolicy.Id or AmazonFirstProductsPolicy.Id) { _observedRedirects.Clear(); _searchReads.Clear(); }
                throw new PlanningConflictException("Browser producer evidence left the authorized URL or observation generation.");
            }
            // A product navigation may enter another search through a redirect,
            // even when its final document is a product. It expires the old source
            // just like an explicit search request; cursor reads add no navigation.
            if (AmazonObservedRedirectPolicy.IsObserved(browserObservationPolicy) && arguments?["url"] is { } requested &&
                !Search(requested.ToString()) && (Search(url) || content["navigationEvidence"]?["hops"] is JsonArray hops &&
                    hops.Any(hop => Search(hop?["url"]?.ToString()))))
            { _observedRedirects.Clear(); _searchReads.Clear(); }
            bool Search(string? value) => value is not null && AmazonObservedRedirectPolicy.Allows(value, browserObservationPolicy!) &&
                new Uri(value).AbsolutePath == "/s";
            _browserUrl = url; _browserSnapshot = snapshot;
            if (browserObservationPolicy is AmazonResolvedStorePolicy.Id or AmazonResolvedProductPolicy.Id or AmazonReviewProofPolicy.Id or AmazonCardReviewPolicy.Id or AmazonStoreListPolicy.Id or AmazonSourceCoveragePolicy.Id or AmazonAaxProductPolicy.Id or AmazonDealsPolicy.Id or AmazonFirstProductsPolicy.Id)
            {
                _searchReads.Add(new JsonObject { ["tool"] = tool, ["error"] = false,
                    ["arguments"] = arguments?.DeepClone(), ["result"] = content.DeepClone() });
                _observedRedirects.Clear();
                foreach (var href in LiveWorkflowOracles.ResolvedSourceAllowedEntries(_searchReads, browserObservationPolicy!)) _observedRedirects.Add(href);
            }
            else if (AmazonObservedRedirectPolicy.IsObserved(browserObservationPolicy) && new Uri(url).AbsolutePath == "/s")
            {
                var observation = new JsonObject { ["tool"] = tool, ["error"] = false,
                    ["arguments"] = arguments?.DeepClone(), ["result"] = content.DeepClone() };
                if (_searchReads.Count >= 101) throw new PlanningConflictException("Search provenance exceeds the physical observation-page bound.");
                _searchReads.Add(observation);
                foreach (var href in LiveWorkflowOracles.CompleteSearchRedirectEntries(_searchReads, browserObservationPolicy!)) _observedRedirects.Add(href);
            }
            if (string.IsNullOrWhiteSpace(snapshot)) return;
            if (content["observationManifest"]?["pages"] is JsonArray pages)
                foreach (var page in pages)
                    if (page?["cursor"]?.ToString() is { Length: > 0 } cursor) _browserCursors[cursor] = snapshot;
            if (content["observation"]?["nextCursor"]?.ToString() is { Length: > 0 } next) _browserCursors[next] = snapshot;
        }
    }

    private void ClearBrowser() { lock (_browserCursors) { _browserCursors.Clear(); _browserUrl = null; _browserSnapshot = null; } }
    private static bool AmazonUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var address) || address.Scheme != "https" || address.UserInfo.Length != 0 ||
            address.Host is not ("www.amazon.fr" or "amazon.fr")) return false;
        var path = address.AbsolutePath; var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return path == "/s" || path.StartsWith("/dp/", StringComparison.Ordinal) || path.StartsWith("/gp/product/", StringComparison.Ordinal) ||
            parts is ["gp", "aw", "d", var asin] && asin.Length == 10 && asin.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9') ||
            parts.Length >= 3 && parts[1] == "dp" && parts[0] != "gp";
    }

    internal bool RequireRuntimeRequest(HumanInputRequest request)
    {
        if (scenario == LocalReviewQualification.Scenario && request.ParentInvocationId is not null)
        {
            var active = Volatile.Read(ref _activeReview);
            if (active is null || !LocalReviewQualification.OwnsFileDialog(active, request))
                throw new PlanningConflictException("The permission must belong to a concrete file operation in the active approved SDK review.");
            var checkout = Path.GetFullPath(active.Task.Workspace, root);
            if (request.Context!["project_path"]?.GetValue<string>() is { } path)
            {
                RequirePath(Path.GetFullPath(path, checkout), checkout, exact: false);
            }
            if (request.Context["project_write_paths"] is JsonArray paths)
            {
                var notes = Path.Combine(checkout, LocalReviewQualification.NotesDirectory);
                foreach (var target in paths)
                    RequirePath(Path.GetFullPath(target!.GetValue<string>(), checkout), notes, exact: false);
            }
            return false;
        }
        if (_confirmationStep is not null && request.RunId == ExecutionId && request.StepId == _confirmationStep &&
            request.ParentInvocationId is null && request.Mode == HumanInputContract.ModeConfirm && request.Prompt == _confirmationPrompt &&
            request.Context is null && request.Fields is null && request.AllowAbandon &&
            request.Choices is { Count: 2 } choices && choices.SequenceEqual(["approve", "reject"]))
            return true; // The unmodified host-owned gate for this reviewed artifact and single execution.
        if (request.RunId != ExecutionId || scenario is not ("code" or PublishedReviewQualification.Scenario) || string.IsNullOrWhiteSpace(request.ParentInvocationId) ||
            !_runtimeInvocationSuffixes.Any(s => request.ParentInvocationId.EndsWith(s, StringComparison.Ordinal)) ||
            !request.StepId.StartsWith(request.ParentInvocationId + "/human/", StringComparison.Ordinal) ||
            request.StepId.Length <= request.ParentInvocationId.Length + "/human/".Length || !Active(request) ||
            request.Context?["mcp_server"]?.ToString() != "GnOuGo.GithubCopilot.Mcp" ||
            request.Context?["mcp_method"]?.ToString() != "code_agent_edit" ||
            request.Fields is not { Count: 1 } fields || fields[0].Name != "answer" ||
            fields[0].Options is not { } options || !options.Contains("Allow once", StringComparer.Ordinal) ||
            !options.Contains("Refuse", StringComparer.Ordinal) || string.IsNullOrWhiteSpace(fields[0].Description) ||
            fields[0].Description!.StartsWith("MCP tool:", StringComparison.Ordinal) ||
            fields[0].Description!.StartsWith("Custom tool:", StringComparison.Ordinal) ||
            fields[0].Description!.StartsWith("Permission kind:", StringComparison.Ordinal) ||
            fields[0].Description!.Contains("Sandbox bypass requested: yes", StringComparison.OrdinalIgnoreCase))
            throw new PlanningConflictException("This runtime request is outside the delegated one-operation review boundary.");
        return false;

        bool Active(HumanInputRequest input)
        {
            lock (_activeCalls)
                return _activeCalls.Count == 1 && _activeCalls.TryGetValue(input.ParentInvocationId!, out var call) &&
                    call.TenantId == "benchmark" && call.RunId == input.RunId &&
                    call.ServerName == input.Context?["mcp_server"]?.ToString() && call.MethodName == input.Context?["mcp_method"]?.ToString();
        }
    }

    internal sealed class Input(BenchmarkCampaign campaign, string run, DelegatedTestReviewAuthority authority) : IHumanInputProvider
    {
        public async Task<JsonNode?> RequestInputAsync(HumanInputRequest request, CancellationToken ct)
        {
            var artifactGate = authority.RequireRuntimeRequest(request);
            var payload = HumanInputContract.BuildRequestPayload(request);
            var hash = PlanningGraphCompiler.Fingerprint(payload.ToJsonString());
            var key = run + ":delegated-dialog:" + hash;
            var record = new JsonObject { ["origin"] = "delegated_test", ["reviewer"] = authority.Receipt.Reviewer,
                ["authorization_hash"] = authority.AuthorizationHash, ["artifact_hash"] = authority.Receipt.ArtifactHash,
                ["request_hash"] = hash, ["request"] = payload };
            var reuse = authority.ReusesDecision(artifactGate);
            if (await campaign.LoadAsync("planning-evaluation-dialogs", key, ct) is { } previous)
            {
                var identity = previous.DeepClone().AsObject();
                identity.Remove("answer");
                if (!reuse || !JsonNode.DeepEquals(identity, record))
                    throw new PlanningConflictException("The recorded dialog does not have reusable authority for this request.");
                if (previous["answer"] is { } saved)
                {
                    ValidateRuntimeAnswer(saved, artifactGate);
                    return saved.DeepClone();
                }
            }
            await campaign.SaveAsync("planning-evaluation-dialogs", key, record, ct);
            if (reuse)
            {
                var approved = new JsonObject { ["response"] = artifactGate ? JsonValue.Create(true) : JsonValue.Create("Allow once") };
                ValidateRuntimeAnswer(approved, artifactGate);
                record["answer"] = approved.DeepClone();
                await campaign.SaveAsync("planning-evaluation-dialogs", key, record, CancellationToken.None);
                return approved;
            }
            Console.WriteLine(artifactGate
                ? "Delegated isolated-test reviewer: confirm this exact reviewed artifact for one execution; respond with a Boolean response."
                : "Delegated isolated-test reviewer: inspect this exact operation and its destination; only Allow once or Refuse is accepted.");
            Console.WriteLine(payload.ToJsonString());
            var response = await LiveWorkflowEvaluation.ReadHumanAnswerAsync(payload, Console.In, Console.Out, ct);
            ValidateRuntimeAnswer(response, artifactGate);
            record["answer"] = response.DeepClone();
            await campaign.SaveAsync("planning-evaluation-dialogs", key, record, CancellationToken.None);
            return response;
        }
    }

    internal static void ValidateRuntimeAnswer([System.Diagnostics.CodeAnalysis.NotNull] JsonNode? response, bool artifactGate)
    {
        if (response is not JsonObject answer)
            throw new PlanningConflictException("Delegation never grants reusable, broad or sandbox-bypass permission.");
        if (artifactGate)
        {
            if (answer["response"] is not JsonValue value || !value.TryGetValue<bool>(out _))
                throw new PlanningConflictException("Artifact confirmation requires an explicit Boolean response.");
            return;
        }
        // Choice input uses the canonical response envelope. The existing MCP
        // bridge maps it to the requested field; forms already use that field.
        // Never permit contradictory aliases to change the downstream decision.
        var canonical = answer["response"]; var named = answer["answer"];
        if (canonical is not null && named is not null && !JsonNode.DeepEquals(canonical, named) ||
            (named ?? canonical)?.ToString() is not ("Allow once" or "Refuse"))
            throw new PlanningConflictException("Delegation requires one unambiguous Allow once or Refuse decision.");
    }

    private void RequirePath(string? path, string expected, bool exact)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new PlanningConflictException("A confined destination is required.");
        var actual = Path.GetFullPath(path, root); var target = Path.GetFullPath(expected, root);
        if (actual != target && (exact || !actual.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
            throw new PlanningConflictException("The operation destination is outside this isolated test.");
        for (var current = new DirectoryInfo(Path.GetDirectoryName(actual)!); current is not null && current.FullName.StartsWith(Path.GetFullPath(root), StringComparison.Ordinal); current = current.Parent)
            if (current.LinkTarget is not null) throw new PlanningConflictException("A symbolic-link destination cannot establish confinement.");
        if (new FileInfo(actual).LinkTarget is not null || new DirectoryInfo(actual).LinkTarget is not null)
            throw new PlanningConflictException("A symbolic-link destination cannot establish confinement.");
    }

    private static IEnumerable<PlanTask> Tasks(TaskPlan plan) => Scope(plan.Root).Concat(plan.Groups.SelectMany(g => Scope(g.Body)));
    private static IEnumerable<PlanTask> Scope(TaskScope scope) => scope.Tasks.Concat(scope.Always).SelectMany(t => new[] { t }
        .Concat(t.Body is null ? [] : Scope(t.Body)).Concat(t.Otherwise is null ? [] : Scope(t.Otherwise)).Concat(t.Branches.SelectMany(Scope)));

    internal sealed class Runtime(IPlanningRuntime inner, DelegatedTestReviewAuthority authority) : IPlanningRuntime, IPlanningApprovalReviewProvider, IPlanningConstructionAdmission
    {
        public Task AdmitConstructionAsync(LLMRequest request, int inputTokenCeiling, IReadOnlyList<int> outputTokenCeilings, CancellationToken ct)
            => inner is IPlanningConstructionAdmission admission ? admission.AdmitConstructionAsync(request, inputTokenCeiling, outputTokenCeilings, ct) : Task.CompletedTask;
        public ICapabilityCatalog Capabilities => inner.Capabilities;
        public Task<PlanningCatalog> DiscoverAsync(PlanningRequest request, CancellationToken ct) => inner.DiscoverAsync(request, ct);
        public Task<LLMResponse> CallAsync(LLMRequest request, string purpose, CancellationToken ct) => inner.CallAsync(request, purpose, ct);
        public Task<IReadOnlyList<PlanningDiagnostic>> ValidateAsync(PlanningArtifactValidationRequest request, CancellationToken ct) => inner.ValidateAsync(request, ct);
        public Task<IReadOnlyList<PlanningDiagnostic>> ValidateCatalogAsync(PlanningCatalog catalog, CancellationToken ct) => inner.ValidateCatalogAsync(catalog, ct);
        public Task CheckpointAsync(PlanningSession session, CancellationToken ct) => inner.CheckpointAsync(session, ct);
        public Task<PlanningApprovalReview> ResolveApprovalReviewAsync(PlanningSession session, string reviewId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested(); authority.Validate(session);
            if (reviewId != authority.Receipt.Id) throw new PlanningConflictException("The test review identity changed.");
            return Task.FromResult(authority.Receipt);
        }
    }
}
