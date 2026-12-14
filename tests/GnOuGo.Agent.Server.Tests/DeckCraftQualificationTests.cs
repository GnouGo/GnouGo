using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Agent.Server.Tests;

public sealed class DeckCraftQualificationTests
{
    [Fact]
    public void ScopedResumptionRequiresTheExistingIllustration()
    {
        var workspace = Directory.CreateTempSubdirectory("deckcraft-resumption-");
        try
        {
            Assert.Throws<PlanningConflictException>(() => DeckCraftQualification.PrepareDirectory(
                workspace.FullName, "campaign", "run", requireExisting: true));
            Assert.Empty(workspace.EnumerateFileSystemInfos());

            var directory = DeckCraftQualification.PrepareDirectory(workspace.FullName, "campaign", "run");
            Assert.Equal(directory, DeckCraftQualification.PrepareDirectory(workspace.FullName, "campaign", "run", requireExisting: true));
            var illustration = Path.Combine(directory, "illustration.png");
            File.WriteAllText(illustration, "changed image");
            Assert.Throws<PlanningConflictException>(() => DeckCraftQualification.PrepareDirectory(
                workspace.FullName, "campaign", "run", requireExisting: true));
            Assert.Equal("changed image", File.ReadAllText(illustration));
        }
        finally { workspace.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(32768, 4096)]
    [InlineData(512, 512)]
    public async Task VisionInputAllowanceUsesTheActualDecisionOutputLimit(int workflowLimit, int expectedOutput)
    {
        var resolver = new VisionResolver(true);
        var capacity = await DeckCraftQualification.ReviewCapacityAsync(resolver, "fixture", "vision", workflowLimit, TestContext.Current.CancellationToken);
        Assert.Equal(expectedOutput, capacity.OutputTokens);
        Assert.Equal(1_050_000 - expectedOutput, capacity.InputTokens);
        Assert.Equal(expectedOutput, resolver.ReservedOutput);
        var unavailable = new VisionResolver(false);
        await Assert.ThrowsAsync<PlanningConflictException>(() =>
            DeckCraftQualification.ReviewCapacityAsync(unavailable, "fixture", "vision", workflowLimit, TestContext.Current.CancellationToken));
        Assert.Null(unavailable.ReservedOutput);
    }

    private sealed class VisionResolver(bool vision) : ILLMCapabilityResolver
    {
        internal int? ReservedOutput;
        public Task<bool?> SupportsVisionAsync(string? provider, string model, CancellationToken ct) => Task.FromResult<bool?>(vision);
        public Task<int?> InputTokenAllowanceAsync(string? provider, string model, int outputTokens, CancellationToken ct)
        {
            ReservedOutput = outputTokens;
            return Task.FromResult<int?>(1_050_000 - outputTokens);
        }
        public Task<bool?> SupportsStructuredOutputAsync(string? provider, string model, CancellationToken ct) => Task.FromResult<bool?>(true);
        public Task<IReadOnlyList<string>?> SupportedReasoningLevelsAsync(string? provider, string model, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>?>([]);
    }

    [Theory]
    [InlineData("verified", true, true, true)]
    [InlineData("missing_initial_image", false, true, true)]
    [InlineData("missing_final_image", true, false, true)]
    [InlineData("wrong_edit_target", true, true, false)]
    [InlineData("unrelated_resolution", true, true, false)]
    [InlineData("detached_text_resolution", true, true, false)]
    [InlineData("same_pixels", true, true, false)]
    [InlineData("misattributed_finding", false, true, false)]
    public void BothReopenedDecksAndTheCorrectionUseObservedImages(string variation, bool initial, bool final, bool fixedIssue)
    {
        static string At(int seconds) => DateTimeOffset.UnixEpoch.AddSeconds(seconds).ToString("O");
        static string Digest(int value) => value.ToString("x64", System.Globalization.CultureInfo.InvariantCulture);
        static JsonObject Event(string tool, int time, JsonObject? args = null) => new()
        {
            ["tool"] = tool, ["started"] = At(time), ["arguments"] = args ?? new JsonObject()
        };
        var events = new List<JsonObject>();
        var reviews = new List<JsonObject>();
        void ReviewVersion(bool revised)
        {
            var digests = new JsonArray();
            var findings = new JsonArray();
            var resolutions = new JsonArray();
            var start = revised ? 20 : 0;
            events.Add(Event("open_presentation", start));
            for (var slide = 0; slide < 8; slide++)
            {
                var hash = Digest(revised && slide == 3 && variation != "same_pixels" ? 23 : slide);
                var render = Event("render_slide", start + 1 + slide, new() { ["slide"] = slide });
                render["result"] = new JsonObject { ["sha256"] = hash };
                events.Add(render);
                if (slide != 2 || variation != (revised ? "missing_final_image" : "missing_initial_image")) digests.Add(hash);
                if (slide != 3) continue;
                if (!revised) findings.Add(new JsonObject { ["slide"] = slide, ["sha256"] = variation == "misattributed_finding" ? Digest(2) : hash,
                    ["region"] = "legend", ["problem"] = "clipping", ["severity"] = "high",
                    ["proposedCorrection"] = "widen legend", ["uncertainty"] = "low" });
                else resolutions.Add(new JsonObject { ["slide"] = slide, ["beforeSha256"] = Digest(3), ["afterSha256"] = hash,
                    ["problem"] = variation == "unrelated_resolution" ? "contrast" : "clipping", ["description"] = "Legend now fits." });
            }
            var detached = revised && variation == "detached_text_resolution";
            var answer = new JsonObject { ["findings"] = findings };
            if (!detached) answer["resolutions"] = resolutions;
            reviews.Add(new JsonObject { ["started"] = At(start + 9), ["received"] = At(start + 10),
                ["request"] = revised ? "review-final" : "review-before", ["images"] = digests,
                ["response"] = new JsonObject { ["action"] = "finish", ["payload"] = answer.ToJsonString() } });
            if (detached)
            {
                answer["resolutions"] = resolutions;
                reviews.Add(new JsonObject { ["started"] = At(start + 11), ["received"] = At(start + 12),
                    ["request"] = "text-only-summary", ["images"] = new JsonArray(),
                    ["response"] = new JsonObject { ["action"] = "finish", ["payload"] = answer.ToJsonString() } });
            }
        }
        ReviewVersion(false);
        events.Add(Event("go_to_slide", 11, new() { ["index"] = variation == "wrong_edit_target" ? 4 : 3 }));
        events.Add(Event("run_command", 12));
        var reopened = events.Count;
        ReviewVersion(true);
        var evidence = DeckCraftQualification.VisualReview([.. events], [.. reviews], 0, reopened);
        Assert.Equal(initial, evidence["initial_complete"]!.GetValue<bool>());
        Assert.Equal(final, evidence["final_complete"]!.GetValue<bool>());
        Assert.Equal(fixedIssue, evidence["corrections_verified"]!.GetValue<bool>());
    }

    [Fact]
    public void LiveAndArchivedReviewTimestampsPreserveOffsetAndSubsecondOrdering()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
            var received = new DateTimeOffset(2026, 12, 14, 14, 0, 0, TimeSpan.FromHours(1)).AddMilliseconds(500);
            var review = new JsonObject
            {
                ["received"] = received,
                ["response"] = new JsonObject { ["findings"] = new JsonArray(new JsonObject()) }
            };
            JsonObject Edit(int milliseconds) => new()
            {
                ["tool"] = "run_command",
                ["started"] = received.ToUniversalTime().AddMilliseconds(milliseconds).ToString("O", System.Globalization.CultureInfo.InvariantCulture)
            };
            foreach (var receipt in new[] { review, JsonNode.Parse(review.ToJsonString())!.AsObject() })
            {
                Assert.Equal(0, DeckCraftQualification.CorrectionCycles([Edit(-1)], [receipt]));
                Assert.Equal(1, DeckCraftQualification.CorrectionCycles([Edit(1)], [receipt]));
            }
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void CorrectionPassesGroupFindingsBeforeEditsAndExcludeUnrelatedEarlierMutations()
    {
        static string At(int minute) => new DateTimeOffset(2026, 1, 1, 12, minute, 0, TimeSpan.Zero).ToString("O");
        static JsonObject Edit(int minute) => new() { ["tool"] = "set_text", ["started"] = At(minute) };
        static JsonObject Finding(int minute) => new() { ["received"] = At(minute),
            ["response"] = new JsonObject { ["findings"] = new JsonArray((JsonNode)new JsonObject { ["problem"] = "clipped label" }) } };
        var edits = new[] { Edit(0), Edit(3), Edit(4), Edit(6), Edit(8) };
        Assert.Equal(0, DeckCraftQualification.CorrectionCycles(edits, []));
        Assert.Equal(2, DeckCraftQualification.CorrectionCycles(edits, [Finding(1), Finding(2), Finding(5)]));
        Assert.Equal(3, DeckCraftQualification.CorrectionCycles(edits, [Finding(1), Finding(5), Finding(7)]));
        var limit = new DeckCraftQualification.CorrectionLimit();
        limit.Observe(Finding(1));
        limit.Observe(Finding(2));
        limit.BeforeTool("set_text");
        limit.BeforeTool("set_text");
        limit.Observe(Finding(5));
        limit.BeforeTool("batch");
        limit.Observe(Finding(7));
        limit.BeforeTool("render_slide");
        Assert.Throws<GnOuGo.Flow.Core.Planning.PlanningConflictException>(() => limit.BeforeTool("set_text"));
    }
}
