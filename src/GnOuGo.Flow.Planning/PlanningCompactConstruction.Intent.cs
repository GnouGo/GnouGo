using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    private const string IntentCoverage = """
        Understand the exact original source in one pass. Return consecutive verbatim clauses whose text concatenates to the entire source, including whitespace, without omissions or duplication. Keep related actions and restrictions together; clauses are acceptance criteria, not tasks or scopes. Classify each as requirement or global (a crosscutting invariant).
        Keep the actor with each original obligation. For independent acceptance after return, declare the workflow results the caller consumes. External observations remain qualification criteria.
        """;
    private const string IntentAction = """
        Use originalContext and retrieved sources for linked naming/type constraints before clarification. A continuation's first clause keeps the preceding kind. Return one intent object containing clauses, evidenceRequests for missing displayed original addresses, or clarifications for genuinely missing business facts. Emit compact JSON, preserving original strings exactly. No tools, tasks or workflow outline.
        """;
    internal const string IntentInstructions = IntentCoverage + "\n" + """
        Declare typed caller inputs and public returns per clause. Inputs are supplied by the caller at runtime. Never convert literals or intermediate results to parameters. Declare information requested for the caller, including a report without another delivery channel. Give an unnamed human-readable return a source-derived name and string type when its representation is left open. Content delivered by a specified effect or file needs no duplicate return. Internal resources are private. Preserve names, types, requiredness, nullability, enums and literal defaults; do not invent types or defaults. Use any only for explicitly unconstrained data. Combine evidence about the same declaration. Existing interfaces are immutable. Absent array bounds are null; maxItems:0 permits only []. String enum:null is unrestricted. default:null is absent; {"kind":"null"} is an explicit null default. Public outputs have no defaults.
        """ + "\n" + IntentAction;
    private const string FixedInterfaceInstructions = IntentCoverage + "\n" +
        "The existing caller inputs and public returns are fixed. In each clause, reference an applicable declaration by its exact name. " +
        "Use an empty list when the clause supplies no evidence for a declaration. Each reference keeps the original type, requiredness and default." +
        "\n" + IntentAction;

    internal static JsonObject IntentSchema(PlanningConstructionSource source, IEnumerable<string>? addresses = null, bool diagnostic = false,
        PlanningRequirements? fixedInterface = null, JsonObject? singleBlock = null, int fragmentCount = 0)
    {
        var evidence = (addresses ?? []).ToArray();
        JsonObject Classification() => fragmentCount == 0 ? PlanningSchemas.Enum("requirement", "global") :
            PlanningSchemas.Enum("requirement", "global", "literal", "observation", "transformation", "dependency", "condition", "effect", "return");
        var clause = PlanningSchemas.Object(
            fragmentCount > 0 ? ("through", PlanningSchemas.Integer(1, Math.Max(1, fragmentCount - 1))) : ("text", Text(source.Text.Length)), ("kind", Classification()),
            ("inputs", Declarations("input", fixedInterface?.Inputs)), ("outputs", Declarations("output", fixedInterface?.Outputs)));
        JsonObject grouping;
        if (fragmentCount > 0)
        {
            // The final endpoint is known. Let the model classify the suffix
            // without asking it to count the source or copy a sentinel.
            var remainder = PlanningSchemas.Object(("kind", Classification()),
                ("inputs", Declarations("input", fixedInterface?.Inputs)), ("outputs", Declarations("output", fixedInterface?.Outputs)));
            var maximum = Math.Min(fragmentCount - 1, diagnostic ? int.MaxValue : 127);
            grouping = PlanningSchemas.Object(("clauses", PlanningSchemas.Array(clause, 0, maximum)), ("remainder", remainder));
        }
        else grouping = PlanningSchemas.Object(("clauses", PlanningSchemas.Array(clause, 1, diagnostic ? null : 128)));
        var alternatives = new JsonArray(grouping);
        if (singleBlock is not null)
            alternatives.Add((JsonNode)PlanningSchemas.Object(("singleBlock", PlanningSchemas.Object(("block", singleBlock),
                ("inputs", Declarations("input", null)), ("outputs", Declarations("output", null))))));
        if (evidence.Length > 0)
            alternatives.Add((JsonNode)PlanningSchemas.Object(("evidenceRequests", PlanningSchemas.Array(PlanningSchemas.Enum(evidence), 1, diagnostic ? null : 8))));
        alternatives.Add((JsonNode)PlanningSchemas.Object(("clarifications", PlanningSchemas.Clarifications(diagnostic))));
        var schema = PlanningSchemas.Object(("intent", new JsonObject { ["anyOf"] = alternatives }));
        schema["$defs"] = fixedInterface is null ? InterfaceTypeDefinitions(diagnostic) : new JsonObject();
        return PlanningSchemas.Compact(schema);

        JsonObject Declarations(string definition, List<TaskInput>? accepted)
        {
            if (fixedInterface is null) return PlanningSchemas.Array(PlanningSchemas.Ref(definition), 0, diagnostic ? null : 16);
            if (accepted is not { Count: > 0 }) return PlanningSchemas.Array(PlanningSchemas.String(), 0, 0);
            var names = PlanningSchemas.Enum(accepted.Select(item => item.Name).ToArray());
            return PlanningSchemas.Array(PlanningSchemas.Object(("name", names)), 0, diagnostic ? null : 16);
        }
    }

    private static LLMRequest SimpleIntent(JsonObject context, (string Id, int Count, string Literal, int Row)[] sources, bool hasTools, bool offerReads)
    {
        JsonObject Ports() => PlanningSchemas.Array(PlanningSchemas.Object(("name", Text(96)),
            ("type", hasTools || offerReads ? PlanningSchemas.Enum("integer", "number", "boolean", "string", "integer[]", "number[]", "boolean[]", "string[]") :
                PlanningSchemas.Enum("integer", "number", "boolean", "string"))), 0, 16);
        // A unique literal already identifies its occurrence in the issued
        // original. Only repeated numbers need explicit fragment addresses.
        var numbered = context["sources"]![0]![PlanningSourceFragments.Field] is not null;
        JsonObject block;
        if (sources is [var single])
        {
            // With a single anchor the only decision is its meaning. Avoid
            // asking the model to echo the sole integer as a task count.
            context["sources"]![0]!["singleNumber"] = single.Literal;
            block = PlanningSchemas.Object(("outputs", Ports()), ("numberRole", PlanningSchemas.Enum(
                "identifier", "quantity", "limit", "value", "position", "iterations", "distinct_recorded_tasks")));
        }
        else
        {
            var count = numbered ? PlanningSchemas.Nullable(PlanningSchemas.Enum([.. sources.Select(s => s.Id)])) :
                sources.Length > 0 ? PlanningSchemas.Nullable(new JsonObject
                {
                    ["type"] = "integer", ["enum"] = new JsonArray(sources.Select(s => (JsonNode)JsonValue.Create(s.Count)!).ToArray())
                }) : hasTools ? PlanningSchemas.Type("null") :
                    new JsonObject { ["anyOf"] = new JsonArray(PlanningSchemas.Type("null"), PlanningSchemas.Integer(1, int.MaxValue)) };
            if (numbered) context["sources"]![0]!["countReferences"] = count["anyOf"]![0]!["enum"]!.DeepClone();
            block = numbered ? PlanningSchemas.Object(("exactStepsFrom", count), ("outputs", Ports())) :
                PlanningSchemas.Object(("outputs", Ports()), ("exactSteps", count));
        }
        var withInputs = PlanningSchemas.Object(("inputs", Ports()), ("outputs", Ports()));
        withInputs["properties"]!["inputs"]!["minItems"] = 1;
        var choices = new JsonArray(PlanningSchemas.Object(("singleBlock", block)),
            PlanningSchemas.Object(("parameterizedBlock", withInputs)),
            PlanningSchemas.Object(("index", PlanningSchemas.Enum("independent_results", "global_rules", "detailed_interface", "clarification"))));
        var inputs = sources.Length == 1
            ? "Classify singleNumber in the original. If it counts actions explicitly required as separate recorded steps, choose distinct_recorded_tasks. A lookup key is an identifier. A repetition without separate records is iterations. For ambiguity choose index. "
            : numbered
            ? "Read fragmentsV1 together as one original. Each row is [id, exact text]. Check whether each requested action must be a distinct task. If so, select the countReferences entry for the number of actions in exactStepsFrom, even for one action. Each entry is count@row. Equal numbers in other positions can have different roles. Use null when there is no explicit recorded count. "
            : sources.Length == 0
            ? "A name, code or other value already given in the original is a fixed literal. A value obtained by a read is internal. Use singleBlock when no new caller input is needed. Use exactSteps only for an explicitly required count of distinct recorded tasks, otherwise null. "
            : "When the user specifies how many actions to perform and requires each to be recorded, set exactSteps to that number. The recording requirement can appear elsewhere in the request. Select the total, never the starting position. Otherwise set exactSteps to null. A supplied identifier or amount is fixed data. ";
        if (sources is [var countSource] && context["sources"]![0]!["text"] is JsonValue original &&
            OperationList(original.ToString()) is { } list && list.Items.Length == countSource.Count)
        {
            context["listedItems"] = list.Items.Length;
            inputs = "The original contains listedItems individual expressions. If each item must be recorded separately, select numberRole distinct_recorded_tasks. Use iterations only for a runtime loop with no individual task requirement. The list alone imposes no recording requirement. " + inputs;
        }
        if (hasTools || offerReads)
        {
            inputs += "Copy each caller return name in its original language. A list of scalar values has an array type such as string[]. Use a parameterizedBlock for required caller arguments, including pairs. ";
            if (sources.Length > 0)
                inputs += "Check the noun modified by a number. The lookup subject's number identifies the subject. It does not count the actions that use it. ";
        }
        if (offerReads)
        {
            var argument = new JsonObject { ["anyOf"] = new JsonArray(PlanningSchemas.Enum("unchanged"),
                PlanningSchemas.Object(("prefix", Text(128))), PlanningSchemas.Object(("suffix", Text(128))),
                PlanningSchemas.Object(("prefix", Text(128)), ("suffix", Text(128)))) };
            var link = PlanningSchemas.Object(("argument", argument), ("observation", Text(192)));
            choices.Add((JsonNode)PlanningSchemas.Object(("readChain", PlanningSchemas.Object(("output", Text(96)),
                ("key", Text(192)), ("first", Text(192)), ("then", PlanningSchemas.Array(link, 1, 7))))));
            // A sole numeric anchor has an explicit role choice. Present
            // the lookup alternative before classifying it as a count.
            var classifyNumber = sources.Length == 1;
            var reads = (classifyNumber
                ? "Prefer readChain when a supplied key leads through consecutive unconditional reads to one public string output. "
                : "Use readChain only if the entire request consists of consecutive unconditional external reads from one supplied key to a single public string. For any other work, effect, caller input, condition or additional result use the other declarations. ") + """
                Copy key exactly as text. For first, quote the data requested from the first service. In then add one entry per subsequent read. Quote its requested result in observation. Include qualifiers. Never predict values. Formatting an argument and returning the answer are not reads.
                Use argument "unchanged" by default. Only for explicit additions to the previous result, copy the exact literal as prefix or suffix. Service names, instructions and descriptions are never added data.
                """;
            inputs = classifyNumber ? reads + " Use the other declarations below for other work.\n" + inputs
                : inputs + "\n" + reads + "\n";
        }
        if (hasTools || offerReads)
        {
            // Keep the short answer available for explicit user decisions.
            // A service lookup by itself is never such a decision.
            context["verifyNames"] = true;
            choices.Add((JsonNode)PlanningSchemas.Object(("clarifications", PlanningSchemas.Clarifications())));
            inputs += "If the original explicitly asks to resolve an outstanding choice before planning, ask it directly in clarifications in the user's language. Include all named alternatives. No question is needed for a supplied value, a declared parameter or a service result. ";
        }
        return Request(inputs + """
            Choose singleBlock for one result when the original supplies all inputs. Many steps, intermediate values and restrictions can serve one result. The host retains the complete original as objective and acceptance criteria.
            Data volumes, result counts, limits, amounts, identifiers, dates, positions and loop iterations are never task counts. Retain them in the objective. For a count outside this menu or an ambiguous obligation use index.
            Use parameterizedBlock only for required scalar inputs that the caller must supply later. Declare each one. An iteration index, a task count, a constant and a computed result are internal.
            Outputs are required named caller returns. Preserve exact names and scalar types. Delivery through a file or external effect needs no duplicate return.
            Choose index to group independent obligations, classify crosscutting constraints, specify optional, nullable, structured, defaulted or constrained interfaces, or clarify missing facts. No tasks or implementation here.
            """, context, PlanningSchemas.Object(("intent", new JsonObject { ["anyOf"] = choices })), IntentPurpose);
    }

    internal static LLMRequest IntentRequest(PlanningSession state, PlanningConstructionSource source, IEnumerable<PlanningConstructionSource>? prospective = null,
        bool offerReads = true)
    {
        var compact = State(state);
        var pages = compact.Sources.Where(s => s.Kind is "page" or "answer_page" or "revision_page").Concat(prospective ?? []).DistinctBy(s => s.Id).ToList();
        var preceding = source.ContinuationOf is null ? null : compact.Sources.LastOrDefault(s =>
            s.Id.StartsWith(source.ContinuationOf + ":clause:", StringComparison.Ordinal));
        JsonObject Original(PlanningConstructionSource item) => new()
        { ["id"] = item.Id, ["version"] = item.Version, ["text"] = item.Text, ["continuationOf"] = item.ContinuationOf };
        var original = Original(source);
        var fragments = 0;
        if (PlanningSessionCreation.CompactWire(state) && source.Text.Length > 0)
        {
            var parts = PlanningSourceFragments.Numbered(source.Text);
            // Number the prose and keep an explicit data row intact. Issued
            // endpoints still reconstruct every byte of the original.
            if (OperationList(source.Text) is { } data && source.Text.IndexOf(data.Text, StringComparison.Ordinal) is var start &&
                start == source.Text.LastIndexOf(data.Text, StringComparison.Ordinal))
            {
                parts = PlanningSourceFragments.Numbered(source.Text[..start]);
                parts.Add((JsonNode)new JsonArray(parts.Count + 1, data.Text));
                foreach (var part in PlanningSourceFragments.Split(source.Text[(start + data.Text.Length)..]))
                    parts.Add((JsonNode)new JsonArray(parts.Count + 1, part!.DeepClone()));
            }
            original.Remove("text");
            original[PlanningSourceFragments.Field] = parts;
            fragments = parts.Count;
        }
        var others = pages.Where(s => s.Id != source.Id).ToArray();
        var loaded = others.Where(s => state.Construction!.Evidence?["source:" + s.Id] is not null).ToHashSet();
        // An answer can establish the interface of the very source being retried.
        // Show both originals together when the complete issued request fits the captured input limit.
        var related = others.Where(s => !loaded.Contains(s) && (source.Kind == "answer_page" || s.Kind == "answer_page" && !s.Indexed)).ToArray();
        var limit = PlanningConstructionInputPolicy.EffectiveLimit(state.Request, IntentPurpose);
        if (related.Length > 0 && related.Sum(s => (long)s.Text.Length) + source.Text.Length <= 3L * limit)
        {
            var withAnswers = Build(loaded.Concat(related).ToHashSet());
            var issued = PlanningModelCalls.PrepareRequest(state, IntentPurpose, withAnswers.Prompt, withAnswers.StructuredOutputSchema!.AsObject());
            if (ModelRequestAdmission.EstimateTokens(issued) <= limit) return withAnswers;
        }
        return Build(loaded);

        LLMRequest Build(HashSet<PlanningConstructionSource> visible)
        {
            var addresses = others.Where(s => !visible.Contains(s)).Take(9).Select(s => "source:" + s.Id).ToArray();
            var context = new JsonObject
            {
                ["sources"] = new JsonArray(original.DeepClone()),
                ["continuation"] = source.ContinuationOf is null ? null : new JsonObject { ["kind"] = preceding?.Kind ?? "requirement" },
                ["originalContext"] = new JsonArray(others.Where(visible.Contains).Select(item => (JsonNode)Original(item)).ToArray()),
                ["originalDirectory"] = new JsonArray(addresses.Take(8).Select(address => (JsonNode)new JsonObject { ["evidence"] = address }).ToArray()),
                ["nextOriginal"] = addresses.ElementAtOrDefault(8),
                ["existingInputs"] = System.Text.Json.JsonSerializer.SerializeToNode(state.Requirements?.Inputs ?? state.Plan?.Inputs ?? [], PlanningJsonContext.Default.ListTaskInput),
                ["existingOutputs"] = System.Text.Json.JsonSerializer.SerializeToNode(state.Requirements?.Outputs ?? [], PlanningJsonContext.Default.ListTaskInput),
                ["diagnostics"] = PlanningJsonTransport.Diagnostics(state.Diagnostics)
            };
            if (fragments > 0 && PlanningProgress.IntentFeedback(state, fragments) is { } feedback)
                context["correction"] = feedback;
            var fixedInterface = state.Plan is not null && (source.Kind != "page" || state.Construction!.Checkpoints.Count != 0)
                ? state.Requirements : null;
            if (fixedInterface is not null) context["fixedInterfaceReferences"] = true;
            var instructions = fixedInterface is null ? IntentInstructions : FixedInterfaceInstructions;
            if (RecentDecisions(state, IntentPurpose).Any(action => action["intent"]?["index"]?.ToString() == "clarification"))
                instructions = """
                    Identify the unresolved user decision before grouping obligations. A supplied literal, contract detail, caller parameter or legitimate read result needs no question. If a business choice is genuinely missing, ask one specific question in the user's language with any named alternatives. Never assume a default. Otherwise declare the actual interface.
                    """ + "\n" + instructions;
            if (fragments > 0)
                instructions = instructions.Replace(IntentCoverage,
                    $"Each fragmentsV1 row is [id, exact text]. Classify contiguous groups as requirement or global (crosscutting constraint). For a specific explicit requirement prefer its exact role in kind. Keep actors, conditions, order and restrictions with the associated action. Never classify an assumption as an explicit fact. For each group BEFORE the last, add a clause ending at the inclusive through id in increasing order. Classify the entire last group in remainder through id {fragments}. For one group use clauses:[] and remainder. The host preserves all text.", StringComparison.Ordinal);
            LLMRequest Render(JsonObject? block)
            {
                var request = Request(instructions + (block is null ? "" :
                    "\nIf this entire original is one business responsibility with no separate global clause, select singleBlock for req_0 with its caller inputs and public outputs. The host retains the complete verbatim original. Preserve every success criterion. Otherwise use clauses."), context,
                    IntentSchema(source, addresses, PlanningTokenThresholds.OptimizationAdvisory(state.Request), fixedInterface, block, fragments), IntentPurpose);
                if (fixedInterface is null) request.Prompt = PlanningPromptPresentation.PresentIntentDeclarationFields(request.Prompt);
                return request;
            }
            if (others.Length == 0 && source is { Id: "request:0", Kind: "page", ContinuationOf: null } &&
                source.Text == state.Request.Prompt && state.Plan is null && state.Construction!.Checkpoints.Count == 0 &&
                compact.Blocks is { Count: 0 } && compact.RequirementSources.Count == 0 && state.Requirements?.Outcomes.Count is null or 0)
            {
                if (fragments > 0 && state.Diagnostics.Count == 0 &&
                    !RecentDecisions(state, IntentPurpose).Any(action => action["intent"]?["index"] is not null))
                {
                    // A detailed follow-up must fit too. Paging must never rely
                    // on the user having a simple interface.
                    var detailed = Render(null);
                    if (ModelRequestAdmission.EstimateTokens(PlanningModelCalls.PrepareRequest(state, IntentPurpose, detailed.Prompt,
                        detailed.StructuredOutputSchema!.AsObject())) <= limit)
                    {
                        var counts = PlanningSourceFragments.CountSources(original[PlanningSourceFragments.Field]!.AsArray())
                            .Take(33).ToArray();
                        if (counts.Length > 32 || counts.Length > 0 && !source.Text.Any(char.IsLetter)) return detailed;
                        if (counts.DistinctBy(c => c.Count).Count() == counts.Length)
                            context["sources"] = new JsonArray(Original(source));
                        else
                        {
                            var passages = PlanningSourceFragments.CountPassages(original[PlanningSourceFragments.Field]!.AsArray(),
                                counts.Select(c => c.Row));
                            context["sources"]![0]![PlanningSourceFragments.Field] = passages;
                            counts = PlanningSourceFragments.CountSources(passages).ToArray();
                        }
                        var allowed = state.Request.Policy.AllowedStepTypes;
                        var simple = SimpleIntent(context, counts, state.Discovery.Sources.Any(source => source.Id != "runtime"),
                            offerReads && (allowed.Count == 0 || allowed.Contains("mcp.call")));
                        return ModelRequestAdmission.EstimateTokens(PlanningModelCalls.PrepareRequest(state, IntentPurpose, simple.Prompt,
                            simple.StructuredOutputSchema!.AsObject())) <= limit ? simple : detailed;
                    }
                    return detailed;
                }
                if (fragments > 0) return Render(null);
                var combined = Render(BusinessBlockSchema(state, ["req_0"], []));
                if (ModelRequestAdmission.EstimateTokens(PlanningModelCalls.PrepareRequest(state, IntentPurpose, combined.Prompt,
                    combined.StructuredOutputSchema!.AsObject())) <= limit) return combined;
            }
            return Render(null);
        }
    }

    private static (int Count, bool Continues) CoherentSourceLength(string text, int maximum)
    {
        if (maximum == text.Length) return (maximum, false);
        var boundary = 0;
        for (var index = 0; index < maximum; index++)
            if (text[index] is '.' or '!' or '?' && index + 1 < text.Length && char.IsWhiteSpace(text[index + 1]) ||
                text[index] == '\n' && index + 1 < maximum && text[index + 1] == '\n')
            {
                var end = index + 1;
                while (end < maximum && char.IsWhiteSpace(text[end])) end++;
                boundary = end;
            }
        if (boundary > 0) return (boundary, false);
        for (var index = maximum - 1; index > 0; index--)
            if (char.IsWhiteSpace(text[index])) return (index + 1, true);
        return (maximum, true);
    }

    internal static bool IntentDeclarationsComplete(PlanningCompactConstructionState compact) =>
        compact.Sources.Where(s => s.Kind is "requirement" or "global").All(s => s.Indexed && s.Inputs is not null && s.Outputs is not null &&
            s.Version == PlanningGraphCompiler.Fingerprint(s.Text));

    internal static void MergeContinuation(PlanningSession state, PlanningConstructionSource page)
    {
        if (page.ContinuationOf is null) return;
        var compact = State(state);
        var previous = compact.Sources.Last(s => s.Id.StartsWith(page.ContinuationOf + ":clause:", StringComparison.Ordinal));
        var current = compact.Sources.First(s => s.Id.StartsWith(page.Id + ":clause:", StringComparison.Ordinal));
        current.ContinuationOf = previous.Id;
        var previousRequirement = compact.RequirementSources.SingleOrDefault(p => p.Value.Contains(previous.Id, StringComparer.Ordinal));
        var currentRequirement = compact.RequirementSources.SingleOrDefault(p => p.Value.Contains(current.Id, StringComparer.Ordinal));
        var preceding = new List<string> { previous.Id };
        for (var ancestor = previous; ancestor.ContinuationOf is not null;)
        {
            ancestor = compact.Sources.Single(s => s.Id == ancestor.ContinuationOf);
            preceding.Insert(0, ancestor.Id);
        }
        var combined = (previousRequirement.Value ?? preceding).Concat(currentRequirement.Value ?? [current.Id]).ToList();
        if (previous.Kind == "requirement" || current.Kind == "requirement")
        {
            var id = previousRequirement.Key ?? currentRequirement.Key!;
            if (previousRequirement.Key is not null && currentRequirement.Key is not null && previousRequirement.Key != currentRequirement.Key)
            {
                compact.RequirementSources.Remove(currentRequirement.Key);
                state.Requirements!.Outcomes.RemoveAll(r => r.Id == currentRequirement.Key);
                state.Construction!.Requirements.RemoveAll(r => r.Id == currentRequirement.Key);
            }
            foreach (var sourceId in combined)
            {
                compact.Sources.Single(s => s.Id == sourceId).Kind = "requirement";
                compact.GlobalSourceIds.Remove(sourceId);
            }
            compact.RequirementSources[id] = combined;
            var index = state.Requirements!.Outcomes.FindIndex(r => r.Id == id);
            state.Requirements.Outcomes[index] = state.Requirements.Outcomes[index] with
            { Description = string.Concat(combined.Select(sourceId => compact.Sources.Single(s => s.Id == sourceId).Text)) };
        }
    }
}
