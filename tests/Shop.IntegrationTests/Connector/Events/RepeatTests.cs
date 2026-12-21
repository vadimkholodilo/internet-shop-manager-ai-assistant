using System.Net;

namespace Shop.IntegrationTests;

/// <summary>User Story 1: a repeated notification is dropped, so consumers receive each change once (FR-004, SC-002).</summary>
public sealed class RepeatTests(ShopStack shop) : ShopTest(shop)
{
    [Fact]
    public async Task ARepeatedBatchIsCountedAsRepeatsAndDeliveredOnce()
    {
        await using var queue = await Broker.CreateQueueAsync();
        TestChange[] changes = [TestChange.New(), TestChange.New("category")];

        var first = await Sender.PostEventsAsync(changes);
        var second = await Sender.PostEventsAsync(changes);

        Assert.Equal(new ConnectorBatchResult(2, 0), first.Value);
        Assert.Equal(new ConnectorBatchResult(0, 2), second.Value);
        var ids = changes.Select(c => c.EventId).ToList();
        Assert.Equal(2, (await queue.ReceiveAsync(ids)).Count);
        await queue.AssertNoneOfAsync(ids);
    }

    [Fact]
    public async Task AStoredEventIdWithOtherContentIsARepeatAndTheFirstContentIsKept()
    {
        await using var queue = await Broker.CreateQueueAsync();
        var original = TestChange.New("product", "changed");
        var reused = original with { EntityId = "OTHER-" + original.EntityId, Change = "deleted" };

        await Sender.PostEventsAsync([original]);
        var result = await Sender.PostEventsAsync([reused, TestChange.New()]);

        Assert.Equal(new ConnectorBatchResult(1, 1), result.Value);
        var delivered = Assert.Single(await queue.ReceiveAsync([original.EventId]));
        Assert.Equal((original.EntityId, original.Change), (delivered.EntityId, delivered.Change));
        await queue.AssertNoneOfAsync([original.EventId]);
    }

    [Fact]
    public async Task ConcurrentIdenticalBatchesStoreEachEventOnce()
    {
        await using var queue = await Broker.CreateQueueAsync();
        var changes = Enumerable.Range(0, 20).Select(_ => TestChange.New()).ToList();

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Sender.PostEventsAsync(changes)));

        Assert.All(results, r => Assert.True(r.Status == HttpStatusCode.Accepted, r.Body));
        Assert.Equal(changes.Count, results.Sum(r => r.Value!.Stored));
        Assert.All(results, r => Assert.Equal(changes.Count, r.Value!.Stored + r.Value.Repeats));
        var ids = changes.Select(c => c.EventId).ToList();
        Assert.Equal(changes.Count, (await queue.ReceiveAsync(ids)).Count);
        await queue.AssertNoneOfAsync(ids);
    }

    [Fact]
    public async Task TheSameEntityUnderTwoEventIdsGivesTwoEvents()
    {
        await using var queue = await Broker.CreateQueueAsync();
        var first = TestChange.New("product", "changed");
        var second = TestChange.New("product", "changed", entityId: first.EntityId);

        var result = await Sender.PostEventsAsync([first, second]);

        Assert.Equal(new ConnectorBatchResult(2, 0), result.Value);
        Assert.Equal(2, (await queue.ReceiveAsync([first.EventId, second.EventId])).Count);
    }
}
