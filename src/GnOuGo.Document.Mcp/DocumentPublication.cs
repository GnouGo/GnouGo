using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using GnOuGo.Mcp.Core;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace GnOuGo.Document.Mcp;

public sealed record DocumentPublication(string DownloadPath, string FileName, long SizeBytes, DateTimeOffset ExpiresUtc,
    string Sha256, string FileId, string TenantId);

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
     Description("Publish one host-granted workspace file. Files reopens its tenant-owned stored object and verifies the actual bytes before issuing a receipt. Match SHA-256 and length against the uploaded source, tenant, file name and ID before returning the same-origin downloadPath, sha256, sizeBytes, identity and expiry. A failed or uncertain publication returns no download reference.")]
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
        using var hash = SHA256.Create();
        using var hashingStream = new CryptoStream(stream, hash, CryptoStreamMode.Read, leaveOpen: true);
        using var content = new StreamContent(hashingStream);
        content.Headers.ContentLength = size;
        content.Headers.ContentType = new MediaTypeHeaderValue(info.Extension.ToLowerInvariant() switch
        {
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".pdf" => "application/pdf",
            _ => "application/octet-stream"
        });
        var upload = new Uri(origin, "api/files?fileName=" + Uri.EscapeDataString(info.Name) + "&tenantId=" + Uri.EscapeDataString(settings.FilesTenantId));
        using var response = await PostOnceAsync(upload, content, ct);
        if (response.StatusCode != HttpStatusCode.Created)
            throw new McpException($"Files returned HTTP {(int)response.StatusCode} without a verified publication. Reconcile this attempt before uploading again.");
        using var receipt = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        var result = receipt.RootElement;
        var digest = Convert.ToHexStringLower(hash.Hash ?? throw new McpException("The complete upload was not read."));
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("id", out var fileId) ||
            fileId.GetString() is not { Length: 32 } id || !id.All(char.IsAsciiHexDigitLower) ||
            !result.TryGetProperty("tenantId", out var tenantId) || tenantId.GetString() != settings.FilesTenantId ||
            !result.TryGetProperty("fileName", out var fileName) || fileName.GetString() != info.Name ||
            !result.TryGetProperty("sizeBytes", out var sizeBytes) || !sizeBytes.TryGetInt64(out var length) || length != size ||
            !result.TryGetProperty("sha256", out var sha256) || sha256.GetString() != digest ||
            !result.TryGetProperty("expiresUtc", out var expiration) || !expiration.TryGetDateTimeOffset(out var expiry) || expiry <= DateTimeOffset.UtcNow)
            throw new McpException("The Files receipt does not match the submitted file and tenant.");
        return new("/api/files/" + id, info.Name, size, expiry, digest, id, settings.FilesTenantId);
    }

    private static async Task<HttpResponseMessage> PostOnceAsync(Uri upload, HttpContent content, CancellationToken ct)
    {
        try { return await Files.PostAsync(upload, content, ct); }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new McpException("Files publication outcome is unknown. Reconcile the original invocation before another upload.", ex);
        }
    }
}
