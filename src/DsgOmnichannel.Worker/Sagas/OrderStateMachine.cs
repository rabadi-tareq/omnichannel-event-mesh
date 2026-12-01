using DsgOmnichannel.Contracts.Events;
using DsgOmnichannel.Infrastructure.Persistence.Sagas;
using MassTransit;

namespace DsgOmnichannel.Worker.Sagas;

/// <summary>
/// MassTransit state machine that orchestrates the order fulfillment saga.
/// </summary>
public class OrderStateMachine : MassTransitStateMachine<OrderState>
{
    public OrderStateMachine()
    {
        InstanceState(x => x.CurrentState);

        Event(() => OrderPlaced, x => x.CorrelateById(context => context.Message.OrderId));
        Event(() => AllocationFailed, x => x.CorrelateById(context => context.Message.OrderId));
        Event(() => StoreInventoryAllocated, x => x.CorrelateById(context => context.Message.OrderId));
        Event(() => OrderPickedUp, x => x.CorrelateById(context => context.Message.OrderId));
        Event(() => OrderCancellationCompleted, x => x.CorrelateById(context => context.Message.OrderId));

        Initially(
            When(OrderPlaced)
                .Then(context =>
                {
                    context.Saga.OrderPlacedDate = context.Message.CreatedAt;
                    context.Saga.StoreId = context.Message.StoreId;
                })
                .TransitionTo(Processing),

            // Out-of-order delivery: the Worker's result event can reach the saga before OrderPlaced does.
            When(StoreInventoryAllocated)
                .Then(context =>
                {
                    context.Saga.StoreId = context.Message.StoreId;
                    context.Saga.AllocatedAt = context.Message.AllocatedAtUtc;
                })
                .TransitionTo(Allocated),
            When(AllocationFailed)
                .Then(context =>
                {
                    context.Saga.StoreId = context.Message.StoreId;
                    context.Saga.FailureReason = context.Message.Reason;
                    context.Saga.FaultedAt = context.Message.FailedAtUtc;
                })
                .TransitionTo(Failed));

        // The late OrderPlaced completes the picture: fill in the order date, or finalize a failed order.
        During(Allocated,
            When(OrderPlaced)
                .Then(context => context.Saga.OrderPlacedDate = context.Message.CreatedAt));

        During(Failed,
            When(OrderPlaced)
                .Finalize());

        During(Processing,
            When(AllocationFailed)
                .Then(context =>
                {
                    // Slice 2.2 fix: saga owns only its own state fields.
                    // Order.Status is exclusively owned by OrderPlacedEventConsumer,
                    // which already committed "AllocationFailed" before publishing this event.
                    // Removing the inner DbContext scope eliminates the split-transaction gap
                    // (Known Gap #6) — there is now exactly one transaction per authority.
                    context.Saga.FailureReason = context.Message.Reason;
                    context.Saga.FaultedAt = context.Message.FailedAtUtc;
                })
                .Finalize());

        During(Processing,
            When(StoreInventoryAllocated)
                .Then(context => context.Saga.AllocatedAt = context.Message.AllocatedAtUtc)
                .TransitionTo(Allocated));

        During(Allocated,
            When(OrderPickedUp)
                .Finalize(),
            When(OrderCancellationCompleted)
                .Finalize());

        SetCompletedWhenFinalized();
    }

    public State Processing { get; private set; } = null!;
    public State Allocated { get; private set; } = null!;
    public State Failed { get; private set; } = null!;

    public Event<OrderPlacedEvent> OrderPlaced { get; private set; } = null!;
    public Event<AllocationFailedEvent> AllocationFailed { get; private set; } = null!;
    public Event<StoreInventoryAllocatedEvent> StoreInventoryAllocated { get; private set; } = null!;
    public Event<OrderPickedUpEvent> OrderPickedUp { get; private set; } = null!;
    public Event<OrderCancellationCompletedEvent> OrderCancellationCompleted { get; private set; } = null!;
}
