using GnOuGo.Planning.Examples;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Models;
using GnOuGo.Flow.Planning;
using GnOuGo.KeyVault.Core.Services;

/// <summary>Evaluation evidence uses the existing public encrypted record boundary, scoped to one campaign.</summary>
internal sealed partial class BenchmarkCampaign(IKeyVaultRecordStore records, string id)
{
    internal const string Author = "GnOuGo.Planning.Benchmark";
    internal const string BudgetRefusalData = "gnougo.campaign_budget_refusal";
    internal string Id { get; } = ValidateId(id);
    internal string? ConfigurationId { get; private set; }
    internal IKeyVaultRecordStore Records => records;
    internal string? StopReason { get; private set; }
    private readonly ConcurrentDictionary<(string Collection, string Key), KeyVaultRecordMetadata> _verifiedDispatchEvidence = new();
    private static string ValidateId(string value) => value.Length is >= 1 and <= 80 && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
        ? value : throw new ArgumentException("Invalid campaign identifier.");
    internal Task<KeyVaultRecordValue?> ReadRecordAsync(string collection, string key, CancellationToken ct)
        => records.GetAsync(collection, "benchmark", Id + ":" + key, Author, ct);
    internal async Task<JsonObject?> LoadAsync(string collection, string key, CancellationToken ct = default)
        => await ReadRecordAsync(collection, key, ct) is { } record ? JsonNode.Parse(record.Value)!.AsObject() : null;
    internal Task SaveAsync(string collection, string key, JsonObject value, CancellationToken ct = default)
        => records.UpsertAsync(collection, "benchmark", Id + ":" + key, value.ToJsonString(), Author, ct);
    internal async Task<IReadOnlyList<string>> OwnedKeysAsync(string collection, CancellationToken ct, string relativePrefix = "")
    {
        var prefix = Id + ":" + relativePrefix;
        if (records is not IKeyVaultRecordReader reader)
            return (await records.ListAsync(collection, "benchmark", Author, ct)).Where(r => r.Key.StartsWith(prefix, StringComparison.Ordinal)).Select(r => r.Key).ToArray();
        return (await OwnedMetadataAsync(reader, collection, prefix, ct)).Select(row => row.Key).ToArray();
    }

    internal static async Task<IReadOnlyList<KeyVaultRecordMetadata>> OwnedMetadataAsync(IKeyVaultRecordReader reader,
        string collection, string prefix, CancellationToken ct, string service = Author)
    {
        var owned = new Dictionary<string, KeyVaultRecordMetadata>(StringComparer.Ordinal);
        KeyVaultRecordCursor? cursor = null;
        while (true)
        {
            // The encrypted store admits 200 revisions per read. Use the same
            // page size for the HTTP journal, receipts and closure membership.
            var page = await reader.QueryMetadataAsync(collection, "benchmark", prefix, service, cursor, 200, ct);
            foreach (var row in page.Records)
            {
                if (!row.Key.StartsWith(prefix, StringComparison.Ordinal)) throw AdmissionFailure("campaign_record_owner_mismatch");
                if (owned.TryGetValue(row.Key, out var previous) && row != previous)
                    throw AdmissionFailure("campaign_record_changed_during_inspection");
                owned[row.Key] = row;
            }
            if (!page.HasMore) break;
            if (page.Next is null || cursor is not null && (page.Next.UpdatedAtTicks < cursor.UpdatedAtTicks ||
                page.Next.UpdatedAtTicks == cursor.UpdatedAtTicks && string.CompareOrdinal(page.Next.Key, cursor.Key) <= 0))
                throw AdmissionFailure("campaign_metadata_cursor_invalid");
            cursor = page.Next;
        }
        return owned.Values.OrderBy(row => row.Key, StringComparer.OrdinalIgnoreCase).ToArray();
    }
    internal async Task<IReadOnlyList<KeyVaultRecordValue>> OwnedRecordsAsync(string collection, CancellationToken ct, string relativePrefix = "")
    {
        if (records is not IKeyVaultRecordReader)
            return (await records.ListAsync(collection, "benchmark", Author, ct)).Where(r => r.Key.StartsWith(Id + ":" + relativePrefix, StringComparison.Ordinal)).ToArray();
        var owned = new List<KeyVaultRecordValue>();
        foreach (var key in await OwnedKeysAsync(collection, ct, relativePrefix))
            owned.Add(await ReadOwnedRecordAsync(collection, key, ct));
        return owned;
    }
    private async Task<KeyVaultRecordValue> ReadOwnedRecordAsync(string collection, string key, CancellationToken ct)
    {
        var row = await records.GetAsync(collection, "benchmark", key, Author, ct) ?? throw AdmissionFailure("campaign_record_unavailable");
        if (row.Key != key || row.Collection != collection || row.TenantId != "benchmark") throw AdmissionFailure("campaign_record_owner_mismatch");
        return row;
    }

    private async Task<KeyVaultRecordValue> ReadVerifiedOwnedRecordAsync(string collection, KeyVaultRecordMetadata revision, CancellationToken ct)
    {
        var row = await ReadOwnedRecordAsync(collection, revision.Key, ct);
        if (row.UpdatedAt != revision.UpdatedAt || row.CreatedAt != revision.CreatedAt ||
            revision.StorageId is not null && revision.StorageId != row.StorageId)
            throw AdmissionFailure("campaign_record_changed_during_inspection");
        if (revision.Version is not null && (row.Value.Length != revision.Characters ||
            !string.Equals(PlanningGraphCompiler.Fingerprint(row.Value), revision.Version, StringComparison.OrdinalIgnoreCase)))
            throw AdmissionFailure("campaign_record_content_version_mismatch");
        return row;
    }

    private static bool CanReuseVerifiedRead(KeyVaultRecordMetadata revision) => revision.Version is not null || revision.StorageId is not null;
    internal static WorkflowRuntimeException AdmissionFailure(string reason) => new(ErrorCodes.LlmBudgetUnverifiable,
        "Inference admission could not verify " + reason + "; no provider attempt was started.", retryable: false,
        details: new JsonObject { ["dispatch_status"] = "not_started", ["reason"] = reason });
    internal async Task PinAsync(JsonObject configuration, CancellationToken ct)
    {
        var saved = await LoadAsync("planning-evaluation-configuration", "configuration", ct);
        if (saved is not null && !JsonNode.DeepEquals(saved, configuration)) throw new InvalidOperationException("The campaign configuration changed; no model request was dispatched.");
        if (saved is null) await SaveAsync("planning-evaluation-configuration", "configuration", configuration, ct);
    }

    // The caller holds the campaign lease. An explicit amendment adds authority
    // for fresh runs only; the original pin and financial records are immutable.
    internal async Task<JsonObject> RegisterConfigurationAsync(JsonObject configuration, string hostHash, string metadataHash,
        string expectedPreviousHash, string authorization, bool apply, CancellationToken ct, string? expectedIdentity = null,
        bool captureCurrentSettings = false, JsonObject? reasoningCapabilityProof = null, JsonObject? streamingTransportProof = null,
        JsonObject? sdkTransportProof = null, JsonObject? githubCredentialProof = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(authorization);
        var original = await LoadAsync("planning-evaluation-configuration", "configuration", ct)
            ?? throw new PlanningConflictException("The existing campaign configuration is missing.");
        if (PlanningGraphCompiler.Fingerprint(original.ToJsonString()) != expectedPreviousHash ||
            hostHash.Length != 64 || metadataHash.Length != 64 || !hostHash.All(char.IsAsciiHexDigit) || !metadataHash.All(char.IsAsciiHexDigit))
            throw new PlanningConflictException("The amendment must identify the exact previous configuration and inspected host/model metadata.");
        if (new[] { reasoningCapabilityProof, streamingTransportProof, sdkTransportProof, githubCredentialProof }.Count(proof => proof is not null) > 1)
            throw new PlanningConflictException("One immutable amendment must vary one declared factor.");
        var unchanged = configuration.DeepClone();
        if (streamingTransportProof is not null || reasoningCapabilityProof is not null || sdkTransportProof is not null || githubCredentialProof is not null)
        {
            if (original.ContainsKey("model_transport_overrides")) unchanged["model_transport_overrides"] = original["model_transport_overrides"]?.DeepClone();
            else unchanged.AsObject().Remove("model_transport_overrides");
        }
        unchanged["model"] = original["model"]?.DeepClone();
        if (original.ContainsKey("endpoint") || unchanged.AsObject().ContainsKey("endpoint"))
            unchanged["endpoint"] = original["endpoint"]?.DeepClone();
        if (captureCurrentSettings)
            foreach (var key in new[] { "provider", "request_policy", "reasoning" })
                if (original.ContainsKey(key)) unchanged[key] = original[key]?.DeepClone();
                else unchanged.AsObject().Remove(key);
        if (string.IsNullOrWhiteSpace(configuration["model"]?.ToString()) || !JsonNode.DeepEquals(unchanged, original))
            throw new PlanningConflictException("A model amendment cannot change other campaign settings. Conflicting fields: " +
                string.Join(", ", original.Select(pair => pair.Key).Union(unchanged.AsObject().Select(pair => pair.Key), StringComparer.Ordinal)
                    .Where(key => !JsonNode.DeepEquals(original[key], unchanged[key])).Order(StringComparer.Ordinal)) + ".");
        var material = new JsonObject { ["previous_configuration_hash"] = expectedPreviousHash,
            ["configuration"] = configuration.DeepClone(), ["host_configuration_hash"] = hostHash,
            ["declared_metadata_hash"] = metadataHash, ["authorization"] = authorization };
        if (captureCurrentSettings) material["amendment_scope"] = "current_deployment_settings";
        if (reasoningCapabilityProof is not null)
        {
            var parentId = reasoningCapabilityProof["previous_configuration_id"]?.ToString();
            var parent = parentId is { Length: 64 } ? await LoadAsync("planning-evaluation-configuration", "configuration:" + parentId, ct) : null;
            if (parent is null || !JsonNode.DeepEquals(parent["configuration"], configuration) ||
                parent["host_configuration_hash"]?.ToString() != reasoningCapabilityProof["previous_host_configuration_hash"]?.ToString() ||
                parent["declared_metadata_hash"]?.ToString() != reasoningCapabilityProof["previous_declared_metadata_hash"]?.ToString() ||
                !(await CheckConfigurationSelectionAsync(parentId!, configuration, parent["host_configuration_hash"]!.ToString(), ct)).Accepted ||
                reasoningCapabilityProof["before"] is not JsonArray { Count: > 0 } || reasoningCapabilityProof["after"] is not JsonArray { Count: > 0 })
                throw new PlanningConflictException("The capability amendment must prove the exact unchanged funded deployment and previous host metadata.");
            material["amendment_scope"] = "reasoning_capabilities_only";
            material["reasoning_capability_proof"] = reasoningCapabilityProof.DeepClone();
        }
        if (streamingTransportProof is not null)
        {
            var parentId = streamingTransportProof["previous_configuration_id"]?.ToString();
            var parent = parentId is { Length: 64 } ? await LoadAsync("planning-evaluation-configuration", "configuration:" + parentId, ct) : null;
            if (!captureCurrentSettings || parent?["configuration"] is not JsonObject previous ||
                parent["host_configuration_hash"]?.ToString() != streamingTransportProof["previous_host_configuration_hash"]?.ToString() ||
                parent["declared_metadata_hash"]?.ToString() != metadataHash ||
                streamingTransportProof["previous_declared_metadata_hash"]?.ToString() != metadataHash ||
                streamingTransportProof["host_configuration_hash"]?.ToString() != hostHash ||
                !OnlyStreamingTransportChanged(configuration, previous) ||
                !JsonNode.DeepEquals(streamingTransportProof["before"], TransportProjection(previous)) ||
                !JsonNode.DeepEquals(streamingTransportProof["after"], TransportProjection(configuration)) ||
                !(await CheckConfigurationSelectionAsync(parentId!, previous, parent["host_configuration_hash"]!.ToString(), ct)).Accepted)
                throw new PlanningConflictException("A transport amendment must prove only the exact deployment's streaming settings changed; route, prices, limits and retry policy remain captured.");
            material["amendment_scope"] = "streaming_transport_only";
            material["streaming_transport_proof"] = streamingTransportProof.DeepClone();
        }
        if (sdkTransportProof is not null)
        {
            var parentId = sdkTransportProof["previous_configuration_id"]?.ToString();
            var parent = parentId is { Length: 64 } ? await LoadAsync("planning-evaluation-configuration", "configuration:" + parentId, ct) : null;
            if (!captureCurrentSettings || parent is null || !ValidSdkTransportProof(sdkTransportProof, configuration, hostHash, metadataHash, parent) ||
                !(await CheckConfigurationSelectionAsync(parentId!, configuration, parent["host_configuration_hash"]!.ToString(), ct)).Accepted)
                throw new PlanningConflictException("The SDK transport amendment must preserve the exact prior funded deployment and metadata.");
            material["amendment_scope"] = "sdk_transport_only";
            material["sdk_transport_proof"] = sdkTransportProof.DeepClone();
        }
        if (githubCredentialProof is not null)
        {
            var parentId = githubCredentialProof["previous_configuration_id"]?.ToString();
            var parent = parentId is { Length: 64 } ? await LoadAsync(FundingCollection, "configuration:" + parentId, ct) : null;
            var paired = githubCredentialProof.ContainsKey("git_token_rotation");
            if (!captureCurrentSettings || parent is null || !ValidGithubRotation(githubCredentialProof, configuration, hostHash, metadataHash, parent, paired) ||
                !(await CheckConfigurationSelectionAsync(parentId!, configuration, parent["host_configuration_hash"]!.ToString(), ct)).Accepted)
                throw new PlanningConflictException("The GitHub credential amendment must preserve the verified funded parent and metadata.");
            material["amendment_scope"] = paired ? PairedCredentialRotationScope : CredentialRotationScope;
            material["credential_rotation_proof"] = githubCredentialProof.DeepClone();
        }
        var identity = PlanningGraphCompiler.Fingerprint(material.ToJsonString());
        if (expectedIdentity is not null && expectedIdentity != identity)
            throw new PlanningConflictException("The proposed amendment changed after its concrete preview; no configuration was written.");
        var authorizationKey = "configuration-authorization:" + PlanningGraphCompiler.Fingerprint(authorization);
        var priorAuthorization = await LoadAsync("planning-evaluation-configuration", authorizationKey, ct);
        if (priorAuthorization is not null && priorAuthorization["configuration_id"]?.ToString() != identity)
            throw new PlanningConflictException("This authorization already identifies a different immutable configuration amendment.");
        var saved = await LoadAsync("planning-evaluation-configuration", "configuration:" + identity, ct);
        if (saved is not null && !JsonNode.DeepEquals(saved, material))
            throw new PlanningConflictException("The registered configuration amendment conflicts with its exact identity.");
        if (apply)
        {
            // Write the authorization first: interrupted registration cannot later
            // reuse it for a different model. Repeating the exact operation is safe.
            if (priorAuthorization is null) await SaveAsync("planning-evaluation-configuration", authorizationKey,
                new() { ["configuration_id"] = identity }, ct);
            if (saved is null) await SaveAsync("planning-evaluation-configuration", "configuration:" + identity, material, ct);
        }
        return new() { ["configuration_id"] = identity, ["material"] = material,
            ["applied"] = apply, ["ceiling_eur"] = await CostCeilingAsync(ct) };
    }

    internal async Task SelectConfigurationAsync(string identity, JsonObject configuration, string hostHash, CancellationToken ct)
    {
        var selection = await CheckConfigurationSelectionAsync(identity, configuration, hostHash, ct);
        if (!selection.Accepted)
        {
            var error = new PlanningConflictException("The selected campaign configuration is missing, changed or does not match this deployment. Failed checks: " +
                string.Join(", ", selection.Failures) + ".", "campaign_configuration_mismatch");
            error.Data["gnougo.campaign_configuration_selection"] = selection.ToJson();
            throw error;
        }
        ConfigurationId = identity;
    }

    // Read-only diagnosis uses the exact same predicates as selection; no historical hash is rebuilt from current defaults.
    internal async Task<ConfigurationSelection> CheckConfigurationSelectionAsync(string identity, JsonObject configuration, string hostHash, CancellationToken ct)
    {
        var saved = await LoadAsync("planning-evaluation-configuration", "configuration:" + identity, ct);
        if (saved is null) return new(false, null, null, null, null);
        var authorization = saved["authorization"]?.ToString();
        var binding = authorization is null ? null : await LoadAsync("planning-evaluation-configuration", "configuration-authorization:" +
            PlanningGraphCompiler.Fingerprint(authorization), ct);
        return new(true, identity == PlanningGraphCompiler.Fingerprint(saved.ToJsonString()),
            JsonNode.DeepEquals(saved["configuration"], configuration), saved["host_configuration_hash"]?.ToString() == hostHash,
            binding?["configuration_id"]?.ToString() == identity);
    }

    internal sealed record ConfigurationSelection(bool RecordExists, bool? MaterialHashMatches, bool? ConfigurationMatches,
        bool? HostFingerprintMatches, bool? AuthorizationBindingMatches)
    {
        internal bool Accepted => RecordExists && MaterialHashMatches == true && ConfigurationMatches == true &&
            HostFingerprintMatches == true && AuthorizationBindingMatches == true;
        internal string[] Failures => new (string Name, bool? Value)[] {
            ("configuration_exists", RecordExists), ("material_hash_matches", MaterialHashMatches),
            ("configuration_matches", ConfigurationMatches), ("host_fingerprint_matches", HostFingerprintMatches),
            ("authorization_binding_matches", AuthorizationBindingMatches) }.Where(check => check.Value == false).Select(check => check.Name).ToArray();
        internal JsonObject ToJson() => new() { ["accepted"] = Accepted, ["configuration_exists"] = RecordExists,
            ["material_hash_matches"] = MaterialHashMatches, ["configuration_matches"] = ConfigurationMatches,
            ["host_fingerprint_matches"] = HostFingerprintMatches, ["authorization_binding_matches"] = AuthorizationBindingMatches,
            ["failed_checks"] = new JsonArray(Failures.Select(name => (JsonNode?)JsonValue.Create(name)).ToArray()) };
    }

    internal static JsonArray ConfigurationDifferences(JsonObject? previous, JsonObject current)
    {
        var result = new JsonArray();
        if (previous is null) return result; // No historical values are inferred from today's defaults.
        Compare(previous, current, "");
        return result;

        void Compare(JsonObject before, JsonObject after, string path)
        {
            foreach (var key in before.Select(p => p.Key).Union(after.Select(p => p.Key), StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                var field = path + key;
                if (JsonNode.DeepEquals(before[key], after[key]) && before.ContainsKey(key) == after.ContainsKey(key)) continue;
                if (field == "request_policy" && before[key] is JsonObject left && after[key] is JsonObject right)
                { Compare(left, right, field + "."); continue; }
                var visible = field is "provider" or "model" or "reasoning" or "max_input_tokens" or "max_output_tokens" or "max_calls" or "max_repairs" or "cost_ceiling_eur" or
                    "request_policy.BillingServiceTier" or "request_policy.BillingRegionalProcessing" or "request_policy.BillingCacheRetention" or
                    "request_policy.BackgroundProtocol" or "request_policy.UnspecifiedOutputTokens" or "request_policy.DefaultMaxOutputTokens" or "request_policy.MaxOutputTokensCap";
                JsonNode? Value(JsonNode? node) => node is null ? null : visible ? node.DeepClone() : JsonValue.Create(PlanningGraphCompiler.Fingerprint(node.ToJsonString()));
                result.Add(new JsonObject { ["field"] = field, ["previous_present"] = before.ContainsKey(key), ["current_present"] = after.ContainsKey(key),
                    ["previous"] = Value(before[key]), ["current"] = Value(after[key]), ["representation"] = visible ? "configuration_value" : "sha256; value withheld" });
            }
        }
    }
    internal async Task<decimal> CostCeilingAsync(CancellationToken ct = default)
        => (await LoadAsync("planning-evaluation-configuration", "spending-authorization", ct))?["ceiling_eur"]?.GetValue<decimal>() ?? 50m;

    // Explicit operator action under the campaign lease; never resets usage or changes issued manifests.
    internal async Task<JsonObject> ExtendBudgetAsync(decimal expected, decimal ceiling, string authorization, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(authorization);
        var saved = await LoadAsync("planning-evaluation-configuration", "spending-authorization", ct)
            ?? new JsonObject { ["history"] = new JsonArray() };
        var matching = saved["history"]!.AsArray().Where(entry => entry?["authorization"]?.ToString() == authorization).ToArray();
        if (matching.Length > 0)
        {
            if (matching.Length != 1 || matching[0]!["previous_ceiling_eur"]?.GetValue<decimal>() != expected ||
                matching[0]!["ceiling_eur"]?.GetValue<decimal>() != ceiling || await CostCeilingAsync(ct) < ceiling)
                throw new InvalidOperationException("The authorization already identifies a conflicting budget extension.");
            return saved;
        }
        if (expected != await CostCeilingAsync(ct) || ceiling <= expected)
            throw new InvalidOperationException("The budget extension must identify the current ceiling and explicitly increase it.");
        await RequireOpenSpendingAsync(ct);
        saved["history"]!.AsArray().Add(new JsonObject { ["previous_ceiling_eur"] = expected, ["ceiling_eur"] = ceiling,
            ["authorization"] = authorization, ["authorized_at"] = DateTimeOffset.UtcNow.ToString("O"),
            ["accounting_before"] = await BenchmarkHttpJournal.AccountingAsync(this, ct: ct) });
        saved["ceiling_eur"] = ceiling;
        await SaveAsync("planning-evaluation-configuration", "spending-authorization", saved, ct);
        return saved;
    }
    internal async Task<JsonObject> RetainUndispatchedBudgetRefusalAsync(string id, bool apply, CancellationToken ct)
    {
        var request = await LoadAsync("planning-evaluation-requests", id, ct);
        var failure = await LoadAsync("planning-evaluation-failures", id, ct);
        var journal = await LoadAsync(BenchmarkHttpJournal.Collection, id, ct);
        var denial = failure?["budget_refusal"];
        var policy = journal?["effective_transport_policy"] as JsonObject;
        var transport = journal?["transport"];
        if (request is null || request["clientRequestId"]?.ToString() != id || policy is null ||
            !BenchmarkHttpJournal.IsRuntimePolicy(policy) ||
            journal!["effective_transport_policy_hash"]?.ToString() != PlanningGraphCompiler.Fingerprint(policy.ToJsonString()) ||
            policy["request_hash"]?.ToString() != PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(
                request.Deserialize(PlanningJsonContext.Default.LLMRequest), PlanningJsonContext.Default.LLMRequest)) ||
            failure?["stage"]?.ToString() != "dispatch" || failure["previous_failures"] is not null ||
            denial?["request_id"]?.ToString() != id || denial["scope"]?.ToString() != "campaign_llm_budget" ||
            denial["origin"]?.ToString() != "captured_campaign_ceiling" || denial["limit_kind"]?.ToString() != "estimated_cost" ||
            denial["dispatch_status"]?.ToString() != "not_started" || denial["attempt_dispatch_status"]?.ToString() != "not_started" ||
            denial["denied_attempt_number"]?.GetValue<int>() != 1 || transport?["Attempts"] is not JsonArray { Count: 0 } ||
            transport["RequestBody"] is not null || journal["usage"] is not null ||
            await LoadAsync("planning-evaluation-receipts", id, ct) is not null)
            throw AdmissionFailure("unproven_zero_attempt_budget_refusal");
        var proof = new JsonObject { ["reason"] = "first_physical_attempt_refused_by_campaign_ceiling", ["outcome"] = "not_dispatched",
            ["request_hash"] = policy["request_hash"]!.DeepClone(), ["physical_attempts"] = 0,
            ["failure_hash"] = PlanningGraphCompiler.Fingerprint(failure.ToJsonString()),
            ["http_journal_hash"] = PlanningGraphCompiler.Fingerprint(journal.ToJsonString()), ["request_id"] = id };
        if (await LoadAsync("planning-evaluation-closures", id, ct) is { } existing)
        {
            if (!JsonNode.DeepEquals(existing, proof)) throw AdmissionFailure("existing_closure_differs");
            return existing;
        }
        if (apply) await SaveAsync("planning-evaluation-closures", id, proof, ct);
        return proof;
    }

    internal Task<bool> HasUncertainRequestAsync(CancellationToken ct) => HasUncertainRequestAsync(null, ct);

    private async Task<bool> HasUncertainRequestAsync(string? recoverableKey, CancellationToken ct)
    {
        using var inspection = LiveStageTiming.Source.StartActivity("verify_dispatch_evidence");
        const string receipts = "planning-evaluation-receipts";
        const string closures = "planning-evaluation-closures";
        var requests = await OwnedKeysAsync("planning-evaluation-requests", ct);
        if (requests.Count == 0) return false;
        if (records is not IKeyVaultRecordReader reader)
        {
            foreach (var key in requests)
                if (await records.GetAsync(receipts, "benchmark", key, Author, ct) is null &&
                    await records.GetAsync(closures, "benchmark", key, Author, ct) is null && key != recoverableKey)
                    return true;
            return false;
        }

        var prefix = Id + ":";
        var receiptMetadata = (await OwnedMetadataAsync(reader, receipts, prefix, ct)).ToDictionary(row => row.Key, StringComparer.Ordinal);
        var closureMetadata = (await OwnedMetadataAsync(reader, closures, prefix, ct)).ToDictionary(row => row.Key, StringComparer.Ordinal);
        foreach (var key in requests)
        {
            ct.ThrowIfCancellationRequested();
            if (receiptMetadata.TryGetValue(key, out var receipt))
                await VerifyDispatchEvidenceAsync(receipts, receipt, ct);
            else if (closureMetadata.TryGetValue(key, out var closure))
                await VerifyDispatchEvidenceAsync(closures, closure, ct);
            else if (key != recoverableKey)
                return true;
        }
        return false;
    }

    private async Task VerifyDispatchEvidenceAsync(string collection, KeyVaultRecordMetadata revision, CancellationToken ct)
    {
        var key = (collection, revision.Key);
        if (_verifiedDispatchEvidence.TryGetValue(key, out var verified) && verified == revision) return;
        await ReadVerifiedOwnedRecordAsync(collection, revision, ct);
        if (CanReuseVerifiedRead(revision)) _verifiedDispatchEvidence[key] = revision;
    }
    // A terminal schema rejection proves no generation started. Retain the failure
    // and HTTP receipt; this closes redispatch, never invents a model response.
    internal async Task RetainSchemaRejectionAsync(string requestId, CancellationToken ct)
    {
        if (await LoadAsync("planning-evaluation-closures", requestId, ct) is not null) return;
        var failure = await LoadAsync("planning-evaluation-failures", requestId, ct);
        var journal = await LoadAsync(BenchmarkHttpJournal.Collection, requestId, ct);
        var request = await LoadAsync("planning-evaluation-requests", requestId, ct);
        if (failure?["status_code"]?.GetValue<int>() != 400 ||
            request is null || request["clientRequestId"]?.ToString() != requestId || journal?["transport"]?["Attempts"] is not JsonArray { Count: > 0 } attempts ||
            attempts.Any(a => a?["Status"]?.GetValue<int>() != 400) ||
            journal["usage"] is not null ||
            failure["safe_provider_code"]?.ToString() != "invalid_json_schema" && !HasCodeLessSchemaRejection(request, failure, attempts) ||
            await LoadAsync("planning-evaluation-receipts", requestId, ct) is not null)
            throw new InvalidOperationException("Only a verified terminal schema rejection can be closed here.");
        await SaveAsync("planning-evaluation-closures", requestId, new()
        {
            ["reason"] = "provider_schema_rejected", ["outcome"] = "failed", ["retained_at"] = DateTimeOffset.UtcNow.ToString("O"),
            ["request_hash"] = PlanningGraphCompiler.Fingerprint(request.ToJsonString()),
            ["http_journal_hash"] = PlanningGraphCompiler.Fingerprint(journal.ToJsonString()),
            ["failure_hash"] = PlanningGraphCompiler.Fingerprint(failure.ToJsonString()),
            ["verification"] = failure["safe_provider_code"]?.ToString() == "invalid_json_schema"
                ? "safe_provider_code" : "retained_response_format_schema_error"
        }, ct);
        StopReason = null;
    }
    private static bool HasCodeLessSchemaRejection(JsonObject request, JsonObject failure, JsonArray attempts)
    {
        // Some OpenAI-compatible responses omit the machine code. Accept only the
        // exact structured-format schema-error envelope retained by the transport.
        // The transport owns the response-format name "output"; business/model
        // content or an ordinary invalid_request_error never establishes rejection.
        if (request["structuredOutputSchema"] is not JsonObject || request["structuredOutputStrict"]?.GetValue<bool>() != true ||
            failure["safe_provider_code"] is not null || failure["stage"]?.ToString() != "dispatch" ||
            failure["kind"]?.ToString() != "InvalidRequest" || failure["retryable"]?.GetValue<bool>() != false ||
            attempts.Count != 1 || failure["attempt_count"]?.GetValue<int>() != 1 ||
            attempts[0]?["Body"] is not JsonValue bodyValue || !bodyValue.TryGetValue<string>(out var body) ||
            body is null || body.Length > 65_536) return false;
        try
        {
            if (JsonNode.Parse(body)?["error"] is not JsonObject error ||
                error["type"]?.ToString() != "invalid_request_error" || error["param"]?.ToString() != "response_format" ||
                !error.ContainsKey("code") || error["code"] is not null ||
                error["message"] is not JsonValue messageValue || !messageValue.TryGetValue<string>(out var message) || message is null) return false;
            const string prefix = "Invalid schema for response_format 'output': ";
            return message.StartsWith(prefix, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(message[prefix.Length..]);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException) { return false; }
    }
    // Read-only audit of a permanently closed admission denial. Zero attempts is
    // proof of no dispatch because the HTTP layer persists intent before sending.
    // A timeout, missing journal, changed record or any admitted attempt is ineligible.
    internal async Task<JsonObject?> AuditAdmissionDenialAsync(string runKey, JsonObject run, CancellationToken ct = default)
    {
        if (run["result"]?["termination_reason"]?.ToString() != "session_http_budget" ||
            run["result"]?["execution_correct"]?.GetValue<bool>() != false ||
            run["session"]?["pendingCall"]?["id"]?.ToString() is not { } requestId) return null;
        var closure = await LoadAsync("planning-evaluation-closures", requestId, ct);
        var request = await LoadAsync("planning-evaluation-requests", requestId, ct);
        var journal = await LoadAsync(BenchmarkHttpJournal.Collection, requestId, ct);
        var failure = await LoadAsync("planning-evaluation-failures", requestId, ct);
        if (closure?["reason"]?.ToString() != "session_http_attempts_exhausted" ||
            closure["run_key"]?.ToString() != runKey || request is null ||
            closure["run_hash"]?.ToString() != PlanningGraphCompiler.Fingerprint(run.ToJsonString()) ||
            closure["request_hash"]?.ToString() != PlanningGraphCompiler.Fingerprint(request.ToJsonString()) ||
            journal?["transport"]?["Attempts"] is not JsonArray { Count: 0 } || journal["usage"] is not null ||
            failure?["stage"]?.ToString() != "dispatch" ||
            run["usage_receipts"]?[requestId]?["transport_attempts"]?.GetValue<int>() != 0 ||
            await LoadAsync("planning-evaluation-receipts", requestId, ct) is not null) return null;
        var accounting = await BenchmarkHttpJournal.AccountingAsync(this, requestId, ct: ct);
        if (accounting["session_calls"]?.GetValue<long>() != 8 || closure["accounting_at_closure"]?["session_calls"]?.GetValue<long>() != 8) return null;
        var usage = run["usage_receipts"]!.AsObject();
        if (usage.Count != run["session"]?["modelCalls"]?.GetValue<int>() ||
            usage.Any(p => p.Value?["transport_attempts"]?.GetValue<int>() is not >= 0) ||
            usage.Sum(p => p.Value!["transport_attempts"]!.GetValue<int>()) != 8) return null;
        return new()
        {
            ["run_key"] = runKey, ["request_id"] = requestId, ["reason"] = "closed_request_never_admitted_to_http",
            ["original_run_hash"] = closure["run_hash"]!.DeepClone(), ["request_hash"] = closure["request_hash"]!.DeepClone(),
            ["http_journal_hash"] = PlanningGraphCompiler.Fingerprint(journal.ToJsonString()),
            ["failure_hash"] = PlanningGraphCompiler.Fingerprint(failure.ToJsonString()),
            ["closure_hash"] = PlanningGraphCompiler.Fingerprint(closure.ToJsonString()),
            ["admitted_request_attempts"] = 0, ["session_attempts"] = 8,
            ["original_result"] = run["result"]!.DeepClone()
        };
    }
    // Read-only proof for a closed exhausted session whose unknown attempts retain full reservations.
    // This establishes bounds, not completed usage or a successful outcome.
    internal async Task<JsonObject?> AuditClosedHttpSessionAsync(string runKey, JsonObject run, CancellationToken ct = default)
    {
        if (run["result"]?["termination_reason"]?.ToString() != "session_http_budget" || run["result"]?["execution_correct"]?.GetValue<bool>() != false ||
            run["session"]?["pendingCall"]?["id"]?.ToString() is not { } pending || run["session"]?["request"]?["sessionId"]?.ToString() is not { } session) return null;
        var closure = await LoadAsync("planning-evaluation-closures", pending, ct);
        if (closure?["reason"]?.ToString() != "session_http_attempts_exhausted" || closure["run_key"]?.ToString() != runKey ||
            closure["run_hash"]?.ToString() != PlanningGraphCompiler.Fingerprint(run.ToJsonString()) || closure["accounting_at_closure"]?["session_calls"]?.GetValue<long>() != 8) return null;
        if (run["usage_receipts"] is not JsonObject receipts) return null;
        var keys = receipts.Select(p => p.Key).Append(pending).Distinct(StringComparer.Ordinal).ToArray();
        if (keys.Length != run["session"]?["modelCalls"]?.GetValue<int>() || keys.Any(k => !k.StartsWith(session + ":", StringComparison.Ordinal))) return null;
        var hashes = new JsonObject(); var journals = new List<JsonObject>();
        foreach (var key in keys)
        {
            var request = await LoadAsync("planning-evaluation-requests", key, ct);
            var journal = await LoadAsync(BenchmarkHttpJournal.Collection, key, ct);
            if (request?["clientRequestId"]?.ToString() != key || journal is null ||
                key == pending && closure["request_hash"]?.ToString() != PlanningGraphCompiler.Fingerprint(request.ToJsonString())) return null;
            hashes[key] = PlanningGraphCompiler.Fingerprint(journal.ToJsonString()); journals.Add(journal);
        }
        var measurement = PlanningBenchmarkMeasurements.ClosedHttpUsage(journals, 8);
        if (measurement is null) return null;
        var accounting = await BenchmarkHttpJournal.AccountingAsync(this, pending, ct: ct);
        if (accounting["session_calls"]?.GetValue<long>() != 8 || accounting["cost_upper_bound_eur"]?.GetValue<decimal>() is not <= 50m) return null;
        return new() { ["run_key"] = runKey, ["reason"] = "closed_session_with_conservative_http_reservations", ["original_run_hash"] = closure["run_hash"]!.DeepClone(),
            ["closure_hash"] = PlanningGraphCompiler.Fingerprint(closure.ToJsonString()), ["http_journal_hashes"] = hashes,
            ["original_result"] = run["result"]!.DeepClone(), ["audited_usage"] = measurement };
    }
    internal async Task<JsonObject> InspectAsync(CancellationToken ct = default)
    {
        var keys = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        using var digest = new EvidenceDigest(ct);
        LLMUsageBudgetSnapshot? snapshot = null;
        // The exact budget sorts before the other collections in the legacy hash.
        if (await records.GetAsync("planning-evaluation-budgets", "benchmark", Id, Author, ct) is { } ownedBudget)
        {
            if (ownedBudget.Key != Id || ownedBudget.Collection != "planning-evaluation-budgets" || ownedBudget.TenantId != "benchmark")
                throw AdmissionFailure("campaign_record_owner_mismatch");
            snapshot = JsonSerializer.Deserialize(ownedBudget.Value, PlanningJsonContext.Default.LLMUsageBudgetSnapshot);
            digest.Append(ownedBudget);
        }
        foreach (var name in new[] { "requests", "receipts", "failures", "runs", "summaries", "configuration", "http-attempts", "closures" }.Order(StringComparer.Ordinal))
        {
            var collection = "planning-evaluation-" + name;
            var ownedKeys = await OwnedKeysAsync(collection, ct);
            keys[name] = ownedKeys;
            foreach (var key in ownedKeys.Order(StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                var row = await records.GetAsync(collection, "benchmark", key, Author, ct) ?? throw AdmissionFailure("campaign_record_unavailable");
                if (row.Key != key || row.Collection != collection || row.TenantId != "benchmark") throw AdmissionFailure("campaign_record_owner_mismatch");
                digest.Append(row);
            }
        }
        var receipts = keys["receipts"].ToHashSet(StringComparer.Ordinal);
        var missing = keys["requests"].Where(key => !receipts.Contains(key)).ToArray();
        return new() { ["campaign"] = Id, ["reserved_requests"] = keys["requests"].Count, ["completed_receipts"] = keys["receipts"].Count,
            ["uncertain_requests"] = new JsonArray(missing.Select(key => (JsonNode)JsonValue.Create(key[(Id.Length + 1)..])).ToArray()),
            ["retained_inconclusive_requests"] = new JsonArray(keys["closures"].Select(key => (JsonNode)JsonValue.Create(key[(Id.Length + 1)..])).ToArray()),
            ["transport_accounting"] = await BenchmarkHttpJournal.AccountingAsync(this, ct: ct), ["cost_ceiling_eur"] = await CostCeilingAsync(ct),
            ["recorded_failures"] = keys["failures"].Count,
            ["known_budget_cost"] = snapshot?.EstimatedCost, ["budget_currency"] = snapshot?.EstimatedCostCurrency,
            ["known_input_tokens"] = snapshot?.InputTokens, ["known_output_tokens"] = snapshot?.OutputTokens,
            ["completion_receipts_complete"] = missing.Length == 0,
            ["evidence_hash"] = digest.Finish() };
    }

    // Same UTF-8 JSON-array rows and separating newlines as the retained recipe,
    // without a joined string, escaped payload copy or campaign-wide payload list.
    internal sealed class EvidenceDigest(CancellationToken ct = default) : TextWriter
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly Encoder _encoder = Encoding.UTF8.GetEncoder();
        private readonly byte[] _buffer = new byte[8192];
        private bool _hasRecords;
        private bool _finished;
        public override Encoding Encoding => Encoding.UTF8;
        internal void Append(KeyVaultRecordValue row)
        {
            if (_finished) throw new InvalidOperationException("Evidence digest is already complete.");
            ct.ThrowIfCancellationRequested();
            if (_hasRecords) Write('\n');
            _hasRecords = true;
            Write('['); Field(row.Collection); Write(','); Field(row.Key); Write(','); Field(row.Value); Write(']');
        }
        private void Field(string value)
        {
            Write('"'); JavaScriptEncoder.Default.Encode(this, value); Write('"');
        }
        public override void Write(char value)
        {
            Span<char> single = stackalloc char[1] { value };
            Write(single);
        }
        public override void Write(string? value) { if (value is not null) Write(value.AsSpan()); }
        public override void Write(char[] buffer, int index, int count) => Write(buffer.AsSpan(index, count));
        public override void Write(ReadOnlySpan<char> value)
        {
            if (_finished) throw new InvalidOperationException("Evidence digest is already complete.");
            while (!value.IsEmpty)
            {
                ct.ThrowIfCancellationRequested();
                _encoder.Convert(value, _buffer, false, out var read, out var written, out _);
                _hash.AppendData(_buffer.AsSpan(0, written));
                value = value[read..];
            }
        }
        internal string Finish()
        {
            if (_finished) throw new InvalidOperationException("Evidence digest is already complete.");
            ct.ThrowIfCancellationRequested();
            bool complete;
            do
            {
                _encoder.Convert(ReadOnlySpan<char>.Empty, _buffer, true, out _, out var written, out complete);
                _hash.AppendData(_buffer.AsSpan(0, written));
            } while (!complete);
            _finished = true;
            return Convert.ToHexStringLower(_hash.GetHashAndReset());
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) _hash.Dispose();
            base.Dispose(disposing);
        }
    }
    internal static PlanningSession ReadCurrentSession(JsonNode? payload)
    {
        if (payload?["schemaVersion"]?.GetValue<int>() != 11)
            throw new InvalidOperationException("The retained planning session uses a retired internal format. Start a fresh run; its records and accounting are unchanged.");
        var tenant = payload["request"]?["tenantId"]?.ToString();
        var id = payload["request"]?["sessionId"]?.ToString();
        if (tenant != "benchmark" || string.IsNullOrWhiteSpace(id)) throw new InvalidOperationException("The benchmark session ownership is invalid.");
        return PlanningSessionStorage.Read(payload.ToJsonString(), tenant, id);
    }

    private sealed class ReplayReceipt(LLMRequest original, LLMResponse response) : ILLMClient
    {
        private readonly string _request = JsonSerializer.Serialize(original, PlanningJsonContext.Default.LLMRequest);
        private bool _used;
        internal bool Used => _used;
        public Task<LLMResponse> CallAsync(LLMRequest request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (_used || JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest) != _request)
                throw new InvalidOperationException("Receipt recovery accepts the exact issued request once; no provider exists.");
            _used = true;
            return Task.FromResult(JsonSerializer.Deserialize(JsonSerializer.Serialize(response, PlanningJsonContext.Default.LLMResponse), PlanningJsonContext.Default.LLMResponse)!);
        }
    }

    // Consuming an immutable completed receipt is not a provider dispatch. Keep
    // deterministic validation in the ordinary runtime without asking today's
    // provider metadata to read yesterday's response or fabricating capabilities.
    private sealed class ReceiptOnlyRuntime(IPlanningRuntime validation, ReplayReceipt receipt, string expectedPurpose) : IPlanningRuntime
    {
        public ICapabilityCatalog Capabilities => validation.Capabilities;
        public Task<PlanningCatalog> DiscoverAsync(PlanningRequest request, CancellationToken ct) =>
            throw new InvalidOperationException("Receipt recovery cannot perform discovery.");
        public Task<LLMResponse> CallAsync(LLMRequest request, string purpose, CancellationToken ct) => purpose == expectedPurpose
            ? receipt.CallAsync(request, ct)
            : throw new InvalidOperationException("Receipt recovery cannot change the reserved call purpose.");
        public Task<IReadOnlyList<PlanningDiagnostic>> ValidateAsync(PlanningArtifactValidationRequest request, CancellationToken ct) => validation.ValidateAsync(request, ct);
        public Task<IReadOnlyList<PlanningDiagnostic>> ValidateCatalogAsync(PlanningCatalog catalog, CancellationToken ct) => validation.ValidateCatalogAsync(catalog, ct);
        public Task CheckpointAsync(PlanningSession state, CancellationToken ct) => validation.CheckpointAsync(state, ct);
    }

    // Operator-only receipt recovery under the existing campaign lease. No provider,
    // MCP transport or fresh discovery is configured; frozen live manifests stay intact.
    internal async Task<JsonObject> RecoverPendingReceiptAsync(string label, long expectedRevision, string requestId,
        long interruptedMilliseconds, string recoverySource, bool apply, CancellationToken ct)
    {
        await RequireRunNotRetainedAsync(label, ct);
        ArgumentException.ThrowIfNullOrWhiteSpace(recoverySource);
        if (interruptedMilliseconds < 0) throw new ArgumentOutOfRangeException(nameof(interruptedMilliseconds));
        var runKey = "run:" + label;
        var run = await LoadAsync(SchemaPortabilityCampaign.Collection, runKey, ct) ?? throw new InvalidOperationException("No retained run.");
        var originalHash = PlanningGraphCompiler.Fingerprint(run.ToJsonString());
        var state = ReadCurrentSession(run["session"]);
        if (run["execution_started"] is not null || state.SchemaVersion != 11 ||
            state.Request.TenantId != "benchmark" || state.Request.SessionId != label || state.Revision != expectedRevision ||
            state.Status != PlanningStatus.Generating || state.PendingCall?.Id != requestId || state.PendingCall.Request.ClientRequestId != requestId ||
            !requestId.StartsWith(label + ":", StringComparison.Ordinal) || state.Catalog is null ||
            run["receipt_recoveries"] is JsonArray history && history.Any(r => r?["request_id"]?.ToString() == requestId))
            throw new InvalidOperationException("Receipt recovery requires the exact unexecuted tenant/session/revision and pending request.");
        if (await LoadAsync("planning-evaluation-closures", requestId, ct) is not null)
            throw new InvalidOperationException("An inconclusive request cannot be recovered here.");
        var original = state.PendingCall.Request;
        var reserved = await LoadAsync("planning-evaluation-requests", requestId, ct);
        if (original.StructuredOutputSchema is null || reserved is null ||
            !JsonNode.DeepEquals(reserved, JsonSerializer.SerializeToNode(original, PlanningJsonContext.Default.LLMRequest)))
            throw new InvalidOperationException("The original reserved request/schema does not match the pending request.");
        var receipt = await LoadAsync("planning-evaluation-receipts", requestId, ct) ?? throw new InvalidOperationException("No committed completion receipt; no dispatch is permitted.");
        var response = receipt.Deserialize(PlanningJsonContext.Default.LLMResponse)!;
        var proposal = response.Json ?? JsonNode.Parse(response.Text);
        if (proposal is not JsonObject || proposal["discoveryRequests"] is not null)
            throw new InvalidOperationException("Receipt-only recovery cannot perform discovery or other external work.");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var schemaFindings = PlanningContractValidation.ValidateInstanceFindings(proposal, original.StructuredOutputSchema);
        var validationMilliseconds = clock.Elapsed.TotalMilliseconds;
        var priorMilliseconds = run["result"]?["planning_ms"]?.GetValue<long>() ?? throw new InvalidOperationException("Missing elapsed accounting.");
        var elapsedBefore = Math.Max(priorMilliseconds, state.ActiveMilliseconds) + interruptedMilliseconds;
        var remaining = PlanningBenchmarkMeasurements.RemainingPlanningTime(state, priorMilliseconds, interruptedMilliseconds);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(remaining);
        var client = new ReplayReceipt(original, response);
        state.ActiveMilliseconds += interruptedMilliseconds;
        var acceptedRequirements = JsonSerializer.SerializeToNode(state.Construction?.Candidate is not null
            ? PlanningCompactConstruction.CandidateRequirements(state) : state.Requirements,
            PlanningJsonContext.Default.PlanningRequirements);
        PlanningSession? checkpoint = null;
        var validation = new WorkflowPlanningRuntime(new WorkflowEngine(), (s, _) =>
        {
            var violations = new List<string>();
            if (!client.Used) violations.Add("receipt_not_consumed");
            if (checkpoint is not null) violations.Add("duplicate_final_checkpoint");
            if (s.Revision != expectedRevision && s.Revision != expectedRevision + 1) violations.Add("revision");
            if (s.PendingCall is not null) violations.Add("new_pending_request");
            if (s.ModelCalls != state.ModelCalls || s.ReplanAttempts != state.ReplanAttempts) violations.Add("accounting");
            if (!JsonNode.DeepEquals(JsonSerializer.SerializeToNode(s.Request, PlanningJsonContext.Default.PlanningRequest), run["session"]?["request"])) violations.Add("request");
            var requirements = JsonSerializer.SerializeToNode(s.Requirements, PlanningJsonContext.Default.PlanningRequirements);
            if (!JsonNode.DeepEquals(requirements, run["session"]?["requirements"]) && !JsonNode.DeepEquals(requirements, acceptedRequirements)) violations.Add("requirements");
            if (violations.Count > 0)
                throw new InvalidOperationException("Receipt recovery changed frozen authority: " + string.Join(", ", violations) + ".");
            // Acceptance may checkpoint the verified fragment before Advance
            // publishes its one new revision. Stage those checkpoints locally;
            // the frozen run remains unchanged until the final atomic write.
            if (s.Revision == expectedRevision + 1) checkpoint = s;
            return Task.CompletedTask;
        });
        var runtime = new ReceiptOnlyRuntime(validation, client, state.PendingCall.Purpose);
        var recovered = await new HybridWorkflowPlanner().AdvanceAsync(state, new() { ExpectedRevision = expectedRevision }, runtime, deadline.Token);
        if (checkpoint != recovered) throw new InvalidOperationException("No verified receipt checkpoint was produced.");
        if (recovered.Status == PlanningStatus.FinalReview) PlanningArtifactApproval.Verify(recovered);
        var audit = new JsonObject { ["request_id"] = requestId, ["original_run_hash"] = originalHash,
            ["original_source"] = run["source"]?.DeepClone(), ["validator_source"] = recoverySource,
            ["request_hash"] = PlanningGraphCompiler.Fingerprint(reserved.ToJsonString()),
            ["schema_hash"] = PlanningGraphCompiler.Fingerprint(original.StructuredOutputSchema.ToJsonString()),
            ["receipt_hash"] = PlanningGraphCompiler.Fingerprint(receipt.ToJsonString()),
            ["interrupted_ms"] = interruptedMilliseconds, ["schema_validation_ms"] = validationMilliseconds,
            ["schema_findings"] = new JsonArray(schemaFindings.Select(f => (JsonNode)new JsonObject
                { ["path"] = f.InstancePointer, ["rule"] = f.Rule, ["message"] = f.Message }).ToArray()),
            ["recovery_ms"] = clock.ElapsedMilliseconds, ["new_model_calls"] = 0, ["applied"] = apply,
            ["revision"] = recovered.Revision, ["status"] = recovered.Status,
            ["accounting"] = await LiveCampaignEvidence.AccountingAsync(this, label),
            ["diagnostics"] = JsonSerializer.SerializeToNode(recovered.Diagnostics, PlanningJsonContext.Default.ListPlanningDiagnostic) };
        if (!apply) return audit;
        if (await LoadAsync(SchemaPortabilityCampaign.Collection, runKey, ct) is not { } current ||
            PlanningGraphCompiler.Fingerprint(current.ToJsonString()) != originalHash)
            throw new InvalidOperationException("The saved run changed before receipt checkpoint publication.");
        audit["session_before"] = run["session"]!.DeepClone(); audit["result_before"] = run["result"]!.DeepClone();
        audit["applied_at"] = DateTimeOffset.UtcNow.ToString("O");
        run["receipt_recoveries"] ??= new JsonArray(); run["receipt_recoveries"]!.AsArray().Add(audit.DeepClone());
        run["session"] = JsonSerializer.SerializeToNode(recovered, PlanningJsonContext.Default.PlanningSession);
        run["artifact_hash"] = recovered.Yaml is null ? null : recovered.ComputeArtifactHash();
        run["result"]!["status"] = recovered.Status;
        run["result"]!["calls"] = recovered.ModelCalls; run["result"]!["repairs"] = recovered.ReplanAttempts;
        run["result"]!["planning_ms"] = (long)Math.Ceiling(elapsedBefore + clock.Elapsed.TotalMilliseconds);
        run["result"]!["diagnostics"] = audit["diagnostics"]!.DeepClone();
        run["result"]!["accounting"] = audit["accounting"]!.DeepClone();
        await SaveAsync(SchemaPortabilityCampaign.Collection, runKey, run, ct);
        audit.Remove("session_before"); audit.Remove("result_before");
        return audit;
    }
    internal async Task<LLMResponse> CallAsync(LLMRequest request, Func<CancellationToken, Task> preflight, Func<CancellationToken, Task<LLMResponse>> dispatch, CancellationToken ct, bool allowHttpRecovery = false, PlanningSession? planningOwner = null)
    {
        var key = request.ClientRequestId ?? throw new InvalidOperationException("A reserved request identity is required.");
        await RequireRunNotRetainedAsync(key.Split(':')[0], ct);
        if (await LoadAsync("planning-evaluation-closures", key, ct) is not null) throw new InvalidOperationException("This request is permanently retained as inconclusive and cannot be dispatched again.");
        if (await LoadAsync("planning-evaluation-receipts", key, ct) is { } receipt)
            return JsonSerializer.Deserialize(receipt, PlanningJsonContext.Default.LLMResponse)!;
        await RequireOpenSpendingAsync(ct);
        _ = await FreshAllocationAsync(ct);
        var requestHash = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(request, PlanningJsonContext.Default.LLMRequest));
        if (await LoadAsync("planning-evaluation-failures", key, ct) is { } denied && denied["dispatch_status"]?.ToString() == "not_started")
        {
            if (denied["request_hash"]?.ToString() != requestHash) throw new InvalidOperationException("The rejected request identity changed.");
            throw AdmissionFailure(denied["reason"]!.ToString());
        }
        var reserved = await LoadAsync("planning-evaluation-requests", key, ct);
        if (reserved is not null && !JsonNode.DeepEquals(reserved, JsonSerializer.SerializeToNode(request, PlanningJsonContext.Default.LLMRequest)))
            throw new InvalidOperationException("The reserved request changed.");
        var recoveryJournal = allowHttpRecovery ? await LoadAsync(BenchmarkHttpJournal.Collection, key, ct) : null;
        var resumable = recoveryJournal is not null && (!PlanningBenchmarkMeasurements.RetainsAllHttpFailures(recoveryJournal) ||
            recoveryJournal["transport"]?["Attempts"] is JsonArray attempts &&
                (attempts.Count == 0 || attempts[^1] is JsonObject last && last["Status"] is not null &&
                    last["Body"] is not null && last["Failure"] is null));
        if (!resumable && recoveryJournal?["transport"]?["Attempts"] is JsonArray { Count: > 0 } interrupted &&
            interrupted[^1]?["ProviderErrorCode"]?.ToString() == "server_is_overloaded" && planningOwner?.PendingCall?.Id == key)
            resumable = !await HasOtherInterruptedRequestAsync(planningOwner, ct);
        if (await HasUncertainRequestAsync(resumable ? Id + ":" + key : null, ct))
        {
            StopReason = "uncertain_dispatch";
            throw new InvalidOperationException("The campaign has an uncertain dispatch without recoverable HTTP evidence.");
        }
        var stage = "preflight";
        try
        {
            await preflight(ct);
            if (reserved is null) await SaveAsync("planning-evaluation-requests", key, JsonSerializer.SerializeToNode(request, PlanningJsonContext.Default.LLMRequest)!.AsObject(), ct);
            stage = "dispatch";
            var response = await dispatch(ct);
            stage = "receipt_write";
            // Preserve evidence even when cancellation arrives after completion.
            using var receiptPublication = LiveStageTiming.Source.StartActivity("save_response_receipt");
            await SaveAsync("planning-evaluation-receipts", key, JsonSerializer.SerializeToNode(response, PlanningJsonContext.Default.LLMResponse)!.AsObject(), CancellationToken.None);
            StopReason = null;
            return response;
        }
        catch (SdkAttemptCreditRequired)
        {
            // The last confirmed rejection and due time are durable. No new physical attempt was reserved.
            throw;
        }
        catch (Exception ex)
        {
            StopReason ??= stage == "preflight" ? "preflight_failed" : "uncertain_dispatch";
            var admission = ex is WorkflowRuntimeException { Code: ErrorCodes.LlmBudgetUnverifiable or ErrorCodes.LlmBudgetExceeded or "MODEL_REQUEST_INCOMPATIBLE", Details: JsonObject d }
                && d["dispatch_status"]?.ToString() == "not_started";
            // A prior attempt or an issued legacy request cannot acquire a new zero-dispatch classification.
            var verified = admission && stage == "preflight" && reserved is null &&
                ((await LoadAsync(BenchmarkHttpJournal.Collection, key, CancellationToken.None))?["transport"]?["Attempts"]?.AsArray().Count ?? 0) == 0;
            var failure = ex as LLMClientException;
            var details = new JsonObject { ["stage"] = stage, ["exception_type"] = ex.GetType().Name, ["kind"] = failure?.Kind.ToString(),
                ["status_code"] = failure?.StatusCode, ["safe_provider_code"] = failure?.SafeProviderCode, ["retryable"] = failure?.Retryable,
                ["attempt_count"] = failure?.AttemptCount, ["retry_exhausted"] = failure?.RetryExhausted, ["retry_after_ms"] = failure?.RetryAfterMilliseconds };
            if (failure?.RetryNotBeforeUtc is { } due) details["retry_not_before_utc"] = due;
            if (ex is WorkflowRuntimeException { Details: JsonObject next } && next["dispatch_status"]?.ToString() == "prior_attempts_recorded" &&
                next["next_attempt_started"]?.GetValue<bool>() == false)
            {
                details["physical_admission"] = next.DeepClone();
                details["status_code"] = next["status_code"]?.DeepClone();
                details["attempt_count"] = next["attempt_count"]?.DeepClone();
            }
            if (ex.Data[GnOuGo.GithubCopilot.Core.CopilotInferenceFailure.Header] is GnOuGo.GithubCopilot.Core.CopilotInferenceFailure sdkFailure)
                details["sdk_transport"] = JsonSerializer.SerializeToNode(sdkFailure, GnOuGo.GithubCopilot.Core.CopilotCoreJsonContext.Default.CopilotInferenceFailure);
            if (failure?.FailurePhase is { } phase) details["failure_phase"] = phase;
            if (failure?.PhysicalRequestId is { } physical) details["physical_request_id"] = physical;
            if (failure?.ProviderRequestIdHash is { } providerId) details["provider_request_id_sha256"] = providerId;
            if (ex.Data[BudgetRefusalData] is JsonObject budgetRefusal) details["budget_refusal"] = budgetRefusal.DeepClone();
            if (failure?.Stage == LLMClientFailureStage.Authentication) details["provider_stage"] = "authentication";
            if (stage == "preflight") details["reason"] = ex.Message switch
            { "No currency quote." => "currency_quote_unavailable", "No model price metadata." => "model_price_unavailable", _ => "preflight_failed" };
            if (verified)
            {
                var admissionDetails = ((WorkflowRuntimeException)ex).Details!;
                details["reason"] = (admissionDetails["reason"] ?? admissionDetails["classification"])?.DeepClone() ?? JsonValue.Create("request_admission");
                details["dispatch_status"] = "not_started";
                details["request_hash"] = requestHash;
            }
            // A durable reservation already prevents redispatch. Failure evidence must not
            // replace the original exception if storage is itself unavailable.
            try
            {
                var previous = await LoadAsync("planning-evaluation-failures", key, CancellationToken.None);
                var history = previous?["previous_failures"]?.DeepClone().AsArray() ?? new JsonArray();
                previous?.Remove("previous_failures");
                if (previous is not null && !JsonNode.DeepEquals(previous, details)) history.Add(previous);
                if (history.Count > 0) details["previous_failures"] = history;
                await SaveAsync("planning-evaluation-failures", key, details, CancellationToken.None);
            }
            catch when (!verified) { }
            if (admission && !verified) throw new InvalidOperationException("Prior dispatch cannot be excluded; retain the request for reconciliation.", ex);
            throw;
        }
    }
    internal void BudgetExceeded(bool session = false) => StopReason = session ? "session_http_budget" : "campaign_budget";
}
