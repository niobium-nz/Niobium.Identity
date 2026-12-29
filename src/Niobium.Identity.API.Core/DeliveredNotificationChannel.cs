using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Niobium.Messaging;
using Niobium.Notification;

namespace Niobium.Identity.API;

/// <summary>Held, unregistered email adapter to the existing neutral outgoing broker.</summary>
/// <remarks>This boundary receives an already established business window and a supplied transient string.
/// It generates or verifies no proof, does not authorize an application, and never registers a real broker.
/// A confirmed enqueue is distinct from actual delivery.</remarks>
internal sealed class DeliveredNotificationChannel : IDeliveredLoginChannel
{
    private readonly IMessagingBroker<NotifyCommand> broker;
    private readonly TimeProvider clock;

    internal DeliveredNotificationChannel(IMessagingBroker<NotifyCommand> broker, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(broker);
        ArgumentNullException.ThrowIfNull(clock);
        this.broker = broker;
        this.clock = clock;
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "The neutral broker has no common provider failure exception. A failure after the single invocation is an uncertain enqueue; never expose its exception or retry.")]
    public async Task<LoginLifecycleDelivery> DeliverAsync(Guid application, string destination,
        EstablishedNotificationDeliveryWindow window, string transientCode, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (application == Guid.Empty || window is null ||
            !string.Equals(Login.NormalizeEmail(destination), destination, StringComparison.Ordinal) ||
            string.IsNullOrEmpty(destination) || transientCode is not { Length: 6 } ||
            !transientCode.All(char.IsAsciiDigit))
            return LoginLifecycleDelivery.Refused;

        // The template describes the supplied original business validity, not a renewed lifetime.
        // The owning lifecycle establishes the current ten-minute window; this adapter does not choose it.
        TimeSpan validity = window.Deadline - window.OriginalIssuedAt;
        if (validity <= TimeSpan.Zero || validity.Ticks % TimeSpan.TicksPerMinute != 0)
            return LoginLifecycleDelivery.Refused;
        NotifyCommand command = new()
        {
            ID = window.OperationId,
            Tenant = application,
            Channel = "EmailVerification",
            Destination = destination,
            Parameters = new()
            {
                ["VerificationCode"] = transientCode,
                ["ValidityMinutes"] = (validity.Ticks / TimeSpan.TicksPerMinute).ToString(CultureInfo.InvariantCulture),
            },
        };

        TimeSpan? initial = window.RemainingAt(clock.GetUtcNow());
        MessagingEntry<NotifyCommand>? entry = NotificationDeliveryEnvelope.TryCreate(command, window.OperationId, initial);
        if (entry is null)
            return LoginLifecycleDelivery.Refused;
        await using (entry)
        {
            // Serialization precedes one final observation immediately before enqueue. Do not admit
            // an observed clock regression that would increase our already observed remaining duration.
            TimeSpan? remaining = window.RemainingAt(clock.GetUtcNow());
            cancellationToken.ThrowIfCancellationRequested();
            if (remaining is not TimeSpan duration || duration < TimeSpan.FromMilliseconds(1) ||
                initial is not TimeSpan first || duration > first)
                return LoginLifecycleDelivery.Refused;
            entry.TimeToLive = duration;

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await broker.EnqueueAsync([entry], cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return LoginLifecycleDelivery.Accepted;
            }
            catch (Exception)
            {
                // If the caller actually cancelled, throw only its own cancellation
                // rather than disclosing an unrelated broker exception or token.
                cancellationToken.ThrowIfCancellationRequested();
                // A broker-internal cancellation without caller cancellation is also
                // uncertain. A lost response cannot establish failure or justify another send.
                return LoginLifecycleDelivery.Unknown;
            }
        }
    }
}
