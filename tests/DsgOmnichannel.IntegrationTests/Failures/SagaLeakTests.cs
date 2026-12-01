using DsgOmnichannel.Contracts.Events;
using DsgOmnichannel.Domain.Entities;
using DsgOmnichannel.Infrastructure.Persistence.Sagas;
using DsgOmnichannel.IntegrationTests.Infrastructure;
using DsgOmnichannel.Worker.Consumers;
using DsgOmnichannel.Worker.Sagas;

namespace DsgOmnichannel.IntegrationTests.Failures;

/// <summary>
/// Failure 7 — Never-Terminal Saga State Leak
///
/// Verifies that a completed happy-path order results in a finalized (removed) saga
/// instance in dbo.OrderState. The OrderStateMachine calls SetCompletedWhenFinalized()
/// on the OrderPickedUp path, meaning the row should be deleted after finalization.
/// Rows must not accumulate indefinitely (SRS Known Gap #2).
/// </summary>
[Collection(IntegrationTestCollection.Name)]
public sealed class SagaLeakTests(ApiFactory factory)
{
    [Fact]
    public async Task OrderSaga_WhenOrderPickedUp_SagaInstanceRemovedFromDatabase()
    {
        // Arrange — full happy-path harness: OrderPlacedEventConsumer allocates stock,
        // OrderPickedUpConsumer marks the order PickedUp, and the EF Core saga
        // transitions Processing → Finalized and deletes the OrderState row via
        // SetCompletedWhenFinalized().
        await using var provider = new ServiceCollection()
            .AddDbContext<ApplicationDbContext>(opts =>
                opts.UseSqlServer(factory.ConnectionString))
            .AddLogging()
            .AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<OrderPlacedEventConsumer>();
                x.AddConsumer<OrderPickedUpConsumer>();

                x.AddSagaStateMachine<OrderStateMachine, OrderState>()
                    .EntityFrameworkRepository(r =>
                    {
                        r.ExistingDbContext<ApplicationDbContext>();
                        r.UseSqlServer();
                    });
            })
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var orderId = Guid.NewGuid();
        const string storeId = "STORE-S01";
        const string productId = "PROD-S01";

        using (var seed = provider.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Orders.Add(new Order
            {
                Id = orderId, StoreId = storeId, CustomerName = "Saga Happy Path",
                ProductId = productId, Quantity = 1, TotalAmount = 50m, Status = OrderStatus.Submitted
            });
            db.StoreInventories.Add(new StoreInventory
            {
                StoreId = storeId, ProductId = productId, Quantity = 5
            });
            await db.SaveChangesAsync();
        }

        // Act — step 1: allocation succeeds → saga enters Processing state
        await harness.Bus.Publish(new OrderPlacedEvent(
            orderId, storeId, "Saga Happy Path", productId, 1, 50m, DateTime.UtcNow));

        // Wait for the consumer to finish (StoreInventoryAllocatedEvent proves it succeeded)
        // then allow the saga's Initially handler time to commit its own transaction.
        (await harness.Published.Any<StoreInventoryAllocatedEvent>())
            .Should().BeTrue("allocation must succeed before the pickup can finalize the saga");
        await Task.Delay(TimeSpan.FromSeconds(1));

        using (var precondition = provider.CreateScope())
        {
            var db = precondition.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var order = await db.Orders.FindAsync(orderId);
            order!.Status.Should().Be(OrderStatus.Allocated, "the order must be allocated before it is picked up");
        }

        // Act — step 2: order is picked up → saga transitions Finalized and row is deleted
        await harness.Bus.Publish(new OrderPickedUpEvent(
            orderId, storeId, productId, 1, "ASSOC-001", DateTime.UtcNow));

        await harness.Consumed.Any<OrderPickedUpEvent>();
        await Task.Delay(TimeSpan.FromSeconds(1)); // allow EF Core saga repo to commit deletion

        // Assert — the OrderState row must be gone.
        // SetCompletedWhenFinalized() instructs the EF Core saga repository to DELETE the row
        // when the saga reaches its terminal (Finalized) state. If this assertion fails, the
        // saga instance leaked and will accumulate in dbo.OrderState indefinitely (Known Gap #2).
        using (var verify = provider.CreateScope())
        {
            var db = verify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var sagaState = await db.OrderStates.FindAsync(orderId);
            sagaState.Should().BeNull(
                "SetCompletedWhenFinalized() must delete the OrderState row when OrderPickedUp " +
                "finalizes the saga — rows must not accumulate in dbo.OrderState after happy-path completion");
        }

        await harness.Stop();
    }

    [Fact]
    public async Task OrderSaga_WhenAllocationFailed_SagaInstanceDoesNotAccumulate()
    {
        // Arrange — allocation-failure harness: consumer publishes AllocationFailedEvent,
        // saga transitions Processing → Finalized. SetCompletedWhenFinalized() deletes
        // the OrderState row, so dbo.OrderState must be empty after the event is consumed.
        await using var provider = new ServiceCollection()
            .AddDbContext<ApplicationDbContext>(opts =>
                opts.UseSqlServer(factory.ConnectionString))
            .AddLogging()
            .AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<OrderPlacedEventConsumer>();

                x.AddSagaStateMachine<OrderStateMachine, OrderState>()
                    .EntityFrameworkRepository(r =>
                    {
                        r.ExistingDbContext<ApplicationDbContext>();
                        r.UseSqlServer();
                    });
            })
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var orderId = Guid.NewGuid();
        const string storeId = "STORE-S02";
        const string productId = "PROD-S02";

        using (var seed = provider.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Orders.Add(new Order
            {
                Id = orderId, StoreId = storeId, CustomerName = "Saga Leak Test",
                ProductId = productId, Quantity = 1, TotalAmount = 50m, Status = OrderStatus.Submitted
            });
            db.StoreInventories.Add(new StoreInventory
            {
                StoreId = storeId, ProductId = productId, Quantity = 0  // insufficient — forces AllocationFailed
            });
            await db.SaveChangesAsync();
        }

        await harness.Bus.Publish(new OrderPlacedEvent(
            orderId, storeId, "Saga Leak Test", productId, 1, 50m, DateTime.UtcNow));

        await harness.Consumed.Any<AllocationFailedEvent>();
        await Task.Delay(TimeSpan.FromSeconds(1));

        // Assert — the OrderState row must be gone.
        // .Finalize() on the AllocationFailed transition triggers SetCompletedWhenFinalized(),
        // which instructs the EF Core saga repository to DELETE the row. Failed orders are
        // terminal — they must not accumulate in dbo.OrderState indefinitely.
        using (var verify = provider.CreateScope())
        {
            var db = verify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var sagaState = await db.OrderStates.FindAsync(orderId);

            sagaState.Should().BeNull(
                "saga instance must be finalized and deleted from dbo.OrderState after AllocationFailed — " +
                "Faulted orders are terminal and must not accumulate indefinitely");
        }

        await harness.Stop();
    }

    [Fact]
    public async Task OrderSaga_WhenOrderCancelled_TracksAllocatedStateThenRemovesInstance()
    {
        await using var provider = new ServiceCollection()
            .AddDbContext<ApplicationDbContext>(opts =>
                opts.UseSqlServer(factory.ConnectionString))
            .AddLogging()
            .AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<OrderPlacedEventConsumer>();
                x.AddConsumer<OrderCancelledEventConsumer>();

                x.AddSagaStateMachine<OrderStateMachine, OrderState>()
                    .EntityFrameworkRepository(r =>
                    {
                        r.ExistingDbContext<ApplicationDbContext>();
                        r.UseSqlServer();
                    });
            })
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var orderId = Guid.NewGuid();
        const string storeId = "STORE-S03";
        const string productId = "PROD-S03";

        using (var seed = provider.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Orders.Add(new Order
            {
                Id = orderId, StoreId = storeId, CustomerName = "Saga Cancel",
                ProductId = productId, Quantity = 1, TotalAmount = 50m, Status = OrderStatus.Submitted
            });
            db.StoreInventories.Add(new StoreInventory
            {
                StoreId = storeId, ProductId = productId, Quantity = 5
            });
            await db.SaveChangesAsync();
        }

        await harness.Bus.Publish(new OrderPlacedEvent(
            orderId, storeId, "Saga Cancel", productId, 1, 50m, DateTime.UtcNow));

        (await harness.Published.Any<StoreInventoryAllocatedEvent>()).Should().BeTrue();

        // The saga must reach Allocated and record when.
        OrderState? allocated = null;
        for (var i = 0; i < 20 && allocated is null; i++)
        {
            await Task.Delay(250);
            using var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var row = await db.OrderStates.AsNoTracking().SingleOrDefaultAsync(s => s.CorrelationId == orderId);
            if (row?.CurrentState == nameof(OrderStateMachine.Allocated)) allocated = row;
        }

        allocated.Should().NotBeNull("the saga must move to Allocated after StoreInventoryAllocatedEvent");
        allocated!.AllocatedAt.Should().NotBeNull();

        await harness.Bus.Publish(new OrderCancelledEvent(orderId, storeId, productId, 1, DateTime.UtcNow));
        (await harness.Published.Any<OrderCancellationCompletedEvent>()).Should().BeTrue();
        await Task.Delay(TimeSpan.FromSeconds(1));

        using (var verify = provider.CreateScope())
        {
            var db = verify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.OrderStates.FindAsync(orderId)).Should().BeNull(
                "OrderCancellationCompletedEvent must finalize the saga and delete its row");
        }

        await harness.Stop();
    }

    [Fact]
    public async Task OrderSaga_WhenAllocationFailedArrivesBeforeOrderPlaced_LeavesNoInstance()
    {
        await using var provider = new ServiceCollection()
            .AddDbContext<ApplicationDbContext>(opts =>
                opts.UseSqlServer(factory.ConnectionString))
            .AddLogging()
            .AddMassTransitTestHarness(x =>
            {
                x.AddSagaStateMachine<OrderStateMachine, OrderState>()
                    .EntityFrameworkRepository(r =>
                    {
                        r.ExistingDbContext<ApplicationDbContext>();
                        r.UseSqlServer();
                    });
            })
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var orderId = Guid.NewGuid();
        const string storeId = "STORE-S04";
        const string productId = "PROD-S04";

        // The failure result arrives first, before the saga has seen the order.
        await harness.Bus.Publish(new AllocationFailedEvent(
            orderId, storeId, productId, 1, "Out of order", DateTime.UtcNow));
        await harness.Consumed.Any<AllocationFailedEvent>();

        // The late OrderPlaced must close the instance instead of starting a new Processing one.
        await harness.Bus.Publish(new OrderPlacedEvent(
            orderId, storeId, "Out Of Order", productId, 1, 50m, DateTime.UtcNow));
        await harness.Consumed.Any<OrderPlacedEvent>();

        OrderState? leftover = null;
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(250);
            using var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            leftover = await db.OrderStates.AsNoTracking().SingleOrDefaultAsync(s => s.CorrelationId == orderId);
            if (leftover is null) break;
        }

        leftover.Should().BeNull("an out-of-order AllocationFailed followed by OrderPlaced must not leak a saga row");

        await harness.Stop();
    }

    [Fact]
    public async Task OrderPlacedConsumer_WhenOrderNotFound_PublishesAllocationFailed()
    {
        await using var provider = new ServiceCollection()
            .AddDbContext<ApplicationDbContext>(opts =>
                opts.UseSqlServer(factory.ConnectionString))
            .AddLogging()
            .AddMassTransitTestHarness(x => x.AddConsumer<OrderPlacedEventConsumer>())
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var orderId = Guid.NewGuid();
        await harness.Bus.Publish(new OrderPlacedEvent(
            orderId, "STORE-S05", "No Such Order", "PROD-S05", 1, 10m, DateTime.UtcNow));

        (await harness.Published.Any<AllocationFailedEvent>()).Should().BeTrue();
        var failed = (await harness.Published.SelectAsync<AllocationFailedEvent>().First()).Context.Message;
        failed.OrderId.Should().Be(orderId);
        failed.Reason.Should().Be("Order not found");

        await harness.Stop();
    }
}
