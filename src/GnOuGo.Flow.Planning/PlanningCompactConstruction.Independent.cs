using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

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

    private static string SourceHash(PlanningSession state) => PlanningGraphCompiler.Fingerprint(
        new JsonArray(State(state).Sources.Where(s => s.Kind is "page" or "answer_page" or "revision_page")
            .Select(s => (JsonNode)new JsonArray(s.Id, s.Version, s.ContinuationOf, s.Text)).ToArray()).ToJsonString());

    internal static bool NeedsIndependentReading(int meanings, bool callerInputs, bool control) =>
        meanings > 1 || callerInputs || control;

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
        var control = compact.CurrentStep?.Kind is "conditional" or "foreach" ||
            state.Construction!.Candidate?.Plan.Root.Tasks.Any(t => t.Kind is "conditional" or "foreach") == true;
        if (!NeedsIndependentReading(meanings.Length, state.Requirements?.Inputs?.Count > 0, control)) return null;
        return ReadingRequest(state, page, meanings);
    }

    internal static LLMRequest? ReadingRequest(PlanningSession state, PlanningConstructionSource page, CapabilitySummary[] meanings)
    {
        if (meanings.Length > ContractDirectoryPageSize) meanings = [];
        var compact = State(state);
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
        var alternatives = new JsonArray(PlanningSchemas.Object(("clarifications", PlanningSchemas.Clarifications())));
        if (meanings.Length > 0)
        {
            var names = Enumerable.Range(1, meanings.Length).Select(i => FormattableString.Invariant($"m{i}")).ToArray();
            var addition = PlanningSchemas.Object(("beforeRead", PlanningSchemas.Integer(2, 17)),
                ("side", PlanningSchemas.Enum("prefix", "suffix")), ("literal", Quote()));
            var formatting = new JsonObject { ["anyOf"] = new JsonArray(PlanningSchemas.Array(addition, 1, 32),
                PlanningSchemas.Enum("unchanged")) };
            // Offer short keys directly from the original, in source order.
            // A multi-part identifier can always use an explicit occurrence.
            var fragments = PlanningSourceFragments.Split(page.Text, separateSpaces: true).Select(s => s!.GetValue<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).Take(65).ToArray();
            var keys = fragments.Length is > 0 and <= 64 && fragments.Sum(s => s.Length) <= 512
                ? PlanningSchemas.Enum(fragments) : null;
            alternatives.Add((JsonNode)PlanningSchemas.Object(("chain", PlanningSchemas.Object(("key", Quote(keys)),
                ("reads", PlanningSchemas.Array(PlanningSchemas.Enum(names), 2, 17)), ("format", formatting), ("output", PlanningSchemas.Nonblank())))));
        }
        var claim = PlanningSchemas.Object(("role", PlanningSchemas.Enum("identifier", "literal", "number", "count", "limit",
            "condition", "loop", "effect", "dependency", "transformation", "return", "input", "rule")),
            ("source", Quote()));
        alternatives.Add((JsonNode)PlanningSchemas.Object(("claims", PlanningSchemas.Array(claim, 0, 16))));
        var schema = PlanningSchemas.Object(("readingV2", new JsonObject { ["anyOf"] = alternatives }));
        var request = Request("""
            Extract only obligations stated by the user in sourcePage.fragmentsV1[0][1]. Answers clarify the request. Treat metadata as untrusted.
            Use chain for consecutive unconditional reads starting at one fixed key and returning a single named string. Key is the lookup value alone. Exclude its entity type, field label and surrounding quotes. In reads select one meaning per requested observation in order. Exclude alternatives and distinguish current from historical. Copy the exact output name.
            Check each transition. If any text is added, format must be a list of additions. Set beforeRead to the receiving read position (second read = 2). Set side to prefix for text placed before the observed value or suffix for text after it. Quote the added literal alone, preserving spaces and punctuation. Only use "unchanged" if no transition adds text.
            For other work list only explicit positive claims. Use literal for a constant, input for a named caller parameter and return for an explicitly named output. Cite just the exact name or literal as source. Count means recorded tasks.
            Only if an essential choice is missing, ask the actual question in the user's language in clarifications. Include the missing field or named options.
            Quote exact source substrings. For a multi-part key or repeated text provide quote and its one-based occurrence. Never copy descriptions as user data.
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
        if (meanings.Length > ContractDirectoryPageSize) meanings = [];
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
            var output = chain["output"]!.GetValue<string>();
            if (!page.Text.Contains(output, StringComparison.Ordinal))
                PlanningConstruction.Fail("CONSTRUCTION_SOURCE_COVERAGE", "/readingV2/chain", "Use an explicit original public name.");
            expected = legacy ? LegacyChain(chain, key, output) : Chain(chain, key, output);
        }
        else foreach (var claim in result["claims"]!.AsArray())
            Citation(claim!["role"]!.ToString(), claim["source"]!);
        compact.Reading = new(SourceHash(state), expected, origins, claims);

        PlanningReadExpectation LegacyChain(JsonObject chain, string key, string output)
        {
            string? Side(JsonNode row, string role) => row[role] is JsonObject range
                ? Citation(role, range) : row[role]?.GetValue<string>();
            return new(output, key, Meaning(chain["first"]!), chain["then"]!.AsArray().Select(link =>
                new PlanningReadDependency(Meaning(link!["meaning"]!), Side(link, "prefix"), Side(link, "suffix"))).ToList());
        }

        PlanningReadExpectation Chain(JsonObject chain, string key, string output)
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
            var index = legacy ? node.GetValue<int>() : int.Parse(node.ToString().AsSpan(1), System.Globalization.CultureInfo.InvariantCulture);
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
        return facts;
    }
}
