using System;
using Microsoft.Extensions.DependencyInjection;
using Reignite.Optimizely.Counters.Core.Telemetry;
using Reignite.Profiler.IncidentTelemetry;

namespace Reignite.Optimizely.Dxp.Telemetry
{
    public static class DxpTelemetryServiceCollectionExtensions
    {
        /// <summary>
        /// Registers the DXP counter contributor (idempotent). It is the ONLY thing this package adds: the export
        /// sink is installed separately (<c>AddReigniteTelemetryApplicationInsights</c> or <c>AddReigniteTelemetryOpenTelemetry</c>
        /// from the Reignite Profiler packages) and is configured under <c>Performance:Agent:IncidentTelemetry</c>.
        /// Call this BEFORE the container is built so the counter composite includes the tap.
        /// </summary>
        public static IServiceCollection AddReigniteDxpTelemetry(this IServiceCollection services, Action<DxpTelemetryOptions>? configure = null)
        {
            if (services == null) throw new ArgumentNullException(nameof(services));
            foreach (var d in services)
                if (d.ServiceType == typeof(DxpTelemetryContributor)) return services; // idempotent
            var options = new DxpTelemetryOptions();
            configure?.Invoke(options);
            services.AddSingleton(new DxpTelemetryContributor(options));
            services.AddSingleton<ITelemetryContributor>(sp => sp.GetRequiredService<DxpTelemetryContributor>());
            services.AddSingleton<IMetricTap>(sp => sp.GetRequiredService<DxpTelemetryContributor>());
            return services;
        }
    }
}
