# Research: Shop Connector

Decisions behind [plan.md](plan.md). The architecture choices (stateless connector, full pull by consumers, no
events or broker, live reads only, Problem Details) were made in the design discussion before the spec and are recorded
in the spec's Scope and Clarifications; they are not repeated here.

## R1. Web framework and hosting

- **Decision**: ASP.NET Core minimal API on .NET 10 (`WebApplication.CreateSlimBuilder`), published with Native AOT,
  JSON through a source-generated `JsonSerializerContext`. The image is `runtime-deps:10.0`, like the loader.
- **Rationale**: Minimal APIs, Problem Details and the built-in OpenAPI document generator all support Native AOT in
  .NET 10; the shop client library is already AOT compatible. A small, fast-starting image matches the loader and keeps
  the environment light.
- **Alternatives**: controllers (no AOT support, more ceremony); a non-AOT image (simpler, but drops the analyzers
  that keep the library and the service reflection-free, and would make the two .NET images differ for no gain).

## R2. Where the published contract lives and how it is kept in sync

- **Decision**: code first. The service generates its OpenAPI document with `Microsoft.AspNetCore.OpenApi` and serves
  it at `/openapi/v1.json`. A copy is committed at `contracts/shop-connector.v1.json` (repository root, next to code in
  both languages). A unit test starts the app in memory (no shop needed), fetches the document and fails if it differs
  from the committed file; run with `UPDATE_CONTRACT=1` it rewrites the file instead. The `tests` check therefore fails
  on any drift (SC-006).
- **Rationale**: one source of truth (the code), a reviewable file the Python side can generate a client from, and no
  build-time tooling. Root-level `contracts/` makes the cross-language boundary visible.
- **Alternatives**: contract first (hand-written YAML plus validation of every response against it: two sources of
  truth and a validator dependency); build-time generation with `Microsoft.Extensions.ApiDescription.Server` (works, but
  runs the app during every build and adds a moving part to the AOT build).

## R3. Error format

- **Decision**: `AddProblemDetails()` with the default writer, which already adds `traceId` (the W3C trace id of the
  request). Errors are produced with `TypedResults.Problem` / `TypedResults.ValidationProblem` from one `Problems` class
  that owns the type URIs. An exception handler turns unexpected failures into a 500 problem without details. Type URIs
  are `https://github.com/vadimkholodilo/internet-shop-manager-ai-assistant/blob/master/docs/connector/errors/<type>.md`
  (the repository is public, so the links resolve); the pages live in `docs/connector/errors/`.
- **Rationale**: built in, AOT compatible, and what clients in any language already parse. The trace id in the problem
  matches the `TraceId` the hosting log scope puts on every log line, so a consumer's error report leads to the log.
- **Alternatives**: a custom error schema (rejected by the user); `urn:` type identifiers (stable, but do not lead to
  the documentation FR-012 asks for).

## R4. Authentication

- **Decision**: an endpoint filter on the `/v1` catalog group compares the bearer token with the configured key using
  `CryptographicOperations.FixedTimeEquals`; failure answers the `unauthorized` problem with `WWW-Authenticate: Bearer`.
  `/v1/health` and `/openapi/v1.json` are outside the group. The key comes from `CONNECTOR_API_KEY`; the service refuses
  to start without it.
- **Rationale**: one shared key on a private network (Clarifications) needs no authentication scheme, tokens or
  identity; a filter is a dozen lines and keeps 401s in the same Problem Details format.
- **Alternatives**: the ASP.NET authentication handler pipeline (more code for one static key); no key at all on the
  private network (cheap now, but the key costs little and keeps a misconfigured port from leaking the catalog).

## R5. Paging and the cursor

- **Decision**: keyset paging on SKU. The cursor is the last SKU of a page, base64url-encoded with a `v1:` prefix
  (opaque to consumers, versionable). The connector asks the shop for `limit + 1` products after that SKU; if it gets
  more than `limit`, it returns `limit` items and a cursor, otherwise no cursor. Limits: default 100, 1 to 500. An
  undecodable cursor or an out-of-range limit answers `invalid-request` naming the parameter.
- **Rationale**: "after this SKU" cannot skip or repeat a product that exists throughout the read, whatever is added or
  removed elsewhere (FR-005); a page number can. The `limit + 1` probe avoids a trailing empty page.
- **Ordering note**: the order is the shop's ordering of SKUs (case-insensitive in OpenCart, which also treats SKUs as
  case-insensitive keys). Consumers rely only on the order being stable, not on a particular collation.

## R6. What the OpenCart extension adds (FR-014)

All changes are additive; the loader's requests and the existing representation fields are unchanged.

- **Keyset listing**: `GET /catalog-api/products?after=<sku>&limit=<n>` (limit 1 to 1000) returns enabled products
  only, ordered by SKU, as `{ "items": [...] }`. Without `after`/`limit` the existing `?page=n` listing is unchanged
  (the test helpers and the smoke test use it).
- **New product fields**: `enabled` (status), `url` (storefront page, absolute, built with the shop's URL builder in
  non-HTML mode so `&` is not escaped), `image_urls` (main photo first, then additional photos by sort order),
  `category_slugs` (slugs of the product's enabled categories, ordered by category id), `attribute_list` (ordered
  `{ name, value }` pairs, in the storefront's order: attribute group, then attribute sort order, then name).
- **New category field**: `enabled`. The category list keeps paging by 50; the client pages through it.
- **No new writes**: the extension's write operations are unchanged. Nothing here adds a way to manage products, and
  the connector, the only path the assistant has to the shop, stays read-only (see R14).
- **Rationale**: the extension is the only place that can read OpenCart's status, categories and photo tables; doing
  the filtering there keeps pages full and the connector shop-neutral.

## R7. Shop client library: a reading contract

- **Decision**: add `ICatalogReadingClient : IShopClient` with `ListCategoriesAsync`, `ListProductsAsync(afterSku,
  limit)` and `GetProductAsync(sku)` (returns null for an unknown or disabled product), new read types (`CategoryView`,
  `ProductView`, `ProductAttribute`, `ProductPage`) and `ShopClientFactory.CreateCatalogReadingClient`. The OpenCart
  client implements it; disabled categories are filtered in the client. Reads reuse the library's retry and failure
  rules (`ShopUnavailableException` when the shop cannot be used).
- **Rationale**: spec 002 anticipated read operations being added to the library by the connector feature; a separate
  reading contract keeps the connector from depending on catalog loading, as the loader does not depend on reading.
- **Names**: `View` types avoid clashing with the write types (`CatalogProduct`) and with the integration tests'
  `ShopProduct` helper type.

## R8. Timeouts and "shop unavailable" within 15 seconds

- **Decision**: the connector configures its shop connection with a 5 s request timeout and 1 retry (worst case about
  10.5 s for a hanging shop; a refused connection fails in well under a second). `ShopUnavailableException` becomes the
  `shop-unavailable` problem with `Retry-After: 5`. Health checks the shop with `WaitUntilReadyAsync` limited to 2 s.
- **Rationale**: meets SC-004 with margin; a consumer doing a full pull retries the failed page itself.
- **Alternatives**: the library defaults (3 retries, 100 s request timeout) would exceed 15 s by far.

## R9. Container health check without curl

- **Decision**: the connector binary accepts a `healthcheck` argument: it requests `http://localhost:8080/v1/health`
  and exits 0 on a 200. The compose health check runs `["/app/shop-connector", "healthcheck"]`. Health answers 200
  whenever the connector runs (with `shop: unavailable` when the shop is down), so the container is healthy even while
  the shop is restarting.
- **Rationale**: `runtime-deps` has no curl or wget; adding them grows the image and the attack surface.

## R10. Network exposure

- **Decision**: the default compose file publishes no connector port; other services reach it as `http://connector:8080`
  on the compose network. `docker-compose.dev.yml` publishes it on `127.0.0.1:${CONNECTOR_PORT:-8081}`.
- **Rationale**: Clarifications: private network only. The smoke test checks the container's health status instead of
  calling a published port.

## R11. Test layout

- **Decision**:
  - Rename `tests/ShopLoader.IntegrationTests` to `tests/Shop.IntegrationTests` (project, namespace, CI step,
    README): it is the one project that owns the real shop (spec 002) and now tests the loader, the client and the
    connector. Connector tests go in a `Connector/` folder and run the connector in memory with
    `WebApplicationFactory`, pointed at the shared `ShopStack`.
  - New `tests/ShopConnector.UnitTests`: cursor encoding, mapping of library types to contract types (price format,
    empty fields), problem mapping, authentication, the contract drift test (R2), the shop-unavailable path (connector
    pointed at an address where nothing listens: no shop involved, so it is a unit test).
  - Reading-client error mapping without a shop (404 to null, 503 to `ShopUnavailableException`) joins the existing
    scripted-HTTP tests in `ShopClient.UnitTests`; reading against the real shop goes in `Shop.IntegrationTests`.
- **Rationale**: Principle V: each scenario once, at the level that proves most; no stand-in for the shop (the
  unreachable-address case is a real failure, not a stand-in). A misnamed integration project would mislead every
  later feature, and renaming now is mechanical.

## R12. Logging

- **Decision**: JSON console logging with scopes enabled, so each line carries the hosting scope's `TraceId`; one log
  entry per failed request at warning (4xx is information) with the problem type.
- **Rationale**: FR-011 (trace id in error and log) with built-in providers only.

## R13. Read-only shop key for the connector

- **Decision**: the extension reads a second key, `SHOP_READ_API_KEY`, from the shop container's environment besides
  `SHOP_API_KEY`. Both are compared with `hash_equals`. A request with the read-only key may only use `GET`; any other
  method answers `403 {"error": "Read-only key"}` before anything is read or locked. The loader keeps `SHOP_API_KEY`;
  the connector gets only `SHOP_READ_API_KEY`. An empty or unset read-only key is never accepted.
- **Rationale**: the connector is the assistant's only path to the shop. Without its own key it would hold the
  loader's key, which can write through the extension, so a compromised connector could change products despite
  having no write endpoints itself. With a read-only key the worst case is reading the catalog, which is public on
  the storefront anyway.
- **Alternatives**: one shared key (the gap above); per-operation scopes or tokens (more than two fixed roles need).

## R14. How tests disable products and categories

- **Decision**: integration tests set `status = 0` directly in the shop's database (`oc_product`, `oc_category`),
  through `ShopStack`, which runs the `mariadb` client inside the test database container. Only the test helpers
  `DisableProductAsync` / `DisableCategoryAsync` in `ShopTest` do this, and only for items the test created.
- **Rationale**: the assistant must never be able to change the catalog. A write path added only for tests (an
  `enabled` field on the extension's upserts) would exist in production too and widen what a compromised component
  could do. Tests touching the test database is the lesser evil: it exists only in test containers.
- **Constitution**: Principle II forbids database access "including for loading test data". This is a justified,
  test-only exception recorded in the plan's Complexity Tracking; product code still never touches the database.
- **Alternatives**: an `enabled` field on the extension's upserts (rejected by the user for the reason above);
  driving the OpenCart admin UI from tests (slow and brittle).
