using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Planning.Examples;

namespace GnOuGo.Flow.Planning.Tests;

public sealed partial class CompactDeferredBindingTests
{
    private const string Objective = "Produce the requested exact record without external changes.";

    [Theory]
    [InlineData("Use mcp.call to retrieve the record.", true)]
    [InlineData("The reference is other_mcp.call.", false)]
    [InlineData("Read the record.", false)]
    public void CompactSelectionKeepsAnExplicitlyNamedCapabilityWithItsDistinctMethod(string prompt, bool named)
    {
        var (state, _) = Ready(false);
        var contract = Contract();
        AddContract(state, contract);
        state.Request.Prompt = prompt;
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        state.Request.Options["construction_limits"]!["phasePolicy"]!["navigation"]!["targetInputTokens"] = 1000;
        var before = PlanningConstruction.Hash(state.Plan);
        var request = PlanningCompactConstruction.ImplementationRequest(state);
        var page = PlanningRepairPatch.RequestContext(request);
        var row = Assert.Single(page["knownOperations"]!["items"]!.AsArray())!;
        Assert.Equal("read", row["name"]!.ToString());
        Assert.Null(row["description"]);
        Assert.Equal(named ? contract.StepType : null, row["stepType"]?.ToString());
        PlanningCompactConstruction.ValidateKnownSelection(state, [contract.Id], request);
        Assert.Null(state.Construction!.Compact!.CurrentStep);
        Assert.Equal(before, PlanningConstruction.Hash(state.Plan));
    }

    [Fact]
    public void RepeatedDecisionGuidanceExpiresWhenUsefulStateChanges()
    {
        var (state, _) = ReadyKnown();
        state.StrategyAttempts = [new JsonObject { ["phase"] = PlanningCompactConstruction.ImplementationPurpose,
            ["previousRequestId"] = "previous", ["blockId"] = state.Construction!.Compact!.CurrentBlockId,
            ["usefulState"] = PlanningProgress.Fingerprint(state), ["repeated"] = true }];
        var first = OriginalContext(PlanningCompactConstruction.ImplementationRequest(state));
        Assert.Equal("previous", first["repeatedDecision"]!["previousRequest"]!.ToString());
        state.StrategyAttempts[0]["usefulState"] = "obsolete";
        var second = OriginalContext(PlanningCompactConstruction.ImplementationRequest(state));
        Assert.Null(second["repeatedDecision"]);
        Assert.Null(second["nextDecision"]!["repeatedStrategy"]);
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("conflicting")]
    [InlineData("identical")]
    public void OnlyAnEligibleUnambiguousSelectedContractResetsExploration(string variant)
    {
        var (state, _) = ReadyKnown();
        var contract = Contract();
        state.Construction!.Compact!.CurrentStep = new() { OperationIds = [contract.Id] };
        state.Catalog!.Capabilities.Clear();
        state.Discovery.Resolved.Clear();
        PlanningProgress.Initialize(state);
        state.Construction.Compact.Progress!.NonProductiveModelCalls = 3;
        AddContract(state, contract);
        if (variant == "denied") state.Catalog.Policy.DeniedCapabilityIds.Add(contract.Id);
        else
        {
            var other = Contract();
            if (variant == "conflicting") other.Description += " Different contract.";
            state.Discovery.Resolved.Add(other);
        }
        state.ModelCalls++;
        PlanningProgress.Record(state);
        Assert.Equal(variant == "identical" ? 0 : 4, state.Construction.Compact.Progress.NonProductiveModelCalls);
    }

    [Fact]
    public void RecoveredImplementationCanReadArchivedBytesWithoutMakingThemBindings()
    {
        var (state, _) = ReadyKnown();
        var originalHash = PlanningConstruction.Hash(state.Plan);
        var evidence = state.Construction!.Evidence = new JsonObject();
        for (var i = 0; i < 32; i++)
            evidence["original:1:former_" + i] = new JsonObject { ["contextRole"] = "invalidated_original",
                ["id"] = "former_" + i, ["ports"] = new JsonArray("invented") };
        var first = OriginalContext(PlanningCompactConstruction.ImplementationRequest(state));
        var entry = first["retainedEvidence"]!["items"]![0]!["items"]![0]!;
        Assert.Single(first["evidence"]!.AsObject());
        var recovered = PlannerFixture.Clone(state);
        PlanningConstruction.LoadEvidence(recovered, [entry["evidence"]!.ToString()], purpose: PlanningCompactConstruction.ImplementationPurpose);
        var second = OriginalContext(PlanningCompactConstruction.ImplementationRequest(recovered));
        var key = entry["original"]!.ToString();
        Assert.True(JsonNode.DeepEquals(evidence[key], second["retainedEvidence"]!["values"]![key]));
        var decision = PlanningCompactConstruction.ImplementationDecision(recovered, second);
        Assert.DoesNotContain(decision.Bindings.Values.SelectMany(row => row.Direct), binding => binding.Port == "invented");
        Assert.Empty(recovered.Construction!.EvidenceRequests);
        Assert.Equal(originalHash, decision.PlanHash);
    }

    [Theory]
    [InlineData(2, 0, true)]
    [InlineData(2, -300, true)]
    [InlineData(2, 300, false)]
    [InlineData(3, 0, true)]
    [InlineData(3, 300, false)]
    [InlineData(3, 0, false, true)]
    public void AdjacentHistoryReadsStayTogetherAfterRecoveryWithinTheComparisonBudget(
        int count, int offset, bool fits, bool changedBasis = false)
    {
        var (state, _) = ReadyKnown();
        const string purpose = PlanningCompactConstruction.ImplementationPurpose;
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        state.Request.Options["diagnostic_progress_policy"] = "advisory-v1";
        state.RequestMeasurements = [];
        state.StrategyAttempts = [];
        var originals = state.Construction!.Evidence = new JsonObject();
        for (var index = 0; index < 14; index++)
            originals["original:1:former_" + index] = new JsonObject { ["contextRole"] = "invalidated_original",
                ["id"] = "former_" + index, ["ports"] = new JsonArray("private") };
        if (offset != 0)
        {
            // Reserve exactly one third for the comparison, including the address and metadata.
            var target = PlanningConstructionPhasePolicies.Resolve(state.Request, purpose).TargetInputTokens;
            originals["original:1:former_0"]!["payload"] = new string('x', target + offset);
        }
        var first = OriginalContext(PlanningCompactConstruction.ImplementationRequest(state));
        var entries = first["retainedEvidence"]!["items"]![0]!["items"]!.AsArray().Take(count).ToArray();
        foreach (var entry in entries)
        {
            var address = entry!["evidence"]!.ToString();
            var id = "issued-" + state.ModelCalls++;
            PlanningProgress.AssessAttempt(state, purpose, new JsonObject { ["evidenceRequests"] = new JsonArray(address) }, id);
            state.RequestMeasurements!.Add(new() { RequestId = id, Phase = purpose, Admission = "admitted", Result = "complete",
                Transitions = [new(state.Revision, "administrative", 0, 0, 0, state.ModelCalls)] });
            PlanningConstruction.LoadEvidence(state, [address], purpose: purpose);
            state = PlannerFixture.Clone(state);
        }
        if (changedBasis) state.StrategyAttempts![0]["usefulState"] = "earlier decision";
        var request = PlanningCompactConstruction.ImplementationRequest(state);
        var page = OriginalContext(request);
        foreach (var entry in entries)
        {
            var key = entry!["original"]!.ToString();
            if (entry == entries[0] && !fits)
            {
                Assert.Null(page["retainedEvidence"]!["values"]![key]);
                Assert.Contains(entry["evidence"]!.ToString(), PlanningCompactConstruction.OfferedHistoryChoices(state, page));
                continue;
            }
            Assert.True(JsonNode.DeepEquals(originals[key], page["retainedEvidence"]!["values"]![key]));
            Assert.DoesNotContain(entry["evidence"]!.ToString(), PlanningCompactConstruction.OfferedHistoryChoices(state, page));
        }
        Assert.DoesNotContain(PlanningCompactConstruction.ImplementationDecision(state, page).Bindings.Values.SelectMany(row => row.Direct),
            binding => binding.Port == "private");
        Assert.True(JsonNode.DeepEquals(originals, state.Construction!.Evidence));
    }

    [Fact]
    public void GroupedProofFollowsTheDraftDecisionThroughUnproductiveRepairAndRestart()
    {
        var (state, _) = Ready();
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Kind = "value";
        step.DiscoveryComplete = true;
        state.Phase = PlanningPhase.Replanning;
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        state.Request.Options["diagnostic_progress_policy"] = "advisory-v1";
        state.RequestMeasurements = [];
        state.StrategyAttempts = [];
        var originals = state.Construction.Evidence = new JsonObject();
        for (var index = 0; index < 12; index++)
            originals["task:prior_" + index] = new JsonObject { ["id"] = "prior_" + index };
        JsonObject Page() => OriginalContext(PlanningConstruction.DraftRequest(state, repair: true));
        var tokens = Page()["retainedEvidence"]!["items"]!.AsArray().Take(2).Select(row => row!["evidence"]!.ToString()).ToArray();
        foreach (var token in tokens)
        {
            var id = "issued-" + state.ModelCalls++;
            PlanningProgress.AssessAttempt(state, PlanningConstruction.DraftPurpose,
                new JsonObject { ["evidenceRequests"] = new JsonArray(token) }, id);
            PlanningConstruction.LoadEvidence(state, [token], purpose: "replan");
            state = PlannerFixture.Clone(state);
            PlanningProgress.AssessAttempt(state, PlanningConstruction.DraftPurpose,
                new JsonObject { ["extension"] = new JsonObject { ["tasks"] = new JsonArray() } }, "failed-" + state.ModelCalls++);
        }
        var page = Page();
        var values = page["retainedEvidence"]!["values"]!.AsObject();
        Assert.Equal(8, values.Count);
        foreach (var (key, value) in values) Assert.True(JsonNode.DeepEquals(originals[key], value));
        Assert.Empty(tokens.Intersect(PlanningCompactConstruction.OfferedHistoryChoices(state, page)));
        Assert.Empty(state.Construction!.Checkpoints);
        Assert.Null(state.Construction.Candidate);
    }

    [Fact]
    public void AShortEvidenceListCanStillExceedTheWorkingBudget()
    {
        var (state, _) = ReadyKnown();
        const string address = "original:1:former";
        var evidence = state.Construction!.Evidence = new JsonObject
        {
            [address] = new JsonObject { ["contextRole"] = "invalidated_original", ["text"] = new string('界', 32_000) },
            ["original:2:latest"] = new JsonObject { ["contextRole"] = "invalidated_original", ["id"] = "latest" }
        };
        var request = PlanningCompactConstruction.ImplementationRequest(state);
        var page = OriginalContext(request);
        var entry = page["retainedEvidence"]!["items"]![0]!["items"]![0]!;
        Assert.Equal(address, entry["original"]!.ToString());
        Assert.Null(page["evidence"]![address]);
        var recovered = PlannerFixture.Clone(state);
        PlanningConstruction.LoadEvidence(recovered, [entry["evidence"]!.ToString()], purpose: PlanningCompactConstruction.ImplementationPurpose);
        var read = OriginalContext(PlanningCompactConstruction.ImplementationRequest(recovered));
        Assert.True(JsonNode.DeepEquals(evidence[address], read["retainedEvidence"]!["values"]![address]));
        Assert.Equal(PlanningConstruction.Hash(state.Plan), PlanningConstruction.Hash(recovered.Plan));
    }

    [Theory]
    [InlineData("listed")]
    [InlineData("resolved")]
    [InlineData("denied")]
    [InlineData("superseded")]
    [InlineData("different_name")]
    public async Task SelectionCanLocateANamedListedOperationBeforeBindingItsContract(string condition)
    {
        var (state, runtime) = ReadyKnown();
        var capability = Contract();
        capability.Method = "read_record";
        var summary = new CapabilitySummary(capability.Id, "source", capability.Method, capability.Description,
            capability.StepType, capability.EffectKind, capability.Version, Operation: TaskOperations.Describe(capability));
        state.Discovery.Pages.Add(new("source", null, [summary], null, Query: Objective) { ActionId = "first" });
        var requested = condition == "different_name" ? "read_record_extended" : "read_record";
        PlanningCompactConstruction.CurrentBlock(state)!.ExpectedResults.Add("Use " + requested + " for the exact record.");
        if (condition == "denied") state.Catalog!.Policy.DeniedCapabilityIds.Add(capability.Id);
        if (condition == "resolved") AddContract(state, capability);
        if (condition == "superseded") state.Discovery.ActiveSourceActions = new()
        {
            [PlanningDiscoveryFocus.SourceKey("source", Objective, null)] = "second"
        };
        runtime.Respond = (request, _) =>
        {
            var hint = OriginalContext(request)["listedOperationsForDiscovery"];
            if (condition == "listed")
                Assert.Equal("read_record", Assert.Single(hint!["names"]!.AsArray())!.ToString());
            else Assert.Null(hint);
            Assert.Equal(condition == "resolved", SelectionOperationIds(state).Contains(capability.Id));
            return Wire(request, SelectKnown(state, null));
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.False(state.Construction!.Compact!.CurrentStep!.DiscoveryComplete);
        Assert.Empty(state.Construction.Compact.CurrentStep.OperationIds);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task LaterTaskPageOffersItsClosedGroupForAControlWithoutSelectingIt(bool open, bool retained)
    {
        var (state, runtime) = ReadyKnown();
        static PlanTask Text(string id) => new() { Id = id, Kind = "value", Objective = "Keep the original message.",
            Outputs = [new("message", new() { Kind = "string", Text = "Hello" })] };
        state.Plan!.Root.Tasks = Enumerable.Range(0, 8).Select(i => Text("prior_" + i)).ToList();
        state.Plan.Groups =
        [
            new() { Id = "format", Body = new() { Tasks = [Text("first"), Text("second")],
                Outputs = [new("result", new() { Kind = "output", Source = "second", Port = "message" })] } },
            new() { Id = "unrelated", Body = new() }
        ];
        var construction = state.Construction!;
        if (open) construction.OpenScopes.Add("/groups/format/body");
        if (retained) PlanningConstruction.LoadEvidence(state, ["page:interfaces:8"], purpose: PlanningCompactConstruction.ImplementationPurpose);
        else construction.Compact!.InterfaceOffset = 8;
        state = PlannerFixture.Clone(state);
        var issued = PlanningCompactConstruction.ImplementationRequest(state);
        var page = OriginalContext(issued);
        var decision = PlanningCompactConstruction.ImplementationDecision(state, page);
        var select = SelectKnown(state, "foreach");
        select["step"]!["groupId"] = "format";
        Assert.Equal(!open, PlanningContractValidation.ValidateInstanceFindings(select, issued.StructuredOutputSchema!).Count == 0);
        Assert.Null(state.Construction!.Compact!.CurrentStep);
        if (open)
        {
            Assert.Empty(decision.Groups);
            return;
        }
        Assert.Equal("format", Assert.Single(decision.Groups));
        var rows = (page["interfaces"] ?? page["evidence"]?["page:interfaces:8"])!.AsArray();
        var row = Assert.Single(rows.OfType<JsonObject>(), item => item["group"] is not null);
        Assert.Equal("group:format", row["evidence"]!.ToString());
        Assert.Equal("result", Assert.Single(row["outputs"]!.AsArray())!.ToString());
        runtime.Respond = (request, _) => Wire(request, select);
        var next = await Advance(state, runtime);
        Assert.Empty(next.Diagnostics);
        Assert.Equal("format", next.Construction!.Compact!.CurrentStep!.GroupId);
        Assert.Equal(decision.PlanHash, PlanningConstruction.Hash(next.Plan));
    }

    [Fact]
    public async Task RelatedGroupCannotDisplaceScheduledDeclarationsOrExceedPageSize()
    {
        var (state, runtime) = ReadyKnown();
        state.Plan!.Root.Tasks = Enumerable.Range(0, 4).Select(i => new PlanTask
        {
            Id = "prior_" + i, Kind = "value", Objective = "Keep the original message.",
            Outputs = [new("message", new() { Kind = "string", Text = "Hello" })]
        }).ToList();
        state.Plan.Groups = Enumerable.Range(0, 8).Select(i => new TaskGroup { Id = "group_" + i, Body = new() }).ToList();
        state.Plan.Groups[0].Body.Tasks.Add(new()
        {
            Id = "inside", Kind = "value", Objective = "Return the original greeting.",
            Outputs = [new("greeting", new() { Kind = "string", Text = "Welcome" })]
        });
        var rows = PlanningCompactConstruction.InterfaceDirectory(state, null, 4);
        Assert.Contains(rows, item => item?["task"]?.ToString() == "inside");
        Assert.Equal(["group_4", "group_5", "group_6", "group_7"],
            rows.Select(item => item?["group"]?.ToString()).OfType<string>());
        state.Construction!.Compact!.InterfaceOffset = 4;
        var path = Assert.Single(rows.OfType<JsonObject>(), row => row["task"] is not null)["groupEvidence"]!.ToString();
        Assert.Equal("group:group_0", path);
        var issued = PlanningCompactConstruction.ImplementationRequest(state);
        var read = SelectKnown(state, "call");
        read["step"] = null;
        read["evidenceRequests"] = new JsonArray(path);
        Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(read, issued.StructuredOutputSchema!));
        runtime.Respond = (request, _) => Wire(request, read);
        state = PlannerFixture.Clone(await Advance(state, runtime));
        Assert.Empty(state.Diagnostics);
        var selection = SelectKnown(state, "call");
        selection["step"]!["groupId"] = "group_0";
        runtime.Respond = (request, _) => Wire(request, selection);
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal("group_0", state.Construction!.Compact!.CurrentStep!.GroupId);
        var draft = Draft(state);
        draft["extension"] = JsonSerializer.SerializeToNode(new PlanningConstructionExtension
        {
            Scope = "/root", CompleteBlock = true, RequirementIds = ["req_0"],
            Tasks = [new() { Id = "invoke", Kind = "call", Group = "group_0", Objective = Objective }]
        }, PlanningJsonContext.Default.PlanningConstructionExtension);
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningConstruction.DraftPurpose, purpose);
            return Wire(request, draft);
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        var candidate = Assert.IsType<PlanningConstructionCandidate>(state.Construction!.Candidate);
        Assert.Equal("group_0", candidate.Plan.Root.Tasks.Last().Group);
        Assert.Empty(TaskPlanCompiler.ValidateConstruction(candidate.Plan, state.Catalog!, state.Request,
            candidate.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics);
        Assert.False(candidate.BusinessReviewed);
        Assert.Null(state.ApprovedHash);
        Assert.Equal(PlanningConstruction.LocalPurpose, state.Phase);
        runtime.Respond = (_, purpose) =>
        {
            Assert.Equal(PlanningConstruction.LocalPurpose, purpose);
            return new() { Json = BusinessReviewProtocolTests.Report("ok") };
        };
        state = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Null(state.ApprovedHash);
        Assert.Contains("invoke", state.Construction!.Checkpoints.Last().TaskIds);
    }

    [Theory]
    [InlineData(121)]
    [InlineData(374)]
    [InlineData(380)]
    [InlineData(391)]
    public async Task GeneratedGroupChoicesAgreeAcrossPagingRecoverySchemaAndApplication(int seed)
    {
        var random = new Random(seed);
        for (var sample = 0; sample < 8; sample++)
        {
            var (state, runtime) = ReadyKnown();
            var count = random.Next(2, 17);
            var expected = new HashSet<string>(StringComparer.Ordinal);
            for (var index = 0; index < count; index++)
            {
                var id = "group_" + index;
                state.Plan!.Groups.Add(new() { Id = id, Body = new() });
                if (index % 4 == 0 || index > 1 && random.Next(2) == 0) expected.Add(id);
                else state.Construction!.OpenScopes.Add("/groups/" + id + "/body");
            }
            state.Construction!.ScopeCursor = random.Next(state.Construction.OpenScopes.Count);
            state.Construction.Compact!.InterfaceOffset = random.Next((count + 3) / 4) * 4;
            if (sample % 2 == 0) state = PlannerFixture.Clone(state);
            var request = PlanningCompactConstruction.ImplementationRequest(state);
            var page = OriginalContext(request);
            var decision = PlanningCompactConstruction.ImplementationDecision(state, page);
            var visible = state.Plan!.Groups.Skip(state.Construction!.Compact!.InterfaceOffset).Take(4).Select(group => group.Id);
            expected.IntersectWith(visible);
            Assert.True(expected.SetEquals(decision.Groups), $"seed={seed}, sample={sample}");
            Assert.Equal(state.Revision, decision.Revision);
            var scope = decision.Scopes[random.Next(decision.Scopes.Length)];
            var choice = expected.Order(StringComparer.Ordinal).ElementAt(random.Next(expected.Count));
            var selected = SelectKnown(state, "call");
            selected["step"]!["scope"] = scope;
            foreach (var group in state.Plan!.Groups.Select(group => group.Id).Append("missing"))
            {
                selected["step"]!["groupId"] = group;
                var valid = PlanningContractValidation.ValidateInstanceFindings(selected, request.StructuredOutputSchema!).Count == 0;
                Assert.True(valid == expected.Contains(group), $"seed={seed}, sample={sample}, group={group}, scope={scope}");
            }
            selected["step"]!["groupId"] = choice;
            runtime.Respond = (issued, _) => Wire(issued, selected);
            var result = await Advance(state, runtime);
            Assert.Empty(result.Diagnostics);
            Assert.Single(runtime.Calls);
            Assert.Equal(choice, result.Construction!.Compact!.CurrentStep!.GroupId);
            Assert.Equal(scope, result.Construction.Compact.CurrentStep.Scope);
            Assert.Equal(decision.PlanHash, PlanningConstruction.Hash(result.Plan));
        }
    }

    [Theory]
    [InlineData("catalog")]
    [InlineData("frontier")]
    [InlineData("requirements")]
    [InlineData("permission")]
    [InlineData("edit")]
    [InlineData("original")]
    [InlineData("remaining")]
    [InlineData("consumer")]
    public async Task RecoveredDecisionRefusesChangedAuthorityBeforeDispatch(string change)
    {
        var (state, runtime) = ReadyKnown();
        state.Phase = PlanningCompactConstruction.ImplementationPurpose;
        var request = PlanningCompactConstruction.ImplementationRequest(state);
        var issued = PlanningModelCalls.PrepareRequest(state, state.Phase, request.Prompt, request.StructuredOutputSchema!.AsObject());
        state.PendingCall = new() { Id = issued.ClientRequestId!, Purpose = state.Phase, Request = issued,
            DecisionBasis = PlanningCompactConstruction.DecisionBasis(state) };
        state = PlannerFixture.Clone(state);
        switch (change)
        {
            case "catalog": state.Catalog!.StepContracts["changed"] = true; break;
            case "frontier": state.Construction!.OpenScopes.Clear(); break;
            case "requirements": state.Requirements!.Inputs!.Add(new() { Name = "new_input" }); break;
            case "permission": state.Catalog!.Policy.DeniedCapabilityIds.Add("denied"); break;
            case "edit": state.EditablePaths = ["/root/outputs"]; break;
            case "original": state.Request.Prompt += " A different caller constraint."; break;
            case "remaining": state.Construction!.Requirements[0].Status = "closed"; break;
            case "consumer": state.Construction!.Compact!.SuspendedSteps = [new() { Id = "missing_input" }]; break;
        }
        await Assert.ThrowsAsync<PlanningConflictException>(() => PlanningModelCalls.CallAsync(state, runtime,
            state.Phase, request.Prompt, request.StructuredOutputSchema.AsObject(), PlannerFixture.Ct));
        Assert.Empty(runtime.Calls);
        Assert.Equal(issued.Prompt, state.PendingCall!.Request.Prompt);
    }

    [Fact]
    public void ReadOnlyEvidenceCannotIntroduceASelectableProducer()
    {
        var (state, _) = ReadyKnown();
        state.Plan!.Root.Tasks.Add(new() { Id = "producer", Kind = "value", Objective = Objective,
            Outputs = [new("result", new() { Kind = "string", Text = "accepted" })] });
        var page = PlanningCompactConstruction.ImplementationContext(state);
        var directory = page["interfaces"]!.DeepClone();
        page["interfaces"] = new JsonArray();
        page["evidence"] = new JsonObject
        {
            ["source:request:0"] = new JsonObject { ["id"] = "producer", ["ports"] = new JsonArray("result") }
        };
        Assert.DoesNotContain(PlanningCompactConstruction.ImplementationDecision(state, page).Bindings[("/root", 0)].Direct, value => value.Source == "producer");
        page["evidence"]!["page:interfaces:0"] = directory;
        Assert.Contains(new PlanningCompactConstruction.BindingChoice("output", "producer", "result"),
            PlanningCompactConstruction.ImplementationDecision(state, page).Bindings[("/root", 0)].Direct);
    }

    [Fact]
    public async Task KnownClosedGroupAndRelatedCachedOperationBindInOneSelection()
    {
        var (state, runtime) = ReadyKnown();
        state.Catalog!.Capabilities.Add(Contract());
        state.Plan!.Groups.Add(new() { Id = "worker", Body = new() });
        var pages = new Pages(); runtime.Capabilities = pages;
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningConstruction.DraftPurpose, purpose);
            Assert.NotNull(request.StructuredOutputSchema!["properties"]?["step"]);
            var response = SelectKnown(state, "call", "read");
            response["step"]!["groupId"] = "worker";
            return Wire(request, response);
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        var step = state.Construction!.Compact!.CurrentStep!;
        Assert.Equal("call", step.Kind);
        Assert.Equal("worker", step.GroupId);
        Assert.Equal(["read"], step.OperationIds);
        Assert.True(step.DiscoveryComplete);
        Assert.Single(runtime.Calls);
        Assert.Empty(pages.Cursors);
        Assert.Empty(pages.Resolutions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KnownKnownSelectionAdmitsTheExactContractAndDraftsWithoutDiscovery(bool catalogContract)
    {
        var (state, runtime) = ReadyKnown();
        var capability = Contract();
        capability.Composition = new(1, "complete_operation", [new("tool", "open_record"), new("tool", "close_record")]);
        if (catalogContract) state.Catalog!.Capabilities.Add(capability); else AddContract(state, capability);
        var pages = new Pages(); runtime.Capabilities = pages;
        var baseline = PlanningConstruction.Hash(state.Plan);
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningConstruction.DraftPurpose, purpose);
            Assert.NotNull(request.StructuredOutputSchema!["properties"]?["step"]);
            var descriptor = Assert.Single(OriginalContext(request)["knownOperations"]!["items"]!.AsArray())!;
            Assert.Equal("read", descriptor["id"]!.ToString());
            var composed = Assert.Single(OriginalContext(request)["operationCompositions"]!.AsArray())!;
            Assert.Equal("read", composed["id"]!.ToString());
            Assert.Equal(capability.Version, composed["version"]!.ToString());
            Assert.Equal("open_record", composed["composition"]!["encapsulates"]![0]!["method"]!.ToString());
            if (descriptor["description"] is { } text) Assert.Equal(capability.Description, text.ToString());
            else Assert.NotNull(descriptor["descriptionEvidence"]);
            return new LLMResponse { Json = SelectKnown(state, "operation", "read") };
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        var step = state.Construction!.Compact!.CurrentStep!;
        Assert.True(step.DiscoveryComplete); Assert.Equal(new[] { "read" }, step.OperationIds);
        Assert.Equal("read", Assert.Single(state.Construction!.Compact!.PendingCommitments["req_0"]).Operation);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan)); Assert.Empty(state.Construction!.Checkpoints);
        Assert.Equal(1, state.ModelCalls); Assert.Equal(0, state.ReplanAttempts);
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningConstruction.DraftPurpose, purpose);
            var view = Assert.Single(OriginalContext(request)["operations"]!.AsArray())!;
            Assert.Equal("complete_operation", view["composition"]!["kind"]!.ToString());
            Assert.Equal("close_record", view["composition"]!["encapsulates"]![1]!["method"]!.ToString());
            Assert.Contains("target", view["inputSchema"]!["required"]!.AsArray().Select(value => value!.ToString()));
            var response = Draft(state);
            var extension = new PlanningConstructionExtension { CompleteBlock = false, RequirementIds = ["req_0"], Tasks = [new()
                { Id = "read_exact", Kind = "operation", Operation = "read", Objective = Objective,
                    Inputs = [new("target", new() { Kind = "string", Text = "EXACT" })] }] };
            response["extension"] = JsonSerializer.SerializeToNode(extension, PlanningJsonContext.Default.PlanningConstructionExtension);
            return Wire(request, response);
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics); Assert.NotNull(state.Construction!.Candidate);
        Assert.Equal(2, state.ModelCalls); Assert.Empty(state.Construction!.Checkpoints);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        Assert.Empty(pages.Cursors); Assert.Empty(pages.Resolutions);
    }

    [Fact]
    public async Task DeferredImplementationSelectionCarriesImportsWithoutDeclaringOperationIds()
    {
        var (state, runtime) = ReadyKnown();
        AddContract(state, Contract());
        state.Requirements!.Inputs!.Add(new() { Name = "recordKey", Type = new() { Kind = "string" } });
        state.Plan!.Inputs.Add(state.Requirements.Inputs.Single());
        runtime.Respond = (request, _) =>
        {
            var response = SelectKnown(state, null);
            var step = response["step"]!.AsObject();
            step["inputs"] = new JsonArray(new JsonObject { ["kind"] = "input", ["source"] = "recordKey" });
            step.Remove("operationIds");
            Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(response, request.StructuredOutputSchema!));
            var injected = response.DeepClone();
            injected["step"]!["operationIds"] = new JsonArray("read");
            Assert.NotEmpty(PlanningContractValidation.ValidateInstanceFindings(injected, request.StructuredOutputSchema!));
            return new() { Json = response };
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        var selected = state.Construction!.Compact!.CurrentStep!;
        Assert.Null(selected.Kind);
        Assert.Empty(selected.OperationIds);
        Assert.False(selected.DiscoveryComplete);
        Assert.Equal("recordKey", Assert.Single(selected.Inputs).Source);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("value")]
    public async Task KnownUnknownAndLocalSelectionsKeepTheirExistingPaths(string? kind)
    {
        var (state, runtime) = ReadyKnown(); AddContract(state, Contract());
        var pages = new Pages(); runtime.Capabilities = pages;
        runtime.Respond = (request, _) => Wire(request, SelectKnown(state, kind));
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics); Assert.Equal(kind, state.Construction!.Compact!.CurrentStep!.Kind);
        Assert.Equal(kind is not null, state.Construction!.Compact!.CurrentStep.DiscoveryComplete);
        Assert.Equal(1, state.ModelCalls); Assert.Empty(pages.Cursors); Assert.Empty(pages.Resolutions);
        if (kind is null)
        {
            runtime.Respond = (request, purpose) =>
            { Assert.Equal(PlanningCompactConstruction.DiscoveryPurpose, purpose); return Wire(request, Binding("operation")); };
            state = await Advance(state, runtime);
            Assert.Empty(state.Diagnostics); Assert.True(state.Construction!.Compact!.CurrentStep!.DiscoveryComplete);
            Assert.Equal(2, state.ModelCalls); Assert.Equal(0, state.ReplanAttempts);
        }
    }

    [Fact]
    public async Task CollectionFragmentBindsProjectedFieldsAtTheConsumerInOneDraft()
    {
        var (state, runtime) = ReadyKnown();
        var sink = Contract();
        sink.Id = sink.Method = "store_grid";
        sink.InputSchema = JsonNode.Parse("""{"type":"object","required":["cells"],"properties":{"cells":{"type":"array","items":{"type":"array","items":{"type":"string"}}}}}""")!.AsObject();
        state.Catalog!.Capabilities.Add(sink);
        state.Catalog.AllowedStepTypes.AddRange(["set", "workflow.call", "loop.sequential"]);
        runtime.Respond = (request, _) => Wire(request, SelectKnown(state, "foreach", sink.Id));
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningConstruction.DraftPurpose, purpose);
            Assert.Contains(PlanningCompactConstruction.ValueSemantics, request.StructuredOutputSchema!["description"]!.ToString());
            static TaskValue Record(string label) => new() { Kind = "object", Members = [new("label", new() { Kind = "string", Text = label })] };
            var repeated = Record("  repeated\tlabel  ");
            var field = new TaskValue { Kind = "field", Port = "label", Items = [new() { Kind = "item" }] };
            var extension = new PlanningConstructionExtension { RequirementIds = ["req_0"], CompleteBlock = false, Tasks =
            [
                new() { Id = "project", Kind = "foreach", Objective = "Preserve each original label in order.",
                    Items = new() { Kind = "array", Items = [repeated, Record("middle"), repeated] }, MaxItems = 3,
                    Body = new() { Outputs = [new("row", new() { Kind = "array", Items = [field] })] } },
                new() { Id = "store", Kind = "operation", Operation = sink.Id, Objective = "Store the ordered cells.",
                    Inputs = [new("cells", new() { Kind = "output", Source = "project", Port = "row" })] }
            ] };
            var response = Draft(state);
            response["extension"] = PlanningConstruction.Node(extension, PlanningJsonContext.Default.PlanningConstructionExtension);
            return Wire(request, response);
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        var plan = Assert.IsType<PlanningConstructionCandidate>(state.Construction!.Candidate).Plan;
        var compiled = new TaskPlanCompiler().Compile(plan, state.Catalog!, state.Request);
        Assert.Empty(compiled.Diagnostics);
        var yaml = new PlanningGraphCompiler().Compile(compiled.Graph!, state.Catalog!);
        Assert.Contains("store_grid", yaml);
        Assert.DoesNotContain("template.render", yaml);
        Assert.DoesNotContain("llm.call", yaml);
        Assert.DoesNotContain("mapping.dynamic", yaml);
        Assert.Equal(2, runtime.Calls.Count);

        var writes = new List<JsonNode>();
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer(sink.Server!, new() { Tools = [new() { Name = sink.Method!, InputSchema = sink.InputSchema,
            OutputSchema = sink.OutputSchema }], ToolHandlers = new() { [sink.Method!] = args =>
            {
                writes.Add(args!["cells"]!.DeepClone());
                return new() { Content = new JsonObject() };
            } } });
        var execution = await LookupCompilationTests.Execute(yaml, new JsonObject(), new() { McpClientFactory = factory });
        Assert.True(execution.Success, execution.Error?.Message);
        Assert.True(JsonNode.DeepEquals(new JsonArray(new JsonArray("  repeated\tlabel  "), new JsonArray("middle"),
            new JsonArray("  repeated\tlabel  ")), Assert.Single(writes)));
    }

    [Fact]
    public async Task IncompleteObservationCanReachItsReportBeforeAnyConditionalEffect()
    {
        var (state, runtime) = ReadyKnown();
        var eligible = new TaskInput { Name = "eligible", Type = new() { Kind = "boolean" } };
        var reason = new TaskInput { Name = "reason", Type = new() { Kind = "string" } };
        state.Requirements!.Inputs!.AddRange([eligible, reason]);
        state.Plan!.Inputs.AddRange([eligible, reason]);
        state.Requirements.Outputs = [new() { Name = "report", Type = new() { Kind = "string" }, Required = true }];
        var sink = Contract();
        AddContract(state, sink);
        state.Catalog!.AllowedStepTypes.AddRange(["set", "switch", "workflow.call"]);
        runtime.Respond = (request, _) =>
        {
            var selection = SelectKnown(state, "conditional", sink.Id);
            selection["step"]!["outputNames"] = new JsonArray("report");
            return Wire(request, selection);
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        runtime.Respond = (request, _) =>
        {
            Assert.Contains("preserve the observed reason in otherwise", request.Prompt);
            var conditional = new PlanTask { Id = "deliver", Kind = "conditional", Objective = "Deliver eligible work and report either outcome.",
                Condition = new() { Kind = "input", Source = "eligible" },
                Body = new() { Tasks = [new() { Id = "persist", Operation = sink.Id, Objective = "Persist complete work.",
                    Inputs = [new("target", new() { Kind = "string", Text = "ready" })] }],
                    Outputs = [new("status", new() { Kind = "string", Text = "delivered" })] },
                Otherwise = new() { Outputs = [new("status", new() { Kind = "input", Source = "reason" })] } };
            var response = Draft(state);
            response["extension"] = PlanningConstruction.Node(new PlanningConstructionExtension
                { RequirementIds = ["req_0"], CompleteBlock = false, Tasks = [conditional],
                    Outputs = [new("report", new() { Kind = "output", Source = "deliver", Port = "status" })] }, PlanningJsonContext.Default.PlanningConstructionExtension);
            var wire = Wire(request, response);
            Assert.Empty(PlanningContractValidation.ValidateInstance(wire.Json, request.StructuredOutputSchema!));
            return wire;
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        var plan = Assert.IsType<PlanningConstructionCandidate>(state.Construction!.Candidate).Plan;
        var compiled = new TaskPlanCompiler().Compile(plan, state.Catalog!, state.Request);
        Assert.Empty(compiled.Diagnostics);
        var yaml = new PlanningGraphCompiler().Compile(compiled.Graph!, state.Catalog!);
        var effects = 0;
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer(sink.Server!, new() { Tools = [new() { Name = sink.Method!, InputSchema = sink.InputSchema,
            OutputSchema = sink.OutputSchema }], ToolHandlers = new() { [sink.Method!] = _ =>
                { effects++; return new() { Content = new JsonObject() }; } } });
        foreach (var ready in new[] { false, true })
        {
            var result = await LookupCompilationTests.Execute(yaml, new JsonObject { ["eligible"] = ready, ["reason"] = "missing sample" },
                new() { McpClientFactory = factory });
            Assert.True(result.Success, result.Error?.Message);
            Assert.Equal(ready ? "delivered" : "missing sample", result.Outputs!["report"]!.ToString());
            Assert.Equal(ready ? 1 : 0, effects);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CachedOperationConsumesGuardedNullableControlExportInTheIssuedGrammar(bool readFields)
    {
        var (state, runtime) = ReadyKnown();
        var record = new TaskInput { Name = "record", Type = readFields
            ? new() { Kind = "object", Nullable = true, Fields = [new() { Name = "ready", Type = new() { Kind = "boolean" } },
                new() { Name = "complete", Type = new() { Kind = "boolean" } }, new() { Name = "retained", Type = new() { Kind = "boolean" } },
                new() { Name = "target", Type = new() { Kind = "string" } }] }
            : new() { Kind = "string", Nullable = true } };
        state.Requirements!.Inputs!.Add(record);
        state.Plan!.Inputs.Add(record);
        var operation = Contract();
        AddContract(state, operation);
        state.Catalog!.AllowedStepTypes.AddRange(["set", "workflow.call", "validation", "switch"]);
        var pages = new Pages();
        runtime.Capabilities = pages;
        runtime.Respond = (request, _) => Wire(request, SelectKnown(state, "sequence", operation.Id));
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningConstruction.DraftPurpose, purpose);
            static TaskValue Export() => new() { Kind = "output", Source = "capture", Port = "reference" };
            static TaskValue Field(string name) => new() { Kind = "field", Port = name, Items = [Export()] };
            Assert.Contains("Bind the guarded value directly", request.StructuredOutputSchema!["description"]!.ToString(), StringComparison.Ordinal);
            TaskValue guard = new() { Kind = "predicate", Predicate = "not_equal", Items = [Export(), new()] };
            if (readFields)
            {
                var guidance = request.StructuredOutputSchema!["description"]!.ToString();
                Assert.Contains("When failure must stop, combine the mandatory checks in one consumer requires", guidance, StringComparison.Ordinal);
                Assert.Contains("a foreach over a nullable collection, inside its true body", guidance, StringComparison.Ordinal);
            }
            var extension = new PlanningConstructionExtension { RequirementIds = ["req_0"], CompleteBlock = false, Tasks =
            [
                new() { Id = "capture", Kind = "sequence", Objective = "Expose the original reference.",
                    Body = new() { Outputs = [new("reference", new() { Kind = "input", Source = "record" })] } },
                new() { Id = "read_exact", Operation = operation.Id, Objective = Objective,
                    Requires = guard, Inputs = [new("target", readFields ? Field("target") : Export())] }
            ] };
            var response = Draft(state);
            response["extension"] = PlanningConstruction.Node(extension, PlanningJsonContext.Default.PlanningConstructionExtension);
            var wire = Wire(request, response);
            if (readFields)
            {
                var guarded = wire.Json!["extension"]!["tasks"]![1]!;
                JsonObject Flag(string port) => new() { ["kind"] = "field", ["port"] = port,
                    ["items"] = new JsonArray(new JsonObject { ["kind"] = "output", ["source"] = "capture", ["port"] = "reference" }) };
                guarded["requires"] = new JsonObject { ["all"] = new JsonArray(guarded["requires"]!.DeepClone(),
                    Flag("ready"), Flag("complete"), Flag("retained")) };
            }
            Assert.Empty(PlanningContractValidation.ValidateInstance(wire.Json, request.StructuredOutputSchema!));
            var invalid = wire.Json!.DeepClone();
            var task = invalid["extension"]!["tasks"]!.AsArray().Single(t => t!["id"]!.ToString() == "read_exact")!;
            foreach (var guardJson in new[]
                     {
                         """{"kind":"null"}""",
                         """{"kind":"index"}""",
                         """{"kind":"predicate","predicate":"and","items":[{"kind":"boolean","boolean":true},{"kind":"null"}]}""",
                         """{"kind":"predicate","predicate":"not","items":[{"kind":"number","number":1}]}"""
                     })
            {
                task["requires"] = JsonNode.Parse(guardJson);
                Assert.NotEmpty(PlanningContractValidation.ValidateInstance(invalid, request.StructuredOutputSchema!));
            }
            return wire;
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        var candidate = Assert.IsType<PlanningConstructionCandidate>(state.Construction!.Candidate);
        var compiled = new TaskPlanCompiler().Compile(candidate.Plan, state.Catalog!, state.Request);
        Assert.Empty(compiled.Diagnostics);
        var yaml = new PlanningGraphCompiler().Compile(compiled.Graph!, state.Catalog!);
        var received = new List<string>();
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer(operation.Server!, new() { Tools = [new() { Name = operation.Method!, InputSchema = operation.InputSchema,
            OutputSchema = operation.OutputSchema }], ToolHandlers = new() { [operation.Method!] = args =>
            {
                received.Add(args!["target"]!.GetValue<string>());
                return new() { Content = new JsonObject() };
            } } });
        Assert.Equal(["capture", "read_exact"], candidate.Plan.Root.Tasks.Select(task => task.Id));
        static JsonObject Observation(bool ready, bool complete, bool retained) => new()
        { ["ready"] = ready, ["complete"] = complete, ["retained"] = retained, ["target"] = "original" };
        (JsonNode? Value, bool Succeeds)[] cases = readFields
            ? [(Observation(true, true, true), true), (Observation(false, true, true), false),
                (Observation(true, false, true), false), (Observation(true, true, false), false), (null, false)]
            : [(JsonValue.Create("original"), true), (null, false)];
        foreach (var (value, succeeds) in cases)
        {
            var result = await LookupCompilationTests.Execute(yaml, new JsonObject { ["record"] = value }, new() { McpClientFactory = factory });
            Assert.Equal(succeeds, result.Success);
            if (!succeeds) Assert.Equal("INPUT_VALIDATION", result.Error!.Code);
        }
        Assert.Equal(["original"], received);
        Assert.Equal(2, runtime.Calls.Count);
        Assert.Empty(pages.Cursors);
        Assert.Empty(pages.Resolutions);
        if (!readFields)
        {
            candidate.Plan.Root.Tasks.Single(task => task.Id == "read_exact").Requires = null;
            Assert.Contains(new TaskPlanCompiler().Compile(candidate.Plan, state.Catalog!, state.Request).Diagnostics,
                finding => finding.Code == "TASK_INPUT_TYPE" && finding.Location == "/tasks/read_exact/inputs/target");
        }
    }

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(false, false, false, true)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, false, false, true, 10)]
    public void SelectionKeepsOnlyTheExactSmallArchivedSuccessor(bool advisory, bool changed, bool damaged, bool expected, int count = 6)
    {
        var (state, _) = ReadyKnown();
        if (advisory)
        {
            state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
            state.Request.Options["diagnostic_progress_policy"] = "advisory-v1";
        }
        for (var index = 0; index < count; index++)
        {
            var contract = Contract();
            contract.Id = contract.Method = "read_" + index;
            AddContract(state, contract);
        }
        var next = PlanningCompactConstruction.ImplementationContext(state)["knownOperations"]!["next"]!.ToString();
        PlanningConstruction.LoadEvidence(state, [next], purpose: PlanningCompactConstruction.ImplementationPurpose);
        while (state.Construction!.Evidence![next]!["next"] is { } successor)
        {
            next = successor.ToString();
            PlanningConstruction.LoadEvidence(state, [next], purpose: PlanningCompactConstruction.ImplementationPurpose);
        }
        var evidence = state.Construction!.Evidence!;
        for (var index = 0; index < 9; index++) evidence["task:previous_" + index] = new JsonObject { ["id"] = "previous_" + index };
        state.Construction.InspectedEvidenceWindow = ["task:previous_8"];
        if (damaged) evidence[next]!["items"]![1]!["hash"] = "unverified";
        var snapshot = evidence.DeepClone();
        if (changed) state.Discovery.Resolved[5].Description += " Changed exact contract.";
        var request = PlanningCompactConstruction.ImplementationRequest(state);
        var context = OriginalContext(request);
        var entry = context["retainedEvidence"]!["items"]!.AsArray().SelectMany(row => row!["items"]!.AsArray())
            .Single(item => item!["original"]!.ToString() == next)!;
        Assert.Equal(expected, JsonNode.DeepEquals(evidence[next], context["evidence"]?[next]));
        Assert.Equal(!expected, PlanningModelCalls.OfferedEvidence(request.StructuredOutputSchema!).Contains(entry["evidence"]!.ToString()));
        if (expected) PlanningCompactConstruction.ValidateKnownSelection(state, ["read_" + (count - 1)], request);
        else Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ValidateKnownSelection(state, ["read_" + (count - 1)], request));
        Assert.True(JsonNode.DeepEquals(snapshot, evidence));
        Assert.Equal(["task:previous_8"], state.Construction.InspectedEvidenceWindow);
        Assert.Null(state.Construction.Compact!.CurrentStep);
        Assert.Equal(0, state.ModelCalls);
    }

    [Fact]
    public void KnownKnownOperationsHaveBoundedExactPagesAndRejectStalePages()
    {
        var (state, _) = ReadyKnown();
        for (var index = 0; index < 9; index++)
        { var contract = Contract(); contract.Id = contract.Method = "read_" + index; AddContract(state, contract); }
        var first = PlanningCompactConstruction.ImplementationContext(state)["knownOperations"]!;
        Assert.Equal(4, first["items"]!.AsArray().Count);
        Assert.Equal(new[] { "read_0", "read_1", "read_2", "read_3" }, SelectionOperationIds(state));
        var next = first["next"]!.ToString();
        Assert.Contains(next, Nodes(PlanningCompactConstruction.ImplementationSchema(state)).OfType<JsonValue>().Select(value => value.ToString()));
        PlanningConstruction.LoadEvidence(state, [next]);
        var retained = state.Construction!.Evidence![next]!;
        Assert.Equal(4, retained["items"]!.AsArray().Count);
        Assert.Equal(8, SelectionOperationIds(state).Length);
        Assert.DoesNotContain("read_8", SelectionOperationIds(state));
        var stale = retained["next"]!.ToString();
        state.Discovery.Resolved[8].Description += " Changed exact original contract.";
        var error = Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, [stale]));
        Assert.Contains(error.Diagnostics, diagnostic => diagnostic.Code is "CONSTRUCTION_EVIDENCE_UNKNOWN" or "CONSTRUCTION_EVIDENCE_INVALID");
        Assert.Equal(4, SelectionOperationIds(state).Length);
        Assert.Equal(0, state.ModelCalls);
    }

    [Fact]
    public async Task SelectedOperationPageCarriesItsSmallExactSuccessorIntoTheNextDecision()
    {
        var (state, runtime) = ReadyKnown();
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        state.Request.Options["diagnostic_progress_policy"] = "advisory-v1";
        for (var index = 0; index < 9; index++)
        {
            var contract = Contract();
            contract.Id = contract.Method = "read_" + index;
            AddContract(state, contract);
        }
        var next = PlanningCompactConstruction.ImplementationContext(state)["knownOperations"]!["next"]!.ToString();
        PlanningConstruction.LoadEvidence(state, [next], purpose: PlanningCompactConstruction.ImplementationPurpose);
        state = PlannerFixture.Clone(state);
        var successor = state.Construction!.Evidence![next]!["next"]!.ToString();
        var issued = PlanningCompactConstruction.ImplementationRequest(state);
        var context = OriginalContext(issued);
        Assert.Single(context["evidence"]![successor]!["items"]!.AsArray());
        Assert.False(state.Construction.Evidence.ContainsKey(successor));
        Assert.DoesNotContain(successor, Nodes(issued.StructuredOutputSchema!).OfType<JsonValue>().Select(node => node.ToString()));
        var select = SelectKnown(state, "operation", "read_8");
        Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(select, issued.StructuredOutputSchema!));
        runtime.Respond = (request, _) => Wire(request, select);
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(["read_8"], state.Construction!.Compact!.CurrentStep!.OperationIds);
        Assert.Single(runtime.Calls);
    }

    [Fact]
    public async Task CheckedOriginalOffersItsExactOperationFromALaterDirectoryPage()
    {
        var (state, runtime) = ReadyKnown();
        for (var index = 0; index < 9; index++)
        {
            var contract = Contract();
            contract.Id = contract.Method = "read_" + index;
            state.Catalog!.Capabilities.Add(contract);
        }
        state.Plan!.Root.Tasks.Add(new() { Id = "original", Kind = "operation", Operation = "read_8",
            Objective = Objective, Inputs = [new("target", new() { Kind = "string", Text = "record" })] });
        PlanningConstruction.Rollback(state, "original", "Restore the original reader.");
        var request = PlanningCompactConstruction.ImplementationRequest(state);
        var context = OriginalContext(request);
        Assert.Equal("read_8", context["rebuild"]!["items"]![0]!["checkedPlacement"]!["operations"]![0]!.ToString());
        var descriptors = context["evidence"]!.AsObject().Where(pair => pair.Key.StartsWith("page:operations:", StringComparison.Ordinal))
            .SelectMany(pair => pair.Value!["items"]!.AsArray()).ToArray();
        Assert.Equal("read_8", Assert.Single(descriptors)!["id"]!.ToString());
        Assert.Null(state.Construction!.Evidence);
        Assert.DoesNotContain("read_6", SelectionOperationIds(state));
        var changed = PlannerFixture.Clone(state);
        changed.Catalog!.Capabilities[^1].Description += " Changed contract.";
        Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ValidateKnownSelection(changed, ["read_8"], request));
        var denied = PlannerFixture.Clone(state);
        denied.Catalog!.Policy.DeniedCapabilityIds.Add("read_8");
        Assert.DoesNotContain("read_8", SelectionOperationIds(denied));
        runtime.Respond = (issued, _) => Wire(issued, SelectKnown(state, "operation", "read_8"));
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(["read_8"], state.Construction!.Compact!.CurrentStep!.OperationIds);
        Assert.Equal(1, state.ModelCalls);
        Assert.Null(state.Construction.Candidate);
    }

    [Theory]
    [InlineData("document_publish", false, true)]
    [InlineData("document_publish_all", false, false)]
    [InlineData("document_publish", true, false)]
    public void SelectionOffersThePinnedProducerNamedInTheCurrentBlock(string requested, bool denied, bool offered)
    {
        var (state, _) = ReadyKnown();
        foreach (var name in new[] { "new_presentation", "insert_chart", "insert_picture", "insert_table", "document_publish" })
        {
            var contract = Contract();
            contract.Id = "cap_" + state.Discovery.Resolved.Count;
            contract.Method = name;
            AddContract(state, contract);
        }
        var publisher = state.Discovery.Resolved.Single(capability => capability.Method == "document_publish");
        PlanningCompactConstruction.CurrentBlock(state)!.SuccessCriteria.Add("Publish both preserved versions using " + requested + ".");
        if (denied) state.Catalog!.Policy.DeniedCapabilityIds.Add(publisher.Id);

        var request = PlanningCompactConstruction.ImplementationRequest(state);
        var context = OriginalContext(request);
        Assert.DoesNotContain(context["knownOperations"]!["items"]!.AsArray(), row => row!["id"]!.ToString() == publisher.Id);
        Assert.Equal(offered, SelectionOperationIds(state).Contains(publisher.Id));
        Assert.Equal(offered, Nodes(request.StructuredOutputSchema!).OfType<JsonArray>()
            .Any(array => array.Any(node => node?.ToString() == publisher.Id)));
        if (offered) PlanningCompactConstruction.ValidateKnownSelection(state, [publisher.Id], request);
        Assert.Null(state.Construction!.Evidence);
    }

    [Fact]
    public async Task KnownSelectsAnExactCachedOperationFromItsRetrievedPage()
    {
        var (state, runtime) = ReadyKnown();
        for (var index = 0; index < 9; index++)
        { var contract = Contract(); contract.Id = contract.Method = "read_" + index; AddContract(state, contract); }
        var next = PlanningCompactConstruction.ImplementationContext(state)["knownOperations"]!["next"]!.ToString();
        PlanningConstruction.LoadEvidence(state, [next]);
        var pages = new Pages(); runtime.Capabilities = pages;
        runtime.Respond = (_, _) => new() { Json = SelectKnown(state, "operation", "read_5") };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics); Assert.True(state.Construction!.Compact!.CurrentStep!.DiscoveryComplete);
        Assert.Equal(new[] { "read_5" }, state.Construction!.Compact!.CurrentStep.OperationIds);
        Assert.Equal(1, state.ModelCalls); Assert.Equal(0, state.ReplanAttempts);
        Assert.Empty(state.Construction!.Checkpoints); Assert.Empty(pages.Cursors); Assert.Empty(pages.Resolutions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplacementSelectionCanUseASmallRemainingCachedPageWithoutReadingItAgain(bool previouslySelected)
    {
        var (state, runtime) = ReadyKnown();
        for (var index = 0; index < 5; index++)
        {
            var contract = Contract();
            contract.Id = contract.Method = "read_" + index;
            AddContract(state, contract);
        }
        var page = PlanningCompactConstruction.ImplementationContext(state)["knownOperations"]!["next"]!.ToString();
        if (previouslySelected) PlanningConstruction.LoadEvidence(state, [page]);
        runtime.Respond = (_, _) => new() { Json = SelectKnown(state, "operation", previouslySelected ? "read_4" : "read_0") };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        state.Diagnostics = [new("CONSTRUCTION_RESELECTION", "/step", "This connected work needs an enclosing scope.")];
        PlanningCompactConstruction.Reselect(state, "Change the control and reuse the inspected operation.");
        state = PlannerFixture.Clone(state);

        Assert.Null(state.Construction!.Evidence);
        Assert.Contains("read_4", SelectionOperationIds(state));
        var presented = PlanningCompactConstruction.ImplementationContext(state);
        Assert.Equal("read_4", Assert.Single(presented["evidence"]![page]!["items"]!.AsArray())!["id"]!.ToString());
        var choices = PlanningCompactConstruction.ImplementationSchema(state, presented)["properties"]!["evidenceRequests"]!.ToJsonString();
        Assert.DoesNotContain('"' + page + '"', choices, StringComparison.Ordinal);
        Assert.Null(state.Construction.Evidence);
        var unrelated = PlannerFixture.Clone(state);
        unrelated.Construction!.Compact!.ReplacementScope = "/different";
        Assert.DoesNotContain("read_4", SelectionOperationIds(unrelated));
        var denied = PlannerFixture.Clone(state);
        denied.Catalog!.Policy.DeniedCapabilityIds.Add("read_4");
        Assert.DoesNotContain("read_4", SelectionOperationIds(denied));

        runtime.Respond = (request, _) => Wire(request, SelectKnown(state, "sequence", "read_4"));
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(new[] { "read_4" }, state.Construction!.Compact!.CurrentStep!.OperationIds);
        Assert.Equal(2, state.ModelCalls);
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("step_type")]
    [InlineData("version")]
    [InlineData("content")]
    [InlineData("descriptor")]
    [InlineData("invalid")]
    public void KnownDoesNotOfferUnqualifiedCachedContracts(string reason)
    {
        var (state, _) = ReadyKnown(); var contract = Contract();
        if (reason == "descriptor") state.Discovery.Pages.Add(new("source", null,
            [new(contract.Id, "source", "Read", contract.Description, contract.StepType, contract.EffectKind, contract.Version,
                Operation: TaskOperations.Describe(contract))], null, Query: Objective));
        else AddContract(state, contract);
        if (reason == "denied") state.Catalog!.Policy.DeniedCapabilityIds.Add("read");
        if (reason == "step_type") state.Catalog!.AllowedStepTypes.Clear();
        if (reason is "version" or "content")
        { var conflict = Contract(); if (reason == "version") conflict.Version = "v2"; else conflict.Description += " Changed."; AddContract(state, conflict); }
        if (reason == "invalid")
        {
            contract.Operation = TaskOperations.Describe(contract);
            contract.Operation.Version = "stale_mapping";
            Assert.NotEmpty(TaskOperations.Validate(contract));
        }
        Assert.Empty(SelectionOperationIds(state));
        Assert.Null(PlanningCompactConstruction.ImplementationContext(state)["knownOperations"]);
        Assert.DoesNotContain(Nodes(PlanningCompactConstruction.ImplementationSchema(state)).OfType<JsonObject>(), node =>
            node["properties"]?["kind"]?["enum"] is JsonArray kinds && kinds.Any(kind => kind?.ToString() == "operation"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KnownKnownSelectionPreservesStateWhenMandatoryDraftCannotFit(bool required)
    {
        var (state, runtime) = ReadyKnown(); var contract = Contract();
        contract.InputSchema["properties"]!["large"] = new JsonObject { ["type"] = "string", ["description"] = new string('x', 80_000) };
        if (required) contract.InputSchema["required"]!.AsArray().Add("large");
        AddContract(state, contract); var pages = new Pages(); runtime.Capabilities = pages;
        var baseline = PlanningConstruction.Hash(state.Plan);
        runtime.Respond = (request, _) => new LLMResponse { Json = SelectKnown(state, "operation", "read") };
        state = await Advance(state, runtime);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan)); Assert.Empty(state.Construction!.Checkpoints);
        Assert.Empty(pages.Cursors); Assert.Empty(pages.Resolutions); Assert.Equal(1, state.ModelCalls);
        if (required)
        {
            Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Code == "CONSTRUCTION_CONTRACT_LIMIT");
            Assert.Null(state.Construction!.Compact!.CurrentStep); Assert.Equal(0, state.Construction!.Compact!.NextStep);
            Assert.Empty(state.Construction!.Compact!.PendingCommitments);
            Assert.Contains(state.RequestMeasurements!, measurement => measurement.Phase == PlanningConstruction.DraftPurpose && measurement.Admission == "rejected_before_dispatch");
        }
        else { Assert.Empty(state.Diagnostics); Assert.True(state.Construction!.Compact!.CurrentStep!.DiscoveryComplete); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KnownIssuedKnownSelectionRequiresItsOriginalContractHashOnRecovery(bool changed)
    {
        var (state, runtime) = ReadyKnown(); AddContract(state, Contract());
        var request = PlanningCompactConstruction.Request(state, PlanningCompactConstruction.ImplementationGuidance(state), PlanningCompactConstruction.ImplementationContext(state),
            PlanningCompactConstruction.ImplementationSchema(state), PlanningCompactConstruction.ImplementationPurpose);
        request = PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.ImplementationPurpose, request.Prompt, request.StructuredOutputSchema!.AsObject(), null, null, out var issuedMap);
        var exact = JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest);
        state.PendingCall = new() { Id = request.ClientRequestId!, Purpose = PlanningCompactConstruction.ImplementationPurpose, Request = request, EvidenceAddresses = issuedMap };
        runtime.CaptureIssued(state.PendingCall);
        state.ModelCalls = 1;
        if (changed) state.Discovery.Resolved[0].Description += " Changed after issuance.";
        runtime.Respond = (issued, _) =>
        { Assert.Equal(exact, JsonSerializer.Serialize(issued, PlanningJsonContext.Default.LLMRequest)); return new LLMResponse { Json = SelectKnown(state, "operation", "read") }; };
        state = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Equal(1, state.ModelCalls); Assert.Single(runtime.Calls); Assert.Empty(state.Construction!.Checkpoints);
        if (changed)
        { Assert.Contains(state.Diagnostics, diagnostic => diagnostic.Code == "DISCOVERY_SELECTION_INVALID"); Assert.Null(state.Construction!.Compact!.CurrentStep); }
        else { Assert.Empty(state.Diagnostics); Assert.True(state.Construction!.Compact!.CurrentStep!.DiscoveryComplete); }
    }

    private static string[] SelectionOperationIds(PlanningSession state) =>
        PlanningCompactConstruction.ImplementationDecision(state, PlanningCompactConstruction.ImplementationContext(state))
            .Operations.Select(operation => operation.Id).ToArray();

    private static (PlanningSession, TestRuntime) ReadyKnown()
    {
        var (state, runtime) = Ready(selected: false);

        return (state, runtime);
    }


    [Theory]
    [InlineData("value", false, true)]
    [InlineData("value", true, false)]
    [InlineData("close", false, false)]
    [InlineData("close", true, true)]
    public void KnownSelectionRequiresExplicitClosureOnlyForClose(string kind, bool explicitTarget, bool valid)
    {
        var (state, _) = ReadyKnown();
        var response = SelectKnown(state, kind);
        response["step"]!["closeScopes"] = explicitTarget ? new JsonArray() : null;
        Assert.Equal(valid, PlanningContractValidation.ValidateInstanceFindings(response, PlanningCompactConstruction.ImplementationSchema(state)).Count == 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KnownDeferredCloseSelectsItsExactTargetWithoutReselection(bool closeScope)
    {
        var (state, runtime) = ReadyKnown();
        runtime.Respond = (request, _) =>
        {
            var response = SelectKnown(state, null);
            response["step"]!["closeRequirementIds"] = new JsonArray("req_0");
            return Wire(request, response);
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics); Assert.Null(state.Construction!.Compact!.CurrentStep!.Kind);
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningCompactConstruction.DiscoveryPurpose, purpose);
            var response = Binding("close");
            response["binding"]!["closeScopes"] = closeScope ? new JsonArray("/root") : new JsonArray();
            Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(response, request.StructuredOutputSchema!));
            return Wire(request, response);
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        var step = state.Construction!.Compact!.CurrentStep!;
        Assert.Equal("close", step.Kind); Assert.True(step.DiscoveryComplete);
        Assert.Equal(closeScope ? new[] { "/root" } : [], step.CloseScopes);
        Assert.Equal(2, state.ModelCalls); Assert.Equal(0, state.ReplanAttempts);
        Assert.Empty(state.Construction!.Checkpoints); Assert.Null(state.Construction!.Candidate);
    }

    private static JsonObject SelectKnown(PlanningSession state, string? kind, params string[] operations)
    {
        var response = Select(state, kind);
        response["step"]!["operationIds"] = new JsonArray(operations.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
        response["step"]!["closeScopes"] = kind == "close" ? new JsonArray() : null;
        return response;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InitialSelectionExposesTheExactRootAndShortCallerDeclarationWithoutAnotherRead(bool largeDefault)
    {
        var (state, _) = ReadyKnown();
        state.Plan = null;
        var input = new TaskInput { Name = "subject", Type = new() { Kind = "string" }, Required = !largeDefault,
            Default = largeDefault ? new() { Kind = "string", Text = new string('x', 5000) } : null };
        state.Requirements!.Inputs!.Add(input);
        var context = PlanningCompactConstruction.ImplementationContext(state);
        var schema = PlanningCompactConstruction.ImplementationSchema(state, context);
        var choices = Nodes(schema).OfType<JsonValue>().Select(value => value.ToString()).ToHashSet();
        Assert.Equal(largeDefault, choices.Contains("scope:/root"));
        var row = Assert.Single(context["interfaces"]!.AsArray().OfType<JsonObject>(), item => item["input"]?.ToString() == input.Name);
        var original = PlanningConstruction.Node(input, PlanningJsonContext.Default.TaskInput);
        if (largeDefault) Assert.Equal("input:subject", row["evidence"]!.ToString());
        else Assert.True(JsonNode.DeepEquals(original, row["declaration"]));
        Assert.Equal(largeDefault, choices.Contains("input:subject"));
        var prior = PlannerFixture.Clone(state);
        PlanningConstruction.LoadEvidence(prior, ["scope:/root", "input:subject"]);
        var root = prior.Construction!.Evidence!["scope:/root"]!;
        Assert.True(JsonNode.DeepEquals(original, Assert.Single(root["inputs"]!.AsArray(), entry => entry!["name"]!.ToString() == input.Name)));
        if (largeDefault) Assert.Null(context["scopeContext"]);
        else Assert.True(JsonNode.DeepEquals(context["scopeContext"], root));
        Assert.True(JsonNode.DeepEquals(original, prior.Construction.Evidence["input:subject"]));
    }

    [Fact]
    public void StrictSelectionPackingPreservesRetrievalForDisplacedInitialEvidence()
    {
        var (state, _) = ReadyKnown();
        state.Plan = null;
        state.Request.Options["construction_limits"]!["phasePolicy"]!["navigation"]!["targetInputTokens"] = 512;
        state.Requirements!.Inputs!.Add(new() { Name = "subject", Default = new() { Kind = "string", Text = new string('x', 900) } });
        var request = PlanningCompactConstruction.ImplementationRequest(state);
        var context = OriginalContext(request);
        Assert.Null(context["scopeContext"]);
        var choices = Nodes(request.StructuredOutputSchema!).OfType<JsonValue>().Select(value => value.ToString()).ToHashSet();
        Assert.Contains("scope:/root", choices);
        Assert.Contains("input:subject", choices);
        Assert.Equal("input:subject", Assert.Single(context["interfaces"]!.AsArray())!["evidence"]!.ToString());
    }

    [Theory]
    [InlineData("operation", 1, null, true)]
    [InlineData("operation", 2, null, true)]
    [InlineData("operation", 0, null, false)]
    [InlineData("operation", 3, null, true)]
    [InlineData("operation", 8, null, true)]
    [InlineData("operation", 9, null, false)]
    [InlineData("operation", 1, "worker", true)]
    [InlineData("call", 0, "worker", true)]
    [InlineData("call", 0, "absent", false)]
    [InlineData("call", 0, "unfinished", false)]
    [InlineData("call", 0, null, false)]
    [InlineData("call", 1, "worker", true)]
    [InlineData("sequence", 2, null, true)]
    [InlineData("group", 2, null, true)]
    [InlineData("close", 0, null, true)]
    [InlineData("close", 1, null, false)]
    [InlineData("close", 0, "worker", false)]
    public void FreshDiscoveryBindingSchemaCouplesKindToOperationAndGroupFields(string kind, int operations, string? group, bool valid)
    {
        var (state, _) = Ready();
        state.Plan ??= new();
        state.Plan.Groups.AddRange([new() { Id = "worker" }, new() { Id = "unfinished" }]);
        state.Construction!.OpenScopes.Add("/groups/unfinished/body");
        state.Construction.Compact!.CurrentStep!.CloseRequirementIds = ["req_0"];
        state.Construction.Evidence = new() { ["group:worker"] = PlanningCompactConstruction.GroupInterface(state, "worker") };
        var original = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var schema = PlanningCompactConstruction.DiscoverySchema(state);
        var request = PlanningCompactConstruction.Request(PlanningCompactConstruction.DiscoveryGuidance(state),
            PlanningCompactConstruction.DiscoveryContext(state), schema, PlanningCompactConstruction.DiscoveryPurpose);
        var response = Binding(kind);
        response["binding"]!["operationIds"] = new JsonArray(Enumerable.Range(0, operations)
            .Select(index => (JsonNode?)JsonValue.Create("operation_" + index)).ToArray());
        response["binding"]!["groupId"] = group;
        Assert.Equal(valid, PlanningContractValidation.ValidateInstanceFindings(response, request.StructuredOutputSchema!).Count == 0);
        Assert.Empty(PlanningContractValidation.ValidateSchema(request.StructuredOutputSchema!.AsObject(), strict: true));
        Assert.Empty(TaskKinds(request.StructuredOutputSchema));
        Assert.Null(request.StructuredOutputSchema["$defs"]);
        Assert.Equal(original, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }


    [Fact]
    public void DiscoveryCloseRequiresAnExistingProgressRoute()
    {
        var (state, _) = Ready();
        var compact = state.Construction!.Compact!;

        var original = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var schema = PlanningCompactConstruction.DiscoverySchema(state);
        Assert.NotEmpty(PlanningContractValidation.ValidateInstanceFindings(Binding("close"), schema));
        foreach (var kind in new[] { "value", "transform", "sequence", "conditional", "parallel", "foreach", "group", "choice" })
            Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(Binding(kind), schema));
        Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(Discover(null), schema));
        Assert.Equal(original, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        compact.CurrentStep!.Kind = "close";
        var failure = Assert.Throws<PlanningResponseException>(() => PlanningConstruction.Apply(state,
            new PlanningConstructionExtension { Scope = "/root", RequirementIds = ["req_0"] }));
        Assert.Contains(failure.Diagnostics, d => d.Code == "REPLAN_NO_PROGRESS");
    }

    [Theory]
    [InlineData("requirement")]
    [InlineData("root_export")]
    [InlineData("nested_close")]
    [InlineData("nested_export")]
    [InlineData("complete")]
    public void DiscoveryClosePreservesRequirementExportAndScopeProgress(string progress)
    {
        var (state, _) = Ready();
        var construction = state.Construction!;
        var step = construction.Compact!.CurrentStep!;
        var extension = new PlanningConstructionExtension { CompleteBlock = false, RequirementIds = ["req_0"] };
        if (progress == "requirement") step.CloseRequirementIds = ["req_0"];
        if (progress == "root_export")
        {
            state.Requirements!.Outputs = [new() { Name = "result", Type = new() { Kind = "string" }, Required = true }];
            step.OutputNames = ["result"];
            extension.Outputs = [new("result", new() { Kind = "string", Text = "EXACT" })];
        }
        if (progress.StartsWith("nested", StringComparison.Ordinal))
        {
            state.Plan!.Groups.Add(new() { Id = "worker" });
            step.Scope = extension.Scope = "/groups/worker/body";
            construction.OpenScopes.Add(step.Scope);
            if (progress == "nested_close") extension.CloseScopes = [step.Scope];
            else
            {
                state.Plan.Groups[0].Body.Tasks.Add(new() { Id = "child", Kind = "sequence", Objective = "Produce the nested result", Body = new() });
                construction.OpenScopes.Add("/tasks/child/body");
                extension.Outputs = [new("result", new() { Kind = "string", Text = "EXACT" })];
            }
        }
        if (progress == "complete")
        {
            construction.Requirements[0].Status = "closed";
            extension.CloseScopes = ["/root"]; extension.Complete = true; extension.CompleteBlock = true;
        }
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
        Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(Binding("close"), PlanningCompactConstruction.DiscoverySchema(state)));
        step.Kind = "close"; step.DiscoveryComplete = true;
        var schema = PlanningCompactConstruction.DraftSchema(state);
        var request = PlanningCompactConstruction.Request(PlanningCompactConstruction.DraftGuidance(state),
            PlanningCompactConstruction.Context(state, useCandidate: false), schema, PlanningConstruction.DraftPurpose);
        var response = Draft(state);
        response["extension"] = JsonSerializer.SerializeToNode(extension, PlanningJsonContext.Default.PlanningConstructionExtension);
        Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(Wire(request, response).Json!, request.StructuredOutputSchema!));
        var candidate = PlanningConstruction.Apply(state, extension);
        PlanningCompactConstruction.ValidateExtension(state, candidate);
        Assert.Empty(candidate.TaskIds);
        Assert.False(candidate.BusinessReviewed);
    }

    [Fact]
    public async Task SavedLocalBindingRecoversUnderItsIssuedSchema()
    {
        var (state, runtime) = Ready();
        var schema = PlanningCompactConstruction.DiscoverySchema(state);
        var request = PlanningCompactConstruction.Request(PlanningCompactConstruction.DiscoveryGuidance(state),
            PlanningCompactConstruction.DiscoveryContext(state), schema, PlanningCompactConstruction.DiscoveryPurpose);
        request = PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.DiscoveryPurpose, request.Prompt, request.StructuredOutputSchema!.AsObject(), null, null, out var issuedMap);
        var exact = JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest);
        var baseline = PlanningConstruction.Hash(state.Plan);
        state.PendingCall = new() { Id = request.ClientRequestId!, Purpose = PlanningCompactConstruction.DiscoveryPurpose, Request = request, EvidenceAddresses = issuedMap };
        runtime.CaptureIssued(state.PendingCall);
        state.ModelCalls = 1;
        runtime.Respond = (issued, _) =>
        {
            Assert.Equal(exact, JsonSerializer.Serialize(issued, PlanningJsonContext.Default.LLMRequest));
            return Wire(issued, Binding("value"));
        };
        state = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Equal(exact, JsonSerializer.Serialize(Assert.Single(runtime.Calls), PlanningJsonContext.Default.LLMRequest));
        Assert.Equal("value", state.Construction!.Compact!.CurrentStep!.Kind);
        Assert.True(state.Construction!.Compact!.CurrentStep.DiscoveryComplete);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        Assert.Empty(state.Construction!.Checkpoints);
        Assert.Equal(1, state.ModelCalls); Assert.Equal(0, state.ReplanAttempts);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("extract")]
    [InlineData("interpret")]
    public async Task LocalSelectionDraftsDirectlyWithoutDiscoveryOrAnotherModelCall(string? transformMode)
    {
        var (state, runtime) = Ready(selected: false);
        var kind = transformMode is null ? "value" : "transform";
        var pages = new Pages(); runtime.Capabilities = pages;
        if (transformMode is not null) state.Catalog!.AllowedStepTypes = ["mcp.call", "mapping.dynamic", "llm.call", "template.render"];
        state.Request.MaxModelCalls = 3; // selection, draft, mandatory local review; no discovery reserve for local work.
        runtime.Respond = (request, _) => Wire(request, Select(state, kind));
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.True(state.Construction!.Compact!.CurrentStep!.DiscoveryComplete);
        Assert.Equal(kind, state.Construction!.Compact!.CurrentStep.Kind);
        Assert.Single(runtime.Calls);
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningConstruction.DraftPurpose, purpose);
            Assert.DoesNotContain("operation", TaskKinds(request.StructuredOutputSchema!));
            var response = Draft(state);
            if (transformMode is not null)
            {
                var extension = response["extension"]!.Deserialize(PlanningJsonContext.Default.PlanningConstructionExtension)!;
                extension.Tasks = [new() { Id = "transformed", Kind = "transform", Mode = transformMode, Objective = Objective,
                    Inputs = [new("record", new() { Kind = "string", Text = "EXACT" })],
                    ResultType = new() { Kind = "object", Fields = [new() { Name = "record", Type = new() { Kind = "string" } }] } }];
                response["extension"] = JsonSerializer.SerializeToNode(extension, PlanningJsonContext.Default.PlanningConstructionExtension);
            }
            return Wire(request, response);
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.NotNull(state.Construction!.Candidate);
        Assert.Equal(2, runtime.Calls.Count);
        Assert.Equal(0, state.ReplanAttempts);
        Assert.Empty(pages.Cursors);
    }

    [Theory]
    [InlineData("value")]
    [InlineData("transform")]
    [InlineData("operation")]
    public async Task UnsetImplementationBindsOnlyAfterDiscoveryWithoutAReselectionCharge(string kind)
    {
        var (state, runtime) = Ready(selected: false);
        var pages = new Pages(); runtime.Capabilities = pages;
        runtime.Respond = (request, _) => Wire(request, Select(state, null));
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Null(state.Construction!.Compact!.CurrentStep!.Kind);
        Assert.False(state.Construction!.Compact!.CurrentStep.DiscoveryComplete);
        Assert.Throws<PlanningConflictException>(() => PlanningCompactConstruction.DraftSchema(state));
        AddContract(state, Contract());
        var original = PlanningConstruction.Hash(state.Plan);
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningCompactConstruction.DiscoveryPurpose, purpose);
            Assert.Null(request.StructuredOutputSchema!["$defs"]?["task"]);
            return Wire(request, Binding(kind));
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(kind, state.Construction!.Compact!.CurrentStep!.Kind);
        Assert.True(state.Construction!.Compact!.CurrentStep.DiscoveryComplete);
        Assert.Equal(0, state.ReplanAttempts);
        Assert.Empty(pages.Cursors);
        Assert.Equal(original, PlanningConstruction.Hash(state.Plan));
        Assert.Equal(new[] { kind, "value", "transform" }.Distinct().Order(StringComparer.Ordinal),
            TaskKinds(PlanningCompactConstruction.DraftSchema(state)).Order(StringComparer.Ordinal));
        Assert.Equal(kind == "operation", state.Construction!.Compact!.PendingCommitments["req_0"].Count == 1);
    }

    [Theory]
    [InlineData("requirement:req_0", true)]
    [InlineData("source:request:0:clause:0", true)]
    [InlineData("requirement:unrelated", false)]
    [InlineData("task:future_producer", false)]
    [InlineData("schema:read@stale:/input", false)]
    public void PrerequisiteLinksPreserveOriginalAuthorityAndCannotInventFutureBindings(string address, bool valid)
    {
        var (state, _) = Ready();
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Prerequisites = [new() { Need = "The original authorized record identity.", EvidenceAddresses = [address] }];
        var original = PlanningConstruction.Hash(state.Plan);
        if (valid) PlanningCompactConstruction.ValidateSelection(state, step);
        else Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ValidateSelection(state, step));
        Assert.Equal(original, PlanningConstruction.Hash(state.Plan));
        Assert.Empty(state.Construction!.Checkpoints);
    }

    [Fact]
    public async Task RepeatedExactPrerequisiteCitationsNormalizeOnlyFreshNavigation()
    {
        var (state, runtime) = Ready(selected: false);

        var response = Select(state, "value");
        response["step"]!["prerequisites"] = new JsonArray(new JsonObject
        {
            ["need"] = "Use the original requested record.",
            ["evidenceAddresses"] = new JsonArray("requirement:req_0", "source:request:0:clause:0", "source:request:0:clause:0")
        });
        var original = response.ToJsonString();
        var baseline = PlanningConstruction.Hash(state.Plan);
        runtime.Respond = (request, _) => Wire(request, response);
        state = await Advance(state, runtime);
        Assert.Equal(original, response.ToJsonString());
        Assert.Single(runtime.Calls);
        Assert.Equal(1, state.ModelCalls);
        Assert.Equal(0, state.ReplanAttempts);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        Assert.Empty(state.Construction!.Checkpoints);

        {
            Assert.Empty(state.Diagnostics);
            var accepted = Assert.Single(state.Construction!.Compact!.CurrentStep!.Prerequisites!);
            Assert.Equal(new[] { "requirement:req_0", "source:request:0:clause:0" }, accepted.EvidenceAddresses);
            var recovered = PlannerFixture.Clone(state);
            Assert.Equal(accepted.EvidenceAddresses, Assert.Single(recovered.Construction!.Compact!.CurrentStep!.Prerequisites!).EvidenceAddresses);
            Assert.True(recovered.Construction!.Compact!.CurrentStep.DiscoveryComplete);
        }
    }

    [Theory]
    [InlineData("requirement:req_0", 5)]
    [InlineData("requirement:missing", 2)]
    [InlineData("task:future_producer", 2)]
    [InlineData("schema:read@stale:/input", 2)]
    public void CitationNormalizationPreservesRawBoundsAndOriginalEvidenceChecks(string address, int count)
    {
        var (state, _) = Ready();
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Prerequisites = [new() { Need = "Use the original requested record.", EvidenceAddresses = Enumerable.Repeat(address, count).ToList() }];
        var original = step.Prerequisites[0].EvidenceAddresses.ToArray();
        Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ValidateSelection(state, step));
        Assert.Equal(original, step.Prerequisites[0].EvidenceAddresses);
        Assert.Empty(state.Construction!.Checkpoints);
    }

    [Fact]
    public async Task CallerDeclarationPrerequisitesSurviveSelectionAndBindingWithoutExpandingBusinessCoverage()
    {
        const string declaration = "Accept required numeric caller input sourceValue. ";
        const string work = "Produce the requested result from sourceValue.";
        const string declarationSource = "source:request:0:clause:0";
        var state = new PlanningSession { Request = new() { TenantId = "test", Prompt = declaration + work } };
        PlanningSessionCreation.Capture(state);
        PlanningCompactConstruction.InitializeSources(state);
        var compact = state.Construction!.Compact!;

        compact.Sources[0].Indexed = true;
        foreach (var (text, index) in new[] { declaration, work }.Select((text, index) => (text, index)))
        {
            var source = "request:0:clause:" + index;
            compact.Sources.Add(new() { Id = source, Version = PlanningGraphCompiler.Fingerprint(text), Text = text,
                Kind = "requirement", Inputs = [], Outputs = [], Indexed = true });
            compact.RequirementSources["req_" + index] = [source];
        }
        var input = new TaskInput { Name = "sourceValue", Type = new() { Kind = "number" } };
        state.Requirements = new() { Summary = declaration + work, Inputs = [input], Outputs = [],
            Outcomes = [new("req_0", declaration) { Commitments = [] }, new("req_1", work) { Commitments = [] }] };
        state.Construction!.Requirements = [new() { Id = "req_0", Status = "closed" }, new() { Id = "req_1" }];
        state.Plan = new() { Inputs = [input] }; state.Catalog = new();
        PlanningCompactConstruction.SelectBlock(state, new JsonObject
        {
            ["objective"] = work, ["requirementIds"] = new JsonArray("req_1"),
            ["informationNeeds"] = new JsonArray("Declared sourceValue"), ["expectedResults"] = new JsonArray("The requested result"),
            ["dependencies"] = new JsonArray(), ["successCriteria"] = new JsonArray("Preserve the supplied caller value")
        });
        var baseline = PlanningConstruction.Hash(state.Plan);
        // A bounded original page exposes the earlier declaration beside the
        // current obligation. Selection consumes this navigation page afterward.
        PlanningConstruction.LoadEvidence(state, ["page:requirements:0"]);
        var runtime = new TestRuntime();
        runtime.Respond = (request, _) =>
        {
            var response = Select(state, null);
            response["step"]!["requirementIds"] = new JsonArray("req_1");
            response["step"]!["objective"] = work;
            response["step"]!["inputs"] = new JsonArray(new JsonObject { ["kind"] = "input", ["source"] = "sourceValue" });
            response["step"]!["prerequisites"] = new JsonArray(new JsonObject
                { ["need"] = "Use the declared caller input.", ["evidenceAddresses"] = new JsonArray(runtime.EvidenceId(request, "requirement:req_0"), runtime.EvidenceId(request, declarationSource)) });
            var wire = Wire(request, response);
            Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(wire.Json!, request.StructuredOutputSchema!));
            return wire;
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(["req_1"], state.Construction!.Compact!.CurrentStep!.RequirementIds);
        Assert.Null(state.Construction!.Evidence);
        var originals = PlanningCompactConstruction.ImplementationContext(state)["requirements"]!.AsArray();
        Assert.Equal(new[] { "req_0", "req_1" }, originals.Select(row => row!["id"]!.ToString()));
        Assert.Equal(new[] { declaration, work }, originals.Select(row => row!["original"]!.ToString()));
        Assert.Equal(declaration, state.Construction.Compact!.Sources.Single(source => source.Id == declarationSource[7..]).Text);
        var discovery = PlanningCompactConstruction.DiscoveryContext(state);
        Assert.Equal(new[] { "requirement:req_0", declarationSource }, discovery["step"]!["prerequisites"]![0]!["evidenceAddresses"]!.AsArray().Select(address => address!.ToString()));
        runtime.Respond = (request, _) =>
        {
            foreach (var address in new[] { "requirement:req_0", declarationSource })
                Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(Wire(request, new JsonObject
                    { ["evidenceRequests"] = new JsonArray(runtime.EvidenceId(request, address)) }).Json!, request.StructuredOutputSchema!));
            return Wire(request, Binding("value"));
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        var selected = state.Construction!.Compact!.CurrentStep!;
        Assert.True(selected.DiscoveryComplete);
        Assert.Equal("value", selected.Kind);
        Assert.Equal(["req_1"], selected.RequirementIds);
        Assert.Empty(selected.CloseRequirementIds);
        Assert.Equal("closed", state.Construction!.Requirements[0].Status);
        Assert.Equal(0, state.ReplanAttempts);
        var draft = PlanningConstruction.DraftRequest(state, repair: false);
        foreach (var address in new[] { "requirement:req_0", declarationSource })
            Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(Wire(draft, new JsonObject
                { ["baseHash"] = baseline, ["evidenceRequests"] = new JsonArray(address) }).Json!, draft.StructuredOutputSchema!));
        PlanningConstruction.LoadEvidence(state, [declarationSource],
            followup: current => PlanningConstruction.DraftRequest(current, repair: false), purpose: PlanningConstruction.DraftPurpose);
        Assert.Equal(declaration, state.Construction!.Evidence![declarationSource]!["text"]!.ToString());
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        Assert.Empty(state.Construction!.Checkpoints);
        selected.CloseRequirementIds = ["req_0"];
        Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ValidateSelection(state, selected));
    }

    [Theory]
    [InlineData("description:read@v1:0", "value")]
    [InlineData("description:read@v1:0", "operation")]
    [InlineData("schema:read@v1:/input/properties/target", "value")]
    [InlineData("schema:read@v1:/input/properties/target", "operation")]
    [InlineData("contract:read@v1", "value")]
    [InlineData("contract:read@v1", "operation")]
    public async Task SelectedContractPrerequisitesSurviveBindingWithoutRereadingOrSelectingTheirSchemas(string address, string kind)
    {
        var (state, runtime) = Ready(selected: false);
        AddContract(state, Contract());
        state.Construction!.Compact!.CurrentStep = new() { OperationIds = ["read"] };
        var original = PlanningCompactConstruction.LoadContractEvidence(state, address)!.DeepClone();
        state.Construction!.Evidence = new() { [address] = original.DeepClone(), ["requirement:unrelated"] = new JsonObject() };
        state.Construction!.Compact!.CurrentStep = null;
        runtime.Respond = (request, _) =>
        {
            var response = Select(state, null);
            response["step"]!["prerequisites"] = new JsonArray(new JsonObject
                { ["need"] = "Preserve the inspected original constraint.", ["evidenceAddresses"] = new JsonArray(address) });
            return Wire(request, response);
        };
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(address, Assert.Single(state.Construction!.Evidence!).Key);
        Assert.Empty(state.Construction!.Compact!.CurrentStep!.SchemaPointers);
        runtime.Respond = (request, _) => Wire(request, Binding(kind));
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.True(state.Construction!.Compact!.CurrentStep!.DiscoveryComplete);
        Assert.Empty(state.Construction!.Compact!.CurrentStep.SchemaPointers);
        Assert.True(JsonNode.DeepEquals(original, state.Construction!.Evidence![address]));
        Assert.Equal(2, runtime.Calls.Count);
        Assert.Equal(0, state.ReplanAttempts);
    }

    [Fact]
    public void UnavailableInputsAndOpenReusableGroupsRemainInvalidBeforeBinding()
    {
        var (state, _) = Ready();
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Inputs = [new() { Kind = "output", Source = "future_producer", Port = "record" }];
        Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ValidateSelection(state, step));
        step.Inputs.Clear(); step.Kind = "call"; step.GroupId = "worker";
        state.Plan!.Groups.Add(new() { Id = "worker" });
        state.Construction!.OpenScopes.Add("/groups/worker/body");
        Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ValidateSelection(state, step));
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("missing")]
    [InlineData("stale")]
    public void DiscoveryOffersOriginalDescriptionReadsWhenDisplayedContractEvidenceNeedsThem(string evidence)
    {
        var (state, _) = Ready();
        var capability = Contract();
        AddContract(state, capability);
        var summary = new CapabilitySummary(capability.Id, "source", "read", capability.Description, capability.StepType,
            capability.EffectKind, capability.Version, Operation: TaskOperations.Describe(capability));
        state.Discovery.Pages.Add(new("source", null, [summary], null, Query: "Previously inspected objective"));
        if (evidence != "missing")
        {
            var contract = PlanningCompactConstruction.LoadContractEvidence(state, "contract:read@v1", false)!;
            if (evidence == "stale") contract["hash"] = "older-contract-hash";
            state.Construction!.Evidence = new() { ["contract:read@v1"] = contract };
        }

        var context = PlanningCompactConstruction.DiscoveryContext(state);
        var description = Assert.Single(context["describedOperations"]!["items"]!.AsArray())!;
        Assert.Equal(capability.Description, (string?)description["description"]);
        Assert.True((bool?)description["descriptionComplete"]);
        const string address = "description:read@v1:0";
        Assert.Equal(evidence == "exact" ? null : address, (string?)description["descriptionEvidence"]);
        var offered = PlanningCompactConstruction.DiscoverySchema(state)["properties"]!["evidenceRequests"]!.ToJsonString();
        Assert.Equal(evidence != "exact", offered.Contains(address, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DiscoveryOmitsOnlyTheProvenEmptyOutputPortDirectory(bool hasNamedPort)
    {
        var (state, _) = Ready();
        var capability = Contract();
        if (hasNamedPort) capability.OutputSchema["properties"]!["result"] = new JsonObject { ["type"] = "string" };
        AddContract(state, capability);
        const string address = "contract:read@v1";
        const string ports = "port-page:read@v1:/output:0";
        var original = PlanningCompactConstruction.LoadContractEvidence(state, address, false)!;
        state.Construction!.Evidence = new() { [address] = original.DeepClone() };

        var context = PlanningCompactConstruction.DiscoveryContext(state);
        var presented = context["evidence"]![address]!;
        var evidence = PlanningCompactConstruction.DiscoverySchema(state)["properties"]!["evidenceRequests"]!.ToJsonString();
        Assert.Equal(hasNamedPort ? ports : null, (string?)presented["outputDirectory"]);
        Assert.Equal(hasNamedPort, evidence.Contains(ports, StringComparison.Ordinal));
        Assert.Contains("schema-page:read@v1:/output:0", evidence, StringComparison.Ordinal);
        Assert.Equal(hasNamedPort ? 1 : 0, (int?)presented["outputCount"]);
        Assert.True(JsonNode.DeepEquals(original, state.Construction.Evidence[address]));
        Assert.Equal(hasNamedPort ? 1 : 0, (int?)PlanningCompactConstruction.LoadContractEvidence(state, ports, false)!["total"]);
    }

    [Fact]
    public void APreviouslyResolvedOperationOnTheNextDiscoveryPageUsesItsExactLocalContract()
    {
        var (state, _) = Ready();
        var contracts = Enumerable.Range(0, 5).Select(index =>
        {
            var operation = Contract();
            operation.Id = operation.Method = "read_" + index;
            return operation;
        }).ToList();
        state.Discovery.Pages.Add(new("source", null, contracts.Select(contract => new CapabilitySummary(contract.Id,
            "source", contract.Method!, contract.Description, contract.StepType, contract.EffectKind, contract.Version,
            Operation: TaskOperations.Describe(contract))).ToList(), null, Query: Objective));
        var final = Assert.Single(PlanningCompactConstruction.ContractDescriptorPage(state, 4)["items"]!.AsArray())!;
        var cached = contracts.Single(contract => contract.Id == final["id"]!.ToString());
        AddContract(state, cached);
        PlanningConstruction.LoadEvidence(state, [PlanningCompactConstruction.OperationPageAddress(state, 4)]);
        var context = PlanningCompactConstruction.DiscoveryContext(state);
        var address = "contract:" + cached.Id + "@" + cached.Version;
        var offered = Assert.Single((context["knownOperations"]?["items"] as JsonArray ?? []).OfType<JsonObject>());
        Assert.Equal(address, offered["evidence"]!.ToString());
        Assert.DoesNotContain((context["contractInspection"] as JsonArray ?? []).SelectMany(row => row!["operationIds"]!.AsArray()),
            id => id!.ToString() == cached.Id);
        var original = PlanningCompactConstruction.LoadContractEvidence(state, address, false);
        Assert.Equal(original!["hash"]!.ToString(), offered["hash"]!.ToString());
        Assert.Contains(address, PlanningCompactConstruction.DiscoverySchema(state)["properties"]!["evidenceRequests"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void DiscoveryDistinguishesOperationVersionsUsingTheSameCapabilityId()
    {
        var (state, _) = Ready();
        var retained = Contract();
        AddContract(state, retained);
        var previous = new CapabilitySummary(retained.Id, "source", "read", retained.Description, retained.StepType, retained.EffectKind,
            retained.Version, Operation: TaskOperations.Describe(retained));
        var nextOperation = TaskOperations.Describe(retained);
        nextOperation.Id = "read_next";
        nextOperation.Version = "v2";
        var next = previous with { Version = "v2", Operation = nextOperation };
        state.Discovery.Pages.Add(new("source", null, [previous], "more", Query: Objective));
        state.Discovery.Pages.Add(new("source", "more", [next], null, Query: Objective));

        var context = PlanningCompactConstruction.DiscoveryContext(state);
        Assert.Equal("contract:read@v1", (string?)Assert.Single(context["knownOperations"]!["items"]!.AsArray())!["evidence"]);
        var inspection = Assert.Single(context["contractInspection"]!.AsArray())!;
        Assert.Equal("read_next", (string?)Assert.Single(inspection["operationIds"]!.AsArray()));
    }

    [Theory]
    [InlineData("same", false)]
    [InlineData("notResolved", false)]
    [InlineData("changed", false)]
    [InlineData("same", true)]
    [InlineData("notResolved", true)]
    [InlineData("changed", true)]
    public void DiscoveryReusesTheExactPreviouslyResolvedContractWithoutAProviderInspection(string variant, bool earlierObjective)
    {
        var (state, _) = Ready();
        var capability = Contract();
        var operation = TaskOperations.Describe(capability);
        if (variant == "changed") operation.Description = "Changed producer declaration.";
        var summary = new CapabilitySummary("read", "source", "read", capability.Description, "mcp.call", "read", "v1",
            Operation: operation);
        state.Discovery.Pages.Add(new("source", null, [summary], null, Query: earlierObjective ? "Read an earlier record." : Objective));
        if (variant != "notResolved") AddContract(state, capability);
        var context = PlanningCompactConstruction.DiscoveryContext(state);
        if (earlierObjective && variant != "changed")
            Assert.Contains(context["describedOperations"]!["items"]!.AsArray(), item => item!["id"]!.ToString() == "read");
        var schema = PlanningCompactConstruction.DiscoverySchema(state);
        var checks = (context["contractInspection"] as JsonArray ?? []).OfType<JsonObject>()
            .SelectMany(row => row["operationIds"]!.AsArray()).Select(id => id!.ToString());
        if (variant == "same")
        {
            var cached = Assert.Single(context["knownOperations"]!["items"]!.AsArray())!;
            Assert.Equal("read", (string?)cached["id"]);
            Assert.Equal("contract:read@v1", (string?)cached["evidence"]);
            Assert.Equal((string?)PlanningCompactConstruction.LoadContractEvidence(state, "contract:read@v1", false)!["hash"],
                (string?)cached["hash"]);
            Assert.Contains("contract:read@v1", schema["properties"]!["evidenceRequests"]!.ToJsonString(), StringComparison.Ordinal);
            Assert.DoesNotContain("read", checks);
        }
        else
        {
            Assert.Null(context["knownOperations"]);
            if (earlierObjective && variant == "changed") Assert.DoesNotContain("read", checks);
            else Assert.Contains("read", checks);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task RequiredContractClosureIsAdmittedBeforeBindingAndOptionalGiantBranchesStayOmitted(bool required, bool unresolved)
    {
        var (state, runtime) = Ready();
        var contract = Contract();
        contract.InputSchema["properties"]!["large"] = new JsonObject { ["type"] = "string", ["description"] = new string('x', 80_000) };
        if (required) contract.InputSchema["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("large"));
        var exact = JsonSerializer.Serialize(contract, PlanningJsonContext.Default.PlanningCapability);
        var pages = new Pages(resolved: unresolved ? contract : null); runtime.Capabilities = pages;
        if (unresolved)
            state.Discovery.Pages.Add(new("source", null,
                [new(contract.Id, "source", "Read a record", contract.Description, contract.StepType,
                    contract.EffectKind, contract.Version, Operation: TaskOperations.Describe(contract))], null, Query: Objective));
        else AddContract(state, contract);
        var baseline = PlanningConstruction.Hash(state.Plan);
        runtime.Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningCompactConstruction.DiscoveryPurpose, purpose);
            Assert.Empty(pages.Resolutions);
            if (unresolved)
            {
                Assert.Empty(state.Discovery.Resolved);
                var descriptor = Assert.Single(OriginalContext(request)["descriptors"]!["items"]!.AsArray())!;
                Assert.Equal("read", descriptor["id"]!.ToString());
                Assert.DoesNotContain(Nodes(OriginalContext(request)).OfType<JsonObject>(), node => node.ContainsKey("inputSchema"));
            }
            return Wire(request, Binding("operation"));
        };
        state = await Advance(state, runtime);
        Assert.Equal(unresolved ? 1 : 0, pages.Resolutions.Count);
        Assert.Empty(pages.Cursors); Assert.Single(runtime.Calls);
        Assert.Equal(0, state.ReplanAttempts); Assert.Empty(state.Construction!.Checkpoints);
        Assert.Equal(exact, JsonSerializer.Serialize(state.Discovery.Resolved.Single(), PlanningJsonContext.Default.PlanningCapability));
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        if (required)
        {
            Assert.Equal(PlanningStatus.Stopped, state.Status);
            Assert.Contains(state.Diagnostics, d => d.Code == "CONSTRUCTION_CONTRACT_LIMIT");
            Assert.Null(state.Construction!.Compact!.CurrentStep!.Kind);
            Assert.False(state.Construction!.Compact!.CurrentStep.DiscoveryComplete);
            Assert.Empty(state.Construction!.Compact!.PendingCommitments);
            Assert.Contains(state.RequestMeasurements!, m => m.Phase == PlanningConstruction.DraftPurpose && m.Admission == "rejected_before_dispatch");
        }
        else
        {
            Assert.Empty(state.Diagnostics);
            Assert.True(state.Construction!.Compact!.CurrentStep!.DiscoveryComplete);
            var draft = PlanningConstruction.DraftRequest(state, repair: false);
            var view = Assert.Single(OriginalContext(draft)["operations"]!.AsArray())!;
            Assert.NotNull(view["inputSchema"]!["properties"]!["target"]);
            Assert.Contains("target", view["inputSchema"]!["required"]!.AsArray().Select(value => value!.ToString()));
            Assert.Null(view["inputSchema"]!["properties"]!["large"]);
            Assert.Contains("schema:read@v1:/input/properties/large", view["omittedOptionalInputs"]!.AsArray().Select(n => n!["evidence"]!.ToString()));
        }
    }

    [Fact]
    public async Task SelectedProviderPaginationContinuesAcrossHostCheckpointsWithoutAnotherModelDecision()
    {
        var (state, runtime) = Ready();
        var catalog = new Pages(); runtime.Capabilities = catalog;
        runtime.Respond = (request, _) => Wire(request, Discover(null));
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(new string?[] { null, "1", "2", "3" }, catalog.Cursors);
        Assert.Equal(4, state.Discovery.Pages.Count);
        Assert.Contains(runtime.Checkpoints, saved => saved.Discovery.Pages.Count == 4);
        Assert.All(state.Discovery.Pages, page => Assert.Equal(Objective, page.Query));
        Assert.Null(state.Construction!.Compact!.CurrentStep!.Kind);
        Assert.Empty(state.Construction!.Compact!.CurrentStep.OperationIds);
        runtime.Respond = (_, _) => throw new InvalidOperationException("An exact retained provider cursor needs no model decision.");
        state = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(new string?[] { null, "1", "2", "3", "4", "5" }, catalog.Cursors);
        Assert.Equal(1, state.ModelCalls);
        Assert.Equal(0, state.ReplanAttempts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProviderPaginationTargetPreservesExactContinuationAccordingToCapturedPolicy(bool diagnostic)
    {
        var (state, runtime) = Ready();
        if (diagnostic) state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        var catalog = new Pages(); runtime.Capabilities = catalog;
        runtime.Respond = (request, _) => Wire(request, Discover(null));
        state = await Advance(state, runtime);
        var action = state.Construction!.Compact!.CurrentStep!.PendingDiscovery!;
        var pending = JsonSerializer.Serialize(action.Pending, PlanningJsonContext.Default.ListPlanningDiscoveryRequest);
        // Restore a received action at its documented lifetime bound. The final
        // cursor is still pending and must survive the refusal unchanged.
        action.Visited.AddRange(Enumerable.Range(action.Visited.Count, 1024 - action.Visited.Count).Select(index => "received-page-" + index));
        runtime.Respond = (_, _) => throw new InvalidOperationException("A bounded provider action does not ask the model to bypass its ceiling.");
        state = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Equal(1, state.ModelCalls);
        Assert.Equal(0, state.ReplanAttempts);
        if (diagnostic)
        {
            Assert.Empty(state.Diagnostics);
            Assert.Equal(new string?[] { null, "1", "2", "3", "4", "5" }, catalog.Cursors);
            Assert.Null(state.Construction!.Compact!.CurrentStep!.PendingDiscovery);
            Assert.Contains(PlannerFixture.Clone(state).ThresholdWarnings!, warning => warning.Kind == "provider_pages" && warning.Current == 1025);
        }
        else
        {
            Assert.Contains(state.Diagnostics, finding => finding.Code == "CONSTRUCTION_DISCOVERY_LIMIT");
            Assert.Equal(4, catalog.Cursors.Count);
            Assert.Equal(4, state.Discovery.Pages.Count);
            Assert.Equal(pending, JsonSerializer.Serialize(state.Construction!.Compact!.CurrentStep!.PendingDiscovery!.Pending,
                PlanningJsonContext.Default.ListPlanningDiscoveryRequest));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DiagnosticMetadataBatchRetainsAllSelectedProvidersAndRejectsDuplicateReads(bool diagnostic, bool duplicate)
    {
        var (state, runtime) = Ready();
        if (diagnostic) state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        state.Discovery.Sources = Enumerable.Range(0, 5).Select(index => new CapabilitySource("source_" + index, "Available original records.")).ToList();
        var catalog = new Pages(); runtime.Capabilities = catalog;
        runtime.Respond = (request, _) =>
        {
            var response = Discover(null);
            response["discoveryRequests"] = new JsonArray(state.Discovery.Sources.Select((source, index) => (JsonNode)new JsonObject
            {
                ["sourceId"] = duplicate && index == 4 ? "source_0" : source.Id, ["cursor"] = null,
                ["query"] = null, ["operationIds"] = null
            }).ToArray());
            return Wire(request, response);
        };
        state = await Advance(state, runtime);
        if (!diagnostic || duplicate)
        {
            Assert.Contains(state.Diagnostics, finding => finding.Code is "PLANNING_RESPONSE_INVALID" or "DISCOVERY_BATCH_INVALID");
            Assert.Empty(catalog.Cursors);
            Assert.Null(state.Construction!.Compact!.CurrentStep!.PendingDiscovery);
            return;
        }
        Assert.Empty(state.Diagnostics);
        runtime.Respond = (_, _) => throw new InvalidOperationException("The received complete metadata action requires no additional semantic choice.");
        while (state.Construction!.Compact!.CurrentStep!.PendingDiscovery is not null)
            state = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(30, state.Discovery.Pages.Count);
        Assert.All(state.Discovery.Sources, source => Assert.Equal(6, state.Discovery.Pages.Count(page => page.SourceId == source.Id && page.Query == Objective)));
        Assert.Equal(1, state.ModelCalls); Assert.Single(runtime.Calls); Assert.Equal(0, state.ReplanAttempts);
        Assert.Contains(state.ThresholdWarnings!, warning => warning.Kind == "provider_requests" && warning.Current == 5 && warning.Threshold == 2);
    }

    [Fact]
    public async Task SavedProviderActionReusesCompletedPagesAndItsExactIssuedRequest()
    {
        var (state, runtime) = Ready();
        var request = PlanningCompactConstruction.Request(PlanningCompactConstruction.DiscoveryGuidance(state),
            PlanningCompactConstruction.DiscoveryContext(state), PlanningCompactConstruction.DiscoverySchema(state), PlanningCompactConstruction.DiscoveryPurpose);
        request = PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.DiscoveryPurpose, request.Prompt, request.StructuredOutputSchema!.AsObject(), null, null, out var issuedMap);
        var exact = JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest);
        state.PendingCall = new() { Id = request.ClientRequestId!, Purpose = PlanningCompactConstruction.DiscoveryPurpose, Request = request, EvidenceAddresses = issuedMap };
        runtime.CaptureIssued(state.PendingCall);
        state.ModelCalls++;
        state.Discovery.Pages.Add(new("source", null, [], "1", Query: Objective));
        state.Discovery.Pages.Add(new("source", "1", [], "2", Query: Objective));
        var catalog = new Pages(); runtime.Capabilities = catalog;
        runtime.Respond = (issued, _) =>
        {
            Assert.Equal(exact, JsonSerializer.Serialize(issued, PlanningJsonContext.Default.LLMRequest));
            return Wire(issued, Discover(null));
        };
        state = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(new string?[] { "2", "3", "4", "5" }, catalog.Cursors);
        Assert.Equal(1, state.ModelCalls);
        Assert.Equal(0, state.ReplanAttempts);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(4, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(4, true)]
    public async Task InterruptedMetadataActionResumesItsRemainingPagesWithoutAnotherModelCallOrCharge(int completed, bool correcting)
    {
        var (state, runtime) = Ready();
        var catalog = new Pages(); runtime.Capabilities = catalog;
        if (correcting) state.Diagnostics = [new("DISCOVERY_SCOPE_INVALID", "/discoveryRequests", "Select the original provider action.")];
        runtime.Respond = (request, _) => Wire(request, Discover(null));
        var interrupted = new InterruptedRuntime(runtime, completed);
        await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, interrupted, PlannerFixture.Ct);
        var saved = Assert.IsType<PlanningSession>(interrupted.Saved);
        Assert.NotNull(saved.Construction!.Compact!.CurrentStep!.PendingDiscovery);
        Assert.Equal(completed, saved.Discovery.Pages.Count);
        Assert.Equal(1, saved.ModelCalls);
        Assert.Equal(0, saved.ReplanAttempts);
        runtime.Respond = (_, _) => throw new InvalidOperationException("A received metadata action must resume without asking the model again.");
        var resumed = await Advance(saved, runtime);
        Assert.DoesNotContain(resumed.Diagnostics, d => d.Code is "PLANNING_HOST_FAILURE" or "MODEL_DISPATCH_UNVERIFIABLE");
        if (resumed.Construction!.Compact!.CurrentStep!.PendingDiscovery is not null)
            resumed = await Advance(PlannerFixture.Clone(resumed), runtime);
        Assert.Null(resumed.Construction!.Compact!.CurrentStep!.PendingDiscovery);
        Assert.Equal(new string?[] { null, "1", "2", "3", "4", "5" }, catalog.Cursors);
        Assert.Equal(1, resumed.ModelCalls);
        Assert.Equal(0, resumed.ReplanAttempts);
        Assert.Single(runtime.Calls);
    }

    [Fact]
    public async Task InvalidMetadataResponseChargesItsCorrectionWithoutCreatingAContinuation()
    {
        var (state, runtime) = Ready();
        state.Diagnostics = [new("DISCOVERY_SCOPE_INVALID", "/discoveryRequests", "Select the original provider action.")];
        runtime.Respond = (_, _) =>
        {
            var response = Discover(null);
            response["discoveryRequests"]![0]!["sourceId"] = "unavailable_source";
            return new() { Json = response };
        };
        state = await Advance(state, runtime);
        Assert.Equal(1, state.ReplanAttempts);
        Assert.Equal(1, state.ModelCalls);
        Assert.Null(state.Construction!.Compact!.CurrentStep!.PendingDiscovery);
        Assert.Empty(state.Discovery.Pages);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnavailableOrCyclicProviderPagesStopAndRetainTheirOutcomes(bool cycle)
    {
        var (state, runtime) = Ready();
        var catalog = new Pages(cycle ? "cycle" : "unavailable"); runtime.Capabilities = catalog;
        runtime.Respond = (request, _) => Wire(request, Discover(null));
        state = await Advance(state, runtime);
        Assert.Equal(PlanningStatus.Stopped, state.Status);
        Assert.NotEmpty(state.Discovery.Pages);
        Assert.Contains(state.Diagnostics, d => d.Code == (cycle ? "DISCOVERY_NO_PROGRESS" : "DISCOVERY_INCOMPLETE"));
        Assert.Null(state.Construction!.Compact!.CurrentStep!.Kind);
        var reads = catalog.Cursors.Count;
        var retained = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        state = await Advance(state, runtime);
        Assert.Equal(retained, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        Assert.Equal(reads, catalog.Cursors.Count);
        Assert.Single(runtime.Calls);
    }

    [Fact]
    public async Task OversizedSavedDiscoveryFollowupStopsWithoutRepeatedAdmissionOrDispatch()
    {
        var (state, runtime) = Ready();
        var catalog = new Pages("oversized"); runtime.Capabilities = catalog;
        runtime.Respond = (request, _) => Wire(request, Discover(null));
        state = await Advance(state, runtime);
        Assert.Equal(PlanningStatus.Stopped, state.Status);
        Assert.Contains(state.Diagnostics, d => d.Code == "CONSTRUCTION_DISCOVERY_LIMIT");
        Assert.NotNull(state.Construction!.Compact!.CurrentStep!.PendingDiscovery);
        Assert.Contains(state.RequestMeasurements!, m => m.Phase == PlanningCompactConstruction.DiscoveryPurpose && m.Admission == "rejected_before_dispatch");
        var retained = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        state = await Advance(state, runtime);
        Assert.Equal(retained, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        Assert.Single(catalog.Cursors);
        Assert.Single(runtime.Calls);
    }

    [Fact]
    public void DraftCanCiteTheExactDisplayedGlobalClauseWithoutFetchingItsTextAgain()
    {
        var (state, _) = OriginalPages("draft", 1);
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        var compact = state.Construction!.Compact!;
        const string id = "request:0:clause:global", address = "source:" + id, text = "Preserve the supplier's order and repeated references.";
        compact.Sources.Add(new() { Id = id, Kind = "global", Text = text, Version = PlanningGraphCompiler.Fingerprint(text), Indexed = true });
        compact.GlobalSourceIds.Add(id);
        compact.CurrentStep!.Prerequisites = [new() { Need = "Read the ordered collection.", EvidenceAddresses = [address] }];
        var request = PlanningConstruction.DraftRequest(state, false);
        var context = OriginalContext(request);
        var shown = Assert.Single(context["globalConstraints"]!.AsArray())!;
        Assert.Equal(text, shown["text"]!.ToString());
        var properties = request.StructuredOutputSchema!["properties"]!;
        Assert.Contains(address, properties["reselectStep"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(address, properties["evidenceRequests"]!.ToJsonString(), StringComparison.Ordinal);
        foreach (var field in new[] { "text", "version" })
        {
            var incomplete = context.DeepClone().AsObject();
            incomplete["globalConstraints"]![0]![field] = "different";
            var schema = new JsonObject { ["properties"] = new JsonObject() };
            PlanningCompactConstruction.ConstrainDraftEvidence(state, incomplete, schema);
            Assert.Contains(address, schema["properties"]!["evidenceRequests"]!.ToJsonString(), StringComparison.Ordinal);
        }
        Assert.Equal(address, Assert.Single(Assert.Single(compact.CurrentStep.Prerequisites).EvidenceAddresses));
        Assert.Null(state.Construction.Evidence?[address]);
    }

    [Theory]
    [InlineData("draft", false)]
    [InlineData("draft", true)]
    [InlineData("discovery", false)]
    [InlineData("discovery", true)]
    public async Task SelectedPhasesRetrieveLaterOriginalsWithoutChangingClaims(string phase, bool recover)
    {
        var (state, runtime) = OriginalPages(phase);

        var accepted = PlanningConstruction.Hash(state.Plan);
        var stepBytes = JsonSerializer.Serialize(state.Construction!.Compact!.CurrentStep, PlanningJsonContext.Default.PlanningConstructionStep);
        var claims = state.Construction!.Requirements.Select(item => (item.Id, item.Status)).ToArray();
        var candidate = state.Construction!.Candidate?.Hash;
        var initial = OriginalRequest(state, phase);
        var initialContext = OriginalContext(initial);
        Assert.Equal("page:requirements:0", initialContext["requirementsDirectory"]!.ToString());
        var firstPage = initialContext["nextRequirements"]!.ToString();
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, firstPage, out var preview));
        var secondPage = preview!["next"]!.ToString();
        if (recover)
        {
            // A saved request predates the new navigation; its exact envelope is retained.
            initialContext.Remove("requirementsDirectory"); initialContext.Remove("nextRequirements");
            var schema = initial.StructuredOutputSchema!.DeepClone().AsObject();
            foreach (var node in Nodes(schema).OfType<JsonObject>())
                if (node["enum"] is JsonArray values && values.Any(value => value?.ToString() == "page:requirements:0"))
                {
                    const string earlierSource = "source:request:0:clause:0";
                    if (!values.Any(value => value?.ToString() == earlierSource)) values.Add(earlierSource);
                    foreach (var value in values.Where(value => value?.ToString().StartsWith("page:requirements:", StringComparison.Ordinal) == true).ToArray())
                        values.Remove(value);
                }
            var old = PlanningCompactConstruction.Request(initial.Prompt[..initial.Prompt.LastIndexOf('\n')], initialContext, schema,
                phase == "draft" ? PlanningConstruction.DraftPurpose : PlanningCompactConstruction.DiscoveryPurpose);
            initial = PlanningModelCalls.PrepareRequest(state, phase == "draft" ? PlanningConstruction.DraftPurpose : PlanningCompactConstruction.DiscoveryPurpose,
                old.Prompt, old.StructuredOutputSchema!.AsObject(), null, null, out var issuedMap);
            state.PendingCall = new() { Id = initial.ClientRequestId!, Purpose = initial.StructuredOutputSchema!["title"]!.ToString(), Request = initial, CorrectionAccounting = 0, EvidenceAddresses = issuedMap };
            runtime.CaptureIssued(state.PendingCall);
            if (phase == "draft") state.Construction!.IssuedBaseHash = accepted;

            state.ModelCalls++;
            var exact = JsonSerializer.Serialize(initial, PlanningJsonContext.Default.LLMRequest);
            runtime.Respond = (request, _) =>
            {
                Assert.Equal(exact, JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
                return OriginalEvidence(request, phase, runtime.EvidenceId(request, "source:request:0:clause:0"));
            };
            state = await Advance(PlannerFixture.Clone(state), runtime);
            if (phase == "discovery" && state.Diagnostics.Any(d => d.Code == "CONSTRUCTION_EVIDENCE_LIMIT"))
            { Assert.Equal(accepted, PlanningConstruction.Hash(state.Plan)); Assert.Empty(state.Construction!.Checkpoints); return; }
            Assert.Empty(state.Diagnostics);
            Assert.Equal(1, state.ModelCalls);
        }
        foreach (var address in new[] { firstPage, secondPage, "page:requirements:0" })
        {
            runtime.Respond = (request, _) =>
            {
                var context = OriginalContext(request);
                if (address == secondPage)
                    Assert.Equal(runtime.EvidenceId(request, address), context["evidence"]![runtime.EvidenceId(request, firstPage)]!["next"]!.ToString());
                var response = OriginalEvidence(request, phase, runtime.EvidenceId(request, address));
                Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(response.Json!, request.StructuredOutputSchema!));
                return response;
            };
            state = await Advance(PlannerFixture.Clone(state), runtime);
            if (phase == "discovery" && state.Diagnostics.Any(d => d.Code == "CONSTRUCTION_EVIDENCE_LIMIT"))
            { Assert.Equal(accepted, PlanningConstruction.Hash(state.Plan)); Assert.Empty(state.Construction!.Checkpoints); return; }
            Assert.Empty(state.Diagnostics);
            var page = state.Construction!.Evidence![address]!;
            var items = page["items"]!.AsArray();
            Assert.InRange(items.Count, 1, 8);
            foreach (var item in items)
                Assert.True(JsonNode.DeepEquals(item, PlanningCompactConstruction.RequirementNodes(state, [item!["id"]!.ToString()])[0]));
            Assert.Equal(accepted, PlanningConstruction.Hash(state.Plan));
            Assert.Equal(candidate, state.Construction!.Candidate?.Hash);
            Assert.Equal(stepBytes, JsonSerializer.Serialize(state.Construction!.Compact!.CurrentStep, PlanningJsonContext.Default.PlanningConstructionStep));
            Assert.Equal(claims, state.Construction!.Requirements.Select(item => (item.Id, item.Status)));
            Assert.Empty(state.Construction!.Checkpoints);
            Assert.Null(state.EditablePaths); Assert.Null(state.Construction!.Candidate?.AuthorizedPaths);
            Assert.Equal(0, state.ReplanAttempts); Assert.Equal(0, state.Construction!.DraftCorrections);
        }
        Assert.Equal(recover ? 4 : 3, state.ModelCalls);
        var followup = OriginalRequest(state, phase);
        var displayed = OriginalContext(followup);
        Assert.Equal("page:requirements:0", displayed["requirementsDirectory"]!.ToString());
        Assert.Equal("page:requirements:3", displayed["nextRequirements"]!.ToString());
        var wire = PlanningModelCalls.PrepareRequest(state, phase == "draft" ? PlanningConstruction.DraftPurpose : PlanningCompactConstruction.DiscoveryPurpose,
            followup.Prompt, followup.StructuredOutputSchema!.AsObject());
        Assert.DoesNotContain("page:requirements:", wire.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        var replay = Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, [firstPage]));
        Assert.Contains(replay.Diagnostics, item => item.Code == "REPLAN_NO_PROGRESS");
        var invalid = state.Construction!.Compact!.CurrentStep!;
        invalid.CloseRequirementIds = ["req_10"];
        Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ValidateSelection(state, invalid));
    }


    private static (PlanningSession, TestRuntime) OriginalPages(string phase, int count = 17)
    {
        var (state, runtime) = Ready(); var construction = state.Construction!; var compact = construction.Compact!;
        for (var index = 1; index < count; index++)
        {
            var id = "req_" + index; var original = "Retain exact label " + index + ": " + new string('x', 1500) + ". "; var source = "request:0:clause:" + index;
            state.Requirements!.Outcomes.Add(new(id, original)); construction.Requirements.Add(new() { Id = id });
            compact.Sources.Add(new() { Id = source, Text = original, Version = PlanningGraphCompiler.Fingerprint(original), Kind = "requirement", Inputs = [], Outputs = [], Indexed = true });
            compact.RequirementSources[id] = [source];
        }
        var text = string.Concat(state.Requirements!.Outcomes.Select(item => item.Description));
        state.Request.Prompt = text; state.Requirements.Summary = text;
        compact.Sources[0].Text = text; compact.Sources[0].Version = PlanningGraphCompiler.Fingerprint(text);
        if (phase != "discovery")
        {
            compact.CurrentStep!.Kind = "value"; compact.CurrentStep.DiscoveryComplete = true;

        }
        return (state, runtime);
    }

    private static LLMRequest OriginalRequest(PlanningSession state, string phase) => phase switch
    {
        "draft" => PlanningConstruction.DraftRequest(state, repair: false),
        _ => PlanningCompactConstruction.Request(PlanningCompactConstruction.DiscoveryGuidance(state), PlanningCompactConstruction.DiscoveryContext(state),
            PlanningCompactConstruction.DiscoverySchema(state), PlanningCompactConstruction.DiscoveryPurpose)
    };
    private static JsonObject OriginalContext(LLMRequest request) => JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!.AsObject();
    private static LLMResponse OriginalEvidence(LLMRequest request, string phase, string address) => Wire(request,
        new JsonObject { ["baseHash"] = request.StructuredOutputSchema!["properties"]?["baseHash"]?["enum"]?[0]?.DeepClone(),
            ["evidenceRequests"] = new JsonArray(address) });

    internal static (PlanningSession, TestRuntime) Ready(bool selected = true, string objective = Objective, bool smallContext = false)
    {
        var state = new PlanningSession { Request = new() { TenantId = "test", Prompt = objective,
            Options = new JsonObject { ["automatic_correction"] = true } } };
        if (smallContext) state.Construction = new() { Limits = new() { PhasePolicy = PlanningConstructionPhasePolicy.SmallContext() } };
        PlanningSessionCreation.Capture(state);
        var compact = state.Construction!.Compact!;

        PlanningCompactConstruction.InitializeSources(state);
        compact.Sources[0].Indexed = true;
        compact.Sources.Add(new() { Id = "request:0:clause:0", Version = PlanningGraphCompiler.Fingerprint(objective),
            Text = objective, Kind = "requirement", Inputs = [], Outputs = [], Indexed = true });
        compact.RequirementSources["req_0"] = ["request:0:clause:0"];

        state.Requirements = new() { Summary = objective, Outcomes = [new("req_0", objective) { Commitments = [] }], Inputs = [], Outputs = [] };
        state.Construction!.Requirements = [new() { Id = "req_0" }];
        state.Plan = new(); state.Catalog = new() { AllowedStepTypes = ["mcp.call"] };
        state.Discovery.Sources = [new("source", "Original record-reading capabilities.")];
        PlanningCompactConstruction.SelectBlock(state, new JsonObject
        {
            ["objective"] = objective, ["requirementIds"] = new JsonArray("req_0"),
            ["informationNeeds"] = new JsonArray(), ["expectedResults"] = new JsonArray(objective == Objective ? "The requested exact record" : objective),
            ["dependencies"] = new JsonArray(), ["successCriteria"] = new JsonArray(objective == Objective ? "The original record is retained exactly without external changes" : objective)
        });
        if (selected) compact.CurrentStep = new() { BlockId = compact.CurrentBlockId, Id = "selected", Kind = null, Scope = "/root", Objective = objective,
            RequirementIds = ["req_0"], BaseHash = PlanningConstruction.Hash(state.Plan) };
        return (PlannerFixture.Clone(state), new TestRuntime());
    }

    private static JsonObject Select(PlanningSession state, string? kind) => new()
    {
        ["baseHash"] = PlanningConstruction.Hash(state.Plan), ["evidenceRequests"] = null, ["clarifications"] = null,
        ["step"] = new JsonObject { ["scope"] = "/root", ["kind"] = kind, ["operationIds"] = new JsonArray(), ["inputs"] = new JsonArray(), ["groupId"] = null,
            ["dependencyTaskIds"] = new JsonArray(),
            ["closeRequirementIds"] = new JsonArray(), ["prerequisites"] = null }
    };
    private static JsonObject Binding(string kind) => new()
    {
        ["binding"] = new JsonObject { ["kind"] = kind, ["operationIds"] = kind == "operation" ? new JsonArray("read") : new JsonArray(), ["groupId"] = null, ["closeScopes"] = kind == "close" ? new JsonArray() : null },
        ["discoveryRequests"] = null, ["evidenceRequests"] = null, ["reselectStep"] = null, ["clarifications"] = null
    };
    private static JsonObject Discover(string? cursor) => new()
    {
        ["binding"] = null, ["evidenceRequests"] = null, ["reselectStep"] = null, ["clarifications"] = null,
        ["discoveryRequests"] = new JsonArray(new JsonObject { ["sourceId"] = "source", ["cursor"] = cursor, ["query"] = null, ["operationIds"] = null })
    };
    private static JsonObject Draft(PlanningSession state) => new()
    {
        ["baseHash"] = PlanningConstruction.Hash(state.Plan), ["requirements"] = null, ["commitments"] = null,
        ["extension"] = JsonSerializer.SerializeToNode(new PlanningConstructionExtension { CompleteBlock = false, RequirementIds = ["req_0"], Tasks = [new()
            { Id = "value", Kind = "value", Objective = Objective, Outputs = [new("record", new() { Kind = "string", Text = "EXACT" })] }] }, PlanningJsonContext.Default.PlanningConstructionExtension),
        ["discoveryRequests"] = null, ["clarifications"] = null, ["evidenceRequests"] = null, ["rollbackTask"] = null, ["rollbackReason"] = null, ["reselectStep"] = null
    };
    private static PlanningCapability Contract() => new()
    {
        Id = "read", Version = "v1", Kind = "tool", StepType = "mcp.call", Server = "source", Method = "read", EffectKind = "read",
        Description = "Read the exact authorized record without changes.",
        InputSchema = new() { ["type"] = "object", ["properties"] = new JsonObject { ["target"] = new JsonObject { ["type"] = "string" } },
            ["required"] = new JsonArray("target"), ["additionalProperties"] = false },
        OutputSchema = new() { ["type"] = "object", ["properties"] = new JsonObject(), ["additionalProperties"] = false }
    };
    private static void AddContract(PlanningSession state, PlanningCapability capability) => state.Discovery.Resolved.Add(capability);
    private static string[] TaskKinds(JsonNode schema) => Nodes(schema).OfType<JsonObject>()
        .Where(node => node["properties"] is JsonObject properties && properties.ContainsKey("id") && properties.ContainsKey("objective") && properties.ContainsKey("kind"))
        .SelectMany(node => node["properties"]!["kind"]!["enum"]!.AsArray().Select(value => value!.ToString())).Distinct(StringComparer.Ordinal).ToArray();
    private static IEnumerable<JsonNode> Nodes(JsonNode node)
    {
        yield return node;
        var children = node is JsonObject obj ? obj.Select(pair => pair.Value) : node is JsonArray array ? array : [];
        foreach (var child in children.OfType<JsonNode>())
            foreach (var nested in Nodes(child)) yield return nested;
    }
    private static Task<PlanningSession> Advance(PlanningSession state, TestRuntime runtime) =>
        new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
    private static LLMResponse Wire(LLMRequest request, JsonObject response) => new()
    { Json = PlanningCorpus.Transport(response, request.StructuredOutputSchema!.AsObject(), request.StructuredOutputSchema.AsObject()) };
    private sealed class Pages(string mode = "normal", PlanningCapability? resolved = null) : ICapabilityCatalog
    {
        internal readonly List<string?> Cursors = [];
        internal readonly List<CapabilitySummary> Resolutions = [];
        public Task<IReadOnlyList<CapabilitySource>> ListSourcesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<CapabilitySource>>([]);
        public Task<CapabilityPage> ListAsync(string sourceId, string? cursor, CancellationToken ct, string? query = null, string? producedArtifactKind = null)
        {
            Cursors.Add(cursor);
            if (mode == "oversized")
            {
                var capability = Contract();
                return Task.FromResult(new CapabilityPage(sourceId, cursor,
                    [new(capability.Id, sourceId, new string('x', 80_000), capability.Description, capability.StepType,
                        capability.EffectKind, capability.Version, Operation: TaskOperations.Describe(capability))], null, Query: query));
            }
            var offset = cursor is null ? 0 : int.Parse(cursor, System.Globalization.CultureInfo.InvariantCulture);
            return Task.FromResult(new CapabilityPage(sourceId, cursor, [], mode == "cycle" ? "1" : offset == 5 ? null : (offset + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                mode == "unavailable" ? "Unavailable original provider metadata." : null, query));
        }
        public Task<PlanningCapability> ResolveAsync(CapabilitySummary summary, CancellationToken ct)
        {
            if (resolved is null) throw new InvalidOperationException("No operation is chosen by metadata pagination.");
            Assert.Equal(resolved.Id, summary.Id); Assert.Equal(resolved.Version, summary.Version);
            Resolutions.Add(summary); return Task.FromResult(resolved);
        }
    }

    private sealed class InterruptedRuntime(TestRuntime inner, int completed) : IPlanningRuntime
    {
        internal PlanningSession? Saved;
        public ICapabilityCatalog Capabilities => inner.Capabilities;
        public Task<PlanningCatalog> DiscoverAsync(PlanningRequest request, CancellationToken ct) => inner.DiscoverAsync(request, ct);
        public Task<LLMResponse> CallAsync(LLMRequest request, string purpose, CancellationToken ct) => inner.CallAsync(request, purpose, ct);
        public Task<IReadOnlyList<PlanningDiagnostic>> ValidateAsync(PlanningArtifactValidationRequest request, CancellationToken ct) => inner.ValidateAsync(request, ct);
        public Task<IReadOnlyList<PlanningDiagnostic>> ValidateCatalogAsync(PlanningCatalog catalog, CancellationToken ct) => inner.ValidateCatalogAsync(catalog, ct);
        public Task CheckpointAsync(PlanningSession session, CancellationToken ct)
        {
            if (Saved is null && session.Construction?.Compact?.CurrentStep?.PendingDiscovery is not null && session.Discovery.Pages.Count == completed)
            {
                Saved = PlannerFixture.Clone(session);
                throw new IOException("Injected interruption after the exact metadata action checkpoint.");
            }
            return inner.CheckpointAsync(session, ct);
        }
    }
}
