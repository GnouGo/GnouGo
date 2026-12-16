using System.Diagnostics;
using System.Text.Json.Nodes;

namespace GnOuGo.Agent.Server.Tests;

public sealed class LiveStageTimingTests
{
    [Theory]
    [InlineData("prepare_contribution", "combined_budget", true)]
    [InlineData("prepare_contribution", "client-provided-value", false)]
    [InlineData("other_stage", "combined_budget", false)]
    public void OnlyContributionStagesExposeKnownReasonsAndNumericMeasurements(string stage, string reason, bool expected)
    {
        using var source = new ActivitySource("GnOuGo.Flow.Planning");
        using var buffer = new StringWriter();
        string id;
        using (LiveStageTiming.Listen(TextWriter.Synchronized(buffer)))
        using (var activity = source.StartActivity(stage)!)
        {
            id = activity.SpanId.ToString();
            activity.SetTag("planning.contribution.reason", reason);
            activity.SetTag("planning.contribution.candidates", 4);
            activity.SetTag("planning.contribution.contracts", 0);
            activity.SetTag("planning.contribution.tokens", 17145L);
            activity.SetTag("planning.contribution.schema_tokens", 3614L);
            activity.SetTag("planning.contribution.limit", 16000);
            activity.SetTag("planning.contribution.invalid_schemas", 0);
            activity.SetTag("planning.contribution.prompt", "private-argument");
            activity.SetTag("tenant", "private-owner");
        }
        var span = buffer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonNode.Parse(line)!).Single(row => row["span"]!.ToString() == id);
        Assert.DoesNotContain("private-", span.ToJsonString());
        Assert.DoesNotContain("client-provided-value", span.ToJsonString());
        if (!expected)
        {
            Assert.Null(span["contribution"]);
            return;
        }
        var info = span["contribution"]!;
        Assert.NotNull(info);
        Assert.Equal(reason, info["reason"]!.ToString());
        Assert.Equal(4, (int)info["candidates"]!);
        Assert.Equal(0, (int)info["contracts"]!);
        Assert.Equal(17145L, (long)info["tokens"]!);
        Assert.Equal(3614L, (long)info["schema_tokens"]!);
        Assert.Equal(16000, (int)info["limit"]!);
        Assert.Equal(0, (int)info["invalid_schemas"]!);
    }
}
