using System.Diagnostics;
using System.Net;

namespace ShopConnector.UnitTests;

/// <summary>User Story 4: health answers even when the shop does not, and says so (FR-009).</summary>
public sealed class HealthTests : UnitTest
{
    [Fact]
    public async Task WithoutAShopHealthReportsTheConnectorRunningAndTheShopUnavailable()
    {
        var clock = Stopwatch.StartNew();

        var response = await Connector.GetAsync(HealthPath, key: null);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");
        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Equal(("degraded", "unavailable"), (response.Body!["status"]!.GetValue<string>(), response.Body["shop"]!.GetValue<string>()));
    }
}
