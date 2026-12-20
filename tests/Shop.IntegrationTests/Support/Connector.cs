using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using ShopConnector.Hosting;

namespace Shop.IntegrationTests;

/// <summary>A product as the connector returns it.</summary>
public sealed record ConnectorProduct(
    string Sku, string Name, string Brand, IReadOnlyList<string> Categories, string Description,
    IReadOnlyList<KeyValuePair<string, string>> Attributes, string PriceAmount, string Currency, int Quantity,
    string Url, IReadOnlyList<string> Images);

public sealed record ConnectorCategory(string Slug, string Name, string? Parent);

public sealed record ConnectorPage(IReadOnlyList<ConnectorProduct> Items, int Page, int PageSize, int Total);

public sealed record ConnectorHealth(string Status, string Shop);

/// <summary>The status of a connector call and either its value or the problem document.</summary>
public sealed record ConnectorResult<T>(HttpStatusCode Status, T? Value, JsonNode? Problem, string Body)
{
    /// <summary>The problem document's type, or null.</summary>
    public string? ProblemType => (Problem as JsonObject)?["type"]?.GetValue<string>();

    /// <summary>The SKU a product-not-found problem names, or null.</summary>
    public string? ProblemSku => (Problem as JsonObject)?["sku"]?.GetValue<string>();
}

/// <summary>
/// The connector, started on Kestrel against the test shop with the shop's read-only key, so every connector test also
/// proves that reads work with that key. Kestrel, not the in-memory server: it passes on the raw request target, from which
/// the connector decodes a SKU. The only place that knows the connector's paths and JSON names.
/// </summary>
public sealed class Connector : IDisposable
{
    public const string Key = "integration-test-connector-key";

    private readonly App app;
    private readonly HttpClient http;

    public Connector(Uri shopUrl, string shopReadApiKey)
    {
        app = new App(new Dictionary<string, string>
        {
            ["SHOP_URL"] = shopUrl.ToString(),
            ["SHOP_READ_API_KEY"] = shopReadApiKey,
            ["CONNECTOR_API_KEY"] = Key,
        });
        app.UseKestrel(0);
        http = app.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Key);
    }

    public Task<ConnectorResult<ConnectorPage>> ListProductsAsync(int? page = null, int? pageSize = null)
    {
        var query = string.Join('&', new[] { page is null ? null : $"page={page}", pageSize is null ? null : $"pageSize={pageSize}" }.OfType<string>());
        return GetAsync("/v1/products" + (query.Length > 0 ? "?" + query : ""), ToPage);
    }

    public async Task<IReadOnlyList<ConnectorCategory>> ListCategoriesAsync()
    {
        var result = await GetAsync("/v1/categories", node => node["items"]!.AsArray().Select(c => new ConnectorCategory(
            c!["slug"]!.GetValue<string>(), c["name"]!.GetValue<string>(), c["parent"]?.GetValue<string>())).ToList());
        Assert.True(result.Status == HttpStatusCode.OK, result.Body);
        return result.Value!;
    }

    public Task<ConnectorResult<ConnectorProduct>> GetProductAsync(string sku) =>
        GetAsync($"/v1/products/{Uri.EscapeDataString(sku)}", ToProduct);

    public Task<ConnectorResult<ConnectorHealth>> HealthAsync() =>
        GetAsync("/v1/health", node => new ConnectorHealth(node["status"]!.GetValue<string>(), node["shop"]!.GetValue<string>()));

    /// <summary>Every product on sale, read page by page with the given page size, starting at <paramref name="firstPage"/>.</summary>
    public async Task<List<ConnectorProduct>> ReadPagesAsync(int pageSize, int firstPage = 1)
    {
        var products = new List<ConnectorProduct>();
        for (var page = firstPage; ; page++)
        {
            var result = await ListProductsAsync(page, pageSize);
            Assert.True(result.Status == HttpStatusCode.OK, result.Body);
            if (result.Value!.Items.Count == 0)
            {
                return products;
            }
            products.AddRange(result.Value.Items);
        }
    }

    private static ConnectorPage ToPage(JsonNode node) => new(
        [.. node["items"]!.AsArray().Select(item => ToProduct(item!))],
        node["page"]!.GetValue<int>(), node["pageSize"]!.GetValue<int>(), node["total"]!.GetValue<int>());

    private static ConnectorProduct ToProduct(JsonNode node) => new(
        node["sku"]!.GetValue<string>(), node["name"]!.GetValue<string>(), node["brand"]!.GetValue<string>(),
        [.. node["categories"]!.AsArray().Select(c => c!.GetValue<string>())], node["description"]!.GetValue<string>(),
        [.. node["attributes"]!.AsArray().Select(a => KeyValuePair.Create(a!["name"]!.GetValue<string>(), a["value"]!.GetValue<string>()))],
        node["price"]!["amount"]!.GetValue<string>(), node["price"]!["currency"]!.GetValue<string>(), node["quantity"]!.GetValue<int>(),
        node["url"]!.GetValue<string>(), [.. node["images"]!.AsArray().Select(i => i!.GetValue<string>())]);

    private async Task<ConnectorResult<T>> GetAsync<T>(string path, Func<JsonNode, T> map)
    {
        using var response = await http.GetAsync(path);
        var text = await response.Content.ReadAsStringAsync();
        var node = text.Length > 0 ? JsonNode.Parse(text) : null;
        return response.IsSuccessStatusCode
            ? new ConnectorResult<T>(response.StatusCode, map(node!), null, text)
            : new ConnectorResult<T>(response.StatusCode, default, node, text);
    }

    public void Dispose()
    {
        http.Dispose();
        app.Dispose();
    }

    private sealed class App(IReadOnlyDictionary<string, string> settings) : WebApplicationFactory<ConnectorOptions>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            foreach (var (name, value) in settings)
            {
                builder.UseSetting(name, value);
            }
        }
    }
}
