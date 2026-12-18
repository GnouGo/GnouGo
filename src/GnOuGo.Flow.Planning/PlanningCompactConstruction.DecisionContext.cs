using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    internal static LLMRequest Request(PlanningSession state, string instructions, JsonObject context, JsonObject? schema, string purpose,
        ImplementationDirectory? directory = null)
    {
        using var presentation = PlanningModelCalls.Timing.StartActivity("pack_construction_context");
        // Selection derives its schema from the final displayed page. Every
        // other phase supplies an independently issued response contract.
        if (purpose != ImplementationPurpose) ArgumentNullException.ThrowIfNull(schema);
        else directory ??= new(state);
        if (purpose is not (ImplementationPurpose or DiscoveryPurpose or PlanningConstruction.DraftPurpose or "replan"))
            return Request(instructions, context, schema!, purpose);
        if (CurrentRepeat(state) is { } attempt)
        {
            context["repeatedDecision"] = RepeatContext(state, attempt);
            instructions += "\nThe same decisions produced no change. Use the displayed evidence together. Choose a different offered binding, contribution or completion claim. Ask only for a missing business fact or permission.";
        }
        AddEvidenceStall(state, context);
        if (state.Construction?.RevisionGuidance is { } guidance)
        {
            if (purpose is DiscoveryPurpose or PlanningConstruction.DraftPurpose && context["acceptedRevision"] is null &&
                State(state).CurrentStep?.Kind != "revision" && ReviewedFieldChange(state) is { } reviewed)
                context["acceptedRevision"] = reviewed;
            if (context["acceptedRevision"] is JsonObject accepted &&
                (accepted["requestedChange"]?.ToString() == guidance || state.Construction.Checkpoints.LastOrDefault()?.Step?.Objective == guidance))
            {
                accepted["requestedChange"] = guidance;
                instructions += "\nThe listed task edits passed review for acceptedRevision.requestedChange. Reuse those declarations. Continue any remaining obligations in that request and in the original requirements within the offered scopes.";
            }
            else
            {
                context["revisionGuidance"] = guidance;
                instructions += "\nApply revisionGuidance to outstanding work within the original requirements and available actions. Preserve edits already accepted in the checkpoints.";
            }
        }
        if (purpose == DiscoveryPurpose && DiscoveryNameMenu(state, out _) is { } names)
            context["bindByName"] = names;
        if (context["producerPageIndex"] is not null)
            instructions += "\nUse producerPageIndex to find the interface page for a known task. That page supplies its selectable bindings.";
        if (purpose is not ImplementationPurpose && state.Construction?.Compact?.CurrentStep?.OutputNames is { Count: > 0 })
            instructions += "\nOn workflow completion the runtime returns bound root outputs to the caller. Bind a declared return directly. A separately requested delivery to another destination requires its own effect. A public object declaring its fields is closed. For a structured producer returned directly, match that extra-field policy at every declared object, including array items.";
        if (context["operationCompositions"] is not null || (context["operations"] as JsonArray ?? []).Any(op => op?["composition"] is not null))
            instructions += "\nA complete_operation performs its listed same-provider phases. Bind it once for that result and reuse its outputs. Schedule lower-level operations only for independent work or an explicitly required session lifecycle.";
        if ((context["operations"] as JsonArray ?? []).Any(op => op?["artifacts"]?["produces"] is JsonArray { Count: > 0 }))
            instructions += "\nFor a resource that requires cleanup, declare its destination once in the owning scope, use that binding for creation and failure cleanup, and bind successful consumers to the returned artifact. Include setup only when required by the contract.";
        // Original applicability is derived before packing, independently of
        // whether the unrelated originals would happen to fit this request.
        if (purpose != DiscoveryPurpose && state.Construction!.Evidence is { Count: > 1 } originals &&
            context["evidence"] is JsonObject shown && WorkingEvidence(state, purpose, out var history) is { } working && history is not null)
        {
            // The first page carries the exact address of its successor. Keep
            // a small, already inspected final page when the directory fits in
            // two pages. No other suggested operation page competes for space.
            var tail = purpose == ImplementationPurpose && PlanningOptimizationThresholds.RepeatsAdvisory(state) &&
                directory!.Operations is [_, var last] && context["knownOperations"]?["next"]?.ToString() == last.Address &&
                JsonNode.DeepEquals(originals[last.Address], last.Page) &&
                Encoding.UTF8.GetByteCount(last.Page.ToJsonString()) <= ContractDescriptionPageSize ? last.Address : null;
            foreach (var address in shown.Select(pair => pair.Key).Where(key => key != tail && originals.ContainsKey(key) && !working.ContainsKey(key)).ToArray())
                shown.Remove(address);
            if (purpose == ImplementationPurpose && history["values"] is JsonObject inspected)
                PresentCurrentInterfacePages(state, inspected, shown);
            context["retainedEvidence"] = history;
        }
        AddOriginalDecisionContext(state, context);
        if (context["retainedEvidence"] is not null)
            instructions += "\nretainedEvidence lists previously inspected originals. Read one offered page to see its exact values together. Inspection preserves the existing binding, edit and review rules.";
        var displayed = CompactAcceptedProgressContext(purpose == ImplementationPurpose
            ? SelectionProducerPageContext(state, context) : context);
        displayed = PageCheckpointHistory(state, displayed);
        if (purpose == PlanningConstruction.DraftPurpose && State(state).CurrentStep is { DiscoveryComplete: true } step &&
            step.OperationIds.Count + (step.GroupId is null ? 0 : 1) > 1)
        {
            var phaseBudget = PlanningConstructionPhasePolicies.Resolve(state.Request, purpose);
            var contextTokens = ModelRequestAdmission.EstimateTokens(Encoding.UTF8.GetByteCount(displayed.ToJsonString()));
            var interfaceTokens = ModelRequestAdmission.EstimateTokens(Encoding.UTF8.GetByteCount(
                (displayed["interfaces"]?.ToJsonString() ?? "") + (displayed["operations"]?.ToJsonString() ?? "")));
            // Interface size is a complexity signal, never an output allocation.
            // The complete rendered request and recursive grammar are still admitted below.
            var split = state.Construction!.DraftCorrections > 0 || state.Diagnostics.Any(d => d.Required) ||
                contextTokens > phaseBudget.MaxInputTokens || interfaceTokens > phaseBudget.OutputTokens;
            displayed["contribution"] = new JsonObject
            {
                ["strategy"] = split ? "prerequisite" : "compose",
                ["goal"] = split
                    ? "Finish the smallest independently valid prerequisite. Keep its failure handling and leave dependent work open."
                    : "Connect the selected producers, checks, consumer and required cleanup in one contribution where the exact bindings are available."
            };
        }
        if (purpose == DiscoveryPurpose && PlanningTokenThresholds.OptimizationAdvisory(state.Request))
            displayed = OmitDisplayedDirectoryReads(state, displayed);
        var request = Render(displayed);
        var initialRequest = request;
        var phase = PlanningConstructionPhasePolicies.Resolve(state.Request, purpose);
        var prepared = PlanningModelCalls.PrepareRequest(state, purpose, request.Prompt,
            request.StructuredOutputSchema!.AsObject(), state.Construction!.Limits.DraftOutputTokens);
        var estimate = ModelRequestAdmission.EstimateTokens(prepared);
        if (estimate > phase.TargetInputTokens && (!PlanningTokenThresholds.OptimizationAdvisory(state.Request) ||
            estimate > phase.MaxInputTokens || PlanningApplicationBudget.EnforceSessionLimits(state.Request) ||
            PlanningApplicationBudget.DiagnosticFunding(state.Request) is not null))
        {
            displayed = displayed.DeepClone().AsObject();
            CompactAuthoringNavigation(displayed, compactCheckpoints: purpose != DiscoveryPurpose);
            initialRequest = null;
        }
        if (purpose == ImplementationPurpose) return FitSelectionNavigation(state, instructions, displayed, initialRequest, directory!);
        var compacted = CompactSelectedProducerContractMetadata(displayed);
        var reuse = initialRequest is not null && ReferenceEquals(compacted, displayed) && schema!["properties"]?["evidenceRequests"] is not null;
        return FitDraftNavigation(state, instructions, compacted, schema!, purpose, reuse ? initialRequest : null, reuse ? prepared : null);

        LLMRequest Render(JsonObject page)
        {
            if (purpose == ImplementationPurpose)
                return Request(instructions, page, ImplementationSchema(state, page, directory), purpose);
            var response = schema!.DeepClone().AsObject();
            if (response["properties"] is JsonObject properties && properties.ContainsKey("evidenceRequests"))
            {
                if (purpose == DiscoveryPurpose) ConstrainDiscoveryEvidence(state, page, response);
                else ConstrainDraftEvidence(state, page, response);
            }
            return Request(instructions, page, response, purpose);
        }
    }

    private static JsonObject? CurrentRepeat(PlanningSession state) =>
        state.StrategyAttempts?.LastOrDefault() is { } last && last["repeated"]?.GetValue<bool>() == true &&
        last["blockId"]?.ToString() == State(state).CurrentBlockId &&
        last["usefulState"]?.ToString() == PlanningProgress.Fingerprint(state) ? last : null;

    private static JsonObject OpenWork(PlanningSession state)
    {
        var owner = State(state).CurrentStep?.RequirementIds ?? CurrentBlock(state)?.RequirementIds;
        var open = state.Construction!.Requirements.Where(item => item.Status != "closed" && (owner is null || owner.Contains(item.Id)));
        var outputs = MissingOutputs(state);
        var result = new JsonObject { ["openRequirements"] = List(open.Select(item => item.Id)),
            ["missingOutputs"] = List(outputs.Select(output => output.Name)) };
        if (State(state).SuspendedSteps?.LastOrDefault(Active) is { } consumer)
            result["missingPrerequisite"] = consumer.Prerequisite.Need;
        return result;
    }

    internal static JsonObject RepeatContext(PlanningSession state, JsonObject attempt)
    {
        var result = OpenWork(state);
        result["phase"] = attempt["phase"]?.DeepClone();
        result["previousRequest"] = attempt["previousRequestId"]?.DeepClone();
        if (PlanningProgress.RepeatedCycle(state) is { Period: > 0 } cycle)
        {
            result["cyclePeriod"] = cycle.Period;
            result["cycleCalls"] = cycle.Calls;
        }
        return result;
    }

    private static void FocusOpenWork(PlanningSession state, JsonObject context)
    {
        // The captured window prompts a change of focus. A long legitimate
        // dependency chain is never rejected for taking this many decisions.
        if (PlanningProgress.DeliveryDelay(state) is not { } calls) return;
        var focus = OpenWork(state);
        focus["callsWithoutClosure"] = calls;
        focus["next"] = state.Diagnostics.FirstOrDefault(d => d.Required) is { } defect
            ? $"Resolve {defect.Code} at {defect.Location} before adding unrelated work."
            : focus["missingPrerequisite"] is not null ? "Supply the waiting consumer from an accepted result or resolve its missing prerequisite."
            : context["nextDecision"]?["unmetCommitments"]?[0] is not null ? "Connect the first unmet commitment to its result using existing producers."
            : context["overallProgress"]?["completionAvailable"]?.GetValue<bool>() == true ? "Check the accepted results and request final review if satisfied."
            : "Finish one open obligation with existing work. Request review if covered, otherwise contribute its missing behavior or revise a demonstrated defect.";
        context["businessStall"] = focus;
    }

    internal static void AddEvidenceStall(PlanningSession state, JsonObject context)
    {
        FocusOpenWork(state, context);
        var attempts = state.StrategyAttempts;
        if (attempts is not { Count: >= 2 } || state.RequestMeasurements is null) return;
        var block = State(state).CurrentBlockId;
        using var calls = state.RequestMeasurements.Where(row => row.Admission == "admitted" &&
            !(row.Result is null && row.RequestId == state.PendingCall?.Id)).Reverse().GetEnumerator();
        var reads = new List<PlanningRequestMeasurement>();
        foreach (var attempt in attempts.AsEnumerable().Reverse())
        {
            if (!calls.MoveNext()) break;
            var row = calls.Current;
            if (row.Result != "complete" || row.RequestId != attempt["requestId"]?.ToString() ||
                attempt["blockId"]?.ToString() != block || attempt["strategy"]?["action"]?["evidenceRequests"] is not JsonArray { Count: > 0 } ||
                row.Transitions is not { Count: > 0 } transitions || transitions.Any(change =>
                    change.ProductiveChanges > 0 || change.CompletedRequirements > 0 || change.Kind == "prerequisite_binding" ||
                    change.Signals?.Any(signal => signal is "prerequisite_bound" or "dependency_satisfied" or "checkpoint_accepted") == true)) break;
            reads.Add(row);
        }
        if (reads.Count < 2) return;
        var last = attempts[^1];
        var stalled = RepeatContext(state, last);
        stalled.Remove("previousRequest");
        stalled["lastRequest"] = last["requestId"]?.DeepClone();
        stalled["consecutiveReadCalls"] = reads.Count;
        if (reads.All(row => row.DurationMilliseconds is >= 0))
            stalled["readRequestDurationMs"] = reads.Sum(row => row.DurationMilliseconds!.Value);
        if (ReadAttemptUsage(state, reads) is { } usage) stalled["readAttemptUsage"] = usage;
        stalled["sinceAcceptedBehavior"] = PlanningProgress.DeliveryIntervals(state, includeHistory: false)?["sinceAcceptedBehavior"]?.DeepClone();
        if (state.Phase == SelectPurpose)
            stalled["next"] = "Choose a remaining obligation connected to a missing result, or clarify its specific unresolved prerequisite. In a source page with clauseUtf8Lengths, each length identifies the next numbered clause in its displayed UTF-8 text.";
        else
        {
            var consulted = attempts.TakeLast(reads.Count).SelectMany(attempt => attempt["strategy"]!["action"]!["evidenceRequests"]!.AsArray())
                .Select(address => address!.ToString()).Distinct(StringComparer.Ordinal).ToArray();
            stalled["consulted"] = List(consulted.TakeLast(6));
            if (consulted.Length > 6) stalled["consultedCount"] = consulted.Length;
            if (state.Diagnostics.FirstOrDefault(d => d.Required) is { } diagnostic)
                stalled["blocker"] = new JsonObject { ["code"] = diagnostic.Code, ["location"] = diagnostic.Location, ["message"] = diagnostic.Message };
            stalled["next"] = context["nextDecision"]?["unmetCommitments"]?[0] is JsonObject need
                ? need["producer"] is not null ? "Use the accepted producer port in unmetCommitments to supply the disconnected return. Check its meaning before binding."
                    : need["group"] is not null ? "Inspect the prepared group's caller inputs and compose a reachable call if it fulfills the missing obligation."
                    : "Start with the missing committed effect and its first unresolved input. Do not repeat the same directory reads."
                : state.Phase == DiscoveryPurpose
                ? "Bind the inspected operations needed together for this responsibility. If a contract is missing, use its exact link or a different available source."
                : "Use the displayed evidence together for a fragment or closure. Request only a missing fact. If blocked, identify the exact prerequisite.";
        }
        context["stalledEvidence"] = stalled;
    }

    private static JsonObject? ReadAttemptUsage(PlanningSession state, List<PlanningRequestMeasurement> reads)
    {
        if (state.Usage?.JournaledAttempts is not { Count: > 0 } journal) return null;
        var requests = reads.Select(row => row.RequestId).ToHashSet(StringComparer.Ordinal);
        var observed = new HashSet<string>(StringComparer.Ordinal);
        var physical = 0;
        var priced = 0;
        var cost = 0m;
        foreach (var (id, attempt) in journal)
        {
            var split = id.LastIndexOf(":attempt:", StringComparison.Ordinal);
            if (split < 0 || !requests.Contains(id[..split])) continue;
            observed.Add(id[..split]);
            physical++;
            if (attempt.VerifiedUsage is not { CostUnavailableReason: null } receipt || state.Usage.EstimatedCostCurrency is null) continue;
            priced++;
            cost = LLMUsageBudgetScope.SumCostConservatively(cost, receipt.EstimatedCost);
        }
        return physical == 0 ? null : new() { ["logicalCallsWithRecordedAttempts"] = observed.Count,
            ["recordedPhysicalAttempts"] = physical, ["pricedReceipts"] = priced, ["estimatedCostFromReceipts"] = priced > 0 ? cost : null,
            ["currency"] = state.Usage.EstimatedCostCurrency };
    }

    internal static JsonObject CompactSelectedProducerContractMetadata(JsonObject context)
    {
        // Only the same original contract can share presentation metadata. Task
        // arguments remain local; shared closures retain their original coordinates.
        var operations = context["operations"] as JsonArray ?? [];
        var interfaces = context["interfaces"] as JsonArray ?? [];
        JsonObject? displayed = null;
        var anchors = operations.Select((contract, index) => (Contract: contract as JsonObject,
            Pointer: "/operations/" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), Selected: true)).ToList();
        for (var row = 0; row < interfaces.Count; row++)
        {
            var producers = interfaces[row]?["producers"] as JsonArray ?? [];
            for (var producer = 0; producer < producers.Count; producer++)
            {
                if (producers[producer]?["contract"] is not JsonObject contract || contract["sharedContractMetadata"] is not null) continue;
                JsonObject? best = null;
                var bytes = Encoding.UTF8.GetByteCount(contract.ToJsonString());
                foreach (var anchor in anchors)
                {
                    if (anchor.Contract is not { } original || new[] { "id", "version", "hash" }.Any(key =>
                            contract[key] is not JsonValue value || !value.TryGetValue<string>(out var identity) ||
                            string.IsNullOrEmpty(identity) || !JsonNode.DeepEquals(contract[key], original[key]))) continue;
                    var fields = (anchor.Selected ? new[] { "description", "outputs", "artifacts" } :
                            contract.Select(field => field.Key).Except(["id", "version", "hash", "sharedContractMetadata"], StringComparer.Ordinal))
                        .Where(key => contract[key] is { } field &&
                            string.Equals(field.ToJsonString(), original[key]?.ToJsonString(), StringComparison.Ordinal)).ToArray();
                    if (fields.Length == 0) continue;
                    var compact = contract.DeepClone().AsObject();
                    foreach (var field in fields) compact.Remove(field);
                    compact["sharedContractMetadata"] = new JsonObject
                    {
                        ["detailsPointer"] = anchor.Pointer,
                        ["fields"] = new JsonArray(fields.Select(field => (JsonNode)JsonValue.Create(field)!).ToArray())
                    };
                    var proposed = Encoding.UTF8.GetByteCount(compact.ToJsonString());
                    if (proposed >= bytes) continue;
                    best = compact; bytes = proposed;
                }
                if (best is not null)
                {
                    displayed ??= context.DeepClone().AsObject();
                    displayed["interfaces"]![row]!["producers"]![producer]!["contract"] = best;
                }
                // Earlier original views are acyclic anchors. Their arguments
                // stay with their own producer; distinct closures never merge.
                anchors.Add((contract, $"/interfaces/{row}/producers/{producer}/contract", false));
            }
        }
        foreach (var (operation, index) in operations.Select((operation, index) => (operation, index)))
        {
            if (operation is not JsonObject selected) continue;
            var compact = selected.DeepClone().AsObject();
            CompactProducerSchemaMetadata(compact, shareConstraints: true);
            if (Encoding.UTF8.GetByteCount(compact.ToJsonString()) >= Encoding.UTF8.GetByteCount(selected.ToJsonString())) continue;
            displayed ??= context.DeepClone().AsObject();
            displayed["operations"]![index] = compact;
        }
        return displayed ?? context;
    }

    private static LLMRequest FitDraftNavigation(PlanningSession state, string instructions, JsonObject initial, JsonObject schema, string purpose,
        LLMRequest? rendered, LLMRequest? prepared)
    {
        var page = initial;
        var request = rendered ?? Render(page);
        var phase = PlanningConstructionPhasePolicies.Resolve(state.Request, purpose);
        var limit = phase.MaxInputTokens;
        var reviewHeadroom = RequiredReviewCalls(state);
        var bytes = prepared is null ? Measure(request) : RequestBytes(prepared);
        var tryAllPorts = purpose == PlanningConstruction.DraftPurpose && PlanningTokenThresholds.OptimizationAdvisory(state.Request);
        while (ModelRequestAdmission.EstimateTokens(bytes) > phase.TargetInputTokens)
        {
            (string Identity, JsonObject Page, LLMRequest Request, long Bytes)? best = null;
            if (page.ContainsKey("selectedProducers") && ModelRequestAdmission.EstimateTokens(bytes) > limit)
            {
                var probe = page.DeepClone().AsObject();
                probe.Remove("selectedProducers");
                Consider("selectedProducers", probe);
            }
            if (ModelRequestAdmission.EstimateTokens(bytes) > limit && page.ContainsKey("bindByName") &&
                !PlanningTokenThresholds.OptimizationAdvisory(state.Request))
            {
                // The exact ID selection remains available in the ordinary directory.
                var probe = page.DeepClone().AsObject(); probe.Remove("bindByName");
                Consider("bindByName", probe);
            }
            if (page.ContainsKey("scopeContext") && !PlanningTokenThresholds.OptimizationAdvisory(state.Request))
            {
                // Preserve the current scope and cleanup in advisory mode.
                // Strict admission can move their original behind its evidence link.
                var probe = page.DeepClone().AsObject(); probe.Remove("scopeContext");
                Consider("scopeContext", probe);
            }
            if (page.ContainsKey("contractInspection"))
            {
                // The exact same source/operation choices remain in the strict
                // schema beside their existing descriptor identities.
                var probe = page.DeepClone().AsObject(); probe.Remove("contractInspection");
                Consider("contractInspection", probe);
            }
            foreach (var directory in new[] { "describedOperations", "companionOperations" })
                foreach (var (row, index) in (page[directory]?["items"] as JsonArray ?? []).Select((row, index) => (row, index)))
                {
                    if (row is not JsonObject entry || entry["description"] is null || entry["id"]?.ToString() is not { } id ||
                        entry["version"]?.ToString() is not { } version ||
                        entry["descriptionEvidence"]?.ToString() != "description:" + ContractIdentity(id, version) + ":0" ||
                        State(state).CurrentStep!.OperationIds.Contains(id, StringComparer.Ordinal)) continue;
                    var probe = page.DeepClone().AsObject();
                    var trimmed = probe[directory]!["items"]![index]!.AsObject();
                    trimmed.Remove("description"); trimmed.Remove("descriptionComplete"); trimmed["descriptionOmitted"] = true;
                    Consider(directory + ":" + id + "@" + version, probe);
                }
            var operations = page["operations"] as JsonArray ?? [];
            var locations = new List<(JsonObject Contract, int Operation, int Row, int Producer)>();
            for (var index = 0; index < operations.Count; index++)
                if (operations[index] is JsonObject operation) locations.Add((operation, index, -1, -1));
            var interfaces = page["interfaces"] as JsonArray ?? [];
            for (var row = 0; row < interfaces.Count; row++)
            {
                var producers = interfaces[row]?["producers"] as JsonArray ?? [];
                for (var producer = 0; producer < producers.Count; producer++)
                    if (producers[producer]?["contract"] is JsonObject contract) locations.Add((contract, -1, row, producer));
            }
            // When the mandatory draft alone is already large, measure a
            // single layout with all optional port rows behind their links.
            // If that could overshoot the target, keep the incremental fit.
            var together = tryAllPorts && locations.Count(location => location.Contract["outputs"] is JsonArray { Count: > 1 }) > 1
                ? page.DeepClone().AsObject() : null;
            tryAllPorts = false;
            foreach (var location in locations)
            {
                var operation = location.Contract;
                if (operation["outputs"] is not JsonArray { Count: > 0 } outputs || !SameContract(operation, operation)) continue;
                var related = locations.Where(other => SameContract(other.Contract, operation)).ToArray();
                // A producer can inherit its directory from this selected
                // operation. Page that one anchor while retaining every port
                // consumed through any view of the same exact contract.
                if (location.Operation >= 0 && locations.Any(other =>
                        other.Contract["sharedContractMetadata"]?["detailsPointer"]?.ToString() == "/operations/" +
                            location.Operation.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
                        other.Contract["sharedContractMetadata"]?["fields"] is JsonArray fields &&
                        fields.Any(field => field?.ToString() == "outputs") && !SameContract(other.Contract, operation))) continue;
                var identity = ContractIdentity(operation["id"]!.ToString(), operation["version"]!.ToString());
                var selected = related.SelectMany(other => (other.Contract["selectedOutputs"] as JsonArray ?? []).OfType<JsonObject>())
                    .Select(view => "schema:" + identity + ":" + view["pointer"]).ToHashSet(StringComparer.Ordinal);
                var original = CompletePortDirectory(TaskOperations.Describe(ExactContract(state,
                    operation["id"]!.ToString(), operation["version"]!.ToString())).Outputs, identity, "/output");
                if (outputs.Any(row => !original.Any(port => JsonNode.DeepEquals(port, row)))) continue;
                var retained = outputs.Where((row, position) => selected.Contains(row?["schema"]?.ToString() ?? "") ||
                    together is null && (operation["outputsOmitted"] is not null || position < ContractDirectoryPageSize)).ToList();
                if (together is not null && outputs.Count - retained.Count < 2) continue;
                if (retained.Count == outputs.Count)
                {
                    var optional = retained.FindLastIndex(row => !selected.Contains(row?["schema"]?.ToString() ?? ""));
                    if (optional < 0) continue;
                    retained.RemoveAt(optional);
                }
                var omitted = Enumerable.Range(0, original.Count).First(position =>
                    retained.All(row => !JsonNode.DeepEquals(row, original[position])));
                var probe = together ?? page.DeepClone().AsObject();
                var target = location.Operation >= 0 ? probe["operations"]![location.Operation]! :
                    probe["interfaces"]![location.Row]!["producers"]![location.Producer]!["contract"]!;
                target["outputs"] = new JsonArray(retained.Select(row => row!.DeepClone()).ToArray());
                target["outputCount"] = original.Count;
                target["outputsOmitted"] = original.Count - retained.Count;
                target["nextPorts"] = "port-page:" + identity + ":/output:" + omitted.ToString(System.Globalization.CultureInfo.InvariantCulture);
                // A delivery draft can bind a known port by name. Keep a small selected
                // operation's names beside its exact directory when every row is paged.
                if (purpose == PlanningConstruction.DraftPurpose && location.Operation >= 0 && retained.Count == 0 &&
                    original.Count <= ContractDirectoryPageSize && State(state).CurrentStep?.OutputNames is { Count: > 0 } &&
                    (PlanningTokenThresholds.OptimizationAdvisory(state.Request) || ModelRequestAdmission.EstimateTokens(bytes) <= limit))
                    target["outputNames"] = List(original.Select(row => row!["name"]!.ToString()));
                if (together is null) Consider($"{identity}:{location.Operation}:{location.Row}:{location.Producer}", probe);
            }
            if (together is not null)
            {
                var proposed = Render(together);
                var measured = Measure(proposed);
                if (measured < bytes && ModelRequestAdmission.EstimateTokens(measured) >= phase.TargetInputTokens)
                {
                    page = together;
                    request = proposed;
                    bytes = measured;
                }
                continue;
            }
            void Consider(string identity, JsonObject probe)
            {
                var proposed = Render(probe);
                var measured = Measure(proposed);
                if (!SmallerNavigation(bytes, measured, identity, best)) return;
                best = (identity, probe, proposed, measured);
            }
            if (best is not { } chosen) break;
            page = chosen.Page; request = chosen.Request; bytes = chosen.Bytes;
        }
        // A short, previously inspected operation directory is cheaper to
        // present once than to navigate one item per decision. Preserve each
        // content-bound original, including historical ordering. A directory
        // is not a contract and cannot add an invocable operation.
        if (purpose == DiscoveryPurpose && page["retainedEvidence"]?["items"] is JsonArray pages &&
            state.Construction!.Evidence is { } originals)
        {
            var trial = page.DeepClone().AsObject();
            var history = trial["retainedEvidence"]!.AsObject();
            var values = (history["values"] ??= new JsonObject()).AsObject();
            var before = values.Count;
            var advisory = PlanningTokenThresholds.OptimizationAdvisory(state.Request);
            var baseline = ModelRequestAdmission.EstimateTokens(bytes);
            // The history cursor sorts by content hash. For automatic
            // presentation, prefer the pages whose descriptions the model
            // just inspected, then the most recently inspected originals.
            var directories = pages.OfType<JsonObject>().SelectMany(row => row["items"]!.AsArray()).OfType<JsonObject>()
                .Where(item => item["status"] is null).Select(item => item["original"]!.ToString())
                .Where(address => address.StartsWith("page:operations:", StringComparison.Ordinal) && !values.ContainsKey(address) &&
                    originals[address] is JsonObject directory && directory["items"] is JsonArray &&
                    directory["offset"] is JsonValue position && position.TryGetValue<int>(out var offset) &&
                    offset >= 0 && OperationPageAddress(directory) == address)
                .OrderByDescending(address => originals[address]!["items"]!.AsArray().OfType<JsonObject>()
                    .Select(entry => originals.IndexOf(entry["descriptionEvidence"]?.ToString() ?? "")).DefaultIfEmpty(-1).Max());
            foreach (var address in directories)
            {
                if (values.Count - before == EvidencePageSize) break;
                values[address] = originals[address]!.DeepClone();
                var proposed = Render(trial);
                var measured = Measure(proposed);
                var estimate = ModelRequestAdmission.EstimateTokens(measured);
                if (estimate - baseline > phase.TargetInputTokens / 3 || !advisory && estimate > limit)
                {
                    values.Remove(address);
                    continue;
                }
                request = proposed;
                bytes = measured;
            }
            if (values.Count > before) page = trial;
        }
        // Remaining mandatory evidence is never clipped. Ordinary admission
        // rejects it without changing saved evidence, cursors or settings.
        return PresentSupportingEvidence(state, request, page, purpose, bytes, Measure);

        LLMRequest Render(JsonObject displayed)
        {
            var response = schema.DeepClone().AsObject();
            if (purpose == DiscoveryPurpose) ConstrainDiscoveryEvidence(state, displayed, response);
            else ConstrainDraftEvidence(state, displayed, response);
            return Request(instructions, displayed, response, purpose);
        }
        long Measure(LLMRequest candidate) => RequestBytes(PlanningModelCalls.PrepareRequest(state, purpose,
            candidate.Prompt, candidate.StructuredOutputSchema!.AsObject(), state.Construction!.Limits.DraftOutputTokens,
            requiredReviewCalls: reviewHeadroom));
        static bool SameContract(JsonObject left, JsonObject right) => new[] { "id", "version", "hash" }.All(key =>
            left[key] is JsonValue value && value.TryGetValue<string>(out var identity) && !string.IsNullOrEmpty(identity) &&
            JsonNode.DeepEquals(left[key], right[key]));
    }

    private static LLMRequest FitSelectionNavigation(PlanningSession state, string instructions, JsonObject initial, LLMRequest? initialRequest,
        ImplementationDirectory authority)
    {
        // The same request-local page supplies context and response choices.
        // Explicit evidence and authoritative originals are never candidates for
        // this presentation reduction; only bounded navigation descriptions are.
        var page = initial;
        var request = initialRequest ?? Render(page);
        var phase = PlanningConstructionPhasePolicies.Resolve(state.Request, ImplementationPurpose);
        var reviewHeadroom = RequiredReviewCalls(state);
        var bytes = Measure(request);
        while (ModelRequestAdmission.EstimateTokens(bytes) > phase.TargetInputTokens)
        {
            (string Identity, JsonObject Page, LLMRequest Request, long Bytes)? best = null;
            if (page.ContainsKey("scopeContext"))
            {
                var probe = page.DeepClone().AsObject(); probe.Remove("scopeContext");
                foreach (var scope in (probe["scopes"] as JsonArray ?? []).OfType<JsonObject>())
                    if (scope["path"]?.ToString() == "/root") scope["evidence"] = "scope:/root";
                Consider("scopeContext", probe);
            }
            // A boundary's purpose is needed to choose work inside it. Keep its
            // bounded objective with every offered scope rather than fitting it
            // away and making the model rediscover the accepted business action.
            foreach (var (directory, rows) in new[] {
                ("interfaces", page["interfaces"] as JsonArray), ("knownOperations", page["knownOperations"]?["items"] as JsonArray) })
                for (var index = 0; index < (rows?.Count ?? 0); index++)
                {
                    var row = rows![index]!;
                    if (directory == "interfaces" && row["input"]?.ToString() is { } name && row["declaration"] is JsonObject)
                    {
                        var linkedPage = page.DeepClone().AsObject();
                        var compact = linkedPage["interfaces"]![index]!.AsObject();
                        compact.Remove("declaration");
                        compact["evidence"] = "input:" + name;
                        Consider("input:" + name, linkedPage);
                    }
                    var field = directory == "knownOperations" ? "description" : "objective";
                    if (row[field] is not JsonValue || row["evidence"] is null && row[field + "Evidence"] is null) continue;
                    var identity = directory + ":" + (row["path"] ?? row["task"] ?? row["id"] ?? row["evidence"]) + ":" + field;
                    var probe = page.DeepClone().AsObject();
                    var target = directory == "knownOperations" ? probe[directory]!["items"]![index]! : probe[directory]![index]!;
                    target.AsObject().Remove(field);
                    target.AsObject().Remove(field == "description" ? "descriptionComplete" : ObjectiveTextCompleteField(state));
                    target[field + "Omitted"] = true;
                    Consider(identity, probe);
                }
            if (page["scopes"] is JsonArray scopes)
            {
                var required = (State(state).SuspendedSteps ?? []).Where(Active).Select(item => item.Consumer.Scope)
                    .Append(State(state).ReplacementScope).Append(State(state).CurrentStep?.Scope).Append(CheckedRebuildScope(page["rebuild"]))
                    .Append(page["importedReviewScope"]?.ToString())
                    .OfType<string>().ToHashSet(StringComparer.Ordinal);
                // Keep the page anchor and every retained consumer/repair boundary.
                // Optional rows remain reachable from the exact first omission.
                var last = scopes.Count - 1;
                if (last > 0 && scopes[last]?["path"]?.ToString() is { } path && !required.Contains(path))
                {
                    var offset = state.Construction!.OpenScopes.IndexOf(path);
                    if (offset >= 0)
                    {
                        var probe = page.DeepClone().AsObject(); probe["scopes"]!.AsArray().RemoveAt(last);
                        var prior = page["nextScopes"]?.ToString();
                        if (prior?.StartsWith("page:scopes:", StringComparison.Ordinal) == true && int.TryParse(prior.AsSpan("page:scopes:".Length), out var previous)) offset = Math.Min(offset, previous);
                        probe["nextScopes"] = "page:scopes:" + offset.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        Consider("scopes:" + path + ":row", probe);
                    }
                }
            }
            void Consider(string identity, JsonObject probe)
            {
                var proposed = Render(probe);
                var measured = Measure(proposed);
                if (!SmallerNavigation(bytes, measured, identity, best)) return;
                best = (identity, probe, proposed, measured);
            }
            if (best is not { } selected) break;
            page = selected.Page; request = selected.Request; bytes = selected.Bytes;
        }
        // Ordinary admission records any still-oversized mandatory core. No
        // cursor/evidence mutation or extra semantic call is introduced here.
        return PresentSupportingEvidence(state, request, page, ImplementationPurpose, bytes, Measure);

        LLMRequest Render(JsonObject displayed) => Request(instructions, displayed, ImplementationSchema(state, displayed, authority), ImplementationPurpose);
        long Measure(LLMRequest candidate) => RequestBytes(PlanningModelCalls.PrepareRequest(state, ImplementationPurpose,
            candidate.Prompt, candidate.StructuredOutputSchema!.AsObject(), requiredReviewCalls: reviewHeadroom));
    }

    // Trial layouts use the same complete serialized request as admission. Detailed
    // component accounting and hashing belong to the actually prepared request.
    private static long RequestBytes(LLMRequest prepared) =>
        JsonSerializer.SerializeToUtf8Bytes(prepared, PlanningJsonContext.Default.LLMRequest).LongLength;

    private static bool SmallerNavigation(long current, long proposed, string identity,
        (string Identity, JsonObject Page, LLMRequest Request, long Bytes)? best) =>
        proposed < current && (best is not { } prior || proposed < prior.Bytes ||
            proposed == prior.Bytes && string.CompareOrdinal(identity, prior.Identity) < 0);

    internal static JsonObject CompactAcceptedProgressContext(JsonObject context)
    {
        var first = new Dictionary<string, string>(StringComparer.Ordinal);
        JsonObject? displayed = null;
        var requirements = context["requirements"] as JsonArray ?? [];
        for (var requirement = 0; requirement < requirements.Count; requirement++)
        {
            var items = requirements[requirement]?["acceptedProgress"]?["items"] as JsonArray ?? [];
            for (var item = 0; item < items.Count; item++)
            {
                if (items[item] is not JsonObject row || row["sequence"] is null || row["evidence"] is null || row["detailsPointer"] is not null) continue;
                var exact = PlanningJsonTransport.Prompt(row);
                var pointer = $"/requirements/{requirement}/acceptedProgress/items/{item}";
                if (first.TryAdd(exact, pointer)) continue;
                var reference = new JsonObject
                {
                    ["sequence"] = row["sequence"]!.DeepClone(), ["evidence"] = row["evidence"]!.DeepClone(),
                    ["detailsPointer"] = first[exact]
                };
                if (Encoding.UTF8.GetByteCount(PlanningJsonTransport.Prompt(reference)) >= Encoding.UTF8.GetByteCount(exact)) continue;
                displayed ??= context.DeepClone().AsObject();
                displayed["requirements"]![requirement]!["acceptedProgress"]!["items"]![item] = reference;
            }
        }
        return displayed ?? context;
    }

    internal static JsonArray OriginalRequirementRows(PlanningSession state, IEnumerable<string>? requirementIds = null)
    {
        var rows = RequirementNodes(state, requirementIds ?? state.Requirements!.Outcomes.Select(requirement => requirement.Id));
        var accepted = state.Plan is not null ? new TaskPlanSymbols(state.Plan) : null;
        foreach (var row in rows.OfType<JsonObject>())
        {
            if (accepted is not null) row["acceptedProgress"] = AcceptedRequirementProgress(state, accepted, row["id"]!.ToString());
            var sources = row["sources"]!.AsArray().OfType<JsonObject>().ToArray();
            var originals = sources.Select(source => State(state).Sources.Single(value => value.Id == source["id"]!.ToString())).ToArray();
            // Indexed requirements already contain the exact concatenated clause,
            // including its continuations. Do not repeat that text in normal rows.
            // A differently worded retained requirement still needs its originals.
            if (string.Concat(originals.Select(source => source.Text)) == row["original"]!.ToString()) continue;
            for (var index = 0; index < sources.Length; index++) sources[index]["text"] = originals[index].Text;
        }
        return rows;
    }

    private static JsonObject AcceptedRequirementProgress(PlanningSession state, TaskPlanSymbols accepted, string requirementId)
    {
        var construction = state.Construction!;
        var requirement = construction.Requirements.Single(item => item.Id == requirementId);
        var checkpoints = construction.Checkpoints.Select((checkpoint, index) => (checkpoint, index)).Where(item =>
            requirement.Checkpoints.Contains(item.checkpoint.Sequence) && item.checkpoint.RequirementIds.Contains(requirementId, StringComparer.Ordinal)).ToArray();
        return new()
        {
            // Associations describe accepted contributions, never fulfillment or
            // execution. Only applicable business review closes the requirement.
            ["basis"] = "accepted_checkpoint_associations_not_fulfillment", ["checkpointCount"] = checkpoints.Length,
            ["completionClaimPendingReview"] = requirement.Status != "closed" && RequirementCompletionClaimed(state, requirementId),
            ["directory"] = checkpoints.Length > 4 ? "page:checkpoint-directory:0" : null,
            ["items"] = new JsonArray(checkpoints.TakeLast(4).Select(item =>
            {
                var checkpoint = item.checkpoint;
                var tasks = checkpoint.TaskIds.Where(id => !checkpoint.InvalidatedTaskIds.Contains(id, StringComparer.Ordinal) && accepted.Tasks.ContainsKey(id))
                    .Distinct(StringComparer.Ordinal).ToArray();
                var scope = accepted.Scopes.SingleOrDefault(scope => scope.Path == checkpoint.Step?.Scope ||
                    checkpoint.Step is null && scope.Path == checkpoint.Fragment["scope"]?.ToString());
                var exports = scope is null ? [] : (checkpoint.Fragment["outputs"] as JsonArray ?? []).OfType<JsonObject>()
                    .Where(output => scope.Source.Outputs.Any(binding => JsonNode.DeepEquals(output,
                        PlanningConstruction.Node(binding, PlanningJsonContext.Default.TaskOutput)))).ToArray();
                return (JsonNode)new JsonObject
                {
                    ["sequence"] = checkpoint.Sequence, ["evidence"] = CheckpointEvidenceAddress(state, item.index, fromRequirementProgress: true),
                    ["scope"] = scope?.Path, ["scopeOpen"] = scope is null ? null : JsonValue.Create(construction.OpenScopes.Contains(scope.Path, StringComparer.Ordinal)),
                    ["taskCount"] = tasks.Length, ["tasks"] = new JsonArray(tasks.Take(4).Select(id =>
                    {
                        var site = accepted.Tasks[id];
                        var entry = TaskNavigation(state, site.Task, site.Scope.Path);
                        var open = accepted.Scopes.Count(boundary => boundary.Owner?.Id == id && construction.OpenScopes.Contains(boundary.Path, StringComparer.Ordinal));
                        // A call's result directory comes from the accepted group,
                        // never a currently proposed group's tentative exports.
                        entry["evidence"] = "task:" + id;
                        entry["openResultScopeCount"] = open;
                        if (open == 0) AddResultNavigation(state, entry, site.Task, acceptedOnly: true);
                        return (JsonNode)TrimNavigation(entry);
                    }).ToArray()),
                    ["outputCount"] = exports.Length,
                    ["outputs"] = new JsonArray(exports.Take(4).Select(output => (JsonNode)new JsonObject
                    {
                        ["name"] = output["name"]!.DeepClone(), ["scope"] = scope!.Path,
                        ["evidence"] = ScopeInterfaceAddress(scope.Path, false, ScopeInterfaceVersion(state.Plan!, construction.OpenScopes, scope.Path), 0)
                    }).ToArray())
                };
            }).ToArray())
        };
    }

    internal static JsonArray OriginalGlobalRows(PlanningSession state) => Sources(state, State(state).GlobalSourceIds);

    internal static void AddDecisionContext(PlanningSession state, JsonObject context, bool discovery = false)
    {
        AddOriginalDecisionContext(state, context);
        // The empty initial workflow has no hidden tasks, cleanup or scope
        // exports to inspect. Supply the exact existing evidence once instead
        // of requiring an inference round trip merely to read those facts.
        if (state.Construction is { Candidate: null } construction && construction.OpenScopes.Contains("/root", StringComparer.Ordinal) &&
            (State(state).CurrentStep is null || State(state).CurrentStep!.Scope == "/root") &&
            (state.Plan is null || state.Plan.Root is { Tasks.Count: 0, Always.Count: 0, Outputs.Count: 0 }) &&
            context["evidence"]?["scope:/root"] is null && PlanningConstruction.ScopeEvidence(state, "/root") is { } root &&
            Encoding.UTF8.GetByteCount(root.ToJsonString()) <= ContractDescriptionPageSize)
            context["scopeContext"] = root;
        if (state.Plan is null) return;
        if (context["interfaces"] is not JsonArray)
            context["interfaces"] = State(state).CurrentStep is { } step
                ? ImportedInterfaces(state, step) : InterfaceDirectory(state, null, State(state).InterfaceOffset);
        var rows = context["interfaces"]!.AsArray().OfType<JsonObject>().ToArray();
        var accepted = new TaskPlanSymbols(state.Plan);
        var bindings = rows.SelectMany(ProducerReferences).ToArray();
        if (discovery && State(state).CurrentStep is { DependencyTaskIds.Count: > 0 } selectedStep)
            AddSelectedProducers(state, context, selectedStep, accepted, bindings);
        var supplied = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var ids = ProducerReferences(row).Select(value => value.Source!);
            var producers = new JsonArray();
            foreach (var id in ids.Distinct(StringComparer.Ordinal))
            {
                if (!accepted.Tasks.TryGetValue(id, out var site) || !supplied.Add(id)) continue;
                var producer = new JsonObject
                {
                    ["id"] = id, ["scope"] = site.Scope.Path, ["phase"] = accepted.Phase(id),
                    ["evidence"] = "task:" + id, ["task"] = PlanningConstruction.TaskNode(site.Task)
                };
                if (site.Task.Kind == "operation" && site.Task.Operation is { } operation)
                {
                    var capability = ExactContract(state, operation);
                    var contract = TaskOperations.Describe(capability);
                    var identity = ContractIdentity(contract.Id, contract.Version);
                    var selected = bindings.Where(binding => binding.Source == id).Select(binding => binding.Port)
                        .Distinct(StringComparer.Ordinal).Select(port => port is null ? "/output" :
                            PortPointer("/output", contract.Outputs.Single(output => output.Name == port).Path)).ToArray();
                    producer["contract"] = new JsonObject
                    {
                        ["id"] = contract.Id, ["version"] = contract.Version, ["hash"] = ContractHash(capability),
                        ["description"] = contract.Description, ["effect"] = capability.EffectKind,
                        ["descriptionEvidence"] = "description:" + identity + ":0",
                        ["selectedInputs"] = new JsonArray(contract.Inputs.Where(port => site.Task.Inputs.Any(input => input.Name == port.Name))
                            .Select(port => (JsonNode)ExactSchemaView(capability, PortPointer("/input", port.Path))).ToArray()),
                        ["inputDirectory"] = "schema-page:" + identity + ":/input:0",
                        ["selectedOutputs"] = new JsonArray(selected.Select(pointer => (JsonNode)(discovery
                            ? new JsonObject { ["pointer"] = pointer, ["schemaEvidence"] = "schema:" + identity + ":" + pointer }
                            : ExactSchemaView(capability, pointer))).ToArray()),
                        ["artifacts"] = TaskOperations.ArtifactPorts(capability)
                    };
                    AddResultContract(producer["contract"]!.AsObject(), capability, contract, identity);
                    CompactProducerSchemaMetadata(producer["contract"]!.AsObject(), true);
                    if (discovery)
                    {
                        // These are provisional navigation bindings, not actual
                        // consumers. Keep resolved interfaces, exact arguments,
                        // input constraints and normative prose; original output
                        // closures remain retrievable through every port's links.
                        var view = producer["contract"]!.AsObject();
                        view["selectedOutputSchemasOmitted"] = selected.Length > 0;
                        foreach (var port in contract.Outputs)
                            if (port.Schema["description"] is { } description)
                                view["outputs"]!.AsArray().Single(row => row!["name"]!.ToString() == port.Name)!["description"] = description.DeepClone();
                    }
                    // The mandatory producer view already carries these exact port
                    // identities. Keep the task's navigation links and provenance,
                    // but do not repeat an identical directory in a second row.
                    if (context["taskEvidence"]?["items"] is JsonArray navigation)
                        foreach (var entry in navigation.OfType<JsonObject>())
                            if (entry["task"]?.ToString() == id && entry["scope"]?.ToString() == site.Scope.Path &&
                                entry["phase"]?.ToString() == accepted.Phase(id) && entry["operation"]?.ToString() == contract.Id &&
                                entry["operationVersion"]?.ToString() == contract.Version &&
                                entry["contractHash"]?.ToString() == producer["contract"]!["hash"]!.ToString() &&
                                entry["outputs"] is JsonArray ports && JsonNode.DeepEquals(ports, producer["contract"]!["outputs"]))
                                entry.Remove("outputs");
                }
                else if (site.Task.Kind == "call" && state.Plan.Groups.SingleOrDefault(group => group.Id == site.Task.Group) is { } group)
                {
                    // Preserve the declared group input/export boundary, including
                    // its exact value expressions, rather than implying capture.
                    producer["group"] = PlanningConstruction.Node(group, PlanningJsonContext.Default.TaskGroup);
                }
                producers.Add((JsonNode)producer);
            }
            if (producers.Count > 0) row["producers"] = producers;
        }
    }

    // Ordering dependencies are not imports. Resolve their visible interfaces
    // at this exact frontier without adding an input or choosing an invocation.
    private static void AddSelectedProducers(PlanningSession state, JsonObject context, PlanningConstructionStep step,
        TaskPlanSymbols symbols, TaskValue[] imports)
    {
        var probes = step.DependencyTaskIds.Except(imports.Select(value => value.Source!), StringComparer.Ordinal)
            .Where(symbols.Tasks.ContainsKey).Take(TaskInterfacePageSize)
            .Select(id => new TaskValue { Kind = "output", Source = id }).ToList();
        if (probes.Count == 0) return;
        var validation = InspectImportedInterfaces(state, new() { Scope = step.Scope, Inputs = probes });
        if (!validation.Interfaces.TryGetValue(step.Scope, out var visible)) return;
        var ids = visible.Select(source => source.Value.Source!).Where(id =>
            symbols.Tasks[id].Task.Operation is not { } operation || FindContract(state, operation) is not null).ToArray();
        if (ids.Length == 0) return;
        var rows = new JsonArray();
        var remaining = ContinuedScopePreviewBytes;
        foreach (var row in InterfaceDirectory(state, ids, 0).OfType<JsonObject>().Where(item => item["task"] is not null))
        {
            // An ordering edge is not a selected input. Show its port names,
            // keeping schema retrieval subject to the existing import checks.
            if (row["outputs"] is JsonArray ports && row["operation"] is not null)
                row["outputs"] = List(ports.Select(port => port!["name"]!.ToString()));
            row.Remove("inputDirectory");
            row.Remove("outputDirectory");
            if (symbols.Tasks[row["task"]!.ToString()].Task.Group is { } group && ClosedGroups(state).Contains(group))
                row["groupEvidence"] = "group:" + group;
            remaining -= Encoding.UTF8.GetByteCount(row.ToJsonString());
            if (remaining < 0) break;
            rows.Add(row.DeepClone());
        }
        if (rows.Count > 0) context["selectedProducers"] = rows;
    }

    internal static void CompactProducerSchemaMetadata(JsonObject contract, bool shareConstraints = false)
    {
        var views = new[] { "selectedInputs", "selectedOutputs" }.SelectMany(name =>
            (contract[name] as JsonArray ?? []).OfType<JsonObject>()).Where(view => view["schema"] is not null).ToArray();
        var identity = new[] { "id", "version", "hash" };
        if (views.Length == 0 || identity.Any(key => contract[key] is not JsonValue value ||
                !value.TryGetValue<string>(out var text) || string.IsNullOrEmpty(text)) ||
            views.Any(view => identity.Any(key => !JsonNode.DeepEquals(view[key], contract[key])))) return;
        if (shareConstraints)
            foreach (var direction in new[] { "selectedInputs", "selectedOutputs" })
            {
                var selected = (contract[direction] as JsonArray ?? []).OfType<JsonObject>().ToArray();
                if (selected.Length < 2 || selected.Any(view => view["schema"] is null)) continue;
                var sharedName = direction + "SharedSchemaMetadata";
                if (contract[sharedName] is not null) continue;
                var shared = new JsonObject();
                foreach (var key in new[] { "ancestors", "referenceClosure" })
                    if (selected[0][key] is { } original && selected.All(view =>
                        string.Equals(view[key]?.ToJsonString(), original.ToJsonString(), StringComparison.Ordinal)))
                        shared[key] = original.DeepClone();
                // Direction-specific inheritance applies only to these embedded
                // views. Original coordinates, schemas and retrieval stay exact.
                var size = System.Text.Encoding.UTF8.GetByteCount(shared.ToJsonString());
                if (shared.Count > 0 && selected.Length * (size - 1) > size + sharedName.Length + 4)
                {
                    contract[sharedName] = shared;
                    foreach (var view in selected)
                        foreach (var key in shared.Select(item => item.Key)) view.Remove(key);
                }
            }
        // These views are embedded under this exact contract. Their schema paths,
        // coupled ancestor constraints and reference closures remain unchanged.
        PlanningPromptPresentation.ShareViewInstruction(contract, "selectedSchemaView", views);
        foreach (var view in views)
            foreach (var key in identity) view.Remove(key);
    }

    private static IEnumerable<TaskValue> ProducerReferences(JsonObject row) =>
        (row["binding"] ?? row["value"])?.Deserialize(PlanningJsonContext.Default.TaskValue) is { } value
            ? TaskPlanCompiler.Values(value).Where(item => item.Kind is "output" or "present" && item.Source is not null)
            : [];
}
