using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using DotNet.Testcontainers.Networks;

namespace Shop.IntegrationTests;

/// <summary>
/// Real OpenCart and MariaDB containers started with Testcontainers, built from the same Dockerfiles and
/// started with the same settings as the demo in docker-compose.yml. Nothing is mocked. The stack is shared
/// by all tests in the "shop" collection, so tests use their own unique SKUs and category slugs and never
/// depend on each other. The loader image (built with Native AOT) is built once and can be run as a container.
/// </summary>
public sealed class ShopStack : IAsyncLifetime
{
    public const string ApiKey = "integration-test-api-key";

    /// <summary>The catalog API's read-only key, the one the connector uses.</summary>
    public const string ReadApiKey = "integration-test-read-api-key";

    private const string DbPassword = "integration-test-db-password";

    private INetwork? network;
    private IContainer? db;
    private IContainer? shop;
    private IFutureDockerImage? shopImage;

    public IFutureDockerImage LoaderImage { get; private set; } = null!;

    public INetwork Network => network!;

    public Uri ShopUrl { get; private set; } = null!;

    /// <summary>The catalog API with the test shop's key.</summary>
    public CatalogApi Api { get; private set; } = null!;

    /// <summary>The connector, on Kestrel, reading this shop with the read-only key.</summary>
    public Connector Connector { get; private set; } = null!;

    public Storefront Storefront { get; private set; } = null!;

    public string RepositoryRoot => Repository.Root;

    public async Task InitializeAsync()
    {
        shopImage = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(Path.Combine(RepositoryRoot, "shop"))
            .WithDockerfile("Dockerfile")
            .WithName("shop-it/opencart:test")
            .WithDeleteIfExists(false)
            .Build();

        LoaderImage = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(RepositoryRoot)
            .WithDockerfile("src/ShopLoader/Dockerfile")
            .WithName("shop-it/loader:test")
            .WithDeleteIfExists(false)
            .Build();

        await Task.WhenAll(shopImage.CreateAsync(), LoaderImage.CreateAsync());

        network = new NetworkBuilder().Build();
        await network.CreateAsync();

        db = new ContainerBuilder("mariadb:11.4")
            .WithNetwork(network)
            .WithNetworkAliases("db")
            .WithEnvironment("MARIADB_DATABASE", "opencart")
            .WithEnvironment("MARIADB_USER", "opencart")
            .WithEnvironment("MARIADB_PASSWORD", DbPassword)
            .WithEnvironment("MARIADB_ROOT_PASSWORD", DbPassword)
            .WithCommand("--character-set-server=utf8mb4", "--collation-server=utf8mb4_general_ci")
            .WithWaitStrategy(Wait.ForUnixContainer().UntilCommandIsCompleted("healthcheck.sh", "--connect", "--innodb_initialized"))
            .Build();
        await db.StartAsync();

        shop = new ContainerBuilder(shopImage)
            .WithNetwork(network)
            .WithNetworkAliases("shop")
            .WithEnvironment("SHOP_PORT", "80")
            .WithEnvironment("SHOP_DB_PASSWORD", DbPassword)
            .WithEnvironment("SHOP_API_KEY", ApiKey)
            .WithEnvironment("SHOP_READ_API_KEY", ReadApiKey)
            .WithPortBinding(80, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("resuming normal operations"))
            .Build();
        await shop.StartAsync();

        ShopUrl = new Uri($"http://{shop.Hostname}:{shop.GetMappedPublicPort(80)}/");
        Api = new CatalogApi(ShopUrl, ApiKey);
        Connector = new Connector(ShopUrl, ReadApiKey);
        Storefront = new Storefront(ShopUrl);

        await WaitForStorefrontAsync();
    }

    /// <summary>
    /// Runs SQL in the test shop's database. Only for preparing data the catalog API cannot create (constitution
    /// Principle II, test exception); tests never check results this way.
    /// </summary>
    public async Task ExecuteSqlAsync(string sql)
    {
        var result = await db!.ExecAsync(["mariadb", "-u", "opencart", $"-p{DbPassword}", "opencart", "-e", sql]);
        Assert.True(result.ExitCode == 0, $"SQL failed ({result.ExitCode}): {result.Stderr}");
    }

    /// <summary>
    /// Starts the shop image on its own (no database) with only the given environment, waits for it to exit and returns
    /// its exit code and output. For start-up checks that fail before the shop needs its database.
    /// </summary>
    public async Task<(long ExitCode, string Output)> RunShopImageAloneAsync(IReadOnlyDictionary<string, string> environment)
    {
        await using var container = new ContainerBuilder(shopImage!).WithEnvironment(environment).Build();
        var (exitCode, stdout, stderr) = await RunToExitAsync(container, TimeSpan.FromSeconds(30));
        return (exitCode, stdout + stderr);
    }

    /// <summary>Starts a container that runs to completion and waits up to <paramref name="timeout"/> for it to exit.</summary>
    public static async Task<(long ExitCode, string Stdout, string Stderr)> RunToExitAsync(IContainer container, TimeSpan timeout)
    {
        await container.StartAsync();

        var deadline = DateTime.UtcNow + timeout;
        while (container.State != TestcontainersStates.Exited && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
        }

        var (stdout, stderr) = await container.GetLogsAsync();
        return (await container.GetExitCodeAsync(), stdout, stderr);
    }

    private async Task WaitForStorefrontAsync()
    {
        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (true)
        {
            try
            {
                await Storefront.HomePageAsync();
                return;
            }
            catch (HttpRequestException)
            {
                // Not accepting connections yet, or still starting.
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"The shop did not answer at {ShopUrl} within 3 minutes.");
            }
            await Task.Delay(1000);
        }
    }

    public async Task DisposeAsync()
    {
        Api?.Dispose();
        Connector?.Dispose();
        Storefront?.Dispose();
        if (shop is not null) { await shop.DisposeAsync(); }
        if (db is not null) { await db.DisposeAsync(); }
        if (network is not null) { await network.DisposeAsync(); }
    }
}

[CollectionDefinition("shop")]
public sealed class ShopCollection : ICollectionFixture<ShopStack>;
