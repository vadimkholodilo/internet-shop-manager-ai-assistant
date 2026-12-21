# internet-shop-manager-ai-assistant

An AI assistant for internet shops. It helps customers choose products, place orders and track them
in a chat, while shop managers supervise conversations and step in at any time.

The assistant **supports** shop managers and does not replace them. It takes over routine product-selection
questions so managers can spend time on complaints, returns, suppliers, the catalog and loyal customers.

This is a pet project built in the open, with a series of posts in a Telegram channel (in Russian).

## How it works

- Integrates with an **existing** shop strictly through the shop's official API. It never touches the
  shop's database and does not build its own shop.
- Customers write in free-form Russian text, first in Telegram and later in a website chat, with one
  shared conversation history.
- The assistant only offers products that exist in the catalog, never creates an order without explicit
  confirmation, never asks for payment details, and hands off to a human when unsure.

## Roadmap

Development is spec-driven ([Spec Kit](https://github.com/github/spec-kit)). Each feature lives in `specs/`.

| # | Feature | Status | Depends on |
|---|---------|--------|------------|
| 001 | [Test electronics shop](specs/001-test-shop/spec.md): OpenCart in Docker, JSON product loader, generated sample catalog | Implemented | none |
| 002 | [Shared shop client library](specs/002-shared-shop-client/spec.md): the shop client moves out of the loader into `src/ShopClient`, behind shop-neutral contracts | Implemented | 001 |
| 003 | [Real demo catalog](specs/003-real-demo-catalog/spec.md): 100 real electronics products from public Wildberries data replace the generated sample (`tools/build-catalog`) | Implemented | 001 |
| 004 | [Shop connector](specs/004-shop-connector/spec.md): a service that gives other services shop-neutral, read-only access to the catalog ([`docs/connector/`](docs/connector/README.md)) | Implemented | 002 |
| 005 | [Catalog change events](specs/005-catalog-events/spec.md): a shop-side sender reports catalog changes to the connector, which publishes them to RabbitMQ for every subscribed service; a shared PostgreSQL server for the services ([`docs/connector/events.md`](docs/connector/events.md), [`docs/database.md`](docs/database.md)) | Implemented | 004 |

Next: the catalog search service, public address and order API, then the shop AI assistant (product search, ordering, order tracking, handoff, ratings).
Features are specified one at a time.

Not planned yet: voice messages, returns, manager analytics, telephony.

## Try the test shop

The test shop is an OpenCart electronics store in Russian, seeded with 100 real electronics products (see
[`data/README.md`](data/README.md) for the source and terms). The only
prerequisite is Docker with the Compose plugin.

```bash
cp .env.example .env      # optional, the defaults work as they are
docker-compose up -d
```

`up -d` returns once the shop is healthy; the loader then fills it in about half a minute
(`docker-compose logs -f loader`, it exits with code 0 when done). Then open <http://localhost:8080>.
Running the command again changes nothing: the loader updates existing items and never duplicates them.

| What | Where |
|------|-------|
| Storefront | <http://localhost:8080> (change the port with `SHOP_PORT` in `.env`) |
| Administration | <http://localhost:8080/admin> (`admin` / `admin` by default, see `.env`) |
| Catalog API | `http://localhost:8080/catalog-api/...`, `Authorization: Bearer <SHOP_API_KEY>` (or the read-only `SHOP_READ_API_KEY`) |
| Shop connector | `http://connector:8080` inside the environment only; on localhost with the development override (below) |
| PostgreSQL (the services' databases) and RabbitMQ (catalog events) | inside the environment only; on localhost with the development override |

The catalog API is an OpenCart extension in `shop/extension/ai_assistant/`; `tools/package-extension.sh` builds `dist/ai_assistant.ocmod.zip`, which a shop can install and update through Extensions > Installer.

If the port is already taken, Docker reports `port is already allocated`; set another `SHOP_PORT` in `.env`.
Stop with `docker-compose down`, or `docker-compose down -v` to also delete the shop's data.

**Loading your own catalog.** Put a product file (format in [`data/README.md`](data/README.md)) and its images
anywhere and run the loader against the running shop:

```bash
dotnet run --project src/ShopLoader -- --file my-catalog.json --url http://localhost:8080 --api-key local-demo-api-key-change-me
```

The optional `--shop` flag names the kind of shop (default and only supported value: `opencart`). The loader talks to
the shop through the [`src/ShopClient`](src/ShopClient/README.md) library, which the shop connector shares.

**Development.** The development override also publishes the databases, the connector and RabbitMQ on localhost, so
tools and services under development can run on your machine:

```bash
docker-compose -f docker-compose.yml -f docker-compose.dev.yml up -d   # shop :8080, database :3306, connector :8081,
                                                                       # PostgreSQL :5432, RabbitMQ :5672 (management :15672)
curl -s -H "Authorization: Bearer local-demo-connector-key-change-me" "http://localhost:8081/v1/products?pageSize=5"
```

The [shop connector](docs/connector/README.md) is how other services read the catalog: shop-neutral, read-only, always
live, with RFC 9457 errors. Its contract is [`contracts/shop-connector.v1.json`](contracts/shop-connector.v1.json).
It also publishes [catalog change events](docs/connector/events.md) to RabbitMQ; the RabbitMQ management page is at
<http://localhost:15672> with the development override (user and password from `RABBITMQ_USER` / `RABBITMQ_PASSWORD`).

The loader is a Native AOT .NET 10 program and the connector a .NET 10 service (a JIT image, since EF Core's AOT mode is
not ready, see `specs/005-catalog-events/research.md` R3); `dotnet run` works with the .NET 10 SDK. Tests: `dotnet test`
runs unit tests and integration tests, which start real OpenCart, MariaDB, PostgreSQL and RabbitMQ containers with
Testcontainers (Docker required, the first run builds the images).
`tools/smoke-test.sh` runs the real `docker compose up -d` demo and checks the result. How the tests are organised, and how to write one, is in [`tests/README.md`](tests/README.md).

**Quality checks.** The same checks run wherever code changes, so quality does not depend on who edits:

- `tools/check-changed.sh` checks the files it is given: `dotnet build` for C#, `php -l` for PHP, and for Docker files
  `hadolint`, `docker build --check`, `docker compose config` and `trivy config` (HIGH and CRITICAL). Findings accepted on
  purpose are listed with reasons in `.hadolint.yaml` and `.trivyignore.yaml`.
- A pre-commit hook formats the staged C# files and then runs that script on the staged files. Enable it once per
  clone with `git config core.hooksPath .githooks`, and install the linters with `brew install hadolint trivy`
  (a missing linter is reported and skipped). `git commit --no-verify` skips it.
- Claude Code runs the same script on its changes before finishing a turn (`.claude/hooks/check-code.sh`).
- CI is the final gate: `dotnet format --verify-no-changes`, `tools/lint-php.sh`, the Docker linters (only when a
  Dockerfile, a compose file or the linter configuration changed; they are installed at a pinned version and checked
  against a checksum), and the tests.

How it is built is described in [`specs/001-test-shop/`](specs/001-test-shop/plan.md).

## Principles

The binding rules are in [`.specify/memory/constitution.md`](.specify/memory/constitution.md). In short:
.NET-first backend (Python only where AI tooling is materially better), API-only shop integration, a safe
and grounded assistant, humans in the loop, tested AI behavior, small incremental slices, and
infrastructure managed only as code.

## Language policy

- Specs, docs, code, comments and developer discussion: **English**.
- Customer-facing conversations and the test shop content: **Russian** only.

## License

See [LICENSE](LICENSE).
