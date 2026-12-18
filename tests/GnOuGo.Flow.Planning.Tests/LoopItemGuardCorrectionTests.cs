using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Planning.Examples;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class LoopItemGuardCorrectionTests
{
    private const string Path = "/tasks/use/requires";
    private static TaskValue Field(string name) => new() { Kind = "field", Port = name, Items = [new() { Kind = "item" }] };
    private static TaskValue Present() => new() { Kind = "predicate", Predicate = "not_equal", Items = [Field("reference"), new() { Kind = "null" }] };
    private static TaskValue Conjunction(TaskValue flag) => new() { Kind = "predicate", Predicate = "and", Items = [Present(), flag] };

    private static TaskValue RankPresent() => new() { Kind = "predicate", Predicate = "not_equal", Items = [Field("rank"), new() { Kind = "null" }] };
    private static TaskValue RankPositive() => new() { Kind = "predicate", Predicate = "greater", Items = [Field("rank"), new() { Kind = "number", Number = 0 }] };

    private static async Task<(PlanningSession State, TaskPlan Plan, PlanTask Loop)> RankedLoop()
    {
        var (state, _) = await Fixture();
        var plan = state.Construction!.Candidate!.Plan;
        plan.Inputs.Single(input => input.Name == "items").Type.Items!.Fields.Add(
            new() { Name = "rank", Type = new() { Kind = "integer", Nullable = true } });
        return (state, plan, plan.Root.Tasks.Single(t => t.Id == "loop"));
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(0, false)]
    [InlineData(null, false)]
    public async Task OrderingConsumesTheItemFieldCheckedByItsLeftOperand(int? rank, bool succeeds)
    {
        var (state, plan, loop) = await RankedLoop();
        var consumer = loop.Body!.Tasks.Single();
        consumer.Requires = new() { Kind = "predicate", Predicate = "and", Items = [RankPresent(), RankPositive()] };

        var grammar = PlanningSchemas.TaskPlanGrammar(state);
        var wire = PlanningCorpus.Transport(JsonSerializer.SerializeToNode(plan, PlanningJsonContext.Default.TaskPlan)!, grammar, grammar)!;
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(wire, grammar));
        var received = wire.Deserialize(PlanningJsonContext.Default.TaskPlan)!;
        var result = new TaskPlanCompiler().Compile(received, state.Catalog!, state.Request);
        Assert.Empty(result.Diagnostics);
        Assert.Empty(PlanningExecutableValidation.Validate(result.Graph!, state.Catalog!));
        var yaml = new PlanningGraphCompiler().Compile(result.Graph!, state.Catalog!);
        var run = await LookupCompilationTests.Execute(yaml, new JsonObject { ["x"] = 7, ["items"] = new JsonArray(
            new JsonObject { ["rank"] = rank, ["reference"] = null, ["allowed"] = true }) }, new WorkflowEngine());
        Assert.Equal(succeeds, run.Success);
        Assert.Contains(run.StepResults, step => step.Output?["cleaned"]?.GetValue<bool>() == true);
        if (!succeeds) Assert.Equal("INPUT_VALIDATION", run.Error!.Code);

        consumer.Requires.Items.Reverse();
        Assert.Contains(new TaskPlanCompiler().Compile(plan, state.Catalog!, state.Request).Diagnostics,
            finding => finding.Code == "TASK_PREDICATE_TYPE");
    }

    [Fact]
    public async Task OuterItemGuardCannotEstablishTheValueOfAnInnerItem()
    {
        var (state, plan, loop) = await RankedLoop();
        var body = loop.Body!;
        body.Tasks.Single().Requires = RankPositive();
        loop.Body = new() { Tasks = [new() { Id = "inside", Kind = "foreach", Objective = "Use each inner item",
            Requires = RankPresent(), Items = new() { Kind = "input", Source = "items" }, MaxItems = 2, Body = body }] };

        Assert.Contains(new TaskPlanCompiler().Compile(plan, state.Catalog!, state.Request).Diagnostics,
            finding => finding.Code == "TASK_PREDICATE_TYPE" && finding.Location == Path);
    }

    [Theory]
    [InlineData("observed", true, true)]
    [InlineData(null, true, false)]
    [InlineData("observed", false, false)]
    public async Task TypedItemFieldRepairsThroughOneGuardSlotAndRetainsRuntimeAssertionAndCleanup(string? reference, bool allowed, bool succeeds)
    {
        var (state, runtime) = await Fixture();
        var baseline = PlanningConstruction.Hash(state.Plan);
        var original = JsonSerializer.SerializeToNode(state.Construction!.Candidate!.Plan, PlanningJsonContext.Default.TaskPlan)!;
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal("replan", purpose);
            return Reply(request, Conjunction(Field("allowed")));
        };
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(1, state.ModelCalls);
        Assert.Equal(1, state.ReplanAttempts);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        var corrected = state.Construction!.Candidate!.Plan;
        var loop = original["root"]!["tasks"]!.AsArray().Single(task => task!["id"]!.ToString() == "loop")!;
        loop["body"]!["tasks"]![0]!["requires"] = JsonSerializer.SerializeToNode(Conjunction(Field("allowed")), PlanningJsonContext.Default.TaskValue);
        Assert.True(JsonNode.DeepEquals(original, JsonSerializer.SerializeToNode(corrected, PlanningJsonContext.Default.TaskPlan)));
        Assert.False(state.Construction.Candidate.BusinessReviewed);
        Assert.Null(state.ApprovedHash);
        var compiled = new TaskPlanCompiler().Compile(corrected, state.Catalog!, state.Request);
        Assert.Empty(compiled.Diagnostics);
        var yaml = new PlanningGraphCompiler().Compile(compiled.Graph!, state.Catalog!);
        var result = await LookupCompilationTests.Execute(yaml, new JsonObject { ["x"] = 7,
            ["items"] = new JsonArray(new JsonObject { ["reference"] = reference, ["allowed"] = allowed }) }, new WorkflowEngine());
        Assert.Equal(succeeds, result.Success);
        Assert.Contains(result.StepResults, step => step.Output?["cleaned"]?.GetValue<bool>() == true);
        if (!succeeds) Assert.Equal("INPUT_VALIDATION", result.Error!.Code);
    }

    [Theory]
    [InlineData("drop")]
    [InlineData("other-producer")]
    public async Task ItemOriginDoesNotPermitDroppingOrReplacingTheOriginalAssertion(string change)
    {
        var (state, runtime) = await Fixture();
        var original = PlanningConstruction.Hash(state.Construction!.Candidate!.Plan);
        runtime.Respond = (request, _) => Reply(request, change switch
        {
            "drop" => new() { Kind = "boolean", Boolean = true },
            "other-producer" => Conjunction(new() { Kind = "output", Source = "independent", Port = "allowed" }),
            _ => Conjunction(Field("undeclared"))
        });
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        Assert.Equal(PlanningStatus.Stopped, state.Status);
        Assert.NotEmpty(state.Diagnostics);
        Assert.Equal(1, state.ModelCalls);
        Assert.Equal(original, PlanningConstruction.Hash(state.Construction!.Candidate!.Plan));
        Assert.Null(state.ApprovedHash);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingBooleanConjunctPermitsMechanicalPresenceCheckWithoutNewGeneration(bool nested)
    {
        var (state, runtime) = await Fixture(extraFlag: nested);
        var candidate = state.Construction!.Candidate!;
        var loop = candidate.Plan.Root.Tasks.Single(t => t.Id == "loop");
        loop.Body!.Tasks.Single().Requires = new() { Kind = "predicate", Predicate = "and",
            Items = [Field("reference"), Field("allowed")] };
        var expected = Conjunction(Field("allowed"));
        if (nested)
        {
            loop.Body.Tasks.Single().Requires = WithFlag(loop.Body.Tasks.Single().Requires!);
            expected = WithFlag(expected);
        }
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        candidate.Diagnostics = TaskPlanCompiler.ValidateConstruction(candidate.Plan, state.Catalog!, state.Request,
            candidate.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics.ToList();
        state.Diagnostics = [.. candidate.Diagnostics];
        Assert.Contains(candidate.Diagnostics, d => d.Code == "TASK_CONDITION_TYPE" && d.Location == Path);
        var baseline = PlanningConstruction.Hash(state.Plan);
        runtime.Respond = (_, _) => throw new InvalidOperationException("The selected Boolean condition is already explicit.");
        state = await BusinessReviewProtocolTests.Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Empty(runtime.Calls);
        Assert.Equal(0, state.ModelCalls);
        Assert.Equal(1, state.ReplanAttempts);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        Assert.Null(state.ApprovedHash);
        Assert.False(state.Construction!.Candidate!.BusinessReviewed);
        var corrected = state.Construction.Candidate.Plan;
        Assert.True(TaskPlanRevisions.Same(expected, new TaskPlanSymbols(corrected).Values[Path].Value));
        Assert.Empty(new TaskPlanCompiler().Compile(corrected, state.Catalog!, state.Request).Diagnostics);

        static TaskValue WithFlag(TaskValue inner) => new() { Kind = "predicate", Predicate = "and", Items = [inner, Field("enabled")] };
    }

    [Fact]
    public async Task IndependentDiagnosedConjunctionsAreRecompiledTogetherWithoutDispatch()
    {
        var (state, runtime) = await Fixture();
        var candidate = state.Construction!.Candidate!;
        var body = candidate.Plan.Root.Tasks.Single(t => t.Id == "loop").Body!;
        body.Tasks.Single().Requires = new() { Kind = "predicate", Predicate = "and", Items = [Field("reference"), Field("allowed")] };
        body.Tasks.Add(new() { Id = "again", Kind = "value", Objective = "Validate the same item before reuse.",
            Requires = new() { Kind = "predicate", Predicate = "and", Items = [Field("reference"), Field("allowed")] },
            Outputs = [new("result", new() { Kind = "number", Number = 1 })] });
        candidate.TaskIds.Add("again");
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        candidate.Diagnostics = TaskPlanCompiler.ValidateConstruction(candidate.Plan, state.Catalog!, state.Request,
            candidate.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics.ToList();
        state.Diagnostics = [.. candidate.Diagnostics];
        Assert.Equal(2, candidate.Diagnostics.Select(d => d.Location).Distinct().Count());
        var next = await BusinessReviewProtocolTests.Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(runtime.Calls);
        Assert.Empty(next.Diagnostics);
        var corrected = next.Construction!.Candidate!.Plan;
        Assert.All(corrected.Root.Tasks.Single(t => t.Id == "loop").Body!.Tasks,
            t => Assert.True(TaskPlanRevisions.Same(Conjunction(Field("allowed")), t.Requires!)));
        Assert.Empty(new TaskPlanCompiler().Compile(corrected, next.Catalog!, next.Request).Diagnostics);
        Assert.Null(next.ApprovedHash);
    }

    [Fact]
    public async Task NonnullableItemFieldsDoNotGainAnInferredBusinessCondition()
    {
        var (state, runtime) = await Fixture(nullable: false);
        runtime.Respond = (_, _) => throw new InvalidOperationException("Unsupported assertions must stop before dispatch.");
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        Assert.Equal(PlanningStatus.Stopped, state.Status);
        Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Code == "AUTOMATIC_GUARD_CORRECTION_UNSAFE");
        Assert.Equal(0, state.ModelCalls);
    }

    private static LLMResponse Reply(LLMRequest request, TaskValue guard)
    {
        var slots = PlanningRepairPatch.RequestContext(request)["repair"]!["slots"]!.AsArray();
        var slot = Assert.Single(slots)!;
        Assert.Equal(Path, slot["location"]!.ToString());
        return new() { Json = PlanningCorpus.Transport(new JsonObject { ["patch"] = new JsonObject { ["edits"] = new JsonArray(new JsonObject
        {
            ["slot"] = slot["id"]!.DeepClone(), ["action"] = "replace", ["value"] = JsonSerializer.SerializeToNode(guard, PlanningJsonContext.Default.TaskValue)
        }) } }, request.StructuredOutputSchema!.AsObject(), request.StructuredOutputSchema.AsObject()) };
    }

    private static async Task<(PlanningSession State, TestRuntime Runtime)> Fixture(bool nullable = true, bool extraFlag = false)
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();

        var input = new TaskInput { Name = "items", Required = true, Type = new() { Kind = "array", Items = new()
        {
            Kind = "object", Fields = [new() { Name = "reference", Type = new() { Kind = "string", Nullable = nullable } },
                new() { Name = "allowed", Type = new() { Kind = "boolean" } }]
        }, MaxItems = 2 } };
        if (extraFlag) input.Type.Items!.Fields.Add(new() { Name = "enabled", Type = new() { Kind = "boolean" } });
        state.Requirements!.Inputs!.Add(input); state.Plan!.Inputs.Add(input);
        state.Plan.Root.Tasks.Add(new() { Id = "independent", Kind = "value", Objective = "Retain independent accepted evidence",
            Outputs = [new("allowed", new() { Kind = "boolean", Boolean = true })] });
        state.Plan.Root.Always.Add(new() { Id = "cleanup", Kind = "value", Objective = "Finish on success and assertion failure",
            Outputs = [new("cleaned", new() { Kind = "boolean", Boolean = true })] });
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Kind = "foreach"; step.CloseRequirementIds.Clear(); step.BaseHash = PlanningConstruction.Hash(state.Plan);
        state.Construction.Candidate = PlanningConstruction.Apply(state, new() { Scope = "/root", RequirementIds = ["work"], CompleteBlock = false,
            Tasks = [new() { Id = "loop", Kind = "foreach", Objective = "Use the supplied elements", Items = new() { Kind = "input", Source = "items" }, MaxItems = 2,
                Body = new() { Tasks = [new() { Id = "use", Kind = "value", Objective = "Use the observed element only after its assertion",
                    Requires = Field("reference"), Outputs = [new("value", new() { Kind = "number", Number = 7 })] }],
                    Outputs = [new("value", new() { Kind = "output", Source = "use", Port = "value" })] } }] });
        state.Construction.Candidate.Diagnostics = TaskPlanCompiler.ValidateConstruction(state.Construction.Candidate.Plan, state.Catalog!, state.Request,
            state.Construction.Candidate.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics.ToList();
        Assert.Contains(state.Construction.Candidate.Diagnostics, diagnostic => diagnostic.Code == "TASK_CONDITION_TYPE" && diagnostic.Location == Path);
        state.Diagnostics = state.Construction.Candidate.Diagnostics.ToList();
        return (state, runtime);
    }
}
