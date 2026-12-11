using GnOuGo.Files.Core;
using GnOuGo.Files.Server.Web;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class ServerFileDelivery
{
    internal static bool Required(JsonObject report) => report["files_delivery"]?.GetValue<bool>() == true;
    internal static string[] Names(string scenario) => scenario switch
    {
        "amazon" => ["products.xlsx"], "deckcraft" => ["before.pptx", "after.pptx"], _ => []
    };

    internal static async Task<JsonObject> ReadUploadReceiptsAsync(DurableFileStore files, string tenant,
        string scenario, JsonArray events, CancellationToken ct)
    {
        var receipts = new JsonObject();
        var names = Names(scenario);
        foreach (var publication in events.OfType<JsonObject>().Where(e => e["server"]?.ToString() == "GnOuGo.Document.Mcp" &&
            e["tool"]?.ToString() == "document_publish" && e["error"]?.GetValue<bool>() == false))
        {
            if (publication["result"]?["downloadPath"]?.ToString() is not { } path || !path.StartsWith("/api/files/", StringComparison.Ordinal) ||
                publication["result"]?["fileName"]?.ToString() is not { } name || !names.Contains(name, StringComparer.Ordinal)) continue;
            string id;
            try { id = FilesLinks.ResolveUploadId(path, null); }
            catch (ArgumentException) { continue; }
            if (await files.InspectUploadAsync(tenant, id, ct) is { } stored && stored.Name == name)
                receipts[path] = new JsonObject { ["fileName"] = stored.Name, ["sizeBytes"] = stored.Size, ["sha256"] = stored.Digest };
        }
        return receipts;
    }

    internal static bool Received(JsonObject report, string folder, string name, string? expectedReference)
    {
        var path = Path.Combine(folder, name);
        var caller = report["caller_response"] as JsonObject;
        if (string.IsNullOrEmpty(expectedReference) || !File.Exists(path) || new FileInfo(path).LinkTarget is not null ||
            caller?["run"]?.ToString() != report["execution_run_id"]?.ToString() || caller?["agent"]?.ToString() != report["run"]?.ToString() ||
            caller?["downloads"] is not JsonArray downloads || report["events"] is not JsonArray events) return false;
        using var stream = File.OpenRead(path);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(stream));
        if (report["upload_receipts"] is JsonObject receipts &&
            (receipts[expectedReference] is not JsonObject stored || stored["fileName"]?.ToString() != name ||
             stored["sizeBytes"]?.GetValue<long>() != stream.Length || stored["sha256"]?.ToString() != sha256)) return false;
        return events.OfType<JsonObject>().Any(e => e["server"]?.ToString() == "GnOuGo.Document.Mcp" && e["tool"]?.ToString() == "document_publish" &&
            e["error"]?.GetValue<bool>() == false && e["result"]?["fileName"]?.ToString() == name &&
            (report["verified_publication"]?.GetValue<bool>() != true ||
                e["result"]?["sha256"]?.ToString() == sha256 && e["result"]?["tenantId"]?.ToString() == "benchmark" &&
                "/api/files/" + e["result"]?["fileId"]?.ToString() == expectedReference) &&
            e["result"]?["sizeBytes"]?.GetValue<long>() == stream.Length && e["result"]?["downloadPath"]?.ToString() == expectedReference &&
            downloads.OfType<JsonObject>().Any(d => d["path"]?.ToString() == expectedReference && d["status"]?.GetValue<int>() == 200 &&
                (report["execution_origin"] is null || d["origin"]?.ToString() == report["execution_origin"]!.ToString()) &&
                d["bytes"]?.GetValue<long>() == stream.Length && d["sha256"]?.ToString() == sha256));
    }

    internal static bool VerifiedWorkbookReceived(JsonObject report, string workspace, string folder)
    {
        if (report["execution"]?["outputs"]?["finalOutcome"] is not JsonValue value || !value.TryGetValue<string>(out var json)) return false;
        try
        {
            return JsonNode.Parse(json) is JsonObject outcome && outcome["verified"] is JsonValue verified &&
                verified.TryGetValue<bool>(out var passed) && passed &&
                LiveWorkflowOracles.SameWorkbook(outcome["workbookPath"], workspace, Path.Combine(folder, "products.xlsx")) &&
                Received(report, folder, "products.xlsx", outcome["downloadPath"]?.ToString());
        }
        catch (JsonException) { return false; }
    }
}
