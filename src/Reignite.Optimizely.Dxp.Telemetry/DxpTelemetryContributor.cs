using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Reignite.Optimizely.Counters.Core.Telemetry;
using Reignite.Profiler.IncidentTelemetry;

namespace Reignite.Optimizely.Dxp.Telemetry
{
    /// <summary>
    /// Contributes this library's own counters to the Reignite Profiler's incident capture.
    /// <para>
    /// Registered once (<see cref="DxpTelemetryServiceCollectionExtensions.AddReigniteDxpTelemetry"/>) as both
    /// <see cref="ITelemetryContributor"/> (found by the Profiler) and <see cref="IMetricTap"/> (added to the
    /// library's composite tracker), so every counter the library already publishes is also offered to the capture -
    /// one recording path, no second listener. It owns no sink, transport, connection string or privacy code.
    /// </para>
    /// Counter names are exactly the published names (<see cref="CounterNames"/>), e.g. <c>cache-evictions-capacity</c>;
    /// the vendor is carried by the observation source <see cref="CounterNames.EventSourceName"/>, never by a name prefix.
    /// </summary>
    public sealed class DxpTelemetryContributor : ITelemetryContributor, IMetricTap
    {
        /// <summary>Contributor name on exported rows.</summary>
        public const string ContributorName = "dxp";

        private static readonly string[] EvictionNames =
        {
            CounterNames.CmsCache.EvictionsExpired, CounterNames.CmsCache.EvictionsCapacity,
            CounterNames.CmsCache.EvictionsReplaced, CounterNames.CmsCache.EvictionsTokenExpired,
        };

        private readonly Dictionary<string, MetricKind> _declared;
        private readonly long[] _evictionTotals = new long[EvictionNames.Length];
        private readonly DxpTelemetryOptions _options;
        private ITelemetryObservationSink? _sink;
        private IDisposable? _runtimeListener;
        private long _faults;

        public DxpTelemetryContributor() : this(new DxpTelemetryOptions()) { }

        public DxpTelemetryContributor(DxpTelemetryOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _declared = BuildDeclared();
        }

        public string Name => ContributorName;

        /// <summary>Observations dropped because the capture threw. Never surfaced as an exception.</summary>
        public long Faults => Interlocked.Read(ref _faults);

        /// <summary>The counters this contributor offers: name to kind.</summary>
        internal IReadOnlyDictionary<string, MetricKind> Declared => _declared;

        public bool IsEnabled => Volatile.Read(ref _sink) != null;

        public void DeclareMetrics(ITelemetryMetricRegistry registry)
        {
            if (registry == null) throw new ArgumentNullException(nameof(registry));
            foreach (var kv in _declared) registry.Declare(kv.Key, kv.Value, UnitFor(kv.Key));
            if (RuntimeCounterListener.IsSupported && _options.EnableRuntimeCounters)
                foreach (var n in RuntimeCounterListener.CounterNames) registry.Declare(n, MetricKind.Gauge, "");
        }

        public void Attach(ITelemetryObservationSink sink)
        {
            if (sink == null) throw new ArgumentNullException(nameof(sink));
            Volatile.Write(ref _sink, sink);
            if (RuntimeCounterListener.IsSupported && _options.EnableRuntimeCounters && _runtimeListener == null)
                _runtimeListener = RuntimeCounterListener.TryStart(sink, () => Interlocked.Increment(ref _faults));
        }

        /// <summary>Cumulative eviction totals since process start, once per exported incident. Cheap, never throws.</summary>
        public IReadOnlyList<ContributedRow> DrainSupplementalRows(IncidentEnvelope envelope)
        {
            var values = new Dictionary<string, double>();
            for (var i = 0; i < EvictionNames.Length; i++)
                values[EvictionNames[i].Replace('-', '_')] = Interlocked.Read(ref _evictionTotals[i]);
            return new[] { new ContributedRow("cache-eviction-totals", new Dictionary<string, string>(), values) };
        }

        // ---- IMetricTap: runs on the recording thread; cheap, never throws ----
        public void TrackMetric(string name, double value) => Forward(name, value);
        public void TrackMetric(string name, double value, string d1, string v1) => Forward(name, value);
        public void TrackMetric(string name, double value, string d1, string v1, string d2, string v2) => Forward(name, value);
        public void TrackMetric(string name, double value, string d1, string v1, string d2, string v2, string d3, string v3) => Forward(name, value);

        // Dimensions are intentionally not forwarded: this library's dimensions can carry content identifiers.
        private void Forward(string name, double value)
        {
            if (name == null || !_declared.TryGetValue(name, out var kind)) return;
            var idx = Array.IndexOf(EvictionNames, name);
            if (idx >= 0) Interlocked.Add(ref _evictionTotals[idx], (long)value);
            var sink = Volatile.Read(ref _sink);
            if (sink == null) return;
            try { sink.Observe(new MetricObservation(name, kind, value, DateTimeOffset.UtcNow, UnitFor(name), CounterNames.EventSourceName)); }
            catch (Exception) { Interlocked.Increment(ref _faults); } // counted, never thrown onto the recording thread
        }

        private static Dictionary<string, MetricKind> BuildDeclared()
        {
            var d = new Dictionary<string, MetricKind>(StringComparer.Ordinal);
            foreach (var t in new[]
            {
                typeof(CounterNames.CmsCache), typeof(CounterNames.Runtime.ThreadPool),
                typeof(CounterNames.Runtime.GarbageCollection), typeof(CounterNames.Runtime.Contention),
            })
                foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Static))
                    if (f.IsLiteral && f.FieldType == typeof(string) && f.GetRawConstantValue() is string n)
                        d[n] = Array.IndexOf(EvictionNames, n) >= 0 ? MetricKind.Counter : MetricKind.Gauge;
            return d;
        }

        private static string UnitFor(string name)
            => name.EndsWith("-ms", StringComparison.Ordinal) ? "ms"
             : name.EndsWith("-seconds", StringComparison.Ordinal) ? "s"
             : name.EndsWith("-percent", StringComparison.Ordinal) ? "%"
             : "";

        internal void Dispose() { _runtimeListener?.Dispose(); }
    }

    /// <summary>Opt-in settings for the contributor. Nothing here concerns a destination.</summary>
    public sealed class DxpTelemetryOptions
    {
        /// <summary>Opt-in: also contribute selected System.Runtime EventCounters. .NET 6+ only; ignored on .NET Framework.</summary>
        public bool EnableRuntimeCounters { get; set; }
    }
}
