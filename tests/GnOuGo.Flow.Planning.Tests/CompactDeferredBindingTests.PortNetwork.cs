using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Planning.Examples;

namespace GnOuGo.Flow.Planning.Tests;

public sealed partial class CompactDeferredBindingTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task RequiredNestedObservationsFeedDistinctConsumersBeforeCallerClosure(bool reverse, bool fresh)
    {
        var goal = "Read the current load record of berth Amber. Use its pier to get the tide. " +
            "Check the load and tide together, then use the clearance to read the berth capacity. " +
            "Return the boolean clearance as safe and the integer capacity as room.";
        const string quote = "Read capacity again after the first observation";
        if (fresh) goal += " " + quote + " and return it as updated.";
        static JsonObject Number() => new() { ["type"] = "integer" };
        static JsonObject Flag() => new() { ["type"] = "boolean" };
        var service = new MockMcpServerConfig { Description = "Berth registry." };
        void Add(string name, string description, JsonObject input, JsonObject output) =>
            service.Tools.Add(new() { Name = name, Description = description, EffectKind = "read",
                InputSchema = input, OutputSchema = output });
        Add("weigh", "Current load record for a berth.", NetworkFields(("berth", PlanningSchemas.Type("string"))),
            NetworkFields(("record", NetworkFields(("load", Number()), ("pier", Number())))));
        Add("ocean", "Tide at the given pier.", NetworkFields(("pier", Number())), NetworkFields(("tide", Number())));
        Add("assess", "Clearance for a given load and tide.", NetworkFields(("load", Number()), ("tide", Number())), NetworkFields(("clearance", Flag())));
        Add("space", "Capacity for a cleared pier.", NetworkFields(("pier", Number()), ("clearance", Flag())), NetworkFields(("capacity", Number())));
        Add("old", "Previous load by pier.", NetworkFields(("pier", Number())), NetworkFields(("load", Number())));
        if (reverse) service.Tools.Reverse();
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("registry", service);
        var runtime = new TestRuntime(new WorkflowEngine { LLMClient = new RejectInference(), McpClientFactory = factory });
        var state = CapturedDecisionExecutionTests.Capture(goal);
        var calls = new List<string>();
        runtime.Respond = (request, phase) =>
        {
            calls.Add(phase);
            var view = OriginalContext(request);
            var schema = request.StructuredOutputSchema!;
            Assert.Empty(PlanningContractValidation.ValidateSchema(schema, true));
            if (schema["properties"]?["readingV2"] is not null)
                return new() { Json = JsonNode.Parse("""{"readingV2":{"claims":[{"role":"identifier","source":"Amber"}]}}""") };
            if (phase == PlanningCompactConstruction.IntentPurpose)
                return new() { Json = JsonNode.Parse(fresh ?
                    """{"intent":{"singleBlock":{"outputs":[{"name":"safe","type":"boolean"},{"name":"room","type":"integer"},{"name":"updated","type":"integer"}],"exactSteps":null}}}""" : """
                    {"intent":{"singleBlock":{"outputs":[{"name":"safe","type":"boolean"},{"name":"room","type":"integer"}],"exactSteps":null}}}
                    """) };
            if (phase == PlanningCompactConstruction.ImplementationPurpose) return InspectRegistry(request, view);
            if (phase == PlanningCompactConstruction.DiscoveryPurpose)
            {
                Assert.Contains("weigh", view["possibleSources"]!.ToJsonString());
                return Wire(request, JsonNode.Parse("""
                    {"binding":{"kind":"operation","operationIds":["weigh","ocean","assess","space"]}}
                    """)!.AsObject());
            }
            if (phase == PlanningConstruction.GlobalPurpose)
            {
                Assert.Equal(fresh ? 5 : 4, view["actions"]!.AsArray().Count);
                return Wire(request, BusinessReviewProtocolTests.Report("ok"));
            }
            Assert.Equal(PlanningConstruction.DraftPurpose, phase);
            if (view["portSources"] is JsonObject directory)
            {
                string Key(string port) => directory.Single(pair => pair.Value!["port"]?.ToString() == port).Key;
                var decision = JsonNode.Parse("""
                    {"extension":{"bindings":{"step_1":{"berth":{"literal":"Amber"}},"step_2":{},"step_3":{},"step_4":{}}}}
                    """)!.AsObject();
                var fields = decision["extension"]!["bindings"]!;
                fields["step_2"]!["pier"] = Key("pier");
                fields["step_3"]!["load"] = Key("load");
                fields["step_3"]!["tide"] = Key("tide");
                fields["step_4"]!["pier"] = Key("pier");
                fields["step_4"]!["clearance"] = Key("clearance");
                var reply = Wire(request, decision);
                Assert.Empty(PlanningModelCalls.ValidateResponseFindings(reply.Json!, schema));
                var future = reply.Json!.DeepClone();
                future["choiceV1"]!["extension"]!["bindings"]!["step_2"]!["pier"] = Key("capacity");
                Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(future, schema));
                return reply;
            }
            Assert.NotNull(view["returnToCaller"]);
            if (fresh && view["accepted"]!["root"]!["tasks"]!.AsArray().Count == 4)
                return new() { Json = new JsonObject { ["step"] = new JsonObject { ["kind"] = "contribute",
                    ["observeAgain"] = "step_4", ["quote"] = quote } } };
            var delivery = JsonNode.Parse("""
                {"step":{"kind":"contribute","returnValues":{"safe":{"kind":"output","source":"step_3","port":"clearance"},
                "room":{"kind":"output","source":"step_4","port":"capacity"}}}}
                """)!.AsObject();
            if (fresh)
            {
                var tasks = view["accepted"]!["root"]!["tasks"]!.AsArray();
                Assert.DoesNotContain("observeAgain", schema.ToJsonString());
                delivery["step"]!["returnValues"]!["updated"] = new JsonObject { ["kind"] = "output",
                    ["source"] = tasks[^1]!["id"]!.DeepClone(), ["port"] = "capacity" };
            }
            return Wire(request, delivery);
        };
        for (var turn = 0; turn < 12 && state.Status != PlanningStatus.FinalReview; turn++)
        {
            state = PlannerFixture.Clone(await Advance(state, runtime));
            Assert.Empty(state.Diagnostics);
            if (state.Plan?.Root.Tasks.Count == 4 && state.Plan.Root.Outputs.Count == 0)
                Assert.Empty(state.Construction!.Checkpoints[^1].Step!.CloseRequirementIds);
        }
        Assert.Equal(PlanningStatus.FinalReview, state.Status);
        Assert.Equal(fresh ? 5 : 4, state.Plan!.Root.Tasks.Count);
        if (fresh)
        {
            var next = state.Plan.Root.Tasks[^1];
            Assert.Equal("step_4", Assert.Single(next.DependsOn));
            Assert.Equal(next.Id, state.Plan.Root.Outputs[2].Value.Source);
            Assert.Equal(state.Plan.Root.Tasks[3].Operation, next.Operation);
        }
        Assert.Equal("pier", state.Plan.Root.Tasks[1].Inputs[0].Value.Port);
        Assert.Equal("load", state.Plan.Root.Tasks[2].Inputs.Single(input => input.Name == "load").Value.Port);
        Assert.Equal(["step_3", "step_4"], state.Plan.Root.Outputs.Take(2).Select(output => output.Value.Source));
        Assert.Single(calls, phase => phase == PlanningConstruction.GlobalPurpose);
        Assert.Null(state.ApprovedHash);
    }
    private static JsonObject NetworkFields(params (string Name, JsonObject Schema)[] ports)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var (name, type) in ports)
        {
            properties[name] = type;
            required.Add(name);
        }
        return new() { ["type"] = "object", ["properties"] = properties,
            ["required"] = required, ["additionalProperties"] = false };
    }
    private static LLMResponse InspectRegistry(LLMRequest request, JsonObject view)
    {
        var schema = request.StructuredOutputSchema!;
        var source = view["providerRequests"]!["items"]!.AsArray().First(r => r!["description"]!.ToString().Contains("registry", StringComparison.Ordinal))!;
        return Wire(request, new() { ["baseHash"] = schema["properties"]!["baseHash"]!["enum"]![0]!.DeepClone(), ["step"] = new JsonObject
        {
            ["kind"] = "inspect", ["scope"] = "/root", ["closeRequirementIds"] = new JsonArray(), ["outputNames"] = new JsonArray(),
            ["discoveryRequests"] = new JsonArray(new JsonObject
            {
                ["sourceId"] = source["sourceId"]!.DeepClone(), ["focusId"] = source["focusId"]!.DeepClone(),
                ["cursor"] = null, ["operationIds"] = null, ["query"] = null, ["justification"] = "Find required registry operations."
            })
        } });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ControlInputsAndExportsStayBoundAcrossCheckpoints(bool loop)
    {
        var config = new MockMcpServerConfig { Description = "Train registry." };
        JsonObject text = new() { ["type"] = "string" };
        config.Tools.Add(new() { Name = "train", EffectKind = "read",
            Description = loop ? "Read the carriages of a train." : "Check whether a train is cancelled.",
            InputSchema = NetworkFields(("train", text.DeepClone().AsObject())),
            OutputSchema = loop
                ? NetworkFields(("cars", new() { ["type"] = "array", ["items"] = text.DeepClone(), ["maxItems"] = 9 }))
                : NetworkFields(("cancelled", PlanningSchemas.Type("boolean"))) });
        config.Tools.Add(new() { Name = "tickets", EffectKind = "read", Description = "Read ticket allowance by code.",
            InputSchema = NetworkFields(("code", text)), OutputSchema = NetworkFields(("seats", PlanningSchemas.Type("integer"))) });
        var factory = new InMemoryMcpClientFactory();
        factory.RegisterServer("registry", config);
        var runtime = new TestRuntime(new WorkflowEngine { LLMClient = new RejectInference(), McpClientFactory = factory });
        var state = CapturedDecisionExecutionTests.Capture(loop
            ? "Read train Polar, then for every carriage in order (at most 9) read the ticket allowance. Return the array allowances and its length size."
            : "Check whether train Polar is cancelled. If cancelled return 0, otherwise get its ticket allowance by code Polar. Return capacity.");
        var checks = 0;
        var availability = 0;
        runtime.Respond = (request, phase) =>
        {
            var view = OriginalContext(request);
            if (request.StructuredOutputSchema!["properties"]?["readingV2"] is JsonObject menu)
            {
                Assert.DoesNotContain("chain", menu.ToJsonString());
                Assert.Null(view["step"]);
                Assert.Null(view["actions"]);
                if (++availability == 1)
                {
                    Assert.DoesNotContain("clarifications", menu.ToJsonString());
                    return new() { Json = JsonNode.Parse("""{"readingV2":{"checkAvailability":"missing_input"}}""") };
                }
                Assert.Equal(2, availability);
                Assert.Contains("seats", view["portsByMeaning"]!.ToJsonString());
                Assert.DoesNotContain("checkAvailability", menu.ToJsonString());
                Assert.Contains("clarifications", menu.ToJsonString());
                return new() { Json = JsonNode.Parse("""{"readingV2":{"claims":[{"role":"identifier","source":{"quote":"Polar","occurrence":1}}]}}""") };
            }
            if (phase == PlanningCompactConstruction.IntentPurpose)
                return new() { Json = JsonNode.Parse(loop ?
                    """{"intent":{"singleBlock":{"outputs":[{"name":"allowances","type":"integer[]"},{"name":"size","type":"integer"}],"numberRole":"limit"}}}""" :
                    """{"intent":{"singleBlock":{"outputs":[{"name":"capacity","type":"integer"}],"exactSteps":null}}}""") };
            if (phase == PlanningCompactConstruction.ImplementationPurpose) return InspectRegistry(request, view);
            if (phase == PlanningCompactConstruction.DiscoveryPurpose)
                return Wire(request, new() { ["binding"] = new JsonObject { ["kind"] = loop ? "foreach" : "conditional",
                    ["operationIds"] = new JsonArray("train", "tickets") } });
            if (phase == PlanningConstruction.GlobalPurpose)
            {
                checks++;
                return Wire(request, BusinessReviewProtocolTests.Report("ok"));
            }
            Assert.Equal(PlanningConstruction.DraftPurpose, phase);
            if (view["portSources"] is not null)
            {
                Assert.Equal(loop ? "foreach" : "conditional", view["control"]!.ToString());
                return Wire(request, JsonNode.Parse(loop ?
                    """{"extension":{"bindings":{"step_1":{"train":{"literal":"Polar"}},"foreach":{"over":"v1","itemLimit":9,"export":"seats"},"step_2":{"code":"v2"}}}}""" :
                    """{"extension":{"bindings":{"step_1":{"train":{"literal":"Polar"}},"conditional":{"test":"v1","when":false,"export":"seats","otherwise":{"literal":0}},"step_2":{"code":{"literal":"Polar"}}}}}""")!.AsObject());
            }
            Assert.NotNull(view["returnToCaller"]);
            var source = view["accepted"]!["root"]!["tasks"]![1]!["id"]!.ToString();
            var value = new JsonObject { ["kind"] = "output", ["source"] = source, ["port"] = "seats" };
            var returns = new JsonObject { [loop ? "allowances" : "capacity"] = value };
            if (loop) returns["size"] = new JsonObject { ["kind"] = "array_length", ["items"] = new JsonArray(value.DeepClone()) };
            return Wire(request, new() { ["step"] = new JsonObject { ["kind"] = "contribute", ["returnValues"] = returns } });
        };
        for (var turn = 0; turn < 12 && state.Status != PlanningStatus.FinalReview; turn++)
        {
            state = PlannerFixture.Clone(await Advance(state, runtime));
            if (availability == 1) Assert.Equal(PlanningCompactConstruction.CheckAvailability, Assert.Single(state.Diagnostics).Code);
            else Assert.Empty(state.Diagnostics);
        }
        Assert.Equal(PlanningStatus.FinalReview, state.Status);
        Assert.Equal(2, availability);
        Assert.Equal(1, checks);
        var control = state.Plan!.Root.Tasks[1];
        Assert.Single(control.Body!.Tasks);
        Assert.Equal(control.Id, state.Plan.Root.Outputs[0].Value.Source);
        if (loop)
        {
            Assert.Equal("item", control.Body.Tasks[0].Inputs[0].Value.Kind);
            Assert.Equal("array_length", state.Plan.Root.Outputs[1].Value.Kind);
            Assert.False(control.Parallel);
        }
        else
        {
            Assert.Equal("not", control.Condition!.Predicate);
            Assert.Empty(control.Otherwise!.Tasks);
            Assert.Equal(0, control.Otherwise.Outputs[0].Value.Number);
        }
        Assert.Null(state.ApprovedHash);
    }
}
