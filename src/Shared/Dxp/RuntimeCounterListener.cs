using System;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
using Reignite.Profiler.IncidentTelemetry;

namespace Reignite.Optimizely.Dxp.Telemetry.Internal
{
    /// <summary>
    /// Opt-in single source for System.Runtime EventCounters. It is the ONLY acquisition path it creates; it does not
    /// touch the host's telemetry pipeline. Created at most once per registration.
    /// </summary>
    internal sealed class RuntimeCounterListener : EventListener
    {
        private readonly IncidentTelemetryCapture _capture;
        private EventSource? _runtime;
        private volatile bool _disposed;

        public RuntimeCounterListener(IncidentTelemetryCapture capture)
        {
            _capture = capture;
            if (_runtime != null) Enable(_runtime);
        }

        private void Enable(EventSource s)
            => EnableEvents(s, EventLevel.Informational, EventKeywords.None, new Dictionary<string, string?> { ["EventCounterIntervalSec"] = "1" });

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name != "System.Runtime") return;
            _runtime = source;
            Enable(source); // base constructor may run this before the field is assigned; the ctor re-checks
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (_disposed || e.EventName != "EventCounters" || e.Payload == null || e.Payload.Count == 0) return;
            if (!(e.Payload[0] is IDictionary<string, object> p) || !p.TryGetValue("Name", out var n)) return;
            var name = n as string; if (name == null) return;
            double v; string unit = "";
            if (p.TryGetValue("Mean", out var mean) && mean is double dm) v = dm;
            else if (p.TryGetValue("Increment", out var inc) && inc is double di) v = di;
            else return;
            if (p.TryGetValue("DisplayUnits", out var u) && u is string us) unit = us;
            const MetricKind kind = MetricKind.Gauge; // EventCounter values are per-interval readings, not cumulative
            try { _capture.Observe(new MetricObservation("runtime." + name, kind, v, DateTimeOffset.UtcNow, unit, "System.Runtime")); }
            catch (Exception) { /* fail-open: a capture fault never reaches the runtime's event pipeline */ }
        }

        public override void Dispose() { _disposed = true; base.Dispose(); }
    }
}
