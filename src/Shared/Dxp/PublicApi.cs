using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Reignite.Optimizely.Dxp.Telemetry.Internal;
using Reignite.Profiler.IncidentTelemetry;

// One shared source, compiled into each adapter. The namespace differs per package so the two are distinct
// install choices; they are also mutually exclusive at runtime (see ReigniteDxpTelemetry.Register).
#if DXP_APPINSIGHTS
namespace Reignite.Optimizely.Dxp.Telemetry.ApplicationInsights
#else
namespace Reignite.Optimizely.Dxp.Telemetry.OpenTelemetry
#endif
{
    /// <summary>Opt-in settings. Default OFF: nothing is created, registered or sent unless <see cref="Enabled"/> is true.</summary>
    public sealed class DxpTelemetryOptions
    {
        public bool Enabled { get; set; }
        /// <summary>The ingestion-only connection string the customer pasted from the Reignite Admin center Configuration tab. The ONLY destination; there is no fallback.</summary>
        public string? ConnectionString { get; set; }
        /// <summary>Opt-in: subscribe ONE EventListener to the System.Runtime counters and feed the capture. Off by default.</summary>
        public bool EnableRuntimeCounters { get; set; }
        public TimeSpan SendTimeout { get; set; } = TimeSpan.FromSeconds(10);
        public TimeSpan EvictionPollInterval { get; set; } = TimeSpan.FromSeconds(5);
        public string AdapterVersion { get; set; } = "0.1.0";
    }

    /// <summary>What the adapter itself emitted; the cap-tuning baseline.</summary>
    public sealed class DxpTelemetrySnapshot
    {
        public long RowsEmitted { get; internal set; }
        public long BytesEmitted { get; internal set; }
        public long MetricRows { get; internal set; }
        public long EventRows { get; internal set; }
        public long PrivacyViolations { get; internal set; }
        public long RowsDropped { get; internal set; }
        public long WriteFailures { get; internal set; }
        public long EvictionsReported { get; internal set; }
        public bool Enabled { get; internal set; }
    }

    public sealed partial class DxpTelemetryRegistration : IDisposable
    {
        private readonly IRowWriter? _writer;
        private readonly DxpTelemetryOptions _options;
        private readonly RowPrivacyGuard _guard = new RowPrivacyGuard();
        private readonly string _key;
        private readonly object _gate = new object();
        private readonly DxpTelemetrySink _sink;
        private long _rows, _bytes, _metric, _event, _dropped, _fail, _evictions, _lastDrop;
        private IncidentExportQueue? _queue;
        private Timer? _evictionTimer;
        private RuntimeCounterListener? _listener;
        private int _disposed;

        internal DxpTelemetryRegistration(DxpTelemetryOptions options, IRowWriter? writer, string key)
        {
            _options = options; _writer = writer; _key = key;
            _sink = new DxpTelemetrySink(this);
        }

        public bool Enabled => _writer != null;
        /// <summary>Plug into <c>IncidentExportQueue</c>. Always safe: a disabled registration returns a sink that does nothing.</summary>
        public ITelemetrySink Sink => _sink;

        public DxpTelemetrySnapshot Snapshot() => new DxpTelemetrySnapshot
        {
            Enabled = Enabled, RowsEmitted = Interlocked.Read(ref _rows), BytesEmitted = Interlocked.Read(ref _bytes),
            MetricRows = Interlocked.Read(ref _metric), EventRows = Interlocked.Read(ref _event),
            PrivacyViolations = Interlocked.Read(ref _guard.Violations), RowsDropped = Interlocked.Read(ref _dropped),
            WriteFailures = Interlocked.Read(ref _fail), EvictionsReported = Interlocked.Read(ref _evictions),
        };

        /// <summary>Emits the package-origin canary straight to the component (for dev cloud smoke). No-op when disabled.</summary>
        public async Task<bool> EmitCanaryAsync(CancellationToken cancellationToken = default)
        {
            if (_writer == null) return false;
            var row = EnvelopeMapper.Canary(AdapterName, _options.AdapterVersion, SdkName, Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow);
            return await WriteRowsAsync(new List<TelemetryRow> { row }, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Starts reporting capacity evictions from this queue (scoped event with a deterministic reason code). Optional runtime-counter feed is attached with <see cref="AttachCapture"/>.</summary>
        public void AttachQueue(IncidentExportQueue queue)
        {
            if (_writer == null || queue == null) return;
            lock (_gate)
            {
                _queue = queue; Interlocked.Exchange(ref _lastDrop, queue.Dropped);
                _evictionTimer?.Dispose();
                var i = _options.EvictionPollInterval;
                _evictionTimer = new Timer(_ => PollEvictions(), null, i, i);
            }
        }

        /// <summary>Opt-in only (<see cref="DxpTelemetryOptions.EnableRuntimeCounters"/>); at most ONE listener per registration; idempotent.</summary>
        public void AttachCapture(IncidentTelemetryCapture capture)
        {
            if (_writer == null || !_options.EnableRuntimeCounters || capture == null) return;
            lock (_gate) { if (_listener == null) _listener = new RuntimeCounterListener(capture); }
        }

        /// <summary>Reports any evictions since the last poll as one event. Never throws.</summary>
        public void PollEvictions() { _ = PollEvictionsAsync(); }

        /// <summary>Same as <see cref="PollEvictions"/> but awaitable: the event is written AND flushed before the task completes. Never throws.</summary>
        public async Task PollEvictionsAsync()
        {
            try
            {
                var q = _queue; if (q == null || _writer == null) return;
                var total = q.Dropped; var prev = Interlocked.Exchange(ref _lastDrop, total);
                if (total <= prev) return;
                var row = EnvelopeMapper.Eviction(q.LastDropReason ?? "", total, DateTimeOffset.UtcNow);
                if (await WriteRowsAsync(new List<TelemetryRow> { row }, CancellationToken.None).ConfigureAwait(false)) Interlocked.Increment(ref _evictions);
            }
            catch (Exception) { Interlocked.Increment(ref _fail); }
        }

        internal async Task<bool> WriteRowsAsync(List<TelemetryRow> rows, CancellationToken ct)
        {
            if (_writer == null) return false;
            try
            {
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    cts.CancelAfter(_options.SendTimeout);
                    // Off the caller's thread: SDK serialization/flush never runs on a request or capture thread.
                    await Task.Run(() => WriteRowsCore(rows), cts.Token).ConfigureAwait(false);
                    await _writer.FlushAsync(cts.Token).ConfigureAwait(false);
                }
                return true;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                Interlocked.Increment(ref _fail); // fail-open: destination unreachable / host exporter failing
                return false;
            }
        }

        private void WriteRowsCore(List<TelemetryRow> rows)
        {
            foreach (var row in rows)
            {
                if (!_guard.Sanitize(row)) { Interlocked.Increment(ref _dropped); continue; }
                try
                {
                    _writer!.Write(row);
                    Interlocked.Increment(ref _rows);
                    Interlocked.Add(ref _bytes, row.EstimateBytes());
                    if (row.Kind == RowKind.Metric) Interlocked.Increment(ref _metric); else Interlocked.Increment(ref _event);
                }
                catch (Exception) { Interlocked.Increment(ref _fail); }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (_gate) { _evictionTimer?.Dispose(); _listener?.Dispose(); }
            Registry.TryRemove(_key, out _);
            if (Registry.IsEmpty) AppDomain.CurrentDomain.SetData(ExclusiveSlot, null);
            try { _writer?.Dispose(); } catch (Exception) { Interlocked.Increment(ref _fail); }
        }

        // ---- registration ----
        private const string ExclusiveSlot = "Reignite.Optimizely.Dxp.Telemetry.Adapter";
        private static readonly ConcurrentDictionary<string, DxpTelemetryRegistration> Registry = new ConcurrentDictionary<string, DxpTelemetryRegistration>();
        private static readonly object RegGate = new object();
        private static readonly DxpTelemetryRegistration DisabledInstance = new DxpTelemetryRegistration(new DxpTelemetryOptions(), null, "");

        internal static DxpTelemetryRegistration RegisterCore(DxpTelemetryOptions options, Func<ConnectionStringInfo, IRowWriter> writerFactory, string adapterName)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (!options.Enabled) return DisabledInstance; // disabled safety: nothing created, no exclusivity claimed
            if (!ConnectionStringInfo.TryParse(options.ConnectionString, out var info, out var error))
                throw new ArgumentException("Reignite DXP telemetry is enabled but the connection string is invalid: " + error, nameof(options));
            lock (RegGate)
            {
                var owner = AppDomain.CurrentDomain.GetData(ExclusiveSlot) as string;
                if (owner != null && owner != adapterName)
                    throw new InvalidOperationException("Reignite DXP telemetry adapter '" + owner + "' is already registered; the Application Insights and OpenTelemetry adapters are mutually exclusive.");
                if (Registry.TryGetValue(info!.Fingerprint, out var existing)) return existing; // idempotent
                if (!Registry.IsEmpty) throw new InvalidOperationException("A Reignite DXP telemetry destination is already registered; only one destination is supported.");
                var reg = new DxpTelemetryRegistration(options, writerFactory(info), info.Fingerprint);
                Registry[info.Fingerprint] = reg;
                AppDomain.CurrentDomain.SetData(ExclusiveSlot, adapterName);
                return reg;
            }
        }
    }

    internal sealed class DxpTelemetrySink : ITelemetrySink
    {
        private readonly DxpTelemetryRegistration _reg;
        public DxpTelemetrySink(DxpTelemetryRegistration reg) { _reg = reg; }

        public async Task SendAsync(IncidentEnvelope envelope, CancellationToken cancellationToken)
        {
            if (!_reg.Enabled) return;
            List<TelemetryRow> rows;
            try { rows = EnvelopeMapper.Map(envelope); }
            catch (Exception) { return; }
            await _reg.WriteRowsAsync(rows, cancellationToken).ConfigureAwait(false);
        }
    }
}
