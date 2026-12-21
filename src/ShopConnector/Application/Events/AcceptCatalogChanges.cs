namespace ShopConnector.Application.Events;

/// <summary>
/// Accepts a batch of reported changes: stores the new ones for publishing and counts the repeats (research R1, R5).
/// Never calls the shop or the broker (FR-008), so neither being down affects senders.
/// </summary>
internal sealed class AcceptCatalogChanges(ICatalogChangeOutbox outbox, TimeProvider clock)
{
    /// <exception cref="EventStoreUnavailableException">The store cannot be used now; nothing was stored.</exception>
    public async Task<AcceptResult> HandleAsync(IReadOnlyList<CatalogChange> changes, CancellationToken cancellationToken = default)
    {
        var (stored, repeats) = await outbox.AddNewAsync(changes, clock.GetUtcNow(), cancellationToken);
        return AcceptResult.Accepted(stored, repeats);
    }
}
