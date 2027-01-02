using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    private const int EvidencePageSize = 4;
    private const int EvidenceDirectorySize = 6;
    private const string HistoryPrefix = "page:retained-";

    // The durable originals belong to the session. A cursor can only select a
    // presentation of those bytes. It cannot run the original evidence action.
    private static JsonObject? WorkingEvidence(PlanningSession state, string purpose, out JsonObject? directory)
    {
        directory = null;
        var construction = state.Construction!;
        if (construction.Evidence is not { Count: > 1 } originals) return construction.Evidence?.DeepClone().AsObject();
        var readingField = construction.InspectedEvidenceWindow?.Any(address => address.StartsWith("schema:", StringComparison.Ordinal)) == true;
        static bool ContractPage(string address) => address.StartsWith("schema-page:", StringComparison.Ordinal) ||
            address.StartsWith("port-page:", StringComparison.Ordinal) || address.StartsWith("description:", StringComparison.Ordinal);
        var readingPage = purpose == PlanningConstruction.DraftPurpose && construction.InspectedEvidenceWindow?.Any(ContractPage) == true;
        var pageInspection = purpose == DiscoveryPurpose && PlanningSessionCreation.CompactWire(state);
        if (!pageInspection && !readingPage && !readingField && originals.Count <= 8 && ModelRequestAdmission.EstimateTokens(Encoding.UTF8.GetByteCount(originals.ToJsonString())) * 2 <=
            PlanningConstructionInputPolicy.ForPresentation(state.Request, purpose).TargetInputTokens)
            return originals.DeepClone().AsObject();
        var compact = State(state);
        var step = compact.CurrentStep;
        var required = CurrentPrerequisiteAddresses(state);
        if (step is not null)
        {
            required.UnionWith(step.InputTaskIds.Concat(step.DependencyTaskIds).Select(id => "task:" + id));
            foreach (var binding in step.Inputs.SelectMany(value => TaskPlanCompiler.Values(value)))
                if (binding.Kind is "output" or "present" && binding.Source is { } source) required.Add("task:" + source);
            foreach (var operation in step.OperationIds)
            {
                if (FindContract(state, operation) is not { } contract) continue;
                var identity = ContractIdentity(operation, contract.Version);
                required.Add("contract:" + identity);
                required.UnionWith(step.SchemaPointers.Select(pointer => "schema:" + identity + ":" + pointer));
            }
            required.UnionWith(step.OutputNames.Select(name => "output:" + name));
            required.Add("scope:" + step.Scope);
            if (step.GroupId is { } group) required.Add("group:" + group);
        }
        else required.Add("page:interfaces:" + compact.InterfaceOffset.ToString(CultureInfo.InvariantCulture));
        required.UnionWith((step?.RequirementIds ?? CurrentBlock(state)?.RequirementIds ?? []).Select(id => "requirement:" + id));
        var lastRead = construction.InspectedEvidenceWindow ?? originals.TakeLast(1).Select(pair => pair.Key).ToList();
        required.UnionWith(lastRead);
        // A short list can contain a large archived original beside a live
        // interface or a chain of normative description pages. Preserve the
        // active directories and their selectable bindings in this decision.
        if (originals.Count <= 8 && !pageInspection)
            required.UnionWith(originals.Select(item => item.Key).Where(address =>
                !address.StartsWith("original:", StringComparison.Ordinal) && !address.StartsWith("originalScope:", StringComparison.Ordinal) &&
                !address.StartsWith("source:", StringComparison.Ordinal) && !address.StartsWith("requirement:", StringComparison.Ordinal) &&
                !((readingPage || readingField) && (ContractPage(address) ||
                    purpose == PlanningConstruction.DraftPurpose && address.StartsWith("schema:", StringComparison.Ordinal)))));
        var active = new JsonObject();
        var historical = new List<string>();
        foreach (var (address, value) in originals)
        {
            if (required.Contains(address) && !((address.StartsWith("task:", StringComparison.Ordinal) || address.StartsWith("scope:", StringComparison.Ordinal)) &&
                construction.InspectedEvidenceWindow?.Contains(address) != true && step?.InputTaskIds.Contains(address[5..]) != true && address != "scope:" + step?.Scope &&
                !CurrentPrerequisiteAddresses(state).Contains(address) &&
                ModelRequestAdmission.EstimateTokens(Encoding.UTF8.GetByteCount(value?.ToJsonString() ?? "")) >
                    PlanningConstructionInputPolicy.ForPresentation(state.Request, purpose).TargetInputTokens / 2))
                active[address] = value?.DeepClone();
            else historical.Add(address);
        }
        if (historical.Count == 0) return active;
        // Keep the description, ports and selected schema fields of an exact
        // operation adjacent. The version is part of the grouping key.
        var ordered = historical.OrderBy(Family, StringComparer.Ordinal).ThenBy(key => key, StringComparer.Ordinal).ToArray();
        var pages = ordered.Chunk(EvidencePageSize).ToArray();
        // Existing content cursors retain their original identity across an
        // upgrade. The enclosing issued model request also pins its decision.
        var basis = DecisionBasis(state, version: 2);
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        var selected = construction.RetainedEvidencePage;
        var index = 0;
        if (selected?.Split(':') is ["page", var kind, var position, _] && kind is "retained-values" or "retained-index" or "retained-item" &&
            int.TryParse(position, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) &&
            offset < (kind == "retained-item" ? ordered.Length : pages.Length) &&
            selected == Token(kind["retained-".Length..], offset))
            index = (kind == "retained-item" ? offset / EvidencePageSize : offset) / EvidenceDirectorySize * EvidenceDirectorySize;
        string Token(string kind, int offset)
        {
            IEnumerable<string> keys = kind switch
            {
                "values" => pages[offset],
                "item" => [ordered[offset]],
                _ => pages.Skip(offset).Take(EvidenceDirectorySize).SelectMany(page => page)
            };
            var identity = new JsonArray(basis);
            foreach (var key in keys)
            {
                if (!hashes.TryGetValue(key, out var hash))
                    hashes[key] = hash = PlanningGraphCompiler.Fingerprint(originals[key]?.ToJsonString() ?? "null");
                identity.Add((JsonNode)new JsonArray(key, hash));
            }
            return HistoryPrefix + kind + ":" + offset.ToString(CultureInfo.InvariantCulture) + ":" +
                PlanningGraphCompiler.Fingerprint(identity.ToJsonString());
        }
        // Only this directory can resolve a historical selection. A cursor
        // from another version or decision must never address a new original.
        var choices = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var requested = new JsonObject();
        var rows = new JsonArray();
        directory = new JsonObject { ["total"] = historical.Count, ["items"] = rows };
        for (var i = index; i < Math.Min(pages.Length, index + EvidenceDirectorySize); i++)
        {
            var token = Token("values", i);
            choices[token] = pages[i];
            var entries = new JsonArray();
            foreach (var (member, address) in pages[i].Index())
            {
                var item = Token("item", i * EvidencePageSize + member);
                choices[item] = [address];
                var entry = new JsonObject { ["original"] = address, ["evidence"] = item };
                if (address.StartsWith("original:", StringComparison.Ordinal) || address.StartsWith("originalScope:", StringComparison.Ordinal) ||
                    originals[address] is JsonObject original && original["contextRole"]?.ToString() == "invalidated_original")
                    entry["status"] = "invalidated_original";
                entries.Add((JsonNode)entry);
                if (selected == token || selected == item) requested[address] = originals[address]?.DeepClone();
            }
            rows.Add((JsonNode)new JsonObject { ["items"] = entries, ["evidence"] = token });
        }
        if (requested.Count > 0)
        {
            // Compare whole pages, newest first. Charge the fixed overhead
            // once on the final request. All earlier reads share one allowance.
            var comparison = new JsonObject();
            foreach (var prior in PreviousHistoryReads(state, purpose, selected!))
            {
                if (!choices.TryGetValue(prior, out var keys)) break;
                var additions = keys.Where(key => !requested.ContainsKey(key)).ToArray();
                if (additions.Length == 0) continue;
                foreach (var key in additions) comparison[key] = originals[key]?.DeepClone();
                var bytes = Encoding.UTF8.GetByteCount(comparison.ToJsonString());
                if (ModelRequestAdmission.EstimateTokens(bytes) - ModelRequestAdmission.EstimateTokens(0) >
                    PlanningConstructionInputPolicy.ForPresentation(state.Request, purpose).TargetInputTokens / 3) break;
                foreach (var key in additions) requested[key] = originals[key]?.DeepClone();
            }
            directory["values"] = requested;
        }
        if (index > 0) directory["previous"] = Token("index", index - EvidenceDirectorySize);
        if (index + EvidenceDirectorySize < pages.Length) directory["next"] = Token("index", index + EvidenceDirectorySize);
        return active;

        static string Family(string address)
        {
            var parts = address.Split(':', 3);
            return parts is ["contract" or "description" or "schema" or "port-page" or "schema-page", var identity, ..]
                ? "operation:" + identity : parts[0];
        }
    }

    // Only fill spare space after the complete mandatory decision is packed.
    // These are read-only views. They grant no selection, cursor or edit rights.
    private static LLMRequest PresentSupportingEvidence(PlanningSession state, LLMRequest request, JsonObject page,
        string purpose, long bytes, Func<LLMRequest, long> measure)
    {
        if (purpose == "replan" || state.Construction is not { Candidate: null } construction ||
            state.Plan is null || state.EditablePaths is not null || state.Diagnostics.Any(item => item.Required)) return request;
        var step = State(state).CurrentStep;
        var selecting = purpose == ImplementationPurpose;
        if (selecting != (step is null)) return request;
        var delayed = PlanningProgress.DeliveryDelay(state) is not null;
        if (selecting && !delayed && (State(state).ReplacementScope is not null || construction.RebuildTasks.Count != 0)) return request;
        var phase = PlanningConstructionInputPolicy.ForPresentation(state.Request, purpose);
        var baseline = ModelRequestAdmission.EstimateTokens(bytes);
        // Speculative previews should not fill the gap reserved for an
        // explicit read. A stalled delivery still receives recovery evidence.
        var limit = !delayed && PlanningSessionCreation.CompactWire(state) &&
            !PlanningTokenThresholds.OptimizationAdvisory(state.Request) ? phase.TargetInputTokens : phase.MaxInputTokens;
        var remaining = Math.Min(phase.TargetInputTokens / 4, limit - baseline);
        if (remaining <= 0) return request;
        var offered = PlanningModelCalls.OfferedEvidence(request.StructuredOutputSchema!);
        var scope = step?.Scope;
        var symbols = new TaskPlanSymbols(state.Plan);
        var producers = step is null ? [] : step.DependencyTaskIds
            .Concat(step.Inputs.SelectMany(TaskPlanCompiler.Values)
                .Where(value => value.Kind is "output" or "present").Select(value => value.Source).OfType<string>())
            .Distinct(StringComparer.Ordinal).ToList();
        if (scope is not null && (producers.Count > 0 || step!.OperationIds.Count > 0 || step.Inputs.Count > 0 ||
            construction.RetainedEvidencePage is not null) && symbols.FindScope(scope)?.Owner is { } owner) producers.Add(owner.Id);
        var checkpoints = new HashSet<string>(StringComparer.Ordinal);
        // The selected block and its explicit result dependencies identify relevant
        // producers before a technical binding exists. A directory entry alone
        // grants no such relevance. Only exact, currently offered tasks qualify.
        if (selecting || purpose == DiscoveryPurpose)
        {
            for (var index = construction.Checkpoints.Count - 1; index >= 0 && producers.Count < EvidencePageSize; index--)
            {
                if (!IsCurrentBlockCheckpoint(state, index) && SelectedCheckpointResult(state, index) is null) continue;
                var checkpoint = construction.Checkpoints[index];
                checkpoints.Add($"page:checkpoint-contribution:{index}:0");
                checkpoints.Add($"page:checkpoint:{index}");
                checkpoints.Add($"page:checkpoint-fragment:{index}:0");
                foreach (var id in checkpoint.TaskIds)
                {
                    if (!offered.Contains("task:" + id) || producers.Contains(id) ||
                        CurrentProducerOwner(construction.Checkpoints, id) != checkpoint || !symbols.Tasks.ContainsKey(id)) continue;
                    producers.Add(id);
                    if (producers.Count == EvidencePageSize) break;
                }
            }
        }
        var contracts = (step?.OperationIds ?? []).Concat(producers.Where(symbols.Tasks.ContainsKey)
            .Select(id => symbols.Tasks[id].Task.Operation).OfType<string>()).Distinct(StringComparer.Ordinal)
            .Select(id => FindContract(state, id) is { } contract ? ContractIdentity(id, contract.Version) : null)
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (!delayed && producers.Count == 0 && contracts.Count == 0 && checkpoints.Count == 0 && construction.RetainedEvidencePage is null) return request;
        var exports = symbols.Scopes.Where(site => site.Source.Outputs.Count > 0 &&
            (site.Path == scope || site.Owner is { } control && producers.Contains(control.Id)))
            .Select(site => ScopeInterfaceAddress(site.Path, false, ScopeInterfaceVersion(state.Plan, construction.OpenScopes, site.Path), 0)).ToArray();
        var retained = (page["retainedEvidence"]?["items"] as JsonArray ?? []).OfType<JsonObject>()
            .SelectMany(row => row["items"]!.AsArray().OfType<JsonObject>().Where(item => item["status"] is null &&
                (offered.Contains(row["evidence"]!.ToString()) || offered.Contains(item["evidence"]!.ToString()))))
            .Select(item => item["original"]!.ToString()).ToHashSet(StringComparer.Ordinal);
        var supporting = new JsonObject();
        // Once delivery falls behind, resolve the offered rejection and producer
        // directory together. Reading either by hand cannot repair the defect.
        var linked = delayed ? offered.Where(address => address.StartsWith("rejected:", StringComparison.Ordinal) ||
            address.StartsWith("page:producer-index:", StringComparison.Ordinal)) : [];
        var candidates = linked.Concat(exports).Concat(producers.Select(id => "task:" + id)).Append("scope:" + scope)
            .Concat(checkpoints).Concat(retained).Concat(offered.Order(StringComparer.Ordinal)).Distinct(StringComparer.Ordinal);
        foreach (var address in candidates)
        {
            if (supporting.Count >= EvidencePageSize || remaining <= 0) break;
            if (!offered.Contains(address) && !retained.Contains(address) || page["evidence"]?[address] is not null ||
                page["retainedEvidence"]?["values"]?[address] is not null) continue;
            JsonNode? value;
            try
            {
                value = address.Split(':', 3) switch
                {
                    ["scope-exports", ..] when exports.Contains(address) && LoadScopeInterfaceEvidence(state, address, out var fields) => fields,
                    ["page", "checkpoint-contribution" or "checkpoint" or "checkpoint-fragment", _] when checkpoints.Contains(address) =>
                        LoadEvidence(state, address, out var checkpoint) ? checkpoint : null,
                    ["rejected", _] or ["page", "producer-index", _] when delayed =>
                        LoadEvidence(state, address, out var original) ? original : null,
                    ["task", var id] when producers.Contains(id) && symbols.Tasks.ContainsKey(id) =>
                        PlanningConstruction.LocatedTaskNode(symbols, id),
                    ["scope", var path] when path == scope && page["scopeContext"] is null =>
                        PlanningConstruction.ScopeEvidence(state, path),
                    ["schema" or "port-page" or "schema-page" or "description", var identity, ..] when contracts.Contains(identity) =>
                        LoadContractEvidence(state, address, recordSchemaSelection: false),
                    _ => null
                };
            }
            catch (PlanningResponseException) { continue; }
            if (value is null || retained.Contains(address) && !JsonNode.DeepEquals(construction.Evidence?[address], value)) continue;
            var cost = ModelRequestAdmission.EstimateTokens(Encoding.UTF8.GetByteCount(address) + Encoding.UTF8.GetByteCount(value.ToJsonString()))
                - ModelRequestAdmission.EstimateTokens(0);
            if (cost > remaining) continue;
            supporting[address] = value;
            remaining -= cost;
        }
        if (supporting.Count == 0) return request;
        var context = page.DeepClone().AsObject();
        context["supportingEvidence"] = supporting;
        var trial = new LLMRequest
        {
            Prompt = request.Prompt[..request.Prompt.LastIndexOf('\n')] + "\n" + PlanningJsonTransport.Prompt(context),
            StructuredOutputSchema = request.StructuredOutputSchema!.DeepClone()
        };
        return ModelRequestAdmission.EstimateTokens(measure(trial)) <= limit ? trial : request;
    }

    private static IEnumerable<JsonObject> RecentDecisions(PlanningSession state, string purpose, bool sameEvidence = true)
    {
        if (state.StrategyAttempts is not { Count: > 0 } attempts || attempts[^1]["usefulState"]?.ToString() is not { } useful) yield break;
        var block = State(state).CurrentBlockId;
        var basis = attempts[^1]["cycleBasis"]?.ToString();
        for (var i = attempts.Count - 1; i >= 0; i--)
        {
            var attempt = attempts[i];
            if (sameEvidence && attempt["usefulState"]?.ToString() != useful || attempt["phase"]?.ToString() != purpose ||
                attempt["blockId"]?.ToString() != block || attempt["cycleBasis"]?.ToString() != basis ||
                attempt["strategy"]?["action"] is not JsonObject action) yield break;
            yield return action;
        }
    }

    private static string? HistoryRead(JsonObject action) =>
        action["evidenceRequests"] is JsonArray { Count: 1 } read && read[0]?.ToString() is { } token &&
        token.StartsWith(HistoryPrefix, StringComparison.Ordinal) ? token : null;

    private static bool NavigationRequested(PlanningSession state, string purpose, string field) =>
        RecentDecisions(state, purpose, sameEvidence: false)
            .FirstOrDefault(action => action["evidenceRequests"] is not JsonArray { Count: > 0 })?[field] is JsonObject choice &&
        choice["kind"]?.ToString() == "navigate" && state.StrategyAttempts![^1]["cycleBasis"]?.ToString() == DecisionBasis(state);

    private static IEnumerable<string> PreviousHistoryReads(PlanningSession state, string purpose, string selected)
    {
        if (!PlanningOptimizationThresholds.RepeatsAdvisory(state) || state.RequestMeasurements is null) yield break;
        // A replacement draft is billed as replan but recorded against the
        // original draft decision. A rejected extension changed no bindings.
        var decision = purpose == "replan" ? PlanningConstruction.DraftPurpose : purpose;
        var reads = RecentDecisions(state, decision)
            .TakeWhile(action => HistoryRead(action) is not null || purpose == "replan" && action["extension"] is not null)
            .Select(HistoryRead).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        if (reads.Length < 2 || reads[0] != selected || state.StrategyAttempts![^1]["cycleBasis"]?.ToString() != DecisionBasis(state)) yield break;
        foreach (var token in reads.Skip(1)) yield return token;
    }

    private static void PresentCurrentInterfacePages(PlanningSession state, JsonObject inspected, JsonObject shown)
    {
        // An archived page can describe a former producer. Only the current
        // accepted directory can reissue bindings, through the ordinary compiler.
        if (state.Plan is null || state.Construction!.Candidate is not null || State(state).CurrentStep is not null) return;
        foreach (var (address, value) in inspected.ToArray())
        {
            // Only exact, current declarations can move from history into
            // the existing decision contract. Archive bytes carry no authority.
            if (address.StartsWith("group:", StringComparison.Ordinal) && value is JsonObject &&
                JsonNode.DeepEquals(value, GroupInterface(state, address[6..])) ||
                address.StartsWith("page:operations:", StringComparison.Ordinal) && value is JsonObject &&
                JsonNode.DeepEquals(value, KnownOperationPages(state).FirstOrDefault(page => page.Address == address).Page))
            {
                inspected.Remove(address);
                shown[address] = value;
                continue;
            }
            if (address.Split(':') is not ["page", "interfaces", var position] || value is not JsonArray { Count: > 0 } ||
                !int.TryParse(position, NumberStyles.None, CultureInfo.InvariantCulture, out var offset)) continue;
            var current = InterfaceDirectory(state, null, offset);
            if (!JsonNode.DeepEquals(value, current)) continue;
            inspected.Remove(address);
            shown[address] = current;
        }
    }

    private static IEnumerable<string> HistoryChoices(JsonNode? directory)
    {
        if (directory?["items"] is not JsonArray pages) yield break;
        foreach (var row in pages.OfType<JsonObject>())
        {
            yield return row["evidence"]!.GetValue<string>();
            foreach (var entry in row["items"]!.AsArray()) yield return entry!["evidence"]!.GetValue<string>();
        }
        foreach (var key in new[] { "previous", "next" })
            if (directory[key] is JsonValue token) yield return token.GetValue<string>();
    }

    internal static IEnumerable<string> OfferedHistoryChoices(PlanningSession state, JsonObject context)
    {
        var directory = context["retainedEvidence"];
        if (directory?["items"] is not JsonArray pages) return HistoryChoices(directory);
        var selectedPage = context["stalledEvidence"] is not null ||
            state.Construction?.RetainedEvidencePage is { } selected && HistoryChoices(directory).Contains(selected, StringComparer.Ordinal);
        var displayed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in pages.OfType<JsonObject>())
        {
            var entries = page["items"]!.AsArray();
            var visible = 0;
            foreach (var entry in entries)
            {
                if (!AlreadyShown(entry!["original"]!.GetValue<string>())) continue;
                displayed.Add(entry["evidence"]!.GetValue<string>());
                visible++;
            }
            if (visible == entries.Count) displayed.Add(page["evidence"]!.GetValue<string>());
        }
        return HistoryChoices(directory).Where(address => !displayed.Contains(address));

        bool AlreadyShown(string key)
        {
            if (state.Construction!.Evidence?.TryGetPropertyValue(key, out var original) != true) return false;
            return directory["values"] is JsonObject history && history.TryGetPropertyValue(key, out var value) && JsonNode.DeepEquals(original, value) ||
                (selectedPage || key.StartsWith("page:operations:", StringComparison.Ordinal)) &&
                context["evidence"] is JsonObject active && active.TryGetPropertyValue(key, out var current) && JsonNode.DeepEquals(original, current);
        }
    }

    internal static bool SelectHistoryPage(PlanningSession state, IReadOnlyList<string> requests, string purpose)
    {
        if (!requests.Any(address => address.StartsWith(HistoryPrefix, StringComparison.Ordinal))) return false;
        _ = WorkingEvidence(state, purpose, out var directory);
        if (requests.Count != 1 || !HistoryChoices(directory).Contains(requests[0], StringComparer.Ordinal))
            PlanningConstruction.Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "Select one exact retained evidence page from the current directory.");
        state.Construction!.RetainedEvidencePage = requests[0];
        return true;
    }
}
