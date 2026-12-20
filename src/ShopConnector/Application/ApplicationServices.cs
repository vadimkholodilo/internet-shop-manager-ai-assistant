using Microsoft.Extensions.DependencyInjection;
using ShopConnector.Application.Catalog;
using ShopConnector.Application.Health;

namespace ShopConnector.Application;

/// <summary>Registers the use cases. Each adapter (HTTP now, a worker later) calls these, never the shop directly.</summary>
internal static class ApplicationServices
{
    public static IServiceCollection AddConnectorApplication(this IServiceCollection services) => services
        .AddSingleton<ListCategories>()
        .AddSingleton<ListProducts>()
        .AddSingleton<GetProduct>()
        .AddSingleton<CheckShop>();
}
