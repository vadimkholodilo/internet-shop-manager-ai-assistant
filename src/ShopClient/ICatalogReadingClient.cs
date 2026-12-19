namespace ShopClient;

/// <summary>
/// Reading a shop's catalog as it is now: only what is on sale (enabled products and categories). Nothing is cached.
/// Besides the exceptions listed per method, any call can raise <see cref="ShopUnavailableException"/> when the shop
/// cannot be used (unreachable, timed out, credentials rejected, or an answer that is not a catalog).
/// </summary>
public interface ICatalogReadingClient : IShopClient
{
    /// <summary>All enabled categories.</summary>
    Task<IReadOnlyList<CategoryView>> ListCategoriesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// One page of the enabled products, in the shop's stable order. Products added during a full read come last;
    /// a product disabled or enabled during it can shift later pages by one.
    /// </summary>
    /// <param name="page">From 1.</param>
    /// <param name="pageSize">1 to 1000.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="page"/> is less than 1, or <paramref name="pageSize"/> is outside 1 to 1000.</exception>
    Task<ProductPage> ListProductsAsync(int page, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>The product with this SKU as it is in the shop now, or null when the shop has no such product on sale (unknown or disabled).</summary>
    /// <exception cref="ArgumentException"><paramref name="sku"/> is null or blank.</exception>
    Task<ProductView?> GetProductAsync(string sku, CancellationToken cancellationToken = default);
}
