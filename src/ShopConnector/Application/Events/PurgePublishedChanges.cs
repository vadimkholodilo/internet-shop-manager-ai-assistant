namespace ShopConnector.Application.Events;

/// <summary>
/// Deletes changes published more than 7 days ago (FR-007), which also ends their deduplication. Changes not published
/// yet are never deleted, however old.
/// </summary>
internal sealed class PurgePublishedChanges(ICatalogChangeOutbox outbox, TimeProvider clock)
{
    /// <summary>How long a published change is kept, and so how long a repeat of it is recognized.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    /// <returns>How many changes were deleted.</returns>
    /// <exception cref="EventStoreUnavailableException">The store cannot be used now.</exception>
    public Task<int> HandleAsync(CancellationToken cancellationToken = default) =>
        outbox.PurgePublishedBeforeAsync(clock.GetUtcNow() - Retention, cancellationToken);
}
