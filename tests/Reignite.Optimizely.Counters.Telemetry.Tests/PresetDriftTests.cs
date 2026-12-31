using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Reignite.Optimizely.Counters.Core.Telemetry;
using Reignite.Profiler.Telemetry.Counters;
using Xunit;

namespace Reignite.Optimizely.Counters.Telemetry.Tests
{
    /// <summary>
    /// The Reignite.Profiler.Telemetry presets COPY this library's counter names. If a name or the EventSource name changes here
    /// without the preset following (or the reverse), these fail.
    /// </summary>
    public class PresetDriftTests
    {
        private static IEnumerable<string> Consts(Type t) =>
            t.GetFields(BindingFlags.Public | BindingFlags.Static)
             .Where(f => f.IsLiteral && f.FieldType == typeof(string) && f.Name != nameof(CounterNames.EventSourceName))
             .Select(f => (string)f.GetRawConstantValue()!);

        private static IEnumerable<string> DxpExpected() =>
            Consts(typeof(CounterNames.CmsCache))
                .Concat(Consts(typeof(CounterNames.Runtime.ThreadPool)))
                .Concat(Consts(typeof(CounterNames.Runtime.GarbageCollection)))
                .Concat(Consts(typeof(CounterNames.Runtime.Contention)));

        // orders-cart-total is a monetary value: deliberately NOT in the presets.
        private static IEnumerable<string> OrdersExpected() => new[]
        {
            CounterNames.CommerceOrders.Save, CounterNames.CommerceOrders.Load,
            CounterNames.CommerceOrders.Create, CounterNames.CommerceOrders.Delete,
        }.SelectMany(p => new[] { p.TimeMs, p.Operations })
         .Concat(new[] { CounterNames.CommerceOrders.CartLineItemCount, CounterNames.CommerceOrders.CartsLoaded });

        private static ResolvedCounterPlan Plan(string preset) =>
            new CounterListenerOptions { Presets = new List<string> { preset } }.Resolve();

        private static void AssertSame(IEnumerable<string> expected, IEnumerable<string> actual)
        {
            Assert.Equal(expected.OrderBy(x => x, StringComparer.Ordinal).ToList(), actual.OrderBy(x => x, StringComparer.Ordinal).ToList());
        }

        [Fact]
        public void Presets_exist_and_resolve_without_problems()
        {
            foreach (var p in new[] { CounterListenerPresets.Dxp, CounterListenerPresets.Commerce })
                Assert.Empty(Plan(p).Problems);
        }

        [Theory]
        [InlineData(CounterListenerPresets.Dxp)]
        [InlineData(CounterListenerPresets.Commerce)]
        public void Preset_listens_to_exactly_the_core_event_source(string preset)
        {
            var sources = Plan(preset).Sources;
            Assert.Equal("Reignite.Optimizely", CounterNames.EventSourceName);
            Assert.Equal(new[] { CounterNames.EventSourceName }, sources.Keys.ToArray());
        }

        [Fact]
        public void Dxp_preset_counter_names_equal_core_constants()
        {
            var actual = Plan(CounterListenerPresets.Dxp).Sources[CounterNames.EventSourceName];
            AssertSame(DxpExpected(), actual);
        }

        [Fact]
        public void Commerce_preset_counter_names_equal_core_constants_plus_orders()
        {
            var actual = Plan(CounterListenerPresets.Commerce).Sources[CounterNames.EventSourceName];
            AssertSame(DxpExpected().Concat(OrdersExpected()), actual);
            Assert.DoesNotContain(CounterNames.CommerceOrders.CartTotal, actual);
        }

        [Theory]
        [InlineData(CounterListenerPresets.Dxp)]
        [InlineData(CounterListenerPresets.Commerce)]
        public void Every_preset_counter_is_one_core_actually_publishes(string preset)
        {
            var published = new HashSet<string>(EventCounterRegistry.GetAllCounterNames(), StringComparer.Ordinal);
            Assert.All(Plan(preset).Sources[CounterNames.EventSourceName], n => Assert.Contains(n, published));
        }

        [Theory]
        [InlineData(CounterListenerPresets.Dxp)]
        [InlineData(CounterListenerPresets.Commerce)]
        public void Eviction_totals_row_is_the_four_core_eviction_counters(string preset)
        {
            var totals = Assert.Single(Plan(preset).Totals);
            Assert.Equal("cache-eviction-totals", totals.RowKind);
            Assert.Equal(CounterNames.EventSourceName, totals.Source);
            AssertSame(new[]
            {
                CounterNames.CmsCache.EvictionsExpired, CounterNames.CmsCache.EvictionsCapacity,
                CounterNames.CmsCache.EvictionsReplaced, CounterNames.CmsCache.EvictionsTokenExpired,
            }, totals.Counters);
        }
    }
}
