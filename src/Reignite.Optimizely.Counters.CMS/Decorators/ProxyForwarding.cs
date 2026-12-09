using System.Reflection;
using System.Runtime.ExceptionServices;

namespace Reignite.Optimizely.Counters.CMS.Decorators
{
    /// <summary>
    /// The one way the Find proxies forward a call to the object they wrap.
    /// </summary>
    internal static class ProxyForwarding
    {
        /// <summary>
        /// Invokes <paramref name="method"/> on <paramref name="target"/> and unwraps the reflection
        /// layer, so the caller sees the exception the wrapped object threw - with its original stack
        /// - rather than a <see cref="TargetInvocationException"/> around it.
        /// </summary>
        internal static object? Forward(MethodInfo method, object target, object?[]? args)
        {
            try
            {
                return method.Invoke(target, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }
    }
}
