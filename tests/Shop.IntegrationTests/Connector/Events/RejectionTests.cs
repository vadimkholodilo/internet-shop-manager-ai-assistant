using System.Net;

namespace Shop.IntegrationTests;

/// <summary>
/// User Story 3: invalid batches and senders without the right key are refused, and nothing of theirs is stored or
/// delivered (SC-007). Which fields an invalid batch names is checked once, in the unit tests.
/// </summary>
public sealed class RejectionTests(ShopStack shop) : ShopTest(shop)
{
    [Fact]
    public async Task AnInvalidBatchIsRefusedWholeAndNothingOfItIsStoredOrDelivered()
    {
        await using var queue = await Broker.CreateQueueAsync();
        TestChange[] changes = [TestChange.New(), TestChange.New() with { EntityType = "order" }, TestChange.New() with { EntityId = "" }];
        var ids = changes.Select(c => c.EventId).ToList();

        var result = await Sender.PostEventsAsync(changes);

        Assert.Equal(HttpStatusCode.BadRequest, result.Status);
        Assert.Empty(await StoredEventIdsAsync(ids));
        await queue.AssertNoneOfAsync(ids);
    }

    [Fact]
    public async Task ABodyOverTheLimitIsRefusedAsTooLargeAndNothingIsStored()
    {
        var change = TestChange.New();
        // A valid batch padded with spaces past 256 KB: only the size is wrong.
        var body = "{\"events\":[{" + $"\"eventId\":\"{change.EventId}\",\"entityType\":\"product\",\"entityId\":\"{change.EntityId}\","
            + $"\"change\":\"changed\",\"occurredAt\":\"{change.OccurredAt}\"" + "}]" + new string(' ', 300 * 1024) + "}";

        var result = await Sender.PostEventsRawAsync(body);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, result.Status);
        Assert.Empty(await StoredEventIdsAsync([change.EventId]));
    }

    public static TheoryData<string?, HttpStatusCode, string?> EachSenderWithoutTheEventsScope => new()
    {
        { null, HttpStatusCode.Unauthorized, null },
        { Connector.UnknownKey, HttpStatusCode.Unauthorized, null },
        { Connector.CatalogKey, HttpStatusCode.Forbidden, "events:write" },
    };

    [Theory]
    [MemberData(nameof(EachSenderWithoutTheEventsScope))]
    public async Task ASenderWithoutTheEventsScopeIsRefusedAndNothingIsStored(string? key, HttpStatusCode status, string? scope)
    {
        using var sender = Connector.As(key);
        var change = TestChange.New();

        var result = await sender.PostEventsAsync([change]);

        Assert.Equal(status, result.Status);
        Assert.Equal(scope, result.ProblemScope);
        Assert.Empty(await StoredEventIdsAsync([change.EventId]));
    }

    [Fact]
    public async Task TheEventsKeyCannotReadTheCatalog()
    {
        var result = await Sender.TryListCategoriesAsync();

        Assert.Equal(HttpStatusCode.Forbidden, result.Status);
        Assert.Equal("catalog:read", result.ProblemScope);
    }

    [Fact]
    public async Task AKeyWithBothScopesReadsAndReports()
    {
        using var both = Connector.As(Connector.BothKey);

        Assert.Equal(HttpStatusCode.OK, (await both.TryListCategoriesAsync()).Status);
        Assert.Equal(HttpStatusCode.Accepted, (await both.PostEventsAsync([TestChange.New()])).Status);
    }
}
