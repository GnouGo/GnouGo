using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;
using GnOuGo.Flow.Planning.Capabilities;

namespace GnOuGo.Flow.Planning;

// These are non-executable views of retained producer contracts. Neither discovery
// descriptors nor a projected schema replaces the catalog used by the compiler.
internal static partial class PlanningCompactConstruction
{
    private const int ContractDirectoryPageSize = 8;
    private const int ContractDescriptorPageSize = 2;
    private const int CompactContractDescriptorPageSize = 4;
    private const int SourceDirectoryPageSize = 2;
    private const int ContractDescriptionPageSize = 2048;
    private const int CompactCompoundInputBytes = 2048;

    // Keep canonical directory bytes and their issued continuation addresses intact.
    // Composition describes one provider's implementation, never an invocation grant.
    private static void AddNavigationCompositions(PlanningSession state, JsonObject context, bool known)
    {
        var pages = new[] { context[known ? "knownOperations" : "descriptors"], context["describedOperations"] }
            .Concat((context["evidence"] as JsonObject ?? []).Where(p => p.Key.StartsWith("page:operations:", StringComparison.Ordinal)).Select(p => p.Value));
        var visible = pages.SelectMany(page => page?["items"] as JsonArray ?? []).OfType<JsonObject>()
            .ToLookup(row => (row["id"]?.ToString(), row["version"]?.ToString()), row => row["hash"]?.ToString());
        if (visible.Count == 0) return;
        var entries = new JsonArray();
        if (known)
        {
            foreach (var capability in KnownOperationContracts(state).Where(c => c.Composition is not null))
            {
                var operation = TaskOperations.Describe(capability);
                if (visible[(operation.Id, operation.Version)].Contains(ContractHash(capability)))
                    Add(operation, capability.Server, capability.Composition);
            }
        }
        else
        {
            foreach (var summary in DescriptorCandidates(state, PlanningDiscoveryFocus.VisiblePages(state)))
                Add(summary.Operation!, summary.SourceId, summary.Composition);
        }
        if (entries.Count > 0) context["operationCompositions"] = entries;

        void Add(PlanningOperation operation, string? source, McpCapabilityComposition? composition)
        {
            if (composition is null || !visible.Contains((operation.Id, operation.Version))) return;
            entries.Add((JsonNode)new JsonObject { ["id"] = operation.Id, ["version"] = operation.Version, ["source"] = source,
                ["composition"] = JsonSerializer.SerializeToNode(composition, PlanningJsonContext.Default.McpCapabilityComposition) });
        }
    }

    internal static JsonObject SourceDescriptors(PlanningSession state, int offset = 0)
    {
        if (offset < 0 || offset > state.Discovery.Sources.Count)
            PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "The capability-source directory offset is outside the retained metadata.");
        return new JsonObject
        {
            ["offset"] = offset, ["total"] = state.Discovery.Sources.Count,
            ["items"] = new JsonArray(state.Discovery.Sources.Skip(offset).Take(SourceDirectoryPageSize).Select(source =>
            {
                var description = NavigationDescription(source.Description);
                return (JsonNode)new JsonObject
                {
                    ["id"] = source.Id, ["description"] = description,
                    ["descriptionComplete"] = description.Length == source.Description.Length,
                    ["descriptionEvidence"] = "source-description:" + Uri.EscapeDataString(source.Id) + "@" + PlanningGraphCompiler.Fingerprint(source.Description) + ":0"
                };
            }).ToArray()),
            ["next"] = offset + SourceDirectoryPageSize < state.Discovery.Sources.Count ? "page:sources:" + (offset + SourceDirectoryPageSize).ToString(CultureInfo.InvariantCulture) : null
        };
    }

    internal static IEnumerable<CapabilitySummary> DescriptorCandidates(PlanningSession state, IEnumerable<CapabilityPage> pages) =>
        pages.Where(page => state.Discovery.Sources.Count == 0 || state.Discovery.Sources.Any(source => source.Id == page.SourceId))
            .SelectMany(page => page.Capabilities.Where(summary => summary.SourceId == page.SourceId))
            .Concat((state.Catalog?.Capabilities ?? []).Where(c => c.Kind == "registered").Select(c =>
                new CapabilitySummary(c.Id, "runtime", c.Method ?? c.StepType, c.Description, c.StepType,
                    c.EffectKind, c.Version, c.Composition, PlanningCapabilityArguments.Editable(c), c.ArtifactContract)))
            .Where(c => c.Operation is not null && state.Catalog!.AllowedStepTypes.Contains(c.StepType) &&
                !state.Catalog.Policy.DeniedCapabilityIds.Contains(c.Id))
            .GroupBy(c => c.Operation!.Id, StringComparer.Ordinal)
            .Where(group => group.Count() == 1 || group.Select(summary => JsonSerializer.Serialize(summary, PlanningJsonContext.Default.CapabilitySummary))
                .Distinct(StringComparer.Ordinal).Take(2).Count() == 1)
            .Select(group => group.First());

    internal static JsonArray ContractDescriptors(PlanningSession state, int offset = 0, int count = ContractDescriptorPageSize, bool concise = false, bool retained = false)
    {
        var step = state.Construction!.Compact!.CurrentStep!;
        var query = CapabilityRelevance.Query(step.Objective);
        var pages = !retained
            ? PlanningDiscoveryFocus.VisiblePages(state).Where(page => page.Query == step.Objective && page.ProducedArtifactKind is null)
            : PlanningDiscoveryFocus.VisiblePages(state);
        var ranked = CapabilityRelevance.Rank(DescriptorCandidates(state, pages), query).ToArray();
        if (offset < 0 || offset > ranked.Length)
            PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "The operation directory offset is outside the retained metadata.");
        return new(ranked.Skip(offset).Take(count).Select(c =>
        {
            var operation = c.Operation!;
            var identity = ContractIdentity(operation.Id, operation.Version);
            var description = NavigationDescription(operation.Description);
            var descriptor = new JsonObject
            {
                ["id"] = operation.Id, ["version"] = operation.Version,
                ["name"] = c.Name, ["effect"] = c.EffectKind,
                ["description"] = description,
                ["descriptionComplete"] = description.Length == operation.Description.Length,
                ["descriptionEvidence"] = "description:" + identity + ":0"
            };
            if (concise) { descriptor.Remove("description"); descriptor.Remove("descriptionComplete"); }
            return (JsonNode)descriptor;
        }).ToArray());
    }

    internal static JsonObject ContractDescriptorPage(PlanningSession state, int offset = 0, bool retained = false) =>
        new() { ["offset"] = offset,
            ["items"] = ContractDescriptors(state, offset, CompactContractDescriptorPageSize, concise: true, retained: retained),
            ["descriptionsOmitted"] = true };

    private static void RetainInspectedOperationPages(PlanningSession state, JsonObject inspected, JsonObject retained)
    {
        if (Encoding.UTF8.GetByteCount(retained.ToJsonString()) >= ContinuedScopePreviewBytes) return;
        foreach (var (address, value) in inspected)
        {
            if (!address.StartsWith("page:operations:", StringComparison.Ordinal) || retained.ContainsKey(address) ||
                value is not JsonObject page || page["offset"] is not JsonValue position || !position.TryGetValue<int>(out var offset) || offset < 0) continue;
            // A retained directory may span several queries. Its optional
            // preview can be outside the much smaller current step directory.
            JsonObject current;
            try { current = ContractDescriptorPage(state, offset); }
            catch (PlanningResponseException) { continue; }
            if (OperationPageAddress(current) != address || !JsonNode.DeepEquals(current, value)) continue;
            retained[address] = current;
            if (Encoding.UTF8.GetByteCount(retained.ToJsonString()) > ContinuedScopePreviewBytes) retained.Remove(address);
        }
    }

    private static void RetainInspectedContractPages(PlanningSession state, JsonObject inspected, JsonObject retained, bool continuing)
    {
        if (State(state).CurrentStep is not { DiscoveryComplete: true, OperationIds.Count: > 0 } step ||
            Encoding.UTF8.GetByteCount(retained.ToJsonString()) >= ContinuedScopePreviewBytes) return;
        HashSet<string>? companionDescriptions = null;
        // On continuation the newest page is often the next level of a directory
        // the draft is still traversing. Preserve read order across checkpoints.
        var firstContractPage = retained.Count;
        foreach (var (address, original) in continuing ? inspected.Reverse() : inspected)
        {
            if (retained.ContainsKey(address) || original is not JsonObject page || page["id"]?.ToString() is not { } id ||
                page["version"]?.ToString() is not { } version) continue;
            var parts = address.Split(':', 3);
            if (parts.Length != 3 || parts[0] is not ("description" or "schema-page" or "port-page") ||
                parts[1] != ContractIdentity(id, version)) continue;
            var selected = step.OperationIds.Contains(id, StringComparer.Ordinal);
            if (!selected)
            {
                if (!continuing || parts[0] != "description") continue;
                companionDescriptions ??= (CompanionOperationNavigation(state)?["items"] as JsonArray ?? [])
                    .Select(row => row!["descriptionEvidence"]!.ToString()).ToHashSet(StringComparer.Ordinal);
                if (!companionDescriptions.Contains(address)) continue;
            }
            JsonNode? current;
            try
            {
                if (selected && parts[0] == "description") _ = ExactContract(state, id, version);
                current = LoadContractEvidence(state, address, recordSchemaSelection: false);
            }
            catch (PlanningResponseException) { continue; }
            if (current is null || !JsonNode.DeepEquals(current, original)) continue;
            if (continuing) retained.Insert(firstContractPage, address, current);
            else retained[address] = current;
            if (Encoding.UTF8.GetByteCount(retained.ToJsonString()) > ContinuedScopePreviewBytes) retained.Remove(address);
        }
    }

    private static JsonObject? CompanionOperationNavigation(PlanningSession state)
    {
        if (State(state).CurrentStep is not { OperationIds.Count: > 0 } step)
            return null;
        var companions = PlanningDiscoveryFocus.VisiblePages(state).Where(page => page.Query == step.Objective && page.ProducedArtifactKind is null)
            .SelectMany(page => page.Capabilities).Where(capability => capability.Operation is not null &&
                state.Catalog!.AllowedStepTypes.Contains(capability.StepType) && !state.Catalog.Policy.DeniedCapabilityIds.Contains(capability.Id) &&
                !step.OperationIds.Contains(capability.Operation.Id, StringComparer.Ordinal))
            .Select(capability => (capability.Operation!.Id, capability.Operation.Version)).ToHashSet();
        if (companions.Count == 0) return null;
        var page = ContractDescriptorPage(state);
        var items = new JsonArray();
        var navigation = new JsonObject { ["items"] = items, ["directory"] = OperationPageAddress(state, 0),
            ["next"] = OperationDirectoryContinuation(state, page) };
        // A projected directory is navigation only. Preserve canonical pages and
        // whole row values; omitted rows remain behind their exact directory link.
        foreach (var item in page["items"]!.AsArray().Where(item => companions.Contains((item!["id"]!.ToString(), item["version"]!.ToString()))))
        {
            items.Add(item!.DeepClone());
            if (Encoding.UTF8.GetByteCount(navigation.ToJsonString()) > ContractDescriptionPageSize) items.RemoveAt(items.Count - 1);
        }
        return navigation;
    }

    internal static JsonObject? DescribedOperationChoices(PlanningSession state)
    {
        if (State(state).CurrentStep is not { } step) return null;
        var reads = state.Construction!.EvidenceRequests.ToHashSet(StringComparer.Ordinal);
        var ranked = CapabilityRelevance.Rank(DescriptorCandidates(state, PlanningDiscoveryFocus.VisiblePages(state)), CapabilityRelevance.Query(step.Objective))
            .Where(capability => capability.Operation!.Version == capability.Version).ToArray();
        var described = ranked.Where(capability => state.Construction.Evidence is { Count: > 0 } &&
            reads.Contains(PlanningConstruction.EvidenceBatchFingerprint(state,
                ["description:" + ContractIdentity(capability.Operation!.Id, capability.Operation.Version) + ":0"]))).ToArray();
        // A new objective needs its own provider response, but does not erase
        // immutable operation metadata already returned by those providers.
        // These bounded descriptions remain selection aids, never resolved
        // contracts, new reads, or authority to execute.
        var earlier = PlanningDiscoveryFocus.VisiblePages(state).Where(page => page.Query != step.Objective && page.ProducedArtifactKind is null)
            .SelectMany(page => page.Capabilities).Where(capability => capability.Operation is not null)
            .Select(capability => (capability.Id, capability.Operation!.Id, capability.Operation.Version)).ToHashSet();
        var cached = step.BaseHash == PlanningConstruction.Hash(state.Plan)
            ? ranked.Where(capability => earlier.Contains((capability.Id, capability.Operation!.Id, capability.Operation.Version)))
                .Select(CachedDescription).OfType<JsonObject>().ToArray() : [];
        var accepted = AcceptedProducerOperationChoices(state).ToArray();
        var choices = accepted.Concat(cached).Concat(described.Select(capability =>
        {
            var row = new JsonObject { ["id"] = capability.Operation!.Id, ["name"] = capability.Name, ["effect"] = capability.EffectKind };
            if (capability.Composition is not null) row["version"] = capability.Operation.Version;
            return row;
        })).DistinctBy(item => item["id"]!.ToString(), StringComparer.Ordinal).ToArray();
        if (choices.Length == 0) return null;
        var items = new JsonArray();
        var navigation = new JsonObject { ["total"] = choices.Length, ["complete"] = false, ["items"] = items };
        foreach (var choice in choices.Take(CompactContractDescriptorPageSize))
        {
            items.Add((JsonNode)choice);
            if (Encoding.UTF8.GetByteCount(navigation.ToJsonString()) > ContractDescriptionPageSize) items.RemoveAt(items.Count - 1);
        }
        navigation["complete"] = items.Count == choices.Length;
        if (items.Count != choices.Length)
        {
            AddRemainingChoiceLink();
            while (items.Count > 0 && Encoding.UTF8.GetByteCount(navigation.ToJsonString()) > ContractDescriptionPageSize)
            { items.RemoveAt(items.Count - 1); AddRemainingChoiceLink(); }
        }
        return navigation;

        JsonObject? CachedDescription(CapabilitySummary capability)
        {
            var operation = capability.Operation!;
            var identity = ContractIdentity(operation.Id, operation.Version);
            var address = "description:" + identity + ":0";
            var contract = state.Construction.Evidence?["contract:" + identity];
            var description = NavigationDescription(operation.Description);
            var complete = description == operation.Description;
            bool shown;
            try
            {
                if ((state.Catalog?.Capabilities ?? []).Concat(state.Discovery.Resolved).Any(contract => TaskOperations.Id(contract) == operation.Id) &&
                    ExactContract(state, operation.Id).Version != operation.Version) return null;
                var original = OperationDescription(state, operation.Id, operation.Version, identity, 0);
                shown = complete && original["next"] is null && original["text"]?.ToString() == description &&
                    contract?["description"]?.ToString() == description && ContractEvidenceCurrent(state, "contract:" + identity, contract);
            }
            catch (PlanningResponseException) { return null; }
            var row = new JsonObject { ["id"] = operation.Id, ["version"] = operation.Version,
                ["name"] = capability.Name, ["effect"] = capability.EffectKind, ["description"] = description, ["descriptionComplete"] = complete };
            if (!shown || CurrentPrerequisiteAddresses(state).Contains(address)) row["descriptionEvidence"] = address;
            return row;
        }
        void AddRemainingChoiceLink()
        {
            var visible = items.Select(item => item!["id"]!.ToString()).ToHashSet(StringComparer.Ordinal);
            foreach (var retained in (state.Construction.Evidence ?? []).Where(pair => pair.Key.StartsWith("page:operations:", StringComparison.Ordinal)))
                foreach (var item in retained.Value?["items"] as JsonArray ?? [])
                    if (item?["id"] is { } id) visible.Add(id.ToString());
            foreach (var retained in (state.Construction.Evidence ?? []).Where(pair => pair.Key.StartsWith("description:", StringComparison.Ordinal)))
                if (retained.Value?["id"] is { } id) visible.Add(id.ToString());
            var remaining = choices.Where(choice => !visible.Contains(choice["id"]!.ToString())).ToArray();
            var all = ContractDescriptors(state, count: int.MaxValue, concise: true, retained: true);
            var omitted = all.Select((item, index) => (item, index)).FirstOrDefault(pair =>
                remaining.Any(choice => choice["id"]!.ToString() == pair.item!["id"]!.ToString()));
            if (omitted.item is null)
            {
                // A resolved accepted producer need not occur in any discovery
                // page. Its original description still has an exact address.
                if (remaining.FirstOrDefault()?["descriptionEvidence"] is { } address) navigation["next"] = address.DeepClone();
                else navigation.Remove("next");
                return;
            }
            var page = ContractDescriptorPage(state, omitted.index, retained: true);
            navigation["next"] = "page:operations:" + PlanningGraphCompiler.Fingerprint(page.ToJsonString()) + ":" +
                omitted.index.ToString(CultureInfo.InvariantCulture);
        }
    }

    private static IEnumerable<JsonObject> AcceptedProducerOperationChoices(PlanningSession state)
    {
        if (state.Plan is null) yield break;
        var accepted = new TaskPlanSymbols(state.Plan);
        foreach (var id in State(state).CurrentStep!.InputTaskIds.Distinct(StringComparer.Ordinal))
        {
            if (!accepted.Tasks.TryGetValue(id, out var site) || site.Task.Kind != "operation" || site.Task.Operation is null) continue;
            PlanningCapability capability;
            try { capability = ExactContract(state, site.Task.Operation); }
            catch (PlanningResponseException) { continue; }
            var operation = TaskOperations.Describe(capability);
            // Cached identity is navigation only, not a new read, automatic
            // operation selection or a replacement for exact contract admission.
            yield return new JsonObject
            {
                ["id"] = operation.Id, ["version"] = operation.Version,
                ["name"] = capability.Method ?? capability.StepType, ["effect"] = capability.EffectKind,
                ["descriptionEvidence"] = "description:" + ContractIdentity(operation.Id, operation.Version) + ":0"
            };
        }
    }

    internal static string OperationPageAddress(PlanningSession state, int offset) =>
        OperationPageAddress(ContractDescriptorPage(state, offset));

    private static string OperationPageAddress(JsonObject page) =>
        "page:operations:" + PlanningGraphCompiler.Fingerprint(page.ToJsonString()) + ":" + page["offset"]!.GetValue<int>().ToString(CultureInfo.InvariantCulture);

    internal static JsonArray ContractViews(PlanningSession state, bool useCandidate = false)
    {
        var continuation = EligibleContinuationAssociations(state).LastOrDefault();
        return new(SelectedContracts(state).Select(capability =>
        {
            var view = ContractView(state, capability, useCandidate);
            if (continuation is not null && ContinuationViewFields(state, continuation, capability) is not null)
                view["prerequisiteView"] = new JsonObject { ["continuationId"] = continuation.Id,
                    ["binding"] = "Associate this operation's whole result. The host will select the retained fields by exact path." };
            else if (continuation is not null && RequiredFieldOutsidePrerequisite(capability.OutputSchema, continuation.Prerequisite.ExpectedType) is { } extra)
                view["wholeResultMismatch"] = new JsonObject { ["continuationId"] = continuation.Id,
                    ["requiredFieldOutsideExpectedType"] = extra.DeepClone() };
            if (capability.Composition is { } composition)
                view["composition"] = JsonSerializer.SerializeToNode(composition, PlanningJsonContext.Default.McpCapabilityComposition);
            return (JsonNode)view;
        }).ToArray());
    }

    internal static JsonArray RepairContractEvidence(PlanningSession authority, PlanningRepairContext.Selection selected, string? inputPath = null)
    {
        var result = new JsonArray();
        foreach (var tasks in selected.Tasks.Select(id => selected.Symbols.Tasks[id].Task)
                     .Where(task => task.Operation is not null).GroupBy(task => task.Operation!, StringComparer.Ordinal))
        {
            if (FindContract(authority, tasks.Key) is not { } capability) continue;
            var operation = PlanningCapabilityArguments.Editable(capability);
            var identity = ContractIdentity(operation.Id, operation.Version);
            var bound = tasks.SelectMany(task => task.Inputs.Where(input =>
                inputPath is null || inputPath == "/tasks/" + task.Id + "/inputs/" + input.Name))
                .Select(input => input.Name).ToHashSet(StringComparer.Ordinal);
            var contract = new JsonObject
            {
                ["id"] = operation.Id, ["version"] = operation.Version,
                ["descriptionEvidence"] = "description:" + identity + ":0",
                ["inputs"] = CompletePortDirectory(operation.Inputs.Where(port => bound.Contains(port.Name)), identity, "/input"),
                ["selectedInputs"] = new JsonArray(operation.Inputs.Where(port => bound.Contains(port.Name)).Select(port =>
                    (JsonNode)ExactSchemaView(capability, PortPointer("/input", port.Path), siblingsFixed: inputPath is not null)).ToArray()),
                ["outputDirectory"] = "port-page:" + identity + ":/output:0"
            };
            if (PlanningSessionCreation.CompactWire(authority) && contract["selectedInputs"] is JsonArray { Count: > 1 })
            {
                contract["hash"] = ContractHash(capability);
                CompactProducerSchemaMetadata(contract, shareConstraints: true);
            }
            result.Add((JsonNode)contract);
        }
        return result;
    }

    private static IEnumerable<PlanningCapability> SelectedContracts(PlanningSession state)
    {
        foreach (var id in state.Construction!.Compact!.CurrentStep!.OperationIds.Distinct(StringComparer.Ordinal))
            yield return ExactContract(state, id);
    }

    internal static IEnumerable<PlanningCapability> RetainedContracts(PlanningSession state) =>
        (state.Catalog?.Capabilities ?? []).Concat(state.Discovery.Resolved);

    internal static PlanningCapability? UniqueAllowedContract(PlanningSession state, IEnumerable<PlanningCapability> candidates)
    {
        using var rows = candidates.GetEnumerator();
        if (!rows.MoveNext()) return null;
        var original = rows.Current;
        if (state.Catalog is null || !state.Catalog.AllowedStepTypes.Contains(original.StepType) ||
            state.Catalog.Policy.DeniedCapabilityIds.Contains(original.Id) || TaskOperations.Validate(original).Count != 0) return null;
        string? hash = null;
        while (rows.MoveNext())
        {
            var next = rows.Current;
            if (ReferenceEquals(original, next)) continue;
            if (original.Id != next.Id || original.Version != next.Version || (hash ??= ContractHash(original)) != ContractHash(next)) return null;
        }
        return original;
    }

    internal static PlanningCapability? FindContract(PlanningSession state, string operation, string? version = null) =>
        UniqueAllowedContract(state, RetainedContracts(state).Where(c => TaskOperations.Id(c) == operation &&
            (version is null || c.Version == version)));

    private static PlanningCapability ExactContract(PlanningSession state, string operation, string? version = null)
    {
        var match = FindContract(state, operation, version);
        if (match is null)
            PlanningConstruction.Fail("CONSTRUCTION_CONTRACT_UNAVAILABLE", "/construction/compact/currentStep/operationIds",
                "Select an unambiguous, resolved and policy-allowed operation contract at its exact retained version.");
        return match!;
    }

    private static bool ContractEvidenceCurrent(PlanningSession state, string address, JsonNode? retained) =>
        retained?["id"] is { } id && retained["version"] is { } version &&
        address == "contract:" + ContractIdentity(id.ToString(), version.ToString()) &&
        FindContract(state, id.ToString(), version.ToString()) is { } original && retained["hash"]?.ToString() == ContractHash(original);

    private static HashSet<string> ImportedProducerIds(JsonArray interfaces) => interfaces.OfType<JsonObject>()
        .Select(item => (item["binding"] ?? item["value"])?.Deserialize(PlanningJsonContext.Default.TaskValue))
        .OfType<TaskValue>().SelectMany(TaskPlanCompiler.Values)
        .Where(value => value.Kind is "output" or "present" && value.Source is not null)
        .Select(value => value.Source!).ToHashSet(StringComparer.Ordinal);

    private static void AddAcceptedProducerPorts(PlanningSession state, JsonObject[] entries, HashSet<string>? selected = null, TaskPlanSymbols? accepted = null)
    {
        accepted ??= new TaskPlanSymbols(state.Plan!);
        var bytes = 0;
        foreach (var entry in entries)
        {
            if (entry["task"]?.ToString() is not { } id || selected?.Contains(id) == false || !accepted.Tasks.TryGetValue(id, out var site) ||
                site.Task.Kind != "operation" || site.Task.Operation is null || entry["scope"]?.ToString() != site.Scope.Path) continue;
            var capability = ExactContract(state, site.Task.Operation);
            var operation = PlanningCapabilityArguments.Editable(capability);
            entry["operationVersion"] = operation.Version;
            entry["contractHash"] = ContractHash(capability);
            var identity = ContractIdentity(operation.Id, operation.Version);
            entry["descriptionEvidence"] = "description:" + identity + ":0";
            entry["inputDirectory"] = "schema-page:" + identity + ":/input:0";
            AddResultContract(entry, capability, operation, identity);
            AddProducedArtifactPorts(entry, capability, ref bytes);
        }
    }

    internal static void AddProducedArtifactPorts(JsonObject entry, PlanningCapability capability, ref int bytes)
    {
        if (capability.ArtifactContract is not { Produces.Count: > 0 } ||
            TaskOperations.ArtifactPorts(capability)["produces"] is not JsonArray { Count: > 0 } produces) return;
        entry["producesCount"] = produces.Count;
        var length = Encoding.UTF8.GetByteCount(produces.ToJsonString());
        if (produces.Count <= ContractDirectoryPageSize && bytes + length <= ContractDescriptionPageSize)
        {
            entry["produces"] = produces.DeepClone();
            bytes += length;
        }
        else entry["producesOmitted"] = true;
    }

    private static JsonObject SelectionProducerPageContext(PlanningSession state, JsonObject context)
    {
        JsonObject? displayed = null;
        var preview = PlanningSessionCreation.CompactWire(state) ? 2 : ContractDirectoryPageSize;
        var entries = context["interfaces"] as JsonArray ?? [];
        for (var index = 0; index < entries.Count; index++)
        {
            if (entries[index] is not JsonObject entry || entry["kind"]?.ToString() != "operation" ||
                entry["outputs"] is not JsonArray outputs || outputs.Count <= preview ||
                entry["operation"]?.ToString() is not { } operation || entry["operationVersion"]?.ToString() is not { } version) continue;
            var capability = ExactContract(state, operation, version);
            var ports = PlanningCapabilityArguments.Editable(capability).Outputs;
            var identity = ContractIdentity(operation, version);
            displayed ??= context.DeepClone().AsObject();
            var row = displayed["interfaces"]![index]!;
            row["outputCount"] = ports.Count;
            row["next"] = "port-page:" + identity + ":/output:" + preview.ToString(CultureInfo.InvariantCulture);
            row["outputs"] = CompletePortDirectory(ports.Take(preview), identity, "/output");
        }
        if (displayed is null) return context;
        // Fresh requests issue evidence choices from the exact displayed page.
        // The typed continuation retains every omitted port without enumerating
        // all of its evidence addresses in this request's response grammar.
        return displayed;
    }

    private static bool CanInspectProducerContractEvidence(PlanningSession state, PlanningCapability capability, string kind, string tail)
    {
        var output = OutputEvidence(kind, tail);
        return (output || kind == "description" || InputEvidence(kind, tail)) && AcceptedProducerOutput(state, capability, output);
    }

    private static bool AcceptedProducerOutput(PlanningSession state, PlanningCapability capability, bool includeGuardOutputs)
    {
        if (state.Plan is null) return false;
        var compact = State(state);
        var accepted = new TaskPlanSymbols(state.Plan);
        HashSet<string> selected;
        if (compact.CurrentStep is null)
        {
            selected = accepted.Tasks.Values.Skip(compact.InterfaceOffset).Take(4)
                .Where(site => !accepted.Scopes.Any(scope => scope.Owner?.Id == site.Task.Id &&
                    state.Construction!.OpenScopes.Contains(scope.Path, StringComparer.Ordinal)))
                .Select(site => site.Task.Id).ToHashSet(StringComparer.Ordinal);
            // Earlier host-generated interface pages remain in the issued evidence
            // navigation. Revalidate their producer identity rather than making
            // their exact output links disappear when the page cursor advances.
            foreach (var (address, page) in state.Construction!.Evidence ?? [])
                if (address.Split(':') is ["page", "interfaces", var offset] &&
                    int.TryParse(offset, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index >= 0 && page is JsonArray rows)
                    foreach (var row in rows.OfType<JsonObject>())
                        if (row["task"]?.ToString() is { } id && accepted.Tasks.TryGetValue(id, out var site) &&
                            row["scope"]?.ToString() == site.Scope.Path && row["operation"]?.ToString() == site.Task.Operation &&
                            row["operationVersion"]?.ToString() == capability.Version && row["contractHash"]?.ToString() == ContractHash(capability))
                            selected.Add(id);
        }
        else
        {
            selected = ImportedProducerIds(ImportedInterfaces(state, compact.CurrentStep));
            if (state.Construction!.Candidate is { Diagnostics.Count: 0 }) selected.UnionWith(ImportedProducerIds(ActualImportedInterfaces(state)));
            if (includeGuardOutputs && compact.CurrentStep.Kind == "revision" && state.Construction.Candidate?.AuthorizedPaths is { } paths)
            {
                // A branch result can depend on evidence inspected by its enclosing guard even when the old result is a literal.
                foreach (var path in paths)
                {
                    if (!accepted.Values.TryGetValue(path, out var site)) continue;
                    for (var scope = site.Scope; scope is not null; scope = scope.Parent)
                        if (scope.Owner is { Kind: "conditional", Condition: { } guard })
                            selected.UnionWith(TaskPlanCompiler.Values(guard).Where(v => v.Kind is "output" or "present")
                                .Select(v => v.Source).OfType<string>());
                }
            }
        }
        return selected.Any(id => accepted.Tasks.TryGetValue(id, out var site) && site.Task.Kind == "operation" &&
            site.Task.Operation == TaskOperations.Id(capability) &&
            ContractHash(ExactContract(state, site.Task.Operation)) == ContractHash(capability));
    }

    private static bool OutputEvidence(string kind, string tail) => kind switch
    {
        "schema" => tail == "/output" || tail.StartsWith("/output/", StringComparison.Ordinal),
        "schema-page" or "port-page" => tail.StartsWith("/output:", StringComparison.Ordinal) || tail.StartsWith("/output/", StringComparison.Ordinal),
        _ => false
    };

    // Producer input originals explain existing arguments and omitted defaults;
    // they do not select an operation or authorize new input bindings.
    private static bool InputEvidence(string kind, string tail) => kind switch
    {
        "schema" => tail.StartsWith("/input/", StringComparison.Ordinal),
        "schema-page" => tail.StartsWith("/input:", StringComparison.Ordinal) || tail.StartsWith("/input/", StringComparison.Ordinal),
        _ => false
    };

    private static bool FollowsPartialCheckpoint(PlanningSession state, PlanningConstructionStep step, JsonObject rejected)
    {
        if (!PlanningTokenThresholds.OptimizationAdvisory(state.Request) || !step.DiscoveryComplete || step.OperationIds.Count == 0 ||
            rejected["step"] is not JsonObject previous || state.Construction!.Checkpoints.LastOrDefault() is not { Step: { } accepted } checkpoint)
            return false;
        return checkpoint.Fragment["completeBlock"]?.GetValue<bool>() == false && checkpoint.InvalidatedTaskIds.Count == 0 &&
            step.BlockId == State(state).CurrentBlockId && accepted.BlockId == step.BlockId && previous["blockId"]?.ToString() == step.BlockId &&
            accepted.Scope == step.Scope && previous["scope"]?.ToString() == step.Scope && previous["baseHash"]?.ToString() == checkpoint.BaseHash &&
            step.BaseHash == checkpoint.PlanHash && step.BaseHash == PlanningConstruction.Hash(state.Plan);
    }

    private static void RetainArchivedContractEvidence(PlanningSession state, PlanningConstructionStep step, JsonObject inspected, JsonObject retained, bool sameBaseline)
    {
        // A partial contribution changes the plan, while exact contract data for the
        // next selected operations can still match. Leave every prior binding and decision in its journal.
        var candidates = step.DiscoveryComplete
            ? DescriptorCandidates(state, PlanningDiscoveryFocus.VisiblePages(state))
                .Where(c => c.Operation!.Version == c.Version && step.OperationIds.Contains(c.Operation.Id, StringComparer.Ordinal))
            : InspectionCandidates(state);
        var identities = candidates.Select(c => ContractIdentity(c.Operation!.Id, c.Version)).ToHashSet(StringComparer.Ordinal);
        foreach (var (address, original) in inspected)
        {
            var parts = address.Split(':', 3);
            if (parts.Length < 2 || parts[0] is not ("contract" or "schema" or "schema-page" or "port-page" or "description") ||
                !identities.Contains(parts[1]) || !sameBaseline && parts[0] is ("contract" or "description")) continue;
            JsonNode? current;
            try { current = LoadContractEvidence(state, address, recordSchemaSelection: false); }
            catch (PlanningResponseException) { continue; }
            if (current is null || !JsonNode.DeepEquals(original, current)) continue;
            var alreadyRetained = retained.ContainsKey(address);
            retained[address] = current;
            if (!sameBaseline && !alreadyRetained && Encoding.UTF8.GetByteCount(retained.ToJsonString()) > ContinuedScopePreviewBytes)
            {
                retained.Remove(address);
                continue;
            }
            if (parts[0] == "schema" && !step.SchemaPointers.Contains(address, StringComparer.Ordinal)) step.SchemaPointers.Add(address);
        }
    }

    private static JsonObject? ArchiveReselectionEvidence(PlanningSession state, PlanningConstructionStep step)
    {
        var evidence = state.Construction!.Evidence?.DeepClone().AsObject();
        if (!PlanningTokenThresholds.OptimizationAdvisory(state.Request) || !step.DiscoveryComplete || step.SchemaPointers.Count == 0)
            return evidence;
        // Continued drafts still display explicitly inspected input and output branches
        // after their navigation batch is cleared. Retain them for verified reselection.
        var remaining = ContinuedScopePreviewBytes;
        foreach (var address in step.SchemaPointers.AsEnumerable().Reverse())
        {
            var parts = address.Split(':', 3);
            if (parts.Length != 3 || parts[0] != "schema" ||
                !(InputEvidence(parts[0], parts[2]) || OutputEvidence(parts[0], parts[2])) || evidence?.ContainsKey(address) == true) continue;
            var at = parts[1].IndexOf('@');
            if (at <= 0 || !step.OperationIds.Contains(Uri.UnescapeDataString(parts[1][..at]), StringComparer.Ordinal)) continue;
            JsonNode? original;
            try { original = LoadContractEvidence(state, address, recordSchemaSelection: false); }
            catch (PlanningResponseException) { continue; }
            if (original is null) continue;
            var bytes = Encoding.UTF8.GetByteCount(original.ToJsonString());
            if (bytes > remaining) continue;
            (evidence ??= new())[address] = original;
            remaining -= bytes;
        }
        return evidence;
    }

    private static JsonObject ContractView(PlanningSession state, PlanningCapability capability, bool useCandidate)
    {
        var operation = PlanningCapabilityArguments.Editable(capability);
        var identity = ContractIdentity(operation.Id, operation.Version);
        var view = useCandidate ? CandidateContractView(state, capability, operation, identity) :
            DraftContractView(state, capability, operation, identity);
        AddResultContract(view, capability, operation, identity);
        return WithCatalogBindings(view, capability);
    }

    // The projected schema already lists all editable ports in a flat
    // identity mapping. A nested, renamed or catalog-bound port stays explicit.
    internal static bool FlatInputDirectory(JsonObject page) =>
        page["inputSchema"] is JsonObject schema && schema["properties"] is JsonObject fields &&
        page["editableInputs"] is JsonArray ports && ports.Count == fields.Count &&
        ports.All(row => row is JsonObject { Count: 3 } port && port["name"]?.ToString() is { } name &&
            fields.ContainsKey(name) && port["pointer"]?.ToString() == PortPointer("/input", [name]) &&
            port["required"]?.GetValue<bool>() == (schema["required"] as JsonArray ?? []).Any(key => key?.ToString() == name)) &&
        ports.Select(port => port!["name"]!.ToString()).Distinct(StringComparer.Ordinal).Count() == fields.Count;

    private static void AddResultContract(JsonObject view, PlanningCapability capability, PlanningOperation operation, string identity)
    {
        if (capability is { StepType: "mcp.call", OutputSchema.Count: 0 } && operation.Outputs.Count == 0)
        {
            view["opaqueResultBinding"] = "Opaque MCP result. Bind kind=output, source=task ID, port=null. For observed fields use transform extract when available.";
            return;
        }
        view["outputs"] = CompletePortDirectory(operation.Outputs, identity, "/output");
        view["outputDirectory"] = "port-page:" + identity + ":/output:0";
    }

    private static JsonObject WithCatalogBindings(JsonObject view, PlanningCapability capability)
    {
        var suppliedPaths = PlanningCapabilityArguments.SuppliedInputPaths(capability);
        if (suppliedPaths.Length > 0)
        {
            view["catalogSuppliedInputPaths"] = new JsonArray(suppliedPaths.Select(path => (JsonNode?)JsonValue.Create(path)).ToArray());
            view["catalogInputOwnership"] = "The host supplies these request paths at execution, including required fields. Author only the remaining editable inputs.";
        }
        return view;
    }

    private static JsonObject DraftContractView(PlanningSession state, PlanningCapability capability, PlanningOperation operation, string identity)
    {
        var selected = SelectedSchemaPointers(state, capability);
        var omitted = new List<string>();
        var input = ProjectCapabilityInput(state, capability, selected, omitted);
        var inputs = SelectedInputPorts(state, capability, input).ToArray();
        var node = new JsonObject
        {
            ["id"] = operation.Id, ["version"] = operation.Version, ["hash"] = ContractHash(capability),
            // Prose on an actually selected operation can contain normative restrictions.
            // It is retained completely; admission rejects an indivisible oversized view.
            ["description"] = operation.Description, ["effect"] = capability.EffectKind,
            ["inputSchema"] = input,
            ["editableInputs"] = new JsonArray(inputs.Select(p => (JsonNode)new JsonObject
                { ["name"] = p.Name, ["pointer"] = PortPointer("/input", p.Path), ["required"] = p.Required }).ToArray()),
            ["omittedOptionalInputCount"] = omitted.Count,
            ["omittedOptionalInputs"] = new JsonArray(omitted.Take(ContractDirectoryPageSize).Select(p => (JsonNode)new JsonObject
                { ["pointer"] = p, ["evidence"] = "schema:" + identity + ":" + p }).ToArray()),
            ["inputDirectory"] = "schema-page:" + identity + ":/input:0",
            ["artifacts"] = TaskOperations.ArtifactPorts(capability),
            ["view"] = "Editable input branches retain their original constraints. For a needed omittedOptionalInputs pointer, submit its evidence ID in this draft's evidenceRequests to expand the binding grammar. Output schemas are also retrievable."
        };
        var outputViews = selected.Where(p => p.StartsWith("/output", StringComparison.Ordinal)).ToArray();
        if (outputViews.Length > 0)
            node["selectedOutputs"] = new JsonArray(outputViews.Select(p => (JsonNode)ExactSchemaView(capability, p)).ToArray());
        if (capability.OutputSchema.Count > 0)
        {
            node["outputCount"] = operation.Outputs.Count;
            node["outputSchemaDirectory"] = "schema-page:" + identity + ":/output:0";
        }
        return node;
    }

    private static JsonObject CandidateContractView(PlanningSession state, PlanningCapability capability, PlanningOperation operation, string identity)
    {
        var operationDescription = operation.Description;
        var bindings = BoundInputNames(state, operation.Id);
        var boundPorts = operation.Inputs.Where(p => bindings.Contains(p.Name)).ToArray();
        var repairInputs = RepairingOperationInputs(state, operation.Id);
        // These explicitly incomplete descriptions are navigation aids. Keep their
        // aggregate size bounded even when the fragment binds many exact ports.
        var portDescriptionLimit = Math.Min(192, 768 / Math.Max(1, boundPorts.Length));
        var view = new JsonObject
        {
            ["id"] = operation.Id, ["version"] = operation.Version, ["hash"] = ContractHash(capability), ["effect"] = capability.EffectKind,
            ["description"] = operationDescription,
            ["descriptionComplete"] = operationDescription.Length == operation.Description.Length,
            ["descriptionEvidence"] = "description:" + identity + ":0",
            ["boundInputs"] = new JsonArray(boundPorts.Select(p =>
            {
                var description = p.Schema["description"]?.ToString() ?? "";
                var presented = BoundedDescription(description, portDescriptionLimit);
                return (JsonNode)new JsonObject { ["name"] = p.Name, ["required"] = p.Required, ["type"] = p.Schema["type"]?.DeepClone(),
                    ["description"] = presented, ["descriptionComplete"] = presented.Length == description.Length,
                    ["schemaEvidence"] = "schema:" + identity + ":" + PortPointer("/input", p.Path) };
            }).ToArray()),
            ["artifacts"] = TaskOperations.ArtifactPorts(capability),
            ["deterministicValidation"] = "Original-contract checks are enforced by preflight; consult current diagnostics. These bounded descriptions do not replace original contracts or establish business fulfillment."
        };
        {
            if (capability.Server is { } server) view["server"] = server;
            if (capability.Method is { } method) view["method"] = method;
        }
        {
            // Bound arguments and operations cited by a retained business defect
            // need the same original schema closure used by
            // explicit contract reads: required siblings, coupling and references
            // remain normative. The whole view is subject to request admission.
            view["selectedInputs"] = new JsonArray(operation.Inputs.Where(port => repairInputs || bindings.Contains(port.Name)).Select(port =>
                (JsonNode)ExactSchemaView(capability, PortPointer("/input", port.Path))).ToArray());
            foreach (var input in view["boundInputs"]!.AsArray().OfType<JsonObject>())
            {
                input.Remove("description");
                input.Remove("descriptionComplete");
            }
        }
        return view;
    }

    private static IEnumerable<OperationPort> SelectedInputPorts(PlanningSession state, PlanningCapability capability, JsonObject? projected = null)
    {
        projected ??= ProjectCapabilityInput(state, capability, SelectedSchemaPointers(state, capability), []);
        foreach (var port in PlanningCapabilityArguments.Editable(capability, projected).Inputs)
            if (PlanningSchemaReferences.Read(projected, PortPointer("", port.Path)) is JsonObject)
                yield return port;
    }

    private static HashSet<string> SelectedSchemaPointers(PlanningSession state, PlanningCapability capability)
    {
        var operation = TaskOperations.Describe(capability);
        var prefix = "schema:" + ContractIdentity(operation.Id, operation.Version) + ":";
        var selected = (state.Construction!.Compact!.CurrentStep?.SchemaPointers ?? [])
            .Where(p => p.StartsWith(prefix, StringComparison.Ordinal)).Select(p => p[prefix.Length..]).ToHashSet(StringComparer.Ordinal);
        if (state.Plan is null) return selected;
        var producers = TaskPlanRevisions.Tasks(state.Plan).Where(task => task.Operation == operation.Id).ToArray();
        foreach (var checkpoint in state.Construction.Checkpoints.Where(checkpoint => checkpoint.Step is not null))
        {
            var previous = checkpoint.Step!.SchemaPointers.Where(pointer => pointer.StartsWith(prefix + "/input", StringComparison.Ordinal))
                .Select(pointer => pointer[prefix.Length..]).ToArray();
            if (previous.Length == 0) continue;
            foreach (var producer in producers.Where(producer => CheckpointProducerCurrent(state, checkpoint, producer.Id)))
                foreach (var port in operation.Inputs.Where(port => producer.Inputs.Any(input => input.Name == port.Name)))
                {
                    var root = PortPointer("/input", port.Path);
                    foreach (var pointer in previous)
                        if (pointer == root || pointer.StartsWith(root + "/", StringComparison.Ordinal)) selected.Add(pointer);
                        else if (root.StartsWith(pointer + "/", StringComparison.Ordinal)) selected.Add(root);
                }
        }
        return selected;
    }

    private static JsonObject ProjectCapabilityInput(PlanningSession state, PlanningCapability capability, IReadOnlySet<string> selected, List<string> omitted)
    {
        var operation = PlanningCapabilityArguments.Editable(capability);
        // Keep required producer-declared business ports and tentative bindings,
        // including mappings whose ancestors are optional in the wire schema.
        // This does not ask to repeat every unused descendant of an object port.
        var bound = BoundInputNames(state, operation.Id);
        // A finding may diagnose an absent optional argument. Do not require a
        // separate discovery call before that original argument is representable.
        var repairInputs = RepairingOperationInputs(state, operation.Id);
        var mandatory = operation.Inputs.Where(p => p.Required || bound.Contains(p.Name) || repairInputs).Select(p => PortPointer("/input", p.Path)).ToHashSet(StringComparer.Ordinal);
        var projected = ProjectInputSchema(capability.InputSchema, selected, omitted, mandatory);
        var step = State(state).CurrentStep!;
        if (PlanningSessionCreation.CompactWire(state) && mandatory.Count == 0 && selected.Count == 0 &&
            step is { Kind: "operation", OperationIds: [var id] } && id == operation.Id && omitted.Count != 0)
        {
            // Offer a bounded prefix of exact optional arguments, even for
            // operations with no required fields. All others keep their links.
            var first = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pointer in omitted.Take(3).ToArray())
            {
                var more = new List<string>();
                first.Add(pointer);
                var expanded = ProjectInputSchema(capability.InputSchema, first, more, mandatory);
                if (Encoding.UTF8.GetByteCount(expanded.ToJsonString()) > 1024) break;
                projected = expanded;
                omitted.Clear();
                omitted.AddRange(more);
            }
        }
        // Compound fragments select their operations before drafting their nested
        // calls. Finish a small input directory in place when just one or two
        // branches remain. Keep larger contracts addressable at the same cursor.
        if (omitted.Count is 1 or 2 && step.Kind != "operation" && SupportsBusinessFragment(step.Kind) &&
            step.OperationIds.Contains(operation.Id, StringComparer.Ordinal) && PlanningTokenThresholds.OptimizationAdvisory(state.Request) &&
            Encoding.UTF8.GetByteCount(capability.InputSchema.ToJsonString()) <= CompactCompoundInputBytes)
        {
            var complete = selected.Concat(omitted).ToHashSet(StringComparer.Ordinal);
            omitted.Clear();
            return ProjectInputSchema(capability.InputSchema, complete, omitted, mandatory);
        }
        return projected;
    }

    private static HashSet<string> BoundInputNames(PlanningSession state, string operation)
    {
        if (state.Construction!.Candidate is not { } candidate) return [];
        // Read the current candidate, including reusable groups and repaired
        // bindings, rather than the extension envelope from before its edits.
        var tasks = TaskPlanRevisions.Tasks(candidate.Plan).Where(task => candidate.TaskIds.Contains(task.Id, StringComparer.Ordinal));
        return tasks.Where(task => task.Operation == operation).SelectMany(task => task.Inputs).Select(input => input.Name).ToHashSet(StringComparer.Ordinal);
    }

    private static bool RepairingOperationInputs(PlanningSession state, string operation) =>
        state.Construction?.Candidate is { } candidate && TaskPlanRevisions.Tasks(candidate.Plan).Any(task => task.Operation == operation &&
            candidate.Diagnostics.Any(diagnostic => diagnostic.Required && diagnostic.Code == "CONSTRUCTION_BUSINESS_REVIEW" &&
                diagnostic.Location == "/tasks/" + task.Id));

    // Object properties are the only independently removable branches. Any
    // coupling/conditional keyword keeps its whole containing subtree. A $ref
    // keeps its exact transitive target, never an inferred simplified equivalent.
    internal static JsonObject ProjectInputSchema(JsonObject original, IReadOnlySet<string> selected, List<string> omitted, IReadOnlySet<string>? mandatory = null)
    {
        var projected = ProjectSchemaBranch(original, "/input", selected, omitted, mandatory);
        RetainReferencedSchemas(original, projected);
        return projected;
    }

    private static JsonObject ProjectSchemaBranch(JsonObject source, string path, IReadOnlySet<string> selected,
        List<string> omitted, IReadOnlySet<string>? mandatory = null)
    {
        var result = source.DeepClone().AsObject();
        result.Remove("$defs"); result.Remove("definitions");
        if (selected.Contains(path) || HasCoupledConstraints(source))
        {
            // Copying a complete branch preserves every dependent constraint.
            return source.DeepClone().AsObject();
        }
        if (source["properties"] is JsonObject properties)
        {
            var required = (source["required"] as JsonArray ?? []).Select(n => n!.ToString()).ToHashSet(StringComparer.Ordinal);
            var retained = new JsonObject();
            foreach (var (name, value) in properties)
            {
                var childPath = path + "/properties/" + PlanningSchemaReferences.Escape(name);
                if (required.Contains(name) || selected.Any(p => p == childPath || p.StartsWith(childPath + "/", StringComparison.Ordinal)) ||
                    mandatory?.Any(p => p == childPath || p.StartsWith(childPath + "/", StringComparison.Ordinal)) == true)
                    retained[name] = value is JsonObject child ? ProjectSchemaBranch(child, childPath, selected, omitted, mandatory) : value?.DeepClone();
                else omitted.Add(childPath);
            }
            result["properties"] = retained;
        }
        if (source["items"] is JsonObject items) result["items"] = ProjectSchemaBranch(items, path + "/items", selected, omitted, mandatory);
        return result;
    }

    private static bool HasCoupledConstraints(JsonObject schema) => schema.Any(p => p.Key is
        "allOf" or "anyOf" or "oneOf" or "if" or "then" or "else" or "dependentRequired" or "dependentSchemas" or
        "dependencies" or "minProperties" or "maxProperties" or "patternProperties" or "propertyNames" or
        "unevaluatedProperties" or "not" or "contains" or "prefixItems" or "enum" or "const");

    private static void RetainReferencedSchemas(JsonObject original, JsonObject projected, JsonObject? selected = null)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (References(projected).Concat(selected is null ? [] : References(selected)).FirstOrDefault(r => !seen.Contains(r)) is { } reference)
        {
            seen.Add(reference);
            if (!reference.StartsWith("#/", StringComparison.Ordinal))
            {
                if (reference == "#")
                {
                    projected.Clear(); foreach (var (key, value) in original) projected[key] = value?.DeepClone();
                    return;
                }
                PlanningConstruction.Fail("CONSTRUCTION_SCHEMA_REFERENCE", "/construction/compact", "The original contract has an unsupported non-local schema reference.");
            }
            var segments = reference[2..].Split('/');
            var prefixLength = segments.Length > 1 && segments[0] is "$defs" or "definitions" or "properties" ? 2 : 1;
            var pointer = "/" + string.Join('/', segments.Take(prefixLength));
            var target = PlanningSchemaReferences.Read(original, pointer);
            if (target is null) PlanningConstruction.Fail("CONSTRUCTION_SCHEMA_REFERENCE", pointer, "The original schema reference is unresolved.");
            var destination = projected;
            for (var i = 0; i < prefixLength - 1; i++)
            {
                var name = DecodePointerPart(segments[i]);
                if (destination[name] is not JsonObject) destination[name] = new JsonObject();
                destination = destination[name]!.AsObject();
            }
            destination[DecodePointerPart(segments[prefixLength - 1])] = target!.DeepClone();
        }

        // Annotation/default payloads can themselves contain a property named
        // $ref. Only JSON Schema positions establish a schema dependency.
        static IEnumerable<string> References(JsonObject node) => PlanningSchemaReferences.Walk(node, "", 0)
            .Where(e => e.Schema["$ref"] is JsonValue).Select(e => e.Schema["$ref"]!.ToString());
    }

    internal static JsonNode? LoadContractEvidence(PlanningSession state, string address, bool recordSchemaSelection = true, PlanningSession? producerBasis = null)
    {
        var separator = address.IndexOf(':');
        if (separator < 0) return null;
        var kind = address[..separator];
        if (kind == "source-description") return SourceDescription(state, address[(separator + 1)..]);
        if (kind is not ("contract" or "schema" or "schema-page" or "port-page" or "description")) return null;
        var rest = address[(separator + 1)..];
        var identityEnd = rest.IndexOf(':');
        var identity = identityEnd < 0 ? rest : rest[..identityEnd];
        var at = identity.IndexOf('@');
        if (at <= 0 || at == identity.Length - 1)
            PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "Contract evidence needs its exact operation@version identity.");
        var operation = Uri.UnescapeDataString(identity[..at]);
        var version = Uri.UnescapeDataString(identity[(at + 1)..]);
        if (identity != ContractIdentity(operation, version))
            PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "Use the issued canonical contract identity.");
        var tail = identityEnd < 0 ? "" : rest[(identityEnd + 1)..];
        if (kind == "description")
        {
            if (!int.TryParse(tail, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) || offset < 0)
                PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "Use the issued description address with its nonnegative integer offset.");
            if (recordSchemaSelection && State(state).CurrentStep is null &&
                !CanInspectProducerContractEvidence(producerBasis ?? state, ExactContract(state, operation, version), kind, tail))
                PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "Inspect only an accessible accepted producer before selecting a business step.");
            return OperationDescription(state, operation, version, identity, offset);
        }
        var capability = ExactContract(state, operation, version);
        // Cursor changes within a batch do not change the access originally
        // offered to that batch. Exact contract and permission checks stay live.
        var producerEvidence = recordSchemaSelection && state.Construction!.Compact!.CurrentStep?.OperationIds.Contains(operation, StringComparer.Ordinal) != true &&
            CanInspectProducerContractEvidence(producerBasis ?? state, capability, kind, tail);
        if (recordSchemaSelection && state.Construction!.Compact!.CurrentStep is null && !producerEvidence)
            PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "Select a business step before inspecting its capability contracts.");
        if (kind == "contract" && tail.Length == 0) return ContractView(state, capability, useCandidate: false);
        if (kind == "schema")
        {
            var view = ExactSchemaView(capability, tail);
            if (recordSchemaSelection && !producerEvidence)
            {
                var step = state.Construction!.Compact!.CurrentStep!;
                if (!CanSelectSchemaBranch(state, capability, operation))
                    PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "Select the operation for this substep before requesting its schema branches.");
                if (!step.SchemaPointers.Contains(address, StringComparer.Ordinal)) step.SchemaPointers.Add(address);
            }
            return view;
        }
        if (kind is "schema-page" or "port-page")
        {
            var offsetSeparator = tail.LastIndexOf(':');
            if (offsetSeparator > 0 && int.TryParse(tail[(offsetSeparator + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var page) && page >= 0)
                return kind == "schema-page" ? SchemaDirectory(capability, tail[..offsetSeparator], page) :
                    OperationPortDirectory(capability, tail[..offsetSeparator], page, true);
        }
        PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "Use an issued schema, schema-page, port-page or description evidence address.");
        return null;
    }

    internal static bool IsOriginalDescriptionAddress(string address) =>
        address.StartsWith("description:", StringComparison.Ordinal) || address.StartsWith("source-description:", StringComparison.Ordinal);

    private static bool CanSelectSchemaBranch(PlanningSession state, PlanningCapability capability, string operation) =>
        State(state).CurrentStep!.OperationIds.Contains(operation, StringComparer.Ordinal) ||
        InspectionCandidates(state).Any(c => c.Id == capability.Id && c.Version == capability.Version);

    internal static string? OriginalDescriptionContinuation(PlanningSession state, string address)
    {
        if (!IsOriginalDescriptionAddress(address)) return null;
        var evidence = state.Construction!.Evidence;
        if (evidence is null || evidence[address] is not JsonObject page)
            throw new PlanningResponseException([new("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "An original-description continuation needs its retained page.")]);
        var prefix = address[..(address.LastIndexOf(':') + 1)];
        foreach (var retained in evidence.Where(pair => pair.Key.StartsWith(prefix, StringComparison.Ordinal)))
            if (!JsonNode.DeepEquals(retained.Value, LoadContractEvidence(state, retained.Key, recordSchemaSelection: false)))
                PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests",
                    "The original-description identity, version, hash or continuation no longer matches its retained original.");
        return page["next"]?.GetValue<string>();
    }

    private static JsonObject OperationDescription(PlanningSession state, string operation, string version, string identity, int offset)
    {
        // Discovery needs the original decision evidence before exact contract
        // resolution. Reading retained prose does not admit an executable schema.
        var retained = state.Discovery.Pages.SelectMany(p => p.Capabilities)
            .Concat((state.Catalog?.Capabilities ?? []).Concat(state.Discovery.Resolved).Select(c =>
                new CapabilitySummary(c.Id, c.Server ?? "runtime", c.Method ?? c.StepType, c.Description,
                    c.StepType, c.EffectKind, c.Version, Operation: TaskOperations.Describe(c))))
            .Where(c => c.Operation?.Id == operation && c.Operation.Version == version && c.Version == version &&
                state.Catalog!.AllowedStepTypes.Contains(c.StepType) && !state.Catalog.Policy.DeniedCapabilityIds.Contains(c.Id))
            .Select(c => (c.Id, Description: c.Operation!.Description)).Distinct().ToArray();
        if (retained.Length != 1)
            PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "The retained operation description identity or version is missing, stale or ambiguous.");
        var description = retained[0].Description;
        var text = DescriptionPage(description, offset);
        return new JsonObject { ["id"] = operation, ["version"] = version,
            ["descriptionHash"] = PlanningGraphCompiler.Fingerprint(description),
            ["offset"] = offset, ["totalCharacters"] = description.Length, ["text"] = text,
            ["next"] = offset + text.Length < description.Length ? "description:" + identity + ":" + (offset + text.Length).ToString(CultureInfo.InvariantCulture) : null };
    }

    private static JsonObject SourceDescription(PlanningSession state, string address)
    {
        var offsetSeparator = address.LastIndexOf(':');
        var versionSeparator = address.IndexOf('@');
        if (offsetSeparator < 0 || versionSeparator <= 0 || versionSeparator >= offsetSeparator ||
            !int.TryParse(address[(offsetSeparator + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var offset))
            PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "Use the issued versioned capability-source description address.");
        // The earlier rejection always throws; parse again keeps definite assignment explicit.
        offset = int.Parse(address[(offsetSeparator + 1)..], CultureInfo.InvariantCulture);
        var sourceId = Uri.UnescapeDataString(address[..versionSeparator]);
        var version = address[(versionSeparator + 1)..offsetSeparator];
        var sources = state.Discovery.Sources.Where(s => s.Id == sourceId).ToArray();
        if (sources.Length != 1 || Uri.EscapeDataString(sourceId) != address[..versionSeparator] || PlanningGraphCompiler.Fingerprint(sources[0].Description) != version)
            PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "The source description identity or version is stale or ambiguous.");
        var description = sources[0].Description;
        var text = DescriptionPage(description, offset);
        return new JsonObject { ["id"] = sourceId, ["version"] = version, ["offset"] = offset, ["totalCharacters"] = description.Length,
            ["text"] = text, ["next"] = offset + text.Length < description.Length ? "source-description:" + address[..offsetSeparator] + ":" + (offset + text.Length).ToString(CultureInfo.InvariantCulture) : null };
    }

    private static string DescriptionPage(string description, int offset)
    {
        if (offset < 0 || offset > description.Length || offset > 0 && offset < description.Length && char.IsLowSurrogate(description[offset]) && char.IsHighSurrogate(description[offset - 1]))
            PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "Description offsets must address retained Unicode boundaries.");
        // The helper includes twelve bytes of JSON string framing; preserve the
        // existing 2,048-character ASCII page while bounding escaped text bytes.
        var count = OriginalPageLength(description, offset, ContractDescriptionPageSize, maximumEscapedBytes: ContractDescriptionPageSize + 12);
        return description.Substring(offset, count);
    }

    private static string NavigationDescription(string description)
        => BoundedDescription(description, 192);

    private static string BoundedDescription(string description, int maximum)
        // Reserve enough space for one fully escaped Unicode scalar; an empty
        // navigation excerpt is valid when its exact original remains addressable.
        => maximum < 14 ? "" : description[..OriginalPageLength(description, 0, maximumCharacters: maximum, maximumEscapedBytes: maximum + 12)];

    private static JsonObject ExactSchemaView(PlanningCapability capability, string pointer, bool siblingsFixed = false)
    {
        var entries = PlanningSchemaReferences.Entries(capability).ToArray();
        var entry = entries.SingleOrDefault(e => e.Path == pointer);
        if (entry.Schema is null) PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "Select an existing schema-bearing pointer from this exact contract.");
        var root = pointer.StartsWith("/input", StringComparison.Ordinal) ? capability.InputSchema : capability.OutputSchema;
        var ancestors = entries.Where(e => e.Path != pointer && pointer.StartsWith(e.Path + "/", StringComparison.Ordinal)).ToArray();
        var closure = new JsonObject();
        // Gather references in the original coordinate system without rebasing them.
        RetainReferencedSchemas(root, closure, entry.Schema);
        var operation = TaskOperations.Describe(capability);
        var ancestorViews = new JsonArray(ancestors.Select(a =>
        {
            var constraints = a.Schema.DeepClone().AsObject();
            if (!HasCoupledConstraints(a.Schema))
                foreach (var key in new[] { "properties", "items", "$defs", "definitions" }) constraints.Remove(key);
            RetainReferencedSchemas(root, closure, constraints);
            var view = new JsonObject { ["pointer"] = a.Path, ["constraints"] = constraints };
            // An input field can only be authored in the context of its required
            // siblings. Output field reads need the ancestor requiredness, not
            // unrelated sibling output trees already checked at runtime.
            if (pointer.StartsWith("/input/", StringComparison.Ordinal) && a.Schema["properties"] is JsonObject properties && a.Schema["required"] is JsonArray required)
            {
                // A leaf repair cannot change the other values. Keep their
                // names, requiredness and evidence directory. Coupled constraints
                // still need the complete branch and reference closure.
                if (siblingsFixed && !HasCoupledConstraints(a.Schema))
                {
                    view["fixedSiblingDirectory"] = "schema-page:" + ContractIdentity(operation.Id, operation.Version) + ":" + a.Path + ":0";
                    return (JsonNode)view;
                }
                var siblings = new JsonObject();
                var omitted = new List<string>();
                foreach (var name in required.Select(n => n!.ToString()))
                {
                    var siblingPath = a.Path + "/properties/" + PlanningSchemaReferences.Escape(name);
                    if (pointer == siblingPath || pointer.StartsWith(siblingPath + "/", StringComparison.Ordinal) || properties[name] is not JsonObject sibling) continue;
                    var projected = ProjectSchemaBranch(sibling, siblingPath, new HashSet<string>(StringComparer.Ordinal), omitted);
                    siblings[name] = projected; RetainReferencedSchemas(root, closure, projected);
                }
                if (siblings.Count > 0) view["requiredSiblings"] = siblings;
                if (omitted.Count > 0)
                {
                    var identity = ContractIdentity(operation.Id, operation.Version);
                    view["omittedOptionalSiblingCount"] = omitted.Count;
                    view["omittedOptionalSiblings"] = new JsonArray(omitted.Take(ContractDirectoryPageSize)
                        .Select(path => (JsonNode?)JsonValue.Create("schema:" + identity + ":" + path)).ToArray());
                    view["directory"] = "schema-page:" + identity + ":" + a.Path + ":0";
                }
            }
            return (JsonNode)view;
        }).ToArray());
        var selected = new JsonObject
        {
            ["id"] = operation.Id, ["version"] = operation.Version, ["hash"] = ContractHash(capability), ["pointer"] = pointer,
            ["schema"] = entry.Schema!.DeepClone(), ["ancestors"] = ancestorViews, ["referenceClosure"] = closure,
            ["view"] = siblingsFixed ? "Exact field and ancestor constraints. Independent siblings are fixed and available by directory. References use the original root." :
                "Exact selected original and ancestor constraints with required sibling branches; independent optional sibling descendants are explicitly omitted and addressable. References remain relative to the retained original root. Not a replacement contract."
        };
        // A step may retrieve this row independently of its operation directory.
        // Required fields from the original schema include catalog-owned bindings.
        return pointer == "/input" || pointer.StartsWith("/input/", StringComparison.Ordinal)
            ? WithCatalogBindings(selected, capability) : selected;
    }

    private static JsonObject SchemaDirectory(PlanningCapability capability, string pointer, int offset)
    {
        var selected = PlanningSchemaReferences.Entries(capability).SingleOrDefault(e => e.Path == pointer);
        if (selected.Schema is null) PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "The requested schema directory does not exist.");
        var operation = TaskOperations.Describe(capability);
        var identity = ContractIdentity(operation.Id, operation.Version);
        var children = new List<(string Path, JsonObject Schema)>();
        foreach (var entry in PlanningSchemaReferences.Walk(selected.Schema!, pointer, 0).Skip(1))
            if (children.Count == 0 || !entry.Path.StartsWith(children[^1].Path + "/", StringComparison.Ordinal)) children.Add(entry);
        if (offset > children.Count) PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "The schema directory offset is outside the retained original.");
        return new JsonObject { ["id"] = operation.Id, ["version"] = operation.Version, ["hash"] = ContractHash(capability),
            ["pointer"] = pointer, ["offset"] = offset, ["total"] = children.Count,
            ["items"] = new JsonArray(children.Skip(offset).Take(ContractDirectoryPageSize).Select(e => (JsonNode)new JsonObject
                { ["pointer"] = e.Path, ["type"] = e.Schema["type"]?.DeepClone(), ["evidence"] = "schema:" + identity + ":" + e.Path,
                    ["directory"] = ChildSchemaDirectory(e.Schema, identity, e.Path) }).ToArray()),
            ["next"] = offset + ContractDirectoryPageSize < children.Count ? "schema-page:" + identity + ":" + pointer + ":" + (offset + ContractDirectoryPageSize).ToString(CultureInfo.InvariantCulture) : null };
    }

    private static JsonArray PortDirectory(IEnumerable<OperationPort> ports, string identity, string root) =>
        CompletePortDirectory(ports.Take(ContractDirectoryPageSize), identity, root);

    private static JsonArray CompletePortDirectory(IEnumerable<OperationPort> ports, string identity, string root) => new(ports
        .Select(p => (JsonNode)new JsonObject { ["name"] = p.Name, ["type"] = p.Schema["type"]?.DeepClone(), ["required"] = p.Required,
            ["schema"] = "schema:" + identity + ":" + PortPointer(root, p.Path),
            ["directory"] = ChildSchemaDirectory(p.Schema, identity, PortPointer(root, p.Path)) }).ToArray());

    private static string? ChildSchemaDirectory(JsonObject schema, string identity, string pointer)
        => PlanningSchemaReferences.Walk(schema, pointer, 0).Skip(1).Any() ? "schema-page:" + identity + ":" + pointer + ":0" : null;

    private static JsonObject OperationPortDirectory(PlanningCapability capability, string root, int offset, bool producerOutput = false)
    {
        var operation = PlanningCapabilityArguments.Editable(capability);
        if (root is not ("/input" or "/output"))
            PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "Operation port directories require /input or /output.");
        var ports = root == "/input" ? operation.Inputs : operation.Outputs;
        if (offset < 0 || offset > ports.Count)
            PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "The operation port offset is outside the retained original.");
        var identity = ContractIdentity(operation.Id, operation.Version);
        var result = new JsonObject { ["id"] = operation.Id, ["version"] = operation.Version, ["hash"] = ContractHash(capability),
            ["direction"] = root, ["offset"] = offset, ["total"] = ports.Count,
            ["items"] = PortDirectory(ports.Skip(offset), identity, root),
            ["next"] = offset + ContractDirectoryPageSize < ports.Count
                ? "port-page:" + identity + ":" + root + ":" + (offset + ContractDirectoryPageSize).ToString(CultureInfo.InvariantCulture) : null };
        if (producerOutput && root == "/output" && TaskOperations.ArtifactPorts(capability)["produces"] is JsonArray produces)
        {
            var names = ports.Skip(offset).Take(ContractDirectoryPageSize).Select(port => port.Name).ToHashSet(StringComparer.Ordinal);
            result["produces"] = new JsonArray(produces.Where(item => names.Contains(item!["port"]!.ToString())).Select(item => item!.DeepClone()).ToArray());
        }
        return result;
    }

    private static string PortPointer(string root, IReadOnlyList<string> path) => root + string.Concat(path.Select(p => "/properties/" + PlanningSchemaReferences.Escape(p)));
    internal static string ContractIdentity(string operation, string version) => Uri.EscapeDataString(operation) + "@" + Uri.EscapeDataString(version);
    internal static bool MatchesIssuedOperation(PlanningSession state, string id, JsonObject issued) =>
        FindContract(state, id) is { } contract && issued["id"]?.ToString() == id &&
        issued["version"]?.ToString() == contract.Version && issued["hash"]?.ToString() == ContractHash(contract);

    private static string ContractHash(PlanningCapability capability) => PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(capability, PlanningJsonContext.Default.PlanningCapability));
    private static string DecodePointerPart(string value) => value.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
}
