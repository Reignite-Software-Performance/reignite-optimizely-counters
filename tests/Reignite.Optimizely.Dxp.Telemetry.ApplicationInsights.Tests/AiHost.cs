using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.DataContracts;
using Reignite.Optimizely.Dxp.Telemetry.ApplicationInsights;
using Xunit;

namespace Reignite.Optimizely.Dxp.Telemetry.Tests
{
    public sealed class CapturingChannel : ITelemetryChannel
    {
        private readonly List<ITelemetry> _items = new List<ITelemetry>();
        public volatile bool Fail;
        public bool? DeveloperMode { get; set; }
        public string? EndpointAddress { get; set; }
        public void Send(ITelemetry item)
        {
            if (Fail) throw new InvalidOperationException("simulated exporter failure");
            lock (_items) _items.Add(item);
        }
        public void Flush() { }
        public void Dispose() { }
        public List<ITelemetry> Items() { lock (_items) return _items.ToList(); }
    }

    public sealed class AiHost : IHost
    {
        private readonly CapturingChannel _ch = new CapturingChannel();
        public DxpTelemetryRegistration Reg { get; }
        public AiHost(DxpTelemetryOptions o) { Reg = ReigniteDxpTelemetry.Register(o, _ch); }
        public void FailExporter() => _ch.Fail = true;
        public List<Captured> Collect() => _ch.Items().Select(i =>
        {
            var c = new Captured { InstrumentationKey = i.Context.InstrumentationKey ?? "" };
            if (i is MetricTelemetry m) { c.IsMetric = true; c.Name = m.Name; c.Sum = m.Sum; }
            else if (i is EventTelemetry e) c.Name = e.Name;
            foreach (var kv in ((ISupportProperties)i).Properties) c.Props[kv.Key] = kv.Value;
            return c;
        }).ToList();
        public void Dispose() => Reg.Dispose();
    }

    public partial class AdapterContractTests
    {
        private const string AdapterName = "ApplicationInsights";
        private static IHost NewHost(Action<DxpTelemetryOptions>? tweak = null) { var o = On(); tweak?.Invoke(o); return new AiHost(o); }
        private static void AssertDestination(Captured c) => Assert.Equal(Ikey, c.InstrumentationKey); // private client is bound to the supplied key, not the host default
    }
}
