using ShopClient;

namespace ShopConnector.Application.Catalog;

/// <summary>One page of the products on sale, read from the shop now, in the order they were added (FR-004).</summary>
internal sealed class ListProducts(ICatalogReadingClient shop)
{
    /// <param name="page">From 1.</param>
    /// <param name="pageSize">From 1; the caller sets its own upper limit within the library's.</param>
    /// <exception cref="ShopUnavailableException">The shop cannot be used now.</exception>
    public Task<ProductPage> HandleAsync(int page, int pageSize, CancellationToken cancellationToken = default) =>
        shop.ListProductsAsync(page, pageSize, cancellationToken);
}
