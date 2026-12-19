---

description: "Task list for the Shop Connector"
---

# Tasks: Shop Connector

**Input**: Design documents from `/specs/004-shop-connector/`

**Prerequisites**: plan.md, spec.md, research.md, data-model.md, contracts/connector-api.md, quickstart.md

**Tests**: Included. The constitution (Principle V) makes tests mandatory. Rules: logic without a shop in unit tests;
anything involving the shop in `tests/Shop.IntegrationTests` against the real shop; no stand-ins for the shop; each
scenario once; shared helpers in `UnitTest` / `ShopTest`; contract details (paths, field names) only in helpers. Write
a story's tests before its implementation and see them fail.

**Organization**: Grouped by user story. US1 and US2 are the MVP (catalog reads the search service and the assistant
need); US3 and US4 finish errors, docs and the environment.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies on unfinished tasks)
- **[Story]**: US1–US4 from spec.md
- Paths are relative to the repository root

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Rename the integration project and create the empty connector and its unit test project

- [X] T001 Rename `tests/ShopLoader.IntegrationTests` to `tests/Shop.IntegrationTests` with `git mv`: project file `Shop.IntegrationTests.csproj`, root namespace and every `namespace ShopLoader.IntegrationTests` to `Shop.IntegrationTests`; update `InternalsVisibleTo` in `src/ShopLoader/ShopLoader.csproj` and `src/ShopClient/ShopClient.csproj`, the path in `InternetShop.slnx`, the "Integration tests" step in `.github/workflows/pull-request.yml`, and `tests/README.md`; build and run the project to confirm nothing else changed (research R11)
- [X] T002 Create `src/ShopConnector/ShopConnector.csproj`: `Microsoft.NET.Sdk.Web`, `AssemblyName` `shop-connector`, `RootNamespace` `ShopConnector`, `PublishAot`, `InvariantGlobalization`, `IsAotCompatible`, trim and AOT analyzers on, `JsonSerializerIsReflectionEnabledByDefault=false`; package `Microsoft.AspNetCore.OpenApi` (10.0.x); project reference to `src/ShopClient/ShopClient.csproj`; `InternalsVisibleTo` `ShopConnector.UnitTests` and `Shop.IntegrationTests`; minimal `Program.cs` with `WebApplication.CreateSlimBuilder` that builds and runs (research R1)
- [X] T003 [P] Create `tests/ShopConnector.UnitTests/ShopConnector.UnitTests.csproj` modelled on `tests/ShopClient.UnitTests/ShopClient.UnitTests.csproj` plus `Microsoft.AspNetCore.Mvc.Testing` (10.0.x), referencing `src/ShopConnector/ShopConnector.csproj`; add `Microsoft.AspNetCore.Mvc.Testing` and a reference to `src/ShopConnector/ShopConnector.csproj` to `tests/Shop.IntegrationTests/Shop.IntegrationTests.csproj`
- [X] T004 Add `src/ShopConnector` (under `/src/`) and `tests/ShopConnector.UnitTests` (under `/tests/`) to `InternetShop.slnx`; add a `dotnet test tests/ShopConnector.UnitTests --configuration Release --no-build` step after "Shop client unit tests" in `.github/workflows/pull-request.yml`

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: The extension fields, the library's reading contract and the connector's skeleton (configuration,
contract types, problems, authentication) that every story uses

**⚠️ CRITICAL**: No user story work can begin until this phase is complete

- [X] T005 Extend `shop/extension/ai_assistant/catalog/controller/api.php` (research R6), additive only: product representation gains `enabled` (bool from `status`), `url` (absolute storefront link via the shop's URL builder in non-HTML mode, so `&` is not escaped), `image_urls` (main `image` first, then `product_image` rows by `sort_order`, absolute like `image_url`), `category_slugs` (slugs of enabled categories, ordered by category id), `attribute_list` (`[{name, value}]` ordered by attribute group sort order, attribute sort order, name); category representation gains `enabled`; no new write operations and no changes to the existing upserts; a second key `SHOP_READ_API_KEY` from the environment is accepted for `GET` only (compare both keys with `hash_equals`; any other method with the read-only key answers `403 {"error": "Read-only key"}` before reading, locking or writing anything; research R13); the existing paged `GET products?page=n` gains optional `limit` (1–1000, default 50 as today, else `400`) and `enabled_only=1` (disabled products left out of `items` and `total`), still ordered by `product_id`; without them the listing is unchanged (research R5, R6); in `shop/entrypoint.sh`, after the non-Apache passthrough and before waiting for the database, refuse to start when `SHOP_API_KEY` or `SHOP_READ_API_KEY` is missing or blank, or when they are equal, with a message naming the problem (research R13)
- [X] T006 [P] Document the T005 additions in `specs/001-test-shop/contracts/catalog-endpoint.md` (representations, the paged listing's `limit` and `enabled_only`, the read-only key and its `403`, the note that the shop-neutral contract now exists in `contracts/shop-connector.v1.json`)
- [X] T007 [P] Extend the test helper `tests/Shop.IntegrationTests/Support/CatalogApi.cs` (and its `ShopProduct` / `ShopCategory` / `ProductSpec` types) with the new fields and the new listing options (`ListProductsAsync(page, limit, enabledOnly)`); start the shop container with `SHOP_READ_API_KEY` set to a new `ShopStack.ReadApiKey` constant and expose a `CatalogApi` built with it (`ReadOnlyApi`) for the `403` tests; add `ExecuteSqlAsync(sql)` to `tests/Shop.IntegrationTests/ShopStack.cs` (runs the `mariadb` client in the test database container) and `DisableProductAsync(sku)` / `DisableCategoryAsync(slug)` (set `status = 0` in `oc_product` / `oc_category`) and `AddProductToCategoryAsync(sku, slug)` (a row in `oc_product_to_category`) helpers to `tests/Shop.IntegrationTests/Support/ShopTest.cs`, only for items the test created; tests write to the database only to prepare data the catalog API cannot create and never assert through it (research R14)
- [X] T008 [P] Integration tests for T005 in `tests/Shop.IntegrationTests/CatalogApiTests.cs`: new fields present and correct for a product with a photo (absolute `url` that opens the product page via `Storefront`, `image_urls` main first); a product disabled with `DisableProductAsync` is absent from the `enabled_only=1` listing and its `total` but `GET /products/{sku}` still returns it with `enabled: false`; the listing honours `limit` and rejects `limit=0` with `400`; `category_slugs` lists every enabled category of a product put in more categories with `AddProductToCategoryAsync`, and omits one disabled with `DisableCategoryAsync` (covered here once, not again in T021); the read-only key reads products and categories but a product upsert, a category upsert and an image upload with it answer `403` and change nothing (the product reads back unchanged); the shop image started on its own (no database) without `SHOP_READ_API_KEY`, and with it equal to `SHOP_API_KEY`, exits non-zero with a message naming the problem (a `ShopStack` helper starts the image with given environment and returns the exit code and logs)
- [X] T009 [P] Add the read types to `src/ShopClient`: `CategoryView(Slug, Name, Parent)`, `ProductAttribute(Name, Value)`, `ProductView(Sku, Name, Brand, Categories, Description, Attributes, Price, Quantity, Url, Images)`, `ProductPage(Items, Total)` as public sealed records with XML docs (data-model.md "Library types")
- [X] T010 Add `src/ShopClient/ICatalogReadingClient.cs`: `ICatalogReadingClient : IShopClient` with `Task<IReadOnlyList<CategoryView>> ListCategoriesAsync(CancellationToken cancellationToken = default)` (enabled categories only), `Task<ProductPage> ListProductsAsync(int page, int pageSize, CancellationToken cancellationToken = default)` (enabled products only; `page` 1 or more and `pageSize` 1–1000, else `ArgumentOutOfRangeException`), `Task<ProductView?> GetProductAsync(string sku, CancellationToken cancellationToken = default)` (null when unknown or disabled; blank SKU is `ArgumentException`); document failures as in `ICatalogLoadingClient`
- [X] T011 Implement `ICatalogReadingClient` in `src/ShopClient/OpenCart/OpenCartClient.cs` with response types in `src/ShopClient/OpenCart/OpenCartJsonContext.cs` (snake_case, source-generated): categories paged through `?page=n` until all `total` are read, disabled dropped; products via `?page=&limit=&enabled_only=1`, `Total` from the response's `total`; `GET /products/{sku}` (SKU percent-encoded) with 404 or `enabled: false` mapped to null; reuse `HttpRetry` and the existing failure mapping (`ShopUnavailableException` when the shop cannot be used); add `ShopClientFactory.CreateCatalogReadingClient` in `src/ShopClient/ShopClientFactory.cs` modelled on `CreateCatalogLoadingClient`
- [X] T012 [P] Unit tests in `tests/ShopClient.UnitTests/OpenCartClientTests.cs` using the existing scripted-HTTP helper: 503 after retries raises `ShopUnavailableException` (the accepted scripted-HTTP exception; 404 → null is covered against the real shop in T013); argument checks (blank SKU, `page` 0, `pageSize` 0 and 1001) throw before any request; factory test in `tests/ShopClient.UnitTests/ShopClientFactoryTests.cs` for `CreateCatalogReadingClient`
- [X] T013 [P] Integration tests in `tests/Shop.IntegrationTests/ShopClientTests.cs` through `CreateCatalogReadingClient`: a created product reads back with all fields; an unknown SKU and a disabled product read as null, and the disabled one is absent from pages and `Total`; paging with a small `pageSize` returns the products created by the test exactly once, in creation order (the shop is shared with other tests: read `Total` before creating, page only from the page where the new products start, and assert `Total` grew by the number created and enabled)
- [X] T014 Add `src/ShopConnector/ConnectorOptions.cs` (from environment: `SHOP_URL`, `SHOP_READ_API_KEY` (the read-only shop key; the connector never receives `SHOP_API_KEY`), `CONNECTOR_API_KEY`, optional `SHOP_TYPE` default OpenCart; missing or blank value stops start-up with a message naming it) and register one `ICatalogReadingClient` singleton in `src/ShopConnector/Program.cs` with `RequestTimeout` 5 s and `MaxRetries` 1 (research R8)
- [X] T015 [P] Add contract types in `src/ShopConnector/Contract/`: `Product`, `Money(Amount, Currency)`, `ProductAttribute`, `Category`, `ProductPage(Items, Page, PageSize, Total)`, `Health(Status, Shop)` and a camelCase source-generated `ConnectorJsonContext` registered in `Program.cs`; `Money.Amount` is "Decimal with exactly two fraction digits, `.` separator, no grouping (`"4990.00"`)", currency `"RUB"`; mapping `ProductView` → `Product` in `src/ShopConnector/Contract/ContractMapping.cs` (data-model.md)
- [X] T016 [P] Add `src/ShopConnector/Problems.cs`: base type URI `https://github.com/vadimkholodilo/internet-shop-manager-ai-assistant/blob/master/docs/connector/errors/`, builders for `invalid-request` (validation problem with `errors`), `unauthorized` (adds `WWW-Authenticate: Bearer`), `product-not-found` (`sku` extension), `shop-unavailable` (`Retry-After: 5`); in `Program.cs` `AddProblemDetails()`, an exception handler that maps `ShopUnavailableException` to `shop-unavailable` and anything else to a 500 problem without details, and JSON console logging with scopes (research R3, R12)
- [X] T017 [P] Add `src/ShopConnector/Authentication/ApiKeyAuthenticationHandler.cs` and `ApiKeyAuthenticationOptions.cs`: an `AuthenticationHandler` for scheme `ApiKey` that reads the bearer token, compares it with `CONNECTOR_API_KEY` via `CryptographicOperations.FixedTimeEquals`, returns a `ClaimsPrincipal` on success, `NoResult` for a missing header or another scheme and `Fail` for a wrong key, and writes the `unauthorized` problem from `Problems` in `HandleChallengeAsync`; in `Program.cs` register `AddAuthentication("ApiKey").AddScheme<…>`, `AddAuthorization` with a fallback policy requiring an authenticated user, `UseAuthentication`/`UseAuthorization`, and mark `/v1/health` and `/openapi/v1.json` `AllowAnonymous()` (research R4)
- [X] T018 Create `tests/ShopConnector.UnitTests/Support/UnitTest.cs` (base class: an in-memory connector via `WebApplicationFactory<Program>` configured with a test key and a shop URL where nothing listens, typed request helpers that hold the paths and JSON field names) and `tests/Shop.IntegrationTests/Support/Connector.cs` (the in-memory connector pointed at `ShopStack.ShopUrl` with `ShopStack.ReadApiKey`, so every connector test also proves reads work with the read-only key, typed calls for the four endpoints returning parsed bodies or problems), exposed as `Connector` on `ShopTest`

**Checkpoint**: extension, library and connector skeleton build; T008, T012, T013 pass

---

## Phase 3: User Story 1 - Read the whole catalog through one shop-neutral contract (Priority: P1) 🎯 MVP

**Goal**: A consumer lists all categories and pages through all products on sale, shop-neutrally

**Independent Test**: Page through all products with a small page size and read all categories against the seeded shop;
every enabled product appears exactly once with fields matching the catalog

### Tests for User Story 1

- [X] T019 [P] [US1] Unit tests in `tests/ShopConnector.UnitTests/PagingTests.cs`: defaults (`page` 1, `pageSize` 100); `page` 0, `pageSize` 0 and 501, and non-numbers answer `invalid-request` with one `errors` entry per bad parameter, before the shop is called
- [X] T020 [P] [US1] Unit tests in `tests/ShopConnector.UnitTests/ContractMappingTests.cs`: price `4990` → `"4990.00"`, `0.5` → `"0.50"`, currency `"RUB"`; missing brand, description, attributes, categories and photos map to empty string / empty list, never null; attribute order kept
- [X] T021 [P] [US1] Integration tests in `tests/Shop.IntegrationTests/Connector/CatalogListingTests.cs`: paging with `pageSize` 2 returns the products created by the test once each, in creation order, and `total` grows only by the enabled ones (read `total` before creating and page only from where the new products start, as the shop is shared with other tests), and a page past the end is empty with the same `total`; a product disabled with `DisableProductAsync` is absent; an out-of-stock product (quantity 0) is present; categories include a created child with its parent slug and exclude a disabled one; a product's `url` and `images` are absolute; reading twice without changes gives identical results; a product created between two page reads appears on a later page and nothing is repeated

### Implementation for User Story 1

- [X] T022 [US1] Add `src/ShopConnector/Paging.cs`: parse and check `page` (1 or more, default 1) and `pageSize` (1 to 500, default 100), returning the values or the `errors` entries (research R5)
- [X] T023 [US1] Implement `GET /v1/categories` and `GET /v1/products` in `src/ShopConnector/Endpoints/CatalogEndpoints.cs`: categories as `{ items }`; products check `page` and `pageSize` with `Paging`, answering `invalid-request` with an `errors` entry per bad parameter, call `ListProductsAsync(page, pageSize)`, map items and return `items`, `page`, `pageSize` and `total`; register on the `/v1` group with OpenAPI metadata (summaries, response types, problem responses)

**Checkpoint**: US1 tests pass; a full pull works through the connector

---

## Phase 4: User Story 2 - Get the current state of one product before quoting it (Priority: P1)

**Goal**: The single-product read returns the shop's current data, or a clear error, never stale data

**Independent Test**: Change a product's price and read it at once; read an unknown or disabled SKU; read with the
shop unreachable

### Tests for User Story 2

- [X] T024 [P] [US2] Integration tests in `tests/Shop.IntegrationTests/Connector/ProductReadTests.cs`: after `Api.UpsertProductAsync` changes the price, the next connector read returns the new `price.amount`; unknown SKU and disabled SKU answer 404 `product-not-found` with the `sku` extension; a SKU with characters that need percent-encoding reads correctly
- [X] T025 [P] [US2] Unit tests in `tests/ShopConnector.UnitTests/ShopUnavailableTests.cs` (connector pointed at a closed local port, no shop involved): `GET /v1/products/{sku}`, `GET /v1/products` and `GET /v1/categories` answer 503 `shop-unavailable` with `Retry-After` and no product data, each within 15 seconds

### Implementation for User Story 2

- [X] T026 [US2] Implement `GET /v1/products/{sku}` in `src/ShopConnector/Endpoints/CatalogEndpoints.cs`: `GetProductAsync`, null → `product-not-found`, otherwise the mapped Product; OpenAPI metadata for 200, 401, 404, 503

**Checkpoint**: US1 and US2 pass: the MVP the search service and the assistant need

---

## Phase 5: User Story 3 - Consistent, documented errors and access control (Priority: P2)

**Goal**: Every failure is a documented Problem Details document; only key holders read the catalog; the published
contract matches the service

**Independent Test**: No key, bad key, bad page size, unknown SKU, unreachable shop: each a valid problem whose `type`
links to an existing page; the committed OpenAPI file equals the served one

### Tests for User Story 3

- [X] T027 [P] [US3] Unit tests in `tests/ShopConnector.UnitTests/AuthTests.cs`: missing key, wrong key and a non-Bearer scheme answer 401 `unauthorized` with `WWW-Authenticate: Bearer` on all three catalog endpoints; `/v1/health` and `/openapi/v1.json` answer without a key; building the app without `CONNECTOR_API_KEY` or `SHOP_READ_API_KEY` (missing or blank) fails with a message naming the variable
- [X] T028 [P] [US3] Unit tests in `tests/ShopConnector.UnitTests/ProblemTests.cs`: every problem the connector can produce (one 400, one 401, one 503) has content type `application/problem+json`, `type`, `title`, `status`, `instance` and a non-empty `traceId` (that the same id is on the log line is checked by hand in quickstart step 11, research R12); each `type` URI ends in the name of a file that exists in `docs/connector/errors/`; an unexpected exception gives a 500 problem with no exception text
- [X] T029 [P] [US3] Contract drift test in `tests/ShopConnector.UnitTests/ContractTests.cs`: fetch `/openapi/v1.json` from the in-memory app and compare (normalized JSON) with `contracts/shop-connector.v1.json`; when `UPDATE_CONTRACT=1` write the file instead and pass (research R2)

### Implementation for User Story 3

- [X] T030 [P] [US3] Write `docs/connector/errors/invalid-request.md`, `unauthorized.md`, `product-not-found.md`, `shop-unavailable.md`: what the error means, the fields it carries, what a consumer should do (fix the request / check the key / drop the product from its copy / retry after `Retry-After`)
- [X] T031 [US3] Map `/openapi/v1.json` (`AddOpenApi` / `MapOpenApi`) in `src/ShopConnector/Program.cs` with title "Shop Connector", version `v1`, the bearer security scheme on the `/v1` group and problem responses documented; generate and commit `contracts/shop-connector.v1.json` with `UPDATE_CONTRACT=1 dotnet test tests/ShopConnector.UnitTests --filter Contract`, then review it against `specs/004-shop-connector/contracts/connector-api.md`

**Checkpoint**: all error paths documented and tested; contract committed and guarded

---

## Phase 6: User Story 4 - The connector runs with the rest of the environment (Priority: P2)

**Goal**: The one-command environment includes a healthy connector on the private network; the dev override exposes it

**Independent Test**: From a clean clone `docker compose up -d` gives a healthy connector; with the dev override it
answers on localhost

### Tests for User Story 4

- [X] T032 [P] [US4] Integration test in `tests/Shop.IntegrationTests/Connector/HealthTests.cs`: against the real shop `/v1/health` answers `{ "status": "ok", "shop": "ok" }`; unit test in `tests/ShopConnector.UnitTests/HealthTests.cs`: with no shop it answers 200 `{ "status": "degraded", "shop": "unavailable" }` within 5 seconds
- [X] T033 [P] [US4] Extend `tests/Shop.IntegrationTests/ComposeConfigTests.cs`: the default compose file publishes no connector port and gives it a health check; the dev override publishes it on `127.0.0.1` only; the default file does not reference the override

### Implementation for User Story 4

- [X] T034 [US4] Implement `GET /v1/health` in `src/ShopConnector/Endpoints/HealthEndpoints.cs` (readiness check bounded to 2 s, always 200) and the `healthcheck` command-line argument in `src/ShopConnector/Program.cs` (GET `http://localhost:8080/v1/health`, exit 0 on 200, 1 otherwise; research R9); listen on port 8080
- [X] T035 [US4] Create `src/ShopConnector/Dockerfile` modelled on `src/ShopLoader/Dockerfile` (AOT build stage with clang, `runtime-deps:10.0`, non-root `$APP_UID`, `EXPOSE 8080`, entrypoint `/app/shop-connector`); it must pass the repository's hadolint and trivy checks (`tools/check-changed.sh`)
- [X] T036 [US4] Add the `connector` service to `docker-compose.yml` (build from the repository root with `src/ShopConnector/Dockerfile`, `depends_on: shop: service_healthy`, environment `SHOP_URL=http://shop`, `SHOP_READ_API_KEY` (not `SHOP_API_KEY`), `CONNECTOR_API_KEY` with the local default `local-demo-connector-key-change-me`, health check `["CMD", "/app/shop-connector", "healthcheck"]`, no published ports); publish `127.0.0.1:${CONNECTOR_PORT:-8081}:8080` in `docker-compose.dev.yml`; pass `SHOP_READ_API_KEY` (local default `local-demo-read-api-key-change-me`) to the `shop` service too; add `SHOP_READ_API_KEY`, `CONNECTOR_API_KEY` and `CONNECTOR_PORT` with comments to `.env.example`
- [X] T037 [US4] Extend `tools/smoke-test.sh`: after seeding, wait until `docker compose ps connector` reports healthy (fail after 2 minutes, printing its logs)

**Checkpoint**: full environment starts with a healthy connector

---

## Phase 7: Polish & Cross-Cutting Concerns

- [X] T038 [P] Write `docs/connector/README.md`: purpose, the four operations with `curl` examples, authentication (including that the connector holds only the read-only shop key and why), freshness rule (all reads live, no cache), paging rules (including the known cost: a product removed or re-enabled during a full read can be missed or read twice in that read; match by SKU), compatibility rules, link to `contracts/shop-connector.v1.json` and the error pages, how another shop is supported (a new library client plus its shop-side API; nothing in the connector changes)
- [X] T039 [P] Update `src/ShopClient/README.md` (reading contract, `CreateCatalogReadingClient`, who uses which contract), `tests/README.md` (the three-plus-one projects, where connector tests go, the `Connector` helper, `UPDATE_CONTRACT=1`), `README.md` (roadmap row for 004, the connector in "Try the test shop" with the dev override) and `CLAUDE.md` (feature list)
- [ ] T040 Run `dotnet format InternetShop.slnx --verify-no-changes`, `tools/lint-php.sh`, the Docker lint on changed files, all test projects and `tools/smoke-test.sh`; walk through `specs/004-shop-connector/quickstart.md` by hand, including the SC-001 full read and the SC-003 timing; fix what fails

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: none; T001 first (other tasks refer to the new project name)
- **Foundational (Phase 2)**: after Setup; blocks all stories. Inside: T005 → T007/T008, T011 (the client needs the new fields); T009 → T010 → T011 → T012/T013; T014–T017 after T002 and T010; T018 after T014–T017
- **US1 (Phase 3)** and **US2 (Phase 4)**: after Phase 2; independent of each other (both edit `CatalogEndpoints.cs`, so do T023 before T026 if one person does both)
- **US3 (Phase 5)**: after Phase 2; T029/T031 are best done after US1 and US2 so the committed contract includes every endpoint
- **US4 (Phase 6)**: after Phase 2; independent of US1–US3
- **Polish (Phase 7)**: after all stories

### Within Each Story

Tests first (they fail), then implementation, then the checkpoint.

### Parallel Opportunities

- Phase 1: T003 beside T002
- Phase 2: T006, T007, T008 in parallel after T005; T009 beside T005; T015, T016, T017 in parallel
- US1: T019, T020, T021 together
- US3: T027, T028, T029, T030 together
- US4: T032, T033 together; T035 beside T034

## Parallel Example: User Story 1

```text
Task: "Unit tests in tests/ShopConnector.UnitTests/PagingTests.cs"
Task: "Unit tests in tests/ShopConnector.UnitTests/ContractMappingTests.cs"
Task: "Integration tests in tests/Shop.IntegrationTests/Connector/CatalogListingTests.cs"
```

## Implementation Strategy

### MVP First (US1 + US2)

1. Phase 1 and Phase 2
2. US1: full pull works
3. US2: live single read works
4. **Stop and validate**: all Phase 2–4 tests green (the compose service and the quickstart walk-through come with US4)

### Incremental Delivery

1. MVP (US1 + US2): everything the next feature (the catalog search service) needs to start
2. US3: documented errors and the committed contract consumers generate a client from
3. US4: the connector in the default one-command environment
4. Polish, then one pull request (constitution workflow; push sparingly: commit often, push once when green locally)
