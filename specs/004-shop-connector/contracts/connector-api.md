# Contract: Shop Connector API v1

The shop-neutral HTTP contract other services use to read the catalog. After implementation the authoritative,
machine-readable form is the generated `contracts/shop-connector.v1.json` (OpenAPI, kept in sync by a test, see
research R2); this page is the design it must match. Field rules are in [data-model.md](../data-model.md).

## Basics

- Base address inside the environment: `http://connector:8080`; with the development override also
  `http://localhost:${CONNECTOR_PORT:-8081}`. Never published to the internet.
- JSON, UTF-8, camelCase field names.
- Catalog endpoints require `Authorization: Bearer <CONNECTOR_API_KEY>`. Health and the OpenAPI document do not.
- Every catalog read goes to the shop at request time. Nothing is cached; when the shop cannot answer, the answer is
  `shop-unavailable`, never older data.
- Errors are `application/problem+json` (RFC 9457); see [Errors](#errors).

## Endpoints

### `GET /v1/health`

No key. Always `200` while the connector runs.

```json
{ "status": "ok", "shop": "ok" }
```

`{ "status": "degraded", "shop": "unavailable" }` when the shop does not answer within 2 s.

### `GET /v1/categories`

All enabled categories, one response, no paging. A category without a slug in the shop (no SEO keyword, made in the
admin area) is left out with a warning in the connector's log; its subcategories are listed with `"parent": null`.

```json
{
  "items": [
    { "slug": "televizory-i-audiotehnika", "name": "Телевизоры и аудиотехника", "parent": null },
    { "slug": "naushniki", "name": "Наушники", "parent": "televizory-i-audiotehnika" }
  ]
}
```

Errors: `unauthorized`, `shop-unavailable`.

### `GET /v1/products?page={page}&pageSize={pageSize}`

Enabled products, page by page, in a stable order (the order they were added to the shop).

| Parameter | Default | Rules |
|-----------|---------|-------|
| `page` | 1 | 1 or more |
| `pageSize` | 100 | 1 to 500 |

```json
{
  "items": [
    {
      "sku": "WB-184522301",
      "name": "Наушники беспроводные Redmi Buds 6",
      "brand": "Xiaomi",
      "categories": ["naushniki"],
      "description": "…",
      "attributes": [
        { "name": "Тип подключения", "value": "Bluetooth 5.3" },
        { "name": "Время работы", "value": "42 ч" }
      ],
      "price": { "amount": "4990.00", "currency": "RUB" },
      "quantity": 12,
      "url": "http://localhost:8080/index.php?route=product/product&product_id=42",
      "images": ["http://localhost:8080/image/catalog/products/wb-184522301.jpg"]
    }
  ],
  "page": 1,
  "pageSize": 100,
  "total": 100
}
```

Read pages 1, 2, … until `page * pageSize >= total`. A page past the end answers `200` with empty `items`. New
products come after existing ones and change nothing. A product removed or disabled during the read can make one product
missing from that read, and a product re-enabled during the read can make one product appear twice; the next full read
corrects both. Match products by `sku`.

Errors: `invalid-request` (bad `page` or `pageSize`), `unauthorized`, `shop-unavailable`.

### `GET /v1/products/{sku}`

One enabled product, read from the shop now. Used before quoting a price or offering an order. The SKU is
percent-encoded in the path.

`200` with a Product (same shape as a list item).

Errors: `product-not-found` (unknown or disabled SKU), `unauthorized`, `shop-unavailable`.

### `GET /openapi/v1.json`

The generated OpenAPI document. No key.

## Errors

Every error is a Problem Details document. `type` is stable and links to the error's page; `title` and `detail` are for
humans and may change. `traceId` appears on every problem and on the connector's log lines for the request.

```json
{
  "type": "https://github.com/vadimkholodilo/internet-shop-manager-ai-assistant/blob/master/docs/connector/errors/product-not-found.md",
  "title": "Product not found",
  "status": 404,
  "detail": "No product with SKU 'WB-000' is on sale in the shop.",
  "instance": "/v1/products/WB-000",
  "traceId": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
  "sku": "WB-000"
}
```

| Type (page name) | Status | When | Extras |
|------------------|--------|------|--------|
| `invalid-request` | 400 | A query parameter is invalid | `errors: { "pageSize": ["Must be between 1 and 500."] }` |
| `unauthorized` | 401 | Missing or wrong key | `WWW-Authenticate: Bearer` |
| `product-not-found` | 404 | Unknown or disabled SKU | `sku` |
| `shop-unavailable` | 503 | The shop did not answer in time or refused the connector | `Retry-After: 5` |
| (no type) | 500 | Unexpected failure; no internal details | — |

## Compatibility rules

- Within `v1`, changes are additive only: new optional fields, new endpoints, new error types. Consumers ignore
  unknown fields.
- Removing or changing a field, an error type URI or the meaning of the paging parameters needs `/v2`.
