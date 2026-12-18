using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Agent.Server.Planning;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Planning;
using GnOuGo.KeyVault.Core.Services;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.AI.Core;
using GnOuGo.Flow.Integrations;

namespace GnOuGo.Agent.Server.Tests;

public sealed partial class BenchmarkPermanentRetentionTests
{
    private const string InterruptedServerRun = "interrupted-server-run";

    [Fact]
    public void TerminalStallRequiresTheExactIssuedRepairFindingAndOneFinalTransportDiagnosis()
    {
        var finding = new PlanningDiagnostic("CONSTRUCTION_STEP_INVALID", "/tasks/next", "Bind an export.");
        var failure = new PlanningDiagnostic("MODEL_OUTPUT_STALLED", "/", new StructuredOutputStalledException().Message);
        var prompt = new JsonObject { ["diagnostics"] = PlanningJsonTransport.Diagnostics([finding]) };
        var state = new PlanningSession
        {
            Phase = PlanningPhase.Replanning, Diagnostics = [finding, failure],
            PendingCall = new() { Id = RequestId, Purpose = "replan", Request = new() { ClientRequestId = RequestId, Prompt = "Repair\n" + prompt.ToJsonString() } }
        };
        Assert.True(BenchmarkCampaign.MatchesTerminalStall(state));
        foreach (var other in new[]
        {
            finding with { Message = "Different" }, finding with { Location = "/tasks/other" },
            finding with { Code = "MODEL_REQUEST_REJECTED" }, finding with { Required = false },
            finding with { BudgetFailure = new("request", null, null, null, null, null, null) }
        })
        {
            state.Diagnostics = [other, failure];
            Assert.False(BenchmarkCampaign.MatchesTerminalStall(state));
        }
        state.Diagnostics = [failure, finding];
        Assert.False(BenchmarkCampaign.MatchesTerminalStall(state));
        state.Diagnostics = [finding, finding, failure];
        Assert.False(BenchmarkCampaign.MatchesTerminalStall(state));
        state.Diagnostics = [finding, failure];
        state.PendingCall.Purpose = "construction_draft";
        Assert.False(BenchmarkCampaign.MatchesTerminalStall(state));
    }

    [Fact]
    public async Task CampaignOriginalCensusCountsOrphansMissingReceiptsAndExactSchemaFailures()
    {
        var records = new Records();
        var campaign = new BenchmarkCampaign(records, "original-census");
        foreach (var id in new[] { "valid", "missing", "invalid" })
        {
            var request = new LLMRequest { ClientRequestId = id, StructuredOutputSchema = new JsonObject { ["type"] = "object",
                ["properties"] = new JsonObject { ["answer"] = new JsonObject { ["type"] = "string" } },
                ["required"] = new JsonArray("answer"), ["additionalProperties"] = false } };
            await campaign.SaveAsync("planning-evaluation-requests", id,
                JsonSerializer.SerializeToNode(request, PlanningJsonContext.Default.LLMRequest)!.AsObject(), Ct);
        }
        foreach (var id in new[] { "valid", "invalid", "orphan" })
            await campaign.SaveAsync("planning-evaluation-receipts", id, new JsonObject
                { ["json"] = id == "invalid" ? new JsonObject() : new JsonObject { ["answer"] = "recorded" } }, Ct);
        var before = records.Snapshot();
        var report = await HistoricalDecisionReplay.ReadCampaignReceiptsAsync(campaign, Ct);
        Assert.Equal(3, report["logicalRequests"]!.GetValue<int>());
        Assert.Equal(1, report["receiptsWithoutRequest"]!.GetValue<int>());
        foreach (var code in new[] { "valid_paired_response", "missing_receipt", "original_response_schema" })
            Assert.Equal(1, report["counts"]![code]!.GetValue<int>());
        Assert.Equal(before, records.Snapshot());
    }

    [Theory]
    [InlineData("covered")]
    [InlineData("underfunded")]
    [InlineData("different_wire")]
    [InlineData("received_body")]
    [InlineData("diagnostic_underfunded")]
    [InlineData("diagnostic_different_wire")]
    [InlineData("diagnostic_received_body")]
    [InlineData("diagnostic_partial")]
    [InlineData("diagnostic_partial_wrong_marker")]
    [InlineData("diagnostic_partial_different_wire")]
    [InlineData("diagnostic_partial_completion_id")]
    [InlineData("diagnostic_partial_received_body")]
    public async Task InterruptedTransportRequiresMatchingPhysicalEvidenceAndFullFunding(string variant)
    {
        var workspace = Path.Combine(Path.GetTempPath(), "GnOuGo.ServerRetention", Guid.NewGuid().ToString("N"));
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync(Path.Combine(workspace, ".GnOuGo/data/live-server", InterruptedServerRun));
        var diagnostic = variant.StartsWith("diagnostic_", StringComparison.Ordinal);
        var partial = variant.StartsWith("diagnostic_partial", StringComparison.Ordinal);
        var campaign = await SeedInterruptedServerAsync(fixture, diagnostic);
        if (diagnostic) await MarkUnjournaledServerCancelledAsync(campaign, fixture);
        var journal = (await campaign.LoadAsync(BenchmarkHttpJournal.Collection, RequestId, Ct))!;
        var httpReservation = partial || variant.EndsWith("underfunded", StringComparison.Ordinal) ? .90m : 1m;
        journal["cost_ceiling_eur"] = httpReservation;
        var wire = journal["transport"]!;
        wire["Fingerprint"] = new string('a', 64);
        var attempt = new JsonObject { ["Id"] = RequestId + ":1", ["StartedAtUtc"] = DateTimeOffset.UtcNow.AddSeconds(-1),
            ["CompletedAtUtc"] = DateTimeOffset.UtcNow, ["Failure"] = "cancelled", ["FailurePhase"] = "response_headers",
            ["RetryDecision"] = "cancelled; no retry", ["ResponseBodyComplete"] = false, ["Body"] = variant.EndsWith("received_body", StringComparison.Ordinal) ? "{}" : null };
        wire["Attempts"] = new JsonArray(attempt);
        if (partial)
        {
            wire["Transport"] = new JsonObject { ["IsStreaming"] = true, ["EffectiveMode"] = "Streaming", ["Protocol"] = LLMTransportResolver.ChatCompletions };
            attempt["FailurePhase"] = "response_body";
            attempt["CancellationSource"] = "caller";
            attempt["ObservedStatus"] = 200;
            attempt["ContentType"] = "text/event-stream";
            attempt["PartialBodyBase64"] = "YQ==";
            if (variant == "diagnostic_partial_completion_id") attempt["ProviderResponseId"] = "completion-as-recovery-evidence";
            var stopped = (await fixture.Store.LoadAsync("benchmark", Session, Ct))!;
            var marker = new JsonObject { ["revision"] = stopped.Revision - 1,
                ["requestId"] = variant == "diagnostic_partial_wrong_marker" ? "another-request" : RequestId };
            await fixture.Records.UpsertAsync(PlanningSessionService.Cancellations, "benchmark", Session, marker.ToJsonString(), "test", Ct);
        }
        await campaign.SaveAsync(BenchmarkHttpJournal.Collection, RequestId, journal, Ct);
        var raw = await fixture.Records.GetAsync("agent-planning-model-http-v11", "benchmark", RequestId, "test", Ct);
        var server = JsonNode.Parse(raw!.Value)!;
        server["transport"] = wire.DeepClone();
        if (variant.EndsWith("different_wire", StringComparison.Ordinal)) server["transport"]!["Fingerprint"] = new string('b', 64);
        await fixture.Records.UpsertAsync("agent-planning-model-http-v11", "benchmark", RequestId, server.ToJsonString(), "test", Ct);
        var retention = diagnostic ? BenchmarkCampaign.CancelledPlanningRetention : Interrupted;
        Task<JsonObject> Inspect() => campaign.InspectPermanentRetentionAsync("planning-evaluation-runs", InterruptedServerRun, RequestId, Ct, retention, workspace);
        if (variant is not ("covered" or "diagnostic_underfunded" or "diagnostic_partial"))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(Inspect);
            return;
        }
        var preview = await Inspect();
        if (partial) Assert.Equal(64, preview["evidence"]!["operator_cancellation_hash"]!.ToString().Length);
        if (diagnostic)
        {
            var failure = await Assert.ThrowsAsync<GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException>(() => campaign.RetainedApplicationReservationsAsync(Ct));
            Assert.Equal("unretained_diagnostic_application_hold", failure.Details?["reason"]?.ToString());
            Assert.Equal(PlanningGraphCompiler.Fingerprint(RequestId), failure.Details?["unresolvedHold"]?["requestFingerprint"]?.ToString());
            Assert.False(failure.Details!["unresolvedHold"]!["verifiedUsage"]!.GetValue<bool>());
        }
        await campaign.ApplyPermanentRetentionAsync("planning-evaluation-runs", InterruptedServerRun, RequestId,
            preview["evidence_hash"]!.ToString(), Operator, Authorization, Ct, retention, workspace);
        Assert.Equal(httpReservation, preview["evidence"]!["exact_http_reservation_eur"]!.GetValue<decimal>());
        var cold = new BenchmarkCampaign(fixture.Records, "retention");
        Assert.Equal(diagnostic ? .05m : 0m, await cold.RetainedApplicationReservationsAsync(Ct));
        Assert.Equal(httpReservation, (await BenchmarkHttpJournal.AccountingAsync(cold, ct: Ct))["reserved_cost_eur"]!.GetValue<decimal>());
        if (variant == "covered")
        {
            Assert.Equal(0m, await cold.RetainedApplicationReservationsAsync(Ct));
            journal["extra"] = "changed publication with the same reserved amount";
            await cold.SaveAsync(BenchmarkHttpJournal.Collection, RequestId, journal, Ct);
            var failure = await Assert.ThrowsAsync<GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException>(
                () => cold.RetainedApplicationReservationsAsync(Ct));
            Assert.Equal("retained_application_hold_evidence_changed", failure.Details?["reason"]?.ToString());
        }
        if (partial)
        {
            await fixture.Records.UpsertAsync(PlanningSessionService.Cancellations, "benchmark", Session,
                new JsonObject { ["revision"] = 1, ["requestId"] = "different-request" }.ToJsonString(), "test", Ct);
            await Assert.ThrowsAsync<GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException>(() => cold.RetainedApplicationReservationsAsync(Ct));
        }
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("timer_fired_four_ms_early")]
    [InlineData("deadline_not_observed")]
    [InlineData("completed_before_start")]
    [InlineData("premature_completion")]
    [InlineData("caller_cancelled")]
    [InlineData("different_attempt")]
    [InlineData("received_usage")]
    [InlineData("different_wire")]
    public async Task DiagnosticNativeTimeoutRetainsOnlyTheUncoveredPartOfTheSamePhysicalAttempt(string variant)
    {
        var workspace = Path.Combine(Path.GetTempPath(), "GnOuGo.ServerRetention", Guid.NewGuid().ToString("N"));
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync(Path.Combine(workspace, ".GnOuGo/data/live-server", InterruptedServerRun));
        var campaign = await SeedInterruptedServerAsync(fixture, diagnostic: true);
        var state = (await fixture.Store.LoadAsync("benchmark", Session, Ct))!;
        state.Status = PlanningStatus.Stopped;
        state.Diagnostics.Add(new("MODEL_DISPATCH_UNVERIFIABLE", "/", "The provider stream ended without a completion."));
        state.Revision++;
        Assert.True(await fixture.Store.TrySaveAsync(state, state.Revision - 1, Ct));
        var run = (await campaign.LoadAsync("planning-evaluation-runs", InterruptedServerRun, Ct))!;
        run["session"] = JsonSerializer.SerializeToNode(state, PlanningJsonContext.Default.PlanningSession);
        run["result"]!["status"] = PlanningStatus.Stopped;
        await campaign.SaveAsync("planning-evaluation-runs", InterruptedServerRun, run, Ct);

        var id = RequestId + ":1";
        var providerHash = new string('b', 64);
        var finished = variant == "deadline_not_observed" ? state.UpdatedAtUtc : state.UpdatedAtUtc.AddSeconds(-1);
        var deadline = variant switch
        {
            "timer_fired_four_ms_early" or "deadline_not_observed" or "completed_before_start" => finished.AddMilliseconds(4),
            "premature_completion" => finished.AddSeconds(1),
            _ => finished
        };
        var started = variant == "completed_before_start" ? finished.AddMilliseconds(2) : finished.AddMinutes(-4.5);
        var wire = new JsonObject { ["Fingerprint"] = new string('a', 64),
            ["Transport"] = new JsonObject { ["IsStreaming"] = true, ["EffectiveMode"] = "Streaming", ["Protocol"] = LLMTransportResolver.ChatCompletions },
            ["Attempts"] = new JsonArray(new JsonObject { ["Id"] = id, ["StartedAtUtc"] = started,
                ["DeadlineAtUtc"] = deadline, ["CompletedAtUtc"] = finished, ["Failure"] = "timeout", ["FailurePhase"] = "response_body",
                ["CancellationSource"] = variant == "caller_cancelled" ? "caller" : "attempt_deadline", ["ProviderRequestIdHash"] = providerHash, ["ObservedStatus"] = 200,
                ["ContentType"] = "text/event-stream", ["ResponseBodyComplete"] = false, ["PartialBodyBase64"] = "YQ==",
                ["UsageKnown"] = variant == "received_usage" ? true : null,
                ["RetryDecision"] = "blocked; incomplete native stream; exact receipt recovery required" }) };
        var journal = (await campaign.LoadAsync(BenchmarkHttpJournal.Collection, RequestId, Ct))!;
        journal["cost_ceiling_eur"] = .90m;
        journal["transport"] = wire;
        await campaign.SaveAsync(BenchmarkHttpJournal.Collection, RequestId, journal, Ct);
        var server = JsonNode.Parse((await fixture.Records.GetAsync("agent-planning-model-http-v11", "benchmark", RequestId, "test", Ct))!.Value)!;
        server["transport"] = wire.DeepClone();
        if (variant == "different_wire") server["transport"]!["Fingerprint"] = new string('c', 64);
        await fixture.Records.UpsertAsync("agent-planning-model-http-v11", "benchmark", RequestId, server.ToJsonString(), "test", Ct);
        await campaign.SaveAsync("planning-evaluation-failures", RequestId, new() { ["stage"] = "dispatch", ["exception_type"] = "LLMClientException",
            ["kind"] = "Timeout", ["retryable"] = true, ["attempt_count"] = 1, ["retry_exhausted"] = false, ["failure_phase"] = "response_body",
            ["physical_request_id"] = variant == "different_attempt" ? RequestId + ":2" : id, ["provider_request_id_sha256"] = providerHash }, Ct);
        const string retention = BenchmarkCampaign.ExhaustedPlanningRetriesRetention;
        Task<JsonObject> Inspect() => campaign.InspectPermanentRetentionAsync("planning-evaluation-runs", InterruptedServerRun, RequestId, Ct, retention, workspace);
        if (variant is not ("exact" or "timer_fired_four_ms_early"))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(Inspect);
            return;
        }
        var preview = await Inspect();
        Assert.Equal(.05m, preview["evidence"]!["uncovered_application_reservation_eur"]!.GetValue<decimal>());
        var prior = await BenchmarkHttpJournal.AccountingAsync(campaign, ct: Ct);
        await campaign.ApplyPermanentRetentionAsync("planning-evaluation-runs", InterruptedServerRun, RequestId,
            preview["evidence_hash"]!.ToString(), Operator, Authorization, Ct, retention, workspace);
        var cold = new BenchmarkCampaign(fixture.Records, "retention");
        Assert.Equal(.05m, await cold.RetainedApplicationReservationsAsync(Ct));
        Assert.True(JsonNode.DeepEquals(prior, await BenchmarkHttpJournal.AccountingAsync(cold, ct: Ct)));
    }

    [Fact]
    public async Task FreshServerPlanChecksExternalReservationsBeforeCreatingSessionState()
    {
        var campaign = new BenchmarkCampaign(new Records(), "early-admission");
        using var model = new KeyVaultBenchmarkModel(campaign, new LLMOptions());
        var workspace = Path.Combine(Path.GetTempPath(), "GnOuGo.Preflight", Guid.NewGuid().ToString("N"));
        try
        {
            var failure = await Assert.ThrowsAsync<GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException>(() => ServerLiveDiagnostics.RunAsync(
                ["--schema-portability", "server-live-plan", "--run", "fresh", "--financial-forecast-mode", "experimental_warning",
                    "--retained-external-reservations-eur", "1", "--server-phase-policy", Path.Combine(workspace, "unused.json")],
                campaign, model, workspace));
            Assert.Equal("external_financial_history_incomplete", failure.Details?["reason"]?.ToString());
            Assert.False(Directory.Exists(workspace));
            Assert.Empty(await campaign.OwnedRecordsAsync("planning-evaluation-session-policy", Ct));
        }
        finally { if (Directory.Exists(workspace)) Directory.Delete(workspace, true); }
    }

    [Theory]
    [InlineData("matched")]
    [InlineData("different_provider_request")]
    [InlineData("physical_tools")]
    [InlineData("rate_limit")]
    [InlineData("usage")]
    [InlineData("retrievable")]
    [InlineData("different_wire")]
    public async Task BillingRejectionRequiresOwnedErrorOnlyEvidenceAndPreservesLiability(string variant)
    {
        const string collection = "planning-evaluation-runs";
        const string kind = BenchmarkCampaign.ProviderBillingRetention;
        var workspace = Path.Combine(Path.GetTempPath(), "GnOuGo.ServerRetention", Guid.NewGuid().ToString("N"));
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync(Path.Combine(workspace, ".GnOuGo/data/live-server", InterruptedServerRun));
        var campaign = await SeedInterruptedServerAsync(fixture, diagnostic: true);
        var state = (await fixture.Store.LoadAsync("benchmark", Session, Ct))!;
        state.Status = PlanningStatus.Stopped;
        state.Diagnostics.Add(new("MODEL_REQUEST_REJECTED", "/", "Provider refused the request."));
        state.Revision++;
        Assert.True(await fixture.Store.TrySaveAsync(state, state.Revision - 1, Ct));
        var run = (await campaign.LoadAsync(collection, InterruptedServerRun, Ct))!;
        run["session"] = JsonSerializer.SerializeToNode(state, PlanningJsonContext.Default.PlanningSession);
        run["result"]!["status"] = PlanningStatus.Stopped;
        await campaign.SaveAsync(collection, InterruptedServerRun, run, Ct);

        var code = variant == "rate_limit" ? "rate_limit_exceeded" : "credit_balance_exhausted";
        var body = new JsonObject { ["error"] = new JsonObject { ["code"] = code, ["message"] = "Refused" } };
        if (variant == "usage") body["usage"] = new JsonObject { ["total_tokens"] = 1 };
        var attemptId = RequestId + ":1";
        var providerHash = new string('b', 64);
        var attempt = new JsonObject { ["Id"] = attemptId, ["StartedAtUtc"] = state.UpdatedAtUtc,
            ["SendInvokedAtUtc"] = state.UpdatedAtUtc, ["CompletedAtUtc"] = state.UpdatedAtUtc, ["Status"] = 429,
            ["ObservedStatus"] = 429, ["FailurePhase"] = "provider_rejection", ["ResponseBodyComplete"] = true,
            ["RetryDecision"] = "blocked; nonretryable outcome", ["Body"] = body.ToJsonString(), ["ProviderRequestIdHash"] = providerHash };
        if (variant == "retrievable") attempt["ProviderResponseId"] = "recoverable";
        const string endpoint = "https://example.test/chat/completions";
        var request = new JsonObject { ["model"] = state.PendingCall!.Request.Model, ["messages"] = new JsonArray() };
        if (variant == "physical_tools") request["tools"] = new JsonArray(new JsonObject());
        var payload = request.ToJsonString();
        var wire = new JsonObject { ["RequestMethod"] = "POST", ["Endpoint"] = endpoint, ["RequestBody"] = payload,
            ["Fingerprint"] = PlanningGraphCompiler.Fingerprint("POST\n" + endpoint + "\n" + payload), ["Attempts"] = new JsonArray(attempt) };
        var journal = (await campaign.LoadAsync(BenchmarkHttpJournal.Collection, RequestId, Ct))!;
        journal["cost_ceiling_eur"] = .9m;
        journal["transport"] = wire.DeepClone();
        await campaign.SaveAsync(BenchmarkHttpJournal.Collection, RequestId, journal, Ct);
        var server = JsonNode.Parse((await fixture.Records.GetAsync("agent-planning-model-http-v11", "benchmark", RequestId, "test", Ct))!.Value)!;
        if (variant == "different_wire") attempt["Id"] = "other";
        server["transport"] = wire;
        await fixture.Records.UpsertAsync("agent-planning-model-http-v11", "benchmark", RequestId, server.ToJsonString(), "test", Ct);
        await campaign.SaveAsync("planning-evaluation-failures", RequestId, new() { ["stage"] = "dispatch", ["kind"] = "QuotaOrBilling",
            ["status_code"] = 429, ["safe_provider_code"] = code, ["retryable"] = false, ["attempt_count"] = 1,
            ["retry_exhausted"] = false, ["failure_phase"] = "provider_rejection", ["physical_request_id"] = attemptId,
            ["provider_request_id_sha256"] = variant == "different_provider_request" ? new string('c', 64) : providerHash }, Ct);

        Task<JsonObject> Preview() => campaign.InspectPermanentRetentionAsync(collection, InterruptedServerRun, RequestId, Ct, kind, workspace);
        if (variant != "matched")
        {
            await Assert.ThrowsAsync<InvalidOperationException>(Preview);
            return;
        }
        var preview = await Preview();
        Assert.True(await campaign.HasUncertainRequestAsync(Ct));
        Assert.Equal("started", preview["evidence"]!["dispatch_certainty"]!.ToString());
        var accounting = await BenchmarkHttpJournal.AccountingAsync(campaign, ct: Ct);
        Assert.Equal(.9m, accounting["reserved_cost_eur"]!.GetValue<decimal>());
        await campaign.ApplyPermanentRetentionAsync(collection, InterruptedServerRun, RequestId, preview["evidence_hash"]!.ToString(),
            Operator, Authorization, Ct, kind, workspace);
        var cold = new BenchmarkCampaign(fixture.Records, "retention");
        Assert.False(await cold.HasUncertainRequestAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => cold.RequireRunNotRetainedAsync(Session, Ct));
        Assert.Equal(.05m, await cold.RetainedApplicationReservationsAsync(Ct));
        Assert.True(JsonNode.DeepEquals(accounting, await BenchmarkHttpJournal.AccountingAsync(cold, ct: Ct)));
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("financial_refusal")]
    [InlineData("server_deadline_in_future")]
    [InlineData("attempt_deadline_in_future")]
    [InlineData("body")]
    [InlineData("provider_id")]
    [InlineData("retrieved_receipt")]
    [InlineData("foreign_attempt")]
    [InlineData("physical_tools")]
    [InlineData("different_wire")]
    public async Task ExpiredServerDeadlinePreservesTheUnconfirmedAttempt(string variant)
    {
        const string collection = "planning-evaluation-runs";
        const string kind = BenchmarkCampaign.ExpiredPlanningAttemptRetention;
        var workspace = Path.Combine(Path.GetTempPath(), "GnOuGo.ServerRetention", Guid.NewGuid().ToString("N"));
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync(Path.Combine(workspace, ".GnOuGo/data/live-server", InterruptedServerRun));
        var campaign = await SeedInterruptedServerAsync(fixture, diagnostic: true);
        var state = (await fixture.Store.LoadAsync("benchmark", Session, Ct))!;
        state.Status = PlanningStatus.Stopped;
        state.Diagnostics.Add(new(ErrorCodes.LlmBudgetExceeded, "/", variant == "financial_refusal"
            ? "The captured planning allowance cannot admit this HTTP attempt." : "The captured planning deadline is exhausted."));
        state.Revision++;
        Assert.True(await fixture.Store.TrySaveAsync(state, state.Revision - 1, Ct));
        var run = (await campaign.LoadAsync(collection, InterruptedServerRun, Ct))!;
        run["session"] = JsonSerializer.SerializeToNode(state, PlanningJsonContext.Default.PlanningSession);
        run["result"]!["status"] = PlanningStatus.Stopped;
        await campaign.SaveAsync(collection, InterruptedServerRun, run, Ct);

        var stopped = state.UpdatedAtUtc;
        var server = JsonNode.Parse((await fixture.Records.GetAsync("agent-planning-model-http-v11", "benchmark", RequestId, "test", Ct))!.Value)!;
        server["deadline_utc"] = stopped.AddMinutes(variant == "server_deadline_in_future" ? 1 : -1);
        await fixture.Records.UpsertAsync("agent-planning-model-http-v11", "benchmark", RequestId, server.ToJsonString(), "test", Ct);
        const string endpoint = "https://example.test/chat/completions";
        var payload = new JsonObject { ["model"] = state.PendingCall!.Request.Model, ["messages"] = new JsonArray() };
        if (variant == "physical_tools") payload["tools"] = new JsonArray(new JsonObject());
        var body = payload.ToJsonString();
        var attempt = new JsonObject { ["Id"] = variant == "foreign_attempt" ? "another:1" : RequestId + ":1",
            ["StartedAtUtc"] = stopped.AddHours(-7), ["DeadlineAtUtc"] = variant == "attempt_deadline_in_future" ? stopped.AddMinutes(1) : stopped.AddHours(-7).AddMinutes(10) };
        if (variant == "body") attempt["PartialBodyBase64"] = "YQ==";
        if (variant == "provider_id") attempt["ProviderResponseId"] = "recoverable";
        var journal = (await campaign.LoadAsync(BenchmarkHttpJournal.Collection, RequestId, Ct))!;
        journal["cost_ceiling_eur"] = .9m;
        journal["transport"] = new JsonObject { ["Fingerprint"] = PlanningGraphCompiler.Fingerprint("POST\n" + endpoint + "\n" + body),
            ["RequestMethod"] = "POST", ["Endpoint"] = endpoint, ["RequestBody"] = variant == "different_wire" ? "{}" : body,
            ["Attempts"] = new JsonArray(attempt) };
        await campaign.SaveAsync(BenchmarkHttpJournal.Collection, RequestId, journal, Ct);
        await campaign.SaveAsync("planning-evaluation-failures", RequestId, new() { ["stage"] = "dispatch", ["exception_type"] = "WorkflowRuntimeException" }, Ct);
        if (variant == "retrieved_receipt") await campaign.SaveAsync("planning-evaluation-retrieved-chat", RequestId, new(), Ct);

        Task<JsonObject> Inspect() => campaign.InspectPermanentRetentionAsync(collection, InterruptedServerRun, RequestId, Ct, kind, workspace);
        if (variant != "expired")
        {
            await Assert.ThrowsAsync<InvalidOperationException>(Inspect);
            return;
        }
        var prior = await BenchmarkHttpJournal.AccountingAsync(campaign, ct: Ct);
        var preview = await Inspect();
        Assert.Equal("unknown", preview["evidence"]!["dispatch_certainty"]!.ToString());
        var closure = await campaign.ApplyPermanentRetentionAsync(collection, InterruptedServerRun, RequestId,
            preview["evidence_hash"]!.ToString(), Operator, Authorization, Ct, kind, workspace);
        Assert.True(closure["request_replay_forbidden"]!.GetValue<bool>());
        Assert.True(closure["run_continuation_forbidden"]!.GetValue<bool>());
        var cold = new BenchmarkCampaign(fixture.Records, "retention");
        Assert.Equal(.05m, await cold.RetainedApplicationReservationsAsync(Ct));
        Assert.True(JsonNode.DeepEquals(prior, await BenchmarkHttpJournal.AccountingAsync(cold, ct: Ct)));
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("started")]
    [InlineData("wrong_request")]
    [InlineData("wrong_exposure")]
    [InlineData("receipt")]
    [InlineData("changed_after_retention")]
    [InlineData("supplement")]
    [InlineData("supplement_wrong_exposure")]
    [InlineData("supplement_wrong_allowance")]
    public async Task PreparedCampaignRefusalRetainsTheFullServerHoldAtTheHistoricalCeiling(string variant)
    {
        var workspace = Path.Combine(Path.GetTempPath(), "GnOuGo.ServerRetention", Guid.NewGuid().ToString("N"));
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync(Path.Combine(workspace, ".GnOuGo/data/live-server", InterruptedServerRun));
        var campaign = await SeedInterruptedServerAsync(fixture, diagnostic: true);
        const string collection = "planning-evaluation-runs";
        const string failures = "planning-evaluation-failures";
        const string kind = BenchmarkCampaign.RefusedAfterCampaignPreparationRetention;
        var priorCeiling = await campaign.CostCeilingAsync(Ct);
        await campaign.ExtendBudgetAsync(priorCeiling, 130m, "original-ceiling", Ct);
        var state = (await fixture.Store.LoadAsync("benchmark", Session, Ct))!;
        var funding = state.Request.Options[PlanningApplicationBudget.OptionName]!["diagnosticFunding"]!.AsObject();
        var supplement = variant.StartsWith("supplement", StringComparison.Ordinal);
        var allowance = supplement ? 130m - priorCeiling : 130m;
        funding["executionReserveEur"] = allowance - .5m;
        state.Status = PlanningStatus.Stopped;
        state.Diagnostics.Add(new("LLM_BUDGET_EXCEEDED", "/", "The captured planning allowance cannot admit this HTTP attempt.")
        {
            BudgetFailure = new(null, null, null, variant == "supplement_wrong_allowance" ? 30m : allowance,
                allowance + (variant is "wrong_exposure" or "supplement_wrong_exposure" ? 1m : .75m), null, "not_started")
        });
        state.Revision++;
        Assert.True(await fixture.Store.TrySaveAsync(state, state.Revision - 1, Ct));
        var run = (await campaign.LoadAsync(collection, InterruptedServerRun, Ct))!;
        run["session"] = JsonSerializer.SerializeToNode(state, PlanningJsonContext.Default.PlanningSession);
        run["result"]!["status"] = PlanningStatus.Stopped;
        await campaign.SaveAsync(collection, InterruptedServerRun, run, Ct);
        var policy = (await campaign.LoadAsync("planning-evaluation-session-policy", Session, Ct))!;
        policy["diagnostic_funding"] = funding.DeepClone();
        await campaign.SaveAsync("planning-evaluation-session-policy", Session, policy, Ct);

        var journal = (await campaign.LoadAsync(BenchmarkHttpJournal.Collection, RequestId, Ct))!;
        journal["cost_ceiling_eur"] = 1m;
        var effective = journal["effective_transport_policy"]!.AsObject();
        effective["retained_external_reservations_eur"] = .25m;
        effective["execution_verification_reserve_eur"] = allowance - .5m;
        journal["effective_transport_policy_hash"] = PlanningGraphCompiler.Fingerprint(effective.ToJsonString());
        if (variant == "started") journal["transport"]!["RequestBody"] = "{}";
        foreach (var owner in new[] { "planning-evaluation-requests", failures, BenchmarkHttpJournal.Collection })
            Assert.True(await fixture.Records.DeleteAsync(owner, "benchmark", "retention:" + RequestId, "test", Ct));
        await campaign.SaveAsync(BenchmarkHttpJournal.Collection, RequestId, journal, Ct);
        await campaign.SaveAsync(failures, RequestId, new()
        {
            ["stage"] = "preflight", ["exception_type"] = "WorkflowRuntimeException",
            ["reason"] = supplement ? "supplement_spending_limit" : "execution_verification_reserve",
            ["dispatch_status"] = "not_started", ["request_hash"] = variant == "wrong_request" ? new string('a', 64) :
                PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(state.PendingCall!.Request, PlanningJsonContext.Default.LLMRequest))
        }, Ct);
        if (variant == "receipt") await campaign.SaveAsync("planning-evaluation-receipts", RequestId, new(), Ct);
        await campaign.ExtendBudgetAsync(130m, 160m, "supplement", Ct);

        Task<JsonObject> Inspect() => campaign.InspectPermanentRetentionAsync(collection, InterruptedServerRun, RequestId, Ct, kind, workspace);
        if (variant is not ("exact" or "changed_after_retention" or "supplement"))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(Inspect);
            return;
        }

        var accounting = await BenchmarkHttpJournal.AccountingAsync(campaign, ct: Ct);
        await Assert.ThrowsAsync<GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException>(() => campaign.RetainedApplicationReservationsAsync(Ct));
        var preview = await Inspect();
        Assert.Equal(130m, preview["evidence"]!["financial_refusal"]!["ceiling_eur"]!.GetValue<decimal>());
        if (supplement)
        {
            Assert.Equal(allowance, preview["evidence"]!["financial_refusal"]!["supplement_allowance_eur"]!.GetValue<decimal>());
            Assert.Equal(0m, preview["evidence"]!["financial_refusal"]!["supplement_http_exposure_eur"]!.GetValue<decimal>());
            Assert.Null(campaign.SelectedSupplement);
        }
        Assert.Equal("not_started", preview["evidence"]!["dispatch_certainty"]!.ToString());
        var evidenceHash = preview["evidence_hash"]!.ToString();
        await campaign.ApplyPermanentRetentionAsync(collection, InterruptedServerRun, RequestId, evidenceHash, Operator, Authorization, Ct, kind, workspace);
        var cold = new BenchmarkCampaign(new KeyVaultRecordStore(Path.Combine(fixture.Root, "vault.db")), campaign.Id);
        await cold.ApplyPermanentRetentionAsync(collection, InterruptedServerRun, RequestId, evidenceHash, Operator, Authorization, Ct, kind, workspace);
        Assert.Equal(.95m, await cold.RetainedApplicationReservationsAsync(Ct));
        Assert.True(JsonNode.DeepEquals(accounting, await BenchmarkHttpJournal.AccountingAsync(cold, ct: Ct)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => cold.RequireRunNotRetainedAsync(Session, Ct));
        if (variant == "changed_after_retention")
        {
            journal["transport"]!["RequestBody"] = "{}";
            await campaign.SaveAsync(BenchmarkHttpJournal.Collection, RequestId, journal, Ct);
            await Assert.ThrowsAsync<GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException>(() => cold.RetainedApplicationReservationsAsync(Ct));
        }
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("receipt")]
    [InlineData("server_receipt")]
    [InlineData("uncovered_hold")]
    [InlineData("settled_attempt")]
    [InlineData("count")]
    [InlineData("owner")]
    [InlineData("attempt_alias")]
    public async Task CancelledServerRetentionPreservesEarlierUncertainAttemptsOnlyWithExactCampaignCoverage(string variant)
    {
        var workspace = Path.Combine(Path.GetTempPath(), "GnOuGo.ServerRetention", Guid.NewGuid().ToString("N"));
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync(Path.Combine(workspace, ".GnOuGo/data/live-server", InterruptedServerRun));
        var campaign = await SeedInterruptedServerAsync(fixture);
        await MarkUnjournaledServerCancelledAsync(campaign, fixture);
        var id = variant == "owner" ? "another-session:earlier" : Session + ":earlier";
        var request = (await campaign.LoadAsync("planning-evaluation-requests", RequestId, Ct))!.DeepClone().AsObject();
        request["clientRequestId"] = id;
        await campaign.SaveAsync("planning-evaluation-requests", id, request, Ct);
        var prior = (await campaign.LoadAsync(BenchmarkHttpJournal.Collection, RequestId, Ct))!.DeepClone().AsObject();
        prior["effective_transport_policy"]!["version"] = 2;
        prior["cost_ceiling_eur"] = .30m;
        prior["transport"]!["Attempts"] = new JsonArray(new JsonObject { ["Status"] = variant == "settled_attempt" ? 200 : null });
        var usage = new JsonObject { ["benchmark_cost_eur"] = .1m, ["input_tokens"] = 1, ["output_tokens"] = 1 };
        prior["usage"] = usage.DeepClone();
        await campaign.SaveAsync(BenchmarkHttpJournal.Collection, id, prior, Ct);
        if (variant != "receipt") await campaign.SaveAsync("planning-evaluation-receipts", id, new() { ["usage"] = usage.DeepClone() }, Ct);
        await fixture.Records.UpsertAsync("agent-planning-model-requests-v11", "benchmark", Session + ":" + id, request.ToJsonString(), "test", Ct);
        if (variant != "server_receipt") await fixture.Records.UpsertAsync("agent-planning-model-receipts-v11", "benchmark", Session + ":" + id, "{}", "test", Ct);
        var raw = (await fixture.Records.GetAsync("agent-planning-budgets-v11", "benchmark", Session, "test", Ct))!;
        var budget = JsonNode.Parse(raw.Value)!.AsObject();
        budget["uncertainCalls"] = variant == "count" ? 3 : 2;
        var hold = budget["journaledAttempts"]![RequestId + ":attempt:1"]!.DeepClone();
        hold["reservedEstimatedCost"] = variant == "uncovered_hold" ? .31m : .25m;
        budget["journaledAttempts"]![id + (variant == "attempt_alias" ? ":attempt:01" : ":attempt:1")] = hold;
        await fixture.Records.UpsertAsync("agent-planning-budgets-v11", "benchmark", Session, budget.ToJsonString(), "test", Ct);
        if (variant != "valid")
            await Assert.ThrowsAsync<InvalidOperationException>(() => campaign.InspectPermanentRetentionAsync("planning-evaluation-runs", InterruptedServerRun,
                RequestId, Ct, BenchmarkCampaign.CancelledPlanningRetention, workspace));
        else
        {
            var before = await BenchmarkHttpJournal.AccountingAsync(campaign, ct: Ct);
            var proposal = await campaign.InspectPermanentRetentionAsync("planning-evaluation-runs", InterruptedServerRun, RequestId, Ct,
                BenchmarkCampaign.CancelledPlanningRetention, workspace);
            Assert.Single(proposal["evidence"]!["accounted_sibling_reservations"]!.AsArray());
            await campaign.ApplyPermanentRetentionAsync("planning-evaluation-runs", InterruptedServerRun, RequestId, proposal["evidence_hash"]!.ToString(),
                Operator, Authorization, Ct, BenchmarkCampaign.CancelledPlanningRetention, workspace);
            Assert.Equal(.95m, await campaign.RetainedApplicationReservationsAsync(Ct));
            Assert.True(JsonNode.DeepEquals(before, await BenchmarkHttpJournal.AccountingAsync(campaign, ct: Ct)));
            Assert.Equal(budget.ToJsonString(), (await fixture.Records.GetAsync("agent-planning-budgets-v11", "benchmark", Session, "test", Ct))!.Value);
        }
        await fixture.DisposeAsync(); Directory.Delete(workspace, true);
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("different_wire")]
    [InlineData("changed_after_retention")]
    public async Task RefusingFreshDispatchRetainsOnlyTheUncoveredPartOfAnEarlierConfirmedRetry(string variant)
    {
        const string collection = "planning-evaluation-runs";
        const string retention = BenchmarkCampaign.RefusedBeforeCampaignRetention;
        var workspace = Path.Combine(Path.GetTempPath(), "GnOuGo.ServerRetention", Guid.NewGuid().ToString("N"));
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync(Path.Combine(workspace, ".GnOuGo/data/live-server", InterruptedServerRun));
        var campaign = await SeedInterruptedServerAsync(fixture, diagnostic: true);
        var earlier = Session + ":earlier";
        var request = (await campaign.LoadAsync("planning-evaluation-requests", RequestId, Ct))!;
        request["clientRequestId"] = earlier;
        var prior = (await campaign.LoadAsync(BenchmarkHttpJournal.Collection, RequestId, Ct))!;
        prior["effective_transport_policy"]!["version"] = 2;
        prior["cost_ceiling_eur"] = .30m;
        prior["transport"]!["Attempts"] = new JsonArray(new JsonObject { ["Status"] = 500, ["FailurePhase"] = "provider_rejection",
            ["ResponseBodyComplete"] = true, ["Body"] = "{\"error\":{\"message\":\"confirmed rejection\"}}" }, new JsonObject { ["Status"] = 200 });
        var usage = new JsonObject { ["benchmark_cost_eur"] = .1m, ["input_tokens"] = 1, ["output_tokens"] = 1 };
        prior["usage"] = usage.DeepClone();
        await campaign.SaveAsync("planning-evaluation-requests", earlier, request, Ct);
        await campaign.SaveAsync("planning-evaluation-receipts", earlier, new() { ["usage"] = usage.DeepClone() }, Ct);
        await campaign.SaveAsync(BenchmarkHttpJournal.Collection, earlier, prior, Ct);
        await fixture.Records.UpsertAsync("agent-planning-model-requests-v11", "benchmark", Session + ":" + earlier, request.ToJsonString(), "test", Ct);
        await fixture.Records.UpsertAsync("agent-planning-model-receipts-v11", "benchmark", Session + ":" + earlier, "{}", "test", Ct);
        var server = new JsonObject { ["transport"] = prior["transport"]!.DeepClone() };
        if (variant == "different_wire") server["transport"]!["Fingerprint"] = new string('b', 64);
        await fixture.Records.UpsertAsync("agent-planning-model-http-v11", "benchmark", earlier, server.ToJsonString(), "test", Ct);
        var budget = JsonNode.Parse((await fixture.Records.GetAsync("agent-planning-budgets-v11", "benchmark", Session, "test", Ct))!.Value)!;
        budget["uncertainCalls"] = 2;
        var hold = budget["journaledAttempts"]![RequestId + ":attempt:1"]!.DeepClone();
        hold["reservedEstimatedCost"] = .31m;
        budget["journaledAttempts"]![earlier + ":attempt:1"] = hold;
        budget["journaledAttempts"]![earlier + ":attempt:2"] = new JsonObject { ["verifiedUsage"] = usage.DeepClone() };
        await fixture.Records.UpsertAsync("agent-planning-budgets-v11", "benchmark", Session, budget.ToJsonString(), "test", Ct);

        var state = (await fixture.Store.LoadAsync("benchmark", Session, Ct))!;
        state.Status = PlanningStatus.Stopped;
        state.Diagnostics.Add(new(GnOuGo.Flow.Core.Models.ErrorCodes.LlmBudgetUnverifiable, "/", "The previous physical hold needs its disposition.")
        { BudgetFailure = new(null, null, null, null, null, null, "not_started") });
        state.Revision++;
        Assert.True(await fixture.Store.TrySaveAsync(state, state.Revision - 1, Ct));
        var run = (await campaign.LoadAsync(collection, InterruptedServerRun, Ct))!;
        run["session"] = JsonSerializer.SerializeToNode(state, PlanningJsonContext.Default.PlanningSession);
        run["result"]!["status"] = PlanningStatus.Stopped;
        await campaign.SaveAsync(collection, InterruptedServerRun, run, Ct);
        foreach (var owner in new[] { "planning-evaluation-requests", BenchmarkHttpJournal.Collection, "planning-evaluation-failures" })
            Assert.True(await fixture.Records.DeleteAsync(owner, "benchmark", "retention:" + RequestId, "test", Ct));

        Task<JsonObject> Inspect() => campaign.InspectPermanentRetentionAsync(collection, InterruptedServerRun, RequestId, Ct, retention, workspace);
        if (variant == "different_wire") { await Assert.ThrowsAsync<InvalidOperationException>(Inspect); return; }
        var accounting = await BenchmarkHttpJournal.AccountingAsync(campaign, ct: Ct);
        var preview = await Inspect();
        var sibling = Assert.Single(preview["evidence"]!["accounted_sibling_reservations"]!.AsArray());
        Assert.Equal(.01m, sibling!["uncovered_application_reservation_eur"]!.GetValue<decimal>());
        await campaign.ApplyPermanentRetentionAsync(collection, InterruptedServerRun, RequestId, preview["evidence_hash"]!.ToString(),
            Operator, Authorization, Ct, retention, workspace);
        Assert.Equal(.96m, await campaign.RetainedApplicationReservationsAsync(Ct));
        Assert.True(JsonNode.DeepEquals(accounting, await BenchmarkHttpJournal.AccountingAsync(campaign, ct: Ct)));
        if (variant == "changed_after_retention")
        {
            await fixture.Records.UpsertAsync("agent-planning-model-http-v11", "benchmark", earlier, "{}", "test", Ct);
            await Assert.ThrowsAsync<GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException>(() => campaign.RetainedApplicationReservationsAsync(Ct));
        }
    }

    [Fact]
    public async Task CurrentDispatchIsFundedNormallyWhileCancelledHoldCannotBeExcludedFromHistory()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "GnOuGo.ServerRetention", Guid.NewGuid().ToString("N"));
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync(Path.Combine(workspace, ".GnOuGo/data/live-server", InterruptedServerRun));
        var campaign = await SeedInterruptedServerAsync(fixture);
        foreach (var collection in new[] { "planning-evaluation-requests", BenchmarkHttpJournal.Collection, "planning-evaluation-failures" })
            Assert.True(await fixture.Records.DeleteAsync(collection, "benchmark", "retention:" + RequestId, "test", Ct));
        var state = (await fixture.Store.LoadAsync("benchmark", Session, Ct))!;
        await campaign.RequireRetainedApplicationHoldsAsync(0m, Ct, requireComplete: true, activeState: state, activeRequest: state.PendingCall!.Request);
        await Assert.ThrowsAsync<GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException>(() => campaign.RetainedApplicationReservationsAsync(Ct));
        await MarkUnjournaledServerCancelledAsync(campaign, fixture);
        state = (await fixture.Store.LoadAsync("benchmark", Session, Ct))!;
        await Assert.ThrowsAsync<GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException>(() => campaign.RequireRetainedApplicationHoldsAsync(
            0m, Ct, requireComplete: true, activeState: state, activeRequest: state.PendingCall!.Request));
        await fixture.DisposeAsync(); Directory.Delete(workspace, true);
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("campaign_request")]
    [InlineData("campaign_http")]
    [InlineData("campaign_failure")]
    [InlineData("missing_budget")]
    [InlineData("server_receipt")]
    [InlineData("server_transport")]
    [InlineData("active_status")]
    public async Task CancellationBeforeCampaignEnvelopeRetainsOnlyAnExactServerBackedHold(string variant)
    {
        const string kind = "cancelled-before-campaign-envelope";
        var workspace = Path.Combine(Path.GetTempPath(), "GnOuGo.ServerRetention", Guid.NewGuid().ToString("N"));
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync(Path.Combine(workspace, ".GnOuGo/data/live-server", InterruptedServerRun));
        var campaign = await SeedInterruptedServerAsync(fixture);
        await MarkUnjournaledServerCancelledAsync(campaign, fixture);
        foreach (var collection in new[] { "planning-evaluation-requests", BenchmarkHttpJournal.Collection, "planning-evaluation-failures" })
            Assert.True(await fixture.Records.DeleteAsync(collection, "benchmark", "retention:" + RequestId, "test", Ct));
        if (variant.StartsWith("campaign_", StringComparison.Ordinal))
            await campaign.SaveAsync(variant switch { "campaign_request" => "planning-evaluation-requests", "campaign_http" => BenchmarkHttpJournal.Collection,
                _ => "planning-evaluation-failures" }, RequestId, new(), Ct);
        if (variant == "missing_budget") Assert.True(await fixture.Records.DeleteAsync("agent-planning-budgets-v11", "benchmark", Session, "test", Ct));
        if (variant == "server_receipt") await fixture.Records.UpsertAsync("agent-planning-model-receipts-v11", "benchmark", Session + ":" + RequestId, "{}", "test", Ct);
        if (variant == "server_transport")
        {
            var record = (await fixture.Records.GetAsync("agent-planning-model-http-v11", "benchmark", RequestId, "test", Ct))!;
            var value = JsonNode.Parse(record.Value)!; value["transport"] = new JsonObject();
            await fixture.Records.UpsertAsync("agent-planning-model-http-v11", "benchmark", RequestId, value.ToJsonString(), "test", Ct);
        }
        if (variant == "active_status")
        {
            var state = (await fixture.Store.LoadAsync("benchmark", Session, Ct))!; state.Status = PlanningStatus.Generating; state.Revision++;
            Assert.True(await fixture.Store.TrySaveAsync(state, state.Revision - 1, Ct));
        }
        if (variant != "valid")
            await Assert.ThrowsAsync<InvalidOperationException>(() => campaign.InspectPermanentRetentionAsync("planning-evaluation-runs", InterruptedServerRun, RequestId, Ct, kind, workspace));
        else
        {
            var before = await fixture.Records.GetAsync("agent-planning-budgets-v11", "benchmark", Session, "test", Ct);
            await Assert.ThrowsAsync<GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException>(() => campaign.RetainedApplicationReservationsAsync(Ct));
            using var auditOutput = new StringWriter();
            var refusal = await Assert.ThrowsAsync<GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException>(() =>
                SchemaPortabilityCampaign.WriteFinancialAuditAsync(campaign, auditOutput, Ct));
            var audit = JsonNode.Parse(auditOutput.ToString())!.AsObject();
            Assert.Equal(refusal.Details!["reason"]!.ToString(), audit["applicationReservationFailure"]!.ToString());
            Assert.NotNull(audit["accounting"]!["calls"]);
            Assert.True(audit.ContainsKey("retainedApplicationReservationsEur"));
            Assert.Null(audit["retainedApplicationReservationsEur"]);
            Assert.Equal(0, audit["modelDispatches"]!.GetValue<int>());
            var proposal = await campaign.InspectPermanentRetentionAsync("planning-evaluation-runs", InterruptedServerRun, RequestId, Ct, kind, workspace);
            Assert.Equal("unknown", proposal["evidence"]!["dispatch_certainty"]!.ToString());
            Assert.True(proposal["evidence"]!["campaign_envelope_absent"]!.GetValue<bool>());
            await campaign.ApplyPermanentRetentionAsync("planning-evaluation-runs", InterruptedServerRun, RequestId, proposal["evidence_hash"]!.ToString(), Operator, Authorization, Ct, kind, workspace);
            var cold = new BenchmarkCampaign(new KeyVaultRecordStore(Path.Combine(fixture.Root, "vault.db")), "retention");
            await cold.ApplyPermanentRetentionAsync("planning-evaluation-runs", InterruptedServerRun, RequestId, proposal["evidence_hash"]!.ToString(), Operator, Authorization, Ct, kind, workspace);
            Assert.Equal(.95m, await cold.RetainedApplicationReservationsAsync(Ct));
            using var reconciledOutput = new StringWriter();
            await SchemaPortabilityCampaign.WriteFinancialAuditAsync(cold, reconciledOutput, Ct);
            var reconciled = JsonNode.Parse(reconciledOutput.ToString())!.AsObject();
            Assert.Equal(.95m, reconciled["retainedApplicationReservationsEur"]!.GetValue<decimal>());
            Assert.False(reconciled.ContainsKey("applicationReservationFailure"));
            Assert.True(JsonNode.DeepEquals(audit["accounting"], reconciled["accounting"]));
            await cold.RequireRetainedApplicationHoldsAsync(.95m, Ct, requireComplete: true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => cold.RequireRunNotRetainedAsync(Session, Ct));
            Assert.Equal(before, await fixture.Records.GetAsync("agent-planning-budgets-v11", "benchmark", Session, "test", Ct));
            foreach (var collection in new[] { "planning-evaluation-requests", BenchmarkHttpJournal.Collection, "planning-evaluation-failures", "planning-evaluation-receipts" })
                Assert.Null(await cold.LoadAsync(collection, RequestId, Ct));
        }
        await fixture.DisposeAsync(); Directory.Delete(workspace, true);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task UnjournaledServerRetentionKeepsUncertaintyAndTheWholeHoldAcrossColdRestart(bool cancelled, bool applicationHoldExceedsCampaignEstimate)
    {
        var workspace = Path.Combine(Path.GetTempPath(), "GnOuGo.ServerRetention", Guid.NewGuid().ToString("N"));
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync(Path.Combine(workspace, ".GnOuGo/data/live-server", InterruptedServerRun));
        var campaign = await SeedInterruptedServerAsync(fixture);
        var retentionKind = cancelled ? BenchmarkCampaign.CancelledPlanningRetention : Interrupted;
        if (cancelled) await MarkUnjournaledServerCancelledAsync(campaign, fixture);
        if (applicationHoldExceedsCampaignEstimate)
        {
            // The Server and campaign capture their own estimates/FX quotes.
            // No campaign attempt exists; the full .95 Server hold stays external.
            var journal = (await campaign.LoadAsync(BenchmarkHttpJournal.Collection, RequestId, Ct))!;
            journal["cost_ceiling_eur"] = .9m;
            await campaign.SaveAsync(BenchmarkHttpJournal.Collection, RequestId, journal, Ct);
        }
        var budgetBefore = await fixture.Records.GetAsync("agent-planning-budgets-v11", "benchmark", Session, "test", Ct);
        var journalBefore = await campaign.LoadAsync(BenchmarkHttpJournal.Collection, RequestId, Ct);
        var accountingBefore = await BenchmarkHttpJournal.AccountingAsync(campaign, ct: Ct);
        var proposal = await campaign.InspectPermanentRetentionAsync("planning-evaluation-runs", InterruptedServerRun, RequestId, Ct, retentionKind, workspace);
        var closure = await campaign.ApplyPermanentRetentionAsync("planning-evaluation-runs", InterruptedServerRun, RequestId,
            proposal["evidence_hash"]!.ToString(), Operator, Authorization, Ct, retentionKind, workspace);
        Assert.Equal("unknown", closure["evidence"]!["dispatch_certainty"]!.ToString());
        Assert.Equal(.95m, closure["evidence"]!["retained_application_reservation_eur"]!.GetValue<decimal>());
        Assert.Equal("inconclusive", closure["outcome"]!.ToString());
        var cold = new BenchmarkCampaign(new KeyVaultRecordStore(Path.Combine(fixture.Root, "vault.db")), "retention");
        await cold.ApplyPermanentRetentionAsync("planning-evaluation-runs", InterruptedServerRun, RequestId,
            proposal["evidence_hash"]!.ToString(), Operator, Authorization, Ct, retentionKind, workspace);
        Assert.False(await cold.HasUncertainRequestAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => cold.RequireRunNotRetainedAsync(Session, Ct));
        await cold.RequireRunNotRetainedAsync("independent-session", Ct);
        await cold.RequireRetainedApplicationHoldsAsync(.95m, Ct, requireComplete: true);
        Assert.Equal(.95m, await cold.RetainedApplicationReservationsAsync(Ct));
        await Assert.ThrowsAsync<GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException>(() => cold.RequireRetainedApplicationHoldsAsync(.949m, Ct));
        await Assert.ThrowsAsync<GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException>(() => cold.RequireRetainedApplicationHoldsAsync(1m, Ct, requireComplete: true));
        Assert.True(JsonNode.DeepEquals(accountingBefore, await BenchmarkHttpJournal.AccountingAsync(cold, ct: Ct)));
        Assert.Equal(budgetBefore, await fixture.Records.GetAsync("agent-planning-budgets-v11", "benchmark", Session, "test", Ct));
        Assert.True(JsonNode.DeepEquals(journalBefore, await campaign.LoadAsync(BenchmarkHttpJournal.Collection, RequestId, Ct)));
        Assert.Null(await cold.LoadAsync("planning-evaluation-receipts", RequestId, Ct));
        using var handler = new RetainedHoldRuntimeHandler();
        using var http = new HttpClient(handler);
        var options = new LLMOptions { DefaultProvider = "fixture", DefaultModel = "pinned",
            Models = { ["fixture"] = new() { Type = "openai", Url = "https://example.invalid/v1" } },
            ModelOverrides = { ["openai/pinned"] = new() { MaxInputTokens = 96000, MaxOutputTokens = 32768, ContextWindowTokens = 128768 } } };
        using (var model = new KeyVaultBenchmarkModel(cold, options, new RoutingLLMClientAdapter(new RoutingLLMClient(http, options)),
            new RetainedHoldRates(), new RetainedHoldPrice(), http: http) { AdvisoryFinancialForecasts = true, RetainedExternalReservationsEur = .95m })
        {
            var request = new LLMRequest { ClientRequestId = "fresh-execution:one", Prompt = "Exact approved input", MaxTokens = 8192 };
            await model.CallExecutionAsync(request, Ct);
            await model.CallExecutionAsync(request, Ct);
            Assert.Equal(1, handler.Calls); // Exact receipt recovery cannot dispatch or charge again.
            Assert.Equal(.09m, (await BenchmarkHttpJournal.AccountingAsync(cold, ct: Ct))["known_cost_eur"]!.GetValue<decimal>());
            model.RetainedExternalReservationsEur = 1m;
            await model.CallExecutionAsync(request, Ct); // Current funding cannot block an exact already-paid receipt.
            await Assert.ThrowsAsync<GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException>(() => model.CallExecutionAsync(
                new() { ClientRequestId = "fresh-execution:two", Prompt = "Different approved input", MaxTokens = 8192 }, Ct));
            Assert.Equal(1, handler.Calls); // Additional unverified external history remains blocked.
        }
        var admitted = new BenchmarkHttpJournal(cold, "independent-session:1", 100, 100, 1m,
            effectiveTransportPolicy: new() { ["retained_external_reservations_eur"] = .95m });
        await admitted.PrepareAsync(Ct);
        await admitted.SaveAsync(new() { Fingerprint = new string('b', 64), Attempts = [new() { Id = "independent-session:1:attempt:1" }] }, Ct);
        var after = await BenchmarkHttpJournal.AccountingAsync(cold, ct: Ct);
        Assert.Equal(1m, after["reserved_cost_eur"]!.GetValue<decimal>()); // The separate .95 hold remains external, counted once.
        var understated = new BenchmarkHttpJournal(cold, "independent-session:2", 100, 100, 1m);
        await understated.PrepareAsync(Ct);
        await Assert.ThrowsAsync<GnOuGo.Flow.Core.Expressions.WorkflowRuntimeException>(() => understated.SaveAsync(
            new() { Fingerprint = new string('c', 64), Attempts = [new() { Id = "independent-session:2:attempt:1" }] }, Ct));
        Assert.Empty((await understated.LoadAsync(Ct))!.Attempts);
        await fixture.DisposeAsync();
        Directory.Delete(workspace, true);
    }

    [Theory]
    [InlineData("active_status")]
    [InlineData("missing_cancelled_result")]
    [InlineData("changed_budget")]
    public async Task CancelledUnjournaledServerRetentionRequiresBothCancelledStateAndExactHold(string defect)
    {
        var workspace = Path.Combine(Path.GetTempPath(), "GnOuGo.ServerRetention", Guid.NewGuid().ToString("N"));
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync(Path.Combine(workspace, ".GnOuGo/data/live-server", InterruptedServerRun));
        var campaign = await SeedInterruptedServerAsync(fixture);
        await MarkUnjournaledServerCancelledAsync(campaign, fixture);
        if (defect == "active_status")
        {
            var state = (await fixture.Store.LoadAsync("benchmark", Session, Ct))!;
            state.Status = PlanningStatus.Generating; state.Revision++;
            Assert.True(await fixture.Store.TrySaveAsync(state, state.Revision - 1, Ct));
        }
        else if (defect == "missing_cancelled_result")
        {
            var run = (await campaign.LoadAsync("planning-evaluation-runs", InterruptedServerRun, Ct))!;
            run["result"]!["status"] = PlanningStatus.Generating;
            await campaign.SaveAsync("planning-evaluation-runs", InterruptedServerRun, run, Ct);
        }
        else await fixture.Records.UpsertAsync("agent-planning-budgets-v11", "benchmark", Session, "{}", "test", Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => campaign.InspectPermanentRetentionAsync("planning-evaluation-runs",
            InterruptedServerRun, RequestId, Ct, BenchmarkCampaign.CancelledPlanningRetention, workspace));
        Assert.Null(await campaign.LoadAsync("planning-evaluation-closures", RequestId, Ct));
        await fixture.DisposeAsync();
        Directory.Delete(workspace, true);
    }

    private static async Task MarkUnjournaledServerCancelledAsync(BenchmarkCampaign campaign, PlanningPersistenceTests.StoreFixture fixture)
    {
        var state = (await fixture.Store.LoadAsync("benchmark", Session, Ct))!;
        state.Status = PlanningStatus.Cancelled; state.Revision++;
        Assert.True(await fixture.Store.TrySaveAsync(state, state.Revision - 1, Ct));
        var run = (await campaign.LoadAsync("planning-evaluation-runs", InterruptedServerRun, Ct))!;
        run["result"]!["status"] = PlanningStatus.Cancelled;
        await campaign.SaveAsync("planning-evaluation-runs", InterruptedServerRun, run, Ct);
    }

    private sealed class RetainedHoldRuntimeHandler : HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(
                """{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"exact result"}}],"usage":{"prompt_tokens":10,"completion_tokens":2}}""") });
        }
    }

    private sealed class RetainedHoldRates : IExchangeRateProvider
    {
        public ValueTask<CurrencyExchangeQuote?> GetQuoteAsync(string sourceCurrency, string targetCurrency, CancellationToken ct)
            => ValueTask.FromResult<CurrencyExchangeQuote?>(new(sourceCurrency, targetCurrency, .9m, DateTimeOffset.UtcNow, "fixture-authority"));
    }
    private sealed class RetainedHoldPrice : IModelUsageCostEstimator
    {
        public decimal? EstimateCost(string? model, long? inputTokens = null, long? outputTokens = null, string? providerType = null) => .1m;
    }

    [Theory]
    [InlineData("active_owner")]
    [InlineData("receipt")]
    [InlineData("server_receipt")]
    [InlineData("transport")]
    [InlineData("usage")]
    [InlineData("failure")]
    [InlineData("hold")]
    [InlineData("configuration")]
    [InlineData("execution")]
    [InlineData("tools")]
    public async Task InterruptedServerRetentionRejectsMissingEligibilityOrReceivedEvidence(string defect)
    {
        var workspace = Path.Combine(Path.GetTempPath(), "GnOuGo.ServerRetention", Guid.NewGuid().ToString("N"));
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync(Path.Combine(workspace, ".GnOuGo/data/live-server", InterruptedServerRun));
        var campaign = await SeedInterruptedServerAsync(fixture);
        await using var owner = defect == "active_owner" ? await fixture.Store.TryAcquireLeaseAsync("benchmark", Session, Ct) : null;
        switch (defect)
        {
            case "receipt": await campaign.SaveAsync("planning-evaluation-receipts", RequestId, new(), Ct); break;
            case "server_receipt": await fixture.Records.UpsertAsync("agent-planning-model-receipts-v11", "benchmark", Session + ":" + RequestId, "{}", "test", Ct); break;
            case "transport":
                var http = await fixture.Records.GetAsync("agent-planning-model-http-v11", "benchmark", RequestId, "test", Ct);
                var changed = JsonNode.Parse(http!.Value)!; changed["transport"] = new JsonObject();
                await fixture.Records.UpsertAsync("agent-planning-model-http-v11", "benchmark", RequestId, changed.ToJsonString(), "test", Ct); break;
            case "usage":
                var journal = (await campaign.LoadAsync(BenchmarkHttpJournal.Collection, RequestId, Ct))!;
                journal["usage"] = new JsonObject(); await campaign.SaveAsync(BenchmarkHttpJournal.Collection, RequestId, journal, Ct); break;
            case "failure": await campaign.SaveAsync("planning-evaluation-failures", RequestId, new(), Ct); break;
            case "hold": await fixture.Records.UpsertAsync("agent-planning-budgets-v11", "benchmark", Session, "{}", "test", Ct); break;
            case "configuration":
            case "execution":
                var run = (await campaign.LoadAsync("planning-evaluation-runs", InterruptedServerRun, Ct))!;
                if (defect == "execution") run["execution_started"] = true; else run["campaign_configuration"] = new string('d', 64);
                await campaign.SaveAsync("planning-evaluation-runs", InterruptedServerRun, run, Ct); break;
            case "tools":
                var state = (await fixture.Store.LoadAsync("benchmark", Session, Ct))!;
                state.PendingCall!.Request.Tools = [new() { Name = "external" }]; state.Revision++;
                Assert.True(await fixture.Store.TrySaveAsync(state, state.Revision - 1, Ct)); break;
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => campaign.InspectPermanentRetentionAsync("planning-evaluation-runs",
            InterruptedServerRun, RequestId, Ct, Interrupted, workspace));
        Assert.Null(await campaign.LoadAsync("planning-evaluation-closures", RequestId, Ct));
        if (owner is not null) await owner.DisposeAsync();
        await fixture.DisposeAsync();
        Directory.Delete(workspace, true);
    }

    [Theory]
    [InlineData("stall")]
    [InlineData("three")]
    [InlineData("duplicate")]
    [InlineData("mismatched_hold")]
    [InlineData("usage")]
    [InlineData("completed")]
    [InlineData("mismatched_status")]
    [InlineData("wrong_terminal")]
    [InlineData("retrieved")]
    [InlineData("unknown_body")]
    [InlineData("wrong_bytes")]
    [InlineData("uncaptured_retry")]
    [InlineData("terminal_stall")]
    [InlineData("terminal_stall_twice")]
    [InlineData("terminal_stall_at_attempt_limit")]
    [InlineData("terminal_stall_unused_retry")]
    [InlineData("terminal_stall_unconfirmed")]
    [InlineData("terminal_stall_wrong_failure")]
    [InlineData("terminal_stall_wrong_bytes")]
    [InlineData("terminal_stall_receipt")]
    [InlineData("terminal_stall_complete")]
    [InlineData("terminal_stall_wrong_diagnosis")]
    public async Task ReceiptlessTerminalRetainsEachPhysicalLiabilityOnce(string variant)
    {
        const string kind = BenchmarkCampaign.ExhaustedPlanningRetriesRetention;
        const string collection = "planning-evaluation-runs";
        var workspace = Path.Combine(Path.GetTempPath(), "GnOuGo.ServerRetention", Guid.NewGuid().ToString("N"));
        await using var fixture = await PlanningPersistenceTests.StoreFixture.CreateAsync(Path.Combine(workspace, ".GnOuGo/data/live-server", InterruptedServerRun));
        var stalled = variant.StartsWith("terminal_stall", StringComparison.Ordinal);
        var retry = !stalled || variant is "terminal_stall_twice" or "terminal_stall_at_attempt_limit" or "terminal_stall_unused_retry";
        var campaign = await SeedInterruptedServerAsync(fixture, diagnostic: true, stall: true, regenerations: retry ? 1 : 0);
        var state = (await fixture.Store.LoadAsync("benchmark", Session, Ct))!;
        state.Status = PlanningStatus.Stopped;
        state.Diagnostics.Add(stalled ? new("MODEL_OUTPUT_STALLED", "/", variant == "terminal_stall_wrong_diagnosis"
            ? "Not a structural stall." : new StructuredOutputStalledException().Message) : new("MODEL_REQUEST_REJECTED", "/", "Terminal rejection."));
        state.Revision++;
        Assert.True(await fixture.Store.TrySaveAsync(state, state.Revision - 1, Ct));
        var run = (await campaign.LoadAsync(collection, InterruptedServerRun, Ct))!;
        run["session"] = JsonSerializer.SerializeToNode(state, PlanningJsonContext.Default.PlanningSession);
        run["result"]!["status"] = PlanningStatus.Stopped;
        await campaign.SaveAsync(collection, InterruptedServerRun, run, Ct);

        var attempts = new JsonArray();
        JsonObject Attempt(string suffix) => new() { ["Id"] = RequestId + suffix, ["StartedAtUtc"] = state.UpdatedAtUtc,
            ["SendInvokedAtUtc"] = state.UpdatedAtUtc, ["CompletedAtUtc"] = state.UpdatedAtUtc };
        var transients = variant switch { "three" => 1, "terminal_stall_at_attempt_limit" => 2, _ => 0 };
        for (var index = 0; index < transients; index++)
        {
            var transient = Attempt(":transient" + index);
            transient["Status"] = 503;
            transient["ObservedStatus"] = 503;
            transient["FailurePhase"] = "provider_rejection";
            transient["RetryDecision"] = "retry; captured transient-response policy";
            transient["Body"] = ErrorBody;
            transient["ResponseBodyComplete"] = true;
            attempts.Add(transient);
        }
        var first = Attempt(":partial");
        first["ObservedStatus"] = 200;
        first["FailurePhase"] = "response_body";
        first["ContentType"] = "text/event-stream";
        first["ResponseBodyComplete"] = false;
        first["Failure"] = StructuredOutputStalledException.Failure;
        first["TerminationStatus"] = StructuredOutputStalledException.Failure;
        first["StreamFailure"] = StructuredOutputStalledException.Failure;
        first["RetryDecision"] = variant == "uncaptured_retry" ? "retry" : StructuredOutputStalledException.Regenerate;
        first["PartialBody"] = "a";
        first["PartialBodyBase64"] = variant == "wrong_bytes" ? "Yg==" : "YQ==";
        if (variant == "usage") first["UsageKnown"] = true;
        if (variant == "completed") first["AssembledBody"] = "{}";
        attempts.Add(first);
        var last = Attempt(variant == "duplicate" ? ":partial" : ":last");
        last["Status"] = 520;
        last["ObservedStatus"] = variant == "mismatched_status" ? 502 : 520;
        last["ResponseBodyComplete"] = true;
        last["FailurePhase"] = "provider_rejection";
        last["ContentType"] = "text/plain; charset=UTF-8";
        last["Body"] = variant == "unknown_body" ? "unknown" : "error code: 520\n";
        last["RetryDecision"] = "blocked; nonretryable outcome";
        if (stalled)
        {
            if (variant == "terminal_stall_twice")
            {
                first = first.DeepClone().AsObject();
                first["Id"] = RequestId + ":final";
                attempts.Add(first);
            }
            first["RetryDecision"] = "blocked; structural whitespace regeneration exhausted";
            if (variant == "terminal_stall_unconfirmed") first.Remove("TerminationStatus");
            if (variant == "terminal_stall_wrong_bytes") first["PartialBodyBase64"] = "Yg==";
            if (variant == "terminal_stall_complete") first["ProtocolComplete"] = true;
        }
        else attempts.Add(last);

        const string endpoint = "https://example.test/chat/completions";
        var payload = new JsonObject { ["model"] = state.PendingCall!.Request.Model, ["stream"] = true }.ToJsonString();
        var wire = new JsonObject { ["RequestMethod"] = "POST", ["Endpoint"] = endpoint, ["RequestBody"] = payload,
            ["Fingerprint"] = PlanningGraphCompiler.Fingerprint("POST\n" + endpoint + "\n" + payload), ["Attempts"] = attempts,
            ["Transport"] = new JsonObject { ["IsStreaming"] = true, ["EffectiveMode"] = "Streaming", ["Protocol"] = LLMTransportResolver.ChatCompletions } };
        var journal = (await campaign.LoadAsync(BenchmarkHttpJournal.Collection, RequestId, Ct))!;
        journal["cost_ceiling_eur"] = .9m;
        journal["transport"] = wire.DeepClone();
        await campaign.SaveAsync(BenchmarkHttpJournal.Collection, RequestId, journal, Ct);
        var server = JsonNode.Parse((await fixture.Records.GetAsync("agent-planning-model-http-v11", "benchmark", RequestId, "test", Ct))!.Value)!;
        server["reserved_attempts"] = attempts.Count;
        server["transport"] = wire;
        await fixture.Records.UpsertAsync("agent-planning-model-http-v11", "benchmark", RequestId, server.ToJsonString(), "test", Ct);
        var budget = JsonNode.Parse((await fixture.Records.GetAsync("agent-planning-budgets-v11", "benchmark", Session, "test", Ct))!.Value)!;
        budget["uncertainCalls"] = attempts.Count;
        var holds = budget["journaledAttempts"]!;
        for (var index = 2; index <= attempts.Count; index++)
        {
            var hold = holds[RequestId + ":attempt:1"]!.DeepClone();
            hold["reservedEstimatedCost"] = .8m; // A larger HTTP hold here cannot offset the first attempt's shortfall.
            if (variant == "mismatched_hold") hold["outputTokenCeiling"] = 0;
            holds[RequestId + ":attempt:" + index] = hold;
        }
        await fixture.Records.UpsertAsync("agent-planning-budgets-v11", "benchmark", Session, budget.ToJsonString(), "test", Ct);
        await campaign.SaveAsync("planning-evaluation-failures", RequestId, new() { ["stage"] = "dispatch", ["exception_type"] = "LLMClientException",
            ["kind"] = "InvalidRequest", ["status_code"] = 520, ["retryable"] = false, ["attempt_count"] = attempts.Count,
            ["retry_exhausted"] = false, ["failure_phase"] = "provider_rejection",
            ["physical_request_id"] = variant == "wrong_terminal" ? "unknown" : last["Id"]!.ToString() }, Ct);
        if (stalled)
            await campaign.SaveAsync("planning-evaluation-failures", RequestId, new() { ["stage"] = "dispatch",
                ["exception_type"] = variant == "terminal_stall_wrong_failure" ? "TaskCanceledException" : "WorkflowRuntimeException" }, Ct);
        if (variant == "terminal_stall_receipt") await campaign.SaveAsync("planning-evaluation-receipts", RequestId, new(), Ct);
        if (variant == "retrieved") await campaign.SaveAsync("planning-evaluation-retrieved-chat", RequestId, new(), Ct);
        Task<JsonObject> Preview() => campaign.InspectPermanentRetentionAsync(collection, InterruptedServerRun, RequestId, Ct, kind, workspace);
        if (variant is not ("stall" or "three" or "terminal_stall" or "terminal_stall_twice" or "terminal_stall_at_attempt_limit"))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(Preview);
            return;
        }
        var preview = await Preview();
        var hash = preview["evidence_hash"]!.ToString();
        Assert.Equal(attempts.Count, preview["evidence"]!["attempt_reservations"]!.AsArray().Count);
        Assert.Equal(.05m, preview["evidence"]!["uncovered_application_reservation_eur"]!.GetValue<decimal>());
        var prior = await BenchmarkHttpJournal.AccountingAsync(campaign, ct: Ct);
        Assert.Equal(.9m * attempts.Count, prior["reserved_cost_eur"]!.GetValue<decimal>());
        await Assert.ThrowsAsync<InvalidOperationException>(() => campaign.ApplyPermanentRetentionAsync(collection, InterruptedServerRun,
            RequestId, new string('a', 64), Operator, Authorization, Ct, kind, workspace));
        var applied = await campaign.ApplyPermanentRetentionAsync(collection, InterruptedServerRun, RequestId, hash, Operator, Authorization, Ct, kind, workspace);
        var cold = new BenchmarkCampaign(fixture.Records, "retention");
        Assert.True(JsonNode.DeepEquals(applied, await cold.ApplyPermanentRetentionAsync(collection, InterruptedServerRun, RequestId, hash, Operator, Authorization, Ct, kind, workspace)));
        Assert.False(await cold.HasUncertainRequestAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => cold.RequireRunNotRetainedAsync(Session, Ct));
        Assert.Equal(.05m, await cold.RetainedApplicationReservationsAsync(Ct));
        Assert.True(JsonNode.DeepEquals(prior, await BenchmarkHttpJournal.AccountingAsync(cold, ct: Ct)));
    }

    private static async Task<BenchmarkCampaign> SeedInterruptedServerAsync(PlanningPersistenceTests.StoreFixture fixture, bool diagnostic = false, bool stall = false, int regenerations = 1)
    {
        var campaign = await SeedCancelledServerAsync(fixture.Records);
        var run = (await campaign.LoadAsync("planning-evaluation-runs", CancelledRun, Ct))!;
        var state = run["session"]!.Deserialize(PlanningJsonContext.Default.PlanningSession)!;
        if (stall)
        {
            var policy = (await campaign.LoadAsync("planning-evaluation-session-policy", Session, Ct))!;
            var captured = state.Request.Options[PlanningTransportPolicies.OptionName]!;
            captured["maxStructuralWhitespaceRegenerations"] = regenerations;
            policy[PlanningTransportPolicies.OptionName] = captured.DeepClone();
            await campaign.SaveAsync("planning-evaluation-session-policy", Session, policy, Ct);
            var original = (await campaign.LoadAsync(BenchmarkHttpJournal.Collection, RequestId, Ct))!;
            original["effective_transport_policy"]![PlanningTransportPolicies.OptionName] = captured.DeepClone();
            original["effective_transport_policy_hash"] = PlanningGraphCompiler.Fingerprint(original["effective_transport_policy"]!.ToJsonString());
            await campaign.SaveAsync(BenchmarkHttpJournal.Collection, RequestId, original, Ct);
            state.PendingCall!.Request.StructuredOutputSchema = new JsonObject { ["type"] = "object" };
            await campaign.SaveAsync("planning-evaluation-requests", RequestId,
                JsonSerializer.SerializeToNode(state.PendingCall.Request, PlanningJsonContext.Default.LLMRequest)!.AsObject(), Ct);
        }
        if (diagnostic)
        {
            state.Request.Options[PlanningApplicationBudget.OptionName] = new JsonObject { ["version"] = 1,
                ["mode"] = "limited", ["origin"] = "fixture", ["diagnosticFunding"] = new JsonObject() };
            run["session"] = JsonSerializer.SerializeToNode(state, PlanningJsonContext.Default.PlanningSession);
            var policy = (await campaign.LoadAsync("planning-evaluation-session-policy", Session, Ct))!;
            policy["diagnostic_funding"] = new JsonObject();
            await campaign.SaveAsync("planning-evaluation-session-policy", Session, policy, Ct);
        }
        state.Status = PlanningStatus.Generating; state.Phase = state.PendingCall!.Purpose;
        state.Diagnostics.Clear();
        run["run"] = InterruptedServerRun; run["campaign"] = "retention";
        // Keep a stale polling snapshot: inspection must read the authoritative index.
        run["result"]!["status"] = PlanningStatus.Generating;
        await campaign.SaveAsync("planning-evaluation-runs", InterruptedServerRun, run, Ct);
        Assert.True(await fixture.Store.TrySaveAsync(state, null, Ct));
        var request = JsonSerializer.SerializeToNode(state.PendingCall.Request, PlanningJsonContext.Default.LLMRequest)!.AsObject();
        var input = JsonSerializer.SerializeToUtf8Bytes(state.PendingCall.Request, PlanningJsonContext.Default.LLMRequest).Length;
        await fixture.Records.UpsertAsync("agent-planning-model-requests-v11", "benchmark", Session + ":" + RequestId, request.ToJsonString(), "test", Ct);
        await fixture.Records.UpsertAsync("agent-planning-model-http-v11", "benchmark", RequestId, new JsonObject {
            ["version"] = 1, ["tenant"] = "benchmark", ["session"] = Session, ["request_hash"] = PlanningGraphCompiler.Fingerprint(request.ToJsonString()),
            ["policy"] = state.Request.Options[PlanningTransportPolicies.OptionName]!.DeepClone(), ["reserved_attempts"] = 1,
            ["input_ceiling"] = input, ["output_ceiling"] = state.PendingCall.Request.MaxTokens, ["transport"] = null }.ToJsonString(), "test", Ct);
        await fixture.Records.UpsertAsync("agent-planning-budgets-v11", "benchmark", Session, new JsonObject {
            ["uncertainCalls"] = 1, ["estimatedCostCurrency"] = "EUR", ["journaledAttempts"] = new JsonObject {
                [RequestId + ":attempt:1"] = new JsonObject { ["inputTokenCeiling"] = input, ["outputTokenCeiling"] = state.PendingCall.Request.MaxTokens,
                    ["reservedEstimatedCost"] = .95m, ["verifiedUsage"] = null } } }.ToJsonString(), "test", Ct);
        var journal = (await campaign.LoadAsync(BenchmarkHttpJournal.Collection, RequestId, Ct))!;
        journal["input_ceiling"] = input + 256;
        journal["transport"] = new JsonObject { ["Fingerprint"] = "", ["Attempts"] = new JsonArray(), ["DelayMilliseconds"] = 0d };
        await campaign.SaveAsync(BenchmarkHttpJournal.Collection, RequestId, journal, Ct);
        await using var db = fixture.CreateDbContext();
        db.Calls.Add(new() { TenantId = "benchmark", SessionId = Session, RequestHash = RequestId, PayloadKey = Session + ":" + RequestId });
        await db.SaveChangesAsync(Ct);
        return campaign;
    }
}
