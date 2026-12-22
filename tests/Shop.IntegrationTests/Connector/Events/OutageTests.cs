using System.Diagnostics;
using System.Net;

namespace Shop.IntegrationTests;

/// <summary>
/// User Story 2: a broker outage never reaches senders and nothing stored is lost; a database outage answers a
/// retryable 503; catalog reads never depend on either (FR-005, FR-013, SC-004). Every connector here has a database of
/// its own, so the shared containers keep running.
/// </summary>
public sealed class OutageTests(ShopStack shop) : ShopTest(shop)
{
    [Fact]
    public async Task WithTheBrokerDownChangesAreAcceptedAndPublishedAfterARestart()
    {
        var database = await NewConnectorDatabaseAsync();
        var withoutBroker = await StartInstanceAsync(database: database, broker: UnreachableBroker());
        await using var queue = await Broker.CreateQueueAsync();
        TestChange[] changes = [TestChange.New(), TestChange.New("category")];

        var result = await withoutBroker.PostEventsAsync(changes);

        Assert.Equal(new ConnectorBatchResult(2, 0), result.Value);
        await AssertCatalogReadsWorkAsync(withoutBroker);

        // The connector restarts with the broker reachable; nobody posts again.
        Stop(withoutBroker);
        await StartInstanceAsync(database: database);
        Assert.Equal(2, (await queue.ReceiveAsync(changes.Select(c => c.EventId), TimeSpan.FromSeconds(10))).Count);
    }

    [Fact]
    public async Task WithTheDatabaseDownChangesAreRefusedWithARetryableProblemAndReadsStillWork()
    {
        var withoutDatabase = await StartInstanceAsync(database: UnreachableDatabase(), waitForEventStore: false);
        var clock = Stopwatch.StartNew();

        var result = await withoutDatabase.PostEventsAsync([TestChange.New()]);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, result.Status);
        Assert.EndsWith("event-store-unavailable.md", result.ProblemType);
        Assert.Equal(TimeSpan.FromSeconds(5), result.RetryAfter);
        await AssertCatalogReadsWorkAsync(withoutDatabase);
    }

    [Fact]
    public async Task AConnectorPreparesAnEmptyDatabaseItself()
    {
        var connector = await StartInstanceAsync(database: await NewConnectorDatabaseAsync());

        var result = await connector.PostEventsAsync([TestChange.New()]);

        Assert.Equal(new ConnectorBatchResult(1, 0), result.Value);
    }

    [Fact]
    public async Task ADatabaseThatComesUpLateIsUsedWithoutARestart()
    {
        await using var postgres = RestartableContainer.Postgres();
        await postgres.StartAsync();
        await postgres.StopAsync();
        var connector = await StartInstanceAsync(database: postgres.ConnectorConnectionString, waitForEventStore: false);
        TestChange[] changes = [TestChange.New()];

        await AssertCatalogReadsWorkAsync(connector);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await connector.PostEventsAsync(changes)).Status);

        await postgres.StartAsync();
        await WaitUntilAsync(async () => (await connector.PostEventsAsync(changes)).Status == HttpStatusCode.Accepted,
            TimeSpan.FromSeconds(15), "the same connector accepting the batch once its database is up");
    }

    [Fact]
    public async Task ADatabaseRecreatedUnderARunningConnectorIsPreparedAgainWithoutARestart()
    {
        var database = await NewConnectorDatabaseAsync();
        var connector = await StartInstanceAsync(database: database);
        Assert.Equal(HttpStatusCode.Accepted, (await connector.PostEventsAsync([TestChange.New()])).Status);

        // What a reset volume and a new run of postgres-setup leave: the database without the connector's tables.
        await Stack.ExecuteConnectorSqlAsync("DROP TABLE outbox_events; DROP TABLE \"__EFMigrationsHistory\"", database);

        TestChange[] changes = [TestChange.New()];
        await WaitUntilAsync(async () => (await connector.PostEventsAsync(changes)).Status == HttpStatusCode.Accepted,
            TimeSpan.FromSeconds(15), "the same connector accepting a batch again");
        Assert.Equal("ok", (await connector.HealthAsync()).Value!.EventStore);
    }

    [Fact]
    public async Task ADroppedTableWhoseMigrationIsStillRecordedIsCreatedAgain()
    {
        var database = await NewConnectorDatabaseAsync();
        var connector = await StartInstanceAsync(database: database);
        Assert.Equal(HttpStatusCode.Accepted, (await connector.PostEventsAsync([TestChange.New()])).Status);

        // An operator drops the table or restores part of a dump: the migration history still says it exists.
        await Stack.ExecuteConnectorSqlAsync("DROP TABLE outbox_events", database);

        TestChange[] changes = [TestChange.New()];
        await WaitUntilAsync(async () => (await connector.PostEventsAsync(changes)).Status == HttpStatusCode.Accepted,
            TimeSpan.FromSeconds(15), "the same connector accepting a batch again");
        Assert.Equal("ok", (await connector.HealthAsync()).Value!.EventStore);
    }
}
