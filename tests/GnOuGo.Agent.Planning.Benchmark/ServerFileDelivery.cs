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

    internal static bool Received(JsonObject report, string folder, string name, string? expectedReference)
    {
        var path = Path.Combine(folder, name);
        var caller = report["caller_response"] as JsonObject;
        if (string.IsNullOrEmpty(expectedReference) || !File.Exists(path) || new FileInfo(path).LinkTarget is not null ||
            caller?["run"]?.ToString() != report["execution_run_id"]?.ToString() || caller?["agent"]?.ToString() != report["run"]?.ToString() ||
            caller?["downloads"] is not JsonArray downloads || report["events"] is not JsonArray events) return false;
        using var stream = File.OpenRead(path);
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(stream));
        return events.OfType<JsonObject>().Any(e => e["server"]?.ToString() == "GnOuGo.Document.Mcp" && e["tool"]?.ToString() == "document_publish" &&
            e["error"]?.GetValue<bool>() == false && e["result"]?["fileName"]?.ToString() == name &&
            e["result"]?["sizeBytes"]?.GetValue<long>() == stream.Length && e["result"]?["downloadPath"]?.ToString() == expectedReference &&
            downloads.OfType<JsonObject>().Any(d => d["path"]?.ToString() == expectedReference && d["status"]?.GetValue<int>() == 200 &&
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
