# forbidden

**Status:** 403 Forbidden

The API key is valid, but it does not hold the scope the operation needs. Nothing was read or stored.

| Operation | Scope |
|---|---|
| `GET /v1/categories`, `GET /v1/products`, `GET /v1/products/{sku}` | `catalog:read` |
| `POST /v1/events` | `events:write` |

## Fields

The standard `type`, `title`, `status`, `detail`, `instance` and `traceId`, and:

| Field | Meaning |
|---|---|
| `scope` | The scope the operation needs, for example `events:write`. |

## What to do

Use a key that holds the scope named in `scope`. Keys and their scopes are configured on the connector
(`CONNECTOR_KEYS__<n>__NAME`, `__KEY`, `__SCOPES`, see [the connector's README](../README.md)); ask whoever runs it for a
key with that scope, or add the scope to your key. Repeating the request with the same key gives the same answer.
