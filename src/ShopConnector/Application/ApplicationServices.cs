using Microsoft.Extensions.DependencyInjection;
using ShopConnector.Application.Catalog;
using ShopConnector.Application.Events;
using ShopConnector.Application.Health;

namespace ShopConnector.Application;

/// <summary>Registers the use cases. Each adapter (HTTP, the workers) calls these, never the shop directly.</summary>
internal static class ApplicationServices
{
    public static IServiceCollection AddConnectorApplication(this IServiceCollection services) => services
        .AddSingleton<ListCategories>()
        .AddSingleton<ListProducts>()
        .AddSingleton<GetProduct>()
        .AddSingleton<CheckShop>()
        // Scoped: they use the outbox, whose database context lives for one request or one run of a worker.
        .AddScoped<PrepareEventStore>()
        .AddScoped<AcceptCatalogChanges>()
        .AddScoped<PublishPendingChanges>()
        .AddScoped<PurgePublishedChanges>()
        .AddScoped<CheckEventStore>()
        .AddSingleton<CheckBroker>()
        .AddSingleton<EventRejections>();
}
