using System.Text.Json;
using Niobium.Identity.API.Server;
using Niobium.Messaging;
using Niobium.Notification;

namespace Niobium.Identity.API.Core.Tests;

[TestClass]
public sealed class DeliveredNotificationCompatibilityTests
{
    [TestMethod]
    public void FictionalEstablishedRepresentationWindowAndEnvelopeRetainOriginalOperationAndLifetime()
    {
        // This fixture assumes already established fictional lifecycle metadata.
        // A structurally recognized opaque value never establishes authorization,
        // accepted issuance, actual verifier protection or permission to deliver.
        const string operation = "fictional-notification-operation";
        DateTimeOffset original = new(2030, 1, 2, 2, 54, 5, TimeSpan.Zero);
        DateTimeOffset budgetStart = original.AddMinutes(-20);
        TimeSpan suppliedValidity = TimeSpan.FromMinutes(10);
        DeliveredCredentialRepresentation representation = DeliveredCredentialRepresentation.FromEstablished(
            operation, original.ToOffset(TimeSpan.FromHours(2)), budgetStart, 3, original.AddMinutes(1), new string('A', 64));
        string serialized = representation.Serialize();
        Assert.AreEqual(DeliveredCredentialReadShape.KnownOpaqueVerifier,
            DeliveredCredentialRepresentation.Read(serialized, out var restored));
        Assert.IsNotNull(restored);
        Assert.AreEqual(operation, restored.OperationId);
        Assert.AreEqual(original, restored.OriginalIssuedAt);
        Assert.AreEqual(budgetStart, restored.SendWindowStart);
        Assert.AreEqual(3, restored.SendCount);

        EstablishedNotificationDeliveryWindow window = EstablishedNotificationDeliveryWindow.FromEstablished(
            restored.OperationId, restored.OriginalIssuedAt, suppliedValidity);
        Assert.AreEqual(original.Add(suppliedValidity), window.Deadline);
        NotifyCommand command = new()
        {
            ID = operation,
            Tenant = new Guid("3b96db79-4610-4a3d-a5d5-d962c258d419"),
            Channel = "FictionalNoSend",
            Destination = "fixture@example.invalid",
            Parameters = new() { ["TestValue"] = "001234", ["Description"] = "fictional" },
        };
        MessagingEntry<NotifyCommand>? first = NotificationDeliveryEnvelope.TryCreate(command, window.OperationId,
            window.RemainingAt(window.Deadline.AddMinutes(-3).AddTicks(-19)));
        MessagingEntry<NotifyCommand>? later = NotificationDeliveryEnvelope.TryCreate(command, window.OperationId,
            window.RemainingAt(window.Deadline.AddMinutes(-2)));
        Assert.IsNotNull(first);
        Assert.IsNotNull(later);
        Assert.AreEqual(operation, first.ID);
        Assert.AreEqual(first.ID, later.ID);
        Assert.AreEqual(JsonSerializer.Serialize(command, JsonSerializerOptions.Web), first.Body);
        Assert.AreEqual(first.Body, later.Body);
        Assert.AreEqual(TimeSpan.FromMinutes(3).Add(TimeSpan.FromTicks(19)), first.TimeToLive);
        Assert.AreEqual(TimeSpan.FromMinutes(2), later.TimeToLive);
        Assert.IsNull(NotificationDeliveryEnvelope.TryCreate(command, window.OperationId, window.RemainingAt(original.AddTicks(-1))));
        Assert.IsNull(NotificationDeliveryEnvelope.TryCreate(command, window.OperationId, window.RemainingAt(window.Deadline)));
        Assert.IsNull(NotificationDeliveryEnvelope.TryCreate(command, window.OperationId, window.RemainingAt(window.Deadline.AddTicks(-1))));

        // This second representation has no usable verifier, but retains the
        // same immutable issuance and budget. No outgoing operation is
        // attempted for it in this fixture; production eligibility is separate.
        string noVerifier = restored.WithoutUsableVerifier().Serialize();
        Assert.AreEqual(DeliveredCredentialReadShape.KnownNoUsableVerifier,
            DeliveredCredentialRepresentation.Read(noVerifier, out var inactive));
        Assert.IsNotNull(inactive);
        Assert.AreEqual(operation, inactive.OperationId);
        Assert.AreEqual(original, inactive.OriginalIssuedAt);
        Assert.AreEqual(budgetStart, inactive.SendWindowStart);
        Assert.AreEqual(3, inactive.SendCount);
        Assert.IsNull(inactive.ProtectedVerifier);
    }
}
