using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class BusinessBlockCompletionAffordanceTests
{
    [Fact]
    public async Task WithdrawingRevisionPreservesPreexistingCheckpointInvalidationsAfterRestart()
    {
        var (state, _) = await Partial();
        var construction = state.Construction!;
        var checkpoint = Assert.Single(construction.Checkpoints);
        checkpoint.InvalidatedTaskIds.Add("retired");
        checkpoint.Fragment["businessReviewPending"] = true;
        var requirement = construction.Requirements.Single(item => item.Id == "work");
        requirement.Status = "remaining";
        var revised = PlanningConstruction.Clone(state.Plan!);
        revised.Root.Tasks.Single(task => task.Id == "compute").Objective += " Change the calculation.";
        construction.Candidate = new() { BaseHash = PlanningConstruction.Hash(state.Plan),
            Hash = PlanningConstruction.Hash(revised), Plan = revised, AuthorizedPaths = ["/tasks/compute/objective"] };
        PlanningConstruction.InvalidateRevisedCheckpoints(state);
        Assert.Contains("compute", checkpoint.InvalidatedTaskIds);
        Assert.Equal("in_progress", requirement.Status);
        state = PlannerFixture.Clone(state);
        PlanningConstruction.DiscardCandidateInvalidations(state);
        var restored = Assert.Single(state.Construction!.Checkpoints);
        Assert.Equal(["retired"], restored.InvalidatedTaskIds);
        Assert.True(restored.Fragment["businessReviewPending"]!.GetValue<bool>());
        Assert.Equal("remaining", state.Construction.Requirements.Single(item => item.Id == "work").Status);
    }

    [Theory]
    [InlineData("restored")]
    [InlineData("changed")]
    [InlineData("changed-child")]
    [InlineData("different-phase")]
    [InlineData("invalidated")]
    [InlineData("other-id")]
    public async Task RejectedDraftNamesTheAlreadyAcceptedOriginalAtItsCheckedLocation(string scenario)
    {
        var (state, _) = await Partial();
        var construction = state.Construction!;
        var original = PlanningConstruction.Clone(state.Plan!).Root.Tasks.Single();
        construction.RebuildTasks = [original];
        construction.RebuildScopes = [new() { Path = "/root", Tasks = [original.Id] }];
        if (scenario == "changed") state.Plan!.Root.Tasks[0].Objective += " Different.";
        if (scenario == "changed-child")
        {
            original.Body = new() { Tasks = [new() { Id = "child", Kind = "value", Objective = "Original child." }] };
            state.Plan!.Root.Tasks[0].Body = new() { Tasks = [new() { Id = "child", Kind = "value", Objective = "Changed child." }] };
        }
        if (scenario == "different-phase")
        {
            construction.RebuildScopes[0].Tasks.Clear();
            construction.RebuildScopes[0].Always.Add(original.Id);
        }
        if (scenario == "invalidated") construction.Checkpoints[0].InvalidatedTaskIds.Add(original.Id);
        state.Diagnostics.Add(new("TASK_IDENTITY_INVALID", scenario == "other-id" ? "/tasks/other/id" : $"/tasks/{original.Id}/id",
            "The proposed identity is invalid."));
        var accepted = PlanningCompactConstruction.Context(state)["rebuild"]?["acceptedIdentityConflicts"];
        if (scenario != "restored") { Assert.Null(accepted); return; }
        var task = Assert.Single(accepted!["tasks"]!.AsArray());
        Assert.Equal(original.Id, task!["id"]!.ToString());
        Assert.Equal("/root", task["scope"]!.ToString());
        Assert.Equal("tasks", task["phase"]!.ToString());
        Assert.Equal(construction.Checkpoints[0].Sequence, task["checkpoint"]!.GetValue<int>());
        Assert.Equal("task:" + original.Id, task["evidence"]!.ToString());
        var schema = new JsonObject { ["properties"] = new JsonObject() };
        PlanningCompactConstruction.ConstrainDraftEvidence(state, new JsonObject {
            ["rebuild"] = new JsonObject { ["acceptedIdentityConflicts"] = accepted.DeepClone() }
        }, schema);
        Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(new JsonArray(task["evidence"]!.DeepClone()),
            schema["properties"]!["evidenceRequests"]!));
        Assert.Null(construction.Candidate);
        Assert.Single(state.Diagnostics);
    }

    [Theory]
    [InlineData("restored")]
    [InlineData("missing")]
    [InlineData("changed")]
    [InlineData("export")]
    [InlineData("matching-reselection")]
    [InlineData("stale-reselection")]
    [InlineData("claim-requirement")]
    public async Task RebuiltContributionsCanRequestReviewAfterAllOriginalChecksPass(string scenario)
    {
        var (state, _) = await Partial(selectedBoundOutput: true);
        var construction = state.Construction!;
        var compact = construction.Compact!;
        var step = compact.CurrentStep!;
        var original = PlanningConstruction.Clone(state.Plan!).Root;
        construction.RebuildTasks = original.Tasks;
        construction.RebuildScopes = [new() { Path = "/root", Tasks = original.Tasks.Select(t => t.Id).ToList(), Outputs = original.Outputs }];
        construction.Invalidations.Add(new() { Sequence = 1, Tasks = original.Tasks, Scopes = construction.RebuildScopes });
        if (scenario == "missing") state.Plan!.Root.Tasks.Clear();
        if (scenario == "changed") state.Plan!.Root.Tasks[0].Objective += " Different.";
        if (scenario == "export") state.Plan!.Root.Outputs.Clear();
        compact.CurrentStep = null;
        if (scenario is "matching-reselection" or "stale-reselection" or "claim-requirement")
        {
            compact.ReplacementScope = "/root"; compact.ReplacementRequirements = step.RequirementIds.ToList();
            compact.RejectedSteps.Add(new JsonObject { ["reason"] = "Select the accepted work for review.", ["step"] = new JsonObject {
                ["scope"] = "/root", ["blockId"] = compact.CurrentBlockId, ["baseHash"] = scenario == "stale-reselection" ? "old" : step.BaseHash,
                ["requirementIds"] = new JsonArray(step.RequirementIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()) } });
        }
        var selection = PlanningCompactConstruction.ImplementationContext(state);
        Assert.Equal(scenario is "restored" or "matching-reselection" or "claim-requirement", selection["rebuild"]?["acceptedContribution"] is not null);
        if (scenario == "restored")
        {
            var accepted = Assert.Single(selection["rebuild"]!["acceptedContribution"]!["rootTaskExamples"]!.AsArray());
            Assert.Equal(original.Tasks.Single().Id, accepted!["id"]!.ToString());
            Assert.Equal(construction.Checkpoints[0].Sequence, accepted["checkpoint"]!.GetValue<int>());
            var schema = PlanningCompactConstruction.ImplementationRequest(state).StructuredOutputSchema!;
            Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(new JsonArray(accepted["evidence"]!.DeepClone()),
                schema["properties"]!["evidenceRequests"]!));
        }
        compact.CurrentStep = step;
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
        step.Kind = "close"; step.DiscoveryComplete = true; step.CloseScopes = [];
        if (scenario is "matching-reselection" or "claim-requirement") step.OutputNames.Clear();
        if (scenario == "claim-requirement") step.CloseRequirementIds = step.RequirementIds.ToList();
        var result = PlanningCompactConstruction.PrepareSelectedClosure(state);
        if (scenario is not ("restored" or "matching-reselection")) { Assert.Null(result); return; }
        var proposed = result!.Construction!.Candidate!;
        Assert.Equal(step.BaseHash, proposed.Hash);
        Assert.True(proposed.Extension.CompleteBlock);
        Assert.Empty(proposed.Extension.CloseScopes);
        Assert.True(HybridWorkflowPlanner.NeedsBusinessReview(result, proposed));
        Assert.Null(construction.Candidate);
        Assert.NotEmpty(construction.RebuildTasks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedPlanRemembersWhetherItsFailureDependedOnTheOperationSelection(bool independentFailure)
    {
        var (state, _) = await Partial();
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Kind = "sequence"; step.OperationIds = ["refresh"];
        var candidate = state.Construction.Candidate = PlanningConstruction.Apply(state, new()
        {
            Scope = step.Scope, RequirementIds = step.RequirementIds, CompleteBlock = true,
            Tasks = [new() { Id = "unrelated", Kind = "value", Objective = "Prepare a literal result.",
                Outputs = [new("number", new() { Kind = "number", Number = 2 })] }]
        });
        candidate.Diagnostics = PlanningCompactConstruction.CandidateFindings(state).ToList();
        Assert.Equal(PlanningCommitments.MissingOperation, Assert.Single(candidate.Diagnostics).Code);
        if (independentFailure) candidate.Diagnostics.Add(new("CONSTRUCTION_BUSINESS_REVIEW", "/construction/candidate", "The result is incomplete."));
        PlanningConstruction.RecordRejection(state, candidate);
        Assert.True(PlanningConstruction.PreviouslyRejected(state, candidate));
        var restored = PlannerFixture.Clone(state);
        var replacement = restored.Construction!.Compact!.CurrentStep!;
        replacement.Id = "renamed";
        Assert.True(PlanningConstruction.PreviouslyRejected(restored, restored.Construction.Candidate!));
        replacement.OperationIds.Clear();
        Assert.Equal(independentFailure, PlanningConstruction.PreviouslyRejected(restored, restored.Construction.Candidate!));
        Assert.True(HybridWorkflowPlanner.NeedsBusinessReview(restored, restored.Construction.Candidate!));
    }

    [Fact]
    public async Task ReviewedExportOfAnExistingProducerCanOfferGlobalReview()
    {
        var (state, runtime) = await Partial();
        var compact = state.Construction!.Compact!;
        var block = new PlanningConstructionBlock
        {
            Id = "delivery", Objective = "Return the accepted number.", RequirementIds = ["later"],
            ExpectedResults = ["The public result"], SuccessCriteria = ["The caller receives the computed number."],
            Dependencies = [new() { ResultId = "result:" + compact.CurrentBlockId, Reason = "Return its computed value." }]
        };
        compact.Blocks!.Add(block);
        compact.CurrentBlockId = block.Id;
        var step = compact.CurrentStep!;
        step.BlockId = block.Id; step.Kind = "close"; step.DiscoveryComplete = true;
        step.RequirementIds = ["later"]; step.OutputNames = ["result"];
        step.InputTaskIds = ["compute"]; step.DependencyTaskIds = ["compute"];
        step.Inputs = [new() { Kind = "output", Source = "compute", Port = "result" }];
        state.Requirements!.Outputs = [new() { Name = "result", Type = new() { Kind = "number" } }];
        state.Construction.Candidate = PlanningConstruction.Apply(state, new()
        {
            Scope = "/root", CompleteBlock = true, RequirementIds = ["later"],
            Outputs = [new("result", step.Inputs.Single())]
        });
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            return new() { Json = BusinessReviewProtocolTests.Report("ok") };
        };
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        var closure = state.Construction!.Checkpoints[^1];
        Assert.Empty(closure.TaskIds);
        Assert.NotEqual(closure.BaseHash, closure.PlanHash);
        Assert.Contains("completionRequirementIds", PlanningCompactConstruction.SelectionSchema(state).ToJsonString(), StringComparison.Ordinal);
        Assert.Null(state.ApprovedHash);

        closure.Reviews.Clear();
        Assert.DoesNotContain("completionRequirementIds", PlanningCompactConstruction.SelectionSchema(state).ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("current")]
    [InlineData("withdrawn")]
    [InlineData("unreviewed")]
    [InlineData("changed_binding")]
    public async Task RepairedImportedProducerAndReviewedDeliveryCanRequestNewGlobalReview(string variant)
    {
        var (state, runtime) = await Partial();
        var construction = state.Construction!;
        var compact = construction.Compact!;
        var import = Assert.Single(construction.Checkpoints);
        import.Step = null;
        import.Fragment = new() { ["transition"] = "accepted_plan_baseline" };
        import.InvalidatedTaskIds.Add("compute");
        import.Reviews.Clear();
        var creation = Assert.Single(compact.Blocks!);
        creation.CompletionCheckpoint = 2;
        construction.Checkpoints.Add(new()
        {
            Sequence = 2, BaseHash = import.PlanHash, PlanHash = import.PlanHash, RequirementIds = ["work"],
            Fragment = new() { ["completeBlock"] = true },
            Step = new() { BlockId = creation.Id, Kind = "close", Scope = "/root", DependencyTaskIds = ["compute"] }
        });
        var repaired = state.Plan!.Root.Tasks.Single();
        repaired.Objective = "Return the repaired doubled value.";
        var repairHash = PlanningConstruction.Hash(state.Plan);
        construction.Checkpoints.Add(new()
        {
            Sequence = 3, BaseHash = import.PlanHash, PlanHash = repairHash, TaskIds = ["compute"], RequirementIds = ["later"],
            Step = new() { Kind = "revision", BaseHash = import.PlanHash, Scope = "/root" }
        });
        var delivery = new PlanningConstructionBlock
        {
            Id = "delivery", RequirementIds = ["later"], Objective = "Return the result.",
            ExpectedResults = ["Caller result"], SuccessCriteria = ["Caller receives the computed value."]
        };
        compact.Blocks!.Add(delivery);
        compact.CurrentBlockId = delivery.Id;
        var step = compact.CurrentStep!;
        step.BaseHash = repairHash; step.Kind = "value"; step.BlockId = delivery.Id; step.DiscoveryComplete = true;
        step.RequirementIds = ["later"]; step.OutputNames = ["result"]; step.InputTaskIds = ["compute"]; step.DependencyTaskIds = ["compute"];
        step.Inputs = [new() { Kind = "output", Source = "compute", Port = "result" }];
        state.Requirements!.Outputs = [new() { Name = "result", Type = new() { Kind = "number" } }];
        construction.Candidate = PlanningConstruction.Apply(state, new()
        {
            Scope = "/root", RequirementIds = ["later"], CompleteBlock = true,
            Tasks = [new() { Id = "deliver", Kind = "value", Objective = "Return the observed value.", Outputs = [new("result", step.Inputs[0])] }],
            Outputs = [new("result", new() { Kind = "output", Source = "deliver", Port = "result" })]
        });
        Assert.Empty(TaskPlanCompiler.ValidateConstruction(construction.Candidate.Plan, state.Catalog!, state.Request,
            construction.Candidate.OpenScopes.ToHashSet(StringComparer.Ordinal), declaredOutputs: state.Requirements.Outputs).Diagnostics);
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            return new() { Json = BusinessReviewProtocolTests.Report("ok") };
        };
        state = PlannerFixture.Clone(await BusinessReviewProtocolTests.Advance(state, runtime));
        construction = state.Construction!;
        if (variant == "withdrawn") construction.Checkpoints[2].InvalidatedTaskIds.Add("compute");
        if (variant == "unreviewed") construction.Checkpoints[^1].Reviews.Clear();
        if (variant == "changed_binding") state.Plan!.Root.Outputs[0] = new("result", new() { Kind = "number", Number = 0 });
        var selected = PlanningCompactConstruction.PrepareAcceptedTransition(state, out var reason);
        if (variant == "current")
        {
            Assert.Equal("reviewed_contributions_ready_for_global_review", reason);
            Assert.Equal(new[] { "work", "later" }, selected!.Construction!.Compact!.CurrentStep!.CloseRequirementIds);
            var repeated = PlannerFixture.Clone(state);
            var cursor = repeated.Construction!.Compact!;
            var duplicate = new PlanningConstructionBlock { Id = "repeat", RequirementIds = ["work"] };
            cursor.Blocks!.Add(duplicate); cursor.CurrentBlockId = duplicate.Id;
            cursor.CurrentStep = new() { Id = "repeat_delivery", BlockId = duplicate.Id, Kind = "value", Scope = "/root",
                BaseHash = PlanningConstruction.Hash(repeated.Plan), DiscoveryComplete = true, RequirementIds = ["work"],
                OutputNames = ["result"], DependencyTaskIds = ["deliver"] };
            repeated.Diagnostics = [new("REPLAN_NO_PROGRESS", "/root", "The output is already bound.")];
            var retried = PlanningCompactConstruction.ReconsiderBoundReturns(repeated);
            Assert.Equal(new[] { "work", "later" }, retried!.Construction!.Compact!.CurrentStep!.CloseRequirementIds);
            Assert.Contains(retried.Construction.Compact.RejectedSteps, row => row["step"]?["id"]?.ToString() == "repeat_delivery");
            Assert.Equal("repeat_delivery", cursor.CurrentStep.Id);
            cursor.CurrentStep.DependencyTaskIds = ["compute"];
            Assert.Null(PlanningCompactConstruction.ReconsiderBoundReturns(repeated));
            cursor.CurrentStep.DependencyTaskIds = ["deliver"];
            repeated.Diagnostics.Add(new("TASK_INPUT_TYPE", "/tasks/compute", "An input needs repair."));
            Assert.Null(PlanningCompactConstruction.ReconsiderBoundReturns(repeated));
        }
        else Assert.NotEqual("reviewed_contributions_ready_for_global_review", reason);
        Assert.Null(state.ApprovedHash);
        Assert.All(construction.Requirements, requirement => Assert.NotEqual("closed", requirement.Status));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("result")]
    public async Task AcceptedResultOffersTheSameClaimFromProgressAndCheckpointEvidence(string? port)
    {
        var (state, _) = await Partial();
        state = PlannerFixture.Clone(state);
        state.Phase = PlanningCompactConstruction.ImplementationPurpose;
        var construction = state.Construction!;
        var step = construction.Compact!.CurrentStep!;
        construction.Compact.CurrentStep = null;
        var address = "page:checkpoint-contribution:0:0";
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, address, out var checkpoint));
        var choice = new PlanningCompactConstruction.BindingChoice("output", "compute", port);
        foreach (var fromProgress in new[] { true, false })
        {
            var page = PlanningCompactConstruction.ImplementationContext(state);
            page["interfaces"] = new JsonArray();
            page["requirements"] = fromProgress ? PlanningCompactConstruction.OriginalRequirementRows(state) : new JsonArray();
            page["evidence"] = fromProgress ? new JsonObject() : new JsonObject { [address] = checkpoint!.DeepClone() };
            Assert.Contains(choice, PlanningCompactConstruction.ImplementationDecision(state, page).Bindings[("/root", 0)].Direct);
        }
        construction.Compact.CurrentStep = step;
        step.Kind = "close";
        step.DiscoveryComplete = true;
        step.CloseScopes = [];
        step.CloseRequirementIds = ["work"];
        step.DependencyTaskIds = ["compute"];
        step.InputTaskIds = ["compute"];
        step.Inputs = [new() { Kind = "output", Source = "compute", Port = port }];
        var prepared = Assert.IsType<PlanningSession>(PlanningCompactConstruction.PrepareSelectedClosure(state));
        Assert.True(HybridWorkflowPlanner.NeedsBusinessReview(prepared, prepared.Construction!.Candidate!));
        Assert.NotEqual("closed", construction.Requirements.Single(item => item.Id == "work").Status);
        step.Inputs[0].Port = "stale";
        Assert.Null(PlanningCompactConstruction.PrepareSelectedClosure(state));
        step.Inputs[0].Port = port;
        step.Scope = "/tasks/other/body";
        Assert.Null(PlanningCompactConstruction.PrepareSelectedClosure(state));
        step.Scope = "/root";
        construction.Checkpoints[0].InvalidatedTaskIds.Add("compute");
        Assert.Null(PlanningCompactConstruction.PrepareSelectedClosure(state));
    }

    [Theory]
    [InlineData("selected")]
    [InlineData("literal")]
    [InlineData("missing")]
    [InlineData("other_port")]
    [InlineData("duplicate")]
    public async Task OriginalClosureWithAPublicReturnRequiresItsExactAcceptedInput(string binding)
    {
        var (state, runtime) = await Partial(selectedBoundOutput: true);
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Kind = "close";
        step.DiscoveryComplete = true;
        step.CloseScopes = [];
        step.CloseRequirementIds = ["work"];
        step.DependencyTaskIds = ["compute"];
        step.InputTaskIds = ["compute"];
        step.Inputs = [new() { Kind = "output", Source = "compute", Port = "result" }];
        var returns = state.Plan!.Root.Outputs;
        switch (binding)
        {
            case "literal": returns[0] = new("result", new() { Kind = "number", Number = 42 }); break;
            case "missing": returns.Clear(); break;
            case "other_port": returns[0] = new("result", new() { Kind = "output", Source = "compute", Port = "other" }); break;
            case "duplicate": returns.Add(returns[0]); break;
        }
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
        if (binding != "selected")
        {
            Assert.Null(PlanningCompactConstruction.PrepareSelectedClosure(state));
            return;
        }
        var calls = runtime.Calls.Count;
        runtime.Respond = (_, _) => throw new InvalidOperationException("The selected return is already bound.");
        state = await BusinessReviewProtocolTests.Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(calls, runtime.Calls.Count);
        Assert.Equal(step.BaseHash, state.Construction!.Candidate!.Hash);
        Assert.True(HybridWorkflowPlanner.NeedsBusinessReview(state, state.Construction.Candidate));
        Assert.NotEqual("closed", state.Construction.Requirements.Single(item => item.Id == "work").Status);
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            return new() { Json = BusinessReviewProtocolTests.Report("ok") };
        };
        state = await BusinessReviewProtocolTests.Advance(PlannerFixture.Clone(state), runtime);
        Assert.Equal(calls + 1, runtime.Calls.Count);
        Assert.Equal("closed", state.Construction!.Requirements.Single(item => item.Id == "work").Status);
        var checkpoint = state.Construction.Checkpoints.Single(item => item.TaskIds.Contains("compute"));
        int[] Contributions() => PlanningCompactConstruction.InspectOverallProgress(state)!["originalObligations"]!.AsArray()
            .Single(row => row!["id"]!.ToString() == "work")!["acceptedCheckpoints"]!.AsArray().Select(value => value!.GetValue<int>()).ToArray();
        Assert.Contains(checkpoint.Sequence, Contributions());
        checkpoint.InvalidatedTaskIds.Add("compute");
        Assert.DoesNotContain(checkpoint.Sequence, Contributions());
        Assert.Null(state.ApprovedHash);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task PublishingAnAcceptedResultCanCloseItsBlockUnderOrdinaryReview(bool acceptedResult, bool closeRequirement)
    {
        var (state, _) = await Partial();
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Kind = "sequence"; step.DiscoveryComplete = true; step.OperationIds = ["refresh"];
        step.CloseRequirementIds = closeRequirement ? ["work"] : [];
        step.OutputNames = ["result"];
        state.Requirements!.Outputs = [new() { Name = "result", Type = new() { Kind = "number" } }];
        var binding = acceptedResult ? new TaskValue { Kind = "output", Source = "compute", Port = "result" }
            : new TaskValue { Kind = "number", Number = 1 };
        var candidate = state.Construction.Candidate = PlanningConstruction.Apply(state, new()
        {
            Scope = step.Scope, RequirementIds = step.RequirementIds, CompleteBlock = true, Outputs = [new("result", binding)]
        });
        var diagnostics = PlanningCompactConstruction.CandidateFindings(state).ToList();
        Assert.Equal(!acceptedResult, diagnostics.Any(d => d.Code == PlanningCommitments.MissingOperation));
        Assert.True(HybridWorkflowPlanner.NeedsBusinessReview(state, candidate));
        Assert.Empty(state.Plan!.Root.Outputs);
        state.Construction.Compact.PendingCommitments["work"] = [new("refresh")];
        Assert.Contains(PlanningCompactConstruction.CandidateFindings(state), d => d.Code == PlanningCommitments.MissingOperation);
    }

    [Theory]
    [InlineData(false, "empty")]
    [InlineData(true, "empty")]
    [InlineData(false, "declared")]
    [InlineData(false, "unknown")]
    public async Task ContinuedDraftCanSubmitTheAcceptedBlockForReviewWithoutAddingAnUnneededOperation(bool missingPublicOutput, string publicInterface)
    {
        var (state, runtime) = await Partial();
        var step = state.Construction!.Compact!.CurrentStep!;
        var capability = new PlanningCapability
        {
            Id = "refresh", Version = "v1", Kind = "tool", StepType = "mcp.call", Server = "records", Method = "refresh",
            Description = "Acquire a new observation when the prior observation is unavailable.",
            InputSchema = new() { ["type"] = "object", ["properties"] = new JsonObject() },
            OutputSchema = new() { ["type"] = "object", ["properties"] = new JsonObject() }
        };
        state.Catalog!.Capabilities.Add(capability);
        step.Kind = "sequence"; step.DiscoveryComplete = true; step.OperationIds = [capability.Id];
        if (missingPublicOutput) step.OutputNames = ["missing"];
        if (publicInterface == "declared") state.Requirements!.Outputs = [new() { Name = "later", Type = new() { Kind = "number" } }];
        if (publicInterface == "unknown") state.Requirements!.Outputs = null;
        var baseline = PlanningConstruction.Hash(state.Plan);
        var extension = new PlanningConstructionExtension { CompleteBlock = true, Scope = "/root", RequirementIds = ["work"] };
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningConstruction.DraftPurpose, purpose);
            var response = new JsonObject { ["extension"] = JsonSerializer.SerializeToNode(extension, PlanningJsonContext.Default.PlanningConstructionExtension) };
            var schema = request.StructuredOutputSchema!.AsObject();
            Assert.Equal(!missingPublicOutput && publicInterface == "empty", schema["description"]!.ToString().Contains("zero public outputs", StringComparison.Ordinal));
            var wire = PlanningCorpus.Transport(response, schema, schema)!;
            Assert.Empty(PlanningContractValidation.ValidateInstance(wire, request.StructuredOutputSchema!));
            return new() { Json = wire };
        };
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        if (publicInterface == "unknown")
        {
            Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Code == "REQUIREMENTS_INVALID" && diagnostic.Required);
            return;
        }
        if (missingPublicOutput)
        {
            Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Required);
            return;
        }
        Assert.Empty(state.Diagnostics);
        var candidate = Assert.IsType<PlanningConstructionCandidate>(state.Construction!.Candidate);
        Assert.Empty(candidate.TaskIds); Assert.Equal(baseline, candidate.Hash);
        Assert.True(HybridWorkflowPlanner.NeedsBusinessReview(state, candidate));
        var committed = PlannerFixture.Clone(state);
        committed.Construction!.Compact!.PendingCommitments["work"] = [new(capability.Id)];
        Assert.Contains(PlanningCompactConstruction.CandidateFindings(committed), finding =>
            finding.Code == PlanningCommitments.MissingOperation && finding.Message.Contains(capability.Id, StringComparison.Ordinal));
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            return new() { Json = BusinessReviewProtocolTests.Report("ok") };
        };
        state = await BusinessReviewProtocolTests.Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Null(state.Construction!.Compact!.CurrentBlockId);
        Assert.Contains("/root", state.Construction.OpenScopes);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        Assert.Null(state.ApprovedHash);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AcceptedBusinessContributionCanClaimReviewWithoutAddingWorkOrClosingRoot(bool selectedBoundOutput)
    {
        var (state, runtime) = await Partial(selectedBoundOutput);
        var plan = JsonSerializer.Serialize(state.Plan, PlanningJsonContext.Default.TaskPlan);
        var block = state.Construction!.Compact!.CurrentBlockId;
        Assert.True(OffersClose(PlanningCompactConstruction.DiscoverySchema(state)));
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningCompactConstruction.DiscoveryPurpose, purpose);
            return new() { Json = new JsonObject
            {
                ["discoveryRequests"] = null, ["evidenceRequests"] = null, ["reselectStep"] = null, ["clarifications"] = null,
                ["binding"] = new JsonObject { ["kind"] = "close", ["operationIds"] = new JsonArray(), ["groupId"] = null, ["closeScopes"] = new JsonArray() }
            } };
        };
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal("close", state.Construction!.Compact!.CurrentStep!.Kind);
        Assert.Empty(state.Construction.Compact.CurrentStep.CloseScopes!);
        var calls = runtime.Calls.Count;
        runtime.Respond = (_, _) => throw new InvalidOperationException("Selected unchanged-plan closure needs no drafting echo.");
        state = await BusinessReviewProtocolTests.Advance(PlannerFixture.Clone(state), runtime);
        Assert.Equal(calls, runtime.Calls.Count);
        var candidate = Assert.IsType<PlanningConstructionCandidate>(state.Construction!.Candidate);
        Assert.True(candidate.Extension.CompleteBlock);
        Assert.False(candidate.Extension.Complete);
        Assert.Empty(candidate.TaskIds);
        Assert.Empty(candidate.Extension.CloseScopes);
        Assert.True(HybridWorkflowPlanner.NeedsBusinessReview(state, candidate));
        Assert.Contains(PlanningBusinessProjection.Build(state, global: false)["actions"]!.AsArray(), action => action!["id"]?.ToString() == "compute");
        Assert.Equal(plan, JsonSerializer.Serialize(state.Plan, PlanningJsonContext.Default.TaskPlan));
        Assert.Equal(plan, JsonSerializer.Serialize(candidate.Plan, PlanningJsonContext.Default.TaskPlan));
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            Assert.Contains("multiply", request.Prompt, StringComparison.Ordinal);
            return new() { Json = BusinessReviewProtocolTests.Report("ok") };
        };
        state = await BusinessReviewProtocolTests.Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Null(state.Construction!.Compact!.CurrentBlockId);
        Assert.NotNull(state.Construction.Compact.Blocks!.Single(row => row.Id == block).CompletionCheckpoint);
        Assert.Contains("/root", state.Construction.OpenScopes);
        Assert.All(state.Construction.Requirements, requirement => Assert.False(PlanningCompactConstruction.RequirementCompletionClaimed(state, requirement.Id)));
        Assert.Null(state.ApprovedHash);
        Assert.Equal(plan, JsonSerializer.Serialize(state.Plan, PlanningJsonContext.Default.TaskPlan));
    }

    [Theory]
    [InlineData("withdrawn")]
    [InlineData("other_owner")]
    [InlineData("stale")]
    [InlineData("business_finding")]
    [InlineData("rejected_candidate")]
    [InlineData("missing_output")]
    public async Task WithdrawingATentativeRequirementClaimCanSubmitTheUnchangedBlockForReview(string evidence)
    {
        var (state, runtime) = await Partial(selectedBoundOutput: true);
        var compact = state.Construction!.Compact!;
        var selection = compact.CurrentStep!;
        selection.Kind = "close";
        selection.CloseScopes = [];
        selection.DiscoveryComplete = true;
        selection.CloseRequirementIds = ["work"];
        state.Diagnostics.Add(new("CONSTRUCTION_TENTATIVE_SELECTION", "/construction/compact/currentStep", "Keep the original obligation open."));
        PlanningCompactConstruction.Reselect(state, "Submit only the accepted block for review.");
        state.Diagnostics.Clear(); // The coordinator archived the tentative diagnosis before selecting the replacement.
        selection.CloseRequirementIds = [];
        selection.Id = "replacement_close";
        compact.CurrentStep = selection;
        var rejected = compact.RejectedSteps.Last();
        switch (evidence)
        {
            case "other_owner": rejected["step"]!["blockId"] = "another_block"; break;
            case "stale": rejected["step"]!["baseHash"] = "stale"; break;
            case "business_finding": rejected["diagnostics"]![0]!["code"] = "BUSINESS_REVIEW_FAILED"; break;
            case "rejected_candidate": rejected["candidateHash"] = selection.BaseHash; break;
            case "missing_output": selection.OutputNames = ["absent"]; break;
        }
        if (evidence != "withdrawn")
        {
            Assert.Null(PlanningCompactConstruction.PrepareSelectedClosure(state));
            return;
        }
        var before = PlanningConstruction.Hash(state.Plan);
        runtime.Respond = (_, _) => throw new InvalidOperationException("An unchanged block needs no drafting call.");
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        var candidate = Assert.IsType<PlanningConstructionCandidate>(state.Construction!.Candidate);
        Assert.Equal(before, candidate.Hash);
        Assert.True(candidate.Extension.CompleteBlock);
        Assert.Empty(candidate.Extension.CloseScopes);
        Assert.True(HybridWorkflowPlanner.NeedsBusinessReview(state, candidate));
        Assert.Contains("/root", state.Construction.OpenScopes);
        Assert.False(PlanningCompactConstruction.RequirementCompletionClaimed(state, "work"));
        Assert.Null(state.ApprovedHash);
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            return new() { Json = BusinessReviewProtocolTests.Report("ok") };
        };
        state = await BusinessReviewProtocolTests.Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Null(state.Construction!.Compact!.CurrentBlockId);
        Assert.False(PlanningCompactConstruction.RequirementCompletionClaimed(state, "work"));
        Assert.Equal(before, PlanningConstruction.Hash(state.Plan));
    }

    [Theory]
    [InlineData("unrelated")]
    [InlineData("invalidated")]
    [InlineData("empty")]
    [InlineData("wrong_owner")]
    [InlineData("already_complete")]
    [InlineData("stale")]
    public async Task CompletionChoiceRequiresAnUnreviewedOwnedAcceptedContribution(string defect)
    {
        var (state, _) = await Partial();
        var compact = state.Construction!.Compact!;
        var checkpoint = Assert.Single(state.Construction.Checkpoints);
        switch (defect)
        {
            case "unrelated": checkpoint.Step!.BlockId = "other"; break;
            case "invalidated": checkpoint.InvalidatedTaskIds.Add("compute"); break;
            case "empty": checkpoint.TaskIds.Clear(); break;
            case "wrong_owner": compact.CurrentStep!.BlockId = "other"; break;
            case "already_complete": compact.Blocks![0].CompletionCheckpoint = checkpoint.Sequence; break;
            case "stale": compact.CurrentStep!.BaseHash = "stale"; break;
        }
        Assert.False(OffersClose(PlanningCompactConstruction.DiscoverySchema(state)));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("ambiguous")]
    public async Task PublicOutputSelectionCannotManufactureAnUnchangedBinding(string defect)
    {
        var (state, _) = await Partial(selectedBoundOutput: true);
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Kind = "close"; step.DiscoveryComplete = true; step.CloseScopes = [];
        if (defect == "missing") step.OutputNames = ["not_bound"];
        else state.Plan!.Root.Outputs.Add(new("result", new() { Kind = "number", Number = 123 }));
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
        var before = JsonSerializer.Serialize(state.Plan, PlanningJsonContext.Default.TaskPlan);
        Assert.Null(PlanningCompactConstruction.PrepareSelectedClosure(state));
        Assert.Equal(before, JsonSerializer.Serialize(state.Plan, PlanningJsonContext.Default.TaskPlan));
        Assert.Null(state.Construction.Candidate);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LocalResultChainCanFinishAcceptedWorkWithoutAnExploratoryOperation(bool consumesAcceptedResult)
    {
        var (state, _) = await Partial();
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Kind = "sequence"; step.DiscoveryComplete = true; step.OperationIds = ["refresh"];
        var extension = new PlanningConstructionExtension
        {
            Scope = step.Scope, RequirementIds = step.RequirementIds, CompleteBlock = true,
            Tasks = [
                new() { Id = "normalize", Kind = "value", Objective = "Normalize the doubled result.", DependsOn = ["compute"],
                    Outputs = [new("result", consumesAcceptedResult ? new() { Kind = "output", Source = "compute", Port = "result" }
                        : new() { Kind = "number", Number = 1 })] },
                new() { Id = "prepared", Kind = "value", Objective = "Return the normalized result.",
                    Outputs = [new("result", new() { Kind = "output", Source = "normalize", Port = "result" })] }
            ]
        };
        var candidate = state.Construction.Candidate = PlanningConstruction.Apply(state, extension);
        var findings = PlanningCompactConstruction.CandidateFindings(state).ToList();
        Assert.Equal(!consumesAcceptedResult, findings.Any(finding => finding.Code == PlanningCommitments.MissingOperation));
        Assert.True(HybridWorkflowPlanner.NeedsBusinessReview(state, candidate));
        state.Construction.Compact.PendingCommitments["work"] = [new("refresh")];
        Assert.Contains(PlanningCompactConstruction.CandidateFindings(state), finding => finding.Code == PlanningCommitments.MissingOperation);
    }

    [Theory]
    [InlineData("total", true, true)]
    [InlineData("unrelated", false, true)]
    [InlineData(null, false, true)]
    [InlineData("total", true, false)]
    [InlineData("unrelated", false, false)]
    [InlineData(null, false, false)]
    public async Task DerivedLocalResultsCanProposeTheirPublicExportInTheSameReview(string? port, bool derivedExport, bool deferred)
    {
        var (state, _) = await Partial();
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Kind = "sequence"; step.DiscoveryComplete = true; step.OperationIds = ["refresh"];
        if (!deferred) step.OutputNames = ["report"];
        state.Requirements!.Outputs = [new() { Name = "report", Type = new() { Kind = "number" } }];
        var export = port is not null ? new TaskValue { Kind = "output", Source = "projected", Port = port }
            : new TaskValue { Kind = "number", Number = 1 };
        var candidate = state.Construction.Candidate = PlanningConstruction.Apply(state, new()
        {
            Scope = "/root", RequirementIds = step.RequirementIds, CompleteBlock = true,
            Tasks = [new() { Id = "prepared", Kind = "value", Objective = "Prepare the observed total.",
                Outputs = [new("total", new() { Kind = "output", Source = "compute", Port = "result" }),
                    new("unrelated", new() { Kind = "number", Number = 1 })] },
                new() { Id = "projected", Kind = "value", Objective = "Project both fields.",
                    Outputs = [new("total", new() { Kind = "output", Source = "prepared", Port = "total" }),
                        new("unrelated", new() { Kind = "output", Source = "prepared", Port = "unrelated" })] }],
            Outputs = deferred ? [] : [new("report", export)],
            BoundaryTransitions = deferred ? [new() { Scope = "/root", RequirementIds = step.RequirementIds,
                Outputs = [new("report", export)] }] : null
        });
        Assert.Empty(PlanningCompactConstruction.ExtensionFindings(state, candidate));
        Assert.Equal(!derivedExport, PlanningCompactConstruction.CandidateFindings(state)
            .Any(diagnostic => diagnostic.Code == PlanningCommitments.MissingOperation));
        Assert.True(HybridWorkflowPlanner.NeedsBusinessReview(state, candidate));
        Assert.Empty(state.Plan!.Root.Outputs);
        Assert.Equal(!deferred, candidate.Plan.Root.Outputs.Any(output => output.Name == "report"));
        state.Construction.Compact.PendingCommitments["work"] = [new("refresh")];
        Assert.Contains(PlanningCompactConstruction.CandidateFindings(state), diagnostic => diagnostic.Code == PlanningCommitments.MissingOperation);
    }

    [Theory]
    [InlineData("accepted")]
    [InlineData("existing_public_output")]
    [InlineData("unrelated_public_output")]
    [InlineData("extra_noninput_dependency")]
    [InlineData("present_effect")]
    [InlineData("restored_dependency")]
    [InlineData("unreviewed_replacement")]
    [InlineData("stale_owner")]
    [InlineData("baseline_input")]
    [InlineData("baseline_invalidated")]
    [InlineData("baseline_changed")]
    [InlineData("baseline_unused")]
    [InlineData("baseline_unrecorded")]
    [InlineData("baseline_only")]
    [InlineData("unfinished_rebuild")]
    [InlineData("present_with_port")]
    [InlineData("present_cannot_cite_existing_output")]
    [InlineData("judge_rejects")]
    [InlineData("unresolved_prerequisite")]
    [InlineData("missing_port")]
    [InlineData("unrelated_result")]
    [InlineData("partial_obligations")]
    [InlineData("unbound")]
    public async Task NewResponsibilityMaySubmitCitedDependencyEvidenceForItsOwnReview(string scenario)
    {
        var (state, runtime) = await Partial();
        var compact = state.Construction!.Compact!;
        var earlier = compact.CurrentBlockId;
        var block = new PlanningConstructionBlock
        {
            Id = "verification", Objective = "Verify the accepted multiplication against the requested result.",
            RequirementIds = ["work"], SuccessCriteria = ["The accepted value is the requested doubled result."],
            Dependencies = [new() { ResultId = "result:" + (scenario == "unrelated_result" ? "elsewhere" : earlier), Reason = "Inspect the earlier result." }]
        };
        compact.Blocks!.Add(block);
        compact.CurrentBlockId = block.Id;
        var step = compact.CurrentStep!;
        step.BlockId = block.Id; step.Kind = "close"; step.DiscoveryComplete = scenario != "unbound"; step.CloseScopes = [];
        step.InputTaskIds = ["compute"]; step.DependencyTaskIds = ["compute"];
        step.Inputs = [new() { Kind = "output", Source = "compute", Port = scenario == "missing_port" ? "missing" : "result" }];
        if (scenario is "present_effect" or "present_with_port" or "present_cannot_cite_existing_output")
            step.Inputs = [new() { Kind = "present", Source = "compute", Port = scenario == "present_with_port" ? "result" : null }];
        if (scenario is "existing_public_output" or "unrelated_public_output" or "present_cannot_cite_existing_output")
        {
            state.Requirements!.Outputs = [new() { Name = "report", Type = new() { Kind = "number" } }];
            state.Plan!.Root.Outputs = [new("report", scenario == "unrelated_public_output"
                ? new() { Kind = "number", Number = 1 } : new() { Kind = "output", Source = "compute", Port = "result" })];
            step.BaseHash = PlanningConstruction.Hash(state.Plan);
            step.OutputNames = ["report"];
        }
        if (scenario == "extra_noninput_dependency") step.DependencyTaskIds.Add("cleanup");
        if (scenario == "unresolved_prerequisite") step.Prerequisites = [new() { Need = "An unresolved source needs evidence." }];
        if (scenario == "partial_obligations") block.RequirementIds.Add("other");
        if (scenario is "unreviewed_replacement" or "stale_owner")
        {
            var predecessor = Assert.Single(state.Construction.Checkpoints);
            if (scenario == "unreviewed_replacement") predecessor.InvalidatedTaskIds.Add("compute");
            state.Construction.Checkpoints.Add(new()
            {
                Sequence = 2, BaseHash = predecessor.PlanHash, PlanHash = step.BaseHash, TaskIds = ["compute"],
                Step = new() { Kind = "revision", BaseHash = predecessor.PlanHash, Scope = "/root" },
                InvalidatedTaskIds = scenario == "stale_owner" ? ["compute"] : []
            });
        }
        if (scenario.StartsWith("baseline_", StringComparison.Ordinal))
        {
            var source = new PlanTask { Id = "source", Kind = "value", Objective = "Retain the source measurement.",
                Outputs = [new("measurement", new() { Kind = "number", Number = 2 })] };
            state.Request.Baseline = PlanningConstruction.Clone(new TaskPlan { Root = new() { Tasks = [source] } });
            var checkpoint = Assert.Single(state.Construction.Checkpoints);
            checkpoint.Sequence = 2;
            checkpoint.BaseHash = PlanningConstruction.Hash(state.Request.Baseline);
            if (scenario != "baseline_unrecorded") checkpoint.ImportedTaskIds.Add(source.Id);
            if (scenario != "baseline_unused") state.Plan!.Root.Tasks.Single().DependsOn.Add(source.Id);
            if (scenario == "baseline_changed") source.Outputs[0] = new("measurement", new() { Kind = "number", Number = 3 });
            state.Plan!.Root.Tasks.Insert(0, source);
            checkpoint.PlanHash = step.BaseHash = PlanningConstruction.Hash(state.Plan);
            state.Construction.Checkpoints.Insert(0, new() { Sequence = 1, PlanHash = checkpoint.BaseHash, TaskIds = [source.Id],
                InvalidatedTaskIds = scenario == "baseline_invalidated" ? [source.Id] : [],
                Fragment = new() { ["transition"] = "accepted_plan_baseline" } });
            if (scenario == "baseline_only") { step.Inputs.Clear(); step.InputTaskIds.Clear(); step.DependencyTaskIds.Clear(); }
            step.Inputs.Add(new() { Kind = "output", Source = source.Id, Port = "measurement" });
            step.InputTaskIds.Add(source.Id); step.DependencyTaskIds.Add(source.Id);
        }
        if (scenario is "restored_dependency" or "unfinished_rebuild")
        {
            var retainedTask = PlanningConstruction.Clone(state.Plan!).Root.Tasks.Single();
            if (scenario == "unfinished_rebuild") retainedTask.Id = "missing";
            state.Construction.RebuildTasks = [retainedTask];
            state.Construction.RebuildScopes = [new() { Path = "/root", Tasks = [retainedTask.Id] }];
        }
        var accepted = scenario is "accepted" or "existing_public_output" or "present_effect" or "restored_dependency" or "baseline_input";
        if (!accepted && scenario != "judge_rejects")
        {
            Assert.Null(PlanningCompactConstruction.PrepareSelectedClosure(state));
            Assert.Empty(PlanningCompactConstruction.DependencyCompletionBasis(state));
            return;
        }

        state.Phase = PlanningConstruction.DraftPurpose;
        var original = PlanningConstruction.Hash(state.Plan);
        var calls = runtime.Calls.Count;
        runtime.Respond = (_, _) => throw new InvalidOperationException("The selected unchanged claim requires no draft.");
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        var candidate = Assert.IsType<PlanningConstructionCandidate>(state.Construction!.Candidate);
        Assert.Equal(calls, runtime.Calls.Count);
        Assert.Equal(original, candidate.Hash);
        Assert.True(HybridWorkflowPlanner.NeedsBusinessReview(state, candidate));
        Assert.Contains(PlanningBusinessProjection.Build(state, global: false)["actions"]!.AsArray(), action => action!["id"]?.ToString() == "compute");
        Assert.Null(state.Construction.Compact!.Blocks!.Single(b => b.Id == block.Id).CompletionCheckpoint);
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            Assert.Contains("multiply", request.Prompt, StringComparison.Ordinal);
            return new() { Json = accepted ? BusinessReviewProtocolTests.Report("ok") : new JsonObject
            {
                ["decision"] = new JsonObject { ["verdict"] = "needs_change", ["reason"] = "The observed multiplier differs from the required result.",
                    ["obligations"] = new JsonArray("work"), ["targets"] = new JsonArray("compute") }
            } };
        };
        state = await BusinessReviewProtocolTests.Advance(PlannerFixture.Clone(state), runtime);
        Assert.Equal(accepted, state.Construction!.Compact!.Blocks!.Single(b => b.Id == block.Id).CompletionCheckpoint is not null);
        Assert.Equal(original, PlanningConstruction.Hash(state.Plan));
        Assert.Contains("/root", state.Construction.OpenScopes);
        Assert.All(state.Construction.Requirements, requirement => Assert.False(PlanningCompactConstruction.RequirementCompletionClaimed(state, requirement.Id)));
        Assert.Null(state.ApprovedHash);
        if (accepted)
        {
            var selection = PlanningCompactConstruction.SelectionContext(state);
            Assert.DoesNotContain(selection["availableResults"]!.AsArray(), item => item!["id"]?.ToString() == "result:" + block.Id);
            var reviewed = Assert.Single(Assert.IsType<JsonArray>(selection["overallProgress"]!["reviewedDependencyClaims"]))!;
            Assert.Equal(block.Id, reviewed["block"]!.ToString());
            Assert.Equal("result:" + earlier, Assert.Single(reviewed["dependencies"]!.AsArray())!.ToString());
            Assert.False(reviewed["executionObserved"]!.GetValue<bool>());
            if (scenario == "baseline_input") state.Construction.Checkpoints[0].InvalidatedTaskIds.Add("source");
            else state.Construction.Checkpoints[0].InvalidatedTaskIds.Add("compute");
            Assert.Null(PlanningCompactConstruction.SelectionContext(state)["overallProgress"]!["reviewedDependencyClaims"]);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SelectionShowsFreshReviewOfSurvivingImportedProducers(bool closesOriginalRequirement)
    {
        var (state, runtime) = await Partial();
        var construction = state.Construction!;
        var imported = Assert.Single(construction.Checkpoints);
        imported.Step = null;
        imported.Reviews.Clear();
        imported.Fragment = new() { ["transition"] = "accepted_plan_baseline" };
        var step = construction.Compact!.CurrentStep!;
        step.Kind = "close";
        step.DiscoveryComplete = true;
        step.CloseScopes = [];
        step.CloseRequirementIds = closesOriginalRequirement ? ["work"] : [];
        step.DependencyTaskIds = ["compute"];
        step.InputTaskIds = ["compute"];
        step.Inputs = [new() { Kind = "output", Source = "compute", Port = "result" }];
        if (closesOriginalRequirement)
        {
            construction.Candidate = PlanningConstruction.Apply(state, new()
            {
                Scope = "/root", CompleteBlock = true, RequirementIds = ["work"]
            });
        }
        else
        {
            step.DependencyTaskIds.Add("missing");
            step.InputTaskIds.Add("missing");
            Assert.Null(PlanningCompactConstruction.PrepareSelectedClosure(state));
            step.DependencyTaskIds.Remove("missing");
            step.InputTaskIds.Remove("missing");
            step.Prerequisites = [new() { Need = "Check that the multiplier matches the original requirement.", EvidenceAddresses = ["source:missing"] }];
            Assert.Null(PlanningCompactConstruction.PrepareSelectedClosure(state));
            step.Prerequisites[0].EvidenceAddresses = ["source:request:0:clause:0"];
            state = Assert.IsType<PlanningSession>(PlanningCompactConstruction.PrepareSelectedClosure(state));
            Assert.Equal(PlanningConstruction.Hash(state.Plan), state.Construction!.Candidate!.Hash);
            Assert.Equal(step.Prerequisites[0].Need, PlanningBusinessProjection.Build(state, global: false)["reviewPrerequisites"]![0]!["need"]!.ToString());
        }
        state.Phase = PlanningConstruction.LocalPurpose;
        static JsonArray Blocks(PlanningSession session) =>
            PlanningCompactConstruction.SelectionContext(session)["importedBaseline"]!["reviewedBlocks"]!.AsArray();
        Assert.Empty(Blocks(state));
        runtime.Respond = (_, _) => new() { Json = BusinessReviewProtocolTests.Report("ok") };
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        var reviewed = Assert.Single(Blocks(state))!;
        Assert.Equal(2, reviewed["checkpoint"]!.GetValue<int>());
        Assert.Equal(1, reviewed["reviewedProducerCount"]!.GetValue<int>());
        Assert.False(reviewed["executionObserved"]!.GetValue<bool>());
        Assert.Null(state.ApprovedHash);
        state.Construction!.Checkpoints[0].InvalidatedTaskIds.Add("compute");
        Assert.Empty(Blocks(state));
        state.Construction.Checkpoints[0].InvalidatedTaskIds.Clear();
        var completion = state.Construction!.Checkpoints[^1];
        completion.Reviews.Clear();
        Assert.Empty(Blocks(state));
    }

    [Theory]
    [InlineData("sequence")]
    [InlineData("guarded")]
    [InlineData("branch")]
    [InlineData("cleanup")]
    [InlineData("sibling")]
    [InlineData("invalidated")]
    [InlineData("public_return")]
    [InlineData("whole_result")]
    [InlineData("missing_port")]
    [InlineData("invalidated_whole_result")]
    public async Task ImportedSequenceCanRequestReviewWithoutClosingItsFrontier(string variant)
    {
        var (state, runtime) = await Partial();
        var construction = state.Construction!;
        var imported = Assert.Single(construction.Checkpoints);
        imported.Step = null;
        imported.Reviews.Clear();
        imported.Fragment = new() { ["transition"] = "accepted_plan_baseline" };
        var plan = state.Plan!;
        var body = plan.Root;
        if (variant == "sequence")
            for (var index = 0; index < 12; index++)
            {
                var producer = new PlanTask { Id = "observation_" + index, Kind = "value", Objective = "Retain the observation.",
                    Outputs = [new("value", new() { Kind = "number", Number = index })] };
                body.Tasks.Add(producer);
                imported.TaskIds.Add(producer.Id);
            }
        var wrapper = new PlanTask { Id = "workflow", Kind = "sequence", Objective = "Compute the requested result.", Body = body };
        plan.Root = new() { Tasks = [wrapper] };
        if (variant == "guarded") wrapper.Requires = new() { Kind = "boolean", Boolean = true };
        if (variant == "branch") { wrapper.Kind = "conditional"; wrapper.Condition = new() { Kind = "boolean", Boolean = true }; }
        if (variant == "cleanup") { body.Always = body.Tasks; body.Tasks = []; }
        imported.TaskIds.Add(wrapper.Id);
        if (variant == "invalidated") imported.InvalidatedTaskIds.Add(wrapper.Id);
        if (variant == "invalidated_whole_result") imported.InvalidatedTaskIds.Add("compute");
        const string scope = "/tasks/workflow/body";
        construction.OpenScopes = [scope, "/root"];
        if (variant == "sibling")
        {
            plan.Root.Tasks.Add(new() { Id = "sibling", Kind = "sequence", Body = new() });
            construction.OpenScopes.Add("/tasks/sibling/body");
        }
        var hash = imported.PlanHash = PlanningConstruction.Hash(plan);
        var compact = construction.Compact!;
        var step = compact.CurrentStep!;
        compact.CurrentStep = null;
        var request = PlanningCompactConstruction.ImplementationRequest(state);
        var menu = PlanningRepairPatch.RequestContext(request);
        if (variant == "sequence")
        {
            Assert.Contains(menu["producerPageIndex"]!["items"]!.AsArray(), row => row?["address"]?.ToString() == "page:interfaces:4");
            var read = new JsonObject { ["baseHash"] = hash, ["step"] = null, ["clarifications"] = null,
                ["evidenceRequests"] = new JsonArray("page:interfaces:4") };
            Assert.Empty(PlanningContractValidation.ValidateInstance(read, request.StructuredOutputSchema!));
        }
        if (variant is "sequence" or "cleanup" or "public_return" or "whole_result" or "missing_port" or "invalidated_whole_result") Assert.Equal(scope, menu["importedReviewScope"]?.ToString());
        else Assert.Null(menu["importedReviewScope"]);
        compact.CurrentStep = step;
        step.Scope = scope;
        step.Kind = "close";
        step.DiscoveryComplete = true;
        step.CloseScopes = [];
        step.BaseHash = hash;
        step.DependencyTaskIds = ["compute"];
        step.InputTaskIds = ["compute"];
        step.Inputs = [new() { Kind = "present", Source = "compute" }];
        if (variant is "whole_result" or "missing_port" or "invalidated_whole_result")
            step.Inputs = [new() { Kind = "output", Source = "compute", Port = variant == "missing_port" ? "missing" : null }];
        if (variant == "public_return") step.OutputNames = ["report"];

        var prepared = PlanningCompactConstruction.PrepareSelectedClosure(state);
        if (variant is not ("sequence" or "whole_result")) { Assert.Null(prepared); return; }
        Assert.NotNull(prepared);
        var candidate = prepared.Construction!.Candidate!;
        Assert.True(candidate.Extension.CompleteBlock);
        Assert.Equal(hash, candidate.Hash);
        Assert.Empty(candidate.Extension.CloseScopes);
        Assert.True(HybridWorkflowPlanner.NeedsBusinessReview(prepared, candidate));
        prepared.Phase = PlanningConstruction.LocalPurpose;
        runtime.Respond = (_, _) => new() { Json = BusinessReviewProtocolTests.Report("ok") };
        var reviewed = await BusinessReviewProtocolTests.Advance(prepared, runtime);
        Assert.Equal(construction.OpenScopes, reviewed.Construction!.OpenScopes);
        Assert.Equal(hash, PlanningConstruction.Hash(reviewed.Plan));
        Assert.Single(PlanningCompactConstruction.SelectionContext(reviewed)["importedBaseline"]!["reviewedBlocks"]!.AsArray());
        Assert.Null(reviewed.ApprovedHash);
    }

    private static async Task<(PlanningSession State, TestRuntime Runtime)> Partial(bool selectedBoundOutput = false)
    {
        var (state, runtime) = await BusinessReviewProtocolTests.Ready();
        state.Construction!.Candidate!.Extension.CompleteBlock = false;
        if (selectedBoundOutput)
        {
            state.Requirements!.Outputs = [new() { Name = "result", Type = new() { Kind = "number" } }];
            state.Construction.Compact!.CurrentStep!.OutputNames = ["result"];
            var extension = state.Construction.Candidate.Extension;
            extension.Outputs = [new("result", new() { Kind = "output", Source = "compute", Port = "result" })];
            state.Construction.Candidate = PlanningConstruction.Apply(state, extension);
        }
        state = await BusinessReviewProtocolTests.Advance(state, runtime);
        Assert.Single(state.Construction!.Checkpoints);
        state.Construction.Compact!.CurrentStep = new()
        {
            Id = "finish_business_block", BlockId = state.Construction.Compact.CurrentBlockId, Scope = "/root",
            BaseHash = PlanningConstruction.Hash(state.Plan), Objective = "Request review of the accepted doubled result.",
            RequirementIds = ["work"], ExpectedOutputs = ["The accepted doubled result"], CloseRequirementIds = [],
            OutputNames = selectedBoundOutput ? ["result"] : []
        };
        return (state, runtime);
    }

    private static bool OffersClose(JsonNode schema)
    {
        bool Visit(JsonNode? node) => node switch
        {
            JsonArray array => array.Any(Visit),
            JsonObject obj => obj["properties"]?["kind"]?["enum"] is JsonArray kinds && kinds.Any(kind => kind?.ToString() == "close") || obj.Any(pair => Visit(pair.Value)),
            _ => false
        };
        return Visit(schema["properties"]!["binding"]);
    }
}
