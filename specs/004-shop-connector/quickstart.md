# Quickstart: Shop Connector

How to see the feature working end to end. Contract details: [contracts/connector-api.md](contracts/connector-api.md).

## Prerequisites

Docker with the Compose plugin; .NET 10 SDK for the tests.

## 1. Start everything with the connector reachable locally

```bash
cp .env.example .env    # optional; CONNECTOR_API_KEY has a local default
docker-compose -f docker-compose.yml -f docker-compose.dev.yml up -d
docker-compose ps connector    # expect: healthy
KEY=local-demo-connector-key-change-me
C=http://localhost:8081
```

## 2. Validation scenarios

| # | Do | Expect |
|---|----|--------|
| 1 | `curl -s $C/v1/health` | `{"status":"ok","shop":"ok"}` |
| 2 | `curl -s -H "Authorization: Bearer $KEY" $C/v1/categories` | All demo categories with parents |
| 3 | `curl -s -H "Authorization: Bearer $KEY" "$C/v1/products?pageSize=30"`, then `&page=2`, `3`, `4` | `total` 100; 100 demo products over 4 pages, none repeated; page 5 is empty (SC-001) |
| 4 | Read one SKU from step 3: `curl -s -H "Authorization: Bearer $KEY" $C/v1/products/<sku>` | The product with `price.amount` as a string, `url` and `images` absolute |
| 5 | Change that product's price in the admin area (<http://localhost:8080/admin>), repeat step 4 | The new price at once |
| 6 | Disable the product in the admin area, repeat steps 3 and 4 | Missing from the listing; step 4 answers 404 `product-not-found` with `sku` |
| 7 | `curl -s $C/v1/products` (no key) | 401 Problem Details, `WWW-Authenticate: Bearer` |
| 8 | `curl -s -H "Authorization: Bearer $KEY" "$C/v1/products?pageSize=0"` | 400 `invalid-request` with `errors.pageSize` |
| 9 | `docker-compose stop shop`, then steps 1 and 4 | Health `degraded`/`unavailable`; step 4 answers 503 `shop-unavailable` with `Retry-After` within 15 s |
| 10 | Open any `type` URI from steps 6 to 9 | The error's page in `docs/connector/errors/` |
| 11 | Take the `traceId` from any problem in steps 6 to 9, then `docker-compose logs connector \| grep <traceId>` | A log line for that request carrying the same trace id (FR-011) |

Timing (SC-003): `time curl -s -o /dev/null -H "Authorization: Bearer $KEY" "$C/v1/products?pageSize=100"` takes under
2 seconds.

`docker-compose start shop` afterwards; `docker-compose down -v` to clean up.

## 3. Automated checks

```bash
dotnet test tests/ShopConnector.UnitTests     # mapping, paging checks, problems, auth, contract drift; no Docker
dotnet test tests/Shop.IntegrationTests       # connector, client and loader against a real shop (Docker)
tools/smoke-test.sh                           # docker compose up -d as a reader would; connector healthy
```

After changing an endpoint, regenerate the committed contract:

```bash
UPDATE_CONTRACT=1 dotnet test tests/ShopConnector.UnitTests --filter Contract
```
