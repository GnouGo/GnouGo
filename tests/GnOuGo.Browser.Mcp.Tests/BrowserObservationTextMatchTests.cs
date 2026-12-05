using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace GnOuGo.Browser.Mcp.Tests;

public sealed class BrowserObservationTextMatchTests
{
    [Fact]
    public async Task CompleteSnapshotReportsWhichCompactViewsWerePublished()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var site = await LoopbackTestServer.StartAsync(async context =>
        {
            context.Response.ContentType = "text/html";
            await context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes("<main><p>Observed text</p></main>"), ct);
        }, ct);
        var settings = new BrowserServerSettings { AllowedHosts = ["127.0.0.1"], IncludeObservationTextReview = true,
            ObservationTextSelectorPrefixes = ["#absent"] };
        await using var host = new PlaywrightBrowserHost(Options.Create(settings), NullLogger<PlaywrightBrowserHost>.Instance);
        var result = await host.GetContentAsync(site.Origin, "domcontentloaded", null, "main", "observation_complete", null, false, ct);
        var snapshot = Assert.IsType<BrowserObservationSnapshot>(result.ObservationSnapshot);
        var wire = JsonSerializer.SerializeToElement(result, BrowserMcpJson.ContentResultTypeInfo).GetProperty("observationSnapshot");
        Assert.False(wire.GetProperty("hasLinkPrefix").GetBoolean());
        Assert.False(wire.TryGetProperty("linkPrefix", out _));
        Assert.True(wire.GetProperty("hasTextReview").GetBoolean());
        Assert.Equal(snapshot.Id, wire.GetProperty("textReview").GetProperty("snapshotId").GetString());
        Assert.True(wire.GetProperty("hasTextMatches").GetBoolean());
        Assert.Equal(0, wire.GetProperty("textMatches").GetProperty("records").GetArrayLength());

        var trimmed = result with { ObservationSnapshot = snapshot with { TextReview = null, TextMatches = null } };
        wire = JsonSerializer.SerializeToElement(trimmed, BrowserMcpJson.ContentResultTypeInfo).GetProperty("observationSnapshot");
        Assert.False(wire.GetProperty("hasTextReview").GetBoolean());
        Assert.False(wire.GetProperty("hasTextMatches").GetBoolean());
        Assert.False(wire.TryGetProperty("textReview", out _));
        Assert.False(wire.TryGetProperty("textMatches", out _));
        Assert.Equal(snapshot.Id, wire.GetProperty("id").GetString());
    }

    [Fact]
    public async Task TrimmedSnapshotKeepsItsSourceRecordsAndOnlyReportsPublishedViews()
    {
        var ct = TestContext.Current.CancellationToken;
        var paragraphs = string.Concat(Enumerable.Range(0, 6).Select(i =>
            $"<p id='field-{i}'>{i} {new string('x', 140)}</p>"));
        await using var site = await LoopbackTestServer.StartAsync(async context =>
        {
            context.Response.ContentType = "text/html";
            await context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes("<main>" + paragraphs + "</main>"), ct);
        }, ct);
        var settings = new BrowserServerSettings { AllowedHosts = ["127.0.0.1"], IncludeObservationTextReview = true,
            ObservationTextSelectorPrefixes = ["#field-"], ObservationAncestorAttributes = ["data-key"], MaxObservationPages = 1 };
        await using var host = new PlaywrightBrowserHost(Options.Create(settings), NullLogger<PlaywrightBrowserHost>.Instance);
        Task<BrowserContentResult> Read(int? limit) => host.GetContentAsync(site.Origin, "domcontentloaded", null, "main",
            "observation_complete", limit, false, ct, prefixAttribute: "data-key", prefixGroups: 1);
        var full = await Read(null);
        var snapshot = Assert.IsType<BrowserObservationSnapshot>(full.ObservationSnapshot);
        Assert.Equal(6, Assert.IsType<BrowserObservationTextMatches>(snapshot.TextMatches).Records.Count);
        Assert.NotNull(snapshot.TextReview);
        var noText = full with { ObservationSnapshot = snapshot with { TextReview = null, TextMatches = null } };
        var limit = JsonSerializer.Serialize(noText, BrowserMcpJson.ContentResultTypeInfo).Length + 100;
        var trimmed = await Read(limit);
        var wire = JsonSerializer.SerializeToElement(trimmed, BrowserMcpJson.ContentResultTypeInfo);
        Assert.InRange(wire.GetRawText().Length, 1, limit);
        var published = wire.GetProperty("observationSnapshot");
        Assert.True(published.GetProperty("hasLinkPrefix").GetBoolean());
        Assert.Equal(0, published.GetProperty("linkPrefix").GetProperty("links").GetArrayLength());
        Assert.False(published.GetProperty("hasTextMatches").GetBoolean());
        Assert.False(published.TryGetProperty("textMatches", out _));
        Assert.False(published.GetProperty("hasTextReview").GetBoolean());
        Assert.False(published.TryGetProperty("textReview", out _));
        Assert.Equal(snapshot.RecordCount, published.GetProperty("recordCount").GetInt32());
        Assert.Contains("0 xxx", published.GetProperty("pages").GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteCaptureReturnsOnlyMatchingTextWithOriginalPositions()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var site = await LoopbackTestServer.StartAsync(async context =>
        {
            context.Response.ContentType = "text/html";
            await context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes("""
                <main><h1 id="subject">Observed title</h1><p id="other">Unrelated original</p>
                <div id="details"><p>Exact detail</p><a href="/more">Other page</a></div></main>
                """), ct);
        }, ct);
        var settings = new BrowserServerSettings { AllowedHosts = ["127.0.0.1"], ObservationTextSelectorPrefixes = ["#subject", "#details"] };
        await using var host = new PlaywrightBrowserHost(Options.Create(settings), NullLogger<PlaywrightBrowserHost>.Instance);
        var result = await host.GetContentAsync(site.Origin, "domcontentloaded", null, "main", "observation_complete", null, false, ct, maxRecords: 1);
        var snapshot = Assert.IsType<BrowserObservationSnapshot>(result.ObservationSnapshot);
        var view = Assert.IsType<BrowserObservationTextMatches>(snapshot.TextMatches);
        Assert.False(view.Truncated);
        Assert.Equal(["Observed title", "Exact detail"], view.Records.Select(row => row.Text));
        Assert.All(view.Records, row =>
        {
            var original = snapshot.Pages[row.Page].Records[row.Offset];
            Assert.Equal((original.Kind, original.Selector, original.Text, original.Reference), (row.Kind, row.Selector, row.Text, row.Reference));
        });
        Assert.Contains(snapshot.Pages.SelectMany(page => page.Records), record => record.Text == "Unrelated original");
    }

    [Fact]
    public void TextReviewRetainsAllPagesWhileExcludingLargeSelectorsAndRefusesIncompleteOrOversizedEvidence()
    {
        var record = new BrowserObservationRecord("text", "p", new string('a', 20000), "", "Original label", null, null);
        var page = new BrowserObservation("frozen", [record, record], null, false);
        var pages = Enumerable.Repeat(page, 72).ToArray();
        var review = Assert.IsType<BrowserObservationTextReview>(BrowserObservationTextReview.Create("frozen", pages, 144));
        Assert.Equal(72, review.Pages.Count);
        Assert.All(review.Pages, row => { Assert.Equal(2, row.Records); Assert.Equal(["Original label"], row.Text); });
        Assert.Null(BrowserObservationTextReview.Create("another", pages, 144));
        Assert.Null(BrowserObservationTextReview.Create("frozen", pages, 143));
        Assert.Null(BrowserObservationTextReview.Create("frozen", [page with { CaptureTruncated = true }], 2));
        Assert.Null(BrowserObservationTextReview.Create("frozen", [page with { Records = [record with { Text = new string('z', 65536) }] }], 1));
    }

    [Theory]
    [InlineData(65, 1, 64)]
    [InlineData(1, 17000, 0)]
    [InlineData(2, 12, 2)]
    public void ViewReportsAnyOmittedMatchAndPreservesRepeatedRecords(int count, int length, int retained)
    {
        var records = Enumerable.Range(0, count).Select(index => new BrowserObservationRecord("text", "p", "#field", "", new string('x', length), null, null)
            { Reference = "record-" + index }).ToArray();
        var original = new BrowserObservation("snapshot", records, null, false);
        var view = BrowserObservationTextMatches.Create([original], ["#field"]);
        Assert.Equal(retained < count, view.Truncated);
        Assert.Equal(records.Take(retained).Select(record => record.Reference), view.Records.Select(row => row.Reference));
        Assert.Equal(count, original.Records.Count);
    }
}
