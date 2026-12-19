using System.Text.Json.Serialization;

namespace ShopClient.OpenCart;

internal sealed record CategoryRequest(string Name, string? Parent);

internal sealed record ProductRequest(
    string Name,
    string Category,
    string Brand,
    string Description,
    IReadOnlyDictionary<string, string> Attributes,
    decimal Price,
    int Quantity);

/// <summary>The fields of an item representation the client needs; ids are the shop's numeric ids.</summary>
internal sealed record ItemResponse(long Id, bool? Created);

internal sealed record ErrorResponse(string? Error);

// Read side (spec 004). Fields the shop may leave out are nullable and mapped to empty values by the client.
internal sealed record CategoryResponse(string? Slug, string? Name, string? ParentSlug, bool Enabled);

internal sealed record CategoryListResponse(IReadOnlyList<CategoryResponse>? Items, int Total);

internal sealed record AttributeResponse(string? Name, string? Value);

internal sealed record ProductResponse(
    string? Sku,
    string? Name,
    string? Brand,
    string? Description,
    IReadOnlyList<string>? CategorySlugs,
    IReadOnlyList<AttributeResponse>? AttributeList,
    decimal Price,
    int Quantity,
    string? Url,
    IReadOnlyList<string>? ImageUrls,
    bool Enabled);

internal sealed record ProductListResponse(IReadOnlyList<ProductResponse>? Items, int Total);

// Source-generated serializer: no reflection, so consumers stay Native AOT compatible.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(CategoryRequest))]
[JsonSerializable(typeof(ProductRequest))]
[JsonSerializable(typeof(ItemResponse))]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(CategoryListResponse))]
[JsonSerializable(typeof(ProductListResponse))]
[JsonSerializable(typeof(ProductResponse))]
internal sealed partial class OpenCartJsonContext : JsonSerializerContext;
