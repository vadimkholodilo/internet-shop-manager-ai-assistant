namespace ShopConnector.Worker;

/// <summary>The background inbound adapters: they run use cases on their own schedule, in the same host as the API.</summary>
internal static class WorkerServices
{
    public static IServiceCollection AddConnectorWorker(this IServiceCollection services) => services
        .AddHostedService<EventStoreSetupService>()
        .AddHostedService<OutboxPublisherService>();
}
