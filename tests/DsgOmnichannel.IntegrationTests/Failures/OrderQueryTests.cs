using System.Net;
using System.Net.Http.Json;
using DsgOmnichannel.Domain.Entities;
using DsgOmnichannel.IntegrationTests.Helpers;
using DsgOmnichannel.IntegrationTests.Infrastructure;

namespace DsgOmnichannel.IntegrationTests.Failures;

/// <summary>
/// Verifies the read side: the Location header returned by POST /api/orders resolves,
/// and the list and history endpoints return data.
/// </summary>
[Collection(IntegrationTestCollection.Name)]
public sealed class OrderQueryTests(ApiFactory factory)
{
    [Fact]
    public async Task PostOrder_LocationHeaderResolvesToOrder()
    {
        var client = await factory.CreateAuthenticatedClientAsync();

        var created = await client.PostAsJsonAsync("/api/orders", new OrderRequestBuilder().Build());
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        created.Headers.Location.Should().NotBeNull();

        var fetched = await client.GetAsync(created.Headers.Location);
        fetched.StatusCode.Should().Be(HttpStatusCode.OK);

        var order = await fetched.Content.ReadFromJsonAsync<Order>();
        order!.Status.Should().Be(OrderStatus.Submitted);
    }

    [Fact]
    public async Task GetOrders_FiltersByStatus_AndHistoryReturnsRows()
    {
        var client = await factory.CreateAuthenticatedClientAsync();

        var orderId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Orders.Add(new Order
            {
                Id = orderId, StoreId = "STORE-Q01", CustomerName = "Query", ProductId = "PROD-Q01",
                Quantity = 1, TotalAmount = 5m, Status = OrderStatus.PickedUp
            });
            db.OrderStatusHistories.Add(new OrderStatusHistory
            {
                OrderId = orderId, Status = OrderStatus.PickedUp, CreatedAtUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var list = await client.GetFromJsonAsync<List<Order>>($"/api/orders?status={OrderStatus.PickedUp}");
        list.Should().Contain(o => o.Id == orderId).And.OnlyContain(o => o.Status == OrderStatus.PickedUp);

        var history = await client.GetFromJsonAsync<List<OrderStatusHistory>>($"/api/orders/{orderId}/history");
        history.Should().ContainSingle().Which.Status.Should().Be(OrderStatus.PickedUp);

        (await client.GetAsync($"/api/orders/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
