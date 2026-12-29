# Reignite DXP telemetry contributor

`Reignite.Optimizely.Dxp.Telemetry` contributes **only this library's own counters** (cache evictions, cache lock,
thread pool, GC pause, contention) to the Reignite Profiler's incident capture through `ITelemetryContributor`.
It owns **no** sink, transport, connection string or privacy code and has **no** dependency on Application Insights or
OpenTelemetry. Export is done by the shared sinks in the Reignite Profiler packages:

| Package | Role |
|---|---|
| `Reignite.Profiler.IncidentTelemetry` | capture, export queue, contributor contract, privacy guard, one-sink slot |
| `Reignite.Profiler.Telemetry.ApplicationInsights` | classic Application Insights 2.x transport (net472, netstandard2.0) |
| `Reignite.Profiler.Telemetry.OpenTelemetry` | OpenTelemetry + Azure Monitor exporter transport (net8.0, net9.0) |
| `Reignite.Optimizely.Dxp.Telemetry` (this repo) | the DXP counter contributor (net472, net8.0, net10.0) |

The earlier `...Dxp.Telemetry.ApplicationInsights` / `...Dxp.Telemetry.OpenTelemetry` adapters (their own row writers,
guards, accounting, canary and `Register` API) were removed; see `TELEMETRY_SINK_MIGRATION.md` in the Profiler repo.
Data goes to the **Reignite per-customer ingestion** connection string configured on the Profiler sink
(`Performance:Agent:IncidentTelemetry:ApplicationInsights|OpenTelemetry:ConnectionString`) - never copied into the
customer's own Application Insights, which is neither read nor changed.

## Setup

```csharp
services.AddReigniteDxpTelemetry();                       // this package: contributor + counter tap
services.AddReigniteTelemetryApplicationInsights(config); // OR ...OpenTelemetry(config): exactly one, from the Profiler packages
```

Register before the container is built: the contributor is also an `IMetricTap`, which the library adds to its counter
composite (`ModuleSupport.RegisterMetricTracker`) next to the EventCounter and Meter trackers, so it sees exactly the
values those publish. Default is off: nothing is exported unless the Profiler's `IncidentTelemetry:Enabled` and a sink
section are configured. Optional `AddReigniteDxpTelemetry(o => o.EnableRuntimeCounters = true)` also contributes nine
`System.Runtime` EventCounters (.NET 6+, one `EventListener`; ignored on .NET Framework).

## What is contributed

Names are exactly the published counter names (see `CounterNames`), in the post-PR #10 convention: lowercase kebab-case
with a unit suffix, **no brand or product prefix**; the vendor travels in the observation source
(`Reignite.Optimizely`, or `System.Runtime` for runtime counters).

* `CounterNames.CmsCache.*` - includes `cache-evictions-expired|capacity|replaced|token-expired` (kind **Counter**; all others **Gauge**)
* `CounterNames.Runtime.ThreadPool.*`, `.GarbageCollection.*`, `.Contention.*`
* One supplemental row per exported incident, `rowKind = cache-eviction-totals`: cumulative eviction totals since process start
  (`v.cache_evictions_*`), carried by the shared `ReigniteContributedRow.v1` event.

Library dimensions (which can carry content identifiers) are deliberately **not** forwarded. Nothing undeclared is captured.

## Naming note

The removed adapters used pre-convention names: metrics `reignite.dxp.<metric>`, runtime counters `runtime.<name>`, and
events `ReigniteDxp*.v1`. Those are retired; queries should read the shared `Reignite*.v1` events (rows carry
`contributor = dxp`). Queries need a `union` for any data already written under the old names.

## Local restore of the Profiler packs (not committed)

`Directory.Build.props` references `Reignite.Profiler.IncidentTelemetry` 1.0.0. Until it is published, restore from a local
folder through an environment variable (a machine path is never committed):

```
set DXP_LOCAL_NUGET=<folder with the 1.0.0 Reignite.Profiler.* nupkgs>
dotnet test tests\Reignite.Optimizely.Dxp.Telemetry.Tests
```

## Verified vs. not

Verified by unit tests (net472, net8.0, net10.0): declaration and naming, kind mapping, forwarding/dropping, fault isolation,
idempotent DI registration, tap-in-composite, absence of AI/OTel references. **Not** verified: a live Profiler pipeline end to
end with a sink, a real DXP/CMS host, delivery to Azure, `ModuleSupport` tap wiring on a live container (compiles; existing
suite passes), and the Debug-only run (no Release/pack run).
