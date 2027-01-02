using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class BusinessProgressTests
{
    [Theory]
    [InlineData("ABA", 2, 3)]
    [InlineData("ABAB", 2, 4)]
    [InlineData("ABAABA", 3, 6)]
    [InlineData("ABBABB", 3, 6)]
    [InlineData("ABABAB", 2, 6)]
    [InlineData("ABCABC", 3, 6)]
    [InlineData("BAABABAB", 2, 6)]
    [InlineData("ABABABAB", 2, 8)]
    [InlineData("ABCA", 3, 4)]
    [InlineData("ABC", 0, 0)]
    [InlineData("AA", 1, 2)]
    public void CyclesRequireUnchangedUsefulStateAndConsecutiveCompletedAttempts(string actions, int period, int calls)
    {
        var state = PlannerFixture.Session();
        state.Request.Options["diagnostic_progress_policy"] = "advisory-v1";
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        state.RequestMeasurements = [];
        foreach (var (index, action) in actions.Index())
        {
            var id = "issued-" + index;
            state.RequestMeasurements.Add(new() { RequestId = id, Phase = "construction_implementation",
                Admission = "admitted", Result = "complete", Transitions = [new(index, "administrative", 0, 0, 0, index + 1)] });
            PlanningProgress.AssessAttempt(state, "construction_implementation", new JsonObject
            {
                ["evidenceRequests"] = new JsonArray("page:" + action), ["reason"] = "Cosmetic change " + index
            }, id);
        }
        state = PlannerFixture.Clone(state);
        Assert.Equal((period, calls), PlanningProgress.RepeatedCycle(state));
        if (period == 0) return;
        var changed = PlannerFixture.Clone(state);
        changed.Request.Policy.DeniedCapabilityIds.Add("denied-after-read");
        Assert.Equal(default, PlanningProgress.RepeatedCycle(changed));
        var previous = state.RequestMeasurements![^2];
        previous.Transitions = [new(1, "administrative", 0, 0, 0, 2) { Signals = ["checkpoint_accepted", "equivalent_read"] }];
        Assert.Equal((period, calls), PlanningProgress.RepeatedCycle(state));
        previous.Result = null;
        Assert.Equal(default, PlanningProgress.RepeatedCycle(state));
        previous.Result = "complete";
        previous.Transitions = [new(1, "administrative", 0, 0, 0, 0) { Signals = ["prerequisite_bound"] }];
        Assert.Equal(default, PlanningProgress.RepeatedCycle(state));
        previous.Transitions = [new(1, "new_evidence", 1, 0, 0, 0)];
        Assert.Equal(default, PlanningProgress.RepeatedCycle(state));
    }

    [Fact]
    public void MixedReadsAndContributionsDoNotHideUnreviewedResults()
    {
        var state = PlannerFixture.Session();
        state.Construction!.Requirements.Add(new() { Id = "obligation", Status = "in_progress" });
        var window = state.Construction.Limits.MaxNonProductiveModelCalls!.Value;
        state.Usage = new() { EstimatedCostCurrency = "EUR", CostEstimateAvailable = true };
        for (var i = 1; i <= window; i++)
        {
            state.ModelCalls++;
            state.ActiveMilliseconds += 100;
            state.Usage = state.Usage with { EstimatedCost = i * 0.1m };
            state.Construction.Checkpoints.Add(new() { Sequence = i,
                Progress = new(i, state.ActiveMilliseconds, state.Usage.EstimatedCost, "EUR", 1, i == 1 ? 1 : 0, 0) });
            state.Construction.Evidence = new() { ["schema:field" + i] = new JsonObject() };
        }
        state = PlannerFixture.Clone(state);
        var context = new JsonObject();
        PlanningCompactConstruction.AddEvidenceStall(state, context);
        var stalled = Assert.IsType<JsonObject>(context["businessStall"]);
        Assert.Equal(window, stalled["callsWithoutClosure"]!.GetValue<int>());
        Assert.Contains("obligation", stalled["openRequirements"]!.ToJsonString());
        var intervals = PlanningProgress.DeliveryIntervals(state)!;
        Assert.Equal(0, intervals["sinceAcceptedBehavior"]!["logicalCalls"]!.GetValue<int>());
        Assert.Equal(window - 1, intervals["sincePublicBinding"]!["logicalCalls"]!.GetValue<int>());
        Assert.Equal(window * 100, intervals["sinceClosedObligation"]!["activeMs"]!.GetValue<double>());
        Assert.Equal(window * 0.1m, intervals["sinceClosedObligation"]!["estimatedCost"]!.GetValue<decimal>());
        state.Construction!.Checkpoints[^1].Progress = state.Construction.Checkpoints[^1].Progress! with
            { NewBehaviors = 0, ChangedPublicBindings = 1, NewlyClosedRequirements = 1 };
        intervals = PlanningProgress.DeliveryIntervals(state)!;
        Assert.Equal(1, intervals["sinceAcceptedTask"]!["logicalCalls"]!.GetValue<int>());
        Assert.Equal(100d, intervals["sinceAcceptedTask"]!["activeMs"]!.GetValue<double>());
        Assert.Equal(0.1m, intervals["sinceAcceptedTask"]!["estimatedCost"]!.GetValue<decimal>());
        Assert.Equal(0, intervals["sincePublicBinding"]!["logicalCalls"]!.GetValue<int>());
        Assert.Equal(0, intervals["sinceClosedObligation"]!["logicalCalls"]!.GetValue<int>());
        context.Clear();
        PlanningCompactConstruction.AddEvidenceStall(state, context);
        Assert.Null(context["businessStall"]);
    }

    [Fact]
    public void CoincidentStallsShareOneBoundedPageOfOpenWork()
    {
        var (state, _) = CompactDeferredBindingTests.Ready(false);
        state.RequestMeasurements = [];
        state.StrategyAttempts = [];
        var compact = state.Construction!.Compact!;
        state.ModelCalls = state.Construction.Limits.MaxNonProductiveModelCalls!.Value;
        state.Construction.Checkpoints.Add(new() { Sequence = 1, Progress = new(1, 0, null, null, 1, 0, 0) });
        for (var index = 0; index < 2; index++)
        {
            var id = "issued-" + index;
            state.StrategyAttempts.Add(new() { ["requestId"] = id, ["phase"] = "construction_implementation",
                ["blockId"] = compact.CurrentBlockId, ["repeated"] = true, ["identity"] = "consult",
                ["strategy"] = new JsonObject { ["action"] = new JsonObject { ["evidenceRequests"] = new JsonArray("page:interfaces:" + index) } } });
            state.RequestMeasurements.Add(new() { RequestId = id, Admission = "admitted", Result = "complete",
                Transitions = [new(index, "administrative", 0, 0, 0, 0)] });
        }
        int Size(int count)
        {
            state.Requirements!.Outputs = Enumerable.Range(0, count).Select(i => new TaskInput
                { Name = $"public_result_{i:D3}", Required = true, Type = new() { Kind = "string" } }).ToList();
            state.StrategyAttempts![^1]["usefulState"] = PlanningProgress.Fingerprint(state);
            var context = new JsonObject();
            PlanningCompactConstruction.AddEvidenceStall(state, context);
            Assert.Equal(8, context["businessStall"]!["missingOutputs"]!.AsArray().Count);
            Assert.Equal(count, context["businessStall"]!["missingOutputCount"]!.GetValue<int>());
            foreach (var key in new[] { "repeatedDecision", "stalledEvidence" })
            {
                Assert.Null(context[key]!["missingOutputs"]);
                Assert.Equal("/businessStall", context[key]!["workAt"]!.ToString());
            }
            return context.ToJsonString().Length;
        }
        Assert.InRange(Size(500) - Size(50), 0, 2);
    }

    [Fact]
    public void FreshMetadataCannotErasePriorUnproductiveCalls()
    {
        var state = PlannerFixture.Session();
        PlanningProgress.Initialize(state);
        state.Construction!.Compact!.Progress!.NonProductiveModelCalls = 3;
        state.Construction.Evidence = new() { ["schema:new"] = new JsonObject() };
        state.ModelCalls++;
        PlanningProgress.Record(state);
        Assert.Equal(3, state.Construction.Compact.Progress.NonProductiveModelCalls);
        Assert.Contains(state.Construction.Compact.Progress.Evidence, key => key.StartsWith("retrieved:schema:new:"));
    }

    [Fact]
    public void MilestoneGapsKeepZeroCallTransitionsAndNeverBridgeUnknownCheckpoints()
    {
        var state = PlannerFixture.Session();
        state.ModelCalls = 12;
        foreach (var (calls, tasks, outputs, closed) in new[] { (2,1,0,0), (5,0,0,1), (7,1,0,0), (7,0,1,0), (11,0,0,2) })
            state.Construction!.Checkpoints.Add(new() { Sequence = state.Construction.Checkpoints.Count + 1,
                Progress = new(calls, 0, null, null, tasks, outputs, closed) });
        var intervals = PlanningProgress.DeliveryIntervals(PlannerFixture.Clone(state))!;
        Assert.Equal("[5,0]", intervals["betweenAcceptedContributions"]?.ToJsonString());
        Assert.Equal("[6,0]", intervals["betweenClosedObligations"]?.ToJsonString());
        state.Construction!.Checkpoints[2].Progress = null;
        intervals = PlanningProgress.DeliveryIntervals(state)!;
        Assert.Equal("[]", intervals["betweenAcceptedContributions"]?.ToJsonString());
        Assert.Equal("[0]", intervals["betweenClosedObligations"]?.ToJsonString());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true, true)]
    public void StalledReadChoicesPreserveMissingOriginalsAndDirectoryNavigation(bool stalled, bool fullPage, bool selected = false)
    {
        var state = PlannerFixture.Session();
        state.Construction!.Evidence = new() { ["first"] = new JsonArray(1), ["second"] = new JsonArray(2) };
        var page = new JsonObject { ["evidence"] = "page:both", ["items"] = new JsonArray(
            new JsonObject { ["original"] = "first", ["evidence"] = "page:first" },
            new JsonObject { ["original"] = "second", ["evidence"] = "page:second" }) };
        var context = new JsonObject { ["retainedEvidence"] = new JsonObject { ["items"] = new JsonArray(page),
            ["values"] = new JsonObject { ["second"] = new JsonArray(fullPage ? 2 : 3) }, ["next"] = "page:next" },
            ["evidence"] = new JsonObject { ["first"] = new JsonArray(1) } };
        if (stalled) context["stalledEvidence"] = new JsonObject();
        if (selected) state.Construction.RetainedEvidencePage = "page:both";
        var choices = PlanningCompactConstruction.OfferedHistoryChoices(PlannerFixture.Clone(state), context).ToArray();
        Assert.Equal(!stalled && !selected, choices.Contains("page:first", StringComparer.Ordinal));
        Assert.Equal(!stalled && !selected || !fullPage, choices.Contains("page:second", StringComparer.Ordinal));
        Assert.Equal(!stalled && !selected || !fullPage, choices.Contains("page:both", StringComparer.Ordinal));
        Assert.Contains("page:next", choices);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(null, true, true)]
    [InlineData("prerequisite_bound", false)]
    [InlineData("dependency_satisfied", false)]
    [InlineData("checkpoint_accepted", false)]
    public void ReadsOfDifferentPagesRetainTheBusinessBlockerAcrossRestart(string? signal, bool stalled, bool uncertain = false)
    {
        var state = PlannerFixture.Session();
        state.Requirements = PlannerFixture.Requirements();
        state.Requirements.Outputs = [new() { Name = "deliverable", Type = new() { Kind = "string" }, Required = true }];
        state.Construction!.Requirements = [new() { Id = "message" }];
        state.StrategyAttempts = [];
        state.RequestMeasurements = [];
        for (var index = 0; index < 2; index++)
        {
            var id = "issued-" + index;
            state.StrategyAttempts.Add(new() { ["requestId"] = id, ["phase"] = "construction_implementation",
                ["strategy"] = new JsonObject { ["action"] = new JsonObject { ["evidenceRequests"] = new JsonArray("page:interfaces:" + index) } } });
            state.RequestMeasurements.Add(new() { RequestId = id, Admission = "admitted", Result = "complete", DurationMilliseconds = 20 + index,
                Transitions = [new(index, "new_evidence", 1, 0, 0, 0) { Signals = index == 0 && signal is not null ? [signal] : ["evidence_consultation"] }] });
        }
        state.ModelCalls = 2;
        state.ActiveMilliseconds = 130;
        state.Usage = new() { CostEstimateAvailable = true, EstimatedCost = 0.02m, EstimatedCostCurrency = "EUR" };
        if (uncertain)
        {
            var pending = new LLMJournaledAttempt(200, 30, 0.1m, 0.12m);
            var settled = pending with { VerifiedUsage = new(100, 10, 110, 0.025m, 0.03m, "receipt") };
            state.Usage = state.Usage with { UncertainCalls = 2, JournaledAttempts = new Dictionary<string, LLMJournaledAttempt>
            {
                ["earlier:attempt:1"] = pending, ["issued-0:attempt:1"] = pending, ["issued-0:attempt:2"] = settled,
                ["issued-1:attempt:1"] = settled, ["issued-10:attempt:1"] = settled
            } };
        }
        var context = new JsonObject();
        PlanningCompactConstruction.AddEvidenceStall(PlannerFixture.Clone(state), context);
        if (!stalled) { Assert.Null(context["stalledEvidence"]); return; }
        var result = context["stalledEvidence"]!;
        Assert.Equal(["page:interfaces:0", "page:interfaces:1"], result["consulted"]!.AsArray().Select(key => key!.ToString()));
        Assert.Equal(2, result["consecutiveReadCalls"]!.GetValue<int>());
        Assert.Equal("deliverable", Assert.Single(result["missingOutputs"]!.AsArray())!.ToString());
        Assert.Equal(130d, result["sinceAcceptedBehavior"]!["activeMs"]!.GetValue<double>());
        Assert.Equal(41d, result["readRequestDurationMs"]!.GetValue<double>());
        if (uncertain)
        {
            Assert.Null(result["sinceAcceptedBehavior"]!["estimatedCost"]);
            var usage = result["readAttemptUsage"]!;
            Assert.Equal(2, usage["logicalCallsWithRecordedAttempts"]!.GetValue<int>());
            Assert.Equal(3, usage["recordedPhysicalAttempts"]!.GetValue<int>());
            Assert.Equal(2, usage["pricedReceipts"]!.GetValue<int>());
            Assert.Equal(0.05m, usage["estimatedCostFromReceipts"]!.GetValue<decimal>());
            Assert.Equal("EUR", usage["currency"]!.ToString());
        }
        else Assert.Equal(0.02m, result["sinceAcceptedBehavior"]!["estimatedCost"]!.GetValue<decimal>());
    }

    [Fact]
    public void DurableCheckpointUsesFinalHostClockAndCostOnlyForTheNewMilestone()
    {
        var state = PlannerFixture.Session();
        var checkpoint = new PlanningConstructionCheckpoint { Sequence = 1, Step = new() };
        state.Construction!.Checkpoints.Add(checkpoint);
        var accounted = PlanningProgress.SettleCheckpointAccounting(state, 0);
        Assert.Equal(0, accounted);

        checkpoint.Progress = new(4, 499_061, 0.01m, "EUR", 1, 1, 1);
        state.ModelCalls = 4;
        state.ActiveMilliseconds = 420_500;
        state.Usage = new() { CostEstimateAvailable = true, EstimatedCost = 0.02m, EstimatedCostCurrency = "EUR" };
        Assert.Null(PlanningProgress.DeliveryIntervals(state)!["sinceAcceptedBehavior"]!["activeMs"]);
        accounted = PlanningProgress.SettleCheckpointAccounting(state, accounted);
        Assert.Equal(1, accounted);
        Assert.Equal(0, PlanningProgress.DeliveryIntervals(state)!["sinceClosedObligation"]!["activeMs"]!.GetValue<double>());
        Assert.Equal(0m, PlanningProgress.DeliveryIntervals(state)!["sinceAcceptedBehavior"]!["estimatedCost"]!.GetValue<decimal>());

        var resumed = PlannerFixture.Clone(state);
        resumed.ActiveMilliseconds += 30;
        resumed.Usage = resumed.Usage! with { EstimatedCost = 0.03m };
        Assert.Equal(1, PlanningProgress.SettleCheckpointAccounting(resumed, accounted));
        var interval = PlanningProgress.DeliveryIntervals(resumed)!["sinceClosedObligation"]!;
        Assert.Equal(30, interval["activeMs"]!.GetValue<double>());
        Assert.Equal(0.01m, interval["estimatedCost"]!.GetValue<decimal>());
    }

    [Fact]
    public void DiscoveryAndTentativeBehaviorDoNotResetAcceptedCheckpointIntervals()
    {
        var before = PlannerFixture.Session();
        before.Plan = new();
        before.Construction!.Requirements.Add(new() { Id = "obligation" });
        var state = PlannerFixture.Clone(before);
        state.Plan = ProducerPlan("read", "select");
        state.Plan.Root.Outputs.Add(new("result", new() { Kind = "output", Source = "select", Port = "result" }));
        state.Construction!.Checkpoints.Add(new() { Sequence = 1, Step = new(), PlanHash = PlanningConstruction.Hash(state.Plan) });
        state.ModelCalls = 3; state.ActiveMilliseconds = 20;
        state.Usage = new() { CostEstimateAvailable = true, EstimatedCost = 0.1m, EstimatedCostCurrency = "EUR" };
        PlanningProgress.RecordCheckpoint(new(before), state);
        Assert.Equal(1, state.Construction.Checkpoints[0].Progress!.ChangedPublicBindings);
        var discovered = PlannerFixture.Clone(state);
        discovered.Construction!.Evidence = new() { ["source:extra"] = "additional original" };
        discovered.ModelCalls += 2; discovered.ActiveMilliseconds += 30;
        discovered.Usage = discovered.Usage! with { EstimatedCost = 0.3m };
        PlanningProgress.RecordCheckpoint(new(state), discovered);
        var intervals = PlanningProgress.DeliveryIntervals(discovered)!;
        Assert.Equal(2, intervals["sinceAcceptedBehavior"]!["logicalCalls"]!.GetValue<int>());
        Assert.Equal(30, intervals["sinceAcceptedBehavior"]!["activeMs"]!.GetValue<double>());
        Assert.Equal(0.2m, intervals["sinceAcceptedBehavior"]!["estimatedCost"]!.GetValue<decimal>());
        Assert.True(intervals["sinceClosedObligation"]!["sinceStart"]!.GetValue<bool>());
        var reviewed = PlannerFixture.Clone(discovered);
        reviewed.Construction!.Requirements[^1].Status = "closed";
        reviewed.Construction.Checkpoints.Add(new() { Sequence = 2, Step = new(), BaseHash = PlanningConstruction.Hash(reviewed.Plan),
            PlanHash = PlanningConstruction.Hash(reviewed.Plan) });
        reviewed.ModelCalls++;
        PlanningProgress.RecordCheckpoint(new(discovered), reviewed);
        Assert.Equal(0, PlanningProgress.DeliveryIntervals(reviewed)!["sinceClosedObligation"]!["logicalCalls"]!.GetValue<int>());
        Assert.Equal(3, PlanningProgress.DeliveryIntervals(reviewed)!["sinceAcceptedBehavior"]!["logicalCalls"]!.GetValue<int>());
        reviewed.Usage = reviewed.Usage! with { UncertainCalls = 1 };
        Assert.Null(PlanningProgress.DeliveryIntervals(reviewed)!["sinceAcceptedBehavior"]!["estimatedCost"]);
        reviewed.Construction.Checkpoints[0].Progress = null;
        Assert.Null(PlanningProgress.DeliveryIntervals(reviewed)!["sinceAcceptedBehavior"]);
    }

    [Fact]
    public void RewordingBusinessCriteriaDoesNotReopenTheSameStrategy()
    {
        var state = PlannerFixture.Session();
        var first = JsonNode.Parse("""{"block":{"objective":"Read the requested records","requirementIds":["records"],"informationNeeds":["Record identifiers"],"expectedResults":["Requested records"],"dependencies":[{"resultId":"result:block_1","reason":"Use the prior identifiers"}],"successCriteria":["All original records are present"]}}""")!;
        first = new JsonObject { ["action"] = first };
        first["action"]!["kind"] = "block";
        var reworded = first.DeepClone();
        reworded["action"]!["block"]!["objective"] = "Produce the records";
        reworded["action"]!["block"]!["informationNeeds"] = new JsonArray("Known identifiers");
        reworded["action"]!["block"]!["expectedResults"] = new JsonArray("The records requested by the caller");
        reworded["action"]!["block"]!["successCriteria"] = new JsonArray("Every requested record is returned");
        Assert.Equal(PlanningProgress.Strategy(state, PlanningCompactConstruction.SelectPurpose, first),
            PlanningProgress.Strategy(state, PlanningCompactConstruction.SelectPurpose, reworded));
        reworded["action"]!["block"]!["dependencies"]![0]!["resultId"] = "result:block_2";
        Assert.NotEqual(PlanningProgress.Strategy(state, PlanningCompactConstruction.SelectPurpose, first),
            PlanningProgress.Strategy(state, PlanningCompactConstruction.SelectPurpose, reworded));
    }

    [Fact]
    public async Task RepeatedBusinessAttemptRetainsBothExactRequestsAndCanonicalEvidenceAcrossRestart()
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        state.Construction!.Candidate = null;
        state.Construction.Compact!.CurrentStep = null;
        state.Construction.Compact.CurrentBlockId = null;
        state.Construction.Compact.Blocks!.Clear();
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        var selections = 0;
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningCompactConstruction.SelectPurpose, purpose);
            selections++;
            return new() { Json = new JsonObject
            { ["action"] = new JsonObject { ["kind"] = "block", ["block"] = new JsonObject { ["objective"] = "Reworded business intent " + selections,
                    ["requirementIds"] = new JsonArray("work"), ["informationNeeds"] = new JsonArray(),
                    ["expectedResults"] = new JsonArray("A result phrased differently " + selections),
                    ["dependencies"] = new JsonArray(), ["successCriteria"] = new JsonArray(" ") } } } };
        };
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Code == "CONSTRUCTION_BLOCK_INVALID");
        state = await BusinessReviewProtocolTests.Advance(PlannerFixture.Clone(state), runtime);
        Assert.Equal(PlanningStatus.Stopped, state.Status);
        Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Code == "REPLAN_NO_PROGRESS");
        Assert.Equal(2, selections);
        var attempts = PlannerFixture.Clone(state).StrategyAttempts!;
        Assert.Equal(2, attempts.Count);
        Assert.NotEqual(attempts[0]["requestId"]!.ToString(), attempts[1]["requestId"]!.ToString());
        Assert.True(JsonNode.DeepEquals(attempts[0]["strategy"], attempts[1]["strategy"]));
        Assert.Equal(attempts[0]["usefulState"]!.ToString(), attempts[1]["usefulState"]!.ToString());
        Assert.True(attempts[1]["repeated"]!.GetValue<bool>());
        Assert.Equal("work", attempts[1]["strategy"]!["action"]!["block"]!["requirementIds"]![0]!.ToString());
    }

    [Fact]
    public async Task RenamedEmptyCheckpointsCannotBuyASeventhNonproductiveCall()
    {
        var state = PlannerFixture.Session(); state.Plan = new();
        state.Construction!.Requirements.Add(new() { Id = "result" });
        PlanningProgress.Initialize(state);
        var runtime = new TestRuntime { Respond = (_, _) => new() { Json = new JsonObject { ["navigation"] = "received" } } };
        for (var index = 0; index < 6; index++)
        {
            await PlanningModelCalls.CallAsync(state, runtime, PlanningCompactConstruction.SelectPurpose, "Retained administrative decision",
                PlanningSchemas.Object(("navigation", PlanningSchemas.String())), PlannerFixture.Ct);
            state.Plan!.Root.Tasks.Add(new() { Id = "renamed_" + index, Kind = "sequence", Objective = "Different wording " + index, Body = new() });
            state.Construction!.Checkpoints.Add(new() { Sequence = index + 1, TaskIds = ["renamed_" + index] });
            PlanningProgress.Record(state);
            state = PlannerFixture.Clone(state);
        }
        var failure = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => PlanningModelCalls.CallAsync(state, runtime,
            PlanningCompactConstruction.SelectPurpose, "Another navigation", PlanningSchemas.Object(("navigation", PlanningSchemas.String())), PlannerFixture.Ct));
        Assert.Equal("REPLAN_NO_PROGRESS", failure.Code); Assert.Contains("result", failure.Message);
        Assert.Equal(6, runtime.Calls.Count); Assert.Equal(6, state.ModelCalls); Assert.Equal(0, state.ReplanAttempts);
        Assert.All(state.RequestMeasurements!, measurement => Assert.All(measurement.Transitions!, transition =>
        { Assert.Equal("administrative", transition.Kind); Assert.Equal(0, transition.ProductiveChanges); }));
    }

    [Fact]
    public void RenamingAndMovingThroughSequenceScaffoldingPreservesBehaviorIdentity()
    {
        var first = PlannerFixture.Session();
        first.Plan = ProducerPlan("first", "second");
        var renamed = PlannerFixture.Clone(first);
        renamed.Plan = ProducerPlan("renamed", "another");
        foreach (var task in renamed.Plan.Root.Tasks) task.Objective = "Different label";
        var tasks = renamed.Plan.Root.Tasks;
        renamed.Plan.Root.Tasks = [new() { Id = "wrapper", Kind = "sequence", Body = new() { Tasks = tasks } }];
        Assert.Equal(PlanningProgress.Fingerprint(first), PlanningProgress.Fingerprint(renamed));
    }

    [Theory]
    [InlineData("body")]
    [InlineData("otherwise")]
    public void TransparentSequenceInsideAControlDoesNotInventBehavior(string branch)
    {
        var first = PlannerFixture.Session(); first.Plan = new();
        var body = ProducerPlan("producer", "consumer").Root;
        first.Plan.Root.Tasks.Add(new() { Id = "branch", Kind = "conditional", Condition = new() { Kind = "boolean", Boolean = true },
            Body = branch == "body" ? body : new(), Otherwise = branch == "otherwise" ? body : new() });
        var wrapped = PlannerFixture.Clone(first);
        var control = wrapped.Plan!.Root.Tasks[0];
        var target = branch == "body" ? control.Body! : control.Otherwise!;
        target.Tasks = [new() { Id = "wrapper", Kind = "sequence", Body = new() { Tasks = target.Tasks } }];
        Assert.Equal(PlanningProgress.Fingerprint(first), PlanningProgress.Fingerprint(wrapped));
    }

    [Theory]
    [InlineData("guard")]
    [InlineData("cleanup")]
    public void ExecutableSequenceConstraintsAndCleanupRemainProductive(string change)
    {
        var first = PlannerFixture.Session(); first.Plan = new();
        first.Plan.Root.Tasks.Add(new() { Id = "sequence", Kind = "sequence", Body = ProducerPlan("producer", "consumer").Root });
        var changed = PlannerFixture.Clone(first);
        var sequence = changed.Plan!.Root.Tasks[0];
        if (change == "guard") sequence.Requires = new() { Kind = "boolean", Boolean = false };
        else sequence.Body!.Always.Add(new() { Id = "cleanup", Kind = "operation", Operation = "release" });
        Assert.NotEqual(PlanningProgress.Fingerprint(first), PlanningProgress.Fingerprint(changed));
    }

    [Theory]
    [InlineData("conditional")]
    [InlineData("parallel")]
    public void DistinctControlEdgesRemainDistinctNavigationStrategies(string kind)
    {
        var state = PlannerFixture.Session(); state.Plan = new();
        state.Plan.Root.Tasks.Add(new() { Id = "control", Kind = kind, Body = kind == "conditional" ? new() : null,
            Otherwise = kind == "conditional" ? new() : null, Branches = kind == "parallel" ? [new(), new()] : [] });
        var first = JsonNode.Parse("""{"step":{"scope":"","kind":"value","requirementIds":["work"]}}""")!;
        var next = first.DeepClone();
        first["step"]!["scope"] = kind == "conditional" ? "/tasks/control/body" : "/tasks/control/branches/0";
        next["step"]!["scope"] = kind == "conditional" ? "/tasks/control/otherwise" : "/tasks/control/branches/1";
        Assert.NotEqual(PlanningProgress.Strategy(state, "selection", first), PlanningProgress.Strategy(state, "selection", next));
    }

    [Theory]
    [InlineData("repeat", false)]
    [InlineData("after_batch", false)]
    [InlineData("reordered", false)]
    [InlineData("argument", true)]
    [InlineData("guard", true)]
    [InlineData("dependency", true)]
    [InlineData("after_write", true)]
    [InlineData("write", true)]
    [InlineData("unknown", true)]
    [InlineData("recorded", true)]
    [InlineData("obligation", true)]
    [InlineData("fresh", true)]
    [InlineData("fan_out", true)]
    [InlineData("new_source", true)]
    public void EquivalentReadsDoNotBuyProgressOrRemoveInvocations(string change, bool distinct)
    {
        var state = PlannerFixture.Session();
        var read = new PlanningCapability { Id = "observation", StepType = "mcp.call", Version = "v1",
            EffectKind = change is "write" or "unknown" ? change : "read" };
        state.Catalog = new() { AllowedStepTypes = ["mcp.call"], Capabilities = [read,
            new() { Id = "update", Version = "v1", StepType = "mcp.call", EffectKind = "write" }] };
        var construction = state.Construction!;
        construction.Compact!.Blocks = [new() { Id = "work", RequirementIds = ["r"], ExactSteps = change == "recorded" ? 5 : null }];
        construction.Compact.CurrentBlockId = "work";
        construction.Requirements = [new() { Id = "r" }];
        construction.Checkpoints.Add(new() { Sequence = 1, TaskIds = ["a"], RequirementIds = ["r"], Step = new() { BlockId = "work" } });
        PlanTask Consumer(string id) => new() { Id = id, Objective = id, Operation = read.Id,
            Inputs = [new("key", new() { Kind = "output", Source = "source", Port = "data" }),
                new("tag", new() { Kind = "string", Text = "abc" })] };
        PlanTask Source(string id) => new() { Id = id, Kind = "value", Outputs = [new("data", new() { Kind = "string", Text = "x" })] };
        state.Plan = new() { Root = new() { Tasks = [Source("source"), Source("other"), Consumer("a")] } };
        if (change == "after_batch")
        {
            state.Plan.Root.Tasks.Add(Consumer("sample"));
            construction.Checkpoints[0].TaskIds.Add("sample");
            Assert.Empty(PlanningProgress.EquivalentReads(state, state.Plan));
        }
        if (change == "after_write") state.Plan.Root.Tasks.Add(new() { Id = "write", Operation = "update" });
        Assert.NotNull(PlanningCompactConstruction.FindContract(state, read.Id));
        PlanningProgress.Initialize(state);
        var original = PlanningProgress.Fingerprint(state);
        var count = state.Plan.Root.Tasks.Count;
        for (var i = 1; i <= 3; i++)
        {
            var prior = state;
            state = PlannerFixture.Clone(state);
            var next = Consumer("copy" + i);
            switch (change)
            {
                case "reordered": next.Inputs.Reverse(); break;
                case "argument": next.Inputs[1].Value.Text = "xyz"; break;
                case "guard": next.Requires = new() { Kind = "boolean", Boolean = true }; break;
                case "dependency": next.DependsOn = ["a"]; break;
                case "fresh": next.DependsOn = ["source", "a"]; break;
                case "new_source": next.Inputs[0].Value.Source = "other"; break;
                case "fan_out": next.Inputs[0].Value.Source = "a"; break;
            }
            state.Plan!.Root.Tasks.Add(next);
            state.Construction!.Checkpoints.Add(new() { Sequence = i + 1, TaskIds = [next.Id], Step = new() { BlockId = "work" },
                RequirementIds = change == "obligation" ? ["another"] : ["r"] });
            state.ModelCalls++;
            state.RequestMeasurements = [new() { Admission = "admitted", Phase = "construction_draft",
                RequestId = state.Request.SessionId + ":" + state.ModelCalls + ":issued" }];
            PlanningProgress.Record(state, prior);
            var transition = Assert.Single(state.RequestMeasurements[0].Transitions!);
            Assert.Contains("checkpoint_accepted", transition.Signals!);
            Assert.Equal(!distinct, transition.Signals!.Contains("equivalent_read"));
            Assert.Equal(count + i, state.Plan.Root.Tasks.Count);
            Assert.Empty(state.Construction.Compact!.Progress!.CompletedRequirements);
            Assert.Equal(distinct, original != PlanningProgress.Fingerprint(state));
            Assert.Equal(distinct ? 0 : i, state.Construction.Compact.Progress.NonProductiveModelCalls);
            if (distinct) break;
        }
    }

    [Fact]
    public void ProducerAvailabilityAndRepeatedExecutableOccurrencesRemainObservable()
    {
        var state = PlannerFixture.Session(); state.Plan = new();
        state.Plan.Root.Tasks.Add(new() { Id = "pending", Kind = "sequence", Body = new() { Tasks = [
            new() { Id = "inner", Kind = "value", Outputs = [new("number", new() { Kind = "number", Number = 7 })] }] } });
        state.Construction!.OpenScopes.Add("/tasks/pending/body");
        var nested = PlanningProgress.Fingerprint(state);
        var available = PlannerFixture.Clone(state);
        var producer = Assert.Single(available.Plan!.Root.Tasks[0].Body!.Tasks);
        available.Plan.Root.Tasks[0].Body!.Tasks.Clear(); available.Plan.Root.Tasks.Add(producer);
        Assert.NotEqual(nested, PlanningProgress.Fingerprint(available));
        state.Plan.Root.Tasks.Add(new() { Id = "root", Kind = "value", Outputs = [new("number", new() { Kind = "number", Number = 7 })] });
        var first = PlanningProgress.Fingerprint(state);
        Assert.NotEqual(nested, first);
        state.Plan.Root.Tasks.Add(new() { Id = "another", Kind = "value", Outputs = [new("number", new() { Kind = "number", Number = 7 })] });
        Assert.NotEqual(first, PlanningProgress.Fingerprint(state));
    }

    [Theory]
    [InlineData("conditional")]
    [InlineData("foreach")]
    [InlineData("parallel")]
    public void ProductiveControlRenamingDoesNotCreateNewBehavior(string kind)
    {
        var first = PlannerFixture.Session(); first.Plan = new();
        var body = ProducerPlan("read", "result").Root;
        first.Plan.Root.Tasks = [new() { Id = "control", Kind = kind, Body = kind == "parallel" ? null : body,
            Branches = kind == "parallel" ? [body] : [], Condition = new() { Kind = "boolean", Boolean = true },
            Items = new() { Kind = "array", Items = [new() { Kind = "number", Number = 1 }] } }];
        var renamed = PlannerFixture.Clone(first); renamed.Plan!.Root.Tasks[0].Id = "renamed_control";
        renamed.Plan.Root.Tasks[0].Objective = "Changed control label";
        Assert.Equal(PlanningProgress.Fingerprint(first), PlanningProgress.Fingerprint(renamed));
    }

    [Fact]
    public void ChangedProducerArgumentsAndReviewedCompletionAreDifferentProgress()
    {
        var state = PlannerFixture.Session(); state.Plan = ProducerPlan("first", "second");
        state.Construction!.Requirements.Add(new() { Id = "result" });
        state.RequestMeasurements = [new() { Admission = "admitted", RequestId = state.Request.SessionId + ":1:measurement" }];
        PlanningProgress.Initialize(state);
        state.ModelCalls = 1;
        state.Plan.Root.Tasks[0].Inputs[0].Value.Text = "different actual target";
        PlanningProgress.Record(state);
        var transition = Assert.Single(state.RequestMeasurements[0].Transitions!);
        Assert.Equal("executable_behavior", transition.Kind); Assert.True(transition.ProductiveChanges > 0);
        Assert.Equal(0, transition.CompletedRequirements);
        state.Construction.Requirements[0].Status = "closed";
        PlanningProgress.Record(state);
        Assert.Equal("business_completion", state.RequestMeasurements[0].Transitions![^1].Kind);
    }

    [Fact]
    public void UnselectedDiscoveryAcrossChangedQueriesDoesNotResetProductiveWork()
    {
        var state = PlannerFixture.Session(); PlanningProgress.Initialize(state);
        state.ModelCalls = 1;
        state.Discovery.Pages.Add(new("provider", null, [new("read", "provider", "read", "Read the source", "mcp.call", "read", "1")], null, Query: "first wording"));
        PlanningProgress.Record(state);
        Assert.Equal(1, state.Construction!.Compact!.Progress!.NonProductiveModelCalls);
        state.ModelCalls++;
        state.Discovery.Pages.Add(state.Discovery.Pages[0] with { Query = "rephrased wording" });
        PlanningProgress.Record(state);
        Assert.Equal(2, state.Construction.Compact.Progress.NonProductiveModelCalls);
    }

    [Fact]
    public void RewordedSelectionWithNewInternalIdsIsTheSameStrategy()
    {
        var state = PlannerFixture.Session();
        var first = JsonNode.Parse("""{"step":{"id":"one","scope":"/root","objective":"Produce the result","kind":"sequence","requirementIds":["r"],"expectedOutputs":["result"]}}""")!;
        var next = first.DeepClone(); next["step"]!["id"] = "two"; next["step"]!["objective"] = "Now create the result";
        next["step"]!["expectedOutputs"] = new JsonArray("renamed intention");
        Assert.Equal(PlanningProgress.Strategy(state, "selection", first), PlanningProgress.Strategy(state, "selection", next));
    }

    [Fact]
    public void DraftTopologyPreservesActualProducerSelectionAndDuplicateDeclarationsAcrossRenaming()
    {
        var state = PlannerFixture.Session();
        var first = JsonNode.Parse("""{"extension":{"tasks":[{"id":"one","kind":"value","objective":"first label","outputs":[{"name":"n","value":{"kind":"number","number":1}}]},{"id":"two","kind":"value","outputs":[{"name":"n","value":{"kind":"number","number":2}}]},{"id":"consumer","kind":"value","outputs":[{"name":"result","value":{"kind":"output","source":"one","port":"n"}}]}]}}""")!;
        var renamed = first.DeepClone();
        renamed["extension"]!["tasks"]![0]!["id"] = "renamed";
        renamed["extension"]!["tasks"]![0]!["objective"] = "rephrased label";
        renamed["extension"]!["tasks"]![2]!["outputs"]![0]!["value"]!["source"] = "renamed";
        var original = PlanningProgress.Strategy(state, PlanningConstruction.DraftPurpose, first);
        Assert.Equal(original, PlanningProgress.Strategy(state, PlanningConstruction.DraftPurpose, renamed));
        renamed["extension"]!["tasks"]![2]!["outputs"]![0]!["value"]!["source"] = "two";
        Assert.NotEqual(original, PlanningProgress.Strategy(state, PlanningConstruction.DraftPurpose, renamed));
        first["extension"]!["tasks"]![1]!["id"] = "one";
        Assert.NotEqual(original, PlanningProgress.Strategy(state, PlanningConstruction.DraftPurpose, first));
    }

    [Fact]
    public void HostFixedDraftBindingsAndObligationsStayInStrategyWhilePropertyOrderDoesNot()
    {
        var state = PlannerFixture.Session();
        state.Construction!.Compact!.CurrentStep = new() { Scope = "/root", RequirementIds = ["work"],
            Inputs = [new() { Kind = "string", Text = "selected source" }] };
        var first = JsonNode.Parse("""{"extension":{"outputs":[],"tasks":[]}}""")!;
        var reordered = JsonNode.Parse("""{"extension":{"tasks":[],"outputs":[]}}""")!;
        var original = PlanningProgress.Strategy(state, PlanningConstruction.DraftPurpose, first);
        Assert.Equal(original, PlanningProgress.Strategy(state, PlanningConstruction.DraftPurpose, reordered));
        state.Construction.Compact.CurrentStep.Inputs[0].Text = "different original binding";
        Assert.NotEqual(original, PlanningProgress.Strategy(state, PlanningConstruction.DraftPurpose, first));
        state.Construction.Compact.CurrentStep.Inputs[0].Text = "selected source";
        state.Construction.Compact.CurrentStep.RequirementIds = ["different obligation"];
        Assert.NotEqual(original, PlanningProgress.Strategy(state, PlanningConstruction.DraftPurpose, first));
    }

    [Fact]
    public void ExecutableTransformInstructionsRemainPartOfADraftStrategy()
    {
        var state = PlannerFixture.Session();
        var first = JsonNode.Parse("""{"extension":{"tasks":[{"id":"interpret","kind":"transform","objective":"Select every relevant observation.","resultType":{"kind":"object","fields":[]}}]}}""")!;
        var next = first.DeepClone(); next["extension"]!["tasks"]![0]!["objective"] = "Select only the first observation.";
        Assert.NotEqual(PlanningProgress.Strategy(state, PlanningConstruction.DraftPurpose, first),
            PlanningProgress.Strategy(state, PlanningConstruction.DraftPurpose, next));
    }

    [Theory]
    [InlineData("transform", true)]
    [InlineData("operation", false)]
    [InlineData("value", false)]
    public void ExecutableInstructionsGainProgressWhilePlanningLabelsDoNot(string kind, bool executable)
    {
        var state = PlannerFixture.Session();
        state.Plan = new() { Root = new() { Tasks = [new() { Id = "action", Kind = kind,
            Objective = "Select every relevant observation.", ResultType = kind == "transform" ? new() { Kind = "string" } : null }] } };
        PlanningProgress.Initialize(state);
        var before = PlanningProgress.Fingerprint(state);
        state.Construction!.Compact!.Progress!.NonProductiveModelCalls = 5;
        state.Plan.Root.Tasks[0].Objective = "Select only the first observation.";
        state.ModelCalls++;
        PlanningProgress.Record(state);
        Assert.Equal(executable ? 0 : 6, state.Construction.Compact.Progress.NonProductiveModelCalls);
        Assert.Equal(!executable, before == PlanningProgress.Fingerprint(state));
        if (executable)
        {
            PlanningProgress.EnsureCallAvailable(state); // The mandatory Judge remains dispatchable.
            state = PlannerFixture.Clone(state);
            state.ModelCalls++;
            PlanningProgress.Record(state);
            Assert.Equal(1, state.Construction!.Compact!.Progress!.NonProductiveModelCalls);
        }
        else Assert.Throws<WorkflowRuntimeException>(() => PlanningProgress.EnsureCallAvailable(state));
    }

    [Theory]
    [InlineData("revision")]
    [InlineData("answer")]
    [InlineData("explicit")]
    public void NewUserOriginalBytesReopenOnlyTheirKnownNonproductiveWindow(string kind)
    {
        var state = PlannerFixture.Session();
        const string original = "Return the original result.";
        const string supplied = " Use the corrected original reference.";
        state.Request.Prompt = original;
        state.Construction!.Compact!.Sources = [new() { Id = "request:0", Kind = "page", Text = original, Version = PlanningGraphCompiler.Fingerprint(original) }];
        PlanningProgress.Initialize(state);
        state.Construction.Compact.Progress!.NonProductiveModelCalls = 6;
        var calls = state.ModelCalls;
        Assert.Throws<WorkflowRuntimeException>(() => PlanningProgress.EnsureCallAvailable(state));
        Supply();
        PlanningProgress.EnsureCallAvailable(state);
        Assert.Equal(0, state.Construction.Compact.Progress.NonProductiveModelCalls);
        Assert.Equal(calls, state.ModelCalls);
        state = PlannerFixture.Clone(state);
        state.Construction!.Compact!.Progress!.NonProductiveModelCalls = 6;
        Supply();
        Assert.Throws<WorkflowRuntimeException>(() => PlanningProgress.EnsureCallAvailable(state));
        Assert.Equal(calls, state.ModelCalls);

        void Supply()
        {
            if (kind == "revision")
            {
                state.Request.Prompt += supplied;
                state.Construction!.Compact!.Sources.Add(new() { Id = "revision:" + state.Construction.Compact.Sources.Count, Kind = "revision_page",
                    Text = supplied, Version = PlanningGraphCompiler.Fingerprint(supplied) });
            }
            else if (kind == "answer")
                (state.AnswerHistory ??= []).Add(new(0, [new("missing", "Which original reference?", [], null)], [new("missing", Text: supplied)]));
            else PlanningProgress.RecordOriginal(state, supplied);
        }
    }

    [Fact]
    public void RepeatedRetrievalSurvivesClearedPresentationAndRestart()
    {
        var state = PlannerFixture.Session(); PlanningProgress.Initialize(state);
        state.Construction!.Evidence = new() { ["schema:input"] = new JsonObject { ["type"] = "string" } };
        state.ModelCalls = 1; PlanningProgress.Record(state);
        state.Construction.Evidence = null;
        state = PlannerFixture.Clone(state);
        state.Construction!.Evidence = new() { ["schema:input"] = new JsonObject { ["type"] = "string" } };
        state.ModelCalls++; PlanningProgress.Record(state);
        Assert.Equal(1, state.Construction.Compact!.Progress!.NonProductiveModelCalls);
    }

    [Fact]
    public void FreshLimitIsCapturedWithoutAddingAFieldToHistoricalOptions()
    {
        var state = PlannerFixture.Session();
        Assert.Equal(6, state.Request.Options["construction_limits"]!["maxNonProductiveModelCalls"]!.GetValue<int>());
        var old = JsonSerializer.Deserialize("{}", PlanningJsonContext.Default.PlanningConstructionOptions)!;
        Assert.Null(old.MaxNonProductiveModelCalls);
        Assert.DoesNotContain("maxNonProductiveModelCalls", JsonSerializer.Serialize(old, PlanningJsonContext.Default.PlanningConstructionOptions));
    }

    private static TaskPlan ProducerPlan(string producer, string consumer) => new()
    {
        Root = new() { Tasks =
        [
            new() { Id = producer, Kind = "operation", Operation = "read", Inputs = [new("target", new() { Kind = "string", Text = "actual target" })] },
            new() { Id = consumer, Kind = "value", DependsOn = [producer], Outputs = [new("result", new() { Kind = "output", Source = producer, Port = "text" })] }
        ] }
    };
}
