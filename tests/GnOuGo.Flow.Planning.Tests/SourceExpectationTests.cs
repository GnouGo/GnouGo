using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class SourceExpectationTests
{
    private const string Original = "Read the current zone of A2. Add + before that observation to read its manager and return name.";

    private static JsonObject Roles() => new()
    {
        ["output"] = "name", ["key"] = "A2", ["first"] = "current zone",
        ["then"] = new JsonArray(new JsonObject { ["observation"] = "manager", ["prefix"] = "+", ["suffix"] = "" })
    };

    [Theory]
    [InlineData("effect")]
    [InlineData("condition")]
    [InlineData("dependency")]
    public async Task ClassificationKeepsTheOriginalAndCannotGrantAuthority(string role)
    {
        const string text = "Save the receipt only after the inspection passes.";
        var state = CapturedDecisionExecutionTests.Capture(text);
        var planner = new HybridWorkflowPlanner();
        var runtime = new TestRuntime { Respond = (_, _) =>
            new() { Json = JsonNode.Parse("""{"intent":{"index":"detailed_interface"}}""") } };
        state = await planner.AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        runtime.Respond = (request, _) =>
        {
            var answer = JsonNode.Parse("""
                {"intent":{"clauses":[],"remainder":{"kind":"requirement","inputs":[],"outputs":[]}}}
                """)!;
            answer["intent"]!["remainder"]!["kind"] = role;
            Assert.Empty(PlanningModelCalls.ValidateResponseFindings(answer, request.StructuredOutputSchema!));
            return new() { Json = answer };
        };
        state = await planner.AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Diagnostics);
        var outcome = Assert.Single(state.Requirements!.Outcomes);
        Assert.Equal(text, outcome.Description);
        Assert.Null(outcome.Commitments);
        Assert.Null(state.ApprovedHash);
        var rows = new JsonArray(new JsonObject { ["id"] = outcome.Id, ["original"] = text });
        PlanningCompactConstruction.CiteSourceRoles(PlannerFixture.Clone(state), rows);
        Assert.Equal(role, rows[0]!["proposedRole"]!.ToString());
        rows[0]!.AsObject().Remove("proposedRole");
        rows[0]!["original"] = "Different source";
        PlanningCompactConstruction.CiteSourceRoles(state, rows);
        Assert.Null(rows[0]!["proposedRole"]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task AReadShorthandRequiresAPermittedSourceWithoutOpeningIt(bool configured, bool restricted)
    {
        var state = CapturedDecisionExecutionTests.Capture(Original);
        var catalog = new InMemoryMcpClientFactory();
        if (configured) catalog.RegisterServer("visible", new() { Description = "Read catalog" });
        if (restricted) state.Request.Policy.AllowedStepTypes.Add("value");
        var runtime = new TestRuntime(new() { McpClientFactory = catalog }) { Respond = (request, _) =>
        {
            Assert.DoesNotContain("readChain", request.StructuredOutputSchema!.ToJsonString());
            return new() { Json = JsonNode.Parse("""{"intent":{"index":"clarification"}}""") };
        } };
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(0, runtime.Discoveries);
        Assert.Empty(state.Discovery.Pages);
        Assert.Single(runtime.Calls);
    }

    [Theory]
    [InlineData("Find the owner of record 37 and return name.", "identifier", null)]
    [InlineData("Keep 37 separate recorded lookups and return name.", "distinct_recorded_tasks", 37)]
    public async Task AVisibleSourceDoesNotDetermineTheRoleOfASingleNumber(string original, string role, int? count)
    {
        var state = CapturedDecisionExecutionTests.Capture(original);
        var catalog = new InMemoryMcpClientFactory();
        catalog.RegisterServer("visible", new() { Description = "Read catalog" });
        var runtime = new TestRuntime(new() { McpClientFactory = catalog }) { Respond = (request, _) =>
        {
            Assert.Contains("readChain", request.StructuredOutputSchema!.ToJsonString());
            var answer = JsonNode.Parse("""
                {"intent":{"singleBlock":{"outputs":[{"name":"name","type":"string"}],"numberRole":"identifier"}}}
                """)!;
            answer["intent"]!["singleBlock"]!["numberRole"] = role;
            Assert.Empty(PlanningModelCalls.ValidateResponseFindings(answer, request.StructuredOutputSchema!));
            return new() { Json = answer };
        } };
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(count, PlanningCompactConstruction.CurrentBlock(state)!.ExactSteps);
        Assert.Equal(0, runtime.Discoveries);
        Assert.Single(runtime.Calls);
    }

    [Fact]
    public async Task UngroundedKeyRetainsOnlyTheDeclaredReturnAndCannotConstrainABinding()
    {
        var state = CapturedDecisionExecutionTests.Capture(Original);
        var roles = Roles();
        roles["key"] = "unverified";
        roles["then"]![0]!["argument"] = new JsonObject { ["prefix"] = "+" };
        roles["then"]![0]!.AsObject().Remove("prefix");
        roles["then"]![0]!.AsObject().Remove("suffix");
        var catalog = new InMemoryMcpClientFactory();
        catalog.RegisterServer("visible", new() { Description = "Read catalog" });
        var runtime = new TestRuntime(new() { McpClientFactory = catalog }) { Respond = (_, _) =>
            new() { Json = new JsonObject { ["intent"] = new JsonObject { ["readChain"] = roles } } } };
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Diagnostics);
        var block = PlanningCompactConstruction.CurrentBlock(PlannerFixture.Clone(state))!;
        Assert.Null(block.ReadExpectation);
        Assert.Equal(Original, block.Objective);
        Assert.Equal("name", Assert.Single(state.Requirements!.Outputs!).Name);
        Assert.Single(runtime.Calls);
        Assert.Null(state.ApprovedHash);
    }

    [Fact]
    public void UnquotedMeaningIsNotSourceEvidence()
    {
        var roles = Roles();
        roles["first"] = "former zone";
        roles["then"]![0]!["suffix"] = "invented";
        var expectation = PlanningCompactConstruction.ReadExpectation(roles, Original);
        Assert.NotNull(expectation);
        Assert.Null(expectation.First);
        Assert.Null(expectation.Then[0].Suffix);
        Assert.Equal("+", expectation.Then[0].Prefix);
        Assert.Equal("A2", expectation.Key);
        roles["key"] = "A3";
        Assert.Null(PlanningCompactConstruction.ReadExpectation(roles, Original));
    }

    [Theory]
    [InlineData("sound")]
    [InlineData("historical")]
    [InlineData("wrong key")]
    [InlineData("reverse")]
    [InlineData("missing")]
    [InlineData("guard")]
    [InlineData("intermediate")]
    [InlineData("changed operation")]
    [InlineData("wrong port")]
    [InlineData("reversed transformation")]
    public void IndependentExpectationsConstrainTheActualPlanAndReplay(string change)
    {
        var expected = PlanningCompactConstruction.ReadExpectation(Roles(), Original);
        Assert.NotNull(expected);
        var first = new PlanTask { Id = "a", Operation = "current", Inputs = [new("id", new() { Kind = "string", Text = "A2" })] };
        var observation = new TaskValue { Kind = "output", Source = first.Id, Port = "data" };
        var argument = new TaskValue { Kind = "string_operation", Text = "concat",
            Items = [new() { Kind = "string", Text = "+" }, observation] };
        var last = new PlanTask { Id = "b", Operation = "lookup", Inputs = [new("code", argument)] };
        var result = new TaskValue { Kind = "output", Source = last.Id, Port = "data" };
        var plan = new TaskPlan { Root = new() { Tasks = [first, last], Outputs = [new("name", result)] } };
        switch (change)
        {
            case "historical": first.Operation = "previous"; break;
            case "wrong key": first.Inputs[0].Value.Text = "A"; break;
            case "reverse": (first.Operation, last.Operation) = (last.Operation, first.Operation); break;
            case "missing": plan.Root.Tasks.Remove(last); break;
            case "guard": last.Requires = new() { Kind = "boolean", Boolean = false }; break;
            case "intermediate": result.Source = first.Id; break;
            case "changed operation": last.Operation = "write"; break;
            case "wrong port": observation.Port = "other"; break;
            case "reversed transformation": argument.Items.Reverse(); break;
        }
        var context = new JsonObject
        {
            ["requirements"] = new JsonArray(new JsonObject { ["original"] = Original, ["id"] = "r" }),
            ["sourceExpectation"] = PlanningCompactConstruction.CompareObservations(expected, plan,
                id => id == "write" ? null : new() { Id = id, Outputs = [new() { Name = "data" }] }, ["current", "lookup"])
        };
        var schema = HybridWorkflowPlanner.ConstructionReviewSchema(context);
        Assert.True(HybridWorkflowPlanner.ConstructionReviewIssued(schema));
        var report = BusinessReviewProtocolTests.Report("ok");
        Assert.Equal(change == "sound", HybridWorkflowPlanner.TextExpectationsMatch(context.DeepClone().AsObject(), report));
        Assert.Equal(change == "sound", PlanningContractValidation.ValidateInstance(report, schema).Count == 0);
        Assert.Equal(change != "sound", schema.ToJsonString().Contains("challenge", StringComparison.Ordinal));
    }

    [Fact]
    public void SearchRetainsAlternativesAndStopsAtAvailableTypedValuesDespiteCycles()
    {
        static OperationPort Port(string name, string kind) => new()
            { Name = name, Required = true, Schema = new() { ["type"] = kind } };
        static CapabilitySummary Read(string id, string input, string output) =>
            new(id, "src", id, id, "mcp.call", "read", "v1", Operation: new()
                { Id = id, Inputs = [Port("x", input)], Outputs = [Port("y", output)] });
        var state = CapturedDecisionExecutionTests.Capture("Read a result.");
        state.Requirements = new()
        {
            Inputs = [new() { Name = "seed", Required = true, Type = new() { Kind = "integer" } }],
            Outputs = [new() { Name = "answer", Required = true, Type = new() { Kind = "boolean" } }]
        };
        state.Plan = new() { Root = new() { Tasks = [new() { Id = "prior", Operation = "a" }] } };
        var choices = PlanningCompactConstruction.ProducerChoices(state,
            [Read("a", "integer", "string"), Read("b", "string", "boolean"), Read("c", "boolean", "integer"),
             Read("d", "integer", "string")], out var producers);
        Assert.Equal(4, producers.Count);
        Assert.Equal(2, choices["arguments"]!["b"]!["x"]!.AsArray().Count);
        Assert.Contains("seed", choices["available"]!.ToJsonString());
        Assert.Contains("prior", choices["available"]!.ToJsonString());
        Assert.Single(state.Plan.Root.Tasks);
    }
}
