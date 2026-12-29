#pragma warning disable CS0618
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using Reignite.Optimizely.Dxp.Telemetry.OpenTelemetry;
using Xunit;

namespace Reignite.Optimizely.Dxp.Telemetry.Tests
{
    public sealed class Sinkhole
    {
        public volatile bool Fail;
        public readonly List<Captured> Rows = new List<Captured>();
    }

    internal sealed class LogCollector : BaseExporter<LogRecord>
    {
        private readonly Sinkhole _s; public LogCollector(Sinkhole s) { _s = s; }
        public override ExportResult Export(in Batch<LogRecord> batch)
        {
            if (_s.Fail) throw new InvalidOperationException("simulated exporter failure");
            foreach (var r in batch)
            {
                var c = new Captured();
                foreach (var kv in r.Attributes ?? Array.Empty<KeyValuePair<string, object?>>())
                {
                    if (kv.Key == "microsoft.custom_event.name") c.Name = kv.Value?.ToString() ?? "";
                    else if (kv.Key != "{OriginalFormat}") c.Props[kv.Key] = kv.Value?.ToString() ?? "";
                }
                lock (_s.Rows) _s.Rows.Add(c);
            }
            return ExportResult.Success;
        }
    }

    internal sealed class MetricCollector : BaseExporter<Metric>
    {
        private readonly Sinkhole _s; public MetricCollector(Sinkhole s) { _s = s; }
        public override ExportResult Export(in Batch<Metric> batch)
        {
            if (_s.Fail) throw new InvalidOperationException("simulated exporter failure");
            foreach (var m in batch)
                foreach (var p in m.GetMetricPoints())
                {
                    var c = new Captured { IsMetric = true, Sum = p.GetGaugeLastValueDouble() };
                    foreach (var t in p.Tags) c.Props[t.Key] = t.Value?.ToString() ?? "";
                    c.Name = c.Props.TryGetValue("row.name", out var n) ? n : m.Name;
                    c.Props.Remove("row.name");
                    lock (_s.Rows) _s.Rows.Add(c);
                }
            return ExportResult.Success;
        }
    }

    public sealed class OtelHost : IHost
    {
        private readonly Sinkhole _s = new Sinkhole();
        public DxpTelemetryRegistration Reg { get; }
        public OtelHost(DxpTelemetryOptions o)
        {
            Reg = ReigniteDxpTelemetry.Register(o,
                mb => mb.AddReader(new PeriodicExportingMetricReader(new MetricCollector(_s), 3600000)),
                lo => lo.AddProcessor(new SimpleLogRecordExportProcessor(new LogCollector(_s))));
        }
        public void FailExporter() => _s.Fail = true;
        public List<Captured> Collect()
        {
            lock (_s.Rows) return _s.Rows.GroupBy(r => r.IsMetric ? r.Name + "|" + string.Join(",", r.Props.OrderBy(p => p.Key).Select(p => p.Value)) : Guid.NewGuid().ToString()).Select(g => g.Last()).ToList();
        }
        public void Dispose() => Reg.Dispose();
    }

    public partial class AdapterContractTests
    {
        private const string AdapterName = "OpenTelemetry";
        private static IHost NewHost(Action<DxpTelemetryOptions>? tweak = null) { var o = On(); tweak?.Invoke(o); return new OtelHost(o); }
        // The Azure Monitor exporter (not the in-memory test exporter) carries the connection string, so the destination is not observable through the seam.
        private static void AssertDestination(Captured c) { }
    }
}
