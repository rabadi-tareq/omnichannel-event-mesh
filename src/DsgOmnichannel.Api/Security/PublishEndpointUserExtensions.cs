using System.Security.Claims;
using DsgOmnichannel.Contracts;
using MassTransit;

namespace DsgOmnichannel.Api.Security;

internal static class PublishEndpointUserExtensions
{
    /// <summary>
    /// Publishes a message with the caller's id and role copied into message headers.
    /// Headers are set at publish time so they are stored with the bus outbox row.
    /// </summary>
    internal static Task PublishAsUser<T>(
        this IPublishEndpoint publishEndpoint, T message, ClaimsPrincipal user, CancellationToken cancellationToken)
        where T : class
    {
        var userId = user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier);
        var role = user.FindFirstValue(ClaimTypes.Role) ?? user.FindFirstValue("role");

        return publishEndpoint.Publish(message, context =>
        {
            if (userId is not null)
                context.Headers.Set(UserContextHeaders.UserId, userId);
            if (role is not null)
                context.Headers.Set(UserContextHeaders.UserRole, role);
        }, cancellationToken);
    }
}
