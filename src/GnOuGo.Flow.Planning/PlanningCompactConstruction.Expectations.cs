using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    internal static void CiteSourceRoles(PlanningSession state, JsonArray requirements)
    {
        if (state.Construction?.Compact is not { } compact || !compact.Sources.Any(s => s.Role is not null)) return;
        var indexed = compact.Sources.Where(s => s.Role is not null).ToDictionary(s => s.Id, StringComparer.Ordinal);
        foreach (var row in requirements.OfType<JsonObject>())
            if (row["id"]?.ToString() is { } id && compact.RequirementSources.GetValueOrDefault(id) is [var link] &&
                indexed.TryGetValue(link, out var source) && row["original"]?.ToString() == source.Text &&
                source.Version == PlanningGraphCompiler.Fingerprint(source.Text))
                row["proposedRole"] = source.Role;
    }

    internal static PlanningReadExpectation? ReadExpectation(JsonObject roles, string original)
    {
        var key = roles["key"]!.GetValue<string>();
        if (string.IsNullOrWhiteSpace(key) || !original.Contains(key, StringComparison.Ordinal))
            return null; // Only the independently declared return survives. No binding to a guessed value.
        // A paraphrased label cannot become source evidence. Keep independent
        // quoted facts. Null means unknown and is distinct from an empty side.
        string? Quote(JsonNode? item) => item?.GetValue<string>() is { } text &&
            !string.IsNullOrWhiteSpace(text) && original.Contains(text, StringComparison.Ordinal) ? text : null;
        var links = roles["then"]!.AsArray().OfType<JsonObject>().Select(item =>
        {
            // Older issued decisions place both literal sides on the link.
            var sides = item["argument"] as JsonObject ?? item;
            string? Side(string name) => sides[name] is null || sides[name]!.ToString() == "" ? "" : Quote(sides[name]);
            return new PlanningReadDependency(Quote(item["observation"]), Side("prefix"), Side("suffix"));
        }).ToList();
        return new(roles["output"]!.GetValue<string>(), key, Quote(roles["first"]), links);
    }

    private static JsonObject ObservationRoles(PlanningReadExpectation expected) => new()
    {
        ["key"] = expected.Key, ["first"] = expected.First, ["output"] = expected.Output,
        ["then"] = new JsonArray(expected.Then.Select(next => (JsonNode)new JsonObject
        {
            ["observation"] = next.Observation, ["prefix"] = next.Prefix, ["suffix"] = next.Suffix
        }).ToArray())
    };

    internal static void ProjectExpectation(PlanningSession state, JsonObject context)
    {
        if (state.Construction?.Compact is not { Blocks: [{ ReadExpectation: { } expected }] } compact ||
            compact.Sources.Any(s => s.Kind is "revision_page" or "answer_page") ||
            context["verification"] is JsonObject window && window["composition"] is null) return;
        var candidate = state.Construction.Candidate!;
        var plan = candidate.Plan;
        // The operation choice is an interpretation, distinct from the original quotes.
        // Compare order only for a selection explicitly covering the whole chain.
        var sequence = state.Construction.Checkpoints.Where(c => c.InvalidatedTaskIds.Count == 0)
            .Select(c => c.Step).Append(compact.CurrentStep).FirstOrDefault(s => s?.OperationIds.Count == expected.Then.Count + 1);
        context["sourceExpectation"] = CompareObservations(expected, plan,
            id => FindContract(state, id) is { EffectKind: "read" } capability ? TaskOperations.Describe(capability) : null,
            sequence?.OperationIds);
    }

    internal static JsonObject CompareObservations(PlanningReadExpectation expected, TaskPlan plan,
        Func<string, PlanningOperation?> read, IReadOnlyList<string>? selected)
    {
        var facts = ObservationRoles(expected);
        var conflicts = new List<string>();
        var tasks = plan.Root.Tasks;
        // The chain declaration entails at least two observations. Unquoted
        // roles cannot prove an exact count or positional correspondence.
        var aligned = tasks.Count == expected.Then.Count + 1;
        if (tasks.Count < 2 || !aligned && expected.First is not null && expected.Then.All(link => link.Observation is not null))
            conflicts.Add("observation count");
        if (plan.Root.Always.Count > 0 || plan.Groups.Count > 0 || plan.Inputs.Count > 0) conflicts.Add("scope");
        PlanningOperation? previous = null;
        for (var i = 0; i < tasks.Count; i++)
        {
            var task = tasks[i];
            var op = task.Operation is null ? null : read(task.Operation);
            if (task.Kind != "operation" || op is null) conflicts.Add(task.Id + " effect");
            if (task.Requires is not null || task.Condition is not null) conflicts.Add(task.Id + " guard");
            if (selected is not null && i < selected.Count && selected[i] != task.Operation) conflicts.Add(task.Id + " producer order");
            if (task.Inputs is not [{ Value: { } argument }]) conflicts.Add(task.Id + " inputs");
            else if (i == 0)
            {
                var literal = argument.Kind switch { "string" => argument.Text, "number" => argument.NumberToken?.ToString(), _ => null };
                if (literal != expected.Key) conflicts.Add(task.Id + " key");
            }
            else if (aligned ? !Matches(argument, tasks[i - 1].Id, previous, expected.Then[i - 1]) :
                !TaskPlanCompiler.Values(argument).Any(v => Direct(v, tasks[i - 1].Id, previous)))
                conflicts.Add(task.Id + " argument");
            previous = op;
        }
        if (tasks.Count == 0 || plan.Root.Outputs is not [var result] || result.Name != expected.Output ||
            !Direct(result.Value, tasks[^1].Id, previous)) conflicts.Add("public return");
        facts["conflicts"] = List(conflicts);
        return facts;

        static bool Direct(TaskValue value, string producer, PlanningOperation? operation) =>
            value.Kind == "output" && value.Source == producer && operation?.Outputs.Any(p => p.Name == value.Port) == true;

        static bool Matches(TaskValue value, string producer, PlanningOperation? operation, PlanningReadDependency link)
        {
            if (Direct(value, producer, operation)) return link.Prefix is null or "" && link.Suffix is null or "";
            if (value is not { Kind: "string_operation", Text: "concat" } ||
                value.Items.Count(v => v.Kind != "string") != 1) return false;
            var at = value.Items.FindIndex(v => v.Kind != "string");
            return Direct(value.Items[at], producer, operation) &&
                (link.Prefix is null || link.Prefix == string.Concat(value.Items.Take(at).Select(v => v.Text))) &&
                (link.Suffix is null || link.Suffix == string.Concat(value.Items.Skip(at + 1).Select(v => v.Text)));
        }
    }
}
