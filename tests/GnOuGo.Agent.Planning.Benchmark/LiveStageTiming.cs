using System.Diagnostics;
using System.Text.Json.Nodes;

internal static class LiveStageTiming
{
    internal static readonly ActivitySource Source = new("GnOuGo.Planning.Benchmark");

    internal static IDisposable Listen(TextWriter output)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "GnOuGo.Planning.Benchmark" or "GnOuGo.Flow.Planning",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                var span = new JsonObject { ["timing_stage"] = activity.OperationName, ["source"] = activity.Source.Name,
                    ["start_utc"] = activity.StartTimeUtc, ["duration_ms"] = activity.Duration.TotalMilliseconds,
                    ["span"] = activity.SpanId.ToString(), ["parent_span"] = activity.ParentSpanId.ToString() };
                if (activity.Source.Name == "GnOuGo.Flow.Planning" && activity.OperationName == "prepare_contribution" &&
                    activity.GetTagItem("planning.contribution.reason") is string reason && reason is
                        "phase" or "repair" or "approved" or "no_construction" or "reconstruction" or "correction" or
                        "no_block" or "completion_only" or "bound_step" or "no_obligation" or "scope" or "requested_navigation" or
                        "no_contract" or "unavailable_contract" or "no_current_descriptor" or "unfocused_catalog" or "no_action" or
                        "schema_profile" or "schema_budget" or "mandatory_budget" or "combined_budget" or "partial" or "offered")
                {
                    // Record the actual packing decision. Never serialize arbitrary tags,
                    // request identifiers, evidence, prompts or operation names.
                    var contribution = new JsonObject { ["reason"] = reason };
                    foreach (var key in new[] { "candidates", "contracts", "tokens", "schema_tokens", "limit", "invalid_schemas" })
                    {
                        var value = activity.GetTagItem("planning.contribution." + key);
                        if (value is int count) contribution[key] = count;
                        else if (value is long size) contribution[key] = size;
                    }
                    span["contribution"] = contribution;
                }
                // Measurements are diagnostics. An unavailable output stream cannot change
                // a successful provider call or prevent its receipt from being saved.
                try { output.WriteLine(span.ToJsonString()); }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
            }
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }
}
