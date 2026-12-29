using Niobium.Messaging;
using Niobium.Notification;

namespace Niobium.Identity.API.Server;

/// <summary>Pure, nonregistered projection to the existing shared outgoing notification envelope.</summary>
internal static class NotificationDeliveryEnvelope
{
    /// <summary>Return no outgoing entry for an unavailable, expired or sub-millisecond remaining lifetime.</summary>
    /// <remarks>The caller supplies the established operation identity and the remaining lifetime calculated from its original immutable issuance immediately before a future enqueue. This projection cannot establish their provenance; the shared adapter separately enforces its finite upper bound. No transport, credentials, registration or delivery is performed here.</remarks>
    internal static MessagingEntry<NotifyCommand>? TryCreate(NotifyCommand command,
        string operationId, TimeSpan? remaining)
    {
        ArgumentNullException.ThrowIfNull(command);
        // An entry with a blank ID would let a transport generate another ID.
        // Do not choose or change the identity already supplied by the lifecycle.
        if (string.IsNullOrWhiteSpace(operationId) ||
            !string.Equals(command.ID, operationId, StringComparison.Ordinal))
        {
            throw new ArgumentException("Notification identity must match the established operation.", nameof(operationId));
        }

        // The selected shared Service Bus envelope cannot represent a positive sub-millisecond lifetime.
        if (remaining is null || remaining.Value < TimeSpan.FromMilliseconds(1))
        {
            return null;
        }

        // Keep the exact remaining duration. The selected shared adapter owns
        // its supported upper bound and downward millisecond normalization.
        // No schedule or timestamp is inferred, and omission/default TTL is not used.
        return new MessagingEntry<NotifyCommand>
        {
            ID = operationId,
            Value = command,
            TimeToLive = remaining,
        };
    }
}
