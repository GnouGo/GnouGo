using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;

namespace GnOuGo.Agent.Server.Tests;

public sealed class ServerLiveInspectionExportTests
{
    [Theory]
    [InlineData("paged")]
    [InlineData("index")]
    [InlineData("foreign")]
    [InlineData("stalled")]
    public async Task TerminalExportConsumesBothOwnedCursorsAndDownloadsEachCallOnce(string scenario)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var handler = new Pages(scenario);
            using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };
            var indexOnly = scenario == "index";
            var export = ServerLiveDiagnostics.ExportInspectionAsync(client, "owner", root.FullName, "fixture", indexOnly);
            if (scenario is not ("paged" or "index"))
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => export);
                Assert.Empty(handler.Downloads);
                return;
            }
            await export;
            var directory = Path.Combine(root.FullName, "artifacts/live-server-20261106/fixture");
            var summary = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "protected-inspection.json"),
                TestContext.Current.CancellationToken))!;
            Assert.Equal(3, handler.PagesRead);
            Assert.Equal(indexOnly ? Array.Empty<string>() : new[] { "a", "b" }, handler.Downloads);
            Assert.Equal(indexOnly ? 0 : 2, Directory.GetFiles(directory, "exchange-*.json").Length);
            if (indexOnly)
                Assert.Equal(new[] { "/api/planning/owner/calls/export?key=a", "/api/planning/owner/calls/export?key=b" },
                    summary["calls"]!.AsArray().Select(call => call!["exportPath"]!.GetValue<string>()));
            Assert.Equal(2, summary["callCount"]!.GetValue<int>());
            Assert.Equal("updated", summary["calls"]![0]!["status"]!.GetValue<string>());
            Assert.Equal(new long[] { 1, 2, 3 }, summary["events"]!.AsArray().Select(e => e!["sequence"]!.GetValue<long>()));
            Assert.False(summary["hasMoreCalls"]!.GetValue<bool>());
            Assert.False(summary["hasMoreEvents"]!.GetValue<bool>());
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class Pages(string scenario) : HttpMessageHandler
    {
        public int PagesRead { get; private set; }
        public List<string> Downloads { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!;
            var query = QueryHelpers.ParseQuery(url.Query);
            if (url.AbsolutePath == "/api/planning/owner/calls/export")
            {
                Downloads.Add(query["key"].ToString());
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
            }
            Assert.Equal("/api/planning/owner/inspection", url.AbsolutePath);
            var page = ++PagesRead;
            if (page == 1) Assert.Empty(query);
            else
            {
                Assert.Equal((page - 1).ToString(System.Globalization.CultureInfo.InvariantCulture), query["after"].ToString());
                Assert.Equal(page - 1, JsonNode.Parse(query["callsAfter"].ToString())!["event"]!.GetValue<int>());
            }
            var calls = page switch
            {
                1 => new JsonArray(new JsonObject { ["key"] = "a" }),
                2 => new JsonArray(new JsonObject { ["key"] = "a", ["status"] = "updated" }, new JsonObject { ["key"] = "b" }),
                _ => new JsonArray()
            };
            var metadata = new JsonObject
            {
                ["sessionId"] = scenario == "foreign" && page == 2 ? "different" : "owner",
                ["events"] = new JsonArray(new JsonObject { ["sequence"] = page }), ["calls"] = calls,
                ["nextEvent"] = scenario == "stalled" ? 1 : page, ["hasMoreEvents"] = page < 3,
                ["nextCallCursor"] = new JsonObject { ["event"] = page }, ["hasMoreCalls"] = page == 1
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(metadata) });
        }
    }
}
