using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed partial class CompactDeferredBindingTests
{
    [Fact]
    public async Task ExplicitReturnUsesTheSelectedAcceptedPortWithoutRepeatingAnInvocation()
    {
        var (state, runtime) = Ready(false, "Read the authorized record once. Return its current label as display.", true);
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        var output = new TaskInput { Name = "display", Type = new() { Kind = "string" }, Required = true };
        state.Requirements!.Outputs = [output];
        state.Construction!.Compact!.Sources.Single(s => s.Kind == "requirement").Outputs = [output];
        var contract = Contract();
        contract.OutputSchema = JsonNode.Parse("""
            {"type":"object","properties":{"historic":{"type":"string"},"current":{"type":"string"},
            "count":{"type":"integer"}},"required":["historic","current","count"],"additionalProperties":false}
            """)!.AsObject();
        AddContract(state, contract);
        state.Catalog!.Capabilities.Add(contract);
        var baseline = PlanningConstruction.Hash(state.Plan);
        state.Plan!.Root.Tasks.Add(new() { Id = "observation", Kind = "operation", Operation = "read",
            Objective = "Read the record.", Inputs = [new("target", new() { Kind = "string", Text = "authorized" })] });
        state.Construction.Checkpoints.Add(new() { Sequence = 1, TaskIds = ["observation"], BaseHash = baseline,
            PlanHash = PlanningConstruction.Hash(state.Plan), RequirementIds = ["req_0"],
            Step = new() { Id = "previous", Scope = "/root", BlockId = state.Construction.Compact.CurrentBlockId,
                Kind = "operation", OperationIds = ["read"], RequirementIds = ["req_0"] } });
        state.Construction.Requirements.Single().Checkpoints.Add(1);
        state = PlannerFixture.Clone(state);
        var request = PlanningCompactConstruction.OfferContribution(state, null, PlanningCompactConstruction.ImplementationPurpose);
        var page = OriginalContext(request);
        Assert.Equal("display", page["returnToCaller"]?.ToString());
        Assert.Equal(1, page["readFlow"]!["invocations"]!.GetValue<int>());
        var action = new JsonObject { ["kind"] = "contribute", ["returnValue"] = new JsonObject
            { ["kind"] = "output", ["source"] = "observation", ["port"] = "current" } };
        var response = new JsonObject { ["step"] = action };
        var schema = request.StructuredOutputSchema!;
        foreach (var port in new[] { "current", "historic", "count", "invented" })
        {
            action["returnValue"]!["port"] = port;
            Assert.Equal(port is "current" or "historic", PlanningContractValidation.ValidateInstance(response, schema).Count == 0);
        }
        action["returnValue"]!["port"] = "current";
        var changed = PlannerFixture.Clone(state);
        changed.Catalog!.AllowedStepTypes.Clear();
        Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ReadContribution(changed, request, action));
        var drifted = PlannerFixture.Clone(state);
        drifted.Catalog!.Capabilities.Single().Description += " This record changed.";
        drifted.Discovery.Resolved.Single().Description = drifted.Catalog.Capabilities.Single().Description;
        Assert.Throws<PlanningConflictException>(() => PlanningCompactConstruction.ReadContribution(drifted, request, action));
        var altered = page.DeepClone().AsObject();
        altered["readFlow"]!["invocations"] = 2;
        var issued = new LLMRequest { Prompt = "Review\n" + altered.ToJsonString() };
        Assert.Throws<PlanningConflictException>(() => PlanningCompactConstruction.ReadContribution(state, issued, action));
        // Historical issued views kept the operation objective and had no link index.
        altered.Remove("readFlow");
        altered["accepted"]!["root"]!["tasks"]![0]!["objective"] = "Read the record.";
        issued.Prompt = "Review\n" + altered.ToJsonString();
        Assert.Equal("current", Assert.Single(PlanningCompactConstruction.ReadContribution(PlannerFixture.Clone(state), issued, action)
            .Proposal.Extension!.Outputs).Value.Port);
        var forged = action.DeepClone();
        forged["returnValue"]!["source"] = "elsewhere";
        Assert.Throws<PlanningConflictException>(() => PlanningCompactConstruction.ReadContribution(state, request, forged));
        Assert.Null(changed.Construction!.Candidate);
        var defer = PlannerFixture.Clone(state);
        runtime.Respond = (issued, _) => Wire(issued, new() { ["step"] = new JsonObject
            { ["kind"] = "navigate", ["need"] = "other_action" } });
        defer = await Advance(defer, runtime);
        Assert.Empty(defer.Diagnostics);
        Assert.Null(defer.Construction!.Candidate);
        Assert.Empty(defer.Plan!.Root.Outputs);
        var menu = PlanningCompactConstruction.OfferContribution(defer, null, PlanningCompactConstruction.ImplementationPurpose);
        Assert.Null(OriginalContext(menu)["returnToCaller"]);
        runtime.Respond = (issued, phase) => phase == PlanningConstruction.GlobalPurpose
            ? Wire(issued, BusinessReviewProtocolTests.Report("ok")) : Wire(issued, response);
        for (var i = 0; i < 6 && state.Status != PlanningStatus.FinalReview; i++)
            state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(PlanningStatus.FinalReview, state.Status);
        Assert.Single(state.Plan!.Root.Tasks);
        var binding = Assert.Single(state.Plan.Root.Outputs);
        Assert.Equal("display", binding.Name);
        Assert.Equal("observation", binding.Value.Source);
        Assert.Equal("current", binding.Value.Port);
        PlanningArtifactApproval.Verify(state);
    }

    [Fact]
    public void ReadLinksFollowActualExpressionsAndExportsEvenWhenTypesAndObjectivesAgree()
    {
        var source = new TaskValue { Kind = "output", Source = "current", Port = "label" };
        var plan = new TaskPlan();
        plan.Root.Tasks.Add(new() { Id = "past", Operation = "history", Objective = "Return the current label" });
        plan.Root.Tasks.Add(new() { Id = "current", Operation = "lookup", Objective = "Return the current label" });
        plan.Root.Tasks.Add(new() { Id = "route", Operation = "route", DependsOn = ["past"],
            Inputs = [new("path", new() { Kind = "string_operation", Text = "concat",
                Items = [new() { Kind = "string", Text = "past" }, source] })] });
        plan.Root.Outputs = [new("destination", new() { Kind = "output", Source = "route", Port = "label" })];
        var first = PlanningBusinessProjection.ReadFlow(plan);
        Assert.Equal("current", Assert.Single(first["argumentLinks"]!.AsArray())!["source"]!.ToString());
        Assert.Equal("route", Assert.Single(first["returnLinks"]!.AsArray())!["source"]!.ToString());
        source.Source = "past";
        plan.Root.Outputs[0].Value.Source = "current";
        var changed = PlanningBusinessProjection.ReadFlow(plan);
        Assert.Equal("past", Assert.Single(changed["argumentLinks"]!.AsArray())!["source"]!.ToString());
        Assert.Equal("current", Assert.Single(changed["returnLinks"]!.AsArray())!["source"]!.ToString());
        plan.Root.Tasks.Add(new() { Id = "repeat", Operation = "route", Inputs = [new("path", source)] });
        var repeated = PlanningBusinessProjection.ReadFlow(plan);
        Assert.Equal(4, repeated["invocations"]!.GetValue<int>());
        Assert.Equal(["route", "repeat"], repeated["argumentLinks"]!.AsArray().Select(link => link!["consumer"]!.ToString()));
        plan.Root.Tasks[2].Inputs[0].Value.Items.RemoveAt(1);
        Assert.Equal("repeat", Assert.Single(PlanningBusinessProjection.ReadFlow(plan)["argumentLinks"]!.AsArray())!["consumer"]!.ToString());
        Assert.Equal("current", Assert.Single(first["argumentLinks"]!.AsArray())!["source"]!.ToString());
    }

    [Fact]
    public void VisibleReviewLinksPreserveRepeatedUsesAcrossNestedScopesAndOrder()
    {
        var port = new TaskValue { Kind = "output", Source = "earlier", Port = "data" };
        var join = new TaskValue { Kind = "string_operation", Text = "concat",
            Items = [port, new() { Kind = "string", Text = "-" }, port] };
        var plan = new TaskPlan { Root = new() { Tasks = [new() { Id = "earlier", Operation = "lookup" },
            new() { Id = "choice", Kind = "conditional", Body = new() { Tasks = [
                new() { Id = "later", Operation = "consume", Inputs = [new("key", join)] }] } }] } };
        var flow = PlanningBusinessProjection.ReadFlow(plan, true, [plan.Root.Tasks[1].Body!.Tasks[0]]);
        Assert.Equal(1, flow["invocations"]!.GetValue<int>());
        Assert.Equal([1, 3], flow["argumentLinks"]!.AsArray().Select(x => x!["operand"]!.GetValue<int>()));
        Assert.All(flow["argumentLinks"]!.AsArray(), link => Assert.Equal("earlier", link!["source"]!.ToString()));
        Assert.Empty(flow["returnLinks"]!.AsArray());
    }

    [Fact]
    public async Task DirectRootCleanupKeepsTheBlockOpenForOtherInspectedOperations()
    {
        var (state, runtime) = Ready(false);
        var cleanup = Contract();
        cleanup.Id = cleanup.Method = "release";
        AddContract(state, Contract());
        AddContract(state, cleanup);
        var block = state.Construction!.Compact!.CurrentBlockId;
        runtime.Respond = (request, _) =>
        {
            var extension = new PlanningConstructionExtension
            {
                RequirementIds = ["req_0"], CompleteBlock = false,
                Always = [new() { Id = "release_record", Kind = "operation", Operation = cleanup.Id, Objective = Objective,
                    Inputs = [new("target", new() { Kind = "string", Text = "authorized" })] }]
            };
            var wire = Wire(request, new JsonObject { ["baseHash"] = PlanningConstruction.Hash(state.Plan),
                ["step"] = new JsonObject { ["kind"] = "contribute", ["closeRequirementIds"] = new JsonArray(),
                    ["extension"] = PlanningConstruction.Node(extension, PlanningJsonContext.Default.PlanningConstructionExtension) } });
            var schema = request.StructuredOutputSchema!;
            var body = wire.Json!["step"]!["extension"]!;
            body["continueInScope"] = "/root";
            Assert.NotEmpty(PlanningContractValidation.ValidateInstance(wire.Json, schema));
            body["continueInScope"] = "/tasks/next/body";
            Assert.Empty(PlanningContractValidation.ValidateInstance(wire.Json, schema));
            body["continueInScope"] = null;
            Assert.Empty(PlanningContractValidation.ValidateInstance(wire.Json, schema));
            return wire;
        };

        state = PlannerFixture.Clone(await Advance(state, runtime));
        Assert.Empty(state.Diagnostics);
        Assert.NotNull(state.Construction!.Candidate);
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal("release", Assert.Single(state.Plan!.Root.Always).Operation);
        Assert.Equal(block, state.Construction!.Compact!.CurrentBlockId);
        Assert.Null(state.Construction.Compact.CurrentStep);
        var next = PlanningCompactConstruction.OfferContribution(state, () => PlanningCompactConstruction.ImplementationRequest(state),
            PlanningCompactConstruction.ImplementationPurpose);
        Assert.Contains(OriginalContext(next)["operations"]!.AsArray(), operation => operation!["id"]!.ToString() == "read");
        Assert.Single(runtime.Calls);
    }

    [Theory]
    [InlineData("pending", false)]
    [InlineData("drifted", false)]
    [InlineData("restored", true)]
    public void DirectContributionResumesWhenAllRetainedWorkIsPresentAndValid(string scenario, bool offered)
    {
        var (state, _) = Ready(false);
        AddContract(state, Contract());
        state.Plan!.Root.Tasks.Add(new() { Id = "prior", Kind = "operation", Operation = "read", Objective = Objective,
            Inputs = [new("target", new() { Kind = "string", Text = "one" })] });
        var saved = PlanningConstruction.Clone(state.Plan);
        PlanningConstruction.Rollback(state, "prior", "Rebuild the producer.");
        if (scenario != "pending") state.Plan = saved;
        if (scenario == "drifted") state.Plan.Root.Tasks.Single().Inputs[0].Value.Text = "another";
        var before = PlanningConstruction.Hash(state.Plan);
        var trace = new PlanningCompactConstruction.ContributionTrace();
        var staged = new LLMRequest();
        var request = PlanningCompactConstruction.OfferContribution(state, () => staged,
            PlanningCompactConstruction.ImplementationPurpose, trace);
        if (offered) Assert.Contains("contribute", request.StructuredOutputSchema!.ToJsonString());
        else
        {
            Assert.Same(staged, request);
            Assert.Equal("reconstruction", trace.Reason);
        }
        Assert.Equal(before, PlanningConstruction.Hash(state.Plan));
        Assert.Single(state.Construction!.RebuildTasks);
        Assert.Null(state.Construction.Compact!.CurrentStep);
    }

    [Fact]
    public async Task DirectedContributionPacksInspectedContractAndNestedWorkBeforeLargeCatalog()
    {
        var (state, runtime) = Ready(true);
        var contract = Contract();
        AddContract(state, contract);
        state.Catalog!.AllowedStepTypes.AddRange(["set", "switch", "workflow.call"]);
        for (var index = 0; index < 40; index++)
        {
            var unrelated = Contract();
            unrelated.Id = unrelated.Method = "elsewhere_" + index;
            unrelated.OutputSchema!["description"] = new string('z', 3000);
            AddContract(state, unrelated);
        }
        state.Plan!.Inputs = [new() { Name = "enabled", Type = new() { Kind = "boolean" }, Required = true },
            new() { Name = "authorized", Type = new() { Kind = "boolean" }, Required = true }];
        state.Requirements!.Inputs = state.Plan.Inputs;
        var evidence = state.Construction!.Evidence = new JsonObject();
        evidence["contract:read@v1"] = PlanningCompactConstruction.LoadContractEvidence(state, "contract:read@v1", false);
        state.Construction.Compact!.CurrentStep = null;
        var before = PlanningConstruction.Hash(state.Plan);
        var trace = new PlanningCompactConstruction.ContributionTrace();
        var primary = PlanningCompactConstruction.OfferContribution(state, () => throw new InvalidOperationException("Unexpected navigation."),
            PlanningCompactConstruction.ImplementationPurpose, trace);
        Assert.Equal(1, trace.Contracts);
        Assert.InRange(trace.MinimumTokens, 1, 16_000);
        Assert.DoesNotContain("elsewhere_", primary.Prompt, StringComparison.Ordinal);
        Assert.Equal(before, PlanningConstruction.Hash(state.Plan));
        Assert.Null(state.Construction.Compact!.CurrentStep);
        runtime.Respond = (request, _) =>
        {
            Assert.Empty(PlanningContractValidation.ValidateSchema(request.StructuredOutputSchema!.AsObject(), strict: true));
            var extension = new PlanningConstructionExtension
            {
                RequirementIds = ["req_0"], CompleteBlock = false,
                Tasks = [new() { Id = "enabled_check", Kind = "conditional", Objective = "Check access.",
                    Condition = new() { Kind = "input", Source = "enabled" }, Otherwise = new(),
                    Body = new() { Tasks = [new() { Id = "authorized_check", Kind = "conditional", Objective = Objective,
                        Condition = new() { Kind = "input", Source = "authorized" }, Otherwise = new(),
                        Body = new() { Tasks = [Read("first"), Read("second"), Read("last", "first", "second")] } }] } }]
            };
            return Wire(request, new() { ["baseHash"] = before, ["step"] = new JsonObject { ["kind"] = "contribute",
                ["closeRequirementIds"] = new JsonArray(),
                ["extension"] = PlanningConstruction.Node(extension, PlanningJsonContext.Default.PlanningConstructionExtension) } });
        };
        var accepted = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(accepted.Diagnostics);
        Assert.Single(runtime.Calls);
        var tasks = accepted.Construction!.Candidate!.Plan.Root.Tasks.Single().Body!.Tasks.Single().Body!.Tasks;
        Assert.Equal(["first", "second"], tasks.Last().DependsOn);
        Assert.False(accepted.Construction.Candidate.BusinessReviewed);
        Assert.Equal(before, PlanningConstruction.Hash(accepted.Plan));

        static PlanTask Read(string id, params string[] dependencies) => new()
        {
            Id = id, Kind = "operation", Operation = "read", Objective = Objective, DependsOn = [.. dependencies],
            Inputs = [new("target", new() { Kind = "string", Text = id })]
        };
    }

    [Fact]
    public async Task DirectedNavigationSurvivesRecoveryWithoutSelectingAnything()
    {
        var (state, runtime) = Ready(true);
        AddContract(state, Contract());
        for (var i = 0; i < 10; i++)
        {
            var other = Contract();
            other.Id = other.Method = "other_" + i;
            AddContract(state, other);
        }
        state.Construction!.Evidence = new() { ["contract:read@v1"] =
            PlanningCompactConstruction.LoadContractEvidence(state, "contract:read@v1", false) };
        state.Construction.Compact!.CurrentStep = null;
        var before = PlanningConstruction.Hash(state.Plan);
        runtime.Respond = (request, _) => Wire(request, new() { ["baseHash"] = before,
            ["step"] = new JsonObject { ["kind"] = "navigate", ["need"] = "producer" } });
        state = PlannerFixture.Clone(await Advance(state, runtime));
        Assert.Single(runtime.Calls);
        Assert.Empty(state.Diagnostics);
        Assert.Null(state.Construction!.Candidate);
        Assert.Null(state.Construction.Compact!.CurrentStep);
        Assert.Equal(before, PlanningConstruction.Hash(state.Plan));
        var trace = new PlanningCompactConstruction.ContributionTrace();
        var request = PlanningCompactConstruction.OfferContribution(state, () => PlanningCompactConstruction.ImplementationRequest(state),
            PlanningCompactConstruction.ImplementationPurpose, trace);
        Assert.Equal("requested_navigation", trace.Reason);
        Assert.Null(OriginalContext(request)["contributionScope"]);
        Assert.NotNull(request.StructuredOutputSchema!["properties"]?["step"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RequestedNavigationSurvivesPagingAndDescriptionsButEndsAtANewDecision(bool discovery)
    {
        var (state, _) = Ready();
        var contract = Contract();
        AddContract(state, contract);
        if (discovery)
            state.Discovery.Pages.Add(new("source", null, [new(contract.Id, "source", contract.Method!, contract.Description,
                contract.StepType, contract.EffectKind, contract.Version, Operation: TaskOperations.Describe(contract))], null, Query: Objective));
        var purpose = discovery ? PlanningCompactConstruction.DiscoveryPurpose : PlanningCompactConstruction.ImplementationPurpose;
        var originals = state.Construction!.Evidence = new JsonObject();
        for (var index = 0; index < 12; index++)
            originals["task:prior_" + index] = new JsonObject { ["id"] = "prior_" + index };
        originals["contract:read@v1"] = PlanningCompactConstruction.LoadContractEvidence(state, "contract:read@v1", false);
        if (!discovery) state.Construction.Compact!.CurrentStep = null;
        var initial = PlanningConstruction.Hash(state.Plan);
        LLMRequest Menu() => discovery ? PlanningCompactConstruction.DiscoveryRequest(state) : PlanningCompactConstruction.ImplementationRequest(state);
        LLMRequest Offer() => PlanningCompactConstruction.OfferContribution(state, Menu, purpose);
        Assert.NotNull(OriginalContext(Offer())["contributionScope"]);
        PlanningProgress.AssessAttempt(state, purpose, new JsonObject
        {
            [discovery ? "binding" : "step"] = new JsonObject { ["kind"] = "navigate", ["need"] = "contract" }
        }, "navigate");
        for (var index = 0; index < 3; index++)
        {
            var page = OriginalContext(Offer());
            Assert.Null(page["contributionScope"]);
            var address = page["retainedEvidence"]!["items"]![0]!["items"]![index]!["evidence"]!.ToString();
            PlanningProgress.AssessAttempt(state, purpose, new JsonObject { ["evidenceRequests"] = new JsonArray(address) }, "read-" + index);
            PlanningConstruction.LoadEvidence(state, [address], purpose: purpose);
            state = PlannerFixture.Clone(state);
            Assert.Null(OriginalContext(Offer())["contributionScope"]);
            Assert.Equal(initial, PlanningConstruction.Hash(state.Plan));
            Assert.Null(state.Construction!.Candidate);
        }
        // A directory read may follow a history read without changing any
        // useful evidence. The next offer must still be the requested menu.
        PlanningProgress.AssessAttempt(state, purpose, new JsonObject
        {
            ["evidenceRequests"] = new JsonArray("page:operations:" + PlanningGraphCompiler.Fingerprint("catalog") + ":8")
        }, "read-operations");
        state = PlannerFixture.Clone(state);
        Assert.Null(OriginalContext(Offer())["contributionScope"]);
        // A newly retrieved original changes the evidence fingerprint but
        // grants no new contract and does not undo the navigation decision.
        var original = discovery ? "description:read@v1:0" : "requirement:req_0";
        var before = PlanningProgress.Fingerprint(state);
        var basis = PlanningCompactConstruction.DecisionBasis(state);
        PlanningProgress.AssessAttempt(state, purpose, new JsonObject { ["evidenceRequests"] = new JsonArray(original) }, "original");
        PlanningConstruction.LoadEvidence(state, [original], purpose: purpose);
        state = PlannerFixture.Clone(state);
        Assert.NotEqual(before, PlanningProgress.Fingerprint(state));
        Assert.Equal(basis, PlanningCompactConstruction.DecisionBasis(state));
        Assert.Null(OriginalContext(Offer())["contributionScope"]);
        PlanningProgress.AssessAttempt(state, purpose, new JsonObject { ["evidenceRequests"] = new JsonArray("page:sources:0") }, "sources");
        Assert.Null(OriginalContext(Offer())["contributionScope"]);
        state.Catalog!.AllowedStepTypes.Add("value");
        Assert.NotNull(OriginalContext(Offer())["contributionScope"]);
    }

    [Fact]
    public void BulkInspectionRanksRelevantContractsAheadOfOpaqueIdsWithoutSelectingThem()
    {
        var (state, _) = Ready();
        var evidence = state.Construction!.Evidence = new JsonObject();
        var descriptors = new List<CapabilitySummary>();
        for (var index = 0; index < 8; index++)
        {
            var operation = Contract();
            operation.Id = "opaque_" + index;
            operation.Method = index == 7 ? "produceExactRecord" : "other_" + index;
            if (index != 7) operation.Description = "List unrelated folders.";
            AddContract(state, operation);
            descriptors.Add(new(operation.Id, "source", operation.Method, operation.Description, operation.StepType,
                operation.EffectKind, operation.Version, Operation: TaskOperations.Describe(operation)));
        }
        state.Discovery.Pages.Add(new("source", null, descriptors, null, Query: Objective));
        foreach (var descriptor in descriptors)
        {
            var key = "contract:" + descriptor.Id + "@v1";
            evidence[key] = PlanningCompactConstruction.LoadContractEvidence(state, key, false);
        }
        var original = PlanningConstruction.Hash(state.Plan);
        string[] Offer(PlanningSession session)
        {
            var request = PlanningCompactConstruction.OfferContribution(session,
                () => PlanningCompactConstruction.DiscoveryRequest(session), PlanningCompactConstruction.DiscoveryPurpose);
            return OriginalContext(request)["operations"]!.AsArray().Select(row => row!["id"]!.ToString()).ToArray();
        }
        var offered = Offer(state);
        Assert.Equal("opaque_7", offered[0]);
        Assert.InRange(offered.Length, 1, 4);
        Assert.Equal(offered, Offer(PlannerFixture.Clone(state)));
        var page = state.Discovery.Pages.Single();
        state.Discovery.Pages[0] = page with { Query = "exact record" };
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        var menu = PlanningCompactConstruction.DiscoveryRequest(state);
        Assert.Equal(["opaque_7"], PlanningCompactConstruction.ResolveDiscoveryNames(state, menu.Prompt, ["produceExactRecord"]));
        Assert.Empty(state.Construction.Compact!.CurrentStep!.OperationIds);
        Assert.Equal(original, PlanningConstruction.Hash(state.Plan));
        state.Catalog!.Policy.DeniedCapabilityIds.Add("opaque_7");
        Assert.Throws<PlanningConflictException>(() => PlanningCompactConstruction.ResolveDiscoveryNames(state, menu.Prompt, ["produceExactRecord"]));
        state.Discovery.Pages[0] = page;
        Assert.DoesNotContain("opaque_7", Offer(state));
    }

    [Fact]
    public void DirectedDraftPreparesExactReferencesWithoutRecordingModelReads()
    {
        var (state, _) = Ready();
        var operation = Contract();
        AddContract(state, operation);
        state.Plan!.Root.Tasks.Add(new() { Id = "producer", Kind = "operation", Operation = operation.Id, Objective = Objective,
            Inputs = [new("target", new() { Kind = "string", Text = "prior" })] });
        var step = state.Construction!.Compact!.CurrentStep!;
        step.DependencyTaskIds = ["producer"];
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
        step.Kind = "operation";
        step.OperationIds = [operation.Id];
        step.DiscoveryComplete = true;
        PlanningCompactConstruction.ValidateSelection(state, step);
        var original = System.Text.Json.JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var request = PlanningConstruction.DraftRequest(state, repair: false);
        var page = OriginalContext(request);
        var prepared = Assert.IsType<JsonObject>(page["supportingEvidence"]);
        var offered = PlanningModelCalls.OfferedEvidence(request.StructuredOutputSchema!);
        Assert.NotEmpty(prepared);
        foreach (var (address, value) in prepared)
        {
            Assert.Contains(address, offered);
            var copy = PlannerFixture.Clone(state);
            PlanningConstruction.LoadEvidence(copy, [address], purpose: PlanningConstruction.DraftPurpose);
            Assert.True(JsonNode.DeepEquals(copy.Construction!.Evidence![address], value), address);
        }
        Assert.Equal(original, System.Text.Json.JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        var wire = PlanningModelCalls.PrepareRequest(state, PlanningConstruction.DraftPurpose, request.Prompt,
            request.StructuredOutputSchema!.AsObject(), state.Construction.Limits.DraftOutputTokens);
        Assert.InRange(ModelRequestAdmission.EstimateTokens(wire), 1, 16_000);
    }

    [Fact]
    public void DirectedContributionDropsOversizedInterfaceAsAWhole()
    {
        var (state, _) = Ready(false);
        var oversized = Contract();
        oversized.Id = oversized.Method = "too_large";
        oversized.OutputSchema!["description"] = new string('z', 60_000);
        AddContract(state, oversized);
        AddContract(state, Contract());
        var trace = new PlanningCompactConstruction.ContributionTrace();
        var issued = PlanningCompactConstruction.OfferContribution(state, () => PlanningCompactConstruction.ImplementationRequest(state),
            PlanningCompactConstruction.ImplementationPurpose, trace);
        Assert.Equal("partial", trace.Reason);
        Assert.Equal(2, trace.Candidates);
        Assert.Equal(1, trace.Contracts);
        Assert.InRange(trace.MinimumTokens, 1, 16_000);
        var retained = Assert.Single(OriginalContext(issued)["operations"]!.AsArray());
        Assert.Equal("read", retained!["id"]!.ToString());
        Assert.DoesNotContain(new string('z', 500), issued.Prompt, StringComparison.Ordinal);
        Assert.Empty(PlanningContractValidation.ValidateSchema(issued.StructuredOutputSchema!.AsObject(), strict: true));

        // A current, explicitly requested field outranks an unrelated small operation.
        const string address = "schema:too_large@v1:/input/properties/target";
        state.Construction!.InspectedEvidenceWindow = [address];
        state.Construction.Evidence = new JsonObject { [address] = PlanningCompactConstruction.LoadContractEvidence(state, address, false) };
        var staged = PlanningCompactConstruction.OfferContribution(PlannerFixture.Clone(state),
            () => PlanningCompactConstruction.ImplementationRequest(state), PlanningCompactConstruction.ImplementationPurpose);
        Assert.Null(OriginalContext(staged)["contributionScope"]);
        state.Construction.Evidence[address]!["hash"] = "stale";
        var fallback = PlanningCompactConstruction.OfferContribution(state, () => PlanningCompactConstruction.ImplementationRequest(state),
            PlanningCompactConstruction.ImplementationPurpose);
        Assert.Equal("read", Assert.Single(OriginalContext(fallback)["operations"]!.AsArray())!["id"]!.ToString());
    }

    [Theory]
    [InlineData("denied", "unavailable_contract")]
    [InlineData("ambiguous", "unavailable_contract")]
    [InlineData("scopes", "scope")]
    [InlineData("repair", "repair")]
    public void DirectedContributionRequiresOneAuthorizedCurrentInterface(string scenario, string reason)
    {
        var (state, _) = Ready(false);
        AddContract(state, Contract());
        if (scenario == "denied") state.Catalog!.Policy.DeniedCapabilityIds.Add("read");
        if (scenario == "ambiguous")
        {
            var other = Contract();
            other.Version = "v2";
            AddContract(state, other);
        }
        if (scenario == "scopes") state.Construction!.OpenScopes.Add("/tasks/other/body");
        if (scenario == "repair") state.EditablePaths = ["/root"];
        var trace = new PlanningCompactConstruction.ContributionTrace();
        var staged = new LLMRequest();
        Assert.Same(staged, PlanningCompactConstruction.OfferContribution(state, () => staged,
            PlanningCompactConstruction.ImplementationPurpose, trace));
        Assert.Equal(reason, trace.Reason);
        Assert.Null(state.Construction!.Compact!.CurrentStep);
    }

    [Theory]
    [InlineData("contract")]
    [InlineData("permission")]
    [InlineData("checkpoint")]
    public void DirectContributionRechecksContractAndAuthorityAfterRecovery(string change)
    {
        var (state, _) = Ready(false);
        AddContract(state, Contract());
        var issued = PlanningCompactConstruction.OfferContribution(state, () => PlanningCompactConstruction.ImplementationRequest(state),
            PlanningCompactConstruction.ImplementationPurpose);
        Assert.NotNull(OriginalContext(issued)["contributionScope"]);
        state = PlannerFixture.Clone(state);
        var extension = new PlanningConstructionExtension { RequirementIds = ["req_0"],
            Tasks = [new() { Id = "obtain", Kind = "operation", Operation = "read", Objective = Objective,
                Inputs = [new("target", new() { Kind = "string", Text = "authorized" })] }] };
        var action = new JsonObject { ["kind"] = "contribute", ["closeRequirementIds"] = new JsonArray(),
            ["extension"] = PlanningConstruction.Node(extension, PlanningJsonContext.Default.PlanningConstructionExtension) };
        if (change == "checkpoint") state.Plan!.Root.Tasks.Add(new() { Id = "later", Kind = "value", Objective = Objective });
        if (change == "contract") state.Discovery.Resolved.Single().Description += " Changed at the same version.";
        if (change == "permission") state.Catalog!.AllowedStepTypes.Clear();
        var baseline = PlanningConstruction.Hash(state.Plan);
        if (change == "checkpoint")
            Assert.Throws<PlanningConflictException>(() => PlanningCompactConstruction.ReadContribution(state, issued, action));
        else
            Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.ReadContribution(state, issued, action));
        Assert.Null(state.Construction!.Candidate);
        Assert.Null(state.Construction.Compact!.CurrentStep);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
    }

    [Fact]
    public void DirectContributionKeepsStagedChoiceWhenTheWholeContractWillNotFit()
    {
        var (state, _) = Ready(false);
        var contract = Contract();
        contract.OutputSchema!["description"] = new string('z', 500000);
        AddContract(state, contract);
        var navigation = PlanningCompactConstruction.ImplementationRequest(state);
        var request = PlanningCompactConstruction.OfferContribution(state, () => navigation, PlanningCompactConstruction.ImplementationPurpose);
        Assert.Null(OriginalContext(request)["contributionScope"]);
        Assert.NotNull(request.StructuredOutputSchema!["properties"]?["step"]);
        Assert.DoesNotContain(new string('z', 10000), request.Prompt);
        Assert.Null(state.Construction!.Compact!.CurrentStep);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DirectContributionBindsTwoOperationsAndReachesReviewWithoutDraftEcho(bool discover, bool selected)
    {
        var (state, runtime) = Ready(selected);
        var first = Contract();
        first.OutputSchema = JsonNode.Parse("""{"type":"object","properties":{"record":{"type":"string"}},"required":["record"],"additionalProperties":false}""")!.AsObject();
        var second = Contract();
        second.Id = second.Method = "verify";
        second.OutputSchema = first.OutputSchema.DeepClone().AsObject();
        state.Requirements!.Outputs = [new() { Name = "answer", Required = true, Type = new() { Kind = "string" } }];
        AddContract(state, first);
        if (discover)
        {
            if (selected)
            {
                state.Plan!.Inputs = [new() { Name = "recordId", Type = new() { Kind = "string" }, Required = true }];
                state.Requirements.Inputs = state.Plan.Inputs;
                state.Construction!.Compact!.CurrentStep!.BaseHash = PlanningConstruction.Hash(state.Plan);
                state.Construction.Compact.CurrentStep.Inputs = [new() { Kind = "input", Source = "recordId" }];
                state.Construction.Compact.CurrentStep.OutputNames = ["answer"];
                state.Construction.Compact.CurrentStep.CloseRequirementIds = ["req_0"];
            }
            state.Discovery.Pages.Add(new("source", null, [new(first.Id, "source", first.Method!, first.Description,
                first.StepType, first.EffectKind, first.Version, Operation: TaskOperations.Describe(first)),
                new(second.Id, "source", second.Method, second.Description,
                second.StepType, second.EffectKind, second.Version, Operation: TaskOperations.Describe(second))], null, Query: Objective));
            runtime.Capabilities = new Pages(resolved: second);
            runtime.Respond = (request, _) =>
            {
                var response = Discover(null);
                response["discoveryRequests"]![0]!["operationIds"] = new JsonArray(second.Id);
                if (!selected)
                {
                    Assert.NotNull(OriginalContext(request)["contractInspection"]);
                    var inspection = response["discoveryRequests"]![0]!;
                    inspection["focusId"] = OriginalContext(request)["contractInspection"]![0]!["focusId"]?.DeepClone();
                    inspection["justification"] = "Inspect the exact check for the original record.";
                    response = new JsonObject { ["baseHash"] = PlanningConstruction.Hash(state.Plan),
                        ["step"] = new JsonObject { ["kind"] = "inspect", ["scope"] = "/root",
                            ["closeRequirementIds"] = new JsonArray("req_0"), ["outputNames"] = new JsonArray("answer"),
                            ["discoveryRequests"] = response["discoveryRequests"]!.DeepClone() } };
                }
                return Wire(request, response);
            };
            state = await Advance(state, runtime);
            Assert.Empty(state.Diagnostics);
            Assert.Single(((Pages)runtime.Capabilities).Resolutions);
        }
        else AddContract(state, second);
        runtime.Respond = (request, _) =>
        {
            if (selected)
            {
                var imported = Assert.Single(OriginalContext(request)["interfaces"]!.AsArray())!;
                Assert.Equal("recordId", imported["value"]!["source"]!.ToString());
                Assert.Equal("string", imported["schema"]!["type"]!.ToString());
            }
            var extension = new PlanningConstructionExtension
            {
                RequirementIds = ["req_0"], CompleteBlock = true, Complete = true, CloseScopes = ["/root"],
                Tasks = [
                    new() { Id = "obtain", Kind = "operation", Operation = first.Id, Objective = "Read the authorized record.",
                        Inputs = [new("target", selected ? new() { Kind = "input", Source = "recordId" }
                            : new() { Kind = "string", Text = "authorized" })] },
                    new() { Id = "verify_record", Kind = "operation", Operation = second.Id, Objective = "Check that exact record.",
                        Inputs = [new("target", new() { Kind = "output", Source = "obtain", Port = "record" })], DependsOn = ["obtain"] }],
                Outputs = [new("answer", new() { Kind = "output", Source = "verify_record", Port = "record" })]
            };
            var response = new JsonObject { ["baseHash"] = PlanningConstruction.Hash(state.Plan),
                [discover ? "binding" : "step"] = new JsonObject { ["kind"] = "contribute",
                    ["closeRequirementIds"] = new JsonArray("req_0"),
                    ["extension"] = PlanningConstruction.Node(extension, PlanningJsonContext.Default.PlanningConstructionExtension) } };
            Assert.Empty(PlanningContractValidation.ValidateSchema(request.StructuredOutputSchema!.AsObject(), strict: true));
            return Wire(request, response);
        };
        state = await Advance(PlannerFixture.Clone(state), runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal(discover ? 2 : 1, runtime.Calls.Count);
        Assert.Equal(runtime.Calls.Count, state.ModelCalls);
        var candidate = Assert.IsType<PlanningConstructionCandidate>(state.Construction!.Candidate);
        Assert.Equal(["read", "verify"], state.Construction.Compact!.CurrentStep!.OperationIds);
        Assert.Equal("obtain", candidate.Plan.Root.Tasks[1].Inputs.Single().Value.Source);
        Assert.True(candidate.Extension.Complete);
        Assert.False(candidate.BusinessReviewed);
        Assert.Null(state.ApprovedHash);
    }
}
