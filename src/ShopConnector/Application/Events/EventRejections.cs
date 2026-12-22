namespace ShopConnector.Application.Events;

/// <summary>
/// How many times in a row the broker refused each pending event, kept for the life of the process: the count decides
/// when an event is skipped (<see cref="PublishPendingChanges"/>). A restart starts the counts again, which only delays
/// a skip.
/// </summary>
internal sealed class EventRejections
{
    private readonly Dictionary<string, int> counts = new(StringComparer.Ordinal);
    private readonly Lock sync = new();

    /// <returns>How many times in a row this event has been refused, this time included.</returns>
    public int Record(string eventId)
    {
        lock (sync)
        {
            var count = counts.GetValueOrDefault(eventId) + 1;
            counts[eventId] = count;
            return count;
        }
    }

    /// <summary>The event was published or skipped; its count is no longer needed.</summary>
    public void Forget(string eventId)
    {
        lock (sync)
        {
            counts.Remove(eventId);
        }
    }
}
