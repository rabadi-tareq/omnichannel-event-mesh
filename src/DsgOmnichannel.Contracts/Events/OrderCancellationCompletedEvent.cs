namespace DsgOmnichannel.Contracts.Events;

public record OrderCancellationCompletedEvent(
    Guid OrderId,
    string StoreId,
    string ProductId,
    int Quantity,
    int RestoredStockLevel,
    DateTime CompletedAtUtc);
