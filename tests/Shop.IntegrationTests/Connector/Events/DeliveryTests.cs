using System.Diagnostics;
using System.Net;

namespace Shop.IntegrationTests;

/// <summary>User Story 1: a shop-side sender reports changes and every subscribed consumer receives them, unchanged.</summary>
public sealed class DeliveryTests(ShopStack shop) : ShopTest(shop)
{
    [Fact]
    public async Task EachKindOfChangeReachesAConsumerWithItsFieldsAndProperties()
    {
        await using var queue = await Broker.CreateQueueAsync();
        TestChange[] changes =
        [
            TestChange.New("product", "changed", occurredAt: "2026-12-20T10:15:00+03:00"),
            TestChange.New("product", "deleted"),
            TestChange.New("category", "changed"),
            TestChange.New("category", "deleted", entityId: "A/B?c=1&d#e%"),
        ];

        var result = await Sender.PostEventsAsync(changes);

        Assert.True(result.Status == HttpStatusCode.Accepted, result.Body);
        Assert.Equal(new ConnectorBatchResult(4, 0), result.Value);
        var received = await queue.ReceiveAsync(changes.Select(c => c.EventId), TimeSpan.FromSeconds(2));
        Assert.Equal(4, received.Count);
        foreach (var change in changes)
        {
            var delivered = Assert.Single(received, e => e.EventId == change.EventId);
            Assert.Equal((change.EntityType, change.EntityId, change.Change), (delivered.EntityType, delivered.EntityId, delivered.Change));
            Assert.EndsWith("Z", delivered.OccurredAt);
            Assert.Equal(DateTimeOffset.Parse(change.OccurredAt), DateTimeOffset.Parse(delivered.OccurredAt!));
            Assert.EndsWith("Z", delivered.ReceivedAt);
            Assert.Equal(DateTimeOffset.Parse(delivered.ReceivedAt!).ToUnixTimeSeconds(), delivered.TimestampSeconds);
            Assert.Equal(EventBroker.RoutingKey(change.EntityType, change.Change), delivered.RoutingKey);
            Assert.Equal(EventBroker.Type(change.EntityType, change.Change), delivered.Type);
            Assert.Equal(change.EventId, delivered.MessageId);
            Assert.True(delivered.Persistent);
            Assert.Equal("application/json", delivered.ContentType);
        }
    }

    [Fact]
    public async Task AFullBatchIsConfirmedWithinASecond()
    {
        var changes = Enumerable.Range(0, 100).Select(_ => TestChange.New()).ToList();
        await Sender.PostEventsAsync([TestChange.New()]); // the first request of a connection pays for its set-up
        var clock = Stopwatch.StartNew();

        var result = await Sender.PostEventsAsync(changes);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"took {clock.Elapsed}");
        Assert.Equal(new ConnectorBatchResult(100, 0), result.Value);
    }

    [Fact]
    public async Task AConsumerBoundToOneEntityTypeReceivesOnlyThatType()
    {
        await using var products = await Broker.CreateQueueAsync(EventBroker.EntityBinding("product"));
        var product = TestChange.New("product");
        var category = TestChange.New("category");

        await Sender.PostEventsAsync([product, category]);

        await products.ReceiveAsync([product.EventId]);
        await products.AssertNoneOfAsync([category.EventId]);
    }

    [Fact]
    public async Task ReportingChangesNeverCallsTheShop()
    {
        var withoutShop = await StartInstanceAsync(shopUrl: UnreachableAddress());
        await using var queue = await Broker.CreateQueueAsync();
        var change = TestChange.New();

        var result = await withoutShop.PostEventsAsync([change]);

        Assert.Equal(HttpStatusCode.Accepted, result.Status);
        await queue.ReceiveAsync([change.EventId]);
    }
}
