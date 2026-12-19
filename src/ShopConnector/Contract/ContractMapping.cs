using System.Globalization;
using ShopClient;

namespace ShopConnector.Contract;

/// <summary>From the library's read types to the contract. The only place that decides how a value looks on the wire.</summary>
internal static class ContractMapping
{
    public const string Currency = "RUB";

    public static Product ToContract(this ProductView product) => new(
        product.Sku,
        product.Name,
        product.Brand ?? "",
        product.Categories ?? [],
        product.Description ?? "",
        [.. (product.Attributes ?? []).Select(a => new ProductAttribute(a.Name, a.Value))],
        ToMoney(product.Price),
        product.Quantity,
        product.Url.AbsoluteUri,
        [.. (product.Images ?? []).Select(image => image.AbsoluteUri)]);

    public static Category ToContract(this CategoryView category) => new(category.Slug, category.Name, category.Parent);

    /// <summary>Two fraction digits, "." separator, no grouping: "4990.00".</summary>
    public static Money ToMoney(decimal amount) =>
        new(decimal.Round(amount, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture), Currency);
}
