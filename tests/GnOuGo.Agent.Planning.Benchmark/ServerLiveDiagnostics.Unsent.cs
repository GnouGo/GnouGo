using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Agent.Server.Hosting;
using GnOuGo.Agent.Server.Planning;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Planning;
using GnOuGo.KeyVault.Core;
using Microsoft.Extensions.DependencyInjection;

internal static partial class ServerLiveDiagnostics
{
    internal static async Task ResolveUnsentAsync(BenchmarkCampaign campaign, string workspace, string run,
        string requestId, long expectedRevision, string expectedEvidence)
    {
        const string collection = "planning-evaluation-runs";
        const string proofKind = "admission-refused-after-campaign-preparation";
        var ct = CancellationToken.None;
        var leasePath = Path.Combine(workspace, ".GnOuGo", "data", "planning-evaluation", campaign.Id + ".lock");
        await using var lease = new FileStream(leasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var previous = await campaign.LoadAsync(collection, run, ct) ?? throw new PlanningConflictException("The retained run is unavailable.");
        var proof = await campaign.InspectPermanentRetentionAsync(collection, run, requestId, ct, proofKind, workspace);
        var evidence = proof["evidence"]!.AsObject();
        if (proof["evidence_hash"]?.ToString() != expectedEvidence || evidence["revision"]?.GetValue<long>() != expectedRevision ||
            evidence["dispatch_certainty"]?.ToString() != "not_started")
            throw new PlanningConflictException("The exact campaign refusal, empty transport, or revision changed.");
        var session = evidence["session_id"]!.ToString();
        await campaign.RequireRunNotRetainedAsync(session, ct);
        var stateRoot = Path.Combine(workspace, ".GnOuGo", "data", "live-server", run);
        var args = new[]
        {
            "--DevMode:Enabled=true", "--TypedWorkflowPlanning:BackgroundProcessingEnabled=false",
            "--TypedWorkflowPlanning:DiagnosticEnabled=true", "--TypedWorkflowPlanning:OpenLocalOperatorBrowser=false",
            "--OtlpCollector:Enabled=false", "--OpenTelemetry:TenantId=benchmark",
            "--Logging:LogLevel:Default=Warning",
            "--KeyVault:DatabasePath=" + KeyVaultBenchmarkModel.WorkspaceDatabasePath(workspace, null, KeyVaultDatabasePathResolver.DefaultRelativePath),
            "--Agent:DatabasePath=" + Path.Combine(stateRoot, "agents.db"),
            "--Database:Path=" + Path.Combine(stateRoot, "telemetry.db"),
            "--TypedWorkflowPlanning:DatabasePath=" + Path.Combine(stateRoot, "planning.db"),
            "--DocsIngestorMcp:DatabasePath=" + Path.Combine(stateRoot, "docs.db"),
            "--DocsIngestorMcp:VectorDatabasePath=" + Path.Combine(stateRoot, "vectors.sqlite"),
            "--DocsIngestorMcp:OriginalsDirectory=" + Path.Combine(stateRoot, "originals")
        };
        await using var app = GnOuGoAgentWebHost.BuildForRunIndex(args, "http://127.0.0.1:0",
            Path.Combine(Directory.GetCurrentDirectory(), "src", "GnOuGo.Agent.Server"), _ => { });
        await app.StartAsync(ct);
        try
        {
            var address = new Uri(GnOuGoAgentWebHost.ResolvePublishedEndpoints(app).AppBaseAddress!);
            using var client = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() }) { BaseAddress = address };
            var launch = app.Services.GetRequiredService<LocalOperatorBootstrap>().CreateLaunchAddress(address);
            using var auth = await client.PostAsync("/local-operator/session", new StringContent(launch.Fragment[1..]), ct);
            auth.EnsureSuccessStatusCode();
            var csrf = await client.GetFromJsonAsync<JsonObject>("/api/planning/antiforgery", ct);
            client.DefaultRequestHeaders.Add(csrf!["headerName"]!.ToString(), csrf["requestToken"]!.ToString());
            using var submitted = await client.PostAsJsonAsync("/api/planning/" + session + "/commands", new JsonObject
            {
                ["kind"] = PlanningSessionService.ResolveUnsentCommand, ["expectedRevision"] = expectedRevision, ["requestId"] = requestId
            }, ct);
            if (!submitted.IsSuccessStatusCode)
                throw new PlanningConflictException("The Server refused the revision-bound disposition: " + await submitted.Content.ReadAsStringAsync(ct));
            var current = await app.Services.GetRequiredService<PlanningSessionService>().GetAsync(session, ct);
            if (current is null || current.Revision != expectedRevision + 1 || !ServerLiveReviewWait.CanOfferScopedRevision(current) ||
                !JsonNode.DeepEquals(previous["session"]?["plan"], JsonSerializer.SerializeToNode(current.Plan, PlanningJsonContext.Default.TaskPlan)) ||
                !JsonNode.DeepEquals(previous["session"]?["construction"], JsonSerializer.SerializeToNode(current.Construction, PlanningJsonContext.Default.PlanningConstructionState)))
                throw new PlanningConflictException("The resolved revision did not preserve the accepted construction.");
            var resolution = new JsonObject
            {
                ["request_id"] = requestId, ["prior_revision"] = expectedRevision, ["revision"] = current.Revision,
                ["proof_hash"] = expectedEvidence, ["prior_session_hash"] = evidence["server_session_hash"]!.DeepClone(),
                ["accepted_plan_hash"] = PlanningConstruction.Hash(current.Plan),
                ["released_eur"] = current.Usage!.ReleasedBeforeDispatch![requestId + ":attempt:1"].ReservedEstimatedCost,
                ["checkpoints"] = current.Construction!.Checkpoints.Count, ["physical_attempts"] = 0
            };
            previous["session"] = JsonSerializer.SerializeToNode(current, PlanningJsonContext.Default.PlanningSession);
            if (previous["unsent_resolution"] is { } priorResolution)
                (previous["unsent_resolution_history"] ??= new JsonArray()).AsArray().Add(priorResolution.DeepClone());
            previous["unsent_resolution"] = resolution;
            await campaign.SaveAsync(collection, run, previous, ct);
            Console.WriteLine(resolution.ToJsonString());
        }
        finally { await app.StopAsync(ct); }
    }
}
