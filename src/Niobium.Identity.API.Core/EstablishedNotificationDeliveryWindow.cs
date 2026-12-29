namespace Niobium.Identity.API;

/// <summary>The immutable delivery window of an operation already established by its owning lifecycle.</summary>
/// <remarks>This value does not establish an issuance, generate an identity, read a clock, mutate storage or send a message.</remarks>
internal sealed class EstablishedNotificationDeliveryWindow
{
    internal string OperationId { get; }
    internal DateTimeOffset OriginalIssuedAt { get; }
    internal DateTimeOffset Deadline { get; }

    private EstablishedNotificationDeliveryWindow(string operationId, DateTimeOffset originalIssuedAt,
        DateTimeOffset deadline)
    {
        OperationId = operationId;
        OriginalIssuedAt = originalIssuedAt;
        Deadline = deadline;
    }

    internal static EstablishedNotificationDeliveryWindow FromEstablished(string operationId,
        DateTimeOffset originalIssuedAt, TimeSpan validity)
    {
        if (string.IsNullOrWhiteSpace(operationId))
        {
            throw new ArgumentException("An established operation identity is required.", nameof(operationId));
        }
        if (originalIssuedAt == default)
        {
            throw new ArgumentOutOfRangeException(nameof(originalIssuedAt), "An established original issuance instant is required.");
        }
        if (validity <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(validity), "The supplied business validity must be positive.");
        }

        DateTimeOffset issuance = originalIssuedAt.ToUniversalTime();
        DateTimeOffset deadline;
        try
        {
            deadline = issuance.Add(validity);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new ArgumentOutOfRangeException(nameof(validity), "The absolute delivery deadline is outside the supported range.");
        }
        return new EstablishedNotificationDeliveryWindow(operationId, issuance, deadline);
    }

    /// <summary>Return the exact positive remaining business duration at an explicitly observed instant.</summary>
    internal TimeSpan? RemainingAt(DateTimeOffset observedAt)
    {
        // A clock observation before the original issuance is not evidence of a valid outgoing window.
        if (observedAt < OriginalIssuedAt || observedAt >= Deadline)
        {
            return null;
        }
        return Deadline - observedAt;
    }

    // The lifecycle owns this private operation identity. Avoid automatic diagnostic disclosure.
    public override string ToString() => nameof(EstablishedNotificationDeliveryWindow);
}
