using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class BusinessProjectionBindingsTests
{
    [Theory]
    [InlineData("renamed", true)]
    [InlineData("dropped_dependency", true)]
    [InlineData("restored", false)]
    [InlineData("other_input", false)]
    [InlineData("other_objective", true)]
    [InlineData("other_phase", false)]
    [InlineData("survivor", false)]
    public async Task RebuildCannotAppendTheMissingOperationUnderAFreshIdentity(string scenario, bool duplicate)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var construction = state.Construction!;
        var contract = Contract(state);
        state.Plan = construction.Candidate!.Plan;
        var original = Operation(contract.Id);
        original.DependsOn = ["compute"];
        state.Plan.Root.Tasks.Add(original);
        construction.Candidate = null;
        PlanningConstruction.Rollback(state, original.Id, "Preserve the accepted operation and its dependencies.");
        var candidate = PlanningConstruction.Clone(state.Plan);
        var task = Operation(contract.Id);
        if (scenario != "restored") task.Id = "fresh";
        if (scenario != "dropped_dependency") task.DependsOn = ["compute"];
        if (scenario == "other_input") task.Inputs[0].Value.Text = "doc/8";
        if (scenario == "other_objective") task.Objective = "Recheck the contents after changes.";
        (scenario == "other_phase" ? candidate.Root.Always : candidate.Root.Tasks).Add(task);
        var hash = PlanningConstruction.Hash(state.Plan);
        void Apply() => PlanningConstruction.RestoreRebuildPositions(state, candidate,
            scenario == "survivor" ? new HashSet<string>() : new HashSet<string> { task.Id });
        if (duplicate)
        {
            var failure = Assert.Throws<PlanningResponseException>(Apply);
            Assert.Contains(failure.Diagnostics, d => d.Code == "TASK_IDENTITY_INVALID" && d.Message.Contains(original.Id, StringComparison.Ordinal));
        }
        else Apply();
        Assert.Equal(hash, PlanningConstruction.Hash(state.Plan));
    }

    [Theory]
    [InlineData("exact", 2)]
    [InlineData("limited", 1)]
    [InlineData("unchanged", 0)]
    [InlineData("targeted", 0)]
    [InlineData("value_consumer", 2)]
    [InlineData("diamond", 3)]
    [InlineData("fanout", 2)]
    [InlineData("other_block", 0)]
    [InlineData("stale", 0)]
    [InlineData("missing_contract", 0)]
    [InlineData("disabled", 0)]
    [InlineData("stale_sources", 0)]
    public async Task RepairedProducerReusesCompatibleDependentsInItsPendingBlock(string scenario, int count)
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        if (scenario == "disabled") state.Request.Options["automatic_correction"] = false;
        var construction = state.Construction!;
        var compact = construction.Compact!;
        var contract = Contract(state);
        state.Plan = construction.Candidate!.Plan;
        var first = Operation(contract.Id);
        first.DependsOn = ["compute"];
        var second = Operation(contract.Id);
        second.Id = "follow";
        second.DependsOn = [first.Id];
        if (scenario == "value_consumer")
            first.Requires = new() { Kind = "present", Source = "compute" };
        if (scenario is "diamond" or "fanout") second.DependsOn = ["compute"];
        state.Plan.Root.Tasks.AddRange([first, second]);
        if (scenario == "diamond")
        {
            var join = Operation(contract.Id);
            join.Id = "join";
            join.DependsOn = [first.Id, second.Id];
            state.Plan.Root.Tasks.Add(join);
        }
        construction.Candidate = null;
        var originalHash = PlanningConstruction.Hash(state.Plan);
        var original = PlanningConstruction.Clone(state.Plan);
        var block = compact.CurrentBlockId!;
        construction.Checkpoints.Add(new() { Sequence = 1, PlanHash = originalHash,
            TaskIds = state.Plan.Root.Tasks.Select(task => task.Id).ToList(), Step = new() { BlockId = block,
                Scope = "/root", OperationIds = [contract.Id] }, Fragment = new() { ["businessReviewPending"] = true } });
        var reviewState = BusinessReviewProtocolTests.Clone(state);
        var reviewConstruction = reviewState.Construction!;
        reviewConstruction.Compact!.CurrentStep = new() { Id = "claim", BlockId = block, Kind = "close",
            Scope = "/root", RequirementIds = ["work"], BaseHash = originalHash, Objective = "Complete the calculation.", DiscoveryComplete = true };
        reviewConstruction.Candidate = PlanningConstruction.Apply(reviewState, new() { Scope = "/root", RequirementIds = ["work"], CompleteBlock = true });
        PlanningCompactConstruction.StageCommitments(reviewState, null, reviewConstruction.Candidate);
        runtime.Respond = (_, _) => new() { Json = new JsonObject { ["decision"] = new JsonObject {
            ["verdict"] = "needs_change", ["reason"] = "Check the multiplication against the original number.",
            ["obligations"] = new JsonArray("work"),
            ["targets"] = scenario == "targeted" ? new JsonArray("compute", first.Id) : new JsonArray("compute") } } };
        reviewState = await BusinessReviewProtocolTests.Advance(reviewState, runtime);
        var review = reviewState.Construction!.Candidate!.Reviews.Last().DeepClone();
        if (scenario == "stale_sources") review["intentHash"] = "stale";
        compact.RejectedSteps.Add(new JsonObject { ["candidateHash"] = originalHash,
            ["step"] = new JsonObject { ["blockId"] = block }, ["reviews"] = new JsonArray(review) });
        if (scenario == "other_block") construction.Checkpoints.Single().Step!.BlockId = "another";
        PlanningConstruction.Rollback(state, "compute", "Repair the calculation.");
        var evidence = PlanningCompactConstruction.ImplementationContext(state)["rebuild"]?["priorReviewFinding"];
        if (scenario == "stale_sources") Assert.Null(evidence);
        else Assert.True(JsonNode.DeepEquals(review["response"]!["decision"], evidence));
        var replacement = original.Root.Tasks.First();
        if (scenario != "unchanged") replacement.Outputs[0].Value.Items[1] = new() { Kind = "number", Number = 7 };
        state.Plan.Root.Tasks.Add(replacement);
        construction.Checkpoints.Add(new() { Sequence = 2, BaseHash = construction.Invalidations.Single().AfterHash,
            PlanHash = scenario == "stale" ? "stale" : PlanningConstruction.Hash(state.Plan), TaskIds = ["compute"],
            Step = new() { BlockId = block }, Fragment = new() { ["businessReviewPending"] = true } });
        if (scenario == "missing_contract") state.Catalog!.Capabilities.Clear();
        if (scenario == "limited") construction.Limits.MaxTasksPerDraft = 1;
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var next = PlanningCompactConstruction.PrepareAcceptedTransition(BusinessReviewProtocolTests.Clone(state), out var reason);
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        if (count == 0) { Assert.NotEqual("restore_accepted_definitions", reason); return; }
        Assert.Equal("restore_accepted_definitions", reason);
        var candidate = next!.Construction!.Candidate!;
        Assert.Equal(count, candidate.TaskIds.Count);
        Assert.Equal(PlanningConstruction.Hash(state.Plan), candidate.BaseHash);
        Assert.False(candidate.BusinessReviewed);
        Assert.False(candidate.Extension.CompleteBlock);
        Assert.Null(candidate.AuthorizedPaths);
        Assert.Equal(PlanningConstruction.Hash(state.Plan), PlanningConstruction.Hash(next.Plan));
        foreach (var task in candidate.Plan.Root.Tasks.Skip(1))
            Assert.True(JsonNode.DeepEquals(PlanningConstruction.TaskNode(original.Root.Tasks.Single(saved => saved.Id == task.Id)),
                PlanningConstruction.TaskNode(task)));
    }

    [Theory]
    [InlineData("matched", true)]
    [InlineData("stale", false)]
    [InlineData("unresolved", false)]
    [InlineData("changed", false)]
    [InlineData("unavailable", false)]
    [InlineData("other_source", false)]
    [InlineData("denied", false)]
    public async Task ReviewReportsOnlyExactPlanningDiscoveryWithoutInventingRuntimeWork(string evidence, bool visible)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var capability = Contract(state);
        var candidate = state.Construction!.Candidate!;
        candidate.Plan.Root.Tasks.Add(Operation(capability.Id));
        candidate.TaskIds.Add("record");
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        state.Discovery.Sources.Add(new("store", "Document operations"));
        var summary = new CapabilitySummary(capability.Id, evidence == "other_source" ? "another" : "store", "read",
            capability.Description, capability.StepType, capability.EffectKind, evidence == "stale" ? "v0" : capability.Version,
            Operation: TaskOperations.Describe(capability));
        if (evidence == "changed") summary.Operation!.Description = "A different operation on the same ID";
        state.Discovery.Pages.Add(new("store", null, [summary], null, evidence == "unavailable" ? "offline" : null));
        if (evidence != "unresolved") state.Discovery.Resolved.Add(capability);
        if (evidence == "denied") state.Catalog!.Policy.DeniedCapabilityIds.Add(capability.Id);
        var recovered = BusinessReviewProtocolTests.Clone(state);
        foreach (var global in new[] { false, true })
        {
            var projection = PlanningBusinessProjection.Build(recovered, global);
            var record = Assert.Single(projection["actions"]!.AsArray(), row => row!["id"]!.ToString() == "record")!;
            if (visible)
                Assert.Equal(record["contract"]!.ToString(), Assert.Single(projection["planningDiscovery"]!["listedAndResolved"]!.AsArray())!.ToString());
            else Assert.Null(projection["planningDiscovery"]);
            Assert.Equal(2, projection["actions"]!.AsArray().Count);
            Assert.Equal(candidate.Hash, PlanningConstruction.Hash(recovered.Construction!.Candidate!.Plan));
            Assert.False(recovered.Construction.Candidate.BusinessReviewed);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReturnedValueShowsChecksInAnotherImportingFragmentOfTheSameBlock(bool related)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var construction = state.Construction!;
        var candidate = construction.Candidate!;
        var plan = candidate.Plan;
        plan.Root.Outputs = [new("answer", Output("compute", "result"))];
        plan.Root.Tasks.Add(new() { Id = "check", Kind = "value", Objective = "Validate the result.",
            Outputs = [new("verified", Output("compute", "result"))] });
        state.Plan = plan;
        candidate.TaskIds = [];
        candidate.Hash = candidate.BaseHash = PlanningConstruction.Hash(plan);
        construction.Checkpoints.Add(new() { Sequence = 1, TaskIds = ["compute"], Step = new() { BlockId = "earlier" } });
        construction.Checkpoints.Add(new() { Sequence = 2, TaskIds = ["check"], ImportedTaskIds = ["compute"],
            Step = new() { BlockId = related ? "earlier" : "unrelated" } });
        var prior = PlanningBusinessProjection.ReviewedTaskIds(state, false);
        var context = PlanningBusinessProjection.Build(state, false);
        Assert.Equal(related, context["actions"]!.AsArray().Any(action => action!["id"]!.ToString() == "check"));
        Assert.Equal(prior, PlanningBusinessProjection.ReviewedTaskIds(state, false));
        Assert.Null(candidate.AuthorizedPaths);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task RootReviewShowsConnectedConsumersOfAnAcceptedReturnWithoutReopeningThem(bool exported, bool stale)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var construction = state.Construction!;
        var candidate = construction.Candidate!;
        var plan = candidate.Plan;
        static PlanTask Consumer(string id, string source) => new()
        {
            Id = id, Kind = "value", Objective = "Validate the result.", DependsOn = [source],
            Outputs = [new("result", Output(source, "result"))]
        };
        plan.Root.Tasks.Add(Consumer("validate", "compute"));
        plan.Root.Tasks.Add(Consumer("record", "validate"));
        plan.Root.Tasks.Add(Consumer("confirm", "record"));
        plan.Root.Tasks.Add(Consumer("other", "compute"));
        plan.Root.Tasks.Add(new() { Id = "independent", Kind = "value", Objective = "A separate result.",
            Outputs = [new("amount", new() { Kind = "number", Number = 1 })] });
        if (exported) plan.Root.Outputs = [new("answer", Output("compute", "result"))];
        candidate.TaskIds = [];
        state.Plan = plan;
        candidate.Hash = candidate.BaseHash = PlanningConstruction.Hash(plan);
        construction.Checkpoints.Add(new() { Sequence = 1, TaskIds = ["compute", "validate", "record", "confirm", "independent"],
            InvalidatedTaskIds = stale ? ["validate"] : [], Fragment = new() { ["businessReviewPending"] = false } });
        construction.Checkpoints.Add(new() { Sequence = 2, TaskIds = stale ? ["validate", "other"] : ["other"] });
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var actions = PlanningBusinessProjection.Build(state, global: false)["actions"]!.AsArray()
            .Select(action => action!["id"]!.ToString()).ToHashSet();
        Assert.Equal(exported, actions.Contains("compute"));
        foreach (var id in new[] { "validate", "record", "confirm" })
            Assert.Equal(exported && !stale, actions.Contains(id));
        Assert.DoesNotContain("independent", actions);
        Assert.DoesNotContain("other", actions);
        Assert.Empty(PlanningBusinessProjection.ReviewedTaskIds(state, global: false));
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ScopedReviewRetainsTheObligationsQualifiedByAnIndexedAnswerExcerpt(bool reconstructed, bool indexed)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var candidate = state.Construction!.Candidate!;
        if (reconstructed) candidate.AuthorizedPaths = ["/tasks/compute"];
        var compact = state.Construction.Compact!;
        const string page = "answer:642:byte_verification_blocked:0";
        const string before = "Compare the Files receipt with the opened native file before returning its reference. ";
        const string contract = "The publisher contract rejects a receipt with the wrong byte count. ";
        const string after = "The caller downloads the returned reference and independently verifies its SHA-256.";
        compact.Sources.Add(new() { Id = page, Kind = "answer_page", Indexed = indexed, Text = before + contract + after,
            Version = PlanningGraphCompiler.Fingerprint(before + contract + after) });
        foreach (var (suffix, kind, text) in new[] { (":clause:0", "requirement", before), (":clause:1", "global", contract),
            (":clause:2", "requirement", after) })
            compact.Sources.Add(new() { Id = page + suffix, Kind = kind, Indexed = true, Text = text, Version = PlanningGraphCompiler.Fingerprint(text) });
        compact.GlobalSourceIds.Add(page + ":clause:1");
        foreach (var (id, suffix, text) in new[] { ("publisher", ":clause:0", before), ("caller", ":clause:2", after) })
        {
            state.Requirements!.Outcomes.Add(new(id, text));
            state.Construction.Requirements.Add(new() { Id = id });
            compact.RequirementSources[id] = [page + suffix];
        }

        var context = PlanningBusinessProjection.Build(state, global: false);
        var requirements = context["requirements"]!.AsArray().Select(row => row!["id"]!.ToString()).ToHashSet();
        Assert.Equal(reconstructed && indexed, requirements.Contains("publisher"));
        Assert.Equal(reconstructed && indexed, requirements.Contains("caller"));
        Assert.DoesNotContain("later", requirements);
        Assert.Contains(context["globalConstraints"]!.AsArray(), row => row!["text"]!.ToString() == contract);
        Assert.DoesNotContain(context["claims"]!["completedRequirements"]!.AsArray(), id => id!.ToString() is "publisher" or "caller");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LocalReviewIncludesTheProducerOfAClosedGroupExport(bool invoked, bool callVisitedFirst)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var candidate = state.Construction!.Candidate!;
        static PlanTask Text(string id) => new() { Id = id, Kind = "value", Objective = "Record " + id,
            Outputs = [new("result", new() { Kind = "string", Text = id })] };
        candidate.Plan.Groups.Add(new() { Id = "review", Body = new()
        {
            Tasks = [Text("observe"), new() { Id = "check", Kind = "sequence", Objective = "Check the observation.",
                DependsOn = ["observe"], Body = new() { Tasks = [Text("correlate")], Outputs = [new("result", Output("correlate", "result"))] } },
                Text("other_group_action")], Outputs = [new("checked", Output("check", "result"))]
        } });
        candidate.Plan.Groups.Add(new() { Id = "unrelated", Body = new() { Tasks = [Text("outside")] } });
        candidate.Plan.Root.Tasks.Add(new() { Id = "invoke", Kind = "call", Group = "review", Objective = "Run the review." });
        candidate.TaskIds = ["observe"];
        if (invoked) candidate.TaskIds.Insert(callVisitedFirst ? 0 : 1, "invoke");
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        Assert.Empty(TaskPlanCompiler.ValidateConstruction(candidate.Plan, state.Catalog!, state.Request,
            candidate.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics);

        var context = PlanningBusinessProjection.Build(state, global: false);
        var actions = context["actions"]!.AsArray().Select(r => r!["id"]!.ToString()).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("check", actions);
        Assert.Contains("correlate", actions);
        Assert.Equal(invoked, actions.Contains("other_group_action"));
        Assert.DoesNotContain("outside", actions);
        var group = Assert.Single(context["scopes"]!.AsArray(), row => row!["id"]!.ToString() == "/groups/review/body")!;
        Assert.Contains(group["tasks"]!.AsArray(), id => id!.ToString() == "check");
        Assert.Equal("check", Assert.Single(group["outputs"]!.AsArray())!["value"]!["source"]!.ToString());
    }

    [Fact]
    public async Task LocalReviewSelectsOriginalsFromActualProducersWhileGlobalReviewKeepsAllOriginals()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var candidate = state.Construction!.Candidate!;
        var compact = state.Construction.Compact!;
        const string global = "Never publish internal artifacts or duplicate external effects.";
        compact.Sources.Add(new() { Id = "negative", Kind = "global", Indexed = true, Text = global, Version = "v1" });
        compact.GlobalSourceIds.Add("negative");
        Assert.Equal(["work"], PlanningBusinessProjection.Build(state, global: false)["requirements"]!.AsArray()
            .Select(row => row!["id"]!.ToString()));
        candidate.Plan.Root.Tasks.Insert(0, new() { Id = "prior", Kind = "value", Objective = "Supply the original numeric result.",
            Outputs = [new("result", new() { Kind = "number", Number = 7 })] });
        candidate.Plan.Root.Tasks.Single(task => task.Id == "compute").Inputs = [new("supplied", Output("prior", "result"))];
        state.Construction.Checkpoints.Add(new() { Sequence = 1, TaskIds = ["prior"], RequirementIds = ["later"] });
        var local = PlanningBusinessProjection.Build(state, global: false);
        Assert.Equal(["work", "later"], local["requirements"]!.AsArray().Select(row => row!["id"]!.ToString()));
        Assert.Equal(global, Assert.Single(local["globalConstraints"]!.AsArray())!["text"]!.ToString());
        candidate.Plan.Root.Tasks.Single(task => task.Id == "compute").Inputs.Clear();
        Assert.Equal(["work"], PlanningBusinessProjection.Build(state, global: false)["requirements"]!.AsArray()
            .Select(row => row!["id"]!.ToString()));
        var complete = PlanningBusinessProjection.Build(state, global: true);
        Assert.Equal(["work", "later"], complete["requirements"]!.AsArray().Select(row => row!["id"]!.ToString()));
        Assert.Equal(global, Assert.Single(complete["globalConstraints"]!.AsArray())!["text"]!.ToString());
    }

    [Fact]
    public async Task ConsumingClosedControlRetainsReviewedNestedCallsExportsAndCleanup()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var inputs = Assert.IsType<List<TaskInput>>(state.Requirements!.Inputs);
        state.Plan = new() { Inputs = inputs.ToList(), Groups = [new()
        {
            Id = "shared", Inputs = [new() { Name = "argument", Type = new() { Kind = "number" } }],
            Body = new() { Tasks = [new() { Id = "group_value", Kind = "value", Objective = "Compute the supplied value.",
                Outputs = [new("result", new() { Kind = "arithmetic", Text = "multiply", Items = [new() { Kind = "input", Source = "argument" }, new() { Kind = "number", Number = 2 }] })] }],
                Outputs = [new("result", Output("group_value", "result"))] }
        }], Root = new() { Tasks = [
            new() { Id = "loop", Kind = "foreach", Objective = "Evaluate the collection.", Parallel = true,
                Items = new() { Kind = "array", Items = [new() { Kind = "input", Source = "x" }] },
                Body = new() { Tasks = [new() { Id = "nested", Kind = "sequence", Objective = "Own the reusable call.", Body = new()
                {
                    Tasks = [new() { Id = "invoke", Kind = "call", Group = "shared", Objective = "Invoke the reusable computation.", Inputs = [new("argument", new() { Kind = "item" })] }],
                    Outputs = [new("result", Output("invoke", "result"))],
                    Always = [new() { Id = "cleanup", Kind = "value", Objective = "Record local finalization.", Outputs = [new("value", new() { Kind = "boolean", Boolean = true })] }]
                } }], Outputs = [new("result", Output("nested", "result"))] } },
            new() { Id = "unrelated", Kind = "sequence", Objective = "Future independent work.", Body = new() { Tasks = [new()
                { Id = "future", Kind = "value", Objective = "Keep unrelated work outside this review.", Outputs = [new("value", new() { Kind = "number", Number = 9 })] }] } }] } };
        state.Construction!.OpenScopes = ["/root", "/tasks/unrelated/body"];
        state.Construction.Checkpoints.Add(new() { Sequence = 1, TaskIds = ["invoke"], RequirementIds = ["work"],
            Fragment = new() { ["businessReviewPending"] = false } });
        state.Construction.Candidate = PlanningConstruction.Apply(state, new() { Scope = "/root", RequirementIds = ["work"],
            Outputs = [new("result", Output("loop", "result"))] });
        var candidate = state.Construction.Candidate;
        Assert.Empty(TaskPlanCompiler.ValidateConstruction(candidate.Plan, state.Catalog!, state.Request,
            candidate.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics);
        var projection = PlanningBusinessProjection.Build(state, global: false);
        Assert.Equal(new[] { "loop", "nested", "invoke", "cleanup", "group_value" }, projection["actions"]!.AsArray().Select(action => action!["id"]!.ToString()));
        var call = Assert.Single(projection["actions"]!.AsArray(), action => action!["id"]!.ToString() == "invoke")!;
        Assert.Equal("item", call["arguments"]![0]!["value"]!["kind"]!.ToString());
        Assert.Equal("shared", call["group"]!.ToString());
        var body = Assert.Single(projection["scopes"]!.AsArray(), scope => scope!["id"]!.ToString() == "/tasks/nested/body")!;
        Assert.Equal("invoke", Assert.Single(body["tasks"]!.AsArray())!.ToString());
        Assert.Equal("cleanup", Assert.Single(body["cleanup"]!.AsArray())!.ToString());
        Assert.DoesNotContain(projection["actions"]!.AsArray(), action => action!["id"]!.ToString() is "unrelated" or "future");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectScopeExportsRetainTheOriginalMeaningOfConsumedOperationPorts(bool nested)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var capability = Contract(state);
        var candidate = state.Construction!.Candidate!;
        var producer = Operation(capability.Id);
        if (nested)
            candidate.Plan.Root.Tasks.Add(new() { Id = "boundary", Kind = "sequence", Objective = "Expose the observed document.",
                Body = new() { Tasks = [producer], Outputs = [new("document", Output("record", "content"))] } });
        else
        {
            candidate.Plan.Root.Tasks.Add(producer);
            candidate.Plan.Root.Outputs.Add(new("document", Output("record", "content")));
        }
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        Assert.Empty(TaskPlanCompiler.ValidateConstruction(candidate.Plan, state.Catalog!, state.Request,
            candidate.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics);
        var original = JsonSerializer.Serialize(capability, PlanningJsonContext.Default.PlanningCapability);
        var projection = PlanningBusinessProjection.Build(state, global: true);
        var action = Assert.Single(projection["actions"]!.AsArray(), action => action!["id"]!.ToString() == "record")!;
        var port = Assert.Single(action["ports"]!.AsArray(), port => port!["direction"]!.ToString() == "output")!;
        Assert.Equal("content", port["name"]!.ToString());
        Assert.Equal("Complete original document contents; never a document identity.", port["description"]!.ToString());
        Assert.Equal("string", port["type"]!.ToString());
        Assert.Equal("doc/7", action["arguments"]![0]!["value"]!["text"]!.ToString());
        Assert.Equal(original, JsonSerializer.Serialize(capability, PlanningJsonContext.Default.PlanningCapability));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalExportClaimsIncludeTheExactOlderProducerAndItsArguments(bool transition)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var capability = Contract(state);
        state.Plan!.Root.Tasks.Add(Operation(capability.Id));
        var candidate = state.Construction!.Candidate!;
        candidate.Plan.Root.Tasks.Insert(0, Operation(capability.Id));
        if (transition)
            candidate.Extension.BoundaryTransitions = [new() { Scope = "/root", RequirementIds = ["work"],
                Outputs = [new("document", Output("record", "content"))] }];
        else
            candidate.Plan.Root.Outputs.Add(new("document", Output("record", "content")));
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        var projection = PlanningBusinessProjection.Build(state, global: false);
        var action = Assert.Single(projection["actions"]!.AsArray(), action => action!["id"]!.ToString() == "record")!;
        Assert.Equal("Read the requested original document; the identity and contents are distinct text values.", action["meaning"]!.ToString());
        Assert.Equal("doc/7", action["arguments"]![0]!["value"]!["text"]!.ToString());
        Assert.Equal("content", Assert.Single(action["ports"]!.AsArray(), port => port!["direction"]!.ToString() == "output")!["name"]!.ToString());
        Assert.Null(projection["fragment"]);
        Assert.Null(projection["transitions"]);
        Assert.Equal("read", action["effect"]!.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContinuationMechanicsStayOutOfBusinessReviewWhileActualProducerRemainsVisible(bool supersedeNavigation)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var capability = Contract(state);
        var candidate = state.Construction!.Candidate!;
        candidate.Plan.Root.Tasks.Add(Operation(capability.Id));
        candidate.TaskIds.Add("record");
        var compact = state.Construction.Compact!;
        compact.SuspendedSteps = [Consumer("parent", null, "Write the original document contents to the report.", "Complete original document contents, not its identity."),
            Consumer("child", "parent", "Normalize the document contents without losing facts.", "The complete document text to normalize.")];
        candidate.Extension.ContinuationBinding = new() { ContinuationId = "parent", Binding = Output("record", "content"),
            DischargedContinuationIds = supersedeNavigation ? ["child"] : [] };
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        var (context, request) = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, global: false);
        Assert.Null(context["continuation"]);
        Assert.Null(context["fragment"]);
        Assert.Null(context["transitions"]);
        Assert.Null(context["claims"]!["closedScopes"]);
        Assert.DoesNotContain("prerequisite_navigation_superseded", request.Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("business_consumer_retained", request.Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("DO_NOT_PRESENT_AUTHORITY", request.Prompt, StringComparison.Ordinal);
        foreach (var key in new[] { "dependencyHashes", "sourceVersions", "requestId", "claimsHash", "responseHash" })
            Assert.DoesNotContain('"' + key + '"', request.Prompt, StringComparison.Ordinal);
        var evidence = new JsonObject { ["decision"] = new JsonObject { ["verdict"] = "needs_context", ["reason"] = "Inspect the prerequisite original.",
            ["contextRequests"] = new JsonArray("requirement:work") } };
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(evidence, request.StructuredOutputSchema!));
        var producer = Assert.Single(context["actions"]!.AsArray(), action => action!["id"]!.ToString() == "record")!;
        Assert.Equal("Complete original document contents; never a document identity.",
            Assert.Single(producer["ports"]!.AsArray(), port => port!["direction"]!.ToString() == "output")!["description"]!.ToString());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task FreeTextPolicyConstraintsRemainExactAndGroundableWithoutInventedSourceLinks(bool global, bool catalogPolicy)
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        const string instruction = "Do not read documents or create external audit records; use the supplied number only.";
        state.Catalog!.Policy = JsonSerializer.Deserialize(JsonSerializer.Serialize(state.Request.Policy,
            PlanningJsonContext.Default.PlanningPolicy), PlanningJsonContext.Default.PlanningPolicy)!;
        if (catalogPolicy) state.Catalog.Policy.Instructions = instruction;
        else state.Request.Policy.Instructions = instruction;
        var capability = Contract(state);
        var candidate = state.Construction!.Candidate!;
        candidate.Plan.Root.Tasks.Add(Operation(capability.Id));
        candidate.TaskIds.Add("record");
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        var (context, request) = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, global);
        var id = catalogPolicy ? "catalog-policy:instructions" : "policy:instructions";
        var original = Assert.Single(context["globalConstraints"]!.AsArray(), item => item!["id"]!.ToString() == id)!;
        Assert.Equal(instruction, original["text"]!.ToString());
        Assert.Null(original["evidence"]);
        var report = new JsonObject { ["decision"] = new JsonObject { ["verdict"] = "needs_change",
            ["reason"] = "The document read violates the exact no-document-read policy.",
            ["obligations"] = new JsonArray(id), ["targets"] = new JsonArray("record") } };
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(report, request.StructuredOutputSchema!));
        Assert.DoesNotContain("source:" + id, request.Prompt, StringComparison.Ordinal);
        var index = context["globalConstraints"]!.AsArray().IndexOf(original);
        var action = context["actions"]!.AsArray().Select((item, position) => (item, position)).Single(item => item.item!["id"]!.ToString() == "record").position;
        Assert.True(HybridWorkflowPlanner.ConstructionBusinessFindingSupported(context, new JsonObject
        { ["evidence"] = new JsonArray("/globalConstraints/" + index, "/actions/" + action) }));
    }

    [Fact]
    public async Task LocalGroupReviewPresentsItsIsolatedDeclarationAndAccessedFields()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var candidate = state.Construction!.Candidate!;
        const string path = "/groups/normalize/body";
        candidate.Plan.Root.Tasks.Clear();
        candidate.Plan.Inputs.Add(new() { Name = "document", Type = new() { Kind = "number" } });
        candidate.Plan.Groups = [new() { Id = "normalize", Inputs = [new() { Name = "document", Type = new() { Kind = "object",
            Fields = [new() { Name = "content", Type = new() { Kind = "string", Nullable = true } },
                new() { Name = "observations", Type = new() { Kind = "array", Items = new() { Kind = "object",
                    Fields = [new() { Name = "detail", Type = new() { Kind = "string" } }] } } },
                new() { Name = "unused", Type = new() { Kind = "string", Enum = [new string('z', 40_000)] } }] } }],
            Body = new() { Tasks = [new() { Id = "normalize_content", Kind = "value", Objective = "Return the supplied document contents.",
                Outputs = [new("content", new() { Kind = "field", Port = "content", Items = [new() { Kind = "input", Source = "document" }] })] }],
                Outputs = [new("content", Output("normalize_content", "content"))] } }];
        candidate.TaskIds = ["normalize_content"];
        candidate.Extension.Scope = path;
        candidate.Extension.CloseScopes = [path];
        candidate.Extension.BoundaryTransitions = [new() { Scope = path, RequirementIds = ["work"],
            Outputs = [new("original", new() { Kind = "input", Source = "document" })] }];
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        Assert.Empty(TaskPlanCompiler.ValidateConstruction(candidate.Plan, state.Catalog!, state.Request,
            candidate.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics);
        var projection = PlanningBusinessProjection.Build(state, global: false);
        Assert.Empty(projection["inputs"]!.AsArray());
        Assert.DoesNotContain(projection["scopes"]!.AsArray(), scope => scope!["id"]!.ToString() == "/root");
        var group = Assert.Single(projection["groups"]!.AsArray())!;
        Assert.Equal("normalize", group["id"]!.ToString());
        var input = Assert.Single(group["inputs"]!.AsArray())!;
        Assert.Equal("document", input["name"]!.ToString());
        Assert.Equal("object", input["type"]!["kind"]!.ToString());
        Assert.False(input["type"]!["additionalProperties"]!.GetValue<bool>());
        var objectField = input["type"]!["fields"]!.AsArray().Single(item => item!["name"]!.ToString() == "observations");
        Assert.Equal("detail", objectField!["type"]!["items"]!["fields"]![0]!["name"]!.ToString());
        Assert.True(objectField["type"]!["items"]!["fields"]![0]!["required"]!.GetValue<bool>());
        Assert.False(objectField["type"]!["items"]!["additionalProperties"]!.GetValue<bool>());
        Assert.Null(objectField["type"]!["additionalProperties"]);
        var field = Assert.Single(input["accessedFields"]!.AsArray())!;
        Assert.Equal("content", field["path"]![0]!.ToString());
        Assert.Equal("string", field["type"]!["kind"]!.ToString());
        Assert.True(field["type"]!["nullable"]!.GetValue<bool>());
        Assert.Empty(projection["publicOutputs"]!.AsArray());
        Assert.DoesNotContain(new string('z', 100), projection.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TransformReviewRetainsItsNestedExecutableResultShapeWithoutUnrelatedInputSchema()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var candidate = state.Construction!.Candidate!;
        candidate.Plan.Inputs.Add(new() { Name = "observation", Type = new() { Kind = "string" } });
        candidate.Plan.Inputs.Add(new() { Name = "unused", Type = new() { Kind = "string", Enum = [new string('z', 40_000)] } });
        candidate.Plan.Root.Tasks = [new() { Id = "extract", Kind = "transform", Mode = "extract",
            Objective = "Extract complete observed document contents separately from document identities; preserve missing contents as null.",
            Inputs = [new("data", new() { Kind = "input", Source = "observation" })],
            ResultType = new() { Kind = "object", Fields = [new() { Name = "documents", Type = new() { Kind = "array", Items = new() { Kind = "object", Fields =
            [new() { Name = "identity", Type = new() { Kind = "string", Enum = ["first", "second"] } }, new() { Name = "content", Type = new() { Kind = "string", Nullable = true } }] } } }] } }];
        candidate.TaskIds = ["extract"];
        candidate.Hash = PlanningConstruction.Hash(candidate.Plan);
        Assert.Empty(TaskPlanCompiler.ValidateConstruction(candidate.Plan, state.Catalog!, state.Request,
            candidate.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics);
        var projection = PlanningBusinessProjection.Build(state, global: false);
        var action = Assert.Single(projection["actions"]!.AsArray())!;
        Assert.Equal("extract", action["mode"]!.ToString());
        Assert.Equal(candidate.Plan.Root.Tasks[0].Objective, action["instruction"]!.ToString());
        var documents = Assert.Single(action["result"]!["fields"]!.AsArray())!;
        Assert.Equal("documents", documents["name"]!.ToString());
        Assert.True(documents["required"]!.GetValue<bool>());
        Assert.Equal("array", documents["type"]!["kind"]!.ToString());
        var fields = documents["type"]!["items"]!["fields"]!.AsArray();
        Assert.Equal(new[] { "identity", "content" }, fields.Select(field => field!["name"]!.ToString()));
        Assert.False(fields[0]!["type"]!["nullable"]!.GetValue<bool>());
        Assert.Equal(new[] { "first", "second" }, fields[0]!["type"]!["enum"]!.AsArray().Select(value => value!.ToString()));
        Assert.True(fields[1]!["type"]!["nullable"]!.GetValue<bool>());
        Assert.All(fields, field => Assert.True(field!["required"]!.GetValue<bool>()));
        Assert.DoesNotContain(new string('z', 100), projection.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("observation", Assert.Single(projection["inputs"]!.AsArray())!["name"]!.ToString());
        Assert.DoesNotContain("$defs", projection.ToJsonString(), StringComparison.Ordinal);
    }

    private static PlanningConstructionSuspendedStep Consumer(string id, string? parent, string objective, string need) => new()
    {
        Id = id, ParentId = parent, Status = "waiting", Consumer = new() { Id = id + "_step", Scope = "/root", Objective = objective,
            RequirementIds = ["work"], ExpectedOutputs = ["An exact document contribution."] },
        Prerequisite = new() { Need = need, ExpectedType = new() { Kind = "string" }, EvidenceAddresses = ["source:request:0:clause:0"] },
        DependencyHashes = new() { ["DO_NOT_PRESENT_AUTHORITY"] = new string('b', 64) },
        SourceVersions = new() { ["DO_NOT_PRESENT_AUTHORITY"] = new string('c', 64) }
    };
    private static TaskValue Output(string source, string port) => new() { Kind = "output", Source = source, Port = port };
    private static PlanTask Operation(string operation) => new() { Id = "record", Kind = "operation", Operation = operation,
        Objective = "Read the original contents.", Inputs = [new("document", new() { Kind = "string", Text = "doc/7" })] };
    private static PlanningCapability Contract(PlanningSession state)
    {
        var capability = new PlanningCapability
        {
            Id = "read_document", Version = "original", StepType = "mcp.call", Kind = "tool", Server = "documents", Method = "read", EffectKind = "read",
            Description = "Read the requested original document; the identity and contents are distinct text values.",
            InputSchema = JsonNode.Parse("""{"type":"object","properties":{"document":{"type":"string","description":"Exact document identity."}},"required":["document"],"additionalProperties":false}""")!.AsObject(),
            OutputSchema = JsonNode.Parse("""{"type":"object","properties":{"identity":{"type":"string","description":"Document identity, never its contents."},"content":{"type":"string","description":"Complete original document contents; never a document identity."}},"required":["identity","content"],"additionalProperties":false}""")!.AsObject()
        };
        state.Catalog!.Capabilities.Add(capability);
        state.Catalog.AllowedStepTypes.Add("mcp.call");
        return capability;
    }
}
