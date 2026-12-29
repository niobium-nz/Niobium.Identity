using System.Text.Json;
using Niobium.Identity.API.Server;
using Niobium.Messaging;
using Niobium.Notification;

namespace Niobium.Identity.API.Core.Tests;

[TestClass]
public sealed class NotificationDeliveryEnvelopeTests
{
    private static readonly DateTimeOffset Deadline = new(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
    private static readonly DateTimeOffset Original = Deadline.AddMinutes(-10);
    private const string Operation = "fictional-notification-operation";

    private static NotifyCommand Command(string id = Operation) => new()
    {
        ID = id,
        Tenant = new Guid("3b96db79-4610-4a3d-a5d5-d962c258d419"),
        Channel = "FictionalNoSend",
        Destination = "fixture@example.invalid",
        Parameters = new() { ["TestValue"] = "001234", ["Description"] = "fictional" },
    };

    private static EstablishedNotificationDeliveryWindow Window() =>
        EstablishedNotificationDeliveryWindow.FromEstablished(Operation, Original, TimeSpan.FromMinutes(10));

    // Composition of the two existing internal assembly boundaries via the existing test-only access.
    private static MessagingEntry<NotifyCommand>? Project(NotifyCommand command,
        EstablishedNotificationDeliveryWindow window, DateTimeOffset observedAt) =>
        NotificationDeliveryEnvelope.TryCreate(command, window.OperationId, window.RemainingAt(observedAt));

    [TestMethod]
    public void ProjectionPreservesExplicitIdentityAndExistingDirectJsonContract()
    {
        NotifyCommand command = Command();
        EstablishedNotificationDeliveryWindow window = Window();
        MessagingEntry<NotifyCommand>? entry = Project(command, window,
            Deadline - TimeSpan.FromMinutes(8) - TimeSpan.FromTicks(19));
        Assert.IsNotNull(entry);
        Assert.AreEqual(Operation, entry.ID);
        Assert.AreEqual(TimeSpan.FromMinutes(8) + TimeSpan.FromTicks(19), entry.TimeToLive);
        Assert.IsNull(entry.Schedule);
        Assert.IsNull(entry.Timestamp);
        Assert.AreEqual(JsonSerializer.Serialize(command, JsonSerializerOptions.Web), entry.Body);
        NotifyCommand? parsed = JsonSerializer.Deserialize<NotifyCommand>(entry.Body, JsonSerializerOptions.Web);
        Assert.IsNotNull(parsed);
        Assert.AreEqual(Operation, parsed.ID);
        Assert.AreEqual(command.Tenant, parsed.Tenant);
        Assert.AreEqual(command.Channel, parsed.Channel);
        Assert.AreEqual(command.Destination, parsed.Destination);
        Assert.AreEqual("001234", parsed.Parameters["TestValue"].ToString());
    }

    [TestMethod]
    public void SameEstablishedWindowPreservesIdentityAndNeverRenewsRemainingLifetime()
    {
        EstablishedNotificationDeliveryWindow window = Window();
        NotifyCommand command = Command();
        MessagingEntry<NotifyCommand>? first = Project(command, window, Deadline.AddMinutes(-9));
        MessagingEntry<NotifyCommand>? later = Project(command, window, Deadline.AddMinutes(-2).ToOffset(TimeSpan.FromHours(2)));
        Assert.IsNotNull(first);
        Assert.IsNotNull(later);
        Assert.AreEqual(first.ID, later.ID);
        Assert.AreEqual(first.Body, later.Body);
        Assert.AreEqual(TimeSpan.FromMinutes(9), first.TimeToLive);
        Assert.AreEqual(TimeSpan.FromMinutes(2), later.TimeToLive);
        Assert.AreEqual(Deadline, window.Deadline);
        Assert.AreEqual(nameof(EstablishedNotificationDeliveryWindow), window.ToString());
    }

    [TestMethod]
    public void ExpiredAndSubMillisecondWindowsHaveNoOutgoingEntry()
    {
        EstablishedNotificationDeliveryWindow window = Window();
        Assert.IsNull(Project(Command(), window, Original.AddTicks(-1)));
        Assert.IsNull(Project(Command(), window, Deadline));
        Assert.IsNull(Project(Command(), window, Deadline.AddSeconds(1)));
        Assert.IsNull(Project(Command(), window, Deadline.AddTicks(-1)));
        Assert.IsNull(Project(Command(), window, Deadline.AddTicks(-TimeSpan.TicksPerMillisecond + 1)));
        MessagingEntry<NotifyCommand>? boundary = Project(Command(), window, Deadline.AddMilliseconds(-1));
        Assert.IsNotNull(boundary);
        Assert.AreEqual(TimeSpan.FromMilliseconds(1), boundary.TimeToLive);
    }

    [TestMethod]
    public void ProjectionRejectsUnavailableOrNonPositiveSuppliedRemainingDuration()
    {
        Assert.IsNull(NotificationDeliveryEnvelope.TryCreate(Command(), Operation, null));
        Assert.IsNull(NotificationDeliveryEnvelope.TryCreate(Command(), Operation, TimeSpan.Zero));
        Assert.IsNull(NotificationDeliveryEnvelope.TryCreate(Command(), Operation, TimeSpan.FromTicks(-1)));
        Assert.IsNull(NotificationDeliveryEnvelope.TryCreate(Command(), Operation, TimeSpan.FromTicks(TimeSpan.TicksPerMillisecond - 1)));
    }

    [TestMethod]
    public void ProjectionSnapshotsComposedBodyWithoutChangingCommand()
    {
        NotifyCommand command = Command();
        EstablishedNotificationDeliveryWindow window = Window();
        string original = JsonSerializer.Serialize(command, JsonSerializerOptions.Web);
        MessagingEntry<NotifyCommand>? entry = Project(command, window, Deadline.AddMinutes(-1));
        Assert.IsNotNull(entry);
        Assert.AreEqual(original, JsonSerializer.Serialize(command, JsonSerializerOptions.Web));
        command.Parameters["Description"] = "later fictional mutation";
        Assert.AreEqual(original, entry.Body);
        Assert.AreEqual(Operation, entry.ID);
    }

    [TestMethod]
    public void MissingOrMismatchedOperationIdentityNeverConstructsAnEntry()
    {
        Assert.ThrowsExactly<ArgumentException>(() => NotificationDeliveryEnvelope.TryCreate(Command(), "", TimeSpan.FromMinutes(1)));
        Assert.ThrowsExactly<ArgumentException>(() => NotificationDeliveryEnvelope.TryCreate(Command(), " ", TimeSpan.FromMinutes(1)));
        Assert.ThrowsExactly<ArgumentException>(() => Project(Command("different"), Window(), Deadline.AddMinutes(-1)));
        Assert.ThrowsExactly<ArgumentException>(() => Project(Command(Operation.ToUpperInvariant()), Window(), Deadline.AddMinutes(-1)));
        Assert.ThrowsExactly<ArgumentException>(() => NotificationDeliveryEnvelope.TryCreate(Command("different"), Operation, null));
    }
}
