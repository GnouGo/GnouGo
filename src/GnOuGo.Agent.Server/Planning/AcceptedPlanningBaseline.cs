using System.Text.Json;
using System.Text.Json.Nodes;
using GnOuGo.Agent.Shared;
using GnOuGo.Flow.Core.Planning;
using GnOuGo.Flow.Planning;
using GnOuGo.Workspace;

namespace GnOuGo.Agent.Server.Planning;

internal static class AcceptedPlanningBaseline
{
    internal const string SourceOption = "accepted_plan_source";
    internal const string AwaitingRevision = "ACCEPTED_BASELINE_AWAITING_REVISION";

    internal static IReadOnlyList<string> Prepare(PlanningSession target, PlanningSession source, AcceptedPlanSourceDto reference, string workspace)
    {
        var checkpoint = source.Construction?.Checkpoints.LastOrDefault();
        if (source.SchemaVersion != target.SchemaVersion || source.Request.TenantId != target.Request.TenantId ||
            source.Request.SessionId != reference.SessionId || source.Request.SessionId == target.Request.SessionId ||
            source.Revision != reference.Revision || source.Plan is null || source.Requirements is null ||
            source.Catalog is null || source.Construction?.Compact is not { } intent || checkpoint is null ||
            checkpoint.PlanHash != reference.PlanHash || PlanningConstruction.Hash(source.Plan) != reference.PlanHash)
            throw new PlanningConflictException("The selected owner, revision and accepted plan must match.");
        PlanningArtifactApproval.VerifyCheckpoints(source.Construction);
        if (intent.Sources.Any(s => s.Version != PlanningGraphCompiler.Fingerprint(s.Text)))
            throw new PlanningConflictException("The original intent index has changed.");

        var resources = new BaselineWorkspace(workspace, reference.WorkspaceParent, source.Request.Name, target.Request.Name);
        var node = JsonSerializer.SerializeToNode(source.Plan, PlanningJsonContext.Default.TaskPlan)!;
        resources.BindPlan(node);
        var baseline = node.Deserialize(PlanningJsonContext.Default.TaskPlan)!;
        target.Request.Baseline = baseline;
        var additional = target.Request.Prompt;
        target.Request.Prompt = resources.BindText(source.Request.Prompt);
        var requirements = JsonSerializer.SerializeToNode(source.Requirements, PlanningJsonContext.Default.PlanningRequirements)!
            .Deserialize(PlanningJsonContext.Default.PlanningRequirements)!;
        requirements.Summary = resources.BindText(requirements.Summary);
        requirements.Outcomes = requirements.Outcomes.Select(item => item with { Description = resources.BindText(item.Description) }).ToList();
        target.Requirements = requirements;
        var construction = target.Construction!;
        construction.OpenScopes = source.Construction.OpenScopes.Append("/root").Distinct(StringComparer.Ordinal).ToList();
        construction.Requirements = requirements.Outcomes.Select(item => new PlanningConstructionRequirement { Id = item.Id }).ToList();
        // Only the indexed original and its interface declarations cross owners. Keep generated step names available for new work.
        construction.Compact = new()
        {
            NextStep = intent.NextStep,
            Sources = intent.Sources.Select(item => new PlanningConstructionSource
            {
                Id = item.Id, Kind = item.Kind, Text = resources.BindText(item.Text), Version = PlanningGraphCompiler.Fingerprint(resources.BindText(item.Text)),
                ContinuationOf = item.ContinuationOf, Indexed = item.Indexed, Inputs = CopyInputs(item.Inputs), Outputs = CopyInputs(item.Outputs)
            }).ToList(),
            GlobalSourceIds = [.. intent.GlobalSourceIds],
            RequirementSources = intent.RequirementSources.ToDictionary(pair => pair.Key, pair => pair.Value.ToList(), StringComparer.Ordinal)
        };
        if (!PlanningCompactConstruction.SourcesComplete(target))
            throw new PlanningConflictException("The accepted baseline requires a complete, verifiable original intent index.");
        target.Request.Prompt += "\n\n" + additional;
        target.Requirements.Summary = target.Request.Prompt;
        target.Catalog = JsonSerializer.SerializeToNode(source.Catalog, PlanningJsonContext.Default.PlanningCatalog)!
            .Deserialize(PlanningJsonContext.Default.PlanningCatalog)!;
        // Compare known operation versions to the destination runtime, including discoveries still awaiting a binding.
        target.Discovery.Resolved = source.Discovery.Resolved.Select(capability =>
            JsonSerializer.SerializeToNode(capability, PlanningJsonContext.Default.PlanningCapability)!
                .Deserialize(PlanningJsonContext.Default.PlanningCapability)!).ToList();
        target.Request.Options[SourceOption] = new JsonObject
        {
            ["session"] = reference.SessionId, ["revision"] = reference.Revision, ["checkpoint"] = checkpoint.Sequence,
            ["sourcePlanHash"] = reference.PlanHash, ["baselineHash"] = PlanningConstruction.Hash(baseline),
            ["sourceDirectory"] = resources.Source, ["destinationDirectory"] = resources.Destination
        };
        if (reference.AwaitScopedRevision) target.Request.Options[SourceOption]!["awaitScopedRevision"] = true;

        List<TaskInput>? CopyInputs(List<TaskInput>? inputs)
        {
            if (inputs is null) return null;
            var value = JsonSerializer.SerializeToNode(inputs, PlanningJsonContext.Default.ListTaskInput)!;
            resources.BindPlan(value);
            return value.Deserialize(PlanningJsonContext.Default.ListTaskInput)!;
        }
        requirements.Inputs = CopyInputs(requirements.Inputs);
        requirements.Outputs = CopyInputs(requirements.Outputs);
        var tasks = new TaskPlanSymbols(baseline).Tasks.Keys.ToHashSet(StringComparer.Ordinal);
        return source.Construction.Checkpoints.Where(c => c.TaskIds.Except(c.InvalidatedTaskIds).Any(tasks.Contains) ||
                c.PlanHash == reference.PlanHash && c.InvalidatedTaskIds.Count == 0 && c.Step?.InputTaskIds.Any(tasks.Contains) == true)
            .SelectMany(c => c.RequirementIds).Intersect(construction.Requirements.Select(r => r.Id)).ToList();
    }

    internal static async Task ValidateAsync(PlanningSession state, IReadOnlyList<string> associatedRequirements, IPlanningRuntime runtime, CancellationToken ct)
    {
        var catalog = state.Catalog!;
        var verified = await runtime.DiscoverAsync(state.Request, ct);
        var known = catalog.Capabilities.Concat(state.Discovery.Resolved).DistinctBy(c => (c.Id, c.Version)).ToList();
        if (known.DistinctBy(c => c.Id).Count() != known.Count || known.Any(c =>
            !verified.AllowedStepTypes.Contains(c.StepType) || verified.Policy.DeniedCapabilityIds.Contains(c.Id)))
            throw new PlanningConflictException("A baseline operation is ambiguous or outside the destination policy.");
        verified.Capabilities = known;
        var diagnostics = await runtime.ValidateCatalogAsync(verified, ct);
        if (diagnostics.Count == 0)
        {
            state.Discovery.Sources = (await runtime.Capabilities.ListSourcesAsync(ct)).ToList();
            verified.Capabilities = catalog.Capabilities;
            state.Catalog = verified;
            diagnostics = TaskPlanCompiler.ValidateConstruction(state.Plan!, verified, state.Request,
                state.Construction!.OpenScopes.ToHashSet(StringComparer.Ordinal), declaredOutputs: state.Requirements!.Outputs).Diagnostics;
        }
        if (diagnostics.Count > 0) throw new PlanningConflictException("Baseline validation failed. " +
            string.Join(", ", diagnostics.Select(d => d.Code + " " + d.Location).Distinct().Take(8)));
        // A single new technical contribution makes validated producers available for ordinary closure and global review.
        // Historical requirement associations describe contributions only. No completion or review crosses owners.
        state.Construction!.Checkpoints.Add(new()
        {
            Sequence = 1, BaseHash = PlanningConstruction.Hash(null), PlanHash = PlanningConstruction.Hash(state.Plan),
            TaskIds = new TaskPlanSymbols(state.Plan!).Tasks.Keys.ToList(), RequirementIds = associatedRequirements.ToList(),
            ClosedRequirementIds = [], Fragment = new() { ["transition"] = "accepted_plan_baseline" }
        });
        foreach (var requirement in state.Construction.Requirements.Where(r => associatedRequirements.Contains(r.Id)))
        {
            requirement.Status = "in_progress";
            requirement.Checkpoints.Add(1);
        }
    }
}
