using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class IndependentReadingTests
{
    private static CapabilitySummary Read(string id, string description) =>
        new(id, "directory", id, description, "mcp.call", "read", "v1", Operation: new()
        {
            Id = id, Version = "v1", Description = description,
            Inputs = [new() { Name = "seed", Required = true, Schema = new() { ["type"] = "string" } }],
            Outputs = [new() { Name = "data", Required = true, Schema = new() { ["type"] = "string" } }]
        });

    private static readonly CapabilitySummary[] Directory =
    [
        Read("d1", "Current pier of a ferry"),
        Read("d2", "Previous pier of a ferry"),
        Read("d3", "Supervisor for a pier reference"),
        Read("d4", "Inspector for a pier reference")
    ];
    private const string Original = "Use ferry BX, not ferry AZ. Read its current pier. Prefix the observed pier with + to look up its supervisor. Return only the string chief.";

    private static PlanningSession Fixture(string original)
    {
        var state = CapturedDecisionExecutionTests.Capture(original, 64, 300);
        state.Catalog = new() { AllowedStepTypes = ["mcp.call"] };
        state.Discovery.Pages.Add(new("directory", null, [.. Directory], null));
        state.Construction!.Compact!.Blocks = [new() { ReadExpectation = new("private_output", "private_key", "private_meaning", []) }];
        state.Construction.Compact.Sources.Add(new() { Id = "request:0", Text = original, Version = PlanningGraphCompiler.Fingerprint(original), Indexed = true });
        return state;
    }

    [Theory]
    [InlineData("sound")]
    [InlineData("shared wrong key")]
    [InlineData("two plausible identifiers")]
    [InlineData("previous")]
    [InlineData("same signature")]
    [InlineData("suffix")]
    [InlineData("wrong producer")]
    public void BlindReadingSurvivesRestoreAndCannotApproveMutations(string change)
    {
        var state = Fixture(Original);
        var key = change switch { "shared wrong key" => "ferry BX", "two plausible identifiers" => "AZ", _ => "BX" };
        var first = new PlanTask { Id = "secret_candidate", Operation = change == "previous" ? "d2" : "d1",
            Inputs = [new("seed", new() { Kind = "string", Text = key })] };
        var observation = new TaskValue { Kind = "output", Source = change == "wrong producer" ? "other" : first.Id, Port = "data" };
        var argument = new TaskValue { Kind = "string_operation", Text = "concat",
            Items = [new() { Kind = "string", Text = "+" }, observation] };
        if (change == "suffix") argument.Items.Reverse();
        var last = new PlanTask { Id = "second", Operation = change == "same signature" ? "d4" : "d3", Inputs = [new("seed", argument)] };
        state.Plan = new() { Root = new() { Tasks = [first, last], Outputs = [new("chief", new() { Kind = "output", Source = last.Id, Port = "data" })] } };
        var initial = new PlanningReadExpectation("chief", key, "private_primary", [new("supervisor", "+", "")]);
        state.Construction!.Compact!.Blocks = [new() { ReadExpectation = initial }];
        var issued = PlanningCompactConstruction.IndependentRequest(state)!;
        Assert.DoesNotContain("private_primary", issued.Prompt);
        Assert.DoesNotContain("secret_candidate", issued.Prompt);
        var answer = JsonNode.Parse("""
            {"readingV2":{"chain":{"key":"BX","first":"m1","then":[{"meaning":"m3","prefix":"+","suffix":""}],"output":"chief"}}}
            """)!;
        Assert.Empty(PlanningContractValidation.ValidateInstance(answer, issued.StructuredOutputSchema!));
        PlanningCompactConstruction.AcceptReading(state, issued, answer["readingV2"]!.AsObject());
        var clone = PlannerFixture.Clone(state);
        Assert.Null(PlanningCompactConstruction.IndependentRequest(clone));
        var reading = clone.Construction!.Compact!.Reading!;
        var facts = PlanningCompactConstruction.CompareReading(reading, initial, clone.Plan!,
            id => Directory.Single(d => d.Id == id).Operation, _ => "read");
        var context = new JsonObject { ["independent"] = facts };
        var ok = BusinessReviewProtocolTests.Report("ok");
        Assert.Equal(change == "sound", HybridWorkflowPlanner.TextExpectationsMatch(context, ok));
        Assert.Equal(change == "sound", PlanningContractValidation.ValidateInstance(ok, HybridWorkflowPlanner.ConstructionReviewSchema(context)).Count == 0);
        Assert.Null(clone.ApprovedHash);
    }

    [Theory]
    [InlineData(true, "direct_collection", "stops")]
    [InlineData(false, "literal", "seed")]
    public void AmbiguousDirectBindingsNeedSourceEvidence(bool collection, string role, string quote)
    {
        var state = Fixture("Fetch the itinerary for seed. Return stops.");
        state.Construction!.Compact!.Blocks = [new()];
        var producer = Read("public", "Read itinerary");
        if (collection) producer.Operation!.Outputs[0].Schema["type"] = "array";
        state.Discovery.Pages.Clear();
        state.Discovery.Pages.Add(new("directory", null, [producer], null));
        state.Plan = new() { Root = new()
        {
            Tasks = [new() { Id = "private_name", Operation = "public",
                Inputs = [new("seed", new() { Kind = "string", Text = collection ? "the" : "seed" })] }],
            Outputs = [new("stops", new() { Kind = "output", Source = "private_name", Port = "data" })]
        } };
        var issued = PlanningCompactConstruction.IndependentRequest(state);
        Assert.NotNull(issued);
        Assert.DoesNotContain("private_name", issued.Prompt);
        foreach (var cited in new[] { false, true })
        {
            var claims = new JsonArray();
            if (cited) claims.Add((JsonNode)new JsonObject { ["role"] = role, ["source"] = quote });
            var value = new JsonObject { ["claims"] = claims };
            var result = new JsonObject { ["readingV2"] = value };
            Assert.Empty(PlanningContractValidation.ValidateInstance(result, issued.StructuredOutputSchema!));
            PlanningCompactConstruction.AcceptReading(state, issued, value);
            var facts = PlanningCompactConstruction.CompareReading(state.Construction.Compact.Reading!, null, state.Plan,
                _ => producer.Operation, _ => "read");
            Assert.Equal(cited, facts["conflicts"]!.AsArray().Count == 0);
        }
    }

    [Theory]
    [InlineData("ledger", false)]
    [InlineData("ledgerr", true)]
    [InlineData("leger", true)]
    [InlineData("Ledger", true)]
    [InlineData("runningBalance", false)]
    [InlineData("col", false)]
    public void NearMissesNeedASecondDeclarationInsteadOfSilentRenaming(string chosen, bool check)
    {
        const string text = "Return the account as ledger. Leave the other names alone.";
        Assert.Equal(check, PlanningSourceFragments.NearbyName(text, chosen) is not null);
        Assert.Null(PlanningSourceFragments.NearbyName(text + " Use " + chosen + " as well.", chosen));
    }

    [Theory]
    [InlineData("depth", "string", true)]
    [InlineData("string", "string", false)]
    [InlineData("integer", "integer", false)]
    [InlineData("flag", "boolean", true)]
    public void AmbiguousTypeNamesNeedTheDetailedDeclaration(string name, string kind, bool valid)
    {
        var outputs = new JsonArray(new JsonObject { ["name"] = name, ["type"] = kind });
        var error = Record.Exception(() => HybridWorkflowPlanner.CheckShortOutputNames(outputs, "Return the observed depth."));
        if (valid) Assert.Null(error);
        else Assert.IsType<PlanningResponseException>(error);
        Assert.Equal(name, outputs[0]!["name"]!.ToString());
    }

    [Fact]
    public void IdentityTransferIsExplicitAndSurvivesRestoreWithoutInventingAffixes()
    {
        var state = Fixture("Check pier for ferry LX, then fetch its supervisor unchanged. Return chief.");
        var request = PlanningCompactConstruction.IndependentRequest(state)!;
        var reply = JsonNode.Parse("""
            {"readingV2":{"chain":{"key":"LX","first":"m1","then":[{"meaning":"m3","argument":"unchanged"}],"output":"chief"}}}
            """)!;
        Assert.Empty(PlanningContractValidation.ValidateInstance(reply, request.StructuredOutputSchema!));
        PlanningCompactConstruction.AcceptReading(state, request, reply["readingV2"]!.AsObject());
        var link = Assert.Single(PlannerFixture.Clone(state).Construction!.Compact!.Reading!.Chain!.Then);
        Assert.Equal("", link.Prefix);
        Assert.Equal("", link.Suffix);
        reply["readingV2"]!["chain"]!["then"]![0]!["prefix"] = "LX";
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(reply, request.StructuredOutputSchema!));
    }

    [Fact]
    public void ShortReadNameCannotAbsorbItsTypeLabel()
    {
        var state = Fixture("Read the river for bridge T, then its gauge. Return a string depth.");
        state.Construction!.Compact!.Blocks!.Clear();
        var request = PlanningCompactConstruction.IntentRequest(state, state.Construction.Compact.Sources.Single());
        var reply = JsonNode.Parse("""
            {"intent":{"readChain":{"key":"T","first":"river","then":[{"argument":"unchanged","observation":"gauge"}],"output":"string depth"}}}
            """)!;
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(reply, request.StructuredOutputSchema!));
        reply["intent"]!["readChain"]!["output"] = "depth";
        Assert.Empty(PlanningContractValidation.ValidateInstance(reply, request.StructuredOutputSchema!));
    }

    [Fact]
    public void LargeDirectoryKeepsRelevantReadMeaningsWithoutShowingSelections()
    {
        foreach (var reverse in new[] { true, false })
        {
            var state = Fixture(Original);
            var all = Directory.Concat(Enumerable.Range(0, 40).Select(i => Read("map" + i, "Weather forecast for a district"))).ToList();
            if (reverse) all.Reverse();
            state.Discovery.Pages.Clear();
            state.Discovery.Pages.Add(new("directory", null, all, null));
            var request = PlanningCompactConstruction.IndependentRequest(state)!;
            var context = PlanningRepairPatch.RequestContext(request);
            var meanings = context["meanings"]!.AsArray();
            Assert.InRange(meanings.Count, 2, 8);
            Assert.Contains("Current pier of a ferry", meanings.ToJsonString());
            Assert.Contains("Supervisor for a pier reference", meanings.ToJsonString());
            Assert.DoesNotContain("private", request.Prompt);
            PlanningCompactConstruction.AcceptReading(PlannerFixture.Clone(state), request, new() { ["claims"] = new JsonArray() });
        }
    }

    [Fact]
    public void AConsumedKeyAndItsObservationNeedSeparateDeliveryEvidence()
    {
        var state = Fixture("Read the batch for instrument X, then measure its pitch twice. Return strings low and high.");
        state.Construction!.Compact!.Blocks = [new()];
        var key = new TaskValue { Kind = "output", Source = "internal", Port = "data" };
        var first = new TaskValue { Kind = "output", Source = "one", Port = "data" };
        var plan = new TaskPlan { Root = new()
        {
            Tasks = [new() { Id = "internal", Operation = "d1", Inputs = [new("seed", new() { Kind = "string", Text = "X" })] },
                new() { Id = "one", Operation = "d3", Inputs = [new("seed", key)] }],
            Outputs = [new("low", key), new("high", first)]
        } };
        state.Plan = plan;
        var issued = PlanningCompactConstruction.IndependentRequest(state);
        Assert.NotNull(issued);
        Assert.DoesNotContain("\"internal\"", issued.Prompt);
        bool Clear(params PlanningSourceClaim[] claims) =>
            PlanningCompactConstruction.CompareReading(new("test", null, [], [.. claims]), null, plan,
                id => Directory.Single(d => d.Id == id).Operation, _ => "read")["conflicts"]!.AsArray().Count == 0;
        Assert.False(Clear());
        Assert.False(Clear(new PlanningSourceClaim("return", "low", 1, 1)));
        Assert.True(Clear(new PlanningSourceClaim("intermediate_return", "low", 1, 1)));
        plan.Root.Tasks.Add(new() { Id = "two", Operation = "d3", Inputs = [new("seed", key)], DependsOn = ["one"] });
        plan.Root.Outputs = [new("low", first), new("high", new() { Kind = "output", Source = "two", Port = "data" })];
        Assert.True(Clear());
        Assert.False(Clear(new PlanningSourceClaim("intermediate_return", "low", 1, 1)));
    }

    [Fact]
    public void ADirectoryAloneDoesNotImplyAnExtractedBinding()
    {
        var state = Fixture(Original);
        var original = PlanningCompactConstruction.IndependentRequest(state)!;
        Assert.DoesNotContain("private_key", original.Prompt);
        state.Construction!.Compact!.Blocks = [new()];
        Assert.Null(PlanningCompactConstruction.IndependentRequest(state));
        var literal = new TaskValue { Kind = "string", Text = "BX" };
        state.Plan = new() { Root = new() { Tasks = [new() { Id = "producer", Operation = "d1", Inputs = [new("seed", literal)] }] } };
        Assert.Null(PlanningCompactConstruction.IndependentRequest(state));
        literal.Text = "ferry BX";
        var ambiguous = PlanningCompactConstruction.IndependentRequest(state)!;
        Assert.Equal(original.Prompt, ambiguous.Prompt);
        Assert.True(JsonNode.DeepEquals(original.StructuredOutputSchema, ambiguous.StructuredOutputSchema));
        literal.Text = "ferry";
        Assert.NotNull(PlanningCompactConstruction.IndependentRequest(state));
        state.Diagnostics.Add(new("INDEPENDENT_REFERENCE_INVALID", "/readingV2", "private_failure"));
        var retry = PlanningCompactConstruction.IndependentRequest(state)!;
        Assert.NotEqual(original.Prompt, retry.Prompt);
        Assert.DoesNotContain("private_failure", retry.Prompt);
        Assert.DoesNotContain("producer", retry.Prompt);
    }

    [Fact]
    public void ReconsiderationUsesFullMeaningsWithoutExposingEitherInterpretation()
    {
        var state = Fixture(Original);
        var compact = state.Construction!.Compact!;
        compact.Reading = new(null, new("hidden", "private_key", "private_read", []), [], []);
        var request = PlanningCompactConstruction.IndependentRequest(state)!;
        Assert.DoesNotContain("private", request.Prompt);
        var answer = JsonNode.Parse("""
            {"readingV2":{"chain":{"key":"BX","first":"Current pier of a ferry","then":[{"meaning":"Supervisor for a pier reference","prefix":"+","suffix":""}],"output":"chief"}}}
            """)!;
        Assert.Empty(PlanningContractValidation.ValidateInstance(answer, request.StructuredOutputSchema!));
        PlanningCompactConstruction.AcceptReading(state, request, answer["readingV2"]!.AsObject());
        Assert.Equal(["d1", "d3"], compact.Reading.Origins.Select(o => o.Operation));
        Assert.Null(PlanningCompactConstruction.IndependentRequest(PlannerFixture.Clone(state)));
    }

    [Fact]
    public void PreviouslyIssuedPositionBasedCitationsRetainTheirMeaning()
    {
        var state = Fixture(Original);
        var issued = PlanningCompactConstruction.IndependentRequest(state)!;
        var reading = JsonNode.Parse("""
            {"chain":{"key":"BX","reads":["m1","m3"],"format":[{"beforeRead":2,"side":"prefix","literal":"+"}],"output":"chief"}}
            """)!.AsObject();
        PlanningCompactConstruction.AcceptReading(state, issued, reading);
        var link = Assert.Single(PlannerFixture.Clone(state).Construction!.Compact!.Reading!.Chain!.Then);
        Assert.Equal("+", link.Prefix);
        Assert.Equal("", link.Suffix);
    }

    [Theory]
    [InlineData("Consult the current tariff for tram TZ-08. Pass it to the pricing desk and return fare.", "TZ-08", "TZ")]
    [InlineData("Avec le rayon M_81, lire le code puis le tarif. Renvoyer prix.", "M_81", "81")]
    [InlineData("For plate U2.61 use the current mount to fetch its range. Return width.", "U2.61", "61")]
    public void IndependentMenuPreservesPunctuatedIdentifiersAcrossDirectoryOrders(string prompt, string key, string part)
    {
        foreach (var reverse in new[] { false, true })
        {
            var state = Fixture(prompt);
            var source = state.Construction!.Compact!.Sources.Single();
            var issued = PlanningCompactConstruction.ReadingRequest(state, source, reverse ? [.. Directory.Reverse()] : Directory)!;
            var options = issued.StructuredOutputSchema!["properties"]!["readingV2"]!["anyOf"]!.AsArray()
                .Single(x => x!["properties"]!["chain"] is not null)!["properties"]!["chain"]!["properties"]!["key"]!["anyOf"]![0]!["enum"]!;
            var menu = options.AsArray().Select(v => v!.ToString()).ToArray();
            Assert.Contains(key, menu);
            Assert.DoesNotContain(part, menu);
            Assert.DoesNotContain("private_key", issued.Prompt);
        }
    }

    [Fact]
    public void SuppliedInputsAndAcquirableReadsPrecedeAnyQuestion()
    {
        var state = Fixture("Use the archipelago directory to read the current harbour for island ABC. Pass that harbour to the tide register. Return tide.");
        state.Construction!.Compact!.Blocks!.Clear();
        var request = PlanningCompactConstruction.IntentRequest(state, state.Construction.Compact.Sources.Single());
        var choices = request.StructuredOutputSchema!["properties"]!["intent"]!["anyOf"]!.AsArray();
        Assert.NotNull(choices[0]!["properties"]!["singleBlock"]);
        Assert.Contains(choices, x => x!["properties"]!["readChain"] is not null);
        Assert.Contains(choices, x => x!["properties"]!["index"]?["enum"]?.AsArray().Any(v => v!.ToString() == "clarification") == true);
    }

    [Fact]
    public void MultipartKeyKeepsTheEntireSelectedOccurrence()
    {
        var state = Fixture("Use A-É / 9 again after A-É / 9 and return chief.");
        var request = PlanningCompactConstruction.IndependentRequest(state)!;
        var response = JsonNode.Parse("""
            {"readingV2":{"chain":{"key":{"quote":"A-É / 9","occurrence":2},"first":"m1","then":[{"meaning":"m3","prefix":"","suffix":""}],"output":"chief"}}}
            """)!;
        Assert.Empty(PlanningContractValidation.ValidateInstance(response, request.StructuredOutputSchema!));
        PlanningCompactConstruction.AcceptReading(state, request, response["readingV2"]!.AsObject());
        var reading = PlannerFixture.Clone(state).Construction!.Compact!.Reading!;
        Assert.Equal("A-É / 9", reading.Chain!.Key);
        Assert.Equal(state.Request.Prompt.LastIndexOf("A-É / 9", StringComparison.Ordinal) + 1, Assert.Single(reading.Claims).From);
    }

    [Fact]
    public void WhitespaceAloneCanBeTheCitedSeparator()
    {
        var state = Fixture("Separate with «  ».");
        var request = PlanningCompactConstruction.IndependentRequest(state)!;
        var response = JsonNode.Parse("""{"readingV2":{"claims":[{"role":"literal","source":"  "}]}}""")!;
        Assert.Empty(PlanningContractValidation.ValidateInstance(response, request.StructuredOutputSchema!));
        PlanningCompactConstruction.AcceptReading(state, request, response["readingV2"]!.AsObject());
        Assert.Equal("  ", Assert.Single(state.Construction!.Compact!.Reading!.Claims).Text);
    }

    [Fact]
    public void SupersededMetadataAndLaterRevisionsCannotSupplyOldClaims()
    {
        var state = Fixture(Original);
        var issued = PlanningCompactConstruction.IndependentRequest(state)!;
        var response = JsonNode.Parse("""{"claims":[{"role":"identifier","source":"BX"}]}""")!.AsObject();
        var changed = PlannerFixture.Clone(state);
        changed.Discovery.Pages[0].Capabilities[0].Operation!.Description = "A different observation.";
        Assert.Throws<PlanningConflictException>(() => PlanningCompactConstruction.AcceptReading(changed, issued, response));
        PlanningCompactConstruction.AcceptReading(state, issued, response);
        Assert.NotNull(state.Construction!.Compact!.Reading!.SourceHash);
        state.Request.Prompt += " Use another result.";
        PlanningCompactConstruction.InitializeSources(state);
        Assert.Null(state.Construction.Compact.Reading.SourceHash);
        Assert.Empty(state.Construction.Compact.Reading.Claims);
        Assert.Throws<PlanningConflictException>(() => PlanningCompactConstruction.AcceptReading(state, issued, response));
    }

    [Fact]
    public void ExactRangesKeepRepeatedGraphemesWhitespaceAndCase()
    {
        const string text = "é  BX!\r\nBX 🦊e\u0301";
        var page = new PlanningConstructionSource { Id = "q", Version = PlanningGraphCompiler.Fingerprint(text), Text = text };
        var issued = JsonNode.Parse(PlanningSourceFragments.ReferencePage(page).ToJsonString())!.AsObject();
        var rows = issued["fragmentsV1"]!.AsArray();
        JsonObject Range(int a, int b) => new() { ["from"] = a, ["through"] = b };
        Assert.Equal(text, PlanningSourceFragments.Select(page, issued, Range(1, rows.Count)));
        Assert.Equal("BX!\r\nBX", PlanningSourceFragments.Select(page, issued, Range(3, 6)));
        foreach (var range in new[] { Range(1, 0), Range(0, 1), Range(2, 1), Range(1, rows.Count + 1) })
            Assert.Throws<PlanningResponseException>(() => PlanningSourceFragments.Select(page, issued, range));
        foreach (var field in new[] { "version", "id", "continuationOf" })
        {
            var changed = issued.DeepClone().AsObject();
            changed[field] = "other";
            Assert.Throws<PlanningConflictException>(() => PlanningSourceFragments.Select(page, changed, Range(1, 1)));
        }
        Assert.Throws<PlanningResponseException>(() => PlanningSourceFragments.Occurrence(page, issued, JsonValue.Create("BX")!));
        var selected = PlanningSourceFragments.Occurrence(page, issued, new JsonObject { ["quote"] = "BX", ["occurrence"] = 2 });
        Assert.Equal(9, selected.From);
        Assert.Equal("BX", selected.Text);
        rows[5]![0] = 3;
        Assert.Throws<PlanningConflictException>(() => PlanningSourceFragments.Select(page, issued, Range(3, 3)));
    }

    [Theory]
    [InlineData("  ", false)]
    [InlineData("", false)]
    [InlineData("\n  May I use Île de Ré?\n", true)]
    [InlineData("AB12", true)]
    public void FullMatchAndSubstringValidatorsAgreeOnNonblankText(string value, bool expected)
    {
        var schema = PlanningSchemas.Nonblank();
        var pattern = schema["pattern"]!.ToString();
        Assert.Equal(expected, System.Text.RegularExpressions.Regex.IsMatch(value, pattern));
        Assert.Equal(expected, System.Text.RegularExpressions.Regex.IsMatch(value, @"\A(?:" + pattern + @")\z"));
    }

    // Optional private export/replay. This test never contacts a model. Both
    // policies reuse identical receipts and differ only in which inputs trigger a read.
    [Theory]
    [InlineData("harbor", Original, "AZ", "d1", "d3", "+", "")]
    [InlineData("pier", "Find the current pier for ferry M7. Use that pier unchanged to read its supervisor. Return only the string chief.", "M7", "d2", "d3", "", "")]
    [InlineData("staff", "Lis le quai actuel du ferry WT puis son responsable avec ce quai inchangé. Renvoie uniquement la chaîne chief.", "WT", "d1", "d4", "", "")]
    [InlineData("mark", "Read the current pier of ferry RB. Append ! to the observed pier to look up its supervisor. Return just the string chief.", "RB", "d1", "d3", "!", "")]
    [InlineData("plain", "Return the exact string «sky» as chief.", "sea", null, null, "", "")]
    [InlineData("constant", "Renvoie la chaîne «lune» telle quelle sous le nom chief.", "soleil", null, null, "", "")]
    public void DevelopmentReadingCosts(string id, string original, string wrongKey, string? first, string? second, string prefix, string suffix)
    {
        var state = Fixture(original);
        if (first is null) state.Discovery.Pages.Clear();
        var page = state.Construction!.Compact!.Sources.Single();
        var targeted = PlanningCompactConstruction.IndependentRequest(state) is not null;
        Assert.Equal(first is not null, targeted);
        var request = PlanningCompactConstruction.ReadingRequest(state, page, targeted ? Directory : [])!;
        var wire = PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.IntentPurpose, request.Prompt,
            request.StructuredOutputSchema!.AsObject());
        Assert.Empty(PlanningContractValidation.ValidateSchema(wire.StructuredOutputSchema!, true));
        var estimate = ModelRequestAdmission.EstimateTokens(wire);
        var plain = PlanningRepairPatch.RequestContext(wire);
        plain["sourcePage"]!.AsObject().Remove(PlanningSourceFragments.Field);
        plain["sourcePage"]!["text"] = original;
        var plainPrompt = wire.Prompt[..(wire.Prompt.LastIndexOf("\n{", StringComparison.Ordinal) + 1)] + PlanningJsonTransport.Prompt(plain);
        var overhead = estimate - ModelRequestAdmission.EstimateTokens(
            PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.IntentPurpose, plainPrompt,
                request.StructuredOutputSchema!.AsObject()));
        Assert.InRange(estimate, 1, 6000);
        Assert.True(overhead > 0);
        if (Environment.GetEnvironmentVariable("GNOUGO_READING_EXPERIMENT") is not { Length: > 0 } directory) return;
        var file = Path.Combine(directory, id + ".request");
        var data = System.Text.Json.JsonSerializer.Serialize(new { wire.Prompt, wire.StructuredOutputSchema, wire.MaxTokens,
            estimate, overhead, targeted });
        if (!File.Exists(file)) File.WriteAllText(file, data);
        Assert.Equal(data, File.ReadAllText(file));
        foreach (var path in System.IO.Directory.EnumerateFiles(directory, id + ".*.answer"))
        {
            var answer = JsonNode.Parse(File.ReadAllText(path))!;
            var result = "unusable";
            var restored = PlannerFixture.Clone(state);
            if (PlanningContractValidation.ValidateInstance(answer, wire.StructuredOutputSchema!).Count == 0 &&
                answer["readingV2"] is JsonObject reading && reading["clarifications"] is null)
            {
                try
                {
                    PlanningCompactConstruction.AcceptReading(restored, wire, reading);
                    var parsed = restored.Construction!.Compact!.Reading!;
                    var wrong = Plan(wrongKey, first, second, prefix, suffix);
                    var correct = id switch
                    {
                        "harbor" => Plan("BX", "d1", "d3", "+", ""),
                        "pier" => Plan("M7", "d1", "d3", "", ""),
                        "staff" => Plan("WT", "d1", "d3", "", ""),
                        "mark" => Plan("RB", "d1", "d3", "", "!"),
                        "plain" => Plan("sky", null, null, "", ""),
                        _ => Plan("lune", null, null, "", "")
                    };
                    bool Blocked(TaskPlan plan) => PlanningCompactConstruction.CompareReading(parsed, null, plan,
                        op => Directory.Single(d => d.Id == op).Operation, _ => "read")["conflicts"]!.AsArray().Count > 0;
                    result = Blocked(correct) ? "rejects_valid" : Blocked(wrong) ? "discriminates" : "misses";
                }
                catch (PlanningResponseException) { }
            }
            TestContext.Current.TestOutputHelper!.WriteLine($"READING {Path.GetFileName(path)} {result}");
        }

        static TaskPlan Plan(string key, string? first, string? second, string prefix, string suffix)
        {
            var value = new TaskValue { Kind = "string", Text = key };
            var plan = new TaskPlan();
            if (first is not null)
            {
                var items = new List<TaskValue>();
                if (prefix != "") items.Add(new() { Kind = "string", Text = prefix });
                items.Add(new() { Kind = "output", Source = "r", Port = "data" });
                if (suffix != "") items.Add(new() { Kind = "string", Text = suffix });
                var arg = items.Count == 1 ? items[0] : new TaskValue { Kind = "string_operation", Text = "concat", Items = items };
                plan.Root.Tasks.Add(new() { Id = "r", Operation = first, Inputs = [new("seed", value)] });
                plan.Root.Tasks.Add(new() { Id = "s", Operation = second, Inputs = [new("seed", arg)] });
                value = new() { Kind = "output", Source = "s", Port = "data" };
            }
            plan.Root.Outputs.Add(new("chief", value));
            return plan;
        }
    }
}
