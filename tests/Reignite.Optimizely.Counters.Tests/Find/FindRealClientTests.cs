using System;
using System.Linq;
using EPiServer.Find;
using EPiServer.Find.Api.Ids;
using Microsoft.Extensions.Logging.Abstractions;
using Reignite.Optimizely.Counters.CMS.Decorators;
using Reignite.Optimizely.Counters.Tests.Infrastructure;
using Xunit;
using Names = Reignite.Optimizely.Counters.Core.Telemetry.CounterNames.CmsFind;

#pragma warning disable CS0618 // Find 17 obsoletes the synchronous members; sites still call them.

namespace Reignite.Optimizely.Counters.Tests.Find
{
    /// <summary>
    /// The decorator wrapped around a real <c>EPiServer.Find.Client</c> from the real Find assembly,
    /// talking HTTP to an in-process stand-in for the Find service.
    /// <para>
    /// This is the test that matters. A fake <c>IClient</c> cannot show the one thing that makes
    /// interception hard: <c>client.Search&lt;T&gt;()</c> hands back a builder bound to the client
    /// that made it, so a decorator that only forwards leaves every fluent query running on the
    /// undecorated client. Only the real Client reproduces that, and only a real request over a
    /// socket proves the query was genuinely executed rather than assumed.
    /// </para>
    /// </summary>
    public sealed class FindRealClientTests : IDisposable
    {
        private readonly FindTestServer _server = new FindTestServer();
        private readonly RecordingMetricTracker _tracker = new RecordingMetricTracker();
        private readonly IClient _client;

        public FindRealClientTests()
        {
            _client = (IClient)InstrumentedFindClient.Create(
                typeof(IClient), FindClients.CreateReal(_server), _tracker, NullLogger.Instance);
        }

        public void Dispose() => _server.Dispose();

        private int Count(string counter) => _tracker.Metrics.Count(m => m.Name == counter);

        [Fact]
        public void A_fluent_query_is_counted_which_a_forwarding_only_decorator_would_miss()
        {
            var results = _client.Search<FindDoc>().For("shoes").Take(5).GetResult();

            Assert.NotNull(results);
            Assert.Equal(1, _server.CountRequests("_search"));
            Assert.Equal(1, Count(Names.Query.Operations));
            Assert.Equal(1, Count(Names.Query.TimeMs));
            Assert.Equal("Search", _tracker.Metrics.Single(m => m.Name == Names.Query.Operations).Dimensions["Operation"]);
        }

        [Fact]
        public void Every_step_of_a_long_fluent_chain_stays_bound_to_the_decorator()
        {
            // Each fluent step builds a new Search that copies its parent's Client. One that read
            // the client some other way would silently drop the decorator part way down the chain.
            _client.Search<FindDoc>()
                .For("shoes")
                .InField(d => d.Name)
                .OrderBy(d => d.Name)
                .Skip(2)
                .Take(10)
                .GetResult();

            Assert.Equal(1, Count(Names.Query.Operations));
        }

        [Fact]
        public void The_builder_is_re_homed_so_its_Client_is_the_decorator()
        {
            var search = _client.Search<FindDoc>();

            Assert.Same(_client, search.Client);
        }

        [Fact]
        public void A_query_over_an_internal_type_is_still_counted()
        {
            _client.Search<HiddenFindDoc>().For("shoes").GetResult();

            Assert.Equal(1, Count(Names.Query.Operations));
        }

        [Fact]
        public void A_query_over_a_language_specific_search_is_counted()
        {
            _client.Search<FindDoc>(Language.English).For("shoes").GetResult();

            Assert.Equal(1, Count(Names.Query.Operations));
        }

        [Fact]
        public void A_multi_search_is_one_query_per_round_trip()
        {
            _client.MultiSearch<FindDoc>()
                .Search(s => s.For("a"))
                .Search(s => s.For("b"))
                .GetResult()
                .ToList();

            Assert.Equal(1, _server.CountRequests("_msearch"));
            Assert.Equal(1, Count(Names.Query.Operations));
            Assert.Equal("MultiSearch", _tracker.Metrics.Single(m => m.Name == Names.Query.Operations).Dimensions["Operation"]);
        }

        [Fact]
        public void Indexing_and_deleting_are_counted_against_the_real_client()
        {
            _client.Index(new FindDoc { Id = 7, Name = "x" });
            _client.Delete<FindDoc>(7);

            Assert.Equal(1, Count(Names.Index.Operations));
            Assert.Equal(1, Count(Names.Delete.Operations));
            Assert.Equal(1, Count(Names.Index.TimeMs));
            Assert.Equal(1, Count(Names.Delete.TimeMs));
        }

        [Fact]
        public void A_service_outage_is_counted_as_a_failed_query_and_still_throws()
        {
            _server.Status = 500;

            var thrown = Record.Exception(() => _client.Search<FindDoc>().For("shoes").GetResult());

            // Whatever Find throws for a 500 is what the caller must still see.
            Assert.NotNull(thrown);
            Assert.IsNotType<System.Reflection.TargetInvocationException>(thrown);
            Assert.Equal(1, Count(Names.QueryFailures));
            Assert.Equal(0, Count(Names.Query.TimeMs));
            Assert.Equal("False", _tracker.Metrics.Single(m => m.Name == Names.Query.Operations).Dimensions["Success"]);
        }

        [Fact]
        public void Reads_that_are_not_queries_are_not_counted()
        {
            _ = _client.Conventions;
            _ = _client.ServiceUrl;
            _ = _client.DefaultIndex;

            Assert.Empty(_tracker.Metrics);
        }
    }
}
