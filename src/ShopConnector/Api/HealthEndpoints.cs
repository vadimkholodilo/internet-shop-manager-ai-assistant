using Microsoft.AspNetCore.Http.HttpResults;
using ShopConnector.Api.Contract;
using ShopConnector.Application.Health;

namespace ShopConnector.Api;

/// <summary>Health without a key: the connector's status and whether the shop answers now, never catalog data (FR-009).</summary>
internal static class HealthEndpoints
{
    private const string Route = "/health";

    /// <summary>The full path, for the container health check.</summary>
    public const string Path = ApiVersion.V1 + Route;

    public static void Map(RouteGroupBuilder v1) =>
        v1.MapGet(Route, CheckAsync)
            .AllowAnonymous()
            .WithTags("Health")
            .WithName("Health")
            .WithSummary("The connector's status and whether the shop answers. Always 200 while the connector runs.");

    private static async Task<Ok<Health>> CheckAsync(CheckShop checkShop, CancellationToken cancellationToken) =>
        TypedResults.Ok(await checkShop.HandleAsync(cancellationToken) ? new Health("ok", "ok") : new Health("degraded", "unavailable"));
}
