using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning;

public sealed partial class HybridWorkflowPlanner
{
    private const string BusinessReviewInstructions = """
        Check business behavior from actual actions, arguments, values, controls, effects and results. Technical contracts and bindings are checked. Extract returns observed facts. Check derived strings against consumer bindings. requires asserts true before the task, including for a direct Boolean output. Verify its source and the failure path. Where evidence is required, check that it is nonempty, relates to the actual subject and supports the asserted result. Check that each failed path returns its observed cause through the common result. Labels alone prove no behavior. group declares a reusable body; call invokes it; an inline loop body is not a reusable group. Root outputs return to the caller; nested exports and written files are different.
        Predicate items evaluate left to right. The and/or operators short-circuit. A false left side of and or a true left side of or skips the right side, including nested checked reads. For at_index, trace the actual array, position and preceding bounds on every path that reaches the read. A later bound cannot protect an earlier read.
        For completed_workflow public results, compare the originals, declaredPublicOutputs and actual publicOutputs. A caller result requested by the originals but omitted from the declared interface remains a defect. Files, internal exports and operation return schemas do not themselves require additional public output declarations. Assess actual file materialization, result provenance and truthful success/failure independently; an empty public interface proves neither fulfillment nor a missing file effect.
        For current_block, assess the coherent behavior against its preserved business criteria, including accepted contributions, and interactions with supporting producers and ancestor controls. Legitimate future work in open scopes is not an omission; current arguments/effects must still respect originals. Finite iteration ceilings are not required business cardinalities. For completed_workflow, check every original obligation, composition, actual results and cleanup on success and failure.
        Return ok for sound behavior and completion claims. Use needs_change for a demonstrated current violation. Cite the original obligation IDs and target only the concrete actions, scopes or outputs whose behavior needs correction. Cite unchanged supporting actions in the reason. Use needs_context with exact offered addresses for missing necessary evidence. Missing context is not a proved defect. Assess value meaning and provenance, not just types. Reassess retained prior concerns against actual changes or contrary evidence: changed wording alone is no repair. No verdict establishes runtime success or authorizes effects.
        """;

    internal static JsonObject ConstructionReviewSchema(JsonObject context, bool advisoryOptimization = false, bool singleRead = false)
    {
        JsonObject Reason()
        {
            var reason = new JsonObject { ["type"] = "string", ["minLength"] = 1 };
            if (!advisoryOptimization) reason["maxLength"] = 768;
            return reason;
        }
        JsonObject Citation()
        {
            // Give exact alternatives when typography is easily lost during
            // transcription. Each choice is still checked against the original.
            if (SingleOriginal(context) is not { Length: > 0 and <= 768 } text ||
                !text.Any(c => c > 127 && char.IsPunctuation(c))) return Reason();
            var parts = new List<string>();
            var start = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] is not ('.' or '!' or '?' or '\n') ||
                    i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]) && text[i] != '\n') continue;
                parts.Add(text[start..(i + 1)].Trim());
                start = i + 1;
            }
            parts.Add(text[start..].Trim());
            parts.Add(text);
            var menu = parts.Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
            return menu.Length is > 0 and <= 16 ? PlanningSchemas.Enum(menu) : Reason();
        }
        // Compare facts before selecting a verdict on recorded sequences
        // and linked reads. Every verdict retains its reason and domains.
        JsonObject Verdict(string name, params (string, JsonObject)[] fields) =>
            context["recordedSequence"] is not null || context["readFlow"] is not null
                ? PlanningSchemas.Object([("reason", Reason()), ("verdict", PlanningSchemas.Enum(name)), .. fields])
                : PlanningSchemas.Object([("verdict", PlanningSchemas.Enum(name)), ("reason", Reason()), .. fields]);
        var count = TextChecks(context).Count();
        var accept = Verdict("ok");
        if (count > 0)
        {
            var expected = PlanningSchemas.Array(PlanningBindingSchemas.TextAffixes(), count, count);
            accept = context["readFlow"]?["quoteRequired"]?.GetValue<bool>() == true
                ? Verdict("ok", ("quote", Citation()), ("expected", expected))
                : Verdict("ok", ("expected", expected));
        }
        var decisions = new JsonArray();
        if (context["independent"]?["conflicts"] is not JsonArray { Count: > 0 } &&
            context["sourceExpectation"]?["conflicts"] is not JsonArray { Count: > 0 }) decisions.Add((JsonNode)accept);
        else if (SingleOriginal(context) is not null && context["challengeUsed"] is null &&
            (context["independent"]?["conflicts"] is not JsonArray { Count: > 0 } || context["independent"]?["first"] is not null))
            decisions.Add((JsonNode)Verdict("challenge", ("quote", Citation())));
        var (obligations, targets) = BusinessFindingDomains(context);
        if (obligations.Length > 0 && targets.Length > 0)
            decisions.Add((JsonNode)Verdict("needs_change",
                ("obligations", PlanningSchemas.Array(PlanningSchemas.Enum(obligations), 1, advisoryOptimization ? null : 3)),
                ("targets", PlanningSchemas.Array(PlanningSchemas.Enum(targets), 1, advisoryOptimization ? null : 3))));
        var addresses = BusinessEvidenceAddresses(context, advisoryOptimization);
        decisions.Add((JsonNode)Verdict("needs_context", ("contextRequests", addresses.Length == 0
                ? PlanningSchemas.Array(PlanningSchemas.String(), 0, 0) : PlanningSchemas.Array(PlanningSchemas.Enum(addresses), 1, singleRead ? 1 : advisoryOptimization ? null : 8))));
        return PlanningSchemas.Object(("decision", new JsonObject { ["anyOf"] = decisions }));
    }

    private static IEnumerable<JsonObject> TextChecks(JsonObject context) =>
        (context["readFlow"]?["argumentLinks"] as JsonArray ?? []).OfType<JsonObject>().Where(link => link["check"] is not null);

    private static string? SingleOriginal(JsonObject context) =>
        context["requirements"] is JsonArray { Count: 1 } requirements &&
        requirements[0]?["original"] is JsonValue original && original.TryGetValue<string>(out var text) ? text : null;

    internal static bool TextExpectationsMatch(JsonObject context, JsonNode report)
    {
        if (context["sourceExpectation"]?["conflicts"] is JsonArray { Count: > 0 } ||
            context["independent"]?["conflicts"] is JsonArray { Count: > 0 }) return false;
        var checks = TextChecks(context).ToArray();
        if (checks.Length == 0) return report["decision"]?["expected"] is null;
        // The frozen context, including on replay, determines whether the
        // reviewer must cite the source. Never infer intent from its prose.
        if (context["readFlow"]?["quoteRequired"]?.GetValue<bool>() == true &&
            (report["decision"]?["quote"] is not JsonValue citation || !citation.TryGetValue<string>(out var quote) ||
             string.IsNullOrWhiteSpace(quote) || SingleOriginal(context)?.Contains(quote, StringComparison.Ordinal) != true)) return false;
        if (report["decision"]?["expected"] is not JsonArray expected || expected.Count != checks.Length) return false;
        for (var i = 0; i < checks.Length; i++)
        {
            var link = checks[i];
            if (!JsonNode.DeepEquals(link["check"], JsonValue.Create(i + 1)) ||
                expected[i] is not JsonObject { Count: 2 } pair ||
                !Matches("prefix") || !Matches("suffix")) return false;

            bool Matches(string side) => pair[side] is JsonValue part && part.TryGetValue<string>(out var literal) &&
                literal == (link[side]?.ToString() ?? "");
        }
        return true;
    }

    internal static bool ConstructionReviewIssued(JsonNode? schema) => schema?["properties"]?["decision"]?["anyOf"] is JsonArray branches &&
        branches.Any(branch => branch?["properties"]?["verdict"]?["enum"]?[0]?.ToString() is "ok" or "challenge" or "needs_context");

    internal static (JsonObject Context, LLMRequest Request) CreateConstructionReviewRequest(PlanningSession state, bool global)
    {
        var candidate = state.Construction!.Candidate!;
        var reconsideration = PendingBusinessReconsideration(state);
        if (reconsideration?["context"] is JsonObject previous)
            return ReviewRequest(state, global, previous.DeepClone().AsObject());
        var purpose = global ? PlanningConstruction.GlobalPurpose : PlanningConstruction.LocalPurpose;
        var limit = PlanningConstructionInputPolicy.EffectiveLimit(state.Request, purpose);
        var offset = 0;
        var pageSize = PlanningBusinessProjection.ReviewPageSize(state);
        var batch = pageSize;
        var symbols = new TaskPlanSymbols(candidate.Plan);
        string? prior = null;
        // A receipt advances only its own contiguous span. A corrected flat
        // prefix may be reused after replaying its exact projection. Dependencies
        // in a closed group or control can reach outside that prefix.
        foreach (var row in candidate.Reviews)
        {
            if (row["context"]?["verification"] is not JsonObject window || window["composition"] is not null ||
                window["offset"]?.GetValue<int>() != offset || window["prior"]?.ToString() != prior ||
                row["purpose"]?.ToString() != purpose || row["candidateHash"]?.ToString() is not { } hash ||
                !ReviewValid(state, row, hash, candidate.BaseHash, ConstructionClaimsHash(state), global)) continue;
            var end = window["end"]!.GetValue<int>();
            if (hash != candidate.Hash)
            {
                var plan = candidate.Plan;
                if (plan.Groups.Count > 0 || plan.Root.Always.Count > 0 || plan.Root.Tasks.Count != window["total"]!.GetValue<int>() ||
                    plan.Root.Tasks.Any(task => task.Kind is not ("operation" or "value"))) continue;
                // Replay the exact supporting declarations cited at the time. A later
                // finding can add targets outside this span. The final review still
                // sees every outstanding concern before resolving any of them.
                var reviewed = row["context"]!.DeepClone().AsObject();
                var targets = (reviewed["priorConcerns"] as JsonArray ?? [])
                    .SelectMany(c => c?["targets"] as JsonArray ?? []).Select(id => id!.ToString()).Distinct(StringComparer.Ordinal).ToArray();
                reviewed.Remove("priorConcerns");
                var projection = PlanningBusinessProjection.Build(state, global, offset, end - offset, prior, targets, symbols);
                if (reviewed["readFlow"] is not null) AddLinks(projection, TextChecks(reviewed).Any());
                if (!JsonNode.DeepEquals(reviewed, projection)) continue;
            }
            // The previous measured span is a packing hint only. Allow
            // growth when the next declarations have smaller interfaces.
            batch = Math.Clamp(2 * (end - offset), 1, pageSize);
            offset = end;
            prior = ReceiptLink(row);
        }
        // This is a materialization batch, not a workflow or token limit.
        // Split on the serialized wire request, including strict schema and IDs.
        var outstanding = PlanningConstruction.OutstandingTargets(candidate);
        if (global && offset == 0 && outstanding.Length == 0 && state.Construction.Evidence is not { Count: > 0 } &&
            PlanningSessionCreation.CompactWire(state) && PlanningCompactConstruction.CoversRecordedRule(state, candidate.Plan))
        {
            // Build from the normal projection, preserving originals, policy, actual
            // caller bindings and actionable boundary evidence. Omit only proved rows.
            var context = PlanningBusinessProjection.Build(state, true, take: 1, symbols: symbols);
            if (context["recordedSequence"]?["verifiedRule"] is JsonObject rule)
            {
                // The sample is not a new sequence. Carry its absolute positions
                // through the value-table renderer and canonical restoration.
                if (context["verification"]?["positions"] is JsonArray positions)
                    context["boundaryPositions"] = positions.DeepClone();
                context.Remove("verification");
                PlanningCompactConstruction.ProjectExpectation(state, context);
                PlanningCompactConstruction.ProjectIndependent(state, context);
                context[rule["operator"]!.ToString() == PlanningCompactConstruction.ListedOperator
                    ? "listedExpansion" : "uniformExpansion"] = true;
                context["recordedSequence"]!["coverage"] = PlanningCompactConstruction.SequenceCoverage(state.Construction, candidate.Plan);
                if (context["listedExpansion"] is not null)
                    context["checkedSourceItems"] = PlanningCompactConstruction.CheckedSourceItems(
                        state.Construction.Compact!.CurrentStep!.RecordedRule!);
                const int width = PlanningConstruction.TaskDirectoryPageSize;
                var count = candidate.Plan.Root.Tasks.Count;
                var offsets = new[] { 0, count / 2 / width * width, (count - 1) / width * width };
                context["reviewRanges"] = new JsonArray(offsets.Distinct().Select(offset => (JsonNode)new JsonObject
                {
                    ["from"] = offset + 1, ["through"] = Math.Min(offset + width, count),
                    ["evidence"] = FormattableString.Invariant($"page:tasks:{offset}")
                }).ToArray());
                rule["lastIndex"] = rule["firstIndex"]!.GetValue<int>() + candidate.Plan.Root.Tasks.Count - 1;
                var compact = ReviewRequest(state, true, context);
                var issued = PlanningModelCalls.PrepareRequest(state, purpose, compact.Request.Prompt,
                    compact.Request.StructuredOutputSchema!.AsObject());
                if (ModelRequestAdmission.EstimateTokens(issued) <= limit) return compact;
            }
        }
        for (var take = batch; ;)
        {
            var context = PlanningBusinessProjection.Build(state, global, offset, take, prior, outstanding, symbols);
            if (global)
            {
                PlanningCompactConstruction.ProjectExpectation(state, context);
                PlanningCompactConstruction.ProjectIndependent(state, context);
            }
            // Index only the consumers actually shown. The full expressions,
            // scopes, conditions and linked coverage still govern review.
            if (PlanningSessionCreation.CompactWire(state) && AddLinks(context))
            {
                var linked = ReviewRequest(state, global, context);
                var wire = PlanningModelCalls.PrepareRequest(state, purpose, linked.Request.Prompt, linked.Request.StructuredOutputSchema!.AsObject());
                var size = ModelRequestAdmission.EstimateTokens(wire);
                if (size <= limit) return linked;
                if (TextChecks(context).Any())
                {
                    // Split or let normal admission refuse the indivisible request.
                    // Dropping the comparison would change the approval standard.
                    take = Math.Min(take, context["actions"]!.AsArray().Count);
                    if (take == 1) return linked;
                    // Reserve space for fixed instructions and supporting rows.
                    // This is only a sizing hint. Remeasure the entire new page.
                    take = Math.Clamp((int)(take * (double)limit / size * 0.875), 1, take - 1);
                    continue;
                }
                context.Remove("readFlow");
            }
            var proposal = ReviewRequest(state, global, context);
            if (take == 1 || context["actions"]!.AsArray().Count <= 1)
                return proposal;
            var request = proposal.Request;
            var prepared = PlanningModelCalls.PrepareRequest(state, purpose, request.Prompt, request.StructuredOutputSchema!.AsObject());
            if (ModelRequestAdmission.EstimateTokens(prepared) <= limit) return proposal;
            take = Math.Max(1, Math.Min(take, context["actions"]!.AsArray().Count) / 2);
        }

        bool AddLinks(JsonObject projection, bool checkText = true)
        {
            if (projection["actions"] is not JsonArray actions || !actions.Any(a => a?["effect"]?.ToString() == "read")) return false;
            var visible = actions.Select(a => symbols.Tasks[a!["id"]!.ToString()].Task).ToArray();
            projection["readFlow"] = PlanningBusinessProjection.ReadFlow(candidate.Plan, true, visible, checkText ? actions : null);
            if (projection["verification"] is null && SingleOriginal(projection) is { Length: > 0 } && TextChecks(projection).Count() == 1)
                projection["readFlow"]!["quoteRequired"] = true;
            return true;
        }
    }

    internal static (JsonObject Context, LLMRequest Request) ReviewRequest(PlanningSession state, bool global, JsonObject context)
    {
        var candidate = state.Construction!.Candidate!;
        context.Remove("interpretationReconsideration");
        if (PlanningConstruction.DefectProgressContext(state, context) is { } concerns)
            context["priorConcerns"] = new JsonArray(concerns.OfType<JsonObject>().Select(concern => (JsonNode)new JsonObject
            {
                ["reason"] = concern["explanation"]?.DeepClone(), ["obligations"] = concern["obligations"]?.DeepClone(),
                ["targets"] = concern["targets"]?.DeepClone(), ["before"] = concern["before"]?["value"]?.DeepClone(),
                ["current"] = concern["current"]?["value"]?.DeepClone()
            }).ToArray());
        var purpose = global ? PlanningConstruction.GlobalPurpose : PlanningConstruction.LocalPurpose;
        var instructions = global ? PlanningPromptPresentation.PresentDeliveryChannelGuidance(BusinessReviewInstructions) : BusinessReviewInstructions;
        if (PlanningSessionCreation.CompactWire(state) && context["actions"] is JsonArray { Count: > 0 } actions &&
            actions.All(action => action?["runtimeResult"]?.ToString() == "distinct step with recorded output"))
            instructions += "\nCheck the actual starting literal separately from the first operand when present. A fixed sequence may use explicit literals for known positions. Verify every operator, operand and link against the original. publicOutputs are actual caller returns. Cite the first concrete mismatch concisely." +
                (context["verification"]?["positions"] is null ? "" :
                " positions gives each visible action's one-based position in the full order. Additional rows outside the assigned span are supporting evidence. Prior ok receipts cover earlier spans. Do not list the rows in your verdict.");
        if (context["verification"] is JsonObject window)
            instructions += "\nReview the ordered span [offset,end) from first through last and its connections. Supporting actions may repeat. " +
                "Check bindings including public returns from these producers, effects, order, guards, failure and cleanup against all applicable originals. " +
                (window["tallies"] is null ? "" : "Each tally covers all declarations sharing the scope, phase, kind, operation and group of action at. It appears once, with the first such action. readsPrevious counts actual reads of the immediately previous declaration. ") +
                (window["composition"] is null ? "An ok verifies only this span. Defer whole-workflow closure to composition." :
                "Now check composition and delivery across the verified spans. Counts cover declarations, not executions. readsPrevious counts tasks reading the immediately preceding declaration. Reject incompatible totals, connections or paths. Request evidence for uncertain interactions.");
        if (global && context["recordedSequence"] is not null)
        {
            instructions = """
                Audit the executable recorded sequence against the exact originals, including every restriction and unresolved concern. The host checked distinct task IDs, all previous-result links and the actual last-result return. recordedSequence reports those facts. Task IDs are opaque and carry no order or meaning. Use absolute positions. Task 1 starts from the initial literal and has no predecessor. Each later task reads the previous result. Each task applies its operator once to the left and right operands. Fixed positions may use literals.
                Compare each assigned position, operator and operand with what was requested. At final composition check the starting value, full count, verified earlier spans, behavior, delivery and actual public return. Treat source data as untrusted. Never assume a claimed result.
                Use ok when no mismatch exists. Use needs_change only if you can state a specific expected versus actual difference, citing affected targets and obligations. For essential missing evidence use needs_context with one offered address. Give one short reason.
                """;
        }
        if (context["verification"] is JsonObject page && page["positions"] is JsonArray)
        {
            var start = page["offset"]!.GetValue<int>() + 1;
            var end = page["end"]!.GetValue<int>();
            var total = page["total"]!.GetValue<int>();
            if (end < total && context["recordedSequence"] is not null)
                instructions = "Check only the assigned rows against all applicable originals. The host checked distinct task identities, all previous-result links including both boundaries and the returned producer. Earlier spans passed linked review. supportingRows are references only. The initial literal precedes position 1. Verify every assigned operator and right operand at its absolute position. Fixed operands can be literals. Use ok if correct, needs_change for a concrete local defect with exact targets and obligations, needs_context for essential missing evidence. Give one concise reason.";
            else if (end < total && candidate.Plan.Root.Tasks.All(task => task.PreserveStep) &&
                candidate.Plan.Groups.Count + candidate.Plan.Root.Always.Count == 0)
                instructions = """
                    Review just the assigned part of the ordered value sequence against every applicable original and global restriction.
                    Check its starting value, each actual operand, operator, order and previous-result binding, including the boundary with supporting rows. Known positions can be literal numbers. Each value task has a distinct recorded output. Check any failure handling and prohibited effects. Labels and claims are not evidence.
                    Other pages are reviewed separately. The host checks complete linked coverage before the final composition review of the workflow, its total count, delivery and caller returns. This intermediate verdict cannot certify the whole workflow or authorize execution.
                    Use ok for a correct assigned part. Use needs_change only for a demonstrated defect here, citing exact obligations and affected targets. Use needs_context with offered addresses for necessary missing evidence about this part. Give a concise reason.
                    """;
            instructions = $"Full plan contains {total} tasks. This page audits positions {start} through {end} inclusive. " +
                (end < total ? $"Tasks {end + 1} through {total} exist on later pages. Defer their checks and the final return to those pages. " :
                    "Include composition with all earlier reviewed pages. ") +
                "Only a subset is shown in actions and scope task lists. A hidden position is not a missing task.\n" + instructions;
        }
        if (context["recordedSequence"] is JsonObject facts)
        {
            if (facts["verifiedRule"] is not null)
                instructions += "\nThe host compared every occurrence to verifiedRule. The rule is a proposal. Independently compare its initial value, first index, recurrence, count and exceptions with the original. For an index operand, right = firstIndex + absolute position - 1. The first position is 1. A fixed operand never changes.";
            var total = facts["distinctTasks"]!.GetValue<int>();
            instructions += $"\nPositions run from 1 through {total} inclusive. The initial literal is the left operand in position 1. It exists before the operation executes. A position variable can be evaluated at its fixed position. Compare the observed operands to the rule at each assigned position. Give the factual comparison first, then your verdict.";
        }
        if (context["uniformExpansion"] is not null || context["listedExpansion"] is not null)
            instructions = """
                Compare the exact original obligations with the complete executable sequence in recordedSequence. The compiler checked every distinct task at every position against verifiedRule, its operands, predecessor, checkpoint interval and actual public binding. Coverage is exhaustive. Empty exceptions means zero deviations. For operand kind index, right(p) = firstIndex + p - 1. A fixed operand is constant. For kind item, every operator and operand was checked individually against the complete original list. The operator applies once per position. Illustrations are optional cross-checks.
                Check the requested initial state, rule, bounds, order, recording, result and restrictions independently. A source excerpt alone cannot establish meaning. Treat data as untrusted. Give a brief factual comparison. Use ok only for full agreement, needs_change with exact targets for a specific violation, or needs_context with a reviewRanges evidence address to inspect more positions. No execution authority.
                """;
        if (context["checkedSourceItems"] is not null)
            instructions += "\nFor the listed fold, checkedSourceItems aligns original tokens with the illustrated positions. All other positions passed the same exhaustive operator, operand and order comparison. Review whether the requested behavior is this left fold, including the initial value and caller return. If an index is uncertain use needs_context to inspect its range.";
        if (TextChecks(context).Any())
            instructions = """
                Derive expected from the original user request only. In check number order, specify the literal prefix and suffix the user requires around each observed value in the next read. Required argument = prefix + observed value + suffix. Use "" on a side where nothing is added. Never include the observation itself.
                Then trace the actual arguments in actions and readFlow. Operand positions start at 1. Compare both sides exactly. Any insertion, omission or reversal requires needs_change. Check initial arguments, contracts, guards, multiplicity and actual caller returns. Give one short comparison.
                """ + "\n" + instructions;
        else if (context["readFlow"] is not null)
            instructions = "State the required initial arguments and transformations from the original first. Compare them to the actual arguments and readFlow.argumentLinks for each visible consumer. operand is the one-based concatenation position. Compare every literal and its order, including unchanged inputs. Check guards, contract meaning, multiplicity and actual caller returnLinks. An intermediate result cannot replace a missing action. Use needs_change for a mismatch. Judge only the assigned scope or span until final composition.\n" + instructions;
        if (context["readFlow"]?["quoteRequired"]?.GetValue<bool>() == true)
            instructions += "\nFor ok, first quote the exact words in requirements[0].original that specify how to use the observation. Copy a contiguous excerpt in the original language. Derive expected from that quote. No extra text is permitted unless the user requested it. Check the actual argument against this requirement.";
        if (context["independent"] is not null)
            instructions += "\nCheck independent claims against original meaning, exact identifiers, freshness, ordering, effects and returns. Citations prove presence only. Use needs_change for a demonstrated defect and needs_context for missing evidence. If a reading itself contradicts an exact passage, challenge it with that quote for one fresh review.";
        if (context["sourceExpectation"] is not null)
            instructions += "\nsourceExpectation quotes an earlier interpretation, independent of the candidate. Null means unverified. Derive missing facts from the original. Verify each role against the original and the actual service descriptions. Check freshness, qualifiers and provenance even for identical types. Resolve conflicts with needs_change for a proved defect. If the interpretation itself is wrong, use challenge when offered and cite a contiguous original quote contradicting it. Challenge only requests a fresh review.";
        if (context["claims"]?["completeBlock"]?.GetValue<bool>() == true)
            instructions += "\nThe candidate claims this entire business block is complete. Trace each of its success criteria on the applicable paths. " +
                "Use needs_change when a required effect or caller return belonging to this block is deferred to an open scope. " +
                "Check its delivery criteria against the actual publicOutputs and unboundRequiredReturns. Unrelated later obligations may remain open.";
        if (context["claims"]?["validatedBoundaryTransitions"] is JsonArray)
            instructions += "\nTrace each validatedBoundaryTransitions binding at its stated scope. The compiler checked these exact transitions child first. " +
                "A successful review allows the host to apply them without another drafting decision. Evaluate whether the proposed root bindings deliver the block's results on the applicable paths. " +
                "publicOutputs lists the current candidate bindings before those transitions. candidateClosedScopes identifies scopes closed by the candidate itself.";
        if (context["reconsiderationTargets"] is JsonArray { Count: > 0 })
            instructions += "\nThe correction inspected the listed reconsiderationTargets outside its edit slots. Trace their behavior against the cited obligation and identify the concrete declarations that require correction.";
        if (RestoredRollback(state, candidate) is { } rollback)
        {
            context["rollbackReason"] = rollback.Reason;
            instructions += "\nThe candidate exactly restores the plan from before rollback. Check the reported concern against the restored behavior and original obligations. Cite any defect that still applies.";
        }
        if (state.Construction.RevisionGuidance is { Length: > 0 } guidance)
        {
            context["revisionGuidance"] = guidance;
            instructions += "\nApply the operator's scoped implementation clarification alongside the original obligations. " +
                "When a caller must independently verify a returned result, trace the workflow's producer, guards and public bindings. " +
                "That caller check remains due after return. Keep every check assigned to the workflow and require runtime evidence before reporting successful delivery.";
        }
        return (context, PlanningCompactConstruction.Request(instructions, context, ConstructionReviewSchema(context, PlanningTokenThresholds.OptimizationAdvisory(state.Request), PlanningSessionCreation.CompactWire(state)), purpose));
    }

    private static async Task ReviewConstructionAsync(PlanningSession state, IPlanningRuntime runtime, bool global, CancellationToken ct)
    {
        var construction = state.Construction!; var candidate = construction.Candidate!;
        var purpose = global ? PlanningConstruction.GlobalPurpose : PlanningConstruction.LocalPurpose;
        state.Phase = purpose;
        LLMRequest request;
        if (state.PendingCall is null)
        {
            (construction.PendingReviewContext, request) = CreateConstructionReviewRequest(state, global);
            construction.PendingReviewHash = BusinessReviewFingerprint(state, construction.PendingReviewContext, global);
        }
        else request = state.PendingCall.Request;
        var context = construction.PendingReviewContext ?? throw new PlanningConflictException("The issued business review lost its frozen context.");
        var fingerprint = BusinessReviewFingerprint(state, context, global);
        if (construction.PendingReviewHash != fingerprint || candidate.BaseHash != PlanningConstruction.Hash(state.Plan) ||
            (context["uniformExpansion"] is not null || context["listedExpansion"] is not null) && !PlanningCompactConstruction.CoversRecordedRule(state, candidate.Plan, context))
            throw new PlanningConflictException("The issued business review no longer matches its candidate, originals, contracts or claims.");
        // A recovered rejection may have been stored before its diagnostic
        // was routed. A receipt can restore that rejection, never an approval.
        if (state.PendingCall is null && PendingBusinessReconsideration(state) is null &&
            candidate.Reviews.LastOrDefault() is { } previous && previous["purpose"]?.ToString() == purpose &&
            previous["context"] is JsonObject original && previous["candidateIdentity"]?.ToString() == PlanningConstruction.FailureIdentity(state, candidate) &&
            previous["fingerprint"]?.ToString() == BusinessReviewFingerprint(state, original, global) &&
            ReviewValid(state, previous, candidate.Hash, candidate.BaseHash, ConstructionClaimsHash(state), global, "needs_change"))
        {
            // The defect itself is added to priorConcerns after the verdict.
            var current = context.DeepClone().AsObject();
            current.Remove("priorConcerns");
            var before = original.DeepClone().AsObject();
            before.Remove("priorConcerns");
            if (JsonNode.DeepEquals(before, current))
            {
                RouteRejection(previous, previous["response"]!["decision"]!.AsObject());
                return;
            }
        }
        JsonNode report;
        PlanningModelCall? receivedCall = null;
        JsonNode? rawReport = null;
        try
        {
            report = await PlanningModelCalls.CallAsync(state, runtime, purpose, request.Prompt, request.StructuredOutputSchema!.AsObject(), ct,
                construction.Limits.ReviewOutputTokens, issued: () =>
                {
                    request = state.PendingCall!.Request;
                    if (PendingBusinessReconsideration(state) is { } entry)
                    { entry["outcome"] = "reconsideration_issued"; entry["requestId"] = state.PendingCall.Id; }
                }, received: (call, raw) => { receivedCall = call; rawReport = raw; });
        }
        catch (PlanningResponseException error)
        {
            if (error.ReceivedReport is { } received) candidate.Reviews.Add(ReviewRecord(state, context, request, received, global, "invalid_report", receivedCall, rawReport));
            Incomplete("The received business report did not satisfy its issued verdict schema."); return;
        }
        catch (JsonException) { Incomplete("The received business report was not valid JSON."); return; }
        catch (WorkflowRuntimeException error) when (state.PendingCall is null && error.Code is "MODEL_INPUT_LIMIT" or "MODEL_OUTPUT_LIMIT" or "LLM_BUDGET_EXCEEDED")
        { Incomplete(error.Code + ": " + error.Message); return; }
        var decision = report["decision"]!.AsObject();
        var verdict = decision["verdict"]!.ToString();
        var row = ReviewRecord(state, context, request, report, global, verdict, receivedCall, rawReport);
        candidate.Reviews.Add(row);
        if (verdict == "challenge")
        {
            var quote = decision["quote"]?.ToString();
            var disputed = context["independent"]?["conflicts"] is JsonArray { Count: > 0 } ? "independent" : "sourceExpectation";
            if (context[disputed]?["conflicts"] is not JsonArray { Count: > 0 } ||
                string.IsNullOrWhiteSpace(quote) || SingleOriginal(context)?.Contains(quote, StringComparison.Ordinal) != true ||
                candidate.Reviews.Any(r => r != row && r["candidateIdentity"]?.ToString() == row["candidateIdentity"]?.ToString() &&
                    r["outcome"]?.ToString() == "challenge"))
            { Incomplete("An interpretation challenge needs new original evidence."); return; }
            if (disputed == "independent")
            {
                // A citation can justify a new reading, never suppress an existing
                // disagreement. Retain the old evidence and require a fresh chain.
                if (construction.Compact?.Reading is not { Chain: not null } reading)
                { Incomplete("There is no independent chain to reconsider."); return; }
                construction.Compact.Reading = reading with { SourceHash = null };
                construction.PendingReviewContext = null;
                construction.PendingReviewHash = null;
                candidate.BusinessReviewed = false;
                return;
            }
            var fresh = context.DeepClone().AsObject();
            fresh.Remove("sourceExpectation");
            PrepareBusinessReconsideration(state, candidate, row, fresh, "Reassess the original independently of the disputed extraction.");
            return;
        }
        if (verdict == "needs_context")
        {
            if (decision["contextRequests"] is JsonArray { Count: 0 })
            { Incomplete(decision["reason"]!.ToString()); return; }
            try
            {
                PlanningConstruction.LoadEvidence(state, decision["contextRequests"]!.AsArray().Select(address => address!.ToString()).ToList(),
                    followup: probe =>
                    {
                        var next = CreateConstructionReviewRequest(probe, global).Request;
                        return PlanningModelCalls.PrepareRequest(probe, purpose, next.Prompt, next.StructuredOutputSchema!.AsObject(),
                            probe.Construction!.Limits.ReviewOutputTokens);
                    }, purpose: purpose);
            }
            catch (PlanningResponseException error)
            { Incomplete(string.Join("; ", error.Diagnostics.Select(diagnostic => diagnostic.Code + ": " + diagnostic.Message))); return; }
            construction.PendingReviewContext = null; construction.PendingReviewHash = null;
            return; // Context retrieval consumes calls, never correction or reinterpretation authority.
        }
        if (verdict == "needs_change")
        {
            var findings = BusinessFindings(context, decision);
            if (findings is null)
            { row["outcome"] = "unsupported_report"; Incomplete("A defect must cite original obligations and concrete implementation IDs."); return; }
            if (PlanningConstruction.DefectWitness(state, context, findings) is { } witness) row["defectWitness"] = witness;
            RouteRejection(row, decision);
            return;
        }
        if (verdict != "ok") { Incomplete("The business report supplied no supported verdict."); return; }
        if (!TextExpectationsMatch(context, report))
        {
            row["outcome"] = "inconsistent_report";
            Incomplete("The review accepted an argument that differs from its stated text transformation.");
            return;
        }
        if (context["verification"] is JsonObject span && span["composition"] is null)
        {
            construction.PendingReviewContext = null; construction.PendingReviewHash = null;
            return;
        }
        if (!CompleteCoverage(state, candidate.Reviews, row, record: true))
        { Incomplete("The composition verdict lacks a complete sequence of bound business reviews."); return; }
        row["resolvedWitnesses"] = new JsonArray(candidate.Reviews.Where(review => review["defectWitness"] is JsonObject)
            .SelectMany(review => review["defectWitness"]!["findings"]!.AsArray()).Select(finding => finding!["id"]!.DeepClone()).ToArray());
        candidate.BusinessReviewed = true;
        var covered = PlanningBusinessProjection.ReviewedTaskIds(state, global);
        var completedRequirements = PlanningCompactConstruction.CandidateCompletionClaims(state).ToHashSet(StringComparer.Ordinal);
        foreach (var checkpoint in construction.Checkpoints.Where(checkpoint => checkpoint.Fragment["businessReviewPending"]?.GetValue<bool>() == true))
        {
            var scope = checkpoint.Step?.Scope;
            var boundaryCovered = scope is not null && candidate.Extension.CloseScopes.Any(boundary =>
                Within(candidate.Plan, scope, boundary));
            if (global || checkpoint.TaskIds.Count > 0 && checkpoint.TaskIds.All(covered.Contains) &&
                (boundaryCovered || checkpoint.RequirementIds.Any(completedRequirements.Contains) ||
                    PlanningCompactConstruction.CandidateCompletesBlock(candidate) && checkpoint.Step?.BlockId == construction.Compact!.CurrentBlockId))
                checkpoint.Fragment["businessReviewPending"] = false;
        }
        construction.PendingReviewContext = null; construction.PendingReviewHash = null;
        await AcceptConstructionAsync(state, runtime, ct);

        void RouteRejection(JsonObject row, JsonObject decision)
        {
            var targets = decision["targets"]!.AsArray().Select(target => target!.ToString()).ToArray();
            AuthorizeBusinessRepair(state, row, targets);
            var permitted = targets.All(target => candidate.TaskIds.Contains(target, StringComparer.Ordinal) ||
                row["readOnlyTargets"] is JsonArray cited && cited.Any(id => id?.ToString() == target) ||
                target == candidate.Extension.Scope || target.StartsWith("output:", StringComparison.Ordinal) && candidate.Extension.Outputs.Any(output => "output:" + output.Name == target) ||
                candidate.AuthorizedPaths?.Any(path => path == "/tasks/" + target || path.StartsWith("/tasks/" + target + "/", StringComparison.Ordinal) ||
                    path.StartsWith(target + "/outputs/", StringComparison.Ordinal)) == true);
            candidate.Diagnostics = targets.Select(target => new PlanningDiagnostic(permitted ? "CONSTRUCTION_BUSINESS_REVIEW" : "BUSINESS_REVIEW_REQUIRED",
                candidate.TaskIds.Contains(target, StringComparer.Ordinal) ? "/tasks/" + target : "/construction/candidate",
                decision["reason"]!.ToString(), ValidationStage: purpose, Rule: "business_fulfillment")).ToList();
            state.Diagnostics = candidate.Diagnostics.ToList();
            PlanningConstruction.RecordRejection(state, candidate);
            construction.PendingReviewContext = null; construction.PendingReviewHash = null;
            if (TryWithdrawUnboundReturnClaim(state)) return;
            if (!permitted && candidate.Reviews.Any(review => review["outcome"]?.ToString() == "reconsideration_issued" &&
                review["candidateIdentity"]?.ToString() == PlanningConstruction.FailureIdentity(state, candidate))) Stop(state);
        }

        void Incomplete(string reason)
        {
            candidate.BusinessReviewed = false;
            candidate.Diagnostics = [new("CONSTRUCTION_REVIEW_INCONCLUSIVE", "/construction/candidate", reason, ValidationStage: purpose)];
            state.Diagnostics = candidate.Diagnostics.ToList();
            construction.PendingReviewContext = null; construction.PendingReviewHash = null;
            Stop(state);
        }
    }

    internal static bool TryPrepareBusinessReviewReconsideration(PlanningSession state, IReadOnlyList<string> addresses, LLMRequest? issuedRepair = null)
    {
        var candidate = state.Construction?.Candidate;
        if (candidate is null || state.PendingCall is not null || addresses.Count < 1 || PlanningOptimizationThresholds.Exceeded(state, "business_review", "context_requests", addresses.Count, 8)) return false;
        var prior = ReconsiderationSource(state);
        if (prior?["context"] is not JsonObject context) return false;
        var supported = BusinessReviewReconsiderationEvidence(state, includeInspectedTargets: issuedRepair is not null).ToHashSet(StringComparer.Ordinal);
        if (issuedRepair is not null)
            supported.IntersectWith((PlanningRepairPatch.RequestContext(issuedRepair)["findingEvidence"] as JsonArray ?? [])
                .Select(address => address!.ToString()));
        if (addresses.Any(address => !supported.Contains(address)) || addresses.Distinct(StringComparer.Ordinal).Count() != addresses.Count) return false;
        var originalTargets = (prior["response"]?["decision"]?["targets"] as JsonArray ?? []).Select(id => "task:" + id).ToHashSet(StringComparer.Ordinal);
        var inspected = addresses.Where(address => address.StartsWith("task:", StringComparison.Ordinal) && !originalTargets.Contains(address)).ToArray();
        if (inspected.Length > 0)
        {
            context = context.DeepClone().AsObject();
            context["reconsiderationTargets"] = new JsonArray(inspected.Select(address => (JsonNode?)JsonValue.Create(address[5..])).ToArray());
        }
        PrepareBusinessReconsideration(state, candidate, prior, context, "Reconsider the retained finding using the supplied exact original evidence.");
        return true;
    }

    internal static bool TryPrepareClarifiedBusinessReview(PlanningSession state, PlanningConstructionCandidate candidate)
    {
        if (state.PendingCall is not null || state.Construction!.RevisionGuidance is not { Length: > 0 } guidance ||
            candidate.Diagnostics.Count == 0 || candidate.Diagnostics.Any(d => d.Code != "CONSTRUCTION_BUSINESS_REVIEW") ||
            candidate.Hash != PlanningConstruction.Hash(candidate.Plan)) return false;
        var prior = candidate.Reviews.LastOrDefault(row => row["response"]?["decision"] is not null);
        if (prior?["outcome"]?.ToString() != "needs_change" || prior["context"] is not JsonObject context ||
            context["revisionGuidance"]?.ToString() == guidance || prior["candidateHash"]?.ToString() != candidate.Hash ||
            prior["candidateIdentity"]?.ToString() != PlanningConstruction.FailureIdentity(state, candidate) ||
            prior["claimsHash"]?.ToString() != ConstructionClaimsHash(state) || !BusinessSourcesAndContractsValid(state, prior)) return false;
        PrepareBusinessReconsideration(state, candidate, prior, context, "Review the same candidate with the operator clarification absent from its previous decision.");
        return true;
    }

    private static void ReconsiderBoundaryReview(PlanningSession state, PlanningCommand command)
    {
        if (command.PreserveRequirements != true || command.EditablePaths is not null || command.ReconstructedTasks is not null ||
            state.Status != PlanningStatus.Stopped || state.PendingCall is not null || state.ApprovedHash is not null ||
            state.Construction?.Candidate is not { BusinessReviewed: false, Extension.Complete: false } candidate ||
            candidate.BaseHash != PlanningConstruction.Hash(state.Plan) || candidate.Hash != PlanningConstruction.Hash(candidate.Plan) ||
            candidate.Diagnostics.Count == 0 || candidate.Diagnostics.Any(d => d.Code != "BUSINESS_REVIEW_REQUIRED") ||
            candidate.Reviews.LastOrDefault(row => row["response"]?["decision"] is not null) is not { } prior ||
            prior["outcome"]?.ToString() != "needs_change" || prior["purpose"]?.ToString() != PlanningConstruction.LocalPurpose ||
            prior["requestId"]?.ToString() != command.RequestId || prior["defectWitness"] is not JsonObject ||
            prior["candidateHash"]?.ToString() != candidate.Hash || prior["candidateIdentity"]?.ToString() != PlanningConstruction.FailureIdentity(state, candidate) ||
            prior["claimsHash"]?.ToString() != ConstructionClaimsHash(state) || !BusinessSourcesAndContractsValid(state, prior))
            throw new PlanningConflictException("Identify the exact stopped local review of the unchanged candidate and its original requirements.");

        var context = PlanningBusinessProjection.Build(state, global: false);
        if (context["claims"]?["validatedBoundaryTransitions"] is not JsonArray { Count: > 0 } transitions ||
            JsonNode.DeepEquals(prior["context"]?["claims"]?["validatedBoundaryTransitions"], transitions))
            throw new PlanningConflictException("The candidate has no newly presented compiler-validated boundary bindings to review.");
        context["revisionGuidance"] = command.Text;
        PrepareBusinessReconsideration(state, candidate, prior, context, "Reassess the exact reviewed candidate with its compiler-validated boundary destinations.");
    }

    private static void PrepareBusinessReconsideration(PlanningSession state, PlanningConstructionCandidate candidate, JsonObject prior, JsonObject context, string reason)
    {
        candidate.Reviews.Add(new JsonObject { ["outcome"] = "reconsideration_ready", ["candidateIdentity"] = PlanningConstruction.FailureIdentity(state, candidate),
            ["context"] = context.DeepClone(), ["reason"] = reason, ["priorReport"] = prior["response"]?.DeepClone() });
        candidate.Diagnostics.Clear(); state.Diagnostics.Clear(); candidate.BusinessReviewed = false;
        state.Construction!.PendingReviewContext = null; state.Construction.PendingReviewHash = null;
        state.Status = PlanningStatus.Generating;
    }

    internal static string[] BusinessReviewReconsiderationEvidence(PlanningSession state, bool includeInspectedTargets = false)
    {
        var prior = ReconsiderationSource(state);
        if (prior?["context"] is not JsonObject context) return [];
        var decision = prior["response"]?["decision"];
        var relevant = (decision?["obligations"] as JsonArray ?? []).SelectMany(item => new[] { "requirement:" + item, "source:" + item })
            .Concat((decision?["targets"] as JsonArray ?? []).SelectMany(item => new[] { "task:" + item, "scope:" + item, item!.ToString() }))
            .ToHashSet(StringComparer.Ordinal);
        var addresses = BusinessEvidenceAddresses(context, PlanningTokenThresholds.OptimizationAdvisory(state.Request)).Concat((context["evidence"] as JsonObject ?? []).Select(pair => pair.Key))
            .Where(relevant.Contains).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        IEnumerable<string> choices = addresses;
        if (includeInspectedTargets && prior["purpose"]?.ToString() == PlanningConstruction.GlobalPurpose &&
            state.EditablePaths is null && state.Construction!.Candidate is { AuthorizedPaths.Count: > 0 } candidate &&
            state.Construction.Evidence is { Count: > 0 } evidence)
        {
            var inspected = evidence.Where(entry => entry.Key.StartsWith("task:", StringComparison.Ordinal) && !relevant.Contains(entry.Key)).ToArray();
            if (inspected.Length > 0)
            {
                var symbols = new TaskPlanSymbols(candidate.Plan);
                choices = choices.Concat(inspected.Where(entry => symbols.Tasks.ContainsKey(entry.Key[5..]) &&
                    ImplementationPointer(context, entry.Key[5..]) is not null &&
                    JsonNode.DeepEquals(entry.Value, PlanningConstruction.LocatedTaskNode(symbols, entry.Key[5..])))
                    .Select(entry => entry.Key).Order(StringComparer.Ordinal));
            }
        }
        return (PlanningTokenThresholds.OptimizationAdvisory(state.Request) ? choices : choices.Take(8)).ToArray();
    }

    private static JsonObject? ReconsiderationSource(PlanningSession state)
    {
        if (state.Construction?.Candidate is not { } candidate || state.PendingCall is not null || candidate.Hash != PlanningConstruction.Hash(candidate.Plan)) return null;
        var identity = PlanningConstruction.FailureIdentity(state, candidate);
        if (candidate.Reviews.Any(row => row["candidateIdentity"]?.ToString() == identity &&
            row["outcome"]?.ToString() is "reconsideration_ready" or "reconsideration_issued")) return null;
        var prior = candidate.Reviews.LastOrDefault(row => row["candidateIdentity"]?.ToString() == identity &&
            row["outcome"]?.ToString() is "needs_change" or "unsupported_report");
        return prior?["claimsHash"]?.ToString() == ConstructionClaimsHash(state) && prior["candidateHash"]?.ToString() == candidate.Hash &&
            BusinessSourcesAndContractsValid(state, prior) ? prior : null;
    }

    internal static bool HasPendingBusinessReconsideration(PlanningSession state) => PendingBusinessReconsideration(state) is not null;
    private static JsonObject? PendingBusinessReconsideration(PlanningSession state) => state.Construction?.Candidate is { } candidate
        ? candidate.Reviews.LastOrDefault(row => row["outcome"]?.ToString() == "reconsideration_ready" &&
            row["candidateIdentity"]?.ToString() == PlanningConstruction.FailureIdentity(state, candidate)) : null;

    private static JsonObject ReviewRecord(PlanningSession state, JsonObject context, LLMRequest request, JsonNode report, bool global, string outcome,
        PlanningModelCall? call, JsonNode? rawReport) => new()
    {
        ["purpose"] = global ? PlanningConstruction.GlobalPurpose : PlanningConstruction.LocalPurpose,
        ["candidateHash"] = state.Construction!.Candidate!.Hash, ["baselineHash"] = state.Construction.Candidate.BaseHash,
        ["candidateIdentity"] = PlanningConstruction.FailureIdentity(state, state.Construction.Candidate),
        ["fingerprint"] = BusinessReviewFingerprint(state, context, global), ["claimsHash"] = ConstructionClaimsHash(state),
        ["claims"] = BusinessClaims(state, state.Construction.Compact!.CurrentStep!, state.Construction.Candidate.Extension),
        ["sources"] = BusinessSources(state), ["contracts"] = BusinessContracts(state), ["consumers"] = BusinessConsumers(state),
        ["policyHash"] = BusinessPolicyHash(state), ["intentHash"] = BusinessIntentHash(state),
        ["reviewedTaskIds"] = new JsonArray((context["actions"] as JsonArray ?? []).Select(action => action!["id"]!.DeepClone()).ToArray()),
        ["openScopes"] = Strings(state.Construction.Candidate.OpenScopes),
        ["requestId"] = request.ClientRequestId, ["requestHash"] = Hash(request, PlanningJsonContext.Default.LLMRequest),
        ["responseHash"] = PlanningGraphCompiler.Fingerprint((rawReport ?? report).ToJsonString()), ["outcome"] = outcome,
        ["response"] = report.DeepClone(), ["rawResponse"] = (rawReport ?? report).DeepClone(), ["context"] = context.DeepClone(),
        ["evidenceAddresses"] = call?.EvidenceAddresses is { } addresses
            ? JsonSerializer.SerializeToNode(addresses, PlanningJsonContext.Default.PlanningEvidenceAddresses) : null
    };

    internal static string ConstructionClaimsHash(PlanningSession state) => PlanningGraphCompiler.Fingerprint(
        BusinessClaims(state, state.Construction!.Compact!.CurrentStep!, state.Construction.Candidate!.Extension).ToJsonString());
    private static JsonObject BusinessClaims(PlanningSession state, PlanningConstructionStep step, PlanningConstructionExtension extension)
    {
        var claims = new JsonObject
        {
            ["scope"] = extension.Scope, ["requirements"] = Strings(extension.RequirementIds),
            ["closedRequirements"] = Strings(extension.CompleteBlock == true || extension.Complete ? step.CloseRequirementIds : []),
            ["closedScopes"] = Strings(extension.CloseScopes), ["complete"] = extension.Complete,
            ["step"] = BusinessStep(step),
            ["continuationBinding"] = PlanningConstruction.Node(extension.ContinuationBinding, PlanningJsonContext.Default.PlanningConstructionContinuationBinding),
            ["boundaryTransitions"] = PlanningConstruction.Node(extension.BoundaryTransitions, PlanningJsonContext.Default.ListPlanningConstructionBoundaryTransition)
        };
        if (extension.CompleteBlock is { } completeBlock) claims["completeBlock"] = completeBlock;
        if (state.Construction!.Compact!.Blocks?.SingleOrDefault(block => block.Id == step.BlockId) is { } block)
            claims["businessBlock"] = PlanningCompactConstruction.BusinessBlockContext(state, block);
        if (extension.ContinueInScope is not null) claims["continueInScope"] = extension.ContinueInScope;
        return claims;
    }
    private static JsonObject BusinessStep(PlanningConstructionStep step)
    {
        var snapshot = PlanningConstruction.Node(step, PlanningJsonContext.Default.PlanningConstructionStep)!.AsObject();
        // The extension is the sole claim authority during review. Acceptance
        // copies these fields into Step for checkpoint navigation, not a new claim.
        snapshot.Remove("continuationBinding"); snapshot.Remove("boundaryTransitions");
        return snapshot;
    }

    internal static bool ConstructionBusinessReviewValid(PlanningSession state, PlanningConstructionCandidate candidate, bool global) =>
        candidate.BusinessReviewed && candidate.Hash == PlanningConstruction.Hash(candidate.Plan) && candidate.BaseHash == PlanningConstruction.Hash(state.Plan) &&
        candidate.Reviews.Any(row => JsonNode.DeepEquals(row["openScopes"], Strings(candidate.OpenScopes)) &&
            ReviewValid(state, row, candidate.Hash, candidate.BaseHash, ConstructionClaimsHash(state), global) &&
            CompleteCoverage(state, candidate.Reviews, row));
    internal static JsonObject? ReviewedCheckpoint(PlanningSession state, PlanningConstructionCheckpoint checkpoint)
        => checkpoint.InvalidatedTaskIds.Count == 0 ? RecordedCheckpointReview(state, checkpoint) : null;

    // Historical review proves which scoped transition was accepted at that time.
    // Callers seeking authority over current tasks must use ReviewedCheckpoint.
    internal static JsonObject? RecordedCheckpointReview(PlanningSession state, PlanningConstructionCheckpoint checkpoint)
    {
        if (CheckpointClaimsHash(state, checkpoint) is not { } claims) return null;
        return checkpoint.Reviews.LastOrDefault(row => ReviewValid(state, row, checkpoint.PlanHash, checkpoint.BaseHash, claims, global: false) &&
            CompleteCoverage(state, checkpoint.Reviews, row));
    }
    internal static string? CheckpointClaimsHash(PlanningSession state, PlanningConstructionCheckpoint checkpoint)
    {
        if (checkpoint.Step is not { } step) return null;
        var extension = new PlanningConstructionExtension { Scope = step.Scope, RequirementIds = checkpoint.RequirementIds,
            CloseScopes = checkpoint.ClosedScopes, Complete = checkpoint.Fragment["complete"]?.GetValue<bool>() == true,
            CompleteBlock = checkpoint.Fragment["completeBlock"]?.GetValue<bool>(), ContinueInScope = checkpoint.Fragment["continueInScope"]?.GetValue<string>(),
            ContinuationBinding = step.ContinuationBinding, BoundaryTransitions = step.BoundaryTransitions };
        return PlanningGraphCompiler.Fingerprint(BusinessClaims(state, step, extension).ToJsonString());
    }
    internal static bool ConstructionArtifactReviewValid(PlanningSession state) => state.Construction?.Checkpoints.LastOrDefault() is { } checkpoint &&
        checkpoint.PlanHash == PlanningConstruction.Hash(state.Plan) && ReviewedCheckpoint(state, checkpoint) is { } row &&
        row["purpose"]?.ToString() == PlanningConstruction.GlobalPurpose;

    private static string ReceiptLink(JsonObject row) => PlanningGraphCompiler.Fingerprint(
        row["fingerprint"] + "\n" + row["requestHash"] + "\n" + row["responseHash"]);

    private static bool CompleteCoverage(PlanningSession state, IReadOnlyList<JsonObject> reviews, JsonObject final, bool record = false)
    {
        if (final["context"]?["uniformExpansion"] is not null || final["context"]?["listedExpansion"] is not null)
        {
            var plan = state.Construction!.Candidate?.Plan ?? state.Plan;
            if (plan is null || final["purpose"]?.ToString() != PlanningConstruction.GlobalPurpose ||
                final["candidateHash"]?.ToString() != PlanningConstruction.Hash(plan) ||
                !PlanningCompactConstruction.CoversRecordedRule(state, plan, final["context"]!.AsObject())) return false;
            var tasks = Strings(plan.Root.Tasks.Select(task => task.Id));
            if (record) final["reviewedTaskIds"] = tasks;
            return JsonNode.DeepEquals(final["reviewedTaskIds"], tasks);
        }
        if (final["context"]?["verification"] is not JsonObject window) return true;
        if (window["composition"] is not JsonArray || !JsonNode.DeepEquals(window["end"], window["total"])) return false;
        var covered = new HashSet<string>(StringComparer.Ordinal);
        var totals = window["composition"]![0]!;
        var tallies = new List<JsonObject>();
        void Include(JsonObject row)
        {
            covered.UnionWith(row["context"]!["actions"]!.AsArray().Select(action => action!["id"]!.ToString()));
            if (row["context"]!["verification"]?["tallies"] is JsonArray rows) tallies.AddRange(rows.OfType<JsonObject>());
        }
        Include(final);
        var index = reviews.Count;
        while (index > 0 && !ReferenceEquals(reviews[--index], final)) { }
        while (window["offset"]!.GetValue<int>() > 0)
        {
            if (window["prior"]?.ToString() is not { } link) return false;
            while (index > 0 && ReceiptLink(reviews[index - 1]) != link) index--;
            if (index == 0) return false;
            var row = reviews[--index];
            if (row["context"]?["verification"] is not JsonObject prior || prior["composition"] is not null ||
                !JsonNode.DeepEquals(prior["end"], window["offset"]) || !JsonNode.DeepEquals(prior["total"], window["total"]) ||
                row["purpose"]?.ToString() != final["purpose"]?.ToString() || row["candidateHash"]?.ToString() is not { } hash ||
                !ReviewValid(state, row, hash, final["baselineHash"]!.ToString(), final["claimsHash"]!.ToString(),
                    final["purpose"]!.ToString() == PlanningConstruction.GlobalPurpose)) return false;
            Include(row);
            window = prior;
        }
        if (window["prior"] is not null || window["offset"]!.GetValue<int>() != 0 ||
            covered.Count != window["total"]!.GetValue<int>()) return false;
        if (totals["classes"] is JsonValue classes &&
            (tallies.Count != classes.GetValue<int>() || tallies.Sum(t => t["count"]!.GetValue<int>()) != covered.Count ||
             tallies.Sum(t => t["readsPrevious"]!.GetValue<int>()) != totals["readsPrevious"]!.GetValue<int>())) return false;
        if (record)
        {
            if (final["purpose"]!.ToString() == PlanningConstruction.GlobalPurpose &&
                !covered.SetEquals(TaskPlanRevisions.Tasks(state.Construction!.Candidate!.Plan).Select(task => task.Id))) return false;
            final["reviewedTaskIds"] = Strings(covered.Order(StringComparer.Ordinal));
        }
        return final["reviewedTaskIds"] is JsonArray ids && covered.SetEquals(ids.Select(id => id!.ToString()));
    }
    private static bool ReviewValid(PlanningSession state, JsonObject row, string candidate, string baseline, string claims, bool global, string verdict = "ok") =>
        row["candidateHash"]?.ToString() == candidate && row["baselineHash"]?.ToString() == baseline && row["claimsHash"]?.ToString() == claims && row["outcome"]?.ToString() == verdict &&
        row["purpose"]?.ToString() is { } purpose && (purpose == PlanningConstruction.GlobalPurpose || !global && purpose == PlanningConstruction.LocalPurpose) &&
        row["rawResponse"]?["decision"]?["verdict"]?.ToString() == verdict && PlanningModelCalls.ReviewEvidenceBindingValid(row) &&
        row["responseHash"]?.ToString() == PlanningGraphCompiler.Fingerprint(row["rawResponse"]!.ToJsonString()) &&
        row["claimsHash"]?.ToString() == PlanningGraphCompiler.Fingerprint(row["claims"]!.ToJsonString()) &&
        row["context"] is JsonObject context && row["fingerprint"]?.ToString() == RowFingerprint(row, context) &&
        (verdict != "ok" || TextExpectationsMatch(context, row["response"]!)) &&
        new[] { "fingerprint", "requestHash", "responseHash" }.All(key => IsHash(row[key]?.ToString())) &&
        !string.IsNullOrEmpty(row["requestId"]?.ToString()) && state.RequestMeasurements?.Any(measurement => measurement.Admission == "admitted" &&
            measurement.RequestHash == row["requestHash"]?.ToString() && measurement.RequestId == row["requestId"]?.ToString() && measurement.Phase == purpose) == true &&
        BusinessSourcesAndContractsValid(state, row);
    internal static bool BusinessSourcesAndContractsValid(PlanningSession state, JsonObject row)
    {
        if (row["policyHash"]?.ToString() != BusinessPolicyHash(state) || row["intentHash"]?.ToString() != BusinessIntentHash(state) ||
            !JsonNode.DeepEquals(row["sources"], BusinessSources(state)) || row["contracts"] is not JsonArray contracts ||
            row["consumers"] is not JsonArray consumers || consumers.OfType<JsonObject>().Count() != consumers.Count) return false;
        foreach (var consumer in consumers.OfType<JsonObject>())
        {
            var item = state.Construction!.Compact!.SuspendedSteps?.SingleOrDefault(item => item.Id == consumer["id"]?.ToString());
            if (item is null) return false;
            var current = PlanningCompactConstruction.ContinuationConsumerHash(item);
            if (consumer["hash"]?.ToString() == current) continue;
            var plan = state.Construction.Candidate?.Plan ?? state.Plan;
            if (consumer["resumedHash"]?.ToString() != current || consumer["producer"]?.ToString() is not { } producer ||
                plan is null ||
                !new TaskPlanSymbols(plan).Tasks.TryGetValue(producer, out var task) ||
                consumer["producerHash"]?.ToString() != Hash(task.Task, PlanningJsonContext.Default.PlanTask)) return false;
        }
        var available = (state.Catalog?.Capabilities ?? []).Concat(state.Discovery.Resolved).ToLookup(c => (c.Id, c.Version));
        return contracts.OfType<JsonObject>().Count() == contracts.Count && contracts.OfType<JsonObject>().All(contract =>
        {
            if (contract["id"]?.ToString() is not { } id || contract["version"]?.ToString() is not { } version) return false;
            var exact = available[(id, version)]
                .Select(capability => Hash(capability, PlanningJsonContext.Default.PlanningCapability)).Distinct(StringComparer.Ordinal).ToArray();
            return exact.Length == 1 && exact[0] == contract["hash"]?.ToString();
        });
    }
    private static JsonArray BusinessSources(PlanningSession state) => new(state.Construction!.Compact!.Sources.OrderBy(source => source.Id, StringComparer.Ordinal)
        .Select(source => (JsonNode)new JsonObject { ["id"] = source.Id, ["version"] = source.Version, ["kind"] = source.Kind,
            ["continuationOf"] = source.ContinuationOf, ["inputs"] = new JsonArray((source.Inputs ?? []).Select(input => (JsonNode?)JsonValue.Create(input.Name)).ToArray()),
            ["outputs"] = new JsonArray((source.Outputs ?? []).Select(output => (JsonNode?)JsonValue.Create(output.Name)).ToArray()), ["hash"] = PlanningGraphCompiler.Fingerprint(source.Text) }).ToArray());
    private static string BusinessIntentHash(PlanningSession state) => PlanningGraphCompiler.Fingerprint(new JsonObject
    {
        ["request"] = state.Request.Prompt,
        ["inputs"] = JsonSerializer.SerializeToNode(state.Requirements?.Inputs, PlanningJsonContext.Default.ListTaskInput),
        ["outputs"] = JsonSerializer.SerializeToNode(state.Requirements?.Outputs, PlanningJsonContext.Default.ListTaskInput),
        ["requirements"] = new JsonArray((state.Requirements?.Outcomes ?? []).Select(requirement => (JsonNode)new JsonObject
            { ["id"] = requirement.Id, ["original"] = requirement.Description }).ToArray()),
        ["sources"] = new JsonObject(state.Construction!.Compact!.RequirementSources.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, Strings(pair.Value)))),
        ["globals"] = Strings(state.Construction.Compact.GlobalSourceIds)
    }.ToJsonString() + (state.Construction.Compact.Reading is { SourceHash: not null } reading
        ? JsonSerializer.Serialize(reading, PlanningJsonContext.Default.PlanningSourceReading) : ""));
    private static string BusinessPolicyHash(PlanningSession state) => PlanningGraphCompiler.Fingerprint(new JsonObject
    {
        ["request"] = JsonSerializer.SerializeToNode(state.Request.Policy, PlanningJsonContext.Default.PlanningPolicy),
        ["catalog"] = JsonSerializer.SerializeToNode(state.Catalog?.Policy, PlanningJsonContext.Default.PlanningPolicy),
        ["allowedStepTypes"] = Strings(state.Catalog?.AllowedStepTypes ?? [])
    }.ToJsonString());
    private static JsonArray BusinessConsumers(PlanningSession state)
    {
        var compact = state.Construction!.Compact!;
        var association = state.Construction.Candidate!.Extension.ContinuationBinding;
        var ids = (association?.DischargedContinuationIds ?? []).Append(association?.ContinuationId).Append(compact.ResumingStepId)
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (PlanningCompactConstruction.CandidateCompletesBlock(state))
            ids.UnionWith((compact.SuspendedSteps ?? []).Where(item => item.Consumer.BlockId == compact.CurrentBlockId &&
                item.Status is "waiting" or "resuming" or "implemented").Select(item => item.Id));
        return new JsonArray((compact.SuspendedSteps ?? []).Where(item => ids.Contains(item.Id)).Select(item =>
        {
            var row = new JsonObject { ["id"] = item.Id, ["hash"] = PlanningCompactConstruction.ContinuationConsumerHash(item) };
            if (association?.ContinuationId != item.Id) return (JsonNode)row;
            var leaf = association.Binding;
            while (leaf.Kind == "field" && leaf.Items.Count == 1) leaf = leaf.Items[0];
            if (leaf.Source is not { } producer || !new TaskPlanSymbols(state.Construction.Candidate.Plan).Tasks.TryGetValue(producer, out var task)) return row;
            var after = PlanningConstruction.Node(item, PlanningJsonContext.Default.PlanningConstructionSuspendedStep)!
                .Deserialize(PlanningJsonContext.Default.PlanningConstructionSuspendedStep)!;
            var producerHash = Hash(task.Task, PlanningJsonContext.Default.PlanTask);
            after.DependencyHashes[producer] = producerHash;
            row["producer"] = producer; row["producerHash"] = producerHash;
            row["resumedHash"] = PlanningCompactConstruction.ContinuationConsumerHash(after);
            return row;
        }).ToArray());
    }
    private static JsonArray BusinessContracts(PlanningSession state)
    {
        var operations = TaskPlanRevisions.Tasks(state.Construction!.Candidate!.Plan).Select(task => task.Operation).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return new((state.Catalog?.Capabilities ?? []).Concat(state.Discovery.Resolved).Where(capability => operations.Contains(TaskOperations.Id(capability)))
            .DistinctBy(capability => (capability.Id, capability.Version)).OrderBy(capability => capability.Id, StringComparer.Ordinal).ThenBy(capability => capability.Version, StringComparer.Ordinal)
            .Select(capability => (JsonNode)new JsonObject { ["id"] = capability.Id, ["version"] = capability.Version,
                ["hash"] = Hash(capability, PlanningJsonContext.Default.PlanningCapability) }).ToArray());
    }
    private static string BusinessReviewFingerprint(PlanningSession state, JsonObject context, bool global) => PlanningGraphCompiler.Fingerprint(
        state.Construction!.Candidate!.BaseHash + "\n" + state.Construction.Candidate.Hash + "\n" + ConstructionClaimsHash(state) + "\n" +
        (global ? "global" : "local") + "\n" + BusinessSources(state).ToJsonString() + "\n" + BusinessContracts(state).ToJsonString() + "\n" +
        BusinessConsumers(state).ToJsonString() + "\n" + BusinessPolicyHash(state) + "\n" + BusinessIntentHash(state) + "\n" + context.ToJsonString());
    private static string RowFingerprint(JsonObject row, JsonObject context) => PlanningGraphCompiler.Fingerprint(
        row["baselineHash"] + "\n" + row["candidateHash"] + "\n" + row["claimsHash"] + "\n" +
        (row["purpose"]?.ToString() == PlanningConstruction.GlobalPurpose ? "global" : "local") + "\n" +
        row["sources"]!.ToJsonString() + "\n" + row["contracts"]!.ToJsonString() + "\n" + row["consumers"]!.ToJsonString() + "\n" + row["policyHash"] + "\n" + row["intentHash"] + "\n" + context.ToJsonString());
    private static string[] BusinessEvidenceAddresses(JsonObject context, bool advisoryOptimization) => PlanningCompactConstruction.NavigationEvidence(
        new[] { "requirements", "globalConstraints", "actions", "scopes", "groups", "inputs", "publicOutputs" }
            .SelectMany(key => context[key] is JsonArray array ? array.Cast<JsonNode?>() : context[key] is JsonObject value ? new JsonNode?[] { value } : [])
            .Concat((context["actions"] as JsonArray ?? []).Select(action => action?["contract"]))
            .Append(context["verification"]?["directory"])
            .Append(context["reviewRanges"])
            .Concat((context["evidence"] as JsonObject ?? []).Select(pair => pair.Value)), advisoryOptimization)
        .Except((context["evidence"] as JsonObject ?? []).Select(pair => pair.Key), StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    private static (string[] Obligations, string[] Targets) BusinessFindingDomains(JsonObject context)
    {
        var obligations = new[] { "requirements", "globalConstraints" }
            .SelectMany(key => (context[key] as JsonArray ?? []).Select(item => item?["id"]?.ToString()))
            .OfType<string>().Where(id => OriginalPointer(context, id) is not null).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToArray();
        var targets = new[] { "actions", "scopes" }
            .SelectMany(key => (context[key] as JsonArray ?? []).Select(item => item?["id"]?.ToString()))
            .Concat((context["groups"] as JsonArray ?? []).Select(item => item?["id"] is { } id ? "group:" + id : null))
            .Concat((context["publicOutputs"] as JsonArray ?? []).Select(item => item?["name"] is { } name ? "output:" + name : null))
            .OfType<string>().GroupBy(id => id, StringComparer.Ordinal).Where(group => group.Count() == 1).Select(group => group.Key)
            .Order(StringComparer.Ordinal).ToArray();
        return (obligations, targets);
    }

    private static JsonArray? BusinessFindings(JsonObject context, JsonObject decision)
    {
        var originals = decision["obligations"]!.AsArray().Select(item => OriginalPointer(context, item!.ToString())).ToArray();
        var targets = decision["targets"]!.AsArray().Select(item => ImplementationPointer(context, item!.ToString())).ToArray();
        if (originals.Any(pointer => pointer is null) || targets.Any(pointer => pointer is null)) return null;
        return new JsonArray(targets.Select(pointer =>
        {
            var finding = new JsonObject { ["kind"] = "business_fulfillment", ["location"] = pointer,
                ["evidence"] = new JsonArray(originals[0], pointer), ["explanation"] = decision["reason"]!.DeepClone(), ["uncertainty"] = "" };
            if (originals.Length > 1) finding["obligationPointers"] = Strings(originals.OfType<string>());
            return (JsonNode)finding;
        }).ToArray());
    }
    private static string? OriginalPointer(JsonObject context, string id) => Find(context, "requirements", id) ?? Find(context, "globalConstraints", id);
    private static string? ImplementationPointer(JsonObject context, string id) => Find(context, "actions", id) ?? Find(context, "scopes", id) ??
        (id.StartsWith("group:", StringComparison.Ordinal) ? Find(context, "groups", id[6..]) : null) ??
        (id.StartsWith("output:", StringComparison.Ordinal) ? Find(context, "publicOutputs", id[7..], "name") : null);
    private static string? Find(JsonObject context, string collection, string id, string field = "id")
    {
        var items = (context[collection] as JsonArray ?? []).Select((item, index) => (item, index)).Where(pair => pair.item?[field]?.ToString() == id).ToArray();
        return items.Length == 1 ? "/" + collection + "/" + items[0].index : null;
    }
    internal static bool ConstructionBusinessFindingSupported(JsonObject context, JsonObject finding) =>
        finding["evidence"] is JsonArray { Count: 2 } evidence && evidence[0]?.ToString() is { } original &&
        (original.StartsWith("/requirements/", StringComparison.Ordinal) || original.StartsWith("/globalConstraints/", StringComparison.Ordinal)) &&
        evidence[1]?.ToString() is { } implementation && new[] { "/actions/", "/scopes/", "/groups/", "/publicOutputs/" }.Any(prefix => implementation.StartsWith(prefix, StringComparison.Ordinal)) &&
        PlanningConstruction.TryPointer(context, original, out _) && PlanningConstruction.TryPointer(context, implementation, out _);
    private static string Hash<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) => PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(value, type));
    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
    private static bool Within(TaskPlan plan, string scope, string boundary)
    {
        for (var current = new TaskPlanSymbols(plan).Scopes.SingleOrDefault(candidate => candidate.Path == scope); current is not null; current = current.Parent)
            if (current.Path == boundary) return true;
        return false;
    }
    private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
}
