using System;
using System.Collections.Generic;
using System.Linq;
using Reignite.Optimizely.Counters.Core.Telemetry;
using Xunit;

namespace Reignite.Optimizely.Counters.Tests.Telemetry;

public class CounterNamingConventionTests
{
    private static readonly HashSet<string> Registered =
        new HashSet<string>(EventCounterRegistry.GetAllCounterNames());

    /// <summary>
    /// Counter names are a CONTRACT consumed by dotnet-counters, Application Insights'
    /// EventCounterCollectionRequest and the OpenTelemetry meter. They follow the .NET
    /// convention the built-in sources use: the VENDOR lives in the EventSource name
    /// (Reignite.Optimizely) and every counter is lowercase kebab-case with an explicit
    /// unit suffix. A name that drifts into PascalCase or dotted form is not a style
    /// slip - it silently stops matching an existing dashboard or registration.
    /// </summary>
    private static readonly System.Text.RegularExpressions.Regex KebabName =
        new("^[a-z][a-z0-9]*(-[a-z0-9]+)+$", System.Text.RegularExpressions.RegexOptions.Compiled);

    [Fact]
    public void Every_counter_name_is_lowercase_kebab_case()
    {
        var offenders = Registered.Where(name => !KebabName.IsMatch(name)).OrderBy(n => n).ToList();

        Assert.True(
            offenders.Count == 0,
            "Counters must be lowercase kebab-case (e.g. content-load-ms, threadpool-queue-delay-ms): " +
            string.Join(", ", offenders));
    }

    [Fact]
    public void Every_counter_name_carries_an_area_prefix()
    {
        // One EventSource serves several areas, so the area is what keeps 57 flat names
        // legible side by side in dotnet-counters.
        string[] areas =
        {
            "content-", "cache-", "events-", "find-", "orders-", "contention-",
            "gc-", "http-", "logging-", "process-", "threadpool-",
        };

        var offenders = Registered
            .Where(name => !areas.Any(area => name.StartsWith(area, StringComparison.Ordinal)))
            .OrderBy(n => n)
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "Every counter must begin with one of: " + string.Join(", ", areas) +
            ". Offenders: " + string.Join(", ", offenders));
    }

    [Fact]
    public void The_event_source_is_the_branded_namespace()
    {
        Assert.Equal("Reignite.Optimizely", CounterNames.EventSourceName);
        Assert.Equal(CounterNames.EventSourceName, CounterNames.MeterName);
    }
}
