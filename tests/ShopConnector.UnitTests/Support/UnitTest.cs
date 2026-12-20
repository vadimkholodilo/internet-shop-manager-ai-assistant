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
    protected const string Key = "unit-test-connector-key";

    private readonly List<ConnectorApp> apps = [];

    /// <summary>The settings a correctly configured connector gets.</summary>
    protected static Dictionary<string, string?> ValidSettings() => new()
    {
        ["SHOP_URL"] = ClosedPortUrl().ToString(),
        ["SHOP_READ_API_KEY"] = "unit-test-read-key",
        ["CONNECTOR_API_KEY"] = Key,
    };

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
