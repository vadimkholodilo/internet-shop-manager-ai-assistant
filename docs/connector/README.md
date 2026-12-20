# Shop connector

The shop connector gives every other service of the project (first the catalog search service and the AI assistant)
read-only access to the shop's catalog through one **shop-neutral** HTTP contract. It is the only service that calls the
shop, apart from the test-data loader. Consumers never learn which shop is behind it.

It is stateless: it keeps no copy of the catalog, no cache, no versions and no events. Every read goes to the shop at
the moment of the request, and when the shop cannot answer, the connector says so instead of answering from older data.
Services that need a copy of the catalog read it all on a schedule and detect changes themselves (for example by
comparing a hash of each product's content).

- Contract (generated, kept in sync by a test): [`contracts/shop-connector.v1.json`](../../contracts/shop-connector.v1.json)
- Design and decisions: [`specs/004-shop-connector/`](../../specs/004-shop-connector/)
- Error pages: [`errors/`](errors/)

## Running it

`docker compose up -d` starts it with the rest of the environment, after the shop is healthy. It listens on
`http://connector:8080` on the compose network only. With the development override it is also on localhost:

```bash
docker-compose -f docker-compose.yml -f docker-compose.dev.yml up -d
C=http://localhost:8081                      # CONNECTOR_PORT
KEY=local-demo-connector-key-change-me       # CONNECTOR_API_KEY
```

Settings (environment):

| Variable | Required | Meaning |
|----------|----------|---------|
| `SHOP_URL` | yes | Address of the shop, for example `http://shop` |
| `SHOP_READ_API_KEY` | yes | The shop's **read-only** catalog API key |
| `CONNECTOR_API_KEY` | yes | The key consumers send to the connector |
| `SHOP_TYPE` | no | Which shop client to use; default `opencart` |

A missing or invalid setting stops start-up with a message naming it.

## Operations

| Operation | Request |
|-----------|---------|
| Health (no key) | `curl -s $C/v1/health` → `{"status":"ok","shop":"ok"}`, or `degraded` / `unavailable` when the shop does not answer |
| All categories | `curl -s -H "Authorization: Bearer $KEY" $C/v1/categories` |
| A page of products | `curl -s -H "Authorization: Bearer $KEY" "$C/v1/products?page=1&pageSize=100"` |
| One product, live | `curl -s -H "Authorization: Bearer $KEY" $C/v1/products/WB-184522301` |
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

Catalog operations need `Authorization: Bearer <CONNECTOR_API_KEY>`; anything else answers `401`
[`unauthorized`](errors/unauthorized.md). The key check is a standard ASP.NET Core authentication scheme with a fallback
policy, so every new endpoint needs the key unless it explicitly allows anonymous access, and a later move to tokens
(for example JWT) only changes the scheme's registration.

The connector holds only the shop's **read-only** key. The shop's catalog API accepts it for reads and refuses every
write made with it, so even a compromised connector cannot change the catalog.

### Errors

Every error is an RFC 9457 Problem Details document (`application/problem+json`). `type` is stable and links to the
error's page; `traceId` is also on the connector's log lines for that request.

| Type | Status | When |
|------|--------|------|
| [`invalid-request`](errors/invalid-request.md) | 400 | A query parameter is invalid (`errors` lists each) |
| [`unauthorized`](errors/unauthorized.md) | 401 | Missing or wrong key |
| [`product-not-found`](errors/product-not-found.md) | 404 | Unknown or disabled SKU (`sku` names it) |
| [`shop-unavailable`](errors/shop-unavailable.md) | 503 | The shop did not answer in time or refused the connector (`Retry-After`) |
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
