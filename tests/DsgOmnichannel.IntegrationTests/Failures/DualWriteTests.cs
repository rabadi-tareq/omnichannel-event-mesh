using System.Net;
using System.Net.Http.Json;
using DsgOmnichannel.Contracts.Events;
using DsgOmnichannel.Domain.Entities;
using DsgOmnichannel.IntegrationTests.Helpers;
using DsgOmnichannel.IntegrationTests.Infrastructure;
using DsgOmnichannel.Worker.Consumers;
using MassTransit.EntityFrameworkCoreIntegration;

namespace DsgOmnichannel.IntegrationTests.Failures;

/// <summary>
/// Failure 1 — Dual-Write / Lost Events
///
/// 1a (API side): Verifies that POST /api/orders atomically commits the Order row AND
///     stages an OutboxMessage in a single DB transaction. If the broker is unavailable,
///     no event is lost — the outbox sweeper will deliver it later.
///
/// 1b (Worker side): Verifies that follow-up events (StoreInventoryAllocatedEvent /
///     AllocationFailedEvent) are staged via the EF Core Consumer Outbox atomically with
///     SaveChangesAsync. UseEntityFrameworkOutbox intercepts context.Publish() inside the
///     consumer and writes an OutboxMessage row in the same transaction, so a worker crash
///     between the DB commit and the broker publish cannot lose the event.
/// </summary>
[Collection(IntegrationTestCollection.Name)]
public sealed class DualWriteTests(ApiFactory factory)
{
    // ── 1a: API-side outbox ────────────────────────────────────────────────────

    [Fact]
    public async Task PostOrder_CommitsOrderAndOutboxMessageInSingleTransaction()
    {
        // Arrange
        var client = await factory.CreateAuthenticatedClientAsync("customer-042");
        var payload = new OrderRequestBuilder().Build();

        // Act
        var response = await client.PostAsJsonAsync("/api/orders", payload);

        // Assert — 201 Created
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        var order = await response.Content.ReadFromJsonAsync<Order>();
        order.Should().NotBeNull();

        // Assert — Order row written to the database
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var savedOrder = await db.Orders.FindAsync(order!.Id);
        savedOrder.Should().NotBeNull();
        savedOrder!.Status.Should().Be(OrderStatus.Submitted);

        // Assert — OutboxMessage row staged atomically in the same transaction.
        // This proves the event is durable even if the broker was unreachable at commit time.
        // The outbox delivery sweeper will forward it once the broker recovers.
        var outboxCount = await db.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS Value FROM OutboxMessage")
            .SingleAsync();
        outboxCount.Should().BeGreaterThan(0,
            "OrderPlacedEvent must be durably staged in dbo.OutboxMessage in the same " +
            "transaction as the Order row — broker downtime must never cause a lost event");

        // Assert — the authenticated caller travels with the message as headers
        var userHeaderCount = await db.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS Value FROM OutboxMessage WHERE Headers LIKE '%x-user-id%customer-042%'")
            .SingleAsync();
        userHeaderCount.Should().BeGreaterThan(0,
            "the user id from the JWT must be propagated into the outbox message headers");
    }

    // ── 1b: Worker-side publish gap ────────────────────────────────────────────

    [Fact]
    public async Task OrderPlacedConsumer_FollowUpPublish_IsOutboxStaged()
    {
        // Arrange — consumer harness backed by the same SQL Server Testcontainer, wired with
        // the same EF Core outbox/inbox registration as the production Worker
        // (WorkerServiceCollectionExtensions.AddWorkerMessaging). The consumer outbox records
        // the processed message in dbo.InboxState and stages follow-up publishes in
        // dbo.OutboxMessage in the same transaction as SaveChangesAsync.
        await using var provider = new ServiceCollection()
            .AddDbContext<ApplicationDbContext>(opts =>
                opts.UseSqlServer(factory.ConnectionString))
            .AddLogging()
            .AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<OrderPlacedEventConsumer>();

                x.AddEntityFrameworkOutbox<ApplicationDbContext>(o => o.UseSqlServer());

                x.AddConfigureEndpointsCallback((context, _, cfg) =>
                    cfg.UseEntityFrameworkOutbox<ApplicationDbContext>(context));
            })
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();

        // Seed — an Order and sufficient StoreInventory using unique IDs scoped to this test
        var orderId = Guid.NewGuid();
        using (var seed = provider.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Orders.Add(new Order
            {
                Id = orderId,
                StoreId = "STORE-W01",
                CustomerName = "Worker Test",
                ProductId = "PROD-W01",
                Quantity = 1,
                TotalAmount = 25m,
                Status = OrderStatus.Submitted
            });
            db.StoreInventories.Add(new StoreInventory
            {
                StoreId = "STORE-W01",
                ProductId = "PROD-W01",
                Quantity = 5
            });
            await db.SaveChangesAsync();
        }

        // Act — deliver the event directly into the in-process consumer
        await harness.Bus.Publish(new OrderPlacedEvent(
            orderId, "STORE-W01", "Worker Test", "PROD-W01", 1, 25m, DateTime.UtcNow));
        await harness.Consumed.Any<OrderPlacedEvent>();
        await Task.Delay(TimeSpan.FromSeconds(1));

        // Assert — with the consumer outbox enabled, the follow-up publish is not sent straight
        // to the bus: it is staged in dbo.OutboxMessage in the same transaction as the
        // allocation, then flushed after the consumer commits. The InboxState row for the
        // consumed message proves this: LastSequenceNumber advances once per staged message
        // and Delivered is stamped once the staged messages have been flushed.
        var messageId = (await harness.Consumed.SelectAsync<OrderPlacedEvent>().First()).Context.MessageId;

        using (var verify = provider.CreateScope())
        {
            var db = verify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var order = await db.Orders.FindAsync(orderId);
            order!.Status.Should().Be(OrderStatus.Allocated,
                "consumer must set Order.Status = Allocated after successful inventory allocation");

            var inbox = await db.Set<InboxState>().SingleAsync(i => i.MessageId == messageId);
            inbox.LastSequenceNumber.Should().Be(1,
                "the follow-up StoreInventoryAllocatedEvent must have been staged by the consumer outbox");
            inbox.Delivered.Should().NotBeNull(
                "the consumer outbox must flush staged messages and mark the inbox entry delivered");
        }

        await harness.Stop();
    }
}
