using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class CompactAcceptedTaskNavigationTests
{
    private const string NestedScope = "/tasks/container/body";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadConditionalDeclarationOffersExactClosedBranchBindings(bool changed)
    {
        var state = Ready("/root");
        var construction = state.Construction!;
        construction.Candidate = null;
        construction.Compact!.CurrentStep = null;
        construction.OpenScopes = ["/root"];
        var owner = state.Plan!.Root.Tasks.Single(task => task.Id == "container");
        owner.Kind = "conditional";
        owner.Condition = new() { Kind = "boolean", Boolean = true };
        owner.Body!.Outputs = [new("items", new() { Kind = "array", Items = [new() { Kind = "number", Number = 1 }] })];
        owner.Otherwise = new() { Outputs = [new("items", new() { Kind = "array" })] };
        PlanningConstruction.LoadEvidence(state, ["task:container"]);
        if (changed) owner.Objective = "A revised producer.";

        var request = ProducerInputPresentation(state, "selection");
        var choices = request.StructuredOutputSchema!["properties"]!["evidenceRequests"]!;
        const string otherwise = "scope:/tasks/container/otherwise";
        Assert.Equal(!changed, PlanningContractValidation.ValidateInstanceFindings(new JsonArray(otherwise), choices).Count == 0);
        Assert.NotEmpty(PlanningContractValidation.ValidateInstanceFindings(new JsonArray("scope:/tasks/child_container/body"), choices));
        if (changed) return;

        var issued = PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.ImplementationPurpose, request.Prompt,
            request.StructuredOutputSchema.AsObject());
        Assert.Contains("Scope /tasks/container/otherwise", issued.Prompt, StringComparison.Ordinal);
        PlanningConstruction.LoadEvidence(state, [otherwise]);
        var binding = Assert.Single(construction.Evidence![otherwise]!.AsObject()["outputs"]!.AsArray())!;
        Assert.Equal("items", binding["name"]!.ToString());
        Assert.Equal("array", binding["value"]!["kind"]!.ToString());
        Assert.Empty(binding["value"]!["items"]!.AsArray());
    }

    [Theory]
    [InlineData(PlanningCompactConstruction.DiscoveryPurpose)]
    [InlineData(PlanningConstruction.DraftPurpose)]
    [InlineData("replan")]
    public void DiagnosticTargetCannotDiscardCompleteAuthoringContext(string purpose)
    {
        var state = Ready("/root");
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        AuthorAllowance(state, 64000);
        foreach (var phase in new[] { "navigation", "draft" })
            state.Request.Options["construction_limits"]!["phasePolicy"]![phase]!["targetInputTokens"] = 1000;
        var context = AuthorContext(state, purpose);
        var original = new string('x', 12000);
        context["taskEvidence"] = new JsonObject { ["items"] = new JsonArray(new JsonObject
        {
            ["task"] = "root_value", ["evidence"] = "task:root_value", ["scope"] = "/root", ["phase"] = "tasks", ["objective"] = original
        }) };
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var request = AuthorRequest(state, purpose, context);
        var displayed = PlanningRepairPatch.RequestContext(request);
        Assert.Equal(original, displayed["taskEvidence"]!["items"]![0]!["objective"]!.ToString());
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        Assert.True(PlanningRequestMeasurements.Measure(request, purpose, 64000).EstimatedInputTokens > 1000);
    }

    [Fact]
    public void EveryReferencedGroupKeepsItsExactOriginalAddressBeyondEight()
    {
        var state = Ready("/root");
        AuthorAllowance(state, 128000);
        var candidate = state.Construction!.Candidate!;
        var tasks = new JsonArray();
        for (var index = 0; index < 25; index++)
        {
            var id = "reusable_" + index;
            candidate.Plan.Groups.Add(new() { Id = id, Body = new() { Tasks = [Value("member_" + index)] } });
            tasks.Add(new JsonObject { ["id"] = "call_" + index, ["kind"] = "call", ["group"] = id });
        }
        var context = new JsonObject { ["draft"] = new JsonObject { ["tasks"] = tasks } };
        PlanningCompactConstruction.AddCandidateGroupEvidence(state, context);
        var addresses = context["groupEvidence"]!["items"]!.AsArray().Select(row => row!["address"]!.ToString()).ToArray();
        Assert.Equal(25, addresses.Length);
        state = PlannerFixture.Clone(state);
        foreach (var address in addresses)
        {
            PlanningConstruction.LoadEvidence(state, [address]);
            Assert.Single(state.Construction!.Evidence![address]!["tasks"]!.AsArray());
        }
        Assert.Equal(25, context["groupEvidence"]!["count"]!.GetValue<int>());
    }

    [Fact]
    public void DiagnosticIntentApplicabilityDoesNotDependOnTheInputTarget()
    {
        var state = Ready("/root");
        AddDecisionRequirement(state, "req_1", new string('x', 12000));
        var compact = state.Construction!.Compact!;
        compact.Sources.Clear();
        foreach (var requirement in state.Requirements!.Outcomes)
        {
            var id = requirement.Id + ":original";
            compact.Sources.Add(new() { Id = id, Kind = "requirement", Text = requirement.Description,
                Version = PlanningGraphCompiler.Fingerprint(requirement.Description), Indexed = true, Inputs = [], Outputs = [] });
            compact.RequirementSources[requirement.Id] = [id];
        }
        var original = string.Concat(state.Requirements.Outcomes.Select(requirement => requirement.Description));
        compact.Sources.Insert(0, new() { Id = "request:0", Kind = "page", Text = original,
            Version = PlanningGraphCompiler.Fingerprint(original), Indexed = true });
        AuthorAllowance(state, 512);
        Assert.Equal(["req_0"], PlanningCompactConstruction.LocalRequirementIds(state));
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        Assert.True(PlanningCompactConstruction.LocalRequirementIds(state).SetEquals(["req_0", "req_1"]));
        Assert.Equal(original, compact.Sources[0].Text);
    }

    [Theory]
    [InlineData(PlanningCompactConstruction.DiscoveryPurpose)]
    [InlineData(PlanningConstruction.DraftPurpose)]
    [InlineData("replan")]
    public void LocalOriginalsDoNotGrowWithUnrelatedRequirements(string purpose)
    {
        var state = Ready(NestedScope);
        AddDecisionRequirement(state, "unrelated_0", "An unrelated business obligation.");
        var first = AuthorRequest(state, purpose, AuthorContext(state, purpose));
        for (var index = 1; index < 500; index++)
            AddDecisionRequirement(state, "unrelated_" + index, new string('x', 200));
        var retained = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var last = AuthorRequest(state, purpose, AuthorContext(state, purpose));
        var context = PlanningRepairPatch.RequestContext(last);
        Assert.Equal(["req_0"], context["requirements"]!.AsArray().Select(row => row!["id"]!.ToString()));
        var original = Assert.Single(context["requirements"]!.AsArray())!;
        Assert.Equal("requirement:req_0", original["evidence"]!.ToString());
        Assert.All(original["sources"]!.AsArray(), source =>
        {
            var record = Assert.IsType<JsonObject>(source);
            Assert.Equal("source:" + record["id"]!.ToString(), record["evidence"]!.ToString());
            Assert.Equal(state.Construction!.Compact!.Sources.Single(item => item.Id == record["id"]!.ToString()).Version,
                record["version"]!.ToString());
        });
        Assert.Equal("page:requirements:1", context["nextRequirements"]!.ToString());
        Assert.DoesNotContain(new string('x', 200), last.Prompt, StringComparison.Ordinal);
        Assert.InRange(Encoding.UTF8.GetByteCount(last.Prompt) - Encoding.UTF8.GetByteCount(first.Prompt), 0, 10);
        Assert.Equal(retained, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        var retrieved = PlannerFixture.Clone(state);
        PlanningConstruction.LoadEvidence(retrieved, ["page:requirements:499"]);
        Assert.Contains("unrelated_498", retrieved.Construction!.Evidence!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void LocalOriginalClosureIncludesProducerControlInterfaceAndRepairEvidence()
    {
        var state = Ready(NestedScope);
        AddDecisionRequirement(state, "producer", "Preserve the producer's original meaning.");
        AddDecisionRequirement(state, "control", "Use the exact enclosing collection.");
        AddDecisionRequirement(state, "declaration", "The collection input is declared here.");
        AddDecisionRequirement(state, "repair", "Repair the retained business defect.");
        AddDecisionRequirement(state, "unrelated", "Leave this unrelated work for later.");
        var construction = state.Construction!;
        var compact = construction.Compact!;
        var container = state.Plan!.Root.Tasks.Single(task => task.Id == "container");
        container.Items = new() { Kind = "input", Source = "records" };
        compact.CurrentStep!.Inputs = [new() { Kind = "output", Source = "root_value", Port = "result" }];
        Stage(state);
        construction.Checkpoints = [new() { Sequence = 1, TaskIds = ["root_value"], RequirementIds = ["producer"] },
            new() { Sequence = 2, TaskIds = ["container"], RequirementIds = ["control"] }];
        var declaration = compact.Sources.Single(source => source.Id == "declaration:0");
        declaration.Inputs = [new() { Name = "records", Type = new() { Kind = "array", Items = new() { Kind = "number" } } }];
        construction.Candidate!.Reviews.Add(new() { ["defectWitness"] = new JsonObject { ["findings"] = new JsonArray(
            new JsonObject { ["obligation"] = new JsonObject { ["value"] = new JsonObject { ["id"] = "repair" } } }) } });
        Assert.True(PlanningCompactConstruction.LocalRequirementIds(state).SetEquals(["req_0", "producer", "control", "declaration", "repair"]));
        construction.Checkpoints[0].InvalidatedTaskIds = ["root_value"];
        Assert.DoesNotContain("producer", PlanningCompactConstruction.LocalRequirementIds(state));
    }

    [Fact]
    public void InvalidGroupDeclarationsDoNotPreventPreparingLocalTechnicalRepairContext()
    {
        var state = Ready("/root");
        var candidate = state.Construction!.Candidate!;
        candidate.Plan.Groups.Add(new() { Id = "worker" });
        candidate.Plan.Root.Tasks.Add(new() { Id = "ambiguous_call", Kind = "call", Group = "worker" });
        candidate.TaskIds.Add("ambiguous_call");
        var symbols = new TaskPlanSymbols(candidate.Plan);
        Assert.Contains("worker", symbols.InvalidIds);
        var retained = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        Assert.True(PlanningCompactConstruction.LocalRequirementIds(state).SetEquals(["req_0"]));
        Assert.Equal(retained, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Theory]
    [InlineData(PlanningCompactConstruction.DiscoveryPurpose)]
    [InlineData(PlanningConstruction.DraftPurpose)]
    [InlineData("replan")]
    public void OptionalAuthoringNavigationCompactsTowardTargetBelowTheCeiling(string purpose)
    {
        var state = Ready("/root");
        AuthorAllowance(state, 64000);
        foreach (var phase in new[] { "navigation", "draft" })
            state.Request.Options["construction_limits"]!["phasePolicy"]![phase]!["targetInputTokens"] = 1000;
        var context = AuthorContext(state, purpose);
        context["taskEvidence"] = new JsonObject { ["items"] = new JsonArray(new JsonObject
        {
            ["task"] = "root_value", ["evidence"] = "task:root_value", ["scope"] = "/root", ["phase"] = "tasks",
            ["objective"] = new string('x', 12000), ["openResultScopeCount"] = 0,
            ["ports"] = new JsonArray("result"), ["portCount"] = 1
        }) };
        var originals = context["requirements"]!.DeepClone();
        foreach (var original in originals.AsArray()) original!.AsObject().Remove("acceptedProgress");
        var bindings = context["interfaces"]?.DeepClone();
        var request = AuthorRequest(state, purpose, context);
        var displayed = PlanningRepairPatch.RequestContext(request);
        var task = Assert.Single(displayed["taskEvidence"]!["items"]!.AsArray())!;
        Assert.Null(task["objective"]);
        Assert.Equal("task:root_value", task["evidence"]!.ToString());
        Assert.Equal(0, task["openResultScopeCount"]!.GetValue<int>());
        Assert.Equal("result", Assert.Single(task["ports"]!.AsArray())!.ToString());
        Assert.True(JsonNode.DeepEquals(originals, displayed["requirements"]));
        Assert.True(JsonNode.DeepEquals(bindings, displayed["interfaces"]));
        Assert.NotNull(context["taskEvidence"]!["items"]![0]!["objective"]);
        Assert.Empty(PlanningContractValidation.ValidateSchema(request.StructuredOutputSchema!.AsObject(), strict: true));
    }

    [Fact]
    public void DiscoveryFitsCachedNavigationTowardTargetWithoutOmittingAnExplicitOriginal()
    {
        var state = Ready("/root");
        AuthorAllowance(state, 64000);
        state.Request.Options["construction_limits"]!["phasePolicy"]!["navigation"]!["targetInputTokens"] = 1000;
        const string address = "description:observed@v1:0";
        state.Catalog!.AllowedStepTypes.Add("mcp.call");
        state.Catalog.Capabilities.Add(new() { Id = "observed", Version = "v1", Kind = "tool", StepType = "mcp.call",
            Server = "records", Method = "read", EffectKind = "read", Description = new string('x', 12000),
            InputSchema = JsonNode.Parse("""{"type":"object","properties":{},"required":[],"additionalProperties":false}""")!.AsObject(),
            OutputSchema = JsonNode.Parse("""{"type":"object","properties":{},"required":[],"additionalProperties":false}""")!.AsObject() });
        PlanningConstruction.LoadEvidence(state, [address]);
        var context = AuthorContext(state, PlanningCompactConstruction.DiscoveryPurpose);
        var original = state.Construction!.Evidence![address]!.DeepClone();
        context["describedOperations"] = new JsonObject { ["total"] = 1, ["complete"] = true, ["items"] = new JsonArray(
            new JsonObject { ["id"] = "observed", ["version"] = "v1", ["name"] = "Read the original record",
                ["effect"] = "read", ["description"] = new string('x', 12000), ["descriptionComplete"] = true,
                ["descriptionEvidence"] = address }) };
        var request = AuthorRequest(state, PlanningCompactConstruction.DiscoveryPurpose, context);
        var displayed = PlanningRepairPatch.RequestContext(request);
        var operation = Assert.Single(displayed["describedOperations"]!["items"]!.AsArray())!;
        Assert.Null(operation["description"]);
        Assert.True(operation["descriptionOmitted"]!.GetValue<bool>());
        Assert.Equal(address, operation["descriptionEvidence"]!.ToString());
        Assert.Equal("read", operation["effect"]!.ToString());
        original.AsObject().Remove("version"); // The exact address already carries this unchanged version.
        Assert.True(JsonNode.DeepEquals(original, displayed["evidence"]![address]));
        Assert.Contains(address, request.Prompt, StringComparison.Ordinal);
        Assert.NotNull(context["describedOperations"]!["items"]![0]!["description"]);
        var prepared = PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.DiscoveryPurpose,
            request.Prompt, request.StructuredOutputSchema!.AsObject());
        var phase = PlanningConstructionPhasePolicies.Resolve(state.Request, PlanningCompactConstruction.DiscoveryPurpose);
        var measurement = PlanningRequestMeasurements.Measure(prepared, PlanningCompactConstruction.DiscoveryPurpose, phase.MaxInputTokens);
        Assert.True(measurement.EstimatedInputTokens > phase.TargetInputTokens);
        PlannerFixture.ObserveInputBudget(measurement, phase.MaxInputTokens);
    }

    [Fact]
    public void OptionalEmptyProgressCanDisappearWithoutChangingOriginalsOrAnAcceptedContribution()
    {
        var context = new JsonObject { ["requirements"] = new JsonArray(
            new JsonObject { ["id"] = "not_started", ["original"] = "Keep this exact original.", ["status"] = "remaining",
                ["acceptedProgress"] = new JsonObject { ["checkpointCount"] = 0, ["items"] = new JsonArray() } },
            new JsonObject { ["id"] = "contribution", ["original"] = "Retain the earlier contribution.", ["status"] = "in_progress",
                ["acceptedProgress"] = new JsonObject { ["checkpointCount"] = 1, ["items"] = new JsonArray(
                    new JsonObject { ["sequence"] = 1, ["evidence"] = "page:checkpoints:0" }) } }),
            ["globalConstraints"] = new JsonArray("Never publish internal artifacts."),
            ["evidence"] = new JsonObject { ["page:requirements:0"] = new JsonObject { ["original"] = "The full requested page." } } };
        var retained = context.DeepClone().AsObject();
        PlanningCompactConstruction.CompactAuthoringNavigation(context);
        Assert.Null(context["requirements"]![0]!["acceptedProgress"]);
        Assert.True(JsonNode.DeepEquals(retained["requirements"]![1], context["requirements"]![1]));
        retained["requirements"]![0]!.AsObject().Remove("acceptedProgress");
        Assert.True(JsonNode.DeepEquals(retained, context));
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("review")]
    [InlineData("discovery")]
    public async Task DecisionViewCarriesExactConsumedProducerMeaningWithoutChangingItsBinding(string phase)
    {
        const string port = "zz_snapshot";
        var state = await ArtifactProducerState();
        var capability = state.Catalog!.Capabilities.Single(value => value.Id == "allocate");
        capability.ArtifactContract = null;
        capability.Description = string.Concat(Enumerable.Repeat("Display is only a label; structured mode returns the complete nullable snapshot. ", 45));
        capability.InputSchema = JsonNode.Parse("""
            {"type":"object","properties":{"mode":{"type":"string","enum":["label","structured"]}},"required":["mode"],"additionalProperties":false}
            """)!.AsObject();
        state.Plan!.Root.Tasks.Single(task => task.Id == "make").Inputs = [new("mode", new() { Kind = "string", Text = "structured" })];
        for (var index = 0; index < 7; index++)
        {
            var name = "extra_" + index;
            capability.OutputSchema["properties"]![name] = new JsonObject { ["type"] = "string" };
            capability.OutputSchema["required"]!.AsArray().Add((JsonNode)JsonValue.Create(name)!);
        }
        var snapshot = JsonNode.Parse("""
            {"type":["object","null"],"properties":{"pages":{"type":"array","items":{"type":"string"}}},"required":["pages"],"additionalProperties":false}
            """)!.AsObject();
        capability.OutputSchema["properties"]![port] = snapshot.DeepClone();
        capability.OutputSchema["required"]!.AsArray().Add((JsonNode)JsonValue.Create(port)!);
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Kind = "transform"; step.OperationIds.Clear();
        step.Inputs = [TaskArtifactBindingTests.Reference("make", port)];
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
        if (phase == "review")
            state.Construction!.Candidate = PlanningConstruction.Apply(state, new()
            {
                Scope = step.Scope, RequirementIds = ["req_0"], Tasks = [new()
                {
                    Id = "consume", Kind = "transform", Mode = "interpret", Objective = "Interpret the supplied snapshot without changing its null state.",
                    Inputs = [new("observed", TaskArtifactBindingTests.Reference("make", port))],
                    ResultType = new() { Kind = "object", Fields = [new() { Name = "result", Type = new() { Kind = "string" } }] }
                }]
            });
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var context = phase == "discovery" ? PlanningCompactConstruction.DiscoveryContext(state) : Context(state, phase == "review");
        var imported = Assert.Single(context["interfaces"]!.AsArray())!;
        Assert.True(JsonNode.DeepEquals(snapshot, imported["schema"]));
        var producer = Assert.Single(imported["producers"]!.AsArray())!;
        Assert.Equal("structured", producer["task"]!["inputs"]![0]!["value"]!["text"]!.ToString());
        Assert.True(JsonNode.DeepEquals(capability.InputSchema["properties"]!["mode"],
            Assert.Single(producer["contract"]!["selectedInputs"]!.AsArray())!["schema"]));
        Assert.Equal(capability.Description, producer["contract"]!["description"]!.ToString());
        Assert.Equal("v1", producer["contract"]!["version"]!.ToString());
        Assert.Equal(PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(capability, PlanningJsonContext.Default.PlanningCapability)),
            producer["contract"]!["hash"]!.ToString());
        Assert.Equal(10, producer["contract"]!["outputs"]!.AsArray().Count);
        var selected = Assert.Single(producer["contract"]!["selectedOutputs"]!.AsArray())!;
        Assert.Equal("/output/properties/zz_snapshot", selected["pointer"]!.ToString());
        if (phase == "discovery")
        {
            Assert.Null(selected["schema"]); Assert.Null(selected["ancestors"]);
            Assert.Equal("schema:allocate@v1:/output/properties/zz_snapshot", selected["schemaEvidence"]!.ToString());
            Assert.True(producer["contract"]!["selectedOutputSchemasOmitted"]!.GetValue<bool>());
        }
        else
        {
            Assert.True(JsonNode.DeepEquals(snapshot, selected["schema"]));
            Assert.Contains(port, selected["ancestors"]![0]!["constraints"]!["required"]!.AsArray().Select(value => value!.ToString()));
            Assert.Null(producer["contract"]!["selectedOutputSchemasOmitted"]);
        }
        Assert.NotNull(producer["contract"]!["selectedSchemaView"]);
        foreach (var view in producer["contract"]!["selectedInputs"]!.AsArray().Concat(
                     producer["contract"]!["selectedOutputs"]!.AsArray()).Where(view => view?["schema"] is not null))
        {
            Assert.Null(view!["id"]); Assert.Null(view["version"]); Assert.Null(view["hash"]); Assert.Null(view["view"]);
            var retrievedState = PlannerFixture.Clone(state);
            var address = "schema:allocate@v1:" + view["pointer"]!.ToString();
            PlanningConstruction.LoadEvidence(retrievedState, [address]);
            var retrieved = retrievedState.Construction!.Evidence![address]!;
            Assert.Equal("allocate", retrieved["id"]!.ToString()); Assert.Equal("v1", retrieved["version"]!.ToString());
            Assert.Equal(producer["contract"]!["hash"]!.ToString(), retrieved["hash"]!.ToString());
            Assert.Equal(producer["contract"]!["selectedSchemaView"]!.ToString(), retrieved["view"]!.ToString());
            foreach (var field in new[] { "pointer", "schema", "ancestors", "referenceClosure" })
                Assert.True(JsonNode.DeepEquals(view[field], retrieved[field]), field);
        }
        var links = PlanningCompactConstruction.NavigationEvidence([context["interfaces"]]);
        Assert.Contains("schema:allocate@v1:/output/properties/zz_snapshot", links);
        Assert.Contains("description:allocate@v1:0", links);
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Fact]
    public async Task DiscoveryDefersOnlyAutomaticOutputClosuresAndRetainsExactRetrieval()
    {
        var state = await ArtifactProducerState();
        var capability = state.Catalog!.Capabilities.Single(value => value.Id == "allocate");
        capability.ArtifactContract = null;
        capability.Description = "Structured mode returns the nullable observation; a label is not that observation.";
        capability.InputSchema = JsonNode.Parse("""
            {"type":"object","properties":{"mode":{"type":"string","enum":["label","structured"],"default":"label",
            "description":"The exact representation selected by the producing task."}},"required":["mode"],"additionalProperties":false}
            """)!.AsObject();
        state.Plan!.Root.Tasks.Single(task => task.Id == "make").Inputs = [new("mode", new() { Kind = "string", Text = "structured" })];
        var description = string.Concat(Enumerable.Repeat("The nullable structured observation preserves its exact records. ", 8));
        capability.OutputSchema["properties"]!["display"] = JsonNode.Parse("""
            {"type":["object","null"],"properties":{"record":{"type":"string","pattern":"^exact-[0-9]+$"}},
            "required":["record"],"additionalProperties":false}
            """);
        capability.OutputSchema["properties"]!["display"]!["description"] = description;
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Kind = null; step.OperationIds.Clear(); step.DiscoveryComplete = false;
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
        AuthorAllowance(state, 128000);
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var context = PlanningCompactConstruction.DiscoveryContext(state);
        var full = context.DeepClone().AsObject();
        PlanningCompactConstruction.AddDecisionContext(state, full);
        var producer = context["interfaces"]![0]!["producers"]![0]!;
        var originalProducer = full["interfaces"]![0]!["producers"]![0]!;
        Assert.True(JsonNode.DeepEquals(context["interfaces"]![0]!["schema"], full["interfaces"]![0]!["schema"]));
        Assert.True(JsonNode.DeepEquals(producer["task"], originalProducer["task"]));
        Assert.True(JsonNode.DeepEquals(producer["contract"]!["selectedInputs"], originalProducer["contract"]!["selectedInputs"]));
        Assert.Equal(capability.Description, producer["contract"]!["description"]!.ToString());
        var port = Assert.Single(producer["contract"]!["outputs"]!.AsArray(), row => row!["name"]!.ToString() == "display")!;
        Assert.Equal(description, port["description"]!.ToString());
        Assert.True(JsonNode.DeepEquals(capability.OutputSchema["properties"]!["display"]!["type"], port["type"]));
        var selected = Assert.Single(producer["contract"]!["selectedOutputs"]!.AsArray())!;
        Assert.Equal("/output/properties/display", selected["pointer"]!.ToString());
        Assert.Null(selected["schema"]); Assert.Null(selected["ancestors"]); Assert.Null(selected["referenceClosure"]);
        var address = selected["schemaEvidence"]!.ToString();
        Assert.Equal("schema:allocate@v1:/output/properties/display", address);
        Assert.True(PlanningCompactConstruction.NavigationEvidence([full["interfaces"]])
            .SetEquals(PlanningCompactConstruction.NavigationEvidence([context["interfaces"]])));
        var request = AuthorRequest(state, PlanningCompactConstruction.DiscoveryPurpose, context);
        var originalRequest = AuthorRequest(state, PlanningCompactConstruction.DiscoveryPurpose, full);
        Assert.True(JsonNode.DeepEquals(request.StructuredOutputSchema, originalRequest.StructuredOutputSchema));
        Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(new JsonArray(address),
            request.StructuredOutputSchema!["properties"]!["evidenceRequests"]!));
        var prepared = PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.DiscoveryPurpose, request.Prompt,
            request.StructuredOutputSchema.AsObject(), state.Construction!.Limits.DraftOutputTokens);
        var originalPrepared = PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.DiscoveryPurpose, originalRequest.Prompt,
            originalRequest.StructuredOutputSchema!.AsObject(), state.Construction!.Limits.DraftOutputTokens);
        var measured = PlanningRequestMeasurements.Measure(prepared, PlanningCompactConstruction.DiscoveryPurpose, 128000);
        var originalMeasured = PlanningRequestMeasurements.Measure(originalPrepared, PlanningCompactConstruction.DiscoveryPurpose, 128000);
        Assert.True(measured.CompleteRequestBytes < originalMeasured.CompleteRequestBytes);
        Assert.True(measured.EstimatedInputTokens < originalMeasured.EstimatedInputTokens);
        Assert.Equal(measured.CompleteRequestBytes, measured.Components.Sum(component => component.SerializedBytes));
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        PlanningConstruction.LoadEvidence(state, [address]);
        var retained = state.Construction!.Evidence![address]!.DeepClone();
        var retrieved = PlanningCompactConstruction.DiscoveryContext(state);
        Assert.True(JsonNode.DeepEquals(retained, retrieved["evidence"]![address]));
        Assert.True(JsonNode.DeepEquals(capability.OutputSchema["properties"]!["display"], retained["schema"]));
        Assert.NotEmpty(retained["ancestors"]!.AsArray());
        Assert.Empty(step.OperationIds); Assert.Empty(step.SchemaPointers);
        Assert.Null(state.Construction!.Candidate); Assert.Equal(step.BaseHash, PlanningConstruction.Hash(state.Plan));
        var draft = Context(state, review: false);
        Assert.True(JsonNode.DeepEquals(capability.OutputSchema["properties"]!["display"],
            draft["interfaces"]![0]!["producers"]![0]!["contract"]!["selectedOutputs"]![0]!["schema"]));
    }

    [Theory]
    [InlineData("whole")]
    [InlineData("output")]
    [InlineData("present")]
    [InlineData("field")]
    public async Task DiscoveryProjectionKeepsWholeAndNestedHintPointersAcrossProducers(string kind)
    {
        var state = await ArtifactProducerState();
        var second = PlanningConstruction.Clone(state.Plan!).Root.Tasks.Single(task => task.Id == "make");
        second.Id = "second_make"; state.Plan!.Root.Tasks.Add(second);
        TaskValue Hint(string id)
        {
            var value = TaskArtifactBindingTests.Reference(id, "display");
            if (kind == "whole") value.Port = null;
            if (kind == "present") value.Kind = "present";
            return kind == "field" ? TaskArtifactBindingTests.Field(value, "record") : value;
        }
        var context = new JsonObject { ["interfaces"] = new JsonArray(new JsonObject
            { ["value"] = PlanningConstruction.Node(Hint("make"), PlanningJsonContext.Default.TaskValue) },
            new JsonObject { ["value"] = PlanningConstruction.Node(Hint("second_make"), PlanningJsonContext.Default.TaskValue) }) };
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        PlanningCompactConstruction.AddDecisionContext(state, context, discovery: true);
        var producers = context["interfaces"]!.AsArray().SelectMany(row => row!["producers"]!.AsArray()).ToArray();
        Assert.Equal(new[] { "make", "second_make" }, producers.Select(producer => producer!["id"]!.ToString()));
        var pointer = kind == "whole" ? "/output" : "/output/properties/display";
        foreach (var producer in producers)
        {
            var selected = Assert.Single(producer!["contract"]!["selectedOutputs"]!.AsArray())!;
            Assert.Equal(pointer, selected["pointer"]!.ToString());
            Assert.Equal("schema:allocate@v1:" + pointer, selected["schemaEvidence"]!.ToString());
            Assert.Null(selected["schema"]);
            Assert.Equal("port-page:allocate@v1:/output:0", producer["contract"]!["outputDirectory"]!.ToString());
        }
        Assert.Contains("schema:allocate@v1:" + pointer, PlanningCompactConstruction.NavigationEvidence([context["interfaces"]]));
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        var review = context.DeepClone().AsObject();
        PlanningCompactConstruction.AddDecisionContext(state, review);
        foreach (var row in review["interfaces"]!.AsArray())
        {
            var contract = row!["producers"]![0]!["contract"]!;
            Assert.NotNull(contract["selectedOutputs"]![0]!["schema"]);
            Assert.Null(contract["selectedOutputSchemasOmitted"]);
        }
    }


    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DecisionProducerDirectoryOccursOnceInThePreparedRequest(bool review)
    {
        var state = await ArtifactProducerState();
        var capability = state.Catalog!.Capabilities.Single(value => value.Id == "allocate");
        for (var index = 0; index < 17; index++)
            capability.OutputSchema["properties"]!["additional_" + index] = new JsonObject { ["type"] = "string" };
        var construction = state.Construction!;
        var step = construction.Compact!.CurrentStep!;
        step.Inputs = [TaskArtifactBindingTests.Reference("make", "handle")];
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
        if (review) construction.Candidate = PlanningConstruction.Apply(state, ArtifactConsumer("handle"));
        AuthorAllowance(state, 128000);
        var request = review ? HybridWorkflowPlanner.CreateConstructionReviewRequest(state, false).Request
            : PlanningConstruction.DraftRequest(state, repair: false);
        // Ordinary review preparation records its source-window manifest. The
        // projection/measurement comparison must not create any further change.
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var context = JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!.AsObject();
        if (review)
        {
            Assert.Null(context["interfaces"]); Assert.Null(context["taskEvidence"]); Assert.Null(context["operations"]);
            Assert.Contains(context["actions"]!.AsArray(), action => action!["id"]!.ToString() == "make");
            Assert.DoesNotContain("inputSchema", request.Prompt, StringComparison.Ordinal);
            Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
            return;
        }
        // The delivered projection can page optional names. Verify its exact
        // directory first, then compare the two complete 19-port projections.
        var delivered = Assert.Single(context["interfaces"]![0]!["producers"]!.AsArray())!;
        Assert.NotEmpty(delivered["contract"]!["selectedOutputs"]!.AsArray());
        var wire = PlanningModelCalls.PrepareRequest(state, PlanningConstruction.DraftPurpose, request.Prompt, request.StructuredOutputSchema!.AsObject());
        Assert.InRange(ModelRequestAdmission.EstimateTokens(wire), 1, 7999);
        context = PlanningCompactConstruction.CompactSelectedProducerContractMetadata(PlanningCompactConstruction.Context(state));
        var producer = Assert.Single(context["interfaces"]![0]!["producers"]!.AsArray())!;
        Assert.True(JsonNode.DeepEquals(producer["contract"]!["outputDirectory"], delivered["contract"]!["outputDirectory"]));
        var fullSchema = PlanningCompactConstruction.DraftSchema(state);
        PlanningCompactConstruction.ConstrainDraftEvidence(state, context, fullSchema);
        request = PlanningCompactConstruction.Request(PlanningCompactConstruction.DraftGuidance(state), context,
            fullSchema, PlanningConstruction.DraftPurpose);
        var navigation = Assert.Single(context["taskEvidence"]!["items"]!.AsArray(), row => row?["task"]?.ToString() == "make")!;
        Assert.Equal(19, producer["contract"]!["outputs"]!.AsArray().Count);
        Assert.Null(navigation["outputs"]);
        Assert.Equal(producer["contract"]!["outputDirectory"]!.ToString(), navigation["outputDirectory"]!.ToString());
        Assert.NotNull(producer["task"]!["inputs"]);
        Assert.NotEmpty(producer["contract"]!["selectedOutputs"]!.AsArray());

        var repeated = context.DeepClone().AsObject();
        RestoreEmbeddedSchemaMetadata(repeated["interfaces"]![0]!["producers"]![0]!["contract"]!.AsObject());
        Assert.Single(repeated["taskEvidence"]!["items"]!.AsArray(), row => row?["task"]?.ToString() == "make")!["outputs"] =
            producer["contract"]!["outputs"]!.DeepClone();
        var currentLinks = PlanningCompactConstruction.NavigationEvidence([context["interfaces"], context["taskEvidence"]]);
        Assert.True(currentLinks.SetEquals(PlanningCompactConstruction.NavigationEvidence([repeated["interfaces"], repeated["taskEvidence"]])));
        var restored = context["interfaces"]!.DeepClone();
        RestoreEmbeddedSchemaMetadata(restored[0]!["producers"]![0]!["contract"]!.AsObject());
        Assert.True(JsonNode.DeepEquals(restored, repeated["interfaces"]));
        var currentSchema = request.StructuredOutputSchema!.DeepClone().AsObject();
        var repeatedSchema = currentSchema.DeepClone().AsObject();
        if (review)
        {
        }
        else
        {
            PlanningCompactConstruction.ConstrainDraftEvidence(state, context, currentSchema);
            PlanningCompactConstruction.ConstrainDraftEvidence(state, repeated, repeatedSchema);
        }
        Assert.True(JsonNode.DeepEquals(currentSchema, repeatedSchema));
        var purpose = review ? PlanningConstruction.LocalPurpose : PlanningConstruction.DraftPurpose;
        var output = review ? construction.Limits.ReviewOutputTokens : construction.Limits.DraftOutputTokens;
        var prepared = PlanningModelCalls.PrepareRequest(state, purpose, request.Prompt, request.StructuredOutputSchema.AsObject(), output, null, out var preparedAddresses);
        var repeatedPrompt = request.Prompt[..(request.Prompt.LastIndexOf('\n') + 1)] + PlanningJsonTransport.Prompt(repeated);
        var oldPrepared = PlanningModelCalls.PrepareRequest(state, purpose, repeatedPrompt, request.StructuredOutputSchema.AsObject(), output, null, out var previousAddresses);
        var measured = PlanningRequestMeasurements.Measure(prepared, purpose, 128000);
        var previous = PlanningRequestMeasurements.Measure(oldPrepared, purpose, 128000);
        Assert.Equal(previous.Contracts.Select(item => (item.Id, item.Version, item.Hash)),
            measured.Contracts.Select(item => (item.Id, item.Version, item.Hash)));
        Assert.True(JsonNode.DeepEquals(CanonicalRequest(prepared, preparedAddresses, purpose).StructuredOutputSchema,
            CanonicalRequest(oldPrepared, previousAddresses, purpose).StructuredOutputSchema));
        Assert.True(measured.CompleteRequestBytes < previous.CompleteRequestBytes);
        Assert.True(measured.EstimatedInputTokens < previous.EstimatedInputTokens);
        Assert.Equal(measured.CompleteRequestBytes, measured.Components.Sum(component => component.SerializedBytes));
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Theory]
    [InlineData("task")]
    [InlineData("scope")]
    [InlineData("phase")]
    [InlineData("operation")]
    [InlineData("operationVersion")]
    [InlineData("contractHash")]
    [InlineData("outputs")]
    public async Task DecisionProducerDirectoryRequiresExactIdentityAndContents(string changed)
    {
        var state = await ArtifactProducerState();
        var context = Context(state, review: false);
        var producer = context["interfaces"]![0]!["producers"]![0]!;
        var navigation = Assert.Single(context["taskEvidence"]!["items"]!.AsArray(), row => row?["task"]?.ToString() == "make")!;
        navigation["outputs"] = producer["contract"]!["outputs"]!.DeepClone();
        if (changed == "outputs") navigation["outputs"]![0]!["required"] = !navigation["outputs"]![0]!["required"]!.GetValue<bool>();
        else navigation[changed] = "different";
        var retained = navigation.ToJsonString();
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        PlanningCompactConstruction.AddDecisionContext(state, context);
        Assert.Equal(retained, navigation.ToJsonString());
        Assert.NotNull(context["interfaces"]![0]!["producers"]![0]!["contract"]!["outputs"]);
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Theory]
    [InlineData("id", false)]
    [InlineData("version", false)]
    [InlineData("hash", false)]
    [InlineData("id", true)]
    [InlineData("version", true)]
    [InlineData("hash", true)]
    public async Task EmbeddedProducerSchemasRequireExactParentIdentity(string key, bool absent)
    {
        var state = await ArtifactProducerState();
        var contract = Context(state, false)["interfaces"]![0]!["producers"]![0]!["contract"]!.AsObject();
        RestoreEmbeddedSchemaMetadata(contract);
        var selected = contract["selectedOutputs"]![0]!.AsObject();
        if (absent) selected.Remove(key); else selected[key] = "different";
        var before = contract.ToJsonString();
        PlanningCompactConstruction.CompactProducerSchemaMetadata(contract);
        Assert.Equal(before, contract.ToJsonString());
    }

    [Fact]
    public async Task EmbeddedProducerSchemasKeepDifferentViewDescriptions()
    {
        var state = await ArtifactProducerState();
        state.Construction!.Compact!.CurrentStep!.Inputs = [TaskArtifactBindingTests.Reference("make", "display"),
            TaskArtifactBindingTests.Reference("make", "handle")];
        var contract = Context(state, false)["interfaces"]![0]!["producers"]![0]!["contract"]!.AsObject();
        RestoreEmbeddedSchemaMetadata(contract);
        var views = contract["selectedOutputs"]!.AsArray(); Assert.Equal(2, views.Count);
        views[1]!["view"] = "A different retained qualification.";
        var descriptions = views.Select(view => view!["view"]!.ToString()).ToArray();
        PlanningCompactConstruction.CompactProducerSchemaMetadata(contract);
        Assert.Null(contract["selectedSchemaView"]);
        Assert.Equal(descriptions, views.Select(view => view!["view"]!.ToString()));
        Assert.All(views, view => Assert.Null(view!["id"]));
    }


    private static void RestoreEmbeddedSchemaMetadata(JsonObject contract)
    {
        foreach (var direction in new[] { "selectedInputs", "selectedOutputs" })
        {
            if (contract[direction + "SharedSchemaMetadata"] is not JsonObject shared) continue;
            foreach (var view in (contract[direction] as JsonArray ?? []).OfType<JsonObject>())
                foreach (var (key, original) in shared) if (view[key] is null) view[key] = original?.DeepClone();
            contract.Remove(direction + "SharedSchemaMetadata");
        }
        foreach (var view in new[] { "selectedInputs", "selectedOutputs" }.SelectMany(name =>
                     contract[name]!.AsArray().OfType<JsonObject>()).Where(view => view["schema"] is not null))
        {
            foreach (var key in new[] { "id", "version", "hash" }) view[key] = contract[key]!.DeepClone();
            view["view"] = contract["selectedSchemaView"]!.DeepClone();
        }
        contract.Remove("selectedSchemaView");
    }

    [Fact]
    public async Task DecisionViewSelectionKeepsEveryCompactPortWithoutUnconsumedProducerProse()
    {
        var state = await ArtifactProducerState();
        var producer = state.Catalog!.Capabilities.Single(capability => capability.Id == "allocate");
        producer.Description = "Each output has its own declared business identity.";
        for (var index = 0; index < 11; index++)
            producer.OutputSchema["properties"]!["port_" + index] = new JsonObject { ["type"] = "string" };
        state.Construction!.Compact!.CurrentStep = null;
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var context = PlanningCompactConstruction.ImplementationContext(state);
        var row = Assert.Single(context["interfaces"]!.AsArray(), item => item?["task"]?.ToString() == "make")!;
        Assert.Null(row["producers"]);
        Assert.Equal("description:allocate@v1:0", row["descriptionEvidence"]!.ToString());
        Assert.Equal(13, row["outputs"]!.AsArray().Count);
        Assert.Contains(producer.Description, context.ToJsonString(), StringComparison.Ordinal);
        var schema = PlanningCompactConstruction.ImplementationSchema(state);
        PlanningCompactConstruction.ConstrainSelectionEvidence(state, context, schema);
        Assert.Contains("schema:allocate@v1:/output/properties/port_10", schema.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Theory]
    [InlineData("selection")]
    [InlineData("draft")]
    [InlineData("discovery")]
    public void DecisionViewKeepsExplicitOriginalClausesAndWholeContinuations(string phase)
    {
        var state = Ready("/root");
        var compact = state.Construction!.Compact!;
        compact.Sources.AddRange([
            new() { Id = "other:0", Version = PlanningGraphCompiler.Fingerprint("Use the exact "), Text = "Use the exact ", Indexed = true },
            new() { Id = "other:1", Version = PlanningGraphCompiler.Fingerprint("approved branch."), Text = "approved branch.", ContinuationOf = "other:0", Indexed = true },
            new() { Id = "global:0", Version = PlanningGraphCompiler.Fingerprint("Keep all values."), Text = "Keep all values.", Indexed = true }
        ]);
        state.Requirements!.Outcomes.Add(new("req_1", "Use the exact approved branch."));
        state.Construction!.Requirements.Add(new() { Id = "req_1" });
        compact.RequirementSources["req_1"] = ["other:0", "other:1"];
        compact.GlobalSourceIds = ["global:0"];
        state.Construction!.Candidate = null;
        if (phase == "selection") compact.CurrentStep = null;
        PlanningConstruction.LoadEvidence(state, ["requirement:req_1"]);
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var context = phase switch
        {
            "selection" => PlanningCompactConstruction.ImplementationContext(state),
            "discovery" => PlanningCompactConstruction.DiscoveryContext(state),
            _ => Context(state, false)
        };
        Assert.Equal(phase == "selection" ? new[] { "req_0" } : ["req_0", "req_1"],
            context["requirements"]!.AsArray().Select(row => row!["id"]!.ToString()));
        var original = phase == "selection" ? Assert.Single(context["evidence"]!["requirement:req_1"]!.AsArray())! : context["requirements"]![1]!;
        Assert.Equal("Use the exact approved branch.", original["original"]!.ToString());
        Assert.Equal(new[] { "other:0", "other:1" }, original["sources"]!.AsArray().Select(row => row!["id"]!.ToString()));
        Assert.All(original["sources"]!.AsArray(), row => Assert.Null(row!["text"]));
        Assert.Equal("Keep all values.", Assert.Single(context["globalConstraints"]!.AsArray())!["text"]!.ToString());
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Fact]
    public void DecisionOriginalRowsPreserveMappedTextWhenRetainedDescriptionIsDifferent()
    {
        var state = Ready("/root");
        var original = state.Construction!.Compact!.Sources[0];
        state.Requirements!.Outcomes[0] = state.Requirements.Outcomes[0] with { Description = "A retained summary." };
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var rows = PlanningCompactConstruction.OriginalRequirementRows(state);
        Assert.Equal("A retained summary.", rows[0]!["original"]!.ToString());
        Assert.Equal(original.Text, rows[0]!["sources"]![0]!["text"]!.ToString());
        Assert.Equal(original.Version, rows[0]!["sources"]![0]!["version"]!.ToString());
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Theory]
    [InlineData(PlanningCompactConstruction.ImplementationPurpose)]
    [InlineData(PlanningCompactConstruction.DiscoveryPurpose)]
    [InlineData(PlanningConstruction.DraftPurpose)]
    [InlineData("replan")]
    public void DecisionAuthorKeepsUnrelatedSmallOriginalsBehindExactNavigation(string purpose)
    {
        var state = Ready("/root");
        AddDecisionRequirement(state, "req_1", "Keep the complete ", "original constraint.");
        AuthorAllowance(state, 128000);
        state.Construction!.Candidate = null;
        if (purpose == PlanningCompactConstruction.ImplementationPurpose) state.Construction!.Compact!.CurrentStep = null;
        var context = AuthorContext(state, purpose);
        var beforeState = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var request = AuthorRequest(state, purpose, context);
        Assert.Equal(new[] { "req_0" }, context["requirements"]!.AsArray().Select(row => row!["id"]!.ToString()));
        Assert.DoesNotContain("Keep the complete original constraint.", request.Prompt, StringComparison.Ordinal);
        Assert.Equal(1, context["omittedRequirementCount"]!.GetValue<int>());
        Assert.Equal("page:requirements:1", context["nextRequirements"]!.ToString());
        Assert.Equal(beforeState, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Theory]
    [InlineData(PlanningCompactConstruction.ImplementationPurpose)]
    [InlineData(PlanningCompactConstruction.DiscoveryPurpose)]
    [InlineData(PlanningConstruction.DraftPurpose)]
    [InlineData("replan")]
    public async Task DecisionAuthorBoundsWholeOriginalsAgainstThePreparedEnvelope(string purpose)
    {
        var state = await ArtifactProducerState();
        AddDecisionRequirement(state, "req_1", new string('x', 12000), " Exact final original.");
        AddDecisionRequirement(state, "req_2", "Keep the explicitly retrieved ", "complete original too.");
        var compact = state.Construction!.Compact!;
        compact.Sources.Add(new() { Id = "global:0", Version = "global-version", Text = "Preserve the exact global restriction.", Indexed = true });
        compact.GlobalSourceIds = ["global:0"];
        PlanningConstruction.LoadEvidence(state, ["requirement:req_2"]);
        AuthorAllowance(state, 128000);
        if (purpose == PlanningCompactConstruction.ImplementationPurpose) compact.CurrentStep = null;
        var context = AuthorContext(state, purpose);
        var allOriginals = context["requirements"]!.DeepClone();
        var originalInterfaces = context["interfaces"]!.DeepClone();
        var originalGlobals = context["globalConstraints"]!.DeepClone();
        var originalEvidence = context["evidence"]?.DeepClone();
        var full = AuthorRequest(state, purpose, context);
        var prepared = PlanningModelCalls.PrepareRequest(state, purpose, full.Prompt, full.StructuredOutputSchema!.AsObject(),
            state.Construction!.Limits.DraftOutputTokens);
        var limit = checked((int)PlanningRequestMeasurements.Measure(prepared, purpose, 128000).EstimatedInputTokens + 1);
        AuthorAllowance(state, limit);
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var bounded = AuthorRequest(state, purpose, context);
        Assert.Equal(new[] { "req_0", "req_2" }, context["requirements"]!.AsArray().Select(row => row!["id"]!.ToString()));
        Assert.True(JsonNode.DeepEquals(allOriginals[0], context["requirements"]![0]));
        Assert.True(JsonNode.DeepEquals(allOriginals[1], context["requirements"]![1]));
        Assert.Equal(2, context["requirements"]![1]!["sources"]!.AsArray().Count);
        Assert.True(JsonNode.DeepEquals(originalInterfaces, context["interfaces"]));
        Assert.True(JsonNode.DeepEquals(originalGlobals, context["globalConstraints"]));
        Assert.True(JsonNode.DeepEquals(originalEvidence, context["evidence"]));
        Assert.Equal(1, context["omittedRequirementCount"]!.GetValue<int>());
        Assert.Equal("page:requirements:0", context["requirementsDirectory"]!.ToString());
        Assert.Equal("page:requirements:1", context["nextRequirements"]!.ToString());
        Assert.Contains("page:requirements:1", bounded.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("source:req_1:0", bounded.StructuredOutputSchema.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(new string('x', 12000), bounded.Prompt, StringComparison.Ordinal);
        var measured = PlanningRequestMeasurements.Measure(PlanningModelCalls.PrepareRequest(state, purpose, bounded.Prompt,
            bounded.StructuredOutputSchema.AsObject(), state.Construction!.Limits.DraftOutputTokens), purpose, limit);
        PlannerFixture.ObserveInputBudget(measured, limit);
        Assert.Equal(measured.CompleteRequestBytes, measured.Components.Sum(component => component.SerializedBytes));
        Assert.Empty(PlanningContractValidation.ValidateSchema(bounded.StructuredOutputSchema.AsObject(), strict: true));
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DecisionTypedRepairInstallsOriginalsBeforeCompleteRequestBudgeting(bool bounded)
    {
        var state = await ArtifactProducerState();
        AddDecisionRequirement(state, "req_1", bounded ? new string('x', 12000) : "Keep this unassociated ", "original restriction.");
        AddDecisionRequirement(state, "req_2", "Keep the explicitly retrieved ", "whole original.");
        var compact = state.Construction!.Compact!;
        compact.Sources.Add(new() { Id = "global:0", Version = "global-version", Text = "Preserve the exact global restriction.", Indexed = true });
        compact.GlobalSourceIds = ["global:0"];
        PlanningConstruction.LoadEvidence(state, ["requirement:req_2"]);
        compact.CurrentStep!.Inputs = [TaskArtifactBindingTests.Reference("make", "handle")];
        state.Construction!.Candidate = PlanningConstruction.Apply(state, ArtifactConsumer("handle"));
        var authority = PlannerFixture.Clone(state);
        authority.Plan = authority.Construction!.Candidate!.Plan;
        authority.EditablePaths = ["/tasks/consume/inputs/location"];
        authority.RevisionScope = authority.EditablePaths!;
        AuthorAllowance(state, 128000);
        var full = PlanningConstruction.RepairRequest(state, authority);
        var fullContext = PlanningRepairPatch.RequestContext(full);
        Assert.True(PlanningRepairPatch.Issued(full.StructuredOutputSchema!.AsObject()));
        Assert.Equal(new[] { "req_0", "req_2" }, fullContext["requirements"]!.AsArray().Select(row => row!["id"]!.ToString()));
        Assert.Equal("/tasks/consume/inputs/location", Assert.Single(fullContext["repair"]!["slots"]!.AsArray())!["location"]!.ToString());
        Assert.NotEmpty(fullContext["interfaces"]![0]!["producers"]!.AsArray());
        var limit = 128000;
        if (bounded)
        {
            var prepared = PlanningModelCalls.PrepareRequest(state, "replan", full.Prompt, full.StructuredOutputSchema.AsObject(),
                state.Construction!.Limits.DraftOutputTokens);
            var fullMeasurement = PlanningRequestMeasurements.Measure(prepared, "replan", limit);
            limit = MinimumDecisionAllowance(state, "replan", current => PlanningConstruction.RepairRequest(current, authority));
            Assert.InRange(limit, 1, fullMeasurement.EstimatedInputTokens);
            AuthorAllowance(state, limit);
        }
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var request = PlanningConstruction.RepairRequest(state, authority);
        var context = PlanningRepairPatch.RequestContext(request);
        Assert.Equal(new[] { "req_0", "req_2" }, context["requirements"]!.AsArray().Select(row => row!["id"]!.ToString()));
        foreach (var key in new[] { "repair", "globalConstraints", "interfaces", "evidence" })
            Assert.True(key == "interfaces" && bounded
                ? JsonNode.DeepEquals(WithoutProducerOutputDirectories(fullContext[key]), WithoutProducerOutputDirectories(context[key]))
                : JsonNode.DeepEquals(fullContext[key], context[key]), key);
        for (var index = 0; index < context["requirements"]!.AsArray().Count; index++)
        {
            var expected = fullContext["requirements"]![index]!.DeepClone().AsObject();
            var actual = context["requirements"]![index]!;
            if (bounded && actual["acceptedProgress"] is null)
            {
                Assert.Equal(0, expected["acceptedProgress"]!["checkpointCount"]!.GetValue<int>());
                Assert.Empty(expected["acceptedProgress"]!["items"]!.AsArray());
                expected.Remove("acceptedProgress");
            }
            Assert.True(JsonNode.DeepEquals(expected, actual));
        }
        if (bounded)
        {
            Assert.Equal(1, context["omittedRequirementCount"]!.GetValue<int>());
            Assert.Equal("page:requirements:1", context["nextRequirements"]!.ToString());
            Assert.Contains("page:requirements:1", request.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
            Assert.DoesNotContain("source:req_1:0", request.StructuredOutputSchema.ToJsonString(), StringComparison.Ordinal);
        }
        else Assert.Equal(1, context["omittedRequirementCount"]!.GetValue<int>());
        var measured = PlanningRequestMeasurements.Measure(PlanningModelCalls.PrepareRequest(state, "replan", request.Prompt,
            request.StructuredOutputSchema!.AsObject(), state.Construction!.Limits.DraftOutputTokens), "replan", limit);
        PlannerFixture.ObserveInputBudget(measured, limit);
        Assert.Equal(measured.CompleteRequestBytes, measured.Components.Sum(component => component.SerializedBytes));
        Assert.Empty(PlanningContractValidation.ValidateSchema(request.StructuredOutputSchema.AsObject(), strict: true));
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));

        static JsonNode? WithoutProducerOutputDirectories(JsonNode? value)
        {
            var result = value?.DeepClone();
            foreach (var row in result?.AsArray() ?? [])
                foreach (var producer in row?["producers"] as JsonArray ?? [])
                    if (producer?["contract"] is JsonObject contract)
                        foreach (var key in new[] { "outputs", "outputCount", "outputsOmitted", "nextPorts" }) contract.Remove(key);
            return result;
        }
    }


    [Fact]
    public async Task DecisionAuthorRetainsIndivisibleGlobalsEvenWhenAdmissionMustStop()
    {
        var state = Ready("/root");
        state.Construction!.Candidate = null;
        AddDecisionRequirement(state, "req_1", new string('x', 12000));
        var compact = state.Construction!.Compact!;
        var global = new string('g', 60000) + " exact final global restriction.";
        compact.Sources.Add(new() { Id = "global:0", Version = "global-version", Text = global, Indexed = true });
        compact.GlobalSourceIds = ["global:0"];
        AuthorAllowance(state, 6000);
        var request = PlanningConstruction.DraftRequest(state, repair: false);
        Assert.Contains(global, request.Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('x', 12000), request.Prompt, StringComparison.Ordinal);
        var runtime = new TestRuntime();
        var exception = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => PlanningModelCalls.CallAsync(state, runtime,
            PlanningConstruction.DraftPurpose, request.Prompt, request.StructuredOutputSchema!.AsObject(), PlannerFixture.Ct));
        Assert.Equal("MODEL_INPUT_LIMIT", exception.Code);
        Assert.Empty(runtime.Calls);
        Assert.Null(state.PendingCall);
        Assert.Equal(0, state.ModelCalls);
        Assert.Equal(0, state.ReplanAttempts);
        Assert.Equal("rejected_before_dispatch", Assert.Single(state.RequestMeasurements!).Admission);
    }

    private static void AddDecisionRequirement(PlanningSession state, string id, params string[] parts)
    {
        var compact = state.Construction!.Compact!;
        var sourceIds = new List<string>();
        for (var index = 0; index < parts.Length; index++)
        {
            var sourceId = id + ":" + index;
            compact.Sources.Add(new() { Id = sourceId, Version = PlanningGraphCompiler.Fingerprint(parts[index]), Text = parts[index],
                ContinuationOf = index == 0 ? null : sourceIds[0], Indexed = true });
            sourceIds.Add(sourceId);
        }
        state.Requirements!.Outcomes.Add(new(id, string.Concat(parts)));
        state.Construction!.Requirements.Add(new() { Id = id });
        compact.RequirementSources[id] = sourceIds;
    }

    [Theory]
    [InlineData(PlanningCompactConstruction.ImplementationPurpose)]
    [InlineData(PlanningCompactConstruction.DiscoveryPurpose)]
    [InlineData(PlanningConstruction.DraftPurpose)]
    [InlineData("replan")]
    public void AuthorProgressSharingRestoresEveryOrderedRowAndPreservesEvidenceAuthority(string purpose)
    {
        var state = ProgressState();
        if (purpose == PlanningCompactConstruction.ImplementationPurpose)
        {
            state.Construction!.Compact!.CurrentStep = null;
            PlanningConstruction.LoadEvidence(state, ["requirement:req_1", "requirement:req_2"]);
        }
        else state.Construction!.Compact!.CurrentStep!.InputTaskIds = ["root_value"];
        var context = AuthorContext(state, purpose);
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var request = AuthorRequest(state, purpose, context);
        var displayed = PlanningRepairPatch.RequestContext(request);
        Assert.Contains("detailsPointer", displayed.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(context.ToJsonString(), RestoreProgress(displayed).ToJsonString());
        var addresses = ProgressAddresses(context);
        Assert.NotEmpty(addresses);
        Assert.True(addresses.SetEquals(ProgressAddresses(displayed)));
        var original = UnsharedRequest(request, context, purpose);
        Assert.Equal(original.StructuredOutputSchema!.ToJsonString(), request.StructuredOutputSchema!.ToJsonString());
        var prepared = PlanningModelCalls.PrepareRequest(state, purpose, request.Prompt, request.StructuredOutputSchema.AsObject(), state.Construction!.Limits.DraftOutputTokens, null, out var preparedAddresses);
        var prior = PlanningModelCalls.PrepareRequest(state, purpose, original.Prompt, original.StructuredOutputSchema.AsObject(), state.Construction!.Limits.DraftOutputTokens, null, out var priorAddresses);
        var measured = PlanningRequestMeasurements.Measure(prepared, purpose, 128000);
        var previous = PlanningRequestMeasurements.Measure(prior, purpose, 128000);
        Assert.True(measured.CompleteRequestBytes < previous.CompleteRequestBytes);
        Assert.True(measured.EstimatedInputTokens < previous.EstimatedInputTokens);
        var canonicalPrepared = CanonicalRequest(prepared, preparedAddresses, purpose);
        var canonicalPrior = CanonicalRequest(prior, priorAddresses, purpose);
        Assert.True(JsonNode.DeepEquals(canonicalPrior.StructuredOutputSchema, canonicalPrepared.StructuredOutputSchema));
        Assert.Equal(measured.CompleteRequestBytes, measured.Components.Sum(component => component.SerializedBytes));
        foreach (var envelope in new[] { canonicalPrepared, canonicalPrior }) { envelope.Prompt = ""; envelope.ClientRequestId = null; }
        Assert.Equal(JsonSerializer.Serialize(canonicalPrior, PlanningJsonContext.Default.LLMRequest), JsonSerializer.Serialize(canonicalPrepared, PlanningJsonContext.Default.LLMRequest));
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Fact]
    public void AuthorProgressSharingKeepsTheUncompressedFallbackAndUsesOnlyFinalViewPointers()
    {
        var state = ProgressState();
        state.Construction!.Compact!.CurrentStep!.RequirementIds = ["req_1", "req_2"];
        var purpose = PlanningCompactConstruction.DiscoveryPurpose;
        var fullContext = AuthorContext(state, purpose);
        var full = AuthorRequest(state, purpose, fullContext);
        var original = UnsharedRequest(full, fullContext, purpose);
        var prepared = PlanningModelCalls.PrepareRequest(state, purpose, original.Prompt, original.StructuredOutputSchema!.AsObject(), state.Construction!.Limits.DraftOutputTokens);
        var limit = checked((int)PlanningRequestMeasurements.Measure(prepared, purpose, 128000).EstimatedInputTokens - 1);
        var compactPrepared = PlanningModelCalls.PrepareRequest(state, purpose, full.Prompt, full.StructuredOutputSchema!.AsObject(), state.Construction!.Limits.DraftOutputTokens);
        Assert.True(PlanningRequestMeasurements.Measure(compactPrepared, purpose, 128000).EstimatedInputTokens < limit);
        AuthorAllowance(state, limit);
        var finalContext = AuthorContext(state, purpose);
        var request = AuthorRequest(state, purpose, finalContext);
        Assert.Equal(new[] { "req_1", "req_2" }, finalContext["requirements"]!.AsArray().Select(row => row!["id"]!.ToString()));
        Assert.Equal(1, finalContext["omittedRequirementCount"]!.GetValue<int>());
        var displayed = PlanningRepairPatch.RequestContext(request);
        Assert.Equal(finalContext.ToJsonString(), RestoreProgress(displayed).ToJsonString());
        Assert.Equal("/requirements/0/acceptedProgress/items/0", displayed["requirements"]![1]!["acceptedProgress"]!["items"]![0]!["detailsPointer"]!.ToString());
        Assert.Equal(UnsharedRequest(request, finalContext, purpose).StructuredOutputSchema!.ToJsonString(), request.StructuredOutputSchema!.ToJsonString());
        var addresses = ProgressAddresses(finalContext);
        Assert.NotEmpty(addresses);
        Assert.True(addresses.SetEquals(ProgressAddresses(displayed)));
    }

    [Fact]
    public void OversizedAuthoringContextSharesOnlyIdenticalOrderedCommitmentLists()
    {
        var list = new JsonArray(new JsonObject { ["operation"] = "first", ["reason"] = new string('漢', 80) },
            new JsonObject { ["operation"] = "second" });
        var rows = new JsonArray(
            new JsonObject { ["id"] = "first", ["commitments"] = list },
            new JsonObject { ["id"] = "same", ["commitments"] = list.DeepClone() },
            new JsonObject { ["id"] = "reordered", ["commitments"] = new JsonArray(list[1]!.DeepClone(), list[0]!.DeepClone()) },
            new JsonObject { ["id"] = "small", ["commitments"] = new JsonArray(1) },
            new JsonObject { ["id"] = "small-copy", ["commitments"] = new JsonArray(1) });
        var context = new JsonObject { ["requirements"] = rows };
        var originalBytes = Encoding.UTF8.GetByteCount(PlanningJsonTransport.Prompt(context));
        PlanningCompactConstruction.CompactAuthoringNavigation(context);
        Assert.Equal("/requirements/0/commitments", rows[1]!["commitmentsPointer"]!.GetValue<string>());
        Assert.Null(rows[1]!["commitments"]);
        Assert.Same(list, rows[0]!["commitments"]);
        Assert.Equal("second", rows[2]!["commitments"]![0]!["operation"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(rows[3]!["commitments"], rows[4]!["commitments"]));
        Assert.True(Encoding.UTF8.GetByteCount(PlanningJsonTransport.Prompt(context)) < originalBytes);
        var once = context.ToJsonString();
        PlanningCompactConstruction.CompactAuthoringNavigation(context);
        Assert.Equal(once, context.ToJsonString());
    }

    [Fact]
    public void ProgressSharingDoesNotMergeDifferentViewsOrMakeReferencesWithoutByteSavings()
    {
        var context = PlanningCompactConstruction.OriginalRequirementRows(ProgressState());
        context[1]!["acceptedProgress"]!["items"]![0]!["scopeOpen"] = false;
        var root = new JsonObject { ["requirements"] = context };
        var before = root.ToJsonString();
        var displayed = PlanningCompactConstruction.CompactAcceptedProgressContext(root);
        Assert.Null(displayed["requirements"]![1]!["acceptedProgress"]!["items"]![0]!["detailsPointer"]);
        Assert.NotNull(displayed["requirements"]![2]!["acceptedProgress"]!["items"]![0]!["detailsPointer"]);
        Assert.Equal(before, RestoreProgress(displayed).ToJsonString());
        Assert.Equal(before, root.ToJsonString());
        Assert.Equal(displayed.ToJsonString(), PlanningCompactConstruction.CompactAcceptedProgressContext(displayed).ToJsonString());
        var reordered = root.DeepClone().AsObject();
        var row = reordered["requirements"]![1]!["acceptedProgress"]!["items"]![0]!.AsObject();
        row["scopeOpen"] = true;
        var sequence = row["sequence"]!.DeepClone(); row.Remove("sequence"); row["sequence"] = sequence;
        Assert.Null(PlanningCompactConstruction.CompactAcceptedProgressContext(reordered)["requirements"]![1]!["acceptedProgress"]!["items"]![0]!["detailsPointer"]);
        var small = JsonNode.Parse("""{"requirements":[{"acceptedProgress":{"items":[{"sequence":1,"evidence":"x"},{"sequence":1,"evidence":"x"}]}}]}""")!.AsObject();
        Assert.Same(small, PlanningCompactConstruction.CompactAcceptedProgressContext(small));
        var unicode = new JsonObject { ["sequence"] = 1, ["evidence"] = "x", ["label"] = new string('漢', 16) };
        var reference = new JsonObject { ["sequence"] = 1, ["evidence"] = "x", ["detailsPointer"] = "/requirements/0/acceptedProgress/items/0" };
        Assert.True(Encoding.UTF8.GetByteCount(unicode.ToJsonString()) > Encoding.UTF8.GetByteCount(reference.ToJsonString()));
        Assert.True(Encoding.UTF8.GetByteCount(PlanningJsonTransport.Prompt(unicode)) < Encoding.UTF8.GetByteCount(PlanningJsonTransport.Prompt(reference)));
        small["requirements"]![0]!["acceptedProgress"]!["items"] = new JsonArray(unicode.DeepClone(), unicode.DeepClone());
        Assert.Same(small, PlanningCompactConstruction.CompactAcceptedProgressContext(small));
    }


    [Fact]
    public void NonAuthoringTransportDoesNotApplyAuthorProgressSharing()
    {
        var state = ProgressState();
        var context = AuthorContext(state, PlanningConstruction.DraftPurpose);
        var before = context.ToJsonString();
        var schema = PlanningSchemas.Object(("verdict", PlanningSchemas.String()));
        var expected = PlanningCompactConstruction.Request("Exact non-authoring instructions.", context, schema, PlanningConstruction.LocalPurpose);
        var actual = PlanningCompactConstruction.Request(state, "Exact non-authoring instructions.", context, schema, PlanningConstruction.LocalPurpose);
        Assert.Equal(JsonSerializer.Serialize(expected, PlanningJsonContext.Default.LLMRequest), JsonSerializer.Serialize(actual, PlanningJsonContext.Default.LLMRequest));
        Assert.Equal(before, context.ToJsonString());
    }


    private static PlanningSession ProgressState()
    {
        var state = Ready("/root");
        AddDecisionRequirement(state, "req_1", "Keep the exact Unicode original ", "漢字 and ordered values.");
        AddDecisionRequirement(state, "req_2", "Keep the cleanup and permission boundary unchanged.");
        state.Construction!.Checkpoints = [new() { Sequence = 1, Step = new() { Scope = "/root" },
            TaskIds = ["root_value", "container"], RequirementIds = ["req_0", "req_1", "req_2"] }];
        foreach (var requirement in state.Construction!.Requirements) requirement.Checkpoints = [1];
        state.Construction!.Candidate = null;
        AuthorAllowance(state, 128000);
        return state;
    }

    private static LLMRequest UnsharedRequest(LLMRequest request, JsonObject context, string purpose) => PlanningCompactConstruction.Request(
        request.Prompt[..request.Prompt.LastIndexOf('\n')], context, request.StructuredOutputSchema!.DeepClone().AsObject(), purpose);

    private static HashSet<string> ProgressAddresses(JsonObject context) => PlanningCompactConstruction.NavigationEvidence(
        context["requirements"]!.AsArray().Select(row => row?["acceptedProgress"]));

    private static JsonObject RestoreProgress(JsonObject context)
    {
        var restored = context.DeepClone().AsObject();
        foreach (var requirement in restored["requirements"]!.AsArray())
        {
            var items = requirement!["acceptedProgress"]?["items"] as JsonArray ?? [];
            for (var index = 0; index < items.Count; index++)
            {
                if (items[index]?["detailsPointer"] is not { } pointer) continue;
                JsonNode target = context;
                foreach (var segment in pointer.ToString().Split('/').Skip(1))
                    target = target is JsonArray array ? array[int.Parse(segment, System.Globalization.CultureInfo.InvariantCulture)]! : target[segment]!;
                Assert.Null(target["detailsPointer"]);
                Assert.Equal(items[index]!["sequence"]!.ToJsonString(), target["sequence"]!.ToJsonString());
                Assert.Equal(items[index]!["evidence"]!.ToJsonString(), target["evidence"]!.ToJsonString());
                items[index] = target.DeepClone();
            }
        }
        return restored;
    }

    private static void AuthorAllowance(PlanningSession state, int maximum)
    {
        state.Request.Generation.MaxInputTokensPerRequest = maximum;
        foreach (var phase in new[] { "navigation", "draft", "review" })
        {
            var settings = state.Request.Options["construction_limits"]!["phasePolicy"]![phase]!;
            settings["maxInputTokens"] = maximum;
            settings["targetInputTokens"] = maximum;
        }
    }

    private static int MinimumDecisionAllowance(PlanningSession state, string purpose, Func<PlanningSession, LLMRequest> build)
    {
        // Derive a fitting mandatory core on a clone. A one-token reduction of
        // the full request can now be satisfied by optional directory paging.
        var probe = PlannerFixture.Clone(state);
        AuthorAllowance(probe, 512);
        var request = build(probe);
        var prepared = PlanningModelCalls.PrepareRequest(probe, purpose, request.Prompt, request.StructuredOutputSchema!.AsObject(),
            probe.Construction!.Limits.DraftOutputTokens);
        return checked((int)PlanningRequestMeasurements.Measure(prepared, purpose, 512).EstimatedInputTokens + 1);
    }

    private static JsonObject AuthorContext(PlanningSession state, string purpose) => purpose switch
    {
        PlanningCompactConstruction.ImplementationPurpose => PlanningCompactConstruction.ImplementationContext(state),
        PlanningCompactConstruction.DiscoveryPurpose => PlanningCompactConstruction.DiscoveryContext(state),
        _ => Context(state, review: false)
    };

    private static LLMRequest AuthorRequest(PlanningSession state, string purpose, JsonObject context) => PlanningCompactConstruction.Request(
        state, purpose switch
        {
            PlanningCompactConstruction.ImplementationPurpose => PlanningCompactConstruction.ImplementationGuidance(state),
            PlanningCompactConstruction.DiscoveryPurpose => PlanningCompactConstruction.DiscoveryGuidance(state),
            _ => PlanningCompactConstruction.DraftGuidance(state)
        }, context, purpose switch
        {
            PlanningCompactConstruction.ImplementationPurpose => PlanningCompactConstruction.ImplementationSchema(state),
            PlanningCompactConstruction.DiscoveryPurpose => PlanningCompactConstruction.DiscoverySchema(state),
            _ => PlanningCompactConstruction.DraftSchema(state)
        }, purpose);


    [Fact]
    public async Task DecisionViewDoesNotTreatProducerLiteralsAsEvidenceAddresses()
    {
        var state = await ArtifactProducerState();
        state.Plan!.Root.Tasks[0].Objective = "schema:forged@v1:/output";
        var context = Context(state, false);
        var producer = Assert.Single(context["interfaces"]![0]!["producers"]!.AsArray())!;
        producer["task"]!["inputs"] = new JsonArray(new JsonObject
        { ["name"] = "producers", ["value"] = new JsonObject { ["kind"] = "string", ["text"] = "description:forged@v1:0" } });
        var links = PlanningCompactConstruction.NavigationEvidence([context["interfaces"]]);
        Assert.DoesNotContain("schema:forged@v1:/output", links);
        Assert.DoesNotContain("description:forged@v1:0", links);
        Assert.Contains("description:allocate@v1:0", links);
    }

    [Fact]
    public async Task DecisionProducerClosureRetainsReferencesCoupledAncestorsAndBothSelectedPortsOnce()
    {
        var state = await ArtifactProducerState();
        var capability = state.Catalog!.Capabilities.Single(value => value.Id == "allocate");
        capability.ArtifactContract = null;
        capability.OutputSchema = JsonNode.Parse("""
            {"type":"object","properties":{"handle":{"$ref":"#/$defs/exact"},"display":{"type":["string","null"]}},
            "required":["handle"],"dependentRequired":{"handle":["display"]},
            "$defs":{"exact":{"type":"string","pattern":"^exact-[0-9]+$"}}}
            """)!.AsObject();
        var context = new JsonObject { ["interfaces"] = new JsonArray(new JsonObject
        {
            ["binding"] = PlanningConstruction.Node(TaskArtifactBindingTests.Reference("make", "handle"), PlanningJsonContext.Default.TaskValue)
        }, new JsonObject
        {
            ["binding"] = PlanningConstruction.Node(TaskArtifactBindingTests.Reference("make", "display"), PlanningJsonContext.Default.TaskValue)
        }) };
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        PlanningCompactConstruction.AddDecisionContext(state, context);
        var producer = Assert.Single(context["interfaces"]![0]!["producers"]!.AsArray())!;
        Assert.Null(context["interfaces"]![1]!["producers"]);
        RestoreEmbeddedSchemaMetadata(producer["contract"]!.AsObject());
        var selected = producer["contract"]!["selectedOutputs"]!.AsArray();
        Assert.Equal(2, selected.Count);
        var handle = Assert.Single(selected, node => node!["pointer"]!.ToString() == "/output/properties/handle")!;
        Assert.True(JsonNode.DeepEquals(capability.OutputSchema["properties"]!["handle"], handle["schema"]));
        Assert.True(JsonNode.DeepEquals(capability.OutputSchema["$defs"]!["exact"], handle["referenceClosure"]!["$defs"]!["exact"]));
        Assert.True(JsonNode.DeepEquals(capability.OutputSchema, handle["ancestors"]![0]!["constraints"]));
        Assert.Contains(context["requirements"]!.AsArray(), row => row?["id"]?.ToString() == "req_0");
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Fact]
    public async Task DeliveryDraftKeepsSinglePageOperationPortNamesWhenPagingTheirSchemas()
    {
        var state = await ArtifactProducerState();
        var operation = state.Catalog!.Capabilities.Single(value => value.Id == "inspect");
        operation.OutputSchema = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject {
            ["receipt"] = new JsonObject { ["type"] = "string" }, ["bytes"] = new JsonObject { ["type"] = "integer" } } };
        state.Construction!.Compact!.CurrentStep!.OutputNames = ["delivery"];
        AuthorAllowance(state, 128000);
        state.Request.Options["construction_limits"]!["phasePolicy"]!["draft"]!["targetInputTokens"] = 512;

        var request = PlanningConstruction.DraftRequest(PlannerFixture.Clone(state), repair: false);
        var view = Assert.Single(PlanningRepairPatch.RequestContext(request)["operations"]!.AsArray())!;
        Assert.Empty(view["outputs"]!.AsArray());
        var names = view["outputNames"]!.AsArray().Select(name => name!.ToString()).ToArray();
        PlanningConstruction.LoadEvidence(state, [view["outputDirectory"]!.ToString()]);
        var exact = state.Construction.Evidence![view["outputDirectory"]!.ToString()]!["items"]!.AsArray();
        Assert.Equal(exact.Select(row => row!["name"]!.ToString()), names);
        Assert.Equal(2, names.Length);
    }

    [Fact]
    public async Task SelectedOperationOutputNavigationRetainsCompletePortIdentitiesInDecisionView()
    {
        var state = await ArtifactProducerState();
        var operation = state.Catalog!.Capabilities.Single(value => value.Id == "inspect");
        operation.OutputSchema = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
        for (var index = 0; index < 13; index++)
            operation.OutputSchema["properties"]!["port_" + index] = new JsonObject { ["type"] = "string" };
        var context = Context(state, false);
        var view = Assert.Single(context["operations"]!.AsArray())!;
        Assert.Equal(13, view["outputs"]!.AsArray().Count);
        Assert.Null(view["outputsOmitted"]);
        Assert.Equal("port-page:inspect@v1:/output:0", view["outputDirectory"]!.ToString());
        PlanningConstruction.LoadEvidence(state, [view["outputDirectory"]!.ToString()]);
        var page = state.Construction!.Evidence![view["outputDirectory"]!.ToString()]!;
        Assert.Equal(8, page["items"]!.AsArray().Count);
        Assert.Equal("port-page:inspect@v1:/output:8", page["next"]!.ToString());
    }

    [Fact]
    public async Task IndivisibleProducerSemanticsStopAtExistingAdmissionInsteadOfTruncating()
    {
        var state = await ArtifactProducerState();
        var producer = state.Catalog!.Capabilities.Single(value => value.Id == "allocate");
        producer.Description = new string('x', 200000) + " exact final restriction.";
        var request = PlanningConstruction.DraftRequest(state, repair: false);
        Assert.Contains(producer.Description, request.Prompt, StringComparison.Ordinal);
        var runtime = new TestRuntime();
        var exception = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => PlanningModelCalls.CallAsync(state, runtime,
            PlanningConstruction.DraftPurpose, request.Prompt, request.StructuredOutputSchema!.AsObject(), PlannerFixture.Ct));
        Assert.Equal("MODEL_INPUT_LIMIT", exception.Code);
        Assert.Empty(runtime.Calls);
        Assert.Null(state.PendingCall);
        Assert.Equal(0, state.ModelCalls);
        Assert.Equal(0, state.ReplanAttempts);
    }

    [Fact]
    public void BusinessReviewKeepsOriginalMeaningWhileTechnicalSchemasRemainRetrievable()
    {
        var state = OperationState("/root"); var capability = Assert.Single(state.Catalog!.Capabilities);
        capability.Description = string.Concat(Enumerable.Repeat("The target names the exact entity and never its related container. ", 50));
        capability.InputSchema["properties"]!["target"]!["description"] = "Preserve the complete supplied target identity.";
        var context = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, false).Context;
        Assert.Equal(capability.Description, context["actions"]![0]!["meaning"]!.ToString());
        Assert.Contains("Preserve the complete supplied target identity.", context.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("inputSchema", context.ToJsonString(), StringComparison.Ordinal);
        PlanningConstruction.LoadEvidence(state, ["description:create_resource@v1:0"]);
        Assert.StartsWith(state.Construction!.Evidence!["description:create_resource@v1:0"]!["text"]!.ToString(), capability.Description, StringComparison.Ordinal);
        Assert.Equal(capability.Description, HybridWorkflowPlanner.CreateConstructionReviewRequest(state, false).Context["actions"]![0]!["meaning"]!.ToString());
    }


    [Fact]
    public async Task ExplicitRevisionRetainsOnlyAuthorizedTasksBoundInputClosures()
    {
        var state = OperationState("/root");
        var capability = Assert.Single(state.Catalog!.Capabilities);
        var revisionSchema = new JsonObject
        {
            ["type"] = "string", ["enum"] = new JsonArray("head", "release"),
            ["description"] = string.Concat(Enumerable.Repeat("This value selects the exact original revision. ", 30))
        };
        capability.InputSchema["properties"]!["revision"] = revisionSchema.DeepClone();
        capability.InputSchema["properties"]!["unrelated"] = new JsonObject { ["type"] = "string" };
        state.Plan!.Root.Tasks.Single(task => task.Id == "accepted_operation").Inputs.Add(new("revision", new() { Kind = "string", Text = "release" }));
        state.Plan.Root.Tasks.Add(new()
        {
            Id = "independent_operation", Kind = "operation", Operation = capability.Id, Objective = "Keep the independent resource unchanged.",
            Inputs = [new("target", new() { Kind = "string", Text = "workspace/independent" }),
                new("unrelated", new() { Kind = "string", Text = "unchanged" })]
        });
        const string path = "/tasks/accepted_operation/inputs/revision";
        var runtime = new TestRuntime();
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new()
        {
            Kind = "revise", ExpectedRevision = state.Revision, ArtifactHash = state.ComputeArtifactHash(), PreserveRequirements = true,
            EditablePaths = [path], Text = "Correct only the accepted operation's revision argument to head."
        }, runtime, PlannerFixture.Ct);
        Assert.Empty(runtime.Calls);
        Assert.Equal([path], state.Construction!.Candidate!.AuthorizedPaths);
        Assert.Empty(state.Construction!.Candidate.Extension.Tasks);
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var author = Assert.Single(PlanningCompactConstruction.ContractViews(state))!;
        var review = Assert.Single(PlanningCompactConstruction.ContractViews(state, useCandidate: true))!;
        Assert.Null(author["inputSchema"]!["properties"]!["unrelated"]);
        {
            Assert.True(JsonNode.DeepEquals(revisionSchema, author["inputSchema"]!["properties"]!["revision"]));
            Assert.Contains(review["boundInputs"]!.AsArray(), input => input!["name"]!.ToString() == "revision");
        }
        var authority = PlannerFixture.Clone(state);
        authority.Plan = authority.Construction!.Candidate!.Plan;
        authority.EditablePaths = authority.Construction!.Candidate.AuthorizedPaths;
        authority.RevisionScope = authority.EditablePaths!;
        var repair = PlanningConstruction.RepairRequest(state, authority);
        Assert.True(PlanningRepairPatch.Issued(repair.StructuredOutputSchema!.AsObject()));
        Assert.Equal(path, Assert.Single(PlanningRepairPatch.RequestContext(repair)["repair"]!["slots"]!.AsArray())!["location"]!.ToString());
        Assert.Equal("null", repair.StructuredOutputSchema["properties"]!["reselectStep"]!["type"]!.ToString());
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Fact]
    public async Task SelectedProducerPortsDistinguishSameTypeArtifactBindingsBeforeDrafting()
    {
        var state = await ArtifactProducerState();
        var baseline = PlanningConstruction.Hash(state.Plan);
        var retained = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var context = Context(state, false);
        var producer = Assert.Single(context["taskEvidence"]!["items"]!.AsArray(), row => row?["task"]?.ToString() == "make")!;
        Assert.Equal("handle", Assert.Single(producer["produces"]!.AsArray())!["port"]!.ToString());
        Assert.Equal("resource", producer["produces"]![0]!["kind"]!.ToString());
        Assert.Equal("v1", producer["operationVersion"]!.ToString());
        Assert.Equal(64, producer["contractHash"]!.ToString().Length);
        Assert.Equal("string", Assert.Single(context["interfaces"]!.AsArray())!["schema"]!["type"]!.ToString());
        var request = ArtifactDraftRequest(state);
        Assert.Contains("\"produces\"", request.Prompt, StringComparison.Ordinal);
        Assert.Contains(producer["outputDirectory"]!.ToString(), request.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(retained, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));

        var wrong = PlanningConstruction.Apply(state, ArtifactConsumer("display"));
        Assert.Contains(TaskPlanCompiler.ValidateConstruction(wrong.Plan, state.Catalog!, state.Request,
            wrong.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics, diagnostic => diagnostic.Code == "TASK_ARTIFACT_BINDING");
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        Assert.Empty(state.Construction!.Checkpoints);
        var correct = PlanningConstruction.Apply(state, ArtifactConsumer("handle"));
        Assert.Empty(TaskPlanCompiler.ValidateConstruction(correct.Plan, state.Catalog!, state.Request,
            correct.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics);
        Assert.Null(correct.AuthorizedPaths);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
    }

    [Fact]
    public async Task ProducerOutputPagesAndExactSchemaRemainReadOnlyAndDoNotExpandDraftGrammar()
    {
        var state = await ArtifactProducerState();
        var before = ArtifactDraftRequest(state).StructuredOutputSchema!.DeepClone().AsObject();
        var step = state.Construction!.Compact!.CurrentStep!;
        var stepBefore = JsonSerializer.Serialize(step, PlanningJsonContext.Default.PlanningConstructionStep);
        var context = Context(state, false);
        var address = context["taskEvidence"]!["items"]![0]!["outputDirectory"]!.ToString();
        PlanningConstruction.LoadEvidence(state, [address]);
        var page = state.Construction!.Evidence![address]!;
        Assert.Equal("handle", Assert.Single(page["produces"]!.AsArray())!["port"]!.ToString());
        var schemaAddress = Assert.Single(page["items"]!.AsArray(), row => row?["name"]?.ToString() == "handle")!["schema"]!.ToString();
        Assert.Contains(schemaAddress, ArtifactDraftRequest(state).StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        PlanningConstruction.LoadEvidence(state, [schemaAddress]);
        Assert.Equal("string", state.Construction!.Evidence[schemaAddress]!["schema"]!["type"]!.ToString());
        Assert.Equal(stepBefore, JsonSerializer.Serialize(state.Construction!.Compact!.CurrentStep, PlanningJsonContext.Default.PlanningConstructionStep));
        Assert.Empty(state.Construction!.Compact!.CurrentStep!.SchemaPointers);
        var after = ArtifactDraftRequest(state).StructuredOutputSchema!.DeepClone().AsObject();
        // Evidence and suspension navigation reflect the supplied originals;
        // the executable extension grammar and its definitions must not grow.
        foreach (var name in new[] { "evidenceRequests", "reselectStep" })
        { before["properties"]!.AsObject().Remove(name); after["properties"]!.AsObject().Remove(name); }
        Assert.Equal(before.ToJsonString(), after.ToJsonString());
        Assert.Empty(state.Construction!.Compact!.PendingCommitments);
        Assert.Empty(state.Construction!.Checkpoints);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalConsumersRetainOriginalProducerMeaningAndExactDescriptionPages(bool review)
    {
        var state = await ArtifactProducerState(); var producer = state.Catalog!.Capabilities.Single(capability => capability.Id == "allocate");
        producer.ArtifactContract = null;
        producer.Description = string.Concat(Enumerable.Repeat("The display port is a label; preserve the original payload's exact acquisition mode. ", 50));
        if (review) state.Construction!.Candidate = PlanningConstruction.Apply(state, new() { RequirementIds = ["req_0"], Tasks = [new() { Id = "consume", Kind = "transform", Mode = "interpret", Objective = "Interpret the original label.",
            Inputs = [new("observed", TaskArtifactBindingTests.Reference("make", "display"))], ResultType = new() { Kind = "object", Fields = [new() { Name = "result", Type = new() { Kind = "string" } }] } }] });
        var step = state.Construction!.Compact!.CurrentStep!; step.Kind = "transform"; step.OperationIds.Clear();
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var request = review ? HybridWorkflowPlanner.CreateConstructionReviewRequest(state, false).Request : PlanningConstruction.DraftRequest(state, false);
        Assert.Contains(producer.Description, request.Prompt, StringComparison.Ordinal);
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        var collected = new StringBuilder(); string? address = "description:allocate@v1:0";
        while (address is not null)
        {
            var page = PlanningCompactConstruction.LoadContractEvidence(state, address)!;
            Assert.Equal("v1", page["version"]!.ToString());
            Assert.Equal(PlanningGraphCompiler.Fingerprint(producer.Description), page["descriptionHash"]!.ToString());
            collected.Append(page["text"]!.ToString()); address = page["next"]?.ToString();
        }
        Assert.Equal(producer.Description, collected.ToString()); Assert.Equal(0, state.ModelCalls); Assert.Equal(0, state.ReplanAttempts);
    }


    [Theory]
    [InlineData(19)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(100)]
    public async Task SelectionTypedPortsUseExistingExactPages(int count)
    {
        var state = await PagedSelectionState(count);
        var saved = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var context = PlanningCompactConstruction.ImplementationContext(state);
        var raw = AuthorRequest(state, PlanningCompactConstruction.ImplementationPurpose, context);
        var presented = JsonNode.Parse(raw.Prompt[(raw.Prompt.LastIndexOf('\n') + 1)..])!.AsObject();
        var full = Assert.Single(context["interfaces"]!.AsArray(), node => node?["task"]?.ToString() == "make")!;
        var row = Assert.Single(presented["interfaces"]!.AsArray(), node => node?["task"]?.ToString() == "make")!;
        Assert.Equal(count, full["outputs"]!.AsArray().Count);
        var originalSchema = PlanningCompactConstruction.ImplementationSchema(state);
        PlanningCompactConstruction.ConstrainSelectionEvidence(state, context, originalSchema);
        var original = PlanningCompactConstruction.Request(PlanningCompactConstruction.ImplementationGuidance(state), context, originalSchema,
            PlanningCompactConstruction.ImplementationPurpose);
        if (count <= 8)
        {
            Assert.Equal(JsonSerializer.Serialize(original, PlanningJsonContext.Default.LLMRequest), JsonSerializer.Serialize(raw, PlanningJsonContext.Default.LLMRequest));
            Assert.Null(row["outputCount"]); Assert.Null(row["next"]);
        }
        else
        {
            Assert.Equal(8, row["outputs"]!.AsArray().Count); Assert.Equal(count, row["outputCount"]!.GetValue<int>());
            Assert.Equal("port-page:allocate@v1:/output:8", row["next"]!.ToString());
            Assert.StartsWith("page:task-ports:", row["nextPorts"]!.ToString(), StringComparison.Ordinal);
            var addresses = PlanningCompactConstruction.NavigationEvidence([context["interfaces"]]);
            Assert.NotEmpty(addresses);
            var displayedAddresses = PlanningCompactConstruction.NavigationEvidence([presented["interfaces"]]);
            foreach (var address in addresses.Append(row["next"]!.ToString()))
            {
                var findings = PlanningContractValidation.ValidateInstanceFindings(new JsonArray(address), raw.StructuredOutputSchema!["properties"]!["evidenceRequests"]!);
                if (!displayedAddresses.Contains(address)) Assert.NotEmpty(findings);
                else Assert.Empty(findings);
            }
            // Exact producer-port domains now follow the displayed page too;
            // undisplayed ports cannot remain in the response grammar.
            var expectedSchema = PlanningCompactConstruction.Request(PlanningCompactConstruction.ImplementationGuidance(state), presented,
                PlanningCompactConstruction.ImplementationSchema(state, presented), PlanningCompactConstruction.ImplementationPurpose).StructuredOutputSchema!.DeepClone();
            expectedSchema["properties"]!["evidenceRequests"] = raw.StructuredOutputSchema!["properties"]!["evidenceRequests"]!.DeepClone();
            Assert.True(JsonNode.DeepEquals(expectedSchema, raw.StructuredOutputSchema));
            row["outputs"] = full["outputs"]!.DeepClone(); row.AsObject().Remove("outputCount"); row.AsObject().Remove("next");
            Assert.True(JsonNode.DeepEquals(context, presented));
            var rows = new JsonArray(); string? addressNext = full["outputDirectory"]!.ToString();
            while (addressNext is not null)
            {
                var page = PlanningCompactConstruction.LoadContractEvidence(state, addressNext)!;
                Assert.Equal(count, page["total"]!.GetValue<int>()); Assert.Equal(full["contractHash"]!.ToString(), page["hash"]!.ToString());
                foreach (var item in page["items"]!.AsArray()) rows.Add((JsonNode)item!.DeepClone());
                addressNext = page["next"]?.ToString();
            }
            Assert.True(JsonNode.DeepEquals(full["outputs"], rows));
            if (count == 19) Assert.Contains("null", Assert.Single(rows, item => item?["name"]?.ToString() == "port_08")!["type"]!.ToJsonString(), StringComparison.Ordinal);
            foreach (var invalid in new[] { "port-page:allocate@old:/output:8", "port-page:allocate@v1:/output:999" })
                Assert.Throws<PlanningResponseException>(() => PlanningCompactConstruction.LoadContractEvidence(state, invalid));
        }
        Assert.Equal(saved, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Theory]
    [InlineData(19)]
    [InlineData(36)]
    [InlineData(80)]
    public async Task BoundArgumentFieldPathStartsFromAnOfferedProducerAndRestoresOrdinaryFieldOrder(int count)
    {
        var state = await PagedSelectionState(count);
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        var request = AuthorRequest(state, PlanningCompactConstruction.ImplementationPurpose, PlanningCompactConstruction.ImplementationContext(state));
        var schema = request.StructuredOutputSchema!.AsObject();
        Assert.Contains("\"fields\"", schema.ToJsonString());
        var path = JsonNode.Parse("""
            {"kind":"fields","from":{"kind":"output","source":"make","port":null},"path":["port_08","pages"]}
            """)!;
        var expanded = PlanningCompactConstruction.ExpandSelectionInput(path);
        Assert.Equal("field", expanded["kind"]!.ToString());
        Assert.Equal("pages", expanded["port"]!.ToString());
        var first = expanded["items"]![0]!;
        Assert.Equal("port_08", first["port"]!.ToString());
        Assert.True(JsonNode.DeepEquals(path["from"], first["items"]![0]));
        Assert.Same(expanded, PlanningCompactConstruction.ExpandSelectionInput(expanded));
        var branch = PlanningSchemaReferences.Walk(schema, "", 0).Select(pair => pair.Schema)
            .First(node => node["properties"]?["kind"]?["enum"]?[0]?.ToString() == "fields");
        var grammar = branch.DeepClone().AsObject();
        grammar["$defs"] = schema["$defs"]?.DeepClone();
        Assert.Empty(PlanningContractValidation.ValidateInstance(path, grammar));
        path["path"]![0] = "unknown_sibling";
        var invalid = PlanningContractValidation.ValidateInstance(path, grammar);
        if (count == 80) Assert.Empty(invalid); // General syntax defers open vocabulary to the compiler.
        else Assert.NotEmpty(invalid);
        path["path"]![0] = "port_08";
        path["from"]!["source"] = "future";
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(path, grammar));
        path["from"] = expanded;
        Assert.NotEmpty(PlanningContractValidation.ValidateInstance(path, grammar));
    }

    [Fact]
    public async Task BoundArgumentNavigationPresentsTwoPortsAndReachesEveryRemainingField()
    {
        var state = await PagedSelectionState(19);
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        var context = PlanningCompactConstruction.ImplementationContext(state);
        var raw = AuthorRequest(state, PlanningCompactConstruction.ImplementationPurpose, context);
        var presented = PlanningRepairPatch.RequestContext(raw);
        var row = presented["interfaces"]!.AsArray().Single(node => node?["task"]?.ToString() == "make")!;
        var visible = row["outputs"]!.AsArray().Select(p => p!["name"]!.ToString()).ToList();
        Assert.Equal(2, visible.Count);
        var next = row["next"]!.ToString();
        Assert.Contains(next, raw.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        while (next is not null)
        {
            var page = PlanningCompactConstruction.LoadContractEvidence(state, next, recordSchemaSelection: false)!;
            visible.AddRange(page["items"]!.AsArray().Select(p => p!["name"]!.ToString()));
            next = page["next"]?.ToString();
        }
        var original = context["interfaces"]!.AsArray().Single(node => node?["task"]?.ToString() == "make")!;
        Assert.Equal(19, visible.Count);
        Assert.Equal(original["outputs"]!.AsArray().Select(p => p!["name"]!.ToString()), visible);
    }

    [Fact]
    public async Task SelectionTypedPageReadAdmitsTheCompleteFollowupAtomically()
    {
        var state = await PagedSelectionState(19);
        const string address = "port-page:allocate@v1:/output:8";
        static LLMRequest Followup(PlanningSession value)
        {
            var raw = AuthorRequest(value, PlanningCompactConstruction.ImplementationPurpose, PlanningCompactConstruction.ImplementationContext(value));
            return PlanningModelCalls.PrepareRequest(value, PlanningCompactConstruction.ImplementationPurpose, raw.Prompt,
                raw.StructuredOutputSchema!.AsObject(), value.Construction!.Limits.DraftOutputTokens);
        }
        var request = Followup(state);
        var canonical = AuthorRequest(state, PlanningCompactConstruction.ImplementationPurpose, PlanningCompactConstruction.ImplementationContext(state));
        Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(new JsonArray(address), canonical.StructuredOutputSchema!["properties"]!["evidenceRequests"]!));
        var admitted = PlannerFixture.Clone(state);
        PlanningConstruction.LoadEvidence(admitted, [address], followup: Followup, purpose: PlanningCompactConstruction.ImplementationPurpose);
        var displayed = PlanningRepairPatch.RequestContext(AuthorRequest(admitted, PlanningCompactConstruction.ImplementationPurpose,
            PlanningCompactConstruction.ImplementationContext(admitted)));
        Assert.True(JsonNode.DeepEquals(admitted.Construction!.Evidence![address], displayed["evidence"]![address]));
        var complete = Followup(admitted);
        AuthorAllowance(state, checked((int)PlanningRequestMeasurements.Measure(complete, PlanningCompactConstruction.ImplementationPurpose, 128000).EstimatedInputTokens / 2));
        var saved = JsonSerializer.Serialize(state.Construction, PlanningJsonContext.Default.PlanningConstructionState);
        var failure = Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, [address], followup: Followup,
            purpose: PlanningCompactConstruction.ImplementationPurpose));
        Assert.Contains(failure.Diagnostics, diagnostic => diagnostic.Code == "CONSTRUCTION_EVIDENCE_LIMIT");
        Assert.Equal(saved, JsonSerializer.Serialize(state.Construction, PlanningJsonContext.Default.PlanningConstructionState));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RequestedProducerDirectoryFollowsOnlyExactContinuationsThatFit(bool fits)
    {
        var state = await PagedSelectionState(19);
        const string purpose = PlanningCompactConstruction.ImplementationPurpose;
        const string first = "port-page:allocate@v1:/output:8";
        const string last = "port-page:allocate@v1:/output:16";
        var hash = PlanningConstruction.Hash(state.Plan);
        var original = PlanningCompactConstruction.LoadContractEvidence(state, last, recordSchemaSelection: false);
        PlanningConstruction.LoadEvidence(state, [first], followup: Followup, purpose: purpose);
        var construction = state.Construction!;
        Assert.Equal(last, construction.Evidence![first]!["next"]!.ToString());
        Assert.Equal(fits, construction.Evidence.ContainsKey(last));
        Assert.Equal(fits, construction.InspectedEvidenceWindow!.Contains(last));
        if (fits)
        {
            Assert.True(JsonNode.DeepEquals(original, construction.Evidence[last]));
            Assert.Null(construction.Evidence[last]!["next"]);
            Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, [last]));
        }
        else PlanningConstruction.LoadEvidence(state, [last]);
        Assert.Equal(hash, PlanningConstruction.Hash(state.Plan));
        Assert.Equal(0, state.ModelCalls);
        Assert.Null(construction.Compact!.CurrentStep);

        LLMRequest Followup(PlanningSession next)
        {
            var raw = AuthorRequest(next, purpose, PlanningCompactConstruction.ImplementationContext(next));
            if (!fits && next.Construction!.Evidence!.ContainsKey(last))
                return new() { Prompt = new string('x', 500000) };
            return PlanningModelCalls.PrepareRequest(next, purpose, raw.Prompt,
                raw.StructuredOutputSchema!.AsObject(), next.Construction!.Limits.DraftOutputTokens);
        }
    }

    [Fact]
    public async Task IssuedSelectionRecoversTheFullTypedDirectoryExactly()
    {
        var state = await PagedSelectionState(19);
        var context = PlanningCompactConstruction.ImplementationContext(state); var schema = PlanningCompactConstruction.ImplementationSchema(state);
        PlanningCompactConstruction.ConstrainSelectionEvidence(state, context, schema);
        var old = PlanningCompactConstruction.Request(PlanningCompactConstruction.ImplementationGuidance(state), context, schema, PlanningCompactConstruction.ImplementationPurpose);
        var issued = PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.ImplementationPurpose, old.Prompt, old.StructuredOutputSchema!.AsObject(), state.Construction!.Limits.DraftOutputTokens, null, out var evidenceMap);
        state.PendingCall = new() { Id = issued.ClientRequestId!, Purpose = PlanningCompactConstruction.ImplementationPurpose, Request = issued, EvidenceAddresses = evidenceMap };
        state.ModelCalls = 1; state = PlannerFixture.Clone(state);
        var saved = JsonSerializer.Serialize(state.PendingCall!.Request, PlanningJsonContext.Default.LLMRequest);
        var fresh = AuthorRequest(state, PlanningCompactConstruction.ImplementationPurpose, PlanningCompactConstruction.ImplementationContext(state));
        Assert.NotEqual(old.Prompt, fresh.Prompt);
        var runtime = new TestRuntime { Respond = (request, _) =>
        {
            Assert.Equal(saved, JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
            var response = new JsonObject { ["baseHash"] = request.StructuredOutputSchema!["properties"]!["baseHash"]!["enum"]![0]!.DeepClone(), ["step"] = null,
                ["evidenceRequests"] = new JsonArray("port-page:allocate@v1:/output:0"), ["clarifications"] = null };
            return new() { Json = PlanningCorpus.Transport(response, request.StructuredOutputSchema!.AsObject(), request.StructuredOutputSchema.AsObject()) };
        } };
        runtime.CaptureIssued(state.PendingCall!);
        await PlanningModelCalls.CallAsync(state, runtime, PlanningCompactConstruction.ImplementationPurpose, fresh.Prompt,
            fresh.StructuredOutputSchema!.AsObject(), PlannerFixture.Ct, state.Construction!.Limits.DraftOutputTokens);
        Assert.Single(runtime.Calls); Assert.Equal(1, state.ModelCalls); Assert.Null(state.PendingCall);
    }

    [Fact]
    public async Task WideWholeResultKeepsItsVisibleObjectPortVocabulary()
    {
        var state = await PagedSelectionState(80);
        state.Request.Options[PlanningSessionCreation.WireVersion] = 1;
        var producer = state.Catalog!.Capabilities.Single(c => c.Id == "allocate");
        producer.OutputSchema["properties"]!["port_00"] = producer.OutputSchema["properties"]!["port_08"]!.DeepClone();
        var request = AuthorRequest(state, PlanningCompactConstruction.ImplementationPurpose, PlanningCompactConstruction.ImplementationContext(state));
        var schema = request.StructuredOutputSchema!.AsObject();
        var fields = PlanningSchemaReferences.Walk(schema, "", 0).Select(pair => pair.Schema)
            .Where(s => s["properties"]?["kind"]?["enum"]?[0]?.ToString() == "fields").ToArray();
        var input = JsonNode.Parse("""
            {"kind":"fields","from":{"kind":"output","source":"make","port":"port_00"},"path":["pages"]}
            """)!;
        bool Offered() => fields.Any(branch =>
        {
            var grammar = branch.DeepClone().AsObject();
            grammar["$defs"] = schema["$defs"]?.DeepClone();
            return PlanningContractValidation.ValidateInstance(input, grammar).Count == 0;
        });
        Assert.True(Offered());
        input["path"]![0] = "port_01";
        Assert.False(Offered());
        input["from"]!["port"] = null;
        Assert.True(Offered());
    }

    private static async Task<PlanningSession> PagedSelectionState(int count)
    {
        var state = await ArtifactProducerState(); var producer = state.Catalog!.Capabilities.Single(capability => capability.Id == "allocate");
        producer.ArtifactContract = null;
        for (var index = 0; index < count - 2; index++)
            producer.OutputSchema["properties"]!["port_" + index.ToString("D2", System.Globalization.CultureInfo.InvariantCulture)] = index == 8
                ? new JsonObject { ["type"] = new JsonArray("object", "null"), ["properties"] = new JsonObject { ["pages"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } } } }
                : new JsonObject { ["type"] = "string" };
        state.Construction!.Compact!.CurrentStep = null; AuthorAllowance(state, 128000); return state;
    }

    [Fact]
    public async Task PagedNullableProducerContractSurvivesSelectionResetThroughDraftAndJudge()
    {
        const string port = "zz_snapshot";
        var state = await ArtifactProducerState();
        // This structural fixture intentionally retains every navigated page.
        // Ordinary-ceiling rejection remains covered independently.
        AuthorAllowance(state, 18000);
        var producer = state.Catalog!.Capabilities.Single(capability => capability.Id == "allocate");
        producer.ArtifactContract = null;
        producer.Description = string.Concat(Enumerable.Repeat(
            "The display value is a label. The nullable snapshot contains complete pages of observed records; preserve their order and null state. ", 17));
        var structured = JsonNode.Parse("""
            {"type":["object","null"],"properties":{"pages":{"type":"array","items":{"type":"object",
            "properties":{"records":{"type":"array","items":{"type":"object","properties":{"label":{"type":"string"},"amount":{"type":"number"}},
            "required":["label","amount"],"additionalProperties":false}}},"required":["records"],"additionalProperties":false}}},
            "required":["pages"],"additionalProperties":false}
            """)!.AsObject();
        for (var index = 0; index < 7; index++)
        {
            var name = "extra_" + index;
            producer.OutputSchema["properties"]![name] = new JsonObject { ["type"] = "string" };
            producer.OutputSchema["required"]!.AsArray().Add((JsonNode)JsonValue.Create(name)!);
        }
        producer.OutputSchema["properties"]![port] = structured.DeepClone();
        producer.OutputSchema["required"]!.AsArray().Add((JsonNode)JsonValue.Create(port)!);
        var contract = JsonSerializer.Serialize(producer, PlanningJsonContext.Default.PlanningCapability);
        var compact = state.Construction!.Compact!;
        compact.CurrentStep = null;
        var source = compact.Sources[0];
        compact.Sources.Add(new() { Id = source.Id + ":clause:0", Version = source.Version, Text = source.Text,
            Kind = "requirement", Inputs = [], Outputs = [], Indexed = true });
        compact.RequirementSources["req_0"] = [source.Id + ":clause:0"];
        // Source completeness also excludes an active business responsibility. Validate
        // indexing on a read-only fixture copy, retaining the actual block for implementation.
        var indexed = PlannerFixture.Clone(state);
        indexed.Construction!.Compact!.CurrentBlockId = null;
        Assert.True(PlanningCompactConstruction.SourcesComplete(indexed));
        Assert.NotNull(PlanningCompactConstruction.CurrentBlock(state));
        var baseline = PlanningConstruction.Hash(state.Plan);
        var requirements = JsonSerializer.Serialize(state.Requirements, PlanningJsonContext.Default.PlanningRequirements);

        static JsonObject Presented(LLMRequest request) => JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!.AsObject();
        static string Purpose(PlanningSession current) => current.Construction!.Compact!.CurrentStep is null
            ? PlanningCompactConstruction.ImplementationPurpose : current.Construction!.Candidate is null
                ? PlanningConstruction.DraftPurpose : PlanningConstruction.LocalPurpose;
        LLMRequest Presentation(PlanningSession current)
        {
            LLMRequest raw;
            if (current.Construction!.Compact!.CurrentStep is null)
            {
                var context = PlanningCompactConstruction.ImplementationContext(current);
                var schema = PlanningCompactConstruction.ImplementationSchema(current);
                PlanningCompactConstruction.ConstrainSelectionEvidence(current, context, schema);
                raw = PlanningCompactConstruction.Request(current, PlanningCompactConstruction.ImplementationGuidance(current), context, schema,
                    PlanningCompactConstruction.ImplementationPurpose);
            }
            else raw = current.Construction!.Candidate is null ? PlanningConstruction.DraftRequest(current, false)
                : HybridWorkflowPlanner.CreateConstructionReviewRequest(current, false).Request;
            return raw;
        }
        LLMRequest Request(PlanningSession current)
        {
            var raw = Presentation(current);
            return PlanningModelCalls.PrepareRequest(current, Purpose(current), raw.Prompt, raw.StructuredOutputSchema!.AsObject());
        }
        void Read(PlanningSession current, string address)
        {
            var request = Presentation(current);
            if (current.Construction!.Candidate is null)
                Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(new JsonArray(address),
                    request.StructuredOutputSchema!["properties"]!["evidenceRequests"]!));
            else Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(new JsonObject
            {
                ["decision"] = new JsonObject { ["verdict"] = "needs_context", ["reason"] = "Inspect the exact accepted producer.",
                    ["contextRequests"] = new JsonArray(address) }
            }, request.StructuredOutputSchema!));
            try { PlanningConstruction.LoadEvidence(current, [address], followup: Request, purpose: Purpose(current)); }
            catch (PlanningResponseException exception)
            { Assert.Fail(address + ": " + string.Join("; ", exception.Diagnostics.Select(diagnostic => diagnostic.Code + " " + diagnostic.Message))); }
        }
        string ReadDescription(PlanningSession current, string first)
        {
            var text = new StringBuilder(); string? address = first;
            do
            {
                if (current.Construction!.Evidence?.ContainsKey(address) != true) Read(current, address);
                var page = current.Construction!.Evidence![address]!;
                Assert.Equal(PlanningGraphCompiler.Fingerprint(producer.Description), page["descriptionHash"]!.ToString());
                text.Append(page["text"]!.ToString()); address = page["next"]?.ToString();
            } while (address is not null);
            return text.ToString();
        }

        var selection = Presented(Presentation(state));
        var row = Assert.Single(selection["interfaces"]!.AsArray(), item => item?["task"]?.ToString() == "make")!;
        Assert.DoesNotContain(port, row["ports"]!.AsArray().Select(item => item!.ToString()));
        var description = row["descriptionEvidence"]!.ToString();
        Assert.Equal(producer.Description, ReadDescription(state, description));
        var descriptionFingerprint = PlanningConstruction.EvidenceBatchFingerprint(state, [description]);
        Assert.Contains(descriptionFingerprint, state.Construction!.EvidenceRequests);
        var directory = row["outputDirectory"]!.ToString();
        Read(state, directory);
        Assert.DoesNotContain(state.Construction!.Evidence![directory]!["items"]!.AsArray(), item => item?["name"]?.ToString() == port);
        var next = state.Construction!.Evidence[directory]!["next"]!.ToString();
        Assert.True(JsonNode.DeepEquals(PlanningCompactConstruction.LoadContractEvidence(state, next, recordSchemaSelection: false),
            Presented(Presentation(state))["evidence"]![next]));
        Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, [next]));
        var selected = Assert.Single(state.Construction!.Evidence[next]!["items"]!.AsArray(), item => item?["name"]?.ToString() == port)!;
        var schemaAddress = selected["schema"]!.ToString();
        var nestedDirectory = selected["directory"]!.ToString();
        var retained = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, [description]));
        Assert.Equal(retained, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));

        var binding = TaskArtifactBindingTests.Reference("make", port);
        var projection = TaskPlanCompiler.ValidateConstruction(state.Plan!, state.Catalog!, state.Request,
            state.Construction!.OpenScopes.ToHashSet(StringComparer.Ordinal),
            new Dictionary<string, IReadOnlyList<TaskValue>> { ["/root"] = [TaskFieldBindingTests.Field(binding, "pages")] });
        Assert.Empty(projection.Diagnostics);
        Assert.True(JsonNode.DeepEquals(structured["properties"]!["pages"], Assert.Single(projection.Interfaces["/root"]).Schema));
        var runtime = new TestRuntime { Respond = (request, purpose) =>
        {
            Assert.Equal(PlanningConstruction.DraftPurpose, purpose);
            Assert.NotNull(request.StructuredOutputSchema!["properties"]?["step"]);
            var response = new JsonObject
            {
                ["baseHash"] = baseline, ["evidenceRequests"] = null, ["clarifications"] = null,
                ["step"] = new JsonObject { ["scope"] = "/root", ["kind"] = "transform",
                    ["inputs"] = new JsonArray(new JsonObject { ["kind"] = "output", ["source"] = "make", ["port"] = port }),
                    ["groupId"] = null, ["operationIds"] = new JsonArray(), ["dependencyTaskIds"] = new JsonArray(),
                    ["closeRequirementIds"] = new JsonArray(), ["closeScopes"] = null, ["prerequisites"] = null }
            };
            Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(response, request.StructuredOutputSchema!));
            return new() { Json = response };
        } };
        state = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, PlannerFixture.Ct);
        Assert.Empty(state.Diagnostics); Assert.Single(runtime.Calls);
        Assert.Equal("transform", state.Construction!.Compact!.CurrentStep!.Kind);
        Assert.Null(state.Construction!.Evidence); Assert.Empty(state.Construction!.EvidenceRequests);
        Assert.Equal(descriptionFingerprint, PlanningConstruction.EvidenceBatchFingerprint(state, [description]));
        var draft = Presented(Presentation(state));
        Assert.True(JsonNode.DeepEquals(structured, Assert.Single(draft["interfaces"]!.AsArray())!["schema"]));
        Assert.Equal(description, draft["taskEvidence"]!["items"]![0]!["descriptionEvidence"]!.ToString());
        Assert.Equal(producer.Description, ReadDescription(state, description));
        Read(state, directory);
        Assert.True(JsonNode.DeepEquals(PlanningCompactConstruction.LoadContractEvidence(state, next, recordSchemaSelection: false),
            Presented(Presentation(state))["evidence"]![next]));
        Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, [next]));
        Read(state, schemaAddress);
        Assert.True(JsonNode.DeepEquals(structured, state.Construction!.Evidence![schemaAddress]!["schema"]));
        Read(state, nestedDirectory);
        var pages = Assert.Single(state.Construction!.Evidence[nestedDirectory]!["items"]!.AsArray())!;
        Assert.EndsWith("/properties/pages", pages["pointer"]!.ToString(), StringComparison.Ordinal);
        var pagesAddress = pages["evidence"]!.ToString();
        Read(state, pagesAddress);
        Assert.True(JsonNode.DeepEquals(structured["properties"]!["pages"], state.Construction!.Evidence[pagesAddress]!["schema"]));
        foreach (var invalid in new[] { "schema:allocate@old:/output/properties/" + port, "schema:allocate@v1:/input" })
        {
            var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
            Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, [invalid]));
            Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        }
        var oversized = PlannerFixture.Clone(state);
        oversized.Construction!.Evidence = null; oversized.Construction!.EvidenceRequests.Clear();
        oversized.Catalog!.Capabilities.Single(capability => capability.Id == "allocate").OutputSchema["properties"]![port]!["description"] = new string('x', 100_000);
        var evidenceBefore = JsonSerializer.Serialize(oversized.Construction, PlanningJsonContext.Default.PlanningConstructionState);
        var admission = Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(oversized, [schemaAddress],
            followup: Request, purpose: PlanningConstruction.DraftPurpose));
        Assert.Contains(admission.Diagnostics, diagnostic => diagnostic.Code == "CONSTRUCTION_EVIDENCE_LIMIT");
        Assert.Equal(evidenceBefore, JsonSerializer.Serialize(oversized.Construction, PlanningJsonContext.Default.PlanningConstructionState));
        Assert.Contains(oversized.RequestMeasurements!, measurement => measurement.Admission == "rejected_before_dispatch");

        state.Construction!.Candidate = PlanningConstruction.Apply(state, new()
        {
            Scope = "/root", RequirementIds = ["req_0"], Tasks = [new() { Id = "consume", Kind = "transform", Mode = "interpret",
                Objective = "Interpret the supplied observed records, preserving their ordering and null state.", Inputs = [new("snapshot", binding)],
                ResultType = new() { Kind = "object", Fields = [new() { Name = "result", Type = new() { Kind = "string" } }] } }]
        });
        Assert.Empty(TaskPlanCompiler.ValidateConstruction(state.Construction!.Candidate.Plan, state.Catalog!, state.Request,
            state.Construction!.Candidate.OpenScopes.ToHashSet(StringComparer.Ordinal)).Diagnostics);
        var judgeRequest = Request(state);
        PlanningConstruction.AdmitEvidenceFollowup(state, judgeRequest, PlanningConstruction.LocalPurpose);
        var judge = Presented(Presentation(state));
        Assert.Null(judge["operations"]);
        Assert.Null(judge["interfaces"]);
        var reviewedProducer = Assert.Single(judge["actions"]!.AsArray(), action => action?["id"]?.ToString() == "make")!;
        Assert.Equal(producer.Description, reviewedProducer["meaning"]!.ToString());
        Assert.Contains(reviewedProducer["ports"]!.AsArray(), item => item?["name"]?.ToString() == port &&
            item?["direction"]?.ToString() == "output");
        var reviewedConsumer = Assert.Single(judge["actions"]!.AsArray(), action => action?["id"]?.ToString() == "consume")!;
        Assert.Equal("make", reviewedConsumer["arguments"]![0]!["value"]!["source"]!.ToString());
        Assert.Equal(port, reviewedConsumer["arguments"]![0]!["value"]!["port"]!.ToString());
        Assert.True(JsonNode.DeepEquals(structured, judge["evidence"]![schemaAddress]!["schema"]));
        Assert.Contains(producer.Description[..100], judge["evidence"]![description]!["text"]!.ToString(), StringComparison.Ordinal);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        Assert.Equal(requirements, JsonSerializer.Serialize(state.Requirements, PlanningJsonContext.Default.PlanningRequirements));
        Assert.Equal(contract, JsonSerializer.Serialize(state.Catalog!.Capabilities.Single(capability => capability.Id == "allocate"), PlanningJsonContext.Default.PlanningCapability));
        Assert.Empty(state.Construction!.Compact!.CurrentStep.OperationIds); Assert.Empty(state.Construction!.Compact!.CurrentStep.SchemaPointers);
        Assert.Empty(state.Construction!.Compact!.CurrentStep.CloseRequirementIds); Assert.Empty(state.Construction!.Compact!.PendingCommitments);
        Assert.Null(state.Construction!.Candidate.AuthorizedPaths); Assert.Empty(state.Construction!.Checkpoints);
        Assert.Equal(1, state.ModelCalls); Assert.Equal(0, state.ReplanAttempts); Assert.Equal(0, runtime.Discoveries);
    }

    [Fact]
    public async Task ScopedBranchOutputRepairCanReadOnlyTheEnclosingGuardsProducerOutput()
    {
        var state = await ArtifactProducerState();
        const string path = "/tasks/has_file/otherwise/outputs/reason";
        state.Plan!.Root.Tasks.Add(new PlanTask { Id = "has_file", Kind = "conditional",
            Condition = new() { Kind = "present", Source = "make", Port = "display" },
            Body = new(), Otherwise = new() { Outputs = [new("reason", new() { Kind = "string", Text = "Missing." })] } });
        var construction = state.Construction!;
        construction.Candidate = new() { Plan = PlanningConstruction.Clone(state.Plan), AuthorizedPaths = [path], TaskIds = ["has_file"],
            Diagnostics = [new("JUDGE_SCOPED_REVIEW", path, "Report the observed failure.")] };
        PlanningCompactConstruction.RevisionStep(state, "Preserve the observed failure.");
        var step = construction.Compact!.CurrentStep!;
        Assert.Empty(step.OperationIds);
        PlanningConstruction.LoadEvidence(state, ["schema:allocate@v1:/output"]);
        Assert.Contains("schema:allocate@v1:/output", construction.Evidence!.Select(pair => pair.Key));
        Assert.Empty(step.OperationIds);
        Assert.Empty(step.SchemaPointers);
        Assert.Equal([path], construction.Candidate.AuthorizedPaths);
        Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, ["schema:inspect@v1:/output"]));
        construction.Candidate.AuthorizedPaths = ["/tasks/has_file/condition"];
        Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, ["schema:allocate@v1:/output"]));
    }

    [Fact]
    public async Task SelectionCanInspectTheVisibleAcceptedProducerWithoutSelectingAnOperation()
    {
        var state = await ArtifactProducerState();
        state.Construction!.Compact!.CurrentStep = null;
        var baseline = PlanningConstruction.Hash(state.Plan);
        var context = PlanningCompactConstruction.ImplementationContext(state);
        var row = Assert.Single(context["interfaces"]!.AsArray(), item => item?["task"]?.ToString() == "make")!;
        Assert.Equal("handle", Assert.Single(row["produces"]!.AsArray())!["port"]!.ToString());
        var address = row["outputDirectory"]!.ToString();
        PlanningConstruction.LoadEvidence(state, [address]);
        var schema = state.Construction!.Evidence![address]!["items"]![0]!["schema"]!.ToString();
        PlanningConstruction.LoadEvidence(state, [schema]);
        Assert.Null(state.Construction!.Compact!.CurrentStep);
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        Assert.Empty(state.Construction!.Compact!.PendingCommitments);
    }

    [Fact]
    public async Task RetainedProducerPageLinksRemainReadableAfterSelectionPagination()
    {
        var state = await ArtifactProducerState();
        state.Construction!.Compact!.CurrentStep = null;
        foreach (var id in new[] { "second", "third", "fourth", "fifth" }) state.Plan!.Root.Tasks.Add(Value(id));
        PlanningConstruction.LoadEvidence(state, ["page:interfaces:0"]);
        var page = state.Construction!.Evidence!["page:interfaces:0"]!.ToJsonString();
        var address = state.Construction!.Evidence["page:interfaces:0"]![0]!["outputDirectory"]!.ToString();
        PlanningConstruction.LoadEvidence(state, ["page:interfaces:4"]);
        Assert.Equal(4, state.Construction!.Compact!.InterfaceOffset);
        Assert.DoesNotContain("make", PlanningCompactConstruction.InterfaceDirectory(state, null, 4).Select(row => row?["task"]?.ToString()));
        var context = PlanningCompactConstruction.ImplementationContext(state);
        var schema = PlanningCompactConstruction.ImplementationSchema(state);
        PlanningCompactConstruction.ConstrainSelectionEvidence(state, context, schema);
        Assert.Contains(address, schema.ToJsonString(), StringComparison.Ordinal);
        PlanningConstruction.LoadEvidence(state, [address]);
        var exact = state.Construction!.Evidence[address]!["items"]![0]!["schema"]!.ToString();
        PlanningConstruction.LoadEvidence(state, [exact]);
        Assert.Equal("string", state.Construction!.Evidence[exact]!["schema"]!["type"]!.ToString());
        Assert.Equal(page, state.Construction!.Evidence["page:interfaces:0"]!.ToJsonString());
        Assert.Null(state.Construction!.Compact!.CurrentStep);
        Assert.Empty(state.Construction!.Compact!.PendingCommitments);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task SelectionBatchKeepsItsIssuedProducerSchemaReadableWhileAdvancingTheInterfacePage(bool pageFirst, bool description)
    {
        var state = await ProducerInputState("selection");
        AuthorAllowance(state, 16000);
        var capability = state.Catalog!.Capabilities.Single(value => value.Id == "allocate");
        if (description) capability.Description = new string('d', 4500);
        foreach (var id in new[] { "second", "third", "fourth", "fifth" }) state.Plan!.Root.Tasks.Add(Value(id));
        PlanningConstruction.LoadEvidence(state, ["schema-page:allocate@v1:/input:0"]);
        var schemaAddress = description ? "description:allocate@v1:0" : "schema:allocate@v1:/input/properties/optional_0";
        const string pageAddress = "page:interfaces:4";
        List<string> batch = pageFirst ? [pageAddress, schemaAddress] : [schemaAddress, pageAddress];
        var issued = ProducerInputPresentation(state, "selection");
        Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(new JsonArray(batch.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
            issued.StructuredOutputSchema!["properties"]!["evidenceRequests"]!));
        var plan = PlanningConstruction.Hash(state.Plan);
        var contract = JsonSerializer.Serialize(state.Catalog!.Capabilities.Single(value => value.Id == "allocate"), PlanningJsonContext.Default.PlanningCapability);
        PlanningConstruction.LoadEvidence(state, batch, followup: current => ProducerInputRequest(current, "selection"),
            purpose: PlanningCompactConstruction.ImplementationPurpose);
        Assert.Equal(4, state.Construction!.Compact!.InterfaceOffset);
        if (description)
            Assert.Equal(capability.Description, string.Concat(new[] { 0, 2048, 4096 }.Select(offset =>
                state.Construction.Evidence!["description:allocate@v1:" + offset]!["text"]!.ToString())));
        else Assert.Equal("string", state.Construction.Evidence![schemaAddress]!["schema"]!["type"]!.ToString());
        Assert.NotNull(state.Construction.Evidence![pageAddress]);
        Assert.False(state.Construction.Evidence.ContainsKey("page:interfaces:0"));
        Assert.DoesNotContain(PlanningConstruction.EvidenceBatchFingerprint(state, ["page:interfaces:0"]), state.Construction.EvidenceRequests);
        Assert.Null(state.Construction.Compact.CurrentStep);
        Assert.Empty(state.Construction.Compact.PendingCommitments);
        Assert.Equal(plan, PlanningConstruction.Hash(state.Plan));
        Assert.Equal(contract, JsonSerializer.Serialize(state.Catalog!.Capabilities.Single(value => value.Id == "allocate"), PlanningJsonContext.Default.PlanningCapability));
        Assert.Equal(0, state.ModelCalls); Assert.Equal(0, state.ReplanAttempts);
    }

    [Theory]
    [InlineData(true, "denied")]
    [InlineData(false, "denied")]
    [InlineData(true, "stale")]
    [InlineData(false, "stale")]
    [InlineData(true, "unknown")]
    [InlineData(false, "unknown")]
    public async Task RejectedMixedProducerEvidenceBatchPreservesTheOriginalCursorAndAllState(bool pageFirst, string defect)
    {
        var state = await ProducerInputState("selection");
        foreach (var id in new[] { "second", "third", "fourth", "fifth" }) state.Plan!.Root.Tasks.Add(Value(id));
        PlanningConstruction.LoadEvidence(state, ["schema-page:allocate@v1:/input:0"]);
        var address = defect == "stale" ? "schema:allocate@old:/input/properties/optional_0" :
            defect == "unknown" ? "schema:allocate@v1:/input/properties/missing" : "schema:allocate@v1:/input/properties/optional_0";
        if (defect == "denied") state.Catalog!.Policy.DeniedCapabilityIds.Add("allocate");
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state,
            pageFirst ? ["page:interfaces:4", address] : [address, "page:interfaces:4"]));
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExactProducerOutputCannotBypassAmbiguousAcceptedContractVersions(bool retained)
    {
        var state = await ArtifactProducerState();
        state.Construction!.Compact!.CurrentStep = null;
        if (retained)
        {
            PlanningConstruction.LoadEvidence(state, ["page:interfaces:0"]);
            state.Construction!.Compact!.InterfaceOffset = 4;
        }
        var another = JsonSerializer.Deserialize(JsonSerializer.Serialize(state.Catalog!.Capabilities.Single(c => c.Id == "allocate"),
            PlanningJsonContext.Default.PlanningCapability), PlanningJsonContext.Default.PlanningCapability)!;
        another.Version = "v2";
        state.Discovery.Resolved.Add(another);
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        foreach (var address in new[] { "schema:allocate@v1:/output/properties/handle", "description:allocate@v1:0" })
        {
            Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, [address]));
            Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        }
    }

    [Theory]
    [InlineData("unrelated")]
    [InlineData("not_displayed")]
    [InlineData("denied")]
    [InlineData("stale")]
    [InlineData("unavailable")]
    public async Task SelectionProducerDescriptionRetainsExactContractAndAccessGuards(string invalid)
    {
        var state = await ArtifactProducerState();
        state.Construction!.Compact!.CurrentStep = null;
        var address = "description:allocate@v1:0";
        if (invalid == "unrelated") address = "description:inspect@v1:0";
        if (invalid == "not_displayed") state.Construction!.Compact!.InterfaceOffset = 4;
        if (invalid == "denied") state.Catalog!.Policy.DeniedCapabilityIds.Add("allocate");
        if (invalid == "stale") address = "description:allocate@old:0";
        if (invalid == "unavailable") state.Catalog!.Capabilities.RemoveAll(capability => capability.Id == "allocate");
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, [address]));
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }


    [Theory]
    [InlineData("selection")]
    [InlineData("draft")]
    [InlineData("discovery")]
    public async Task AccessibleProducerInputOriginalsRemainReadOnlyAcrossPagedConsumerDecisions(string phase)
    {
        var state = await ProducerInputState(phase);
        // This fixture retains several pages to verify closure, independently of
        // the default navigation ceiling exercised by the oversized case below.
        AuthorAllowance(state, 16000);
        var capability = state.Catalog!.Capabilities.Single(value => value.Id == "allocate");
        var baseline = PlanningConstruction.Hash(state.Plan);
        var candidate = state.Construction!.Candidate?.Hash;
        var step = JsonSerializer.Serialize(state.Construction!.Compact!.CurrentStep, PlanningJsonContext.Default.PlanningConstructionStep);
        var contract = JsonSerializer.Serialize(capability, PlanningJsonContext.Default.PlanningCapability);
        var request = ProducerInputPresentation(state, phase);
        var context = JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!.AsObject();
        var links = PlanningCompactConstruction.NavigationEvidence([context["interfaces"], context["taskEvidence"]]);
        const string first = "schema-page:allocate@v1:/input:0";
        Assert.Contains(first, links);
        var count = 0;
        JsonNode? settings = null;
        for (string? address = first; address is not null;)
        {
            if (address == first || phase == "review") Read(address);
            else
            {
                var presented = PlanningRepairPatch.RequestContext(ProducerInputPresentation(state, phase));
                Assert.True(JsonNode.DeepEquals(PlanningCompactConstruction.LoadContractEvidence(state, address, recordSchemaSelection: false),
                    presented["evidence"]![address]));
                Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, [address]));
            }
            var page = state.Construction!.Evidence![address]!;
            settings ??= page["items"]!.AsArray().SingleOrDefault(item => item!["pointer"]!.ToString() == "/input/properties/settings");
            count++; address = page["next"]?.ToString();
        }
        Assert.True(count > 1);
        Assert.NotNull(settings);
        var nested = settings!["directory"]!.ToString();
        Read(nested);
        var mode = Assert.Single(state.Construction!.Evidence![nested]!["items"]!.AsArray(),
            item => item!["pointer"]!.ToString() == "/input/properties/settings/properties/mode");
        var exact = mode!["evidence"]!.ToString();
        Read(exact);
        var original = state.Construction!.Evidence[exact]!;
        Assert.True(JsonNode.DeepEquals(capability.InputSchema["properties"]!["settings"]!["properties"]!["mode"], original["schema"]));
        Assert.True(JsonNode.DeepEquals(capability.InputSchema["$defs"]!["mode"], original["referenceClosure"]!["$defs"]!["mode"]));
        Assert.Equal("markup", original["referenceClosure"]!["$defs"]!["mode"]!["default"]!.ToString());
        Assert.True(JsonNode.DeepEquals(capability.InputSchema, original["ancestors"]![0]!["constraints"]));
        var ancestor = Assert.Single(original["ancestors"]!.AsArray(), value => value!["pointer"]!.ToString() == "/input/properties/settings");
        Assert.Equal("utf8", ancestor!["requiredSiblings"]!["encoding"]!["default"]!.ToString());
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        Assert.Equal(candidate, state.Construction!.Candidate?.Hash);
        Assert.Equal(step, JsonSerializer.Serialize(state.Construction!.Compact!.CurrentStep, PlanningJsonContext.Default.PlanningConstructionStep));
        Assert.Equal(contract, JsonSerializer.Serialize(capability, PlanningJsonContext.Default.PlanningCapability));
        Assert.Empty(state.Plan!.Root.Tasks.Single(task => task.Id == "make").Inputs);
        Assert.Empty(state.Construction!.Compact!.PendingCommitments);
        Assert.Empty(state.Construction!.Checkpoints);
        Assert.Equal(0, state.ModelCalls); Assert.Equal(0, state.ReplanAttempts);
        var retained = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, [exact]));
        Assert.Equal(retained, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));

        void Read(string address)
        {
            var issued = ProducerInputPresentation(state, phase);
            if (phase == "review")
                Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(new JsonObject
                {
                    ["action"] = new JsonObject { ["kind"] = "evidenceRequests", ["addresses"] = new JsonArray(address) },
                    ["uncertainty"] = "Read the existing producer's exact input semantics."
                }, issued.StructuredOutputSchema!));
            else Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(new JsonArray(address),
                issued.StructuredOutputSchema!["properties"]!["evidenceRequests"]!));
            PlanningConstruction.LoadEvidence(state, [address], followup: current => ProducerInputRequest(current, phase),
                purpose: ProducerInputPurpose(phase));
        }
    }


    [Theory]
    [InlineData("unrelated")]
    [InlineData("unselected")]
    [InlineData("inaccessible")]
    [InlineData("selection_hidden")]
    [InlineData("stale")]
    [InlineData("denied")]
    [InlineData("ambiguous")]
    [InlineData("whole_input")]
    public async Task ProducerInputInspectionPreservesExistingIdentityScopeAndPermissionGuards(string invalid)
    {
        var state = await ProducerInputState(invalid == "selection_hidden" ? "selection" : "draft");
        var address = "schema:allocate@v1:/input/properties/settings/properties/mode";
        if (invalid == "unrelated") address = "schema:inspect@v1:/input/properties/location";
        if (invalid == "unselected") state.Construction!.Compact!.CurrentStep!.Inputs.Clear();
        if (invalid == "selection_hidden") state.Construction!.Compact!.InterfaceOffset = 4;
        if (invalid == "stale") address = "schema:allocate@old:/input/properties/settings/properties/mode";
        if (invalid == "denied") state.Catalog!.Policy.DeniedCapabilityIds.Add("allocate");
        if (invalid == "whole_input") address = "schema:allocate@v1:/input";
        if (invalid == "ambiguous")
        {
            var copy = JsonSerializer.Deserialize(JsonSerializer.Serialize(state.Catalog!.Capabilities.Single(value => value.Id == "allocate"),
                PlanningJsonContext.Default.PlanningCapability), PlanningJsonContext.Default.PlanningCapability)!;
            copy.Version = "v2"; state.Discovery.Resolved.Add(copy);
        }
        if (invalid == "inaccessible")
        {
            var task = Assert.Single(state.Plan!.Root.Tasks); state.Plan.Root.Tasks.Clear();
            state.Plan.Groups = [new() { Id = "isolated", Body = new() { Tasks = [task] } }];
            state.Construction!.OpenScopes.Add("/groups/isolated/body");
        }
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, [address]));
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Fact]
    public async Task OversizedProducerInputOriginalDoesNotRetainEvidenceOrGrantAuthoringAuthority()
    {
        var state = await ProducerInputState("draft");
        var capability = state.Catalog!.Capabilities.Single(value => value.Id == "allocate");
        capability.InputSchema["$defs"]!["mode"]!["description"] = new string('x', 200000);
        foreach (var address in new[] { "schema-page:allocate@v1:/input:0", "schema-page:allocate@v1:/input/properties/settings:0" })
            PlanningConstruction.LoadEvidence(state, [address], followup: current => ProducerInputRequest(current, "draft"),
                purpose: PlanningConstruction.DraftPurpose);
        Assert.NotNull(state.Construction!.Evidence!["schema-page:allocate@v1:/input:8"]);
        const string exact = "schema:allocate@v1:/input/properties/settings/properties/mode";
        var issued = ProducerInputPresentation(state, "draft");
        Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(new JsonArray(exact),
            issued.StructuredOutputSchema!["properties"]!["evidenceRequests"]!));
        var evidence = state.Construction!.Evidence!.ToJsonString();
        var reads = state.Construction!.EvidenceRequests.ToArray();
        var step = JsonSerializer.Serialize(state.Construction!.Compact!.CurrentStep, PlanningJsonContext.Default.PlanningConstructionStep);
        var baseline = PlanningConstruction.Hash(state.Plan);
        var exception = Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, [exact],
            followup: current => ProducerInputRequest(current, "draft"), purpose: PlanningConstruction.DraftPurpose));
        Assert.Contains(exception.Diagnostics, diagnostic => diagnostic.Code == "CONSTRUCTION_EVIDENCE_LIMIT");
        Assert.Equal(evidence, state.Construction!.Evidence.ToJsonString());
        Assert.Equal(reads, state.Construction!.EvidenceRequests);
        Assert.Equal(step, JsonSerializer.Serialize(state.Construction!.Compact!.CurrentStep, PlanningJsonContext.Default.PlanningConstructionStep));
        Assert.Equal(baseline, PlanningConstruction.Hash(state.Plan));
        Assert.Equal(0, state.ModelCalls); Assert.Equal(0, state.ReplanAttempts);
    }


    private static async Task<PlanningSession> ProducerInputState(string phase)
    {
        var state = await ArtifactProducerState();
        var capability = state.Catalog!.Capabilities.Single(value => value.Id == "allocate");
        capability.ArtifactContract = null;
        capability.InputSchema = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
        for (var index = 0; index < 8; index++)
            capability.InputSchema["properties"]!["optional_" + index] = new JsonObject { ["type"] = "string" };
        capability.InputSchema["properties"]!["settings"] = JsonNode.Parse("""
            {"type":"object","properties":{"mode":{"$ref":"#/$defs/mode"},"encoding":{"type":"string","default":"utf8"},
            "explicitNull":{"type":["string","null"],"default":null},"unspecified":{"type":"string"}},"required":["mode","encoding"]}
            """);
        capability.InputSchema["$defs"] = JsonNode.Parse("""
            {"mode":{"type":"string","enum":["markup","records"],"default":"markup","description":"The producer's omitted representation."}}
            """);
        capability.InputSchema["allOf"] = JsonNode.Parse("""[{"type":"object","maxProperties":9}]""");
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Kind = "transform"; step.OperationIds.Clear(); step.BaseHash = PlanningConstruction.Hash(state.Plan);
        Assert.Empty(TaskOperations.Validate(capability));
        var projection = TaskPlanCompiler.ValidateConstruction(state.Plan!, state.Catalog!, state.Request,
            state.Construction!.OpenScopes.ToHashSet(StringComparer.Ordinal),
            new Dictionary<string, IReadOnlyList<TaskValue>> { [step.Scope] = step.Inputs });
        Assert.Empty(projection.Diagnostics);
        Assert.Single(projection.Interfaces[step.Scope]);
        if (phase == "selection") state.Construction!.Compact!.CurrentStep = null;
        if (phase == "review") state.Construction!.Candidate = PlanningConstruction.Apply(state, new()
        {
            Scope = step.Scope, RequirementIds = ["req_0"], Tasks = [new()
            {
                Id = "consume", Kind = "transform", Mode = "interpret", Objective = "Interpret only the supplied producer data.",
                Inputs = [new("observed", TaskArtifactBindingTests.Reference("make", "display"))],
                ResultType = new() { Kind = "object", Fields = [new() { Name = "result", Type = new() { Kind = "string" } }] }
            }]
        });
        return state;
    }

    private static string ProducerInputPurpose(string phase) => phase switch
    {
        "selection" => PlanningCompactConstruction.ImplementationPurpose,
        "discovery" => PlanningCompactConstruction.DiscoveryPurpose,
        "review" => PlanningConstruction.LocalPurpose,
        _ => PlanningConstruction.DraftPurpose
    };

    private static LLMRequest ProducerInputPresentation(PlanningSession state, string phase)
    {
        LLMRequest raw;
        if (phase == "selection")
        {
            var context = PlanningCompactConstruction.ImplementationContext(state);
            var schema = PlanningCompactConstruction.ImplementationSchema(state);
            PlanningCompactConstruction.ConstrainSelectionEvidence(state, context, schema);
            raw = PlanningCompactConstruction.Request(PlanningCompactConstruction.ImplementationGuidance(state), context, schema,
                PlanningCompactConstruction.ImplementationPurpose);
        }
        else if (phase == "discovery") raw = DiscoveryRequest(state);
        else raw = phase == "review" ? HybridWorkflowPlanner.CreateConstructionReviewRequest(state, false).Request
            : PlanningConstruction.DraftRequest(state, false);
        return raw;
    }

    private static LLMRequest ProducerInputRequest(PlanningSession state, string phase)
    {
        var raw = ProducerInputPresentation(state, phase);
        return PlanningModelCalls.PrepareRequest(state, ProducerInputPurpose(phase), raw.Prompt, raw.StructuredOutputSchema!.AsObject());
    }

    [Theory]
    [InlineData("input")]
    [InlineData("unselected")]
    [InlineData("inaccessible")]
    [InlineData("stale")]
    public async Task ProducerSchemaRetrievalDoesNotGrantNewSourceOrInputAccess(string invalid)
    {
        var state = await ArtifactProducerState();
        var address = "schema:allocate@v1:/output/properties/handle";
        if (invalid == "input") address = "schema:allocate@v1:/input";
        if (invalid == "stale") address = "schema:allocate@old:/output/properties/handle";
        if (invalid == "unselected") state.Construction!.Compact!.CurrentStep!.Inputs.Clear();
        if (invalid == "inaccessible")
        {
            var task = Assert.Single(state.Plan!.Root.Tasks);
            state.Plan.Root.Tasks.Clear();
            state.Plan.Groups = [new() { Id = "isolated", Body = new() { Tasks = [task] } }];
            state.Construction!.OpenScopes.Add("/groups/isolated/body");
        }
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        Assert.Throws<PlanningResponseException>(() => PlanningConstruction.LoadEvidence(state, [address]));
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Fact]
    public async Task OversizedProducerArtifactsRemainCompleteAcrossExistingOutputPages()
    {
        var state = await ArtifactProducerState();
        var capability = state.Catalog!.Capabilities.Single(c => c.Id == "allocate");
        var schema = capability.OutputSchema;
        var artifacts = capability.ArtifactContract!.Produces.ToList();
        for (var index = 0; index < 10; index++)
        {
            var name = "extra_" + index;
            schema["properties"]![name] = new JsonObject { ["type"] = "string" };
            schema["required"]!.AsArray().Add((JsonNode)JsonValue.Create(name)!);
            artifacts.Add(new("resource_" + new string('x', 250) + index, "/" + name, "materialize"));
        }
        capability.ArtifactContract = new(1, artifacts, []);
        var context = Context(state, false);
        var row = context["taskEvidence"]!["items"]![0]!;
        Assert.True(row["producesOmitted"]!.GetValue<bool>());
        Assert.Null(row["produces"]);
        Assert.Equal(11, row["producesCount"]!.GetValue<int>());
        var produced = new JsonArray();
        var address = row["outputDirectory"]!.ToString();
        do
        {
            PlanningConstruction.LoadEvidence(state, [address]);
            var page = state.Construction!.Evidence![address]!;
            Assert.InRange(page["items"]!.AsArray().Count, 1, 8);
            foreach (var artifact in page["produces"]!.AsArray()) produced.Add(artifact!.DeepClone());
            address = page["next"]?.ToString();
        } while (address is not null);
        var expected = TaskOperations.ArtifactPorts(capability)["produces"]!.AsArray();
        Assert.Equal(expected.OrderBy(item => item!["port"]!.ToString()).Select(item => item!.ToJsonString()),
            produced.OrderBy(item => item!["port"]!.ToString()).Select(item => item!.ToJsonString()));
        Assert.Empty(state.Construction!.Compact!.CurrentStep!.SchemaPointers);
    }


    [Fact]
    public async Task MandatoryDraftPagesSeveralOutputDirectoriesInOneMeasuredPass()
    {
        var state = await ArtifactProducerState();
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        var step = state.Construction!.Compact!.CurrentStep!;
        step.OperationIds = ["allocate", "inspect"];
        state.Catalog!.Capabilities.Single(c => c.Id == "inspect").OutputSchema =
            new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
        step.Inputs = [TaskArtifactBindingTests.Reference("make", "handle")];
        foreach (var capability in state.Catalog!.Capabilities.Where(c => step.OperationIds.Contains(c.Id)))
            for (var index = 0; index < 17; index++)
                capability.OutputSchema!["properties"]!["extra_" + index] = new JsonObject { ["type"] = "string" };
        AuthorAllowance(state, 8000);
        state.Construction.Evidence = new JsonObject { ["task:make"] = new JsonObject { ["objective"] = new string('a', 28000) } };
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var measured = 0;
        using var root = new System.Diagnostics.Activity("multiple-directories").Start();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = source => source == PlanningModelCalls.Timing,
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllData,
            ActivityStarted = activity =>
            {
                if (activity.OperationName == "prepare_model_request" && activity.TraceId == root.TraceId) measured++;
            }
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);
        var request = PlanningConstruction.DraftRequest(state, repair: false);
        var context = PlanningRepairPatch.RequestContext(request);
        var operations = context["operations"]!.AsArray();
        Assert.Equal(2, operations.Count);
        foreach (var contract in operations)
        {
            Assert.True(contract!["outputsOmitted"]!.GetValue<int>() >= 17);
            Assert.StartsWith("port-page:" + contract["id"] + "@v1:/output:", contract["nextPorts"]!.ToString());
        }
        Assert.Contains(operations, op => op!["id"]!.ToString() == "allocate" &&
            op["outputs"]!.AsArray().Any(row => row!["name"]!.ToString() == "handle"));
        Assert.InRange(measured, 1, 10);
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    private static async Task<PlanningSession> ArtifactProducerState()
    {
        var state = Ready("/root");
        var (plan, catalog) = await TaskArtifactBindingTests.Fixture();
        plan.Root.Tasks.RemoveAt(1); plan.Root.Outputs.Clear();
        foreach (var capability in catalog.Capabilities.Where(c => c.Id is "allocate" or "inspect")) capability.Version = "v1";
        state.Plan = plan; state.Catalog = catalog;
        state.Construction!.Candidate = null; state.Construction!.OpenScopes = ["/root"];
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Kind = "operation"; step.OperationIds = ["inspect"]; step.InputTaskIds = ["make"];
        step.Inputs = [TaskArtifactBindingTests.Reference("make", "display")];
        step.BaseHash = PlanningConstruction.Hash(plan);
        return state;
    }

    private static PlanningConstructionExtension ArtifactConsumer(string port) => new()
    {
        Scope = "/root", RequirementIds = ["req_0"], Tasks = [new() { Id = "consume", Kind = "operation", Operation = "inspect",
            Objective = "Inspect the declared resource.", Inputs = [new("location", TaskArtifactBindingTests.Reference("make", port))] }]
    };

    private static LLMRequest ArtifactDraftRequest(PlanningSession state)
    {
        var context = Context(state, false); var schema = PlanningCompactConstruction.DraftSchema(state);
        PlanningCompactConstruction.ConstrainDraftEvidence(state, context, schema);
        return PlanningCompactConstruction.Request(PlanningCompactConstruction.DraftGuidance(state), context, schema, PlanningConstruction.DraftPurpose);
    }

    [Theory]
    [InlineData("/root")]
    [InlineData(NestedScope)]
    [InlineData("/groups/worker/body")]
    public void BusinessProjectionCarriesExactArgumentsAndOriginalOperationMeaning(string scope)
    {
        var state = OperationState(scope);
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var context = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, true).Context;
        var operation = context["actions"]!.AsArray().Single(action => action!["id"]!.ToString() == "accepted_operation")!;
        Assert.Equal(scope, operation["scope"]!.ToString()); Assert.Equal("create_resource", operation["operation"]!.ToString());
        Assert.Equal("workspace/完整\"target\"\n", operation["arguments"]![0]!["value"]!["text"]!.ToString());
        Assert.True(operation["requires"]!["boolean"]!.GetValue<bool>()); Assert.True(operation["condition"]!["boolean"]!.GetValue<bool>());
        Assert.Equal("Create a resource at the exact target.", operation["meaning"]!.ToString());
        Assert.Equal("contract:create_resource@v1", operation["contract"]!.ToString());
        Assert.Null(context["interfaces"]); Assert.Null(context["baseHash"]); Assert.Null(context["candidateHash"]);
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }


    [Fact]
    public void AutomaticOriginalsShareOneBoundAndOversizedFieldsRemainOnlyAtTheirExactRetrievalAddress()
    {
        var state = OperationState("/root");
        var operation = state.Plan!.Root.Tasks.Single(task => task.Id == "accepted_operation");
        operation.Inputs[0] = new("target", new() { Kind = "string", Text = new string('界', 1000) });
        foreach (var id in new[] { "second", "third", "fourth" })
            state.Plan.Root.Tasks.Add(new() { Id = id, Kind = "operation", Operation = operation.Operation,
                Objective = "Create the declared resource.", Inputs = [new("target", new() { Kind = "string", Text = id })] });
        StageOperation(state);
        var before = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var context = Context(state, true);
        var evidence = context["evidence"]!.AsObject();
        Assert.InRange(evidence.Count, 1, 3);
        Assert.InRange(Encoding.UTF8.GetByteCount(evidence.ToJsonString()), 1, 1024);
        Assert.False(evidence.ContainsKey("task:accepted_operation"));
        var row = Assert.Single(context["taskEvidence"]!["items"]!.AsArray(), item => item!["task"]!.ToString() == operation.Id)!;
        Assert.Contains("inputs", row["omittedFields"]!.AsArray().Select(item => item!.ToString()));
        Assert.Equal("task:accepted_operation", row["address"]!.ToString());
        Assert.DoesNotContain(new string('界', 10), context.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(before, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        foreach (var (address, original) in evidence)
        {
            var expected = PlanningConstruction.TaskNode(new TaskPlanSymbols(state.Plan).Tasks[address[5..]].Task);
            expected["scope"] = "/root"; expected["phase"] = "tasks";
            Assert.True(JsonNode.DeepEquals(expected, original));
        }
        PlanningConstruction.LoadEvidence(state, ["task:accepted_operation"]);
        var retained = state.Construction!.Evidence!["task:accepted_operation"]!.ToJsonString();
        Assert.Equal(retained, Context(state, true)["evidence"]!["task:accepted_operation"]!.ToJsonString());
        Assert.Contains(new string('界', 1000), state.Construction!.Evidence["task:accepted_operation"]!["inputs"]![0]!["value"]!["text"]!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ContinuedDraftShowsFreshlyClosedNestedScopesWithoutAnotherInspection()
    {
        const string childScope = "/tasks/child_container/body";
        var state = Ready("/root");
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        var construction = state.Construction!;
        construction.Candidate = null;
        construction.OpenScopes = ["/root"];
        var step = construction.Compact!.CurrentStep!;
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
        var checkpoint = new PlanningConstructionCheckpoint { Sequence = 1, Step = step, PlanHash = step.BaseHash,
            RequirementIds = ["req_0"], TaskIds = ["child_value", "child_container", "container"],
            ClosedScopes = [childScope, NestedScope], Fragment = new() { ["continueInScope"] = "/root" } };
        construction.Checkpoints.Add(checkpoint);
        var request = PlanningConstruction.DraftRequest(state, false);
        var shown = JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!;
        var choices = request.StructuredOutputSchema!["properties"]!["evidenceRequests"]!.ToJsonString();
        foreach (var path in checkpoint.ClosedScopes)
        {
            Assert.True(JsonNode.DeepEquals(PlanningConstruction.ScopeEvidence(state, path), shown["evidence"]?["scope:" + path]));
            Assert.DoesNotContain("\"scope:" + path + "\"", choices, StringComparison.Ordinal);
        }
        foreach (var id in new[] { "child_value", "child_container" })
            Assert.DoesNotContain("\"task:" + id + "\"", choices, StringComparison.Ordinal);
        Assert.Null(construction.Evidence);
        construction.OpenScopes.Add(childScope);
        Assert.Null(Context(state, false)["evidence"]?["scope:" + childScope]);
        construction.OpenScopes.Remove(childScope);
        var child = new TaskPlanSymbols(state.Plan!).Tasks["child_value"].Task;
        child.Objective = new string('界', 3000);
        checkpoint.PlanHash = step.BaseHash = PlanningConstruction.Hash(state.Plan);
        Assert.Null(Context(state, false)["evidence"]?["scope:" + childScope]);
        checkpoint.PlanHash = "stale";
        Assert.Null(Context(state, false)["evidence"]?["scope:" + NestedScope]);
    }

    [Fact]
    public void OversizedContinuedScopeShowsBoundedOriginalOperationsAndCleanup()
    {
        var state = OperationState("/root");
        state.Construction!.Candidate = null;
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        var root = state.Plan!.Root;
        root.Tasks[0].Objective += new string('x', 9000);
        var operation = root.Tasks.Single(task => task.Id == "accepted_operation");
        operation.Inputs[0] = new("target", new() { Kind = "string", Text = new string('x', 2300) });
        root.Always.Add(new() { Id = "cleanup_result", Kind = "operation", Operation = operation.Operation, Objective = "Release the scoped resource.",
            Inputs = [new("target", new() { Kind = "string", Text = new string('y', 1100) })] });
        var step = state.Construction.Compact!.CurrentStep!;
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
        var checkpoint = new PlanningConstructionCheckpoint { Step = step, PlanHash = step.BaseHash, Sequence = 1,
            TaskIds = [operation.Id], Fragment = new() { ["continueInScope"] = "/root" } };
        state.Construction.Checkpoints.Add(checkpoint);
        var request = PlanningConstruction.DraftRequest(state, repair: false);
        var shown = JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!;
        Assert.Null(shown["scopeContext"]);
        foreach (var task in new[] { operation, root.Always[^1] })
        {
            var original = PlanningConstruction.TaskNode(task);
            original["scope"] = "/root";
            original["phase"] = task == operation ? "tasks" : "always";
            Assert.True(JsonNode.DeepEquals(original, shown["evidence"]?["task:" + task.Id]));
        }
        Assert.InRange(Encoding.UTF8.GetByteCount(shown["evidence"]!.ToJsonString()), 1, 8192);
        Assert.Contains("scope:/root", request.StructuredOutputSchema!.ToJsonString(), StringComparison.Ordinal);
        Assert.Null(state.Construction.Evidence);
        checkpoint.PlanHash = "stale";
        Assert.Null(Context(state, false)["evidence"]?["task:" + operation.Id]);
    }

    [Theory]
    [InlineData(false, "operation")]
    [InlineData(true, "operation")]
    [InlineData(false, "foreach")]
    [InlineData(true, "foreach")]
    [InlineData(false, "value")]
    [InlineData(true, "value")]
    [InlineData(false, "transform")]
    [InlineData(true, "transform")]
    public void ContinuedDeclarationBeyondFirstScopePageStaysVisibleAfterReadingThatPage(bool largePage, string kind)
    {
        var state = OperationState("/root");
        state.Construction!.Candidate = null;
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        var root = state.Plan!.Root;
        var declaration = root.Tasks.Single(task => task.Id == "accepted_operation");
        declaration.Inputs[0] = new("target", new() { Kind = "string", Text = new string('x', 2300) });
        if (kind != "operation")
        {
            declaration = kind switch
            {
                "value" => Value("observed_value"),
                "transform" => new() { Id = "format_value", Kind = kind, Objective = "Format the observed number as text.",
                    Inputs = [new("number", new() { Kind = "number", Number = 7 })], ResultType = new() { Kind = "string" } },
                "foreach" => new() { Id = "ordered_items", Kind = kind, Objective = "Expose the original items in order.",
                    Items = new() { Kind = "array", Items = [new() { Kind = "string", Text = "one" }] },
                    Body = new() { Outputs = [new("item", new() { Kind = "item" })] } },
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
            root.Tasks.Add(declaration);
        }
        for (var index = 0; index < 8; index++)
            root.Tasks.Insert(index, Value("source_" + index));
        if (largePage) root.Tasks[0].Objective += new string('x', 9000);
        var step = state.Construction.Compact!.CurrentStep!;
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
        var checkpoint = new PlanningConstructionCheckpoint { Step = step, PlanHash = step.BaseHash, Sequence = 1,
            TaskIds = [declaration.Id], Fragment = new() { ["continueInScope"] = "/root" } };
        state.Construction.Checkpoints.Add(checkpoint);
        PlanningConstruction.LoadEvidence(state, ["scope:/root"]);
        var page = state.Construction.Evidence!["scope:/root"]!.DeepClone();
        Assert.DoesNotContain(page["tasks"]!.AsArray(), task => task!["id"]!.ToString() == declaration.Id);
        var original = PlanningConstruction.TaskNode(declaration);
        original["scope"] = "/root";
        original["phase"] = "tasks";

        var request = PlanningConstruction.DraftRequest(state, repair: false);
        var shown = JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!;
        Assert.True(JsonNode.DeepEquals(original, shown["evidence"]?["task:" + declaration.Id]));
        Assert.DoesNotContain("\"task:" + declaration.Id + "\"", request.StructuredOutputSchema!["properties"]!["evidenceRequests"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.True(JsonNode.DeepEquals(page, state.Construction.Evidence["scope:/root"]));
        Assert.False(state.Construction.Evidence.ContainsKey("task:" + declaration.Id));
        var stale = Context(state, false);
        stale["evidence"]!["task:" + declaration.Id]!["phase"] = "always";
        var schema = new JsonObject { ["properties"] = new JsonObject() };
        PlanningCompactConstruction.ConstrainDraftEvidence(state, stale, schema);
        Assert.Contains("\"task:" + declaration.Id + "\"", schema["properties"]!["evidenceRequests"]!.ToJsonString(), StringComparison.Ordinal);
        checkpoint.PlanHash = "stale";
        Assert.Null(Context(state, false)["evidence"]?["task:" + declaration.Id]);
    }

    [Fact]
    public void UnrelatedAcceptedOperationsDoNotExpandScopedAutomaticEvidence()
    {
        var state = OperationState(NestedScope);
        var before = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, false);
        for (var index = 0; index < 100; index++)
            state.Plan!.Root.Tasks.Add(new() { Id = "unrelated_" + index, Kind = "operation", Operation = "create_resource",
                Objective = "Create an unrelated resource.", Inputs = [new("target", new() { Kind = "string", Text = new string('x', 1000) })] });
        StageOperation(state);
        var after = HybridWorkflowPlanner.CreateConstructionReviewRequest(state, false);
        Assert.True(JsonNode.DeepEquals(before.Context, after.Context));
        Assert.Equal(before.Request.StructuredOutputSchema!.ToJsonString(), after.Request.StructuredOutputSchema!.ToJsonString());
        var first = PlanningRequestMeasurements.Measure(before.Request, PlanningConstruction.LocalPurpose, 8000);
        var last = PlanningRequestMeasurements.Measure(after.Request, PlanningConstruction.LocalPurpose, 8000);
        Assert.Equal(first.CompleteRequestBytes, last.CompleteRequestBytes);
        Assert.Equal(first.EstimatedInputTokens, last.EstimatedInputTokens);
    }

    [Fact]
    public void RetainedCurrentInterfacePageStillSuppliesTheSameBoundedOriginalsWithoutChangingThePage()
    {
        var state = OperationState("/root");
        state.Plan!.Root.Tasks.RemoveAll(task => task.Id == "container");
        state.Plan.Root.Tasks.Add(new() { Id = "large_operation", Kind = "operation", Operation = "create_resource",
            Objective = "Create another resource.", Inputs = [new("target", new() { Kind = "string", Text = new string('x', 2000) })] });
        state.Construction!.Candidate = null;
        var symbols = new TaskPlanSymbols(state.Plan!);
        state.Construction!.OpenScopes = symbols.Scopes.Select(site => site.Path).ToList();
        state.Construction!.Compact!.InterfaceOffset = symbols.Tasks.Keys.ToList().IndexOf("accepted_operation") / 4 * 4;
        var before = PlanningCompactConstruction.ImplementationContext(state);
        Assert.NotNull(Assert.Single(before["interfaces"]!.AsArray(), item => item?["task"]?.ToString() == "large_operation")!["omittedFields"]);
        var address = "page:interfaces:" + state.Construction!.Compact!.InterfaceOffset;
        PlanningConstruction.LoadEvidence(state, [address]);
        var retained = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var originalPage = state.Construction!.Evidence![address]!.ToJsonString();
        var after = PlanningCompactConstruction.ImplementationContext(state);
        Assert.Null(after["interfaces"]);
        Assert.Equal(originalPage, after["evidence"]![address]!.ToJsonString());
        Assert.True(JsonNode.DeepEquals(before["evidence"]!["task:accepted_operation"], after["evidence"]!["task:accepted_operation"]));
        Assert.Null(after["evidence"]!["task:large_operation"]);
        Assert.Null(state.Construction!.Evidence["task:accepted_operation"]);
        Assert.Equal(retained, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Theory]
    [InlineData("/root", false)]
    [InlineData("/root", true)]
    [InlineData(NestedScope, false)]
    [InlineData(NestedScope, true)]
    [InlineData("/groups/worker/body", false)]
    [InlineData("/groups/worker/body", true)]
    public void NavigationIncludesOnlyAcceptedImmediateSiblingsInTheSelectedScope(string scope, bool review)
    {
        var state = Ready(scope);
        var retained = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var symbols = new TaskPlanSymbols(state.Plan!);
        var siblings = symbols.Tasks.Values.Where(site => site.Scope.Path == scope).Select(site => site.Task).ToArray();
        var navigation = Navigation(state, review);
        Assert.Equal(siblings.Length, navigation["count"]!.GetValue<int>());
        Assert.Equal(0, navigation["remaining"]!.GetValue<int>());
        Assert.Null(navigation["remainingEvidence"]);
        Assert.Null(navigation["scopeEvidence"]);
        Assert.Equal(siblings.Select(task => "task:" + task.Id), Addresses(navigation));
        foreach (var item in navigation["items"]!.AsArray())
        {
            var id = item!["task"]!.ToString();
            Assert.Equal(scope, item["scope"]!.ToString());
            Assert.Equal(symbols.Phase(id), item["phase"]!.ToString());
            Assert.Equal(symbols.Tasks[id].Task.Kind, item["kind"]!.ToString());
            Assert.Equal(symbols.Tasks[id].Task.Objective, item["objective"]!.ToString());
            Assert.True(item["objectiveTextComplete"]!.GetValue<bool>());
        }
        Assert.DoesNotContain("candidate", navigation.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(retained, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnrelatedScopesAndGroupsDoNotGrowTheCompleteAuthoringRequest(bool review)
    {
        var state = Ready(NestedScope);
        var before = Context(state, review);
        var first = Measure(state, review);
        for (var index = 0; index < 100; index++)
        {
            state.Plan!.Root.Tasks.Add(new() { Id = "unrelated_" + index, Kind = "sequence", Objective = new string('x', 4000),
                Body = new() { Tasks = [Value("unrelated_child_" + index)] } });
            state.Plan.Groups.Add(new() { Id = "unrelated_group_" + index, Body = new() { Tasks = [Value("unrelated_group_task_" + index)] } });
        }
        Stage(state);
        var after = Context(state, review);
        var last = Measure(state, review);
        Assert.True(JsonNode.DeepEquals(before["taskEvidence"], after["taskEvidence"]));
        Assert.DoesNotContain("unrelated", after.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(first.CompleteRequestBytes, last.CompleteRequestBytes);
        Assert.Equal(first.EstimatedInputTokens, last.EstimatedInputTokens);
        Assert.Equal(last.CompleteRequestBytes, last.Components.Sum(component => component.SerializedBytes));
        PlannerFixture.ObserveInputBudget(last);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(9)]
    public void ImportsHavePriorityAndRecentSiblingsShareTheBoundWithoutDuplicates(int externalCount)
    {
        var state = Ready(NestedScope);
        var scope = new TaskPlanSymbols(state.Plan!).Scopes.Single(site => site.Path == NestedScope).Source;
        scope.Tasks = Enumerable.Range(0, 6).Select(index => Value("sibling_" + index)).ToList();
        scope.Always = [Value("cleanup")];
        var external = Enumerable.Range(0, externalCount).Select(index => "external_" + index).ToArray();
        state.Plan!.Root.Tasks.InsertRange(0, external.Select(Value));
        Stage(state);
        var producers = external.Concat(["sibling_0"]).ToArray();
        // These are presentation hints; the candidate's semantic bindings and
        // complete compiler validation remain separate from this directory.
        state.Construction!.Compact!.CurrentStep!.InputTaskIds = producers.Concat(["sibling_0"]).ToList();
        state.Construction!.Compact!.CurrentStep.DependencyTaskIds = ["sibling_0"];
        state.Construction!.Candidate!.ImportedTaskIds = producers.Concat(["sibling_0"]).ToList();
        var navigation = Navigation(state, false);
        var addresses = Addresses(navigation);
        var importedCount = Math.Min(8, producers.Length);
        var siblingCount = Math.Min(4, 8 - importedCount);
        Assert.Equal(externalCount + 7, navigation["count"]!.GetValue<int>());
        Assert.Equal(importedCount + siblingCount, addresses.Length);
        Assert.Equal(addresses.Length, addresses.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(producers.Take(8).Select(id => "task:" + id), addresses.Take(importedCount));
        var recent = scope.Tasks.Concat(scope.Always).Where(task => task.Id != "sibling_0").TakeLast(siblingCount);
        Assert.Equal(recent.Select(task => "task:" + task.Id), addresses.Skip(importedCount));
        Assert.Equal(externalCount + 7 - addresses.Length, navigation["remaining"]!.GetValue<int>());
        Assert.Equal("page:tasks:0", navigation["remainingEvidence"]!.ToString());
        Assert.Equal("scope:" + NestedScope, navigation["scopeEvidence"]!.ToString());
        Assert.DoesNotContain("task:candidate", addresses);
    }

    [Theory]
    [InlineData("opaque repeated text ")]
    [InlineData("汉字😀\"\\\n")]
    public void BoundedObjectivesRetainExactRetrievalAndCallOrOperationIdentity(string text)
    {
        var state = Ready(NestedScope);
        var scope = new TaskPlanSymbols(state.Plan!).Scopes.Single(site => site.Path == NestedScope).Source;
        var objective = string.Concat(Enumerable.Repeat(text, 80));
        scope.Tasks =
        [
            new() { Id = "reusable_call", Kind = "call", Group = "worker", Objective = objective },
            new() { Id = "operation_call", Kind = "operation", Operation = "service@v1/read", Objective = objective },
            new() { Id = "nested_container", Kind = "sequence", Objective = "Retain its existing child scope.",
                Body = new() { Tasks = [Value("child")] } }
        ];
        scope.Always.Clear();
        state.Construction!.OpenScopes = new TaskPlanSymbols(state.Plan!).Scopes.Select(site => site.Path).ToList();
        state.Catalog!.AllowedStepTypes = ["set", "mcp.call"];
        state.Catalog.Capabilities.Add(new() { Id = "service@v1/read", Version = "v1", Kind = "tool", StepType = "mcp.call", Server = "service", Method = "read", EffectKind = "read",
            InputSchema = new() { ["type"] = "object", ["properties"] = new JsonObject(), ["additionalProperties"] = false },
            OutputSchema = new() { ["type"] = "object", ["properties"] = new JsonObject(), ["additionalProperties"] = false } });
        Stage(state);
        var accepted = PlanningConstruction.Hash(state.Plan);
        var context = Context(state, review: false);
        var items = context["taskEvidence"]!["items"]!.AsArray();
        Assert.Equal("worker", items[0]!["group"]!.ToString());
        Assert.Equal("service@v1/read", items[1]!["operation"]!.ToString());
        Assert.Equal(1, items[2]!["scopeCount"]!.GetValue<int>());
        Assert.Equal("scope:/tasks/nested_container/body", Assert.Single(items[2]!["scopes"]!.AsArray())!.ToString());
        var directory = PlanningCompactConstruction.InterfaceDirectory(state, null, 0);
        Assert.Equal("worker", directory.Single(entry => entry?["task"]?.ToString() == "reusable_call")!["group"]!.ToString());
        Assert.Equal("service@v1/read", directory.Single(entry => entry?["task"]?.ToString() == "operation_call")!["operation"]!.ToString());
        foreach (var item in items.Take(2))
        {
            var excerpt = item!["objective"]!.ToString();
            Assert.False(item["objectiveTextComplete"]!.GetValue<bool>());
            Assert.StartsWith(excerpt, objective, StringComparison.Ordinal);
            Assert.InRange(Encoding.UTF8.GetByteCount(item["objective"]!.ToJsonString()), 1, 204);
            Assert.StartsWith("task-objective:" + item["task"] + "@", item["objectiveEvidence"]!.ToString(), StringComparison.Ordinal);
        }
        var address = items[0]!["objectiveEvidence"]!.ToString();
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, address, out var evidence));
        Assert.StartsWith(evidence!["text"]!.ToString(), objective, StringComparison.Ordinal);
        Assert.Equal(PlanningGraphCompiler.Fingerprint(objective), evidence["version"]!.ToString());
        Assert.Equal(accepted, PlanningConstruction.Hash(state.Plan));
    }

    [Fact]
    public void NavigationCannotGroundFindingsButItsTaskAddressRetrievesOriginalBindings()
    {
        var state = Ready(NestedScope);
        var accepted = PlanningConstruction.Hash(state.Plan);
        var context = Context(state, review: true);
        var item = context["taskEvidence"]!["items"]![0]!;
        var address = item["address"]!.ToString();
        var task = new TaskPlanSymbols(state.Plan!).Tasks[item["task"]!.ToString()].Task;
        PlanningConstruction.LoadEvidence(state, [address]);
        var reviewed = Context(state, review: true);
        var original = PlanningConstruction.TaskNode(task);
        original["scope"] = NestedScope;
        original["phase"] = "tasks";
        Assert.True(JsonNode.DeepEquals(original, reviewed["evidence"]![address]));
        Assert.Equal(7d, reviewed["evidence"]![address]!["outputs"]![0]!["value"]!["number"]!.GetValue<double>());
        Assert.Equal(accepted, PlanningConstruction.Hash(state.Plan));
        Assert.Equal(0, state.ReplanAttempts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OpenConditionalBranchCanReadTheClosedAlternativesExactExportContract(bool selectingBody)
    {
        const string otherwise = "/tasks/container/otherwise";
        var target = selectingBody ? NestedScope : otherwise;
        var counterpart = selectingBody ? otherwise : NestedScope;
        var state = Ready(NestedScope);
        var owner = state.Plan!.Root.Tasks.Single(task => task.Id == "container");
        owner.Kind = "conditional";
        owner.Condition = new() { Kind = "boolean", Boolean = true };
        owner.Otherwise = new();
        var other = selectingBody ? owner.Otherwise : owner.Body!;
        other.Outputs = [new("outcome", new() { Kind = "string", Text = "unavailable" })];
        var construction = state.Construction!;
        construction.Candidate = null;
        construction.OpenScopes = ["/root", target];
        var step = construction.Compact!.CurrentStep!;
        step.Scope = target;
        step.BaseHash = PlanningConstruction.Hash(state.Plan);

        var contract = Assert.IsType<JsonObject>(Navigation(state, review: false)["scopeOwner"]?["contract"]);
        Assert.Equal(counterpart, contract["matchExportsOfClosedScope"]!.ToString());
        Assert.Equal(new[] { "outcome" }, contract["names"]!.AsArray().Select(name => name!.ToString()));
        var address = contract["evidence"]!.ToString();
        var choices = PlanningConstruction.DraftRequest(state, repair: false).StructuredOutputSchema!["properties"]!["evidenceRequests"]!;
        Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(new JsonArray(address), choices));
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, address, out var original));
        Assert.Equal(counterpart, original!["scope"]!.ToString());
        Assert.False(original["consumable"]!.GetValue<bool>());
        Assert.Equal("string", original["outputs"]![0]!["schema"]!["type"]!.ToString());
        Assert.Equal(step.BaseHash, PlanningConstruction.Hash(state.Plan));
        Assert.Null(construction.Candidate);

        var longName = new string('x', 300);
        other.Outputs = [new(longName, new() { Kind = "string", Text = "unavailable" })];
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
        var bounded = Navigation(state, review: false)["scopeOwner"]!["contract"]!;
        Assert.Null(bounded["names"]);
        Assert.True(PlanningCompactConstruction.LoadEvidence(state, bounded["evidence"]!.ToString(), out var full));
        Assert.Equal(longName, full!["outputs"]![0]!["name"]!.ToString());

        construction.OpenScopes.Add(counterpart);
        Assert.Null(Navigation(state, review: false)["scopeOwner"]?["contract"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmptySelectedScopeExposesItsBoundedOwnerWithoutClaimingItsResult(bool review)
    {
        var state = Ready(NestedScope);
        var owner = state.Plan!.Root.Tasks.Single(task => task.Id == "container");
        owner.Objective = string.Concat(Enumerable.Repeat("Retain the cleanup boundary \"汉字😀\". ", 40));
        owner.Body!.Tasks.Clear(); owner.Body.Always.Clear();
        state.Construction!.OpenScopes = ["/root", NestedScope];
        Stage(state);
        var retained = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var context = Context(state, review);
        var navigation = context["taskEvidence"]!;
        Assert.Empty(navigation["items"]!.AsArray());
        Assert.Equal(0, navigation["count"]!.GetValue<int>());
        var entry = navigation["scopeOwner"]!;
        Assert.Equal("container", entry["task"]!.ToString());
        Assert.Equal("sequence", entry["kind"]!.ToString());
        Assert.Equal("/root", entry["scope"]!.ToString());
        Assert.Equal("task:container", entry["address"]!.ToString());
        Assert.Null(entry["body"]);
        Assert.False(entry["objectiveTextComplete"]!.GetValue<bool>());
        Assert.StartsWith(entry["objective"]!.ToString(), owner.Objective, StringComparison.Ordinal);
        Assert.InRange(Encoding.UTF8.GetByteCount(entry["objective"]!.ToJsonString()), 1, 204);
        Assert.Empty(context["interfaces"]!.AsArray());
        Assert.Equal(retained, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        if (!review)
        {
            var request = PlanningConstruction.DraftRequest(state, repair: false);
            var choices = request.StructuredOutputSchema!["properties"]!["evidenceRequests"]!;
            foreach (var address in new[] { entry["address"]!.ToString(), entry["objectiveEvidence"]!.ToString() })
                Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(new JsonArray(address), choices));
        }
        PlanningConstruction.LoadEvidence(state, [entry["address"]!.ToString()]);
        Assert.Equal(owner.Objective, state.Construction!.Evidence!["task:container"]!["objective"]!.ToString());
        Assert.Equal(PlanningGraphCompiler.Fingerprint(owner.Objective),
            PlanningCompactConstruction.LoadEvidence(state, entry["objectiveEvidence"]!.ToString(), out var original)
                ? original!["version"]!.ToString() : null);
        Assert.Equal(0, state.ReplanAttempts);
    }

    [Theory]
    [InlineData("/root", false)]
    [InlineData("/root", true)]
    [InlineData("/groups/worker/body", false)]
    [InlineData("/groups/worker/body", true)]
    public void RootAndReusableGroupScopesDoNotInventATaskOwner(string scope, bool review)
    {
        var current = Ready(scope);
        Assert.Null(Context(current, review)["taskEvidence"]?["scopeOwner"]);
    }

    [Fact]
    public void DiscoveryExposesOnlyTheSelectedOwnerAndItsExactEvidenceBeforeKindBinding()
    {
        var state = DiscoveryState(NestedScope);
        var owner = state.Plan!.Root.Tasks.Single(task => task.Id == "container");
        owner.Objective = string.Concat(Enumerable.Repeat("Retain the cleanup boundary \"汉字😀\". ", 40));
        var retained = JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession);
        var context = PlanningCompactConstruction.DiscoveryContext(state);
        var entry = context["scopeOwner"]!;
        Assert.Null(context["step"]!["kind"]);
        Assert.True(JsonNode.DeepEquals(Context(state, review: false)["taskEvidence"]!["scopeOwner"], entry));
        Assert.Equal("task:container", entry["address"]!.ToString());
        Assert.Equal("/root", entry["scope"]!.ToString());
        Assert.False(entry["objectiveTextComplete"]!.GetValue<bool>());
        Assert.InRange(Encoding.UTF8.GetByteCount(entry["objective"]!.ToJsonString()), 1, 204);
        Assert.Null(entry["body"]);
        Assert.Null(context["taskEvidence"]);
        Assert.DoesNotContain("nested_value", context.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("root_value", context.ToJsonString(), StringComparison.Ordinal);
        var choices = PlanningCompactConstruction.DiscoverySchema(state)["properties"]!["evidenceRequests"]!;
        foreach (var address in new[] { entry["address"]!.ToString(), entry["objectiveEvidence"]!.ToString() })
            Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(new JsonArray(address), choices));
        Assert.NotEmpty(PlanningContractValidation.ValidateInstanceFindings(new JsonArray("task:nested_value"), choices));
        Assert.Equal(retained, JsonSerializer.Serialize(state, PlanningJsonContext.Default.PlanningSession));
        PlanningConstruction.LoadEvidence(state, [entry["address"]!.ToString(), entry["objectiveEvidence"]!.ToString()]);
        Assert.Equal(owner.Objective, state.Construction!.Evidence!["task:container"]!["objective"]!.ToString());
        Assert.Equal(PlanningGraphCompiler.Fingerprint(owner.Objective),
            state.Construction!.Evidence[entry["objectiveEvidence"]!.ToString()]!["version"]!.ToString());
        Assert.Null(state.Construction!.Compact!.CurrentStep!.Kind);
        Assert.Equal(0, state.ReplanAttempts);
    }

    [Fact]
    public void UnrelatedTasksAndOwnerChildrenDoNotGrowTheDiscoveryRequest()
    {
        var state = DiscoveryState(NestedScope);
        var before = DiscoveryRequest(state);
        var owner = state.Plan!.Root.Tasks.Single(task => task.Id == "container");
        for (var index = 0; index < 100; index++)
        {
            state.Plan.Root.Tasks.Add(Value("unrelated_" + index));
            owner.Body!.Tasks.Add(Value("sibling_" + index));
            state.Plan.Groups.Add(new() { Id = "unrelated_group_" + index, Body = new() { Tasks = [Value("group_task_" + index)] } });
        }
        var after = DiscoveryRequest(state);
        Assert.Equal(before.Prompt, after.Prompt);
        Assert.Equal(before.StructuredOutputSchema!.ToJsonString(), after.StructuredOutputSchema!.ToJsonString());
        var measurement = PlanningRequestMeasurements.Measure(after, PlanningCompactConstruction.DiscoveryPurpose, 12000);
        Assert.Equal(measurement.CompleteRequestBytes, measurement.Components.Sum(component => component.SerializedBytes));
    }


    [Fact]
    public async Task AlreadyIssuedDiscoveryWithoutOwnerResumesExactBytesWithoutNewAccounting()
    {
        var state = DiscoveryState(NestedScope);
        var context = PlanningCompactConstruction.DiscoveryContext(state);
        context.Remove("scopeOwner");
        var schema = PlanningCompactConstruction.DiscoverySchema(state);
        foreach (var alternative in schema["properties"]!["evidenceRequests"]!["anyOf"]!.AsArray())
            if (alternative?["items"]?["enum"] is JsonArray choices)
                foreach (var choice in choices.Where(choice => choice?.ToString() == "task:container").ToArray())
                    choices.Remove(choice);
        var issued = PlanningCompactConstruction.Request(PlanningCompactConstruction.DiscoveryGuidance(state), context, schema,
            PlanningCompactConstruction.DiscoveryPurpose);
        issued = PlanningModelCalls.PrepareRequest(state, PlanningCompactConstruction.DiscoveryPurpose, issued.Prompt, issued.StructuredOutputSchema!.AsObject(), 8192, null, out var evidenceMap);
        state.PendingCall = new() { Id = issued.ClientRequestId!, Purpose = PlanningCompactConstruction.DiscoveryPurpose, Request = issued, EvidenceAddresses = evidenceMap };
        state.ModelCalls = 1;
        state = PlannerFixture.Clone(state);
        var saved = JsonSerializer.Serialize(state.PendingCall!.Request, PlanningJsonContext.Default.LLMRequest);
        var retained = PlanningConstruction.Hash(state.Plan);
        var runtime = new TestRuntime { Respond = (request, _) =>
        {
            Assert.Equal(saved, JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
            var response = new JsonObject { ["evidenceRequests"] = new JsonArray("requirement:req_0"),
                ["binding"] = null, ["discoveryRequests"] = null, ["reselectStep"] = null, ["clarifications"] = null };
            return new() { Json = PlanningCorpus.Transport(response, request.StructuredOutputSchema!.AsObject(), request.StructuredOutputSchema.AsObject()) };
        } };
        runtime.CaptureIssued(state.PendingCall!);
        var next = DiscoveryRequest(state);
        Assert.NotEqual(saved, JsonSerializer.Serialize(next, PlanningJsonContext.Default.LLMRequest));
        await PlanningModelCalls.CallAsync(state, runtime, PlanningCompactConstruction.DiscoveryPurpose,
            next.Prompt, next.StructuredOutputSchema!.AsObject(), PlannerFixture.Ct, 8192);
        Assert.Equal(1, state.ModelCalls);
        Assert.Equal(0, state.ReplanAttempts);
        Assert.Single(runtime.Calls);
        Assert.Null(state.PendingCall);
        Assert.Equal(retained, PlanningConstruction.Hash(state.Plan));
    }

    private static PlanningSession DiscoveryState(string scope)
    {
        var state = Ready(scope);
        state.Construction!.Candidate = null;
        state.Construction!.Compact!.CurrentStep!.Kind = null;
        state.Construction!.Compact!.CurrentStep.DiscoveryComplete = false;
        return state;
    }

    private static LLMRequest CanonicalRequest(LLMRequest request, PlanningEvidenceAddresses? addresses, string purpose)
    {
        var canonical = PlanningModelCalls.CanonicalEvidenceRequest(new()
        { Id = request.ClientRequestId!, Purpose = purpose, Request = request, EvidenceAddresses = addresses });
        if (canonical.StructuredOutputSchema?["$defs"] is JsonObject)
            canonical.StructuredOutputSchema = PlanningSchemas.Compact(canonical.StructuredOutputSchema.AsObject(), preserveDescriptions: true);
        return canonical;
    }

    private static LLMRequest DiscoveryRequest(PlanningSession state) => PlanningCompactConstruction.Request(
        PlanningCompactConstruction.DiscoveryGuidance(state), PlanningCompactConstruction.DiscoveryContext(state),
        PlanningCompactConstruction.DiscoverySchema(state), PlanningCompactConstruction.DiscoveryPurpose);

    private static PlanningSession Ready(string scope)
    {
        const string requirement = "Preserve the requested values and complete their declared processing.";
        var state = new PlanningSession { Request = new() { TenantId = "accepted-task-navigation", Prompt = requirement } };
        PlanningSessionCreation.Capture(state);
        // Directory-only fixtures contain unresolved synthetic plans and exercise authoring navigation, not a passed business review.

        state.Revision = 1; state.Status = PlanningStatus.Generating;
        PlanningCompactConstruction.InitializeSources(state);
        var construction = state.Construction!;
        var compact = construction.Compact!;
        foreach (var source in compact.Sources) source.Indexed = true;
        compact.RequirementSources["req_0"] = [compact.Sources[0].Id];
        state.Requirements = new() { Outcomes = [new("req_0", requirement)], Inputs = [], Outputs = [] };
        construction.Requirements = [new() { Id = "req_0" }];
        state.Catalog = new();
        state.Plan = new()
        {
            Root = new() { Tasks = [Value("root_value"), new() { Id = "container", Kind = "sequence", Objective = "Process the declared values.",
                Body = new() { Tasks = [Value("nested_value"), new() { Id = "child_container", Kind = "sequence", Objective = "Keep its child isolated.",
                    Body = new() { Tasks = [Value("child_value")] } }], Always = [Value("cleanup_value")] } }] },
            Groups = [new() { Id = "worker", Body = new() { Tasks = [Value("group_value")] } }]
        };
        construction.OpenScopes = new TaskPlanSymbols(state.Plan).Scopes.Select(site => site.Path).ToList();
        PlanningCompactConstruction.SelectBlock(state, new JsonObject
        {
            ["objective"] = requirement, ["requirementIds"] = new JsonArray("req_0"),
            ["informationNeeds"] = new JsonArray(), ["expectedResults"] = new JsonArray(requirement),
            ["dependencies"] = new JsonArray(), ["successCriteria"] = new JsonArray("Preserve the exact original values and declared result.")
        });
        compact.CurrentStep = new() { BlockId = state.Construction!.Compact!.CurrentBlockId, Id = "selected", Scope = scope, Kind = "value", Objective = "Retain the next declared value.",
            RequirementIds = ["req_0"], DiscoveryComplete = true };
        Stage(state);
        return state;
    }

    private static PlanningSession OperationState(string scope)
    {
        var state = Ready(scope);
        var capability = new PlanningCapability { Id = "create_resource", Version = "v1", Kind = "tool", StepType = "mcp.call",
            Server = "resource", Method = "create", EffectKind = "write", Description = "Create a resource at the exact target.",
            InputSchema = new() { ["type"] = "object", ["properties"] = new JsonObject { ["target"] = new JsonObject { ["type"] = "string" } },
                ["required"] = new JsonArray("target"), ["additionalProperties"] = false },
            OutputSchema = new() { ["type"] = "object", ["properties"] = new JsonObject { ["resource"] = new JsonObject { ["type"] = "string" } },
                ["required"] = new JsonArray("resource"), ["additionalProperties"] = false } };
        state.Catalog = new() { AllowedStepTypes = ["mcp.call"], Capabilities = [capability] };
        state.Discovery.Resolved = [capability];
        var target = new TaskPlanSymbols(state.Plan!).Scopes.Single(site => site.Path == scope).Source;
        target.Tasks.Add(new() { Id = "accepted_operation", Kind = "operation", Operation = capability.Id,
            Objective = "Create the resource at its declared target.", DependsOn = [target.Tasks[0].Id],
            Condition = new() { Kind = "boolean", Boolean = true }, Requires = new() { Kind = "boolean", Boolean = true },
            Inputs = [new("target", new() { Kind = "string", Text = "workspace/完整\"target\"\n" })] });
        StageOperation(state);
        return state;
    }

    private static void StageOperation(PlanningSession state)
    {
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Kind = "operation"; step.OperationIds = ["create_resource"];
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
        state.Construction!.Candidate = PlanningConstruction.Apply(state, new() { Scope = step.Scope, RequirementIds = ["req_0"],
            Tasks = [new() { Id = "candidate", Kind = "operation", Operation = "create_resource", Objective = "Create the next resource.",
                Inputs = [new("target", new() { Kind = "string", Text = "workspace/next" })] }] });
    }

    private static void Stage(PlanningSession state, List<string>? dependencies = null)
    {
        var step = state.Construction!.Compact!.CurrentStep!;
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
        var task = Value("candidate");
        task.DependsOn = dependencies ?? [];
        state.Construction!.Candidate = PlanningConstruction.Apply(state, new()
            { Scope = step.Scope, Tasks = [task], RequirementIds = ["req_0"] });
    }
    private static PlanTask Value(string id) => new() { Id = id, Kind = "value", Objective = "Preserve the declared value.",
        Outputs = [new("value", new() { Kind = "number", Number = 7 })] };
    private static JsonObject Context(PlanningSession state, bool review) => PlanningCompactConstruction.Context(state, review);
    private static JsonObject Navigation(PlanningSession state, bool review) => Context(state, review)["taskEvidence"]!.AsObject();
    private static string[] Addresses(JsonObject navigation) => navigation["items"]!.AsArray().Select(item => item!["address"]!.ToString()).ToArray();
    private static PlanningRequestMeasurement Measure(PlanningSession state, bool review)
    {
        var purpose = review ? PlanningConstruction.LocalPurpose : PlanningConstruction.DraftPurpose;
        var request = review ? HybridWorkflowPlanner.CreateConstructionReviewRequest(state, global: false).Request :
            PlanningCompactConstruction.Request(PlanningCompactConstruction.DraftGuidance(state), Context(state, review: false),
                PlanningCompactConstruction.DraftSchema(state), purpose);
        return PlanningRequestMeasurements.Measure(request, purpose, review ? 8000 : 16000);
    }
}
