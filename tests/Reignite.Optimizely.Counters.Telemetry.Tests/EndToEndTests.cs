#if NET6_0_OR_GREATER
// Real EventCounters only exist on .NET 6+. On .NET Framework (CMS 11) Core publishes raw WriteMetricEvent events and no
// "EventCounters" events at all, so the listener has nothing to read there; see docs/DXP_TELEMETRY.md.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Reignite.Optimizely.Counters.Core.Telemetry;
using Reignite.Profiler.IncidentTelemetry;
using Reignite.Profiler.IncidentTelemetry.Counters;
using Xunit;

namespace Reignite.Optimizely.Counters.Telemetry.Tests
{
    public class EndToEndTests
    {
        private sealed class Sink : ITelemetryObservationSink
        {
            private readonly List<MetricObservation> _seen = new List<MetricObservation>();
            public ObserveResult Observe(MetricObservation o) { lock (_seen) _seen.Add(o); return default; }
            public List<MetricObservation> Snapshot() { lock (_seen) return _seen.ToList(); }
        }

        private sealed class Registry : ITelemetryMetricRegistry
        {
            public readonly Dictionary<string, MetricKind> Declared = new Dictionary<string, MetricKind>();
            public void Declare(string name, MetricKind kind, string unit, params string[] dimensionKeys) => Declared[name] = kind;
        }

        private static async Task<bool> WaitFor(Func<bool> cond, TimeSpan timeout)
        {
            var end = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < end) { if (cond()) return true; await Task.Delay(100); }
            return cond();
        }

        [Fact]
        public async Task Real_core_event_counters_reach_the_sink_through_the_dxp_preset()
        {
            var sink = new Sink();
            using var contributor = new ConfiguredCounterContributor(
                new CounterListenerOptions { Presets = new List<string> { CounterListenerPresets.Dxp }, EventCounterIntervalSec = 1 });
            Assert.Empty(contributor.Plan.Problems);
            contributor.Attach(sink);
            Assert.True(contributor.IsListening);

            var tracker = new EventCounterMetricTracker();   // the real Core publisher on the real EventSource
            var hitRate = CounterNames.CmsCache.HitRate;
            var expired = CounterNames.CmsCache.EvictionsExpired;
            var capacity = CounterNames.CmsCache.EvictionsCapacity;
            var notListed = CounterNames.CmsContent.ItemsLoaded;   // Core publishes it; the dxp preset does not list it

            // Core only records while a listener is enabled, so keep writing until the first polling interval lands.
            var ok = await WaitFor(() =>
            {
                tracker.TrackMetric(hitRate, 0.75);
                tracker.TrackMetric(expired, 2);
                tracker.TrackMetric(expired, 3);
                tracker.TrackMetric(capacity, 1);
                tracker.TrackMetric(notListed, 9);
                var s = sink.Snapshot();
                return s.Any(o => o.Name == hitRate) && s.Any(o => o.Name == expired) && s.Any(o => o.Name == capacity);
            }, TimeSpan.FromSeconds(15));
            Assert.True(ok, "no observations from the real Core EventSource within 15s; contributor faults=" + contributor.Faults + " ignored=" + contributor.Ignored);

            var seen = sink.Snapshot();
            Assert.All(seen, o => Assert.Equal(CounterNames.EventSourceName, o.Source));
            Assert.DoesNotContain(seen, o => o.Name == notListed);   // unlisted counters are dropped

            var hit = seen.First(o => o.Name == hitRate);
            Assert.Equal(MetricKind.Gauge, hit.Kind);
            Assert.Equal(0.75, hit.Value, 3);

            // FINDING (asserted so a change is noticed): Core's eviction counters are plain EventCounters, so they arrive
            // as "Mean" payloads and the listener reports them as Gauge observations - even though DeclareMetrics
            // declares them MetricKind.Counter (they are accumulated for the totals row instead).
            Assert.All(seen.Where(o => o.Name == expired || o.Name == capacity), o => Assert.Equal(MetricKind.Gauge, o.Kind));

            var reg = new Registry(); contributor.DeclareMetrics(reg);
            Assert.Equal(MetricKind.Counter, reg.Declared[expired]);
            Assert.Equal(MetricKind.Gauge, reg.Declared[hitRate]);
            Assert.Equal(MetricKind.Counter, reg.Declared[CounterNames.CmsCache.EvictionsTokenExpired]);

            // cache-eviction-totals supplemental row: cumulative since start, keys with '-' -> '_'.
            var envelope = new IncidentEnvelope("corr", DateTimeOffset.UtcNow, null, null, true, new List<TelemetryBucket>(),
                new IncidentEnvelopeDiagnostics(0, 0, 0, false, false));
            var row = Assert.Single(contributor.DrainSupplementalRows(envelope));
            Assert.Equal("cache-eviction-totals", row.RowKind);
            Assert.Equal(new[] { "cache_evictions_capacity", "cache_evictions_expired", "cache_evictions_replaced", "cache_evictions_token_expired" },
                row.Values.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            Assert.True(row.Values["cache_evictions_expired"] >= 5, "expired total " + row.Values["cache_evictions_expired"]);
            Assert.True(row.Values["cache_evictions_capacity"] >= 1);
            Assert.Equal(0, row.Values["cache_evictions_replaced"]);
        }
    }
}
#endif
