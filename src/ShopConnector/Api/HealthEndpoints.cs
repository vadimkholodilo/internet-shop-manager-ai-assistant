using Microsoft.AspNetCore.Http.HttpResults;
using ShopConnector.Api.Contract;
using ShopConnector.Application.Health;

namespace ShopConnector.Api;

/// <summary>
/// Health without a key: the connector's status and whether the shop, the event store and the broker can be used now,
/// never catalog data. Always 200 while the connector runs, so the container stays healthy while a dependency is down.
/// </summary>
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
            .WithSummary("The connector's status and whether the shop, the event store and the broker can be used. Always 200 while the connector runs.");

    private static async Task<Ok<Health>> CheckAsync(
        CheckShop checkShop, CheckEventStore checkEventStore, CheckBroker checkBroker, CancellationToken cancellationToken)
    {
        var shop = checkShop.HandleAsync(cancellationToken);
        var eventStore = checkEventStore.HandleAsync(cancellationToken);
        var broker = checkBroker.HandleAsync(cancellationToken);
        await Task.WhenAll(shop, eventStore, broker);

        var all = shop.Result && eventStore.Result && broker.Result;
        return TypedResults.Ok(new Health(all ? "ok" : "degraded", State(shop.Result), State(eventStore.Result), State(broker.Result)));
    }

    private static string State(bool usable) => usable ? "ok" : "unavailable";
}
