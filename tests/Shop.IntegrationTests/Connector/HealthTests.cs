using System.Diagnostics;
using System.Net;

namespace Shop.IntegrationTests;

/// <summary>
/// User Story 4 (specs 004, 005): health reports the shop, the event store and the broker, says which one is down, and
/// still answers 200 within 5 seconds (FR-014).
/// </summary>
public sealed class ConnectorHealthTests(ShopStack shop) : ShopTest(shop)
{
    [Fact]
    public async Task WithEverythingRunningEverythingIsOk()
    {
        var health = await Connector.HealthAsync();

        Assert.Equal(HttpStatusCode.OK, health.Status);
        Assert.Equal(new ConnectorHealth("ok", "ok", "ok", "ok"), health.Value);
    }

    [Fact]
    public async Task WithTheBrokerDownHealthSaysSo()
    {
        var connector = await StartInstanceAsync(broker: UnreachableBroker());

        var health = await TimedHealthAsync(connector);

        Assert.Equal(new ConnectorHealth("degraded", "ok", "ok", "unavailable"), health);
    }

    [Fact]
    public async Task WithTheDatabaseDownHealthSaysSo()
    {
        var connector = await StartInstanceAsync(database: UnreachableDatabase(), waitForEventStore: false);

        var health = await TimedHealthAsync(connector);

        Assert.Equal(new ConnectorHealth("degraded", "ok", "unavailable", "ok"), health);
    }

    private static async Task<ConnectorHealth> TimedHealthAsync(Connector connector)
    {
        var clock = Stopwatch.StartNew();
        var health = await connector.HealthAsync();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");
        Assert.Equal(HttpStatusCode.OK, health.Status);
        return health.Value!;
    }
}
