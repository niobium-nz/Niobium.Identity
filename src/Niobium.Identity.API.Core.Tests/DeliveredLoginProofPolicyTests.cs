using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Niobium.Identity.API.Core.Tests;

public sealed partial class TOTPLoginLifecycleTests
{
    private static EmailRegistrationPolicy WorkerPolicy(byte[] ephemeralKey, int permits = 1) =>
        new(Options.Create(new IdentityAPIOptions
        {
            EmailCodeKey = Convert.ToBase64String(ephemeralKey),
            SelfRegistrationLimitPerMinute = permits,
        }));

    [TestMethod]
    public void DeliveredProofUsesExistingWorkerBudgetAndChecksWithoutAnIssuancePermit()
    {
        using var worker = WorkerPolicy(RandomNumberGenerator.GetBytes(32));
        DeliveredLoginProofPolicy sender = new(worker), reader = new(worker);
        Assert.AreEqual(LoginLifecycleScope.Denied, sender.ObserveExistingScope(Guid.Empty));
        Assert.AreEqual(LoginLifecycleScope.Admitted, sender.ObserveExistingScope(App));
        Assert.AreEqual(LoginLifecycleScope.Admitted, reader.ObserveExistingScope(OtherApp));
        Assert.AreEqual(LoginLifecyclePermit.Granted, sender.AcquireIssuancePermit());
        Assert.AreEqual(LoginLifecyclePermit.Limited, reader.AcquireIssuancePermit());

        var key = Key(App, Original);
        var proof = sender.Establish(key, Start);
        Assert.IsNotNull(proof);
        Assert.IsTrue(proof.Code.Length == 6 && proof.Code.All(char.IsAsciiDigit));
        Assert.AreEqual(nameof(SuppliedDeliveredProof), proof.ToString());
        Assert.AreEqual(LoginLifecycleProof.Match, reader.Check(key, proof.OperationId, proof.Code, proof.ProtectedVerifier));
    }

    [TestMethod]
    public void DeliveredProofPreservesLeadingZeroesAndBindsTheExactLoginAndOperation()
    {
        byte[] ephemeral = RandomNumberGenerator.GetBytes(32);
        using var worker = WorkerPolicy(ephemeral);
        DeliveredLoginProofPolicy proofs = new(worker);
        var key = Key(App, Original);
        var first = proofs.Establish(key, Start);
        var next = proofs.Establish(key, Start);
        Assert.IsNotNull(first);
        Assert.IsNotNull(next);
        Assert.IsTrue(first.OperationId != next.OperationId);

        // Independent fixture for the deployed HMAC input and a known leading-zero string.
        string verifier = Convert.ToHexString(HMACSHA256.HashData(ephemeral,
            Encoding.UTF8.GetBytes($"verify|{key.Partition}|{key.Row}|{first.OperationId}|{FictionalCode}")));
        Assert.AreEqual(LoginLifecycleProof.Match, proofs.Check(key, first.OperationId, FictionalCode, verifier));
        Assert.AreEqual(LoginLifecycleProof.Mismatch, proofs.Check(key, next.OperationId, FictionalCode, verifier));
        Assert.AreEqual(LoginLifecycleProof.Mismatch, proofs.Check(Key(App), first.OperationId, FictionalCode, verifier));
        Assert.AreEqual(LoginLifecycleProof.Mismatch, proofs.Check(Key(OtherApp, Original), first.OperationId, FictionalCode, verifier));
        var otherKind = key with { Partition = Login.BuildPartitionKey(AuthenticationKind.SMS, App.ToKey()) };
        Assert.AreEqual(LoginLifecycleProof.Mismatch, proofs.Check(otherKind, first.OperationId, FictionalCode, verifier));
    }

    [TestMethod]
    public void DeliveredProofUnavailableOrMalformedEvidenceNeverBecomesAnAttempt()
    {
        using var missingKey = WorkerPolicy(new byte[32]);
        using var disabled = WorkerPolicy(RandomNumberGenerator.GetBytes(32), permits: 0);
        using var worker = WorkerPolicy(RandomNumberGenerator.GetBytes(32));
        DeliveredLoginProofPolicy proofs = new(worker);
        var key = Key(App);
        var proof = proofs.Establish(key, Start);
        Assert.IsNotNull(proof);
        foreach (var unavailable in new[] { new DeliveredLoginProofPolicy(missingKey), new DeliveredLoginProofPolicy(disabled) })
        {
            Assert.AreEqual(LoginLifecycleScope.Unknown, unavailable.ObserveExistingScope(App));
            Assert.IsNull(unavailable.Establish(key, Start));
            Assert.AreEqual(LoginLifecycleProof.Unknown, unavailable.Check(key, proof.OperationId, proof.Code, proof.ProtectedVerifier));
        }
        foreach (var invalid in new[]
        {
            default(DeliveredLoginKey), Key(Guid.Empty), key with { Row = string.Empty },
            key with { Partition = Login.BuildPartitionKey(AuthenticationKind.Username, App.ToKey()) },
            key with { Partition = Login.BuildPartitionKey(AuthenticationKind.Authenticator, App.ToKey()) },
        })
        {
            Assert.IsNull(proofs.Establish(invalid, Start));
            Assert.AreEqual(LoginLifecycleProof.Unknown, proofs.Check(invalid, proof.OperationId, proof.Code, proof.ProtectedVerifier));
        }
        Assert.IsNull(proofs.Establish(key, default));
        Assert.AreEqual(LoginLifecycleProof.Unknown, proofs.Check(key, string.Empty, proof.Code, proof.ProtectedVerifier));
        Assert.AreEqual(LoginLifecycleProof.Unknown, proofs.Check(key, proof.OperationId, proof.Code, string.Empty));
        Assert.AreEqual(LoginLifecycleProof.Unknown, proofs.Check(key, proof.OperationId, FictionalCode[..5], proof.ProtectedVerifier));
    }

    [TestMethod]
    public void DeliveredProofSharesTheExistingChallengeDigestWithoutChangingItsWireFormat()
    {
        byte[] ephemeral = RandomNumberGenerator.GetBytes(32);
        var key = Key(App, Original);
        Login legacy = new() { PartitionKey = key.Partition, RowKey = key.Row };
        string? code = legacy.Issue(ephemeral, Start, inspectInTest: false);
        Assert.IsNotNull(code);
        Assert.IsTrue(code.Length == 8 && code.All(char.IsAsciiDigit));
        string expected = Convert.ToHexString(HMACSHA256.HashData(ephemeral,
            Encoding.UTF8.GetBytes($"verify|{key.Partition}|{key.Row}|{legacy.Challenge:N}|{code}")));
        Assert.IsTrue(legacy.Proof == expected);
        Assert.IsTrue(legacy.TryConsume(ephemeral, code));
    }

    [TestMethod]
    public Task DeliveredProofRoundTripsThroughCapturedNotificationAndConditionalTableWrites() =>
        SemanticDeliveredRepositoryCompatibilityTests.WithTablesAsync(async tables =>
        {
            BoundLogin binding = new(tables);
            CapturingNotificationBroker broker = new();
            using var worker = WorkerPolicy(RandomNumberGenerator.GetBytes(32));
            TOTPLoginLifecycle Operation() => TOTPLoginLifecycle.ForRepository(tables.Factory.Object,
                new DeliveredLoginProofPolicy(worker), new DeliveredNotificationChannel(broker, binding.Clock),
                binding.Clock, CancellationToken.None);

            Assert.AreEqual(LoginLifecycleStatus.DeliveryAccepted, (await Operation().RequestEmailAsync(App, Mailbox, default)).Status);
            Assert.AreEqual(1, broker.Calls);
            Assert.IsNotNull(broker.Body);
            using var message = JsonDocument.Parse(broker.Body);
            string? code = message.RootElement.GetProperty("parameters").GetProperty("VerificationCode").GetString();
            Assert.IsTrue(code is { Length: 6 } && code.All(char.IsAsciiDigit));
            var pending = await binding.ReadLogin();
            Assert.AreEqual(Guid.Empty, pending.GetGuid("User"));
            Assert.IsFalse(pending.ContainsKey("TestEmailCode") || pending.ContainsKey("Proof") || pending.ContainsKey("Challenge"));
            Assert.AreEqual(DeliveredCredentialReadShape.KnownOpaqueVerifier,
                DeliveredCredentialRepresentation.Read(pending.GetString("Credentials"), out var issued));
            Assert.IsTrue(issued!.OperationId == broker.Id && issued.ProtectedVerifier is { Length: 64 });
            Assert.AreEqual(binding.Clock.Now, issued.OriginalIssuedAt);
            Assert.IsEmpty(await binding.Users());

            var result = await Operation().VerifyEmailAsync(App, Mailbox, code, default);
            Assert.AreEqual(LoginLifecycleStatus.VerifiedUserCandidate, result.Status);
            var linked = await binding.ReadLogin();
            Assert.AreEqual(result.User, linked.GetGuid("User"));
            Assert.AreEqual(0, linked.GetInt32("AttemptsLeft"));
            Assert.AreEqual(DeliveredCredentialReadShape.KnownNoUsableVerifier,
                DeliveredCredentialRepresentation.Read(linked.GetString("Credentials"), out var consumed));
            Assert.IsTrue(consumed!.OperationId == issued.OperationId);
            Assert.AreEqual(LoginLifecycleStatus.Denied, (await Operation().VerifyEmailAsync(App, Mailbox, code, default)).Status);
            Assert.HasCount(1, await binding.Users());
            Assert.AreEqual(1, broker.Calls);
        });
}
