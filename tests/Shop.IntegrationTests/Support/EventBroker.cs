using System.Text.Json.Nodes;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Shop.IntegrationTests;

/// <summary>One event as a consumer receives it: the routing key, the AMQP properties and the JSON body.</summary>
public sealed record ReceivedEvent(
    string RoutingKey, string? MessageId, string? Type, string? ContentType, bool Persistent, long TimestampSeconds, JsonObject Body)
{
    // The body's JSON names, for tests to read through.

    public string? EventId => Field("eventId");

    public string? EntityType => Field("entityType");

    public string? EntityId => Field("entityId");

    public string? Change => Field("change");

    public string? OccurredAt => Field("occurredAt");

    public string? ReceivedAt => Field("receivedAt");

    private string? Field(string name) => Body[name]?.GetValue<string>();
}

/// <summary>
/// A consumer of the connector's events on a broker, as a later service would be: it binds its own queue to the
/// connector's exchange. The only place that knows the exchange name, the routing keys and the AMQP property names.
/// </summary>
public sealed class EventBroker(Uri url)
{
    private const string Exchange = "catalog.events.v1";

    /// <summary>The binding key of one entity type's events, for example <c>product.*</c>.</summary>
    public static string EntityBinding(string entityType) => entityType + ".*";

    /// <summary>The routing key the connector uses for a change.</summary>
    public static string RoutingKey(string entityType, string change) => $"{entityType}.{change}";

    /// <summary>The AMQP type the connector sets for a change.</summary>
    public static string Type(string entityType, string change) => $"catalog.{entityType}.{change}";

    /// <summary>A queue of this test only, gone when the test ends; bound with "#" (everything) unless another key is given.</summary>
    public async Task<TestQueue> CreateQueueAsync(string bindingKey = "#")
    {
        var connection = await ConnectAsync(url);
        var channel = await connection.CreateChannelAsync();
        await DeclareExchangeAsync(channel);
        var queue = await channel.QueueDeclareAsync("", durable: false, exclusive: true, autoDelete: true);
        await channel.QueueBindAsync(queue.QueueName, Exchange, bindingKey);
        return new TestQueue(url, queue.QueueName, connection, channel);
    }

    /// <summary>
    /// A durable quorum queue, as the documentation recommends to consumers: its events survive a broker restart. It is
    /// read through new connections, so it can be read again after a restart.
    /// </summary>
    public async Task<TestQueue> CreateDurableQueueAsync(string bindingKey = "#")
    {
        var name = "it-durable-" + Guid.NewGuid().ToString("N");
        await using var connection = await ConnectAsync(url);
        await using var channel = await connection.CreateChannelAsync();
        await DeclareExchangeAsync(channel);
        await channel.QueueDeclareAsync(name, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-queue-type"] = "quorum" });
        await channel.QueueBindAsync(name, Exchange, bindingKey);
        return new TestQueue(url, name, null, null);
    }

    /// <summary>
    /// A queue that refuses every event (maximum length 0, overflow reject-publish), bound with "#": the broker answers
    /// each publish with a negative confirm while it stays reachable. Gone when the test ends.
    /// </summary>
    public async Task<TestQueue> CreateRefusingQueueAsync()
    {
        var connection = await ConnectAsync(url);
        var channel = await connection.CreateChannelAsync();
        await DeclareExchangeAsync(channel);
        var queue = await channel.QueueDeclareAsync("", durable: false, exclusive: true, autoDelete: true,
            arguments: new Dictionary<string, object?> { ["x-max-length"] = 0, ["x-overflow"] = "reject-publish" });
        await channel.QueueBindAsync(queue.QueueName, Exchange, "#");
        return new TestQueue(url, queue.QueueName, connection, channel);
    }

    // The same settings as the connector's declaration, so whichever comes first creates it and the other agrees.
    private static Task DeclareExchangeAsync(IChannel channel) =>
        channel.ExchangeDeclareAsync(Exchange, ExchangeType.Topic, durable: true, autoDelete: false);

    internal static Task<IConnection> ConnectAsync(Uri url) =>
        new ConnectionFactory { Uri = url, AutomaticRecoveryEnabled = false }.CreateConnectionAsync();
}

/// <summary>A test's queue on the broker. Disposing it deletes a durable queue and closes an exclusive one.</summary>
public sealed class TestQueue(Uri url, string name, IConnection? connection, IChannel? channel) : IAsyncDisposable
{
    /// <summary>
    /// Waits until every one of these events arrived and returns them in the order received, with any repeat of them
    /// that arrived meanwhile. Other events (from earlier tests on the shared broker) are skipped.
    /// </summary>
    public async Task<IReadOnlyList<ReceivedEvent>> ReceiveAsync(IEnumerable<string> eventIds, TimeSpan? timeout = null)
    {
        var expected = eventIds.ToHashSet(StringComparer.Ordinal);
        var received = new List<ReceivedEvent>();
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (!expected.SetEquals(received.Select(e => e.EventId!)))
        {
            var next = await TryTakeAsync();
            if (next is not null)
            {
                if (expected.Contains(next.EventId ?? ""))
                {
                    received.Add(next);
                }
                continue;
            }
            Assert.True(DateTime.UtcNow < deadline,
                $"Received {received.Select(e => e.EventId).Distinct().Count()} of {expected.Count} events in time.");
            await Task.Delay(50);
        }
        return received;
    }

    /// <summary>Waits <paramref name="wait"/> and fails if any of these events arrived (again) meanwhile.</summary>
    public async Task AssertNoneOfAsync(IEnumerable<string> eventIds, TimeSpan? wait = null)
    {
        var unexpected = eventIds.ToHashSet(StringComparer.Ordinal);
        var deadline = DateTime.UtcNow + (wait ?? TimeSpan.FromSeconds(1));
        while (DateTime.UtcNow < deadline)
        {
            var next = await TryTakeAsync();
            if (next is null)
            {
                await Task.Delay(50);
                continue;
            }
            Assert.False(unexpected.Contains(next.EventId ?? ""), $"An unexpected event arrived: {next.Body.ToJsonString()}");
        }
    }

    /// <summary>How many events wait in the queue now.</summary>
    public async Task<uint> CountAsync() =>
        await WithChannelAsync(async c => (await c.QueueDeclarePassiveAsync(name)).MessageCount);

    private Task<ReceivedEvent?> TryTakeAsync() => WithChannelAsync(async c =>
    {
        var message = await c.BasicGetAsync(name, autoAck: true);
        if (message is null)
        {
            return null;
        }
        var properties = message.BasicProperties;
        return new ReceivedEvent(
            message.RoutingKey, properties.MessageId, properties.Type, properties.ContentType, properties.Persistent,
            properties.Timestamp.UnixTime, JsonNode.Parse(message.Body.Span)!.AsObject());
    });

    // An exclusive queue lives on its own connection; a durable one is read through a new one each time, so a broker
    // restart between calls does not matter.
    private async Task<T> WithChannelAsync<T>(Func<IChannel, Task<T>> action)
    {
        if (channel is not null)
        {
            return await action(channel);
        }
        await using var fresh = await EventBroker.ConnectAsync(url);
        await using var freshChannel = await fresh.CreateChannelAsync();
        return await action(freshChannel);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (channel is null)
            {
                await WithChannelAsync(async c => await c.QueueDeleteAsync(name));
            }
            else
            {
                await channel.DisposeAsync();
                await connection!.DisposeAsync();
            }
        }
        catch (Exception e) when (e is BrokerUnreachableException or OperationInterruptedException or AlreadyClosedException)
        {
            // The broker of this test is already gone.
        }
    }
}
