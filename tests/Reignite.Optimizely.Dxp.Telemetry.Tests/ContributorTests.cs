using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Reignite.Optimizely.Counters.Core.Telemetry;
using Reignite.Profiler.IncidentTelemetry;
using Xunit;

namespace Reignite.Optimizely.Dxp.Telemetry.Tests
{
    public class ContributorTests
    {
        private sealed class Sink : ITelemetryObservationSink
        {
            public readonly List<MetricObservation> Seen = new List<MetricObservation>();
            public bool Throw;
            public ObserveResult Observe(MetricObservation o) { if (Throw) throw new InvalidOperationException("x"); Seen.Add(o); return default; }
        }

        private sealed class Registry : ITelemetryMetricRegistry
        {
            public readonly Dictionary<string, MetricKind> Declared = new Dictionary<string, MetricKind>();
            public void Declare(string name, MetricKind kind, string unit, params string[] dimensionKeys) => Declared[name] = kind;
        }

        private static (DxpTelemetryContributor c, Sink s) Attached()
        {
            var c = new DxpTelemetryContributor(); var s = new Sink(); c.Attach(s); return (c, s);
        }

        [Fact]
        public void Declares_cache_eviction_counters_as_counters_and_uses_published_names()
        {
            var r = new Registry(); new DxpTelemetryContributor().DeclareMetrics(r);
            foreach (var n in new[] { "cache-evictions-expired", "cache-evictions-capacity", "cache-evictions-replaced", "cache-evictions-token-expired" })
                Assert.Equal(MetricKind.Counter, r.Declared[n]);
            Assert.Equal(MetricKind.Gauge, r.Declared["cache-hit-rate"]);
        }

        [Fact]
        public void Declared_names_follow_the_counter_naming_convention_and_the_profiler_safe_charset()
        {
            var r = new Registry(); new DxpTelemetryContributor(new DxpTelemetryOptions { EnableRuntimeCounters = true }).DeclareMetrics(r);
            var safe = new Regex("^[A-Za-z][A-Za-z0-9._-]{0,63}$"); var kebab = new Regex("^[a-z][a-z0-9]*(-[a-z0-9]+)*$");
            Assert.All(r.Declared.Keys, n => { Assert.Matches(safe, n); Assert.Matches(kebab, n); Assert.DoesNotContain("reignite", n); Assert.DoesNotContain("dxp", n); });
            Assert.Equal("dxp", new DxpTelemetryContributor().Name);
        }

        [Fact]
        public void Declared_names_are_all_names_the_library_actually_publishes()
        {
            var published = new HashSet<string>(EventCounterRegistry.GetAllCounterNames());
            var r = new Registry(); new DxpTelemetryContributor().DeclareMetrics(r);
            Assert.All(r.Declared.Keys, n => Assert.Contains(n, published));
        }

        [Fact]
        public void Tap_forwards_a_declared_counter_with_the_library_source_and_no_dimensions()
        {
            var (c, s) = Attached();
            c.TrackMetric("cache-evictions-capacity", 1, "Key", "secret-content-id");
            var o = Assert.Single(s.Seen);
            Assert.Equal("cache-evictions-capacity", o.Name); Assert.Equal(MetricKind.Counter, o.Kind);
            Assert.Equal(CounterNames.EventSourceName, o.Source); Assert.Equal(1, o.Value);
            Assert.True(o.Dimensions == null || o.Dimensions.Count == 0);
        }

        [Fact]
        public void Tap_drops_undeclared_counters_and_everything_before_attach()
        {
            var c = new DxpTelemetryContributor(); c.TrackMetric("cache-evictions-capacity", 1); // not attached: no throw
            var s = new Sink(); c.Attach(s);
            c.TrackMetric("content-load-ms", 5); c.TrackMetric("anything-else", 5);
            Assert.Empty(s.Seen);
        }

        [Fact]
        public void A_throwing_capture_is_counted_never_thrown_onto_the_recording_thread()
        {
            var (c, s) = Attached(); s.Throw = true;
            c.TrackMetric("cache-evictions-expired", 1);
            Assert.Equal(1, c.Faults);
        }

        [Fact]
        public void Supplemental_row_carries_cumulative_eviction_totals_even_before_attach()
        {
            var c = new DxpTelemetryContributor();
            c.TrackMetric("cache-evictions-capacity", 2); c.TrackMetric("cache-evictions-capacity", 3); c.TrackMetric("cache-evictions-expired", 1);
            var row = Assert.Single(c.DrainSupplementalRows(null!));
            Assert.Equal("cache-eviction-totals", row.RowKind);
            Assert.Equal(5, row.Values["cache_evictions_capacity"]); Assert.Equal(1, row.Values["cache_evictions_expired"]);
            Assert.Equal(0, row.Values["cache_evictions_replaced"]);
        }

        private sealed class Services : List<ServiceDescriptor>, IServiceCollection { }

        private sealed class Provider : IServiceProvider
        {
            private readonly object _o; public Provider(object o) { _o = o; }
            public object? GetService(Type t) => t == typeof(DxpTelemetryContributor) ? _o : null;
        }

        [Fact]
        public void Registration_is_idempotent_and_exposes_one_instance_as_contributor_and_tap()
        {
            var sc = new Services(); sc.AddReigniteDxpTelemetry(); sc.AddReigniteDxpTelemetry();
            var impl = Assert.Single(sc, d => d.ServiceType == typeof(DxpTelemetryContributor));
            var contributor = Assert.Single(sc, d => d.ServiceType == typeof(ITelemetryContributor));
            var tap = Assert.Single(sc, d => d.ServiceType == typeof(IMetricTap));
            var instance = impl.ImplementationInstance!;
            Assert.Same(instance, contributor.ImplementationFactory!(new Provider(instance)));
            Assert.Same(instance, tap.ImplementationFactory!(new Provider(instance)));
        }

        [Fact]
        public void Tap_rides_in_the_composite_so_a_published_counter_reaches_the_capture()
        {
            var (c, s) = Attached();
            var composite = new CompositeMetricTracker(new[] { (IMetricTracker)c });
            composite.TrackMetric("cache-evictions-replaced", 1);
            Assert.Single(s.Seen);
        }

        [Fact]
        public void Package_has_no_sink_sdk_dependency()
        {
            var names = typeof(DxpTelemetryContributor).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? "").ToList();
            Assert.DoesNotContain(names, n => n.StartsWith("Microsoft.ApplicationInsights", StringComparison.Ordinal) || n.StartsWith("OpenTelemetry", StringComparison.Ordinal) || n.StartsWith("Azure.Monitor", StringComparison.Ordinal));
        }

#if NET6_0_OR_GREATER
        [Fact]
        public void Runtime_counter_payload_maps_to_a_system_runtime_observation_and_ignores_others()
        {
            var o = RuntimeCounterListener.Map(new Dictionary<string, object> { ["Name"] = "threadpool-queue-length", ["Mean"] = 7.0, ["DisplayUnits"] = "" });
            Assert.NotNull(o); Assert.Equal("threadpool-queue-length", o!.Name); Assert.Equal("System.Runtime", o.Source); Assert.Equal(7, o.Value);
            Assert.Null(RuntimeCounterListener.Map(new Dictionary<string, object> { ["Name"] = "not-declared", ["Mean"] = 1.0 }));
        }

        [Fact]
        public void Runtime_counters_are_off_by_default()
        {
            var r = new Registry(); new DxpTelemetryContributor().DeclareMetrics(r);
            Assert.DoesNotContain("cpu-usage", r.Declared.Keys);
        }
#endif
    }
}
