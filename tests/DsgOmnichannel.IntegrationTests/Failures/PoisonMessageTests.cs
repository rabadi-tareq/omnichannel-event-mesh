using DsgOmnichannel.Contracts.Events;
using DsgOmnichannel.Domain.Entities;
using DsgOmnichannel.IntegrationTests.Infrastructure;
using DsgOmnichannel.Worker.Consumers;
using DsgOmnichannel.Worker.Exceptions;
using DsgOmnichannel.Worker.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace DsgOmnichannel.IntegrationTests.Failures;

/// <summary>
/// Failure 4 — Poison Messages and Worker Starvation
///
/// Verifies that a malformed or domain-invalid OrderPlacedEvent bypasses the retry
/// policy and is immediately routed to the Dead-Letter Queue (OrderPlacedEvent_error).
/// Healthy messages in the same queue must not be blocked by the poison message.
/// </summary>
[Collection(IntegrationTestCollection.Name)]
public sealed class PoisonMessageTests(ApiFactory factory)
{
    [Fact]
    public async Task OrderPlacedConsumer_WhenDatabaseUnreachable_RetriesThenFaults()
    {
        // Arrange — consumer harness backed by an unreachable database so the consumer
        // throws SqlException on its first DB call.
        //
        // SqlException is treated as transient (the database may come back), so the retry
        // policy retries it (1 initial attempt + 3 retries) before publishing Fault<T> —
        // the in-process equivalent of routing to the _error queue in production.
        const string unreachableConnection =
            "Server=localhost,19999;Database=FakeDb;User Id=sa;Password=FakePassword123!;" +
            "Connect Timeout=1;TrustServerCertificate=True;";

        var attempts = new ConnectionFailureCounter();

        await using var provider = new ServiceCollection()
            .AddDbContext<ApplicationDbContext>(opts =>
                opts.UseSqlServer(unreachableConnection).AddInterceptors(attempts))
            .AddLogging()
            .AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<OrderPlacedEventConsumer>();

                x.AddConfigureEndpointsCallback((_, _, cfg) => cfg.UseConsumerRetryPolicy());
            })
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        // Act — publish any event; the consumer will fault on the first DB call because
        // the server is unreachable.
        await harness.Bus.Publish(new OrderPlacedEvent(
            Guid.NewGuid(), "STORE-P01", "Poison Test", "PROD-P01", 1, 10m, DateTime.UtcNow));

        // Assert — Fault<OrderPlacedEvent> is published only after the retries run out.
        (await harness.Published.Any<Fault<OrderPlacedEvent>>())
            .Should().BeTrue(
                "the message must fault (and go to the _error queue in production) once the retries are exhausted");

        // Guard against the fault coming from a DI/configuration failure instead of the DB.
        var fault = (await harness.Published.SelectAsync<Fault<OrderPlacedEvent>>().First()).Context.Message;
        fault.Exceptions!.Should().ContainSingle()
            .Which.ExceptionType.Should().Be("Microsoft.Data.SqlClient.SqlException");

        // 1 initial attempt + 3 retries; each attempt fails when opening the connection.
        attempts.Count.Should().Be(4);

        await harness.Stop();
    }

    [Fact]
    public async Task OrderPlacedConsumer_WhenEventIsInvalid_FaultsWithoutRetryAndHealthyMessageStillProcessed()
    {
        var poisonAttempts = 0;

        await using var provider = new ServiceCollection()
            .AddDbContext<ApplicationDbContext>(opts =>
                opts.UseSqlServer(factory.ConnectionString))
            .AddLogging()
            .AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<OrderPlacedEventConsumer>();

                x.AddConfigureEndpointsCallback((_, _, cfg) =>
                {
                    cfg.UseConsumerRetryPolicy();

                    // Registered after the retry policy, so it runs once per delivery attempt.
                    cfg.UseInlineFilter(async (ConsumeContext ctx, IPipe<ConsumeContext> next) =>
                    {
                        if (ctx.TryGetMessage<OrderPlacedEvent>(out var m) && m.Message.Quantity == 0)
                            Interlocked.Increment(ref poisonAttempts);
                        await next.Send(ctx);
                    });
                });
            })
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var healthyOrderId = Guid.NewGuid();
        const string storeId = "STORE-P03";

        using (var seed = provider.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Orders.Add(new Order
            {
                Id = healthyOrderId, StoreId = storeId, CustomerName = "Healthy",
                ProductId = "PROD-P03", Quantity = 1, TotalAmount = 20m, Status = OrderStatus.Submitted
            });
            db.StoreInventories.Add(new StoreInventory { StoreId = storeId, ProductId = "PROD-P03", Quantity = 5 });
            await db.SaveChangesAsync();
        }

        await harness.Bus.Publish(new OrderPlacedEvent(
            Guid.NewGuid(), storeId, "Poison", "PROD-P03", 0, 0m, DateTime.UtcNow));
        await harness.Bus.Publish(new OrderPlacedEvent(
            healthyOrderId, storeId, "Healthy", "PROD-P03", 1, 20m, DateTime.UtcNow));

        (await harness.Published.Any<Fault<OrderPlacedEvent>>()).Should().BeTrue();
        var fault = (await harness.Published.SelectAsync<Fault<OrderPlacedEvent>>().First()).Context.Message;
        fault.Exceptions!.Should().ContainSingle()
            .Which.ExceptionType.Should().Contain(nameof(InvalidEventException));
        poisonAttempts.Should().Be(1, "an invalid event is poison and must not be retried");

        (await harness.Published.Any<StoreInventoryAllocatedEvent>())
            .Should().BeTrue("the healthy message behind the poison one must still be processed");

        await harness.Stop();
    }

    [Fact]
    public async Task OrderPlacedConsumer_WhenPoisonMessagePresent_HealthyMessagesStillProcessed()
    {
        // Arrange — two events are published to the same consumer:
        //   • Poison:  Order exists but inventory = 0 → allocation fails, consumer returns cleanly (no throw)
        //   • Healthy: Order exists with inventory = 5 → allocation succeeds → StoreInventoryAllocatedEvent
        //
        // This verifies queue non-starvation: a domain-failure message does not block
        // the healthy message that follows it in the same queue.
        await using var provider = new ServiceCollection()
            .AddDbContext<ApplicationDbContext>(opts =>
                opts.UseSqlServer(factory.ConnectionString))
            .AddLogging()
            .AddMassTransitTestHarness(x => x.AddConsumer<OrderPlacedEventConsumer>())
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        var poisonOrderId = Guid.NewGuid();
        var healthyOrderId = Guid.NewGuid();
        const string storeId = "STORE-P02";

        using (var seed = provider.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            // Poison order — inventory = 0, allocation fails → consumer sets AllocationFailed and returns
            db.Orders.Add(new Order
            {
                Id = poisonOrderId, StoreId = storeId, CustomerName = "Poison",
                ProductId = "PROD-PA", Quantity = 1, TotalAmount = 10m, Status = OrderStatus.Submitted
            });
            db.StoreInventories.Add(new StoreInventory
            {
                StoreId = storeId, ProductId = "PROD-PA", Quantity = 0
            });

            // Healthy order — inventory = 5, allocation succeeds
            db.Orders.Add(new Order
            {
                Id = healthyOrderId, StoreId = storeId, CustomerName = "Healthy",
                ProductId = "PROD-PB", Quantity = 1, TotalAmount = 20m, Status = OrderStatus.Submitted
            });
            db.StoreInventories.Add(new StoreInventory
            {
                StoreId = storeId, ProductId = "PROD-PB", Quantity = 5
            });

            await db.SaveChangesAsync();
        }

        // Act — poison message goes first; healthy message follows
        await harness.Bus.Publish(new OrderPlacedEvent(
            poisonOrderId, storeId, "Poison", "PROD-PA", 1, 10m, DateTime.UtcNow));
        await harness.Bus.Publish(new OrderPlacedEvent(
            healthyOrderId, storeId, "Healthy", "PROD-PB", 1, 20m, DateTime.UtcNow));

        // Assert — StoreInventoryAllocatedEvent was published for the healthy order,
        // proving the consumer processed it despite the preceding domain failure.
        (await harness.Published.Any<StoreInventoryAllocatedEvent>())
            .Should().BeTrue(
                "healthy messages must not be blocked by domain-failure messages sharing the same queue");

        using (var verify = provider.CreateScope())
        {
            var db = verify.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            var inventory = await db.StoreInventories
                .SingleAsync(i => i.StoreId == storeId && i.ProductId == "PROD-PB");
            inventory.Quantity.Should().Be(4,
                "healthy order's inventory must be decremented even though the poison order's allocation failed");
        }

        await harness.Stop();
    }
}

file sealed class ConnectionFailureCounter : DbConnectionInterceptor
{
    private int _count;
    public int Count => _count;

    public override Task ConnectionFailedAsync(
        System.Data.Common.DbConnection connection,
        ConnectionErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _count);
        return Task.CompletedTask;
    }

    public override void ConnectionFailed(System.Data.Common.DbConnection connection, ConnectionErrorEventData eventData)
        => Interlocked.Increment(ref _count);
}
