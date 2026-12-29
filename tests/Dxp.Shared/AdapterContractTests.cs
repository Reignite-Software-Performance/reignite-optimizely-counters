using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Reignite.Profiler.IncidentTelemetry;
using Xunit;
#if DXP_APPINSIGHTS
using Reignite.Optimizely.Dxp.Telemetry.ApplicationInsights;
#else
using Reignite.Optimizely.Dxp.Telemetry.OpenTelemetry;
#endif

namespace Reignite.Optimizely.Dxp.Telemetry.Tests
{
    /// <summary>One exported row as the SDK actually received it.</summary>
    public sealed class Captured
    {
        public bool IsMetric; public string Name = ""; public double Sum; public string InstrumentationKey = "";
        public Dictionary<string, string> Props = new Dictionary<string, string>();
        public string PropText() => Name + " " + string.Join(";", Props.Select(p => p.Key + "=" + p.Value));
        public override string ToString() => (IsMetric ? "M " : "E ") + Name + " " + string.Join(";", Props.Select(p => p.Key + "=" + p.Value)) + " ikey=" + InstrumentationKey;
    }

    /// <summary>Per-SDK seam: creates the REAL adapter against an in-memory exporter/channel.</summary>
    public interface IHost : IDisposable
    {
        DxpTelemetryRegistration Reg { get; }
        List<Captured> Collect();
        /// <summary>Makes the host SDK exporter fail every send.</summary>
        void FailExporter();
    }

    public sealed class FakeClock : ITelemetryClock
    {
        public DateTimeOffset UtcNow { get; set; } = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
        public void Advance(TimeSpan by) => UtcNow += by;
    }

    public sealed class FuncSink : ITelemetrySink
    {
        private readonly Func<IncidentEnvelope, Task> _f;
        public FuncSink(Func<IncidentEnvelope, Task> f) { _f = f; }
        public Task SendAsync(IncidentEnvelope e, CancellationToken ct) => _f(e);
    }

    [Collection("dxp-registry")]
    public partial class AdapterContractTests
    {
        public const string Ikey = "11111111-2222-3333-4444-555555555555";
        public static string ConnStr(string key = Ikey) => "InstrumentationKey=" + key + ";IngestionEndpoint=https://example-region.in.applicationinsights.azure.com/";
        public const string SqlCanary = "SELECT password FROM dbo.Users WHERE id=42";
        public const string SecretCanary = "Password=hunter2-CANARY";

        private static DxpTelemetryOptions On(string? cs = null) => new DxpTelemetryOptions { Enabled = true, ConnectionString = cs ?? ConnStr(), EvictionPollInterval = TimeSpan.FromHours(1) };

        private static IncidentCaptureOptions CapOpts()
        {
            var o = new IncidentCaptureOptions
            {
                Enabled = true, PreDuration = TimeSpan.FromSeconds(20), PostDuration = TimeSpan.FromSeconds(20),
                IncidentDuration = TimeSpan.FromSeconds(10), Cooldown = TimeSpan.FromSeconds(30), RetryDelay = TimeSpan.Zero,
            };
            o.AllowedMetrics.Add("cpu"); o.AllowedDimensionKeys.Add("route");
            return o;
        }

        [Fact]
        public async Task Disabled_creates_nothing_and_sends_nothing()
        {
            var reg = ReigniteDxpTelemetry.Register(new DxpTelemetryOptions { Enabled = false, ConnectionString = ConnStr() });
            Assert.False(reg.Enabled);
            Assert.False(await reg.EmitCanaryAsync());
            var env = new IncidentEnvelope("c1", DateTimeOffset.UtcNow, null, null, true, new TelemetryBucket[0], new IncidentEnvelopeDiagnostics(0, 0, 0, false, false));
            await reg.Sink.SendAsync(env, CancellationToken.None);
            Assert.Equal(0, reg.Snapshot().RowsEmitted);
            // disabled claims no exclusivity and no destination
            using (var h = NewHost()) Assert.True(h.Reg.Enabled);
        }

        [Fact]
        public void Invalid_connection_string_is_refused_without_echoing_it()
        {
            var ex = Assert.Throws<ArgumentException>(() => ReigniteDxpTelemetry.Register(new DxpTelemetryOptions { Enabled = true, ConnectionString = "InstrumentationKey=not-a-guid;Secret=" + SecretCanary }));
            Assert.DoesNotContain("hunter2", ex.Message);
            Assert.DoesNotContain("not-a-guid", ex.Message);
            Assert.Throws<ArgumentException>(() => ReigniteDxpTelemetry.Register(new DxpTelemetryOptions { Enabled = true, ConnectionString = "InstrumentationKey=" + Ikey + ";IngestionEndpoint=http://insecure" }));
        }

        [Fact]
        public void Registration_is_idempotent_single_destination_and_mutually_exclusive()
        {
            using (var h = NewHost())
            {
                var again = ReigniteDxpTelemetry.Register(On());
                Assert.Same(h.Reg, again);
                Assert.Throws<InvalidOperationException>(() => ReigniteDxpTelemetry.Register(On(ConnStr("99999999-2222-3333-4444-555555555555"))));
            }
            // the OTHER adapter owns the process -> this one refuses
            AppDomain.CurrentDomain.SetData("Reignite.Optimizely.Dxp.Telemetry.Adapter", "SomeOtherAdapter");
            try { Assert.Throws<InvalidOperationException>(() => ReigniteDxpTelemetry.Register(On())); }
            finally { AppDomain.CurrentDomain.SetData("Reignite.Optimizely.Dxp.Telemetry.Adapter", null); }
        }

        [Fact]
        public async Task Real_capture_5_1_5_windows_reach_the_component_with_baseline_metrics_and_versioned_events()
        {
            using (var h = NewHost())
            {
                var clock = new FakeClock(); var o = CapOpts();
                var queue = new IncidentExportQueue(o, h.Reg.Sink);
                var cap = new IncidentTelemetryCapture(o, clock, queue, null);
                var dims = new Dictionary<string, string> { ["route"] = "home" };
                for (var i = 0; i < 20; i++) { cap.Observe(new MetricObservation("cpu", MetricKind.Gauge, 10 + i, clock.UtcNow, "percent", "runtime", dims)); clock.Advance(TimeSpan.FromSeconds(1)); }
                Assert.Equal(TriggerResult.Started, cap.Trigger(new IncidentSignal("inc-1", clock.UtcNow)));
                for (var i = 0; i < 30; i++) { cap.Observe(new MetricObservation("cpu", MetricKind.Gauge, 90, clock.UtcNow, "percent", "runtime", dims)); clock.Advance(TimeSpan.FromSeconds(1)); cap.Advance(); }
                cap.Advance();
                await queue.DrainAsync(CancellationToken.None);

                var rows = h.Collect();
                var metrics = rows.Where(r => r.IsMetric).ToList();
                var events = rows.Where(r => !r.IsMetric).ToList();
                Assert.NotEmpty(metrics);
                Assert.All(metrics, m => { Assert.Equal("reignite.dxp.cpu", m.Name); Assert.Equal("Pre", m.Props["phase"]); Assert.Equal("5", m.Props["widthSeconds"]); Assert.Equal("home", m.Props["dim.route"]); });
                Assert.Single(events, e => e.Name == "ReigniteDxpIncident.v1");
                var buckets = events.Where(e => e.Name == "ReigniteDxpIncidentBucket.v1").ToList();
                Assert.Contains(buckets, b => b.Props["phase"] == "Incident" && b.Props["widthSeconds"] == "1");
                Assert.Contains(buckets, b => b.Props["phase"] == "Post" && b.Props["widthSeconds"] == "5");
                Assert.All(events, e => Assert.Equal("1", e.Props["schemaVersion"]));
                Assert.All(events.Where(e => e.Name != "ReigniteDxpIncident.v1"), e => Assert.Equal("inc-1", e.Props["correlationId"]));
                var snap = h.Reg.Snapshot();
                Assert.Equal(events.Count, snap.EventRows);
                Assert.True(snap.MetricRows > 0);
                Assert.True(snap.BytesEmitted > 0);
            }
        }

        [Fact]
        public async Task Exported_envelopes_contain_no_secret_or_raw_sql_canaries()
        {
            using (var h = NewHost())
            {
                var t = DateTimeOffset.UtcNow;
                var dims = new Dictionary<string, string> { ["route"] = "home", ["query"] = SqlCanary, ["x"] = SecretCanary, ["y"] = "InstrumentationKey=" + Ikey, ["dim"] = "ok" };
                var b = new TelemetryBucket("inc-9", CapturePhase.Incident, t, t.AddSeconds(1), TimeSpan.FromSeconds(1), "cpu", MetricKind.Gauge, "percent", "runtime", dims, 1, 1, 1, 1, 0, BucketFlags.None);
                var evil = new TelemetryBucket("inc-9", CapturePhase.Pre, t, t.AddSeconds(5), TimeSpan.FromSeconds(5), "cpu", MetricKind.Gauge, "percent", SqlCanary, new Dictionary<string, string> { ["dim.route"] = "ok", ["route"] = "AbCdEfGhIjKlMnOpQrStUvWxYz0123456789AbCdEf" }, 1, 1, 1, 1, 0, BucketFlags.None);
                var env = new IncidentEnvelope("inc-9", t, null, null, true, new[] { b, evil }, new IncidentEnvelopeDiagnostics(0, 0, 0, false, false));
                await h.Reg.Sink.SendAsync(env, CancellationToken.None);
                await h.Reg.EmitCanaryAsync();
                var all = string.Join("\n", h.Collect().Select(c => c.PropText()));
                foreach (var bad in new[] { "SELECT", "hunter2", "Password", "dbo.Users", "AbCdEfGhIj", "InstrumentationKey" }) Assert.DoesNotContain(bad, all);
                Assert.Contains("home", all);
                Assert.True(h.Reg.Snapshot().PrivacyViolations > 0);
            }
        }

        [Fact]
        public async Task Package_origin_canary_goes_straight_to_the_supplied_component()
        {
            using (var h = NewHost())
            {
                Assert.True(await h.Reg.EmitCanaryAsync());
                var c = h.Collect().Single(r => r.Name == "ReigniteDxpPackageCanary.v1");
                Assert.Equal(AdapterName, c.Props["adapter"]);
                Assert.False(string.IsNullOrEmpty(c.Props["canaryId"]));
                Assert.False(string.IsNullOrEmpty(c.Props["runtime"]));
                AssertDestination(c);
            }
        }

        [Fact]
        public async Task Capacity_eviction_is_reported_with_a_deterministic_scoped_reason_from_the_real_queue()
        {
            using (var h = NewHost())
            {
                var o = CapOpts(); o.MaxQueuedEnvelopes = 1;
                var queue = new IncidentExportQueue(o, h.Reg.Sink);
                h.Reg.AttachQueue(queue);
                var t = DateTimeOffset.UtcNow;
                IncidentEnvelope E(string id) => new IncidentEnvelope(id, t, null, null, true, new TelemetryBucket[0], new IncidentEnvelopeDiagnostics(0, 0, 0, false, false));
                Assert.True(queue.TryEnqueue(E("inc-a")));
                Assert.False(queue.TryEnqueue(E("inc-b")));
                await h.Reg.PollEvictionsAsync();
                await h.Reg.PollEvictionsAsync(); // nothing new -> no second event
                var ev = h.Collect().Where(r => r.Name == "ReigniteDxpCapacityEviction.v1").ToList();
                Assert.Single(ev);
                Assert.Equal("queue-full", ev[0].Props["reason"]); Assert.Equal("incident", ev[0].Props["scope"]); Assert.Equal("inc-b", ev[0].Props["correlationId"]);

                // a failing downstream (message carries a secret canary) is reported as send-failed WITHOUT its message
                var o2 = CapOpts(); o2.MaxSendAttempts = 1;
                var q2 = new IncidentExportQueue(o2, new FuncSink(_ => throw new InvalidOperationException(SecretCanary)));
                h.Reg.AttachQueue(q2);
                q2.TryEnqueue(E("inc-c")); await q2.DrainAsync(CancellationToken.None);
                await h.Reg.PollEvictionsAsync();
                var ev2 = h.Collect().Where(r => r.Name == "ReigniteDxpCapacityEviction.v1").ToList();
                Assert.Equal(2, ev2.Count);
                Assert.Equal("send-failed", ev2[1].Props["reason"]); Assert.Equal("inc-c", ev2[1].Props["correlationId"]);
                Assert.DoesNotContain("hunter2", string.Join("\n", h.Collect().Select(c => c.PropText())));
                Assert.Equal(2, h.Reg.Snapshot().EvictionsReported);
            }
        }

        [Fact]
        public async Task Host_exporter_failure_under_load_fails_open_and_never_throws()
        {
            using (var h = NewHost())
            {
                h.FailExporter();
                var t = DateTimeOffset.UtcNow;
                var b = new TelemetryBucket("inc-l", CapturePhase.Incident, t, t.AddSeconds(1), TimeSpan.FromSeconds(1), "cpu", MetricKind.Gauge, "percent", "runtime", new Dictionary<string, string>(), 1, 1, 1, 1, 0, BucketFlags.None);
                var env = new IncidentEnvelope("inc-l", t, null, null, true, new[] { b }, new IncidentEnvelopeDiagnostics(0, 0, 0, false, false));
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => h.Reg.Sink.SendAsync(env, CancellationToken.None)));
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30));
            }
        }

        [Fact]
        public async Task Runtime_counters_are_opt_in_single_source()
        {
            var o = CapOpts(); o.AllowedMetrics.Add("runtime.cpu-usage"); o.AllowedMetrics.Add("runtime.working-set");
            var queue = new IncidentExportQueue(o, new FuncSink(_ => Task.CompletedTask));
            var cap = new IncidentTelemetryCapture(o, SystemTelemetryClock.Instance, queue, null);
            using (var h = NewHost()) // EnableRuntimeCounters defaults to false
            {
                h.Reg.AttachCapture(cap);
                await Task.Delay(2500);
                Assert.Equal(0, cap.Diagnostics.ObservationsAccepted);
            }
            using (var h = NewHost(on => on.EnableRuntimeCounters = true))
            {
                h.Reg.AttachCapture(cap); h.Reg.AttachCapture(cap); // idempotent: still one listener
                for (var i = 0; i < 50 && cap.Diagnostics.ObservationsAccepted == 0; i++) await Task.Delay(200);
#if NETFRAMEWORK
                Assert.Equal(0, cap.Diagnostics.ObservationsAccepted); // .NET Framework has no System.Runtime EventSource: documented unsupported
#else
                Assert.True(cap.Diagnostics.ObservationsAccepted > 0, "runtime counter feed produced no observations");
#endif
            }
        }
    }
}
