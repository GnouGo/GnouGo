using System.Security.Cryptography;
using System.Text.Json.Nodes;
using GnOuGo.Document.Mcp;
using GnOuGo.Files.Server;
using GnOuGo.KeyVault.Core.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol;

namespace GnOuGo.Agent.Server.Tests;

public sealed class ServerFileDeliveryTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(320043, false)]
    [InlineData(320043, true)]
    public async Task PublisherChecksStoredBytesBeforeAnIndependentDownload(int size, bool corruptStoredBytes)
    {
        var root = Directory.CreateTempSubdirectory("gnougo-verified-download-");
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root.FullName });
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddInMemoryCollection();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration["Files:DatabasePath"] = Path.Combine(root.FullName, "files.db");
            builder.Configuration["Files:StorageRootPath"] = Path.Combine(root.FullName, "encrypted");
            builder.Configuration["OpenTelemetry:TenantId"] = "run-tenant";
            var vault = new KeyVaultRecordStore(Path.Combine(root.FullName, "keys.db"));
            builder.Services.AddSingleton<IKeyVaultRecordStore>(corruptStoredBytes
                ? new CorruptStoredUpload(vault, builder.Configuration["Files:StorageRootPath"]!) : vault);
            builder.Services.AddGnOuGoFilesServer(builder.Configuration, collectExpiredFiles: false);
            await using var app = builder.Build();
            app.MapGnOuGoFilesServer();
            await app.Services.InitializeGnOuGoFilesServerAsync();
            await app.StartAsync(ct);
            var name = "delivery.xlsx";
            var bytes = RandomNumberGenerator.GetBytes(size);
            await File.WriteAllBytesAsync(Path.Combine(root.FullName, name), bytes, ct);
            var settings = new DocumentServerSettings { DefaultWorkingDirectory = root.FullName, FilesTenantId = "run-tenant",
                FilesOrigin = app.Urls.Single(), EnablePublication = true, PublicationFiles = [name] };
            var publisher = new DocumentPublicationTools(new DocumentPolicy(settings, root.FullName), Options.Create(settings));
            if (corruptStoredBytes)
            {
                var failure = await Assert.ThrowsAsync<McpException>(() => publisher.PublishAsync(name, ct));
                Assert.Contains("without a verified publication", failure.Message);
                using var inspect = new HttpClient { BaseAddress = new Uri(settings.FilesOrigin) };
                var listing = JsonNode.Parse(await inspect.GetStringAsync("/api/files", ct));
                Assert.Empty(listing!["files"]!.AsArray());
                return;
            }
            var result = await publisher.PublishAsync(name, ct);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), result.Sha256);
            Assert.Equal(size, result.SizeBytes);
            Assert.Equal("run-tenant", result.TenantId);
            Assert.Equal("/api/files/" + result.FileId, result.DownloadPath);
            using var caller = new HttpClient { BaseAddress = new Uri(settings.FilesOrigin) };
            Assert.Equal(bytes, await caller.GetByteArrayAsync(result.DownloadPath, ct));
            using var foreign = await caller.GetAsync(result.DownloadPath + "?tenantId=other", ct);
            Assert.Equal(System.Net.HttpStatusCode.NotFound, foreign.StatusCode);
            await Assert.ThrowsAsync<McpException>(() => publisher.PublishAsync("another.xlsx", ct));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(true);
        }
    }

    // Introduce a same-length storage fault after the write completes and before publication readback.
    private sealed class CorruptStoredUpload(IKeyVaultRecordStore inner, string root) : IKeyVaultRecordStore
    {
        public async Task<KeyVaultRecordValue> UpsertAsync(string collection, string tenantId, string key, string value, string author, CancellationToken ct = default)
        {
            var record = await inner.UpsertAsync(collection, tenantId, key, value, author, ct);
            if (collection == "files-manifests-v2" && File.Exists(Path.Combine(root, "objects-v2", key + ".enc")))
            {
                using var file = File.Open(Path.Combine(root, "objects-v2", key + ".enc"), FileMode.Open, FileAccess.ReadWrite);
                var first = file.ReadByte();
                file.Position = 0;
                file.WriteByte((byte)(first ^ 1));
            }
            return record;
        }

        public Task<KeyVaultRecordValue?> GetAsync(string collection, string tenantId, string key, string author, CancellationToken ct = default) =>
            inner.GetAsync(collection, tenantId, key, author, ct);
        public Task<IReadOnlyList<KeyVaultRecordValue>> ListAsync(string collection, string tenantId, string author, CancellationToken ct = default) =>
            inner.ListAsync(collection, tenantId, author, ct);
        public Task<bool> DeleteAsync(string collection, string tenantId, string key, string author, CancellationToken ct = default) =>
            inner.DeleteAsync(collection, tenantId, key, author, ct);
    }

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
