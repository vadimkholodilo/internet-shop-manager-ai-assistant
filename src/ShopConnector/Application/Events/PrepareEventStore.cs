namespace ShopConnector.Application.Events;

/// <summary>
/// Prepares the store of changes (creates or updates its schema) so changes can be accepted and published (research R4).
/// Safe to repeat; a store that is down is reported, never waited for, so start-up never depends on it (FR-013).
/// </summary>
internal sealed class PrepareEventStore(ICatalogChangeOutbox outbox)
{
    /// <exception cref="EventStoreUnavailableException">The store cannot be reached or prepared now.</exception>
    public Task HandleAsync(CancellationToken cancellationToken = default) => outbox.PrepareAsync(cancellationToken);

    /// <summary>Completes when the store needs preparing again (its schema was lost while the connector ran).</summary>
    public Task WaitUntilNeededAsync(CancellationToken cancellationToken = default) => outbox.WaitUntilUnpreparedAsync(cancellationToken);
}
