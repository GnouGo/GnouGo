using System.Diagnostics.Metrics;
using System.Text.Json.Nodes;

internal sealed class KeyVaultReadMeasurements : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly Dictionary<string, (long Count, double Milliseconds)> _totals = new(StringComparer.Ordinal);

    internal KeyVaultReadMeasurements()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == "GnOuGo.KeyVault.Core" && instrument.Name == "gnougo.keyvault.read.stage.duration")
                listener.EnableMeasurementEvents(instrument);
        };
        _listener.SetMeasurementEventCallback<double>((_, duration, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key != "stage" || tag.Value is not string stage) continue;
                lock (_totals)
                {
                    var total = _totals.GetValueOrDefault(stage);
                    _totals[stage] = (total.Count + 1, total.Milliseconds + duration);
                }
            }
        });
        _listener.Start();
    }

    internal JsonObject Take()
    {
        lock (_totals)
        {
            var result = new JsonObject();
            foreach (var (stage, total) in _totals)
                result[stage] = new JsonObject { ["count"] = total.Count, ["ms"] = total.Milliseconds };
            _totals.Clear();
            return result;
        }
    }

    public void Dispose() => _listener.Dispose();
}
