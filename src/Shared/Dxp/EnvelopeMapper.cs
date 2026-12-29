using System;
using System.Collections.Generic;
using System.Globalization;
using Reignite.Profiler.IncidentTelemetry;

namespace Reignite.Optimizely.Dxp.Telemetry.Internal
{
    /// <summary>Maps one incident envelope to rows: Pre buckets = AppMetrics baseline; Incident/Post buckets and the summary = versioned AppEvents.</summary>
    internal static class EnvelopeMapper
    {
        public const string IncidentEventName = "ReigniteDxpIncident.v1";
        public const string BucketEventName = "ReigniteDxpIncidentBucket.v1";
        public const string CanaryEventName = "ReigniteDxpPackageCanary.v1";
        public const string EvictionEventName = "ReigniteDxpCapacityEviction.v1";
        public const string MetricPrefix = "reignite.dxp.";

        private static string Iso(DateTimeOffset t) => t.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
        private static string Num(double d) => d.ToString("R", CultureInfo.InvariantCulture);

        public static List<TelemetryRow> Map(IncidentEnvelope e)
        {
            var rows = new List<TelemetryRow>(e.Buckets.Count + 1);
            var summary = new TelemetryRow { Kind = RowKind.Event, Name = IncidentEventName, Timestamp = e.TriggerTime };
            var p = summary.Properties;
            p["schemaVersion"] = e.SchemaVersion.ToString(CultureInfo.InvariantCulture);
            p["correlationId"] = e.CorrelationId;
            p["complete"] = e.Complete ? "true" : "false";
            p["triggerTime"] = Iso(e.TriggerTime);
            if (e.OnsetTime.HasValue) p["onsetTime"] = Iso(e.OnsetTime.Value);
            if (e.DetectionTime.HasValue) p["detectionTime"] = Iso(e.DetectionTime.Value);
            p["bucketCount"] = e.Buckets.Count.ToString(CultureInfo.InvariantCulture);
            p["missingIncidentBuckets"] = e.Diagnostics.MissingIncidentBuckets.ToString(CultureInfo.InvariantCulture);
            p["missingPostBuckets"] = e.Diagnostics.MissingPostBuckets.ToString(CultureInfo.InvariantCulture);
            p["lateDropped"] = e.Diagnostics.LateDropped.ToString(CultureInfo.InvariantCulture);
            p["highResolutionUnsupported"] = e.Diagnostics.HighResolutionUnsupported ? "true" : "false";
            p["truncated"] = e.Diagnostics.Truncated ? "true" : "false";
            rows.Add(summary);

            foreach (var b in e.Buckets)
            {
                var row = new TelemetryRow { Timestamp = b.End };
                var bp = row.Properties;
                bp["schemaVersion"] = b.SchemaVersion.ToString(CultureInfo.InvariantCulture);
                bp["correlationId"] = b.CorrelationId;
                bp["phase"] = b.Phase.ToString();
                bp["widthSeconds"] = Num(b.Width.TotalSeconds);
                bp["unit"] = b.Unit; bp["source"] = b.Source; bp["kind"] = b.Kind.ToString();
                bp["flags"] = b.Flags.ToString();
                bp["metric"] = b.Metric;
                bp["observationCount"] = b.ObservationCount.ToString(CultureInfo.InvariantCulture);
                foreach (var d in b.Dimensions) bp["dim." + d.Key] = d.Value;
                if (b.Phase == CapturePhase.Pre)
                {
                    row.Kind = RowKind.Metric; row.Name = MetricPrefix + b.Metric;
                    row.Count = Math.Max(1, b.ObservationCount);
                    if (b.Kind == MetricKind.Counter) { row.Sum = b.Delta; row.Min = b.Delta; row.Max = b.Delta; row.Count = 1; }
                    else { row.Sum = b.Sum; row.Min = b.Min; row.Max = b.Max; }
                }
                else
                {
                    row.Kind = RowKind.Event; row.Name = BucketEventName;
                    bp["delta"] = Num(b.Delta);
                    // gauge aggregate carried as properties so the event is self-contained
                    bp["windows"] = Num(b.Sum) + "/" + Num(b.Min) + "/" + Num(b.Max);
                }
                rows.Add(row);
            }
            return rows;
        }

        public static TelemetryRow Canary(string adapter, string version, string sdk, string canaryId, DateTimeOffset now)
        {
            var r = new TelemetryRow { Kind = RowKind.Event, Name = CanaryEventName, Timestamp = now };
            r.Properties["schemaVersion"] = "1"; r.Properties["adapter"] = adapter; r.Properties["adapterVersion"] = version;
            r.Properties["sdk"] = sdk; r.Properties["canaryId"] = canaryId;
#if NET472
            r.Properties["tfm"] = "net472";
#else
            r.Properties["tfm"] = "netcore";
#endif
            r.Properties["runtime"] = RuntimeFramework();
            return r;
        }

        private static string RuntimeFramework()
        {
            var d = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;
            return d.Replace(",", "").Trim();
        }

        /// <summary>Deterministic reason code from the queue's drop reason; never forwards the free-text reason.</summary>
        public static TelemetryRow Eviction(string lastDropReason, long evictedTotal, DateTimeOffset now)
        {
            string code = "unknown", scope = "";
            if (lastDropReason.StartsWith("queue full", StringComparison.Ordinal)) code = "queue-full";
            else if (lastDropReason.StartsWith("byte budget", StringComparison.Ordinal)) code = "byte-budget";
            else if (lastDropReason.StartsWith("send failed", StringComparison.Ordinal)) code = "send-failed";
            var m = System.Text.RegularExpressions.Regex.Match(lastDropReason, @"(?:\bfor |\()([A-Za-z0-9._:\-]{1,64})\)?$");
            if (m.Success) scope = m.Groups[1].Value;
            var r = new TelemetryRow { Kind = RowKind.Event, Name = EvictionEventName, Timestamp = now };
            r.Properties["schemaVersion"] = "1"; r.Properties["reason"] = code;
            if (scope.Length > 0) { r.Properties["scope"] = "incident"; r.Properties["correlationId"] = scope; }
            else r.Properties["scope"] = "adapter";
            r.Properties["evictedTotal"] = evictedTotal.ToString(CultureInfo.InvariantCulture);
            return r;
        }
    }
}
