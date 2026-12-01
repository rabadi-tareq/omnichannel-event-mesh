# DSG Omnichannel Engine

A proof-of-concept "Buy Online, Pick Up In-Store" (BOPIS) order pipeline. A customer places an order on the web channel; the API accepts it immediately, and a background Worker asynchronously allocates store-level inventory. Every step is an event on a message bus, and the UI follows each order's journey in real time.

The POC is deliberately small, but it explicitly handles the failure modes that event-driven systems run into: dual writes, redelivered messages, partial failures, out-of-order events and concurrent stock updates. A Docker-based integration suite (`DsgOmnichannel.IntegrationTests`) exercises each of them.

```mermaid
sequenceDiagram
	autonumber
	actor User as Web UI (Angular)
	participant API as Edge API
	participant DB as SQL Server
	participant MQ as RabbitMQ
	participant Worker as Worker

	User->>API: POST /api/orders (JWT)
	API->>DB: One transaction: Order + OutboxMessage
	API-->>User: 201 Created (Submitted)
	API->>MQ: Outbox relay publishes OrderPlacedEvent

	par Consumers of OrderPlacedEvent
		MQ->>Worker: OrderPlacedEventConsumer (allocate stock)
		MQ->>Worker: OrderStateMachine saga (Processing)
		MQ->>Worker: OrderStatusHistoryConsumer (history row)
		MQ->>API: OrderStatusNotificationConsumer
	end

	Worker->>DB: One transaction: Order=Allocated, stock -N, Inbox + Outbox rows
	Worker->>MQ: StoreInventoryAllocatedEvent

	par Consumers of StoreInventoryAllocatedEvent
		MQ->>Worker: OrderStateMachine saga (Allocated)
		MQ->>Worker: OrderStatusHistoryConsumer (history row)
		MQ->>API: OrderStatusNotificationConsumer
	end
	API-->>User: SignalR ReceiveOrderUpdate (ReadyForPickup)

	User->>API: POST /api/orders/{id}/pickup (JWT)
	API->>MQ: Outbox relay publishes OrderPickedUpEvent

	par Consumers of OrderPickedUpEvent
		MQ->>Worker: OrderPickedUpConsumer (Order=PickedUp)
		MQ->>Worker: OrderStateMachine saga (finalized, row deleted)
		MQ->>Worker: OrderStatusHistoryConsumer (history row)
		MQ->>API: OrderStatusNotificationConsumer
	end
	API-->>User: SignalR ReceiveOrderUpdate (PickedUp)
```

This shows the happy path. Insufficient stock, cancellation, retries and out-of-order events are covered in [Order Lifecycle](#order-lifecycle) and the resilience table below.

## Architecture

Clean Architecture with separate host layers that share one domain model and one `ApplicationDbContext`.

| Project | Role |
| :--- | :--- |
| `DsgOmnichannel.Api` | REST controllers, JWT authentication, transactional outbox for publishing, SignalR hub (`/hubs/order`) and the consumer that turns bus events into UI notifications. |
| `DsgOmnichannel.Worker` | Background host: inventory allocation, pickup and cancellation handling, the order status history projection, and the `OrderStateMachine` saga. Uses the EF Core inbox/outbox. |
| `DsgOmnichannel.Web` | Angular 22 UI (zoneless, signals, functional HTTP interceptor). See `src/DsgOmnichannel.Web/README.md`. |
| `DsgOmnichannel.Contracts` | Immutable, self-contained event records. Each event carries everything a consumer needs, so consumers never call back to the API. |
| `DsgOmnichannel.Domain` | Plain domain entities (`Order`, `StoreInventory`, `OrderStatusHistory`) and the `OrderStatus` constants. |
| `DsgOmnichannel.Infrastructure` | `ApplicationDbContext`, EF Core migrations, saga state and the shared RabbitMQ options. |

Only the API applies migrations (in Development, at startup). The Worker never does.

## Tech Stack

*   **Backend:** C# / .NET 10, ASP.NET Core, Worker Service
*   **Data:** Entity Framework Core 10, SQL Server 2022
*   **Messaging:** MassTransit 8.5.x over RabbitMQ (outbox, inbox, saga). MassTransit 8.x is the last free, open-source line, so no licence key is needed. Version 9 and later require a commercial licence.
*   **Real time:** SignalR
*   **Frontend:** Angular 22
*   **Testing:** xUnit, FluentAssertions, `WebApplicationFactory`, Testcontainers (SQL Server)

## Order Lifecycle

### Status (`Order.Status`)

```mermaid
stateDiagram-v2
	[*] --> Submitted: POST /api/orders
	Submitted --> Allocated: stock available
	Submitted --> AllocationFailed: stock missing or insufficient
	Allocated --> PickedUp: POST .../pickup
	Allocated --> Cancelled: POST .../cancel (stock restored)
	AllocationFailed --> [*]
	PickedUp --> [*]
	Cancelled --> [*]
```

The Worker's consumers own `Order.Status` after the initial `Submitted`. The saga only tracks its own `OrderState` row and never writes the order.

### Saga (`OrderStateMachine`)

`Processing` and `Allocated` are normal states, `Failed` is used only for out-of-order delivery (see below), and `Finalized` deletes the saga row. There is no `Faulted` state.

*   `OrderPlaced` → `Processing`
*   `Processing` + `StoreInventoryAllocated` → `Allocated`
*   `Processing` + `AllocationFailed` → finalized
*   `Allocated` + `OrderPickedUp` or `OrderCancellationCompleted` → finalized

### Events

| Event | Published by | Consumed by |
| :--- | :--- | :--- |
| `OrderPlacedEvent` | API (bus outbox) | Worker `OrderPlacedEventConsumer`, Worker saga, Worker `OrderStatusHistoryConsumer`, API `OrderStatusNotificationConsumer` |
| `StoreInventoryAllocatedEvent` | Worker `OrderPlacedEventConsumer` | Worker saga, `OrderStatusHistoryConsumer`, API notification consumer |
| `AllocationFailedEvent` | Worker `OrderPlacedEventConsumer` | Worker saga, `OrderStatusHistoryConsumer`, API notification consumer |
| `OrderPickedUpEvent` | API (bus outbox) | Worker `OrderPickedUpConsumer`, Worker saga, `OrderStatusHistoryConsumer`, API notification consumer |
| `OrderCancelledEvent` | API (bus outbox) | Worker `OrderCancelledEventConsumer`, API notification consumer |
| `OrderCancellationCompletedEvent` | Worker `OrderCancelledEventConsumer` | Worker saga, `OrderStatusHistoryConsumer`, API notification consumer |

### Real-time messages (SignalR hub `/hubs/order`)

*   `ReceiveOrderJourneyEvent`: a journey step with `orderId`, `displayOrderId`, `components`, `eventName`, `messages` and `timestamp`. Event names include `OrderReceived`, `OrderPersisted`, `MessageDelivered`, `InventoryAllocated`, `AllocationConfirmed`, `InventoryAllocationFailed`, `OrderPickedUp`, `OrderCancellationRequested`, `CancellationEventDelivered` and `InventoryRestored`.
*   `ReceiveOrderUpdate`: `{ orderId, status, timestamp }`. An allocated order is sent as `ReadyForPickup`.

### REST API

| Endpoint | Purpose |
| :--- | :--- |
| `POST /api/auth/token` | Development only. Issues a JWT for the demo. |
| `POST /api/orders` | Place an order (returns `201` with a `Location` header). |
| `GET /api/orders`, `GET /api/orders/{id}`, `GET /api/orders/{id}/history` | Read orders (`?status=` and `?take=` filters) and the status history. |
| `POST /api/orders/{id}/pickup`, `POST /api/orders/{id}/cancel` | Pick up or cancel an allocated order (`409` otherwise). |
| `GET/POST/PATCH/DELETE /api/inventory` | Manage store inventory. A product with active orders cannot be deleted (`409`). |
| `GET /health` | SQL Server and RabbitMQ health. |

### Security (POC level)

*   The order endpoints require a JWT bearer token. In Development, `POST /api/auth/token` issues one, and the Angular HTTP interceptor fetches and attaches it automatically.
*   The caller's id and role are copied into the `x-user-id` and `x-user-role` message headers when the API publishes an event. The Worker logs them, so the user context travels with the message.
*   The inventory endpoints are not authenticated, and there is no real identity provider or role model. This is a demo of the mechanism, not a production design.

## Event-Driven Resilience & Failure Modes

| Failure mode | Risk | Mitigation in this repo |
| :--- | :--- | :--- |
| **Dual write (API)** | The `Order` row commits but the broker publish fails, so `OrderPlacedEvent` is lost and nothing is ever allocated. | **EF Core transactional bus outbox** (`AddEntityFrameworkOutbox` + `UseBusOutbox`): the order and the `OutboxMessage` commit in one transaction. The relay delivers when the broker is back. |
| **Dual write (Worker)** | The consumer saves `Allocated`, then crashes before its follow-up publish. | **EF Core consumer outbox** (`UseEntityFrameworkOutbox` on each receive endpoint): `context.Publish()` inside a consumer is staged in the same `SaveChangesAsync` transaction. |
| **Duplicate delivery** | The broker redelivers a message, so stock is decremented twice. | **Inbox** (same `UseEntityFrameworkOutbox` filter): each `MessageId` is recorded in `InboxState`, and redeliveries are skipped before the consumer body runs. Consumers contain no hand-written duplicate checks. |
| **Single owner of `Order.Status`** | Two writers to one field can overwrite each other. | The consumers own `Order.Status`. The saga only owns `OrderState`, and it does not open its own `DbContext` to touch orders. |
| **Insufficient stock (compensation)** | An order that cannot be fulfilled leaves a half-finished saga. | The consumer sets `AllocationFailed` and publishes `AllocationFailedEvent`, then returns normally (no exception, so no retry or error queue). The saga finalizes and its row is deleted. |
| **Order cancellation (compensation)** | A cancelled order must give its stock back exactly once. | `OrderCancelledEventConsumer` restores stock, sets `Cancelled` and publishes `OrderCancellationCompletedEvent`, which finalizes the saga. Cancelling an order that is not `Allocated` is ignored, so a duplicate cancel restores stock once. |
| **Consumer state guards** | Late or duplicate business events (for example a pickup for an order that was cancelled) corrupt the order. | Each consumer checks the current `Order.Status` and ignores events that do not apply. |
| **Out-of-order events** | The Worker's result event can reach the saga before `OrderPlaced`. | The saga starts on `StoreInventoryAllocated` or `AllocationFailed` too. A failed order waits in `Failed` and a late `OrderPlaced` finalizes it. If the order row is missing, the consumer publishes `AllocationFailed("Order not found")` so the saga always ends. |
| **Saga leak** | Finished orders leave `OrderState` rows behind forever. | `SetCompletedWhenFinalized()`: every terminal path (pickup, cancellation completed, allocation failed) deletes the row. |
| **Transient failure** | A SQL or network blip permanently fails a message. | **Retry** (`UseConsumerRetryPolicy`): exponential backoff, 3 retries, about 1s to 5s, for `TimeoutException`, `SqlException`, `DbUpdateException`, `DbUpdateConcurrencyException` and `HttpRequestException`. A message that still fails after the retries goes to the `<queue>_error` queue. |
| **Poison message** | A malformed event keeps retrying and wastes the retry budget. | Consumers validate the event first (`InvalidEventException`, an `ArgumentException`). `ArgumentException` is ignored by the retry policy, so the message goes straight to the `_error` queue and healthy messages keep flowing. |
| **Concurrent over-allocation** | Two consumers read the last unit of stock at the same time. | **Optimistic concurrency** (`rowversion` on `StoreInventory`): the second save fails with `DbUpdateConcurrencyException` and is retried, which re-reads stock and routes to `AllocationFailed`. A unique index on `(StoreId, ProductId)` also prevents duplicate inventory rows. |

## Other Design Notes

*   **Order status history:** `OrderStatusHistoryConsumer` projects the events into an append-only `OrderStatusHistory` table, read via `GET /api/orders/{id}/history`.
*   **Self-contained events:** events carry the store, order, product and quantity, so consumers do not query the primary database just to understand an event.
*   **Display order id:** the UI shows orders as `{Quantity} Count of {ProductId}` (for example "8 Count of Men's Shoes"), with the timestamp as a separate field.

## Integration Testing

`tests/DsgOmnichannel.IntegrationTests` has 24 tests covering the failure modes above, authentication and the read endpoints.

*   **Testcontainers provides SQL Server only.** The tests apply the real EF Core migrations to a throwaway SQL Server container.
*   **RabbitMQ is replaced by the MassTransit in-memory test harness.** The tests do not start a broker. They therefore do not cover RabbitMQ itself.
*   **Docker must be running.**

```bash
dotnet test tests/DsgOmnichannel.IntegrationTests
```

## Running Locally

### Prerequisites

*   .NET 10 SDK
*   Node.js v24.18.0 and npm
*   Docker Desktop

### Steps

1.  **Start SQL Server and RabbitMQ:**
	```bash
	docker-compose up -d
	```
2.  **Run the API.** In Development it applies the EF Core migrations and seeds `STORE-001` inventory (Men's Shoes, Women's Shoes, Running Socks) if the table is empty:
	```bash
	dotnet run --project src/DsgOmnichannel.Api --launch-profile https
	```
3.  **Run the Worker** in a second terminal:
	```bash
	dotnet run --project src/DsgOmnichannel.Worker
	```
4.  **Run the Web UI** in a third terminal:
	```bash
	cd src/DsgOmnichannel.Web
	npm install
	npm start
	```

| What | URL |
| :--- | :--- |
| API | https://localhost:7156 (also http://localhost:5140) |
| Swagger UI | https://localhost:7156/swagger |
| Health check | https://localhost:7156/health |
| Angular UI | http://localhost:4200 (proxies `/api` and `/hubs` to the API) |
| RabbitMQ management | http://localhost:15672 (guest / guest) |

`src/DsgOmnichannel.Api/DsgOmnichannel.Api.http` has ready-made requests, including fetching a development token. To reset the database, run `docker-compose down -v` and start again.
