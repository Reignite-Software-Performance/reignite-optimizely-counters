using EPiServer.Find;
#if !CMS11
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using EPiServer.Find.Connection;
#endif
#if CMS13
using System.Net.Http;
#endif

namespace Reignite.Optimizely.Counters.Tests.Infrastructure
{
    /// <summary>A document type for Find to index and search. Public, as a real site's usually are.</summary>
    public class FindDoc
    {
        public int Id { get; set; }

        public string Name { get; set; } = "";
    }

    /// <summary>
    /// A document type nothing outside this assembly can see. The proxy that re-homes a search
    /// builder is generated over <c>ITypeSearch&lt;T&gt;</c>, so an internal <c>T</c> is the case most
    /// likely to defeat it; a site's search DTOs are very often internal.
    /// </summary>
    internal class HiddenFindDoc
    {
        public int Id { get; set; }

        public string Name { get; set; } = "";
    }

    /// <summary>
    /// Builds a real <c>EPiServer.Find.Client</c> pointed at a <see cref="FindTestServer"/>.
    /// <para>
    /// The constructor is the one thing that differs by major - Find 13 takes a URL and an index,
    /// Find 14 takes options and a cache, Find 17 adds an HTTP client factory - so it is the only
    /// version-specific line in the Find tests.
    /// </para>
    /// </summary>
    public static class FindClients
    {
        public static IClient CreateReal(FindTestServer server)
        {
#if CMS11
            return new Client(server.Url, "test");
#else
            var options = Options.Create(new FindOptions { ServiceUrl = server.Url, DefaultIndex = "test" });
            var cache = new RuntimeCacheAdapter(new MemoryCache(new MemoryCacheOptions()));
#if CMS13
            return new Client(options, cache, new PlainHttpClientFactory());
#else
            return new Client(options, cache);
#endif
#endif
        }

#if CMS13
        private sealed class PlainHttpClientFactory : IHttpClientFactory
        {
            public HttpClient CreateClient(string name) => new HttpClient();
        }
#endif
    }
}
