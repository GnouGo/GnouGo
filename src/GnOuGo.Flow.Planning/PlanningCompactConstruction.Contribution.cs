using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Core.Runtime;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    // Keep the existing navigation alternatives. Only the displayed, current
    // contracts can become executable task shapes, never search descriptors.
    internal static LLMRequest OfferContribution(PlanningSession state, LLMRequest navigation, string purpose)
    {
        if (purpose is not (ImplementationPurpose or DiscoveryPurpose) ||
            state.Construction is not { Candidate: null, Compact: { } compact } construction ||
            state.EditablePaths is not null || state.ApprovedHash is not null || compact.ReplacementScope is not null ||
            state.Diagnostics.Any(d => d.Required) || CurrentBlock(state) is not { } block ||
            construction.RebuildTasks.Count != 0 || CompletionOnly(state)) return navigation;
        var discovery = purpose == DiscoveryPurpose;
        var field = discovery ? "binding" : "step";
        if (navigation.StructuredOutputSchema?["properties"]?[field]?["anyOf"] is null) return navigation;
        var budget = PlanningConstructionPhasePolicies.Resolve(state.Request, PlanningConstruction.DraftPurpose);
        var inspectionBudget = PlanningConstructionPhasePolicies.Resolve(state.Request, ImplementationPurpose);
        // Diagnostic captures can already have a full navigation envelope.
        // Avoid cloning and repeatedly compacting extensions with no headroom.
        var requestSize = ModelRequestAdmission.EstimateTokens(PlanningModelCalls.PrepareRequest(state, purpose,
            navigation.Prompt, navigation.StructuredOutputSchema.AsObject(), construction.Limits.DraftOutputTokens));
        if (requestSize >= budget.MaxInputTokens && (discovery || requestSize >= inspectionBudget.MaxInputTokens)) return navigation;
        var context = PlanningRepairPatch.RequestContext(navigation);
        var selected = compact.CurrentStep;
        var decision = discovery ? null : ImplementationDecision(state, context);
        if (discovery ? selected is not { Kind: null, GroupId: null } || selected.BlockId != block.Id :
            decision!.Scopes.Length != 1 || decision.Requirements.IsEmpty) return navigation;
        var scope = selected?.Scope ?? decision!.Scopes[0];
        if (decision is not null && requestSize < inspectionBudget.MaxInputTokens &&
            state.Discovery.Sources.Count > 0 && construction.Evidence is not { Count: > 0 })
        {
            navigation = OfferInspection(state, navigation, decision, scope);
            context = PlanningRepairPatch.RequestContext(navigation);
        }
        var inspected = (construction.Evidence ?? []).Where(pair => pair.Value is JsonObject value &&
            pair.Key.StartsWith("contract:", StringComparison.Ordinal) && ContractEvidenceCurrent(state, pair.Key, value))
            .Select(pair => pair.Value!["id"]!.ToString()).ToHashSet(StringComparer.Ordinal);
        if (discovery)
        {
            var current = InspectionCandidates(state).Where(candidate =>
                FindContract(state, candidate.Operation!.Id) is { } contract && CanBindDescriptor(state, contract, candidate));
            inspected.IntersectWith(current.Select(candidate => candidate.Operation!.Id));
            if (inspected.Count == 0) return navigation;
        }
        var offered = discovery
            ? inspected.Concat((context["knownOperations"]?["items"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(row => row["id"]?.ToString()).OfType<string>())
            : decision!.Operations.Select(operation => operation.Id);
        var focus = (context["nextDecision"]?["unmetCommitments"] as JsonArray ?? [])
            .Select(row => row?["operation"]?.ToString()).OfType<string>().ToHashSet(StringComparer.Ordinal);
        // An arbitrary first catalog page is not evidence that these are the
        // tools needed. Wait for a focused choice in larger directories.
        if (!discovery && context["knownOperations"]?["total"]?.GetValue<int>() > CompactContractDescriptorPageSize &&
            !offered.Any(id => focus.Contains(id) || inspected.Contains(id))) return navigation;
        var limit = PlanningOptimizationThresholds.Maximum(state, construction.Limits.MaxTasksPerDraft) ?? CompactContractDescriptorPageSize;
        var operations = offered.Distinct(StringComparer.Ordinal).Where(id => FindContract(state, id) is not null)
            .OrderByDescending(focus.Contains).ThenByDescending(inspected.Contains)
            .Take(Math.Min(CompactContractDescriptorPageSize, limit)).ToList();
        if (operations.Count == 0) return navigation;
        var probe = CloneTransitionState(state);
        var step = State(probe).CurrentStep ??= BlockStep(probe, scope);
        if (decision is not null)
        {
            step.CloseRequirementIds = [.. decision.ClosingRequirements];
            step.OutputNames = [.. decision.Outputs];
        }
        else if (step.Inputs.Count > 0 && context["interfaces"] is null)
        {
            // The inspected metadata names an operation. The selected imports
            // still need their compiler-verified value and schema in this scope.
            context["interfaces"] = ImportedInterfaces(probe, step);
        }
        step.Kind = "operation";
        step.DiscoveryComplete = true;
        var baseline = PlanningConstruction.Hash(state.Plan);
        // Pack whole contracts, including constraints and result types. Never
        // truncate a mandatory schema to manufacture a cheaper draft.
        while (operations.Count > 0)
        {
            step.OperationIds = operations;
            var views = ContractViews(probe);
            foreach (var view in views.OfType<JsonObject>())
            {
                var original = ExactContract(probe, view["id"]!.ToString());
                view["outputSchema"] = original.OutputSchema?.DeepClone();
                view.Remove("view");
            }
            context["operations"] = views;
            context["contributionScope"] = scope;
            context["baseHash"] = baseline;
            context["maxTasksPerDraft"] = construction.Limits.MaxTasksPerDraft;
            var draft = DraftSchema(probe, out var controls, direct: true);
            // Both documents can define recursive binding types. Isolate their
            // references before the shared compactor factors identical shapes.
            PlanningSchemas.CompactDefinitionNames(draft, draft["$defs"]!.AsObject(), "draft_");
            var properties = draft["properties"]!;
            var extension = properties["extension"]!["anyOf"]!.AsArray().Where(item => item!["type"]?.ToString() != "null")
                .Select(item => item!.DeepClone()).ToArray();
            var branch = PlanningSchemas.Object(("kind", PlanningSchemas.Enum("contribute")),
                ("extension", extension.Length == 1 ? extension[0].AsObject() : new JsonObject { ["anyOf"] = new JsonArray(extension) }),
                ("commitments", properties["commitments"]?.DeepClone().AsObject() ?? PlanningSchemas.Type("null")));
            if (decision is { ClosingRequirements.Length: > 0 })
            {
                branch["properties"]!["closeRequirementIds"] = PlanningSchemas.Array(PlanningSchemas.Enum([.. decision.ClosingRequirements]),
                    0, PlanningOptimizationThresholds.Maximum(state, 4));
                branch["required"]!.AsArray().Add((JsonNode?)JsonValue.Create("closeRequirementIds"));
            }
            var schema = navigation.StructuredOutputSchema!.DeepClone().AsObject();
            schema["properties"]![field]!["anyOf"]!.AsArray().Insert(0, branch);
            schema["$defs"] ??= new JsonObject();
            foreach (var (name, definition) in draft["$defs"]!.AsObject())
                schema["$defs"]!.AsObject().Add(name, definition!.DeepClone());
            var instructions = navigation.Prompt[..navigation.Prompt.LastIndexOf('\n')] +
                $"\nPrefer {field}.kind=contribute for a connected executable extension in contributionScope. Its tasks select only operations shown in operations. Use one top-level control kind with nested controls, transformations, actual dependencies, public bindings and failure cleanup. Preserve the observed reason on every unsuccessful branch. Bind common results on every path. " +
                "Use completeBlock:false for a partial contribution. Claim complete only with all original obligations and root outputs. For omitted inputs or missing contracts choose ordinary selection or targeted discovery instead. " +
                ValueSemantics + " " + RecursiveTaskBudgetGuidance(state) + " " + PlanningConditionGroups.Guidance + controls;
            var request = Request(instructions, context, PlanningSchemas.Compact(schema, preserveDescriptions: true), PlanningConstruction.DraftPurpose);
            var prepared = PlanningModelCalls.PrepareRequest(state, PlanningConstruction.DraftPurpose, request.Prompt,
                request.StructuredOutputSchema!.AsObject(), construction.Limits.DraftOutputTokens);
            if (ModelRequestAdmission.EstimateTokens(prepared) <= budget.MaxInputTokens) return request;
            operations.RemoveAt(operations.Count - 1);
        }
        return navigation;
    }

    // The block already gives the provider query its objective. Use the same
    // focused request choices and durable metadata batch as normal discovery.
    private static LLMRequest OfferInspection(PlanningSession state, LLMRequest navigation, ImplementationDecisionContract decision, string scope)
    {
        var probe = CloneTransitionState(state);
        State(probe).CurrentStep = BlockStep(probe, scope);
        var context = PlanningRepairPatch.RequestContext(navigation);
        var descriptors = DecisionOperationPage(probe);
        var known = KnownDiscoveryContracts(probe, descriptors, null);
        var inspection = ContractInspectionOptions(probe, known, null);
        if (inspection.Count > 0)
        {
            context["descriptors"] = descriptors;
            context["contractInspection"] = inspection;
        }
        context["providerRequests"] = PresentedProviderRequests(probe);
        if (DiscoveryReads(probe, context) is not { } reads) return navigation;
        var branch = PlanningSchemas.Object(("kind", PlanningSchemas.Enum("inspect")), ("scope", PlanningSchemas.Enum(scope)),
            ("closeRequirementIds", decision.ClosingRequirements.IsEmpty ? EmptyArray() :
                PlanningSchemas.Array(PlanningSchemas.Enum([.. decision.ClosingRequirements]), 0, PlanningOptimizationThresholds.Maximum(state, 4))),
            ("outputNames", decision.Outputs.IsEmpty ? EmptyArray() : PlanningSchemas.Array(PlanningSchemas.Enum([.. decision.Outputs]), 0, decision.Outputs.Length)),
            ("discoveryRequests", reads));
        var schema = navigation.StructuredOutputSchema!.DeepClone().AsObject();
        schema["properties"]!["step"]!["anyOf"]!.AsArray().Insert(0, branch);
        var instructions = navigation.Prompt[..navigation.Prompt.LastIndexOf('\n')] +
            "\nFor a missing interface, step.kind=inspect requests a provider page or one of the displayed contracts for this block. Use its focusId and explain the unmet dependency. Leave query null.";
        var request = Request(instructions, context, PlanningSchemas.Compact(schema, preserveDescriptions: true), ImplementationPurpose);
        var prepared = PlanningModelCalls.PrepareRequest(state, ImplementationPurpose, request.Prompt,
            request.StructuredOutputSchema!.AsObject(), state.Construction!.Limits.DraftOutputTokens);
        return ModelRequestAdmission.EstimateTokens(prepared) <= PlanningConstructionPhasePolicies.Resolve(state.Request, ImplementationPurpose).MaxInputTokens
            ? request : navigation;
    }

    internal static PlanningConstructionStep BlockStep(PlanningSession state, string scope, PlanningConstructionStep? step = null)
    {
        var block = CurrentBlock(state) ?? throw new PlanningConflictException("Implementation requires a retained business block.");
        step ??= new() { Scope = scope };
        step.Id = "step_" + (State(state).NextStep + 1);
        step.BlockId = block.Id;
        step.Objective = block.Objective;
        step.RequirementIds = [.. block.RequirementIds];
        step.ExpectedOutputs = [.. block.ExpectedResults];
        step.DiscoveryProtocol = 2;
        step.BaseHash = PlanningConstruction.Hash(state.Plan);
        return step;
    }

    internal static (PlanningConstructionStep Step, PlanningConstructionResponse Proposal) ReadContribution(
        PlanningSession state, LLMRequest request, JsonNode action)
    {
        var context = PlanningRepairPatch.RequestContext(request);
        var baseline = PlanningConstruction.Hash(state.Plan);
        if (context["baseHash"]?.ToString() != baseline || context["contributionScope"]?.ToString() is not { } scope ||
            State(state).CurrentStep is { } current && (current.Scope != scope || current.BaseHash != baseline))
            throw new PlanningConflictException("The contribution lost its issued scope or checkpoint.");
        var step = State(state).CurrentStep ?? BlockStep(state, scope);
        var wire = action.DeepClone().AsObject();
        var body = wire["extension"]!.AsObject();
        body["scope"] = scope;
        PlanningConstruction.RestoreTaskDeclarations(body);
        var proposal = wire.Deserialize(ConstructionJsonContext.Default.PlanningConstructionResponse)!;
        var extension = proposal.Extension!;
        var tasks = TaskPlanRevisions.Tasks(new TaskScope { Tasks = extension.Tasks, Always = extension.Always }).ToArray();
        if (tasks.Length == 0)
            PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/extension", "Contribute executable behavior or use the existing closure action.");
        var operations = tasks.Select(task => task.Operation).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        foreach (var id in operations)
            if (FindContract(state, id) is not { } original || !(context["operations"] as JsonArray ?? []).Any(view =>
                view!["id"]?.ToString() == id && view["version"]?.ToString() == original.Version && view["hash"]?.ToString() == ContractHash(original)))
                PlanningConstruction.Fail("DISCOVERY_SELECTION_INVALID", "/operations", "The operation must match its exact allowed issued contract.");
        if (State(state).CurrentStep is null)
        {
            step.CloseRequirementIds = (action["closeRequirementIds"] as JsonArray ?? []).Select(id => id!.ToString()).ToList();
            if (scope == "/root")
                step.OutputNames = extension.Outputs.Select(output => output.Name)
                    .Union((proposal.Commitments ?? []).Select(claim => claim.Result?.Output).OfType<string>(), StringComparer.Ordinal).ToList();
        }
        step.OperationIds = operations;
        step.Kind = extension.Tasks.Concat(extension.Always).Select(task => task.Kind).FirstOrDefault(kind => NestedControlKinds.Contains(kind))
            ?? (operations.Count > 0 ? "operation" : tasks[0].Kind);
        ValidateSelection(state, step);
        ValidateSelectedCloseScopes(state, step);
        if (extension.Complete && !ClosurePresentation(state, step).Complete)
            PlanningConstruction.Fail("CONSTRUCTION_STEP_INVALID", "/extension/complete", "Claim only the requirements closed by this step.");
        return (step, proposal);
    }
}
