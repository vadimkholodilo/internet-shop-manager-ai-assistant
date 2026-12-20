# Implementation Plan: Shop Connector

**Branch**: `004-shop-connector` | **Date**: 2026-12-19 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/004-shop-connector/spec.md`

## Summary

Add `src/ShopConnector`, a stateless ASP.NET Core minimal API (.NET 10, Native AOT) that exposes the shop's catalog as
a shop-neutral contract: `GET /v1/health`, `GET /v1/categories`, `GET /v1/products` (page number and page size) and
`GET /v1/products/{sku}`. Every read goes to the shop through the shared library, which gains a reading contract
(`ICatalogReadingClient`) implemented by the OpenCart client. The OpenCart extension gains additive fields and two
options on its existing paged listing (page size, enabled only; plus storefront link, all photos, enabled category
slugs, ordered attributes); no new
write operations. The connector uses a new read-only shop key (`SHOP_READ_API_KEY`); the extension refuses writes made
with it, so a compromised connector cannot change the catalog (research R13). Errors are RFC 9457 Problem Details with type URIs pointing to pages in `docs/connector/errors/`.
The OpenAPI document is generated from code, committed at `contracts/shop-connector.v1.json` and guarded by a drift
test. The connector runs in the compose environment on the private network only; the dev override publishes it on
localhost. Decisions: [research.md](research.md); contract: [contracts/connector-api.md](contracts/connector-api.md).

## Technical Context

**Language/Version**: C# on .NET 10 (connector, library, tests); PHP 8 for the OpenCart extension changes

**Primary Dependencies**: ASP.NET Core minimal APIs and `Microsoft.AspNetCore.OpenApi` (new, Microsoft); tests add
`Microsoft.AspNetCore.Mvc.Testing`. No other new packages.

**Storage**: none (stateless by design, FR-004)

**Testing**: xUnit. New `tests/ShopConnector.UnitTests` (no Docker); `tests/ShopLoader.IntegrationTests` renamed to
`tests/Shop.IntegrationTests` and extended with connector and reading-client tests against the real shop
(Testcontainers); scripted-HTTP retry and failure-mapping tests in `tests/ShopClient.UnitTests`; `tools/smoke-test.sh` checks the
connector container's health.

**Target Platform**: Linux container (`runtime-deps:10.0`), in the existing compose environment

**Project Type**: web service plus a class library change and a PHP extension change

**Performance Goals**: a page of 100 products under 2 s, so 5,000 products under 2 minutes (SC-003); "shop unavailable" within 15 s (SC-004)

**Constraints**: no catalog storage or cache; reads always live; AOT and trim compatible (no reflection JSON);
shop-neutral contract; extension changes additive only (loader unchanged); private network only

**Scale/Scope**: 4 endpoints, 1 new service project, 1 new test project, 1 renamed test project, about 5 new library
types, 4 error pages, extension changes in one controller

## Constitution Check

*Gate before Phase 0; re-checked after Phase 1.*

| Principle | Check | Status |
|-----------|-------|--------|
| I. .NET for the shop side, Python for AI | Connector, library and tests are .NET; no AI code in this feature. The contract to future consumers is a committed OpenAPI file. | Pass |
| II. Integrate, never replace | Connector reads only through the library and the extension; all OpenCart specifics stay in the library's OpenCart client and the extension. Integration tests write to the test database only to prepare data the API cannot create, in `ShopTest` helpers, for items they created, never to assert (the test exception in Principle II, v2.1.0; research R14). The loader and the connector both call the shop only through the library (Principle II, v2.2.0). | Pass |
| III. Grounded and safe assistant | Single-product read is always live and never falls back to stale data, so the assistant can quote real prices (FR-004, FR-013). | Pass |
| IV. Human in the loop | Not affected. | N/A |
| V. Test-first with AI evaluations | Unit tests for logic without a shop, integration tests against the real shop, no stand-ins, each scenario once, shared helpers in `UnitTest`/`ShopTest`. No AI behaviour yet, so no evaluations. | Pass |
| VI. Language policy | Code and docs in English; catalog data stays Russian. | Pass |
| VII. Incremental simplicity | Only the four agreed operations; no state, events, broker, batch read or orders. Two justified additions below. | Pass |
| VIII. Infrastructure as code | Compose files describe the connector; no servers yet. | Pass |
| IX. Containers with dev overrides | Connector in the single-command environment; dev override publishes its port; default does not depend on it. | Pass |
| X. Layered services | Use cases in `Application/`, the HTTP adapter in `Api/`, composition in `Program.cs` and `Hosting/`; `ArchitectureTests` enforces the dependency rules. No domain layer: the connector has no rules beyond the shop's (Principle X, v2.3.0). | Pass |

**Post-design re-check (after Phase 1)**: unchanged, all pass. The extension changes are additive and the loader's
behaviour is untouched (checked by the existing loader tests).

## Project Structure

### Documentation (this feature)

```text
specs/004-shop-connector/
├── plan.md              # This file
├── research.md          # Decisions R1–R14
├── data-model.md        # Contract, library and mapping shapes
├── quickstart.md        # End-to-end validation
├── contracts/
│   └── connector-api.md # Design of the v1 HTTP contract
├── checklists/
│   └── requirements.md
└── tasks.md             # /speckit-tasks
```

### Source Code (repository root)

```text
contracts/
└── shop-connector.v1.json        # NEW generated OpenAPI document (committed, drift-tested)

docs/connector/
├── README.md                     # NEW what the connector is, how to call it, how to add a shop
└── errors/                       # NEW one page per problem type
    ├── invalid-request.md
    ├── unauthorized.md
    ├── product-not-found.md
    └── shop-unavailable.md

src/ShopClient/
├── ICatalogReadingClient.cs      # NEW reading contract
├── CategoryView.cs, ProductView.cs, ProductAttribute.cs, ProductPage.cs   # NEW read types
├── ShopClientFactory.cs          # + CreateCatalogReadingClient
├── OpenCart/OpenCartClient.cs    # + reading implementation
├── OpenCart/OpenCartJsonContext.cs  # + response types
└── README.md                     # + reading contract

src/ShopConnector/                # NEW ASP.NET Core minimal API, Native AOT, layered (Principle X, docs/architecture.md)
├── ShopConnector.csproj
├── Program.cs                    # composition only; healthcheck argument
├── Hosting/                      # ConnectorOptions (SHOP_URL, SHOP_READ_API_KEY, CONNECTOR_API_KEY, SHOP_TYPE), HealthCheckCommand
├── Application/                  # use cases: Catalog/ListCategories, ListProducts, GetProduct; Health/CheckShop
├── Api/                          # HTTP adapter: ApiServices (registration), CatalogEndpoints, HealthEndpoints, Paging, Problems, OpenAPI
│   ├── Contract/                 # contract DTOs (Product, Money, Category, ProductPage, Health) + JSON context + mapping
│   └── Authentication/           # ApiKeyAuthenticationHandler + options (standard ASP.NET Core scheme, research R4)
└── Dockerfile

shop/extension/ai_assistant/catalog/controller/api.php   # paged listing options, new read fields, read-only key (no new writes)
shop/entrypoint.sh                                       # refuse to start without both keys, or with equal keys
specs/001-test-shop/contracts/catalog-endpoint.md         # documents the extension additions

tests/
├── ShopConnector.UnitTests/      # NEW Support/UnitTest.cs; paging checks, mapping, problems, auth, contract drift, unreachable shop
├── ShopClient.UnitTests/         # + reading error mapping (scripted HTTP)
└── Shop.IntegrationTests/        # RENAMED from ShopLoader.IntegrationTests
    ├── Connector/                # NEW connector tests against the real shop
    ├── ShopClientTests.cs        # + reading through the factory
    └── Support/                  # + Connector helper (in-memory app, typed calls), CatalogApi `enabled` support

docker-compose.yml                # + connector service (no published port, health check)
docker-compose.dev.yml            # + connector port on 127.0.0.1
.env.example                      # + CONNECTOR_API_KEY, CONNECTOR_PORT
.github/workflows/pull-request.yml  # renamed project, connector unit tests
tools/smoke-test.sh               # + connector healthy
InternetShop.slnx, README.md, CLAUDE.md, tests/README.md   # updated structure
```

**Structure Decision**: one new service project beside the loader under `src/`, sharing `src/ShopClient`; contract
files at the repository root so consumers in any language see them; tests follow the existing split by "does it need the shop".

## Complexity Tracking

| Addition | Why Needed | Simpler Alternative Rejected Because |
|----------|------------|-------------------------------------|
| Rename `ShopLoader.IntegrationTests` to `Shop.IntegrationTests` | It is the single project owning the real shop (spec 002) and now covers the connector too | A second integration project would duplicate the shop containers; keeping the old name misleads every later feature |
| New reading contract in the library | The connector must not depend on catalog loading, and the shop-specific mapping belongs in the library (Principle II) | Calling the extension from the connector directly would put OpenCart code in the connector |
