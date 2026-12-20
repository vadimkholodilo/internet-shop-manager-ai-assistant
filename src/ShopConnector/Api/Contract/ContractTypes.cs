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

/// <summary>The connector's own status and whether the shop answers.</summary>
/// <param name="Status">"ok", or "degraded" when the shop does not answer.</param>
/// <param name="Shop">"ok" or "unavailable".</param>
public sealed record Health(string Status, string Shop);

// Source-generated, camelCase: no reflection (Native AOT). string is listed for the problem documents' extensions.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Product))]
[JsonSerializable(typeof(CategoryList))]
[JsonSerializable(typeof(ProductPage))]
[JsonSerializable(typeof(Health))]
[JsonSerializable(typeof(string))]
internal sealed partial class ConnectorJsonContext : JsonSerializerContext;
