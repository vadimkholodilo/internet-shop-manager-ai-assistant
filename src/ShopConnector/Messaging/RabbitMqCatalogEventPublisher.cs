using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using ShopConnector.Application.Events;

namespace ShopConnector.Messaging;

/// <summary>
/// Publishes events to RabbitMQ with publisher confirms (research R7, R8). The connection is opened on first use and,
/// after any failure, dropped and opened again on the next call: the publisher's loop owns recovery, so the connector
/// starts and runs without a broker (FR-013).
/// </summary>
internal sealed class RabbitMqCatalogEventPublisher(Uri brokerUrl, ILogger<RabbitMqCatalogEventPublisher> logger)
    : ICatalogEventPublisher, IAsyncDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ReachableTimeout = TimeSpan.FromSeconds(2);

    // A connection whose broker stopped answering without closing it is noticed after about two missed heartbeats, so
    // health reports the broker unavailable within seconds instead of the default minute or two.
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim gate = new(1, 1);
    private IConnection? connection;
    private IChannel? channel;

    public async Task PublishAsync(PendingChange change, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(ConfirmTimeout);
            var open = await OpenAsync(limit.Token);
            var properties = new BasicProperties
            {
                Persistent = true,
                ContentType = "application/json",
                MessageId = change.Change.EventId,
                Type = CatalogEventRouting.Type(change.Change),
                Timestamp = new AmqpTimestamp(change.ReceivedAt.ToUnixTimeSeconds()),
            };
            // With confirmation tracking, this completes when the broker confirmed and throws when it refused.
            await open.BasicPublishAsync(CatalogEventRouting.Exchange, CatalogEventRouting.RoutingKey(change.Change), mandatory: false,
                properties, CatalogEventMessage.From(change).ToUtf8Json(), limit.Token);
        }
        catch (PublishException e) when (!e.IsReturn && !cancellationToken.IsCancellationRequested)
        {
            // A negative confirm: the broker is fine and the channel stays usable; only this event was refused.
            throw new EventRejectedException($"The broker refused event {change.Change.EventId}.", e);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            await DropAsync();
            throw new EventBrokerUnavailableException("The broker did not take the event.", e);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<bool> IsReachableAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(ReachableTimeout);
            await OpenAsync(limit.Token);
            return true;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            await DropAsync();
            return false;
        }
        finally
        {
            gate.Release();
        }
    }

    // The exchange is declared on every new connection; declaring is idempotent, so the broker may have been reset.
    private async Task<IChannel> OpenAsync(CancellationToken cancellationToken)
    {
        if (channel is { IsOpen: true } && connection is { IsOpen: true })
        {
            return channel;
        }

        await DropAsync();
        var factory = new ConnectionFactory
        {
            Uri = brokerUrl,
            RequestedConnectionTimeout = ConnectTimeout,
            RequestedHeartbeat = Heartbeat,
            AutomaticRecoveryEnabled = false,
            TopologyRecoveryEnabled = false,
            ClientProvidedName = "shop-connector",
        };
        connection = await factory.CreateConnectionAsync(cancellationToken);
        channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), cancellationToken);
        await channel.ExchangeDeclareAsync(CatalogEventRouting.Exchange, ExchangeType.Topic, durable: true, autoDelete: false,
            cancellationToken: cancellationToken);
        logger.LogInformation("Connected to the broker");
        return channel;
    }

    private async Task DropAsync()
    {
        try
        {
            if (channel is not null)
            {
                await channel.DisposeAsync();
            }
            if (connection is not null)
            {
                await connection.DisposeAsync();
            }
        }
        catch (Exception e)
        {
            logger.LogDebug(e, "Closing a broken broker connection failed");
        }
        finally
        {
            channel = null;
            connection = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DropAsync();
        gate.Dispose();
    }
}
