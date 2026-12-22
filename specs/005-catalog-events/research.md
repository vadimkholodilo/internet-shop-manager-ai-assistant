# Research: Catalog Change Events

Decisions behind [plan.md](plan.md). The product choices (push from the shop side, identifier-only events, RabbitMQ
over Kafka, an outbox in the connector, deduplication by event id, 7-day retention, scoped keys, one shared database
server) were made in the design discussion and are recorded in the spec's Clarifications; they are not argued again
here.

## R1. Flow: outbox in the connector

- **Decision**: `POST /v1/events` validates the batch (use case `AcceptCatalogChanges`), stores the new notifications in
  the connector's PostgreSQL database in one transaction and answers `202 Accepted` with `{stored, repeats}`. A
  background service (`OutboxPublisherService`) repeatedly calls the use case `PublishPendingChanges`, which takes the
  oldest unpublished notifications, publishes them to RabbitMQ with publisher confirms and marks them published. A third
  use case, `PurgePublishedChanges`, deletes notifications published more than 7 days ago.
- **Rationale**: the classic transactional outbox. The HTTP answer depends only on the database, so a broker outage
  never bounces a sender (spec US2); the publisher retries until the broker confirms, so nothing confirmed is lost; the
  table doubles as the deduplication index (FR-004).
- **Alternatives**: publish inside the request and answer only after the broker confirms (the spec's first version;
  storing would add little); hand each request's events to an in-memory queue (lost on restart).

## R2. Database server: one PostgreSQL for the project's services

- **Decision**: one `postgres` service (`postgres:17-alpine`) with a named volume. A one-shot `postgres-setup` service
  (same image) runs `infra/postgres/setup.sh` on every `up`: for each service listed in it, it creates the role and the
  database if they do not exist, makes the role the database owner, and revokes `CONNECT` on every database (the
  services' and the default `postgres` one) from `PUBLIC`, so each service's user reaches only its own database. Passwords come from the environment (`CONNECTOR_DB_PASSWORD`).
  The connector starts after `postgres-setup` completed successfully. The shop keeps MariaDB.
- **Rationale**: one server instead of one per service keeps the environment light (about 30 MB idle). An idempotent
  setup job, rather than `docker-entrypoint-initdb.d` (which runs only on an empty volume), lets a later service add its
  database to an existing volume without wiping it (spec US4.4, FR-015). Separate databases and roles keep services from
  reading each other's data (Principle I).
- **Alternatives**: a server per service (heavier, the reason for the user's request); `initdb.d` scripts (adding a
  database later needs `down -v`); one database with a schema per service (weaker isolation, and nothing gained).
  OpenCart cannot move to PostgreSQL: it installs only on MySQL-compatible databases.

## R3. EF Core with Native AOT

- **Decision**: EF Core 10.0.16 with `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4, keeping the connector's Native AOT
  publish (user decision). EF's Native AOT support is experimental in EF 10; it needs:
  - a compiled model and precompiled queries, produced at publish time by `Microsoft.EntityFrameworkCore.Tasks`
    (`<EFOptimizeContext>true</EFOptimizeContext>`); the build fails if a query cannot be precompiled, so dynamic
    queries are not allowed and every query is a fixed LINQ expression;
  - `ExecuteUpdateAsync` and `ExecuteDeleteAsync` for marking and purging (no tracking round trips);
  - no runtime migrations (`Database.MigrateAsync` is not supported under AOT), see R4.
  `Microsoft.EntityFrameworkCore.Design` is referenced with `PrivateAssets=all` for the `dotnet ef` tool only. The AOT
  and trim analyzers stay on; every warning they raise is fixed or, if it comes from EF itself and is documented as
  safe with a compiled model, suppressed with the reason next to it.
- **Rationale**: EF gives the familiar migrations workflow and typed queries; the outbox needs only five fixed queries,
  which is the case EF's AOT mode is built for.
- **Risk and exit**: if the experimental mode blocks the build or misbehaves at run time, the fallback is to publish the
  connector without AOT (a JIT image, `aspnet:10.0` runtime), which changes the Dockerfile and nothing else. The tasks
  include an early spike that publishes the AOT image with the DbContext and runs one insert and one query, before
  anything is built on it.
- **Alternatives**: plain Npgsql with hand-written SQL (fully AOT, no ORM; rejected by the user's choice of EF); EF
  without AOT (the recommended option, declined).

- **Outcome of the spike (2026-12-21, T003): the exit is taken; the connector is now a JIT image.**
  - Publishing with `EFOptimizeContext` first failed because EF's optimize step rebuilds the project with
    `PublishAot=false`, which switches off the request delegate generator while the AOT analyzers stay on (fixable
    with `EnableRequestDelegateGenerator=true`).
  - It then failed in the MSBuild task with "Model building is not supported when publishing with NativeAOT. Use a
    compiled model." With a committed compiled model (`EFScaffoldModelStage=none`) the task's query precompilation
    still failed, with the same error and "The annotation 'Relational:DefaultMappings' cannot be added because an
    annotation with the same name already exists". The same model and queries do precompile through
    `dotnet ef dbcontext optimize --precompile-queries --nativeaot`, but only after rewriting two queries around
    precompiler bugs: `string[].Contains` binds to `MemoryExtensions.Contains(ReadOnlySpan)` under C# 14 and cannot
    be translated (use a `List<string>`), and `SetProperty(e => e.PublishedAt, value)` with a non-nullable value throws
    (use a nullable variable and the lambda form). Committing CLI-generated interceptors would have to be redone after
    every source change, which is too fragile.
  - On the JIT image (`mcr.microsoft.com/dotnet/aspnet:10.0`, `PublishAot` off, no `.Tasks` package, no
    `EFOptimizeContext`), the spike ran against `postgres:17-alpine` and `rabbitmq:4-management-alpine`: insert, the
    `Contains` query, the pending query, `ExecuteUpdateAsync`, `ExecuteDeleteAsync`, `CanConnectAsync` and a confirmed
    publish to a durable topic exchange all worked. Build warnings: none. Npgsql printed "Cannot load library
    libgssapi_krb5.so.2" while probing for GSS encryption; the adapter turns that probe off (`Gss Encryption
    Mode=Disable`) unless the connection string sets it.
  - What changes: `PublishAot`, `IsAotCompatible` and the AOT/trim analyzers are off in the connector project, so EF
    needs no suppressions; the Dockerfile uses the `aspnet` runtime image. The rest of the design stays as it is:
    the fixed queries, `ExecuteUpdate`/`ExecuteDelete` and the idempotent schema script (R4) work the same way on JIT,
    and they keep a later return to AOT open once EF's mode matures. Returning would also need the two query rewrites
    above.

## R4. Schema: EF migrations applied as an idempotent SQL script

- **Decision**: migrations are authored as usual (`dotnet ef migrations add`), and an idempotent script is generated from
  them (`dotnet ef migrations script --idempotent`) into `src/ShopConnector/Persistence/Schema/schema.sql`, embedded in
  the binary. At start-up, a hosted service (`EventStoreSetupService`) runs the script with `ExecuteSqlRawAsync`; until
  it has succeeded, accepting events answers `event-store-unavailable` and the publisher waits. It retries with backoff
  (1, 2, 5, then every 5 s), so a database that comes up late is prepared without a restart (FR-013). If the table is
  found missing later (`42P01`: the database was recreated or the table dropped under a running connector), the store
  is marked unprepared and the same service prepares it again; because the idempotent script decides from
  `__EFMigrationsHistory`, a history left without its table is cleared first.
- **Drift check**: a unit test (no database) fails if the model has changes without a migration
  (`HasPendingModelChanges`) or if the committed script differs from the one generated from the migrations
  (`IMigrator.GenerateScript` with the idempotent option); run with `UPDATE_SCHEMA=1` it rewrites the script, like the
  OpenAPI drift test.
- **Rationale**: the supported way to migrate under AOT, with no extra container; the idempotent script is safe to run
  on every start.
- **Alternatives**: a migration bundle in a separate job (bundles are not AOT, and an extra image); applying the script in
  `postgres-setup` (mixes the server setup with one service's schema, and the connector's user would not own its tables).

## R5. Storing and deduplicating

- **Decision**: table `outbox_events`, primary key `event_id`. Accepting a batch, in one transaction: read which of the
  batch's event ids already exist (`Where(e => ids.Contains(e.EventId))`), insert the rest, commit. If a concurrent
  request inserted one of the same ids in between, the commit fails with a unique violation (`23505`); the use case runs
  the whole step again once, and the second pass counts those ids as repeats. Connection timeout 3 s and command timeout
  5 s, so an unreachable database answers 503 well within 10 s (SC-004).
- **Rationale**: only fixed EF queries (R3); correct under concurrency through the primary key; the retry is rare.
- **Alternatives**: `INSERT … ON CONFLICT DO NOTHING` through raw SQL (one round trip, but raw SQL with arrays of
  values per row is awkward and bypasses the model); a serializable transaction (heavier, still needs a retry).

## R6. Publishing

- **Decision**: `OutboxPublisherService` (a `BackgroundService`) loops: take up to 100 unpublished notifications ordered
  by `sequence` (an identity column); publish them one by one on a channel with publisher confirmation tracking
  (RabbitMQ.Client 7: `CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled:
  true)`, so `BasicPublishAsync` completes when the broker confirms and throws on a negative confirm); after the batch,
  or at the first failure, mark the confirmed ones published with one `ExecuteUpdateAsync`. When nothing is pending, it
  waits 500 ms; after a broker failure, it backs off 1, 2, then 5 s. A failure stops the batch so the order is kept.
  A negative confirm from a reachable broker (a consumer queue with `x-overflow: reject-publish` that is full) is not an
  outage: the connection is kept, and the event is retried with the same back-off, but after 5 refusals in a row
  (about 13 s) it is marked done without being published and logged as an error, so it cannot hold up every later
  event. This is the one documented exception to at-least-once (`docs/connector/events.md`, consumer rule 6).
- **Rationale**: polling every 500 ms is one indexed query on a partial index and meets SC-003 (2 s) without an
  in-process signal; the 5 s back-off cap meets SC-005 (30 s). Marking after the confirm gives at-least-once: a crash
  between confirm and mark repeats those events, which the contract allows.
- **Alternatives**: a signal from the accept use case to wake the publisher at once (lower latency, one more port; can be
  added later); PostgreSQL `LISTEN/NOTIFY` (same, more moving parts); `FOR UPDATE SKIP LOCKED` to share work between
  instances (one instance is assumed, spec Assumptions).

## R7. RabbitMQ topology and message format

- **Decision**:
  - one durable topic exchange `catalog.events.v1`, declared by the connector on every new connection (declaring is
    idempotent);
  - routing key `<entityType>.<change>`: `product.changed`, `product.deleted`, `category.changed`, `category.deleted`;
    consumers bind their own queues with `product.*`, `category.*` or `#` (FR-009);
  - messages are persistent (`DeliveryMode = Persistent`), `ContentType = application/json`, `MessageId` = event id,
    `Type` = `catalog.<entityType>.<change>`, `Timestamp` = received time; `mandatory` is off, so an event with no bound
    queue is dropped by the broker (spec: events are not kept for future consumers);
  - the body is the JSON in [data-model.md](data-model.md), serialized with a source-generated context.
  The documentation recommends durable quorum queues for consumers, so events waiting in them survive a broker restart.
  A breaking change to the event format gets a new exchange (`catalog.events.v2`), published in parallel for a time.
- **Rationale**: topic routing gives per-entity subscriptions without the connector knowing consumers; the exchange name
  carries the contract version; the AMQP properties let consumers deduplicate (`MessageId`) and route without parsing.
- **Alternatives**: CloudEvents over AMQP (a standard envelope, but a dependency and more fields for no current
  consumer need); one queue declared by the connector (couples the connector to consumers); a fanout exchange (no
  per-entity subscription).

## R8. Broker connection and AOT

- **Decision**: RabbitMQ.Client 7.3.1 (marked trimmable). The adapter (`RabbitMqCatalogEventPublisher`) creates the
  connection lazily on first use and, after any failure, disposes it and creates a new one on the next attempt, so the
  publisher's loop owns recovery and the connector starts without a broker (FR-013). Connection timeout 3 s. The
  address comes from `CONNECTOR_BROKER_URL` (`amqp://user:password@rabbitmq:5672/`). The AOT spike (R3) also publishes
  one message, to confirm the client raises no AOT warnings that matter.
- **Rationale**: one owner of retries instead of the client's automatic recovery plus our loop; simpler to test.
- **Alternatives**: the client's automatic recovery (fine for long-lived consumers, but our loop must handle failures
  anyway); MassTransit or another bus (reflection-heavy, not AOT, far more than one publisher needs).
- **Broker users**: one broker user from the environment for now. Separate broker users per service (the connector only
  allowed to write to `catalog.events.v1`) are a later hardening step, noted in the docs.

## R9. Scoped API keys

- **Decision**: keys are configured as an indexed list, read without the reflection-based binder:
  `CONNECTOR_KEYS__0__NAME`, `CONNECTOR_KEYS__0__KEY`, `CONNECTOR_KEYS__0__SCOPES` (comma-separated), and so on.
  `CONNECTOR_API_KEY` is no longer read by the connector; the compose file maps the existing `.env` variable
  `CONNECTOR_API_KEY` to the `services` key (scope `catalog:read`) and a new `CONNECTOR_EVENTS_KEY` to the `shop` key
  (scope `events:write`). The authentication handler finds the key (fixed-time comparison against each configured key's
  hash) and issues a principal named after the key with one `scope` claim per scope. Two authorization policies,
  `catalog:read` and `events:write`, each require their claim; the catalog endpoint group requires the first, the events
  endpoint the second; the fallback policy (authenticated) stays for anything new. `HandleForbiddenAsync` writes the
  `forbidden` problem. Start-up validation per FR-011.
- **Rationale**: standard ASP.NET Core authorization, as research R4 of feature 004 planned ("authorization can grow
  with policies … without touching endpoints"); the key's name puts the client in the logs.
- **Alternatives**: keep `CONNECTOR_API_KEY` as a shortcut for a read key (two ways to configure the same thing); a JSON
  list in one variable (awkward to write in compose files).

## R10. Health

- **Decision**: `GET /v1/health` gains `eventStore` and `broker`, each `ok` or `unavailable`; `status` is `ok` when the
  shop, the event store and the broker are all reachable, otherwise `degraded`. Always 200, so the container health
  check is unchanged (FR-014). Two new use cases, `CheckEventStore` (can connect within 2 s) and `CheckBroker` (a
  connection can be opened within 2 s), next to `CheckShop`, run in parallel.
- **Rationale**: additive fields, allowed by the connector's compatibility rules; one place shows every dependency.

## R11. Time

- **Decision**: received, published and purge times come from `TimeProvider`, registered in the host. The clean-up
  integration test replaces it with `FakeTimeProvider` (`Microsoft.Extensions.TimeProvider.Testing`) in the in-process
  connector to move time forward 7 days.
- **Rationale**: tests clean-up without waiting or writing to the database; a clock is not a stand-in for the shop or
  the broker (Principle V).

## R12. Event contract and its drift check

- **Decision**: `contracts/catalog-events.v1.asyncapi.yaml` (AsyncAPI 3.0, hand-written) describes the exchange, the
  four routing keys, the AMQP properties, the delivery rules (FR-010), and references the payload schema
  `contracts/catalog-event.v1.schema.json` (JSON Schema 2020-12, `additionalProperties: false`). Drift checks:
  - a unit test serializes a message of each kind with the publisher's code and validates it against the schema
    (`JsonSchema.Net`), and checks that the routing keys and `Type` values the code produces are the ones the AsyncAPI
    file lists;
  - the integration test that receives events checks the routing key and AMQP properties of a real delivery.
  `POST /v1/events` joins the generated OpenAPI document, guarded by the existing drift test.
- **Rationale**: no AOT-compatible generator exists for AsyncAPI in .NET; a small hand-written file plus a schema check
  on the real serializer catches every drift that matters (SC-008).
- **Alternatives**: Saunter (reflection-based, not AOT); no machine-readable contract (FR-010 asks for one).

## R13. Request details

- **Decision**: body `{"events": [ … ]}`; unknown properties rejected (`JsonUnmappedMemberHandling.Disallow` on the
  request types). `occurredAt` is read as a string and must be an ISO 8601 timestamp with `Z` or an offset (a value
  without one is rejected: `DateTimeOffset` parsing would silently assume the server's zone); it is stored and published
  in UTC. Request body limit 256 KB (100 notifications of maximum size fit). Validation errors use the existing
  `invalid-request` problem with keys such as `events[3].entityId`; a body that is not valid JSON answers
  `invalid-request` with the key `body`.
- **Rationale**: precise, position-named errors (FR-003) through the existing problem type.

## R14. Tests

- **Decision**:
  - **Unit** (`tests/ShopConnector.UnitTests`): batch validation rules; key configuration parsing and start-up refusal;
    problem mapping for `forbidden` and `event-store-unavailable`; event message format against the schema (R12); schema
    script drift (R4); architecture rules for the new layers.
  - **Integration** (`tests/Shop.IntegrationTests/Connector/Events/`): the shared `ShopStack` gains a PostgreSQL and a
    RabbitMQ container (Testcontainers 4.16.0 modules), started with the same images and setup script as compose. Tests
    cover: delivery of each kind with fields and AMQP properties; repeats; concurrent identical batches; nothing stored
    for an invalid batch; key scopes on both operations; publish after the broker comes back; publish after a connector
    restart; clean-up after 7 days; event store unavailable; health fields; no shop calls (a connector instance whose
    shop address does not listen still accepts and publishes).
  - Outages use connector instances configured with an address where nothing listens, so the shared containers are
    never stopped. The two scenarios that need a real broker restart (events survive it, publishing resumes after it)
    start their own RabbitMQ container on a host port reserved up front, so the address stays the same after the
    restart.
  - Contract details (paths, JSON names, exchange and routing keys) live only in the `Support` helpers (`Connector`,
    new `EventBroker`), per Principle V.
- **Rationale**: one shared stack, cheap per test; each scenario once, at the level that proves more.
