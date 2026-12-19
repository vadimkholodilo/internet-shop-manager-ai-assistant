# product-not-found

**Status:** 404 Not Found

The shop has no product with this SKU on sale: the SKU is unknown, or a manager disabled the product. The connector
does not tell these apart, because to a consumer neither product exists.

## Fields

Besides the standard `type`, `title`, `status`, `detail`, `instance` and `traceId`:

| Field | Meaning |
|-------|---------|
| `sku` | The SKU that was asked for, decoded |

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

## What to do

Drop the product from your copy of the catalog, and do not offer it or quote its price. It may come back later (a
manager can enable it again); the next full read of the catalog will show it if it does.
