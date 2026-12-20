# Internet Shop Manager AI Assistant Constitution

## Core Principles

### I. .NET for the Shop Side, Python for AI

Shop integration and backend services (shop connectors, the shared shop client, loaders and
other non-AI services) MUST be written in .NET. All AI components MUST be written in Python: the
assistant and its LLM orchestration, retrieval, embedding generation, and AI evaluations.

The two sides MUST communicate only through a defined, version-controlled service contract (for
example an OpenAPI or gRPC schema). Neither side MAY depend on the other's internal code or data
stores, so either side can be replaced without changing the other. Code that is neither
shop-side nor AI MUST be placed on one side, and the plan MUST state which side and why.

Rationale: .NET is the author's strongest stack, and keeping the shop side in it shows that an
existing enterprise system in any language can be integrated with AI behind a clean boundary.
Python has the stronger ecosystem for LLM work, retrieval, and evaluations.

### II. Integrate, Never Replace

The assistant MUST integrate with an existing shop strictly through that shop's official API.
Direct access to the shop's database is forbidden, including for loading test data. The project
MUST NOT build its own shop.

One exception: automated tests MAY write to the test shop's database, and only to prepare data
that the shop's API, as used by the project, cannot create (for example disabling an item that a
read-only component must not be able to disable). Such writes MUST live in the shared test
helpers, MUST touch only data the test itself created, and MUST NOT be used to assert results,
which are always checked through the API. Demo data MUST still be loaded only through the API,
and product code MUST never access the shop's database.

The assistant is not specific to any shop. Every operation on a shop MUST go through a shop
connector that implements a shop-neutral contract. Shop-specific code MAY live only in the shared
shop client library and in the shop-side API the project adds to a shop (for example a shop
extension). Only the connector service and the test-data loader MAY call the shop's API, and both
MUST do so through that library. Integrating a new shop MUST require only a new client in the
library (and the shop-side API it needs), with no changes to the connector service, the
assistant, or other consumers of the contract. This applies even when the current shop alone
would not justify the abstraction.

Rationale: real businesses already have a shop and will not replace it; API-only integration
keeps the assistant portable and the shop safe, and a connector boundary keeps the assistant
extensible to other shops. The test exception exists so that no write path is added to production
only to make a scenario testable: such a path would widen what a compromised component could do.

### III. Grounded and Safe Assistant (NON-NEGOTIABLE)

The assistant MUST:
- offer only products that exist in the shop's catalog and state only facts supported by
  catalog data;
- never create an order without explicit customer confirmation of a shown summary;
- never request, accept, store, or repeat payment credentials; payment happens only through a
  payment link or QR code on the payment provider's side;
- hand the conversation to a human when it is not confident or when the customer asks for one.

These rules MUST NOT be weakened by any feature, prompt change, or deadline.

Rationale: wrong products, unwanted orders, and payment data exposure cause direct customer and
business harm.

### IV. Human in the Loop

Shop managers MUST be able to view all conversations and join any of them at any time. The
assistant supports managers and MUST NOT be designed or described as replacing them.

Rationale: the goal is to free managers from routine work, so they can focus on cases that need
a person.

### V. Test-First with AI Evaluations

Automated tests are mandatory. AI behaviour MUST be covered by evaluation tests that account for
LLM non-determinism, such as repeated runs and assertions on invariants instead of exact text.
Each safety rule in Principle III MUST have at least one automated test. Tests SHOULD be written
before the implementation they cover.

Tests MUST be designed to be useful and cheap to maintain:
- Every test MUST protect behaviour that matters. A test written only to have a test, one that
  repeats another test, or one that exercises a library instead of this project's code MUST NOT
  be written. Before writing a test, decide which kind proves the most.
- Logic that needs no shop (validation, parsing, formatting, error mapping) MUST be tested with
  unit tests: fast, precise, and without containers.
- Behaviour that involves the shop (the shop's API contract, storefront output, what the loader
  does to a shop) MUST be tested with integration tests against the real shop and its database,
  started with Testcontainers, because they prove more than a unit test can.
- Tests MUST NOT use mocks, fakes, or stubs that stand in for the shop. A scenario that cannot
  be reproduced against the real shop MUST either be made reproducible or be left untested on
  purpose, never covered by a stand-in.
- A scenario MUST be covered once, at the level that proves more; it MUST NOT be repeated across
  unit and integration tests.
- Operations that several tests share MUST live in a base class: `UnitTest` for unit tests and
  `ShopTest` for integration tests, each in its test project's `Support` folder. A helper that
  more than one test could use MUST be placed there, not copied into a test class.
- Contract details (URL paths, request bodies, response field names, file formats) MUST appear
  only in those helpers, never in test classes, so that a contract change touches the helper and
  not every test.

`tests/README.md` shows where a test belongs and how to write one.

Rationale: manual testing cannot cover all scenarios, and model output varies between runs. Tests
earn their place by catching real regressions at the lowest cost: a stand-in for the shop only
proves that the stand-in matches the code, and shared helpers keep tests short and contract
changes cheap.

### VI. Language Policy

All specifications, documentation, code, comments, and developer discussion MUST be in English.
All customer-facing conversations MUST be in Russian only; other languages are not supported.

Rationale: English is the working language of the development team; the shop and its customers
are Russian-speaking.

### VII. Incremental Simplicity

Work MUST be delivered in small, independently testable slices, starting with the core
capability. Features not required by the current slice MUST NOT be built (YAGNI), and added
complexity MUST be justified in the plan.

Rationale: a pet project with a public build-in-the-open series progresses best in small,
demonstrable steps.

### VIII. Infrastructure as Code

All servers and the software running on them MUST be provisioned and configured through
version-controlled infrastructure-as-code. Manual changes on servers are forbidden except for
emergency fixes, which MUST be captured in code afterwards. Environments MUST be reproducible
from the repository, and secrets MUST NOT be committed. The choice of IaC tooling is made in the
implementation plan.

Rationale: publicly hosted environments must be rebuildable, reviewable, and free of undocumented
manual state; this also supports the shop's reset and re-seed requirement.

### IX. Containerized Environments with Development Overrides

Everything MUST run in containers: the application services, the shop, the database and any other
external service. The whole environment MUST start with a single documented command. A separate
development override configuration MUST expose the ports of all external services (for example
the shop and its database) on the local machine, so that the services under development can run
outside containers against them. Development overrides MUST NOT be required for, or change the
behaviour of, the default configuration.

Rationale: containers make the project easy for blog readers to start and keep environments
reproducible, while port exposure keeps day-to-day development fast.

### X. Layered Services

Every .NET service (a long-running API or worker) MUST be built in layers whose dependencies point
inward. The application layer holds the use cases, one class each, and MUST NOT depend on a
transport such as ASP.NET Core, on inbound adapters, or on shop-specific code. Inbound adapters
(HTTP endpoints, workers, event consumers) MUST only parse input, call a use case and map its
result. Outbound adapters (databases, event publishers) implement interfaces the application
layer declares. The shop client library is the one outbound adapter used through its own
shop-neutral interfaces and types, which already keep shops apart (Principle II), so use cases
MAY depend on them directly. The host only composes the layers. A domain layer is added when a service has rules of
its own, and tactical domain-driven design (aggregates, domain events) only where a service owns
state with invariants, justified in the plan. These rules MUST be enforced by automated
architecture tests. `docs/architecture.md` describes the layers and how to apply them.
Command-line tools such as the loader are exempt.

Rationale: a second way into a service (a worker or an event consumer next to the HTTP API) must
reuse its logic instead of copying it from endpoints, and a shared shape makes each new service
quick to read for anyone who knows one.

## Technology and Integration Constraints

- Backend stack is governed by Principle I; shop integration by Principle II.
- Test data MUST be loaded into the test shop through its API by a separate, repeatable script
  from a one-time snapshot of a public catalog, and MUST NOT be used for resale or competition.
- Out of scope until a new specification adds them: voice messages, returns and refunds,
  manager analytics, telephony.

## Development Workflow

- Every feature starts from a specification in English under `specs/`, followed by a plan and
  tasks.
- Plans MUST include a Constitution Check against the principles above, and any violation MUST be
  explicitly justified.
- Every feature MUST be merged to the main branch through a pull request. The pull request MUST
  have a short description of what the feature is about and link to its spec.
- A GitHub Actions workflow MUST run the automated test suite, including AI evaluation tests, on
  every pull request. The pull request MUST NOT be merged until that check passes, and the main
  branch MUST be protected to enforce this.
- The workflow and the branch protection settings are part of the repository's delivery process
  and MUST be kept in version control where GitHub allows it.

## Governance

This constitution supersedes other practices. Amendments MUST be documented in this file with an
updated version and date, and MUST state any migration needed for existing specs and plans.
Versioning follows semantic versioning: MAJOR for removed or redefined principles, MINOR for
added principles or materially expanded guidance, PATCH for clarifications and wording. Plans and
reviews MUST verify compliance with the principles, with Principle III checked on every change
that touches assistant behaviour.

**Amendment 2.1.0 (2026-12-19)**: Principle II allows tests to write to the test shop's database to
prepare data the API cannot create. Migration: spec 004 drops its "justified exception" for test
database writes (they now comply); no other spec or plan is affected.

**Amendment 2.2.0 (2026-12-19)**: Principle II names where shop-specific code lives (the shared
shop client library and the shop-side API) and who may call the shop (the connector service and
the test-data loader, both through the library); a new shop means a new library client, not a new
connector service. Migration: none; this records the structure features 002 to 004 already use.

**Amendment 2.3.0 (2026-12-20)**: Principle X adds layered services: use cases in an application
layer, adapters around it, rules enforced by architecture tests. Migration: feature 004 moves the
connector into these layers with no change to its contract or behaviour; specs 001 to 003 are not
services and are not affected.

**Version**: 2.3.0 | **Ratified**: 2026-11-02 | **Last Amended**: 2026-12-20
