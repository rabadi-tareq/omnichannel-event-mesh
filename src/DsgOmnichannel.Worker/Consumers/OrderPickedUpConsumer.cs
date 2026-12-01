using DsgOmnichannel.Contracts.Events;
using DsgOmnichannel.Domain.Entities;
using DsgOmnichannel.Infrastructure.Persistence;
using DsgOmnichannel.Worker.Exceptions;
using DsgOmnichannel.Worker.Extensions;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DsgOmnichannel.Worker.Consumers;

public class OrderPickedUpConsumer(ApplicationDbContext dbContext, ILogger<OrderPickedUpConsumer> logger) : IConsumer<OrderPickedUpEvent>
{
    public async Task Consume(ConsumeContext<OrderPickedUpEvent> context)
    {
        var picked = context.Message;
        InvalidEventException.ThrowIfInvalid(picked.OrderId, picked.StoreId, picked.ProductId, picked.Quantity);
        logger.LogInformation(
            ">>> [OrderPickedUpConsumer] Pickup for OrderId={OrderId} requested by UserId={UserId}",
            picked.OrderId, context.GetUserId());
        var order = await dbContext.Orders.FindAsync([context.Message.OrderId], context.CancellationToken);
        if (order is null)
            return;

        if (order.Status != OrderStatus.Allocated)
        {
            logger.LogWarning(
                ">>> [OrderPickedUpConsumer] Ignoring pickup for OrderId={OrderId}: status is {Status}, expected {Expected}",
                order.Id, order.Status, OrderStatus.Allocated);
            return;
        }

        order.Status = OrderStatus.PickedUp;
        await dbContext.SaveChangesAsync(context.CancellationToken);
    }
}
