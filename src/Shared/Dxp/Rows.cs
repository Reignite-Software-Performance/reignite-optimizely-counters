using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Reignite.Optimizely.Dxp.Telemetry.Internal
{
    internal enum RowKind { Metric, Event }

    /// <summary>
    /// SDK-neutral row the adapters write. Metric rows are the AppMetrics baseline; event rows are the versioned
    /// incident AppEvents, canary and capacity-eviction events. Never carries free text.
    /// </summary>
    internal sealed class TelemetryRow
    {
        public RowKind Kind;
        public string Name = "";
        public DateTimeOffset Timestamp;
        // metric aggregate
        public double Sum, Min, Max;
        public int Count;
        public Dictionary<string, string> Properties = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Deterministic wire-size estimate (UTF-8 of a compact serialization) used for the emitted-bytes report.</summary>
        public long EstimateBytes()
        {
            var sb = new StringBuilder(128);
            sb.Append(Kind).Append('|').Append(Name).Append('|').Append(Timestamp.ToString("o", CultureInfo.InvariantCulture));
            if (Kind == RowKind.Metric)
                sb.Append('|').Append(Sum.ToString("R", CultureInfo.InvariantCulture)).Append('|').Append(Count).Append('|')
                  .Append(Min.ToString("R", CultureInfo.InvariantCulture)).Append('|').Append(Max.ToString("R", CultureInfo.InvariantCulture));
            foreach (var kv in Properties) sb.Append('|').Append(kv.Key).Append('=').Append(kv.Value);
            return Encoding.UTF8.GetByteCount(sb.ToString());
        }
    }

    /// <summary>SDK-specific writer. Each adapter owns a SEPARATE client/exporter bound to the supplied connection string.</summary>
    internal interface IRowWriter : IDisposable
    {
        void Write(TelemetryRow row);
        System.Threading.Tasks.Task FlushAsync(System.Threading.CancellationToken cancellationToken);
    }
}
