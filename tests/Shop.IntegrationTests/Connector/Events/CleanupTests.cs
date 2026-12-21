using Microsoft.Extensions.Time.Testing;

namespace Shop.IntegrationTests;

/// <summary>
/// FR-007, research R11: published notifications are deleted 7 days after publishing, which also ends their
/// deduplication; pending ones are never deleted. The connector's clock is a fake moved forward by the test (the
/// clean-up runs every hour of that clock); the database and the broker are real.
/// </summary>
public sealed class CleanupTests(ShopStack shop) : ShopTest(shop)
{
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task PublishedNotificationsAreDeletedSevenDaysAfterPublishing()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var database = await NewConnectorDatabaseAsync();
        var connector = await StartInstanceAsync(database: database, clock: clock);
        await using var queue = await Broker.CreateQueueAsync();
        TestChange[] changes = [TestChange.New(), TestChange.New("category")];
        var ids = changes.Select(c => c.EventId).ToList();
        await connector.PostEventsAsync(changes);
        await queue.ReceiveAsync(ids);

        clock.Advance(TimeSpan.FromDays(7) - TimeSpan.FromMinutes(1));
        await Task.Delay(Settle);

        Assert.Equal(ids.Order(), await StoredEventIdsAsync(ids, database));
        Assert.Equal(new ConnectorBatchResult(0, 2), (await connector.PostEventsAsync(changes)).Value);

        clock.Advance(TimeSpan.FromHours(1));

        await WaitUntilAsync(async () => (await StoredEventIdsAsync(ids, database)).Count == 0, TimeSpan.FromSeconds(5), "the clean-up");
        Assert.Equal(new ConnectorBatchResult(2, 0), (await connector.PostEventsAsync(changes)).Value);
    }

    [Fact]
    public async Task PendingNotificationsAreNeverDeleted()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var database = await NewConnectorDatabaseAsync();
        var connector = await StartInstanceAsync(database: database, broker: UnreachableBroker(), clock: clock);
        TestChange[] changes = [TestChange.New()];
        await connector.PostEventsAsync(changes);

        clock.Advance(TimeSpan.FromDays(30));
        await Task.Delay(Settle);

        Assert.Equal([changes[0].EventId], await StoredEventIdsAsync([changes[0].EventId], database));
    }
}
