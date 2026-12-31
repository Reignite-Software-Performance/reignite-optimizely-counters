# Reignite incident telemetry for DXP

This repository ships **no** telemetry package. The former `Reignite.Optimizely.Dxp.Telemetry` contributor was removed:
`Reignite.Profiler.Telemetry` 1.2.0 (renamed from `Reignite.Profiler.IncidentTelemetry`) provides a generic, configuration-driven EventCounters listener whose built-in
`dxp` and `commerce` presets name this library's counters.

```csharp
services.AddReigniteCounterListener(configuration);        // binds Performance:Agent:IncidentTelemetry:Counters (config section name is unchanged by the rename)
services.AddReigniteTelemetryApplicationInsights(configuration); // OR ...OpenTelemetry(...): exactly one sink
```

```json
{ "Performance": { "Agent": { "IncidentTelemetry": { "Counters": { "Presets": [ "dxp" ] } } } } }
```

Presets: `dxp`, `commerce`, `configured-commerce`, `system-runtime`. The `dxp` preset listens to the `Reignite.Optimizely`
EventSource, publishes the CMS cache, thread-pool, GC and contention counters, and exports the four
`cache-evictions-*` counters as one `cache-eviction-totals` supplemental row per incident.

## Names must not drift

The preset copies the counter names from `CounterNames`. `tests/Reignite.Optimizely.Counters.Telemetry.Tests` (not packed)
fails if a name or the EventSource name differs, and drives real EventCounters through the real listener.

## Runtime support

The listener reads `EventCounters` events. On .NET 6+ this library publishes real `EventCounter`s, so the listener works.
On .NET Framework (CMS 11) this library publishes raw events named `WriteMetricEvent` and **no** `EventCounters`
events; the engine's `RawMetricEvents` option (enabled by default, 1.2.0) reads them, so net472 is covered too.

## Restore

Until `Reignite.Profiler.Telemetry` 1.2.0 is on nuget.org, the repo references `1.2.0-dev.1` from Reignite's private feed
(`ReigniteFeed` in `NuGet.config`, anonymous read, no credentials), so a plain `dotnet test tests\Reignite.Optimizely.Counters.Telemetry.Tests`
restores it. When 1.2.0 publishes: bump `ProfilerTelemetryVersion` in `Directory.Build.props` and remove the `ReigniteFeed` source.
