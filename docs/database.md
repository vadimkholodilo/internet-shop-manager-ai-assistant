# Databases

The shop keeps its own MariaDB (`db` in compose): OpenCart only installs on MySQL-compatible databases, and no project
service ever reads it (constitution Principle II).

The project's own services share **one PostgreSQL server** (`postgres`, `postgres:17-alpine`, volume `postgres-data`).
Each service gets its own database and its own user, and reaches no other database:

| Service | Database | User | Password variable |
|---|---|---|---|
| Shop connector (outbox of catalog events, spec 005) | `connector` | `connector` | `CONNECTOR_DB_PASSWORD` |

## How it is set up

[`infra/postgres/setup.sh`](../infra/postgres/setup.sh) runs as the one-shot service `postgres-setup` on **every**
`docker compose up`, after the server is healthy. For each service listed in it, it creates the user and the database if
they do not exist, makes the user the owner, applies the password from the environment, and revokes `CONNECT` on every
database (the services' and the default `postgres` and `template1`) from `PUBLIC`, so a service's user can connect to its
own database only. It never drops anything: running it again changes nothing. Services that use the server start after
it has completed successfully.

`docker-entrypoint-initdb.d` scripts are not used on purpose: they run only on an empty volume, so adding a service later
would need `docker compose down -v`.

## Adding a service

1. Add a line `<name> <PASSWORD_VARIABLE>` to `SERVICES` in `infra/postgres/setup.sh`.
2. Pass that variable to `postgres-setup` in `docker-compose.yml` and add it, with a `-change-me` default, to
   `.env.example`.
3. Give the service a connection string to `Host=postgres;Database=<name>;Username=<name>;Password=…`, and make it
   depend on `postgres-setup` with `condition: service_completed_successfully`.

The next `docker compose up` creates the new database next to the existing ones; no data is lost.

## The connector's schema

The connector owns one table, `outbox_events` (see `specs/005-catalog-events/data-model.md`). Its schema comes from EF
Core migrations (`src/ShopConnector/Persistence/Migrations`) as an idempotent SQL script,
`src/ShopConnector/Persistence/Schema/schema.sql`, embedded in the binary and applied by the connector itself in the
background at start-up, retrying while the database is down. After changing the model:

```bash
dotnet ef migrations add <Name> --project src/ShopConnector --output-dir Persistence/Migrations
UPDATE_SCHEMA=1 dotnet test tests/ShopConnector.UnitTests --filter SchemaScript
```

A unit test fails if the model has changes without a migration or the committed script differs from the migrations.

## Development

With the development override the server is on `localhost:${POSTGRES_PORT:-5432}`:

```bash
docker-compose -f docker-compose.yml -f docker-compose.dev.yml up -d
psql "host=localhost port=5432 dbname=connector user=connector password=local-demo-connector-db-password-change-me"
```

The default configuration publishes no port.
