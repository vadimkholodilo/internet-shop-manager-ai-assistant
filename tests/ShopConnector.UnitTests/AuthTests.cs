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
            Assert.EndsWith("unauthorized.md", response.ProblemType);
            Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
        }
    }

    /// <summary>The second key holds both scopes, configured with spaces around the comma.</summary>
    [Theory]
    [InlineData(Key)]
    [InlineData(BothKey)]
    public async Task AKeyWithTheCatalogScopeIsAccepted(string key)
    {
        // Past authentication the connector tries the shop, which is not there.
        var response = await Connector.GetAsync(CategoriesPath, key);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.Status);
    }

    [Theory]
    [InlineData(HealthPath)]
    [InlineData(OpenApiPath)]
    public async Task HealthAndTheContractNeedNoKey(string path) =>
        Assert.Equal(HttpStatusCode.OK, (await Connector.GetAsync(path, key: null)).Status);

    public static TheoryData<string, string?, string> EachInvalidSetting => new()
    {
        { "SHOP_READ_API_KEY", null, "SHOP_READ_API_KEY" },
        { "SHOP_READ_API_KEY", "", "SHOP_READ_API_KEY" },
        { "SHOP_URL", null, "SHOP_URL" },
        { "SHOP_URL", "not-a-url", "SHOP_URL" },
        { KeySetting(0, "KEY"), " ", KeyVariable(0, "KEY") },
        { KeySetting(0, "KEY"), "has a space", KeyVariable(0, "KEY") },
        { KeySetting(0, "NAME"), "", KeyVariable(0, "NAME") },
        { KeySetting(1, "KEY"), Key, KeyVariable(1, "KEY") },
        { KeySetting(0, "SCOPES"), "", KeyVariable(0, "SCOPES") },
        { KeySetting(0, "SCOPES"), " , ", KeyVariable(0, "SCOPES") },
        { KeySetting(0, "SCOPES"), "catalog:write", KeyVariable(0, "SCOPES") },
        { "CONNECTOR_DB_CONNECTION_STRING", null, "CONNECTOR_DB_CONNECTION_STRING" },
        { "CONNECTOR_DB_CONNECTION_STRING", "not a connection string", "CONNECTOR_DB_CONNECTION_STRING" },
        { "CONNECTOR_BROKER_URL", null, "CONNECTOR_BROKER_URL" },
        { "CONNECTOR_BROKER_URL", "http://rabbitmq:5672/", "CONNECTOR_BROKER_URL" },
    };

    [Theory]
    [MemberData(nameof(EachInvalidSetting))]
    public void AMissingOrInvalidSettingStopsStartUpAndNamesIt(string setting, string? value, string variable)
    {
        var settings = ValidSettings();
        settings[setting] = value;

        var error = Assert.ThrowsAny<Exception>(() => Start(settings).CreateClient());

        Assert.Contains(variable, Messages(error));
        Assert.All(new[] { Key, EventsKey, BothKey }, key => Assert.DoesNotContain(key, Messages(error)));
    }

    [Fact]
    public void WithoutAnyKeyStartUpStops()
    {
        var settings = ValidSettings();
        foreach (var setting in settings.Keys.Where(name => name.StartsWith(KeySetting(0, "")[..^3], StringComparison.Ordinal)).ToList())
        {
            settings.Remove(setting);
        }

        var error = Assert.ThrowsAny<Exception>(() => Start(settings).CreateClient());

        Assert.Contains(KeyVariable(0, "KEY"), Messages(error));
    }

    private static string Messages(Exception error) =>
        error.InnerException is null ? error.Message : error.Message + " " + Messages(error.InnerException);
}
