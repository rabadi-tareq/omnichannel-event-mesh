using DsgOmnichannel.Contracts.Events;
using DsgOmnichannel.Domain.Entities;
using DsgOmnichannel.IntegrationTests.Infrastructure;
using DsgOmnichannel.Worker.Consumers;

namespace DsgOmnichannel.IntegrationTests.Failures;

/// <summary>
/// Verifies the OrderStatusHistory projection records the full lifecycle for both the
/// happy path (Submitted → Allocated → PickedUp) and the cancel path
/// (Submitted → Allocated → Cancelled).
/// </summary>
[Collection(IntegrationTestCollection.Name)]
public sealed class OrderHistoryTests(ApiFactory factory)
{
    [Fact]
    public async Task OrderStatusHistory_RecordsFullTrailForPickupAndCancelPaths()
    {
        await using var provider = new ServiceCollection()
            .AddDbContext<ApplicationDbContext>(opts =>
                opts.UseSqlServer(factory.ConnectionString))
            .AddLogging()
            .AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<OrderPlacedEventConsumer>();
                x.AddConsumer<OrderPickedUpConsumer>();
                x.AddConsumer<OrderCancelledEventConsumer>();
                x.AddConsumer<OrderStatusHistoryConsumer>();
            })
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var pickupOrderId = Guid.NewGuid();
        var cancelOrderId = Guid.NewGuid();
        const string storeId = "STORE-H01";

        using (var seed = provider.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            foreach (var (id, product) in new[] { (pickupOrderId, "PROD-H01"), (cancelOrderId, "PROD-H02") })
            {
                db.Orders.Add(new Order
                {
                    Id = id, StoreId = storeId, CustomerName = "History Test",
                    ProductId = product, Quantity = 1, TotalAmount = 10m, Status = OrderStatus.Submitted
                });
                db.StoreInventories.Add(new StoreInventory { StoreId = storeId, ProductId = product, Quantity = 5 });
            }
            await db.SaveChangesAsync();
        }

        await harness.Bus.Publish(new OrderPlacedEvent(
            pickupOrderId, storeId, "History Test", "PROD-H01", 1, 10m, DateTime.UtcNow));
        await harness.Bus.Publish(new OrderPlacedEvent(
            cancelOrderId, storeId, "History Test", "PROD-H02", 1, 10m, DateTime.UtcNow));

        await WaitForHistoryAsync(provider, pickupOrderId, OrderStatus.Allocated);
        await WaitForHistoryAsync(provider, cancelOrderId, OrderStatus.Allocated);

        await harness.Bus.Publish(new OrderPickedUpEvent(
            pickupOrderId, storeId, "PROD-H01", 1, "ASSOC-001", DateTime.UtcNow));
        await harness.Bus.Publish(new OrderCancelledEvent(
            cancelOrderId, storeId, "PROD-H02", 1, DateTime.UtcNow));

        await WaitForHistoryAsync(provider, pickupOrderId, OrderStatus.PickedUp);
        await WaitForHistoryAsync(provider, cancelOrderId, OrderStatus.Cancelled);

        (await GetTrailAsync(provider, pickupOrderId)).Should().Equal(
            OrderStatus.Submitted, OrderStatus.Allocated, OrderStatus.PickedUp);
        (await GetTrailAsync(provider, cancelOrderId)).Should().Equal(
            OrderStatus.Submitted, OrderStatus.Allocated, OrderStatus.Cancelled);

        await harness.Stop();
    }

    private static async Task<List<string>> GetTrailAsync(IServiceProvider provider, Guid orderId)
    {
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var rows = await db.OrderStatusHistories.AsNoTracking()
            .Where(h => h.OrderId == orderId)
            .ToListAsync();
        return rows.OrderBy(h => h.CreatedAtUtc).Select(h => h.Status).ToList();
    }

    private static async Task WaitForHistoryAsync(IServiceProvider provider, Guid orderId, string status)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!(await GetTrailAsync(provider, orderId)).Contains(status))
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"History for {orderId} never reached '{status}'.");
            await Task.Delay(100);
        }
    }
}
