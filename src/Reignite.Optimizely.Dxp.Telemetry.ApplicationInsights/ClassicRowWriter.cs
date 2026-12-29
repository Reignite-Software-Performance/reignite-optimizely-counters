using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.ApplicationInsights.Extensibility;
using Reignite.Optimizely.Dxp.Telemetry.Internal;

namespace Reignite.Optimizely.Dxp.Telemetry.ApplicationInsights
{
    /// <summary>Writes rows through a PRIVATE TelemetryConfiguration/TelemetryClient bound to the supplied connection string. Never TelemetryConfiguration.Active / the host's DI client.</summary>
    internal sealed class ClassicRowWriter : IRowWriter
    {
        private readonly TelemetryConfiguration _config;
        private readonly TelemetryClient _client;

        public ClassicRowWriter(string connectionString, ITelemetryChannel? channelOverride)
        {
            _config = new TelemetryConfiguration { ConnectionString = connectionString };
            _config.TelemetryChannel = channelOverride ?? new InMemoryChannel();
            _client = new TelemetryClient(_config);
        }

        public void Write(TelemetryRow row)
        {
            ITelemetry t;
            if (row.Kind == RowKind.Metric)
                t = new MetricTelemetry(row.Name, row.Count, row.Sum, row.Min, row.Max, 0.0);
            else
                t = new EventTelemetry(row.Name);
            t.Timestamp = row.Timestamp;
            var props = ((ISupportProperties)t).Properties;
            foreach (var kv in row.Properties) props[kv.Key] = kv.Value;
            // Track via the private client's own pipeline (initializers are empty by construction).
            if (t is MetricTelemetry m) _client.TrackMetric(m); else _client.TrackEvent((EventTelemetry)t);
        }

        public Task FlushAsync(CancellationToken cancellationToken) => _client.FlushAsync(cancellationToken);

        public void Dispose() { _config.Dispose(); }
    }

    public sealed partial class DxpTelemetryRegistration
    {
        internal const string AdapterName = "ApplicationInsights";
        internal const string SdkName = "Microsoft.ApplicationInsights 2.x";
    }

    public static class ReigniteDxpTelemetry
    {
        /// <summary>Registers the adapter. Idempotent per connection string; disabled options create nothing; throws if the OpenTelemetry adapter is already registered.</summary>
        public static DxpTelemetryRegistration Register(DxpTelemetryOptions options)
            => Register(options, null);

        internal static DxpTelemetryRegistration Register(DxpTelemetryOptions options, ITelemetryChannel? channelOverride)
            => DxpTelemetryRegistration.RegisterCore(options, info => new ClassicRowWriter(options.ConnectionString!, channelOverride), DxpTelemetryRegistration.AdapterName);
    }
}
