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
