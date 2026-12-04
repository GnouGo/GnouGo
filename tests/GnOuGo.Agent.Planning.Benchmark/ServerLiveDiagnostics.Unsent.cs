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
    private sealed class ExpiredRequestEvidence(BenchmarkCampaign campaign, JsonObject report, long revision,
        string requestId, string planHash) : IPlanningExpiredRequestEvidence
    {
        public async Task VerifyAsync(PlanningSession state, CancellationToken ct)
        {
            RequireUndispatchedOwner(report, state, revision.ToString(System.Globalization.CultureInfo.InvariantCulture), requestId);
            VerifyScopedBaseline(state, planHash);
            if (state.Construction!.Checkpoints.LastOrDefault()?.PlanHash != planHash ||
                !await campaign.IsUnsentPlanningRequestAsync(state.Request, state.PendingCall!.Request, ct))
                throw new PlanningConflictException("The accepted checkpoint, observed session and independent unstarted transport must agree.");
            await VerifyPreviousExchangesAsync(campaign, state, requestId, ct);
        }
    }

    internal static async Task ResolveUnsentAsync(BenchmarkCampaign campaign, string workspace, string run,
        string requestId, long expectedRevision, string expectedEvidence, bool expired = false)
    {
        const string collection = "planning-evaluation-runs";
        const string proofKind = "admission-refused-after-campaign-preparation";
        var ct = CancellationToken.None;
        var leasePath = Path.Combine(workspace, ".GnOuGo", "data", "planning-evaluation", campaign.Id + ".lock");
        await using var lease = new FileStream(leasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var previous = await campaign.LoadAsync(collection, run, ct) ?? throw new PlanningConflictException("The retained run is unavailable.");
        var session = previous["session_id"]?.GetValue<string>() ?? throw new PlanningConflictException("Missing observed session.");
        var priorHash = PlanningGraphCompiler.Fingerprint(previous["session"]!.ToJsonString());
        if (expired)
        {
            var closed = await campaign.LoadAsync("planning-evaluation-closures", requestId, ct);
            if (closed?["reason"]?.ToString() == "expired_before_first_dispatch" &&
                previous["unsent_resolution"] is JsonObject recorded && JsonNode.DeepEquals(closed["resolution"], recorded) &&
                recorded["request_id"]?.ToString() == requestId && recorded["prior_revision"]?.GetValue<long>() == expectedRevision &&
                recorded["accepted_plan_hash"]?.ToString() == expectedEvidence)
            {
                Console.WriteLine(recorded.ToJsonString());
                return;
            }
        }
        else
        {
            var proof = await campaign.InspectPermanentRetentionAsync(collection, run, requestId, ct, proofKind, workspace);
            var evidence = proof["evidence"]!.AsObject();
            if (proof["evidence_hash"]?.ToString() != expectedEvidence || evidence["revision"]?.GetValue<long>() != expectedRevision ||
                evidence["dispatch_certainty"]?.ToString() != "not_started" || evidence["session_id"]?.ToString() != session)
                throw new PlanningConflictException("The exact campaign refusal, empty transport, or revision changed.");
            priorHash = evidence["server_session_hash"]!.ToString();
        }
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
            Path.Combine(Directory.GetCurrentDirectory(), "src", "GnOuGo.Agent.Server"), services =>
            {
                if (expired) services.AddSingleton<IPlanningExpiredRequestEvidence>(
                    new ExpiredRequestEvidence(campaign, previous, expectedRevision, requestId, expectedEvidence));
            });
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
                ["kind"] = expired ? PlanningSessionService.ResolveExpiredUnsentCommand : PlanningSessionService.ResolveUnsentCommand, ["expectedRevision"] = expectedRevision, ["requestId"] = requestId
            }, ct);
            if (!submitted.IsSuccessStatusCode)
                throw new PlanningConflictException("The Server refused the revision-bound disposition: " + await submitted.Content.ReadAsStringAsync(ct));
            var current = await app.Services.GetRequiredService<PlanningSessionService>().GetAsync(session, ct);
            if (current is null || expired && (PlanningConstruction.Hash(current.Plan) != expectedEvidence ||
                    current.RequestMeasurements?.SingleOrDefault(row => row.RequestId == requestId)?.Result != "expired_before_dispatch") ||
                current.Revision != expectedRevision + 1 || !ServerLiveReviewWait.CanOfferScopedRevision(current) ||
                !JsonNode.DeepEquals(previous["session"]?["plan"], JsonSerializer.SerializeToNode(current.Plan, PlanningJsonContext.Default.TaskPlan)) ||
                !JsonNode.DeepEquals(previous["session"]?["construction"], JsonSerializer.SerializeToNode(current.Construction, PlanningJsonContext.Default.PlanningConstructionState)))
                throw new PlanningConflictException("The resolved revision did not preserve the accepted construction.");
            var resolution = new JsonObject
            {
                ["request_id"] = requestId, ["prior_revision"] = expectedRevision, ["revision"] = current.Revision,
                ["proof_hash"] = expectedEvidence, ["prior_session_hash"] = priorHash,
                ["accepted_plan_hash"] = PlanningConstruction.Hash(current.Plan),
                ["released_eur"] = current.Usage!.ReleasedBeforeDispatch![requestId + ":attempt:1"].ReservedEstimatedCost,
                ["checkpoints"] = current.Construction!.Checkpoints.Count, ["physical_attempts"] = 0
            };
            if (expired)
            {
                var wire = await campaign.LoadAsync(BenchmarkHttpJournal.Collection, requestId, ct);
                var failure = await campaign.LoadAsync("planning-evaluation-failures", requestId, ct);
                var serverHttp = await campaign.Records.GetAsync(PlanningModelJournal.HttpCollection, current.Request.TenantId,
                    requestId, BenchmarkCampaign.Author, ct);
                if (wire is null || failure is null || serverHttp is null) throw new PlanningConflictException("Missing disposition evidence.");
                resolution.Remove("proof_hash");
                resolution["server_http_hash"] = PlanningGraphCompiler.Fingerprint(serverHttp.Value);
                resolution["expired_deadline_utc"] = JsonNode.Parse(serverHttp.Value)!["deadline_utc"]!.DeepClone();
                resolution["campaign_http_hash"] = PlanningGraphCompiler.Fingerprint(wire.ToJsonString());
                resolution["campaign_failure_hash"] = PlanningGraphCompiler.Fingerprint(failure.ToJsonString());
                resolution["issued_request_hash"] = current.RequestMeasurements!.Single(row => row.RequestId == requestId).RequestHash;
                var closure = new JsonObject { ["reason"] = "expired_before_first_dispatch", ["resolution"] = resolution.DeepClone() };
                var saved = await campaign.LoadAsync("planning-evaluation-closures", requestId, ct);
                if (saved is not null && !JsonNode.DeepEquals(saved, closure))
                    throw new PlanningConflictException("The request already has a different disposition.");
                if (saved is null) await campaign.SaveAsync("planning-evaluation-closures", requestId, closure, ct);
            }
            previous["result"]!["status"] = current.Status;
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
