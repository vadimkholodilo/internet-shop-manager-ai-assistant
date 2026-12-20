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
  it at `/openapi/v1.json`. A copy is committed at `contracts/shop-connector.v1.json` (repository root, where consumers
  in any language find it). A unit test starts the app in memory (no shop needed), fetches the document and fails if it differs
  from the committed file; run with `UPDATE_CONTRACT=1` it rewrites the file instead. The `tests` check therefore fails
  on any drift (SC-006).
- **Rationale**: one source of truth (the code), a reviewable file any consumer can generate a client from, and no
  build-time tooling. Root-level `contracts/` makes the service boundary visible.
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

- **Decision**: the standard ASP.NET Core authentication and authorization pipeline. A custom
  `ApiKeyAuthenticationHandler : AuthenticationHandler<ApiKeyAuthenticationOptions>`, registered as the default scheme
  (`ApiKey`) with `AddAuthentication().AddScheme<…>`, reads `Authorization: Bearer <token>` and compares it with the
  configured key using `CryptographicOperations.FixedTimeEquals`. Success returns a `ClaimsPrincipal` for the caller
  (one shared identity for now, authentication type `ApiKey`); a missing header or another scheme is `NoResult`, a
  wrong key is `Fail`. `HandleChallengeAsync` writes the `unauthorized` problem with `WWW-Authenticate: Bearer`, and
  `HandleForbiddenAsync` is left at the default (no policies forbid yet). Authorization is secure by default: a
  fallback policy requires an authenticated user, so every endpoint needs the key unless it opts out;
  `/v1/health` and `/openapi/v1.json` opt out with `AllowAnonymous()`. The key comes from `CONNECTOR_API_KEY`; the
  service refuses to start without it. All of this works with Native AOT.
- **Rationale**: the standard pipeline is what readers of an ASP.NET Core service expect, puts the caller in
  `HttpContext.User` (logs, later per-consumer keys or claims), and lets authorization grow with policies (for example
  an orders scope) without touching endpoints. It also keeps the planned move to tokens cheap: switching to JWT bearer
  (for example issued by an identity provider, with the device authorization flow for interactive tools) replaces the
  scheme registration with `AddJwtBearer` and leaves endpoints, the fallback policy and the tests' expectations
  (401 with `WWW-Authenticate: Bearer`) unchanged. The cost over a filter is about 30 lines.
- **Alternatives**: an endpoint filter on the `/v1` group (a dozen lines, but bypasses `HttpContext.User` and
  authorization, so every later change rewrites it); JWT now (an identity provider for one shared consumer is more than
  this slice needs, Principle VII); no key at all on the private network (cheap now, but the key costs little and keeps
  a misconfigured port from leaking the catalog).

## R5. Paging

- **Decision**: page numbers, passed through to the extension's existing paged listing (user decision, at least for
  now). `GET /v1/products?page=<n>&pageSize=<m>`: `page` 1 or more (default 1), `pageSize` 1 to 500 (default 100).
  The answer carries `items`, `page`, `pageSize` and `total` (enabled products). A page past the end is an empty page
  with the total, not an error. A parameter that is not a whole number or is out of range answers `invalid-request` naming it.
- **Order**: the extension's existing order, `product_id` ascending (OpenCart's auto-increment primary key, so new
  products come last and the query uses the primary key). Not by SKU: `model` has no index in OpenCart.
- **Rationale**: the shop already pages this way, so the connector adds no paging logic of its own and the extension
  only gains a page size and an enabled-only filter. Simplest thing that works for a periodic full pull (Principle VII).
- **Known cost**: offset paging is not stable under changes in the middle of the order: a product disabled or deleted
  before the current page shifts later products back by one (one product missed in that read), and a product
  re-enabled before it shifts them forward by one (one product read twice). New products sort last and cause neither.
  The next full read corrects both. Consumers match products by SKU (so a repeat is harmless) and should not treat one
  missing read as a deletion if that matters to them; the connector documents this.
- **Alternatives**: keyset cursor on `product_id` (no skips; possible later as an additive `v1` parameter or `v2`);
  keyset on SKU (rejected: `model` is not indexed or unique in OpenCart).

## R6. What the OpenCart extension adds (FR-014)

All changes are additive; the loader's requests and the existing representation fields are unchanged.

- **Paged listing options**: the existing `GET /catalog-api/products?page=<n>` gains two optional parameters:
  `limit` (1 to 1000, else `400`; default 50, today's page size) and `enabled_only=1` (leave disabled products out of
  both `items` and `total`). Without them the listing is unchanged (the loader's tests, the test helpers and the smoke
  test use it).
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

- **Decision**: add `ICatalogReadingClient : IShopClient` with `ListCategoriesAsync`, `ListProductsAsync(page,
  pageSize)` and `GetProductAsync(sku)` (returns null for an unknown or disabled product), new read types (`CategoryView`,
  `ProductView`, `ProductAttribute`, `ProductPage`) and `ShopClientFactory.CreateCatalogReadingClient`. The OpenCart
  client implements it; disabled categories are filtered in the client. Reads reuse the library's retry and failure
  rules (`ShopUnavailableException` when the shop cannot be used).
- **Rationale**: spec 002 anticipated read operations being added to the library by the connector feature; a separate
  reading contract keeps the connector from depending on catalog loading, as the loader does not depend on reading.
- **Names**: `View` types avoid clashing with the write types (`CatalogProduct`) and with the integration tests'
  `ShopProduct` helper type.

## R8. Timeouts and "shop unavailable" within 15 seconds

- **Decision**: the connector configures its shop connection with a 5 s request timeout, 1 retry and a 2 s limit on a
  `Retry-After` pause (worst case about 12 s for one shop request; a shop asking for a longer pause gets no retry; a
  refused connection fails in well under a second). `ShopUnavailableException` becomes the
  `shop-unavailable` problem with `Retry-After: 5`. Health checks the shop with `WaitUntilReadyAsync` limited to 2 s.
- **Rationale**: meets SC-004 with margin; a consumer doing a full pull retries the failed page itself.
- **Slow shop**: giving up on a shop that hangs is the library's behaviour, already tested in
  `tests/ShopClient.UnitTests/OpenCartClientTests.cs` (a scripted shop that never answers). The connector only sets the
  values, so this feature adds no slow-shop test; the refused-connection path is tested end to end (T025).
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
  - New `tests/ShopConnector.UnitTests`: paging parameter checks, mapping of library types to contract types (price format,
    empty fields), problem mapping, authentication, the contract drift test (R2), the shop-unavailable path (connector
    pointed at an address where nothing listens: no shop involved, so it is a unit test).
  - Reading-client retry and failure mapping without a shop (503 after retries to `ShopUnavailableException`) joins
    the existing scripted-HTTP tests in `ShopClient.UnitTests`, the accepted exception for answers the real shop cannot
    give on demand; everything the real shop can do (404 to null, disabled to null) is tested against it in
    `Shop.IntegrationTests`.
- **Rationale**: Principle V: each scenario once, at the level that proves most; no stand-in for the shop (the
  unreachable-address case is a real failure, not a stand-in). A misnamed integration project would mislead every
  later feature, and renaming now is mechanical.

## R12. Logging

- **Decision**: JSON console logging with scopes enabled, so each line carries the hosting scope's `TraceId`; one log
  entry per failed request at warning (4xx is information) with the problem type.
- **Rationale**: FR-011 (trace id in error and log) with built-in providers only.
- **Testing**: not covered by an automated test on purpose (Principle V). The trace id on log lines comes from the
  framework's hosting scope and JSON console formatter; a test would check that configuration of a library rather than
  this project's code, and capturing console output in an in-memory host is brittle. The tests check the part the
  project owns (every problem carries a non-empty `traceId`, T028); the log side is checked by hand in the quickstart.

## R13. Read-only shop key for the connector

- **Decision**: the extension reads a second key, `SHOP_READ_API_KEY`, from the shop container's environment besides
  `SHOP_API_KEY`. Both are compared with `hash_equals`. A request with the read-only key may only use `GET`; any other
  method answers `403 {"error": "Read-only key"}` before anything is read or locked. The loader keeps `SHOP_API_KEY`;
  the connector gets only `SHOP_READ_API_KEY`. Both keys are required: the shop's entrypoint refuses to start when
  either is missing or blank, or when they are equal, with a message naming the problem (the same `:?` style it already
  uses for `SHOP_DB_PASSWORD`). The check runs before the shop waits for its database, so a misconfigured shop fails
  at once. Likewise the connector refuses to start without `CONNECTOR_API_KEY` or `SHOP_READ_API_KEY`.
- **Why fail at start-up**: a missing key is a configuration mistake; a shop that started anyway would silently refuse
  every connector read (or, with equal keys, let the connector write), and the error would show up far from its
  cause.
- **Rationale**: the connector is the assistant's only path to the shop. Without its own key it would hold the
  loader's key, which can write through the extension, so a compromised connector could change products despite
  having no write endpoints itself. With a read-only key the worst case is reading the catalog, which is public on
  the storefront anyway.
- **Alternatives**: one shared key (the gap above); per-operation scopes or tokens (more than two fixed roles need).

## R14. How tests prepare data the catalog API cannot create

- **Decision**: integration tests write directly to the test shop's database, but only to prepare data that the catalog
  API cannot create (user decision): `status = 0` in `oc_product` / `oc_category` to disable an item, and a row in
  `oc_product_to_category` to put a product in a second category (the API's upsert takes one category). This goes
  through `ShopStack`, which runs the `mariadb` client inside the test database container. Only the helpers
  `DisableProductAsync`, `DisableCategoryAsync` and `AddProductToCategoryAsync` in `ShopTest` do this, and only for
  items the test created. Tests never read results from the database; they assert through the API and the connector.
- **Rationale**: the assistant must never be able to change the catalog. A write path added only for tests (an
  `enabled` field on the extension's upserts) would exist in production too and widen what a compromised component
  could do. Tests touching the test database is the lesser evil: it exists only in test containers.
- **Constitution**: allowed by the test exception in Principle II (v2.1.0): tests may write to the test database only
  to prepare data the API cannot create. Product code never touches the database, and the demo data is still loaded
  only through the API.
- **Alternatives**: an `enabled` field on the extension's upserts (rejected by the user for the reason above);
  driving the OpenCart admin UI from tests (slow and brittle).
