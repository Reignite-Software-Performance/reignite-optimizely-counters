using System;
using System.Collections.Generic;
using Reignite.Profiler.IncidentTelemetry;
#if NET6_0_OR_GREATER
using System.Diagnostics.Tracing;
#endif

namespace Reignite.Optimizely.Dxp.Telemetry
{
    /// <summary>
    /// Opt-in feed of selected System.Runtime EventCounters. Names are the runtime's own (kebab-case, e.g.
    /// <c>threadpool-queue-length</c>) and the source is <c>System.Runtime</c>, per the .NET naming convention.
    /// Unsupported (a no-op) on .NET Framework.
    /// </summary>
    internal static class RuntimeCounterListener
    {
        public static readonly IReadOnlyList<string> CounterNames = new[]
        {
            "cpu-usage", "working-set", "gc-heap-size", "alloc-rate", "time-in-gc", "threadpool-thread-count",
            "threadpool-queue-length", "exception-count", "monitor-lock-contention-count",
        };

#if NET6_0_OR_GREATER
        public const bool IsSupported = true;
        public static IDisposable? TryStart(ITelemetryObservationSink sink, Action onFault) => new Listener(sink, onFault);

        /// <summary>Maps one EventCounters payload to an observation; null when it is not one of ours.</summary>
        internal static MetricObservation? Map(IDictionary<string, object> p)
        {
            if (!p.TryGetValue("Name", out var n) || !(n is string name) || Array.IndexOf((string[])CounterNames, name) < 0) return null;
            double v;
            if (p.TryGetValue("Mean", out var mean) && mean is double dm) v = dm;
            else if (p.TryGetValue("Increment", out var inc) && inc is double di) v = di;
            else return null;
            var unit = p.TryGetValue("DisplayUnits", out var u) && u is string us ? us : "";
            return new MetricObservation(name, MetricKind.Gauge, v, DateTimeOffset.UtcNow, unit, "System.Runtime");
        }

        private sealed class Listener : EventListener
        {
            private readonly ITelemetryObservationSink _sink;
            private readonly Action _onFault;
            private volatile bool _disposed;
            public Listener(ITelemetryObservationSink sink, Action onFault) { _sink = sink; _onFault = onFault; }

            protected override void OnEventSourceCreated(EventSource source)
            {
                if (source.Name == "System.Runtime")
                    EnableEvents(source, EventLevel.Informational, EventKeywords.None, new Dictionary<string, string?> { ["EventCounterIntervalSec"] = "1" });
            }

            protected override void OnEventWritten(EventWrittenEventArgs e)
            {
                if (_disposed || e.EventName != "EventCounters" || e.Payload == null || e.Payload.Count == 0) return;
                if (!(e.Payload[0] is IDictionary<string, object> p)) return;
                try { var o = Map(p); if (o != null) _sink.Observe(o); }
                catch (Exception) { _onFault(); } // a capture fault never reaches the runtime's event pipeline
            }

            public override void Dispose() { _disposed = true; base.Dispose(); }
        }
#else
        public const bool IsSupported = false;
        public static IDisposable? TryStart(ITelemetryObservationSink sink, Action onFault) => null;
#endif
    }
}
