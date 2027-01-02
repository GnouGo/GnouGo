using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class PlanningPreflightTests
{
    [Theory]
    [InlineData(12000L, 4)]
    [InlineData(5L, 27000)]
    [InlineData(null, 27000)]
    public async Task NeitherEstimateNorExactCountCanBypassTheGate(long? local, int length)
    {
        var state = CapturedDecisionExecutionTests.Capture("Read a record.");
        var runtime = new TestRuntime { LocalCounter = request =>
        {
            request.Prompt = "";
            if (local is null) throw new InvalidOperationException();
            return local;
        }};
        var error = await Assert.ThrowsAsync<WorkflowRuntimeException>(() => PlanningModelCalls.CallAsync(state, runtime,
            PlanningCompactConstruction.IntentPurpose, new string('a', length), PlanningSchemas.Object(("text", PlanningSchemas.String())), PlannerFixture.Ct));
        Assert.Equal("MODEL_INPUT_LIMIT", error.Code);
        var row = Assert.Single(state.RequestMeasurements!);
        Assert.Equal(local, row.LocalInputTokens);
        Assert.Null(row.InputTokens);
        Assert.Equal("rejected_before_dispatch", row.Admission);
        Assert.Empty(runtime.Calls);
    }
}
