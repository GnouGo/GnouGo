using System.Text.Json.Nodes;
using GnOuGo.Flow.Core.Planning;

namespace GnOuGo.Flow.Planning;

internal static partial class PlanningCompactConstruction
{
    // Walk the bounded, already visible directory backwards. A row is a
    // possibility, never an invocation or a substitute for checking meaning.
    // The visited set stops cycles without forbidding repeated fresh reads.
    internal static JsonObject ProducerChoices(PlanningSession state, CapabilitySummary[] reads, out HashSet<string> connected)
    {
        var choices = new JsonObject();
        var seen = connected = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<CapabilitySummary>();
        var returned = (state.Plan?.Root.Outputs ?? []).Select(o => o.Name).ToHashSet(StringComparer.Ordinal);
        var requirements = state.Requirements;
        // Preserve the producing port through guaranteed nested fields.
        // An array is a value here. Projecting one item needs an explicit
        // loop or a checked index and is never an unconditional source.
        var observed = reads.ToDictionary(read => read, read => read.Operation!.Outputs.Where(port => port.Required)
            .SelectMany(port => RequiredFields(new() { Kind = "output", Source = read.Name, Port = port.Name }, port.Schema))
            .Take(TaskInterfaceIndexSize).ToArray());
        foreach (var result in requirements?.Outputs ?? [])
            if (result.Required && !returned.Contains(result.Name))
                Find("return", result.Name, TaskPlanCompiler.TypeSchema(result.Type, state.Request), null);
        foreach (var commitment in (requirements?.Outcomes ?? []).SelectMany(r => r.Commitments ?? []))
            foreach (var read in reads.Where(r => r.Operation!.Id == commitment.Operation))
                if (seen.Add(read.Name)) queue.Enqueue(read);
        while (queue.TryDequeue(out var consumer))
            foreach (var port in consumer.Operation!.Inputs.Where(p => p.Required))
                Find(consumer.Name, port.Name, port.Schema, consumer);
        return choices;

        static JsonNode Project(string task, TaskValue field)
        {
            var path = new Stack<string>();
            while (field.Kind == "field")
            {
                path.Push(field.Port!);
                field = field.Items[0];
            }
            return new JsonObject { ["source"] = task, ["port"] = field.Port, ["path"] = List(path) };
        }

        void Find(string role, string port, JsonObject type, CapabilitySummary? consumer)
        {
            var possible = reads.Where(r => r != consumer && (r.Operation!.Outputs.Any(p => p.Required && PlanningContractCompatibility.Fits(p.Schema, type)) ||
                observed[r].Any(p => p.Value.Kind == "field" &&
                PlanningContractCompatibility.Fits(p.Schema, type)))).ToArray();
            foreach (var read in possible)
                if (seen.Add(read.Name)) queue.Enqueue(read);
            var inputs = (requirements?.Inputs ?? []).Where(p => p.Required &&
                PlanningContractCompatibility.Fits(TaskPlanCompiler.TypeSchema(p.Type, state.Request), type))
                .Select(p => p.Name).ToArray();
            // Only already visible root producers have usable output references here.
            var accepted = (from task in state.Plan?.Root.Tasks ?? []
                            from read in reads
                            where read.Operation!.Id == task.Operation && task.Kind == "operation"
                            from output in read.Operation!.Outputs
                            where output.Required && PlanningContractCompatibility.Fits(output.Schema, type)
                            select (JsonNode)new JsonObject { ["source"] = task.Id, ["port"] = output.Name }).ToArray();
            var projections = (from task in state.Plan?.Root.Tasks ?? []
                               from read in reads
                               where read.Operation!.Id == task.Operation && task.Kind == "operation"
                               from field in observed[read]
                               where field.Value.Kind == "field" && PlanningContractCompatibility.Fits(field.Schema, type)
                               select Project(task.Id, field.Value)).ToArray();
            if (inputs.Length + accepted.Length + projections.Length > 0)
            {
                var values = (choices["available"] ??= new JsonArray()).AsArray();
                var row = new JsonObject { ["port"] = port };
                if (consumer is not null) row["consumer"] = role;
                if (inputs.Length > 0) row["inputs"] = List(inputs);
                if (accepted.Length > 0) row["observations"] = new JsonArray(accepted);
                if (projections.Length > 0) row["projected"] = new JsonArray(projections);
                values.Add((JsonNode)row);
            }
            // Equal types often describe every service. Such a list adds
            // nothing to the complete interfaces already shown.
            if (possible.Length > 0 && possible.Length < reads.Length - (consumer is null ? 0 : 1))
            {
                var directory = (choices[consumer is null ? "returns" : "arguments"] ??= new JsonObject()).AsObject();
                var fields = consumer is null ? directory : (directory[role] ??= new JsonObject()).AsObject();
                fields[port] = List(possible.Select(r => r.Name));
            }
        }
    }
}
