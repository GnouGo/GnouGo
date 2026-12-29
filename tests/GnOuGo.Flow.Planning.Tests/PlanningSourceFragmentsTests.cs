using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning.Tests;

public sealed class PlanningSourceFragmentsTests
{
    [Theory]
    [InlineData("  Café\u0301 👩🏽‍💻?!\r\n\t下一步。終わり。 ")]
    [InlineData("| Name | Amount |\n| abc | €12.25 |\n")]
    [InlineData("if (x == 3) { return \"a;b\"; } // yes?\n")]
    [InlineData("{\"k\":[1,true]}\r\n  حافظ على الترتيب")]
    public void AdjacentRangesPreserveOriginalCodeUnits(string text)
    {
        var (page, issued) = Page(text);
        var parts = issued[PlanningSourceFragments.Field]!.AsArray();
        var clauses = new JsonArray(new JsonObject { ["through"] = 2 }, new JsonObject { ["through"] = parts.Count });
        PlanningSourceFragments.Resolve(page, issued, clauses);
        Assert.Equal(text, string.Concat(clauses.Select(item => item!["text"]!.ToString())));
        Assert.True(JsonNode.DeepEquals(parts, PlanningSourceFragments.Split(text)));
        Assert.DoesNotContain(parts, item => item!.ToString().StartsWith("\u0301", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(1, 2)]
    [InlineData(1, 4)]
    public void RejectsDuplicateReversedMissingAndOutOfRangeEnds(int first, int last)
    {
        var (page, issued) = Page("one two three");
        var clauses = new JsonArray(new JsonObject { ["through"] = first }, new JsonObject { ["through"] = last });
        var error = Assert.Throws<PlanningResponseException>(() => PlanningSourceFragments.Resolve(page, issued, clauses));
        Assert.Equal("CONSTRUCTION_SOURCE_COVERAGE", Assert.Single(error.Diagnostics).Code);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("id")]
    [InlineData("continuationOf")]
    [InlineData("fragmentsV1")]
    public void ReplayRequiresExactRevisionAndPredecessor(string key)
    {
        var (page, issued) = Page("one two");
        issued[key] = key == PlanningSourceFragments.Field ? new JsonArray("other") : JsonValue.Create("stale");
        Assert.Throws<PlanningConflictException>(() =>
            PlanningSourceFragments.Resolve(page, issued, new JsonArray(new JsonObject { ["through"] = 2 })));
    }

    [Fact]
    public void NumberedRangesRequireAnExplicitClassificationForTheExactSuffix()
    {
        var (page, issued) = Page("one two three");
        issued[PlanningSourceFragments.Field] = new JsonArray(new JsonArray(1, "one "), new JsonArray(2, "two "), new JsonArray(3, "three"));
        var schema = PlanningCompactConstruction.IntentSchema(page, fragmentCount: 3);
        Assert.Empty(PlanningContractValidation.ValidateSchema(schema, true));
        var selection = JsonNode.Parse("""{"intent":{"clauses":[{"through":1,"kind":"requirement","inputs":[],"outputs":[]}]}}""")!;
        Assert.NotEmpty(PlanningModelCalls.ValidateResponseFindings(selection, schema));
        var last = JsonNode.Parse("""{"kind":"global","inputs":[],"outputs":[]}""")!.AsObject();
        selection["intent"]!["remainder"] = last;
        Assert.Empty(PlanningModelCalls.ValidateResponseFindings(selection, schema));
        var clauses = selection["intent"]!["clauses"]!.AsArray();
        PlanningSourceFragments.Resolve(page, issued, clauses, last);
        Assert.Equal("one ", clauses[0]!["text"]!.ToString());
        Assert.Equal("two three", clauses[1]!["text"]!.ToString());
        Assert.Equal("global", clauses[1]!["kind"]!.ToString());
        issued[PlanningSourceFragments.Field]![1]![0] = 3;
        Assert.Throws<PlanningConflictException>(() => PlanningSourceFragments.Resolve(page, issued, [], last));
    }

    [Fact]
    public void RepeatedPenultimateEndpointNeverOffersTheReservedSuffixAsAPrefix()
    {
        var (page, issued) = Page("one two three");
        var prefix = new JsonArray(new JsonObject { ["through"] = 2 }, new JsonObject { ["through"] = 2 });
        var error = Assert.Throws<PlanningResponseException>(() =>
            PlanningSourceFragments.Resolve(page, issued, prefix, new JsonObject { ["kind"] = "global" }));
        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal("CONSTRUCTION_SOURCE_COVERAGE", diagnostic.Code);
        Assert.Contains("Remove clause 2", diagnostic.Message);
        Assert.Contains("fragment 3 in remainder", diagnostic.Message);
        Assert.DoesNotContain("3..3", diagnostic.Message);
    }

    private static (PlanningConstructionSource, JsonObject) Page(string text)
    {
        var page = new PlanningConstructionSource { Id = "revision:1:8", Text = text, Kind = "revision_page",
            Version = PlanningGraphCompiler.Fingerprint(text), ContinuationOf = "revision:1:0" };
        return (page, new JsonObject { ["id"] = page.Id, ["version"] = page.Version, ["continuationOf"] = page.ContinuationOf,
            [PlanningSourceFragments.Field] = PlanningSourceFragments.Split(text) });
    }
}
