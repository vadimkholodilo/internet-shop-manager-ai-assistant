namespace ShopConnector.Application.Events;

/// <summary>What happened to the entity. A new entity is reported as changed.</summary>
internal enum CatalogChangeKind
{
    Changed,
    Deleted,
}
