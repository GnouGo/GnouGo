using System.Globalization;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Expressions;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning.Capabilities;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    private const string ContentPageSchemaDescription = "Content-addressed operation pages only.";
    private const string DescriptionKnowledgePrefix = ContentPageSchemaDescription + " Description reads v1@";
    private sealed record ProviderRequest(string SourceId, string? Cursor, bool Available = true, string? Unavailable = null, int ResultCount = 0, string? FocusId = null);

    private static List<ProviderRequest> ProviderRequestOptions(PlanningSession state)
    {
        var result = new List<ProviderRequest>();
        var focuses = PlanningDiscoveryFocus.Enabled(state) ? PlanningDiscoveryFocus.Choices(state)
            : new[] { new PlanningDiscoveryFocus.Focus("", State(state).CurrentStep!.Objective, "legacy") };
        foreach (var source in state.Discovery.Sources)
        {
            var completeCount = PlanningDiscoveryFocus.Enabled(state) ? PlanningDiscoveryFocus.CompleteDirectoryCount(state, source.Id) : null;
            foreach (var focus in focuses)
            {
                var objective = focus.Query;
                var focusId = PlanningDiscoveryFocus.Enabled(state) ? focus.Id : null;
                var failure = PlanningDiscoveryFocus.Failure(state, source.Id, objective, focusId);
                if (failure is not null) { result.Add(new(source.Id, null, false, failure.Message, FocusId: focusId)); continue; }
                if (completeCount is { } count) { result.Add(new(source.Id, null, false, ResultCount: count, FocusId: focusId)); continue; }
                var pages = PlanningDiscoveryFocus.Pages(state, source.Id, objective, focusId).ToArray();
                if (pages.Length == 0) result.Add(new(source.Id, null, FocusId: focusId));
                else
                {
                    var continuations = pages.Where(p => p.NextCursor is not null && pages.All(next => next.Cursor != p.NextCursor))
                        .Select(p => new ProviderRequest(source.Id, p.NextCursor, ResultCount: pages.Sum(page => page.Capabilities.Count), FocusId: focusId)).Distinct().ToArray();
                    if (continuations.Length > 0) result.AddRange(continuations);
                    else result.Add(new(source.Id, null, Available: false, Unavailable: pages[^1].UnavailableReason,
                        ResultCount: pages.Sum(page => page.Capabilities.Count), FocusId: focusId));
                }
            }
        }
        return result;
    }

    private static string ProviderRequestVersion(PlanningSession state) => PlanningGraphCompiler.Fingerprint(
        State(state).CurrentStep!.Objective + "\n" + new JsonArray(ProviderRequestOptions(state).Select(option =>
        {
            var item = new JsonObject { ["sourceId"] = option.SourceId, ["cursor"] = option.Cursor, ["available"] = option.Available,
                ["sourceVersion"] = PlanningGraphCompiler.Fingerprint(state.Discovery.Sources.Single(s => s.Id == option.SourceId).Description),
                ["unavailable"] = option.Unavailable, ["resultCount"] = option.ResultCount };
            if (option.FocusId is not null) item["focusId"] = option.FocusId;
            return (JsonNode)item;
        }).ToArray()).ToJsonString());

    internal static string ProviderRequestAddress(PlanningSession state, int offset) =>
        "page:provider-requests:" + ProviderRequestVersion(state) + ":" + offset.ToString(CultureInfo.InvariantCulture);

    internal static JsonObject ProviderRequestPage(PlanningSession state, int offset, int count = 2)
    {
        var options = ProviderRequestOptions(state);
        if (offset < 0 || offset > 0 && offset >= options.Count)
            PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "The provider-action page is outside the current exact continuation directory.");
        return new JsonObject
        {
            ["version"] = ProviderRequestVersion(state), ["offset"] = offset, ["total"] = options.Count,
            ["items"] = new JsonArray(options.Skip(offset).Take(count).Select(option =>
            {
                var source = state.Discovery.Sources.Single(s => s.Id == option.SourceId);
                var description = NavigationDescription(source.Description);
                var item = ProviderRequestIdentity(option);
                item["description"] = description;
                item["descriptionComplete"] = description.Length == source.Description.Length;
                item["descriptionEvidence"] = "source-description:" + Uri.EscapeDataString(source.Id) + "@" + PlanningGraphCompiler.Fingerprint(source.Description) + ":0";
                return item;
            }).ToArray()),
            ["next"] = offset + count < options.Count ? ProviderRequestAddress(state, offset + count) : null
        };
    }

    private static JsonObject ProviderRequestIdentity(ProviderRequest option)
    {
        var item = new JsonObject { ["sourceId"] = option.SourceId, ["cursor"] = option.Cursor,
            ["canRequestPage"] = option.Available, ["unavailable"] = option.Unavailable, ["resultCount"] = option.ResultCount };
        if (option.FocusId is not null) item["focusId"] = option.FocusId;
        return item;
    }

    private static JsonObject? ProviderEvidencePage(PlanningSession state) => ProviderEvidencePages(state).FirstOrDefault();

    private static IEnumerable<JsonObject> ProviderEvidencePages(PlanningSession state)
    {
        foreach (var (address, value) in state.Construction!.Evidence ?? new JsonObject())
            if (address.StartsWith("page:provider-requests:", StringComparison.Ordinal) && value is JsonObject page &&
                page["offset"] is JsonValue position && position.TryGetValue<int>(out var offset) && offset >= 0 &&
                address == ProviderRequestAddress(state, offset) && JsonNode.DeepEquals(page, ProviderRequestPage(state, offset))) yield return page;
    }

    internal static void RemoveStaleDiscoveryDirectories(PlanningSession state)
    {
        if (state.Construction!.Evidence is not { } evidence) return;
        foreach (var (address, value) in evidence.ToArray())
        {
            if (!address.StartsWith("page:provider-requests:", StringComparison.Ordinal) &&
                !address.StartsWith("page:operations:", StringComparison.Ordinal)) continue;
            JsonNode? current;
            try { LoadEvidence(state, address, out current); }
            catch (PlanningResponseException) { current = null; }
            // Only current action directories expire. Original requested prose,
            // schemas and requirements, and every consumed identity, are retained.
            if (!JsonNode.DeepEquals(value, current)) evidence.Remove(address);
        }
    }

    private static JsonObject? PresentedProviderRequests(PlanningSession state)
    {
        if (ProviderEvidencePage(state) is { } page) return page;
        if (DescribedProviderRequests(state) is { } described) return described;
        // Keep the exact actions for later sources visible when sharing their
        // descriptions fits the entire menu within the ordinary overview size.
        const int overviewSize = 8;
        var options = ProviderRequestOptions(state);
        var offset = Math.Max(0, options.FindIndex(option => option.Available));
        var overview = ProviderRequestPage(state, offset, overviewSize);
        if (offset != 0 || !PlanningDiscoveryFocus.Enabled(state) || options.Count <= overviewSize || options.Count > 4 * overviewSize ||
            options.Select(option => option.SourceId).Distinct().Count() == options.Take(overviewSize).Select(option => option.SourceId).Distinct().Count())
            return overview;
        var complete = CompactProviderFocusMenu(ProviderRequestPage(state, 0, options.Count));
        return System.Text.Encoding.UTF8.GetByteCount(complete.ToJsonString()) <= System.Text.Encoding.UTF8.GetByteCount(overview.ToJsonString())
            ? complete : overview;
    }

    private static JsonObject CompactProviderFocusMenu(JsonObject page)
    {
        var sources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in page["items"]!.AsArray().OfType<JsonObject>())
        {
            if (!sources.Add(row["sourceId"]!.ToString()))
            {
                row.Remove("description");
                row.Remove("descriptionComplete");
                row.Remove("descriptionEvidence");
            }
            if (row["unavailable"] is null) row.Remove("unavailable");
            if (row["resultCount"]?.GetValue<int>() == 0) row.Remove("resultCount");
        }
        page["descriptionsBySourceId"] = true;
        page["defaults"] = new JsonObject { ["unavailable"] = null, ["resultCount"] = 0 };
        return page;
    }

    // Read only a linked local continuation for a selected producer or a
    // directory the decision already inspected. Recovery never re-queries a
    // provider, promotes a descriptor to a contract or selects a business action.
    internal static PlanningSession? PrepareDiscoveryPage(PlanningSession state, out string? address)
    {
        address = null;
        if (state.PendingCall is not null || state.EditablePaths is not null || state.ApprovedHash is not null ||
            state.Diagnostics.Any(d => d.Required) || state.Construction is not { Candidate: null,
                Compact.CurrentStep: { PendingDiscovery: null, DiscoveryComplete: false } step } construction ||
            step.BaseHash != PlanningConstruction.Hash(state.Plan)) return null;
        var directory = construction.InspectedEvidenceWindow?.Any(key => key.StartsWith("page:operations:", StringComparison.Ordinal)) == true;
        if (!directory && step.InputTaskIds.Count <= CompactContractDescriptorPageSize) return null;
        var context = DiscoveryContext(state);
        address = context["describedOperations"]?["next"]?.ToString() ??
            (directory ? context["directoryEvidence"]?["operations"]?.ToString() : null);
        if (address is not { } link || !link.StartsWith("page:operations:", StringComparison.Ordinal) ||
            construction.Evidence?.ContainsKey(link) == true ||
            construction.EvidenceRequests.Contains(PlanningConstruction.EvidenceBatchFingerprint(state, [link]))) return null;
        var schema = CompactDiscoverySchema(state, context);
        if (schema["properties"]?["evidenceRequests"]?["anyOf"] is not JsonArray alternatives ||
            !alternatives.Any(option => option?["items"]?["enum"] is JsonArray values && values.Any(value => value?.ToString() == link)))
            return null;
        var probe = CloneTransitionState(state);
        PlanningConstruction.LoadEvidence(probe, [link], purpose: DiscoveryPurpose, issuedDiscoverySchema: schema);
        var next = DiscoveryRequest(probe);
        var prepared = PlanningModelCalls.PrepareRequest(probe, DiscoveryPurpose, next.Prompt,
            next.StructuredOutputSchema!.AsObject(), construction.Limits.DraftOutputTokens);
        if (ModelRequestAdmission.EstimateTokens(prepared) > PlanningConstructionInputPolicy.EffectiveLimit(state.Request, DiscoveryPurpose))
            return null;
        PlanningConstruction.AdmitEvidenceFollowup(probe, prepared, DiscoveryPurpose);
        return probe;
    }

    private static JsonObject? DecisionOperationPage(PlanningSession state)
    {
        var page = ContractDescriptorPage(state);
        // A consumed directory is not an inspected contract. Stateless decisions
        // still need bounded identities and exact description links.
        return page["items"]!.AsArray().Count == 0 || JsonNode.DeepEquals(state.Construction!.Evidence?[OperationPageAddress(state, 0)], page) ? null : page;
    }

    // Names summarize a bounded selection from the current provider response.
    // The menu fingerprint binds every offered name to its original source and
    // version. An ambiguous name remains available only by exact operation ID.
    private static IEnumerable<CapabilitySummary> BindableDescriptors(PlanningSession state, Dictionary<string, PlanningCapability> known) =>
        InspectionCandidates(state).Where(candidate =>
            known.TryGetValue(candidate.Operation!.Id, out var contract) && CanBindDescriptor(state, contract, candidate));

    private static JsonObject? DiscoveryNameMenu(PlanningSession state, out Dictionary<string, string> operations)
    {
        operations = new(StringComparer.Ordinal);
        var step = State(state).CurrentStep!;
        var candidates = DescriptorCandidates(state, PlanningDiscoveryFocus.VisiblePages(state)
            .Where(page => page.Query == step.Objective && page.ProducedArtifactKind is null)).ToArray();
        // Focused provider queries can differ from the block objective. Reuse
        // only exact, already resolved interfaces when no literal menu exists.
        var resolved = candidates.All(candidate => candidate.SourceId == "runtime");
        if (resolved)
            candidates = BindableDescriptors(state, KnownOperationContracts(state)
                .ToDictionary(contract => TaskOperations.Id(contract), StringComparer.Ordinal)).ToArray();
        if (candidates.Length == 0) return null;
        var retained = (state.Catalog?.Capabilities ?? []).Concat(state.Discovery.Resolved)
            .ToLookup(contract => TaskOperations.Id(contract), StringComparer.Ordinal);
        var unique = candidates.GroupBy(candidate => candidate.Name, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).Select(group => group.First())
            .Where(candidate => candidate.SourceId != "runtime" &&
                candidates.All(other => other.Operation!.Id != candidate.Name) &&
                retained[candidate.Operation!.Id].All(contract => PlanningDiscoveryContext.MatchesDescriptor(contract, candidate)));
        var descriptions = new JsonObject();
        var identities = new JsonArray();
        foreach (var candidate in CapabilityRelevance.Rank(unique, CapabilityRelevance.Query(step.Objective)).Take(12))
        {
            var operation = candidate.Operation!;
            descriptions[candidate.Name] = resolved ? operation.Id : BoundedDescription(operation.Description, 96);
            if (System.Text.Encoding.UTF8.GetByteCount(descriptions.ToJsonString()) > 1536)
            { descriptions.Remove(candidate.Name); continue; }
            operations.Add(candidate.Name, operation.Id);
            identities.Add((JsonNode)new JsonArray(candidate.SourceId, candidate.Id, candidate.Name, operation.Id, operation.Version));
        }
        return operations.Count == 0 ? null : new JsonObject
            { ["entries"] = descriptions, ["identity"] = PlanningGraphCompiler.Fingerprint(identities.ToJsonString()) };
    }

    internal static string[] ResolveDiscoveryNames(PlanningSession state, string issuedPrompt, string[] choices)
    {
        var offset = issuedPrompt.LastIndexOf('\n');
        if (offset < 0 || !issuedPrompt.Contains("\"bindByName\"", StringComparison.Ordinal) ||
            JsonNode.Parse(issuedPrompt[(offset + 1)..]) is not JsonObject page || page["bindByName"] is not JsonObject issued ||
            !choices.Any(name => issued["entries"] is JsonObject entries && entries.ContainsKey(name))) return choices;
        if (!JsonNode.DeepEquals(issued, DiscoveryNameMenu(state, out var operations)))
            throw new PlanningConflictException("The issued operation name directory changed before binding.");
        if (page["readInterfaces"] is JsonArray interfaces)
        {
            var reads = ReadInterfaces(state, operations);
            // Older issued directories and single selections include the full operation identity.
            var byName = interfaces.FirstOrDefault() is JsonObject row && row["operation"] is JsonObject op && !op.ContainsKey("id");
            if (!JsonNode.DeepEquals(interfaces, DescribeReads(reads, byName)) ||
                page["plannedReads"] is JsonArray usage && (state.Plan is null || !JsonNode.DeepEquals(usage, PlannedReads(state.Plan, reads))))
                throw new PlanningConflictException("The read interfaces or accepted invocations changed after selection.");
        }
        return choices.Select(name => operations.GetValueOrDefault(name, name)).ToArray();
    }

    private static JsonArray? CompleteProviderMenu(PlanningSession state, JsonObject context)
    {
        if (context["providerRequests"] is not JsonObject page || page["items"] is not JsonArray { Count: > 0 } items ||
            page["total"]?.GetValue<int>() != items.Count || page["next"] is not null || page["offset"]?.GetValue<int>() != 0) return null;
        var canonical = ProviderRequestPage(state, 0, items.Count);
        if (page["descriptionsBySourceId"]?.GetValue<bool>() == true) canonical = CompactProviderFocusMenu(canonical);
        return JsonNode.DeepEquals(page, canonical) ? items : null;
    }

    private static JsonObject OmitDisplayedDirectoryReads(PlanningSession state, JsonObject context)
    {
        if (CompleteProviderMenu(state, context) is not { } items) return context;
        // Each current action is already on screen with its exact source description link.
        // Keep the original canonical pages available to previously issued requests.
        var displayed = context.DeepClone().AsObject();
        var directory = displayed["directoryEvidence"]!.AsObject();
        directory.Remove("providers");
        var sources = items.Select(item => item!["sourceId"]!.ToString()).ToHashSet(StringComparer.Ordinal);
        if (state.Discovery.Sources.All(source => sources.Contains(source.Id))) directory.Remove("sources");
        return displayed;
    }

    private static string? SourceDirectoryContinuation(PlanningSession state) =>
        UnconsumedDirectory(state, "page:sources:", state.Discovery.Sources.Count, SourceDirectoryPageSize);

    private static string? ProviderDirectoryContinuation(PlanningSession state) =>
        UnconsumedDirectory(state, "page:provider-requests:" + ProviderRequestVersion(state) + ":",
                ProviderRequestOptions(state).Count, 2);

    private static string? UnconsumedDirectory(PlanningSession state, string prefix, int count, int pageSize)
    {
        for (var offset = 0; offset < count; offset += pageSize)
        {
            var address = prefix + offset.ToString(CultureInfo.InvariantCulture);
            if (state.Construction!.Evidence?.ContainsKey(address) != true && !state.Construction.EvidenceRequests.Contains(
                PlanningConstruction.EvidenceBatchFingerprint(state, [address]), StringComparer.Ordinal)) return address;
        }
        return null;
    }

    private static string? OperationDirectoryContinuation(PlanningSession state, JsonObject? displayed) =>
        UnseenOperationPages(state, displayed).Select(entry => entry.Address).FirstOrDefault();

    private static IEnumerable<(string Address, JsonObject Page)> UnseenOperationPages(PlanningSession state, JsonObject? displayed)
    {
        for (var offset = 0; ; offset += CompactContractDescriptorPageSize)
        {
            var page = ContractDescriptorPage(state, offset);
            var items = page["items"]!.AsArray();
            if (items.Count == 0) yield break;
            var address = OperationPageAddress(page);
            var supplied = state.Construction!.EvidenceRequests.Contains(
                PlanningConstruction.EvidenceBatchFingerprint(state, [address]), StringComparer.Ordinal);
            if (!supplied && !JsonNode.DeepEquals(displayed, page) &&
                !JsonNode.DeepEquals(state.Construction.Evidence?[address], page)) yield return (address, page);
            if (items.Count < CompactContractDescriptorPageSize) yield break;
        }
    }

    internal static void RecordPresentedOperations(PlanningSession state, string issuedPrompt)
    {
        JsonObject? context;
        try { context = JsonNode.Parse(issuedPrompt[(issuedPrompt.LastIndexOf('\n') + 1)..]) as JsonObject; }
        catch (System.Text.Json.JsonException) { return; }
        if (context?["descriptors"] is not JsonObject page ||
            page["offset"] is not JsonValue position || !position.TryGetValue<int>(out var offset) || offset < 0 ||
            context["directoryEvidence"] is not JsonObject directory) return;
        JsonObject canonical;
        try { canonical = ContractDescriptorPage(state, offset); }
        catch (PlanningResponseException) { return; }
        if (!JsonNode.DeepEquals(page, canonical)) return;
        var continuation = directory["operations"]?.ToString();
        if (continuation != OperationDirectoryContinuation(state, page) ||
            page["items"]!.AsArray().Count == 0) return;
        var key = PlanningConstruction.EvidenceBatchFingerprint(state, [OperationPageAddress(state, offset)]);
        if (!state.Construction!.EvidenceRequests.Contains(key, StringComparer.Ordinal))
            state.Construction.EvidenceRequests.Add(key);
    }

    private static bool LoadOperationPage(PlanningSession state, string address, out JsonNode? value, JsonNode? issuedSchema = null)
    {
        value = null;
        if (!address.StartsWith("page:operations:", StringComparison.Ordinal)) return false;
        if (State(state).CurrentStep is null)
        {
            value = LoadKnownOperationPage(state, address);
            return true;
        }
        var parts = address.Split(':');
        if (parts is ["page", "operations", _, var position] &&
            int.TryParse(position, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) && offset >= 0)
        {
            // Pending requests may have issued a directory over all retained queries.
            // Its exact address must remain issued authority; a valid old hash alone is insufficient.
            {
                var issued = issuedSchema?["properties"]?["evidenceRequests"]?["anyOf"] is JsonArray alternatives &&
                    alternatives.Any(option => option?["type"]?.ToString() == "array" &&
                        option["items"]?["enum"] is JsonArray addresses && addresses.Any(item => item?.ToString() == address));
                var supplied = state.Construction!.Evidence?[address];
                var read = supplied is JsonObject && state.Construction.EvidenceRequests.Contains(
                    PlanningConstruction.EvidenceBatchFingerprint(state, [address]), StringComparer.Ordinal);
                if (issued || read)
                {
                    var original = ContractDescriptorPage(state, offset, retained: true);
                    if ((issued || JsonNode.DeepEquals(supplied, original)) && address == OperationPageAddress(original))
                    { value = original; return true; }
                }
            }
            if (address == OperationPageAddress(state, offset)) value = ContractDescriptorPage(state, offset);
        }
        return true;
    }

    internal static void ValidateOperationPageAuthority(JsonNode issuedSchema, JsonNode response)
    {
        if ((issuedSchema["description"]?.ToString() != ContentPageSchemaDescription && IssuedDescriptionKnowledge(issuedSchema) is null) ||
            response["evidenceRequests"] is not JsonArray requests) return;
        if (requests.Any(request => request?.ToString().Split(':') is ["page", "operations", _]))
            PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests",
                "Use the exact content-addressed operation page issued by this request; an offset-only alias grants no inspection.");
    }

    private static string? IssuedDescriptionKnowledge(JsonNode issuedSchema)
    {
        var description = issuedSchema["description"]?.ToString();
        if (description?.StartsWith(DescriptionKnowledgePrefix, StringComparison.Ordinal) != true) return null;
        var hash = description[DescriptionKnowledgePrefix.Length..];
        if (hash.Length != 64 || hash.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new WorkflowRuntimeException("CONSTRUCTION_DISCOVERY_STALE", "The issued description-read knowledge identity is invalid.");
        return hash;
    }

    private static JsonObject? DiscoveryEvidence(PlanningSession state, out JsonObject? directory)
    {
        var evidence = WorkingEvidence(state, DiscoveryPurpose, out directory);
        if (evidence is null) return evidence;
        var prerequisiteAddresses = CurrentPrerequisiteAddresses(state);
        JsonObject? schema = null;
        foreach (var (address, original) in evidence.ToArray())
        {
            if (!address.StartsWith("description:", StringComparison.Ordinal) || original is not JsonObject page ||
                prerequisiteAddresses.Contains(address) || !state.Construction!.EvidenceRequests.Contains(
                    PlanningConstruction.EvidenceBatchFingerprint(state, [address]), StringComparer.Ordinal)) continue;
            var response = new JsonObject { ["evidenceRequests"] = new JsonArray(address) };
            schema ??= new JsonObject { ["description"] = DescriptionKnowledgePrefix +
                DescriptionKnowledgeHash(DescriptionKnowledge(state, state.Discovery.Pages.Count)) };
            if (DescriptionReadKey(state, schema, response) is not { } readKey ||
                state.Construction.EvidenceRequests.Contains(readKey, StringComparer.Ordinal) ||
                State(state).FailedActions.Any(action => action.EndsWith(":" + readKey, StringComparison.Ordinal)) ||
                !JsonNode.DeepEquals(original, LoadContractEvidence(state, address, recordSchemaSelection: false))) continue;
            // A prior provider-knowledge view is only omitted when the existing
            // strict-growth guard permits its exact original to be read again.
            // Keep the durable original and all successful read identities intact.
            page.Remove("text");
            page["textOmitted"] = true;
            page["evidence"] = address;
        }
        CompactDiscoveryEvidence(state, evidence);
        return evidence;
    }

    private static void CompactDiscoveryEvidence(PlanningSession state, JsonObject presentation)
    {
        foreach (var (address, original) in state.Construction!.Evidence!)
        {
            if (original is not JsonObject page || presentation[address] is not JsonObject view) continue;
            const int preview = 2;
            var exact = PlanningSessionCreation.CompactWire(state) && address.StartsWith("contract:", StringComparison.Ordinal) &&
                ContractEvidenceCurrent(state, address, page);
            if (exact && FlatInputDirectory(page))
            {
                view.Remove("editableInputs");
                if (page["omittedOptionalInputs"] is JsonArray { Count: 0 })
                {
                    view.Remove("omittedOptionalInputs");
                    view["view"] = "Select the operation to bind its inputSchema fields.";
                }
            }
            // Before binding, optional input branches are navigated through
            // the same versioned schema directory. Keep their pointers visible
            // without repeating a long contract ID in each row and enum.
            if (exact && page["omittedOptionalInputs"] is JsonArray { Count: > 0 } optional &&
                page["inputDirectory"]?.ToString() == "schema-page:" + address["contract:".Length..] + ":/input:0" &&
                optional.All(row => row?["pointer"] is JsonValue pointer &&
                    row["evidence"]?.ToString() == "schema:" + address["contract:".Length..] + ":" + pointer.ToString()))
            {
                view.Remove("omittedOptionalInputs");
                view["optionalPointers"] = new JsonArray(optional.Select(row => row!["pointer"]!.DeepClone()).ToArray());
                view["view"] = "Use inputDirectory for optional fields. Bind the operation to select its arguments.";
            }
            if (exact && page["outputs"] is JsonArray ports &&
                ports.Count > preview && page["outputDirectory"] is JsonValue)
            {
                view["outputs"] = new JsonArray(ports.Take(preview).Select(port => port!.DeepClone()).ToArray());
                view["outputsOmitted"] = ports.Count - preview;
                view["nextPorts"] = "port-page:" + address["contract:".Length..] + ":/output:" +
                    preview.ToString(CultureInfo.InvariantCulture);
            }
            if (address.StartsWith("contract:", StringComparison.Ordinal) && page["outputCount"]?.ToString() == "0" &&
                page["outputs"] is JsonArray { Count: 0 } && page["id"] is JsonValue contractId && page["version"] is JsonValue contractVersion &&
                page["outputDirectory"]?.ToString() == "port-page:" + ContractIdentity(contractId.ToString(), contractVersion.ToString()) + ":/output:0")
            {
                // The count and empty list already answer the named-port query.
                // Union or opaque result schemas remain reachable through their own directory.
                try
                {
                    if (ContractEvidenceCurrent(state, address, page) &&
                        TaskOperations.Describe(ExactContract(state, contractId.ToString(), contractVersion.ToString())).Outputs.Count == 0)
                        view.Remove("outputDirectory");
                }
                catch (PlanningResponseException) { /* Keep the issued link when the current contract cannot be verified. */ }
            }
            else if (address.StartsWith("description:", StringComparison.Ordinal) || address.StartsWith("source-description:", StringComparison.Ordinal))
            {
                // The exact address already carries the version. Compare with
                // the canonical original, not a potentially text-omitted view.
                try
                {
                    if (JsonNode.DeepEquals(page, LoadContractEvidence(state, address, recordSchemaSelection: false)))
                    {
                        if (address.StartsWith("description:", StringComparison.Ordinal) && view["text"] is JsonValue text)
                        {
                            var contract = "contract:" + ContractIdentity(page["id"]!.ToString(), page["version"]!.ToString());
                            var pointer = "/evidence/" + PlanningSchemaReferences.Escape(contract) + "/description";
                            var length = text.GetValue<string>().Length;
                            if (length > pointer.Length + 40 && presentation[contract]?["description"] is JsonValue full &&
                                PlanningGraphCompiler.Fingerprint(full.GetValue<string>()) == page["descriptionHash"]!.ToString() &&
                                ContractEvidenceCurrent(state, contract, presentation[contract]))
                            {
                                view.Remove("text");
                                view["textPresentedAt"] = pointer;
                                view["textLength"] = length;
                            }
                        }
                        view.Remove("version");
                    }
                }
                catch (PlanningResponseException) { /* Unverified evidence keeps its original presentation. */ }
            }
            else if (address.StartsWith("page:operations:", StringComparison.Ordinal) &&
                page["offset"] is JsonValue offsetNode && offsetNode.TryGetValue<int>(out var offset) && offset >= 0 &&
                address == "page:operations:" + PlanningGraphCompiler.Fingerprint(page.ToJsonString()) + ":" + offset.ToString(CultureInfo.InvariantCulture) &&
                view["items"] is JsonArray items)
            {
                // Retained directory hashes bind their original rows even if
                // later discovery changes ranking. Do not rebuild that page.
                foreach (var item in items.OfType<JsonObject>())
                    if (item["id"] is JsonValue idNode && idNode.TryGetValue<string>(out var id) &&
                        item["version"] is JsonValue versionNode && versionNode.TryGetValue<string>(out var version) &&
                        item["descriptionEvidence"]?.ToString() == "description:" + ContractIdentity(id, version) + ":0")
                        item.Remove("version");
            }
        }
    }

    // Only immutable, policy-allowed producer identities establish new knowledge.
    // Cursors, ranking, diagnostics, read status and duplicated pages do not.
    private static HashSet<string> DescriptionKnowledge(PlanningSession state, int pageCount) =>
        DescriptorCandidates(state, state.Discovery.Pages.Take(pageCount))
            .Select(c => new JsonArray(c.SourceId, c.Operation!.Id, c.Operation.Version).ToJsonString())
            .ToHashSet(StringComparer.Ordinal);

    private static string DescriptionKnowledgeHash(HashSet<string> knowledge) => PlanningGraphCompiler.Fingerprint(
        new JsonArray(knowledge.Order(StringComparer.Ordinal).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()).ToJsonString());

    internal static string? DescriptionReadKey(PlanningSession state, JsonNode issuedSchema, JsonNode response)
    {
        var issued = IssuedDescriptionKnowledge(issuedSchema);
        if (issued is null) return null;
        var current = DescriptionKnowledge(state, state.Discovery.Pages.Count);
        if (issued != DescriptionKnowledgeHash(current))
            throw new WorkflowRuntimeException("CONSTRUCTION_DISCOVERY_STALE", "Retained discovery knowledge no longer matches the exact issued description-read request.");
        if (response["evidenceRequests"] is not JsonArray { Count: 1 } requests ||
            new[] { "operationIds", "binding", "discoveryRequests", "reselectStep", "clarifications" }.Any(name => response[name] is not null) ||
            requests[0]?.ToString() is not { } address || !address.StartsWith("description:", StringComparison.Ordinal) ||
            address.Length > 2048 && !PlanningTokenThresholds.OptimizationAdvisory(state.Request))
            return null;
        try { if (LoadContractEvidence(state, address) is null) return null; }
        catch (PlanningResponseException) { return null; }
        var ordinary = PlanningConstruction.EvidenceBatchFingerprint(state, [address]);
        var prefix = "description-read:" + ordinary + ":";
        var key = prefix + issued;
        if (!state.Construction!.EvidenceRequests.Contains(ordinary, StringComparer.Ordinal) ||
            state.Construction.EvidenceRequests.Contains(key, StringComparer.Ordinal)) return key;
        var previous = state.Construction.EvidenceRequests.LastOrDefault(read => read.StartsWith(prefix, StringComparison.Ordinal));
        if (previous is null) return null; // Missing issued knowledge grants no reread authority.
        var previousHash = previous[prefix.Length..];
        // Reconstruct the earlier identity set from retained immutable provider
        // receipts; only a strict append of knowledge permits another exact read.
        for (var count = 0; count <= state.Discovery.Pages.Count; count++)
        {
            var earlier = DescriptionKnowledge(state, count);
            if (DescriptionKnowledgeHash(earlier) == previousHash && earlier.IsProperSubsetOf(current)) return key;
        }
        return null;
    }

    private static JsonObject? DescribedProviderRequests(PlanningSession state) => DescribedProviderRequestPages(state).FirstOrDefault();

    private static IEnumerable<JsonObject> DescribedProviderRequestPages(PlanningSession state)
    {
        foreach (var (address, value) in state.Construction!.Evidence ?? new JsonObject())
        {
            if (!address.StartsWith("source-description:", StringComparison.Ordinal) || value is not JsonObject) continue;
            JsonObject original;
            try { original = SourceDescription(state, address["source-description:".Length..]); }
            catch (PlanningResponseException) { continue; }
            if (!JsonNode.DeepEquals(value, original)) continue;
            var sourceId = original["id"]!.ToString();
            var options = ProviderRequestOptions(state);
            var offset = options.FindIndex(option => option.SourceId == sourceId);
            if (offset < 0) continue;
            var selected = options.Skip(offset).TakeWhile(option => option.SourceId == sourceId).ToArray();
            // The exact description remains the sole evidence view. Retain only
            // its current actionable identities, not another directory's prose.
            var items = new JsonArray(selected.Take(2).Select(option => (JsonNode)ProviderRequestIdentity(option)).ToArray());
            if (selected.Length is > 2 and <= ContractDirectoryPageSize &&
                selected.All(option => option.FocusId is not null && option.Cursor is null))
            {
                var focuses = new JsonArray(selected.Select(option => (JsonNode)ProviderRequestIdentity(option)).ToArray());
                if (System.Text.Encoding.UTF8.GetByteCount(focuses.ToJsonString()) <= ContractDescriptionPageSize)
                    items = focuses;
            }
            yield return new JsonObject
            {
                ["version"] = ProviderRequestVersion(state), ["sourceId"] = sourceId, ["total"] = selected.Length,
                ["items"] = items,
                ["next"] = selected.Length > items.Count ? ProviderRequestAddress(state, offset + items.Count) : null
            };
        }
    }

    private static bool DiscoveryCloseCanProgress(PlanningSession state)
    {
        var step = State(state).CurrentStep!;
        // A close binding adds no task. Reuse the existing draft/Apply progress
        // choices; nested scopes may export even when a child is still open.
        return step.Scope != "/root" || step.OutputNames.Count > 0 || ClosurePresentation(state).CloseScope ||
            step.CloseRequirementIds.Any(id => CanClaimRequirementCompletion(state, id)) || CanClaimCurrentBlockCompletion(state);
    }

    // Metadata acquisition deliberately precedes executable binding. The same
    // visible/versioned directory and policy filters govern both paths.
    internal static CapabilitySummary[] InspectionCandidates(PlanningSession state, string? source = null) =>
        State(state).CurrentStep is { DiscoveryComplete: false }
            ? DescriptorCandidates(state, PlanningDiscoveryFocus.VisiblePages(state))
                .Where(c => c.Operation!.Version == c.Version && (source is null || c.SourceId == source) &&
                    state.Discovery.Sources.Any(s => s.Id == c.SourceId)).ToArray()
            : [];

    private static JsonObject? KnownDiscoveryContracts(PlanningSession state, JsonObject? descriptors, JsonObject? described)
    {
        // A descriptor on a retrieved continuation can bind the same exact cached
        // contract as a descriptor on the first page. Resolution still checks its version and contents.
        var pages = (state.Construction!.Evidence ?? []).Where(item => item.Key.StartsWith("page:operations:", StringComparison.Ordinal))
            .Select(item => item.Value).Prepend(descriptors).Append(described);
        var displayed = pages.OfType<JsonObject>().SelectMany(page => page["items"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(row => row["id"] is not null && row["version"] is not null)
            .Select(row => (row["id"]!.ToString(), row["version"]!.ToString())).ToHashSet();
        if (displayed.Count == 0) return null;
        var candidates = InspectionCandidates(state).Where(c => displayed.Contains((c.Operation!.Id, c.Version)))
            .ToDictionary(c => (c.Operation!.Id, c.Version));
        var matches = new JsonArray();
        foreach (var contract in KnownOperationContracts(state))
        {
            var id = TaskOperations.Id(contract);
            if (!candidates.TryGetValue((id, contract.Version), out var candidate) || !CanBindDescriptor(state, contract, candidate)) continue;
            var address = "contract:" + ContractIdentity(id, contract.Version);
            if (state.Construction!.Evidence?.ContainsKey(address) == true) continue;
            matches.Add((JsonNode)new JsonObject { ["id"] = id, ["version"] = contract.Version, ["hash"] = ContractHash(contract), ["evidence"] = address });
        }
        return matches.Count > 0 ? new JsonObject { ["items"] = matches } : null;
    }

    private static bool CanBindDescriptor(PlanningSession state, PlanningCapability contract, CapabilitySummary candidate)
    {
        var focus = PlanningDiscoveryFocus.Enabled(state) ? PlanningDiscoveryFocus.Choices(state)[0].Id : null;
        return contract.Version == candidate.Version && PlanningDiscoveryContext.MatchesDescriptor(contract, candidate) &&
            PlanningDiscoveryFocus.Failure(state, candidate.SourceId, PlanningDiscoveryFocus.Query(state, focus), focus) is null;
    }

    private static JsonArray ContractInspectionOptions(PlanningSession state, JsonObject? known, JsonObject? describedOperations)
    {
        var focus = PlanningDiscoveryFocus.Enabled(state) ? PlanningDiscoveryFocus.Choices(state)[0].Id : null;
        var visible = ContractDescriptorPage(state)["items"]!.AsArray().OfType<JsonObject>()
            .Concat((describedOperations?["items"] as JsonArray ?? []).OfType<JsonObject>())
            .Select(c => c["id"]!.ToString()).ToHashSet(StringComparer.Ordinal);
        foreach (var (address, page) in state.Construction!.Evidence ?? [])
        {
            if (address.StartsWith("description:", StringComparison.Ordinal) && page is JsonObject described && described["id"] is { } id) visible.Add(id.ToString());
            if (address.StartsWith("page:operations:", StringComparison.Ordinal) && page is JsonObject directory && directory["items"] is JsonArray items)
                foreach (var item in items.OfType<JsonObject>())
                    if (item["id"] is { } operationId) visible.Add(operationId.ToString());
        }
        var cached = (known?["items"] as JsonArray ?? []).Select(row => (row!["id"]!.ToString(), row["version"]!.ToString())).ToHashSet();
        return new JsonArray(InspectionCandidates(state)
            .Where(c => visible.Contains(c.Operation!.Id) && !cached.Contains((c.Operation.Id, c.Version)) &&
                state.Construction!.Evidence?.ContainsKey("contract:" + ContractIdentity(c.Operation!.Id, c.Version)) != true &&
                PlanningDiscoveryFocus.Failure(state, c.SourceId, PlanningDiscoveryFocus.Query(state, focus), focus) is null)
            .GroupBy(c => c.SourceId).Select(group => (JsonNode)new JsonObject
            {
                ["sourceId"] = group.Key, ["focusId"] = focus,
                ["operationIds"] = new JsonArray(group.Select(c => (JsonNode)JsonValue.Create(c.Operation!.Id)!).ToArray())
            }).ToArray());
    }

    private static JsonObject? DiscoveryReads(PlanningSession state, JsonObject context)
    {
        var supplied = ProviderEvidencePages(state).Concat(DescribedProviderRequestPages(state))
            .SelectMany(page => page["items"]!.AsArray()).DistinctBy(item =>
                (item!["sourceId"]!.ToString(), item["cursor"]?.ToString(), item["focusId"]?.ToString())).ToArray();
        IEnumerable<JsonNode?> visible = supplied.Length > 0 ? supplied : PresentedProviderRequests(state)?["items"]?.AsArray() ?? [];
        var available = visible.Where(request => (request!["canRequestPage"] ?? request["available"])!.GetValue<bool>())
            .Concat(AvailableSourceDirectoryRequests(state, context)).DistinctBy(row =>
                (row!["sourceId"]!.ToString(), row["cursor"]?.ToString(), row["focusId"]?.ToString()));
        // Factor only identical cursor branches. The accepted source/cursor pairs
        // stay exact; grouping every source with every cursor would widen authority.
        var alternatives = new JsonArray();
        foreach (var group in available.GroupBy(request => (Cursor: request!["cursor"]?.ToString(), Focus: request["focusId"]?.ToString())))
            AddRead(group.Select(r => r!["sourceId"]!.ToString()).ToArray(), group.Key.Cursor, group.Key.Focus, null);
        foreach (var option in context["contractInspection"] as JsonArray ?? [])
            AddRead([option!["sourceId"]!.ToString()], null, option["focusId"]?.ToString(),
                option["operationIds"]!.AsArray().Select(id => id!.ToString()).ToArray());

        void AddRead(string[] sources, string? cursor, string? focus, string[]? ids)
        {
            var branch = PlanningSchemas.Object(("sourceId", PlanningSchemas.Enum(sources)),
                ("cursor", cursor is null ? PlanningSchemas.Type("null") : PlanningSchemas.Enum(cursor)),
                ("query", PlanningSchemas.Type("null")), ("operationIds", ids is null ? PlanningSchemas.Type("null") :
                    PlanningSchemas.Array(PlanningSchemas.Enum(ids), 1, PlanningSessionCreation.CompactWire(state) ? 1 : null)));
            if (PlanningDiscoveryFocus.Enabled(state))
            {
                branch["properties"]!["focusId"] = PlanningSchemas.Enum(focus!);
                branch["properties"]!["justification"] = Text(state, 256);
                branch["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("focusId"));
                branch["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("justification"));
            }
            alternatives.Add((JsonNode)branch);
        }
        return alternatives.Count == 0 ? null : PlanningSchemas.Array(alternatives.Count == 1
            ? alternatives[0]!.DeepClone().AsObject() : new JsonObject { ["anyOf"] = alternatives },
            1, PlanningSessionCreation.CompactWire(state) ? 1 : PlanningOptimizationThresholds.Maximum(state, 2));
    }

    private static JsonObject CompactDiscoverySchema(PlanningSession state, JsonObject context, bool includeNames = true)
    {
        var groups = PresentedGroups(state, context);
        var maximum = PlanningOptimizationThresholds.Maximum(state, state.Construction!.Limits.MaxTasksPerDraft);
        var localKinds = TaskKinds.Where(kind => kind is not ("operation" or "call" or "close")).ToArray();
        var composedKinds = localKinds.Where(SupportsBusinessFragment).ToArray();
        var branches = new JsonArray();
        // Fall back to the full ID grammar for large catalogs to keep every page reachable.
        string[]? ids = null;
        if (PlanningSessionCreation.CompactWire(state))
        {
            Dictionary<string, string> names = new(StringComparer.Ordinal);
            if (includeNames) DiscoveryNameMenu(state, out names);
            var allowed = KnownOperationContracts(state).Select(contract => TaskOperations.Id(contract))
                .Concat(DescriptorCandidates(state, PlanningDiscoveryFocus.VisiblePages(state)).Select(c => c.Operation!.Id))
                .Concat(names.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if (allowed.Sum(id => id.Length + 3) <= 1024) ids = allowed;
        }
        JsonObject Operations(int minimum) => ids switch
        {
            null => Strings(state, minimum, maximum),
            [] => EmptyArray(),
            _ => PlanningSchemas.Array(PlanningSchemas.Enum(ids), minimum, maximum)
        };
        if (ids is not [] && PlanningSessionCreation.CompactWire(state))
        {
            // Prefer a single producer. A connected multi-operation fragment
            // remains available, including setup and failure cleanup.
            var single = Operations(1);
            single["maxItems"] = 1;
            AddBinding(["operation"], single, OptionalGroup());
            if (maximum is not 1 && ids is not { Length: 1 })
                AddBinding(["compose"], Operations(2), OptionalGroup());
            AddBinding(composedKinds, Operations(1), OptionalGroup());
        }
        else if (ids is not []) AddBinding(["operation", .. composedKinds], Operations(1), OptionalGroup());
        if (!groups.IsEmpty) AddBinding(["call"], Operations(0), PlanningSchemas.Enum([.. groups]));
        AddBinding(localKinds, EmptyArray(), PlanningSchemas.Type("null"));
        if (!groups.IsEmpty) AddBinding(composedKinds, EmptyArray(), PlanningSchemas.Enum([.. groups]));
        if (DiscoveryCloseCanProgress(state))
            AddBinding(["close"], EmptyArray(), PlanningSchemas.Type("null"), ClosurePresentation(state).CloseScope
                ? PlanningSchemas.Array(PlanningSchemas.Enum(State(state).CurrentStep!.Scope), 0, 1) : EmptyArray());

        var schema = PlanningSchemas.Object(
            ("discoveryRequests", DiscoveryReads(state, context) is { } reads ? PlanningSchemas.Nullable(reads) : PlanningSchemas.Type("null")),
            ("evidenceRequests", PlanningSchemas.Nullable(PlanningSchemas.Array(Text(state, 2048), 1, 8))),
            ("reselectStep", CanReselectDiscovery(state) ? PlanningSchemas.Nullable(new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 512 }) : PlanningSchemas.Type("null")),
            ("clarifications", PlanningSchemas.Nullable(PlanningSchemas.Clarifications(PlanningTokenThresholds.OptimizationAdvisory(state.Request)))),
            ("binding", PlanningSchemas.Nullable(new JsonObject { ["anyOf"] = branches })));

        JsonObject OptionalGroup() => groups.IsEmpty ? PlanningSchemas.Type("null") : PlanningSchemas.Nullable(PlanningSchemas.Enum([.. groups]));
        void AddBinding(string[] kinds, JsonObject operations, JsonObject group, JsonObject? closes = null)
        {
            // Absent and fixed-null values decode identically. Keep every
            // selectable group and scope in the branch that can actually use it.
            var compact = PlanningSessionCreation.CompactWire(state);
            List<(string, JsonObject)> fields = [("kind", PlanningSchemas.Enum(kinds)), ("operationIds", operations)];
            if (!compact || group["type"]?.ToString() != "null") fields.Add(("groupId", group));
            if (!compact || closes is not null) fields.Add(("closeScopes", closes ?? PlanningSchemas.Type("null")));
            branches.Add((JsonNode)PlanningSchemas.Object([.. fields]));
        }
        if (CanReportCapabilityGap(state))
        {
            schema["properties"]!["capabilityGap"] = PlanningSchemas.Nullable(PlanningSchemas.Object(
                ("requirementId", PlanningSchemas.Enum(State(state).CurrentStep!.RequirementIds.ToArray())),
                ("missingEffect", Text(state, 512)), ("compositionConsidered", Text(state, 768))));
            schema["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("capabilityGap"));
        }
        schema["description"] = DescriptionKnowledgePrefix + DescriptionKnowledgeHash(DescriptionKnowledge(state, state.Discovery.Pages.Count));
        ConstrainDiscoveryEvidence(state, context, schema);
        // An unbound initial cursor has no retained consumer contract yet.
        // Binding exposes the full typed suspension choice in the next draft.
        ConstrainReselectionSchema(state, schema, abandonOnly: PlanningSessionCreation.CompactWire(state) &&
            state.Plan is null && State(state).CurrentStep is { Kind: null, OperationIds.Count: 0 } &&
            State(state).SuspendedSteps is not { Count: > 0 });
        return schema;
    }

    internal static bool CanReportCapabilityGap(PlanningSession state) =>
        PlanningDiscoveryFocus.Enabled(state) && State(state).CurrentStep!.RequirementIds.Count > 0 &&
        state.Discovery.Sources.Count > 0 && state.Discovery.Sources.All(source =>
            PlanningDiscoveryFocus.CompleteDirectoryCount(state, source.Id) is not null);

    private static IEnumerable<JsonObject> AvailableSourceDirectoryRequests(PlanningSession state, JsonObject context)
    {
        var knownSources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (address, page) in context["evidence"] as JsonObject ?? [])
        {
            if (page is not JsonObject || !address.StartsWith("page:sources:", StringComparison.Ordinal) ||
                page["offset"] is not JsonValue position || !position.TryGetValue<int>(out var offset) ||
                offset < 0 || offset >= state.Discovery.Sources.Count ||
                address != "page:sources:" + offset.ToString(CultureInfo.InvariantCulture) ||
                !JsonNode.DeepEquals(page, SourceDescriptors(state, offset))) continue;
            foreach (var row in page["items"]!.AsArray().OfType<JsonObject>())
                if (row["descriptionComplete"]!.GetValue<bool>()) knownSources.Add(row["id"]!.ToString());
        }
        // A complete original source description supplies the same justification
        // as reading it separately. Only its current source/focus/cursor tuples apply.
        return knownSources.Count == 0 ? [] : ProviderRequestOptions(state)
            .Where(option => option.Available && knownSources.Contains(option.SourceId)).Select(ProviderRequestIdentity);
    }

    internal static bool CanReselectDiscovery(PlanningSession state)
    {
        var construction = state.Construction!; var step = State(state).CurrentStep;
        if (step is null || step.DiscoveryComplete ||
            (step.Kind != "operation" && !(step.Kind is null)) || construction.Candidate is not null ||
            state.EditablePaths is not null || state.Request.Options["automatic_correction"]?.ToString() == "false" ||
            !PlanningModelCalls.HasDraftRepairCapacity(state, construction.DraftCorrections)) return false;
        var diagnosed = state.Diagnostics.Any(d => d.Required);
        if (!diagnosed && !PlanningModelCalls.HasRepairCapacity(state)) return false;
        return diagnosed || state.Discovery.Sources.Count == 0 || ContractDescriptors(state).Count > 0 ||
            state.Discovery.Pages.Any(p => p.Query == step.Objective) || (construction.Evidence?.Select(pair => pair.Key).Any(key =>
                key.StartsWith("page:operations:", StringComparison.Ordinal) || key.StartsWith("page:sources:", StringComparison.Ordinal) ||
                key.StartsWith("description:", StringComparison.Ordinal) || key.StartsWith("source-description:", StringComparison.Ordinal)) ?? false);
    }

    private static bool LoadProviderRequestEvidence(PlanningSession state, string address, out JsonNode? value)
    {
        value = null;
        if (!address.StartsWith("page:provider-requests:", StringComparison.Ordinal)) return false;
        if (State(state).CurrentStep is null) return true;
        if (address.Split(':') is not ["page", "provider-requests", _, var cursor] ||
            !int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) || offset < 0 ||
            address != ProviderRequestAddress(state, offset)) return true;
        value = ProviderRequestPage(state, offset);
        return true;
    }
}
