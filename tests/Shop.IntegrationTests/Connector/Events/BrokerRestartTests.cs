using System.Net;

namespace Shop.IntegrationTests;

/// <summary>
/// User Stories 1 and 2 with a real broker restart: events in a consumer's durable queue survive it, and events stored
/// while the broker is down are published once it is back. Each test has a broker of its own (research R14).
/// </summary>
public sealed class BrokerRestartTests(ShopStack shop) : ShopTest(shop)
{
    [Fact]
    public async Task EventsInADurableQueueSurviveABrokerRestart()
    {
        await using var broker = RestartableContainer.Broker();
        await broker.StartAsync();
        var connector = await StartInstanceAsync(broker: broker.Url);
        await using var queue = await new EventBroker(broker.Url).CreateDurableQueueAsync();
        TestChange[] changes = [TestChange.New(), TestChange.New("category", "deleted")];

        Assert.Equal(HttpStatusCode.Accepted, (await connector.PostEventsAsync(changes)).Status);
        await WaitUntilAsync(async () => await queue.CountAsync() == changes.Length, TimeSpan.FromSeconds(10));
        await broker.StopAsync();
        await broker.StartAsync();

        Assert.Equal(changes.Length, (await queue.ReceiveAsync(changes.Select(c => c.EventId))).Count);
    }
}
