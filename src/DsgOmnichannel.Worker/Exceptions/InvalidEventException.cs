namespace DsgOmnichannel.Worker.Exceptions;

/// <summary>
/// Thrown when an event is structurally invalid (poison). It derives from <see cref="ArgumentException"/>,
/// which the retry policy ignores, so the message goes straight to the _error queue.
/// </summary>
public sealed class InvalidEventException(string message) : ArgumentException(message)
{
    public static void ThrowIfInvalid(Guid orderId, string? storeId, string? productId, int quantity)
    {
        if (orderId == Guid.Empty)
            throw new InvalidEventException("OrderId must not be empty.");
        if (string.IsNullOrWhiteSpace(storeId))
            throw new InvalidEventException("StoreId must not be empty.");
        if (string.IsNullOrWhiteSpace(productId))
            throw new InvalidEventException("ProductId must not be empty.");
        if (quantity <= 0)
            throw new InvalidEventException($"Quantity must be greater than zero (was {quantity}).");
    }
}
