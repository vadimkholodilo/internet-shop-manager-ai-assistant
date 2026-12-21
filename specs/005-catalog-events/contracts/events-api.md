# Contract design: `POST /v1/events` and scoped keys

Design of the HTTP side. The generated OpenAPI document (`contracts/shop-connector.v1.json`) is the published form;
this file explains it. Shapes: [../data-model.md](../data-model.md).

## Authentication and scopes

All operations except `GET /v1/health` and `GET /openapi/v1.json` need `Authorization: Bearer <key>`.

| Operation | Scope |
|---|---|
| `GET /v1/categories`, `GET /v1/products`, `GET /v1/products/{sku}` | `catalog:read` |
| `POST /v1/events` | `events:write` |

- no key, a key for another scheme, or an unknown key → `401 unauthorized` (unchanged), `WWW-Authenticate: Bearer`;
- a known key without the scope → `403 forbidden`, with `scope` naming the required scope.

## `POST /v1/events`

Request:

```json
{
  "events": [
    { "eventId": "oc-7f3a-0001", "entityType": "product", "entityId": "ABC-1", "change": "changed",
      "occurredAt": "2026-12-20T10:15:00+03:00" },
    { "eventId": "oc-7f3a-0002", "entityType": "category", "entityId": "shoes", "change": "deleted",
      "occurredAt": "2026-12-20T10:15:02Z" }
  ]
}
```

Answers:

| Status | When | Body |
|---|---|---|
| `202 Accepted` | the batch is stored (new notifications will be published) | `{"stored": 1, "repeats": 1}` |
| `400 invalid-request` | not JSON, unknown property, 0 or more than 100 events, duplicate `eventId` in the batch, any invalid field | `errors` keyed `events[i].field`, `events` or `body`; nothing stored |
| `401 unauthorized` | no or unknown key | |
| `403 forbidden` | key without `events:write` | `scope: "events:write"` |
| `413` | body over 256 KB | (server limit, no problem body guaranteed) |
| `503 event-store-unavailable` | database unreachable, slower than the limit, or not yet prepared | `Retry-After: 5`; nothing confirmed, retry the same batch |

Repeating a batch is always safe: already stored event ids count as `repeats`.

## `GET /v1/health` (extended)

```json
{ "status": "degraded", "shop": "ok", "eventStore": "ok", "broker": "unavailable" }
```

Always `200` while the connector runs.

## Compatibility

All changes are additive within `v1` (a new endpoint, new health fields, two new error types). Catalog reads with a key
holding `catalog:read` behave exactly as before.
