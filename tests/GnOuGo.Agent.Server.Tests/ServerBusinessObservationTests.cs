using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Persistence;
using GnOuGo.KeyVault.Core.Services;
using Microsoft.Data.Sqlite;

namespace GnOuGo.Agent.Server.Tests;

public sealed class ServerBusinessObservationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResumesTheSameAuditedReadAfterWriterContention(bool lifecycle)
    {
        var root = Directory.CreateTempSubdirectory("gnougo-journal-observer-");
        var ct = TestContext.Current.CancellationToken;
        var vault = Path.Combine(root.FullName, "vault.db");
        var store = new EncryptedWorkflowRunStore(new KeyVaultRecordStore(vault),
            Path.Combine(root.FullName, "index.db"), Path.Combine(root.FullName, "owners"));
        const string tenant = "tenant", id = "run";
        try
        {
            var run = new WorkflowRun { TenantId = tenant, RunId = id, Status = WorkflowRunStatus.Running,
                Limits = new() { TenantId = tenant, RunId = id } };
            run.Invocations["step"] = new WorkflowInvocation { Id = "step", StepType = "set" };
            await store.CreateAsync(run, ct);

            await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = vault, Cache = SqliteCacheMode.Private, Pooling = false }.ToString());
            await connection.OpenAsync(ct);
            using var writer = connection.BeginTransaction(deferred: false);
            var reads = 0;
            async Task<string?> Observe(string observedId, CancellationToken token)
            {
                Assert.Equal(id, observedId);
                reads++;
                try
                {
                    if (lifecycle) return (await store.ReadRetentionAsync(tenant, observedId, token))?.Phase;
                    return (await store.ReadAsync(tenant, observedId, token))?.Status;
                }
                catch (KeyVaultAccessException ex) when (reads == 1 && ex.IsTransient)
                {
                    var error = Assert.IsType<SqliteException>(ex.InnerException);
                    Assert.Contains(error.SqliteErrorCode, new[] { 5, 6 });
                    writer.Commit();
                    throw;
                }
            }

            var observed = await ServerBusinessExecution.ReadForObservationAsync(id, Observe, ct);
            Assert.Equal(lifecycle ? OwnerRetention.Active : WorkflowRunStatus.Running, observed);
            Assert.Equal(2, reads);
            var retained = Assert.IsType<WorkflowRun>(await store.ReadAsync(tenant, id, ct));
            Assert.Equal(run.Revision, retained.Revision);
            Assert.Equal("step", Assert.Single(retained.Invocations).Key);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            root.Delete(true);
        }
    }

    [Fact]
    public async Task PropagatesPermanentReadFailuresAndHonorsCancellationDuringBackoff()
    {
        var ct = TestContext.Current.CancellationToken;
        var permanent = new KeyVaultAccessException("Invalid stored content.", new InvalidDataException());
        Assert.Same(permanent, await Assert.ThrowsAsync<KeyVaultAccessException>(() =>
            ServerBusinessExecution.ReadForObservationAsync("run", (_, _) => Task.FromException<string>(permanent), ct)));

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reads = 0;
        var transient = new KeyVaultAccessException("Locked.", new SqliteException("busy", 5), true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ServerBusinessExecution.ReadForObservationAsync("run", (_, _) =>
            {
                reads++;
                stopping.Cancel();
                return Task.FromException<string>(transient);
            }, stopping.Token));
        Assert.Equal(1, reads);
    }
}
