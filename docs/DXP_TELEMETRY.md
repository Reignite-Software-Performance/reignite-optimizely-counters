# Reignite incident telemetry for DXP

This repository ships **no** telemetry package. The former `Reignite.Optimizely.Dxp.Telemetry` contributor was removed:
`Reignite.Profiler.IncidentTelemetry` 1.3.0 provides a generic, configuration-driven EventCounters listener whose built-in
`dxp` and `commerce` presets name this library's counters.

```csharp
services.AddReigniteCounterListener(configuration);        // binds Performance:Agent:IncidentTelemetry:Counters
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
events, so the listener receives nothing there. The removed package used an in-process tap and did work on net472.

## Local restore (not committed)

Until 1.3.0 is published, restore from a local folder:

```
set DXP_LOCAL_NUGET=<folder with Reignite.Profiler.IncidentTelemetry.1.3.0.nupkg>
dotnet test tests\Reignite.Optimizely.Counters.Telemetry.Tests
```
