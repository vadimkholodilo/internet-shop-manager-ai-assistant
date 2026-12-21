using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Shop.IntegrationTests;

/// <summary>
/// User Story 4 (specs 001, 004, 005): the development override publishes the ports on this machine only, the default
/// configuration publishes only the shop, and the services start in the right order.
/// </summary>
public sealed class ComposeConfigTests
{
    private static JsonNode Config(params string[] files)
    {
        var arguments = string.Join(' ', files.Select(f => $"-f {f}")) + " config --format json";
        var start = new ProcessStartInfo("docker", "compose " + arguments)
        {
            WorkingDirectory = Repository.Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["SHOP_PORT"] = "18080";
        start.Environment["SHOP_DB_PORT"] = "13306";
        start.Environment["CONNECTOR_PORT"] = "18081";
        start.Environment["POSTGRES_PORT"] = "15432";
        start.Environment["RABBITMQ_PORT"] = "15672";
        start.Environment["RABBITMQ_MANAGEMENT_PORT"] = "25672";

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error);
        return JsonNode.Parse(output)!;
    }

    private static IEnumerable<JsonNode> Ports(JsonNode config, string service) =>
        config["services"]![service]!["ports"]?.AsArray().Select(p => p!) ?? [];

    private static IEnumerable<string> PublishedPorts(JsonNode config, string service) =>
        Ports(config, service).Select(p => p["published"]!.GetValue<string>());

    [Fact]
    public void DefaultConfigurationPublishesTheShopButNotTheDatabase()
    {
        var config = Config("docker-compose.yml");

        Assert.Equal(["18080"], PublishedPorts(config, "shop"));
        Assert.Empty(PublishedPorts(config, "db"));
    }

    [Fact]
    public void DevelopmentOverridePublishesTheShopAndTheDatabase()
    {
        var config = Config("docker-compose.yml", "docker-compose.dev.yml");

        Assert.Equal(["18080"], PublishedPorts(config, "shop"));
        Assert.Equal(["13306"], PublishedPorts(config, "db"));
    }

    [Fact]
    public void PublishedPortsAreReachableFromThisMachineOnly()
    {
        // The demo ships default credentials, so it must not be offered to the network.
        var config = Config("docker-compose.yml", "docker-compose.dev.yml");

        var ports = new[] { "shop", "db", "connector", "postgres", "rabbitmq" }.SelectMany(service => Ports(config, service)).ToList();
        Assert.NotEmpty(ports);
        Assert.All(ports, port => Assert.Equal("127.0.0.1", port["host_ip"]!.GetValue<string>()));
    }

    [Fact]
    public void DefaultConfigurationRunsTheConnectorPrivatelyWithAHealthCheckAfterTheShopIsHealthy()
    {
        var config = Config("docker-compose.yml");

        var connector = config["services"]!["connector"]!;
        Assert.Empty(PublishedPorts(config, "connector"));
        Assert.NotNull(connector["healthcheck"]?["test"]);
        Assert.Equal("service_healthy", connector["depends_on"]!["shop"]!["condition"]!.GetValue<string>());
    }

    [Fact]
    public void DevelopmentOverridePublishesTheConnectorOnThisMachineOnly()
    {
        var config = Config("docker-compose.yml", "docker-compose.dev.yml");

        var port = Assert.Single(Ports(config, "connector"));
        Assert.Equal("18081", port["published"]!.GetValue<string>());
        Assert.Equal("127.0.0.1", port["host_ip"]!.GetValue<string>());
    }

    [Fact]
    public void TheConnectorGetsOnlyTheReadOnlyShopKey()
    {
        var connector = Config("docker-compose.yml")["services"]!["connector"]!["environment"]!.AsObject();

        Assert.True(connector.ContainsKey("SHOP_READ_API_KEY"));
        Assert.False(connector.ContainsKey("SHOP_API_KEY"));
    }

    [Fact]
    public void TheDefaultConfigurationDoesNotReferenceTheOverride() =>
        Assert.DoesNotContain("docker-compose.dev.yml", File.ReadAllText(Path.Combine(Repository.Root, "docker-compose.yml")));

    [Fact]
    public void DefaultConfigurationRunsTheLoaderAfterTheShopIsHealthy()
    {
        var config = Config("docker-compose.yml");

        var loader = config["services"]!["loader"]!;
        Assert.Equal("service_healthy", loader["depends_on"]!["shop"]!["condition"]!.GetValue<string>());
        Assert.Equal("no", loader["restart"]!.GetValue<string>());
    }

    [Fact]
    public void DefaultConfigurationPublishesNoPortOfTheEventInfrastructure()
    {
        var config = Config("docker-compose.yml");

        Assert.All(new[] { "postgres", "postgres-setup", "rabbitmq" }, service => Assert.Empty(PublishedPorts(config, service)));
    }

    [Fact]
    public void DevelopmentOverridePublishesTheDatabaseServerAndTheBroker()
    {
        var config = Config("docker-compose.yml", "docker-compose.dev.yml");

        Assert.Equal(["15432"], PublishedPorts(config, "postgres"));
        Assert.Equal(["15672", "25672"], PublishedPorts(config, "rabbitmq").Order());
    }

    [Fact]
    public void TheConnectorStartsAfterItsDatabaseIsPreparedAndTheBrokerIsHealthy()
    {
        var dependsOn = Config("docker-compose.yml")["services"]!["connector"]!["depends_on"]!;

        Assert.Equal("service_completed_successfully", dependsOn["postgres-setup"]!["condition"]!.GetValue<string>());
        Assert.Equal("service_healthy", dependsOn["rabbitmq"]!["condition"]!.GetValue<string>());
    }

    [Fact]
    public void TheConnectorHasAReadKeyAndAnEventsKeyAndNoSingleKey()
    {
        var environment = Config("docker-compose.yml")["services"]!["connector"]!["environment"]!.AsObject();

        Assert.Equal("catalog:read", environment["CONNECTOR_KEYS__0__SCOPES"]!.GetValue<string>());
        Assert.Equal("events:write", environment["CONNECTOR_KEYS__1__SCOPES"]!.GetValue<string>());
        Assert.False(environment.ContainsKey("CONNECTOR_API_KEY"));
    }
}
