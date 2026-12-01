using DsgOmnichannel.Contracts;
using MassTransit;

namespace DsgOmnichannel.Worker.Extensions;

public static class ConsumeContextUserExtensions
{
    public static string? GetUserId(this ConsumeContext context) =>
        context.Headers.Get<string>(UserContextHeaders.UserId);

    public static string? GetUserRole(this ConsumeContext context) =>
        context.Headers.Get<string>(UserContextHeaders.UserRole);
}
