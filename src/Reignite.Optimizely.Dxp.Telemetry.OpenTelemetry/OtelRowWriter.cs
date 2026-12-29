using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Threading;
using System.Threading.Tasks;
using Azure.Monitor.OpenTelemetry.Exporter;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Linq;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using Reignite.Optimizely.Dxp.Telemetry.Internal;

namespace Reignite.Optimizely.Dxp.Telemetry.OpenTelemetry
{
    /// <summary>
    /// Writes rows through PRIVATE providers (own Meter + MeterProvider, own LoggerFactory) whose exporters are bound to
    /// the supplied connection string. Nothing is registered on the host's service collection or any global.
    /// Baseline metrics are exposed as observable gauges holding the latest aggregate per series (OTel cannot back-date a
    /// sample); events are log records carrying <c>microsoft.custom_event.name</c>, which the exporter maps to AppEvents.
    /// </summary>
    internal sealed class OtelRowWriter : IRowWriter
    {
        public const string MeterName = "Reignite.Optimizely.Dxp.Telemetry";
        private readonly Meter _meter;
        private readonly MeterProvider _meters;
        private readonly ServiceProvider _services;
        private readonly LoggerProvider _logProvider;
        private readonly ILogger _logger;
        private readonly ConcurrentDictionary<string, KeyValuePair<double, KeyValuePair<string, object?>[]>> _latest
            = new ConcurrentDictionary<string, KeyValuePair<double, KeyValuePair<string, object?>[]>>();

        public OtelRowWriter(string connectionString, Action<MeterProviderBuilder>? meterTestSeam, Action<OpenTelemetryLoggerOptions>? logTestSeam)
        {
            _meter = new Meter(MeterName);
            _meter.CreateObservableGauge("reignite.dxp.baseline", Observe, "1", "Latest Reignite baseline aggregate per series");
            var mb = Sdk.CreateMeterProviderBuilder().AddMeter(MeterName);
            if (meterTestSeam != null) meterTestSeam(mb);
            else mb.AddAzureMonitorMetricExporter(o => o.ConnectionString = connectionString);
            _meters = mb.Build();
            _services = new ServiceCollection().AddLogging(b => b.AddOpenTelemetry(o =>
            {
                o.IncludeScopes = false; o.IncludeFormattedMessage = false;
                if (logTestSeam != null) logTestSeam(o);
                else o.AddAzureMonitorLogExporter(x => x.ConnectionString = connectionString);
            })).BuildServiceProvider();
            _logProvider = _services.GetRequiredService<LoggerProvider>();
            _logger = _services.GetRequiredService<ILoggerFactory>().CreateLogger("Reignite.Dxp");
        }

        private IEnumerable<Measurement<double>> Observe()
        {
            foreach (var kv in _latest) yield return new Measurement<double>(kv.Value.Key, kv.Value.Value);
        }

        public void Write(TelemetryRow row)
        {
            if (row.Kind == RowKind.Metric)
            {
                var tags = new List<KeyValuePair<string, object?>> { new KeyValuePair<string, object?>("row.name", row.Name) };
                foreach (var p in row.Properties) tags.Add(new KeyValuePair<string, object?>(p.Key, p.Value));
                tags.Add(new KeyValuePair<string, object?>("aggregate", "mean"));
                var series = row.Name + "|" + (row.Properties.TryGetValue("source", out var s) ? s : "");
                foreach (var p in row.Properties) if (p.Key.StartsWith("dim.", StringComparison.Ordinal)) series += "|" + p.Key + "=" + p.Value;
                _latest[series] = new KeyValuePair<double, KeyValuePair<string, object?>[]>(row.Count > 0 ? row.Sum / row.Count : row.Sum, tags.ToArray());
                return;
            }
            var state = new List<KeyValuePair<string, object?>> { new KeyValuePair<string, object?>("microsoft.custom_event.name", row.Name) };
            foreach (var p in row.Properties) state.Add(new KeyValuePair<string, object?>(p.Key, p.Value));
            _logger.Log(LogLevel.Information, default, state, null, (st, ex) => row.Name);
        }

        public Task FlushAsync(CancellationToken cancellationToken)
        {
            return Task.Run(() =>
            {
                _meters.ForceFlush(5000);
                _logProvider.ForceFlush(5000);
            }, cancellationToken);
        }

        public void Dispose() { _meters.Dispose(); _services.Dispose(); _meter.Dispose(); }
    }

    public sealed partial class DxpTelemetryRegistration
    {
        internal const string AdapterName = "OpenTelemetry";
        internal const string SdkName = "OpenTelemetry + Azure.Monitor.OpenTelemetry.Exporter";
    }

    public static class ReigniteDxpTelemetry
    {
        /// <summary>Registers the adapter. Idempotent per connection string; disabled options create nothing; throws if the Application Insights adapter is already registered.</summary>
        public static DxpTelemetryRegistration Register(DxpTelemetryOptions options) => Register(options, null, null);

        internal static DxpTelemetryRegistration Register(DxpTelemetryOptions options, Action<MeterProviderBuilder>? meterSeam, Action<OpenTelemetryLoggerOptions>? logSeam)
            => DxpTelemetryRegistration.RegisterCore(options, info => new OtelRowWriter(options.ConnectionString!, meterSeam, logSeam), DxpTelemetryRegistration.AdapterName);
    }
}
