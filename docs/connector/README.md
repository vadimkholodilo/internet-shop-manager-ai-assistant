# Shop connector

The shop connector gives every other service of the project (first the catalog search service and the AI assistant)
read-only access to the shop's catalog through one **shop-neutral** HTTP contract. It is the only service that calls the
shop, apart from the test-data loader. Consumers never learn which shop is behind it.

It keeps no copy of the catalog and no cache: every read goes to the shop at the moment of the request, and when the shop
cannot answer, the connector says so instead of answering from older data. Since spec 005 it is no longer stateless,
though: it takes **change notifications** from a shop-side sender, stores them in its own PostgreSQL database (an
outbox, never catalog data) and publishes them to RabbitMQ, so services that keep a copy of the catalog learn what to
re-read. See [events.md](events.md).

- Contract (generated, kept in sync by a test): [`contracts/shop-connector.v1.json`](../../contracts/shop-connector.v1.json)
- Event contract: [`contracts/catalog-events.v1.asyncapi.yaml`](../../contracts/catalog-events.v1.asyncapi.yaml), guide in [events.md](events.md)
- Design and decisions: [`specs/004-shop-connector/`](../../specs/004-shop-connector/), [`specs/005-catalog-events/`](../../specs/005-catalog-events/)
- Error pages: [`errors/`](errors/)

## Running it

`docker compose up -d` starts it with the rest of the environment, after the shop is healthy, its database is prepared
(`postgres-setup`, see [docs/database.md](../database.md)) and RabbitMQ is healthy. Once running it tolerates its
database or the broker being down: catalog reads keep working, and events wait or are refused with a retryable error. It listens on
`http://connector:8080` on the compose network only. With the development override it is also on localhost:

```bash
docker-compose -f docker-compose.yml -f docker-compose.dev.yml up -d
C=http://localhost:8081                      # CONNECTOR_PORT
KEY=local-demo-connector-key-change-me       # CONNECTOR_API_KEY in .env: scope catalog:read
EVENTS_KEY=local-demo-connector-events-key-change-me   # CONNECTOR_EVENTS_KEY in .env: scope events:write
```

Settings (environment):

| Variable | Required | Meaning |
|----------|----------|---------|
| `SHOP_URL` | yes | Address of the shop, for example `http://shop` |
| `SHOP_READ_API_KEY` | yes | The shop's **read-only** catalog API key |
| `CONNECTOR_KEYS__<n>__NAME` | yes (at least one key) | Who holds key `<n>` (0, 1, …); shown in the logs |
| `CONNECTOR_KEYS__<n>__KEY` | yes | The key, sent as a bearer token; visible ASCII, every key different |
| `CONNECTOR_KEYS__<n>__SCOPES` | yes | Comma-separated: `catalog:read`, `events:write` |
| `CONNECTOR_DB_CONNECTION_STRING` | yes | Npgsql connection string to its own database (`connector`); 3 s connect and 5 s command timeouts are added unless set |
| `CONNECTOR_BROKER_URL` | yes | `amqp://user:password@rabbitmq:5672/` |
| `SHOP_TYPE` | no | Which shop client to use; default `opencart` |

`CONNECTOR_API_KEY` (spec 004) is no longer read by the connector; compose maps the `.env` variable of that name to key 0
(`services`, `catalog:read`) and `CONNECTOR_EVENTS_KEY` to key 1 (`shop`, `events:write`).

A missing or invalid setting stops start-up with a message naming it.

## Operations

| Operation | Request |
|-----------|---------|
| Health (no key) | `curl -s $C/v1/health` → `{"status":"ok","shop":"ok","eventStore":"ok","broker":"ok"}`; `degraded` with the dependency `unavailable` when one is down; always 200 |
| All categories | `curl -s -H "Authorization: Bearer $KEY" $C/v1/categories` |
| A page of products | `curl -s -H "Authorization: Bearer $KEY" "$C/v1/products?page=1&pageSize=100"` |
| One product, live | `curl -s -H "Authorization: Bearer $KEY" $C/v1/products/WB-184522301` |
| Report changes (scope `events:write`) | `curl -s -X POST -H "Authorization: Bearer $EVENTS_KEY" -H "Content-Type: application/json" -d '{"events":[…]}' $C/v1/events`, see [events.md](events.md) |
| The contract (no key) | `curl -s $C/openapi/v1.json` |

Prices are exact decimal strings with a currency (`{"amount": "4990.00", "currency": "RUB"}`). Missing optional data is an
empty string or an empty list, never a missing field. Only products and categories on sale are visible: a disabled
product is not listed and reads as `product-not-found`; an out-of-stock product (quantity 0) is still listed. A category
the shop has no slug for (no SEO keyword) is left out, with a warning in the connector's log; its subcategories show as
top-level until a manager sets one.

### Freshness

Every read is live. Before quoting a price or offering an order, read that one product (`/v1/products/{sku}`); never
quote from a copy made earlier.

### Paging

Read `page` 1, 2, … with the same `pageSize` (1 to 500, default 100) until `page * pageSize >= total`. A page past the end
is an empty page, not an error. The order is the order products were added to the shop, so new products come last.

Known cost of page numbers (accepted for now): if a product is removed or disabled during a full read, the products
after it move back one place, so one product can be missing from that read; if a product is enabled again during the
read, one product can appear twice. The next full read corrects both. Match products by `sku`, and do not delete a
product from your copy just because one read missed it if that matters to you.

### Authentication

Every operation except health and the contract needs `Authorization: Bearer <key>`; no key or an unknown key answers
`401` [`unauthorized`](errors/unauthorized.md). Each key holds scopes, and each operation needs one:

| Operation | Scope |
|---|---|
| `GET /v1/categories`, `GET /v1/products`, `GET /v1/products/{sku}` | `catalog:read` |
| `POST /v1/events` | `events:write` |

A valid key without the scope answers `403` [`forbidden`](errors/forbidden.md) naming the scope. The key check is a
standard ASP.NET Core authentication scheme; each scope is an authorization policy of the same name, and a fallback
policy makes every new endpoint need a key unless it explicitly allows anonymous access. The key's name is on every log
line of its requests. A later move to tokens (for example JWT with the same `scope` claim) only changes the scheme's
registration.

The connector holds only the shop's **read-only** key. The shop's catalog API accepts it for reads and refuses every
write made with it, so even a compromised connector cannot change the catalog.

### Errors

Every error is an RFC 9457 Problem Details document (`application/problem+json`). `type` is stable and links to the
error's page; `traceId` is also on the connector's log lines for that request.

| Type | Status | When |
|------|--------|------|
| [`invalid-request`](errors/invalid-request.md) | 400 | A query parameter or a batch of notifications is invalid (`errors` lists each) |
| [`unauthorized`](errors/unauthorized.md) | 401 | Missing or wrong key |
| [`forbidden`](errors/forbidden.md) | 403 | The key lacks the operation's scope (`scope` names it) |
| [`product-not-found`](errors/product-not-found.md) | 404 | Unknown or disabled SKU (`sku` names it) |
| [`shop-unavailable`](errors/shop-unavailable.md) | 503 | The shop did not answer in time or refused the connector (`Retry-After`) |
| [`event-store-unavailable`](errors/event-store-unavailable.md) | 503 | Notifications cannot be stored now; send the same batch again (`Retry-After`) |
| (no type) | 500 | Unexpected failure; no internal details |

## Compatibility

Within `v1`, changes are additive only: new optional fields, new endpoints, new error types. Consumers ignore unknown
fields. Removing or changing a field, an error type or the meaning of the paging parameters needs `/v2`. The committed
contract is compared with the running service on every pull request; after a deliberate change, regenerate it:

```bash
UPDATE_CONTRACT=1 dotnet test tests/ShopConnector.UnitTests --filter Contract
```

## Supporting another shop

Nothing in the connector changes. A new shop needs:

1. A client for it in the shop client library (`src/ShopClient`) that implements `ICatalogReadingClient`, and a
   `ShopType` for it (see [`src/ShopClient/README.md`](../../src/ShopClient/README.md)).
2. Whatever API the shop needs on its side to answer those reads, with a read-only credential.
3. `SHOP_TYPE` set to the new type in the connector's environment.

The contract, the endpoints and every consumer stay as they are (constitution Principle II).
