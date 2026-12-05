using System.Text.Json;
using System.Text.RegularExpressions;
using GnOuGo.Browser.Mcp;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;
using Xunit;

namespace GnOuGo.Browser.Mcp.Tests;

public sealed class BrowserObservedNavigationTests
{
    [Fact]
    public async Task CompleteSearchRedirectToPermittedNonSourceReportsNullPublication()
    {
        await using var site = await Site.Start();
        site.RedirectSource = true;
        var settings = site.Settings();
        settings.ObservationAncestorAttributes = ["data-asin"];
        await using var host = Host(settings);
        var tools = new BrowserTools(host, NullLogger<BrowserTools>.Instance);
        var result = await tools.GetContentAsync(url: site.Origin + "/search?q=1", format: "observation_complete",
            prefixAttribute: "data-asin", prefixGroups: 10, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success);
        Assert.Equal(site.Origin + "/product/one", result.Url);
        Assert.NotNull(result.ObservationSnapshot!.LinkPrefix);
        var wire = JsonSerializer.SerializeToElement(result, BrowserMcpJson.ContentResultTypeInfo);
        Assert.True(wire.TryGetProperty("observedSourceAccepted", out var marker));
        Assert.Equal(JsonValueKind.Null, marker.ValueKind);
        Assert.Equal(1, site.SourceHits);
        var text = await Read(host, null, "text");
        Assert.False(JsonSerializer.SerializeToElement(text, BrowserMcpJson.ContentResultTypeInfo)
            .TryGetProperty("observedSourceAccepted", out _));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Read(host, site.Entry));
        Assert.Equal(0, site.EntryHits);
    }

    [Theory]
    [InlineData("source")]
    [InlineData("entry")]
    [InlineData("pattern")]
    public void ConfigurationRequiresBothValidTrustedPatternLists(string missing)
    {
        var settings = new BrowserServerSettings
        {
            ObservedNavigationSourceUrlPatterns = missing == "source" ? [] : ["https://example.test/source"],
            ObservedNavigationEntryUrlPatterns = missing == "entry" ? [] : [missing == "pattern" ? "[" : "https://example.test/entry"]
        };
        Assert.Throws<ArgumentException>(() => Host(settings));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompleteOwnedSourceAuthorizesExactRepeatedContentReadsWithoutChangingBaseRules(bool separateHost)
    {
        await using var site = await Site.Start();
        site.SeparateHost = separateHost;
        var settings = site.Settings(); var original = settings.AllowedNavigationUrlPatterns.ToArray();
        await using var host = Host(settings);
        var source = await Read(host, site.Origin + "/search?q=1");
        Assert.True(source.ObservedSourceAccepted);
        var records = source.ObservationSnapshot!.Pages.SelectMany(p => p.Records).ToArray();
        Assert.Equal(2, records.Count(r => r.Href == site.Entry));
        var first = await Read(host, site.Entry);
        Assert.Null(first.ObservedSourceAccepted);
        var second = await Read(host, site.Entry);
        Assert.Equal(site.Entry, first.NavigationEvidence!.RequestedUrl);
        Assert.Equal(new[] { 302, 200 }, first.NavigationEvidence.Hops.Select(h => h.StatusCode));
        Assert.NotEqual(first.ObservationSnapshot!.Id, second.ObservationSnapshot!.Id);
        Assert.Equal(2, site.EntryHits);
        Assert.Equal(original, settings.AllowedNavigationUrlPatterns);
        Assert.Equal(new[] { "127.0.0.1" }, settings.AllowedHosts);
        Assert.Throws<InvalidOperationException>(() => BrowserNavigationPolicy.ValidateNavigationTarget(site.Entry, settings));
        await using var other = Host(settings);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Read(other, site.Entry));
        Assert.Equal(2, site.EntryHits);
    }

    [Theory]
    [InlineData("unobserved")]
    [InlineData("query")]
    [InlineData("fragment")]
    [InlineData("path")]
    [InlineData("close")]
    [InlineData("new_source")]
    [InlineData("failed_source")]
    [InlineData("selector")]
    [InlineData("text")]
    [InlineData("disabled")]
    [InlineData("redirect")]
    [InlineData("interaction")]
    public async Task MissingExpiredOrNonReadAuthorityNeverContactsTheEntry(string change)
    {
        await using var site = await Site.Start();
        var settings = site.Settings();
        if (change == "disabled")
        { settings.ObservedNavigationSourceUrlPatterns = []; settings.ObservedNavigationEntryUrlPatterns = []; }
        await using var host = Host(settings);
        await Read(host, site.Origin + "/search?q=1", change == "text" ? "text" : "observation_complete", change == "selector" ? "main" : null);
        var target = site.Entry;
        switch (change)
        {
            case "unobserved": target = site.Origin + "/ad/unseen?opaque=%2F"; break;
            case "query": target += "&extra=1"; break;
            case "fragment": target += "#reviews"; break;
            case "path": target = target.Replace("/ad/", "/other/../ad/", StringComparison.Ordinal); break;
            case "close": await host.CloseAsync(TestContext.Current.CancellationToken); break;
            case "new_source": await Read(host, site.Origin + "/search?q=2"); break;
            case "failed_source": site.FailSource = true; _ = await Record.ExceptionAsync(() => Read(host, site.Origin + "/search?q=2")); break;
            case "redirect": site.UnobservedRedirect = true; break;
        }
        if (change == "interaction")
            await Assert.ThrowsAnyAsync<Exception>(() => host.ClickAsync("#entry", "load", 5000, TestContext.Current.CancellationToken));
        else await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Read(host, target));
        Assert.Equal(change == "redirect" ? 1 : 0, site.EntryHits);
        Assert.Equal(0, site.UnobservedHits);
        // A failed evidence read clears the old grant, including after a denied URL.
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Read(host, site.Entry));
        Assert.Equal(change == "redirect" ? 1 : 0, site.EntryHits);
    }

    [Fact]
    public async Task AnOwnedSourceResponseCommittingDuringAcquisitionRetainsItsOwnAuthority()
    {
        await using var site = await Site.Start(); site.HoldSecondSource = true;
        Task<IResponse?>? reload = null; var injected = false; var diagnostics = new ScopeLogger();
        await using var host = new PlaywrightBrowserHost(Options.Create(site.Settings()), diagnostics)
        {
            NavigationReadCheckpoint = async (page, token) =>
            {
                if (injected) return;
                injected = true;
                reload = page.ReloadAsync(new() { WaitUntil = WaitUntilState.DOMContentLoaded });
                await site.LateSourceStarted.Task.WaitAsync(token);
            },
            NavigationAcquisitionCheckpoint = async (_, token) =>
            {
                if (reload is null) return;
                site.ReleaseLateSource.TrySetResult();
                await reload.WaitAsync(token); reload = null;
            }
        };
        var source = await Read(host, site.Origin + "/search?q=1");
        Assert.True(source.Success);
        Assert.Equal(2, site.SourceHits);
        var destination = await Read(host, site.Entry);
        Assert.True(destination.Success);
        Assert.Contains(diagnostics.Messages, message => message.Contains("owned_source_commit", StringComparison.Ordinal));
        Assert.DoesNotContain(diagnostics.Messages, message => message.Contains("unowned_source_commit", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewSearchDuringPublicationCannotRestoreTheOldAuthority(bool sameAddress)
    {
        await using var site = await Site.Start(); var injected = false;
        var diagnostics = new ScopeLogger();
        await using var host = new PlaywrightBrowserHost(Options.Create(site.Settings()), diagnostics)
        {
            ObservationCheckpoint = async (page, phase, token) =>
            {
                if (phase != "publish" || injected) return;
                injected = true;
                await page.GotoAsync(site.Origin + "/search?q=" + (sameAddress ? "1" : "2")).WaitAsync(token);
            }
        };
        var moved = await Read(host, site.Origin + "/search?q=1");
        Assert.False(moved.ObservedSourceAccepted);
        Assert.Equal(site.Origin + "/search?q=" + (sameAddress ? "1" : "2"), moved.Url);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Read(host, site.Entry));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Read(host, site.Origin + "/ad/two?opaque=%2F"));
        Assert.Equal(0, site.EntryHits);
        Assert.Contains(diagnostics.Messages, message => message.Contains("source_changed_during_acquisition", StringComparison.Ordinal));
        Assert.Contains(diagnostics.Messages, message => message.Contains("unowned_source_request", StringComparison.Ordinal));
        await Read(host, site.Origin + "/search?q=2");
        Assert.True((await Read(host, site.Origin + "/ad/two?opaque=%2F")).Success);
        Assert.Contains(diagnostics.Messages, message => message.Contains("complete_owned_source", StringComparison.Ordinal));
        Assert.DoesNotContain(diagnostics.Messages, message => message.Contains(site.Origin, StringComparison.Ordinal) || message.Contains("opaque=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReplacedSearchAndHistoryChangeRequireFreshOwnedSearchBeforeFollowingLinks()
    {
        var ct = TestContext.Current.CancellationToken;
        var searches = 0;
        var visits = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await using var site = await LoopbackTestServer.StartAsync(async context =>
        {
            context.Response.ContentType = "text/html";
            if (context.Request.Path == "/search")
            {
                var item = Interlocked.Increment(ref searches) == 3 ? "fresh" : "stale";
                await context.Response.WriteAsync($"<main><a href='/item/{item}'>Result</a></main>", ct);
            }
            else if (context.Request.Path.StartsWithSegments("/item"))
            {
                visits.Enqueue(context.Request.Path.Value!);
                await context.Response.WriteAsync("<main>Item details</main>", ct);
            }
        }, ct);
        var search = site.Origin + "/search?q=hello%20world";
        var sourcePattern = Regex.Escape(site.Origin) + @"/search\?q=hello(?:%20|\+)world";
        var mutations = 0;
        var diagnostics = new ScopeLogger();
        await using var host = new PlaywrightBrowserHost(Options.Create(new BrowserServerSettings
        {
            AllowedNavigationUrlPatterns = [sourcePattern],
            ObservedNavigationSourceUrlPatterns = [sourcePattern],
            ObservedNavigationEntryUrlPatterns = [Regex.Escape(site.Origin) + @"/item/(?:stale|fresh)"]
        }), diagnostics)
        {
            ObservationCheckpoint = async (page, phase, token) =>
            {
                if (phase != "publish") return;
                if (++mutations == 1) await page.ReloadAsync().WaitAsync(token);
                else if (mutations == 2)
                    await page.EvaluateAsync("history.replaceState(null, '', '/search?' + new URLSearchParams(location.search))").WaitAsync(token);
            }
        };
        var withheld = await Read(host, search);
        Assert.False(withheld.ObservedSourceAccepted);
        Assert.Equal(3, withheld.Acquisition!.Attempts);
        Assert.Equal(new[] { "navigation", "navigation" }, withheld.Acquisition.Invalidations.Select(i => i.Reason));
        Assert.Equal(search, withheld.NavigationEvidence!.TerminalResponse!.Url);
        Assert.Equal(200, withheld.NavigationEvidence.TerminalResponse.StatusCode);
        Assert.Equal(site.Origin + "/search?q=hello+world", withheld.NavigationEvidence.DocumentUrl);
        var stale = withheld.ObservationSnapshot!;
        Assert.False(stale.CaptureTruncated || stale.ManifestTruncated);
        Assert.Contains(stale.Pages.SelectMany(p => p.Records), r => r.Href == site.Origin + "/item/stale");
        Assert.Contains(diagnostics.Messages, m => m.Contains("source_changed_during_acquisition", StringComparison.Ordinal) && m.Contains(stale.Id, StringComparison.Ordinal));
        var currentPage = await Read(host, null);
        Assert.False(currentPage.ObservedSourceAccepted);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Read(host, site.Origin + "/item/stale"));

        var refreshed = await Read(host, search);
        Assert.True(refreshed.ObservedSourceAccepted);
        Assert.Equal(3, searches);
        Assert.NotEqual(stale.Id, refreshed.ObservationSnapshot!.Id);
        var fresh = Assert.Single(refreshed.ObservationSnapshot.Pages.SelectMany(p => p.Records), r => r.Kind == "link");
        Assert.Equal(site.Origin + "/item/fresh", fresh.Href);
        Assert.True((await Read(host, fresh.Href!)).Success);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Read(host, site.Origin + "/item/stale"));
        Assert.Equal(new[] { "/item/fresh" }, visits);
    }

    private static PlaywrightBrowserHost Host(BrowserServerSettings settings)
        => new(Options.Create(settings), NullLogger<PlaywrightBrowserHost>.Instance);
    private static Task<BrowserContentResult> Read(PlaywrightBrowserHost host, string? url, string format = "observation_complete", string? selector = null)
        => host.GetContentAsync(url, "load", 30000, selector, format, 8000, false, TestContext.Current.CancellationToken);

    private sealed class ScopeLogger : ILogger<PlaywrightBrowserHost>
    {
        internal System.Collections.Concurrent.ConcurrentBag<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var text = formatter(state, exception);
            if (text.StartsWith("Observed navigation scope ", StringComparison.Ordinal)) Messages.Add(text);
        }
    }

    private sealed class Site : IAsyncDisposable
    {
        private LoopbackTestServer _server = null!;
        internal string Origin => _server.Origin;
        private string EntryOrigin => SeparateHost ? Origin.Replace("127.0.0.1", "localhost", StringComparison.Ordinal) : Origin;
        internal string Entry => EntryOrigin + "/ad/one?opaque=%2F";
        internal int EntryHits, UnobservedHits, SourceHits;
        internal bool FailSource, UnobservedRedirect, SeparateHost, HoldSecondSource, RedirectSource;
        internal TaskCompletionSource LateSourceStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReleaseLateSource { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal static async Task<Site> Start()
        {
            var site = new Site();
            site._server = await LoopbackTestServer.StartAsync(async context =>
            {
                var path = context.Request.Path.Value!;
                if (path == "/ad/one")
                {
                    Interlocked.Increment(ref site.EntryHits);
                    context.Response.Redirect(site.UnobservedRedirect ? site.EntryOrigin + "/ad/unseen?opaque=%2F" : site.Origin + "/product/one"); return;
                }
                if (path == "/ad/unseen") Interlocked.Increment(ref site.UnobservedHits);
                if (path == "/search")
                {
                    var hit = Interlocked.Increment(ref site.SourceHits);
                    if (site.RedirectSource) { context.Response.Redirect(site.Origin + "/product/one"); return; }
                    if (hit == 2 && site.HoldSecondSource)
                    {
                        site.LateSourceStarted.TrySetResult();
                        await site.ReleaseLateSource.Task.WaitAsync(context.RequestAborted);
                    }
                    if (site.FailSource) context.Response.StatusCode = 503;
                    var href = context.Request.Query["q"] == "1" ? site.Entry : site.Origin + "/ad/two?opaque=%2F";
                    context.Response.ContentType = "text/html";
                    await context.Response.WriteAsync("<html><body><main><h1>Source</h1><a id='entry' href='" + href +
                        "'>One</a><a href='" + href + "'>Repeated</a></main></body></html>"); return;
                }
                context.Response.ContentType = "text/html";
                await context.Response.WriteAsync("<html><body><main><h1>Destination</h1><p>Observed content</p></main></body></html>");
            }, TestContext.Current.CancellationToken);
            return site;
        }
        internal BrowserServerSettings Settings() => new()
        {
            AllowedHosts = ["127.0.0.1"],
            AllowedNavigationUrlPatterns = [Regex.Escape(Origin) + @"/(?:search\?q=[12]|product/[^?#]+)"],
            ObservedNavigationSourceUrlPatterns = [Regex.Escape(Origin) + @"/search\?q=[12]"],
            ObservedNavigationEntryUrlPatterns = [Regex.Escape(EntryOrigin) + @"/ad/[a-z]+\?opaque=[^#]+"],
            MaxObservationRecords = 100, MaxObservationPages = 100
        };
        public ValueTask DisposeAsync() => _server.DisposeAsync();
    }
}
