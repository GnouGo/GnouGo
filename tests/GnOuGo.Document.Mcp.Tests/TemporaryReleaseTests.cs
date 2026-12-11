using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using Xunit;

namespace GnOuGo.Document.Mcp.Tests;

public sealed class TemporaryReleaseTests
{
    [Fact]
    public async Task OnlyTheGrantedStagedCopyCanBeReleasedAndRetried()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var run = directory.CreateSubdirectory("run");
            var temp = Path.Combine(run.FullName, "staged.png");
            var deliverable = Path.Combine(run.FullName, "deliverable.png");
            byte[] content = [1, 2, 3];
            await File.WriteAllBytesAsync(temp, content, ct);
            await File.WriteAllBytesAsync(deliverable, content, ct);
            var staged = new StagedFileGrant("staged.png", Convert.ToHexStringLower(SHA256.HashData(content)));
            var settings = new DocumentServerSettings { DefaultWorkingDirectory = directory.FullName, TemporaryRunDirectory = "run",
                TemporaryFiles = [staged], PublicationFiles = ["run/deliverable.png"] };
            var tools = new DocumentTemporaryFileTools(new DocumentPolicy(settings, directory.FullName), Options.Create(settings));
            await Assert.ThrowsAsync<McpException>(() => tools.ReleaseAsync(ct));
            settings.EnableTemporaryRelease = true;
            settings.TemporaryFiles = [staged with { Name = "deliverable.png" }];
            await Assert.ThrowsAsync<McpException>(() => tools.ReleaseAsync(ct));
            settings.TemporaryFiles = [staged];
            await File.WriteAllBytesAsync(temp, [3, 2, 1], ct);
            await Assert.ThrowsAsync<McpException>(() => tools.ReleaseAsync(ct));
            Assert.True(File.Exists(temp));
            await File.WriteAllBytesAsync(temp, content, ct);
            Assert.True((await tools.ReleaseAsync(ct)).Released);
            Assert.True((await tools.ReleaseAsync(ct)).Released);
            Assert.False(File.Exists(temp));
            Assert.Equal(content, await File.ReadAllBytesAsync(deliverable, ct));
            run.MoveTo(Path.Combine(directory.FullName, "retired"));
            Assert.True((await tools.ReleaseAsync(ct)).Released);
        }
        finally { directory.Delete(recursive: true); }
    }
}
