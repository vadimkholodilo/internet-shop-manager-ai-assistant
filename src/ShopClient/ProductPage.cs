namespace ShopClient;

/// <summary>One page of the products on sale.</summary>
/// <param name="Items">The page's products, in the shop's stable order (the order they were added); empty past the last page.</param>
/// <param name="Total">How many products are on sale at the time of the request.</param>
public sealed record ProductPage(IReadOnlyList<ProductView> Items, int Total);
