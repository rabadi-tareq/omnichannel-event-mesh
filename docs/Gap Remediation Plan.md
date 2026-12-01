# Gap Remediation Plan — DSG Omnichannel Engine

**Goal:** Make the code a cohesive, working event-driven BOPIS demo and bring the README in line with what the code actually does.

**Source:** Code vs. README gap audit (2026-11-30). Gap IDs (`A#` = code, `B#` = README) refer to [Appendix — Gap Reference](#appendix--gap-reference).

**Baseline at audit time:** the solution builds. The integration suite runs 11 tests: 4 pass and 7 fail.

---

## How to Use This Plan

- Do **one step at a time**. Each step is small enough to review on its own.
- Each step ends with a **Done when** check. Don't start the next step until it passes.
- Verification standard:
  - .NET changes: `run_build`, then the relevant integration tests (`dotnet test tests\DsgOmnichannel.IntegrationTests`). Docker must be running.
  - Angular changes: `npx ng build --configuration=development` from `src\DsgOmnichannel.Web\`.
- Steps marked **(Decision)** need your choice before implementation. Steps marked **(Optional)** add demo value but are not required for a cohesive POC.
- Keep to POC scope. Don't add production-only hardening unless a step asks for it.

---

## Decisions Needed Up Front

| # | Decision | Options | Recommendation | Affects |
|---|---|---|---|---|
| D1 | Who pushes journey events to the UI? | **(a)** Only the API's `OrderStatusNotificationConsumer`, driven by domain events. **(b)** Keep the Worker as a SignalR client of the hub, but harden it. | **(a)**: one notification path, and the Worker doesn't know about the UI. | Steps 2.2, 7.1 |
| D2 | What happens to the Dashboard page (`/`)? | **(a)** Turn it into a per-order status board fed by a real `ReceiveOrderUpdate` message. **(b)** Remove it and make Order Journey the home page. | **(a)** if you want a "customer view" next to the "system view"; otherwise **(b)**. | Step 7.3 |
| D3 | Security (JWT and context propagation) | **(a)** Minimal implementation: dev token endpoint, `[Authorize]` on orders, user identity carried in MassTransit headers. **(b)** Remove the claims from the README. | **(a)** if security is part of the demo story; otherwise **(b)**. | Step 8.4 |
| D4 | Pickup-window expiry (auto-cancel unclaimed orders) | **(a)** Implement with a saga timeout. Needs a message scheduler. **(b)** Leave it out. | **(a)**: a strong BOPIS story, but optional. | Step 4.3 |

**Decisions made (2026-11-30):** D1 = (a), D2 = (a), D3 = (a), D4 = (a).

- **D1 note:** an optional broker-routed Worker progress message (kept out of `Contracts\Events`) may be added later if the journey log feels too thin.
- **Smaller choices, defaults assumed unless changed:**
  - E1 (Step 3.2): skip.
  - E2 (Step 4.3): RabbitMQ delayed-exchange plugin.
  - E3 (Step 7.3): UI shows `ReadyForPickup`, database keeps `Allocated`.
  - E4 (Step 8.1): drop `AuditLog`.
  - E5 (Step 8.5): skip.

---

## Phase 0 — Restore a Trustworthy Test Baseline

> Do this first so the tests can verify every later change.

### Step 0.1 — Fix consumer resolution in test harnesses
- **Closes:** A1 (7 failing tests)
- **Change:**
  - Add a shared test helper, e.g. `Infrastructure\WorkerHarnessBuilder.cs`. It registers what the Worker consumers need:
	- an `IConfiguration` with `SignalR:HubUrl`
	- `WorkerSignalRService` (it is never started, so `NotifyAsync` does nothing)
  - Switch all Worker-consumer tests to use the helper.
  - Production code doesn't change.
- **Done when:** all 11 tests run, and every test that previously failed with `Status == "Submitted"` gets past that point.

### Step 0.2 — Use the production retry policy in tests
- **Closes:** A1 (policy drift)
- **Change:**
  - Make `MessagingExtensions.UseConsumerRetryPolicy` reachable from tests, via `InternalsVisibleTo` or by making it `public`.
  - Replace the inline policy copies in `PoisonMessageTests` and `TransientRetryTests` with that call.
- **Done when:** no test defines its own `UseMessageRetry`, and the tests stay green.

### Step 0.3 — Make misleading tests honest
- **Closes:** A1 (false positives and misnamed tests)
- **Change:**
  - `SagaLeakTests...WhenOrderPickedUp`: assert that `StoreInventoryAllocatedEvent` was published **and** that `Order.Status == "Allocated"` before sending the pickup.
  - `PoisonMessageTests...RoutedToDlqWithoutRetry`: assert the fault's exception type, so it can't pass because of a DI failure.
  - `DualWriteTests.OrderPlacedConsumer_FollowUpPublish_IsOutboxStaged`: configure `AddEntityFrameworkOutbox` and `UseEntityFrameworkOutbox`, then assert an `InboxState` row exists for the message. If that can't be asserted reliably, rename the test to match what it actually checks.
  - Remove stale comments: "This test will FAIL in its current state" and "no migrations in this project".
- **Done when:** each test fails if you temporarily break the behavior it names (spot-check one or two by hand).

### Step 0.4 — Test against real migrations
- **Closes:** A1 (`EnsureCreated` drift), A11 (partial)
- **Change:** in `ApiFactory` and `IdempotencyTests`, replace `EnsureCreatedAsync()` with `Database.MigrateAsync()`.
- **Done when:** all tests are green against the migrated schema.

**✅ Phase 0 checkpoint:** 11 of 11 tests green.

---

## Phase 1 — Data Model and Bootstrap

### Step 1.1 — Apply migrations and seed demo inventory at API startup
- **Closes:** A11
- **Change:**
  - Add a `UseApiDatabaseBootstrap()` extension (keeps `Program.cs` clean). In Development, it runs `Database.MigrateAsync()` and seeds a few `STORE-001` inventory rows if the table is empty.
  - Only the API migrates. The Worker never does.
- **Done when:** with a fresh `dsg-sqldata` volume, `docker-compose up -d` plus running the API gives a ready schema and seeded inventory.

### Step 1.2 — Add missing indexes
- **Closes:** A9 (duplicate inventory rows), A8 (history lookups), SRS Gap #3 (remainder)
- **Change:**
  - Unique index on `StoreInventory (StoreId, ProductId)`.
  - Non-unique index on `OrderStatusHistory.OrderId`.
  - New migration.
- **Done when:** the migration applies, and inserting a duplicate store/product fails with a unique-constraint error.

### Step 1.3 — Replace status magic strings
- **Closes:** A12 (low)
- **Change:** add `DsgOmnichannel.Domain\Entities\OrderStatus.cs` with constants (`Submitted`, `Allocated`, `AllocationFailed`, `PickedUp`, `Cancelled`) and use them in the API, Worker and tests. The stored values stay the same.
- **Done when:** a search for `"Allocated"` and similar literals only finds `OrderStatus.cs`, and the tests stay green.

---

## Phase 2 — Self-Contained Event Contracts

### Step 2.1 — Enrich incomplete events
- **Closes:** A7 (DB lookups in the notification consumer)
- **Change:**
  - Add `Quantity` to `AllocationFailedEvent`.
  - Add `ProductId` and `Quantity` to `OrderPickedUpEvent`.
  - Update the publishers (Worker consumer, `OrdersController.ConfirmPickup`).
  - Remove the `dbContext` dependency from `OrderStatusNotificationConsumer`.
  - Purge the local RabbitMQ queues, because messages already in flight use the old shape.
- **Done when:** `OrderStatusNotificationConsumer` has no `ApplicationDbContext` dependency, and the build and tests are green.

### Step 2.2 — Add a cancellation-completed fact
- **Closes:** A3 (cancel path), A6 (prerequisite for D1-a), A8 (history)
- **Change:**
  - Add `OrderCancellationCompletedEvent(OrderId, StoreId, ProductId, Quantity, RestoredStockLevel, CompletedAtUtc)`.
  - `OrderCancelledEventConsumer` publishes it after restoring stock (the consumer outbox stages it).
  - Optionally add `RemainingQuantity` to `StoreInventoryAllocatedEvent` so the UI can show stock levels without querying.
- **Done when:** a new integration test cancels an allocated order and sees `OrderCancellationCompletedEvent` published with the restored stock level.

---

## Phase 3 — Order Lifecycle Correctness

### Step 3.1 — Add state guards in Worker consumers
- **Closes:** A4
- **Change:** each consumer checks the current `Order.Status` before acting. On an invalid transition it logs and returns without changing anything, and never throws.
  - `OrderPlacedEventConsumer`: only acts on `Submitted`.
  - `OrderCancelledEventConsumer`: only acts on `Allocated`, so stock is restored at most once.
  - `OrderPickedUpConsumer`: only acts on `Allocated`.
- **Done when:** new tests confirm that:
  - **Double cancel:** two `OrderCancelledEvent`s with different `MessageId`s restore stock once.
  - **Pickup then cancel:** the order ends as `PickedUp` and stock isn't restored.

### Step 3.2 — (Optional) Reject conflicting requests at the API
- **Closes:** A4 (UX side)
- **Change:**
  - Add a `RowVersion` to `Order`.
  - `ConfirmPickup` and `CancelOrder` set an intermediate status (`PickupRequested` / `CancellationRequested`) in the same `SaveChangesAsync` as the outbox message.
  - A concurrent second request gets `409`.
  - Update Step 3.1's guards to accept the intermediate statuses.
- **Done when:** two simultaneous cancel requests return one `200` and one `409`.

### Step 3.3 — Complete the history projection
- **Closes:** A8, B11
- **Change:** `OrderStatusHistoryConsumer` also handles `OrderCancellationCompletedEvent` and writes a `Cancelled` row.
- **Done when:** the full lifecycle produces a matching `OrderStatusHistory` trail for both the happy path and the cancel path.

### Step 3.4 — Stop inventory admin from bypassing the event flow
- **Closes:** A9
- **Change:**
  - `DELETE /api/inventory/{id}` no longer deletes `Orders`. It returns `409` if active (`Submitted` / `Allocated`) orders reference the item.
  - Validate `Quantity >= 0` on upsert and patch.
  - Return `409` on `DbUpdateConcurrencyException` instead of an unhandled 500.
  - Update the Angular confirm text ("and all its orders").
- **Done when:** the build and the Angular build are green, and a manual check shows delete is blocked while an allocated order exists.

---

## Phase 4 — Make the Saga Meaningful

### Step 4.1 — Track the full lifecycle in the saga
- **Closes:** A3, B3, B4
- **Change:**
  - States: `Processing → Allocated → (Finalized)`.
  - Handle `StoreInventoryAllocatedEvent` (go to `Allocated`).
  - Handle `OrderPickedUp` and `OrderCancellationCompleted` in `Allocated` (both `Finalize()`).
  - Keep `AllocationFailed` going to `Finalize()`.
  - Record the timestamps on `OrderState`, which needs a migration.
- **Done when:** a new saga test for the cancel path asserts that the `OrderState` row is deleted, and the existing saga tests stay green.

### Step 4.2 — Tolerate out-of-order delivery
- **Closes:** A3 (race between the saga and the allocation consumer)
- **Change:**
  - Allow `StoreInventoryAllocated` and `AllocationFailed` to start the saga in `Initially`, and ignore a late `OrderPlaced` in later states. Alternatively, configure `OnMissingInstance` explicitly.
  - Make `OrderPlacedEventConsumer` publish `AllocationFailedEvent` (reason "Order not found") instead of returning silently, so the saga always finalizes.
- **Done when:** a test that publishes `AllocationFailedEvent` before `OrderPlacedEvent` leaves no `OrderState` row.

### Step 4.3 — (Optional, D4) Pickup-window expiry
- **Closes:** BOPIS demo completeness
- **Change:**
  - When the saga enters `Allocated`, it schedules `PickupWindowExpired`.
  - If the event fires, the saga publishes `OrderCancelledEvent` (reason `PickupExpired`), which reuses the existing stock-restore path.
  - Needs a scheduler. Options: the RabbitMQ delayed-exchange plugin (custom image in `docker-compose.yml`) or the SQL-backed scheduler. Make the window configurable, e.g. 2 minutes for the demo.
- **Done when:** an allocated order that is never picked up is cancelled automatically and its stock restored.

---

## Phase 5 — Retry and Poison Classification

### Step 5.1 — Treat database unavailability as transient
- **Closes:** A5, B5
- **Change:** add `r.Handle<SqlException>()` to `UseConsumerRetryPolicy`, optionally filtered to transient error numbers. Update `PoisonMessageTests` so that "DB unreachable" is now expected to **retry, then fault after the retries run out**.
- **Done when:** the test proves the retries happen (attempt count = 1 + retries), and then a `Fault<OrderPlacedEvent>` is published.

### Step 5.2 — Add real poison-message detection
- **Closes:** A5
- **Change:**
  - Add `InvalidEventException : ArgumentException`.
  - Consumers validate their inputs (`Quantity > 0`, non-empty `StoreId` / `ProductId`) before touching the database.
  - The existing `Ignore<ArgumentException>()` sends these straight to `_error`.
- **Done when:** a test publishes `Quantity = 0` and gets a `Fault` with **no** retries, while a healthy message that follows is still processed.

---

## Phase 6 — Read Side

### Step 6.1 — Order query endpoints
- **Closes:** A8
- **Change:**
  - `GET /api/orders` (recent, optional `?status=`), `GET /api/orders/{id}`, and `GET /api/orders/{id}/history` (reads `OrderStatusHistory`).
  - The `POST` `Location` header now points to a real route.
- **Done when:** an integration test follows the `Location` from `POST /api/orders` and gets `200`.

---

## Phase 7 — Notifications and UI

### Step 7.1 — (Decision D1) One notification path
- **Closes:** A6, B7
- **Change (if D1-a):**
  - Remove `WorkerSignalRService`, its Worker registration and package reference, and `OrderHub.BroadcastJourneyEvent`.
  - `OrderStatusNotificationConsumer` handles every domain fact, including `OrderCancellationCompletedEvent`, and renders the Worker-side journey messages from the event data.
  - Update the Angular `handleJourneyEvent` switch to the final event names.
- **Change (if D1-b):** retry the initial hub connection, send notifications only after a successful commit, and restrict `BroadcastJourneyEvent` to the Worker (shared key or authorization).
- **Done when:** the journey log shows the full order → allocate → pickup and cancel flows, and the Worker can start before the API without losing events.

### Step 7.2 — Correlate UI events by `orderId`
- **Closes:** A7 (UI collisions)
- **Change:**
  - Every `ReceiveOrderJourneyEvent` payload includes `orderId` alongside `displayOrderId` (the display format stays as is).
  - The Angular journey page keys `placedOrders` and `readyForPickup` by `orderId`.
- **Done when:** two simultaneous orders with the same quantity and product each get their own pickup row, and the Angular build is green.

### Step 7.3 — (Decision D2) Fix or remove the Dashboard page
- **Closes:** A2
- **Change (if D2-a):** the API consumer also sends `ReceiveOrderUpdate { orderId, status, timestamp }` on each status change, and the dashboard reads `GET /api/orders` on load. Use `Allocated` instead of the nonexistent `ReadyForPickup` (or emit `ReadyForPickup` consistently).
- **Change (if D2-b):** delete the component and route, and make `order-journey` the default route.
- **Done when:** the Angular build is green and the page either works end to end or is gone.

### Step 7.4 — Rehydrate UI state on refresh
- **Closes:** A8
- **Change:** on load, the journey page calls `GET /api/orders?status=Allocated` to fill the "Ready for Pickup" list.
- **Done when:** refreshing the browser keeps the pending pickups visible.

---

## Phase 8 — Cleanup, Config, Security

### Step 8.1 — Remove dead code and stale files
- **Closes:** A12, SRS Gap #7
- **Change:**
  - Drop `AuditLog` (entity, `DbSet`, migration), or wire it if you want it.
  - Delete `Worker.cs` and its registration.
  - Fix `DsgOmnichannel.Api.http`: drop `weatherforecast` and use the real endpoints, merging `app.http` into it.
  - Replace the boilerplate `src\DsgOmnichannel.Web\README.md` with a short project-specific note.
- **Done when:** the build and the Angular build are green.

### Step 8.2 — Share the RabbitMQ options binding
- **Closes:** SRS Gap #8
- **Change:** move `RabbitMqOptions` to Infrastructure, bind it in both hosts, add the `RabbitMQ` section to the Worker's `appsettings`, and stop hardcoding the virtual host.
- **Done when:** both hosts start against the local RabbitMQ with identical config.

### Step 8.3 — Contain the test-only endpoint
- **Closes:** A10 (anonymous event injection)
- **Change:** register `TestController` only in Development, or delete `publish-order-event` because no test uses it.
- **Done when:** the endpoint is not reachable outside Development.

### Step 8.4 — (Decision D3) Security
- **Closes:** A10, B8
- **Change (if D3-a):**
  - Add a Development-only `POST /api/auth/token` that issues a JWT with role claims.
  - Add `[Authorize]` to the order endpoints.
  - Add a MassTransit publish filter that copies `sub` / role into message headers.
  - Make the Worker consumers log the propagated user.
  - Add an Angular functional HTTP interceptor that attaches the token.
- **Change (if D3-b):** no code change; the README drops the claim in Step 9.1.
- **Done when:** (a) unauthenticated `POST /api/orders` returns `401`, and an authenticated order's Worker log shows the propagated user.

### Step 8.5 — (Optional) Move dev credentials to user-secrets
- **Closes:** SRS Gap #9

---

## Phase 9 — Documentation Alignment

### Step 9.1 — Rewrite the README to match the code
- **Closes:** B1–B14
- **Change:**
  - **Diagram:** add the saga, the history projection and the cancellation path, and use the actual SignalR message and event names.
  - **New "Order Lifecycle" section:** the status state diagram and an event list showing producer and consumers for each event.
  - **Resilience table:**
	- Fix the saga wording (no `Faulted` state).
	- Separate transient from poison handling.
	- List the real retry exceptions.
	- Add rows for the cancellation compensation, the consumer state guards, and out-of-order saga events.
	- Drop "Pre-fix".
  - **Integration Testing:** Testcontainers provides SQL Server only; RabbitMQ is replaced by the MassTransit in-memory harness. Requires Docker.
  - **Running Locally:**
	- Point to the auto-migrate and seed from Step 1.1.
	- Add `npm install` and `npm start` in `src\DsgOmnichannel.Web`.
	- List the URLs: API, Swagger, `/health`, Angular on `:4200`, RabbitMQ management on `:15672`.
  - **Wording:** replace "enterprise-grade" with POC framing, and fix the security wording per D3.
- **Done when:** every factual statement in the README traces to code (spot-check against this plan's Appendix).

### Step 9.2 — Refresh the supporting docs
- **Change:**
  - Regenerate `documentation\Solution Schema & Contracts.md` with the `solution-schema-and-contracts` skill.
  - Update `documentation\Resilience-And-Failure-Modes.md`.
  - Update the SRS Appendix A gap statuses.
  - Fix `.github\copilot-instructions.md`: the inbox API is `UseEntityFrameworkOutbox`, not `.UseEntityFrameworkCoreModel()` / `.UseConsumerOutbox()`.
- **Done when:** the docs and the README tell the same story.

---

## Appendix — Gap Reference

### Code gaps

| ID | Severity | Gap | Plan step(s) |
|---|---|---|---|
| A1 | 🔴 | 7 of 11 integration tests fail because `WorkerSignalRService` isn't registered in the test harnesses. Two passing tests are false positives, retry policies are copied inline, the dual-write 1b test doesn't configure the outbox, and the schema comes from `EnsureCreated`. | 0.1–0.4 |
| A2 | 🔴 | The Dashboard page listens for `ReceiveOrderUpdate` / `ReadyForPickup`, which the server never sends. | 7.3 |
| A3 | 🔴 | The saga only records a few events. The cancel and order-not-found paths leave `OrderState` rows behind, out-of-order delivery isn't handled, and there's no pickup-window timeout. | 2.2, 4.1–4.3 |
| A4 | 🔴 | No state guards: pickup + cancel, or a double cancel, can both run (double stock restore, cancelling a picked-up order). | 3.1, 3.2 |
| A5 | 🔴 | `SqlException` (database unreachable) isn't retried and goes straight to `_error`. There's no real poison validation, and `Ignore<ArgumentException>` never triggers. | 5.1, 5.2 |
| A6 | 🔴 | The Worker is a SignalR client of the API hub. The hub method has no authentication, the initial connection is never retried, notifications fire outside transactions and repeat on retries, and the UI gets updates from two places. | 7.1 |
| A7 | 🟠 | `AllocationFailedEvent` and `OrderPickedUpEvent` are missing data, forcing DB lookups. The UI matches orders by `displayOrderId`, which collides. | 2.1, 7.2 |
| A8 | 🟠 | No order or history read endpoints. `Location` points to a missing route, history ignores cancellations, there's no `OrderId` index, and the UI loses state on refresh. | 1.2, 3.3, 6.1, 7.4 |
| A9 | 🟠 | Inventory delete hard-deletes `Orders`. No unique `(StoreId, ProductId)` index, no quantity validation, and concurrency conflicts surface as a 500. | 1.2, 3.4 |
| A10 | 🟠 | JWT is only used on `/api/test/secured`. There's no way to get a token, no MassTransit header propagation, no Angular interceptor, and an anonymous test endpoint can inject events. | 8.3, 8.4 |
| A11 | 🟠 | Migrations aren't applied automatically and there's no seed data. | 0.4, 1.1 |
| A12 | ⚪ | Dead code and stale files (`AuditLog`, `Worker.cs`, `Api.http`, Web README), RabbitMQ config inconsistency, credentials in appsettings, `Clients.All`, status magic strings. | 1.3, 8.1, 8.2, 8.5 |

### README gaps

| ID | Gap | Plan step |
|---|---|---|
| B1 | Claims Testcontainers runs RabbitMQ; it's the in-memory harness. | 9.1 |
| B2 | Claims the tests actively validate the failure modes; 7 of 11 fail. | 0.x, 9.1 |
| B3 | "Saga orchestration… compensating transactions" overstates what the saga does. | 4.1, 9.1 |
| B4 | Mentions a `Faulted` saga state that doesn't exist; an allocation failure has nothing to compensate. | 9.1 |
| B5 | Treats a database outage as a poison message, contradicting the transient row. | 5.1, 9.1 |
| B6 | Retry list omits `DbUpdateConcurrencyException`. | 9.1 |
| B7 | Diagram shows a `ReadyForPickup` push that never happens, and omits the Worker → hub path, the saga and the history projection. | 7.1, 9.1 |
| B8 | Claims "security context propagation", which isn't built. | 8.4, 9.1 |
| B9 | Claims "global" idempotent receive filters; the inbox is Worker-only. | 9.1 |
| B10 | Claims RabbitMQ dead-lettering; MassTransit `_error` queues are used. | 9.1 |
| B11 | Audit logging claim: history misses cancellations, and `AuditLog` is unused. | 3.3, 8.1, 9.1 |
| B12 | Running Locally is missing migrations, seeding, `npm install` / `npm start`, the correct Web path, start order, Docker for tests, and URLs. | 1.1, 9.1 |
| B13 | Undocumented: cancellation, pickup and inventory endpoints, status lifecycle, event list, the two UI pages, the `documentation/` folder. | 9.1 |
| B14 | Wording: "Pre-fix" leftover; "enterprise-grade" vs. POC scope. | 9.1 |
