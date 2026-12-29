using System.Text.Json;
using Niobium.Messaging;
using Niobium.Notification;

namespace Niobium.Identity.API.Core.Tests;

public sealed partial class TOTPLoginLifecycleTests
{
    private sealed class CapturingNotificationBroker : IMessagingBroker<NotifyCommand>
    {
        internal int Calls { get; private set; }
        internal string? Id { get; private set; }
        internal string? Body { get; private set; }
        internal string? Type { get; private set; }
        internal TimeSpan? Lifetime { get; private set; }
        internal CancellationToken Token { get; private set; }
        internal Exception? Failure { get; set; }
        internal Action? DuringEnqueue { get; set; }

        public Task EnqueueAsync(IEnumerable<MessagingEntry<NotifyCommand>> messages, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            var entry = messages.Single();
            Assert.IsNull(entry.Schedule);
            Id = entry.ID;
            Body = entry.Body;
            Type = entry.Type;
            Lifetime = entry.TimeToLive;
            Token = cancellationToken;
            DuringEnqueue?.Invoke();
            return Failure is null ? Task.CompletedTask : Task.FromException(Failure);
        }

        public Task<IEnumerable<MessagingEntry<NotifyCommand>>> PeekAsync(int? limit, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The fictional outgoing adapter must not inspect any broker messages.");
    }

    private sealed class SequencedDeliveryClock(params DateTimeOffset[] observations) : TimeProvider
    {
        private int index;
        internal int Calls => index;
        public override DateTimeOffset GetUtcNow() => observations[index++];
    }

    private static EstablishedNotificationDeliveryWindow DeliveryWindow() =>
        EstablishedNotificationDeliveryWindow.FromEstablished("fictional-broker-operation", Start, TimeSpan.FromMinutes(10));

    [TestMethod]
    public async Task NotificationChannelUsesTheExactExistingBodyEnvelopeIdAndFinalRemainingLifetime()
    {
        CapturingNotificationBroker broker = new();
        var window = DeliveryWindow();
        var final = Start.AddMinutes(4).AddTicks(19);
        SequencedDeliveryClock clock = new(Start.AddMinutes(3), final);
        using CancellationTokenSource cancellation = new();
        DeliveredNotificationChannel channel = new(broker, clock);
        Assert.AreEqual(LoginLifecycleDelivery.Accepted,
            await channel.DeliverAsync(App, Mailbox, window, FictionalCode, cancellation.Token));
        Assert.AreEqual(2, clock.Calls);
        Assert.AreEqual(1, broker.Calls);
        Assert.AreEqual(window.OperationId, broker.Id);
        Assert.AreEqual(window.Deadline - final, broker.Lifetime);
        Assert.AreEqual(cancellation.Token, broker.Token);
        Assert.AreEqual("Niobium.Notification.NotifyCommand, Niobium.Notification.Contracts", broker.Type);
        Assert.IsNotNull(broker.Body);
        using JsonDocument parsed = JsonDocument.Parse(broker.Body);
        var body = parsed.RootElement;
        Assert.AreEqual(window.OperationId, body.GetProperty("id").GetString());
        Assert.AreEqual(App, body.GetProperty("tenant").GetGuid());
        Assert.AreEqual("EmailVerification", body.GetProperty("channel").GetString());
        Assert.AreEqual(Mailbox, body.GetProperty("destination").GetString());
        var parameters = body.GetProperty("parameters");
        Assert.AreEqual(FictionalCode, parameters.GetProperty("VerificationCode").GetString());
        Assert.AreEqual("10", parameters.GetProperty("ValidityMinutes").GetString());
    }

    [TestMethod]
    public async Task NotificationChannelRefusesUnavailableExpiredSubmillisecondAndRegressingObservationsBeforeBroker()
    {
        var window = DeliveryWindow();
        foreach (DateTimeOffset[] observations in new[]
        {
            new[] { Start.AddTicks(-1) }, new[] { window.Deadline }, new[] { window.Deadline.AddTicks(-1) },
            new[] { Start.AddMinutes(8), window.Deadline },
            new[] { Start.AddMinutes(8), window.Deadline.AddTicks(-1) },
            new[] { Start.AddMinutes(7), Start.AddMinutes(6) },
        })
        {
            CapturingNotificationBroker broker = new();
            SequencedDeliveryClock clock = new(observations);
            DeliveredNotificationChannel channel = new(broker, clock);
            Assert.AreEqual(LoginLifecycleDelivery.Refused,
                await channel.DeliverAsync(App, Mailbox, window, FictionalCode, default));
            Assert.AreEqual(observations.Length, clock.Calls);
            Assert.AreEqual(0, broker.Calls);
        }
    }

    [TestMethod]
    public async Task NotificationChannelRefusesMalformedSuppliedStructureAndCancellationBeforeAnyBroker()
    {
        CapturingNotificationBroker broker = new();
        SequencedDeliveryClock clock = new();
        DeliveredNotificationChannel channel = new(broker, clock);
        var window = DeliveryWindow();
        foreach ((Guid app, string address, string code) in new[]
        {
            (Guid.Empty, Mailbox, FictionalCode), (App, Original, FictionalCode), (App, "invented-not-mailbox", FictionalCode),
            (App, Mailbox, "01234"), (App, Mailbox, "１２３４５６"),
        })
            Assert.AreEqual(LoginLifecycleDelivery.Refused, await channel.DeliverAsync(app, address, window, code, default));
        var fractional = EstablishedNotificationDeliveryWindow.FromEstablished("fictional-fractional", Start, TimeSpan.FromSeconds(61));
        Assert.AreEqual(LoginLifecycleDelivery.Refused, await channel.DeliverAsync(App, Mailbox, fractional, FictionalCode, default));
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => channel.DeliverAsync(App, Mailbox, window, FictionalCode, cancellation.Token));
        Assert.AreEqual(0, clock.Calls);
        Assert.AreEqual(0, broker.Calls);
    }

    [TestMethod]
    public async Task NotificationChannelNeverRetriesUncertainBrokerFailureAndPreservesCancellation()
    {
        var window = DeliveryWindow();
        CapturingNotificationBroker failed = new() { Failure = new IOException("Fictional uncertain enqueue") };
        DeliveredNotificationChannel one = new(failed, new SequencedDeliveryClock(Start, Start));
        Assert.AreEqual(LoginLifecycleDelivery.Unknown, await one.DeliverAsync(App, Mailbox, window, FictionalCode, default));
        Assert.AreEqual(1, failed.Calls);

        using CancellationTokenSource cancellation = new();
        CapturingNotificationBroker interrupted = new() { DuringEnqueue = cancellation.Cancel };
        DeliveredNotificationChannel two = new(interrupted, new SequencedDeliveryClock(Start, Start));
        await Assert.ThrowsAsync<OperationCanceledException>(() => two.DeliverAsync(App, Mailbox, window, FictionalCode, cancellation.Token));
        Assert.AreEqual(1, interrupted.Calls);
    }

    [TestMethod]
    public async Task NotificationChannelDistinguishesInternalBrokerCancellationFromCallerCancellation()
    {
        var window = DeliveryWindow();
        using CancellationTokenSource other = new();
        other.Cancel();
        using CancellationTokenSource caller = new();
        CapturingNotificationBroker uncertain = new() { Failure = new OperationCanceledException(other.Token) };
        DeliveredNotificationChannel one = new(uncertain, new SequencedDeliveryClock(Start, Start));
        Assert.AreEqual(LoginLifecycleDelivery.Unknown, await one.DeliverAsync(App, Mailbox, window, FictionalCode, caller.Token));
        Assert.IsFalse(caller.IsCancellationRequested);
        Assert.AreEqual(1, uncertain.Calls);

        const string unrelatedMessage = "Fictional unrelated broker detail";
        OperationCanceledException unrelated = new(unrelatedMessage, other.Token);
        CapturingNotificationBroker cancelled = new() { DuringEnqueue = caller.Cancel, Failure = unrelated };
        DeliveredNotificationChannel two = new(cancelled, new SequencedDeliveryClock(Start, Start));
        OperationCanceledException actual = await Assert.ThrowsAsync<OperationCanceledException>(
            () => two.DeliverAsync(App, Mailbox, window, FictionalCode, caller.Token));
        Assert.IsTrue(caller.IsCancellationRequested);
        Assert.AreEqual(caller.Token, actual.CancellationToken);
        Assert.AreNotEqual(other.Token, actual.CancellationToken);
        Assert.AreNotSame(unrelated, actual);
        Assert.IsFalse(actual.Message.Contains(unrelatedMessage, StringComparison.Ordinal));
        Assert.IsNull(actual.InnerException);
        Assert.AreEqual(1, cancelled.Calls);
    }

    [TestMethod]
    public async Task UnregisteredLifecycleAndNotificationChannelUseTheSameConfirmedFictionalIssuance()
    {
        Fixture fixture = new();
        CapturingNotificationBroker broker = new();
        fixture.Store.AfterConfirmed = operation =>
        {
            if (operation == "create-login")
                fixture.Clock.Now = Start.AddMinutes(2);
        };
        DeliveredNotificationChannel channel = new(broker, fixture.Clock);
        TOTPLoginLifecycle flow = new(fixture.Store, fixture.Policy, channel, fixture.Clock,
            () => throw new InvalidOperationException("Issuance cannot create a fictional User candidate."));
        AppLoginLifecycleResult result = await flow.RequestEmailAsync(App, Mailbox, default);
        Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, result.Status);
        Assert.IsNull(result.User);
        Assert.AreEqual(1, broker.Calls);
        var record = fixture.ReadRecord();
        Assert.AreEqual(record.OperationId, broker.Id);
        Assert.AreEqual(Start, record.OriginalIssuedAt);
        Assert.AreEqual(TimeSpan.FromMinutes(8), broker.Lifetime);
        Assert.AreEqual(0, fixture.Store.Users.Count);
        Assert.IsFalse(fixture.Store.Calls.Contains("link-user"));
        fixture.NoCandidate();
    }
}
