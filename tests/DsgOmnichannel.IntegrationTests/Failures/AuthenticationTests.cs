using System.Net;
using System.Net.Http.Json;
using DsgOmnichannel.IntegrationTests.Helpers;
using DsgOmnichannel.IntegrationTests.Infrastructure;

namespace DsgOmnichannel.IntegrationTests.Failures;

/// <summary>
/// Verifies the order endpoints reject unauthenticated callers.
/// </summary>
[Collection(IntegrationTestCollection.Name)]
public sealed class AuthenticationTests(ApiFactory factory)
{
    [Fact]
    public async Task PostOrder_WithoutToken_Returns401()
    {
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/orders", new OrderRequestBuilder().Build());

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GetOrders_WithoutToken_Returns401()
    {
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/orders");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
