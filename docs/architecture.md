# Service architecture

How the project's .NET services are built (constitution Principle X). The shop connector (`src/ShopConnector`) is the
first service that follows it and the example to copy.

## Layers

Dependencies point inward: adapters and the host depend on the application, never the other way round.

```
Host           Program.cs: settings and wiring only
Adapters in    how requests arrive: HTTP endpoints, background workers; an event consumer later
Application    one class per use case; the service's logic and what it needs from outside (ports)
Domain         business types and rules without I/O; added only when the service has rules of its own
Adapters out   how the service reaches the outside: the shop client library, a database, an event publisher
```

| Layer | Namespace (folder) | May depend on | Must not depend on |
|---|---|---|---|
| Application | `<Service>.Application` | Domain, the shop client library's shop-neutral types (`ICatalogReadingClient`, views, exceptions), its own ports | ASP.NET Core, inbound adapters, the host, shop-specific code (any namespace below `ShopClient`, `ShopClientFactory`) |
| HTTP adapter | `<Service>.Api` | Application, the contract types it owns, the shop client library's shop-neutral views and exceptions (to map results and errors) | the host, any shop client interface (it goes through use cases), shop-specific code |
| Worker | `<Service>.Worker` | Application | ASP.NET Core, outbound adapters |
| Outbound adapters | `<Service>.Persistence`, `<Service>.Messaging` | Application (the ports they implement and its types) | inbound adapters |
| Host | `<Service>.Hosting`, `Program.cs` | everything | – |

The shop client library is the exception to "outbound adapters implement the application's ports": its interfaces are
already shop-neutral (Principle II), so a port in front of them would only copy them. The connector is read-only, so no
part of it may take `ICatalogLoadingClient`.

`tests/ShopConnector.UnitTests/ArchitectureTests.cs` enforces these rules on every pull request.

## Rules

1. An endpoint parses the request, calls one use case and maps the result to the contract. Logic that would also be
   needed by another adapter (a worker, an event consumer) belongs in the use case.
2. A use case is a plain class with a `HandleAsync` method, registered in DI. No mediator library: a direct call is
   easier to follow.
3. Each layer registers its own services (`AddConnectorApplication`, `AddConnectorApi`, `AddConnectorPersistence`,
   `AddConnectorMessaging`, `AddConnectorWorker`); `Program.cs` only composes them.
4. No layer is added before it has something to hold, and no type exists only to copy another one. The connector has no
   `Domain` folder: it has no rules beyond the shop's, so its use cases work with the library's shop-neutral types.
5. Layers are folders in one project. A service moves them into separate projects when a second host (for example a
   separate worker process) needs the same application layer.
6. Tactical domain-driven design (aggregates, entities, domain events) is used only in a service that owns state with
   invariants, such as orders or conversations, and the plan justifies it.

## The connector

```
src/ShopConnector/
├── Program.cs                     host: settings, the shop client, a TimeProvider, and the layers' registrations
├── Hosting/                       ConnectorOptions (environment), HealthCheckCommand (container health check)
├── Application/
│   ├── ApplicationServices.cs     registers the use cases
│   ├── Catalog/                   ListCategories, ListProducts, GetProduct
│   ├── Events/                    AcceptCatalogChanges, PublishPendingChanges, PurgePublishedChanges, PrepareEventStore;
│   │                              CatalogChange, PendingChange; ports ICatalogChangeOutbox, ICatalogEventPublisher
│   └── Health/                    CheckShop, CheckEventStore, CheckBroker
├── Api/                           inbound adapter: HTTP
│   ├── ApiServices.cs             JSON, problems, API keys and scope policies, OpenAPI, endpoint mapping
│   ├── CatalogEndpoints.cs, EventEndpoints.cs, HealthEndpoints.cs, ApiVersion.cs
│   ├── Contract/                  the wire types and the mapping to them
│   ├── Authentication/            the API key scheme, keys with scopes
│   └── Paging.cs, Problems.cs, ConnectorOpenApi.cs
├── Worker/                        inbound adapter: background services in the same host
│   ├── EventStoreSetupService.cs  prepares the event store at start-up, retrying while the database is down
│   └── OutboxPublisherService.cs  publishes pending changes; clean-up every hour
├── Persistence/                   outbound adapter: EF Core on PostgreSQL (ConnectorDbContext, EfCatalogChangeOutbox,
│                                  Migrations/, Schema/schema.sql)
└── Messaging/                     outbound adapter: RabbitMQ (RabbitMqCatalogEventPublisher, CatalogEventMessage, routing)
```

The shop client library (`src/ShopClient`) is the connector's outbound adapter to the shop. It is a separate project
because the loader uses it too, and Principle II keeps all shop-specific code there. `Persistence` and `Messaging`
implement the ports in `Application/Events`.

Rules for the events path, also in `ArchitectureTests`:

- `Application` depends on neither EF Core, Npgsql nor RabbitMQ.Client, nor on `Persistence`, `Messaging` or `Worker`.
- `Api` and `Worker` reach storage and the broker only through use cases: they never depend on `Persistence` or
  `Messaging`.
- `Persistence` and `Messaging` depend on no inbound adapter (`Api`, `Worker`).
- `Worker` uses no ASP.NET Core types: it is a plain hosted service, so it could move to a separate process (rule 5).

The same use case serves every adapter that needs it: the endpoint only parses the batch and maps the result, and the
batch-wide rules (size, lengths, distinct ids) live in `AcceptCatalogChanges`.
