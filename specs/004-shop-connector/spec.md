# Feature Specification: Shop Connector

**Feature Branch**: `004-shop-connector`

**Created**: 2026-12-19

**Status**: Draft

**Input**: User description: "Shop connector service (feature 004). A stateless .NET service that exposes the shop's
catalog to other services through a shop-neutral, version-controlled HTTP contract. It is the only component that talks
to the shop's API, using the existing ShopClient library. Stateless: no connector database, no versions, no events, no
RabbitMQ, no webhooks; consumers do a periodic full pull and compare content hashes themselves. Endpoints: health,
categories, paged products, one product by SKU; every endpoint reads the shop live, no cache. Errors use
RFC 9457 Problem Details. Out of scope: orders, the catalog search service, loader changes, connector state."

## Scope

The AI assistant and its catalog search service (both future features) need the shop's catalog in a
form that does not depend on which shop it is. This feature adds the **shop connector**: a small service that is the
only component calling the shop, and that offers every other service one shop-neutral contract for reading the catalog.
New shops are supported by adding a client for that shop to the shop client library (and the shop-side API it
needs); the connector service and its contract stay unchanged (constitution Principle II).

The connector keeps no state. Consumers that need a copy of the catalog, such as the future search index, read the
whole catalog on a schedule and detect changes themselves. Push updates (shop webhooks and change events) are a possible
later feature; nothing here may prevent adding them.

**In scope**: the connector service and its published contract; the catalog reads it offers (health, categories, paged
products, one product); its error format and error documentation; the shop catalog API changes the contract needs; the
connector in the one-command environment; tests and documentation.

**Out of scope** (do not build now): orders and order status; the catalog search service and the assistant; any change
to the loader; any storage, cache, versioning, change events, message broker or webhooks; a batch "several products at
once" read; supporting a shop other than OpenCart.

## Clarifications

### Session 2026-12-19

- Q: Should products a manager disabled in the shop be left out entirely, or returned with a "hidden" flag? → A: Left
  out. They are not listed, and reading one by SKU answers "product not found"; consumers never see a hidden state.
- Q: Who can reach the connector: only services inside the environment's private network, or also the internet? → A:
  Private network only. It is never published to the internet; the development override exposes it on the local
  machine only. One shared key, no rate limiting.
- Q: Should health be callable without the API key? → A: Yes. It reports only the connector's status and the shop's
  reachability, never catalog data, so the container health check needs no secret.
- Q: When a shop puts one product in several categories, does the connector report one category or all? → A: All, as a
  list of category slugs.
- Q: Should the connector be able to change the catalog in the shop if it were compromised? → A: No. The shop's catalog
  API gets a separate read-only key for the connector; writes with it are refused. No write path is added for tests (see the next answer).
- Q: May tests write to the shop's database directly? → A: Only in tests, and only to prepare data that cannot be
  created through the shop's catalog API (for example disabling an item or adding a product to a second category),
  because the connector is read-only and no write path is added for tests. Product code never touches the database.
- Q: Cursor or page numbers for the product listing? → A: Page numbers, as the shop's catalog API already pages, at
  least for now. The known cost (a product removed or re-enabled during a full read can cause one miss or one repeat
  in that read) is accepted; a cursor can be added later.

## User Scenarios & Testing *(mandatory)*

The users of this feature are developers of the services that consume the catalog (first, the future search service and
assistant) and the developer running the environment.

### User Story 1 - Read the whole catalog through one shop-neutral contract (Priority: P1)

A consuming service lists all categories, then pages through all products until there are no more pages. It gets every
product the shop is selling, each with the same fields whatever the shop is, without knowing anything about the shop.

**Why this priority**: The search index, and so the assistant, cannot exist without a complete copy of the catalog.

**Independent Test**: Start the environment, read all categories and page through all products with a small page size;
compare the result with the seeded catalog file: every sold product appears exactly once with matching fields.

**Acceptance Scenarios**:

1. **Given** the seeded shop, **When** a consumer pages through the products to the end, **Then** it receives every
   product on sale exactly once, in a stable order, and the total tells it when there are no more pages.
2. **Given** the seeded shop, **When** a consumer reads the categories, **Then** it receives every category with its
   parent, in one response.
3. **Given** a product with a price, stock, characteristics and a photo, **When** it is read, **Then** the response
   carries its SKU, name, brand, categories, description, characteristics in the shop's order, price in rubles, stock, a
   link to its storefront page and absolute photo links with the main photo first.
4. **Given** the same unchanged shop, **When** the catalog is read twice, **Then** both reads return identical data.
5. **Given** a product a manager disabled in the shop, **When** the catalog is read, **Then** that product is not in it.

---

### User Story 2 - Get the current state of one product before quoting it (Priority: P1)

Before the assistant states a price or offers to order, it reads that one product by SKU and gets its current price and
stock straight from the shop, never an older copy.

**Why this priority**: Constitution Principle III: the assistant may state only facts supported by the shop, and a
stale price is worse than no answer.

**Independent Test**: Change a product's price in the shop, then read it by SKU: the new price is returned immediately.
Stop the shop and read again: the request fails with "shop unavailable" instead of returning any data.

**Acceptance Scenarios**:

1. **Given** a product whose price was just changed in the shop, **When** it is read by SKU, **Then** the new price is
   returned.
2. **Given** an unknown or disabled SKU, **When** it is read, **Then** the answer is "product not found" naming the SKU.
3. **Given** the shop does not answer, **When** any catalog read is made, **Then** the answer is "shop unavailable" with
   a hint when to retry, and no product data.

---

### User Story 3 - Consistent, documented errors and access control (Priority: P2)

A consumer developer handles every failure the same way, in the standard error format their framework already
understands, and finds what each error means in the repository. Only services holding the connector's key can read the
catalog.

**Why this priority**: Consumers may be written in another language by the same developer later; a standard format and
written error docs keep both sides simple.

**Independent Test**: Send a request without a key, with a bad page size, for an unknown SKU and with the shop stopped;
each answer is a standard error document with a stable type that links to its description in the repository.

**Acceptance Scenarios**:

1. **Given** a request without the key or with a wrong key, **When** it is sent to any catalog endpoint, **Then** it is
   rejected as unauthorized and no catalog data is returned.
2. **Given** an invalid page number or page size, **When** products are listed, **Then** the answer is "invalid request"
   listing each invalid parameter.
3. **Given** any error answer, **When** it is inspected, **Then** it has a stable type identifier, a human-readable
   title, the status, and a trace identifier that also appears in the connector's logs.
4. **Given** an error type identifier, **When** it is opened, **Then** it leads to a page in the repository that explains
   the error and what a consumer should do.

---

### User Story 4 - The connector runs with the rest of the environment (Priority: P2)

A developer starts the whole environment with the existing single command; the connector starts once the shop is ready
and reports its own health and whether the shop is reachable. With the development override, the connector's port is
open on the local machine, so a service under development can call it.

**Why this priority**: Constitution Principle IX; and the next feature (search service) develops against it.

**Independent Test**: From a clean clone, run the one command; the connector reports healthy and its catalog reads work
from the local machine with the development override.

**Acceptance Scenarios**:

1. **Given** a clean clone, **When** the environment starts, **Then** the connector is running and reports itself and the
   shop as healthy.
2. **Given** the shop is stopped, **When** health is checked, **Then** the connector reports itself running and the shop
   unreachable.
3. **Given** the development override, **When** the environment starts, **Then** the connector is reachable from the
   local machine; **Given** the default configuration, **Then** nothing about the connector's behaviour changes.

### Edge Cases

- A product has no brand, no description, no characteristics or no photo: the fields are present and empty (empty text
  or empty list), never missing.
- A product is out of stock (quantity 0): it is still part of the catalog; only disabled products are excluded.
- A product belongs to several categories in the shop: the contract reports all of them as a list of category slugs.
- A category is disabled in the shop: it is not listed, and its slug is left out of products' category lists. A product
  on sale in a disabled category is still listed (with an empty category list if it has no other category).
- The catalog changes while a consumer is paging: a new product comes after all existing ones and causes nothing; a
  product removed or disabled before the current page shifts later products back by one, so one product can be missed
  in that read; a product re-enabled before the current page shifts them forward by one, so one product can be read
  twice. Both are corrected by the next full read (accepted for now, see Clarifications); consumers match products by
  SKU.
- A page past the last one is requested: the answer is an empty page with the current total, not an error.
- The shop answers slowly: a read waits at most a bounded time, then answers "shop unavailable".
- SKUs contain characters that are special in addresses: reading such a product by SKU works.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The connector MUST be the only component of the system, apart from the loader, that calls the shop; it
  MUST use the shared shop client library for that, and all shop-specific code MUST stay inside the library and the
  shop's catalog API extension. Nothing in the connector's contract may name a shop.
- **FR-002**: The connector MUST publish its contract as a version-controlled, machine-readable API description in the
  repository, and the running service MUST match it. All endpoints MUST sit under a version prefix (`/v1`).
- **FR-003**: The connector MUST offer exactly these operations: health; list all categories; list products page by
  page; read one product by SKU.
- **FR-004**: Every catalog operation MUST read the shop at the time of the request. The connector MUST NOT store,
  cache or keep any catalog data between requests, and MUST NOT answer from earlier data when the shop is unavailable.
- **FR-005**: The product listing MUST be paged by page number (starting at 1) and page size, using the paging the
  shop's catalog API already offers. The page size MUST be chosen by the consumer within limits (default 100, at most
  500). Each page MUST state the total number of products on sale, so a consumer knows when it has read them all. The
  order MUST be stable between reads of an unchanged catalog, and products added to the shop MUST come after existing
  ones.
- **FR-006**: The category listing MUST return all categories that are enabled in the shop in one response, each with
  its slug, name and parent slug (none for a top-level category).
- **FR-007**: A product MUST carry: SKU, name, brand, the slugs of all its enabled categories (a list), description, characteristics as an ordered list of
  name and value pairs in the shop's order, price as an exact decimal amount with currency (rubles), stock quantity,
  absolute link to its storefront page, and absolute photo links with the main photo first. Missing optional data MUST
  be represented as empty text or an empty list, never by leaving the field out.
- **FR-008**: Products and categories disabled in the shop MUST NOT be returned by any operation; reading a disabled
  product by SKU MUST answer "product not found". Out-of-stock products MUST be returned.
- **FR-009**: Health MUST report the connector's own status and whether the shop is reachable at that moment, and MUST
  answer even when the shop is not.
- **FR-010**: Every catalog operation MUST require the connector's API key, sent as a bearer token; health MUST NOT
  require it and MUST NOT reveal catalog data. The key MUST come from configuration and MUST NOT be committed; the
  connector MUST refuse to start when it, or the read-only shop key, is missing or blank. The
  connector MUST be reachable only from the environment's private network (and, with the development override, from
  the local machine); it MUST NOT be published to the internet. Rate limiting is not required.
- **FR-011**: Every error answer MUST use the standard Problem Details format (RFC 9457) with these stable types:
  invalid request (400, listing each invalid parameter), unauthorized (401), product not found (404, naming the SKU),
  shop unavailable (503, with a retry hint). Unexpected failures MUST answer 500 without internal details. Every error
  MUST carry a trace identifier that also appears in the connector's log entry for the request.
- **FR-012**: Each error type identifier MUST be a stable address of a page in the repository that describes the error
  and what a consumer should do. Identifiers MUST NOT change once published.
- **FR-013**: A shop that does not answer within a bounded time, or that the shop client reports as unavailable, MUST
  produce "shop unavailable"; a shop failure MUST never surface as a successful answer with partial data.
- **FR-014**: The shop's catalog API extension MUST provide what the contract needs and does not provide today:
  a page size for its existing paged product listing, a filter that leaves disabled products out of that listing and
  its total, exclusion of disabled categories, the storefront page
  link and all photo links of a product. Its existing behaviour used by the loader MUST keep working unchanged.
- **FR-015**: The shared shop client library MUST offer the catalog reads the connector needs through its shop-neutral
  contracts, with OpenCart as the implementation, following the library's existing rules (retries, input checks, one
  failure family).
- **FR-016**: The connector MUST run in a container started by the existing single command, after the shop is ready,
  with a container health check; the development override MUST expose its port; the default configuration MUST NOT
  depend on the override.
- **FR-017**: Tests MUST follow the constitution: logic that needs no shop (mapping, paging parameter checks, error mapping) in
  unit tests; behaviour that involves the shop (each operation, disabled products, a stopped shop, contract conformance)
  in integration tests against the real shop; no stand-ins for the shop; each scenario covered once. Tests MAY write
  to the test shop's database only to prepare data the catalog API cannot create (see Clarifications).
- **FR-018**: The repository MUST document the connector: what it is for, its operations, how to call it, its error
  pages, and how to support another shop.
- **FR-019**: The connector MUST NOT be able to change anything in the shop. It MUST use a read-only shop key, separate
  from the loader's key: the shop's catalog API MUST accept that key for reads and refuse every write made with it
  (403, nothing changed). The read-only key MUST come from configuration and MUST NOT be committed. A missing key is a
  configuration error: the shop MUST refuse to start when either of its keys is missing or blank, or when both are the
  same (which would give the read-only key write access).

### Key Entities

- **Product (contract)**: a shop-neutral description of a product on sale: SKU (stable key), name, brand, category slugs,
  description, ordered characteristics, price with currency, stock, storefront link, photo links.
- **Category (contract)**: slug (stable key), name, parent slug.
- **Products page**: a list of products plus the page number, the page size and the total number of products on sale.
- **Problem**: the standard error document: type, title, status, detail, trace identifier, and error-specific fields
  (for example the SKU).
- **Health**: the connector's status and the shop's reachability.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Paging through the seeded demo catalog returns 100% of the products on sale, each exactly once (checked
  in the quickstart walk-through); every field of a product matches what was written to the shop (checked
  automatically on products the tests create).
- **SC-002**: A price changed in the shop is returned by the single-product read on the very next request (0 stale
  answers).
- **SC-003**: A page of 100 products is returned in under 2 seconds on a developer machine, so a full read of 5,000
  products at the default page size (50 pages) completes in under 2 minutes (checked in the quickstart walk-through).
- **SC-004**: With the shop stopped, 100% of catalog reads answer "shop unavailable" within 15 seconds, and none return
  product data.
- **SC-005**: Every error answer produced by the tests is a valid Problem Details document whose type links to an
  existing page in the repository.
- **SC-006**: The connector's contract and the service never disagree: an automated check compares them on every pull
  request.
- **SC-007**: From a clean clone, the single start command brings up a healthy connector with no extra steps.

## Assumptions

- The consumers are services inside the same private network; one shared API key is enough, and per-consumer keys,
  user-level authorization and rate limiting are not needed.
- Tokens (for example JWT with the device authorization flow) may replace the shared key later; the key check is
  built on the platform's standard authentication so that change stays local to the connector's start-up code.
- Prices are in rubles only; the currency is still stated in each price so the contract does not change if that ever
  changes.
- Consumers that keep a copy of the catalog detect changes by comparing content themselves (decided in the design
  discussion); the connector gives them no versions or timestamps.
- Order and order-status operations will be added to the connector by a later feature in the same style.
- The loader stays a separate tool that writes to the shop through the library; the connector only reads.
- Push updates (shop webhooks forwarded as small "this SKU changed" events) are a possible later addition; the
  stateless design here keeps that possible.
- Stack and placement follow constitution Principle I: the connector is shop-side code and is written in .NET.
