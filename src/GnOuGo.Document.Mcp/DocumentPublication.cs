using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using GnOuGo.Mcp.Core;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace GnOuGo.Document.Mcp;

public sealed record DocumentPublication(string DownloadPath, string FileName, long SizeBytes, DateTimeOffset ExpiresUtc);

[McpServerToolType]
public sealed class DocumentPublicationTools(DocumentPolicy policy, IOptions<DocumentServerSettings> options)
{
    // Publication streams the file exactly once. Retries and reconciliation belong to the caller.
    private static readonly HttpClient Files = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false })
    {
        MaxResponseContentBufferSize = 65536
    };

    [McpMeta("gnougo", JsonValue = McpEffectMetadata.Write)]
    [McpServerTool(Name = "document_publish", UseStructuredContent = true, OutputSchemaType = typeof(DocumentPublication)),
     Description("Stream one existing, host-authorized workspace file to the local Files service. Before returning downloadPath, verify the HTTP 201 receipt's sizeBytes against the opened source stream length, its file name and tenant against the upload, and its file ID. Return the same-origin path, file name, verified byte count and expiry.")]
    public async Task<DocumentPublication> PublishAsync(
        [Description("Exact authorized file path relative to the workspace root.")] string filePath, CancellationToken ct)
    {
        var settings = options.Value;
        var path = policy.ResolveFilePath(filePath);
        if (!settings.EnablePublication || !policy.IsExtensionAllowed(path) ||
            !settings.PublicationFiles.Any(grant => policy.ResolveFilePath(grant) == path))
            throw new McpException("This file is outside the host's publication grant.");
        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new McpException("Publication requires an existing regular file.");
        for (var directory = info.Directory; directory is not null; directory = directory.Parent)
            if (directory.LinkTarget is not null || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new McpException("The file path crosses a directory link.");
        if (!Uri.TryCreate(settings.FilesOrigin, UriKind.Absolute, out var origin) || !origin.IsLoopback ||
            origin.Scheme is not ("http" or "https") || origin.UserInfo.Length != 0 || origin.PathAndQuery != "/" || origin.Fragment.Length != 0 ||
            string.IsNullOrWhiteSpace(settings.FilesTenantId))
            throw new McpException("Publication requires the local Files origin and tenant from the host.");

        await using var stream = info.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        var size = stream.Length;
        if (size > policy.MaxFileSizeBytes) throw new McpException("The file exceeds the authorized size limit.");
        using var content = new StreamContent(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue(info.Extension.ToLowerInvariant() switch
        {
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".pdf" => "application/pdf",
            _ => "application/octet-stream"
        });
        var upload = new Uri(origin, "api/files?fileName=" + Uri.EscapeDataString(info.Name) + "&tenantId=" + Uri.EscapeDataString(settings.FilesTenantId));
        using var response = await Files.PostAsync(upload, content, ct);
        if (response.StatusCode != HttpStatusCode.Created) throw new McpException("Files did not accept the publication.");
        using var receipt = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        var result = receipt.RootElement;
        if (result.GetProperty("id").GetString() is not { Length: 32 } id || !id.All(char.IsAsciiHexDigitLower) ||
            result.GetProperty("tenantId").GetString() != settings.FilesTenantId ||
            result.GetProperty("fileName").GetString() != info.Name || result.GetProperty("sizeBytes").GetInt64() != size)
            throw new McpException("The Files receipt does not match the submitted file and tenant.");
        return new("/api/files/" + id, info.Name, size, result.GetProperty("expiresUtc").GetDateTimeOffset());
    }
}
