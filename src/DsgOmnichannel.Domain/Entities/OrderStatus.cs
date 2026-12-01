namespace DsgOmnichannel.Domain.Entities;

public static class OrderStatus
{
    public const string Submitted = "Submitted";
    public const string Allocated = "Allocated";
    public const string AllocationFailed = "AllocationFailed";
    public const string PickedUp = "PickedUp";
    public const string Cancelled = "Cancelled";
}
