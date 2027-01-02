using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Planning.Examples;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class CompactIntentIndexingTests
{
    private const string Objective = "Accept required text named query without a default. Write the local report. Return its path as reportPath.";
    private static PlanningSession Fresh(string prompt = Objective) => PlannerFixture.Capture(new()
    { Request = new() { TenantId = "combined-intent", Prompt = prompt, Options = new() { ["automatic_correction"] = true } } });
    private static JsonObject Context(LLMRequest request) => JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!.AsObject();
    private static JsonArray Declarations(params TaskInput[] declarations) => JsonSerializer.SerializeToNode(declarations.ToList(), PlanningJsonContext.Default.ListTaskInput)!.AsArray();
    private static JsonObject Index(LLMRequest request) => CurrentPlanningFixture.Intent(Context(request),
        Declarations(new TaskInput() { Name = "query", Type = new() { Kind = "string" } }),
        Declarations(new TaskInput() { Name = "reportPath", Type = new() { Kind = "string" } }));
    private static LLMResponse Wire(LLMRequest request, JsonObject response) => new()
    { Json = PlanningCorpus.Transport(response, request.StructuredOutputSchema!.AsObject(), request.StructuredOutputSchema.AsObject()) };
    private static Task<PlanningSession> Advance(PlanningSession state, TestRuntime runtime) =>
        new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SingleBlockSelectsTheWholeOriginalAtomically(bool valid)
    {
        var runtime = new TestRuntime { Respond = (request, _) => Wire(request, new JsonObject
        {
            ["singleBlock"] = new JsonObject { ["inputs"] = new JsonArray(), ["outputs"] = new JsonArray(),
                ["block"] = new JsonObject { ["objective"] = valid ? "Produce the report." : " ",
                    ["requirementIds"] = new JsonArray("req_0"), ["informationNeeds"] = new JsonArray("Original observations"),
                    ["expectedResults"] = new JsonArray("Delivered report"), ["dependencies"] = new JsonArray(),
                    ["successCriteria"] = new JsonArray("The caller can verify every observation.") } }
        }) };
        var state = PlannerFixture.Clone(await Advance(Fresh(), runtime));
        var compact = state.Construction!.Compact!;
        Assert.Single(runtime.Calls);
        Assert.Empty(state.Construction.Checkpoints);
        Assert.Null(state.ApprovedHash);
        if (valid)
        {
            Assert.Equal(Objective, Assert.Single(state.Requirements!.Outcomes).Description);
            Assert.Equal("req_0", Assert.Single(Assert.Single(compact.Blocks!).RequirementIds));
            Assert.Empty(state.Diagnostics);
        }
        else
        {
            Assert.Empty(compact.Blocks!);
            Assert.All(compact.Sources, source => Assert.False(source.Indexed));
            Assert.Contains(state.Diagnostics, d => d.Code == "CONSTRUCTION_BLOCK_INVALID");
        }
    }

    [Theory]
    [InlineData("Publish the decision. Report the observed measurements.", true)]
    [InlineData("Publish the decision and the observed measurements together.", false)]
    public async Task IntentDistinguishesInformationForTheCallerFromContentDeliveredByAnEffect(string original, bool callerReport)
    {
        var runtime = new TestRuntime { Respond = (request, _) =>
        {
            Assert.Contains("information requested for the caller", request.Prompt, StringComparison.Ordinal);
            Assert.Contains("when its representation is left open", request.Prompt, StringComparison.Ordinal);
            Assert.Contains("delivered by a specified effect", request.Prompt, StringComparison.Ordinal);
            var outputs = callerReport ? Declarations(new TaskInput { Name = "measurements", Type = new() { Kind = "string" } }) : new JsonArray();
            return Wire(request, CurrentPlanningFixture.Intent(Context(request), outputs: outputs));
        } };
        var state = await Advance(Fresh(original), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(original, Assert.Single(state.Requirements!.Outcomes).Description);
        Assert.Equal(callerReport ? new[] { "measurements" } : [], state.Requirements.Outputs!.Select(output => output.Name));
        Assert.Equal(0, runtime.Discoveries);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AcceptedInterfaceNamesResolveToTheIssuedDeclarations(bool link)
    {
        var state = await Advance(Fresh(), new TestRuntime { Respond = (request, _) => Wire(request, Index(request)) });
        state.Plan = new TaskPlan { Inputs = state.Requirements!.Inputs! };
        state.AnswerHistory = [new(2, [new("format", "Which report?", [], null)], [new("format", Text: "Use the existing report.")])];
        var before = JsonSerializer.Serialize(state.Requirements, PlanningJsonContext.Default.PlanningRequirements);
        var runtime = new TestRuntime { Respond = (request, _) =>
        {
            var context = Context(request);
            Assert.True(context["fixedInterfaceReferences"]!.GetValue<bool>());
            var schema = request.StructuredOutputSchema!.AsObject();
            var response = CurrentPlanningFixture.Intent(context);
            var clause = response["clauses"]![0]!;
            if (link)
            {
                clause["inputs"] = new JsonArray(new JsonObject { ["name"] = "query" });
                clause["outputs"] = new JsonArray(new JsonObject { ["name"] = "reportPath" });
            }
            var wire = Wire(request, response);
            Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(wire.Json!, schema));
            var changed = wire.Json!.DeepClone();
            changed["intent"]!["clauses"]![0]!["outputs"] = new JsonArray(new JsonObject { ["name"] = "other" });
            Assert.NotEmpty(PlanningContractValidation.ValidateInstanceFindings(changed, schema));
            changed["intent"]!["clauses"]![0]!["outputs"] = Declarations(new TaskInput { Name = "reportPath", Type = new() { Kind = "number" } });
            Assert.NotEmpty(PlanningContractValidation.ValidateInstanceFindings(changed, schema));
            return wire;
        } };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        var accepted = JsonNode.Parse(before)!;
        Assert.True(JsonNode.DeepEquals(accepted["inputs"], Declarations(state.Requirements!.Inputs!.ToArray())));
        Assert.True(JsonNode.DeepEquals(accepted["outputs"], Declarations(state.Requirements.Outputs!.ToArray())));
        var answer = Assert.Single(state.Construction!.Compact!.Sources, source => source.Id.StartsWith("answer:", StringComparison.Ordinal) && source.Kind == "requirement");
        Assert.True(JsonNode.DeepEquals(link ? accepted["inputs"] : new JsonArray(), Declarations(answer.Inputs!.ToArray())));
        Assert.True(JsonNode.DeepEquals(link ? accepted["outputs"] : new JsonArray(), Declarations(answer.Outputs!.ToArray())));
        Assert.Single(runtime.Calls);
    }

    [Fact]
    public async Task ResumedIntentIndexesTheSourceAndItsAnswerWithTheSamePublicReturn()
    {
        const string original = "Return the observed measurements to the caller.";
        const string question = "What should the returned value be called?";
        const string answer = "Use the public text output named measurements.";
        var state = Fresh(original);
        state.AnswerHistory = [new(2, [new("format", question, [], null)], [new("format", Text: answer)])];
        var runtime = new TestRuntime { Respond = (request, _) =>
        {
            var context = Context(request);
            var current = context["sources"]![0]!["text"]!.ToString();
            var other = Assert.Single(context["originalContext"]!.AsArray())!["text"]!.ToString();
            Assert.Equal(current == original ? question + "\nAnswer: " + answer : original, other);
            Assert.Empty(context["originalDirectory"]!.AsArray());
            var output = new TaskInput { Name = "measurements", Type = new() { Kind = "string" } };
            return Wire(request, CurrentPlanningFixture.Intent(context, outputs: Declarations(output)));
        } };
        state = await Advance(state, runtime);
        state = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal("measurements", Assert.Single(state.Requirements!.Outputs!).Name);
        Assert.True(PlanningCompactConstruction.SourcesComplete(state));
        Assert.Equal(2, state.ModelCalls);
        TestRuntime.Observe(state);
    }

    [Fact]
    public void OversizedAnswerRemainsAvailableAsOriginalEvidence()
    {
        var state = Fresh();
        PlanningCompactConstruction.InitializeSources(state);
        var sources = state.Construction!.Compact!.Sources;
        var original = Assert.Single(sources);
        var text = new string('漢', 12_000);
        var answer = new PlanningConstructionSource { Id = "answer:2:format:0", Kind = "answer_page", Text = text,
            Version = PlanningGraphCompiler.Fingerprint(text) };
        sources.Add(answer);

        var request = PlanningCompactConstruction.IntentRequest(state, original);
        var context = Context(request);
        Assert.Empty(context["originalContext"]!.AsArray());
        Assert.Equal("source:" + answer.Id, Assert.Single(context["originalDirectory"]!.AsArray())!["evidence"]!.ToString());
        Assert.DoesNotContain(text, request.Prompt, StringComparison.Ordinal);
        Assert.Equal(text, answer.Text);
        Assert.False(answer.Indexed);
    }

    [Fact]
    public void DiagnosticIntentRetainsLargeExactDeclarationsAndLiteralDefaults()
    {
        var input = new TaskInput { Name = new string('n', 97), Required = false,
            Type = new() { Kind = "array", Items = new() { Kind = "string" }, MaxItems = 300 },
            Default = new() { Kind = "array", Items = Enumerable.Range(0, 257)
                .Select(index => new TaskValue { Kind = "string", Text = index == 0 ? new string('x', 1001) : index.ToString(System.Globalization.CultureInfo.InvariantCulture) }).ToList() } };
        var inputs = Declarations(Enumerable.Range(0, 17).Select(index => new TaskInput
        { Name = "input_" + index, Type = new() { Kind = "string" } }).Append(input).ToArray());
        var outputs = Declarations(Enumerable.Range(0, 17).Select(index => new TaskInput
        { Name = "output_" + index, Type = new() { Kind = "string" } }).ToArray());
        var source = new PlanningConstructionSource { Text = "Keep every declared caller value and default exactly." };
        var response = new JsonObject { ["evidenceRequests"] = null, ["clarifications"] = null,
            ["clauses"] = new JsonArray(Enumerable.Range(0, 129).Select(index => (JsonNode)new JsonObject
            {
                ["text"] = "Keep.", ["kind"] = "requirement",
                ["inputs"] = index == 0 ? inputs.DeepClone() : new JsonArray(),
                ["outputs"] = index == 0 ? outputs.DeepClone() : new JsonArray()
            }).ToArray()) };
        var strict = PlanningCompactConstruction.IntentSchema(source);
        var diagnostic = PlanningCompactConstruction.IntentSchema(source, diagnostic: true);
        response = PlanningCorpus.Transport(response, diagnostic, diagnostic)!.AsObject();
        Assert.NotEmpty(PlanningContractValidation.ValidateInstanceFindings(response, strict));
        Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(response, diagnostic));
        Assert.Equal(300, TaskPlanCompiler.TypeSchema(input.Type)["maxItems"]!.GetValue<int>());
        response["intent"]!["clauses"]![0]!["inputs"]![0]!["type"]!["kind"] = "invented";
        Assert.NotEmpty(PlanningContractValidation.ValidateInstanceFindings(response, diagnostic));
    }

    [Fact]
    public void DiagnosticIntentEvidenceBatchStillRequiresExactIssuedOriginals()
    {
        var source = new PlanningConstructionSource { Text = "Preserve the exact linked originals." };
        var addresses = Enumerable.Range(0, 9).Select(index => "source:original_" + index).ToArray();
        var intent = new JsonObject { ["evidenceRequests"] = new JsonArray(addresses.Select(address => (JsonNode)JsonValue.Create(address)!).ToArray()) };
        var response = new JsonObject { ["intent"] = intent };
        Assert.NotEmpty(PlanningContractValidation.ValidateInstanceFindings(response, PlanningCompactConstruction.IntentSchema(source, addresses)));
        var diagnostic = PlanningCompactConstruction.IntentSchema(source, addresses, diagnostic: true);
        Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(response, diagnostic));
        intent["evidenceRequests"]![8] = "source:unissued";
        Assert.NotEmpty(PlanningContractValidation.ValidateInstanceFindings(response, diagnostic));
    }

    [Fact]
    public void FreshIntentCannotCombineAnIndexWithAnotherAction()
    {
        var schema = PlanningCompactConstruction.IntentSchema(new() { Text = Objective }, ["source:previous"]);
        var index = new JsonObject { ["clauses"] = new JsonArray(new JsonObject { ["text"] = Objective,
            ["kind"] = "requirement", ["inputs"] = new JsonArray(), ["outputs"] = new JsonArray() }) };
        var response = new JsonObject { ["intent"] = index };
        Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(response, schema));
        index["evidenceRequests"] = new JsonArray("source:previous");
        Assert.NotEmpty(PlanningContractValidation.ValidateInstanceFindings(response, schema));
        index.Remove("clauses");
        Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(response, schema));
        Assert.NotEmpty(PlanningContractValidation.ValidateInstanceFindings(response,
            PlanningCompactConstruction.IntentSchema(new() { Text = Objective })));
    }

    [Fact]
    public async Task ShortOriginalCoverageAndBothInterfacesCommitInOneCall()
    {
        var runtime = new TestRuntime { Respond = (request, _) => Wire(request, Index(request)) };
        var state = await Advance(Fresh(), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(1, state.ModelCalls);
        Assert.Equal(0, state.ReplanAttempts);
        Assert.Equal(0, runtime.Discoveries);
        Assert.Equal(Objective, Assert.Single(state.Requirements!.Outcomes).Description);
        Assert.Equal("query", Assert.Single(state.Requirements.Inputs!).Name);
        Assert.Equal("reportPath", Assert.Single(state.Requirements.Outputs!).Name);
        Assert.True(PlanningCompactConstruction.SourcesComplete(state));
        Assert.Single(state.Construction!.Compact!.Sources, source => source.Kind == "page");
        Assert.Null(state.Construction.Compact.CurrentStep);
    }

    [Theory]
    [InlineData("omission")]
    [InlineData("default")]
    [InlineData("type")]
    [InlineData("two_actions")]
    [InlineData("output_required")]
    public async Task InvalidCombinedIndexCannotPartiallyAcceptCoverageOrAnOtherwiseValidInput(string failure)
    {
        var runtime = new TestRuntime { Respond = (request, _) =>
        {
            var response = Index(request);
            if (failure == "omission") response["clauses"]![0]!["text"] = "Write the local report.";
            if (failure == "default") response["clauses"]![0]!["inputs"]![0]!["required"] = false;
            if (failure == "type") response["clauses"]![0]!["outputs"]![0]!["type"]!["kind"] = "missing";
            if (failure == "two_actions") response["clarifications"] = new JsonArray(new JsonObject
                { ["id"] = "missing", ["question"] = "Which target?", ["alternatives"] = new JsonArray(), ["recommended"] = null });
            if (failure == "output_required") response["clauses"]![0]!["outputs"]![0]!.AsObject().Remove("required");
            return Wire(request, response);
        } };
        var state = await Advance(Fresh(), runtime);
        Assert.NotEmpty(state.Diagnostics);
        Assert.Null(state.Requirements);
        Assert.All(state.Construction!.Compact!.Sources, source => Assert.False(source.Indexed));
        Assert.False(PlanningCompactConstruction.SourcesComplete(state));
        Assert.Empty(state.Construction.Checkpoints);
        Assert.Null(state.Construction.Candidate);
        Assert.Equal(0, runtime.Discoveries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExactIssuedIntentRecoversWithoutAnotherReservation(bool savedReceipt)
    {
        var runtime = new TestRuntime { Respond = (_, _) => throw new OperationCanceledException() };
        await Advance(Fresh(), runtime);
        var pending = PlannerFixture.Clone(runtime.Checkpoints.Last(checkpoint => checkpoint.PendingCall is not null));
        pending.Status = PlanningStatus.Generating;
        var exact = JsonSerializer.Serialize(pending.PendingCall!.Request, PlanningJsonContext.Default.LLMRequest);
        var instructions = pending.PendingCall.Request.Prompt[..pending.PendingCall.Request.Prompt.LastIndexOf("\n{", StringComparison.Ordinal)];
        foreach (var field in new[] { "name", "type", "required", "default", "kind", "nullable", "enum", "items", "minItems", "maxItems", "fields", "text", "number", "boolean", "members", "value", "id", "question", "alternatives", "recommended", "description" })
            Assert.Matches(@"\b" + field + @"\b", instructions);
        Assert.EndsWith("\n" + Context(pending.PendingCall.Request).ToJsonString(), pending.PendingCall.Request.Prompt, StringComparison.Ordinal);
        var calls = pending.ModelCalls;
        var receipt = Wire(pending.PendingCall.Request, Index(pending.PendingCall.Request));
        var physical = 0;
        var recovery = new TestRuntime { Respond = (request, _) =>
        {
            Assert.Equal(exact, JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
            if (savedReceipt) return receipt;
            physical++;
            return Wire(request, Index(request));
        } };
        var state = await Advance(pending, recovery);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(calls, state.ModelCalls);
        Assert.Equal(savedReceipt ? 0 : 1, physical);
        Assert.True(PlanningCompactConstruction.SourcesComplete(state));
        Assert.Equal(0, state.ReplanAttempts);
    }

    [Fact]
    public async Task RecoveredFlatIntentUsesItsIssuedGrammar()
    {
        var state = Fresh("Preserve the supplied order.");
        PlanningCompactConstruction.InitializeSources(state);
        var clause = PlanningSchemas.Object(("text", PlanningSchemas.Type("string")), ("kind", PlanningSchemas.Enum("requirement", "global")),
            ("inputs", PlanningSchemas.Array(PlanningSchemas.Type("string"), 0, 0)),
            ("outputs", PlanningSchemas.Array(PlanningSchemas.Type("string"), 0, 0)));
        var legacy = PlanningSchemas.Object(("clauses", PlanningSchemas.Nullable(PlanningSchemas.Array(clause, 1, 128))),
            ("evidenceRequests", PlanningSchemas.Type("null")), ("clarifications", PlanningSchemas.Type("null")));
        var issued = PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.IntentPurpose, state.Request.Prompt, legacy);
        state.PendingCall = new() { Id = issued.ClientRequestId!, Purpose = PlanningCompactConstruction.IntentPurpose, Request = issued };
        state.Status = PlanningStatus.Generating;
        state.ModelCalls = 1;
        var runtime = new TestRuntime { Respond = (request, _) =>
        {
            Assert.Equal(issued.ClientRequestId, request.ClientRequestId);
            Assert.True(JsonNode.DeepEquals(issued.StructuredOutputSchema, request.StructuredOutputSchema));
            return new() { Json = new JsonObject { ["clauses"] = new JsonArray(new JsonObject { ["text"] = state.Request.Prompt,
                ["kind"] = "requirement", ["inputs"] = new JsonArray(), ["outputs"] = new JsonArray() }),
                ["evidenceRequests"] = null, ["clarifications"] = null } };
        } };
        var recovered = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(recovered.Diagnostics);
        Assert.Equal(1, recovered.ModelCalls);
        Assert.Equal(state.Request.Prompt, Assert.Single(recovered.Requirements!.Outcomes).Description);
    }

    [Fact]
    public async Task ReceivedReasoningOnlyExhaustionCannotIndexSourcesOrRetry()
    {
        var runtime = new TestRuntime { Respond = (_, _) => new() { CompletionStatus = "output_limit",
            Usage = new JsonObject { ["output_tokens"] = 8192, ["output_tokens_details"] = new JsonObject { ["reasoning_tokens"] = 8192 } } } };
        var state = await Advance(Fresh(), runtime);
        Assert.Equal(PlanningStatus.Stopped, state.Status);
        Assert.Null(state.Requirements);
        Assert.All(state.Construction!.Compact!.Sources, source => Assert.False(source.Indexed));
        Assert.Equal(0, state.ReplanAttempts);
        Assert.Single(runtime.Calls);
        Assert.Same(state, await Advance(state, runtime));
        Assert.Single(runtime.Calls);
    }

    [Fact]
    public async Task RemovingADeclarationBlocksGenerationBeforeDiscovery()
    {
        var runtime = new TestRuntime { Respond = (request, _) => Wire(request, Index(request)) };
        var state = await Advance(Fresh(), runtime);
        state.Construction!.Compact!.Sources.Single(source => source.Kind == "requirement").Inputs = null;
        await Assert.ThrowsAsync<PlanningConflictException>(() => Advance(PlannerFixture.Clone(state), runtime));
        Assert.Equal(0, runtime.Discoveries);
        Assert.Single(runtime.Calls);
    }

    [Theory]
    [InlineData("漢")]
    [InlineData("🧠")]
    [InlineData("\"\\\n")]
    public async Task LargeOriginalUsesMeasuredPagesAndRetainsUnicodeContinuations(string token)
    {
        var original = string.Concat(Enumerable.Repeat(token, 4000));
        var state = Fresh(original);
        PlanningCompactConstruction.InitializeSources(state);
        var pages = state.Construction!.Compact!.Sources.ToArray();
        Assert.True(pages.Length > 1);
        Assert.Equal(original, string.Concat(pages.Select(page => page.Text)));
        Assert.All(pages, page => Assert.False(char.IsLowSurrogate(page.Text[0])));
        var runtime = new TestRuntime { Respond = (request, _) => Wire(request, CurrentPlanningFixture.Intent(Context(request))) };
        foreach (var page in pages)
        {
            state = await Advance(state, runtime);
            Assert.Empty(state.Diagnostics);
        }
        Assert.Equal(pages.Length, state.ModelCalls);
        Assert.True(PlanningCompactConstruction.SourcesComplete(state));
    }

    [Fact]
    public async Task MissingCrossPageTypeUsesExactOriginalEvidenceWithoutAcceptingAPartialDeclaration()
    {
        var original = "Accept exactly one required caller input named query; its type is specified below. " +
            new string('x', 15_000) + ". The declared type of query is text, without a default.";
        var state = Fresh(original);
        PlanningCompactConstruction.InitializeSources(state);
        var last = state.Construction!.Compact!.Sources.Last();
        Assert.Contains("declared type", last.Text, StringComparison.Ordinal);
        var address = "source:" + last.Id;
        var calls = 0;
        var runtime = new TestRuntime();
        runtime.Respond = (request, _) =>
        {
            if (calls == 0) Assert.Contains(address, runtime.Checkpoints.Last().PendingCall!.EvidenceAddresses!.Addresses.Values);
            return Wire(request, calls++ == 0 ? new JsonObject { ["evidenceRequests"] = new JsonArray(address) }
                : CurrentPlanningFixture.Intent(Context(request), Declarations(new TaskInput() { Name = "query", Type = new() { Kind = "string" } })));
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Null(state.Requirements);
        Assert.All(state.Construction!.Compact!.Sources, source => Assert.False(source.Indexed));
        Assert.NotNull(state.Construction.Evidence![address]);
        state = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal("query", Assert.Single(state.Requirements!.Inputs!).Name);
        Assert.False(PlanningCompactConstruction.SourcesComplete(state));
        Assert.Equal(2, state.ModelCalls);
        Assert.Equal(0, state.ReplanAttempts);
    }

    [Fact]
    public async Task FileContentsAreAnObligationWithoutInventingAPublicReturn()
    {
        const string prompt = "Write a local file containing decision, findings and exact command results, then remove the disposable workspace.";
        var state = await Advance(Fresh(prompt), new() { Respond = (request, _) => Wire(request, CurrentPlanningFixture.Intent(Context(request))) });
        Assert.Empty(state.Diagnostics);
        Assert.Empty(state.Requirements!.Outputs!);
        Assert.Equal(prompt, Assert.Single(state.Requirements.Outcomes).Description);
        Assert.True(PlanningCompactConstruction.SourcesComplete(state));
    }

    [Fact]
    public async Task RecursiveDefaultsAndExplicitNullRemainDistinctFromNoDefault()
    {
        var inputs = Declarations(new TaskInput() { Name = "query", Type = new() { Kind = "string", Enum = ["all", "available"] } },
            new() { Name = "fallback", Required = false, Type = new() { Kind = "string", Nullable = true }, Default = new() { Kind = "null" } },
            new() { Name = "values", Required = false, Type = new() { Kind = "array", Items = new() { Kind = "number" } },
                Default = new() { Kind = "array", Items = [new() { Kind = "number", Number = 2 }] } });
        var state = await Advance(Fresh(), new() { Respond = (request, _) => Wire(request, CurrentPlanningFixture.Intent(Context(request), inputs)) });
        Assert.Empty(state.Diagnostics);
        Assert.Null(state.Requirements!.Inputs![0].Default);
        Assert.Equal("null", state.Requirements.Inputs[1].Default!.Kind);
        Assert.Equal(2, Assert.Single(state.Requirements.Inputs[2].Default!.Items).Number);
        Assert.Null(state.Requirements.Inputs[2].Type.MaxItems);
    }

    [Fact]
    public async Task RetainedFullFrenchRequestKeepsAllCloneRestrictionsBeforeSelectionAndDrafting()
    {
        var retained = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Intent", "retained-review-pr-9c1d9303.json"), PlannerFixture.Ct))!;
        var original = retained["prompt"]!.ToString();
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(original) > 1800);
        var state = await Advance(Fresh(original), new() { Respond = (request, _) => Wire(request, CurrentPlanningFixture.Intent(Context(request),
            Declarations(new TaskInput() { Name = "pullRequestUrl", Type = new() { Kind = "string" } }, new() { Name = "reviewText", Type = new() { Kind = "string" } }))) });
        Assert.Empty(state.Diagnostics);
        Assert.Single(state.Construction!.Compact!.Sources, source => source.Kind == "page");
        var selection = PlanningCompactConstruction.ImplementationContext(state).ToJsonString();
        foreach (var required in new[] { "branch=", "targetDirectory=", "review.json", "LOCAUX", "unique", "même en cas" })
            Assert.Contains(required, System.Text.RegularExpressions.Regex.Unescape(selection), StringComparison.Ordinal);
        var contract = retained["cloneContract"]!.Deserialize(PlanningJsonContext.Default.PlanningCapability)!;
        var faulty = retained["faultyClone"]!.Deserialize(PlanningJsonContext.Default.PlanTask)!;
        state.Catalog = new() { Capabilities = [contract], AllowedStepTypes = ["mcp.call"] };
        state.Plan = new() { Inputs = state.Requirements!.Inputs!.ToList() };
        var faultyPlan = PlanningConstruction.Clone(state.Plan);
        faultyPlan.Root.Tasks.Add(faulty);
        Assert.Empty(TaskPlanCompiler.ValidateConstruction(faultyPlan, state.Catalog, state.Request, new HashSet<string> { "/root" }).Diagnostics);
        Assert.False(CloneMatchesOriginal(faulty, retained["firstClone"]!));
        PlanningCompactConstruction.SelectBlock(state, new JsonObject
        {
            ["objective"] = "Clone the exact repository, revision and directory.", ["requirementIds"] = new JsonArray("req_0"),
            ["informationNeeds"] = new JsonArray(), ["expectedResults"] = new JsonArray("The exact requested repository checkout."),
            ["dependencies"] = new JsonArray(), ["successCriteria"] = new JsonArray("The checkout respects the original URL, branch and directory constraints.")
        });
        state.Construction.Compact.CurrentStep = new() { Id = "clone", BlockId = state.Construction.Compact.CurrentBlockId, Kind = "operation", Scope = "/root", Objective = "Clone the exact repository, revision and directory.",
            RequirementIds = ["req_0"], OperationIds = [contract.Id], BaseHash = PlanningConstruction.Hash(state.Plan), DiscoveryComplete = true };
        var operation = TaskOperations.Describe(contract);
        PlanningConstruction.LoadEvidence(state, ["schema:" + operation.Id + "@" + operation.Version + ":/input/properties/branch"]);
        var draft = PlanningConstruction.DraftRequest(state, false);
        var context = Context(draft);
        var originals = string.Concat(context["requirements"]!.AsArray().Select(row => row!["original"]!.ToString()));
        Assert.Equal(original, originals);
        Assert.Contains(retained["firstClone"]!["branch"]!.ToString(), originals, StringComparison.Ordinal);
        Assert.Contains(retained["firstClone"]!["targetDirectory"]!.ToString(), originals, StringComparison.Ordinal);
        var corrected = faultyPlan.Root.Tasks[0];
        corrected.Inputs = new[] { "remoteUrl", "branch", "targetDirectory" }.Select(name =>
            new TaskOutput(name, new() { Kind = "string", Text = retained["firstClone"]![name]!.ToString() })).ToList();
        var runtime = new TestRuntime { Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningConstruction.DraftPurpose, purpose);
            return Wire(request, new JsonObject { ["extension"] = JsonSerializer.SerializeToNode(new PlanningConstructionExtension
                { Scope = "/root", Tasks = [corrected], RequirementIds = ["req_0"], CompleteBlock = false }, PlanningJsonContext.Default.PlanningConstructionExtension) });
        } };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        var candidate = state.Construction!.Candidate!;
        Assert.True(CloneMatchesOriginal(Assert.Single(candidate.Plan.Root.Tasks), retained["firstClone"]!));
        Assert.False(candidate.BusinessReviewed);
        Assert.Null(state.ApprovedHash);
        Assert.Equal(2, state.ModelCalls);
    }

    [Theory]
    [InlineData("remoteUrl")]
    [InlineData("branch")]
    [InlineData("targetDirectory")]
    public async Task IndependentCloneExpectationRejectsWrongMeaningMissingRevisionAndWrongDirectory(string wrong)
    {
        var retained = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Intent", "retained-review-pr-9c1d9303.json"), PlannerFixture.Ct))!;
        var task = retained["faultyClone"]!.Deserialize(PlanningJsonContext.Default.PlanTask)!;
        task.Inputs = new[] { "remoteUrl", "branch", "targetDirectory" }.Select(name =>
            new TaskOutput(name, new() { Kind = "string", Text = retained["firstClone"]![name]!.ToString() })).ToList();
        Assert.True(CloneMatchesOriginal(task, retained["firstClone"]!));
        if (wrong == "branch") task.Inputs.RemoveAll(input => input.Name == wrong);
        else task.Inputs[task.Inputs.FindIndex(input => input.Name == wrong)] = new(wrong, wrong == "remoteUrl"
            ? new() { Kind = "input", Source = "pullRequestUrl" } : new() { Kind = "string", Text = "workflows/smartguide-pr-610" });
        Assert.False(CloneMatchesOriginal(task, retained["firstClone"]!));

    }

    private static bool CloneMatchesOriginal(PlanTask task, JsonNode expected) =>
        new[] { "remoteUrl", "branch", "targetDirectory" }.All(name => task.Inputs.Count(input => input.Name == name &&
            input.Value.Kind == "string" && input.Value.Text == expected[name]!.ToString()) == 1);
}
