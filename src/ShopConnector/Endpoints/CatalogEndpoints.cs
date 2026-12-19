using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using ShopClient;
using ShopConnector.Contract;

namespace ShopConnector.Endpoints;

/// <summary>The catalog reads. Each goes to the shop now (FR-004); a shop that cannot answer becomes shop-unavailable.</summary>
internal static class CatalogEndpoints
{
    public static void Map(RouteGroupBuilder v1)
    {
        var catalog = v1.MapGroup("").WithTags("Catalog");

        catalog.MapGet("/categories", ListCategoriesAsync)
            .WithName("ListCategories")
            .WithSummary("All enabled categories, in one response.")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        catalog.MapGet("/products", ListProductsAsync)
            .WithName("ListProducts")
            .WithSummary("Products on sale, page by page, in the order they were added to the shop.")
            .WithDescription("Read pages 1, 2, … until page * pageSize >= total. A product removed or re-enabled during a full read can make one product missing or appear twice in that read; match products by sku.")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        catalog.MapGet("/products/{sku}", GetProductAsync)
            .WithName("GetProduct")
            .WithSummary("One product on sale, read from the shop now. Use it before quoting a price.")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<Ok<CategoryList>> ListCategoriesAsync(ICatalogReadingClient shop, CancellationToken cancellationToken)
    {
        var categories = await shop.ListCategoriesAsync(cancellationToken);
        return TypedResults.Ok(new CategoryList([.. categories.Select(category => category.ToContract())]));
    }

    private static async Task<Results<Ok<Contract.ProductPage>, ValidationProblem>> ListProductsAsync(
        ICatalogReadingClient shop,
        [FromQuery(Name = Paging.PageParameter)] string? page,
        [FromQuery(Name = Paging.PageSizeParameter)] string? pageSize,
        CancellationToken cancellationToken)
    {
        var (pageNumber, size, errors) = Paging.Parse(page, pageSize);
        if (errors.Count > 0)
        {
            return Problems.InvalidRequest(errors);
        }

        var result = await shop.ListProductsAsync(pageNumber, size, cancellationToken);
        return TypedResults.Ok(new Contract.ProductPage([.. result.Items.Select(item => item.ToContract())], pageNumber, size, result.Total));
    }

    private static async Task<Results<Ok<Product>, ProblemHttpResult>> GetProductAsync(
        ICatalogReadingClient shop, HttpContext context, string sku, CancellationToken cancellationToken)
    {
        sku = SkuAsSent(context, sku);

        // No product has a blank SKU; the shop is not asked.
        if (string.IsNullOrWhiteSpace(sku))
        {
            return Problems.ProductNotFound(sku);
        }

        var product = await shop.GetProductAsync(sku, cancellationToken);
        return product is null ? Problems.ProductNotFound(sku) : TypedResults.Ok(product.ToContract());
    }

    /// <summary>
    /// The SKU decoded once from the path as the consumer sent it. The route value cannot be used as is: the server
    /// decodes every escape except %2F, so "A%2FB" there may be the SKU "A/B" or the SKU "A%2FB" (sent as A%252FB).
    /// </summary>
    private static string SkuAsSent(HttpContext context, string routeValue)
    {
        var target = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (string.IsNullOrEmpty(target))
        {
            return routeValue.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase);
        }

        // The SKU is the last segment; a "/" inside it is still %2F here.
        var path = target.Split('?', 2)[0].TrimEnd('/');
        return Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
    }
}
