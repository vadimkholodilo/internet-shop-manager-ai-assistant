using ShopConnector.Application.Events;

namespace ShopConnector.Persistence;

/// <summary>A row of <c>outbox_events</c>: one stored change, pending until it is published (data-model.md).</summary>
internal sealed class OutboxEvent
{
    public required string EventId { get; init; }

    /// <summary>Set by the database; the publishing order.</summary>
    public long Sequence { get; init; }

    public required CatalogEntityType EntityType { get; init; }

    public required string EntityId { get; init; }

    public required CatalogChangeKind Change { get; init; }

    public required DateTimeOffset OccurredAt { get; init; }

    public required DateTimeOffset ReceivedAt { get; init; }

    /// <summary>Null while pending.</summary>
    public DateTimeOffset? PublishedAt { get; init; }
}
