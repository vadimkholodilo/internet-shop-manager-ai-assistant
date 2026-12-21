namespace ShopConnector.Messaging;

/// <summary>The outbound adapter for the consumers' broker: RabbitMQ.</summary>
internal static class MessagingServices
{
    public static IServiceCollection AddConnectorMessaging(this IServiceCollection services) => services;
}
