# Catalog events

The connector tells other services that something in the catalog changed, so they do not have to re-read the whole
catalog to find out. A **shop-side sender** reports changes to the connector over HTTP; the connector stores them and
publishes them to RabbitMQ, where every **consumer** (the catalog search service, later others) receives them on its own
queue.

An event is a hint, not data: it says *which* product or category changed, never *what* changed. Consumers re-read the
entity through the connector's catalog reads.

- HTTP contract: `POST /v1/events` in [`contracts/shop-connector.v1.json`](../../contracts/shop-connector.v1.json)
- Broker contract: [`contracts/catalog-events.v1.asyncapi.yaml`](../../contracts/catalog-events.v1.asyncapi.yaml) and the
  message body schema [`contracts/catalog-event.v1.schema.json`](../../contracts/catalog-event.v1.schema.json)
- Design and decisions: [`specs/005-catalog-events/`](../../specs/005-catalog-events/)

```
shop-side sender --POST /v1/events--> connector --stores--> outbox (PostgreSQL)
                                          publisher --confirmed publish--> exchange catalog.events.v1 --> consumer queues
```

## For senders

Send batches of 1 to 100 notifications with a key that holds the scope `events:write`:

```bash
curl -s -X POST $C/v1/events -H "Authorization: Bearer $EVENTS_KEY" -H "Content-Type: application/json" -d '{
  "events": [
    {"eventId": "oc-7f3a-0001", "entityType": "product",  "entityId": "ABC-1", "change": "changed", "occurredAt": "2026-12-20T10:15:00+03:00"},
    {"eventId": "oc-7f3a-0002", "entityType": "category", "entityId": "shoes", "change": "deleted", "occurredAt": "2026-12-20T10:15:02Z"}
  ]}'
# 202 {"stored": 2, "repeats": 0}
```

| Field | Rule |
|---|---|
| `eventId` | 1–100 characters without control characters, unique within the batch; your id of this notification |
| `entityType` | `product` or `category` |
| `entityId` | 1–255 characters without control characters: the product's SKU or the category's slug, as the catalog reads use them |
| `change` | `changed` (also for a new entity) or `deleted` |
| `occurredAt` | RFC 3339 / ISO 8601 with `Z` or an offset; a time without a zone is refused; kept to 100 ns |

- **202** `{"stored", "repeats"}`: `stored` notifications will be published; `repeats` had an event id that is already
  stored and are dropped. `stored + repeats` is the batch size.
- **400** [`invalid-request`](errors/invalid-request.md): the whole batch is refused and nothing is stored; `errors`
  names every problem by position (`events[3].entityId`), or `events` for the count, or `body` for unreadable JSON.
- **401** / **403** [`forbidden`](errors/forbidden.md): no key, or a key without `events:write`.
- **413**: the body is over 256 KB (the server's limit; no problem document). Send fewer notifications per batch.
- **503** [`event-store-unavailable`](errors/event-store-unavailable.md): nothing was stored. Keep the batch and send
  **the same batch** again after `Retry-After`.

Rules for senders:

- **Retrying is always safe.** On a 503, on a timeout or on a network error whose outcome you do not know, send the same
  batch again with the same event ids: what was already stored counts as a repeat. Keep retrying until you get 202.
- **Choose stable event ids**, for example your change log's id. The same change must keep the same id across retries;
  two different changes must never share one. Ids are remembered for 7 days after publishing.
- **A changed SKU or slug** is two notifications: `deleted` for the old id and `changed` for the new one.
- **A category change** is reported for the category only. Do not report its products; consumers re-read them.
- A broker outage never reaches you: notifications wait in the connector until it is back.
- If the connector's database is recreated while it runs, it prepares the database again by itself; until then you get
  503 and retry as above.

## For consumers

| Item | Value |
|---|---|
| Broker | RabbitMQ, `amqp://rabbitmq:5672` in the environment (`localhost:5672` with the development override) |
| Exchange | `catalog.events.v1`, topic, durable, declared by the connector |
| Routing keys | `product.changed`, `product.deleted`, `category.changed`, `category.deleted` |
| AMQP properties | persistent, `content_type` `application/json`, `message_id` = `eventId`, `type` = `catalog.<entityType>.<change>`, `timestamp` = `receivedAt` |

```json
{"eventId": "oc-7f3a-0001", "entityType": "product", "entityId": "ABC-1", "change": "changed",
 "occurredAt": "2026-12-20T07:15:00Z", "receivedAt": "2026-12-20T07:15:00.412Z"}
```

Declare your own **durable quorum queue** and bind it with `product.*`, `category.*` or `#`. The connector never knows
your queue. Events published while your queue does not exist are not kept for you.

Rules for consumers:

1. **An event is a hint, not data.** On any event, re-read the entity (`GET /v1/products/{sku}`, `GET /v1/categories`).
   A `404 product-not-found` means the product is gone or disabled: remove it from your copy.
2. **Category events reach products.** On a category event, re-read the categories and every product in your copy that
   lists that slug.
3. **At-least-once.** The same event can arrive twice; deduplicate by `eventId` / `message_id` if that matters to you.
4. **No order guarantee.** Events are published in the order received, but do not rely on it; compare `occurredAt` with
   what you hold if you need to drop stale events.
5. **Start with a full read.** Bind your queue first, then read the full catalog; events that arrive meanwhile wait in
   your queue.
6. **Do not let your queue refuse events.** If your queue has a length limit with `x-overflow: reject-publish`, the
   broker refuses events while it is full. The connector retries a refused event for about 13 seconds, then skips it
   (logged as an error) so other consumers are not held up; your queue misses that event. Prefer no limit, or
   `drop-head`, and an occasional full read.
7. **Not every change produces an event.** Changes the shop side cannot see arrive only through a later reconciliation;
   an occasional full read stays a valid safety net.

A minimal consumer in Python with [`aio-pika`](https://aio-pika.readthedocs.io/):

```python
import asyncio, json
import aio_pika

async def main():
    connection = await aio_pika.connect_robust("amqp://connector:local-demo-rabbitmq-password-change-me@localhost:5672/")
    channel = await connection.channel()
    await channel.set_qos(prefetch_count=10)
    exchange = await channel.declare_exchange("catalog.events.v1", aio_pika.ExchangeType.TOPIC, durable=True)
    queue = await channel.declare_queue("search.catalog-events", durable=True, arguments={"x-queue-type": "quorum"})
    await queue.bind(exchange, routing_key="#")
    # Now read the full catalog through the connector, then handle events:
    async with queue.iterator() as messages:
        async for message in messages:
            async with message.process():  # acknowledged after the block, requeued if it raises
                event = json.loads(message.body)
                print(event["entityType"], event["entityId"], event["change"])  # re-read the entity here

asyncio.run(main())
```

## Guarantees

- A 202 means the notifications are stored durably; each is published at least once, also across broker outages and
  connector restarts. The one exception: an event the broker itself refuses five times in a row (a consumer's full
  queue set to refuse, see rule 6) is skipped and logged as an error.
- Repeated notifications are dropped for at least 7 days after publishing; after that an id is unknown again.
- Publishing follows the order received; delivery order is not guaranteed.
- The connector never calls the shop on this path, and catalog reads never depend on the database or the broker.

## Versioning

Within `v1`, only additive changes: new optional body fields, new routing keys for new entity types. Ignore unknown
fields and routing keys you did not bind. A breaking change gets a new exchange, `catalog.events.v2`, published in
parallel for a time.
