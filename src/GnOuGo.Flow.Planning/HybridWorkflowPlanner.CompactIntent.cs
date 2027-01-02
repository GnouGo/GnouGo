using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning;

public sealed partial class HybridWorkflowPlanner
{
    private static PlanningRequirements CloneConstructionRequirements(PlanningSession state) => state.Requirements is null
        ? new PlanningRequirements { Summary = state.Request.Prompt, Inputs = state.Plan is null ? [] : PlanningConstruction.Clone(state.Plan).Inputs, Outputs = [] }
        : JsonSerializer.Deserialize(JsonSerializer.Serialize(state.Requirements, PlanningJsonContext.Default.PlanningRequirements),
            PlanningJsonContext.Default.PlanningRequirements)!;

    private static bool CitesCount(string original, string quote, string number)
    {
        if (!quote.Any(char.IsLetter)) return false;
        // Check the whole numeric token in the original, including a boundary
        // outside the cited range. The meaning of the quote stays with review.
        var start = original.IndexOf(quote, StringComparison.Ordinal);
        if (start < 0) return false;
        var end = start + quote.Length;
        for (var i = start; i + number.Length <= end; i++)
            if ((i == 0 || !char.IsLetterOrDigit(original[i - 1])) &&
                original.AsSpan(i).StartsWith(number, StringComparison.Ordinal) &&
                (i + number.Length == original.Length || !char.IsLetterOrDigit(original[i + number.Length]))) return true;
        return false;
    }

    internal static void NormalizeCount(JsonObject simple, string original)
    {
        // Pending calls retain their issued schema, including the earlier
        // nested citation and the original integer-only declaration.
        if (simple["exactSteps"] is JsonObject declaration)
        {
            simple["sourceQuote"] = declaration["sourceQuote"]?.DeepClone();
            simple["exactSteps"] = declaration["distinctTasks"]!.DeepClone();
        }
        if (simple.TryGetPropertyValue("sourceQuote", out var quote) &&
            (simple["exactSteps"] is JsonValue count
                ? quote is null || !CitesCount(original, quote.GetValue<string>(), count.GetValue<int>().ToString(System.Globalization.CultureInfo.InvariantCulture))
                : quote is not null))
            PlanningConstruction.Fail("CONSTRUCTION_COUNT_EVIDENCE", "/intent/singleBlock/exactSteps",
                "Cite the exact original count of recorded tasks. Use null for both fields for data quantities.");
    }

    internal static void CheckShortOutputNames(JsonArray outputs, string original)
    {
        foreach (var output in outputs)
        {
            var name = output!["name"]!.ToString();
            if (string.Equals(name, output["type"]!.ToString(), StringComparison.OrdinalIgnoreCase))
                PlanningConstruction.Fail("CONSTRUCTION_SOURCE_COVERAGE", "/intent/outputs",
                    "The caller output name repeats its type. Verify the public name. Use detailed indexing if the name really is the type.");
            if (PlanningSourceFragments.NearbyName(original, name) is { } alternative)
                PlanningConstruction.Fail("CONSTRUCTION_SOURCE_COVERAGE", "/intent/outputs",
                    $"Check caller output spelling against the original token {JsonSerializer.Serialize(alternative, PlanningJsonContext.Default.String)}. Use detailed indexing to declare a distinct name.");
        }
    }

    private static async Task IndexConstructionIntentAsync(PlanningSession state, IPlanningRuntime runtime,
        PlanningConstructionSource source, CancellationToken ct)
    {
        using var correction = new PlanningCorrectionAttempt(state, state.Diagnostics.Any(d => d.Required));
        var (response, issued) = await CompactCallAsync(state, runtime, PlanningCompactConstruction.IntentPurpose,
            () => PlanningCompactConstruction.IntentRequest(state, source,
                offerReads: runtime.Capabilities is not Capabilities.CapabilityDiscovery { HasMcpSources: false }), ct, correction);
        var selected = ConstructionDecisionActions.Selected(issued.StructuredOutputSchema!, response);
        response = response["intent"] ?? response;
        if (selected == ConstructionAction.ReadEvidence && response["evidenceRequests"] is JsonArray evidence)
        {
            PlanningConstruction.LoadEvidence(state, evidence.Select(item => item!.ToString()).ToList(), followup: next =>
            {
                var request = PlanningCompactConstruction.IntentRequest(next, PlanningCompactConstruction.State(next).Sources.Single(s => s.Id == source.Id));
                return PlanningModelCalls.PrepareRequest(next, PlanningCompactConstruction.IntentPurpose,
                    request.Prompt, request.StructuredOutputSchema!.AsObject());
            }, purpose: PlanningCompactConstruction.IntentPurpose);
            correction.EvidenceAccepted();
            return;
        }
        if (response["clarifications"] is JsonArray questions)
        {
            var parsed = questions.Deserialize(PlanningJsonContext.Default.ListPlanningQuestion)!;
            PlanningClarifications.Suspend(state, parsed); state.PendingQuestions = parsed; state.Status = PlanningStatus.Clarification;
            correction.EvidenceAccepted();
            return;
        }
        if (response["index"] is not null) return;
        var singleBlock = response["singleBlock"] ?? response["parameterizedBlock"];
        PlanningReadExpectation? expectation = null;
        if (response["readChain"] is JsonObject roles)
        {
            expectation = PlanningCompactConstruction.ReadExpectation(roles, source.Text);
            singleBlock = new JsonObject { ["outputs"] = new JsonArray(new JsonObject
                { ["name"] = roles["output"]!.DeepClone(), ["type"] = "string" }) };
        }
        if (singleBlock is JsonObject simple && simple["block"] is null)
        {
            if (PlanningRepairPatch.RequestContext(issued)["verifyNames"]?.GetValue<bool>() == true)
                CheckShortOutputNames(simple["outputs"]!.AsArray(), source.Text);
            NormalizeCount(simple, source.Text);
            simple.TryAdd("inputs", new JsonArray());
            foreach (var field in new[] { "inputs", "outputs" })
                foreach (var item in simple[field]!.AsArray())
                {
                    var kind = item!["type"]!.ToString();
                    item["type"] = kind.EndsWith("[]", StringComparison.Ordinal)
                        ? new JsonObject { ["kind"] = "array", ["nullable"] = false,
                            ["items"] = new JsonObject { ["kind"] = kind[..^2], ["nullable"] = false } }
                        : new JsonObject { ["kind"] = kind, ["nullable"] = false };
                    item["required"] = true;
                }
            simple["block"] = new JsonObject
            {
                ["objective"] = source.Text, ["exactSteps"] = simple["exactSteps"]?.DeepClone(), ["requirementIds"] = new JsonArray("req_0"),
                ["informationNeeds"] = new JsonArray(), ["dependencies"] = new JsonArray(),
                ["expectedResults"] = simple["outputs"] is JsonArray { Count: > 0 } returns
                    ? new JsonArray(returns.Select(item => item!["name"]!.DeepClone()).ToArray()) : new JsonArray("Delivery specified in the objective"),
                ["successCriteria"] = new JsonArray("All clauses of the original objective, including its restrictions")
            };
        }
        var clauses = singleBlock is null ? response["clauses"]!.AsArray() : new JsonArray(new JsonObject
        {
            ["text"] = source.Text, ["kind"] = "requirement", ["inputs"] = singleBlock["inputs"]!.DeepClone(),
            ["outputs"] = singleBlock["outputs"]!.DeepClone()
        });
        if (PlanningSessionCreation.CompactWire(state))
        {
            var page = PlanningRepairPatch.RequestContext(issued)["sources"]![0]!.AsObject();
            if (page[PlanningSourceFragments.Field] is null && (page["id"]?.ToString() != source.Id ||
                page["version"]?.ToString() != source.Version || page["text"]?.ToString() != source.Text ||
                page["continuationOf"]?.ToString() != source.ContinuationOf || source.Version != PlanningGraphCompiler.Fingerprint(source.Text)))
                throw new PlanningConflictException("The selected source differs from the issued original.");
            if (singleBlock?["numberRole"]?.ToString() == "distinct_recorded_tasks")
            {
                if (page["singleNumber"] is not JsonValue literal || !literal.TryGetValue<string>(out var token) ||
                    !int.TryParse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count) ||
                    count <= 0 || !CitesCount(source.Text, source.Text, token))
                    throw new PlanningConflictException("The selected number differs from the issued original.");
                singleBlock["block"]!["exactSteps"] = count;
            }
            if (page[PlanningSourceFragments.Field] is JsonArray fragments)
            {
                if (singleBlock is not null) clauses[0]!["through"] = fragments.Count;
                PlanningSourceFragments.Resolve(source, page, clauses, response["remainder"] as JsonObject);
                if (singleBlock?["exactStepsFrom"] is JsonValue choice)
                {
                    var selectedCount = PlanningSourceFragments.CountSources(fragments).SingleOrDefault(c => c.Id == choice.GetValue<string>());
                    if (selectedCount.Count <= 0)
                        throw new PlanningConflictException("The selected count is absent from the issued source.");
                    singleBlock["block"]!["exactSteps"] = selectedCount.Count;
                }
            }
        }
        // Preserve the interpretation separately. All specific roles have
        // exactly the same authority and coverage rules as a requirement.
        foreach (var item in clauses.OfType<JsonObject>())
            if (item["kind"]!.ToString() is not ("global" or "requirement"))
            {
                item["role"] = item["kind"]!.DeepClone();
                item["kind"] = "requirement";
            }
        if (string.Concat(clauses.Select(clause => clause!["text"]!.ToString())) != source.Text)
            PlanningConstruction.Fail("CONSTRUCTION_SOURCE_COVERAGE", "/clauses", "Verbatim clauses must cover the entire exact original source, in order, without omissions or duplication.");
        if (clauses.Any(clause => clause!["kind"]!.ToString() == "requirement" && string.IsNullOrWhiteSpace(clause["text"]!.ToString())))
            PlanningConstruction.Fail("REQUIREMENTS_INVALID", "/clauses", "Whitespace cannot be a business requirement.");
        ExpandFixedInterfaceReferences(clauses, issued!);
        var next = PlanningCompactConstruction.CloneTransitionState(state);
        var compact = PlanningCompactConstruction.State(next);
        var original = compact.Sources.Single(s => s.Id == source.Id && s.Version == source.Version);
        if (source.ContinuationOf is not null && compact.Sources.Last(s => s.Id.StartsWith(source.ContinuationOf + ":clause:", StringComparison.Ordinal)).Kind != clauses[0]!["kind"]!.ToString())
            PlanningConstruction.Fail("CONSTRUCTION_CONTINUATION_KIND", "/clauses/0/kind", "The continued clause must retain its preceding requirement or global classification.");
        next.Requirements ??= CloneConstructionRequirements(next);
        for (var index = 0; index < clauses.Count; index++)
        {
            var clause = clauses[index]!;
            // Reuse the existing interface compiler preflight before committing any source progress.
            next.Requirements = ReadConstructionInterfaces(next, clause, source.Kind);
            var text = clause["text"]!.ToString(); var kind = clause["kind"]!.ToString(); var id = source.Id + ":clause:" + index;
            compact.Sources.Add(new() { Id = id, Version = PlanningGraphCompiler.Fingerprint(text), Text = text, Kind = kind, Role = clause["role"]?.ToString(), Indexed = true,
                Inputs = clause["inputs"]!.Deserialize(PlanningJsonContext.Default.ListTaskInput)!,
                Outputs = clause["outputs"]!.Deserialize(PlanningJsonContext.Default.ListTaskInput)! });
            if (kind == "global") compact.GlobalSourceIds.Add(id);
            else
            {
                var number = compact.RequirementSources.Count;
                while (compact.RequirementSources.ContainsKey("req_" + number)) number++;
                var requirement = "req_" + number;
                next.Requirements.Outcomes.Add(new(requirement, text));
                compact.RequirementSources.Add(requirement, [id]);
                next.Construction!.Requirements.Add(new() { Id = requirement });
            }
        }
        PlanningCompactConstruction.MergeContinuation(next, original);
        original.Indexed = true;
        next.Diagnostics.Clear();
        if (singleBlock is not null) PlanningCompactConstruction.SelectBlock(next, singleBlock["block"]!);
        if (expectation is not null) PlanningCompactConstruction.CurrentBlock(next)!.ReadExpectation = expectation;
        if (next.Construction!.Candidate is { } candidate && compact.Sources.All(s => s.Indexed))
        {
            candidate.BusinessReviewed = false;
            if (source.Kind != "answer_page" || !PlanningCompactConstruction.ReopenClosureForAnswer(next))
                await ValidateConstructionCandidateAsync(next, runtime, ct);
        }
        state.Requirements = next.Requirements;
        state.Construction = next.Construction;
        state.Diagnostics = next.Diagnostics;
        state.Phase = next.Phase;
    }

    private static void ExpandFixedInterfaceReferences(JsonArray clauses, LLMRequest issued)
    {
        // A previously issued request can carry an older prompt and complete declarations.
        if (!clauses.Any(clause => new[] { "inputs", "outputs" }.Any(field =>
                clause![field]!.AsArray().Any(item => item is JsonObject { Count: 1 } row && row["name"] is not null)))) return;
        var context = JsonNode.Parse(issued.Prompt[(issued.Prompt.LastIndexOf('\n') + 1)..])!;
        if (context["fixedInterfaceReferences"]?.GetValue<bool>() != true) return;
        foreach (var (field, directory) in new[] { ("inputs", "existingInputs"), ("outputs", "existingOutputs") })
        {
            var accepted = context[directory]!.AsArray().ToDictionary(item => item!["name"]!.GetValue<string>(), StringComparer.Ordinal);
            foreach (var clause in clauses)
            {
                var references = clause![field]!.AsArray();
                for (var index = 0; index < references.Count; index++)
                {
                    if (references[index] is not JsonObject { Count: 1 } reference || reference["name"]?.GetValue<string>() is not { } name ||
                        !accepted.TryGetValue(name, out var original))
                        throw new PlanningConflictException("An interface reference must identify a declaration in the issued intent request.");
                    references[index] = original!.DeepClone();
                }
            }
        }
    }

}
