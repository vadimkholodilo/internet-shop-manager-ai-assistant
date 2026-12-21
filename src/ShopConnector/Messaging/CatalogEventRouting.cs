using ShopConnector.Application.Events;

namespace ShopConnector.Messaging;

/// <summary>Where events go on the broker (research R7, contracts/catalog-events.v1.asyncapi.yaml).</summary>
internal static class CatalogEventRouting
{
    /// <summary>The durable topic exchange; its name carries the contract version.</summary>
    public const string Exchange = "catalog.events.v1";

    /// <summary><c>&lt;entityType&gt;.&lt;change&gt;</c>, so consumers bind <c>product.*</c>, <c>category.*</c> or <c>#</c>.</summary>
    public static string RoutingKey(CatalogChange change) => $"{EntityTypeName(change.EntityType)}.{ChangeName(change.Change)}";

    /// <summary>The AMQP type property: <c>catalog.&lt;entityType&gt;.&lt;change&gt;</c>.</summary>
    public static string Type(CatalogChange change) => $"catalog.{RoutingKey(change)}";

    public static string EntityTypeName(CatalogEntityType entityType) => entityType switch
    {
        CatalogEntityType.Product => "product",
        CatalogEntityType.Category => "category",
        _ => throw new ArgumentOutOfRangeException(nameof(entityType), entityType, null),
    };

    public static string ChangeName(CatalogChangeKind change) => change switch
    {
        CatalogChangeKind.Changed => "changed",
        CatalogChangeKind.Deleted => "deleted",
        _ => throw new ArgumentOutOfRangeException(nameof(change), change, null),
    };
}
