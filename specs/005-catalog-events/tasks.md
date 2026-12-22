---

description: "Task list for Catalog Change Events"
---

# Tasks: Catalog Change Events

**Input**: Design documents from `/specs/005-catalog-events/`

**Prerequisites**: plan.md, spec.md, research.md (R1–R14), data-model.md, contracts/events-api.md,
contracts/catalog-events.md, quickstart.md

**Tests**: Included. The constitution (Principle V) and FR-017 make tests mandatory. Rules: validation, error mapping,
key parsing and the event format in unit tests (`tests/ShopConnector.UnitTests`, no containers); storing,
deduplication, publishing, outages, clean-up and key scopes in integration tests
(`tests/Shop.IntegrationTests/Connector/Events/`) against real PostgreSQL and RabbitMQ containers; no stand-ins for the
shop, the database or the broker (a `FakeTimeProvider` clock is allowed, research R11); each scenario once; shared
helpers in `UnitTest` / `ShopTest`; contract details (paths, JSON names, exchange, routing keys) only in `Support`
helpers. Write a story's tests before its implementation and see them fail.

**Organization**: Grouped by user story. US1 and US2 (both P1) are the MVP: events reach consumers and none is lost.
US3 adds rejection of invalid batches and the `forbidden` answer; US4 adds the environment and health.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies on unfinished tasks)
- **[Story]**: US1–US4 from spec.md
- Paths are relative to the repository root

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Packages, and the early AOT spike that decides whether EF Core's experimental Native AOT mode is usable
before anything is built on it (research R3)

- [X] T001 Add packages to `src/ShopConnector/ShopConnector.csproj`: `Microsoft.EntityFrameworkCore` 10.0.16, `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4, `RabbitMQ.Client` 7.3.1, `Microsoft.EntityFrameworkCore.Tasks` 10.0.16 and `Microsoft.EntityFrameworkCore.Design` 10.0.16 (both `PrivateAssets="all"`); set `<EFOptimizeContext>true</EFOptimizeContext>`; add `dotnet-ef` 10.0.16 as a local tool in `.config/dotnet-tools.json` (research R3)
- [X] T002 [P] Add test packages: `JsonSchema.Net` (latest stable) to `tests/ShopConnector.UnitTests/ShopConnector.UnitTests.csproj`; `Testcontainers.PostgreSql` 4.16.0, `Testcontainers.RabbitMq` 4.16.0, `RabbitMQ.Client` 7.3.1, `Npgsql` (matching the connector's transitive version) and `Microsoft.Extensions.TimeProvider.Testing` (10.0.x) to `tests/Shop.IntegrationTests/Shop.IntegrationTests.csproj`
- [X] T003 AOT spike (research R3, R8), throw-away branch work not merged as is: a minimal `DbContext` with one entity and a minimal RabbitMQ publish in `src/ShopConnector`, published with `docker build -f src/ShopConnector/Dockerfile .`; run the image against `postgres:17-alpine` and `rabbitmq:4-management-alpine` started by hand, do one insert, one `Where(ids.Contains)` query, one `ExecuteUpdateAsync` and one confirmed publish; record every AOT/trim warning and the outcome in `specs/005-catalog-events/research.md` under R3. If the build fails or the image misbehaves, take the documented exit (JIT image: `mcr.microsoft.com/dotnet/aspnet:10.0` runtime in `src/ShopConnector/Dockerfile`, `PublishAot` off) and note it in research R3 and plan.md before continuing. Remove the spike code afterwards

**Checkpoint**: the publish path for EF Core and RabbitMQ.Client is known to work (AOT or the JIT exit)

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Configuration with scoped keys, the application ports and types, the database schema and its setup, the
shared integration test stack with PostgreSQL and RabbitMQ, and the test helpers every story uses

**⚠️ CRITICAL**: No user story work can begin until this phase is complete

### Shared database server script (used by both compose and the test stack)

- [X] T004 Create `infra/postgres/setup.sh` (POSIX `sh`, `set -eu`, executable, run by `psql` against the `postgres` superuser through environment `PGHOST`/`PGUSER`/`PGPASSWORD`): a list of services, for now one line `connector` with its password from `CONNECTOR_DB_PASSWORD`; for each service create role `<name>` with `LOGIN` and the password if it does not exist (otherwise `ALTER ROLE … PASSWORD` so a changed password applies), create database `<name>` owned by the role if it does not exist (`SELECT 1 FROM pg_database` check, `CREATE DATABASE` cannot run in a `DO` block); then `REVOKE CONNECT ON DATABASE <each service db> FROM PUBLIC`, `REVOKE CONNECT ON DATABASE postgres FROM PUBLIC`, `REVOKE CONNECT ON DATABASE template1 FROM PUBLIC`, `GRANT CONNECT ON DATABASE <name> TO <name>`; quote identifiers and pass passwords as `psql -v` variables, never interpolated into SQL text; fail with a message naming the variable when a password is missing or blank; idempotent: running it twice changes nothing and never drops data (research R2, FR-015)

### Configuration and scoped keys

- [X] T005 Rework `src/ShopConnector/Hosting/ConnectorOptions.cs` (research R9, FR-011, data-model "Configuration"): stop reading `CONNECTOR_API_KEY`; read keys from the indexed list `CONNECTOR_KEYS:<n>:NAME`, `CONNECTOR_KEYS:<n>:KEY`, `CONNECTOR_KEYS:<n>:SCOPES` (environment form `CONNECTOR_KEYS__0__NAME`, …) by walking `GetSection("CONNECTOR_KEYS").GetChildren()` (no reflection binder, AOT); expose `IReadOnlyList<ConnectorKey>` where `ConnectorKey(string Name, string Key, IReadOnlySet<string> Scopes)` and a static `Scopes` class with constants `CatalogRead = "catalog:read"`, `EventsWrite = "events:write"`; refuse to start with a message naming the variable when no key is configured, a name or key is blank, a key has characters outside visible ASCII (reuse the existing check), two entries share a key, or scopes are empty or name an unknown scope; read `CONNECTOR_DB_CONNECTION_STRING` (required, must parse as an `NpgsqlConnectionStringBuilder`; the adapter adds `Timeout=3` and `Command Timeout=5` when absent, research R5) and `CONNECTOR_BROKER_URL` (required, absolute `amqp` or `amqps` URI, research R8); none of these values is ever logged
- [X] T006 Rework `src/ShopConnector/Api/Authentication/ApiKeyAuthenticationHandler.cs` and `ApiKeyAuthenticationOptions.cs` (research R9): options carry the configured `ConnectorKey` list, stored as SHA-256 hashes of each key; the handler hashes the presented bearer token and compares it with every configured hash using `CryptographicOperations.FixedTimeEquals` (always all entries, no early exit), issues a principal with `ClaimTypes.Name` = the key's name and one `scope` claim per scope; missing header or other scheme → `NoResult`, unknown key → `Fail` (401 unchanged); add the key's name to the request's logging scope; in `src/ShopConnector/Api/ApiServices.cs` change `AddConnectorApi` to take `Func<IServiceProvider, IReadOnlyList<ConnectorKey>>`, add two authorization policies named `catalog:read` and `events:write` (each `RequireAuthenticatedUser().RequireClaim("scope", <scope>)` on the `ApiKey` scheme), keep the authenticated fallback policy; in `src/ShopConnector/Api/CatalogEndpoints.cs` require the `catalog:read` policy on the catalog group; update `src/ShopConnector/Program.cs` accordingly. `HandleForbiddenAsync` is added in US3 (T046); until then a missing scope answers a bare 403
- [X] T007 Update `tests/ShopConnector.UnitTests/Support/UnitTest.cs` and `tests/Shop.IntegrationTests/Support/Connector.cs` to configure the connector through `CONNECTOR_KEYS__…` instead of `CONNECTOR_API_KEY`: a `catalog:read` key (existing tests keep passing unchanged), an `events:write` key, a key with both scopes, plus `CONNECTOR_DB_CONNECTION_STRING` and `CONNECTOR_BROKER_URL` (unit tests: addresses on a port where nothing listens; integration: from `ShopStack`, T013); the rows of `AuthTests.AMissingOrInvalidSettingStopsStartUpAndNamesIt` that name `CONNECTOR_API_KEY` are removed here (not left failing) and replaced in T042; every other existing test keeps passing with no change in its assertions

### Application layer: types and ports

- [X] T008 [P] Create the application types in `src/ShopConnector/Application/Events/` (data-model "Application types", no ASP.NET Core, EF Core, Npgsql or RabbitMQ types): `CatalogChange.cs` (`sealed record CatalogChange(string EventId, CatalogEntityType EntityType, string EntityId, CatalogChangeKind Change, DateTimeOffset OccurredAt)`, `OccurredAt` normalized to UTC), `CatalogEntityType.cs` (enum `Product`, `Category`), `CatalogChangeKind.cs` (enum `Changed`, `Deleted`), `PendingChange.cs` (`sealed record PendingChange(CatalogChange Change, DateTimeOffset ReceivedAt, long Sequence)`), `AcceptResult.cs` (`Stored`, `Repeats`, or `Errors`: list of `ChangeError(int? Index, string Field, string Message)`), `EventStoreUnavailableException.cs`, `EventBrokerUnavailableException.cs`
- [X] T009 [P] Create the ports in `src/ShopConnector/Application/Events/`: `ICatalogChangeOutbox.cs` with `Task<(int Stored, int Repeats)> AddNewAsync(IReadOnlyList<CatalogChange> changes, DateTimeOffset receivedAt, CancellationToken cancellationToken = default)`, `Task<IReadOnlyList<PendingChange>> TakePendingAsync(int max, CancellationToken cancellationToken = default)` (oldest first by sequence), `Task MarkPublishedAsync(IReadOnlyCollection<string> eventIds, DateTimeOffset publishedAt, CancellationToken cancellationToken = default)`, `Task<int> PurgePublishedBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default)`, `Task<bool> IsReachableAsync(CancellationToken cancellationToken = default)`, `Task PrepareAsync(CancellationToken cancellationToken = default)` (applies the schema) and `Task WaitUntilUnpreparedAsync(CancellationToken cancellationToken = default)` (completes at once while unprepared, otherwise when the schema is found lost); every method documents that it throws `EventStoreUnavailableException` when the database cannot be reached, is slower than the limits or is not prepared; `ICatalogEventPublisher.cs` with `Task PublishAsync(PendingChange change, CancellationToken cancellationToken = default)` (completes only after the broker confirmed; throws `EventRejectedException` when the reachable broker refused this event with a negative confirm, `EventBrokerUnavailableException` otherwise) and `Task<bool> IsReachableAsync(CancellationToken cancellationToken = default)`

### Persistence: model, migration, schema script, setup

- [X] T010 Create `src/ShopConnector/Persistence/OutboxEvent.cs` (entity) and `src/ShopConnector/Persistence/ConnectorDbContext.cs` mapping table `outbox_events` exactly as data-model "Table `outbox_events`": `event_id varchar(100)` primary key; `sequence bigint GENERATED ALWAYS AS IDENTITY`, unique; `entity_type varchar(16)` (`product`, `category`, stored as lower-case strings via value conversion); `entity_id varchar(255)`; `change varchar(16)` (`changed`, `deleted`); `occurred_at timestamptz`; `received_at timestamptz`; `published_at timestamptz` null while pending; partial index `ix_outbox_events_pending` on `(sequence)` `WHERE published_at IS NULL`; partial index `ix_outbox_events_published_at` on `(published_at)` `WHERE published_at IS NOT NULL`; snake_case names set explicitly (no naming-convention package); add a design-time factory `src/ShopConnector/Persistence/DesignTimeDbContextFactory.cs` so `dotnet ef` works without a running database
- [X] T011 Generate the initial migration with `dotnet ef migrations add CreateOutboxEvents --project src/ShopConnector --output-dir Persistence/Migrations`, then the idempotent script with `dotnet ef migrations script --idempotent --project src/ShopConnector --output src/ShopConnector/Persistence/Schema/schema.sql`; embed `schema.sql` as `EmbeddedResource` in `src/ShopConnector/ShopConnector.csproj`; check the generated SQL creates both partial indexes and the identity column as data-model.md says (research R4)
- [X] T012 [P] Unit test `tests/ShopConnector.UnitTests/SchemaScriptTests.cs` (research R4, no database): fails when `ConnectorDbContext` has model changes without a migration (`Database.GetService<IMigrationsModelDiffer>` / `HasPendingModelChanges`), and when the committed `src/ShopConnector/Persistence/Schema/schema.sql` differs from `IMigrator.GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent)`; with `UPDATE_SCHEMA=1` it rewrites the file instead, like the OpenAPI drift test in `tests/ShopConnector.UnitTests/ContractTests.cs`; the file path comes from `Support/Repository.cs`

### Integration test stack and helpers

- [X] T013 Extend `tests/Shop.IntegrationTests/ShopStack.cs` (research R14): start a PostgreSQL container (`postgres:17-alpine`, Testcontainers.PostgreSql module, on the stack's network with alias `postgres`) and run `infra/postgres/setup.sh` against it exactly as compose will (copy the script in and execute it with `CONNECTOR_DB_PASSWORD` set to a test constant), and a RabbitMQ container (`rabbitmq:4-management-alpine`, Testcontainers.RabbitMq module, alias `rabbitmq`); start both in parallel with the shop; expose `ConnectorDbConnectionString` (user `connector`, database `connector`, host port mapping) and `BrokerUrl` (host port mapping); expose `ExecuteConnectorSqlAsync(string sql)` for tests that must inspect or prepare rows (read-only assertions on storage are allowed for "nothing stored" checks); add constants for the images, used also by T016 so a container started on its own matches; expose `CreateConnectorDatabaseAsync()`, which creates a database with a unique name (`connector_<guid>`, owned by role `connector`) on the shared server and returns its connection string. The shared `Connector` keeps database `connector`; every extra connector instance gets its own database this way, so only one publisher ever reads a given outbox table (two would publish each other's events to the wrong broker, publish twice and mix real and fake clocks; spec Assumptions: one instance)
- [X] T014 Extend `tests/Shop.IntegrationTests/Support/Connector.cs`: constructor options for the key used (`CatalogKey`, `EventsKey`, `BothKey`, none, unknown), shop URL, database connection string, broker URL and an optional `TimeProvider` (registered over the host's one); `PostEventsAsync(IEnumerable<TestChange> changes)` returning `ConnectorResult<ConnectorBatchResult>` with `Stored`/`Repeats`, and a raw `PostEventsRawAsync(string json)` for malformed bodies; `ConnectorResult` gains `ProblemScope` (the `scope` extension), `ProblemErrors` (the `errors` map keys) and `RetryAfter`; `TestChange(string EventId, string EntityType, string EntityId, string Change, string OccurredAt)` with a `TestChange.New(...)` factory producing unique event ids; `ConnectorHealth` gains `EventStore` and `Broker`; `StartInstanceAsync(InstanceOptions)` starts an extra instance (for outage, restart and clean-up scenarios), by default on a new database from `ShopStack.CreateConnectorDatabaseAsync()`; a test that simulates a restart passes the previous instance's connection string, so the new instance finds the waiting events; instances are disposed with the test; the existing four catalog calls keep their signatures. Only this file knows `/v1/events` and its JSON names
- [X] T015 [P] Create `tests/Shop.IntegrationTests/Support/EventBroker.cs`: given a broker URL, `CreateQueueAsync(string bindingKey = "#")` declares an exclusive, auto-delete queue bound to exchange `catalog.events.v1` (declaring the exchange passively after the connector declared it, or declaring it with the same durable topic settings) and returns a `TestQueue` with `ReceiveAsync(int count, TimeSpan timeout)` returning `ReceivedEvent(string RoutingKey, string? MessageId, string? Type, string? ContentType, bool Persistent, long TimestampSeconds, JsonObject Body)` and `AssertNothingMoreAsync(TimeSpan wait)`; a durable quorum queue variant `CreateDurableQueueAsync(...)` for the broker-restart scenario; only this file knows the exchange name, the routing keys and the AMQP property names
- [X] T016 [P] Create `tests/Shop.IntegrationTests/Support/RestartableContainer.cs`: one container of its own (the RabbitMQ or PostgreSQL image from `ShopStack`) on a host port reserved up front (bind a `TcpListener` to port 0, read the port, release it, then map it with `WithPortBinding(port, <container port>)`), with `StopAsync`/`StartAsync` that keep the same address; two factories: `Broker()` (exposes `Url`) and `Postgres()` (runs `infra/postgres/setup.sh` once started, exposes the `connector` connection string); used only by the scenarios that need a real restart of the broker or the database (research R14)
- [X] T017 Add to `tests/Shop.IntegrationTests/Support/ShopTest.cs` the shared accessors `Broker` (`EventBroker` on `ShopStack.BrokerUrl`) and `StoredEventIdsAsync(IEnumerable<string> eventIds)` (reads which of the given ids exist in `outbox_events` through `ShopStack.ExecuteConnectorSqlAsync`, so tests never name the table themselves); a helper `UnreachableAddress` (a loopback port where nothing listens) for outage instances

### Architecture rules and host wiring

- [X] T018 [P] Extend `tests/ShopConnector.UnitTests/ArchitectureTests.cs` (plan, Principle X): `Application` must not depend on `Microsoft.EntityFrameworkCore`, `Npgsql` or `RabbitMQ.Client`; `Api` and `Worker` must not depend on `ShopConnector.Persistence` or `ShopConnector.Messaging`; `Persistence` and `Messaging` must not depend on `Api` or `Worker`; `Worker` must not depend on ASP.NET Core HTTP types
- [X] T019 Register `TimeProvider.System` as a singleton in `src/ShopConnector/Program.cs` (research R11) and add empty composition extension methods `AddConnectorPersistence` (`src/ShopConnector/Persistence/PersistenceServices.cs`), `AddConnectorMessaging` (`src/ShopConnector/Messaging/MessagingServices.cs`) and `AddConnectorWorker` (`src/ShopConnector/Worker/WorkerServices.cs`) called from `Program.cs`; `AddConnectorPersistence` registers `ConnectorDbContext` with `AddDbContextPool` using the connection string from `ConnectorOptions` (with `Timeout=3`, `Command Timeout=5` applied when absent) and the compiled model
- [X] T020 Create `src/ShopConnector/Persistence/EventStoreReadiness.cs` (singleton, lock-guarded: prepared or not; `MarkLost` unsets a set flag and completes the task `WhenLostAsync` returns, so whoever waits learns the schema must be applied again) and `src/ShopConnector/Worker/EventStoreSetupService.cs` (a `BackgroundService` registered in `AddConnectorWorker`): reads the embedded `schema.sql`, runs it with `Database.ExecuteSqlRawAsync`, sets the flag on success; on failure logs a warning (no connection string in the log) and retries after 1, 2, 5, then every 5 s until it succeeds or the host stops; then waits in `PrepareEventStore.WaitUntilNeededAsync` and prepares again when the schema is lost under the running connector; never blocks or fails start-up (research R4, FR-013). Before the script it clears `__EFMigrationsHistory` when that table exists but `outbox_events` does not, since the idempotent script decides from the history. `EfCatalogChangeOutbox` (US1) throws `EventStoreUnavailableException` while the flag is not set

**Checkpoint**: the solution builds; existing unit and integration tests pass with the new key configuration; T012
passes; the connector starts with PostgreSQL and RabbitMQ unreachable and still serves catalog reads

---

## Phase 3: User Story 1 - A shop-side sender reports changes and consumers receive them (Priority: P1) 🎯 MVP

**Goal**: `POST /v1/events` stores a batch, the publisher passes each new notification to `catalog.events.v1` once,
and a subscribed consumer receives it with every field unchanged; repeated batches produce no new events

**Independent Test**: With the stack up, bind a test queue with `#`, post a batch with each of the four kinds, and
check the queue receives exactly those events with the right routing keys, AMQP properties and body; post it again and
check `repeats` equals the batch size and nothing more arrives

### Tests for User Story 1 ⚠️

> Write these first and see them fail

- [X] T021 [P] [US1] Create the event contract: `contracts/catalog-event.v1.schema.json` (JSON Schema 2020-12, `additionalProperties: false`, required `eventId` (string, 1–100), `entityType` (`product`|`category`), `entityId` (string, 1–255), `change` (`changed`|`deleted`), `occurredAt` and `receivedAt` (strings, `format: date-time`, pattern ending in `Z`)) and `contracts/catalog-events.v1.asyncapi.yaml` (AsyncAPI 3.0: server `rabbitmq:5672` AMQP 0-9-1; channel for exchange `catalog.events.v1` type `topic` durable; one operation per routing key `product.changed`, `product.deleted`, `category.changed`, `category.deleted` with `type` `catalog.<entityType>.<change>`; AMQP message bindings `deliveryMode: 2`, `contentType: application/json`, `messageId` = `eventId`, `timestamp` = `receivedAt` seconds; payload `$ref` to the schema file; description carrying the six consumer rules and the versioning rule of `specs/005-catalog-events/contracts/catalog-events.md` (FR-010))
- [X] T022 [P] [US1] Unit test `tests/ShopConnector.UnitTests/EventContractTests.cs` (research R12, SC-008): for each of the four kinds, serialize a message with the publisher's own code (`CatalogEventMessage.From(PendingChange)` and its JSON context) and validate it against `contracts/catalog-event.v1.schema.json` with `JsonSchema.Net`; check `occurredAt` given with `+03:00` comes out in UTC with `Z`; check the set of routing keys and `Type` values the code can produce equals the set listed in `contracts/catalog-events.v1.asyncapi.yaml` (read the YAML file as text and extract the channel/operation keys; no YAML package needed if a simple pattern suffices); file paths through `Support/Repository.cs`
- [X] T023 [P] [US1] Integration tests `tests/Shop.IntegrationTests/Connector/Events/DeliveryTests.cs` (US1 scenarios 1 and 4, SC-001, SC-003, SC-006): with a queue bound to `#`, a batch of the four kinds posted with the events key answers 202 with `stored` 4, `repeats` 0, and the queue receives exactly four events within 2 s whose body fields equal those sent (`occurredAt` in UTC), with `receivedAt` set, routing key `<entityType>.<change>`, `MessageId` = event id, `Type` = `catalog.<entityType>.<change>`, persistent, `application/json`; an identifier with characters special in URLs (`A/B?c=1&d#e%`) passes unchanged; a batch of 100 is confirmed in under 1 s; a queue bound with `product.*` receives only product events; no shop calls: a connector instance whose shop URL is `UnreachableAddress` still accepts and publishes a batch (the instance gets its own database, T014)
- [X] T024 [P] [US1] Integration tests `tests/Shop.IntegrationTests/Connector/Events/RepeatTests.cs` (US1 scenario 3, FR-004, SC-002): posting the same batch twice answers `stored` n then `repeats` n, and the queue receives each event once (`AssertNothingMoreAsync`); a second batch reusing a stored event id with different content counts it as a repeat and the delivered event keeps the first content; ten concurrent posts of the same batch store each id once (sum of `stored` = batch size, one delivery each); the same entity under two event ids in one batch gives two events (no merging, FR-008)
- [X] T025 [P] [US1] Integration test `tests/Shop.IntegrationTests/Connector/Events/BrokerRestartTests.cs`, first scenario (US1 scenario 2): a connector instance on its own `RestartableContainer.Broker()` and its own database (T014); a durable quorum queue created by `EventBroker.CreateDurableQueueAsync`; post a batch, wait until the events are in the queue (count via the queue's message count), stop and start the broker, then consume and receive every event

### Implementation for User Story 1

- [X] T026 [P] [US1] Contract types in `src/ShopConnector/Api/Contract/ContractTypes.cs`: `ChangeBatch(IReadOnlyList<ChangeNotification>? Events)`, `ChangeNotification(string? EventId, string? EntityType, string? EntityId, string? Change, string? OccurredAt)` (all nullable so the adapter can report missing fields itself), both with `[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]`; `ChangeBatchResult(int Stored, int Repeats)`; register all three in `ConnectorJsonContext` (research R13)
- [X] T027 [US1] Use case `src/ShopConnector/Application/Events/AcceptCatalogChanges.cs` (research R1, R5): `HandleAsync(IReadOnlyList<CatalogChange> changes, CancellationToken cancellationToken = default)` → `AcceptResult`; takes `receivedAt` from `TimeProvider`; calls `ICatalogChangeOutbox.AddNewAsync`; never calls the shop or the broker (FR-008); validation rules are added in US3 (T045), until then it assumes a parsed batch; register in `src/ShopConnector/Application/ApplicationServices.cs`
- [X] T028 [US1] Outbound adapter `src/ShopConnector/Persistence/EfCatalogChangeOutbox.cs` implementing `ICatalogChangeOutbox` with the five fixed queries of data-model "Queries" (all precompilable, research R3): `AddNewAsync` in one transaction reads existing ids (`Where(e => ids.Contains(e.EventId)).Select(e => e.EventId)`), inserts the rest one row per `SaveChangesAsync` (EF would order one `SaveChanges` by key, the sequence must follow the batch), `OccurredAt` and `ReceivedAt` converted to UTC, commits; on `DbUpdateException` with `PostgresException.SqlState == "23505"` clears the context and runs the whole step again (up to 3 attempts), counting the then-existing ids as repeats (research R5); `TakePendingAsync` (`Where(PublishedAt == null).OrderBy(Sequence).Take(max)`, `AsNoTracking`); `MarkPublishedAsync` (`ExecuteUpdateAsync`); `PurgePublishedBeforeAsync` (`ExecuteDeleteAsync`); `IsReachableAsync` (false while unprepared, otherwise `OutboxEvents.AnyAsync` within 2 s, so a lost table is noticed too); maps `NpgsqlException`, `TimeoutException`, `PostgresException` (except SQLSTATE class 22, refused data: a bug, not an outage), a `DbUpdateException` or `InvalidOperationException` wrapping one of those, and an unprepared store (T020 flag) to `EventStoreUnavailableException`; on `42P01` (undefined table) marks the store lost (T020) so it is prepared again; register as scoped in `AddConnectorPersistence`
- [X] T029 [P] [US1] Message format `src/ShopConnector/Messaging/CatalogEventMessage.cs` and `src/ShopConnector/Messaging/MessagingJsonContext.cs` (camelCase, source-generated): body fields `eventId`, `entityType`, `entityId`, `change`, `occurredAt`, `receivedAt` exactly as data-model "CatalogEvent" (timestamps formatted `yyyy-MM-ddTHH:mm:ss.FFFFFFFZ` in UTC); `CatalogEventMessage.From(PendingChange)`; `CatalogEventRouting.cs` with the exchange name `catalog.events.v1`, `RoutingKey(change)` = `<entityType>.<change>` and `Type(change)` = `catalog.<entityType>.<change>` (research R7)
- [X] T030 [US1] Outbound adapter `src/ShopConnector/Messaging/RabbitMqCatalogEventPublisher.cs` implementing `ICatalogEventPublisher` (research R7, R8): a singleton that creates the connection lazily from `CONNECTOR_BROKER_URL` (`ConnectionFactory { Uri, RequestedConnectionTimeout = 3 s, RequestedHeartbeat = 5 s, AutomaticRecoveryEnabled = false }`), opens one channel with `CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true)`, declares exchange `catalog.events.v1` (`topic`, durable, not auto-delete) on every new connection; `PublishAsync` sends with `mandatory: false`, `BasicProperties { Persistent = true, ContentType = "application/json", MessageId = eventId, Type, Timestamp = new AmqpTimestamp(receivedAt.ToUnixTimeSeconds()) }`, the body from `CatalogEventMessage`, and returns after the broker's confirm; on a negative confirm (`PublishException` that is not a return) keeps the channel and throws `EventRejectedException`; on any other failure (connection, timeout) disposes the channel and connection so the next call reconnects, and throws `EventBrokerUnavailableException`; `IsReachableAsync` opens (or reuses) a connection within 2 s; disposes on host stop; register in `AddConnectorMessaging`
- [X] T031 [US1] Use case `src/ShopConnector/Application/Events/PublishPendingChanges.cs` (research R6): `HandleAsync(CancellationToken cancellationToken = default)` → number published or skipped; takes up to 100 pending changes, publishes them one by one in sequence order, stops at the first `EventBrokerUnavailableException` or `EventRejectedException`; a refusal is counted per event in the singleton `EventRejections`, and at the 5th in a row (`MaxRejections`) the event is skipped instead: logged as an error and marked like a published one, so it cannot hold up later events (research R6); marks the confirmed and skipped ones published (time from `TimeProvider`) with one `MarkPublishedAsync` even when it stopped early, then rethrows the failure; register it and `EventRejections` in `ApplicationServices.cs`
- [X] T032 [US1] Inbound adapter `src/ShopConnector/Worker/OutboxPublisherService.cs` (a `BackgroundService` registered in `AddConnectorWorker`, research R6): loop while not stopping: wait until the store is prepared (T020); create a DI scope, call `PublishPendingChanges`; when it published a full batch loop at once, when nothing was pending wait 500 ms (via `TimeProvider`-free `Task.Delay`, so the fake clock in clean-up tests does not stall publishing); after `EventBrokerUnavailableException`, `EventStoreUnavailableException` or `EventRejectedException` log a warning and back off 1, 2, then 5 s, resetting after a success; never ends on an exception other than cancellation
- [X] T033 [US1] Inbound adapter `src/ShopConnector/Api/EventEndpoints.cs`: `POST /events` in the `/v1` group, `RequireAuthorization("events:write")`, request body limit 256 KB (`WithMetadata(new RequestSizeLimitAttribute(262_144))` or `IHttpMaxRequestBodySizeFeature`), parses `ChangeBatch` into `CatalogChange` values (lower-case `product`/`category`, `changed`/`deleted`; `occurredAt` parsed with `DateTimeOffset.TryParseExact` against ISO 8601 forms that include `Z` or an offset, then converted to UTC; a lower-case `t`/`z` is upper-cased and a fraction longer than 7 digits cut to 7 first, as RFC 3339 allows them; research R13), calls `AcceptCatalogChanges`, answers `202 Accepted` with `ChangeBatchResult`; OpenAPI metadata (tag `Events`, name `PostEvents`, summary, `Produces<ChangeBatchResult>(202)`, the problem responses 400/401/403/503, and a plain 413); a body over the limit answers a bare `413`, a body that breaks off `invalid-request`; map it in `MapConnectorApi` in `src/ShopConnector/Api/ApiServices.cs`
- [X] T034 [US1] Regenerate `contracts/shop-connector.v1.json` with the existing drift test in update mode (`UPDATE_CONTRACT=1 dotnet test tests/ShopConnector.UnitTests --filter Contract`) and review the diff: only the new operation and its schemas are added (catalog operations unchanged)

**Checkpoint**: T021–T025 pass; a consumer receives every posted notification once, with fields unchanged (MVP part 1).
The endpoint does not validate yet (US3): an over-long value reaches the database and fails there

---

## Phase 4: User Story 2 - No notification is lost when the broker or the storage is down (Priority: P1)

**Goal**: A broker outage never reaches senders and stored events are published by themselves once the broker returns
(also after a connector restart); a storage outage answers a retryable 503; catalog reads are unaffected; published
events are cleaned up after 7 days and pending ones never

**Independent Test**: Post to a connector whose broker is unreachable and get 202; restart that connector against the
reachable broker and see the events arrive; post to one whose database is unreachable and get
`503 event-store-unavailable` with `Retry-After` within 10 s while its catalog reads still answer

### Tests for User Story 2 ⚠️

- [X] T035 [P] [US2] Integration tests `tests/Shop.IntegrationTests/Connector/Events/OutageTests.cs` (US2 scenarios 1, 3, 4, 5; SC-004; FR-005; FR-013): a connector instance with the broker URL at `UnreachableAddress` accepts a batch (202, `stored` n) and its catalog reads work; disposing it and starting a new instance on the same database with the shared broker publishes those pending events to a queue bound before the restart, without anyone posting again (restart scenario); an instance with the database at `UnreachableAddress` answers a post with `503`, problem type `event-store-unavailable`, `Retry-After: 5`, within 10 s, and its catalog reads still work; an instance started against a fresh empty database on the shared server (created by the test with a unique name and the `connector` user as owner) prepares the schema itself and accepts a batch; an instance whose database container (`RestartableContainer.Postgres()`) is stopped before the instance starts starts anyway, serves catalog reads and answers 503 to a post, and after the container is started the same instance accepts the same batch with 202 within 15 s, without a restart (schema prepared by T020's retries, FR-013). Every instance here gets its own database (T014)
- [X] T036 [P] [US2] Second scenario in `tests/Shop.IntegrationTests/Connector/Events/BrokerRestartTests.cs` (US2 scenario 2, SC-005): connector instance on its own `RestartableContainer.Broker()` and its own database (T014) with a durable queue bound; stop the broker; post a batch (202); start the broker; all events arrive within 30 s with nobody posting again; the order of arrival equals the order posted
- [X] T037 [P] [US2] Integration test `tests/Shop.IntegrationTests/Connector/Events/CleanupTests.cs` (FR-007, research R11): a connector instance on its own database (T014) with `new FakeTimeProvider(DateTimeOffset.UtcNow)`; post a batch and wait until it is delivered; advance the fake clock by 7 days minus a minute (this passes at least one hourly purge, T039), then poll `StoredEventIdsAsync` for up to 5 s: the ids are still stored and re-posting them counts as repeats; advance it past 7 days and poll again: the ids are gone and re-posting stores them anew; an instance with the broker unreachable, a posted batch and the clock advanced 30 days: the pending ids are still stored after the purge

### Implementation for User Story 2

- [X] T038 [US2] Problem `event-store-unavailable` (FR-012, data-model "Problems"): in `src/ShopConnector/Api/Problems.cs` add the type constant, include it in `Types`, add `WriteEventStoreUnavailableAsync` (503, `Retry-After: 5`, trace id like the others); map `EventStoreUnavailableException` to it in the exception handler in `src/ShopConnector/Api/ApiServices.cs` (or its `ExceptionHandler` class); write `docs/connector/errors/event-store-unavailable.md` in the style of `docs/connector/errors/shop-unavailable.md` (when, what to do: keep the batch and retry the same batch after `Retry-After`; repeats are safe)
- [X] T039 [US2] Use case `src/ShopConnector/Application/Events/PurgePublishedChanges.cs`: `HandleAsync(CancellationToken cancellationToken = default)` deletes entries published before `now - 7 days` (`TimeProvider`), returns the count; never touches pending entries (the query filters `PublishedAt != null`); register in `ApplicationServices.cs`; in `OutboxPublisherService` run it once at start (after the store is prepared) and then every hour with `await Task.Delay(TimeSpan.FromHours(1), timeProvider, stoppingToken)`, so advancing the fake clock in T037 runs it; only this wait uses the injected `TimeProvider`, the publishing wait stays real time (T032); log the count at information level when non-zero; a failure is logged and retried at the next run
- [X] T040 [US2] Harden timeouts and recovery and make T035–T037 pass: confirm the `Timeout=3`/`Command Timeout=5` defaults reach the connection string, that `RabbitMqCatalogEventPublisher` reconnects after a broker restart (no stale channel kept), that `OutboxPublisherService` back-off is capped at 5 s, and that neither the database nor the broker is touched on start-up paths other than the two background services (catalog reads and start-up never wait on them, FR-013)

**Checkpoint**: T035–T037 pass; with US1 this is the full MVP: nothing confirmed is lost

---

## Phase 5: User Story 3 - Invalid notifications and unauthorized senders are rejected (Priority: P2)

**Goal**: Whole-batch validation that names every problem by position and stores nothing for an invalid batch; keys
are enforced by scope with a `forbidden` problem naming the missing scope

**Independent Test**: Post a batch mixing valid and invalid notifications and get `400 invalid-request` listing each
problem, with nothing stored or delivered; call both operations with no key, an unknown key and keys holding each scope
and both, and check each answer

### Tests for User Story 3 ⚠️

- [X] T041 [P] [US3] Unit tests `tests/ShopConnector.UnitTests/EventValidationTests.cs` through the in-memory connector of `UnitTest` (the database is unreachable there, so a 400 proves validation runs before storage): each rule answers `400 invalid-request` with the exact error key: `eventId` missing, empty, 101 characters → `events[i].eventId`; `entityType` missing or `order` → `events[i].entityType`; `entityId` missing, empty, 256 characters → `events[i].entityId`; a control character (NUL, escape, new line) in `eventId` or `entityId` → that field; an unpaired surrogate escape → `body`; `change` missing or `created` → `events[i].change`; `occurredAt` missing, not a date, or without zone (`2026-12-20T10:00:00`) → `events[i].occurredAt`; 0 and 101 events, or `events` missing → `events`; the same `eventId` twice → the later position's `events[i].eventId`; an unknown property, a body that is not JSON, or JSON `null` → `body` (or the property's path if the serializer gives it); a batch with problems at positions 0 and 3 lists both; boundary values (100 characters, 255 characters, 100 events, an `occurredAt` in 1990 or in 2090, a lower-case `t`/`z`, 9 fraction digits, a surrogate pair in `entityId`) are not rejected by validation (they reach the store and answer 503 there). Error keys built only by a helper in `Support/UnitTest.cs`
- [X] T042 [P] [US3] Extend the existing theory `AMissingOrInvalidSettingStopsStartUpAndNamesIt` in `tests/ShopConnector.UnitTests/AuthTests.cs` (FR-011), replacing its `CONNECTOR_API_KEY` rows: `ConnectorOptions.From` refuses with a message naming the variable when no key is configured, a key is blank, a name is blank, two entries share a key, scopes are empty, a scope is unknown (`catalog:write`), a key has a space; accepts one key with both scopes (`catalog:read,events:write`, spaces around commas allowed); refuses a missing or invalid `CONNECTOR_DB_CONNECTION_STRING` and `CONNECTOR_BROKER_URL` (`http://…`); the messages never contain a key's value
- [X] T043 [P] [US3] Add rows to the existing theory `AProblemHasTheStandardFieldsAndATypeWithAPage` in `tests/ShopConnector.UnitTests/ProblemTests.cs`: `GET /v1/categories` with the events-only key (403) and `POST /v1/events` with the events key (503, the database is unreachable in unit tests). Only the problem format is checked here (standard fields, trace id, a type with a page); which key may do what is covered once in T044. `EveryProblemTypeHasItsPage` already covers the new pages once T038 and T046 add them to `Problems.Types`
- [X] T044 [P] [US3] Integration tests `tests/Shop.IntegrationTests/Connector/Events/RejectionTests.cs` (US3 scenarios 1, 3, 4, 5; SC-007): key scopes are checked once here; a batch with one valid and two invalid notifications answers 400 (which fields it names is covered by T041), none of its ids is stored (`StoredEventIdsAsync`) and nothing arrives in a bound queue; posting with no key and with an unknown key answers 401 and stores nothing; posting with the catalog key answers 403 with `scope` `events:write` and stores nothing; listing categories with the events key answers 403 `scope: catalog:read`; the key with both scopes lists categories and posts a batch successfully

### Implementation for User Story 3

- [X] T045 [US3] Validation (FR-002, FR-003, research R13): in `src/ShopConnector/Api/EventEndpoints.cs` collect every parse problem (missing field, unknown enum value, `occurredAt` without zone or unparseable) as `ChangeError(index, field, message)` without stopping at the first; in `src/ShopConnector/Application/Events/AcceptCatalogChanges.cs` validate the shared rules over the whole batch before touching the store — count 1–100 (field `events`), `eventId` 1–100 characters, `entityId` 1–255 characters, neither with control characters or unpaired surrogates (they would fail in storage on every retry), distinct event ids (the later duplicate named) — and return `AcceptResult` with `Errors` and no call to `ICatalogChangeOutbox` when any rule fails; the endpoint merges both lists and answers `Problems.InvalidRequest` with keys `events[<i>].<field>`, `events` or `body`; add a JSON exception path so a body that is not valid JSON or has an unknown property answers `invalid-request` with key `body` (catch `BadHttpRequestException`/`JsonException` from binding, or read the body with `ReadFromJsonAsync` and the source-generated type info inside the handler)
- [X] T046 [US3] Problem `forbidden` (FR-011, FR-012): in `src/ShopConnector/Api/Problems.cs` add the type, include it in `Types`, add `WriteForbiddenAsync(HttpContext, string scope)` (403, extension `scope`, trace id); override `HandleForbiddenAsync` in `src/ShopConnector/Api/Authentication/ApiKeyAuthenticationHandler.cs` to write it, taking the required scope from the endpoint's authorization policy name (`context.GetEndpoint()?.Metadata.GetOrderedMetadata<IAuthorizeData>()`); add the 403 response to the catalog endpoints' OpenAPI metadata (the events endpoint declares it in T033), then regenerate `contracts/shop-connector.v1.json` (`UPDATE_CONTRACT=1 dotnet test tests/ShopConnector.UnitTests --filter Contract`) and check that only the 403 responses and the problem references were added; write `docs/connector/errors/forbidden.md` (when it happens, which scope each operation needs, ask for a key with that scope)

**Checkpoint**: T041–T044 pass; every operation's scopes are enforced and every invalid batch is refused whole

---

## Phase 6: User Story 4 - The database server and the broker run with the rest of the environment (Priority: P2)

**Goal**: One command brings up PostgreSQL (with the connector's database and user), RabbitMQ and a connector whose
health shows both; the development override opens their ports on localhost; the default keeps them private

**Independent Test**: From a clean clone run `docker compose up -d`; health answers `ok` for shop, event store and
broker; with the dev override a consumer on the host can bind a queue and receive an event; the default configuration
publishes no port for either

### Tests for User Story 4 ⚠️

- [X] T047 [P] [US4] Extend `tests/Shop.IntegrationTests/ComposeConfigTests.cs` (US4 scenario 3, FR-016): the default configuration publishes no port for `postgres`, `postgres-setup` and `rabbitmq`; the development override publishes `5432`, `5672` and `15672` bound to `127.0.0.1` on the ports from `POSTGRES_PORT`, `RABBITMQ_PORT`, `RABBITMQ_MANAGEMENT_PORT` (set them in the helper's environment like the existing ports); the connector `depends_on` `postgres-setup` with `service_completed_successfully` and `rabbitmq` with `service_healthy`; the connector's environment has `CONNECTOR_KEYS__0__…` (scope `catalog:read`) and `CONNECTOR_KEYS__1__…` (scope `events:write`) and no `CONNECTOR_API_KEY`
- [X] T048 [P] [US4] Integration tests `tests/Shop.IntegrationTests/DatabaseServerTests.cs` against the `ShopStack` PostgreSQL (US4 scenarios 1 and 4, FR-015): the `connector` user connects to database `connector` and is refused on `postgres` and `template1`; running `infra/postgres/setup.sh` a second time, with an extra service line added through an environment override or a test copy of the script, keeps a row written before it in `connector` and creates the new database and user, which cannot connect to `connector`
- [X] T049 [P] [US4] Integration tests in `tests/Shop.IntegrationTests/Connector/HealthTests.cs` (US4 scenarios 1 and 2, FR-014): the shared connector reports `status` `ok`, `shop`, `eventStore` and `broker` all `ok`; an instance with the broker at `UnreachableAddress` reports `degraded`, `broker` `unavailable`, `eventStore` `ok`, still 200; an instance with the database at `UnreachableAddress` reports `eventStore` `unavailable`; each answers within 5 s; the existing shop-unavailable health test stays as is

### Implementation for User Story 4

- [X] T050 [P] [US4] Use cases `src/ShopConnector/Application/Health/CheckEventStore.cs` (`ICatalogChangeOutbox.IsReachableAsync`, 2 s limit, false on `EventStoreUnavailableException`) and `src/ShopConnector/Application/Health/CheckBroker.cs` (`ICatalogEventPublisher.IsReachableAsync`, 2 s limit, false on `EventBrokerUnavailableException`), modelled on `CheckShop.cs`; register both in `ApplicationServices.cs` (`CheckEventStore` scoped if the outbox is scoped)
- [X] T051 [US4] Extend health (research R10, data-model "Health"): `Health(string Status, string Shop, string EventStore, string Broker)` in `src/ShopConnector/Api/Contract/ContractTypes.cs`; `src/ShopConnector/Api/HealthEndpoints.cs` runs the three checks in parallel and sets `status` `ok` only when all three are `ok`, else `degraded`, always 200; `src/ShopConnector/Hosting/HealthCheckCommand.cs` unchanged (the container stays healthy while a dependency is down); update `ConnectorHealth` parsing in `tests/Shop.IntegrationTests/Support/Connector.cs` and any health helper in `tests/ShopConnector.UnitTests/Support/UnitTest.cs`; regenerate `contracts/shop-connector.v1.json` (as T034) and check only the two fields were added
- [X] T052 [US4] Add to `docker-compose.yml` (research R2, FR-015, FR-016): service `postgres` (`postgres:17-alpine`, `POSTGRES_PASSWORD: ${POSTGRES_PASSWORD:-local-demo-postgres-password-change-me}`, named volume `postgres-data`, health check `pg_isready -U postgres`, no ports, `restart: unless-stopped`); one-shot service `postgres-setup` (same image, `depends_on: postgres: service_healthy`, mounts `./infra/postgres/setup.sh` read-only, `entrypoint`/`command` running it with `PGHOST=postgres`, `PGUSER=postgres`, `PGPASSWORD`, `CONNECTOR_DB_PASSWORD: ${CONNECTOR_DB_PASSWORD:-local-demo-connector-db-password-change-me}`, `restart: "no"`); service `rabbitmq` (`rabbitmq:4-management-alpine`, `RABBITMQ_DEFAULT_USER`/`RABBITMQ_DEFAULT_PASS` from `${RABBITMQ_USER:-connector}`/`${RABBITMQ_PASSWORD:-local-demo-rabbitmq-password-change-me}`, named volume `rabbitmq-data`, health check `rabbitmq-diagnostics -q ping`, no ports, `restart: unless-stopped`); connector: replace `CONNECTOR_API_KEY` with `CONNECTOR_KEYS__0__NAME: services`, `CONNECTOR_KEYS__0__KEY: ${CONNECTOR_API_KEY:-local-demo-connector-key-change-me}`, `CONNECTOR_KEYS__0__SCOPES: catalog:read`, `CONNECTOR_KEYS__1__NAME: shop`, `CONNECTOR_KEYS__1__KEY: ${CONNECTOR_EVENTS_KEY:-local-demo-connector-events-key-change-me}`, `CONNECTOR_KEYS__1__SCOPES: events:write`; add `CONNECTOR_DB_CONNECTION_STRING` (`Host=postgres;Database=connector;Username=connector;Password=${CONNECTOR_DB_PASSWORD:-…}`) and `CONNECTOR_BROKER_URL` (`amqp://${RABBITMQ_USER:-connector}:${RABBITMQ_PASSWORD:-…}@rabbitmq:5672/`); `depends_on` `postgres-setup: service_completed_successfully` and `rabbitmq: service_healthy` (start order only; the connector itself tolerates either being down later); comments in the file's existing style
- [X] T053 [P] [US4] Add to `docker-compose.dev.yml`: `postgres` `127.0.0.1:${POSTGRES_PORT:-5432}:5432`; `rabbitmq` `127.0.0.1:${RABBITMQ_PORT:-5672}:5672` and `127.0.0.1:${RABBITMQ_MANAGEMENT_PORT:-15672}:15672`; update the header comment
- [X] T054 [P] [US4] Add to `.env.example`, commented like the existing entries: `POSTGRES_PASSWORD`, `CONNECTOR_DB_PASSWORD`, `RABBITMQ_USER`, `RABBITMQ_PASSWORD`, `CONNECTOR_EVENTS_KEY` (the shop-side sender's key, scope `events:write`), `POSTGRES_PORT`, `RABBITMQ_PORT`, `RABBITMQ_MANAGEMENT_PORT` (dev override only); change the `CONNECTOR_API_KEY` comment to say it is the services' `catalog:read` key
- [X] T055 [US4] Extend `tools/smoke-test.sh`: wait for `postgres` and `rabbitmq` healthy and `postgres-setup` exited 0; after the connector is healthy, check `/v1/health` (through `docker compose exec connector /app/shop-connector healthcheck` or a `curl` container on the network, as the script already does for the connector) reports `eventStore` and `broker` `ok`
- [X] T056 [US4] Add `infra/` to the "code" and the Docker-change detection where needed in `.github/workflows/pull-request.yml` (a change to `infra/postgres/setup.sh` must run the tests; add `shellcheck` of `infra/postgres/setup.sh` next to the PHP syntax check if `tools/check-changed.sh` does not already lint shell scripts)

**Checkpoint**: T047–T049 pass; `tools/smoke-test.sh` passes from a clean clone (SC-009)

---

## Phase 7: Polish & Cross-Cutting Concerns

**Purpose**: Documentation (FR-018), final checks of AOT, contracts and the quickstart

- [X] T057 [P] Write `docs/connector/events.md` from `specs/005-catalog-events/contracts/catalog-events.md` and `contracts/events-api.md`: what events are for; for senders (the next feature and other shops' adapters): the request, limits, `stored`/`repeats`, retrying the same batch on 503 and on network errors, choosing stable event ids, reporting a SKU or slug change as delete + change, reporting only the category on a category change; for consumers: exchange, routing keys, binding a durable quorum queue, the six rules, deduplication by `message_id`, starting with a full read; guarantees (at-least-once, no order, deduplication window 7 days after publishing, nothing kept for unsubscribed consumers); a short consumer example in Python with `aio-pika` or `pika`; links to the AsyncAPI and schema files
- [X] T058 [P] Write `docs/database.md`: the shared PostgreSQL server, one database and user per service, `CONNECT` revoked from `PUBLIC`, `infra/postgres/setup.sh` runs on every `up`, how a new service adds its line and password variable without wiping the volume, how the connector's schema is applied (`schema.sql` from EF migrations at start-up, `UPDATE_SCHEMA=1` to regenerate), the dev-override ports; the shop keeps MariaDB and why
- [X] T059 [P] Update `docs/connector/README.md`: the events operation and scopes (`catalog:read`, `events:write`), the `CONNECTOR_KEYS__…` configuration replacing `CONNECTOR_API_KEY`, the new configuration variables, the health fields, the two new error pages, that the connector is no longer stateless (it stores notifications, never catalog data), links to `events.md` and `docs/database.md`
- [X] T060 [P] Update `docs/architecture.md`: replace "Where catalog events would go" with the real layout (`Application/Events` use cases and ports, `Api/EventEndpoints`, `Worker/OutboxPublisherService` and `EventStoreSetupService`, `Persistence/`, `Messaging/`) and the new architecture rules from T018
- [X] T061 [P] Update `README.md` (feature 005 in the roadmap/overview, the new services in the environment, the RabbitMQ management page with the dev override), `CLAUDE.md` (features list: `005-catalog-events`; the catalog search service still comes next), `tests/README.md` (where events tests go, `EventBroker`, `RestartableContainer`, one database per extra connector instance, `FakeTimeProvider` for clean-up only, `UPDATE_SCHEMA=1`)
- [X] T062 Verify Native AOT end to end: `docker compose build connector` builds with zero new AOT/trim warnings that are not suppressed with a documented reason next to the suppression (research R3); `dotnet build --configuration Release` and `dotnet format InternetShop.slnx --verify-no-changes` pass
- [X] T063 Run all automated checks: `dotnet test tests/ShopConnector.UnitTests`, `dotnet test tests/Shop.IntegrationTests`, `tools/smoke-test.sh`; then walk through `specs/005-catalog-events/quickstart.md` steps 1–13 by hand with the dev override and fix any step that does not match (update quickstart.md only if the documented behaviour was wrong, not the code)

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: T001, T002 first; T003 (AOT spike) gates everything that builds on EF Core and RabbitMQ.Client
- **Foundational (Phase 2)**: after Setup; blocks all stories
  - T004 before T013 (the test stack runs the setup script)
  - T005 → T006 → T007 (configuration, then authentication, then the test helpers that configure them)
  - T008, T009 → T010 → T011 → T012; T010 → T019 → T020
  - T013 → T014, T017; T015, T016 parallel to T014
- **US1 (Phase 3)**: after Foundational
- **US2 (Phase 4)**: after US1 (it hardens the same outbox, publisher and worker; the restart test reuses US1's publishing)
- **US3 (Phase 5)**: after US1; independent of US2
- **US4 (Phase 6)**: health (T049–T051) needs the adapters from US1 (T028, T030); compose tasks (T052–T056) only need
  Foundational and can start any time after it
- **Polish (Phase 7)**: after all stories

### User Story Dependencies

- **US1 (P1)**: Foundational only — the MVP's first half
- **US2 (P1)**: builds on US1's outbox, publisher and worker — the MVP's second half
- **US3 (P2)**: after US1: T045 extends `EventEndpoints.cs` (T033) and `AcceptCatalogChanges.cs` (T027), and T044 posts through the endpoint; independent of US2
- **US4 (P2)**: Foundational for the environment; US1 adapters for health

### Within Each User Story

- Tests first and failing; contract files (T021) before the contract test (T022)
- Contract types and messages before adapters; adapters before use cases that need them registered; use cases before
  the endpoint and the worker
- Regenerate `contracts/shop-connector.v1.json` after the endpoint or health shape changes (T034, T046, T051)

### Parallel Opportunities

- Setup: T002 alongside T001
- Foundational: T008 and T009; T012 with T013; T015, T016 and T018 alongside each other
- US1: T021–T025 together; T026 and T029 together
- US2: T035–T037 together
- US3: T041–T044 together
- US4: T047–T049 together; T050, T053, T054 together; the compose work (T052–T056) can run alongside US2 or US3
- Polish: T057–T061 together

---

## Parallel Example: User Story 1

```bash
# Contract and tests together:
Task: "Create contracts/catalog-event.v1.schema.json and contracts/catalog-events.v1.asyncapi.yaml"
Task: "Unit test tests/ShopConnector.UnitTests/EventContractTests.cs"
Task: "Integration tests tests/Shop.IntegrationTests/Connector/Events/DeliveryTests.cs"
Task: "Integration tests tests/Shop.IntegrationTests/Connector/Events/RepeatTests.cs"
Task: "Integration test tests/Shop.IntegrationTests/Connector/Events/BrokerRestartTests.cs (survives restart)"

# Then the independent types together:
Task: "Contract types in src/ShopConnector/Api/Contract/ContractTypes.cs"
Task: "Message format in src/ShopConnector/Messaging/CatalogEventMessage.cs"
```

## Parallel Example: User Story 4

```bash
Task: "Extend tests/Shop.IntegrationTests/ComposeConfigTests.cs"
Task: "Integration tests tests/Shop.IntegrationTests/DatabaseServerTests.cs"
Task: "Health integration tests in tests/Shop.IntegrationTests/Connector/HealthTests.cs"
```

---

## Implementation Strategy

### MVP First (US1 + US2)

1. Phase 1, including the AOT spike (T003): decide AOT or the JIT exit before building on EF Core
2. Phase 2: configuration, ports, schema, test stack
3. Phase 3 (US1): events reach a consumer → **validate**: T021–T025 pass
4. Phase 4 (US2): no confirmed event is lost → **validate**: T035–T037 pass
5. Stop here for a demo: senders can report changes and consumers receive them reliably

### Incremental Delivery

1. Setup + Foundational → the connector builds with scoped keys and starts without its new dependencies
2. US1 → delivery and deduplication
3. US2 → outages, restarts, clean-up
4. US3 → validation and `forbidden`
5. US4 → environment, health, smoke test
6. Polish → docs, AOT check, quickstart walk-through, then one PR for the feature

---

## Notes

- [P] tasks = different files, no dependencies on unfinished tasks
- The connector must keep starting and serving catalog reads with PostgreSQL or RabbitMQ down at every checkpoint
- Never start two connectors on the same outbox database at the same time (spec Assumptions: one instance); tests give each extra instance its own database
- Every checkpoint passes the whole unit test suite, including the contract drift test
- Never commit real keys or passwords; every default in compose ends in `-change-me`
- Commit after each task or logical group; push per the PR rules in the constitution

## Implementation notes

- **T003**: the AOT spike failed at publish, so the JIT exit was taken (research R3). T062 became: the JIT image builds
  without warnings, and the Release build and format check pass.
- **T020**: `ExecuteSqlRawAsync` and the readiness flag stay in `Persistence` (the architecture rules of T018 forbid
  `Worker` → `Persistence`); the outbox port gained `PrepareAsync`, called through the use case `PrepareEventStore`.
- **T028**: rows are inserted one `SaveChanges` at a time inside the transaction, because EF orders the rows of one
  `SaveChanges` by key and the sequence must follow the batch's order (found by T036).
- **T050/T051** were done during US1: the test stack waits for health `eventStore: ok` (reachable and schema prepared)
  before a test posts.
