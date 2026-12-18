using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    private const int TaskInterfacePageSize = 4;
    private const int TaskInterfaceIndexSize = 16 * TaskInterfacePageSize;

    // Keep room for the final business review throughout construction.
    internal static int RequiredReviewCalls(PlanningSession state)
    {
        if (state.Construction?.Candidate is not { } candidate) return 1;
        if (candidate.Extension.Complete) return candidate.BusinessReviewed ? 0 : 1;
        return HybridWorkflowPlanner.NeedsBusinessReview(state, candidate) && !candidate.BusinessReviewed ? 2 : 1;
    }

    internal static readonly string IterationCapacityGuidance = FormattableString.Invariant(
        $"When offered, foreach.itemLimit accepts 1..{TaskPlanCompiler.MaximumIterationItems}. The default is {new PlanTask().MaxItems}. Use one foreach when the whole input fits the task and host limits. Set itemLimit for every source item, including skipped items. For larger inputs, traverse existing ordered groups.");
    internal const string TransformInputSemantics = "Transforms see only their instruction and bound inputs. Unbound planning context and policy IDs are not runtime facts. Bind needed rules explicitly. Keep full data at its original producer. Project with typed value bindings. An interpretation must fit in one bounded model response. An opaque extraction can call the model for a mapping. With each.input, runtime applies the mapping to every original item. The model returns the mapping, while the mapped data stays local. In one pass over the collection, project related fields and source identities together across transport fragments. Preserve original order and repetitions before selection. Keep judgments compact. Extract required captures directly: missing captures fail before consumers. Extract booleans only if observed. Validate with predicates. For derived strings, extract the components and bind string_operation concat at the consumer. Omit synthetic flags and sentinels.";
    internal const string TransformSemantics = "transform extract preserves observed facts; eligible interpret derives typed data from supplied inputs using the configured runtime LLM, without a utility MCP or separate expression. Operation metadata establishes contracts, not executed producer results. Obtain missing external facts through authorized observations. Neither mode invents external facts or performs external actions.";
        internal const string ReusableGroupSemantics = "group defines isolated inputs and exports. call invokes a closed group. Inline control bodies cannot be called. Verify structural obligations against actual tasks and bindings.";

    private static readonly string[] TaskKinds = ["operation", "value", "transform", "sequence", "conditional", "parallel", "foreach", "call", "close", "group", "choice"];
    internal const string IntentPurpose = "construction_intent", SelectPurpose = "construction_select", ImplementationPurpose = "construction_implementation", DiscoveryPurpose = "construction_discovery";
    private const string ContainerBoundaryGuidance = "Open a container only for needed control, reuse, cleanup or export ownership; append sequential work to an existing appropriate scope.";

    internal static string ImplementationGuidance(PlanningSession state)
    {
        var closure = state.Plan is null && state.Requirements?.Outcomes.Count == 1
            ? "Select closeRequirementIds for obligations this draft can fulfill in full, with outputNames for its public returns. Selecting all remaining obligations lets a finished root draft request global review. For a close step, closeScopes:[] closes requirements, [scope] the boundary. Choose one offered action."
            : "For fulfilled obligations closeScopes:[] closes requirements, [scope] the boundary, else null. Choose one offered action.";
        return $"""
        Finish the current block's expected results. overallProgress lists workflow-wide returns. Check declaredBy against the block's requirementIds. Keep intermediate results as task ports for later blocks. Draft consumers with producers. Reuse accepted groups and exports. Invalidate before reopening.
        Bind caller inputs. Select knownOperations IDs in operationIds for the operation or enclosing control. Retrieve exact fields in drafting. Use kind:null for discovery. Containers own control, cleanup, exports and captures. {ReusableGroupSemantics}
        {ValueSemantics} Prefer known operations, then conditions, ordered loops and verified mappings. Use bounded interpretation for supplied data. Use agent.run only when observations determine the next action. Bind its decision, capabilities, limits and evidence. Resume explicit artifact, verification and publication steps.
        Select related operations, validations, transforms and cleanup together. Bind prerequisites to original evidence. Use outputNames for ready public results. Preserve objectives and literals. Resolve technical choices here. Clarify only missing business facts or authority.
        {closure} Evidence grants no authority.
        """;
    }

    internal static string DiscoveryGuidance(PlanningSession state) => (PlanningDiscoveryFocus.Enabled(state)
        ? "Choose an issued focus for the goal/prerequisite. Justify sources by description. Bind inspected IDs directly. Try alternatives after exploratory failure. " : "") + $"""
        Resolve the current implementation cursor within its selected scope and obligations. Inspect direct and composed effects before claiming absence.
        Choose one action, others null. Bind the anchor, optional closed groupId and only operations this workflow must invoke (inspected IDs on any page). Reuse accepted work, returned acknowledgements and host or operation checks. Include required producers and cleanup. Draft helpers later. closeScopes:[] keeps scopes open, [scope] closes its offered boundary, otherwise null.
        {ContainerBoundaryGuidance} value json_encode serializes supplied runtime values as JSON text without an encoder MCP. extract preserves observations. Eligible interpret derives typed data from inputs with the runtime LLM. External facts and actions require authorized operations. {SelectedExpectationsSemantics}
        The host verifies contracts before drafting. Ground setup, handles and permissions. Bind caller inputs at runtime. Obtain missing data via executable prerequisites. Clarify missing business facts.
        discoveryRequests pages by source/cursor with query:null, operationIds:null. With cursor:null, offered operationIds inspect contracts without binding. The host follows continuations. Read offered earlier descriptions via evidenceRequests. {EvidenceBatchGuidance(state)} Metadata grants no execution authority.
        """ + (CanReportCapabilityGap(state)
            ? "\nIf a required effect is still unavailable, report capabilityGap with its original requirement and the composition you examined."
            : "") + (CanClaimCurrentBlockCompletion(state)
            ? "\nA close binding with closeScopes:[] claims completion of this business block's accepted contributions for ordinary review. It adds no work and closes no workflow scope or original requirement. When accepted contributions fulfill the fixed goal and criteria, select this review claim; do not add a report or helper solely to obtain review. Ordinary review can reject a premature claim."
            : "");

    internal static string DraftGuidance(PlanningSession state) => $"""
        Work backward from the next requested result in the block objective and expectedResults. Draft its consumer together with the selected operations and prerequisites that the current contracts support. Attach field selection and its checks to the consuming task. When incomplete observations must be reported, branch before any assertion that would stop that path. Keep the effect in conditional.body and preserve the observed reason in otherwise. Return each required assessment and reason on every applicable path even when a later gate fails. For a model consumer, bind the declared fields needed for its decision, including relevant observations and completion status. If it takes text, JSON-encode those fields together. Forward echoed inputs and progress events only when needed as evidence. When applying the same field rule to many records, extract the needed fields and eligibility together with each.input, then iterate in order for per-item actions. An interpret inside foreach incurs one model call per item. Add a separate intermediate collection only when a later consumer needs that collection. If an unavailable contract or a response bound prevents finishing, contribute the connected executable prefix with completeBlock:false. Step-specific expectedOutputs are provisional. Selected operationIds belong to this cursor across its continued fragments. Fragments may use subsets. Cover selections across contributions when completeBlock is true, or submit final local results derived from accepted work for review. Preserve required arguments, multiplicity, original constraints and complete observations. Every binding must supply the entity or value its consumer requires. Never invent inputs, permissions or external results.
        Before binding a public result check all original return obligations across blocks. A result commitment on a unique invocation supplies its root binding. For a new agent returning its whole output directly to a declared object result, omit output_schema to inherit that closed public type.
        {RecursiveTaskBudgetGuidance(state)}
        Populate necessary containers with their related work and cleanup. scopeInterface contains existing exports; extension.outputs adds exports, [] preserves them. Close complete children/exports only. When work continues inside a new container, set continueInScope to its symbol path (for example /tasks/<taskId>/body) in the opening fragment. A fragment retained at its parent can then enter an open body it just created with an empty extension and completeBlock:false. Use continueInScope:null when submitting a boundary export or a deferred consumer binding for review. Null finishes only this implementation cursor. completeBlock:true claims that the retained business objective, expected results and success criteria are fulfilled across all accepted contributions; it requires continueInScope:null. Keep completeBlock:false for technical prerequisites, helpers and incomplete business contributions, even when their technical cursor or scope finishes. requirementIds associates work without proving completion. Keep unfinished original obligations open. Reuse accepted producers without repeating their tasks or introducing wrappers merely to mark progress.
        Return one permitted action; other action fields null. Commitments accompany extension only. Evidence-only responses keep requirements, commitments and rollbackReason null. Use the issued action fields. Clarify missing business facts. No outline, JavaScript or YAML.
        """ + (state.Plan?.Root.Outputs.Count > 0
            ? "\nAn accepted public output already returns its bound value when execution finishes. Reuse it across later actions. A changed binding requires scoped revision."
            : "") + (CanReviewAcceptedBlock(state)
            ? "\nWhen accepted work already fulfills this block and its cleanup, request ordinary business review with an empty extension, completeBlock:true and continueInScope:null. Leave scopes open. An unused implementation option requires no extra operation for this claim."
            : "");

    private static string EvidenceBatchGuidance(PlanningSession state) => PlanningTokenThresholds.OptimizationAdvisory(state.Request)
        ? "Request the complete needed set of offered exact addresses; address-count targets only produce host warnings."
        : "Request up to eight offered exact addresses within the issued schema.";

    internal static PlanningCompactConstructionState State(PlanningSession state) => state.Construction!.Compact
        ?? throw new PlanningConflictException("Compact construction has no retained presentation state.");

    internal static void InitializeSources(PlanningSession state)
    {
        var compact = State(state);
        if (compact.Sources.Count == 0) AddPages("request", state.Request.Prompt);
        var retainedPrompt = string.Concat(compact.Sources.Where(s => s.Kind is "page" or "revision_page").Select(s => s.Text));
        if (retainedPrompt != state.Request.Prompt)
        {
            if (!state.Request.Prompt.StartsWith(retainedPrompt, StringComparison.Ordinal))
                throw new PlanningConflictException("The original intent source changed outside an explicit revision.");
            AddPages("revision:" + PlanningGraphCompiler.Fingerprint(retainedPrompt), state.Request.Prompt[retainedPrompt.Length..]);
        }
        var answers = state.AnswerHistory ?? [];
        for (var i = compact.IndexedAnswers; i < answers.Count; i++)
        {
            var batch = answers[i];
            foreach (var answer in batch.Answers)
            {
                var question = batch.Questions.Single(q => q.Id == answer.QuestionId);
                var value = answer.Text ?? question.Alternatives.Single(a => a.Id == answer.AlternativeId).Description;
                AddPages("answer:" + batch.Revision + ":" + answer.QuestionId, question.Question + "\nAnswer: " + value);
            }
        }
        compact.IndexedAnswers = answers.Count;
        void AddPages(string prefix, string text)
        {
            var pages = new List<PlanningConstructionSource> { Page(0, text.Length, null) };
            var limit = PlanningConstructionInputPolicy.EffectiveLimit(state.Request, IntentPurpose);
            for (var index = 0; index < pages.Count; index++)
            {
                var source = pages[index];
                if (PlanningTokenThresholds.OptimizationAdvisory(state.Request) || Measure(source, pages) <= limit) continue;
                var low = 1; var high = source.Text.Length - 1; var best = 0;
                while (low <= high)
                {
                    var candidate = low + (high - low) / 2;
                    var count = candidate;
                    if (count < source.Text.Length && char.IsHighSurrogate(source.Text[count - 1]) && char.IsLowSurrogate(source.Text[count])) count--;
                    if (count > 0 && Measure(Page(Offset(source), count, source.ContinuationOf), pages) <= limit) { best = count; low = candidate + 1; }
                    else high = candidate - 1;
                }
                // If the schema/envelope itself exceeds the guide, further source
                // fragmentation cannot help. Ordinary admission still owns the stop
                // or trusted advisory warning, with the source retained intact.
                if (best == 0) continue;
                var (length, continues) = CoherentSourceLength(source.Text, best);
                var left = Page(Offset(source), length, source.ContinuationOf);
                var right = Page(Offset(source) + length, source.Text.Length - length, continues ? left.Id : null);
                pages[index] = left;
                pages.Insert(index + 1, right);
                if (index + 2 < pages.Count && pages[index + 2].ContinuationOf == source.Id)
                    pages[index + 2].ContinuationOf = right.Id;
                // Directory growth is part of the complete request too. Recheck
                // earlier unissued pages against the actual prospective directory.
                index = -1;
            }
            // Repacking earlier pages can leave small adjacent remainders. They
            // are still unissued: coalesce them using the complete prospective
            // request, instead of turning packing artifacts into model calls.
            for (var index = 0; index + 1 < pages.Count; index++)
            {
                var left = pages[index]; var right = pages[index + 1];
                var merged = Page(Offset(left), left.Text.Length + right.Text.Length, left.ContinuationOf);
                var prospective = pages.ToList();
                prospective[index] = merged; prospective.RemoveAt(index + 1);
                if (Measure(merged, prospective) > limit) continue;
                pages[index] = merged; pages.RemoveAt(index + 1);
                if (index + 1 < pages.Count && pages[index + 1].ContinuationOf == right.Id)
                    pages[index + 1].ContinuationOf = merged.Id;
                index = Math.Max(-1, index - 2);
            }
            compact.Sources.AddRange(pages);

            long Measure(PlanningConstructionSource probe, IEnumerable<PlanningConstructionSource> prospective)
            {
                var request = IntentRequest(state, probe, prospective);
                var prepared = PlanningModelCalls.PrepareRequest(state, IntentPurpose,
                    request.Prompt, request.StructuredOutputSchema!.AsObject());
                // Pages may be issued after the ordinal gains a digit. Size
                // that host-owned field against the captured call allowance.
                var suffix = prepared.ClientRequestId!.IndexOf(':', state.Request.SessionId.Length + 1);
                prepared.ClientRequestId = state.Request.SessionId + ":" + PlanningModelCalls.CallLimit(state).ToString(System.Globalization.CultureInfo.InvariantCulture) +
                    prepared.ClientRequestId[suffix..];
                return ModelRequestAdmission.EstimateTokens(prepared);
            }

            int Offset(PlanningConstructionSource source) => int.Parse(source.Id[(prefix.Length + 1)..], System.Globalization.CultureInfo.InvariantCulture);
            PlanningConstructionSource Page(int start, int length, string? continuation)
            {
                var original = text.Substring(start, length);
                return new() { Id = prefix + ":" + start, Version = PlanningGraphCompiler.Fingerprint(original), Text = original,
                    ContinuationOf = continuation, Kind = prefix.StartsWith("answer:", StringComparison.Ordinal) ? "answer_page" :
                        prefix.StartsWith("revision:", StringComparison.Ordinal) ? "revision_page" : "page" };
            }
        }
    }

    internal static int OriginalPageLength(string text, int start, int maximumCharacters = 1000, int maximumEscapedBytes = 1024)
    {
        if (start > 0 && start < text.Length && char.IsLowSurrogate(text[start]) && char.IsHighSurrogate(text[start - 1]))
            PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "An exact original page cannot start inside a Unicode character.");
        var low = 1; var high = Math.Min(maximumCharacters, text.Length - start); var best = 0;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            var count = middle;
            if (start + count < text.Length && char.IsHighSurrogate(text[start + count - 1]) && char.IsLowSurrogate(text[start + count])) count--;
            // Source text is a JSON string in context, itself a string in the request.
            var encoded = JsonEncodedText.Encode(text.AsSpan(start, count)).ToString();
            var bytes = JsonEncodedText.Encode(encoded).EncodedUtf8Bytes.Length + 12;
            if (bytes <= maximumEscapedBytes) { best = Math.Max(best, count); low = middle + 1; }
            else high = middle - 1;
        }
        if (best == 0 && start < text.Length)
            PlanningConstruction.Fail("CONSTRUCTION_SOURCE_LIMIT", "/sources", "An original source character cannot fit the bounded evidence page.");
        return best;
    }

    internal static JsonObject InterfaceTypeDefinitions(bool diagnostic = false, bool forPrerequisite = false)
    {
        JsonObject OriginalText(int maximum) => diagnostic ? PlanningSchemas.String() : Text(maximum);
        var minimum = PlanningSchemas.Nullable(PlanningSchemas.Integer(0, int.MaxValue));
        minimum["description"] = "Explicit minimum array length from the original source; null when no lower bound is declared. Preserve explicit zero.";
        var maximum = PlanningSchemas.Nullable(PlanningSchemas.Integer(0, int.MaxValue));
        maximum["description"] = "Explicit maximum array length from the original source; null when no upper bound is declared. Zero permits only an empty array.";
        var arrayTypes = forPrerequisite ? PlanningSchemas.ArrayTypeShapes("type", PlanningSchemas.Type("boolean")) :
            [PlanningSchemas.Object(("kind", PlanningSchemas.Enum("array")), ("nullable", PlanningSchemas.Type("boolean")),
                ("items", PlanningSchemas.Ref("type")), ("minItems", minimum), ("maxItems", maximum))];
        var type = new JsonObject { ["anyOf"] = new JsonArray([
            PlanningSchemas.Object(("kind", PlanningSchemas.Enum("string", "number", "integer", "boolean", "any")), ("nullable", PlanningSchemas.Type("boolean"))),
            PlanningSchemas.Object(("kind", PlanningSchemas.Enum("string")), ("nullable", PlanningSchemas.Type("boolean")),
                ("enum", PlanningSchemas.Array(OriginalText(1000), 1, diagnostic ? null : 256))),
            ..arrayTypes,
            PlanningSchemas.Object(("kind", PlanningSchemas.Enum("object")), ("nullable", PlanningSchemas.Type("boolean")),
                ("fields", PlanningSchemas.Array(PlanningSchemas.Ref("input"), 0, diagnostic ? null : 32)))]) };
        var input = PlanningSchemas.Object(("name", OriginalText(96)), ("type", PlanningSchemas.Ref("type")), ("required", PlanningSchemas.Type("boolean")));
        var literal = new JsonObject { ["anyOf"] = new JsonArray(
            PlanningSchemas.Object(("kind", PlanningSchemas.Enum("null"))),
            PlanningSchemas.Object(("kind", PlanningSchemas.Enum("string")), ("text", OriginalText(1000))),
            PlanningSchemas.Object(("kind", PlanningSchemas.Enum("number")), ("number", PlanningSchemas.Type("number"))),
            PlanningSchemas.Object(("kind", PlanningSchemas.Enum("boolean")), ("boolean", PlanningSchemas.Type("boolean"))),
            PlanningSchemas.Object(("kind", PlanningSchemas.Enum("array")), ("items", PlanningSchemas.Array(PlanningSchemas.Ref("literal"), 0, diagnostic ? null : 256))),
            PlanningSchemas.Object(("kind", PlanningSchemas.Enum("object")), ("members", PlanningSchemas.Array(
                PlanningSchemas.Object(("name", OriginalText(96)), ("value", PlanningSchemas.Ref("literal"))), 0, diagnostic ? null : 32)))) };
        var withDefault = input.DeepClone().AsObject();
        withDefault["properties"]!["default"] = PlanningSchemas.Nullable(PlanningSchemas.Ref("literal"));
        withDefault["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("default"));
        var types = type["anyOf"]!.AsArray();
        types[0]!["properties"]!["kind"] = PlanningSchemas.Enum("number", "integer", "boolean", "any");
        types[1]!["properties"]!["enum"] = PlanningSchemas.Nullable(types[1]!["properties"]!["enum"]!.DeepClone().AsObject());
        return new JsonObject { ["type"] = type, ["literal"] = literal, ["output"] = input, ["input"] = withDefault };
    }

    internal static JsonObject ImplementationSchema(PlanningSession state, JsonObject? page = null, ImplementationDirectory? directory = null)
    {
        directory ??= new(state);
        var displayed = page ?? ImplementationContext(state, directory);
        var decision = ImplementationDecision(state, displayed, directory);
        var replacement = decision.ReplacementScope;
        var outputs = decision.Outputs;
        var requirements = decision.Requirements;
        var closingRequirements = decision.ClosingRequirements;
        var scopes = decision.Scopes;
        var hasClosedGroup = !decision.Groups.IsEmpty;
        JsonObject GroupId() => PlanningSchemas.Enum([.. decision.Groups]);
        var completionOnly = decision.CompletionOnly;
        var offersScopeReuse = false;
        var kinds = completionOnly ? ["close"] : TaskKinds.Where(kind => (kind != "call" || hasClosedGroup) && (kind != "operation")).ToArray();
        var step = PlanningSchemas.Object(("scope", replacement is not null ? PlanningSchemas.Enum(replacement)
                : scopes is { Length: > 0 } ? PlanningSchemas.Enum([.. scopes]) : Text(state, 192)),
            ("kind", !completionOnly ? PlanningSchemas.Nullable(PlanningSchemas.Enum(kinds)) : PlanningSchemas.Enum(kinds)),
            ("inputs", PlanningSchemas.Array(PlanningSchemas.Ref("import"), 0, PlanningOptimizationThresholds.Maximum(state, 8))),
            ("groupId", hasClosedGroup ? PlanningSchemas.Nullable(GroupId()) : PlanningSchemas.Type("null")),
            ("dependencyTaskIds", Strings(state, 0, PlanningOptimizationThresholds.Maximum(state, 8))),
            ("closeRequirementIds", closingRequirements.Length == 0 ? EmptyArray() :
                PlanningSchemas.Array(PlanningSchemas.Enum([.. closingRequirements]), 0, PlanningOptimizationThresholds.Maximum(state, 4))));
        if (outputs.Length > 0)
        {
            step["properties"]!["outputNames"] = PlanningSchemas.Array(PlanningSchemas.Enum([.. outputs]), 0, PlanningOptimizationThresholds.Maximum(state, 8));
            step["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("outputNames"));
        }
        {
            var prerequisiteRequirements = requirements.Concat((displayed["requirements"] as JsonArray ?? []).Select(row => row!["id"]!.ToString()))
                .Concat(EvidenceRequirementIds(state, displayed["evidence"] as JsonObject)).Distinct(StringComparer.Ordinal);
            var prerequisites = PrerequisiteAddresses(state, prerequisiteRequirements).ToArray();
            step["properties"]!["prerequisites"] = prerequisites.Length == 0 ? PlanningSchemas.Type("null") :
                PlanningSchemas.Nullable(PlanningSchemas.Array(PlanningSchemas.Object(
                    ("need", Text(state, 256)), ("evidenceAddresses", PlanningSchemas.Array(PlanningSchemas.Enum(prerequisites), 1, PlanningOptimizationThresholds.Maximum(state, 4)))), 0, PlanningOptimizationThresholds.Maximum(state, 4)));
            step["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("prerequisites"));
            // A block may invoke one explicitly selected closed reusable group.
            // Its exact interface remains checked for each call in the fragment.
            var local = step.DeepClone().AsObject();
            local["properties"]!["kind"] = completionOnly ? PlanningSchemas.Enum("close") :
                PlanningSchemas.Nullable(PlanningSchemas.Enum(kinds.Where(kind => kind != "call").ToArray()));
            local["properties"]!["groupId"] = PlanningSchemas.Type("null");
            if (hasClosedGroup && !completionOnly)
            {
                step["properties"]!["kind"] = PlanningSchemas.Enum("call");
                step["properties"]!["groupId"] = GroupId();
                step = new JsonObject { ["anyOf"] = new JsonArray(local, step) };
            }
            else step = local;
        }
        {
            var branches = step["anyOf"] is JsonArray alternatives ? alternatives.OfType<JsonObject>().ToArray() : [step];
            var template = branches[0];
            var choices = new JsonArray();
            var known = decision.Operations.Select(operation => operation.Id).ToArray();
            foreach (var branch in branches)
            {
                if (completionOnly) continue;
                var local = branch.DeepClone().AsObject();
                if (local["properties"]!["kind"]?["enum"] is not JsonArray callKinds || !callKinds.Any(kind => kind?.ToString() == "call"))
                {
                    var localKinds = PlanningSchemas.Enum(kinds.Where(kind => kind is not ("call" or "close")).ToArray());
                    if (known.Length > 0)
                    {
                        // With known contracts on offer, separate deferred discovery
                        // from any decision to bind operations. No IDs can be sent.
                        var deferred = local.DeepClone().AsObject();
                        deferred["properties"]!["kind"] = PlanningSchemas.Type("null");
                        deferred["properties"]!["closeScopes"] = PlanningSchemas.Type("null");
                        deferred["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("closeScopes"));
                        choices.Add((JsonNode)deferred);
                        local["properties"]!["kind"] = localKinds;
                    }
                    else local["properties"]!["kind"] = PlanningSchemas.Nullable(localKinds);
                }
                AddSelectionFields(local, local["properties"]!["kind"]?["enum"] is JsonArray selectedKinds &&
                    selectedKinds.Any(selected => selected?.ToString() == "call") && known.Length > 0
                    ? PlanningSchemas.Array(PlanningSchemas.Enum(known), 0, PlanningOptimizationThresholds.Maximum(state, state.Construction!.Limits.MaxTasksPerDraft)) : EmptyArray(), PlanningSchemas.Type("null"));
                choices.Add((JsonNode)local);
            }
            foreach (var scope in scopes)
            {
                var close = template.DeepClone().AsObject();
                close["properties"]!["scope"] = PlanningSchemas.Enum(scope);
                close["properties"]!["kind"] = PlanningSchemas.Enum("close");
                close["properties"]!["groupId"] = PlanningSchemas.Type("null");
                var target = decision.ClosableScopes.Contains(scope)
                    ? PlanningSchemas.Array(PlanningSchemas.Enum(scope), 0, 1) : EmptyArray();
                AddSelectionFields(close, EmptyArray(), target);
                choices.Add((JsonNode)close);
                if (decision.ReusableScopes.Contains(scope))
                {
                    offersScopeReuse = true;
                    choices.Add((JsonNode)PlanningSchemas.Object(("scope", PlanningSchemas.Enum(scope)), ("kind", PlanningSchemas.Enum("close")),
                        ("closeScopes", PlanningSchemas.Array(PlanningSchemas.Enum(scope), 1, 1)),
                        ("reuseScopeOutputs", new JsonObject { ["type"] = "boolean", ["enum"] = new JsonArray(true) })));
                }
            }
            if (!completionOnly && known.Length > 0)
            {
                var operation = template.DeepClone().AsObject();
                operation["properties"]!["kind"] = PlanningSchemas.Enum(new[] { "operation" }
                    .Concat(kinds.Where(kind => SupportsBusinessFragment(kind) && kind != "call")).ToArray());
                AddSelectionFields(operation, PlanningSchemas.Array(PlanningSchemas.Enum(known), 1, PlanningOptimizationThresholds.Maximum(state, state.Construction!.Limits.MaxTasksPerDraft)), PlanningSchemas.Type("null"));
                choices.Add((JsonNode)operation);
            }
            if (!completionOnly && hasClosedGroup)
            {
                var composedCall = template.DeepClone().AsObject();
                composedCall["properties"]!["kind"] = PlanningSchemas.Enum(kinds.Where(kind => SupportsBusinessFragment(kind) && kind != "call").ToArray());
                composedCall["properties"]!["groupId"] = GroupId();
                AddSelectionFields(composedCall, known.Length == 0 ? EmptyArray()
                    : PlanningSchemas.Array(PlanningSchemas.Enum(known), 0, PlanningOptimizationThresholds.Maximum(state, state.Construction!.Limits.MaxTasksPerDraft)), PlanningSchemas.Type("null"));
                choices.Add((JsonNode)composedCall);
            }
            step = new JsonObject { ["anyOf"] = choices };

            static void AddSelectionFields(JsonObject branch, JsonObject operations, JsonObject closes)
            {
                branch["properties"]!["operationIds"] = operations;
                branch["properties"]!["closeScopes"] = closes;
                branch["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("operationIds"));
                branch["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("closeScopes"));
            }
        }
        var schema = PlanningSchemas.Object(("baseHash", PlanningSchemas.Enum(decision.PlanHash)),
            ("step", requirements is { Length: 0 } || scopes is { Length: 0 } ? PlanningSchemas.Type("null") : PlanningSchemas.Nullable(step)),
            ("evidenceRequests", PlanningSchemas.Nullable(PlanningSchemas.Array(Text(state, 2048), 1, PlanningOptimizationThresholds.Maximum(state, 4)))),
            ("clarifications", PlanningClarifications.RepairChoices(state)));
        if (displayed["completionRequirementIds"] is JsonArray { Count: > 0 } claims)
        {
            schema["properties"]!["completionRequirementIds"] = PlanningSchemas.Nullable(PlanningSchemas.Array(
                PlanningSchemas.Enum(claims.Select(id => id!.ToString()).ToArray()), claims.Count, claims.Count));
            schema["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("completionRequirementIds"));
        }
        if (displayed["reselection"]?["rollbackTaskIds"] is JsonArray { Count: > 0 } targets)
        {
            schema["properties"]!["rollback"] = PlanningSchemas.Nullable(PlanningSchemas.Object(
                ("taskId", PlanningSchemas.Enum(targets.Select(id => id!.ToString()).ToArray())), ("reason", Text(2048))));
            schema["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("rollback"));
        }
        ConstrainSelectionBindings(state, displayed, schema, decision);
        ConstrainSelectionEvidence(state, displayed, schema, directory);
        var result = PlanningSchemas.Compact(schema);
        if (offersScopeReuse) result["description"] = "reuseScopeOutputs preserves accepted leaf exports and keeps the business block open.";
        return result;
    }

    // Selection reuses exact cached contracts, not descriptor-only discoveries.
    // Pages are derived from current identities; no new cursor or cache is retained.
    private static IEnumerable<PlanningCapability> KnownOperationContracts(PlanningSession state) => RetainedContracts(state)
            .GroupBy(capability => TaskOperations.Describe(capability).Id, StringComparer.Ordinal)
            .Select(group => UniqueAllowedContract(state, group)).OfType<PlanningCapability>()
            .OrderBy(capability => TaskOperations.Describe(capability).Id, StringComparer.Ordinal);

    private static List<(string Address, JsonObject Page)> KnownOperationPages(PlanningSession state)
    {
        var rows = KnownOperationContracts(state).ToArray();
        var pages = new List<(string Address, JsonObject Page)>();
        string? next = null;
        for (var offset = (rows.Length - 1) / CompactContractDescriptorPageSize * CompactContractDescriptorPageSize;
             rows.Length > 0 && offset >= 0; offset -= CompactContractDescriptorPageSize)
        {
            var page = new JsonObject { ["offset"] = offset, ["total"] = rows.Length,
                ["items"] = new JsonArray(rows.Skip(offset).Take(CompactContractDescriptorPageSize).Select(capability =>
                {
                    var operation = TaskOperations.Describe(capability);
                    var description = NavigationDescription(operation.Description);
                    return (JsonNode)new JsonObject { ["id"] = operation.Id, ["version"] = operation.Version,
                        ["hash"] = ContractHash(capability), ["name"] = capability.Method ?? capability.StepType,
                        ["effect"] = capability.EffectKind, ["description"] = description,
                        ["descriptionComplete"] = description.Length == operation.Description.Length,
                        ["descriptionEvidence"] = "description:" + ContractIdentity(operation.Id, operation.Version) + ":0" };
                }).ToArray()), ["next"] = next };
            var address = "page:operations:" + PlanningGraphCompiler.Fingerprint(page.ToJsonString()) + ":" +
                offset.ToString(System.Globalization.CultureInfo.InvariantCulture);
            pages.Insert(0, (address, page)); next = address;
        }
        return pages;
    }

    internal static void ValidateKnownSelection(PlanningSession state, IEnumerable<string> operations, LLMRequest issued)
    {
        var context = JsonNode.Parse(issued.Prompt[(issued.Prompt.LastIndexOf('\n') + 1)..])!;
        var available = ResolvePresentedOperations(state, context).Select(operation => operation.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var operation in operations)
            if (!available.Contains(operation))
                PlanningConstruction.Fail("DISCOVERY_SELECTION_INVALID", "/operationIds", "The selected cached contract no longer matches the exact identity presented in this selection request.");
    }

    // Checked originals and replacement decisions can reference contracts on later pages.
    // Show the canonical descriptors without recording a read or selecting a capability.
    private static IEnumerable<(string Address, JsonObject Page)> SuggestedOperationPages(PlanningSession state,
        List<(string Address, JsonObject Page)> pages, JsonNode? rebuild, JsonArray gaps)
    {
        if (pages.Count < 2) yield break;
        var available = pages.Skip(1).Where(page => state.Construction!.Evidence?.ContainsKey(page.Address) != true).ToArray();
        var checkedIds = (rebuild?["items"] as JsonArray ?? []).SelectMany(item => item?["checkedPlacement"]?["operations"] as JsonArray ?? [])
            .Select(operation => operation!.ToString()).ToHashSet(StringComparer.Ordinal);
        checkedIds.UnionWith(gaps.Where(row => row!["gap"]!.ToString() == "invocation" && row["group"] is null)
            .Select(row => row!["operation"]!.ToString()));
        var remaining = ContinuedScopePreviewBytes;
        var offered = new HashSet<string>(StringComparer.Ordinal);
        // A selected, unchanged operation page already names its exact successor.
        // Fit one small continuation in the same decision. Do not select any of
        // its operations or write a synthetic evidence receipt.
        if (PlanningOptimizationThresholds.RepeatsAdvisory(state) &&
            state.Construction!.InspectedEvidenceWindow is { } inspected)
        {
            var position = pages.FindLastIndex(page => inspected.Contains(page.Address, StringComparer.Ordinal) &&
                JsonNode.DeepEquals(state.Construction.Evidence?[page.Address], page.Page));
            if (position >= 0 && position + 1 < pages.Count)
            {
                var continuation = pages[position + 1];
                var bytes = System.Text.Encoding.UTF8.GetByteCount(continuation.Page.ToJsonString());
                if (!state.Construction.Evidence!.ContainsKey(continuation.Address) && bytes <= Math.Min(remaining, ContractDescriptionPageSize))
                {
                    remaining -= bytes;
                    offered.Add(continuation.Address);
                    yield return continuation;
                }
            }
        }
        foreach (var page in available.Where(page => !offered.Contains(page.Address) && page.Page["items"]!.AsArray().Any(row => checkedIds.Contains(row!["id"]!.ToString()))))
        {
            var size = System.Text.Encoding.UTF8.GetByteCount(page.Page.ToJsonString());
            if (size > remaining) continue;
            remaining -= size;
            offered.Add(page.Address);
            yield return page;
        }
        var rejected = MatchingRejectedStep(state);
        var block = CurrentBlock(state);
        var requested = (block?.SuccessCriteria ?? []).Concat(block?.ExpectedResults ?? [])
            .Concat(block?.InformationNeeds ?? []).Append(block?.Objective ?? "").Append(rejected?["reason"]?.ToString() ?? "").ToArray();
        available = available.Where(page => !offered.Contains(page.Address)).ToArray();
        var shown = false;
        foreach (var page in available.Where(page => page.Page["items"]!.AsArray().Any(row =>
            row?["name"]?.ToString() is { Length: > 0 } name && requested.Any(text => MentionsOperation(text, name)))))
        {
            var size = System.Text.Encoding.UTF8.GetByteCount(page.Page.ToJsonString());
            if (size > remaining) continue;
            remaining -= size;
            shown = true;
            offered.Add(page.Address);
            yield return page;
        }
        if (rejected?["step"] is not JsonObject last || last["operationIds"] is not JsonArray { Count: > 0 } previous) yield break;
        var ids = previous.Select(id => id!.ToString()).ToHashSet(StringComparer.Ordinal);
        // Keep the most recent companion from the same responsibility in reach when a narrower
        // replacement lost it. Only current canonical pages supply selectable operation IDs.
        var companions = State(state).RejectedSteps.AsEnumerable().Reverse().Skip(1).Select(entry => entry["step"])
            .TakeWhile(step => step is not null && JsonNode.DeepEquals(step["baseHash"], last["baseHash"]) &&
                JsonNode.DeepEquals(step["scope"], last["scope"]) && JsonNode.DeepEquals(step["blockId"], last["blockId"]) &&
                JsonNode.DeepEquals(step["requirementIds"], last["requirementIds"]))
            .Select(step => (step!["operationIds"] as JsonArray ?? []).Select(id => id!.ToString()).ToHashSet(StringComparer.Ordinal))
            .FirstOrDefault(earlier => earlier.Overlaps(ids) && !earlier.IsSubsetOf(ids));
        if (companions is not null)
        {
            companions.ExceptWith(ids);
            foreach (var page in available.Where(page => !offered.Contains(page.Address) &&
                page.Page["items"]!.AsArray().Any(row => companions.Contains(row!["id"]!.ToString()))))
            {
                var size = System.Text.Encoding.UTF8.GetByteCount(page.Page.ToJsonString());
                if (size > remaining) continue;
                remaining -= size;
                offered.Add(page.Address);
                yield return page;
                break;
            }
        }
        if (shown) yield break;
        foreach (var page in available)
            if (!offered.Contains(page.Address) && (pages.Count == 2 || page.Page["items"]!.AsArray().Any(row => ids.Contains(row!["id"]!.ToString()))) &&
                System.Text.Encoding.UTF8.GetByteCount(page.Page.ToJsonString()) <= Math.Min(remaining, ContractDescriptionPageSize))
            {
                yield return page;
                yield break;
            }
    }

    private static bool MentionsOperation(string text, string name)
    {
        for (var start = text.IndexOf(name, StringComparison.Ordinal); start >= 0;
             start = text.IndexOf(name, start + name.Length, StringComparison.Ordinal))
        {
            var end = start + name.Length;
            if ((start == 0 || !Identifier(text[start - 1])) && (end == text.Length || !Identifier(text[end])))
                return true;
        }
        return false;

        static bool Identifier(char value) => char.IsAsciiLetterOrDigit(value) || value is '_' or '-';
    }

    private static void ShowListedOperationsForDiscovery(PlanningSession state, JsonObject context)
    {
        if (CurrentBlock(state) is not { } block || state.Discovery.Pages.Count == 0) return;
        var known = state.Catalog!.Capabilities.Concat(state.Discovery.Resolved)
            .Select(capability => capability.Operation?.Id ?? capability.Id).ToHashSet(StringComparer.Ordinal);
        var pages = PlanningDiscoveryFocus.VisiblePages(state).Where(page => page.UnavailableReason is null && page.FailureId is null);
        var requested = block.ExpectedResults.Prepend(block.Objective).Concat(block.InformationNeeds).Concat(block.SuccessCriteria).ToArray();
        var names = DescriptorCandidates(state, pages)
            .Where(item => !string.IsNullOrEmpty(item.Name) && !known.Contains(item.Operation!.Id) &&
                item.Operation.Version == item.Version && state.Discovery.Sources.Any(source => source.Id == item.SourceId) &&
                requested.Any(text => MentionsOperation(text, item.Name)))
            .Select(item => item.Name).Distinct(StringComparer.Ordinal).Take(CompactContractDescriptorPageSize).ToArray();
        if (names.Length > 0) context["listedOperationsForDiscovery"] = new JsonObject
        {
            ["names"] = List(names),
            ["nextAction"] = "Select kind:null with empty operationIds to inspect the contract for a listed operation."
        };
    }

    private static JsonNode? LoadKnownOperationPage(PlanningSession state, string address) =>
        KnownOperationPages(state).FirstOrDefault(page => page.Address == address).Page;

    internal static JsonObject DiscoverySchema(PlanningSession state) => CompactDiscoverySchema(state, DiscoveryContext(state));

    internal static LLMRequest DiscoveryRequest(PlanningSession state)
    {
        var context = DiscoveryContext(state);
        return Request(state, DiscoveryGuidance(state), context, CompactDiscoverySchema(state, context), DiscoveryPurpose);
    }

    private static JsonObject Text(int maximum) => new() { ["type"] = "string", ["maxLength"] = maximum };
    private static JsonObject Text(PlanningSession state, int maximum) =>
        PlanningTokenThresholds.OptimizationAdvisory(state.Request) ? PlanningSchemas.String() : Text(maximum);
    private static JsonObject Strings(PlanningSession state, int minimum, int? maximum) =>
        PlanningSchemas.Array(Text(state, 256), minimum, maximum);

    internal static LLMRequest Request(string instructions, JsonObject context, JsonObject schema, string purpose)
    {
        schema["title"] = purpose;
        var offersRootClose = purpose == ImplementationPurpose && ConstructionDecisionActions.OffersRootClose(schema);
        if (purpose == ImplementationPurpose && context["importedReviewScope"] is not null)
            instructions += "\nUse the producer index to find the accepted actions for the active block. If they satisfy it, select kind:close in importedReviewScope. In inputs cite present for effects or an exact output port for values. Name those tasks in dependencyTaskIds and leave closeScopes, closeRequirementIds and outputNames empty. This requests a fresh business review and keeps the sequence open for the remaining work.";
        if (offersRootClose && context["dependencyCheckpoints"] is not null)
            instructions += "\nInspect dependencyCheckpoints for accepted tasks and closed branch exports. To claim this block from those contributions, select close at the root with closeScopes:[], no requirement closures, and exact output ports for values or present inputs for supporting effects. In dependencyTaskIds name the tasks grounding those inputs. Any named public return must already bind to one of the selected output ports. An outstanding prerequisite keeps the claim open. The current block receives ordinary business review.";
        if (purpose == ImplementationPurpose && context["completionRequirementIds"] is JsonArray { Count: > 0 })
            instructions += "\nThis unimplemented block revisits obligations associated with an accepted workflow. When that workflow already supplies the requested behavior, return all offered completionRequirementIds as the only action. The unchanged plan then receives fresh global business review. Choose implementation only for a specific remaining workflow behavior.";
        if (offersRootClose && context["acceptedRevision"]?["currentBlockId"] is not null)
            instructions += "\nThe reconstructed tasks are accepted contributions to the current block. When the accepted plan satisfies this block's criteria, select kind:close, scope:/root, and empty closeScopes and closeRequirementIds. This submits an unchanged-plan claim to ordinary block review. Keep work for subsequent blocks open.";
        if (purpose is ImplementationPurpose or DiscoveryPurpose or PlanningConstruction.DraftPurpose or "replan" &&
            ConstructionDecisionActions.FromSchema(schema) is { Length: > 0 } actions)
            instructions += "\nChoose one of " + string.Join(", ", actions.Select(action => action.Field)) + ".";
        if (context["bindByName"] is not null)
            instructions += "\nSelect exact names from bindByName.entries together in binding.operationIds when their behavior matches.";
        return new() { Prompt = instructions + "\n" + PlanningJsonTransport.Prompt(context),
            StructuredOutputSchema = PlanningContractValidation.ProjectStructuredOutputSchema(schema) };
    }

    private static PlanningRequirement[] SelectionAnchor(PlanningSession state)
    {
        var originals = state.Requirements!.Outcomes;
        var remaining = state.Construction!.Requirements.Where(r => r.Status != "closed").Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        if (CurrentBlock(state) is { } block)
        {
            remaining.IntersectWith(block.RequirementIds);
            if (remaining.Count == 0) remaining.UnionWith(block.RequirementIds);
        }
        var first = -1;
        if (ImportedBaseline(state) is not null && state.Plan is { } plan)
        {
            var missing = (state.Requirements.Outputs ?? []).Where(output => output.Required &&
                plan.Root.Outputs.All(binding => binding.Name != output.Name)).Select(output => output.Name).ToHashSet(StringComparer.Ordinal);
            var deliverySources = State(state).Sources.Where(source => source.Indexed &&
                source.Outputs?.Any(output => missing.Contains(output.Name)) == true).Select(source => source.Id).ToHashSet(StringComparer.Ordinal);
            first = originals.FindIndex(requirement => remaining.Contains(requirement.Id) &&
                (requirement.Commitments?.Any(commitment => commitment.Result?.Output is { } name && missing.Contains(name)) == true ||
                 State(state).RequirementSources.GetValueOrDefault(requirement.Id)?.Any(deliverySources.Contains) == true));
        }
        if (first < 0) first = originals.FindIndex(requirement => remaining.Contains(requirement.Id));
        return first < 0 ? originals.Take(1).ToArray() :
            RequirementPage(state, first).Where(requirement => remaining.Contains(requirement.Id)).ToArray();
    }

    private static string[] SelectionRequirementIds(PlanningSession state)
    {
        var compact = State(state);
        var selected = compact.ReplacementScope is not null
            ? (compact.ReplacementRequirements ?? []).ToHashSet(StringComparer.Ordinal)
            : SelectionAnchor(state).Select(r => r.Id).Concat(EvidenceRequirementIds(state)).ToHashSet(StringComparer.Ordinal);
        var valid = state.Construction!.Requirements.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        return state.Requirements!.Outcomes.Where(r => selected.Contains(r.Id) && valid.Contains(r.Id)).Select(r => r.Id).ToArray();
    }

    internal static JsonObject ImplementationContext(PlanningSession state, ImplementationDirectory? directory = null)
    {
        var compact = State(state);
        var progress = new SelectionFacts(state, reconsiderUnstartedBlock: true);
        if (CurrentBlock(state) is { } activeBlock)
            foreach (var result in progress.Results.OfType<JsonObject>().Where(result => result["id"]?.ToString() == "result:" + activeBlock.Id))
            {
                // The current responsibility is already complete in /block.
                // Keep its accepted facts without repeating its intent text.
                foreach (var field in new[] { "objective", "plannedResults", "successCriteria", "availability", "requirementIds", "executionObserved" }) result.Remove(field);
                result["responsibilityAt"] = "/block";
            }
        var scopeOffset = ScopeOffset(state);
        var rebuild = state.Construction!.RebuildTasks.Count > 0 ? RebuildDirectory(state, selection: true) : null;
        var outcomes = state.Requirements!.Outcomes;
        // Fresh selection reuses a bounded original page so adjacent constraints
        // inform the immediate step. Drafts and Judges retain selected clauses only.
        var selected = SelectionAnchor(state);
        var suppliedRequirements = EvidenceRequirementIds(state);
        var lastRequirement = selected.Length == 0 ? -1 : outcomes.FindIndex(r => r.Id == selected[^1].Id);
        if (compact.RequirementPageRequested)
            lastRequirement = Math.Max(lastRequirement, compact.RequirementOffset);
        var nextRequirement = lastRequirement + 1;
        while (nextRequirement < outcomes.Count &&
                suppliedRequirements.Contains(outcomes[nextRequirement].Id)) nextRequirement++;
        var context = new JsonObject
        {
            ["block"] = CurrentBlock(state) is { } block ? ImplementationBlockContext(state, block) : null,
            ["completionRequirementIds"] = CurrentBlock(state) is not null && progress.CompletionIds.Length > 0 ? List(progress.CompletionIds) : null,
            ["dependencyCheckpoints"] = DependencyCheckpoints(state),
            ["acceptedRevision"] = LatestReviewedRevision(state),
            ["overallProgress"] = OverallProgress(state, progress),
            ["availableResults"] = progress.Results,
            ["requirements"] = RequirementNodes(state, selected.Select(r => r.Id).Where(id => !suppliedRequirements.Contains(id))),
            ["requirementCount"] = progress.RequirementIds.Length,
            ["nextRequirements"] = nextRequirement < outcomes.Count ? "page:requirements:" + nextRequirement : null,
            ["requirementsDirectory"] = "page:requirements:0",
            ["globalConstraints"] = Sources(state, compact.GlobalSourceIds), ["instructions"] = state.Request.Policy.Instructions,
            ["frontierCount"] = state.Construction.OpenScopes.Count,
            ["nextScopes"] = scopeOffset + 8 < state.Construction.OpenScopes.Count ? "page:scopes:" + (scopeOffset + 8) : null,
            ["scopes"] = ScopeDirectory(state, compact.ReplacementScope is null ? CheckedRebuildScope(rebuild) : null),
            ["interfaces"] = state.Construction.Evidence?.ContainsKey("page:interfaces:" + compact.InterfaceOffset) == true ? null : InterfaceDirectory(state, null, compact.InterfaceOffset),
            ["nextInterfaces"] = NextInterfacePage(state, compact.InterfaceOffset, skipRetained: true),
            ["publicOutputs"] = UnseenOutputDirectory(state),
            ["evidence"] = state.Construction.Evidence?.DeepClone(),
            ["diagnostics"] = PlanningJsonTransport.Diagnostics(state.Diagnostics),
            ["rebuild"] = rebuild,
            ["reselection"] = ReselectionContext(state)
        };
        directory ??= new(state);
        if (compact.CurrentStep is null && state.Construction.Candidate is null && compact.ReplacementScope is null &&
            state.EditablePaths is null && CurrentBlock(state) is { Dependencies.Count: 0 } &&
            ImportedBaseline(state) is { } imported && !BusinessBlockCheckpoints(state).Any(checkpoint => checkpoint.TaskIds.Count > 0) &&
            ImportedSequenceFrontier(state, directory.Symbols, imported) is { } frontier &&
            (context["scopes"] as JsonArray ?? []).Any(row => row?["path"]?.ToString() == frontier))
            context["importedReviewScope"] = frontier;
        if (compact.CurrentStep is null && state.Construction.Candidate is null && state.Plan is not null &&
            directory.Symbols.Tasks.Count > 2 * TaskInterfacePageSize &&
            state.Construction.Evidence?.ContainsKey("page:producer-index:0") != true)
            context["producerPageIndex"] = context["importedReviewScope"] is null ? "page:producer-index:0" : ProducerPageIndex(state, 0);
        // Historical evidence remains retrievable even when a changed baseline
        // makes its old finding inapplicable to this decision.
        if (compact.ReplacementScope is { } retryScope && state.Construction.Checkpoints.LastOrDefault() is { } latest &&
            latest.Step?.BlockId == compact.CurrentBlockId && latest.PlanHash == PlanningConstruction.Hash(state.Plan) &&
            latest.Reviews.FirstOrDefault(review => review["purpose"]?.ToString() == "retained_prerequisite" &&
                review["replacementScope"]?.ToString() == retryScope && review["baseline"]?.ToString() == latest.BaseHash) is { } restored)
            context["restoredPrerequisite"] = new JsonObject { ["task"] = restored["taskId"]?.DeepClone(),
                ["checkpoint"] = latest.Sequence, ["scope"] = retryScope,
                ["next"] = "The original child has returned to its recorded scope. Continue the retained selection using the current rebuild directory." };
        if (context["reselection"] is null && compact.ReplacementScope is not null && compact.RejectedSteps.Count > 0)
            context["reselectionHistory"] = new JsonObject { ["evidence"] = "rejected:" + (compact.RejectedSteps.Count - 1) };
        if (progress.Findings.Count > 0) context["currentPlanFindings"] = progress.Findings;
        if (progress.TechnicalFindings.Count > 0)
        {
            // Exact compiler locations explain why completion is unavailable.
            // Keep the full diagnostics in inspection and out of business selection.
            context["completionBlockers"] = new JsonArray(progress.TechnicalFindings.DistinctBy(finding => (finding.Code, finding.Location))
                .Take(4).Select(finding => (JsonNode)new JsonObject { ["code"] = finding.Code, ["location"] = finding.Location }).ToArray());
        }
        if (state.Construction.Evidence is { Count: > 0 })
        {
            // Preserve requested originals and useful bounded navigation together.
            // Historical presentation keeps its earlier suppression of excerpts.
            foreach (var name in new[] { "scopes", "interfaces" })
                foreach (var item in (context[name] as JsonArray ?? []).OfType<JsonObject>())
                {
                    if (name == "scopes" && item["owner"]?.ToString() is { } owner &&
                        directory.Symbols.Tasks.TryGetValue(owner, out var site))
                        item["objectiveEvidence"] = TaskObjectiveAddress(site.Task, 0);
                    item.Remove("question"); item.Remove("questionComplete");
                }
        }
        {
            if (scopeOffset > 0 && compact.ReplacementScope is null) context["scopesDirectory"] = "page:scopes:0";
            context["interfacesDirectory"] = compact.InterfaceOffset > 0 && state.Construction.Evidence?.ContainsKey("page:interfaces:0") != true
                ? "page:interfaces:0" : null;
            AddAcceptedTaskPreviews(state, context, (context["interfaces"] as JsonArray ??
                context["evidence"]?["page:interfaces:" + compact.InterfaceOffset]?.DeepClone() as JsonArray ?? []).OfType<JsonObject>());
            context["completionOnly"] = CompletionOnly(state);
            context["continuation"] = ContinuationContext(state);
        }
        var operationPages = directory.Operations;
        if (state.Construction.Checkpoints.Count == 0 && state.Discovery.Sources.Count > 0 &&
            (outcomes.Count > 1 || CurrentBlock(state) is { InformationNeeds.Count: > 0 } ||
                outcomes.Any(requirement => requirement.Commitments is { Count: > 0 })))
            context["initialCapabilityCheck"] = new JsonObject
            {
                ["sources"] = List(state.Discovery.Sources.Take(8).Select(source => source.Id)),
                ["sourceCount"] = state.Discovery.Sources.Count,
                ["selection"] = "Start with the least certain required effect, including verification or cleanup. Select discovery to inspect the available sources and their compositions. Clarify a missing caller fact."
            };
        context["knownOperations"] = operationPages.FirstOrDefault().Page?.DeepClone();
        // The first directory may lose its descriptions while fitting the
        // request. Keep an explicitly named capability beside its provider
        // method on that display copy, without changing original page hashes.
        foreach (var row in (context["knownOperations"]?["items"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (FindContract(state, row["id"]!.ToString(), row["version"]!.ToString()) is { StepType.Length: > 0 } contract &&
                contract.StepType != row["name"]?.ToString() && MentionsOperation(state.Request.Prompt, contract.StepType))
                row["stepType"] = contract.StepType;
        }
        ShowListedOperationsForDiscovery(state, context);
        var gaps = UnmetCommitments(state, progress, directory.Symbols);
        if (gaps.Count > 0) PresentResultInterfaces(state, context, gaps, directory.Symbols);
        foreach (var suggested in SuggestedOperationPages(state, operationPages, context["rebuild"], gaps))
        {
            context["evidence"] ??= new JsonObject();
            context["evidence"]![suggested.Address] = suggested.Page.DeepClone();
        }
        AddNavigationCompositions(state, context, known: true);
        {
            context["nextDecision"] = SelectionDecision(state, context["continuation"] as JsonObject);
            if (gaps.Count > 0) context["nextDecision"]!["unmetCommitments"] = gaps;
            var intervals = PlanningProgress.DeliveryIntervals(state, includeHistory: false);
            if (intervals?["sinceAcceptedBehavior"]?["logicalCalls"]?.GetValue<int>() is > 0 and var calls)
                context["nextDecision"]!["callsSinceAcceptedBehavior"] = calls;
            if (state.Construction.Checkpoints.Count > 0 && intervals?["sinceClosedObligation"]?["logicalCalls"]?.GetValue<int>() is > 0 and var sinceClosure)
                context["nextDecision"]!["callsSinceClosedObligation"] = sinceClosure;
            // Keep the exact need once, as the immediate semantic target. The
            // waiting consumer's original objective and authority remain visible.
            if (context["nextDecision"]!["prerequisite"] is not null)
                context["continuation"]!.AsObject().Remove("prerequisite");
        }
        AddDecisionContext(state, context);
        if (context["scopeContext"] is JsonObject root && root["path"]?.ToString() == "/root")
        {
            foreach (var scope in (context["scopes"] as JsonArray ?? []).OfType<JsonObject>())
                if (scope["evidence"]?.ToString() == "scope:/root") scope.Remove("evidence");
            if (state.Plan is null) ShowInitialCallerDeclarations(state, context);
        }
        return TrimNavigation(context);
    }

    private static void ShowInitialCallerDeclarations(PlanningSession state, JsonObject context)
    {
        var remainingBytes = ContractDescriptionPageSize;
        foreach (var row in (context["interfaces"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (row["input"]?.ToString() is not { } name || row["evidence"]?.ToString() != "input:" + name ||
                state.Requirements?.Inputs?.SingleOrDefault(input => input.Name == name) is not { } input) continue;
            var declaration = PlanningConstruction.Node(input, PlanningJsonContext.Default.TaskInput)!;
            var bytes = System.Text.Encoding.UTF8.GetByteCount(declaration.ToJsonString());
            if (bytes > remainingBytes) continue;
            row["declaration"] = declaration;
            row.Remove("evidence");
            remainingBytes -= bytes;
        }
    }

    private static IEnumerable<TaskInput> OutputPage(PlanningSession state) => (state.Requirements?.Outputs ?? []).Skip(State(state).OutputOffset).Take(8);

    private static JsonObject? UnseenOutputDirectory(PlanningSession state) =>
        state.Construction!.Evidence?.ContainsKey("page:outputs:" + State(state).OutputOffset) == true ? null : OutputDirectory(state);

    internal static JsonObject OutputDirectory(PlanningSession state)
    {
        var offset = State(state).OutputOffset;
        var count = state.Requirements?.Outputs?.Count ?? 0;
        return new JsonObject { ["offset"] = offset, ["total"] = count,
            ["items"] = new JsonArray(OutputPage(state).Select(o =>
            {
                var item = new JsonObject { ["name"] = o.Name, ["typeKind"] = o.Type.Kind, ["evidence"] = "output:" + o.Name };
                var bound = state.Plan?.Root.Outputs.Any(output => output.Name == o.Name) == true;
                item["bindingStatus"] = bound ? "accepted_declaration" : "not_bound";
                if (bound) item["bindingEvidence"] = "scope:/root";
                return (JsonNode)item;
            }).ToArray()),
            ["next"] = offset + 8 < count ? "page:outputs:" + (offset + 8) : null };
    }

    private static string? NextInterfacePage(PlanningSession state, int offset, bool skipRetained = false)
    {
        var plan = state.Construction?.Candidate?.Plan ?? state.Plan;
        var sizes = new List<(int Count, int Page)> { ((plan?.Inputs ?? state.Requirements?.Inputs ?? []).Count, 8) };
        if (plan is not null)
        {
            sizes.Add((new TaskPlanSymbols(plan).Tasks.Count, TaskInterfacePageSize));
            sizes.Add((plan.Choices.Count, 4)); sizes.Add((plan.Groups.Count, 4));
        }
        var maximum = sizes.Max(s => s.Count);
        while (offset < maximum)
        {
            var next = sizes.Where(s => offset + s.Page < s.Count).Select(s => offset + s.Page).DefaultIfEmpty(-1).Min();
            if (next < 0) break;
            var address = "page:interfaces:" + next;
            if (!skipRetained || state.Construction!.Evidence?.ContainsKey(address) != true) return address;
            offset = next; // Strictly advances within the existing finite directory sizes.
        }
        return null;
    }

    internal static JsonObject Context(PlanningSession state, bool useCandidate = false)
    {
        var construction = state.Construction!; var compact = State(state);
        var step = compact.CurrentStep ?? throw new PlanningConflictException("Select a business substep before presenting a draft.");
        var draft = construction.Candidate;
        // Typed repairs also use this presentation, before their candidate is
        // valid. Their existing repair context owns editable slots and sources.
        var actualImports = useCandidate && draft is { Diagnostics.Count: 0 };
        var appliedInterface = useCandidate && draft is { Diagnostics.Count: 0 } && draft.Extension.CloseScopes.Contains(step.Scope, StringComparer.Ordinal);
        var verified = actualImports ? VerifiedCandidateInterfaces(state, appliedInterface) : null;
        var diagnostics = draft is not null
            ? draft.Diagnostics.Concat(state.Diagnostics).Distinct()
            : draft?.Diagnostics ?? state.Diagnostics;
        var context = new JsonObject
        {
            ["baseHash"] = PlanningConstruction.Hash(state.Plan), ["candidateHash"] = draft?.Hash,
            ["maxTasksPerDraft"] = construction.Limits.MaxTasksPerDraft,
            ["block"] = CurrentBlock(state) is { } businessBlock ? ImplementationBlockContext(state, businessBlock) : null,
            ["step"] = JsonSerializer.SerializeToNode(step, PlanningJsonContext.Default.PlanningConstructionStep),
            ["requirements"] = RequirementNodes(state, step.RequirementIds.Concat(EvidenceRequirementIds(state))),
            ["publicOutputs"] = state.Requirements?.Outputs is null ? null : UnseenOutputDirectory(state),
            ["globalConstraints"] = Sources(state, compact.GlobalSourceIds), ["instructions"] = state.Request.Policy.Instructions,
            ["interfaces"] = actualImports ? ActualImportedInterfaces(state, verified) : ImportedInterfaces(state, step),
            ["operations"] = ContractViews(state, useCandidate),
            ["evidence"] = construction.Evidence?.DeepClone(),
            ["draft"] = draft is null ? null : PlanningJsonTransport.TaskPlanPart(PlanningConstruction.Node(draft.Extension, PlanningJsonContext.Default.PlanningConstructionExtension)),
            ["diagnostics"] = PlanningJsonTransport.Diagnostics(diagnostics),
            ["rebuild"] = RebuildDirectory(state)
        };
        if (NestedControlKinds.Contains(step.Kind, StringComparer.Ordinal) && BlockCheckpoints(state).Any())
        {
            BusinessFragmentKinds(state, out var exports, out _);
            if (exports.Count > 0)
                context["controlExports"] = new JsonArray(exports.OrderBy(pair => pair.Id, StringComparer.Ordinal)
                    .ThenBy(pair => pair.Port, StringComparer.Ordinal).Select(pair =>
                        (JsonNode)new JsonObject { ["source"] = pair.Id, ["port"] = pair.Port }).ToArray());
        }
        // Before a draft exists, binding synthesizes every selected operation for
        // every requirement. Those are block goals, not per-fragment obligations.
        // Keep explicitly authored result bindings and actual candidate commitments;
        // original commitments remain in the unchanged requirement presentation.
        var commitments = new JsonObject();
        foreach (var (id, pending) in compact.PendingCommitments)
        {
            var visible = draft is null ? pending.Where(item => item.Result is not null).ToList() : pending;
            if (visible.Count > 0)
                commitments[id] = JsonSerializer.SerializeToNode(visible, PlanningJsonContext.Default.ListPlanningCommitment);
        }
        if (commitments.Count > 0) context["commitments"] = commitments;
        PlanningConstruction.AddAuthorizedRevisionDraft(state, context);
        AddRequirementNavigation(state, context);
        if (CompanionOperationNavigation(state) is { } companions) context["companionOperations"] = companions;
        if (DraftContinuationContext(state) is { } continuation) context["continuation"] = continuation;
        if (ReviewedContinuationProvenance(state) is { } reviewedContinuation)
            context["reviewedContinuation"] = reviewedContinuation;
        if (step.OutputNames.Count > 0)
            context["outputs"] = PlanningConstruction.Node(state.Requirements!.Outputs!.Where(o => step.OutputNames.Contains(o.Name, StringComparer.Ordinal)).ToList(), PlanningJsonContext.Default.ListTaskInput);
        if (step.GroupId is { } groupId) context["group"] = GroupInterface(state, groupId, verified?.Accepted);
        if (ScopeGroup(state, step.Scope) is { } scopeGroup)
        {
            var candidateGroup = verified is not null;
            context["scopeGroup"] = GroupInterface(state, scopeGroup.Id,
                candidateGroup ? verified!.Candidate : verified?.Accepted, candidateGroup);
        }
        var unchangedExports = actualImports && UsesDerivedImports(state, draft!) && draft!.Extension is { Outputs.Count: 0, CloseScopes.Count: 0, Complete: false } &&
            step.CloseRequirementIds.Count == 0;
        if (ScopeInterface(state, appliedInterface, navigationOnly: unchangedExports, verified: appliedInterface ? verified?.Candidate : verified?.Accepted) is { } scopeInterface) context["scopeInterface"] = scopeInterface;
        var choiceValues = actualImports
            ? context["interfaces"]!.AsArray().Select(i => i!["binding"]!.Deserialize(PlanningJsonContext.Default.TaskValue)!)
            : step.Inputs;
        var choiceIds = choiceValues.SelectMany(TaskPlanCompiler.Values).Where(v => v.Kind == "choice").Select(v => v.Source)
            .Concat(draft?.Extension.Choices.Select(c => c.Id) ?? []).ToHashSet(StringComparer.Ordinal);
        if (choiceIds.Count > 0)
            context["choices"] = PlanningConstruction.Node(((draft?.Plan ?? state.Plan)?.Choices ?? []).Where(c => choiceIds.Contains(c.Id)).ToList(), PlanningJsonContext.Default.ListPlanningChoice);
        PlanningConstructionCheckpoint? continued = null;
        var includeDescendantAddresses = false;
        if (!useCandidate && draft is null && ContinuedCheckpoint(state, step) is { } checkpoint &&
            PlanningConstruction.ScopeEvidence(state, step.Scope) is { } scope)
        {
            includeDescendantAddresses = PlanningTokenThresholds.OptimizationAdvisory(state.Request);
            var shown = context["evidence"]?["scope:" + step.Scope];
            if (shown is null && System.Text.Encoding.UTF8.GetByteCount(scope.ToJsonString()) <= ContinuedScopePreviewBytes)
                shown = context["scopeContext"] = scope;
            if (PlanningTokenThresholds.OptimizationAdvisory(state.Request) && checkpoint.ClosedScopes.Count > 0)
                AddContinuedChildScopes(state, context, checkpoint, step.Scope);
            // A scope page contains at most eight declarations per phase. Even a
            // freshly retrieved page can omit the most recent accepted contribution.
            if (PlanningTokenThresholds.OptimizationAdvisory(state.Request) && (shown is null || JsonNode.DeepEquals(shown, scope) && !CompleteScopePage(scope)))
                continued = checkpoint;
        }
        AddTaskEvidence(state, context, useCandidate, continued, includeDescendantAddresses);
        if (!useCandidate)
        {
            context["scopeEvidence"] = "scope:" + step.Scope;
            var interfacePage = "page:interfaces:" + compact.InterfaceOffset;
            if (step.Kind is "foreach" or "sequence" or "conditional" or "parallel")
            {
                var groups = InterfaceDirectory(state, [], compact.InterfaceOffset)
                    .Where(entry => entry?["group"] is not null).Select(entry => entry!.DeepClone()).ToArray();
                if (groups.Length > 0 && construction.Evidence?.ContainsKey(interfacePage) != true)
                    context["reusableInterfaces"] = new JsonArray(groups);
                if (NextInterfacePage(state, compact.InterfaceOffset) is { } next) context["interfacesDirectory"] = next;
            }
            else if (construction.Evidence?.ContainsKey(interfacePage) != true) context["interfacesDirectory"] = interfacePage;
            else if (NextInterfacePage(state, compact.InterfaceOffset) is { } next) context["interfacesDirectory"] = next;
        }
        if (actualImports &&
            (step.CloseRequirementIds.Count > 0 || draft!.Extension.CloseScopes.Count > 0 || draft.Extension.Complete))
        {
            context["scopeEvidence"] = "scope:" + step.Scope;
            // A declaration can satisfy an interface requirement without any
            // fragment reading its value. Keep its navigation distinct from
            // compiler-derived operands and from isolated group parameters.
            var inputs = state.Plan?.Inputs ?? state.Requirements?.Inputs ?? [];
            if (verified is not null)
            {
                if (CandidateInputDeclarations(state) is { } declarations) context["inputDeclarations"] = declarations;
            }
            else if (ScopeGroup(state, step.Scope) is null && inputs.Count > 0)
            {
                var offset = compact.InterfaceOffset < inputs.Count ? compact.InterfaceOffset : 0;
                context["inputDeclarations"] = new JsonObject
                {
                    ["scope"] = "/root", ["offset"] = offset, ["count"] = inputs.Count,
                    ["directory"] = offset > 0 && construction.Evidence?.ContainsKey("page:interfaces:0") != true ? "page:interfaces:0" : null,
                    ["inputs"] = new JsonArray(inputs.Skip(offset).Take(8)
                        .Select(input => (JsonNode)InputDirectoryEntry(state, input)).ToArray()),
                    ["next"] = offset + 8 < inputs.Count ? "page:interfaces:" + (offset + 8) : null
                };
            }
        }
        if (useCandidate)
        {
            // Retain semantic bindings and constraints once, without DTO defaults
            // or a repeated baseline hash. Issued correction contexts remain frozen.
            var presentedStep = context["step"]!.AsObject();
            presentedStep.Remove("baseHash");
            presentedStep.Remove("discoveryComplete");
            presentedStep["inputs"] = PlanningJsonTransport.TaskPlanPart(presentedStep["inputs"]);
            if (actualImports)
            {
                presentedStep.Remove("inputs");
                presentedStep.Remove("inputTaskIds");
                presentedStep.Remove("dependencyTaskIds");
            }
            if (!actualImports)
                foreach (var imported in context["interfaces"]!.AsArray())
                    imported!["value"] = PlanningJsonTransport.TaskPlanPart(imported["value"]);
            // Requested scope evidence includes its exact owning group interface.
            // Keep that evidence intact instead of repeating its complete group.
            foreach (var name in new[] { "group", "scopeGroup" })
                if (context[name] is JsonObject group && construction.Evidence?.Any(item =>
                    item.Value is JsonObject evidence && JsonNode.DeepEquals(group, evidence["group"])) == true)
                    context.Remove(name);
            AddCandidateGroupEvidence(state, context);
        }
        if (PlanningConstruction.TechnicalRejectionContext(state) is { } technicalHistory)
            context["historicalTechnicalRejections"] = technicalHistory;
        if (ReselectionContext(state) is { } reselection) context["reselection"] = reselection;
        if (PlanningConstruction.DefectProgressContext(state, context) is { } progress)
            context["defectProgress"] = progress;
        if (!useCandidate && PlanningConstruction.PriorRepairObservations(state) is { } history)
            context["priorRepairObservations"] = history;
        AddDecisionContext(state, context);
        return context;
    }

    internal static JsonObject DiscoveryContext(PlanningSession state)
    {
        var step = State(state).CurrentStep!;
        var evidence = DiscoveryEvidence(state, out var retainedEvidence);
        var descriptors = DecisionOperationPage(state);
        var upcoming = UnseenOperationPages(state, descriptors)
            .Take(PlanningTokenThresholds.OptimizationAdvisory(state.Request) ? 3 : 1).ToArray();
        var described = DescribedOperationChoices(state);
        var known = KnownDiscoveryContracts(state, descriptors, described);
        var providerPage = PresentedProviderRequests(state);
        var context = new JsonObject
        {
            ["step"] = DiscoveryStep(state),
            ["requirements"] = RequirementNodes(state, step.RequirementIds),
            ["publicOutputs"] = state.Requirements?.Outputs is null ? null : UnseenOutputDirectory(state),
            ["globalConstraints"] = Sources(state, State(state).GlobalSourceIds),
            ["instructions"] = state.Request.Policy.Instructions,
            ["sources"] = null,
            ["descriptors"] = descriptors,
            ["providerRequests"] = ProviderEvidencePage(state) is null ? providerPage : null,
            ["knownOperations"] = known,
            ["contractInspection"] = ContractInspectionOptions(state, known, described),
            ["directoryEvidence"] = new JsonObject { ["sources"] = SourceDirectoryContinuation(state),
                ["operations"] = upcoming.FirstOrDefault().Address, ["providers"] = ProviderDirectoryContinuation(state) },
            ["evidence"] = evidence,
            ["retainedEvidence"] = retainedEvidence,
            ["diagnostics"] = PlanningJsonTransport.Diagnostics(state.Diagnostics)
        };
        if (state.Plan is not null)
        {
            // Discovery can retrieve the existing interface directory without
            // inlining unrelated tasks or groups into every selected action.
            var cursor = State(state).InterfaceOffset;
            context["directoryEvidence"]!["interfaces"] = evidence?.ContainsKey("page:interfaces:" + cursor) == true
                ? NextInterfacePage(state, cursor, skipRetained: true) : "page:interfaces:" + cursor;
        }
        if (upcoming.Length > 1)
        {
            var pages = new JsonArray(upcoming.Select(entry => (JsonNode)new JsonObject
            {
                ["offset"] = entry.Page["offset"]!.DeepClone(),
                ["evidence"] = entry.Address,
                ["names"] = new JsonArray(entry.Page["items"]!.AsArray().Select(item => item!["name"]!.DeepClone()).ToArray())
            }).ToArray());
            if (System.Text.Encoding.UTF8.GetByteCount(pages.ToJsonString()) <= ContinuedScopePreviewBytes)
                context["directoryEvidence"]!["operationPages"] = pages;
        }
        if (ReselectionContext(state) is { } reselection) context["reselection"] = reselection;
        if (PlanningDiscoveryFocus.Enabled(state))
        {
            context["businessResponsibility"] = CurrentBlock(state) is { } block ? ImplementationBlockContext(state, block) : null;
            PlanningDiscoveryFocus.PresentInStep(state, context["step"]!.AsObject());
            context["discoveryLimitations"] = new JsonArray(PlanningDiscoveryRecoveryActions.Failures(state).Select(f => (JsonNode)new JsonObject
                { ["sourceId"] = f.SourceId, ["focusId"] = f.FocusId, ["outcome"] = f.Category,
                  ["message"] = f.Message, ["superseded"] = false }).ToArray());
        }
        AddRequirementNavigation(state, context);
        context["continuation"] = ContinuationContext(state);
        if (described is not null) context["describedOperations"] = described;
        AddNavigationCompositions(state, context, known: false);
        if (LocalComputationEligibility(state) is { } local) context["localComputations"] = local;
        if (ScopeOwnerNavigation(state) is { } owner)
            context["scopeOwner"] = owner;
        if (ScopeGroup(state, step.Scope) is { } scopeGroup)
            context["scopeGroup"] = GroupInterface(state, scopeGroup.Id);
        AddDecisionContext(state, context, discovery: true);
        // These are optional navigation slots, not fields inside original
        // evidence. Preserve historical issued presentation and nested values.
        return TrimNavigation(context);
    }

    internal static JsonArray RequirementNodes(PlanningSession state, IEnumerable<string> ids)
    {
        var compact = State(state); var selected = ids.ToHashSet(StringComparer.Ordinal);
        return new JsonArray(state.Requirements!.Outcomes.Where(r => selected.Contains(r.Id)).Select(r => (JsonNode)new JsonObject
        {
            ["id"] = r.Id, ["evidence"] = "requirement:" + r.Id, ["original"] = r.Description,
            ["status"] = state.Construction!.Requirements.Single(s => s.Id == r.Id).Status,
            ["sources"] = new JsonArray((compact.RequirementSources.GetValueOrDefault(r.Id) ?? []).Select(id =>
                (JsonNode)new JsonObject { ["id"] = id, ["evidence"] = "source:" + id, ["version"] = compact.Sources.Single(s => s.Id == id).Version }).ToArray()),
            ["commitments"] = JsonSerializer.SerializeToNode(r.Commitments, PlanningJsonContext.Default.ListPlanningCommitment)
        }).ToArray());
    }

    private static JsonArray Sources(PlanningSession state, IEnumerable<string> ids) => new(ids.Select(id => State(state).Sources.Single(s => s.Id == id))
        .Select(s => (JsonNode)new JsonObject { ["id"] = s.Id, ["evidence"] = "source:" + s.Id, ["version"] = s.Version, ["text"] = s.Text }).ToArray());

    private static int ScopeOffset(PlanningSession state) => state.Construction!.ScopeCursor < state.Construction.OpenScopes.Count
        ? state.Construction.ScopeCursor : 0;

    private static string? CheckedRebuildScope(JsonNode? rebuild) =>
        (rebuild?["items"] as JsonArray ?? []).Select(row => row?["checkedPlacement"]?["scope"]?.GetValue<string>()).FirstOrDefault(path => path is not null);

    private static JsonArray ScopeDirectory(PlanningSession state, string? checkedScope = null)
    {
        var symbols = new TaskPlanSymbols(state.Plan ?? new TaskPlan());
        var open = state.Construction!.OpenScopes;
        var paths = open.Skip(ScopeOffset(state)).Take(8).ToList();
        if (checkedScope is not null && open.Contains(checkedScope, StringComparer.Ordinal) && paths.FirstOrDefault() != checkedScope)
        {
            // Keep the cursor anchor. A verified reconstruction can be selected in its
            // original scope even after a different scope page was inspected.
            paths.Remove(checkedScope);
            paths.Insert(Math.Min(1, paths.Count), checkedScope);
        }
        return new JsonArray(paths.Select(path => symbols.Scopes.Single(s => s.Path == path))
            .Select(s =>
            {
                var group = s.Parent is null ? s.Group : null;
                var opening = group is null ? null : GroupOpening(state, group.Id);
                var objective = s.Owner?.Objective ?? opening?.Objective;
                var description = objective is null ? null : NavigationDescription(objective);
                var inputGroup = s.Group;
                var entry = TrimNavigation(new JsonObject { ["path"] = s.Path, ["owner"] = s.Owner?.Id, ["kind"] = group is null ? s.Owner?.Kind : "group",
                ["objective"] = description, [ObjectiveTextCompleteField(state)] = objective is null ? null : JsonValue.Create(description == objective),
                ["requirementIds"] = opening is null ? null : new JsonArray(opening.RequirementIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
                ["iterationInputs"] = s.Owner?.Kind == "foreach" ? "item and index" : null,
                ["inputScope"] = group is null && inputGroup is not null ? "/groups/" + inputGroup.Id + "/body" : null,
                ["inputs"] = null,
                ["evidence"] = group is null ? "scope:" + s.Path : "group:" + group.Id });
                if (s.Owner is { } owner && description != objective)
                    entry["objectiveEvidence"] = TaskObjectiveAddress(owner, 0);
                if (group is not null)
                {
                    // An empty parameter list is a meaningful isolated boundary,
                    // not optional navigation that can disappear during trimming.
                    entry["isolated"] = true; entry["inputCount"] = group.Inputs.Count;
                    entry["inputs"] = new JsonArray(group.Inputs.Take(8).Select(i => (JsonNode)new JsonObject
                        { ["input"] = i.Name, ["typeKind"] = i.Type.Kind, ["evidence"] = "group:" + group.Id }).ToArray());
                }
                {
                    entry["openDescendantCount"] = OpenDescendants(state, symbols, s.Path);
                    entry["acceptedExports"] = AcceptedExportDirectory(state, s);
                }
                return (JsonNode)entry;
            }).ToArray());
    }

    // Rollback changes the plan hash, ending reselection. Keep the original
    // local finding visible while its own block is rebuilding. This is
    // historical feedback only, never a new edit grant or a completion claim.
    private static JsonObject? RebuildFinding(PlanningSession state)
    {
        if (state.Construction is not { RebuildTasks.Count: > 0, Compact: { } compact } construction ||
            construction.Invalidations.LastOrDefault() is not { } history ||
            CurrentBlock(state) is not { CompletionCheckpoint: null } block) return null;
        var rejection = compact.RejectedSteps.LastOrDefault(row => row["candidateHash"]?.ToString() == history.BeforeHash &&
            row["step"]?["blockId"]?.ToString() == block.Id);
        var review = (rejection?["reviews"] as JsonArray)?.OfType<JsonObject>()
            .LastOrDefault(row => row["purpose"]?.ToString() == PlanningConstruction.LocalPurpose);
        return review?["outcome"]?.ToString() == "needs_change" && review["defectWitness"] is JsonObject &&
            review["candidateHash"]?.ToString() == history.BeforeHash && review["baselineHash"]?.ToString() == history.BeforeHash &&
            review["response"]?["decision"] is JsonObject finding && finding["targets"] is JsonArray targets &&
            targets.Any(id => history.Tasks.Any(task => task.Id == id?.ToString())) &&
            HybridWorkflowPlanner.BusinessSourcesAndContractsValid(state, review) ? finding : null;
    }

    private static JsonObject RebuildDirectory(PlanningSession state, bool selection = false)
    {
        var construction = state.Construction!;
        var symbols = new TaskPlanSymbols(state.Plan ?? new TaskPlan());
        var remaining = construction.RebuildTasks.Where(t => !symbols.Tasks.ContainsKey(t.Id)).ToArray();
        var remainingInputBytes = 4096;
        var checkedPlacementShown = false;
        var result = new JsonObject { ["remaining"] = remaining.Length,
            ["items"] = new JsonArray(remaining.Take(4).Select(t =>
            {
                var placement = construction.RebuildScopes.Single(s => s.Tasks.Contains(t.Id, StringComparer.Ordinal) || s.Always.Contains(t.Id, StringComparer.Ordinal));
                var original = construction.Invalidations.Last(i => i.Tasks.Any(old => old.Id == t.Id));
                var item = new JsonObject { ["id"] = t.Id, ["kind"] = t.Kind, ["objective"] = t.Objective,
                    ["scope"] = placement.Path, ["phase"] = placement.Always.Contains(t.Id, StringComparer.Ordinal) ? "always" : "tasks",
                    ["evidence"] = "original:" + original.Sequence + ":" + t.Id };
                if (!checkedPlacementShown && CheckOriginalPlacement(state, t, placement) is { } checkedPlacement)
                {
                    item["checkedPlacement"] = checkedPlacement;
                    checkedPlacementShown = true;
                }
                {
                    var declaration = PlanningConstruction.TaskNode(t);
                    var scopes = PlanningConstruction.OriginalScopeLinks(original.Sequence, declaration);
                    if (scopes.Count > 0) item["scopes"] = scopes;
                    if (PlanningTokenThresholds.OptimizationAdvisory(state.Request) &&
                        original.Tasks.Single(task => task.Id == t.Id) is { } archived &&
                        JsonNode.DeepEquals(declaration, PlanningConstruction.TaskNode(archived)))
                    {
                        var exact = PlanningConstruction.OriginalTaskEvidence(original, archived);
                        var size = System.Text.Encoding.UTF8.GetByteCount(exact.ToJsonString());
                        if (size <= remainingInputBytes)
                        {
                            item["originalTask"] = exact;
                            remainingInputBytes -= size;
                            return (JsonNode)item;
                        }
                    }
                    var inputs = declaration["inputs"]?.DeepClone() ?? new JsonArray();
                    var bytes = System.Text.Encoding.UTF8.GetByteCount(inputs.ToJsonString());
                    if (bytes <= remainingInputBytes) { item["originalInputs"] = inputs; remainingInputBytes -= bytes; }
                    else item["originalInputsOmitted"] = true;
                }
                return (JsonNode)item;
            }).ToArray()), ["invalidationCount"] = construction.Invalidations.Count };
        var scope = construction.RebuildScopes.SingleOrDefault(s => s.Path == construction.Compact?.CurrentStep?.Scope);
        if (scope is not null)
        {
            result["preservedScopeOutputs"] = new JsonObject { ["scope"] = scope.Path,
                ["outputs"] = JsonSerializer.SerializeToNode(scope.Outputs, PlanningJsonContext.Default.ListTaskOutput),
                ["semantics"] = "The host restores these exact retained export bindings in their original order when their producers are rebuilt. Existing exports are preserved; extension.outputs adds only new exports, never duplicates. Restoration still requires normal contract validation and business review." };
        }
        var collisions = state.Diagnostics.Where(d => d.Required && d.Code == "TASK_IDENTITY_INVALID")
            .Select(d => d.Location).ToHashSet(StringComparer.Ordinal);
        if (collisions.Count > 0)
        {
            var accepted = AcceptedOriginalLocations(construction.RebuildTasks.Where(t => collisions.Contains($"/tasks/{t.Id}/id")));
            if (accepted.Count > 0) result["acceptedIdentityConflicts"] = new JsonObject { ["tasks"] = accepted,
                ["next"] = "These exact original declarations are already in the accepted plan at the shown locations. If the selected work repeats them, use reselectStep and reference the existing tasks. Renaming and appending the same work would execute it again." };
        }
        if (selection && remaining.Length == 0 && construction.Compact?.CurrentStep is null && RebuiltBlockContribution(state) is { } contribution)
        {
            var roots = construction.RebuildTasks.Where(t => symbols.Tasks.TryGetValue(t.Id, out var current) && current.Scope.Path == "/root");
            result["acceptedContribution"] = new JsonObject { ["checkpoint"] = contribution.Sequence, ["rootTaskExamples"] = AcceptedOriginalLocations(roots),
                ["next"] = "The original tasks, placement and exports passed restoration checks. If accepted work fulfills the active block, select kind:close with closeScopes:[] and closeRequirementIds:[] to request fresh business review. Other business blocks and public results remain open." };
        }
        if (RebuildFinding(state) is { } finding)
        {
            result["priorReviewFinding"] = finding.DeepClone();
            result["reviewGuidance"] = "This finding predates rollback. Restoring IDs, order and assertions alone does not establish missing behavior. Check the actual data and actions against the original requirement before requesting review.";
        }
        if (remaining.Length > 0) result["semantics"] = RollbackSemantics;
        return result;

        JsonArray AcceptedOriginalLocations(IEnumerable<PlanTask> originals)
        {
            var accepted = new JsonArray();
            var checkpoints = BusinessBlockCheckpoints(state).ToArray();
            foreach (var original in originals)
            {
                if (!symbols.Tasks.TryGetValue(original.Id, out var current) || TaskHash(original) != TaskHash(current.Task)) continue;
                var phase = symbols.Phase(original.Id);
                var placement = construction.RebuildScopes.SingleOrDefault(s => s.Path == current.Scope.Path);
                if (placement is null || !(phase == "always" ? placement.Always : placement.Tasks).Contains(original.Id, StringComparer.Ordinal) ||
                    checkpoints.LastOrDefault(c => c.TaskIds.Contains(original.Id, StringComparer.Ordinal)) is not { } checkpoint) continue;
                accepted.Add((JsonNode)new JsonObject { ["id"] = original.Id, ["scope"] = current.Scope.Path, ["phase"] = phase,
                    ["checkpoint"] = checkpoint.Sequence, ["evidence"] = "task:" + original.Id });
                if (accepted.Count == 8) break;
            }
            return accepted;
        }
    }

    private static JsonObject? CheckOriginalPlacement(PlanningSession state, PlanTask original, PlanningConstructionRebuildScope placement)
    {
        if (state.Plan is null || state.Catalog is null || state.Construction!.Candidate is not null ||
            !state.Construction.OpenScopes.Contains(placement.Path, StringComparer.Ordinal)) return null;
        var plan = PlanningConstruction.Clone(state.Plan);
        var symbols = new TaskPlanSymbols(plan);
        if (symbols.Scopes.SingleOrDefault(scope => scope.Path == placement.Path) is not { } target) return null;
        var subtree = PlanningConstruction.Clone(new TaskPlan { Root = new() { Tasks = [original] } }).Root;
        var tasks = TaskPlanRevisions.Tasks(subtree).ToArray();
        var ids = tasks.Select(task => task.Id).ToHashSet(StringComparer.Ordinal);
        if (ids.Any(symbols.Tasks.ContainsKey)) return null;
        var destination = placement.Always.Contains(original.Id, StringComparer.Ordinal) ? target.Source.Always : target.Source.Tasks;
        destination.Add(subtree.Tasks[0]);
        try { PlanningConstruction.RestoreRebuildPositions(state, plan, ids); }
        catch (PlanningResponseException) { return null; }
        if (PlanningConstruction.RebuildFindings(state, plan, complete: false).Any(finding => finding.Required) ||
            TaskPlanCompiler.ValidateConstruction(plan, state.Catalog, state.Request, state.Construction.OpenScopes.ToHashSet(StringComparer.Ordinal))
                .Diagnostics.Any(finding => finding.Required)) return null;
        var declaration = PlanningConstruction.TaskNode(original);
        return new JsonObject
        {
            ["scope"] = placement.Path, ["requires"] = declaration["requires"]?.DeepClone(),
            ["items"] = declaration["items"]?.DeepClone(), ["dependsOn"] = declaration["dependsOn"]?.DeepClone(),
            ["operations"] = new JsonArray(tasks.Select(task => task.Operation).OfType<string>().Distinct(StringComparer.Ordinal)
                .Select(operation => (JsonNode?)JsonValue.Create(operation)).ToArray()),
            ["semantics"] = "The current TaskPlan compiled with this exact retained subtree in its original placement and passed the rebuild checks. Choose its original kind and placement when they meet the requirement. Keep its guard, collection and ordering. The candidate still needs business review."
        };
    }

    private static JsonObject? ProducerPageIndex(PlanningSession state, int offset)
    {
        if (state.Plan is null || state.Construction?.Candidate is not null || State(state).CurrentStep is not null ||
            offset < 0 || offset % TaskInterfaceIndexSize != 0) return null;
        var symbols = new TaskPlanSymbols(state.Plan);
        if (offset >= symbols.Tasks.Count || symbols.Tasks.Count <= 2 * TaskInterfacePageSize) return null;
        var openOwners = symbols.Scopes.Where(scope => state.Construction!.OpenScopes.Contains(scope.Path, StringComparer.Ordinal))
            .Select(scope => scope.Owner?.Id).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var pages = new JsonArray();
        foreach (var group in symbols.Tasks.Values.Skip(offset).Take(TaskInterfaceIndexSize).Chunk(TaskInterfacePageSize))
        {
            var tasks = group.Where(site => !openOwners.Contains(site.Task.Id)).Select(site => site.Task.Id).ToArray();
            if (tasks.Length > 0)
                pages.Add((JsonNode)new JsonObject { ["address"] = FormattableString.Invariant($"page:interfaces:{offset}"), ["taskIds"] = List(tasks) });
            offset += group.Length;
        }
        return new JsonObject { ["items"] = pages, ["next"] = offset < symbols.Tasks.Count ? FormattableString.Invariant($"page:producer-index:{offset}") : null };
    }

    private static void AddResultNavigation(PlanningSession state, JsonObject entry, PlanTask task, bool acceptedOnly = false)
    {
        var ports = NavigationPorts(state, task, acceptedOnly).ToArray();
        entry["wholeResult"] = task.Kind is "operation" or "transform" || ports.Length > 0;
        entry["ports"] = List(ports.Take(8));
        entry["portCount"] = ports.Length;
        entry["nextPorts"] = ports.Length > 8 ? TaskPortsAddress(task.Id, ports, 8) : null;
    }

    internal static JsonArray InterfaceDirectory(PlanningSession state, IEnumerable<string>? selected, int offset)
    {
        var plan = state.Construction?.Candidate?.Plan ?? state.Plan;
        var result = new JsonArray();
        if (plan is null)
        {
            foreach (var input in (state.Requirements?.Inputs ?? []).Skip(offset).Take(8))
                result.Add((JsonNode)InputDirectoryEntry(state, input));
            return result;
        }
        var symbols = new TaskPlanSymbols(plan);
        var ids = selected?.ToHashSet(StringComparer.Ordinal);
        var tasks = ids is null ? symbols.Tasks.Values.Skip(offset).Take(TaskInterfacePageSize) : symbols.Tasks.Values.Where(t => ids.Contains(t.Task.Id));
        var observations = new Dictionary<(string Scope, string Task), JsonObject>();
        var owners = new List<(TaskGroup Group, JsonObject Entry)>();
        foreach (var site in tasks)
        {
            var task = site.Task;
            var open = symbols.Scopes.Any(s => s.Owner?.Id == task.Id && state.Construction!.OpenScopes.Contains(s.Path, StringComparer.Ordinal));
            if (open) continue;
            var entry = TaskNavigation(state, task, site.Scope.Path);
            AddResultNavigation(state, entry, task);
            entry["evidence"] = "task:" + task.Id;
            result.Add((JsonNode)TrimNavigation(entry));
            if (ids is null && state.Construction!.Candidate is null && site.Scope.Group is { } group)
                owners.Add((group, entry));
            if (task.Kind == "operation" && ids is null && state.Construction!.Candidate is null && State(state).CurrentStep is null)
                observations[(site.Scope.Path, task.Id)] = entry;
        }
        if (observations.Count > 0) AddExtractionLinks(symbols, observations);
        foreach (var input in plan.Inputs.Skip(offset).Take(8))
            result.Add((JsonNode)InputDirectoryEntry(state, input));
        foreach (var choice in plan.Choices.Skip(offset).Take(4))
            result.Add((JsonNode)new JsonObject { ["choice"] = choice.Id, ["typeKind"] = choice.Type.Kind,
                ["question"] = NavigationDescription(choice.Question), ["questionComplete"] = NavigationDescription(choice.Question) == choice.Question,
                ["evidence"] = "choice:" + choice.Id });
        // The task cursor can advance past the owning group's declaration.
        // Fill spare directory slots with the interfaces of displayed tasks,
        // preserving the scheduled declarations and the four-group page bound.
        var scheduled = plan.Groups.Skip(offset).Take(4).Concat(owners.Select(owner => owner.Group))
            .DistinctBy(g => g.Id, StringComparer.Ordinal).Take(4).ToArray();
        foreach (var group in scheduled)
        {
            var open = GroupBodyOpen(state.Construction!.OpenScopes, group.Id);
            if (open) continue; // Open group interfaces are already in the scope directory and are not consumable call targets.
            result.Add((JsonNode)new JsonObject { ["group"] = group.Id, ["open"] = open,
                ["inputs"] = new JsonArray(group.Inputs.Take(8).Select(i => (JsonNode?)JsonValue.Create(i.Name)).ToArray()), ["inputCount"] = group.Inputs.Count,
                ["outputs"] = open ? null : new JsonArray(group.Body.Outputs.Take(8).Select(o => (JsonNode?)JsonValue.Create(o.Name)).ToArray()),
                ["outputCount"] = open ? null : JsonValue.Create(group.Body.Outputs.Count), ["evidence"] = "group:" + group.Id });
        }
        // A nested task can be visible on a full page while the callable
        // interface belongs to another page. Link the exact reader without
        // treating the group's private task as a caller-visible producer.
        foreach (var (group, entry) in owners)
            if (!scheduled.Contains(group) && !GroupBodyOpen(state.Construction!.OpenScopes, group.Id))
                entry["groupEvidence"] = "group:" + group.Id;
        if (state.Plan is not null)
        {
            var rows = result.OfType<JsonObject>().ToArray();
            AddAcceptedProducerPorts(state, rows, rows.Select(row => row["task"]?.ToString()).OfType<string>().ToHashSet(StringComparer.Ordinal));
        }
        return result;
    }

    private static void AddExtractionLinks(TaskPlanSymbols symbols, Dictionary<(string Scope, string Task), JsonObject> observations)
    {
        foreach (var (index, (task, scope)) in symbols.Tasks.Values.Index())
        {
            if (task is not { Kind: "transform", Mode: "extract", ResultType.Fields.Count: > 0 }) continue;
            var page = index - index % TaskInterfacePageSize;
            var sources = task.Inputs.Select(input => input.Value).Where(value => value is { Kind: "output", Port: null })
                .Select(value => value.Source).OfType<string>().Distinct(StringComparer.Ordinal);
            foreach (var source in sources)
            {
                if (!observations.TryGetValue((scope.Path, source), out var row)) continue;
                var links = (JsonArray)(row["extractedBy"] ??= new JsonArray());
                if (links.Count < 3)
                    links.Add((JsonNode)new JsonObject { ["producer"] = task.Id, ["ports"] = List(task.ResultType.Fields.Take(4).Select(field => field.Name)),
                        ["portKinds"] = List(task.ResultType.Fields.Take(4).Select(field => field.Type.Kind)),
                        ["address"] = FormattableString.Invariant($"page:interfaces:{page}") });
            }
        }
    }

    private static JsonObject InputDirectoryEntry(PlanningSession state, TaskInput input)
    {
        var entry = new JsonObject { ["input"] = input.Name, ["typeKind"] = input.Type.Kind, ["evidence"] = "input:" + input.Name };
        entry["scope"] = "/root";
        return entry;
    }

    private static bool GroupBodyOpen(IEnumerable<string> openScopes, string id)
    {
        var path = "/groups/" + id + "/body";
        return openScopes.Any(scope => scope == path || scope.StartsWith(path + "/", StringComparison.Ordinal));
    }

    internal static JsonObject? GroupInterface(PlanningSession state, string id, TaskConstructionValidation? verified = null, bool candidate = false)
    {
        var plan = candidate ? state.Construction!.Candidate!.Plan : state.Plan;
        var group = plan?.Groups.SingleOrDefault(g => g.Id == id);
        if (group is null) return null;
        var path = "/groups/" + id + "/body";
        var openScopes = candidate ? state.Construction!.Candidate!.OpenScopes : state.Construction!.OpenScopes;
        var open = GroupBodyOpen(openScopes, id);
        var result = new JsonObject { ["id"] = id, ["open"] = open,
            ["hash"] = PlanningGraphCompiler.Fingerprint(PlanningConstruction.Node(group, PlanningJsonContext.Default.TaskGroup)!.ToJsonString()),
            ["inputs"] = PlanningConstruction.Node(group.Inputs, PlanningJsonContext.Default.ListTaskInput), ["outputs"] = null };
        result["basis"] = candidate ? "tentative_candidate" : "accepted_declarations";
        if (GroupOpening(state, id) is { } opening)
            result["intent"] = new JsonObject { ["objective"] = opening.Objective,
                ["expectedOutputs"] = new JsonArray(opening.ExpectedOutputs.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                ["requirementIds"] = new JsonArray(opening.RequirementIds.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()) };
        if (open) return result;
        // Closed exports may depend on cleanup. Keep this distinct from the
        // pre-cleanup body frontier used to bind newly inserted ordinary tasks.
        var exportFrontier = path + "/always";
        var requested = group.Body.Outputs.Select(o => o.Value).ToArray();
        var validation = verified;
        if (validation is null)
        {
            var probe = PlanningConstruction.Clone(plan!);
            foreach (var choice in probe.Choices.Where(c => c.Selected is null)) choice.Selected = choice.Recommended;
            validation = TaskPlanCompiler.ValidateConstruction(probe, state.Catalog!, state.Request,
                openScopes.ToHashSet(StringComparer.Ordinal), new Dictionary<string, IReadOnlyList<TaskValue>> { [exportFrontier] = requested });
        }
        if (!validation.Interfaces.TryGetValue(exportFrontier, out var ports) || ports.Count != requested.Length)
        {
            // Preflight clears every captured interface when a consumer fails.
            if (validation.Diagnostics.Count > 0) throw new PlanningResponseException(validation.Diagnostics.ToList());
            PlanningConstruction.Fail("CONSTRUCTION_GROUP_INTERFACE_INVALID", "/step/groupId", "The closed group's exact output interfaces must validate before selecting a call.");
        }
        result["outputs"] = new JsonArray(group.Body.Outputs.Zip(ports!).Select(pair => (JsonNode)new JsonObject
            { ["name"] = pair.First.Name, ["schema"] = pair.Second.Schema.DeepClone() }).ToArray());
        return result;
    }

    internal static TaskGroup? ScopeGroup(PlanningSession state, string scope, TaskPlanSymbols? symbols = null)
    {
        if (state.Plan is not { Groups.Count: > 0 } plan) return null;
        return (symbols ?? new TaskPlanSymbols(plan)).FindScope(scope)?.Group;
    }

    private static PlanningConstructionStep? GroupOpening(PlanningSession state, string id) => state.Construction!.Checkpoints
        .LastOrDefault(c => c.InvalidatedTaskIds.Count == 0 && c.Step is not null &&
            c.Fragment["groups"] is JsonArray groups && groups.Any(group => group?.ToString() == id))?.Step;

    internal static JsonArray ImportedInterfaces(PlanningSession state, PlanningConstructionStep step)
    {
        if (step.Inputs.Count == 0) return [];
        return ImportedInterfaces(state, step, InspectImportedInterfaces(state, step));
    }

    private static TaskConstructionValidation InspectImportedInterfaces(PlanningSession state, PlanningConstructionStep step)
    {
        var plan = PlanningConstruction.Clone(state.Plan ?? PlanningConstruction.InitialPlan(state));
        foreach (var choice in plan.Choices.Where(c => c.Selected is null)) choice.Selected = choice.Recommended;
        return TaskPlanCompiler.ValidateConstruction(plan, state.Catalog!, state.Request,
            state.Construction!.OpenScopes.ToHashSet(StringComparer.Ordinal),
            new Dictionary<string, IReadOnlyList<TaskValue>> { [step.Scope] = step.Inputs });
    }

    private static JsonArray ImportedInterfaces(PlanningSession state, PlanningConstructionStep step, TaskConstructionValidation result)
    {
        var plan = state.Plan ?? PlanningConstruction.InitialPlan(state);
        if (!result.Interfaces.TryGetValue(step.Scope, out var interfaces) || interfaces.Count != step.Inputs.Count)
        {
            // Compiler failures clear captured interfaces. Preserve their actual
            // task locations instead of blaming an otherwise valid selected input.
            if (result.Diagnostics.Count > 0) throw new PlanningResponseException(result.Diagnostics.ToList());
            // Successful probes preserve request order. Diagnose only a missing
            // selected binding; unrelated accepted-plan findings are not evidence
            // that a particular import is invalid.
            if (result.Diagnostics.Count == 0 && interfaces is not null)
            {
                var visible = 0;
                for (var index = 0; index < step.Inputs.Count; index++)
                {
                    var value = step.Inputs[index];
                    if (visible < interfaces.Count && JsonNode.DeepEquals(
                        PlanningConstruction.Node(value, PlanningJsonContext.Default.TaskValue),
                        PlanningConstruction.Node(interfaces[visible].Value, PlanningJsonContext.Default.TaskValue)))
                    { visible++; continue; }
                    var binding = value.Kind + (value.Source is null ? "" : " '" + value.Source + "'") +
                        (value.Port is null ? "" : " port '" + value.Port + "'");
                    var symbols = new TaskPlanSymbols(plan);
                    var boundary = ScopeGroup(state, step.Scope);
                    var origin = value.Kind == "input" && boundary?.Inputs.Any(i => i.Name == value.Source) == true ? "/groups/" + boundary.Id + "/body" :
                        value.Kind == "input" && plan.Inputs.Any(i => i.Name == value.Source) ? "/root" :
                        value.Kind is "output" or "present" && value.Source is not null && symbols.Tasks.TryGetValue(value.Source, out var site)
                            ? site.Scope.Path : null;
                    var detail = boundary is null ? "" : " Isolated group '" + boundary.Id + "' declares " + boundary.Inputs.Count +
                        " inputs: " + new JsonArray(boundary.Inputs.Take(8).Select(i => (JsonNode?)JsonValue.Create(i.Name)).ToArray()).ToJsonString() +
                        (boundary.Inputs.Count > 8 ? " (first eight)" : "") + ". Exact parameters: group:" + boundary.Id +
                        ". Caller inputs/tasks are not captured.";
                    PlanningConstruction.Fail("CONSTRUCTION_STEP_INPUT_INVALID", "/step/inputs/" + index,
                        "Selected " + binding + " is unavailable in scope '" + step.Scope + "'." +
                        (origin is null ? "" : " Its declaring scope is '" + origin + "'.") + detail);
                }
            }
            PlanningConstruction.Fail("CONSTRUCTION_STEP_INPUT_INVALID", "/step/inputs", "Every selected input must have an available typed interface in this scope.");
        }
        return new JsonArray(interfaces!.Select(i => (JsonNode)new JsonObject
        { ["value"] = PlanningConstruction.Node(i.Value, PlanningJsonContext.Default.TaskValue), ["schema"] = i.Schema.DeepClone() }).ToArray());
    }

    internal static void ValidateSelection(PlanningSession state, PlanningConstructionStep step)
    {
        ValidateSelectionStructure(state, step);
        _ = ImportedInterfaces(state, step);
    }

    private static void ValidateSelectionStructure(PlanningSession state, PlanningConstructionStep step)
    {
        var construction = state.Construction!;
        var compact = State(state);
        if (step.Kind is null ? false : !TaskKinds.Contains(step.Kind, StringComparer.Ordinal))
            PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/step/kind", "Select an existing task kind or leave a capability-dependent implementation unset.");
        ValidatePrerequisites(state, step);
        if (compact.ReplacementScope is { } fixedScope && (step.Scope != fixedScope ||
            !step.RequirementIds.ToHashSet(StringComparer.Ordinal).SetEquals(compact.ReplacementRequirements!)))
            PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/step", "Reselection preserves the original tentative scope and requirement identities.");
        if (!construction.OpenScopes.Contains(step.Scope, StringComparer.Ordinal))
            PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/step/scope", "Select an existing open scope from the frontier or its issued evidence.");
        if (step.RequirementIds.Count == 0 || step.RequirementIds.Distinct(StringComparer.Ordinal).Count() != step.RequirementIds.Count ||
            step.RequirementIds.Any(id => construction.Requirements.All(r => r.Id != id)))
            PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/step/requirementIds", "Select distinct original requirement IDs. Original pages begin at page:requirements:0.");
        if (step.CloseRequirementIds.Distinct(StringComparer.Ordinal).Count() != step.CloseRequirementIds.Count ||
            step.CloseRequirementIds.Any(id => !step.RequirementIds.Contains(id, StringComparer.Ordinal)))
            PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/step/closeRequirementIds", "Close only distinct requirements selected for this step, once their complete original obligation is satisfied.");
        if (step.OutputNames.Distinct(StringComparer.Ordinal).Count() != step.OutputNames.Count ||
            step.OutputNames.Any(name => state.Requirements!.Outputs!.All(o => o.Name != name)))
            PlanningConstruction.Fail("CONSTRUCTION_STEP_OUTPUT_INVALID", "/step/outputNames", "outputNames selects distinct declared public results only. Current page: " +
                new JsonArray(OutputPage(state).Select(o => (JsonNode?)JsonValue.Create(o.Name)).ToArray()).ToJsonString() +
                ". For internal work use outputNames:[] and describe its result in expectedOutputs. Public output pages begin at page:outputs:0.");
        if (step.Kind == "call" && step.GroupId is null || step.GroupId is not null &&
            (!SupportsBusinessFragment(step.Kind) || GroupInterface(state, step.GroupId) is not { } group || group["open"]!.GetValue<bool>()))
            PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/step/groupId", "A call requires one existing closed reusable group; a business block may select that exact group for its related calls.");
        var symbols = new TaskPlanSymbols(state.Plan ?? new TaskPlan());
        step.InputTaskIds = step.Inputs.SelectMany(TaskPlanCompiler.Values).Where(v => v.Kind is "output" or "present" && v.Source is not null)
            .Select(v => v.Source!).Concat(step.DependencyTaskIds).Distinct(StringComparer.Ordinal).ToList();
        if (step.InputTaskIds.Any(id => !symbols.Tasks.ContainsKey(id)))
            PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/step/inputTaskIds", "Input task identities must already exist; construct prerequisites first.");
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
    }

    private static void ValidatePrerequisites(PlanningSession state, PlanningConstructionStep step)
    {
        if (step.Prerequisites is null) return;
        if (PlanningOptimizationThresholds.Exceeded(state, "implementation", "prerequisites", step.Prerequisites.Count, 4))
            PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/step/prerequisites", "Retain at most four evidence-linked current prerequisites.");
        // Issued schemas bound new citations to displayed originals. Once a step
        // is retained, its prerequisite may still cite an earlier declaration
        // after that navigation page expires; citation grants no coverage or edits.
        var available = PrerequisiteAddresses(state, state.Construction!.Requirements.Select(requirement => requirement.Id))
            .ToHashSet(StringComparer.Ordinal);
        // String bounds were validated under the exact issued schema before
        // deserialization. Do not reapply UTF-16 bounds to retained declarations.
        foreach (var prerequisite in step.Prerequisites)
        {
            var addresses = prerequisite.EvidenceAddresses.Distinct(StringComparer.Ordinal).ToList();
            if (string.IsNullOrWhiteSpace(prerequisite.Need) ||
                prerequisite.EvidenceAddresses.Count < 1 || PlanningOptimizationThresholds.Exceeded(state, "implementation", "prerequisite_evidence", prerequisite.EvidenceAddresses.Count, 4))
                PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/step/prerequisites", "A prerequisite needs a bounded description and distinct original evidence addresses.");
            foreach (var address in addresses)
            {
                var exactContract = address.StartsWith("schema:", StringComparison.Ordinal) || address.StartsWith("description:", StringComparison.Ordinal) ||
                    address.StartsWith("contract:", StringComparison.Ordinal);
                if (!available.Contains(address))
                    PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/step/prerequisites", "Link each prerequisite to a retained original clause or exact contract evidence; citations do not expand requirement coverage or authorize future task references.");
                if (exactContract)
                {
                    var retained = state.Construction!.Evidence![address];
                    var current = address.StartsWith("contract:", StringComparison.Ordinal)
                        ? ContractEvidenceCurrent(state, address, retained)
                        : JsonNode.DeepEquals(retained, LoadContractEvidence(state, address, recordSchemaSelection: false));
                    if (!current) PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/step/prerequisites", "A prerequisite contract reference is stale or unavailable.");
                }
            }
            // Exact repeated citations add no authority or evidence. Normalize only
            // validated fresh navigation; keep raw receipts and historical behavior.
            prerequisite.EvidenceAddresses = addresses;
        }
    }

    private static HashSet<string> CurrentPrerequisiteAddresses(PlanningSession state)
    {
        var addresses = State(state).CurrentStep?.Prerequisites?.SelectMany(item => item.EvidenceAddresses).ToHashSet(StringComparer.Ordinal) ?? [];
        if (State(state).ResumingStepId is { } resumingId &&
            State(state).SuspendedSteps?.SingleOrDefault(item => item.Id == resumingId && Active(item)) is { } resumed)
            addresses.UnionWith(resumed.Prerequisite.EvidenceAddresses);
        return addresses;
    }

    internal static void RetainPrerequisiteEvidence(PlanningSession state, bool preserveConsumedHistory = false, string? continuedScope = null)
    {
        var construction = state.Construction!;
        var addresses = CurrentPrerequisiteAddresses(state);
        var retained = new JsonObject();
        foreach (var item in construction.Evidence ?? [])
            if (addresses.Contains(item.Key)) retained[item.Key] = item.Value?.DeepClone();
        if (PlanningTokenThresholds.OptimizationAdvisory(state.Request) && construction.Evidence is { Count: > 0 } inspectedEvidence)
        {
            if (continuedScope is not null && continuedScope == State(state).CurrentStep?.Scope)
            {
                RetainInspectedChildScope(state, continuedScope, inspectedEvidence, retained);
                RetainInspectedOperationPages(state, inspectedEvidence, retained);
            }
            RetainInspectedContractPages(state, inspectedEvidence, retained,
                continuedScope is not null && continuedScope == State(state).CurrentStep?.Scope);
            if (continuedScope is not null && continuedScope == State(state).CurrentStep?.Scope)
                RetainInspectedScopeTasks(state, continuedScope, inspectedEvidence, retained);
        }
        var compact = State(state);
        if (compact.CurrentStep is { } replacement && compact.RejectedSteps.LastOrDefault() is { } rejected &&
            rejected["evidence"] is JsonObject { Count: > 0 } inspected)
        {
            var sameBaseline = MatchingRejectedStep(state) is not null;
            if (sameBaseline || !preserveConsumedHistory && continuedScope is null && FollowsPartialCheckpoint(state, replacement, rejected))
                RetainArchivedContractEvidence(state, replacement, inspected, retained, sameBaseline);
        }
        construction.Evidence = retained.Count > 0 ? retained : null;
        construction.InspectedEvidenceWindow = null;
        construction.RetainedEvidencePage = null;
        if (!preserveConsumedHistory) construction.EvidenceRequests.Clear();
        if (retained.Count == 0) return;
        var basis = PlanningConstruction.EvidenceBasis(state);
        foreach (var address in retained.Select(item => item.Key))
        {
            var fingerprint = PlanningConstruction.EvidenceBatchFingerprint(basis, [address]);
            if (!construction.EvidenceRequests.Contains(fingerprint, StringComparer.Ordinal)) construction.EvidenceRequests.Add(fingerprint);
        }
    }
}
