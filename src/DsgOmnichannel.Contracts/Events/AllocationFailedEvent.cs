namespace DsgOmnichannel.Contracts.Events;

public record AllocationFailedEvent(
    Guid OrderId,
    string StoreId,
    string ProductId,
    int Quantity,
    string Reason,
    DateTime FailedAtUtc);
