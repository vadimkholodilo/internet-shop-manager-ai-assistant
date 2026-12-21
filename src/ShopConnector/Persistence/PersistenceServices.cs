using Microsoft.EntityFrameworkCore;
using ShopConnector.Application.Events;

namespace ShopConnector.Persistence;

/// <summary>The outbound adapter for the connector's own database: EF Core on PostgreSQL.</summary>
internal static class PersistenceServices
{
    /// <param name="connectionString">The database's connection string, resolved when a context is first created.</param>
    public static IServiceCollection AddConnectorPersistence(this IServiceCollection services, Func<IServiceProvider, string> connectionString)
    {
        services.AddDbContextPool<ConnectorDbContext>((provider, options) =>
            options.UseNpgsql(EventStoreConnection.WithDefaults(connectionString(provider))));
        services.AddSingleton<EventStoreReadiness>();
        services.AddScoped<ICatalogChangeOutbox, EfCatalogChangeOutbox>();
        return services;
    }
}
