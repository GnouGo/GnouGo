using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace GnOuGo.Agent.Server.Tests;

public sealed class ServerFileDeliveryTests
{
    [Fact]
    public async Task CallerReadsTheDigestOfTheIssuedUploadUnderItsOwnTenant()
    {
        var root = Directory.CreateTempSubdirectory("gnougo-publication-receipts-");
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var vault = new GnOuGo.KeyVault.Core.Services.KeyVaultRecordStore(Path.Combine(root.FullName, "vault.db"));
            var files = new GnOuGo.Files.Core.DurableFileStore(Path.Combine(root.FullName, "files"), vault);
            byte[] content = [1, 3, 5, 7];
            var upload = await files.UploadAsync("tenant", new MemoryStream(content), "application/octet-stream", "after.pptx", DateTimeOffset.UtcNow.AddHours(1), ct);
            var path = "/api/files/" + upload.Id;
            var events = new JsonArray(new JsonObject { ["server"] = "GnOuGo.Document.Mcp", ["tool"] = "document_publish", ["error"] = false,
                ["result"] = new JsonObject { ["downloadPath"] = path, ["fileName"] = "after.pptx", ["sizeBytes"] = content.Length } });
            var receipts = await ServerFileDelivery.ReadUploadReceiptsAsync(files, "tenant", "deckcraft", events, ct);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(content)), receipts[path]!["sha256"]!.ToString());
            Assert.Equal(content.LongLength, receipts[path]!["sizeBytes"]!.GetValue<long>());
            Assert.Empty(await ServerFileDelivery.ReadUploadReceiptsAsync(files, "other-tenant", "deckcraft", events, ct));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(true);
        }
    }

    [Theory]
    [InlineData("delivered", true)]
    [InlineData("different_file", false)]
    [InlineData("foreign_origin", false)]
    [InlineData("different_stored_digest", false)]
    [InlineData("missing_stored_receipt", false)]
    [InlineData("legacy_receipt", true)]
    [InlineData("different_bytes", false)]
    [InlineData("different_reference", false)]
    [InlineData("negative_outcome", false)]
    public void WorkbookRequiresMatchingPathPublicationAndDownloadedBytes(string variant, bool expected)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "products.xlsx");
            byte[] bytes = [8, 17, 35];
            File.WriteAllBytes(path, bytes);
            var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var url = "/api/files/" + Guid.NewGuid().ToString("N");
            var result = new JsonObject { ["workbookPath"] = variant == "different_file" ? "other.xlsx" : path,
                ["verified"] = variant != "negative_outcome", ["downloadPath"] = variant == "different_reference" ? "/other" : url };
            var download = new JsonObject { ["status"] = 200, ["bytes"] = (long)bytes.Length,
                ["sha256"] = variant == "different_bytes" ? "other" : digest, ["path"] = url };
            download["origin"] = variant == "foreign_origin" ? "https://foreign.example" : "http://127.0.0.1:8000";
            var report = new JsonObject { ["run"] = "agent", ["execution_run_id"] = "run",
                ["execution"] = new JsonObject { ["outputs"] = new JsonObject { ["finalOutcome"] = result.ToJsonString() } },
                ["caller_response"] = new JsonObject { ["agent"] = "agent", ["run"] = "run", ["downloads"] = new JsonArray(download) },
                ["events"] = new JsonArray(new JsonObject { ["server"] = "GnOuGo.Document.Mcp", ["tool"] = "document_publish", ["error"] = false,
                    ["result"] = new JsonObject { ["fileName"] = "products.xlsx", ["downloadPath"] = url, ["sizeBytes"] = (long)bytes.Length } }) };
            if (variant != "legacy_receipt") report["execution_origin"] = "http://127.0.0.1:8000";
            if (variant != "legacy_receipt")
                report["upload_receipts"] = variant == "missing_stored_receipt" ? new JsonObject() : new JsonObject
                {
                    [url] = new JsonObject { ["fileName"] = "products.xlsx", ["sizeBytes"] = (long)bytes.Length,
                        ["sha256"] = variant == "different_stored_digest" ? "other" : digest }
                };
            Assert.Equal(expected, ServerFileDelivery.VerifiedWorkbookReceived(report, folder.FullName, folder.FullName));
        }
        finally { folder.Delete(true); }
    }
}
