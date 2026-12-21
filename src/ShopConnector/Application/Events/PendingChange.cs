namespace ShopConnector.Application.Events;

/// <summary>A stored change waiting to be published.</summary>
/// <param name="ReceivedAt">When the connector stored it, in UTC.</param>
/// <param name="Sequence">The order it was stored in; publishing follows it.</param>
internal sealed record PendingChange(CatalogChange Change, DateTimeOffset ReceivedAt, long Sequence);
