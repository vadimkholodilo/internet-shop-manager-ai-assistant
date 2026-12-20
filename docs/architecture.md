# Service architecture

How the project's .NET services are built (constitution Principle X). The shop connector (`src/ShopConnector`) is the
first service that follows it and the example to copy.

## Layers

Dependencies point inward: adapters and the host depend on the application, never the other way round.

```
Host           Program.cs: settings and wiring only
Adapters in    how requests arrive: HTTP endpoints now; a worker or event consumer later
Application    one class per use case; the service's logic and what it needs from outside (ports)
Domain         business types and rules without I/O; added only when the service has rules of its own
Adapters out   how the service reaches the outside: the shop client library now; a database or event publisher later
```

| Layer | Namespace (folder) | May depend on | Must not depend on |
|---|---|---|---|
| Application | `<Service>.Application` | Domain, the shop client library's shop-neutral types (`ICatalogReadingClient`, views, exceptions), its own ports | ASP.NET Core, inbound adapters, the host, shop-specific code (any namespace below `ShopClient`, `ShopClientFactory`) |
| HTTP adapter | `<Service>.Api` | Application, the contract types it owns, the shop client library's shop-neutral views and exceptions (to map results and errors) | the host, any shop client interface (it goes through use cases), shop-specific code |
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
3. Each layer registers its own services (`AddConnectorApplication`, `AddConnectorApi`); `Program.cs` only composes them.
4. No layer is added before it has something to hold, and no type exists only to copy another one. The connector has no
   `Domain` folder: it has no rules beyond the shop's, so its use cases work with the library's shop-neutral types.
5. Layers are folders in one project. A service moves them into separate projects when a second host (for example a
   separate worker process) needs the same application layer.
6. Tactical domain-driven design (aggregates, entities, domain events) is used only in a service that owns state with
   invariants, such as orders or conversations, and the plan justifies it.

## The connector

```
src/ShopConnector/
├── Program.cs                     host: settings, the shop client, AddConnectorApplication, AddConnectorApi
├── Hosting/                       ConnectorOptions (environment), HealthCheckCommand (container health check)
├── Application/
│   ├── ApplicationServices.cs     registers the use cases
│   ├── Catalog/                   ListCategories, ListProducts, GetProduct
│   └── Health/                    CheckShop
└── Api/                           the HTTP adapter
    ├── ApiServices.cs             JSON, problems, API key, OpenAPI, endpoint mapping
    ├── CatalogEndpoints.cs, HealthEndpoints.cs, ApiVersion.cs
    ├── Contract/                  the wire types and the mapping to them
    ├── Authentication/            the API key scheme
    └── Paging.cs, Problems.cs, ConnectorOpenApi.cs
```

The shop client library (`src/ShopClient`) is the connector's outbound adapter. It is a separate project because the
loader uses it too, and Principle II keeps all shop-specific code there.

## Where catalog events would go

This is not built yet. It shows that the layout above can take catalog events without changes to what exists:

- `Application/Catalog/SyncProductChange.cs`: a new use case that reads a changed product and records an event.
- `Application/Catalog/ICatalogEventStore.cs`: the port it needs.
- `Persistence/`: a new outbound adapter that implements the port on PostgreSQL.
- `Worker/`: a new inbound adapter, a background service that polls for changes and calls the use case.
- `Api/CatalogEventEndpoints.cs`: the feed consumers read.

The existing use cases, endpoints and contract stay as they are.
