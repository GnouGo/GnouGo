using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed partial class CompactDeferredBindingTests
{
    // One session per case. Only the response is scripted. Each turn crosses the
    // normal wire, admission, validation and acceptance paths on a fresh planner.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConvergenceLongChainDistinguishesSelectionChurnFromDependentContributions(bool productive)
    {
        var (state, runtime) = Ready(false);
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        state.Request.Options["diagnostic_progress_policy"] = "advisory-v1";
        state.Discovery.Sources.Clear();
        var original = PlanningConstruction.Hash(state.Plan);
        if (productive)
        {
            var operation = Contract();
            operation.OutputSchema!["properties"]!["next"] = new JsonObject { ["type"] = "string" };
            operation.OutputSchema["required"] = new JsonArray("next");
            AddContract(state, operation);
        }
        for (var index = 0; index < (productive ? 27 : 2); index++)
        {
            var previous = PlanningConstruction.Hash(state.Plan);
            runtime.Respond = (request, _) =>
            {
                if (!productive)
                    return index % 2 == 0 ? Wire(request, SelectKnown(state, null)) :
                        Wire(request, new() { ["reselectStep"] = new JsonObject { ["reason"] = "No matching provider is present.",
                            ["disposition"] = "abandon", ["prerequisite"] = null } });
                var extension = new PlanningConstructionExtension
                {
                    RequirementIds = ["req_0"], CompleteBlock = false,
                    Tasks = [new() { Id = "cursor_" + index, Kind = "operation", Operation = "read", Objective = Objective,
                        Inputs = [new("target", index == 0 ? new() { Kind = "string", Text = "start" } :
                            new() { Kind = "output", Source = "cursor_" + (index - 1), Port = "next" })] }]
                };
                return Wire(request, new() { ["baseHash"] = previous, ["step"] = new JsonObject { ["kind"] = "contribute",
                    ["closeRequirementIds"] = new JsonArray(),
                    ["extension"] = PlanningConstruction.Node(extension, PlanningJsonContext.Default.PlanningConstructionExtension) } });
            };
            state = PlannerFixture.Clone(await Advance(state, runtime));
            Assert.Empty(state.Diagnostics);
            if (productive)
            {
                Assert.NotNull(state.Construction!.Candidate);
                Assert.Equal(previous, PlanningConstruction.Hash(state.Plan));
                state = PlannerFixture.Clone(await Advance(state, runtime));
                Assert.Equal(index + 1, state.Construction!.Checkpoints.Count);
                Assert.NotEqual(previous, PlanningConstruction.Hash(state.Plan));
                var input = Assert.Single(state.Plan!.Root.Tasks[index].Inputs).Value;
                if (index > 0) Assert.Equal("cursor_" + (index - 1), input.Source);
            }
            else
            {
                Assert.Equal(original, PlanningConstruction.Hash(state.Plan));
                Assert.Equal(index % 2 == 0, state.Construction!.Compact!.CurrentStep is not null);
                Assert.Empty(state.Construction.Checkpoints);
            }
            Assert.False(PlanningStatus.IsTerminal(state.Status));
            Assert.Equal(index + 1, runtime.Calls.Count);
            Assert.Equal(index + 1, state.ModelCalls);
        }
        Assert.Equal(productive ? 0 : 2, state.Construction!.Compact!.Progress!.NonProductiveModelCalls);
        if (productive)
            Assert.All(runtime.Calls.Skip(2), request => Assert.True(ModelRequestAdmission.EstimateTokens(request) < 6000));
        if (!productive)
        {
            // Same accepted plan after restart. A newly available provider
            // must still make an explicit discovery decision possible.
            var refreshed = PlannerFixture.Clone(state);
            refreshed.Discovery.Sources.Add(new("new_source", "Another allowed catalog."));
            var other = new TestRuntime { Respond = (request, _) => Wire(request, SelectKnown(refreshed, null)) };
            refreshed = await Advance(refreshed, other);
            Assert.Empty(refreshed.Diagnostics);
            Assert.Single(other.Calls);
            Assert.False(refreshed.Construction!.Compact!.CurrentStep!.DiscoveryComplete);

            runtime.Respond = (request, _) =>
            {
                var response = Wire(request, SelectKnown(state, "value"));
                var invalid = response.Json!.DeepClone();
                Assert.Empty(PlanningContractValidation.ValidateInstanceFindings(invalid, request.StructuredOutputSchema!));
                invalid["step"]!["kind"] = null;
                Assert.NotEmpty(PlanningContractValidation.ValidateInstanceFindings(invalid, request.StructuredOutputSchema!));
                return response;
            };
            state = await Advance(state, runtime);
            Assert.Empty(state.Diagnostics);
            Assert.True(state.Construction!.Compact!.CurrentStep!.DiscoveryComplete);
            runtime.Respond = (request, _) => Wire(request, Draft(state));
            state = PlannerFixture.Clone(await Advance(state, runtime));
            Assert.Empty(state.Diagnostics);
            Assert.NotNull(state.Construction!.Candidate);
            state = await Advance(state, runtime);
            Assert.Equal(4, runtime.Calls.Count);
            Assert.Equal(4, state.ModelCalls);
            Assert.Single(state.Construction!.Checkpoints);
            Assert.Equal("EXACT", Assert.Single(Assert.Single(state.Plan!.Root.Tasks).Outputs).Value.Text);
        }
        Assert.Empty(state.Plan!.Root.Outputs);
        Assert.DoesNotContain(state.Construction.Requirements, row => row.Status == "closed");
        MeasureCampaign(runtime);
        TestRuntime.Observe(state);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConvergenceSelectionAfterMetadataRead(bool diagnostic)
    {
        var immediate = 0;
        var calls = 0;
        long bytes = 0;
        foreach (var size in new[] { 2, 6, 10, 14, 18, 22 })
        {
            var (state, runtime) = ReadyKnown();
            if (diagnostic)
            {
                state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
                state.Request.Options["diagnostic_progress_policy"] = "advisory-v1";
            }
            for (var index = size - 1; index >= 0; index--)
            {
                var operation = Contract();
                operation.Id = operation.Method = $"read_{index:00}";
                AddContract(state, operation);
            }
            var target = $"read_{size - 1:00}";
            const string purpose = PlanningCompactConstruction.ImplementationPurpose;
            var next = PlanningCompactConstruction.ImplementationContext(state)["knownOperations"]!["next"];
            string? last = null;
            while (next is not null)
            {
                last = next.ToString();
                PlanningConstruction.LoadEvidence(state, [last], purpose: purpose);
                next = state.Construction!.Evidence![last]!["next"];
            }
            var construction = state.Construction!;
            construction.Evidence ??= new();
            for (var i = 0; i < 9; i++) construction.Evidence["task:previous_" + i] = new JsonObject { ["id"] = "previous_" + i };
            construction.InspectedEvidenceWindow = ["task:previous_8"];
            state = PlannerFixture.Clone(state);
            var view = PlanningCompactConstruction.ImplementationRequest(state);
            var prepared = PlanningModelCalls.PrepareRequest(state, purpose, view.Prompt, view.StructuredOutputSchema!.AsObject(), null);
            bytes += Encoding.UTF8.GetByteCount(prepared.Prompt) + Encoding.UTF8.GetByteCount(prepared.StructuredOutputSchema!.ToJsonString());
            var available = PlanningCompactConstruction.ImplementationDecision(state, OriginalContext(view)).Operations.Any(o => o.Id == target);
            if (available) immediate++;
            else
            {
                var read = OriginalContext(view)["retainedEvidence"]!["items"]!.AsArray()
                    .SelectMany(row => row!["items"]!.AsArray()).Single(item => item!["original"]!.ToString() == last)!;
                runtime.Respond = (request, _) => OriginalEvidence(request, purpose, read["evidence"]!.ToString());
                state = PlannerFixture.Clone(await Advance(state, runtime));
                Assert.Empty(state.Diagnostics);
                Assert.Null(state.Construction!.Compact!.CurrentStep);
            }
            runtime.Respond = (request, _) => Wire(request, SelectKnown(state, "operation", target));
            state = await Advance(state, runtime);
            Assert.Empty(state.Diagnostics);
            Assert.Equal([target], state.Construction!.Compact!.CurrentStep!.OperationIds);
            Assert.True(state.Construction.Compact.CurrentStep.DiscoveryComplete);
            Assert.Equal(available ? 1 : 2, runtime.Calls.Count);
            Assert.Equal(runtime.Calls.Count, state.ModelCalls);
            TestRuntime.Observe(state);
            calls += runtime.Calls.Count;
        }
        TestContext.Current.TestOutputHelper!.WriteLine($"immediate={immediate} calls={calls} bytes={bytes}");
        Assert.Equal(6, immediate);
        Assert.Equal(12 - immediate, calls);
    }

    [Theory]
    [InlineData("fetch", false)]
    [InlineData("collect", true)]
    public async Task ConvergenceOneDirectoryReadKeepsTheWholeAdmittedChain(string prefix, bool distributed)
    {
        var (state, runtime) = ReadyKnown();
        for (var index = 0; index < 14; index++)
        {
            var operation = Contract();
            operation.Id = operation.Method = $"{prefix}_{(distributed ? 13 - index : index):00}";
            if (distributed)
            {
                operation.Server = "provider_" + index % 3;
                operation.InputSchema!["description"] = new string('a', 100 * index);
            }
            AddContract(state, operation);
        }
        var next = PlanningCompactConstruction.ImplementationContext(state)["knownOperations"]!["next"]!.ToString();
        runtime.Respond = (request, purpose) => OriginalEvidence(request, purpose, next);
        state = PlannerFixture.Clone(await Advance(state, runtime));
        Assert.Empty(state.Diagnostics);
        Assert.Single(runtime.Calls);
        Assert.Null(state.Construction!.Compact!.CurrentStep);
        Assert.Equal(3, state.Construction.InspectedEvidenceWindow!.Distinct().Count());
        var last = prefix + "_13";
        runtime.Respond = (request, _) => Wire(request, SelectKnown(state, "operation", last));
        state = await Advance(state, runtime);
        Assert.Empty(state.Diagnostics);
        Assert.Equal([last], state.Construction!.Compact!.CurrentStep!.OperationIds);
        Assert.Equal(2, runtime.Calls.Count);
        Assert.Equal(2, state.ModelCalls);
        Assert.Empty(state.Construction.Checkpoints);
        MeasureCampaign(runtime);
        TestRuntime.Observe(state);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConvergenceDraftCanCompareRetainedPagesWithoutReissuingAPresentRead(bool invalidated)
    {
        var (state, runtime) = Ready();
        state.Request.Options[PlanningTokenThresholds.OptimizationOptionName] = "diagnostic-v1";
        var step = state.Construction!.Compact!.CurrentStep!;
        step.Kind = "value";
        step.DiscoveryComplete = true;
        var originals = state.Construction.Evidence = new JsonObject();
        for (var index = 0; index < 9; index++)
        {
            var item = new JsonObject { ["id"] = "prior_" + index };
            if (invalidated) item["contextRole"] = "invalidated_original";
            originals["task:prior_" + index] = item;
        }
        state = PlannerFixture.Clone(state);
        var first = PlanningConstruction.DraftRequest(state, repair: false);
        var page = OriginalContext(first)["retainedEvidence"]!;
        var row = page["items"]![0]!;
        var token = row["evidence"]!.ToString();
        var keys = row["items"]!.AsArray().Select(entry => entry!["original"]!.ToString()).ToArray();
        Assert.Equal(4, keys.Length);
        if (PlanningModelCalls.OfferedEvidence(first.StructuredOutputSchema!).Contains(token))
        {
            runtime.Respond = (request, purpose) => OriginalEvidence(request, purpose, token);
            state = PlannerFixture.Clone(await Advance(state, runtime));
            Assert.Empty(state.Diagnostics);
            Assert.Empty(state.Construction!.Checkpoints);
            Assert.Null(state.Construction.Candidate);
        }
        var ready = PlanningConstruction.DraftRequest(state, repair: false);
        var values = OriginalContext(ready)["retainedEvidence"]!["values"]!;
        foreach (var key in keys) Assert.True(JsonNode.DeepEquals(originals[key], values[key]));
        Assert.DoesNotContain(token, PlanningModelCalls.OfferedEvidence(ready.StructuredOutputSchema!));
        runtime.Respond = (request, _) => Wire(request, Draft(state));
        state = PlannerFixture.Clone(await Advance(state, runtime));
        Assert.Empty(state.Diagnostics);
        Assert.NotNull(state.Construction!.Candidate);
        state = await Advance(state, runtime);
        Assert.Single(state.Construction!.Checkpoints);
        Assert.Equal("EXACT", Assert.Single(Assert.Single(state.Plan!.Root.Tasks).Outputs).Value.Text);
        MeasureCampaign(runtime);
        TestRuntime.Observe(state);
        Assert.Equal(invalidated ? 2 : 1, runtime.Calls.Count);
        Assert.Equal(runtime.Calls.Count, state.ModelCalls);
    }

    private static void MeasureCampaign(TestRuntime runtime)
    {
        var bytes = runtime.Calls.Sum(call => JsonSerializer.SerializeToUtf8Bytes(call, PlanningJsonContext.Default.LLMRequest).Length);
        var estimate = runtime.Calls.Sum(call => ModelRequestAdmission.EstimateTokens(call));
        TestContext.Current.TestOutputHelper!.WriteLine($"calls={runtime.Calls.Count} bytes={bytes} estimatedInputTokens={estimate}");
    }
}
