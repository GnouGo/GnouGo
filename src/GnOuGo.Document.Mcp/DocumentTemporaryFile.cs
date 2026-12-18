using System.ComponentModel;
using System.Security.Cryptography;
using GnOuGo.Mcp.Core;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace GnOuGo.Document.Mcp;

public sealed record TemporaryFileRelease(bool Released);

[McpServerToolType]
public sealed class DocumentTemporaryFileTools(DocumentPolicy policy, IOptions<DocumentServerSettings> options)
{
    [McpMeta("gnougo", JsonValue = McpEffectMetadata.Lifecycle)]
    [McpServerTool(Name = "document_release_temporary", Destructive = true, Idempotent = true,
        UseStructuredContent = true, OutputSchemaType = typeof(TemporaryFileRelease)),
     Description("Release the temporary copies staged by the host for this execution after their last use, including in finally. Repeated release succeeds. The host fixes the files and verifies their digests. Evidence and published deliverables are retained.")]
    public async Task<TemporaryFileRelease> ReleaseAsync(CancellationToken ct)
    {
        var settings = options.Value;
        if (!settings.EnableTemporaryRelease || string.IsNullOrWhiteSpace(settings.TemporaryRunDirectory) || settings.TemporaryFiles.Count == 0)
            throw new McpException("This execution has no temporary file release grant.");
        var root = policy.ResolveFilePath(settings.TemporaryRunDirectory);
        if (Path.GetRelativePath(policy.DefaultWorkingDirectory, root) is "." or ".." ||
            !GnOuGo.Workspace.GnOuGoWorkspace.IsPathWithinRoot(root, policy.DefaultWorkingDirectory))
            throw new McpException("The execution requires its own staging directory.");
        for (var dir = new DirectoryInfo(root); dir is not null; dir = dir.Parent)
            if (dir.LinkTarget is not null || dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new McpException("The temporary file directory is unavailable or linked.");
        foreach (var grant in settings.TemporaryFiles)
        {
            if (string.IsNullOrWhiteSpace(grant.Name) || grant.Name is "." or ".." ||
                grant.Name.IndexOfAny(['/', '\\', ':', '*', '?']) >= 0 || grant.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                grant.Sha256.Length != 64 || !grant.Sha256.All(char.IsAsciiHexDigitLower))
                throw new McpException("Invalid host staging grant.");
            var path = policy.ResolveFilePath(Path.Combine(root, grant.Name));
            if (settings.PublicationFiles.Any(p => string.Equals(policy.ResolveFilePath(p), path, StringComparison.OrdinalIgnoreCase)))
                throw new McpException("A publication grant protects this file.");
            await ReleaseFileAsync(path, grant.Sha256, ct);
        }
        return new(true);
    }

    private async Task ReleaseFileAsync(string path, string digest, CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget is not null || info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new McpException("The temporary file is linked.");
        try
        {
            await using var input = info.Open(FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length > policy.MaxFileSizeBytes ||
                Convert.ToHexStringLower(await SHA256.HashDataAsync(input, ct)) != digest)
                throw new McpException("The staged temporary file has changed.");
            ct.ThrowIfCancellationRequested();
            File.Delete(path);
        }
        catch (FileNotFoundException) { } // A prior release completed in this isolated directory.
        catch (DirectoryNotFoundException) { } // Retention already retired the run directory.
    }
}
