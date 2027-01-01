using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Planning;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class ContributionWidthTests
{
    [Theory]
    [InlineData(8, 512, 500, 8)]
    [InlineData(16, 512, 500, 16)]
    [InlineData(8, 64, 500, 8)]
    [InlineData(8, 64, 3, 3)]
    public void StartsAtLargestAffordableWidthAndKeepsCallHeadroom(int ceiling, int calls, int work, int initial)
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
        Assert.Equal((work + ceiling - 1) / ceiling, batches.Count);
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

    [Fact]
    public void EarlierHalfWidthRampCostsAnExtraDraft()
    {
        var widths = new List<int>();
        for (var left = 500; left > 0; left -= widths[^1])
            widths.Add(Math.Min(left, widths.Count == 0 ? 4 : Math.Min(8, widths[^1] + widths[^1] / 2)));
        Assert.Equal([4, 6, 8], widths.Take(3));
        Assert.Equal(64, widths.Count);
        Assert.Equal(63, (500 + 7) / 8);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(100)]
    [InlineData(500)]
    [InlineData(20, true)]
    [InlineData(100, true)]
    [InlineData(500, true)]
    public void CompareIrregularListsWithinCapturedCapacity(int count, bool frozen = false)
    {
        // Only this sizing experiment can propose 64. No host configuration changes.
        var values = Enumerable.Range(1, count).Select(i => new
        {
            op = i % 3 == 0 ? "subtract" : "add",
            operand = (i * 193 + i * i) % 709 - 19
        }).ToArray();
        if (frozen)
        {
            // Derive the independent operand tape without the production parser.
            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(
                Path.Combine(AppContext.BaseDirectory, "Fixtures", "LocalIrregular.json")));
            var row = document.RootElement.EnumerateArray().Single(item => item.GetProperty("case").GetString() == $"irregular-{count}");
            var line = row.GetProperty("prompt").GetString()!.Split('\n').Single(text => text.Length > 0 && text[0] is '+' or '-');
            values = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(token => new
            {
                op = token[0] switch { '+' => "add", '-' => "subtract", _ => throw new FormatException() },
                operand = int.Parse(token.AsSpan(1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture)
            }).ToArray();
            Assert.Equal(count, values.Length);
            Assert.Equal(row.GetProperty("total").GetInt32(), values.Sum(v => v.op == "add" ? v.operand : -v.operand));
        }
        foreach (var cap in new[] { 8, 16, 32, 64 })
        foreach (var adaptive in new[] { false, true })
        {
            var state = CapturedDecisionExecutionTests.Capture("Record each listed operation.");
            state.Construction = new() { Limits = new() { MaxTasksPerDraft = cap },
                Compact = new() { CurrentBlockId = "b", Blocks = [new() { Id = "b", ExactSteps = count }] } };
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var position = 0;
            var drafts = 0;
            var restores = 0;
            var errors = 0;
            var observed = new List<int>();
            var peak = 0;
            while (position < count)
            {
                var width = adaptive ? PlanningCompactConstruction.DraftWidth(state, count - position) : Math.Min(cap, count - position);
                var group = values.Skip(position).Take(width).ToArray();
                var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(group).Length;
                peak = Math.Max(peak, bytes);
                drafts++;
                state.ModelCalls++;
                if (bytes > 3 * (state.Construction.Limits.DraftOutputTokens - PlanningConstructionPhasePolicies.ListOverhead))
                {
                    errors++;
                    break;
                }
                (state.RequestMeasurements ??= []).Add(new() { BlockId = "b", Phase = PlanningConstruction.DraftPurpose,
                    Admission = "admitted", OutputTokens = (bytes + 2) / 3, Result = "complete" });
                state.Construction.Checkpoints.Add(new() { Step = new() { BlockId = "b", Kind = "value" },
                    TaskIds = Enumerable.Range(position, width).Select(i => $"v{i}").ToList() });
                foreach (var step in group)
                    observed.Add(observed.LastOrDefault() + (step.op == "add" ? step.operand : -step.operand));
                position += width;
                if (drafts == 1)
                {
                    state = PlannerFixture.Clone(state);
                    Assert.Equal(position, state.Construction!.Checkpoints.Sum(c => c.TaskIds.Count));
                    restores++;
                }
            }
            timer.Stop();
            Assert.Equal(0, errors);
            Assert.Equal(count, observed.Count);
            Assert.Equal(values.Sum(v => v.op == "add" ? v.operand : -v.operand), observed[^1]);
            var pages = 1 + (count - 1) / PlanningBusinessProjection.RecordedPageSize;
            Assert.Equal((count + cap - 1) / cap, drafts);
            if (frozen)
                TestContext.Current.TestOutputHelper!.WriteLine($"FROZEN {count} {cap} {adaptive} {drafts} {pages} {errors} {restores} {peak} {observed[^1]}");
            else TestContext.Current.TestOutputHelper!.WriteLine($"IRREGULAR {count} {cap} {adaptive} {drafts} {pages} {errors} {restores} {timer.Elapsed.Ticks}");
        }
    }

    [Fact]
    public void NearExhaustionUsesTheIssuedAllowanceThenRecoversWithinTheCapturedCeiling()
    {
        var state = CapturedDecisionExecutionTests.Capture("Bind the next sequence.");
        state.Construction = new() { Compact = new() { CurrentBlockId = "b", Blocks = [new() { Id = "b" }] },
            Checkpoints = [new() { Step = new() { Kind = "value", BlockId = "b" }, TaskIds = ["x","y","z","w"] }] };
        state.RequestMeasurements = [new() { BlockId = "b", Phase = PlanningConstruction.DraftPurpose,
            Result = "complete", IssuedOutputTokens = 512, OutputTokens = 461 }];
        Assert.Equal(2, PlanningCompactConstruction.DraftWidth(state, 20));
        state.RequestMeasurements[0].OutputTokens = 120;
        state.RequestMeasurements[0].InputLimit = 6000;
        state.RequestMeasurements[0].EstimatedInputTokens = 5960;
        Assert.Equal(4, PlanningCompactConstruction.DraftWidth(state, 20));
        state.RequestMeasurements[0].EstimatedInputTokens = 2000;
        Assert.Equal(6, PlanningCompactConstruction.DraftWidth(state, 20));
    }

    [Fact]
    public void EstimatedOutputAndRecentFailuresConstrainGrowth()
    {
        var state = CapturedDecisionExecutionTests.Capture("Bind the next sequence.");
        state.Construction = new() { Compact = new() { CurrentBlockId = "b", Blocks = [new() { Id = "b" }] },
            Checkpoints = [new() { Step = new() { Kind = "value", BlockId = "b" }, TaskIds = ["x","y","z","w"] }] };
        state.RequestMeasurements = [new() { BlockId = "b", Phase = PlanningConstruction.DraftPurpose, Result = "output_limit" },
            new() { BlockId = "b", Phase = PlanningConstruction.DraftPurpose, Result = "complete", OutputTokens = 500 }];
        Assert.Equal(4, PlanningCompactConstruction.DraftWidth(state, 20));
        state.RequestMeasurements[^1].OutputTokens = 8192;
        Assert.InRange(PlanningCompactConstruction.DraftWidth(state, 20), 1, 3);
    }
}
