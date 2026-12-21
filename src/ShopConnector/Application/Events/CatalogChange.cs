namespace ShopConnector.Application.Events;

/// <summary>
/// One reported change: an entity of the catalog changed or was deleted. Identifiers only, never catalog data; consumers
/// re-read the entity through the catalog reads (spec FR-001).
/// </summary>
/// <param name="EventId">The sender's id of this notification, used to drop repeats.</param>
/// <param name="EntityId">The SKU for a product, the slug for a category.</param>
/// <param name="OccurredAt">When the change happened at the sender, in UTC.</param>
internal sealed record CatalogChange(string EventId, CatalogEntityType EntityType, string EntityId, CatalogChangeKind Change, DateTimeOffset OccurredAt)
{
    public DateTimeOffset OccurredAt { get; init; } = OccurredAt.ToUniversalTime();
}
