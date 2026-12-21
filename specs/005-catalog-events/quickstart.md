# Quickstart: Catalog Change Events

How to see the feature working end to end. Contracts: [contracts/events-api.md](contracts/events-api.md),
[contracts/catalog-events.md](contracts/catalog-events.md).

## Prerequisites

Docker with the Compose plugin; .NET 10 SDK for the tests.

## 1. Start everything with the ports open locally

```bash
cp .env.example .env    # optional; all keys and passwords have local defaults
docker-compose -f docker-compose.yml -f docker-compose.dev.yml up -d
docker-compose ps       # expect: postgres, rabbitmq, connector healthy; postgres-setup exited 0
C=http://localhost:8081
READ=local-demo-connector-key-change-me          # CONNECTOR_API_KEY, scope catalog:read
SEND=local-demo-connector-events-key-change-me   # CONNECTOR_EVENTS_KEY, scope events:write
```

RabbitMQ management page: <http://localhost:15672> (user and password from `.env`).

## 2. Validation scenarios

| # | Do | Expect |
|---|----|--------|
| 1 | `curl -s $C/v1/health` | `{"status":"ok","shop":"ok","eventStore":"ok","broker":"ok"}` |
| 2 | In the management page, create a queue `qs-test` and bind it to exchange `catalog.events.v1` with key `#` | Exchange exists (declared by the connector) |
| 3 | `curl -s -X POST -H "Authorization: Bearer $SEND" -H 'Content-Type: application/json' $C/v1/events -d '{"events":[{"eventId":"qs-1","entityType":"product","entityId":"ABC-1","change":"changed","occurredAt":"2026-12-20T10:00:00+03:00"}]}'` | `202 {"stored":1,"repeats":0}` |
| 4 | "Get messages" on `qs-test` | One message, routing key `product.changed`, `message_id` `qs-1`, `occurredAt` `2026-12-20T07:00:00Z` |
| 5 | Repeat step 3 | `202 {"stored":0,"repeats":1}`; no new message in `qs-test` |
| 6 | `docker-compose stop rabbitmq`, post with `eventId` `qs-2`, check health | `202 {"stored":1,…}`; health `broker: unavailable`, connector still healthy |
| 7 | `docker-compose start rabbitmq`, wait up to 30 s | `qs-2` in `qs-test` (SC-005) |
| 8 | Step 3 with `$READ` | `403 forbidden`, `scope: events:write` |
| 9 | `curl -s -H "Authorization: Bearer $SEND" $C/v1/categories` | `403 forbidden`, `scope: catalog:read` |
| 10 | Step 3 with `"entityType":"order"` and no `eventId` | `400 invalid-request` naming `events[0].entityType` and `events[0].eventId`; nothing in `qs-test` |
| 11 | `docker-compose stop postgres`, repeat step 3 with a new id | `503 event-store-unavailable` with `Retry-After` within 10 s; catalog reads still work |
| 12 | `docker-compose start postgres`, retry | `202` |
| 13 | `docker exec -it $(docker-compose ps -q postgres) psql -U connector -d postgres -c 'select 1'` | Refused: the connector's user can only connect to its own database |

## 3. Automated checks

```bash
dotnet test tests/ShopConnector.UnitTests     # validation, keys, problems, event schema, schema script drift, architecture
dotnet test tests/Shop.IntegrationTests       # needs Docker: delivery, repeats, outages, restarts, clean-up, scopes
tools/smoke-test.sh                           # the compose environment, including health of the new dependencies
```
