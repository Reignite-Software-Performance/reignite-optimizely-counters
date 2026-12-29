namespace Reignite.Optimizely.Counters.Core.Telemetry
{
    /// <summary>
    /// An additional, read-only consumer of every counter value the library publishes. Services of
    /// this type that are registered in the container are added to the composite tracker next to the
    /// EventCounter and Meter trackers, so a tap sees exactly the values those two see.
    /// </summary>
    /// <remarks>
    /// A tap must be cheap, thread-safe and must never throw: it runs on the thread that recorded the
    /// measurement. It exists so a separate package (the DXP telemetry contributor) can observe the
    /// counters without this library depending on that package, and without a second recording path.
    /// </remarks>
    public interface IMetricTap : IMetricTracker
    {
    }
}
