namespace ShopConnector.Application.Events;

/// <summary>
/// Durable storage of reported changes until they are published, and the index that drops repeats (research R1, R5).
/// Every method throws <see cref="EventStoreUnavailableException"/> when the store cannot be reached, is slower than its
/// limits, or is not prepared yet.
/// </summary>
internal interface ICatalogChangeOutbox
{
    /// <summary>
    /// Creates or updates the store's schema; safe to repeat. Until it has succeeded once, every other method except
    /// <see cref="IsReachableAsync"/> throws <see cref="EventStoreUnavailableException"/>.
    /// </summary>
    Task PrepareAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Completes when the store is not prepared: at once before <see cref="PrepareAsync"/> has succeeded, otherwise when
    /// its schema is found missing (the database was recreated), so it can be prepared again.
    /// </summary>
    Task WaitUntilUnpreparedAsync(CancellationToken cancellationToken = default);

    /// <summary>Stores the changes whose event ids are not stored yet, all or none.</summary>
    /// <returns>How many were stored now, and how many were already stored (repeats).</returns>
    Task<(int Stored, int Repeats)> AddNewAsync(IReadOnlyList<CatalogChange> changes, DateTimeOffset receivedAt, CancellationToken cancellationToken = default);

    /// <summary>Up to <paramref name="max"/> changes not published yet, oldest first.</summary>
    Task<IReadOnlyList<PendingChange>> TakePendingAsync(int max, CancellationToken cancellationToken = default);

    /// <summary>Records that these changes were published, so they are not published again.</summary>
    Task MarkPublishedAsync(IReadOnlyCollection<string> eventIds, DateTimeOffset publishedAt, CancellationToken cancellationToken = default);

    /// <summary>Deletes changes published before <paramref name="cutoff"/>; changes not published yet are never deleted.</summary>
    /// <returns>How many were deleted.</returns>
    Task<int> PurgePublishedBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default);

    /// <summary>Whether the store can be used now: prepared and answering. Never throws for an unreachable store.</summary>
    Task<bool> IsReachableAsync(CancellationToken cancellationToken = default);
}
