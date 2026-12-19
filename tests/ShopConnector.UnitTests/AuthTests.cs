using System.Net;

namespace ShopConnector.UnitTests;

/// <summary>User Story 3: only key holders read the catalog; health and the contract are open; a missing key stops start-up.</summary>
public sealed class AuthTests : UnitTest
{
    [Theory]
    [MemberData(nameof(CatalogPaths))]
    public async Task AMissingWrongOrNonBearerKeyIsUnauthorized(string path)
    {
        foreach (var (key, scheme) in new (string?, string)[] { (null, "Bearer"), ("wrong-key", "Bearer"), (Key, "Basic") })
        {
            var response = await Connector.GetAsync(path, key, scheme);

            Assert.Equal(HttpStatusCode.Unauthorized, response.Status);
            Assert.EndsWith("unauthorized.md", response.Body!["type"]!.GetValue<string>());
            Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        }
    }

    [Fact]
    public async Task TheRightKeyIsAccepted()
    {
        // Past authentication the connector tries the shop, which is not there.
        var response = await Connector.GetAsync(CategoriesPath, Key);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.Status);
    }

    [Theory]
    [InlineData(HealthPath)]
    [InlineData(OpenApiPath)]
    public async Task HealthAndTheContractNeedNoKey(string path) =>
        Assert.Equal(HttpStatusCode.OK, (await Connector.GetAsync(path, key: null)).Status);

    [Theory]
    [InlineData("CONNECTOR_API_KEY", null)]
    [InlineData("CONNECTOR_API_KEY", " ")]
    [InlineData("SHOP_READ_API_KEY", null)]
    [InlineData("SHOP_READ_API_KEY", "")]
    [InlineData("SHOP_URL", null)]
    [InlineData("SHOP_URL", "not-a-url")]
    public void AMissingOrInvalidSettingStopsStartUpAndNamesIt(string name, string? value)
    {
        var settings = ValidSettings();
        settings[name] = value;

        var error = Assert.ThrowsAny<Exception>(() => Start(settings).CreateClient());

        Assert.Contains(name, Messages(error));
    }

    private static string Messages(Exception error) =>
        error.InnerException is null ? error.Message : error.Message + " " + Messages(error.InnerException);
}
