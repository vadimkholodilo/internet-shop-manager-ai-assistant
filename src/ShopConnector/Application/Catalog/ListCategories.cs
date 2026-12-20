using ShopClient;

namespace ShopConnector.Application.Catalog;

/// <summary>All enabled categories, read from the shop now (FR-004).</summary>
internal sealed class ListCategories(ICatalogReadingClient shop)
{
    /// <exception cref="ShopUnavailableException">The shop cannot be used now.</exception>
    public Task<IReadOnlyList<CategoryView>> HandleAsync(CancellationToken cancellationToken = default) =>
        shop.ListCategoriesAsync(cancellationToken);
}
