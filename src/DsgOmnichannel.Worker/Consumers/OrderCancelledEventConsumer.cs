using DsgOmnichannel.Contracts.Events;
using DsgOmnichannel.Domain.Entities;
using DsgOmnichannel.Infrastructure.Persistence;
using DsgOmnichannel.Worker.Exceptions;
using DsgOmnichannel.Worker.Extensions;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DsgOmnichannel.Worker.Consumers;

/// <summary>
/// Handles order cancellations by restoring the previously allocated inventory back to stock.
/// </summary>
public class OrderCancelledEventConsumer : IConsumer<OrderCancelledEvent>
{
    private readonly ApplicationDbContext _dbContext;
    private readonly ILogger<OrderCancelledEventConsumer> _logger;

    public OrderCancelledEventConsumer(
        ApplicationDbContext dbContext,
        ILogger<OrderCancelledEventConsumer> logger)
    {
        _dbContext = dbContext;
        _logger = logger;
    }

    public async Task Consume(ConsumeContext<OrderCancelledEvent> context)
    {
        var message = context.Message;
        InvalidEventException.ThrowIfInvalid(message.OrderId, message.StoreId, message.ProductId, message.Quantity);

        _logger.LogInformation(
            ">>> [OrderCancelledEventConsumer] Processing cancellation: OrderId={OrderId}, ProductId={ProductId}, Quantity={Quantity}, UserId={UserId}",
            message.OrderId, message.ProductId, message.Quantity, context.GetUserId());

        try
        {
            var order = await _dbContext.Orders
                .FirstOrDefaultAsync(o => o.Id == message.OrderId, context.CancellationToken)
                .ConfigureAwait(false);

            if (order is null)
            {
                _logger.LogWarning(">>> [OrderCancelledEventConsumer] Order not found: OrderId={OrderId}", message.OrderId);
                return;
            }

            if (order.Status != OrderStatus.Allocated)
            {
                _logger.LogWarning(
                    ">>> [OrderCancelledEventConsumer] Ignoring cancellation for OrderId={OrderId}: status is {Status}, expected {Expected}",
                    message.OrderId, order.Status, OrderStatus.Allocated);
                return;
            }

            var storeInventory = await _dbContext.StoreInventories
                .FirstOrDefaultAsync(
                    si => si.StoreId == message.StoreId && si.ProductId == message.ProductId,
                    context.CancellationToken)
                .ConfigureAwait(false);

            if (storeInventory is null)
            {
                _logger.LogWarning(
                    ">>> [OrderCancelledEventConsumer] Inventory record not found for ProductId={ProductId}, StoreId={StoreId}",
                    message.ProductId, message.StoreId);

                order.Status = OrderStatus.Cancelled;
                await _dbContext.SaveChangesAsync(context.CancellationToken).ConfigureAwait(false);

                // No inventory row exists, so no stock was restored; the level is reported as 0.
                await context.Publish(new OrderCancellationCompletedEvent(
                    message.OrderId, message.StoreId, message.ProductId, message.Quantity, 0, DateTime.UtcNow))
                    .ConfigureAwait(false);
                return;
            }

            storeInventory.Quantity += message.Quantity;
            order.Status = OrderStatus.Cancelled;

            await _dbContext.SaveChangesAsync(context.CancellationToken).ConfigureAwait(false);

            _logger.LogInformation(
                ">>> [OrderCancelledEventConsumer] Stock restored. ProductId={ProductId}, RestoredQty={Qty}, NewTotal={Total}",
                message.ProductId, message.Quantity, storeInventory.Quantity);

            await context.Publish(new OrderCancellationCompletedEvent(
                message.OrderId, message.StoreId, message.ProductId, message.Quantity, storeInventory.Quantity, DateTime.UtcNow))
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                ">>> [OrderCancelledEventConsumer] Error processing cancellation for OrderId={OrderId}", message.OrderId);
            throw;
        }
    }
}
