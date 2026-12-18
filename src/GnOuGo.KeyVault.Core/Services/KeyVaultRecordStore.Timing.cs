using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace GnOuGo.KeyVault.Core.Services;

public sealed partial class KeyVaultRecordStore
{
    private static readonly Meter RecordMeter = new("GnOuGo.KeyVault.Core");
    private static readonly Histogram<double> ReadDuration =
        RecordMeter.CreateHistogram<double>("gnougo.keyvault.read.stage.duration", "ms");

    // Consecutive boundaries on one read. Never attach keys, values or tenant names.
    private struct ReadClock()
    {
        private long _start = ReadDuration.Enabled ? Stopwatch.GetTimestamp() : 0;

        internal void Complete(string stage)
        {
            if (_start == 0) return;
            var end = Stopwatch.GetTimestamp();
            ReadDuration.Record(Stopwatch.GetElapsedTime(_start, end).TotalMilliseconds, new KeyValuePair<string, object?>("stage", stage));
            _start = end;
        }
    }
}
