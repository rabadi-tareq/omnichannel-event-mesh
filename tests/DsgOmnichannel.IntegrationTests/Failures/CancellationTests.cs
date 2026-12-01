using DsgOmnichannel.Contracts.Events;
using DsgOmnichannel.Domain.Entities;
using DsgOmnichannel.IntegrationTests.Infrastructure;
using DsgOmnichannel.Worker.Consumers;

namespace DsgOmnichannel.IntegrationTests.Failures;

/// <summary>
/// Verifies the cancel path: cancelling an allocated order restores stock and the Worker
/// publishes OrderCancellationCompletedEvent carrying the restored stock level. Also covers
/// the Worker state guards: a repeated cancel or a cancel after pickup must not restore stock.
/// </summary>
[Collection(IntegrationTestCollection.Name)]
public sealed class CancellationTests(ApiFactory factory)
{
    [Fact]
    public async Task OrderCancelledConsumer_WhenOrderAllocated_RestoresStockAndPublishesCompletionEvent()
    {
        await using var provider = new ServiceCollection()
            .AddDbContext<ApplicationDbContext>(opts =>
                opts.UseSqlServer(factory.ConnectionString))
            .AddLogging()
            .AddMassTransitTestHarness(x => x.AddConsumer<OrderCancelledEventConsumer>())
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var orderId = Guid.NewGuid();
        const string storeId = "STORE-K01";
        const string productId = "PROD-K01";

        // Seed an order that was already allocated: 3 units remain after allocating 2.
        using (var seed = provider.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Orders.Add(new Order
            {
                Id = orderId, StoreId = storeId, CustomerName = "Cancel Test",
                ProductId = productId, Quantity = 2, TotalAmount = 40m, Status = OrderStatus.Allocated
            });
            db.StoreInventories.Add(new StoreInventory
            {
                StoreId = storeId, ProductId = productId, Quantity = 3
            });
            await db.SaveChangesAsync();
        }

        await harness.Bus.Publish(new OrderCancelledEvent(
            orderId, storeId, productId, 2, DateTime.UtcNow));

        (await harness.Published.Any<OrderCancellationCompletedEvent>())
            .Should().BeTrue("the consumer must publish OrderCancellationCompletedEvent after restoring stock");

        var completed = (await harness.Published.SelectAsync<OrderCancellationCompletedEvent>().First()).Context.Message;
        completed.OrderId.Should().Be(orderId);
        completed.StoreId.Should().Be(storeId);
        completed.ProductId.Should().Be(productId);
        completed.Quantity.Should().Be(2);
        completed.RestoredStockLevel.Should().Be(5);

        using (var verify = provider.CreateScope())
        {
            var db = verify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Orders.FindAsync(orderId))!.Status.Should().Be(OrderStatus.Cancelled);
            (await db.StoreInventories.SingleAsync(i => i.StoreId == storeId && i.ProductId == productId))
                .Quantity.Should().Be(5);
        }

        await harness.Stop();
    }

    [Fact]
    public async Task OrderCancelledConsumer_WhenCancelledTwice_RestoresStockOnce()
    {
        await using var provider = new ServiceCollection()
            .AddDbContext<ApplicationDbContext>(opts =>
                opts.UseSqlServer(factory.ConnectionString))
            .AddLogging()
            .AddMassTransitTestHarness(x => x.AddConsumer<OrderCancelledEventConsumer>())
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var orderId = Guid.NewGuid();
        const string storeId = "STORE-K02";
        const string productId = "PROD-K02";
        await SeedAllocatedOrderAsync(provider, orderId, storeId, productId, orderQuantity: 2, stock: 3);

        // Two cancel events with different MessageIds, delivered one after the other.
        await harness.Bus.Publish(new OrderCancelledEvent(orderId, storeId, productId, 2, DateTime.UtcNow));
        await WaitUntilAsync(() => harness.Consumed.Select<OrderCancelledEvent>().Count() == 1);
        await WaitUntilAsync(() => harness.Published.Select<OrderCancellationCompletedEvent>().Any());

        await harness.Bus.Publish(new OrderCancelledEvent(orderId, storeId, productId, 2, DateTime.UtcNow));
        await WaitUntilAsync(() => harness.Consumed.Select<OrderCancelledEvent>().Count() == 2);

        using (var verify = provider.CreateScope())
        {
            var db = verify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.StoreInventories.SingleAsync(i => i.StoreId == storeId && i.ProductId == productId))
                .Quantity.Should().Be(5, "stock must be restored exactly once");
        }

        harness.Published.Select<OrderCancellationCompletedEvent>().Count().Should().Be(1);

        await harness.Stop();
    }

    [Fact]
    public async Task OrderCancelledConsumer_WhenOrderAlreadyPickedUp_OrderStaysPickedUpAndStockNotRestored()
    {
        await using var provider = new ServiceCollection()
            .AddDbContext<ApplicationDbContext>(opts =>
                opts.UseSqlServer(factory.ConnectionString))
            .AddLogging()
            .AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<OrderPickedUpConsumer>();
                x.AddConsumer<OrderCancelledEventConsumer>();
            })
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var orderId = Guid.NewGuid();
        const string storeId = "STORE-K03";
        const string productId = "PROD-K03";
        await SeedAllocatedOrderAsync(provider, orderId, storeId, productId, orderQuantity: 2, stock: 3);

        await harness.Bus.Publish(new OrderPickedUpEvent(
            orderId, storeId, productId, 2, "ASSOC-001", DateTime.UtcNow));
        await WaitUntilAsync(() => harness.Consumed.Select<OrderPickedUpEvent>().Any());
        await WaitUntilAsync(() => OrderStatusIs(provider, orderId, OrderStatus.PickedUp));

        await harness.Bus.Publish(new OrderCancelledEvent(orderId, storeId, productId, 2, DateTime.UtcNow));
        await WaitUntilAsync(() => harness.Consumed.Select<OrderCancelledEvent>().Any());
        await Task.Delay(TimeSpan.FromSeconds(1));

        using (var verify = provider.CreateScope())
        {
            var db = verify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Orders.FindAsync(orderId))!.Status.Should().Be(OrderStatus.PickedUp);
            (await db.StoreInventories.SingleAsync(i => i.StoreId == storeId && i.ProductId == productId))
                .Quantity.Should().Be(3, "a picked-up order must not restore stock");
        }

        harness.Published.Select<OrderCancellationCompletedEvent>().Any().Should().BeFalse();

        await harness.Stop();
    }

    private static async Task SeedAllocatedOrderAsync(
        IServiceProvider provider, Guid orderId, string storeId, string productId, int orderQuantity, int stock)
    {
        using var seed = provider.CreateScope();
        var db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Orders.Add(new Order
        {
            Id = orderId, StoreId = storeId, CustomerName = "Guard Test",
            ProductId = productId, Quantity = orderQuantity, TotalAmount = 40m, Status = OrderStatus.Allocated
        });
        db.StoreInventories.Add(new StoreInventory { StoreId = storeId, ProductId = productId, Quantity = stock });
        await db.SaveChangesAsync();
    }

    private static bool OrderStatusIs(IServiceProvider provider, Guid orderId, string status)
    {
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return db.Orders.AsNoTracking().Single(o => o.Id == orderId).Status == status;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutSeconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Condition was not met in time.");
            await Task.Delay(100);
        }
    }
}
