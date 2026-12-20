namespace ShopClient;

/// <summary>
/// A product on sale as a shop's catalog shows it to readers. Only enabled products are read. Text the shop does not
/// have is an empty string and lists are empty, never null.
/// </summary>
/// <param name="Sku">Stable key.</param>
/// <param name="Categories">Slugs of the product's enabled categories.</param>
/// <param name="Attributes">Characteristics in the shop's order.</param>
/// <param name="Price">Price in rubles.</param>
/// <param name="Quantity">Stock; 0 means out of stock (still on sale).</param>
/// <param name="Url">Absolute link to the product's storefront page.</param>
/// <param name="Images">Absolute photo links, main photo first.</param>
public sealed record ProductView(
    string Sku,
    string Name,
    string Brand,
    IReadOnlyList<string> Categories,
    string Description,
    IReadOnlyList<ProductAttribute> Attributes,
    decimal Price,
    int Quantity,
    Uri Url,
    IReadOnlyList<Uri> Images);
