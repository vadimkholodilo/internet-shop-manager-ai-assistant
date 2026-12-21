using System.Text.Json.Serialization;

namespace ShopConnector.Api.Contract;

// The shop-neutral contract (contracts/shop-connector.v1.json, specs/004-shop-connector/data-model.md). Nothing here
// names a shop. Changing a field or its meaning needs /v2; adding optional fields does not.

/// <summary>A product on sale.</summary>
/// <param name="Sku">Stable key.</param>
/// <param name="Brand">Empty when the shop has none.</param>
/// <param name="Categories">Slugs of the product's enabled categories; may be empty.</param>
/// <param name="Description">Plain text; empty when none.</param>
/// <param name="Attributes">Characteristics in the shop's order; may be empty.</param>
/// <param name="Quantity">Stock; 0 means out of stock (still listed).</param>
/// <param name="Url">Absolute link to the product's storefront page.</param>
/// <param name="Images">Absolute photo links, main photo first; may be empty.</param>
public sealed record Product(
    string Sku,
    string Name,
    string Brand,
    IReadOnlyList<string> Categories,
    string Description,
    IReadOnlyList<ProductAttribute> Attributes,
    Money Price,
    int Quantity,
    string Url,
    IReadOnlyList<string> Images);

/// <summary>One characteristic of a product.</summary>
public sealed record ProductAttribute(string Name, string Value);

/// <summary>An exact amount of money.</summary>
/// <param name="Amount">Decimal with exactly two fraction digits, "." separator, no grouping ("4990.00").</param>
/// <param name="Currency">ISO 4217 code; always "RUB" for now.</param>
public sealed record Money(string Amount, string Currency);

/// <summary>An enabled category.</summary>
/// <param name="Slug">Stable key.</param>
/// <param name="Parent">Parent slug; null for a top-level category. Treat an unknown parent as top-level.</param>
public sealed record Category(string Slug, string Name, string? Parent);

/// <summary>All enabled categories.</summary>
public sealed record CategoryList(IReadOnlyList<Category> Items);

/// <summary>One page of the products on sale. Read pages 1, 2, … until <c>page * pageSize &gt;= total</c>.</summary>
/// <param name="Items">At most <c>pageSize</c> products in a stable order (the order they were added); empty past the last page.</param>
/// <param name="Total">Products on sale at the time of this request.</param>
public sealed record ProductPage(IReadOnlyList<Product> Items, int Page, int PageSize, int Total);

/// <summary>The connector's own status and whether the shop, the event store and the broker can be used.</summary>
/// <param name="Status">"ok" when all three are ok, otherwise "degraded".</param>
/// <param name="Shop">"ok" or "unavailable".</param>
/// <param name="EventStore">"ok" or "unavailable": whether reported changes can be stored now.</param>
/// <param name="Broker">"ok" or "unavailable": whether stored changes can be published now (they wait while it is not).</param>
public sealed record Health(string Status, string Shop, string EventStore, string Broker);

/// <summary>A batch of change notifications from a shop-side sender (POST /v1/events).</summary>
/// <param name="Events">1 to 100 notifications.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChangeBatch(IReadOnlyList<ChangeNotification?>? Events);

/// <summary>
/// One reported change: identifiers only, never catalog data. Every field is required; they are nullable here only so
/// the connector can name each missing one itself.
/// </summary>
/// <param name="EventId">The sender's id of this notification, 1 to 100 characters, unique within the batch; a stored id is a repeat.</param>
/// <param name="EntityType">"product" or "category".</param>
/// <param name="EntityId">The product's SKU or the category's slug, 1 to 255 characters.</param>
/// <param name="Change">"changed" (also for a new entity) or "deleted".</param>
/// <param name="OccurredAt">When the change happened: an ISO 8601 timestamp with "Z" or an offset.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChangeNotification(string? EventId, string? EntityType, string? EntityId, string? Change, string? OccurredAt);

/// <summary>What happened to a batch: stored + repeats equals the batch size.</summary>
/// <param name="Stored">Notifications stored now; they will be published.</param>
/// <param name="Repeats">Notifications whose event id was already stored; not stored or published again.</param>
public sealed record ChangeBatchResult(int Stored, int Repeats);

// Source-generated, camelCase: reflection-based serialization is off. string is listed for the problem documents' extensions.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Product))]
[JsonSerializable(typeof(CategoryList))]
[JsonSerializable(typeof(ProductPage))]
[JsonSerializable(typeof(Health))]
[JsonSerializable(typeof(ChangeBatch))]
[JsonSerializable(typeof(ChangeBatchResult))]
[JsonSerializable(typeof(string))]
internal sealed partial class ConnectorJsonContext : JsonSerializerContext;
