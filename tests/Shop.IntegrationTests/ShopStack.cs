using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using DotNet.Testcontainers.Networks;
using Npgsql;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;

namespace Shop.IntegrationTests;

/// <summary>
/// Real OpenCart and MariaDB containers started with Testcontainers, built from the same Dockerfiles and
/// started with the same settings as the demo in docker-compose.yml. Nothing is mocked. The stack is shared
/// by all tests in the "shop" collection, so tests use their own unique SKUs and category slugs and never
/// depend on each other. The loader image (built with Native AOT) is built once and can be run as a container.
/// The connector's PostgreSQL server (prepared by infra/postgres/setup.sh, as in compose) and RabbitMQ run next to the
/// shop (spec 005, research R14).
/// </summary>
public sealed class ShopStack : IAsyncLifetime
{
    public const string ApiKey = "integration-test-api-key";

    /// <summary>The catalog API's read-only key, the one the connector uses.</summary>
    public const string ReadApiKey = "integration-test-read-api-key";

    private const string DbPassword = "integration-test-db-password";

    /// <summary>The images compose runs; containers started on their own (<see cref="RestartableContainer"/>) use the same.</summary>
    public const string PostgresImage = "postgres:17-alpine";

    public const string RabbitMqImage = "rabbitmq:4-management-alpine";

    public const string PostgresSuperuserPassword = "integration-test-postgres-password";

    /// <summary>The password setup.sh gives the connector's database user.</summary>
    public const string ConnectorDbPassword = "integration-test-connector-db-password";

    private PostgreSqlContainer? postgres;
    private RabbitMqContainer? rabbitMq;

    private INetwork? network;
    private IContainer? db;
    private IContainer? shop;
    private IFutureDockerImage? shopImage;

    public IFutureDockerImage LoaderImage { get; private set; } = null!;

    public INetwork Network => network!;

    public Uri ShopUrl { get; private set; } = null!;

    /// <summary>The catalog API with the test shop's key.</summary>
    public CatalogApi Api { get; private set; } = null!;

    /// <summary>The connector, on Kestrel, reading this shop with the read-only key, on database connector and this broker.</summary>
    public Connector Connector { get; private set; } = null!;

    /// <summary>The connector user's connection string to its database, "connector".</summary>
    public string ConnectorDbConnectionString { get; private set; } = null!;

    /// <summary>The broker's AMQP address, with credentials.</summary>
    public Uri BrokerUrl { get; private set; } = null!;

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

        // Started now and awaited after the shop, which takes longest.
        var eventInfrastructure = StartEventInfrastructureAsync();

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
        await eventInfrastructure;
        Api = new CatalogApi(ShopUrl, ApiKey);
        Connector = new Connector(new ConnectorSettings(ShopUrl, ReadApiKey, ConnectorDbConnectionString, BrokerUrl));
        await Connector.WaitUntilAcceptingEventsAsync();
        Storefront = new Storefront(ShopUrl);

        await WaitForStorefrontAsync();
    }

    private async Task StartEventInfrastructureAsync()
    {
        postgres = new PostgreSqlBuilder(PostgresImage)
            .WithNetwork(network)
            .WithNetworkAliases("postgres")
            .WithPassword(PostgresSuperuserPassword)
            .Build();
        rabbitMq = new RabbitMqBuilder(RabbitMqImage)
            .WithNetwork(network)
            .WithNetworkAliases("rabbitmq")
            .Build();
        await Task.WhenAll(postgres.StartAsync(), rabbitMq.StartAsync());

        await RunDatabaseSetupAsync(postgres);
        ConnectorDbConnectionString = ConnectorConnectionString(postgres.Hostname, postgres.GetMappedPublicPort(PostgreSqlBuilder.PostgreSqlPort), "connector");
        BrokerUrl = new Uri(rabbitMq.GetConnectionString());
    }

    /// <summary>Runs infra/postgres/setup.sh in a PostgreSQL container exactly as compose does, and fails the test if it fails.</summary>
    public static async Task<ExecResult> RunDatabaseSetupAsync(IContainer container, IReadOnlyDictionary<string, string>? environment = null)
    {
        await container.CopyAsync(await File.ReadAllBytesAsync(Path.Combine(Repository.Root, "infra", "postgres", "setup.sh")), "/setup/setup.sh");
        var variables = new Dictionary<string, string>
        {
            ["PGHOST"] = "127.0.0.1",
            ["PGUSER"] = "postgres",
            ["PGPASSWORD"] = PostgresSuperuserPassword,
            ["CONNECTOR_DB_PASSWORD"] = ConnectorDbPassword,
        };
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            variables[name] = value;
        }

        var result = await container.ExecAsync(["env", .. variables.Select(v => $"{v.Key}={v.Value}"), "sh", "/setup/setup.sh"]);
        Assert.True(result.ExitCode == 0, $"setup.sh failed ({result.ExitCode}): {result.Stderr}");
        return result;
    }

    /// <summary>A connection string for the connector's database user.</summary>
    public static string ConnectorConnectionString(string host, int port, string database, string user = "connector", string password = ConnectorDbPassword) =>
        new NpgsqlConnectionStringBuilder { Host = host, Port = port, Database = database, Username = user, Password = password }.ConnectionString;

    /// <summary>
    /// A new, empty database owned by the connector's user on the shared server. Every extra connector instance gets its
    /// own, so only one publisher ever reads a given outbox (spec Assumptions: one instance).
    /// </summary>
    public async Task<string> CreateConnectorDatabaseAsync()
    {
        var name = "connector_" + Guid.NewGuid().ToString("N");
        await using (var connection = new NpgsqlConnection(postgres!.GetConnectionString()))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\" OWNER connector", connection);
            await command.ExecuteNonQueryAsync();
        }
        return ConnectorConnectionString(postgres.Hostname, postgres.GetMappedPublicPort(PostgreSqlBuilder.PostgreSqlPort), name);
    }

    /// <summary>
    /// Runs a query in a connector database (the shared one unless another connection string is given) and returns the
    /// first column of each row. For preparing data and for "nothing was stored" checks; results are checked through the
    /// connector's API and the broker wherever they can be.
    /// </summary>
    public async Task<IReadOnlyList<string>> ExecuteConnectorSqlAsync(string sql, string? connectionString = null, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString ?? ConnectorDbConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<string>();
        while (await reader.ReadAsync())
        {
            values.Add(reader.IsDBNull(0) ? "" : Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture)!);
        }
        return values;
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
        if (postgres is not null) { await postgres.DisposeAsync(); }
        if (rabbitMq is not null) { await rabbitMq.DisposeAsync(); }
        if (db is not null) { await db.DisposeAsync(); }
        if (network is not null) { await network.DisposeAsync(); }
    }
}

[CollectionDefinition("shop")]
public sealed class ShopCollection : ICollectionFixture<ShopStack>;
