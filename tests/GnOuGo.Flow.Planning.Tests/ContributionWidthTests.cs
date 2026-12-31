using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Planning;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class ContributionWidthTests
{
    [Theory]
    [InlineData(8, 512, 500, 4)]
    [InlineData(16, 512, 500, 8)]
    [InlineData(8, 64, 500, 8)]
    [InlineData(8, 64, 3, 3)]
    public void GrowthUsesComparableCheckpointsAndKeepsCallHeadroom(int ceiling, int calls, int work, int initial)
    {
        var state = CapturedDecisionExecutionTests.Capture("Return a recorded result.", calls);
        state.Construction = new() { Limits = new() { MaxTasksPerDraft = ceiling },
            Compact = new() { CurrentBlockId = "b", Blocks = [new() { Id = "b", ExactSteps = work }] } };
        Assert.Equal(initial, PlanningCompactConstruction.DraftWidth(state, work));
        if (work <= ceiling || calls < 512) return;
        var batches = new List<int>();
        var remaining = work;
        while (remaining > 0)
        {
            var n = PlanningCompactConstruction.DraftWidth(state, remaining);
            Assert.InRange(n, 1, Math.Min(ceiling, remaining));
            batches.Add(n);
            state.Construction.Checkpoints.Add(new() { Step = new() { BlockId = "b", Kind = "value" },
                TaskIds = Enumerable.Range(remaining - n, n).Select(i => $"v{i}").ToList() });
            remaining -= n;
            state.ModelCalls++;
        }
        Assert.True(batches[1] > batches[0]);
        Assert.Contains(ceiling, batches);
        Assert.Equal(work, batches.Sum());
        TestContext.Current.TestOutputHelper!.WriteLine($"WIDTH tasks={work} cap={ceiling} fixed={(work + ceiling - 1) / ceiling} adaptive={batches.Count} sizes={string.Join(",", batches.Take(4))}");
    }

    [Fact]
    public void TruncationNarrowsTheNextOfferWithoutDeletingAcceptedTasksOrChangingRecovery()
    {
        var state = CapturedDecisionExecutionTests.Capture("Use observed values.");
        state.Construction = new() { Compact = new() { CurrentBlockId = "b", Blocks = [new() { Id = "b" }] },
            Checkpoints = [new() { Step = new() { Kind = "operation", BlockId = "b" }, TaskIds = ["x","y","z","w"] }] };
        Assert.Equal(6, PlanningCompactConstruction.DraftWidth(state, 6, 250));
        Assert.True(PlanningCompactConstruction.DraftWidth(state, 6, 5000) < 6);
        state.RequestMeasurements = [new() { BlockId = "b", Phase = PlanningConstruction.DraftPurpose, Result = "output_limit" }];
        Assert.Equal(2, PlanningCompactConstruction.DraftWidth(state, 6, 250));
        Assert.Equal(2, PlanningCompactConstruction.DraftWidth(PlannerFixture.Clone(state), 6, 250));
        Assert.Equal(4, Assert.Single(state.Construction.Checkpoints).TaskIds.Count);
        state.RequestMeasurements[0] = new() { BlockId = "b", Phase = PlanningConstruction.DraftPurpose,
            InputLimit = 7999, EstimatedInputTokens = 8000, Admission = "rejected_before_dispatch" };
        Assert.Equal(2, PlanningCompactConstruction.DraftWidth(state, 6, 250));
        state.RequestMeasurements[0].EstimatedInputTokens = 100;
        Assert.Equal(6, PlanningCompactConstruction.DraftWidth(state, 6, 250));
        state.RequestMeasurements[0].Result = "output_limit";
        state.RequestMeasurements[0].BlockId = "elsewhere";
        Assert.Equal(6, PlanningCompactConstruction.DraftWidth(state, 6, 250));
    }
}
