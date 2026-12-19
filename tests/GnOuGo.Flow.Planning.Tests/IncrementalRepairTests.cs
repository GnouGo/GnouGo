using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class IncrementalRepairTests
{
    [Fact]
    public void RevalidatingAnOrderEdgeDoesNotProveAChangedValue()
    {
        var plan = new TaskPlan();
        plan.Root.Tasks.AddRange([
            Value("source"), Value("left", "source"), Value("right", "source"),
            new() { Id = "write", Kind = "operation", Operation = "store", DependsOn = ["left"],
                Inputs = [new("file", Output("right"))], Requires = new() { Kind = "present", Source = "source" } },
            new() { Id = "notify", Kind = "operation", Operation = "store", DependsOn = ["write"] },
            Value("independent")]);
        var catalog = new PlanningCatalog { Capabilities = [new() { Id = "store", EffectKind = "write",
            InputSchema = new() { ["properties"] = new System.Text.Json.Nodes.JsonObject
                { ["file"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "string" } } },
            ArtifactContract = new(1, [], [new("workspace.file", "/file", true)]) }] };
        var graph = new TaskPlanDependencies(new TaskPlanSymbols(plan), catalog);
        Assert.Equal(TaskDependency.Order | TaskDependency.Effect, graph.Consumers("left").Single().Value);
        Assert.Equal(TaskDependency.Data | TaskDependency.Resource, graph.Consumers("right").Single().Value);
        Assert.Equal(TaskDependency.Control, graph.Consumers("source").Single(pair => pair.Key == "write").Value);
        Assert.Equal(["left", "notify", "right", "source", "write"], graph.Impact(["source"]).Affected.Order(StringComparer.Ordinal));
        Assert.Equal(["left"], graph.Impact(["left"], includeOrder: false).Affected);
        Assert.Equal(["right", "write"], graph.Impact(["right"], includeOrder: false).Affected.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AChildReopensItsOwnersWithoutRemovingSiblingBranches()
    {
        var loop = new PlanTask { Id = "loop", Kind = "foreach", Body = new() { Tasks = [Value("inside")] } };
        var branch = new PlanTask { Id = "choose", Kind = "conditional",
            Body = new() { Tasks = [loop] }, Otherwise = new() { Tasks = [Value("sibling")] } };
        var plan = new TaskPlan { Groups = [new() { Id = "work", Body = new() { Tasks = [branch] } }],
            Root = new() { Tasks = [new() { Id = "use", Kind = "call", Group = "work" }, Value("end", "use")] } };
        var graph = new TaskPlanDependencies(new TaskPlanSymbols(plan));
        var (affected, unavailable) = graph.Impact(["inside"]);
        Assert.Equal(["end", "inside", "use"], affected.Order(StringComparer.Ordinal));
        Assert.Equal(["choose", "end", "inside", "loop", "use"], unavailable.Order(StringComparer.Ordinal));
        Assert.Contains("sibling", graph.Impact(["choose"]).Affected);
    }

    [Fact]
    public void ImpactMatchesReachabilityAcrossFanInFanOutAndRestarts()
    {
        var random = new Random(819);
        for (var trial = 0; trial < 32; trial++)
        {
            var plan = new TaskPlan();
            for (var i = 0; i < 24; i++)
            {
                var task = Value("t" + i);
                foreach (var previous in plan.Root.Tasks.Where(_ => random.Next(5) == 0))
                    task.DependsOn.Add(previous.Id);
                plan.Root.Tasks.Add(task);
            }
            var seeds = new[] { "t" + random.Next(8), "t" + random.Next(16) };
            var expected = seeds.ToHashSet(StringComparer.Ordinal);
            foreach (var task in plan.Root.Tasks)
                if (task.DependsOn.Any(expected.Contains)) expected.Add(task.Id);
            var restored = PlanningConstruction.Clone(plan);
            restored.Root.Tasks.Reverse();
            var graph = new TaskPlanDependencies(new TaskPlanSymbols(restored));
            Assert.True(expected.SetEquals(graph.Impact(seeds).Affected));
            Assert.True(expected.SetEquals(graph.Impact(expected).Affected));
            Assert.True(expected.SetEquals(new TaskPlanDependencies(new TaskPlanSymbols(plan)).Impact(seeds.Reverse()).Affected));
        }
    }

    [Fact]
    public async Task RejectedBehaviorSurvivesFreshLabelsAlternationAndRestart()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        PlanningConstructionCandidate Candidate(string id, string argument, bool cleanup = false)
        {
            var task = new PlanTask { Id = id, Objective = "label " + id, Operation = "send",
                Inputs = [new("text", new() { Kind = "string", Text = argument })] };
            var plan = new TaskPlan();
            (cleanup ? plan.Root.Always : plan.Root.Tasks).AddRange([task, Value("consumer_" + id, id)]);
            return new() { BaseHash = PlanningConstruction.Hash(state.Plan), Plan = plan, Hash = PlanningConstruction.Hash(plan),
                Extension = new() { Scope = "/root" }, TaskIds = [id, "consumer_" + id] };
        }
        PlanningConstruction.RecordRejection(state, Candidate("a", "one"));
        PlanningConstruction.RecordRejection(state, Candidate("b", "two"));
        var restored = BusinessReviewProtocolTests.Clone(state);
        var before = JsonSerializer.Serialize(restored, PlanningJsonContext.Default.PlanningSession);
        Assert.True(PlanningConstruction.PreviouslyRejected(restored, Candidate("c", "one")));
        Assert.False(PlanningConstruction.PreviouslyRejected(restored, Candidate("c", "three")));
        Assert.False(PlanningConstruction.PreviouslyRejected(restored, Candidate("c", "one", cleanup: true)));
        Assert.Equal(before, JsonSerializer.Serialize(restored, PlanningJsonContext.Default.PlanningSession));
    }

    [Fact]
    public async Task TwoLocalCorrectionsRestoreTheDiamondAndBothBranchesAfterInterruption()
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        var construction = state.Construction!;
        var block = construction.Compact!.CurrentBlockId!;
        state.Plan = construction.Candidate!.Plan;
        construction.Candidate = null;
        static TaskScope Branch(string id) => new()
        {
            Tasks = [new() { Id = id, Kind = "value", Objective = "Retain the selected result.", Outputs = [new("result", Output("join"))] }],
            Outputs = [new("result", Output(id))]
        };
        var independent = Value("independent");
        independent.Objective = "Keep the separate text.";
        state.Plan.Root.Tasks.AddRange([
            new() { Id = "left", Kind = "value", Objective = "Retain the first copy.", Outputs = [new("result", Output("compute"))] },
            new() { Id = "right", Kind = "value", Objective = "Retain the second copy.", Outputs = [new("result", Output("compute"))] },
            new() { Id = "join", Kind = "value", Objective = "Check both results together.", DependsOn = ["left", "right"],
                Outputs = [new("result", new() { Kind = "predicate", Predicate = "equal", Items = [Output("left"), Output("right")] })] },
            new() { Id = "choose", Kind = "conditional", Objective = "Return the observed comparison.", Condition = Output("join"),
                Body = Branch("matched"), Otherwise = Branch("different") }, independent]);
        var compute = state.Plan.Root.Tasks[0];
        compute.Outputs[0].Value.Items[1] = new() { Kind = "number", Number = 3 };
        Checkpoint(state, "", new TaskPlanSymbols(state.Plan).Tasks.Keys);
        AssertValid(state.Plan);
        var reusedDefinitions = 0;
        await Correct("compute", "Use the requested factor.", kept: 1, reused: 6);
        await Correct("join", "Require a check of the first copy before comparing.", kept: 4, reused: 3);
        Assert.Equal(2, state.Construction!.Invalidations.Count);
        Assert.Equal(["left", "right", "check"], state.Plan!.Root.Tasks.Single(task => task.Id == "join").DependsOn);
        Assert.Equal(2, state.Plan.Root.Tasks[0].Outputs[0].Value.Items[1].Number);
        Assert.Equal(9, new TaskPlanSymbols(state.Plan).Tasks.Count);
        TestRuntime.Observe(state, reusedDefinitions: reusedDefinitions);

        async Task Correct(string target, string reason, int kept, int reused)
        {
            var original = PlanningConstruction.Clone(state.Plan!);
            var baseline = PlanningConstruction.Hash(original);
            var before = new TaskPlanSymbols(original);
            var review = BusinessReviewProtocolTests.Clone(state);
            var pending = review.Construction!;
            pending.Compact!.CurrentStep = new() { Id = "claim", BlockId = block, Kind = "close", Scope = "/root",
                RequirementIds = ["work"], BaseHash = baseline, Objective = reason, DiscoveryComplete = true };
            pending.Candidate = PlanningConstruction.Apply(review, new() { Scope = "/root", RequirementIds = ["work"], CompleteBlock = true });
            PlanningCompactConstruction.StageCommitments(review, null, pending.Candidate);
            runtime.Respond = (_, _) => new() { Json = new JsonObject { ["decision"] = new JsonObject {
                ["verdict"] = "needs_change", ["reason"] = reason, ["obligations"] = new JsonArray("work"), ["targets"] = new JsonArray(target) } } };
            review = await BusinessReviewProtocolTests.Advance(review, runtime);
            var finding = review.Construction!.Candidate!.Reviews.Last().DeepClone();
            state.Construction!.Compact!.RejectedSteps.Add(new JsonObject { ["candidateHash"] = baseline,
                ["step"] = new JsonObject { ["blockId"] = block }, ["reviews"] = new JsonArray(finding) });
            PlanningConstruction.Rollback(state, target, reason);
            state = BusinessReviewProtocolTests.Clone(state);
            var invalidation = state.Construction!.Invalidations.Last();
            Assert.Equal(kept, new TaskPlanSymbols(state.Plan!).Tasks.Count);
            Assert.Equal(reused + 1, invalidation.Tasks.Count);
            Assert.True(new TaskPlanDependencies(before).Impact([target]).Affected.SetEquals(invalidation.Tasks.Select(t => t.Id)));
            var changed = PlanningConstruction.Clone(original).Root.Tasks.Single(task => task.Id == target);
            var repairBase = invalidation.AfterHash;
            if (target == "compute") changed.Outputs[0].Value.Items[1] = new() { Kind = "number", Number = 2 };
            else
            {
                state.Plan!.Root.Tasks.Add(new() { Id = "check", Kind = "value", Objective = reason, Requires = new()
                    { Kind = "predicate", Predicate = "equal", Items = [Output("left"), Output("compute")] } });
                Checkpoint(state, repairBase, ["check"]);
                state.Construction!.Checkpoints[^1].Step!.BlockId = "prerequisites";
                repairBase = PlanningConstruction.Hash(state.Plan);
                changed.DependsOn.Add("check");
            }
            state.Plan!.Root.Tasks.Add(changed);
            PlanningConstruction.RestoreRebuildPositions(state, state.Plan, new HashSet<string> { target });
            Checkpoint(state, repairBase, [target]);
            state = BusinessReviewProtocolTests.Clone(state);
            if (target == "join")
            {
                var broken = BusinessReviewProtocolTests.Clone(state);
                broken.Construction!.Checkpoints[^1].BaseHash = baseline;
                Assert.Null(PlanningCompactConstruction.PrepareAcceptedTransition(broken, out _));
                var foreign = BusinessReviewProtocolTests.Clone(state);
                foreign.Construction!.Checkpoints[^1].Step!.BlockId = "prerequisites";
                Assert.Null(PlanningCompactConstruction.PrepareAcceptedTransition(foreign, out _));
            }
            var restored = PlanningCompactConstruction.PrepareAcceptedTransition(state, out var resolution);
            Assert.Equal("restore_accepted_definitions", resolution);
            var candidate = BusinessReviewProtocolTests.Clone(restored!).Construction!.Candidate!;
            Assert.False(candidate.BusinessReviewed);
            Assert.Equal(reused, candidate.TaskIds.Count);
            reusedDefinitions += candidate.TaskIds.Count;
            Assert.Equal(PlanningConstruction.Hash(state.Plan), candidate.BaseHash);
            Assert.Empty(PlanningConstruction.RebuildFindings(state, candidate.Plan, complete: true));
            AssertValid(candidate.Plan);
            var after = new TaskPlanSymbols(candidate.Plan);
            Assert.Equal([target], before.Tasks.Keys.Where(id => !JsonNode.DeepEquals(PlanningConstruction.TaskNode(before.Tasks[id].Task),
                PlanningConstruction.TaskNode(after.Tasks[id].Task))));
            Assert.Equal(invalidation.Tasks.Select(task => task.Id).Except([target]).Order(), candidate.TaskIds.Order());
            state.Plan = candidate.Plan;
            Checkpoint(state, candidate.BaseHash, candidate.TaskIds);
        }

        void Checkpoint(PlanningSession session, string baseline, IEnumerable<string> ids)
        {
            var history = session.Construction!.Checkpoints;
            history.Add(new() { Sequence = history.Count + 1, PlanHash = PlanningConstruction.Hash(session.Plan), BaseHash = baseline,
                TaskIds = [.. ids], Step = new() { BlockId = block, Scope = "/root" }, Fragment = new() { ["businessReviewPending"] = true } });
        }

        void AssertValid(TaskPlan plan) => Assert.Empty(TaskPlanCompiler.ValidateConstruction(plan, state.Catalog!, state.Request,
            state.Construction!.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics);
    }

    [Fact]
    public async Task RevisionsReopenControlAndClosureReviewsAcrossBlocksWithoutGrantingSiblingEdits()
    {
        var (state, _) = await BusinessReviewProtocolTests.Ready();
        var construction = state.Construction!;
        var plan = new TaskPlan { Root = new() { Tasks = [
            new() { Id = "route", Kind = "conditional", Condition = new() { Kind = "boolean", Boolean = true },
                Body = new() { Tasks = [Value("first")], Outputs = [new("result", Output("first"))] },
                Otherwise = new() { Tasks = [Value("second")], Outputs = [new("result", Output("second"))] } },
            Value("publish", "route")] } };
        state.Plan = plan;
        construction.Requirements.Clear();
        foreach (var id in new[] { "first", "second", "route", "publish" })
        {
            construction.Requirements.Add(new() { Id = id, Status = "closed" });
            construction.Checkpoints.Add(new() { Sequence = construction.Checkpoints.Count + 1,
                RequirementIds = [id], TaskIds = [id], Step = new() { BlockId = id } });
        }
        construction.Checkpoints.Add(new() { Sequence = 5, RequirementIds = ["route"], ClosedRequirementIds = ["route"] });
        construction.Checkpoints.Add(new() { Sequence = 6, ImportedTaskIds = ["route"] });
        foreach (var (target, sibling) in new[] { ("first", "second"), ("second", "first") })
        {
            construction = state.Construction!;
            var edited = PlanningConstruction.Clone(state.Plan!);
            new TaskPlanSymbols(edited).Tasks[target].Task.Outputs[0].Value.Text = "changed";
            var path = "/tasks/" + target + "/outputs/result";
            construction.Candidate = new() { Plan = edited, BaseHash = PlanningConstruction.Hash(state.Plan), AuthorizedPaths = [path] };
            PlanningConstruction.InvalidateRevisedCheckpoints(state);
            state = BusinessReviewProtocolTests.Clone(state);
            construction = state.Construction!;
            Assert.Equal([path], construction.Candidate!.AuthorizedPaths);
            Assert.Equal(new[] { target, "publish" }.Order(), construction.Candidate.TaskIds.Order());
            Assert.Equal([sibling], construction.Requirements.Where(r => r.Status == "closed").Select(r => r.Id));
            Assert.Equal([sibling], construction.Checkpoints.Where(cp => cp.InvalidatedTaskIds.Count == 0).Select(cp => cp.Step!.BlockId));
            Assert.All(construction.Checkpoints.Where(cp => cp.Step?.BlockId != sibling),
                cp => Assert.True(cp.Fragment["businessReviewPending"]!.GetValue<bool>()));
            PlanningConstruction.DiscardCandidateInvalidations(state);
            Assert.All(construction.Requirements, r => Assert.Equal("closed", r.Status));
            Assert.All(construction.Checkpoints, cp =>
            {
                Assert.Empty(cp.InvalidatedTaskIds);
                Assert.Null(cp.Fragment["businessReviewPending"]);
            });
        }
    }

    private static TaskValue Output(string id) => new() { Kind = "output", Source = id, Port = "result" };
    private static PlanTask Value(string id, string? source = null) => new() { Id = id, Kind = "value",
        Outputs = [new("result", source is null ? new() { Kind = "string", Text = "ok" } : Output(source))] };
}
