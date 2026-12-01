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
/// Consumes OrderPlacedEvent and allocates inventory from store inventory if available.
/// Uses MassTransit's EF Core Inbox pattern for idempotent message processing.
/// </summary>
public class OrderPlacedEventConsumer : IConsumer<OrderPlacedEvent>
{
    private readonly ApplicationDbContext _dbContext;
    private readonly ILogger<OrderPlacedEventConsumer> _logger;

    public OrderPlacedEventConsumer(
        ApplicationDbContext dbContext,
        ILogger<OrderPlacedEventConsumer> logger)
    {
        _dbContext = dbContext;
        _logger = logger;
    }

    public async Task Consume(ConsumeContext<OrderPlacedEvent> context)
    {
        var message = context.Message;
        InvalidEventException.ThrowIfInvalid(message.OrderId, message.StoreId, message.ProductId, message.Quantity);

        _logger.LogInformation(
            ">>> [OrderPlacedEventConsumer] Processing OrderPlacedEvent: OrderId={OrderId}, StoreId={StoreId}, ProductId={ProductId}, Quantity={Quantity}",
            message.OrderId, message.StoreId, message.ProductId, message.Quantity);

        _logger.LogInformation(
            ">>> [OrderPlacedEventConsumer] Order {OrderId} placed by UserId={UserId}, Role={Role}",
            message.OrderId, context.GetUserId(), context.GetUserRole());

        try
        {
            var order = await _dbContext.Orders
                .FirstOrDefaultAsync(o => o.Id == message.OrderId, context.CancellationToken)
                .ConfigureAwait(false);

            if (order == null)
            {
                _logger.LogWarning(">>> [OrderPlacedEventConsumer] Order not found for OrderId={OrderId}", message.OrderId);

                // Publish the failure so the saga always reaches a terminal state.
                await context.Publish(
                    new AllocationFailedEvent(message.OrderId, message.StoreId, message.ProductId, message.Quantity, "Order not found", DateTime.UtcNow))
                    .ConfigureAwait(false);
                return;
            }

            if (order.Status != OrderStatus.Submitted)
            {
                _logger.LogWarning(
                    ">>> [OrderPlacedEventConsumer] Ignoring OrderPlacedEvent for OrderId={OrderId}: status is {Status}, expected {Expected}",
                    message.OrderId, order.Status, OrderStatus.Submitted);
                return;
            }

            var storeInventory = await _dbContext.StoreInventories
                .FirstOrDefaultAsync(
                    si => si.StoreId == message.StoreId && si.ProductId == message.ProductId,
                    context.CancellationToken)
                .ConfigureAwait(false);

            if (storeInventory == null || storeInventory.Quantity < message.Quantity)
            {
                var reason = storeInventory == null
                    ? $"Inventory record for product '{message.ProductId}' does not exist at store '{message.StoreId}'."
                    : $"Insufficient stock for product '{message.ProductId}' at store '{message.StoreId}'. Requested: {message.Quantity}, Available: {storeInventory.Quantity}.";

                _logger.LogWarning(">>> [OrderPlacedEventConsumer] Allocation failed for OrderId={OrderId}. Reason: {Reason}", message.OrderId, reason);

                order.Status = OrderStatus.AllocationFailed;
                await _dbContext.SaveChangesAsync(context.CancellationToken).ConfigureAwait(false);

                await context.Publish(
                    new AllocationFailedEvent(message.OrderId, message.StoreId, message.ProductId, message.Quantity, reason, DateTime.UtcNow))
                    .ConfigureAwait(false);

                return;
            }

            storeInventory.Quantity -= message.Quantity;
            order.Status = OrderStatus.Allocated;
            await _dbContext.SaveChangesAsync(context.CancellationToken).ConfigureAwait(false);

            _logger.LogInformation(
                ">>> [OrderPlacedEventConsumer] Inventory allocated successfully. StoreId={StoreId}, ProductId={ProductId}, QuantityAllocated={Quantity}, RemainingQuantity={Remaining}",
                message.StoreId, message.ProductId, message.Quantity, storeInventory.Quantity);

            await context.Publish(
                new StoreInventoryAllocatedEvent(message.OrderId, message.StoreId, message.ProductId, message.Quantity, DateTime.UtcNow))
                .ConfigureAwait(false);
        }
        catch (DbUpdateException ex)
        {
            _logger.LogError(ex, ">>> [OrderPlacedEventConsumer] Database error while processing OrderId={OrderId}", message.OrderId);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, ">>> [OrderPlacedEventConsumer] Unexpected error while processing OrderId={OrderId}", message.OrderId);
            throw;
        }
    }
}
