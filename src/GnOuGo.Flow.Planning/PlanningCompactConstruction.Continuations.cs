using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    private static bool Active(PlanningConstructionSuspendedStep item) => item.Status is "waiting" or "resuming";
    private const string ContinuationValidation = "Under the original requirements, derive operation arguments from caller inputs and read missing external facts with authorized operations. Resumption verifies the exact checkpoint, source, contract, scope and retained type.";

    internal static void ConstrainReselectionSchema(PlanningSession state, JsonObject schema, bool abandonOnly = false)
    {
        if (schema["properties"]?["reselectStep"] is not JsonObject previous ||
            previous["type"]?.ToString() == "null") return;
        var diagnostic = PlanningTokenThresholds.OptimizationAdvisory(state.Request);
        JsonObject NavigationText(int maximum) => diagnostic ? PlanningSchemas.String() : Text(maximum);
        var alternatives = new JsonArray(PlanningSchemas.Object(("reason", NavigationText(512)),
            ("disposition", PlanningSchemas.Enum("abandon")), ("prerequisite", PlanningSchemas.Type("null"))));
        if (!abandonOnly && OpenDependencyScope(state) is { } scope)
            alternatives.Add((JsonNode)PlanningSchemas.Object(("reason", NavigationText(512)), ("disposition", PlanningSchemas.Enum("relocate")),
                ("dependencyScope", PlanningSchemas.Enum(scope)), ("prerequisite", PlanningSchemas.Type("null"))));
        var addresses = abandonOnly ? [] : StepOriginalEvidence(state).Concat(PrerequisiteAddresses(state, [])
            .Where(address => !IsOriginalAddress(address))).Distinct(StringComparer.Ordinal).ToArray();
        var active = State(state).SuspendedSteps?.Count(Active) ?? 0;
        if (addresses.Length > 0 && (diagnostic || active < 4 || State(state).ResumingStepId is not null))
        {
            var definitions = schema["$defs"] as JsonObject ?? new JsonObject();
            if (schema["$defs"] is null) schema["$defs"] = definitions;
            var originals = InterfaceTypeDefinitions(diagnostic, forPrerequisite: true);
            var names = new Dictionary<string, string>(StringComparer.Ordinal)
                { ["type"] = "continuationType", ["input"] = "continuationField", ["literal"] = "continuationLiteral" };
            foreach (var (oldName, name) in names)
            {
                var definition = originals[oldName]!.DeepClone().AsObject();
                foreach (var (_, node) in PlanningSchemaReferences.Walk(definition, "", 0))
                    if (node["$ref"]?.ToString() is { } reference && reference.StartsWith("#/$defs/", StringComparison.Ordinal) &&
                        names.TryGetValue(reference[8..], out var replacement)) node["$ref"] = "#/$defs/" + replacement;
                definitions[name] = definition;
            }
            alternatives.Add((JsonNode)PlanningSchemas.Object(("reason", NavigationText(512)), ("disposition", PlanningSchemas.Enum("suspend")),
                ("prerequisite", PlanningSchemas.Object(("need", NavigationText(256)), ("expectedType", PlanningSchemas.Ref("continuationType")),
                    ("evidenceAddresses", PlanningSchemas.Array(PlanningSchemas.Enum(addresses), 1, PlanningOptimizationThresholds.Maximum(state, 4)))))));
        }
        alternatives.Add((JsonNode)PlanningSchemas.Type("null"));
        schema["properties"]!["reselectStep"] = new JsonObject { ["anyOf"] = alternatives };
    }

    // A tentative consumer can move inside a plain sequence when its direct
    // producers are there. Keep branch, iteration, cleanup and group boundaries.
    private static string? OpenDependencyScope(PlanningSession state)
    {
        var construction = state.Construction!;
        if (state.Plan is null || state.EditablePaths is not null || construction.Candidate?.AuthorizedPaths is not null ||
            construction.RevisionGuidance is not null || construction.Compact is not { CurrentStep: { } step, ResumingStepId: null } compact ||
            compact.ReplacementScope is not null || compact.SuspendedSteps?.Any(Active) == true ||
            step.DependencyTaskIds.Count == 0 || step.BlockId is null || step.BlockId != compact.CurrentBlockId) return null;
        var symbols = new TaskPlanSymbols(state.Plan);
        if (!symbols.Tasks.TryGetValue(step.DependencyTaskIds[0], out var first)) return null;
        var scope = first.Scope;
        if (scope.Parent is not { } parent || parent.Path != step.Scope || scope.Owner is not { Kind: "sequence", Requires: null } owner ||
            !parent.Source.Tasks.Contains(owner) || !construction.OpenScopes.Contains(scope.Path, StringComparer.Ordinal) ||
            !step.DependencyTaskIds.All(id => scope.Source.Tasks.Any(task => task.Id == id))) return null;
        return construction.Checkpoints.Any(checkpoint => checkpoint.Step?.BlockId == step.BlockId &&
            checkpoint.Step?.Scope == scope.Path && checkpoint.TaskIds.Except(checkpoint.InvalidatedTaskIds, StringComparer.Ordinal)
                .Intersect(step.DependencyTaskIds, StringComparer.Ordinal).Any()) ? scope.Path : null;
    }

    internal static PlanningConstructionReselection ReadReselection(PlanningSession state, JsonNode value, JsonNode issuedSchema)
    {
        if (value is not JsonObject || issuedSchema["properties"]?["reselectStep"] is not JsonObject)
            PlanningConstruction.Fail("CONSTRUCTION_RESELECTION_INVALID", "/reselectStep", "Use the issued structured reselection action.");
        var decision = value.Deserialize(PlanningJsonContext.Default.PlanningConstructionReselection)!;
        if (decision.Disposition == "relocate")
        {
            var action = issuedSchema["properties"]!["reselectStep"]!.DeepClone().AsObject();
            if (issuedSchema["$defs"] is { } definitions) action["$defs"] = definitions.DeepClone();
            if (PlanningContractValidation.ValidateInstance(value, action).Count != 0)
                PlanningConstruction.Fail("CONSTRUCTION_RESELECTION_INVALID", "/reselectStep", "Choose a dependency scope offered by the issued reselection action.");
        }
        return decision;
    }

    internal static void Reselect(PlanningSession state, PlanningConstructionReselection decision)
    {
        // CallAsync owns string bounds under the issued schema's convention.
        var construction = state.Construction!; var compact = State(state); var step = compact.CurrentStep;
        if (step is null || decision.Disposition is not ("suspend" or "abandon" or "relocate") ||
            (decision.Disposition == "relocate") != (decision.DependencyScope is not null) ||
            decision.DependencyScope is { } destination && destination != OpenDependencyScope(state) ||
            decision.Disposition == "suspend" && construction.Candidate?.AuthorizedPaths is not null ||
            string.IsNullOrWhiteSpace(decision.Reason) ||
            (decision.Disposition == "suspend") != (decision.Prerequisite is not null))
            PlanningConstruction.Fail("CONSTRUCTION_RESELECTION_INVALID", "/reselectStep", "Use an issued disposition with its exact scope or typed prerequisite.");
        PlanningConstructionSuspendedStep? suspended = null;
        var resuming = compact.SuspendedSteps?.SingleOrDefault(item => item.Id == compact.ResumingStepId && Active(item));
        if (decision.Prerequisite is { } need)
        {
            if (PlanningOptimizationThresholds.Exceeded(state, "reselection", "suspended_consumers",
                    (compact.SuspendedSteps?.Count(Active) ?? 0) - (resuming is null ? 0 : 1) + 1, 4))
                PlanningConstruction.Fail("CONSTRUCTION_CONTINUATION_LIMIT", "/reselectStep", "At most four consumers may be suspended in the current prerequisite chain.");
            var probe = CloneStep(step!);
            probe.Prerequisites = [new() { Need = need.Need, EvidenceAddresses = need.EvidenceAddresses.ToList() }];
            ValidatePrerequisites(state, probe);
            try { _ = TaskPlanCompiler.TypeSchema(need.ExpectedType, state.Request); }
            catch (ArgumentException) { PlanningConstruction.Fail("CONSTRUCTION_RESELECTION_INVALID", "/reselectStep/prerequisite/expectedType", "The prerequisite needs a valid existing business type."); }
            var needHash = PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(need, PlanningJsonContext.Default.PlanningConstructionTypedPrerequisite));
            if ((compact.SuspendedSteps ?? []).Any(item => Active(item) && item.Consumer.Scope == step!.Scope &&
                    item.Consumer.Objective == step.Objective && item.Consumer.RequirementIds.ToHashSet(StringComparer.Ordinal).SetEquals(step.RequirementIds) &&
                    PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(item.Prerequisite, PlanningJsonContext.Default.PlanningConstructionTypedPrerequisite)) == needHash))
                PlanningConstruction.Fail("REPLAN_NO_PROGRESS", "/reselectStep", "The same consumer and typed prerequisite are already suspended.");
            suspended = new()
            {
                Id = "continuation_" + compact.RejectedSteps.Count,
                ParentId = resuming?.ParentId ?? compact.SuspendedSteps?.LastOrDefault(Active)?.Id,
                Consumer = CloneStep(step!),
                Prerequisite = JsonSerializer.Deserialize(JsonSerializer.Serialize(need, PlanningJsonContext.Default.PlanningConstructionTypedPrerequisite),
                    PlanningJsonContext.Default.PlanningConstructionTypedPrerequisite)!,
                RejectedStepIndex = compact.RejectedSteps.Count, SuspendedAtCheckpoint = construction.Checkpoints.Count,
                LastPrerequisiteCheckpoint = construction.Checkpoints.Count
            };
            foreach (var id in step!.RequirementIds.SelectMany(id => compact.RequirementSources.GetValueOrDefault(id) ?? []).Concat(compact.GlobalSourceIds).Distinct(StringComparer.Ordinal))
                suspended.SourceVersions[id] = compact.Sources.Single(source => source.Id == id).Version;
            foreach (var address in need.EvidenceAddresses) suspended.EvidenceHashes[address] = EvidenceHash(state, address);
            foreach (var capability in SelectedContracts(state))
            {
                var operation = TaskOperations.Describe(capability);
                suspended.ContractHashes[ContractIdentity(operation.Id, operation.Version)] = ContractHash(capability);
            }
            var symbols = new TaskPlanSymbols(state.Plan ?? new TaskPlan());
            foreach (var id in step.InputTaskIds.Concat(step.DependencyTaskIds).Distinct(StringComparer.Ordinal))
                if (symbols.Tasks.TryGetValue(id, out var task)) suspended.DependencyHashes[id] = TaskHash(task.Task);
            if (step.GroupId is { } groupId) suspended.GroupHash = GroupInterface(state, groupId)?["hash"]?.ToString();
        }
        // The existing action owns validation, rejection history and correction accounting.
        // Only a fully inspected directory can make another unbound search
        // redundant. Unresolved descriptors still need the discovery action.
        var exhausted = decision.Disposition == "abandon" && step is { Kind: null, Prerequisites: not { Count: > 0 } } &&
            (state.Discovery.Sources.Count == 0 && state.Discovery.Pages.Count == 0 ||
             CanReportCapabilityGap(state) && PlanningDiscoveryFocus.VisiblePages(state).SelectMany(page => page.Capabilities).All(item =>
                 item.Operation is not null && FindContract(state, item.Operation.Id) is { } contract && CanBindDescriptor(state, contract, item)));
        Reselect(state, decision.Reason);
        compact.RejectedSteps[^1]["disposition"] = decision.Disposition;
        if (decision.DependencyScope is { } target)
        {
            compact.ReplacementScope = target;
            construction.ScopeCursor = construction.OpenScopes.IndexOf(target);
            compact.RejectedSteps[^1]["dependencyScope"] = target;
        }
        if (resuming is not null) resuming.Status = suspended is null ? "abandoned" : "resuspended";
        compact.ResumingStepId = null;
        if (suspended is not null) (compact.SuspendedSteps ??= []).Add(suspended);
        if (exhausted) compact.RejectedSteps[^1]["discoveryBasis"] = DiscoveryBasis(state);
    }

    internal static void ResumeStep(PlanningSession state, string continuationId, int producerCheckpoint, TaskValue binding)
    {
        var construction = state.Construction!; var compact = State(state);
        var item = compact.SuspendedSteps?.LastOrDefault(Active);
        if (state.PendingCall is not null || construction.Candidate is not null || compact.CurrentStep is not null ||
            item is null || item.Consumer.BlockId != compact.CurrentBlockId || item.Id != continuationId || item.Status != "waiting" || !ContinuationCurrent(state, item) ||
            compact.ReplacementScope is not null)
            PlanningConstruction.Fail("CONSTRUCTION_CONTINUATION_INVALID", "/resumeStep", "Resume only the current retained consumer after its prerequisite has been accepted.");
        var leaf = binding;
        while (leaf.Kind == "field" && leaf.Items.Count == 1) leaf = leaf.Items[0];
        if (leaf.Kind is not ("output" or "present") || leaf.Source is null ||
            producerCheckpoint < 1 ||
            producerCheckpoint > construction.Checkpoints.Count)
            PlanningConstruction.Fail("CONSTRUCTION_CONTINUATION_INVALID", "/resumeStep/binding", "Select an exact current accepted producer and its owning checkpoint.");
        var checkpoint = construction.Checkpoints[producerCheckpoint - 1];
        var symbols = new TaskPlanSymbols(state.Plan!);
        var producerExists = symbols.Tasks.TryGetValue(leaf.Source!, out var producer);
        if (checkpoint.Sequence != producerCheckpoint || checkpoint.InvalidatedTaskIds.Contains(leaf.Source!, StringComparer.Ordinal) || !producerExists ||
            !checkpoint.TaskIds.Contains(leaf.Source!, StringComparer.Ordinal) && !checkpoint.ClosedScopes.Any(path =>
                symbols.Scopes.Any(scope => scope.Path == path && scope.Owner?.Id == leaf.Source)))
            PlanningConstruction.Fail("CONSTRUCTION_CONTINUATION_INVALID", "/resumeStep/producerCheckpoint", "The selected checkpoint must own the accepted producer or its completed container boundary.");
        if (!CheckpointProducerCurrent(state, checkpoint, leaf.Source!))
            PlanningConstruction.Fail("CONSTRUCTION_CONTINUATION_INVALID", "/resumeStep/producerCheckpoint", "The owning checkpoint must retain this producer's current accepted content and completed boundary.");
        var imported = CloneStep(item!.Consumer); imported.Inputs = [binding];
        var interfaces = ImportedInterfaces(state, imported);
        ValidatePrerequisiteInterface(interfaces[0]!["schema"]!.AsObject(), item.Prerequisite.ExpectedType,
            state.Request, "/resumeStep/binding", "The accepted binding does not satisfy the retained prerequisite type.");
        var resumed = CloneStep(item.Consumer);
        if (!resumed.Inputs.Any(value => JsonNode.DeepEquals(PlanningConstruction.Node(value, PlanningJsonContext.Default.TaskValue),
                PlanningConstruction.Node(binding, PlanningJsonContext.Default.TaskValue)))) resumed.Inputs.Add(binding);
        if (PlanningOptimizationThresholds.Exceeded(state, "/resumeStep/binding", "selected_inputs", resumed.Inputs.Count, 8))
            PlanningConstruction.Fail("CONSTRUCTION_CONTINUATION_LIMIT", "/resumeStep/binding", "The resumed consumer exceeds its existing eight selected-input bound.");
        // The exact need remains on the continuation for the consumer's review.
        // Duplicating it as a note can overflow the restored consumer's four slots.
        // Validate on an isolated session because exact cached evidence may have left the current presentation.
        var probe = CloneTransitionState(state);
        var retained = compact.RejectedSteps[item.RejectedStepIndex]["evidence"] as JsonObject;
        probe.Construction!.Evidence = retained?.DeepClone().AsObject();
        ValidateSelection(probe, resumed);
        resumed.Id = "step_" + (compact.NextStep + 1);
        resumed.PendingDiscovery = null;
        compact.NextStep++; compact.CurrentStep = resumed; compact.ResumingStepId = item.Id;
        construction.Evidence = probe.Construction.Evidence;
        compact.PendingCommitments.Clear();
        RetainPrerequisiteEvidence(state);
        item.DependencyHashes[leaf.Source!] = TaskHash(producer.Task);
        item.Status = "resuming"; item.LastPrerequisiteCheckpoint = producerCheckpoint;
        state.Diagnostics.Clear();
    }

    internal static JsonObject? ContinuationContext(PlanningSession state)
    {
        var active = State(state).SuspendedSteps?.Where(Active).ToArray() ?? [];
        if (active.Length == 0) return null;
        var item = active[^1];
        var symbols = new TaskPlanSymbols(state.Plan ?? new());
        var checkpoints = state.Construction!.Checkpoints.Where(checkpoint =>
            (checkpoint.TaskIds.Any(id => !checkpoint.InvalidatedTaskIds.Contains(id, StringComparer.Ordinal) && symbols.Tasks.ContainsKey(id)) ||
                checkpoint.ClosedScopes.Any(path => !state.Construction.OpenScopes.Contains(path, StringComparer.Ordinal) &&
                    symbols.Scopes.Any(scope => scope.Path == path && scope.Owner is { } owner &&
                        !checkpoint.InvalidatedTaskIds.Contains(owner.Id, StringComparer.Ordinal))))).ToArray();
        var page = state.Construction.Evidence?.LastOrDefault(evidence => evidence.Key.StartsWith("page:checkpoint:", StringComparison.Ordinal) ||
            evidence.Key.StartsWith("page:checkpoint-directory:", StringComparison.Ordinal) || evidence.Key.StartsWith("page:checkpoints:", StringComparison.Ordinal)).Value;
        var requested = (page?["items"] as JsonArray ?? []).Select(entry => checkpoints.SingleOrDefault(checkpoint =>
            entry?["sequence"]?.GetValue<int>() == checkpoint.Sequence && entry["hash"]?.ToString() == checkpoint.PlanHash))
            .OfType<PlanningConstructionCheckpoint>().Take(4);
        var available = requested.Concat(checkpoints.TakeLast(4)).DistinctBy(checkpoint => checkpoint.Sequence).ToArray();
        return new JsonObject
        {
            ["activeCount"] = active.Length, ["id"] = item.Id, ["status"] = item.Status,
            ["scope"] = item.Consumer.Scope, ["requirementIds"] = new JsonArray(item.Consumer.RequirementIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
            ["objective"] = item.Consumer.Objective, ["prerequisite"] = PlanningConstruction.Node(item.Prerequisite, PlanningJsonContext.Default.PlanningConstructionTypedPrerequisite),
            ["rejectionReason"] = item.RejectedStepIndex >= 0 && item.RejectedStepIndex < State(state).RejectedSteps.Count
                ? State(state).RejectedSteps[item.RejectedStepIndex]["reason"]?.DeepClone() : null,
            ["evidence"] = "rejected:" + item.RejectedStepIndex,
            ["canAttemptResume"] = item.Status == "waiting" && ContinuationCurrent(state, item) &&
                checkpoints.Length > 0,
            ["basis"] = "model_authored_navigation", ["bindingValidation"] = ContinuationValidation,
            ["directory"] = checkpoints.Length > 0 ? "page:checkpoint-directory:0" : null,
            ["acceptedCheckpoints"] = new JsonArray(available.Select(checkpoint => (JsonNode)new JsonObject
                { ["sequence"] = checkpoint.Sequence, ["evidence"] = "page:checkpoint:" + state.Construction.Checkpoints.IndexOf(checkpoint) }).ToArray())
        };
    }

    internal static void AssembleContinuationView(PlanningSession state, PlanningConstructionExtension extension)
    {
        if (extension.ContinuationBinding is not { Binding: { Kind: "output", Port: null, Source: { } id, SelectedFields: null } binding } association ||
            State(state).SuspendedSteps?.SingleOrDefault(item => item.Id == association.ContinuationId) is not { Status: "waiting" } item ||
            extension.Tasks.Where(task => task.Id == id).ToArray() is not [{ Kind: "operation", Operation: { } operation }] ||
            !State(state).CurrentStep!.OperationIds.Contains(operation, StringComparer.Ordinal) ||
            item.Prerequisite.ExpectedType.Kind != "object" ||
            !item.Prerequisite.EvidenceAddresses.Any(address => address.StartsWith(
                "contract:" + ContractIdentity(operation, ""), StringComparison.Ordinal))) return;
        if (FindContract(state, operation) is not { } contract) return;
        var fields = ContinuationViewFields(state, item, contract);
        if (fields is null) return;
        // Both the explicit instance and the cited contract are necessary. Keep
        // the producer unchanged and let normal validation own the new value.
        var viewId = item.Id + "_view";
        var introduced = TaskPlanRevisions.Tasks(new TaskScope { Tasks = extension.Tasks, Always = extension.Always });
        if (new TaskPlanSymbols(state.Plan ?? new()).Tasks.ContainsKey(viewId) || introduced.Any(task => task.Id == viewId)) return;
        binding.SelectedFields = fields;
        extension.Tasks.Add(new()
        {
            Id = viewId, Kind = "value", Objective = "Select the declared prerequisite fields from " + id + ".",
            Outputs = [new("value", binding)]
        });
        association.Binding = new() { Kind = "output", Source = viewId, Port = "value" };
    }

    private static JsonObject? ContinuationViewFields(PlanningSession state, PlanningConstructionSuspendedStep item, PlanningCapability capability)
    {
        if (capability.StepType != "mcp.call" || item.Prerequisite.ExpectedType.Kind != "object") return null;
        var operation = TaskOperations.Describe(capability);
        var address = "contract:" + ContractIdentity(operation.Id, operation.Version);
        if (!item.Prerequisite.EvidenceAddresses.Contains(address, StringComparer.Ordinal) ||
            !ContractEvidenceCurrent(state, address, State(state).RejectedSteps[item.RejectedStepIndex]["evidence"]?[address])) return null;
        return PlanningObjectView.SelectFields(PlanningSchemaReferences.ExpandLocalReferences(capability.OutputSchema),
            item.Prerequisite.ExpectedType, state.Request);
    }

    internal static void ValidateContinuationBinding(PlanningSession state, PlanningConstructionCandidate candidate)
    {
        var compact = State(state); var association = candidate.Extension.ContinuationBinding;
        // Replacement drafts do not inherit another candidate's proposed association.
        compact.CurrentStep!.ContinuationBinding = null;
        if (association is null) return;
        var item = compact.SuspendedSteps?.SingleOrDefault(item => item.Id == association.ContinuationId && Active(item));
        var leaf = association.Binding;
        while (leaf.Kind == "field" && leaf.Items.Count == 1) leaf = leaf.Items[0];
        if (candidate.AuthorizedPaths is not null || item is not { Status: "waiting" } || item.Id != association.ContinuationId ||
            !ContinuationCurrent(state, item) || leaf.Kind is not ("output" or "present") || leaf.Source is null)
            PlanningConstruction.Fail("CONSTRUCTION_CONTINUATION_INVALID", "/extension/continuationBinding", "Associate only the current waiting consumer with an exact output produced by this fragment.");
        if (!ValidContinuationDischarge(state, association))
            PlanningConstruction.Fail("CONSTRUCTION_CONTINUATION_INVALID", "/extension/continuationBinding/dischargedContinuationIds", "Name exactly the prerequisite-only descendants bypassed by this reviewed ancestor association; preserve original obligations and ParentId order.");
        var symbols = new TaskPlanSymbols(candidate.Plan);
        if (!symbols.Tasks.ContainsKey(leaf.Source!) || !candidate.TaskIds.Contains(leaf.Source!, StringComparer.Ordinal) &&
            !candidate.Extension.CloseScopes.Any(path => symbols.Scopes.Any(scope => scope.Path == path && scope.Owner?.Id == leaf.Source)))
            PlanningConstruction.Fail("CONSTRUCTION_CONTINUATION_INVALID", "/extension/continuationBinding/binding", "The fragment must produce this output or complete its enclosing producer; existing outputs remain selectable through resumeStep.");
        var probe = CloneTransitionState(state);
        probe.Plan = candidate.Plan; probe.Construction!.OpenScopes = candidate.OpenScopes;
        PlanningConstruction.AdmitResolvedOperations(probe, candidate.Plan);
        var consumer = CloneStep(item!.Consumer); consumer.Inputs = [association.Binding];
        var interfaces = ImportedInterfaces(probe, consumer);
        ValidatePrerequisiteInterface(interfaces[0]!["schema"]!.AsObject(), item.Prerequisite.ExpectedType,
            state.Request, "/extension/continuationBinding/binding", "The proposed producer must provide the prerequisite's exact accessible typed interface.");
        compact.CurrentStep.ContinuationBinding = JsonSerializer.Deserialize(
            JsonSerializer.Serialize(association, PlanningJsonContext.Default.PlanningConstructionContinuationBinding),
            PlanningJsonContext.Default.PlanningConstructionContinuationBinding);
    }

    private static void ValidatePrerequisiteInterface(JsonObject actual, TaskType expectedType, PlanningRequest request, string location, string message)
    {
        var expected = TaskPlanCompiler.TypeSchema(expectedType, request);
        if (PlanningContractCompatibility.Fits(actual, expected)) return;
        if (RequiredFieldOutsidePrerequisite(actual, expectedType) is { } extra)
            message += " The bound object requires " + extra.ToJsonString() + ", which the prerequisite's closed object omits. " +
                "Preserve the original producer. Bind a compatible field or construct the requested typed view if the original requirement permits it.";
        PlanningConstruction.Fail("CONSTRUCTION_CONTINUATION_INVALID", location, message);
    }

    private static JsonValue? RequiredFieldOutsidePrerequisite(JsonObject actual, TaskType expected) =>
        expected.Kind == "object" && actual["type"]?.ToString() == "object" && actual["required"] is JsonArray required
            ? required.OfType<JsonValue>().FirstOrDefault(value => value.TryGetValue<string>(out var name) &&
                name.Length <= 128 && !expected.Fields.Any(field => field.Name == name))
            : null;

    private static bool CheckpointProducerCurrent(PlanningSession state, PlanningConstructionCheckpoint checkpoint, string id)
    {
        // Explicit bindings await composition review; automatic callers separately require reviewed authority.
        var symbols = new TaskPlanSymbols(state.Plan!);
        if (!checkpoint.TaskIds.Contains(id, StringComparer.Ordinal) && !checkpoint.ClosedScopes.Any(path =>
                !state.Construction!.OpenScopes.Contains(path, StringComparer.Ordinal) &&
                symbols.Scopes.Any(scope => scope.Path == path && scope.Owner?.Id == id))) return false;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        return Current(id);

        bool Current(string taskId)
        {
            if (!visited.Add(taskId)) return true;
            if (!symbols.Tasks.TryGetValue(taskId, out var site)) return false;
            var snapshot = state.Construction!.Checkpoints.LastOrDefault(owner =>
                !owner.InvalidatedTaskIds.Contains(taskId, StringComparer.Ordinal) &&
                owner.Fragment["tasks"] is JsonArray tasks && tasks.Any(task => task?["id"]?.ToString() == taskId &&
                    JsonNode.DeepEquals(task, PlanningConstruction.Node(site.Task, PlanningJsonContext.Default.PlanTask))));
            if (snapshot is null) return false;
            // Traverse the existing semantic references, never infer a producer
            // from its type. Every upstream accepted task must retain exact bytes.
            return PlanningConstruction.References(site.Task).Where(symbols.Tasks.ContainsKey).All(Current);
        }
    }

    internal static bool TryResumeReviewedConsumer(PlanningSession state)
    {
        if (state.PendingCall is not null || state.Construction!.Candidate is not null ||
            State(state).CurrentStep is not null || State(state).ReplacementScope is not null || state.Diagnostics.Any(d => d.Required) ||
            State(state).SuspendedSteps?.LastOrDefault(Active) is not { Status: "waiting" } item || !ContinuationCurrent(state, item)) return false;
        if (TryResumeReviewedAncestor(state)) return true;
        var acceptedHash = PlanningConstruction.Hash(state.Plan);
        var matches = state.Construction.Checkpoints.Where(checkpoint =>
            checkpoint.Step?.ContinuationBinding is { } association && association.ContinuationId == item.Id &&
            CurrentContinuationAuthority(state, checkpoint, item))
            .ToArray();
        if (matches.Length != 1) return false;
        // Accepted work is immutable outside scoped invalidation. Retained sources,
        // exact ownership and the original business review must all remain current.
        // Validate on a clone so failed visibility or stale evidence simply returns
        // to bounded semantic selection without partially restoring a consumer.
        var probe = CloneTransitionState(state);
        var selected = matches[0];
        try { ResumeStep(probe, item.Id, selected.Sequence, selected.Step!.ContinuationBinding!.Binding); }
        catch (PlanningResponseException) { return false; }
        RecordReviewedContinuation(probe, probe.Construction!.Checkpoints[selected.Sequence - 1], acceptedHash);
        state.Construction = probe.Construction; state.Diagnostics = probe.Diagnostics;
        return true;
    }

    private static JsonObject? DraftContinuationContext(PlanningSession state)
    {
        if (State(state).SuspendedSteps?.LastOrDefault(Active) is not { } item ||
            !ContinuationCurrent(state, item)) return null;
        // Only the current prerequisite chain is relevant. Keep its exact proposed
        // need distinct from original obligations and from the current draft.
        var value = new JsonObject { ["id"] = item.Consumer.Id, ["scope"] = item.Consumer.Scope,
            ["objective"] = item.Consumer.Objective,
            ["requirementIds"] = new JsonArray(item.Consumer.RequirementIds.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()) };
        var original = value.ToJsonString();
        var bytes = Encoding.UTF8.GetByteCount(original);
        return new JsonObject
        {
            ["id"] = item.Id, ["status"] = item.Status, ["basis"] = "model_authored_navigation",
            ["bindingValidation"] = ContinuationValidation,
            ["consumer"] = new JsonObject { ["hash"] = PlanningGraphCompiler.Fingerprint(original), ["bytes"] = bytes,
                ["omitted"] = bytes > 1024, ["value"] = bytes <= 1024 ? value : null },
            // The proposed type is mandatory context, never a cropped schema.
            // Existing admission rejects the full request if it exceeds its ceiling.
            ["prerequisite"] = PlanningConstruction.Node(item.Prerequisite, PlanningJsonContext.Default.PlanningConstructionTypedPrerequisite),
            // This existing address retrieves the consumer's rejection, not the
            // separately retained typed prerequisite. Do not promise otherwise.
            ["evidence"] = "rejected:" + item.RejectedStepIndex, ["evidenceContent"] = "consumer_reselection"
        }.WithContinuationAncestors(state);
    }

    private static JsonObject WithContinuationAncestors(this JsonObject context, PlanningSession state)
    {
        var chain = EligibleContinuationAssociations(state);
        context["ancestorAssociations"] = new JsonArray(chain.Take(Math.Max(0, chain.Length - 1)).Select(item => (JsonNode)new JsonObject
        {
            ["id"] = item.Id, ["parentId"] = item.ParentId, ["scope"] = item.Consumer.Scope,
            ["objective"] = item.Consumer.Objective,
            ["prerequisite"] = PlanningConstruction.Node(item.Prerequisite, PlanningJsonContext.Default.PlanningConstructionTypedPrerequisite),
            ["evidence"] = "rejected:" + item.RejectedStepIndex,
            ["dischargeIds"] = new JsonArray(chain.SkipWhile(descendant => descendant.Id != item.Id).Skip(1)
                .Select(descendant => (JsonNode?)JsonValue.Create(descendant.Id)).ToArray())
        }).ToArray());
        return context;
    }

    internal static bool ReconcileContinuations(PlanningSession state)
    {
        if (state.PendingCall is not null) return false;
        var compact = State(state);
        var changed = false;
        foreach (var item in compact.SuspendedSteps ?? [])
        {
            if ((Active(item) || item.Status == "implemented") && (!ContinuationCurrent(state, item, requireOpenScope: item.Status != "implemented") || item.ParentId is { } parent &&
                    compact.SuspendedSteps!.Any(ancestor => ancestor.Id == parent && ancestor.Status is "invalidated" or "abandoned")))
            {
                item.Status = "invalidated";
                changed = true;
                if (compact.ResumingStepId == item.Id) compact.ResumingStepId = null;
            }
            else if (item.Status == "resuming" && compact.ResumingStepId == item.Id && compact.CurrentStep is null)
            {
                // Rollback clears the tentative selection, but an independent
                // accepted producer remains eligible for explicit selection.
                item.Status = "waiting";
                changed = true;
                compact.ResumingStepId = null;
            }
        }
        return changed;
    }

    private static void AcceptImplementedConsumer(PlanningSession state)
    {
        var compact = State(state);
        if (compact.ResumingStepId is not { } id || compact.SuspendedSteps?.SingleOrDefault(item =>
                item.Id == id && item.Status == "resuming" && item.Consumer.BlockId == compact.CurrentBlockId) is not { } consumer) return;
        // These exact accepted tasks complete the implementation cursor only.
        // Retain their hashes so later invalidation cannot leave a stale result.
        var symbols = new TaskPlanSymbols(state.Plan!);
        foreach (var task in state.Construction!.Candidate!.TaskIds.Where(symbols.Tasks.ContainsKey))
            consumer.DependencyHashes[task] = TaskHash(symbols.Tasks[task].Task);
        consumer.Status = "implemented";
        compact.ResumingStepId = null;
    }

    private static void AcceptContinuation(PlanningSession state)
    {
        var compact = State(state); var count = state.Construction!.Checkpoints.Count;
        // A reviewed replacement can finish the responsibility without using an
        // earlier, entirely unimplemented navigation strategy. Abandon that
        // strategy; never claim its typed prerequisite was supplied or resume it.
        if (compact.ResumingStepId is null && state.Construction.Candidate is { AuthorizedPaths: null } candidate &&
            candidate.Extension.ContinuationBinding is null && candidate.Extension.BoundaryTransitions is not { Count: > 0 })
            AbandonUnimplementedBlockNavigation(state);
        if (compact.ResumingStepId is { } id && compact.SuspendedSteps?.SingleOrDefault(item => item.Id == id && item.Status == "resuming") is { } resumed)
            resumed.Status = "completed";
        compact.ResumingStepId = null;
        foreach (var item in compact.SuspendedSteps ?? [])
            if (item.Status == "implemented" && item.Consumer.BlockId == compact.CurrentBlockId) item.Status = "completed";
            else if (Active(item))
            {
                if (item.Consumer.RequirementIds.All(id => state.Construction.Requirements.Single(requirement => requirement.Id == id).Status == "closed"))
                    item.Status = "requirements_closed";
                else item.LastPrerequisiteCheckpoint = count;
            }
        ReconcileContinuations(state);
    }

    private static void AbandonUnimplementedBlockNavigation(PlanningSession state)
    {
        var compact = State(state);
        if (compact.CurrentBlockId is not { } block) return;
        var consumers = (compact.SuspendedSteps ?? []).Where(item => item.Consumer.BlockId == block).ToArray();
        var waiting = consumers.Where(Active).ToArray();
        if (waiting.Length == 0 || waiting.Any(item => item.Status != "waiting" || !ContinuationCurrent(state, item))) return;
        var ids = consumers.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        // Do not retire a parent around retained work, an explicit association,
        // a resumed consumer, or a chain crossing another responsibility.
        if (consumers.Any(item => item.ParentId is { } parent && !ids.Contains(parent)) ||
            (compact.SuspendedSteps ?? []).Any(item => item.ParentId is { } parent && ids.Contains(parent) && !ids.Contains(item.Id))) return;
        var steps = consumers.Select(item => item.Consumer.Id).ToHashSet(StringComparer.Ordinal);
        if (state.Construction!.Checkpoints.Any(checkpoint => checkpoint.Step is { } step && steps.Contains(step.Id) ||
            (checkpoint.Fragment["acceptedConsumers"] as JsonArray ?? []).Any(item => item?["id"]?.ToString() is { } id && ids.Contains(id)))) return;
        foreach (var item in waiting) item.Status = "abandoned";
    }

    private static bool ContinuationCurrent(PlanningSession state, PlanningConstructionSuspendedStep item, bool requireOpenScope = true)
    {
        var compact = State(state); var construction = state.Construction!;
        if (requireOpenScope && !construction.OpenScopes.Contains(item.Consumer.Scope, StringComparer.Ordinal) ||
            item.Consumer.RequirementIds.Any(id => construction.Requirements.All(requirement => requirement.Id != id)) ||
            item.Consumer.RequirementIds.All(id => construction.Requirements.Single(requirement => requirement.Id == id).Status == "closed") ||
            item.SourceVersions.Any(source => compact.Sources.SingleOrDefault(current => current.Id == source.Key) is not { } current ||
                current.Version != source.Value || PlanningGraphCompiler.Fingerprint(current.Text) != source.Value)) return false;
        var symbols = new TaskPlanSymbols(state.Plan ?? new());
        if (item.DependencyHashes.Any(dependency => !symbols.Tasks.TryGetValue(dependency.Key, out var task) || TaskHash(task.Task) != dependency.Value)) return false;
        if (item.GroupHash is { } groupHash && (item.Consumer.GroupId is not { } groupId ||
            state.Plan?.Groups.SingleOrDefault(group => group.Id == groupId) is not { } group ||
            PlanningGraphCompiler.Fingerprint(PlanningConstruction.Node(group, PlanningJsonContext.Default.TaskGroup)!.ToJsonString()) != groupHash)) return false;
        try
        {
            foreach (var (identity, hash) in item.ContractHashes)
            {
                var separator = identity.IndexOf('@');
                if (separator <= 0) return false;
                var original = FindContract(state, Uri.UnescapeDataString(identity[..separator]));
                if (original is null) return false;
                var operation = TaskOperations.Describe(original);
                if (ContractIdentity(operation.Id, operation.Version) != identity || ContractHash(original) != hash) return false;
            }
            foreach (var (address, hash) in item.EvidenceHashes)
            {
                if (address.StartsWith("requirement:", StringComparison.Ordinal) || address.StartsWith("source:", StringComparison.Ordinal))
                { if (EvidenceHash(state, address) != hash) return false; }
                else
                {
                    var retained = compact.RejectedSteps[item.RejectedStepIndex]["evidence"]?[address];
                    if (retained is null || PlanningGraphCompiler.Fingerprint(retained.ToJsonString()) != hash) return false;
                    if (address.StartsWith("contract:", StringComparison.Ordinal)
                        ? !ContractEvidenceCurrent(state, address, retained)
                        : !JsonNode.DeepEquals(retained, LoadContractEvidence(state, address, recordSchemaSelection: false))) return false;
                }
            }
        }
        catch (PlanningResponseException) { return false; }
        return true;
    }

    private static string EvidenceHash(PlanningSession state, string address)
    {
        JsonNode? evidence;
        if (address.StartsWith("requirement:", StringComparison.Ordinal))
        {
            var requirement = state.Requirements!.Outcomes.SingleOrDefault(requirement => requirement.Id == address[12..]);
            evidence = requirement is null ? null : new JsonObject { ["id"] = requirement.Id, ["original"] = requirement.Description };
        }
        else if (address.StartsWith("source:", StringComparison.Ordinal)) evidence = State(state).Sources.Any(source => source.Id == address[7..])
            ? Sources(state, [address[7..]]).Single() : null;
        else evidence = state.Construction!.Evidence?[address];
        if (evidence is null) PlanningConstruction.Fail("CONSTRUCTION_CONTINUATION_INVALID", "/reselectStep/prerequisite", "Exact prerequisite evidence is unavailable.");
        return PlanningGraphCompiler.Fingerprint(evidence!.ToJsonString());
    }

    private static string TaskHash(PlanTask task) => PlanningGraphCompiler.Fingerprint(JsonSerializer.Serialize(task, PlanningJsonContext.Default.PlanTask));
    private static PlanningConstructionStep CloneStep(PlanningConstructionStep step) => JsonSerializer.Deserialize(
        JsonSerializer.Serialize(step, PlanningJsonContext.Default.PlanningConstructionStep), PlanningJsonContext.Default.PlanningConstructionStep)!;
}
