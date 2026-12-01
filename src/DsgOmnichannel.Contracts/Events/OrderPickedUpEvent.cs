namespace DsgOmnichannel.Contracts.Events;

public record OrderPickedUpEvent(
    Guid OrderId,
    string StoreId,
    string ProductId,
    int Quantity,
    string AssociateId,
    DateTime PickedUpAtUtc);
