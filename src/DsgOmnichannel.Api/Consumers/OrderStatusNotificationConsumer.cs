using DsgOmnichannel.Api.Hubs;
using DsgOmnichannel.Contracts.Events;
using DsgOmnichannel.Domain.Entities;
using MassTransit;
using Microsoft.AspNetCore.SignalR;

namespace DsgOmnichannel.Api.Consumers;

/// <summary>
/// Single notification path to the UI. Turns every domain event into SignalR messages:
/// <c>ReceiveOrderJourneyEvent</c> for the journey log and <c>ReceiveOrderUpdate</c> for status changes.
/// </summary>
public class OrderStatusNotificationConsumer(IHubContext<OrderHub> hubContext) :
    IConsumer<OrderPlacedEvent>,
    IConsumer<StoreInventoryAllocatedEvent>,
    IConsumer<AllocationFailedEvent>,
    IConsumer<OrderPickedUpEvent>,
    IConsumer<OrderCancelledEvent>,
    IConsumer<OrderCancellationCompletedEvent>
{
    // The dashboard calls an allocated order "ReadyForPickup".
    private const string ReadyForPickup = "ReadyForPickup";

    public async Task Consume(ConsumeContext<OrderPlacedEvent> context)
    {
        var msg = context.Message;

        await SendJourneyAsync(msg.OrderId, msg.Quantity, msg.ProductId,
            ["MassTransit Outbox Relay", "RabbitMQ", "API MassTransit Consumer"],
            "MessageDelivered",
            [
                "MassTransit outbox relay picked up the outbox message and published it to RabbitMQ.",
                "RabbitMQ delivered OrderPlacedEvent to all subscribers.",
                "API MassTransit Consumer received OrderPlacedEvent — outbox-to-broker round-trip confirmed."
            ],
            DateTime.UtcNow);

        await SendStatusAsync(msg.OrderId, OrderStatus.Submitted, DateTime.UtcNow);
    }

    public async Task Consume(ConsumeContext<StoreInventoryAllocatedEvent> context)
    {
        var msg = context.Message;

        await SendJourneyAsync(msg.OrderId, msg.Quantity, msg.ProductId,
            ["Worker MassTransit Consumer", "EF Core", "SQL Server", "RabbitMQ"],
            "InventoryAllocated",
            [
                $"Worker MassTransit Consumer checked stock — {msg.Quantity} unit(s) of '{msg.ProductId}' available at store {msg.StoreId}.",
                "EF Core decremented stock and the order status was updated to Allocated in SQL Server.",
                "StoreInventoryAllocatedEvent published to RabbitMQ."
            ],
            msg.AllocatedAtUtc);

        await SendJourneyAsync(msg.OrderId, msg.Quantity, msg.ProductId,
            ["RabbitMQ", "API MassTransit Consumer"],
            "AllocationConfirmed",
            [
                "API MassTransit Consumer received StoreInventoryAllocatedEvent from RabbitMQ.",
                $"Order is ready for customer pickup at store {msg.StoreId}."
            ],
            DateTime.UtcNow);

        await SendStatusAsync(msg.OrderId, ReadyForPickup, msg.AllocatedAtUtc);
    }

    public async Task Consume(ConsumeContext<AllocationFailedEvent> context)
    {
        var msg = context.Message;

        await SendJourneyAsync(msg.OrderId, msg.Quantity, msg.ProductId,
            ["Worker MassTransit Consumer", "EF Core", "SQL Server", "RabbitMQ"],
            "InventoryAllocationFailed",
            [
                $"Inventory check failed — {msg.Reason}",
                "Order status updated to AllocationFailed in SQL Server via EF Core.",
                "AllocationFailedEvent published to RabbitMQ and received by the API MassTransit Consumer."
            ],
            msg.FailedAtUtc);

        await SendStatusAsync(msg.OrderId, OrderStatus.AllocationFailed, msg.FailedAtUtc);
    }

    public async Task Consume(ConsumeContext<OrderPickedUpEvent> context)
    {
        var msg = context.Message;

        await SendJourneyAsync(msg.OrderId, msg.Quantity, msg.ProductId,
            ["RabbitMQ", "API MassTransit Consumer"],
            "OrderPickedUp",
            [
                "API MassTransit Consumer received OrderPickedUpEvent from RabbitMQ.",
                $"Order confirmed picked up by associate '{msg.AssociateId}' at store {msg.StoreId}."
            ],
            DateTime.UtcNow);

        await SendStatusAsync(msg.OrderId, OrderStatus.PickedUp, msg.PickedUpAtUtc);
    }

    public async Task Consume(ConsumeContext<OrderCancelledEvent> context)
    {
        var msg = context.Message;

        await SendJourneyAsync(msg.OrderId, msg.Quantity, msg.ProductId,
            ["MassTransit Outbox Relay", "RabbitMQ", "API MassTransit Consumer"],
            "CancellationEventDelivered",
            [
                "MassTransit outbox relay forwarded OrderCancelledEvent to RabbitMQ.",
                "RabbitMQ delivered OrderCancelledEvent to all subscribers.",
                "API MassTransit Consumer confirmed — Worker will now process the cancellation."
            ],
            DateTime.UtcNow);
    }

    public async Task Consume(ConsumeContext<OrderCancellationCompletedEvent> context)
    {
        var msg = context.Message;

        await SendJourneyAsync(msg.OrderId, msg.Quantity, msg.ProductId,
            ["Worker MassTransit Consumer", "EF Core", "SQL Server", "RabbitMQ"],
            "InventoryRestored",
            [
                $"{msg.Quantity} unit(s) of '{msg.ProductId}' returned to stock at store {msg.StoreId}.",
                $"New stock level: {msg.RestoredStockLevel} unit(s).",
                "Order status updated to Cancelled in SQL Server via EF Core."
            ],
            msg.CompletedAtUtc);

        await SendStatusAsync(msg.OrderId, OrderStatus.Cancelled, msg.CompletedAtUtc);
    }

    private Task SendJourneyAsync(
        Guid orderId, int quantity, string productId, string[] components, string eventName, string[] messages, DateTime timestamp) =>
        hubContext.Clients.All.SendAsync("ReceiveOrderJourneyEvent", new
        {
            orderId,
            displayOrderId = $"{quantity} Count of {productId}",
            components,
            eventName,
            messages,
            timestamp = timestamp.ToString("O")
        });

    private Task SendStatusAsync(Guid orderId, string status, DateTime timestamp) =>
        hubContext.Clients.All.SendAsync("ReceiveOrderUpdate", new
        {
            orderId,
            status,
            timestamp = timestamp.ToString("O")
        });
}
