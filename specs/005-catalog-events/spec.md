# Feature Specification: Catalog Change Events

**Feature Branch**: `005-catalog-events`

**Created**: 2026-12-20

**Status**: Draft

**Input**: User description: "Catalog change events in the shop connector (feature 005). Goal: downstream services
(first the catalog search service) learn about catalog changes without periodically re-reading the whole catalog through
the shop API, which would overload OpenCart and slow the shop. Scope: the connector side only. The connector exposes a
generic, shop-neutral, versioned endpoint (POST /events) through which a shop-side component reports that catalog
entities changed. Events carry identifiers only. The endpoint accepts a batch. The connector validates events and
publishes each to RabbitMQ as a shop-neutral catalog event; consumers re-read the entity through the existing catalog
API. Delivery is at-least-once. Out of scope: wiring the OpenCart extension, its outbox, reconciliation, pull delivery,
CMS-specific webhook adapters, the search service and any consumer, full-state events and replay." Later in the
discussion: the connector stores events (EF Core) in one PostgreSQL container shared by the project's services, one
database each.

## Scope

Services that keep a copy of the catalog (first, the future search index) would otherwise have to re-read the whole
catalog on a schedule. Each full read costs the shop dozens of API calls, and reading often enough to keep the copy fresh
would slow the shop for its customers. This feature lets the shop tell the system *what* changed, so a consumer re-reads
only that product or category.

The connector gets a second, inbound role: it accepts **change notifications** from the shop side through one generic,
shop-neutral operation, **stores** them, and passes each one on to a **message broker**, where any number of consumers
can subscribe. A notification says only "this product (or category) changed or was deleted"; it carries no product
data. Consumers read the current state through the connector's existing catalog reads, which stay the single source of
truth.

Storing first (an outbox) decouples the sender from the broker: once a batch is stored the sender is done, and the
connector delivers it to the broker as soon as the broker can take it. The stored events also let the connector drop
repeats of a batch a sender retried.

Any shop can send notifications: our OpenCart extension (next feature), or later an adapter that turns another shop's
native webhooks into notifications. The connector does not know or care which shop sent them (constitution Principle
II).

Research on OpenCart 4.1.0.4, recorded here because it shapes the design: OpenCart has **no outgoing webhooks**. It has
an internal event system (before and after triggers on model calls, for example after a product is edited or after an
order's history is added, which is where stock is decreased). A shop-side extension can hook these triggers and send
notifications. They miss changes that bypass the models (direct database writes, bulk importers) and changes driven by
time (a special price starting or ending), so a periodic, low-cost reconciliation is a planned later safety net.

**In scope**: the notification operation in the connector's contract; validation; storing notifications and
deduplicating them by event id; publishing stored notifications to the broker; cleaning up old ones; a published,
version-controlled description of the events consumers receive; scoped API keys; one shared database server for the
project's services (the connector's database first) and the broker in the one-command environment; health reporting for
both; tests and documentation.

**Out of scope** (do not build now): sending notifications from the OpenCart extension and its outbox (next feature);
reconciliation of missed changes; the connector pulling changes from a shop-side outbox; adapters for other shops'
native webhooks; the search service or any consumer; events that carry full product data, history beyond the retention
period, or replay; notifications about anything other than products and categories (orders, customers, settings);
moving the shop's own database (the shop keeps its own database server, see Assumptions); running more than one
connector instance.

## Clarifications

### Session 2026-12-20

- Q: Should the shop side push notifications to the connector, or should the connector pull them from an outbox kept by
  the shop extension? → A: Push. The connector offers one generic operation; the sender keeps its own outbox and
  retries. Pull from a shop outbox may be added later behind the same event stream.
- Q: Should events carry the full product, or only identifiers? → A: Identifiers only. Consumers re-read the entity
  through the connector, so the catalog contract stays the only description of a product and duplicate or out-of-order
  events are harmless.
- Q: Which broker? → A: RabbitMQ. With identifier-only events there is nothing worth replaying, so a log-based broker
  (Kafka was considered) would add weight without benefit; a consumer that needs a full copy does a full catalog read.
- Q: Are events kept for consumers that have not subscribed yet? → A: No. A consumer creates its own subscription; on
  its first run it reads the full catalog through the connector, then keeps its copy fresh from events. Events only
  bring an existing copy up to date; they never replace the initial full read.
- Q: A separate sender key, or scopes on keys? → A: Scopes. The connector accepts a configured set of keys, each granted
  one or more scopes: `catalog:read` and `events:write`. One key may hold both. Each client gets only the scopes it
  needs: consumers such as the search service get `catalog:read` only, so a leak of their key cannot inject events.
- Q: When a category is deleted or its slug changes, who reports the affected products? → A: Nobody; the sender reports
  only the category. The event contract tells consumers that a category event means: re-read the categories and every
  product they hold in that category.
- Q: Does the connector store notifications? → A: Yes, as an outbox. A batch is confirmed once it is stored; a
  background publisher passes stored notifications to the broker and retries until the broker confirms. A broker outage
  no longer bounces senders; only a storage outage does.
- Q: Should the connector drop repeated notifications? → A: Yes, by event id: a notification whose event id is already
  stored is accepted but not stored or published again. Consumers must still tolerate duplicates, because a publish can
  be repeated after a crash.
- Q: How long are notifications kept? → A: Published notifications are deleted 7 days after they were published;
  unpublished ones are never deleted. Repeats are therefore dropped for at least 7 days.
- Q: Where do they live? → A: In a database of the connector's own on one database server shared by all of the
  project's services (one database and one user per service), to keep the environment light.

## User Scenarios & Testing *(mandatory)*

The users of this feature are developers of the shop-side sender (the next feature, then adapters for other shops) and
of the services that consume catalog changes (first, the search service), plus the developer running the environment.

### User Story 1 - A shop-side sender reports changes and consumers receive them (Priority: P1)

A shop-side component sends the connector a batch of notifications: product `ABC-1` changed, category `shoes` was
deleted. The connector confirms the batch. A consumer subscribed to catalog events receives one event per notification,
with the same identifiers, and re-reads `ABC-1` through the connector's catalog reads.

**Why this priority**: This is the whole point of the feature: without it, keeping a catalog copy fresh means re-reading
the whole catalog.

**Independent Test**: Start the environment, subscribe a test consumer to catalog events, send a batch with each kind of
notification, and check that the consumer receives exactly the events sent, each with its fields unchanged.

**Acceptance Scenarios**:

1. **Given** a subscribed consumer, **When** a sender posts a valid batch of notifications, **Then** the connector
   confirms the batch and the consumer receives one event per notification carrying the event id, entity type, entity
   identifier, change kind and time of change that were sent.
2. **Given** a confirmed batch, **When** the broker is restarted after the events were published, **Then** the events
   not yet taken by a subscribed consumer are still delivered to it afterwards.
3. **Given** a confirmed batch, **When** the sender posts the same batch again (for example after a lost
   confirmation), **Then** the connector confirms it, reports the notifications as repeats, and the consumer receives
   each event only once.
4. **Given** any notification, **When** it is accepted, **Then** the connector does not call the shop.

---

### User Story 2 - No notification is lost when the broker or the storage is down (Priority: P1)

The broker is stopped. A sender posts a batch; the connector stores and confirms it. When the broker is back, the
connector publishes the stored events by itself and the consumer receives them. If the connector's storage is down
instead, the sender gets a "try again later" answer, keeps the batch and retries.

**Why this priority**: A lost notification leaves the consumer's copy wrong until the next full read, and nobody
notices.

**Independent Test**: Stop the broker, post a batch and check it is confirmed; start the broker and check the consumer
receives the events without anyone posting again. Make the storage unreachable, post a batch and check the answer is a
retryable "event store unavailable" error.

**Acceptance Scenarios**:

1. **Given** the broker is unreachable, **When** a batch is posted, **Then** it is stored and confirmed.
2. **Given** stored events that are not yet published, **When** the broker becomes reachable, **Then** the connector
   publishes them without a restart and without the sender posting again.
3. **Given** the connector is restarted while events are waiting to be published, **When** it starts again, **Then** it
   publishes them.
4. **Given** the storage is unreachable, **When** a batch is posted, **Then** the answer is "event store unavailable"
   with a hint when to retry, and the batch is not confirmed.
5. **Given** the storage or the broker is unreachable, **When** the catalog is read, **Then** catalog reads keep working
   as before.

---

### User Story 3 - Invalid notifications and unauthorized senders are rejected (Priority: P2)

A sender with a bug posts a batch with an unknown entity type or a missing identifier; the connector rejects the whole
batch and lists every invalid notification, and nothing is stored. A key without the `events:write` scope, or no key,
cannot post notifications; a key without `catalog:read` cannot read the catalog; a key with both can do both.

**Why this priority**: Consumers must be able to trust every event they receive, and a leaked key of a read-only
consumer must not let anyone flood consumers with fake events.

**Independent Test**: Post a batch mixing valid and invalid notifications and check that it is rejected with each
invalid one listed and that nothing is stored or delivered; call both operations with no key and with keys holding each
scope and both scopes, and check each is allowed or refused as its scopes say.

**Acceptance Scenarios**:

1. **Given** a batch where some notifications are invalid, **When** it is posted, **Then** the answer is "invalid
   request" naming the position and field of each problem, and nothing from that batch is stored or published.
2. **Given** an empty batch, a batch larger than the limit, or a batch that uses the same event id twice, **When** it is
   posted, **Then** it is rejected as an invalid request.
3. **Given** a request without a key or with an unknown key, **When** it calls any operation except health, **Then** it
   is rejected as unauthorized and nothing is stored or returned.
4. **Given** a valid key with only `catalog:read`, **When** it posts notifications, **Then** it is rejected as forbidden
   and nothing is stored; **Given** a valid key with only `events:write`, **When** it reads the catalog, **Then** it is
   rejected as forbidden.
5. **Given** a key with both scopes, **When** it reads the catalog and posts notifications, **Then** both succeed.

---

### User Story 4 - The database server and the broker run with the rest of the environment (Priority: P2)

A developer starts the whole environment with the existing single command; the shared database server (with the
connector's database) and the broker start with it, and the connector's health shows whether its storage and the broker
are reachable. With the development override, their ports (and the broker's management page) are open on the local
machine, so a service under development can use them.

**Why this priority**: Constitution Principle IX; the search service will be developed against these events and will
get its own database on the same server.

**Independent Test**: From a clean clone, run the one command; the connector reports itself, the shop, its storage and
the broker as healthy, and a consumer on the local machine (with the override) can subscribe and receive an event.

**Acceptance Scenarios**:

1. **Given** a clean clone, **When** the environment starts, **Then** the database server and the broker run, the
   connector's database exists with its own user, and the connector's health reports both reachable.
2. **Given** the broker or the storage is stopped, **When** health is checked, **Then** the connector reports itself
   running and that dependency unreachable, and its container is not marked unhealthy for that alone.
3. **Given** the default configuration, **When** the environment starts, **Then** the database server and the broker are
   reachable only inside the environment's private network.
4. **Given** a later service needs a database, **When** it is added to the environment's configuration, **Then** it gets
   its own database and user on the same server without wiping existing data.

### Edge Cases

- A product is created: the sender reports it as "changed"; there is no separate "created" kind, because a consumer
  does the same thing either way (re-read it).
- A product is disabled in the shop, or a "changed" event arrives for a product that was deleted meanwhile: the
  consumer's re-read answers "product not found", which the consumer treats as removal. The connector does not check
  that the entity exists.
- A product's SKU is changed in the shop: the sender reports the old SKU as deleted and the new SKU as changed.
- A category is deleted or its slug changes (reported as the old slug deleted and the new slug changed): the sender
  reports only the category, not the products in it. A consumer re-reads the categories and every product it holds in
  that category, so their category lists are corrected without one event per product.
- Two events for the same product arrive out of order (for example "deleted" before an older "changed"): harmless,
  because the consumer re-reads the current state rather than applying the event's meaning blindly. Events carry the
  time of change, so a consumer may also drop events older than what it already has.
- An event id that is already stored arrives again, with the same or different content: the first one wins; the repeat
  is confirmed and counted as a repeat, and nothing new is stored or published.
- The same event id arrives again more than 7 days after it was published: it is no longer known and is stored and
  published again; consumers tolerate the duplicate.
- Two requests with the same event id arrive at the same time: exactly one of them stores it.
- The connector stops after publishing an event but before recording that: the event is published again after the
  restart (at-least-once).
- The broker is down for a long time: notifications keep being stored and confirmed, and are all published, oldest
  first, once it is back.
- No consumer is subscribed: published events are not kept by the broker for future consumers; a new consumer starts
  with a full catalog read.
- A notification's time of change is far in the past or in the future (a sender clock problem): it is accepted as
  sent; the time is informational and the connector does not judge it.
- A batch contains the same entity several times under different event ids: every notification is stored and
  published; the connector does not merge them.
- Identifiers contain characters that are special in addresses (as SKUs may): they are passed on unchanged.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The connector MUST offer one operation, under the existing version prefix, through which a sender reports
  a batch of catalog change notifications. The operation and the events MUST be shop-neutral: nothing in them may name
  a shop, and the same operation MUST serve any shop.
- **FR-002**: A notification MUST carry: an event id chosen by the sender (non-empty text, at most 100 characters), the
  entity type (`product` or `category`), the entity identifier as used by the connector's catalog reads (the product
  SKU or the category slug, non-empty, at most 255 characters), the change kind (`changed` or `deleted`), and the time
  of the change in the shop (a timestamp with a time zone offset). No other fields are accepted.
- **FR-003**: A batch MUST contain between 1 and 100 notifications with distinct event ids. The connector MUST validate
  the whole batch before storing anything; if any notification is invalid, the batch MUST be rejected as "invalid
  request" listing the position and field of each problem, and nothing from it may be stored.
- **FR-004**: For a valid batch, the connector MUST store every notification whose event id is not already stored,
  together with the time the connector received it, in one all-or-nothing step, and MUST confirm the batch only after
  that step succeeded. The confirmation MUST state how many notifications were stored and how many were repeats.
  Concurrent requests with the same event id MUST store it once.
- **FR-005**: If the storage is unreachable or does not answer in a bounded time, the connector MUST answer "event store
  unavailable" (503, with a retry hint) and MUST NOT confirm the batch. Accepting a batch MUST NOT depend on the broker.
- **FR-006**: The connector MUST publish every stored, unpublished notification to the broker as one event carrying the
  same event id, entity type, entity identifier, change kind and time of change, plus the time the connector received
  it. A notification MUST count as published only after the broker confirmed it; until then the connector MUST keep
  retrying, including after a restart. Notifications SHOULD be published in the order they were received. Events MUST be
  published so that they survive a broker restart once they are waiting for a subscribed consumer.
- **FR-007**: The connector MUST delete published notifications 7 days after they were published, and MUST NOT delete
  unpublished ones.
- **FR-008**: The connector MUST NOT merge notifications, check that the entities exist, or call the shop when accepting
  or publishing them.
- **FR-009**: Consumers MUST be able to subscribe to catalog events independently of each other, each receiving every
  event published after it subscribed, without the connector knowing about them. Consumers MUST be able to subscribe to
  product events, category events or both.
- **FR-010**: The events consumers receive MUST be described in a version-controlled, machine-readable contract in the
  repository, next to the connector's existing contract, and the published events MUST match it. The contract MUST
  state that delivery is at-least-once, that order is not guaranteed, that an event is a hint to re-read the entity,
  and that a category event also means re-reading every product the consumer holds in that category (senders do not
  report those products).
- **FR-011**: The connector MUST accept a configured set of API keys, sent as bearer tokens, each granted one or more
  scopes: `catalog:read` (every catalog read) and `events:write` (posting notifications). Every operation except health
  MUST require a key holding its scope. A missing or unknown key MUST be answered "unauthorized" (401); a valid key
  without the needed scope MUST be answered "forbidden" (403). Keys MUST come from configuration and MUST NOT be
  committed; the connector MUST refuse to start when no key is configured, a key is blank, two entries share a key, or a
  key names an unknown scope or none. The catalog reads' behaviour for a key holding `catalog:read` MUST NOT change.
- **FR-012**: Errors from the new operation MUST use the connector's existing error format and conventions (stable
  types documented in the repository, trace identifier in the answer and the log). The new error types "event store
  unavailable" (503) and "forbidden" (403) MUST each get their own page.
- **FR-013**: An outage of the storage or the broker MUST NOT affect the catalog reads or the connector's start-up: the
  connector MUST start and serve catalog reads while either is unreachable, and MUST recover by itself when it comes
  back, including preparing its storage if that had not been possible at start-up.
- **FR-014**: Health MUST also report whether the storage and the broker are reachable. Neither being unreachable MUST
  by itself mark the connector unhealthy.
- **FR-015**: The environment MUST run one database server shared by the project's services, each service with its own
  database and its own user that can reach only that database; the shop keeps its own database server. Adding a
  service's database MUST NOT require wiping existing data. The connector's database is the first.
- **FR-016**: The database server and the broker MUST run in containers started by the existing single command, with
  health checks and credentials from configuration (none committed); the development override MUST expose their ports
  (and the broker's management page) on the local machine; the default configuration MUST NOT depend on the override
  and MUST keep both reachable only inside the environment's private network.
- **FR-017**: Tests MUST follow the constitution: validation, error mapping and the event format in unit tests;
  storing, deduplication, publishing, outages, clean-up and key scopes in integration tests against a real database
  server and a real broker; no stand-ins for either; each scenario covered once.
- **FR-018**: The repository MUST document catalog events: what they are for, how a sender posts notifications (for the
  next feature and for other shops), how a consumer subscribes and what it should do with an event, the delivery and
  deduplication guarantees, the shared database server and how a service gets its database, and the new error pages.

### Key Entities

- **Change notification**: what a sender posts: event id, entity type, entity identifier, change kind, time of change.
- **Notification batch**: 1 to 100 notifications with distinct event ids, accepted or rejected as a whole.
- **Stored notification (outbox entry)**: a notification plus the time it was received and, once the broker confirmed
  it, the time it was published. Unique by event id. Pending until published; deleted 7 days after publishing.
- **Catalog event**: what consumers receive: the notification's fields plus the time the connector received it.
- **API key**: a secret, a name identifying the client, and the scopes it grants (`catalog:read`, `events:write`, or
  both).
- **Health**: extended with the storage's and the broker's reachability.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Every notification in a confirmed batch reaches a subscribed consumer at least once (100% in the tests,
  including across broker outages, broker restarts and connector restarts), with all its fields unchanged.
- **SC-002**: A batch repeated within 7 days of publishing produces 0 additional events.
- **SC-003**: A batch of 100 notifications is confirmed in under 1 second on a developer machine, and with the broker
  up a consumer receives its events within 2 seconds of the confirmation.
- **SC-004**: With the storage unreachable, 100% of posted batches are refused with a retryable error within 10 seconds,
  and none is confirmed; with the broker unreachable, 100% are confirmed.
- **SC-005**: After the broker comes back, all events stored during the outage are published within 30 seconds, with no
  action by anyone.
- **SC-006**: Accepting and publishing notifications causes 0 calls to the shop.
- **SC-007**: Invalid batches store 0 notifications, and every invalid notification is named in the answer.
- **SC-008**: The event contract and the published events never disagree: an automated check compares them on every
  pull request.
- **SC-009**: From a clean clone, the single start command brings up the database server, the broker and a connector
  that reports both healthy, with no extra steps.

## Assumptions

- Senders are inside the same private network as the connector (the shop container now). Scoped static keys are
  enough; signing of requests, per-key rate limiting and key rotation tooling are not needed while the connector stays
  private. The default environment gives consumers a `catalog:read` key and the shop-side sender its own key with
  `events:write`. A native webhook adapter for a shop on the internet would add its own verification in a later feature.
- The sender still keeps an outbox and retries until a batch is confirmed (next feature), because the connector itself
  can be down or its storage unreachable.
- Consumers own their subscriptions (they create their own queues); the connector only publishes. Events published while
  no consumer is subscribed are not kept, so a new consumer begins with a full catalog read.
- Identifiers are the ones the connector's catalog reads already use (SKU for products, slug for categories), so a
  consumer can re-read an entity with no translation. The shop-side sender is responsible for translating its internal
  ids.
- Notifications are a freshness optimisation, not a guarantee: changes the shop side cannot see (direct database writes,
  prices that start or end by date) are covered by a later reconciliation feature, and consumers may still do an
  occasional full read.
- The shop keeps its own database server: OpenCart supports only MySQL-compatible databases, and the shop's data is not
  part of the services' storage (Principle II). The shared server is for the project's own services.
- One connector instance runs at a time. Several instances would still be safe (deduplication holds, and repeated
  publishing is allowed), but sharing the publishing work between them is not designed here.
- The existing catalog reads, their contract and their behaviour do not change; the connector is no longer stateless,
  but its catalog reads still keep no catalog data.
- Stack and placement follow constitution Principle I: event intake is shop-side code in the connector, written in .NET.
  Per Principle X it is a new use case with an inbound HTTP adapter, a background worker, and outbound storage and
  publisher adapters behind ports the application layer declares.
