# Reignite DXP telemetry adapters

Two mutually exclusive packages send **Reignite aggregates only** to a **second, Reignite-owned** Application Insights
component. Your own Application Insights / OpenTelemetry configuration is never read, changed or shared.

| Package | Host SDK | Targets |
|---|---|---|
| `Reignite.Optimizely.Dxp.Telemetry.ApplicationInsights` | classic `Microsoft.ApplicationInsights` 2.x | net472, netstandard2.0 |
| `Reignite.Optimizely.Dxp.Telemetry.OpenTelemetry` | `OpenTelemetry` 1.20 + `Azure.Monitor.OpenTelemetry.Exporter` 1.4 (AI 3.x style) | net8.0, net10.0 |

Install exactly one. Registering the second in the same process throws `InvalidOperationException`.
Both packages are source-available (see `LICENSE`/`NOTICE`) and require license acceptance on install
(`PackageRequireLicenseAcceptance=true`).

## Opt-in setup

```csharp
var reg = ReigniteDxpTelemetry.Register(new DxpTelemetryOptions
{
    Enabled = true,                                   // default false: nothing is created, nothing is sent
    ConnectionString = "<the Reignite connection string you were given>", // keep it in your secret store
    EnableRuntimeCounters = false,                    // opt-in, single source (.NET 6+ only)
});
reg.AttachQueue(exportQueue);       // optional: reports capacity evictions
reg.AttachCapture(capture);         // optional: only effective when EnableRuntimeCounters = true
// pass reg.Sink to IncidentExportQueue as its ITelemetrySink
await reg.EmitCanaryAsync();        // package-origin canary event (ReigniteDxpPackageCanary.v1)
var snapshot = reg.Snapshot();      // rows / bytes the adapter itself emitted, drops, failures
```

* Registration is idempotent per connection string; a different connection string throws (one destination only).
* The adapter owns a **private** client/exporter bound to the supplied connection string. It never touches
  `TelemetryConfiguration.Active`, the host DI container or any global pipeline.
* Writes run off the caller's thread with a timeout; failures are counted (`WriteFailures`) and never thrown (fail-open).

## What is sent

* **AppMetrics baseline** (Pre-phase 5 s buckets): `reignite.dxp.<metric>`. OTel adapter: observable gauge `reignite.dxp.baseline`
  holding the latest aggregate per series (OTel cannot back-date a sample).
* **AppEvents** (versioned): `ReigniteDxpIncident.v1` (summary), `ReigniteDxpIncidentBucket.v1` (Incident 1 s and Post 5 s buckets),
  `ReigniteDxpCapacityEviction.v1` (scope + correlationId + deterministic reason `queue-full|byte-budget|send-failed|unknown`),
  `ReigniteDxpPackageCanary.v1`.

## Privacy contract (enforced inside the adapter)

Fixed property allowlist plus `dim.*` keys; values must match a safe charset; values that look like SQL, secrets,
instrumentation keys or long opaque tokens are dropped and counted (`PrivacyViolations`). Free-text eviction/exception
messages are never forwarded. No raw parameters, SQL text or secrets are emitted.

## Runtime/host matrix (from actual restore + `dotnet test` runs on this host)

| Combination | Result |
|---|---|
| AI adapter on net472 (CMS 11 style) | restores, builds, 9/9 tests pass. Runtime counters unsupported (no `System.Runtime` EventSource) |
| AI adapter on net8.0 / net10.0 (CMS 12/13 classic) | 9/9 tests pass on each |
| OTel adapter on net8.0 / net10.0 (CMS 12/13 modern) | 9/9 tests pass on each |
| OTel adapter on net472 | **unsupported by design** (no net472 target) |
| Both adapters in one process | **unsupported**: second registration throws |

Not exercised: a real Optimizely CMS 11/12/13 site host, and delivery to a real Azure component (no Azure contact was made).

## Local packs (not published)

The core capture library is consumed as `Reignite.Profiler.IncidentTelemetry` at the placeholder version
`ProfilerIncidentTelemetryVersion=0.0.1-local` (see `Directory.Build.props`). Pack the Profiler branch to a folder, then:

```
set DXP_LOCAL_NUGET=<folder with the Profiler nupkg>
dotnet test tests\Reignite.Optimizely.Dxp.Telemetry.ApplicationInsights.Tests
dotnet test tests\Reignite.Optimizely.Dxp.Telemetry.OpenTelemetry.Tests
dotnet pack src\Reignite.Optimizely.Dxp.Telemetry.ApplicationInsights -c Release -o <out>
dotnet pack src\Reignite.Optimizely.Dxp.Telemetry.OpenTelemetry -c Release -o <out>
```
