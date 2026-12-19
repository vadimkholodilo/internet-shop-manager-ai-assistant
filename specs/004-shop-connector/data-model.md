# Data Model: Shop Connector

The connector stores nothing (FR-004). These are the shapes it exchanges. Contract JSON uses camelCase; the full
contract is in [contracts/connector-api.md](contracts/connector-api.md).

## Contract types (what consumers see)

### Product

| Field | Type | Rules |
|-------|------|-------|
| `sku` | string | Stable key; non-empty; compared case-insensitively by the shop |
| `name` | string | Non-empty |
| `brand` | string | Empty string when the shop has none |
| `categories` | string[] | Slugs of the product's enabled categories; may be empty |
| `description` | string | Plain text as the shop stores it; empty string when none |
| `attributes` | `{ name: string, value: string }[]` | Storefront order; may be empty |
| `price` | Money | Exact amount |
| `quantity` | integer | 0 or more; 0 means out of stock (still listed) |
| `url` | string (absolute URI) | Storefront page of the product |
| `images` | string[] (absolute URIs) | Main photo first; may be empty |

Only enabled products exist in the contract: a disabled product is never listed and reads as not found (FR-008).

### Money

| Field | Type | Rules |
|-------|------|-------|
| `amount` | string | Decimal with exactly two fraction digits, `.` separator, no grouping (`"4990.00"`) |
| `currency` | string | ISO 4217 code; always `"RUB"` for now |

### Category

| Field | Type | Rules |
|-------|------|-------|
| `slug` | string | Stable key, non-empty |
| `name` | string | Non-empty |
| `parent` | string or null | Parent slug; null for a top-level category |

Only enabled categories are listed. A listed category's parent may be disabled (and so not listed); consumers treat
an unknown parent as top-level.

### ProductPage

| Field | Type | Rules |
|-------|------|-------|
| `items` | Product[] | At most `pageSize` products, in the shop's stable order (order of adding); empty past the last page |
| `page` | integer | The requested page, 1 or more |
| `pageSize` | integer | The requested page size, 1 to 500 |
| `total` | integer | Products on sale at the time of this request; the last page is `ceil(total / pageSize)` |

### Health

| Field | Type | Rules |
|-------|------|-------|
| `status` | `"ok"` or `"degraded"` | `degraded` when the shop is unreachable |
| `shop` | `"ok"` or `"unavailable"` | Result of a readiness check bounded to 2 s |

### Problem (RFC 9457)

| Field | Type | Rules |
|-------|------|-------|
| `type` | string (URI) | Stable; one of the error types below; absent (meaning `about:blank`) for 500 |
| `title` | string | Short, human-readable; may change |
| `status` | integer | Same as the HTTP status |
| `detail` | string | Optional explanation for humans |
| `instance` | string | The request path |
| `traceId` | string | W3C trace id; also on the request's log lines |
| `errors` | object | `invalid-request` only: parameter name to messages |
| `sku` | string | `product-not-found` only |

| Error type | Status | Extra |
|------------|--------|-------|
| `invalid-request` | 400 | `errors` |
| `unauthorized` | 401 | `WWW-Authenticate: Bearer` header |
| `product-not-found` | 404 | `sku` |
| `shop-unavailable` | 503 | `Retry-After` header (seconds) |

## Library types (`src/ShopClient`, shop-neutral, read side)

| Type | Fields |
|------|--------|
| `CategoryView` | `Slug`, `Name`, `Parent` (string?) |
| `ProductAttribute` | `Name`, `Value` |
| `ProductView` | `Sku`, `Name`, `Brand`, `Categories` (slugs), `Description`, `Attributes` (`ProductAttribute` list), `Price` (decimal, rubles), `Quantity`, `Url` (Uri), `Images` (Uri list) |
| `ProductPage` | `Items` (`ProductView` list), `Total` (int, enabled products in the shop) |

The connector maps `ProductView` to the contract Product (price to Money with two decimals, `Uri` to string) and copies
`page`, `pageSize` and `Total` into the contract page.

## Mapping from the OpenCart extension (inside the library's OpenCart client)

| Library field | Extension field |
|---------------|-----------------|
| `Sku` | `sku` (OpenCart `model`) |
| `Name`, `Brand`, `Description` | `name`, `brand`, `description` (already HTML-decoded by the extension) |
| `Categories` | `category_slugs` (enabled categories only) |
| `Attributes` | `attribute_list` |
| `Price`, `Quantity` | `price`, `quantity` |
| `Url` | `url` |
| `Images` | `image_urls` |
| enabled filter | `enabled`; the listing with `enabled_only=1` returns enabled products only, a single read with `enabled: false` maps to null |
| `CategoryView.Parent` | `parent_slug`; categories with `enabled: false` are dropped |
