using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Reignite.Optimizely.Dxp.Telemetry.Internal
{
    /// <summary>Parses and validates the pasted ingestion connection string. Never echoes any part of it.</summary>
    internal sealed class ConnectionStringInfo
    {
        private ConnectionStringInfo() { }
        /// <summary>Short one-way fingerprint for idempotent registration and diagnostics; not reversible.</summary>
        public string Fingerprint { get; private set; } = "";

        public static bool TryParse(string? value, out ConnectionStringInfo? info, out string error)
        {
            info = null; error = "";
            if (string.IsNullOrWhiteSpace(value)) { error = "connection string is empty"; return false; }
            var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var seg in value!.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var i = seg.IndexOf('=');
                if (i <= 0) { error = "connection string is malformed (expected Key=Value;...)"; return false; }
                parts[seg.Substring(0, i).Trim()] = seg.Substring(i + 1).Trim();
            }
            if (!parts.TryGetValue("InstrumentationKey", out var ikey) || !Guid.TryParse(ikey, out _))
            { error = "connection string has no valid InstrumentationKey"; return false; }
            if (parts.TryGetValue("IngestionEndpoint", out var ep)
                && !(Uri.TryCreate(ep, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps))
            { error = "IngestionEndpoint must be an absolute https URL"; return false; }
            using (var sha = SHA256.Create())
            {
                var h = sha.ComputeHash(Encoding.UTF8.GetBytes(value));
                var sb = new StringBuilder();
                for (var i = 0; i < 6; i++) sb.Append(h[i].ToString("x2"));
                info = new ConnectionStringInfo { Fingerprint = sb.ToString() };
            }
            return true;
        }
    }

    /// <summary>
    /// Privacy contract enforced INSIDE the adapter (there is no server-side gate): fixed property-key allowlist plus
    /// <c>dim.*</c> dimensions, safe-value charset, and SQL / secret pattern rejection. Violations are dropped and counted.
    /// </summary>
    internal sealed class RowPrivacyGuard
    {
        private static readonly HashSet<string> FixedKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "schemaVersion","correlationId","phase","widthSeconds","unit","source","kind","flags","metric","reason","scope",
            "adapter","adapterVersion","sdk","tfm","runtime","complete","triggerTime","onsetTime","detectionTime",
            "missingIncidentBuckets","missingPostBuckets","lateDropped","highResolutionUnsupported","truncated","bucketCount",
            "rowsEmitted","bytesEmitted","evictedTotal","canaryId","windows","delta","observationCount"
        };
        private static readonly Regex SafeName = new Regex(@"^[A-Za-z0-9._:/\-]{1,128}$", RegexOptions.Compiled);
        private static readonly Regex SafeKey = new Regex(@"^dim\.[A-Za-z0-9_.\-]{1,48}$", RegexOptions.Compiled);
        private static readonly Regex SafeValue = new Regex(@"^[A-Za-z0-9 ._:/+\-@]{0,96}$", RegexOptions.Compiled);
        private static readonly Regex Sql = new Regex(@"\b(select|insert|update|delete|drop|alter|truncate|union|exec|execute|merge|from|where|join|declare)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex Secret = new Regex(@"(password|passwd|pwd|secret|token|apikey|api[_-]?key|bearer|connectionstring|accountkey|instrumentationkey|ingestionendpoint|sharedaccess|sig=|authorization|[A-Za-z0-9+/]{40,}={0,2})", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public long Violations;

        public bool ValueIsSafe(string? v) => v != null && SafeValue.IsMatch(v) && !Sql.IsMatch(v) && !Secret.IsMatch(v);

        /// <summary>Returns false when the row itself must be dropped (unsafe name). Unsafe properties are removed.</summary>
        public bool Sanitize(TelemetryRow row)
        {
            if (!SafeName.IsMatch(row.Name) || Sql.IsMatch(row.Name) || Secret.IsMatch(row.Name)) { Violations++; return false; }
            List<string>? remove = null;
            foreach (var kv in row.Properties)
            {
                if ((!FixedKeys.Contains(kv.Key) && !SafeKey.IsMatch(kv.Key)) || !ValueIsSafe(kv.Value))
                    (remove ??= new List<string>()).Add(kv.Key);
            }
            if (remove != null) { foreach (var k in remove) row.Properties.Remove(k); Violations += remove.Count; }
            return true;
        }
    }
}
