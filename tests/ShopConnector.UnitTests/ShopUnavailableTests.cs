using System.Diagnostics;
using System.Net;

namespace ShopConnector.UnitTests;

/// <summary>
/// User Story 2: a shop that cannot be reached gives shop-unavailable with a retry hint and no data, quickly (SC-004).
/// The connector points at a closed port: a real failure, no stand-in for the shop. A shop that hangs is the library's
/// timeout, tested in ShopClient.UnitTests (research R8).
/// </summary>
public sealed class ShopUnavailableTests : UnitTest
{
    [Theory]
    [MemberData(nameof(CatalogPaths))]
    public async Task EveryCatalogReadAnswersShopUnavailableWithinFifteenSeconds(string path)
    {
        var clock = Stopwatch.StartNew();

        var response = await Connector.GetAsync(path, Key);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"took {clock.Elapsed}");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.Status);
        Assert.EndsWith("shop-unavailable.md", response.Body!["type"]!.GetValue<string>());
        Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter?.Delta);
        Assert.Null(response.Body["items"]);
        Assert.Null(response.Body["sku"]);
    }
}
