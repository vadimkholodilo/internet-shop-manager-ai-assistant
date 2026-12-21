using System.Net;
using System.Net.Sockets;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using ShopClient;

namespace Shop.IntegrationTests;

/// <summary>What a run of the loader printed and returned.</summary>
public sealed record LoaderRun(long ExitCode, string Output, string Error);

/// <summary>
/// Base class for integration tests: tests against the real shop, started once for all of them (see <see cref="ShopStack"/>).
/// It hands out the typed <see cref="CatalogApi"/> and <see cref="Storefront"/> and runs the loader, so a test reads as
/// what it checks and a change to the catalog contract is made in the helpers, not in every test.
/// Tests share one shop, so each one creates its own categories and products with the unique names from this class.
/// </summary>
[Collection("shop")]
public abstract class ShopTest(ShopStack stack) : IDisposable
{
    private readonly List<IDisposable> disposables = [];

    protected CatalogApi Api => stack.Api;

    /// <summary>The connector in memory, reading the test shop with the read-only key.</summary>
    protected Connector Connector => stack.Connector;

    /// <summary>The stack itself, for the few tests that start containers of their own.</summary>
    protected ShopStack Stack => stack;

    protected Storefront Storefront => stack.Storefront;

    protected static string NewSlug() => "t-" + Unique();

    protected static string NewSku() => "T-" + Unique().ToUpperInvariant();

    private static string Unique() => Guid.NewGuid().ToString("N")[..8];

    protected Task<ShopCategory> NewCategoryAsync() => Api.UpsertCategoryAsync(NewSlug(), "Для проверок");

    /// <summary>A product with a new SKU in a new category, unless a category is given.</summary>
    protected async Task<ShopProduct> NewProductAsync(string? categorySlug = null) =>
        await Api.UpsertProductAsync(NewSku(), new ProductSpec(categorySlug ?? (await NewCategoryAsync()).Slug));

    // Preparing data the catalog API cannot create: the API has no way to disable an item or to put a product in a
    // second category, and none is added just for tests (the assistant must never get a write path to the catalog).
    // These are the only database writes in the tests (constitution Principle II, test exception), and only for items
    // the test created.

    /// <summary>Disables a product the test created, as a manager would in the admin area.</summary>
    protected async Task DisableProductAsync(string sku) =>
        await stack.ExecuteSqlAsync($"UPDATE oc_product SET status = 0 WHERE product_id = {(await Api.GetProductAsync(sku)).Id}");

    /// <summary>Disables a category the test created, as a manager would in the admin area.</summary>
    protected async Task DisableCategoryAsync(string slug) =>
        await stack.ExecuteSqlAsync($"UPDATE oc_category SET status = 0 WHERE category_id = {(await Api.GetCategoryAsync(slug)).Id}");

    /// <summary>
    /// Removes the SEO keyword (the slug) of a top-level category the test created, as a manager could by creating a
    /// category in the admin area without one.
    /// </summary>
    protected async Task RemoveTopLevelCategoryKeywordAsync(string slug) =>
        await stack.ExecuteSqlAsync($"DELETE FROM oc_seo_url WHERE `key` = 'path' AND `value` = '{(await Api.GetCategoryAsync(slug)).Id}'");

    /// <summary>Puts a product the test created into one more category, as a manager could in the admin area.</summary>
    protected async Task AddProductToCategoryAsync(string sku, string slug)
    {
        var productId = (await Api.GetProductAsync(sku)).Id;
        var categoryId = (await Api.GetCategoryAsync(slug)).Id;
        await stack.ExecuteSqlAsync($"INSERT IGNORE INTO oc_product_to_category (product_id, category_id) VALUES ({productId}, {categoryId})");
    }

    /// <summary>
    /// Starts the shop image alone with the given catalog API keys (null leaves a key out) and returns how it ended.
    /// For the start-up checks, which run before the shop needs its database.
    /// </summary>
    protected Task<(long ExitCode, string Output)> StartShopWithKeysAsync(string? fullKey, string? readKey)
    {
        var environment = new Dictionary<string, string> { ["SHOP_DB_PASSWORD"] = "unused" };
        if (fullKey is not null) { environment["SHOP_API_KEY"] = fullKey; }
        if (readKey is not null) { environment["SHOP_READ_API_KEY"] = readKey; }
        return stack.RunShopImageAloneAsync(environment);
    }

    /// <summary>A catalog-loading client for the test shop, created the way any consumer does: through the factory.</summary>
    protected ICatalogLoadingClient NewClient() =>
        ShopClientFactory.CreateCatalogLoadingClient(ShopType.OpenCart, new ShopConnection(stack.ShopUrl, ShopStack.ApiKey));

    /// <summary>A catalog-reading client for the test shop with the read-only key, as the connector creates it: through the factory.</summary>
    protected ICatalogReadingClient NewReadingClient(Microsoft.Extensions.Logging.ILogger? logger = null) =>
        ShopClientFactory.CreateCatalogReadingClient(ShopType.OpenCart, new ShopConnection(stack.ShopUrl, ShopStack.ReadApiKey), logger);

    /// <summary>The test project's own photo, for tests that upload one (independent of the demo catalog).</summary>
    protected static string SampleImage => TestPhoto.Path;

    protected static TestCatalog NewCatalog() => new();

    // ------------------------------------------------------------------------------- catalog events (spec 005)

    /// <summary>The shared connector called with the shop-side sender's key (scope events:write only).</summary>
    protected Connector Sender => field ??= Track(Connector.As(Connector.EventsKey));

    /// <summary>A consumer of the shared broker, to bind test queues.</summary>
    protected EventBroker Broker => new(stack.BrokerUrl);

    /// <summary>A loopback address where nothing listens, for a shop, database or broker that is down.</summary>
    protected static Uri UnreachableAddress(string scheme = "http")
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return new Uri($"{scheme}://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
    }

    /// <summary>A connection string to a database server that is down.</summary>
    protected static string UnreachableDatabase() =>
        ShopStack.ConnectorConnectionString("127.0.0.1", UnreachableAddress().Port, "connector");

    /// <summary>An AMQP address where no broker listens.</summary>
    protected static Uri UnreachableBroker() => UnreachableAddress("amqp");

    /// <summary>The settings of the shared connector: this shop, the shared database and broker.</summary>
    protected ConnectorSettings SharedSettings => stack.Connector.Settings;

    /// <summary>
    /// Starts another connector, disposed with the test. Unless settings name a database, it gets a new one of its own
    /// (two connectors on one outbox would publish each other's events). It waits until its event store is ready unless
    /// <paramref name="waitForEventStore"/> is false (a database that is meant to be down).
    /// </summary>
    protected async Task<Connector> StartInstanceAsync(
        Uri? shopUrl = null, string? database = null, Uri? broker = null, TimeProvider? clock = null, bool waitForEventStore = true)
    {
        var settings = SharedSettings with
        {
            ShopUrl = shopUrl ?? SharedSettings.ShopUrl,
            DbConnectionString = database ?? await stack.CreateConnectorDatabaseAsync(),
            BrokerUrl = broker ?? SharedSettings.BrokerUrl,
            Clock = clock,
        };
        var connector = new Connector(settings);
        disposables.Add(connector);
        if (waitForEventStore)
        {
            await connector.WaitUntilAcceptingEventsAsync();
        }
        return connector;
    }

    private T Track<T>(T disposable) where T : IDisposable
    {
        disposables.Add(disposable);
        return disposable;
    }

    /// <summary>Stops a connector started by <see cref="StartInstanceAsync"/>, as a restart would.</summary>
    protected void Stop(Connector connector)
    {
        disposables.Remove(connector);
        connector.Dispose();
    }

    /// <summary>A new empty database on the shared server, owned by the connector's user.</summary>
    protected Task<string> NewConnectorDatabaseAsync() => stack.CreateConnectorDatabaseAsync();

    /// <summary>
    /// Which of these event ids are stored in a connector's outbox (the shared one unless a connection string is given).
    /// Only for "nothing was stored" and clean-up checks, which the API cannot show.
    /// </summary>
    protected async Task<IReadOnlyList<string>> StoredEventIdsAsync(IEnumerable<string> eventIds, string? database = null) =>
        await stack.ExecuteConnectorSqlAsync(
            "SELECT event_id FROM outbox_events WHERE event_id = ANY(@ids) ORDER BY event_id", database, ("ids", eventIds.ToArray()));

    /// <summary>Fails unless this connector reads the catalog: a category the test creates is listed.</summary>
    protected async Task AssertCatalogReadsWorkAsync(Connector connector)
    {
        var category = await NewCategoryAsync();
        Assert.Contains(await connector.ListCategoriesAsync(), c => c.Slug == category.Slug);
    }

    /// <summary>Polls until the condition holds, failing after <paramref name="timeout"/>.</summary>
    protected static async Task WaitUntilAsync(Func<Task<bool>> condition, TimeSpan timeout, string? what = null)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Not in time: {what ?? "the condition was not met"}.");
            await Task.Delay(100);
        }
    }

    public void Dispose()
    {
        disposables.ForEach(d => d.Dispose());
        disposables.Clear();
        GC.SuppressFinalize(this);
    }

    /// <summary>Runs the loader in this process against the test shop (or another address / key, to test failures).</summary>
    protected async Task<LoaderRun> RunLoaderAsync(TestCatalog catalog, string? apiKey = null, string? url = null, int waitSeconds = 60)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = await Cli.RunAsync(
            ["--file", catalog.File, "--images-dir", catalog.Images, "--url", url ?? stack.ShopUrl.ToString(),
             "--api-key", apiKey ?? ShopStack.ApiKey, "--wait-seconds", waitSeconds.ToString()],
            output, error);
        return new LoaderRun(exit, output.ToString(), error.ToString());
    }

    /// <summary>Runs the Native AOT loader image as a container against the test shop, on the sample catalog in data/.</summary>
    protected async Task<LoaderRun> RunSampleLoaderContainerAsync()
    {
        await using var loader = new ContainerBuilder(stack.LoaderImage)
            .WithNetwork(stack.Network)
            .WithEnvironment("SHOP_API_KEY", ShopStack.ApiKey)
            .WithCommand("--file", "/data/sample-catalog.json", "--images-dir", "/data/images", "--url", "http://shop")
            .Build();

        var (exitCode, stdout, stderr) = await ShopStack.RunToExitAsync(loader, TimeSpan.FromSeconds(10));
        return new LoaderRun(exitCode, stdout, stderr);
    }
}
