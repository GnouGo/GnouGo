using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Planning.Examples;

namespace GnOuGo.Flow.Planning.Tests;

public sealed partial class CompactDeferredBindingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RequiredNestedObservationsFeedDistinctConsumersBeforeCallerClosure(bool reverse)
    {
        const string goal = "Read the current load record of berth Amber. Use its pier to get the tide. " +
            "Check the load and tide together, then use the clearance to read the berth capacity. " +
            "Return the boolean clearance as safe and the integer capacity as room.";
        static JsonObject Fields(params (string Name, JsonObject Schema)[] ports)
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
        static JsonObject Number() => new() { ["type"] = "integer" };
        static JsonObject Flag() => new() { ["type"] = "boolean" };
        var service = new MockMcpServerConfig { Description = "Berth registry." };
        void Add(string name, string description, JsonObject input, JsonObject output) =>
            service.Tools.Add(new() { Name = name, Description = description, EffectKind = "read",
                InputSchema = input, OutputSchema = output });
        Add("weigh", "Current load record for a berth.", Fields(("berth", PlanningSchemas.Type("string"))),
            Fields(("record", Fields(("load", Number()), ("pier", Number())))));
        Add("ocean", "Tide at the given pier.", Fields(("pier", Number())), Fields(("tide", Number())));
        Add("assess", "Clearance for a given load and tide.", Fields(("load", Number()), ("tide", Number())), Fields(("clearance", Flag())));
        Add("space", "Capacity for a cleared pier.", Fields(("pier", Number()), ("clearance", Flag())), Fields(("capacity", Number())));
        Add("old", "Previous load by pier.", Fields(("pier", Number())), Fields(("load", Number())));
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
                return new() { Json = JsonNode.Parse("""
                    {"intent":{"singleBlock":{"outputs":[{"name":"safe","type":"boolean"},{"name":"room","type":"integer"}],"exactSteps":null}}}
                    """) };
            if (phase == PlanningCompactConstruction.ImplementationPurpose)
            {
                var source = view["providerRequests"]!["items"]!.AsArray().First(r => r!["description"]!.ToString().Contains("registry", StringComparison.Ordinal))!;
                return Wire(request, new() { ["baseHash"] = schema["properties"]!["baseHash"]!["enum"]![0]!.DeepClone(), ["step"] = new JsonObject
                {
                    ["kind"] = "inspect", ["scope"] = "/root", ["closeRequirementIds"] = new JsonArray(), ["outputNames"] = new JsonArray(),
                    ["discoveryRequests"] = new JsonArray(new JsonObject
                    {
                        ["sourceId"] = source["sourceId"]!.DeepClone(), ["focusId"] = source["focusId"]!.DeepClone(),
                        ["cursor"] = null, ["operationIds"] = null, ["query"] = null, ["justification"] = "Find tide and clearance reads."
                    })
                } });
            }
            if (phase == PlanningCompactConstruction.DiscoveryPurpose)
            {
                Assert.Contains("weigh", view["possibleSources"]!.ToJsonString());
                return Wire(request, JsonNode.Parse("""
                    {"binding":{"kind":"operation","operationIds":["weigh","ocean","assess","space"]}}
                    """)!.AsObject());
            }
            if (phase == PlanningConstruction.GlobalPurpose)
            {
                Assert.Equal(4, view["actions"]!.AsArray().Count);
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
            return Wire(request, JsonNode.Parse("""
                {"step":{"kind":"contribute","returnValues":{"safe":{"kind":"output","source":"step_3","port":"clearance"},
                "room":{"kind":"output","source":"step_4","port":"capacity"}}}}
                """)!.AsObject());
        };
        for (var turn = 0; turn < 12 && state.Status != PlanningStatus.FinalReview; turn++)
        {
            state = PlannerFixture.Clone(await Advance(state, runtime));
            Assert.Empty(state.Diagnostics);
            if (state.Plan?.Root.Tasks.Count == 4 && state.Plan.Root.Outputs.Count == 0)
                Assert.Empty(state.Construction!.Checkpoints[^1].Step!.CloseRequirementIds);
        }
        Assert.Equal(PlanningStatus.FinalReview, state.Status);
        Assert.Equal(4, state.Plan!.Root.Tasks.Count);
        Assert.Equal("pier", state.Plan.Root.Tasks[1].Inputs[0].Value.Port);
        Assert.Equal("load", state.Plan.Root.Tasks[2].Inputs.Single(input => input.Name == "load").Value.Port);
        Assert.Equal(["step_3", "step_4"], state.Plan.Root.Outputs.Select(output => output.Value.Source));
        Assert.Single(calls, phase => phase == PlanningConstruction.GlobalPurpose);
        Assert.Null(state.ApprovedHash);
    }
}
