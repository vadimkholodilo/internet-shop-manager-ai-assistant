using Microsoft.AspNetCore.Http.HttpResults;
using ShopClient;
using ShopConnector.Contract;

namespace ShopConnector.Endpoints;

/// <summary>Health without a key: the connector's status and whether the shop answers now, never catalog data (FR-009).</summary>
internal static class HealthEndpoints
{
    public const string Path = "/v1/health";

    /// <summary>How long health waits for the shop (research R8).</summary>
    public static readonly TimeSpan ShopCheckTimeout = TimeSpan.FromSeconds(2);

    public static void Map(RouteGroupBuilder v1) =>
        v1.MapGet("/health", CheckAsync)
            .AllowAnonymous()
            .WithTags("Health")
            .WithName("Health")
            .WithSummary("The connector's status and whether the shop answers. Always 200 while the connector runs.");

    private static async Task<Ok<Health>> CheckAsync(ICatalogReadingClient shop, CancellationToken cancellationToken)
    {
        try
        {
            await shop.WaitUntilReadyAsync(ShopCheckTimeout, cancellationToken);
            return TypedResults.Ok(new Health("ok", "ok"));
        }
        catch (ShopUnavailableException)
        {
            return TypedResults.Ok(new Health("degraded", "unavailable"));
        }
    }
}
