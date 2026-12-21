namespace ShopConnector.Application.Events;

/// <summary>
/// Publishes the oldest stored changes, in the order they were stored, and records which were confirmed (research R6).
/// A change is marked published only after the broker confirmed it, so none is lost; a crash between the two repeats
/// it, which the contract allows (at-least-once).
/// </summary>
internal sealed class PublishPendingChanges(ICatalogChangeOutbox outbox, ICatalogEventPublisher publisher, TimeProvider clock)
{
    /// <summary>How many changes one run takes.</summary>
    public const int BatchSize = 100;

    /// <returns>How many changes were published.</returns>
    /// <exception cref="EventBrokerUnavailableException">The broker stopped taking events; those confirmed before are marked.</exception>
    /// <exception cref="EventStoreUnavailableException">The store cannot be used now.</exception>
    public async Task<int> HandleAsync(CancellationToken cancellationToken = default)
    {
        var pending = await outbox.TakePendingAsync(BatchSize, cancellationToken);
        var published = new List<string>(pending.Count);
        try
        {
            foreach (var change in pending)
            {
                await publisher.PublishAsync(change, cancellationToken);
                published.Add(change.Change.EventId);
            }
        }
        finally
        {
            // Also after a failure: the ones the broker confirmed are not published again. The first failure stops the
            // run, so the order is kept.
            if (published.Count > 0)
            {
                await outbox.MarkPublishedAsync(published, clock.GetUtcNow(), CancellationToken.None);
            }
        }
        return published.Count;
    }
}
