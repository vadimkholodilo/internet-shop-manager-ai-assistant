# invalid-request

**Status:** 400 Bad Request

A query parameter is invalid. Nothing was read from the shop.

## Fields

Besides the standard `type`, `title`, `status`, `instance` and `traceId`:

| Field | Meaning |
|-------|---------|
| `errors` | One entry per invalid parameter: its name and what is wrong, for example `{ "pageSize": ["Must be a whole number from 1 to 500."] }` |

```json
{
  "type": "https://github.com/vadimkholodilo/internet-shop-manager-ai-assistant/blob/master/docs/connector/errors/invalid-request.md",
  "title": "Invalid request",
  "status": 400,
  "instance": "/v1/products",
  "errors": { "pageSize": ["Must be a whole number from 1 to 500."] },
  "traceId": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01"
}
```

## What to do

Fix the request; repeating it unchanged gives the same answer. For `GET /v1/products`: `page` is a whole number, 1 or
more; `pageSize` is a whole number from 1 to 500.
