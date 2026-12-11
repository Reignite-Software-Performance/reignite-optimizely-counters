using System.Collections.Generic;
using EPiServer.Find;
using Reignite.Optimizely.Counters.CMS.Decorators;
using Reignite.Optimizely.Counters.CMS.Initialization;
using Reignite.Optimizely.Counters.Core.Configuration;
using Reignite.Optimizely.Counters.Tests.Infrastructure;
using Xunit;

namespace Reignite.Optimizely.Counters.Tests.Find
{
    /// <summary>
    /// Whether a site that has Find actually gets the decorator, and a site that does not is left
    /// alone. Registration is the half the decorator's own tests cannot see: a perfect decorator
    /// that is never installed reads zero forever.
    /// </summary>
    public class FindRegistrationTests
    {
        private static ContainerHarness Configure(ContainerHarness harness)
        {
            var module = new CMSPerformanceCountersModule();
            module.ConfigureContainer(harness.Context);
            module.CompleteConfiguration(harness.Context);
            return harness;
        }

        [Fact]
        public void The_CMS_module_decorates_the_Find_client_when_Find_is_registered()
        {
            var harness = ContainerHarness.WithOptimizelyServicesRegistered();
            harness.RegisterSingleton(RecordingProxy.Create<IClient>().Instance);

            Configure(harness);

            // A DispatchProxy subclass, so the type is generated; what identifies it is the base.
            Assert.IsAssignableFrom<InstrumentedFindClient>(harness.Resolve<IClient>());
        }

        [Fact]
        public void A_decorated_Find_client_still_reaches_the_registered_one()
        {
            var harness = ContainerHarness.WithOptimizelyServicesRegistered();
            var (inner, recorder) = RecordingProxy.Create<IClient>();
            harness.RegisterSingleton(inner);

            Configure(harness);

            harness.Resolve<IClient>().Index(new FindDoc { Id = 1 });

            Assert.Contains(recorder.Invocations, i => i.Method.Name == nameof(IClient.Index));
        }

        [Fact]
        public void Find_installed_but_never_registered_does_not_stop_the_site_starting()
        {
            // The assembly is loadable, so the module goes looking for IClient - and Intercept throws
            // for a service nobody registered. That must be logged and survived.
            var harness = ContainerHarness.WithOptimizelyServicesRegistered();

            var thrown = Record.Exception(() => Configure(harness));

            Assert.Null(thrown);
        }

        [Fact]
        public void Find_instrumentation_is_on_by_default_and_binds_from_configuration()
        {
            Assert.True(new InstrumentationOptions().Find.Enabled);

            var off = InstrumentationConfiguration.Bind(
                new Dictionary<string, string?> { ["Find:Enabled"] = "false" }, logger: null);

            Assert.False(off.Find.Enabled);
        }
    }
}
