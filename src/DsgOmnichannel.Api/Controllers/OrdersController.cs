using System.ComponentModel.DataAnnotations;
using DsgOmnichannel.Api.Hubs;
using DsgOmnichannel.Api.Security;
using DsgOmnichannel.Contracts.Events;
using DsgOmnichannel.Domain.Entities;
using DsgOmnichannel.Infrastructure.Persistence;
using MassTransit;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace DsgOmnichannel.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/orders")]
public class OrdersController(
    ApplicationDbContext dbContext,
    IPublishEndpoint publishEndpoint,
    IHubContext<OrderHub> hubContext) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<List<Order>>> GetOrders(
        [FromQuery] string? status, [FromQuery] int take = 50, CancellationToken cancellationToken = default)
    {
        take = Math.Clamp(take, 1, 200);

        var query = dbContext.Orders.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(o => o.Status == status);

        return await query.OrderByDescending(o => o.CreatedAt).Take(take).ToListAsync(cancellationToken);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<Order>> GetOrder(Guid id, CancellationToken cancellationToken)
    {
        var order = await dbContext.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, cancellationToken);
        return order is null ? NotFound() : order;
    }

    [HttpGet("{id:guid}/history")]
    public async Task<ActionResult<List<OrderStatusHistory>>> GetOrderHistory(Guid id, CancellationToken cancellationToken)
    {
        if (!await dbContext.Orders.AnyAsync(o => o.Id == id, cancellationToken))
            return NotFound();

        return await dbContext.OrderStatusHistories.AsNoTracking()
            .Where(h => h.OrderId == id)
            .OrderBy(h => h.CreatedAtUtc)
            .ToListAsync(cancellationToken);
    }
    [HttpPost]
    public async Task<IActionResult> CreateOrder([FromBody] CreateOrderRequest request, CancellationToken cancellationToken)
    {
        var displayOrderId = $"{request.Quantity} Count of {request.ProductId}";

        var order = new Order
        {
            CustomerName = request.CustomerName,
            StoreId = request.StoreId,
            ProductId = request.ProductId,
            Quantity = request.Quantity,
            TotalAmount = request.TotalAmount,
            Status = OrderStatus.Submitted,
            CreatedAt = DateTime.UtcNow
        };

        await hubContext.Clients.All.SendAsync("ReceiveOrderJourneyEvent", new
        {
            orderId = order.Id,
            displayOrderId,
            components = new[] { "API" },
            eventName = "OrderReceived",
            messages = new[]
            {
                $"POST /api/orders received — building order for {request.Quantity} Count of '{request.ProductId}' at store {request.StoreId}."
            },
            timestamp = DateTime.UtcNow.ToString("O")
        }, cancellationToken);

        dbContext.Orders.Add(order);

        await publishEndpoint.PublishAsUser(
            new OrderPlacedEvent(order.Id, request.StoreId, order.CustomerName, order.ProductId, order.Quantity, order.TotalAmount, order.CreatedAt),
            User,
            cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);

        await hubContext.Clients.All.SendAsync("ReceiveOrderJourneyEvent", new
        {
            orderId = order.Id,
            displayOrderId,
            components = new[] { "EF Core", "SQL Server", "MassTransit Outbox" },
            eventName = "OrderPersisted",
            messages = new[]
            {
                "EF Core committed order row to the Orders table in SQL Server.",
                "EF Core committed OrderPlacedEvent to the MassTransit outbox table in the same transaction — both rows committed atomically.",
                "MassTransit outbox relay will poll and forward this message to RabbitMQ."
            },
            timestamp = DateTime.UtcNow.ToString("O")
        }, cancellationToken);

        return CreatedAtAction(nameof(GetOrder), new { id = order.Id }, order);
    }

    [HttpPost("{id:guid}/pickup")]
    public async Task<IActionResult> ConfirmPickup(Guid id, [FromBody] ConfirmPickupRequest request, CancellationToken cancellationToken)
    {
        var order = await dbContext.Orders.FindAsync([id], cancellationToken);
        if (order is null)
            return NotFound();

        if (order.Status != OrderStatus.Allocated)
            return Conflict(new { error = $"Order is not in a pickable state. Current status: {order.Status}" });

        await publishEndpoint.PublishAsUser(
            new OrderPickedUpEvent(order.Id, order.StoreId, order.ProductId, order.Quantity, request.AssociateId, DateTime.UtcNow),
            User,
            cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);

        return Ok(new { orderId = order.Id, status = OrderStatus.PickedUp });
    }

    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> CancelOrder(Guid id, CancellationToken cancellationToken)
    {
        var order = await dbContext.Orders.FindAsync([id], cancellationToken);
        if (order is null)
            return NotFound();

        if (order.Status != OrderStatus.Allocated)
            return Conflict(new { error = $"Only allocated orders can be cancelled. Current status: {order.Status}" });

        var displayOrderId = $"{order.Quantity} Count of {order.ProductId}";

        await hubContext.Clients.All.SendAsync("ReceiveOrderJourneyEvent", new
        {
            orderId = order.Id,
            displayOrderId,
            components = new[] { "API" },
            eventName = "OrderCancellationRequested",
            messages = new[]
            {
                $"POST /api/orders/{id}/cancel received.",
                $"Publishing OrderCancelledEvent — Worker will restore {order.Quantity} unit(s) of '{order.ProductId}' to stock."
            },
            timestamp = DateTime.UtcNow.ToString("O")
        }, cancellationToken);

        await publishEndpoint.PublishAsUser(
            new OrderCancelledEvent(order.Id, order.StoreId, order.ProductId, order.Quantity, DateTime.UtcNow),
            User,
            cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);

        return Ok(new { orderId = order.Id, status = "CancellationRequested" });
    }
}

public class ConfirmPickupRequest
{
    [Required]
    [StringLength(100)]
    public string AssociateId { get; set; } = string.Empty;
}

public class CreateOrderRequest
{
    [Required]
    [StringLength(50)]
    public string StoreId { get; set; } = string.Empty;

    [Required]
    [StringLength(100)]
    public string CustomerName { get; set; } = string.Empty;

    [Required]
    [StringLength(100)]
    public string ProductId { get; set; } = string.Empty;

    [Range(1, int.MaxValue)]
    public int Quantity { get; set; }

    [Range(typeof(decimal), "0.01", "79228162514264337593543950335")]
    public decimal TotalAmount { get; set; }
}
