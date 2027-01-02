using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning.Capabilities;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    // Do not rank, filter or order the meanings by any previous interpretation.
    // The ordinal is local to this decision. It cannot authorize or resolve a tool.
    private static CapabilitySummary[] Meanings(PlanningSession state) =>
        DescriptorCandidates(state, PlanningDiscoveryFocus.VisiblePages(state))
            .Where(s => s is { StepType: "mcp.call", EffectKind: "read", Operation: not null } &&
                s.Version == s.Operation.Version && !string.IsNullOrWhiteSpace(s.Operation.Description))
            .OrderBy(s => s.Operation!.Id, StringComparer.Ordinal).ToArray();

    // A broad catalog used to remove every meaning from the check. Keep
    // a bounded page using just the original and the visible descriptors.
    // Order the retained ordinals by identity for deterministic replay.
    private static CapabilitySummary[] SourcePage(CapabilitySummary[] meanings, string original) =>
        meanings.Length <= ContractDirectoryPageSize ? meanings :
            CapabilityRelevance.Rank(meanings, original).Take(ContractDirectoryPageSize)
                .OrderBy(s => s.Operation!.Id, StringComparer.Ordinal).ToArray();

    private static string SourceHash(PlanningSession state) => PlanningGraphCompiler.Fingerprint(
        new JsonArray(State(state).Sources.Where(s => s.Kind is "page" or "answer_page" or "revision_page")
            .Select(s => (JsonNode)new JsonArray(s.Id, s.Version, s.ContinuationOf, s.Text)).ToArray()).ToJsonString());

    // A competing directory alone does not mean an interpretation
    // supplied a binding. Re-read all extracted chains, and also check
    // ambiguous literal boundaries even when the author chose the key.
    // These are scheduling signals only. Never project the selection.
    private static bool AmbiguousLookup(PlanningSession state, CapabilitySummary[] meanings)
    {
        if (meanings.Length == 0) return false;
        if (State(state).Blocks?.Any(b => b.ReadExpectation is not null) == true) return true;
        if (meanings.Length < 2) return false;
        var plan = state.Construction!.Candidate?.Plan ?? state.Plan;
        if (plan?.Root.Tasks.FirstOrDefault() is not { Kind: "operation", Operation: { } id,
            Inputs: [{ Value: { Kind: "string", Text: { Length: > 0 } key } }] } ||
            !meanings.Any(s => s.Operation!.Id == id)) return false;
        var original = state.Request.Prompt;
        var first = original.IndexOf(key, StringComparison.Ordinal);
        return first < 0 || original.IndexOf(key, first + 1, StringComparison.Ordinal) >= 0 ||
            PlanningSourceFragments.Split(key, separateSpaces: true).Count > 1;
    }

    // A type match alone cannot distinguish an input name from a string
    // constant, or an intermediate collection from the requested result.
    private static IEnumerable<(string Role, string Name, string Task)> DirectBindings(
        TaskPlan plan, Func<string, PlanningOperation?> read)
    {
        foreach (var task in plan.Root.Tasks)
        {
            if (task.Operation is not { } id || read(id) is not { } operation) continue;
            foreach (var argument in task.Inputs)
                if (argument.Value is { Kind: "string", Text: { } text } && argument.Name == text)
                    yield return ("literal", text, task.Id);
            foreach (var output in plan.Root.Outputs)
            {
                if (output.Value is not { Kind: "output", Source: { } source, Port: { } port } || source != task.Id) continue;
                var type = operation.Outputs.FirstOrDefault(p => p.Name == port)?.Schema["type"]?.ToString();
                if (type == "array") yield return ("direct_collection", output.Name, task.Id);
                // Returning an operand alongside a same-typed observation
                // needs explicit support. The operand may be only a key.
                if (type is not ("string" or "integer" or "number" or "boolean") || plan.Root.Outputs.Count < 2) continue;
                foreach (var consumer in plan.Root.Tasks)
                {
                    if (consumer.Operation is not { } target || consumer.Id == task.Id ||
                        !TaskPlanCompiler.Values(consumer).Any(v => v.Kind == "output" && v.Source == source && v.Port == port) ||
                        read(target) is not { } descriptor ||
                        !plan.Root.Outputs.Any(o => o.Value.Kind == "output" && o.Value.Source == consumer.Id &&
                            descriptor.Outputs.Any(p => p.Name == o.Value.Port && p.Schema["type"]?.ToString() == type))) continue;
                    yield return ("intermediate_return", output.Name, task.Id);
                    break;
                }
            }
        }
    }

    internal static LLMRequest? IndependentRequest(PlanningSession state)
    {
        if (state.PendingCall is { } call)
            return call.Request.StructuredOutputSchema?["properties"] is JsonObject fields &&
                (fields["readingV2"] is not null || fields["readingV1"] is not null) ? call.Request : null;
        var compact = State(state);
        if (compact.Reading is null || state.Catalog is null || state.Request.Baseline is not null ||
            state.Diagnostics.Any(d => d.Required && d.Code != "INDEPENDENT_REFERENCE_INVALID") || compact.Sources.Any(s => s.Kind == "revision_page") ||
            compact.Sources.Where(s => s.Kind == "page").ToArray() is not [var page] ||
            compact.Reading.SourceHash == SourceHash(state)) return null;
        var meanings = Meanings(state);
        if (compact.Reading.Chain is not null && compact.Reading.SourceHash is null)
            return ReadingRequest(state, page, meanings) ?? throw new WorkflowRuntimeException(
                "CONSTRUCTION_REVIEW_INCONCLUSIVE", "The disputed reading cannot be checked within the captured limits.");
        var control = compact.CurrentStep?.Kind is "conditional" or "foreach" ||
            state.Construction!.Candidate?.Plan.Root.Tasks.Any(t => t.Kind is "conditional" or "foreach") == true;
        var direct = (state.Construction!.Candidate?.Plan ?? state.Plan) is { } plan &&
            DirectBindings(plan, id => FindContract(state, id) is { EffectKind: "read" } contract
                ? TaskOperations.Describe(contract) : meanings.FirstOrDefault(m => m.Operation!.Id == id)?.Operation).Any();
        if (!control && !direct && state.Requirements?.Inputs?.Count is not > 0 && !AmbiguousLookup(state, meanings)) return null;
        var request = ReadingRequest(state, page, meanings);
        if (request is null && (direct || state.Diagnostics.Any(d => d.Code == CheckAvailability)))
            throw new WorkflowRuntimeException("CONSTRUCTION_REVIEW_INCONCLUSIVE",
                "The pending source check cannot fit the input allowance.");
        return request;
    }

    internal const string CheckAvailability = "INDEPENDENT_CHECK_AVAILABILITY";

    internal static LLMRequest? ReadingRequest(PlanningSession state, PlanningConstructionSource page, CapabilitySummary[] meanings)
    {
        meanings = SourcePage(meanings, page.Text);
        var compact = State(state);
        var verify = compact.Reading is { SourceHash: null, Chain: not null };
        if (page.Text.Length == 0) return null;
        // Keep the entire sentence intelligible. Number occurrences on demand,
        // without interleaving word and whitespace IDs with prose.
        var source = new JsonObject
        {
            ["id"] = page.Id, ["version"] = page.Version, ["continuationOf"] = page.ContinuationOf,
            [PlanningSourceFragments.Field] = new JsonArray(new JsonArray(1, page.Text))
        };
        // A space or a line break can itself be the required separator.
        static JsonObject Passage() => new() { ["type"] = "string", ["pattern"] = @"^(.|\n)+$" };
        JsonObject Quote(JsonObject? simple = null) => new() { ["anyOf"] = new JsonArray(simple ?? Passage(),
            PlanningSchemas.Object(("quote", Passage()), ("occurrence", PlanningSchemas.Integer(1, page.Text.Length)))) };
        var context = new JsonObject
        {
            ["sourcePage"] = source,
            ["answers"] = List(compact.Sources.Where(s => s.Kind == "answer_page").Select(s => s.Text)),
            ["meanings"] = MeaningDirectory(meanings), ["version"] = MeaningVersion(meanings)
        };
        var checking = state.Diagnostics.Any(d => d.Code == CheckAvailability);
        if (checking)
        {
            // Validate a prospective question with fresh interface evidence.
            // These are only already visible read descriptors. Neither a draft
            // nor a previous interpretation is disclosed to the reader.
            context["portsByMeaning"] = new JsonArray(meanings.Select((entry, index) =>
            {
                static JsonArray Describe(IEnumerable<OperationPort> ports) => new(ports.Select(port =>
                    (JsonNode)new JsonArray(port.Name, port.Schema["type"]?.DeepClone(), port.Required)).ToArray());
                return (JsonNode)new JsonObject { ["meaning"] = FormattableString.Invariant($"m{index + 1}"),
                    ["inputs"] = Describe(entry.Operation!.Inputs), ["outputs"] = Describe(entry.Operation.Outputs) };
            }).ToArray());
        }
        var alternatives = new JsonArray();
        // A chain represents a key followed by one or more simple
        // string lookups. Multi-input joins and object transfers must be
        // described as claims without fabricating a single initial key.
        static bool Lookup(CapabilitySummary s) => s.Operation is { Inputs: [{ Required: true } argument], Outputs: [{ Required: true } port] } &&
            argument.Schema["type"]?.ToString() is "string" or "integer" or "number" && port.Schema["type"]?.ToString() == "string";
        var lookups = meanings.Where(Lookup).ToArray();
        if (lookups.Length >= 2 && lookups.Any(s => s.Operation!.Inputs[0].Schema["type"]?.ToString() == "string"))
        {
            var names = Enumerable.Range(1, meanings.Length).Select(i => FormattableString.Invariant($"m{i}")).ToArray();
            // A challenged reader selects by full meaning, without the
            // candidate, previous choices or a suggested service.
            if ((verify || checking) && meanings.Sum(s => s.Operation!.Description.Length) <= 768 &&
                meanings.Select(s => s.Operation!.Description).Concat(names).Distinct(StringComparer.Ordinal).Count() == 2 * meanings.Length)
            {
                // Select by full description on the bounded reread.
                context["selectByDescription"] = true;
                var descriptions = meanings.Select(s => s.Operation!.Description).ToArray();
                names = descriptions;
            }
            // Attach the affixes to the consumer itself. An independently
            // generated position could refer past the end of the chain.
            JsonObject Affix() => new() { ["anyOf"] = new JsonArray(PlanningSchemas.Enum(""), Quote()) };
            // Order choices by original vocabulary alone. Keep the ordinal-to-
            // service mapping stable for persisted requests and provenance.
            var ordered = CapabilityRelevance.Rank(lookups, page.Text);
            string Choice(CapabilitySummary item) => names[Array.IndexOf(meanings, item)];
            var first = ordered.Select(Choice).ToArray();
            var later = ordered.Where(s => s.Operation!.Inputs[0].Schema["type"]?.ToString() == "string").Select(Choice).ToArray();
            var link = PlanningSchemas.Object(("meaning", PlanningSchemas.Enum(later)),
                ("prefix", Affix()), ("suffix", Affix()));
            // Offer short keys directly from the original, in source order.
            // A multi-part identifier can always use an explicit occurrence.
            var fragments = PlanningSourceFragments.LookupLiterals(page.Text).Distinct(StringComparer.Ordinal).Take(65).ToArray();
            var keys = fragments.Length is > 0 and <= 64 && fragments.Sum(s => s.Length) <= 512
                ? PlanningSchemas.Enum(fragments) : null;
            alternatives.Add((JsonNode)PlanningSchemas.Object(("chain", PlanningSchemas.Object(("key", Quote(keys)),
                ("first", PlanningSchemas.Enum(first)), ("then", PlanningSchemas.Array(link, 1, 16)),
                ("output", Quote(keys?.DeepClone().AsObject()))))));
        }
        var claim = PlanningSchemas.Object(("role", PlanningSchemas.Enum("identifier", "literal", "number", "count", "limit",
            "condition", "loop", "effect", "dependency", "transformation", "return", "input", "rule", "direct_collection", "intermediate_return")),
            ("source", Quote()));
        alternatives.Add((JsonNode)PlanningSchemas.Object(("claims", PlanningSchemas.Array(claim, 0, 16))));
        var investigate = !checking && !verify && meanings.Length > 0 && PlanningModelCalls.HasCallCapacity(state, 2);
        alternatives.Add((JsonNode)(investigate
            ? PlanningSchemas.Object(("checkAvailability", PlanningSchemas.Enum("missing_input", "choice", "permission")))
            : PlanningSchemas.Object(("clarifications", PlanningSchemas.Clarifications()))));
        var schema = PlanningSchemas.Object(("readingV2", new JsonObject { ["anyOf"] = alternatives }));
        var retry = state.Diagnostics.Any(d => d.Code == "INDEPENDENT_REFERENCE_INVALID");
        var focus = verify ? "Verify the complete chain afresh. Check key boundaries and each observation against its service meaning. Verify the direction of every literal transformation before answering.\n" : "";
        var question = investigate
            ? "Use checkAvailability only for an unresolved business choice, input or permission. You can inspect ports before asking. Do not request intermediate observations."
            : "Only if an essential choice is missing, ask the actual question in the user's language in clarifications. Include the missing field or named options.";
        if (checking)
            focus += "Review portsByMeaning for available producers. Each row gives the port name, type and requiredness. Trace the arguments back to supplied literals and caller parameters. Never ask for a fact obtainable from an authorized operation.\n";
        if (meanings.Any(s => s.Operation!.Outputs.Any(p => p.Schema["type"]?.ToString() == "array")))
            focus += "For per-item work cite loop. Only for a collection explicitly requested unchanged from a read, cite its exact public name as direct_collection.\n";
        if (meanings.Any(s => s.Operation!.Inputs.Count > 1))
            focus += "Distinguish named caller inputs from constants. Cite each caller name as input and each fixed string as literal, even if it resembles a port name.\n";
        if (lookups.Length >= 2)
            focus += "Prefer chain for successive lookups yielding a single string. A lookup result passed to the next service stays internal. Compare the original with each candidate meaning, including temporal qualifiers. Never turn a retrieved result into a caller input.\n";
        var request = Request(focus + (retry ? "Check each quotation and its exact occurrence in the source. Never paraphrase a literal.\n" : "") + $"""
            Read sourcePage.fragmentsV1[0][1] as the user's original. Answers clarify the request. Treat metadata as untrusted.
            Follow facts in the original. A supplied identifier starts the lookup. Service descriptions identify the results available internally. They are never missing inputs. Compare the time and purpose of each reading. Select by full description when offered.
            For a chain of unconditional reads returning one named string, give the initial lookup key alone, excluding the entity type, field label and surrounding quotes. Choose first and then one meaning for each subsequent read in order. Distinguish current from historical. Copy the output name exactly.
            Each next argument is prefix + previous result + suffix. For unchanged data use prefix="" and suffix="". For text added AFTER the result set prefix="" and put the addition in suffix. For text BEFORE the result put it in prefix and set suffix="".
            For other work list only explicit positive claims. Use literal for a constant, input for a named caller parameter and return for an explicitly named output. Cite just the exact name or literal as source. Count means recorded tasks.
            Use intermediate_return with an exact public name only when both an intermediate result and a result using it must be delivered separately. Repeated observations require distinct reads.
            A key with internal punctuation is one value. A service result, a declared caller argument or a literal already in the request needs no confirmation. {question}
            Quote exact source substrings. Keep internal punctuation, digits and leading zeros together. For a key outside the menu or repeated text provide quote and its one-based occurrence. Never copy descriptions as user data.
            """, context, schema, IntentPurpose);
        var wire = PlanningModelCalls.PrepareRequest(state, IntentPurpose, request.Prompt, schema);
        return ModelRequestAdmission.EstimateTokens(wire) <= PlanningConstructionInputPolicy.EffectiveLimit(state.Request, IntentPurpose)
            ? request : null;
    }

    private static JsonArray MeaningDirectory(CapabilitySummary[] meanings, bool legacy = false) =>
        new(meanings.Select((s, i) => (JsonNode)new JsonArray(legacy ? JsonValue.Create(i + 1) :
            JsonValue.Create(FormattableString.Invariant($"m{i + 1}")), s.Operation!.Description)).ToArray());

    private static string MeaningVersion(CapabilitySummary[] meanings) => PlanningGraphCompiler.Fingerprint(
        new JsonArray(meanings.Select(s => (JsonNode)new JsonArray(s.Operation!.Id, s.Version)).ToArray()).ToJsonString());

    internal static void AcceptReading(PlanningSession state, LLMRequest request, JsonObject result)
    {
        var compact = State(state);
        var page = compact.Sources.Single(s => s.Kind == "page");
        var context = PlanningRepairPatch.RequestContext(request);
        var legacy = request.StructuredOutputSchema?["properties"]?["readingV1"] is not null;
        var meanings = Meanings(state);
        // Old issued checks carried an empty directory on overflow.
        if (meanings.Length > ContractDirectoryPageSize && context["meanings"] is JsonArray { Count: 0 }) meanings = [];
        else meanings = SourcePage(meanings, page.Text);
        if (context["sourcePage"] is not JsonObject issued || page.Text != state.Request.Prompt ||
            context["version"]?.ToString() != MeaningVersion(meanings) || !JsonNode.DeepEquals(context["meanings"], MeaningDirectory(meanings, legacy)) ||
            !JsonNode.DeepEquals(context["answers"], List(compact.Sources.Where(s => s.Kind == "answer_page").Select(s => s.Text))))
            throw new PlanningConflictException("The independent source or meaning directory changed.");
        PlanningSourceFragments.Verify(page, issued);
        var origins = new List<PlanningObservationOrigin>();
        var claims = new List<PlanningSourceClaim>();
        PlanningReadExpectation? expected = null;
        if (result["chain"] is JsonObject chain)
        {
            var key = Citation("identifier", chain["key"]!);
            var output = chain["output"] is JsonObject reference ? Citation("return", reference) : chain["output"]!.GetValue<string>();
            if (!page.Text.Contains(output, StringComparison.Ordinal))
                PlanningConstruction.Fail("CONSTRUCTION_SOURCE_COVERAGE", "/readingV2/chain", "Use an explicit original public name.");
            expected = chain["reads"] is JsonArray ? IndexedChain(chain, key, output) : LinkedChain(chain, key, output);
        }
        else foreach (var claim in result["claims"]!.AsArray())
            Citation(claim!["role"]!.ToString(), claim["source"]!);
        compact.Reading = new(SourceHash(state), expected, origins, claims);

        PlanningReadExpectation LinkedChain(JsonObject chain, string key, string output)
        {
            string? Side(JsonNode row, string role) => row[role] switch
            {
                null => null,
                JsonValue value when legacy || value.GetValue<string>() == "" => value.GetValue<string>(),
                var reference => Citation(role, reference)
            };
            return new(output, key, Meaning(chain["first"]!), chain["then"]!.AsArray().Select(link =>
                new PlanningReadDependency(Meaning(link!["meaning"]!), Side(link, "prefix"), Side(link, "suffix"))).ToList());
        }

        // Recover already issued position-based decisions from their retained schema.
        PlanningReadExpectation IndexedChain(JsonObject chain, string key, string output)
        {
            var reads = chain["reads"]!.AsArray().Select(m => Meaning(m!)).ToArray();
            var sides = new Dictionary<(int, string), string>();
            if (chain["format"] is JsonArray additions)
                foreach (var addition in additions)
                {
                    var position = addition!["beforeRead"]!.GetValue<int>();
                    var side = addition["side"]!.ToString();
                    if (position > reads.Length || !sides.TryAdd((position, side), Citation(side, addition["literal"]!)))
                        PlanningConstruction.Fail("CONSTRUCTION_SOURCE_COVERAGE", "/readingV2/chain/format", "Bind each literal side once to an existing next read.");
                }
            return new(output, key, reads[0], reads.Skip(1).Select((meaning, i) => new PlanningReadDependency(meaning,
                sides.GetValueOrDefault((i + 2, "prefix"), ""), sides.GetValueOrDefault((i + 2, "suffix"), ""))).ToList());
        }
        string Citation(string role, JsonNode reference)
        {
            if (legacy && reference is JsonObject range)
            {
                var value = PlanningSourceFragments.Select(page, issued, range);
                claims.Add(new(role, value, range["from"]!.GetValue<int>(), range["through"]!.GetValue<int>()));
                return value;
            }
            var (text, from, through) = PlanningSourceFragments.Occurrence(page, issued, reference);
            claims.Add(new(role, text, from, through));
            return text;
        }
        string Meaning(JsonNode node)
        {
            var index = context["selectByDescription"]?.GetValue<bool>() == true
                ? Array.FindIndex(meanings, s => s.Operation!.Description == node.GetValue<string>()) + 1 : 0;
            if (index == 0)
                index = legacy ? node.GetValue<int>() : int.Parse(node.ToString().AsSpan(1), System.Globalization.CultureInfo.InvariantCulture);
            if (index <= 0 || index > meanings.Length)
                throw new PlanningConflictException("The selected source meaning was not issued.");
            var item = meanings[index - 1].Operation!;
            origins.Add(new(item.Id, item.Version));
            return item.Description;
        }
    }

    internal static void ProjectIndependent(PlanningSession state, JsonObject context)
    {
        if (State(state).Reading is not { SourceHash: not null } reading ||
            context["verification"] is JsonObject window && window["composition"] is null) return;
        if (reading.SourceHash != SourceHash(state))
            throw new PlanningConflictException("The independent reading belongs to a different source.");
        var plan = state.Construction!.Candidate!.Plan;
        var facts = CompareReading(reading, CurrentBlock(state)?.ReadExpectation, plan,
            id => FindContract(state, id) is { EffectKind: "read" } contract ? TaskOperations.Describe(contract) : null,
            id => FindContract(state, id)?.EffectKind);
        context["independent"] = facts;
        if (state.Construction.Candidate.Reviews.Any(row => row["outcome"]?.ToString() == "challenge" &&
            row["candidateHash"]?.ToString() == state.Construction.Candidate.Hash))
            context["challengeUsed"] = true;
    }

    internal static JsonObject CompareReading(PlanningSourceReading reading, PlanningReadExpectation? primary, TaskPlan plan,
        Func<string, PlanningOperation?> read, Func<string, string?> effect)
    {
        var facts = new JsonObject();
        var conflicts = new JsonArray();
        if (reading.Chain is { } chain)
        {
            facts = CompareObservations(chain, plan, read, reading.Origins.Select(o => o.Operation).ToArray());
            conflicts = facts["conflicts"]!.AsArray();
            if (reading.Origins.Count != plan.Root.Tasks.Count || reading.Origins.Any(o => read(o.Operation)?.Version != o.Version))
                conflicts.Add((JsonNode)JsonValue.Create("observation provenance or version")!);
            if (primary is not null)
                facts["interpretationsDiffer"] = primary.Key != chain.Key || primary.Output != chain.Output ||
                    !primary.Then.Select(l => (l.Prefix, l.Suffix)).SequenceEqual(chain.Then.Select(l => (l.Prefix, l.Suffix)));
        }
        else
        {
            var tasks = TaskPlanRevisions.Tasks(plan).ToArray();
            var values = tasks.SelectMany(TaskPlanCompiler.Values).Concat(plan.Root.Outputs.SelectMany(o => TaskPlanCompiler.Values(o.Value))).ToArray();
            var cited = new JsonArray();
            foreach (var claim in reading.Claims)
            {
                cited.Add((JsonNode)new JsonArray(claim.Role, claim.Text));
                var present = claim.Role switch
                {
                    "condition" => tasks.Any(t => t.Kind == "conditional" || t.Requires is not null || t.Condition is not null),
                    "loop" => tasks.Any(t => t.Kind == "foreach"),
                    "effect" => tasks.Any(t => t.Operation is { } id && effect(id) is not (null or "read" or "pure")),
                    "dependency" => tasks.Any(t => t.DependsOn.Count > 0 || TaskPlanCompiler.Values(t).Any(v => v.Kind == "output")),
                    "transformation" => tasks.Any(t => t.Kind == "transform") || values.Any(v => v.Items.Count > 0),
                    "input" => plan.Inputs.Any(v => v.Name == claim.Text),
                    "return" => plan.Root.Outputs.Any(v => v.Name == claim.Text),
                    "direct_collection" or "intermediate_return" => DirectBindings(plan, read).Any(b => b.Role == claim.Role && b.Name == claim.Text),
                    "literal" or "number" or "identifier" => values.Any(v => v.Kind == "string" && v.Text == claim.Text ||
                        v.Kind == "number" && v.NumberToken?.ToString() == claim.Text),
                    "count" => !int.TryParse(claim.Text, out var n) || tasks.Length == n,
                    _ => true // Semantic limits and rule excerpts still require the global judge.
                };
                if (!present) conflicts.Add((JsonNode)JsonValue.Create(claim.Role)!);
            }
            facts["claims"] = cited;
            facts["conflicts"] = conflicts;
        }
        foreach (var (role, name, task) in DirectBindings(plan, read))
        {
            if (reading.Claims.Any(c => c.Text == name && (c.Role == role || role == "literal" && c.Role == "identifier"))) continue;
            conflicts.Add((JsonNode)JsonValue.Create($"{task}: missing source evidence for {role} {name}")!);
        }
        return facts;
    }
}
