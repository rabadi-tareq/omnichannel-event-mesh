namespace DsgOmnichannel.Contracts;

/// <summary>
/// Message header names used to propagate the calling user from the Api to downstream consumers.
/// </summary>
public static class UserContextHeaders
{
    public const string UserId = "x-user-id";
    public const string UserRole = "x-user-role";
}
