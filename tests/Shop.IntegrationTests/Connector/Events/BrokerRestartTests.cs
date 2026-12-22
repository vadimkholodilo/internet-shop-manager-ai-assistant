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

    [Fact]
    public async Task EventsStoredWhileTheBrokerIsDownArePublishedInOrderWhenItIsBack()
    {
        await using var broker = RestartableContainer.Broker();
        await broker.StartAsync();
        var connector = await StartInstanceAsync(broker: broker.Url);
        await using var queue = await new EventBroker(broker.Url).CreateDurableQueueAsync();
        var changes = Enumerable.Range(0, 5).Select(i => TestChange.New(i % 2 == 0 ? "product" : "category")).ToList();

        await broker.StopAsync();
        Assert.Equal(HttpStatusCode.Accepted, (await connector.PostEventsAsync(changes)).Status);
        await broker.StartAsync();

        var received = await queue.ReceiveAsync(changes.Select(c => c.EventId), TimeSpan.FromSeconds(30));
        Assert.Equal(changes.Select(c => c.EventId), received.Select(e => e.EventId));
    }

    [Fact]
    public async Task AnEventTheBrokerKeepsRefusingIsSkippedSoLaterEventsAreNotHeldUp()
    {
        await using var broker = RestartableContainer.Broker();
        await broker.StartAsync();
        var connector = await StartInstanceAsync(broker: broker.Url);
        var refusing = await new EventBroker(broker.Url).CreateRefusingQueueAsync();
        var refused = TestChange.New();

        Assert.Equal(HttpStatusCode.Accepted, (await connector.PostEventsAsync([refused])).Status);
        // Refused five times with the back-off of 1, 2, 5 and 5 s, then skipped (marked done) and logged as an error.
        await WaitUntilAsync(async () => (await PublishedEventIdsAsync([refused.EventId], connector)).Count == 1,
            TimeSpan.FromSeconds(30), "the refused event being skipped");
        Assert.Equal("ok", (await connector.HealthAsync()).Value!.Broker);

        // With the refusing queue gone, the next event is delivered at once.
        await refusing.DisposeAsync();
        await using var queue = await new EventBroker(broker.Url).CreateQueueAsync();
        var next = TestChange.New();
        Assert.Equal(HttpStatusCode.Accepted, (await connector.PostEventsAsync([next])).Status);
        Assert.Single(await queue.ReceiveAsync([next.EventId]));
    }

    private Task<IReadOnlyList<string>> PublishedEventIdsAsync(IEnumerable<string> eventIds, Connector connector) =>
        Stack.ExecuteConnectorSqlAsync("SELECT event_id FROM outbox_events WHERE event_id = ANY(@ids) AND published_at IS NOT NULL",
            connector.Settings.DbConnectionString, ("ids", eventIds.ToArray()));
}
