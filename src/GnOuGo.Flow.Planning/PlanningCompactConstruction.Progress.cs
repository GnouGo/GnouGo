using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    internal static JsonObject? InspectOverallProgress(PlanningSession state)
    {
        if (state.Requirements is null || state.Construction?.Compact is null) return null;
        var facts = new SelectionFacts(state);
        var view = OverallProgress(state, facts);
        var compact = State(state);
        var tracked = state.Construction.Requirements.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var remaining = facts.RequirementIds.ToHashSet(StringComparer.Ordinal);
        var accepted = state.Construction.Checkpoints.Where(checkpoint => checkpoint.InvalidatedTaskIds.Count == 0)
            .SelectMany(checkpoint => checkpoint.RequirementIds.Select(id => (id, checkpoint.Sequence))).ToHashSet();
        view["originalRequestHash"] = PlanningGraphCompiler.Fingerprint(state.Request.Prompt);
        view["originalObligations"] = new JsonArray(state.Requirements.Outcomes.Select(requirement =>
        {
            var tracking = tracked.GetValueOrDefault(requirement.Id);
            return (JsonNode)new JsonObject
            {
                ["id"] = requirement.Id,
                ["sources"] = List((compact.RequirementSources.GetValueOrDefault(requirement.Id) ?? []).Select(id => "source:" + id)),
                ["checkpointStatus"] = tracking?.Status,
                ["remaining"] = remaining.Contains(requirement.Id),
                ["acceptedCheckpoints"] = new JsonArray((tracking?.Checkpoints ?? []).Where(sequence => accepted.Contains((requirement.Id, sequence)))
                    .Select(sequence => (JsonNode?)JsonValue.Create(sequence)).ToArray())
            };
        }).ToArray());
        if (PlanningProgress.DeliveryIntervals(state) is { } intervals) view["deliveryIntervals"] = intervals;
        view["acceptedContributions"] = facts.Results.DeepClone();
        view["compositionFindings"] = facts.Findings.DeepClone();
        view["technicalFindings"] = new JsonArray(facts.TechnicalFindings.Select(finding => (JsonNode)new JsonObject
        {
            ["code"] = finding.Code, ["location"] = finding.Location, ["message"] = finding.Message,
            ["required"] = finding.Required, ["rule"] = finding.Rule
        }).ToArray());
        return view;
    }
    // Request-local facts only. Reuse the ordinary completion assessment when it
    // ran; otherwise coverage and contribution reachability share one traversal.
    private sealed class SelectionFacts
    {
        internal SelectionFacts(PlanningSession state, bool implementation = false)
        {
            CompletionIds = FinalReviewRequirementIds(state, out var assessment, reconsiderUnstartedBlock: implementation);
            TechnicalFindings = assessment?.Diagnostics.Where(diagnostic => diagnostic.Required).ToArray() ?? [];
            TechnicalValidation = assessment is null ? "not_assessed" : TechnicalFindings.Count > 0 ? "blocked" : "passed";
            var bindings = assessment is null && state.Plan is { } plan ? new CommitmentBindings(plan) : null;
            Bindings = bindings;
            Coverage = assessment?.Coverage ?? PlanningCommitments.Assess(state, bindings);
            var reachable = assessment?.ReachableTaskIds ?? bindings?.ReachableTaskIds ?? new HashSet<string>(StringComparer.Ordinal);
            RequirementIds = BusinessRequirementIds(state, Coverage);
            Active = implementation ? CurrentBlock(state) : null;
            (Results, ResultCount, NextResults) = BusinessResults(state, reachable, this);
            Findings = BusinessCoverageFindings(state, RequirementIds, Coverage);
        }

        private PlanningConstructionBlock? Active { get; }
        internal bool Relevant(PlanningConstructionBlock block) => Active is null || block.Id == Active.Id ||
            Active.Dependencies.Any(d => d.ResultId == "result:" + block.Id) || block.RequirementIds.Any(Active.RequirementIds.Contains);
        internal CommitmentBindings? Bindings { get; }
        internal IReadOnlyList<PlanningValidationResult> Coverage { get; }
        internal string[] RequirementIds { get; }
        internal string[] CompletionIds { get; }
        internal string TechnicalValidation { get; }
        internal IReadOnlyList<PlanningDiagnostic> TechnicalFindings { get; }
        internal JsonArray Results { get; }
        internal int ResultCount { get; }
        internal string? NextResults { get; }
        internal bool Selecting => Active is null;
        internal JsonArray Findings { get; }
    }

    internal static LLMRequest SelectionRequest(PlanningSession state)
    {
        var facts = new SelectionFacts(state);
        var context = SelectionContext(state, facts);
        var schema = SelectionSchema(state, facts, context);
        var guidance = PlanningSessionCreation.CompactWire(state) && facts.ResultCount == 0
            ? "Select one coherent responsibility. Prefer originals to inherit the exact requirements, results and restrictions by ID. Give a short objective. Group clauses for the same deliverable. Use block for additional criteria or information needs. Read missing originals. Clarify only missing business facts."
            : SelectGuidance;
        var request = Request(guidance, context, schema, SelectPurpose);
        if (context["overallProgress"]?["requirementsDirectory"] is null ||
            context["requirements"] is not JsonArray rows || !rows.Any(row => row?["evidence"] is JsonArray)) return request;
        var wire = PlanningModelCalls.PrepareRequest(state, SelectPurpose, request.Prompt, schema);
        if (ModelRequestAdmission.EstimateTokens(wire) <= PlanningConstructionInputPolicy.EffectiveLimit(state.Request, SelectPurpose))
            return request;

        // Keep every remaining ID. Focus the requested originals and link
        // back to the other pages using the existing evidence protocol.
        context["requirements"] = SelectionRequirements(state, facts.RequirementIds, paged: true);
        if (context.Remove("originalPageClauseOrder") && VisibleOriginalPageOrder(state, context) is { Count: > 0 } order)
            context["originalPageClauseOrder"] = order;
        var directory = new JsonArray();
        for (var offset = 0; offset < state.Requirements!.Outcomes.Count;)
        {
            directory.Add((JsonNode)("page:requirements:" + offset));
            offset += RequirementPage(state, offset).Length;
        }
        context["overallProgress"]!["requirementsDirectory"] = directory;
        return Request(guidance + " Read the offered requirement pages in original order for remaining IDs without text.",
            context, SelectionSchema(state, facts, context), SelectPurpose);
    }

    internal static LLMRequest ImplementationRequest(PlanningSession state) => ImplementationRequest(state, null, null);

    private static LLMRequest ImplementationRequest(PlanningSession state, ImplementationDirectory? directory, JsonObject? context)
    {
        directory ??= new(state);
        context ??= ImplementationContext(state, directory);
        return Request(state, ImplementationGuidance(state), context, null, ImplementationPurpose, directory);
    }

    // Project only proved gaps for the active responsibility. Coverage uses
    // invocation reachability, while the directory may also contain a prepared
    // but as yet uncalled group. Neither fact authorizes an operation.
    private static JsonArray UnmetCommitments(PlanningSession state, SelectionFacts facts, TaskPlanSymbols symbols)
    {
        var rows = new JsonArray();
        var violations = facts.Coverage.Where(result => result.Outcome == "violation")
            .Select(result => result.Id).ToHashSet(StringComparer.Ordinal);
        var block = CurrentBlock(state);
        var groups = ClosedGroups(state);
        var bindings = facts.Bindings;
        var remaining = ContinuedScopePreviewBytes;
        var contracts = RetainedContracts(state).ToLookup(TaskOperations.Id, StringComparer.Ordinal);
        var obligations = state.Requirements!.Outcomes.Where(r => facts.RequirementIds.Contains(r.Id) &&
            (block is null || block.RequirementIds.Contains(r.Id)))
            .SelectMany(requirement => (requirement.Commitments ?? []).Select((commitment, index) => (requirement, index, commitment)))
            .OrderByDescending(item => item.commitment.Result is not null);
        foreach (var (requirement, index, commitment) in obligations)
        {
            var prefix = "coverage:" + Uri.EscapeDataString(requirement.Id) + ":" + index;
            var missing = violations.Contains(prefix + ":operation");
            var capability = UniqueAllowedContract(state, contracts[commitment.Operation]);
            if (capability is not null && !missing && !violations.Contains(prefix + ":result")) continue;
            var row = new JsonObject { ["requirementId"] = requirement.Id, ["operation"] = commitment.Operation,
                ["version"] = capability?.Version, ["gap"] = capability is null ? "contract" : missing ? "invocation" : "producer_connection" };
            if (commitment.Result is { } result)
            {
                row["port"] = result.Port;
                row["output"] = result.Output;
            }
            if (capability?.ArtifactContract?.Locations?.Any(location => location.Action == "release") == true)
                row["resourceAction"] = "release";
            var owners = symbols.Tasks.Values.Where(site => site.Task.Operation == commitment.Operation &&
                CurrentProducerOwner(state.Construction!.Checkpoints, site.Task.Id) is not null).Take(2).ToArray();
            if (capability is null)
            {
                // A named but unavailable contract supplies neither a producer
                // nor new rights. Discovery still checks policy and versions.
                row["needs"] = "exact_allowed_contract";
            }
            else if (missing && owners is [var owner] && owner.Scope.Group is { } group && groups.Contains(group.Id))
            {
                row["group"] = group.Id;
                row["groupEvidence"] = "group:" + group.Id;
            }
            else if (!missing && state.Plan is { } current &&
                (bindings ??= new(current)).Operations(commitment.Operation).Any(site => site.Conditional))
            {
                row["path"] = "conditional";
                row["needs"] = "Trace the guard, success and failure exports to a common result. Preserve the observed cause on each failure path.";
            }
            else if (!missing && commitment.Result is { } target && state.Plan is { } plan &&
                (bindings ??= new(plan)).Operations(commitment.Operation) is [{ Conditional: false } occurrence] &&
                CurrentProducerOwner(state.Construction!.Checkpoints, occurrence.Task.Id) is not null)
            {
                // Walk the same lineage used by final validation, starting at
                // caller-visible exports. A group body is private to its call.
                var matching = (from task in plan.Root.Tasks
                                where CurrentProducerOwner(state.Construction.Checkpoints, task.Id) is not null &&
                                    !symbols.Scopes.Any(scope => scope.Owner == task && state.Construction.OpenScopes.Contains(scope.Path))
                                from port in NavigationPorts(state, task, acceptedOnly: true)
                                where bindings.Result(new() { Kind = "output", Source = task.Id, Port = port },
                                    commitment.Operation, target.Port) == CommitmentBindings.Evidence.Established
                                select (task.Id, port)).Take(2).ToArray();
                if (matching is [var exact])
                {
                    row["producer"] = exact.Id;
                    row["producerPort"] = exact.port;
                    row["evidence"] = "task:" + exact.Id;
                }
            }
            remaining -= System.Text.Encoding.UTF8.GetByteCount(row.ToJsonString());
            if (remaining < 0) break;
            rows.Add((JsonNode)row);
            if (rows.Count == TaskInterfacePageSize) break;
        }
        // Prefer a proved connection to existing behavior, then a prepared
        // invocation. These hints never choose the meaning of a compatible port.
        return new JsonArray(rows.OrderByDescending(row => row!["producer"] is not null)
            .ThenByDescending(row => row!["group"] is not null).Select(row => row!.DeepClone()).ToArray());
    }

    private static void PresentResultInterfaces(PlanningSession state, JsonObject context, JsonArray gaps, TaskPlanSymbols symbols)
    {
        var remaining = ContinuedScopePreviewBytes;
        var ids = symbols.Tasks.Keys.ToList();
        foreach (var id in gaps.Select(row => row!["producer"]?.ToString()).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            var offset = ids.IndexOf(id) / TaskInterfacePageSize * TaskInterfacePageSize;
            var address = FormattableString.Invariant($"page:interfaces:{offset}");
            if (offset == State(state).InterfaceOffset || context["evidence"]?[address] is not null) continue;
            var page = InterfaceDirectory(state, null, offset);
            if (!page.Any(row => row!["task"]?.ToString() == id)) continue;
            remaining -= System.Text.Encoding.UTF8.GetByteCount(page.ToJsonString());
            if (remaining < 0) break;
            context["evidence"] ??= new JsonObject();
            context["evidence"]![address] = page;
        }
    }

    private static HashSet<string> ProgressEvidence(PlanningSession state, JsonObject context)
    {
        var progress = context["overallProgress"];
        return NavigationEvidence(state, new[] { progress?["requirementsDirectory"], progress?["nextDeclaredResults"], progress?["nextResults"],
            progress?["expectedResults"], progress?["declaredResults"], progress?["missingDeliverableBindings"] }
            .Concat((context["evidence"] as JsonObject ?? []).Where(pair => pair.Key.StartsWith("page:requirements:", StringComparison.Ordinal) ||
                pair.Key.StartsWith("page:outputs:", StringComparison.Ordinal)).Select(pair => pair.Value?["next"])));
    }

    private static IEnumerable<TaskInput> RequiredOutputs(PlanningSession state) =>
        (state.Requirements?.Outputs ?? []).Where(output => output.Required);

    private static IEnumerable<TaskInput> MissingOutputs(PlanningSession state)
    {
        var bound = state.Plan?.Root.Outputs.Select(binding => binding.Name).ToHashSet(StringComparer.Ordinal);
        return RequiredOutputs(state).Where(output => bound?.Contains(output.Name) != true);
    }

    private static IEnumerable<(string Requirement, string Name)> DeclaredOutputs(PlanningSession state)
    {
        var compact = State(state);
        return (from source in compact.Sources
                where source.Indexed && source.Outputs is { Count: > 0 } && source.Version == PlanningGraphCompiler.Fingerprint(source.Text)
                join origin in compact.RequirementSources.SelectMany(pair => pair.Value.Select(id => (id, pair.Key)))
                    on source.Id equals origin.id
                from output in source.Outputs!
                select (origin.Key, output.Name)).Distinct();
    }

    private static JsonObject OverallProgress(PlanningSession state, SelectionFacts facts)
    {
        var compact = State(state);
        var originals = state.Requirements?.Outcomes ?? [];
        var shown = originals.Count <= 3 ? originals.ToArray() : SelectionAnchor(state);
        if (shown.Length == 0) shown = originals.Take(3).ToArray();
        var shownIds = shown.Select(requirement => requirement.Id).ToHashSet(StringComparer.Ordinal);
        var outputs = state.Requirements?.Outputs ?? [];
        var outputPage = OutputPage(state);
        var shownOutputs = outputPage.Select(output => output.Name).ToHashSet(StringComparer.Ordinal);
        var missing = MissingOutputs(state);
        var links = DeclaredOutputs(state).ToArray();
        var declarations = links.ToLookup(link => link.Name, link => link.Requirement, StringComparer.Ordinal);
        if (CurrentBlock(state) is { } block)
            missing = missing.OrderByDescending(output => declarations[output.Name].Any(block.RequirementIds.Contains));
        var missingOutputs = missing.ToArray();
        var declared = new JsonArray(outputPage.Select(output =>
        {
            var binding = state.Plan?.Root.Outputs.FirstOrDefault(item => item.Name == output.Name);
            var connections = (state.Requirements?.Outcomes ?? []).SelectMany(requirement =>
                (requirement.Commitments ?? []).Select((commitment, index) => (requirement, commitment, index)))
                .Where(item => item.commitment.Result?.Output == output.Name)
                .Select(item => facts.Coverage.SingleOrDefault(result => result.Id ==
                    "coverage:" + Uri.EscapeDataString(item.requirement.Id) + ":" + item.index + ":result")?.Outcome).ToArray();
            var declaration = new JsonObject
            {
                ["name"] = output.Name, ["required"] = output.Required, ["evidence"] = "output:" + output.Name,
                ["bindingStatus"] = binding is null ? "not_bound" : "accepted_declaration",
                ["producerConnection"] = connections.Length == 0 ? "not_required" : connections.Contains("violation", StringComparer.Ordinal)
                    ? "disconnected" : connections.All(outcome => outcome == "verified") ? "established" : "unverified"
            };
            if (declarations.Contains(output.Name)) declaration["declaredBy"] = List(declarations[output.Name]);
            if (binding?.Value is { Kind: "output", Source: { } source } &&
                state.Plan!.Root.Tasks.Any(task => task.Id == source))
            {
                var owners = state.Construction!.Checkpoints.Where(checkpoint =>
                        checkpoint.InvalidatedTaskIds.Count == 0 && checkpoint.TaskIds.Contains(source))
                    .Select(checkpoint => checkpoint.Step?.BlockId).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
                if (owners.Length == 1 && facts.Results.Any(result => result!["id"]!.ToString() == "result:" + owners[0]))
                    declaration["directSourceContribution"] = "result:" + owners[0];
            }
            return (JsonNode)declaration;
        }).ToArray());
        // Originals, criteria and accepted contribution descriptions already have
        // canonical presentation/evidence. Index them without copying their text,
        // schemas, technical scopes or operation identities into another view.
        var contributions = state.Construction!.Checkpoints.Where(c => c.InvalidatedTaskIds.Count == 0 && c.TaskIds.Count > 0)
            .SelectMany(c => c.RequirementIds).ToHashSet(StringComparer.Ordinal);
        var remaining = facts.RequirementIds.ToHashSet(StringComparer.Ordinal);
        var view = new JsonObject
        {
            ["expectedResultCount"] = originals.Count,
            ["expectedResults"] = new JsonArray(shown.Select(requirement => (JsonNode)new JsonObject
            {
                ["requirementId"] = requirement.Id, ["evidence"] = "requirement:" + requirement.Id,
                ["publicOutputs"] = List(links.Where(link => link.Requirement == requirement.Id).Select(link => link.Name).Where(shownOutputs.Contains))
            }).ToArray()),
            ["requirementsDirectory"] = originals.Count > shown.Length ? "page:requirements:0" : null,
            ["globalConstraints"] = List(compact.GlobalSourceIds.Select(id => "source:" + id)),
            ["acceptedResults"] = List(facts.Results.Select(result => result!["id"]!.ToString())),
            ["remainingObligationCount"] = facts.RequirementIds.Length,
            ["remainingObligations"] = List(facts.RequirementIds.Where(shownIds.Contains)),
            ["compositionFindingsAt"] = facts.Findings.Count == 0 ? null : "/currentPlanFindings",
            ["declaredResults"] = declared,
            ["declaredResultCount"] = outputs.Count,
            ["nextDeclaredResults"] = compact.OutputOffset + 8 < outputs.Count ? "page:outputs:" + (compact.OutputOffset + 8) : null,
            ["missingDeliverableBindingCount"] = missingOutputs.Length,
            ["missingDeliverableBindings"] = new JsonArray(missingOutputs.Take(8).Select(output =>
            {
                var item = new JsonObject { ["name"] = output.Name, ["evidence"] = "output:" + output.Name,
                    ["directory"] = shownOutputs.Contains(output.Name) ? null : "page:outputs:" + (outputs.IndexOf(output) / 8 * 8) };
                if (declarations.Contains(output.Name)) item["declaredBy"] = List(declarations[output.Name]);
                return (JsonNode)item;
            }).ToArray()),
            ["completionAvailable"] = facts.CompletionIds.Length > 0,
            ["technicalValidation"] = facts.TechnicalValidation,
            ["technicalNeed"] = facts.TechnicalValidation == "blocked"
                ? "Resolve the remaining interface, binding or boundary violations before final business review." : null,
            ["globalReview"] = "required", ["globalReviewCurrent"] = HybridWorkflowPlanner.ConstructionArtifactReviewValid(state),
            ["executionObserved"] = false
        };
        foreach (var item in view["expectedResults"]!.AsArray().OfType<JsonObject>())
        {
            var id = item["requirementId"]!.ToString();
            if (contributions.Contains(id))
                item["contribution"] = remaining.Contains(id) ? "partial_or_unreviewed" : "reviewed";
            var prefix = "coverage:" + Uri.EscapeDataString(id) + ":";
            var unmet = facts.Coverage.Count(c => c.Id.StartsWith(prefix, StringComparison.Ordinal) &&
                c.Id.EndsWith(":operation", StringComparison.Ordinal) && c.Outcome == "violation");
            if (unmet > 0) item["missingRequiredActions"] = unmet;
        }
        var reviewedClaims = ReviewedDependencyClaims(state, facts);
        if (reviewedClaims.Count > 0) view["reviewedDependencyClaims"] = reviewedClaims;
        if (facts.ResultCount > facts.Results.Count)
        {
            view["acceptedResultCount"] = facts.ResultCount;
            view["nextResults"] = facts.NextResults;
        }
        // Complete small pages already carry their counts. Omitted metadata is
        // inferred from those complete arrays; partial pages retain exact totals
        // and existing retrieval links, never silently clipped originals.
        foreach (var name in view.Where(pair => pair.Value is null).Select(pair => pair.Key).ToArray()) view.Remove(name);
        if (compact.GlobalSourceIds.Count == 0) view.Remove("globalConstraints");
        if (originals.Count == shown.Length) view.Remove("expectedResultCount");
        if (facts.RequirementIds.Length == facts.RequirementIds.Count(shownIds.Contains)) view.Remove("remainingObligationCount");
        if (outputs.Count == declared.Count) view.Remove("declaredResultCount");
        if (missingOutputs.Length <= 8) view.Remove("missingDeliverableBindingCount");
        return view;
    }
}
