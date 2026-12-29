using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace GnOuGo.Browser.Mcp;

internal static class BrowserMcpJson
{
    public static JsonSerializerOptions SerializerOptions { get; } = CreateSerializerOptions();
    public static JsonTypeInfo<BrowserContentResult> ContentResultTypeInfo { get; } =
        (JsonTypeInfo<BrowserContentResult>)SerializerOptions.GetTypeInfo(typeof(BrowserContentResult));

    // Publish the same authoritative record contract at both consumer-visible
    // paths. The SDK otherwise emits a collection $ref with an empty items sibling;
    // a selected subtree must remain usable without its former document root.
    public static JsonElement ContentSchema(JsonElement generated)
    {
        var schema = JsonNode.Parse(generated.GetRawText())!.AsObject();
        var properties = schema["properties"]!.AsObject();
        var required = properties["observationSnapshot"]!["required"]!.AsArray();
        foreach (var flag in new[] { "hasLinkPrefix", "hasTextMatches", "hasTextReview" })
            if (!required.Any(field => field?.GetValue<string>() == flag)) required.Add((JsonNode?)JsonValue.Create(flag));
        var records = properties["observation"]!["properties"]!["records"]!;
        records["maxItems"] = BrowserServerSettings.ObservationRecordsPerPageCeiling;
        records["items"]!["properties"]!["actions"]!["items"] = new JsonObject
            { ["type"] = "string", ["enum"] = new JsonArray("activate", "follow", "fill", "select", "press") };
        // The SDK loses nullable dictionary-value annotations. Missing ancestor
        // context is emitted as null; preserve the object's existing constraints.
        records["items"]!["properties"]!["ancestorAttributes"]!["additionalProperties"]!["type"] = new JsonArray("object", "null");
        var pages = properties["observationSnapshot"]!["properties"]!["pages"]!;
        pages["maxItems"] = BrowserServerSettings.ObservationPageCeiling;
        pages["items"]!["properties"]!["records"] = records.DeepClone();
        properties["observationSnapshot"]!["properties"]!["linkPrefix"]!["properties"]!["links"]!["items"]!["properties"]!["href"]!["pattern"] = BrowserNavigationPolicy.HttpUrlPattern;
        properties["observationSnapshot"]!["properties"]!["textMatches"]!["properties"]!["records"]!["maxItems"] = BrowserObservationTextMatches.MaxRecords;
        properties["observationSnapshot"]!["properties"]!["textReview"]!["properties"]!["pages"]!["maxItems"] = BrowserServerSettings.ObservationPageCeiling;
        properties["observationManifest"]!["properties"]!["pages"]!["maxItems"] = BrowserServerSettings.ObservationPageCeiling;
        using var document = JsonDocument.Parse(schema.ToJsonString());
        return document.RootElement.Clone();
    }

    private static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.TypeInfoResolverChain.Insert(0, BrowserMcpJsonContext.Default.WithAddedModifier(info =>
        {
            if (info.Type != typeof(BrowserContentResult)) return;
            var marker = info.Properties.Single(property => property.Name == "observedSourceAccepted");
            marker.ShouldSerialize = (result, value) =>
                value is not null || result is BrowserContentResult { Success: true, Format: "observation_complete" };
        }));
        return options;
    }
}

[JsonSerializable(typeof(BrowserContentResult))]
[JsonSerializable(typeof(BrowserTextMatch))]
[JsonSerializable(typeof(BrowserObservationCapture))]
[JsonSerializable(typeof(BrowserActionResult))]
[JsonSerializable(typeof(BrowserKeyActionResult))]
[JsonSerializable(typeof(BrowserSelectResult))]
[JsonSerializable(typeof(BrowserWaitResult))]
[JsonSerializable(typeof(BrowserScreenshotResult))]
[JsonSerializable(typeof(BrowserCloseResult))]
[JsonSerializable(typeof(BrowserToolErrorResult))]
[JsonSerializable(typeof(BrowserToolCorrelation))]
[JsonSerializable(typeof(BrowserServerSettings))]
[JsonSerializable(typeof(BrowserObservationTextReview))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int?))]
[JsonSerializable(typeof(bool))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class BrowserMcpJsonContext : JsonSerializerContext;
