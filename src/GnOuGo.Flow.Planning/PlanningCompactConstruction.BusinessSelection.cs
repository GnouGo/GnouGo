using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    internal const string BusinessSelectionContract = "business_selection_contract";
    internal const string SelectGuidance = """
        Choose one offered action. Use overallProgress, the originals and availableResults to select a coherent remaining business responsibility. Preserve ordering, privacy, reuse, delivery and all original criteria. Group obligations that jointly determine one caller result. Keep unrelated responsibilities distinct.
        Give the block's objective, information needs, expected results, offered dependencies and observable success criteria. When the caller independently verifies delivery, describe the returned evidence and the caller's checks separately. Declarations and reachability describe planned behavior. Consult its review status.
        Compare reviewed blocks and bound caller returns with the remaining obligations. Prioritize a missing required return or its unresolved prerequisite when the earlier responsibilities have already been reviewed. Findings and unresolved needs explain earlier attempts without adding obligations. If accepted work covers the request, use the offered completionRequirementIds for global review. Clarify only missing business facts.
        """;

    internal static PlanningConstructionBlock? CurrentBlock(PlanningSession state) => State(state).Blocks?
        .SingleOrDefault(block => block.Id == State(state).CurrentBlockId);

    internal static IEnumerable<PlanningConstructionCheckpoint> BusinessBlockCheckpoints(PlanningSession state)
    {
        var active = State(state).CurrentBlockId;
        foreach (var checkpoint in state.Construction!.Checkpoints)
            if (checkpoint.Step?.BlockId is { } block && block == active && checkpoint.InvalidatedTaskIds.Count == 0)
                yield return checkpoint;
        if (ReviewedCurrentBlockReconstruction(state) is { } repair) yield return repair;
    }

    internal static bool CandidateCompletesBlock(PlanningSession state) => state.Construction?.Candidate is { } candidate && CandidateCompletesBlock(candidate);

    internal static bool CandidateCompletesBlock(PlanningConstructionCandidate candidate) => candidate.Extension.CompleteBlock == true || candidate.Extension.Complete;

    internal static void ValidateBusinessContract(PlanningSession state)
    {
        if (state.Request.Options[BusinessSelectionContract]?.ToString() != "2" || state.Construction?.Compact?.Blocks is null)
            throw new PlanningConflictException("This retained session has a different construction selection contract. Preserve its issued work and use its captured source; do not relabel technical steps as business blocks.");
        if (State(state).CurrentBlockId is not null && CurrentBlock(state) is null)
            throw new PlanningConflictException("The active business block is missing from its retained construction metadata.");
        if (State(state).CurrentStep is { Kind: not "revision" } step && step.BlockId != State(state).CurrentBlockId &&
            state.Construction?.Candidate?.Reviews.Any(row => row["purpose"]?.ToString() == "construction_transition") != true)
            throw new PlanningConflictException("The implementation cursor belongs to a different business block.");
    }

    // Delivery guidance belongs to implementation. Reviewed block identities use the original business projection.
    private static JsonObject ImplementationBlockContext(PlanningSession state, PlanningConstructionBlock block)
    {
        var context = BusinessBlockContext(state, block);
        var compact = State(state);
        var clauseIds = block.RequirementIds.SelectMany(id => compact.RequirementSources.GetValueOrDefault(id) ?? [])
            .ToHashSet(StringComparer.Ordinal);
        if (compact.CurrentStep is { OutputNames.Count: > 0 } step && step.BlockId == block.Id ||
            compact.Sources.Any(source => source.Outputs is { Count: > 0 } && clauseIds.Contains(source.Id)))
            context["returnBoundary"] = "Bind public outputs from the selected producer on the eligible path. Independent caller checks after return consume these bindings. Keep the producer, workflow checks and failure branch.";
        return context;
    }

    internal static JsonObject BusinessBlockContext(PlanningSession state, PlanningConstructionBlock block)
    {
        var context = new JsonObject
        {
            ["objective"] = block.Objective, ["requirementIds"] = List(block.RequirementIds),
            ["informationNeeds"] = List(block.InformationNeeds), ["expectedResults"] = List(block.ExpectedResults),
            ["dependencies"] = new JsonArray(block.Dependencies.Select(dependency => (JsonNode)new JsonObject
                { ["resultId"] = dependency.ResultId, ["reason"] = dependency.Reason }).ToArray()),
            ["successCriteria"] = List(block.SuccessCriteria)
        };
        if (block.ExactSteps is { } count) context["declaredSteps"] = count;
        if (block.AnswerRevisions is not { Count: > 0 } revisions) return context;
        var pages = State(state).Sources.Where(source => source.Kind == "answer_page" && revisions.Any(revision =>
            source.Id.StartsWith(FormattableString.Invariant($"answer:{revision}:"), StringComparison.Ordinal)));
        var answers = Sources(state, pages.Select(source => source.Id));
        var remainingBytes = ContinuedScopePreviewBytes;
        foreach (var answer in answers.OfType<JsonObject>().Reverse())
        {
            var bytes = System.Text.Encoding.UTF8.GetByteCount(answer["text"]!.ToJsonString());
            if (bytes > remainingBytes) answer.Remove("text");
            else
            {
                remainingBytes -= bytes;
                answer.Remove("evidence");
            }
        }
        if (answers.Count > 0) context["clarificationAnswers"] = answers;
        return context;
    }

    private static string[] BusinessRequirementIds(PlanningSession state, IReadOnlyList<PlanningValidationResult>? coverage = null)
    {
        coverage ??= PlanningCommitments.Assess(state);
        return state.Construction!.Requirements.Where(requirement => requirement.Status != "closed" ||
            coverage.Any(result => result.Id.StartsWith("coverage:" + Uri.EscapeDataString(requirement.Id) + ":", StringComparison.Ordinal) &&
                result.Diagnostics.Any(diagnostic => diagnostic.Required)))
            .Select(requirement => requirement.Id).ToArray();
    }

    internal static JsonObject SelectionContext(PlanningSession state) => SelectionContext(state, new SelectionFacts(state));

    private static JsonArray SelectionRequirements(PlanningSession state, string[] ids, bool paged)
    {
        var requested = EvidenceRequirementIds(state);
        var shown = ids.Concat(requested).ToHashSet(StringComparer.Ordinal);
        var compact = State(state);
        var sources = ids.Length > 8
            ? compact.Sources.Where(source => source.Indexed).ToDictionary(source => source.Id, StringComparer.Ordinal) : null;
        var focus = sources is null ? null : paged && requested.Count > 0 ? requested :
            SelectionAnchor(state).Select(item => item.Id).Concat(requested).ToHashSet(StringComparer.Ordinal);
        JsonNode? Original(PlanningRequirement requirement)
        {
            var id = requirement.Id;
            var text = requirement.Description;
            if (sources is not null && !focus!.Contains(id) &&
                compact.RequirementSources.TryGetValue(id, out var links) && links.Count > 0 &&
                links.All(link => sources.TryGetValue(link, out var source) && source.Version == PlanningGraphCompiler.Fingerprint(source.Text)) &&
                string.Concat(links.Select(link => sources[link].Text)) == text)
                return paged ? null : new JsonObject { ["id"] = id, ["evidence"] = List(links.Select(link => "source:" + link)) };
            return new JsonObject { ["id"] = id, ["original"] = text };
        }
        var rows = new JsonArray(state.Requirements!.Outcomes.Where(item => shown.Contains(item.Id)).Select(Original).OfType<JsonNode>().ToArray());
        CiteSourceRoles(state, rows);
        return rows;
    }

    private static JsonObject SelectionContext(PlanningSession state, SelectionFacts facts)
    {
        var ids = facts.RequirementIds;
        var context = new JsonObject
        {
            ["requirements"] = SelectionRequirements(state, ids, paged: false),
            ["globalConstraints"] = new JsonArray(OriginalGlobalRows(state).OfType<JsonObject>().Select(row => (JsonNode)new JsonObject
                { ["id"] = row["id"]!.DeepClone(), ["text"] = row["text"]!.DeepClone() }).ToArray()),
            ["remainingObligations"] = List(ids),
            ["availableResults"] = facts.Results,
            ["overallProgress"] = OverallProgress(state, facts),
            ["evidence"] = BusinessSelectionEvidence(state)
        };
        AddEvidenceStall(state, context);
        var pageOrder = VisibleOriginalPageOrder(state, context);
        if (ImportedBaseline(state) is { } imported && state.Plan is { } current)
        {
            var symbols = new TaskPlanSymbols(current);
            var surviving = imported.TaskIds.Except(imported.InvalidatedTaskIds, StringComparer.Ordinal).Count(symbols.Tasks.ContainsKey);
            context["importedBaseline"] = new JsonObject
            {
                ["survivingTaskCount"] = surviving,
                ["associatedRequirements"] = List(imported.RequirementIds),
                ["publicBindings"] = List(current.Root.Outputs.Select(o => o.Name)),
                ["reviewedBlocks"] = ReviewedBaselineBlocks(state, imported, symbols),
                ["guidance"] = "Reuse the existing tasks. Continue from freshly reviewed blocks to the remaining obligations and missing deliverable bindings. A planned result still requires execution."
            };
        }
        if (pageOrder.Count > 0) context["originalPageClauseOrder"] = pageOrder;
        var feasibility = BusinessFeasibilityObservations(state);
        if (feasibility.Count > 0) context["feasibilityObservations"] = feasibility;
        var coverage = facts.Findings;
        if (coverage.Count > 0) context["currentPlanFindings"] = coverage;
        // Business reselection can follow a suspended finalization cursor. Keep
        // its unmet need without importing technical cursors, bindings or types.
        var needs = new JsonArray((State(state).SuspendedSteps ?? []).Where(Active)
            .Select(item => (Item: item, Requirements: item.Consumer.RequirementIds.Intersect(ids, StringComparer.Ordinal).ToArray()))
            .Where(item => item.Requirements.Length > 0)
            .Select(item => (JsonNode)new JsonObject { ["requirementIds"] = List(item.Requirements),
                ["need"] = item.Item.Prerequisite.Need, ["basis"] = "model_authored_prerequisite" }).ToArray());
        if (needs.Count > 0) context["unresolvedNeeds"] = needs;
        // A retry must see the rejected business action, while implementation
        // diagnostics and their technical identities remain in their own context.
        var findings = new JsonArray(state.Diagnostics.Where(diagnostic => diagnostic.Required &&
                (diagnostic.Code is "PROPOSAL_ACTION_INVALID" or "CONSTRUCTION_BLOCK_INVALID" or "CONSTRUCTION_COMPLETION_INVALID" ||
                 diagnostic.Code == "PLANNING_RESPONSE_INVALID" && diagnostic.ValidationStage == SelectPurpose))
            .Select(diagnostic => (JsonNode)new JsonObject { ["code"] = diagnostic.Code, ["message"] = diagnostic.Message }).ToArray());
        if (findings.Count > 0) context["actionFindings"] = findings;
        if (!string.IsNullOrWhiteSpace(state.Request.Policy.Instructions)) context["instructions"] = state.Request.Policy.Instructions;
        return context;
    }

    internal static PlanningConstructionCheckpoint? ImportedBaseline(PlanningSession state) =>
        state.Construction!.Checkpoints.FirstOrDefault() is { Sequence: 1, Step: null } first &&
        first.Fragment["transition"]?.ToString() == "accepted_plan_baseline" ? first : null;

    private static JsonArray ReviewedBaselineBlocks(PlanningSession state, PlanningConstructionCheckpoint imported, TaskPlanSymbols symbols)
    {
        var result = new JsonArray();
        foreach (var block in State(state).Blocks ?? [])
        {
            if (block.CompletionCheckpoint is not { } sequence) continue;
            var checkpoint = state.Construction!.Checkpoints.SingleOrDefault(item => item.Sequence == sequence);
            if (checkpoint is not { TaskIds.Count: 0, InvalidatedTaskIds.Count: 0, Step: { DependencyTaskIds.Count: > 0 } step } ||
                step.BlockId != block.Id ||
                checkpoint.Fragment["completeBlock"]?.GetValue<bool>() != true ||
                !step.DependencyTaskIds.All(symbols.Tasks.ContainsKey) ||
                BusinessBlockReview(state, block) is not { } review || review["reviewedTaskIds"] is not JsonArray reviewed ||
                step.DependencyTaskIds.Except(reviewed.Select(id => id!.ToString()), StringComparer.Ordinal).Any()) continue;
            var root = step.BoundaryTransitions?.SingleOrDefault(claim => claim.Scope == "/root");
            if (step.Kind == "close" && checkpoint.PlanHash == checkpoint.BaseHash)
            {
                var owners = ImportedClaimOwners(state, imported, step.DependencyTaskIds);
                if (owners.Length == 0 || owners.Any(owner => owner.Sequence >= sequence)) continue;
            }
            else if (step.Kind != "value" || root is not { CloseScope: false, Outputs.Count: > 0 } ||
                !BoundaryBaselineCurrent(state, checkpoint, review) || !root.Outputs.All(output =>
                    state.Plan!.Root.Outputs.Any(bound => bound.Name == output.Name && JsonNode.DeepEquals(
                        PlanningConstruction.Node(bound.Value, PlanningJsonContext.Default.TaskValue),
                        PlanningConstruction.Node(output.Value, PlanningJsonContext.Default.TaskValue))))) continue;
            var row = new JsonObject
            {
                ["objective"] = block.Objective, ["plannedResults"] = List(block.ExpectedResults),
                ["requirementIds"] = List(checkpoint.RequirementIds), ["completionClaims"] = List(checkpoint.ClosedRequirementIds ?? []),
                ["checkpoint"] = sequence, ["reviewedProducerCount"] = step.DependencyTaskIds.Count, ["executionObserved"] = false
            };
            if (step.Kind == "value") row["boundPublicOutputs"] = List(root!.Outputs.Select(output => output.Name));
            result.Add((JsonNode)row);
        }
        return result;
    }

    private static JsonObject VisibleOriginalPageOrder(PlanningSession state, JsonObject context)
    {
        var compact = State(state);
        var shown = new Dictionary<string, (string Row, string Text)>(StringComparer.Ordinal);
        foreach (var row in context["requirements"]!.AsArray().OfType<JsonObject>())
        {
            var id = row["id"]!.ToString();
            if (row["original"] is { } original && compact.RequirementSources.TryGetValue(id, out var sources) && sources is [var only])
                shown[only] = (id, original.ToString());
        }
        foreach (var row in context["globalConstraints"]!.AsArray().OfType<JsonObject>())
        {
            var id = row["id"]!.ToString();
            shown[id] = (id, row["text"]!.ToString());
        }
        var order = new JsonObject();
        var clausesByPage = compact.Sources.ToLookup(source =>
        {
            var separator = source.Id.LastIndexOf(":clause:", StringComparison.Ordinal);
            return separator >= 0 ? source.Id[..separator] : string.Empty;
        }, StringComparer.Ordinal);
        foreach (var page in compact.Sources.Where(source => source.Indexed && source.Kind == "page"))
        {
            var prefix = page.Id + ":clause:";
            var clauses = clausesByPage[page.Id].ToArray();
            var address = "source:" + page.Id;
            if (state.Construction!.Evidence?[address] is { } retained)
            {
                if (context["stalledEvidence"] is not null && context["evidence"]?[address] is JsonObject displayed &&
                    retained["id"]?.ToString() == page.Id && retained["version"]?.ToString() == page.Version &&
                    displayed["text"]?.ToString() == page.Text && page.Version == PlanningGraphCompiler.Fingerprint(page.Text) &&
                    clauses.Length > 0 && clauses.Select((clause, i) => clause.Indexed && clause.Id == prefix + i &&
                        clause.Version == PlanningGraphCompiler.Fingerprint(clause.Text)).All(valid => valid) &&
                    string.Concat(clauses.Select(clause => clause.Text)) == page.Text)
                {
                    displayed["clauseUtf8Lengths"] = new JsonArray(clauses.Select(clause =>
                        (JsonNode?)JsonValue.Create(System.Text.Encoding.UTF8.GetByteCount(clause.Text))).ToArray());
                    foreach (var clause in clauses)
                        if (context["evidence"]!["source:" + clause.Id]?["text"]?.ToString() == clause.Text)
                            context["evidence"]!.AsObject().Remove("source:" + clause.Id);
                }
                continue;
            }
            if (clauses.Length == 0 || clauses.Where((clause, index) => !clause.Indexed || clause.Id != prefix + index ||
                !shown.TryGetValue(clause.Id, out var visible) || visible.Text != clause.Text).Any() ||
                string.Concat(clauses.Select(clause => clause.Text)) != page.Text) continue;
            order[page.Id] = List(clauses.Select(clause => shown[clause.Id].Row));
        }
        return order;
    }

    private static JsonObject BusinessSelectionEvidence(PlanningSession state)
    {
        var evidence = new JsonObject();
        foreach (var (address, value) in state.Construction!.Evidence ?? [])
        {
            if (address.StartsWith("source:", StringComparison.Ordinal) && value?["text"] is { } text)
                evidence[address] = new JsonObject { ["text"] = text.DeepClone() };
            else if (address.StartsWith("output:", StringComparison.Ordinal))
                evidence[address] = value?.DeepClone();
            else if (address.StartsWith("page:requirements:", StringComparison.Ordinal) || address.StartsWith("page:outputs:", StringComparison.Ordinal))
                // Original rows and overallProgress present these requested
                // pages. Keep their navigation without implementation details.
                evidence[address] = new JsonObject { ["offset"] = value?["offset"]?.DeepClone(),
                    ["total"] = value?["total"]?.DeepClone(), ["next"] = value?["next"]?.DeepClone() };
        }
        return evidence;
    }

    private static JsonArray BusinessCoverageFindings(PlanningSession state, IReadOnlyCollection<string> pending,
        IReadOnlyList<PlanningValidationResult>? coverage = null)
    {
        // Recompute existing contractual gaps even after a close is abandoned.
        // Technical identities and rejection witnesses stay in implementation.
        coverage ??= PlanningCommitments.Assess(state);
        var findings = new JsonArray();
        foreach (var requirement in state.Requirements!.Outcomes.Where(requirement => pending.Contains(requirement.Id)))
        {
            var prefix = "coverage:" + Uri.EscapeDataString(requirement.Id) + ":";
            foreach (var diagnostics in coverage.Where(result => result.Id.StartsWith(prefix, StringComparison.Ordinal))
                .SelectMany(result => result.Diagnostics).Where(diagnostic => diagnostic.Required &&
                    diagnostic.Code is PlanningCommitments.MissingOperation or PlanningCommitments.DisconnectedResult)
                .GroupBy(diagnostic => diagnostic.Code, StringComparer.Ordinal))
            {
                var finding = new JsonObject { ["requirementId"] = requirement.Id, ["finding"] = diagnostics.Key == PlanningCommitments.MissingOperation
                    ? "Declared required behavior has no reachable invocation in the current workflow."
                    : "A declared public result is disconnected from its required producer." };
                if (diagnostics.Key == PlanningCommitments.MissingOperation && state.Plan is { } plan)
                {
                    var operations = diagnostics.Select(diagnostic => diagnostic.Rule).OfType<string>().ToHashSet(StringComparer.Ordinal);
                    var prepared = plan.Groups.SelectMany(group => TaskPlanRevisions.Tasks(group.Body))
                        .Where(task => task.Kind == "operation" && task.Operation is { } operation && operations.Contains(operation))
                        .Select(task => task.Id).ToHashSet(StringComparer.Ordinal);
                    if (state.Construction!.Checkpoints.Any(checkpoint => checkpoint.InvalidatedTaskIds.Count == 0 &&
                        checkpoint.RequirementIds.Contains(requirement.Id, StringComparer.Ordinal) && checkpoint.TaskIds.Any(prepared.Contains)))
                        finding["nextNeed"] = "The required capability is prepared, but the main workflow does not yet use it to produce the requested result. Reuse the accepted contribution and complete its use.";
                }
                findings.Add((JsonNode)finding);
            }
        }
        return findings;
    }

    private static JsonArray BusinessFeasibilityObservations(PlanningSession state)
    {
        // Retain only recorded lookup status, without interpreting provider prose,
        // model navigation claims or empty search results as business infeasibility.
        var pages = state.Discovery.Pages.AsEnumerable().Reverse()
            .DistinctBy(page => (page.SourceId, page.Cursor, page.Query, page.ProducedArtifactKind)).ToArray();
        var observations = new JsonArray();
        if (pages.Any(page => page.UnavailableReason is not null))
            observations.Add((JsonNode?)JsonValue.Create("Some capability checks were unavailable when attempted. Their results do not establish whether the required capabilities exist."));
        if (pages.Any(page => page.NextCursor is { } cursor && !pages.Any(next =>
                next.SourceId == page.SourceId && next.Cursor == cursor && next.Query == page.Query && next.ProducedArtifactKind == page.ProducedArtifactKind)))
            observations.Add((JsonNode?)JsonValue.Create("Some capability checks have uninspected continuation results. Their results do not establish whether the required capabilities exist."));
        return observations;
    }

    private static ILookup<string, string> SurvivingBlockTasks(PlanningSession state) =>
        state.Construction!.Checkpoints.Where(c => c.Step?.BlockId is not null)
            .SelectMany(c => c.TaskIds.Except(c.InvalidatedTaskIds, StringComparer.Ordinal).Select(id => (c.Step!.BlockId!, id)))
            .ToLookup(pair => pair.Item1, pair => pair.id, StringComparer.Ordinal);

    private const string ResultPage = "page:results:";

    private static (JsonArray Rows, int Total, string? Next) BusinessResults(PlanningSession state, IReadOnlySet<string> reached, SelectionFacts facts)
    {
        var tasks = SurvivingBlockTasks(state);
        var available = (State(state).Blocks ?? []).Where(block => facts.Relevant(block) && tasks.Contains(block.Id)).ToArray();
        IEnumerable<PlanningConstructionBlock> page = available;
        string? next = null;
        if (available.Length > TaskInterfacePageSize)
        {
            // The evidence cursor belongs to the accepted plan. Rebuild the
            // displayed authority from surviving tasks, never a saved synopsis.
            var offset = (state.Construction!.Evidence ?? []).Where(pair => pair.Key.StartsWith(ResultPage, StringComparison.Ordinal))
                .Select(pair => pair.Value?["offset"]?.GetValue<int>() ?? 0).LastOrDefault();
            if (offset >= available.Length) offset = 0;
            page = available.Reverse().Skip(offset).Take(TaskInterfacePageSize);
            // Sharing an obligation is only a relevance signal. Keep the
            // active block and its explicit dependencies on every page.
            if (!facts.Selecting && CurrentBlock(state) is { } active)
            {
                var required = active.Dependencies.Select(d => d.ResultId).ToHashSet(StringComparer.Ordinal);
                page = available.Where(b => b.Id == active.Id || required.Contains("result:" + b.Id)).Union(page);
            }
            if (offset + TaskInterfacePageSize < available.Length) next = ResultPage + (offset + TaskInterfacePageSize);
        }
        return (new JsonArray(page
        .Select(block => (JsonNode)new JsonObject
        {
            ["id"] = "result:" + block.Id, ["objective"] = block.Objective, ["plannedResults"] = List(block.ExpectedResults),
            ["requirementIds"] = List(block.RequirementIds), ["successCriteria"] = List(block.SuccessCriteria),
            ["availability"] = "Accepted planned contribution only; planned results are not all established by a partial contribution.",
            ["technicalStatus"] = "accepted_contribution",
            ["connectionStatus"] = BusinessConnectionStatus(state, tasks[block.Id], reached),
            ["reviewStatus"] = BusinessBlockReview(state, block) is not null
                ? "business_completion_reviewed" : "accepted_contribution_pending_business_completion",
            ["executionObserved"] = false
        }).ToArray()), available.Length, next);
    }

    private static string BusinessConnectionStatus(PlanningSession state, IEnumerable<string> tasks, IReadOnlySet<string> reached)
    {
        if (state.Plan is null || !tasks.Any()) return "undetermined";
        return tasks.All(reached.Contains) ? "structurally_reachable" :
            tasks.Any(reached.Contains) ? "partially_reachable" : "not_reachable";
    }

    internal static JsonObject? BusinessBlockReview(PlanningSession state, PlanningConstructionBlock block)
    {
        if (block.CompletionCheckpoint is not { } sequence) return null;
        var history = state.Construction!.Checkpoints.Where(checkpoint => checkpoint.Step?.BlockId == block.Id).ToArray();
        var completion = history.SingleOrDefault(checkpoint => checkpoint.Sequence == sequence);
        if (completion is null || HybridWorkflowPlanner.ReviewedCheckpoint(state, completion) is not { } review) return null;
        var withdrawn = history.Where(checkpoint => checkpoint.InvalidatedTaskIds.Count != 0).ToArray();
        if (withdrawn.Length == 0) return review;

        // A later review of the exact rebuilt plan can supersede withdrawn work.
        if (completion.PlanHash != PlanningConstruction.Hash(state.Plan) || review["reviewedTaskIds"] is not JsonArray reviewed) return null;
        var reviewedIds = reviewed.Select(id => id!.ToString()).ToHashSet(StringComparer.Ordinal);
        // An explicitly selected whole-block closure may review a replacement
        // implementation whose retired tasks no longer exist. Bind this route
        // to the accepted baseline, all block claims and every current action.
        if (completion.Step is { Kind: "close" } && completion.Fragment["completeBlock"]?.GetValue<bool>() == true &&
            withdrawn.All(old => old.Sequence < sequence) &&
            block.RequirementIds.ToHashSet(StringComparer.Ordinal).SetEquals(completion.RequirementIds) &&
            completion.Reviews.Any(row => row["purpose"]?.ToString() == "construction_transition" &&
                row["outcome"]?.ToString() == "selected_business_block_completion" && row["block"]?.ToString() == block.Id &&
                row["baseline"]?.ToString() == completion.BaseHash && row["checkpoint"] is JsonValue referenced &&
                referenced.TryGetValue<int>(out var prior) && prior < sequence &&
                state.Construction!.Checkpoints.Any(checkpoint => checkpoint.Sequence == prior && checkpoint.PlanHash == completion.BaseHash)) &&
            review["context"]?["actions"] is JsonArray actions &&
            reviewedIds.SetEquals(actions.Select(action => action!["id"]!.ToString())) &&
            reviewedIds.SetEquals(TaskPlanRevisions.Tasks(state.Plan!).Select(task => task.Id))) return review;
        return withdrawn.All(old => old.InvalidatedTaskIds.All(id => reviewedIds.Contains(id) &&
            history.Any(next => next.Sequence > old.Sequence && next.Sequence <= sequence &&
                next.InvalidatedTaskIds.Count == 0 && next.TaskIds.Contains(id, StringComparer.Ordinal)))) ? review : null;
    }

    internal static JsonObject SelectionSchema(PlanningSession state)
    {
        var facts = new SelectionFacts(state);
        return SelectionSchema(state, facts, SelectionContext(state, facts));
    }

    private static JsonObject SelectionSchema(PlanningSession state, SelectionFacts facts, JsonObject context)
    {
        var requirements = facts.RequirementIds;
        var completion = facts.CompletionIds;
        var results = facts.Results.Select(result => result!["id"]!.ToString()).ToArray();
        var visibleClauses = context["evidence"]!.AsObject().Where(pair => pair.Value is JsonObject source && source["clauseUtf8Lengths"] is JsonArray)
            .SelectMany(pair => Enumerable.Range(0, pair.Value!["clauseUtf8Lengths"]!.AsArray().Count)
                .Select(index => pair.Key + ":clause:" + index.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToHashSet(StringComparer.Ordinal);
        var compact = State(state);
        var pages = context["overallProgress"]?["requirementsDirectory"] as JsonArray;
        var shown = pages is null ? null : context["requirements"]!.AsArray()
            .SelectMany(row => compact.RequirementSources.GetValueOrDefault(row!["id"]!.ToString()) ?? []).ToHashSet(StringComparer.Ordinal);
        var addresses = compact.Sources.Where(source => source.Indexed &&
                (shown is null || source.Kind != "requirement" || shown.Contains(source.Id))).Select(source => "source:" + source.Id)
            .Concat((pages ?? []).Select(page => page!.ToString()))
            .Concat(ProgressEvidence(state, context).Order(StringComparer.Ordinal))
            .Where(address => !(address.StartsWith("source:", StringComparison.Ordinal) && context["originalPageClauseOrder"]?[address[7..]] is not null))
            .Where(address => !visibleClauses.Contains(address) && state.Construction!.Evidence?.ContainsKey(address) != true).Distinct(StringComparer.Ordinal).ToArray();
        var actions = new JsonArray();
        if (requirements.Length > 0 && results.Length == 0 && PlanningSessionCreation.CompactWire(state))
            actions.Add((JsonNode)PlanningSchemas.Object(("kind", PlanningSchemas.Enum("originals")),
                ("block", PlanningSchemas.Object(("objective", Text(192)),
                    ("requirementIds", PlanningSchemas.Array(PlanningSchemas.Enum(requirements), 1))))));
        if (requirements.Length > 0)
            actions.Add((JsonNode)PlanningSchemas.Object(("kind", PlanningSchemas.Enum("block")), ("block", BusinessBlockSchema(state, requirements, results))));
        if (completion.Length > 0)
            actions.Add((JsonNode)PlanningSchemas.Object(("kind", PlanningSchemas.Enum("completion")),
                ("completionRequirementIds", PlanningSchemas.Array(PlanningSchemas.Enum(completion), completion.Length, completion.Length))));
        if (addresses.Length > 0)
            actions.Add((JsonNode)PlanningSchemas.Object(("kind", PlanningSchemas.Enum("evidence")),
                ("evidenceRequests", PlanningSchemas.Array(PlanningSchemas.Enum(addresses), 1))));
        actions.Add((JsonNode)PlanningSchemas.Object(("kind", PlanningSchemas.Enum("clarification")),
            ("clarifications", PlanningSchemas.Clarifications(PlanningTokenThresholds.OptimizationAdvisory(state.Request)))));
        return PlanningSchemas.Object(("action", new JsonObject { ["anyOf"] = actions }));
    }

    private static JsonObject BusinessBlockSchema(PlanningSession state, string[] requirements, string[] results) =>
        PlanningSchemas.Object(("objective", BusinessText(state, 1024)),
            ("requirementIds", PlanningSchemas.Array(PlanningSchemas.Enum(requirements), 1)),
            ("informationNeeds", PlanningSchemas.Array(BusinessText(state, 1024))), ("expectedResults", PlanningSchemas.Array(BusinessText(state, 1024), 1)),
            ("dependencies", results.Length == 0 ? EmptyArray() : PlanningSchemas.Array(PlanningSchemas.Object(
                ("resultId", PlanningSchemas.Enum(results)), ("reason", BusinessText(state, 512))))),
            ("successCriteria", PlanningSchemas.Array(BusinessText(state, 1024), 1)));

    private static string[] FinalReviewRequirementIds(PlanningSession state) => FinalReviewRequirementIds(state, out _);

    private static string[] FinalReviewRequirementIds(PlanningSession state, out PlanningCompletionValidation.Assessment? assessment,
        bool reconsiderUnstartedBlock = false, bool requireReviewedImport = false)
    {
        assessment = null;
        var construction = state.Construction!;
        var compact = State(state);
        if (state.Plan is not { } plan || state.PendingCall is not null || !construction.OpenScopes.SequenceEqual(["/root"]) ||
            compact.CurrentStep is not null || construction.Candidate is not null || compact.ReplacementScope is not null || state.EditablePaths is not null || state.Diagnostics.Any(diagnostic => diagnostic.Required) ||
            compact.SuspendedSteps?.Any(step => step.Status is "waiting" or "resuming") == true ||
            compact.Sources.Any(source => source.Kind is "page" or "answer_page" or "revision_page" && !source.Indexed) ||
            !IntentDeclarationsComplete(compact) || HasUnfinishedRebuild(state) ||
            plan.Choices.Any(choice => choice.Selected is null) ||
            (state.Requirements?.Outputs ?? []).Any(output => output.Required && plan.Root.Outputs.All(binding => binding.Name != output.Name))) return [];
        var imported = ReviewedScopedBaseline(state);
        var delivery = ImportedBaseline(state) is { } baseline && construction.Checkpoints[^1] is { TaskIds.Count: > 0 } latest &&
            latest.Step is { Scope: "/root", BlockId: { } blockId, OutputNames.Count: > 0 } deliveryStep &&
            compact.Blocks?.SingleOrDefault(block => block.Id == blockId && block.CompletionCheckpoint == latest.Sequence) is { } deliveryBlock &&
            state.Requirements!.Outputs?.Any(output => output.Required && deliveryStep.OutputNames.Contains(output.Name)) == true &&
            ReviewedPublicOutputs(state, deliveryBlock, latest, deliveryStep) ? baseline : null;
        if (requireReviewedImport && imported is null && delivery is null) return [];
        if (compact.CurrentBlockId is not null && !(reconsiderUnstartedBlock && UnstartedBlockRepeatsRequirements(state, imported ?? delivery))) return [];
        var requirements = construction.Requirements.Where(requirement => !RequirementCompletionClaimed(state, requirement.Id))
            .Select(requirement => requirement.Id).ToArray();
        assessment = PlanningCompletionValidation.Assess(state, plan, publishWarnings: false);
        if (assessment.Diagnostics.Any(diagnostic => diagnostic.Required)) return [];
        // The authorized edit has been reviewed in this owner. The independent global
        // judge must now assess the whole workflow, including clauses without task IDs.
        if (imported is not null) return requirements;
        var remaining = requirements.ToHashSet(StringComparer.Ordinal);
        var accepted = construction.Checkpoints.Where(checkpoint => checkpoint.InvalidatedTaskIds.Count == 0).ToArray();
        foreach (var checkpoint in accepted.Where(checkpoint => checkpoint.TaskIds.Count > 0))
            remaining.ExceptWith(checkpoint.RequirementIds);
        if (remaining.Count == 0) return requirements;

        // A selected closure can contribute existing producers without adding a task. This
        // is evidence for a new global review, even when a later answer changed local intent.
        var reachable = assessment.ReachableTaskIds;
        foreach (var block in compact.Blocks ?? [])
        {
            var closure = accepted.SingleOrDefault(checkpoint => checkpoint.Sequence == block.CompletionCheckpoint &&
                checkpoint.Step?.BlockId == block.Id && checkpoint.Fragment["completeBlock"]?.GetValue<bool>() == true);
            if (closure is null) continue;
            if (closure.TaskIds.Count == 0 && closure.Step is { Kind: "close", DependencyTaskIds.Count: > 0 } step &&
                (closure.PlanHash == closure.BaseHash || ReviewedPublicOutputs(state, block, closure, step)) &&
                step.DependencyTaskIds.All(reachable.Contains) && step.DependencyTaskIds.All(id =>
                    CurrentProducerOwner(construction.Checkpoints, id) is { } owner && (owner.Sequence < closure.Sequence || delivery is not null)))
                remaining.ExceptWith(closure.RequirementIds);

            // Answers arrive after selection. Associate only clauses from the actual
            // answer pages of this block when its accepted review still authenticates them.
            if (remaining.Count == 0 || block.AnswerRevisions is not { Count: > 0 } ||
                BusinessBlockReview(state, block)?["context"]?["businessBlock"]?["clarificationAnswers"] is not JsonArray pages) continue;
            var pageIds = pages.OfType<JsonObject>().Select(page => page["id"]!.ToString()).ToArray();
            remaining.RemoveWhere(id => compact.RequirementSources.TryGetValue(id, out var sources) && sources.Count > 0 &&
                sources.All(source => pageIds.Any(page => source.StartsWith(page + ":clause:", StringComparison.Ordinal))));
        }
        return remaining.Count == 0 ? requirements : [];
    }

    private static bool ReviewedPublicOutputs(PlanningSession state, PlanningConstructionBlock block,
        PlanningConstructionCheckpoint checkpoint, PlanningConstructionStep step)
    {
        // A reviewed block can export a selected dependency or a producer it just added.
        if (step.Scope != "/root" || step.OutputNames.Count == 0 || state.Plan is not { } plan ||
            checkpoint.Fragment["outputs"] is not JsonArray { Count: > 0 } outputs ||
            checkpoint.PlanHash != PlanningConstruction.Hash(plan) || BusinessBlockReview(state, block) is null)
            return false;
        var names = step.OutputNames.ToHashSet(StringComparer.Ordinal);
        var cited = step.DependencyTaskIds.Concat(checkpoint.TaskIds).ToHashSet(StringComparer.Ordinal);
        var declared = plan.Root.Outputs.Where(output => names.Contains(output.Name)).ToList();
        return declared.Count == names.Count && declared.Count == outputs.Count &&
            declared.All(output => output.Value is { Kind: "output", Source: { } source } &&
                cited.Contains(source)) &&
            JsonNode.DeepEquals(outputs, JsonSerializer.SerializeToNode(declared, PlanningJsonContext.Default.ListTaskOutput));
    }

    private static PlanningConstructionCheckpoint? ReviewedScopedBaseline(PlanningSession state) =>
        state.Request.Options["accepted_plan_source"] is JsonObject source && source["awaitScopedRevision"]?.GetValue<bool>() == true
            ? ReviewedReconstructionBaseline(state) : null;

    private static PlanningConstructionCheckpoint? ReviewedReconstructionBaseline(PlanningSession state)
    {
        var history = state.Construction!.Checkpoints;
        if (history.Count < 2 || ImportedBaseline(state) is not { } imported ||
            state.Request.Options["accepted_plan_source"] is not JsonObject source ||
            state.Request.Baseline is not { } baseline || state.Plan is not { } plan ||
            source["baselineHash"]?.ToString() != imported.PlanHash || PlanningConstruction.Hash(baseline) != imported.PlanHash ||
            PlanningConstruction.Hash(plan) != history[^1].PlanHash) return null;
        var paths = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 1; index < history.Count; index++)
        {
            var revision = history[index];
            if (revision.BaseHash != history[index - 1].PlanHash || revision.Step is not { } step || step.BaseHash != revision.BaseHash) return null;
            // A reviewed block can leave the accepted plan untouched. It neither
            // replaces a producer nor breaks the chain of reviewed repairs.
            if (step is { Kind: "close", BlockId: { } id } && revision.PlanHash == revision.BaseHash &&
                revision.TaskIds.Count == 0 && revision.Fragment["completeBlock"]?.GetValue<bool>() == true)
            {
                var block = State(state).Blocks?.SingleOrDefault(item => item.Id == id && item.CompletionCheckpoint == revision.Sequence);
                if (block is null || BusinessBlockReview(state, block) is null) return null;
                continue;
            }
            if (step is not { Kind: "revision", BlockId: null } ||
                HybridWorkflowPlanner.RecordedCheckpointReview(state, revision) is null ||
                revision.Fragment["reconstructedTasks"] is not JsonArray { Count: > 0 } reconstructed) return null;
            foreach (var address in reconstructed)
            {
                if (address?.ToString() is not { } path || !TaskPlanRevisions.IsReconstructedTask(path) ||
                    !revision.TaskIds.Contains(path["/tasks/".Length..], StringComparer.Ordinal)) return null;
                paths.Add(path);
            }
        }
        return paths.Count > 0 && paths.All(path => CurrentProducerOwner(history, path["/tasks/".Length..]) is { Step.Kind: "revision" }) &&
            TaskPlanRevisions.PreservesOutsideReconstruction(baseline, plan, [.. paths]) ? imported : null;
    }

    private static bool UnstartedBlockRepeatsRequirements(PlanningSession state, PlanningConstructionCheckpoint? imported)
    {
        if (CurrentBlock(state) is not { CompletionCheckpoint: null } block ||
            state.Construction!.Checkpoints.Any(checkpoint => checkpoint.Step?.BlockId == block.Id)) return false;
        var ids = block.RequirementIds.ToHashSet(StringComparer.Ordinal);
        return imported is not null && ids.Count > 0 && ids.IsSubsetOf(imported.RequirementIds) ||
            State(state).Blocks!.Any(prior => prior.CompletionCheckpoint is not null && ids.SetEquals(prior.RequirementIds));
    }

    internal static void RequestReviewInsteadOfRepeatingBlock(PlanningSession state, IReadOnlyList<string> claims)
    {
        var offered = FinalReviewRequirementIds(state, out _, reconsiderUnstartedBlock: true);
        if (CurrentBlock(state) is null || offered.Length == 0 || claims.Count != offered.Length ||
            !offered.ToHashSet(StringComparer.Ordinal).SetEquals(claims))
            PlanningConstruction.Fail("CONSTRUCTION_COMPLETION_INVALID", "/completionRequirementIds",
                "Only the offered final review may replace a block with no accepted implementation.");
        SetCompletionStep(state, claims);
    }

    internal static void SelectCompletion(PlanningSession state, IReadOnlyList<string> requirements)
    {
        var offered = FinalReviewRequirementIds(state);
        if (offered.Length == 0 || requirements.Count != offered.Length || requirements.Distinct(StringComparer.Ordinal).Count() != requirements.Count ||
            requirements.Except(offered, StringComparer.Ordinal).Any())
            PlanningConstruction.Fail("CONSTRUCTION_COMPLETION_INVALID", "/completionRequirementIds", "Claim only the offered original obligations for final review of accepted contributions.");
        SetCompletionStep(state, requirements);
    }

    private static string[] ReviewedCompletionClaims(PlanningSession state)
    {
        // A staged repair explicitly requests reassessment of the imported workflow.
        // Each reviewed plan may be submitted once. A prior global review only covers its exact baseline.
        if (state.Construction!.Checkpoints is [var imported, .., var latest] && imported.Fragment["transition"]?.ToString() == "accepted_plan_baseline" &&
            state.RequestMeasurements?.Any(row => row.Phase == PlanningConstruction.GlobalPurpose && row.Admission == "admitted" &&
                (row.BaselineHash is null || row.BaselineHash == latest.PlanHash)) != true &&
            FinalReviewRequirementIds(state, out _, reconsiderUnstartedBlock: true, requireReviewedImport: true) is { Length: > 0 } claims)
            return claims;
        var blocks = State(state).Blocks;
        if (blocks is not { Count: > 0 } || blocks.Any(block => BusinessBlockReview(state, block) is null)) return [];
        var offered = FinalReviewRequirementIds(state, out var assessment);
        if (offered.Length == 0 || assessment is null) return [];
        var tasks = SurvivingBlockTasks(state);
        if (blocks.Any(block => BusinessConnectionStatus(state, tasks[block.Id], assessment.ReachableTaskIds) != "structurally_reachable") ||
            offered.Except(blocks.SelectMany(block => block.RequirementIds), StringComparer.Ordinal).Any()) return [];
        return offered;
    }

    internal static PlanningSession? ReconsiderBoundReturns(PlanningSession state)
    {
        if (state.PendingCall is not null || state.EditablePaths is not null || state.Plan is not { } plan ||
            state.Construction is not { Candidate: null, Compact.CurrentStep: { Kind: "value", Scope: "/root",
                DiscoveryComplete: true, BlockId: not null, OutputNames.Count: > 0, OperationIds.Count: 0 } step } ||
            state.Diagnostics.All(d => !d.Required) ||
            state.Diagnostics.Any(d => d.Required && (d.Code != "REPLAN_NO_PROGRESS" || d.Location != "/root")) ||
            step.BaseHash != PlanningConstruction.Hash(plan) ||
            step.OutputNames.Any(name => !plan.Root.Outputs.Any(output => output.Name == name &&
                output.Value is { Kind: "output", Source: { } source } && step.DependencyTaskIds.Contains(source)))) return null;

        // Keep the issued selection, diagnostics and evidence. Abandon this tentative
        // step only if a fresh global review of the unchanged plan is already eligible.
        var proposed = CloneTransitionState(state);
        ArchiveTentativeStep(proposed, State(proposed).CurrentStep!, "The selected public returns already bind the cited accepted producers.");
        proposed.Diagnostics.Clear();
        if (ReviewedCompletionClaims(proposed) is not { Length: > 0 } claims) return null;
        SetCompletionStep(proposed, claims);
        return proposed;
    }

    private static void SetCompletionStep(PlanningSession state, IReadOnlyList<string> requirements)
    {
        var compact = State(state);
        if (compact.CurrentBlockId is { } block)
        {
            compact.RejectedSteps.Add(new JsonObject { ["block"] = block, ["outcome"] = "requested_global_review",
                ["baseline"] = PlanningConstruction.Hash(state.Plan), ["requirements"] = List(requirements) });
            compact.CurrentBlockId = null;
        }
        compact.CurrentStep = new()
        {
            Id = "step_" + (++compact.NextStep), Scope = "/root", Kind = "close", BaseHash = PlanningConstruction.Hash(state.Plan),
            Objective = "Request final business review of the accepted contributions against all original obligations.",
            RequirementIds = state.Construction!.Requirements.Select(requirement => requirement.Id).ToList(),
            CloseRequirementIds = requirements.ToList(), CloseScopes = ["/root"], DiscoveryComplete = true
        };
        state.Diagnostics.Clear();
    }

    internal static void SelectBlock(PlanningSession state, JsonNode proposed, bool originals = false)
    {
        var compact = State(state);
        if (compact.CurrentBlockId is not null || compact.CurrentStep is not null || state.Construction!.Candidate is not null)
            throw new PlanningConflictException("Finish or explicitly suspend the retained business block before selecting another responsibility.");
        var block = proposed.Deserialize(PlanningJsonContext.Default.PlanningConstructionBlock)!;
        if (originals)
        {
            // The referenced clauses remain authoritative throughout construction and review.
            block.ExpectedResults = [block.Objective];
            block.SuccessCriteria = ["All results, constraints and acceptance criteria in the selected original clauses"];
        }
        var tasks = SurvivingBlockTasks(state);
        var available = (compact.Blocks ?? []).Where(b => tasks.Contains(b.Id)).Select(b => "result:" + b.Id).ToHashSet(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(block.Objective) || block.ExpectedResults.Count == 0 || block.SuccessCriteria.Count == 0 ||
            block.ExpectedResults.Concat(block.SuccessCriteria).Concat(block.InformationNeeds).Any(string.IsNullOrWhiteSpace) ||
            block.RequirementIds.Count == 0 || block.RequirementIds.Distinct(StringComparer.Ordinal).Count() != block.RequirementIds.Count ||
            block.RequirementIds.Except(BusinessRequirementIds(state), StringComparer.Ordinal).Any() ||
            block.Dependencies.Any(dependency => !available.Contains(dependency.ResultId) || string.IsNullOrWhiteSpace(dependency.Reason)))
            PlanningConstruction.Fail("CONSTRUCTION_BLOCK_INVALID", "/block", "Select an observable business responsibility tied to original obligations and existing results.");
        block.Id = "block_" + (compact.Blocks!.Count + 1);
        block.AnswerRevisions = null;
        block.CompletionCheckpoint = null;
        compact.Blocks.Add(block); compact.CurrentBlockId = block.Id;
        state.Diagnostics.Clear();
    }

    private static JsonObject BusinessText(PlanningSession state, int maximum) =>
        PlanningTokenThresholds.OptimizationAdvisory(state.Request) ? PlanningSchemas.Type("string") : Text(maximum);

    private static JsonArray List(IEnumerable<string> values) => new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
}
