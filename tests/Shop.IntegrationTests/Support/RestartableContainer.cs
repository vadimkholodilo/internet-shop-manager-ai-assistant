using System.Net;
using System.Net.Sockets;
using DotNet.Testcontainers.Containers;
using Npgsql;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;

namespace Shop.IntegrationTests;

/// <summary>
/// A broker or database container of a test's own, for the few scenarios that need a real restart (research R14). Its
/// host port is reserved up front and fixed, so the address a connector was given stays valid after a restart. The
/// shared containers of <see cref="ShopStack"/> are never stopped.
/// </summary>
public sealed class RestartableContainer : IAsyncDisposable
{
    private readonly IContainer container;
    private readonly Func<RestartableContainer, Task> afterFirstStart;
    private readonly Func<RestartableContainer, Task> probe;
    private bool started;

    private RestartableContainer(IContainer container, int port, Func<RestartableContainer, Task> afterFirstStart, Func<RestartableContainer, Task> probe)
    {
        this.container = container;
        Port = port;
        this.afterFirstStart = afterFirstStart;
        this.probe = probe;
    }

    /// <summary>The fixed host port.</summary>
    public int Port { get; }

    public string Hostname => container.Hostname;

    /// <summary>The broker's AMQP address (for a broker).</summary>
    public Uri Url => new($"amqp://{RabbitMqUser}:{RabbitMqPassword}@{Hostname}:{Port}/");

    /// <summary>The connector user's connection string to its database (for a database).</summary>
    public string ConnectorConnectionString => ShopStack.ConnectorConnectionString(Hostname, Port, "connector");

    private const string RabbitMqUser = "restartable";
    private const string RabbitMqPassword = "restartable-test-password";

    /// <summary>A RabbitMQ container like the shared one, not started yet.</summary>
    public static RestartableContainer Broker()
    {
        var port = ReservePort();
        var container = new RabbitMqBuilder(ShopStack.RabbitMqImage)
            .WithUsername(RabbitMqUser)
            .WithPassword(RabbitMqPassword)
            .WithPortBinding(port, RabbitMqBuilder.RabbitMqPort)
            .Build();
        return new RestartableContainer(container, port, _ => Task.CompletedTask,
            async self => await (await EventBroker.ConnectAsync(self.Url)).DisposeAsync());
    }

    /// <summary>A PostgreSQL container prepared by infra/postgres/setup.sh like the shared one, not started yet.</summary>
    public static RestartableContainer Postgres()
    {
        var port = ReservePort();
        var container = new PostgreSqlBuilder(ShopStack.PostgresImage)
            .WithPassword(ShopStack.PostgresSuperuserPassword)
            .WithPortBinding(port, PostgreSqlBuilder.PostgreSqlPort)
            .Build();
        return new RestartableContainer(container, port, async self => await ShopStack.RunDatabaseSetupAsync(self.container),
            async self =>
            {
                await using var connection = new NpgsqlConnection(
                    ShopStack.ConnectorConnectionString(self.Hostname, self.Port, "postgres", "postgres", ShopStack.PostgresSuperuserPassword));
                await connection.OpenAsync();
            });
    }

    /// <summary>Starts the container and waits until it accepts connections (its log-based wait passes at once on a restart).</summary>
    public async Task StartAsync()
    {
        await container.StartAsync();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (true)
        {
            try
            {
                await probe(this);
                break;
            }
            catch (Exception) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(250);
            }
        }
        if (!started)
        {
            started = true;
            await afterFirstStart(this);
        }
    }

    public Task StopAsync() => container.StopAsync();

    /// <summary>Runs infra/postgres/setup.sh again in a database container, with extra environment (for a database).</summary>
    public Task RunSetupAsync(IReadOnlyDictionary<string, string> environment) => ShopStack.RunDatabaseSetupAsync(container, environment);

    // Bind to port 0, read the port the system chose, release it: free for the container a moment later.
    private static int ReservePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public ValueTask DisposeAsync() => container.DisposeAsync();
}
