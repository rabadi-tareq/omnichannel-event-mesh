using DsgOmnichannel.Api.HealthChecks;
using DsgOmnichannel.Api.Hubs;
using DsgOmnichannel.Api.Security;

namespace DsgOmnichannel.Api.Endpoints;

internal static class ApiEndpointRouteBuilderExtensions
{
    internal static IEndpointRouteBuilder MapApiEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapControllers();
        endpoints.MapDevelopmentTokenEndpoint();
        endpoints.MapGet("/", () => Results.Redirect("/swagger"));
        endpoints.MapHub<OrderHub>("/hubs/order");
        endpoints.MapApiHealthEndpoint();

        return endpoints;
    }
}
