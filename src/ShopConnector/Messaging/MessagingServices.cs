using ShopConnector.Application.Events;

namespace ShopConnector.Messaging;

/// <summary>The outbound adapter for the consumers' broker: RabbitMQ.</summary>
internal static class MessagingServices
{
    /// <param name="brokerUrl">The broker's AMQP address, resolved when the publisher is first used.</param>
    public static IServiceCollection AddConnectorMessaging(this IServiceCollection services, Func<IServiceProvider, Uri> brokerUrl) => services
        .AddSingleton<ICatalogEventPublisher>(provider =>
            new RabbitMqCatalogEventPublisher(brokerUrl(provider), provider.GetRequiredService<ILogger<RabbitMqCatalogEventPublisher>>()));
}
