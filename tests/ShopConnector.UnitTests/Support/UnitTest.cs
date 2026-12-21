using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;

namespace ShopConnector.UnitTests;

/// <summary>
/// Base class for the connector's unit tests: the connector in memory, pointed at a port where nothing listens, so no
/// shop is involved. Typed calls hold the paths and JSON names. What the real shop does belongs in Shop.IntegrationTests.
/// </summary>
public abstract class UnitTest : IDisposable
{
    /// <summary>A key with scope catalog:read only.</summary>
    protected const string Key = "unit-test-connector-key";

    /// <summary>A key with scope events:write only.</summary>
    protected const string EventsKey = "unit-test-events-key";

    /// <summary>A key with both scopes.</summary>
    protected const string BothKey = "unit-test-both-key";

    private readonly List<ConnectorApp> apps = [];

    /// <summary>The settings a correctly configured connector gets.</summary>
    /// <summary>
    /// The settings a correctly configured connector gets. Its database and broker are on ports where nothing listens, so
    /// storing events fails with event-store-unavailable and only rules checked before storing can be tested here.
    /// </summary>
    protected static Dictionary<string, string?> ValidSettings() => new()
    {
        ["SHOP_URL"] = ClosedPortUrl().ToString(),
        ["SHOP_READ_API_KEY"] = "unit-test-read-key",
        [KeySetting(0, "NAME")] = "catalog-reader",
        [KeySetting(0, "KEY")] = Key,
        [KeySetting(0, "SCOPES")] = "catalog:read",
        [KeySetting(1, "NAME")] = "events-sender",
        [KeySetting(1, "KEY")] = EventsKey,
        [KeySetting(1, "SCOPES")] = "events:write",
        [KeySetting(2, "NAME")] = "both",
        [KeySetting(2, "KEY")] = BothKey,
        [KeySetting(2, "SCOPES")] = "catalog:read, events:write",
        ["CONNECTOR_DB_CONNECTION_STRING"] = $"Host=127.0.0.1;Port={ClosedPortUrl().Port};Database=connector;Username=connector;Password=unit-test",
        ["CONNECTOR_BROKER_URL"] = $"amqp://connector:unit-test@127.0.0.1:{ClosedPortUrl().Port}/",
    };

    /// <summary>A key setting as configuration holds it (CONNECTOR_KEYS:0:KEY).</summary>
    protected static string KeySetting(int index, string field) => $"CONNECTOR_KEYS:{index}:{field}";

    /// <summary>The same setting as written in the environment and named in messages (CONNECTOR_KEYS__0__KEY).</summary>
    protected static string KeyVariable(int index, string field) => $"CONNECTOR_KEYS__{index}__{field}";

    /// <summary>A connector with valid settings and no shop.</summary>
    private protected ConnectorApp Connector => field ??= Start(ValidSettings());

    /// <summary>A connector with these settings (and, rarely, replaced services). Disposed with the test.</summary>
    private protected ConnectorApp Start(IReadOnlyDictionary<string, string?> settings, Action<IServiceCollection>? services = null)
    {
        var app = new ConnectorApp(settings, services);
        apps.Add(app);
        return app;
    }

    // ------------------------------------------------------------------------------- the connector's API

    protected const string ProductsPath = "/v1/products";
    protected const string CategoriesPath = "/v1/categories";
    protected const string HealthPath = "/v1/health";
    protected const string OpenApiPath = "/openapi/v1.json";

    protected static string ProductPath(string sku) => $"{ProductsPath}/{Uri.EscapeDataString(sku)}";

    protected static string ProductsPage(string? page = null, string? pageSize = null) =>
        ProductsPath + (page, pageSize) switch
        {
            (null, null) => "",
            (_, null) => $"?page={page}",
            (null, _) => $"?pageSize={pageSize}",
            _ => $"?page={page}&pageSize={pageSize}",
        };

    /// <summary>The three catalog reads, for checks that apply to each.</summary>
    public static TheoryData<string> CatalogPaths => new() { ProductsPath, CategoriesPath, ProductPath("SKU-1") };

    protected static Uri ClosedPortUrl()
    {
        using var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        return new Uri($"http://127.0.0.1:{((IPEndPoint)closed.LocalEndpoint).Port}/");
    }

    public void Dispose()
    {
        apps.ForEach(app => app.Dispose());
        GC.SuppressFinalize(this);
    }
}
