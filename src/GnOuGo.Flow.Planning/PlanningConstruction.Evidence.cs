using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningConstruction
{
    internal const int TaskDirectoryPageSize = 8;

    internal static JsonArray OriginalScopeLinks(int sequence, JsonNode declaration) => new(
        (declaration["scopes"] as JsonArray ?? []).Select(path => (JsonNode?)JsonValue.Create(
            FormattableString.Invariant($"originalScope:{sequence}:{path}"))).ToArray());

    internal static JsonNode OriginalTaskEvidence(PlanningConstructionInvalidation recorded, PlanTask original)
    {
        var value = TaskNode(original);
        var placement = recorded.Scopes.Single(s => s.Tasks.Contains(original.Id, StringComparer.Ordinal) || s.Always.Contains(original.Id, StringComparer.Ordinal));
        value["scope"] = placement.Path;
        value["phase"] = placement.Always.Contains(original.Id, StringComparer.Ordinal) ? "always" : "tasks";
        value["contextRole"] = "invalidated_original";
        return value;
    }

    private static PlanningConstructionRebuildScope? FindOriginalScope(PlanningConstructionInvalidation history, string path)
    {
        if (history.Scopes.SingleOrDefault(scope => scope.Path == path) is { } recorded) return recorded;
        // A branch with only output bindings has no removed child placement.
        // Its full body is still part of the immutable original control.
        var parts = path.Split('/');
        if (parts.Length < 4 || parts[0] != "" || parts[1] != "tasks" ||
            history.Tasks.SingleOrDefault(task => task.Id == parts[2]) is not { } owner) return null;
        var symbols = new TaskPlanSymbols(new TaskPlan { Root = new() { Tasks = [owner] } });
        if (symbols.Scopes.SingleOrDefault(scope => scope.Path == path && scope.Owner == owner) is not { } child) return null;
        return new() { Path = path, Tasks = child.Source.Tasks.Select(task => task.Id).ToList(),
            Always = child.Source.Always.Select(task => task.Id).ToList(), Outputs = child.Source.Outputs };
    }

    internal static GnOuGo.Flow.Core.Runtime.LLMRequest RepairRequest(PlanningSession state, PlanningSession authority, string? guidance = null)
    {
        var schema = PlanningSchemas.RepairSchema(authority, out var slots, out var permissionHash);
        schema["properties"]!["evidenceRequests"] = PlanningSchemas.Nullable(PlanningSchemas.Array(PlanningSchemas.String(), 1, PlanningOptimizationThresholds.Maximum(state, 8)));
        schema["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("evidenceRequests"));
        var withdrawClaim = HybridWorkflowPlanner.CanWithdrawRejectedClaim(state);
        schema["properties"]!["reselectStep"] = state.Construction!.Candidate?.AuthorizedPaths is null || withdrawClaim
            ? PlanningSchemas.Nullable(new JsonObject { ["type"] = "string", ["maxLength"] = 512 }) : PlanningSchemas.Type("null");
        schema["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("reselectStep"));
        PlanningCompactConstruction.ConstrainReselectionSchema(state, schema, abandonOnly: withdrawClaim);
        var projected = PlanningContractValidation.ProjectStructuredOutputSchema(schema);
        var context = PlanningCompactConstruction.Context(state, useCandidate: true);
        context["repair"] = PlanningRepairContext.Build(authority, slots, permissionHash);
        var observationRepair = slots is [{ Observations: not null }];
        var bindingRepair = !withdrawClaim && (observationRepair || authority.EditablePaths is { Count: > 0 } paths &&
            paths.All(path => path.Split('/') is ["", "tasks", _, "inputs" or "objective" or "requires"]) &&
            paths.Any(path => path.EndsWith("/inputs", StringComparison.Ordinal)) &&
            context["defectProgress"] is JsonArray);
        var recordedRepair = PlanningSessionCreation.CompactWire(state) &&
            authority.Plan is { } held && PlanningBusinessProjection.RecordedSequence(held) is not null &&
            state.Request.Prompt.Length <= 2048 && state.Request.Baseline is null &&
            state.Construction.Compact!.Sources.All(source => source.Kind is not ("answer_page" or "revision_page"));
        if (bindingRepair || recordedRepair) CompactRepair();
        if (bindingRepair && PlanningSessionCreation.CompactWire(state)) ShareBindingEvidence(context);
        void CompactRepair()
        {
            if (context["defectProgress"] is JsonArray findings)
            {
                // Typed slots and the repair authority already carry the immutable
                // baseline. Retain the finding, its exact originals and any changed
                // behavior. Audit hashes and diagnostic pointers stay in the journal.
                foreach (var finding in findings.OfType<JsonObject>())
                {
                    if (JsonNode.DeepEquals(finding["before"], finding["current"]))
                    {
                        finding.Remove("before");
                        if (finding["current"]?["value"] is JsonObject action && action["id"]?.ToString() is { } target &&
                            bindingRepair && authority.EditablePaths!.Any(path => path.StartsWith("/tasks/" + target + "/", StringComparison.Ordinal)) &&
                            context["repair"]!["tasks"]!.AsArray().Any(task => task!["id"]?.ToString() == target))
                            finding.Remove("current");
                    }
                    if (finding["before"]?["value"] is JsonObject earlier && finding["current"]?["value"] is JsonObject current &&
                        earlier.Select(p => p.Key).ToHashSet(StringComparer.Ordinal).SetEquals(current.Select(p => p.Key)))
                    {
                        // This is a lossless field delta on a pair of review snapshots.
                        foreach (var key in earlier.Select(p => p.Key).Where(k => JsonNode.DeepEquals(earlier[k], current[k])).ToArray())
                            earlier.Remove(key);
                        finding["previousFields"] = earlier.DeepClone();
                        finding.Remove("before");
                    }
                    if (finding["current"] is JsonObject snapshot && snapshot["omitted"]?.GetValue<bool>() == false)
                    {
                        if (snapshot["value"] is JsonObject currentTask &&
                            currentTask["operation"]?.ToString() is { } operation &&
                            (context["repair"]?["contracts"] as JsonArray ?? []).Any(contract =>
                                contract!["id"]?.ToString() == operation && contract["version"]?.ToString() is { } version &&
                                currentTask["contract"]?.ToString() == "contract:" + PlanningCompactConstruction.ContractIdentity(operation, version)))
                        {
                            currentTask.Remove("outputDirectory");
                            currentTask.Remove("contract");
                        }
                        snapshot.Remove("hash");
                        snapshot.Remove("bytes");
                    }
                    foreach (var key in finding.Select(p => p.Key).Where(key => key is not
                        ("status" or "explanation" or "targets" or "obligations" or "before" or "current" or "previousFields" or "uncertainty")).ToArray())
                        finding.Remove(key);
                }
            }
            foreach (var item in (context["taskEvidence"]?["items"] as JsonArray ?? []).OfType<JsonObject>())
                if (item["address"] is not null)
                    foreach (var key in item.Select(p => p.Key).Where(key => key is not
                        ("task" or "kind" or "scope" or "phase" or "operation" or "outputs" or "address" or "directory")).ToArray())
                        item.Remove(key);
            context.Remove("maxTasksPerDraft");
            context.Remove("baseHash");
            if (bindingRepair) context.Remove("candidateHash");
            if ((bindingRepair || context["historicalTechnicalRejections"] is not null) && context["repair"]!["contracts"] is JsonArray contracts &&
                context["operations"] is JsonArray operations)
            {
                // The exact used input schemas already accompany the repair
                // slots. Keep any unrelated operations and their full views.
                for (var i = operations.Count - 1; i >= 0; i--)
                    if (contracts.Any(c => JsonNode.DeepEquals(c!["id"], operations[i]!["id"]) &&
                        JsonNode.DeepEquals(c["version"], operations[i]!["version"]))) operations.RemoveAt(i);
                if (context["repair"]!["scopes"]!.AsArray().Any(scope => scope!["directoryEvidence"]?.ToString() == "page:tasks:0"))
                    context.Remove("taskEvidence");
            }
            if (context["step"] is JsonObject cursor)
                foreach (var key in cursor.Select(p => p.Key).Where(key => key is not
                    ("scope" or "objective" or "inputs" or "expectedOutputs" or "prerequisites")).ToArray())
                    cursor.Remove(key);
        }
        if (context["repair"]!["fallbackOutputSlotsByCondition"] is not null)
            guidance += " For a required failure explanation, trace each failed test in the listed entry condition to the observed values available at its fallback output. A presence flag and a nullable value can fail independently. Preserve short-circuit guards and identify evidence that was unavailable.";
        if (state.Construction.Candidate is { LastRejectedRepair: { } rejected } current &&
            rejected["candidate"]?.ToString() == current.Hash && rejected["base"]?.ToString() == current.BaseHash)
        {
            var feedback = rejected.DeepClone();
            if (feedback["repeatedOnSamePlan"]?.GetValue<bool>() == true && state.Plan is not null &&
                current.BaseHash == Hash(state.Plan) && feedback["edits"] is JsonArray edits)
            {
                var accepted = PlanningRepairPatch.Index(JsonSerializer.SerializeToNode(state.Plan, PlanningJsonContext.Default.TaskPlan)!);
                foreach (var edit in edits.OfType<JsonObject>())
                    if (edit["location"]?.ToString() is { } path && authority.RevisionScope.Contains(path, StringComparer.Ordinal) &&
                        PlanningRepairPatch.FindSite(accepted, path) is { } site)
                        edit["acceptedValue"] = PlanningJsonTransport.TaskPlanPart(site.Node?.DeepClone());
            }
            context["repair"]!["lastRejectedPatch"] = feedback;
            guidance += " Use the rejected edits and their diagnostics below. Change only the affected slots. Request missing evidence or use reselection when the issued choices permit it.";
        }
        if (PriorRepairObservations(state) is { } history) context["priorRepairObservations"] = history;
        if (recordedRepair)
        {
            // Keep the entire source, current findings, exact slots, current
            // declarations, prior attempts and requested originals. The task
            // directory in repair.scopes exposes all other immutable declarations.
            context["original"] = state.Request.Prompt;
            context["recordedSequence"] = PlanningBusinessProjection.RecordedSequence(authority.Plan!);
            // The slot context already includes the exact affected declarations.
            // Keep the checkpoint links for every other task without repeating
            // up to sixteen full producer interfaces per requirement.
            foreach (var requirement in (context["requirements"] as JsonArray ?? []).OfType<JsonObject>())
                foreach (var checkpoint in (requirement["acceptedProgress"]?["items"] as JsonArray ?? []).OfType<JsonObject>())
                    if (checkpoint["evidence"] is JsonValue && checkpoint["taskCount"] is JsonValue)
                        checkpoint.Remove("tasks");
            foreach (var name in new[] { "draft", "taskEvidence", "requirementsDirectory", "overallProgress", "rebuild",
                "step", "scopeEvidence", "interfacesDirectory", "interfaces", "frontier", "maxTasksPerDraft" })
                context.Remove(name);
        }
        PlanningCompactConstruction.ConstrainDraftEvidence(state, context, projected);
        var followup = " The complete follow-up must fit its captured phase ceiling; evidence grants no edit authority." +
            (schema["properties"]!["reselectStep"]!["type"]?.ToString() == "null"
                ? " If the change is outside the issued slots, inspect the affected task. Request its findingEvidence address alone for reconsideration. Clarify only missing business information or authority. Keep checkpoint, binding and rollback decisions internal."
                : " If a tentative selection cannot implement the original requirement, use reselectStep alone with a concrete reason. Abandon keeps the scope. When offered, relocate selects the open sequence containing the direct dependencies. Both retain accepted work and requirements.") +
            (withdrawClaim && state.Construction.Candidate!.Hash != state.Construction.Candidate.BaseHash
                ? " If the missing caller return requires a binding outside the slots, use reselectStep with abandon to discard only this tentative fragment. The accepted plan stays fixed. Keep technical scope questions internal."
                : withdrawClaim ? " To check outputs produced by an accepted task, abandon this rejected completion claim and add its consuming check in the open block. The accepted tasks stay fixed and the finding returns to the judge." : "");
        if (!bindingRepair && !recordedRepair)
        {
            var detailed = (guidance is null ? "" : guidance + "\n") + PlanningPrompt.RepairInstructions +
                "\n" + PlanningCompactConstruction.RecursiveTaskBudgetGuidance(state) +
                "\nRequest up to eight related exact evidence addresses as the only action. Read evidence that has yet to be supplied, or request only addresses in findingEvidence to reconsider the finding without editing the plan." + followup;
            var full = PlanningCompactConstruction.Request(state, detailed, context, projected, "replan");
            var prepared = PlanningModelCalls.PrepareRequest(state, "replan", full.Prompt, full.StructuredOutputSchema!.AsObject());
            if (ModelRequestAdmission.EstimateTokens(prepared) <= PlanningConstructionInputPolicy.EffectiveLimit(state.Request, "replan"))
                return full;
            CompactRepair();
            // The tentative extension and diagnostic snapshots are also recorded on the candidate.
            // Reuse the exact typed tasks and current diagnostics for the same failed edit.
            if (context["historicalTechnicalRejections"]?["entries"] is JsonArray entries)
            {
                foreach (var entry in entries.OfType<JsonObject>())
                {
                    if (entry["diagnostic"]?["value"] is JsonObject d && (context["diagnostics"] as JsonArray ?? []).Any(item =>
                        JsonNode.DeepEquals(item?["code"], d["code"]) && (JsonNode.DeepEquals(item?["location"], d["location"]) || (item?["locations"] as JsonArray ?? []).Any(location => JsonNode.DeepEquals(location, d["location"]))) &&
                        JsonNode.DeepEquals(item?["message"], d["message"]))) entry.Remove("diagnostic");
                    foreach (var key in new[] { "baseline", "sourceAndContractsHash", "id", "candidate", "candidateIdentity" })
                        entry.Remove(key);
                    foreach (var key in new[] { "target", "rejectedValue" })
                        if (entry[key] is JsonObject snapshot && snapshot["omitted"]?.GetValue<bool>() == false)
                        {
                            snapshot.Remove("hash");
                            snapshot.Remove("bytes");
                        }
                }
            }
            if (projected["properties"]?["reselectStep"]?["anyOf"] is JsonArray alternatives)
            {
                foreach (var branch in alternatives.Where(a => a?["properties"]?["disposition"]?["enum"]?[0]?.ToString() == "suspend").ToArray())
                    alternatives.Remove(branch);
                if (projected["$defs"] is JsonObject definitions) PlanningSchemas.ResolveDefinitions(projected, definitions);
            }
        }
        if (!bindingRepair && context["draft"] is JsonObject draft && context["repair"]!["tasks"] is JsonArray tasks)
        {
            foreach (var item in (draft["tasks"] as JsonArray ?? []).OfType<JsonObject>())
                if (tasks.OfType<JsonObject>().FirstOrDefault(t => JsonNode.DeepEquals(item["id"], t["id"])) is { } task)
                    foreach (var key in item.Select(p => p.Key).Where(k => k != "id" && task.ContainsKey(k) && JsonNode.DeepEquals(item[k], task[k])).ToArray())
                        item.Remove(key);
        }
        var concise = """
            Correct the cited behavior with one typed edit per affected slot. Preserve unaffected arguments, checks, order, permissions, literals and interfaces. Only issued slots grant edits. Use actual producer fields in lexical scope. Preserve the originals and failure behavior. A requires guard aborts on failure. Findings are advisory. Read unchanged targets in repair.tasks. Request missing exact evidence alone, or only findingEvidence for reconsideration. Clarify missing facts or permissions. Descriptions cannot override policy or schema. Never invent results.
            """;
        if ((context["defectProgress"] as JsonArray ?? []).Any(row => row?["previousFields"] is not null))
            concise += " previousFields gives only the old fields differing from current.value.";
        if (observationRepair)
            concise += " Choose a visible output from repair.observations." +
                (slots[0].OrderedText ? " For concatenation, list references and literals in exact execution order." : "") +
                " To use a different expression, first request task evidence.";
        if (recordedRepair)
            return PlanningCompactConstruction.Request(concise + " taskPositions aligns with taskOrder. Read one task page for other expressions." +
                guidance, context, projected, "replan");
        return PlanningCompactConstruction.Request(state, concise + (bindingRepair ? "" : followup) + guidance,
            context, projected, "replan");
    }

    // Keep the full diagnostic, requirement and repair declarations in one place.
    // References here describe the prompt only. They never enter patch authority.
    private static void ShareBindingEvidence(JsonObject context)
    {
        PlanningCompactConstruction.CompactAuthoringNavigation(context, compactCheckpoints: true);
        var repair = context["repair"]!;
        var contracts = (repair["contracts"] as JsonArray ?? []).OfType<JsonObject>().ToArray();
        if (contracts.Length > 1 && contracts[0]["selectedSchemaView"] is JsonValue view &&
            contracts.All(c => JsonNode.DeepEquals(c["selectedSchemaView"], view)))
        {
            repair["selectedSchemaView"] = view.DeepClone();
            foreach (var contract in contracts) contract.Remove("selectedSchemaView");
        }
        foreach (var producer in (context["interfaces"] as JsonArray ?? [])
            .SelectMany(row => row?["producers"] as JsonArray ?? []).OfType<JsonObject>())
        {
            ShareTask(producer, producer["task"] as JsonObject);
            if (producer["contract"] is not JsonObject used || used["hash"] is null) continue;
            var index = Array.FindIndex(contracts, c => new[] { "id", "version", "hash", "selectedInputs" }
                .All(key => JsonNode.DeepEquals(c[key], used[key])));
            if (index >= 0 && used["selectedInputs"] is JsonArray { Count: > 0 } &&
                used["selectedInputsSharedSchemaMetadata"] is null && contracts[index]["selectedInputsSharedSchemaMetadata"] is null)
            {
                used.Remove("selectedInputs");
                used["selectedInputsPresentedAt"] = $"/repair/contracts/{index}/selectedInputs";
            }
            if (repair["selectedSchemaView"] is { } shared && JsonNode.DeepEquals(used["selectedSchemaView"], shared))
            {
                used.Remove("selectedSchemaView");
                used["selectedSchemaViewPresentedAt"] = "/repair/selectedSchemaView";
            }
        }
        foreach (var (address, entry) in context["evidence"] as JsonObject ?? [])
            if (entry is JsonObject task && address == "task:" + task["id"]) ShareTask(task, task);

        void ShareTask(JsonObject owner, JsonObject? task)
        {
            if (task is null || repair["tasks"] is not JsonArray tasks || task["id"] is null ||
                tasks.FirstOrDefault(t => JsonNode.DeepEquals(t?["id"], task["id"]) &&
                    JsonNode.DeepEquals(t?["scope"], owner["scope"]) && JsonNode.DeepEquals(t?["phase"], owner["phase"])) is not JsonObject same)
                return;
            var fields = task.Where(p => p.Key is not ("id" or "phase" or "scope" or "kind") &&
                p.Value is not null && JsonNode.DeepEquals(same[p.Key], p.Value)).Select(p => p.Key).ToArray();
            if (fields.Sum(key => task[key]!.ToJsonString().Length) <= 128) return;
            foreach (var field in fields) task.Remove(field);
            task["sharedTaskFields"] = new JsonObject
            {
                ["at"] = $"/repair/tasks/{tasks.IndexOf(same)}",
                ["fields"] = new JsonArray(fields.Select(key => (JsonNode)JsonValue.Create(key)!).ToArray())
            };
        }
        foreach (var finding in (context["defectProgress"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (finding["explanation"] is JsonValue explanation && context["diagnostics"] is JsonArray diagnostics &&
                diagnostics.FirstOrDefault(d => JsonNode.DeepEquals(d?["message"], explanation)) is { } diagnostic)
            {
                finding.Remove("explanation");
                finding["explanationPresentedAt"] = $"/diagnostics/{diagnostics.IndexOf(diagnostic)}/message";
            }
            foreach (var item in (finding["obligations"] as JsonArray ?? []).OfType<JsonObject>())
                if (item["original"] is JsonValue original && context["requirements"] is JsonArray requirements &&
                    requirements.FirstOrDefault(r => JsonNode.DeepEquals(r?["id"], item["id"]) &&
                        JsonNode.DeepEquals(r?["original"], original)) is { } requirement)
                {
                    item.Remove("original");
                    item["originalPresentedAt"] = $"/requirements/{requirements.IndexOf(requirement)}/original";
                }
        }
    }

    internal static void LoadEvidence(PlanningSession state, List<string> requests, string? descriptionReadKey = null,
        Func<PlanningSession, LLMRequest>? followup = null, string? purpose = null, JsonNode? issuedDiscoverySchema = null)
    {
        {
            // Resolve and admit on a clone: a rejected batch must not retain a
            // schema selection, page cursor or successful-read fingerprint.
            var probe = PlanningCompactConstruction.CloneTransitionState(state);
            // First reads in a coherent batch retain the same issued knowledge
            // identity as singleton discovery reads. Later rereads still need
            // the existing singleton-only growth proof.
            var descriptionKeys = issuedDiscoverySchema is not null && requests.Count > 1
                ? requests.Where(address => address.StartsWith("description:", StringComparison.Ordinal))
                    .Select(address => PlanningCompactConstruction.DescriptionReadKey(probe, issuedDiscoverySchema,
                        new JsonObject { ["evidenceRequests"] = new JsonArray(address) })).OfType<string>().ToArray()
                : [];
            var discovery = purpose == PlanningCompactConstruction.DiscoveryPurpose;
            var workingPhase = discovery || purpose is PlanningCompactConstruction.ImplementationPurpose or DraftPurpose or "replan";
            var history = workingPhase && PlanningCompactConstruction.SelectHistoryPage(probe, requests, purpose!);
            if (!history)
            {
                LoadEvidenceCore(probe, requests, descriptionReadKey, issuedDiscoverySchema, producerBasis: state);
                if (workingPhase)
                {
                    probe.Construction!.InspectedEvidenceWindow = [.. requests];
                    probe.Construction.RetainedEvidencePage = null;
                }
            }
            foreach (var key in descriptionKeys)
                if (!probe.Construction!.EvidenceRequests.Contains(key, StringComparer.Ordinal)) probe.Construction.EvidenceRequests.Add(key);
            ClearResolvedEvidenceDiagnostics(probe);
            if (followup is not null)
            {
                if (purpose is null) throw new ArgumentException("Evidence admission requires the follow-up purpose.", nameof(purpose));
                AdmitEvidenceFollowup(state, followup(probe), purpose);
            }
            if (followup is not null && !history)
                probe = FollowOriginalContinuations(state, probe, requests, followup, purpose, issuedDiscoverySchema);
            var target = state.Construction!; var accepted = probe.Construction!;
            target.Compact = accepted.Compact;
            target.Evidence = accepted.Evidence;
            target.InspectedEvidenceWindow = accepted.InspectedEvidenceWindow;
            target.RetainedEvidencePage = accepted.RetainedEvidencePage;
            target.EvidenceRequests = accepted.EvidenceRequests;
            target.TaskCursor = accepted.TaskCursor; target.ScopeCursor = accepted.ScopeCursor; target.RequirementCursor = accepted.RequirementCursor;
            foreach (var warning in probe.ThresholdWarnings ?? []) PlanningOptimizationThresholds.Add(state, warning);
            ClearResolvedEvidenceDiagnostics(state);
            return;
        }
    }

    private static PlanningSession FollowOriginalContinuations(PlanningSession state, PlanningSession probe,
        List<string> requests, Func<PlanningSession, LLMRequest> followup, string? purpose, JsonNode? issuedSchema)
    {
        var supplied = requests.ToHashSet(StringComparer.Ordinal);
        // The first fragment page is a preview. An explicit continuation can bring the next
        // exact pages into the same follow-up. Share the byte allowance across all requested chains.
        var pageBytesRemaining = 16 * 1024;
        var pending = new Queue<string>(requests.Where(address => PlanningCompactConstruction.IsOriginalDescriptionAddress(address) ||
            PlanningCompactConstruction.RequestedCheckpointChain(state, address) ||
            purpose == PlanningCompactConstruction.ImplementationPurpose && address.StartsWith("page:operations:", StringComparison.Ordinal) ||
            purpose is DraftPurpose or PlanningCompactConstruction.ImplementationPurpose or PlanningCompactConstruction.DiscoveryPurpose or "replan" &&
                PlanningCompactConstruction.IsContractDirectory(address)));
        while (pending.TryDequeue(out var address))
        {
            // Only host-issued next links from explicitly requested chains are
            // traversed. Exact retained originals also detect stale/cyclic pages.
            var bounded = !PlanningCompactConstruction.IsOriginalDescriptionAddress(address);
            if (bounded && pageBytesRemaining == 0) continue;
            var next = PlanningCompactConstruction.OriginalPageContinuation(probe, address);
            if (next is null || supplied.Contains(next) || supplied.Count == 8 && !PlanningTokenThresholds.OptimizationAdvisory(state.Request)) continue;
            var key = EvidenceBatchFingerprint(probe, [next]);
            var expanded = PlanningCompactConstruction.CloneTransitionState(probe);
            var readKey = DescriptionKey();
            if (probe.Construction!.EvidenceRequests.Contains(key, StringComparer.Ordinal) && readKey is null ||
                readKey is not null && (probe.Construction.EvidenceRequests.Contains(readKey, StringComparer.Ordinal) ||
                    probe.Construction.Compact!.FailedActions.Any(action => action.EndsWith(":" + readKey, StringComparison.Ordinal))))
            {
                // Supplied bytes alone grant no reread authority; use the same
                // knowledge-bound singleton authority as discovery.
                if (probe.Construction.Evidence?.ContainsKey(next) == true)
                    _ = PlanningCompactConstruction.OriginalPageContinuation(probe, next);
                continue;
            }
            LoadEvidenceCore(expanded, [next], readKey, issuedSchema, producerBasis: state);
            expanded.Construction!.InspectedEvidenceWindow?.Add(next);
            _ = PlanningCompactConstruction.OriginalPageContinuation(expanded, next);
            var bytes = bounded ? System.Text.Encoding.UTF8.GetByteCount(PlanningJsonTransport.Prompt(expanded.Construction!.Evidence![next]!)) : 0;
            if (bytes > pageBytesRemaining) continue;
            try { AdmitEvidenceFollowup(state, followup(expanded), purpose!); }
            catch (PlanningResponseException error) when (error.Diagnostics.Count > 0 && error.Diagnostics.All(diagnostic =>
                diagnostic.Code is "CONSTRUCTION_EVIDENCE_LIMIT" or "CONSTRUCTION_REVIEW_ALLOWANCE"))
            {
                // Retain the last admitted whole-page prefix and its exact
                // remaining link. The rejected estimate is never a dispatch.
                continue;
            }
            probe = expanded;
            pageBytesRemaining -= bytes;
            supplied.Add(next);
            pending.Enqueue(next);

            string? DescriptionKey() => issuedSchema is not null && next.StartsWith("description:", StringComparison.Ordinal)
                ? PlanningCompactConstruction.DescriptionReadKey(expanded, issuedSchema,
                    new JsonObject { ["evidenceRequests"] = new JsonArray(next) }) : null;
        }
        if (supplied.Count > requests.Count)
        {
            var batch = EvidenceBatchFingerprint(probe, supplied);
            if (!probe.Construction!.EvidenceRequests.Contains(batch, StringComparer.Ordinal)) probe.Construction.EvidenceRequests.Add(batch);
        }
        return probe;
    }

    private static void ClearResolvedEvidenceDiagnostics(PlanningSession state) => state.Diagnostics.RemoveAll(d =>
        (d.Location == "/evidenceRequests" || d.Location.StartsWith("/evidenceRequests/", StringComparison.Ordinal)) &&
        (d.Code is "CONSTRUCTION_EVIDENCE_UNKNOWN" or "CONSTRUCTION_EVIDENCE_INVALID" or "CONSTRUCTION_EVIDENCE_LIMIT" ||
         d.Code == "PLANNING_RESPONSE_INVALID"));

    internal static void AdmitEvidenceFollowup(PlanningSession state, LLMRequest request, string purpose)
    {
        var limit = PlanningConstructionInputPolicy.EffectiveLimit(state.Request, purpose);

        var measured = PlanningRequestMeasurements.Measure(request, purpose, limit, state.Construction!.Compact?.CurrentStep?.Id);
        if (purpose == GlobalPurpose) measured.BaselineHash ??= state.Construction.Candidate?.BaseHash;
        var measurements = state.RequestMeasurements ??= [];
        var measurement = measurements.SingleOrDefault(item => item.RequestHash == measured.RequestHash);
        if (measurement is null) { measurement = measured; measurements.Add(measurement); }
        PlanningInputWarnings.Record(state, purpose, measurement);
        if (measurement.EstimatedInputTokens > limit)
        {
            measurement.Admission = "rejected_before_dispatch";
            Fail("CONSTRUCTION_EVIDENCE_LIMIT", "/evidenceRequests",
                $"The complete prospective {purpose} request needs {measurement.EstimatedInputTokens} estimated input tokens; its captured ceiling is {limit}. Request a smaller coherent batch or exact separable view.");
        }
        if (purpose is LocalPurpose or GlobalPurpose)
        {
            var required = 1 + (request.RequiredReviewCalls ?? 0);
            var phase = PlanningConstructionPhasePolicies.Resolve(state.Request, purpose);
            if (!PlanningModelCalls.HasCallCapacity(state, required) ||
                !PlanningTokenThresholds.Advisory(state.Request) && PlanningBudgetOptions.Parse(state.Request.Options)?.MaxTotalTokens is { } tokens &&
                tokens - (state.Usage?.TotalTokens ?? 0) < (long)required * (phase.MaxInputTokens + phase.OutputTokens))
            {
                measurement.Admission = "rejected_before_dispatch";
                Fail("CONSTRUCTION_REVIEW_ALLOWANCE", "/evidenceRequests", "The supplied evidence cannot fit the remaining mandatory business review within the retained allowance.");
            }
        }
        var violations = request.StructuredOutputSchema is { } schema
            ? PlanningContractValidation.ValidateSchema(schema, strict: true)
            : ["The follow-up must retain its structured response schema."];
        if (violations.Count != 0)
        {
            measurement.Admission = "rejected_before_dispatch";
            Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests",
                "The prospective follow-up schema is invalid: " + string.Join("; ", violations));
        }
    }

    internal static string EvidenceBatchFingerprint(PlanningSession state, IEnumerable<string> requests) =>
        EvidenceBatchFingerprint(EvidenceBasis(state), requests);

    internal static string EvidenceBasis(PlanningSession state) => Hash(state.Plan) + ":" + state.Construction!.Candidate?.Hash + ":";

    internal static string EvidenceBatchFingerprint(string basis, IEnumerable<string> requests) =>
        PlanningGraphCompiler.Fingerprint(basis + string.Join('\n', requests.Order(StringComparer.Ordinal)));

    internal static JsonNode LocatedTaskNode(TaskPlanSymbols symbols, string id)
    {
        var site = symbols.Tasks[id];
        var node = TaskNode(site.Task);
        node["scope"] = site.Scope.Path;
        node["phase"] = symbols.Phase(id);
        return node;
    }

    internal static JsonObject? ScopeEvidence(PlanningSession state, string path)
    {
        var construction = state.Construction!;
        var plan = construction.Candidate?.Plan ?? state.Plan ?? InitialPlan(state);
        var scope = new TaskPlanSymbols(plan).FindScope(path);
        if (scope is null) return null;
        var value = new JsonObject
        {
            ["path"] = scope.Path, ["parent"] = scope.Parent?.Path, ["owner"] = scope.Owner?.Id,
            ["open"] = (construction.Candidate?.OpenScopes ?? construction.OpenScopes).Contains(scope.Path, StringComparer.Ordinal),
            ["outputs"] = Node(scope.Source.Outputs, PlanningJsonContext.Default.ListTaskOutput),
            ["taskCount"] = scope.Source.Tasks.Count, ["alwaysCount"] = scope.Source.Always.Count,
            ["tasks"] = new JsonArray(scope.Source.Tasks.Take(8).Select(TaskNode).ToArray()),
            ["always"] = new JsonArray(scope.Source.Always.Take(8).Select(TaskNode).ToArray()),
            ["continuation"] = "Use page:tasks:<offset> for the complete task directory; scope children retain their original identities."
        };
        if (path == "/root") value["inputs"] = Node(plan.Inputs, PlanningJsonContext.Default.ListTaskInput);
        if (scope.Group is { } group)
            value["group"] = PlanningCompactConstruction.GroupInterface(state, group.Id, candidate: construction.Candidate is not null);
        return value;
    }

    private static void LoadEvidenceCore(PlanningSession state, List<string> requests, string? descriptionReadKey = null, JsonNode? issuedSchema = null, PlanningSession? producerBasis = null)
    {
        var construction = state.Construction!;
        if (requests.Count < 1 || PlanningOptimizationThresholds.Exceeded(state, "evidence", "evidence_requests", requests.Count, 8) || requests.Distinct(StringComparer.Ordinal).Count() != requests.Count)
            Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "Request distinct original evidence identities; the captured ordinary limit is eight.");
        var basis = EvidenceBasis(state);
        var key = EvidenceBatchFingerprint(basis, requests);
        if (descriptionReadKey is not null && (requests.Count != 1 || !requests[0].StartsWith("description:", StringComparison.Ordinal) ||
            !descriptionReadKey.StartsWith("description-read:" + key + ":", StringComparison.Ordinal)))
            Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "Description-read authority must match the exact single evidence address.");
        if (construction.EvidenceRequests.Contains(descriptionReadKey ?? key, StringComparer.Ordinal))
            Fail("REPLAN_NO_PROGRESS", "/evidenceRequests", descriptionReadKey is null
                ? "This evidence batch was already supplied for the same candidate."
                : "This evidence batch was already supplied for the same candidate and retained knowledge.");
        var members = requests.Select(r => EvidenceBatchFingerprint(basis, [r])).ToArray();
        if (descriptionReadKey is null &&
            (members.All(m => construction.EvidenceRequests.Contains(m, StringComparer.Ordinal)) ||
             requests.Where((r, i) => r.StartsWith("description:", StringComparison.Ordinal) &&
                 construction.EvidenceRequests.Contains(members[i], StringComparer.Ordinal)).Any()))
            Fail("REPLAN_NO_PROGRESS", "/evidenceRequests",
                "Regrouping supplied evidence is not progress. An original description reread requires its exact captured knowledge authority.");
        var plan = construction.Candidate?.Plan ?? state.Plan ?? new TaskPlan();
        var symbols = new TaskPlanSymbols(plan);
        // Explicitly requested originals remain available for this decision.
        // Admission checks the whole union on the clone before it is accepted.
        var result = construction.Evidence is { } retained ? retained.DeepClone().AsObject() : new JsonObject();
        foreach (var request in requests)
        {
            var split = request.IndexOf(':');
            if (split <= 0 || request.Length > 2048 && !PlanningTokenThresholds.OptimizationAdvisory(state.Request)) Fail("CONSTRUCTION_EVIDENCE_INVALID", "/evidenceRequests", "Use a declared evidence identity.");
            var kind = request[..split]; var id = request[(split + 1)..];
            JsonNode? value = null;
            if (PlanningCompactConstruction.LoadEvidence(state, request, out value, issuedSchema, producerBasis))
            {
                if (value is null) Fail("CONSTRUCTION_EVIDENCE_UNKNOWN", "/evidenceRequests", "The exact requested evidence is unavailable: " + request);
                result[request] = value;
                continue;
            }
            switch (kind)
            {
                case "invalidation" when int.TryParse(id, out var sequence):
                    var invalidation = construction.Invalidations.SingleOrDefault(i => i.Sequence == sequence);
                    if (invalidation is not null) value = new JsonObject
                    {
                        ["sequence"] = invalidation.Sequence, ["beforeHash"] = invalidation.BeforeHash, ["afterHash"] = invalidation.AfterHash,
                        ["reason"] = invalidation.Reason, ["taskCount"] = invalidation.Tasks.Count,
                        ["tasks"] = new JsonArray(invalidation.Tasks.Take(8).Select(TaskNode).ToArray()),
                        ["scopes"] = new JsonArray(invalidation.Scopes.Select(s => (JsonNode)new JsonObject { ["path"] = s.Path,
                            ["tasks"] = new JsonArray(s.Tasks.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray()), ["taskCount"] = s.Tasks.Count,
                            ["always"] = new JsonArray(s.Always.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray()), ["alwaysCount"] = s.Always.Count }).ToArray()),
                        ["originalEvidence"] = "original:" + sequence + ":<task-id>",
                        ["taskDirectory"] = new JsonArray(invalidation.Tasks.Select(task => (JsonNode)new JsonObject
                            { ["id"] = task.Id, ["evidence"] = "original:" + sequence + ":" + task.Id }).ToArray())
                    };
                    break;
                case "original":
                    var address = id.Split(':', 2);
                    if (address.Length == 2 && int.TryParse(address[0], out var eventId) &&
                        construction.Invalidations.SingleOrDefault(i => i.Sequence == eventId) is { } recorded && recorded.Tasks.SingleOrDefault(t => t.Id == address[1]) is { } original)
                    {
                        value = OriginalTaskEvidence(recorded, original);
                    }
                    break;
                case "originalScope":
                    var scopeAddress = id.Split(':', 2);
                    if (scopeAddress.Length == 2 && int.TryParse(scopeAddress[0], out var originalEvent) &&
                        construction.Invalidations.SingleOrDefault(i => i.Sequence == originalEvent) is { } scopeEvent &&
                        FindOriginalScope(scopeEvent, scopeAddress[1]) is { } originalScope)
                    {
                        value = new JsonObject { ["path"] = originalScope.Path, ["outputs"] = Node(originalScope.Outputs, PlanningJsonContext.Default.ListTaskOutput),
                            ["tasks"] = new JsonArray(originalScope.Tasks.Take(8).Select(t => (JsonNode?)JsonValue.Create(t)).ToArray()), ["taskCount"] = originalScope.Tasks.Count,
                            ["always"] = new JsonArray(originalScope.Always.Take(8).Select(t => (JsonNode?)JsonValue.Create(t)).ToArray()), ["alwaysCount"] = originalScope.Always.Count,
                            ["originalEvidence"] = "original:" + originalEvent + ":<task-id>" };
                        var shown = originalScope.Tasks.Take(8).Concat(originalScope.Always.Take(8)).ToHashSet(StringComparer.Ordinal);
                        value["items"] = new JsonArray(scopeEvent.Tasks.Where(task => shown.Contains(task.Id))
                            .Select(task => (JsonNode)new JsonObject { ["id"] = task.Id, ["evidence"] = "original:" + originalEvent + ":" + task.Id,
                                ["scopes"] = OriginalScopeLinks(originalEvent, TaskNode(task)) }).ToArray());
                    }
                    break;
                case "task":
                    if (symbols.Tasks.ContainsKey(id)) value = LocatedTaskNode(symbols, id);
                    else if (construction.RebuildTasks.FirstOrDefault(t => t.Id == id) is { } invalidated)
                    { value = TaskNode(invalidated); value["contextRole"] = "invalidated_original"; }
                    break;
                case "requirement":
                    var requirement = state.Requirements?.Outcomes.FirstOrDefault(r => r.Id == id);
                    if (requirement is not null) value = Node(new PlanningRequirements { Summary = state.Requirements!.Summary,
                        Outcomes = [requirement] }, PlanningJsonContext.Default.PlanningRequirements);
                    break;
                case "scope":
                    value = ScopeEvidence(state, id);
                    break;
                case "contract":
                    var matches = PlanningCompactConstruction.RetainedContracts(state).Where(c => TaskOperations.Id(c) == id);
                    if (PlanningCompactConstruction.UniqueAllowedContract(state, matches) is { } exact) value = ContractNode(exact);
                    break;
                case "page":
                    var page = id.Split(':');
                    if (page.Length != 2 || !int.TryParse(page[1], out var offset) || offset < 0) break;
                    switch (page[0])
                    {
                        case "tasks" when offset < symbols.Tasks.Count:
                            value = new JsonObject { ["offset"] = offset, ["total"] = symbols.Tasks.Count,
                                ["items"] = new JsonArray(symbols.Tasks.Values.Skip(offset).Take(TaskDirectoryPageSize).Select(t => TaskNode(t.Task)).ToArray()) };
                            if (offset + TaskDirectoryPageSize < symbols.Tasks.Count)
                                value["next"] = "page:tasks:" + (offset + TaskDirectoryPageSize).ToString(System.Globalization.CultureInfo.InvariantCulture);
                            construction.TaskCursor = offset; break;
                        case "requirements" when offset < state.Requirements?.Outcomes.Count:
                            value = Node(new PlanningRequirements { Summary = state.Requirements.Summary,
                                Outcomes = state.Requirements.Outcomes.Skip(offset).Take(8).ToList() }, PlanningJsonContext.Default.PlanningRequirements);
                            construction.RequirementCursor = offset; break;
                        case "answers" when offset < state.AnswerHistory?.Count:
                            value = new JsonObject { ["offset"] = offset, ["total"] = state.AnswerHistory.Count,
                                ["items"] = Node(state.AnswerHistory.Skip(offset).Take(3).ToList(), PlanningJsonContext.Default.ListPlanningAnswerBatch) }; break;
                        case "scopes" when offset < construction.OpenScopes.Count:
                            value = new JsonArray(construction.OpenScopes.Skip(offset).Take(8).Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
                            construction.ScopeCursor = offset; break;
                    }
                    break;
            }
            if (value is null) Fail("CONSTRUCTION_EVIDENCE_UNKNOWN", "/evidenceRequests", "The requested original evidence does not exist or is ambiguous: " + request);
            result[request] = value;
        }
        if (!construction.EvidenceRequests.Contains(key, StringComparer.Ordinal)) construction.EvidenceRequests.Add(key);
        foreach (var member in members)
            if (!construction.EvidenceRequests.Contains(member, StringComparer.Ordinal)) construction.EvidenceRequests.Add(member);
        if (descriptionReadKey is not null) construction.EvidenceRequests.Add(descriptionReadKey);
        construction.Evidence = result;
    }

    internal static bool Owns(PlanningConstructionCandidate candidate, string path) =>
        candidate.TaskIds.Any(id => path == "/tasks/" + id || path.StartsWith("/tasks/" + id + "/", StringComparison.Ordinal)) ||
        candidate.Extension.Outputs.Any(o => path == candidate.Extension.Scope + "/outputs/" + o.Name ||
            path.StartsWith(candidate.Extension.Scope + "/outputs/" + o.Name + "/", StringComparison.Ordinal));

    internal static void RefreshCandidate(PlanningSession state)
    {
        var candidate = state.Construction!.Candidate!;
        if (candidate.AuthorizedPaths is not null) return;
        var before = new TaskPlanSymbols(state.Plan ?? new TaskPlan());
        var after = new TaskPlanSymbols(candidate.Plan);
        var scope = after.Scopes.Single(s => s.Path == candidate.Extension.Scope).Source;
        var original = before.Scopes.Single(s => s.Path == candidate.Extension.Scope).Source;
        candidate.Extension.Tasks = scope.Tasks.Where(t => !before.Tasks.ContainsKey(t.Id)).ToList();
        candidate.Extension.Always = scope.Always.Where(t => !before.Tasks.ContainsKey(t.Id)).ToList();
        candidate.Extension.Outputs = scope.Outputs.Skip(original.Outputs.Count).ToList();
        candidate.Extension.Groups = candidate.Plan.Groups.Where(g => state.Plan?.Groups.All(b => b.Id != g.Id) != false).ToList();
        candidate.Extension.Choices = candidate.Plan.Choices.Where(c => state.Plan?.Choices.All(b => b.Id != c.Id) != false).ToList();
        candidate.TaskIds = after.Tasks.Keys.Except(before.Tasks.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (PlanningOptimizationThresholds.Exceeded(state, "structural_repair", "recursive_tasks", candidate.TaskIds.Count, state.Construction.Limits.MaxTasksPerDraft))
            Fail("CONSTRUCTION_DRAFT_LIMIT", candidate.Extension.Scope,
                $"Structural repair leaves {candidate.TaskIds.Count} recursive tasks in the fragment; its captured maximum is {state.Construction.Limits.MaxTasksPerDraft}, shared across nested bodies and cleanup.");
        candidate.ImportedTaskIds = candidate.TaskIds.SelectMany(id => References(after.Tasks[id].Task))
            .Concat(candidate.Extension.Outputs.SelectMany(o => TaskPlanCompiler.Values(o.Value)).Where(v => v.Kind is "output" or "present" && v.Source is not null).Select(v => v.Source!))
            .Where(id => !candidate.TaskIds.Contains(id, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
    }

    internal static void PreserveAccepted(PlanningSession state, TaskPlan candidate)
    {
        if (state.Plan is null) return;
        if (state.Construction?.Candidate?.AuthorizedPaths is { } authorized)
        {
            if (authorized.Any(TaskPlanRevisions.IsReconstructedTask))
            {
                if (!TaskPlanRevisions.PreservesOutsideReconstruction(state.Plan, candidate, authorized))
                    Fail("REVISION_SCOPE_CHANGED", "/construction/candidate", "Reconstruction must preserve every task slot outside the explicit replacement region.");
                return;
            }
            // A pending business-block repair can coexist with its unchanged new
            // fragment. Compare accepted structure separately; the typed patch
            // verifier still compares the complete candidate before/after.
            var pendingRepair = state.Construction.Candidate.Reviews.Any(review => review["pendingRepairPaths"] is JsonArray);
            if (!pendingRepair)
            {
                var explicitDiagnostics = TaskPlanRevisions.Validate(state.Plan, candidate, authorized, state.Catalog, authorized).ToList();
                if (explicitDiagnostics.Count > 0) throw new PlanningResponseException(explicitDiagnostics);
                return;
            }
            var retained = Clone(candidate);
            var accepted = new TaskPlanSymbols(state.Plan);
            retained.Groups.RemoveAll(group => state.Plan.Groups.All(original => original.Id != group.Id));
            retained.Choices.RemoveAll(choice => state.Plan.Choices.All(original => original.Id != choice.Id));
            foreach (var scope in new TaskPlanSymbols(retained).Scopes)
            {
                scope.Source.Tasks.RemoveAll(task => !accepted.Tasks.ContainsKey(task.Id));
                scope.Source.Always.RemoveAll(task => !accepted.Tasks.ContainsKey(task.Id));
                var original = accepted.Scopes.SingleOrDefault(original => original.Path == scope.Path);
                if (original is not null) scope.Source.Outputs.RemoveAll(output => original.Source.Outputs.All(prior => prior.Name != output.Name));
            }
            var diagnostics = TaskPlanRevisions.Validate(state.Plan, retained, authorized, state.Catalog, authorized).ToList();
            if (diagnostics.Count > 0) throw new PlanningResponseException(diagnostics.ToList());
            return;
        }
        var before = new TaskPlanSymbols(state.Plan); var after = new TaskPlanSymbols(candidate);
        if (!JsonNode.DeepEquals(Node(state.Plan.Inputs, PlanningJsonContext.Default.ListTaskInput), Node(candidate.Inputs, PlanningJsonContext.Default.ListTaskInput)))
            Fail("REVISION_SCOPE_CHANGED", "/inputs", "Construction must preserve accepted input contracts.");
        foreach (var (id, previous) in before.Tasks)
        {
            if (!after.Tasks.TryGetValue(id, out var current) || previous.Scope.Path != current.Scope.Path ||
                !JsonNode.DeepEquals(TaskNode(previous.Task), TaskNode(current.Task)))
                Fail("REVISION_SCOPE_CHANGED", "/tasks/" + id, "The candidate changed an accepted task outside its extension.");
        }
        foreach (var scope in before.Scopes)
        {
            var current = after.Scopes.SingleOrDefault(s => s.Path == scope.Path)?.Source;
            var rebuilding = state.Construction!.RebuildTasks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            if (current is null || !scope.Source.Tasks.Select(t => t.Id).SequenceEqual(current.Tasks.Where(t => !rebuilding.Contains(t.Id) || scope.Source.Tasks.Any(old => old.Id == t.Id)).Take(scope.Source.Tasks.Count).Select(t => t.Id)) ||
                !scope.Source.Always.Select(t => t.Id).SequenceEqual(current.Always.Where(t => !rebuilding.Contains(t.Id) || scope.Source.Always.Any(old => old.Id == t.Id)).Take(scope.Source.Always.Count).Select(t => t.Id)) ||
                !PreservesExports(scope, current.Outputs))
                Fail("REVISION_SCOPE_CHANGED", scope.Path, "Construction must preserve accepted ordering, exports and cleanup.");
        }
        bool PreservesExports(TaskPlanSymbols.Scope scope, List<TaskOutput> outputs)
        {
            var accepted = scope.Source.Outputs;
            if (MatchesPrefix(accepted)) return true;
            if (state.Construction!.RebuildScopes.SingleOrDefault(placement => placement.Path == scope.Path) is not { } placement) return false;
            var restored = RebuildScopeOutputs(accepted, placement, after);
            // Only exact original bindings may be inserted between accepted outputs.
            return restored.Where(output => accepted.Contains(output)).SequenceEqual(accepted) && MatchesPrefix(restored);

            bool MatchesPrefix(List<TaskOutput> expected) => JsonNode.DeepEquals(Node(expected, PlanningJsonContext.Default.ListTaskOutput),
                Node(outputs.Take(expected.Count).ToList(), PlanningJsonContext.Default.ListTaskOutput));
        }
        foreach (var choice in state.Plan.Choices)
            if (!JsonNode.DeepEquals(Node(choice, PlanningJsonContext.Default.PlanningChoice), Node(candidate.Choices.SingleOrDefault(c => c.Id == choice.Id), PlanningJsonContext.Default.PlanningChoice)))
                Fail("REVISION_SCOPE_CHANGED", "/choices/" + choice.Id, "Construction must preserve accepted decisions.");
        foreach (var group in state.Plan.Groups)
        {
            var current = candidate.Groups.SingleOrDefault(g => g.Id == group.Id);
            if (current is null || !JsonNode.DeepEquals(Node(group.Inputs, PlanningJsonContext.Default.ListTaskInput), Node(current.Inputs, PlanningJsonContext.Default.ListTaskInput)))
                Fail("REVISION_SCOPE_CHANGED", "/groups/" + group.Id, "Construction must preserve accepted group interfaces.");
        }
    }

    internal static bool TryPointer(JsonNode root, string pointer, out JsonNode? value)
    {
        value = root;
        if (!pointer.StartsWith('/') || pointer.Length > 2048) return false;
        foreach (var encoded in pointer[1..].Split('/'))
        {
            for (var i = 0; i < encoded.Length; i++)
                if (encoded[i] == '~' && (++i == encoded.Length || encoded[i] is not ('0' or '1'))) return false;
            var part = encoded.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            if (value is JsonObject obj && obj.TryGetPropertyValue(part, out var next)) value = next;
            else if (value is JsonArray array && int.TryParse(part, out var index) && index >= 0 && index < array.Count &&
                index.ToString(System.Globalization.CultureInfo.InvariantCulture) == part) value = array[index];
            else return false;
        }
        return true;
    }
}
