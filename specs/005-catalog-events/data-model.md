# Data Model: Catalog Change Events

Shapes behind [plan.md](plan.md). Wire formats: [contracts/events-api.md](contracts/events-api.md) (HTTP) and
[contracts/catalog-events.md](contracts/catalog-events.md) (broker).

## Contract types (what senders and consumers see)

### ChangeNotification (request item)

| Field | Type | Rule |
|---|---|---|
| `eventId` | string | required, 1–100 characters, unique within the batch |
| `entityType` | string | `product` or `category` |
| `entityId` | string | required, 1–255 characters; the SKU for a product, the slug for a category |
| `change` | string | `changed` or `deleted` |
| `occurredAt` | string | ISO 8601 timestamp with `Z` or an offset |

No other properties are accepted.

### ChangeBatch (request body)

`{"events": ChangeNotification[]}`: 1 to 100 items. Validation runs over the whole batch and reports every problem by
position, as keys `events[<index>].<field>` (or `events` for the count, `body` for unreadable JSON).

### ChangeBatchResult (`202` body)

| Field | Type | Meaning |
|---|---|---|
| `stored` | integer | notifications stored now (will be published) |
| `repeats` | integer | notifications whose event id was already stored (not stored or published again) |

`stored + repeats` equals the batch size.

### CatalogEvent (broker message body)

| Field | Type | Meaning |
|---|---|---|
| `eventId` | string | as sent |
| `entityType` | string | as sent |
| `entityId` | string | as sent |
| `change` | string | as sent |
| `occurredAt` | string | the sent instant, in UTC (`…Z`) |
| `receivedAt` | string | when the connector stored it, UTC |

### Health (extended)

`{"status": "ok"|"degraded", "shop": "ok"|"unavailable", "eventStore": "ok"|"unavailable", "broker": "ok"|"unavailable"}`.
`status` is `ok` only when all three are `ok`. Additive within `v1`.

### Problems (new types)

| Type | Status | When | Extra |
|---|---|---|---|
| `forbidden` | 403 | a valid key without the operation's scope | `scope`: the scope required |
| `event-store-unavailable` | 503 | the database is unreachable, too slow, or not yet prepared | `Retry-After: 5` |

## Application types (`src/ShopConnector/Application/Events`, no transport or storage types)

- `CatalogChange`: `EventId`, `EntityType` (enum `Product`, `Category`), `EntityId`, `Change` (enum `Changed`,
  `Deleted`), `OccurredAt` (`DateTimeOffset`, UTC). Built by the HTTP adapter after parsing; the use case validates the
  rules that every adapter shares (lengths, distinct ids, count).
- `PendingChange`: a `CatalogChange` plus `ReceivedAt` and its `Sequence`.
- `AcceptResult`: `Stored`, `Repeats`; or a validation failure with the list of `(index, field, message)`.
- Ports:
  - `ICatalogChangeOutbox`: `AddNewAsync(changes, receivedAt)` → `(stored, repeats)`; `TakePendingAsync(max)`;
    `MarkPublishedAsync(eventIds, publishedAt)`; `PurgePublishedBeforeAsync(cutoff)` → count; `IsReachableAsync()`.
    Throws `EventStoreUnavailableException` when the database cannot be reached or is not prepared.
  - `ICatalogEventPublisher`: `PublishAsync(pendingChange)` (completes when the broker confirmed; throws
    `EventBrokerUnavailableException` otherwise); `IsReachableAsync()`.

## Storage (`connector` database, schema `public`)

### Table `outbox_events`

| Column | Type | Notes |
|---|---|---|
| `event_id` | `varchar(100)` | primary key (deduplication) |
| `sequence` | `bigint` | `GENERATED ALWAYS AS IDENTITY`, unique; publishing order |
| `entity_type` | `varchar(16)` | `product`, `category` |
| `entity_id` | `varchar(255)` | |
| `change` | `varchar(16)` | `changed`, `deleted` |
| `occurred_at` | `timestamptz` | |
| `received_at` | `timestamptz` | |
| `published_at` | `timestamptz` null | null while pending |

Indexes: partial `ix_outbox_events_pending` on `(sequence)` where `published_at is null` (the publisher's query);
partial `ix_outbox_events_published_at` on `(published_at)` where `published_at is not null` (the purge).

### State of an entry

```
(stored) --broker confirmed--> published --7 days--> (deleted)
   |  \__ broker failure: stays pending, retried
   \__ never deleted while pending
```

A repeat of a stored event id never creates a second row; after deletion (7 days after publishing) the id is unknown
again.

### Queries (all fixed, precompiled for AOT)

1. existing ids: `outbox_events.Where(e => ids.Contains(e.EventId)).Select(e => e.EventId)`
2. insert new rows (`AddRange`, `SaveChanges`)
3. pending: `Where(e => e.PublishedAt == null).OrderBy(e => e.Sequence).Take(max)`
4. mark: `Where(e => ids.Contains(e.EventId)).ExecuteUpdate(PublishedAt = now)`
5. purge: `Where(e => e.PublishedAt != null && e.PublishedAt < cutoff).ExecuteDelete()`

## Configuration (connector)

| Variable | Meaning |
|---|---|
| `CONNECTOR_KEYS__<n>__NAME` / `__KEY` / `__SCOPES` | API keys with comma-separated scopes (`catalog:read`, `events:write`) |
| `CONNECTOR_DB_CONNECTION_STRING` | Npgsql connection string to the `connector` database |
| `CONNECTOR_BROKER_URL` | `amqp://user:password@host:5672/` |
| `SHOP_URL`, `SHOP_READ_API_KEY`, `SHOP_TYPE` | unchanged |

`CONNECTOR_API_KEY` is no longer read by the connector (compose maps it to `CONNECTOR_KEYS__0__KEY`).
