# internet-shop-manager-ai-assistant

AI assistant that helps customers of an existing internet shop find products, order and track orders
in chat, with shop managers supervising and taking over. See `README.md` for the overview and roadmap.

All project rules (stack, shop integration, safety, language, IaC, testing, PR workflow) are in
`.specify/memory/constitution.md`, which overrides other practices. Read it before planning or coding.

## Workflow

Spec Kit, one feature per directory in `specs/`, one feature at a time. Features so far: `001-test-shop`,
`002-shared-shop-client` (the shop client library in `src/ShopClient`), `003-real-demo-catalog` and `004-shop-connector`
(the read-only, shop-neutral catalog service in `src/ShopConnector`, docs in `docs/connector/`) and `005-catalog-events`
(catalog change notifications through the connector's outbox to RabbitMQ, the shared PostgreSQL server in `infra/`);
the catalog search service comes next. Services are layered as described in `docs/architecture.md`. The required PR check is defined in
`.github/workflows/pull-request.yml`.
