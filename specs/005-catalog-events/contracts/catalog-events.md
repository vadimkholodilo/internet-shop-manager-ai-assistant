# Contract design: catalog events on the broker

Design of what consumers receive. The published forms are `contracts/catalog-events.v1.asyncapi.yaml` (AsyncAPI 3.0)
and `contracts/catalog-event.v1.schema.json` (the message body); this file explains them. Decisions: research R7, R12.

## Where

| Item | Value |
|---|---|
| Broker | RabbitMQ (AMQP 0-9-1), `rabbitmq:5672` inside the environment |
| Exchange | `catalog.events.v1`, type `topic`, durable, declared by the connector |
| Routing keys | `product.changed`, `product.deleted`, `category.changed`, `category.deleted` |

A consumer declares its own durable queue (a quorum queue is recommended) and binds it with `product.*`, `category.*` or
`#`. The connector never declares or knows consumer queues. Events published while a consumer's queue does not exist are
not kept for it.

## Message

AMQP properties: `delivery_mode` 2 (persistent), `content_type` `application/json`, `message_id` = `eventId`,
`type` = `catalog.<entityType>.<change>`, `timestamp` = `receivedAt` (seconds).

Body:

```json
{
  "eventId": "oc-7f3a-0001",
  "entityType": "product",
  "entityId": "ABC-1",
  "change": "changed",
  "occurredAt": "2026-12-20T07:15:00Z",
  "receivedAt": "2026-12-20T07:15:00.412Z"
}
```

## Rules for consumers

1. **An event is a hint, not data.** On any event, re-read the entity through the connector
   (`GET /v1/products/{sku}`, `GET /v1/categories`). A `404 product-not-found` means the product is gone or disabled:
   remove it from your copy.
2. **Category events reach products.** On a category event, re-read the categories and every product in your copy that
   lists that category slug. Senders do not report those products.
3. **At-least-once.** The same event can arrive more than once; deduplicate by `eventId` / `message_id` if re-reading
   twice matters to you. The connector drops repeated notifications for at least 7 days, but a publish can still repeat
   after a crash.
4. **No order guarantee.** Events are published in the order received, but do not rely on it; compare `occurredAt` with
   what you already hold if you need to drop stale events.
5. **Start with a full read.** Bind your queue first, then read the full catalog; events that arrive during the read are
   then waiting in your queue.
6. **Not every change produces an event.** Changes the shop side cannot see (direct database writes, prices that start or
   end by date) arrive only through a later reconciliation feature; an occasional full read remains a valid safety net.

## Versioning

Within `v1`, only additive changes (new optional body fields, new routing keys for new entity types). Consumers ignore
unknown fields and unbound routing keys. A breaking change uses a new exchange, `catalog.events.v2`.
