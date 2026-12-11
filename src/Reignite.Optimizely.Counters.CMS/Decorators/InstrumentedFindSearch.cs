using System;
using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.Logging;
using Reignite.Optimizely.Counters.Core;

namespace Reignite.Optimizely.Counters.CMS.Decorators
{
    /// <summary>
    /// Re-homes one of Find's fluent builders (<c>ITypeSearch&lt;T&gt;</c>, <c>IMultiSearch&lt;T&gt;</c>)
    /// onto the instrumented client, so the query it eventually executes is counted.
    /// <para>
    /// A builder reports which client it belongs to through <c>ISearch.Client</c>, and
    /// <c>GetResult()</c> executes through that client. Every further fluent step
    /// (<c>For</c>, <c>Filter</c>, <c>Take</c>, ...) constructs a new builder that copies its
    /// parent's <c>Client</c>. So answering that single property with the decorator, and forwarding
    /// everything else to the real builder, keeps the whole chain pointed at the decorator while the
    /// real builder keeps doing all of the work. Confirmed against the Find 14 assemblies:
    /// <c>SearchExtensions.GetResult</c> calls <c>ISearch.Client.Search(...)</c>, and the
    /// <c>Search</c> copy constructor calls <c>wrapped.Client</c>.
    /// </para>
    /// </summary>
    /// <remarks>
    /// Public with a public parameterless constructor for the same reason as
    /// <see cref="InstrumentedFindClient"/>: the generated proxy derives from it.
    /// </remarks>
    public class InstrumentedFindSearch : DispatchProxy
    {
        private object _inner = null!;
        private object _client = null!;

        /// <summary>Required by <see cref="DispatchProxy"/>; use <see cref="Rehome"/>.</summary>
        public InstrumentedFindSearch()
        {
        }

        /// <summary>
        /// Returns <paramref name="search"/> re-homed onto <paramref name="client"/>, or the builder
        /// unchanged if it cannot be.
        /// </summary>
        /// <param name="builderType">The builder interface the call returned, e.g. <c>ITypeSearch&lt;Page&gt;</c>.</param>
        /// <param name="search">The builder the inner client returned.</param>
        /// <param name="client">The instrumented client that should own the builder.</param>
        /// <param name="logger">Receives the reason when the builder is left alone.</param>
        internal static object? Rehome(Type builderType, object? search, object client, ILogger? logger)
        {
            if (search == null)
            {
                return null;
            }

            try
            {
                var proxy = (InstrumentedFindSearch)DispatchProxyFactory.Create(
                    builderType, typeof(InstrumentedFindSearch));

                proxy._inner = search;
                proxy._client = client;
                return proxy;
            }
            catch (Exception proxyFailure)
            {
                // A proxy cannot be generated over a builder whose type argument the generated
                // assembly cannot see - ITypeSearch<T> for an internal T, which is what a site's
                // own search DTOs very often are. The builder is a fresh object nothing else holds,
                // so it is pointed at the decorator directly instead.
                var rebindFailure = TryRebind(search, client);

                if (rebindFailure == null)
                {
                    return search;
                }

                // The query still runs - uninstrumented, but correctly. Failing it would trade a
                // missing counter for a broken search page, which is the wrong way round. Said once
                // per builder type, because the same search page will hit this on every request.
                if (Reported.TryAdd(builderType, true))
                {
                    logger?.LogWarning(
                        proxyFailure,
                        "Could not instrument the Find search builder {Builder}, so queries built from " +
                        "it will not be counted. The query itself is unaffected. Re-binding the " +
                        "builder instead also failed: {Rebind}",
                        builderType,
                        rebindFailure);
                }

                return search;
            }
        }

        /// <summary>
        /// Builder types already reported as uninstrumentable, so the warning is not repeated.
        /// Bounded by the number of distinct document types a site searches.
        /// </summary>
        private static readonly ConcurrentDictionary<Type, bool> Reported =
            new ConcurrentDictionary<Type, bool>();

        /// <summary>
        /// Points a builder at <paramref name="client"/> through its <c>Client</c> property's setter,
        /// which Find declares non-public. The fallback, not the plan: it reaches a private member,
        /// so it is only used where the public-surface proxy cannot be built, and it reports whether
        /// it worked rather than assuming so.
        /// </summary>
        /// <returns>Null when the builder was re-bound; otherwise why it was not.</returns>
        private static string? TryRebind(object search, object client)
        {
            try
            {
                var setter = search.GetType()
                    .GetProperty("Client", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    ?.GetSetMethod(nonPublic: true);

                if (setter == null)
                {
                    return search.GetType().FullName + " has no Client property setter.";
                }

                setter.Invoke(search, new[] { client });
                return null;
            }
            catch (Exception ex)
            {
                return ex.GetType().Name + ": " + ex.Message;
            }
        }

        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod == null)
            {
                throw new InvalidOperationException("DispatchProxy invoked without a target method.");
            }

            // The one member that is not forwarded. Declared on ISearch / IMultiSearch, so the
            // declaring type's name is what identifies it rather than the proxy's own interface.
            if (targetMethod.Name == "get_Client")
            {
                return _client;
            }

            return ProxyForwarding.Forward(targetMethod, _inner, args);
        }
    }
}
