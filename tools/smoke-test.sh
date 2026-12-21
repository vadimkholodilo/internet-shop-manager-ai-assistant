#!/usr/bin/env bash
# Starts the demo exactly as a reader would (docker compose up -d) and checks that the seeded shop and the connector are up.
# Usage: tools/smoke-test.sh [--keep]    (--keep leaves the stack running afterwards)
set -euo pipefail

cd "$(dirname "$0")/.."
[ -f .env ] || cp .env.example .env
set -a; . ./.env; set +a
PORT="${SHOP_PORT:-8080}"
KEY="${SHOP_API_KEY:-local-demo-api-key-change-me}"
# Expectations come from the demo catalog: its product count and a brand that needs no URL encoding.
EXPECTED=$(grep -c '"sku":' data/sample-catalog.json)
BRAND=$(grep -o '"brand": "[A-Za-z0-9]*"' data/sample-catalog.json | head -1 | sed 's/.*: "\(.*\)"/\1/')

cleanup() {
    status=$?
    if [ "$status" -ne 0 ]; then docker compose logs --tail 80 || true; fi
    if [ "${1:-}" != "--keep" ]; then docker compose down -v >/dev/null 2>&1 || true; fi
    exit "$status"
}
trap 'cleanup "${1:-}"' EXIT

docker compose down -v >/dev/null 2>&1 || true
start=$(date +%s)
docker compose up -d --build

# The connector's PostgreSQL server is prepared by a one-shot job; RabbitMQ carries catalog events (spec 005).
echo "waiting for postgres-setup to finish and for postgres and rabbitmq to be healthy"
for _ in $(seq 1 90); do
    [ "$(docker compose ps -a postgres-setup --format '{{.State}}')" = "exited" ] \
        && [ "$(docker compose ps postgres --format '{{.Health}}')" = "healthy" ] \
        && [ "$(docker compose ps rabbitmq --format '{{.Health}}')" = "healthy" ] && break
    sleep 2
done
code=$(docker compose ps -a postgres-setup --format '{{.ExitCode}}')
[ "$code" = "0" ] || { echo "postgres-setup exited with code $code"; docker compose logs postgres-setup; exit 1; }
[ "$(docker compose ps rabbitmq --format '{{.Health}}')" = "healthy" ] || { echo "rabbitmq is not healthy"; exit 1; }

echo "waiting for the loader to finish"
for _ in $(seq 1 120); do
    state=$(docker compose ps -a loader --format '{{.State}}')
    [ "$state" = "exited" ] && break
    sleep 2
done
code=$(docker compose ps -a loader --format '{{.ExitCode}}')
[ "$code" = "0" ] || { echo "loader exited with code $code"; exit 1; }
echo "seeded in $(( $(date +%s) - start )) seconds"

# The connector publishes no port by default; its container health check calls its health endpoint (spec 004).
echo "waiting for the connector to be healthy"
for _ in $(seq 1 60); do
    [ "$(docker compose ps connector --format '{{.Health}}')" = "healthy" ] && break
    sleep 2
done
[ "$(docker compose ps connector --format '{{.Health}}')" = "healthy" ] || { echo "the connector is not healthy"; docker compose logs --tail 40 connector; exit 1; }

# Health from inside the compose network (the connector image has no curl): every dependency must be ok.
echo "waiting for the connector to report the shop, the event store and the broker ok"
for _ in $(seq 1 30); do
    health=$(docker run --rm --network "$(docker compose ps connector --format '{{.Networks}}' | cut -d, -f1)" curlimages/curl:8.11.1 -fsS http://connector:8080/v1/health || true)
    [ "$health" = '{"status":"ok","shop":"ok","eventStore":"ok","broker":"ok"}' ] && break
    sleep 2
done
[ "$health" = '{"status":"ok","shop":"ok","eventStore":"ok","broker":"ok"}' ] || { echo "connector health: $health"; exit 1; }

total=$(curl -fsS -H "Authorization: Bearer $KEY" "http://localhost:$PORT/catalog-api/products" | grep -o '"total":[0-9]*' | cut -d: -f2)
[ "${total:-0}" -ge "$EXPECTED" ] || { echo "expected at least $EXPECTED products, found ${total:-0}"; exit 1; }

home=$(curl -fsS "http://localhost:$PORT/")
grep -q 'lang="ru"' <<<"$home" || { echo "storefront is not in Russian"; exit 1; }
results=$(curl -fsS "http://localhost:$PORT/index.php?route=product/search&search=$BRAND&language=ru-ru")
grep -q '₽' <<<"$results" || { echo "no prices in rubles"; exit 1; }

echo "second 'docker compose up -d' must create nothing new"
docker compose up -d
for _ in $(seq 1 60); do
    [ "$(docker compose ps -a loader --format '{{.State}}')" = "exited" ] && break
    sleep 2
done
docker compose logs loader | tail -3 | grep -q 'Products: 0 created' || { echo "second run created products"; exit 1; }
[ "$(curl -fsS -H "Authorization: Bearer $KEY" "http://localhost:$PORT/catalog-api/products" | grep -o '"total":[0-9]*' | cut -d: -f2)" = "$total" ] || { echo "product count changed"; exit 1; }

echo "OK: $total products, Russian storefront, healthy connector with its event store and broker, idempotent re-run"
