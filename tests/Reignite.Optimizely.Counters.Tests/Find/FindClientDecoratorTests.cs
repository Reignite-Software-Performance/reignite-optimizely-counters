using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EPiServer.Find;
using EPiServer.Find.Api;
using EPiServer.Find.Api.Ids;
using EPiServer.Find.Api.Querying;
using Microsoft.Extensions.Logging.Abstractions;
using Reignite.Optimizely.Counters.CMS.Decorators;
using Reignite.Optimizely.Counters.Core.Telemetry;
using Reignite.Optimizely.Counters.Tests.Infrastructure;
using Xunit;
using Names = Reignite.Optimizely.Counters.Core.Telemetry.CounterNames.CmsFind;

// Find 17 marks the synchronous members obsolete in favour of the async ones; both are what a
// site calls and both are what is tested.
#pragma warning disable CS0618

namespace Reignite.Optimizely.Counters.Tests.Find
{
    /// <summary>
    /// The Find client decorator against the real <c>IClient</c> interface, with a recording double
    /// as the client underneath.
    /// <para>
    /// What this proves is the routing: which call lands in which counter group, that failures are
    /// counted and still reach the caller as the original exception, and that everything it does
    /// not measure is forwarded untouched. Whether a <em>real</em> client can be wrapped and its
    /// fluent queries counted is a separate question, and <see cref="FindRealClientTests"/> answers it.
    /// </para>
    /// </summary>
    public class FindClientDecoratorTests
    {
        private static (IClient Client, RecordingProxy Inner, RecordingMetricTracker Tracker) Decorated()
        {
            var (inner, recorder) = RecordingProxy.Create<IClient>();
            var tracker = new RecordingMetricTracker();

            var client = (IClient)InstrumentedFindClient.Create(
                typeof(IClient), inner, tracker, NullLogger.Instance);

            return (client, recorder, tracker);
        }

        private static IClient DecoratedOver(IClient inner, RecordingMetricTracker tracker) =>
            (IClient)InstrumentedFindClient.Create(typeof(IClient), inner, tracker, NullLogger.Instance);

        private static TrackedMetric Single(RecordingMetricTracker tracker, string name) =>
            Assert.Single(tracker.Metrics, m => m.Name == name);

        [Fact]
        public void A_search_is_counted_and_timed_as_a_query()
        {
            var (client, inner, tracker) = Decorated();

            client.Search<FindDoc>(new SearchRequestBody(), null!);

            Assert.Single(inner.Invocations, i => i.Method.Name == nameof(IClient.Search));
            Assert.Equal(1, Single(tracker, Names.Query.Operations).Value);
            Assert.Equal("True", Single(tracker, Names.Query.Operations).Dimensions["Success"]);
            Assert.Equal("Search", Single(tracker, Names.Query.TimeMs).Dimensions["Operation"]);
            Assert.DoesNotContain(tracker.Metrics, m => m.Name == Names.QueryFailures);
        }

        [Fact]
        public void SearchForType_and_MultiSearch_are_queries_too()
        {
            var (client, _, tracker) = Decorated();

            client.SearchForType<FindDoc>(new SearchRequestBody(), null!);
            client.MultiSearch<FindDoc>(
                new[] { Tuple.Create(new SearchRequestBody(), (Action<SearchCommand>)(_ => { })) },
                null!);

            var operations = tracker.Metrics
                .Where(m => m.Name == Names.Query.Operations)
                .Select(m => m.Dimensions["Operation"])
                .ToList();

            Assert.Equal(new[] { "SearchForType", "MultiSearch" }, operations);
        }

        [Fact]
        public void Index_and_Update_are_counted_as_index_operations()
        {
            var (client, _, tracker) = Decorated();

            client.Index(new FindDoc { Id = 1 });
            client.Index(new object[] { new FindDoc { Id = 2 }, new FindDoc { Id = 3 } }.AsEnumerable());
            client.Update<FindDoc>((DocumentId)1, new UpdateRequestBody());

            var operations = tracker.Metrics
                .Where(m => m.Name == Names.Index.Operations)
                .Select(m => m.Dimensions["Operation"])
                .ToList();

            Assert.Equal(new[] { "Index", "Index", "Update" }, operations);
            Assert.DoesNotContain(tracker.Metrics, m => m.Name == Names.Query.Operations);
        }

        [Fact]
        public void Delete_and_DeleteByQuery_are_counted_as_deletes()
        {
            var (client, _, tracker) = Decorated();

            client.Delete<FindDoc>((DocumentId)1);
            client.DeleteByQuery(new EPiServer.Find.Api.Querying.Queries.TermQuery("Name", "x"), null!);

            var operations = tracker.Metrics
                .Where(m => m.Name == Names.Delete.Operations)
                .Select(m => m.Dimensions["Operation"])
                .ToList();

            Assert.Equal(new[] { "Delete", "DeleteByQuery" }, operations);
        }

        [Fact]
        public void A_failing_call_is_counted_as_a_failure_and_reaches_the_caller_unwrapped()
        {
            var tracker = new RecordingMetricTracker();
            var client = DecoratedOver(ThrowingProxy.Create<IClient>(), tracker);

            // The original exception, not a TargetInvocationException around it: callers catch
            // Find's own exception types, and a reflection wrapper would stop every one of them.
            Assert.Throws<InnerFailureException>(() => client.Search<FindDoc>(new SearchRequestBody(), null!));
            Assert.Throws<InnerFailureException>(() => client.Index(new FindDoc()));
            Assert.Throws<InnerFailureException>(() => client.Delete<FindDoc>((DocumentId)1));

            Assert.Equal("InnerFailureException", Single(tracker, Names.QueryFailures).Dimensions["Exception"]);
            Assert.Single(tracker.Metrics, m => m.Name == Names.IndexFailures);
            Assert.Single(tracker.Metrics, m => m.Name == Names.DeleteFailures);

            // The attempt still counts, flagged, and a failure has no latency worth averaging.
            Assert.Equal("False", Single(tracker, Names.Query.Operations).Dimensions["Success"]);
            Assert.DoesNotContain(tracker.Metrics, m => m.Name == Names.Query.TimeMs);
        }

        [Fact]
        public void Calls_that_are_not_searches_writes_or_deletes_are_forwarded_and_not_counted()
        {
            var (client, inner, tracker) = Decorated();

            client.Get<FindDoc>((DocumentId)1);
            _ = client.Conventions;
            _ = client.ServiceUrl;
            client.GetSettings();

            Assert.Equal(4, inner.Invocations.Count);
            Assert.Empty(tracker.Metrics);
        }

        [Fact]
        public void A_tracker_that_throws_never_fails_the_call()
        {
            var (inner, _) = RecordingProxy.Create<IClient>();
            var client = (IClient)InstrumentedFindClient.Create(
                typeof(IClient), inner, new ThrowingMetricTracker(), NullLogger.Instance);

            client.Search<FindDoc>(new SearchRequestBody(), null!);
            client.Index(new FindDoc());
        }

        [Fact]
        public void Classification_matches_the_whole_IClient_surface()
        {
            // Every member of the real interface, so a member Find adds in a later line - or one this
            // package misjudges - is visible here rather than silently uncounted. Builders must
            // never be mistaken for executions, and no read may be mistaken for a write.
            var classified = typeof(IClient).GetMethods()
                .GroupBy(m => InstrumentedFindClient.Classify(m))
                // The *Async members (Find 17 and later) count as the operation they mirror.
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(m => m.Name.Replace("Async", "")).Distinct().OrderBy(n => n).ToList());

            Assert.Equal(new[] { "MultiSearch", "Search" }, classified[InstrumentedFindClient.FindOperation.Builder]);
            Assert.Equal(
                new[] { "MultiSearch", "Search", "SearchForType" },
                classified[InstrumentedFindClient.FindOperation.Query]);
            Assert.Equal(new[] { "Index", "Update" }, classified[InstrumentedFindClient.FindOperation.Index]);
            Assert.Equal(new[] { "Delete", "DeleteByQuery" }, classified[InstrumentedFindClient.FindOperation.Delete]);

            // Update(id) returns the fluent update builder, which is not a write.
            Assert.Contains("Update", classified[InstrumentedFindClient.FindOperation.None]);
        }

#if CMS13
        [Fact]
        public async Task Async_members_are_counted_when_the_task_settles()
        {
            var (inner, _) = RecordingProxy.Create<IClient>();
            var tracker = new RecordingMetricTracker();
            var client = DecoratedOver(inner, tracker);

            await client.IndexAsync(new FindDoc { Id = 1 });
            await client.DeleteAsync<FindDoc>((DocumentId)1);

            Assert.Equal("Index", Single(tracker, Names.Index.Operations).Dimensions["Operation"]);
            Assert.Equal("Delete", Single(tracker, Names.Delete.Operations).Dimensions["Operation"]);
        }

        [Fact]
        public async Task A_faulted_async_call_is_counted_as_a_failure()
        {
            var tracker = new RecordingMetricTracker();
            var client = DecoratedOver(ThrowingProxy.Create<IClient>(), tracker);

            // The inner double throws synchronously, which for an async method is still a failure
            // the caller must see - and must have counted.
            await Assert.ThrowsAsync<InnerFailureException>(() => client.IndexAsync(new FindDoc()));

            Assert.Single(tracker.Metrics, m => m.Name == Names.IndexFailures);
        }
#endif

        private sealed class ThrowingMetricTracker : IMetricTracker
        {
            public bool IsEnabled => true;

            public void TrackMetric(string name, double value) => throw new InvalidOperationException("tracker");

            public void TrackMetric(string name, double value, string d1, string v1) =>
                throw new InvalidOperationException("tracker");

            public void TrackMetric(string name, double value, string d1, string v1, string d2, string v2) =>
                throw new InvalidOperationException("tracker");

            public void TrackMetric(string name, double value, string d1, string v1, string d2, string v2, string d3, string v3) =>
                throw new InvalidOperationException("tracker");
        }
    }
}
