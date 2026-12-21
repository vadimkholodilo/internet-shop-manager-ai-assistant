using System.Net;

namespace Shop.IntegrationTests;

/// <summary>User Story 4: with the shop running, the connector reports itself and the shop healthy.</summary>
public sealed class ConnectorHealthTests(ShopStack shop) : ShopTest(shop)
{
    [Fact]
    public async Task WithTheShopRunningEverythingIsOk()
    {
        var health = await Connector.HealthAsync();

        Assert.Equal(HttpStatusCode.OK, health.Status);
        Assert.Equal(("ok", "ok"), (health.Value!.Status, health.Value.Shop));
    }
}
