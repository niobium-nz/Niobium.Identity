namespace Niobium.Identity.API.Core.Tests;

[TestClass]
public sealed class EstablishedNotificationDeliveryWindowTests
{
    private static readonly DateTimeOffset Original = new(2030, 2, 3, 4, 5, 6, TimeSpan.Zero);
    private const string Operation = "fictional-established-operation";

    [TestMethod]
    public void EstablishedWindowDerivesOneAbsoluteDeadlineFromOriginalInstantAndExplicitValidity()
    {
        EstablishedNotificationDeliveryWindow window = EstablishedNotificationDeliveryWindow.FromEstablished(
            Operation, Original.ToOffset(TimeSpan.FromHours(3)), TimeSpan.FromMinutes(10));
        Assert.AreEqual(Operation, window.OperationId);
        Assert.AreEqual(Original, window.OriginalIssuedAt);
        Assert.AreEqual(TimeSpan.Zero, window.OriginalIssuedAt.Offset);
        Assert.AreEqual(Original.AddMinutes(10), window.Deadline);
        Assert.AreEqual(TimeSpan.Zero, window.Deadline.Offset);

        EstablishedNotificationDeliveryWindow separate = EstablishedNotificationDeliveryWindow.FromEstablished(
            "another-fictional-operation", Original, TimeSpan.FromMinutes(3));
        Assert.AreEqual(Original.AddMinutes(3), separate.Deadline);
        Assert.AreEqual(Original.AddMinutes(10), window.Deadline);
    }

    [TestMethod]
    public void LaterObservationsDecreaseRemainingTimeWithoutChangingEstablishedState()
    {
        EstablishedNotificationDeliveryWindow window = EstablishedNotificationDeliveryWindow.FromEstablished(
            Operation, Original, TimeSpan.FromMinutes(10));
        Assert.IsNull(window.RemainingAt(Original.AddTicks(-1)));
        Assert.AreEqual(TimeSpan.FromMinutes(10), window.RemainingAt(Original));
        Assert.AreEqual(TimeSpan.FromMinutes(7), window.RemainingAt(Original.AddMinutes(3).ToOffset(TimeSpan.FromHours(-2))));
        Assert.AreEqual(TimeSpan.FromTicks(1), window.RemainingAt(window.Deadline.AddTicks(-1)));
        Assert.IsNull(window.RemainingAt(window.Deadline));
        Assert.IsNull(window.RemainingAt(window.Deadline.AddMinutes(1)));
        Assert.AreEqual(Operation, window.OperationId);
        Assert.AreEqual(Original, window.OriginalIssuedAt);
        Assert.AreEqual(Original.AddMinutes(10), window.Deadline);
        Assert.AreEqual(nameof(EstablishedNotificationDeliveryWindow), window.ToString());
    }

    [TestMethod]
    public void MissingIdentityAndInvalidOriginalTimeOrPolicyRefuseWithoutInferringValues()
    {
        Assert.ThrowsExactly<ArgumentException>(() => EstablishedNotificationDeliveryWindow.FromEstablished("", Original, TimeSpan.FromMinutes(1)));
        Assert.ThrowsExactly<ArgumentException>(() => EstablishedNotificationDeliveryWindow.FromEstablished(" ", Original, TimeSpan.FromMinutes(1)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => EstablishedNotificationDeliveryWindow.FromEstablished(Operation, default, TimeSpan.FromMinutes(1)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => EstablishedNotificationDeliveryWindow.FromEstablished(Operation, Original, TimeSpan.Zero));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => EstablishedNotificationDeliveryWindow.FromEstablished(Operation, Original, TimeSpan.FromTicks(-1)));
    }

    [TestMethod]
    public void UnrepresentableDeadlineRefusesInsteadOfClampingOrRenewing()
    {
        DateTimeOffset original = DateTimeOffset.MaxValue.AddTicks(-1);
        EstablishedNotificationDeliveryWindow boundary = EstablishedNotificationDeliveryWindow.FromEstablished(Operation, original, TimeSpan.FromTicks(1));
        Assert.AreEqual(DateTimeOffset.MaxValue, boundary.Deadline);
        Assert.AreEqual(TimeSpan.FromTicks(1), boundary.RemainingAt(original));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => EstablishedNotificationDeliveryWindow.FromEstablished(Operation, original, TimeSpan.FromTicks(2)));
    }
}
