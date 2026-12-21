# invalid-request

**Status:** 400 Bad Request

A query parameter or a batch of change notifications (`POST /v1/events`) is invalid. Nothing was read from the shop,
and nothing of the batch was stored: a batch is accepted or refused whole.

## Fields

Besides the standard `type`, `title`, `status`, `instance` and `traceId`:

| Field | Meaning |
|-------|---------|
| `errors` | One entry per problem: what is wrong where, for example `{ "pageSize": ["Must be a whole number from 1 to 500."] }`. For a batch, every problem at once: `events[3].entityId` for a field of the notification at position 3 (from 0), `events` for the number of notifications, `body` for a body that is not JSON or has an unknown property |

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
more; `pageSize` is a whole number from 1 to 500. For `POST /v1/events`: 1 to 100 notifications, each with the
five fields described in [events.md](../events.md); fix every position named and send the batch again.
