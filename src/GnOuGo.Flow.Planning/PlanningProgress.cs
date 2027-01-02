using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

// Measures the existing coordinator's transitions. These facts never establish
// business approval, select a producer, or create another executable plan.
internal static class PlanningProgress
{
    internal static void Initialize(PlanningSession state)
    {
        if (state.Construction?.Compact is not { } compact || compact.Progress is not null) return;
        var facts = Facts(state);
        compact.Progress = new()
        {
            Evidence = facts.Evidence.Order(StringComparer.Ordinal).ToList(),
            Behaviors = facts.Behaviors.Order(StringComparer.Ordinal).ToList(),
            CompletedRequirements = facts.Completed.Order(StringComparer.Ordinal).ToList(),
            CountedModelCalls = state.ModelCalls
        };
    }

    internal static void EnsureCallAvailable(PlanningSession state)
    {
        if (state.PendingCall is not null || state.Construction?.Compact is not { } compact) return;
        var limit = state.Construction.Limits.MaxNonProductiveModelCalls;
        if (limit is null) return; // Retained sessions keep their original captured limits.
        if (limit < 1 || limit > 64 && !PlanningTokenThresholds.OptimizationAdvisory(state.Request))
            throw new PlanningConflictException("The captured nonproductive-call allowance is invalid.");
        if (compact.Progress is { } retained && SuppliedOriginals(state).Except(retained.Evidence, StringComparer.Ordinal).Any())
            Record(state, null, annotate: false);
        if (compact.Progress is null || compact.Progress.NonProductiveModelCalls < limit.Value) return;
        var requirements = compact.CurrentStep?.RequirementIds ?? state.Construction.Requirements
            .Where(requirement => requirement.Status != "closed").Select(requirement => requirement.Id).ToList();
        var prerequisites = (compact.SuspendedSteps ?? []).Where(step => step.Status is "waiting" or "resuming")
            .Select(step => step.Prerequisite.Need).Concat(compact.CurrentStep?.Prerequisites?.Select(item => item.Need) ?? [])
            .Distinct(StringComparer.Ordinal).ToArray();
        var strategies = compact.FailedActions.Concat(state.Construction.FailedCandidates.Where(identity =>
            identity.StartsWith("strategy:", StringComparison.Ordinal)))
            .Concat(state.Construction.LastProposalHash is { } last && last.StartsWith("strategy:", StringComparison.Ordinal) ? [last] : [])
            .Distinct(StringComparer.Ordinal).ToArray();
        var attempts = strategies.TakeLast(limit.Value).ToArray();
        var missing = prerequisites.Length > 0 ? string.Join("; ", prerequisites) :
            "No validated executable contribution or new evidence for the open obligations was produced; no more specific prerequisite was established.";
        if (PlanningTokenThresholds.OptimizationAdvisory(state.Request))
        {
            PlanningOptimizationThresholds.Record(state, "progress", "nonproductive_calls", compact.Progress.NonProductiveModelCalls, limit.Value,
                new JsonObject { ["attemptedStrategies"] = Strings(strategies), ["missingPrerequisites"] = Strings(prerequisites),
                    ["requirements"] = Strings(requirements), ["explanation"] = missing,
                    ["attempts"] = new JsonArray((state.StrategyAttempts ?? []).TakeLast(limit.Value).Select(attempt => attempt.DeepClone()).ToArray()) });
            return;
        }
        throw new WorkflowRuntimeException("REPLAN_NO_PROGRESS",
            $"{compact.Progress.NonProductiveModelCalls} model calls produced no new useful evidence, executable behavior or reviewed completion. " +
            "Unfinished obligations: " + string.Join(", ", requirements) +
            ". Missing prerequisite: " + missing + " Retained strategy identities: " + string.Join(", ", attempts) +
            ". Retained strategies cannot be repeated without a new binding, original fact or authorized productive correction.",
            details: new JsonObject { ["location"] = "/construction/compact", ["limit"] = limit,
                ["current"] = compact.Progress.NonProductiveModelCalls,
                ["strategy_count"] = strategies.Length,
                ["attempted_strategies"] = Strings(attempts), ["missing_prerequisites"] = Strings(prerequisites),
                ["requirements"] = new JsonArray(requirements.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()) });
    }

    internal static void Record(PlanningSession state, PlanningSession? before = null) => Record(state, null, annotate: true, before);

    internal readonly struct CheckpointBasis(PlanningSession before)
    {
        internal readonly TaskPlan? Plan = before.Plan;
        internal readonly List<string> OpenScopes = before.Construction!.OpenScopes;
        internal readonly int Count = before.Construction!.Checkpoints.Count;
        internal readonly HashSet<string> Closed = before.Construction!.Requirements.Where(r => r.Status == "closed")
            .Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
    }

    internal static void RecordCheckpoint(CheckpointBasis before, PlanningSession state)
    {
        var construction = state.Construction!;
        if (construction.Checkpoints.Count != before.Count + 1 ||
            construction.Checkpoints[^1] is not { Step: not null, Progress: null } checkpoint || state.Plan is null) return;
        var changes = new HashSet<string>(StringComparer.Ordinal);
        if (checkpoint.PlanHash != checkpoint.BaseHash || !before.OpenScopes.SequenceEqual(construction.OpenScopes))
        {
            changes = new Behavior(state.Plan, construction.OpenScopes).Facts(EquivalentReads(state, state.Plan));
            if (before.Plan is not null) changes.ExceptWith(new Behavior(before.Plan, before.OpenScopes).Facts(EquivalentReads(state, before.Plan)));
        }
        var closed = construction.Requirements.Where(requirement => requirement.Status == "closed").Select(requirement => requirement.Id)
            .Except(before.Closed).Count();
        var usage = SettledUsage(state);
        checkpoint.Progress = new(state.ModelCalls, state.ActiveMilliseconds, usage?.EstimatedCost, usage?.EstimatedCostCurrency,
            changes.Count(id => id.StartsWith("task:", StringComparison.Ordinal)), changes.Count(id => id.StartsWith("public:", StringComparison.Ordinal)), closed);
    }

    internal static JsonObject? DeliveryIntervals(PlanningSession state, bool includeHistory = true)
    {
        var checkpoints = state.Construction!.Checkpoints;
        var usage = SettledUsage(state);
        JsonObject? Since(Func<PlanningCheckpointProgress, bool> milestone)
        {
            for (var index = checkpoints.Count - 1; index >= 0; index--)
            {
                var checkpoint = checkpoints[index];
                // Missing historical measurements cannot establish a last milestone.
                if (checkpoint.Progress is not { } mark) return null;
                if (!milestone(mark)) continue;
                return new JsonObject { ["checkpoint"] = checkpoint.Sequence, ["logicalCalls"] = state.ModelCalls - mark.LogicalCalls,
                    ["activeMs"] = state.ActiveMilliseconds >= mark.ActiveMilliseconds ? state.ActiveMilliseconds - mark.ActiveMilliseconds : null,
                    ["estimatedCost"] = usage is not null && usage.EstimatedCostCurrency == mark.Currency ? usage.EstimatedCost - mark.EstimatedCost : null,
                    ["currency"] = mark.Currency };
            }
            return new JsonObject { ["sinceStart"] = true, ["logicalCalls"] = state.ModelCalls,
                ["activeMs"] = state.ActiveMilliseconds, ["estimatedCost"] = usage?.EstimatedCost, ["currency"] = usage?.EstimatedCostCurrency };
        }
        var behavior = Since(mark => mark.NewBehaviors > 0 || mark.ChangedPublicBindings > 0);
        var obligation = Since(mark => mark.NewlyClosedRequirements > 0);
        if (behavior is null && obligation is null) return null;
        var result = new JsonObject { ["sinceAcceptedBehavior"] = behavior, ["sinceClosedObligation"] = obligation,
            ["sincePublicBinding"] = Since(mark => mark.ChangedPublicBindings > 0) };
        // Historical series belong in inspection, never in the bounded decision prompt.
        if (includeHistory)
        {
            result["sinceAcceptedTask"] = Since(mark => mark.NewBehaviors > 0);
            AddMilestoneGaps(state, result);
        }
        return result;
    }

    internal static int? DeliveryDelay(PlanningSession state)
    {
        if (state.Construction is not { Limits.MaxNonProductiveModelCalls: { } window } construction ||
            state.ModelCalls < window || !construction.Requirements.Any(item => item.Status != "closed")) return null;
        var last = construction.Checkpoints.LastOrDefault(cp => cp.Progress is null or { NewlyClosedRequirements: > 0 });
        if (last is { Progress: null }) return null;
        var calls = state.ModelCalls - (last?.Progress?.LogicalCalls ?? 0);
        return calls >= window ? calls : null;
    }

    private static void AddMilestoneGaps(PlanningSession state, JsonObject intervals)
    {
        int? contribution = null, closure = null;
        var accepted = new JsonArray();
        var closed = new JsonArray();
        foreach (var checkpoint in state.Construction!.Checkpoints)
        {
            if (checkpoint.Progress is not { } mark)
            {
                contribution = closure = null;
                continue;
            }
            if (mark.NewBehaviors > 0 || mark.ChangedPublicBindings > 0)
                Add(accepted, ref contribution, mark.LogicalCalls);
            // Multiple obligations can close on the same accepted call.
            for (var i = 0; i < mark.NewlyClosedRequirements; i++)
                Add(closed, ref closure, mark.LogicalCalls);
        }
        intervals["betweenAcceptedContributions"] = accepted;
        intervals["betweenClosedObligations"] = closed;

        static void Add(JsonArray gaps, ref int? previous, int current)
        {
            if (previous is { } last && last <= current) gaps.Add((JsonNode?)JsonValue.Create(current - last));
            previous = current;
        }
    }

    // An intermediate save can contain a new fragment before its progress is measured.
    // Finalize that mark with the same clock and settled budget as the durable session.
    internal static int SettleCheckpointAccounting(PlanningSession state, int previousCount)
    {
        var checkpoints = state.Construction?.Checkpoints;
        var count = checkpoints?.Count ?? 0;
        if (count <= previousCount) return count;
        var checkpoint = checkpoints![^1];
        if (checkpoint.Progress is not { } mark) return previousCount;
        var usage = SettledUsage(state);
        checkpoint.Progress = mark with { ActiveMilliseconds = state.ActiveMilliseconds,
            EstimatedCost = usage?.EstimatedCost, Currency = usage?.EstimatedCostCurrency };
        return count;
    }

    private static GnOuGo.Flow.Core.Runtime.LLMUsageBudgetSnapshot? SettledUsage(PlanningSession state) =>
        state.Usage is { CostEstimateAvailable: true, UncertainCalls: 0 } usage &&
        usage.JournaledAttempts?.Values.Any(attempt => attempt.VerifiedUsage is null) != true ? usage : null;

    internal static void RecordOriginal(PlanningSession state, string text)
    {
        Initialize(state);
        Record(state, [OriginalIdentity(text)], annotate: false);
    }

    private static void Record(PlanningSession state, IEnumerable<string>? supplied, bool annotate, PlanningSession? before = null)
    {
        if (state.Construction?.Compact is not { Progress: not null } compact) return;
        var progress = compact.Progress!;
        var facts = Facts(state);
        if (supplied is not null) facts.Evidence.UnionWith(supplied);
        var evidence = facts.Evidence.Except(progress.Evidence, StringComparer.Ordinal).ToArray();
        var behaviors = facts.Behaviors.Except(progress.Behaviors, StringComparer.Ordinal).ToArray();
        var completed = facts.Completed.Except(progress.CompletedRequirements, StringComparer.Ordinal).ToArray();
        var calls = Math.Max(0, state.ModelCalls - progress.CountedModelCalls);
        var boundPrerequisite = evidence.Any(id => id.StartsWith("prerequisite:", StringComparison.Ordinal));
        var kind = completed.Length > 0 ? "business_completion" : behaviors.Length > 0 ? "executable_behavior" :
            boundPrerequisite ? "prerequisite_binding" :
            evidence.Length > 0 ? "new_evidence" : "administrative";
        // Newly inspected metadata is useful information. Keep the existing
        // exploration debt until an original, binding or behavior actually changes.
        if (kind == "administrative") progress.NonProductiveModelCalls += calls;
        else if (kind != "new_evidence" || evidence.Any(id => !id.StartsWith("retrieved:", StringComparison.Ordinal)))
            progress.NonProductiveModelCalls = 0;
        progress.CountedModelCalls = state.ModelCalls;
        progress.Evidence.AddRange(evidence.Order(StringComparer.Ordinal));
        progress.Behaviors.AddRange(behaviors.Order(StringComparer.Ordinal));
        progress.CompletedRequirements.AddRange(completed.Order(StringComparer.Ordinal));
        var requestPrefix = state.Request.SessionId + ":" + state.ModelCalls + ":";
        if (annotate && state.RequestMeasurements?.LastOrDefault(measurement => measurement.Admission == "admitted" &&
            measurement.RequestId.StartsWith(requestPrefix, StringComparison.Ordinal)) is { } measurement)
        {
            measurement.BlockId ??= compact.CurrentBlockId ?? state.Construction.Checkpoints.LastOrDefault()?.Step?.BlockId;
            measurement.StepId ??= compact.CurrentStep?.Id ?? state.Construction.Checkpoints.LastOrDefault()?.Step?.Id;
            List<string> signals = [];
            if (state.StrategyAttempts?.LastOrDefault() is { } attempt && attempt["requestId"]?.ToString() == measurement.RequestId)
            {
                if (attempt["strategy"]?["action"] is JsonObject action && action["evidenceRequests"] is JsonArray) signals.Add("evidence_consultation");
                if (attempt["repeated"]?.GetValue<bool>() == true) signals.Add("repeated_strategy");
            }
            if (evidence.Any(id => id.StartsWith("contract:", StringComparison.Ordinal))) signals.Add("new_selected_contract");
            if (boundPrerequisite) signals.Add("prerequisite_bound");
            if (behaviors.Any(id => id.StartsWith("public:", StringComparison.Ordinal))) signals.Add("public_binding_proposed");
            if (completed.Length != 0) signals.Add("obligation_closed");
            if (before?.Construction is { } prior)
            {
                if (state.Construction.Checkpoints.Count > prior.Checkpoints.Count)
                {
                    signals.Add("checkpoint_accepted");
                    if (state.Construction.Checkpoints[^1].TaskIds is { Count: > 0 } ids && ids.All(facts.Repeats.ContainsKey))
                        signals.Add("equivalent_read");
                }
                // Record successful intent recovery separately from repair
                // progress. A normal switch to detailed indexing is not a fix.
                if (measurement.Phase == PlanningCompactConstruction.IntentPurpose &&
                    before.Diagnostics.Any(d => d.Required) && !state.Diagnostics.Any(d => d.Required) &&
                    prior.Compact?.Sources.Any(page => !page.Indexed &&
                        compact.Sources.Any(indexed => indexed.Indexed && indexed.Id == page.Id && indexed.Version == page.Version)) == true)
                    signals.Add("intent_correction_accepted");
                if (prior.Candidate is { Diagnostics.Count: > 0 } rejected &&
                    state.Construction.Candidate is { Diagnostics.Count: 0 } corrected && rejected.Hash != corrected.Hash)
                    signals.Add("effective_correction");
                if (compact.SuspendedSteps?.Any(item => item.Status is "implemented" or "completed" &&
                    prior.Compact?.SuspendedSteps?.Any(previous => previous.Id == item.Id && previous.Status == "resuming") == true) == true)
                    signals.Add("dependency_satisfied");
            }
            (measurement.Transitions ??= []).Add(new(state.Revision + 1, kind, evidence.Length, behaviors.Length, completed.Length,
                progress.NonProductiveModelCalls) { Signals = signals.Count == 0 ? null : signals });
        }
    }

    // Only the last rejected decision on this page is correction evidence.
    // A changed source, an evidence read or a recovered receipt has its own basis.
    internal static JsonObject? IntentFeedback(PlanningSession state, int finalEndpoint)
    {
        if (state.PendingCall is not null || !state.Diagnostics.Any(d => d.Required) ||
            state.StrategyAttempts?.LastOrDefault() is not { } last ||
            last["phase"]?.ToString() != PlanningCompactConstruction.IntentPurpose ||
            last["strategy"]?["action"] is not JsonObject action || action["intent"] is not JsonObject intent ||
            intent["evidenceRequests"] is not null || last["cycleBasis"]?.ToString() != PlanningCompactConstruction.DecisionBasis(state))
            return null;
        var feedback = new JsonObject { ["rejected"] = intent.FirstOrDefault().Key, ["lastRequiredEndpoint"] = finalEndpoint };
        if (intent["clauses"] is JsonArray clauses)
        {
            var ends = clauses.OfType<JsonObject>().Select(c => c["through"]).OfType<JsonValue>()
                .Where(v => v.TryGetValue<int>(out _)).Select(v => v.GetValue<int>()).ToList();
            feedback["lastEndpoints"] = new JsonArray(ends.TakeLast(6).Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());
            if (intent["remainder"] is not null)
            {
                feedback.Remove("lastRequiredEndpoint");
                feedback["lastPrefixEndpointAllowed"] = finalEndpoint - 1;
                feedback["suffixClassifiedBy"] = "remainder";
            }
            else if (ends.Count > 0 && ends[^1] < finalEndpoint) feedback["firstMissing"] = ends[^1] + 1;
        }
        return feedback;
    }

    // Identical error text alone is insufficient. Compare the failed range
    // decision and the canonical repair input under the same evidence basis.
    internal static void CheckIntentCorrection(PlanningSession state, LLMRequest request)
    {
        if (!PlanningSessionCreation.CompactWire(state) || state.PendingCall is not null ||
            !state.Diagnostics.Any(d => d.Code == "CONSTRUCTION_SOURCE_COVERAGE") ||
            state.StrategyAttempts is not { Count: > 0 } attempts ||
            attempts[^1]["phase"]?.ToString() != PlanningCompactConstruction.IntentPurpose ||
            attempts[^1]["strategy"]?["action"] is not JsonObject action ||
            action["intent"] is not JsonObject intent || intent["clauses"] is not JsonArray ||
            PlanningOptimizationThresholds.RepeatsAdvisory(state)) return;
        var last = attempts[^1];
        var identity = PlanningGraphCompiler.Fingerprint(request.Prompt + "\n" + request.StructuredOutputSchema!.ToJsonString());
        if (attempts.Count > 1 && attempts[^2] is { } previous && previous["intentCorrection"]?.ToString() == identity &&
            previous["usefulState"]?.ToString() == last["usefulState"]?.ToString() &&
            previous["cycleBasis"]?.ToString() == last["cycleBasis"]?.ToString())
            throw new WorkflowRuntimeException("REPLAN_NO_PROGRESS",
                "The same correction failed to advance source coverage. " + state.Diagnostics.First(d => d.Code == "CONSTRUCTION_SOURCE_COVERAGE").Message);
        last["intentCorrection"] = identity;
    }

    internal static string Fingerprint(PlanningSession state)
    {
        var facts = Facts(state);
        return Hash(new JsonObject { ["evidence"] = Strings(facts.Evidence.Order(StringComparer.Ordinal)),
            ["behavior"] = Strings(facts.Behaviors.Order(StringComparer.Ordinal)),
            ["completed"] = Strings(facts.Completed.Order(StringComparer.Ordinal)) });
    }

    // Both read chains and repeated strategies require uninterrupted receipts
    // for the active block. A read can acquire information without satisfying
    // a prerequisite. A cycle additionally requires identical knowledge.
    internal static IEnumerable<(JsonObject Attempt, PlanningRequestMeasurement Call)> UnfinishedAttempts(PlanningSession state)
    {
        if (state.StrategyAttempts is not { Count: > 0 } attempts || state.RequestMeasurements is null) yield break;
        var index = attempts.Count;
        foreach (var call in state.RequestMeasurements.AsEnumerable().Reverse())
        {
            if (call.Admission != "admitted" || call.Result is null && call.RequestId == state.PendingCall?.Id) continue;
            if (index == 0 || call.Result != "complete" || call.Transitions is not { Count: > 0 } changes ||
                changes.Any(change => change.ProductiveChanges > 0 || change.CompletedRequirements > 0 ||
                    change.Kind == "prerequisite_binding" || change.Signals?.Any(signal => signal is
                        "prerequisite_bound" or "dependency_satisfied" or "effective_correction") == true ||
                    change.Signals is { } signals && signals.Contains("checkpoint_accepted") && !signals.Contains("equivalent_read"))) yield break;
            var attempt = attempts[--index];
            if (attempt["requestId"]?.ToString() != call.RequestId ||
                attempt["blockId"]?.ToString() != state.Construction?.Compact?.CurrentBlockId) yield break;
            yield return (attempt, call);
        }
    }

    // A repeat may be separated from its predecessor by several other decisions.
    // Compare canonical attempts only across contiguous completed calls. A missing
    // receipt, changed scope, new evidence or accepted checkpoint breaks the chain.
    internal static (int Period, int Calls) RepeatedCycle(PlanningSession state)
    {
        if (state.StrategyAttempts is not { Count: >= 2 } attempts || state.RequestMeasurements is null ||
            attempts[^1]["repeated"]?.GetValue<bool>() != true ||
            attempts[^1]["usefulState"]?.ToString() is not { } basis || basis != Fingerprint(state)) return default;
        // Keep the historical strategy identity and strict barrier intact.
        // New cycle observations also pin permissions, scope and exact contracts.
        var context = attempts[^1]["cycleBasis"]?.ToString();
        if (context is not null && context != PlanningCompactConstruction.DecisionBasis(state)) return default;
        var identities = new List<string>();
        foreach (var (attempt, row) in UnfinishedAttempts(state))
        {
            if (row.Transitions!.Any(change => change.Kind != "administrative" || change.NewEvidence != 0 ||
                    change.ProductiveChanges != 0 || change.CompletedRequirements != 0) ||
                attempt["cycleBasis"]?.ToString() != context ||
                attempt["usefulState"]?.ToString() != basis || attempt["identity"]?.ToString() is not { Length: > 0 } identity) break;
            identities.Add(identity);
        }
        // Z lengths on newest-first identities measure every candidate period
        // in linear time. Preserve early recurrence hints (ABA) only when no
        // complete repeat exists. A distant single match cannot hide two cycles.
        var matches = new int[identities.Count];
        (int Period, int Calls) best = default, hint = default;
        int start = 0, end = 0;
        for (var period = 1; period < identities.Count; period++)
        {
            var length = period < end ? Math.Min(end - period, matches[period - start]) : 0;
            while (period + length < identities.Count && identities[length] == identities[period + length]) length++;
            matches[period] = length;
            var calls = period + length;
            if (calls > end) (start, end) = (period, calls);
            if (length >= period && calls > best.Calls) best = (period, calls);
            else if (length > 0 && hint.Period == 0) hint = (period, calls);
        }
        return best.Period == 0 ? hint : best;
    }

    internal static string Strategy(PlanningSession state, string purpose, JsonNode response) => Strategy(state, purpose, response, out _);

    internal static string Strategy(PlanningSession state, string purpose, JsonNode response, out JsonObject evidence)
    {
        evidence = PlanningJsonTransport.Canonical(StrategyEvidence(state, response))!.AsObject();
        return purpose + ":" + Hash(evidence);
    }

    // Exact receipt recovery reuses its original assessment. Only distinct issued
    // requests can demonstrate a repeated strategy on unchanged useful state.
    internal static string AssessAttempt(PlanningSession state, string purpose, JsonNode response, string requestId,
        string prefix = "", string? suffix = null, JsonNode? issuedSchema = null, JsonNode? strategyResponse = null, JsonNode? exactIssuedSchema = null)
    {
        var attempts = state.StrategyAttempts ??= [];
        var responseHash = Hash(response);
        var schema = issuedSchema?.DeepClone();
        if (schema is JsonObject annotated) { annotated.Remove("title"); annotated.Remove("$comment"); }
        var schemaHash = schema is null ? null : Hash(schema);
        var exactSchemaHash = exactIssuedSchema is null ? null : Hash(exactIssuedSchema);
        var kind = issuedSchema is null ? "strategy" : "invalid_response";
        if (attempts.SingleOrDefault(attempt => attempt["requestId"]?.ToString() == requestId) is { } recovered)
        {
            if (recovered["responseHash"]?.ToString() != responseHash || recovered["schemaHash"]?.ToString() != schemaHash ||
                recovered["kind"]?.ToString() != kind || recovered["exactSchemaHash"]?.ToString() != exactSchemaHash)
                throw new PlanningConflictException("The recovered strategy attempt does not match its exact received response and issued schema.");
            if (recovered["repeated"]?.GetValue<bool>() == true) Repeated(recovered);
            return recovered["identity"]!.ToString();
        }
        var strategy = Strategy(state, purpose, strategyResponse ?? response, out var evidence);
        var usefulState = Fingerprint(state);
        var ordinary = prefix + strategy + ":progress:" + usefulState + (schemaHash is null ? "" : ":schema:" + schemaHash);
        var identity = suffix is null ? ordinary : ordinary + ":" + suffix;
        var previous = Previous(identity, ordinary);
        var attempted = new JsonObject { ["identity"] = identity, ["phase"] = purpose, ["requestId"] = requestId,
            ["blockId"] = state.Construction?.Compact?.CurrentBlockId, ["usefulState"] = usefulState,
            ["cycleBasis"] = PlanningCompactConstruction.DecisionBasis(state),
            ["strategy"] = evidence, ["kind"] = kind, ["responseHash"] = responseHash, ["schemaHash"] = schemaHash,
            ["exactSchemaHash"] = exactSchemaHash, ["repeated"] = previous is not null, ["previousRequestId"] = previous?["requestId"]?.ToString() };
        attempts.Add(attempted);
        if (previous is not null) Repeated(attempted, previous);
        return identity;

        JsonObject? Previous(string identity, string? ordinary = null) => attempts.FirstOrDefault(attempt =>
            attempt["requestId"]?.ToString() != requestId &&
            (attempt["identity"]?.ToString() == identity || ordinary is not null && attempt["identity"]?.ToString() == ordinary));
        void Repeated(JsonObject current, JsonObject? previous = null)
        {
            previous ??= attempts.SingleOrDefault(attempt => attempt["requestId"]?.ToString() == current["previousRequestId"]?.ToString());
            // This policy is captured only for fresh host-authorized sessions.
            // Historical campaigns retain their original repeat barrier.
            if (PlanningOptimizationThresholds.RepeatsAdvisory(state))
            {
                PlanningOptimizationThresholds.Record(state, purpose, "repeated_strategy", 2, 1,
                    new JsonObject { ["previousRequestId"] = previous?["requestId"]?.DeepClone(), ["requestId"] = requestId });
                return;
            }
            throw new WorkflowRuntimeException("REPLAN_NO_PROGRESS",
                "The same canonical strategy was repeated on unchanged useful evidence and accepted behavior" +
                (schemaHash is null ? "." : " under the same issued response schema.") + " Current request: " + requestId +
                "; prior request: " + previous?["requestId"]?.ToString() +
                ". Exact arguments, bindings, obligations and available evidence remain in the strategy-attempt journal.",
                details: new JsonObject { ["previousAttempt"] = previous?.DeepClone(), ["currentAttempt"] = current.DeepClone(),
                    ["remainingWork"] = state.Construction?.Compact is null ? null : PlanningCompactConstruction.RepeatContext(state, current) });
        }
    }

    private static JsonObject StrategyEvidence(PlanningSession state, JsonNode response)
    {
        var projected = response is JsonObject { Count: 1 } root && root["action"] is JsonObject action
            ? action.DeepClone() : response.DeepClone();
        var behavior = new Behavior(state.Plan ?? new(), state.Construction?.OpenScopes ?? []);
        var declarations = new List<(JsonObject Task, string Id, string Path)>();
        if (projected is JsonObject proposal &&
            (proposal["extension"] ?? (proposal["step"] as JsonObject)?["extension"] ?? (proposal["binding"] as JsonObject)?["extension"]) is JsonObject extension)
        {
            Tasks(extension["tasks"], "/tasks"); Tasks(extension["always"], "/always");
            if (extension["groups"] is JsonArray groups)
                for (var index = 0; index < groups.Count; index++)
                    if (groups[index] is JsonObject group) Scope(group["body"], "/groups/" + index + "/body");
        }
        var locals = declarations.GroupBy(item => item.Id, StringComparer.Ordinal).ToDictionary(group => group.Key,
            group => (group.Count() == 1 ? "local:" : "duplicate:") + group.First().Path, StringComparer.Ordinal);
        var localTasks = declarations.ToDictionary(item => item.Task, item => locals[item.Id]);
        Normalize(projected);
        JsonNode? selected = null;
        if (state.Construction?.Compact?.CurrentStep is { } step)
        {
            selected = new JsonObject
            {
                ["scope"] = step.Scope, ["kind"] = step.Kind, ["requirements"] = Strings(step.RequirementIds.Order(StringComparer.Ordinal)),
                ["closeRequirements"] = Strings(step.CloseRequirementIds.Order(StringComparer.Ordinal)),
                ["inputs"] = JsonSerializer.SerializeToNode(step.Inputs, PlanningJsonContext.Default.ListTaskValue),
                ["dependencyTaskIds"] = Strings(step.DependencyTaskIds.Order(StringComparer.Ordinal)),
                ["operationIds"] = Strings(step.OperationIds.Order(StringComparer.Ordinal)), ["groupId"] = step.GroupId,
                ["outputNames"] = Strings(step.OutputNames.Order(StringComparer.Ordinal))
            };
            Normalize(selected, local: false);
        }
        var consumers = new JsonArray((state.Construction?.Compact?.SuspendedSteps ?? [])
            .Where(item => item.Status is "waiting" or "resuming").Select(item => (JsonNode)new JsonObject
            {
                ["requirements"] = Strings(item.Consumer.RequirementIds),
                ["outputs"] = Strings(item.Consumer.OutputNames),
                ["operations"] = Strings(item.Consumer.OperationIds),
                ["inputs"] = new JsonArray(item.Consumer.Inputs.Select(input =>
                    JsonSerializer.SerializeToNode(input, PlanningJsonContext.Default.TaskValue)).ToArray()),
                ["type"] = JsonSerializer.SerializeToNode(item.Prerequisite.ExpectedType, PlanningJsonContext.Default.TaskType),
                ["evidence"] = Strings(item.Prerequisite.EvidenceAddresses)
            }).ToArray());
        Normalize(consumers, local: false);
        var result = new JsonObject { ["action"] = projected, ["selected"] = selected, ["consumers"] = consumers };
        // A protected refresh may establish another exact version of an operation
        // whose binding previously failed. That is another selected contract,
        // even if its operation ID is stable. Random action IDs, re-reading the
        // same metadata and unrelated new catalog rows are never novelty.
        var operations = new HashSet<string>(StringComparer.Ordinal);
        SelectedOperations(response);
        var refreshed = new JsonArray();
        foreach (var failure in (state.Discovery.Failures ?? []).Where(f =>
                     f.StepId == state.Construction?.Compact?.CurrentStep?.Id && state.Discovery.SupersededFailures?.Contains(f.Id, StringComparer.Ordinal) == true))
        {
            if (failure.CapabilityId is not null && failure.OperationId is not null && operations.Contains(failure.OperationId) &&
                failure.Category is "transport_unavailable" or "timeout" or "access_denied" &&
                state.Discovery.Resolved.Any(c => c.Id == failure.CapabilityId && c.Version == failure.ContractVersion))
                refreshed.Add((JsonNode)new JsonObject { ["operation"] = failure.OperationId, ["currentVersion"] = failure.ContractVersion, ["verifiedAfterFailure"] = true });
            if (failure.Category is not ("catalog_changed" or "invalid_contract")) continue;
            var previous = state.Discovery.Pages.Where(p => p.SourceId == failure.SourceId && p.SnapshotVersion == failure.SnapshotVersion)
                .SelectMany(p => p.Capabilities).ToArray();
            foreach (var current in PlanningDiscoveryFocus.VisiblePages(state).Where(p => p.SourceId == failure.SourceId)
                         .SelectMany(p => p.Capabilities).Where(c => c.Operation is not null && operations.Contains(c.Operation.Id)))
                foreach (var old in previous.Where(c => c.Id == current.Id && c.Version != current.Version))
                    refreshed.Add((JsonNode)new JsonObject { ["operation"] = current.Operation!.Id, ["previousVersion"] = old.Version, ["currentVersion"] = current.Version });
        }
        if (refreshed.Count > 0) result["refreshedContracts"] = new JsonArray(refreshed.Select(row => row!.ToJsonString()).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).Select(text => JsonNode.Parse(text)).ToArray());
        return result;

        void SelectedOperations(JsonNode? node)
        {
            if (node is JsonArray array) { foreach (var child in array) SelectedOperations(child); }
            if (node is not JsonObject obj) return;
            if (obj["operationIds"] is JsonArray ids) foreach (var id in ids.OfType<JsonValue>()) operations.Add(id.ToString());
            if (obj["kind"]?.ToString() == "operation" && obj["operation"] is JsonValue operation) operations.Add(operation.ToString());
            foreach (var child in obj.Select(p => p.Value)) SelectedOperations(child);
        }

        void Tasks(JsonNode? node, string path)
        {
            if (node is not JsonArray tasks) return;
            for (var index = 0; index < tasks.Count; index++)
            {
                if (tasks[index] is not JsonObject task || task["id"] is not JsonValue id || !id.TryGetValue<string>(out _)) continue;
                var location = path + "/" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                declarations.Add((task, id.ToString(), location));
                Scope(task["body"], location + "/body"); Scope(task["otherwise"], location + "/otherwise");
                if (task["branches"] is JsonArray branches)
                    for (var branch = 0; branch < branches.Count; branch++) Scope(branches[branch], location + "/branches/" + branch);
            }
        }
        void Scope(JsonNode? node, string path)
        { if (node is JsonObject scope) { Tasks(scope["tasks"], path + "/tasks"); Tasks(scope["always"], path + "/always"); } }
        string TaskIdentity(string id, bool local) => local && locals.TryGetValue(id, out var declared) ? declared : behavior.TaskIdentity(id);
        string ScopeIdentity(string path, bool local)
        {
            if (local && path.Split('/') is ["", "tasks", var id, ..] && locals.TryGetValue(id, out var declared))
                return declared + path[("/tasks/" + id).Length..];
            return behavior.ScopeIdentity(path, includeSequence: true);
        }
        static bool StringArray(JsonArray values) => values.All(value => value is JsonValue item && item.TryGetValue<string>(out _));
        void Normalize(JsonNode? node, bool local = true)
        {
            if (node is JsonArray array) { foreach (var child in array) Normalize(child, local); return; }
            if (node is not JsonObject value) return;
            if (value.ContainsKey("requirementIds") && value.ContainsKey("successCriteria"))
                foreach (var key in new[] { "informationNeeds", "expectedResults", "successCriteria" }) value.Remove(key);
            // Only navigation prose is removed. Typed literals (including Text)
            // and actual operation bindings remain part of the attempted strategy.
            foreach (var key in new[] { "objective", "reason", "expectedOutputs", "need", "id", "baseHash" })
                if (!(key == "objective" && value["kind"]?.ToString() == "transform" && value.ContainsKey("resultType"))) value.Remove(key);
            if (local && localTasks.TryGetValue(value, out var declaration)) value["id"] = declaration;
            foreach (var key in new[] { "inputTaskIds", "dependencyTaskIds", "dependsOn" })
                if (value[key] is JsonArray ids && StringArray(ids)) value[key] = Strings(ids.Select(id => TaskIdentity(id!.GetValue<string>(), local)).Order(StringComparer.Ordinal));
            foreach (var key in new[] { "requirementIds", "closeRequirementIds", "operationIds", "outputNames" })
                if (value[key] is JsonArray ids && StringArray(ids)) value[key] = Strings(ids.Select(id => id!.GetValue<string>()).Order(StringComparer.Ordinal));
            foreach (var key in new[] { "scope", "continueInScope" })
                if (value[key] is JsonValue scope && scope.TryGetValue<string>(out var path)) value[key] = ScopeIdentity(path, local);
            if (value["closeScopes"] is JsonArray scopes && StringArray(scopes)) value["closeScopes"] = Strings(scopes.Select(scope => ScopeIdentity(scope!.GetValue<string>(), local)));
            if (value["kind"]?.ToString() is "output" or "present" && value["source"] is JsonValue producer && producer.TryGetValue<string>(out var source))
                value["source"] = TaskIdentity(source, local);
            if (value["rollbackTask"] is JsonValue rollback && rollback.TryGetValue<string>(out var target)) value["rollbackTask"] = TaskIdentity(target, local);
            if (value["reselectStep"] is JsonValue reselection && reselection.TryGetValue<string>(out _)) value["reselectStep"] = "reselect";
            foreach (var child in value.Select(pair => pair.Value).ToArray()) Normalize(child, local);
        }
    }

    private static (HashSet<string> Evidence, HashSet<string> Behaviors, HashSet<string> Completed, Dictionary<string, string> Repeats) Facts(PlanningSession state)
    {
        var evidence = (state.Construction?.Compact?.Progress?.Evidence ?? []).ToHashSet(StringComparer.Ordinal);
        evidence.UnionWith(SuppliedOriginals(state));
        // Count a verified interval once per candidate. Rewording a verdict,
        // retrying a request or merely inspecting evidence cannot advance it.
        if (state.Construction?.Candidate is { } reviewed && reviewed.Reviews.LastOrDefault() is { } receipt &&
            receipt["outcome"]?.ToString() == "ok" && receipt["candidateHash"]?.ToString() == reviewed.Hash &&
            receipt["context"]?["verification"] is JsonObject span)
            evidence.Add($"review:{reviewed.Hash}:{span["offset"]}:{span["end"]}");
        foreach (var source in state.Construction?.Compact?.Sources ?? [])
            // Source coordinates are host-owned coverage of the unchanged original.
            // Identical text at two original positions still requires both pages.
            if (source.Indexed && source.Kind is "page" or "answer_page" or "revision_page")
                evidence.Add("original:" + source.Id + ":" + Hash(JsonValue.Create(source.Text)!));
        var selectedOperations = (state.Construction?.Compact?.CurrentStep?.OperationIds ?? [])
            .Concat(state.Plan is null ? [] : TaskPlanRevisions.Tasks(state.Plan).Select(task => task.Operation).OfType<string>())
            .ToHashSet(StringComparer.Ordinal);
        if (selectedOperations.Count > 0)
        {
            foreach (var group in PlanningCompactConstruction.RetainedContracts(state).ToLookup(capability => TaskOperations.Id(capability)))
                if (selectedOperations.Contains(group.Key) && PlanningCompactConstruction.UniqueAllowedContract(state, group) is { } capability)
                    evidence.Add("contract:" + Hash(JsonSerializer.SerializeToNode(capability, PlanningJsonContext.Default.PlanningCapability)!));
        }
        // Track deliberately retrieved originals separately from newly selected
        // contracts. Catalog rows by themselves are exploration.
        foreach (var entry in state.Construction?.Evidence ?? [])
            if (entry.Key.StartsWith("schema", StringComparison.Ordinal) || entry.Key.StartsWith("description:", StringComparison.Ordinal) ||
                entry.Key.StartsWith("requirement:", StringComparison.Ordinal) || entry.Key.StartsWith("source:", StringComparison.Ordinal))
                evidence.Add("retrieved:" + entry.Key + ":" + Hash(entry.Value));
        var plan = state.Construction?.Candidate is { Diagnostics.Count: 0 } candidate &&
            candidate.BaseHash == PlanningConstruction.Hash(state.Plan) && candidate.Hash == PlanningConstruction.Hash(candidate.Plan)
            ? candidate.Plan : state.Plan;
        var openScopes = plan is not null && ReferenceEquals(plan, state.Construction?.Candidate?.Plan)
            ? state.Construction!.Candidate!.OpenScopes : state.Construction?.OpenScopes ?? [];
        var behavior = plan is null ? null : new Behavior(plan, openScopes);
        var repeats = plan is null ? [] : EquivalentReads(state, plan);
        var behaviors = behavior?.Facts(repeats) ?? [];
        // ResumeStep has checked the owner, checkpoint, lexical visibility and
        // expected type. Count the resulting input once across cursor renames.
        if (state.Construction?.Compact is { ResumingStepId: { } id, CurrentStep: { } step } compact &&
            compact.SuspendedSteps?.SingleOrDefault(item => item.Id == id && item.Status == "resuming") is { } resumed &&
            behavior is not null && step.BlockId == resumed.Consumer.BlockId)
        {
            foreach (var input in step.Inputs.Where(input => !resumed.Consumer.Inputs.Any(prior => TaskPlanRevisions.Same(prior, input))))
                evidence.Add("prerequisite:" + Hash(new JsonObject
                {
                    ["requirements"] = Strings(resumed.Consumer.RequirementIds.Order(StringComparer.Ordinal)),
                    ["scope"] = behavior.ScopeIdentity(step.Scope), ["binding"] = behavior.Value(input),
                    ["type"] = PlanningConstruction.Node(resumed.Prerequisite.ExpectedType, PlanningJsonContext.Default.TaskType),
                    ["originals"] = Strings(resumed.Prerequisite.EvidenceAddresses.Order(StringComparer.Ordinal))
                }));
        }
        var completed = (state.Construction?.Requirements ?? []).Where(requirement => requirement.Status == "closed")
            .Select(requirement => requirement.Id).ToHashSet(StringComparer.Ordinal);
        return (evidence, behaviors, completed, repeats);
    }

    private static IEnumerable<string> SuppliedOriginals(PlanningSession state)
    {
        var pages = (state.Construction?.Compact?.Sources ?? []).Where(source => source.Kind is "page" or "revision_page").ToArray();
        if (string.Concat(pages.Select(page => page.Text)) == state.Request.Prompt)
            foreach (var page in pages.Where(page => page.Version == PlanningGraphCompiler.Fingerprint(page.Text)))
                yield return OriginalIdentity(page.Text);
        foreach (var batch in state.AnswerHistory ?? [])
            foreach (var answer in batch.Answers)
            {
                var original = answer.Text ?? batch.Questions.SingleOrDefault(question => question.Id == answer.QuestionId)?
                    .Alternatives.SingleOrDefault(alternative => alternative.Id == answer.AlternativeId)?.Description;
                if (original is not null) yield return OriginalIdentity(original);
            }
    }

    private static string OriginalIdentity(string text) => "supplied_original:" + Hash(JsonValue.Create(text));

    private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
    // Stream canonical JSON once. Materializing a sorted clone and a UTF-16
    // string for every producer previously copied each nested binding twice.
    internal static string Hash(JsonNode? value)
    {
        var bytes = new System.Buffers.ArrayBufferWriter<byte>(512);
        using var writer = new Utf8JsonWriter(bytes);
        Write(value);
        writer.Flush();
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes.WrittenSpan));

        void Write(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject obj:
                    writer.WriteStartObject();
                    foreach (var pair in obj.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                    {
                        writer.WritePropertyName(pair.Key);
                        Write(pair.Value);
                    }
                    writer.WriteEndObject();
                    break;
                case JsonArray array:
                    writer.WriteStartArray();
                    foreach (var item in array) Write(item);
                    writer.WriteEndArray();
                    break;
                case null: writer.WriteNullValue(); break;
                default: node.WriteTo(writer); break;
            }
        }
    }
    // A read is still a real invocation. An unchanged observation alone
    // earns no additional progress. Keep exact source IDs here: two equal
    // producers can denote different samples even under the same contract.
    internal static Dictionary<string, string> EquivalentReads(PlanningSession state, TaskPlan plan)
    {
        var repeats = new Dictionary<string, string>(StringComparer.Ordinal);
        if (state.Construction?.Compact is not { } compact || state.Catalog is null ||
            !plan.Root.Tasks.Where(t => t.Operation is not null).GroupBy(t => t.Operation).Any(g => g.Skip(1).Any()))
            return repeats;

        var owners = new Dictionary<string, PlanningConstructionCheckpoint>(StringComparer.Ordinal);
        foreach (var checkpoint in state.Construction.Checkpoints)
            foreach (var taskId in checkpoint.TaskIds)
                if (checkpoint.InvalidatedTaskIds.Contains(taskId)) owners.Remove(taskId);
                else owners[taskId] = checkpoint;
        // The count of samples declared together belongs to the fragment.
        // They may supply an earlier observation to an individual decision,
        // but cannot be retries of each other. Do not serialize later batches.
        bool Individual(string id) => owners.TryGetValue(id, out var owner) ? owner.TaskIds.Count == 1 :
            state.Construction.Candidate?.TaskIds is not { Count: > 1 } batch || !batch.Contains(id);
        var last = plan.Root.Tasks.FindLastIndex(t => t.Operation is not null && Individual(t.Id));
        if (last < 1) return repeats;

        var contracts = PlanningCompactConstruction.RetainedContracts(state).ToLookup(TaskOperations.Id, StringComparer.Ordinal);
        var reads = new Dictionary<string, bool>(StringComparer.Ordinal);
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        // Only compare within the same straight-line region. Unknown effects,
        // nested control, group calls and cleanup never share its observations.
        for (var index = 0; index <= last; index++)
        {
            var task = plan.Root.Tasks[index];
            if (task.Kind == "value") continue;
            if (task is not { Kind: "operation", Operation: { } id } || !ReadOnly(id))
            {
                seen.Clear();
                continue;
            }
            var owner = owners.GetValueOrDefault(task.Id);
            var step = owner?.Step ?? compact.CurrentStep;
            var block = step?.BlockId ?? compact.CurrentBlockId;
            if (task.PreserveStep || compact.Blocks?.Any(b => b.Id == block && b.ExactSteps.HasValue) == true) continue;
            var declaration = PlanningConstruction.Node(task, PlanningJsonContext.Default.PlanTask)!.AsObject();
            declaration.Remove("id");
            declaration.Remove("objective");
            if (task.Inputs.Count > 1)
                declaration["inputs"] = new JsonArray(declaration["inputs"]!.AsArray()
                    .OrderBy(item => item!["name"]!.ToString(), StringComparer.Ordinal).Select(item => item!.DeepClone()).ToArray());
            declaration["dependsOn"] = Strings(task.DependsOn.Order(StringComparer.Ordinal));
            declaration["block"] = block;
            declaration["requirements"] = Strings((owner?.RequirementIds ?? step?.RequirementIds ?? []).Order(StringComparer.Ordinal));
            var key = Hash(declaration);
            if (!seen.TryAdd(key, task.Id) && Individual(task.Id)) repeats[task.Id] = seen[key];
        }
        return repeats;

        bool ReadOnly(string id)
        {
            if (!reads.TryGetValue(id, out var read))
                reads[id] = read = PlanningCompactConstruction.UniqueAllowedContract(state, contracts[id]) is
                    { EffectKind: "read", Version.Length: > 0, ArtifactContract: null, Composition: null };
            return read;
        }
    }

    private sealed class Behavior(TaskPlan plan, IEnumerable<string> openScopes)
    {
        private readonly TaskPlanSymbols _symbols = new(plan);
        private readonly HashSet<string> _openScopes = openScopes.ToHashSet(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _identities = new(StringComparer.Ordinal);
        private readonly HashSet<string> _visiting = new(StringComparer.Ordinal);

        internal HashSet<string> Facts(Dictionary<string, string> repeats)
        {
            var facts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in _symbols.Tasks.Values.Where(task => !repeats.ContainsKey(task.Task.Id) &&
                !TransparentSequence(task.Task) && Productive(task.Task))
                .GroupBy(task => TaskIdentity(task.Task.Id), StringComparer.Ordinal))
                for (var occurrence = 0; occurrence < group.Count(); occurrence++)
                    facts.Add("task:" + group.Key + ":" + occurrence.ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (var output in plan.Root.Outputs) facts.Add("public:" + Hash(new JsonObject { ["name"] = output.Name, ["value"] = Value(output.Value) }));
            return facts;
        }

        internal string ScopeIdentity(string path, bool includeSequence = false)
        {
            if (path == "/root") return "/root";
            var scope = _symbols.Scopes.SingleOrDefault(item => item.Path == path);
            if (scope is null) return "unavailable_scope";
            if (!includeSequence && scope.Owner is { } wrapper && TransparentSequence(wrapper) && !_openScopes.Contains(path))
                return scope.Parent is null ? "/root" : ScopeIdentity(scope.Parent.Path);
            if (scope.Owner is { } owner)
                return Hash(new JsonObject { ["kind"] = owner.Kind, ["condition"] = Value(owner.Condition), ["items"] = Value(owner.Items),
                    ["edge"] = ReferenceEquals(scope.Source, owner.Body) ? "body" : ReferenceEquals(scope.Source, owner.Otherwise) ? "otherwise" :
                        "branch:" + owner.Branches.IndexOf(scope.Source).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["requires"] = Value(owner.Requires), ["after"] = Strings(owner.DependsOn.Select(TaskIdentity).Order(StringComparer.Ordinal)),
                    ["parallel"] = owner.Parallel, ["maxItems"] = owner.MaxItems, ["maxConcurrency"] = owner.MaxConcurrency,
                    ["parent"] = scope.Parent is null ? null : ScopeIdentity(scope.Parent.Path, includeSequence) });
            var group = scope.Group;
            return group is null ? "scope" : "group:" + Hash(JsonSerializer.SerializeToNode(group.Inputs, PlanningJsonContext.Default.ListTaskInput));
        }

        private static readonly string[] IdentityFields =
            ["inputs", "outputs", "requires", "condition", "items", "dependsOn", "body", "otherwise", "branches"];

        internal string TaskIdentity(string id)
        {
            if (_identities.TryGetValue(id, out var identity)) return identity;
            if (!_symbols.Tasks.TryGetValue(id, out var entry)) return "unavailable_producer";
            if (!_visiting.Add(id)) return "cyclic_producer";
            var task = entry.Task;
            // The progress projection replaces bindings and scopes with their
            // producer identities. Avoid rendering and trimming them twice.
            var declaration = PlanningConstruction.Node(task, PlanningJsonContext.Default.PlanTask)!.AsObject();
            foreach (var field in IdentityFields) declaration.Remove(field);
            var node = PlanningJsonTransport.TaskPlanPart(declaration)!.AsObject();
            node.Remove("id");
            // A transform objective is executable interpreter input. Other task
            // objectives are planning labels and cannot reset this progress guard.
            if (task.Kind != "transform") node.Remove("objective");
            node["inputs"] = Outputs(task.Inputs); node["outputs"] = Outputs(task.Outputs);
            node["requires"] = Value(task.Requires); node["condition"] = Value(task.Condition); node["items"] = Value(task.Items);
            node["dependsOn"] = Strings(task.DependsOn.Select(TaskIdentity).Order(StringComparer.Ordinal));
            node["body"] = Scope(task.Body); node["otherwise"] = Scope(task.Otherwise);
            node["branches"] = new JsonArray(task.Branches.Select(scope => (JsonNode?)Scope(scope)).ToArray());
            node["owner"] = ScopeIdentity(entry.Scope.Path);
            if (task.Group is { } groupId && plan.Groups.SingleOrDefault(group => group.Id == groupId) is { } group)
                node["group"] = new JsonObject { ["inputs"] = JsonSerializer.SerializeToNode(group.Inputs, PlanningJsonContext.Default.ListTaskInput), ["body"] = Scope(group.Body) };
            _visiting.Remove(id);
            return _identities[id] = Hash(node);
        }

        private JsonObject? Scope(TaskScope? scope) => scope is null ? null : new()
        {
            ["tasks"] = Strings(EffectiveTasks(scope.Tasks).Where(Productive).Select(task => TaskIdentity(task.Id))),
            ["always"] = Strings(EffectiveTasks(scope.Always).Where(Productive).Select(task => TaskIdentity(task.Id))), ["outputs"] = Outputs(scope.Outputs)
        };

        private static IEnumerable<PlanTask> EffectiveTasks(IEnumerable<PlanTask> tasks)
        {
            foreach (var task in tasks)
                if (TransparentSequence(task))
                    foreach (var child in EffectiveTasks(task.Body!.Tasks)) yield return child;
                else yield return task;
        }

        private JsonArray Outputs(IEnumerable<TaskOutput> outputs) => new(outputs.Select(output => (JsonNode)new JsonObject
            { ["name"] = output.Name, ["value"] = Value(output.Value) }).ToArray());

        internal JsonNode? Value(TaskValue? value)
        {
            if (value is null) return null;
            var node = new JsonObject
            {
                ["kind"] = value.Kind, ["text"] = value.Text, ["number"] = value.NumberToken?.DeepClone(),
                ["boolean"] = value.Boolean, ["port"] = value.Port, ["predicate"] = value.Predicate,
                ["source"] = value.Kind is "output" or "present" && value.Source is { } source ? TaskIdentity(source) : value.Source,
                ["items"] = new JsonArray(value.Items.Select(Value).ToArray()), ["members"] = Outputs(value.Members)
            };
            if (value.SelectedFields is not null) node["selectedFields"] = value.SelectedFields.DeepClone();
            return node;
        }

        private static bool TransparentSequence(PlanTask task) => task.Kind == "sequence" && task.Requires is null &&
            task.DependsOn.Count == 0 && task.Inputs.Count == 0 && task.Outputs.Count == 0 &&
            task.Body is { Outputs.Count: 0, Always.Count: 0 };

        private static bool Productive(PlanTask task) => task.Kind is not ("sequence" or "conditional" or "parallel" or "foreach") ||
            task.Kind == "sequence" && !TransparentSequence(task) ||
            task.Body is { } body && (body.Outputs.Count > 0 || TaskPlanRevisions.Tasks(body).Any(Productive)) ||
            task.Otherwise is { } otherwise && (otherwise.Outputs.Count > 0 || TaskPlanRevisions.Tasks(otherwise).Any(Productive)) ||
            task.Branches.Any(branch => branch.Outputs.Count > 0 || TaskPlanRevisions.Tasks(branch).Any(Productive));
    }
}
