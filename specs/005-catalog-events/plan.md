# Implementation Plan: Catalog Change Events

**Branch**: `005-catalog-events` | **Date**: 2026-12-20 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/005-catalog-events/spec.md`

## Summary

The connector gains an inbound events path built as a transactional outbox. `POST /v1/events` (scope `events:write`)
validates a batch of 1–100 identifier-only notifications, stores the new ones in the connector's PostgreSQL database
with EF Core (deduplicated by event id) and answers `202 {stored, repeats}`. A background service publishes stored
notifications to a durable RabbitMQ topic exchange, `catalog.events.v1`, with publisher confirms, marks them published,
and deletes them 7 days later. A broker outage no longer reaches senders; a database outage answers
`503 event-store-unavailable`. API keys become a configured list with scopes (`catalog:read`, `events:write`) enforced
by ASP.NET Core authorization policies; a key without the scope gets `403 forbidden`. Health reports the event store and
the broker. The environment gains one PostgreSQL server shared by the project's services (one database and role each,
created by an idempotent setup job) and RabbitMQ. The connector was planned to stay Native AOT, using EF Core's experimental AOT mode
(compiled model, precompiled queries, schema applied from an idempotent script), with a JIT image as the documented
exit. **Update after the AOT spike (T003)**: EF 10's AOT mode failed at publish, so the documented exit was taken: the connector is published as a JIT image (`aspnet:10.0`), see research R3. Consumers get an AsyncAPI document and a JSON Schema for the event. Decisions: [research.md](research.md).

## Technical Context

**Language/Version**: C# on .NET 10 (connector, tests); shell for the database setup job

**Primary Dependencies**: new in the connector: `Microsoft.EntityFrameworkCore` 10.0.16 (with `.Design` for the
tool, private; `.Tasks` was dropped with the AOT exit, research R3), `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4,
`RabbitMQ.Client` 7.3.1. New in tests: `Testcontainers.PostgreSql` and `Testcontainers.RabbitMq` 4.16.0,
`JsonSchema.Net`, `Microsoft.Extensions.TimeProvider.Testing`.

**Storage**: PostgreSQL 17 (`postgres:17-alpine`), database `connector`, table `outbox_events`; broker RabbitMQ 4 (`rabbitmq:4-management-alpine`); the shop keeps MariaDB

**Testing**: xUnit. Unit tests in `tests/ShopConnector.UnitTests`; integration tests in
`tests/Shop.IntegrationTests/Connector/Events/` against real PostgreSQL and RabbitMQ containers added to the shared
`ShopStack`; `tools/smoke-test.sh` checks the new health fields.

**Target Platform**: Linux containers in the existing compose environment

**Project Type**: web service change (new endpoint, worker, two outbound adapters) plus environment changes

**Performance Goals**: 100 notifications confirmed under 1 s; delivered within 2 s with the broker up (SC-003);
everything stored during an outage published within 30 s of the broker's return (SC-005); 503 within 10 s with the
database down (SC-004)

**Constraints**: JIT image after the AOT spike (research R3); only fixed queries and the schema applied from an idempotent script, as planned for AOT; catalog reads
unaffected by either new dependency; no shop calls on the events path; the connector starts without the database or the
broker; one connector instance

**Scale/Scope**: 1 endpoint, 1 background service, 5 new use cases (accept, publish, purge, check store, check broker),
2 outbound adapters, 1 table, 2 compose services plus a setup job, 2 error pages, 1 AsyncAPI document and 1 JSON Schema

## Constitution Check

*Gate before Phase 0; re-checked after Phase 1.*

| Principle | Check | Status |
|-----------|-------|--------|
| I. .NET for the shop side, Python for AI | All new code is .NET in the connector. Consumers (Python later) see only the committed OpenAPI, AsyncAPI and JSON Schema contracts. Each service gets its own database and role on the shared server, so no service can read another's data store. | Pass |
| II. Integrate, never replace | The events path never calls the shop (FR-008, tested). Nothing shop-specific enters the connector: notifications are shop-neutral and any shop-side sender can post them. The shop keeps its own database; the connector's database holds only notifications. | Pass |
| III. Grounded and safe assistant | Not affected; events only tell consumers to re-read live data through the existing catalog reads. | N/A |
| IV. Human in the loop | Not affected. | N/A |
| V. Test-first with AI evaluations | Unit tests for rules without containers; integration tests against real PostgreSQL and RabbitMQ (no stand-ins); a fake clock only for the 7-day clean-up; each scenario once; contract details only in `Support` helpers. | Pass |
| VI. Language policy | English code and docs. | Pass |
| VII. Incremental simplicity | Adds a database, a broker and EF's experimental AOT mode; justified below. Not built: CloudEvents, LISTEN/NOTIFY, multi-instance work sharing, per-service broker users, consumers. | Pass (justified) |
| VIII. Infrastructure as code | PostgreSQL, the setup job and RabbitMQ are in the compose files; the setup script is versioned; credentials come from `.env`, none committed. | Pass |
| IX. Containers with dev overrides | Both run in the single-command environment; the dev override publishes their ports on 127.0.0.1; the default publishes none. | Pass |
| X. Layered services | Use cases in `Application/Events` and `Application/Health`; inbound adapters `Api/EventEndpoints` and `Worker/OutboxPublisherService`; outbound adapters `Persistence/` (EF) and `Messaging/` (RabbitMQ) implement ports declared in `Application`. `ArchitectureTests` gain rules: `Application` must not depend on EF Core, Npgsql or RabbitMQ.Client; `Api` and `Worker` must not depend on `Persistence` or `Messaging`. No domain layer and no tactical DDD: the outbox entry has one state change (pending → published) and no business rules. | Pass |

**Post-design re-check (after Phase 1)**: unchanged, all pass. The catalog contract changes are additive (a new
endpoint, health fields, error types), allowed by the connector's `v1` compatibility rules.

## Project Structure

### Documentation (this feature)

```text
specs/005-catalog-events/
├── plan.md              # This file
├── research.md          # Decisions R1–R14
├── data-model.md        # Contract, application and storage shapes
├── quickstart.md        # End-to-end validation
├── contracts/
│   ├── events-api.md    # POST /v1/events, scopes, health (HTTP side)
│   └── catalog-events.md  # exchange, routing keys, message, consumer rules (broker side)
├── checklists/
│   └── requirements.md
└── tasks.md             # /speckit-tasks
```

### Source Code (repository root)

```text
contracts/
├── shop-connector.v1.json            # regenerated: + POST /v1/events, health fields, new problems
├── catalog-events.v1.asyncapi.yaml   # NEW AsyncAPI 3.0 (hand-written)
└── catalog-event.v1.schema.json      # NEW JSON Schema of the message body

infra/postgres/
└── setup.sh                          # NEW idempotent: role + database per service, CONNECT revoked from PUBLIC

docs/
├── architecture.md                   # "Where catalog events would go" becomes the real layout
├── database.md                       # NEW the shared server; how a service gets its database
└── connector/
    ├── README.md                     # + events, scoped keys, no longer stateless
    ├── events.md                     # NEW for senders and consumers (from contracts/catalog-events.md)
    └── errors/forbidden.md, errors/event-store-unavailable.md   # NEW

src/ShopConnector/
├── ShopConnector.csproj              # + EF Core, Npgsql, RabbitMQ.Client; EFOptimizeContext; embedded schema.sql
├── Program.cs                        # + AddConnectorPersistence, AddConnectorMessaging, AddConnectorWorker, TimeProvider
├── Hosting/ConnectorOptions.cs       # keys with scopes, DB connection string, broker URL; start-up validation
├── Application/
│   ├── Events/                       # NEW AcceptCatalogChanges, PublishPendingChanges, PurgePublishedChanges,
│   │                                 #     CatalogChange, PendingChange, ICatalogChangeOutbox, ICatalogEventPublisher, exceptions
│   └── Health/                       # + CheckEventStore, CheckBroker
├── Api/
│   ├── EventEndpoints.cs             # NEW POST /v1/events
│   ├── Contract/                     # + ChangeBatch, ChangeNotification, ChangeBatchResult; Health fields
│   ├── Authentication/               # keys with scopes, scope claims, policies, forbidden problem
│   └── Problems.cs                   # + Forbidden, EventStoreUnavailable
├── Worker/
│   ├── OutboxPublisherService.cs     # NEW publish loop and hourly purge
│   └── EventStoreSetupService.cs     # NEW applies schema.sql with retries
├── Persistence/                      # NEW ConnectorDbContext, OutboxEvent, EfCatalogChangeOutbox, Migrations/, Schema/schema.sql
├── Messaging/                        # NEW RabbitMqCatalogEventPublisher, CatalogEventMessage + JSON context, routing
└── Dockerfile                        # JIT image on aspnet:10.0: the AOT exit was taken (research R3)

tests/
├── ShopConnector.UnitTests/          # + EventValidationTests, EventContractTests,
│                                     #   SchemaScriptTests; ArchitectureTests and AuthTests extended
└── Shop.IntegrationTests/
    ├── ShopStack.cs                  # + PostgreSQL (with setup.sh) and RabbitMQ containers
    ├── Connector/Events/             # NEW delivery, repeats, outages, restarts, clean-up, scopes, health
    └── Support/                      # Connector: keys with scopes, PostEventsAsync, extra instances;
                                      # NEW EventBroker (queues, receive), RestartableContainer (fixed-port restarts)

docker-compose.yml                    # + postgres, postgres-setup, rabbitmq; connector env and depends_on
docker-compose.dev.yml                # + 5432, 5672, 15672 on 127.0.0.1
.env.example                          # + POSTGRES_PASSWORD, CONNECTOR_DB_PASSWORD, RABBITMQ_USER/PASSWORD,
                                      #   CONNECTOR_EVENTS_KEY, ports
.github/workflows/pull-request.yml    # new files in the Docker-change filter if needed
tools/smoke-test.sh                   # + eventStore and broker ok
README.md, CLAUDE.md, tests/README.md # feature 005, new services
```

**Structure Decision**: the events path lives in the existing connector, in the layers `docs/architecture.md` already
anticipated (`Persistence/`, `Worker/`, a new use case group), plus `Messaging/` for the broker. Layers stay folders in
one project (architecture rule 5): the worker runs in the same host. Environment-level files go to a new `infra/`
directory, the first piece of infrastructure that is not a service's own Dockerfile.

## Complexity Tracking

| Addition | Why needed | Simpler alternative rejected because |
|----------|------------|-------------------------------------|
| PostgreSQL server and the connector's database | The outbox and deduplication need durable storage (user decision) | Publishing in the request (spec v1) bounces senders when the broker is down and cannot drop repeats |
| RabbitMQ | Consumers subscribe independently without the connector knowing them (FR-009) | Consumers polling the connector for changes would need a change feed and cursors in the connector |
| EF Core (planned in experimental Native AOT mode; the JIT exit was taken after the spike) | User decision: EF Core for the database | EF's AOT mode failed at publish in EF 10 (research R3); plain Npgsql was declined |
| A setup job for the shared server | Adding a service's database later must not wipe the volume (FR-015) | `initdb.d` scripts run only on an empty volume |
