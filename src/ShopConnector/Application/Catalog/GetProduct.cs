using ShopClient;

namespace ShopConnector.Application.Catalog;

/// <summary>One product on sale as it is in the shop now (FR-004), for quoting a current price.</summary>
internal sealed class GetProduct(ICatalogReadingClient shop)
{
    /// <returns>The product, or null when no product with this SKU is on sale.</returns>
    /// <exception cref="ShopUnavailableException">The shop cannot be used now.</exception>
    public async Task<ProductView?> HandleAsync(string sku, CancellationToken cancellationToken = default)
    {
        // No product has a blank SKU; the shop is not asked.
        if (string.IsNullOrWhiteSpace(sku))
        {
            return null;
        }

        return await shop.GetProductAsync(sku, cancellationToken);
    }
}
