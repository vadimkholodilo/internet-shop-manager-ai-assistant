using Npgsql;

namespace Shop.IntegrationTests;

/// <summary>
/// User Story 4 (FR-015): the shared PostgreSQL server gives each service its own database and user, which reaches no
/// other database, and infra/postgres/setup.sh can run again, adding a service, without losing data. Runs against a
/// server of its own, prepared by the same script as compose and the shared stack.
/// </summary>
public sealed class DatabaseServerTests(ShopStack shop) : ShopTest(shop)
{
    [Fact]
    public async Task TheConnectorUserReachesOnlyItsOwnDatabase()
    {
        await using var server = RestartableContainer.Postgres();
        await server.StartAsync();

        await ConnectAsync(server, "connector");
        foreach (var other in new[] { "postgres", "template1" })
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => ConnectAsync(server, other));
            Assert.Equal("42501", refused.SqlState); // insufficient privilege: no CONNECT
        }
    }

    [Fact]
    public async Task RunningTheSetupAgainAddsAServiceAndKeepsExistingData()
    {
        await using var server = RestartableContainer.Postgres();
        await server.StartAsync();
        await ExecuteAsync(server, "connector", "CREATE TABLE kept (value text); INSERT INTO kept VALUES ('before')");

        await server.RunSetupAsync(new Dictionary<string, string>
        {
            ["POSTGRES_SERVICES"] = "connector CONNECTOR_DB_PASSWORD\nsearch SEARCH_DB_PASSWORD",
            ["SEARCH_DB_PASSWORD"] = "integration-test-search-password",
        });

        Assert.Equal(["before"], await ExecuteAsync(server, "connector", "SELECT value FROM kept"));
        await ConnectAsync(server, "search", "search", "integration-test-search-password");
        var refused = await Assert.ThrowsAsync<PostgresException>(() => ConnectAsync(server, "connector", "search", "integration-test-search-password"));
        Assert.Equal("42501", refused.SqlState);
    }

    private static async Task ConnectAsync(RestartableContainer server, string database, string user = "connector", string password = ShopStack.ConnectorDbPassword)
    {
        await using var connection = new NpgsqlConnection(ShopStack.ConnectorConnectionString(server.Hostname, server.Port, database, user, password));
        await connection.OpenAsync();
    }

    private static async Task<List<string>> ExecuteAsync(RestartableContainer server, string database, string sql)
    {
        await using var connection = new NpgsqlConnection(ShopStack.ConnectorConnectionString(server.Hostname, server.Port, database));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<string>();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }
        return values;
    }
}
