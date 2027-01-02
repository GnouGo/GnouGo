using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning;

namespace GnOuGo.Planning.Examples;

/// <summary>Explicit responses for a current-protocol literal workflow, using ordinary indexing, drafting and review.</summary>
public static class CurrentPlanningFixture
{
    public static JsonObject Intent(JsonObject context, JsonArray? inputs = null, JsonArray? outputs = null) => new()
    {
        ["clauses"] = new JsonArray(new JsonObject { ["text"] = context["sources"]![0]!["text"]!.DeepClone(),
            ["kind"] = "requirement", ["inputs"] = inputs?.DeepClone() ?? new JsonArray(),
            ["outputs"] = outputs?.DeepClone() ?? new JsonArray() })
    };

    public static async Task<PlanningSession> LiteralAsync(string tenantId, string? sessionId, PlanningPolicy? policy, CancellationToken ct, bool selectFirstBlock = false)
        => await RunAsync(tenantId, sessionId, policy, interruptReview: false, ct, selectFirstBlock);

    public static async Task<PlanningSession> PendingLiteralReviewAsync(string tenantId, string sessionId, CancellationToken ct, bool selectFirstBlock = false)
        => await RunAsync(tenantId, sessionId, null, interruptReview: true, ct, selectFirstBlock);

    private static async Task<PlanningSession> RunAsync(string tenantId, string? sessionId, PlanningPolicy? policy, bool interruptReview, CancellationToken ct, bool selectFirstBlock)
    {
        var state = new PlanningSession { Request = new()
        {
            TenantId = tenantId, SessionId = sessionId ?? Guid.NewGuid().ToString("N"), Name = "literal-result",
            Prompt = "Return the required public numeric result named result with value 42.",
            Policy = policy ?? new(), Options = new() { ["automatic_correction"] = true, ["benchmark_planning_elapsed_ms"] = 18_000_000L }
        } };
        var runtime = new WorkflowPlanningRuntime(new WorkflowEngine { LLMClient = new LiteralModel(interruptReview, selectFirstBlock: selectFirstBlock) }, (_, _) => Task.CompletedTask);
        var planner = new HybridWorkflowPlanner();
        for (var advance = 0; advance < 40 && !PlanningStatus.IsWaiting(state.Status) && !PlanningStatus.IsTerminal(state.Status); advance++)
            state = await planner.AdvanceAsync(state, new() { ExpectedRevision = state.Revision }, runtime, ct);
        if (interruptReview && state.PendingCall?.Purpose == "construction_global_judge")
        { state.Status = PlanningStatus.Generating; return state; }
        if (state.Status != PlanningStatus.FinalReview)
            throw new InvalidOperationException("Current literal fixture failed: " + state.Status + "; " +
                string.Join("; ", state.Diagnostics.Select(diagnostic => diagnostic.Code + ":" + diagnostic.Message)));
        PlanningArtifactApproval.Verify(state);
        return state;
    }

    public sealed class LiteralModel(bool interruptReview = false, Action<LLMRequest>? onRequest = null,
        IReadOnlyList<PlanningQuestion>? questions = null, bool selectFirstBlock = false) : ILLMClient, ILLMCapabilityResolver
    {
        private bool _asked;
        public Task<int?> InputTokenAllowanceAsync(string? provider, string model, int outputTokens, CancellationToken ct) => Task.FromResult<int?>(128000);
        public Task<bool?> SupportsStructuredOutputAsync(string? provider, string model, CancellationToken ct) => Task.FromResult<bool?>(true);
        public Task<IReadOnlyList<string>?> SupportedReasoningLevelsAsync(string? provider, string model, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>?>(["medium"]);
        public Task<LLMResponse> CallAsync(LLMRequest request, CancellationToken ct)
        {
            onRequest?.Invoke(request);
            var schema = request.StructuredOutputSchema!.AsObject();
            var context = JsonNode.Parse(request.Prompt[(request.Prompt.LastIndexOf('\n') + 1)..])!.AsObject();
            var purpose = schema["title"]!.ToString();
            if (interruptReview && purpose == "construction_global_judge") throw new IOException("Interrupted at the exact issued review request.");
            if (!_asked && questions is not null && purpose == "construction_intent")
            {
                _asked = true;
                var clarification = new JsonObject { ["sourceId"] = context["sources"]![0]!["id"]!.DeepClone(),
                    ["clarifications"] = JsonSerializer.SerializeToNode(questions.ToList(), PlanningJsonContext.Default.ListPlanningQuestion) };
                return Task.FromResult(new LLMResponse { Json = PlanningCorpus.Transport(clarification, schema, schema),
                    Usage = new JsonObject { ["input_tokens"] = 10, ["output_tokens"] = 5 } });
            }
            var response = purpose switch
            {
                "construction_intent" when schema["properties"]?["intent"]?["anyOf"] is JsonArray menu &&
                    menu.Any(branch => branch?["properties"]?["index"] is not null) =>
                    selectFirstBlock ? new JsonObject { ["singleBlock"] = new JsonObject
                    {
                        // Transport projects the literal response onto the issued count or role schema.
                        ["outputs"] = new JsonArray(new JsonObject { ["name"] = "result", ["type"] = "number" }),
                        ["numberRole"] = "value", ["exactSteps"] = null
                    } } : new JsonObject { ["index"] = "detailed_interface" },
                "construction_intent" when context["sources"]![0]!["fragmentsV1"] is not null =>
                    new JsonObject { ["clauses"] = new JsonArray(), ["remainder"] = new JsonObject
                    {
                        ["kind"] = "requirement", ["inputs"] = new JsonArray(),
                        ["outputs"] = JsonSerializer.SerializeToNode(new List<TaskInput> { new() { Name = "result", Type = new() { Kind = "number" } } },
                            PlanningJsonContext.Default.ListTaskInput)
                    } },
                "construction_intent" when selectFirstBlock => new JsonObject { ["singleBlock"] = new JsonObject {
                    ["block"] = Block(), ["inputs"] = new JsonArray(), ["outputs"] = Index(context)["clauses"]![0]!["outputs"]!.DeepClone() } },
                "construction_intent" => Index(context),
                "construction_select" => new JsonObject
                { ["action"] = new JsonObject { ["kind"] = "block", ["block"] = Block() } },
                "construction_implementation" => new JsonObject
                {
                    ["baseHash"] = schema["properties"]!["baseHash"]!["enum"]![0]!.DeepClone(),
                    ["step"] = new JsonObject { ["scope"] = "/root", ["kind"] = "value",
                        ["operationIds"] = new JsonArray(),
                        ["inputs"] = new JsonArray(), ["dependencyTaskIds"] = new JsonArray(),
                        ["closeRequirementIds"] = new JsonArray("req_0"), ["outputNames"] = new JsonArray("result") }
                },
                "construction_draft" when schema["properties"]?["step"] is not null && context["acceptedTasks"] is not null =>
                    new JsonObject { ["step"] = new JsonObject { ["kind"] = "navigate", ["need"] = "other_action" } },
                "construction_draft" => new JsonObject
                {
                    ["baseHash"] = context["baseHash"]!.DeepClone(),
                    ["extension"] = JsonSerializer.SerializeToNode(new PlanningConstructionExtension
                    {
                        Scope = "/root", RequirementIds = ["req_0"], CloseScopes = ["/root"], CompleteBlock = true, Complete = true,
                        Tasks = [new() { Id = "result", Kind = "value", Objective = "Return the original required number.",
                            Outputs = [new("value", new() { Kind = "number", Number = 42 })] }],
                        Outputs = [new("result", new() { Kind = "output", Source = "result", Port = "value" })]
                    }, PlanningJsonContext.Default.PlanningConstructionExtension)
                },
                "construction_local_judge" or "construction_global_judge" => new JsonObject
                    { ["decision"] = new JsonObject { ["verdict"] = "ok", ["reason"] = "The fragment returns the exact original required number and makes no external effects." } },
                _ => throw new InvalidOperationException("Unexpected fixture request phase: " + purpose)
            };
            return Task.FromResult(new LLMResponse { Json = PlanningCorpus.Transport(response, schema, schema),
                Usage = new JsonObject { ["input_tokens"] = 10, ["output_tokens"] = 5 } });
        }

        private static JsonObject Block() => new() { ["objective"] = "Return the caller's required numeric result.",
            ["requirementIds"] = new JsonArray("req_0"), ["informationNeeds"] = new JsonArray(),
            ["expectedResults"] = new JsonArray("The public numeric result named result has value 42."),
            ["dependencies"] = new JsonArray(), ["successCriteria"] = new JsonArray("Return result = 42 without external effects.") };

        private static JsonObject Index(JsonObject context)
        {
            var source = context["sources"]![0]!;
            var answer = source["id"]!.ToString().StartsWith("answer:", StringComparison.Ordinal);
            return new() { ["clauses"] = new JsonArray(new JsonObject
                { ["text"] = source["text"]!.DeepClone(), ["kind"] = answer ? "global" : "requirement",
                  ["inputs"] = new JsonArray(), ["outputs"] = answer ? new JsonArray() :
                    JsonSerializer.SerializeToNode(new List<TaskInput> { new() { Name = "result", Type = new() { Kind = "number" } } }, PlanningJsonContext.Default.ListTaskInput) }) };
        }
    }
}
