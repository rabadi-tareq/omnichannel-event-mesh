# Solution Schema & Contracts
**DSG Omnichannel Engine — Generated from codebase**

---

## 1. HTTP Endpoints & Port Configuration

### API Host — `DsgOmnichannel.Api`

| Profile | URL |
|---------|-----|
| `http` | `http://localhost:5140` |
| `https` | `https://localhost:7156;http://localhost:5140` |

Both profiles run with `ASPNETCORE_ENVIRONMENT=Development` and open `/swagger`. The Angular dev server (`:4200`) proxies `/api` and `/hubs` to `https://localhost:7156` (`proxy.conf.json`).

Other routes: `GET /` redirects to `/swagger`; the SignalR hub is mapped at `/hubs/order`.

---

### `AuthEndpoint` (minimal API, Development only) — `/api/auth`

#### `POST /api/auth/token`
Issues a JWT for the demo (claims `sub` and `ClaimTypes.Role = Customer`, 8 hour lifetime). The endpoint is only mapped when the environment is Development.

**Authorization:** anonymous

**Request body** (`TokenRequest`, optional):
```json
{ "userId": "customer-001" }
```

**Response:** `200 OK` — `{ "access_token": "<jwt>" }`. `userId` defaults to `customer-001`.

---

### `OrdersController` — `api/orders`

All endpoints require a valid JWT bearer token (`[Authorize]`, no named policy). Unauthenticated calls return `401`.

#### `GET /api/orders`
Lists orders, newest first. Query: `status` (optional exact match), `take` (default 50, clamped to 1–200).

**Response:** `200 OK` — array of `Order`.

#### `GET /api/orders/{id}`
**Response:** `200 OK` — `Order`; `404` if not found.

#### `GET /api/orders/{id}/history`
**Response:** `200 OK` — array of `OrderStatusHistory` ordered by `CreatedAtUtc`; `404` if the order does not exist.

#### `POST /api/orders`
Creates the order (status `Submitted`) and stages `OrderPlacedEvent` in the bus outbox in one transaction. The caller's `sub` and role are copied to the `x-user-id` and `x-user-role` message headers. Also pushes `OrderReceived` and `OrderPersisted` journey events over SignalR.

**Request body** (`CreateOrderRequest`):
```json
{
  "storeId": "STORE-001",
  "customerName": "John Doe",
  "productId": "Men's Shoes",
  "quantity": 2,
  "totalAmount": 49.98
}
```

**Response:** `201 Created` with a `Location` header pointing at `GET /api/orders/{id}`; body is the `Order`. `400` on validation errors.

#### `POST /api/orders/{id}/pickup`
Publishes `OrderPickedUpEvent` (with the user headers).

**Request body** (`ConfirmPickupRequest`):
```json
{ "associateId": "associate-001" }
```

**Response:** `200 OK` — `{ "orderId": "<guid>", "status": "PickedUp" }`; `404` if not found; `409` if the order is not `Allocated`.

#### `POST /api/orders/{id}/cancel`
Publishes `OrderCancelledEvent` (with the user headers) and pushes an `OrderCancellationRequested` journey event. No request body.

**Response:** `200 OK` — `{ "orderId": "<guid>", "status": "CancellationRequested" }`; `404` if not found; `409` if the order is not `Allocated`.

---

### `InventoryController` — `api/inventory`

Anonymous (no `[Authorize]`).

#### `GET /api/inventory`
**Response:** `200 OK` — array of `InventoryItemResponse` ordered by `ProductId`.

#### `POST /api/inventory`
Upserts by `(StoreId, ProductId)`.

**Request body** (`UpsertInventoryRequest`):
```json
{ "storeId": "STORE-001", "productId": "Men's Shoes", "quantity": 20 }
```

**Response:** `200 OK` when the row existed, `201 Created` (with a `Location`) when new; body is `InventoryItemResponse`. `409` on a concurrency conflict.

#### `PATCH /api/inventory/{id}/quantity`
**Request body** (`UpdateQuantityRequest`):
```json
{ "quantity": 15 }
```

**Response:** `200 OK` — `InventoryItemResponse`; `404` if not found; `409` on a concurrency conflict.

#### `DELETE /api/inventory/{id}`
**Response:** `204 No Content`; `404` if not found; `409` if a `Submitted` or `Allocated` order still references the product at that store, or on a concurrency conflict.

---

### Health — `GET /health`
Anonymous. Reports the registered health checks (SQL Server `sqlserver`, RabbitMQ `rabbitmq`, and the MassTransit bus check).

---

### SignalR hub — `/hubs/order` (`OrderHub`)
Server-to-client messages sent by the API (controllers and `OrderStatusNotificationConsumer`):

| Message | Payload |
|---------|---------|
| `ReceiveOrderJourneyEvent` | `{ orderId, displayOrderId, components[], eventName, messages[], timestamp }` |
| `ReceiveOrderUpdate` | `{ orderId, status, timestamp }` — an `Allocated` order is sent as `ReadyForPickup` |

---

## 2. Infrastructure Configuration (Development)

| Key | Value |
|-----|-------|
| `ConnectionStrings:DefaultConnection` (Api) | `Server=localhost,1433;Database=DsgOmnichannelDb;User Id=sa;Password=<SA_PASSWORD from docker-compose.yml>;TrustServerCertificate=True;` |
| `ConnectionStrings:DefaultConnection` (Worker) | same as the Api |
| `RabbitMQ:Host` | `localhost` |
| `RabbitMQ:VirtualHost` | `/` |
| `RabbitMQ:Username` | `guest` |
| `RabbitMQ:Password` | `guest` |
| `Jwt:Issuer` / `Jwt:Audience` / `Jwt:SigningKey` | Not set in `appsettings.Development.json`; `JwtOptions` defaults apply (`DsgOmnichannel.Local`, `DsgOmnichannel.Api`, a built-in development key). |

The `RabbitMQ` section is bound by the shared `RabbitMqOptions` in `DsgOmnichannel.Infrastructure.Messaging` in both hosts. RabbitMQ management UI: `http://localhost:15672`.

---

## 3. Request DTOs

### `CreateOrderRequest`
Defined in `src\DsgOmnichannel.Api\Controllers\OrdersController.cs`.

| Property | Type | Validation |
|----------|------|------------|
| `StoreId` | `string` | `[Required]`, `[StringLength(50)]` |
| `CustomerName` | `string` | `[Required]`, `[StringLength(100)]` |
| `ProductId` | `string` | `[Required]`, `[StringLength(100)]` |
| `Quantity` | `int` | `[Range(1, int.MaxValue)]` |
| `TotalAmount` | `decimal` | `[Range(typeof(decimal), "0.01", "79228162514264337593543950335")]` |

### `ConfirmPickupRequest`
Defined in `src\DsgOmnichannel.Api\Controllers\OrdersController.cs`.

| Property | Type | Validation |
|----------|------|------------|
| `AssociateId` | `string` | `[Required]`, `[StringLength(100)]` |

### `UpsertInventoryRequest`
Defined in `src\DsgOmnichannel.Api\Controllers\InventoryController.cs`.

| Property | Type | Validation |
|----------|------|------------|
| `StoreId` | `string` | — |
| `ProductId` | `string` | — |
| `Quantity` | `int` | `[Range(0, int.MaxValue)]` |

### `UpdateQuantityRequest`
Defined in `src\DsgOmnichannel.Api\Controllers\InventoryController.cs`.

| Property | Type | Validation |
|----------|------|------------|
| `Quantity` | `int` | `[Range(0, int.MaxValue)]` |

### `TokenRequest`
Defined in `src\DsgOmnichannel.Api\Security\TokenEndpointExtensions.cs`.

| Property | Type | Validation |
|----------|------|------------|
| `UserId` | `string?` | — |

### `InventoryItemResponse` (response record)
Defined in `src\DsgOmnichannel.Api\Controllers\InventoryController.cs`: `Guid Id`, `string StoreId`, `string ProductId`, `int Quantity`.

---

## 4. Domain Entities

### `Order`
Namespace: `DsgOmnichannel.Domain.Entities` — Table: `dbo.Orders`

| Property | Type | Notes |
|----------|------|-------|
| `Id` | `Guid` | PK, defaults to `Guid.NewGuid()` |
| `StoreId` | `string` | Required, max 50 |
| `CustomerName` | `string` | Required, max 100 |
| `ProductId` | `string` | Max 50 |
| `Quantity` | `int` | — |
| `TotalAmount` | `decimal` | Precision (18,2) |
| `Status` | `string` | One of the `OrderStatus` constants |
| `CreatedAt` | `DateTime` | Defaults to `DateTime.UtcNow` |

### `OrderStatus` (constants)
`Submitted`, `Allocated`, `AllocationFailed`, `PickedUp`, `Cancelled`.

### `StoreInventory`
Namespace: `DsgOmnichannel.Domain.Entities` — Table: `dbo.StoreInventories`

| Property | Type | Notes |
|----------|------|-------|
| `Id` | `Guid` | PK, defaults to `Guid.NewGuid()` |
| `StoreId` | `string` | Required, max 50 |
| `ProductId` | `string` | Required, max 50 |
| `Quantity` | `int` | — |
| `RowVersion` | `byte[]` | `rowversion` optimistic concurrency token |

Unique index on `(StoreId, ProductId)`.

### `OrderStatusHistory`
Namespace: `DsgOmnichannel.Domain.Entities` — Table: `dbo.OrderStatusHistory`

| Property | Type | Notes |
|----------|------|-------|
| `Id` | `Guid` | PK |
| `OrderId` | `Guid` | Indexed (non-unique) |
| `Status` | `string` | Required, max 64 |
| `Reason` | `string?` | Max 500 |
| `CreatedAtUtc` | `DateTime` | — |

### MassTransit tables
The same `ApplicationDbContext` (`DsgOmnichannel.Infrastructure.Persistence`) also holds the MassTransit EF Core `OutboxMessage`, `OutboxState` and `InboxState` tables (added with `AddTransactionalOutboxEntities`).

---

## 5. Event Contracts

All events are immutable records in `DsgOmnichannel.Contracts.Events` and carry everything a consumer needs. The user context travels in the message headers `x-user-id` and `x-user-role` (`UserContextHeaders`), not in the payload.

### `OrderPlacedEvent`
Published by: `OrdersController` (bus outbox). Consumed by: `OrderPlacedEventConsumer`, `OrderStateMachine`, `OrderStatusHistoryConsumer` (Worker); `OrderStatusNotificationConsumer` (Api).

| Property | Type |
|----------|------|
| `OrderId` | `Guid` |
| `StoreId` | `string` |
| `CustomerName` | `string` |
| `ProductId` | `string` |
| `Quantity` | `int` |
| `TotalAmount` | `decimal` |
| `CreatedAt` | `DateTime` |

### `StoreInventoryAllocatedEvent`
Published by: `OrderPlacedEventConsumer` (consumer outbox). Consumed by: `OrderStateMachine`, `OrderStatusHistoryConsumer`, `OrderStatusNotificationConsumer`.

| Property | Type |
|----------|------|
| `OrderId` | `Guid` |
| `StoreId` | `string` |
| `ProductId` | `string` |
| `Quantity` | `int` |
| `AllocatedAtUtc` | `DateTime` |

### `AllocationFailedEvent`
Published by: `OrderPlacedEventConsumer` (insufficient stock, missing inventory row, or missing order). Consumed by: `OrderStateMachine`, `OrderStatusHistoryConsumer`, `OrderStatusNotificationConsumer`.

| Property | Type |
|----------|------|
| `OrderId` | `Guid` |
| `StoreId` | `string` |
| `ProductId` | `string` |
| `Quantity` | `int` |
| `Reason` | `string` |
| `FailedAtUtc` | `DateTime` |

### `OrderPickedUpEvent`
Published by: `OrdersController` (bus outbox). Consumed by: `OrderPickedUpConsumer`, `OrderStateMachine`, `OrderStatusHistoryConsumer`, `OrderStatusNotificationConsumer`.

| Property | Type |
|----------|------|
| `OrderId` | `Guid` |
| `StoreId` | `string` |
| `ProductId` | `string` |
| `Quantity` | `int` |
| `AssociateId` | `string` |
| `PickedUpAtUtc` | `DateTime` |

### `OrderCancelledEvent`
Published by: `OrdersController` (bus outbox). Consumed by: `OrderCancelledEventConsumer` (Worker), `OrderStatusNotificationConsumer` (Api).

| Property | Type |
|----------|------|
| `OrderId` | `Guid` |
| `StoreId` | `string` |
| `ProductId` | `string` |
| `Quantity` | `int` |
| `CancelledAtUtc` | `DateTime` |

### `OrderCancellationCompletedEvent`
Published by: `OrderCancelledEventConsumer` (consumer outbox). Consumed by: `OrderStateMachine`, `OrderStatusHistoryConsumer`, `OrderStatusNotificationConsumer`.

| Property | Type |
|----------|------|
| `OrderId` | `Guid` |
| `StoreId` | `string` |
| `ProductId` | `string` |
| `Quantity` | `int` |
| `RestoredStockLevel` | `int` |
| `CompletedAtUtc` | `DateTime` |

---

## 6. Saga Entities

### `OrderState`
Namespace: `DsgOmnichannel.Infrastructure.Persistence.Sagas` — Table: `dbo.OrderState`
Implements: `MassTransit.SagaStateMachineInstance`

| Property | Type | Notes |
|----------|------|-------|
| `CorrelationId` | `Guid` | PK, `ValueGeneratedNever` (equals `OrderId`) |
| `CurrentState` | `string` | State discriminator, required, max 64 |
| `OrderPlacedDate` | `DateTime` | Set from `OrderPlacedEvent.CreatedAt` |
| `StoreId` | `string` | Max 50 |
| `FailureReason` | `string?` | Set from `AllocationFailedEvent.Reason` |
| `FaultedAt` | `DateTime?` | Set from `AllocationFailedEvent.FailedAtUtc` |
| `AllocatedAt` | `DateTime?` | Set from `StoreInventoryAllocatedEvent.AllocatedAtUtc` |

**State machine:** `OrderStateMachine` (in `DsgOmnichannel.Worker`, `Sagas\`)
**Defined states:** `Processing`, `Allocated`, `Failed` (plus the built-in `Initial` and `Final`). There is no `Faulted` state.
**Defined events:**
- `OrderPlaced` → `OrderPlacedEvent` (correlates by `OrderId`)
- `AllocationFailed` → `AllocationFailedEvent` (correlates by `OrderId`)
- `StoreInventoryAllocated` → `StoreInventoryAllocatedEvent` (correlates by `OrderId`)
- `OrderPickedUp` → `OrderPickedUpEvent` (correlates by `OrderId`)
- `OrderCancellationCompleted` → `OrderCancellationCompletedEvent` (correlates by `OrderId`)

**Transitions:**
- `Initial` + `OrderPlaced` → `Processing`
- `Initial` + `StoreInventoryAllocated` → `Allocated` (out-of-order delivery)
- `Initial` + `AllocationFailed` → `Failed` (out-of-order delivery)
- `Processing` + `StoreInventoryAllocated` → `Allocated`
- `Processing` + `AllocationFailed` → finalized
- `Allocated` + `OrderPlaced` → stays `Allocated` (fills in `OrderPlacedDate`)
- `Allocated` + `OrderPickedUp` or `OrderCancellationCompleted` → finalized
- `Failed` + `OrderPlaced` → finalized

`SetCompletedWhenFinalized()` deletes the `OrderState` row when a saga is finalized.
