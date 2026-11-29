using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace GnOuGo.Agent.Server.Tests;

public sealed class ServerFileDeliveryTests
{
    [Theory]
    [InlineData("delivered", true)]
    [InlineData("different_file", false)]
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
            var report = new JsonObject { ["run"] = "agent", ["execution_run_id"] = "run",
                ["execution"] = new JsonObject { ["outputs"] = new JsonObject { ["finalOutcome"] = result.ToJsonString() } },
                ["caller_response"] = new JsonObject { ["agent"] = "agent", ["run"] = "run", ["downloads"] = new JsonArray(download) },
                ["events"] = new JsonArray(new JsonObject { ["server"] = "GnOuGo.Document.Mcp", ["tool"] = "document_publish", ["error"] = false,
                    ["result"] = new JsonObject { ["fileName"] = "products.xlsx", ["downloadPath"] = url, ["sizeBytes"] = (long)bytes.Length } }) };
            Assert.Equal(expected, ServerFileDelivery.VerifiedWorkbookReceived(report, folder.FullName, folder.FullName));
        }
        finally { folder.Delete(true); }
    }
}
