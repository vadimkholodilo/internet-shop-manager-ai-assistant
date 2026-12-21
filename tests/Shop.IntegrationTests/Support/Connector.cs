using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ShopConnector.Hosting;

namespace Shop.IntegrationTests;

/// <summary>A product as the connector returns it.</summary>
public sealed record ConnectorProduct(
    string Sku, string Name, string Brand, IReadOnlyList<string> Categories, string Description,
    IReadOnlyList<KeyValuePair<string, string>> Attributes, string PriceAmount, string Currency, int Quantity,
    string Url, IReadOnlyList<string> Images);

public sealed record ConnectorCategory(string Slug, string Name, string? Parent);

public sealed record ConnectorPage(IReadOnlyList<ConnectorProduct> Items, int Page, int PageSize, int Total);

/// <param name="EventStore">"ok" or "unavailable"; null before the connector reports it.</param>
/// <param name="Broker">"ok" or "unavailable"; null before the connector reports it.</param>
public sealed record ConnectorHealth(string Status, string Shop, string? EventStore = null, string? Broker = null);

/// <summary>What the connector answered to a batch of change notifications.</summary>
public sealed record ConnectorBatchResult(int Stored, int Repeats);

/// <summary>
/// One change notification as a sender writes it; every field is text so tests can send invalid values too.
/// </summary>
public sealed record TestChange(string EventId, string EntityType, string EntityId, string Change, string OccurredAt)
{
    /// <summary>A valid notification with a unique event id (and a unique entity id unless one is given).</summary>
    public static TestChange New(string entityType = "product", string change = "changed", string? entityId = null, string? occurredAt = null) =>
        new("it-" + Guid.NewGuid().ToString("N"), entityType, entityId ?? "E-" + Guid.NewGuid().ToString("N")[..8], change,
            occurredAt ?? DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture));
}

/// <summary>The status of a connector call and either its value or the problem document.</summary>
public sealed record ConnectorResult<T>(HttpStatusCode Status, T? Value, JsonNode? Problem, string Body, TimeSpan? RetryAfter = null)
{
    /// <summary>The problem document's type, or null.</summary>
    public string? ProblemType => (Problem as JsonObject)?["type"]?.GetValue<string>();

    /// <summary>The SKU a product-not-found problem names, or null.</summary>
    public string? ProblemSku => (Problem as JsonObject)?["sku"]?.GetValue<string>();

    /// <summary>The scope a forbidden problem names, or null.</summary>
    public string? ProblemScope => (Problem as JsonObject)?["scope"]?.GetValue<string>();

    /// <summary>The fields an invalid-request problem names, in order.</summary>
    public IReadOnlyList<string> ProblemErrors => [.. ((Problem as JsonObject)?["errors"]?.AsObject() ?? []).Select(e => e.Key).Order()];
}

/// <summary>How a connector is configured: the shop, its own database and the broker, and optionally a clock.</summary>
public sealed record ConnectorSettings(Uri ShopUrl, string ShopReadApiKey, string DbConnectionString, Uri BrokerUrl, TimeProvider? Clock = null);

/// <summary>
/// The connector, started on Kestrel against the test shop with the shop's read-only key, so every connector test also
/// proves that reads work with that key. Kestrel, not the in-memory server: it passes on the raw request target, from which
/// the connector decodes a SKU. The only place that knows the connector's paths, setting names and JSON names.
/// It is configured with three keys (catalog:read, events:write, both); a connector object sends one of them, and
/// <see cref="As"/> gives the same running connector with another.
/// </summary>
public sealed class Connector : IDisposable
{
    /// <summary>Scope catalog:read.</summary>
    public const string CatalogKey = "integration-test-connector-key";

    /// <summary>Scope events:write.</summary>
    public const string EventsKey = "integration-test-events-key";

    /// <summary>Both scopes.</summary>
    public const string BothKey = "integration-test-both-key";

    /// <summary>A key the connector does not know.</summary>
    public const string UnknownKey = "integration-test-unknown-key";

    private const string EventsPath = "/v1/events";

    private readonly App app;
    private readonly HttpClient http;
    private readonly bool ownsApp;

    /// <param name="key">The key sent as the bearer token; null sends none. By default the one that may do everything.</param>
    public Connector(ConnectorSettings settings, string? key = BothKey)
    {
        app = new App(new Dictionary<string, string>
        {
            ["SHOP_URL"] = settings.ShopUrl.ToString(),
            ["SHOP_READ_API_KEY"] = settings.ShopReadApiKey,
            ["CONNECTOR_KEYS:0:NAME"] = "catalog-reader",
            ["CONNECTOR_KEYS:0:KEY"] = CatalogKey,
            ["CONNECTOR_KEYS:0:SCOPES"] = "catalog:read",
            ["CONNECTOR_KEYS:1:NAME"] = "events-sender",
            ["CONNECTOR_KEYS:1:KEY"] = EventsKey,
            ["CONNECTOR_KEYS:1:SCOPES"] = "events:write",
            ["CONNECTOR_KEYS:2:NAME"] = "both",
            ["CONNECTOR_KEYS:2:KEY"] = BothKey,
            ["CONNECTOR_KEYS:2:SCOPES"] = "catalog:read,events:write",
            ["CONNECTOR_DB_CONNECTION_STRING"] = settings.DbConnectionString,
            ["CONNECTOR_BROKER_URL"] = settings.BrokerUrl.ToString(),
        }, settings.Clock);
        app.UseKestrel(0);
        http = NewClient(app, key);
        ownsApp = true;
        Settings = settings;
    }

    private Connector(Connector running, string? key)
    {
        app = running.app;
        http = NewClient(app, key);
        Settings = running.Settings;
    }

    /// <summary>How this connector was configured; a restarted instance reuses these.</summary>
    public ConnectorSettings Settings { get; }

    /// <summary>The same running connector, called with another key (null: no key). Disposing it leaves the connector running.</summary>
    public Connector As(string? key) => new(this, key);

    /// <summary>Reports changes; the answer's stored/repeats or the problem.</summary>
    public Task<ConnectorResult<ConnectorBatchResult>> PostEventsAsync(IEnumerable<TestChange> changes)
    {
        var body = new JsonObject
        {
            ["events"] = new JsonArray([.. changes.Select(change => (JsonNode)new JsonObject
            {
                ["eventId"] = change.EventId,
                ["entityType"] = change.EntityType,
                ["entityId"] = change.EntityId,
                ["change"] = change.Change,
                ["occurredAt"] = change.OccurredAt,
            })]),
        };
        return PostEventsRawAsync(body.ToJsonString());
    }

    /// <summary>Posts any text as the body of a batch, for malformed requests.</summary>
    public async Task<ConnectorResult<ConnectorBatchResult>> PostEventsRawAsync(string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(EventsPath, content);
        return await ResultAsync(response, node => new ConnectorBatchResult(node["stored"]!.GetValue<int>(), node["repeats"]!.GetValue<int>()));
    }

    /// <summary>
    /// Waits until health reports the event store usable (reachable and its schema prepared), so a test's first batch
    /// is not refused because the connector has only just started.
    /// </summary>
    public async Task WaitUntilAcceptingEventsAsync(TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        while (true)
        {
            var health = await HealthAsync();
            if (health.Value?.EventStore == "ok")
            {
                return;
            }
            Assert.True(DateTime.UtcNow < deadline, $"The connector did not report its event store ready: {health.Body}");
            await Task.Delay(100);
        }
    }

    public Task<ConnectorResult<ConnectorPage>> ListProductsAsync(int? page = null, int? pageSize = null)
    {
        var query = string.Join('&', new[] { page is null ? null : $"page={page}", pageSize is null ? null : $"pageSize={pageSize}" }.OfType<string>());
        return GetAsync("/v1/products" + (query.Length > 0 ? "?" + query : ""), ToPage);
    }

    public async Task<IReadOnlyList<ConnectorCategory>> ListCategoriesAsync()
    {
        var result = await TryListCategoriesAsync();
        Assert.True(result.Status == HttpStatusCode.OK, result.Body);
        return result.Value!;
    }

    /// <summary>The categories or the problem, for tests of refusals.</summary>
    public Task<ConnectorResult<IReadOnlyList<ConnectorCategory>>> TryListCategoriesAsync() =>
        GetAsync<IReadOnlyList<ConnectorCategory>>("/v1/categories", node => [.. node["items"]!.AsArray().Select(c => new ConnectorCategory(
            c!["slug"]!.GetValue<string>(), c["name"]!.GetValue<string>(), c["parent"]?.GetValue<string>()))]);

    public Task<ConnectorResult<ConnectorProduct>> GetProductAsync(string sku) =>
        GetAsync($"/v1/products/{Uri.EscapeDataString(sku)}", ToProduct);

    public Task<ConnectorResult<ConnectorHealth>> HealthAsync() =>
        GetAsync("/v1/health", node => new ConnectorHealth(
            node["status"]!.GetValue<string>(), node["shop"]!.GetValue<string>(),
            node["eventStore"]?.GetValue<string>(), node["broker"]?.GetValue<string>()));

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
        return await ResultAsync(response, map);
    }

    private static async Task<ConnectorResult<T>> ResultAsync<T>(HttpResponseMessage response, Func<JsonNode, T> map)
    {
        var text = await response.Content.ReadAsStringAsync();
        JsonNode? node = null;
        try
        {
            node = text.Length > 0 ? JsonNode.Parse(text) : null;
        }
        catch (System.Text.Json.JsonException)
        {
            // Not JSON (a server limit's plain answer); the text is kept.
        }
        var retryAfter = response.Headers.RetryAfter?.Delta;
        return response.IsSuccessStatusCode
            ? new ConnectorResult<T>(response.StatusCode, map(node!), null, text, retryAfter)
            : new ConnectorResult<T>(response.StatusCode, default, node, text, retryAfter);
    }

    private static HttpClient NewClient(App app, string? key)
    {
        var client = app.CreateClient();
        if (key is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        return client;
    }

    public void Dispose()
    {
        http.Dispose();
        if (ownsApp)
        {
            app.Dispose();
        }
    }

    private sealed class App(IReadOnlyDictionary<string, string> settings, TimeProvider? clock) : WebApplicationFactory<ConnectorOptions>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            foreach (var (name, value) in settings)
            {
                builder.UseSetting(name, value);
            }
            if (clock is not null)
            {
                builder.ConfigureTestServices(services => services.AddSingleton(clock));
            }
        }
    }
}
